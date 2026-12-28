using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MotionProbeEvidenceTests
{
    public static void Register()
    {
        MotionScreenSamplerTests.Register();
        MotionScreenCaptureTests.Register();
        Test("静音采屏用同一裁切的真实首尾作参照，拒绝单色跳变、缺帧和错尺寸", () =>
        {
            var sound = new byte[16 * 4];
            var mute = new byte[sound.Length];
            var middle = new byte[sound.Length];
            var noise = new byte[sound.Length];
            for (var index = 0; index < sound.Length; index++)
            {
                if (index % 4 == 3) { sound[index] = 255; continue; }
                sound[index] = (byte)(index < 32 ? 200 : 0);
                mute[index] = (byte)(200 - sound[index]);
                middle[index] = 100;
            }
            var before = MotionProbeEvidence.VolumeFrame(sound, mute, sound);
            var half = MotionProbeEvidence.VolumeFrame(sound, mute, middle);
            var after = MotionProbeEvidence.VolumeFrame(sound, mute, mute);
            Assert.True(before.Near(false) && !before.Near(true) && !before.Intermediate);
            Assert.True(half.Intermediate && half.Fraction == .5 && half.Residual == 0 && !half.Near(true) && !half.Near(false));
            Assert.True(after.Near(true) && !after.Near(false) && !after.Intermediate);
            Assert.False(MotionProbeEvidence.VolumeFrame(sound, mute, noise).Intermediate);
            Array.Fill(noise, (byte)255);
            Assert.False(MotionProbeEvidence.VolumeFrame(sound, mute, noise).Intermediate);
            Assert.Throws<InvalidOperationException>(() => MotionProbeEvidence.VolumeFrame(sound, sound, mute));
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.VolumeFrame(sound, mute, []));
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.VolumeFrame([1], [2], [3]));
        });
        Test("静音实屏拒绝单边淡出、纯色背景与只有一种方向的端点", () =>
        {
            static byte[] Glyph(int first, int second, int shared = 200)
            {
                var pixels = new byte[32 * 4];
                for (var i = 0; i < pixels.Length; i++)
                {
                    var value = (i / 32) switch { 1 => first, 2 => second, 3 => shared, _ => 0 };
                    pixels[i] = (byte)(i % 4 == 3 ? i : 10 * (i % 4) + value);
                }
                return pixels;
            }
            var sound = Glyph(200, 0);
            var mute = Glyph(0, 200);
            VolumeScreenReading Read(byte[] pixels) => MotionProbeEvidence.VolumeFrame(sound, mute, pixels);
            Assert.True(Read(sound).Intact && Read(mute).Intact && Read(Glyph(100, 100)).Mixed);
            var fade = Read(Glyph(160, 0));
            Assert.True(fade.Intermediate && !fade.Mixed);
            Assert.False(Read(Glyph(0, 160)).Mixed);
            Assert.False(Read(Glyph(0, 0, 0)).Intact);
            Assert.False(Read(Glyph(40, 40)).Intact);
            Assert.False(Read(Glyph(150, 50)).CanTurn(true));
            Assert.True(Read(Glyph(140, 60)).CanTurn(true));
            Assert.True(Read(Glyph(150, 50)).CanTurn(false));
            Assert.Throws<InvalidOperationException>(() => MotionProbeEvidence.VolumeFrame(sound, Glyph(0, 0), mute));
        });
        Test("静音回程只认请求前与回报后的独立图片，拒绝峰前、跨请求、过近、空白及贴端点", () =>
        {
            static VolumeScreenReading At(double p) => new(p, 0, p, 1 - p, 1 - p, p, 200);
            static bool Has(params (long At, long End, VolumeScreenReading Shape)[] frames) =>
                MotionProbeEvidence.HasVolumeReturn(frames, 18, 20);
            Assert.True(Has((10, 17, At(.352)), (23, 29, At(.491)), (30, 35, At(.299)), (42, 47, At(.053))));
            Assert.False(Has((10, 17, At(.352)), (23, 29, At(.491)), (42, 47, At(.048))));
            Assert.False(Has((10, 17, At(.352)), (19, 24, At(.2)), (25, 30, At(0))));
            Assert.False(Has((10, 17, At(.352)), (23, 29, At(.4)), (30, 35, At(.491)), (42, 47, At(0))));
            Assert.False(Has((10, 17, At(.352)), (23, 29, At(.491)), (30, 35, At(.48))));
            Assert.False(Has((10, 17, At(.352)), (23, 29, At(.965)), (30, 35, At(.299))));
            Assert.False(Has((10, 17, At(.352)), (23, 29, At(.491)), (30, 35, At(.299)), (42, 47, default)));
            Assert.False(Has((17, 24, At(.352)), (25, 30, At(.25))));
            Assert.False(Has());
        });
        Test("静音旧保存值双向负对照拒绝未切换、换驱动、帧数清零、提前落定和停滞", () =>
        {
            foreach (var saved in new[] { false, true })
            {
                var control = new VolumePreferenceControl(saved, !saved, true, true, 4, 4, 0, 0);
                bool Runs(VolumePreferenceControl value) => value.Continued(saved, "Rendering", 7);
                Assert.True(Runs(control));
                Assert.False(Runs(control with { Before = !saved }));
                Assert.False(Runs(control with { After = saved }));
                Assert.False(Runs(control with { SameDriver = false }));
                Assert.False(Runs(control with { SameLevel = false }));
                Assert.False(Runs(control with { BeforeCount = 0, AfterCount = 0 }));
                Assert.False(Runs(control with { AfterCount = 0 }));
                Assert.False(Runs(control with { AfterCount = 5 }));
                Assert.False(Runs(control with { BeforeSettledAt = 1 }));
                Assert.False(Runs(control with { AfterSettledAt = 2 }));
                Assert.False(control.Continued(saved, "Rendering", 4));
                Assert.False(control.Continued(saved, "Storyboard", 0));
                var reduced = control with { BeforeCount = 0, AfterCount = 0 };
                Assert.True(reduced.Continued(saved, "Storyboard", 0));
                Assert.False(reduced.Continued(saved, "Storyboard", 1));
                Assert.False(reduced.Continued(saved, "Composition", 0));
                Assert.False(reduced.Continued(saved, "Static", 0));
            }
        });
        Test("静音计时拒绝回退、并跑、漏驱动、旧时钟及颠倒的命令回执", () =>
        {
            Assert.False(MotionProbeEvidence.VolumeRunMatches("Composition", "Composition", null, 0, true,
                100, 110, 120, 130, 180, 190));
            foreach (var path in new[] { "Rendering", "Storyboard", "Static" })
            {
                var count = path == "Rendering" ? 5 : 0;
                var running = path != "Static";
                bool Accept(string actual, int frames, string? fallback = null, long command = 110, long end = 180) =>
                    MotionProbeEvidence.VolumeRunMatches(path, actual, fallback, frames, running, 100, command, 120, 130, end, 190);
                Assert.True(Accept(path, count));
                Assert.False(Accept("Composition", 0));
                Assert.False(Accept(path, count, "init-failed"));
                Assert.False(Accept(running ? "Static" : "Composition", count));
                Assert.False(Accept(path, count == 0 ? 1 : 0));
                Assert.False(Accept(path, count, command: 121));
                Assert.False(Accept(path, count, end: 119));
                Assert.False(Accept(path, count, end: 191));
                Assert.Equal(!running, Accept(path, count, end: 125));
            }
        });
        Test("单集进度条只认控件范围内比空闲帧新增的连续前景，拒绝残留静态模板", () =>
        {
            const int width = 66, height = 5;
            var idle = new byte[width * height * 4];
            var busy = new byte[idle.Length];
            var area = new MotionMarkerRegion(1, 1, 64, 3);
            bool Visible(bool still = false, double scale = 1) => MotionProbeEvidence.ProgressInk(
                idle, busy, width, height, area, scale, still, 33, 155, 239).Visible;
            static void Paint(byte[] image, int row, int left, int count, byte alpha = 255, byte blue = 239)
            {
                for (var x = left; x < left + count; x++)
                {
                    var i = (row * width + x) * 4;
                    image[i] = blue;
                    image[i + 1] = 155;
                    image[i + 2] = 33;
                    image[i + 3] = alpha;
                }
            }
            Assert.False(Visible());
            Paint(busy, 0, 0, width);
            Paint(busy, 1, 1, 64, alpha: 0);
            Paint(busy, 2, 1, 64, blue: 70);
            Paint(busy, 3, 1, 64);
            Paint(idle, 3, 1, 64, blue: 237);
            Assert.False(Visible());
            foreach (var x in new[] { 23, 31, 39 }) Paint(busy, 1, x, 4);
            Assert.True(Visible(still: true));
            Assert.False(Visible());
            Assert.False(Visible(still: true, scale: 2));
            Paint(busy, 1, 23, 20);
            Assert.True(Visible());
            Assert.False(Visible(still: true));
            Array.Clear(busy);
            foreach (var x in new[] { 13, 29, 45 }) Paint(busy, 2, x, 8);
            Assert.True(Visible(still: true, scale: 2));
            Assert.False(Visible(scale: 2));
            Array.Clear(busy);
            foreach (var x in new[] { 22, 32, 42 }) Paint(busy, 2, x, 2);
            Assert.True(Visible(still: true, scale: 1.25));
            Assert.False(Visible(scale: 1.25));
            Paint(busy, 1, 1, 16);
            Assert.False(Visible(still: true, scale: 1.25));
            Assert.False(Visible(scale: 1.25));
            Array.Clear(busy);
            Paint(busy, 2, 0, 8);
            Assert.False(Visible());
            Paint(busy, 2, 8, 1);
            Assert.True(Visible());
            Assert.Throws<ArgumentException>(() => Visible(scale: double.NaN));
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.ProgressInk(idle, [], width, height, area, 1, false, 0, 0, 0));
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.ProgressInk(idle, busy, width, height,
                area with { Right = width }, 1, false, 0, 0, 0));
        });
        Test("设置卡片首图不能只等第二次读到标记，需连续两次稳定且一致", () =>
        {
            var missing = new MotionMarkerFrame(1.3026, false, true, 1100, 760, -1, -1, 0, 0);
            var ready = new MotionMarkerFrame(10, false, true, 253, 536, 322, 552, 646, 201.4);
            Assert.False(MotionProbeEvidence.HasMarkerPair([]));
            Assert.False(MotionProbeEvidence.HasMarkerPair([ready]));
            Assert.False(MotionProbeEvidence.HasMarkerPair([missing, ready]));
            Assert.False(MotionProbeEvidence.HasMarkerPair([ready, missing]));
            Assert.False(MotionProbeEvidence.HasMarkerPair([ready, ready with { AtMs = 8 }]));
            Assert.False(MotionProbeEvidence.HasMarkerPair([ready, ready with { AtMs = 20, Top = 538 }]));
            Assert.False(MotionProbeEvidence.HasMarkerPair([ready, ready with { AtMs = 20, Stable = false }]));
            Assert.True(MotionProbeEvidence.HasMarkerPair([missing, ready, ready with { AtMs = 20 }]));
        });
        Test("待播删除抓取标记的完整移动范围，越界与未就位时拒绝采样", () =>
        {
            var first = new MotionMarkerFrame(0, false, true, 521, 362, 671, 374, 507, 198);
            Assert.Equal(new MotionMarkerRegion(509, 310, 683, 386), MotionProbeEvidence.RepositionArea(first, 40, 1280, 900));
            foreach (var distance in new[] { 0, 370, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentException>(() => MotionProbeEvidence.RepositionArea(first, distance, 1280, 900));
            foreach (var bad in new[] { first with { Stable = false }, first with { Pixels = 0 }, first with { Right = 1280 }, first with { Bottom = 900 } })
                Assert.Throws<ArgumentException>(() => MotionProbeEvidence.RepositionArea(bad, 40, 1280, 900));
        });
        Test("静音同步只认同一提交帧里的双中间值，拒绝起点、终点、越界和不同步", () =>
        {
            Assert.True(MotionProbeEvidence.MutePairInFlight(0.33, 0.36));
            Assert.True(MotionProbeEvidence.MutePairInFlight(0.7, 0.4));
            foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, -0.01, 0, 1, 1.01 })
            {
                Assert.False(MotionProbeEvidence.MutePairInFlight(invalid, 0.2));
                Assert.False(MotionProbeEvidence.MutePairInFlight(0.8, invalid));
            }
            Assert.False(MotionProbeEvidence.MutePairInFlight(0, 0));
            Assert.False(MotionProbeEvidence.MutePairInFlight(1, 1));
            Assert.False(MotionProbeEvidence.MutePairInFlight(0.15, 0.66));
            Assert.False(MotionProbeEvidence.MutePairInFlight(0.86, 0.14));
        });
        Test("动效裁切判据：与同帧整客户区读数一致，含屏幕负坐标和区域外噪声", () =>
        {
            var full = new byte[10 * 8 * 4];
            var crop = new byte[5 * 5 * 4];
            var bounds = MotionCaptureBounds.Create(-1200, -100, 10, 8, new(3, 2, 7, 6));
            full[1] = 255;
            for (var y = 3; y <= 4; y++)
                for (var x = 4; x <= 6; x++)
                {
                    full[(y * 10 + x) * 4 + 1] = 240;
                    crop[((y - 2) * 5 + x - 3) * 4 + 1] = 240;
                }
            var whole = MotionProbeEvidence.Read(full, 10, 8, true, 30, true, bounds.Area);
            var cropped = MotionProbeEvidence.ReadCrop(crop, 5, 5, true, 30, true, bounds);
            Assert.Equal(whole, cropped);
            Assert.Equal(-1197, bounds.ScreenLeft);
            Assert.Equal(-98, bounds.ScreenTop);
            Assert.Equal(6, cropped.Pixels);
            Assert.False(MotionProbeEvidence.SamePresentation(cropped with { Top = cropped.Top + 2 }, cropped));
            Assert.True(MotionProbeEvidence.SamePresentation(cropped with { Top = cropped.Top + 1 }, cropped));
        });
        Test("动效裁切判据：端点为实际单像素，空帧保留全客户区哨兵，错裁切尺寸拒绝", () =>
        {
            var bounds = MotionCaptureBounds.Create(0, 0, 10, 8, new(9, 7, 9, 7));
            var pixels = new byte[] { 0, 255, 0, 255 };
            var read = MotionProbeEvidence.ReadCrop(pixels, 1, 1, true, 10, false, bounds);
            Assert.Equal(9, read.Left);
            Assert.Equal(7, read.Top);
            Assert.Equal(9, read.Right);
            Assert.Equal(7, read.Bottom);
            pixels[1] = 0;
            var empty = MotionProbeEvidence.ReadCrop(pixels, 1, 1, true, 11, false, bounds);
            Assert.False(empty.Visible);
            Assert.Equal(10, empty.Left);
            Assert.Equal(8, empty.Top);
            Assert.Equal(-1, empty.Right);
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.ReadCrop(pixels, 2, 1, true, 10, false, bounds));
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.ReadCrop(pixels, 1, 2, true, 10, false, bounds));
        });
        Test("动效候选路由：全部成功按原顺序执行且通过", () =>
        {
            var attempted = new List<string>();
            MotionProbeEvidence.RunRoutesAsync(["video-library", "music-library"], route =>
            {
                attempted.Add(route);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
            Assert.Equal("video-library,music-library", string.Join(",", attempted));
        });
        Test("动效候选路由：首路失败保留原因、执行音乐并整体拒绝", () =>
        {
            var attempted = new List<string>();
            var preserved = new List<string>();
            var error = Assert.Catch<InvalidOperationException>(() => MotionProbeEvidence.RunRoutesAsync(
                ["video-library", "music-library"], route =>
                {
                    attempted.Add(route);
                    try
                    {
                        if (route == "video-library") throw new InvalidOperationException("history-transition-mismatch");
                        return Task.CompletedTask;
                    }
                    finally { preserved.Add(route); }
                }).GetAwaiter().GetResult());
            Assert.Equal("video-library,music-library", string.Join(",", attempted));
            Assert.Equal("video-library,music-library", string.Join(",", preserved));
            Assert.Contains("video-library：InvalidOperationException：history-transition-mismatch", error.Message);
        });
        Test("动效候选路由：两路异步失败均保留类型、原因和路由", () =>
        {
            var attempted = new List<string>();
            var error = Assert.Catch<InvalidOperationException>(() => MotionProbeEvidence.RunRoutesAsync(
                ["video-library", "music-library"], route =>
                {
                    attempted.Add(route);
                    return Task.FromException(route == "video-library"
                        ? new TimeoutException("no-rendered-frame") : new IOException("evidence-write-failed"));
                }).GetAwaiter().GetResult());
            Assert.Equal("video-library,music-library", string.Join(",", attempted));
            Assert.Contains("video-library：TimeoutException：no-rendered-frame", error.Message);
            Assert.Contains("music-library：IOException：evidence-write-failed", error.Message);
        });
        Test("动效候选路由：第一路在等待时不会启动第二路", () =>
        {
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempted = new List<string>();
            var second = false;
            var run = MotionProbeEvidence.RunRoutesAsync(["video-library", "music-library"], route =>
            {
                attempted.Add(route);
                if (route == "video-library") return first.Task;
                second = true;
                return Task.CompletedTask;
            });
            Assert.False(run.IsCompleted);
            Assert.False(second);
            Assert.Equal("video-library", string.Join(",", attempted));
            first.SetResult();
            run.GetAwaiter().GetResult();
            Assert.True(second);
            Assert.Equal("video-library,music-library", string.Join(",", attempted));
        });
        Test("动效实际像素：BGRA绿色标记位置、颜色与尺寸严格读取", () =>
        {
            var pixels = new byte[8 * 8 * 4];
            for (var y = 2; y < 5; y++)
                for (var x = 1; x < 4; x++) pixels[(y * 8 + x) * 4 + 1] = 240;
            var frame = MotionProbeEvidence.Read(pixels, 8, 8, true, 10, false);
            Assert.Equal(9, frame.Pixels);
            Assert.Equal(1, frame.Left);
            Assert.Equal(2, frame.Top);
            Assert.Equal(3, frame.Right);
            Assert.Equal(4, frame.Bottom);
            Assert.Equal(240d, frame.Green);
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.Read(pixels, 9, 8, true, 10, false));
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.Read(pixels, 8, 8, true, -1, false));
        });
        Test("动效实际像素：黑帧与错通道不冒充可见标记", () =>
        {
            var pixels = new byte[4];
            pixels[0] = 255;
            Assert.False(MotionProbeEvidence.Read(pixels, 1, 1, true, 0, false).Visible);
            pixels[0] = pixels[1] = pixels[2] = 255;
            Assert.False(MotionProbeEvidence.Read(pixels, 1, 1, true, 0, false).Visible);
        });
        Test("动效实际像素：区域外绿色噪声不得污染页面标记", () =>
        {
            var pixels = new byte[8 * 8 * 4];
            pixels[(2 * 8 + 2) * 4 + 1] = 255;
            pixels[(6 * 8 + 6) * 4 + 1] = 255;
            var read = MotionProbeEvidence.Read(pixels, 8, 8, true, 0, false, new(1, 1, 3, 3));
            Assert.Equal(1, read.Pixels);
            Assert.Equal(2, read.Left);
            Assert.Equal(2, read.Top);
            Assert.Throws<ArgumentException>(() => MotionProbeEvidence.Read(pixels, 8, 8, true, 0, false, new(-1, 1, 3, 3)));
        });
        Test("动效候选：捕到中段后关闭仍移动，保留现有方案", () =>
        {
            var decision = Decide([F(0, 20), F(16, 16, true), F(32, 12, true), F(48, 10, true), F(800)]);
            Assert.Equal("retained", decision.Outcome);
            Assert.Equal("in-flight-transition-did-not-settle-on-next-presented-frames", decision.Reason);
            Assert.False(decision.DisableSettled);
        });
        Test("动效候选：完整中段、关闭和历史读数也只批准候选", () =>
        {
            var decision = Decide([F(0, 20), F(16, 10, true), F(32, 10, true), F(48, 10, true), F(800)]);
            Assert.Equal("candidate-only", decision.Outcome);
            Assert.True(decision.NativeIntermediate && decision.DisableSettled && decision.HistorySettled);
            Assert.True(decision.Reason.Contains("system-change-still-required", StringComparison.Ordinal));
        });
        Test("动效候选：未捕中段、关闭前无动画和帧不稳都不算迁移通过", () =>
        {
            var baseline = new[] { F(0), F(16), F(32), F(800) };
            var disabled = new[] { F(0, 20), F(16, 10, true), F(32, 10, true), F(48, 10, true), F(800) };
            Assert.Equal("inconclusive", MotionProbeEvidence.Evaluate(baseline, baseline, disabled, baseline).Outcome);
            Assert.Equal("inconclusive", MotionProbeEvidence.Evaluate(baseline, [F(0, 20), F(16), F(800)],
                [F(0), F(16, 10, true), F(32, 10, true), F(48, 10, true)], baseline).Outcome);
            Assert.Equal("inconclusive", MotionProbeEvidence.Evaluate([F(0) with { Stable = false }, F(16), F(800)],
                baseline, disabled, baseline).Outcome);
        });
        Test("动效候选：历史开关关闭后仍重播的像素必须保留", () =>
        {
            var baseline = new[] { F(0), F(16), F(32), F(800) };
            var decision = MotionProbeEvidence.Evaluate(baseline, [F(0, 20), F(16), F(800)],
                [F(0, 20), F(16, 10, true), F(32, 10, true), F(48, 10, true), F(800)],
                [F(0, 20), F(16, 18), F(32), F(800)]);
            Assert.Equal("retained", decision.Outcome);
            Assert.False(decision.HistorySettled);
        });
        Test("动效候选：无下一帧证据、乱序时间与首内容延迟不会放行", () =>
        {
            var baseline = new[] { F(0), F(16), F(32), F(800) };
            Assert.Equal("inconclusive", MotionProbeEvidence.Evaluate([F(16), F(0), F(800)], baseline, baseline, baseline).Outcome);
            var decision = MotionProbeEvidence.Evaluate(baseline, [F(0, 20) with { Pixels = 0 }, F(100, 20), F(800)],
                [F(0, 20), F(16, 10, true), F(32, 10, true), F(48, 10, true), F(800)], baseline);
            Assert.Equal("retained", decision.Outcome);
            Assert.False(decision.FirstContentComparable);
            Assert.Equal("retained", Decide([F(0, 20), F(16, 10, true), F(800)]).Outcome);
        });
        Test("动效候选：原生和历史最终帧仍错误不能只凭可见通过", () =>
        {
            var baseline = new[] { F(0), F(16), F(32), F(800) };
            Assert.Equal("candidate-final-presentation-differs-from-control", MotionProbeEvidence.Evaluate(baseline,
                [F(0, 20), F(16, 16), F(800, 14)], baseline, baseline).Reason);
            Assert.Equal("candidate-final-presentation-differs-from-control", MotionProbeEvidence.Evaluate(baseline,
                [F(0, 20), F(16), F(800)], baseline, [F(0), F(16), F(800, 14)]).Reason);
        });
        Test("动效候选：首轮完整实帧拒绝中途关闭后仍在移动，缺历史另报证据不足", () =>
        {
            // PID36764首轮匿名video-library三个JSON的完整实帧；没有伪造该轮失败前未采到的历史。
            var baseline = FirstNativeRun.Baseline;
            var native = FirstNativeRun.Entrance;
            var disabled = FirstNativeRun.Disabled;
            var after = disabled.Where(frame => frame.AfterDisable).Take(3).ToArray();
            Assert.Equal(105, after[0].Top);
            Assert.Equal(103, after[1].Top);
            Assert.Equal(102, after[2].Top);
            Assert.True(native.Any(frame => frame.Visible && !MotionProbeEvidence.SamePresentation(frame, baseline[^1])));
            Assert.False(after.All(frame => MotionProbeEvidence.SamePresentation(frame, baseline[^1])));
            // 单独校验已观察到的中断拒绝条件，受控历史只验证判定路径，不作为首轮历史实测。
            var controlledHistory = new[] { baseline[^1] with { AtMs = 0 }, baseline[^1] with { AtMs = 16 }, baseline[^1] with { AtMs = 800 } };
            var decision = MotionProbeEvidence.Evaluate(baseline, native, disabled, controlledHistory);
            Assert.Equal("retained", decision.Outcome);
            Assert.Equal("in-flight-transition-did-not-settle-on-next-presented-frames", decision.Reason);
            Assert.False(decision.DisableSettled);
            Assert.False(decision.FirstContentComparable);
            Assert.Equal("inconclusive", MotionProbeEvidence.Evaluate(baseline, native, disabled, []).Outcome);
        });
    }

    private static MotionMarkerFrame F(double at, int y = 10, bool disabled = false) =>
        new(at, disabled, true, 10, y, 29, y + 9, 200, 255);

    private static MotionCandidateDecision Decide(IReadOnlyList<MotionMarkerFrame> disabled) =>
        MotionProbeEvidence.Evaluate([F(0), F(16), F(32), F(800)], [F(0, 20), F(16, 16), F(800)],
            disabled, [F(0), F(16), F(32), F(800)]);

    private static class FirstNativeRun
    {
        internal static readonly MotionMarkerFrame[] Baseline =
        [
            new(77.8313, false, true, 1000, 720, -1, -1, 0, 0),
            new(313.0992, false, true, 80, 100, 175, 127, 2688, 255),
            new(337.5539, false, true, 80, 100, 175, 127, 2688, 255),
            new(350.7101, false, true, 80, 100, 175, 127, 2688, 255),
            new(379.7494, false, true, 80, 100, 175, 127, 2688, 255),
            new(394.9298, false, true, 80, 100, 175, 127, 2688, 255),
            new(617.2851, false, true, 80, 100, 175, 127, 2688, 255),
            new(634.8926, false, true, 80, 100, 175, 127, 2688, 255),
            new(648.6757, false, true, 80, 100, 175, 127, 2688, 255),
            new(667.6737, false, true, 80, 100, 175, 127, 2688, 255),
            new(688.6419, false, true, 80, 100, 175, 127, 2688, 255),
            new(887.6448, false, true, 80, 100, 175, 127, 2688, 255)
        ];
        internal static readonly MotionMarkerFrame[] Entrance =
        [
            new(116.0327, false, true, 1000, 720, -1, -1, 0, 0),
            new(131.5708, false, true, 1000, 720, -1, -1, 0, 0),
            new(150.1265, false, true, 1000, 720, -1, -1, 0, 0),
            new(170.5464, false, true, 1000, 720, -1, -1, 0, 0),
            new(394.8429, false, true, 1000, 720, -1, -1, 0, 0),
            new(414.6965, false, true, 80, 105, 175, 133, 2784, 247.31034482758622),
            new(429.6323, false, true, 80, 104, 175, 131, 2688, 254.89285714285714),
            new(447.5566, false, true, 80, 102, 175, 130, 2784, 247.31034482758622),
            new(469.6017, false, true, 80, 101, 175, 129, 2784, 247.29238505747125),
            new(669.0848, false, true, 80, 101, 175, 128, 2688, 253.46428571428572),
            new(683.8604, false, true, 80, 100, 175, 127, 2688, 255),
            new(705.1925, false, true, 80, 100, 175, 127, 2688, 255),
            new(732.4137, false, true, 80, 100, 175, 127, 2688, 255),
            new(760.8855, false, true, 80, 100, 175, 127, 2688, 255),
            new(958.7118, false, true, 80, 100, 175, 127, 2688, 255)
        ];
        internal static readonly MotionMarkerFrame[] Disabled =
        [
            new(93.7328, false, true, 1000, 720, -1, -1, 0, 0),
            new(108.2943, false, true, 1000, 720, -1, -1, 0, 0),
            new(128.8943, false, true, 1000, 720, -1, -1, 0, 0),
            new(149.2478, false, true, 1000, 720, -1, -1, 0, 0),
            new(357.2615, false, true, 1000, 720, -1, -1, 0, 0),
            new(371.8814, false, true, 80, 108, 175, 135, 2688, 253.64285714285714),
            new(392.201, true, true, 80, 105, 175, 133, 2784, 247.31034482758622),
            new(413.8563, true, true, 80, 103, 175, 131, 2784, 247.31034482758622),
            new(434.0709, true, true, 80, 102, 175, 129, 2688, 254.14285714285714),
            new(631.8206, true, true, 80, 101, 175, 128, 2688, 253.21428571428572),
            new(642.8915, true, true, 80, 100, 175, 127, 2688, 255),
            new(663.1243, true, true, 80, 100, 175, 127, 2688, 255),
            new(682.9631, true, true, 80, 100, 175, 127, 2688, 255),
            new(704.6653, true, true, 80, 100, 175, 127, 2688, 255),
            new(886.6241, true, true, 80, 100, 175, 127, 2688, 255)
        ];
    }
}
