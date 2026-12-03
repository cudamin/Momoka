using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Momoka.Shell.Platform;
using Momoka.Shell.Security;
using static Momoka.Infrastructure.StartupArgs;

// Read without launching the executable by selfcheck-diff.ps1. Older binaries must not be
// invoked with an unknown isolation switch and allowed to fall through to production startup.
[assembly: System.Reflection.AssemblyMetadata("Momoka.SelfCheckIsolation", "1")]

namespace Momoka.Shell;

/// <summary>What <see cref="Program"/> worked out before any XAML existed, handed to the app.</summary>
public sealed record StartupOptions
{
    public required string ActivationEventName { get; init; }

    public bool StartMaximized { get; init; }

    public bool SelfCheck { get; init; }

    public bool DumpUi { get; init; }

    /// <summary>Isolated local-only diagnostic; never creates the shell services or signs in.</summary>
    public bool ProbeComposition { get; init; }

    public string? ProbeCompositionFile { get; init; }

    public bool ProbeShell { get; init; }

    public bool InspectShell { get; init; }

    /// <summary>
    /// Tooling only: write anonymous stage timestamps for navigation gestures. Normal startup is otherwise
    /// unchanged; the output contains no server address, token or item name.
    /// </summary>
    public bool NavigationTiming { get; init; }

    /// <summary>Null runs every shell-probe case; otherwise the selected <c>--probe-section</c> areas.</summary>
    public IReadOnlySet<string>? ProbeSections { get; init; }

    public bool ProbeSubtitles { get; init; }

    public bool InspectSubtitles { get; init; }

    public bool ProbeStandalonePlayback { get; init; }

    public string? ProbeStandaloneFile { get; init; }

    public string? ProbeStandaloneNextFile { get; init; }

    public bool ProbeCursor { get; init; }

    public string? ProbeCursorFile { get; init; }

    public bool ProbePlayerMotion { get; init; }

    public string? ProbePlayerMotionFile { get; init; }

    /// <summary>Anonymous Win32/COM check of the system media card; no playback or settings.</summary>
    public bool ProbeMediaSession { get; init; }

    public bool ProbeResizeOnly { get; init; }
    public bool ProbeResizeManual { get; init; }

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
    /// Tooling only: open the first library and drop its sort menu open. What the screenshot script
    /// uses, since a flyout cannot be captured by waiting for one.
    /// </summary>
    public bool ShowLibrary { get; init; }

    /// <summary>
    /// Tooling only: 把主页第一张卡的「更多」菜单弹开，好给它拍一张。挑的是有续播位置的那张（那一档菜单最长，
    /// 「从继续观看中移除」只在它上面出现），没有就退到第一张能播的。
    /// <para>
    /// 单独用。它留下的是一张浮层，而<see cref="ShowSettings"/>、<see cref="ShowLibrary"/> 和两个详情开关都会
    /// 抢走激活或者换页，那一下浮层自己就散了。
    /// </para>
    /// </summary>
    public bool ShowMenu { get; init; }

    /// <summary>
    /// Tooling only: 把播放器的浮层摆到屏上留着，好给它拍一张 —— 控制条、标题条、音量条一起，一个字节的视频都
    /// 不播。可以跟一个词：<c>pinned</c>（置顶那颗键按下的样子）、<c>paused</c> / <c>playing</c>（正中那颗
    /// 暂停/播放徽标，停在满亮上不让它自己淡出）。
    /// <para>
    /// 和 <see cref="ShowMenu"/> 同一个理由：这几层只有指针走到对应的位置才浮上来，而这台机器注不进鼠标事件
    /// （<c>SendInput</c> 返回 1、指针不动）。没有它，播放浮层上任何看得见的改动都拍不到照 —— 而浮层正是用户
    /// 最常盯着看的一片。
    /// </para>
    /// <para>
    /// 单独用，也别和 <c>--self-check</c> 一起用：浮层会立在自检接着要走的那几页前面。故意不收起导航外壳 ——
    /// 不收，浮层就叠在当前那一页上，照片里有真内容当背景；收起来反倒是一层透明浮层背后什么都没有。
    /// </para>
    /// </summary>
    public bool ShowOsd { get; init; }

