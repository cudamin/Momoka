using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Diagnostics;
using Momoka.Mpv;

namespace Momoka.Shell.ViewModels;

public sealed partial class PlayerViewModel
{
    private static readonly JsonSerializerOptions DanmakuPanelJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly SemaphoreSlim _nativeDanmakuPanelPush = new(1, 1);
    private string _nativeDanmakuPanelContext = "";
    private InteractionContext _nativeDanmakuPanelPlayback;
    private long? _nativeDanmakuPanelFile;
    private int _nativeDanmakuPanelConnection;
    private bool _nativeDanmakuPanelActive;
    private bool _nativeDanmakuPanelChangingSource;
    private bool _nativeDanmakuPanelBusy;
    private bool _nativeDanmakuPanelOpenPending;
    private string _nativeDanmakuPanelMessage = "";
    /// <summary>面板「自动填充」按钮可用的首播日期；打开面板时算一次，不参与默认值或自动匹配。</summary>
    private string _nativeDanmakuPanelAutoDate = "";
    private CancellationTokenSource? _nativeDanmakuPanelSearch;
    private int _nativeDanmakuPanelRequest;
    private int _nativeDanmakuPanelCandidatesVersion;
    private IReadOnlyList<DandanPlayEpisode> _nativeDanmakuPanelResults = [];
    private DanmakuSource _nativeDanmakuPanelResultSource;
    private string _nativeDanmakuPanelResultId = "";
    private IReadOnlyList<string> _nativeDanmakuPanelFonts = [];

    private bool NativeDanmakuPanelCurrent(string context) => _nativeDanmakuPanelActive
        && context == _nativeDanmakuPanelContext && HeadlessPlayback && DanmakuAvailable && _playback.IsPlaying
        && _nativeDanmakuPanelConnection == DanmakuConnectionVersion
        && _nativeDanmakuPanelFile == _playback.ActiveFileGeneration
        && IsCurrentPlayback(_nativeDanmakuPanelPlayback);

    private async Task OpenNativeDanmakuPanelAsync()
    {
        if (!HeadlessPlayback || !DanmakuAvailable || !_playback.IsPlaying) return;
        CancelNativeDanmakuPanelSearch();
        _nativeDanmakuPanelContext = Guid.NewGuid().ToString("N");
        _nativeDanmakuPanelPlayback = CaptureInteraction();
        _nativeDanmakuPanelFile = _playback.ActiveFileGeneration;
        _nativeDanmakuPanelConnection = DanmakuConnectionVersion;
        _nativeDanmakuPanelActive = true;
        _nativeDanmakuPanelBusy = false;
        _nativeDanmakuPanelMessage = "";
        _nativeDanmakuPanelResults = DanmakuCandidates;
        _nativeDanmakuPanelCandidatesVersion = DanmakuCandidatesVersion;
        _nativeDanmakuPanelResultSource = DanmakuCandidatesSource;
        _nativeDanmakuPanelResultId = Guid.NewGuid().ToString("N");
        _nativeDanmakuPanelFonts = [Settings.Danmaku.FontFamily];
        var context = _nativeDanmakuPanelContext;
        _nativeDanmakuPanelOpenPending = _danmakuSerial <= 0;
        try
        {
            try { _nativeDanmakuPanelAutoDate = await DanmakuEntryAirDateAsync().ConfigureAwait(true); }
            catch (OperationCanceledException) { _nativeDanmakuPanelAutoDate = ""; }
            if (_nativeDanmakuPanelOpenPending) await PingDanmakuAsync().ConfigureAwait(true);
            else await PushNativeDanmakuPanelAsync(open: true).ConfigureAwait(true);
            if (NativeDanmakuPanelCurrent(context)) _ = LoadNativeDanmakuPanelFontsAsync(context);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Warn(Category, "独占弹幕面板未能打开", error); }
    }

    private void NativeDanmakuPanelReady()
    {
        if (!_nativeDanmakuPanelOpenPending || _danmakuSerial <= 0
            || !NativeDanmakuPanelCurrent(_nativeDanmakuPanelContext)) return;
        _nativeDanmakuPanelOpenPending = false;
        _ = PushNativeDanmakuPanelAsync(open: true);
    }

    private async Task LoadNativeDanmakuPanelFontsAsync(string context)
    {
        try
        {
            var catalogue = await DanmakuFontsAsync().ConfigureAwait(true);
            if (!NativeDanmakuPanelCurrent(context)) return;
            _nativeDanmakuPanelFonts = catalogue.Families.Select(family => family.Name)
                .Prepend(Settings.Danmaku.FontFamily).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
        }
        catch (Exception error) { Log.Warn(Category, "独占弹幕面板字体列表未能更新", error); }
    }

