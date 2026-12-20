namespace Momoka.Danmaku;

public readonly record struct DanmakuSelection(DanmakuSource Source, DandanPlayEpisode Episode);

public readonly record struct DanmakuLoadResult(DandanPlayEpisode? EmptyDanmuApiEpisode, string? Error);

public sealed partial class DanmakuSession
{
    private readonly record struct LoadOwner(DanmakuPlaybackSnapshot Playback, int ConnectionVersion,
        int SearchRequest, int LoadRequest, CancellationToken Token, bool Fallback);

    public Task LoadAsync(DandanPlayEpisode episode) => LoadAsync(episode, DanmakuSource.DandanPlay);

    public async Task LoadAsync(DandanPlayEpisode episode, DanmakuSource source)
    {
        if (!Available || !_host.Playback.IsPlaying) return;
        if (!DanmakuSourceRules.Includes(_settings.Danmaku.Source, source) || !SourceReady(source))
        {
            SetStatus($"当前弹幕来源未包含或尚未配置 {DanmakuSourceRules.SourceName(source)}。");
            return;
        }
        var snapshot = _host.Playback;
        var result = await LoadSourcesAsync([new DanmakuSelection(source, episode)]).ConfigureAwait(true);
        // 只有用户手动选择并成功加载后才记住；自动匹配、恢复与零条兜底都不覆盖手动记录。
        if (result is not null && _fetched && _host.IsCurrentPlayback(snapshot) && Available)
            Remember(episode, source);
    }

    /// <summary>按来源选择列表拉取并合并弹幕；来源身份贯穿读取、条数统计与结果摘要。</summary>
    public Task<DanmakuLoadResult?> LoadSourcesAsync(IReadOnlyList<DanmakuSelection> selections,
        CancellationToken cancellationToken = default)
    {
        if (!Available || !_host.Playback.IsPlaying || selections.Count == 0)
            return Task.FromResult<DanmakuLoadResult?>(null);
        return LoadSourcesCoreAsync(selections, BeginLoad(cancellationToken));
    }

    private async Task<DanmakuLoadResult?> LoadSourcesCoreAsync(IReadOnlyList<DanmakuSelection> selections,
        LoadOwner owner)
    {
        if (!Available || !_host.Playback.IsPlaying || selections.Count == 0) return null;
        bool Current() => IsCurrentLoad(owner);
        if (!Current()) return null;

        _comments = [];
        _dandanEpisode = null;
        _customEpisode = null;
        _fetched = false;
        RefreshHeat();
        _dandanCount = 0;
        _customCount = 0;
        _label = selections[0].Episode.Label;
        _warning = "";
        _sourceSummary = string.Join(" + ",
            selections.Select(selection => DanmakuSourceRules.SourceName(selection.Source)));
        ResetInput(preserveDraft: true);
        _transfer++;
        SetStatus($"正在加载{_sourceSummary} 弹幕：{_label}…");
        await ClearLayerAsync().ConfigureAwait(true);
        if (!Current()) return null;

        var collected = new List<DanmakuComment>();
        var counts = new List<string>();
        var failures = new List<string>();
        var sources = new List<string>();
        var customFailed = false;
        foreach (var selection in selections)
        {
            var source = selection.Source;
            if (!DanmakuSourceRules.Includes(_settings.Danmaku.Source, source)) continue;
            try
            {
                var fetched = await _client.GetCommentsAsync(selection.Episode.EpisodeId,
                        source == DanmakuSource.DandanPlay && _settings.Danmaku.WithRelated, source, owner.Token)
                    .ConfigureAwait(true);
                if (!Current()) return null;
                collected.AddRange(fetched);
                if (source == DanmakuSource.DandanPlay)
                {
                    _dandanEpisode = selection.Episode;
                    _dandanCount = fetched.Count;
                    _label = selection.Episode.Label;
                }
                else
                {
                    _customEpisode = selection.Episode;
                    _customCount = fetched.Count;
                    if (_dandanEpisode is null) _label = selection.Episode.Label;
                }
                var name = DanmakuSourceRules.SourceName(source);
                counts.Add($"{name} {fetched.Count} 条");
                sources.Add(name);
            }
            catch (OperationCanceledException) { return null; }
            catch (DandanPlayException error)
            {
                if (!Current()) return null;
                var name = DanmakuSourceRules.SourceName(source);
                failures.Add(error.Message.StartsWith(name, StringComparison.Ordinal)
                    ? error.Message : $"{name}：{error.Message}");
                if (source == DanmakuSource.DanmuApi) customFailed = true;
            }
        }
        if (!Current()) return null;
        if (counts.Count == 0)
        {
            var reason = failures.Count > 0 ? string.Join("；", failures) : null;
            _loadFailureRequest = owner.SearchRequest;
            _fetched = false;
            Raise(nameof(Fetched));
            SetStatus(reason ?? "没有加载到弹幕。");
            return new DanmakuLoadResult(null, reason);
        }

        _comments = DanmakuComments.Combine(collected);
        _fetched = true;
        RefreshHeat();
        _sourceSummary = string.Join(" + ", sources);
        _warning = failures.Count > 0 ? string.Join("；", failures) : "";
        SetStatus($"来源：{string.Join(" + ", counts)} · {_label}"
            + (_warning.Length > 0 ? $"；{_warning}" : ""));
        var empty = !customFailed && _customCount == 0 ? _customEpisode : null;
        Raise(nameof(Comments));
        Raise(nameof(DandanEpisode));
        Raise(nameof(DanmuApiEpisode));
        Raise(nameof(Fetched));
        Raise(nameof(DandanCount));
        Raise(nameof(DanmuApiCount));
        Raise(nameof(Label));
        Raise(nameof(Warning));
        Raise(nameof(SourceSummary));
        Raise(nameof(Transfer));
        RefreshInput();
        if (_serial == 0)
        {
            SetStatus("弹幕已下载，正在等待播放器图层就绪…");
            await PingAsync().ConfigureAwait(true);
        }
        else await PushAsync().ConfigureAwait(true);
        return Current() ? new DanmakuLoadResult(empty, failures.Count > 0 ? _warning : null) : null;
    }

