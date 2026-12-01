using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Theming;
using Windows.Foundation;
using Windows.UI;

namespace Momoka.Shell.Views;

/// <summary>
/// 电影、剧集、季和单集共用的详情页。All of it is <see cref="DetailViewModel"/>; what is left here is the
/// five things only a laid-out page can answer.
/// <para>
/// Those five: whether four lines were enough for 简介 (<c>IsTextTrimmed</c>, which depends on the width
/// the text was actually given), how tall this page's visible area is (the hero fills it), which element
/// the 更多 menu hangs off, which card a click came from — the sender is a laid-out <c>Button</c> and the
/// card is its content — and the context menu itself, which needs the <c>ContextRequestedEventArgs</c>
/// the shell hands over.
/// </para>
/// </summary>
public sealed partial class DetailPage : Page, IShellContent
{
    private const string Category = "详情";

    public static Visibility FileOptionsVisibility(Visibility video, Visibility pickers) =>
        video == Visibility.Visible || pickers == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    private DetailRequest? _request;

    /// <summary>
    /// Resolved on navigation, for the one thing this page cannot ask the view model for: the two card
    /// menus below open an item, and <see cref="ItemCommands"/> takes the session that does it.
    /// </summary>
    private EmbySession? _session;
    private IShellActions? _actions;
    private EmbyImageStore? _images;

    /// <summary>其他信息那一行里的数据库链接交给它开 —— 和设置页、订阅页那几个外链同一个去处。</summary>
    private ISystemLauncher? _launcher;

    /// <summary>
    /// 外壳在窗口建好后递进来的那一个（<see cref="AttachWindow"/>）：纸面上沿那条线跟着显示器走
    /// （<see cref="DetailHero.PaperLineFor"/>），而「这台显示器多大」只有它知道。每次导航都是新实例，
    /// 离开可视树时解绑（见 Unloaded）—— 不解绑就是把旧窗口拴到下辈子。
    /// </summary>
    private Windowing.HostWindow? _window;

    /// <summary>正文纸面从标题栏底边往上盖了多少，0..1；-1 是还没画过。</summary>
    private double _paperCover = -1;

    /// <summary>
    /// 刚打开的那张「更多」菜单。行是现搭的，留一份实例给自检读回（预告片与从头开始这两行只有这一页会递），
    /// 关闭时清掉并核对是不是还指着自己 —— 免得一张早关掉的菜单把后来那张的引用抹了。
    /// </summary>
    private MenuFlyout? _moreMenu;

    /// <summary>标题栏当前画的是空、半透明黑底、纸面边界还是整张纸；给滚动时的 1/255 级去重用。</summary>
    private int _paintPhase = -1;

    /// <summary>标题栏那一条算不算已经由正文纸面接管 —— 回差的另一半，见 <see cref="DetailHero.WashedOver"/>。</summary>
    private bool _washedInk;

    /// <summary>
    /// 正文纸面的上沿滚进标题栏时用的硬边渐变：上半仍是 HeroTail 的黑，下半已经是主题纸色。
    /// 重用同一支画刷，避免滚动时每一帧分配。
    /// </summary>
    private readonly LinearGradientBrush _paperBrush = new()
    {
        StartPoint = new Point(0.5, 0),
        EndPoint = new Point(0.5, 1)
    };

