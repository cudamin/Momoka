using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ControlTemplate;

    public class Control : FrameworkElement
    {
        public static DependencyProperty TemplateProperty { get; } = new("Template", null);
        public ControlTemplate? Template
        {
            get => GetValue(TemplateProperty) as ControlTemplate;
            set => SetValue(TemplateProperty, value);
        }
        public List<ControlTemplate?> AppliedTemplates { get; } = [];
        public bool ApplyTemplate()
        {
            AppliedTemplates.Add(Template);
            return true;
        }
    }

    public sealed class ProgressBar : Control
    {
        public static DependencyProperty PaddingProperty { get; } = new("Padding", new Thickness(0));
        public Thickness Padding { get => (Thickness)GetValue(PaddingProperty)!; set => SetValue(PaddingProperty, value); }
        public object? PaddingBinding { get; set; }
        public object? GetBindingExpression(DependencyProperty property) => property == PaddingProperty ? PaddingBinding : null;
        public double Minimum { get; set; }
        public double Maximum { get; set; } = 100;
        public bool ShowPaused { get; set; }
        public bool ShowError { get; set; }
        public ProgressBarTemplateSettings TemplateSettings { get; } = new();
        public static DependencyProperty IsIndeterminateProperty { get; } = new("IsIndeterminate", false);
        public bool IsIndeterminate
        {
            get => GetValue(IsIndeterminateProperty) is true;
            set => SetValue(IsIndeterminateProperty, value);
        }
        public double Value { get; set; }
    }

    public sealed class ProgressBarTemplateSettings
    {
        public Microsoft.UI.Xaml.Media.RectangleGeometry ClipRect { get; } = new();
        public double ContainerAnimationStartPosition { get; set; }
        public double ContainerAnimationEndPosition { get; set; }
        public double Container2AnimationStartPosition { get; set; }
        public double Container2AnimationEndPosition { get; set; }
    }

    public sealed class ProgressRing : Control
    {
        public static DependencyProperty IsActiveProperty { get; } = new("IsActive", true);
        public static DependencyProperty IsIndeterminateProperty { get; } = new("IsIndeterminate", true);
        public bool IsActive { get => GetValue(IsActiveProperty) is true; set => SetValue(IsActiveProperty, value); }
        public bool IsIndeterminate
        {
            get => GetValue(IsIndeterminateProperty) is true;
            set => SetValue(IsIndeterminateProperty, value);
        }
        public double Value { get; set; }
    }
}

