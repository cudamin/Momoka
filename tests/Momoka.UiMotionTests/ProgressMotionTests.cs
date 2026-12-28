using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Microsoft.UI.Xaml
{
    // 模拟原生模板的 CommonStates。应用自己的策略仍走生产 GoToStateCore。
    public sealed record VisualState(string Name);
    public sealed class VisualStateGroup
    {
        public string Name => "CommonStates";
        public VisualState[] States { get; } = [new("Normal"), new("Indeterminate"), new("Determinate"),
            new("IndeterminateError"), new("IndeterminatePaused")];
        public string Current { get; set; } = "Indeterminate";
    }

    public class VisualStateManager
    {
        private static readonly DependencyProperty Custom = new("CustomVisualStateManager", null);
        public static VisualStateManager? GetCustomVisualStateManager(FrameworkElement layout) => layout.GetValue(Custom) as VisualStateManager;
        public static void SetCustomVisualStateManager(FrameworkElement layout, VisualStateManager? manager) => layout.SetValue(Custom, manager);
        public static bool GoToState(Control control, string stateName, bool useTransitions)
        {
            if (control is not ProgressBar bar || bar.States.States.SingleOrDefault(state => state.Name == stateName) is not { } state) return false;
            var manager = GetCustomVisualStateManager(bar.Layout) ?? new VisualStateManager();
            return manager.GoToStateCore(bar, bar.Layout, stateName, bar.States, state, useTransitions);
        }
        protected virtual bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName,
            VisualStateGroup group, VisualState state, bool useTransitions)
        {
            if (stateName != state.Name) return false;
            group.Current = state.Name;
            return true;
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ControlTemplate;

    public class Control : FrameworkElement
    {
        public static DependencyProperty TemplateProperty { get; } = new("Template", null);
        public static DependencyProperty ForegroundProperty { get; } = new("Foreground", null);
        public static DependencyProperty BackgroundProperty { get; } = new("Background", null);
        public object? Foreground => GetValue(ForegroundProperty);
        public object? Background => GetValue(BackgroundProperty);
        public void SetBinding(DependencyProperty property, Binding binding) => SetValue(property, binding);
        public List<ControlTemplate?> AppliedTemplates { get; } = [];
        public bool ApplyTemplate()
        {
            AppliedTemplates.Add(Template);
            return Template is not null;
        }

        public ControlTemplate? Template
        {
            get => GetValue(TemplateProperty) as ControlTemplate;
            set => SetValue(TemplateProperty, value);
        }
    }

    public sealed class ProgressBarTemplateSettings
    {
        public Media.RectangleGeometry ClipRect { get; } = new() { Rect = new(0, 0, 712, 3) };
    }

    public sealed class ProgressBar : Control
    {
        public ProgressBarTemplateSettings TemplateSettings { get; } = new();
        public static DependencyProperty ShowErrorProperty { get; } = new("ShowError", false);
        public static DependencyProperty ShowPausedProperty { get; } = new("ShowPaused", false);
        public bool ShowError { get => GetValue(ShowErrorProperty) is true; set => SetValue(ShowErrorProperty, value); }
        public bool ShowPaused { get => GetValue(ShowPausedProperty) is true; set => SetValue(ShowPausedProperty, value); }
        internal VisualStateGroup States { get; } = new();
        internal Grid Layout => (Grid)VisualChildren.Single();
        internal Border Surface => Layout.Children.OfType<Border>().Single();
        internal ContentControl? Marker => Layout.Children.OfType<ContentControl>().SingleOrDefault();

        internal Border AttachNative(string rootName = "ProgressBarRoot")
        {
            var host = new Border { Clip = TemplateSettings.ClipRect };
            AddVisualChild(new Grid { Children = { new Border { Name = rootName, Child = host } } });
            return host;
        }
        public static DependencyProperty IsIndeterminateProperty { get; } = new("IsIndeterminate", false);
        public bool IsIndeterminate
        {
            get => GetValue(IsIndeterminateProperty) is true;
            set => SetValue(IsIndeterminateProperty, value);
        }
        public double Value { get; set; }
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
            foreach (var path in new[] { "关开", "精简恢复", "收起", "确定进度", "系统关开", "离树", "暂停", "错误" })
                Test("同帧切档保留进度条原生布局和裁剪，只有可见等待恢复原生动画，" + path, () =>
                {
                    var bar = new ProgressBar { IsIndeterminate = true, Value = 46 };
                    var host = bar.AttachNative();
                    var clip = host.Clip;
                    var layout = bar.Layout;
                    var surface = bar.Surface;
                    With(bar, still =>
                    {
                        var writes = bar.SetValueCalls;
                        if (path == "系统关开") UISettings.SetAnimationsEnabled(false);
                        else if (path == "关开") HomeMotion.ApplyPreference(false);
                        else HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                        Assert.True(ReferenceEquals(layout, bar.Layout) && ReferenceEquals(surface.Child, host));
                        Assert.True(ReferenceEquals(clip, host.Clip) && ReferenceEquals(clip, bar.TemplateSettings.ClipRect));
                        Assert.Equal(0d, surface.Opacity);
                        Assert.Equal("Normal", bar.States.Current);
                        Assert.Null(bar.Template);
                        Assert.Equal(writes, bar.SetValueCalls);
                        var marker = bar.Marker!;
                        Assert.True(ReferenceEquals(still, marker.Template) && ReferenceEquals(still, marker.AppliedTemplates.Single()));
                        Assert.False(marker.IsHitTestVisible || marker.IsTabStop);
                        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(marker));
                        Assert.True(marker.Foreground is Binding { Path.Path: "Foreground" } foreground && ReferenceEquals(foreground.Source, bar));
                        Assert.True(marker.Background is Binding { Path.Path: "Background" } background && ReferenceEquals(background.Source, bar));
                        // 排列期间平台可能再次请求等待动画，必须仍然静止。
                        VisualStateManager.GoToState(bar, "Indeterminate", true);
                        Assert.Equal("Normal", bar.States.Current);
                        switch (path)
                        {
                            case "收起": bar.Visibility = Visibility.Collapsed; break;
                            case "确定进度": bar.IsIndeterminate = false; break;
                            case "系统关开": UISettings.SetAnimationsEnabled(true); break;
                            case "离树": bar.IsLoaded = false; bar.RaiseUnload(); break;
                            case "暂停": bar.ShowPaused = true; break;
                            case "错误": bar.ShowError = true; break;
                            default: HomeMotion.ApplyPreference(UiAnimationLevel.Full, true); break;
                        }
                        Assert.Null(bar.Marker);
                        Assert.Null(marker.VisualParent);
                        Assert.Null(VisualStateManager.GetCustomVisualStateManager(layout));
                        Assert.Equal(1d, surface.Opacity);
                        Assert.Equal(path switch
                        {
                            "收起" or "离树" or "确定进度" => "Normal",
                            "暂停" => "IndeterminatePaused",
                            "错误" => "IndeterminateError",
                            _ => "Indeterminate"
                        }, bar.States.Current);
                        Assert.True(ReferenceEquals(layout, bar.Layout) && ReferenceEquals(surface.Child, host));
                        Assert.True(ReferenceEquals(clip, host.Clip) && ReferenceEquals(clip, bar.TemplateSettings.ClipRect));
                        Assert.Equal(712d, host.Clip!.Rect.Width);
                        Assert.Equal(46d, bar.Value);
                        Assert.Equal(path != "确定进度", bar.IsIndeterminate);
                        if (path is "离树" or "收起")
                        {
                            HomeMotion.ApplyPreference(true);
                            if (path == "离树") bar.RaiseLoaded();
                            else bar.Visibility = Visibility.Visible;
                            Assert.Equal("Indeterminate", bar.States.Current);
                        }
                    });
                });
            foreach (var custom in new[] { "本地模板", "独立裁剪", "其他根", "透明度", "状态管理器" })
                Test("进度条切到静态不修改调用方的模板和视觉状态，" + custom, () =>
                {
                    var bar = new ProgressBar { IsIndeterminate = true };
                    if (custom == "本地模板") bar.Template = new ControlTemplate();
                    var host = bar.AttachNative(rootName: custom == "其他根" ? "Outer" : "ProgressBarRoot");
                    if (custom == "独立裁剪") host.Clip = new();
                    if (custom == "透明度") bar.Surface.Opacity = 0.4;
                    if (custom == "状态管理器") VisualStateManager.SetCustomVisualStateManager(bar.Layout, new VisualStateManager());
                    var clip = host.Clip;
                    var template = bar.Template;
                    var manager = VisualStateManager.GetCustomVisualStateManager(bar.Layout);
                    With(bar, _ =>
                    {
                        HomeMotion.ApplyPreference(false);
                        Assert.Null(bar.Marker);
                        Assert.True(ReferenceEquals(template, bar.Template) && ReferenceEquals(clip, host.Clip));
                        Assert.True(ReferenceEquals(manager, VisualStateManager.GetCustomVisualStateManager(bar.Layout)));
                        Assert.Equal(custom == "透明度" ? 0.4 : 1d, bar.Surface.Opacity);
                    });
                });
            Test("不确定进度条同帧关开不重建原生模板，精简和关闭之间复用同一层三点", () =>
            {
                var bar = new ProgressBar { IsIndeterminate = true, Value = 46 };
                With(bar, still =>
                {
                    foreach (var gpu in new[] { false, true })
                    {
                        var count = bar.AppliedTemplates.Count;
                        HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                        var marker = bar.Marker!;
                        Assert.True(ReferenceEquals(still, marker.Template));
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, !gpu);
                        Assert.True(ReferenceEquals(marker, bar.Marker));
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
                        Assert.Equal(count + 1, bar.AppliedTemplates.Count);
                        Assert.Null(bar.AppliedTemplates[^1]);
                        Assert.Null(bar.Marker);
                        Assert.Null(bar.Template);
                        Assert.True(bar.IsIndeterminate);
                        Assert.Equal(46d, bar.Value);
                        Assert.Equal(1, Subscribers());
                    }
                });
            });
            Test("精简和关闭用静态等待标记，切换 GPU 不改进度或重复订阅，完整档恢复原生模板", () =>
            {
                var bar = new ProgressBar { IsIndeterminate = true, Value = 46 };
                With(bar, still =>
                {
                    Assert.Null(bar.Template);
                    foreach (var gpu in new[] { false, true })
                    {
                        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                        Assert.True(bar.Marker?.Template == still && bar.IsIndeterminate);
                        Assert.Equal(1, Subscribers());
                        Assert.Equal(46d, bar.Value);
                    }
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                    Assert.True(bar.Marker?.Template == still);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                    Assert.Null(bar.Template);
                    Assert.Equal(1, Subscribers());
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                    bar.IsIndeterminate = false;
                    Assert.Null(bar.Template);
                    Assert.Equal(46d, bar.Value);
                    Assert.Equal(0, Subscribers());
                });
            });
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
                    Assert.True(bar.Marker?.Template == still);
                    bar.Visibility = Visibility.Collapsed;
                    bar.DispatcherQueue.Drain();
                    Assert.Equal(0, Subscribers());
                    Assert.Null(bar.Template);
                    bar.Visibility = Visibility.Visible;
                    Assert.True(bar.Marker?.Template == still && bar.IsIndeterminate);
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
                    Assert.True(bar.Marker?.Template == still);
                    var next = new ControlTemplate();
                    ProgressMotion.SetStillTemplate(bar, next);
                    Assert.True(bar.Marker?.Template == next);
                    Assert.Equal(1, Subscribers());
                    var custom = new ControlTemplate();
                    bar.Template = custom;
                    Assert.Null(bar.Marker);
                    Assert.Equal(1d, bar.Surface.Opacity);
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
            if (control is ProgressBar bar && bar.VisualChildren.Count == 0) bar.AttachNative();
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
            if (control is ProgressBar progress) Assert.Null(progress.Marker);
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
