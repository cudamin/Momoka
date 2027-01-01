using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>弹窗内提交搜索时确认站点。内嵌时由搜索页负责确认，避免重复弹窗。</summary>
public sealed partial class MoviePilotVersionsView : UserControl
{
    private int _visit;
    private (string Keyword, int Episode)? _initialEpisode;

    public MoviePilotVersionsView()
    {
        InitializeComponent();
        SearchInput.Loaded += (_, _) => ConfigureSubmit();
    }

    internal MoviePilotVersionsViewModel ViewModel { get; } = new();

    internal MoviePilotSearchDiagnosticsViewModel SearchDiagnostics => ViewModel.SearchDiagnostics;

    private async void OnSearchDiagnostics(object sender, RoutedEventArgs args)
    {
        try { await MoviePilotSearchDiagnosticsDialog.ShowAsync(this, SearchDiagnostics); }
        catch (InvalidOperationException error) { Momoka.Diagnostics.Log.Warn("moviepilot", "打开搜索诊断失败", error); }
    }

    /// <summary>
    /// 由 <see cref="MoviePilotSearchDialog"/> 每次弹出前调一次：接上连接服务与确认对话框，把算好的关键字填进搜索框
    /// 并发起搜索。保留关键词方便在原地改词放宽范围。
    /// <paramref name="episode"/> 是集页面带来的目标集（词里没有集号了，搜完由浏览器自动按它筛）；
    /// 初次选站取消后原词重试仍按目标集筛选，改词后解除自动筛选。
    /// </summary>
    internal void Search(MoviePilotService service, string keyword, ISystemLauncher launcher, int? episode = null)
    {
        Attach(service, launcher);
        ConfigureSubmit();
        ViewModel.Clear();
        SearchInput.Text = keyword;
        _initialEpisode = episode is { } number ? (keyword, number) : null;
        _ = SubmitAsync(keyword);
    }

    internal void Attach(MoviePilotService service, ISystemLauncher launcher, bool sharedInput = false)
    {
        _visit++;
        ViewModel.Attach(service, launcher);
        SearchProgress.Attach(ViewModel.SearchProgress);
        Browser.Attach(ViewModel.Browser);
        SearchSitePicker.Attach(ViewModel.SearchSites);
        ViewModel.UseDownloadPicker((resource, token) => MoviePilotDownloadDialog.ShowAsync(this, service, resource, token));
        // 整行隐藏，避免内嵌时保留下边距。
        SearchEntry.Visibility = sharedInput ? Visibility.Collapsed : Visibility.Visible;
        SearchInput.Visibility = SearchEntry.Visibility;
        VersionsLayout.Padding = new Thickness(sharedInput ? 0 : 16);
    }

    internal Task SearchAsync(string keyword) => ViewModel.SearchAsync(keyword);

    /// <summary>
    /// 搜索页内嵌时由页面在进入「MP 资源」来源时调一次：铺 MoviePilot 网页端上次搜索的缓存结果。
    /// 应用内搜索弹窗总是带着关键词开搜，不走这一条。
    /// </summary>
    internal Task LoadCachedResultsAsync() => ViewModel.LoadCachedResultsAsync();

    internal void Release()
    {
        _visit++;
        _initialEpisode = null;
        SearchInput.LayoutUpdated -= OnSearchInputLayoutUpdated;
        ViewModel.Cancel();
        SearchSitePicker.ClosePopup();
        Browser.ClosePopups();
    }

    private void OnSearch(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        _ = SubmitAsync(args.QueryText ?? sender.Text ?? string.Empty);

    private async Task SubmitAsync(string keyword)
    {
        var visit = _visit;
        try
        {
            if (!string.IsNullOrWhiteSpace(keyword) && !await SearchSitePicker.ConfirmSearchAsync()) return;
            if (visit != _visit || SearchInput.Text != keyword) return;
            int? episode = _initialEpisode is { } target && target.Keyword == keyword ? target.Episode : null;
            _initialEpisode = null;
            await ViewModel.SearchAsync(keyword, episode);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Momoka.Diagnostics.Log.Warn("moviepilot", "版本搜索入口失败", error); }
    }

    private void ConfigureSubmit()
    {
        SearchInput.LayoutUpdated -= OnSearchInputLayoutUpdated;
        if (Visibility == Visibility.Visible && SearchEntry.Visibility == Visibility.Visible
            && !SearchSiteSlot.ConfigureSubmit(SearchInput)) SearchInput.LayoutUpdated += OnSearchInputLayoutUpdated;
    }

    private void OnSearchInputLayoutUpdated(object? sender, object args) => ConfigureSubmit();
}
