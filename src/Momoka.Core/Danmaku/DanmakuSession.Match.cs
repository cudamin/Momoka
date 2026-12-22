using System.Globalization;
using Momoka.Diagnostics;
using Momoka.Emby;

namespace Momoka.Danmaku;

public sealed partial class DanmakuSession
{
    private const int MatchFactCacheLimit = 64;

    private readonly record struct DanmakuMatchFacts(int? Year, DandanPlayTmdbId? Tmdb,
        string? SeriesTitle, string? SeasonTitle);

    private readonly Dictionary<string, (int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle)> _seriesFacts = [];
    private readonly Dictionary<string, (string? Title, string? Premiere)> _seasons = [];

    /// <summary>「自动填充」草稿值：电影取自身首播，单集取所属剧首播；续季只取该季条目首播，缺失时留空。</summary>
    public async Task<string> EntryAirDateAsync(CancellationToken cancellationToken = default)
    {
        if (!Available || _nowPlaying is not { } item) return "";
        cancellationToken.ThrowIfCancellationRequested();
        if (item.Type == EmbyItemType.Episode && item.ParentIndexNumber is > 1
            && !string.IsNullOrWhiteSpace(item.SeriesId))
        {
            var season = await SeasonFactsAsync(item, item.SeriesId, item.ParentIndexNumber.Value, cancellationToken)
                .ConfigureAwait(true);
            return season.Premiere ?? "";
        }
        var work = item.Type == EmbyItemType.Episode && _parent is { Type: EmbyItemType.Series } parent
            && string.Equals(item.SeriesId, parent.Id, StringComparison.Ordinal)
                ? parent : item;
        if (work.PremiereDate is { } date) return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (work.ProductionYear is { } year && year > 0) return year.ToString(CultureInfo.InvariantCulture);
        if (!ReferenceEquals(work, item))
        {
            if (item.PremiereDate is { } episodeDate)
                return episodeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (item.ProductionYear is { } episodeYear && episodeYear > 0)
                return episodeYear.ToString(CultureInfo.InvariantCulture);
        }
        return "";
    }

    /// <summary>手动选择并成功加载后才记住；自动匹配、恢复与零条兜底都不覆盖手动记录。</summary>
    private void Remember(DandanPlayEpisode episode, DanmakuSource source)
    {
        if (Matches is not { } store || _nowPlaying is not { } item) return;
        var identity = DanmakuMatchStore.SourceIdentity(source, _settings.Danmaku.DanmuApiBaseUrl);
        if (identity is null) return;
        store.Save(new(DanmakuMatchKey.For(item), source, identity, episode, DateTimeOffset.UtcNow));
    }

    /// <summary>已保存手动匹配优先；来源模式、地址或配置已变时不复用但保留原记录。</summary>
    private Task? StartRemembered(EmbyItem item)
    {
        if (Matches is not { } store) return null;
        var saved = store.Find(DanmakuMatchKey.For(item));
        if (saved is null) return null;
        var identity = DanmakuMatchStore.SourceIdentity(saved.Source, _settings.Danmaku.DanmuApiBaseUrl);
        if (identity is null || !string.Equals(saved.SourceIdentity, identity, StringComparison.Ordinal)) return null;
        if (!DanmakuSourceRules.Includes(_settings.Danmaku.Source, saved.Source)
            || !DanmakuSourceRules.IsSourceReady(_settings, saved.Source)) return null;
        return RestoreRememberedAsync(item, saved);
    }

    private async Task RestoreRememberedAsync(EmbyItem item, DanmakuManualMatch saved)
    {
        var snapshot = _host.Playback;
        SetStatus($"正在恢复已保存的弹幕匹配：{saved.Episode.Label}…");
        var result = await LoadSourcesAsync([new DanmakuSelection(saved.Source, saved.Episode)]).ConfigureAwait(true);
        // 同一视频也可能已经手动重选。失去加载归属时不能借旧请求的失败状态删除新记录。
        if (result is null || !_host.IsCurrentPlayback(snapshot) || _fetched) return;
        Matches?.Remove(saved.MediaKey);
        if (_settings.Danmaku.AutoMatch)
        {
            SetStatus("已保存的弹幕匹配无法加载，已清除并重新匹配。");
            await AutoMatchAsync(item).ConfigureAwait(true);
        }
        else SetStatus("已保存的弹幕匹配无法加载，已清除；请手动搜索。");
    }

