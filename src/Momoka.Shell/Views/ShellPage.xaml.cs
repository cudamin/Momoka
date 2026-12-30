using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;
using Momoka.Updates;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>One entry in the header trail. <c>ToString</c> is what <c>BreadcrumbBar</c> renders.</summary>
public sealed record Crumb(string Label, string Tag)
{
    public override string ToString() => Label;
}

/// <summary>
/// The root of the XAML island: sign-in, navigation, header, and the frame pages are shown in.
/// <para>
/// It owns routing and the session's lifecycle, but no browsing data: pages ask it to navigate, and it
/// never reaches into a page. That is the same split <c>IShell</c> drew in the WinForms shell, kept
/// deliberately so the page-by-page port can move one view at a time.
/// </para>
/// </summary>
public sealed partial class ShellPage : UserControl, IShellActions
{
    private const string Category = "外壳";
    private const int BrowsePageCacheSize = 2;
    private const string DefaultAppTitle = "Momoka";

    public FavoritesViewModel Favorites { get; } = new();

    /// <summary>
    /// The three tags that no longer name a page in this frame, and the settings-window category each of
    /// them opens on. 需求 2 是「诊断和服务器移动到设置里」 and 需求 1 makes 设置 a window of its own, so all
    /// three end up in the same place. The empty string means 「whichever card comes first」, which is what
    /// the title bar's gear asks for.
    /// </summary>
    private static readonly Dictionary<string, string> Hosted = new(StringComparer.Ordinal)
    {
        ["servers"] = "服务器",
        ["diagnostics"] = "诊断",
        ["settings"] = ""
    };

    private readonly ObservableCollection<Crumb> _trail = [];

    /// <summary>
    /// The crumbs 返回 has walked off the end of the trail, newest last — the trail's other half, kept for
    /// 前进 to put back. The frame remembers the pages by itself; nothing remembers what they were called.
    /// <para>
    /// Only <see cref="GoBack"/> ever adds to this. A breadcrumb jump and any fresh navigation drop it,
    /// which is also what the frame does to its own forward stack, so the two cannot disagree about how far
    /// forward there is to go.
    /// </para>
    /// </summary>
    private readonly List<Crumb[]> _backTrails = [];
    private readonly List<Crumb[]> _forwardTrails = [];
    private readonly LoadGeneration _identityLoads = new();
    private int _sourceOperations;
    private bool _pendingSourcesChange;
    private string _displayedSources = "";
    private bool _librariesFailed;

    /// <summary>Library tag to the request that opens it, filled from the server's own view list.</summary>
    private readonly Dictionary<string, LibraryRequest> _libraries = new(StringComparer.Ordinal);

    /// <summary>
    /// The same libraries as the items the server described them with, in the order it listed them.
    /// Kept because <see cref="LibraryRequest"/> carries only an id and a title, and the home page's
    /// 媒体库 row needs the artwork tags — reading the view list a second time for that would be a
    /// second round trip for something already in hand.
    /// </summary>
    private readonly List<EmbyItem> _libraryViews = [];

    /// <summary>Dismisses the toast on its own. One timer, restarted, so two toasts cannot race.</summary>
    private readonly DispatcherTimer _toast = new();

    /// <summary>提示条的进出动效与停留：到点或点关闭钮先淡出再关，指针/焦点停在上面不倒计时。</summary>
    private readonly ToastPresence _toastPresence;
    private AppRelease? _pendingUpdate;

    /// <summary>
    /// The container, because handing each destination what it needs is this class's job: nine of the
    /// requests below are built here, and every page resolves its own services out of the provider they
    /// carry. Nullable rather than <c>= null!</c> for the reason the other pages give — the shell's XAML
    /// constructs this and <see cref="Attach"/> arrives afterwards.
    /// </summary>
    private IServiceProvider? _services;

    /// <summary>
    /// The three services routing itself asks something of: who is signed in, which server and account were
    /// last used, and — once, in the background — what version the server is. Resolved in
    /// <see cref="Attach"/> alongside the container, so any one of them says whether that has run.
    /// </summary>
    private EmbySession? _session;
    private ISettingsService? _settings;
    private readonly ServersViewModel _accountMode = new();
    private readonly LoadGeneration _aggregateLoads = new();
    private bool _seedingAccountMode;
    private IServerCapabilities? _capabilities;

    private Windowing.HostWindow? _window;
    private string? _current;

    /// <summary>
    /// 设置 as its own window (需求 1：「点击后弹出设置窗口」), built the first time the gear is pressed and
    /// then kept. Nullable because it may never exist: creating a second XAML window can fail, and the
    /// fallback is the settings page in this frame, which is where it used to live anyway.
    /// </summary>
    private SettingsWindow? _settingsWindow;

    /// <summary>
    /// 三个资源搜索入口共享当前窗口内的搜索弹层，关闭时取消请求并恢复底页输入。
    /// </summary>
    internal MoviePilotSearchDialog SearchDialog => MoviePilotSearch;

    /// <summary>
    /// 标题栏的静止前景。悬停采用强调色，按钮的背景始终透明。
    /// <para>
    /// 自己立一支画刷而不是把 <c>EgTextBrush</c> 直接塞到键上：这里要换的不是颜色跟着主题走，而是同一颗
    /// 按钮在两种底上换两种墨（页面的底色 vs 剧照顶上那层暗罩）。而字典里的键换一支新画刷是不会重画的 ——
    /// 已经解析过的引用认的是对象，不是键。所以键上永远是这一个对象，改的是它的 <c>Color</c>。
    /// </para>
    /// <para>
    /// **2026-10-13 晚起停用态也用这一支**（用户：「上方标题要和下面颜色一样」，指的是侧栏顶上那一排
    /// ≡／后退／前进）。原来停用走一支淡墨（<c>EgTextDim</c>／<c>EgOnScrimDim</c>），于是「哪儿也走不动」
    /// 时那两支箭头比旁边的 ≡、比栏里的条目都暗一截。停用这件事现在只剩两条线索：按下去没有反应，悬停也
    /// 不放大（<see cref="OnTitlePointerEntered"/> 那道 <c>IsEnabled</c> 门）—— 代价是没有了「一眼看出走不动」
    /// 的那一笔，用户确认过。
    /// </para>
    /// </summary>
    private readonly SolidColorBrush _titleInk = new();

    /// <summary>标题按钮的悬停与按下前景；高对比度下配合高亮底板使用 HighlightText。</summary>
    private readonly SolidColorBrush _titleInkHover = new();

    /// <summary>标题按钮禁用态前景：平底使用 EgTextFaintBrush，暗罩压图使用淡白，高对比度跟随 GrayText。</summary>
    private readonly SolidColorBrush _titleInkDisabled = new();

    /// <summary>标题按钮与账号按钮的悬停/按下半透明圆角底板；高对比度切到系统 Highlight。</summary>
    private readonly SolidColorBrush _titleOverlayHover = new();

    /// <inheritdoc cref="_titleOverlayHover"/>
    private readonly SolidColorBrush _titleOverlayPressed = new();

    private bool _accountPointerOver;
    private bool _accountPointerPressed;

    /// <summary>
    /// 账号那一组（账号 + 设置）的墨。和 <see cref="_titleInk"/> 分开两支：它 2026-10-13 起在侧边栏模式里
    /// 挪到左下角、压在栏的底色上，那时它不跟剧照走 —— 拿剧照顶上那支浅墨去画栏里的字，在一套浅色主题下
    /// 就是白字压白底。<see cref="_titleInk"/> 那两支还给标题栏那一排按键用，所以不能共用。
    /// </summary>
    private readonly SolidColorBrush _accountInk = new();

    /// <inheritdoc cref="_accountInk"/>
    private readonly SolidColorBrush _accountInkDim = new();

    /// <summary>
    /// 面包屑那一行的墨。和 <see cref="_titleInk"/> 是同一件事 —— 同一格字在两种底上换两种墨 —— 判断不同：
    /// 那一排按键要等侧边栏收成窄条才压到图上，这一行在工作区里，图铺过来它就在图上了。
    /// <para>
    /// 对象立在 XAML 里（<c>TrailBar.Resources</c> 的 <c>EgTrailInkBrush</c>），这里只是拿来改颜色：格子里
    /// 那个 TextBlock 在解析模板时就绑到了它，此刻再 new 一支塞进字典已经晚了，绑上去的还是原来那个。
    /// </para>
    /// </summary>
    private readonly SolidColorBrush _trailInk;

    /// <summary>标题栏那一条底下是什么，见 <see cref="SetTitleStrip"/>。</summary>
    private TitleStrip _titleStrip;

    /// <summary>
    /// 上一次报给窗口的标题栏穿透矩形（这一排、正中搜索框、账号那一块）。窗口那一头只认最近一份，
    /// 所以坐标没变就不必再说一遍 —— 见 <see cref="ReportTitleBarHoles"/>。
    /// </summary>
    private (double X, double Y, double Width, double Height)?[] _titleHoles = [];

    /// <summary>The gesture that owns the navigation in flight; only set when stage timing is enabled.</summary>
    private NavigationTimingRun? _navigationRun;
    private readonly BrowsePresentation _browsePresentation;

    private bool CanHandleBrowsingShortcuts => IsEnabled && !_closing && !Starting
        && _services is not null && _settings is not null && _session?.IsSignedIn == true
        && !SignInVisible && Player.Visibility != Visibility.Visible && !MoviePilotSearch.IsOpen
        && (_musicPageOpen || Chrome.Visibility == Visibility.Visible && ContentHost.Visibility == Visibility.Visible);

    private bool CanExecuteBrowseShortcut(string action) => BrowseCommand(action) is not null;
    private Action? BrowseCommand(string action) => action switch
    {
        "browse-shortcuts" => OpenBrowseShortcutGuide,
        _ when _musicPageOpen => null,
        ShortcutCatalog.BrowseSearch => OpenSearch,
        ShortcutCatalog.BrowseSettings => () => ShowSettings(),
        "browse-home" when HomeButton.IsEnabled => ReturnHome,
        "browse-music" when _musicBarShown && _music?.Visible == true => OpenMusicPage,
        _ => BrowseShortcutInput.PageCommand(ContentFrame.Content, action)
    };

    public ShellPage()
    {
        InitializeComponent();
        MoviePilotSearch.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => SyncMoviePilotSearchModal());
        MoviePilotSearch.Closed += (_, _) => _moviePilotSubtitleLookup?.Cancel();
        InitializeSidebar();
        ContentFrame.CacheSize = BrowsePageCacheSize;
        _browsePresentation = new BrowsePresentation(ContentFrame);

