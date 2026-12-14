using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Services;

namespace Momoka.Shell.ViewModels;

public sealed partial class PlayerViewModel
{
    private bool _danmakuWindowFormBig;
    private int _danmakuMonitorHeight;
    private long _danmakuWindowRevision;

    private readonly FontLibrary _danmakuFonts;
    private readonly DandanPlayClient _dandanPlay;
    private CancellationTokenSource? _danmakuLoad;
    private CancellationTokenSource? _danmakuSearch;
    private CancellationTokenSource? _danmakuStylePush;
    private IReadOnlyList<DanmakuComment> _danmakuComments = [];
    private IReadOnlyList<DanmakuComment>? _danmakuHeatSource;
    private DanmakuHeat _danmakuHeatmap = DanmakuHeat.Empty;
    private double _danmakuHeatDuration = double.NaN;
    private DandanPlayEpisode? _danmakuEpisode;
    private DandanPlayEpisode? _danmakuDanmuApiEpisode;
    private bool _danmakuFetched;
    private long _danmakuSerial;
    private long _danmakuPreviousSerial;
    private long? _danmakuFileGeneration;
    private long _danmakuTransfer;
    private int _danmakuRequest;
    private int _danmakuSearchRequest;
    private int _danmakuDandanCount;
    private int _danmakuDanmuApiCount;
    private double _danmakuDelay;
    private string _danmakuConnection = "";
    private string _danmuApiConnection = "";
    internal int DanmakuConnectionVersion { get; private set; }
    private string _danmakuSourceSummary = "弹弹play";
    private string _danmakuLabel = "";
    private string _danmakuWarning = "";
    private (int Request, string Notice)? _danmakuMatchFailure;
    private int _danmakuNotifiedMatchRequest;
    private IReadOnlyList<DandanPlayEpisode> _danmakuCandidates = [];
    private DanmakuSource _danmakuCandidatesSource = DanmakuSource.DandanPlay;
    private int _danmakuCandidatesVersion;
    private DanmakuSourceMode _danmakuSourceMode;
    private bool _danmakuAutoMatch;
    /// <summary>剧 + 季 → 季条目自己的片名与首播日期；续作换名、续季首播和自动填充都靠它。</summary>
    private readonly Dictionary<string, (string? Title, string? Premiere)> _danmakuSeasons = [];

    [ObservableProperty]
    public partial string DanmakuStatus { get; set; } = "弹幕来源：弹弹play；搜索作品后选择对应剧集。";

    internal event Action? DanmakuRequested;
    /// <summary>当前设置后端是否提供弹幕设置卡；与全局服务开关和当前播放能力分开。</summary>
    internal bool DanmakuSettingsAvailable => DandanPlayMatching.CanRender(Settings.Mpv);
    public bool DanmakuAvailable => DanmakuSourceRules.IsAvailable(Settings) && Embedded;
    public Visibility DanmakuControlsVisibility => DanmakuAvailable ? Visibility.Visible : Visibility.Collapsed;
    public bool DanmakuShown => Settings.Danmaku.Show;
    internal DanmakuHeat DanmakuHeatmap => _danmakuHeatmap;
    public bool DanmakuHeatVisible => DanmakuAvailable && DanmakuShown && Settings.Danmaku.ShowHeatmap && !_danmakuHeatmap.IsEmpty;
    public string DanmakuToggleLabel => DanmakuShown ? "关闭弹幕" : "开启弹幕";
    public bool DanmakuSendSupported => DanmakuSourceRules.CanSend(Settings.Danmaku.Source);
    internal string DanmakuSearchTitle => _nowPlaying is { } item ? DandanPlayMatching.Title(item) : "";
    internal string DanmakuSearchEpisode => _nowPlaying is { } item ? DandanPlayMatching.EpisodeNumber(item) ?? "" : "";
    internal string DanmakuSearchSeason => _nowPlaying is { Type: EmbyItemType.Episode, ParentIndexNumber: int season } && season > 0
        ? season.ToString(CultureInfo.InvariantCulture) : "";
    internal bool DanmakuSearchIsMovie => _nowPlaying?.Type == EmbyItemType.Movie;
    internal DandanPlayTmdbId? DanmakuSearchTmdb => _nowPlaying is { } item
        ? item.Type == EmbyItemType.Movie ? DandanPlayMatching.MovieTmdb(item)
            : item.Type == EmbyItemType.Episode && _parent is { Type: EmbyItemType.Series } parent
                && string.Equals(item.SeriesId, parent.Id, StringComparison.Ordinal)
                && item.Source is { } source && parent.Source is { } parentSource
                && ReferenceEquals(source.UserStateOwner, parentSource.UserStateOwner)
                    ? DandanPlayMatching.SeriesTmdb(parent) : null
        : null;

    /// <summary>
    /// 「自动填充」按钮的取值：电影取自身首播，单集取所属季（续季）或所属剧的首播；
    /// 续季没有季首播时留空，不拿上一季的日期去筛这一季。只在用户点按钮时调用，不参与自动匹配。
    /// </summary>
    internal async Task<string> DanmakuEntryAirDateAsync()
    {
        if (!DanmakuAvailable || _nowPlaying is not { } item) return "";
        if (item.Type == EmbyItemType.Episode && item.ParentIndexNumber is > 1
            && !string.IsNullOrWhiteSpace(item.SeriesId))
        {
            var season = await DanmakuSeasonAsync(_session.Capture(item), item.SeriesId,
                item.ParentIndexNumber.Value, _lifetime.Token).ConfigureAwait(true);
            return season.Premiere ?? "";
        }
        var work = item.Type == EmbyItemType.Episode && _parent is { Type: EmbyItemType.Series } parent
            && string.Equals(item.SeriesId, parent.Id, StringComparison.Ordinal)
                ? parent : item;
        if (work.PremiereDate is { } date)
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (work.ProductionYear is { } year && year > 0)
            return year.ToString(CultureInfo.InvariantCulture);
        if (!ReferenceEquals(work, item))
        {
            if (item.PremiereDate is { } episodeDate)
                return episodeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (item.ProductionYear is { } episodeYear && episodeYear > 0)
                return episodeYear.ToString(CultureInfo.InvariantCulture);
        }
        return "";
    }

    internal DanmakuSettings DanmakuPreferences => Settings.Danmaku;
    internal IReadOnlyList<DandanPlayEpisode> DanmakuCandidates => _danmakuCandidates;
    internal DanmakuSource DanmakuCandidatesSource => _danmakuCandidatesSource;
    internal int DanmakuCandidatesVersion => _danmakuCandidatesVersion;
    internal Task<FontCatalogue> DanmakuFontsAsync() => _danmakuFonts.LoadAsync();

    internal IReadOnlyList<DanmakuSourceOption> DanmakuSearchSources() =>
        [.. DanmakuSourceRules.AvailableSources(Settings)
            .Select(source => new DanmakuSourceOption(DanmakuSourceRules.SourceName(source), source))];

    internal bool DanmakuSourceReady(DanmakuSource source) => DanmakuSourceRules.IsSourceReady(Settings, source);

    internal void ChangeDanmakuPreferences(Action<DanmakuSettings> change)
    {
        if (!DanmakuAvailable) return;
        change(Settings.Danmaku);
        Settings.Danmaku.Normalize();
        _settings.TrySave();
        ShellPrefs.ApplyDanmaku();
    }

    private int CancelDanmakuSearch()
    {
        var request = ++_danmakuSearchRequest;
        _danmakuSearch?.Cancel();
        return request;
    }

    internal void RequestDanmaku()
    {
        if (!DanmakuAvailable) return;
        if (HeadlessPlayback) _ = OpenNativeDanmakuPanelAsync();
        else DanmakuRequested?.Invoke();
    }

    private string DefaultDanmakuStatus =>
        $"弹幕来源：{DanmakuSourceRules.ModeLabel(Settings.Danmaku.Source)}；搜索作品后选择对应剧集。";

