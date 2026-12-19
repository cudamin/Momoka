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
        var anonymous = ProbeEntry.IsAnonymous(options);
        try
        {
            var language = UiLanguages.System;
            if (!anonymous)
            {
                _container = ShellServices.Build(options.Paths, selfCheck: ProbeEntry.IsSelfCheck(options));
                language = _container.GetRequiredService<ISettingsService>().Settings.Ui.Language;
            }
            Localization.UiLanguage.Initialize(language);
            InitializeComponent();
        }
        catch (Exception error)
        {
            // Strict-load failures must still produce this run's self-check report even though
            // settings now load before OnLaunched, where startup errors were previously caught.
            ProbeEntry.ReportSelfCheckCrash(options, error, "自检界面初始化失败");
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

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Instance = this;

        if (ProbeEntry.TryLaunch(_options)) return;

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
            if (!ProbeEntry.ApplyThemeOverride(_options, ui)) ThemeHost.Apply(ui);

            var icon = new StartupIconView();
            _window = new HostWindow { Content = icon };
            _window.Closed += OnWindowClosed;
            _window.BeforeCloseAsync = PrepareWindowCloseAsync;

            // 上次关掉时的尺寸、位置和最大化状态。`--maximized` 说了就最大化，没说就照上次那一档 —— 命令行是
            // 「这一次这么开」，记下来的那一份是「平时就这么开」，两者不冲突。摆得下摆不下由 HostWindow 问屏幕。
            _window.Show(
                !ProbeEntry.IsSelfCheck(_options) && (_options.StartMaximized || ui.WindowMaximized),
                _options.Screen,
                new WindowBounds(
                    ui.WindowLeft,
                    ui.WindowTop,
                    ui.WindowLeft + ui.WindowWidth,
                    ui.WindowTop + ui.WindowHeight));

            // A self-check must never consume the production activation signal.
            if (!ProbeEntry.IsSelfCheck(_options))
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

            ProbeEntry.ScheduleSelfCheck(_window, shell, services, _options);

            // After the window is up, not before: restoring a saved token is a round trip to the
            // server, and there is no reason for the user to watch a blank screen during it.
            _ = StartAsync(shell);
        }
        catch (Exception error)
        {
            Log.Error(Category, "创建主窗口失败", error);
            ProbeEntry.ReportSelfCheckCrash(_options, error, "自检窗口初始化失败");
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

        await ProbeEntry.ApplyToolingAsync(shell, _options).ConfigureAwait(true);
    }

    /// <summary>
    /// Records a XAML-thread crash on its way past. <c>e.Handled</c> is left alone, so the process still
    /// ends exactly as it did before — the only difference is that now there is a log line, and a
    /// self-check report that says 失败 instead of the previous run's stale 全部通过.
    /// </summary>
    private void OnXamlException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Log.Error(Category, $"界面线程未处理异常：{e.Message}", e.Exception);
        ProbeEntry.ReportSelfCheckCrash(_options, e.Exception, e.Message);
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

        // The single owner of final disposal for every singleton registration that implements
        // IDisposable — EmbySession, MusicPlaybackViewModel, ScrobblingService, DandanPlayClient and the
        // other long-lived services, not only the session. Normal close already awaited Shell
        // shutdown, which stopped music and scrobbling and awaited PlayerViewModel.ShutdownAsync (that
        // awaits DandanPlayClient.ShutdownAsync before the playback service); container dispose is the
        // idempotent last step. DandanPlayClient's synchronous Dispose only starts its already-owned
        // ShutdownAsync without blocking, so a close timeout that skipped that await still leaves the
        // async cleanup to the process exit rather than blocking the UI thread here.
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