    /// <summary>
    /// 双源自动匹配：弹弹play 依次走 TMDB 编号、片名与完整结果下的全剧目录；danmu_api 走文件名与作品搜索。
    /// 成功后记录所属剧与续季事实，加载零条时继续尝试同作品其它平台镜像。
    /// </summary>
    public async Task AutoMatchAsync(EmbyItem item, IReadOnlyList<DanmakuSelection>? keep = null,
        CancellationToken cancellationToken = default)
    {
        if (!DanmakuMatchRules.CanAutoMatch(item))
        {
            var unsupportedType = item.Type is not (EmbyItemType.Episode or EmbyItemType.Movie);
            var reason = unsupportedType
                ? "当前媒体类型不参与自动匹配"
                : item.ParentIndexNumber == 0
                    ? "特别篇不进行自动匹配"
                    : "剧集季号或集号缺失，不进行自动匹配";
            var skippedStatus = unsupportedType
                ? "当前媒体类型不参与自动匹配，可打开弹幕面板手动搜索。"
                : "特别篇或季集信息缺失时请手动搜索并选择弹幕库，避免串集。";
            SetStatus(skippedStatus);
            Log.Info("danmaku", $"弹幕自动匹配未进行：{reason}（{DanmakuMatchRules.Title(item)}，"
                + $"类型 {item.Type}，季 {item.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "无"}，"
                + $"集 {item.IndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "无"}）；请手动搜索");
            if (!unsupportedType)
                ReportLoadFailure(CancelSearch(), skippedStatus,
                    "弹幕未自动匹配：特别篇或集号缺失，请打开弹幕面板手动搜索。", matchFailed: true);
            return;
        }
        if (!Available) return;

        BeginSearch(cancellationToken, out var token, out var request);
        var snapshot = _host.Playback;
        bool Current() => _host.IsCurrentPlayback(snapshot) && request == _searchRequest && Available;
        SetStatus("正在匹配弹幕…");
        try
        {
            // 扩充来源时保留用户已经选好的旧来源，只给新加入的一边补匹配。
            var kept = new List<DanmakuSelection>(2);
            if (keep is not null)
                foreach (var selection in keep)
                    if (DanmakuSourceRules.Includes(_settings.Danmaku.Source, selection.Source)
                        && DanmakuSourceRules.IsSourceReady(_settings, selection.Source)) kept.Add(selection);
            var dandanReady = !kept.Any(selection => selection.Source == DanmakuSource.DandanPlay)
                && DanmakuSourceRules.IsSourceReady(_settings, DanmakuSource.DandanPlay)
                && DanmakuSourceRules.IncludesDandanPlay(_settings.Danmaku.Source);
            var customReady = !kept.Any(selection => selection.Source == DanmakuSource.DanmuApi)
                && DanmakuSourceRules.IsSourceReady(_settings, DanmakuSource.DanmuApi)
                && DanmakuSourceRules.IncludesDanmuApi(_settings.Danmaku.Source);
            var facts = new DanmakuMatchFacts(null, null, null, null);
            if (dandanReady || customReady) facts = await SeriesFactsAsync(item, token).ConfigureAwait(true);
            if (!Current()) return;

            var title = DanmakuMatchRules.MatchTitle(item, facts.SeriesTitle);
            var episode = DanmakuMatchRules.EpisodeNumber(item);
            var dandanError = "";
            var dandanTmdbError = "";
            var dandanHasMore = false;
            var dandanCandidates = 0;
            var retryByTitle = true;
            var dandanTrace = new List<string>(3);
            var customTrace = new List<string>(3);
            DandanPlayEpisode? dandanMatch = null;
            if (dandanReady)
            {
                // 优先 TMDB 编号：媒体库与弹弹play 的译名不一致时标题搜不到，编号仍能确认作品。
                if (facts.Tmdb is { } tmdb)
                {
                    var (byTmdb, tmdbError, tmdbKind) = await SearchSourceAsync(title, episode, null, null,
                        DanmakuSource.DandanPlay, token, tmdb).ConfigureAwait(true);
                    if (!Current()) return;
                    if (tmdbError.Length == 0)
                    {
                        dandanHasMore = byTmdb.HasMore;
                        dandanCandidates = byTmdb.Episodes.Count;
                        dandanTrace.Add(CandidateDigest("TMDB 通道", byTmdb.Episodes, byTmdb.HasMore));
                        dandanMatch = DanmakuMatchRules.UniqueTmdbMatch(item, byTmdb.Episodes, byTmdb.HasMore,
                            facts.SeasonTitle, seriesTitle: facts.SeriesTitle);
                    }
                    else
                    {
                        // 编号通道的失败保留下来给日志；片名通道成功时状态不引用它，免得把已回退的通道说成失败。
                        dandanTmdbError = tmdbError;
                        dandanTrace.Add("TMDB 通道出错：" + tmdbError);
                        // 限流、鉴权、超时和网络失败换标题再搜只会再耗一次配额或等待，只有其它错误才值得换通道。
                        retryByTitle = tmdbKind == DandanPlayErrorKind.Other;
                    }
                }
                if (dandanMatch is null && retryByTitle && title.Trim().Length >= 2)
                {
                    var (byTitle, titleError, _) = await SearchSourceAsync(title, episode, null, null,
                        DanmakuSource.DandanPlay, token).ConfigureAwait(true);
                    if (!Current()) return;
                    if (titleError.Length == 0)
                    {
                        dandanHasMore |= byTitle.HasMore;
                        dandanCandidates += byTitle.Episodes.Count;
                        dandanTrace.Add(CandidateDigest("片名通道", byTitle.Episodes, byTitle.HasMore));
                        dandanMatch = DanmakuMatchRules.UniqueMatch(item, byTitle.Episodes, byTitle.HasMore,
                            facts.SeriesTitle, facts.SeasonTitle);
                        dandanError = "";
                    }
                    else
                    {
                        dandanError = titleError;
                        dandanTrace.Add("片名通道出错：" + titleError);
                    }
                }

                // 弹弹play 的集数筛选按自己的分季编号搜索。全剧连续编号可能只写在剧集标题里。
                // 常规搜索都未命中时才按剧编号或已知剧名展开目录，并要求能从标题核对当前集数。
                var hasSeriesTitle = !string.IsNullOrWhiteSpace(item.SeriesName) || !string.IsNullOrWhiteSpace(facts.SeriesTitle);
                if (dandanMatch is null && episode is not null
                    && (facts.Tmdb is not null || hasSeriesTitle && title.Trim().Length >= 2)
                    && !dandanHasMore && dandanTmdbError.Length == 0 && dandanError.Length == 0)
                {
                    var (catalog, catalogError, _) = await SearchSourceAsync(title, null, null, null,
                        DanmakuSource.DandanPlay, token, facts.Tmdb).ConfigureAwait(true);
                    if (!Current()) return;
                    dandanHasMore = catalog.HasMore;
                    if (catalogError.Length == 0) dandanTrace.Add(CandidateDigest("目录通道", catalog.Episodes, catalog.HasMore));
                    if (facts.Tmdb is not null)
                    {
                        dandanTmdbError = catalogError;
                        if (catalogError.Length > 0) dandanTrace.Add("目录通道出错：" + catalogError);
                        dandanMatch = DanmakuMatchRules.UniqueTmdbMatch(item, catalog.Episodes, catalog.HasMore,
                            facts.SeasonTitle, requireExplicitNumber: true, seriesTitle: facts.SeriesTitle);
                    }
                    else
                    {
                        dandanError = catalogError;
                        if (catalogError.Length > 0) dandanTrace.Add("目录通道出错：" + catalogError);
                        dandanMatch = DanmakuMatchRules.UniqueMatch(item, catalog.Episodes, catalog.HasMore,
                            facts.SeriesTitle, facts.SeasonTitle, requireExplicitNumber: true);
                    }
                }
            }

            var officialError = dandanError.Length > 0 ? dandanError : dandanTmdbError;
            DandanPlayEpisode? customMatch = null;
            var customError = "";
            var customNoMatch = false;
            if (customReady)
            {
                try
                {
                    var matched = await _client.MatchAsync(
                            DanmakuMatchRules.MatchFileName(item, facts.Year, facts.SeriesTitle), token)
                        .ConfigureAwait(true);
                    if (!Current()) return;
                    var (confirmed, _) = DanmakuMatchRules.ConfirmCandidates(item, matched.Episodes, facts.Year,
                        facts.SeriesTitle, facts.SeasonTitle, filenameMatch: true);
                    customTrace.Add(CandidateDigest("文件名通道", matched.Episodes, matched.HasMore));
                    if (!matched.HasMore) customMatch = confirmed.FirstOrDefault();

                    // 按作品复核没有确认的文件名结果以及续季。搜索发现歧义时不再借用文件名结果。
                    if (title.Trim().Length is >= 2 and <= 120 && (customMatch is null
                        || item.Type == EmbyItemType.Episode && item.ParentIndexNumber is > 1))
                    {
                        var (alternative, error, unconfirmedCandidates, trace) = await SearchDanmuApiCandidateAsync(
                            item, title, episode, facts, searchCatalog: customMatch is null, token).ConfigureAwait(true);
                        customTrace.Add(trace);
                        if (alternative is not null || unconfirmedCandidates) customMatch = alternative;
                        if (customMatch is null) customError = error;
                    }
                    if (customMatch is null && customError.Length == 0)
                    {
                        customNoMatch = matched.Episodes.Count == 0 && !matched.HasMore;
                        customError = customNoMatch ? "danmu_api 没有找到匹配。"
                            : "danmu_api 匹配到的作品或季集无法唯一确认，请手动搜索。";
                    }
                }
                catch (DandanPlayException error) { customError = error.Message; }
            }
            if (!Current()) return;

            var selections = new List<DanmakuSelection>(2);
            selections.AddRange(kept);
            if (dandanMatch is not null) selections.Add(new(DanmakuSource.DandanPlay, dandanMatch));
            if (customMatch is not null) selections.Add(new(DanmakuSource.DanmuApi, customMatch));
            var subject = $"模式 {DanmakuSourceRules.ModeLabel(_settings.Danmaku.Source)}，条目「{item.Name}」"
                + $"搜索「{title}」季 {item.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "无"} "
                + $"集 {episode ?? "无"} TMDB {facts.Tmdb?.Id.ToString(CultureInfo.InvariantCulture) ?? "无"}";
            if (selections.Count > 0)
            {
                Log.Info("danmaku", $"弹幕自动匹配成功：{subject}；采用 "
                    + string.Join("；", selections.Select(selection =>
                        $"{DanmakuSourceRules.SourceName(selection.Source)} {EpisodeDigest(selection.Episode)}"))
                    + ChannelTrace(dandanTrace, customTrace));
                var owner = BeginLoad(CancellationToken.None, fallback: true);
                var load = await LoadSourcesCoreAsync(selections, owner).ConfigureAwait(true);
                if (!IsCurrentFallbackLoad(owner)) return;
                string? emptyReason = null;
                if (load is { EmptyDanmuApiEpisode: { } empty })
                {
                    if (!dandanReady && !customReady)
                        facts = await SeriesFactsAsync(item, owner.Token).ConfigureAwait(true);
                    emptyReason = await EmptyFallbackAsync(item, owner, empty, facts).ConfigureAwait(true);
                    if (!IsCurrentFallbackLoad(owner)) return;
                }
                var missing = keep is not null && (dandanReady && dandanMatch is null || customReady && customMatch is null)
                    ? dandanReady && dandanMatch is null ? "弹弹play：" + (officialError.Length > 0 ? officialError : "没有找到唯一匹配")
                        : "danmu_api：" + (customError.Length > 0 ? customError : "没有找到唯一匹配")
                    : null;
                var loadFailure = load?.Error is { } sourceError && !_fetched ? sourceError : null;
                var report = emptyReason is not null ? emptyReason
                    : missing is not null ? $"新增弹幕来源匹配失败：{missing}；可打开弹幕面板手动搜索。"
                    : loadFailure;
                if (report is null && !_fetched && keep is null)
                    report = "弹幕加载失败：" + (loadFailure ?? "所选弹幕来源没有返回可用内容。");
                if (report is not null)
                    ReportLoadFailure(owner.SearchRequest, report, $"弹幕加载提示：{report}；可打开弹幕面板手动搜索。",
                        matchFailed: missing is not null || emptyReason is not null);
                return;
            }

            var notes = new List<string>(2);
            if (officialError.Length > 0) notes.Add(officialError);
            else if (dandanHasMore) notes.Add("搜索结果过多，请输入更完整的片名或指定集数后重试。");
            else if (dandanCandidates > 0) notes.Add("弹弹play 有多个可能的结果，请手动搜索并选择对应剧集。");
            if (customError.Length > 0) notes.Add(customError);
            var dandanReasons = new List<string>(4);
            if (!dandanReady) dandanReasons.Add("未包含或未就绪");
            else
            {
                if (dandanTmdbError.Length > 0) dandanReasons.Add("TMDB 通道出错：" + dandanTmdbError);
                if (dandanError.Length > 0) dandanReasons.Add("片名通道出错：" + dandanError);
                if (officialError.Length == 0)
                {
                    if (dandanHasMore) dandanReasons.Add("结果过多");
                    else if (dandanCandidates > 0) dandanReasons.Add($"候选 {dandanCandidates} 个但无法唯一对应");
                    else if (retryByTitle && title.Trim().Length < 2) dandanReasons.Add("片名不足 2 个字符，未发片名搜索");
                    else dandanReasons.Add("没有匹配");
                }
            }
            var customReasons = new List<string>(2);
            if (!customReady) customReasons.Add("未包含或未就绪");
            else customReasons.Add(customError.Length > 0 ? customError : "没有匹配");
            Log.Warn("danmaku", $"弹幕自动匹配失败：{subject}；"
                + $"弹弹play：{string.Join("，", dandanReasons)}；danmu_api：{string.Join("，", customReasons)}；"
                + $"已保留 {kept.Count} 项" + ChannelTrace(dandanTrace, customTrace));
            // 官方单源检索成功但没有唯一匹配只写日志；界面保持默认提示，不弹警告。
            if (!customReady && dandanReady && officialError.Length == 0
                && dandanTmdbError.Length == 0 && dandanError.Length == 0 && !dandanHasMore)
            {
                SetStatus(DefaultStatus);
                return;
            }
            var failureStatus = notes.Count > 0
                ? string.Join("；", notes)
                : "没有找到对应剧集，请尝试其他片名或留空集数。";
            SetStatus(failureStatus);
            var tried = dandanReady && customReady
                ? "双源"
                : dandanReady ? "弹弹play" : customReady ? "danmu_api" : DanmakuSourceRules.ModeLabel(_settings.Danmaku.Source);
            var headline = officialError.Length > 0 ? officialError
                : customError.Length > 0 && !customNoMatch ? customError
                : dandanHasMore ? "搜索结果过多，请细化片名或集数后重试"
                : customReady && customMatch is null && customNoMatch ? "danmu_api 没有找到匹配"
                : $"{tried}没有找到能唯一对应的剧集";
            ReportLoadFailure(request, failureStatus, headline.Contains("手动搜索")
                ? $"弹幕匹配失败：{headline}"
                : $"弹幕匹配失败：{headline.TrimEnd('。')}；可打开弹幕面板手动搜索。", matchFailed: true);
        }
        catch (OperationCanceledException) { }
    }

