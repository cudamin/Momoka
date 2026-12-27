using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;

namespace Momoka.Danmaku;

/// <summary>
/// 无 UI 的弹幕会话主干：维护播放代次、图层串口握手、搜索/加载/合并、热力快照、防抖样式推送、
/// 窗口形态与设置连接指纹重载。外界只通过 <see cref="IDanmakuPlaybackHost"/> 与它交互。
/// </summary>
public sealed partial class DanmakuSession : IDisposable
{
    private const int StylePushDebounceMilliseconds = 100;

    private readonly DandanPlayClient _client;
    private readonly AppSettings _settings;
    private readonly IDanmakuPlaybackHost _host;
    private readonly CancellationTokenSource _lifetime;

    private bool _disposed;
    private bool _windowFormBig;
    private int _monitorHeight;
    private long _windowRevision;

    private CancellationTokenSource? _load;
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _stylePush;
    private IReadOnlyList<DanmakuComment> _comments = [];
    private IReadOnlyList<DanmakuComment>? _heatSource;
    private DanmakuHeat _heatmap = DanmakuHeat.Empty;
    private double _heatDuration = double.NaN;
    private DandanPlayEpisode? _dandanEpisode;
    private DandanPlayEpisode? _customEpisode;
    private bool _fetched;
    private long _serial;
    private long _previousSerial;
    private long? _fileGeneration;
    private long _transfer;
    private int _request;
    private int _searchRequest;
    private int _dandanCount;
    private int _customCount;
    private double _delay;
    private string _connection = "";
    private string _customConnection = "";
    private int _connectionVersion;
    private string _sourceSummary = "";
    private string _label = "";
    private string _warning = "";
    private (int Request, DanmakuNotice Notice)? _failure;
    private int _loadFailureRequest = -1;
    private int _notifiedRequest;
    private IReadOnlyList<DandanPlayEpisode> _candidates = [];
    private DanmakuSource _candidatesSource = DanmakuSource.DandanPlay;
    private int _candidatesVersion;
    private DanmakuSourceMode _sourceMode;
    private bool _autoMatch;
    private EmbyItem? _nowPlaying;
    private EmbyItem? _parent;
    private string _status;

