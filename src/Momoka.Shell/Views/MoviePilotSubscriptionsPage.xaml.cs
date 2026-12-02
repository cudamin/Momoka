using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Theming;

namespace Momoka.Shell.Views;

/// <summary>订阅库标签。默认停在「订阅」（用户 2026-11-29 点名：主页标题进来先看当前订阅）。</summary>
internal enum SubscriptionLibraryTab
{
    Detail,
    Subscriptions,
    Popular,
    History
}

/// <summary>
/// MoviePilot 订阅库目的地。侧栏按电影／电视剧分类，首页媒体库入口与主页那两排的标题汇总到同一页。
/// </summary>
/// <param name="Open">
/// 点一张订阅之后往哪儿走。外壳递进来（打开订阅详情是外壳的事），页面只负责把卡片交出去。
/// </param>
/// <param name="OpenMedia">
/// 热门订阅卡片的去处：按 <see cref="MoviePilotMedia"/> 打开纯媒体详情页（外壳的 <c>OpenMoviePilotMedia</c>）。
/// </param>
internal sealed record MoviePilotSubscriptionsRequest(
    MoviePilotService Service, string Key, Action<MoviePilotSubscription> Open, Action<MoviePilotMedia>? OpenMedia = null)
{
    internal const string LibraryKey = HomeLibraryLayout.SubscriptionLibraryKey;
    internal const string LibraryTitle = "MP 订阅库";
    internal string Title => UiText.Translate(Key == LibraryKey ? LibraryTitle : HomeLayout.FixedTitle(Key)!);

    /// <summary>
    /// 当前标签。写在这张请求上而不是页面里，是因为返回/前进会带着同一份请求重建页面：
    /// 从「详情」点进一条订阅再返回，应该回到「详情」，而不是被默认值拉回「订阅」。
    /// </summary>
    internal SubscriptionLibraryTab Tab { get; set; } = SubscriptionLibraryTab.Subscriptions;
}

/// <summary>
/// 一页 MoviePilot 订阅库（电影、电视剧或汇总）。数据和刷新来自这一页自己的
/// <see cref="MoviePilotHomeSubscriptions"/>；三个标签只是同一份数据的三种读法：
/// 海报墙、横幅墙、热门推荐。这一页另加标题、读取中的转圈、空态与「连不上就退出去」的寿命管理。
/// </summary>
public sealed partial class MoviePilotSubscriptionsPage : Page, IShellContent
{
    private readonly MoviePilotHomeSubscriptions _standby = new();
    // 与媒体库分类胶囊同一套：选中态是「正文墨与窗口底混出的一档中灰」，主题变了要重算。
    private readonly SolidColorBrush _tabSelected = new();
    private readonly SolidColorBrush _tabForeground = new();
    private MoviePilotSubscriptionsRequest? _request;
    private MoviePilotHomeSubscriptions? _owner;
    private MoviePilotSubscriptionsViewModel? _observed;
    private SubscriptionLibraryTab _tab = SubscriptionLibraryTab.Subscriptions;

    public MoviePilotSubscriptionsPage()
    {
        InitializeComponent();

        UpdateTabColors(ThemeHost.Current);
        foreach (var tab in new[] { DetailTabButton, SubscriptionsTabButton, PopularTabButton, HistoryTabButton })
        {
            foreach (var key in new[] { "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver",
                "ToggleButtonBackgroundCheckedPressed" }) tab.Resources[key] = _tabSelected;
            foreach (var key in new[] { "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver",
                "ToggleButtonForegroundCheckedPressed" }) tab.Resources[key] = _tabForeground;
        }

        Loaded += (_, _) =>
        {
            ThemeHost.Changed -= UpdateTabColors;
            ThemeHost.Changed += UpdateTabColors;
            UpdateTabColors(ThemeHost.Current);
        };
        Unloaded += (_, _) => ThemeHost.Changed -= UpdateTabColors;
    }

    private void UpdateTabColors(UiTheme theme)
    {
        _tabSelected.Color = ThemeHost.ToColor(theme.Colors.Text.Mix(theme.Colors.Window, 0.6));
        _tabForeground.Color = ThemeHost.ToColor(theme.Colors.Text);
    }

    /// <inheritdoc />
    public object? NavigationRequest => _request;

