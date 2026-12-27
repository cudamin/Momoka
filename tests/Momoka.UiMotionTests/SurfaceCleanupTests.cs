using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SurfaceCleanupTests
{
    internal static void Register()
    {
        foreach (var closing in new[] { false, true })
            foreach (var disposing in new[] { false, true })
                Test($"浮层停止时宿主报错，换档仍落定两窗口且不记录异常内容，收起={closing}，释放中={disposing}", () =>
                {
                    Reset();
                    var panel = new FrameworkElement();
                    var next = new FrameworkElement();
                    var surface = new SurfaceMotion(panel);
                    var other = new SurfaceMotion(next);
                    var landed = 0;
                    var sink = new RingBufferLogSink();
                    Log.UseSink(sink);
                    try
                    {
                        if (closing)
                        {
                            surface.Settle();
                            surface.Exit(landed: () => landed++);
                        }
                        else surface.Enter(landed: () => landed++);
                        other.Enter(landed: () => landed += 10);
                        var board = surface.CurrentBoard!;
                        var stale = board.CapturePostedCompletion();
                        board.StopFailure = disposing ? new ObjectDisposedException("fixture-detail") : new COMException("fixture-detail");
                        Storyboard.Advance(45);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                        Assert.True(ReferenceEquals(board, surface.CurrentBoard));
                        Assert.Equal(2, Storyboard.Count);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                        Assert.Equal(11, landed);
                        Assert.Equal(closing ? 0d : 1d, panel.Opacity);
                        Assert.Equal(closing ? SurfaceMotion.ExitOffset : 0d, ((TranslateTransform)panel.RenderTransform!).Y);
                        Assert.Equal(1d, next.Opacity);
                        Assert.Equal(0, board.CompletionSubscriptionCount);
                        Assert.Equal(0, panel.UnloadedSubscriptionCount + next.UnloadedSubscriptionCount);
                        Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                        Assert.Equal(0, Storyboard.Count);
                        var warning = sink.Snapshot().Single();
                        Assert.Equal(LogLevel.Warn, warning.Level);
                        Assert.Contains(nameof(SurfaceMotion), warning.Message);
                        Assert.Contains(board.StopFailure.GetType().Name, warning.Message);
                        Assert.True(warning.Detail is null && !warning.Message.Contains("fixture-detail"));
                        if (closing) surface.Enter(landed: () => landed++);
                        else surface.Exit(landed: () => landed++);
                        stale();
                        Assert.Equal(11, landed);
                        Assert.Equal(1, Storyboard.Count);
                        Storyboard.Advance(HomeMotion.ShortFadeMilliseconds);
                        Assert.Equal(12, landed);
                        Assert.Equal(closing ? 1d : 0d, panel.Opacity);
                        Assert.Equal(0, Storyboard.Count);
                    }
                    finally
                    {
                        Log.UseSink(NullLogSink.Instance);
                        surface.Settle();
                        other.Settle();
                        Reset();
                    }
                });

        Test("浮层离树时宿主已释放，旧时钟和待派发的关闭通知不会干扰重挂", () =>
        {
            Reset();
            var panel = new FrameworkElement();
            var surface = new SurfaceMotion(panel);
            var landed = 0;
            try
            {
                surface.Settle();
                surface.Exit(landed: () => landed++);
                var old = surface.CurrentBoard!;
                var stale = old.CapturePostedCompletion();
                old.StopFailure = new ObjectDisposedException("clock");
                Storyboard.Advance(45);
                panel.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                panel.DispatcherQueue.HasThreadAccess = true;
                UISettings.SetAnimationsEnabled(true);
                panel.XamlRoot = null;
                panel.RaiseUnload();
                Assert.Equal(1d, panel.Opacity);
                Assert.Equal(0d, ((TranslateTransform)panel.RenderTransform!).Y);
                Assert.Equal(0, panel.UnloadedSubscriptionCount);
                Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                panel.XamlRoot = new();
                surface.Enter(landed: () => landed += 10);
                stale();
                panel.DispatcherQueue.Drain();
                Assert.Equal(0, landed);
                Assert.Equal(1, Storyboard.Count);
                Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
                Assert.Equal(10, landed);
                Assert.Equal(0, Storyboard.Count);
            }
            finally
            {
                surface.Settle();
                Reset();
            }
        });

        Test("浮层收尾保留非宿主错误", () =>
        {
            Reset();
            var surface = new SurfaceMotion(new FrameworkElement());
            surface.Enter();
            surface.CurrentBoard!.StopFailure = new InvalidOperationException("fixture");
            Assert.Throws<InvalidOperationException>(surface.Collapse);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
        });
    }

    private static void Reset()
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
    }
}
