using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PageTabMotionTests
{
    internal static void Register()
    {
        foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            foreach (var gpu in new[] { false, true })
                Test($"文字页签先选中再滑动，业务只触发一次，快速反向接续当前宽度和中心，{level} GPU={gpu}",
                    () => Run(level, gpu, t => Reverse(t, level, gpu)));

        foreach (var reason in new[] { "精简", "关闭", "系统关闭", "隐藏", "换行", "禁用", "高对比", "离页", "停用", "程序选中", "旧模板" })
            Test($"文字页签中途{reason}归还原生底色，旧回调不能碰下一轮", () => Run(UiAnimationLevel.Full, true, t =>
            {
                t.B.Activate();
                var old = Storyboard.Active.Single();
                var late = old.CapturePostedCompletion();
                Storyboard.Advance(45);
                switch (reason)
                {
                    case "精简": HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true); break;
                    case "关闭": HomeMotion.ApplyPreference(UiAnimationLevel.Off, true); break;
                    case "系统关闭": UISettings.SetAnimationsEnabled(false); break;
                    case "隐藏": t.Host.Visibility = Visibility.Collapsed; break;
                    case "换行": t.B.LayoutY = 28; t.Row.RaiseLayout(); break;
                    case "禁用": t.B.IsEnabled = false; break;
                    case "高对比": AccessibilitySettings.Enabled = true; t.Row.RaiseLayout(); break;
                    case "离页": t.Unload(); break;
                    case "停用": PageTabMotion.SetIsEnabled(t.Host, false); t.Detached(); break;
                    case "程序选中": t.Select(t.C); break;
                    case "旧模板": t.Fill(t.B).Opacity = .7; t.Pill.RaiseUnload(); break;
                }
                if (reason == "旧模板")
                {
                    Assert.Equal(.7, t.Fill(t.B).Opacity);
                    t.Fill(t.B).ClearValue(UIElement.OpacityProperty);
                }
                t.Settled();
                Assert.Equal(1, t.Business);
                Assert.True(t.Selected == (reason == "程序选中" ? t.C : t.B));
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                UISettings.SetAnimationsEnabled(true);
                t.B.LayoutY = 0;
                t.B.IsEnabled = true;
                AccessibilitySettings.Enabled = false;
                t.Host.Visibility = Visibility.Visible;
                PageTabMotion.SetIsEnabled(t.Host, true);
                t.Host.RaiseLoaded();
                t.Host.RaiseLoaded();
                t.Attached();
                t.A.Activate();
                Assert.Equal(2, t.Business);
                Assert.Equal(2, t.Starts.Count);
                Assert.True(t.Selected == t.A);
                var current = Storyboard.Active.Single();
                late();
                Assert.True(ReferenceEquals(current, Storyboard.Active.Single()));
                Assert.Equal(0d, t.Fill(t.A).Opacity);
                Storyboard.Advance(290);
                t.Settled();
            }));

        foreach (var reason in new[] { "同一项", "跨行", "高对比", "系统关闭", "无模板", "保留绑定", "宿主断开", "启动失败", "拒绝监听", "业务拒绝" })
            Test($"文字页签{reason}不残留选中层，不替业务决定选中项", () => Run(UiAnimationLevel.Full, false, t =>
            {
                switch (reason)
                {
                    case "跨行": t.B.LayoutY = 28; break;
                    case "高对比": AccessibilitySettings.Enabled = true; break;
                    case "系统关闭": UISettings.SetAnimationsEnabled(false); break;
                    case "无模板": t.Fill(t.B).Name = "Other"; break;
                    case "保留绑定": t.Fill(t.B).Opacity = 1; break;
                    case "宿主断开": t.B.XamlRoot = null; break;
                    case "启动失败": Storyboard.ThrowOnBegin = true; break;
                    case "拒绝监听": UISettings.ThrowOnAdd = true; break;
                    case "业务拒绝": t.Reject = true; break;
                }
                (reason == "同一项" ? t.A : t.B).Activate();
                Assert.Equal(1, t.Business);
                Assert.True(t.Selected == (reason is "同一项" or "业务拒绝" ? t.A : t.B));
                Assert.Equal(0, Storyboard.Begun.Count);
                if (reason is not ("启动失败" or "拒绝监听")) Assert.Equal(0, t.Starts.Count);
                if (reason == "保留绑定")
                {
                    Assert.Equal(1d, (double)t.Fill(t.B).ReadLocalValue(UIElement.OpacityProperty));
                    t.Fill(t.B).ClearValue(UIElement.OpacityProperty);
                }
                t.Settled();
            }));
    }

    private static void Reverse(Tabs t, UiAnimationLevel level, bool gpu)
    {
        t.Select(t.C);
        t.Select(t.A);
        t.Settled();
        Assert.Equal(0, t.Starts.Count);
        Assert.True(t.B.Focus(FocusState.Keyboard));
        t.B.Activate();
        Assert.True(t.Selected == t.B);
        Assert.Equal(FocusState.Keyboard, t.B.FocusState);
        Assert.Equal(1, t.Business);
        if (level == UiAnimationLevel.Off)
        {
            Assert.Equal(0, Storyboard.Begun.Count);
            Assert.Equal(0, t.Starts.Count);
            t.Settled();
            return;
        }
        Assert.Equal((1, (ToggleButton?)t.B, 0), t.Starts.Single());
        var first = Storyboard.Active.Single();
        var late = first.CapturePostedCompletion();
        var full = level == UiAnimationLevel.Full;
        Assert.Equal(2, first.Children.Count);
        foreach (var track in first.Children)
        {
            Assert.Equal(TimeSpan.FromMilliseconds(full ? 290 : 100), track.Duration.TimeSpan);
            Assert.Equal(full ? 3 : 0, track.KeyFrames.Count);
        }
        var pose = (CompositeTransform)t.Pill.RenderTransform!;
        Assert.Equal(-90d, pose.TranslateX);
        Assert.Equal(.5, pose.ScaleX);
        Assert.Equal(70d, t.Pill.LayoutX);
        Assert.Equal(120d, t.Pill.Width);
        Assert.Equal(0d, t.Fill(t.B).Opacity);
        Assert.True(t.B.IsHitTestVisible && t.B.RenderTransform is null && !t.Pill.IsHitTestVisible);
        HomeMotion.ApplyPreference(level, !gpu);
        Assert.True(ReferenceEquals(first, Storyboard.Active.Single()));
        Storyboard.Advance(32);
        var center = 130 + pose.TranslateX;
        var width = 120 * pose.ScaleX;
        Assert.True(center is > 40 and < 130 && width is > 60 and < 120);
        t.A.Activate();
        Assert.Equal((2, (ToggleButton?)t.A, 0), t.Starts.Last());
        Assert.Equal(2, t.Business);
        Assert.Equal(2, Storyboard.Begun.Count);
        var reverse = Storyboard.Active.Single();
        Assert.False(ReferenceEquals(first, reverse));
        var back = (CompositeTransform)t.Pill.RenderTransform!;
        Assert.True(Math.Abs(40 + back.TranslateX - center) < .001 && Math.Abs(60 * back.ScaleX - width) < .001);
        late();
        Assert.True(t.Selected == t.A && t.Fill(t.A).Opacity == 0 && t.Fill(t.B).Opacity == 1);
        Storyboard.Advance(full ? 290 : 100);
        t.Settled();
    }

    private static void Run(UiAnimationLevel level, bool gpu, Action<Tabs> test)
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(level, gpu);
        var tabs = new Tabs();
        try { test(tabs); }
        finally
        {
            tabs.Unload();
            PageTabMotion.SetIsEnabled(tabs.Host, false);
            AccessibilitySettings.Enabled = false;
            HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            Storyboard.Reset();
            UISettings.Reset();
        }
    }

    private sealed class Tabs
    {
        internal Border Host { get; } = new() { IsLoaded = false };
        internal WrapRow Row { get; } = new();
        internal Border Pill { get; } = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        internal ToggleButton A { get; } = new() { LayoutX = 10, ActualWidth = 60, Height = 24, IsChecked = true };
        internal ToggleButton B { get; } = new() { LayoutX = 70, ActualWidth = 120, Height = 24 };
        internal ToggleButton C { get; } = new() { LayoutX = 190, ActualWidth = 60, Height = 24 };
        internal int Business { get; private set; }
        internal bool Reject { get; set; }
        internal List<(int Calls, ToggleButton? Selection, int Running)> Starts { get; } = [];
        private IEnumerable<ToggleButton> Buttons => Row.Children.OfType<ToggleButton>();
        internal ToggleButton? Selected => Buttons.SingleOrDefault(b => b.IsChecked == true);

        internal Tabs()
        {
            PageTabMotion.SetIsEnabled(Host, true);
            var canvas = new Canvas { IsHitTestVisible = false, Children = { Pill } };
            Host.Child = new Grid { Children = { canvas, Row } };
            foreach (var button in new[] { A, B, C })
            {
                Row.Children.Add(button);
                button.AddVisualChild(new Border { Name = "TabFill" });
                button.Click += (_, _) => { Business++; Select(Reject ? A : button); };
            }
            Pill.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            {
                if (Pill.Visibility == Visibility.Visible) Starts.Add((Business, Selected, Storyboard.Count));
            });
            Host.RaiseLoaded();
            Attached();
        }

        internal Border Fill(ToggleButton tab) => (Border)tab.VisualChildren.Single();
        internal void Select(ToggleButton selected)
        {
            foreach (var button in Buttons) button.IsChecked = button == selected;
        }
        internal void Unload()
        {
            Host.IsLoaded = false;
            Host.RaiseUnload();
            Detached();
        }
        internal void Attached()
        {
            Assert.Equal(1, Host.PropertySubscriptionCount);
            Assert.True(Buttons.All(b => b.ClickListeners == 2 && b.StateListeners == 2));
        }
        internal void Detached()
        {
            Assert.Equal(0, Host.PropertySubscriptionCount);
            Assert.True(Buttons.All(b => b.ClickListeners == 1 && b.StateListeners == 0));
        }
        internal void Settled()
        {
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
            Assert.Equal(0, Row.LayoutSubscriptionCount);
            Assert.Equal(0, Pill.UnloadedSubscriptionCount);
            Assert.Null(Pill.RenderTransform);
            Assert.Equal(Visibility.Collapsed, Pill.Visibility);
            Assert.True(Buttons.All(b => b.EnabledListeners == 0 && Fill(b).Opacity == 1
                && Fill(b).ReadLocalValue(UIElement.OpacityProperty) == DependencyProperty.UnsetValue));
        }
    }
}