namespace Momoka.Tests
{
    internal static class ProgressMotionTests
    {
        internal static void Register()
        {
            foreach (var system in new[] { false, true })
            {
                Test($"等待环在活动期间响应两级偏好，真实进度直接交还原生模板，系统开关={system}", () =>
                {
                    var ring = new ProgressRing { IsActive = false, Value = 37 };
                    With(ring, still =>
                    {
                        SetAnimations(false, system);
                        Assert.Null(ring.Template);
                        Assert.Equal(0, Subscribers());
                        ring.IsActive = true;
                        Assert.True(ring.Template == still && ring.IsActive && ring.IsIndeterminate);
                        Assert.Equal(37d, ring.Value);
                        Assert.Equal(1, Subscribers());
                        SetAnimations(true, system);
                        Assert.Null(ring.Template);
                        SetAnimations(false, system);
                        ring.Value = 54;
                        ring.IsIndeterminate = false;
                        Assert.Null(ring.Template);
                        Assert.Equal(54d, ring.Value);
                        Assert.Equal(0, Subscribers());
                        ring.IsIndeterminate = true;
                        Assert.True(ring.Template == still);
                        ring.IsActive = false;
                        Assert.Null(ring.Template);
                        Assert.Equal(0, Subscribers());
                    });
                });
            }
            Test("替换原生等待模板前释放旧模板内层裁切，允许重新打开动画", () =>
            {
                var bar = new ProgressBar { IsIndeterminate = true };
                var root = NativeParts(bar);
                var clipped = (Border)((Border)root.Parts["ProgressBarRoot"]).Child!;
                With(bar, still =>
                {
                    HomeMotion.ApplyPreference(false);
                    Assert.True(bar.Template == still);
                    Assert.Null(clipped.Clip);
                    HomeMotion.ApplyPreference(true);
                    Assert.Null(bar.Template);
                    Assert.True(bar.IsIndeterminate);
                });
            });
            Test("静态等待切回确定进度后按新模板自然布局补齐裁切和填充，只执行一次", () =>
            {
                var bar = new ProgressBar { IsIndeterminate = true, Minimum = 10, Maximum = 110, Padding = new(3, 1, 7, 2) };
                bar.OnUpdateLayout = () => throw new InvalidOperationException("不应强制布局");
                With(bar, still =>
                {
                    HomeMotion.ApplyPreference(false);
                    Assert.True(bar.Template == still);
                    bar.IsIndeterminate = false;
                    bar.Value = 64;
                    var fill = NativeParts(bar).Parts["DeterminateProgressBarIndicator"];
                    bar.RaiseLayout();
                    Assert.Equal(378d, fill.Width);
                    Assert.Equal(new Windows.Foundation.Rect(3, 1, 700, 4), bar.TemplateSettings.ClipRect.Rect);
                    Assert.Equal(64d, bar.Value);
                    Assert.Equal(0, bar.LayoutSubscriptionCount);
                    fill.Width = 120;
                    bar.RaiseLayout();
                    Assert.Equal(120d, fill.Width);
                    bar.IsIndeterminate = true;
                    bar.IsIndeterminate = false;
                    bar.RaiseUnload();
                    Assert.Equal(0, bar.LayoutSubscriptionCount);
                });
            });
            Test("等待中还原原生模板补齐两段宽度与裁切，暂停或出错时保留整宽第二段", () =>
            {
                foreach (var mode in new[] { "normal", "paused", "error" })
                {
                    var bar = new ProgressBar { IsIndeterminate = true, ShowPaused = mode == "paused", ShowError = mode == "error" };
                    With(bar, _ =>
                    {
                        HomeMotion.ApplyPreference(false);
                        HomeMotion.ApplyPreference(true);
                        var root = NativeParts(bar);
                        bar.RaiseLayout();
                        Assert.Equal(new Windows.Foundation.Rect(0, 0, 700, 4), bar.TemplateSettings.ClipRect.Rect);
                        Assert.Equal(280d, root.Parts["IndeterminateProgressBarIndicator"].Width);
                        Assert.Equal(mode == "normal" ? 420d : 700d, root.Parts["IndeterminateProgressBarIndicator2"].Width);
                        Assert.True(double.IsNaN(root.Parts["DeterminateProgressBarIndicator"].Width));
                        Assert.True(bar.IsIndeterminate);
                        Assert.Equal(0, bar.LayoutSubscriptionCount);
                    });
                }
            });
            Test("恢复等待后同帧收到真实进度，按最后一次状态修复，已有尺寸和零进度不回写", () =>
            {
                foreach (var value in new[] { 5d, 40d, 75d })
                {
                    var bar = new ProgressBar { IsIndeterminate = true, Minimum = 5, Maximum = 105 };
                    With(bar, _ =>
                    {
                        HomeMotion.ApplyPreference(false);
                        HomeMotion.ApplyPreference(true);
                        bar.IsIndeterminate = false;
                        bar.Value = value;
                        var fill = NativeParts(bar).Parts["DeterminateProgressBarIndicator"];
                        bar.TemplateSettings.ClipRect.Rect = new(1, 2, 690, 3);
                        if (value == 75) fill.ActualWidth = fill.Width = 488;
                        Assert.Equal(1, bar.LayoutSubscriptionCount);
                        bar.RaiseLayout();
                        if (value == 5) Assert.True(double.IsNaN(fill.Width));
                        else Assert.True(Math.Abs(fill.Width - (value == 40 ? 245d : 488d)) < .001);
                        Assert.Equal(new Windows.Foundation.Rect(1, 2, 690, 3), bar.TemplateSettings.ClipRect.Rect);
                        Assert.Equal(0, bar.LayoutSubscriptionCount);
                    });
                }
            });
            Test("同名模板的外部裁切与本地模板不清除，隐藏、卸载或再次切换后不写旧模板", () =>
            {
                foreach (var mode in new[] { "foreign", "local", "hidden", "unload", "still" })
                {
                    var bar = new ProgressBar { IsIndeterminate = true, Value = 43 };
                    var foreign = new Microsoft.UI.Xaml.Media.RectangleGeometry();
                    var old = NativeParts(bar);
                    var child = (Border)((Border)old.Parts["ProgressBarRoot"]).Child!;
                    child.Clip = foreign;
                    With(bar, _ =>
                    {
                        HomeMotion.ApplyPreference(false);
                        Assert.True(ReferenceEquals(foreign, child.Clip));
                        bar.RemoveVisualChild(old);
                        HomeMotion.ApplyPreference(true);
                        var root = NativeParts(bar);
                        switch (mode)
                        {
                            case "foreign": ((Border)((Border)root.Parts["ProgressBarRoot"]).Child!).Clip = foreign; break;
                            case "local": bar.Template = new ControlTemplate(); break;
                            case "hidden": bar.Visibility = Visibility.Collapsed; break;
                            case "unload": bar.RaiseUnload(); break;
                            case "still": HomeMotion.ApplyPreference(false); break;
                        }
                        if (mode is "hidden" or "unload" or "still") Assert.Equal(0, bar.LayoutSubscriptionCount);
                        bar.RaiseLayout();
                        Assert.Equal(0, bar.LayoutSubscriptionCount);
                        Assert.Equal(default(Windows.Foundation.Rect), bar.TemplateSettings.ClipRect.Rect);
                        Assert.Equal(default(Windows.Foundation.Rect), foreign.Rect);
                        Assert.True(double.IsNaN(root.Parts["IndeterminateProgressBarIndicator"].Width));
                    });
                }
            });
            Test("等待条缺失动画位移时请求原生重算，仅作用于无本地值和绑定的等待态", () =>
            {
                foreach (var mode in new[] { "waiting", "firstStart", "firstEnd", "secondStart", "secondEnd",
                    "bound", "local", "healthy", "determinate", "replace" })
                {
                    var bar = new ProgressBar { IsIndeterminate = true };
                    if (mode == "bound") bar.PaddingBinding = new();
                    if (mode == "local") bar.Padding = new(1, 0, 2, 0);
                    var initial = bar.Padding;
                    var settings = bar.TemplateSettings;
                    if (mode is "healthy" or "firstStart" or "firstEnd" or "secondStart" or "secondEnd")
                    {
                        settings.ContainerAnimationStartPosition = mode == "firstStart" ? 0 : -280;
                        settings.ContainerAnimationEndPosition = mode == "firstEnd" ? 0 : 840;
                        settings.Container2AnimationStartPosition = mode == "secondStart" ? 0 : -630;
                        settings.Container2AnimationEndPosition = mode == "secondEnd" ? 0 : 697.2;
                    }
                    With(bar, _ =>
                    {
                        HomeMotion.ApplyPreference(false);
                        HomeMotion.ApplyPreference(true);
                        if (mode == "determinate") bar.IsIndeterminate = false;
                        NativeParts(bar);
                        var changes = 0;
                        var token = bar.RegisterPropertyChangedCallback(ProgressBar.PaddingProperty, (_, _) =>
                        {
                            changes++;
                            if (mode == "replace" && changes == 1) bar.Padding = new Thickness(2);
                        });
                        try { bar.RaiseLayout(); bar.RaiseLayout(); }
                        finally { bar.UnregisterPropertyChangedCallback(ProgressBar.PaddingProperty, token); }
                        Assert.Equal(mode is "bound" or "local" or "healthy" or "determinate" ? 0 : 2, changes);
                        Assert.Equal(mode == "replace" ? new Thickness(2) : initial, bar.Padding);
                        Assert.Equal(mode is "replace" or "local", bar.ReadLocalValue(ProgressBar.PaddingProperty) != DependencyProperty.UnsetValue);
                        Assert.Equal(mode == "bound", bar.PaddingBinding is not null);
                        Assert.Equal(0, bar.LayoutSubscriptionCount);
                    });
                }
            });
            Test("同帧切换时等待条在恢复原生样式前已应用静态模板，改为确定进度仍保留数值", () =>
            {
                var bar = new ProgressBar { IsIndeterminate = true, Value = 63 };
                With(bar, still =>
                {
                    HomeMotion.ApplyPreference(false);
                    Assert.True(bar.AppliedTemplates.SequenceEqual([still]));
                    HomeMotion.ApplyPreference(true);
                    Assert.Null(bar.Template);
                    HomeMotion.ApplyPreference(false);
                    Assert.True(bar.AppliedTemplates.SequenceEqual([still, still]));
                    bar.IsIndeterminate = false;
                    Assert.Null(bar.Template);
                    Assert.Equal(63d, bar.Value);
                    Assert.Equal(0, Subscribers());
                });
            });
            Test("等待条收起或离树时解除偏好监听，后台迟到通知不影响复用，重新展开响应当前偏好", () =>
            {
                var bar = new ProgressBar { Visibility = Visibility.Collapsed, IsIndeterminate = true, Value = 81 };
                With(bar, still =>
                {
                    Assert.Equal(0, Subscribers());
                    bar.Visibility = Visibility.Visible;
                    bar.RaiseLoaded();
                    Assert.Equal(1, Subscribers());
                    bar.DispatcherQueue.HasThreadAccess = false;
                    UISettings.SetAnimationsEnabled(false);
                    Assert.Equal(1, bar.DispatcherQueue.PendingCount);
                    bar.IsLoaded = false;
                    bar.RaiseUnload();
                    Assert.Equal(0, Subscribers());
                    Assert.Equal(0, bar.PropertySubscriptionCount);
                    bar.DispatcherQueue.HasThreadAccess = true;
                    bar.RaiseLoaded();
                    Assert.True(bar.Template == still);
                    bar.Visibility = Visibility.Collapsed;
                    bar.DispatcherQueue.Drain();
                    Assert.Equal(0, Subscribers());
                    Assert.Null(bar.Template);
                    bar.Visibility = Visibility.Visible;
                    Assert.True(bar.Template == still && bar.IsIndeterminate);
                    bar.IsIndeterminate = false;
                    Assert.Null(bar.Template);
                    Assert.Equal(81d, bar.Value);
                });
            });
            Test("等待时替换样式只清理自己安装的静态模板，保留调用方本地模板", () =>
            {
                var bar = new ProgressBar { IsIndeterminate = true, IsLoaded = false };
                With(bar, still =>
                {
                    HomeMotion.ApplyPreference(false);
                    Assert.Null(bar.Template);
                    bar.RaiseLoaded();
                    Assert.True(bar.Template == still);
                    var next = new ControlTemplate();
                    ProgressMotion.SetStillTemplate(bar, next);
                    Assert.True(bar.Template == next);
                    Assert.Equal(1, Subscribers());
                    var custom = new ControlTemplate();
                    bar.Template = custom;
                    HomeMotion.ApplyPreference(true);
                    Assert.True(bar.Template == custom);
                    HomeMotion.ApplyPreference(false);
                    Assert.True(bar.Template == custom);
                    bar.ClearValue(ProgressMotion.StillTemplateProperty);
                    Assert.True(bar.Template == custom);
                    Assert.Equal(0, Subscribers());
                });
            });
        }

