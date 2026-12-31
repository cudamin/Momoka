using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SettingsSearchMarkerTests
{
    internal static void Register()
    {
        Test("设置搜索标记跟随分组，相对普通行居中、长行靠前，仅最后一次淡出", () => Run((marker, section, row, mark) =>
        {
            section.RenderTransform = new TranslateTransform { Y = 12 };
            row.Opacity = 0.8;
            marker.Show(row);
            Assert.True(ReferenceEquals(mark, marker.Mark));
            Assert.Equal(1d, mark.Opacity);
            Assert.Equal(-292d, mark.LayoutY);
            var posted = marker.Current!.CapturePostedCompletion();
            Storyboard.Advance(390);
            Assert.Equal(0.875d, mark.Opacity);
            var next = new Grid { LayoutY = 140, Height = 220 };
            section.AddVisualChild(next);
            marker.Show(next);
            posted();
            Assert.Equal(-242d, mark.LayoutY);
            Assert.Equal(0, row.UnloadedSubscriptionCount);
            Assert.Equal(1, next.UnloadedSubscriptionCount);
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(1d, mark.Opacity);
            Storyboard.Advance(779);
            Assert.True(mark.Opacity is > 0 and < 0.01);
            Storyboard.Advance(1);
            Assert.Equal(0, next.UnloadedSubscriptionCount);
            Assert.Equal(0.8d, row.Opacity);
            Assert.Null(row.RenderTransform);
            Assert.Equal(0, row.FocusCalls + mark.FocusCalls);
        }));
        foreach (var reason in new[] { "主动撤回", "离树", "换行", "标记回收", "精简", "系统关闭" })
            Test("设置搜索标记立即复位并释放订阅：" + reason, () => Run((marker, section, row, mark) =>
            {
                marker.Show(row);
                Storyboard.Advance(120);
                Assert.True(mark.Opacity is > 0 and < 1);
                switch (reason)
                {
                    case "主动撤回": marker.Stop(); break;
                    case "离树": row.RaiseUnload(); break;
                    case "换行": section.Resize(300, 460); break;
                    case "标记回收": mark.RaiseUnload(); break;
                    case "精简": HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false); break;
                    case "系统关闭": UISettings.SetAnimationsEnabled(false); mark.DispatcherQueue.Drain(); break;
                }
            }));
        Test("设置搜索标记在精简、关闭、高对比度和无有效行时不播，启动失败不留亮条", () => Run((marker, section, row, mark) =>
        {
            foreach (var level in new[] { UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            {
                HomeMotion.ApplyPreference(level, false);
                marker.Show(row);
                Assert.Null(marker.Current);
            }
            HomeMotion.ApplyPreference(true);
            AccessibilitySettings.Enabled = true;
            marker.Show(row);
            AccessibilitySettings.Enabled = false;
            row.Visibility = Visibility.Collapsed;
            marker.Show(row);
            row.Visibility = Visibility.Visible;
            row.Height = 0;
            marker.Show(row);
            row.Height = 40;
            marker.Show(new Grid());
            mark.IsLoaded = false;
            marker.Show(row);
            mark.IsLoaded = true;
            Assert.Equal(0, Storyboard.Begun.Count);
            Storyboard.ThrowOnBegin = true;
            marker.Show(row);
        }));
    }

    private static void Run(Action<SettingsSearchMarker, StackPanel, Grid, Border> verify)
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        var marker = new SettingsSearchMarker();
        var section = new StackPanel { Name = "SettingsSection" };
        var row = new Grid { LayoutY = 100, Height = 40 };
        var layer = new Canvas { Height = 0, LayoutY = 400 };
        var mark = new Border { Name = "SettingsSearchMark", Height = 24, Opacity = 0 };
        section.AddVisualChild(row);
        section.AddVisualChild(layer);
        layer.AddVisualChild(mark);
        try
        {
            verify(marker, section, row, mark);
            Assert.Null(marker.Mark);
            Assert.Null(marker.Current);
            Assert.Equal(0d, mark.Opacity);
            Assert.Equal(0, section.SizeSubscriptionCount + row.UnloadedSubscriptionCount + mark.UnloadedSubscriptionCount);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
        }
        finally
        {
            marker.Stop();
            AccessibilitySettings.Enabled = false;
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(true);
        }
    }
}