    private void ResetDanmaku(EmbyItem? item)
    {
        InvalidateNativeDanmakuPanel();
        CancelDanmakuRequests();
        // 同窗换片（独占模式选集/连播）沿用同一只 mpv 实例与 Lua 脚本，文件序号只增不减；新起一个后端时
        // 序号从 1 重来。句柄的文件代次在同窗换片时前进、新实例从 0 开始，用它区分这两种情形 —— 只有
        // 同窗换片才保留上一文件的序号，用来丢弃换片窗口里晚到的旧握手。
        var fileGeneration = _playback.ActiveFileGeneration;
        _danmakuPreviousSerial = fileGeneration is { } currentFile && _danmakuFileGeneration is { } previousFile
            && currentFile > previousFile ? _danmakuSerial : 0;
        _danmakuFileGeneration = fileGeneration;
        _danmakuSerial = 0;
        _danmakuTransfer++;
        _danmakuComments = [];
        _danmakuEpisode = null;
        _danmakuDanmuApiEpisode = null;
        _danmakuFetched = false;
        RefreshDanmakuHeat();
        _danmakuDelay = 0;
        _danmakuDandanCount = 0;
        _danmakuDanmuApiCount = 0;
        _danmakuLabel = "";
        _danmakuWarning = "";
        ClearDanmakuCandidates();
        _danmakuSourceSummary = DanmakuSourceRules.ModeLabel(Settings.Danmaku.Source);
        _danmakuSourceMode = Settings.Danmaku.Source;
        _danmakuAutoMatch = Settings.Danmaku.AutoMatch;
        _danmakuConnection = DanmakuConnection();
        _danmuApiConnection = DanmuApiConnection();
        DanmakuConnectionVersion++;
        OnPropertyChanged(nameof(DanmakuConnectionVersion));
        ResetDanmakuInput();
        RefreshDanmakuProperties();
        DanmakuStatus = DefaultDanmakuStatus;
        if (item is not null && DanmakuAvailable)
        {
            _ = PingDanmakuAsync();
            if (!TryStartRememberedDanmaku(item) && Settings.Danmaku.AutoMatch) _ = AutoMatchDanmakuAsync(item);
        }
    }

    /// <summary>
    /// 手动选择并成功加载过的匹配优先于自动匹配。来源模式、连接地址或本机配置已变时
    /// 不复用；记录仍保留，换回原连接后还能用。
    /// </summary>
    private bool TryStartRememberedDanmaku(EmbyItem item)
    {
        if (DanmakuMatches is not { } store) return false;
        var saved = store.Find(DanmakuMatchKey.For(item));
        if (saved is null) return false;
        var identity = DanmakuMatchStore.SourceIdentity(saved.Source, Settings.Danmaku.DanmuApiBaseUrl);
        if (identity is null || !string.Equals(saved.SourceIdentity, identity, StringComparison.Ordinal)) return false;
        if (!DanmakuSourceRules.Includes(Settings.Danmaku.Source, saved.Source)
            || !DanmakuSourceRules.IsSourceReady(Settings, saved.Source)) return false;
        _ = RestoreRememberedDanmakuAsync(item, saved);
        return true;
    }

    private async Task RestoreRememberedDanmakuAsync(EmbyItem item, DanmakuManualMatch saved)
    {
        var context = CaptureInteraction();
        DanmakuStatus = $"正在恢复已保存的弹幕匹配：{saved.Episode.Label}…";
        var result = await LoadSourcesAsync([(saved.Source, saved.Episode)]).ConfigureAwait(true);
        // 同一视频也可能已经手动重选。失去加载归属时不能借新请求的失败状态删除旧记录。
        if (result is null || !IsCurrentPlayback(context) || _danmakuFetched) return;

        // 库已失效或服务返回错误：清掉这条记录，不能每集都拿同一个坏 ID 重试。
        DanmakuMatches?.Remove(saved.MediaKey);
        if (Settings.Danmaku.AutoMatch)
        {
            DanmakuStatus = "已保存的弹幕匹配无法加载，已清除并重新匹配。";
            _ = AutoMatchDanmakuAsync(item);
        }
        else DanmakuStatus = "已保存的弹幕匹配无法加载，已清除；请手动搜索。";
    }

    /// <summary>手动选择成功后才保存；自动匹配和零条兜底不写这里。</summary>
    private void RememberDanmaku(DandanPlayEpisode episode, DanmakuSource source)
    {
        if (DanmakuMatches is not { } store || _nowPlaying is not { } item) return;
        var identity = DanmakuMatchStore.SourceIdentity(source, Settings.Danmaku.DanmuApiBaseUrl);
        if (identity is null) return;
        store.Save(new(DanmakuMatchKey.For(item), source, identity, episode, DateTimeOffset.UtcNow));
    }


    private void CancelDanmakuRequests()
    {
        _danmakuRequest++;
        _danmakuSearchRequest++;
        _danmakuMatchFailure = null;
        _danmakuLoad?.Cancel();
        _danmakuLoad?.Dispose();
        _danmakuLoad = null;
        _danmakuSearch?.Cancel();
        _danmakuSearch?.Dispose();
        _danmakuSearch = null;
        _danmakuStylePush?.Cancel();
        _danmakuStylePush?.Dispose();
        _danmakuStylePush = null;
    }

    // 换片、切后端、换来源、改地址或改令牌都要重载弹幕；令牌密文只用于比较，不写日志。
    private string DanmakuConnection() =>
        $"{DanmakuAvailable}\n{Settings.Danmaku.WithRelated}\n{Settings.Danmaku.Source}\n"
        + $"{Settings.Danmaku.DanmuApiBaseUrl}\n{Settings.Danmaku.ProtectedDanmuApiToken}";

    private string DanmuApiConnection() =>
        $"{Settings.Danmaku.DanmuApiBaseUrl}\n{Settings.Danmaku.ProtectedDanmuApiToken}";

    private void RefreshDanmakuProperties()
    {
        OnPropertyChanged(nameof(DanmakuAvailable));
        OnPropertyChanged(nameof(DanmakuControlsVisibility));
        OnPropertyChanged(nameof(DanmakuShown));
        OnPropertyChanged(nameof(DanmakuHeatVisible));
        OnPropertyChanged(nameof(DanmakuToggleLabel));
        OnPropertyChanged(nameof(DanmakuSendSupported));
        RefreshDanmakuInput();
    }

    /// <summary>
    /// 按当前已加载弹幕与时长重算热力快照；评论和时长都没变就直接返回，避免样式滑块每拍重扫四万条。
    /// </summary>
    private void RefreshDanmakuHeat()
    {
        if (ReferenceEquals(_danmakuHeatSource, _danmakuComments) && _danmakuHeatDuration.Equals(Status.Duration)) return;
        _danmakuHeatSource = _danmakuComments;
        _danmakuHeatDuration = Status.Duration;
        _danmakuHeatmap = DanmakuHeat.Build(_danmakuComments, Status.Duration);
        if (_danmakuHeatmap.IsEmpty) DanmakuHeatCaption = null;
        OnPropertyChanged(nameof(DanmakuHeatmap));
        OnPropertyChanged(nameof(DanmakuHeatVisible));
    }