    /// <inheritdoc cref="ShowOsd"/>
    public string? OsdState { get; init; }

    /// <summary>
    /// Tooling only: 把播放层摆上来然后什么都不动，好观察「鼠标静止两秒后自动隐藏」这件事。不放任何片子。
    /// <para>
    /// 和 <see cref="ShowOsd"/> 正好相反：那一个把浮层钉住不许它收（要拍浮层），这一个让十赫兹那颗计时器照常
    /// 跑（要看它把指针藏掉）。两个别一起用。
    /// </para>
    /// <para>
    /// 也别和 <c>--self-check</c> 一起用：自检跑完就退进程，而这一路要的是留在屏上。指针在哪块屏靠现成的
    /// <c>--screen</c> / <c>--maximized</c> 凑 —— 让窗口去找指针，因为这台机器上指针挪不动。
    /// </para>
    /// </summary>
    public bool HideCursor { get; init; }

    /// <summary>
    /// Tooling only: press 设置 on the way up, on the 界面 card, so the settings window and its six theme
    /// swatches are on screen for a screenshot. Its own flag because 设置 is a second top-level window:
    /// waiting for the app to settle gets the main window and nothing else.
    /// <para>
    /// Meant to be used on its own. Combined with <see cref="ShowLibrary"/> it wins — the settings window
    /// takes activation, which light-dismisses the very flyout that flag exists to leave open.
    /// </para>
    /// </summary>
    public bool ShowSettings { get; init; }

    /// <summary>
    /// Which card <see cref="ShowSettings"/> opens on: <c>--show-settings 关于</c>. Null means 「界面」, which
    /// is what a shot of this window is usually wanted for (the theme swatches). Named as a value on the same
    /// switch rather than a second switch, so 「open the settings window」 and 「on this card」 cannot disagree.
    /// </summary>
    public string? SettingsCategory { get; init; }

    /// <summary>
    /// Tooling only: open the first library and click the first row that drills down, leaving the app on
    /// that detail page. A click rather than a navigation, because 「what does clicking a poster get you」
    /// is the question, and for a series it was once answered with a grid of season folders.
    /// </summary>
    public bool ShowDetail { get; init; }

    /// <summary>
    /// Tooling only: the same two clicks and then one more, onto the first card in 单集, leaving the app on
    /// that episode's page. 媒体信息 lives only on the page of a file, so this is the flag that shows it and
    /// <see cref="ShowDetail"/> the one that shows a page without it.
    /// </summary>
    public bool ShowEpisode { get; init; }

    /// <summary>
    /// Tooling only: with <see cref="ShowDetail"/>, pop the 修改媒体封面图 panel open on that item and leave
    /// it there. A dialog is the one layer nothing can click its way into from outside —— it only exists
    /// while a command is running, and this machine cannot inject mouse input —— so without a switch the six
    /// tiles, the backdrop row and the four buttons have no photograph and no gate that looks at them.
    /// <para>
    /// Meant to be used on its own (<c>--show-cover --show-detail</c>) rather than with the other
    /// <c>--show-*</c> layers, for the reason given on <see cref="ShowSettings"/>: whichever one comes
    /// second finds the screen already occupied.
    /// </para>
    /// </summary>
    public bool ShowCover { get; init; }