    private void CancelNativeDanmakuPanelSearch()
    {
        _nativeDanmakuPanelRequest++;
        _nativeDanmakuPanelSearch?.Cancel();
        _nativeDanmakuPanelSearch?.Dispose();
        _nativeDanmakuPanelSearch = null;
    }

    private void InvalidateNativeDanmakuPanel()
    {
        if (!_nativeDanmakuPanelActive) return;
        CancelNativeDanmakuPanelSearch();
        _nativeDanmakuPanelActive = false;
        _nativeDanmakuPanelOpenPending = false;
        _nativeDanmakuPanelBusy = false;
        _nativeDanmakuPanelResults = [];
        _nativeDanmakuPanelResultId = "";
        _ = PushNativeDanmakuPanelAsync();
    }

    private void RefreshNativeDanmakuPanel()
    {
        if (!_nativeDanmakuPanelActive || _nativeDanmakuPanelChangingSource) return;
        if (!NativeDanmakuPanelCurrent(_nativeDanmakuPanelContext)) InvalidateNativeDanmakuPanel();
        else
        {
            // 自动零弹幕兜底可能在面板打开后才完成，保持与集成面板的候选刷新一致。
            if (!_nativeDanmakuPanelBusy && _nativeDanmakuPanelCandidatesVersion != DanmakuCandidatesVersion)
            {
                _nativeDanmakuPanelCandidatesVersion = DanmakuCandidatesVersion;
                if (DanmakuCandidates.Count > 0 && DanmakuSourceRules.AvailableSources(Settings).Contains(DanmakuCandidatesSource))
                {
                    _nativeDanmakuPanelResults = DanmakuCandidates;
                    _nativeDanmakuPanelResultSource = DanmakuCandidatesSource;
                    _nativeDanmakuPanelResultId = Guid.NewGuid().ToString("N");
                }
            }
            _ = PushNativeDanmakuPanelAsync();
        }
    }

    partial void OnDanmakuStatusChanged(string value) => RefreshNativeDanmakuPanel();

    private async Task<bool> PushNativeDanmakuPanelAsync(bool open = false)
    {
        var context = _nativeDanmakuPanelContext;
        if (context.Length == 0 || !HeadlessPlayback || !IsCurrentPlayback(_nativeDanmakuPanelPlayback)) return false;
        try
        {
            await _nativeDanmakuPanelPush.WaitAsync(_lifetime.Token).ConfigureAwait(true);
            try
            {
                if (context != _nativeDanmakuPanelContext || !HeadlessPlayback
                    || !IsCurrentPlayback(_nativeDanmakuPanelPlayback)) return false;
                var available = NativeDanmakuPanelCurrent(context);
                var settings = Settings.Danmaku;
                // 仅复制外观白名单；连接地址、旧令牌及其他本机凭据不会进入 Lua。
                var payload = JsonSerializer.Serialize(new
                {
                    context,
                    serial = _danmakuSerial,
                    open = open && available,
                    available,
                    status = _nativeDanmakuPanelMessage.Length > 0 ? _nativeDanmakuPanelMessage : DanmakuStatus,
                    sourceMode = (int)settings.Source,
                    sourceModes = NativeDanmakuSourceModes(),
                    sources = DanmakuSearchSources().Select(source => new { id = (int)source.Source, title = source.Label }),
                    preferences = new
                    {
                        show = settings.Show,
                        scaleWithWindow = settings.ScaleWithWindow,
                        avoidSubtitles = settings.AvoidSubtitles,
                        preventOverlap = settings.PreventOverlap,
                        speedSyncPlayback = settings.SpeedSyncPlayback,
                        bold = settings.Bold,
                        scroll = settings.Scroll,
                        top = settings.Top,
                        bottom = settings.Bottom,
                        color = settings.Color,
                        deduplicate = settings.Deduplicate,
                        opacity = settings.Opacity,
                        fontSize = settings.FontSize,
                        speed = settings.Speed,
                        area = settings.Area,
                        density = settings.Density,
                        densityMode = settings.DensityMode,
                        borderStyle = settings.BorderStyle,
                        fontFamily = settings.FontFamily,
                        blockedWords = settings.BlockedWords
                    },
                    defaults = new
                    {
                        title = DanmakuSearchTitle,
                        episode = DanmakuSearchEpisode,
                        season = DanmakuSearchSeason,
                        // 首播日期不预填；这里只给「自动填充」按钮取值，手输与自动填充后的值才随搜索下发。
                        airDate = _nativeDanmakuPanelAutoDate,
                        tmdb = DanmakuSearchTmdb?.Id.ToString(CultureInfo.InvariantCulture) ?? "",
                        isMovie = DanmakuSearchIsMovie
                    },
                    fonts = _nativeDanmakuPanelFonts,
                    results = _nativeDanmakuPanelResults.Select(result => new
                    {
                        title = result.AnimeTitle,
                        hint = string.Join(" · ", new[] { result.EpisodeTitle,
                            result.Season is { } season ? $"第 {season} 季" : "", result.AirDate ?? "" }.Where(text => text.Length > 0))
                    }),
                    resultSource = (int)_nativeDanmakuPanelResultSource,
                    resultId = _nativeDanmakuPanelResultId,
                    busy = _nativeDanmakuPanelBusy
                }, DanmakuPanelJson);
                return await _playback.CommandForActiveFileAsync(_nativeDanmakuPanelPlayback.PlaybackGeneration, _nativeDanmakuPanelFile,
                    "script-message", MpvDanmaku.PanelState, payload).ConfigureAwait(true);
            }
            finally { _nativeDanmakuPanelPush.Release(); }
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) { Log.Warn(Category, "独占弹幕面板状态未能更新", error); return false; }
    }

