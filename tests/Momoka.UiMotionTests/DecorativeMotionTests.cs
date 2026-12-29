using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DecorativeMotionTests
{
    private static readonly Rect Inside = new(0, 0, 220, 150);
    private static readonly Rect Outside = new(-160, 0, 160, 150);

    internal static void Register()
    {
        VolumeGlyphTests.Register();
        foreach (var cover in new[] { false, true })
            foreach (var gpu in new[] { false, true })
                Test($"装饰循环 {(cover ? "封面" : "流光")} GPU={gpu} 只在完整档可见时运行，切换路径不重播", () =>
                {
                    using var scene = new Scene(cover);
                    try
                    {
                        var starts = scene.Starts;
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
                        scene.AssertRunning(true);
                        Assert.Equal(starts, scene.Starts);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                        scene.AssertRunning(false);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                        scene.AssertRunning(false);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Off, !gpu);
                        scene.AssertRunning(false);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, !gpu);
                        scene.AssertRunning(true);
                        Assert.Equal(starts + 1, scene.Starts);
                        scene.Owner.MoveViewport(Outside);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
                        scene.AssertRunning(false);
                        Assert.Equal(0, SystemListeners());
                        scene.Owner.MoveViewport(Inside);
                        scene.AssertRunning(true);
                        Assert.Equal(starts + 2, scene.Starts);
                    }
                    finally { HomeMotion.ApplyPreference(UiAnimationLevel.Full, false); }
                });

        foreach (var cover in new[] { false, true })
        {
            var name = cover ? "动态封面" : "占位流光";
            foreach (var sameQueue in new[] { false, true })
                Test($"{name}关动画后在分派前重开，先停后恢复一份，开关同队列 {sameQueue}", () =>
                {
                    using var scene = new Scene(cover);
                    scene.AssertRunning(true);
                    var starts = scene.Starts;
                    var queue = scene.Owner.DispatcherQueue;
                    queue.HasThreadAccess = false;
                    UISettings.SetAnimationsEnabled(false);
                    queue.HasThreadAccess = !sameQueue;
                    UISettings.SetAnimationsEnabled(true);
                    queue.HasThreadAccess = true;
                    queue.DrainOne();
                    scene.AssertRunning(false);
                    queue.Drain();
                    scene.AssertRunning(true);
                    Assert.Equal(starts + 1, scene.Starts);
                });
            foreach (var reason in new[] { "离屏", "最小化", "零尺寸", "父层收起", "控件隐藏", "系统关动画" })
                Test($"{name}在{reason}时停下，恢复后只开一份，离树撤销全局订阅", () =>
                {
                    using var scene = new Scene(cover);
                    scene.AssertRunning(true);
                    scene.Suspend(reason, true);
                    scene.AssertRunning(false);
                    scene.Suspend(reason, false);
                    scene.AssertRunning(true);
                    scene.Owner.RaiseUnload(); // 回收池迟到的通知，控件已重挂。
                    scene.AssertRunning(true);
                    scene.Detach();
                    scene.AssertRunning(false);
                    Assert.Equal(0, scene.Root.Listeners);
                    Assert.Equal(0, scene.Parent.PropertySubscriptionCount);
                    Assert.Equal(0, SystemListeners());
                });

            foreach (var lateUnload in new[] { true, false })
                Test($"{name}同一窗口换宿主只跟随新父层，迟到卸载={lateUnload}", () =>
                {
                    using var scene = new Scene(cover);
                    var replacement = new Grid { XamlRoot = scene.Root };
                    var starts = scene.Starts;
                    scene.Parent.Children.Remove(scene.Owner);
                    replacement.Children.Add(scene.Owner);
                    // 复用位置和 XamlRoot 不变，不能指望新的视口事件冲掉旧祖先回调。
                    if (lateUnload) scene.Owner.RaiseUnload();
                    else scene.Owner.RaiseLoaded();
                    Assert.Equal(0, scene.Parent.PropertySubscriptionCount);
                    Assert.Equal(1, replacement.PropertySubscriptionCount);
                    scene.Parent.Visibility = Visibility.Collapsed;
                    scene.AssertRunning(true);
                    Assert.Equal(starts, scene.Starts);
                    replacement.Visibility = Visibility.Collapsed;
                    scene.AssertRunning(false);
                    replacement.Visibility = Visibility.Visible;
                    scene.AssertRunning(true);
                    scene.Detach();
                    Assert.Equal(0, replacement.PropertySubscriptionCount);
                });

            Test($"{name}刚好在视口边缘时停止，露出一像素时恢复，连续滚动不重启动画", () =>
            {
                using var scene = new Scene(cover);
                scene.Owner.MoveViewport(Outside);
                scene.AssertRunning(false);
                scene.Owner.MoveViewport(new Rect(-159, 0, 160, 150));
                scene.AssertRunning(true);
                var starts = scene.Starts;
                for (var index = 1; index < 50; index++) scene.Owner.MoveViewport(new Rect(-index, 0, 160, 150));
                Assert.Equal(starts, scene.Starts);
                scene.AssertRunning(true);
            });
        }

        Test("占位流光主题与尺寸变化只重算所需部分，图片到达即释放，之后重新请求可恢复", () =>
        {
            using var scene = new Scene(false);
            var shimmer = (Shimmer)scene.Owner;
            var visual = scene.Host.Child!;
            Assert.Equal(1300d, visual.Animation!.Duration.TotalMilliseconds);
            Assert.Equal(AnimationIterationBehavior.Forever, visual.Animation.IterationBehavior);
            Assert.Equal(0x24, (int)visual.Brush!.ColorStops[1].Color.A);
            shimmer.SwitchTheme(ElementTheme.Light);
            Assert.Equal(0x16, (int)visual.Brush.ColorStops[1].Color.A);
            Assert.Equal(1, visual.Starts);
            shimmer.Resize(160, 140);
            Assert.Equal(140f, scene.Host.Clip!.Bottom);
            Assert.Equal(1, visual.Starts);
            shimmer.Resize(200, 140);
            Assert.Equal(-100f, visual.Animation!.Stops[0]);
            Assert.Equal(100f, visual.Animation.Stops[1]);
            Assert.Equal(2, visual.Starts);
            shimmer.IsActive = false;
            scene.AssertRunning(false);
            Assert.True(visual.Disposed && visual.Brush.Disposed);
            Assert.Equal(0, SystemListeners());
            Assert.Equal(0, scene.Root.Listeners);
            shimmer.IsActive = true;
            shimmer.MoveViewport(Inside);
            scene.AssertRunning(true);
        });

        Test("流光激活晚于视口事件时按窗口内位置先出光，迟到视口事件再接管裁剪", () =>
        {
            using var scene = new Scene(false);
            var shimmer = (Shimmer)scene.Owner;
            shimmer.IsActive = false;
            scene.AssertRunning(false);
            // 重新激活后框架不再补发视口事件：位置仍在窗口内就必须立刻出光。
            shimmer.IsActive = true;
            scene.AssertRunning(true);
            shimmer.MoveViewport(Outside);
            scene.AssertRunning(false);
            shimmer.MoveViewport(Inside);
            scene.AssertRunning(true);
        });

        Test("流光在窗口外位不出光，回挂到窗口内不依赖新视口事件即可恢复", () =>
        {
            using var scene = new Scene(false);
            var shimmer = (Shimmer)scene.Owner;
            shimmer.IsActive = false;
            shimmer.LayoutY = 2000;
            shimmer.IsActive = true;
            scene.AssertRunning(false);
            shimmer.LayoutY = 40;
            shimmer.RaiseLoaded();
            scene.AssertRunning(true);
            shimmer.LayoutY = -500;
            shimmer.RaiseLoaded();
            scene.AssertRunning(false);
        });

        Test("动画收尾只记录失效宿主的类型，不写异常内容，不吞其他程序错误", () =>
        {
            var sink = new RingBufferLogSink();
            Log.UseSink(sink);
            try
            {
                var board = new Storyboard();
                board.StopForCleanup(nameof(FeedbackMotion));
                Assert.Equal(0, sink.Snapshot().Count);
                board.StopFailure = new ObjectDisposedException("private-data");
                board.StopForCleanup(nameof(FeedbackMotion));
                var warning = sink.Snapshot().Single();
                Assert.Equal(LogLevel.Warn, warning.Level);
                Assert.Contains(nameof(FeedbackMotion), warning.Message);
                Assert.Contains(nameof(ObjectDisposedException), warning.Message);
                Assert.True(warning.Detail is null && !warning.Message.Contains("private-data"));
                board.StopFailure = new InvalidOperationException("业务回调出错");
                Assert.Throws<InvalidOperationException>(() => board.StopForCleanup(nameof(FeedbackMotion)));
                Assert.Equal(1, sink.Snapshot().Count);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        foreach (var early in new[] { true, false })
            foreach (var stopFault in new[] { false, true })
                Test($"动态封面启动失败时还原构图，离屏重入才重试，首帧前={early}，收尾失败={stopFault}", () =>
                {
                    using var scene = new Scene(true);
                    var board = Storyboard.Active.Single();
                    try
                    {
                        HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
                        scene.AssertRunning(false);
                        Storyboard.ThrowOnBegin = early;
                        board.ThrowAfterBegin = !early;
                        board.StopFailure = stopFault ? new System.Runtime.InteropServices.COMException() : null;
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                        scene.AssertRunning(false);
                        Assert.Equal(0, SystemListeners());
                        var starts = scene.Starts;
                        Storyboard.ThrowOnBegin = board.ThrowAfterBegin = false;
                        board.StopFailure = null;
                        scene.Owner.Resize(182, 110);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                        Storyboard.Advance(75);
                        scene.AssertRunning(false);
                        Assert.Equal(starts, scene.Starts);
                        scene.Suspend("离屏", true);
                        scene.Suspend("离屏", false);
                        scene.AssertRunning(true);
                        Assert.Equal(starts + 1, scene.Starts);
                        scene.Detach();
                        scene.AssertRunning(false);
                        Assert.Equal(0, SystemListeners());
                    }
                    finally
                    {
                        Storyboard.ThrowOnBegin = board.ThrowAfterBegin = false;
                        board.StopFailure = null;
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                    }
                });

        foreach (var transport in new[] { true, false })
            Test($"状态图标{(transport ? "播放" : "静音")}精简交接中断时宿主报错，仍释放回调并落到新图标", () =>
            {
                var glyph = Glyph(transport, new Grid());
                try
                {
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                    glyph.IsAlternate = true;
                    var board = Storyboard.Active.Single();
                    var stale = board.CapturePostedCompletion();
                    Storyboard.Advance(45);
                    board.StopFailure = new System.Runtime.InteropServices.COMException();
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                    AssertSettled(glyph, true);
                    Assert.Equal(0, board.CompletionSubscriptionCount);
                    Assert.Equal(0, Storyboard.Count);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                    glyph.IsAlternate = false;
                    stale();
                    Assert.True(glyph.IsAnimating);
                    Storyboard.Advance(90);
                    AssertSettled(glyph, false);
                }
                finally
                {
                    Unload(glyph);
                    Storyboard.Reset();
                    UISettings.Reset();
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                }
            });

        foreach (var step in new[] { "解除主题监听", "解绑子视觉", "移除裁切", "停止位移", "释放视觉", "释放画刷", "释放裁切", "全部" })
            Test($"占位流光{step}完成后宿主报错，仍清理其它资源并支持重新加载", () =>
            {
                using var scene = new Scene(false);
                var shimmer = (Shimmer)scene.Owner;
                var visual = scene.Host.Child!;
                var brush = visual.Brush!;
                var clip = scene.Host.Clip!;
                var fault = new System.Runtime.InteropServices.COMException("anonymous-test-marker");
                shimmer.UnsubscribeFailure = step is "解除主题监听" or "全部" ? fault : null;
                scene.Host.ChildClearFailure = step is "解绑子视觉" or "全部" ? fault : null;
                scene.Host.ClipClearFailure = step is "移除裁切" or "全部" ? fault : null;
                visual.StopFailure = step is "停止位移" or "全部" ? fault : null;
                visual.DisposeFailure = step is "释放视觉" or "全部" ? fault : null;
                brush.DisposeFailure = step is "释放画刷" or "全部" ? fault : null;
                clip.DisposeFailure = step is "释放裁切" or "全部" ? fault : null;
                var sink = new RingBufferLogSink();
                Log.UseSink(sink);
                try
                {
                    shimmer.IsActive = false;
                    scene.AssertRunning(false);
                    Assert.True(visual.Disposed && brush.Disposed && clip.Disposed);
                    Assert.Equal(0, SystemListeners());
                    Assert.Equal(0, scene.Root.Listeners);
                    Assert.Equal(0, shimmer.ThemeListeners);
                    shimmer.IsActive = false;
                    var warning = sink.Snapshot().Single();
                    Assert.Equal(LogLevel.Warn, warning.Level);
                    Assert.Contains(nameof(System.Runtime.InteropServices.COMException), warning.Message);
                    Assert.True(warning.Detail is null && !warning.Message.Contains("anonymous-test-marker"));
                }
                finally
                {
                    Log.UseSink(NullLogSink.Instance);
                    shimmer.UnsubscribeFailure = scene.Host.ChildClearFailure = scene.Host.ClipClearFailure = null;
                    visual.StopFailure = visual.DisposeFailure = brush.DisposeFailure = clip.DisposeFailure = null;
                }
                shimmer.IsActive = true;
                shimmer.MoveViewport(Inside);
                scene.AssertRunning(true);
                Assert.True(!ReferenceEquals(visual, scene.Host.Child));
                Assert.Equal(2, scene.Starts);
                Assert.Equal(1, shimmer.ThemeListeners);
                scene.Detach();
                scene.AssertRunning(false);
                Assert.Equal(0, shimmer.ThemeListeners);
            });

        foreach (var step in new[] { "创建画刷", "启动动画", "切换主题" })
            Test($"占位流光{step}失败只告警一次，静态等待离屏重入，不随换档或主题重复尝试", () =>
            {
                using var scene = new Scene(false);
                var shimmer = (Shimmer)scene.Owner;
                var fault = new System.Runtime.InteropServices.COMException("anonymous-test-marker");
                var compositor = scene.Host.Compositor;
                var sink = new RingBufferLogSink();
                Log.UseSink(sink);
                try
                {
                    if (step == "切换主题")
                    {
                        scene.Host.Child!.Brush!.ColorStops[1].ChangeFailure = fault;
                        shimmer.SwitchTheme(ElementTheme.Light);
                    }
                    else
                    {
                        scene.Suspend("离屏", true);
                        compositor.BrushFailure = step == "创建画刷" ? fault : null;
                        compositor.RejectStart = step == "启动动画";
                        scene.Suspend("离屏", false);
                    }
                    scene.AssertRunning(false);
                    Assert.Equal(0, shimmer.ThemeListeners);
                    Assert.Equal(0, SystemListeners());
                    var created = compositor.Sprites.Count;
                    shimmer.SwitchTheme(ElementTheme.Dark);
                    shimmer.Resize(190, 130);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                    scene.AssertRunning(false);
                    Assert.Equal(created, compositor.Sprites.Count);
                    var warning = sink.Snapshot().Single();
                    Assert.Equal(LogLevel.Warn, warning.Level);
                    Assert.Contains(step == "启动动画" ? nameof(InvalidOperationException) : fault.GetType().Name, warning.Message);
                    Assert.True(warning.Detail is null && !warning.Message.Contains("anonymous-test-marker"));
                    compositor.BrushFailure = null;
                    compositor.RejectStart = false;
                    scene.Suspend("离屏", true);
                    scene.Suspend("离屏", false);
                    scene.AssertRunning(true);
                    Assert.Equal(2, scene.Starts);
                }
                finally
                {
                    Log.UseSink(NullLogSink.Instance);
                    compositor.BrushFailure = null;
                    compositor.RejectStart = false;
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                }
            });

        Test("占位流光在开始失败时撤销半成品，后续加载可重新尝试", () =>
        {
            using var scene = new Scene(false);
            var shimmer = (Shimmer)scene.Owner;
            shimmer.IsActive = false;
            scene.Host.Compositor.RejectStart = true;
            shimmer.IsActive = true;
            shimmer.MoveViewport(Inside);
            scene.AssertRunning(false);
            var starts = scene.Host.Compositor.Sprites.Count;
            shimmer.Resize(170, 130);
            Assert.Equal(starts, scene.Host.Compositor.Sprites.Count);
            shimmer.IsActive = false;
            scene.Host.Compositor.RejectStart = false;
            shimmer.IsActive = true;
            shimmer.MoveViewport(Inside);
            scene.AssertRunning(true);
        });

        foreach (var transport in new[] { true, false })
            foreach (var gpu in new[] { false, true })
                Test($"状态图标{(transport ? "播放" : "静音")} GPU={gpu} 精简档交接、反向与迟到回调，关闭后立即落定", () =>
                {
                    var glyph = Glyph(transport, new Grid());
                    try
                    {
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
                        glyph.IsAlternate = true;
                        Assert.Equal(1, CompositionTarget.Listeners);
                        Assert.Equal("Rendering", glyph.LastPath);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, !gpu);
                        Assert.Equal(1, CompositionTarget.Listeners);
                        Assert.Equal("Rendering", glyph.LastPath);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                        AssertSettled(glyph, true);
                        glyph.IsAlternate = false;
                        var board = Storyboard.Active.Single();
                        var stale = board.CapturePostedCompletion();
                        Assert.Equal("Storyboard", glyph.LastPath);
                        Assert.Equal(0, CompositionTarget.Listeners);
                        Assert.Equal(2, board.Children.Count);
                        Assert.True(board.Children.All(track => track.Property == "Opacity" && !track.EnableDependentAnimation));
                        Assert.True(glyph.MorphPath is null or { Visibility: Visibility.Collapsed });
                        Storyboard.Advance(32);
                        var from = glyph.Progress;
                        Assert.True(from is > 0 and < 1);
                        Assert.True(Math.Abs(glyph.Glyphs.Sum(icon => icon.Opacity) - 1) < .00001);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, !gpu);
                        Assert.True(ReferenceEquals(board, Storyboard.Active.Single()));
                        glyph.IsAlternate = true;
                        Assert.Equal(from, glyph.Progress);
                        stale();
                        Assert.Equal(1, Storyboard.Count);
                        Storyboard.Advance(90);
                        AssertSettled(glyph, true);
                        glyph.IsAlternate = false;
                        Storyboard.Advance(12);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                        AssertSettled(glyph, false);
                        Assert.Equal(0, Storyboard.Count);
                        glyph.IsAlternate = true;
                        AssertSettled(glyph, true);
                        Assert.Equal(0, Storyboard.Count);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                        Storyboard.ThrowOnBegin = true;
                        glyph.IsAlternate = false;
                        AssertSettled(glyph, false);
                    }
                    finally
                    {
                        Unload(glyph);
                        Storyboard.Reset();
                        UISettings.Reset();
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                    }
                });

        foreach (var transport in new[] { true, false })
            foreach (var reason in new[] { "最小化", "零尺寸", "父层收起", "系统关动画", "离页" })
                Test($"状态图标{(transport ? "播放" : "静音")}中途{reason}后无渲染订阅且只显示最新状态", () =>
                {
                    var parent = new Grid();
                    var glyph = Glyph(transport, parent);
                    try
                    {
                        glyph.IsAlternate = true;
                        Assert.Equal(1, CompositionTarget.Listeners);
                        switch (reason)
                        {
                            case "最小化": glyph.XamlRoot!.Show(false); break;
                            case "零尺寸": glyph.Resize(0, 0); break;
                            case "父层收起": parent.Visibility = Visibility.Collapsed; break;
                            case "系统关动画": UISettings.SetAnimationsEnabled(false); break;
                            case "离页": Unload(glyph); break;
                        }
                        CompositionTarget.Render();
                        AssertSettled(glyph, true);
                        glyph.IsAlternate = false;
                        AssertSettled(glyph, false);
                    }
                    finally { Unload(glyph); UISettings.Reset(); }
                });
    }

    private static MorphingStateGlyph Glyph(bool transport, Grid parent)
    {
        var glyph = new MorphingStateGlyph { IsTransport = transport, ActualWidth = 20, Height = 20 };
        glyph.Children.Add(new IconElement());
        glyph.Children.Add(new IconElement());
        parent.Children.Add(glyph);
        glyph.RaiseLoaded();
        glyph.MoveViewport(Inside);
        return glyph;
    }

    private static void AssertSettled(MorphingStateGlyph glyph, bool alternate)
    {
        Assert.False(glyph.IsAnimating);
        Assert.Equal(0, CompositionTarget.Listeners);
        Assert.Equal(alternate ? 1d : 0d, glyph.Progress);
        Assert.Equal(1d, glyph.CurrentGlyph!.Opacity);
        Assert.Equal(0d, glyph.Glyphs[alternate ? 0 : 1].Opacity);
        Assert.True(glyph.MorphPath is null or { Visibility: Visibility.Collapsed });
        Assert.Equal(0, SystemListeners());
    }

    private static void Unload(FrameworkElement element)
    {
        element.XamlRoot = null;
        element.IsLoaded = false;
        element.RaiseUnload();
    }

    private static int SystemListeners() => UISettings.Created.Sum(settings => settings.SubscriptionCount);

    private sealed class Scene : IDisposable
    {
        internal readonly Grid Parent = new();
        internal readonly FrameworkElement Owner;
        internal readonly XamlRoot Root;
        internal readonly Visual Host;
        internal int Starts => Owner is Shimmer ? Host.Compositor.Sprites.Sum(sprite => sprite.Starts) : Storyboard.Begun.Count;

        internal Scene(bool cover)
        {
            Storyboard.Reset();
            UISettings.Reset();
            Owner = cover ? new Grid() : new Shimmer();
            Host = ElementCompositionPreview.GetElementVisual(Owner);
            Root = Owner.XamlRoot!;
            Parent.Children.Add(Owner);
            if (cover)
            {
                var board = new Storyboard();
                LibraryCoverMotion.Animate(board, Owner, nameof(Owner.Opacity), .48, .88, 4);
                _ = new LibraryCoverMotion(Owner, board);
            }
            else
            {
                // 真实布局先给控件尺寸再激活；激活时按窗口内位置兜底出光，不能拿占位替身的默认尺寸起动画。
                Owner.Resize(160, 100);
                ((Shimmer)Owner).IsActive = true;
            }
            Owner.Resize(160, 100);
            Owner.MoveViewport(Inside);
            Owner.RaiseLoaded();
        }

        internal void Suspend(string reason, bool suspend)
        {
            switch (reason)
            {
                case "离屏": Owner.MoveViewport(suspend ? Outside : Inside); break;
                case "最小化": Root.Show(!suspend); break;
                case "零尺寸": Owner.Resize(suspend ? 0 : 160, 100); break;
                case "父层收起": Parent.Visibility = suspend ? Visibility.Collapsed : Visibility.Visible; break;
                case "控件隐藏": Owner.Visibility = suspend ? Visibility.Collapsed : Visibility.Visible; break;
                case "系统关动画": UISettings.SetAnimationsEnabled(!suspend); break;
                default: throw new ArgumentException(reason);
            }
        }

        internal void AssertRunning(bool expected)
        {
            if (Owner is Shimmer)
            {
                Assert.Equal(expected, Host.Child is not null);
                Assert.Equal(expected, Host.Clip is not null);
                Assert.Equal(expected ? 1 : 0, Host.Compositor.Sprites.Count(sprite => sprite.Animation is not null));
            }
            else
            {
                Assert.Equal(expected ? 1 : 0, Storyboard.Count);
                Assert.Equal(expected ? .48d : 1d, Owner.Opacity);
            }
        }

        internal void Detach() => Unload(Owner);
        public void Dispose()
        {
            Detach();
            UISettings.Reset();
            Storyboard.Reset();
        }
    }
}