    /// <summary>
    /// Tooling only: 把主页上一张看得见的卡的封面预览摆出来留着（<c>--show-preview</c>），好给它拍一张。
    /// <para>
    /// 和 <see cref="ShowMenu"/> 同一个理由：这块面板只在指针停满一秒之后才出现，而这台机器注不进
    /// 鼠标事件。它挑一张有概要、靠窗口中间的卡 —— 空着字的预览拍下来是一块空板，贴着边的那张又看不出
    /// 「从中心向两边扩散」。
    /// </para>
    /// <para>
    /// 单独用：它留下的是一块浮层，而 <see cref="ShowSettings"/>、<see cref="ShowLibrary"/> 和两个详情
    /// 开关都会抢走激活或者换页，那一下浮层自己就散了。
    /// </para>
    /// </summary>
    public bool ShowPreview { get; init; }

    /// <summary>
    /// Tooling only: with a detail page open, pop the 查看遗漏集 panel on that item and leave it there
    /// (<c>--show-missing</c>). Same reason as <see cref="ShowCover"/>: a dialog exists only while a
    /// command is running and this machine cannot inject mouse input, so without a switch the table has
    /// no photograph and no gate that looks at it.
    /// <para>
    /// 和 <see cref="ShowCover"/> 一样落在第一个媒体库的第一张详情页上，所以**它只有在那个库是剧集库、
    /// 而第一张详情页是剧或者季时才弹得出来**：查看遗漏集是剧和季才有的那一条（见 <c>ItemMenu</c>），
    /// 电影和单集上没有它，弹不出来时日志里写一句。
    /// </para>
    /// </summary>
    public bool ShowMissing { get; init; }

    /// <summary>
    /// Tooling only: with a detail page open, pop the 识别 table on that item and leave it there
    /// (<c>--show-identify</c>). Same reason as <see cref="ShowCover"/>: a dialog exists only while a
    /// command is running and this machine cannot inject mouse input, so without a switch the form, the
    /// provider links and the result grid have no photograph and no gate that looks at them.
    /// <para>
    /// 和 <see cref="ShowMissing"/> 一样落在第一个媒体库的第一张详情页上，所以**只有那一张是能识别的那几种
    /// （电影、剧、合集、预告片）时才弹得出来**：识别是这几才有的那一条（见 <c>ItemIdentify.Supports</c>），
    /// 弹不出来时日志里写一句。
    /// </para>
    /// </summary>
    public bool ShowIdentify { get; init; }

    /// <summary>
    /// Tooling only: with a detail page open, pop the 刷新元数据 table on that item and leave it there
    /// (<c>--show-refresh</c>). Same reason as <see cref="ShowCover"/>: a dialog exists only while a
    /// command is running and this machine cannot inject mouse input, so without a switch the mode picker,
    /// the two replace switches and their three help lines have no photograph and no gate that looks at
    /// them.
    /// <para>
    /// 这一条对服务器是<b>只读</b>的：它只把表弹开留着，没有人按那颗「刷新」，所以一个字节都不会发出去。
    /// 和 <see cref="ShowMissing"/> 一样落在第一个媒体库的第一张详情页上。
    /// </para>
    /// </summary>
    public bool ShowRefresh { get; init; }

    /// <summary>
    /// Tooling only: with either detail flag, leave the page scrolled all the way down. At scroll 0 the
    /// hero fills the viewport by design, so a screenshot of a fresh detail page shows none of the body —
    /// and the body is what the glass panels and the strip of picture below them have to be looked at in.
    /// Driven from inside the app rather than with a wheel notch because injected pointer input is not
    /// always available (it was blocked outright on the box this was written on).
    /// </summary>
    public bool ScrollEnd { get; init; }

    /// <summary>
    /// Tooling only: with either detail flag, leave the page pulled down half a hero band —— 「往下拉之后标题
    /// 颜色要渐变，变的和下方背景一样」那一条只在这个位置上看得见。滚到 0 时标题栏那一条一点没洗，滚到底时它整条
    /// 就是正文那张纸；而那道横缝出在中间：视口上沿那一行以上只有剧照，以下多了一层罩子。见
    /// <c>DetailPage.ScrollToWash</c>。
    /// </summary>
    public bool ScrollHalf { get; init; }

