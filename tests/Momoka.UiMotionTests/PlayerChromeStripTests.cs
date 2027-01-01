using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PlayerChromeStripTests
{
    internal static void Register()
    {
        foreach (var duration in new[] { 220, HomeMotion.ShortFadeMilliseconds, 0 })
            Test($"播放浮层 {duration}ms：退场立即归还焦点并禁用输入，到时才折叠且不改布局或透明度", () =>
            {
                using var f = new Fixture();
                f.Strip.Present(true, duration);
                Assert.Equal(Visibility.Visible, f.Host.Visibility);
                Assert.True(f.Host.IsHitTestVisible && f.EnabledStop.IsTabStop);
                Assert.False(f.DisabledStop.IsTabStop);
                Assert.False(f.Host.RaiseGettingFocus());
                FocusManager.Focused = f.EnabledStop;

                f.Strip.Present(false, duration);

                Assert.False(f.Host.IsHitTestVisible || f.EnabledStop.IsTabStop || f.DisabledStop.IsTabStop);
                Assert.True(f.Host.RaiseGettingFocus());
                Assert.True(ReferenceEquals(f.Fallback, FocusManager.Focused));
                Assert.Equal(1, f.Fallback.FocusCalls);
                if (duration == 0)
                {
                    Assert.Equal(Visibility.Collapsed, f.Host.Visibility);
                    Assert.Null(f.Host.DispatcherQueue.LastTimer);
                }
                else
                {
                    Assert.Equal(Visibility.Visible, f.Host.Visibility);
                    var timer = f.Host.DispatcherQueue.LastTimer!;
                    Assert.Equal(TimeSpan.FromMilliseconds(duration), timer.Interval);
                    f.Clock.Now = duration - 1;
                    timer.Fire();
                    Assert.Equal(Visibility.Visible, f.Host.Visibility);
                    f.Clock.Now = duration;
                    timer.Fire();
                    Assert.Equal(Visibility.Collapsed, f.Host.Visibility);
                    Assert.False(timer.IsRunning);
                    Assert.Equal(0, timer.Handlers);
                }
                Assert.Equal(89d, f.Host.Height);
                Assert.Equal(.4d, f.Host.Opacity, "透明度由既有XAML过渡控制，生命周期协作者不写透明度");
                Assert.Null(f.Host.RenderTransform);
            });

        Test("播放菜单立即收起：零时长打断待退场，重开后旧回调不折叠或禁用控件", () =>
        {
            using var f = new Fixture();
            f.Strip.Present(true, 220);
            f.Strip.Present(false, 220);
            var timer = f.Host.DispatcherQueue.LastTimer!;
            var late = timer.Stale();

            f.Strip.Present(false, 0);

            Assert.Equal(Visibility.Collapsed, f.Host.Visibility);
            Assert.False(f.Host.IsHitTestVisible || f.EnabledStop.IsTabStop);
            Assert.False(timer.IsRunning);
            Assert.Equal(0, timer.Handlers);
            f.Strip.Present(true, 220);
            f.Clock.Now = 220;
            late();
            Assert.Equal(Visibility.Visible, f.Host.Visibility);
            Assert.True(f.Host.IsHitTestVisible && f.EnabledStop.IsTabStop);
            Assert.False(f.DisabledStop.IsTabStop, "重开应恢复原有Tab资格，不扩大键盘停靠范围");
            Assert.False(f.Host.RaiseGettingFocus());
        });
    }

    private sealed class Clock : TimeProvider
    {
        internal long Now { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        internal Clock Clock { get; } = new();
        internal FrameworkElement Host { get; } = new() { Visibility = Visibility.Collapsed, Height = 89, Opacity = .4 };
        internal Control Fallback { get; } = new();
        internal Control EnabledStop { get; } = new();
        internal Control DisabledStop { get; } = new() { IsTabStop = false };
        internal PlayerChromeStrip Strip { get; }

        internal Fixture()
        {
            Host.AddVisualChild(EnabledStop);
            Host.AddVisualChild(DisabledStop);
            Fallback.OnFocus = () => FocusManager.Focused = Fallback;
            Strip = new(Host, Fallback, [EnabledStop, DisabledStop], Clock);
        }

        public void Dispose()
        {
            Strip.Present(false, 0);
            FocusManager.Focused = null;
        }
    }
}