    public DetailPage()
    {
        NavigationTiming.Mark("page-ctor-begin");
        // Constructed with the page rather than in OnNavigatedTo, so x:Bind never has a null root: the
        // bindings are evaluated by InitializeComponent below, and a view model that arrives afterwards
        // would leave every one of them showing nothing until the first property changed.
        ViewModel = new DetailViewModel();
        NavigationTiming.Mark("init-begin");
        InitializeComponent();
        NavigationTiming.Mark("init-end");
        var cardCorners = (CornerRadius)Application.Current.Resources["EgCardCornerRadius"];
        HeroCardTop.CornerRadius = new CornerRadius(cardCorners.TopLeft, cardCorners.TopRight, 0, 0);
        HeroCardBottom.CornerRadius = new CornerRadius(0, 0, cardCorners.BottomRight, cardCorners.BottomLeft);
        WatchArtworkArrival();
        PrepareAppearance();
        PaintScrim();
        BackdropThemeSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) =>
        {
            PaintBackdropFade();
            if (_appearanceObserved) ApplyAppearance();
        });
        PrepareShowcase();
        PrepareStoreTrailerPreferences();
        PrepareCardLayout();
        PrepareCoverHover();
        PrepareStickyHeader();

        // 沉浸版式那一支单独订阅：OnViewModelChanged 是 Plex 入口夹具原样提取的契约正文，往里塞这一页新加的
        // 字段会让那份提取出来的类编译不过。视图模型与这一页同寿，挂着不用退订。
        ViewModel.PropertyChanged += OnShowcaseChanged;
        ViewModel.PropertyChanged += OnBackdropImageChanged;
        ViewModel.PropertyChanged += OnTrailerStateChanged;
        ViewModel.PropertyChanged += OnExtraStateChanged;

        // 那一栏撑满封面之后，多出来的那一截走各行之间的间距（LayoutHeroColumn）。文字变短、宽度变大时
        // 那一栏自己的高不一定变（停在 MinHeight 上），SizeChanged 不会来，所以跟着每一次布局再排一次 ——
        // 里面的换算是幂等的，算出来还是同一个数就不再写。
        HeroStack.LayoutUpdated += (_, _) => LayoutHeroColumn();

        // 集带左沿换了一张卡：把季锚点（和牌子上的季名）跟着带子走。页面这一份控件与页同寿，不用退订。
        EpisodeStrip.LeadingChanged += OnEpisodeStripLeadingChanged;

        // 上树之后把背景那一层顶到窗口的上沿一次。第一次量得到「这一页坐在工作区的哪儿」就是这时候 ——
        // 构造的时候页面还不在树上，量出来的是 0。
        // 换主题也要重画标题栏那一条上的洗：洗的是正文那张纸的颜色，而 ThemeHost 换主题改的是那支画刷自己的
        // 颜色 —— 停点上的颜色是画那一刻抄下来的，不跟着改。挂在 Loaded 上而不是构造里：这一页的实例会被复用，
        // 挂在构造里的话第二次上树时那份订阅已经在 Unloaded 里解掉了。先减再加，重复上树也只挂一支。
        Loaded += (_, _) =>
        {
            WatchArtworkArrival();
            LiftBackdrop();
            ThemeHost.Changed -= OnThemeChanged;
            ThemeHost.Changed += OnThemeChanged;
            WatchAppearance();
        };

        // Disposed rather than only cancelled, which the other pages do not need to do: this view model
        // owns a second cancellation source for the artwork, and Dispose is the one call that lets go of
        // both. It is idempotent and leaves the view model reusable, so an unload followed by a fresh
        // navigation is fine.
        Unloaded += (_, _) =>
        {
            StopStoreTrailer();
            StopScrollReveal();
            StopArtworkArrival();
            ThemeHost.Changed -= OnThemeChanged;
            StopAppearance();
            HideCoverHover();
            if (_window is not null)
            {
                _window.GeometryChanged -= OnWindowGeometryChanged;
                _window = null;
            }
            ViewModel.Dispose();
        };
    }

    /// <summary>换了主题：正文那张纸换了颜色，标题栏那一条洗的就是那个颜色。见 <see cref="PaintWash"/>。</summary>
    private void OnThemeChanged(UiTheme theme)
    {
        RefreshShowcaseBrushes();
        PaintBackdropFade();
        if (_appearanceObserved) ApplyAppearance();
        PaintWash(force: true);
    }

    /// <summary>
    /// 有背景图时压在图上的那层墨色 —— 窄窗与集页卡面不上亚克力那一层，压在图上的仍是这道实色罩子。
    /// 尾部、头部那一格和阅读遮罩都取这一个色，接缝才不会有第二档。
    /// </summary>
    private Color ScrimColor => Color.FromArgb(
        AppearanceOpacity.ScrimAlpha(DetailHero.ScrimCeiling, AppearanceOpacity.ReadingVeil),
        DetailHero.ScrimInk.R, DetailHero.ScrimInk.G, DetailHero.ScrimInk.B);

    /// <summary>
    /// 无图版式保留原渐变；普通三类详情把阅读遮罩放在固定背景，沉浸沿用滚动区的共享洗色。
    /// </summary>
    private void PaintScrim()
    {
        var ink = DetailHero.ScrimInk;

        // 高不在这里设：它跟着带子走（集页那一格按里面那一叠实测给，比 460 矮），所以绑在 ViewModel.ScrimHeight
        // 上。停点是比例，收窄不改它们，所以这五个仍然画一次就够。
        // 这一支画刷只服务「没有剧照」那一档的版面渐变（ScrimVisibility）：那一档没有背景图，设置里那一行管不着
        // 它，所以这里照原表画，不按强度缩 —— 缩到 0 就是把这个版面的底一起收走，字会浮在纸面上。
        HeroScrimBrush.GradientStops.Clear();
        foreach (var (along, alpha) in DetailHero.ScrimStops)
            HeroScrimBrush.GradientStops.Add(new GradientStop
            {
                Offset = along,
                Color = Color.FromArgb(alpha, ink.R, ink.G, ink.B)
            });

        // 尾部接的是罩子的末档 —— 同一个 alpha 同一个色，否则两块之间横着一道明暗接缝（自检里「尾部接住头图
        // 末色」读的就是这个）。有背景图的几档里它跟设置里那一档走（ScrimColor）：0 档图不遮，这一层也不留一块
        // 比纸面更深的底；100 档一路压到完全不透明。普通三页这一层透明，遮罩由背景层那道阅读遮罩画。
        // 集页那块板上这一层不画（HeroCardShown）：那一段的底由 HeroCardBottom 给，再压一层近乎同色的黑白费，
        // 而且它会把板涂回罩子的末色 —— 板上那几块小面板的底边就对不上了。
        HeroTail.Background = ViewModel.HeroCardShown || PlainMode
            ? null
            : new SolidColorBrush(UsesBackdropFade ? Color.FromArgb(0, ink.R, ink.G, ink.B) : ScrimColor);

        // 普通三页透明：下层已经完成遮罩与主题收边，避免末端被二次压黑。
        HeroBand.Background = ViewModel.BackdropShown ? HeroTail.Background : null;
        PaintBackdropFade();
    }

    internal DetailViewModel ViewModel { get; }

    public object? NavigationRequest => _request;

    /// <summary>
    /// Whether the page has finished its first load. Read by the startup self-check, which waits for it
    /// before it reads anything off the page.
    /// </summary>
    internal bool IsReady => ViewModel.IsReady;

    /// <summary>
    /// How many rows 单集 and how many faces 演职人员 really drew, counted off the visual tree rather than
    /// off the two shelves. The same distinction the servers and diagnostics pages count for, and here it is
    /// worth twice as much: these two use different <c>DataTemplate</c>s, both of them markup no build runs.
    /// A key that does not resolve inside either one throws when an item is realised and not before.
    /// <para>
    /// 单集 is whichever of its two shapes this page kind shows, so this adds them: the question here is only
    /// 「did the template draw」, and <see cref="EpisodeShapes"/> is the one that asks which shape drew.
    /// </para>
    /// </summary>
    internal (int Episodes, int Cast) Realised
    {
        get
        {
            var (rows, cards) = EpisodeShapes;
            return (rows + cards, Count(CastRow));
        }
    }

    /// <summary>
    /// 单集 split by shape: rows off the vertical list, cards off the horizontal strip. Exactly one of the two
    /// containers is visible — 季 pages list, 剧 and 集 pages page through a strip — and an
    /// <c>ItemsRepeater</c> inside a collapsed parent realises nothing, so the shape that is hidden reads 0.
    /// That is what makes 「the right shape drew」 checkable from outside: this page kind's own type decides
    /// which, and the pair says which one actually happened.
    /// </summary>
    internal (int Rows, int Cards) EpisodeShapes => (Count(EpisodeList), Count(EpisodeStrip));

    /// <summary>
    /// 自检：集页的第一屏 —— 那一叠字和键不能被带子挤出去、带子也不许比那一叠高（「集拉大窗口后会导致左上角
    /// 空空的」），音轨那一行和剧情说明要落在这一页看得见的那一段里、同季那一带集至少露出头，而那一带排在
    /// 剧情说明底下（「把集页面的剧情说明和集列表位置调换」）。
    /// <para>
    /// 次序和「谁该在屏里」是一起翻的：上一版是 音轨 → 集带 → 剧情说明，那时候钉的是「集带整块在屏里、剧情说明
    /// 露头」；这一版两块换了位置，于是这两句也跟着换 —— 现在进页面第一眼是「这一集讲什么」，那一带集是最后一块，
    /// 露出头就够。
    /// </para>
    /// <para>
    /// 比的是 <c>Body</c> 自己的下沿，不是窗口的下沿 —— 头上还压着标题栏和面包屑那两行。窗口连「带子加尾部」都
    /// 装不下的时候，落在屏里那几条只报不判：带子已经是它里面那一叠量出来的高（见
    /// <see cref="DetailHero.EpisodeHeight"/>），再没有可让的地方，那是「窗口太矮」而不是版面算错了。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) FirstScreenRead()
    {
        if (XamlRoot?.Content is not UIElement root) return (false, "页面还没上树");

        var hero = Box(HeroBand);
        var page = Box(Body);
        var stack = Box(HeroStack);
        // 那排键只有一份：片名那一栏的叠里（ColumnActions，跟文字一起流）。紧凑版式上它收着 —— 收着的
        // 量出来是 0，好在 fits 的第二条在紧凑版式上本来就免读，钉不住也不碍事。
        var actionsEl = (FrameworkElement)ColumnActions;
        var actions = Box(actionsEl);
        var tail = Box(HeroTail);

        // 「这一格该多高」的两个出处：宽版式按内容量出来的那一叠（集页那一格的高就是它）；紧凑版式分两档 ——
        // 有画面可铺的时候带子就是背景那条等比画面（DetailHero.CompactHeight —— 页宽乘图的高宽比），它比字键
        // 那一叠高出来的部分是画面，不是空白，拿宽版式那笔账来比就是每一张窄页都「带子比内容高」；<em>没有
        // 画面可铺</em>的时候带子就是那一叠的高（DetailHero.EpisodeHeight），于是它同样要判「不多留空」
        // —— 集页在紧凑版式下永远没有画面可铺，而「窄窗口时候上方有大片空位」（2026-09-12）说的就是那一档
        // 从前写死 412 的样子。
        var strip = ViewModel.IsCompact && ViewModel.HeroArt;
        var room = ViewModel.IsCompact ? ViewModel.HeroRoom : Math.Max(ViewModel.HeroRoom, DetailHero.EpisodeFloor);
        var roomy = hero.Height + tail.Height <= page.Height + 0.5;

        // 一头一条，合起来是「带子正好那一叠那么高」：那一叠从这一格的上沿往下排、那排键在它底下那一行里，
        // 所以收窄过头两头都读得出来；而带子不许比那一叠还高 —— 高出来那一截全落在那一叠底下，也就是
        // 「左上角空空的」。两条都无条件判：带高跟窗口有多大没关系（见 DetailHero.EpisodeHeight）。
        // 紧凑版式里那排键整个不画（它的活交给 CompactBlock），第二条随之免读 —— 量一个收着的元素没有读数。
        var fits = stack.Top >= hero.Top - 0.5 && (ViewModel.IsCompact || actions.Bottom <= hero.Bottom + 0.5);
        var snug = strip || hero.Height <= room + 0.5;
        var read = new List<string>();
        var ok = fits && snug;

        foreach (var (name, panel) in new (string, FrameworkElement)[]
        {
            ("音轨", PickerSet.Panel),
            ("剧情说明", OverviewPanel),
            ("集带", EpisodePanel)
        })
        {
            if (panel.Visibility != Visibility.Visible)
            {
                read.Add($"{name}这一条目没有");
                continue;
            }

            var box = Box(panel);

            // 集带只要求「露头」：它现在是这一段的最后一块，整带两百来高，加上前面三块在矮窗口上凑不出一屏，
            // 而这一条问的是「进页面看不看得见它」—— 见得到开头就能往下读，整块都在屏外才是坏的。
            var inside = name == "集带"
                ? box.Top <= page.Bottom - 24
                : box.Bottom <= page.Bottom + 0.5;

            ok &= inside || !roomy;
            read.Add($"{name} {box.Top:0}–{box.Bottom:0}{(inside ? "" : "（出屏）")}");
        }

        // 集带那两句话：它排在音轨和剧情说明底下（纸的第一块），无静止描边（2026-10-25 已移除页面级卡片描边）。
        // 次序与紧凑首屏仍检查，不能只因旧边框断言失效而退役整项检查。
        if (EpisodePanel.Visibility == Visibility.Visible)
        {
            var picker = PickerSet.Panel;
            var order = Box(EpisodePanel).Top >= Box(picker).Bottom - 0.5
                || picker.Visibility != Visibility.Visible;
            var below = OverviewPanel.Visibility != Visibility.Visible
                || Box(EpisodePanel).Top >= Box(OverviewPanel).Bottom - 0.5;
            var bareFrame = !Rings(EpisodePanel);

            ok &= order && below && bareFrame;
            read.Add(order && below ? "集带排在音轨和剧情说明底下" : "集带没排在音轨和剧情说明底下");
            read.Add(bareFrame ? "集带无静止描边" : "集带仍有旧描边");
        }

        return (ok, $"带高 {hero.Height:0}（内容量出来 {room:0}、其中字键那一叠 {stack.Height:0}）、"
            + $"尾部 {tail.Height:0}、可视段到 {page.Bottom:0}；{string.Join("、", read)}"
            + (fits ? "" : $"，那一叠 {stack.Top:0}–{actions.Bottom:0} 被挤出带子 {hero.Top:0}–{hero.Bottom:0}")
            + (snug ? "" : $"，带子比内容高出 {hero.Height - room:0}（左上角就空这么多）")
            + (roomy ? "" : "，窗口连带子加尾部都装不下（只报不判）"));

        Rect Box(FrameworkElement element) => element
            .TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    /// <summary>
    /// 这一页正文滚到了哪里。给自检读「播放回来那一趟有没有把页面自己滚下去」用。
    /// <para>
    /// 这一位是必需的，因为「页面滚在 0」不再是这一页该有的样子：走到播放回来那一步之前，自检已经自己滚过这一页
    /// （媒体信息与页尾横幅都在折页底下），而 2026-09-21 起播放回来走的是原地重读、不再重新导航 —— 旧那一版
    /// 顺带把滚动位置清成 0，于是同一条读得出的 <c>0</c> 既可能是「没人滚过」，也可能是「重新装了一页」。只有
    /// 「回来前 → 回来后」这一对才说明是那一趟干的。
    /// </para>
    /// </summary>
    internal double BodyScrollOffset => Body.VerticalOffset;

    /// <summary>
    /// 自检：从播放回来那一趟走完之后，这一页还是刚打开的样子 —— 「点击开始播放后点击左上方的返回，集列表会跑到
    /// 下方去」。
    /// <para>
    /// 停止播放先喊 <c>RefreshRequested</c>，<c>ShellPage.RefreshActive</c> 在原页面异步重读；
    /// 再落 <c>LeavePlayer</c> 把导航外壳放回来。刷新开始时浏览层仍收着，清空/填回货架可暂时改变
    /// 正文可滚范围，和普通点入详情的路径不同。此读数检查完成后的原实例、集带次序和离开前偏移。
    /// </para>
    /// <para>
    /// 两句话，各对一种屏上看得见、别的读数一条都不会响的坏法。那一带集得是正文那张纸的第一块
    /// （<see cref="PlaceEpisodes"/>）：它掉到纸的最后、也就是被撑满第一屏的尾部之后时，屏上就是「集列表跑到下方
    /// 去了」。这一趟回来自己不许把页面滚下去：滚下去那一版头图那一叠字被切在视口上沿外面，而屏上看着像「这一页的头图
    /// 怎么没了」。
    /// <para>
    /// 第二句从 2026-09-21 起问的是<em>差值</em>（<paramref name="scrollBefore"/> → 现在），不是「滚在 0」：
    /// 播放回来不再重新导航，这一页会留着自检自己滚过的位置，而那与「这一趟把页面滚了」是两回事。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) ReturnRead(double scrollBefore, double afterRefresh, double afterHide)
    {
        var host = BodySheet.Children.IndexOf(EpisodePanel);
        var where = host == 0 ? "纸上第一块" : host > 0 ? $"纸上第 {host + 1} 块" : "纸上没有它";
        var offset = Body.VerticalOffset;
        var placed = host == 0;
        var top = Math.Abs(offset - scrollBefore) < 1;

        var at = Body.Content is UIElement content
            ? EpisodePanel.TransformToVisual(content).TransformPoint(new Point(0, 0)).Y
            : double.NaN;

        return (placed && top,
            $"{EmbyItemType.ToChinese(ViewModel.ItemType)}页，那一带集在{where}、"
                + $"从内容 {at:0} 起；带高 {ViewModel.HeroHeight:0}、尾部 {HeroTail.ActualHeight:0}"
                + $"（下限 {ViewModel.TailMinHeight:0}）、纸面上沿 {PaperOffset():0}、视口 {ViewModel.Viewport:0}、"
                + $"页面 {scrollBefore:0} → 刷新后 {afterRefresh:0} → 收起后 {afterHide:0} → 读数 {offset:0}"
                + (placed ? "" : "，集带没排在纸的第一块")
                + (top ? "" : "，这一趟回来改变了页面滚动位置"));
    }

    /// <summary>
    /// 自检：集页上那行剧名按下去落在哪儿 —— 「点击剧名之后应该进[入]剧页面而不是季页面，季页面只能通过[剧页面上
    /// 「全部剧季」那一格]进入」。
    /// <para>
    /// 读的是屏上这颗按钮和它背后那个落点，不是 <see cref="ItemDetail.TitleTarget"/> 本身（那一头有单测）：这一条
    /// 要的是「服务器这一次真给了剧的 id、按钮真接上了、提示真说的是那部剧」。落点写成季的那一版屏上一样好看，
    /// 单测过不了它 —— 可反过来，命令没绑上、按钮被样式停用、剧名那一行根本不是这颗按钮，单测一个都拦不住。
    /// </para>
    /// <para>
    /// 集页之外这颗按钮该是停用的：那一行字说的就是本页自己（<c>DetailViewModel.CanOpenTitle</c>）。整条链上
    /// 唯一不判的是「这一集连剧的 id 都没有」—— 那是服务器给的答案缺一块，不是版面错了，所以只报。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) TitleLinkRead()
    {
        var episode = ViewModel.ItemType == EmbyItemType.Episode;
        var link = ViewModel.TitleLink;
        var kind = link is null ? "没有落点" : $"{EmbyItemType.ToChinese(link.Type)}「{link.Name}」";
        var tip = ViewModel.TitleTip ?? "没有提示";
        var live = TitleButton.IsEnabled;

        if (!episode)
            return (link is null && !live,
                $"{ViewModel.ItemType} 页，剧名那一行说的就是本页自己：落点 {kind}、按钮{(live ? "还点得动" : "点不动")}");

        if (link is null)
            return (true, $"单集页，这一集没带剧的 id，剧名那一行点不动（只报不判）；按钮{(live ? "却还点得动" : "确实点不动")}");

        var ok = link.Type == EmbyItemType.Series && live;

        return (ok, $"单集页，剧名那一行落在 {kind}、按钮{(live ? "点得动" : "点不动")}、提示「{tip}」"
            + (link.Type == EmbyItemType.Series ? "" : "；落点该是剧而不是季（季只从剧页面那格「全部剧季」进）"));
    }

    /// <summary>
    /// 自检：片名那一行在不在。单独拎出来，是因为它换过形状 —— 最早徽标和片名是一对反的 <c>Visibility</c>（图到了
    /// 就顶掉文字标题），于是「头图上没有名字」和「一张没取到的图」在截图里长得一模一样。现在片名无条件在，两张
    /// 图各是可有可无的记号。
    /// </summary>
    internal bool TitleDrawn => TitleText.Visibility == Visibility.Visible;

    /// <summary>
    /// 自检：片名头上那一枚徽标 —— 「统一改为在剧名上方显示徽标」。画了没有、画多大、真落在片名的上方而且左沿跟
    /// 它对齐，以及它没顶出带子、没压到海报。
    /// <para>
    /// 读元素而不是读视图模型，因为这一条的说法就是关于标记本身的，而它换过三个位置：顶替文字标题 → 集页右上角、
    /// 别的页面左上角（那时候艺术图占先） → 四种页面一律片名上方。「记号压在字上」在截图里也像一张缺了的图，所以
    /// 这几何得有人读。
    /// </para>
    /// <para>
    /// 「没顶出带子」是这一版最要紧的那一句：这一枚站在那一栏字里，而电影、剧、季三页的带高写死 412 —— 那一栏撑过
    /// 让给它的 360 就从带子的上沿溢出去，屏上是徽标压在面包屑那一行上。集页反过来是带子跟着那一栏长高（那一页的
    /// 高按实测给），所以那一头不会溢，会溢的正是写死高度的这三页。
    /// </para>
    /// </summary>
    internal (bool Drawn, double Width, double Height, bool Placed, string Where) PlateShape
    {
        get
        {
            // 没东西可摆、也没东西可压：服务器两种名牌都不给的条目是常态，那一次这句话是空的，不是没过。
            if (TitlePlate.Visibility != Visibility.Visible)
                return (false, TitlePlate.ActualWidth, TitlePlate.ActualHeight, true, "剧名上方没画");

            var plate = BandBox(TitlePlate);
            var title = BandBox(TitleText);
            var still = BandBox(PosterStill);

            // 在片名的上方、左沿跟它对齐：这一枚和那行字是一组，错开一两像素屏上就是「歪了」。
            var above = plate.Bottom <= title.Top + 0.5;
            var aligned = Math.Abs(plate.Left - title.Left) <= 1.5;

            var inside = plate.Top >= -0.5 && plate.Bottom <= HeroBand.ActualHeight + 0.5;
            var clearOfStill = PosterStill.Visibility != Visibility.Visible || Apart(plate, still);

            return (true, TitlePlate.ActualWidth, TitlePlate.ActualHeight,
                above && aligned && inside && clearOfStill,
                $"徽标 {plate.Left:0},{plate.Top:0} 到 {plate.Right:0},{plate.Bottom:0}、"
                    + $"片名 {title.Left:0},{title.Top:0} 到 {title.Right:0},{title.Bottom:0}"
                    + $"（带 {HeroBand.ActualWidth:0}×{HeroBand.ActualHeight:0}，该在剧名上方）"
                    + (above ? "" : "，没在片名上方")
                    + (aligned ? "" : "，左沿没跟片名对齐")
                    + (inside ? "" : "，顶出了带子")
                    + (clearOfStill ? "" : "，压到海报了"));
        }
    }

    /// <summary>
    /// 把一个元素的盒子换算到头图那一格自己的坐标里 —— 报告里那几个数就是「在这张图上指哪儿」。
    /// </summary>
    private Rect BandBox(FrameworkElement element) => element
        .TransformToVisual(HeroBand)
        .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    /// <summary>
    /// 自检：片名左边那张海报一个像素都没裁 —— 「海报下方会被裁切，要能看到完整的海报」。
    /// <para>
    /// 三句话：那一格的形状和这张位图自己的形状一样（所以图整张画得下，四周不留空隙）、拉伸方式是
    /// <c>Uniform</c>（这是唯一一处「改回去就悄悄开始裁」的开关），以及那一格真有大小。前一句是这次改动本身
    /// （从前那一格写死 210×300 也就是 0.7:1，而海报是 2:3，于是上下各裁掉七八像素 —— 而海报底下那一条往往正是
    /// 片名和演员表），后一句是它的保险。
    /// </para>
    /// <para>
    /// 比的是解出来那张位图的像素尺寸，不是服务器给的那个比例：屏上画的是这一张，而它可能压根不是海报（没有海报
    /// 的条目退到缩略图，那是一张 16:9 的图）。两个数不一样的时候，对得上屏幕的是位图那一份。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) StillShape()
    {
        // 图还没解出来的那一拍这一格可能是收着的（这个条目没有封面），也可能先站着等图（StillPending，底下一道光）：
        // 两种都还没有「裁没裁」可量，不是坏事。
        if (PosterStill.Visibility != Visibility.Visible) return (true, "海报还没解出来，这一格收着");

        if (PosterImage.Source is not BitmapImage { PixelWidth: > 0, PixelHeight: > 0 } bitmap)
        {
            return ViewModel.StillPending
                ? (true, "封面还在路上，这一格先站着等图")
                : (false, "这一格显着，可里面装的不是一张解好的位图");
        }

        var width = PosterStill.ActualWidth;
        var height = PosterStill.ActualHeight;

        if (width <= 0 || height <= 0) return (false, $"这一格量出来是 {width:0}×{height:0}");

        // Uniform 之下图按短边装进这一格，另一边留出空隙 —— 那点空隙就是从前被裁掉的那一部分。取整差的半像素
        // 允许留着，再多就是这一格和这张图不同形。
        var scale = Math.Min(width / bitmap.PixelWidth, height / bitmap.PixelHeight);
        var slackWidth = width - (bitmap.PixelWidth * scale);
        var slackHeight = height - (bitmap.PixelHeight * scale);
        var snug = slackWidth <= 1 && slackHeight <= 1;
        var uniform = PosterImage.Stretch == Stretch.Uniform;

        return (snug && uniform,
            $"这一格 {width:0}×{height:0}、原图 {bitmap.PixelWidth}×{bitmap.PixelHeight}"
                + $"（{(double)bitmap.PixelWidth / bitmap.PixelHeight:0.000}:1）、"
                + $"空隙 {slackWidth:0.#}×{slackHeight:0.#}、{PosterImage.Stretch}"
                + (snug ? "" : "，这一格和这张图不同形（图缩在里面或者被裁了）")
                + (uniform ? "" : "，拉伸方式不是 Uniform（会裁）"));
    }

    /// <summary>
    /// 两个矩形不相交。问的是盒子而不是「谁在谁下面」：这几块靠的是栏而不是行，一块可能比另一块的下沿还高却
    /// 挨不着它（集页上两行片名之于右上角那枚记号）。
    /// </summary>
    private static bool Apart(Rect one, Rect other) => one.Right <= other.Left || other.Right <= one.Left
        || one.Bottom <= other.Top || other.Bottom <= one.Top;

    /// <summary>
    /// 自检：头图上那两行字真解析到的字体和字号 —— 片名和那行读数。
    /// <para>
    /// 值得单独读一遍，是因为这两行的字全交给样式给，而样式漏一个 <c>Setter</c> 属于屏上看得见、截图里
    /// 看不出的坏法：这一版之前的片名写死了 34 和 SemiBold 却没写字体，于是整页最大的一块字用的是继承
    /// 来的正文字。比的是元素真解析到的族名和它该有的那个键，所以 Bahnschrift 装没装都不影响这条的判断
    /// —— 那件事由 字体已解析 那条管。
    /// </para>
    /// <para>
    /// 片名那一档从 <c>EgDisplayFontSize</c>（52，轮播那一支）落到 <c>EgHeaderFontSize</c>（36，页面标题那
    /// 一档）之后，这一条跟着改口；行高也顺带钉一句 —— 这一支字体是 Bahnschrift，汉字从雅黑掉下来，行距
    /// 按前者算而字比它高，折行就会叠在一起（2026-09-12 他截图里那一处）。「行高不小于字号」是那一病根
    /// 的反面，也正是屏上最难看出来的那件事。
    /// </para>
    /// <para>
    /// 原来这里还读第三行眉字（电影／剧集／单集）。那一行整个删了 —— 「喜剧之王上面的那个电影太突兀了，删掉
    /// 或者移动到别的地方」 —— 剩下这两行每一页都在，所以这一条在四种页面上答的是同一句话。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) HeroType()
    {
        var display = Face("EgDisplayFontFamily");
        var data = Face("EgDataFontFamily");
        var size = (double)Application.Current.Resources["EgHeaderFontSize"];

        var spacing = TitleText.LineHeight >= TitleText.FontSize;
        var ok = TitleText.FontFamily.Source == display
            && Math.Abs(TitleText.FontSize - size) < 0.01
            && HeroFacts.FontFamily.Source == data
            && spacing;

        return (ok,
            $"片名 {TitleText.FontFamily.Source} {TitleText.FontSize:0}（行高 {TitleText.LineHeight:0}）、"
                + $"读数 {HeroFacts.FontFamily.Source} {HeroFacts.FontSize:0}"
                + (ok ? "" : $" —— 要的是片名「{display}」{size:0}、读数「{data}」")
                + (spacing ? "" : "，片名的行高比字号还小（折行会叠在一起）"));

        static string Face(string key) => ((FontFamily)Application.Current.Resources[key]).Source;
    }

    /// <summary>
    /// What 媒体信息 has drawn: how many of its rows the repeater built and the text of the first one.
    /// The same distinction as <see cref="Realised"/>, and the same reason — the row template is markup no
    /// build runs — with one more claim on top: the label column is what the table is aligned on, and a row
    /// that realised with nothing in it counts the same as one that drew.
    /// <para>
    /// 这张表不再折叠（2026-10-31 用户令），所以这里也没有「展开没有」可读；它要么在页面上画着，
    /// 要么整块跟着 <see cref="DetailViewModel.InfoVisibility"/> 收起。
    /// </para>
    /// </summary>
    internal (int Drawn, string First) InfoRealised
    {
        get
        {
            var drawn = 0;
            var first = string.Empty;

            for (var index = 0; index < ViewModel.InfoRows.Count; index++)
            {
                if (InfoTable.TryGetElement(index) is not { } row) continue;

                drawn++;
                if (first.Length == 0) first = Texts(row);
            }

            return (drawn, first);
        }
    }

    /// <summary>
    /// 自检：其他信息那一行 —— 视图模型说几段、其中几段带地址，屏上就该有几段字、几段 <c>Hyperlink</c>。
    /// <para>
    /// 值得读，理由和 <see cref="GenreRead"/> 一样：这一行是代码搭的，搭空了或者只搭出中间那几个「 · 」，
    /// 屏上是一行看着挺正常的字 —— 截图挑不出错，别的读数一个都不会响。空的那一档只读「收着没有」。
    /// </para>
    /// </summary>
    internal (int Facts, int WantedLinks, int Links, string Text, bool Drawn) OtherInfoRealised
    {
        get
        {
            static string InlineText(Inline inline) => inline switch
            {
                Run run => run.Text,
                Hyperlink link => string.Concat(link.Inlines.OfType<Run>().Select(run => run.Text)),
                _ => ""
            };

            var wanted = ViewModel.OtherFacts
                .SelectMany(fact => fact.Values)
                .Count(value => value.Url.Length > 0);
            var links = OtherInfoLine.Inlines.OfType<Hyperlink>().Count();
            var text = string.Concat(OtherInfoLine.Inlines.Select(InlineText));

            return (ViewModel.OtherFacts.Count, wanted, links, text,
                OtherInfoLine.Visibility == Visibility.Visible);
        }
    }

    /// <summary>
    /// 自检：背景容器通栏且固定，那张图画在跟宽走的盒子里（<c>BackdropPicture</c>），按 UniformToFill、
    /// 顶部对齐、水平居中 —— 「背景图上下不要有黑边」加上「窗口收窄时背景图要等比例缩放」。
    /// <para>
    /// 盒高由 <see cref="DetailViewModel.PictureHeight"/> 给：宽的窗口上它被视口封顶，照旧铺满第一屏；窄下来
    /// 之后等于「页宽 × 图的高宽比」，整张图等比缩小。层本身照旧铺满整窗（底下那段露出的是层底，交给压暗的
    /// 尾部），所以「层顶到窗口上沿、层底到窗口下沿」两句照旧读在层上。
    /// </para>
    /// <para>
    /// 值得读，是因为这几件事在截图里看得见、在别的任何读数里都看不出来，而它们各自都能悄悄失效：盒高绑丢了
    /// （Height 退回 NaN 就是一格空图）、外边距归了零、头上那一格的高走了另一档、把背景那一层顶上去的那个负
    /// 边距（<see cref="LiftBackdrop"/>）。往下滚以后看不见这张图是正文遮的，不是它走了 —— 那件事是另一条
    /// 读数（<see cref="BodySeal"/>）。
    /// </para>
    /// <para>
    /// 关键是这一条读在自检把页面滚到底之后（<c>ShellSelfCheck</c> 先 <see cref="ScrollToEnd"/>，再读详情）：
    /// 那时背景层的上沿还量在窗口的 0 上，一句话答完两件事 —— 它没跟着滚走，而且它一直画进标题栏。跟着滚的
    /// 那一版在这里会报一个很负的数。
    /// </para>
    /// <para>
    /// 判据取 <see cref="DetailViewModel.BackdropShown"/>（服务器上有没有这张图）而不是解出来的位图：版面按前者分
    /// 档，拿后者当判据会在一次解码失败上要求 412，而页面正按那一档往上布着。没有那张图的条目上背景层整个是收
    /// 起的，量它的上沿没有意义，所以那一档只比带子那一格。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) HeroFill()
    {
        var art = ViewModel.BackdropShown;

        // 视图模型算出来的那个数，不是 DetailHero.Height 那两档：集页那一格按里面那一叠实测给、落在两档之下
        // （见 DetailViewModel.HeroHeight），拿两档当判据的话那一页每次都会报「高该是 460」。
        var want = ViewModel.HeroHeight;
        var wide = HeroBand.ActualWidth >= Body.ActualWidth - 0.5;
        var tall = Math.Abs(HeroBand.ActualHeight - want) < 0.5;
        var detail = $"头图 {HeroBand.ActualWidth:0}×{HeroBand.ActualHeight:0}、"
            + $"页面 {Body.ActualWidth:0}×{Body.ActualHeight:0}";

        if (!art || XamlRoot?.Content is not UIElement root)
        {
            return (wide && tall,
                detail + (art ? "（还没上树，只比了带子那一格）" : "（没有剧照，退回带子那一档）")
                    + (wide ? "" : "，没通到两边")
                    + (tall ? "" : $"，高该是 {want:0}"));
        }

        // 量的是 Backdrop 容器而不是 ImageBrush 画出的图：图还在路上时这一层照样站着（见 HeroArtVisibility），
        // 而这一条问的是「那一层和里面那个盒子在窗口的哪儿」。左沿不比 —— 页面左边是侧边栏那道竖线，图本来
        // 就不该盖过去。
        var box = Backdrop.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, Backdrop.ActualWidth, Backdrop.ActualHeight));
        var picture = BackdropPicture.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, BackdropPicture.ActualWidth, BackdropPicture.ActualHeight));
        var window = XamlRoot.Size;
        var top = Math.Abs(box.Top) < 1.5;
        var full = box.Bottom >= window.Height - 1.5;

        // 容差 1.5 而不是半像素：绑定的数本身可以带小数（页宽 × 高宽比），而排出来的 ActualHeight 被布局取整到
        // 物理整像素，非整数缩放下两边能差到大半个 DIP —— 这里的对手是「绑丢了」（差出半个视口那种），不是
        // 半像素的取整零头。
        var sized = Math.Abs(picture.Height - ViewModel.PictureHeight) < 1.5 && picture.Top < 1.5;
        var strip = ViewModel.PictureHeight < window.Height - 1.5;

        var topAligned = BackdropImageBrush.Stretch == Stretch.UniformToFill
            && BackdropImageBrush.AlignmentX == AlignmentX.Center
            && BackdropImageBrush.AlignmentY == AlignmentY.Top;

        return (wide && tall && top && full && sized && topAligned,
            detail + $"、背景层 {box.Left:0},{box.Top:0} 到 {box.Right:0},{box.Bottom:0}、"
                + $"图盒 {picture.Width:0}×{picture.Height:0.##}（该 {ViewModel.PictureHeight:0.##}，上沿 {picture.Top:0.##}，"
                + $"{(strip ? "等比画面条" : "铺满视口")}），"
                + $"窗口 {window.Width:0}×{window.Height:0}，已滚到底）"
                + (wide ? "" : "，没通到两边")
                + (tall ? "" : $"，高该是 {want:0}")
                + (top ? "" : "，背景层没顶到窗口上沿（跟着滚走了？）")
                + (full ? "" : "，背景层没铺到窗口下沿")
                + (sized ? "" : "，图盒的高度或上沿不是视图模型算的那个（绑丢了？）")
                + (topAligned ? "，背景图铺满裁切、顶部对齐、上下不留边" : "，背景图不是铺满裁切加顶部对齐（上下会留黑边）"));
    }

    /// <summary>
    /// 自检：页尾那张横幅 —— 「在电影页面 剧页面 集页面的底部添加横幅」。
    /// <para>
    /// 三件屏上不容易看出来的事：规矩说该有哪一张（<see cref="ItemArtwork.Footer"/> 自己答，不是这个文件猜的）、
    /// 该有的时候屏上真画了而且没超出那张纸的左右、以及<em>该空的时候真空着</em>。最后那一句是这一条的正题：没有
    /// 徽标的条目上剧名头上那一枚已经是这张横幅，页尾再来一张就是同一张图在一页上出现两次 —— 而屏上单看每一处
    /// 都挺好，只有一起看才看出重了。季页也在这一句里（用户点的名只有电影、剧、集）。
    /// </para>
    /// <para>
    /// 「画了没有」本身只报不判：那一步要等一趟网络加一次解码，而一台答不出这张图的服务器不是版面的错。判的是
    /// 落点和那两个「该空」。这一条读在自检把页面滚到底之后，所以这张图这时候一定已经在视口里 —— 它就在最底下。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) FooterRead()
    {
        if (XamlRoot?.Content is not UIElement root) return (false, "页面还没上树");

        var item = ViewModel.CurrentItem;
        var pick = ViewModel.FooterPick;
        var plate = ItemArtwork.Plate(item);
        var kind = EmbyItemType.ToChinese(ViewModel.ItemType);
        var page = ViewModel.ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Episode;
        var drawn = FooterBanner.Visibility == Visibility.Visible;

        // 规矩那一句用词说，同「详情徽标与艺术图」那一关：屏上那张图自己说不出它走了哪条路，而这一处正有两条路
        // （自己的、借剧集那一层的）。
        var says = item is null ? "没有条目"
            : !page ? $"无（{kind}页不摆）"
            : pick is null ? "无（这一条和剧集那一层都没有横幅图，或者名牌已经用了它）"
            : pick.Value.ItemId == item.Id ? "自己的横幅图"
            : $"借剧集那张（取自条目 {pick.Value.ItemId}）";

        // 防重那一句在这儿再对一遍：页尾那张不许和剧名头上那一枚是同一张图。规矩那一头有单测，这一条读的是
        // 「屏上这一次真的不是同一张」。
        var distinct = pick is null || plate is null || pick.Value != plate.Value;
        var allowed = page && pick is not null;

        if (!drawn)
        {
            return (distinct, $"{kind}页，规矩说该有的是{says}；屏上没画"
                + (allowed ? "（图还在路上或者服务器没给，只报不判）" : "")
                + (distinct ? "" : "，而且它和剧名头上那一枚是同一张"));
        }

        var box = FooterBanner.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, FooterBanner.ActualWidth, FooterBanner.ActualHeight));
        var sheet = BodySheet.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, BodySheet.ActualWidth, BodySheet.ActualHeight));
        var inside = box.Left >= sheet.Left + BodySheet.Padding.Left - 0.5
            && box.Right <= sheet.Right - BodySheet.Padding.Right + 0.5;
        var last = box.Bottom <= sheet.Bottom + 0.5 && box.Top >= Box(CastRow).Bottom - 0.5;

        return (allowed && distinct && inside && last,
            $"{kind}页，规矩说该有的是{says}；屏上画了 {box.Width:0}×{box.Height:0}，"
                + $"落在 {box.Left:0},{box.Top:0}（纸 {sheet.Left:0},{sheet.Top:0} 到 {sheet.Right:0},{sheet.Bottom:0}）"
                + (allowed ? "" : "，可规矩说这儿该空着")
                + (distinct ? "" : "，而且它和剧名头上那一枚是同一张")
                + (inside ? "" : "，超出了纸的左右")
                + (last ? "" : "，不在演职人员那一排之后或者越过了纸的下沿"));

        Rect Box(FrameworkElement element) => element
            .TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    /// <summary>
    /// 自检：往下滚的时候背景图是不是真被盖住了 —— 「滑到下面不用显示背景了，五颜六色的太丑了」。
    /// <para>
    /// 背景那一层铺满整个窗口而且固定不动（见 <see cref="HeroFill"/>），所以「看不见它」全靠正文那张纸遮：
    /// 这一条问的就是纸在最难的那个位置上有没有遮住 —— 页面拉到最底时，纸的四条边和这一页、和窗口下沿的关系。
    /// 上一版正文是几块浮在图上的玻璃，故意在四周留 28 的缝漏图，这一条在那一版上三个数都是负的。
    /// </para>
    /// <para>
    /// 底下那条是关键：纸只有内容那么高，而一部没有单集、相似又寥寥的电影可能填不满一屏，所以纸有个跟着视口
    /// 走的下限（<see cref="DetailViewModel.PaperMinHeight"/>）。这一条读的是那个下限真的生效了，不是内容碰巧
    /// 够长 —— 短页面上根本滚不动，纸的下沿就得自己站到窗口的下沿上。
    /// </para>
    /// <para>
    /// 另外两条读的是纸的上沿 ——「下方的媒体信息等，要往下滑才能看到」加上「拉大或拉小窗口会导致背景图被遮挡」。
    /// 那道边落在哪儿从前只由内容定，于是同一个条目在矮窗口上看不见它、拉高就有三百像素的纸浮在剧照上。现在
    /// 富余高度归尾部（<see cref="DetailHero.TailHeight"/>），所以要读两句：纸的上沿在第一屏外面，而且尾部撑到的
    /// 正是「内容和这一次该补的量两者取大」（封了顶就是那个顶）——多撑一分就是在剧情说明底下留一段没人要的空气，
    /// 少撑一分那道边就回到剧照上。屏上这两件事只在某些窗口尺寸下看得出来，而自检只跑一个尺寸，所以读的是数。
    /// </para>
    /// <para>
    /// 「在第一屏外面」那一句在纸面上沿过了线之后不问（<see cref="DetailHero.PaperLineFor"/>）：那一档纸本来就该
    /// 露在第一屏里 —— 窗口高过阈值，纸带着下一节的内容从那条线起往上长（「窗口大于1600*900后开始显示下方的
    /// 黑边，小于1600*900时海报占满整个窗口」）。过了线之后撑到多少仍旧由上一句（尾部撑得对不对）咬着，所以
    /// 这一档不是没人看，只是换了一句问法。
    /// </para>
    /// <para>
    /// 左右两条比的是这一页（<c>Body</c>）而不是窗口：页面左边是侧边栏，纸本来就不该盖过去。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) BodySeal()
    {
        if (XamlRoot?.Content is not UIElement root) return (false, "页面还没上树");

        var box = BodyPaper.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, BodyPaper.ActualWidth, BodyPaper.ActualHeight));
        var tail = HeroTail.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, HeroTail.ActualWidth, HeroTail.ActualHeight));
        var page = Body.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, Body.ActualWidth, Body.ActualHeight));
        var window = XamlRoot.Size;

        // 分界要贴在那一段最后一块的下沿上，而最后一块是哪一块跟着页面走：集页上剧情说明底下还接着同季那一带集
        // （「把集页面的剧情说明和集列表位置调换」），别的页面上剧情说明就是最后一块。问的是那一段现在真正的
        // 末尾，所以两种页面共用这一句 —— 写死读剧情说明的那一版会在集页上把这一条判成「分界没贴住」。
        // CardTailGap 不算一块：它不是内容，是集页那块板底部给两个圆角留的一截板面（2026-11-02），下面按
        // 「板面」把它加在该有的高里。
        var last = HeroTail.Children.OfType<FrameworkElement>()
            .LastOrDefault(child => child.Visibility == Visibility.Visible && !ReferenceEquals(child, CardTailGap));
        var end = last is null
            ? tail.Bottom
            : last.TransformToVisual(root)
                .TransformBounds(new Rect(0, 0, last.ActualWidth, last.ActualHeight)).Bottom;
        var left = box.Left <= page.Left + 0.5;
        var right = box.Right >= page.Right - 0.5;
        var below = box.Bottom >= window.Height - 0.5;
        // 沉浸档（Showcase）的纸面整块让开，底色是尾部那道半透明洗色而不是不透明的纸色；两档要的
        // 不是同一个「不透明」。简洁档的纸面也是透明的 —— 透出来的是外壳那块窗口画布（2026-11-12 起这一页
        // 不再挂自己的局部材质，所以这里只问「纸有没有挡住底」，不问底是什么）。
        var showcase = ViewModel.Showcase;
        var opaque = PlainMode && BodyPaper.Background is SolidColorBrush { Color.A: 0 }
            || BodyPaper.Background is SolidColorBrush { Color.A: 255 }
            || showcase && BodyPaper.Background is SolidColorBrush { Color: var paperColor }
                && paperColor == WashColor;
        var moved = Math.Abs(box.Top - tail.Bottom) < 0.5;

        // 尾部该多高：内容和「这一次该补多少」两者取大（见 DetailHero.TailHeight）。内容那一头按最后一块的
        // 下沿加上尾部自己的下留白算 —— 那就是不撑的时候这一段的高。集页宽版式提拉的量可以大过尾部自己那点
        // 内容（说明很短、封面很高时），那一块被负边距推到尾部上沿以上：竖排面板对这样的一格按 0 记账，下一块
        // 接着排在同一个位置上，所以这里也取 0，再加上板底那一格。
        var content = last is null
            ? HeroTail.ActualHeight
            : Math.Max(0, end - tail.Top) + HeroTail.Padding.Bottom + CardTailGap.ActualHeight;
        var want = Math.Max(content, ViewModel.TailMinHeight);
        var snug = Math.Abs(HeroTail.ActualHeight - want) < 0.5;

        // 纸的上沿不许落进第一屏。读的是内容坐标（带高加尾部实高）而不是屏上位置：这一条问的是「滚到顶时它在
        // 哪儿」，而自检读到这里时页面已经滚到底了。两档不问：没有剧照的那一档不撑尾部，以及纸面上沿到了
        // PaperLine 那条线之后的档 —— 那时候富余的高度归纸，纸本来就该露一条。封顶有这两个出处：纸面那条线
        // （窗口高过阈值），和背景画面的下沿（等比画面条底下没有画面，尾部撑过去就是空位，见
        // DetailHero.TailHeight）—— 哪一个顶住的都算「该露」。
        var paperTop = PaperOffset();
        // 两边都先取整再比：TailMinHeight 是 Core 那一支取整过的（DetailHero.TailHeight），直接拿小数去比，
        // 「正好在画面下沿封顶」的那一档会差出半个像素 —— 页宽 × 高宽比一路带着小数，每一张有剧照的页面都
        // 可能踩中。画面的下沿在内容坐标里是盒高减标题栏那一截（DetailViewModel.TailMinHeight），别拿盒高原样去比。
        var pictureBottom = ViewModel.PictureHeight - ViewModel.HeaderLift;
        var byLine = Math.Abs(ViewModel.TailMinHeight - Math.Round(Math.Max(0, ViewModel.PaperLine - ViewModel.HeroHeight))) < 0.5;
        var byPicture = Math.Abs(ViewModel.TailMinHeight - Math.Round(Math.Max(0, pictureBottom - ViewModel.HeroHeight))) < 0.5;
        var capped = byLine || byPicture;
        var beyond = paperTop >= Body.ActualHeight - 0.5;
        // 沉浸档不撑尾部（DetailHero.TailHeight 那一档返回 0），纸面本来就从内容处开始，不该按
        // 「第一屏外」要求它。
        var folded = showcase || !ViewModel.HeroArt || capped || beyond;
        var joined = ViewModel.HeroCardShown
            ? HeroTail.Background is null or SolidColorBrush { Color.A: 0 }
            : HeroTail.Background is SolidColorBrush { Color: var tailColor }
                && tailColor == (UsesBackdropFade
                    ? Color.FromArgb(0, DetailHero.ScrimInk.R, DetailHero.ScrimInk.G, DetailHero.ScrimInk.B)
                    : ScrimColor);
        // 音轨那一行和剧情说明都不带框 ——「移除音频和剧情说明那两个栏的框」（2026-09-12）。它们站在那块大板上，
        // 板本身就是一层，再给每一块描一圈发丝线就成了一层套一层；只剩集带那一圈（「剧页面那种样式」）。
        var bare = !Rings(PickerSet.Panel) && !Rings(OverviewPanel);

        return (left && right && below && opaque && moved && snug && folded && joined && bare,
            $"正文 {box.Left:0},{box.Top:0} 到 {box.Right:0},{box.Bottom:0}，"
                + $"页面 {page.Left:0},{page.Right:0}、窗口高 {window.Height:0}（已滚到底）"
                + (opaque ? "，底色不透明" : "，底色透光")
                + (moved ? "，分界紧接尾部那一段" : $"，分界没贴住尾部（尾部到底 {tail.Bottom:0}）")
                + (snug ? $"，尾部撑到 {HeroTail.ActualHeight:0}（内容 {content:0}、第一屏要 {ViewModel.TailMinHeight:0}）"
                    : $"，尾部撑得不对（实测 {HeroTail.ActualHeight:0}、该是 {want:0}）")
                + (beyond ? $"，纸的上沿 {paperTop:0} 在第一屏 {Body.ActualHeight:0} 外面"
                    : capped
                        ? $"，纸的上沿 {paperTop:0} 露在第一屏 {Body.ActualHeight:0} 里"
                            + (byLine ? $"（纸面上沿钉在视口 {ViewModel.PaperLine:0}，富余的高度归纸）" : "")
                            + (byPicture ? $"（尾部撑到背景画面下沿 {pictureBottom:0.##} 为止，底下归内容）" : "")
                        : $"，纸的上沿 {paperTop:0} 浮在第一屏 {Body.ActualHeight:0} 里")
                + (joined
                    ? ViewModel.HeroCardShown ? "，尾部让给那块板（自己不画底）" : "，尾部接住头图末色"
                    : "，尾部的底色不对")
                + (bare ? "，音轨和剧情说明都没框" : "，音轨或剧情说明还带着框")
                + (left ? "" : "，左边露出背景")
                + (right ? "" : "，右边露出背景")
                + (below ? "" : $"，底下露出背景 {window.Height - box.Bottom:0}"));
    }

    /// <summary>
    /// 一块板这一刻带不带框：底色不是透明的、四边都有发丝线。自检读的是元素上真正的值 —— 集带那一圈要在这儿
    /// 钉着，音轨和剧情说明那两圈要钉着没有（「移除音频和剧情说明那两个栏的框」）。
    /// <para>
    /// 收 <see cref="FrameworkElement"/> 而不是 <see cref="StackPanel"/>：同一行文件选项有两份，片名那一栏那一份
    /// 是一层 <c>WrapRow</c>（本来就没有底和框），尾部那一份才带着样式那圈。不是 <see cref="StackPanel"/> 的
    /// 那一份按「没有框」答，这正是它该有的样子。
    /// </para>
    /// </summary>
    private static bool Rings(FrameworkElement element) => element is StackPanel panel
        && panel.Background is SolidColorBrush { Color.A: > 0 }
        && panel.BorderBrush is SolidColorBrush { Color.A: > 0 }
        && panel.BorderThickness is { Left: > 0, Top: > 0, Right: > 0, Bottom: > 0 };

    /// <summary>
    /// 宽版式使用片名栏内的文件选项，紧凑版式使用尾部播放操作之前的一份。
    /// </summary>
    private (FrameworkElement Panel, Thickness Padding, ComboBox Source, ComboBox Audio, ComboBox Subtitle) PickerSet =>
        !ViewModel.IsCompact
            ? (ColumnPickers, default, ColumnSourcePicker, ColumnAudioPicker, ColumnSubtitlePicker)
            : (PickerPanel, PickerPanel.Padding, SourcePicker, AudioPicker, SubtitlePicker);

    /// <summary>
    /// Tooling: 把这一页的一颗下拉弹开留着（<c>--show-picker</c> 用的）。
    /// <para>
    /// 挑屏上那一份问（<see cref="PickerSet"/>）：集页宽版式那三颗在片名栏里，其余页面和紧凑版式在尾部，
    /// 两份只有一份在屏上 —— 写死问尾部那一份的版本在集页上会回一句「没有可弹的」，而浮层明明就在上面。
    /// </para>
    /// <para>
    /// 弹哪一颗由 <see cref="PickerToOpen"/> 定：字幕优先（用户 2026-09-27 那张截图里开着的就是它，而它
    /// 也是三颗里最长的一颗「自动 · Chinese（默认 SUBRIP）」，底下压着的照旧是头图那张剧照 —— 浮层透不透，
    /// 这张照片量得出来），没有字幕轨的片子退到音频。
    /// </para>
    /// </summary>
    internal bool OpenPickerMenu()
    {
        if (PickerToOpen is not { } picker) return false;

        picker.IsDropDownOpen = true;
        return picker.IsDropDownOpen;
    }

    /// <summary>
    /// 屏上那一份三颗里，这一刻真能弹开的那一颗 —— 字幕优先（它最长，底下压着的剧照最能说明浮层透不透），
    /// 没有字幕轨的片子退到音频，再退到媒体源。
    /// <para>
    /// 2026-10-09 加：从前只认字幕那一颗，而用户那一轮要看的是**闭合态和展开态一不一样**，手上那部剧
    /// （黑暗召唤师在地下恋爱中）只有一条音轨、没有字幕 —— 开关于是回一句「这一页上没有可弹的字幕下拉」，
    /// 屏上那两颗明明都在。判据与 <see cref="PickerReady"/> 共用这一处，别在两处各写一遍。
    /// </para>
    /// </summary>
    private ComboBox? PickerToOpen
    {
        get
        {
            var (_, _, source, audio, subtitle) = PickerSet;
            foreach (var picker in new[] { subtitle, audio, source })
                if (picker.Visibility == Visibility.Visible && picker.Items.Count > 0
                    && (ViewModel.IsCompact || ((FrameworkElement)picker.Parent).Visibility == Visibility.Visible))
                    return picker;

            return null;
        }
    }

    /// <summary>
    /// Tooling: 这一页这一刻有没有一颗能弹开的下拉 —— <c>--show-picker</c> 等的就是这一位。
    /// <para>
    /// 为什么要单独留一位：那几颗下拉的单子不跟页面同一次到。集页面上它随详情一起来的，点进去就在；
    /// 剧页／电影页上它挂在播放落点那一次请求上，要晚好几拍。2026-09-27 拍「剧页面」那张时
    /// <c>--show-picker</c> 还是跟着导航那一步直接问的，问早了 —— 屏上那一刻列表还空着，回一句
    /// 「这一页上没有可弹的字幕下拉」，而十几秒后照片里那颗下拉明明站在那儿、值也在（用户那一轮的原话：
    /// 「剧页面、电影页面，集页面，季页面，把音频和字幕的选择栏改成亚克力背景」，四页都得拍得出来）。
    /// </para>
    /// </summary>
    internal bool PickerReady => PickerToOpen is not null;

    /// <summary>
    /// 自检：这一行那几颗下拉的浮层开在<em>同一棵树</em>里没有 —— 详情页那六颗是 <see cref="EgPicker"/>，
    /// 它整个存在的理由就是这一件事。
    /// <para>
    /// 为什么要钉：框架的 ComboBox 把弹层设成窗口化的（<c>ShouldConstrainToRootBounds=false</c>），浮层于是开在
    /// 自己那个窗口里；而调色板给浮层那支是<em>应用内</em>亚克力，只采得到同一个窗口里画在它后面的东西 ——
    /// 采不到就退回 <c>FallbackColor</c>，屏上是一块不透明的实心色（用户两轮都指过「不像亚克力」，2026-09-27
    /// 那张截图量出来浮层是 <c>#20262D</c>，底下压着的剧照一像素都没透上来）。这一条读的是那件事的开关：
    /// 属性还在，浮层就还是实心的，而照片之外的每一条读数都不会响。
    /// </para>
    /// <para>
    /// 只读屏上那一份三颗（同 <see cref="PickerFit"/> 的理由）。季那一颗原来也是第七颗 EgPicker，2026-11-02 随
    /// 集列表牌子右端的季选择栏一起删了（用户令），所以这一页现在只剩集页宽版式那三颗和尾部这一组三颗。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) PickerGlass()
    {
        var (_, _, source, audio, subtitle) = PickerSet;
        var read = new List<string>();
        var strayed = 0;
        var onScreen = 0;

        foreach (var (name, picker) in new (string Name, ComboBox Picker)[]
                 {
                     ("媒体源", source), ("音频", audio), ("字幕", subtitle)
                 })
        {
            // 收着的那一颗不读：这一行讲的是「同一个文件里挑哪条轨道」，媒体源只有一条时那一颗就收着，
            // 而**收起来的控件框架根本不套模板**（收着的元素不进测量），弹层部件当然不存在 —— 读它是假红。
            // 2026-09-27 闸门 4 第一趟红的就是这一句：那一页只有一个媒体源，报「媒体源 的弹层还没上树」，
            // 而音频和字幕两颗都好好地报「在树内」。宽度那一位一并看：模板是量的时候套上的，量过才算真在屏上。
            if (picker.Visibility != Visibility.Visible || picker.ActualWidth <= 0)
            {
                read.Add($"{name} 这一页收着");
                continue;
            }

            onScreen++;

            if (picker is not EgPicker shell)
            {
                strayed++;
                read.Add($"{name} 是框架的 {picker.GetType().Name}");
                continue;
            }

            if (shell.PopupPart is not { } popup)
            {
                strayed++;
                read.Add($"{name} 的弹层还没上树");
                continue;
            }

            if (!popup.ShouldConstrainToRootBounds)
            {
                strayed++;
                read.Add($"{name} 的浮层还是窗口化的");
                continue;
            }

            read.Add($"{name} 在树内");
        }

        // 三颗全收着＝这一页没有可挑的文件选项，和 PickerFit 那一边同一条理：没得读不算坏。
        if (onScreen == 0)
        {
            return (true, $"{string.Join("、", read)} —— 这一页没有文件选项，浮层没得读");
        }

        return strayed == 0
            ? (true, $"{string.Join("、", read)} —— 浮层与页面同树，应用内亚克力采得到底下那一页")
            : (false, $"{string.Join("；", read)}（浮层回到了另一个窗口里，亚克力会退回实心色）");
    }

    /// <summary>
    /// 自检：「媒体源／音频／字幕」那一行该不该有，以及有的那一次三个下拉有没有被窗口右沿切掉。
    /// <para>
    /// 该不该有：这一行讲的是「这一个文件放哪一条轨道」，所以它只摆在讲一个文件的页面上 —— 电影和单集有，剧和
    /// 季没有（判据在 <c>DetailViewModel.PickersVisibility</c>，和 媒体信息 那张表同一条理）。剧页上那三个下拉
    /// 底下什么都没有可挑：一部剧不是一个文件。收着的那一次这一句成立，而它在剧页上冒出来是这一条会红的那种坏法。
    /// </para>
    /// <para>
    /// 三个下拉的宽度是按各自最长那条轨道名撑出来的，所以「一行装得下」不是一句能算出来的话 —— 它跟这台
    /// 服务器上的轨道叫什么名字、跟窗口有多宽都有关。原来那个横排 <c>StackPanel</c> 在装不下的时候不换行也
    /// 不收窄，只是把最右边那个切在窗口右沿上：屏上是「字幕」那一格缺了一块，而报告里三条读数一条都不会响。
    /// 现在里面那一层是 <see cref="WrapRow"/>，装不下就换行，这一条读的就是「换完之后真的没人出界」。
    /// </para>
    /// <para>
    /// 比的是这一块板自己的内边距围出来的那条右沿，不是窗口的右沿 —— 板子有 18 的内边距，压着边框画到窗口
    /// 上就已经是错的。窗口宽一起报出来，因为这一条在宽窗口上永远成立：它只在窄窗口下才有话说，而读数里那句
    /// 「摆成几行」正是「这一次到底窄没窄」的证据。
    /// </para>
    /// <para>
    /// 顺带钉住第二件事：整排必须贴着那条左沿。换行的面板要是把「我占了多宽」当成摆完的尺寸交回去，框架会把
    /// 差出来的空当对半分（<see cref="WrapRow.ArrangeOverride"/> 那一段），整排就往右飘 —— 三个下拉照旧全在
    /// 界内，只有这一句会响。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) PickerFit()
    {
        if (XamlRoot?.Content is not UIElement root) return (false, "页面还没上树");

        // 这一行说的是播放键指着的那个文件 —— 电影和单集是自己，剧页和季页是解析出来的那一集（判据在
        // DetailViewModel.PickersVisibility）。所以判的不再是「这一页是不是文件」，而是「有没有那个落点」：
        // 落点是空的（人物页，或者一部剧的集还没回来）还把这一行画出来，挑的就是另一个条目留下的轨道。
        // 屏上那一份由 PickerSet 给：集页的宽版式在片名那一栏里，别的页面和紧凑版式在尾部。
        var target = ViewModel.PlayTarget;
        var kind = EmbyItemType.ToChinese(ViewModel.ItemType);
        var (panel0, padding, source, audio, subtitle) = PickerSet;

        // 两份只该露一份 —— 都露是同一个问题在屏上问两遍（三个下拉 ×2），而 DetailViewModel 那两句判据是
        // 同一句 Pickable 的两半，这里钉的就是那两半真的对上了（都收着是另一回事：那一条没有可挑的）。
        var doubled = PickerPanel.Visibility == Visibility.Visible
            && ColumnPickers.Visibility == Visibility.Visible;

        if (panel0.Visibility != Visibility.Visible)
        {
            if (doubled) return (false, $"{kind}页，两份文件选项都露着");
            return (true, target is null ? $"{kind}页没有播放落点，那一行收着" : $"{kind}页，没什么可挑的，那一行收着");
        }

        if (doubled) return (false, $"{kind}页，两份文件选项都露着");
        if (target is null) return (false, $"{kind}页没有播放落点，可文件选项那一行画出来了");

        var panel = panel0.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, panel0.ActualWidth, panel0.ActualHeight));
        var edge = panel.Right - padding.Right;
        var window = XamlRoot.Size;

        var read = new List<string>();
        var rows = new List<double>();
        var lefts = new List<double>();
        var ok = true;

        foreach (var (name, picker) in new[]
        {
            ("媒体源", source),
            ("音频", audio),
            ("字幕", subtitle)
        })
        {
            if (picker.Visibility != Visibility.Visible) continue;

            // 集页把显隐绑在带标签的父行；隐藏行里的控件仍是 Visible，不能拿它的零尺寸作读数。
            var row = !ViewModel.IsCompact ? (FrameworkElement)picker.Parent : picker;
            if (row.Visibility != Visibility.Visible) continue;

            var box = picker.TransformToVisual(root)
                .TransformBounds(new Rect(0, 0, picker.ActualWidth, picker.ActualHeight));
            var fits = box.Width > 0 && box.Height > 0
                && box.Left >= panel.Left + padding.Left - 0.5 && box.Right <= edge + 0.5;
            ok &= fits;

            if (!rows.Any(top => Math.Abs(top - box.Top) < 1.5)) rows.Add(box.Top);
            lefts.Add(row.TransformToVisual(root).TransformPoint(new Point()).X);
            read.Add($"{name} {box.Left:0}–{box.Right:0}{(fits ? "" : "（出界）")}");
        }

        // 商店宽版的单音轨用文字占住左列，字幕跟在它右边；隐藏的音频选择框没有读数，
        // 但实际可见的文字行仍是这一排的左沿。只纳入已排出尺寸的行，不能借隐藏/空行洗掉偏移。
        if (ViewModel.StoreMode && !ViewModel.IsCompact
            && audio.Visibility != Visibility.Visible
            && AudioPickerRow.Visibility == Visibility.Visible
            && ColumnAudioText.Visibility == Visibility.Visible
            && AudioPickerRow.ActualWidth > 0 && AudioPickerRow.ActualHeight > 0
            && ColumnAudioText.ActualWidth > 0 && ColumnAudioText.ActualHeight > 0)
            lefts.Add(AudioPickerRow.TransformToVisual(root).TransformPoint(new Point()).X);

        if (read.Count == 0) return (true, "三个下拉这一次都没露面");

        // 每一行都从这一块板的内容左沿起排，所以最靠左那个必须正好贴着它。这一句钉的是另一种坏法：面板摆完之后
        // 要是交回「我占了多宽」而不是「给我的这一格多宽」，框架就把差出来的那点空当对半分到两边（Stretch 算对齐
        // 偏移时和 Center 同一支），整排往右挪 —— 挪多少还跟着轨道名的长短变。屏上是它比上下两段都缩进一块，
        // 而三个下拉全在界内、换行也对，只看上面那三条读数一个都不会响。
        var contentLeft = panel.Left + padding.Left;
        var drift = Math.Abs(lefts.Min() - contentLeft);
        ok &= drift < 1.5;

        return (ok, $"{string.Join("、", read)}，可用 {contentLeft:0}–{edge:0}"
            + $"（窗口宽 {window.Width:0}），摆成 {rows.Count} 行"
            + $"，在{(!ViewModel.IsCompact ? "片名那一栏" : "尾部")}"
            + (drift < 1.5 ? "，整排贴着左边" : $"，整排偏离左沿 {drift:0}"));
    }

    /// <summary>
    /// 自检：标题栏那一条洗到正文那张纸的颜色了没有 —— 「往下拉之后标题颜色要渐变，变的和下方背景一样」。
    /// <para>
    /// 标题栏必须正好盖住让出来的那一格；图上从页顶、片名到尾部共用同一支半透明黑色画刷，旧渐变不能叠在上面。
    /// 正文滚入标题栏时再检查纸面边界的位置和颜色。
    /// </para>
    /// <para>
    /// 自检读它的时候页面已经滚到底（<see cref="ScrollToEnd"/>），落在洗满那一档：那一档的判据是「和正文同一支
    /// 画刷」，不是「颜色算得对」。页顶、头部中间及纸面交界另外通过 ApplyWash 画一遍读一遍，再恢复实际位置。
    /// </para>
    /// <para>
    /// 第四件事是外壳有没有在这一条上再涂一层自己的底色（<paramref name="trailBase"/>，就是 <c>ShellPage</c> 里
    /// 面包屑那一行的底）。有图的详情页上那一行永远不该自己上底 —— 涂了就是页面底色压在洗出来的纸色上，这一条
    /// 比正文亮四五级，而且横缝挪到了面包屑那一行的上沿：位置、浓度、曲线三条读数一条都不会响，屏上却看得见。
    /// 见 <see cref="SyncTitleInk"/> 与 <see cref="TitleStrip.PagePainted"/>。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) WashRead(Brush? trailBase)
    {
        if (XamlRoot?.Content is not UIElement root) return (false, "页面还没上树");
        if (!ViewModel.HeroArt) return (true, "这一条目没有剧照，标题栏那一条不用洗");
        if (HeroTail.Background is not SolidColorBrush { Color: var tail })
            return (false, "头图尾部不是一支纯色画刷");
        if (BodyPaper.Background is not SolidColorBrush { Color: var sheet })
            return (false, "正文那张纸不是一支纯色画刷");

        // 标题栏让出来的那一格有多高：背景层往上顶的就是这个数，那一条盖的也是这个数。见 LiftBackdrop。
        var lift = TransformToVisual(root).TransformPoint(new Point(0, 0)).Y;
        var box = TitleWash.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, TitleWash.ActualWidth, TitleWash.ActualHeight));
        var placed = box.Width > 0 && Math.Abs(box.Top) < 1.5 && Math.Abs(box.Bottom - lift) < 1.5;

        var offset = Body.VerticalOffset;
        var paperTop = PaperOffset();
        // 沉浸档（Showcase）里纸面整块让开，标题条一直跟尾部共用那道半透明洗色，三个纸面阶段都不存在
        // （ApplyWash 在那一档直接返回 phase 2）。这一档不能拿纸面覆盖去问标题条。
        var showcase = ViewModel.Showcase;
        var paperCover = showcase ? 0 : DetailHero.PaperCover(offset, paperTop, TitleWash.ActualHeight);
        var (painted, how) = showcase
            ? (ReferenceEquals(TitleWash.Background, HeroTail.Background)
                    && BodyPaper.Background is SolidColorBrush { Color: var wash } && tail == wash,
                "沉浸档：标题条与尾部共用洗色")
            : ReadTitlePaint(offset, paperTop, tail, sheet);

        // 页顶和头部中间都应直接接同一支黑底，纸面上沿走到标题栏正中时才切换成两色边界。
        ApplyWash(0, force: true);
        var (topOk, topHow) = ScrimPaint();
        var halfOffset = BandHeight / 2;
        ApplyWash(halfOffset, force: true);
        var (halfOk, halfHow) = ScrimPaint();

        var paperOk = true;
        var paperHow = "沉浸档不画纸面渐变";
        if (!showcase)
        {
            var paperHalfOffset = paperTop + (TitleWash.ActualHeight / 2);
            var paperHalf = DetailHero.PaperCover(paperHalfOffset, paperTop, TitleWash.ActualHeight);
            ApplyWash(paperHalfOffset, force: true);
            (paperOk, paperHow) = PaperPaint(paperHalf, tail, sheet);
        }
        PaintWash(force: true);

        // 外壳那一层：有图就一层都不该有，见上面那段和 SyncTitleInk。
        var bare = trailBase is null;

        return (placed && painted && topOk && halfOk && paperOk && bare,
            $"滚到 {offset:0}、纸面从 {paperTop:0} 起并覆盖标题栏 {paperCover:0.00}；"
                + $"那一条 {box.Top:0}→{box.Bottom:0} 宽 {box.Width:0}（标题栏让出 {lift:0}）；{how}；"
                + $"页顶 {topHow}；头部半程 {halfHow}；纸面半程 {paperHow}"
                + (bare ? "；面包屑那一行没自己上底色" : $"；面包屑那一行又涂了一层{Paint(trailBase)}")
                + (placed ? "" : "，那一条没盖住标题栏那一格"));

        static string Paint(Brush? brush) => brush switch
        {
            SolidColorBrush solid => Hex(solid.Color),
            null => "空",
            _ => brush.GetType().Name
        };
    }

    /// <summary>
    /// 当前滚动位置应该落在哪个阶段，并读取那一阶段真正画出的画刷。
    /// </summary>
    private (bool Ok, string How) ReadTitlePaint(double offset, double paperTop, Color tail, Color sheet)
    {
        var cover = DetailHero.PaperCover(offset, paperTop, TitleWash.ActualHeight);
        if (cover >= 1)
        {
            var same = ReferenceEquals(TitleWash.Background, BodyPaper.Background);
            return (same, same ? "纸面已盖满，整条复用正文画刷" : "纸面已盖满，可标题栏没有复用正文画刷");
        }

        if (cover > 0) return PaperPaint(cover, tail, sheet);

        return ScrimPaint();
    }

    /// <summary>
    /// 头上那一格这一次多高。布好版面就读屏上那个，还没布好就读视图模型算出来的那个。
    /// </summary>
    private double BandHeight => HeroBand.ActualHeight > 0 ? HeroBand.ActualHeight : ViewModel.HeroHeight;

    /// <summary>图上三段共用一支半透明黑底，且不再叠加旧的片名渐变。</summary>
    private (bool Ok, string How) ScrimPaint()
    {
        var ink = DetailHero.ScrimInk;
        var expected = Color.FromArgb(UsesBackdropFade
            ? (byte)0 : AppearanceOpacity.ScrimAlpha(DetailHero.ScrimCeiling, AppearanceOpacity.ReadingVeil),
            ink.R, ink.G, ink.B);
        var same = HeroTail.Background is SolidColorBrush { Color: var color } && color == expected
            && ReferenceEquals(TitleWash.Background, HeroTail.Background)
            && ReferenceEquals(HeroBand.Background, HeroTail.Background)
            && HeroBand.ActualHeight > 0 && HeroBand.ActualWidth > 0
            && HeroScrim.Visibility == Visibility.Collapsed;
        return (same, same ? $"标题栏、片名与尾部共用 {Hex(expected)}，固定背景收边={UsesBackdropFade}" : "图上三段未接成同一层洗色");
    }

    /// <summary>核对正文纸面上沿在标题栏里的真实位置，以及硬边两侧的颜色。</summary>
    private (bool Ok, string How) PaperPaint(double cover, Color tail, Color sheet)
    {
        if (TitleWash.Background != _paperBrush || _paperBrush.GradientStops.Count != 4)
            return (false, $"那一条不是纸面边界的四停点渐变（{TitleWash.Background?.GetType().Name ?? "空"}）");

        var edge = 1 - cover;
        var stops = _paperBrush.GradientStops;
        var ok = stops[0].Color == tail && stops[1].Color == tail
            && stops[2].Color == sheet && stops[3].Color == sheet
            && Math.Abs(stops[1].Offset - edge) < 0.01
            && Math.Abs(stops[2].Offset - edge) < 0.01;

        return (ok, $"黑 {Hex(tail)} 到纸 {Hex(sheet)} 的边界在 {edge:0.00}"
            + $"（实际 {stops[1].Offset:0.00}/{stops[2].Offset:0.00}）");
    }

    private static string Hex(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>
    /// Clicks the first card in 单集 on the self-check's behalf; see
    /// <see cref="DetailViewModel.OpenFirstEpisode"/>.
    /// </summary>
    internal EmbyItem? OpenFirstEpisode() => ViewModel.OpenFirstEpisode();

    /// <summary>
    /// 这一页现在是哪一个条目，还没读回来就是空。给 <c>--show-cover</c> 用 —— 那一关要拿这一页的条目去开
    /// 封面图面板，而面板认的是 <see cref="EmbyItem"/>，不是这一页。
    /// </summary>
    internal EmbyItem? CurrentItem => ViewModel.CurrentItem;

    /// <summary>
    /// 把「修改媒体封面图」那一张面板弹开（<c>--show-cover</c>），弹得出来就说 true。
    /// <para>
    /// 走的和 <see cref="OnMoreClicked"/> 是同一条路 —— 同一个 <see cref="CardItem"/>、同一条
    /// <see cref="ItemCommands.Show"/>，所以拍到的就是用户在屏上会看到的那一张面板。假的只是那个锚点
    /// （这一条路根本不弹浮层）。
    /// </para>
    /// </summary>
    internal bool OpenCoverPanel()
    {
        if (_session is not { } session
            || _actions is not { } actions
            || _images is not { } images
            || ViewModel.CurrentItem is not { } item)
            return false;

        var card = new CardItem(item, images, CardSize.PosterWidth) { AllowResumeRemoval = false };

        ItemCommands.Run(ItemCommand.ChangeCover, session, actions, this, card,
            siblings: ViewModel.Episodes, changed: ViewModel.Reload);

        return true;
    }

    /// <summary>
    /// 把「查看遗漏集」那一张表弹开（<c>--show-missing</c>），弹得出来就说 true。
    /// <para>
    /// 走的是和 <see cref="OnMoreClicked"/> 同一条路 —— 同一个 <see cref="CardItem"/>、同一条
    /// <see cref="ItemCommands.Run"/>，所以拍到的就是用户按菜单上那一条时会看到的表。
    /// </para>
    /// <para>
    /// 只有剧和季弹得出来：查看遗漏集是菜单上剧／季才有的那一条（见 <c>ItemMenu</c>），电影和单集上按不到它，
    /// 这里也照菜单的判据先挡一道，而不是发一趟注定没有意义的请求。
    /// </para>
    /// </summary>
    internal bool OpenMissingPanel()
    {
        if (_session is not { } session
            || _actions is not { } actions
            || _images is not { } images
            || ViewModel.CurrentItem is not { } item)
            return false;

        if (item.Type is not (EmbyItemType.Series or EmbyItemType.Season)) return false;

        var card = new CardItem(item, images, CardSize.PosterWidth);

        ItemCommands.Run(ItemCommand.ViewMissingEpisodes, session, actions, this, card,
            siblings: ViewModel.Episodes, changed: ViewModel.Reload);

        return true;
    }

    /// <summary>
    /// 把「识别」那张表弹开（<c>--show-identify</c>），弹得出来就说 true。
    /// <para>
    /// 走的是和 <see cref="OnMoreClicked"/> 同一条路 —— 同一个 <see cref="CardItem"/>、同一条
    /// <see cref="ItemCommands.Run"/>，所以拍到的就是用户按菜单上那一条时会看到的表。
    /// </para>
    /// <para>
    /// 只有服务器查得动的那几种弹得出来：识别是菜单上那几种才有的那一条（见
    /// <see cref="ItemIdentify.Supports"/>），季、单集、文件夹上按不到它，这里也照菜单的判据先挡一道，
    /// 而不是发一趟注定 404 的请求。
    /// </para>
    /// </summary>
    internal bool OpenIdentifyPanel()
    {
        if (_session is not { } session
            || _actions is not { } actions
            || _images is not { } images
            || ViewModel.CurrentItem is not { } item)
            return false;

        if (!ItemIdentify.Supports(item)) return false;

        var card = new CardItem(item, images, CardSize.PosterWidth);

        ItemCommands.Run(ItemCommand.Identify, session, actions, this, card,
            siblings: ViewModel.Episodes, changed: ViewModel.Reload);

        return true;
    }

    /// <summary>
    /// 把「刷新元数据」那张表弹开（<c>--show-refresh</c>），弹得出来就说 true。
    /// <para>
    /// 走的是和 <see cref="OnMoreClicked"/> 同一条路 —— 同一个 <see cref="CardItem"/>、同一条
    /// <see cref="ItemCommands.Run"/>，所以拍到的就是用户按菜单上那一条时会看到的表。**只弹表不发请求**：
    /// 没人按那颗「刷新」，所以这一关对服务器是只读的。
    /// </para>
    /// <para>
    /// 不挑条目类型：刷新元数据是目录里的条目都有的一条（见 <c>ItemMenu.Metadata</c>），所以这里不像
    /// <see cref="OpenIdentifyPanel"/> 那样先按菜单的判据挡一道。
    /// </para>
    /// </summary>
    internal bool OpenRefreshPanel()
    {
        if (_session is not { } session
            || _actions is not { } actions
            || _images is not { } images
            || ViewModel.CurrentItem is not { } item)
            return false;

        var card = new CardItem(item, images, CardSize.PosterWidth);

        ItemCommands.Run(ItemCommand.RefreshMetadata, session, actions, this, card,
            siblings: ViewModel.Episodes, changed: ViewModel.Reload);

        return true;
    }

    /// <summary>
    /// Scrolls the page to the end, for the self-check. An <c>ItemsRepeater</c> realises what its
    /// effective viewport covers, and the cast row starts below the fold on any normal window — asking
    /// what it drew without this would be asking about a row that has never been in view.
    /// </summary>
    internal void ScrollToEnd()
    {
        // Laid out first: the extent is what the scroll is measured against, and a page whose load
        // finished this same tick may not have been measured yet.
        Body.UpdateLayout();
        Body.ScrollTo(0, Body.ScrollableHeight, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    /// <summary>
    /// 把页面拉到剧照的一半高处，给 <c>--scroll-half</c> 用 —— 「往下拉之后标题颜色要渐变，变的和下方背景一样」
    /// 这一条只在这个位置上看得见。滚到 0 时标题栏那一条一点没洗；拉到底时它整条就是正文那张纸，也就看不出是
    /// 渐变；而那道横缝出在中间。
    /// <para>
    /// 偏移和 <see cref="WashRead"/> 试画那一档用的是同一个数（带子的一半高），所以这里拍下来的一张图和那一条
    /// 读数说的是同一个版面，不是两个看着差不多的状态。读带子自己的高而不是 <c>DetailHero.ArtHeight</c>：集页
    /// 的带子按里面那一叠实测给、比那一档矮，写死那一档就会拍到罩子的另一个位置。
    /// </para>
    /// </summary>
    internal void ScrollToWash()
    {
        Body.UpdateLayout();
        Body.ScrollTo(0, BandHeight / 2, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    /// <summary>
    /// 同 <see cref="ScrollToWash"/>，但先等页面真的长到滚得下去，滚完再把落点读出来。<c>--scroll-half</c> 走这一支。
    /// <para>
    /// 那个开关一度除了开窗什么都没做，根子在时机：它在页面报 <see cref="IsReady"/> 的那一下就下令，而那时候
    /// 内容还只有一个视口高 —— 滚不动，<c>ScrollTo</c> 把偏移夹回 0，而后来内容长高了也没人补滚，于是「洗到
    /// 一半」那一档的截图和滚到 0 的那一张一模一样，看不出坏了。所以这里先等 <c>ScrollableHeight</c> 够得着
    /// 目标，落地后再读一次真正的偏移：还是被夹住的话，报告里直接说出来，不假装拍到了。
    /// </para>
    /// </summary>
    internal async Task<string> ScrollToWashAsync()
    {
        var target = BandHeight / 2;

        var room = await SettleExtentAsync(target).ConfigureAwait(true);
        ScrollToWash();
        var landed = await SettleOffsetAsync(target).ConfigureAwait(true);

        return $"目标 {target:0}，可滚 {room:0}，落在 {landed:0}"
            + (Math.Abs(landed - target) < 1 ? "" : "（内容不够高，偏移被夹住了）");
    }

    /// <summary>
    /// 同 <see cref="ScrollToEnd"/>，但先等内容不再长高。<c>--scroll-end</c> 走这一支。
    /// <para>
    /// 「最底下」是拿当时的 <c>ScrollableHeight</c> 量的，所以带子还没回来时的「底」不是真的底 —— 那一张截图
    /// 里演职人员那条会整条缺掉，而画面本身挑不出错来。
    /// </para>
    /// </summary>
    internal async Task<string> ScrollToEndAsync()
    {
        var room = await SettleExtentAsync(double.PositiveInfinity).ConfigureAwait(true);
        ScrollToEnd();
        var landed = await SettleOffsetAsync(room).ConfigureAwait(true);

        return $"可滚 {room:0}，落在 {landed:0}";
    }

    /// <summary>
    /// 等页面长到滚得下 <paramref name="wanted"/>，或者等它不再长了；返回当时的 <c>ScrollableHeight</c>。
    /// <para>
    /// 「不再长了」的判据是连着五眼一样高、并且至少已经等过一秒 —— 一条带子回来得慢的时候，头几眼的「一样高」
    /// 只说明它还没回来。传 <see cref="double.PositiveInfinity"/> 就是「等它长完」，也就是拉到底要的那个。
    /// </para>
    /// </summary>
    private async Task<double> SettleExtentAsync(double wanted)
    {
        var last = double.NaN;
        var stable = 0;

        for (var attempt = 0; attempt < 60; attempt++)
        {
            Body.UpdateLayout();
            var room = Body.ScrollableHeight;
            if (room >= wanted) return room;

            stable = Math.Abs(room - last) < 0.5 ? stable + 1 : 0;
            last = room;
            if (attempt >= 10 && stable >= 5) return room;

            await Task.Delay(100).ConfigureAwait(true);
        }

        return Body.ScrollableHeight;
    }

    /// <summary>
    /// 等滚动真的走到 <paramref name="wanted"/>；返回停下来的偏移。<c>ScrollTo</c> 是排进队里的一次操作，不是
    /// 一句赋值，所以刚下令那一眼读到的还是原来那个数。
    /// </summary>
    private async Task<double> SettleOffsetAsync(double wanted)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(50).ConfigureAwait(true);
            if (Math.Abs(Body.VerticalOffset - wanted) < 1) break;
        }

        return Body.VerticalOffset;
    }

    /// <summary>
    /// Brings 媒体信息 into view, for the self-check. <see cref="ScrollToEnd"/> lands past it — the table sits
    /// between 单集 and the row of faces — and a repeater whose rows were never in the viewport has drawn
    /// none of them.
    /// <para>
    /// 自己算偏移，不走 <c>StartBringIntoView</c>：那一个走的是「最少滚多少就能看见」，而「最少」有时候是把
    /// 这一块的底对到视口的底 —— 于是表格上面那几行反倒压到视口外去了，而 <c>ItemsRepeater</c> 只建视口盖到
    /// 的那些，读出来就成了「10 行只画了 6 行、首行是第 5 行」。这一格的上沿对到视口的上沿，一句算式说完。
    /// 偏移在内容自己的坐标里量（<c>Body.Content</c>），那正是滚动偏移的单位，所以量出来的数直接就是要滚到
    /// 的地方，和现在滚到哪儿无关。
    /// </para>
    /// </summary>
    internal void ScrollToInfo()
    {
        Body.UpdateLayout();

        if (Body.Content is not UIElement content) return;

        var top = InfoPanel.TransformToVisual(content).TransformPoint(new Point(0, 0)).Y;
        var target = Math.Clamp(top, 0, Body.ScrollableHeight);
        // 位于页尾时上沿可能超过最后可滚偏移。重复发超范围请求会再开启原生view-change，
        // 在坐标未动时暂时失去Repeater的有效视口；到达同一目标就不要重新滚动。
        if (Math.Abs(Body.VerticalOffset - target) < 0.5) return;
        Body.ScrollTo(0, target, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    private double? _revealScrollTarget;
    private long _revealArmedAt;
    private bool _revealWaitingForLoad;
    private int? _revealScrollCorrelation;
    private double? _revealRequestedOffset;
    private DispatcherQueueTimer? _revealStopTimer;

    /// <summary>仅供自检等待现有返回恢复期结束；数据 Ready 不代表该有限布局期已经完成。</summary>
    internal bool IsPlaybackReturnSettled => _revealScrollTarget is null;

    internal PlaybackReturnReading PlaybackReturnReading() => new(Body.VerticalOffset, Body.ScrollableHeight,
        Body.ExtentHeight, Body.ViewportHeight, (Body.Content as FrameworkElement)?.ActualHeight ?? 0,
        ViewModel.Busy, ViewModel.IsReady, _revealScrollTarget,
        _revealScrollTarget is null ? -1 : Environment.TickCount64 - _revealArmedAt,
        Body.State.ToString(), FocusManager.GetFocusedElement(XamlRoot)?.GetType().Name,
        ViewModel.EpisodeShelf?.Cards.Count ?? 0, _revealScrollCorrelation, _revealRequestedOffset);

    /// <summary>
    /// 播放层收起、详情页重新露出来那一小段里，把滚动位按在离开时看的地方。
    /// <para>
    /// 收起播放层时框架会把焦点挪进这一页，随之把落点滚进视口（见 <c>ShellSelfCheck.ReturnFromPlayer</c> 注释）——
    /// 于是退出播放后页面自己跳了一截。原地刷新会先清空、再填回货架，期间 extent 可能暂时变小：保留原目标，
    /// 请求时只夹到当前可滚范围，范围恢复后再落实目标。600ms 布局期从本次刷新 Ready 后开始，避免网络往返
    /// 吃掉布局时间；监听 extent 变化，不把“offset 没变”当作范围没变。用户主动滚动、导航键或离页立即解除。
    /// </para>
    /// </summary>
    internal void KeepScrollThroughReveal(double offset)
    {
        StopScrollReveal();
        if (!double.IsFinite(offset)) return;
        _revealScrollTarget = Math.Max(0, offset);
        _revealWaitingForLoad = ViewModel.Busy || !ViewModel.IsReady;
        Body.ViewChanged += OnRevealViewChanged;
        Body.ExtentChanged += OnRevealViewChanged;
        Body.StateChanged += OnRevealViewChanged;
        Body.ScrollCompleted += OnRevealScrollCompleted;
        Body.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnRevealUserScroll), true);
        Body.AddHandler(PointerPressedEvent, new PointerEventHandler(OnRevealUserScroll), true);
        Body.AddHandler(KeyDownEvent, new KeyEventHandler(OnRevealUserKey), true);
        ViewModel.PropertyChanged += OnRevealLoadChanged;
        if (!_revealWaitingForLoad) StartRevealLayoutPeriod();
        RestoreRevealScroll();
    }

    private void OnRevealViewChanged(ScrollView sender, object args)
    {
        if (Body.State == ScrollingInteractionState.Interaction)
        {
            StopScrollReveal();
            return;
        }
        RestoreRevealScroll();
    }

    private void OnRevealLoadChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_revealWaitingForLoad || args.PropertyName is not (nameof(ViewModel.Busy) or nameof(ViewModel.IsReady))
            || ViewModel.Busy || !ViewModel.IsReady) return;
        _revealWaitingForLoad = false;
        StartRevealLayoutPeriod();
        RestoreRevealScroll();
    }

    private void StartRevealLayoutPeriod()
    {
        _revealArmedAt = Environment.TickCount64;
        _revealStopTimer ??= DispatcherQueue.CreateTimer();
        _revealStopTimer.Stop();
        _revealStopTimer.IsRepeating = false;
        _revealStopTimer.Interval = TimeSpan.FromMilliseconds(600);
        _revealStopTimer.Tick -= OnRevealLayoutPeriodEnded;
        _revealStopTimer.Tick += OnRevealLayoutPeriodEnded;
        _revealStopTimer.Start();
    }

    private void OnRevealLayoutPeriodEnded(DispatcherQueueTimer timer, object args)
    {
        var elapsed = Environment.TickCount64 - _revealArmedAt;
        if (_revealWaitingForLoad || _revealScrollTarget is null) return;
        if (elapsed < 600)
        {
            timer.Interval = TimeSpan.FromMilliseconds(600 - elapsed);
            timer.Start();
            return;
        }
        StopScrollReveal();
    }

    private void RestoreRevealScroll()
    {
        if (_revealScrollTarget is not { } offset) return;
        if (!_revealWaitingForLoad && Environment.TickCount64 - _revealArmedAt >= 600)
        {
            StopScrollReveal();
            return;
        }
        var target = Math.Clamp(offset, 0, Body.ScrollableHeight);
        if (Math.Abs(Body.VerticalOffset - target) < 1
            || _revealScrollCorrelation is not null && _revealRequestedOffset is { } requested
                && Math.Abs(requested - target) < 1) return;
        // ScrollTo 会在返回新 ID 前同步完成较旧的延迟操作。先撤掉旧资格，
        // 其 ScrollCompleted 就不能重入这次尚在提交的请求。
        _revealScrollCorrelation = null;
        _revealRequestedOffset = target;
        var correlation = Body.ScrollTo(0, target, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        _revealScrollCorrelation = correlation >= 0 ? correlation : null;
    }

    private void OnRevealScrollCompleted(ScrollView sender, ScrollingScrollCompletedEventArgs args)
    {
        if (_revealScrollCorrelation != args.CorrelationId) return;
        _revealScrollCorrelation = null;
        _revealRequestedOffset = null;
        RestoreRevealScroll();
    }

    private void OnRevealUserScroll(object sender, PointerRoutedEventArgs args) => StopScrollReveal();

    private void OnRevealUserKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is Windows.System.VirtualKey.Tab or Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down
            or Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Home
            or Windows.System.VirtualKey.End or Windows.System.VirtualKey.PageUp or Windows.System.VirtualKey.PageDown)
            StopScrollReveal();
    }

    private void StopScrollReveal()
    {
        _revealScrollTarget = null;
        _revealWaitingForLoad = false;
        _revealScrollCorrelation = null;
        _revealRequestedOffset = null;
        _revealStopTimer?.Stop();
        if (_revealStopTimer is not null) _revealStopTimer.Tick -= OnRevealLayoutPeriodEnded;
        Body.ViewChanged -= OnRevealViewChanged;
        Body.ExtentChanged -= OnRevealViewChanged;
        Body.StateChanged -= OnRevealViewChanged;
        Body.ScrollCompleted -= OnRevealScrollCompleted;
        Body.RemoveHandler(PointerWheelChangedEvent, new PointerEventHandler(OnRevealUserScroll));
        Body.RemoveHandler(PointerPressedEvent, new PointerEventHandler(OnRevealUserScroll));
        Body.RemoveHandler(KeyDownEvent, new KeyEventHandler(OnRevealUserKey));
        ViewModel.PropertyChanged -= OnRevealLoadChanged;
    }

    /// <summary>
    /// Every non-empty piece of text under one node, joined. Used on a realised 媒体信息 row, where it is
    /// the label and its value: 「文 件： Silo.S03E09…」.
    /// </summary>
    private static string Texts(DependencyObject node)
    {
        if (node is TextBlock { Text.Length: > 0 } text) return text.Text;

        var parts = new List<string>();
        var children = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < children; index++)
        {
            var part = Texts(VisualTreeHelper.GetChild(node, index));
            if (part.Length > 0) parts.Add(part);
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// Counts the item controls under one repeater. 单集 draws an <see cref="EpisodeRow"/> and the other
    /// strips draw a <see cref="PosterCard"/>; the self-check's question — 「did the template really draw」 —
    /// is the same for either, so both count as one.
    /// </summary>
    private static int Count(DependencyObject node)
    {
        if (node is PosterCard or EpisodeRow) return 1;

        var cards = 0;
        var children = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < children; index++)
            cards += Count(VisualTreeHelper.GetChild(node, index));

        return cards;
    }

    /// <summary>
    /// 外壳把窗口递进来 —— <c>ShellPage</c> 挂在 <c>ContentFrame.Navigated</c> 上，每个详情页实例（后退键
    /// 重建的那些也不例外）上树都能领到。领到的第一件事就是把纸面上沿那条线量一遍。
    /// </summary>
    internal void AttachWindow(Windowing.HostWindow window)
    {
        if (ReferenceEquals(_window, window)) return;

        if (_window is not null)
        {
            _window.GeometryChanged -= OnWindowGeometryChanged;
        }

        _window = window;
        window.GeometryChanged += OnWindowGeometryChanged;

        SettleShowcase();

        SyncPaperLine();
        SyncCornerScale();
    }

    /// <summary>窗口和显示器变化仍更新角图缩放与无背景页面的纸面参考线。</summary>
    private void OnWindowGeometryChanged()
    {
        SyncPaperLine();
        SyncCornerScale();
    }

    private void SyncCornerScale()
    {
        if (_window is not { } window || XamlRoot is not { RasterizationScale: > 0 } root) return;

        var maximumWidth = window.WorkArea().Width / root.RasterizationScale;
        var windowWidth = window.IsMaximized ? maximumWidth : window.ClientSize.Width / root.RasterizationScale;
        ViewModel.SetCornerViewport(windowWidth, maximumWidth);
    }

    /// <summary>
    /// 把纸面上沿那条线送到视图模型：阈值窗口的高（<see cref="DetailHero.PaperLineFor"/>，跟着这台显示器走）
    /// 减掉标题栏加面包屑那一截 —— 那一截只有布好的版面量得出（同 <see cref="LiftBackdrop"/> 的那个数）。
    /// 窗口或显示器还没到手就什么都不做：那一档不撑尾部（<see cref="DetailHero.TailHeight"/> 的约定）。
    /// </summary>
    private void SyncPaperLine()
    {
        if (_window is not { } window) return;
        if (XamlRoot?.Content is not UIElement root) return;

        var (width, height) = window.MonitorSize();
        if (height <= 0) return;

        var lift = TransformToVisual(root).TransformPoint(new Point(0, 0)).Y;
        ViewModel.PaperLine = DetailHero.PaperLineFor(width, height) - lift;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ResetStickyHeader();

        if (e.Parameter is not DetailRequest request)
        {
            Log.Warn(Category, "导航参数缺失，无法确定要显示哪个条目");
            return;
        }

        _request = request;
        WatchArtworkArrival();

        // 页面实例会被导航栈复用：上一次停留时「已经排过版」的那一位不能带进新条目。等这一次的
        // OnBodySizeChanged 量到真实宽高后应用沉浸或窄窗布局。

        // Cleared so the shell's breadcrumb reads the request rather than a leftover tag; see IShellContent.
        Tag = string.Empty;

        // The one place this page resolves anything. Deliberately a single block: it is the line that goes
        // when the shell stops handing a container around.
        NavigationTiming.Mark("attach-begin");
        var services = request.Services;
        _session = services.GetRequiredService<EmbySession>();
        _actions = services.GetRequiredService<IShellActions>();
        var images = services.GetRequiredService<EmbyImageStore>();
        _images = images;
        _launcher = services.GetRequiredService<ISystemLauncher>();

        ViewModel.UseHeroCache(services.GetRequiredService<Media.DetailHeroCache>());
        ViewModel.Attach(
            request,
            _actions,
            services.GetRequiredService<ISettingsService>(),
            _session,
            images);
        // Native Frame navigation callbacks do not inherit AsyncLocal; capture this Frame's gate
        // after Attach resets the prior visit and before Reload starts artwork.
        ViewModel.UseImagePresentation(BrowsePresentation.WaitForImagesAsync(this));

        // 标题栏那几处的字得跟着这一页有没有背景图翻墨色 —— 图现在画进标题栏了（见 LiftBackdrop），黑字压在
        // 一张亮剧照上读不出来。订阅是为了「图是后到的」那一路；这一句显式的调用是为了「页面被复用」那一路：
        // 同一个实例第二次进来时 HeroArt 的值没变，不会有通知，而 OnNavigatedFrom 已经把外壳还回了黑墨。
        // 洗到哪一档也一起重来（复用的实例上是上一个条目留下的数），见 PaintWash。
        ViewModel.PropertyChanged += OnViewModelChanged;
        // Attach 的能力通知早于这次订阅；同页重入即使题材未变/详情读取失败，也要收起旧链接。
        PaintGenres();
        PaintOtherInfo();
        _paperCover = -1;
        _paintPhase = -1;
        _washedInk = false;

        // 复用页面先按当前类型重排既有卡片；主体返回修正类型后再对齐一次。尾部底色仍由页面形状决定。
        PaintScrim();
        PaintWash(force: true);
        PlaceEpisodes();
        NavigationTiming.Mark("attach-end");
        NavigationTiming.Mark("reload-start");

        _ = ViewModel.ReloadAsync();
        // Reload同步建立条目预览后接住原图，不能被Preview的尺寸初始化覆盖。
        CardDetailTransition.Attach(this, request.Item);
        // 从悬停预览点进来时，徽标与片名从面板原位飞进这一页（2026-11-16）。
        PreviewHeadingTransition.Attach(this, request.Item);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DetailViewModel.BackdropShown))
        {
            PaintScrim();
            PaintWash(force: true);
        }
        if (args.PropertyName is nameof(DetailViewModel.SublineGenres) or nameof(DetailViewModel.CanOpenGenre))
            PaintGenres();

        // 其他信息那一行整份换掉（页面应用、或集页的剧集那一层晚到），和 GenreLine 一样得在代码里重搭。
        if (args.PropertyName == nameof(DetailViewModel.OtherFacts))
            PaintOtherInfo();

        // 集页那块板在不在：尾部那一段的底跟着它换。宽窄跨过 1024 那一条线时变的就是它 —— 那一趟 LayoutPage
        // 也会走，可它管不到这一支。
        if (args.PropertyName == nameof(DetailViewModel.HeroCardShown))
        {
            PaintScrim();
            PaintWash(force: true);
        }
    }

    /// <summary>
    /// 自检：详情页的第一屏是不是先用点进来那张卡片画上的，以及完整条目回来后那四张图没被白重取一遍。
    /// 判据全在视图模型里（<see cref="DetailViewModel.PreviewRead"/>），这里只是转一手。
    /// </summary>
    internal (bool Ok, string Detail) PreviewRead() => ViewModel.PreviewRead();

    /// <summary>
    /// 自检：那一行类型真的一个一个点得动 —— 视图模型说有几个，屏上就得有几段 <c>Hyperlink</c>，而且每一段都
    /// 挂着一个去处。
    /// <para>
    /// 值得读，是因为这一行是代码搭的（见 <see cref="PaintGenres"/>）：搭空了、或者只搭出中间那几个「·」，
    /// 屏上是一行看着和以前一模一样的字，点下去什么都不发生 —— 截图挑不出错，别的读数一个都不会响。
    /// 这一条目没有类型（服务器没给）时不判，只报：那一行本来就该是一行普通的字。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) GenreRead()
    {
        var wanted = ViewModel.SublineGenres;
        if (wanted.Count == 0)
            return (true, $"这一条目没有类型可点（{ViewModel.ItemType} 页，那一行是「{ViewModel.Subline}」）");

        var links = GenreLine.Inlines.OfType<Hyperlink>().ToList();
        var clickable = wanted.Where(ViewModel.CanOpenGenreValue).ToList();
        var text = string.Concat(GenreLine.Inlines.Select(inline => inline switch
        {
            Run run => run.Text,
            Hyperlink link => string.Concat(link.Inlines.OfType<Run>().Select(run => run.Text)),
            _ => ""
        }));
        var texts = links
            .Select(link => string.Concat(link.Inlines.OfType<Run>().Select(run => run.Text)))
            .ToList();

        var drawn = GenreLine.Visibility == Visibility.Visible;
        var same = texts.SequenceEqual(clickable, StringComparer.Ordinal) && text == string.Join("  ·  ", wanted);

        // 墨也要和上一行同一支。Hyperlink 自带框架的强调色，忘了压就是这一行独自变亮 —— 而它是整页最大那行片名
        // 底下紧贴的一行，屏上非常扎眼（用户为此提过一次）。比的是画刷对象本身：那一支不跟主题走，全程同一个。
        var wantedInk = ViewModel.SublineBrush;
        var ink = links.All(link => ReferenceEquals(link.Foreground, wantedInk));

        return (drawn && same && ink,
            $"那一行 {wanted.Count} 个类型，屏上 {links.Count} 段可点：{string.Join('、', texts)}"
                + (drawn ? "" : "，可那一行没画出来")
                + (same ? "" : $"，和视图模型那份对不上（要的是 {string.Join('、', wanted)}）")
                + (ink ? "，墨和副标题同一支" : "，墨不是副标题那一支 —— 框架的强调色没压住"));
    }

    /// <summary>
    /// 评分那一格：屏上画的是不是规矩说的那两个数，两个槽各画各的。
    /// <para>
    /// 值得判红，而且两头都判。「有分的时候画对了」是这一格唯一的屏上出口，而它错起来是一个看着挺正常的数：
    /// 烂番茄的 92 画成「92.0」、两个槽都有分却只画了大众分（2026-11-15 之前就是这样），或者没分的那一格
    /// 还亮着。而「没分的时候整块收起来」是我们自己的规矩（<c>ScoreVisibility</c> 盯着两格分数是不是都空），
    /// 漏了它的样子是上一个条目留下的「★ 8.4 🍅 89%」挂在一个没有评分的条目上 —— 截图看不出来，没人会去比。
    /// </para>
    /// <para>
    /// 服务器那一头有什么只报不判（那是服务器的事），可它是这一关最值得读的一句：这台服务器到底有没有影评指数，
    /// 从此每次自检都会自己回答一遍。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) ScoreRead()
    {
        var wantedCommunity = ViewModel.CommunityBadge;
        var wantedCritic = ViewModel.CriticBadge;
        var facts = ViewModel.ScoreFacts;

        if (!wantedCommunity.Any && !wantedCritic.Any)
            return (ScoreStack.Visibility == Visibility.Collapsed
                    && ScoreText.Text.Length == 0 && CriticScoreText.Text.Length == 0,
                $"这一条目服务器上没有评分，那一格{(ScoreStack.Visibility == Visibility.Collapsed ? "整块收起来了" : "却还画着")}"
                    + $"（{facts}）");

        var drawn = ScoreStack.Visibility == Visibility.Visible;
        var text = string.Equals(ScoreText.Text, wantedCommunity.Text, StringComparison.Ordinal)
            && string.Equals(CriticScoreText.Text, wantedCritic.Text, StringComparison.Ordinal);

        // 两格各自的显隐跟着自己那一槽有没有分走：只有大众分的条目不该挂着一枚空番茄。
        var rows = CommunityScoreRow.Visibility == (wantedCommunity.Any ? Visibility.Visible : Visibility.Collapsed)
            && CriticScoreRow.Visibility == (wantedCritic.Any ? Visibility.Visible : Visibility.Collapsed);

        // 那一行事实是紧挨着它排的，两格评分一多就往右推 —— 而评分那一组的宽有上限，出界只可能是版面错了。
        // 事实那一行本身长短由服务器给的字决定，出界只报不判。
        var room = HeroStack.ActualWidth;
        var score = ScoreStack.TransformToVisual(HeroStack).TransformPoint(new Point(ScoreStack.ActualWidth, 0)).X;

        return (drawn && text && rows && score <= room + 0.5,
            $"规矩说画大众分「{wantedCommunity.Text}」＋影评指数「{wantedCritic.Text}」（星／番茄两枚图标，不带文字）"
                + $"；屏上是「{ScoreText.Text}」＋「{CriticScoreText.Text}」"
                + $"，占到 {score:F0}／可用 {room:F0}"
                + (drawn ? "" : "，可那一格没画出来")
                + (rows ? "" : "，两格的显隐和有没有分对不上")
                + $"；服务器给的：{facts}");
    }

    /// <summary>
    /// 副标题那一行的类型，一个类型一个入口 —— 点一个就是一格「这个类型下的全部影片和剧集」。
    /// <para>
    /// 在代码里搭而不是绑出来：能点的内联元素只有 <see cref="Hyperlink"/>，而内联元素不是
    /// <c>UIElement</c>，<c>ItemsControl</c> 装不了它们，<c>x:Bind</c> 也接不上它的 <c>Click</c>。
    /// 换成一排按钮就要放弃那一行的样子（一行字、中间「·」隔开、超长省略号），而那一行紧贴在整页最大的
    /// 片名底下，它多高、断在哪儿都是版面的事。
    /// </para>
    /// <para>
    /// **字色显式压成副标题那一支**（<see cref="DetailViewModel.SublineBrush"/>）。这一句非写不可：
    /// <see cref="Hyperlink"/> 自带框架的链接色（强调色，这套主题下是偏亮的绿），它盖在 <c>GenreLine</c> 从标记里
    /// 继承下来的那一支上面 —— 于是这一行从「和上一行同一支暗墨」变成了整个头部最扎眼的一行。用户看出来的就是这个
    /// （「想要它跟以前一样暗」）。不画下划线同理，变的只该是「指针移上去是一只手、按得下去」。
    /// </para>
    /// <para>
    /// 分隔符那几段用普通 <c>Run</c>，所以它们不可点 —— 点在两个类型中间的空当上不该开出一格来。
    /// </para>
    /// </summary>
    private void PaintGenres()
    {
        GenreLine.Inlines.Clear();

        foreach (var genre in ViewModel.SublineGenres)
        {
            if (GenreLine.Inlines.Count > 0) GenreLine.Inlines.Add(new Run { Text = "  ·  " });

            var navigate = ViewModel.CaptureGenreNavigation(genre);
            if (navigate is null)
            {
                GenreLine.Inlines.Add(new Run { Text = genre });
                continue;
            }

            var link = new Hyperlink
            {
                UnderlineStyle = UnderlineStyle.None,
                Foreground = ViewModel.SublineBrush
            };
            link.Inlines.Add(new Run { Text = genre });

            // 委托保留绘制当时的访问身份；旧元素迟到的事件不能借新详情导航。
            link.Click += (_, _) => navigate();

            GenreLine.Inlines.Add(link);
        }
    }

    public void Release()
    {
        _storeAmbientBrush.Clear();
        _storeArtWash.Clear();
        _storeTint.Clear();
        StoreBackdropSides.Background = null;
        StoreArtWash.Background = null;
        StopStoreTrailer();
        StopStickyHeader();
        StopScrollReveal();
        CardDetailTransition.Release(this);
        StopPreviewHeadingMotion();
        _trailerMenu?.Hide();
        _extraMenu?.Hide();
        StopArtworkArrival();
        StopAppearance();
        StopCardLayout();
        ViewModel.Cancel();
    }

    /// <summary>
    /// 其他信息那一行：类型、工作室、数据库链接、上次播放日期排成一条。和 <see cref="PaintGenres"/> 同一套
    /// 做法 —— 内联元素绑不出来，只能在代码里搭；区别是这一行不是一排链接，而是几组「标签 + 值」，只有
    /// 数据库链接那几项是 <see cref="Hyperlink"/>。
    /// <para>
    /// 标签走最暗的一支、普通值走暗墨 —— 和上面那张表同一个层次；链接走强调色，表示点得动。整行在窄窗口
    /// 折行，不另起表格。
    /// </para>
    /// </summary>
    private void PaintOtherInfo()
    {
        OtherInfoLine.Inlines.Clear();

        // 沉浸档这张卡没有卡面可垫（2026-11-14 用户令「改为去掉其他信息的背景卡片」）：这一行和表里一样
        // 换成压在图上那套浅墨，否则主题的暗墨落在一张剧照上几乎读不出来。纸面档仍是原来的层次。
        // 高对比度仍让给系统前景（那一档不着材质，也不该拿浅墨去猜底色）。
        var scrim = ViewModel.Showcase;
        var forced = _actionAccessibility.HighContrast
            ? _actionUiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground)
            : (Color?)null;
        Brush faint = forced is { } system ? new SolidColorBrush(system)
            : Paint(scrim ? "EgOnScrimDimBrush" : "EgTextFaintBrush");
        Brush dim = forced is { } systemValue ? new SolidColorBrush(systemValue)
            : Paint(scrim ? "EgOnScrimBrush" : "EgTextDimBrush");
        var accent = Paint("EgAccentBrush");

        foreach (var fact in ViewModel.OtherFacts)
        {
            if (OtherInfoLine.Inlines.Count > 0)
                OtherInfoLine.Inlines.Add(new Run { Text = "  ·  ", Foreground = faint });

            OtherInfoLine.Inlines.Add(new Run { Text = fact.Label + "：", Foreground = faint });

            for (var index = 0; index < fact.Values.Count; index++)
            {
                if (index > 0) OtherInfoLine.Inlines.Add(new Run { Text = " · ", Foreground = faint });

                var value = fact.Values[index];
                if (value.Url.Length == 0)
                {
                    OtherInfoLine.Inlines.Add(new Run { Text = value.Text, Foreground = dim });
                    continue;
                }

                var link = new Hyperlink
                {
                    UnderlineStyle = UnderlineStyle.None,
                    Foreground = accent
                };
                link.Inlines.Add(new Run { Text = value.Text });

                var url = value.Url;
                link.Click += (_, _) => OpenLink(url);
                OtherInfoLine.Inlines.Add(link);
            }
        }

        static Brush Paint(string key) => (Brush)Application.Current.Resources[key];
    }

    /// <summary>
    /// Hands one 数据库链接 to the default browser. <see cref="ISystemLauncher.OpenUrl"/> throws on
    /// anything that is not an http(s) address and on a browser that will not start; a clicked link that
    /// silently does nothing is the one outcome worth a notice.
    /// </summary>
    private void OpenLink(string url)
    {
        try
        {
            _launcher?.OpenUrl(url);
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"打开链接失败（{url}）：{error.Message}");
            _actions?.Notify($"打不开这个链接：{error.Message}", InfoBarSeverity.Warning);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;

        // 白墨是这一页的事，走的时候得还回去：下一页头上没有那张图，一行白字压在浅色的面上就没了。
        _actions?.SetTitleStrip(TitleStrip.Plain);

        Release();
        base.OnNavigatedFrom(e);
    }

    /// <summary>
    /// The one fact that has to travel from the view back to the view model. Whether the synopsis needed
    /// more than four lines is not knowable until the text has been measured at the width it was given,
    /// and only the element knows that width.
    /// </summary>
    private void OnOverviewTrimmedChanged(object sender, object e) =>
        ViewModel.OverviewTrimmed = Overview.IsTextTrimmed;

    /// <summary>
    /// 音轨显隐、简介折行或「阅读更多」都会改变黑色尾部的高度，也就会移动真正纸面的上沿。滚动位置没变时
    /// <see cref="ScrollView.ViewChanged"/> 不会再来一次，所以在这里主动重画标题栏。
    /// </summary>
    private void OnHeroTailSizeChanged(object sender, SizeChangedEventArgs e) => PaintWash(force: true);

    /// <summary>
    /// 带子里那一栏（徽标、片名、副标题、读数、那行视频）有多高 —— 片名折成两行、窗口换窄都会变。集页那一格
    /// 的高由它给，见 <see cref="DetailViewModel.HeroRoom"/>。
    /// <para>
    /// 这一栏靠上站（<see cref="DetailViewModel.HeroContentAlignment"/>），而且不是拉伸的那种，所以它的
    /// <c>ActualHeight</c> 就是它自己要的高，不是这一格给它的高 —— 拉伸的那种量出来永远等于带子，带高也就永远
    /// 等于当前值，一个自己咬着自己的数。
    /// </para>
    /// <para>
    /// 只报量出来的这一个数。「海报也算进去」「那一排键也算进去」和「加上这一格上下那两道留白」都搬去了视图模型
    /// （<see cref="DetailViewModel.HeroRoom"/>）：海报按图自己的形状收窄之后它的高会变，而那一下这一栏一个
    /// 像素没动、这个回调也就不会来 —— 算在这儿的那一版于是留着一格比内容高出一截的带子。那排键 2026-09-13
    /// 搬回这一栏（尾上的最后一个孩子），它的高重新算在这一个数里。
    /// </para>
    /// </summary>
    private void OnHeroStackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewModel.StackRoom = HeroStack.ActualHeight;
        MeasureCoverBottom();
        // 商店档封面跟到主播放键下沿：这一栏的实测高变了，封面那一段的终点也可能变了（见 MeasureStoreCover）。
        MeasureStoreCover();
        // 沉浸宽版式：多出来那一截摊到各行间距上、操作那排键仍贴封面下沿（见 DetailPage.LayoutHeroColumn）。
        LayoutHeroColumn();
        QueueReadingColors();
    }

    private void OnCoverSizeChanged(object sender, SizeChangedEventArgs e)
    {
        MeasureCoverBottom();
        LayoutHeroColumn();
        QueueReadingColors();
    }

    /// <summary>那一栏各行的常态竖距 —— 与 <c>HeroStack</c> 的 XAML、<c>PlaceStoreComponents</c> 共用同一个数。</summary>
    private const double HeroStackSpacing = 10;

    /// <summary>商店档那一栏的竖距比常态紧一档（操作键全排在日期行下面，这一栏只剩片名、读数与那一块）。</summary>
    private const double StoreHeroStackSpacing = 6;

    /// <summary>
    /// 片名为首的右栏从封面上沿按常态竖距排列，不用封面的剩余高度撑开行距。
    /// <para>
    /// 2026-11-15 用户撤回「均匀撑开各行」并要求「不要均摊间距，向上收紧」：字幕与操作键之间只留常态
    /// <see cref="HeroStackSpacing"/>，内容少也不放大，不再把操作键推到封面下沿。
    /// </para>
    /// <para>
    /// 保留 <c>HeroStack.MinHeight</c>，只让空白留在整组内容下方，剧情仍从封面下沿之后起排。商店档保留
    /// <see cref="StoreHeroStackSpacing"/>，纸面档和紧凑版式也维持原有常态竖距。
    /// </para>
    /// Gallery Samples/Grid/GridPage.xaml 与 Styles/ItemTemplates.xaml，v2.9.3 / 14a4a1a2：原生常态间距与上对齐组合。
    /// </summary>
    private void LayoutHeroColumn()
    {
        // 商店档那一栏是另一套竖距（6），这里只回写「这一档的常态」，不是无条件写 10。
        var spacing = ViewModel.StoreMode ? StoreHeroStackSpacing : HeroStackSpacing;

        if (Math.Abs(HeroStack.Spacing - spacing) > 0.5) HeroStack.Spacing = spacing;

        // 旧版曾把富余堆成操作块的上边距；恢复小间距时也不能留下那块空洞。
        var margin = ColumnActions.Margin;
        if (margin.Left != 0 || margin.Top != 0 || margin.Bottom != 0 || margin.Right != 0)
            ColumnActions.Margin = default;
    }

    /// <summary>
    /// 左侧封面的下沿量给视图模型 —— 尾部那次提拉拿它兜住「剧情说明第一行不高于封面最下方」（2026-11-02）。
    /// <para>
    /// 量的是 <c>PosterStill</c> 在带子坐标系里的下沿，不是「上留白加封面高」：那一格在行里靠垂直居中站
    /// （按钮撑满整行，封面按自己的高居中），片名那一叠比封面高时封面会往下让半个差值 —— 算出来的下沿会比
    /// 屏上的高一截。片名那一叠的高变了会走 <see cref="OnHeroStackSizeChanged"/>，封面自己的尺寸或显隐变了
    /// 会走 <see cref="OnCoverSizeChanged"/>，两处都来这里重报一次。
    /// </para>
    /// </summary>
    private void MeasureCoverBottom()
    {
        if (!ViewModel.HeroCardShown || PosterStill.Visibility != Visibility.Visible
            || PosterStill.XamlRoot is null || PosterStill.ActualWidth <= 0 || PosterStill.ActualHeight <= 0)
        {
            ViewModel.CoverBottom = 0;
            return;
        }

        var box = PosterStill.TransformToVisual(HeroBand)
            .TransformBounds(new Rect(0, 0, PosterStill.ActualWidth, PosterStill.ActualHeight));
        ViewModel.CoverBottom = box.Bottom;
    }

    /// <summary>
    /// 尾部那一段（文件选项、操作那排键、剧情说明）的<em>内容</em>要占多高 —— 「剧情说明快掉出背景图了没有」
    /// 的自变量，见 <see cref="DetailHero.Fit"/>。
    /// <para>
    /// 量 <c>TailContent</c> 而不是 <c>HeroTail</c>：后者带一个「补满第一屏」的下限（<c>TailMinHeight</c>），
    /// 内容短的时候量出来的是视口，拿它去算「还差多少」永远算不出差。这一叠只是竖着排、不拉伸，ActualHeight
    /// 就是它自己要的高。
    /// </para>
    /// <para>
    /// 直接累加每块面板里面的内容期望高度与固定的内部间距，不读回响应式外边距或内边距。
    /// WinUI 会把整段 ActualHeight 取整到物理像素，但 Padding 保留小数；拿整段高度反扣 Padding，
    /// 取整误差仍随 Squeeze 改变，再回写留白就可能在两个值之间循环，拖边框时最终触发布局循环异常。
    /// 子元素的 DesiredSize 已包含自己的 Margin，且竖向 StackPanel 按无限高度测量孩子，父级竖留白
    /// 不会改变这些内容高度。电影、剧、季与集页共用这一条测量路径。
    /// </para>
    /// </summary>
    private void OnTailContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var panels = new[] { PickerPanel, CompactBlock, OverviewPanel }
            .Where(panel => panel.Visibility == Visibility.Visible)
            .ToList();

        var intrinsic = 0d;
        foreach (var panel in panels)
        {
            var count = 0;
            foreach (var child in panel.Children)
            {
                if (child.Visibility != Visibility.Visible) continue;
                intrinsic += child.DesiredSize.Height;
                count++;
            }
            intrinsic += Math.Max(0, count - 1) * panel.Spacing;
        }
        ViewModel.TailIntrinsic = intrinsic;
    }

    /// <summary>
    /// 按页面自己的卡片偏好调整正文次序，复用原实例和货架内容。所有卡片仍属于 BodySheet，
    /// 不在头图和正文之间搬家；以 Children 的实际下标判断位置，未 Loaded 时也有效。装饰尾图始终留在末尾。
    /// </summary>
    private void PlaceEpisodes()
    {
        var index = 0;
        foreach (var card in ViewModel.CardLayout)
        {
            var panel = PanelFor(card.Key);
            if (BodySheet.Children.IndexOf(panel) != index)
            {
                BodySheet.Children.Remove(panel);
                BodySheet.Children.Insert(index, panel);
            }
            index++;
        }
    }

    /// <summary>
    /// The second fact that has to travel from the view back to the view model: how tall this page's visible
    /// area is. 正文那张纸的下限是它减掉头上那一格 —— 「滑到下面不用显示背景了」，而内容短的页面上只有这个数
    /// 能把看得见的那一段填满。Only a laid-out <c>ScrollView</c> knows its own viewport; what to do with the
    /// number is <see cref="DetailHero.BodyHeight"/>'s business, not this handler's.
    /// </summary>
    private void OnBodySizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 这两个数是「窗口在变形态」的证据：宽高都写完之后由 DetailPage.Showcase.cs 一次结算。
        // 写的过程中 Showcase 的通知先压住，免得拿写到一半的数去翻面。
        _sizing = true;
        try
        {
            ViewModel.Viewport = Body.ActualHeight;

            // 同一趟量的另一个数：这一页有多宽。紧凑版式换不换（DetailHero.IsCompact）、背景那一张画多高
            // （DetailViewModel.PictureHeight）都问它 —— 「多宽」只有布好的版面知道。窗口真实宽另记一份：
            // 右侧剧照／预告与窗口右边缘之间的空隙要跟着窗口加大（见 DetailViewModel.WindowWidth），
            // 2026-11-17 起内容列也按这个宽排、由整列留白收窄。
            ViewModel.PageWidth = Body.ActualWidth;
            ViewModel.WindowWidth = Body.ActualWidth;
            // 卡片与侧边栏／窗口边的间距要看整扇窗口（含侧栏）：「窗口最宽时 300」按 2K 最大化 2560 判，
            // 侧栏拖宽只收窄内容列，不该让这个判定跟着缩水。
            var fullWidth = XamlRoot?.Size.Width ?? 0;
            if (fullWidth > 0) ViewModel.FullWindowWidth = fullWidth;
        }
        finally
        {
            _sizing = false;
        }

        SettleShowcase();
        SyncCornerScale();

        // 宽高都变了，裁切模糊的档位跟着重算（DetailViewModel.UpdateHeroBlur）：换档它自己会用缓存的像素
        // 重糊，不换什么都不发生。
        ViewModel.UpdateHeroBlur();

        // 同一件事的另一头：这个滚动视图变高变矮，正是因为它上面那行面包屑出现或收起，也就是背景那一层该往上
        // 顶多少变了的那一刻。见 LiftBackdrop。
        LiftBackdrop();
        // 这一趟布局把字挪了位置，采样点跟着换；当场先按量到的位置画一遍，再把同一次重画排到布局收尾之后 ——
        // 头图那一格的高经常在下一拍才定下来，只画这一次会留下一帧按旧位置算出来的字色。
        PaintReadingColors();
        QueueReadingColors();
    }

    /// <summary>
    /// 把背景那一层顶到窗口的上沿 —— 「跟主页一样，占满标题栏」。
    /// <para>
    /// 这一页坐在外壳的工作区里，头上压着两样东西：40 高的标题栏（外壳给内容区留的那道内边距），和面包屑那一
    /// 行。要让图画到窗口的最上面，就得把那一层往回挪这两样加起来那么多；而「加起来是多少」只有布好的版面知道
    /// （面包屑那行时有时无，行高还跟着主题的字号走），所以这里量出来再写回去，不写死一个数。
    /// </para>
    /// <para>
    /// 挪之前先比一比，一样就不写：改边距会再引一次布局，而这个方法自己就挂在布局的事件上 —— 不比就是一个自己
    /// 喂自己的循环。
    /// </para>
    /// </summary>
    private void LiftBackdrop()
    {
        if (XamlRoot?.Content is not UIElement root) return;

        var lift = TransformToVisual(root).TransformPoint(new Point(0, 0)).Y;

        // 纸面上沿那条线用的是同一个数（阈值窗口高减这一截），所以赶在提前返回之前同步 —— 面包屑显隐、换主题
        // 都会挪它，而那些时候边距未必变。见 SyncPaperLine。
        SyncPaperLine();

        // 尾部的第三道上限（背景画面的下沿）折进滚动内容的坐标用的也是这一截（DetailViewModel.TailMinHeight），
        // 同样赶在提前返回之前写。
        ViewModel.HeaderLift = Math.Max(0, lift);

        // 背景那一层（有图那一档）顶到窗口上沿。商店档不使用这一层 —— 底是外壳那块画布，它本来就铺满整个窗口，
        // 不需要谁再往回挪（2026-11-12 起这一页不再有页面的局部材质，从前这里还同步挪过一次 PlainBackdrop）。
        if (Math.Abs(Backdrop.Margin.Top + lift) < 0.5) return;

        Backdrop.Margin = new Thickness(0, -lift, 0, 0);

        // 洗的那一层盖的就是让开的这一条 —— 同一个数，量到了一起写。见 PaintWash。
        TitleWash.Height = Math.Max(0, lift);
        PaintWash(force: true);
    }

    /// <summary>滚到哪儿了 —— 标题栏先接图上的黑底，再跟随正文纸面。</summary>
    private void OnBodyViewChanged(ScrollView sender, object args)
    {
        // 阅读色只跟主题、系统对比度和新建出来的卡片有关，跟滚到哪儿无关：滚动这一路只做真正随偏移变的
        // 三件事。卡片建出来时由 ShelfStrip.ReadingChanged 排一次（见 QueueReadingColors），不靠这里补。
        ScrollStoreTrailer();
        UpdateStickyHeader();
        PaintWash();
    }

    /// <summary>
    /// 把标题栏那一条画成当前正从它下面经过的那一层。
    /// <para>
    /// 图上的标题栏、片名和说明区共用 HeroTail 的画刷。BodySheet 的上沿滚进标题栏时，用一支硬边渐变按真实
    /// 位置把黑色和纸色各画一半，完全盖住之后才直接复用纸面画刷。
    /// </para>
    /// <para>
    /// 真正纸面的位置不能再由固定的 460 推断：音轨会显隐，简介会折行和展开。<see cref="PaperOffset"/> 每次都
    /// 取布局后的实际高度，<see cref="OnHeroTailSizeChanged"/> 则保证高度变化但滚动位置没变时也会重画。
    /// </para>
    /// </summary>
    /// <param name="force">
    /// 换主题、换条目、量完高度之后要重画一遍 —— 那几处滚动位置没动，可是颜色或高度动了。
    /// </param>
    private void PaintWash(bool force = false)
    {
        ApplyWash(Body.VerticalOffset, force);
    }

    /// <summary>真正主题纸面在滚动内容里的纵坐标：头图带子加上黑色尾部的实测高度。</summary>
    private double PaperOffset() => BandHeight + HeroTail.ActualHeight;

    /// <summary>
    /// <see cref="PaintWash"/> 的后半截。只有滚过 <see cref="PaperOffset"/>，正文纸面才开始接管标题栏。
    /// </summary>
    private void ApplyWash(double offset, bool force)
    {
        var artwork = ViewModel.BackdropShown;

        // 沉浸档（开关开启、宽窗、电影/剧/季、有背景图）：正文那张纸整块让开，任何时候都没有纸面往标题栏上盖 ——
        // 整条一直是尾部那道半透明黑上的浅墨。纸面接管的三个阶段（3、4 和那道硬边渐变）在这一档都不存在。
        if (ViewModel.Showcase)
        {
            _paperCover = 0;
            _paintPhase = 2;
            SyncTitleInk(0);
            TitleWash.Background = HeroTail.Background;
            return;
        }

        var paperTop = PaperOffset();
        var paperCover = artwork
            ? DetailHero.PaperCover(offset, paperTop, TitleWash.ActualHeight)
            : 0;
        var phase = !artwork ? 0
            : paperCover >= 1 ? 4
            : paperCover > 0 ? 3
            : 2;

        // 一滚就会来一次；纸面覆盖按 255 档去重，跨阶段则无条件换画刷。
        if (!force && phase == _paintPhase
            && Math.Abs(paperCover - _paperCover) * 255 < 1)
            return;

        _paperCover = paperCover;
        _paintPhase = phase;
        SyncTitleInk(paperCover);

        if (!artwork)
        {
            TitleWash.Background = null;
            return;
        }

        if (HeroTail.Background is not SolidColorBrush { Color: var tail }
            || BodyPaper.Background is not SolidColorBrush { Color: var sheet })
            return;

        if (phase == 4)
        {
            TitleWash.Background = BodyPaper.Background;
            return;
        }

        if (phase == 3)
        {
            UsePaperBrush(paperCover, tail, sheet);
            return;
        }

        TitleWash.Background = HeroTail.Background;
    }

    /// <summary>纸面上沿滚进标题栏时，按它的真实位置画一道黑色到主题纸色的硬边。</summary>
    private void UsePaperBrush(double cover, Color tail, Color sheet)
    {
        if (TitleWash.Background != _paperBrush)
        {
            _paperBrush.GradientStops.Clear();
            _paperBrush.GradientStops.Add(new GradientStop { Offset = 0 });
            _paperBrush.GradientStops.Add(new GradientStop { Offset = 1 });
            _paperBrush.GradientStops.Add(new GradientStop { Offset = 1 });
            _paperBrush.GradientStops.Add(new GradientStop { Offset = 1 });
            TitleWash.Background = _paperBrush;
        }

        var edge = 1 - cover;
        _paperBrush.GradientStops[0].Color = tail;
        _paperBrush.GradientStops[1].Color = tail;
        _paperBrush.GradientStops[1].Offset = edge;
        _paperBrush.GradientStops[2].Color = sheet;
        _paperBrush.GradientStops[2].Offset = edge;
        _paperBrush.GradientStops[3].Color = sheet;
    }

    /// <summary>
    /// 标题栏那一条上的字用哪套墨。两件事一起决定：这一页头上有没有那张剧照，以及真正纸面已经覆盖标题栏多少
    /// （<see cref="DetailHero.WashedOver"/>）—— 黑色 HeroTail 上仍用白墨，浅色主题纸面盖上来之后才换回主题墨。
    /// <para>
    /// 洗过之后报的是 <see cref="TitleStrip.PagePainted"/>，不是「没有图」那一档：墨要跟着回到主题那支，可
    /// 面包屑那一行仍旧不能自己上底色 —— 这一条的底是这一页洗出来的，外壳再涂一层页面底色，它就比正文亮出
    /// 四五级，「变的和下方背景一样」那一条上会重新出一道横缝，横缝就在面包屑那一行的上沿。
    /// </para>
    /// </summary>
    private void SyncTitleInk(double paperCover)
    {
        _washedInk = DetailHero.WashedOver(paperCover, _washedInk);

        _actions?.SetTitleStrip(PlainMode ? TitleStrip.PagePainted : !ViewModel.BackdropShown
            ? TitleStrip.Plain
            : _washedInk ? TitleStrip.PagePainted : TitleStrip.OnScrim);
    }

    /// <summary>
    /// 已看／收藏按下时先弹一下图标。宽版式与紧凑版式各一对，脉冲只落在图标那一小块上 ——
    /// 已看那颗里还有「已看／未看」的文字，连字一起放大会像按错了键。
    /// </summary>
    private void OnColumnWatchedPulse(object sender, RoutedEventArgs e) => GlyphPulse.Play(ColumnWatchedGlyphs);
    private void OnColumnFavoritePulse(object sender, RoutedEventArgs e) => GlyphPulse.Play(ColumnFavoriteGlyphs);
    private void OnCompactWatchedPulse(object sender, RoutedEventArgs e) => GlyphPulse.Play(CompactWatchedGlyphs);
    private void OnCompactFavoritePulse(object sender, RoutedEventArgs e) => GlyphPulse.Play(CompactFavoriteGlyphs);

    /// <summary>
    /// The menu is a view concern: its anchor is a laid-out control and its entries are WinUI flyout
    /// elements. The view model only supplies the currently loaded domain item and the sibling episodes
    /// needed by the shared command builder.
    /// <para>
    /// 锚点是<em>按下来的那一颗</em>，不是写死的某一名字：宽版式和紧凑版式各有一颗更多键（<c>ColumnMoreButton</c>、
    /// <c>CompactMoreButton</c>），菜单都要开在按下的那颗边上 —— 菜单挂错了锚，弹出来的位置就漂到另一套版式
    /// 那一头去。
    /// </para>
    /// <para>
    /// 2026-11-14 用户令「把从头开始按钮折叠进更多按钮」：有断点时在「继续播放」下面多一行「从头开始」，
    /// 动作仍是这一页的 <see cref="ViewModels.DetailViewModel.RestartCommand"/> —— 起点、媒体源、音轨和字幕
    /// 都取这一页当前的选择。没有断点时不递这一行，菜单和从前一样。
    /// </para>
    /// <para>
    /// 2026-11-19 用户令「把沉浸模式中的预告片按钮收进更多按钮中」：同一套做法，操作排上那颗「预告片」不再
    /// 单独占一位，改在「从头开始」下面排一行；按下它仍走 <see cref="ShowTrailersAsync"/>，锚点跟着这一颗
    /// 「更多」走 —— 那颗预告片键已经不在屏上了，菜单只能挂在按下来的这一颗旁边。没有预告资源或处于商店
    /// 模式时（<see cref="ViewModels.DetailViewModel.TrailerButtonVisibility"/> 收起）连这一行也不出现。
    /// </para>
    /// </summary>
    private void OnMoreClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button anchor) return;
        if (ViewModel.IsLocal)
        {
            ShowLocalMore(anchor);
            return;
        }
        if (_session is not { } session
            || _actions is not { } actions
            || _images is not { } images
            || ViewModel.CurrentItem is not { } item)
            return;

        ViewModel.EnsureCurrentEpisodeCard();
        var card = new CardItem(item, images, CardSize.PosterWidth) { AllowResumeRemoval = false };
        _moreMenu?.Hide();
        var menu = ItemCommands.Show(
            session,
            actions,
            anchor,
            card,
            position: null,
            siblings: ViewModel.Episodes,
            changed: ViewModel.CaptureReload(),
            removed: ViewModel.CaptureRemoval(),
            presenterStyle: (Style)Application.Current.Resources["EgDetailMenuPresenterStyle"],
            restart: ViewModel.RestartVisibility == Visibility.Visible
                ? () => ViewModel.RestartCommand.Execute(null) : null,
            // 点「预告片」这一行时先把这一张收掉，再在「更多」那颗键上开预告片自己的菜单；排到下一拍是为了
            // 不在一张浮层正在收的时候去开另一张。真正能不能开仍由 ShowTrailersAsync 自己核对。
            trailer: ViewModel.TrailerButtonVisibility == Visibility.Visible
                ? () => DispatcherQueue.TryEnqueue(() => _ = ShowTrailersAsync(anchor)) : null);
        _moreMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_moreMenu, menu)) _moreMenu = null;
        };
    }

    /// <summary>
    /// An item in any of the four sections — 单集, 全部剧季, 更多类似 and 演职人员. One handler because the
    /// question a click asks is the same everywhere on this page: open the thing that was clicked, which the
    /// shell answers. Two shapes of content because 单集 is a list of rows and the other three are strips of
    /// cards; what may happen *beside* a click still differs — a person gets no context menu and no hover
    /// strip — and that difference is in the markup, where it is visible.
    /// </summary>
    private void OnCardClicked(object sender, RoutedEventArgs e)
    {
        var content = (sender as Button)?.Content;
        var card = content switch
        {
            PosterCard { Card: { } poster } => poster,
            EpisodeRow { Card: { } row } => row,
            _ => null
        };

        if (card is not null)
        {
            NavigationTiming.Click(card.Item.Type == EmbyItemType.Person ? "person-card" : "card");
            if (card.Item.Type == EmbyItemType.Person)
                PersonTransition.Navigate(this, content as PosterCard, () => ViewModel.OpenCard(card));
            else
                CardDetailTransition.Navigate(this, content as PosterCard, () => ViewModel.OpenCard(card));
        }
    }

    /// <summary>本机条目的「更多」：只放本机做得到的事 —— 从头播放、打开所在文件夹、重新识别补全。</summary>
    private void ShowLocalMore(Button anchor)
    {
        _moreMenu?.Hide();
        var menu = new MenuFlyout { AreOpenCloseAnimationsEnabled = false };
        if (ViewModel.PlayTarget is not null)
        {
            var restart = new MenuFlyoutItem { Text = "从头播放" };
            restart.Click += (_, _) => ViewModel.RestartCommand.Execute(null);
            menu.Items.Add(restart);
        }
        var folder = new MenuFlyoutItem { Text = "打开所在文件夹" };
        folder.Click += (_, _) =>
        {
            var path = Path.GetDirectoryName(ViewModel.PlayTarget?.Path ?? "");
            if (path is { Length: > 0 } && Directory.Exists(path)) _launcher?.OpenFolder(path);
            else _actions?.Notify("文件夹已不存在，请刷新本地媒体库。", InfoBarSeverity.Warning);
        };
        menu.Items.Add(folder);

        var refresh = new MenuFlyoutItem { Text = "重新识别并补全元数据" };
        refresh.Click += (_, _) => _ = RetryLocalMetadataAsync();
        menu.Items.Add(refresh);

        _moreMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_moreMenu, menu)) _moreMenu = null;
        };
        menu.ShowAt(anchor);
    }

    private async Task RetryLocalMetadataAsync()
    {
        if (_request?.Services.GetService(typeof(LocalLibraryCoordinator)) is not LocalLibraryCoordinator coordinator) return;
        var libraryId = ViewModel.LocalLibraryId;
        if (libraryId.Length == 0) return;
        await coordinator.RetryIncompleteAsync(libraryId);
        _actions?.Notify("已开始重新识别并补全本机元数据。");
    }

    private void OnCardContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        // 本机卡片的动作由本机媒体库负责，不能借当前服务器的会话执行。
        if (ViewModel.IsLocal) { args.Handled = true; return; }
        var card = sender switch
        {
            PosterCard { Card: { } poster } => poster,
            EpisodeRow { Card: { } row } => row,
            ContentControl { Content: PosterCard { Card: { } poster } } => poster,
            ContentControl { Content: EpisodeRow { Card: { } row } } => row,
            FrameworkElement { DataContext: CardItem bound } => bound,
            _ => null
        };
        if (card is null) return;
        ItemCommands.Handle(_session, _actions, sender, args, ViewModel.Episodes, ViewModel.CaptureCardReload(card.Item), ViewModel.CaptureRemoval(),
            presenterStyle: (Style)Application.Current.Resources["EgDetailMenuPresenterStyle"]);
    }

    private void OnCardActionRequested(object? sender, CardActionEventArgs args)
    {
        var card = sender switch { PosterCard { Card: { } poster } => poster, EpisodeRow { Card: { } row } => row, _ => null };
        if (card is null) return;
        var source = args.Action == CardAction.Details ? sender as PosterCard : null;
        PreviewHeadingTransition.Prepare(Frame, source);
        CardDetailTransition.Navigate(this, source, () =>
            ItemCommands.Handle(_session, _actions, sender, args, ViewModel.Episodes, ViewModel.CaptureCardReload(card.Item), ViewModel.CaptureRemoval(),
                presenterStyle: (Style)Application.Current.Resources["EgDetailMenuPresenterStyle"]));
    }

    /// <summary>
    /// 集带翻到另一季：把季锚点换成左沿那一集所属的季。加载还没报完之前不接 —— 那时带子正被
    /// <c>FocusIndex</c> 往这一页该在的位置上摆，中途的偏移不代表读者翻到了哪儿。
    /// </summary>
    private void OnEpisodeStripLeadingChanged(int index)
    {
        if (!ViewModel.IsReady || ViewModel.Busy) return;

        var episodes = ViewModel.ShownEpisodes;
        if ((uint)index < (uint)episodes.Count) ViewModel.FollowEpisode(episodes[index]);
    }

    /// <summary>
    /// 换季锚点并把集带对到那一季的第一张卡：视图模型换锚点、改标题，这里负责滚动。索引 0 也要走
    /// <see cref="ShelfStrip.JumpTo"/> —— <c>FocusIndex</c> 的 0 表示「别动」，换季回到第一季时正需要它动。
    /// <para>
    /// 集列表牌子上的季菜单 2026-11-08 已按用户令退役（见 DetailPage.xaml 那一带的注释），屏上没有入口；
    /// 这一步留着，是自检与探针驱动的入口，核对换季只改锚点与集带位置、不重读、不动播放落点。
    /// </para>
    /// </summary>
    internal void SelectEpisodeSeason(EmbyItem season)
    {
        var index = ViewModel.SelectEpisodeSeason(season);
        if (index >= 0) EpisodeStrip.JumpTo(index);
    }
}
