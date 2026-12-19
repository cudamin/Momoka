using System.Net;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Playback;

namespace Momoka.Scrobbling;

/// <summary>Finds a unique Bangumi episode from the playing library episode before any external write.</summary>
public sealed partial class ScrobblingService : IPlaybackScrobbler, IDisposable
{
    private readonly AppSettings _settings;
    private readonly ISecretProtector _protector;
    private readonly BangumiClient _bangumi;
    private readonly IScrobblingIdentityLookup? _identityLookup;
    private readonly Action<ScrobblingRecordOutcome, string>? _notifyIssue;
    private readonly TimeSpan _syncTimeout;
    private Snapshot _snapshot;
    private string _lastStatus = "尚未同步观看记录";
    private volatile bool _stopped;
    private bool _disposed;

    private sealed record Snapshot(bool Bangumi, string Token, CancellationTokenSource Lifetime, CancellationToken Cancellation);
    private sealed record PlayingEpisode(string Id, string? SeriesId, string? SeasonId, int? Season, int? Number,
        int? LastNumber, string Title)
    {
        internal bool Complete => !string.IsNullOrWhiteSpace(SeriesId) && Season.HasValue && Number.HasValue;
        internal bool Regular => Season is > 0 && Number is > 0 && !(LastNumber > Number);
    }

    private sealed record PlaybackMatch(PlayingEpisode Episode, EmbyItem Series, MoviePilotScrobblingMatch Identity);
    private sealed record SyncResult(ScrobblingRecordOutcome Outcome, string Detail);

    public ScrobblingService(AppSettings settings, ISecretProtector protector, BangumiClient bangumi)
        : this(settings, protector, bangumi, null)
    {
    }

    internal ScrobblingService(AppSettings settings, ISecretProtector protector, BangumiClient bangumi,
        Action<ScrobblingRecordOutcome, string>? notifyIssue,
        TimeSpan? syncTimeout = null, IScrobblingIdentityLookup? identityLookup = null, string? recordsPath = null)
    {
        _settings = settings;
        _protector = protector;
        _bangumi = bangumi;
        _notifyIssue = notifyIssue;
        _identityLookup = identityLookup;
        _syncTimeout = syncTimeout ?? TimeSpan.FromSeconds(45);
        _snapshot = Capture();
        _recordsPath = recordsPath;
        _recordsBackupPath = recordsPath is null ? null : Path.ChangeExtension(recordsPath, ".backup.json");
        if (TryLoadRecords() && _records.Count > 0)
            _lastStatus = "Bangumi：" + _records[^1].Detail;
    }

    public string LastStatus => Volatile.Read(ref _lastStatus);
    public event Action? Changed;

    /// <summary>Called on the settings owner thread; old work loses permission before a new snapshot is published.</summary>
    public void ConfigurationChanged()
    {
        if (_stopped) return;
        var next = Capture();
        var previous = Interlocked.Exchange(ref _snapshot, next);
        previous.Lifetime.Cancel();
        previous.Lifetime.Dispose();
        ResetConnections();
        SetStatus("同步配置已更新，将用于下一次播放");
    }

    private Snapshot Capture()
    {
        var settings = _settings.Scrobbling;
        var lifetime = new CancellationTokenSource();
        return new(settings.Bangumi.Enabled, settings.Bangumi.ProtectedAccessToken, lifetime, lifetime.Token);
    }