        ContentFrame.Navigating += (_, args) =>
        {
            CloseMoviePilotSearch();
            var returning = args.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.Back
                && ContentFrame.Content is DetailPage detail && CardDetailTransition.BeginReturn(detail);
            var detailConnected = returning || CardDetailTransition.IsPrepared(ContentFrame, args.Parameter);
            var personConnected = PersonTransition.IsPrepared(ContentFrame, (args.Parameter as PersonRequest)?.Person);
            var moviePilotConnected = MoviePilotPosterTransition.IsPrepared(ContentFrame, args.Parameter);
            var connected = detailConnected || personConnected || moviePilotConnected;
            if (!detailConnected) CardDetailTransition.Cancel(ContentFrame);
            if (!personConnected) PersonTransition.Cancel(ContentFrame);
            if (!moviePilotConnected) MoviePilotPosterTransition.Cancel(ContentFrame);
            var sidebarLibrary = args.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.New
                && _sidebarLibraryNavigation is not null && ReferenceEquals(args.Parameter, _sidebarLibraryNavigation);
            _browsePresentation.Begin(connected ? BrowseMotion.ConnectedPending
                : HomeMotion.AnimationsEnabled ? BrowseMotion.Fade : BrowseMotion.None, prioritizeFirstFrame: sidebarLibrary,
                navigationMode: args.NavigationMode);
            BeginNavigation(args.SourcePageType);
        };
        ContentFrame.Navigated += (_, _) =>
        {
            _browsePresentation.Attach();
            CardDetailTransition.CompleteReturn(ContentFrame);
            CompleteNavigation();
            // Frame.Navigated 早于页面 OnNavigatedTo；等该页接完依赖后再转交标题输入。
            var navigatedPage = ContentFrame.Content;
            if (navigatedPage is MoviePilotCalendarPage calendar) calendar.ShortcutSettings = _settings;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(ContentFrame.Content, navigatedPage)) SyncTitleSearch();
            });
        };
        ContentFrame.NavigationStopped += (_, _) =>
        {
            MoviePilotPosterTransition.Cancel(ContentFrame);
            CardDetailTransition.Cancel(ContentFrame);
            PersonTransition.Cancel(ContentFrame);
            _browsePresentation.Stop();
        };
        ContentFrame.NavigationFailed += (_, args) =>
        {
            MoviePilotPosterTransition.Cancel(ContentFrame);
            args.Handled = true;
            Log.Warn(Category, "页面导航失败，保留当前页面", args.Exception);
            CardDetailTransition.Cancel(ContentFrame);
            PersonTransition.Cancel(ContentFrame);
            _browsePresentation.Stop();
        };

        // 深浅跟着当前主题走。登记之后换主题会连带把这棵树翻过去 —— 框架自己那些没被调色板覆盖的刷子
        // 只认 ElementTheme，不登记的话浅色主题下就是「白面配深色控件」。
        ThemeHost.Register(this);
        // 音乐页的标题栏仍用深色。搜索框底色跟随应用，原生占位文字和图标也要跟随。
        ThemeHost.Register(TitleSearchBox);

        PaintTitleActions();
        WireTitleFeedback();
        // 标题搜索框的两种用户到访：指针按下（内层 TextBox 会先把事件标掉），以及 Tab 把焦点送进来。
        TitleSearchBox.AddHandler(PointerPressedEvent,
            new PointerEventHandler(OnTitleSearchPointerPressed), handledEventsToo: true);
        _ = new BrowseShortcutInput(this, () => _settings?.Settings.Shortcuts.Bindings,
            () => _musicPageOpen ? MusicPlayer : ContentFrame.Content, () => CanHandleBrowsingShortcuts, BrowseCommand);
        PreviewKeyDown += OnShellPreviewKeyDown;

        // 面包屑那一行的墨：字是我们那个格子自己画的（模板里绑的就是这一支画刷），中间那个人字尖归框架的
        // 模板画、认的是它自己那个键 —— 把同一支挂到那个键上，之后改一次颜色，字和尖一起跟着走。
        _trailInk = (SolidColorBrush)TrailBar.Resources["EgTrailInkBrush"];
        TrailBar.Resources["BreadcrumbBarNormalForegroundBrush"] = _trailInk;

        // 标题栏那一排、账号那一块的墨算一遍。**这一句从前叫 SyncPane**，那里面还带着侧边栏收放要跟着走的三
        // 样东西；栏删掉之后只剩墨这一件，而它和「初值不发事件」那件事无关了 —— 缩进现在是标记里一个常数。
        PaintTitleInk();

        // 换主题时那几支墨要跟着改。这里跟 PaintTitleActions 不一样，没法靠共用对象自动跟着走 —— 那几支
        // 是这一页自己的画刷，压在剧照上时故意不跟主题走，所以只能收到通知后再算一遍。
        // 全局主题事件不能一直持有离树的外壳。重新加载时也补上离树期间的主题变化。
        void OnTitleThemeChanged(Momoka.Theming.UiTheme _) => PaintTitleInk();
        Loaded += (_, _) =>
        {
            ThemeHost.Changed -= OnTitleThemeChanged;
            ThemeHost.Changed += OnTitleThemeChanged;
            PaintTitleInk();
        };
        Unloaded += (_, _) => ThemeHost.Changed -= OnTitleThemeChanged;
        ActualThemeChanged += (_, _) => PaintTitleInk();

        Trail.ItemsSource = _trail;

        // 鼠标上那两颗侧键。从前它们由 NavigationView 认（连 Alt+← 一起，走 BackRequested）；栏删掉之后
        // 两支快捷键都挂在外壳自己的加速器上，而鼠标侧键没有加速器可挂，只能自己听。
        // handledEventsToo，因为卡片、列表、滚动视图都会把 PointerPressed 标成已处理 —— 不加这一句，只有
        // 点在空白处才退得回去。
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), handledEventsToo: true);

        // The window has to be told which rectangles of its title bar the shell's buttons occupy, and the
        // answers move with the strip's layout: the theme's font, the scale factor, the account name's
        // own width. Measured whenever either changes rather than worked out once here.
        TitleActions.SizeChanged += (_, _) => ReportTitleBarHoles();
        AppTitleLabel.SizeChanged += (_, _) => ReportTitleBarHoles();
        AccountButton.SizeChanged += (_, _) => ReportTitleBarHoles();

        // 菜单每次打开前重读一遍：在设置里拨了聚合模式之后，按钮上的身份没变，但两张子菜单的叫法
        // 与在线标记要跟着变；登录了另一个账号时来源也可能已经换过。只在浏览态且已登录时重读，
        // 登录卡上那几张菜单本来一个都不通。
        AccountMenu.Opening += (_, _) =>
        {
            if (_session?.IsSignedIn == true && !SignInVisible) FillSwitchMenus();
        };
        AggregateModeItem.Loaded += (_, _) => EnsureAccountToggleOffState();

        _toastPresence = ToastBar.Attach(Toast, _toast);
        _toastPresence.ShownChanged += () => NoticeChanged?.Invoke();
        Toast.Closed += (_, _) =>
        {
            if (_pendingUpdate is not null) DispatcherQueue.TryEnqueue(ShowPendingUpdate);
        };
        // 点关闭钮时先淡出，关闭动画时 Hide 当场落定。焦点在关闭钮上时也允许按提示快捷键。
        Toast.PreviewKeyDown += Player.OnPreviewShortcut;
        Toast.PreviewKeyUp += Player.OnPreviewShortcutKeyUp;
    }

    /// <summary>
    /// 鼠标上那两颗侧键：后退、前进。<see cref="PointerUpdateKind"/> 而不是
    /// <c>IsXButton1Pressed</c> —— 后者在按住不放的每一次移动上都是 true，那就是按一下退好几页。
    /// </summary>
    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Starting) { e.Handled = true; return; }
        switch (e.GetCurrentPoint(this).Properties.PointerUpdateKind)
        {
            case PointerUpdateKind.XButton1Pressed:
                NavigationTiming.Click("back-button");
                GoBack();
                break;
            case PointerUpdateKind.XButton2Pressed:
                NavigationTiming.Click("forward-button");
                GoForward();
                break;
        }
    }

    /// <summary>标题按钮静止/禁用底板保持透明，悬停和按下叠半透明圆角底板；原生焦点框仍由 Button 保留。</summary>
    private void PaintTitleActions()
    {
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in new[]
        {
            "ButtonBackground", "ButtonBackgroundDisabled",
            "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ButtonBorderBrushDisabled"
        })
        {
            Chrome.Resources[key] = transparent;
            // 账号那一组现在是 Root 的孩子（见 AccountCluster）：它不在 Chrome 的树下，状态资源要在
            // 它自己这一层同步写入，否则它一悬停就铺出一块默认灰底，和旁边那几颗不一样。
            AccountCluster.Resources[key] = transparent;
        }

        Chrome.Resources["ButtonBackgroundPointerOver"] = _titleOverlayHover;
        Chrome.Resources["ButtonBackgroundPressed"] = _titleOverlayPressed;
        AccountCluster.Resources["ButtonBackgroundPointerOver"] = _titleOverlayHover;
        AccountCluster.Resources["ButtonBackgroundPressed"] = _titleOverlayPressed;
    }

    /// <summary>只缩放按钮内容，点击范围和非客户区穿透矩形始终保持布局尺寸。</summary>
    private void WireTitleFeedback()
    {
        foreach (var button in new[] { NavToggleButton, HomeButton, FavoritesButton, SettingsButton, SearchButton, BackButton, ForwardButton, AccountButton })
        {
            button.PointerEntered += OnTitlePointerEntered;
            button.PointerExited += OnTitlePointerExited;
            button.AddHandler(PointerPressedEvent, new PointerEventHandler(OnTitlePointerPressed), true);
            button.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnTitlePointerReleased), true);
            button.PointerCaptureLost += OnTitlePointerReleased;
            button.PointerCanceled += OnTitlePointerCanceled;
            button.KeyDown += OnTitleKeyDown;
            button.KeyUp += OnTitleKeyUp;
            button.IsEnabledChanged += (_, _) =>
            {
                if (!button.IsEnabled)
                {
                    ScaleTitleButton(button, 1, animate: false);
                    if (ReferenceEquals(button, AccountButton)) SetAccountState(over: false, pressed: false);
                }
            };
            button.Unloaded += (_, _) =>
            {
                ScaleTitleButton(button, 1, animate: false);
                if (ReferenceEquals(button, AccountButton)) SetAccountState(over: false, pressed: false);
            };
        }
    }

    private void OnTitlePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button { IsEnabled: true } button)
        {
            ScaleTitleButton(button, 1.08f);
            if (ReferenceEquals(button, AccountButton)) SetAccountState(over: true, pressed: _accountPointerPressed);
        }
    }

    private void OnTitlePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button button && !InsideTitleButton(button, e))
        {
            ScaleTitleButton(button, 1);
            if (ReferenceEquals(button, AccountButton)) SetAccountState(over: false, pressed: false);
        }
    }

    private void OnTitlePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button { IsEnabled: true } button)
        {
            ScaleTitleButton(button, 0.9f);
            if (ReferenceEquals(button, AccountButton)) SetAccountState(over: true, pressed: true);
        }
    }

    private void OnTitlePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var hover = button.IsEnabled
            && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            && InsideTitleButton(button, e);
        ScaleTitleButton(button, hover ? 1.08f : 1);
        if (ReferenceEquals(button, AccountButton)) SetAccountState(over: hover, pressed: false);
    }

    private void OnTitlePointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button button)
        {
            ScaleTitleButton(button, 1);
            if (ReferenceEquals(button, AccountButton)) SetAccountState(over: false, pressed: false);
        }
    }

    private void OnTitleKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is Button { IsEnabled: true } button &&
            e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)
        {
            ScaleTitleButton(button, 0.9f);
            if (ReferenceEquals(button, AccountButton)) SetAccountState(over: _accountPointerOver, pressed: true);
        }
    }

    private void OnTitleKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (sender is Button button &&
            e.Key is Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)
        {
            ScaleTitleButton(button, 1);
            if (ReferenceEquals(button, AccountButton)) SetAccountState(over: _accountPointerOver, pressed: false);
        }
    }

    /// <summary>
    /// 标题搜索框的指针入口：按下那一下就算用户要到搜索页，和 2026-11-14「点它进搜索页」同一条路。
    /// 内层 TextBox 会把 PointerPressed 标掉，所以接线时带 <c>handledEventsToo</c>。
    /// </summary>
    private void OnTitleSearchPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(TitleSearchBox);
        if (point.PointerDeviceType != PointerDeviceType.Mouse || point.Properties.IsLeftButtonPressed)
            ActivateTitleSearch();
    }

    /// <summary>
    /// Tab 正在把焦点往标题搜索框里送：先记一下，<see cref="OnTitleSearchGotFocus"/> 只认这一种键盘到访。
    /// PreviewKeyDown 在原生 Tab 导航之前；标记只活到本轮之后的低优先级回调，焦点没落到搜索框就自然清掉。
    /// </summary>
    private void OnShellPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (MoviePilotSearch.IsOpen) return;
        if (args.Key != Windows.System.VirtualKey.Tab) return;
        _titleSearchTabPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => _titleSearchTabPending = false);
    }

    private void SetAccountState(bool over, bool pressed)
    {
        if (_accountPointerOver == over && _accountPointerPressed == pressed) return;
        _accountPointerOver = over;
        _accountPointerPressed = pressed;
        SyncAccountInk(new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast,
            _titleStrip == TitleStrip.OnScrim);
    }

    private static bool InsideTitleButton(Button button, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(button).Position;
        return point.X >= 0 && point.Y >= 0 && point.X <= button.ActualWidth && point.Y <= button.ActualHeight;
    }

    private void ScaleTitleButton(Button button, float scale, bool animate = true)
    {
        if (button.Content is not FrameworkElement content) return;
        var visual = ElementCompositionPreview.GetElementVisual(content);
        if (!animate || !HomeMotion.AnimationsEnabled || content.XamlRoot is null)
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            return;
        }

        // 账号是文字而不是图标，只需要幅度更小的反馈，避免靠近右侧窗口控件。
        if (ReferenceEquals(button, AccountButton)) scale = 1 + (scale - 1) * 0.25f;
        visual.CenterPoint = new Vector3((float)content.ActualWidth / 2, (float)content.ActualHeight / 2, 0);
        using var ease = visual.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0.2f, 1));
        using var motion = visual.Compositor.CreateVector3KeyFrameAnimation();
        motion.InsertKeyFrame(1, new Vector3(scale, scale, 1), ease);
        motion.Duration = TimeSpan.FromMilliseconds(130);
        visual.StartAnimation("Scale", motion);
    }

    /// <inheritdoc />
    public void SetTitleStrip(TitleStrip strip)
    {
        if (_titleStrip == strip) return;

        _titleStrip = strip;
        PaintTitleInk();
    }

    /// <summary>标题栏那一条此刻按哪一档在画，给自检读（<c>ShellSelfCheck.Reads.ReadHome</c> 的页眉那一行）。</summary>
    internal TitleStrip TitleStripNow => _titleStrip;

    /// <summary>
    /// 面包屑那一行此刻自己上没上底色，给自检读（<see cref="DetailPage.WashRead"/>）：详情页把标题栏那一条洗成
    /// 正文的纸色之后，这里再涂一层就又是一道横缝，见 <see cref="PaintTitleInk"/>。
    /// </summary>
    internal Brush? TrailBase => TrailBar.Background;

    /// <summary>
    /// 外壳那一行上的墨 —— 标题栏那一排按键、账号那一块，外加它们底下那行面包屑。
    /// <para>
    /// 判断只有一条：<em>这一块底下是不是一张剧照</em>（<see cref="_titleStrip"/>）。从前那四拨各有各的门 ——
    /// 我们那几颗按键要等侧边栏收成窄条才压到图上，系统那三颗一直在图上，面包屑不经侧边栏那道门 —— 而侧边栏
    /// 2026-09-06 删掉之后，外壳整个浮在页面上，四拨于是走同一句判断。**这是删掉那条栏换来的净简化**，
    /// 不是漏掉了一档。
    /// </para>
    /// <para>
    /// 压在图上的那一档用固定的浅墨（<c>EgOnScrim*</c>），不跟主题走：剧照顶上那层暗罩是黑的，而一套浅色
    /// 主题的墨是深色。**停用那两支箭头 2026-10-13 晚起也走同一支亮墨** —— 用户要的是顶上那一排和栏里
    /// 那些条目一个颜色，见 <see cref="_titleInk"/>。面包屑在图上时用的是亮的那一支而不是淡的：平底上它是
    /// 二等的陪衬字（跟着 EgDataStyle 走暗墨），压到一张有明有暗的画面上就得自己站得住。页面自己洗过那一条
    /// 的那一档（<see cref="TitleStrip.PagePainted"/>）墨回到主题那支，因为那时它压的已经是正文的底色。
    /// </para>
    /// <para>
    /// 账号那颗按钮那行字跟着同一支墨：直接写在元素上（见下面 <c>AccountUser</c> 那几行），所以这里改一次
    /// 颜色它们就跟着走。
    /// </para>
    /// </summary>
    private void PaintTitleInk()
    {
        var onScrim = _titleStrip == TitleStrip.OnScrim;
        var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;

        _titleInk.Color = Ink(highContrast ? "SystemColorWindowTextColor" : onScrim ? "EgOnScrimBrush" : "EgTextBrush");
        _titleInkHover.Color = Ink(highContrast ? "SystemColorHighlightTextColor" : "EgAccentBrush");
        if (highContrast)
        {
            _titleInkDisabled.Color = Ink("SystemColorGrayTextColor");
            _titleOverlayHover.Color = Ink("SystemColorHighlightColor");
            _titleOverlayPressed.Color = Ink("SystemColorHighlightColor");
        }
        else if (onScrim)
        {
            var scrim = Ink("EgOnScrimBrush");
            _titleInkDisabled.Color = Windows.UI.Color.FromArgb(0x66, scrim.R, scrim.G, scrim.B);
            _titleOverlayHover.Color = Windows.UI.Color.FromArgb(0x23, 0xFF, 0xFF, 0xFF);
            _titleOverlayPressed.Color = Windows.UI.Color.FromArgb(0x37, 0xFF, 0xFF, 0xFF);
        }
        else
        {
            _titleInkDisabled.Color = Ink("EgTextFaintBrush");
            _titleOverlayHover.Color = Ink("EgOverlayHoverBrush");
            _titleOverlayPressed.Color = Ink("EgOverlayPressedBrush");
        }
        _trailInk.Color = Ink(highContrast ? "SystemColorWindowTextColor" : onScrim ? "EgOnScrimBrush" : "EgTextDimBrush");
        AppTitleLabel.Foreground = _titleInk;

        // 面包屑那一行不再自己上底色（2026-11-12 用户令「改为Mica」）：它站的那一格由 ContentHost 的
        // EgCanvasBrush 提供。这里再涂一层同色会让顶上那一条比正文暗两档 —— 两次 60% 叠起来是 84%。
        // 有图（OnScrim）与页面自己洗过（PagePainted）两档本来就不涂，现在三种页型一致。
        TrailBar.Background = null;

        // 状态画刷对象保持不变，主题、高对比度与悬停状态通过颜色原位更新。
        AppTitleBar.Resources["ButtonForeground"] = _titleInk;
        AppTitleBar.Resources["ButtonForegroundPointerOver"] = _titleInkHover;
        AppTitleBar.Resources["ButtonForegroundPressed"] = _titleInkHover;
        AppTitleBar.Resources["ButtonForegroundDisabled"] = _titleInkDisabled;

        SyncAccountInk(highContrast, onScrim);
        // 栏底那颗设置（页脚项）不在这里涂：它的墨归 NavigationViewItemForeground，见 Palette.xaml。

        // 系统那三颗归窗口画：它们不在这棵树上，是 Win32 的非客户区。洗过那一档跟着「不在图上」走 ——
        // 那时它们压的是页面洗出来的正文底色，白墨在一套浅色主题上就没了。
        _window?.SetCaptionOnScrim(onScrim);
    }

    private void SyncAccountInk(bool highContrast, bool onScrim)
    {
        // 账号那几样直接写在元素上，不走键：高对比度悬停/按下匹配 HighlightText，确保对比度。
        if (highContrast && (_accountPointerOver || _accountPointerPressed))
        {
            var highlightText = Ink("SystemColorHighlightTextColor");
            _accountInk.Color = highlightText;
            _accountInkDim.Color = highlightText;
        }
        else
        {
            _accountInk.Color = Ink(highContrast ? "SystemColorWindowTextColor" : onScrim ? "EgOnScrimBrush" : "EgTextBrush");
            _accountInkDim.Color = Ink(highContrast ? "SystemColorWindowTextColor" : onScrim ? "EgOnScrimDimBrush" : "EgTextDimBrush");
        }
        AccountUser.Foreground = _accountInk;
        AccountDot.Foreground = _accountInkDim;
        AccountServer.Foreground = _accountInkDim;
        AccountChevron.Foreground = _accountInkDim;
        AccountGlyph.Foreground = _accountInk;
    }

    private static Windows.UI.Color Ink(string key) => Application.Current.Resources[key] switch
    {
        SolidColorBrush brush => brush.Color,
        Windows.UI.Color color => color,
        _ => Microsoft.UI.Colors.White
    };

    /// <summary>
    /// The settings document, for the three places routing reads it: the auto-login decision, the server
    /// switch menu, and which account that menu picks. Only ever reached after a guard on
    /// <see cref="_settings"/> or from a private helper the guarded path called.
    /// </summary>
    private AppSettings Settings => _settings!.Settings;

    /// <summary>外壳那一行，自检要问它在不在（登录页和播放时整块收起）。</summary>
    internal FrameworkElement ChromeRoot => Chrome;

    /// <summary>账号那颗按钮 —— 挪进标题栏之后它的收／放跟外壳一整块走，但自检还要量它在不在屏上。</summary>
    internal FrameworkElement AccountRoot => AccountButton;

    /// <summary>探针读取菜单当前显示的标题。</summary>
    internal string AccountMenuIdentity => AccountIdentityItem.Visibility == Visibility.Visible ? AccountIdentityItem.Text : AccountOnlineItem.Text;

    internal void RefreshAccountMenus() => FillSwitchMenus();

    /// <summary>浏览态那一块（面包屑 + 页面）。</summary>
    internal FrameworkElement BrowseRoot => ContentHost;

    /// <summary>
    /// 此刻框里那一页报没报「内容都到齐了」——退出播放要等它，等到了才开始溶解最后一帧
    /// （2026-09-20 用户令「退出的时候不第一时间去掉画面，等背景图加载出来之后再无缝替换」）。
    /// <para>
    /// <b>没有页面的那几种情形一律算就绪</b>：框是空的（探针那条没导航过的路、刚退出登录）、
    /// 页面类型自己就不报就绪（设置页那几页没有什么可等的）。这一条不写，“没有可等的东西”就会
    /// 退化成“永远等下去”，而屏上停着的是一张按着不放的旧画面。
    /// </para>
    /// <para>
    /// 三个报就绪的页面用的是它们各自 <c>IsReady</c> —— 与外壳自己那些等待循环（
    /// <see cref="Attach"/> 之后的首页/媒体库/详情页）同一个信号。
    /// </para>
    /// </summary>
    internal bool ActiveContentReady => ContentFrame.Content switch
    {
        HomePage home => home.IsReady,
        LibraryPage library => library.IsReady,
        MusicLibraryPage music => music.ViewModel.IsReady,
        DetailPage detail => detail.IsReady,
        _ => true
    };

    internal Frame Pages => ContentFrame;

    /// <summary>音乐播放栏本体：探针借外壳的 Frame 时也要替它量这份栏（外壳本体不上屏）。</summary>
    internal MusicPlayerBar MusicBarHost => MusicBar;

    internal string? CurrentTag => _current;

    internal bool SignInVisible => SignIn.Visibility == Visibility.Visible;

    internal SignInPage SignInRoot => SignIn;

    /// <summary>Whether the sign-in card still has something in flight; the self-check waits on it.</summary>
    internal bool SignInBusy => SignIn.IsBusy;

    /// <summary>One line for the self-check report: who is signed in, or why nobody is.</summary>
    internal string SessionSummary => _session is { IsSignedIn: true } session
        ? $"已登录 {session.Account?.Username} @ {session.ServerDisplayName}"
        : "未登录（显示登录页）";

    internal int LibraryCount => _libraries.Count;

    /// <summary>This account's libraries, for the home page's own row of them.</summary>
    internal IReadOnlyList<EmbyItem> LibraryViews => _libraryViews;

    /// <summary>
    /// Opens the library whose view has this id, and says whether it was one. Goes through
    /// <see cref="GoTo"/> rather than navigating directly, so a library reached from a card on the home
    /// page ends up in exactly the state one clicked in the pane does — same highlight, same trail.
    /// <para>
    /// Here rather than in the caller because the tag format is this class's business: the home page
    /// rebuilding <c>$"library:{id}"</c> for itself would be a second copy of a string only this file
    /// writes, and the kind that stays right until the day it does not.
    /// </para>
    /// </summary>
    internal bool TryOpenLibrary(string id, EmbySessionScope? source = null)
    {
        foreach (var (tag, request) in _libraries)
        {
            if (!string.Equals(request.ParentId, id, StringComparison.Ordinal)) continue;
            if (source is not null && request.Source?.Key != source.Key) continue;

            GoTo(tag);
            return true;
        }

        return false;
    }

    /// <summary>The first library the server reported, for the self-check to open. Null before sign-in.</summary>
    internal string? FirstLibraryTag => _libraries.Keys.FirstOrDefault();

    /// <summary>The player, for the self-check. It is a sibling of the frame, so nothing else can reach it.</summary>
    internal PlayerPage PlayerRoot => Player;

    /// <summary>Whether the notification host exists and is currently up.</summary>
    internal (bool Exists, bool Open) ToastState => (Toast is not null, Toast?.IsOpen == true);

    /// <summary>
    /// What the settings window is showing, or null when it is not up. The self-check reads whichever page
    /// it is walking through this first and <see cref="Pages"/> second, because 设置, 服务器 and 诊断 are all
    /// in the other window now and none of them is ever the frame's content again.
    /// </summary>
    internal object? SettingsContent => _settingsWindow is { IsOpen: true } window ? window.CurrentPage : null;

    /// <summary>
    /// Whether the settings window was ever built, whether it is up, how big it is, and its handle —
    /// 最后那一项是「设置窗口盖在画面上」那条自检要的：层级只在屏幕坐标上量得出来，而量它得先有句柄。
    /// </summary>
    internal (bool Created, bool Open, int Width, int Height, IntPtr Handle) SettingsWindowState =>
        (_settingsWindow is not null,
            _settingsWindow?.IsOpen == true,
            _settingsWindow?.Size.Width ?? 0,
            _settingsWindow?.Size.Height ?? 0,
            _settingsWindow?.Handle ?? IntPtr.Zero);

    /// <summary>
    /// 设置窗口的底材两节：窗口级 Mica 与那层画布的浓度。窗口级那一层在
    /// <see cref="SettingsWindow"/> 上；分类栏那层 50% 面色在页面里，由页面自己的契约钉住。
    /// 没有窗口（回退到主窗口内的设置页）时两项都是默认值。
    /// </summary>
    internal (bool Mica, byte CanvasAlpha) SettingsBackdrop =>
        _settingsWindow is { IsOpen: true } window ? window.BackdropState : (false, (byte)0);

    /// <summary>
    /// The settings page wherever it ended up: in its own window, or in this frame on a machine where that
    /// window could not be built. What the self-check drives its walk through the cards with —
    /// <see cref="SettingsContent"/> is for reading whichever tree is on screen, and for 服务器 and 诊断
    /// that is not this page.
    /// </summary>
    internal SettingsPage? SettingsRoot =>
        (_settingsWindow is { IsOpen: true } settings ? settings.Page : null) ?? Pages.Content as SettingsPage;

    /// <summary>
    /// Handed the container once, before the window is shown. The shell's one resolve block, the same as
    /// every page's <c>OnNavigatedTo</c>: what this class needs comes out here and nowhere else, and the
    /// container itself is kept because handing it on is half of what routing does.
    /// </summary>
    internal void Attach(IServiceProvider services)
    {
        _services = services;
        _session = services.GetRequiredService<EmbySession>();
        _settings = services.GetRequiredService<ISettingsService>();
        _settings.SaveStateChanged += (_, _) => DispatcherQueue.TryEnqueue(RefreshAccountModeVisibility);
        OnSidebarPreferencesChanged(Settings.Ui);
        _capabilities = services.GetRequiredService<IServerCapabilities>();
        StartMoviePilotMonitoring(services.GetRequiredService<MoviePilotService>());

        SignIn.Attach(services);
        SignIn.SignedIn += OnSignedIn;

        // Marshalled: a token can expire on any thread that happens to be running a request, and this
        // handler swaps the visual tree.
        _session.SignedOut += (_, reason) => DispatcherQueue.TryEnqueue(() => OnSignedOut(reason));
        _session.SourcesChanged += (_, _) => DispatcherQueue.TryEnqueue(OnSourcesChanged);
    }

    /// <summary>
    /// Handed the window after it exists, which is later than <see cref="Attach"/> because the player
    /// needs the video child HWND and there is no client area to put one in until the window is up.
    /// <para>
    /// The player's state is resolved here rather than by the page itself: this is the one place in the
    /// shell that holds a container, so nothing inside <see cref="PlayerPage"/> has to ask for anything.
    /// </para>
    /// </summary>
    internal void AttachWindow(Windowing.HostWindow window)
    {
        if (_services is null) return;
        _window = window;
        Player.Attach(_services.GetRequiredService<PlayerViewModel>(), this, window);
        AttachMusic();
        Player.ViewModel.Noticed += Notify;
        Player.ViewModel.DanmakuMatchFailed += NotifyDanmakuMatchFailed;
        Player.ViewModel.RefreshRequested += RefreshActive;
        Player.ViewModel.PreparePresentation = PreparePlaybackPresentation;
        if (_services.GetService<Momoka.Shell.Services.SubtitleTranslationController>() is { } translation)
        {
            translation.Noticed += OnSubtitleTranslationNotice;
            translation.Attach();
        }

        // 独占模式无页面播放的两条对账（2026-09-19 用户令删掉独立控制窗）：开播那一拍页面不在场，
        // 「开始播放后自动全屏」由这里直达 mpv 的视频窗；收场那一拍（放完、停止、mpv 窗被关、起播失败）
        // 把主窗口的播放页挂回来。页面挂着的播放（集成／外部后端）这两件事归播放页自己，两个处理器
        // 都拿 <see cref="PlayerPage.Attached"/> 挡掉。订阅只能放在这次初始 Attach 之后 —— 构造器里
        // <see cref="PlayerPage.ViewModel"/> 还是 null（13:20 两连崩的教训，见 PROGRESS 同日条目）；
        // Detach/Attach 动的是页面，事件挂在 view model 上，这里挂一次就管全程。
        Player.ViewModel.PlaybackStarted += OnHeadlessPlaybackStarted;
        Player.ViewModel.PlayerHidden += OnHeadlessPlaybackHidden;
        Player.ViewModel.MediaInfoRequested += OnHeadlessMediaInfoRequested;
        Player.ViewModel.SettingsRequested += OnPlayerSettingsRequested;
        Player.ViewModel.PlayerDialogRequested += OnPlayerDialogRequested;
        Player.ViewModel.DanmakuRequested += OnDanmakuRequested;
        Player.ViewModel.QueueRequested += OnQueueRequested;
        Player.ViewModel.QueueManagementRequested += OnQueueManagementRequested;

        // 详情页要认显示器多大（纸面上沿那条线跟着显示器走，见 DetailHero.PaperLineFor），挂在这一个事件上
        // 而不是 OpenDetail 里：后退/前进重建的详情页实例不走 OpenDetail，却一样要从外壳领窗口。
        ContentFrame.Navigated += (_, _) =>
        {
            // 标题栏仍在播放页上方：用户从那里回主页、搜索或前进后退时，整页播放先收掉，不把新页面盖在底下。
            CloseMusicPageCore(focusBar: false);
            switch (ContentFrame.Content)
            {
                case DetailPage detail: detail.AttachWindow(window); break;
            }
            // 主页底部是一条空带，栏下面没有内容要压：胶囊底去掉，只留控件；其余页面仍是一块压在内容上的玻璃。
            MusicBar.ShowSurface(ContentFrame.Content is not HomePage);
            // 进出音乐页要重算播放栏的让位方式：音乐页滚动区自留避让，其余页面外壳预留。
            PlaceMusicBar();
        };

        // The buttons may well have been measured already, before there was a window to tell.
        ReportTitleBarHoles();
    }

    /// <summary>
    /// Cancels what the player has in flight on the way out of the process, and lets the settings window
    /// really close. Its own close is turned into a hide (see <see cref="SettingsWindow"/>), so this is the
    /// one place that is allowed to end it — otherwise the process would be kept alive by a window nobody
    /// can see.
    /// </summary>
    private Task? _shutdownTask;
    private CancellationTokenSource? _updateCheck;
    private bool _closing;

    internal void Shutdown() => _ = ShutdownAsync();

    internal Task ShutdownAsync() => _shutdownTask ??= ShutdownPlaybackAsync();

    private async Task ShutdownPlaybackAsync()
    {
        // 在首个关闭等待前撤销登录，并永久拒绝迟到通知或新账号操作重建外壳。
        _closing = true;
        _updateCheck?.Cancel();
        _updateCheck = null;
        StopStartup();
        SignIn.SignedIn -= OnSignedIn;
        SignIn.ViewModel.Dispose();
        _aggregateLoads.Cancel();
        _accountMode.Dispose();
        _identityLoads.Cancel();
        ++_shellPlayIntent;
        if (_music is not null)
        {
            Music.Noticed -= Notify;
            Music.PropertyChanged -= OnMusicChanged;
            Music.BeforeStart = null;
            MusicPlayer.Release();
            MusicBar.Release();
            await Music.StopAsync();
            // 事件已解绑、播放已停止；MusicPlaybackViewModel 单例由容器统一 Dispose，Shell 不越权释放。
        }
        if (_services?.GetService<Momoka.Shell.Services.SubtitleTranslationController>() is { } translation)
        {
            translation.Noticed -= OnSubtitleTranslationNotice;
            await translation.StopAsync().ConfigureAwait(true);
        }
        StopMoviePilotMonitoring();
        Favorites.Dispose();
        ReleaseContent();
        // 先摘无页面播放的两条对账再拆播放器：收场事件不许往一个正在拆的壳上挂页面。
        Player.ViewModel.PlaybackStarted -= OnHeadlessPlaybackStarted;
        Player.ViewModel.PlayerHidden -= OnHeadlessPlaybackHidden;
        Player.ViewModel.MediaInfoRequested -= OnHeadlessMediaInfoRequested;
        Player.ViewModel.SettingsRequested -= OnPlayerSettingsRequested;
        Player.ViewModel.PlayerDialogRequested -= OnPlayerDialogRequested;
        Player.ViewModel.DanmakuRequested -= OnDanmakuRequested;
        Player.ViewModel.QueueRequested -= OnQueueRequested;
        Player.ViewModel.QueueManagementRequested -= OnQueueManagementRequested;
        Player.ViewModel.Noticed -= Notify;
        Player.ViewModel.DanmakuMatchFailed -= NotifyDanmakuMatchFailed;
        Player.ViewModel.RefreshRequested -= RefreshActive;
        Player.ViewModel.PreparePresentation = null;
        await Player.ViewModel.ShutdownAsync().ConfigureAwait(true);
        Player.Shutdown();

        _settingsWindow?.Close();
        _settingsWindow = null;

        CloseMoviePilotSearch();
    }

    /// <summary>
    /// 播放. Routed through the shell rather than reached directly, so a page never has to know the
    /// player exists — the same split every other navigation already follows.
    /// </summary>
    /// <param name="choice">
    /// The media source and the tracks the detail page's pickers were showing, or null to let the player
    /// resolve them itself. Not an overload: two methods differing only in this would be ambiguous at
    /// every existing call site, all of which pass <c>episodes</c> by name.
    /// </param>
    internal async Task PlayAsync(
        EmbyItem item,
        EmbyItem? parent = null,
        PlaybackChoice? choice = null,
        IReadOnlyList<EmbyItem>? episodes = null)
    {
        if (_services is null || _shutdownTask is not null) return;
        var intent = ++_shellPlayIntent;
        if (Momoka.Music.MusicCatalog.IsAudio(item.Type))
        {
            Player.ViewModel.ClearQueue();
            await Music.PlayAsync(item, episodes);
            return;
        }
        await Music.StopAsync();
        if (intent != _shellPlayIntent) return;
        await (!Player.Attached
            ? Player.ViewModel.PlayReplacingAsync(item, parent, choice, episodes)
            : Player.ViewModel.PlayAsync(item, parent, choice, episodes));
    }

    private void PreparePlaybackPresentation(bool headless)
    {
        if (headless) Player.Detach();
        else if (!Player.Attached) RestorePlayerToShellWindow();
    }

    /// <summary>
    /// 独占模式的开播自动全屏：页面不在场，没人替「开始播放后自动全屏」动手，这里把全屏指令直达 mpv 的
    /// 视频窗（<see cref="PlayerViewModel.SetNativeFullscreen"/>，与页面全屏按钮走的是同一条属性通道）。
    /// 页面挂着的播放（集成／外部后端）照旧由 <see cref="PlayerPage"/> 自己的开播应答管，这里不重复。
    /// </summary>
    private void OnHeadlessPlaybackStarted()
    {
        if (Player.Attached) return;

        // 要不要自动全屏归 Core 那一个答主（2026-09-20 归一，四处共用 WindowForms.WantsAutoFullscreen）。
        // lifecycleActive 在这里恒为真 —— 这条事件只在真开播时到达；形态传「窗口化」＝「还没全屏」：
        // mpv 窗口的形态由 mpv 的属性持有，这里读不到它，而 fullscreen=yes 是幂等的，最坏情况只是把
        // 后端起播时已经设过的那一条再发一次。
        if (WindowForms.WantsAutoFullscreen(
            Player.ViewModel.AutoFullscreenOnPlayback, lifecycleActive: true, WindowForm.Windowed))
            Player.ViewModel.SetNativeFullscreen(true);
    }

    /// <summary>
    /// 独占模式的收场对账：播放没了（放完、停止、mpv 视频窗被关、起播失败），把主窗口的播放页挂回去 ——
    /// 「关掉 mpv 的视频窗＝停止播放」的反向半句：没有播放，就没有需要让位的页面。
    /// <para>
    /// 页面挂着的收场（集成／外部后端）归播放页自己的 <c>LeavePlayer</c>，这里不插手 —— 判据就是
    /// <see cref="PlayerPage.Attached"/>。起播失败也在同一拍走到这儿：摘下去的页面立刻挂回，浏览页
    /// 自始至终没有动过。
    /// </para>
    /// </summary>
    private void OnHeadlessPlaybackHidden()
    {
        if (Player.Attached) return;

        // 播放先收场、设置窗还开着的这一支：画面都没了，那扇窗没有再挂在 topmost band 里的理由（独占一个
        // 应用的置顶权限很显眼：切到别的应用还压在它上面）。设置窗收起时 SettingsWindow.Hide 另管一遍。
        _settingsWindow?.HoldAbovePlayer(false);

        RestorePlayerToShellWindow();
        Log.Info(Category, "独占播放收场，播放页已回挂主窗口");
    }

    /// <summary>
    /// 独占模式右键菜单点了「播放信息…」（2026-09-29 统一右键菜单）：播放页是摘下去的、没有可挂对话框
    /// 的树，这张由外壳在主窗口上弹 —— 与集成模式右键点同一行是同一张（<see cref="MediaInfoDialog"/>）。
    /// <para>
    /// 主窗口多半压在 mpv 视频窗后面，先把它带到前台：一张看不见的对话框和菜单坏了看上去没有区别。
    /// mpv 那头照旧在放，关掉对话框回去就是。
    /// </para>
    /// </summary>
    private void OnHeadlessMediaInfoRequested()
    {
        _window?.Activate();
        _ = ShowMediaInfoOverShellAsync();
    }

    /// <summary>
    /// 右键画面菜单「播放设置」里的设置入口被点了（<see cref="PlayerViewModel.SettingsRequested"/>，2026-10-01 用户令）。
    /// 开窗归外壳，两个模式共用这一条出口：集成模式的设置入口也走 view model 这扇门（而不是页面自己去开），因为
    /// 独占模式播放时播放页根本不在树上 —— 只有这条线通到外壳，而两条管线点同一行因此是同一句执行。
    /// </summary>
    private void OnPlayerSettingsRequested(PlayerSettingsLink link) => ShowSettings(link.Category);

    private bool _danmakuDialogOpen;
    private HostWindow.DialogFrontLease? _danmakuDialogFront;

    private async void OnQueueRequested(bool next)
    {
        if (_shutdownTask is not null || Root.XamlRoot is not { } root) return;
        _window?.Activate();
        try { await Player.ShowQueueDialogAsync(root, next); }
        catch (Exception error) { Notify($"播放队列：{error.Message}", InfoBarSeverity.Error); }
    }

    private async void OnQueueManagementRequested()
    {
        if (_shutdownTask is not null || Root.XamlRoot is not { } root) return;
        _window?.Activate();
        try { await Player.ShowQueueManagementAsync(root); }
        catch (Exception error) { Notify($"播放队列：{error.Message}", InfoBarSeverity.Error); }
    }

    private async void OnDanmakuRequested()
    {
        if (_danmakuDialogOpen)
        {
            try { _danmakuDialogFront?.Activate(); }
            catch (Exception error) { Log.Warn(Category, "弹幕面板无法重新提到前台", error); }
            return;
        }
        if (Root.XamlRoot is not { } root || !Player.ViewModel.DanmakuAvailable) return;
        _danmakuDialogOpen = true;
        DanmakuPanel? panel = null;
        HostWindow.DialogFrontLease? front = null;
        try
        {
            front = _window?.BringDialogToFront();
            _danmakuDialogFront = front;
            panel = new DanmakuPanel();
            panel.Attach(Player.ViewModel);
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = UiText.Translate("弹幕设置与匹配"),
                Content = panel,
                CloseButtonText = UiText.Translate("关闭对话框"),
                DefaultButton = ContentDialogButton.Close,
            };
            // 输入事件结束可能把焦点交回独占窗；只在这张弹窗仍持有前置作用域时再提一次。
            var owner = front;
            dialog.Opened += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                try { owner?.Activate(); }
                catch (Exception error) { Log.Warn(Category, "弹幕面板无法再次提到前台", error); }
            });
            await dialog.ShowAsync().AsTask().ConfigureAwait(true);
        }
        catch (Exception error) { Log.Warn(Category, "弹不出弹幕面板", error); }
        finally
        {
            panel?.Close();
            front?.Dispose();
            if (ReferenceEquals(_danmakuDialogFront, front)) _danmakuDialogFront = null;
            _danmakuDialogOpen = false;
        }
    }

    private async Task ShowMediaInfoOverShellAsync()
    {
        if (Root.XamlRoot is not { } root) return;

        var dialog = MediaInfoDialog.Create(root, Player.ViewModel.MediaInfoText());

        try
        {
            await dialog.ShowAsync().AsTask().ConfigureAwait(true);
        }
        catch (Exception error)
        {
            // 一棵浮层根上同时只能有一张对话框（WinUI 直接抛）。收掉是安全的 —— 只是这一眼没看到信息。
            Log.Warn(Category, "弹不出播放信息对话框", error);
        }
    }

    /// <summary>
    /// 再把播放器还给主窗口：mpv 指回本窗口的视频子窗口，本窗口的播放器重新挂上 view model。无页面播放
    /// （独占模式）收场的唯一一步，<c>OnHeadlessPlaybackHidden</c> 专用。无条件做，因为 view model 比页面
    /// 活得久，留一个摘下来的页面攥着那些委托才是要避免的状态；本窗口的播放器此时要不要露面由它自己按
    /// 播放是否还在继续决定。
    /// </summary>
    private void RestorePlayerToShellWindow()
    {
        if (_window is null) return;

        _services?.GetRequiredService<PlaybackBackendFactory>().VideoSurface = () => Player.VideoSurface;
        Player.Attach(Player.ViewModel, this, _window);
    }

    /// <summary>
    /// 播放页右上角那颗「关闭」的去向（2026-09-15）：停止播放、外壳回主页，而不是关窗口。此前这颗按钮
    /// 直接 <c>Close()</c>，主窗口播放模式下等于把整个程序退掉 —— 「在播放视频时点击右上角关闭按钮，
    /// 不直接退出程序，而是返回主页」。
    /// <para>
    /// 先停后走：主窗口模式由 <c>PlayerHidden</c> 把窗口还原成浏览的样子；独占模式的收场则由同一条
    /// 事件把播放页挂回主窗口（见 <c>OnHeadlessPlaybackHidden</c>），随后主页这一导航落在本窗口的框里。
    /// </para>
    /// <para>
    /// 已在主页时 <see cref="GoTo"/> 自己短路，保留现成页面接住退场，不在播放层收摊之后重新导航补动画。
    /// </para>
    /// </summary>
    internal void ClosePlayerToHome()
    {
        _ = Player.ViewModel.StopAsync();

        GoTo("home");
    }

    Task IShellActions.PlayAsync(
        EmbyItem item,
        EmbyItem? parent,
        PlaybackChoice? choice,
        IReadOnlyList<EmbyItem>? episodes) => PlayAsync(item, parent, choice, episodes);

    // 独占播放会Detach页面，但保留ViewModel和本次队列；只守卫尚未初始化的状态。
    bool IShellActions.CanQueueVideo(EmbyItem item) => _services is not null && _shutdownTask is null
        && Player.ViewModel?.CanQueue(item) == true;
    bool IShellActions.QueueVideo(EmbyItem item, bool next) => _services is not null && _shutdownTask is null
        && Player.ViewModel?.Queue(item, next) == true;
    bool IShellActions.HasPendingVideoQueue => _services is not null && Player.ViewModel?.HasPendingQueue == true;
    bool IShellActions.CanResumeVideoQueue => _services is not null && _shutdownTask is null && Player.ViewModel?.CanResumeQueue == true;
    async Task IShellActions.ResumeVideoQueueAsync()
    {
        if (_services is null || _shutdownTask is not null || Player.ViewModel is not { CanResumeQueue: true } player) return;
        var intent = ++_shellPlayIntent;
        await Music.StopAsync();
        if (intent == _shellPlayIntent) await player.ResumeQueueAsync();
    }
    void IShellActions.ClearVideoQueue()
    {
        if (_services is not null) Player.ViewModel?.ClearQueue();
    }
    event EventHandler? IShellActions.VideoQueueChanged
    {
        add { if (_services is not null && Player.ViewModel is { } player) player.QueueChanged += value; }
        remove { if (_services is not null && Player.ViewModel is { } player) player.QueueChanged -= value; }
    }
    /// <summary>进播放前记下的详情页滚动位；收起播放层那一路交给详情页按回去（见 <see cref="ShowPlayer"/>、DetailPage.KeepScrollThroughReveal）。</summary>
    private double? _detailScrollBeforePlayer;

    /// <summary>
    /// Gives the window to the player, or takes it back. The browse container is collapsed rather than
    /// merely covered: the XAML island is a single surface, so an opaque background behind the player
    /// would paint over exactly the region mpv's child window shows through.
    /// </summary>
    internal void ShowPlayer(bool playing)
    {
        (ContentFrame.Content as DetailPage)?.SetStorePreviewActive(!playing);
        (ContentFrame.Content as MoviePilotSubscriptionPage)?.SetStorePreviewActive(!playing);
        _sidebarPlaying = playing;
        if (playing)
        {
            // 退出播放要停在离开详情页时的位置：收起播放层时框架会把焦点挪进详情页、随之把落点滚进视口
            // （见 ShellSelfCheck.ReturnFromPlayer 注释）。进播放前记下滚动位，收起那一路交给详情页按回去。
            _detailScrollBeforePlayer = (ContentFrame.Content as DetailPage)?.BodyScrollOffset;

            Chrome.Visibility = Visibility.Collapsed;
            if (_window is not null) _window.PlaybackTitleBar = true;
            ContentHost.Visibility = Visibility.Collapsed;
            SignIn.Visibility = Visibility.Collapsed;
            SyncSidebar();
            return;
        }

        if (ContentFrame.Content is HomePage home) home.PreparePlaybackReturn();

        Chrome.Visibility = Visibility.Visible;
        if (_window is not null) _window.PlaybackTitleBar = false;

        // Not unconditionally the shell: a token can expire while a film is playing, and coming back to
        // a browsing shell belonging to an account that is no longer signed in would be worse than the
        // sign-in card the session already asked for.
        if (_session is { IsSignedIn: true })
        {
            ContentHost.Visibility = Visibility.Visible;
        }
        else
        {
            SignIn.Visibility = Visibility.Visible;
        }

        // 回到的还是那张详情页时，把它按回离开时的滚动位（焦点那一跳见 DetailPage.KeepScrollThroughReveal）。
        // 回主页那条路（ClosePlayerToHome 先 GoTo("home")）这里 Content 已不是详情页，不还原，符合预期。
        if (_detailScrollBeforePlayer is { } offset && ContentFrame.Content is DetailPage detail)
            detail.KeepScrollThroughReveal(offset);
        _detailScrollBeforePlayer = null;
        // 浏览态显隐恢复之后再同步箭头，否则返回仍按播放时收起的 ContentHost 留在隐藏态。
        SyncChrome();
    }

    private void OnSubtitleTranslationNotice(string message)
    {
        if (_shutdownTask is null) Notify(message, InfoBarSeverity.Warning);
    }

    internal event Action? NoticeChanged;
    internal bool NoticeShown => Toast.IsOpen && _toastPresence.IsShown;
    internal void DismissNotice() => _toastPresence.Hide();
    internal void NotifyDanmakuMatchFailed(string message) => ShowNotice(message, InfoBarSeverity.Warning, "FrostedNotice");
    internal void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational) =>
        ShowNotice(message, severity, severity switch
        {
            InfoBarSeverity.Warning => "WarningNotice",
            InfoBarSeverity.Informational => "InformationalNotice",
            _ => "StandardNotice"
        });

    // 写入已确认、补读失败时详情同时向外壳报告。仅当前可见的详情条能代替同一条通知。
    private bool DetailShowsNotice(string message, InfoBarSeverity severity) =>
        ContentHost.Visibility == Visibility.Visible && ContentFrame.Visibility == Visibility.Visible
        && ContentFrame.Content is DetailPage { IsLoaded: true, Visibility: Visibility.Visible } page
        && page.ViewModel is { NoticeOpen: true, NoticeTitle: { Length: > 0 } title, NoticeMessage: { Length: > 0 } reason } notice
        && notice.NoticeSeverity == severity && string.Equals(message, $"{title}：{reason}", StringComparison.Ordinal);

    private void ShowNotice(string message, InfoBarSeverity severity, string surface)
    {
        if (string.IsNullOrWhiteSpace(message) || DetailShowsNotice(message, severity)) return;
        VisualStateManager.GoToState(this, surface, false);
        Toast.ActionButton = null;
        Toast.Severity = severity;
        Toast.Message = message;
        Toast.IsOpen = true;
        // 替换提示重新计时，淡出中从当前一帧接回。
        _toastPresence.Show();

        Log.Debug(Category, $"提示：{message}");
    }

    void IShellActions.Notify(string message, InfoBarSeverity severity) => Notify(message, severity);

    void IShellActions.ReportMarkedWatched(EmbyItem item) => ReportMarkedWatched(item);

    /// <summary>
    /// 见 <see cref="IShellActions.ReportMarkedWatched"/>：交给播放服务，一趟附带的通知，失败只记一行日志。
    /// <para>
    /// 不等它：用户按下「已看」要的是那一下立刻有回音，而这一趟是替服务器跑腿。也不弹提示 —— 标记本身已经在
    /// 服务器上落地了（<c>ItemCommands</c>／<c>DetailViewModel</c> 那一头报的是那一件事）。
    /// </para>
    /// </summary>
    internal void ReportMarkedWatched(EmbyItem item)
    {
        if (_services is null || _shutdownTask is not null) return;
        _ = ReportMarkedWatchedAsync(_services.GetRequiredService<PlaybackService>(), item);
    }

    private static async Task ReportMarkedWatchedAsync(PlaybackService playback, EmbyItem item)
    {
        try { await playback.ReportMarkedWatchedAsync(item).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error) { Log.Warn(Category, "标记已看后补报播放停止失败", error); }
    }

    /// <summary>
    /// 播放后只重读数据，不重新导航：原页面和已经解码的背景图必须留着接住退出画面，
    /// 续播点与已看状态仍在服务器停止上报完成后刷新。
    /// </summary>
    internal void RefreshActive()
    {
        switch (ContentFrame.Content)
        {
            case HomePage home:
                home.PreparePlaybackReturn();
                _ = home.ViewModel.RefreshPlaybackAsync();
                break;
            case DetailPage detail:
                _ = detail.ViewModel.ReloadAsync();
                break;
            case LibraryPage library:
                _ = library.ViewModel.ReloadAsync();
                break;
            case MusicLibraryPage music:
                _ = music.ViewModel.ReloadAsync();
                break;
            case MoviePilotSubscriptionsPage subscriptions:
                _ = subscriptions.ViewModel.ReloadAsync();
                break;
            case MoviePilotCalendarPage calendar:
                _ = calendar.ViewModel.ReloadAsync();
                break;
        }
    }

    /// <summary>
    /// Decides which of the two faces the app opens with: the saved token if there is one that still
    /// works, otherwise the sign-in card. Awaited by nobody — the window is already up, and this is
    /// what fills it.
    /// </summary>
    internal async Task StartAsync()
    {
        if (_closing || _settings is null || _session is null) return;

        ShowSignIn();
        var token = _identityLoads.Begin();
        _sourceOperations++;
        SignIn.ShowRestoring("已保存的服务器和账号");
        try
        {
            await _session.RestoreAllAsync(token).ConfigureAwait(true);
            if (!_identityLoads.IsCurrent(token)) return;
            if (_session.IsSignedIn) await EnterShellAsync().ConfigureAwait(true);
            else ShowSignIn();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn(Category, "恢复已登录账号失败", error);
            if (_identityLoads.IsCurrent(token)) ShowSignIn();
        }
        finally
        {
            FinishChangingSources();
            RevealStartupPage();
        }
    }

    /// <summary>
    /// 启动时那一趟检查更新只提示确认的正式版。关闭开关不发请求，网络失败不打断启动。
    /// </summary>
    internal async Task CheckForUpdatesAsync()
    {
        if (_closing || _updateCheck is not null || _services is null || _settings is null || !Settings.Ui.AutoCheckUpdates) return;

        using var check = _updateCheck = new CancellationTokenSource();
        try
        {
            var release = await _services.GetRequiredService<UpdateClient>()
                .FindNewerAsync(new Version(AppIdentity.Version), check.Token).ConfigureAwait(true);
            if (check.IsCancellationRequested || release is not { IsStable: true }) return;

            _pendingUpdate = release;
            ShowPendingUpdate();
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { /* 主窗口已关闭。 */ }
        catch (Exception error)
        {
            Log.Info(Category, $"启动时检查更新失败：{error.Message}");
        }
        finally { _updateCheck = null; }
    }

    // 启动检查可能先于凭据恢复等警告的倒计时结束。等当前提示关闭，再展示更新。
    private void ShowPendingUpdate()
    {
        if (_closing || Toast.IsOpen || _services is null || _pendingUpdate is not { } release) return;
        _pendingUpdate = null;
        VisualStateManager.GoToState(this, "FrostedNotice", false);
        ToastBar.ShowUpdate(Toast, _toastPresence, release, _services.GetRequiredService<Platform.ISystemLauncher>());
    }

    /// <summary>
    /// Shows the signed-in identity at the right end of the title bar. Called by whoever owns the session;
    /// the shell does not go looking for one. 需求 2 took the avatar away, so this is one line of text and
    /// nothing else — there is no picture left to hand a display name to.
    /// </summary>
    public void ShowAccount(string? user, string? server)
    {
        AccountUser.Text = string.IsNullOrWhiteSpace(user) ? UiText.Translate("未登录") : user;
        AccountServer.Text = string.IsNullOrWhiteSpace(server) ? UiText.Translate("未连接服务器") : server;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AccountButton,
            UiText.Format("账号与服务器：{0} · {1}", AccountUser.Text, AccountServer.Text));
    }

    /// <summary>
    /// Navigates to a tag, whether the request came from the tab row or from a page.
    /// <para>
    /// <paramref name="force"/> 供媒体库目录重试后更新主页的导航快照；普通导航与播放返回保留当前页面。
    /// </para>
    /// </summary>
    public void GoTo(string tag, bool force = false)
    {
        if (_services is null) return;

        // Before the 「already there」 guard, and deliberately: these three are not this frame's content any
        // more, so being 「already on」 one says nothing about whether the user can see it. Pressing the gear
        // while the settings window sits behind the main one has to raise it, every time.
        if (Hosted.TryGetValue(tag, out var category))
        {
            ShowSettings(category);
            return;
        }

        if (!force && _current == tag) return;

        if (tag == "home")
        {
            OpenHome();
            return;
        }

        if (tag == LibraryRequest.SearchTag)
        {
            OpenSearch();
            return;
        }

        if (tag == LibraryRequest.FavoritesTag && _session?.IsSignedIn == true)
        {
            var request = LibraryRequest.Favorites(_services);
            Open(typeof(LibraryPage), request, request.Title, tag);
            return;
        }

        if (tag == MoviePilotCalendarPage.Destination)
        {
            if (!CalendarAvailable) return;
            var request = new MoviePilotCalendarRequest(_moviePilotService, Settings.MoviePilot,
                _services.GetRequiredService<Momoka.AniBt.AniBtClient>());
            Open(typeof(MoviePilotCalendarPage), request, UiText.Translate("日历"), tag);
            return;
        }

        // MoviePilot 的两条订阅入口（侧边栏）。服务不可用时这两条入口本来就收着，这里再守一道：迟到的
        // 点击不能把一页读不出东西的订阅列表推上来。
        if (tag is HomeLayout.MoviePilotMovies or HomeLayout.MoviePilotSeries or MoviePilotSubscriptionsRequest.LibraryKey)
        {
            if (_moviePilotService?.Available != true) return;
            var request = new MoviePilotSubscriptionsRequest(_moviePilotService, tag, OpenSubscription, OpenMoviePilotMedia);
            Open(typeof(MoviePilotSubscriptionsPage), request, request.Title, tag);
            return;
        }

        if (_libraries.TryGetValue(tag, out var library))
        {
            Open(Momoka.Music.MusicCatalog.IsLibrary(library.CollectionType) ? typeof(MusicLibraryPage) : typeof(LibraryPage), library, library.Title, tag);
            return;
        }

        Log.Warn(Category, $"未知的导航目标 {tag}");
    }

    /// <summary>
    /// 打开主页。删除完成后回到主页时抑制货架入场，看起来是返回而不是重新进场；普通侧栏/主页按钮仍照常入场。
    /// </summary>
    private void OpenHome(bool suppressShelfEntrance = false, bool deferRefresh = false)
    {
        if (_services is null) return;
        var homeScope = _session?.IsSignedIn == true ? _session.Capture() : null;
        var homeSources = SourcesStamp();
        Open(typeof(HomePage), new HomeRequest(_services, _libraryViews.ToArray(), _window, OpenSubscription)
        {
            OpenSubscriptionLibrary = key => GoTo(key),
            CurrentLibraryViews = () => !_closing && homeScope?.IsCurrent == true && SourcesStamp() == homeSources
                ? _libraryViews.ToArray() : [],
            LibraryDirectoryUpdated = (source, views) =>
            {
                if (!_closing && homeScope?.IsCurrent == true && source.IsAvailable && SourcesStamp() == homeSources)
                    ApplyLibraryDirectory(source, views);
            },
            SuppressShelfEntrance = suppressShelfEntrance,
            DeferRefresh = deferRefresh
        }, UiText.Translate("主页"), "home");
    }

    /// <summary>
    /// 设置 (需求 1：「点击后弹出设置窗口」), and with it 服务器 and 诊断 (需求 2：「诊断和服务器移动到设置里」).
    /// <para>
    /// A second window rather than a page in the frame, and a plain <c>Microsoft.UI.Xaml.Window</c> rather
    /// than another <see cref="Windowing.HostWindow"/>: the host window carries a cursor hook, a keyboard
    /// fallback and a fullscreen z-order rule, and it keeps its instances in static maps. None of that
    /// belongs to a settings dialog.
    /// </para>
    /// <para>
    /// If the window cannot be created the settings still have to be reachable, so the page opens in the frame
    /// the way it always did. A missing window is then a logged fallback rather than a dead button.
    /// </para>
    /// </summary>
    /// <param name="category">
    /// Which category to open on, or the empty string for the first card. 服务器 and 诊断 come in this way,
    /// which is what makes them 「in the settings」 rather than pages of their own.
    /// </param>
    internal void ShowSettings(string category = "", string? sourceKey = null, string? fnNasLibraryId = null)
    {
        if (_services is null) return;

        _settingsWindow ??= SettingsWindow.TryCreate(_window);
        var request = new SettingsRequest(_services, category)
        { ReadLibraryDirectory = () => _libraryViews, SourceKey = sourceKey, FnNasLibraryId = fnNasLibraryId };

        if (_settingsWindow is null)
        {
            // The frame keeps 设置 reachable, but not 服务器 or 诊断 as separate pages: they are cards in the
            // settings page now, so the fallback opens the settings page on the category that was asked for.
            Open(typeof(SettingsPage), request, UiText.Translate("设置"), "settings");
            return;
        }

        // 全屏（或用户钉了置顶）播放时主窗是 topmost 的，而 topmost 窗口压着任何非 topmost 窗口 —— 包括这扇
        // 设置窗口。先让开，那扇窗才真的看得见；它收摊时由 OnSettingsWindowHidden 拿回来。让位只在真占着台上
        // 时发生，浏览状态下这两句都是空操作。
        _window?.StandAsideForOwnWindow();

        // 独占模式还有一层：画面在 mpv 自己的顶层窗里，主窗让位管不着它，图钉立着时那扇窗就在 topmost band
        // 里面 —— 只有设置窗自己也进 band 才压得住（2026-12-12 用户令「设置页面要显示在画面最前方」）。
        // 判据用「播放生命周期在途 + 画面不在本窗口」而不是后端档位：后者是设置里的常数，浏览时也成立，
        // 那样从主页开设置会一直压在别的应用上面。收窗时 SettingsWindow.Hide 自己退出 band；播放先收场
        // 这一支见 OnHeadlessPlaybackHidden。
        _settingsWindow.HoldAbovePlayer(
            Player.ViewModel.PlaybackLifecycleActive && Player.ViewModel.NativeWindowPlayback);

        // 先撤后挂：窗口是复用的（TryCreate 只成功一次），而每次 Show 都走这里 —— 直接 += 会一次开窗多一个
        // 订阅者，收摊时那句「拿回来」也就跑几遍。
        _settingsWindow.Hidden -= OnSettingsWindowHidden;
        _settingsWindow.Hidden += OnSettingsWindowHidden;
        _settingsWindow.Show(request);
    }

    /// <summary>
    /// 详情页里点开一支 YouTube 预告（Trailer channel 的条目或远程链接）：在 Momoka 内打开正常 watch 页；
    /// 窗口里可以把链接交给系统浏览器。与详情页预览共用 <see cref="YouTubeSession"/> 的登录态，
    /// 在需要登录的网络上也能落到已登录的会话。
    /// </summary>
    private async void ShowYouTubeTrailer(string id, string title)
    {
        try
        {
            if (_services?.GetService<YouTubeSession>() is not { } session)
            {
                Log.Warn(TrailerDiagnostics.Category, "打开 YouTube 预告窗口失败：登录服务不可用");
                return;
            }
            if (await YouTubePlayerDialog.ShowAsync(this, id, title, session))
            {
                try { _services!.GetRequiredService<Platform.ISystemLauncher>().OpenUrl($"https://www.youtube.com/watch?v={id}"); }
                catch (Exception error) { TrailerDiagnostics.Failed("在系统浏览器打开 YouTube 预告", error); }
            }
        }
        catch (Exception error)
        {
            TrailerDiagnostics.Failed("打开 YouTube 预告窗口", error);
        }
    }

    /// <summary>
    /// 设置窗口收摊（用户按 X、或 <see cref="HideSettings"/>）：把 <see cref="ShowSettings"/> 让出去的置顶
    /// 拿回来 —— 全屏画面在设置窗口立着的那段时间里一直站台下，收摊后该回到最上层（见
    /// <c>HostWindow.ReclaimAfterOwnWindow</c>）。
    /// </summary>
    private void OnSettingsWindowHidden()
    {
        SignIn.ViewModel.RefreshSessionText();
        _window?.ReclaimAfterOwnWindow();
    }

    /// <summary>
    /// Puts the settings window away and gives the main window the foreground back. Called when the shell
    /// changes underneath it — signing out — and by the self-check, which cannot photograph the main window
    /// with another one sitting over it.
    /// </summary>
    internal void HideSettings()
    {
        if (_settingsWindow is not { IsOpen: true }) return;

        _settingsWindow.Hide();
        _window?.Activate();
    }

    /// <summary>
    /// 在当前窗口打开搜索弹层。集条目带上目标集（<see cref="MoviePilotVersionQuery.TargetEpisode"/>），
    /// 搜索结果按这一集筛选；底层页面与导航历史保持不变。
    /// </summary>
    internal void SearchMoviePilotVersions(EmbyItem item) =>
        SearchMoviePilotVersions(MoviePilotVersionQuery.Keyword(item), MoviePilotVersionQuery.TargetEpisode(item));

    /// <summary>
    /// 按现成的关键词开同一个应用内弹窗。订阅详情里「搜索这一集的资源」走这一支 —— 那边只有订阅快照里的剧名与季集号，
    /// 没有 Emby 条目可算词（见 <see cref="MoviePilotVersionQuery.Keyword(string, int?, int?)"/>），也不带目标集。
    /// 这个单参形态还兼着方法组的角色（订阅页把它当 <c>Action&lt;string&gt;</c> 传），不能并进下面那个可省参的
    /// 重载 —— 方法组转换不认默认参数。
    /// </summary>
    internal void SearchMoviePilotVersions(string keyword) => SearchMoviePilotVersions(keyword, null);

    /// <summary>同上，但集页面的入口把目标集一起带来（<see cref="SearchMoviePilotVersions(EmbyItem)"/>）。</summary>
    internal void SearchMoviePilotVersions(string keyword, int? episode)
    {
        if (_services is null || keyword.Trim().Length == 0) return;

        // 菜单没开 MoviePilot 时本不该走到这里（那一条根本不出现，见 ItemMenu），这里再挡一手：设置里关着就什么
        // 都不做，不弹一个连不上的窗口。
        var service = _services.GetService<Momoka.MoviePilot.MoviePilotService>();
        if (service is null || !service.Available) return;

        CloseMoviePilotSearch();
        MoviePilotSearch.Show(service, keyword, _services.GetRequiredService<Momoka.Shell.Platform.ISystemLauncher>(), episode);
    }

    /// <summary>
    /// 订阅详情里的「搜索资源」：站点表在详情页上确认之后，跳到搜索页的 MoviePilot 资源来源，并立刻用这个词搜一次
    /// （用户令 2026-11-22「触发搜索后自动跳转到搜索页面，舍弃当前的订阅详情页资源搜索界面」）。
    /// 搜索页自己的关键词框照旧可用，之后换词重搜走那一页。
    /// </summary>
    internal void OpenMoviePilotResourceSearch(string keyword)
    {
        if (_services is null) return;
        var query = keyword.Trim();
        if (query.Length == 0) return;
        Log.Info(Category, $"在搜索页搜 MoviePilot 资源：{query}");
        Open(
            typeof(LibraryPage),
            LibraryRequest.Search(_services, query) with { SearchSource = 2, MoviePilotResourceSearchNow = true },
            LibraryRequest.SearchTitle(query),
            LibraryRequest.SearchTag);
    }

    /// <summary>
    /// 订阅详情的「搜索字幕」：跳到搜索页的 MoviePilot 字幕来源，按这部剧的 MoviePilot 身份直接读字幕
    /// （字幕接口认 <c>media_id</c>＋<c>media_source</c>，没有按片名的关键词字幕搜索）。
    /// </summary>
    internal void OpenMoviePilotDetailSearch(MoviePilotDetailSearch search)
    {
        if (_services is null) return;
        var title = search.Media.Title;
        Open(
            typeof(LibraryPage),
            LibraryRequest.Search(_services, title) with
            {
                SearchSource = search.Options.Subtitles ? 3 : 2,
                MoviePilotDetailSearch = search
            },
            LibraryRequest.SearchTitle(title),
            LibraryRequest.SearchTag);
    }

    /// <summary>
    /// 「手动整理」（<see cref="IShellActions.ShowMoviePilotReorganize"/>）：主窗口上弹那张表单。文件清单和
    /// 身份由菜单那头收好（<see cref="Momoka.MoviePilot.MoviePilotTransferCollect"/>），这里只负责两件外壳
    /// 的事：容器里的 <c>MoviePilotService</c>，和对话框要挂的 <c>XamlRoot</c>（主窗口的根）。
    /// </summary>
    internal void ShowMoviePilotReorganize(Momoka.MoviePilot.MoviePilotTransferContext context)
    {
        if (_services is null) return;

        // 同「搜索其他版本」：设置里关着就什么都不做 —— 菜单那一头本就不该把这一条排出来。
        var service = _services.GetService<Momoka.MoviePilot.MoviePilotService>();
        if (service is null || !service.Available) return;

        if (Root.XamlRoot is not { } root)
        {
            Notify("现在弹不出手动整理的表单，请稍后再试", InfoBarSeverity.Error);
            return;
        }

        _ = ShowMoviePilotReorganizeAsync(service, context, root);
    }

    /// <summary>
    /// 「查看遗漏集」（<see cref="IShellActions.ShowMissingEpisodes"/>）：主窗口上弹那张表。清单由菜单那头问好
    /// （<c>ItemCommands</c> 手上有 Emby 会话），这里只负责两件外壳的事 —— 容器里的 <c>EmbyImageStore</c>
    /// （表上每一行的剧照）和弹层要挂的 <c>XamlRoot</c>。
    /// </summary>
    internal void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) =>
        _ = ShowMissingEpisodesAsync(item, missing);

    private bool _missingEpisodesShowing;

    private async Task ShowMissingEpisodesAsync(EmbyItem item, IReadOnlyList<EmbyItem> missing)
    {
        if (_missingEpisodesShowing || _services is null || _session?.IsSignedIn != true || Root.XamlRoot is not { } root) return;
        var session = _session.Capture(item);
        var page = ContentFrame.Content;
        _missingEpisodesShowing = true;
        try
        {
            var moviePilot = _services.GetRequiredService<MoviePilotService>();
            var connection = moviePilot.Available ? moviePilot.ConnectionStamp : null;
            var anime = Momoka.AniBt.AniBtEligibility.HasGenre(item);
            var searchOwner = item;
            if (connection is not null)
            {
                // 虚拟遗漏集可能没有可读取的 ID，资格与剧名只从清单所属条目和父剧补齐。
                try
                {
                    var detail = await session.ExecuteAsync((client, token) => client.GetItemAsync(item.Id, token), CancellationToken.None);
                    anime |= Momoka.AniBt.AniBtEligibility.HasGenre(detail);
                    searchOwner = detail;
                    if (detail.Type == EmbyItemType.Season && (detail.SeriesId ?? item.SeriesId) is { Length: > 0 } seriesId)
                    {
                        var series = await session.ExecuteAsync((client, token) => client.GetItemAsync(seriesId, token), CancellationToken.None);
                        anime |= Momoka.AniBt.AniBtEligibility.HasGenre(series);
                        searchOwner = new EmbyItem
                        {
                            Name = detail.Name,
                            Type = detail.Type,
                            SeriesName = series.Name,
                            IndexNumber = detail.IndexNumber ?? item.IndexNumber
                        };
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error) { Log.Info("anibt", $"无法补齐遗漏集的搜索元数据：{Failure.Describe(error)}"); }
            }
            if (!session.IsAvailable || !ReferenceEquals(ContentFrame.Content, page)) return;
            // 补读期间原连接可能已断线或改变；只复核捕获的连接，不接管新连接。
            var canSearch = connection is not null && moviePilot.Available && moviePilot.IsCurrentConnection(connection);
            var images = _services.GetRequiredService<EmbyImageStore>();
            var imageScope = session;
            var dialog = new MissingEpisodesDialog(item, missing, (art, token) =>
                imageScope is { IsAvailable: true } current
                    ? images.GetAsync(current, art.ItemId, art.ImageType, art.Tag,
                        EmbyImageStore.RequestWidth(CardSize.MissingWidth), token)
                    : Task.FromResult<byte[]?>(null), canSearch, anime, moviePilot.AniBtAvailable)
            { XamlRoot = root };
            void AvailabilityChanged(object? sender, EventArgs args)
            {
                if (connection is not null && (!moviePilot.Available || !moviePilot.IsCurrentConnection(connection)))
                    DispatcherQueue.TryEnqueue(dialog.Hide);
            }
            void AniBtAvailabilityChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(dialog.Hide);
            moviePilot.AvailabilityChanged += AvailabilityChanged;
            moviePilot.AniBtAvailabilityChanged += AniBtAvailabilityChanged;
            try { await dialog.ShowAsync(); }
            finally
            {
                moviePilot.AvailabilityChanged -= AvailabilityChanged;
                moviePilot.AniBtAvailabilityChanged -= AniBtAvailabilityChanged;
            }
            // 等清单真正关闭，再弹搜索窗口；下载确认不会与清单争用同一个 XamlRoot。
            if (!session.IsAvailable || !ReferenceEquals(ContentFrame.Content, page) || connection is null
                || !moviePilot.Available || !moviePilot.IsCurrentConnection(connection) || dialog.SearchEpisode is not { } episode) return;
            if (dialog.SearchWithAniBt)
            {
                if (!moviePilot.AniBtAvailable) return;
                SearchAniBtVersions(Momoka.AniBt.AniBtSearchQuery.From(episode, searchOwner));
            }
            else SearchMoviePilotVersions(MoviePilotVersionQuery.Keyword(episode, searchOwner));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn(Category, "遗漏集那张表弹不出来", error);
            Notify("无法打开遗漏集，请稍后再试", InfoBarSeverity.Warning);
        }
        finally { _missingEpisodesShowing = false; }
    }
    private bool _moviePilotReorganizeShowing;

    private async Task ShowMoviePilotReorganizeAsync(
        Momoka.MoviePilot.MoviePilotService service,
        Momoka.MoviePilot.MoviePilotTransferContext context,
        Microsoft.UI.Xaml.XamlRoot root)
    {
        if (_moviePilotReorganizeShowing)
        {
            Notify("请先关闭当前手动整理表单，再选择另一条目", InfoBarSeverity.Warning);
            return;
        }
        _moviePilotReorganizeShowing = true;
        try
        {
            IReadOnlyList<MoviePilotTransferHistory>? selected = null;
            var connection = service.ConnectionStamp;
            if (context.BrowseSeriesHistory)
            {
                var picker = new MoviePilotSeriesReorganizeDialog(service, context) { XamlRoot = root };
                _moviePilotDialog = picker;
                var result = await MoviePilotDialog.ShowAsync(picker, service).ConfigureAwait(true);
                if (result != ContentDialogResult.Primary || !service.Available || !service.IsCurrentConnection(connection)) return;
                selected = picker.SelectedHistories;
                context = MoviePilotSeriesTransfer.CreateContext(context, selected);
            }
            if (!service.Available || !service.IsCurrentConnection(connection)) return;
            var dialog = new MoviePilotReorganizeDialog(service, context, selected) { XamlRoot = root };
            _moviePilotDialog = dialog;
            await MoviePilotDialog.ShowAsync(dialog, service).ConfigureAwait(true);
        }
        catch (MoviePilotException error)
        {
            Notify(error.Message, InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Warn("moviepilot窗口", "弹不出手动整理表单", error);
            Notify("手动整理表单未打开，请关闭当前对话框后重试；本次没有提交整理请求", InfoBarSeverity.Warning);
        }
        finally { _moviePilotReorganizeShowing = false; _moviePilotDialog = null; }
    }

    /// <summary>
    /// Opens one item, choosing between its detail page and another grid. The one place that choice is
    /// made, so a poster on the home page, one in a library and 打开 in the context menu all agree.
    /// </summary>
    internal void OpenItem(EmbyItem item)
    {
        if (_services is null) return;
        if (item.IsDisplayOnly) return;
        if (item.Source is { IsAvailable: false })
        {
            Notify("此媒体所属的账号已退出，请重新登录后打开", InfoBarSeverity.Warning);
            return;
        }

        if (item.PlexRelation is { } relation)
        {
            if (item.Source?.Connection.Capabilities.UsesSectionCatalog != true || !relation.IsValid) return;
            OpenChild(LibraryRequest.ForPlexRelation(_services, item));
            return;
        }

        if (Momoka.Music.MusicCatalog.IsAudio(item.Type))
        {
            _ = PlayAsync(item);
            return;
        }
        if (Momoka.Music.MusicCatalog.IsContainer(item.Type) || Momoka.Music.MusicCatalog.IsLibrary(item.CollectionType))
        {
            OpenMusicContainer(item, null);
            return;
        }
        if (DetailRequest.Supports(item))
        {
            OpenDetail(DetailRequest.For(_services, item));
            return;
        }

        // A person is the one thing here that is not a folder. Emby 和 Jellyfin 上它是一个有自己条目、
        // 出生地、外部链接和作品清单的人，所以进人物页；飞牛只有 person/list 与 person/item/list
        // 两套作品接口，没有可读的人物条目，仍走「什么里有这个人」那一格。Plex 的人物卡没有可导航
        // 身份（见 EmbyPerson.DisplayWithoutIdentity），走不到这里。
        if (item.Type == EmbyItemType.Person)
        {
            var capabilities = item.Source?.Connection.Capabilities ?? _session?.Connection?.Capabilities ?? ServerCapabilitiesProfile.Default;
            if (capabilities.SupportsPersonNavigation)
            {
                OpenPerson(PersonRequest.For(_services, item));
                return;
            }

            OpenChild(LibraryRequest.ForPerson(_services, item));
            return;
        }

        OpenChild(LibraryRequest.For(_services, item));
    }

    /// <summary>
    /// One item's detail page, one level deeper. Same trail behaviour as <see cref="OpenChild"/> —
    /// a detail page is a drill-down that no pane entry points at.
    /// </summary>
    private void OpenSubscription(MoviePilotSubscription subscription)
        => OpenSubscriptionWithCallback(subscription, null);

    private void OpenSubscriptionWithCallback(MoviePilotSubscription subscription, Action<MoviePilotMedia>? subscribed)
    {
        if (_services is null) return;
        var service = _services.GetRequiredService<MoviePilotService>();
        if (!service.Available || !service.IsCurrentSubscription(subscription)) return;
        RememberTrail();
        ContentFrame.Navigate(typeof(MoviePilotSubscriptionPage), new MoviePilotSubscriptionRequest(service, subscription,
            _session?.IsSignedIn == true ? _session.Capture() : null,
            target => ((IShellActions)this).PlayAsync(target.Item, target.Parent, episodes: target.Episodes),
            OpenMoviePilotResourceSearch, _services.GetRequiredService<Momoka.Shell.Platform.ISystemLauncher>(), OpenMoviePilotMedia,
            SetTitleStrip: SetTitleStrip,
            SearchAniBt: SearchAniBtVersions,
            Subscribed: subscribed,
            Settings: _services.GetRequiredService<ISettingsService>(),
            PlayTrailer: item => ((IShellActions)this).PlayAsync(item,
                choice: new PlaybackChoice(null, null, null, false, 0) { ExactStart = true }),
            Paths: _services.GetRequiredService<AppPaths>(),
            YouTube: _services.GetRequiredService<YouTubeSession>(),
            OpenDetailSearch: OpenMoviePilotDetailSearch), BrowseTransition());
        _trail.Add(new Crumb(subscription.Title, string.Empty));
        _current = null;
        SyncChrome();
    }

    private void OpenMoviePilotMedia(MoviePilotMedia media)
    {
        if (_services is null) return;
        var service = _services.GetRequiredService<MoviePilotService>();
        if (!service.Available) return;
        RememberTrail();
        ContentFrame.Navigate(typeof(MoviePilotSubscriptionPage), new MoviePilotSubscriptionRequest(service, null,
            Launcher: _services.GetRequiredService<Momoka.Shell.Platform.ISystemLauncher>(), OpenMedia: OpenMoviePilotMedia, Media: media,
            SetTitleStrip: SetTitleStrip, Subscribed: OpenMoviePilotSubscriptionsAfterSubscribe,
            Settings: _services.GetRequiredService<ISettingsService>(),
            YouTube: _services.GetRequiredService<YouTubeSession>(),
            // 纯媒体页（搜索/推荐进来的那一种）也有同一排「搜索资源／搜索字幕」：回调不接，两颗键就只是摆着
            //（用户 2026-11-23 报「点了没触发搜索」「搜索字幕不能选站点」）。
            OpenResourceSearch: OpenMoviePilotResourceSearch,
            OpenDetailSearch: OpenMoviePilotDetailSearch), BrowseTransition());
        _trail.Add(new Crumb(media.Display, string.Empty));
        _current = null;
        SyncChrome();
    }

    internal void OpenDetail(DetailRequest request)
    {
        RememberTrail();
        ContentFrame.Navigate(typeof(DetailPage), request, BrowseTransition());

        _trail.Add(new Crumb(request.Title, string.Empty));

        // A drill-down is not a top-level destination: clear _current so 主页 (the home button) lights up
        // again and 「already there」 in GoTo cannot swallow the next navigation. Requirement 6's other half.
        _current = null;
        SyncChrome();
    }

    /// <summary>
    /// 一个人物的页面，从演职人员卡点进来。和 <see cref="OpenDetail"/> 同一条下钻：面包屑多一节、
    /// 侧边栏那一格不再算「已经在这儿」。
    /// </summary>
    internal void OpenPerson(PersonRequest request)
    {
        RememberTrail();
        ContentFrame.Navigate(typeof(PersonPage), request, BrowseTransition());

        _trail.Add(new Crumb(request.Title, string.Empty));
        _current = null;
        SyncChrome();
    }

    /// <summary>
    /// Opens a folder, series or season from inside a page: same page type, one level deeper, and the
    /// trail grows instead of being replaced. This is the one navigation the tab row knows nothing about.
    /// </summary>
    internal void OpenChild(LibraryRequest request)
    {
        RememberTrail();
        ContentFrame.Navigate(typeof(LibraryPage), request, BrowseTransition());

        _trail.Add(new Crumb(request.Title, request.Tag));

        // A drill-down is not a top-level destination: clear _current so the home button lights up again.
        _current = null;
        SyncChrome();
    }

    void IShellActions.OpenItem(EmbyItem item) => OpenItem(item);

    void IShellActions.OpenYouTubeTrailer(string id, string title) => ShowYouTubeTrailer(id, title);

    void IShellActions.OpenMoviePilotMedia(MoviePilotMedia media, MoviePilotSubscription? subscription)
    {
        // 唯一对上的订阅（电影，或只有一季的电视剧）直接进订阅详情；其余进同一页的媒体模式。
        if (subscription is not null) OpenSubscriptionWithCallback(subscription,
            ContentFrame.Content is LibraryPage { NavigationRequest: LibraryRequest { IsSearch: true } }
                ? OpenMoviePilotSubscriptionsAfterSubscribe : null);
        else OpenMoviePilotMedia(media);
    }

    bool IShellActions.MoviePilotEnabled =>
        _services?.GetService<Momoka.MoviePilot.MoviePilotService>()?.Available ?? false;

    bool IShellActions.AniBtEnabled => Settings.MoviePilot.AniBtEnabled;

    ItemMenuPermissions IShellActions.MenuPermissionsFor(EmbySessionScope scope) =>
        _capabilities?.PermissionsFor(scope.Key) ?? default;

    Momoka.Media.PlexMenuCapabilities? IShellActions.PlexMenuFor(EmbySessionScope scope) =>
        _capabilities?.PlexMenuFor(scope.Key);

    void IShellActions.SearchMoviePilotVersions(EmbyItem item) => SearchMoviePilotVersions(item);

    void IShellActions.ShowMoviePilotReorganize(Momoka.MoviePilot.MoviePilotTransferContext context) =>
        ShowMoviePilotReorganize(context);

    void IShellActions.ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) =>
        ShowMissingEpisodes(item, missing);

    bool IShellActions.TryOpenLibrary(string id, EmbySessionScope? source) => TryOpenLibrary(id, source);

    void IShellActions.OpenGenre(string genre, EmbySessionScope? source) => OpenGenre(genre, source);

    void IShellActions.OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source) => OpenRow(target, source);

    void IShellActions.OpenPersonCredits(EmbyItem person, string? personType) => OpenPersonCredits(person, personType);

    void IShellActions.OpenSignIn(ServerProfile? server, bool newAccount) => OpenSignIn(server, newAccount);

    Task IShellActions.SwitchProfileAsync(ServerProfile server, AccountProfile? account) =>
        SwitchProfileAsync(server, account);

    /// <summary>
    /// The first half of every tooling entry below: get onto the first library and wait for it to finish
    /// loading. Polled rather than awaited on an event because the page starts its own request in
    /// <c>OnNavigatedTo</c> and reports being finished through a property, not a completion. Null when the
    /// server has no library or the navigation did not land on one, both logged against
    /// <paramref name="tool"/>.
    /// </summary>
    private async Task<LibraryPage?> OpenFirstLibraryAsync(string tool)
    {
        if (FirstLibraryTag is not { } tag)
        {
            Log.Warn(Category, $"{tool}：没有可打开的媒体库");
            return null;
        }

        GoTo(tag);

        for (var attempt = 0; attempt < 40 && ContentFrame.Content is not LibraryPage { IsReady: true }; attempt++)
            await Task.Delay(250).ConfigureAwait(true);

        if (ContentFrame.Content is LibraryPage library) return library;

        Log.Warn(Category, $"{tool}：{tag} 没有打开成 LibraryPage");
        return null;
    }

    /// <summary>
    /// Tooling: opens the first library and leaves its sort menu showing.
    /// </summary>
    internal async Task ShowLibrarySortAsync()
    {
        if (await OpenFirstLibraryAsync("--show-library").ConfigureAwait(true) is not { } library) return;

        library.ShowSortMenu();
        Log.Info(Category, $"--show-library：已打开「{library.HeadingText}」并展开排序菜单");
    }

    /// <summary>
    /// Tooling: 把主页第一张卡的「更多」菜单弹开，好给它拍一张。
    /// <para>
    /// 有这个开关是因为这张菜单是代码搭的、又只能靠指针打开，而这台机器上注不进鼠标事件（<c>SendInput</c> 返回
    /// 成功而光标不动）。自检只读得出「搭了几行、每行写什么」，字形在那台机器的字体里到底有没有、菜单在浅色
    /// 主题下读不读得出来，都得看照片。
    /// </para>
    /// </summary>
    internal Task ShowCardMenuAsync() => ShowHomeCardAsync("--show-menu", static home => home.ShowFirstCardMenu(),
        "主页上还没有渲染出卡片", static title => $"已弹开「{title}」的更多菜单");

    /// <summary>
    /// 工具用：把主页一张看得见的卡的封面预览摆出来留着（<c>--show-preview</c>）。等卡片画出来的那几步
    /// 与 <see cref="ShowCardMenuAsync"/> 同一套；挑有概要、靠窗口中间的那一张，因为空的面板拍下来什么都
    /// 证明不了，贴着边的那张又看不出「从中心向两边扩散」。
    /// </summary>
    internal Task ShowCardPreviewAsync() => ShowHomeCardAsync("--show-preview", static home => home.ShowCardPreviewForShot(),
        "主页上还没有可预览的卡片", static title => $"已摆出「{title}」的封面预览");

    private async Task ShowHomeCardAsync(string flag, Func<HomePage, string?> show, string unavailable, Func<string, string> shown)
    {
        // 主页报 IsReady 后还要等卡片真正画出来，再核对页面和选卡结果。
        for (var attempt = 0; attempt < 40 && ContentFrame.Content is not HomePage { IsReady: true }; attempt++)
            await Task.Delay(250).ConfigureAwait(true);

        await Task.Delay(400).ConfigureAwait(true);

        if (ContentFrame.Content is not HomePage home) Log.Warn(Category, $"{flag}：这一刻框里不是主页");
        else if (show(home) is not { } title) Log.Warn(Category, $"{flag}：{unavailable}");
        else Log.Info(Category, $"{flag}：{shown(title)}");
    }

    /// <summary>
    /// 工具用：把播放器的浮层摆到屏上留着，好给它拍一张（<c>--show-osd [pinned|paused|playing]</c>）。
    /// <para>
    /// 和 <see cref="ShowCardMenuAsync"/> 同一个理由：这几层只有指针走到对应的位置才浮上来，而这台机器注不进
    /// 鼠标事件。故意不调 <c>ShowPlayer(true)</c> —— 不收起导航外壳，浮层就叠在当前那一页上，照片里有真内容
    /// 当背景；收起来反倒是一层透明浮层背后什么都没有。
    /// </para>
    /// </summary>
    internal void ShowPlayerChrome(string? state)
    {
        Player.ShowChromeForShot(state);
        Log.Info(Category, $"--show-osd：浮层已摆上来（{state ?? "默认"}）");
    }

    /// <summary>
    /// 工具用：把播放层摆上来、计时器照常跑，然后什么都不动（<c>--hide-cursor</c>）—— 两秒后指针就该消失。
    /// 一个字节的视频都不播：一次真播放会写进用户的观看历史和续播位置。
    /// </summary>
    internal void HoldCursorForDemo() => Player.HoldCursorForDemo();

    /// <summary>
    /// Tooling: opens the first library, clicks the first row in it that has a detail page, and stays
    /// wherever that click went. A click rather than a navigation of its own, because the point is what
    /// clicking a poster really opens — which for a series was once another grid, of season folders.
    /// <para>
    /// With <c>--show-episode</c> it clicks one card further, the first in 单集, and stays on that episode's
    /// own page. Two flags rather than one because the two pages are deliberately not the same page any
    /// more: 媒体信息 exists only on the page of a file, so the show's page is what proves it is absent and
    /// the episode's is what proves it is there.
    /// </para>
    /// <para>
    /// With <c>--scroll-end</c> the page is left scrolled to the bottom, which is the only place a
    /// screenshot can show the body: at the top the hero deliberately fills the viewport.
    /// <c>--scroll-half</c> stops half a hero band down instead —— 标题栏那一条洗到一半的样子，也就是那道横缝
    /// 出过的地方，见 <see cref="DetailPage.ScrollToWash"/>。
    /// </para>
    /// </summary>
    internal async Task ShowDetailAsync(bool episode, bool scrollEnd = false, bool scrollHalf = false)
    {
        var flag = episode ? "--show-episode" : "--show-detail";
        if (await OpenFirstLibraryAsync(flag).ConfigureAwait(true) is not { } library) return;

        if (library.OpenFirstDetail() is not { } item)
        {
            Log.Warn(Category, $"{flag}：「{library.HeadingText}」里没有可下钻的条目");
            return;
        }

        await SettleAsync().ConfigureAwait(true);

        if (episode && ContentFrame.Content is DetailPage show)
        {
            if (show.OpenFirstEpisode() is not { } first)
            {
                Log.Warn(Category, $"{flag}：「{show.ViewModel.Title}」上没有可点的单集");
                return;
            }

            item = first;
            await SettleAsync().ConfigureAwait(true);
        }

        Log.Info(Category, ContentFrame.Content is DetailPage detail
            ? $"{flag}：点「{item.Name}」（{item.Type}）进入详情页面「{detail.ViewModel.Title}」"
            : $"{flag}：点「{item.Name}」落在 {ContentFrame.Content?.GetType().Name}，不是详情页面");

        // The same primitive the self-check scrolls with, so a screenshot and the 正文留缝 reading are
        // looking at the same layout rather than two states that merely resemble each other. Both wait for
        // the page to finish growing first: 「拉到底」 measured against a page whose shelves have not come
        // back yet is not the bottom, and 「一半」 was silently clamped to 0 by exactly that.
        if (scrollEnd && ContentFrame.Content is DetailPage bottom)
        {
            var how = await bottom.ScrollToEndAsync().ConfigureAwait(true);
            await Task.Delay(400).ConfigureAwait(true);
            Log.Info(Category, $"--scroll-end：已把详情页面拉到最底下 —— {how}");
        }

        // Half a hero band down, which is the offset the 标题条洗到正文色 reading dry-runs the wash at: a shot
        // taken here and that reading are then the same layout, not two states that merely resemble each
        // other. Only meaningful on its own —— 拉到底的时候那一条整条就是正文那张纸，看不出它是渐变。
        if (scrollHalf && !scrollEnd && ContentFrame.Content is DetailPage middle)
        {
            var how = await middle.ScrollToWashAsync().ConfigureAwait(true);
            await Task.Delay(400).ConfigureAwait(true);
            Log.Info(Category, $"--scroll-half：已把详情页面拉到剧照的一半高处 —— {how}");
        }

        // A detail page reports ready once, when its own load finishes; a click that opens another one
        // builds a fresh page, so this is waited out per click rather than once at the end.
        async Task SettleAsync()
        {
            for (var attempt = 0; attempt < 40 && ContentFrame.Content is not DetailPage { IsReady: true }; attempt++)
                await Task.Delay(250).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// 工具用：走到详情页，然后把「修改媒体封面图」那一张面板弹开留在屏上（<c>--show-cover --show-detail</c>）。
    /// <para>
    /// 对话框是这个应用里唯一从外面点不进去的一层：它只在一条命令跑着的时候存在，而这台机器注不进鼠标事件 ——
    /// 于是没有这个开关的话，那六格、背景图那一排和四颗按键既没有照片，也没有哪一道闸门看得见它们。
    /// </para>
    /// <para>
    /// 走的是和用户同一条路（<see cref="ItemCommands"/> 的那条命令），不是另开一扇后门：这样拍到的就是用户在
    /// 屏上会看到的那一张面板，而不是一个长得像它的东西。
    /// </para>
    /// </summary>
    internal Task ShowCoverAsync() =>
        ShowDetailPanelAsync("--show-cover", static page => page.OpenCoverPanel(), "详情页上的面板弹不出来");

    /// <summary>
    /// 工具用：走到详情页，然后把「查看遗漏集」那一张表弹开留在屏上（<c>--show-missing</c>）。
    /// <para>
    /// 同 <see cref="ShowCoverAsync"/>：对话框只在一条命令跑着的时候存在，外面点不进去，所以它得有自己的开关。
    /// 走的是用户那条路（<see cref="ItemCommands"/> 的 <c>ViewMissingEpisodes</c>），拍到的就是用户会看到的那张表。
    /// </para>
    /// <para>
    /// 落在第一个媒体库的第一张详情页上：查看遗漏集只有剧和季有，而那个库要是电影库、或者第一张详情页是电影，
    /// 这一条就弹不出来（菜单上本来也没有它），日志里会写一句。
    /// </para>
    /// </summary>
    internal Task ShowMissingAsync() =>
        ShowDetailPanelAsync("--show-missing", static page => page.OpenMissingPanel(), "这一页上没有「查看遗漏集」");

    /// <summary>
    /// 工具用：走到详情页，然后把「识别」那张表弹开留在屏上（<c>--show-identify</c>）。
    /// <para>
    /// 同 <see cref="ShowMissingAsync"/>：对话框只在一条命令跑着的时候存在，外面点不进去，所以它得有自己的开关。
    /// 走的是用户那条路（<see cref="ItemCommands"/> 的 <c>Identify</c>），拍到的就是用户会看到的那张表 ——
    /// 说明文字、路径那一行、标题／年份、各家的标识符输入框和它们下面的网址链接。
    /// </para>
    /// <para>
    /// 落在第一个媒体库的第一张详情页上：识别只有服务器查得动的那几种有（电影、剧、合集、预告片），
    /// 那一张要是个别的类型，这一条就弹不出来，日志里会写一句。
    /// </para>
    /// </summary>
    internal Task ShowIdentifyAsync() =>
        ShowDetailPanelAsync("--show-identify", static page => page.OpenIdentifyPanel(), "这一页上没有「识别」");

    /// <summary>
    /// 工具用：走到详情页，然后把「刷新元数据」那张表弹开留在屏上（<c>--show-refresh</c>）。
    /// <para>
    /// 同 <see cref="ShowIdentifyAsync"/>：对话框只在一条命令跑着的时候存在，外面点不进去，所以它得有自己的
    /// 开关。走的是用户那条路（<see cref="ItemCommands"/> 的 <c>RefreshMetadata</c>），拍到的就是用户按菜单
    /// 上那一条时会看到的表 —— 一档刷新模式、两颗替换开关和它们底下那三句说明。
    /// </para>
    /// <para>
    /// <b>这一条对服务器是只读的</b>：表弹开之后没有人按那颗「刷新」，所以那趟请求根本不会发出去。和
    /// <see cref="ShowMissingAsync"/> 一样落在第一个媒体库的第一张详情页上；刷新对哪个条目都成立，所以这里
    /// 不挑类型。
    /// </para>
    /// </summary>
    internal Task ShowRefreshAsync() =>
        ShowDetailPanelAsync("--show-refresh", static page => page.OpenRefreshPanel(), "这一页上的刷新表弹不出来");

    private async Task ShowDetailPanelAsync(string flag, Func<DetailPage, bool> open, string unavailable)
    {
        await ShowDetailAsync(episode: false).ConfigureAwait(true);
        if (ContentFrame.Content is not DetailPage page) Log.Warn(Category, $"{flag}：这一刻框里不是详情页");
        else if (!open(page)) Log.Warn(Category, $"{flag}：{unavailable}");
    }

    /// <summary>
    /// Tooling: 把详情页的一颗下拉弹开留着（<c>--show-picker</c>），好给它拍一张。弹哪一颗由
    /// <c>DetailPage.PickerToOpen</c> 定：字幕优先，没有字幕轨的片子退到音频。
    /// <para>
    /// 和 <see cref="ShowCardMenuAsync"/> 同一条理由：浮层只在点开之后存在，等是等不出来的。弹层往后走的样子
    /// —— 它开在哪一棵树里、底下那一页透不透上来 —— 只有照片答得出来（用户的判据也是照片）。
    /// </para>
    /// <para>
    /// 已经在详情页上就不再导航一遍：连着 <c>--show-detail</c> 用时，重走一次那两个点击既慢又把上一页的
    /// 读数丢掉。单独用时自己走一遍（和 <c>--show-cover</c> 一样）。
    /// </para>
    /// </summary>
    internal async Task ShowPickerMenuAsync()
    {
        if (ContentFrame.Content is not DetailPage) await ShowDetailAsync(episode: false).ConfigureAwait(true);

        if (ContentFrame.Content is not DetailPage page)
        {
            Log.Warn(Category, "--show-picker：这一刻框里不是详情页");
            return;
        }

        // 那几颗下拉的单子不跟页面同一次到：集页面上随详情一起来，剧页／电影页上挂在播放落点那一次请求
        // 上、要晚好几拍。2026-09-27 拍剧页面那张就是问早了 —— 列表还空着，回「没有可弹的」，而照片里
        // 那颗下拉明明在。等它站好（最多五秒，这台服务器回一次一两秒），到点还没来就照旧报没有。
        for (var waited = 0; waited < 5000 && !page.PickerReady; waited += 100)
        {
            await Task.Delay(100).ConfigureAwait(true);
        }

        Log.Info(Category, page.OpenPickerMenu()
            ? "--show-picker：已弹开下拉"
            : "--show-picker：这一页上没有可弹的下拉");
    }

    /// <summary>
    /// Tooling: opens the first library and plays the first thing in it that can be played. The only way
    /// to get real video on screen without a person clicking, and therefore the only way any of the
    /// player's runtime behaviour — the embedded child HWND, the reveal rule over a live picture,
    /// requirement 12's handover — can be checked at all.
    /// </summary>
    internal async Task PlayFirstAsync()
    {
        if (await OpenFirstLibraryAsync("--play").ConfigureAwait(true) is not { } library) return;

        // A series or a season is fine to hand over: the player resolves its way down to an episode by
        // itself, which is worth exercising rather than avoiding.
        if (library.FirstItem is not { } item)
        {
            Log.Warn(Category, $"--play：「{library.HeadingText}」里没有内容");
            return;
        }

        Log.Info(Category, $"--play：播放「{item.Name}」（{item.Type}）");
        await PlayAsync(item).ConfigureAwait(true);
    }

    /// <summary>浏览导航当拍交接新页，不把首屏放在平台旧页离场之后。</summary>
    private static NavigationTransitionInfo BrowseTransition() => new SuppressNavigationTransitionInfo();

    private void BeginNavigation(Type page)
    {
        var run = NavigationTiming.Capture();
        if (run is null || run.ElapsedMs > 5000) return;
        _navigationRun = run;
        run.Mark("navigate-begin");
        run.Mark(page == typeof(DetailPage) ? "target-detail"
            : page == typeof(HomePage) ? "target-home"
            : page == typeof(LibraryPage) ? "target-library"
            : "target-other");
    }

    private void CompleteNavigation()
    {
        var run = _navigationRun;
        if (run is null) return;
        _navigationRun = null;
        run.Mark("navigate-end");
        run.Mark(ContentFrame.Content switch
        {
            DetailPage => "content-detail",
            HomePage => "content-home",
            LibraryPage => "content-library",
            _ => "content-other"
        });

        if (ContentFrame.Content is FrameworkElement page)
        {
            if (page.IsLoaded) run.Mark("page-loaded");
            else
            {
                void Loaded(object sender, RoutedEventArgs e)
                {
                    page.Loaded -= Loaded;
                    run.Mark("page-loaded");
                }
                page.Loaded += Loaded;
            }
        }

        void Layout(object? sender, object e)
        {
            ContentFrame.LayoutUpdated -= Layout;
            run.Mark("first-layout");
        }
        ContentFrame.LayoutUpdated += Layout;

        void Rendering(object? sender, object e)
        {
            CompositionTarget.Rendering -= Rendering;
            run.Mark("first-render");
        }
        CompositionTarget.Rendering += Rendering;
    }

    /// <summary>A top-level destination: one crumb and a synced navigation state.</summary>

    private void Open(Type page, object parameter, string title, string tag)
    {
        _current = tag;

        // 先交接新页；页面自己的内容入场不阻挡导航反馈。
        RememberTrail();
        ContentFrame.Navigate(page, parameter, BrowseTransition());

        _trail.Clear();
        _trail.Add(new Crumb(title, tag));

        SyncChrome();
    }

    /// <summary>
    /// The one place the toolbar row is decided, called after every navigation: the two arrows, the
    /// breadcrumb and the gestures NavigationView routes all read the same facts here, so none of them can
    /// drift from the frame's own two stacks.
    /// </summary>
    private void RememberTrail()
    {
        if (ContentFrame.Content is not null) _backTrails.Add(_trail.ToArray());
        _forwardTrails.Clear();
    }

    private void RestoreTrail(List<Crumb[]> history)
    {
        _trail.Clear();
        if (history.Count == 0) return;
        foreach (var crumb in history[^1]) _trail.Add(crumb);
        history.RemoveAt(history.Count - 1);
    }

    private void SyncChrome()
    {
        // 播放期间详情被收起，先由外壳提示。返回时只收回已在详情上显示的同一条。
        if (Toast.IsOpen && DetailShowsNotice(Toast.Message, Toast.Severity)) _toastPresence.HideDuplicate();
        PruneMoviePilotHistory();
        while (_forwardTrails.Count > ContentFrame.ForwardStack.Count) _forwardTrails.RemoveAt(_forwardTrails.Count - 1);

        // 主页那颗按钮在主页上自己变暗（同两支箭头「走不动就暗」的规矩）：_current 是 "home" 就是已经在主页，
        // 下钻和别的页面会把它清空，那时按钮亮着、一按回主页；音乐播放详情页浮在页面上方，无论从哪一页打开
        // 都要保持可点，按一下收起播放页并回到主页。
        var homeEnabled = _session?.IsSignedIn == true && (_musicPageOpen || _current != "home" || _librariesFailed);
        if (!homeEnabled && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), HomeButton)
            && ContentFrame.Content is HomePage homePage)
        {
            // 切账号后内容页先被拆掉，焦点会退到这一颗；它一暗，框架就往后把焦点交给标题搜索框
            // （2026-11-28 自动进搜索页的起点）。变暗之前先把焦点交给主页视口，别让标题栏接住它。
            homePage.FocusHeaderScroll();
        }
        HomeButton.IsEnabled = homeEnabled;
        SyncTitleActions();
        SyncAppTitle();

        ApplyChrome(ContentFrame.CanGoBack, ContentFrame.CanGoForward, _trail.Count);
        SyncSidebar();
    }

    /// <summary>标题栏跟随当前库、日历或收藏页面，离开时恢复应用名。</summary>
    private void SyncAppTitle()
    {
        var heading = ContentFrame.Content switch
        {
            MoviePilotCalendarPage => SidebarMoviePilotCalendar.Content as string,
            LibraryPage { NavigationRequest: LibraryRequest { IsFavorites: true } } => SidebarFavorites.Content as string,
            LibraryPage { ViewModel.IsLibraryDetailPage: true } page => page.ViewModel.Heading,
            MusicLibraryPage music => music.ViewModel.Title,
            MoviePilotSubscriptionsPage { NavigationRequest: MoviePilotSubscriptionsRequest request } => request.Title,
            _ => null
        };
        var title = heading ?? DefaultAppTitle;
        var hasPageHeading = ContentFrame.Content is MoviePilotCalendarPage
            or LibraryPage { NavigationRequest: LibraryRequest { IsFavorites: true } };
        AutomationProperties.SetHeadingLevel(AppTitleLabel,
            heading is null || _musicPageOpen || hasPageHeading ? AutomationHeadingLevel.None : AutomationHeadingLevel.Level1);
        if (!string.Equals(AppTitleLabel.Text, title, StringComparison.Ordinal)) AppTitleLabel.Text = title;
    }

    /// <summary>
    /// 返回与面包屑跟着导航状态走。
    /// <para>
    /// 商店返回仅在非主页浏览态显示，主页让出这一格给折叠键；沉浸按用户确认恢复0.2.5，两箭头浏览态常驻。
    /// 显隐由 SyncTitleActions 决定，此处按 Frame 历史更新启停；Alt+→ 与鼠标侧键共用 <see cref="GoForward"/>。
    /// </para>
    /// </summary>
    internal void RefreshDetailChrome() => ApplyChrome(ContentFrame.CanGoBack, ContentFrame.CanGoForward, _trail.Count);

    private void ApplyChrome(bool canGoBack, bool canGoForward, int crumbs)
    {
        BackButton.IsEnabled = canGoBack;
        ForwardButton.IsEnabled = canGoForward;
        // 两档箭头显隐归SyncTitleActions；这里仅按Frame栈同步可用性。

        // The whole row, not just the trail inside it: one crumb only repeats the heading the page draws
        // right below, and a row left standing empty is a band of nothing 38 pixels tall. The subscription
        // detail page also gives the row up (2026-11-14 用户令「去掉顶部的主页 › 片名」): its hero already
        // names the item, and the page is meant to start right under the title bar like a store entry.
        var storeDetail = ContentFrame.Content is DetailPage detail && detail.ViewModel.StoreMode;
        var subscriptionDetail = ContentFrame.Content is MoviePilotSubscriptionPage;
        TrailBar.Visibility = crumbs > 1 && !storeDetail && !subscriptionDetail ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 返回键在某个目的地上的显隐：主页收起、其余（媒体库、详情、搜索、收藏、服务器…）都在。
    /// <para>
    /// 立成纯函数是为了自检：它拿目的地直接问，不必真的导航一趟再量屏上那颗按钮。登录卡那一档目的地是空，
    /// 但整块内容区收着、这一排也一并收起，所以这里不必再为它分一档。
    /// </para>
    /// </summary>
    internal static Visibility BackVisibilityFor(string? tag) =>
        tag == "home" ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// Tells the window which rectangles of its title bar the shell's buttons occupy, in the island's
    /// logical pixels, so the frame stops answering 「caption」 there and their clicks arrive. Three of them:
    /// the row of buttons on the left, the search box in the middle (2026-11-12), and the account button at
    /// the right end — which moved into this strip when its own row below went away (2026-09-09), and would
    /// otherwise read as a drag handle instead of a button. Measured rather than assumed: the positions depend
    /// on the current scale, the icons' own metrics, and the account name's own width.
    /// </summary>
    private void ReportTitleBarHoles()
    {
        if (MoviePilotSearch.IsOpen && _window is not null)
        {
            _titleHoles = [(0, 0, ActualWidth, ActualHeight)];
            _window.SetTitleBarHoles(_titleHoles);
            return;
        }
        if (TitleActions.ActualWidth > 0 && TitleActions.ActualHeight > 0)
        {
            var titleOrigin = TitleActions.TransformToVisual(AppTitleBar).TransformPoint(new Windows.Foundation.Point());
            var titleMargin = new Thickness(titleOrigin.X + TitleActions.ActualWidth + 8, 0, 0, 0);
            if (AppTitleLabel.Margin != titleMargin) AppTitleLabel.Margin = titleMargin;
            var right = AppTitleBar.ActualWidth - AppTitleBar.Padding.Right;
            if (AccountRect() is { } account) right = Math.Min(right, account.X);
            if (SearchRect() is { } search) right = Math.Min(right, search.X);
            var maxWidth = Math.Max(0, right - titleMargin.Left - 8);
            if (AppTitleLabel.MaxWidth != maxWidth) AppTitleLabel.MaxWidth = maxWidth;
        }
        // Zero while the strip is collapsed for playback. Reporting that would hand the whole strip back to
        // the frame, which is right for playback and wrong the moment browsing returns — and playback has
        // already claimed the strip whole by then anyway, so the last real rectangle is the one to keep.
        if (_window is null) return;

        if (_homeHeaderHidden || Starting)
        {
            if (_titleHoles.Length == 0) return;
            _titleHoles = [];
            _window.SetTitleBarHoles();
            return;
        }

        if (TitleActions.ActualWidth <= 0 || TitleActions.ActualHeight <= 0) return;

        var origin = TitleActions.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
        (double X, double Y, double Width, double Height)?[] holes =
        [
            (origin.X, origin.Y, TitleActions.ActualWidth, TitleActions.ActualHeight),
            SearchRect(),
            AccountRect()
        ];

        // 只在真的挪了才报：这条路径也挂在窗口尺寸上（正中那颗搜索框和右上角的账号都随窗宽走），拖一次边
        // 会响几十次，而每一次都往下走三趟 SetRegionRects。坐标没变就什么都不必说。
        if (holes.Length == _titleHoles.Length && holes.Zip(_titleHoles).All(pair => pair.First == pair.Second)) return;

        _titleHoles = holes;
        _window.SetTitleBarHoles(holes);
    }

    /// <summary>
    /// 标题栏正中那颗搜索框落在窗口里的矩形，给自检和窗口挖洞用。null 是「不在屏上」（窄窗收着、或者播放时
    /// 整条外壳收着）—— 收着的时候不该在标题栏正中留一个看不见的洞。
    /// </summary>
    private (double X, double Y, double Width, double Height)? SearchRect()
    {
        if (TitleSearchBox.Visibility != Visibility.Visible
            || TitleSearchBox.ActualWidth <= 0
            || TitleSearchBox.ActualHeight <= 0) return null;

        var origin = TitleSearchBox.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
        return (origin.X, origin.Y, TitleSearchBox.ActualWidth, TitleSearchBox.ActualHeight);
    }

    /// <summary>
    /// 账号那颗按钮落在窗口里的矩形，给自检和窗口挖洞用（见 <see cref="ReportTitleBarHoles"/>）。
    /// null 是「不在屏上」：没登录它收着，窗口那一头也就没有为它挖的洞。
    /// </summary>
    private (double X, double Y, double Width, double Height)? AccountRect()
    {
        // 2026-11-13 起这颗两种模式都在标题栏右上角，所以只问「在不在屏上」—— 不再有「在侧边栏里、与
        // 标题栏无关」那一档。
        if (AccountButton.Visibility != Visibility.Visible
            || AccountButton.ActualWidth <= 0
            || AccountButton.ActualHeight <= 0) return null;

        var origin = AccountButton.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
        return (origin.X, origin.Y, AccountButton.ActualWidth, AccountButton.ActualHeight);
    }

    /// <summary>需求 1 的第一颗：「点击后弹出设置窗口」.</summary>
    private void OnSettingsClicked(object sender, RoutedEventArgs e) => ShowSettings();

    /// <summary>需求 1 的第二颗：「点击后进入搜索页面，直接在当前窗口跳转」 — a page in this frame, not a window.</summary>
    private void OnSearchClicked(object sender, RoutedEventArgs e)
    {
        NavigationTiming.Click("search-button");
        OpenSearch();
    }

    /// <summary>
    /// 标题栏正中那颗搜索框在不在屏上、多宽。
    /// <para>
    /// 商店侧边栏左边只有返回/折叠，右边是账号（40 宽）加系统那三颗，七百就够。
    /// 2026-11-14 关闭商店模式恢复旧标题栏：居中框收起，左上放大镜（<see cref="SearchButton"/>）始终显示。
    /// 侧边栏 2026-11-13 起没有「搜索」项，所以居中框在窄窗里
    /// 收起时就没有搜索入口 —— 用户令只删入口，不为窄窗另造一颗。
    /// </para>
    /// <para>
    /// 宽度取窗口的三成、夹在 220–420 之间：商店那颗也是这么一段，窄窗跟着缩、宽屏不会拉成一条横杠。
    /// </para>
    /// </summary>
    private void SyncTitleSearch()
    {
        var signIn = SignInVisible;
        var searchBoxArea = SidebarShown && Chrome.Visibility == Visibility.Visible && TitleSearchPage is null;
        var shown = searchBoxArea && ActualWidth >= 700;
        var searchBoxVisibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // 登录卡上搜索与整排工具一起收起（2026-12-11 用户令）：未登录没有可搜的库，添加账号时那颗返回是唯一入口。
        var buttonShown = !signIn && (!SidebarShown || (searchBoxArea && ActualWidth < 700));
        var buttonVisibility = buttonShown ? Visibility.Visible : Visibility.Collapsed;
        var utilitiesVisibility = !signIn && (!SidebarShown || buttonShown) ? Visibility.Visible : Visibility.Collapsed;
        var layoutChanged = TitleSearchBox.Visibility != searchBoxVisibility
            || SearchButton.Visibility != buttonVisibility
            || TitleUtilities.Visibility != utilitiesVisibility;

        TitleSearchBox.Visibility = searchBoxVisibility;
        if (shown) TitleSearchBox.Width = Math.Clamp(ActualWidth * 0.30, 220, 420);
        // 窄窗（< 700px）侧边栏模式下正中搜索框收起，放开标题栏左排放大镜；搜索页自身已有输入框时收起。
        SearchButton.Visibility = buttonVisibility;
        TitleUtilities.Visibility = utilitiesVisibility;

        if (layoutChanged)
        {
            _sidebarTitleLayoutPending = true;
            ReportTitleBarHoles();
        }
    }

    /// <summary>
    /// 登录卡左上角那颗大号返回（2026-12-11 用户令「已登录时新增账号时在左上角新增一个大号的返回按钮」）：
    /// 只在已登录、这张卡是从账号菜单进来的时候才会在屏上（显隐见 <see cref="SyncTitleActions"/>）。按一下
    /// 就是把浏览界面换回来，和原来那颗主页键在同一情形下做的事相同；登录卡本身在屏时那几颗浏览入口都已收起。
    /// </summary>
    private void OnSignInReturnClicked(object sender, RoutedEventArgs e)
    {
        if (!SignInVisible || _session?.IsSignedIn != true) return;
        NavigationTiming.Click("signin-return-button");
        _ = EnterShellAsync();
    }

    private void OnHomeClicked(object sender, RoutedEventArgs e) => ReturnHome();

    private void ReturnHome()
    {
        NavigationTiming.Click("home-button");
        if (SignInVisible && _session?.IsSignedIn == true)
        {
            _ = EnterShellAsync();
            return;
        }
        if (_musicPageOpen && !_librariesFailed && _current == "home")
        {
            CloseMusicPageCore(focusBar: false);
            return;
        }
        _ = Favorites.RefreshAsync();
        if (_librariesFailed)
        {
            CloseMusicPageCore(focusBar: false);
            _ = RetryLibrariesAsync();
        }
        else
        {
            GoTo("home");
            if (_musicPageOpen) CloseMusicPageCore(focusBar: false);
        }
    }

    public void RefreshFavorites(EmbyItem? changed = null)
    {
        if (changed?.UserData?.IsFavorite == false && ContentFrame.Content is LibraryPage page)
            page.RemoveUnfavorite(changed);
        _ = Favorites.RefreshAsync();
    }

    private async Task RetryLibrariesAsync()
    {
        if (_closing || _session?.IsSignedIn != true) return;
        var token = _identityLoads.Begin();
        var scope = _session.Capture();
        var content = ContentFrame.Content;
        await LoadLibrariesAsync(scope, token).ConfigureAwait(true);
        if (!_identityLoads.IsCurrent(token) || !scope.IsCurrent || !ReferenceEquals(content, ContentFrame.Content)) return;
        GoTo("home", force: true);
        if (_librariesFailed) Notify("媒体库目录仍未读到，点击主页按钮重试", InfoBarSeverity.Warning);
    }

    /// <summary>The row's own arrows. Same walk as the keyboard's and the mouse's, so none can drift.</summary>
    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        NavigationTiming.Click("back-button");
        GoBack();
    }

    /// <summary>
    /// 标题栏那颗「前进」（2026-11-11 晚按用户令加回，站在返回右边）：只补回刚退回去的那一步 ——
    /// 前进栈由 <see cref="GoBack"/> 填，别的导航会把它清空，所以它从来不往前开新路。
    /// </summary>
    private void OnForwardClicked(object sender, RoutedEventArgs e)
    {
        if (!ForwardButton.IsEnabled || ForwardButton.Visibility != Visibility.Visible
            || Chrome.Visibility != Visibility.Visible || ContentHost.Visibility != Visibility.Visible) return;
        NavigationTiming.Click("forward-button");
        GoForward();
    }

    /// <summary>
    /// 标题栏那颗「收藏」（2026-11-11 用户令「左上角统一留…收藏」）：进收藏页，聚合所有在线账号的收藏。
    /// 它只在有收藏时露面（见 <see cref="SyncTitleActions"/>），所以这里那道门是防迟到点击，不是显隐判据。
    /// </summary>
    private void OnFavoritesClicked(object sender, RoutedEventArgs e)
    {
        if (_session?.IsSignedIn != true || !Favorites.HasItems) return;
        NavigationTiming.Click("favorites-button");
        GoTo(LibraryRequest.FavoritesTag);
    }

    private void OnBackInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Starting || MoviePilotSearch.IsOpen) { args.Handled = true; return; }
        if (Chrome.Visibility != Visibility.Visible || !ContentFrame.CanGoBack) return;
        NavigationTiming.Click("back-keyboard");
        GoBack();
        args.Handled = true;
    }

    private void OnForwardInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Starting || MoviePilotSearch.IsOpen) { args.Handled = true; return; }
        if (Chrome.Visibility != Visibility.Visible || !ContentFrame.CanGoForward) return;
        NavigationTiming.Click("forward-keyboard");
        GoForward();
        args.Handled = true;
    }

    /// <summary>
    /// One step back: the frame, the trail and the tab highlight. Reached from the row's own button, from
    /// its Alt+← accelerator, and from the mouse's own back button (<see cref="OnRootPointerPressed"/>) —
    /// 从前那三条路都由 <c>NavigationView.BackRequested</c> 一处收口，侧边栏删掉之后各自接线。
    /// </summary>
    private void GoBack()
    {
        if (MoviePilotSearch.IsOpen) { CloseMoviePilotSearch(); return; }
        PruneMoviePilotHistory();
        if (!ContentFrame.CanGoBack) return;

        var currentTrail = _trail.ToArray();
        try
        {
            ContentFrame.GoBack(BrowseTransition());
        }
        catch (Exception error)
        {
            Log.Warn(Category, "返回上一页失败，保留当前页面", error);
            SyncChrome();
            return;
        }
        _forwardTrails.Add(currentTrail);
        RestoreTrail(_backTrails);
        AdoptContentTag();
        SyncChrome();
    }

    /// <summary>
    /// One step forward: undoes exactly one <see cref="GoBack"/>. The frame keeps the page, this keeps the
    /// name of it. Nothing else in the shell adds to the forward stack, so 前进 can only ever retrace a
    /// walk the user has just taken backwards.
    /// </summary>
    private void GoForward()
    {
        if (MoviePilotSearch.IsOpen) return;
        PruneMoviePilotHistory();
        if (!ContentFrame.CanGoForward) return;

        var currentTrail = _trail.ToArray();
        try
        {
            ContentFrame.GoForward();
        }
        catch (Exception error)
        {
            Log.Warn(Category, "前进失败，保留当前页面", error);
            SyncChrome();
            return;
        }
        _backTrails.Add(currentTrail);
        RestoreTrail(_forwardTrails);
        AdoptContentTag();
        SyncChrome();
    }

    private void OnBreadcrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs e)
    {
        var steps = _trail.Count - 1 - e.Index;
        if (steps <= 0) return;

        // The intermediate entries are dropped rather than walked back through: every GoBack rebuilds a
        // page, and a page rebuilt only to be left again is one more query the server did not need.
        for (var i = 0; i < steps - 1 && ContentFrame.BackStack.Count > 0; i++)
        {
            ContentFrame.BackStack.RemoveAt(ContentFrame.BackStack.Count - 1);
            if (_backTrails.Count > 0) _backTrails.RemoveAt(_backTrails.Count - 1);
        }

        if (!ContentFrame.CanGoBack) return;

        try
        {
            ContentFrame.GoBack(BrowseTransition());
        }
        catch (Exception error)
        {
            Log.Warn(Category, "面包屑返回失败，保留当前页面", error);
            SyncChrome();
            return;
        }

        RestoreTrail(_backTrails);

        // A jump is not a step: the pages between here and where the trail was have just been thrown away,
        // so there is no coherent one-step-forward left to offer. 前进 goes dim rather than promising to
        // retrace a path that no longer exists.
        ContentFrame.ForwardStack.Clear();
        _forwardTrails.Clear();

        AdoptContentTag();
        SyncChrome();
    }

    /// <summary>
    /// Reads the tag off whatever page the frame landed on. Pages set it themselves in
    /// <c>OnNavigatedTo</c>, which is the only way back navigation can know where it ended up: the
    /// frame restores a page, not a shell state.
    /// </summary>
    private void AdoptContentTag()
    {
        var tag = (ContentFrame.Content as FrameworkElement)?.Tag as string;

        // Empty is a drill-down: a real page, but not a top-level destination. _current drives the home
        // button's dim state and GoTo's 「already there」 guard.
        _current = tag is { Length: > 0 } ? tag : null;
    }

    /// <summary>
    /// The search page: the same grid as every library, with a term behind it instead of a folder.
    /// <para>
    /// 标题栏那颗框和左上放大镜都走这里，进页时还没有词，光标由页面放进内容区的输入框；之后换词在那一页原地重查。
    /// 带词的搜索页（人物、MoviePilot 资源与字幕）各自构造 <see cref="LibraryRequest.Search"/> 直接导航，不经过这里。
    /// </para>
    /// <para>
    /// A top-level destination with a tag of its own, so the trail and 「already there」 all behave the way
    /// they do for 主页 — which is what lets the button be pressed a second time without throwing away
    /// what has been typed into the page. It is a drill-down for the home button: the home button lights
    /// up while search is showing.
    /// </para>
    /// </summary>
    internal void OpenSearch()
    {
        if (_services is null) return;

        if (_current == LibraryRequest.SearchTag)
        {
            TitleSearchPage?.FocusSearchInput();
            return;
        }

        Log.Info(Category, "打开搜索页");

        Open(
            typeof(LibraryPage),
            LibraryRequest.Search(_services),
            LibraryRequest.SearchTitle(string.Empty),
            LibraryRequest.SearchTag);
    }

    private void OnSignedIn(object? sender, EventArgs e) => _ = EnterShellAsync();

    /// <summary>
    /// 按类型浏览，见 <see cref="IShellActions.OpenGenre"/>。和搜索页同一个形状：一格网格，排序、筛选、三种
    /// 视图、翻页、字母条都跟着来 —— 所以它是一个请求，不是又一页。
    /// <para>
    /// 不带 tag：侧边栏没有一项指着某个类型，所以这是一次下钻（面包屑上多一节，高亮不动），同往剧里点进去。
    /// </para>
    /// </summary>
    public void OpenGenre(string genre, EmbySessionScope? source = null)
    {
        if (_services is null) return;

        var name = genre.Trim();
        if (name.Length == 0) return;

        Log.Info(Category, $"按类型浏览：{name}");

        Open(typeof(LibraryPage), LibraryRequest.ForGenre(_services, name, source), name, tag: "");
    }

    /// <summary>
    /// 主页某一排点进去的那一页，见 <see cref="IShellActions.OpenRow"/>。和按类型浏览（<see cref="OpenGenre"/>）
    /// 是同一个形状：构造一个请求、交给同一个 <c>LibraryPage</c>、不带 tag（下钻，侧边栏高亮不动）。
    /// <para>
    /// 2026-09-14 用户原话「新增点击图中红框的标题可以进入对应的页面」—— 图里圈的是「继续观看」那一排的牌子。
    /// </para>
    /// </summary>
    public void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null)
    {
        if (_services is null) return;

        var request = LibraryRequest.ForRow(_services, target, source);

        Log.Info(Category, $"打开一排：{request.Title}");

        Open(typeof(LibraryPage), request, request.Title, tag: "");
    }

    /// <summary>
    /// 人物页上「查看全部」的去处。和按类型浏览、主页某一排是同一格网格，只多带一种人物署名；
    /// 没有单独开一页 —— 排序、筛选、翻页和返回栈都跟着外壳走。
    /// </summary>
    public void OpenPersonCredits(EmbyItem person, string? personType)
    {
        if (_services is null) return;

        var request = LibraryRequest.ForPerson(_services, person, personType);
        Log.Info(Category, $"打开人物作品：{request.Title}");
        OpenChild(request);
    }

    /// <summary>
    /// Swaps the sign-in card for the browsing shell: reads this account's libraries, fills the two switch
    /// menus, and opens the home page.
    /// </summary>
    private async Task EnterShellAsync()
    {
        if (_closing || _session is null || _capabilities is null || !_session.IsSignedIn) return;
        var token = _identityLoads.Begin();
        var scope = _session.Capture();
        var sourcesStamp = SourcesStamp();
        BrowsingPreferences.SelectIdentity(Settings.Ui, scope.Connection);
        Favorites.Attach(_session);
        _libraries.Clear();
        _libraryViews.Clear();
        _librariesFailed = false;
        RebuildSidebarLibraries();
        _ = Favorites.RefreshAsync();

        SignIn.Detach();
        SignIn.Visibility = Visibility.Collapsed;
        ContentHost.Visibility = Visibility.Visible;

        // 账号那颗按钮（现在站在标题栏里）只在登录之后露面：登录卡上它没的可切，而它收着的时候窗口那一头
        // 挖给它的洞也就没了 —— ShowAccount 一改字宽度变了，SizeChanged 会再把洞报对。
        AccountButton.Visibility = Visibility.Visible;
        SyncSidebar();

        ShowAccount(_session.Account?.Username,
            _session.Sources.Count > 1 ? $"{_session.Sources.Count} 个账号在线 · {_session.ServerDisplayName}" : _session.ServerDisplayName);
        FillSwitchMenus();

        // Whatever the previous account was looking at belongs to the previous account.
        ReleaseContent();

        // Not awaited, and on purpose: the sort menu wants the version and the item menu wants the account's
        // download/delete/subtitle permissions, and both open long after this. Awaiting it here would put another
        // round trip (per online source) in front of the home page; until it answers those entries stay visible
        // and the server is still the final gate.
        _ = _capabilities.ProbeAsync();

        await LoadLibrariesAsync(scope, token).ConfigureAwait(true);
        if (!_identityLoads.IsCurrent(token) || !scope.IsCurrent) return;
        // Outside initial launch the sidebar is usable while the directory read is in flight. A home page opened
        // during that wait owns an empty snapshot, so refresh only that current home (or fill the
        // still-empty frame). Do not steal navigation after the user chose a different page.
        if (ContentFrame.Content is null) GoTo("home");
        else if (_current == "home" && ContentFrame.Content is HomePage) GoTo("home", force: true);
        _displayedSources = sourcesStamp;
        if (_librariesFailed) Notify("部分来源的媒体库未能读取，已显示可用内容；点击主页按钮可重试", InfoBarSeverity.Warning);
    }

    private async Task LoadLibrariesAsync(EmbySessionScope scope, CancellationToken token)
    {
        SourceLibraries.Result result;
        try
        {
            result = await SourceLibraries.LoadAsync(_session!, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            if (!_identityLoads.IsCurrent(token) || !scope.IsCurrent) return;
            _librariesFailed = true;
            Log.Warn(Category, "读取媒体库列表失败", error);
            return;
        }
        if (!_identityLoads.IsCurrent(token) || !scope.IsCurrent) return;
        _librariesFailed = result.FailedSources.Count > 0;
        _libraries.Clear();
        _libraryViews.Clear();

        foreach (var view in result.Items)
        {
            // 音乐库进入专用歌曲页面；音乐视频继续保持既有目录策略，不交给纯音频播放器。
            if (string.Equals(view.CollectionType, "musicvideos", StringComparison.OrdinalIgnoreCase)) continue;

            var tag = HomeLayout.LibraryKey(view);

            _libraryViews.Add(view);

            _libraries[tag] = LibraryRequest.ForLibrary(_services!, view, tag, view.Source);
        }

        RebuildSidebarLibraries();
        Log.Info(Category, $"媒体库 {_libraries.Count} 个已读入");
    }

    /// <summary>首页完成的单来源目录读取同步提交到导航缓存，不触发导航或第二次读取。</summary>
    private void ApplyLibraryDirectory(EmbySessionScope source, IReadOnlyList<EmbyItem> views)
    {
        var index = _libraryViews.FindIndex(view => view.Source?.Key == source.Key);
        _libraryViews.RemoveAll(view => view.Source?.Key == source.Key);
        var current = views.Where(view => view.Source?.Key == source.Key
            && !string.Equals(view.CollectionType, "musicvideos", StringComparison.OrdinalIgnoreCase)).ToArray();
        _libraryViews.InsertRange(index < 0 ? _libraryViews.Count : Math.Min(index, _libraryViews.Count), current);
        foreach (var key in _libraries.Where(pair => pair.Value.Source?.Key == source.Key).Select(pair => pair.Key).ToArray())
            _libraries.Remove(key);
        foreach (var view in current)
        {
            var key = HomeLayout.LibraryKey(view);
            _libraries[key] = LibraryRequest.ForLibrary(_services!, view, key, source);
        }
        RebuildSidebarLibraries();
    }

    /// <summary>
    /// 切换服务器 / 切换用户（非聚合）或添加账号（聚合）: the saved servers and the accounts on
    /// the current one, both one click away from the button at the right end of the tab row. A switch that has
    /// a saved token or password does not ask for anything; one that does not lands on the sign-in card with
    /// the address already filled in.
    /// <para>
    /// 菜单第一行写当前身份，在线数量单独一行，不让长状态撑宽所有操作行。
    /// 服务器与账号同一行；聚合模式在线账号的下线按钮就近放在右侧。
    /// </para>
    /// </summary>
    private void FillSwitchMenus()
    {
        var session = _session!;
        var sources = session.Sources;
        var aggregate = Settings.AggregateMode;
        AccountIdentityItem.Text = sources.Count == 0
            ? UiText.Translate("尚未登录")
            : $"{session.ServerDisplayName} · {session.Account?.Username}";
        AccountOnlineItem.Text = UiText.Format("{0} 个账号在线", sources.Count);
        AccountIdentityItem.Visibility = aggregate ? Visibility.Collapsed : Visibility.Visible;
        AccountOnlineItem.Visibility = aggregate ? Visibility.Visible : Visibility.Collapsed;
        RefreshAccountModeVisibility();
        _seedingAccountMode = true;
        try { AggregateModeItem.IsOn = aggregate; }
        finally { _seedingAccountMode = false; }
        AccountProfileList.Items.Clear();
        foreach (var serverProfile in Settings.Servers)
        {
            if (serverProfile.Accounts.Count == 0)
            {
                AddProfileRow(serverProfile, null, null);
                continue;
            }
            foreach (var account in serverProfile.Accounts)
            {
                var source = sources.FirstOrDefault(source => source.AccountProfileId == account.Id
                    && source.ServerProfileId == serverProfile.Id);
                AddProfileRow(serverProfile, account, source);
            }
        }

        void AddProfileRow(ServerProfile profile, AccountProfile? account, EmbySessionScope? source)
        {
            var key = $"{profile.Id.Length}:{profile.Id}{account?.Id}";
            var identity = account is null ? profile.Name : $"{profile.Name} · {account.Username}";
            var row = new Grid { ColumnSpacing = 4, Tag = key };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var select = new Button
            {
                Content = new TextBlock
                {
                    // 「已下线」是写进设置的保持状态：重启后这个账号不会自动回来，直到用户再点它登录。
                    Text = identity + (source?.IsCurrent == true ? UiText.Translate("（当前）")
                        : source is not null ? UiText.Translate("（在线）")
                        : account?.KeptOffline == true ? UiText.Translate("（已下线）")
                        : ""),
                    Style = (Style)Application.Current.Resources["EgBodyStyle"],
                    FontSize = (double)Application.Current.Resources["EgCaptionFontSize"],
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                Style = (Style)AccountMenuBody.Resources["AccountActionStyle"]
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(select, "AccountSelect:" + key);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(select, identity);
            select.Click += (_, _) =>
            {
                AccountMenu.Hide();
                _ = SwitchAsync(profile, account);
            };
            row.Children.Add(select);
            var offline = new Button
            {
                Content = UiText.Translate("下线"),
                Tag = source,
                Style = (Style)AccountMenuBody.Resources["AccountActionStyle"],
                Visibility = aggregate && source is not null ? Visibility.Visible : Visibility.Collapsed
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(offline, "AccountOffline:" + key);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(offline, "下线 " + identity);
            Grid.SetColumn(offline, 1);
            offline.Click += OnTakeAccountOffline;
            row.Children.Add(offline);
            AccountProfileList.Items.Add(row);
        }
    }

    private void RefreshAccountModeVisibility()
    {
        // 按保存服务器数判断；非聚合通常只有一台在线，按在线数会藏掉开启入口。
        // 分组线跟着开关一起收：没有开关就没有它下面那一档分隔。
        var visibility = _settings?.Settings.Servers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        AggregateModeRow.Visibility = visibility;
        AggregateModeDivider.Visibility = visibility;
    }

    private void OnAggregateModeToggled(object sender, RoutedEventArgs e)
    {
        if (!_seedingAccountMode && sender is ToggleSwitch toggle) _ = SetAccountAggregateModeAsync(toggle.IsOn);
    }

    private void OnAddAccountClicked(object sender, RoutedEventArgs e)
    {
        AccountMenu.Hide();
        ShowSignIn(_session?.Server, newAccount: true);
    }

    private async Task SetAccountAggregateModeAsync(bool value)
    {
        if (_closing || _session is null || _settings is null || _services is null) return;
        var token = _aggregateLoads.Begin();
        _accountMode.Attach(this, _settings, _session);
        _sourceOperations++;
        try
        {
            var change = _accountMode.SetAggregateModeAsync(value);
            FillSwitchMenus();
            if (value) Notify("正在开启聚合模式，连接已保存的账号…");
            await change.ConfigureAwait(true);
            if (!_aggregateLoads.IsCurrent(token) || Settings.AggregateMode != value) return;
            FillSwitchMenus();
            if (_accountMode.NoticeOpen)
                Notify(_accountMode.NoticeMessage ?? _accountMode.NoticeTitle ?? "聚合模式已更新", _accountMode.NoticeSeverity);
        }
        finally { FinishChangingSources(); }
    }

    private void OnTakeAccountOffline(object sender, RoutedEventArgs e)
    {
        if (_session is null || !Settings.AggregateMode
            || sender is not Button { Tag: EmbySessionScope source } || !source.IsAvailable) return;
        var server = Settings.FindServer(source.ServerProfileId);
        var account = server?.FindAccount(source.AccountProfileId);
        if (server is null || account is null) return;
        AccountMenu.Hide();
        if (!_session.TakeOffline(server, account)) return;
        _aggregateLoads.Cancel();
        _accountMode.Cancel();
        if ((SettingsContent ?? (Pages.Content as SettingsPage)?.CurrentPage) is ServersPage serversPage)
            serversPage.ViewModel.Cancel();
        FillSwitchMenus();
        // 手动下线立即切走被撤销的来源，不等其他账号的后台自动连接结束。
        if (_session.IsSignedIn) _ = EnterShellAsync();
        else ShowSignIn();
    }

    private async Task SwitchAsync(ServerProfile server, AccountProfile? account)
    {
        if (_closing || _session is null || _settings is null) return;
        var online = _session.Sources.FirstOrDefault(source => source.ServerProfileId == server.Id
            && (account is null || source.AccountProfileId == account.Id));
        if (online is not null)
        {
            _sourceOperations++;
            try
            {
                _session.SelectSource(online);
                await EnterShellAsync().ConfigureAwait(true);
            }
            finally { FinishChangingSources(); }
            return;
        }
        ShowSignIn(server, account: account);
        var token = _identityLoads.Begin();
        if (account is null || (!account.HasSavedToken && !account.HasSavedPassword)) return;
        SignIn.ShowRestoring(server.Name);
        _sourceOperations++;
        try
        {
            var restored = await _session.TryRestoreAsync(server, account, token).ConfigureAwait(true);
            if (!_identityLoads.IsCurrent(token)) return;
            if (restored)
            {
                _settings.Save();
                await EnterShellAsync().ConfigureAwait(true);
                return;
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            if (!_identityLoads.IsCurrent(token)) return;
            Log.Warn(Category, $"切换到 {server.Name} 失败", error);
        }
        finally { FinishChangingSources(); }
        if (_identityLoads.IsCurrent(token)) ShowSignIn(server, account: account);
    }

    /// <summary>Lets management pages reuse the same restore/sign-in path as the account menu.</summary>
    internal Task SwitchProfileAsync(ServerProfile server, AccountProfile? account) => SwitchAsync(server, account);

    /// <summary>Opens the existing sign-in page for adding a server or entering credentials.</summary>
    internal void OpenSignIn(ServerProfile? server = null, bool newAccount = false) => ShowSignIn(server, newAccount);

    private void OnSignOut(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        AccountMenu.Hide();

        Log.Info(Category, "请求注销");
        _session.SignOut();
    }

    private void OnSignedOut(string reason)
    {
        if (_closing || _session?.IsSignedIn == true) return;
        Log.Info(Category, $"返回登录页：{reason}");
        ShowSignIn();
    }

    private void OnSourcesChanged()
    {
        if (_closing) return;
        SignIn.ViewModel.RefreshSessionText();
        if (_accountMode.Busy && Settings.AggregateMode != _accountMode.AggregateMode)
        {
            _aggregateLoads.Cancel();
            _accountMode.Cancel();
        }
        if (_sourceOperations > 0) { _pendingSourcesChange = true; return; }
        if (_session is null || SignInVisible) return;
        if (_session.IsSignedIn)
        {
            if (_displayedSources != SourcesStamp()) _ = EnterShellAsync();
            else if (AggregateModeItem.IsOn != Settings.AggregateMode) FillSwitchMenus();
        }
        else ShowSignIn();
    }

    private string SourcesStamp()
    {
        var sources = _session?.Sources ?? [];
        return string.Join('|', sources.Select(source => source.Key + ":" + source.DisplayName).Order(StringComparer.Ordinal))
            + "|default:" + sources.FirstOrDefault(source => source.IsCurrent)?.Key;
    }

    private void FinishChangingSources()
    {
        _sourceOperations--;
        if (_sourceOperations > 0) return;
        if (!_pendingSourcesChange) return;
        _pendingSourcesChange = false;
        OnSourcesChanged();
    }

    /// <summary>Puts the sign-in card back in front, pointed at a particular server when there is one.</summary>
    private void ShowSignIn(ServerProfile? server = null, bool newAccount = false, AccountProfile? account = null)
    {
        if (_closing) return;
        _identityLoads.Cancel();
        Favorites.Clear();
        _libraries.Clear();
        _libraryViews.Clear();
        _librariesFailed = false;
        _displayedSources = "";
        ContentHost.Visibility = Visibility.Collapsed;
        RebuildSidebarLibraries();

        // 账号那颗也收起来：没登录它没的可切，而且在登录卡上它上面的菜单（切换服务器／注销）一个都不通。
        // 左上那一排（主页、收藏、设置、搜索、返回、前进）在登录卡上一并收起；已登录的「添加账号／切换账号」
        // 只留一颗大号返回（见 SyncTitleActions），按一下就把浏览界面换回来。
        AccountButton.Visibility = Visibility.Collapsed;
        SignIn.Visibility = Visibility.Visible;

        // The settings window belongs to the account being left: 服务器 lists this session's profiles and
        // 诊断 describes this session. Hidden rather than closed, because closing the last XAML window ends
        // the process — and the next sign-in will want it back anyway.
        HideSettings();

        // Held bitmaps and pending requests both belong to the page being left.
        ReleaseContent();
        _trail.Clear();
        SyncChrome();

        ShowAccount(null, null);
        SignIn.Prepare(server, newAccount, account);
    }

    /// <summary>
    /// Drops whatever the frame is showing, and gives that page the same teardown navigating away would.
    /// <para>
    /// Assigning <c>ContentFrame.Content</c> does not run the frame's navigation pipeline, so the page's
    /// <c>OnNavigatedFrom</c> never fires; that pipeline writes <c>Content</c> as its own last step, which
    /// is why the setter cannot also raise it. Both callers here — signing out and switching accounts —
    /// drop the page this way rather than navigating, so without the explicit
    /// <see cref="IShellContent.Release"/> the outgoing page keeps its loads and its subscriptions for the
    /// rest of the process.
    /// </para>
    /// </summary>
    private void ReleaseContent()
    {
        CloseMoviePilotSearch();
        _browsePresentation.Stop();
        if (ContentFrame.Content is IShellContent page) page.Release();
        ContentFrame.Content = null;
        ContentFrame.CacheSize = 0;
        ContentFrame.CacheSize = BrowsePageCacheSize;
        ContentFrame.BackStack.Clear();
        _backTrails.Clear();
        ContentFrame.ForwardStack.Clear();
        _forwardTrails.Clear();
        _current = null;
    }
    private void OpenBrowseShortcutGuide() => _ = ShortcutGuidePanel.ShowAsync(this,
        () => ShortcutGuideRows.Browsing(Settings.Shortcuts.Bindings, CanExecuteBrowseShortcut, _musicPageOpen));
}