    private IReadOnlyList<object> NativeDanmakuSourceModes()
    {
        var mode = Settings.Danmaku.Source;
        var official = DanmakuSourceReady(DanmakuSource.DandanPlay);
        var custom = DanmakuSourceReady(DanmakuSource.DanmuApi);
        List<object> choices = [];
        if (official || mode == DanmakuSourceMode.DandanPlay) choices.Add(new { id = 0, title = "弹弹play" });
        if (custom || mode == DanmakuSourceMode.DanmuApi) choices.Add(new { id = 1, title = "danmu_api" });
        if (official && custom || mode == DanmakuSourceMode.Both) choices.Add(new { id = 2, title = "两者合并" });
        return choices;
    }

    private async Task HandleNativeDanmakuPanelAsync(string payload)
    {
        var request = MpvDanmaku.ParsePanelRequest(payload);
        if (request is null || !NativeDanmakuPanelCurrent(request.Context)) return;
        var operation = _nativeDanmakuPanelRequest;
        try
        {
            _nativeDanmakuPanelMessage = "";
            switch (request.Action)
            {
                case "close":
                    InvalidateNativeDanmakuPanel();
                    return;
                case "set":
                    ApplyNativeDanmakuPanelSetting(request);
                    break;
                case "cancelSearch":
                    CancelNativeDanmakuPanelSearch();
                    _nativeDanmakuPanelResults = [];
                    _nativeDanmakuPanelResultId = Guid.NewGuid().ToString("N");
                    _nativeDanmakuPanelBusy = false;
                    break;
                case "restore":
                    ChangeDanmakuPreferences(settings => settings.RestoreAppearance());
                    break;
                case "search":
                    await SearchNativeDanmakuPanelAsync(request).ConfigureAwait(true);
                    return;
                case "load":
                    if (request.ResultId != _nativeDanmakuPanelResultId || request.Index is not { } index
                        || index < 1 || index > _nativeDanmakuPanelResults.Count || _nativeDanmakuPanelBusy) return;
                    var episode = _nativeDanmakuPanelResults[index - 1];
                    var source = _nativeDanmakuPanelResultSource;
                    var loadRequest = ++_nativeDanmakuPanelRequest;
                    operation = loadRequest;
                    var loadConnection = DanmakuConnectionVersion;
                    _nativeDanmakuPanelBusy = true;
                    await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
                    if (!NativeDanmakuPanelCurrent(request.Context) || loadRequest != _nativeDanmakuPanelRequest
                        || loadConnection != DanmakuConnectionVersion) return;
                    await LoadDanmakuAsync(episode, source).ConfigureAwait(true);
                    if (!NativeDanmakuPanelCurrent(request.Context) || loadRequest != _nativeDanmakuPanelRequest
                        || loadConnection != DanmakuConnectionVersion) return;
                    _nativeDanmakuPanelBusy = false;
                    break;
            }
            if (NativeDanmakuPanelCurrent(request.Context)) await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (!NativeDanmakuPanelCurrent(request.Context) || operation != _nativeDanmakuPanelRequest) return;
            _nativeDanmakuPanelBusy = false;
            await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
        }
        catch (Exception error)
        {
            Log.Warn(Category, "独占弹幕面板操作未能完成", error);
            if (!NativeDanmakuPanelCurrent(request.Context) || operation != _nativeDanmakuPanelRequest) return;
            _nativeDanmakuPanelBusy = false;
            _nativeDanmakuPanelMessage = "弹幕操作失败，请稍后重试。";
            await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
        }
    }

