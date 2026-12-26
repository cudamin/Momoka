using Momoka.AniBt;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>三个媒体搜索入口共用的页内弹层，子面板继续使用各自的请求与确认流程。</summary>
public sealed partial class MoviePilotSearchDialog : UserControl
{
    private MoviePilotService? _service;
    private string _connectionStamp = "";
    private bool _animeMode;
    private int _generation;
    private Control? _restoreFocus;
    private CancellationTokenRegistration _sourceLifetime;

    public MoviePilotSearchDialog()
    {
        InitializeComponent();
        if (VersionsView.Content is Grid versions) versions.Background = null;
        if (SubtitlesView.Content is Grid subtitles) subtitles.Background = null;
    }

    internal MoviePilotVersionsView View => VersionsView;
    internal AniBtSearchPanel Anime => AnimeView;
    internal MoviePilotSubtitlePanel Subtitles => SubtitlesView;
    internal bool IsOpen => Visibility == Visibility.Visible;
    internal event EventHandler? Closed;

    internal void Show(MoviePilotService service, string keyword, ISystemLauncher launcher, int? episode = null)
    {
        if (!Open(service, "在 MoviePilot 搜索版本")) return;
        VersionsView.Visibility = Visibility.Visible;
        VersionsView.Search(service, keyword, launcher, episode);
        if (VersionsView.Content is Grid layout) layout.Padding = new Thickness(0);
        FocusSearch(VersionsView);
    }

    internal void Show(AniBtService animeService, MoviePilotService service, AniBtSearchQuery query, ISystemLauncher launcher)
    {
        if (!service.AniBtAvailable || !Open(service, "在 AniBT 搜索版本", anime: true)) return;
        AnimeView.Visibility = Visibility.Visible;
        AnimeView.Search(animeService, service, launcher, query);
        FocusSearch(AnimeView);
    }

    internal Task ShowSubtitlesAsync(MoviePilotService service, string keyword, (string Type, int? Season, int? Episode)? match = null)
    {
        if (!OpenSubtitles(service, keyword)) return Task.CompletedTask;
        return SubtitlesView.ViewModel.SearchAsync(keyword, match);
    }

    internal Task ShowSubtitlesAsync(MoviePilotService service, MoviePilotDetailSearch search)
    {
        if (!service.IsCurrentConnection(search.Media.ConnectionStamp) || !OpenSubtitles(service, search.Media.Title))
            return Task.CompletedTask;
        return SubtitlesView.ViewModel.LoadSubtitlesAsync(search.Media, search.Options.Episode, search);
    }

    private bool OpenSubtitles(MoviePilotService service, string keyword)
    {
        if (!Open(service, "MoviePilot 字幕")) return false;
        SubtitleHost.Visibility = Visibility.Visible;
        SubtitlesView.Attach(service);
        SubtitleSitePicker.Attach(SubtitlesView.ViewModel.SearchSites);
        SubtitleSearchInput.Text = keyword;
        PlaceSubtitleSites();
        FocusSearch(SubtitleHost);
        return true;
    }

    /// <summary>
    /// 字幕搜索框在弹层打开前一直收着，原生 AutoSuggestBox 模板也就不会创建。等它露出来后再把站点入口
    /// 搬进模板；如果这一帧仍未完成排版，挂到 LayoutUpdated 上补一次，避免站点选择器落在搜索框下方。
    /// </summary>
    private void PlaceSubtitleSites()
    {
        if (!IsOpen || SubtitleHost.Visibility != Visibility.Visible) return;

        SubtitleSearchInput.ApplyTemplate();
        var placed = SearchSiteSlot.Place(SubtitleSearchInput, SubtitleSitePicker);
        var alreadyPlaced = SubtitleSitePicker.Parent is Grid parent && !ReferenceEquals(parent, SubtitleEntry);
        if (placed || alreadyPlaced)
        {
            SubtitleSearchInput.LayoutUpdated -= OnSubtitleSearchLayoutUpdated;
            SubtitleSitePicker.Visibility = Visibility.Visible;
            return;
        }

        SubtitleSitePicker.Visibility = Visibility.Collapsed;
        SubtitleSearchInput.LayoutUpdated -= OnSubtitleSearchLayoutUpdated;
        SubtitleSearchInput.LayoutUpdated += OnSubtitleSearchLayoutUpdated;
    }

    private void OnSubtitleSearchLayoutUpdated(object? sender, object args) => PlaceSubtitleSites();

    private bool Open(MoviePilotService service, string title, bool anime = false)
    {
        Hide();
        if (!service.Available) return false;
        _restoreFocus = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        _service = service;
        _connectionStamp = service.ConnectionStamp;
        _animeMode = anime;
        _generation++;
        service.AvailabilityChanged += OnAvailabilityChanged;
        service.AniBtAvailabilityChanged += OnAvailabilityChanged;
        SearchDialogTitle.Text = UiText.Translate(title);
        VersionsView.Visibility = Visibility.Collapsed;
        AnimeView.Visibility = Visibility.Collapsed;
        SubtitleHost.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        FitSurface();
        VersionsView.EnsureSearchSitesPlaced();
        return true;
    }