    /// <summary>
    /// Tooling only: 把详情页的一颗下拉弹开留着，好给它拍一张（<c>--show-picker</c>）。配 <c>--show-detail</c>
    /// 或 <c>--show-episode</c> 用；单独用时自己走到第一个图书馆的第一张详情页。弹哪一颗由
    /// <c>DetailPage.PickerToOpen</c> 定：字幕优先，没有字幕轨的片子退到音频。
    /// <para>
    /// 和 <see cref="ShowMenu"/> 同一条理由：浮层只在点开的那一瞬之后存在，等是等不出来的，而这台机器上注不进
    /// 鼠标事件。弹层开在哪一棵树里、透不透得出底下那一页，是 2026-09-27「音频和字幕的选择栏改成亚克力背景」
    /// 那一轮的事 —— 那张照片是判据本身，不是配图：浮层底下压着的就是头图那张剧照，量得出来它透没透。
    /// </para>
    /// <para>
    /// 单独用，别和 <see cref="ShowSettings"/>、<see cref="ShowLibrary"/>、<see cref="ShowMenu"/> 凑一起：
    /// 那三个要么抢激活要么换页，一次导航就把这张浮层散掉了。
    /// </para>
    /// </summary>
    public bool ShowPicker { get; init; }

    /// <summary>
    /// Tooling only: open the first library and play the first thing in it. The player is the one part of
    /// the shell that cannot be reached by waiting, and a screenshot of a stopped player says nothing.
    /// </summary>
    public bool PlayFirst { get; init; }

    /// <summary>
    /// Tooling only: 这一次运行用哪套主题（<c>--theme midnight</c> 或 <c>--theme=midnight</c>），认不出来的 id 由
    /// <c>UiThemes.Resolve</c> 拨回默认那套。
    /// <para>
    /// 五套主题里换主题的唯一入口是设置页上点一块色板 —— 于是除了默认那套，另外四套一张截图都拍不到。
    /// **只改这一次运行看到的颜色，不写进设置文件**：一次截图不该把用户挑的那套换掉。
    /// </para>
    /// <para>
    /// 这个开关从前还有一份更要紧的用处：<c>--theme daylight</c> 拍一张，「浅色主题下没登记过的画刷会是白底配白
    /// 字」这类毛病只在那一套身上看得见。**「晴昼」2026-09-05 按用户的话删了**（见 <c>UiThemes</c> 的类注释），
    /// 所以那类毛病现在没有东西逮得住了 —— 别再按旧文档去跑 <c>--theme daylight</c>，它只会回落到默认那套。
    /// </para>
    /// </summary>
    public string? Theme { get; init; }

    /// <summary>
    /// 「这一次运行是工具在跑」：自检，或者任何一个只为让截图／探针看到某一屏而存在的开关（<c>--show-*</c>、
    /// <c>--play</c>、<c>--theme</c>、<c>--dump-ui</c>）。
    /// <para>
    /// 给启动时那一趟检查更新用：那些运行不该弹一个「发现新版本」的对话框 —— 它会压在正要拍的那一页上，而一次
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
    private const string InstanceMutexName = @"Local\Momoka.SingleInstance.v3";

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

        if (RequestsStandalonePlaybackProbe(args))
        {
            try { _ = StandalonePlaybackProbe.ValidateFixtures(args); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 独占播放探针参数错误：{error.Message}；未清理报告或启动程序");
                return 1;
            }
        }
        else if (RequestsStandalonePlaybackProbeNext(args))
        {
            Console.Error.WriteLine("[失败] 独占播放探针缺少首片开关；未清理报告或启动程序");
            return 1;
        }

