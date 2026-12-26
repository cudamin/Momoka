using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// MoviePilot 搜索页里那一段的视图。全部内容都是 <see cref="MoviePilotSearchViewModel"/> 的；这里留的只有
/// 视图才做得了的几件事：把连接服务和按季设置接进视图模型、把页面共享的搜索框提交转成一次搜索、点某条
/// 结果的「搜索资源」时把资源覆盖面板盖上来（那要 <c>XamlRoot</c>，只有在树里的控件给得出），以及把卡片
/// 被调用（点封面/片名/回车）转给视图模型的打开动作。
/// <para>
/// 和别的页一样自建视图模型、构造时就建好（<c>x:Bind</c> 不许有 null 根，见 <see cref="FilterPanel"/>）；季选择
/// 对话框使用 MoviePilot 的统一失效守卫；电影按钮按明确状态直接执行，不再二次确认。
/// </para>
/// </summary>
public sealed partial class MoviePilotSearchPanel : UserControl
{
    // 与详情页共用图片遮罩的墨色，透明端也保持相同 RGB，避免透明白插值形成亮带。
    public static Windows.UI.Color FadeStart() => Fade(0);
    public static Windows.UI.Color FadeMiddle() => Fade(180);
    public static Windows.UI.Color FadeEnd() => Fade(255);

    public static CornerRadius PosterBottomCorners()
    {
        var poster = (CornerRadius)Application.Current.Resources["EgPosterCornerRadius"];
        return new CornerRadius(0, 0, poster.BottomRight, poster.BottomLeft);
    }
    private static Windows.UI.Color Fade(byte alpha)
    {
        var ink = Momoka.Emby.DetailHero.ScrimInk;
        return Windows.UI.Color.FromArgb(alpha, ink.R, ink.G, ink.B);
    }

    private MoviePilotService? _service;
    private ISystemLauncher? _launcher;
    private (Button Button, MoviePilotResult Row, FocusState State)? _returnTarget;
    internal event Action<bool>? ResourceVisibilityChanged;
    private bool _active;
    private int _visit;

    public MoviePilotSearchPanel()
    {
        InitializeComponent();
        ResourceOverlay.Closed += OnResourceClosed;
    }

    internal MoviePilotSearchViewModel ViewModel { get; } = new();

    // 由搜索页承载，跨过共享页头。仍由本面板持有并随本次搜索一起释放。
    internal MoviePilotResourcePanel ResourceOverlay { get; } = new() { Visibility = Visibility.Collapsed };

    internal double ScrollOffset => Results.ScrollView?.VerticalOffset ?? 0;

