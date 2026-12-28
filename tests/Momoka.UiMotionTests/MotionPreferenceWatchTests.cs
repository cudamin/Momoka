using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 加载流光等循环效果共用的双开关观察（2026-12-01）：原样链接 <c>MotionPreferenceWatch.cs</c>，
/// 假 UISettings 与 DispatcherQueue 控制通知来源和线程。
/// </summary>
internal static class MotionPreferenceWatchTests
{
    internal static void Register()
    {
        foreach (var level in Enum.GetValues<UiAnimationLevel>())
            Test($"{level} 档切换旧 GPU 保存值不中断当前效果，也不吞掉已排队的系统关闭", () => With((owner, watch, calls) =>
            {
                HomeMotion.ApplyPreference(level, false);
                watch.Start();
                owner.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                Assert.True(watch.HasQueuedChanges);
                HomeMotion.ApplyPreference(level, true);
                Assert.True(HomeMotion.GpuPreferenceEnabled);
                Assert.Equal(0, calls());
                Assert.Equal(1, owner.DispatcherQueue.PendingCount);
                owner.DispatcherQueue.HasThreadAccess = true;
                owner.DispatcherQueue.Drain();
                Assert.Equal(1, calls());
                Assert.False(watch.HasQueuedChanges || watch.AnimationsEnabled);
                HomeMotion.ApplyPreference(level, false);
                UISettings.SetAnimationsEnabled(true);
                Assert.Equal(2, calls());
                Assert.Equal(level != UiAnimationLevel.Off, watch.AnimationsEnabled);
                Assert.False(HomeMotion.GpuPreferenceEnabled);
            }));
        foreach (var system in new[] { false, true })
            Test($"关掉{(system ? "系统" : "应用")}动画回调属主一次，读数跟着变；打开再回调", () => With((owner, watch, calls) =>
            {
                watch.Start();
                Assert.True(watch.AnimationsEnabled);
                Toggle(system, false);
                Assert.Equal(1, calls());
                Assert.False(watch.AnimationsEnabled);
                Toggle(system, true);
                Assert.Equal(2, calls());
                Assert.True(watch.AnimationsEnabled);
            }));
        Test("两个开关独立：任一关着读数都为假", () => With((owner, watch, calls) =>
        {
            watch.Start();
            HomeMotion.ApplyPreference(false);
            UISettings.SetAnimationsEnabled(false);
            HomeMotion.ApplyPreference(true);
            Assert.False(watch.AnimationsEnabled);
            UISettings.SetAnimationsEnabled(true);
            Assert.True(watch.AnimationsEnabled);
            Assert.Equal(4, calls());
        }));
        Test("没在观察时读数为假，开关变化也不回调", () => With((owner, watch, calls) =>
        {
            Assert.False(watch.AnimationsEnabled);
            UISettings.SetAnimationsEnabled(false);
            HomeMotion.ApplyPreference(false);
            Assert.Equal(0, calls());
        }));
        Test("系统通知从别的线程来时排到属主 UI 线程再回调", () => With((owner, watch, calls) =>
        {
            watch.Start();
            owner.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(0, calls());
            Assert.Equal(1, owner.DispatcherQueue.PendingCount);
            owner.DispatcherQueue.Drain();
            Assert.Equal(1, calls());
        }));
        foreach (var restart in new[] { false, true })
            Test($"跨线程关开分别传递，关停回调内重启不夹带旧代关闭状态 {restart}", () =>
            {
                Reset();
                var owner = new FrameworkElement();
                var states = new List<bool>();
                MotionPreferenceWatch? watch = null;
                watch = new MotionPreferenceWatch(owner, () =>
                {
                    states.Add(watch!.AnimationsEnabled);
                    if (!restart || states.Count != 1) return;
                    watch.Stop();
                    watch.Start();
                    Assert.True(watch.AnimationsEnabled);
                });
                try
                {
                    watch.Start();
                    owner.DispatcherQueue.HasThreadAccess = false;
                    UISettings.SetAnimationsEnabled(false);
                    UISettings.SetAnimationsEnabled(true);
                    Assert.Equal(0, states.Count);
                    owner.DispatcherQueue.HasThreadAccess = true;
                    owner.DispatcherQueue.Drain();
                    Assert.Equal(restart ? 1 : 2, states.Count);
                    Assert.False(states[0]);
                    if (!restart) Assert.True(states[1]);
                    Assert.True(watch.AnimationsEnabled);
                }
                finally { watch.Stop(); }
            });
        Test("关闭分派期间恢复的循环先停再开，重入不继承外层关闭状态", () =>
        {
            Reset();
            var owner = new FrameworkElement();
            var states = new List<bool>();
            MotionPreferenceWatch? watch = null;
            watch = new MotionPreferenceWatch(owner, () =>
            {
                states.Add(watch!.AnimationsEnabled);
                if (states.Count == 1) UISettings.SetAnimationsEnabled(true);
            });
            try
            {
                watch.Start();
                owner.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                owner.DispatcherQueue.Drain();
                Assert.Equal(2, states.Count);
                Assert.False(states[0]);
                Assert.True(states[1]);
            }
            finally { watch.Stop(); }
        });
        foreach (var reject in new[] { false, true })
            Test($"回收再挂载后旧通知不推迟新一代前台恢复，后续派发被拒 {reject}", () => With((owner, watch, calls) =>
            {
                watch.Start();
                owner.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                watch.Stop();
                watch.Start();
                Assert.False(watch.AnimationsEnabled);
                owner.DispatcherQueue.HasThreadAccess = true;
                owner.DispatcherQueue.RejectEnqueue = reject;
                UISettings.SetAnimationsEnabled(true);
                Assert.True(watch.AnimationsEnabled);
                Assert.Equal(1, calls());
                owner.DispatcherQueue.Drain();
                Assert.Equal(1, calls());
            }));
        Test("上一代通知出队不抵消新一代等待中的关闭", () => With((owner, watch, calls) =>
        {
            watch.Start();
            owner.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            watch.Stop();
            UISettings.SetAnimationsEnabled(true);
            watch.Start();
            UISettings.SetAnimationsEnabled(false);
            owner.DispatcherQueue.DrainOne();
            Assert.Equal(0, calls());
            owner.DispatcherQueue.HasThreadAccess = true;
            UISettings.SetAnimationsEnabled(true);
            Assert.Equal(0, calls());
            owner.DispatcherQueue.Drain();
            Assert.Equal(2, calls());
            Assert.True(watch.AnimationsEnabled);
        }));
        Test("分派被拒后下一次前台调整仍当场生效", () => With((owner, watch, calls) =>
        {
            watch.Start();
            owner.DispatcherQueue.HasThreadAccess = false;
            owner.DispatcherQueue.RejectEnqueue = true;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(0, calls());
            Assert.False(watch.AnimationsEnabled);
            owner.DispatcherQueue.HasThreadAccess = true;
            UISettings.SetAnimationsEnabled(true);
            Assert.Equal(1, calls());
            Assert.True(watch.AnimationsEnabled);
        }));
        Test("重复 Start 不叠加订阅，Stop 后两边都退订", () => With((owner, watch, calls) =>
        {
            watch.Start();
            var subscriptions = SystemSubscriptions();
            watch.Start();
            Assert.Equal(subscriptions, SystemSubscriptions());
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(1, calls());
            watch.Stop();
            watch.Stop();
            Assert.Equal(0, SystemSubscriptions());
            UISettings.SetAnimationsEnabled(true);
            HomeMotion.ApplyPreference(false);
            Assert.Equal(1, calls());
        }));
        Test("Stop 之后排队中的和晚到的系统通知都不回调", () => With((owner, watch, calls) =>
        {
            watch.Start();
            var posted = Subscribed().CapturePostedEvent();
            owner.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            watch.Stop();
            owner.DispatcherQueue.Drain();
            posted();
            Assert.Equal(0, calls());
        }));
        Test("重新 Start 后上一代的通知不回调新一代", () => With((owner, watch, calls) =>
        {
            watch.Start();
            var posted = Subscribed().CapturePostedEvent();
            owner.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            watch.Stop();
            watch.Start();
            owner.DispatcherQueue.Drain();
            posted();
            Assert.Equal(0, owner.DispatcherQueue.PendingCount);
            Assert.Equal(0, calls());
            Assert.False(watch.AnimationsEnabled);
        }));
        foreach (var after in new[] { false, true })
            Test($"系统订阅{(after ? "注册后" : "注册前")}抛错：报未观察，应用开关照常回调，Stop 不泄漏", () => With((owner, watch, calls) =>
            {
                UISettings.ThrowOnAdd = !after;
                UISettings.ThrowAfterAdd = after;
                watch.Start();
                UISettings.ThrowOnAdd = UISettings.ThrowAfterAdd = false;
                Assert.False(watch.AnimationsEnabled);
                Assert.Equal(0, SystemSubscriptions());
                HomeMotion.ApplyPreference(false);
                Assert.Equal(1, calls());
                watch.Stop();
                Assert.Equal(0, SystemSubscriptions());
            }));
        Test("半挂载后退订也被拒，残留系统通知不回调，应用档位仍生效", () => WithFault((owner, watch, calls) =>
        {
            UISettings.ThrowAfterAdd = UISettings.ThrowOnRemove = true;
            watch.Start();
            Assert.False(watch.AnimationsEnabled);
            Assert.Equal(1, SystemSubscriptions());
            owner.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(0, owner.DispatcherQueue.PendingCount);
            owner.DispatcherQueue.HasThreadAccess = true;
            UISettings.SetAnimationsEnabled(true);
            Assert.Equal(0, calls());
            HomeMotion.ApplyPreference(false);
            Assert.Equal(1, calls());
        }));
        foreach (var partial in new[] { false, true })
            Test($"退订持续失败不叠加，恢复后只接收新一代通知，半挂载 {partial}", () => WithFault((owner, watch, calls) =>
            {
                UISettings.ThrowAfterAdd = partial;
                UISettings.ThrowOnRemove = true;
                watch.Start();
                var stale = Subscribed().CapturePostedEvent();
                UISettings.ThrowAfterAdd = false;
                for (var i = 0; i < 4; i++)
                {
                    watch.Stop();
                    watch.Start();
                    Assert.Equal(1, SystemSubscriptions(), "不能在残留的原生订阅上再注册");
                    Assert.False(watch.AnimationsEnabled);
                    stale();
                    Assert.Equal(0, calls());
                }
                watch.Stop();
                UISettings.ThrowOnRemove = false;
                watch.Start();
                stale();
                Assert.Equal(0, calls());
                Assert.True(watch.AnimationsEnabled);
                Assert.Equal(1, SystemSubscriptions());
                UISettings.SetAnimationsEnabled(false);
                UISettings.SetAnimationsEnabled(true);
                Assert.Equal(2, calls());
                watch.Stop();
                Assert.Equal(0, SystemSubscriptions());
            }));
        foreach (var rejected in new[] { false, true })
            Test($"停止后排队和原生回调均不再持有属主，拒绝退订 {rejected}", () =>
            {
                Reset();
                try
                {
                    var (owner, drain) = StopWithRetainedCallback(rejected);
                    Assert.Equal(rejected ? 1 : 0, SystemSubscriptions());
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Assert.False(owner.IsAlive, "失效通知仍持有已离树的控件");
                    drain();
                }
                finally { UISettings.EndFaultFixture(); }
            });
        Test("退订被拒也先撤销代次，残留的原生通知不回调", () =>
        {
            Reset();
            var owner = new FrameworkElement();
            var calls = 0;
            var watch = new MotionPreferenceWatch(owner, () => calls++);
            watch.Start();
            var posted = Subscribed().CapturePostedEvent();
            UISettings.ThrowOnRemove = true;
            watch.Stop();
            posted();
            HomeMotion.ApplyPreference(false);
            Assert.Equal(0, calls);
            Assert.Equal(1, SystemSubscriptions());
            UISettings.EndFaultFixture();
            HomeMotion.ApplyPreference(true);
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Owner, Action Drain) StopWithRetainedCallback(bool rejected)
    {
        var owner = new FrameworkElement();
        var watch = new MotionPreferenceWatch(owner, () => owner.Opacity = 0);
        watch.Start();
        var queue = owner.DispatcherQueue;
        // 分别保留原生回调或尚未出队的委托，独立确认两条引用都已断开。
        if (!rejected)
        {
            queue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
        }
        UISettings.ThrowOnRemove = rejected;
        watch.Stop();
        Assert.Equal(rejected ? 0 : 1, queue.PendingCount);
        return (new WeakReference(owner), queue.Drain);
    }

    private static void WithFault(Action<FrameworkElement, MotionPreferenceWatch, Func<int>> run)
    {
        try { With(run); }
        finally { UISettings.EndFaultFixture(); }
    }

    private static void Toggle(bool system, bool enabled)
    {
        if (system) UISettings.SetAnimationsEnabled(enabled);
        else HomeMotion.ApplyPreference(enabled);
    }

    private static int SystemSubscriptions() => UISettings.Created.Sum(settings => settings.SubscriptionCount);

    // 只认此刻挂着订阅的那一份系统设置：不依赖别的测试先建了几个 UISettings。
    private static UISettings Subscribed() => UISettings.Created.Single(settings => settings.SubscriptionCount > 0);

    private static void With(Action<FrameworkElement, MotionPreferenceWatch, Func<int>> run)
    {
        Reset();
        var owner = new FrameworkElement();
        var calls = 0;
        var watch = new MotionPreferenceWatch(owner, () => calls++);
        try { run(owner, watch, () => calls); }
        finally
        {
            watch.Stop();
            HomeMotion.ApplyPreference(true);
        }
    }

    private static void Reset()
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
    }
}