    public PlaybackScrobblingAttempt? CreateAttempt(PlaybackTicket ticket, EmbySessionScope scope, PlaybackRequest request)
    {
        var item = ticket.Item;
        if (_stopped || request.AudioOnly || item.Type != EmbyItemType.Episode) return null;
        var snapshot = Volatile.Read(ref _snapshot);
        var sourceEpisode = new PlayingEpisode(item.Id, item.SeriesId, item.SeasonId, item.ParentIndexNumber,
            item.IndexNumber, item.IndexNumberEnd, item.SeriesName ?? item.Name);
        if (string.IsNullOrWhiteSpace(sourceEpisode.Id)) return null;
        if (!(snapshot.Bangumi && snapshot.Token.Length > 0 && sourceEpisode.Season is not <= 0
            && sourceEpisode.Number is not <= 0 && !(sourceEpisode.LastNumber > sourceEpisode.Number))) return null;
        var stamp = _identityLookup?.ScrobblingConnectionStamp ?? "";
        bool Allowed() => !_stopped && scope.IsAvailable && !snapshot.Cancellation.IsCancellationRequested
            && ReferenceEquals(Volatile.Read(ref _snapshot), snapshot);
        bool Current() => Allowed() && _identityLookup?.IsCurrentScrobblingConnection(stamp) == true;
        bool CanSync() => stamp.Length == 0 ? Allowed() : Current();
        Task<LibraryEpisode?>? libraryTask = null;
        string? lastLookupIssue = null;

        void RecordShared(ScrobblingRecordOutcome outcome, string reason, PlayingEpisode? knownEpisode = null, EmbyItem? knownSeries = null)
        {
            var episode = knownEpisode ?? sourceEpisode;
            RecordIssue(episode, knownSeries, outcome, reason);
        }

        async Task<LibraryEpisode?> ReadLibraryAsync(CancellationToken token)
        {
            var library = await RunStageAsync(
                () => scope.ExecuteAsync((client, libraryToken) => ReadEpisodeAsync(client, sourceEpisode, libraryToken), token),
                CanSync, token, _ => "自动匹配读取媒体库信息失败，已跳过同步", "读取媒体库信息超时，已跳过同步",
                reason => RecordShared(ScrobblingRecordOutcome.Failed, reason)).ConfigureAwait(false);
            if (!CanSync() || token.IsCancellationRequested || library is null) return null;
            if (library.Series is null)
            {
                RecordShared(ScrobblingRecordOutcome.Skipped, "媒体库无法确认当前播放的季集，已跳过同步", library.Episode);
                return null;
            }

            if (stamp.Length == 0)
            {
                RecordShared(ScrobblingRecordOutcome.Skipped, "请先连接 MoviePilot，已跳过打格子", library.Episode, library.Series);
                return null;
            }
            return library;
        }

        async Task<PlaybackMatch?> MatchAsync(LibraryEpisode library, CancellationToken token)
        {
            if (_identityLookup is null || library.Series is not { } series || !Current()) return null;
            var episode = library.Episode;
            if (!episode.Regular)
            {
                RecordIssue(episode, series, ScrobblingRecordOutcome.Skipped, "对应集号无法确认，已跳过");
                return null;
            }

            void RecordLookupIssue(ScrobblingRecordOutcome outcome, string reason, string? detail = null)
            {
                AddIssueRecord(episode, outcome, reason);
                if (Interlocked.Exchange(ref lastLookupIssue, reason) != reason)
                    NotifyIssue(outcome, reason);
                LogIssue(episode, series, reason, detail);
            }

            var season = Math.Max(0, episode.Season ?? 0);
            var number = episode.Number!.Value;
            const string identificationFailed = "MoviePilot 打格子识别失败，请检查连接和媒体资料";
            const string identificationTimedOut = "MoviePilot 打格子识别超时，请检查连接后重试";
            async Task<LookupResult?> ResolveIdentityAsync()
            {
                try
                {
                    var match = await _identityLookup.ResolveScrobblingEpisodeAsync(series.Name, series.OriginalTitle,
                        series.ProductionYear ?? series.PremiereDate?.Year, series.ProviderIds,
                        season, number, token, stamp).ConfigureAwait(false);
                    return new(match);
                }
                catch (MoviePilotScrobblingReadException error)
                {
                    return new(null, error);
                }
            }

            var identity = await RunStageAsync(ResolveIdentityAsync, Current, token, _ => identificationFailed,
                identificationTimedOut,
                reason => RecordLookupIssue(ScrobblingRecordOutcome.Failed, reason)).ConfigureAwait(false);
            if (identity is null || !Current() || token.IsCancellationRequested) return null;
            if (identity.Failure is { } failure)
            {
                RecordLookupIssue(ScrobblingRecordOutcome.Failed,
                    failure.TimedOut ? identificationTimedOut : identificationFailed, failure.Diagnostic);
                return null;
            }
            if (identity.Match is not { } match || match.Season != season || match.Episode != number)
            {
                RecordLookupIssue(ScrobblingRecordOutcome.Skipped, "MoviePilot 无法确认播放作品或季集，已跳过同步",
                    identity.Match is { } found
                        ? $"MoviePilot 返回 {found.MediaSource} {found.MediaId}，季 {found.Season} 集 {found.Episode}"
                        : "未取得可确认的作品身份");
                return null;
            }
            if (match.ConnectionStamp != stamp) return null;
            return new(episode, series, match);
        }

        async Task Sync(bool completed, CancellationToken token)
        {
            // Bangumi 只在看完一集（进度到标记已看阈值）时写；起播这一拍不写。
            if (!completed) return;
            var library = await (libraryTask ??= ReadLibraryAsync(token)).WaitAsync(token).ConfigureAwait(false);
            if (library is null || !Current()) return;
            await SyncBangumiForEpisodeAsync(library, token).ConfigureAwait(false);
        }

        async Task SyncBangumiForEpisodeAsync(LibraryEpisode library, CancellationToken token)
        {
            var match = await MatchAsync(library, token).ConfigureAwait(false);
            if (match is not null) await SyncBangumiAsync(snapshot, scope, match, Current, token).ConfigureAwait(false);
        }

        return new(request.RunTimeTicks, PlaybackService.StopReportPercent(request.IsDonghua,
            _settings.Playback.MarkWatchedPercent, _settings.Playback.DonghuaMarkWatchedPercent),
            CanSync, Sync, scope.Lifetime, syncTimeout: _syncTimeout, additionalLifetime: snapshot.Cancellation);
    }

