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
