using Momoka.Emby;

namespace Momoka.Danmaku;

public readonly record struct DanmakuSourceSearch(DanmakuSource Source, DandanPlaySearchResult Result);

public sealed partial class DanmakuSession
{
    public Task<DandanPlaySearchResult> SearchAsync(string title, string? episode,
        CancellationToken cancellationToken = default) =>
        SearchAsync(title, episode, null, null, DefaultSearchSource(), cancellationToken);

    public Task<DandanPlaySearchResult> SearchAsync(string title, string? episode, DanmakuSource source,
        CancellationToken cancellationToken = default) =>
        SearchAsync(title, episode, null, null, source, cancellationToken);

    /// <summary>季与首播日期只用于 danmu_api；官方面板可显式填写或清空 TMDB 编号，其他调用保留当前条目编号优先。</summary>
    public async Task<DandanPlaySearchResult> SearchAsync(string title, string? episode, int? season,
        DanmakuAirDate? airDate, DanmakuSource source, CancellationToken cancellationToken = default,
        DandanPlayTmdbId? tmdb = null, bool preferCurrentTmdb = true)
    {
        if (!Available || !_host.Playback.IsPlaying) return DandanPlaySearchResult.Empty;
        if (!DanmakuSourceRules.Includes(_settings.Danmaku.Source, source) || !SourceReady(source))
        {
            SetStatus($"当前弹幕来源未包含或尚未配置 {DanmakuSourceRules.SourceName(source)}。");
            return DandanPlaySearchResult.Empty;
        }
        BeginSearch(cancellationToken, out var token, out var request);
        var snapshot = _host.Playback;
        SetStatus($"正在搜索{DanmakuSourceRules.SourceName(source)}…");
        try
        {
            // 显式输入属于本次搜索；空编号的面板调用不再悄悄补回当前条目编号。
            if (source != DanmakuSource.DandanPlay) tmdb = null;
            if (tmdb is null && preferCurrentTmdb && source == DanmakuSource.DandanPlay && _nowPlaying is { } item)
            {
                var typed = title.Trim();
                if (typed.Length == 0 || string.Equals(typed, SearchTitle.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    tmdb = await CurrentTmdbAsync(item, token).ConfigureAwait(true);
                    if (!StillSearching(snapshot, request)) return DandanPlaySearchResult.Empty;
                }
            }
            if (tmdb is not null) SetStatus("正在按 TMDB 编号搜索弹弹play…");
            var (matches, error, _) = await SearchSourceAsync(title, episode, season, airDate, source, token, tmdb)
                .ConfigureAwait(true);
            if (!StillSearching(snapshot, request)) return DandanPlaySearchResult.Empty;
            if (error.Length > 0)
            {
                SetStatus(error);
                return DandanPlaySearchResult.Empty;
            }
            SetStatus(DescribeSearch(matches, source, tmdb));
            return matches;
        }
        catch (OperationCanceledException) { return DandanPlaySearchResult.Empty; }
    }

    /// <summary>面板搜索：按当前来源模式逐个查询，合并模式把两边的候选和来源身份一起交还，状态只汇总一条。</summary>
    public async Task<IReadOnlyList<DanmakuSourceSearch>> SearchSourcesAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, DandanPlayTmdbId? tmdb, IReadOnlyList<DanmakuSource>? only = null,
        CancellationToken cancellationToken = default)
    {
        if (!Available || !_host.Playback.IsPlaying) return [];
        var sources = only ?? DanmakuSourceRules.AvailableSources(_settings);
        if (sources.Count == 0) return [];
        BeginSearch(cancellationToken, out var token, out var request);
        var snapshot = _host.Playback;
        var found = new List<DanmakuSourceSearch>(sources.Count);
        var parts = new List<string>(sources.Count);
        var any = false;
        SetStatus("正在搜索弹幕…");
        try
        {
            foreach (var source in sources)
            {
                var official = source == DanmakuSource.DandanPlay;
                var name = DanmakuSourceRules.SourceName(source);
                var (matches, error, _) = await SearchSourceAsync(title, episode, official ? null : season,
                    official ? null : airDate, source, token, official ? tmdb : null).ConfigureAwait(true);
                if (!StillSearching(snapshot, request)) return [];
                if (error.Length > 0)
                {
                    parts.Add($"{name}：{error}");
                    continue;
                }
                found.Add(new DanmakuSourceSearch(source, matches));
                any |= matches.Episodes.Count > 0;
                parts.Add(matches.HasMore ? $"{name} 结果过多，请细化片名、集数或编号"
                    : matches.Episodes.Count == 0 ? $"{name} 没有找到对应剧集"
                    : official && tmdb is not null ? $"{name} 按 TMDB 编号找到 {matches.Episodes.Count} 个剧集"
                    : $"{name} 找到 {matches.Episodes.Count} 个剧集" + AirDateNote(matches));
            }
        }
        catch (OperationCanceledException) { return []; }
        SetStatus(string.Join("；", parts) + (any ? "，请选择与当前视频对应的一项。" : "。"));
        return found;
    }

