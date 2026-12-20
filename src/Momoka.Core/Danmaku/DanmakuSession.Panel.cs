using System.Globalization;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Diagnostics;

namespace Momoka.Danmaku;

public sealed partial class DanmakuSession
{
    private const string PanelLogCategory = "danmaku";

    private readonly SemaphoreSlim _panelPush = new(1, 1);
    private string _panelContext = "";
    private DanmakuPlaybackSnapshot _panelPlayback;
    private long? _panelFile;
    private int _panelConnection;
    private bool _panelActive;
    private bool _panelChangingSource;
    private bool _panelBusy;
    private bool _panelOpenPending;
    private string _panelMessage = "";
    /// <summary>面板「自动填充」按钮可用的首播日期；打开面板时算一次，不参与默认值或自动匹配。</summary>
    private string _panelAutoDate = "";
    private CancellationTokenSource? _panelSearch;
    private int _panelRequest;
    private int _panelCandidatesVersion;
    private IReadOnlyList<DandanPlayEpisode> _panelResults = [];
    private DanmakuSource _panelResultSource;
    private string _panelResultId = "";
    private IReadOnlyList<string> _panelFonts = [];

    private bool PanelCurrent(string context) => _panelActive
        && context == _panelContext && _host.Playback.HeadlessPlayback && Available && _host.Playback.IsPlaying
        && _panelConnection == _connectionVersion
        && _panelFile == _host.Playback.ActiveFileGeneration
        && _host.IsCurrentPlayback(_panelPlayback);

    /// <summary>独占管线用户请求打开原生弹幕面板；脚本未就绪时等待当前文件握手后补开。</summary>
    public async Task OpenPanelAsync()
    {
        if (!_host.Playback.HeadlessPlayback || !Available || !_host.Playback.IsPlaying) return;
        CancelPanelSearch();
        _panelContext = Guid.NewGuid().ToString("N");
        _panelPlayback = _host.Playback;
        _panelFile = _host.Playback.ActiveFileGeneration;
        _panelConnection = _connectionVersion;
        _panelActive = true;
        _panelBusy = false;
        _panelMessage = "";
        _panelResults = _candidates;
        _panelCandidatesVersion = _candidatesVersion;
        _panelResultSource = _candidatesSource;
        _panelResultId = Guid.NewGuid().ToString("N");
        _panelFonts = [_settings.Danmaku.FontFamily];
        var context = _panelContext;
        _panelOpenPending = _serial <= 0;
        try
        {
            string autoDate;
            try { autoDate = await EntryAirDateAsync(_lifetime.Token).ConfigureAwait(true); }
            catch (OperationCanceledException) { return; }
            if (!PanelCurrent(context)) return;
            _panelAutoDate = autoDate;
            if (_panelOpenPending) await PingAsync().ConfigureAwait(true);
            else await PushPanelStateAsync(open: true).ConfigureAwait(true);
            if (PanelCurrent(context)) _ = LoadPanelFontsAsync(context);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Warn(PanelLogCategory, "独占弹幕面板未能打开", error); }
    }

    private void NativePanelReady()
    {
        if (!_panelOpenPending || _serial <= 0 || !PanelCurrent(_panelContext)) return;
        _panelOpenPending = false;
        _ = PushPanelStateAsync(open: true);
    }

    private async Task LoadPanelFontsAsync(string context)
    {
        try
        {
            var catalogue = await _host.GetFontsAsync(_lifetime.Token).ConfigureAwait(true);
            if (!PanelCurrent(context)) return;
            _panelFonts = catalogue.Families.Select(family => family.Name)
                .Prepend(_settings.Danmaku.FontFamily).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            await PushPanelStateAsync().ConfigureAwait(true);
        }
        catch (Exception error) { Log.Warn(PanelLogCategory, "独占弹幕面板字体列表未能更新", error); }
    }

    private void CancelPanelSearch()
    {
        _panelRequest++;
        _panelSearch?.Cancel();
        _panelSearch?.Dispose();
        _panelSearch = null;
    }

    private void InvalidateNativePanel()
    {
        if (!_panelActive) return;
        CancelPanelSearch();
        _panelActive = false;
        _panelOpenPending = false;
        _panelBusy = false;
        _panelResults = [];
        _panelResultId = "";
        _ = PushPanelStateAsync();
    }