    private void DanmakuSettingsChanged()
    {
        if (_lifetime.IsCancellationRequested) return;
        var autoMatchEnabled = Settings.Danmaku.AutoMatch && !_danmakuAutoMatch;
        _danmakuAutoMatch = Settings.Danmaku.AutoMatch;
        RefreshDanmakuProperties();
        var connection = DanmakuConnection();
        if (connection != _danmakuConnection)
        {
            var previousMode = _danmakuSourceMode;
            _danmakuSourceMode = Settings.Danmaku.Source;
            // 播放中把单来源改成合并来源时，只重载旧选择不会补上新加入的一边。
            var expanded = DanmakuSourceRules.IncludesDandanPlay(Settings.Danmaku.Source)
                    && !DanmakuSourceRules.IncludesDandanPlay(previousMode)
                || DanmakuSourceRules.IncludesDanmuApi(Settings.Danmaku.Source)
                    && !DanmakuSourceRules.IncludesDanmuApi(previousMode);
            _danmakuConnection = connection;
            DanmakuConnectionVersion++;
            OnPropertyChanged(nameof(DanmakuConnectionVersion));
            var customConnection = DanmuApiConnection();
            var chosenDandan = _danmakuEpisode;
            // 自部署集号只在分配它的实例/凭据范围内有效；读取选项变化仍保留选择。
            var chosenCustom = customConnection == _danmuApiConnection ? _danmakuDanmuApiEpisode : null;
            var retainedEmptySource = previousMode != Settings.Danmaku.Source
                && Settings.Danmaku.Source == DanmakuSourceMode.DanmuApi
                && chosenCustom is not null && _danmakuDanmuApiCount == 0;
            _danmuApiConnection = customConnection;
            CancelDanmakuRequests();
            _danmakuComments = [];
            _danmakuEpisode = null;
            _danmakuDanmuApiEpisode = null;
            _danmakuFetched = false;
            _danmakuDandanCount = 0;
            _danmakuDanmuApiCount = 0;
            _danmakuLabel = "";
            _danmakuWarning = "";
            ClearDanmakuCandidates();
            _danmakuSourceSummary = DanmakuSourceRules.ModeLabel(Settings.Danmaku.Source);
            RefreshDanmakuHeat();
            DanmakuStatus = DefaultDanmakuStatus;
            ResetDanmakuInput(preserveDraft: true);
            _danmakuTransfer++;
            _ = ClearDanmakuAsync();
            if (DanmakuAvailable && _nowPlaying is { } current)
            {
                _ = PingDanmakuAsync();
                var selections = new List<(DanmakuSource Source, DandanPlayEpisode Episode)>(2);
                if (chosenDandan is not null && DanmakuSourceRules.Includes(Settings.Danmaku.Source, DanmakuSource.DandanPlay))
                    selections.Add((DanmakuSource.DandanPlay, chosenDandan));
                if (chosenCustom is not null && DanmakuSourceRules.Includes(Settings.Danmaku.Source, DanmakuSource.DanmuApi))
                    selections.Add((DanmakuSource.DanmuApi, chosenCustom));
                if (selections.Count > 0)
                {
                    // 缩减到原先的空库也要走自动兜底，否则切源后只剩零条弹幕。
                    if ((expanded || retainedEmptySource) && Settings.Danmaku.AutoMatch && DanmakuMatchRules.CanAutoMatch(current))
                        _ = AutoMatchDanmakuAsync(current, selections);
                    else _ = LoadSourcesAsync(selections);
                }
                else if (Settings.Danmaku.AutoMatch) _ = AutoMatchDanmakuAsync(current);
            }
        }
        else if (DanmakuAvailable)
        {
            if (autoMatchEnabled && _nowPlaying is { } item && _danmakuComments.Count == 0)
                _ = AutoMatchDanmakuAsync(item);
            else if (_danmakuFetched) _ = ScheduleDanmakuPushAsync();
        }
        _ = PushDanmakuVisibilityAsync();
        ShowDanmakuMatchFailureNotice();
        RefreshNativeDanmakuPanel();
    }