    internal void RestoreScroll(double offset)
    {
        Results.UpdateLayout();
        Results.ScrollView?.ScrollTo(0, offset,
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    /// <summary>
    /// 由 <see cref="LibraryPage"/> 在它那唯一一处解析块里调一次：把连接服务交给视图模型、把「电视剧订阅季设置」
    /// 接到本控件的 <c>XamlRoot</c> 上，并把「搜索资源」的入口交给视图模型（它只把媒体递回来，开面板归这里）。
    /// </summary>
    internal void Attach(MoviePilotService service, ISystemLauncher launcher,
        Action<MoviePilotMedia, MoviePilotSubscription?>? openMedia = null)
    {
        var beforeRelease = _visit;
        Release();
        if (_visit != unchecked(beforeRelease + 1)) return;
        _service = service;
        _launcher = launcher;
        _active = true;
        var queue = DispatcherQueue;
        var visit = _visit;
        ViewModel.Attach(service, action => queue.TryEnqueue(() => action()));
        if (!_active || visit != _visit) return;
        ViewModel.UseResourceOpener(ShowResourcesAsync);
        ViewModel.UseSeasonPicker((media, token) => MoviePilotSeasonPicker.ShowAsync(this, service, media, "", media.Season, token));
        ViewModel.UseSystemNotification(SystemNotification.Show);
        if (openMedia is not null) ViewModel.UseMediaOpener(openMedia);
    }

    internal Task PrepareSearchAsync()
    {
        if (!_active) return Task.CompletedTask;
        ResetToSearch();
        return ViewModel.SearchAsync("");
    }

    /// <summary>页面上那个共享搜索框提交、且此刻在 MoviePilot 段时，由页面把词转到这里。</summary>
    internal Task SearchAsync(string term)
    {
        if (!_active) return Task.CompletedTask;
        ResetToSearch();
        return ViewModel.SearchAsync(term);
    }

    /// <summary>同页换搜索来源只取消本次查询，不永久停用，也不自动重新搜索。</summary>
    internal void CancelSearch()
    {
        // 完成的查询令牌也拥有卡片动作；换来源只取消仍在飞的搜索。
        if (ViewModel.Busy) ViewModel.Cancel();
        ResetToSearch();
    }

    /// <summary>真正离页时退订单例事件、解除页面回调并释放结果；返回时由 Attach 重新接线。</summary>
    internal void Release()
    {
        _active = false;
        var visit = ++_visit;
        _service = null;
        _launcher = null;
        ViewModel.Release();
        if (visit != _visit) return;
        ResetToSearch();
    }

    /// <summary>点「搜索资源」只准备站点与媒体。用户在资源面板提交后才搜索。</summary>
    private Task ShowResourcesAsync(MoviePilotMedia media)
    {
        // 资源层和订阅列表同属页面。换来源后保留的卡片命令不能在别的来源上打开它。
        if (!_active || Visibility != Visibility.Visible || ResourceOverlay.Visibility == Visibility.Visible
            || _service is null || _launcher is null) return Task.CompletedTask;

        _returnTarget = XamlRoot is { } root && FocusManager.GetFocusedElement(root) is
            Button { Name: "SearchResources", Tag: MoviePilotResult row } opener && ReferenceEquals(row.Media, media)
            ? (opener, row, opener.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic)
            : null;
        ResourceOverlay.Open(_service, media, _launcher);
        ResourceOverlay.IsEnabled = true;
        ResourceOverlay.Visibility = Visibility.Visible;
        // 两页都有正文和可聚焦的控件，切换时在同一帧交接显示与键盘范围。
        SearchContent.Visibility = Visibility.Collapsed;
        ResourceVisibilityChanged?.Invoke(true);
        ResourceOverlay.FocusBack(_returnTarget?.State ?? FocusState.Programmatic);
        return Task.CompletedTask;
    }

    /// <summary>点一张结果卡：进这部媒体的订阅页（唯一对上的订阅随行，见视图模型的 <c>Open</c>）。</summary>
    private void OnOpenResult(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: MoviePilotResult result }) return;
        OpenResult(result);
    }

    /// <summary>探针：绕开真实指针，直接走「卡片被调用」这一支。</summary>
    internal void OpenResult(MoviePilotResult result) => ViewModel.Open(result);

    private void OnResourceClosed(object? sender, EventArgs e)
    {
        if (ResourceOverlay.Visibility != Visibility.Visible || !ResourceOverlay.IsEnabled) return;
        // 禁用时框架会自动移焦。只在用户还留在资源面板中时归还焦点。
        var target = ResourceOverlay.OwnsFocus() ? _returnTarget : null;
        ResetToSearch();
        if (target is { } t && _active && Visibility == Visibility.Visible && XamlRoot is { } root
            && ReferenceEquals(t.Button.XamlRoot, root) && t.Button.IsLoaded && t.Button.IsEnabled
            && ReferenceEquals(t.Button.Tag, t.Row) && t.Row.CanSearchResources && ViewModel.Results.Contains(t.Row))
            t.Button.Focus(t.State);
    }

    /// <summary>返回、切换来源、重搜和离页都立即停止旧面板的输入与请求。</summary>
    private void ResetToSearch()
    {
        _returnTarget = null;
        ResourceOverlay.IsEnabled = false;
        ResourceOverlay.Visibility = Visibility.Collapsed;
        if (SearchContent.Visibility != Visibility.Visible)
        {
            SearchContent.Visibility = Visibility.Visible;
            ResourceVisibilityChanged?.Invoke(false);
        }
        ResourceOverlay.Release();
    }
}