        private static Grid NativeParts(ProgressBar bar)
        {
            var pad = bar.Padding;
            var root = new Grid { ActualWidth = 700 + pad.Left + pad.Right, Height = 4 + pad.Top + pad.Bottom };
            root.Parts["ProgressBarRoot"] = new Border { Child = new Border { Clip = bar.TemplateSettings.ClipRect } };
            root.Parts["ProgressBarTrack"] = new FrameworkElement { ActualWidth = 700 };
            foreach (var name in new[] { "DeterminateProgressBarIndicator", "IndeterminateProgressBarIndicator", "IndeterminateProgressBarIndicator2" })
                root.Parts[name] = new FrameworkElement { ActualWidth = 0, Height = 3 };
            bar.AddVisualChild(root);
            return root;
        }

        private static void SetAnimations(bool enabled, bool system)
        {
            if (system) UISettings.SetAnimationsEnabled(enabled);
            else HomeMotion.ApplyPreference(enabled);
        }

        private static int Subscribers() => UISettings.Created.Sum(settings => settings.SubscriptionCount);

        private static void With(Control control, Action<ControlTemplate> test)
        {
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(true);
            var still = new ControlTemplate();
            try
            {
                ProgressMotion.SetStillTemplate(control, still);
                TestHandlers(control, 1);
                test(still);
            }
            finally
            {
                control.ClearValue(ProgressMotion.StillTemplateProperty);
                HomeMotion.ApplyPreference(true);
                UISettings.SetAnimationsEnabled(true);
            }
            TestHandlers(control, 0);
            Assert.Equal(0, control.LayoutSubscriptionCount);
            Assert.Equal(0, Subscribers());
            Assert.Equal(0, control.PropertySubscriptionCount);
        }

        private static void TestHandlers(Control control, int expected)
        {
            Assert.Equal(expected, control.LoadedSubscriptionCount);
            Assert.Equal(expected, control.UnloadedSubscriptionCount);
        }
    }
}