    private void RefreshNativePanel()
    {
        if (!_panelActive || _panelChangingSource) return;
        if (!PanelCurrent(_panelContext)) InvalidateNativePanel();
        else
        {
            // 自动零弹幕兜底可能在面板打开后才完成，保持与集成面板的候选刷新一致。
            if (!_panelBusy && _panelCandidatesVersion != _candidatesVersion)
            {
                _panelCandidatesVersion = _candidatesVersion;
                if (_candidates.Count > 0 && DanmakuSourceRules.AvailableSources(_settings).Contains(_candidatesSource))
                {
                    _panelResults = _candidates;
                    _panelResultSource = _candidatesSource;
                    _panelResultId = Guid.NewGuid().ToString("N");
                }
            }
            _ = PushPanelStateAsync();
        }
    }

    private async Task<bool> PushPanelStateAsync(bool open = false)
    {
        var context = _panelContext;
        if (context.Length == 0 || !_host.Playback.HeadlessPlayback || !_host.IsCurrentPlayback(_panelPlayback)) return false;
        try
        {
            await _panelPush.WaitAsync(_lifetime.Token).ConfigureAwait(true);
            try
            {
                if (_disposed || context != _panelContext || !_host.Playback.HeadlessPlayback
                    || !_host.IsCurrentPlayback(_panelPlayback)) return false;
                var available = PanelCurrent(context);
                var state = BuildPanelState(context, available, open && available);
                return await _host.DispatchAsync(new DanmakuCommand.PanelState(
                    _panelPlayback.Generation, _panelFile, state)).ConfigureAwait(true);
            }
            finally { _panelPush.Release(); }
        }
        catch (OperationCanceledException) { return false; }
        catch (ObjectDisposedException) { return false; }
        catch (Exception error) { Log.Warn(PanelLogCategory, "独占弹幕面板状态未能更新", error); return false; }
    }

    private DanmakuPanelState BuildPanelState(string context, bool available, bool open)
    {
        var settings = _settings.Danmaku;
        var mode = settings.Source;
        var official = SourceReady(DanmakuSource.DandanPlay);
        var custom = SourceReady(DanmakuSource.DanmuApi);
        List<DanmakuPanelOption> sourceModes = [];
        if (official || mode == DanmakuSourceMode.DandanPlay) sourceModes.Add(new(0, "弹弹play"));
        if (custom || mode == DanmakuSourceMode.DanmuApi) sourceModes.Add(new(1, "danmu_api"));
        if (official && custom || mode == DanmakuSourceMode.Both) sourceModes.Add(new(2, "两者合并"));
        // 仅复制外观白名单；连接地址、旧令牌及其他本机凭据不会进入 Lua。
        return new DanmakuPanelState(
            context,
            _serial,
            open,
            available,
            _panelMessage.Length > 0 ? _panelMessage : Status,
            mode,
            sourceModes,
            [.. SearchSources().Select(source => new DanmakuPanelOption((int)source.Source, source.Label))],
            new DanmakuPanelPreferences(
                settings.Show,
                settings.ScaleWithWindow,
                settings.AvoidSubtitles,
                settings.PreventOverlap,
                settings.SpeedSyncPlayback,
                settings.Bold,
                settings.Scroll,
                settings.Top,
                settings.Bottom,
                settings.Color,
                settings.Deduplicate,
                settings.Opacity,
                settings.FontSize,
                settings.Speed,
                settings.Area,
                settings.Density,
                settings.DensityMode,
                settings.BorderStyle,
                settings.FontFamily,
                settings.BlockedWords),
            new DanmakuPanelDefaults(
                SearchTitle,
                SearchEpisode,
                SearchSeason,
                // 首播日期不预填；这里只给「自动填充」按钮取值，手输与自动填充后的值才随搜索下发。
                _panelAutoDate,
                SearchTmdb?.Id.ToString(CultureInfo.InvariantCulture) ?? "",
                SearchIsMovie),
            _panelFonts,
            [.. _panelResults.Select(result => new DanmakuPanelResult(
                result.AnimeTitle,
                string.Join(" · ", new[] { result.EpisodeTitle,
                    result.Season is { } season ? $"第 {season} 季" : "", result.AirDate ?? "" }.Where(text => text.Length > 0))))],
            _panelResultSource,
            _panelResultId,
            _panelBusy);
    }

