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
    public DashboardPage()
    {
        InitializeComponent();
        Loaded += (_, _) => HomeMotion.Reveal(PageLayout);
        Unloaded += (_, _) => HomeMotion.Stop(PageLayout);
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
                : JellyfinServerSettingsMenu.DefaultRouteFor(connection.Capabilities.Kind);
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

            WireCore(core);

            // 缺少公开服务器 ID 时保留网页自己的登录流程，不构造一个猜测的 Jellyfin 身份。
            if (!connection.Capabilities.UsesJellyfinWebConsole || !string.IsNullOrWhiteSpace(connection.ServerId))
            {
                var seeded = await EnsureSignInSeedAsync(core);
                if (!Live) return;
                // 只有真登记上才算数：超时或浏览器不回应时留在 false，读数与自检照实说「没注入」。
                if (seeded) _seeded = true;
            }

            if (!connection.Capabilities.UsesJellyfinWebConsole)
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
            if (!connection.Capabilities.UsesJellyfinWebConsole)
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
            await core.AddScriptToExecuteOnDocumentCreatedAsync(connection.Capabilities.UsesJellyfinWebConsole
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