    private sealed record LookupResult(MoviePilotScrobblingMatch? Match, MoviePilotScrobblingReadException? Failure = null);
    private sealed record LibraryEpisode(PlayingEpisode Episode, EmbyItem? Series);

    private static async Task<LibraryEpisode?> ReadEpisodeAsync(EmbyClient client, PlayingEpisode episode, CancellationToken token)
    {
        if (!episode.Complete)
        {
            var details = await client.GetItemAsync(episode.Id, token, "SeriesName,SeriesId,SeasonId,ParentIndexNumber,IndexNumber,IndexNumberEnd")
                .ConfigureAwait(false);
            if (details.Type != EmbyItemType.Episode || details.Id != episode.Id
                || (!string.IsNullOrWhiteSpace(episode.SeriesId) && !string.IsNullOrWhiteSpace(details.SeriesId)
                    && episode.SeriesId != details.SeriesId)
                || (!string.IsNullOrWhiteSpace(episode.SeasonId) && !string.IsNullOrWhiteSpace(details.SeasonId)
                    && episode.SeasonId != details.SeasonId)
                || (episode.Season.HasValue && details.ParentIndexNumber.HasValue && episode.Season != details.ParentIndexNumber)
                || (episode.Number.HasValue && details.IndexNumber.HasValue && episode.Number != details.IndexNumber))
                return new(episode, null);
            episode = episode with
            {
                SeriesId = string.IsNullOrWhiteSpace(details.SeriesId) ? episode.SeriesId : details.SeriesId,
                SeasonId = details.SeasonId ?? episode.SeasonId,
                Season = details.ParentIndexNumber ?? episode.Season,
                Number = details.IndexNumber ?? episode.Number,
                LastNumber = details.IndexNumberEnd ?? episode.LastNumber,
                Title = details.SeriesName ?? episode.Title
            };
        }
        if (string.IsNullOrWhiteSpace(episode.SeriesId)) return new(episode, null);
        var series = await client.GetItemAsync(episode.SeriesId!, token, "ProviderIds,OriginalTitle,ProductionYear,PremiereDate,Status")
            .ConfigureAwait(false);
        return series.Type == EmbyItemType.Series && series.Id == episode.SeriesId
            ? new(episode with { Title = series.Name }, series)
            : new(episode, null);
    }

    private async Task SyncBangumiAsync(Snapshot snapshot, EmbySessionScope scope, PlaybackMatch match, Func<bool> current,
        CancellationToken token)
    {
        if (!current()) return;
        if (match.Identity.BangumiLookupFailed && match.Identity.BangumiId is null)
        {
            RecordIssue(match.Episode, match.Series, ScrobblingRecordOutcome.Failed,
                "MoviePilot 查询 Bangumi 作品失败，请检查连接和 Bangumi 数据源", match.Identity.BangumiLookupDiagnostic);
            return;
        }
        var result = await RunStageAsync(() => FindBangumiEpisodeAsync(snapshot, scope, match, token), current, token,
            error => ProviderFailure(error, "Bangumi 单集核对失败，已跳过同步"), "查询作品超时，已跳过同步",
            reason => RecordIssue(match.Episode, match.Series, ScrobblingRecordOutcome.Failed, reason)).ConfigureAwait(false);
        if (result is null || !current()) return;
        if (result.EpisodeId is not { } episodeId)
        {
            RecordIssue(match.Episode, match.Series, ScrobblingRecordOutcome.Skipped,
                result.SkipReason ?? "对应集号无法确认，已跳过");
            return;
        }

        var written = await RunStageAsync(async () =>
            {
                var access = _protector.Unprotect(snapshot.Token);
                await _bangumi.MarkEpisodeAsync(result.SubjectId, episodeId, access, current, token).ConfigureAwait(false);
                return new SyncResult(ScrobblingRecordOutcome.Watched, "对应集已标记看过");
            }, current, token, error => ProviderFailure(error, "未能确认同步结果，请到站点核对"),
            "同步超时，结果未确认，请到站点核对",
            reason => RecordIssue(match.Episode, match.Series, ScrobblingRecordOutcome.Failed, reason,
                action: "打格子同步失败")).ConfigureAwait(false);
        if (written is not null && current())
            AddRecord(match.Episode.Title, match.Episode.Number, written.Outcome, written.Detail);
    }

