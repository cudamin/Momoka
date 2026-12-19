using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;

namespace Momoka.Shell;

/// <summary>
/// 精简发布构建（<c>MomokaProbes=false</c>）的入口门面桩。除 <see cref="TryRun"/> 在迁移、单实例交接和
/// 打开窗口之前拒绝全部探针/自检/取证开关并返回非零退出码以外，其余钩子都是空操作。
/// </summary>
internal static class ProbeEntry
{
    /// <summary>
    /// 精简件已剥离的命令行开关：探针、自检与只服务于取证展示的开关。普通启动的 <c>--maximized</c> 与
    /// <c>--screen</c> 不在此列。前缀与等号写法由 <see cref="TryRun"/> 归一化后比较。
    /// </summary>
    private static readonly HashSet<string> RemovedSwitches = new(StringComparer.OrdinalIgnoreCase)
    {
        "self-check", "self-check-data",
        "probe-shell", "probe-section", "probe-subtitles",
        "probe-standalone-playback", "probe-standalone-playback-next",
        "probe-composition", "probe-cursor", "probe-player-motion",
        "probe-resize", "probe-resize-manual", "probe-smtc",
        "dump-ui", "navigation-timing",
        "show-library", "show-menu", "show-osd", "hide-cursor", "show-settings", "show-detail",
        "show-episode", "show-cover", "show-preview", "show-missing", "show-identify",
        "show-refresh", "show-picker", "scroll-end", "scroll-half", "play", "theme"
    };

    internal static bool TryRun(string[] args, AppPaths paths, out int exitCode)
    {
        foreach (var argument in args)
        {
            var name = argument.TrimStart('-', '/').Split('=', 2)[0];
            if (!RemovedSwitches.Contains(name)) continue;
            Console.Error.WriteLine(
                $"[失败] 本构建为发布精简版，不含探针与自检功能，拒绝参数 --{name.ToLowerInvariant()}；" +
                "请改用 tools/publish.ps1 -WithProbes 生成的带探针验证件。");
            exitCode = 1;
            return true;
        }

        exitCode = 0;
        return false;
    }

    internal static StartupOptions Apply(StartupOptions options, string[] args, bool selfCheck)
    {
        if (selfCheck) throw new InvalidOperationException("发布精简版不含自检功能；拒绝启动。");
        return options;
    }

    internal static bool IsSelfCheck(StartupOptions options) => false;

    internal static bool IsAnonymous(StartupOptions options) => false;

    internal static bool IsToolingRun(StartupOptions options) => false;

    internal static IDisposable? CreateDesktopSession(StartupOptions options) => null;

    internal static IDisposable? StartNavigationTiming(StartupOptions options, AppPaths paths, string category) => null;

    internal static void ReportSelfCheckCrash(StartupOptions options, Exception? error, string message)
    {
    }

    internal static bool TryLaunch(StartupOptions options) => false;

    internal static bool ApplyThemeOverride(StartupOptions options, UiSettings ui) => false;

    internal static void ScheduleSelfCheck(HostWindow window, ShellPage shell, IServiceProvider services, StartupOptions options)
    {
    }

    internal static Task ApplyToolingAsync(ShellPage shell, StartupOptions options) => Task.CompletedTask;

    internal static void IsolateSettingsForSelfCheck(AppPaths paths, AppSettings settings)
    {
    }

    internal static int ExitCode(StartupOptions options) => 0;
}
