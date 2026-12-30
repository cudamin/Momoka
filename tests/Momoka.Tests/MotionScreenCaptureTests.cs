using System.Diagnostics;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MotionScreenCaptureTests
{
    internal static void Register()
    {
        Test("动效真实裁切：同次采屏分段耗时与GC计数只作诊断且不改像素和稳定判定", () =>
        {
            var state = NewState();
            var bytes = new byte[129 * 221 * 4];
            state.Frames.Enqueue(new(129, 221, bytes) { OriginX = 1076, OriginY = 212 });
            var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var started = Stopwatch.GetTimestamp();
            var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 123,
                new(new(76, 12, 204, 232), 1));
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var completedCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var diagnostic = captured.GetType().GetProperty("Diagnostic",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(captured);
            Assert.NotNull(diagnostic);
            object Read(string property)
            {
                var found = diagnostic!.GetType().GetProperty(property);
                Assert.NotNull(found, $"同次捕获诊断缺少 {property}");
                return found!.GetValue(diagnostic)!;
            }
            var stages = new[] { "ReadBoundsMs", "GuardMs", "CopyMs", "AfterBoundsMs" }
                .Select(property => (double)Read(property)).ToArray();
            Assert.True(stages.All(value => double.IsFinite(value) && value >= 0));
            Assert.True(stages.Sum() <= elapsed + 0.001, "分段总时长不能超出同次采屏调用的外层时长");
            for (var generation = 0; generation < collections.Length; generation++)
            {
                var count = (int)Read($"Gen{generation}Collections");
                Assert.True(count >= 0 && count <= completedCollections[generation] - collections[generation],
                    "同次捕获的GC计数必须落在外层观测范围内");
            }
            Assert.Equal(1, state.ScreenCopies.Count);
            Assert.True(ReferenceEquals(bytes, captured.Pixels.Bytes));
            Assert.True(captured.Pixels.Stable);
        });
        Test("动效真实裁切：同帧记录前后客户区与原始像素几何供不稳定诊断", () =>
        {
            foreach (var change in new[] { "stable", "move", "resize", "origin", "size" })
            {
                var state = NewState();
                state.Frames.Enqueue(new(change == "size" ? 128 : 129, 221, new byte[129 * 221 * 4])
                { OriginX = change == "origin" ? 1077 : 1076, OriginY = 212 });
                state.AfterScreenCopy = () =>
                {
                    if (change == "move") state.CurrentOriginX++;
                    if (change == "resize") state.ClientWidth--;
                };
                var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 123,
                    new(new(76, 12, 204, 232), 1));
                var diagnostic = captured.GetType().GetProperty("Diagnostic",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(captured);
                Assert.NotNull(diagnostic, "每帧须保留稳定判定所用的原始几何，不能事后重采");
                int Read(string property) => (int)diagnostic!.GetType().GetProperty(property)!.GetValue(diagnostic)!;
                Assert.Equal(1000, Read("BeforeLeft"));
                Assert.Equal(1000, Read("BeforeWidth"));
                Assert.Equal(change == "move" ? 1001 : 1000, Read("AfterLeft"));
                Assert.Equal(change == "resize" ? 999 : 1000, Read("AfterWidth"));
                Assert.Equal(200, Read("BeforeTop"));
                Assert.Equal(200, Read("AfterTop"));
                Assert.Equal(720, Read("BeforeHeight"));
                Assert.Equal(720, Read("AfterHeight"));
                Assert.Equal(change == "origin" ? 1077 : 1076, Read("OriginX"));
                Assert.Equal(212, Read("OriginY"));
                Assert.Equal(change == "size" ? 128 : 129, Read("Width"));
                Assert.Equal(221, Read("Height"));
                Assert.Equal(change == "stable", captured.Pixels.Stable);
                Assert.Equal(1, state.ScreenCopies.Count);
            }
        });
        Test("动效真实裁切：只拷贝已发布ROI，原客户区坐标与同帧PNG完整保留", () =>
        {
            var state = NewState();
            var region = new MotionCaptureRegion(new(76, 12, 204, 232), 24.3474);
            var bytes = new byte[129 * 221 * 4];
            for (var y = 96; y < 124; y++)
                for (var x = 16; x < 112; x++) bytes[(y * 129 + x) * 4 + 1] = 255;
            state.Frames.Enqueue(new(129, 221, bytes) { OriginX = 1076, OriginY = 212 });
            var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 123, region);
            Assert.Equal((1076, 212, 129, 221), state.ScreenCopies.Single());
            Assert.True(ReferenceEquals(region, captured.Region));
            Assert.True(ReferenceEquals(bytes, captured.Pixels.Bytes));
            Assert.True(captured.Pixels.Stable);
            Assert.Equal(1000, captured.Bounds.ClientWidth);
            Assert.Equal(720, captured.Bounds.ClientHeight);
            Assert.Equal(123L, captured.Pixels.At);
            var read = MotionProbeEvidence.ReadCrop(bytes, 129, 221, true, 30, false, captured.Bounds);
            Assert.Equal(92, read.Left);
            Assert.Equal(108, read.Top);
            Assert.Equal(187, read.Right);
            Assert.Equal(135, read.Bottom);
            Assert.Equal(2688, read.Pixels);
            var encoded = captured.SaveAsync("anonymous-crop.png");
            Assert.True(encoded.IsCompletedSuccessfully);
            Assert.True(ReferenceEquals(bytes, state.EncodedBytes));
            Assert.Equal(1, state.ScreenCopies.Count);
            Assert.Equal(8, state.OwnerQueries.Count);
            Assert.True(state.OwnerQueries.Skip(4).All(point => point.X >= 1076 && point.X <= 1204
                && point.Y >= 212 && point.Y <= 432));
        });
        Test("动效真实裁切：未有布局ROI时保留整客户区捕获，禁止猜测绿色标记", () =>
        {
            var state = NewState();
            var bytes = new byte[1000 * 720 * 4];
            state.Frames.Enqueue(new(1000, 720, bytes));
            var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 2, null);
            Assert.Null(captured.Region);
            Assert.True(captured.Pixels.Stable);
            Assert.Equal((1000, 200, 1000, 720), state.ScreenCopies.Single());
            Assert.Equal(new MotionMarkerRegion(0, 0, 999, 719), captured.Bounds.Area);
        });
        Test("动效真实裁切：窗口移动或全客户区尺寸变化时拒绝稳定，即使ROI字节没变", () =>
        {
            foreach (var moved in new[] { false, true })
            {
                var state = NewState();
                state.Frames.Enqueue(new(129, 221, new byte[129 * 221 * 4]) { OriginX = 1076, OriginY = 212 });
                state.AfterScreenCopy = () => { if (moved) state.CurrentOriginX++; else state.ClientWidth--; };
                var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 3,
                    new(new(76, 12, 204, 232), 1));
                Assert.False(captured.Pixels.Stable);
                Assert.Equal(1000, captured.Bounds.ClientWidth);
                Assert.Equal(1000, captured.Bounds.ClientLeft);
            }
        });
        Test("动效真实裁切：客户区或ROI遮挡在BitBlt前拒绝，坏读数与坏捕获不重试", () =>
        {
            foreach (var roiOnly in new[] { false, true })
            {
                var state = NewState();
                state.OwnerAt = point => !roiOnly || point.X >= 1076 && point.X <= 1204
                    ? ProbeEvidenceState.Foreign : ProbeEvidenceState.Own;
                Assert.Throws<InvalidOperationException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 4, new(new(76, 12, 204, 232), 1)));
                Assert.Equal(0, state.ScreenCopies.Count);
            }
            foreach (var origin in new[] { false, true })
            {
                var state = NewState();
                if (origin) state.OriginReadSucceeds = false;
                else state.ClientRectReadSucceeds = false;
                Assert.Throws<InvalidOperationException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 5, null));
                Assert.Equal(0, state.ScreenCopies.Count);
            }
            var failureState = NewState();
            var failure = new IOException("actual copy endpoint failed");
            failureState.CaptureFailure = failure;
            Assert.True(ReferenceEquals(failure, Assert.Catch<IOException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                ProbeEvidenceState.Own, 6, new(new(76, 12, 204, 232), 1)))));
            Assert.Equal(1, failureState.ScreenCopies.Count);
        });
        Test("动效真实裁切：越界、反向、非法尺寸与坐标溢出在采屏前拒绝", () =>
        {
            foreach (var region in new[]
            {
                new MotionMarkerRegion(-1, 12, 204, 232), new MotionMarkerRegion(76, -1, 204, 232),
                new MotionMarkerRegion(76, 12, 1000, 232), new MotionMarkerRegion(76, 12, 204, 720),
                new MotionMarkerRegion(76, 12, 75, 232), new MotionMarkerRegion(76, 12, 204, 11)
            })
            {
                var state = NewState();
                Assert.Throws<ArgumentException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 7, new(region, 1)));
                Assert.Equal(0, state.ScreenCopies.Count);
            }
            Assert.Throws<ArgumentException>(() => MotionCaptureBounds.Create(0, 0, 0, 720, null));
            Assert.Throws<OverflowException>(() => MotionCaptureBounds.Create(int.MaxValue, 0, 1000, 720, new(1, 0, 2, 2)));
            Assert.Throws<OverflowException>(() => MotionCaptureBounds.Create(0, 0, int.MaxValue, int.MaxValue, null));
        });
        Test("实屏取样：本会话显示器关闭时在BitBlt前拒绝，变暗与未订阅照常取样", () =>
        {
            // 关屏后四个取样点照样落在本窗上；没有这条，读回的关屏前旧帧会被当成当前画面（2026-11-30 全量探针）。
            try
            {
                var state = NewState();
                state.Frames.Enqueue(new(1000, 720, new byte[1000 * 720 * 4]));
                ProbeDisplay.Observe(0);
                var error = Assert.Catch<InvalidOperationException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 8, null));
                Assert.Contains("显示器已关闭", error.Message);
                Assert.Equal(0, state.ScreenCopies.Count, "关屏时不得拷贝屏幕");
                Assert.Equal("关", ProbeDisplay.Describe());
                foreach (var (observed, described) in new[] { (2u, "变暗"), (1u, "开") })
                {
                    state = NewState();
                    state.Frames.Enqueue(new(1000, 720, new byte[1000 * 720 * 4]));
                    ProbeDisplay.Observe(observed);
                    Assert.Equal(described, ProbeDisplay.Describe());
                    Assert.True(CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 9, null).Pixels.Stable);
                    Assert.Equal(1, state.ScreenCopies.Count);
                }
                ProbeDisplay.Observe(7);
                Assert.Throws<InvalidOperationException>(ProbeDisplay.RequireOn);
            }
            finally { ProbeDisplay.Forget(); }
            Assert.Equal("未知", ProbeDisplay.Describe());
            Assert.Throws<InvalidOperationException>(ProbeDisplay.RequireOn);
        });
        Test("实屏取样：未声明的弹层挡住拍屏时失败，声明的弹层可拍", () =>
        {
            var dialog = new object();
            var menu = new object();
            var open = new[] { new ProbePopup(dialog, "AniBtScrapeDialog「AniBT 重新整理」") };
            var error = Assert.Catch<InvalidOperationException>(() => ProbeCaptureGuard.RequireOnlyPopups(open, new HashSet<object>()));
            Assert.Contains("AniBtScrapeDialog", error.Message);
            ProbeCaptureGuard.RequireOnlyPopups(open, new HashSet<object> { dialog });
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireOnlyPopups(
                [new ProbePopup(dialog, "AniBtScrapeDialog「AniBT 重新整理」"), new ProbePopup(menu, "MenuFlyout")],
                new HashSet<object> { dialog }));
        });
        Test("实屏拍屏守卫：岛尺寸和客户区不一致时失败", () =>
        {
            ProbeCaptureGuard.RequireIslandSize(1040, 800, 1040, 800);
            var error = Assert.Catch<InvalidOperationException>(() => ProbeCaptureGuard.RequireIslandSize(1040, 800, 1024, 792));
            Assert.Contains("客户区=1040x800", error.Message);
            Assert.Contains("岛=1024x792", error.Message);
        });
    }

    private static ProbeEvidenceState NewState()
    {
        var state = new ProbeEvidenceState();
        ProbeEvidenceNative.State = state;
        ProbeDisplay.Observe(1);
        return state;
    }
}