    private sealed record BangumiTarget(long SubjectId, long? EpisodeId, string? SkipReason = null);

    private async Task<BangumiTarget?> FindBangumiEpisodeAsync(Snapshot snapshot, EmbySessionScope scope,
        PlaybackMatch match, CancellationToken token)
    {
        var identity = match.Identity;
        var access = _protector.Unprotect(snapshot.Token);
        if (identity.TmdbEpisodeId is not null && identity.TmdbId is { } tmdbId)
        {
            if (BangumiTmdbMap.Find(tmdbId, identity.Season, identity.Episode) is { } mapped)
            {
                var subject = await _bangumi.FindSubjectAsync(mapped.SubjectId, access, token).ConfigureAwait(false);
                if (subject is not null &&
                    await _bangumi.ConfirmRegularEpisodeAsync(mapped.SubjectId, mapped.EpisodeId, access, token).ConfigureAwait(false))
                    return new(mapped.SubjectId, mapped.EpisodeId);
                return new(0, null, "Bangumi 无法核实 TMDB 对应的单集，已跳过同步");
            }
            if (BangumiTmdbMap.ContainsSeries(tmdbId))
                return new(0, null, "没有找到 TMDB 对应的唯一 Bangumi 单集，已跳过同步");
        }
        if (identity.BangumiId is not { } id)
        {
            if (identity.BangumiEpisodeLookup is not { } lookup)
                return new(0, null, "MoviePilot 未确认对应的 Bangumi 作品，已跳过同步");
            var target = await _bangumi.FindEpisodeByMetadataAsync(lookup, null, access, token).ConfigureAwait(false);
            return target is { } matched ? new(matched.SubjectId, matched.EpisodeId) : new(0, null);
        }
        // Series-level identity alone cannot convert a second season or a split season.
        if (identity.Season != 1 || identity.TmdbId.HasValue && (identity.TmdbEpisodeId is null || identity.TmdbSeasonLastEpisode is null))
            return await MatchWithinSubjectAsync(id).ConfigureAwait(false);

        var subjectInfo = await _bangumi.SubjectAsync(id, access, token).ConfigureAwait(false);
        var count = identity.TmdbSeasonLastEpisode ?? await scope.ExecuteAsync(
            (client, libraryToken) => ReadSingleFirstSeasonCountAsync(client, match.Episode, libraryToken), token).ConfigureAwait(false);
        if (count is not > 0 || subjectInfo.EpisodeCount is not { } siteCount
            || siteCount != count && !(siteCount > count && string.Equals(match.Series.Status, "Continuing", StringComparison.OrdinalIgnoreCase)))
            return await MatchWithinSubjectAsync(id, "站点总集数与媒体库不一致，已跳过同步").ConfigureAwait(false);
        var episodes = await _bangumi.GetEpisodesAsync(id, access, token).ConfigureAwait(false);
        return new(id, episodes.SingleOrDefault(episode => episode.Number == identity.Episode)?.Id);

        async Task<BangumiTarget> MatchWithinSubjectAsync(long subjectId, string? skipReason = null)
        {
            var target = identity.BangumiEpisodeLookup is { } lookup
                ? await _bangumi.FindEpisodeByMetadataAsync(lookup, subjectId, access, token).ConfigureAwait(false) : null;
            return new(subjectId, target?.EpisodeId, skipReason);
        }
    }