    public void SetCandidates(IReadOnlyList<DandanPlayEpisode> candidates, DanmakuSource source)
    {
        _candidates = candidates;
        _candidatesSource = source;
        _candidatesVersion++;
        Raise(nameof(Candidates));
        Raise(nameof(CandidatesSource));
        Raise(nameof(CandidatesVersion));
        RefreshNativePanel();
    }

    private void ClearCandidates()
    {
        _candidates = [];
        _candidatesSource = DanmakuSource.DandanPlay;
        _candidatesVersion++;
        Raise(nameof(Candidates));
        Raise(nameof(CandidatesSource));
        Raise(nameof(CandidatesVersion));
        RefreshNativePanel();
    }

    private void BeginSearch(CancellationToken cancellationToken, out CancellationToken token, out int request)
    {
        _search?.Cancel();
        _search?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _search = cancellation;
        token = cancellation.Token;
        request = ++_searchRequest;
    }

    private bool StillSearching(DanmakuPlaybackSnapshot snapshot, int request) =>
        _host.IsCurrentPlayback(snapshot) && request == _searchRequest && Available;

    private DanmakuSource DefaultSearchSource() =>
        DanmakuSourceRules.IncludesDandanPlay(_settings.Danmaku.Source)
            ? DanmakuSource.DandanPlay
            : DanmakuSource.DanmuApi;

    private static string AirDateNote(DandanPlaySearchResult matches) =>
        matches.AirDateIgnored ? "，首播日期没有匹配到，已忽略日期" : "";

    private static string DescribeSearch(DandanPlaySearchResult matches, DanmakuSource source, DandanPlayTmdbId? tmdb)
    {
        if (tmdb is not null)
        {
            if (matches.HasMore) return "弹弹play 返回了多个候选，请指定集数后重试。";
            if (matches.Episodes.Count == 0) return "弹弹play 按 TMDB 编号没有找到对应剧集，请检查编号或集数后重试。";
            return $"按 TMDB 编号找到 {matches.Episodes.Count} 个剧集（弹弹play），请选择与当前视频对应的一项。";
        }
        if (matches.HasMore) return "搜索结果过多，请输入更完整的片名或指定集数后重试。";
        if (matches.Episodes.Count == 0)
            return $"{DanmakuSourceRules.SourceName(source)} 没有找到对应剧集，请尝试其他片名、季或首播日期。";
        return $"找到 {matches.Episodes.Count} 个剧集（{DanmakuSourceRules.SourceName(source)}），请选择与当前视频对应的一项。"
            + AirDateNote(matches);
    }

    private async Task<(DandanPlaySearchResult Result, string Error, DandanPlayErrorKind Kind)> SearchSourceAsync(
        string title, string? episode, int? season, DanmakuAirDate? airDate, DanmakuSource source,
        CancellationToken token, DandanPlayTmdbId? tmdb = null)
    {
        try
        {
            var result = tmdb is { } id && source == DanmakuSource.DandanPlay
                ? await _client.SearchByTmdbAsync(id, episode, token).ConfigureAwait(true)
                : await _client.SearchAsync(title, episode, season, airDate, source, token).ConfigureAwait(true);
            return (result, "", DandanPlayErrorKind.Other);
        }
        catch (DandanPlayException error) { return (DandanPlaySearchResult.Empty, error.Message, error.Kind); }
    }

    /// <summary>
    /// 当前条目的 TMDB 编号；缺少结构化编号时经宿主回读一次元数据，读取失败只影响编号优先通道，
    /// 调用方仍按标题搜索。
    /// </summary>
    private async Task<DandanPlayTmdbId?> CurrentTmdbAsync(EmbyItem item, CancellationToken cancellationToken)
    {
        if (item.Type == EmbyItemType.Movie)
        {
            var tmdb = DanmakuMatchRules.MovieTmdb(item, allowTitleTag: false);
            if (tmdb is null && item.ProviderIds.Count == 0)
            {
                try
                {
                    var full = await _host.GetItemAsync(item, item.Id,
                        "ProviderIds,ProductionYear,PremiereDate", cancellationToken).ConfigureAwait(true);
                    tmdb = full is null ? null : DanmakuMatchRules.MovieTmdb(full);
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 回读失败只影响编号通道，按标题搜索继续。 */ }
            }
            return tmdb ?? DanmakuMatchRules.MovieTmdb(item);
        }
        if (item.Type != EmbyItemType.Episode || string.IsNullOrWhiteSpace(item.SeriesId)) return null;
        var parent = _parent is { Type: EmbyItemType.Series } candidate
            && string.Equals(candidate.Id, item.SeriesId, StringComparison.Ordinal) && SameParentSource(item, candidate)
                ? candidate : null;
        if (parent is null || parent.ProviderIds.Count == 0)
        {
            try
            {
                var series = await _host.GetItemAsync(item, item.SeriesId, EmbyFields.Browse + ",ProviderIds",
                    cancellationToken).ConfigureAwait(true);
                if (series is not null) return DanmakuMatchRules.SeriesTmdb(series);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 回读失败退回父条目已有年份与剧名。 */ }
        }
        return parent is null ? null : DanmakuMatchRules.SeriesTmdb(parent);
    }
}
