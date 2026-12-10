using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Web.WebView2.Core;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Platform;
using Momoka.Theming;

namespace Momoka.Shell.Views;

/// <summary>导航到网页控制台时传入的容器。</summary>
/// <param name="Route">
/// 控制台里的哪一页（<c>dashboard</c>、<c>dashboard/settings</c>、<c>users</c>……）。空表示产品默认页。
/// </param>
/// <param name="LoadContent">
/// 真正启动内嵌浏览器。离线探针只验证左栏与宽窄布局时传 false —— WebView2 在探针窗口里的合成会让
/// 整页截不到内容，也会在退出时留下一个 CLR 崩溃；不启动它，探针读的仍然是真的页面与真的导航。
/// </param>
/// <param name="Immersive">
/// 不给这一页留 Momoka 自己的标题、地址和按钮，也不留卡片的边距与边框：服务器设置页面直接用网页内容
/// 铺满设置窗口右半边。Emby 与 Jellyfin 都走这一档。
/// </param>
internal sealed record DashboardRequest(
    IServiceProvider Services, string? Route = null, bool LoadContent = true, bool Immersive = false,
    string? SourceKey = null);

/// <summary>
/// 需求 8：Emby／Jellyfin 网页端的控制台，用 <c>WebView2</c> 嵌在设置里，并且是已经登录好的状态。
/// <para>
/// The WebView2 assembly comes with the Windows App SDK, so there is no package reference to add; what the
/// app does have to bring is a browser profile directory of its own (see
/// <see cref="AppPaths.WebViewDirectory"/>) — a non-packaged app otherwise gets one next to the executable,
/// which in the publish directory need not be writable.
/// </para>
/// <para>
/// Sign-in is seeded, not typed: <see cref="EmbyWebConsole.SignInScript"/> runs at document start and leaves
/// this session's credentials exactly where the web client's own sign-in would have. The token therefore
/// never appears in a URL, in a log line or in the self-check report — only inside that script string.
/// </para>
/// <para>
/// 深浅跟着本应用当前的主题走，同样是文档开始脚本加一位浏览器设置 —— 见
/// <see cref="EmbyWebConsole.ThemeScript"/> 和 <see cref="StartAsync"/> 里那一段。
/// </para>
/// </summary>
public sealed partial class DashboardPage : Page, IShellContent, ISessionScopedPage
{
    private const string Category = "控制台";