    /// <summary>把当前已加载评论过滤、按 128 条分片推给图层；每次异步恢复点都核对播放代次与传输代数。</summary>
    public Task PushAsync()
    {
        if (_disposed || !Available || !_fetched || _serial <= 0) return Task.CompletedTask;
        return PushSnapshotAsync(_comments);
    }

    /// <summary>推送指定评论快照；生产由 PushAsync 调用，测试可传入可控枚举来暂停后台过滤。</summary>
    internal async Task PushSnapshotAsync(IReadOnlyList<DanmakuComment> comments)
    {
        if (_disposed || !Available || _serial <= 0) return;
        var snapshot = _host.Playback;
        if (!snapshot.CanControl) return;
        var serial = _serial;
        var transfer = ++_transfer;
        var filter = DanmakuFilter.From(_settings.Danmaku);
        bool Current() => _host.IsCurrentPlayback(snapshot) && serial == _serial && transfer == _transfer && Available;
        async Task<bool> SendAsync(DanmakuCommand command)
        {
            if (!Current()) return false;
            var done = await _host.DispatchAsync(command).ConfigureAwait(true);
            if (!done && Current() && _failure?.Request != _searchRequest)
                SetStatus("弹幕图层未能更新，请重新加载弹幕或重开播放。");
            return done && Current();
        }
        IReadOnlyList<DanmakuCommand> chunks;
        try
        {
            // 过滤和分片扫四万条；交给后台线程，别在拖动样式或换片时占住 UI。
            chunks = await Task.Run(() => BuildChunks(comments, filter, serial, transfer), _lifetime.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException) { return; }
        if (!Current()) return;
        // 过滤期间可能切了全屏或显示器，Begin 必须带发送当拍的窗口状态和修订号。
        var live = _host.Playback;
        var integrated = live.PictureInHostWindow;
        var options = DanmakuRenderOptions.From(_settings.Danmaku, _delay, live.PlayingWithSvp,
            integrated && _windowFormBig, integrated ? _monitorHeight : 0, integrated ? _windowRevision : 0);
        if (!await SendAsync(new DanmakuCommand.Begin(serial, transfer, options)).ConfigureAwait(true)) return;
        foreach (var chunk in chunks)
            if (!await SendAsync(chunk).ConfigureAwait(true)) return;
        await SendAsync(new DanmakuCommand.Commit(serial, transfer)).ConfigureAwait(true);
    }

    private static IReadOnlyList<DanmakuCommand> BuildChunks(IReadOnlyList<DanmakuComment> comments, DanmakuFilter filter,
        long serial, long transfer) =>
        [.. DanmakuComments.Filter(comments, filter).Chunk(128)
            .Select(chunk => (DanmakuCommand)new DanmakuCommand.Chunk(serial, transfer, chunk.ToArray()))];

    private LoadOwner BeginLoad(CancellationToken cancellationToken, bool fallback = false)
    {
        var playback = _host.Playback;
        var version = _connectionVersion;
        var searchRequest = CancelSearch();
        _load?.Cancel();
        _load?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _load = cancellation;
        return new LoadOwner(playback, version, searchRequest, ++_request, cancellation.Token, fallback);
    }

    private bool IsCurrentLoad(LoadOwner owner) => Available && _host.Playback.IsPlaying
        && _host.IsCurrentPlayback(owner.Playback) && !owner.Token.IsCancellationRequested
        && owner.ConnectionVersion == _connectionVersion && owner.LoadRequest == _request
        && (!owner.Fallback || owner.SearchRequest == _searchRequest);

    private bool IsCurrentFallbackLoad(LoadOwner owner) => owner.Fallback && IsCurrentLoad(owner);
}
