using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PosterContinuityEvidenceTests
{
    private static readonly PosterContinuityBounds Source = new(10, 20, 19, 29);
    private static readonly PosterContinuityBounds Target = new(110, 120, 129, 139);
    private static readonly PosterContinuityBounds ArcSource = new(276, 160, 303, 435);
    private static readonly PosterContinuityBounds ArcTarget = new(349, 120, 372, 353);

    internal static void Register()
    {
        Test("封面单例采屏只缩小本次案例，计时轮始终保留全部往返", () =>
        {
            Assert.Null(ConnectedPosterContinuity.SelectRoundTrip(null, true));
            Assert.Null(ConnectedPosterContinuity.SelectRoundTrip("", true));
            foreach (var selected in new[] { "home-0", "home-1", "home-2", "library-0", "library-1", "library-2" })
            {
                Assert.Equal(selected, ConnectedPosterContinuity.SelectRoundTrip(selected, true));
                Assert.Null(ConnectedPosterContinuity.SelectRoundTrip(selected, false));
            }
            Assert.Null(ConnectedPosterContinuity.SelectRoundTrip("invalid", false));
            var rejected = false;
            try { ConnectedPosterContinuity.SelectRoundTrip("home-3", true); }
            catch (ArgumentException) { rejected = true; }
            Assert.True(rejected);
        });
        Test("关联海报投影：原始比例和栅格比例由控件几何独立得出标记端点", () =>
        {
            Assert.Equal(new PosterContinuityBounds(10, 20, 52, 394),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 260, 375, 1));
            Assert.Equal(new PosterContinuityBounds(12, 25, 66, 493),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 260, 375, 1.25));
            Assert.Equal(new PosterContinuityBounds(20, 40, 105, 789),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 260, 375, 2));
        });
        Test("关联海报投影：UniformToFill 居中裁剪后只保留表面内红条", () =>
        {
            Assert.Equal(new PosterContinuityBounds(10, 20, 16, 119),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 80, 100, 1, 120, 120));
            Assert.Equal(new PosterContinuityBounds(10, 20, 26, 69),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 100, 50, 1, 120, 120));
            Assert.Equal(new PosterContinuityBounds(0, 0, -1, -1),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 20, 100, 1, 120, 120));
        });
        Test("关联海报投影：无效几何、比例和图像尺寸不得制造端点", () =>
        {
            foreach (var geometry in new[]
            {
                (-1d, 20d, 260d, 375d, 1d), (10d, -1d, 260d, 375d, 1d),
                (10d, 20d, 0d, 375d, 1d), (10d, 20d, 260d, -1d, 1d),
                (10d, 20d, 260d, 375d, 0d), (double.NaN, 20d, 260d, 375d, 1d),
                (10d, 20d, 260d, 375d, double.PositiveInfinity),
                (10d, 20d, 260d, 375d, double.MaxValue),
                (int.MaxValue, 20d, 260d, 375d, 1d)
            })
                Assert.Equal(new PosterContinuityBounds(0, 0, -1, -1),
                    ConnectedPosterContinuity.ProjectMarker(geometry.Item1, geometry.Item2, geometry.Item3, geometry.Item4, geometry.Item5));
            Assert.Equal(new PosterContinuityBounds(0, 0, -1, -1),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 260, 375, 1, imageWidth: 0));
            Assert.Equal(new PosterContinuityBounds(0, 0, -1, -1),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 260, 375, 1, imageWidth: 5));
            Assert.Equal(new PosterContinuityBounds(0, 0, -1, -1),
                ConnectedPosterContinuity.ProjectMarker(10, 20, 260, 375, 1, imageHeight: -1));
        });
        Test("关联海报连续性：完整有图阶段禁用动画时阻断，不能静态回退冒充通过", () =>
        {
            InvalidOperationException? failure = null;
            try { ConnectedPosterContinuity.RequireAnimationEnabled(full: true, hasPoster: true, animationEnabled: false); }
            catch (InvalidOperationException error) { failure = error; }
            Assert.NotNull(failure);
            Assert.Contains("无法验证完整封面动画", failure!.Message);
        });
        Test("关联海报连续性：完整可用与无图关闭阶段仍按实际动画许可执行", () =>
        {
            foreach (var full in new[] { false, true })
                foreach (var hasPoster in new[] { false, true })
                    foreach (var enabled in new[] { false, true })
                    {
                        if (full && hasPoster && !enabled) continue;
                        Assert.Equal(hasPoster && enabled, ConnectedPosterContinuity.RequireAnimationEnabled(full, hasPoster, enabled));
                    }
        });
        Test("关联海报连续性：有效采样包含点击前来源、中间移动和落位后目标才通过", () =>
        {
            var result = Evaluate(Moving());
            Assert.Equal("passed", result.Outcome);
            Assert.Equal("sampled-marker-continuous", result.Reason);
            Assert.Equal(1, result.IntermediateFrames);
            Assert.Equal(0, result.BlankFrames);
            Assert.Equal(20d, result.MaxGapMs);
        });
        Test("原路落位：中段、接近目标和最终交接均有实屏标记", () =>
        {
            var result = Direct(50, 90, 106);
            Assert.Equal("passed", result.Outcome);
            Assert.Equal(2, result.IntermediateFrames);
        });
        Test("原路落位：错位停住再瞬移、先飞过目标再回弹均不得通过", () =>
        {
            Assert.Equal("landing-jump", Direct(40, 70, 70).Reason);
            Assert.Equal("landing-reversed", Direct(80, 100, 84).Reason);
            Assert.Equal("landing-overshoot", Direct(80, 100, 121).Reason);
        });
        Test("原路落位：双图、漏帧、长采样间隙不能作为连续实证", () =>
        {
            Assert.Equal("marker-outside-single-poster-envelope", Direct(40, 70, 92, twice: true).Reason);
            Assert.Equal("marker-missing-in-captured-frame", Direct(40, 70, 92, blank: true).Reason);
            Assert.Equal("capture-gap-exceeds-limit", Direct(40, 70, 92, gap: true).Reason);
        });
        Test("关联海报连续性：原生重力弧线可短暂下探至两端联合区域之外", () =>
        {
            var result = EvaluateArc(Arcing());
            Assert.Equal("passed", result.Outcome);
            Assert.Equal(1, result.IntermediateFrames);
        });
        Test("关联海报连续性：弧线路径仍须满足二十五毫秒捕获间隔", () =>
        {
            var frames = Arcing();
            for (var index = 2; index < frames.Length; index++)
                frames[index] = frames[index] with { StartMs = frames[index].StartMs + 30, EndMs = frames[index].EndMs + 30 };
            var result = EvaluateArc(frames);
            Assert.Equal("unverified", result.Outcome);
            Assert.Equal("capture-gap-exceeds-limit", result.Reason);
            Assert.Equal(50d, result.MaxGapMs);
        });
        Test("关联海报连续性：细条、短边与小面积残片不能冒充完整标记", () =>
        {
            foreach (var bounds in new[] { new PosterContinuityBounds(60, 70, 61, 89), new(60, 70, 79, 71), new(60, 70, 64, 74) })
            {
                var frames = Moving();
                frames[2] = Frame(40, bounds);
                var result = Evaluate(frames);
                Assert.Equal("unverified", result.Outcome);
                Assert.Equal("marker-outside-single-poster-envelope", result.Reason);
            }
        });
        Test("关联海报连续性：达到全局像素阈值的稀疏噪点不能冒充完整标记", () =>
        {
            foreach (var pixels in new[] { 16, 60 })
            {
                var frames = Moving();
                frames[2] = frames[2] with { Pixels = pixels };
                var result = Evaluate(frames);
                Assert.Equal("unverified", result.Outcome);
                Assert.Equal("marker-outside-single-poster-envelope", result.Reason);
            }
        });
        Test("关联海报连续性：容许弧线仍拒绝双端点联合框与远离控件的标记", () =>
        {
            foreach (var bounds in new[]
            {
                new PosterContinuityBounds(276, 120, 372, 435),
                new(500, 192, 526, 465),
                new(281, 700, 307, 973),
                new(281, 20, 307, 293)
            })
            {
                var frames = Arcing();
                frames[2] = Frame(40, bounds);
                Assert.Equal("unverified", EvaluateArc(frames).Outcome);
            }
        });
        Test("关联海报连续性：任一空白帧即失败，恢复到目标不能洗绿", () =>
        {
            foreach (var index in new[] { 1, 2, 3, 4 })
            {
                var frames = Moving();
                frames[index] = frames[index] with { Pixels = 0, Right = -1, Bottom = -1 };
                var result = Evaluate(frames);
                Assert.Equal("failed", result.Outcome);
                Assert.Equal("marker-missing-in-captured-frame", result.Reason);
                Assert.Equal(1, result.BlankFrames);
            }
        });
        Test("关联海报连续性：小于阈值的噪点不能冒充海报", () =>
        {
            var frames = Moving();
            frames[2] = frames[2] with { Pixels = 1 };
            Assert.Equal("failed", Evaluate(frames).Outcome);
        });
        Test("关联海报连续性：全旧帧与首尾跳变都不能证明连续移动", () =>
        {
            var stale = Moving().Select(frame => Frame(frame.StartMs, Source)).ToArray();
            Assert.Equal("unverified", Evaluate(stale).Outcome);
            var jump = Moving();
            jump[2] = Frame(jump[2].StartMs, Target);
            var result = Evaluate(jump);
            Assert.Equal("unverified", result.Outcome);
            Assert.Equal("intermediate-position-not-observed", result.Reason);
        });
        Test("关联海报连续性：缺点击前或落位后完整帧不能通过", () =>
        {
            Assert.Equal("unverified", Evaluate(Moving().Skip(1).ToArray()).Outcome);
            Assert.Equal("unverified", Evaluate(Moving().SkipLast(1).ToArray()).Outcome);
            var crossing = Moving();
            crossing[0] = crossing[0] with { EndMs = 11 };
            Assert.Equal("unverified", Evaluate(crossing).Outcome);
        });
        Test("关联海报连续性：首帧不是来源或末帧不是目标不得通过", () =>
        {
            var wrongSource = Moving();
            wrongSource[0] = Frame(0, Target);
            Assert.Equal("unverified", Evaluate(wrongSource).Outcome);
            var wrongTarget = Moving();
            wrongTarget[^1] = Frame(80, Source);
            Assert.Equal("unverified", Evaluate(wrongTarget).Outcome);
        });
        Test("关联海报连续性：采样大间隙和单次长捕获诚实标为未验证", () =>
        {
            var gap = Moving();
            for (var index = 2; index < gap.Length; index++)
                gap[index] = gap[index] with { StartMs = gap[index].StartMs + 30, EndMs = gap[index].EndMs + 30 };
            var gapResult = Evaluate(gap);
            Assert.Equal("unverified", gapResult.Outcome);
            Assert.Equal("capture-gap-exceeds-limit", gapResult.Reason);
            Assert.Equal(50d, gapResult.MaxGapMs);
            var longCapture = Moving();
            longCapture[^1] = longCapture[^1] with { EndMs = 106 };
            var captureResult = Evaluate(longCapture);
            Assert.Equal("unverified", captureResult.Outcome);
            Assert.Equal("capture-gap-exceeds-limit", captureResult.Reason);
            Assert.Equal(26d, captureResult.MaxGapMs);
        });
        Test("关联海报连续性：不稳定、重复、回退、重叠与非有限时间不得通过", () =>
        {
            foreach (var reading in new[]
            {
                Frame(40, new(60, 70, 73, 83)) with { Stable = false },
                Frame(20, new(60, 70, 73, 83)),
                Frame(19, new(60, 70, 73, 83)),
                Frame(21, new(60, 70, 73, 83)),
                Frame(double.NaN, new(60, 70, 73, 83)),
                Frame(double.PositiveInfinity, new(60, 70, 73, 83)),
                Frame(40, new(60, 70, 73, 83)) with { EndMs = 39 }
            })
            {
                var frames = Moving();
                frames[2] = reading;
                Assert.Equal("unverified", Evaluate(frames).Outcome);
            }
        });
        Test("关联海报连续性：非法包围盒与像素读数不得通过", () =>
        {
            foreach (var reading in new[]
            {
                Frame(40, new(-1, 70, 73, 83)),
                Frame(40, new(74, 70, 73, 83)),
                Frame(40, new(60, 70, 73, 83)) with { Pixels = -1 },
                Frame(40, new(60, 70, 73, 83)) with { Pixels = 1000 }
            })
            {
                var frames = Moving();
                frames[2] = reading;
                Assert.Equal("unverified", Evaluate(frames).Outcome);
            }
        });
        Test("关联海报连续性：双端点联合大框和区域外标记不能冒充中间帧", () =>
        {
            foreach (var bounds in new[] { new PosterContinuityBounds(10, 20, 129, 139), new(500, 500, 513, 513) })
            {
                var frames = Moving();
                frames[2] = Frame(40, bounds);
                Assert.Equal("unverified", Evaluate(frames).Outcome);
            }
        });
        Test("关联海报连续性：空序列、无效观察边界和不可区分端点不得通过", () =>
        {
            Assert.Equal("unverified", Evaluate([]).Outcome);
            Assert.Equal("unverified", ConnectedPosterContinuity.Evaluate(Moving(), Source, Target, 70, 10).Outcome);
            Assert.Equal("unverified", ConnectedPosterContinuity.Evaluate(Moving(), Source, Source, 10, 70).Outcome);
            Assert.Equal("unverified", ConnectedPosterContinuity.Evaluate(Moving(), Source, Target, 10, 70, maxFrameGapMs: 0).Outcome);
        });
    }

    private static PosterContinuityDecision Evaluate(PosterContinuityFrame[] frames) =>
        ConnectedPosterContinuity.Evaluate(frames, Source, Target, 10, 70);

    private static PosterContinuityDecision Direct(int x, int middle, int last, bool twice = false, bool blank = false, bool gap = false)
    {
        static PosterContinuityBounds At(int left) => new(left, 10, left + 19, 219);
        var frames = new[] { Frame(0, At(10)), Frame(10, At(10)), Frame(20, At(x)),
            Frame(30, At(middle)), Frame(40, At(last)), Frame(50, At(110)), Frame(gap ? 100 : 60, At(110)) };
        if (twice) frames[3] = Frame(30, new(10, 10, 129, 219));
        if (blank) frames[3] = frames[3] with { Pixels = 0 };
        return ConnectedPosterContinuity.EvaluateDirect(frames, At(10), At(110), 5, 55);
    }

    private static PosterContinuityDecision EvaluateArc(PosterContinuityFrame[] frames) =>
        ConnectedPosterContinuity.Evaluate(frames, ArcSource, ArcTarget, 10, 70);

    private static PosterContinuityFrame[] Moving() =>
        [Frame(0, Source), Frame(20, Source), Frame(40, new(60, 70, 73, 83)), Frame(60, Target), Frame(80, Target)];

    private static PosterContinuityFrame[] Arcing() =>
        [Frame(0, ArcSource), Frame(20, ArcSource), Frame(40, new(281, 192, 307, 465)), Frame(60, ArcTarget), Frame(80, ArcTarget)];

    private static PosterContinuityFrame Frame(double atMs, PosterContinuityBounds bounds) =>
        new(atMs, atMs + 2, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom,
            Math.Max(16, (int)((bounds.Right - (double)bounds.Left + 1) * (bounds.Bottom - (double)bounds.Top + 1) * 0.9)));
}
