using System.Globalization;
using Momoka.Configuration;
using Momoka.Shell.Views;

namespace Momoka.Shell;

/// <summary>Pure failure predicates shared by the actual WinUI performance probe and offline controls.</summary>
internal static class PerformanceProbeRules
{
    internal static int StartDelayMilliseconds(string? requested)
    {
        if (requested is null) return 0;
        return int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out var delay) && delay <= 30000
            ? delay : throw new ArgumentException("MOMOKA_PROBE_START_DELAY_MS 仅允许 0 至 30000 的整数", nameof(requested));
    }

    // 先扣除初始两侧留白，保留字母栏等固定占位。取整后的客户区宽度决定实际使用的留白档位。
    internal static int WallClientWidth(int wall, double initialClient, double initialWall, Func<double, double> inset)
    {
        if (wall <= 0 || !double.IsFinite(initialClient) || !double.IsFinite(initialWall) || initialWall <= 0 || initialWall > initialClient)
            throw new InvalidOperationException("缺少有效的海报墙宽度读数");
        var reserved = initialClient - initialWall - 2 * inset(initialClient);
        int WidthAt(double client) => checked((int)Math.Round(wall + reserved + 2 * inset(client)));
        var tentative = WidthAt(wall);
        var target = WidthAt(tentative);
        if (WidthAt(target) != target) throw new InvalidOperationException("目标宽度与页面留白不匹配");
        return target;
    }

    internal static (int Online, int Contributing) SourceCounts(IEnumerable<string> online, IEnumerable<string?> directory)
    {
        var sources = online.ToHashSet(StringComparer.Ordinal);
        return (sources.Count, directory.Where(key => key is not null && sources.Contains(key)).Distinct(StringComparer.Ordinal).Count());
    }

    internal static bool AppearanceWatchRestored(bool loaded, bool previousRunning, bool? currentRunning) =>
        loaded && !previousRunning && currentRunning is true;

    internal static int LifetimeBatches(string? visits, bool isolated) => visits switch
    {
        null => 3,
        "48" when isolated => 12,
        _ => throw new ArgumentException("MOMOKA_PROBE_LIFETIME 只允许 48，须独立选中 performance-lifetime 且无动效覆盖")
    };

    // 只接受探针命令约定的值。先完成所有解析，失败不得留下半套对照条件。
    internal static void ApplyMotionOverrides(UiSettings ui, string? motion, string? gpu, string? hardware = null)
    {
        var level = motion switch
        {
            null => (UiAnimationLevel?)null,
            "off" => UiAnimationLevel.Off,
            "reduced" => UiAnimationLevel.Reduced,
            "full" => UiAnimationLevel.Full,
            _ => throw new ArgumentException("MOMOKA_PROBE_MOTION 仅允许 off、reduced、full")
        };
        var accelerated = gpu switch
        {
            null => (bool?)null,
            "0" => false,
            "1" => true,
            _ => throw new ArgumentException("MOMOKA_PROBE_GPU 仅允许 0 或 1")
        };
        var requested = hardware switch
        {
            null => (bool?)null,
            "0" => false,
            "1" => true,
            _ => throw new ArgumentException("MOMOKA_PROBE_UI_HARDWARE 仅允许 0 或 1")
        };
        if (requested.HasValue) ui.UiAnimationHardwareAcceleration = requested.Value;
        if (level.HasValue) ui.AnimationLevel = level.Value;
        if (accelerated.HasValue) ui.GpuAnimationsEnabled = accelerated.Value;
    }

    internal static string? ConnectedPath(string name, CardDetailTransitionReceipt[] observations, string search, bool completed)
    {
        if (name == "search-open") return (search, completed) switch
        {
            ("started", true) => "ConnectedAnimation",
            ("idle", false) => "None",
            _ => "Incomplete"
        };
        var direction = name switch
        {
            "small-detail" or "large-detail" => "forward",
            "small-return" or "large-return" => "return",
            _ => null
        };
        if (direction is null) return null;
        if (observations.Length == 0) return "None";
        return observations.Length <= 2 && observations.All(r => r.Direction == direction && !r.TimedOut)
            && (observations.Length == 1 || observations[0] is { Started: true, Completed: false, Terminal: false })
            && observations[^1] is { Terminal: true, Started: true, Completed: true }
            ? "ConnectedAnimation" : "Incomplete";
    }

    internal static bool SearchSettled(string outcome, bool completed) => outcome switch
    {
        "started" => completed,
        "idle" or "skipped" => true,
        _ => false
    };

    // 300 个步长，先下后上，避免根据执行速度提前结束或在底端反复原地滚动。
    internal static double DetailOffset(int step, double bottom) => Math.Min(bottom, 2700) * Math.Min(step, 300 - step) / 150;

    internal static double Travel(IReadOnlyList<double> offsets, int frames, double target, double finalOffset)
    {
        if (frames < 2 || offsets.Count != frames + 1 || !double.IsFinite(target) || target <= 0 || offsets[0] >= 1
            || !double.IsFinite(finalOffset) || finalOffset is < 0 or >= 1
            || offsets.Any(x => !double.IsFinite(x) || x < 0) || offsets.Max() < target * 0.95)
            throw new InvalidOperationException("滚动没有覆盖完整往返或缺少有效帧");
        double travel = 0;
        for (int i = 1; i < offsets.Count; i++) travel += Math.Abs(offsets[i] - offsets[i - 1]);
        return travel + Math.Abs(offsets[^1] - finalOffset);
    }

    internal static int RowStart(IEnumerable<(int Index, double X, double Y)> visible, double targetY) =>
        visible.Where(card => card.Index >= 0 && Math.Abs(card.Y - targetY) < 3)
            .MinBy(card => card.X).Index;

    // Rendering 是 UI 线程准备提交的时间点。覆盖首帧起 180ms 内开始的间隔，跨过终点的长停顿也计入。
    internal static double SwitchFrameGap(IReadOnlyList<double> frames, double firstCardMs)
    {
        if (frames.Count < 2 || frames[0] <= 0 || frames[^1] - frames[0] < 180
            || firstCardMs <= 0 || !frames.Contains(firstCardMs))
            throw new InvalidOperationException("页面切换没有覆盖首卡和完整淡入时段");
        var longest = 0d;
        for (var i = 1; i < frames.Count; i++)
        {
            var gap = frames[i] - frames[i - 1];
            if (!double.IsFinite(gap) || gap <= 0) throw new InvalidOperationException("渲染时间无效或倒序");
            if (frames[i - 1] - frames[0] < 180) longest = Math.Max(longest, gap);
        }
        return longest;
    }

    internal static void TimingSpan(IReadOnlyList<Momoka.Diagnostics.NavigationTimingEvent> events,
        string runId, string name, int count)
    {
        var begins = events.Where(entry => entry.RunId == runId && entry.Stage == name + "-begin").ToArray();
        var ends = events.Where(entry => entry.RunId == runId && entry.Stage == name + "-end").ToArray();
        if (begins.Length != 1 || ends.Length != 1 || ends[0].Count != count
            || ends[0].ElapsedMs < begins[0].ElapsedMs)
            throw new InvalidOperationException($"计时阶段缺失、重复、数量或顺序错误：{name}");
    }

    internal static void ReleasedSearch(int remainingSubscriptions, int results)
    {
        if (remainingSubscriptions != 0 || results != 0)
            throw new InvalidOperationException($"离页仍保留订阅或搜索结果：subscriptions={remainingSubscriptions}, results={results}");
    }

    internal static void MatchingReadCanceled(bool canceled, bool successorBusy, int successorRows)
    {
        if (!canceled || !successorBusy || successorRows != 0)
            throw new InvalidOperationException("关闭没有取消只读搜索，或旧回调覆盖了新访问的读取中状态");
    }

    internal static void OneLogWake(int posts, int callbacks, int rows, int capacity, bool hasLatest)
    {
        if (posts != 1 || callbacks != 1 || rows != capacity || !hasLatest)
            throw new InvalidOperationException($"日志洪峰没有合并/追到最新尾部：posts={posts}, callbacks={callbacks}, rows={rows}, capacity={capacity}, latest={hasLatest}");
    }
}