    public DanmakuSession(DandanPlayClient client, AppSettings settings, IDanmakuPlaybackHost host,
        CancellationToken lifetimeToken = default, DanmakuMatchStore? matches = null)
    {
        _client = client;
        _settings = settings;
        _host = host;
        Matches = matches;
        _lifetime = lifetimeToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken)
            : new CancellationTokenSource();
        _sourceMode = settings.Danmaku.Source;
        _autoMatch = settings.Danmaku.AutoMatch;
        _connection = ConnectionFingerprint();
        _customConnection = CustomConnectionFingerprint();
        _sourceSummary = DanmakuSourceRules.ModeLabel(settings.Danmaku.Source);
        _status = DefaultStatus;
    }

    /// <summary>会话状态变化时通知宿主；参数对应公开只读属性名。</summary>
    public event Action<string>? PropertyChanged;

    /// <summary>防抖等待入口；测试可替换为确定性栅栏，生产默认延迟 100 毫秒。</summary>
    internal Func<CancellationToken, Task> StylePushDelay { get; set; } =
        static token => Task.Delay(StylePushDebounceMilliseconds, token);

    internal int HeatRecomputations { get; private set; }

    internal int SearchRequest => _searchRequest;

    /// <summary>换片时启动的已保存匹配恢复或自动匹配；测试可等待它完成。</summary>
    internal Task? StartupTask { get; private set; }

    /// <summary>设置变化时启动的自动匹配；测试可等待它完成。</summary>
    internal Task? SettingsTask { get; private set; }

    /// <summary>手动选过的弹幕库按媒体条目缓存；为空时本机不保存也不复用。</summary>
    public DanmakuMatchStore? Matches { get; set; }

    public DanmakuSettings Preferences => _settings.Danmaku;
    public string Status => _status;
    public IReadOnlyList<DanmakuComment> Comments => _comments;
    public DanmakuHeat Heatmap => _heatmap;
    public bool Available => DanmakuSourceRules.IsAvailable(_settings) && _host.Playback.CanRender;
    public bool Shown => _settings.Danmaku.Show;
    public bool HeatVisible => Available && Shown && _settings.Danmaku.ShowHeatmap && !_heatmap.IsEmpty;
    public bool SendSupported => DanmakuSourceRules.CanSend(_settings.Danmaku.Source);
    public DandanPlayEpisode? DandanEpisode => _dandanEpisode;
    public DandanPlayEpisode? DanmuApiEpisode => _customEpisode;
    public bool Fetched => _fetched;
    public int DandanCount => _dandanCount;
    public int DanmuApiCount => _customCount;
    public string Label => _label;
    public string Warning => _warning;
    public string SourceSummary => _sourceSummary;
    public double Delay => _delay;
    public IReadOnlyList<DandanPlayEpisode> Candidates => _candidates;
    public DanmakuSource CandidatesSource => _candidatesSource;
    public int CandidatesVersion => _candidatesVersion;
    public int ConnectionVersion => _connectionVersion;
    public long Serial => _serial;
    public long PreviousSerial => _previousSerial;
    public long Transfer => _transfer;
    public bool WindowFormBig => _windowFormBig;
    public int MonitorHeight => _monitorHeight;
    public long WindowRevision => _windowRevision;
    public string SearchTitle => _nowPlaying is { } item ? DanmakuMatchRules.Title(item) : "";
    public string SearchEpisode => _nowPlaying is { } item ? DanmakuMatchRules.EpisodeNumber(item) ?? "" : "";
    public string SearchSeason => _nowPlaying is { Type: EmbyItemType.Episode, ParentIndexNumber: int season } && season > 0
        ? season.ToString(CultureInfo.InvariantCulture) : "";
    public bool SearchIsMovie => _nowPlaying?.Type == EmbyItemType.Movie;
    public DandanPlayTmdbId? SearchTmdb => _nowPlaying is { } item
        ? item.Type == EmbyItemType.Movie ? DanmakuMatchRules.MovieTmdb(item)
            : item.Type == EmbyItemType.Episode && _parent is { Type: EmbyItemType.Series } parent
                && string.Equals(item.SeriesId, parent.Id, StringComparison.Ordinal) && SameParentSource(item, parent)
                    ? DanmakuMatchRules.SeriesTmdb(parent) : null
        : null;

    public string DefaultStatus =>
        $"弹幕来源：{DanmakuSourceRules.ModeLabel(_settings.Danmaku.Source)}；搜索作品后选择对应剧集。";

    public bool SourceReady(DanmakuSource source) => DanmakuSourceRules.IsSourceReady(_settings, source);

    public IReadOnlyList<DanmakuSourceOption> SearchSources() =>
        [.. DanmakuSourceRules.AvailableSources(_settings)
            .Select(source => new DanmakuSourceOption(DanmakuSourceRules.SourceName(source), source))];

    private static bool SameParentSource(EmbyItem item, EmbyItem parent) =>
        item.Source is null && parent.Source is null
        || item.Source is { } source && parent.Source is { } parentSource
            && ReferenceEquals(source.UserStateOwner, parentSource.UserStateOwner);

    /// <summary>
    /// 换片/重置会话：推进文件代次并维护上一文件序号。同窗换片只保留上一序号用来丢弃迟到旧握手；
    /// 新起的播放器后端文件代次不前进，序号从头计。
    /// </summary>
    public void Reset(EmbyItem? item, EmbyItem? parent = null)
    {
        if (_disposed) return;
        InvalidateNativePanel();
        _nowPlaying = item;
        _parent = parent;
        CancelRequests();
        var fileGeneration = _host.Playback.ActiveFileGeneration;
        _previousSerial = fileGeneration is { } currentFile && _fileGeneration is { } previousFile
            && currentFile > previousFile ? _serial : 0;
        _fileGeneration = fileGeneration;
        _serial = 0;
        _transfer++;
        _comments = [];
        _dandanEpisode = null;
        _customEpisode = null;
        _fetched = false;
        RefreshHeat();
        _delay = 0;
        _dandanCount = 0;
        _customCount = 0;
        _label = "";
        _warning = "";
        ClearCandidates();
        _sourceSummary = DanmakuSourceRules.ModeLabel(_settings.Danmaku.Source);
        _sourceMode = _settings.Danmaku.Source;
        _autoMatch = _settings.Danmaku.AutoMatch;
        _connection = ConnectionFingerprint();
        _customConnection = CustomConnectionFingerprint();
        _connectionVersion++;
        Raise(nameof(ConnectionVersion));
        ResetInput();
        RaiseSnapshotState();
        SetStatus(DefaultStatus);
        StartupTask = null;
        if (item is not null && Available)
        {
            _ = PingAsync();
            StartupTask = StartRemembered(item) ?? (_autoMatch ? AutoMatchAsync(item) : null);
        }
    }

    public void OnScriptReady(long serial)
    {
        if (!Available || serial <= 0) return;
        // file-loaded 与 ping 回执可能连着到，序号相同：只补可见性与失败提示，不重复推送整库。
        if (serial == _serial)
        {
            NativePanelReady();
            _ = PushVisibilityAsync();
            _ = PushInputStateAsync();
            ShowFailureNotice();
            return;
        }
        // 同窗换片时旧文件的 ping 回执可能比新文件的 start-file 先到；序号没有前进就不是这一集的图层。
        if (serial < _serial || (_serial == 0 && serial <= _previousSerial)) return;
        _serial = serial;
        _previousSerial = serial;
        Raise(nameof(Serial));
        Raise(nameof(PreviousSerial));
        NativePanelReady();
        _ = PushVisibilityAsync();
        _ = PushInputStateAsync();
        ShowFailureNotice();
        if (_fetched) _ = PushAsync();
    }

    public void OnScriptLoaded(string receipt)
    {
        var parts = receipt.Split(':');
        if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var serial)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var transfer)
            || serial != _serial || transfer != _transfer || !Available) return;
        if (_failure?.Request == _searchRequest || _loadFailureRequest == _searchRequest) return;
        var label = _label.Length > 0 ? _label : "当前视频";
        SetStatus($"{_sourceSummary} · 已加载 {parts[2]} 条弹幕 · {label}"
            + (_warning.Length > 0 ? $"；{_warning}" : ""));
    }

    /// <summary>播放器外壳就绪时补推当前可见性与输入栏状态；不改弹幕序号，也不重发已加载图层。</summary>
    public void PushOverlayState()
    {
        if (_disposed) return;
        _ = PushVisibilityAsync();
        _ = PushInputStateAsync();
    }

    /// <summary>保留失败原因并通知一次；搜索或播放身份变化前一直可见。</summary>
    public void ReportLoadFailure(int request, string status, string notice, bool matchFailed = false)
    {
        _failure = (request, new DanmakuNotice(DanmakuNoticeLevel.Warning, notice, matchFailed));
        _loadFailureRequest = request;
        SetStatus(status);
        ShowFailureNotice();
    }

    public void Toggle()
    {
        if (!Available) return;
        _settings.Danmaku.Show = !_settings.Danmaku.Show;
        _host.BroadcastPreferences();
        Raise(nameof(Shown));
        Raise(nameof(HeatVisible));
        RefreshInput();
        _ = PushVisibilityAsync();
    }

    public void NudgeDelay(double delta)
    {
        if (!Available) return;
        _delay = Math.Clamp(_delay + delta, -300, 300);
        Raise(nameof(Delay));
        _ = ScheduleStylePushAsync();
        _ = _host.DispatchAsync(new DanmakuCommand.ShowText(
            $"弹幕延迟：{_delay.ToString("+0.0;-0.0;0", CultureInfo.InvariantCulture)} 秒", 1200));
    }

    /// <summary>同步宿主窗口形态与显示器高度；只有集成管线使用宿主窗口，独占视频窗在另一块屏幕。</summary>
    public void SetWindowForm(bool big, int monitorHeight)
    {
        if (!_host.Playback.PictureInHostWindow) return;
        var resolvedMonitorHeight = monitorHeight is >= 480 and <= 10000 ? monitorHeight : _monitorHeight;
        if (_windowFormBig == big && _monitorHeight == resolvedMonitorHeight) return;
        _windowFormBig = big;
        _monitorHeight = resolvedMonitorHeight;
        var revision = ++_windowRevision;
        Raise(nameof(WindowFormBig));
        Raise(nameof(MonitorHeight));
        Raise(nameof(WindowRevision));
        var playback = _host.Playback;
        if (Available && playback.CanControl)
            _ = _host.DispatchAsync(new DanmakuCommand.WindowForm(big, resolvedMonitorHeight, revision));
    }

    /// <summary>按当前已加载评论与媒体时长增量重算热力快照；两者都没变时直接返回。</summary>
    public void RefreshHeat()
    {
        var duration = _host.Playback.Duration;
        if (ReferenceEquals(_heatSource, _comments) && _heatDuration.Equals(duration)) return;
        _heatSource = _comments;
        _heatDuration = duration;
        HeatRecomputations++;
        _heatmap = DanmakuHeat.Build(_comments, duration);
        Raise(nameof(Heatmap));
        Raise(nameof(HeatVisible));
    }

    private void RaiseSnapshotState()
    {
        Raise(nameof(Available));
        Raise(nameof(Shown));
        Raise(nameof(HeatVisible));
        Raise(nameof(SendSupported));
        Raise(nameof(Comments));
        Raise(nameof(Heatmap));
        Raise(nameof(DandanEpisode));
        Raise(nameof(DanmuApiEpisode));
        Raise(nameof(Fetched));
        Raise(nameof(DandanCount));
        Raise(nameof(DanmuApiCount));
        Raise(nameof(Label));
        Raise(nameof(Warning));
        Raise(nameof(SourceSummary));
        Raise(nameof(Delay));
        Raise(nameof(Transfer));
        Raise(nameof(Serial));
        Raise(nameof(PreviousSerial));
    }

    private void Raise(string property) => PropertyChanged?.Invoke(property);

    private void SetStatus(string value)
    {
        if (string.Equals(_status, value, StringComparison.Ordinal)) return;
        _status = value;
        Raise(nameof(Status));
        RefreshNativePanel();
    }

    private Task<bool> PingAsync() => _host.DispatchAsync(new DanmakuCommand.Ping());

    private Task<bool> ClearLayerAsync() => _host.DispatchAsync(new DanmakuCommand.Clear(_serial, _transfer));

    private async Task<bool> PushVisibilityAsync()
    {
        if (!_host.Playback.HeadlessPlayback) return false;
        var available = await _host.DispatchAsync(new DanmakuCommand.Visibility(Available)).ConfigureAwait(true);
        await _host.DispatchAsync(new DanmakuCommand.Shown(Shown)).ConfigureAwait(true);
        return available;
    }

    private void ShowFailureNotice()
    {
        if (_failure is not { } failure || failure.Request != _searchRequest || _notifiedRequest == failure.Request) return;
        if (failure.Notice.MatchFailed && !_settings.Danmaku.ShowMatchFailureNotice)
        {
            // 保留面板原因。即使独占图层稍后才就绪，重新开启提示也不补发已静音的失败。
            _notifiedRequest = failure.Request;
            return;
        }
        if (!Available || !Shown) return;
        var playback = _host.Playback;
        if (playback.HeadlessPlayback && (_serial <= 0 || !playback.CanControl
            || _fileGeneration != playback.ActiveFileGeneration)) return;
        _notifiedRequest = failure.Request;
        if (playback.HeadlessPlayback)
            _ = ShowHeadlessFailureAsync(failure.Request, failure.Notice.Message, playback.Generation, _fileGeneration);
        else _host.Notify(failure.Notice);
    }

    private async Task ShowHeadlessFailureAsync(int request, string notice, long generation, long? fileGeneration)
    {
        var sent = await _host.DispatchAsync(new DanmakuCommand.ShowText(notice, 2500,
            new DanmakuFileTarget(generation, fileGeneration))).ConfigureAwait(true);
        if (!sent && _notifiedRequest == request) _notifiedRequest = 0;
    }

    private int CancelSearch()
    {
        var request = ++_searchRequest;
        _search?.Cancel();
        return request;
    }

    private void CancelRequests()
    {
        _request++;
        _searchRequest++;
        _failure = null;
        _loadFailureRequest = -1;
        _load?.Cancel();
        _load?.Dispose();
        _load = null;
        _search?.Cancel();
        _search?.Dispose();
        _search = null;
        _stylePush?.Cancel();
        _stylePush?.Dispose();
        _stylePush = null;
    }

    private string ConnectionFingerprint() =>
        $"{Available}\n{_settings.Danmaku.WithRelated}\n{_settings.Danmaku.Source}\n"
        + $"{_settings.Danmaku.DanmuApiBaseUrl}\n{_settings.Danmaku.ProtectedDanmuApiToken}";

    private string CustomConnectionFingerprint() =>
        $"{_settings.Danmaku.DanmuApiBaseUrl}\n{_settings.Danmaku.ProtectedDanmuApiToken}";

    public void Dispose()
    {
        if (_disposed) return;
        InvalidateNativePanel();
        CancelPanelSearch();
        _disposed = true;
        _send?.Cancel();
        _send?.Dispose();
        _send = null;
        CancelRequests();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
