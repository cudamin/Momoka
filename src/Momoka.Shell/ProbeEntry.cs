using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Momoka.Shell.Security;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using Momoka.Theming;
using static Momoka.Infrastructure.StartupArgs;

namespace Momoka.Shell;

/// <summary>
/// 带探针构建（<c>MomokaProbes=true</c>）的入口门面。生产入口只调用这里：命令行预分流、启动选项装配、
/// 匿名探针与自检的窗口钩子都在这个文件里，精简发布构建由 <c>ProbeEntry.Disabled.cs</c> 提供同形桩。
/// </summary>
internal static class ProbeEntry
{
    internal static bool TryRun(string[] args, AppPaths paths, out int exitCode)
    {
        if (RequestsStandalonePlaybackProbe(args))
        {
            try { _ = StandalonePlaybackProbe.ValidateFixtures(args); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 独占播放探针参数错误：{error.Message}；未清理报告或启动程序");
                exitCode = 1;
                return true;
            }
        }
        else if (RequestsStandalonePlaybackProbeNext(args))
        {
            Console.Error.WriteLine("[失败] 独占播放探针缺少首片开关；未清理报告或启动程序");
            exitCode = 1;
            return true;
        }

        // logs 下只有 app-*.log 有自己的保留期；探针一次运行留下的截图、WebView2 配置和测量文件没有。
        // 探针/自检在开窗前同步回收（避免清理 IO 混进计时和截图）；普通启动不在这里清理，交回 Program.Main
        // 统一启动一次后台回收，避免同一次启动并发跑两遍删除。
        var tooling = RequestsShellProbe(args) || RequestsSubtitleProbe(args) || RequestsSelfCheck(args)
            || RequestsStandalonePlaybackProbe(args)
            || CompositionPlaybackProbe.IsRequested(args) || CursorVisibilityProbe.IsRequested(args)
            || PlayerMotionProbe.IsRequested(args) || MediaSessionProbe.IsRequested(args);
        if (tooling) Program.PruneProbeArtifacts(paths.LogDirectory, beforeToolRun: true);

        if (RequestsShellProbe(args))
        {
            try
            {
                ValidateShellProbe(args);
                using var mutex = new Mutex(false, SelfCheckRun.MutexName);
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("另一个诊断正在使用桌面");
                try
                {
                    var runPaths = new AppPaths(Path.Combine(paths.LogDirectory,
                        $"shell-probe-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
                    exitCode = Program.Run(args, runPaths, migratedFrom: null, selfCheck: false);
                    return true;
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] Shell 探针准备失败（{error.GetType().Name}）：{error.Message}；未启动主程序");
                exitCode = 1;
                return true;
            }
        }

        if (RequestsSubtitleProbe(args))
        {
            try
            {
                ValidateSubtitleProbe(args);
                using var mutex = new Mutex(false, SelfCheckRun.MutexName);
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new InvalidOperationException("另一个诊断正在使用桌面");
                try
                {
                    var runPaths = new AppPaths(Path.Combine(paths.LogDirectory,
                        $"subtitle-probe-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
                    exitCode = Program.Run(args, runPaths, migratedFrom: null, selfCheck: false);
                    return true;
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 字幕探针准备失败（{error.GetType().Name}）；未启动主程序");
                exitCode = 1;
                return true;
            }
        }

        if (RequestsStandalonePlaybackProbe(args))
        {
            try
            {
                _ = StandalonePlaybackProbe.ValidateFixtures(args);
                if (Program.LegacyInstanceIsRunning() is { } legacyEvent)
                    throw new InvalidOperationException($"旧版 Momoka 正在运行（{legacyEvent}）；请先退出后运行独占探针。");
                exitCode = RunDesktopProbeExclusive(args, paths, "standalone-playback-probe");
                return true;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 独占播放探针准备失败（{error.GetType().Name}）：{error.Message}；未启动主程序");
                exitCode = 1;
                return true;
            }
        }

        // Includes malformed self-check/data requests: no migration, normal activation or probe may
        // run before this validation. Preparation errors never open a fallback client or print secrets.
        if (RequestsSelfCheck(args))
        {
            try
            {
                var target = ValidateSelfCheck(args);
                // 源目录按「哪份目录里真有 settings.json」找，不假定就是生产目录：刚改过名、还没正常启动过
                // 一次时，生产目录是空的，而服务器列表、DPAPI 过的令牌和存下的窗口几何都在旧名字底下。
                // 自检不许迁移（不能写生产目录），所以只能去找 —— 见 AppPaths.ResolveProfile。
                using var run = SelfCheckRun.Create(AppPaths.ResolveProfile(), target, DpapiSecretProtector.Instance);
                exitCode = Program.Run(args, run.Paths, migratedFrom: null, selfCheck: true);
                return true;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 自检隔离准备失败（{error.GetType().Name}）；未启动主程序");
                exitCode = 1;
                return true;
            }
        }

        // This must precede migration AND the normal instance signal: a malformed probe must
        // never fall through to the real client, nor activate an already-running Emby session.
        if (CompositionPlaybackProbe.IsRequested(args))
        {
            exitCode = RunDesktopProbeExclusive(args, paths, "composition-probe");
            return true;
        }

        if (CursorVisibilityProbe.IsRequested(args))
        {
            exitCode = RunDesktopProbeExclusive(args, paths, "cursor-probe");
            return true;
        }

        if (PlayerMotionProbe.IsRequested(args))
        {
            exitCode = RunDesktopProbeExclusive(args, paths, "player-motion-probe");
            return true;
        }

        // 系统媒体卡片探针同样必须在迁移和单实例交接之前分流：它不读设置、不登录，也不该唤醒已运行的主程序。
        if (MediaSessionProbe.IsRequested(args))
        {
            exitCode = RunDesktopProbeExclusive(args, paths, "smtc-probe");
            return true;
        }

        exitCode = 0;
        return false;
    }

    private static int RunDesktopProbeExclusive(string[] args, AppPaths paths, string prefix)
    {
        using var applicationMutex = new Mutex(false, Program.InstanceMutexName);
        using var desktopMutex = new Mutex(false, SelfCheckRun.MutexName);
        var ownsApplication = false;
        var ownsDesktop = false;
        try
        {
            try { ownsApplication = applicationMutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsApplication = true; }
            if (!ownsApplication) throw new InvalidOperationException("Momoka 正在运行；桌面探针未启动");
            if (Program.LegacyInstanceIsRunning() is { } legacyEvent)
                throw new InvalidOperationException($"旧版 Momoka 正在运行（{legacyEvent}）；桌面探针未启动");
            try { ownsDesktop = desktopMutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsDesktop = true; }
            if (!ownsDesktop) throw new InvalidOperationException("另一个桌面诊断正在运行");

            var runPaths = new AppPaths(Path.Combine(paths.LogDirectory,
                $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
            return Program.Run(args, runPaths, migratedFrom: null, selfCheck: false);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[失败] 桌面探针准备失败（{error.GetType().Name}）：{error.Message}；未启动普通客户端");
            return 1;
        }
        finally
        {
            if (ownsDesktop) desktopMutex.ReleaseMutex();
            if (ownsApplication) applicationMutex.ReleaseMutex();
        }
    }

    private static bool RequestsStandalonePlaybackProbeNext(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=', 2)[0]
            .Equals("probe-standalone-playback-next", StringComparison.OrdinalIgnoreCase));

    internal static StartupOptions Apply(StartupOptions options, string[] args, bool selfCheck) => options with
    {
        SelfCheck = selfCheck,
        DumpUi = Has(args, "--dump-ui"),
        ProbeShell = RequestsShellProbe(args),
        InspectShell = Text(args, "--probe-shell") == "inspect",
        ProbeSections = StartupArgs.ShellProbeSectionFilter(args),
        NavigationTiming = Has(args, "--navigation-timing"),
        ProbeSubtitles = RequestsSubtitleProbe(args),
        InspectSubtitles = Text(args, "--probe-subtitles") == "inspect",
        ProbeStandalonePlayback = RequestsStandalonePlaybackProbe(args),
        ProbeStandaloneFile = RequestsStandalonePlaybackProbe(args)
            ? ValidateStandalonePlaybackProbe(args).FirstFile : null,
        ProbeStandaloneNextFile = RequestsStandalonePlaybackProbe(args)
            ? ValidateStandalonePlaybackProbe(args).SecondFile : null,
        ProbeComposition = CompositionPlaybackProbe.IsRequested(args),
        ProbeCompositionFile = Text(args, "--probe-composition"),
        ProbeCursor = CursorVisibilityProbe.IsRequested(args),
        ProbeCursorFile = Text(args, "--probe-cursor"),
        ProbePlayerMotion = PlayerMotionProbe.IsRequested(args),
        ProbePlayerMotionFile = Text(args, "--probe-player-motion") ?? Text(args, "--probe-resize")
            ?? Text(args, "--probe-resize-manual"),
        ProbeMediaSession = MediaSessionProbe.IsRequested(args),
        ProbeResizeOnly = PlayerMotionProbe.IsResizeRequested(args),
        ProbeResizeManual = Text(args, "--probe-resize-manual") is not null,
        Screen = Number(args, "--screen")
            ?? (selfCheck ? ScreenPlacement.Primary : ScreenPlacement.WhereverWindows),
        ShowLibrary = Has(args, "--show-library"),
        ShowMenu = Has(args, "--show-menu"),
        ShowOsd = Has(args, "--show-osd"),
        OsdState = Text(args, "--show-osd"),
        HideCursor = Has(args, "--hide-cursor"),
        ShowSettings = Has(args, "--show-settings"),
        SettingsCategory = Text(args, "--show-settings"),
        ShowDetail = Has(args, "--show-detail"),
        ShowEpisode = Has(args, "--show-episode"),
        ShowCover = Has(args, "--show-cover"),
        ShowPreview = Has(args, "--show-preview"),
        ShowMissing = Has(args, "--show-missing"),
        ShowIdentify = Has(args, "--show-identify"),
        ShowRefresh = Has(args, "--show-refresh"),
        ShowPicker = Has(args, "--show-picker"),
        ScrollEnd = Has(args, "--scroll-end"),
        ScrollHalf = Has(args, "--scroll-half"),
        PlayFirst = Has(args, "--play"),

        // 「这一次是工具在跑」：只为让截图／探针看到某一屏的那些开关，加上自检。启动时那一趟检查更新看它
        // （见 StartupOptions.Tooling）。--maximized / --screen 不算：那两个普通启动也在用。
        Tooling = selfCheck
            || Has(args, "--dump-ui") || Has(args, "--show-library") || Has(args, "--show-menu")
            || Has(args, "--show-osd") || Has(args, "--hide-cursor") || Has(args, "--show-settings")
            || Has(args, "--show-detail") || Has(args, "--show-episode") || Has(args, "--show-cover")
            || Has(args, "--show-preview")
            || Has(args, "--show-missing") || Has(args, "--show-identify") || Has(args, "--show-refresh")
            || Has(args, "--show-picker") || Has(args, "--play") || Has(args, "--navigation-timing")
            || Text(args, "--theme") is not null,

        Theme = Text(args, "--theme")
    };

    internal static bool IsSelfCheck(StartupOptions options) => options.SelfCheck;

    internal static bool IsAnonymous(StartupOptions options) => options.AnonymousProbe;

    /// <summary>
    /// 这一趟是不是工具在跑（自检、探针、截图）。工具运行用假服务器制造订阅失败，那不是用户要看的通知；
    /// <c>--probe-shell</c> 一族不在 <see cref="StartupOptions.Tooling"/> 里，所以这里单独列全。
    /// </summary>
    internal static bool IsToolingRun(StartupOptions options) =>
        options.Tooling || options.ProbeShell || options.InspectShell || options.ProbeSubtitles || options.InspectSubtitles
        || options.ProbeStandalonePlayback || options.ProbeComposition || options.ProbeCursor || options.ProbePlayerMotion
        || options.ProbeMediaSession || options.ProbeResizeOnly || options.ProbeResizeManual;

    internal static IDisposable? CreateDesktopSession(StartupOptions options) =>
        options.SelfCheck || options.ProbeShell || options.ProbeSubtitles
            || options.ProbeStandalonePlayback || options.ProbeComposition || options.ProbeCursor || options.ProbePlayerMotion
            || options.ProbeMediaSession || options.ProbeResizeOnly || options.ProbeResizeManual
                ? new DesktopProbeSession() : null;

    internal static IDisposable? StartNavigationTiming(StartupOptions options, AppPaths paths, string category)
    {
        if (!options.NavigationTiming) return null;
        var directory = Path.Combine(paths.LogDirectory,
            $"navigation-timing-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}");
        var sink = new NavigationTimingFileSink(Path.Combine(directory, "navigation-timing.ndjson"));
        NavigationTiming.Start(new NavigationTimingRecorder(sink));
        Log.Info(category, $"导航阶段计时已启用：{Path.Combine(directory, "navigation-timing.ndjson")}");
        return sink;
    }

    internal static void ReportSelfCheckCrash(StartupOptions options, Exception? error, string message)
    {
        if (options.SelfCheck) ShellSelfCheck.ReportCrash(options, error, message);
    }

    internal static bool TryLaunch(StartupOptions options)
    {
        if (options.ProbeShell)
        {
            _ = ShellNavigationProbe.RunAsync(options);
            return true;
        }

        if (options.ProbeSubtitles)
        {
            _ = SubtitleSettingsProbe.RunAsync(options);
            return true;
        }

        if (options.ProbeStandalonePlayback)
        {
            _ = StandalonePlaybackProbe.RunAsync(options);
            return true;
        }

        // 与 ProbeEntry.TryRun 的探针分派同一套次序（Composition → Cursor → Motion）：两个开关同时出现时，
        // 这里执行的那一个必须就是 Program 选定目录与退出码的那一个。
        if (options.ProbeComposition)
        {
            // No DI, settings, login, activation listener or PlaybackService in this process.
            _ = CompositionPlaybackProbe.RunAsync(options);
            return true;
        }

        if (options.ProbeCursor)
        {
            _ = CursorVisibilityProbe.RunAsync(options);
            return true;
        }

        if (options.ProbePlayerMotion)
        {
            _ = PlayerMotionProbe.RunAsync(options);
            return true;
        }

        if (options.ProbeMediaSession)
        {
            _ = MediaSessionProbe.RunAsync(options);
            return true;
        }

        return false;
    }

    internal static bool ApplyThemeOverride(StartupOptions options, UiSettings ui)
    {
        if (options.Theme is not { Length: > 0 } asked) return false;
        var theme = UiThemes.Resolve(asked);
        ThemeHost.Apply(theme, ui.TransparencyEffects);

        Log.Info("启动", string.Equals(theme.Id, asked, StringComparison.OrdinalIgnoreCase)
            ? $"--theme：这一次用「{theme.Name}」（{theme.Id}），设置文件里仍是「{ui.Theme}」"
            : $"--theme：认不出「{asked}」，回落到「{theme.Name}」（{theme.Id}）");
        return true;
    }

    internal static void ScheduleSelfCheck(HostWindow window, ShellPage shell, IServiceProvider services, StartupOptions options)
    {
        if (options.SelfCheck) ShellSelfCheck.ScheduleFor(window, shell, services, options);
        else if (!IsToolingRun(options) && Environment.GetEnvironmentVariable("MOMOKA_STARTUP_FRAMES") == "1")
            ShellNavigationProbe.ObserveHomeStartup(shell, services);
    }

    internal static async Task ApplyToolingAsync(ShellPage shell, StartupOptions options)
    {
        // Tooling: --show-settings presses 设置, which is a second window and therefore the one part of the
        // UI a screenshot cannot reach by waiting. Defaults to 界面 rather than the card the button opens on,
        // because what a shot of this window is usually wanted for is the theme swatches; another card is
        // 「--show-settings 关于」. First of the four, because it takes activation: a flyout left open by
        // --show-library would light-dismiss the moment it appeared.
        if (options.ShowSettings) shell.ShowSettings(options.SettingsCategory ?? "界面");

        // Tooling: --show-library leaves the app on a library with its sort menu open, which is the
        // one state a screenshot has to be taken from and cannot be reached by waiting.
        if (options.ShowLibrary) await shell.ShowLibrarySortAsync().ConfigureAwait(true);

        // Tooling: --show-menu 把主页第一张卡的「更多」菜单弹开 —— 同上，一张浮层等不出来，而这台机器上注不进
        // 鼠标事件。摆在换页的那几个开关之前：一次导航就把浮层散掉了。
        if (options.ShowMenu) await shell.ShowCardMenuAsync().ConfigureAwait(true);

        // Tooling: --show-preview 把主页一张看得见的卡的封面预览摆出来留着。同 --show-menu 的理由：这块
        // 面板要指针停满一秒才出现，而这台机器上注不进鼠标事件；照片里要看的是它自己的排版，不是等不等得到。
        if (options.ShowPreview) await shell.ShowCardPreviewAsync().ConfigureAwait(true);

        // Tooling: --show-detail clicks a poster and stays on whatever that click opened, which is how a
        // screenshot can be compared against Emby Theater's own detail page. --show-episode clicks one
        // card further, onto the page of a file, which is the only page 媒体信息 appears on. --scroll-end
        // then pulls that page to the bottom, where the body's glass panels and the picture behind them are;
        // --scroll-half stops halfway, which is the only place the title strip's wash is visibly a gradient.
        if (options.ShowDetail || options.ShowEpisode)
            await shell.ShowDetailAsync(options.ShowEpisode, options.ScrollEnd, options.ScrollHalf)
                .ConfigureAwait(true);

        // Tooling: --show-cover 在详情页之上把「修改媒体封面图」那一张面板弹开留着。对话框只在一条命令跑着
        // 的时候存在，而这条路上什么都点不进去（这台机器注不进鼠标事件），所以它必须是自己的一个开关。摆在
        // --show-detail 之后 —— 它自己就走一遍那一步，先弹面板再走就白走了。
        if (options.ShowCover) await shell.ShowCoverAsync().ConfigureAwait(true);

        // Tooling: --show-missing 在详情页之上把「查看遗漏集」那张表弹开留着。同 --show-cover 的位置和理由 ——
        // 对话框只在一条命令跑着的时候存在，它自己就走一遍 --show-detail 那一步。
        if (options.ShowMissing) await shell.ShowMissingAsync().ConfigureAwait(true);

        // Tooling: --show-identify 在详情页之上把「识别」那张表弹开留着。同 --show-cover 的位置和理由 ——
        // 对话框只在一条命令跑着的时候存在，它自己就走一遍 --show-detail 那一步。
        if (options.ShowIdentify) await shell.ShowIdentifyAsync().ConfigureAwait(true);

        // Tooling: --show-refresh 在详情页之上把「刷新元数据」那张表弹开留着。同 --show-cover 的位置和理由 ——
        // 对话框只在一条命令跑着的时候存在，它自己就走一遍 --show-detail 那一步。这一条对服务器是只读的：
        // 表弹开之后没有人按那颗「刷新」，所以一个字节都不会发出去。
        if (options.ShowRefresh) await shell.ShowRefreshAsync().ConfigureAwait(true);

        // Tooling: --show-picker 把详情页的一颗下拉弹开留着（字幕优先，没有字幕轨的片子退到音频）。
        // 同 --show-cover 的位置：它自己就走一遍 --show-detail 那两步（已经在详情页上就不走），
        // 所以摆在那一步之后。
        if (options.ShowPicker) await shell.ShowPickerMenuAsync().ConfigureAwait(true);

        // Tooling: --play puts real video on screen. Last, because it does not come back until playback
        // has ended, and because it collapses everything --show-library was for.
        if (options.PlayFirst) await shell.PlayFirstAsync().ConfigureAwait(true);

        // Tooling: --show-osd 把播放浮层摆上来留着，一个字节的视频都不播。摆在最后一个不换页的位置 —— 它画在
        // 当前页之上，而上面那几个开关都会换页或者抢走激活，一次导航就把它抹掉了；--play 之后就更没意义（那一句
        // 不回来）。
        if (options.ShowOsd) shell.ShowPlayerChrome(options.OsdState);

        // Tooling: --hide-cursor 把播放层摆上来、计时器照常跑，然后什么都不动 —— 两秒后指针就该消失。摆在
        // --show-osd 之后：那一个把浮层钉住不许收，两个一起用互相打架（注释里已经写了别一起用）。
        if (options.HideCursor) shell.HoldCursorForDemo();
    }

    internal static void IsolateSettingsForSelfCheck(AppPaths paths, AppSettings settings) =>
        SelfCheckRun.IsolateSettings(paths, settings);

    internal static int ExitCode(StartupOptions options)
    {
        return options.ProbeShell ? ShellNavigationProbe.ExitCode
            : options.ProbeSubtitles ? SubtitleSettingsProbe.ExitCode
            : options.ProbeStandalonePlayback ? StandalonePlaybackProbe.ExitCode
            : options.ProbeComposition ? CompositionPlaybackProbe.ExitCode
            : options.ProbeCursor ? CursorVisibilityProbe.ExitCode
            : options.ProbePlayerMotion ? PlayerMotionProbe.ExitCode
            : options.ProbeMediaSession ? MediaSessionProbe.ExitCode
            : options.SelfCheck ? ShellSelfCheck.ExitCode : 0;
    }
}
