using Momoka.Diagnostics;
using Momoka.Shell;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class Program
{
    private static int Main()
    {
        Test("启用状态不再挂系统固定时长过渡，静止时没有动画", () => With(fixture =>
        {
            Assert.True(fixture.Motion.HasTransitions);
            Assert.Equal(0, fixture.List.ItemContainerTransitions!.Count);
            fixture.AssertClean();
        }));
        Test("隐藏缓存分组的全局LayoutUpdated不重复写Height或触发布局循环", () => With(fixture =>
        {
            fixture.Section.IsVisible = false;
            var writes = fixture.Surface.SetValueCalls;
            for (var index = 0; index < 100; index++) fixture.List.RaiseLayout();
            Assert.Equal(writes, fixture.Surface.SetValueCalls);
            fixture.AssertClean();
        }));
        Test("滚动和无关布局不重复读取未变化的设置行位置", () => With(fixture =>
        {
            fixture.Layout();
            var targets = fixture.AllVisuals.Select(visual => visual.Target).ToArray();
            var reads = targets.Sum(target => target.TransformReads);
            for (var index = 0; index < 100; index++)
            {
                fixture.Surface.LayoutY -= index % 2 == 0 ? 18 : -18;
                fixture.List.RaiseLayout();
            }
            var repeated = targets.Sum(target => target.TransformReads) - reads;
            Console.WriteLine($"设置滚动：4 行、100 次全局布局，额外位置测量 {repeated} 次");
            Assert.Equal(0, repeated, "仅移动祖先视口不应重测设置行");
            fixture.AssertClean();
        }));
        Test("行高度变化即使整卡总高度相同仍更新下一次动画起点", () => With(fixture =>
        {
            fixture.Layout();
            fixture.SetHeight(fixture.Parent, 70);
            fixture.Visual(fixture.Parent).Target.Resize(fixture.List.ActualWidth, 70);
            fixture.SetHeight(fixture.Tail, 30);
            fixture.Visual(fixture.Tail).Target.Resize(fixture.List.ActualWidth, 30);
            fixture.Layout();
            var before = fixture.Visual(fixture.Tail).Container.LayoutY;
            fixture.RemoveDependencies();
            var board = fixture.Start();
            var drift = (TransformGroup)fixture.Visual(fixture.Tail).Target.RenderTransform!;
            Assert.Equal(before - fixture.Visual(fixture.Tail).Container.LayoutY, ((TranslateTransform)drift.Children.Last()).Y);
            Assert.True(board.Children.Any(animation => animation.Property == "Y"));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("初次布局晚到的行容器仍纳入下一次动画快照", () => With(fixture =>
        {
            var tail = fixture.Visual(fixture.Tail);
            fixture.List.RemoveContainer(fixture.Tail);
            fixture.Reattach();
            fixture.List.RaiseLayout();
            fixture.List.SetContainer(fixture.Tail, tail.Container);
            fixture.List.RaiseLayout();
            fixture.RemoveDependencies();
            fixture.Start();
            Assert.Equal(1d, tail.Target.Opacity, "已实现的保留行不能误作新行淡入");
            Assert.True(tail.Target.RenderTransform is TransformGroup);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("静止淡出副本的全局布局通知不重建Clip或反复安排Popup", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            var popup = Popup.Created.Single();
            var canvas = (Canvas)popup.Child!;
            // The board first locks the card to its starting height; one geometry notification
            // updates that slice. Identical later layout notifications must then be no-ops.
            fixture.List.RaiseLayout();
            var clip = canvas.Clip;
            var writes = fixture.Surface.SetValueCalls;
            for (var index = 0; index < 100; index++) fixture.List.RaiseLayout();
            Assert.True(ReferenceEquals(clip, canvas.Clip));
            Assert.Equal(writes, fixture.Surface.SetValueCalls);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("关闭动画的首次构造和后续数据更新均即时落定", () =>
        {
            using var fixture = new MotionFixture(enabled: false);
            fixture.RemoveDependencies();
            fixture.Layout();
            Assert.False(fixture.Motion.HasTransitions);
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            fixture.AssertClean();
        });
        Test("同步删除从属数据，不替换 Rows、上级行、容器或偏好", () => With(fixture =>
        {
            var rows = fixture.Section.Rows;
            var parent = fixture.Visual(fixture.Parent);
            fixture.RemoveDependencies();
            Assert.Equal(2, rows.Count);
            Assert.True(ReferenceEquals(rows, fixture.Section.Rows));
            Assert.True(ReferenceEquals(rows, fixture.List.ItemsSource));
            Assert.True(ReferenceEquals(parent, fixture.Visual(fixture.Parent)));
            Assert.Equal(73, fixture.QualityPreference);
            Assert.Equal(2, fixture.CompressionPreference);
            Assert.True(fixture.Motion.IsAnimating, "排队期间也算未落定");
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("删除淡出、保留行补位与裁切边界全为160ms，同时开始且没有依赖布局的轨道", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            var board = fixture.Start();
            Assert.True(board.Children.Any(animation => animation.Target is ContentPresenter && animation.Property == "Opacity" && animation.To == 0));
            Assert.True(board.Children.Any(animation => animation.Target is TranslateTransform && animation.Property == "Y"));
            var clip = fixture.Surface.Clip!;
            Assert.True(clip.Transform is TranslateTransform { Y: 102 });
            Assert.True(board.Children.Any(animation => ReferenceEquals(animation.Target, clip.Transform) && animation.Property == "Y"));
            Assert.True(board.Children.All(animation => animation.Duration.TimeSpan.TotalMilliseconds == 160 && animation.BeginTime == TimeSpan.Zero));
            Assert.True(board.Children.All(animation => animation.EasingFunction?.EasingMode == EasingMode.EaseOut));
            Assert.True(board.Children.All(animation => animation.Property != "Height" && !animation.EnableDependentAnimation));
            Assert.Equal(1, Storyboard.Count);
        }));
        Test("删除动画159ms仍在走，160ms由Completed真实落定而非timer", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            var board = fixture.Start();
            Storyboard.Advance(159);
            Assert.True(fixture.Motion.IsAnimating);
            Assert.Equal(1, Storyboard.Count);
            Storyboard.Advance(1);
            fixture.AssertClean();
            Assert.Equal(0, board.CompletionSubscriptionCount);
        }));
        Test("恢复数据当场可用，新行从透明到不透明在同一160ms落定", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            Assert.Equal(4, fixture.Section.Rows.Count);
            Assert.True(fixture.Motion.IsAnimating);
            var board = fixture.Start();
            var quality = fixture.Visual(fixture.Quality).Target;
            Assert.Equal(0d, quality.Opacity);
            Assert.True(board.Children.Any(animation => ReferenceEquals(animation.Target, quality) && animation.Property == "Opacity" && animation.From == 0 && animation.To == 1));
            Storyboard.Advance(80);
            Assert.True(quality.Opacity > 0 && quality.Opacity < 1);
            Assert.True(fixture.Motion.IsAnimating);
            Storyboard.Advance(80);
            fixture.AssertClean();
        }));
        Test("副本准备时间覆盖创建、模板实现和禁用子树，下一次展开和精简收起不沿用旧回执", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            var motion = fixture.Motion;
            var work = motion.LastCopyPreparation;
            Assert.True(work.Within(motion.LastLayoutAt, motion.LastBeganAt));
            Assert.Equal(7, work.Elements);
            Assert.False((work with { Elements = 0 }).Within(motion.LastLayoutAt, motion.LastBeganAt));
            Assert.False((work with { StartedAt = motion.LastLayoutAt - 1 }).Within(motion.LastLayoutAt, motion.LastBeganAt));
            Assert.False((work with { OpenedAt = work.StartedAt - 1 }).Within(motion.LastLayoutAt, motion.LastBeganAt));
            Assert.False((work with { RealizedAt = work.OpenedAt - 1 }).Within(motion.LastLayoutAt, motion.LastBeganAt));
            Assert.False((work with { ReadyAt = work.RealizedAt - 1 }).Within(motion.LastLayoutAt, motion.LastBeganAt));
            Assert.False(work.Within(motion.LastLayoutAt, work.ReadyAt - 1));
            fixture.Finish();
            Assert.Equal(work, motion.LastCopyPreparation);
            fixture.RestoreDependencies();
            fixture.Finish();
            Assert.Equal(default(SettingsRowsMotion.CopyPreparation), motion.LastCopyPreparation);
            HomeMotion.SetExecution(true, false);
            fixture.RemoveDependencies();
            fixture.Finish();
            Assert.Equal(default(SettingsRowsMotion.CopyPreparation), motion.LastCopyPreparation);
            fixture.AssertClean();
        }));
        Test("淡出首帧只摆放一次，逐节点只取一次子项数且根与后代均不能交互", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.List.DispatcherQueue.Drain();
            var popup = Popup.Created.Single();
            var canvas = (Canvas)popup.Child!;
            Assert.True(popup.IsOpen && !popup.IsHitTestVisible && !popup.IsTabStop);
            Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(popup));
            Assert.Equal(2, canvas.Children.Count);
            var nodes = Descendants(canvas).OfType<UIElement>().ToArray();
            Assert.Equal(7, nodes.Length);
            foreach (var node in nodes)
            {
                Assert.Equal(1, node.ChildrenReads);
                Assert.False(node.IsHitTestVisible || node.IsTabStop);
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(node));
            }
            Assert.True(canvas.Children.OfType<ContentPresenter>().All(copy => copy.CanvasWrites == 2));
            Assert.Equal(51d, ((ContentPresenter)canvas.Children[0]).LayoutY);
            Assert.Equal(102d, ((ContentPresenter)canvas.Children[1]).LayoutY);
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.List.RaiseLayout();
            Assert.True(canvas.Children.OfType<ContentPresenter>().All(copy => copy.CanvasWrites == 2));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("淡出副本与真实控件分开且所有子节点不命中、不tab、不进control树", () => With(fixture =>
        {
            var original = fixture.Visual(fixture.Quality);
            fixture.RemoveDependencies();
            fixture.Start();
            Assert.False(fixture.List.VisualChildren.Contains(original.Container));
            var popup = Popup.Created.Single();
            Assert.True(popup.IsOpen);
            Assert.False(fixture.Page.VisualChildren.Contains(popup), "不改父页面布局树");
            var canvas = (Canvas)popup.Child!;
            Assert.Equal(2, canvas.Children.Count);
            foreach (var element in Descendants(canvas).OfType<UIElement>())
            {
                Assert.False(element.IsHitTestVisible);
                Assert.False(element.IsTabStop);
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(element));
            }
            foreach (var source in new[] { fixture.Quality, fixture.Compression })
            {
                var snapshot = canvas.Children.OfType<ContentPresenter>().Select(copy => copy.Content)
                    .OfType<TestRow>().Single(row => row.Label == source.Label);
                Assert.False(ReferenceEquals(source, snapshot), "淡出模板不能继续绑定原行");
            }
            Assert.True(canvas.Children.OfType<ContentPresenter>().All(copy => ReferenceEquals(copy.ContentTemplateSelector, fixture.List.ItemTemplateSelector)));
            Assert.Equal(fixture.List.ActualTheme, popup.RequestedTheme);
            Storyboard.Advance(80);
            Assert.True(canvas.Children.All(copy => copy.Opacity > 0 && copy.Opacity < 1));
            Storyboard.Advance(80);
            fixture.AssertClean();
        }));
        Test("上级开关一直全透明度、可命中、可tab，补位只动模板根", () => With(fixture =>
        {
            var parent = fixture.Visual(fixture.Parent);
            var tail = fixture.Visual(fixture.Tail);
            fixture.RemoveDependencies();
            fixture.Start();
            Assert.Equal(1d, parent.Target.Opacity);
            Assert.Null(parent.Target.RenderTransform);
            Assert.True(parent.Target.IsHitTestVisible && parent.Target.IsTabStop);
            Assert.True(ReferenceEquals(parent, fixture.Visual(fixture.Parent)));
            Assert.Null(tail.Container.RenderTransform);
            Assert.True(double.IsNaN(tail.Container.Height));
            Assert.NotNull(tail.Target.RenderTransform);
            Assert.True(ReferenceEquals(tail.Container, fixture.List.ContainerFromItem(fixture.Tail)));
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var gpu in new[] { false, true })
            Test($"完整档批量收起后，下一次常规布局已有连续淡出副本，GPU {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, gpu);
                fixture.RemoveDependencies();
                var observed = false;
                var queue = fixture.List.DispatcherQueue;
                queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    fixture.Layout();
                    observed = true;
                    Assert.True(Popup.Created.SingleOrDefault() is { IsOpen: true, Child: Canvas }, "首批布局只剩空卡片，副本尚未出现");
                    var copies = (Canvas)Popup.Created.Single().Child!;
                    Assert.Equal(2, copies.Children.Count);
                    Assert.True(copies.Children.OfType<ContentPresenter>().All(copy => copy.Opacity == 1 && !copy.IsHitTestVisible));
                    Assert.Equal(102d, FrameworkElement.DriftY(fixture.Following.RenderTransform));
                    Assert.Equal(102d, FrameworkElement.DriftY(fixture.Visual(fixture.Tail).Target.RenderTransform));
                });
                queue.Drain();
                Assert.True(observed);
                Assert.Equal(0, Storyboard.Begun.Count);
                Assert.Equal(0, fixture.Motion.LastOpacityCount);
                Assert.True(fixture.Motion.IsAnimating);
                Assert.Equal(0L, fixture.Motion.LastBeganAt);
                var pending = CompositionTarget.CapturePending();
                pending();
                pending();
                Assert.Equal(0, CompositionTarget.Observers);
                Assert.Equal(0, Storyboard.Begun.Count);
                Assert.Equal(0, fixture.Motion.LastOpacityCount);
                Assert.Equal(1, queue.PendingCount);
                Assert.True(fixture.Motion.IsAnimating);
                queue.Drain();
                Assert.Equal(2, Storyboard.Active.Single().Children.Count(t => t.Property == "Opacity"));
                Assert.Equal(1, Storyboard.Begun.Count);
                fixture.Finish();
                fixture.AssertClean();
            }));
        Test("同一轮连续删除只排一份工作并基于最终Rows布局", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            Assert.Equal(1, fixture.List.DispatcherQueue.PendingCount);
            fixture.Start();
            Assert.Equal(1, Storyboard.Begun.Count);
            Assert.Equal(2, ((Canvas)Popup.Created.Single().Child!).Children.Count);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("同轮关开关开净结果相同不闪烁、不制造假淡入淡出", () => With(fixture =>
        {
            var parent = fixture.Visual(fixture.Parent);
            fixture.RemoveDependencies();
            fixture.RestoreDependencies();
            fixture.RemoveDependencies();
            fixture.RestoreDependencies();
            Assert.True(fixture.Motion.IsAnimating);
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            Assert.Equal(0, Popup.Created.Count);
            Assert.True(ReferenceEquals(parent, fixture.Visual(fixture.Parent)));
            fixture.AssertClean();
        }));
        Test("同轮恢复新实例但标签类型相同视为同一可见行不多播", () => With(fixture =>
        {
            fixture.Section.Rows.Remove(fixture.Quality);
            var replacement = new TestRow(fixture.Quality.Label);
            fixture.Section.Rows.Insert(1, replacement);
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            Assert.Equal(0, Popup.Created.Count);
            Assert.Equal(1d, fixture.Visual(replacement).Target.Opacity);
            fixture.AssertClean();
        }));
        foreach (var mixed in new[] { false, true })
            Test($"拒绝复制的行仍交还焦点和补位，混合安全行 {mixed}", () => With(fixture =>
            {
                fixture.Motion.Suspend();
                var excluded = new OtherTestRow(fixture.Quality.Label);
                SettingRow next = mixed ? fixture.Compression : new OtherTestRow(fixture.Compression.Label);
                fixture.Section.Rows[1] = excluded;
                fixture.Section.Rows[2] = next;
                fixture.Layout();
                fixture.Motion.Resume();
                var root = fixture.List.XamlRoot!;
                var parent = new Control { XamlRoot = root };
                var editing = new Control { XamlRoot = root };
                var removed = fixture.Visual(excluded).Target;
                fixture.Visual(fixture.Parent).Target.AddVisualChild(parent);
                removed.AddVisualChild(editing);
                root.Focused = editing;
                fixture.Section.Rows.Remove(excluded);
                Assert.True(ReferenceEquals(parent, root.Focused));
                fixture.Section.Rows.Remove(next);
                var board = fixture.Start();
                Assert.True(board.Children.Any(track => track.Property == "Y"));
                Assert.Equal(mixed ? 1 : 0, fixture.Motion.LastGhostCount);
                Assert.Equal(mixed ? 1 : 0, Popup.Created.Count);
                Assert.Equal(0, removed.SizeSubscriptionCount);
                if (mixed)
                {
                    var copy = ((Canvas)Popup.Created.Single().Child!).Children.OfType<ContentPresenter>().Single();
                    Assert.True(copy.Content is TestRow row && row.Label == next.Label && !ReferenceEquals(row, next));
                    Storyboard.Advance(40);
                    var opacity = copy.Opacity;
                    Assert.True(opacity is > 0 and < 1);
                    fixture.Section.Rows.Insert(1, excluded);
                    fixture.Section.Rows.Insert(2, next);
                    fixture.Start();
                    Assert.Equal(0d, fixture.Visual(excluded).Target.Opacity);
                    Assert.Equal(opacity, fixture.Visual(next).Target.Opacity);
                }
                else Assert.Equal(default(SettingsRowsMotion.CopyPreparation), fixture.Motion.LastCopyPreparation);
                fixture.Finish();
                Assert.True(ReferenceEquals(parent, root.Focused));
                fixture.AssertClean();
            }));
        Test("同标签不同类型不能误复用，等高替换仍有真实淡入淡出", () => With(fixture =>
        {
            fixture.Section.Rows[1] = new OtherTestRow(fixture.Quality.Label);
            var board = fixture.Start();
            Assert.False(board.Children.Any(animation => animation.Property == "Height"));
            Assert.True(board.Children.Any(animation => animation.Property == "Opacity" && animation.To == 1));
            Assert.True(board.Children.Any(animation => animation.Target is ContentPresenter && animation.To == 0));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("集合Move同步排序，只补位不淡变、不制造删除副本", () => With(fixture =>
        {
            fixture.Section.Rows.Move(3, 1);
            Assert.True(ReferenceEquals(fixture.Tail, fixture.Section.Rows[1]));
            var board = fixture.Start();
            Assert.True(board.Children.All(animation => animation.Property == "Y"));
            Assert.Equal(0, Popup.Created.Count);
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var reduced in new[] { false, true })
        foreach (var gpu in new[] { false, true })
        foreach (var layoutFirst in new[] { false, true })
            Test($"反向首布局不把新行先画成全亮，精简 {reduced} GPU {gpu} 先布局 {layoutFirst}", () => With(fixture =>
            {
                HomeMotion.SetExecution(reduced, gpu);
                Storyboard.IndependentValuesRemainLocal = true;
                fixture.RemoveDependencies();
                fixture.Start();
                var start = fixture.Motion.LastBeganAt;
                Storyboard.Advance(reduced ? 25 : 40);
                fixture.RestoreDependencies();
                if (layoutFirst)
                {
                    fixture.Layout();
                    Assert.Equal(reduced ? 0 : 0.421875, fixture.Visual(fixture.Quality).Target.Opacity);
                }
                CompositionTarget.RenderAt(start, reduced ? 50 : 80);
                if (!layoutFirst) fixture.Layout();
                var target = fixture.Visual(fixture.Quality).Target;
                var expected = reduced ? 0 : 0.125;
                Assert.Equal(expected, target.Opacity);
                Assert.Equal(expected, fixture.Visual(fixture.Compression).Target.Opacity);
                Assert.Equal(1d, fixture.Visual(fixture.Parent).Target.Opacity);
                Assert.Equal(1d, fixture.Visual(fixture.Tail).Target.Opacity);
                var writes = target.SetValueCalls;
                for (var i = 0; i < 50; i++) fixture.List.RaiseLayout();
                Assert.Equal(writes, target.SetValueCalls);
                Assert.Equal(1, Storyboard.Begun.Count);
                fixture.Start();
                Assert.Equal(expected, fixture.Motion.AddedFromOpacity!.Value);
                Assert.Equal(expected, target.Opacity);
                fixture.Finish();
                fixture.AssertClean();
                Assert.True(ReferenceEquals(DependencyProperty.UnsetValue, target.ReadLocalValue(UIElement.OpacityProperty)));
            }));
        foreach (var suspend in new[] { false, true })
            Test($"反向首布局后中断会撤回临时透明度，挂起 {suspend}", () => With(fixture =>
            {
                fixture.RemoveDependencies();
                fixture.Start();
                Storyboard.Advance(40);
                fixture.RestoreDependencies();
                fixture.Layout();
                var target = fixture.Visual(fixture.Quality).Target;
                Assert.Equal(0.421875, target.Opacity);
                if (suspend) fixture.Motion.Suspend();
                else UISettings.SetAnimationsEnabled(false);
                fixture.List.DispatcherQueue.Drain();
                Assert.Equal(1, Storyboard.Begun.Count);
                Assert.True(ReferenceEquals(DependencyProperty.UnsetValue, target.ReadLocalValue(UIElement.OpacityProperty)));
                fixture.AssertClean();
            }));
        Test("临时透明度撤回到原模板的本地值", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            Storyboard.Advance(40);
            fixture.RestoreDependencies();
            var container = new Grid();
            var target = new Grid { Opacity = 0.8 };
            container.AddVisualChild(target);
            fixture.List.SetContainer(fixture.Quality, container);
            fixture.List.RaiseLayout();
            Assert.Equal(0.421875, target.Opacity);
            fixture.Motion.Stop();
            Assert.Equal(0.8, target.Opacity);
            fixture.List.RemoveContainer(fixture.Quality);
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var duringTurn in new[] { false, true })
            Test($"反向透明度写回时重入挂起不再强制布局或恢复临时高度，交接中 {duringTurn}", () => With(fixture =>
            {
                fixture.RemoveDependencies();
                fixture.Start();
                var start = fixture.Motion.LastBeganAt;
                Storyboard.Advance(40);
                fixture.RestoreDependencies();
                fixture.Layout();
                var target = fixture.Visual(fixture.Quality).Target;
                var token = target.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) => fixture.Motion.Suspend());
                var layouts = fixture.LayoutReads;
                try
                {
                    if (duringTurn) CompositionTarget.RenderAt(start, 80);
                    fixture.List.DispatcherQueue.Drain();
                    Assert.False(fixture.Motion.HasTransitions);
                    Assert.Equal(layouts, fixture.LayoutReads);
                    fixture.AssertClean();
                }
                finally { target.UnregisterPropertyChangedCallback(UIElement.OpacityProperty, token); }
            }));
        Test("运行中反向恢复从当前高度补位，不从旧终点跳回", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            var first = fixture.Start();
            Storyboard.Advance(80);
            var height = fixture.Motion.VisibleHeight;
            Assert.Equal(125.75, height);
            var tailY = FrameworkElement.DriftY(fixture.Visual(fixture.Tail).Target.RenderTransform);
            fixture.RestoreDependencies();
            Assert.True(fixture.Motion.IsAnimating);
            Assert.Equal(height, fixture.Surface.Height);
            var second = fixture.Start();
            Assert.False(ReferenceEquals(first, second));
            Assert.Equal(height, fixture.Motion.VisibleHeight);
            Assert.Equal(-89.25, second.Children.Single(animation => ReferenceEquals(animation.Target, fixture.Surface.Clip!.Transform)).From!.Value);
            Assert.True(Math.Abs(FrameworkElement.DriftY(fixture.Visual(fixture.Tail).Target.RenderTransform) - (tailY - 102)) < 0.001);
            Assert.Equal(0, first.CompletionSubscriptionCount);
            Assert.Equal(1, Storyboard.Count);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("删除副本仍在淡出时反向恢复，新行从正在显示的透明度接续", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            Storyboard.Advance(40);
            var copy = ((Canvas)Popup.Created.Single().Child!).Children.OfType<ContentPresenter>()
                .Single(copy => copy.Content is TestRow row && row.Label == fixture.Quality.Label);
            var shown = copy.Opacity;
            Assert.True(shown is > 0 and < 1);
            fixture.RestoreDependencies();
            var reopening = fixture.Start();
            var restored = fixture.Visual(fixture.Quality).Target;
            Assert.Equal(shown, restored.Opacity, "反向时不能丢掉正在淡出的副本进度");
            Assert.Equal(shown, reopening.Children.Single(track => ReferenceEquals(track.Target, restored)
                && track.Property == "Opacity").From!.Value);
            Assert.False(Popup.Created.Single().IsOpen);
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var gpu in new[] { false, true })
            Test($"独立动画未同步本地依赖属性时，按同一个 Storyboard 时钟接续高度、位移和透明度 GPU {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, gpu);
                Storyboard.IndependentValuesRemainLocal = true;
                fixture.RemoveDependencies();
                fixture.Start();
                Storyboard.Advance(40);
                var copy = ((Canvas)Popup.Created.Single().Child!).Children.OfType<ContentPresenter>().First();
                Assert.Equal(1d, copy.Opacity);
                Assert.Equal(156.03125, fixture.Motion.VisibleHeight);
                fixture.RestoreDependencies();
                fixture.Start();
                Assert.Equal(0.421875, fixture.Motion.RemovedAtReverseOpacity!.Value);
                Assert.Equal(0.421875, fixture.Motion.AddedFromOpacity!.Value);
                Assert.Equal(-58.96875, FrameworkElement.DriftY(fixture.Visual(fixture.Tail).Target.RenderTransform));
                fixture.Finish();
                fixture.AssertClean();
            }));
        Test("十二次运行中快切只保留最后一趟，最后160ms全部可见落定", () => With(fixture =>
        {
            for (var index = 0; index < 12; index++)
            {
                if (index % 2 == 0) fixture.RemoveDependencies();
                else fixture.RestoreDependencies();
                fixture.Present();
                Assert.Equal(1, Storyboard.Count);
                Storyboard.Advance(40);
            }
            Assert.Equal(4, fixture.Section.Rows.Count);
            fixture.Finish();
            Assert.True(Popup.Created.All(popup => !popup.IsOpen));
            fixture.AssertClean();
        }));
        Test("淡入半途中同轮重新移除恢复从当前alpha接着播不重闪0", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            Storyboard.Advance(40);
            var opacity = fixture.Visual(fixture.Quality).Target.Opacity;
            fixture.RemoveDependencies();
            fixture.RestoreDependencies();
            var board = fixture.Start();
            Assert.Equal(opacity, fixture.Visual(fixture.Quality).Target.Opacity);
            Assert.Equal(opacity, board.Children.Single(animation => ReferenceEquals(animation.Target, fixture.Visual(fixture.Quality).Target) && animation.Property == "Opacity").From!.Value);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("Stop取消进行中动画并清理透明、位移、固定高、剪裁和副本", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            Storyboard.Advance(70);
            fixture.Motion.Stop();
            fixture.AssertClean();
        }));
        Test("Stop取消排队工作，过期dispatcher回调不得再开动画", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Motion.Stop();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("过期Completed已投递也不能结束替代的新动画", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            var old = fixture.Start();
            var lateCompletion = old.CapturePostedCompletion();
            Storyboard.Advance(40);
            fixture.RestoreDependencies();
            var current = fixture.Start();
            lateCompletion();
            Assert.True(fixture.Motion.IsAnimating);
            Assert.True(ReferenceEquals(current, Storyboard.Active.Single()));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("应用减少动画偏好变化同步终止进行中的全部属性", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            HomeMotion.ApplyPreference(false);
            Assert.False(fixture.Motion.HasTransitions);
            fixture.AssertClean();
        }));
        Test("应用减少动画偏好关闭时排队行当场落定且不会晚到重启", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            HomeMotion.ApplyPreference(false);
            fixture.AssertClean();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("关动画后再开不复活旧队列，只有新数据变化会再播", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            HomeMotion.ApplyPreference(false);
            HomeMotion.ApplyPreference(true);
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.Layout();
            fixture.RestoreDependencies();
            fixture.Start();
            Assert.True(fixture.Motion.HasTransitions && fixture.Motion.IsAnimating);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("系统减少动画事件在UI线程即时清理且与应用偏好共同遵循", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            UISettings.SetAnimationsEnabled(false);
            Assert.False(fixture.Motion.HasTransitions);
            fixture.AssertClean();
            fixture.RestoreDependencies();
            fixture.Layout();
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            fixture.AssertClean();
        }));
        Test("系统后台减少动画通知优先于排队行动画落定", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(2, fixture.List.DispatcherQueue.PendingCount);
            fixture.List.DispatcherQueue.DrainOne();
            fixture.AssertClean();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        foreach (var started in new[] { false, true })
            foreach (var reduced in new[] { false, true })
                foreach (var gpu in new[] { false, true })
                    Test($"后台关开只终止原来的设置行，已开始 {started} 精简 {reduced} GPU {gpu}", () => With(fixture =>
                    {
                        HomeMotion.SetExecution(reduced, gpu);
                        fixture.RemoveDependencies();
                        if (started)
                        {
                            fixture.Start();
                            Storyboard.Advance(32);
                        }
                        var queue = fixture.List.DispatcherQueue;
                        queue.HasThreadAccess = false;
                        UISettings.SetAnimationsEnabled(false);
                        UISettings.SetAnimationsEnabled(true);
                        queue.HasThreadAccess = true;
                        queue.Drain();
                        Assert.False(fixture.Motion.IsAnimating, "关闭通知到达前系统已恢复，旧动画仍在运行");
                        Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
                        fixture.AssertClean();
                        Assert.Equal(started ? 1 : 0, Storyboard.Begun.Count);
                        Assert.True(fixture.Motion.HasTransitions);
                        fixture.Layout();
                        fixture.RestoreDependencies();
                        fixture.Start();
                        Assert.Equal(2, fixture.Motion.LastOpacityCount);
                        fixture.Finish();
                        fixture.AssertClean();
                    }));
        Test("系统恢复通知晚于分组隐藏和显示，仍用静态期最后的行作为基准", () => With(fixture =>
        {
            var queue = fixture.List.DispatcherQueue;
            UISettings.SetAnimationsEnabled(false);
            fixture.RemoveDependencies();
            fixture.Layout();
            queue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(true);
            queue.HasThreadAccess = true;
            fixture.Section.IsVisible = false;
            fixture.Section.IsVisible = true;
            queue.Drain();
            fixture.AssertClean();
            fixture.RestoreDependencies();
            fixture.Start();
            Assert.Equal(0d, fixture.Motion.AddedFromOpacity, "静态移除的行应当从透明开始插回");
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var reopen in new[] { false, true })
            Test($"系统关闭回调晚于重新开启后的新操作，不取消新一趟，重开 {reopen}", () => With(fixture =>
            {
                fixture.RemoveDependencies();
                fixture.Start();
                Storyboard.Advance(32);
                var queue = fixture.List.DispatcherQueue;
                queue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                UISettings.SetAnimationsEnabled(true);
                queue.HasThreadAccess = true;
                if (reopen)
                {
                    fixture.Motion.Suspend();
                    fixture.Motion.Resume();
                }
                fixture.RestoreDependencies();
                fixture.Start();
                Assert.Equal(2, Storyboard.Begun.Count);
                fixture.Finish();
                fixture.AssertClean();
            }));
        Test("分组隐藏同步取消进行中，恢复分组不复活旧动画", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.Section.IsVisible = false;
            fixture.AssertClean();
            fixture.Section.IsVisible = true;
            fixture.AssertClean();
        }));
        Test("分组隐藏取消排队并允许隐藏态立即更新数据", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Section.IsVisible = false;
            fixture.RestoreDependencies();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(4, fixture.Section.Rows.Count);
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("任一父级Visibility收起都当场落定，不等LayoutUpdated", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.Page.Visibility = Visibility.Collapsed;
            fixture.AssertClean();
        }));
        Test("父级隐藏再恢复不会借旧generation晚到播放", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Scroll.Visibility = Visibility.Collapsed;
            fixture.RestoreDependencies();
            fixture.Scroll.Visibility = Visibility.Visible;
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("排队后离树即使未收到Unloaded，回调也必须清理固定高", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.List.XamlRoot = null;
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("仍Loaded的重复Unloaded不释放有效接线", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.List.RaiseUnload();
            Assert.True(fixture.Motion.IsAnimating);
            Assert.Equal(1, fixture.List.LayoutSubscriptionCount);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("缓存窗口重复隐藏重开，隐藏期间没有全局回调，恢复只以新布局为准", () => With(fixture =>
        {
            for (var round = 0; round < 2; round++)
            {
                fixture.RemoveDependencies();
                fixture.Start();
                fixture.Motion.Suspend();
                fixture.Motion.Suspend();
                fixture.AssertClean();
                Assert.False(fixture.Motion.HasTransitions);
                Assert.Equal(1, fixture.List.UnloadedSubscriptionCount);
                Assert.Equal(0, HomeMotion.LevelSubscriptionCount);
                Assert.Equal(0, fixture.SystemPreference.SubscriptionCount);
                Assert.Equal(0, fixture.List.LayoutSubscriptionCount);
                Assert.Equal(0, fixture.List.SizeSubscriptionCount);
                Assert.Equal(0, fixture.Surface.SizeSubscriptionCount);
                Assert.Equal(0, fixture.Section.PropertySubscriptionCount);
                Assert.Equal(0, fixture.Page.PropertySubscriptionCount);
                Assert.True(fixture.AllVisuals.All(row => row.Target.SizeSubscriptionCount == 0));
                fixture.RestoreDependencies();
                UISettings.SetAnimationsEnabled(false);
                UISettings.SetAnimationsEnabled(true);
                fixture.Layout();
                Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
                fixture.Motion.Resume();
                fixture.Motion.Resume();
                Assert.Equal(1, HomeMotion.LevelSubscriptionCount);
                Assert.Equal(1, fixture.SystemPreference.SubscriptionCount);
                Assert.Equal(1, fixture.List.LayoutSubscriptionCount);
                Assert.Equal(1, fixture.Page.PropertySubscriptionCount);
                fixture.AssertClean();
                fixture.RemoveDependencies();
                fixture.Start();
                Assert.Equal(2, fixture.Motion.LastGhostCount, "隐藏期恢复的两行必须成为下一次移除的基准");
                fixture.Finish();
                fixture.RestoreDependencies();
                fixture.Finish();
                fixture.AssertClean();
            }
        }));
        Test("隐藏中真正卸载，迟到的系统通知和重开都不能复活旧列表", () => With(fixture =>
        {
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            fixture.Motion.Suspend();
            fixture.List.IsLoaded = false;
            fixture.List.RaiseUnload();
            fixture.Motion.Resume();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, fixture.List.UnloadedSubscriptionCount);
            Assert.Equal(0, HomeMotion.LevelSubscriptionCount);
            Assert.Equal(0, fixture.SystemPreference.SubscriptionCount);
            Assert.Equal(0, fixture.List.LayoutSubscriptionCount);
            fixture.AssertClean();
        }));
        Test("真正Unloaded自动Detach全部事件并清理运行中副本", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.List.IsLoaded = false;
            fixture.List.RaiseUnload();
            fixture.AssertClean();
            Assert.Equal(0, fixture.List.LayoutSubscriptionCount);
            Assert.Equal(0, fixture.List.UnloadedSubscriptionCount);
            Assert.Equal(0, fixture.SystemPreference.SubscriptionCount);
            Assert.Equal(0, HomeMotion.LevelSubscriptionCount);
            Assert.False(fixture.Motion.HasTransitions);
        }));
        Test("Dispose可重复调用，排队工作和之后的CollectionChanged都无效", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Motion.Dispose();
            fixture.Motion.Dispose();
            fixture.RestoreDependencies();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("Dispose后晚到的偏好回调不得改新控制器的Height或Clip", () => With(fixture =>
        {
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            var old = fixture.Motion;
            fixture.Reattach();
            fixture.List.DispatcherQueue.HasThreadAccess = true;
            UISettings.SetAnimationsEnabled(true);
            fixture.RemoveDependencies();
            var queuedHeight = fixture.Surface.Height;
            var queuedClip = fixture.Surface.Clip;
            fixture.List.DispatcherQueue.DrainOne();
            Assert.Equal(queuedHeight, fixture.Surface.Height, "旧偏好回调不能清理新控制器的排队高度");
            Assert.True(ReferenceEquals(queuedClip, fixture.Surface.Clip));
            fixture.Start();
            var height = fixture.Surface.Height;
            var clip = fixture.Surface.Clip;
            old.Stop();
            old.ApplyPreference();
            Assert.Equal(height, fixture.Surface.Height);
            Assert.True(ReferenceEquals(clip, fixture.Surface.Clip));
            Assert.True(fixture.Motion.IsAnimating);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("Dispatcher拒绝排队立即撤销临时Height与Clip", () => With(fixture =>
        {
            fixture.List.DispatcherQueue.RejectEnqueue = true;
            fixture.RemoveDependencies();
            Assert.Equal(2, fixture.Section.Rows.Count);
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("Storyboard.Begin抛错回退仍恢复所有行和副本", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            Storyboard.ThrowOnBegin = true;
            fixture.Present();
            fixture.AssertClean();
        }));
        Test("UpdateLayout抛错不留下排队或透明固定高剪裁", () => With(fixture =>
        {
            fixture.List.OnUpdateLayout = () => throw new InvalidOperationException("Injected layout failure");
            fixture.RemoveDependencies();
            fixture.List.DispatcherQueue.Drain();
            fixture.AssertClean();
        }));
        Test("窗口横向尺寸变化中断高度动画并全部落定", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.Surface.Resize(fixture.Surface.ActualWidth - 20, fixture.Surface.NaturalHeight);
            fixture.AssertClean();
        }));
        Test("高度通知不打断裁切，底边跟随位移且不逐帧写入布局", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            Storyboard.Advance(70);
            fixture.Surface.Resize(fixture.Surface.ActualWidth, fixture.Surface.NaturalHeight);
            Assert.True(fixture.Motion.IsAnimating);
            var clip = fixture.Surface.Clip!;
            Assert.Equal(113 + 102 * Math.Pow(90d / 160, 3), clip.Rect.Bottom + FrameworkElement.DriftY(clip.Transform));
            Assert.Equal(113d, fixture.Surface.ActualHeight + fixture.Surface.Margin.Bottom);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("滚动后删除副本跟着位置且被ScrollView可见区裁住", () => With(fixture =>
        {
            fixture.Scroll.NaturalHeight = 120;
            fixture.Surface.LayoutY = -20;
            fixture.Layout();
            fixture.RemoveDependencies();
            fixture.Start();
            var popup = Popup.Created.Single();
            var canvas = (Canvas)popup.Child!;
            var before = popup.VerticalOffset;
            fixture.Surface.LayoutY -= 30;
            fixture.List.RaiseLayout();
            Assert.Equal(before, popup.VerticalOffset, "越过视口上边的旧卡只画可见切片");
            Assert.Equal(0d, canvas.Clip!.Rect.Top);
            Assert.True(canvas.Clip.Rect.Bottom <= fixture.Scroll.ActualHeight);
            Assert.Equal(canvas.Height, canvas.Clip.Rect.Height);
            var firstCopy = (ContentPresenter)canvas.Children[0];
            Assert.True(firstCopy.LayoutY <= 7);
            Assert.True(popup.VerticalOffset >= fixture.Scroll.TransformToVisual(null).TransformPoint(new()).Y);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("无Border父级不伪造行动画或排队", () =>
        {
            using var fixture = new MotionFixture(attachSurface: false);
            fixture.RemoveDependencies();
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            fixture.AssertClean();
        });
        Test("没有行模板时不创建空副本但补位高度仍受控落定", () => With(fixture =>
        {
            fixture.List.ItemTemplateSelector = null;
            fixture.RemoveDependencies();
            var board = fixture.Start();
            Assert.Equal(0, Popup.Created.Count);
            Assert.True(board.Children.Any(animation => ReferenceEquals(animation.Target, fixture.Surface.Clip!.Transform) && animation.Property == "Y"));
            Assert.False(board.Children.Any(animation => animation.Property == "Height"));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("已有本地透明度与Transform原对象在取消后精确恢复", () => With(fixture =>
        {
            var target = fixture.Visual(fixture.Tail).Target;
            var original = new TranslateTransform { Y = 5 };
            target.Opacity = 0.8;
            target.RenderTransform = original;
            fixture.Layout();
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.Motion.Stop();
            Assert.Equal(0.8, target.Opacity);
            Assert.True(ReferenceEquals(original, target.RenderTransform));
            Assert.Equal(5d, original.Y);
            Assert.True(double.IsNaN(fixture.Surface.Height));
            Assert.Null(fixture.Surface.Clip);
        }));
        Test("未设本地Opacity或Transform的行落定后仍Unset不固定局部值", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Finish();
            foreach (var visual in fixture.AllVisuals)
            {
                Assert.True(ReferenceEquals(DependencyProperty.UnsetValue, visual.Target.ReadLocalValue(UIElement.OpacityProperty)));
                Assert.True(ReferenceEquals(DependencyProperty.UnsetValue, visual.Target.ReadLocalValue(UIElement.RenderTransformProperty)));
            }
            fixture.AssertClean();
        }));
        Test("清空最后一行直接落定不保留失效整卡或淡出副本", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.Section.Rows.Clear();
            Assert.Equal(0, fixture.Section.Rows.Count);
            fixture.AssertClean();
        }));
        Test("收起和展开的每个样本都保留相邻卡片间距、圆角与入口位移", () => With(fixture =>
        {
            fixture.Surface.CornerRadius = new(16);
            fixture.Surface.BorderThickness = new(1);
            fixture.Surface.Background = new object();
            fixture.Surface.BorderBrush = new object();
            fixture.Layout();
            var entrance = new TranslateTransform { Y = 8 };
            fixture.FollowingRoot.RenderTransform = entrance;
            foreach (var closing in new[] { true, false })
            {
                if (closing) fixture.RemoveDependencies();
                else fixture.RestoreDependencies();
                var before = fixture.LayoutReads;
                fixture.Start();
                Assert.Equal(before + 1, fixture.LayoutReads);
                Assert.Equal(1, fixture.Motion.LastMovedSections);
                var cap = (Border)fixture.Edge.Children.Single();
                Assert.True(ReferenceEquals(fixture.Surface.Background, cap.Background));
                Assert.True(ReferenceEquals(fixture.Surface.BorderBrush, cap.BorderBrush));
                Assert.Equal(fixture.Surface.CornerRadius, cap.CornerRadius);
                Assert.Equal(fixture.Surface.BorderThickness, cap.BorderThickness);
                Assert.False(cap.IsHitTestVisible || cap.IsTabStop);
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(cap));
                var writes = fixture.Surface.SetValueCalls;
                for (var sample = 0; sample < 10; sample++)
                {
                    var expected = closing ? 115 + 102 * Math.Pow(1 - sample * 0.1, 3) : 217 - 102 * Math.Pow(1 - sample * 0.1, 3);
                    var next = fixture.Following.LayoutY + FrameworkElement.DriftY(fixture.Following.RenderTransform);
                    var clip = fixture.Surface.Clip!;
                    var body = clip.Rect.Bottom + FrameworkElement.DriftY(clip.Transform);
                    var bottom = fixture.Edge.LayoutY + cap.LayoutY + cap.Height + FrameworkElement.DriftY(cap.RenderTransform);
                    Assert.True(Math.Abs(expected - bottom) < 0.001);
                    Assert.True(Math.Abs(next - bottom - 16) < 0.001);
                    Assert.True(Math.Abs(body + 16 - bottom) < 0.001);
                    Assert.True(ReferenceEquals(entrance, fixture.FollowingRoot.RenderTransform));
                    Assert.Equal(8d, entrance.Y);
                    Assert.Null(fixture.Hidden.RenderTransform);
                    Assert.Null(fixture.Offscreen.RenderTransform);
                    Assert.Equal(writes, fixture.Surface.SetValueCalls);
                    Assert.Equal(before + 1, fixture.LayoutReads);
                    Storyboard.Advance(16);
                }
                fixture.AssertClean();
            }
        }));
        Test("从视口下方进入的卡片也随动，离屏保持不动", () => With(fixture =>
        {
            fixture.Scroll.NaturalHeight = 160;
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            Assert.Equal(231d, fixture.Following.LayoutY);
            Assert.Equal(-102d, FrameworkElement.DriftY(fixture.Following.RenderTransform));
            Assert.Null(fixture.Offscreen.RenderTransform);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("删除副本在裁切底边之外不覆盖下一组，内部和外部裁切各自保留", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            var canvas = (Canvas)Popup.Created.Single().Child!;
            var copy = canvas.Children.OfType<ContentPresenter>()
                .Single(item => item.Content is TestRow row && row.Label == fixture.Compression.Label);
            for (var frame = 0; frame < 10; frame++)
            {
                var clip = copy.Clip!;
                var bottom = copy.LayoutY + clip.Rect.Bottom + FrameworkElement.DriftY(clip.Transform);
                Assert.True(Math.Abs(fixture.Motion.VisibleHeight - 12 - bottom) < 0.001);
                Assert.NotNull(canvas.Clip);
                Storyboard.Advance(16);
            }
            fixture.AssertClean();
        }));
        foreach (var after in new[] { false, true })
            Test($"Windows 在挂载{(after ? "后" : "前")}拒绝通知，行可增删，重开恢复", () => WithSystemFault(fixture =>
            {
                fixture.Motion.Suspend();
                UISettings.ThrowOnAdd = !after;
                UISettings.ThrowAfterAdd = after;
                try { fixture.Motion.Resume(); }
                finally { UISettings.ThrowOnAdd = UISettings.ThrowAfterAdd = false; }
                Assert.False(fixture.Motion.HasTransitions);
                Assert.Equal(0, fixture.SystemPreference.SubscriptionCount);
                HomeMotion.SetExecution(reduced: true, gpu: true);
                fixture.RemoveDependencies();
                fixture.Layout();
                Assert.Equal(2, fixture.Section.Rows.Count);
                fixture.RestoreDependencies();
                fixture.Layout();
                Assert.Equal(4, fixture.Section.Rows.Count);
                fixture.List.DispatcherQueue.Drain();
                Assert.Equal(0, Storyboard.Begun.Count);
                fixture.AssertClean();
                fixture.Motion.Suspend();
                fixture.Motion.Resume();
                Assert.Equal(1, fixture.SystemPreference.SubscriptionCount);
                fixture.RemoveDependencies();
                fixture.Start();
                UISettings.SetAnimationsEnabled(false);
                fixture.AssertClean();
            }));
        foreach (var after in new[] { false, true })
            Test($"Windows 在退订{(after ? "后" : "前")}抛出，隐藏仍清空本地状态且重开只订一次", () => WithSystemFault(fixture =>
            {
                fixture.RemoveDependencies();
                fixture.Start();
                var previous = fixture.SystemPreference.CapturePostedEvent();
                UISettings.ThrowOnRemove = !after;
                UISettings.ThrowAfterRemove = after;
                try { fixture.Motion.Suspend(); }
                finally { UISettings.ThrowOnRemove = UISettings.ThrowAfterRemove = false; }
                fixture.AssertClean();
                Assert.Equal(after ? 0 : 1, fixture.SystemPreference.SubscriptionCount);
                Assert.Equal(0, HomeMotion.LevelSubscriptionCount);
                Assert.Equal(0, fixture.Page.PropertySubscriptionCount);
                Assert.Equal(0, fixture.Surface.SizeSubscriptionCount);
                Assert.True(fixture.AllVisuals.All(row => row.Target.SizeSubscriptionCount == 0));
                var queue = fixture.List.DispatcherQueue;
                queue.HasThreadAccess = false;
                previous();
                queue.HasThreadAccess = true;
                Assert.Equal(0, queue.PendingCount);
                fixture.Motion.Resume();
                Assert.Equal(1, fixture.SystemPreference.SubscriptionCount);
                queue.HasThreadAccess = false;
                previous();
                queue.HasThreadAccess = true;
                Assert.Equal(0, queue.PendingCount);
                fixture.RestoreDependencies();
                fixture.Start();
                UISettings.SetAnimationsEnabled(false);
                fixture.AssertClean();
            }));
        Test("半挂载后持续拒绝退订，不叠加监听，恢复后只剩新回调", () => WithSystemFault(fixture =>
        {
            fixture.Motion.Suspend();
            UISettings.ThrowAfterAdd = UISettings.ThrowOnRemove = true;
            try
            {
                fixture.Motion.Resume();
                UISettings.ThrowAfterAdd = false;
                for (var round = 0; round < 3; round++)
                {
                    fixture.Motion.Suspend();
                    fixture.Motion.Resume();
                    Assert.False(fixture.Motion.HasTransitions);
                    Assert.Equal(1, fixture.SystemPreference.SubscriptionCount);
                }
                fixture.List.DispatcherQueue.HasThreadAccess = false;
                UISettings.SetAnimationsEnabled(false);
                UISettings.SetAnimationsEnabled(true);
                fixture.List.DispatcherQueue.HasThreadAccess = true;
                Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            }
            finally { UISettings.ThrowAfterAdd = UISettings.ThrowOnRemove = false; }
            fixture.Motion.Suspend();
            fixture.Motion.Resume();
            Assert.True(fixture.Motion.HasTransitions);
            Assert.Equal(1, fixture.SystemPreference.SubscriptionCount);
            fixture.RemoveDependencies();
            fixture.Start();
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var reduced in new[] { false, true })
        foreach (var gpu in new[] { false, true })
            Test($"逆向输入后 UI 迟到，标题、裁切和透明度仍以同一次绘制时刻接续，精简 {reduced} GPU {gpu}", () => With(fixture =>
            {
                HomeMotion.SetExecution(reduced, gpu);
                Storyboard.IndependentValuesRemainLocal = true;
                fixture.RemoveDependencies();
                fixture.Start();
                var start = fixture.Motion.LastBeganAt;
                Storyboard.Advance(reduced ? 25 : 40);
                fixture.RestoreDependencies();
                // 新模板完成前，旧独立位移仍会前进。UI 首次重新绘制恰好在原时长的一半。
                CompositionTarget.RenderAt(start, reduced ? 50 : 80);
                Assert.Equal(125.75, fixture.Surface.Height);
                Assert.Equal(125.75, fixture.Surface.Clip!.Rect.Height);
                Assert.Equal(0, CompositionTarget.Observers);
                fixture.Start();
                Assert.Equal(125.75, fixture.Motion.VisibleHeight);
                Assert.Equal(-89.25, FrameworkElement.DriftY(fixture.Following.RenderTransform));
                Assert.Equal(-89.25, FrameworkElement.DriftY(fixture.Visual(fixture.Tail).Target.RenderTransform));
                Assert.Equal(reduced ? 0 : 0.125, fixture.Motion.AddedFromOpacity!.Value);
                Assert.Equal(reduced ? null : 0.125, fixture.Motion.RemovedAtReverseOpacity);
                Assert.Equal(2, fixture.Motion.LastOpacityCount);
                fixture.Finish();
                fixture.AssertClean();
            }));
        Test("快速反向时本地时钟领先墙钟，接续不退回更早的位置", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            var start = fixture.Motion.LastBeganAt;
            Storyboard.Advance(80);
            fixture.RestoreDependencies();
            CompositionTarget.RenderAt(start, 32);
            fixture.Start();
            Assert.Equal(125.75, fixture.Motion.VisibleHeight);
            Assert.Equal(0.125, fixture.Motion.AddedFromOpacity!.Value);
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("开启动画中途再关，排版滞后时删除副本仍从校准的透明度衔接", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Finish();
            fixture.RestoreDependencies();
            fixture.Start();
            var start = fixture.Motion.LastBeganAt;
            Storyboard.Advance(40);
            fixture.RemoveDependencies();
            CompositionTarget.RenderAt(start, 80);
            fixture.Start();
            Assert.Equal(202.25, fixture.Motion.VisibleHeight);
            var copies = (Canvas)Popup.Created.Last().Child!;
            Assert.True(copies.Children.OfType<ContentPresenter>().All(x => x.Opacity == 0.875));
            fixture.Finish();
            fixture.AssertClean();
        }));
        Test("排队反向被中断，迟到的校准通知不能修改新操作", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            fixture.Start();
            Storyboard.Advance(40);
            fixture.RestoreDependencies();
            Assert.Equal(1, CompositionTarget.Observers);
            var posted = CompositionTarget.CapturePending();
            fixture.Motion.Suspend();
            Assert.Equal(0, CompositionTarget.Observers);
            fixture.Layout();
            fixture.Motion.Resume();
            fixture.RemoveDependencies();
            fixture.Start();
            Storyboard.Advance(40);
            fixture.RestoreDependencies();
            var from = fixture.Surface.Height;
            posted();
            Assert.Equal(from, fixture.Surface.Height);
            Assert.Equal(1, CompositionTarget.Observers);
            fixture.Start();
            Assert.Equal(0, CompositionTarget.Observers);
            fixture.Finish();
            fixture.AssertClean();
        }));
        foreach (var add in new[] { true, false })
        foreach (var after in new[] { false, true })
            Test($"交接帧{(add ? "订阅" : "退订")}{(after ? "后" : "前")}抛出时不影响增删或下一趟", () => With(fixture =>
            {
                fixture.RemoveDependencies();
                fixture.Start();
                var start = fixture.Motion.LastBeganAt;
                Storyboard.Advance(40);
                CompositionTarget.RejectAdd = add;
                CompositionTarget.RejectRemove = !add;
                CompositionTarget.ThrowAfterChange = after;
                var log = new RingBufferLogSink();
                Log.UseSink(log);
                try
                {
                    fixture.RestoreDependencies();
                    CompositionTarget.RenderAt(start, 80);
                    Assert.Equal(!add && !after ? 1 : 0, CompositionTarget.Observers);
                    var warning = log.Snapshot().Single();
                    Assert.Null(warning.Detail);
                    Assert.Contains(add ? "TurnAttach" : "TurnDetach", warning.Message);
                    Assert.Contains($"0x{new InvalidOperationException().HResult:X8}", warning.Message);
                    Assert.False(warning.ToString().Contains(CompositionTarget.DiagnosticMarker, StringComparison.Ordinal));
                    fixture.Start();
                    Assert.Equal(add ? 156.03125 : 125.75, fixture.Motion.VisibleHeight);
                    fixture.Finish();
                    fixture.AssertClean();
                    Assert.Equal(4, fixture.Section.Rows.Count);
                    if (!add && !after)
                    {
                        var posted = CompositionTarget.CapturePending();
                        fixture.RemoveDependencies();
                        fixture.Start();
                        Storyboard.Advance(40);
                        fixture.RestoreDependencies();
                        Assert.Equal(1, CompositionTarget.Observers);
                        posted();
                        Assert.Equal(156.03125, fixture.Surface.Height);
                        fixture.Start();
                        fixture.Finish();
                        fixture.AssertClean();
                    }
                }
                finally
                {
                    Log.UseSink(NullLogSink.Instance);
                    CompositionTarget.RejectAdd = CompositionTarget.RejectRemove = CompositionTarget.ThrowAfterChange = false;
                    fixture.Motion.Stop();
                    CompositionTarget.EndFault();
                }
                fixture.RemoveDependencies();
                fixture.Start();
                Storyboard.Advance(40);
                fixture.RestoreDependencies();
                Assert.Equal(1, CompositionTarget.Observers);
                fixture.Start();
                fixture.Finish();
                fixture.AssertClean();
            }));
        Test("副本首帧后队列关闭，直接落定并释放副本", () => With(fixture =>
        {
            fixture.RemoveDependencies();
            var queue = fixture.List.DispatcherQueue;
            queue.Drain();
            queue.RejectEnqueue = true;
            CompositionTarget.CapturePending()();
            Assert.Equal(0, Storyboard.Begun.Count);
            Assert.Equal(0, fixture.Motion.LastOpacityCount);
            Assert.Equal(0, queue.PendingCount);
            Assert.Equal(0, CompositionTarget.Observers);
            fixture.AssertClean();
        }));
        foreach (var gpu in new[] { false, true })
        foreach (var submitted in new[] { false, true })
        {
            Test($"副本就绪时恢复原行，不启动已经撤回的收起，GPU {gpu} 首帧已提交 {submitted}", () => With(fixture =>
            {
                HomeMotion.SetExecution(false, gpu);
                fixture.RemoveDependencies();
                fixture.List.DispatcherQueue.Drain();
                var late = CompositionTarget.CapturePending();
                Assert.Equal(1, CompositionTarget.Observers);
                if (submitted) late();
                Assert.True(fixture.Motion.IsAnimating);
                Assert.Equal(2, fixture.Section.Rows.Count);
                fixture.RestoreDependencies();
                Assert.Equal(4, fixture.Section.Rows.Count);
                Assert.Equal(0, CompositionTarget.Observers);
                late();
                fixture.Present();
                Assert.Equal(0, Storyboard.Begun.Count);
                Assert.Equal(0, fixture.Motion.LastOpacityCount);
                fixture.AssertClean();
            }));
            foreach (var action in new[] { "停止", "隐藏", "切档", "挂起", "页面卸载", "系统关动画", "后台线程关动画" })
                Test($"副本就绪时{action}，迟到回调不能重启，GPU {gpu} 首帧已提交 {submitted}", () => With(fixture =>
                {
                    HomeMotion.SetExecution(false, gpu);
                    fixture.RemoveDependencies();
                    fixture.List.DispatcherQueue.Drain();
                    var late = CompositionTarget.CapturePending();
                    Assert.Equal(1, CompositionTarget.Observers);
                    if (submitted) late();
                    Assert.True(fixture.Motion.IsAnimating);
                    var queue = fixture.List.DispatcherQueue;
                    switch (action)
                    {
                        case "停止": fixture.Motion.Stop(); break;
                        case "隐藏": fixture.Section.IsVisible = false; break;
                        case "切档": HomeMotion.SetExecution(true, gpu); break;
                        case "挂起": fixture.Motion.Suspend(); break;
                        case "页面卸载": fixture.Motion.Detach(); break;
                        case "系统关动画": UISettings.SetAnimationsEnabled(false); break;
                        case "后台线程关动画":
                            queue.HasThreadAccess = false;
                            UISettings.SetAnimationsEnabled(false);
                            queue.HasThreadAccess = true;
                            queue.DrainOne();
                            break;
                    }
                    Assert.Equal(0, CompositionTarget.Observers);
                    late();
                    queue.Drain();
                    Assert.Equal(0, Storyboard.Begun.Count);
                    Assert.Equal(0, fixture.Motion.LastOpacityCount);
                    fixture.AssertClean();
                }));
        }
        foreach (var after in new[] { false, true })
            Test($"无法订阅副本首帧时直接播放，不重复启动或遗留观察者，订阅后抛错 {after}", () => With(fixture =>
            {
                fixture.RemoveDependencies();
                CompositionTarget.RejectAdd = true;
                CompositionTarget.ThrowAfterChange = after;
                try
                {
                    fixture.List.DispatcherQueue.Drain();
                    Assert.Equal(1, Storyboard.Begun.Count);
                    Assert.Equal(0, CompositionTarget.Observers);
                    fixture.Finish();
                    fixture.AssertClean();
                }
                finally { CompositionTarget.RejectAdd = CompositionTarget.ThrowAfterChange = false; }
            }));
        foreach (var animated in new[] { false, true })
        foreach (var focus in new[] { "上级", "从属", "后续", "邻卡", "无焦点" })
            Test($"移除从属行时只接回行内焦点，首个容器卸载前已完成，动画 {animated}，原焦点 {focus}", () => With(fixture =>
            {
                HomeMotion.ApplyPreference(animated);
                var root = fixture.List.XamlRoot!;
                var parent = new Control { XamlRoot = root };
                var combo = new Control { XamlRoot = root };
                var inner = new Grid { XamlRoot = root };
                var tail = new Control { XamlRoot = root };
                fixture.Visual(fixture.Parent).Target.AddVisualChild(parent);
                fixture.Visual(fixture.Quality).Target.AddVisualChild(combo);
                combo.AddVisualChild(inner);
                fixture.Visual(fixture.Tail).Target.AddVisualChild(tail);
                root.Focused = focus switch
                {
                    "上级" => parent,
                    "从属" => inner,
                    "后续" => tail,
                    "邻卡" => fixture.Following,
                    _ => null
                };
                var expected = focus == "从属" ? parent : root.Focused;
                var observed = 0;
                fixture.Section.Rows.CollectionChanged += (_, _) =>
                {
                    Assert.True(ReferenceEquals(expected, root.Focused));
                    observed++;
                };
                fixture.RemoveDependencies();
                fixture.Finish();
                Assert.Equal(2, observed);
                Assert.Equal(focus == "从属" ? 1 : 0, parent.FocusCalls);
                Assert.True(ReferenceEquals(expected, root.Focused));
                fixture.AssertClean();
            }));
        foreach (var animated in new[] { false, true })
            Test($"重复展开后焦点按新模板迁回，不复用已卸载的控件，动画 {animated}", () => With(fixture =>
            {
                HomeMotion.ApplyPreference(animated);
                var root = fixture.List.XamlRoot!;
                var parent = new Control { XamlRoot = root };
                fixture.Visual(fixture.Parent).Target.AddVisualChild(parent);
                for (var cycle = 1; cycle <= 3; cycle++)
                {
                    var current = new Control { XamlRoot = root };
                    fixture.Visual(fixture.Quality).Target.AddVisualChild(current);
                    root.Focused = current;
                    // 生产模型从后向前移除多行，焦点在最终移除的第一行。
                    fixture.Section.Rows.Remove(fixture.Compression);
                    Assert.True(ReferenceEquals(current, root.Focused));
                    fixture.Section.Rows.Remove(fixture.Quality);
                    Assert.True(ReferenceEquals(parent, root.Focused));
                    Assert.Equal(cycle, parent.FocusCalls);
                    fixture.Finish();
                    fixture.RestoreDependencies();
                    fixture.Finish();
                    Assert.True(ReferenceEquals(parent, root.Focused));
                    fixture.AssertClean();
                }
            }));
        foreach (var reduced in new[] { false, true })
        {
            Test($"五条从属行同档切换 GPU 偏好，布局次数、副本、各轴、缓动与逐轨起止值一致，精简 {reduced}", () =>
            {
                var regular = ObserveFiveRows(reduced, false);
                var preferred = ObserveFiveRows(reduced, true);
                Assert.True(regular.SequenceEqual(preferred), "同档的收起与展开工作量不能依赖 GPU 偏好");
            });
            foreach (var gpu in new[] { false, true })
                Test($"同档偏好切换保留队列和原时钟，切档才收尾且不重复，精简 {reduced} GPU {gpu}", () => With(fixture =>
                {
                    HomeMotion.SetExecution(reduced, gpu);
                    fixture.RemoveDependencies();
                    var queued = fixture.Motion.LastQueuedAt;
                    HomeMotion.SetExecution(reduced, !gpu);
                    Assert.True(fixture.Motion.IsAnimating);
                    Assert.Equal(queued, fixture.Motion.LastQueuedAt);
                    var board = fixture.Start();
                    var stale = board.CapturePostedCompletion();
                    var layoutReads = fixture.LayoutReads;
                    Storyboard.Advance(36);
                    var prior = SettingsRowsProbeExecution.Read(fixture.Motion);
                    var height = fixture.Motion.VisibleHeight;
                    HomeMotion.SetExecution(reduced, gpu);
                    Assert.True(ReferenceEquals(board, Storyboard.Active.Single()));
                    Assert.Equal(prior, SettingsRowsProbeExecution.Read(fixture.Motion));
                    Assert.Equal(height, fixture.Motion.VisibleHeight);
                    Assert.Equal(layoutReads, fixture.LayoutReads);
                    Assert.Equal(1, board.CompletionSubscriptionCount);
                    Assert.Equal(1, Storyboard.Begun.Count);
                    Storyboard.Advance(4);
                    Assert.True(fixture.Motion.VisibleHeight < height);
                    HomeMotion.SetExecution(!reduced, gpu);
                    var end = fixture.Motion.LastEndedAt;
                    Assert.True(end >= prior.LastBeganAt && prior.LastBeganAt > 0);
                    Assert.Equal(0, board.CompletionSubscriptionCount);
                    fixture.AssertClean();
                    fixture.Motion.Stop();
                    Assert.Equal(end, fixture.Motion.LastEndedAt);
                    fixture.RestoreDependencies();
                    var next = fixture.Start();
                    stale();
                    Assert.True(ReferenceEquals(next, Storyboard.Active.Single()));
                    Assert.Equal(reduced ? 160 : 100, fixture.Motion.LastDurationMs);
                    fixture.Finish();
                    fixture.AssertClean();
                }));
        }
        RegisterExecutionTests();
        return Run();
    }

    private static List<(string Property, double From, double To, double Duration)> ObserveFiveRows(bool reduced, bool gpu)
    {
        using var fixture = new MotionFixture();
        HomeMotion.SetExecution(reduced, gpu);
        fixture.Section.Rows.Add(new TestRow("张数"));
        fixture.Section.Rows.Add(new TestRow("秒数"));
        fixture.Finish();
        var rows = fixture.Section.Rows.Skip(1).ToArray();
        Assert.Equal(5, rows.Length);
        var tracks = new List<(string, double, double, double)>();
        foreach (var expanding in new[] { false, true })
        {
            var reads = fixture.LayoutReads;
            var starts = Storyboard.Begun.Count;
            var popups = Popup.Created.Count;
            foreach (var row in rows)
            {
                if (expanding) fixture.Section.Rows.Add(row);
                else fixture.Section.Rows.Remove(row);
            }
            var board = fixture.Start();
            var ghosts = expanding || reduced ? 0 : 5;
            var fades = expanding ? 5 : ghosts;
            Assert.Equal("Storyboard", fixture.Motion.LastPath);
            Assert.Null(fixture.Motion.LastFallbackReason);
            Assert.Equal(reads + 1, fixture.LayoutReads);
            Assert.Equal(starts + 1, Storyboard.Begun.Count);
            Assert.Equal(ghosts == 0 ? popups : popups + 1, Popup.Created.Count);
            Assert.Equal(ghosts, fixture.Motion.LastGhostCount);
            Assert.Equal(1, fixture.Motion.LastMovedSections);
            Assert.Equal(fades, board.Children.Count(t => t.Property == "Opacity"));
            Assert.Equal(2 + ghosts, board.Children.Count(t => t.Property == "Y"));
            Assert.Equal(2 + ghosts + fades, fixture.Motion.LastTrackCount);
            Assert.Equal(fixture.Motion.LastTrackCount, board.Children.Count);
            Assert.Equal(board.Children.Count, board.Children.Select(t => (t.Target, t.Property)).Distinct().Count());
            foreach (var track in board.Children)
            {
                Assert.True(track.EasingFunction is CubicEase { EasingMode: EasingMode.EaseOut });
                Assert.False(track.EnableDependentAnimation);
                Assert.Equal(TimeSpan.Zero, track.BeginTime!.Value);
                Assert.Equal(reduced ? 100d : 160d, track.Duration.TimeSpan.TotalMilliseconds);
                var opacity = track.Property == "Opacity";
                Assert.Equal(opacity ? (expanding ? 0d : 1d) : (expanding ? -255d : 255d), track.From!.Value);
                Assert.Equal(opacity && expanding ? 1d : 0d, track.To!.Value);
                tracks.Add((track.Property, track.From!.Value, track.To!.Value, track.Duration.TimeSpan.TotalMilliseconds));
            }
            Storyboard.Advance(reduced ? 50 : 80);
            Assert.Equal(expanding ? 285.125 : 93.875, fixture.Motion.VisibleHeight);
            Assert.Equal(expanding ? -31.875 : 31.875, FrameworkElement.DriftY(fixture.Following.RenderTransform));
            if (expanding)
                foreach (var row in rows) Assert.Equal(.875, fixture.Visual(row).Target.Opacity);
            else if (!reduced)
            {
                var copies = ((Canvas)Popup.Created.Last().Child!).Children.OfType<ContentPresenter>().ToArray();
                Assert.Equal(5, copies.Length);
                Assert.True(copies.All(copy => copy.Opacity == .125));
            }
            fixture.Finish();
            fixture.AssertClean();
        }
        return tracks;
    }

    private static void WithSystemFault(Action<MotionFixture> run)
    {
        // 保留 Dispose 的泄漏断言，仅在它执行后清除故障替身，以免一处回归污染后续测试。
        try { With(run); }
        finally { UISettings.EndFaultFixture(); }
    }

    private static void With(Action<MotionFixture> run)
    {
        using var fixture = new MotionFixture();
        run(fixture);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in root.VisualChildren)
            foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