    private async Task<(DandanPlayEpisode? Match, string Error, bool UnconfirmedCandidates, string Trace)>
        SearchDanmuApiCandidateAsync(EmbyItem item, string title, string? episode, DanmakuMatchFacts facts,
            bool searchCatalog, CancellationToken token)
    {
        var season = item.ParentIndexNumber is > 1 ? item.ParentIndexNumber : null;
        var (matches, error, _) = await SearchSourceAsync(title, episode, season, null, DanmakuSource.DanmuApi, token)
            .ConfigureAwait(true);
        var trace = CandidateDigest("作品搜索", matches.Episodes, matches.HasMore);
        var confirmation = Confirm(matches);
        if (error.Length == 0 && searchCatalog && episode is not null && !matches.HasMore
            && confirmation.Rows.Count == 0 && !confirmation.Ambiguous)
        {
            (matches, error, _) = await SearchSourceAsync(title, null, season, null, DanmakuSource.DanmuApi, token)
                .ConfigureAwait(true);
            trace += "；" + CandidateDigest("目录搜索", matches.Episodes, matches.HasMore);
            confirmation = Confirm(matches);
        }
        if (error.Length > 0) return (null, error, false, trace + "；出错：" + error);
        if (matches.HasMore) return (null, "danmu_api 搜索结果不完整，请手动搜索。", true, trace);
        if (confirmation.Ambiguous) return (null, "danmu_api 匹配到的作品或季集无法唯一确认，请手动搜索。", true, trace);
        return (confirmation.Rows.FirstOrDefault(), "", false, trace);

        (IReadOnlyList<DandanPlayEpisode> Rows, bool Ambiguous) Confirm(DandanPlaySearchResult result) =>
            DanmakuMatchRules.ConfirmCandidates(item, result.Episodes, facts.Year, facts.SeriesTitle, facts.SeasonTitle);
    }