    private static async Task<int?> ReadSingleFirstSeasonCountAsync(EmbyClient client, PlayingEpisode episode, CancellationToken token)
    {
        var seasons = await client.GetSeasonsAsync(episode.SeriesId!, token).ConfigureAwait(false);
        if (seasons.Where(season => season.IndexNumber != 0).ToArray() is not
            [{ Type: EmbyItemType.Season, IndexNumber: 1 } season] || string.IsNullOrWhiteSpace(season.Id)) return null;
        var episodes = await client.GetEpisodesAsync(episode.SeriesId!, season.Id, token).ConfigureAwait(false);
        var regular = episodes.Where(item => item.ParentIndexNumber != 0).ToArray();
        if (regular.Length is 0 or > 1000
            || regular.Any(item => item.Type != EmbyItemType.Episode || item.IndexNumber is not > 0
                || item.IndexNumberEnd > item.IndexNumber || item.ParentIndexNumber is not (null or 1))
            || !regular.Select(item => item.IndexNumber!.Value).Order().SequenceEqual(Enumerable.Range(1, regular.Length))
            || regular.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != regular.Length
            || !regular.Any(item => item.Id == episode.Id && item.IndexNumber == episode.Number)) return null;
        return regular.Length;
    }

    /// <summary>记录问题结果、发送通知，并把作品、季集和媒体库编号一并写入日志。</summary>
    private void RecordIssue(PlayingEpisode episode, EmbyItem? series, ScrobblingRecordOutcome outcome,
        string reason, string? detail = null, string action = "打格子匹配失败")
    {
        AddIssueRecord(episode, outcome, reason);
        NotifyIssue(outcome, reason);
        LogIssue(episode, series, reason, detail, action);
    }

    private void AddIssueRecord(PlayingEpisode episode, ScrobblingRecordOutcome outcome, string reason) =>
        AddRecord(episode.Title, episode.Number is > 0 ? episode.Number : null, outcome, reason);

    private static void LogIssue(PlayingEpisode episode, EmbyItem? series,
        string reason, string? detail = null, string action = "打格子匹配失败")
    {
        var anchors = series is { ProviderIds.Count: > 0 } identified
            ? string.Join("，", identified.ProviderIds.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => $"{pair.Key}={pair.Value}"))
            : "无";
        Log.Warn("scrobbling", $"{action}：站点 Bangumi，作品「{episode.Title}」，"
            + $"季 {episode.Season?.ToString(CultureInfo.InvariantCulture) ?? "无"} "
            + $"集 {episode.Number?.ToString(CultureInfo.InvariantCulture) ?? "无"}，媒体库编号 {anchors}；{reason}"
            + (detail is null ? "" : $"（{detail}）"));
    }

    private static async Task<T?> RunStageAsync<T>(Func<Task<T?>> work, Func<bool> allowed, CancellationToken token,
        Func<Exception, string> failure, string timeout, Action<string> report) where T : class
    {
        if (!allowed() || token.IsCancellationRequested) return null;
        var finished = 0;
        void FailOnce(string reason)
        {
            if (Interlocked.Exchange(ref finished, 1) == 0 && allowed()) report(reason);
        }
        // 来源或配置失效时 allowed 已为 false。只有播放场次自身的截止时间才记为超时。
        using var deadline = token.Register(() => FailOnce(timeout));
        try
        {
            if (token.IsCancellationRequested || !allowed()) return null;
            var result = await work().ConfigureAwait(false);
            if (token.IsCancellationRequested) { FailOnce(timeout); return null; }
            return Interlocked.Exchange(ref finished, 1) == 0 && allowed() ? result : null;
        }
        catch (OperationCanceledException) { FailOnce(timeout); }
        catch (Exception error) { FailOnce(token.IsCancellationRequested ? timeout : failure(error)); }
        return null;
    }

    private static string ProviderFailure(Exception error, string fallback) =>
        error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
            ? "Bangumi 拒绝请求，请检查令牌和权限"
            : fallback;

    public void SetStatus(string message)
    {
        Volatile.Write(ref _lastStatus, message);
        try { Changed?.Invoke(); } catch (Exception) { /* Optional presentation only. */ }
    }

    private void NotifyIssue(ScrobblingRecordOutcome outcome, string reason)
    {
        if (!_settings.Scrobbling.NotifyOnFailure) return;
        try { _notifyIssue?.Invoke(outcome, reason); }
        catch (Exception) { /* The optional notification sink cannot change sync results or interrupt playback. */ }
    }

    /// <summary>
    /// Stops admitting new playback attempts and cancels the active snapshot. Called when the shell
    /// starts closing; the composition root still owns the final <see cref="Dispose"/>.
    /// </summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _snapshot.Lifetime.Cancel();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _snapshot.Lifetime.Dispose();
    }
}
