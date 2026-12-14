using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Composition;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using Momoka.Theming;

namespace Momoka.Shell;

/// <summary>
/// The XAML application object. It owns no window of its own — <see cref="HostWindow"/> is a plain
/// Win32 HWND and the UI lives in an island inside it — so this class exists mainly to give XAML a
/// resource scope and to be the thing <c>Application.Start</c> constructs.
/// </summary>
public partial class App : Application
{
    private const string Category = "启动";

    private readonly StartupOptions _options;

    /// <summary>
    /// The container, built here and owned here. This is the composition root: the one place that knows
    /// there is a container at all — the shell is handed it so each page can resolve what it needs, and
    /// nothing else in the app reaches for a provider.
    /// </summary>
    private ServiceProvider? _container;

    private HostWindow? _window;
    private ShellPage? _shell;
    private IDisposable? _activation;
    private SystemMediaSession? _mediaSession;
    private MediaSessionCoordinator? _mediaCoordinator;

    public App(StartupOptions options)
    {
        _options = options;
        // Resolve the preference before InitializeComponent loads any localized XAML. Anonymous
        // probes must not construct the production container or read saved accounts.
        var anonymous = options.ProbeShell || options.ProbeSubtitles || options.ProbeStandalonePlayback
            || options.ProbeComposition || options.ProbeCursor || options.ProbePlayerMotion
            || options.ProbeMediaSession;
        try
        {
            var language = UiLanguages.System;
            if (!anonymous)
            {
                _container = ShellServices.Build(options.Paths, selfCheck: options.SelfCheck);
                language = _container.GetRequiredService<ISettingsService>().Settings.Ui.Language;
            }
            Localization.UiLanguage.Initialize(language);
            InitializeComponent();
        }
        catch (Exception error)
        {
            // Strict-load failures must still produce this run's self-check report even though
            // settings now load before OnLaunched, where startup errors were previously caught.
            if (options.SelfCheck) ShellSelfCheck.ReportCrash(options, error, "自检界面初始化失败");
            _container?.Dispose();
            _container = null;
            throw;
        }

        // Program hooks AppDomain.UnhandledException, which does not see this: an exception thrown on the
        // UI thread — a template that fails to realise, a converter that throws — is raised here by XAML
        // and then fail-fasts the process, bypassing the AppDomain event entirely. Without this handler
        // such a crash left no trace at all: no log line, no report, just an exit code. That is how an
        // `InfoBadge Value="当前"` (an int property given a string, which the XAML compiler accepts and
        // the row realiser does not) sat in the servers page unnoticed.
        //
        // Handled stays false on purpose. Swallowing it would leave the UI in a state nobody designed,
        // and the point here is to say what happened, not to carry on regardless.
        UnhandledException += OnXamlException;
    }

    internal static App? Instance { get; private set; }

    internal HostWindow? Window => _window;

    internal bool SubtitleProbeActive => _options.ProbeSubtitles;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Instance = this;

        if (_options.ProbeShell)
        {
            _ = ShellNavigationProbe.RunAsync(_options);
            return;
        }

        if (_options.ProbeSubtitles)
        {
            _ = SubtitleSettingsProbe.RunAsync(_options);
            return;
        }

        if (_options.ProbeStandalonePlayback)
        {
            _ = StandalonePlaybackProbe.RunAsync(_options);
            return;
        }

        // 与 Program.cs 的探针分派同一套次序（Composition → Cursor → Motion）：两个开关同时出现时，
        // 这里执行的那一个必须就是 Program 选定目录与退出码的那一个。
        if (_options.ProbeComposition)
        {
            // No DI, settings, login, activation listener or PlaybackService in this process.
            _ = CompositionPlaybackProbe.RunAsync(_options);
            return;
        }

        if (_options.ProbeCursor)
        {
            _ = CursorVisibilityProbe.RunAsync(_options);
            return;
        }

        if (_options.ProbePlayerMotion)
        {
            _ = PlayerMotionProbe.RunAsync(_options);
            return;
        }

        if (_options.ProbeMediaSession)
        {
            _ = MediaSessionProbe.RunAsync(_options);
            return;
        }