    internal MoviePilotSubscriptionsViewModel ViewModel => (_owner ?? _standby).ViewModel;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is MoviePilotSubscriptionsRequest request) Attach(request);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }

    internal void Attach(MoviePilotSubscriptionsRequest request)
    {
        Release();
        _request = request;
        Tag = request.Key; // Back/forward adopts the page tag before the same-destination guard.

        // 自己持一份订阅数据与读取生命周期：这一页和主页读的是同一份服务器数据，
        // 但离开其中一页不应取消另一页的读取。没有横排来触发读取，所以这里直接 Attach。
        _owner = new MoviePilotHomeSubscriptions();
        _owner.ViewModel.UsePageCategory(request.Key);
        _owner.Attach(request.Service, request.Open);
        // 读取中／空态那两块是页面函数（还要认当前标签），所以是 OneTime 绑定 + 手动 Update；
        // 数据回来时视图模型只喊属性变化，得把它接上，否则转圈会一直挂在屏上。
        _observed = _owner.ViewModel;
        _observed.PropertyChanged += OnViewModelChanged;

        var series = request.Key == HomeLayout.MoviePilotSeries;
        var all = request.Key == MoviePilotSubscriptionsRequest.LibraryKey;
        PageTitle.Text = request.Title;
        EmptyText.Text = all ? UiText.Translate("暂无订阅")
            : series ? UiText.Translate("暂无电视剧订阅") : UiText.Translate("暂无电影订阅");

        Wall.Attach(_owner, request.Service, request.Open);
        PosterWall.Attach(_owner, request.Service, request.Open, request.Key, all);
        Popular.ViewModel.Prepare(request.Service, series ? MoviePilotTransferRequest.TypeSeries : MoviePilotTransferRequest.TypeMovie,
            request.OpenMedia);
        Popular.Refresh();
        History.Attach(request.Service, series ? "电视剧" : "电影", all,
            ConfirmDialog.For(this, dialog => MoviePilotDialog.ShowAsync(dialog, request.Service)));

        ApplyTab(request.Tab, navigate: false);
        Bindings.Update();
    }

    /// <inheritdoc />
    public void Release()
    {
        if (_owner is null) return;
        if (_observed is { } observed) observed.PropertyChanged -= OnViewModelChanged;
        _observed = null;
        Wall.Detach();
        PosterWall.Detach();
        Popular.ViewModel.Release();
        History.Detach();
        _owner.Release();
        _owner = null;
        _request = null;
    }

    private Visibility TabLoadingVisibility()
        => _tab == SubscriptionLibraryTab.Popular ? Visibility.Collapsed : ViewModel.LoadingVisibility;

    /// <summary>「详情」的空态由页面兜底；「订阅」交给墙自带的空态，「热门订阅」交给自己那一块。</summary>
    private Visibility TabEmptyVisibility()
        => _tab == SubscriptionLibraryTab.Detail ? ViewModel.EmptyStateVisibility : Visibility.Collapsed;

    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        var tab = ReferenceEquals(sender, DetailTabButton) ? SubscriptionLibraryTab.Detail
            : ReferenceEquals(sender, PopularTabButton) ? SubscriptionLibraryTab.Popular
            : ReferenceEquals(sender, HistoryTabButton) ? SubscriptionLibraryTab.History
            : SubscriptionLibraryTab.Subscriptions;
        // 点已选中的胶囊会先被 ToggleButton 反选；这里按回去，不把三个标签全灭掉。
        if (tab == _tab) { ApplyTab(tab, navigate: false); return; }
        ApplyTab(tab);
    }

    private void ApplyTab(SubscriptionLibraryTab tab, bool navigate = true)
    {
        _tab = tab;
        if (_request is not null) _request.Tab = tab;

        DetailPanel.Visibility = tab == SubscriptionLibraryTab.Detail ? Visibility.Visible : Visibility.Collapsed;
        Wall.Visibility = tab == SubscriptionLibraryTab.Subscriptions ? Visibility.Visible : Visibility.Collapsed;
        Popular.Visibility = tab == SubscriptionLibraryTab.Popular ? Visibility.Visible : Visibility.Collapsed;
        History.Visibility = tab == SubscriptionLibraryTab.History ? Visibility.Visible : Visibility.Collapsed;

        DetailTabButton.IsChecked = tab == SubscriptionLibraryTab.Detail;
        SubscriptionsTabButton.IsChecked = tab == SubscriptionLibraryTab.Subscriptions;
        PopularTabButton.IsChecked = tab == SubscriptionLibraryTab.Popular;
        HistoryTabButton.IsChecked = tab == SubscriptionLibraryTab.History;

        // 热门只在真正切过来时拉第一页；离开就取消在途请求并清场，再进来重拉。
        if (tab == SubscriptionLibraryTab.Popular) _ = Popular.ViewModel.ActivateAsync();
        else Popular.ViewModel.Deactivate();
        if (tab == SubscriptionLibraryTab.History) _ = History.ActivateAsync();
        else History.Deactivate();

        // 两条 Visibility 是页面函数，读的是 _tab；换了标签要重算一遍。
        Bindings.Update();
        // 进页、返回与点已选中的标签（navigate: false）只摆显隐；用户换到别的标签才回顶，并让新露面的那一块
        // 从下方 6 DIP 淡入 150ms，与媒体库整面墙重新查询落定同档（2026-12-01 动效审查）。
        if (!navigate) return;
        Scroller.ChangeView(null, 0, null, true);
        FrameworkElement shown = tab switch
        {
            SubscriptionLibraryTab.Detail => DetailPanel,
            SubscriptionLibraryTab.Popular => Popular,
            _ => Wall,
        };
        HomeMotion.Reveal(shown, 0, 150, 6);
    }

    private void OnScrollerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_tab != SubscriptionLibraryTab.Popular) return;
        _ = Popular.ViewModel.LoadMoreIfNeededAsync(Scroller.VerticalOffset, Scroller.ViewportHeight, Scroller.ScrollableHeight);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MoviePilotSubscriptionsViewModel.LoadingVisibility)
            or nameof(MoviePilotSubscriptionsViewModel.EmptyStateVisibility))
            Bindings.Update();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = ViewModel.ReloadAsync();
}
