using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PosterPressTests
{
    internal static void Register()
    {
        foreach (var next in new[] { "reverse", "rebind", "unload" })
            Test($"海报播放键遮罩刷新先让出透明度，再处理反向或复用 {next}", () =>
            {
                using var visit = new Visit(false);
                var poster = (PosterCard)visit.Poster;
                var calls = 0;
                var original = poster.HoverShade.Opacity;
                var observed = new List<string>();
                poster.BackdropTrace = (stage, _) => observed.Add(stage);
                var pending = original * .999;
                poster.HoverShade.Opacity = pending;
                poster.WatchBackdrop(() =>
                {
                    poster.WatchBackdrop(null);
                    Assert.Equal(pending, poster.HoverShade.Opacity);
                    poster.HoverShade.Opacity = original;
                    calls++;
                });
                if (next == "reverse") poster.Show(false, true);
                if (next == "rebind") poster.Rebind();
                if (next == "unload") poster.Unload();
                Assert.Equal(1, calls);
                Assert.Equal(next == "reverse" ? "Cancel.ApplyCardMotion" : "Cancel.ClearHoverVisual", observed.Single());
                Assert.Equal(0d, poster.HoverShade.Opacity);
                AssertQuiet();
            });

        Test("关闭通知仅作用于旧时钟，收尾中同一宿主重开即失败仍读取本次原因", () =>
        {
            using var visit = new Visit(false);
            var poster = visit.Poster;
            var motion = new FeedbackMotion(poster);
            var states = new List<bool>();
            var first = new Storyboard();
            first.AddDouble(poster, "Opacity", 1, .5, 90);
            motion.Play(first, () =>
            {
                states.Add(motion.DisabledAtLanding);
                var next = new Storyboard();
                next.AddDouble(poster, "Opacity", .5, 1, 90);
                Storyboard.ThrowOnBegin = true;
                try { motion.Play(next, () => states.Add(motion.DisabledAtLanding)); }
                finally { Storyboard.ThrowOnBegin = false; }
                states.Add(motion.DisabledAtLanding);
            });
            var stale = first.CapturePostedCompletion();
            poster.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            poster.DispatcherQueue.HasThreadAccess = true;
            poster.DispatcherQueue.Drain();
            stale();
            Assert.Equal("True,False,True", string.Join(",", states));
            Assert.False(motion.DisabledAtLanding);
            AssertQuiet();
        });
        Test("宿主停止和业务收尾都报 COM 异常时只拦截前者，旧回调不二次收尾", () =>
        {
            using var visit = new Visit(false);
            var motion = new FeedbackMotion(visit.Poster);
            var board = new Storyboard();
            board.AddDouble(visit.Poster, "Opacity", 1, .5, 90);
            var fault = new System.Runtime.InteropServices.COMException();
            var calls = 0;
            motion.Play(board, () =>
            {
                calls++;
                Assert.True(motion.DisabledAtLanding);
                throw fault;
            });
            var stale = board.CapturePostedCompletion();
            board.StopFailure = new System.Runtime.InteropServices.COMException();
            var thrown = Assert.Catch<System.Runtime.InteropServices.COMException>(() => HomeMotion.ApplyPreference(false));
            Assert.True(ReferenceEquals(fault, thrown));
            Assert.False(motion.DisabledAtLanding);
            Assert.True(motion.Current is null);
            Assert.Equal(0, board.CompletionSubscriptionCount);
            HomeMotion.ApplyPreference(true);
            stale();
            Assert.Equal(1, calls);
            AssertQuiet();
        });
        foreach (var subscription in new[] { false, true })
        {
            var label = subscription ? "订阅" : "普通";
            foreach (var system in new[] { false, true })
                foreach (var elapsed in new[] { 42, 150 })
                    Test($"长按海报 {label} 按下 {elapsed}ms 后关{(system ? "系统" : "应用")}动画直接回原尺寸，操作层与按住状态保留", () =>
                    {
                        using var visit = new Visit(subscription);
                        var poster = visit.Poster;
                        poster.Press();
                        var board = Storyboard.Active.Single();
                        var stale = board.CapturePostedCompletion();
                        Assert.True(board.Children.All(t => t.Duration.TimeSpan == TimeSpan.FromMilliseconds(90)));
                        Storyboard.Advance(elapsed);
                        Assert.True(poster.Scale.ScaleX < 1 && poster.Scale.ScaleX >= .985);
                        Assert.Equal(elapsed < 90 ? 1 : 0, Storyboard.Count);
                        if (system) UISettings.SetAnimationsEnabled(false);
                        else HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
                        AssertScale(poster, 1);
                        Assert.True(poster.Pressed);
                        Assert.Equal(.78, poster.HoverShade.Opacity);
                        AssertQuiet();
                        poster.Release();
                        stale();
                        Assert.False(poster.Pressed);
                        AssertScale(poster, 1);
                        AssertQuiet();
                    });
            Test($"长按海报 {label} 仅换 GPU 沿用原时钟，完整和精简保留按压，松开反向不跳帧", () =>
            {
                using var visit = new Visit(subscription);
                var poster = visit.Poster;
                poster.Press();
                Storyboard.Advance(35);
                var board = Storyboard.Active.Single();
                var stale = board.CapturePostedCompletion();
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                Assert.True(ReferenceEquals(board, Storyboard.Active.Single()));
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                AssertScale(poster, .985);
                Assert.Equal(0, Storyboard.Count);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                AssertScale(poster, .985);
                Assert.Equal(1, Storyboard.Begun.Count);
                Assert.Equal(1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                poster.Release();
                stale();
                Storyboard.Advance(41);
                var middle = poster.Scale.ScaleX;
                Assert.True(middle is > .985 and < 1);
                poster.Press();
                AssertScale(poster, middle);
                Storyboard.Advance(150);
                AssertScale(poster, .985);
                poster.Release();
                Storyboard.Advance(200);
                AssertScale(poster, 1);
                AssertQuiet();
            });
            foreach (var mode in new[] { "换卡", "离树", "中途松开", "取消缩放后松开" })
                Test($"长按海报 {label} {mode}之后不留监听，迟到通知不能影响新卡", () =>
                {
                    using var visit = new Visit(subscription);
                    var poster = visit.Poster;
                    poster.Press();
                    var stale = Storyboard.Active.Single().CapturePostedCompletion();
                    Storyboard.Advance(mode == "中途松开" ? 45 : 150);
                    poster.DispatcherQueue.HasThreadAccess = false;
                    UISettings.SetAnimationsEnabled(false);
                    UISettings.SetAnimationsEnabled(true);
                    poster.DispatcherQueue.HasThreadAccess = true;
                    Assert.Equal(2, poster.DispatcherQueue.PendingCount);
                    switch (mode)
                    {
                        case "换卡": poster.Rebind(); break;
                        case "离树": poster.Unload(); break;
                        case "取消缩放后松开": HomeMotion.ApplyPreference(false); poster.Release(); break;
                        default: poster.Release(); break;
                    }
                    Storyboard.Advance(200);
                    AssertScale(poster, 1);
                    Assert.False(poster.Pressed);
                    AssertQuiet();
                    if (mode == "离树")
                    {
                        poster.DispatcherQueue.Drain();
                        stale();
                        AssertScale(poster, 1);
                        AssertQuiet();
                        return;
                    }
                    HomeMotion.ApplyPreference(true);
                    poster.Show(true, true);
                    poster.Press();
                    Storyboard.Advance(150);
                    poster.DispatcherQueue.Drain();
                    stale();
                    AssertScale(poster, .985);
                    Assert.True(poster.Pressed);
                    poster.Release();
                    Storyboard.Advance(200);
                    AssertScale(poster, 1);
                    AssertQuiet();
                });
            Test($"长按海报 {label} 系统通知跨线程到达，未松开时不重播，下一次按下重新生效", () =>
            {
                using var visit = new Visit(subscription);
                var poster = visit.Poster;
                poster.Press();
                Storyboard.Advance(150);
                poster.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                Assert.Equal(1, poster.DispatcherQueue.PendingCount);
                poster.DispatcherQueue.HasThreadAccess = true;
                poster.DispatcherQueue.Drain();
                AssertScale(poster, 1);
                AssertQuiet();
                UISettings.SetAnimationsEnabled(true);
                AssertScale(poster, 1);
                Assert.True(poster.Pressed);
                poster.Release();
                poster.Press();
                Storyboard.Advance(150);
                AssertScale(poster, .985);
            });
            Test($"长按海报 {label} 滚动落定无需额外时钟，完整和精简交替后关闭释放按压缩放", () =>
            {
                using var visit = new Visit(subscription);
                var poster = visit.Poster;
                poster.Press();
                Storyboard.Advance(43);
                poster.Show(true, true);
                Assert.Equal(0, Storyboard.Count);
                AssertScale(poster, .985);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                AssertScale(poster, .985);
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                AssertScale(poster, 1);
                Assert.Equal(.78, poster.HoverShade.Opacity);
                AssertQuiet();
            });
            foreach (var elapsed in new[] { 42, 150 })
            {
                Test($"长按海报 {label} {elapsed}ms 系统关闭后重开再派发，当前按压仍停在原尺寸，下一次可重新缩放", () =>
                {
                    using var visit = new Visit(subscription);
                    var poster = visit.Poster;
                    poster.Press();
                    Storyboard.Advance(elapsed);
                    poster.DispatcherQueue.HasThreadAccess = false;
                    UISettings.SetAnimationsEnabled(false);
                    UISettings.SetAnimationsEnabled(true);
                    poster.DispatcherQueue.HasThreadAccess = true;
                    poster.DispatcherQueue.Drain();
                    AssertScale(poster, 1);
                    Assert.True(poster.Pressed && poster.Suppressed);
                    Assert.Equal(.78, poster.HoverShade.Opacity);
                    AssertQuiet();
                    poster.Release();
                    poster.Press();
                    Storyboard.Advance(150);
                    AssertScale(poster, .985);
                });
                Test($"长按海报 {label} {elapsed}ms 离树后忽略输入，重新加载只监听本轮", () =>
                {
                    using var visit = new Visit(subscription);
                    var poster = visit.Poster;
                    poster.Press();
                    var stale = Storyboard.Active.Single().CapturePostedCompletion();
                    Storyboard.Advance(elapsed);
                    var posted = UISettings.Created.Single(s => s.SubscriptionCount > 0).CapturePostedEvent();
                    poster.Unload();
                    Assert.False(poster.Attached);
                    poster.Press();
                    poster.Release();
                    Assert.False(poster.Pressed || poster.Suppressed);
                    Assert.Equal(0d, poster.HoverShade.Opacity);
                    AssertScale(poster, 1);
                    AssertQuiet();
                    poster.Remount();
                    Assert.True(poster.Attached);
                    poster.Show(true, true);
                    poster.Press();
                    Storyboard.Advance(150);
                    posted();
                    stale();
                    Assert.True(poster.Pressed && poster.Suppressed);
                    AssertScale(poster, .985);
                    Assert.Equal(1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                    UISettings.SetAnimationsEnabled(false);
                    AssertScale(poster, 1);
                    AssertQuiet();
                });
                Test($"长按海报 {label} {elapsed}ms 仍连在窗口却收到卸载，保留按住并能响应关闭", () =>
                {
                    using var visit = new Visit(subscription);
                    var poster = visit.Poster;
                    poster.Press();
                    var stale = Storyboard.Active.Single().CapturePostedCompletion();
                    Storyboard.Advance(elapsed);
                    poster.IsLoaded = false;
                    poster.RaiseUnload();
                    Assert.True(poster.Pressed && poster.Attached);
                    AssertScale(poster, .985);
                    Assert.Equal(.78, poster.HoverShade.Opacity);
                    Assert.Equal(0, Storyboard.Count);
                    HomeMotion.ApplyPreference(false);
                    stale();
                    AssertScale(poster, 1);
                    AssertQuiet();
                });
                if (!subscription)
                    Test($"长按海报 普通 {elapsed}ms 关联返回优先回原尺寸，保留操作层并停止按压监听", () =>
                    {
                        using var visit = new Visit(false);
                        var poster = (PosterCard)visit.Poster;
                        poster.Press();
                        var stale = Storyboard.Active.Single().CapturePostedCompletion();
                        Storyboard.Advance(elapsed);
                        poster.SettleForConnectedReturn();
                        stale();
                        Assert.False(poster.Pressed);
                        Assert.True(poster.Suppressed);
                        AssertScale(poster, 1);
                        Assert.Equal(.78, poster.HoverShade.Opacity);
                        AssertQuiet();
                    });
            }
            foreach (var hovered in new[] { true, false })
                Test($"长按海报 {label} 悬停={hovered} 松开途中重复收到取消和失去捕获，关动画立即落定", () =>
                {
                    using var visit = new Visit(subscription);
                    var poster = visit.Poster;
                    poster.Show(hovered, true);
                    poster.Press();
                    Storyboard.Advance(150);
                    AssertScale(poster, .985);
                    poster.Release();
                    var rebound = Storyboard.Active.Single();
                    var stale = rebound.CapturePostedCompletion();
                    Storyboard.Advance(37);
                    poster.Release();
                    poster.Release();
                    Assert.True(ReferenceEquals(rebound, Storyboard.Active.Single()));
                    Assert.True(poster.Scale.ScaleX is > .985 and < 1);
                    HomeMotion.ApplyPreference(false);
                    stale();
                    Assert.False(poster.Pressed);
                    Assert.True(poster.Suppressed);
                    AssertScale(poster, 1);
                    Assert.Equal(hovered ? .78 : 0, poster.HoverShade.Opacity);
                    AssertQuiet();
                });
            Test($"长按海报 {label} 关闭时宿主报错仍落定一次，之后松开不受旧回调影响", () =>
            {
                using var visit = new Visit(subscription);
                var poster = visit.Poster;
                poster.Press();
                var board = Storyboard.Active.Single();
                var stale = board.CapturePostedCompletion();
                Storyboard.Advance(42);
                board.StopFailure = new System.Runtime.InteropServices.COMException();
                HomeMotion.ApplyPreference(false);
                AssertScale(poster, 1);
                Assert.True(poster.Pressed && poster.Suppressed);
                Assert.Equal(0, board.CompletionSubscriptionCount);
                AssertQuiet();
                poster.Release();
                stale();
                Assert.False(poster.Pressed);
                AssertScale(poster, 1);
                AssertQuiet();
            });
            Test($"长按海报 {label} 按压动画启动异常仍按住，关闭后无残留", () =>
            {
                using var visit = new Visit(subscription);
                var poster = visit.Poster;
                Storyboard.ThrowOnBegin = true;
                poster.Press();
                AssertScale(poster, .985);
                Assert.True(poster.Pressed && poster.Suppressed);
                Assert.Equal(0, Storyboard.Count);
                HomeMotion.ApplyPreference(false);
                AssertScale(poster, 1);
                Assert.Equal(.78, poster.HoverShade.Opacity);
                poster.Release();
                AssertQuiet();
            });
            foreach (var reason in new[] { "系统禁止", "应用禁用", "系统拒绝监听" })
                Test($"长按海报 {label} {reason}时不启动缩放，保留静态遮罩并允许松开", () =>
                {
                    using var visit = new Visit(subscription);
                    var poster = visit.Poster;
                    if (reason == "系统禁止") UISettings.SetAnimationsEnabled(false);
                    else if (reason == "应用禁用") HomeMotion.ApplyPreference(false);
                    else UISettings.ThrowOnAdd = true;
                    poster.Press();
                    Assert.True(poster.Pressed);
                    AssertScale(poster, 1);
                    Assert.Equal(.78, poster.HoverShade.Opacity);
                    poster.Release();
                    Assert.False(poster.Pressed);
                    AssertScale(poster, 1);
                    AssertQuiet();
                });
        }
    }

    private static void AssertScale(PosterBoundary poster, double expected)
    {
        Assert.Equal(expected, poster.Scale.ScaleX);
        Assert.Equal(expected, poster.Scale.ScaleY);
    }

    private static void AssertQuiet()
    {
        Assert.Equal(0, Storyboard.Count);
        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
    }

    private sealed class Visit : IDisposable
    {
        internal PosterBoundary Poster { get; }
        internal Visit(bool subscription)
        {
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            Poster = subscription ? new MoviePilotSubscriptionPoster() : new PosterCard();
            Poster.Show(true, true);
        }

        public void Dispose()
        {
            Poster.Unload();
            UISettings.SetAnimationsEnabled(true);
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            AssertQuiet();
        }
    }
}
