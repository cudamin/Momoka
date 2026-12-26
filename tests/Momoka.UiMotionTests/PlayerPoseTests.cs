using Microsoft.UI.Dispatching;
using Momoka.Playback;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PlayerPoseTests
{
    internal static void Register()
    {
        Test("播放进场中途退出从画面当前值反向，旧计时不能误结算新播放", () =>
        {
            var queue = new DispatcherQueue();
            long now = 0;
            var pose = PlayerMotion.Pose.Visible;
            var entered = 0;
            var left = 0;
            var dim = 0d;
            var driver = new PlayerPoseDriver(queue, () => now, () => true, value => pose = value);
            driver.Start(true, PlayerMotion.Pose.Entering, () => entered++);
            var first = queue.LastTimer!;
            var stale = first.Stale();
            Assert.True(first.IsRunning && first.IsRepeating && driver.Entering);
            Assert.Equal(TimeSpan.FromMilliseconds(16), first.Interval);
            Assert.Equal(PlayerMotion.Pose.Entering, pose);
            now = 67;
            first.Fire();
            Assert.True(pose.Opacity is > 0 and < 1);
            var pivot = pose;
            driver.Start(false, pose, () => left++, value => dim = value);
            Assert.Equal(pivot, pose);
            Assert.False(first.IsRunning || driver.Entering);
            Assert.Equal(0, first.Handlers);
            now += 140;
            stale();
            Assert.Equal(pivot, pose);
            Assert.True(driver.Running);
            var second = queue.LastTimer!;
            second.Fire();
            Assert.Equal(.5, dim);
            Assert.Equal(PlayerMotion.Page(false, pivot, 67).At(now), pose);
            now += 140;
            second.Fire();
            driver.Finish();
            Assert.Equal(0, entered);
            Assert.Equal(1, left);
            Assert.Equal(1d, dim);
            Assert.Equal(PlayerMotion.Pose.Visible, pose);
            Assert.False(driver.Running || second.IsRunning);
            Assert.Equal(0, second.Handlers);
        });

        foreach (var path in new[] { "disabled", "interrupt", "finish", "unload", "rejected" })
            Test("播放页无动画、撤销与平台启动失败均释放计时器 " + path, () =>
            {
                var queue = new DispatcherQueue { RejectTimer = path == "rejected" };
                var enabled = path != "disabled";
                var pose = PlayerMotion.Pose.Entering;
                var landed = 0;
                var driver = new PlayerPoseDriver(queue, () => 100L, () => enabled, value => pose = value);
                driver.Start(true, pose, () => landed++);
                var timer = queue.LastTimer;
                var stale = timer?.Stale();
                if (path == "disabled") Assert.True(timer is null);
                if (path == "interrupt") { enabled = false; timer!.Fire(); }
                if (path == "finish") driver.Finish();
                if (path == "unload") driver.Stop();
                Assert.False(driver.Running || driver.Entering);
                stale?.Invoke();
                driver.Finish();
                Assert.Equal(0, timer?.Handlers ?? 0);
                Assert.Equal(path == "unload" ? 0 : 1, landed);
                Assert.Equal(path == "unload" ? PlayerMotion.Pose.Entering : PlayerMotion.Pose.Visible, pose);
            });

        Test("播放退出进度回调重入时，不得把旧姿势写回新场次", () =>
        {
            var queue = new DispatcherQueue();
            long now = 0;
            var pose = PlayerMotion.Pose.Visible;
            var count = 0;
            var driver = new PlayerPoseDriver(queue, () => now, () => true, value => pose = value);
            driver.Start(false, pose, () => count--,
                _ => driver.Start(true, PlayerMotion.Pose.Entering, () => count++));
            now = 90;
            queue.LastTimer!.Fire();
            Assert.Equal(PlayerMotion.Pose.Entering, pose);
            Assert.True(driver.Entering);
            driver.Finish();
            Assert.Equal(1, count);
        });
    }
}
