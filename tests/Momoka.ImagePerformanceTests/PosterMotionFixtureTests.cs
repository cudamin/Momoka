using Momoka.Shell;
using Momoka.Shell.Media;
using static Momoka.Tests.Program;

namespace Momoka.Tests;

internal static partial class AnimatedPngTests
{
    private const int PosterWidth = PosterMotionFixture.Width;
    private const int PosterHeight = PosterMotionFixture.Height;
    private const long PosterFrameBytes = 4L * PosterWidth * PosterHeight;
    private const long PosterBitmapBytes = 4 * PosterFrameBytes;
    private const long PosterCycleBytes = 7 * PosterFrameBytes;
    private const long PosterCompositionBytes = PosterCycleBytes + 4 * (54 + 4L * PosterWidth * (PosterHeight + 2) * 6);

    private static void RegisterPosterMotion()
    {
        Test("换档后两次同一残色也不得误认正确，独立对照只取播放键左侧无图标的区域", () =>
        {
            foreach (var (width, height, scale, x, y) in new[] { (158, 237, 1d, 65, 118), (197, 296, 1.25, 81, 148),
                (316, 474, 2, 130, 237) })
            {
                var raw = new byte[width * height * 4];
                uint Read() => PosterMotionFixture.ButtonTint(raw, width, height, scale);
                void Put(int left, int top, uint rgb)
                {
                    var i = (width * top + left) * 4;
                    for (var shift = 0; shift <= 16; shift += 8) raw[i++] = (byte)(rgb >> shift);
                }
                Put(width / 2, y, 0xffffff);
                for (var j = y - 4; j <= y + 4; j++)
                    for (var i = x - 4; i <= x + 4; i++) Put(i, j, 0x3a2230);
                Put(x, y, 0x000000);
                var control = Read();
                Assert.True(PosterMotionFixture.Matches(control, 0x3a2230));
                foreach (var stale in new uint[] { 0x1f3541, 0x40392f, 0x171b26 })
                {
                    for (var j = y - 4; j <= y + 4; j++)
                        for (var i = x - 4; i <= x + 4; i++) Put(i, j, stale);
                    Assert.Equal(stale, Read());
                    Assert.True(PosterMotionFixture.Matches(Read(), Read()));
                    Assert.False(PosterMotionFixture.Matches(control, Read()));
                }
            }
            foreach (var scale in new[] { 0d, double.NaN, 7d })
            {
                var rejected = false;
                try { PosterMotionFixture.ButtonTint(new byte[158 * 237 * 4], 158, 237, scale); }
                catch (ArgumentException) { rejected = true; }
                Assert.True(rejected);
            }
            return Task.CompletedTask;
        });

        Test("聚焦海报底图已静止仍要检查播放键内圈，不能把上一帧亚克力当作首图", () =>
        {
            var first = new byte[158 * 237 * 4];
            var sample = new byte[first.Length];
            var spot = (118 * 158 + 65) * 4;
            (int, int, int) Read() => PosterMotionFixture.ButtonDifference(first, sample, 158, 237, 1);
            Assert.Equal((1264, 0, 0), Read());
            sample[0] = sample[spot + 3] = 255;
            Assert.Equal((1264, 0, 0), Read());
            sample[spot] = 8;
            Assert.Equal((1264, 8, 0), Read());
            first[spot + 2] = 58;
            sample[spot + 2] = 31;
            Assert.Equal((1264, 27, 1), Read());
            sample[spot + 4] = 9;
            Assert.Equal((1264, 27, 2), Read());
            Assert.Equal(2, PosterMotionFixture.ButtonDifference(first, sample, 158, 237, 1.25).OverTolerance);
            foreach (var scale in new[] { double.NaN, -1, 0, .5, 100 })
            {
                var rejected = false;
                try { PosterMotionFixture.ButtonDifference(first, sample, 158, 237, scale); }
                catch (ArgumentException) { rejected = true; }
                Assert.True(rejected);
            }
            return Task.CompletedTask;
        });

        Test("聚焦海报取样分开记录失活、遮罩消失和帧色异常，无遮罩同色帧不得当作成功", () =>
        {
            var search = new PosterFocusSearch();
            search.Observe(false, -1, 5);
            search.Observe(true, -1, 5);
            search.Observe(false, -1, -1);
            search.Observe(true, 6, -1);
            search.Observe(true, 2, -1);
            Assert.Equal(2, search.Inactive);
            Assert.Equal(2, search.Unknown);
            Assert.True(search.Masked.SequenceEqual([0, 0, 1, 0, 0, 0]));
            Assert.True(search.Clear.SequenceEqual([0, 0, 0, 0, 0, 2]));
            Assert.Equal(-1, PosterMotionFixture.FocusedFrame(0x2198B5, 0x2198B5, 0xF6F4ED, 0x1E2432));
            search.Observe(true, 5, -1);
            Assert.Equal(1, search.Masked[5]);
            return Task.CompletedTask;
        });
        Test("聚焦海报切换后的取样等待向上取整，早醒要补等，迟到不再多等", () =>
        {
            Assert.Equal(2, PosterMotionFixture.Remaining(180, 178.9669));
            Assert.Equal(1, PosterMotionFixture.Remaining(180, 179.999));
            Assert.Equal(0, PosterMotionFixture.Remaining(480, 480));
            Assert.Equal(0, PosterMotionFixture.Remaining(960, 962.4));
            Assert.Equal(480, PosterMotionFixture.Remaining(960, 480.1));
            return Task.CompletedTask;
        });

        Test("横向裁填的内容宽于 157，祖先裁切后仍完整覆盖 157×236", () =>
        {
            Assert.True(PosterMotionFixture.Resized(1094, 157, 236, 157.33334350585938, 236, 37052, 1));
            Assert.False(PosterMotionFixture.Resized(1094, 157, 236, 157.33334350585938, 236, 37051, 1));
            Assert.False(PosterMotionFixture.Resized(1094, 157, 236, 157, 236, 37052, 1));
            return Task.CompletedTask;
        });
        Test("纵向裁填的内容高于 238，祖先裁切后仍完整覆盖 159×238", () =>
        {
            Assert.True(PosterMotionFixture.Resized(1106, 159, 238, 159, 238.5, 37842, 1));
            Assert.False(PosterMotionFixture.Resized(1106, 159, 238, 159, 238.5, 37843, 1));
            Assert.False(PosterMotionFixture.Resized(1106, 159, 238, 159, 238, 37842, 1));
            return Task.CompletedTask;
        });

        Test("海报改宽后同一页应分别在横向和纵向裁切，不能沿用原尺寸或漏掉可见部分", () =>
        {
            Assert.True(PosterMotionFixture.Resized(1106, 158.8, 237.6, 158.8, 238.2, 158.8 * 237.6, 1.25));
            Assert.False(PosterMotionFixture.Resized(1106, 158.8, 237.6, 158.8, 238.2, 158.8 * 237.6, 1));
            Assert.False(PosterMotionFixture.Resized(1094, 158, 237, 158, 237, 158 * 237, 1));
            Assert.False(PosterMotionFixture.Resized(1094, 159, 238, 159, 238.5, 159 * 238, 1));
            Assert.False(PosterMotionFixture.Resized(1106, 159, 238, 159, 238.5, 159 * 237, 1));
            Assert.False(PosterMotionFixture.Resized(1106, 159, 238, 159, 238.5, 159 * 239, 1));
            Assert.False(PosterMotionFixture.Resized(1106, 159, 239, 159.333333, 239, 159 * 239, 1));
            Assert.False(PosterMotionFixture.Resized(1100, 158, 237, 158, 237, 158 * 237, 1));
            Assert.False(PosterMotionFixture.Resized(1094, 157, double.NaN, 157.333333, 236, 157 * 236, 1));
            Assert.False(PosterMotionFixture.Resized(1094, 157, 236, 157.333333, 236, 157 * 236, double.NaN));
            return Task.CompletedTask;
        });

        Test("海报切换为静图后不得迟到清理或把即时故障记为成功", () =>
        {
            var still = new PosterMotionRead("a", "Static", null, 19, 18, 1, 0);
            Assert.True(still.AfterSwitch("a", still, still, false, false, true));
            Assert.False(still.AfterSwitch("a", still, still, false, true, true));
            Assert.False(still.AfterSwitch("a", still, still, false, false, false));
            foreach (var changed in new[] { still with { FirstPaintedAt = 2 }, still with { ReservedBytes = 1 },
                still with { DecodedFrames = 20 }, still with { FallbackReason = "FrameFailed" } })
            {
                Assert.False(still.AfterSwitch("a", changed, still, false, false, true));
                Assert.False(still.AfterSwitch("a", still, changed, false, false, true));
            }
            return Task.CompletedTask;
        });

        Test("聚焦海报用播放键两侧的实屏颜色识别帧，排除操作层缺失、偏移和串色", () =>
        {
            // 同一匿名图在 100% 主屏的六种底色和方向标记。播放键随底色变化，不把它当成帧号。
            uint[] focused = [0x5E2232, 0x154436, 0x203564, 0x67491B, 0x421E59, 0x154C5B];
            for (var i = 0; i < focused.Length; i++)
            {
                var color = focused[i];
                Assert.Equal(i, PosterMotionFixture.FocusedFrame(color, color, 0x757574, 0x141720));
                Assert.Equal(-1, PosterMotionFixture.FocusedFrame(color, color, 0x141720, 0x757574));
                Assert.Equal(-1, PosterMotionFixture.FocusedFrame(color, color, 0x141720, 0x141720));
                Assert.Equal(-1, PosterMotionFixture.FocusedFrame(color, focused[(i + 1) % 6], 0x757574, 0x141720));
            }
            Assert.Equal(-1, PosterMotionFixture.FocusedFrame(0xC23C5A, 0xC23C5A, 0xF6F4ED, 0x1E2432));
            Assert.Equal(-1, PosterMotionFixture.FocusedFrame(0, 0, 0x757574, 0x141720));
            return Task.CompletedTask;
        });

        Test("海报交接须延续实屏的中间帧，排除意外复位、倒退、跳过与过期取样", () =>
        {
            Assert.True(PosterMotionFixture.RetainedFrame(0));
            Assert.True(PosterMotionFixture.RetainedFrame(5));
            Assert.True(PosterMotionFixture.RetainedFrame(2, 2, 4.1));
            Assert.True(PosterMotionFixture.RetainedFrame(5, 4, 49.9));
            Assert.False(PosterMotionFixture.RetainedFrame(0, 2, 4.1));
            Assert.False(PosterMotionFixture.RetainedFrame(1, 2, 4.1));
            Assert.False(PosterMotionFixture.RetainedFrame(4, 2, 4.1));
            Assert.False(PosterMotionFixture.RetainedFrame(0, 0, 4.1));
            Assert.False(PosterMotionFixture.RetainedFrame(0, 5, 4.1));
            Assert.False(PosterMotionFixture.RetainedFrame(0, -1, 4.1));
            Assert.False(PosterMotionFixture.RetainedFrame(-1));
            Assert.False(PosterMotionFixture.RetainedFrame(6));
            Assert.False(PosterMotionFixture.RetainedFrame(2, 2, -1));
            Assert.False(PosterMotionFixture.RetainedFrame(2, 2, 50));
            Assert.False(PosterMotionFixture.RetainedFrame(2, 2, double.NaN));
            return Task.CompletedTask;
        });

        Test("合成实测须有独立启动回执、真实图层、相同原料和静止的位图工作量", () =>
        {
            var run = new PosterMotionRead("a", "Composition", null, 6, 7, 10, PosterCompositionBytes, 1)
                { Layer = true, Starts = 2, Stops = 1, LayerAt = 21, CompositionFrames = 3 };
            var end = run with { CompositionFrames = 123 };
            Assert.True(run.ComposedUntil(end, 30));
            Assert.False(run.ComposedUntil(run, 30));
            Assert.False(run.ComposedUntil(run with { CompositionFrames = 2 }, 30));
            Assert.False((run with { CompositionFrames = 0 }).ComposedUntil(end, 30));
            Assert.False(run.ValidUntil(run, true, 30));
            Assert.False(run.ComposedUntil(end, 20));
            foreach (var invalid in new[] { run with { Layer = false }, run with { FallbackReason = "failed" },
                run with { LayerFallback = "Budget" }, run with { Starts = 1 }, run with { Stops = 0 },
                run with { LayerAt = 0 }, run with { ReservedBytes = PosterCycleBytes }, run with { ReusedFrames = 2 },
                run with { DecodedFrames = 7 }, run with { ActualPath = "WriteableBitmap" } })
            {
                Assert.False(invalid.ComposedUntil(invalid with { CompositionFrames = 123 }, 30));
                Assert.False(run.ComposedUntil(invalid with { CompositionFrames = 123 }, 30));
            }
            return Task.CompletedTask;
        });
        Test("旧兼容值热切等待期间允许合成帧推进，图层、位图、预算和启动回执必须保持", () =>
        {
            const long bytes = PosterCompositionBytes;
            var immediate = new PosterMotionRead("a", "Composition", null, 6, 10, 10, bytes, 4)
                { Layer = true, Starts = 2, Stops = 1, LayerAt = 20, End = "Navigation", CompositionFrames = 53 };
            var before = immediate with { CompositionFrames = 55 };
            var after = immediate with { CompositionFrames = 59 };
            Assert.True(before.AfterCompositionSwitch("a", immediate, after, 30, true));
            Assert.False(before == immediate);
            Assert.False(before.AfterCompositionSwitch("b", immediate, after, 30, true));
            Assert.False(before.AfterCompositionSwitch("a", before, after, 30, true));
            Assert.False(before.AfterCompositionSwitch("a", immediate, before, 30, true));
            foreach (var changed in new[]
            {
                immediate with { Id = "b" }, immediate with { PaintedFrames = 11 }, immediate with { ReusedFrames = 5 },
                immediate with { ReservedBytes = bytes - 1 }, immediate with { Starts = 1, Stops = 0 },
                immediate with { LayerAt = 21 }, immediate with { Layer = false },
                immediate with { FallbackReason = "FrameFailed" }, immediate with { LayerFallback = "Start" }
            }) Assert.False(before.AfterCompositionSwitch("a", changed, after, 30, true));
            var loading = new PosterMotionRead("a", "Static", null, 0, 0, 0, 0);
            Assert.True(before.AfterCompositionSwitch("a", loading, after, 30, false));
            Assert.False(before.AfterCompositionSwitch("a", loading, after, 30, true));
            return Task.CompletedTask;
        });
        Test("合成回执仅允许合成帧数递增，换原料、重启、位图工作或预算变化均拒绝", () =>
        {
            const long bytes = PosterCompositionBytes;
            var start = new PosterMotionRead("a", "Composition", null, 6, 8, 10, bytes, 2)
                { Layer = true, Starts = 1, Stops = 0, LayerAt = 20, CompositionFrames = 3 };
            var end = start with { CompositionFrames = 4 };
            Assert.True(start.ComposedUntil(end, 20));
            foreach (var altered in new[]
            {
                end with { Id = "b" }, end with { FirstPaintedAt = 11 }, end with { LayerAt = 21 },
                end with { PaintedFrames = 9 }, end with { DecodedFrames = 7 }, end with { ReusedFrames = 3 },
                end with { ReservedBytes = bytes - 1 }, end with { ReservedBytes = bytes + 1 },
                end with { Starts = 2, Stops = 1 }, end with { End = "Navigation" },
                end with { LayerFallback = "Start" }, end with { FallbackReason = "FrameFailed" },
                end with { ActualPath = "WriteableBitmap" }, end with { Layer = false },
                end with { CompositionFrames = 3 }, end with { CompositionFrames = 0 }, end with { CompositionFrames = -1 }
            }) Assert.False(start.ComposedUntil(altered, 20));
            Assert.False((start with { LayerAt = 10 }).ComposedUntil(end with { LayerAt = 10 }, 20));
            Assert.False((start with { CompositionFrames = -1 }).ComposedUntil(end, 20));
            return Task.CompletedTask;
        });
        Test("GPU 偏好不改变同档 APNG 的连续绘制、同一位图或帧序", () =>
        {
            var still = new PosterMotionRead("a", "Static", null, 0, 0, 0, 0);
            var frame = new PosterMotionRead("a", "WriteableBitmap", null, 6, 6, 1, PosterBitmapBytes);
            var next = frame with { DecodedFrames = 8, PaintedFrames = 7 };
            var reused = frame with { ReusedFrames = 1, PaintedFrames = 7, ReservedBytes = PosterCycleBytes };
            var replay = reused with { ReusedFrames = 3, PaintedFrames = 8 };
            Assert.True(reused.ValidUntil(replay, true, 6));
            Assert.False(reused.ValidUntil(replay with { ReusedFrames = 1 }, true, 6));
            Assert.False(reused.ValidUntil(replay with { DecodedFrames = 5 }, true, 6));
            Assert.False(reused.ValidUntil(replay with { ReservedBytes = PosterBitmapBytes }, true, 6));
            Assert.False(reused.ValidUntil(replay with { ReusedFrames = -1 }, true, 6));
            Assert.True(frame.ValidUntil(next, true, 6));
            Assert.True(frame.ValidUntil(next with { DecodedFrames = 7 }, true, 6));
            Assert.True(frame.AfterSwitch("a", frame, next, true, false, false));
            Assert.True(frame.AfterSwitch("a", still, next, true, false, false));
            Assert.False(frame.AfterSwitch("a", frame, next, true, true, false));
            Assert.False(frame.AfterSwitch("a", frame, next, true, false, true));
            Assert.False(frame.AfterSwitch("b", frame, next, true, false, false));
            Assert.False(frame.AfterSwitch("a", frame with { ReservedBytes = 0 }, next, true, false, false));
            Assert.False(frame.AfterSwitch("a", frame with { FallbackReason = "FrameFailed" }, next, true, false, false));
            Assert.False(frame.AfterSwitch("a", frame with { FirstPaintedAt = 2 }, next, true, false, false));
            Assert.True(still.ValidUntil(still, false, 6));
            Assert.False(still.ValidUntil(still with { PaintedFrames = 1 }, false, 6));
            Assert.False(still.ValidUntil(still, true, 6));
            Assert.False(frame.ValidUntil(next, true, 0));
            foreach (var bad in new[] { next with { Id = "b" }, next with { FallbackReason = "FrameFailed" },
                next with { ActualPath = "unexpected" }, next with { DecodedFrames = 6 }, next with { DecodedFrames = 9 },
                next with { FirstPaintedAt = 2 }, next with { ReservedBytes = 0 }, frame, still })
                Assert.False(frame.ValidUntil(bad, true, 6));
            return Task.CompletedTask;
        });

        Test("原页面六帧匿名图真实 WIC 解码的色序、方向、时长与采屏反例", async () =>
        {
            var bytes = PosterMotionFixture.Create();
            var image = (await AnimatedPngFrames.OpenAsync(bytes))!;
            Assert.Equal((PosterWidth, PosterHeight, 6, 0U), (image.Width, image.Height, image.FrameCount, image.Plays));
            uint[] colors = [0xC23C5A, 0x218863, 0x3A65CA, 0xD89327, 0x8532B1, 0x2198B5];
            for (var i = 0; i < image.FrameCount; i++)
            {
                var frame = (await image.ReadFrameAsync(i))!;
                Assert.Equal(TimeSpan.FromMilliseconds(50), frame.Delay);
                Assert.Equal(colors[i], At(PosterWidth / 2, PosterHeight / 2));
                Assert.Equal(colors[i], At(0, PosterHeight / 2));
                Assert.Equal(colors[i], At(PosterWidth - 1, PosterHeight / 2));
                Assert.Equal(i, PosterMotionFixture.FrameIndex(At(PosterWidth / 2, PosterHeight / 2)));
                Assert.Equal(0xF6F4EDU, At(PosterWidth / 4, PosterHeight / 4));
                Assert.Equal(0x1E2432U, At(PosterWidth * 3 / 4, PosterHeight * 3 / 4));
                var screen = (byte[])frame.Pixels.Clone();
                Assert.False(PosterMotionFixture.Sample(screen, PosterWidth, PosterHeight).Valid);
                Array.Clear(screen, 0, 4);
                var sample = PosterMotionFixture.Sample(screen, PosterWidth, PosterHeight);
                Assert.True(sample.Valid);
                Assert.Equal(i, sample.Index);
                Assert.Equal(colors[i], sample.Rgb);
                foreach (var (x, y) in new[] { (PosterWidth / 2, PosterHeight / 2), ((int)Math.Round(.04 * (PosterWidth - 1)), PosterHeight / 2), ((int)Math.Round(.96 * (PosterWidth - 1)), PosterHeight / 2), (PosterWidth / 4, PosterHeight / 4), (PosterWidth * 3 / 4 - 1, PosterHeight * 3 / 4 - 1) })
                {
                    var invalid = (byte[])screen.Clone();
                    Array.Clear(invalid, (PosterWidth * y + x) * 4, 4);
                    Assert.False(PosterMotionFixture.Sample(invalid, PosterWidth, PosterHeight).Valid);
                }
                Assert.True(await Failure(Task.Run(() => PosterMotionFixture.Sample(screen, PosterWidth - 1, PosterHeight))) is ArgumentException);
                uint At(int x, int y)
                {
                    var start = (PosterWidth * y + x) * 4;
                    var p = frame.Pixels;
                    Assert.Equal(byte.MaxValue, p[start + 3]);
                    return (uint)(p[start] | (p[start + 1] << 8) | (p[start + 2] << 16));
                }
            }
            Assert.Equal(-1, PosterMotionFixture.FrameIndex(0));
            Assert.Equal(-1, PosterMotionFixture.FrameIndex(0xFFFFFF));
            Assert.True(PosterMotionFixture.Matches(0xF6F4ED, 0xEEF4F5));
            Assert.False(PosterMotionFixture.Matches(0xF6F4ED, 0xEDF4F5));
            int[] full = [2, 2, 3, 4, 5, 0, 1, 2, 3, 4, 5, 0, 1, 2, 2];
            Assert.True(PosterMotionFixture.Ordered(full, true));
            Assert.False(PosterMotionFixture.Ordered(full, false));
            Assert.False(PosterMotionFixture.Ordered(full[..9], true));
            Assert.False(PosterMotionFixture.Ordered([.. full, -1], true));
            Assert.False(PosterMotionFixture.Ordered([.. full, 4], true));
            Assert.False(PosterMotionFixture.Ordered([.. full, 1], true));
            Assert.False(PosterMotionFixture.Ordered([3, 3, 3], false));
            Assert.False(PosterMotionFixture.Ordered([], false));
            Assert.True(PosterMotionFixture.Ordered([0, 0, 0], false));
            Assert.False(PosterMotionFixture.Ordered([0, 0, 0], true));
        });
    }
}