        _ = LaunchWindowAsync();
    }

    private async Task LaunchWindowAsync()
    {
        try
        {
            var services = _container ?? throw new InvalidOperationException("Application services were not initialized");
            var settings = services.GetRequiredService<ISettingsService>();
            var ui = settings.Settings.Ui;
            Views.HomeMotion.ApplyPreference(ui.AnimationsEnabled);
            // 封面文字对齐在任何一个卡片出现之前先落地：设置里选了向左对齐，第一帧就不该先居中再跳。
            CardCaption.Apply(ui.CardCaptionAlignment);
            ShellPrefs.ApplyTrailers(settings.Settings.Trailer);

            // 主题在任何一个控件出现之前先落地。晚一步就会看见「先绿一下再变成紫」那种闪色，因为
            // Palette.xaml 里的字面值先画了第一帧。这里只改画刷的颜色，不动 Application.RequestedTheme
            // —— 那个属性只在内容加载前可写，而浅色主题靠的是各元素树的 ElementTheme（见 ThemeHost）。
            //
            // 平常按整份界面设置合成（色板、选择模式、主题色、透明效果）；--theme 只压住这一次运行看到的
            // 色板，故意不写回 ui.Theme：关窗时 OnWindowClosed 会把整份设置存盘，赋一次值就等于替用户改了主题。
            if (_options.Theme is { Length: > 0 } asked)
            {
                var theme = UiThemes.Resolve(asked);
                ThemeHost.Apply(theme, ui.TransparencyEffects);

                Log.Info(Category, string.Equals(theme.Id, asked, StringComparison.OrdinalIgnoreCase)
                    ? $"--theme：这一次用「{theme.Name}」（{theme.Id}），设置文件里仍是「{ui.Theme}」"
                    : $"--theme：认不出「{asked}」，回落到「{theme.Name}」（{theme.Id}）");
            }
            else
                ThemeHost.Apply(ui);

            var icon = new StartupIconView();
            _window = new HostWindow { Content = icon };
            _window.Closed += OnWindowClosed;
            _window.BeforeCloseAsync = PrepareWindowCloseAsync;

            // 上次关掉时的尺寸、位置和最大化状态。`--maximized` 说了就最大化，没说就照上次那一档 —— 命令行是
            // 「这一次这么开」，记下来的那一份是「平时就这么开」，两者不冲突。摆得下摆不下由 HostWindow 问屏幕。
            _window.Show(
                !_options.SelfCheck && (_options.StartMaximized || ui.WindowMaximized),
                _options.Screen,
                new WindowBounds(
                    ui.WindowLeft,
                    ui.WindowTop,
                    ui.WindowLeft + ui.WindowWidth,
                    ui.WindowTop + ui.WindowHeight));

            // A self-check must never consume the production activation signal.
            if (!_options.SelfCheck)
            {
                var dispatcher = DispatcherQueue.GetForCurrentThread();
                _activation = ActivationListener.Start(
                    _options.ActivationEventName,
                    action => dispatcher.TryEnqueue(() => action()),
                    () => _window?.Activate());
            }

            // 先让合成器拿到图标，再在 UI 线程创建整棵外壳。等待首帧期间用户可以直接关窗。
            var rendered = await icon.WaitForFrameAsync().ConfigureAwait(true);
            if (_window.IsClosing || _container is null) return;
            if (rendered) Log.Info(Category, "启动图标首帧已提交");

            // 设置里配了的截图目录（设置 → 播放器）也要一开始就在。mpv 会在第一张截图时自己建它，可「关于」卡
            // 的「打开」和自检的「截图有落点」都等不到那一张。建失败不挡启动：没有这块盘的机器照样能用，
            // 真去截图那一下会当场面报，日志里留一行。
            try
            {
                var configured = services.GetRequiredService<AppSettings>().Mpv.ScreenshotDirectory;
                Directory.CreateDirectory(AppPaths.ResolveScreenshotDirectory(configured, _options.Paths.ScreenshotDirectory)!);
            }
            catch (Exception error)
            {
                Log.Warn(Category, "建配置的截图目录失败", error);
            }

            // The one piece of startup housekeeping, started and not awaited: pruning the image cache is a
            // walk of a directory tree, and nothing on screen is waiting for it.
            var images = services.GetRequiredService<EmbyImageStore>();
            images.PruneInBackground();

            // 「新增可在设置中调整图片缓存大小的功能」. The settings page lives in a second window and has no handle
            // on the image store, so it writes the number, saves, and shouts — the same rope 默认收起侧边栏
            // already uses. Subscribed here rather than in a page because this is where the store is:
            // App outlives every page, so there is nothing to unsubscribe.
            //
            // A prune only when the budget really changed. ShellPrefs carries the whole UiSettings, so this fires
            // for a theme swatch and a sidebar toggle too, and a directory walk plus file deletes is not
            // something 「the user pressed a different switch」 should cost.
            ShellPrefs.Changed += changed =>
            {
                if (images.Retarget(ImageCachePolicy.BudgetBytes(changed.ImageCacheMegabytes)))
                    images.PruneInBackground();
            };

            var shell = services.GetRequiredService<ShellPage>();
            shell.Attach(services);
            shell.ShowStartup(icon.Source);
            _shell = shell;
            _window.Content = shell;

            // The entire video contract, closed here: the integrated player answers with the
            // shell player page's panel. 独占模式 never asks it at all — the picture lives in
            // mpv's own top-level window and no page of ours hosts a surface for that playback.
            // The delegate is read afresh for every launch, so this line only ever names the
            // default. The backend only ever calls it from inside a playback, which cannot
            // happen before the user has navigated somewhere.
            services.GetRequiredService<PlaybackBackendFactory>().VideoSurface =
                () => _shell.PlayerRoot.VideoSurface;
            shell.AttachWindow(_window);

            // The integrated SpriteVisual fills the host client area. Standalone owns a different HWND.
            var hdr = new WindowsHdrDisplay();
            var host = _window.Handle;
            services.GetRequiredService<PlaybackService>().AttachHdr((native, previous) =>
            {
                var window = native ?? host;
                if (window == IntPtr.Zero || native == host || Interop.Native.GetAncestor(window, Interop.Native.GaRoot) != window
                    || Interop.Native.GetWindowThreadProcessId(window, out var pid) == 0 || pid != Environment.ProcessId)
                    return new();
                return hdr.FromWindow(window, previous);
            }, hdr);

            // The system media card is real-window state: anonymous probes returned above, and the
            // trailer/preview MediaPlayers keep CommandManager disabled so they cannot publish one.
            try
            {
                var dispatcher = services.GetRequiredService<IUiDispatcher>();
                _mediaSession = new SystemMediaSession(_window.Handle, dispatcher);
                if (_mediaSession.IsAvailable)
                {
                    _mediaCoordinator = new MediaSessionCoordinator(
                        services.GetRequiredService<PlaybackService>(),
                        services.GetRequiredService<MusicPlaybackViewModel>(),
                        services.GetRequiredService<PlayerViewModel>(),
                        services.GetRequiredService<EmbyImageStore>(),
                        _mediaSession,
                        dispatcher);
                }
            }
            catch (Exception error)
            {
                Log.Warn(Category, "系统媒体会话初始化失败；本次运行不显示系统媒体卡片", error);
            }

            if (_options.SelfCheck) ShellSelfCheck.ScheduleFor(_window, shell, services, _options);

            // After the window is up, not before: restoring a saved token is a round trip to the
            // server, and there is no reason for the user to watch a blank screen during it.
            _ = StartAsync(shell);
        }
        catch (Exception error)
        {
            Log.Error(Category, "创建主窗口失败", error);
            if (_options.SelfCheck) ShellSelfCheck.ReportCrash(_options, error, "自检窗口初始化失败");
            Exit();
        }
    }

    private async Task StartAsync(ShellPage shell)
    {
        await shell.StartAsync().ConfigureAwait(true);

        if (_container?.GetRequiredService<SettingsStore>().LegacyCredentialRecoveryPending == true)
        {
            shell.Notify(UiText.Translate("无法加密旧版账号凭据，已保留原设置，本次暂停保存。请检查 Windows 用户环境后重启 Momoka。"),
                InfoBarSeverity.Warning);
        }

        // 「开启应用后自动检查有没有新版本」：开关在设置 → 关于，关着时外壳那一趟什么都不做（见
        // ShellPage.CheckForUpdatesAsync —— 「关掉就不再联网检查」落地的地方就是那里）。不 await：一趟网络请求
        // 不该拖住下面那串工具开关，也拖不住窗口显示。工具运行（自检、--show-*、--play、--theme）跳过 ——
        // 一个「发现新版本」的对话框会压在正要拍的那一页上。
        if (!_options.Tooling) _ = shell.CheckForUpdatesAsync();

        // Tooling: --show-settings presses 设置, which is a second window and therefore the one part of the
        // UI a screenshot cannot reach by waiting. Defaults to 界面 rather than the card the button opens on,
        // because what a shot of this window is usually wanted for is the theme swatches; another card is
        // 「--show-settings 关于」. First of the four, because it takes activation: a flyout left open by
        // --show-library would light-dismiss the moment it appeared.
        if (_options.ShowSettings) shell.ShowSettings(_options.SettingsCategory ?? "界面");

        // Tooling: --show-library leaves the app on a library with its sort menu open, which is the
        // one state a screenshot has to be taken from and cannot be reached by waiting.
        if (_options.ShowLibrary) await shell.ShowLibrarySortAsync().ConfigureAwait(true);

        // Tooling: --show-menu 把主页第一张卡的「更多」菜单弹开 —— 同上，一张浮层等不出来，而这台机器上注不进
        // 鼠标事件。摆在换页的那几个开关之前：一次导航就把浮层散掉了。
        if (_options.ShowMenu) await shell.ShowCardMenuAsync().ConfigureAwait(true);

        // Tooling: --show-preview 把主页一张看得见的卡的封面预览摆出来留着。同 --show-menu 的理由：这块
        // 面板要指针停满一秒才出现，而这台机器上注不进鼠标事件；照片里要看的是它自己的排版，不是等不等得到。
        if (_options.ShowPreview) await shell.ShowCardPreviewAsync().ConfigureAwait(true);

        // Tooling: --show-detail clicks a poster and stays on whatever that click opened, which is how a
        // screenshot can be compared against Emby Theater's own detail page. --show-episode clicks one
        // card further, onto the page of a file, which is the only page 媒体信息 appears on. --scroll-end
        // then pulls that page to the bottom, where the body's glass panels and the picture behind them are;
        // --scroll-half stops halfway, which is the only place the title strip's wash is visibly a gradient.
        if (_options.ShowDetail || _options.ShowEpisode)
            await shell.ShowDetailAsync(_options.ShowEpisode, _options.ScrollEnd, _options.ScrollHalf)
                .ConfigureAwait(true);

        // Tooling: --show-cover 在详情页之上把「修改媒体封面图」那一张面板弹开留着。对话框只在一条命令跑着
        // 的时候存在，而这条路上什么都点不进去（这台机器注不进鼠标事件），所以它必须是自己的一个开关。摆在
        // --show-detail 之后 —— 它自己就走一遍那一步，先弹面板再走就白走了。
        if (_options.ShowCover) await shell.ShowCoverAsync().ConfigureAwait(true);

        // Tooling: --show-missing 在详情页之上把「查看遗漏集」那张表弹开留着。同 --show-cover 的位置和理由 ——
        // 对话框只在一条命令跑着的时候存在，它自己就走一遍 --show-detail 那一步。
        if (_options.ShowMissing) await shell.ShowMissingAsync().ConfigureAwait(true);

        // Tooling: --show-identify 在详情页之上把「识别」那张表弹开留着。同 --show-cover 的位置和理由 ——
        // 对话框只在一条命令跑着的时候存在，它自己就走一遍 --show-detail 那一步。
        if (_options.ShowIdentify) await shell.ShowIdentifyAsync().ConfigureAwait(true);

        // Tooling: --show-refresh 在详情页之上把「刷新元数据」那张表弹开留着。同 --show-cover 的位置和理由 ——
        // 对话框只在一条命令跑着的时候存在，它自己就走一遍 --show-detail 那一步。这一条对服务器是只读的：
        // 表弹开之后没有人按那颗「刷新」，所以一个字节都不会发出去。
        if (_options.ShowRefresh) await shell.ShowRefreshAsync().ConfigureAwait(true);

        // Tooling: --show-picker 把详情页的一颗下拉弹开留着（字幕优先，没有字幕轨的片子退到音频）。
        // 同 --show-cover 的位置：它自己就走一遍 --show-detail 那两步（已经在详情页上就不走），
        // 所以摆在那一步之后。
        if (_options.ShowPicker) await shell.ShowPickerMenuAsync().ConfigureAwait(true);

        // Tooling: --play puts real video on screen. Last, because it does not come back until playback
        // has ended, and because it collapses everything --show-library was for.
        if (_options.PlayFirst) await shell.PlayFirstAsync().ConfigureAwait(true);

        // Tooling: --show-osd 把播放浮层摆上来留着，一个字节的视频都不播。摆在最后一个不换页的位置 —— 它画在
        // 当前页之上，而上面那几个开关都会换页或者抢走激活，一次导航就把它抹掉了；--play 之后就更没意义（那一句
        // 不回来）。
        if (_options.ShowOsd) shell.ShowPlayerChrome(_options.OsdState);

        // Tooling: --hide-cursor 把播放层摆上来、计时器照常跑，然后什么都不动 —— 两秒后指针就该消失。摆在
        // --show-osd 之后：那一个把浮层钉住不许收，两个一起用互相打架（注释里已经写了别一起用）。
        if (_options.HideCursor) shell.HoldCursorForDemo();
    }

    /// <summary>
    /// Records a XAML-thread crash on its way past. <c>e.Handled</c> is left alone, so the process still
    /// ends exactly as it did before — the only difference is that now there is a log line, and a
    /// self-check report that says 失败 instead of the previous run's stale 全部通过.
    /// </summary>
    private void OnXamlException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Log.Error(Category, $"界面线程未处理异常：{e.Message}", e.Exception);
        if (_options.SelfCheck) ShellSelfCheck.ReportCrash(_options, e.Exception, e.Message);
    }

    private async Task PrepareWindowCloseAsync()
    {
        _activation?.Dispose();
        _activation = null;
        try
        {
            if (_shell is not null) await _shell.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(true);
        }
        catch (TimeoutException) { Log.Warn(Category, "播放收尾超时，最终上报可能未完成"); }
        finally
        {
            // 设置收尾不受播放超时/异常影响，也不只取消 debounce。此时 UI 队列仍可捕获最后值。
            if (_container?.GetService<ISettingsService>() is { } settings
                && !await settings.FlushAsync().ConfigureAwait(true))
                Log.Warn(Category, "退出前设置排空失败，内存修改尚未全部保存");
        }
    }

    private void OnWindowClosed()
    {
        // Before the shell and the container: the coordinator unsubscribes from both view models,
        // and the session clears its card while the controls object is still usable.
        _mediaCoordinator?.Dispose();
        _mediaCoordinator = null;
        _mediaSession?.Dispose();
        _mediaSession = null;

        ThemeHost.StopSystemWatch();
        _activation?.Dispose();
        _activation = null;

        // 窗口关了就忘了自己多大、在哪块屏：这一句是把它记住的地方。趁 _shell 和容器都还在，而窗口那一头已经在
        // WM_CLOSE 上把几何量下来了（发出这个事件的 WM_DESTROY 里 Handle 已经是 0，那时候什么都问不出来）。
        // 写进那份就地编辑的设置对象，底下那句 Save 一并落盘 —— 单独写一次盘就是同一个文件在一次退出里写两遍。
        RememberWindow();

        // Before the container: the player holds a cancellation source tied to the session, and a poll still
        // waiting on a half-second delay would otherwise come back to a session that had been disposed.
        _shell?.Shutdown();
        _shell = null;

        // The settings document is edited in place by the settings page and written on the way out, which is
        // what makes an edit survive an exit. Done here rather than by anything in the container: no
        // registration writes it on dispose. BeforeClose 已排空滑块；这里的同步保存再包含最终窗口几何量。
        _container?.GetService<ISettingsService>()?.Save();

        // Closes the session's sockets. The session is the only registration that implements IDisposable —
        // everything else holds nothing the OS will not clean up on its own.
        _container?.Dispose();
        _container = null;

        Log.Info(Category, "主窗口已关闭");
        Exit();
    }

    /// <summary>
    /// Copies where the window ended up into the settings object, for <see cref="OnLaunched"/> to open at
    /// next time. Nothing is written when the run was told which screen to use (<c>--screen</c>, which every
    /// self-check carries): those runs drive the window on purpose — fullscreen, frame drags, a locked ratio
    /// switched on and off — and letting them write would mean a verification run decides what size the app
    /// opens at tomorrow.
    /// <para>
    /// A size of zero is left alone rather than stored, which is what a session that opened maximized and was
    /// never restored reports: 0 means 「never recorded」 and must keep meaning that, or the next launch would
    /// try to honour a window 0 pixels wide.
    /// </para>
    /// </summary>
    private void RememberWindow()
    {
        if (_window is null || _options.Screen != ScreenPlacement.WhereverWindows) return;
        if (_container?.GetService<ISettingsService>()?.Settings.Ui is not { } ui) return;

        var (bounds, maximized) = _window.Placement;

        ui.WindowMaximized = maximized;

        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        ui.WindowLeft = bounds.Left;
        ui.WindowTop = bounds.Top;
        ui.WindowWidth = bounds.Width;
        ui.WindowHeight = bounds.Height;
    }
}