    private async Task ScheduleDanmakuPushAsync()
    {
        _danmakuStylePush?.Cancel();
        _danmakuStylePush?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _danmakuStylePush = cancellation;
        var token = cancellation.Token;
        var context = CaptureInteraction();
        try
        {
            // 连续拖滑块只发送最后一档，避免每拍排序并重复发送数万条弹幕。
            await Task.Delay(100, token).ConfigureAwait(true);
            if (IsCurrentPlayback(context) && DanmakuAvailable) await PushDanmakuAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
    }

    private Task<bool> PingDanmakuAsync() => _playback.CommandAsync("script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Ping);

    internal void SetDanmakuWindowForm(bool big, int monitorHeight)
    {
        // 独占视频窗可能在另一块屏幕，只有集成管线使用宿主窗口的形态和显示器。
        if (!PictureInHostWindow) return;
        var resolvedMonitorHeight = monitorHeight is >= 480 and <= 10000 ? monitorHeight : _danmakuMonitorHeight;
        if (_danmakuWindowFormBig == big && _danmakuMonitorHeight == resolvedMonitorHeight) return;
        _danmakuWindowFormBig = big;
        _danmakuMonitorHeight = resolvedMonitorHeight;
        var revision = ++_danmakuWindowRevision;
        if (DanmakuAvailable && _playback.CanControl)
            _ = _playback.CommandAsync("script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.WindowForm,
                big ? "yes" : "no", resolvedMonitorHeight.ToString(CultureInfo.InvariantCulture),
                revision.ToString(CultureInfo.InvariantCulture));
    }

    private Task<bool> ClearDanmakuAsync() => _playback.CommandAsync("script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Clear,
        _danmakuSerial.ToString(CultureInfo.InvariantCulture), _danmakuTransfer.ToString(CultureInfo.InvariantCulture));

    private async Task<bool> PushDanmakuVisibilityAsync()
    {
        if (!HeadlessPlayback) return false;
        var available = await _playback.CommandAsync("script-message", MpvDanmaku.Visibility, DanmakuAvailable ? "yes" : "no").ConfigureAwait(true);
        await _playback.CommandAsync("script-message", MpvDanmaku.Shown, DanmakuShown ? "yes" : "no").ConfigureAwait(true);
        return available;
    }

    private DanmakuSource DefaultSearchSource() =>
        DanmakuSourceRules.IncludesDandanPlay(Settings.Danmaku.Source)
            ? DanmakuSource.DandanPlay
            : DanmakuSource.DanmuApi;

    private async Task AutoMatchDanmakuAsync(EmbyItem item,
        IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)>? keep = null)
    {
        var context = CaptureInteraction();
        // 不适用的媒体类型不进入自动匹配；特别篇或季集信息缺失时仍可手动搜索。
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
            DanmakuStatus = skippedStatus;
            Log.Info("danmaku", $"弹幕自动匹配未进行：{reason}（{DandanPlayMatching.Title(item)}，"
                + $"类型 {item.Type}，季 {item.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "无"}，"
                + $"集 {item.IndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "无"}）；请手动搜索");
            if (!unsupportedType)
                ReportDanmakuLoadResult(CancelDanmakuSearch(), skippedStatus,
                    "弹幕未自动匹配：特别篇或集号缺失，请打开弹幕面板手动搜索。");
            return;
        }
        if (!DanmakuAvailable) return;

        _danmakuSearch?.Cancel();
        _danmakuSearch?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _danmakuSearch = cancellation;
        var token = cancellation.Token;
        var request = ++_danmakuSearchRequest;
        DanmakuStatus = "正在匹配弹幕…";
        try
        {
            // 扩充来源时保留用户已经选好的旧来源，只给新加入的一边补匹配。
            var kept = new List<(DanmakuSource Source, DandanPlayEpisode Episode)>(2);
            if (keep is not null)
                foreach (var selection in keep)
                    if (DanmakuSourceRules.Includes(Settings.Danmaku.Source, selection.Source)
                        && DanmakuSourceRules.IsSourceReady(Settings, selection.Source)) kept.Add(selection);
            var dandanReady = !kept.Any(selection => selection.Source == DanmakuSource.DandanPlay)
                && DanmakuSourceRules.IsSourceReady(Settings, DanmakuSource.DandanPlay)
                && DanmakuSourceRules.IncludesDandanPlay(Settings.Danmaku.Source);
            var customReady = !kept.Any(selection => selection.Source == DanmakuSource.DanmuApi)
                && DanmakuSourceRules.IsSourceReady(Settings, DanmakuSource.DanmuApi)
                && DanmakuSourceRules.IncludesDanmuApi(Settings.Danmaku.Source);
            (int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle, string? SeasonTitle) facts = default;
            if (dandanReady || customReady) facts = await DanmakuSeriesFactsAsync(item, token).ConfigureAwait(true);
            if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return;

            var title = DanmakuMatchRules.MatchTitle(item, facts.SeriesTitle);
            var episode = DandanPlayMatching.EpisodeNumber(item);
            var dandanError = "";
            var dandanTmdbError = "";
            var dandanHasMore = false;
            var dandanCandidates = 0;
            var retryByTitle = true;
            // 诊断日志逐通道留下候选明细；面板提示仍只说最主要的失败原因。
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
                    if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return;
                    if (tmdbError.Length == 0)
                    {
                        dandanHasMore = byTmdb.HasMore;
                        dandanCandidates = byTmdb.Episodes.Count;
                        dandanTrace.Add(CandidateDigest("TMDB 通道", byTmdb.Episodes, byTmdb.HasMore));
                        dandanMatch = DandanPlayMatching.UniqueTmdbMatch(item, byTmdb.Episodes, byTmdb.HasMore,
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
                // 没有编号、编号通道读取失败或候选不唯一时，保留原来的标题搜索；
                // 单字片名仍可走编号通道和 danmu_api 文件名匹配，但不发含糊的标题搜索。
                if (dandanMatch is null && retryByTitle && title.Trim().Length >= 2)
                {
                    var (byTitle, titleError, _) = await SearchSourceAsync(title, episode, null, null,
                        DanmakuSource.DandanPlay, token).ConfigureAwait(true);
                    if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return;
                    if (titleError.Length == 0)
                    {
                        dandanHasMore |= byTitle.HasMore;
                        dandanCandidates += byTitle.Episodes.Count;
                        dandanTrace.Add(CandidateDigest("片名通道", byTitle.Episodes, byTitle.HasMore));
                        dandanMatch = DandanPlayMatching.UniqueMatch(item, byTitle.Episodes, byTitle.HasMore,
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
                if (dandanMatch is null && episode is not null && (facts.Tmdb is not null || hasSeriesTitle && title.Trim().Length >= 2)
                    && !dandanHasMore && dandanTmdbError.Length == 0 && dandanError.Length == 0)
                {
                    var (catalog, catalogError, _) = await SearchSourceAsync(title, null, null, null,
                        DanmakuSource.DandanPlay, token, facts.Tmdb).ConfigureAwait(true);
                    if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return;
                    dandanHasMore = catalog.HasMore;
                    if (catalogError.Length == 0) dandanTrace.Add(CandidateDigest("目录通道", catalog.Episodes, catalog.HasMore));
                    if (facts.Tmdb is not null)
                    {
                        dandanTmdbError = catalogError;
                        if (catalogError.Length > 0) dandanTrace.Add("目录通道出错：" + catalogError);
                        dandanMatch = DandanPlayMatching.UniqueTmdbMatch(item, catalog.Episodes, catalog.HasMore,
                            facts.SeasonTitle, requireExplicitNumber: true, seriesTitle: facts.SeriesTitle);
                    }
                    else
                    {
                        dandanError = catalogError;
                        if (catalogError.Length > 0) dandanTrace.Add("目录通道出错：" + catalogError);
                        dandanMatch = DandanPlayMatching.UniqueMatch(item, catalog.Episodes, catalog.HasMore,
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
                    var matched = await _dandanPlay.MatchAsync(
                            DanmakuMatchRules.MatchFileName(item, facts.Year, facts.SeriesTitle), token)
                        .ConfigureAwait(true);
                    if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return;
                    var (confirmed, _) = DanmakuMatchRules.ConfirmCandidates(item, matched.Episodes, facts.Year,
                        facts.SeriesTitle, facts.SeasonTitle, filenameMatch: true);
                    customTrace.Add(CandidateDigest("文件名通道", matched.Episodes, matched.HasMore));
                    if (!matched.HasMore) customMatch = confirmed.FirstOrDefault();

                    // 按作品复核没有确认的文件名结果以及续季。搜索发现歧义时不再借用文件名结果。
                    if (title.Trim().Length is >= 2 and <= 120 && (customMatch is null
                        || item.Type == EmbyItemType.Episode && item.ParentIndexNumber is > 1))
                    {
                        var (alternative, error, unconfirmedCandidates, trace) = await SearchDanmuApiCandidateAsync(item, title, episode, facts,
                            searchCatalog: customMatch is null, token).ConfigureAwait(true);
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
            if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return;

            var selections = new List<(DanmakuSource Source, DandanPlayEpisode Episode)>(2);
            selections.AddRange(kept);
            if (dandanMatch is not null) selections.Add((DanmakuSource.DandanPlay, dandanMatch));
            if (customMatch is not null) selections.Add((DanmakuSource.DanmuApi, customMatch));
            var subject = $"模式 {DanmakuSourceRules.ModeLabel(Settings.Danmaku.Source)}，条目「{item.Name}」"
                + $"搜索「{title}」季 {item.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "无"} "
                + $"集 {episode ?? "无"} TMDB {facts.Tmdb?.Id.ToString(CultureInfo.InvariantCulture) ?? "无"}";
            // 匹配成功也留日志：自动选错集时，日志里的作品名、剧集标题与编号是唯一可核对的依据。
            if (selections.Count > 0)
            {
                Log.Info("danmaku", $"弹幕自动匹配成功：{subject}；采用 "
                    + string.Join("；", selections.Select(selection =>
                        $"{DanmakuSourceRules.SourceName(selection.Source)} {EpisodeDigest(selection.Episode)}"))
                    + ChannelTrace(dandanTrace, customTrace));
                var owner = BeginDanmakuLoad();
                var load = await LoadSourcesAsync(selections, owner).ConfigureAwait(true);
                if (!IsCurrentDanmakuFallback(owner)) return;
                string? emptyReason = null;
                if (load is { EmptyDanmuApiEpisode: { } empty })
                {
                    if (!dandanReady && !customReady)
                        facts = await DanmakuSeriesFactsAsync(item, owner.Token).ConfigureAwait(true);
                    emptyReason = await TryEmptyDanmakuFallbackAsync(item, owner, empty, facts).ConfigureAwait(true);
                    if (!IsCurrentDanmakuFallback(owner)) return;
                }
                var missing = keep is not null && (dandanReady && dandanMatch is null || customReady && customMatch is null)
                    ? dandanReady && dandanMatch is null ? "弹弹play：" + (officialError.Length > 0 ? officialError : "没有找到唯一匹配")
                        : "danmu_api：" + (customError.Length > 0 ? customError : "没有找到唯一匹配")
                    : null;
                var loadFailure = load?.Error is { } sourceError && !_danmakuFetched ? sourceError : null;
                var report = emptyReason is not null ? emptyReason
                    : missing is not null ? $"新增弹幕来源匹配失败：{missing}；可打开弹幕面板手动搜索。"
                    : loadFailure;
                if (report is null && !_danmakuFetched && keep is null)
                    report = "弹幕加载失败：" + (loadFailure ?? "所选弹幕来源没有返回可用内容。");
                if (report is not null)
                    ReportDanmakuLoadResult(owner.SearchRequest, report, $"弹幕加载提示：{report}；可打开弹幕面板手动搜索。");
                return;
            }

            var notes = new List<string>();
            if (officialError.Length > 0) notes.Add(officialError);
            else if (dandanHasMore) notes.Add("搜索结果过多，请输入更完整的片名或指定集数后重试。");
            else if (dandanCandidates > 0) notes.Add("弹弹play 有多个可能的结果，请手动搜索并选择对应剧集。");
            if (customError.Length > 0) notes.Add(customError);
            // 日志逐通道留下实际环节（编号通道、片名通道、自部署匹配与保留选择），提示只说最主要的失败原因。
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
            // 弹弹play 单源检索成功但没有匹配（含候选不唯一）是常态：日志留一笔即可，
            // 不弹通知、也不留失败提示；接口出错或结果过多仍按失败提示。
            if (!customReady && dandanReady && officialError.Length == 0
                && dandanTmdbError.Length == 0 && dandanError.Length == 0 && !dandanHasMore)
            {
                DanmakuStatus = DefaultDanmakuStatus;
                return;
            }
            DanmakuStatus = notes.Count > 0 ? string.Join("；", notes) : "没有找到对应剧集，请尝试其他片名或留空集数。";
            // 提示里只点名实际参与的来源；合并模式下 danmu_api 未配置时不要把没发过请求的它写成失败。
            var tried = new List<string>(2);
            if (dandanReady) tried.Add("弹弹play");
            if (customReady) tried.Add("danmu_api");
            var triedLabel = tried.Count > 0
                ? string.Join(" + ", tried)
                : DanmakuSourceRules.ModeLabel(Settings.Danmaku.Source);
            var headline = officialError.Length > 0 ? officialError
                : customError.Length > 0 && !customNoMatch ? customError
                : dandanHasMore ? "搜索结果过多，请细化片名或集数后重试"
                : customReady && customMatch is null && customNoMatch
                    ? "danmu_api 没有找到匹配"
                    : $"{triedLabel} 没有找到能唯一对应的剧集";
            ReportDanmakuLoadResult(request, DanmakuStatus,
                headline.Contains("手动搜索", StringComparison.Ordinal)
                    ? $"弹幕匹配失败：{headline}"
                    : $"弹幕匹配失败：{headline.TrimEnd('。')}；可打开弹幕面板手动搜索。");
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>日志里的通道与候选摘要：成功时说明采用了哪一行，失败时给出被拒候选的编号和标题。</summary>
    private static string ChannelTrace(List<string> dandan, List<string> custom)
    {
        var parts = new List<string>(2);
        if (dandan.Count > 0) parts.Add("弹弹play：" + string.Join("；", dandan));
        if (custom.Count > 0) parts.Add("danmu_api：" + string.Join("；", custom));
        return parts.Count > 0 ? "；候选：" + string.Join("｜", parts) : "";
    }

    /// <summary>候选摘要最多列前 5 行，避免把整页目录写进日志。</summary>
    private static string CandidateDigest(string channel, IReadOnlyList<DandanPlayEpisode> rows, bool hasMore)
    {
        if (rows.Count == 0) return channel + (hasMore ? " 0 个（结果不完整）" : " 0 个");
        return $"{channel} {rows.Count} 个" + (hasMore ? "（结果不完整）" : "") + "："
            + string.Join("，", rows.Take(5).Select(EpisodeDigest)) + (rows.Count > 5 ? "…" : "");
    }

    private static string EpisodeDigest(DandanPlayEpisode episode) =>
        $"{episode.EpisodeId}「{episode.AnimeTitle}」/「{episode.EpisodeTitle}」";

    /// <summary>
    /// 按作品与集号确认候选。服务按季内序号筛空时，从该作品的完整目录核对行内的明确集号。
    /// </summary>
    private async Task<(DandanPlayEpisode? Match, string Error, bool UnconfirmedCandidates, string Trace)> SearchDanmuApiCandidateAsync(
        EmbyItem item, string title, string? episode,
        (int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle, string? SeasonTitle) facts,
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

    /// <summary>
    /// 自动匹配要用的所属剧信息：单集取剧的 TMDB 编号、首播年与剧名，电影取条目自己的编号与年份。
    /// 浏览、队列和播放记录入口可能没有点名 ProviderIds，按 id 回读一次；读取失败只影响这条优先通道，
    /// 调用方仍按标题搜索。
    /// </summary>
    private async Task<(int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle, string? SeasonTitle)> DanmakuSeriesFactsAsync(
        EmbyItem item, CancellationToken cancellationToken)
    {
        if (item.Type == EmbyItemType.Movie)
        {
            var tmdb = DandanPlayMatching.MovieTmdb(item, allowTitleTag: false);
            // 列表、队列和播放记录入口的电影可能只带 MediaSources 而没有 ProviderIds；
            // 回读补齐编号与年份，编号通道才能确认作品。没有所属来源的记录不借默认账号跨来源读。
            if (tmdb is null && item.ProviderIds.Count == 0 && item.Source is not null)
            {
                try
                {
                    var full = await item.Source
                        .ExecuteAsync((client, token) => client.GetItemAsync(item.Id, token,
                            "ProviderIds,ProductionYear,PremiereDate"), cancellationToken)
                        .ConfigureAwait(true);
                    tmdb = DandanPlayMatching.MovieTmdb(full);
                    if (item.ProductionYear is not > 0)
                        item.ProductionYear = full.ProductionYear is > 0 ? full.ProductionYear : full.PremiereDate?.Year;
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            return (DanmakuMatchRules.ReferenceYear(item),
                tmdb ?? DandanPlayMatching.MovieTmdb(item), null, null);
        }
        if (item.Type != EmbyItemType.Episode || string.IsNullOrWhiteSpace(item.SeriesId)) return default;

        var scope = _session.Capture(item);
        EmbyItem? parent = _parent is { Type: EmbyItemType.Series } candidate
            && string.Equals(candidate.Id, item.SeriesId, StringComparison.Ordinal)
            && ReferenceEquals(candidate.Source?.UserStateOwner, scope.UserStateOwner)
            ? candidate : null;
        // 播放器手上的剧条目已点名 ProviderIds（ResolveSeriesAsync 或详情页），同源同剧直接采用，
        // 不为同一份元数据再读一趟；没有父条目、或父条目来自浏览列表没有编号时回读一次，
        // 补齐 TMDB 编号、首播年与剧名。飞牛没有 TMDB 编号，不白读。
        if (parent is null || (parent.ProviderIds.Count == 0 && SupportsTmdb(scope)))
        {
            try
            {
                var series = await scope
                    .ExecuteAsync((client, token) => client.GetItemAsync(item.SeriesId!, token,
                        EmbyFields.Browse + ",ProviderIds"), cancellationToken)
                    .ConfigureAwait(true);
                return await WithSeasonTitleAsync(scope, item,
                    (SeriesYear(series, item, parent), DandanPlayMatching.SeriesTmdb(series), SeriesTitle(series)), cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // 回读失败只影响编号通道；父条目已有的年份和剧名仍然可用，调用方按标题搜索。
                return await WithSeasonTitleAsync(scope, item,
                    (SeriesYear(parent, item), parent is null ? null : DandanPlayMatching.SeriesTmdb(parent),
                        SeriesTitle(parent)), cancellationToken).ConfigureAwait(true);
            }
        }
        return await WithSeasonTitleAsync(scope, item,
            (SeriesYear(parent, item), DandanPlayMatching.SeriesTmdb(parent!), SeriesTitle(parent)), cancellationToken)
            .ConfigureAwait(true);

        static string? SeriesTitle(EmbyItem? value) =>
            string.IsNullOrWhiteSpace(value?.Name) ? null : value.Name;
        static int? SeriesYear(EmbyItem? value, EmbyItem episode, EmbyItem? knownParent = null)
        {
            if (value?.ProductionYear is > 0) return value.ProductionYear;
            if (value?.PremiereDate is { } premiere) return premiere.Year;
            if (knownParent?.ProductionYear is > 0) return knownParent.ProductionYear;
            if (knownParent?.PremiereDate is { } knownPremiere) return knownPremiere.Year;
            return TaggedYear(value?.Name) ?? TaggedYear(knownParent?.Name)
                ?? TaggedYear(episode.SeriesName) ?? TaggedYear(episode.Name);

            int? TaggedYear(string? title) => string.IsNullOrWhiteSpace(title)
                ? null : DandanPlayMatching.JellyfinTaggedTitleYear(episode, title);
        }
        static bool SupportsTmdb(EmbySessionScope scope) => scope.Connection.ServerKind
            is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex;
    }

    /// <summary>单集补上季条目自己的片名，供候选核对使用；电影、第 1 季与读取失败都退回空。</summary>
    private async Task<(int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle, string? SeasonTitle)> WithSeasonTitleAsync(
        EmbySessionScope scope, EmbyItem item, (int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle) facts,
        CancellationToken cancellationToken) =>
        (facts.Year, facts.Tmdb, facts.SeriesTitle, item.ParentIndexNumber is > 1
            ? (await DanmakuSeasonAsync(scope, item.SeriesId!, item.ParentIndexNumber.Value, cancellationToken)
                .ConfigureAwait(true)).Title
            : null);

    /// <summary>
    /// 续作经常换一个正式片名：第 2 季叫「青春猪头少年不会梦到圣诞服女郎」，弹幕站的条目用这个名字，
    /// 季号标记根本不存在。季条目的名字是唯一能对上它的线索，季条目的首播日期则供「自动填充」使用；
    /// 一次请求就够，读不到只影响这两条通道。
    /// </summary>
    private async Task<(string? Title, string? Premiere)> DanmakuSeasonAsync(EmbySessionScope scope, string seriesId,
        int season, CancellationToken cancellationToken)
    {
        var key = DanmakuSeasonKey(scope.Key, seriesId, season);
        if (_danmakuSeasons.TryGetValue(key, out var cached)) return cached;
        (string? Title, string? Premiere) facts = default;
        try
        {
            var result = await scope.ExecuteAsync((client, token) => client.GetItemsAsync(new ItemQuery
            {
                ParentId = seriesId,
                IncludeItemTypes = [EmbyItemType.Season],
                Fields = "PremiereDate",
                Limit = 100
            }, token), cancellationToken).ConfigureAwait(true);
            var match = result.Items.FirstOrDefault(seasonItem => seasonItem.IndexNumber == season);
            if (match is not null)
            {
                facts.Title = DandanPlayMatching.TrySeasonWorkTitle(match.Name, out var work) ? work : null;
                if (match.PremiereDate is { } date)
                    facts.Premiere = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* 季条目读不到只影响「续作换名」与自动填充，按剧本身的老规则继续。 */ }
        // 播放器一次会话里换不了几部剧；上限只是防止长期驻留的列表把字典撑大。
        if (_danmakuSeasons.Count >= 64) _danmakuSeasons.Clear();
        _danmakuSeasons[key] = facts;
        return facts;
    }

    private static string DanmakuSeasonKey(string scopeKey, string seriesId, int season) =>
        $"{scopeKey}|{seriesId}|{season}";

    private void ClearDanmakuCandidates()
    {
        _danmakuCandidates = [];
        _danmakuCandidatesSource = DanmakuSource.DandanPlay;
        _danmakuCandidatesVersion++;
        OnPropertyChanged(nameof(DanmakuCandidatesVersion));
    }

    /// <summary>
    /// danmu_api 自动匹配成功但返回零条时，用该次加载的身份试一个同名同集候选；
    /// 仍为空时可以把候选交给面板。合并模式保留已有的弹弹play 内容与发送目标。
    /// </summary>
    private async Task<string?> TryEmptyDanmakuFallbackAsync(EmbyItem item, DanmakuLoadOwner owner,
        DandanPlayEpisode attempted,
        (int? Year, DandanPlayTmdbId? Tmdb, string? SeriesTitle, string? SeasonTitle) facts)
    {
        if (!IsCurrentDanmakuFallback(owner)) return null;

        // 合并模式下弹弹play 也零条时把两边一起说清楚；有内容时只报 danmu_api 这一边。
        var bothEmpty = _danmakuEpisode is not null && _danmakuDandanCount == 0;
        var emptySources = bothEmpty
            ? $"弹弹play 与 danmu_api 匹配到的「{attempted.Label}」都没有弹幕"
            : $"danmu_api 匹配到的「{attempted.Label}」没有弹幕";
        DanmakuStatus = $"{emptySources}，正在尝试其他来源行…";
        // 自动匹配已经读过所属剧事实，兜底直接复用，不再为剧名和年份多读一趟媒体服务器。
        var (matches, error, _) = await SearchSourceAsync(DanmakuMatchRules.MatchTitle(item, facts.SeriesTitle),
            DandanPlayMatching.EpisodeNumber(item), null, null, DanmakuSource.DanmuApi, owner.Token).ConfigureAwait(true);
        if (!IsCurrentDanmakuFallback(owner)) return null;
        Log.Debug("danmaku", $"零弹幕兜底：搜索 error={error} 候选={matches.Episodes.Count}");
        if (error.Length > 0)
        {
            DanmakuStatus = $"{emptySources}；{error}";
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
                    fetched = await _dandanPlay.GetCommentsAsync(candidate.EpisodeId, false,
                        DanmakuSource.DanmuApi, owner.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) { return null; }
                catch (DandanPlayException readError)
                {
                    if (!IsCurrentDanmakuFallback(owner)) return null;
                    lastError = readError.Message;
                    continue;
                }
                if (!IsCurrentDanmakuFallback(owner)) return null;
                Log.Debug("danmaku", $"零弹幕兜底：候选 {candidate.EpisodeId} 读取 {fetched.Count} 条");
                if (fetched.Count > 0)
                {
                    var merged = new List<(DanmakuSource Source, DandanPlayEpisode Episode)>(2);
                    // 弹弹play 匹配成功但零条时也保留这项选择，发送仍要用它作为目标；为它再读一次会命中缓存。
                    if (_danmakuEpisode is { } dandan)
                        merged.Add((DanmakuSource.DandanPlay, dandan));
                    merged.Add((DanmakuSource.DanmuApi, candidate));
                    await LoadSourcesAsync(merged, owner).ConfigureAwait(true);
                    return null;
                }
            }
        }

        if (!IsCurrentDanmakuFallback(owner)) return null;
        // 弹弹play 已经有内容时不拿空结果或候选去覆盖它。
        if (_danmakuDandanCount > 0) return $"{emptySources}；已保留弹弹play 的现有弹幕。";
        if (matches.HasMore)
            return $"{emptySources}；备用搜索结果不完整，未自动切换来源行，请手动搜索。";
        if (candidates.Count == 0)
        {
            return $"{emptySources}，也没有找到同作品的其它来源行；请手动搜索。";
        }
        _danmakuCandidates = candidates;
        _danmakuCandidatesSource = DanmakuSource.DanmuApi;
        _danmakuCandidatesVersion++;
        OnPropertyChanged(nameof(DanmakuCandidatesVersion));
        return $"{emptySources}；已列出同作品候选，请选择其它来源行。"
            + (lastError is not null ? $"部分候选读取失败：{lastError}。" : "");
    }

    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode,
        CancellationToken cancellationToken = default) =>
        SearchDanmakuAsync(title, episode, null, null, DefaultSearchSource(), cancellationToken);

    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode,
        DanmakuSource source, CancellationToken cancellationToken = default) =>
        SearchDanmakuAsync(title, episode, null, null, source, cancellationToken);

    /// <summary>季与首播日期只用于 danmu_api；官方面板可显式填写或清空 TMDB 编号，其他调用保留当前条目编号优先。</summary>
    internal async Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, DanmakuSource source, CancellationToken cancellationToken = default,
        DandanPlayTmdbId? tmdb = null, bool preferCurrentTmdb = true)
    {
        if (!DanmakuAvailable || !_playback.IsPlaying) return DandanPlaySearchResult.Empty;
        if (!DanmakuSourceRules.Includes(Settings.Danmaku.Source, source)
            || !DanmakuSourceRules.IsSourceReady(Settings, source))
        {
            DanmakuStatus = $"当前弹幕来源未包含或尚未配置 {DanmakuSourceRules.SourceName(source)}。";
            return DandanPlaySearchResult.Empty;
        }
        _danmakuSearch?.Cancel();
        _danmakuSearch?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _danmakuSearch = cancellation;
        var token = cancellation.Token;
        var request = ++_danmakuSearchRequest;
        var context = CaptureInteraction();
        DanmakuStatus = $"正在搜索{DanmakuSourceRules.SourceName(source)}…";
        try
        {
            // 显式输入属于本次搜索；空编号的面板调用不再悄悄补回当前条目编号。
            if (source != DanmakuSource.DandanPlay) tmdb = null;
            if (tmdb is null && preferCurrentTmdb && source == DanmakuSource.DandanPlay && _nowPlaying is { } item)
            {
                var typed = title.Trim();
                var currentTitle = DanmakuSearchTitle.Trim();
                if (typed.Length == 0 || string.Equals(typed, currentTitle, StringComparison.OrdinalIgnoreCase))
                {
                    tmdb = (await DanmakuSeriesFactsAsync(item, token).ConfigureAwait(true)).Tmdb;
                    if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable)
                        return DandanPlaySearchResult.Empty;
                }
            }
            if (tmdb is not null) DanmakuStatus = "正在按 TMDB 编号搜索弹弹play…";
            var (matches, error, _) = await SearchSourceAsync(title, episode, season, airDate, source, token, tmdb).ConfigureAwait(true);
            if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable)
                return DandanPlaySearchResult.Empty;
            if (error.Length > 0)
            {
                DanmakuStatus = error;
                return DandanPlaySearchResult.Empty;
            }
            if (tmdb is not null)
            {
                DanmakuStatus = matches.HasMore
                    ? "弹弹play 返回了多个候选，请指定集数后重试。"
                    : matches.Episodes.Count == 0
                        ? "弹弹play 按 TMDB 编号没有找到对应剧集，请检查编号或集数后重试。"
                        : $"按 TMDB 编号找到 {matches.Episodes.Count} 个剧集（弹弹play），请选择与当前视频对应的一项。";
            }
            else
            {
                DanmakuStatus = matches.HasMore
                    ? "搜索结果过多，请输入更完整的片名或指定集数后重试。"
                    : matches.Episodes.Count == 0
                        ? $"{DanmakuSourceRules.SourceName(source)} 没有找到对应剧集，请尝试其他片名、季或首播日期。"
                        : $"找到 {matches.Episodes.Count} 个剧集（{DanmakuSourceRules.SourceName(source)}），请选择与当前视频对应的一项。"
                            + AirDateNote(matches);
            }
            return matches;
        }
        catch (OperationCanceledException) { return DandanPlaySearchResult.Empty; }
    }

    internal readonly record struct DanmakuSourceSearch(DanmakuSource Source, DandanPlaySearchResult Result);

    /// <summary>
    /// 面板搜索：按当前来源模式逐个查询。官方按 TMDB 编号或片名，自部署只按片名、季与首播日期；
    /// 合并模式把两边的候选一起交还给面板，状态只汇总一条。
    /// </summary>
    internal async Task<IReadOnlyList<DanmakuSourceSearch>> SearchDanmakuSourcesAsync(
        string title, string? episode, int? season, DanmakuAirDate? airDate, DandanPlayTmdbId? tmdb,
        IReadOnlyList<DanmakuSource>? only = null, CancellationToken cancellationToken = default)
    {
        if (!DanmakuAvailable || !_playback.IsPlaying) return [];
        var sources = only ?? DanmakuSourceRules.AvailableSources(Settings);
        if (sources.Count == 0) return [];
        _danmakuSearch?.Cancel();
        _danmakuSearch?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        _danmakuSearch = cancellation;
        var token = cancellation.Token;
        var request = ++_danmakuSearchRequest;
        var context = CaptureInteraction();
        var found = new List<DanmakuSourceSearch>(sources.Count);
        var parts = new List<string>(sources.Count);
        var any = false;
        DanmakuStatus = "正在搜索弹幕…";
        try
        {
            foreach (var source in sources)
            {
                var official = source == DanmakuSource.DandanPlay;
                var name = DanmakuSourceRules.SourceName(source);
                var (matches, error, _) = await SearchSourceAsync(title, episode, official ? null : season,
                    official ? null : airDate, source, token, official ? tmdb : null).ConfigureAwait(true);
                if (!IsCurrentPlayback(context) || request != _danmakuSearchRequest || !DanmakuAvailable) return [];
                if (error.Length > 0)
                {
                    parts.Add($"{name}：{error}");
                    continue;
                }
                found.Add(new(source, matches));
                any |= matches.Episodes.Count > 0;
                parts.Add(matches.HasMore
                    ? $"{name} 结果过多，请细化片名、集数或编号"
                    : matches.Episodes.Count == 0
                        ? $"{name} 没有找到对应剧集"
                        : official && tmdb is not null
                            ? $"{name} 按 TMDB 编号找到 {matches.Episodes.Count} 个剧集"
                            : $"{name} 找到 {matches.Episodes.Count} 个剧集" + AirDateNote(matches));
            }
        }
        catch (OperationCanceledException) { return []; }
        DanmakuStatus = string.Join("；", parts) + (any ? "，请选择与当前视频对应的一项。" : "。");
        return found;
    }

    /// <summary>首播日期把结果筛空时，后面的结果是不带日期重算的；状态里必须说清楚，别让人以为日期生效了。</summary>
    private static string AirDateNote(DandanPlaySearchResult matches) =>
        matches.AirDateIgnored ? "，首播日期没有匹配到，已忽略日期" : "";

    private async Task<(DandanPlaySearchResult Result, string Error, DandanPlayErrorKind Kind)> SearchSourceAsync(
        string title, string? episode, int? season, DanmakuAirDate? airDate, DanmakuSource source,
        CancellationToken token, DandanPlayTmdbId? tmdb = null)
    {
        try
        {
            DandanPlaySearchResult result;
            if (tmdb is { } id && source == DanmakuSource.DandanPlay)
                result = await _dandanPlay.SearchByTmdbAsync(id, episode, token).ConfigureAwait(true);
            else result = await _dandanPlay.SearchAsync(title, episode, season, airDate, source, token).ConfigureAwait(true);
            return (result, "", DandanPlayErrorKind.Other);
        }
        catch (DandanPlayException error) { return (DandanPlaySearchResult.Empty, error.Message, error.Kind); }
    }

    internal Task LoadDanmakuAsync(DandanPlayEpisode episode) =>
        LoadDanmakuAsync(episode, DanmakuSource.DandanPlay);

    internal async Task LoadDanmakuAsync(DandanPlayEpisode episode, DanmakuSource source)
    {
        if (!DanmakuAvailable || !_playback.IsPlaying) return;
        if (!DanmakuSourceRules.Includes(Settings.Danmaku.Source, source)
            || !DanmakuSourceRules.IsSourceReady(Settings, source))
        {
            DanmakuStatus = $"当前弹幕来源未包含或尚未配置 {DanmakuSourceRules.SourceName(source)}。";
            return;
        }
        var selections = new List<(DanmakuSource Source, DandanPlayEpisode Episode)> { (source, episode) };
        var context = CaptureInteraction();
        var result = await LoadSourcesAsync(selections).ConfigureAwait(true);
        // 只有手动选择并成功读取才记住；失败不覆盖上一次可用记录。
        if (result is not null && _danmakuFetched && IsCurrentPlayback(context)) RememberDanmaku(episode, source);
    }

    private readonly record struct DanmakuLoadOwner(InteractionContext Playback, int ConnectionVersion,
        int SearchRequest, int LoadRequest, CancellationToken Token);

    private readonly record struct DanmakuLoadResult(DandanPlayEpisode? EmptyDanmuApiEpisode, string? Error);

    private bool IsCurrentDanmakuLoad(DanmakuLoadOwner owner) => DanmakuAvailable && _playback.IsPlaying
        && IsCurrentPlayback(owner.Playback) && !owner.Token.IsCancellationRequested
        && owner.ConnectionVersion == DanmakuConnectionVersion && owner.LoadRequest == _danmakuRequest;

    private bool IsCurrentDanmakuFallback(DanmakuLoadOwner owner) =>
        IsCurrentDanmakuLoad(owner) && owner.SearchRequest == _danmakuSearchRequest;

    private DanmakuLoadOwner BeginDanmakuLoad()
    {
        var context = CaptureInteraction();
        var connectionVersion = DanmakuConnectionVersion;
        // 新加载会取消搜索；只让兜底继承这次加载接管后的搜索代数。
        var searchRequest = CancelDanmakuSearch();
        _danmakuLoad?.Cancel();
        _danmakuLoad?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _danmakuLoad = cancellation;
        return new(context, connectionVersion, searchRequest, ++_danmakuRequest, cancellation.Token);
    }

    private async Task<DanmakuLoadResult?> LoadSourcesAsync(
        IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> selections, DanmakuLoadOwner? fallbackOwner = null)
    {
        if (!DanmakuAvailable || !_playback.IsPlaying || selections.Count == 0) return null;
        var owner = fallbackOwner ?? BeginDanmakuLoad();
        bool Current() => fallbackOwner is null ? IsCurrentDanmakuLoad(owner) : IsCurrentDanmakuFallback(owner);
        if (!Current()) return null;

        _danmakuComments = [];
        _danmakuEpisode = null;
        _danmakuDanmuApiEpisode = null;
        _danmakuFetched = false;
        RefreshDanmakuHeat();
        _danmakuDandanCount = 0;
        _danmakuDanmuApiCount = 0;
        _danmakuLabel = selections[0].Episode.Label;
        _danmakuWarning = "";
        _danmakuSourceSummary = string.Join(" + ",
            selections.Select(selection => DanmakuSourceRules.SourceName(selection.Source)));
        ResetDanmakuInput(preserveDraft: true);
        _danmakuTransfer++;
        DanmakuStatus = $"正在加载{_danmakuSourceSummary} 弹幕：{_danmakuLabel}…";
        await ClearDanmakuAsync().ConfigureAwait(true);
        if (!Current()) return null;

        var comments = new List<DanmakuComment>();
        var loaded = new List<string>();
        var errors = new List<string>();
        var sourceLabels = new List<string>();
        var danmuApiFailed = false;
        foreach (var (source, episode) in selections)
        {
            if (!DanmakuSourceRules.Includes(Settings.Danmaku.Source, source)) continue;
            try
            {
                var fetched = await _dandanPlay.GetCommentsAsync(episode.EpisodeId,
                        source == DanmakuSource.DandanPlay && Settings.Danmaku.WithRelated, source, owner.Token)
                    .ConfigureAwait(true);
                if (!Current()) return null;
                comments.AddRange(fetched);
                if (source == DanmakuSource.DandanPlay)
                {
                    _danmakuEpisode = episode;
                    _danmakuDandanCount = fetched.Count;
                    _danmakuLabel = episode.Label;
                }
                else
                {
                    _danmakuDanmuApiEpisode = episode;
                    _danmakuDanmuApiCount = fetched.Count;
                    if (_danmakuEpisode is null) _danmakuLabel = episode.Label;
                }
                loaded.Add($"{DanmakuSourceRules.SourceName(source)} {fetched.Count} 条");
                sourceLabels.Add(DanmakuSourceRules.SourceName(source));
            }
            catch (OperationCanceledException) { return null; }
            catch (DandanPlayException error)
            {
                if (!Current()) return null;
                var name = DanmakuSourceRules.SourceName(source);
                var message = error.Message.StartsWith(name, StringComparison.Ordinal)
                    ? error.Message
                    : $"{name}：{error.Message}";
                errors.Add(message);
                if (source == DanmakuSource.DanmuApi) danmuApiFailed = true;
            }
        }
        if (!Current()) return null;
        var warning = errors.Count > 0 ? string.Join("；", errors) : null;
        if (loaded.Count == 0)
        {
            DanmakuStatus = warning ?? "没有加载到弹幕。";
            _danmakuFetched = false;
            return new(null, warning);
        }

        _danmakuComments = DanmakuComments.Combine(comments);
        _danmakuFetched = true;
        RefreshDanmakuHeat();
        _danmakuSourceSummary = string.Join(" + ", sourceLabels);
        _danmakuWarning = errors.Count > 0 ? string.Join("；", errors) : "";
        DanmakuStatus = $"来源：{string.Join(" + ", loaded)} · {_danmakuLabel}"
            + (_danmakuWarning.Length > 0 ? $"；{_danmakuWarning}" : "");
        var empty = !danmuApiFailed && _danmakuDanmuApiCount == 0 ? _danmakuDanmuApiEpisode : null;
        RefreshDanmakuInput();
        if (_danmakuSerial == 0)
        {
            DanmakuStatus = "弹幕已下载，正在等待播放器图层就绪…";
            await PingDanmakuAsync().ConfigureAwait(true);
        }
        else await PushDanmakuAsync().ConfigureAwait(true);

        return IsCurrentDanmakuFallback(owner) ? new DanmakuLoadResult(empty, warning) : null;
    }

    private async Task PushDanmakuAsync()
    {
        if (!DanmakuAvailable || !_danmakuFetched || _danmakuSerial <= 0 || !_playback.CanControl) return;
        var context = CaptureInteraction();
        var serial = _danmakuSerial;
        var transfer = ++_danmakuTransfer;
        var settings = Settings.Danmaku;
        var filter = DanmakuFilter.From(settings);
        var comments = _danmakuComments;
        bool Current() => IsCurrentPlayback(context) && serial == _danmakuSerial && transfer == _danmakuTransfer && DanmakuAvailable;
        async Task<bool> Send(string message, string? data = null)
        {
            if (!Current()) return false;
            var arguments = new List<string> { "script-message-to", MpvDanmaku.ScriptName, message,
                serial.ToString(CultureInfo.InvariantCulture), transfer.ToString(CultureInfo.InvariantCulture) };
            if (data is not null) arguments.Add(data);
            var done = await _playback.CommandAsync([.. arguments]).ConfigureAwait(true);
            if (!done && Current() && _danmakuMatchFailure?.Request != _danmakuSearchRequest)
                DanmakuStatus = "弹幕图层未能更新，请重新加载弹幕或重开播放。";
            return done && Current();
        }
        // 过滤和分块序列化可能扫四万条；放到后台线程，别在拖动样式或换片时占住 UI。
        IReadOnlyList<string> chunks;
        try
        {
            chunks = await Task.Run(() => DanmakuComments.Filter(comments, filter)
                .Chunk(128).Select(MpvDanmaku.CommentChunk).ToArray(), _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { return; }
        if (!Current()) return;
        // 过滤期间可能切了全屏或显示器，Begin 必须带发送当拍的窗口状态和修订号。
        var integrated = PictureInHostWindow;
        var options = MpvDanmaku.RenderOptions(settings, _danmakuDelay, _playback.PlayingWithSvp,
            integrated && _danmakuWindowFormBig, integrated ? _danmakuMonitorHeight : 0,
            integrated ? _danmakuWindowRevision : 0);
        if (!await Send(MpvDanmaku.Begin, options).ConfigureAwait(true)) return;
        // 分块而不是一次发送数 MB 的命令；每拍核对播放身份，旧片的迟到块也会被 Lua 的文件序号拦下。
        foreach (var chunk in chunks)
            if (!await Send(MpvDanmaku.Chunk, chunk).ConfigureAwait(true)) return;
        await Send(MpvDanmaku.Commit).ConfigureAwait(true);
    }

    private void DanmakuScriptReady(long serial)
    {
        if (!DanmakuAvailable || serial <= 0) return;
        // file-loaded 与 ping 回执可能连着到，序号相同：图层已经是这一代，只补可见性与输入态，
        // 不中断并重复推送整库。
        if (serial == _danmakuSerial)
        {
            NativeDanmakuPanelReady();
            _ = PushDanmakuVisibilityAsync();
            _ = PushDanmakuInputAsync();
            ShowDanmakuMatchFailureNotice();
            return;
        }
        // 同窗换片时旧文件的 ping 回执可能比新文件的 start-file 先到；序号没有前进就不是这一集的图层，
        // 直接丢弃，等新文件的序号到达。
        if (serial < _danmakuSerial || (_danmakuSerial == 0 && serial <= _danmakuPreviousSerial)) return;
        _danmakuSerial = serial;
        _danmakuPreviousSerial = serial;
        NativeDanmakuPanelReady();
        _ = PushDanmakuVisibilityAsync();
        _ = PushDanmakuInputAsync();
        ShowDanmakuMatchFailureNotice();
        if (_danmakuFetched) _ = PushDanmakuAsync();
    }

    private void DanmakuScriptLoaded(string receipt)
    {
        var parts = receipt.Split(':');
        if (parts.Length != 3 || !long.TryParse(parts[0], out var serial) || !long.TryParse(parts[1], out var transfer)
            || serial != _danmakuSerial || transfer != _danmakuTransfer || !DanmakuAvailable) return;
        var label = _danmakuLabel.Length > 0 ? _danmakuLabel : "当前视频";
        if (_danmakuMatchFailure?.Request == _danmakuSearchRequest) return;
        DanmakuStatus = $"来源：{_danmakuSourceSummary} · {label} · 已加载 {parts[2]} 条弹幕"
            + (_danmakuWarning.Length > 0 ? $"；{_danmakuWarning}" : "");
    }

    private void ReportDanmakuLoadResult(int request, string status, string notice)
    {
        _danmakuMatchFailure = (request, notice);
        DanmakuStatus = status;
        ShowDanmakuMatchFailureNotice();
    }

    internal void ToggleDanmaku()
    {
        if (!DanmakuAvailable) return;
        Settings.Danmaku.Show = !Settings.Danmaku.Show;
        _settings.TrySave();
        ShellPrefs.ApplyDanmaku();
    }

    internal void NudgeDanmakuDelay(double delta)
    {
        if (!DanmakuAvailable) return;
        _danmakuDelay = Math.Clamp(_danmakuDelay + delta, -300, 300);
        _ = ScheduleDanmakuPushAsync();
        _ = _playback.CommandAsync("show-text", $"弹幕延迟：{_danmakuDelay.ToString("+0.0;-0.0;0", CultureInfo.InvariantCulture)} 秒", "1200");
    }

    /// <summary>
    /// 匹配失败保留到搜索或播放身份发生变化。在独占窗口等当前文件的 Lua 握手后才显示 OSD。
    /// </summary>
    private void ShowDanmakuMatchFailureNotice()
    {
        if (!DanmakuAvailable || !DanmakuShown || _danmakuMatchFailure is not { } failure
            || failure.Request != _danmakuSearchRequest || _danmakuNotifiedMatchRequest == failure.Request) return;
        if (HeadlessPlayback && (_danmakuSerial <= 0 || !_playback.CanControl
            || _danmakuFileGeneration != _playback.ActiveFileGeneration)) return;

        _danmakuNotifiedMatchRequest = failure.Request;
        if (HeadlessPlayback) _ = ShowNativeDanmakuMatchFailureAsync(failure.Request, failure.Notice);
        else Noticed?.Invoke(failure.Notice, InfoBarSeverity.Warning);
    }

    private async Task ShowNativeDanmakuMatchFailureAsync(int request, string notice)
    {
        var sent = await _playback.CommandForActiveFileAsync(_playback.Generation, _danmakuFileGeneration,
            "show-text", notice, "2500").ConfigureAwait(true);
        if (!sent && _danmakuNotifiedMatchRequest == request) _danmakuNotifiedMatchRequest = 0;
    }
}