    private void ApplyNativeDanmakuPanelSetting(MpvDanmaku.PanelRequest request)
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
            if (change is not null) ChangeDanmakuPreferences(change);
            return;
        }
        if (number is not (>= 0 and <= 2) || number != Math.Truncate(number.Value)) return;
        var mode = (DanmakuSourceMode)(int)number.Value;
        if (mode == Settings.Danmaku.Source) return;
        if (mode == DanmakuSourceMode.DandanPlay && !DanmakuSourceReady(DanmakuSource.DandanPlay)
            || mode == DanmakuSourceMode.DanmuApi && !DanmakuSourceReady(DanmakuSource.DanmuApi)
            || mode == DanmakuSourceMode.Both && !DanmakuSourceReady(DanmakuSource.DandanPlay) && !DanmakuSourceReady(DanmakuSource.DanmuApi))
        {
            _nativeDanmakuPanelMessage = "该弹幕来源尚未配置，请先在应用设置中完成连接配置。";
            return;
        }
        CancelNativeDanmakuPanelSearch();
        _nativeDanmakuPanelResults = [];
        _nativeDanmakuPanelResultId = Guid.NewGuid().ToString("N");
        _nativeDanmakuPanelBusy = false;
        _nativeDanmakuPanelChangingSource = true;
        try { ChangeDanmakuPreferences(settings => settings.Source = mode); }
        finally { _nativeDanmakuPanelChangingSource = false; }
        _nativeDanmakuPanelConnection = DanmakuConnectionVersion;
    }

    private async Task SearchNativeDanmakuPanelAsync(MpvDanmaku.PanelRequest input)
    {
        var source = (DanmakuSource)input.Source!.Value;
        if (!DanmakuSourceRules.AvailableSources(Settings).Contains(source)) return;
        int? season = null;
        DanmakuAirDate? airDate = null;
        DandanPlayTmdbId? tmdb = null;
        var episode = DanmakuSearchIsMovie ? null : input.Episode.Trim();
        var byTmdb = input.MatchMode == "tmdb" || input.MatchMode.Length == 0 && !string.IsNullOrWhiteSpace(input.Tmdb);
        if (source == DanmakuSource.DandanPlay && byTmdb)
        {
            if (!int.TryParse(input.Tmdb.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                _nativeDanmakuPanelMessage = "TMDB ID 请输入正整数，或切换到片名匹配。";
                await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
                return;
            }
            tmdb = new(id, DanmakuSearchIsMovie);
        }
        if (source == DanmakuSource.DanmuApi)
        {
            if (!DanmakuSearchIsMovie && !string.IsNullOrWhiteSpace(input.Season))
            {
                if (!int.TryParse(input.Season.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSeason) || parsedSeason is < 0 or > 99)
                {
                    _nativeDanmakuPanelMessage = "季数请输入 0～99 的整数，留空表示不限。";
                    await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
                    return;
                }
                season = parsedSeason;
            }
            if (!string.IsNullOrWhiteSpace(input.AirDate))
            {
                if (!DanmakuAirDate.TryParse(input.AirDate, out var parsedDate))
                {
                    _nativeDanmakuPanelMessage = "首播日期请输入 YYYY-MM-DD 或年份，留空表示不限。";
                    await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
                    return;
                }
                airDate = parsedDate;
            }
        }
        CancelNativeDanmakuPanelSearch();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _nativeDanmakuPanelSearch = cancellation;
        var request = _nativeDanmakuPanelRequest;
        var connection = DanmakuConnectionVersion;
        _nativeDanmakuPanelResults = [];
        _nativeDanmakuPanelResultSource = source;
        _nativeDanmakuPanelResultId = Guid.NewGuid().ToString("N");
        _nativeDanmakuPanelBusy = true;
        _nativeDanmakuPanelMessage = "正在搜索弹幕…";
        await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
        bool Current() => NativeDanmakuPanelCurrent(input.Context) && request == _nativeDanmakuPanelRequest
            && connection == DanmakuConnectionVersion;
        try
        {
            if (!Current()) return;
            var matches = await SearchDanmakuSourcesAsync(input.Title, episode, season, airDate, tmdb,
                only: [source], cancellationToken: cancellation.Token).ConfigureAwait(true);
            if (!Current()) return;
            _nativeDanmakuPanelResults = matches.Where(batch => batch.Source == source).SelectMany(batch => batch.Result.Episodes).ToArray();
            _nativeDanmakuPanelMessage = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn(Category, "独占弹幕搜索未能完成", error);
            if (Current()) _nativeDanmakuPanelMessage = "搜索弹幕失败，请稍后重试。";
        }
        finally
        {
            if (ReferenceEquals(_nativeDanmakuPanelSearch, cancellation)) _nativeDanmakuPanelSearch = null;
            cancellation.Dispose();
            if (Current())
            {
                _nativeDanmakuPanelBusy = false;
                await PushNativeDanmakuPanelAsync().ConfigureAwait(true);
            }
        }
    }
}
