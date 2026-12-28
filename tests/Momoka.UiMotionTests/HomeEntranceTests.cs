using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HomeEntranceTests
{
    internal static void Register()
    {
        Test("章节缩略图局部入场换档、清图与迟到完成，完整档位移与精简档淡入", () =>
        {
            Reset();
            var image = new FrameworkElement();
            try
            {
                HomeMotion.RevealSection(image, 140, 2);
                var full = HomeMotion.CurrentBoard(image)!;
                var stale = full.CapturePostedCompletion();
                var drift = (TranslateTransform)image.RenderTransform!;
                Assert.Equal(2, full.Children.Count);
                Assert.True(full.Children.All(track => !track.EnableDependentAnimation && track.Duration.TimeSpan.TotalMilliseconds == 140));
                Assert.Equal(0.68, image.Opacity);
                Assert.Equal(2d, drift.Y);
                Storyboard.Advance(35);
                Assert.True(image.Opacity is > 0.68 and < 1 && drift.Y is > 0 and < 2);
                HomeMotion.Stop(image);
                Assert.Equal((1d, 0d, 0), (image.Opacity, drift.Y, Listeners()));
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                HomeMotion.RevealSection(image, 140, 2);
                var fade = HomeMotion.CurrentBoard(image)!;
                stale();
                Assert.True(ReferenceEquals(fade, HomeMotion.CurrentBoard(image)));
                Assert.Equal("Opacity", fade.Children.Single().Property);
                Assert.Equal(TimeSpan.FromMilliseconds(100), fade.Children.Single().Duration.TimeSpan);
                Assert.Equal(0d, drift.Y);
                UISettings.SetAnimationsEnabled(false);
                Assert.Equal((1d, 0, 0), (image.Opacity, Storyboard.Count, Listeners()));
                UISettings.SetAnimationsEnabled(true);
                Assert.Equal(0, Storyboard.Count);
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
                HomeMotion.RevealSection(image, 140, 2);
                Assert.Equal((1d, 0d, 0, 0), (image.Opacity, drift.Y, Storyboard.Count, Listeners()));
            }
            finally
            {
                HomeMotion.Stop(image);
                UISettings.SetAnimationsEnabled(true);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            }
        });

        Test("档位与旧存值变化各记一次，效果只响应档位和系统，恢复不重播", () =>
        {
            Reset();
            var changes = 0;
            var owner = new FrameworkElement();
            void OnSavedValueChanged() => changes++;
            HomeMotion.PreferenceChanged += OnSavedValueChanged;
            var regularChanges = 0;
            var watch = new MotionPreferenceWatch(owner, () => regularChanges++);
            watch.Start();
            try
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                Assert.Equal(0, changes);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                Assert.True(watch.AnimationsEnabled && HomeMotion.IsReduced);
                Assert.False(HomeMotion.ConnectedAnimationsEnabled || HomeMotion.DecorativeAnimationsEnabled);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                Assert.Equal(2, changes);
                Assert.Equal(1, regularChanges, "同档切换 GPU 不得通知普通效果");
                Assert.True(HomeMotion.GpuPreferenceEnabled);
                HomeMotion.Reveal(owner);
                UISettings.SetAnimationsEnabled(false);
                Assert.False(HomeMotion.SystemAnimationsEnabled || HomeMotion.AnimationsEnabled || watch.AnimationsEnabled);
                Assert.Equal(UiAnimationLevel.Off, HomeMotion.EffectiveLevel);
                Assert.Equal(UiAnimationLevel.Reduced, HomeMotion.PreferenceLevel);
                Assert.True(HomeMotion.GpuPreferenceEnabled);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                Assert.Equal(UiAnimationLevel.Off, HomeMotion.EffectiveLevel);
                UISettings.SetAnimationsEnabled(true);
                Assert.True(HomeMotion.ConnectedAnimationsEnabled && HomeMotion.DecorativeAnimationsEnabled && HomeMotion.GpuPreferenceEnabled);
                Assert.Equal(3, changes, "系统许可不改写存档");
                Assert.Equal(4, regularChanges, "系统关闭、换档、系统恢复都必须传递");
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                Assert.Equal(4, changes, "换档和旧值同时变化时不能重复通知");
                Assert.Equal(5, regularChanges);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(1d, owner.Opacity);
            }
            finally
            {
                watch.Stop();
                HomeMotion.PreferenceChanged -= OnSavedValueChanged;
                HomeMotion.Stop(owner);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            }
        });
        foreach (var gpu in new[] { false, true })
            Test($"精简货架只播一次短淡入，关闭取消等待和旧完成，GPU {gpu}", () =>
            {
                Reset();
                var root = new FrameworkElement();
                var repeater = new ItemsRepeater { ItemsSourceView = new(4) };
                var rows = Enumerable.Range(0, 4).Select(i => new FrameworkElement { IsLoaded = i < 3 }).ToArray();
                for (var i = 0; i < rows.Length; i++)
                {
                    var child = new FrameworkElement();
                    child.AddVisualChild(rows[i]);
                    repeater.Prepare(i, child);
                }
                try
                {
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
                    HomeMotion.Enter(root, repeater, rows.Length);
                    Assert.Equal(3, Storyboard.Count);
                    var stale = HomeMotion.CurrentBoard(rows[0])!.CapturePostedCompletion();
                    Assert.Equal(1, rows[^1].LoadedSubscriptionCount);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                    Assert.Equal(0, Storyboard.Count);
                    Assert.Equal(0, rows[^1].LoadedSubscriptionCount);
                    HomeMotion.Enter(root, repeater, rows.Length);
                    stale();
                    var fade = Storyboard.Active.Single().Children.Single();
                    Assert.Equal("Opacity", fade.Property);
                    Assert.Equal(TimeSpan.Zero, fade.BeginTime);
                    Assert.Equal(TimeSpan.FromMilliseconds(100), fade.Duration.TimeSpan);
                    Assert.True(ReferenceEquals(rows[0], fade.Target));
                    Storyboard.Advance(35);
                    Assert.True(rows[0].Opacity is > 0 and < 1);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                    rows[^1].RaiseLoaded();
                    HomeMotion.Enter(root, repeater, rows.Length);
                    Assert.Equal(0, Storyboard.Count);
                    Assert.True(rows.All(item => item.Opacity == 1));
                    Assert.Equal(0, root.UnloadedSubscriptionCount);
                    Assert.False(HomeMotion.AnimationsEnabled);
                    Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
                }
                finally
                {
                    HomeMotion.StopEnter(repeater);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                }
            });
        Test("精简页面无错峰与平移，换 GPU 不打断常规页面，旧回调不能覆盖新档", () =>
        {
            Reset();
            var page = new FrameworkElement();
            try
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                HomeMotion.RevealHorizontally(page, 65, 180, -15);
                var old = HomeMotion.CurrentBoard(page)!;
                var stale = old.CapturePostedCompletion();
                var track = old.Children.Single();
                Assert.Null(page.RenderTransform);
                Assert.Equal("Opacity", track.Property);
                Assert.Equal(TimeSpan.Zero, track.BeginTime);
                Assert.Equal(TimeSpan.FromMilliseconds(100), track.Duration.TimeSpan);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                Assert.True(ReferenceEquals(old, HomeMotion.CurrentBoard(page)));
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                Assert.Equal(1d, page.Opacity);
                HomeMotion.RevealHorizontally(page, 65, 180, -15);
                stale();
                Assert.Equal(2, HomeMotion.CurrentBoard(page)!.Children.Count);
            }
            finally
            {
                HomeMotion.Stop(page);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            }
        });
        Test("横向入场的透明度和位移共用延迟与缓动，按原序同时落定", () =>
        {
            Reset();
            var element = new FrameworkElement();
            HomeMotion.RevealHorizontally(element, 65, 160, -12);
            var tracks = Storyboard.Active.Single().Children;
            Assert.Equal(2, tracks.Count);
            Assert.True(ReferenceEquals(element, tracks[0].Target));
            Assert.Equal(("Opacity", 0d, 1d), (tracks[0].Property, tracks[0].From!.Value, tracks[0].To!.Value));
            Assert.True(ReferenceEquals(element.RenderTransform, tracks[1].Target));
            Assert.Equal(("X", -12d, 0d), (tracks[1].Property, tracks[1].From!.Value, tracks[1].To!.Value));
            Assert.True(ReferenceEquals(tracks[0].EasingFunction, tracks[1].EasingFunction));
            Assert.True(tracks.All(track => track.EasingFunction is CubicEase { EasingMode: EasingMode.EaseOut }
                && track.BeginTime == TimeSpan.FromMilliseconds(65) && track.Duration.TimeSpan == TimeSpan.FromMilliseconds(160)
                && !track.EnableDependentAnimation && !track.AutoReverse));
            Storyboard.Advance(65);
            Assert.Equal(0d, element.Opacity);
            Storyboard.Advance(80);
            Assert.Equal(0.875, element.Opacity);
            Assert.Equal(-1.5, ((TranslateTransform)element.RenderTransform!).X);
            Storyboard.Advance(80);
            Assert.Equal(0, Storyboard.Count);
        });

        foreach (var system in new[] { false, true })
            Test("生产页面入场进行中关闭" + (system ? "系统" : "应用") + "动画直接落定", () =>
            {
                Reset();
                var element = new FrameworkElement();
                HomeMotion.Reveal(element, 0, 180, 12);
                var board = Storyboard.Active.Single();
                var stale = board.CapturePostedCompletion();
                Storyboard.Advance(30);
                Assert.True(element.Opacity is > 0 and < 1);
                if (system) UISettings.SetAnimationsEnabled(false);
                else HomeMotion.ApplyPreference(false);
                Assert.Equal(1d, element.Opacity);
                Assert.Equal(0d, ((TranslateTransform)element.RenderTransform!).Y);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, board.CompletionSubscriptionCount);
                Assert.Equal(0, element.UnloadedSubscriptionCount);
                stale();
                Assert.Equal(1d, element.Opacity);
            });

        foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced })
            foreach (var gpu in new[] { false, true })
                Test($"系统关闭后在分派前恢复，旧入场仍落定，下一次主动入场沿用偏好 {level} GPU {gpu}", () =>
                {
                    Reset();
                    var element = new FrameworkElement();
                    try
                    {
                        HomeMotion.ApplyPreference(level, gpu);
                        HomeMotion.Reveal(element, 0, 180, 12);
                        var board = Storyboard.Active.Single();
                        Storyboard.Advance(25);
                        Assert.True(element.Opacity is > 0 and < 1);
                        element.DispatcherQueue.HasThreadAccess = false;
                        UISettings.SetAnimationsEnabled(false);
                        UISettings.SetAnimationsEnabled(true);
                        element.DispatcherQueue.HasThreadAccess = true;
                        element.DispatcherQueue.Drain();
                        Assert.Equal(0, Storyboard.Count);
                        Assert.Null(HomeMotion.CurrentBoard(element));
                        Assert.Equal(1d, element.Opacity);
                        Assert.Equal(0d, (element.RenderTransform as TranslateTransform)?.Y ?? 0);
                        Assert.Equal(0, board.CompletionSubscriptionCount);
                        Assert.Equal(0, element.UnloadedSubscriptionCount);
                        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                        Assert.Equal(level, HomeMotion.EffectiveLevel);
                        Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
                        HomeMotion.Reveal(element);
                        Assert.Equal(1, Storyboard.Count);
                        Assert.False(ReferenceEquals(board, HomeMotion.CurrentBoard(element)));
                    }
                    finally
                    {
                        HomeMotion.Stop(element);
                        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                    }
                });

        Test("生产入场旧完成和系统通知不影响后来重播", () =>
        {
            Reset();
            var element = new FrameworkElement();
            HomeMotion.Reveal(element, 0, 180, 12);
            var stale = Storyboard.Active.Single().CapturePostedCompletion();
            element.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            element.DispatcherQueue.HasThreadAccess = true;
            HomeMotion.Reveal(element, 0, 180, 12);
            element.DispatcherQueue.Drain();
            stale();
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(0d, element.Opacity);
            Storyboard.Advance(180);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("生产入场零时长和平台启动失败保持内容可读", () =>
        {
            Reset();
            var element = new FrameworkElement { Opacity = 0.4, RenderTransform = new TranslateTransform { Y = 8 } };
            HomeMotion.Reveal(element, 0, 0);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, ((TranslateTransform)element.RenderTransform).Y);
            Assert.Equal(0, Storyboard.Count);
            Storyboard.ThrowOnBegin = true;
            HomeMotion.Reveal(element, 0);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, ((TranslateTransform)element.RenderTransform).Y);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
        });

        Test("横向淡入：位移为正从右侧滑入、为负从左侧，纵向不动，落定归零（日历翻月）", () =>
        {
            foreach (var distance in new[] { 8d, -8d })
            {
                Reset();
                var element = new FrameworkElement();
                HomeMotion.RevealHorizontally(element, 0, 150, distance);
                var drift = (TranslateTransform)element.RenderTransform!;
                Assert.Equal(0d, element.Opacity);
                Assert.Equal(distance, drift.X);
                Assert.Equal(0d, drift.Y);
                Storyboard.Advance(75);
                Assert.True(element.Opacity is > 0 and < 1, "淡入中途不透明度应在 0 与 1 之间");
                Assert.True(Math.Abs(drift.X) is > 0 and < 8 && Math.Sign(drift.X) == Math.Sign(distance), "横移途中应停在起点与 0 之间，方向不变");
                Assert.Equal(0d, drift.Y, "横向淡入不该动纵向位移");
                Storyboard.Advance(75);
                Assert.Equal(1d, element.Opacity);
                Assert.Equal(0d, drift.X);
                Assert.Equal(0, Storyboard.Count);
            }
        });

        Test("横向入场不改外层负责的垂直偏移，零时长只归零横移", () =>
        {
            Reset();
            var drift = new TranslateTransform { X = 3, Y = -7 };
            var element = new FrameworkElement { RenderTransform = drift };
            HomeMotion.RevealHorizontally(element, 0, 150, 8);
            var start = (drift.X, drift.Y);
            Storyboard.Advance(150);
            Assert.Equal((8d, -7d), start);
            Assert.Equal((0d, -7d), (drift.X, drift.Y));
            drift.X = 3;
            HomeMotion.RevealHorizontally(element, 0, 0, -8);
            Assert.Equal((0d, -7d), (drift.X, drift.Y));
        });

        Test("横向淡入中途换成纵向淡入：横移先归零，不停在半路", () =>
        {
            Reset();
            var element = new FrameworkElement();
            HomeMotion.RevealHorizontally(element, 0, 150, 8);
            Storyboard.Advance(75);
            HomeMotion.Reveal(element, 0, 150, 6);
            var drift = (TranslateTransform)element.RenderTransform!;
            Assert.Equal(0d, drift.X, "纵向淡入接手后横移没有归零");
            Assert.Equal(6d, drift.Y);
            Assert.Equal(1, Storyboard.Count);
            Storyboard.Advance(150);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, drift.X);
            Assert.Equal(0d, drift.Y);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("一万排的主页只检查开头，收尾不遍历数据，深处晚到的货架立即可读", () =>
        {
            Reset();
            var root = new FrameworkElement();
            var repeater = new ItemsRepeater { ItemsSourceView = new(10_000), ThrowOnCreate = true };
            var rows = Enumerable.Range(0, 10).Select(_ => new FrameworkElement()).ToArray();
            for (var i = 0; i < rows.Length; i++)
            {
                var template = new FrameworkElement();
                template.AddVisualChild(rows[i]);
                repeater.Prepare(i, template);
            }
            try
            {
                HomeMotion.Enter(root, repeater, 10_000);
                Assert.True(repeater.TryGetCount <= 6 && Storyboard.Count is > 0 and <= 6);
                Assert.Equal(0, repeater.CreateCount);
                Assert.Equal(1d, rows[^1].Opacity);
                var distant = new FrameworkElement();
                var target = new FrameworkElement();
                distant.AddVisualChild(target);
                repeater.Prepare(9900, distant);
                Assert.Null(HomeMotion.CurrentBoard(target));
                Assert.Equal(1d, target.Opacity);
                var probes = repeater.TryGetCount;
                HomeMotion.StopEnter(repeater);
                Assert.Equal(probes, repeater.TryGetCount);
                Assert.Equal(0, Storyboard.Count);
                Assert.True(rows.All(row => row.Opacity == 1));
            }
            finally { HomeMotion.StopEnter(repeater); }
        });
        Test("主页数据晚到和重复通知只播一次，回收已播过的同排不会空闪", () =>
        {
            Reset();
            var root = new FrameworkElement();
            var repeater = new ItemsRepeater { ItemsSourceView = new(3) };
            var item = new FrameworkElement();
            var row = new FrameworkElement();
            item.AddVisualChild(row);
            try
            {
                HomeMotion.Enter(root, repeater, 0);
                repeater.Prepare(1, item);
                var first = HomeMotion.CurrentBoard(row);
                Assert.NotNull(first);
                Storyboard.Advance(102);
                var opacity = row.Opacity;
                HomeMotion.Enter(root, repeater, 3);
                Assert.True(ReferenceEquals(first, HomeMotion.CurrentBoard(row)));
                Assert.Equal(opacity, row.Opacity);
                repeater.Clear(1);
                repeater.Prepare(1, item);
                Assert.Null(HomeMotion.CurrentBoard(row));
                Assert.Equal(1d, row.Opacity);
                HomeMotion.StopEnter(repeater);
            }
            finally { HomeMotion.StopEnter(repeater); }
        });
        Test("同轴反复切换从亮度中间值接续，不再从透明起步", () =>
        {
            Reset();
            var target = new FrameworkElement();
            try
            {
                HomeMotion.Reveal(target, 0, 185, 12);
                Storyboard.Advance(50);
                var opacity = target.Opacity;
                var y = ((TranslateTransform)target.RenderTransform!).Y;
                HomeMotion.Reveal(target, 0, 185, 12);
                Assert.Equal(opacity, target.Opacity);
                Assert.Equal(y, ((TranslateTransform)target.RenderTransform!).Y);
                Assert.Equal(1, Storyboard.Count);
                Storyboard.Advance(185);
                Assert.Equal(1d, target.Opacity);
                Assert.Equal(0d, ((TranslateTransform)target.RenderTransform!).Y);
            }
            finally { HomeMotion.Stop(target); }
        });
        Test("货架只动画已实现模板，缺目标不强制实现且回收取消等待", () =>
        {
            Reset();
            var root = new FrameworkElement();
            var repeater = new ItemsRepeater { ItemsSourceView = new(10_000) };
            var directChild = new FrameworkElement();
            var target = new FrameworkElement { IsLoaded = false };
            directChild.AddVisualChild(target);
            repeater.Prepare(0, directChild);
            repeater.Prepare(1, new FrameworkElement());
            HomeMotion.Enter(root, repeater, 3);
            Assert.Equal(3, repeater.TryGetCount);
            Assert.Equal(1, target.LoadedSubscriptionCount);
            Assert.Equal(0d, ((TranslateTransform?)directChild.RenderTransform)?.Y ?? 0);
            repeater.Clear(0);
            Assert.Equal(0, target.LoadedSubscriptionCount);
            Assert.Equal(0, target.UnloadedSubscriptionCount);
            target.RaiseLoaded();
            Assert.Equal(0, Storyboard.Count);
            HomeMotion.StopEnter(repeater);
        });

        Test("页面离树取消货架入场与待加载事件，后续实现不再播放", () =>
        {
            Reset();
            var root = new FrameworkElement();
            var repeater = new ItemsRepeater { ItemsSourceView = new(2) };
            var directChild = new FrameworkElement();
            var target = new FrameworkElement { IsLoaded = false };
            directChild.AddVisualChild(target);
            repeater.Prepare(0, directChild);
            HomeMotion.Enter(root, repeater, 2);
            Assert.Equal(1, target.LoadedSubscriptionCount);
            root.RaiseUnload();
            Assert.Equal(0, target.LoadedSubscriptionCount);
            var later = new FrameworkElement();
            later.AddVisualChild(new FrameworkElement());
            repeater.Prepare(1, later);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, root.UnloadedSubscriptionCount);
        });

        Test("动画关闭不登记等加载入场；重新开启只作用于新调用", () =>
        {
            Reset();
            var root = new FrameworkElement();
            var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
            var directChild = new FrameworkElement();
            var target = new FrameworkElement { IsLoaded = false };
            directChild.AddVisualChild(target);
            repeater.Prepare(0, directChild);
            HomeMotion.ApplyPreference(false);
            HomeMotion.Enter(root, repeater, 1);
            Assert.Equal(0, target.LoadedSubscriptionCount);
            HomeMotion.ApplyPreference(true);
            target.RaiseLoaded();
            Assert.Equal(0, Storyboard.Count);
            HomeMotion.Enter(root, repeater, 1);
            Assert.Equal(1, Storyboard.Count);
            HomeMotion.StopEnter(repeater);
            Assert.Equal(0, Storyboard.Count);
        });
        foreach (var background in new[] { false, true })
            Test($"待Loaded货架系统关闭{(background ? "后台通知" : "即时通知")}撤销旧入场，恢复不重播", () =>
            {
                Reset();
                var root = new FrameworkElement();
                var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
                var child = new FrameworkElement();
                var target = new FrameworkElement { IsLoaded = false };
                child.AddVisualChild(target);
                repeater.Prepare(0, child);
                HomeMotion.Enter(root, repeater, 1);
                Assert.Equal(1, target.LoadedSubscriptionCount);
                target.DispatcherQueue.HasThreadAccess = !background;
                UISettings.SetAnimationsEnabled(false);
                UISettings.SetAnimationsEnabled(true);
                target.DispatcherQueue.Drain();
                Assert.Equal(0, target.LoadedSubscriptionCount);
                Assert.Equal(0, target.UnloadedSubscriptionCount);
                Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                target.RaiseLoaded();
                Assert.Equal(0, Storyboard.Count);
                HomeMotion.StopEnter(repeater);
            });
        Test("回收旧等待后新模板的Loaded不被旧系统通知取消", () =>
        {
            Reset();
            var root = new FrameworkElement();
            var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
            var child = new FrameworkElement();
            var target = new FrameworkElement { IsLoaded = false };
            child.AddVisualChild(target);
            repeater.Prepare(0, child);
            HomeMotion.Enter(root, repeater, 1);
            target.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            repeater.Clear(0);
            UISettings.SetAnimationsEnabled(true);
            repeater.Prepare(0, child);
            Assert.Equal(1, target.LoadedSubscriptionCount);
            target.DispatcherQueue.Drain();
            Assert.Equal(1, target.LoadedSubscriptionCount);
            target.RaiseLoaded();
            Assert.Equal(1, Storyboard.Count);
            HomeMotion.StopEnter(repeater);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
        });
        foreach (var after in new[] { false, true })
            Test($"待Loaded系统观察{(after ? "注册后" : "注册前")}异常清理票据和旧Loaded", () =>
            {
                Reset();
                var root = new FrameworkElement();
                var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
                var child = new FrameworkElement();
                var target = new FrameworkElement { IsLoaded = false };
                child.AddVisualChild(target);
                repeater.Prepare(0, child);
                UISettings.ThrowOnAdd = !after;
                UISettings.ThrowAfterAdd = after;
                HomeMotion.Enter(root, repeater, 1);
                Assert.Equal(0, target.LoadedSubscriptionCount);
                Assert.Equal(0, target.UnloadedSubscriptionCount);
                Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                UISettings.ThrowOnAdd = UISettings.ThrowAfterAdd = false;
                target.RaiseLoaded();
                Assert.Equal(0, Storyboard.Count);
                HomeMotion.StopEnter(repeater);
            });
        foreach (var after in new[] { false, true })
            Test($"待Loaded系统观察退订{(after ? "后" : "前")}异常仍撤销本地票据", () =>
            {
                Reset();
                var root = new FrameworkElement();
                var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
                var child = new FrameworkElement();
                var target = new FrameworkElement { IsLoaded = false };
                child.AddVisualChild(target);
                repeater.Prepare(0, child);
                HomeMotion.Enter(root, repeater, 1);
                var posted = UISettings.Created.First(settings => settings.SubscriptionCount > 0).CapturePostedEvent();
                UISettings.ThrowOnRemove = !after;
                UISettings.ThrowAfterRemove = after;
                HomeMotion.StopEnter(repeater);
                Assert.Equal(0, target.LoadedSubscriptionCount);
                Assert.Equal(0, target.UnloadedSubscriptionCount);
                Assert.Equal(after ? 0 : 1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
                posted();
                target.RaiseLoaded();
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(1d, target.Opacity);
                UISettings.EndFaultFixture();
            });
        foreach (var waiting in new[] { false, true })
            Test($"入场控件离树时先前的处理器已重挂，旧离树回调不能打断下一次入场，待加载 {waiting}", () =>
            {
                Reset();
                var root = new FrameworkElement();
                var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
                var child = new FrameworkElement();
                var target = new FrameworkElement { IsLoaded = !waiting };
                void Reload(object sender, RoutedEventArgs args)
                {
                    target.Unloaded -= Reload;
                    HomeMotion.Stop(target);
                    target.RaiseLoaded();
                    HomeMotion.Reveal(target, 0);
                }
                target.Unloaded += Reload;
                child.AddVisualChild(target);
                repeater.Prepare(0, child);
                try
                {
                    HomeMotion.Enter(root, repeater, 1);
                    Assert.Equal(1, Listeners());
                    var stale = HomeMotion.CurrentBoard(target)?.CapturePostedCompletion();
                    target.RaiseUnload();
                    stale?.Invoke();
                    Assert.Equal(1, Storyboard.Count);
                    Assert.Equal(1, Listeners());
                    Assert.Equal(1, target.UnloadedSubscriptionCount);
                    Storyboard.Advance(500);
                    Assert.Equal(1d, target.Opacity);
                    Assert.Equal(0, target.UnloadedSubscriptionCount);
                    Assert.Equal(0, Listeners());
                }
                finally { HomeMotion.StopEnter(repeater); }
            });

        Test("主页退订失败后再次停止可清理原生回调", () =>
        {
            Reset();
            var item = new FrameworkElement();
            try
            {
                HomeMotion.Reveal(item, 0);
                UISettings.ThrowOnRemove = true;
                HomeMotion.Stop(item);
                Assert.Equal(1, Listeners());
                UISettings.ThrowOnRemove = false;
                HomeMotion.Stop(item);
                Assert.Equal(0, Listeners());
                Assert.Equal(0, Storyboard.Count);
            }
            finally { UISettings.EndFaultFixture(); }
        });

        foreach (var waiting in new[] { false, true })
            foreach (var failure in new[] { false, true })
                Test($"主页入场退场后系统通知不持有控件，待加载 {waiting}，拒绝退订 {failure}", () =>
                {
                    Reset();
                    try
                    {
                        var (weak, drain) = LeaveEntrance(waiting, failure);
                        Assert.Equal(failure ? 1 : 0, Listeners());
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        Assert.False(weak.IsAlive, "未出队或被系统保留的通知仍持有入场控件");
                        drain();
                        Assert.Equal(0, Storyboard.Count);
                    }
                    finally { UISettings.EndFaultFixture(); }
                });

        Test("同一货架反复入场时，退订持续失败不叠挂，系统恢复后只有一套时钟", () =>
        {
            Reset();
            var target = new FrameworkElement();
            try
            {
                HomeMotion.Reveal(target, 0);
                var stale = UISettings.Created.Single(settings => settings.SubscriptionCount == 1).CapturePostedEvent();
                UISettings.ThrowOnRemove = true;
                for (var i = 0; i < 4; i++)
                {
                    HomeMotion.Stop(target);
                    HomeMotion.Reveal(target, 0);
                    Assert.Equal(1, Listeners());
                    Assert.Equal(0, Storyboard.Count);
                    Assert.Equal(1d, target.Opacity);
                }
                UISettings.ThrowOnRemove = false;
                HomeMotion.Reveal(target, 0);
                stale();
                Assert.Equal(1, Storyboard.Count);
                Assert.Equal(1, Listeners());
                Storyboard.Advance(500);
                Assert.Equal(0, Listeners());
                Assert.Equal(0, target.UnloadedSubscriptionCount);
            }
            finally
            {
                UISettings.ThrowOnRemove = false;
                HomeMotion.Stop(target);
                UISettings.EndFaultFixture();
            }
        });

        Test("主页单个时钟停止时报宿主异常，不阻断其余入场和档位通知", () =>
        {
            Reset();
            var items = new[] { new FrameworkElement(), new FrameworkElement() };
            var calls = 0;
            void Notify() => calls++;
            HomeMotion.LevelChanged += Notify;
            try
            {
                foreach (var item in items) HomeMotion.Reveal(item, 0);
                Storyboard.Advance(40);
                foreach (var board in Storyboard.Active) board.StopFailure = new System.Runtime.InteropServices.COMException();
                HomeMotion.ApplyPreference(false);
                Assert.Equal(1, calls);
                Assert.Equal(0, Listeners());
                Assert.Equal(0, Storyboard.Count);
                foreach (var item in items)
                {
                    Assert.Equal(1d, item.Opacity);
                    Assert.Equal(0d, ((TranslateTransform)item.RenderTransform!).Y);
                    Assert.Equal(0, item.UnloadedSubscriptionCount);
                }
            }
            finally
            {
                HomeMotion.LevelChanged -= Notify;
                foreach (var board in Storyboard.Begun) board.StopFailure = null;
                foreach (var item in items) HomeMotion.Stop(item);
                HomeMotion.ApplyPreference(true);
            }
        });
    }

    private static int Listeners() => UISettings.Created.Sum(settings => settings.SubscriptionCount);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference Target, Action Drain) LeaveEntrance(bool waiting, bool failure)
    {
        var root = new FrameworkElement();
        var repeater = new ItemsRepeater { ItemsSourceView = new(1) };
        var child = new FrameworkElement();
        var target = new FrameworkElement { IsLoaded = !waiting };
        child.AddVisualChild(target);
        repeater.Prepare(0, child);
        HomeMotion.Enter(root, repeater, 1);
        var queue = target.DispatcherQueue;
        Assert.Equal(1, Listeners());
        if (!failure)
        {
            queue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(1, queue.PendingCount);
        }
        UISettings.ThrowOnRemove = failure;
        HomeMotion.StopEnter(repeater);
        Assert.Equal(0, target.LoadedSubscriptionCount);
        Assert.Equal(0, target.UnloadedSubscriptionCount);
        Assert.Equal(0, Storyboard.Count);
        Storyboard.Begun.Clear(); // 模拟时钟的历史清单本身也持有控件。
        return (new WeakReference(target), queue.Drain);
    }

    private static void Reset()
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
    }
}