    private async Task<string?> EmptyFallbackAsync(EmbyItem item, LoadOwner owner, DandanPlayEpisode attempted,
        DanmakuMatchFacts facts)
    {
        if (!IsCurrentFallbackLoad(owner)) return null;
        var bothEmpty = _dandanEpisode is not null && _dandanCount == 0;
        var emptySources = bothEmpty
            ? $"弹弹play 与 danmu_api 匹配到的「{attempted.Label}」都没有弹幕"
            : $"danmu_api 匹配到的「{attempted.Label}」没有弹幕";
        SetStatus($"{emptySources}，正在尝试其他来源行…");
        var (matches, error, _) = await SearchSourceAsync(DanmakuMatchRules.MatchTitle(item, facts.SeriesTitle),
            DanmakuMatchRules.EpisodeNumber(item), null, null, DanmakuSource.DanmuApi, owner.Token).ConfigureAwait(true);
        if (!IsCurrentFallbackLoad(owner)) return null;
        Log.Debug("danmaku", $"零弹幕兜底：搜索 error={error} 候选={matches.Episodes.Count}");
        if (error.Length > 0)
        {
            SetStatus($"{emptySources}；{error}");
            return $"{emptySources}；{error}";
        }
        var candidates = DanmakuMatchRules.Alternatives(item, matches.Episodes, attempted.EpisodeId, facts.Year,
            facts.SeriesTitle, facts.SeasonTitle, matches.HasMore);
        Log.Debug("danmaku", $"零弹幕兜底：year={facts.Year} 同作品候选={candidates.Count}"
            + (candidates.Count > 0 ? $" 首个={candidates[0].EpisodeId}" : ""));
        string? lastError = null;
        if (candidates.Count > 0)
        {
            foreach (var candidate in candidates)
            {
                IReadOnlyList<DanmakuComment> fetched;
                try
                {
                    fetched = await _client.GetCommentsAsync(candidate.EpisodeId, false, DanmakuSource.DanmuApi,
                        owner.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) { return null; }
                catch (DandanPlayException readError)
                {
                    if (!IsCurrentFallbackLoad(owner)) return null;
                    lastError = readError.Message;
                    continue;
                }
                if (!IsCurrentFallbackLoad(owner)) return null;
                Log.Debug("danmaku", $"零弹幕兜底：候选 {candidate.EpisodeId} 读取 {fetched.Count} 条");
                if (fetched.Count > 0)
                {
                    var merged = new List<DanmakuSelection>(2);
                    if (_dandanEpisode is { } dandan)
                        merged.Add(new(DanmakuSource.DandanPlay, dandan));
                    merged.Add(new(DanmakuSource.DanmuApi, candidate));
                    await LoadSourcesCoreAsync(merged, owner).ConfigureAwait(true);
                    return null;
                }
            }
        }
        if (!IsCurrentFallbackLoad(owner)) return null;
        if (_dandanCount > 0) return $"{emptySources}；已保留弹弹play 的现有弹幕。";
        if (matches.HasMore) return $"{emptySources}；备用搜索结果不完整，未自动切换来源行，请手动搜索。";
        if (candidates.Count == 0) return $"{emptySources}，也没有找到同作品的其它来源行；请手动搜索。";
        SetCandidates(candidates, DanmakuSource.DanmuApi);
        return $"{emptySources}；已列出同作品候选，请选择其它来源行。"
            + (lastError is not null ? $"部分候选读取失败：{lastError}。" : "");
    }

    private async Task<DanmakuMatchFacts> SeriesFactsAsync(EmbyItem item, CancellationToken cancellationToken)
    {
        if (item.Type == EmbyItemType.Movie)
        {
            var tmdb = DanmakuMatchRules.MovieTmdb(item, allowTitleTag: false);
            int? hostYear = null;
            if (tmdb is null && item.ProviderIds.Count == 0)
            {
                try
                {
                    var full = await _host.GetItemAsync(item, item.Id, "ProviderIds,ProductionYear,PremiereDate",
                        cancellationToken).ConfigureAwait(true);
                    if (full is not null)
                    {
                        tmdb = DanmakuMatchRules.MovieTmdb(full);
                        hostYear = full.ProductionYear is > 0 ? full.ProductionYear : full.PremiereDate?.Year;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 回读失败只影响编号通道，按标题搜索继续。 */ }
            }
            return new(DanmakuMatchRules.ReferenceYear(item, hostYear),
                tmdb ?? DanmakuMatchRules.MovieTmdb(item), null, null);
        }
        if (item.Type != EmbyItemType.Episode || string.IsNullOrWhiteSpace(item.SeriesId)) return default;

        var parent = _parent is { Type: EmbyItemType.Series } candidate
            && string.Equals(candidate.Id, item.SeriesId, StringComparison.Ordinal) && SameParentSource(item, candidate)
                ? candidate : null;
        var supportsTmdb = item.Source is null || item.Source.Connection.Capabilities.SupportsTmdbRecommendations;
        (int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle) baseFacts;
        if (parent is not null && (parent.ProviderIds.Count > 0 || !supportsTmdb))
        {
            baseFacts = (SeriesYear(parent, item), DanmakuMatchRules.SeriesTmdb(parent), SeriesTitle(parent));
        }
        else
        {
            var key = $"{item.Source?.Key ?? ""}|{item.SeriesId}";
            if (!_seriesFacts.TryGetValue(key, out baseFacts))
            {
                EmbyItem? series = null;
                try
                {
                    series = await _host.GetItemAsync(item, item.SeriesId, EmbyFields.Browse + ",ProviderIds",
                        cancellationToken).ConfigureAwait(true);
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 回读失败只影响编号通道；父条目已有的年份和剧名仍然可用。 */ }
                if (series is not null)
                {
                    baseFacts = (SeriesYear(series, item, parent), DanmakuMatchRules.SeriesTmdb(series), SeriesTitle(series));
                    if (_seriesFacts.Count >= MatchFactCacheLimit) _seriesFacts.Clear();
                    _seriesFacts[key] = baseFacts;
                }
                else
                {
                    baseFacts = (SeriesYear(parent, item), parent is null ? null : DanmakuMatchRules.SeriesTmdb(parent),
                        SeriesTitle(parent));
                }
            }
        }
        var seasonTitle = item.ParentIndexNumber is > 1
            ? (await SeasonFactsAsync(item, item.SeriesId, item.ParentIndexNumber.Value, cancellationToken)
                .ConfigureAwait(true)).Title
            : null;
        return new DanmakuMatchFacts(baseFacts.Year, baseFacts.Tmdb, baseFacts.SeriesTitle, seasonTitle);
    }

    private async Task<(string? Title, string? Premiere)> SeasonFactsAsync(EmbyItem anchor, string seriesId, int season,
        CancellationToken cancellationToken)
    {
        var key = $"{anchor.Source?.Key ?? ""}|{seriesId}|{season.ToString(CultureInfo.InvariantCulture)}";
        if (_seasons.TryGetValue(key, out var cached)) return cached;
        (string? Title, string? Premiere) facts = default;
        try
        {
            var items = await _host.GetSeasonItemsAsync(anchor, seriesId, cancellationToken).ConfigureAwait(true);
            var match = items.FirstOrDefault(seasonItem => seasonItem.IndexNumber == season);
            if (match is not null)
            {
                facts.Title = DanmakuMatchRules.TrySeasonWorkTitle(match.Name, out var work) ? work : null;
                if (match.PremiereDate is { } date)
                    facts.Premiere = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* 季条目读不到只影响「续作换名」与自动填充，按剧本身的老规则继续。 */ }
        if (_seasons.Count >= MatchFactCacheLimit) _seasons.Clear();
        _seasons[key] = facts;
        return facts;
    }

    private static int? SeriesYear(EmbyItem? value, EmbyItem episode, EmbyItem? knownParent = null)
    {
        if (value?.ProductionYear is > 0) return value.ProductionYear;
        if (value?.PremiereDate is { } premiere) return premiere.Year;
        if (knownParent?.ProductionYear is > 0) return knownParent.ProductionYear;
        if (knownParent?.PremiereDate is { } knownPremiere) return knownPremiere.Year;
        return TaggedYear(value?.Name) ?? TaggedYear(knownParent?.Name)
            ?? TaggedYear(episode.SeriesName) ?? TaggedYear(episode.Name);

        int? TaggedYear(string? title) => string.IsNullOrWhiteSpace(title)
            ? null : DanmakuMatchRules.JellyfinTaggedTitleYear(episode, title);
    }

    private static string? SeriesTitle(EmbyItem? value) => string.IsNullOrWhiteSpace(value?.Name) ? null : value.Name;

    private static string EpisodeDigest(DandanPlayEpisode episode) =>
        $"「{episode.AnimeTitle}」{episode.EpisodeTitle}（{episode.EpisodeId}）";

    private static string CandidateDigest(string channel, IReadOnlyList<DandanPlayEpisode> rows, bool hasMore) =>
        $"\n  {channel}{(hasMore ? " [结果过多已截断]" : "")}："
        + (rows.Count == 0 ? "无候选"
            : string.Join("；", rows.Take(5).Select(EpisodeDigest))
                + (rows.Count > 5 ? $" 等 {rows.Count.ToString(CultureInfo.InvariantCulture)} 项" : ""));

    private static string ChannelTrace(List<string> dandan, List<string> custom) =>
        "\n弹弹play 通道：" + (dandan.Count == 0 ? "未执行或保留旧选择" : string.Join("", dandan))
        + "\ndanmu_api 通道：" + (custom.Count == 0 ? "未执行或保留旧选择" : string.Join("", custom));
}
