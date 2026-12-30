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
    private Func<Task>? _initialSubtitleSearch;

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

    internal Task ShowSubtitlesAsync(MoviePilotService service, string keyword, (string Type, int? Season, int? Episode)? match = null) =>
        OpenSubtitlesAsync(service, keyword, () => SubtitlesView.ViewModel.SearchAsync(keyword, match));

    internal Task ShowSubtitlesAsync(MoviePilotService service, MoviePilotDetailSearch search) =>
        service.IsCurrentConnection(search.Media.ConnectionStamp)
            ? OpenSubtitlesAsync(service, search.Media.Title,
                () => SubtitlesView.ViewModel.LoadSubtitlesAsync(search.Media, search.Options.Episode, search))
            : Task.CompletedTask;

    private Task OpenSubtitlesAsync(MoviePilotService service, string keyword, Func<Task> search)
    {
        if (!Open(service, "MoviePilot 字幕")) return Task.CompletedTask;
        SubtitleHost.Visibility = Visibility.Visible;
        SubtitlesView.Attach(service);
        SubtitleSitePicker.Attach(SubtitlesView.ViewModel.SearchSites);
        SubtitleSearchInput.Text = keyword;
        _initialSubtitleSearch = search;
        ConfigureSubtitleSubmit();
        FocusSearch(SubtitleHost);
        return SubmitSubtitlesAsync(keyword);
    }

    // 初次选站取消后，原词重试仍携带影片身份或季集限制。改词、关闭或改连后旧请求失效。
    private async Task SubmitSubtitlesAsync(string keyword)
    {
        var generation = _generation;
        if (!IsOpen || _service is not { } service || !ConnectionCurrent(service)) return;
        if (!string.IsNullOrWhiteSpace(keyword) && !await SubtitleSitePicker.ConfirmSearchAsync()) return;
        if (generation != _generation || !IsOpen || !ConnectionCurrent(service) || SubtitleSearchInput.Text != keyword) return;
        if (_initialSubtitleSearch is { } search)
        {
            _initialSubtitleSearch = null;
            await search();
        }
        else if (SubtitlesView.ViewModel.HasSelectedMedia) await SubtitlesView.ViewModel.ReloadAsync();
        else await SubtitlesView.SearchAsync(keyword);
    }

    private void ConfigureSubtitleSubmit()
    {
        SubtitleSearchInput.LayoutUpdated -= OnSubtitleSearchLayoutUpdated;
        if (IsOpen && SubtitleHost.Visibility == Visibility.Visible && !SearchSiteSlot.ConfigureSubmit(SubtitleSearchInput))
            SubtitleSearchInput.LayoutUpdated += OnSubtitleSearchLayoutUpdated;
    }

    private void OnSubtitleSearchLayoutUpdated(object? sender, object args) => ConfigureSubtitleSubmit();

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
        if (_service is { } service)
        {
            service.AvailabilityChanged -= OnAvailabilityChanged;
            service.AniBtAvailabilityChanged -= OnAvailabilityChanged;
        }
        _service = null;
        _initialSubtitleSearch = null;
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
        if (PanelDismissal.HasChildPopup(XamlRoot)) return;
        args.Handled = true;
        Hide();
    }

    private void OnSurfacePressed(object sender, PointerRoutedEventArgs args) => args.Handled = true;

    private void OnDialogKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape || args.Handled || PanelDismissal.HasChildPopup(XamlRoot)) return;
        args.Handled = true;
        Hide();
    }

    private void FocusSearch(DependencyObject panel)
    {
        var generation = _generation;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsOpen || generation != _generation || PanelDismissal.HasChildPopup(XamlRoot)) return;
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
    }

    private void OnSubtitleInputLoaded(object sender, RoutedEventArgs args) => ConfigureSubtitleSubmit();

    private async void OnSubtitleSearch(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try { await SubmitSubtitlesAsync(args.QueryText ?? sender.Text ?? ""); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Warn("moviepilot", "字幕搜索入口失败", error); }
    }

    private void OnSubtitleTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!IsOpen || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput || !args.CheckCurrent()) return;
        _initialSubtitleSearch = null;
        SubtitlesView.Clear();
    }
}
