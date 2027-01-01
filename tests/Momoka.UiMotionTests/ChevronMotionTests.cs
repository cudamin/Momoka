using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ChevronMotionTests
{
    internal static void Register()
    {
        Test("开合箭头接管系统默认单位矩阵，显式声明的矩阵保持原样", () => Check("\uE70D", icon =>
        {
            icon.DefaultRenderTransform = new MatrixTransform();
            ChevronMotion.SetIsOpen(icon, true);
            Storyboard.Advance(160);
            Settled(icon, 180);
            foreach (var identity in new[] { true, false })
            {
                var matrix = new MatrixTransform { Matrix = new(identity) };
                var custom = new FontIcon { RenderTransform = matrix };
                ChevronMotion.SetIsOpen(custom, true);
                Assert.True(ReferenceEquals(matrix, custom.RenderTransform));
                Assert.Null(ChevronMotion.CurrentBoard(custom));
            }
        }));
        Test("开合箭头保留模板自己的位移，不占用其时钟", () => Check("\uE70D", icon =>
        {
            var original = new TranslateTransform { X = 3 };
            icon.RenderTransform = original;
            ChevronMotion.SetIsOpen(icon, true);
            Assert.True(ReferenceEquals(original, icon.RenderTransform));
            Assert.Equal(3d, original.X);
            Assert.Null(ChevronMotion.CurrentBoard(icon));
        }));
        Test("箭头只跟随当前按钮的菜单，重复加载、换模板和晚到关闭不留下订阅", () => Check("\uE70D", icon =>
        {
            var first = new FlyoutBase();
            var button = new Button { Flyout = first };
            var content = new Grid();
            button.AddVisualChild(content);
            content.AddVisualChild(icon);
            ChevronMotion.SetFollowFlyout(icon, true);
            icon.RaiseLoaded();
            Assert.Equal(2, first.Listeners);
            first.Open();
            Storyboard.Advance(48);
            Assert.True(Angle(icon) is > 0 and < 180);
            var stale = first.BeginClose();
            icon.RaiseUnload();
            Assert.Equal(0, first.Listeners);
            Assert.Equal(0d, Angle(icon));
            Assert.Equal(0, Storyboard.Count);
            var second = new FlyoutBase();
            button.Flyout = second;
            icon.RaiseLoaded();
            second.Open();
            stale();
            Storyboard.Advance(160);
            Assert.Equal(180d, Angle(icon));
            var delayed = second.BeginClose();
            second.Open();
            delayed();
            Assert.Equal(180d, Angle(icon));
            second.BeginClose()();
            Storyboard.Advance(35);
            Assert.True(Angle(icon) is > 0 and < 180);
            ChevronMotion.SetFollowFlyout(icon, false);
            Assert.Equal(0, second.Listeners);
            Assert.Equal(0, icon.LoadedSubscriptionCount);
            second.Open();
            Settled(icon, 0);
        }));

        foreach (var (glyph, arc) in new[] { ("\uE70D", 180d), ("\uE76C", 90d) })
        {
            Test($"开合箭头 {arc}°：折返沿用中间角度，重复通知与上轮回调不打断", () => Check(glyph, icon =>
            {
                ChevronMotion.SetIsOpen(icon, true);
                var first = ChevronMotion.CurrentBoard(icon)!;
                var late = first.CapturePostedCompletion();
                Assert.Equal(TimeSpan.FromMilliseconds(160), first.Children.Single().Duration.TimeSpan);
                Assert.Equal(0d, Angle(icon));
                Storyboard.Advance(25);
                var middle = Angle(icon);
                Assert.True(middle > 0 && middle < arc);
                ChevronMotion.SetIsOpen(icon, true);
                Assert.True(ReferenceEquals(first, ChevronMotion.CurrentBoard(icon)));
                ChevronMotion.SetIsOpen(icon, false);
                late();
                Assert.Equal(middle, Angle(icon));
                Assert.Equal(1, Storyboard.Count);
                Assert.Equal(65d, ChevronMotion.CurrentBoard(icon)!.Children.Single().Duration.TimeSpan.TotalMilliseconds);
                Storyboard.Advance(25);
                Assert.True(Angle(icon) > 0 && Angle(icon) < middle);
                ChevronMotion.SetIsOpen(icon, true);
                Storyboard.Advance(160);
                Settled(icon, arc);
                ChevronMotion.SetIsOpen(icon, false);
                Assert.Equal(125d, ChevronMotion.CurrentBoard(icon)!.Children.Single().Duration.TimeSpan.TotalMilliseconds);
                Storyboard.Advance(125);
                Settled(icon, 0);
            }));

            Test($"开合箭头 {arc}°：初次绑定、精简、关闭、高对比度、空尺寸和启动失败直接到位", () => Check(glyph, icon =>
            {
                icon.IsLoaded = false;
                ChevronMotion.SetIsOpen(icon, true);
                icon.RaiseLoaded();
                Settled(icon, arc);
                foreach (var level in new[] { UiAnimationLevel.Reduced, UiAnimationLevel.Off })
                {
                    HomeMotion.ApplyPreference(level, false);
                    ChevronMotion.SetIsOpen(icon, false);
                    Settled(icon, 0);
                    ChevronMotion.SetIsOpen(icon, true);
                    Settled(icon, arc);
                }
                HomeMotion.ApplyPreference(true);
                AccessibilitySettings.Enabled = true;
                ChevronMotion.SetIsOpen(icon, false);
                Settled(icon, 0);
                AccessibilitySettings.Enabled = false;
                icon.ActualWidth = 0;
                ChevronMotion.SetIsOpen(icon, true);
                Settled(icon, arc);
                icon.ActualWidth = 12;
                Storyboard.ThrowOnBegin = true;
                ChevronMotion.SetIsOpen(icon, false);
                Settled(icon, 0);
            }));
        }
        Test("开合箭头：系统与应用中断、离树后回挂，偏好订阅和旧时钟均释放", () => Check("\uE70D", icon =>
        {
            ChevronMotion.SetIsOpen(icon, true);
            Storyboard.Advance(32);
            UISettings.SetAnimationsEnabled(false);
            icon.DispatcherQueue.Drain();
            Settled(icon, 180);
            ChevronMotion.SetIsOpen(icon, false);
            Settled(icon, 0);
            UISettings.SetAnimationsEnabled(true);
            ChevronMotion.SetIsOpen(icon, true);
            Storyboard.Advance(50);
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
            Settled(icon, 180);
            HomeMotion.ApplyPreference(true);
            ChevronMotion.SetIsOpen(icon, false);
            Storyboard.Advance(35);
            icon.RaiseUnload();
            Settled(icon, 0);
            icon.RaiseLoaded();
            ChevronMotion.SetIsOpen(icon, true);
            Assert.Equal(1, Storyboard.Count);
            HomeMotion.ApplyPreference(false);
            Settled(icon, 180);
        }));
    }

    private static double Angle(FontIcon icon) => ((RotateTransform)icon.RenderTransform!).Angle;

    private static void Settled(FontIcon icon, double angle)
    {
        Assert.Equal(angle, Angle(icon));
        Assert.Equal(angle != 0, ChevronMotion.GetIsOpen(icon));
        Assert.Null(ChevronMotion.CurrentBoard(icon));
        Assert.Equal(0, icon.UnloadedSubscriptionCount);
        Assert.Equal(0, Storyboard.Count);
        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
    }

    private static void Check(string glyph, Action<FontIcon> verify)
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        var icon = new FontIcon { Glyph = glyph };
        try
        {
            verify(icon);
            Assert.Equal(glyph, icon.Glyph);
            Assert.Equal(0, icon.FocusCalls);
        }
        finally
        {
            icon.RaiseUnload();
            AccessibilitySettings.Enabled = false;
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(true);
        }
    }
}
