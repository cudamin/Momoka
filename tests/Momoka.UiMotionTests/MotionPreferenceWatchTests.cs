using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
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