        // logs 下只有 app-*.log 有自己的保留期；探针一次运行留下的截图、WebView2 配置和测量文件没有。
        // 探针/自检在开窗前同步回收（避免清理 IO 混进计时和截图），正常启动放到后台。见 LogProbeArtifacts。
        PruneProbeArtifacts(paths.LogDirectory, beforeToolRun:
            RequestsShellProbe(args) || RequestsSubtitleProbe(args) || RequestsSelfCheck(args)
            || RequestsStandalonePlaybackProbe(args)
            || CompositionPlaybackProbe.IsRequested(args) || CursorVisibilityProbe.IsRequested(args)
            || PlayerMotionProbe.IsRequested(args));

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
                    paths = new AppPaths(Path.Combine(paths.LogDirectory,
                        $"shell-probe-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
                    return Run(args, paths, migratedFrom: null, selfCheck: false);
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] Shell 探针准备失败（{error.GetType().Name}）：{error.Message}；未启动主程序");
                return 1;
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
                    paths = new AppPaths(Path.Combine(paths.LogDirectory,
                        $"subtitle-probe-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
                    return Run(args, paths, migratedFrom: null, selfCheck: false);
                }
                finally { mutex.ReleaseMutex(); }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 字幕探针准备失败（{error.GetType().Name}）；未启动主程序");
                return 1;
            }
        }