    internal void BindSourceLifetime(CancellationToken cancellationToken)
    {
        _sourceLifetime.Dispose();
        if (!IsOpen) return;
        var generation = _generation;
        _sourceLifetime = cancellationToken.Register(() => DispatcherQueue.TryEnqueue(() =>
        {
            if (IsOpen && generation == _generation) Hide();
        }));
    }

    internal void Hide()
    {
        if (!IsOpen) return;
        _generation++;
        _sourceLifetime.Dispose();
        SubtitleSearchInput.LayoutUpdated -= OnSubtitleSearchLayoutUpdated;
        SubtitleSitePicker.Visibility = Visibility.Collapsed;
        if (_service is { } service)
        {
            service.AvailabilityChanged -= OnAvailabilityChanged;
            service.AniBtAvailabilityChanged -= OnAvailabilityChanged;
        }
        _service = null;
        SubtitleSitePicker.ClosePopup();
        VersionsView.Release();
        AnimeView.Release();
        SubtitlesView.Release();
        Visibility = Visibility.Collapsed;
        var restore = _restoreFocus;
        _restoreFocus = null;
        Closed?.Invoke(this, EventArgs.Empty);
        if (restore is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible })
            restore.Focus(FocusState.Programmatic);
    }

    private void OnAvailabilityChanged(object? sender, EventArgs args)
    {
        if (_service is not { } service || ConnectionCurrent(service)) return;
        var generation = _generation;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsOpen && generation == _generation && ReferenceEquals(sender, _service)) Hide();
        });
    }

    private bool ConnectionCurrent(MoviePilotService service) => service.Available
        && service.IsCurrentConnection(_connectionStamp) && (!_animeMode || service.AniBtAvailable);

    private void OnClose(object sender, RoutedEventArgs args) => Hide();
    private void OnUnloaded(object sender, RoutedEventArgs args) => Hide();

    private void OnScrimPressed(object sender, PointerRoutedEventArgs args)
    {
        if (HasChildPopup()) return;
        args.Handled = true;
        Hide();
    }

    private void OnSurfacePressed(object sender, PointerRoutedEventArgs args) => args.Handled = true;

    private void OnDialogKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape || args.Handled || HasChildPopup()) return;
        args.Handled = true;
        Hide();
    }

    private bool HasChildPopup() => XamlRoot is { } root
        && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.IsOpen);

    private void FocusSearch(DependencyObject panel)
    {
        var generation = _generation;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsOpen || generation != _generation) return;
            UpdateLayout();
            var input = FindSearch(panel);
            if (input is null || !input.Focus(FocusState.Programmatic)) SearchDialogClose.Focus(FocusState.Programmatic);
        });
    }

    private static AutoSuggestBox? FindSearch(DependencyObject node)
    {
        if (node is AutoSuggestBox { Visibility: Visibility.Visible } input) return input;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            if (FindSearch(VisualTreeHelper.GetChild(node, index)) is { } found) return found;
        return null;
    }

    private void OnDialogSizeChanged(object sender, SizeChangedEventArgs args) => FitSurface();

    private void FitSurface()
    {
        var padding = (Thickness)Application.Current.Resources["EgPanelPadding"];
        var caption = Windowing.HostWindow.BrowseTitleBarHeight(XamlRoot);
        var gap = (double)Application.Current.Resources["EgSpaceM"];
        var reserved = caption > 0 ? caption + 2 * gap : padding.Top + padding.Bottom;
        var height = Math.Clamp(DialogRoot.ActualHeight - reserved, 0, SearchDialogSurface.MaxHeight);
        var inset = caption > 0 ? DialogBounds.Insets(DialogRoot.ActualHeight, height, caption, gap) : padding;
        SearchDialogSurface.Margin = new Thickness(padding.Left, inset.Top, padding.Right, inset.Bottom);
        SearchDialogSurface.Width = Math.Clamp(DialogRoot.ActualWidth - padding.Left - padding.Right, 0, SearchDialogSurface.MaxWidth);
        SearchDialogSurface.Height = height;
        SubtitleSitePicker.SetCompact(SearchDialogSurface.Width < 560 ? 108 : 180);
    }

    private void OnSubtitleInputLoaded(object sender, RoutedEventArgs args)
    {
        PlaceSubtitleSites();
    }

    private async void OnSubtitleSearch(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try { await SearchSubtitlesAsync(args.QueryText ?? sender.Text ?? ""); }
        catch (Exception error) { Log.Warn("moviepilot", "字幕搜索入口失败", error); }
    }

    private async void OnSubtitleSearchRequested(object? sender, EventArgs args)
    {
        try { await SearchSubtitlesAsync(SubtitleSearchInput.Text ?? ""); }
        catch (Exception error) { Log.Warn("moviepilot", "字幕选站搜索失败", error); }
    }

    private Task SearchSubtitlesAsync(string keyword)
    {
        if (!IsOpen || _service is not { } service || !ConnectionCurrent(service)) return Task.CompletedTask;
        return SubtitlesView.ViewModel.HasSelectedMedia
            ? SubtitlesView.ViewModel.ReloadAsync() : SubtitlesView.SearchAsync(keyword);
    }

    private void OnSubtitleTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (IsOpen && args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && args.CheckCurrent()) SubtitlesView.Clear();
    }
}