    /// <summary>处理独占原生面板提交的白名单动作；归属不符时直接丢弃。</summary>
    public async Task HandlePanelRequestAsync(DanmakuPanelRequest request)
    {
        if (!PanelCurrent(request.Context)) return;
        var operation = _panelRequest;
        try
        {
            _panelMessage = "";
            switch (request.Action)
            {
                case "close":
                    InvalidateNativePanel();
                    return;
                case "set":
                    ApplyPanelSetting(request);
                    break;
                case "cancelSearch":
                    CancelPanelSearch();
                    _panelResults = [];
                    _panelResultId = Guid.NewGuid().ToString("N");
                    _panelBusy = false;
                    break;
                case "restore":
                    ChangePreferences(settings => settings.RestoreAppearance());
                    break;
                case "search":
                    await SearchPanelAsync(request).ConfigureAwait(true);
                    return;
                case "load":
                    if (request.ResultId != _panelResultId || request.Index is not { } index
                        || index < 1 || index > _panelResults.Count || _panelBusy) return;
                    var episode = _panelResults[index - 1];
                    var source = _panelResultSource;
                    var loadRequest = ++_panelRequest;
                    operation = loadRequest;
                    var loadConnection = _connectionVersion;
                    _panelBusy = true;
                    await PushPanelStateAsync().ConfigureAwait(true);
                    if (!PanelCurrent(request.Context) || loadRequest != _panelRequest
                        || loadConnection != _connectionVersion) return;
                    await LoadAsync(episode, source).ConfigureAwait(true);
                    if (!PanelCurrent(request.Context) || loadRequest != _panelRequest
                        || loadConnection != _connectionVersion) return;
                    _panelBusy = false;
                    break;
            }
            if (PanelCurrent(request.Context)) await PushPanelStateAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (!PanelCurrent(request.Context) || operation != _panelRequest) return;
            _panelBusy = false;
            await PushPanelStateAsync().ConfigureAwait(true);
        }
        catch (Exception error)
        {
            Log.Warn(PanelLogCategory, "独占弹幕面板操作未能完成", error);
            if (!PanelCurrent(request.Context) || operation != _panelRequest) return;
            _panelBusy = false;
            _panelMessage = "弹幕操作失败，请稍后重试。";
            await PushPanelStateAsync().ConfigureAwait(true);
        }
    }

