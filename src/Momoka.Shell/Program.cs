using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Momoka.Shell.Platform;
using Momoka.Shell.Security;
using static Momoka.Infrastructure.StartupArgs;

namespace Momoka.Shell;

/// <summary>What <see cref="Program"/> worked out before any XAML existed, handed to the app.</summary>
public sealed partial record StartupOptions
{
    public required string ActivationEventName { get; init; }

    public bool StartMaximized { get; init; }

    /// <summary>
    /// 跑测试的时候在哪块屏幕跑: which monitor the window opens on. 1-based in the order Windows enumerates
    /// them (<c>--screen 2</c>), <see cref="ScreenPlacement.Primary"/> for 「the main one」, and
    /// <see cref="ScreenPlacement.WhereverWindows"/> — the default for an ordinary launch — to leave the
    /// placement where Windows put it.
    /// <para>
    /// A self-check run defaults to <see cref="ScreenPlacement.Primary"/> instead, because it drives the real
    /// window: it goes fullscreen, it drags the frame about and it reads back the pixels it drew, so for the
    /// twenty seconds it lasts it owns a screen either way. 主屏是唯一一块保证装得下 1240 DIP 宽窗的屏
    /// （2026-12-02 用户令：以后测试都在主屏跑）；副屏放不下时裁掉的截图不算证据。
    /// <c>--screen=-2</c> 是同一个意思，显式点名主屏。
    /// </para>
    /// </summary>
    public int Screen { get; init; }

    /// <summary>
    /// 「这一次运行是工具在跑」：自检，或者任何一个只为让截图／探针看到某一屏而存在的开关（<c>--show-*</c>、
    /// <c>--play</c>、<c>--theme</c>、<c>--dump-ui</c>）。
    /// <para>
    /// 给启动时那一趟检查更新用：这些运行不显示更新横幅，以免遮住正要拍的页面，而且一次
    /// 截图不需要一次网络请求。普通启动（含 <c>--maximized</c>／<c>--screen</c>）不算工具，照常检查。
    /// </para>
    /// </summary>
    public bool Tooling { get; init; }

    public required AppPaths Paths { get; init; }
}

/// <summary>
/// The entry point. Its whole job is to make the process well-behaved before any window exists:
/// one instance at a time, a log that survives a crash, per-monitor DPI settled, and no unhandled
/// exception that takes the app down without saying why.
/// <para>
/// Written by hand rather than generated (DISABLE_XAML_GENERATED_MAIN) because the data-directory
/// migration and the single-instance mutex both have to run before the framework starts.
/// </para>
/// </summary>
internal static class Program
{
    private const string Category = "启动";

    /// <summary>
    /// Deliberately the same names the WinForms shell uses. The two shells share settings.json, the
    /// image cache and mpv's IPC pipe, so they must be mutually exclusive rather than merely
    /// distinguishable — two clients writing the same settings file is the failure this prevents.
    /// </summary>
    internal const string InstanceMutexName = @"Local\Momoka.SingleInstance.v3";

    private const string ActivationEventName = @"Local\Momoka.Activate.v3";

    /// <summary>
    /// The names every earlier build used, newest first. Kept for both generations still on a machine:
    /// a build from any of them shares settings.json, the image cache and mpv's IPC pipe with this one,
    /// so they have to stay mutually exclusive rather than merely distinguishable — the same reason
    /// <see cref="InstanceMutexName"/> is spelled the way it is. The v2 pair belongs to the WinForms
    /// shell, the v3 pair to the EmbyNian build that this rename replaced.
    /// </summary>
    private static readonly (string Mutex, string ActivationEvent)[] LegacyInstances =
    [
        (@"Local\EmbyNian.SingleInstance.v3", @"Local\EmbyNian.Activate.v3"),
        (@"Local\EmbyMpvClient.SingleInstance.v2", @"Local\EmbyMpvClient.Activate.v2"),
    ];

    private static RingBufferLogSink? _logBuffer;

    [STAThread]
    private static int Main(string[] args)
    {
        // Before anything creates a window: WinUI needs per-monitor v2, and so does our own HWND.
        // Fails harmlessly if the generated manifest already set it, in which case that value stands.
        Native.SetProcessDpiAwarenessContext(Native.DpiAwarenessPerMonitorV2);

        var paths = AppPaths.Default;

        if (ProbeEntry.TryRun(args, paths, out var probeExitCode)) return probeExitCode;

        PruneProbeArtifacts(paths.LogDirectory, beforeToolRun: false);

        // First real statement on purpose: everything below reads settings, and under the old name — or,
        // once this is installed as an MSIX, under the unpackaged build's own folder — they live
        // somewhere else. Never throws, so a failed migration cannot stop startup. The candidate order
        // and why the packaged case is first are in AppPaths.PriorRoots.
        var migratedFrom = new Momoka.Configuration.SettingsStore(paths, DpapiSecretProtector.Instance)
            .PrepareStartupData(AppPaths.PriorRoots);

        if (LegacyInstanceIsRunning() is { } legacyActivationEvent)
        {
            SignalRunningInstance(legacyActivationEvent);
            return 0;
        }

        using var existing = new Mutex(true, InstanceMutexName, out var isFirst);
        if (!isFirst)
        {
            SignalRunningInstance(ActivationEventName);
            return 0;
        }

        try
        {
            return Run(args, paths, migratedFrom, selfCheck: false);
        }
        finally
        {
            existing.ReleaseMutex();
        }
    }

