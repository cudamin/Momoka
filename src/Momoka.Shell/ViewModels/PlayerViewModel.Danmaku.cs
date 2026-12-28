using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Services;
using Momoka.Shell.Services;

namespace Momoka.Shell.ViewModels;

// WinUI 薄适配器：只把弹幕会话状态映射为可绑定属性，并转发页面命令与生命周期事件。
public sealed partial class PlayerViewModel
{
    private readonly DandanPlayClient _dandanPlay;
    private readonly PlayerDanmakuHost _danmakuHost;
    private readonly DanmakuSession _danmaku;
    private readonly DanmakuRevisionTracker<InteractionContext> _danmakuRevision = new();

    [ObservableProperty]
    public partial string DanmakuStatus { get; set; } = "弹幕来源：弹弹play；搜索作品后选择对应剧集。";

    [ObservableProperty]
    public partial string DanmakuDraft { get; set; } = "";

    [ObservableProperty]
    public partial string DanmakuSendStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DanmakuSendButtonText))]
    [NotifyPropertyChangedFor(nameof(DanmakuSendEnabled))]
    public partial bool DanmakuSending { get; set; }

    internal event Action? DanmakuRequested;
    internal event Action<string>? DanmakuMatchFailed;

    /// <summary>当前设置后端是否提供弹幕设置卡；与全局服务开关和当前播放能力分开。</summary>
    internal bool DanmakuSettingsAvailable => DanmakuSourceRules.CanRender(Settings.Mpv);
    public bool DanmakuAvailable => _danmaku.Available;
    public Visibility DanmakuControlsVisibility => DanmakuAvailable ? Visibility.Visible : Visibility.Collapsed;
    public bool DanmakuShown => _danmaku.Shown;
    internal DanmakuHeat DanmakuHeatmap => _danmaku.Heatmap;
    public bool DanmakuHeatVisible => _danmaku.HeatVisible;
    public string DanmakuToggleLabel => DanmakuShown ? "关闭弹幕" : "开启弹幕";
    public bool DanmakuSendSupported => _danmaku.SendSupported;
    internal string DanmakuSearchTitle => _danmaku.SearchTitle;
    internal string DanmakuSearchEpisode => _danmaku.SearchEpisode;
    internal string DanmakuSearchSeason => _danmaku.SearchSeason;
    internal bool DanmakuSearchIsMovie => _danmaku.SearchIsMovie;
    internal DandanPlayTmdbId? DanmakuSearchTmdb => _danmaku.SearchTmdb;
    internal int DanmakuSearchRequest => _danmaku.SearchRequest;

    internal DanmakuSettings DanmakuPreferences => _danmaku.Preferences;
    internal IReadOnlyList<DandanPlayEpisode> DanmakuCandidates => _danmaku.Candidates;
    internal DanmakuSource DanmakuCandidatesSource => _danmaku.CandidatesSource;
    internal int DanmakuCandidatesVersion => _danmaku.CandidatesVersion;
    internal int DanmakuConnectionVersion => _danmaku.ConnectionVersion;
    internal Task<FontCatalogue> DanmakuFontsAsync() => _danmakuHost.GetFontsAsync();

    internal IReadOnlyList<DanmakuSourceOption> DanmakuSearchSources() => _danmaku.SearchSources();

    internal bool DanmakuSourceReady(DanmakuSource source) => _danmaku.SourceReady(source);

    public bool DanmakuInputVisible => _danmaku.InputVisible;
    public Visibility DanmakuInputVisibility => DanmakuInputVisible ? Visibility.Visible : Visibility.Collapsed;
    public bool DanmakuCanSend => _danmaku.CanSend;
    public Visibility DanmakuSendVisibility => DanmakuCanSend ? Visibility.Visible : Visibility.Collapsed;
    public bool DanmakuSendEnabled => _danmaku.SendEnabled;
    public string DanmakuInputPlaceholder => Localization.UiText.Translate(_danmaku.InputPlaceholder);
    public string DanmakuSendButtonText => Localization.UiText.Translate(_danmaku.SendButtonText);

    internal Task<string> DanmakuEntryAirDateAsync() => _danmaku.EntryAirDateAsync(_lifetime.Token);

    internal void ChangeDanmakuPreferences(Action<DanmakuSettings> change) => _danmaku.ChangePreferences(change);

    internal void RequestDanmaku()
    {
        if (!DanmakuAvailable) return;
        if (HeadlessPlayback) _ = _danmaku.OpenPanelAsync();
        else DanmakuRequested?.Invoke();
    }

    internal void ToggleDanmaku() => _danmaku.Toggle();

    internal void NudgeDanmakuDelay(double delta) => _danmaku.NudgeDelay(delta);

    internal void SetDanmakuWindowForm(bool big, int monitorHeight) => _danmaku.SetWindowForm(big, monitorHeight);

    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode,
        CancellationToken cancellationToken = default) =>
        _danmaku.SearchAsync(title, episode, cancellationToken);

    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode, DanmakuSource source,
        CancellationToken cancellationToken = default) =>
        _danmaku.SearchAsync(title, episode, source, cancellationToken);

    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode, int? season,
        DanmakuAirDate? airDate, DanmakuSource source, CancellationToken cancellationToken = default,
        DandanPlayTmdbId? tmdb = null, bool preferCurrentTmdb = true) =>
        _danmaku.SearchAsync(title, episode, season, airDate, source, cancellationToken, tmdb, preferCurrentTmdb);

    internal Task<IReadOnlyList<DanmakuSourceSearch>> SearchDanmakuSourcesAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, DandanPlayTmdbId? tmdb, IReadOnlyList<DanmakuSource>? only = null,
        CancellationToken cancellationToken = default) =>
        _danmaku.SearchSourcesAsync(title, episode, season, airDate, tmdb, only, cancellationToken);

    internal Task LoadDanmakuAsync(DandanPlayEpisode episode) => _danmaku.LoadAsync(episode);

    internal Task LoadDanmakuAsync(DandanPlayEpisode episode, DanmakuSource source) => _danmaku.LoadAsync(episode, source);

    internal Task AutoMatchDanmakuAsync(EmbyItem item,
        IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)>? keep = null) =>
        _danmaku.AutoMatchAsync(item, keep?.Select(selection =>
            new DanmakuSelection(selection.Source, selection.Episode)).ToArray());

    [RelayCommand]
    private Task SendDanmakuAsync() => _danmaku.SendAsync();

    internal void ResetDanmakuInput(bool preserveDraft = false) => _danmaku.ResetInput(preserveDraft);

    internal void RefreshDanmakuProperties() => _danmaku.OnSettingsChanged();

    internal void ResetDanmaku(EmbyItem? item) => _danmaku.Reset(item, item is null ? null : _parent);

    internal void DanmakuScriptReady(long serial) => _danmaku.OnScriptReady(serial);
    private void DanmakuScriptLoaded(string receipt) => _danmaku.OnScriptLoaded(receipt);
    private Task SendNativeDanmakuAsync(string payload) => _danmaku.SendNativeAsync(payload);

    private Task HandleNativeDanmakuPanelAsync(string payload) =>
        MpvDanmaku.ParsePanelRequest(payload) is { } request
            ? _danmaku.HandlePanelRequestAsync(request)
            : Task.CompletedTask;

    private void OnDanmakuNotice(DanmakuNotice notice)
    {
        if (notice.MatchFailed && PictureInHostWindow && DanmakuMatchFailed is { } show) show(notice.Message);
        else Noticed?.Invoke(notice.Message, notice.Level == DanmakuNoticeLevel.Warning
            ? InfoBarSeverity.Warning : InfoBarSeverity.Informational);
    }

    private long DanmakuRevision() => _danmakuRevision.Next(CaptureInteraction());

    private void OnDanmakuPropertyChanged(string property)
    {
        switch (property)
        {
            case nameof(DanmakuSession.Available):
                OnPropertyChanged(nameof(DanmakuAvailable));
                OnPropertyChanged(nameof(DanmakuControlsVisibility));
                break;
            case nameof(DanmakuSession.Shown):
                OnPropertyChanged(nameof(DanmakuShown));
                OnPropertyChanged(nameof(DanmakuToggleLabel));
                break;
            case nameof(DanmakuSession.HeatVisible):
                OnPropertyChanged(nameof(DanmakuHeatVisible));
                break;
            case nameof(DanmakuSession.Heatmap):
                if (_danmaku.Heatmap.IsEmpty) DanmakuHeatCaption = null;
                OnPropertyChanged(nameof(DanmakuHeatmap));
                break;
            case nameof(DanmakuSession.SendSupported):
                OnPropertyChanged(nameof(DanmakuSendSupported));
                break;
            case nameof(DanmakuSession.InputVisible):
                OnPropertyChanged(nameof(DanmakuInputVisible));
                OnPropertyChanged(nameof(DanmakuInputVisibility));
                break;
            case nameof(DanmakuSession.CanSend):
                OnPropertyChanged(nameof(DanmakuCanSend));
                OnPropertyChanged(nameof(DanmakuSendVisibility));
                break;
            case nameof(DanmakuSession.SendEnabled):
                OnPropertyChanged(nameof(DanmakuSendEnabled));
                break;
            case nameof(DanmakuSession.InputPlaceholder):
                OnPropertyChanged(nameof(DanmakuInputPlaceholder));
                break;
            case nameof(DanmakuSession.Sending):
                DanmakuSending = _danmaku.Sending;
                break;
            case nameof(DanmakuSession.SendButtonText):
                OnPropertyChanged(nameof(DanmakuSendButtonText));
                break;
            case nameof(DanmakuSession.SendStatus):
                DanmakuSendStatus = Localization.UiText.Translate(_danmaku.SendStatus);
                break;
            case nameof(DanmakuSession.Draft):
                DanmakuDraft = _danmaku.Draft;
                break;
            case nameof(DanmakuSession.Status):
                DanmakuStatus = _danmaku.Status;
                break;
            case nameof(DanmakuSession.CandidatesVersion):
                OnPropertyChanged(nameof(DanmakuCandidatesVersion));
                break;
            case nameof(DanmakuSession.ConnectionVersion):
                OnPropertyChanged(nameof(DanmakuConnectionVersion));
                break;
        }
    }

    partial void OnDanmakuDraftChanged(string value) => _danmaku.Draft = value;
}