    /// <summary>How long to wait for a page that neither loads nor fails before saying so.</summary>
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Long enough for the client's boot to have restored the seeded session before sampling it.</summary>
    private static readonly TimeSpan SampleDelay = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// 网页没报就绪时，加载态最多再挡这么久。宁可早一点露出半成品，也不能让人对着加载圈等下去。
    /// </summary>
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// 拉起内嵌浏览器与登记免登录脚本，各自最多等这么久。两者都是对浏览器进程的调用：进程活着却不回话时
    /// （2026-12-10 实测：浏览器、GPU、网络子进程都在，<c>AddScriptToExecuteOnDocumentCreatedAsync</c> 与
    /// <c>ExecuteScriptAsync</c> 一起永不返回），不设上限就是一枚永远转下去的加载圈 —— 看门狗要到导航发起
    /// 之后才启动，卡在这两步之前它根本轮不上。
    /// </summary>
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// 等一件浏览器调用，最多 <see cref="StartupTimeout"/>。超时之后那一次调用还挂在浏览器那边，它的结果
    /// （可能是异常）没有人等，这里顺手接住，别留成未观察的任务异常。
    /// </summary>
    private static async Task<T> AwaitBrowserAsync<T>(Task<T> call, CancellationToken token)
    {
        try
        {
            return await call.WaitAsync(StartupTimeout, token);
        }
        catch (TimeoutException)
        {
            _ = call.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);
            throw;
        }
    }

    /// <inheritdoc cref="AwaitBrowserAsync{T}(Task{T}, CancellationToken)"/>
    private static async Task AwaitBrowserAsync(Task call, CancellationToken token)
    {
        try
        {
            await call.WaitAsync(StartupTimeout, token);
        }
        catch (TimeoutException)
        {
            _ = call.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);
            throw;
        }
    }

    private object? _request;
    private bool _loadContent = true;
    private bool _immersive;
    private ISystemLauncher? _launcher;
    private string _url = "";
    private bool _core;
    private ulong? _documentNavigationId;
    private (ulong Id, int Generation)? _navigation;
    private (string Url, int Generation)? _pendingNavigation;
    private (string Url, int Generation)? _queuedNavigation;
    private bool _navigationDispatchQueued;
    private readonly HashSet<ulong> _observedNavigationIds = [];
    private bool _seeded;
    private bool? _navigated;
    private string _error = "";
    private string _client = "尚未取样";
    private bool _settled;
    private bool _released;
    private EmbySessionScope? _scope;
    private EmbySession? _session;
    private string? _signInScript;
    private EmbyConnection? _seedConnection;
    private readonly SemaphoreSlim _seedGate = new(1, 1);
    private string? _sourceKey;
    private readonly CancellationTokenSource _lifetime = new();
    private string _storageKey = EmbyWebConsole.StorageKey;

    /// <summary>网页已经报过「穿好皮肤、内容已画」，这一轮不必再等兜底超时。</summary>
    private bool _contentReady;

    /// <summary>跟着主题换皮肤的那一条订阅；<see cref="Release"/> 里退掉，页面实例不会因此被钉住。</summary>
    private Action<Momoka.Theming.UiTheme>? _themeChanged;

    /// <summary>
    /// 这一页第几次去载入控制台：导航进来算一次，每按一下「重新载入」再算一次。两条带延时的后续
    /// （<see cref="SampleAsync"/> 等 2.5 秒、<see cref="GiveUpAsync"/> 等 15 秒）醒来之后先对一下这个数，
    /// 不是自己那一轮就闭嘴走开。
    /// <para>
    /// 少了它，上一轮那个 15 秒的看门狗会把刚开始的这一轮判成失败：刷新把 <c>_settled</c> 放回 false，而它
    /// 只看这一个字段 —— 于是那一行读数写上「15 秒内没有结果」，而新的一趟才刚发出去一秒。
    /// </para>
    /// <para>
    /// 整页导航在 <c>NavigationStarting</c> 把 NavigationId 绑定到请求原有的轮次；尚未开始的请求只发一条，
    /// 后续刷新先排队，旧取消不能认领新轮次。网页自己发起的新文档也推进轮次，作废旧取样和 inline 回调；
    /// 同文档 hash 切页没有 Starting，继续保留已经提交的文档。
    /// </para>
    /// </summary>
    private int _generation;

    /// <summary>页顶那一行读数的两半：控制台地址，和它此刻的载入状态。见 <see cref="Say"/>。</summary>
    private string _address = "尚未确定地址";
    private string _state = "";

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += (_, _) => HomeMotion.Reveal(PageLayout);
        Unloaded += (_, _) => HomeMotion.Stop(PageLayout);
    }

    /// <summary>当前设置页选中项的路由；外层左栏换页时先改它，再改地址。</summary>
    private string _route = ServerSettingsMenu.DefaultRoute;

    /// <summary>
    /// True once there is nothing more to wait for: the console is up and sampled, or it has failed and said
    /// why. The self-check's <c>Settled</c> gate reads this, so every terminal path has to set it — including
    /// the ones that never reach the network.
    /// </summary>
    internal bool IsReady => _settled;

    /// <summary>
    /// What the self-check reports. <see cref="Client"/> is a sentence about the web client's own state,
    /// sampled out of the page; deliberately no token, no cookie and no user id in any of it.
    /// </summary>
    internal (bool Ready, string Url, bool Core, bool Seeded, bool? Navigated, string Error, string Client) Summary =>
        (_settled, _url, _core, _seeded, _navigated, _error, _client);

    internal string CurrentNavigationAddress => _url;

    internal string CurrentRoute => _route;

    private bool Live => !_released && _scope is { } scope
        && (SourceKey is null ? scope.IsCurrent : scope.IsAvailable);

    private bool IsCurrentLoad(int generation) => Live && generation == _generation;

    private bool CanNavigateInline => _documentNavigationId is not null && _navigation is null
        && _pendingNavigation is null && _queuedNavigation is null && !_navigationDispatchQueued;

    /// <summary>这一页绑定的服务器身份还在线吗；设置页在切换服务器后据此重建右半边。</summary>
    public bool IsCurrentSession => Live;

    /// <summary>这一页绑定的是哪一条在线身份；null 表示当前来源。</summary>
    public string? SourceKey => _sourceKey;

    public object? NavigationRequest => _request;

    /// <summary>
    /// 把地址和载入状态写到页顶那一行读数上（左边那一头，见 xaml 里那段说明）。两个都是机器串，等宽字里
    /// 它们是同一种东西，所以合成一行而不是各占一行。
    /// </summary>
    private void Say(string state)
    {
        _state = state;
        Readout.Text = (_address, _state) switch
        {
            ("", var only) => only,
            (var only, "") => only,
            var (address, status) => $"{address} · {status}"
        };
    }

    /// <summary>
    /// 外层设置栏换到另一个服务器页时走这里：同一台服务器、同一个 DashboardPage 就留在原地，
    /// 只让网页自己换路由。返回 false 表示这一页不适合接手（会话已换／已经释放），调用方仍走整页导航。
    /// Emby 与 Jellyfin 都暴露 <c>Emby.Page.show</c>，两边共用这条同文档切页的路。
    /// </summary>
    internal bool TryShowRoute(string route)
    {
        // 切到 Momoka 卡片时这一页已经 Release，Frame 里留着的只是外壳；再切回服务器页必须新建。
        if (!Live) return false;
        if (ServerSettingsMenu.NormalizeRoute(route) is not { } normalized
            || !ServerSettingsMenu.IsSafeRoute(normalized)) return false;

        NavigateToRoute(normalized);
        return true;
    }

    private void NavigateToRoute(string route)
    {
        if (!Live || _scope is not { } scope || !ServerSettingsMenu.IsSafeRoute(route)) return;

        BeginLoad();
        _route = route;
        _url = EmbyWebConsole.RouteUrl(scope.Connection, route);
        _address = _url;

        if (Web.CoreWebView2 is not { } core)
        {
            Say("正在启动内嵌浏览器…");
            return;
        }

        Say("正在载入服务器设置…");

        // 首个文档已经启动好之后，切页走网页自己的路由：不重载整页，也就不会再闪一次启动画面。
        // Emby 与 Jellyfin 的网页端都提供 Emby.Page.show；首次载入（或上一趟整页还没完成）仍然用整页导航。
        if (CanNavigateInline)
            _ = NavigateInlineAsync(core, route, _url);
        else
            NavigateFullPage(core, _url);
        _ = GiveUpAsync(_generation);
    }

    private void BeginLoad()
    {
        _generation++;
        _navigation = null;
        // A request without its NavigationId is still in flight; never reassign it to this new visit.
        _queuedNavigation = null;
        _settled = false;
        _navigated = null;
        _error = "";
        _contentReady = false;
        // 网页先以不透明度 0 藏在原生加载态后面：NavigationCompleted 时 SPA 还没画出设置表单，
        // 那一刻直接显形就是一次「未换肤闪烁」。离线探针不载入网页，也就没有加载态可等。
        if (_loadContent)
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            LoadingRing.IsActive = true;
            Web.Opacity = 0;
            Web.IsHitTestVisible = false;
        }
        ShowWeb();
    }

    private void NavigateFullPage(CoreWebView2 core, string url)
    {
        _documentNavigationId = null;
        _navigation = null;
        if (_pendingNavigation is not null || _navigationDispatchQueued)
        {
            // Navigate returns no ID. Until its event arrives, even an identical URL is ambiguous.
            // Keep only the newest request and do not issue a second unidentified navigation.
            _queuedNavigation = (url, _generation);
            return;
        }

        _pendingNavigation = (url, _generation);
        try { core.Navigate(url); }
        catch
        {
            _pendingNavigation = null;
            throw;
        }
    }

    private void DispatchQueuedNavigation()
    {
        if (_queuedNavigation is null || _pendingNavigation is not null || _navigationDispatchQueued) return;

        _navigationDispatchQueued = true;
        if (DispatcherQueue.TryEnqueue(() =>
        {
            _navigationDispatchQueued = false;
            if (_queuedNavigation is not { } queued) return;
            _queuedNavigation = null;
            if (!IsCurrentLoad(queued.Generation) || Web.CoreWebView2 is not { } core) return;
            try { NavigateFullPage(core, queued.Url); }
            catch (Exception error)
            {
                if (IsCurrentLoad(queued.Generation)) FailQueuedNavigation(error.Message);
            }
        })) return;

        _navigationDispatchQueued = false;
        var rejected = _queuedNavigation;
        _queuedNavigation = null;
        if (rejected is { } request && IsCurrentLoad(request.Generation))
            FailQueuedNavigation("内嵌浏览器无法排队导航。");
    }

    private void FailQueuedNavigation(string error)
    {
        _error = error;
        _navigated = false;
        _settled = true;
        Log.Warn(Category, $"内嵌控制台导航失败：{error}");
        Show($"内嵌浏览器没能导航：{error}");
    }

    private void ShowWeb()
    {
        Notice.Text = "";
        NoticePanel.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 在当前文档里换页。脚本返回 <c>false</c>（网页还没启动好）或调用失败时落回整页导航；
    /// 网页路由自己失败时，脚本里的 catch 也会落回整页地址。
    /// </summary>
    private async Task NavigateInlineAsync(CoreWebView2 core, string route, string url)
    {
        var generation = _generation;
        try
        {
            var result = await core.ExecuteScriptAsync(EmbyWebConsole.RouteScript(route, url));
            if (!IsCurrentLoad(generation)) return;

            if (!string.Equals(result, "true", StringComparison.OrdinalIgnoreCase))
            {
                NavigateFullPage(core, url);
                return;
            }

            // Emby.Page.show 已经把视图切过去了；等待焦点和内容落一帧再把这行读数定下来。
            _navigated = true;
            await Task.Delay(350, _lifetime.Token);
            if (!IsCurrentLoad(generation)) return;
            _settled = true;
            // 同一份文档里的切页不会重发就绪信号（皮肤只报一次），这里按那一帧的等待直接显形。
            Reveal(generation);
            ShowWeb();
            Say("已载入");
        }
        catch (OperationCanceledException) when (_released || _lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!IsCurrentLoad(generation)) return;
            Log.Debug(Category, $"网页内切页失败，改走整页：{error.Message}");
            try { NavigateFullPage(core, url); } catch (Exception) { }
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is not DashboardRequest request)
        {
            Log.Warn(Category, "导航参数缺失");
            return;
        }

        Attach(request);
    }

    /// <summary>
    /// 页面真正开始干活的那一段。单独拎出来是给离线探针用的：探针把这一页直接挂到自己的窗口里，
    /// 不经过 Frame（Frame 的导航转场在探针窗口里会把整页留在不透明度 0），生产路径仍走
    /// <see cref="OnNavigatedTo"/>。
    /// </summary>
    internal void Attach(DashboardRequest request)
    {
        _request = request;
        _loadContent = request.LoadContent;
        _immersive = request.Immersive;
        Tag = "dashboard";
        _generation++;

        if (_immersive)
        {
            HeaderPanel.Visibility = Visibility.Collapsed;
            PageLayout.Margin = new Thickness(0);
            PageLayout.RowSpacing = 0;
            WebFrame.Margin = new Thickness(0);
            WebFrame.CornerRadius = default;
            WebFrame.BorderThickness = new Thickness(0);
        }

        // 这一页的画布永远是实色窗口色，不透出任何东西。
        //
        // 设置窗口在网页控制台这一页会摘掉 Mica（用户令「网页控制台页面关闭云母效果」），底材只剩
        // 一层实色。此时再把网页画布设成透明，透出来的不是窗口色，而是 WinUI 给 WebView2 控件垫的
        // 默认底（#202020 一档的中性灰）—— 右半边于是与左栏分成两截，卡片再叠 5% 白就成了 #2B2B2B，
        // 正是截图上那块「怎么都不一样」的灰。所以：画布、控件底、导航前后底色三处全部钉成窗口色。
        var canvas = ThemeHost.ToColor(ThemeHost.Current.Colors.Window);
        Web.DefaultBackgroundColor = canvas;
        if (_immersive) WebFrame.Background = new SolidColorBrush(canvas);

        // 主题在「跟随系统」时会在这一页开着的时候变（Windows 切深浅）。订阅一次，换皮肤不重载网页。
        if (_themeChanged is null)
        {
            _themeChanged = OnThemeChanged;
            ThemeHost.Changed += _themeChanged;
        }

        var services = request.Services;
        _launcher = services.GetRequiredService<ISystemLauncher>();
        var session = services.GetRequiredService<EmbySession>();
        _session = session;
        session.PermissionsChanged += OnSeedIdentityChanged;
        session.SourcesChanged += OnSeedSourcesChanged;
        _sourceKey = request.SourceKey;

        // 多服务器分组给出的是这一台自己的来源键；单服务器与旧调用仍走「当前来源」。
        if (request.SourceKey is { Length: > 0 } sourceKey)
        {
            _scope = session.Sources.FirstOrDefault(source => string.Equals(source.Key, sourceKey, StringComparison.Ordinal));
            if (_scope is not { IsAvailable: true })
            {
                _url = "";
                _address = "这台服务器已离线";
                Say("");
                Show("这台服务器已经退出登录，请刷新设置后重试。");
                _settled = true;
                return;
            }
        }
        else
        {
            // Nothing to embed and nothing to seed: the console is per-user, and this app has no user yet.
            if (session.Connection is not null) _scope = session.Capture();
        }

        if (_scope?.Connection is not { } connection)
        {
            _url = "";
            _address = "尚未登录服务器";
            Say("");
            Show("先在「服务器」里登录管理员账号，服务器的控制台就会显示在这里。");
            _settled = true;
            return;
        }

        try
        {
            _storageKey = EmbyWebConsole.CredentialStorageKey(connection);
            var requested = ServerSettingsMenu.NormalizeRoute(request.Route);
            _route = requested is not null && ServerSettingsMenu.IsSafeRoute(requested)
                ? requested
                : JellyfinServerSettingsMenu.DefaultRouteFor(connection.ServerKind);
            _url = EmbyWebConsole.RouteUrl(connection, _route);
        }
        catch (ArgumentException)
        {
            _settled = true;
            Say("服务器返回的配置页面地址无效。");
            return;
        }
        _address = _url;
        Say("正在启动内嵌浏览器…");
        BeginLoad();
        _ = StartAsync(connection, EmbyWebConsole.ProfileDirectory(connection,
            services.GetRequiredService<AppPaths>().WebViewDirectory));
    }

    /// <summary>
    /// Brings the control up on its own profile, registers the sign-in seed, then navigates.
    /// <para>
    /// Order matters: the seed has to be registered before the navigation that needs it, because
    /// <c>AddScriptToExecuteOnDocumentCreatedAsync</c> only affects documents created after it returns.
    /// Every <c>await</c> is followed by a <see cref="_released"/> check — the settings window can be closed
    /// while the browser is still starting, and continuing then would touch a closed control.
    /// </para>
    /// </summary>
    private async Task StartAsync(EmbyConnection connection, string profile)
    {
        try
        {
            if (_scope is null) return;
            var snapshot = await _scope.ExecuteAsync(async (client, token) =>
                (System: await client.GetSystemInfoAsync(token), Connection: client.Connection), _lifetime.Token);
            if (!Live) return;
            if (snapshot.System.IsRestricted)
            {
                _url = "";
                _settled = true;
                Show("需要服务器管理员权限。");
                return;
            }
            connection = snapshot.Connection;

            // 离线探针只读左栏与落点，不把 WebView2 拉进探针窗口（见 DashboardRequest.LoadContent）。
            if (!_loadContent)
            {
                _settled = true;
                Say("离线探针不载入网页");
                return;
            }

            Directory.CreateDirectory(profile);

            var environment = await CoreWebView2Environment
                .CreateWithOptionsAsync("", profile, new CoreWebView2EnvironmentOptions());
            if (!Live) return;

            await AwaitBrowserAsync(Web.EnsureCoreWebView2Async(environment).AsTask(), _lifetime.Token);
            if (!Live || Web.CoreWebView2 is not { } core) return;
            _core = true;

            // 控制台跟着当前主题的深浅走，两半都在这儿：这一位是浏览器的 prefers-color-scheme，另一半是
            // 下面那段脚本把网页端的主题设成 auto（见 EmbyWebConsole.ThemeScript）。设在导航之前，因为
            // 网页端是在启动时读一次深浅来挑主题的。
            //
            // 换主题的那条路在 Attach 里订阅（见 OnThemeChanged）：设置里的主题卡与这一页互斥，用户点
            // 主题必然先离开这里；真正会在这一页开着时变的是「跟随系统」遇到 Windows 切深浅。
            core.Profile.PreferredColorScheme = ThemeHost.Current.IsDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;

            Web.NavigationCompleted += OnNavigationCompleted;
            Web.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += OnNewWindowRequested;
            core.WebMessageReceived += OnWebMessage;
            // 浏览器进程死掉时，脚本登记与脚本执行都不会报错，只会永远等不到结果（2026-12-10 实测：
            // 渲染进程以 exit=5 崩掉，之后连 ExecuteScriptAsync 都不返回）。把这件事接住，页面才能说
            // 出「崩了」，而不是转一个永远转不完的加载圈。
            core.ProcessFailed += OnCoreProcessFailed;
            // 先把「一眼是浏览器」的那些东西关掉：状态栏、开发者工具、缩放、滑动导航、自带错误页与
            // 右键菜单里的非编辑项。纯宿主设置，不碰网页行为。
            ConfigureCore(core);

            // 缺少公开服务器 ID 时保留网页自己的登录流程，不构造一个猜测的 Jellyfin 身份。
            if (!connection.IsJellyfin || !string.IsNullOrWhiteSpace(connection.ServerId))
            {
                var seeded = await EnsureSignInSeedAsync(core);
                if (!Live) return;
                // 只有真登记上才算数：超时或浏览器不回应时留在 false，读数与自检照实说「没注入」。
                if (seeded) _seeded = true;
            }

            if (!connection.IsJellyfin)
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    EmbyWebConsole.ThemeScript(connection.ApiBase, connection.UserId));
            if (!Live) return;

            // 网页端自己的背景、文字与强调色也跟 Momoka：只改这个 WebView 的样式，不写服务器设置，
            // 手机和其他客户端不受影响。两家的类名与主题机制不同，各用自己的一份脚本，不混用；
            // 变量表、卡片/控件/滚动条/弹窗这些共用规则在 EmbyWebConsole.SkinCommon 里，只写一份。
            var skin = SkinOptions();
            var colors = skin.Theme.Colors;
            // 导航前后的空白也取窗口色：网页还没画出来时不闪白，也不让控件默认底露出来。
            Web.DefaultBackgroundColor = ThemeHost.ToColor(colors.Window);
            if (!connection.IsJellyfin)
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    EmbyWebConsole.ThemeVariablesScript(colors.Window, colors.Text, colors.Accent, colors.TextOnAccent));
                if (!Live) return;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(EmbyWebConsole.NativeSkinScript(skin));
                if (!Live) return;
            }
            else
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(EmbyWebConsole.JellyfinNativeSkinScript(skin));
                if (!Live) return;
            }

            // 左栏已经是本应用画的那一份；网页端自己的抽屉收起来。Emby 与 Jellyfin 的抽屉类名不同，
            // 各用一段脚本：Emby 那套还顺手收掉顶栏那颗开抽屉的按钮，Jellyfin 则把永久抽屉与 MUI
            // 顶栏让出的空间还回去。
            await core.AddScriptToExecuteOnDocumentCreatedAsync(connection.IsJellyfin
                ? EmbyWebConsole.HideJellyfinDrawerScript()
                : EmbyWebConsole.HideDrawerScript());
            if (!Live) return;

            Say("正在载入服务器设置…");
            NavigateFullPage(core, _url);
            _ = GiveUpAsync(_generation);
        }
        catch (OperationCanceledException) when (_released || _lifetime.IsCancellationRequested) { }
        catch (TimeoutException)
        {
            // 浏览器进程在，但一直不回话（见 StartupTimeout）。这条比下面那条更接近「装好了却用不了」，
            // 措辞里要留出重开一次的余地，而不是让人对着加载圈猜。
            _error = $"内嵌浏览器 {StartupTimeout.TotalSeconds:0} 秒没有回应";
            _settled = true;
            Log.Warn(Category, "内嵌控制台启动超时：浏览器进程没有回应");
            if (!_released) Show($"{_error}。可以点右上角「用浏览器打开」看同一个页面，或关掉设置窗口重开一次。");
        }
        catch (Exception error)
        {
            // Most likely no WebView2 runtime on the machine. Say so instead of showing an empty box.
            _error = error.Message;
            _settled = true;
            Log.Warn(Category, $"内嵌控制台启动失败：{error.Message}");
            if (!_released) Show($"内嵌浏览器没能启动：{error.Message}\n可以点右上角「用浏览器打开」，用系统浏览器看同一个页面。");
        }
    }

    /// <summary>
    /// Records how the navigation ended and, when it worked, asks the page what the web client made of the
    /// seeded credentials. A failure is reported rather than retried: retrying an unreachable server just
    /// makes the self-check wait longer for the same answer.
    /// </summary>
    private void OnNavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!Live || !ReferenceEquals(sender, Web)) return;

        var unseen = _observedNavigationIds.Add(e.NavigationId);
        (ulong Id, int Generation) navigation;
        if (_navigation is { } started && started.Id == e.NavigationId)
            navigation = started;
        else if (unseen && _pendingNavigation is { } pending)
        {
            // A canceled request can finish without Starting. There is only one emitted request
            // without an ID; IDs seen earlier must not release that slot, regardless of their order.
            _pendingNavigation = null;
            navigation = (e.NavigationId, pending.Generation);
        }
        else return;

        _navigation = null;
        DispatchQueuedNavigation();
        if (!IsCurrentLoad(navigation.Generation)) return;
        _navigated = e.IsSuccess;
        if (e.IsSuccess)
        {
            // 只有当前整页提交后才能走网页内路由；成功还要显式撤掉旧错误遮层。
            _documentNavigationId = e.NavigationId;
            _error = "";
            ShowWeb();
            Say("已载入");
            _ = SampleAsync(navigation.Generation);
            _ = RevealWhenReadyAsync(navigation.Generation);
            return;
        }

        _documentNavigationId = null;
        _error = e.WebErrorStatus.ToString();
        _settled = true;
        Log.Warn(Category, $"控制台页面没能打开：{e.WebErrorStatus}");
        Show($"打不开 {_url}\n（{e.WebErrorStatus}）");
    }

    /// <summary>
    /// 网页自己报「皮肤穿好了、内容画出来了」的那一下。只认当前绑定服务器那一源、且消息恰好是
    /// <see cref="EmbyWebConsole.ContentReadyMessage"/> —— 这个控件里会跑任何被载入的页面，别的站点
    /// 发什么都推不动这一页。
    /// </summary>
    private void OnWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Live || _released || !SameOrigin(e.Source, _url)) return;

        string message;
        try { message = e.TryGetWebMessageAsString(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            Log.Debug(Category, "控制台发来的消息不是文本，忽略");
            return;
        }

        if (!string.Equals(message, EmbyWebConsole.ContentReadyMessage, StringComparison.Ordinal)) return;
        Reveal(_generation);
    }

    /// <summary>
    /// 浏览器进程死了。这一步必须自己收尾：进程一死，<c>AddScriptToExecuteOnDocumentCreatedAsync</c>、
    /// <c>ExecuteScriptAsync</c> 和导航全都不会给结果，页面会永远停在加载态上，看门狗也等不到
    /// <c>NavigationCompleted</c>（它只在导航发起之后才启动，卡在启动阶段就轮不上）。
    /// </summary>
    private void OnCoreProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Warn(Category, $"内嵌浏览器进程失败：{e.ProcessFailedKind}（exit={e.ExitCode}，{e.Reason}）");
        if (_released || _settled) return;

        _error = e.ProcessFailedKind switch
        {
            CoreWebView2ProcessFailedKind.BrowserProcessExited => "内嵌浏览器进程退出了",
            CoreWebView2ProcessFailedKind.RenderProcessExited => "内嵌浏览器的渲染进程崩溃了",
            _ => $"内嵌浏览器出了问题（{e.ProcessFailedKind}）"
        };
        _settled = true;
        Show($"{_error}。可以点右上角「用浏览器打开」看同一个页面，或关掉设置窗口重开一次。");
    }

    /// <summary>两个地址的协议、主机与非默认端口是否一致；路径与查询不参与。</summary>
    private static bool SameOrigin(string? source, string address)
    {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(address)) return false;
        return Uri.TryCreate(source, UriKind.Absolute, out var from)
            && Uri.TryCreate(address, UriKind.Absolute, out var to)
            && string.Equals(from.GetLeftPart(UriPartial.Authority), to.GetLeftPart(UriPartial.Authority),
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 就绪信号迟迟不来时的兜底（插件页结构特殊、服务器响应很慢）。到点就显形，绝不把人卡在加载圈里。
    /// </summary>
    private async Task RevealWhenReadyAsync(int generation)
    {
        await Task.Delay(ReadyTimeout);
        if (IsCurrentLoad(generation)) Reveal(generation);
    }

    /// <summary>
    /// 撤掉原生加载态，把网页显出来。同一轮只做一次：网页可能重复报就绪，兜底超时也会走到这里。
    /// </summary>
    private void Reveal(int generation)
    {
        if (!IsCurrentLoad(generation) || _contentReady) return;

        _contentReady = true;
        LoadingOverlay.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = false;
        Web.Opacity = 1;
        Web.IsHitTestVisible = true;
    }

    /// <summary>
    /// 把内嵌浏览器上那些一眼是「浏览器」的东西关掉。纯宿主设置：状态栏、开发者工具、缩放、触控板滑动
    /// 导航、自带错误页，以及右键菜单里除编辑动作之外的项。网页自己的行为一样不动。
    /// </summary>
    private void ConfigureCore(CoreWebView2 core)
    {
        var settings = core.Settings;
        // 悬停链接时左下角那条 URL 预览，是最容易认出「这是内嵌网页」的一处。
        settings.IsStatusBarEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        // 断网时只显示 Momoka 自己的提示，不显示 Edge 的错误页。
        settings.IsBuiltInErrorPageEnabled = false;
        // 加速键整组关掉：F5／Ctrl+R／Ctrl+P／Ctrl+S／Ctrl+U 在这里都属于浏览器而不属于应用；
        // 编辑键（Ctrl+C/V/X/A/Z）不受这一位影响，输入框照常可用。
        settings.AreBrowserAcceleratorKeysEnabled = false;
        core.ContextMenuRequested += OnContextMenuRequested;
    }

    /// <summary>
    /// 右键菜单里留下的那几个编辑动作。按快捷键认而不是按文案认：Edge 的菜单文案会跟着系统语言变，
    /// 而「Ctrl+C」这一串在任何语言下都是同一串。
    /// </summary>
    private static readonly string[] EditShortcuts =
        ["Ctrl+X", "Ctrl+C", "Ctrl+V", "Ctrl+A", "Ctrl+Z", "Ctrl+Y"];

    /// <summary>
    /// 右键菜单只留编辑动作。非编辑区没有可用项时整份菜单不弹 —— 「检查／打印／另存为／查看源代码」
    /// 在这个窗口里没有任何意义。
    /// </summary>
    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            for (var index = e.MenuItems.Count - 1; index >= 0; index--)
            {
                var item = e.MenuItems[index];
                if (item.Kind == CoreWebView2ContextMenuItemKind.Command
                    && EditShortcuts.Contains(item.ShortcutKeyDescription, StringComparer.Ordinal)) continue;
                e.MenuItems.RemoveAt(index);
            }

            if (e.MenuItems.Count == 0) e.Handled = true;
        }
        catch (Exception error)
        {
            // 菜单没收敛成不该把这一页弄崩：让它照浏览器原样弹出来就好。
            Log.Debug(Category, $"右键菜单没能收敛：{error.Message}");
        }
    }

    private void OnNavigationStarting(WebView2 sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Live || !ReferenceEquals(sender, Web) || e.IsRedirected
            || !_observedNavigationIds.Add(e.NavigationId)) return;

        int generation;
        if (_pendingNavigation is { } pending)
        {
            // Match the sole issued request, not the latest route or a credential/trust policy.
            // AbsoluteUri retains the fragment; a same-URL refresh keeps the original generation.
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var started)
                || !Uri.TryCreate(pending.Url, UriKind.Absolute, out var target)
                || !string.Equals(started.AbsoluteUri, target.AbsoluteUri, StringComparison.Ordinal)) return;
            generation = pending.Generation;
            _pendingNavigation = null;
        }
        else
        {
            // A queued app request has priority over late events from the document being replaced.
            if (_queuedNavigation is not null || _navigationDispatchQueued) return;
            // Web-side full-page fallbacks invalidate inline/render/sample work. Redirects keep
            // the original ID/generation; hash-only routes do not enter this handler.
            BeginLoad();
            generation = _generation;
            Say("正在载入服务器设置…");
            _ = GiveUpAsync(generation);
        }

        _documentNavigationId = null;
        _navigation = (e.NavigationId, generation);
        DispatchQueuedNavigation();
    }

    /// <summary>
    /// A link the console wants to open in a new window — its 「帮助」 entries, mostly. Hands it to the
    /// system browser: a second WebView with no chrome is a dead end for the person looking at it.
    /// </summary>
    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        Open(e.Uri);
    }

    /// <summary>
    /// One look at what the web client ended up doing with the seeded session: which route it settled on,
    /// which theme it resolved to, and whether it has a server record. Jellyfin receives its server id in
    /// the seed, so this record is configuration evidence, not proof of authentication. No credential is returned.
    /// <para>
    /// 主题读的是 <c>&lt;html&gt;</c> 上那个 <c>theme-*</c> 类名（<c>skinmanager.js</c> 挑好主题后就加在
    /// 那儿），所以它答的是「网页端最后真的用了哪套」，而不是「我们请求了哪套」—— 跟随主题这件事只有
    /// 这一句话能证明成或不成。
    /// </para>
    /// </summary>
    private async Task SampleAsync(int generation)
    {
        await Task.Delay(SampleDelay);
        if (!IsCurrentLoad(generation) || Web.CoreWebView2 is null) return;

        try
        {
            var recordLabel = _scope?.Connection.IsJellyfin == true ? "服务器记录已配置 " : "服务器 id ";
            var json = await Web.ExecuteScriptAsync($$"""
                (function () {
                  try {
                    var data = JSON.parse(localStorage.getItem({{JsonSerializer.Serialize(_storageKey)}}) || "null");
                    var servers = data && Array.isArray(data.Servers) ? data.Servers : [];
                    var id = "未填";
                    for (var i = 0; i < servers.length; i++) if (servers[i] && servers[i].Id) { id = "已填"; break; }

                    var theme = "(无)";
                    var names = (document.documentElement.className || "").split(" ");
                    for (var j = 0; j < names.length; j++)
                      if (names[j].indexOf("theme-") === 0) { theme = names[j].substring(6); break; }

                    return "路由 " + (location.hash || "(无)") + "  ·  主题 " + theme + "  ·  " + {{JsonSerializer.Serialize(recordLabel)}} + id;
                  } catch (e) { return "取样出错：" + e; }
                })();
                """);
            if (!IsCurrentLoad(generation)) return;

            var text = JsonSerializer.Deserialize<string>(json);
            _client = string.IsNullOrWhiteSpace(text) ? "没有取到" : text!;
            Say(_client);
        }
        catch (Exception error)
        {
            if (IsCurrentLoad(generation)) _client = $"取样失败：{error.Message}";
        }
        finally
        {
            // 上一轮的取样不许替这一轮宣布「问完了」—— 自检的 Settled 那一关读的就是这个字段。
            if (IsCurrentLoad(generation)) _settled = true;
        }
    }

    /// <summary>
    /// The 自检 must not sit on a page that will never answer. An unreachable address can leave a navigation
    /// hanging for far longer than the walk's own budget, so past this point the page settles and says it did
    /// not finish rather than pretending it is still working.
    /// </summary>
    private async Task GiveUpAsync(int generation)
    {
        await Task.Delay(LoadTimeout);
        if (!IsCurrentLoad(generation) || _settled) return;

        _settled = true;
        _client = $"{LoadTimeout.TotalSeconds:0} 秒内没有结果";
        Log.Warn(Category, $"控制台 {LoadTimeout.TotalSeconds:0} 秒内既没载入也没报错");
        Say("载入很慢，还在等服务器…");
        // 等这么久还没结果，就别再让人对着加载圈了：把网页（哪怕是空的）显出来，下面还有读数说明状态。
        Reveal(generation);
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (Web.CoreWebView2 is not { } core || _url.Length == 0 || !Live) return;

        BeginLoad();
        Say("正在重新载入…");
        try
        {
            await EnsureSignInSeedAsync(core);
            if (!Live) return;
            NavigateFullPage(core, _url);
        }
        catch (Exception error) { if (Live) FailQueuedNavigation(error.Message); }
        _ = GiveUpAsync(_generation);
    }

    private void OnSeedIdentityChanged(object? sender, EmbySessionScope scope)
    {
        if (!ReferenceEquals(scope, _scope) || !Live) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!Live || Web.CoreWebView2 is not { } core) return;
            try { await EnsureSignInSeedAsync(core); }
            catch (Exception error) { if (Live) FailQueuedNavigation(error.Message); }
        });
    }

    private void OnSeedSourcesChanged(object? sender, EventArgs args)
    {
        if (_scope is { } scope) OnSeedIdentityChanged(sender, scope);
    }

    /// <summary>
    /// 把这一趟的会话登记成「文档创建时执行」的脚本。返回 <c>true</c> 只代表脚本真的登记上了 ——
    /// 超时、已释放、或这份连接本来就该走网页自己的登录流程，都返回 <c>false</c>，让读数照实说话。
    /// </summary>
    private async Task<bool> EnsureSignInSeedAsync(CoreWebView2 core)
    {
        await _seedGate.WaitAsync(_lifetime.Token);
        try
        {
            if (!Live || _scope is not { } scope) return false;
            var connection = await scope.ExecuteAsync((client, _) => Task.FromResult(client.Connection), _lifetime.Token);
            if (!Live) return false;
            if (_seedConnection == connection) return _signInScript is not null;
            if (_signInScript is { } old) core.RemoveScriptToExecuteOnDocumentCreated(old);
            _signInScript = null;
            _seedConnection = null;
            if (connection.IsJellyfin && string.IsNullOrWhiteSpace(connection.ServerId)) return false;

            // 登记不上不等于打不开：宁可让网页自己要求登录，也不能把整页卡在加载态上（见 StartupTimeout）。
            // 未登记时 _seeded 保持 false，自检与读数都照实说「没注入」。
            string added;
            try
            {
                added = await AwaitBrowserAsync(
                    core.AddScriptToExecuteOnDocumentCreatedAsync(EmbyWebConsole.SignInScript(connection)).AsTask(),
                    _lifetime.Token);
            }
            catch (TimeoutException)
            {
                Log.Warn(Category, $"免登录脚本 {StartupTimeout.TotalSeconds:0} 秒没有登记上：浏览器进程没有回应，"
                    + "这一趟按未注入继续，网页会自己要求登录");
                return false;
            }

            if (!Live) { core.RemoveScriptToExecuteOnDocumentCreated(added); return false; }
            _signInScript = added;
            _seedConnection = connection;
            return true;
        }
        finally { _seedGate.Release(); }
    }

    private void OnOpenInBrowser(object sender, RoutedEventArgs e)
    {
        if (Live) Open(_url);
    }

    private void Open(string url)
    {
        if (_launcher is null || string.IsNullOrWhiteSpace(url)) return;

        try
        {
            _launcher.OpenUrl(url);
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"打不开 {url}：{error.Message}");
        }
    }

    /// <summary>Puts a sentence where the console would have been, and takes the empty control off screen.</summary>
    private void Show(string message)
    {
        Notice.Text = message;
        NoticePanel.Visibility = Visibility.Visible;
        LoadingOverlay.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = false;
        Web.Visibility = Visibility.Collapsed;
        Say("");
    }

    /// <summary>
    /// Lets go of the browser. Called both on navigating away and when the settings window is hidden, because
    /// a hidden window holding a live WebView2 is a browser process the user cannot see and did not ask for.
    /// The page instance is not reused afterwards — the hosted frame builds a new one on the next visit — so
    /// closing rather than merely stopping is the right cleanup.
    /// </summary>
    public void Release()
    {
        if (_released) return;
        _released = true;
        _generation++;
        _navigation = null;
        _documentNavigationId = null;
        _pendingNavigation = null;
        _queuedNavigation = null;
        _navigationDispatchQueued = false;
        _observedNavigationIds.Clear();
        if (_session is not null)
        {
            _session.PermissionsChanged -= OnSeedIdentityChanged;
            _session.SourcesChanged -= OnSeedSourcesChanged;
        }
        if (_themeChanged is { } theme) ThemeHost.Changed -= theme;
        _themeChanged = null;
        _lifetime.Cancel();
        _lifetime.Dispose();

        try
        {
            Web.NavigationStarting -= OnNavigationStarting;
            Web.NavigationCompleted -= OnNavigationCompleted;
            if (Web.CoreWebView2 is { } core)
            {
                core.NewWindowRequested -= OnNewWindowRequested;
                core.WebMessageReceived -= OnWebMessage;
                core.ContextMenuRequested -= OnContextMenuRequested;
                core.ProcessFailed -= OnCoreProcessFailed;
            }
            Web.Close();
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"关闭内嵌控制台时出错：{error.Message}");
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }

    /// <summary>这一趟皮肤要用的主题事实。画布永远是实色窗口色，见 <see cref="Attach"/>。</summary>
    private WebConsoleSkinOptions SkinOptions() =>
        new(ThemeHost.Current, ThemeHost.TransparencyEnabled, TransparentCanvas: false);

    /// <summary>
    /// 主题变了（「跟随系统」时 Windows 切深浅最常见）。只换 CSS 变量与浏览器的深浅方案，不重载网页 ——
    /// 正在填的表单、滚动位置和已打开的弹窗都留着。
    /// </summary>
    private void OnThemeChanged(UiTheme theme)
    {
        if (!Live || _released || Web.CoreWebView2 is not { } core) return;

        core.Profile.PreferredColorScheme = theme.IsDark
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;
        var canvas = ThemeHost.ToColor(theme.Colors.Window);
        Web.DefaultBackgroundColor = canvas;
        if (_immersive) WebFrame.Background = new SolidColorBrush(canvas);
        _ = ApplySkinVariablesAsync(core);
    }

    private async Task ApplySkinVariablesAsync(CoreWebView2 core)
    {
        try
        {
            await core.ExecuteScriptAsync(EmbyWebConsole.UpdateSkinVariablesScript(SkinOptions()));
        }
        catch (Exception error)
        {
            // 变量没换成不该把这一页弄坏：网页还留着上一套颜色，重进一次就好了。
            Log.Debug(Category, $"换主题时没能更新网页变量：{error.Message}");
        }
    }
}
