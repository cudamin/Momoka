using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SubscriptionFailureTests
{
    internal static void Register()
    {
        Test("浮层和脉冲独立退订，旧通知排队后反向与连点只响应当前订阅", () =>
        {
            Reset();
            var panel = Target();
            var icon = Target();
            var surface = new SurfaceMotion(panel, horizontal: true);
            var landed = 0;
            try
            {
                surface.Enter(landed: () => landed++);
                Assert.True(GlyphPulse.Play(icon));
                Storyboard.Advance(40);
                panel.DispatcherQueue.HasThreadAccess = icon.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                UISettings.SetAnimationsEnabled(true);
                Assert.Equal(2, panel.DispatcherQueue.PendingCount);
                Assert.Equal(2, icon.DispatcherQueue.PendingCount);
                panel.DispatcherQueue.HasThreadAccess = icon.DispatcherQueue.HasThreadAccess = true;
                surface.Exit(offset: -9, landed: () => landed += 10);
                Assert.True(GlyphPulse.Play(icon));
                panel.DispatcherQueue.Drain();
                icon.DispatcherQueue.Drain();
                Assert.Equal(2, Storyboard.Count);
                icon.RaiseUnload();
                Assert.Equal(1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                AssertResting(icon);
                UISettings.SetAnimationsEnabled(false);
                Assert.Equal(10, landed);
                Assert.Equal(-9d, ((TranslateTransform)panel.RenderTransform!).X);
                Assert.Equal(0d, panel.Opacity);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
            }
            finally { EndFixture(); }
        });

        Test("系统拒绝订阅时脉冲返回失败，浮层只落定一次并允许回调启动反向动画", () =>
        {
            Reset();
            var panel = Target();
            var icon = Target();
            var surface = new SurfaceMotion(panel);
            var landed = 0;
            try
            {
                UISettings.ThrowAfterAdd = true;
                Assert.False(GlyphPulse.Play(icon));
                Assert.Equal(0, icon.UnloadedSubscriptionCount);
                surface.Enter(landed: () =>
                {
                    landed++;
                    Assert.Equal(1d, panel.Opacity);
                    UISettings.ThrowAfterAdd = false;
                    surface.Exit(landed: () => landed += 10);
                });
                Assert.Equal(1, landed);
                Assert.Equal(1, Storyboard.Count);
                Assert.Equal(1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
                Assert.Equal(11, landed);
                Assert.Equal(0d, panel.Opacity);
                Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
            }
            finally { EndFixture(); }
        });

        foreach (var partial in new[] { false, true })
            foreach (var after in new[] { false, true })
                Test($"图标回弹退订持续失败时不叠加监听，恢复后只接受当前回调，半挂载={partial}，退订后报错={after}", () =>
                {
                    Reset();
                    var icon = Target();
                    try
                    {
                        UISettings.ThrowOnRemove = !after;
                        UISettings.ThrowAfterRemove = after;
                        UISettings.ThrowAfterAdd = partial;
                        Assert.Equal(!partial, GlyphPulse.Play(icon));
                        var stale = UISettings.Created.Select(s => s.CapturePostedEvent()).ToArray();
                        var completion = GlyphPulse.CurrentBoard(icon)?.CapturePostedCompletion();
                        GlyphPulse.Stop(icon);
                        UISettings.ThrowAfterAdd = false;
                        for (var i = 0; i < 4; i++)
                        {
                            Assert.False(GlyphPulse.Play(icon));
                            Assert.Equal(after ? 0 : 1, UISettings.Created.Sum(s => s.SubscriptionCount));
                            Assert.Equal(0, icon.UnloadedSubscriptionCount);
                            Assert.Equal(0, Storyboard.Count);
                            Assert.Null(GlyphPulse.CurrentBoard(icon));
                            AssertResting(icon);
                        }
                        UISettings.ThrowOnRemove = UISettings.ThrowAfterRemove = false;
                        Assert.True(GlyphPulse.Play(icon));
                        Assert.Equal(1, UISettings.Created.Sum(s => s.SubscriptionCount));
                        icon.DispatcherQueue.HasThreadAccess = false;
                        foreach (var old in stale) old();
                        Assert.Equal(0, icon.DispatcherQueue.PendingCount);
                        icon.DispatcherQueue.HasThreadAccess = true;
                        completion?.Invoke();
                        Storyboard.Advance(90);
                        Assert.Equal(GlyphPulse.Peak, ((ScaleTransform)icon.RenderTransform!).ScaleX);
                        UISettings.SetAnimationsEnabled(false);
                        Assert.Equal(0, Storyboard.Count);
                        Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                        AssertResting(icon);
                    }
                    finally { EndFixture(); }
                });

        Test("图标回弹第一次停止时原生退订被拒，再次停止会重试且不再启动时钟", () =>
        {
            Reset();
            var icon = Target();
            try
            {
                Assert.True(GlyphPulse.Play(icon));
                UISettings.ThrowOnRemove = true;
                icon.RaiseUnload();
                Assert.Equal(1, UISettings.Created.Sum(s => s.SubscriptionCount));
                Assert.Equal(0, Storyboard.Count);
                UISettings.ThrowOnRemove = false;
                GlyphPulse.Stop(icon);
                Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                Assert.Equal(1, Storyboard.Begun.Count);
                AssertResting(icon);
            }
            finally { EndFixture(); }
        });

        Test("图标回弹离树时先行处理器已重挂同一元素，上一轮离树回调不能结束新脉冲", () =>
        {
            Reset();
            var icon = Target();
            void Reload(object sender, RoutedEventArgs args)
            {
                icon.Unloaded -= Reload;
                GlyphPulse.Stop(icon);
                icon.RaiseLoaded();
                Assert.True(GlyphPulse.Play(icon));
            }
            try
            {
                icon.Unloaded += Reload;
                Assert.True(GlyphPulse.Play(icon));
                var stale = GlyphPulse.CurrentBoard(icon)!.CapturePostedCompletion();
                icon.RaiseUnload();
                stale();
                Assert.Equal(1, icon.UnloadedSubscriptionCount);
                Assert.Equal(1, UISettings.Created.Sum(s => s.SubscriptionCount));
                Storyboard.Advance(90);
                Assert.Equal(GlyphPulse.Peak, ((ScaleTransform)icon.RenderTransform!).ScaleY);
                Storyboard.Advance(90);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, icon.UnloadedSubscriptionCount);
                Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                AssertResting(icon);
            }
            finally { EndFixture(); }
        });

        Test("图标回弹停止后，即使原生退订仍在失败，元素和已替换的缩放与时钟也可回收", () =>
        {
            Reset();
            try
            {
                var visible = Target();
                var (board, scale) = StopForCollection(visible);
                var owner = DiscardIcon();
                Assert.Equal(2, UISettings.Created.Sum(s => s.SubscriptionCount));
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.False(board.IsAlive, "观察者不得保留已停止的时钟");
                Assert.False(scale.IsAlive, "观察者不得保留被替换的缩放");
                Assert.False(owner.IsAlive, "失效回调不得保留离树元素");
                GC.KeepAlive(visible);
            }
            finally { EndFixture(); }
        });

        foreach (var disposing in new[] { false, true })
            Test($"图标回弹停止后宿主报错仍可重新使用，释放中={disposing}", () =>
            {
                Reset();
                var icon = Target();
                try
                {
                    Assert.True(GlyphPulse.Play(icon));
                    var board = GlyphPulse.CurrentBoard(icon)!;
                    var stale = board.CapturePostedCompletion();
                    board.StopFailure = disposing ? new ObjectDisposedException("clock") : new System.Runtime.InteropServices.COMException();
                    Storyboard.Advance(45);
                    icon.RaiseUnload();
                    Assert.Equal(0, Storyboard.Count);
                    Assert.Equal(0, board.CompletionSubscriptionCount);
                    Assert.Equal(0, icon.UnloadedSubscriptionCount);
                    Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                    AssertResting(icon);
                    Assert.True(GlyphPulse.Play(icon));
                    stale();
                    Assert.Equal(1, Storyboard.Count);
                    Storyboard.Advance(180);
                    Assert.Equal(0, Storyboard.Count);
                    AssertResting(icon);
                }
                finally { EndFixture(); }
            });

        foreach (var sameQueue in new[] { false, true })
            Test($"图标回弹系统关闭并在分派前重开，未再次点击不应延续旧回弹，同队列={sameQueue}", () =>
            {
                Reset();
                var icon = Target();
                try
                {
                    Assert.True(GlyphPulse.Play(icon));
                    Storyboard.Advance(45);
                    icon.DispatcherQueue.HasThreadAccess = false;
                    UISettings.SetAnimationsEnabled(false);
                    icon.DispatcherQueue.HasThreadAccess = !sameQueue;
                    UISettings.SetAnimationsEnabled(true);
                    icon.DispatcherQueue.HasThreadAccess = true;
                    icon.DispatcherQueue.DrainOne();
                    Assert.Null(GlyphPulse.CurrentBoard(icon));
                    icon.DispatcherQueue.Drain();
                    AssertResting(icon);
                    Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                }
                finally { EndFixture(); }
            });

        foreach (var pending in new[] { false, true })
            Test($"图标回弹普通连点不重新注册，有旧通知时换代失败则静止并可恢复，排队={pending}", () =>
            {
                Reset();
                var icon = Target();
                try
                {
                    Assert.True(GlyphPulse.Play(icon));
                    Storyboard.Advance(45);
                    if (pending)
                    {
                        icon.DispatcherQueue.HasThreadAccess = false;
                        UISettings.SetAnimationsEnabled(false);
                        UISettings.SetAnimationsEnabled(true);
                        icon.DispatcherQueue.HasThreadAccess = true;
                    }
                    UISettings.ThrowOnAdd = true;
                    Assert.Equal(!pending, GlyphPulse.Play(icon));
                    Assert.Equal(pending ? 0 : 1, Storyboard.Count);
                    Assert.Equal(pending ? 0 : 1, UISettings.Created.Sum(s => s.SubscriptionCount));
                    Assert.Equal(1, Storyboard.Begun.Count);
                    UISettings.ThrowOnAdd = false;
                    if (pending) Assert.True(GlyphPulse.Play(icon));
                    icon.DispatcherQueue.Drain();
                    Assert.Equal(1, Storyboard.Count);
                    Storyboard.Advance(pending ? 90 : 45);
                    Assert.Equal(GlyphPulse.Peak, ((ScaleTransform)icon.RenderTransform!).ScaleY);
                    Storyboard.Advance(90);
                    Assert.Equal(0, Storyboard.Count);
                    Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                    AssertResting(icon);
                }
                finally { EndFixture(); }
            });

        foreach (var kind in new[] { "Home", "Surface", "Glyph" })
            foreach (var after in new[] { false, true })
            {
                Test(kind + (after ? "注册后抛错" : "注册前抛错") + "落定且解除本地时钟，下一次仍可启动", () =>
                {
                    Reset();
                    var target = Target();
                    var surface = kind == "Surface" ? new SurfaceMotion(target) : null;
                    try
                    {
                        UISettings.ThrowOnAdd = !after;
                        UISettings.ThrowAfterAdd = after;
                        Start(kind, target, surface);
                        Assert.Equal(0, Storyboard.Count);
                        Assert.True(surface is null || !surface.IsAnimating);
                        Assert.Equal(1d, target.Opacity);
                        AssertResting(target);
                        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                        UISettings.ThrowOnAdd = UISettings.ThrowAfterAdd = false;
                        Start(kind, target, surface);
                        // Surface already landed shown; a later exit can still own a fresh clock.
                        if (surface is not null) surface.Exit();
                        Assert.Equal(1, Storyboard.Count);
                        Storyboard.Advance(1000);
                        Assert.Equal(0, Storyboard.Count);
                        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                    }
                    finally { EndFixture(); }
                });

                Test(kind + (after ? "退订后抛错" : "退订前抛错") + "不传播或中断落定，遗留回调不能复活旧时钟", () =>
                {
                    Reset();
                    var target = Target();
                    var surface = kind == "Surface" ? new SurfaceMotion(target) : null;
                    var landed = 0;
                    try
                    {
                        Start(kind, target, surface);
                        Storyboard.Advance(30);
                        if (surface is not null) surface.Exit(landed: () => landed++);
                        var stale = Storyboard.Active.Single().CapturePostedCompletion();
                        UISettings.ThrowOnRemove = !after;
                        UISettings.ThrowAfterRemove = after;
                        HomeMotion.ApplyPreference(false);
                        Assert.Equal(0, Storyboard.Count);
                        Assert.True(surface is null || !surface.IsAnimating);
                        Assert.Equal(surface is null ? 1d : 0d, target.Opacity);
                        Assert.Equal(surface is null ? 0 : 1, landed);
                        if (surface is null) AssertResting(target);
                        // A remove-before throw cannot prove native release; the fixture retains that handle.
                        Assert.Equal(after ? 0 : 1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                        UISettings.ThrowOnRemove = UISettings.ThrowAfterRemove = false;
                        HomeMotion.ApplyPreference(true);
                        Start(kind, target, surface);
                        stale();
                        Assert.Equal(1, Storyboard.Count);
                        UISettings.SetAnimationsEnabled(false);
                        Assert.Equal(0, Storyboard.Count);
                        Assert.Equal(1d, target.Opacity);
                        AssertResting(target);
                        Assert.Equal(surface is null ? 0 : 1, landed);
                        // 首页、浮层和图标回弹都须在重新挂载前清理上次退订失败的旧回调。
                        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                    }
                    finally { EndFixture(); }
                });
            }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DiscardIcon()
    {
        var icon = Target();
        StopForCollection(icon);
        return new WeakReference(icon);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Board, WeakReference Scale) StopForCollection(FrameworkElement icon)
    {
        Assert.True(GlyphPulse.Play(icon));
        var board = new WeakReference(GlyphPulse.CurrentBoard(icon));
        var scale = new WeakReference(icon.RenderTransform);
        UISettings.ThrowOnRemove = true;
        icon.RaiseUnload();
        icon.RenderTransform = new ScaleTransform();
        Storyboard.Begun.Clear(); // 释放测试时钟的历史引用。
        return (board, scale);
    }

    private static FrameworkElement Target() => new() { ActualWidth = 20, Height = 20 };
    private static void Start(string kind, FrameworkElement target, SurfaceMotion? surface)
    {
        if (kind == "Home") HomeMotion.Reveal(target, 0, 180, 12);
        else if (kind == "Glyph") GlyphPulse.Play(target);
        else surface!.Enter();
    }
    private static void AssertResting(FrameworkElement target)
    {
        if (target.RenderTransform is TranslateTransform drift) Assert.Equal(0d, drift.Y);
        if (target.RenderTransform is ScaleTransform scale) { Assert.Equal(1d, scale.ScaleX); Assert.Equal(1d, scale.ScaleY); }
    }
    private static void Reset()
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
    }
    private static void EndFixture()
    {
        UISettings.ThrowOnRemove = UISettings.ThrowAfterRemove = false;
        HomeMotion.ApplyPreference(false);
        Storyboard.Advance(1000);
        // Unknown native handle release is deliberately reported above; end only this fake boundary.
        UISettings.EndFaultFixture();
        UISettings.SetAnimationsEnabled(true);
        HomeMotion.ApplyPreference(true);
    }
}