    private void ApplyPanelSetting(DanmakuPanelRequest request)
    {
        var value = request.Value;
        bool? flag = value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
        double? number = value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var parsed) && double.IsFinite(parsed) ? parsed : null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        Action<DanmakuSettings>? change = request.Key switch
        {
            "show" when flag is { } setting => settings => settings.Show = setting,
            "scaleWithWindow" when flag is { } setting => settings => settings.ScaleWithWindow = setting,
            "avoidSubtitles" when flag is { } setting => settings => settings.AvoidSubtitles = setting,
            "preventOverlap" when flag is { } setting => settings => settings.PreventOverlap = setting,
            "speedSyncPlayback" when flag is { } setting => settings => settings.SpeedSyncPlayback = setting,
            "bold" when flag is { } setting => settings => settings.Bold = setting,
            "scroll" when flag is { } setting => settings => settings.Scroll = setting,
            "top" when flag is { } setting => settings => settings.Top = setting,
            "bottom" when flag is { } setting => settings => settings.Bottom = setting,
            "color" when flag is { } setting => settings => settings.Color = setting,
            "deduplicate" when flag is { } setting => settings => settings.Deduplicate = setting,
            "opacity" when number is >= 10 and <= 100 => settings => settings.Opacity = number.Value,
            "fontSize" when number is >= 20 and <= 64 => settings => settings.FontSize = number.Value,
            "speed" when number is >= 0.5 and <= 2 => settings => settings.Speed = number.Value,
            "area" when number is >= 25 and <= 100 => settings => settings.Area = number.Value,
            "density" when number is >= 10 and <= 100 && number == Math.Truncate(number.Value) => settings => settings.Density = (int)number.Value,
            "densityMode" when number is >= 0 and <= 2 && number == Math.Truncate(number.Value) => settings => settings.DensityMode = (int)number.Value,
            "borderStyle" when number is >= 0 and <= 2 && number == Math.Truncate(number.Value) => settings => settings.BorderStyle = (int)number.Value,
            "fontFamily" when text is { Length: > 0 and <= 128 } && !text.Any(character => char.IsControl(character) || character is '{' or '}' or '\\')
                => settings => settings.FontFamily = text,
            "blockedWords" when text is { Length: <= 4000 } => settings => settings.BlockedWords = text,
            _ => null
        };
        if (request.Key != "sourceMode")
        {
            if (change is not null) ChangePreferences(change);
            return;
        }
        if (number is not (>= 0 and <= 2) || number != Math.Truncate(number.Value)) return;
        var mode = (DanmakuSourceMode)(int)number.Value;
        if (mode == _settings.Danmaku.Source) return;
        if (mode == DanmakuSourceMode.DandanPlay && !SourceReady(DanmakuSource.DandanPlay)
            || mode == DanmakuSourceMode.DanmuApi && !SourceReady(DanmakuSource.DanmuApi)
            || mode == DanmakuSourceMode.Both && !SourceReady(DanmakuSource.DandanPlay) && !SourceReady(DanmakuSource.DanmuApi))
        {
            _panelMessage = "该弹幕来源尚未配置，请先在应用设置中完成连接配置。";
            return;
        }
        CancelPanelSearch();
        _panelResults = [];
        _panelResultId = Guid.NewGuid().ToString("N");
        _panelBusy = false;
        _panelChangingSource = true;
        try { ChangePreferences(settings => settings.Source = mode); }
        finally { _panelChangingSource = false; }
        _panelConnection = _connectionVersion;
    }

    private async Task SearchPanelAsync(DanmakuPanelRequest input)
    {
        var source = (DanmakuSource)input.Source!.Value;
        if (!DanmakuSourceRules.AvailableSources(_settings).Contains(source)) return;
        int? season = null;
        DanmakuAirDate? airDate = null;
        DandanPlayTmdbId? tmdb = null;
        var episode = SearchIsMovie ? null : input.Episode.Trim();
        var byTmdb = input.MatchMode == "tmdb" || input.MatchMode.Length == 0 && !string.IsNullOrWhiteSpace(input.Tmdb);
        if (source == DanmakuSource.DandanPlay && byTmdb)
        {
            if (!int.TryParse(input.Tmdb.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                _panelMessage = "TMDB ID 请输入正整数，或切换到片名匹配。";
                await PushPanelStateAsync().ConfigureAwait(true);
                return;
            }
            tmdb = new(id, SearchIsMovie);
        }
        if (source == DanmakuSource.DanmuApi)
        {
            if (!SearchIsMovie && !string.IsNullOrWhiteSpace(input.Season))
            {
                if (!int.TryParse(input.Season.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSeason) || parsedSeason is < 0 or > 99)
                {
                    _panelMessage = "季数请输入 0～99 的整数，留空表示不限。";
                    await PushPanelStateAsync().ConfigureAwait(true);
                    return;
                }
                season = parsedSeason;
            }
            if (!string.IsNullOrWhiteSpace(input.AirDate))
            {
                if (!DanmakuAirDate.TryParse(input.AirDate, out var parsedDate))
                {
                    _panelMessage = "首播日期请输入 YYYY-MM-DD 或年份，留空表示不限。";
                    await PushPanelStateAsync().ConfigureAwait(true);
                    return;
                }
                airDate = parsedDate;
            }
        }
        CancelPanelSearch();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _panelSearch = cancellation;
        var request = _panelRequest;
        var connection = _connectionVersion;
        _panelResults = [];
        _panelResultSource = source;
        _panelResultId = Guid.NewGuid().ToString("N");
        _panelBusy = true;
        _panelMessage = "正在搜索弹幕…";
        await PushPanelStateAsync().ConfigureAwait(true);
        bool Current() => PanelCurrent(input.Context) && request == _panelRequest
            && connection == _connectionVersion;
        try
        {
            if (!Current()) return;
            var matches = await SearchSourcesAsync(input.Title, episode, season, airDate, tmdb,
                only: [source], cancellationToken: cancellation.Token).ConfigureAwait(true);
            if (!Current()) return;
            _panelResults = matches.Where(batch => batch.Source == source).SelectMany(batch => batch.Result.Episodes).ToArray();
            _panelMessage = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn(PanelLogCategory, "独占弹幕搜索未能完成", error);
            if (Current()) _panelMessage = "搜索弹幕失败，请稍后重试。";
        }
        finally
        {
            if (ReferenceEquals(_panelSearch, cancellation)) _panelSearch = null;
            cancellation.Dispose();
            if (Current())
            {
                _panelBusy = false;
                await PushPanelStateAsync().ConfigureAwait(true);
            }
        }
    }
}