    internal static int Run(string[] args, AppPaths paths, string? migratedFrom, bool selfCheck)
    {
        StartLogging(paths);

        if (migratedFrom is not null)
            Log.Info(Category, $"已从旧版数据目录迁移设置与缓存：{migratedFrom} → {paths.Root}");

        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Has／Text／Number 在 Core 的 Momoka.Infrastructure.StartupArgs 上（using static 引进来的），由
        // StartupArgsTests 钉着：整套验证工具都要先过这三个函数，而最容易读错的几种写法屏上一次也碰不到。
        var options = ProbeEntry.Apply(new StartupOptions
        {
            ActivationEventName = ActivationEventName,
            StartMaximized = Has(args, "--maximized"),
            Screen = Number(args, "--screen") ?? ScreenPlacement.WhereverWindows,
            Paths = paths
        }, args, selfCheck);

        var navigationTiming = ProbeEntry.StartNavigationTiming(options, paths, Category);

        try
        {
            using var desktopProbeSession = ProbeEntry.CreateDesktopSession(options);
            Log.Info(Category, $"{AppIdentity.TitleWithVersion} 启动（WinUI 3 外壳），数据目录 {paths.Root}");

            if (args.Length > 0) Log.Debug(Category, $"命令行参数：{string.Join(' ', args)}");

            WinRT.ComWrappersSupport.InitializeComWrappers();

            // 系统通知只在正式启动时注册（2026-11-13 用户令「订阅失败时使用系统通知」）。自检、探针和截图
            // 跑的是假服务器，会故意制造订阅失败 —— 那些失败不该弹进用户真实的通知中心。
            if (!ProbeEntry.IsToolingRun(options)) SystemNotification.Register();

            Application.Start(_ =>
            {
                // Without this an `await` on the UI thread can resume on the thread pool, which in a
                // XAML app means touching a UIElement off its own thread.
                var queue = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));

                // Application.Current takes ownership from here; the local exists only to say so.
                var app = new App(options);
                Log.Debug(Category, $"应用对象已创建：{app.GetType().FullName}");
            });

            Log.Info(Category, "正常退出");
            return ProbeEntry.ExitCode(options);
        }
        catch (Exception error)
        {
            Log.Error(Category, "启动失败", error);
            return 1;
        }
        finally
        {
            SystemNotification.Unregister();
            NavigationTiming.Stop();
            navigationTiming?.Dispose();
        }
    }

    /// <summary>
    /// 回收 logs 下过期的探针产物（口径见 <see cref="LogProbeArtifacts"/>）。单次最多删 64 个目录：
    /// 积压分几次启动清完，探针开窗前也不会被一次几百 GB 的删除拖住。
    /// </summary>
    internal static void PruneProbeArtifacts(string logDirectory, bool beforeToolRun)
    {
        void Prune()
        {
            try
            {
                var deleted = LogProbeArtifacts.Prune(logDirectory, DateTimeOffset.UtcNow,
                    LogProbeArtifacts.Retain, maximumDeletes: 64);
                if (deleted > 0) Log.Info(Category, $"已回收 {deleted} 个过期探针产物目录");
            }
            catch (Exception error)
            {
                // 清理是顺带的：失败只记一条，不能影响启动或探针。
                Log.Warn(Category, "回收过期探针产物失败", error);
            }
        }

        if (beforeToolRun) Prune();
        else _ = Task.Run(Prune);
    }

    private static void StartLogging(AppPaths paths)
    {
        _logBuffer = new RingBufferLogSink(1000);

        try
        {
            // 文件日志只依赖自己的目录，截图或缓存目录不可写不应关闭磁盘日志。
            Log.UseSink(new CompositeLogSink(new FileLogSink(paths.LogDirectory), _logBuffer));
        }
        catch (Exception)
        {
            // A read-only or missing LocalAppData must not stop the app; keep the in-memory log so
            // the diagnostics page still works this session.
            Log.UseSink(_logBuffer);
        }
    }

    /// <summary>The last 1000 log lines, for the diagnostics page.</summary>
    internal static RingBufferLogSink? LogBuffer => _logBuffer;

    private static void SignalRunningInstance(string eventName)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(eventName);
            signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The first instance is still starting up and has not created the event yet.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The activation event of the pre-rename build that is still open, or null when none is. Opening
    /// the mutex without acquiring it is enough to tell: only the running instance holds it.
    /// </summary>
    internal static string? LegacyInstanceIsRunning()
    {
        foreach (var (mutex, activationEvent) in LegacyInstances)
        {
            try
            {
                using var legacy = Mutex.OpenExisting(mutex);
                return activationEvent;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    // Fully qualified: Microsoft.UI.Xaml has a type of the same name, and both are in scope here.
    private static void OnDomainException(object? sender, System.UnhandledExceptionEventArgs e) =>
        Log.Error(Category, "后台线程发生未处理异常", e.ExceptionObject as Exception);

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // Observed here so the finalizer thread does not tear the process down; the playback and
        // image paths both fire long-running tasks whose results nobody awaits.
        Log.Warn(Category, "后台任务异常未被处理", e.Exception);
        e.SetObserved();
    }
}
