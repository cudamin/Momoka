using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.Presentation;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    internal void CloseSettings() => CloseSettings(animated: true);

    /// <summary>探针与页面释放用：不播淡出，立即收起。理由同 <see cref="CloseFilterImmediately"/>。</summary>
    internal void CloseSettingsImmediately() => CloseSettings(animated: false);

    private void CloseSettings(bool animated)
    {
        if (!animated)
        {
            _settingsScrimMotion?.Collapse();
            _settingsMotion?.Collapse();
            FinishSettingsClose();
            return;
        }

        (_settingsScrimMotion ??= new SurfaceMotion(SettingsScrim)).Exit(120, 0);
        if (_settingsPane is { } settings)
            (_settingsMotion ??= new SurfaceMotion(settings)).Exit(140, 8, FinishSettingsClose);
        else FinishSettingsClose();
    }

    public void Release()
    {
        if (_released) return;
        EndSelectionImmediately();
        if (_session is { } batchSession)
        {
            batchSession.PermissionsChanged -= OnBatchPermissionsChanged;
            batchSession.SourcesChanged -= OnBatchSourcesChanged;
        }
        // Frame caches one instance per page type. Non-root, incomplete and oversized pages must not
        // turn search/results or unbounded card histories into an application-lifetime cache.
        if (!ViewModel.NavigationReuseEligible || ViewModel.WindowStart > 0 || ContentScrollOffset > 1)
            NavigationCacheMode = NavigationCacheMode.Disabled;
        _timing = null;
        _released = true;
        ShellPrefs.AppearanceChanged -= OnAppearanceChanged;
        ResetWallReveal();
        if (_moviePilot is { } moviePilot) moviePilot.AvailabilityChanged -= OnMoviePilotAvailabilityChanged;
        _moviePilot = null;
        if (_settings is { } settings) settings.Settings.MoviePilot.AniBtChanged -= OnAniBtSettingChanged;
        CancelTyping();
        DetachSearchTextBox();
        _navigation++;
        SearchSitePicker.ClosePopup();
        if (_request is { } request)
        {
            if (!_waitingForNavigationFrame)
            {
                RememberScrollAnchor(allowReleased: true);
                request.ScrollOffset = ContentScrollOffset;
                request.LoadedCount = ViewModel.LoadedCount;
            }
            if (request.IsSearch)
            {
                request.SearchTerm = ViewModel.SearchText;
                request.SearchSource = SearchSource;
                if (_moviePilotPanel is { } panel)
                {
                    var snapshot = panel.ViewModel.Capture();
                    request.MoviePilotSearch = snapshot is not null
                        && string.Equals(snapshot.Term, request.SearchTerm.Trim(), StringComparison.Ordinal) ? snapshot : null;
                    request.MoviePilotScrollOffset = request.MoviePilotSearch is not null ? panel.ScrollOffset : 0;
                }
            }
        }
        _waitingForNavigationFrame = false;
        UpdateLoadingPosters();
        StopViewSwitch();
        ViewModel.Cancel();
        _pendingAnchor = null;
        _pendingScroll = null;
        _restoringAnchor = false;
        ViewModel.ReleaseSearchPosters();
        _filterPane?.Dismiss();
        // 离开这一页不播淡出：把两层的值复位，回来时看到的仍是原来那一档。
        _filterScrimMotion?.Collapse();
        _filterMotion?.Collapse();
        CloseSettings(animated: false);
        StopSourcePin();
        _moviePilotPanel?.Release();
        _moviePilotResources?.Release();
        _moviePilotSubtitles?.Release();
        _aniBtPanel?.Release();
    }
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }
    private int SearchSource
    {
        get => SourceTabs is null ? 0 : Math.Clamp(SourceTabs.SelectedIndex, 0, 4);
    }

    private bool SearchSourceAvailable => SearchSource == 0 || (_moviePilot?.Available == true
        && (SearchSource != 4 || _settings?.Settings.MoviePilot.AniBtEnabled != false));

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSourceApply) return;
        if (_pinningSource && !_sourceChosen && SourceTabs.SelectedIndex != _requestedSource)
        {
            // 控件在落定过程中把导航时写进去的选择改回了第一项：钉回这次请求要显示的来源。
            // 这里不能再走 ApplySource —— 那会把刚由请求触发的自动搜索／字幕读取当成「用户切走」收掉。
            _suppressSourceApply = true;
            try { SourceTabs.SelectedIndex = _requestedSource; }
            finally { _suppressSourceApply = false; }
            return;
        }
        // 指针按下或方向键已经先记下这是用户自己的选择；来源标签加载后补发的那一次不算，不播淡入。
        var chosen = _sourceChosen;
        _sourceChosen = true;
        _pinningSource = false;
        ResetSearchResultReveal();
        ApplySource();
        if (chosen) RevealSource();
    }

    /// <summary>
    /// 用户换来源后，新露面的那一格（媒体库结果区、搜索面板那一格或恢复说明）从下方 6 DIP 淡入 150ms，
    /// 与整面墙重新查询落定的那一段同档（2026-12-01 动效审查）。导航、来源标签加载补发与连接变化只走
    /// <see cref="ApplySource"/>，不播。
    /// </summary>
    private void RevealSource()
    {
        FrameworkElement shown = !SearchSourceAvailable ? SearchUnavailableSurface
            : SearchSource == 0 ? EmbyContent : SearchSourceHost;
        HomeMotion.Reveal(shown, 0, 150, 6);
    }

    private void ApplySource()
    {
        CancelTyping();
        SearchSitePicker.ClosePopup();
        var source = SearchSource;
        var available = SearchSourceAvailable;

        // 先把要显示的那一格接上、再让别的收手。跨页跳来的自动搜索／字幕读取就在 Ensure 里消费 ——
        // 提前 Release 会把刚发出去的那一趟取消掉（来源标签加载后补发的 SelectionChanged 会再走一遍这里）。
        FrameworkElement? active = null;
        if (available)
        {
            active = source switch
            {
                1 => EnsureMoviePilotPanel(),
                2 => EnsureMoviePilotResources(),
                3 => EnsureMoviePilotSubtitles(),
                4 => EnsureAniBtPanel(),
                _ => null
            };
        }
        if (!ReferenceEquals(_moviePilotPanel, active)) _moviePilotPanel?.CancelSearch();
        if (!ReferenceEquals(_moviePilotResources, active)) _moviePilotResources?.Release();
        if (!ReferenceEquals(_moviePilotSubtitles, active)) _moviePilotSubtitles?.Release();
        if (!ReferenceEquals(_aniBtPanel, active)) _aniBtPanel?.Release();

        if (_moviePilotPanel is { } moviePilot)
            moviePilot.Visibility = ReferenceEquals(moviePilot, active) ? Visibility.Visible : Visibility.Collapsed;
        if (_moviePilotResources is { } resources)
            resources.Visibility = ReferenceEquals(resources, active) ? Visibility.Visible : Visibility.Collapsed;
        if (_moviePilotSubtitles is { } subtitles)
            subtitles.Visibility = ReferenceEquals(subtitles, active) ? Visibility.Visible : Visibility.Collapsed;
        if (_aniBtPanel is { } aniBt)
            aniBt.Visibility = ReferenceEquals(aniBt, active) ? Visibility.Visible : Visibility.Collapsed;
        EmbyContent.Visibility = source == 0 ? Visibility.Visible : Visibility.Collapsed;
        // MoviePilot 网页端上次搜索的结果就是网页「资源搜索结果」页打开时看到的那一份。这一来源刚露面、
        // 页上还没有结果、框里也没有待搜的词时把缓存铺出来；读取失败留在空态，不挡用户自己搜。
        if (available && source == 2 && _moviePilotResources is { } cached && ViewModel.SearchText.Trim().Length == 0)
            _ = cached.LoadCachedResultsAsync();
        SearchUnavailableSurface.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
        SearchUnavailableTitle.Text = source == 4 && _settings?.Settings.MoviePilot.AniBtEnabled == false
            ? UiText.Translate("AniBT 尚未启用") : UiText.Translate("MoviePilot 尚未连接");
        SearchUnavailableMessage.Text = source == 4 && _settings?.Settings.MoviePilot.AniBtEnabled == false
            ? UiText.Translate("请在设置 → MoviePilot 中启用 AniBT；此入口会一直保留。")
            : UiText.Translate("请在设置 → MoviePilot 中启用并连接服务，然后在这里继续搜索。");
        ToolbarSurface.Visibility = _request?.IsSearch == true ? Visibility.Collapsed : ViewModel.ToolbarVisibility;
        SearchInput.PlaceholderText = source switch
        {
            1 => UiText.Translate("输入关键词，按回车搜索可订阅的影视"),
            2 => UiText.Translate("输入资源关键词，按回车搜索"),
            3 => UiText.Translate("输入片名，按回车查找影片，再点一部查看字幕"),
            4 => UiText.Translate("输入番剧名称，按回车搜索 AniBT"),
            _ => ViewModel.ExtendedSearchCategoriesVisibility == Visibility.Visible
                ? UiText.Translate("搜索影片、节目、人物、合集和播放列表") : UiText.Translate("搜索媒体库中的影片、节目和单集")
        };
        ApplyHeaderLayout();
        ViewModel.Cancel();
        ViewModel.NoticeOpen = false;
        if (_released) return;
        if (source == 0)
        {
            ViewModel.Resume(reload: false);
            ViewModel.SetEmbySourceActive(true);
        }
        else
        {
            ViewModel.SetEmbySourceActive(false);
        }
    }
}