        if (RequestsStandalonePlaybackProbe(args))
        {
            try
            {
                _ = StandalonePlaybackProbe.ValidateFixtures(args);
                if (LegacyInstanceIsRunning() is { } legacyEvent)
                    throw new InvalidOperationException($"旧版 Momoka 正在运行（{legacyEvent}）；请先退出后运行独占探针。");
                return RunDesktopProbeExclusive(args, paths, "standalone-playback-probe");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 独占播放探针准备失败（{error.GetType().Name}）：{error.Message}；未启动主程序");
                return 1;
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
                return Run(args, run.Paths, migratedFrom: null, selfCheck: true);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"[失败] 自检隔离准备失败（{error.GetType().Name}）；未启动主程序");
                return 1;
            }
        }

        // This must precede migration AND the normal instance signal: a malformed probe must
        // never fall through to the real client, nor activate an already-running Emby session.
        if (CompositionPlaybackProbe.IsRequested(args))
        {
            return RunDesktopProbeExclusive(args, paths, "composition-probe");
        }

        if (CursorVisibilityProbe.IsRequested(args))
        {
            return RunDesktopProbeExclusive(args, paths, "cursor-probe");
        }

        if (PlayerMotionProbe.IsRequested(args))
        {
            return RunDesktopProbeExclusive(args, paths, "player-motion-probe");
        }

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

    private static int RunDesktopProbeExclusive(string[] args, AppPaths paths, string prefix)
    {
        using var applicationMutex = new Mutex(false, InstanceMutexName);
        using var desktopMutex = new Mutex(false, SelfCheckRun.MutexName);
        var ownsApplication = false;
        var ownsDesktop = false;
        try
        {
            try { ownsApplication = applicationMutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsApplication = true; }
            if (!ownsApplication) throw new InvalidOperationException("Momoka 正在运行；桌面探针未启动");
            if (LegacyInstanceIsRunning() is { } legacyEvent)
                throw new InvalidOperationException($"旧版 Momoka 正在运行（{legacyEvent}）；桌面探针未启动");
            try { ownsDesktop = desktopMutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsDesktop = true; }
            if (!ownsDesktop) throw new InvalidOperationException("另一个桌面诊断正在运行");

            var runPaths = new AppPaths(Path.Combine(paths.LogDirectory,
                $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
            return Run(args, runPaths, migratedFrom: null, selfCheck: false);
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

    private static int Run(string[] args, AppPaths paths, string? migratedFrom, bool selfCheck)
    {
        StartLogging(paths);

        if (migratedFrom is not null)
            Log.Info(Category, $"已从旧版数据目录迁移设置与缓存：{migratedFrom} → {paths.Root}");

        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Has／Text／Number 在 Core 的 Momoka.Infrastructure.StartupArgs 上（using static 引进来的），由
        // StartupArgsTests 钉着：整套验证工具都要先过这三个函数，而最容易读错的几种写法屏上一次也碰不到。
        var options = new StartupOptions
        {
            ActivationEventName = ActivationEventName,
            StartMaximized = Has(args, "--maximized"),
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

            Theme = Text(args, "--theme"),
            Paths = paths
        };

        NavigationTimingFileSink? navigationTiming = null;
        if (options.NavigationTiming)
        {
            var directory = Path.Combine(paths.LogDirectory,
                $"navigation-timing-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}");
            navigationTiming = new NavigationTimingFileSink(Path.Combine(directory, "navigation-timing.ndjson"));
            NavigationTiming.Start(new NavigationTimingRecorder(navigationTiming));
            Log.Info(Category, $"导航阶段计时已启用：{Path.Combine(directory, "navigation-timing.ndjson")}");
        }

        try
        {
            using var desktopProbeSession = options.SelfCheck || options.ProbeShell || options.ProbeSubtitles
                || options.ProbeStandalonePlayback || options.ProbeComposition || options.ProbeCursor || options.ProbePlayerMotion
                || options.ProbeMediaSession || options.ProbeResizeOnly || options.ProbeResizeManual
                ? new DesktopProbeSession() : null;
            Log.Info(Category, $"{AppIdentity.TitleWithVersion} 启动（WinUI 3 外壳），数据目录 {paths.Root}");

            if (args.Length > 0) Log.Debug(Category, $"命令行参数：{string.Join(' ', args)}");

            WinRT.ComWrappersSupport.InitializeComWrappers();

            // 系统通知只在正式启动时注册（2026-11-13 用户令「订阅失败时使用系统通知」）。自检、探针和截图
            // 跑的是假服务器，会故意制造订阅失败 —— 那些失败不该弹进用户真实的通知中心。
            if (!ToolingRun(options)) SystemNotification.Register();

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
            return options.ProbeShell ? ShellNavigationProbe.ExitCode
                : options.ProbeSubtitles ? SubtitleSettingsProbe.ExitCode
                : options.ProbeStandalonePlayback ? StandalonePlaybackProbe.ExitCode
                : options.ProbeComposition ? CompositionPlaybackProbe.ExitCode
                : options.ProbeCursor ? CursorVisibilityProbe.ExitCode
                : options.ProbePlayerMotion ? PlayerMotionProbe.ExitCode
                : options.ProbeMediaSession ? MediaSessionProbe.ExitCode
                : options.SelfCheck ? ShellSelfCheck.ExitCode : 0;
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
            if (navigationTiming is not null)
            {
                navigationTiming.Flush();
                navigationTiming.Dispose();
            }
        }
    }

    /// <summary>
    /// 这一趟是不是工具在跑（自检、探针、截图）。工具运行用假服务器制造订阅失败，那不是用户要看的通知；
    /// <c>--probe-shell</c> 一族不在 <see cref="StartupOptions.Tooling"/> 里，所以这里单独列全。
    /// </summary>
    private static bool ToolingRun(StartupOptions options) =>
        options.Tooling || options.ProbeShell || options.InspectShell || options.ProbeSubtitles || options.InspectSubtitles
        || options.ProbeStandalonePlayback || options.ProbeComposition || options.ProbeCursor || options.ProbePlayerMotion
        || options.ProbeMediaSession || options.ProbeResizeOnly || options.ProbeResizeManual;

    /// <summary>
    /// 回收 logs 下过期的探针产物（口径见 <see cref="LogProbeArtifacts"/>）。单次最多删 64 个目录：
    /// 积压分几次启动清完，探针开窗前也不会被一次几百 GB 的删除拖住。
    /// </summary>
    private static void PruneProbeArtifacts(string logDirectory, bool beforeToolRun)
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
            paths.EnsureCreated();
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
    private static string? LegacyInstanceIsRunning()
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
