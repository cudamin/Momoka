using Momoka.Configuration;
using Momoka.Shell;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PerformanceProbeRulesTests
{
    internal static void Register()
    {
        Test("探针启动等待缺省为零，只接受三十秒内的非负整毫秒", () =>
        {
            Assert.Equal(0, PerformanceProbeRules.StartDelayMilliseconds(null));
            foreach (var delay in new[] { 0, 1, 1000, 29999, 30000 })
                Assert.Equal(delay, PerformanceProbeRules.StartDelayMilliseconds(delay.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Equal(1, PerformanceProbeRules.StartDelayMilliseconds("00001"));
        });
        Test("探针启动等待拒绝越界、空白、符号、小数和溢出，不回落为无上限等待", () =>
        {
            foreach (var invalid in new[] { "", "-1", "+1", " 1", "1 ", "1.0", "1e3", "30001", "2147483648", "١" })
                Assert.Throws<ArgumentException>(() => PerformanceProbeRules.StartDelayMilliseconds(invalid));
        });
        Test("拖窗首帧：海报墙跨留白断点时按目标宽度计算客户区，保留固定占位", () =>
        {
            static double Inset(double width) => width < 720 ? 25 : 35;
            Assert.Equal(650, PerformanceProbeRules.WallClientWidth(600, 760, 690, Inset));
            Assert.Equal(760, PerformanceProbeRules.WallClientWidth(690, 650, 600, Inset));
            foreach (var client in new[] { 650, 760 })
                foreach (var reserved in new[] { 0, 17 })
                    foreach (var target in Enumerable.Range(450, 650))
                    {
                        var available = client - reserved - 2 * Inset(client);
                        var requested = PerformanceProbeRules.WallClientWidth(target, client, available, Inset);
                        Assert.Equal((double)target, requested - reserved - 2 * Inset(requested));
                    }
        });
        Test("拖窗首帧：客户区取整跨档时重新选留白，拒绝未布局和无法落定的尺寸", () =>
        {
            static double Inset(double width) => width < 720 ? 25 : 35;
            Assert.Equal(740, PerformanceProbeRules.WallClientWidth(669, 760, 689.25, Inset));
            Assert.Equal(719, PerformanceProbeRules.WallClientWidth(669, 760, 689.75, Inset));
            foreach (var missing in new[] { 0, -1, 761, double.NaN, double.PositiveInfinity })
                Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.WallClientWidth(600, 760, missing, Inset));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.WallClientWidth(655, 760, 710, w => w < 720 ? 35 : 25));
        });
        Test("主页实帧：只统计不同在线来源及实际提供目录的来源，不输出账号或目录身份", () =>
        {
            const string canary = "fixture-private-value-17";
            var totals = PerformanceProbeRules.SourceCounts([canary, "two", "three", "two"],
                [null, "other", "two", "two", canary]);
            Assert.Equal(3, totals.Online);
            Assert.Equal(2, totals.Contributing);
            Assert.DoesNotContain(canary, totals.ToString());
            Assert.True(PerformanceProbeRules.SourceCounts([], [null, canary]) == (0, 0));
            Assert.True(PerformanceProbeRules.SourceCounts(["one"], []) == (1, 0));
        });
        Test("定长滚动：完整往返计入每一步，拒绝缺帧、未移动、未回顶和无效位置", () =>
        {
            foreach (var height in new[] { 710d, 4500d })
            {
                var offsets = Enumerable.Range(0, 301).Select(i => PerformanceProbeRules.DetailOffset(i, height)).ToArray();
                Assert.Equal(Math.Min(2700, height), offsets[150]);
                Assert.True(Math.Abs(PerformanceProbeRules.Travel(offsets, 300, offsets[150], 0) - offsets[150] * 2) < 0.01);
            }
            double[] observed = [0, 100, 5];
            Assert.Equal(200d, PerformanceProbeRules.Travel(observed, 2, 100, 0));
            Assert.Equal(5d, observed[^1]);
            foreach (var end in new[] { 5d, -1d, double.NaN })
                Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.Travel(observed, 2, 100, end));
            foreach (double[] positions in new double[][] { [], [0, 100], [0, 0, 0], [5, 100, 0], [0, double.NaN, 0], [0, -1, 0] })
                Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.Travel(positions, 2, 100, 0));
        });
        Test("详情重挂：新外观计时器已启动且离树的计时器不可复活", () =>
        {
            Assert.True(PerformanceProbeRules.AppearanceWatchRestored(true, false, true));
            Assert.False(PerformanceProbeRules.AppearanceWatchRestored(false, false, true));
            Assert.False(PerformanceProbeRules.AppearanceWatchRestored(true, true, true));
            Assert.False(PerformanceProbeRules.AppearanceWatchRestored(true, true, null));
            Assert.False(PerformanceProbeRules.AppearanceWatchRestored(true, false, null));
            Assert.False(PerformanceProbeRules.AppearanceWatchRestored(true, false, false));
        });
        Test("离树长时观察：只允许独立选中的固定工作量，常规回收批数不变", () =>
        {
            Assert.Equal(3, PerformanceProbeRules.LifetimeBatches(null, false));
            Assert.Equal(3, PerformanceProbeRules.LifetimeBatches(null, true));
            Assert.Equal(12, PerformanceProbeRules.LifetimeBatches("48", true));
            Assert.Throws<ArgumentException>(() => PerformanceProbeRules.LifetimeBatches("48", false));
            foreach (var invalid in new[] { "", " 48", "0", "12", "49", "all" })
                Assert.Throws<ArgumentException>(() => PerformanceProbeRules.LifetimeBatches(invalid, true));
        });
        Test("匿名性能探针：缺省保留两项原值，独立覆盖，非法值零改动", () =>
        {
            foreach (var level in Enum.GetValues<UiAnimationLevel>())
            {
                foreach (var gpu in new[] { false, true })
                {
                    var ui = new UiSettings { AnimationLevel = level, GpuAnimationsEnabled = gpu };
                    PerformanceProbeRules.ApplyMotionOverrides(ui, null, null);
                    Assert.Equal(level, ui.AnimationLevel);
                    Assert.Equal(gpu, ui.GpuAnimationsEnabled);
                    PerformanceProbeRules.ApplyMotionOverrides(ui, null, gpu ? "0" : "1");
                    Assert.Equal(level, ui.AnimationLevel);
                    Assert.Equal(!gpu, ui.GpuAnimationsEnabled);
                    foreach (var next in Enum.GetValues<UiAnimationLevel>())
                    {
                        PerformanceProbeRules.ApplyMotionOverrides(ui, next.ToString().ToLowerInvariant(), null);
                        Assert.Equal(next, ui.AnimationLevel);
                        Assert.Equal(!gpu, ui.GpuAnimationsEnabled);
                    }
                }
            }
            var original = new UiSettings { AnimationLevel = UiAnimationLevel.Reduced, GpuAnimationsEnabled = true };
            foreach (var (level, gpu) in new[] { ("full", "-1"), ("wrong", "0"), ("", "0"), ("off", "true"), ("1", "1") })
            {
                Assert.Throws<ArgumentException>(() => PerformanceProbeRules.ApplyMotionOverrides(original, level, gpu));
                Assert.Equal(UiAnimationLevel.Reduced, original.AnimationLevel);
                Assert.True(original.GpuAnimationsEnabled);
            }
        });
        Test("旅程动效路径：核对真实完成事件、方向和单次结算，不从 GPU 偏好推断", () =>
        {
            var started = new CardDetailTransitionReceipt("forward", true, false, false, ConnectedMotionReason.None, false, 4, 5);
            var done = started with { Completed = true, Terminal = true };
            string? Actual(string name, params CardDetailTransitionReceipt[] observations) =>
                PerformanceProbeRules.ConnectedPath(name, observations, "idle", false);
            Assert.Equal("ConnectedAnimation", Actual("large-detail", started, done));
            Assert.Equal("ConnectedAnimation", Actual("small-return", done with { Direction = "return" }));
            Assert.Equal("None", Actual("small-return"));
            Assert.Equal("Incomplete", Actual("large-detail", started));
            Assert.Equal("Incomplete", Actual("large-detail", done, done));
            Assert.Equal("Incomplete", Actual("large-detail", started, started, done));
            Assert.Equal("Incomplete", Actual("large-detail", started with { Completed = true }, done));
            Assert.Equal("Incomplete", Actual("large-detail", started with { Started = false }, done));
            Assert.Equal("Incomplete", Actual("large-detail", done with { TimedOut = true }));
            Assert.Equal("Incomplete", Actual("small-return", done));
            Assert.True(Actual("home-return") is null);
            Assert.Equal("None", Actual("search-open"));
            Assert.Equal("ConnectedAnimation", PerformanceProbeRules.ConnectedPath("search-open", [], "started", true));
            Assert.Equal("Incomplete", PerformanceProbeRules.ConnectedPath("search-open", [], "started", false));
            Assert.Equal("Incomplete", PerformanceProbeRules.ConnectedPath("search-open", [], "skipped", false));
        });
        Test("标题搜索：只备好动画或未收到原生完成事件不可计作落定，关闭与回退保留页面检查", () =>
        {
            foreach (bool completed in new[] { true, false })
            {
                Assert.False(PerformanceProbeRules.SearchSettled("prepared", completed));
                Assert.False(PerformanceProbeRules.SearchSettled("unknown", completed));
                Assert.True(PerformanceProbeRules.SearchSettled("idle", completed));
                Assert.True(PerformanceProbeRules.SearchSettled("skipped", completed));
                Assert.Equal(completed, PerformanceProbeRules.SearchSettled("started", completed));
            }
        });
        Test("深返回用窗口内的行首核对锚点，不把七列第三格当成第一格", () =>
        {
            Assert.Equal(1498, PerformanceProbeRules.RowStart([(1500, 358, -17), (1498, 0, -17), (1505, 0, 310)], -17));
            Assert.Equal(1500, PerformanceProbeRules.RowStart([(1494, 0, -344), (1500, 0, -17), (1501, 179, -17)], -17));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.RowStart([(1500, 0, 310)], -17));
        });
        Test("侧栏切库帧间隔保留跨过淡入末端的长停顿，不计入之后的空闲", () =>
        {
            Assert.Equal(95d, PerformanceProbeRules.SwitchFrameGap([50, 110, 180, 275, 500], 180));
            Assert.Equal(200d, PerformanceProbeRules.SwitchFrameGap([10, 210], 210));
        });
        Test("侧栏切库缺少首卡、样本不满淡入时段或时钟无效时拒绝取证", () =>
        {
            foreach (double[] frames in new double[][] { [], [10], [10, 30], [10, 40, 240], [10, 30, 29, 210], [10, 30, double.NaN] })
                Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.SwitchFrameGap(frames, 30));
        });
        Test("性能计时守卫：缺少、重复、错归属和倒序阶段均拒绝", () =>
        {
            var begin = new Momoka.Diagnostics.NavigationTimingEvent("run", "probe", "work-begin", 2, 0, 1, default);
            var end = begin with { Stage = "work-end", ElapsedMs = 3, Count = 4 };
            PerformanceProbeRules.TimingSpan([begin, end], "run", "work", 4);
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.TimingSpan([begin], "run", "work", 4));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.TimingSpan([begin, begin, end], "run", "work", 4));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.TimingSpan([begin, end with { RunId = "other" }], "run", "work", 4));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.TimingSpan([begin, end with { ElapsedMs = 1 }], "run", "work", 4));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.TimingSpan([begin, end], "run", "work", 5));
        });
        Test("性能探针守卫：正常收尾与有界唤醒通过", () =>
        {
            PerformanceProbeRules.ReleasedSearch(0, 0);
            PerformanceProbeRules.MatchingReadCanceled(true, true, 0);
            PerformanceProbeRules.OneLogWake(1, 1, 80, 80, true);
        });
        Test("性能探针守卫：残余单例订阅和结果均拒绝", () =>
        {
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.ReleasedSearch(1, 0));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.ReleasedSearch(0, 1));
        });
        Test("性能探针守卫：未取消与旧success/finally覆盖新访问均拒绝", () =>
        {
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.MatchingReadCanceled(false, true, 0));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.MatchingReadCanceled(true, false, 0));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.MatchingReadCanceled(true, true, 1));
        });
        Test("性能探针守卫：每日志唤醒、未消费或丢尾部均拒绝", () =>
        {
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.OneLogWake(10000, 10000, 80, 80, true));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.OneLogWake(1, 0, 80, 80, true));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.OneLogWake(1, 1, 79, 80, true));
            Assert.Throws<InvalidOperationException>(() => PerformanceProbeRules.OneLogWake(1, 1, 80, 80, false));
        });
    }
}
