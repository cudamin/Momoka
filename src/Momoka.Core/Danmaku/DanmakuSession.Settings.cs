using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;

namespace Momoka.Danmaku;

public sealed partial class DanmakuSession
{
    public void ChangePreferences(Action<DanmakuSettings> change)
    {
        if (!Available) return;
        change(_settings.Danmaku);
        _settings.Danmaku.Normalize();
        _host.BroadcastPreferences();
    }

    /// <summary>设置变更入口：连接或来源模式变化时差量重载，仅样式变化时防抖重推且不重拉远端评论。</summary>
    public void OnSettingsChanged()
    {
        if (_disposed || _lifetime.IsCancellationRequested) return;
        var connection = ConnectionFingerprint();
        if (!string.Equals(connection, _connection, StringComparison.Ordinal))
        {
            ReloadForConnectionChange(connection);
        }
        else
        {
            RefreshHeat();
            Raise(nameof(Available));
            Raise(nameof(Shown));
            Raise(nameof(HeatVisible));
            Raise(nameof(SendSupported));
            if (Available && _fetched) _ = ScheduleStylePushAsync();
        }
        _ = PushVisibilityAsync();
        ShowFailureNotice();
    }

    private void ReloadForConnectionChange(string connection)
    {
        var previousMode = _sourceMode;
        var mode = _settings.Danmaku.Source;
        var expanded = (DanmakuSourceRules.IncludesDandanPlay(mode) && !DanmakuSourceRules.IncludesDandanPlay(previousMode))
            || (DanmakuSourceRules.IncludesDanmuApi(mode) && !DanmakuSourceRules.IncludesDanmuApi(previousMode));
        _sourceMode = mode;
        _connection = connection;
        _connectionVersion++;
        Raise(nameof(ConnectionVersion));
        var customConnection = CustomConnectionFingerprint();
        var chosenDandan = _dandanEpisode;
        // danmu_api 地址或令牌变了，旧选集不再对应同一个库，不能当有效旧选择沿用。
        var chosenCustom = string.Equals(customConnection, _customConnection, StringComparison.Ordinal) ? _customEpisode : null;
        var retainedEmptySource = previousMode != mode && mode == DanmakuSourceMode.DanmuApi
            && chosenCustom is not null && _customCount == 0;
        _customConnection = customConnection;
        CancelRequests();
        _comments = [];
        _dandanEpisode = null;
        _customEpisode = null;
        _fetched = false;
        _dandanCount = 0;
        _customCount = 0;
        _label = "";
        _warning = "";
        ClearCandidates();
        _sourceSummary = DanmakuSourceRules.ModeLabel(mode);
        RefreshHeat();
        SetStatus(DefaultStatus);
        _transfer++;
        _ = ClearLayerAsync();
        Log.Info("danmaku", $"弹幕连接变更：来源={_sourceSummary}，关联弹幕={_settings.Danmaku.WithRelated}，"
            + $"danmu_api={(string.IsNullOrWhiteSpace(_settings.Danmaku.DanmuApiBaseUrl) ? "未配置" : "已配置")}，"
            + $"旧令牌={(_settings.Danmaku.HasLegacyDanmuApiToken() ? "待清除" : "无")}");
        RaiseSnapshotState();
        if (!Available || _nowPlaying is not { } current) return;
        _ = PingAsync();
        var selections = new List<DanmakuSelection>(2);
        if (chosenDandan is not null && DanmakuSourceRules.Includes(mode, DanmakuSource.DandanPlay))
            selections.Add(new DanmakuSelection(DanmakuSource.DandanPlay, chosenDandan));
        if (chosenCustom is not null && DanmakuSourceRules.Includes(mode, DanmakuSource.DanmuApi))
            selections.Add(new DanmakuSelection(DanmakuSource.DanmuApi, chosenCustom));
        if (selections.Count > 0)
        {
            if ((expanded || retainedEmptySource) && _settings.Danmaku.AutoMatch && DanmakuMatchRules.CanAutoMatch(current))
                _ = MatchAddedSourcesAsync(current, selections);
            else _ = LoadSourcesAsync(selections);
        }
        else if (_settings.Danmaku.AutoMatch && DanmakuMatchRules.CanAutoMatch(current))
        {
            _ = MatchAddedSourcesAsync(current, []);
        }
    }

