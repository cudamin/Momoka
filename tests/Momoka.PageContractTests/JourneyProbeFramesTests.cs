using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class JourneyProbeFramesTests
{
    internal static void Register()
    {
        Test("旅程计时：同一单调钟串起进程准备、操作间隔和拆页，不随系统校时改变", () =>
        {
            var second = System.Diagnostics.Stopwatch.Frequency;
            var clock = new JourneyProbeClock(2 * second, 750);
            Assert.Equal(0d, clock.OffsetMs(2 * second));
            Assert.Equal(750d, clock.ProcessAgeMs(2 * second));
            Assert.Equal(250d, clock.OffsetMs(2 * second + second / 4));
            Assert.Equal(1000d, clock.ProcessAgeMs(2 * second + second / 4));
            Assert.Equal(3750d, clock.ProcessAgeMs(5 * second));
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.OffsetMs(2 * second - 1));
            foreach (var age in new[] { -1d, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentOutOfRangeException>(() => new JourneyProbeClock(second, age));
        });

        Test("启动计时：进程准备和首步等待只各算一次，未提交的帧不补造时间", () =>
        {
            var frames = new JourneyProbeFrames();
            var page = new object();
            Assert.True(frames.SinceLaunch(1200) == (null, null));
            frames.Rendering(5, page, true, false);
            frames.Rendered(8, page);
            Assert.True(frames.SinceLaunch(1200) == (1208d, null));
            frames.Rendering(122, page, true, true);
            frames.Rendered(128, page);
            Assert.True(frames.SinceLaunch(1200) == (1208d, 1328d));
            foreach (var age in new[] { -1d, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentOutOfRangeException>(() => frames.SinceLaunch(age));
        });
        Test("旅程计时：可操作先于封面到齐，静止页只需下帧确认，后续提交不会篡改终点", () =>
        {
            var frames = new JourneyProbeFrames();
            var page = new object();
            frames.Rendering(10, page, true, false);
            frames.Rendered(12, page);
            frames.Rendering(90, page, true, true);
            Assert.Equal(0d, frames.Full);
            frames.Rendering(99, page, true, true);
            frames.Rendered(6500, page);
            Assert.Equal(12d, frames.First);
            Assert.Equal("rendered", frames.FirstSignal);
            Assert.Equal(90d, frames.Candidate);
            Assert.Equal(99d, frames.Full);
            Assert.Equal("next-rendering", frames.FullSignal);
        });
        Test("旅程计时：从未提交、空目标及换页时的迟到提交都不能交卷", () =>
        {
            var frames = new JourneyProbeFrames();
            var page = new object();
            var other = new object();
            frames.Rendering(1, page, true, true);
            frames.Rendering(8, page, true, true);
            Assert.Equal(0d, frames.First);
            frames.Rendered(9, other);
            frames.Rendering(10, null, true, true);
            frames.Rendered(12, null);
            frames.Rendering(18, other, true, true);
            frames.Rendering(24, page, true, true);
            frames.Rendering(29, page, false, true);
            frames.Rendered(30, page);
            Assert.Equal(0d, frames.Full);
            Assert.Equal(0d, frames.First);
            frames.Rendering(35, page, true, true);
            frames.Rendered(36, page);
            Assert.Equal(35d, frames.Candidate);
            Assert.Equal(36d, frames.First);
            Assert.Equal(36d, frames.Full);
            Assert.Equal("rendered", frames.FullSignal);
        });
        Test("旅程计时：旧页面的提交不能给新页的连续两次绘制担保", () =>
        {
            var frames = new JourneyProbeFrames();
            var first = new object();
            var next = new object();
            frames.Rendering(2, first, false, false);
            frames.Rendered(3, first);
            frames.Rendering(10, next, true, true);
            frames.Rendering(16, next, true, true);
            Assert.True(frames.FirstSignal is null && frames.FullSignal is null);
            frames.Rendered(17, next);
            Assert.Equal(17d, frames.Full);
        });
        Test("旅程计时：绘制中途切换目标时新页必须有匹配提交", () =>
        {
            var frames = new JourneyProbeFrames();
            var next = new object();
            frames.Rendering(1, new object(), true, true);
            frames.Rendered(3, next);
            frames.Rendering(8, next, true, true);
            frames.Rendering(16, next, true, true);
            Assert.True(frames.FirstSignal is null && frames.FullSignal is null);
            frames.Rendered(17, next);
            Assert.Equal(17d, frames.Full);
        });
        Test("旅程计时：暂时可见后封面失效，保留首个可操作帧但不能认作全图落定", () =>
        {
            var frames = new JourneyProbeFrames();
            var page = new object();
            frames.Rendering(1, page, false, false);
            frames.Rendered(2, page);
            frames.Rendering(10, page, true, true);
            frames.Rendering(20, page, true, false);
            frames.Rendering(30, page, true, false);
            Assert.Equal(20d, frames.First);
            Assert.Equal("next-rendering", frames.FirstSignal);
            Assert.Equal(0d, frames.Full);
            Assert.True(frames.FullSignal is null);
        });
    }
}
