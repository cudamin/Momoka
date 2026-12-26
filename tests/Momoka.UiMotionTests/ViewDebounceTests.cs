using Microsoft.UI.Dispatching;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ViewDebounceTests
{
    private sealed class Clock(long frequency = 1000) : TimeProvider
    {
        internal long Now { get; set; }
        public override long TimestampFrequency => frequency;
        public override long GetTimestamp() => Now;
    }

    internal static void Register()
    {
        Test("防抖余量小于一毫秒，仍只投递一次非零等待", () =>
        {
            var queue = new DispatcherQueue();
            var calls = 0;
            var clock = new Clock(1_000_000);
            var delay = new ViewDebounce(queue, TimeSpan.FromMilliseconds(167), () => calls++, clock);
            delay.Restart();
            clock.Now = 166_950;
            var timer = queue.LastTimer!;
            timer.Fire();
            Assert.Equal(0, calls);
            Assert.Equal(TimeSpan.FromMilliseconds(1), timer.Interval);
            clock.Now += 1000;
            timer.Fire();
            Assert.Equal(1, calls);
            Assert.False(timer.IsRunning);
        });

        foreach (var ms in new[] { 120, 167, 180, 250, 350 })
            Test($"视图防抖 {ms}ms 连续拖动共用一颗表，离页和完成彻底退订", () =>
            {
                var queue = new DispatcherQueue();
                var calls = 0;
                var clock = new Clock();
                var delay = new ViewDebounce(queue, TimeSpan.FromMilliseconds(ms), () => calls++, clock);
                Assert.True(queue.LastTimer is null);
                delay.Restart();
                var first = queue.LastTimer!;
                var late = first.Stale();
                for (var i = 0; i < 100; i++) delay.Restart();
                Assert.True(first == queue.LastTimer && first.IsRunning && !first.IsRepeating);
                Assert.Equal(1, first.Handlers);
                Assert.Equal(TimeSpan.FromMilliseconds(ms), first.Interval);
                delay.Stop();
                delay.Stop();
                Assert.Equal(0, first.Handlers);
                Assert.False(first.IsRunning);
                delay.Restart();
                var next = queue.LastTimer!;
                late();
                Assert.True(next != first && next.IsRunning);
                Assert.Equal(0, calls);
                var stale = next.Stale();
                clock.Now += ms;
                next.Fire();
                stale();
                Assert.Equal(1, calls);
                Assert.Equal(0, next.Handlers);
                Assert.False(next.IsRunning);
            });

        Test("同一防抖计时器重启前已排队的到期回调不得提前提交下一次输入", () =>
        {
            var queue = new DispatcherQueue();
            var calls = 0;
            var clock = new Clock();
            var delay = new ViewDebounce(queue, TimeSpan.FromMilliseconds(350), () => calls++, clock);
            delay.Restart();
            var timer = queue.LastTimer!;
            var stale = timer.Stale();
            clock.Now = 323;
            delay.Restart();
            clock.Now = 350;
            stale();
            Assert.Equal(0, calls);
            Assert.True(timer.IsRunning);
            Assert.Equal(TimeSpan.FromMilliseconds(323), timer.Interval);
            clock.Now = 672;
            timer.Fire();
            Assert.Equal(0, calls);
            Assert.Equal(TimeSpan.FromMilliseconds(1), timer.Interval);
            delay.Restart();
            Assert.Equal(TimeSpan.FromMilliseconds(350), timer.Interval);
            clock.Now += 350;
            timer.Fire();
            stale();
            Assert.Equal(1, calls);
            Assert.False(timer.IsRunning);
            delay.Stop();
        });

        Test("防抖启动失败可重试，生效时重入不误停下一轮", () =>
        {
            var queue = new DispatcherQueue { RejectTimer = true };
            var clock = new Clock();
            var calls = 0;
            ViewDebounce? delay = null;
            delay = new ViewDebounce(queue, TimeSpan.FromMilliseconds(120), () =>
            {
                Assert.Equal(0, queue.LastTimer!.Handlers);
                if (++calls == 1) delay!.Restart();
            }, clock);
            Assert.Throws<InvalidOperationException>(delay.Restart);
            Assert.Equal(0, queue.LastTimer!.Handlers);
            queue.RejectTimer = false;
            delay.Restart();
            var first = queue.LastTimer!;
            clock.Now += 120;
            first.Fire();
            Assert.True(queue.LastTimer != first && queue.LastTimer!.IsRunning);
            clock.Now += 120;
            queue.LastTimer!.Fire();
            Assert.Equal(2, calls);
        });
    }
}