    private async Task ScheduleStylePushAsync()
    {
        _stylePush?.Cancel();
        _stylePush?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _stylePush = cancellation;
        var token = cancellation.Token;
        var snapshot = _host.Playback;
        try
        {
            await StylePushDelay(token).ConfigureAwait(true);
            if (_host.IsCurrentPlayback(snapshot) && Available) await PushAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 连接/来源模式变化后为新增来源补齐选择的最小匹配通道：保留有效旧选择，仅对缺少的来源做一次
    /// 标题/TMDB/文件名匹配。完整的自动匹配级联、事实缓存、镜像兜底与已保存匹配恢复由后续工单扩展。
    /// </summary>
    private async Task MatchAddedSourcesAsync(EmbyItem item, IReadOnlyList<DanmakuSelection> keep)
    {
        if (!Available) return;
        BeginSearch(CancellationToken.None, out var token, out var request);
        var snapshot = _host.Playback;
        var retained = keep.Where(selection => DanmakuSourceRules.Includes(_settings.Danmaku.Source, selection.Source)
            && SourceReady(selection.Source)).ToList();
        var wantDandan = DanmakuSourceRules.Includes(_settings.Danmaku.Source, DanmakuSource.DandanPlay)
            && SourceReady(DanmakuSource.DandanPlay)
            && retained.All(selection => selection.Source != DanmakuSource.DandanPlay);
        var wantCustom = DanmakuSourceRules.Includes(_settings.Danmaku.Source, DanmakuSource.DanmuApi)
            && SourceReady(DanmakuSource.DanmuApi)
            && retained.All(selection => selection.Source != DanmakuSource.DanmuApi);
        if (!wantDandan && !wantCustom)
        {
            if (retained.Count > 0) await LoadSourcesAsync(retained).ConfigureAwait(true);
            return;
        }
        bool Current() => _host.IsCurrentPlayback(snapshot) && request == _searchRequest && Available;
        SetStatus("正在匹配新增来源弹幕…");
        try
        {
            var title = DanmakuMatchRules.Title(item);
            var episode = DanmakuMatchRules.EpisodeNumber(item);
            DandanPlayEpisode? dandanMatch = null;
            DandanPlayEpisode? customMatch = null;
            if (wantDandan)
            {
                var tmdb = await CurrentTmdbAsync(item, token).ConfigureAwait(true);
                if (!Current()) return;
                if (tmdb is not null)
                {
                    var (byTmdb, tmdbError, _) = await SearchSourceAsync(title, episode, null, null,
                        DanmakuSource.DandanPlay, token, tmdb).ConfigureAwait(true);
                    if (!Current()) return;
                    if (tmdbError.Length == 0)
                        dandanMatch = DanmakuMatchRules.UniqueTmdbMatch(item, byTmdb.Episodes, byTmdb.HasMore,
                            null, false, item.SeriesName);
                }
                if (dandanMatch is null && title.Trim().Length >= 2)
                {
                    var (byTitle, titleError, _) = await SearchSourceAsync(title, episode, null, null,
                        DanmakuSource.DandanPlay, token).ConfigureAwait(true);
                    if (!Current()) return;
                    if (titleError.Length == 0)
                        dandanMatch = DanmakuMatchRules.UniqueMatch(item, byTitle.Episodes, byTitle.HasMore,
                            item.SeriesName, null);
                }
            }
            if (wantCustom)
            {
                var matched = await _client.MatchAsync(DanmakuMatchRules.MatchFileName(item), token).ConfigureAwait(true);
                if (!Current()) return;
                var (rows, ambiguous) = DanmakuMatchRules.ConfirmCandidates(item, matched.Episodes,
                    DanmakuMatchRules.ReferenceYear(item), item.SeriesName, null, filenameMatch: true);
                if (!matched.HasMore && !ambiguous && rows.Count == 1) customMatch = rows[0];
                if (customMatch is null && title.Trim().Length >= 2)
                {
                    var (searched, searchError, _) = await SearchSourceAsync(title, episode,
                        item.ParentIndexNumber is > 1 ? item.ParentIndexNumber : null, null,
                        DanmakuSource.DanmuApi, token).ConfigureAwait(true);
                    if (!Current()) return;
                    if (searchError.Length == 0 && !searched.HasMore)
                    {
                        var (confirmed, bad) = DanmakuMatchRules.ConfirmCandidates(item, searched.Episodes,
                            DanmakuMatchRules.ReferenceYear(item), item.SeriesName, null);
                        if (!bad && confirmed.Count == 1) customMatch = confirmed[0];
                    }
                }
            }
            if (!Current()) return;
            var selections = new List<DanmakuSelection>(retained);
            if (dandanMatch is not null) selections.Add(new DanmakuSelection(DanmakuSource.DandanPlay, dandanMatch));
            if (customMatch is not null) selections.Add(new DanmakuSelection(DanmakuSource.DanmuApi, customMatch));
            if (selections.Count > 0)
            {
                await LoadSourcesAsync(selections).ConfigureAwait(true);
                return;
            }
            const string reason = "新增弹幕来源匹配失败：没有找到唯一匹配；可打开弹幕面板手动搜索。";
            ReportLoadFailure(request, reason, reason);
        }
        catch (OperationCanceledException) { }
        catch (DandanPlayException error)
        {
            if (_host.IsCurrentPlayback(snapshot)) ReportLoadFailure(request, error.Message, error.Message);
        }
    }
}
