using System.Reflection;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Test("精简停止弹簧和全局布局观察，拖动仍提交一次，恢复完整后按最新顺序回弹", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
            HomeMotion.SetReduced(true);
            fixture.AssertClean();
            Assert.Equal(0, fixture.List.LayoutSubscriberCount);
            Assert.Equal(0, fixture.List.ContainerSubscriberCount);
            foreach (var root in fixture.Roots.Values) Assert.Equal(0, root.SizeSubscriberCount);
            var samples = FrameworkElement.TransformCalls;
            fixture.Motion.BeginDrag();
            fixture.Move();
            fixture.Motion.EndDrag();
            for (var index = 0; index < 100; index++) fixture.Layout();
            Assert.Equal(samples, FrameworkElement.TransformCalls);
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            HomeMotion.SetReduced(false);
            Assert.Equal(1, fixture.List.LayoutSubscriberCount);
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
            Assert.Equal(2, Storyboard.Active.Count);
        }));
        Test("只切 GPU 保持回弹且不强制布局，关闭后不再监听全局布局", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            var reads = fixture.LayoutReads;
            Assert.Equal(0, HomeMotion.GpuObservers);
            HomeMotion.ToggleGpu();
            Assert.Equal(reads, fixture.LayoutReads);
            Assert.True(fixture.Motion.HasSpring);
            HomeMotion.ApplyPreference(false);
            Assert.Equal(0, fixture.List.LayoutSubscriberCount);
            fixture.AssertClean();
        }));
        Test("精简首次挂接不强排、不扫描容器，恢复后只测一遍", () =>
        {
            using var fixture = new PriorityFixture(reduced: true);
            Assert.Equal(0, fixture.LayoutReads);
            Assert.Equal(0, fixture.List.ContainerReads);
            Assert.Equal(0, fixture.List.LayoutSubscriberCount);
            Assert.Equal(0, fixture.List.SizeSubscriberCount);
            HomeMotion.SetReduced(false);
            Assert.Equal(1, fixture.LayoutReads);
            Assert.Equal(3, fixture.List.ContainerReads);
        });
        Test("后台先关闭再恢复取消本轮并复位快照，仅下次移动回弹", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            fixture.List.DispatcherQueue.Drain();
            fixture.AssertClean();
            Assert.Equal(1, fixture.List.LayoutSubscriberCount);
            fixture.List.DispatcherQueue.HasThreadAccess = true;
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
            Assert.Equal(2, Storyboard.Active.Count);
        }));
        Test("系统停用后即使快照被业务清理，迟到恢复通知仍能重新订阅", () => With(fixture =>
        {
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(0, fixture.List.LayoutSubscriberCount);
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(true);
            fixture.Motion.Stop();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(1, fixture.List.LayoutSubscriberCount);
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("启用动画时仅祖先滚动的一千次全局布局不重测静止优先级行", () => With(fixture =>
        {
            fixture.Layout();
            var samples = FrameworkElement.TransformCalls;
            var containers = fixture.List.ContainerReads;
            for (var index = 0; index < 1000; index++)
            {
                fixture.List.LayoutY = index * -2;
                fixture.Layout();
            }
            Assert.Equal(samples, FrameworkElement.TransformCalls);
            Assert.Equal(containers, fixture.List.ContainerReads);
            fixture.AssertClean();
        }));
        Test("两行高度对换而列表总高不变后仍按最新位置回弹", () => With(fixture =>
        {
            var first = fixture.Row.Rules[0];
            var second = fixture.Row.Rules[1];
            fixture.Roots[first].Resize(80);
            fixture.Roots[second].Resize(20);
            fixture.Layout();
            fixture.Move();
            fixture.Start();
            Assert.Equal(80d, fixture.Roots[second].RenderTransform!.Y);
            Assert.Equal(-20d, fixture.Roots[first].RenderTransform!.Y);
        }));
        Test("内部滚动18DIP未回收容器后换位不会让未移动行假回弹", () => With(fixture =>
        {
            var last = fixture.Row.Rules.Last();
            fixture.Panel.LayoutY = -18;
            fixture.Layout();
            fixture.Move();
            fixture.Start();
            Assert.Equal(0d, fixture.Roots[last].RenderTransform!.Y);
            Assert.Equal(2, Storyboard.Active.Count);
        }));
        Test("内部滚动不改变内容坐标时后续全局布局也不扫描行", () => With(fixture =>
        {
            fixture.Layout();
            var samples = FrameworkElement.TransformCalls;
            var containers = fixture.List.ContainerReads;
            for (var index = 0; index < 100; index++)
            {
                fixture.Panel.LayoutY = index * -0.18;
                fixture.Layout();
            }
            Assert.Equal(samples, FrameworkElement.TransformCalls);
            Assert.Equal(containers, fixture.List.ContainerReads);
        }));
        Test("局部尺寸改变只刷新一次快照后恢复静止布局零扫描", () => With(fixture =>
        {
            fixture.Roots[fixture.Row.Rules[0]].Resize(80);
            var samples = FrameworkElement.TransformCalls;
            fixture.Layout();
            Assert.Equal(samples + 3, FrameworkElement.TransformCalls);
            samples = FrameworkElement.TransformCalls;
            for (var index = 0; index < 100; index++) fixture.Layout();
            Assert.Equal(samples, FrameworkElement.TransformCalls);
        }));
        Test("虚拟化未创建的屏外行不会使后续布局一直重试扫描", () => With(fixture =>
        {
            var last = fixture.Row.Rules.Last();
            fixture.List.Containers.Remove(last);
            fixture.List.RaiseContainerChange();
            fixture.Layout();
            var containers = fixture.List.ContainerReads;
            for (var index = 0; index < 100; index++) fixture.Layout();
            Assert.Equal(containers, fixture.List.ContainerReads);
        }));
        Test("容器实现后更新位置快照并在后续移动保留回弹", () => With(fixture =>
        {
            var last = fixture.Row.Rules.Last();
            var container = fixture.List.Containers[last];
            fixture.List.Containers.Remove(last);
            fixture.List.RaiseContainerChange();
            fixture.Layout();
            fixture.List.Containers.Add(last, container);
            fixture.List.RaiseContainerChange();
            fixture.Layout();
            fixture.Row.Rules.Move(2, 0);
            fixture.Start();
            Assert.Equal(100d, fixture.Roots[last].RenderTransform!.Y);
        }));
        Test("禁动画一万次布局回调不再产生三万次Transform采样", () => With(fixture =>
        {
            HomeMotion.ApplyPreference(false);
            var samples = FrameworkElement.TransformCalls;
            for (var index = 0; index < 10000; index++) fixture.List.UpdateLayout();
            Assert.Equal(samples, FrameworkElement.TransformCalls);
            fixture.AssertClean();
        }));
        Test("禁动画拖拽不测before但仍完整提交，重新启用可回弹", () => With(fixture =>
        {
            HomeMotion.ApplyPreference(false);
            var samples = FrameworkElement.TransformCalls;
            fixture.Motion.BeginDrag();
            fixture.Row.Rules.Move(0, 1);
            fixture.Motion.EndDrag();
            Assert.Equal(samples, FrameworkElement.TransformCalls);
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            HomeMotion.ApplyPreference(true);
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("禁动画时Rules.Move不排队、不制造before、不报回弹", () => With(fixture =>
        {
            HomeMotion.ApplyPreference(false);
            fixture.Row.Rules.Move(0, 1);
            Assert.False(fixture.Motion.IsAnimating);
            Assert.False(fixture.Motion.HasSpring);
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            Assert.Null(Before(fixture.Motion));
        }));
        Test("Stop立即取消queue和before，旧回调不能重新测量或开动画", () => With(fixture =>
        {
            fixture.Move();
            Assert.True(fixture.Motion.IsAnimating);
            Assert.NotNull(Before(fixture.Motion));
            fixture.Motion.Stop();
            Assert.False(fixture.Motion.IsAnimating);
            Assert.Null(Before(fixture.Motion));
            var reads = fixture.LayoutReads;
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(reads, fixture.LayoutReads);
            Assert.Equal(0, Storyboard.Begun.Count);
        }));
        Test("关闭应用动画偏好同步清理排队和快照", () => With(fixture =>
        {
            fixture.Move();
            HomeMotion.ApplyPreference(false);
            Assert.False(fixture.Motion.IsAnimating);
            Assert.Null(Before(fixture.Motion));
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
        }));
        Test("关闭应用动画偏好同步清理正在回弹的位移", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
            HomeMotion.ApplyPreference(false);
            fixture.AssertClean();
        }));
        foreach (var active in new[] { false, true })
            Test($"关闭系统动画不等布局就清理{(active ? "正在回弹" : "排队快照")}", () => With(fixture =>
            {
                fixture.Move();
                if (active) fixture.Start();
                var reads = fixture.LayoutReads;
                UISettings.SetAnimationsEnabled(false);
                fixture.AssertClean();
                Assert.Null(Before(fixture.Motion));
                fixture.List.DispatcherQueue.Drain();
                Assert.Equal(reads, fixture.LayoutReads);
            }));
        Test("后台系统关闭通知优先取消低优先级换位队列", () => With(fixture =>
        {
            fixture.Move();
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(2, fixture.List.DispatcherQueue.PendingCount);
            var reads = fixture.LayoutReads;
            fixture.List.DispatcherQueue.DrainOne();
            fixture.AssertClean();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(reads, fixture.LayoutReads);
            Assert.Equal(0, Storyboard.Begun.Count);
        }));
        Test("旧系统通知不能结束后来拖拽的新回弹", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            fixture.Motion.Stop();
            fixture.List.DispatcherQueue.HasThreadAccess = true;
            fixture.Layout();
            fixture.Row.Rules.Move(1, 2);
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
            Storyboard.Advance(SettingsPriorityMotion.DurationMs);
            fixture.AssertClean();
        }));
        Test("后台系统关闭又恢复仍撤销那次回弹，不因新偏好继续旧行程", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            fixture.List.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            fixture.List.DispatcherQueue.Drain();
            fixture.AssertClean();
        }));
        Test("离页旧系统回调不清理重入控制器的快照和时钟", () => With(fixture =>
        {
            var posted = UISettings.Created.Single().CapturePostedEvent();
            fixture.Motion.Detach();
            using var replacement = new PriorityControllerLifetime(fixture.List, fixture.Row);
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            fixture.Move();
            var before = Before(replacement.Motion);
            posted();
            Assert.True(ReferenceEquals(before, Before(replacement.Motion)));
            fixture.List.DispatcherQueue.Drain();
            Assert.True(replacement.Motion.HasSpring);
        }));
        Test("系统关再开不复活旧队列，只有新移动会回弹", () => With(fixture =>
        {
            fixture.Move();
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.Move();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("拖拽中系统关闭仅取消动效，结束仍提交一次", () => With(fixture =>
        {
            fixture.Motion.BeginDrag();
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(0, fixture.Row.EndCalls);
            fixture.Row.Rules.Move(0, 1);
            fixture.Motion.EndDrag();
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            fixture.AssertClean();
        }));
        foreach (var after in new[] { false, true })
            Test($"排序系统观察{(after ? "注册后" : "注册前")}失败保留拖拽提交但不播放", () => With(fixture =>
            {
                fixture.Motion.Detach();
                UISettings.ThrowOnAdd = !after;
                UISettings.ThrowAfterAdd = after;
                using var replacement = new PriorityControllerLifetime(fixture.List, fixture.Row);
                UISettings.ThrowOnAdd = UISettings.ThrowAfterAdd = false;
                replacement.Motion.BeginDrag();
                fixture.Row.Rules.Move(0, 1);
                replacement.Motion.EndDrag();
                fixture.List.DispatcherQueue.Drain();
                Assert.Equal(1, fixture.Row.BeginCalls);
                Assert.Equal(1, fixture.Row.EndCalls);
                Assert.False(replacement.Motion.IsAnimating);
                Assert.Equal(0, Storyboard.Begun.Count);
            }));
        Test("排序系统退订异常不挡住本地时钟和拖拽收尾", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            var posted = UISettings.Created.Single().CapturePostedEvent();
            UISettings.ThrowOnRemove = true;
            fixture.Motion.Detach();
            fixture.AssertClean();
            var reads = fixture.LayoutReads;
            posted();
            Assert.Equal(reads, fixture.LayoutReads);
            Assert.Equal(1, UISettings.Created.Sum(settings => settings.SubscriptionCount));
            UISettings.EndFaultFixture();
        }));
        Test("旧generation回调不得消费替代queue或before", () => With(fixture =>
        {
            fixture.Move();
            fixture.Motion.Stop();
            fixture.Layout();
            fixture.Row.Rules.Move(1, 2);
            var before = Before(fixture.Motion);
            var reads = fixture.LayoutReads;
            Assert.Equal(2, fixture.List.DispatcherQueue.PendingCount);
            fixture.List.DispatcherQueue.DrainOne();
            Assert.True(fixture.Motion.IsAnimating);
            Assert.True(ReferenceEquals(before, Before(fixture.Motion)));
            Assert.Equal(reads, fixture.LayoutReads);
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.List.DispatcherQueue.Drain();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("关闭再开动画不能复活旧queue，只能响应新Rules变化", () => With(fixture =>
        {
            fixture.Move();
            HomeMotion.ApplyPreference(false);
            HomeMotion.ApplyPreference(true);
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.Layout();
            fixture.Row.Rules.Move(1, 2);
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("原生拖拽中关闭动画仍结束两阶段一次但不排queue", () => With(fixture =>
        {
            fixture.Motion.BeginDrag();
            var dragged = fixture.Row.Rules[0];
            fixture.Row.Rules.RemoveAt(0);
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(0, fixture.Row.EndCalls);
            HomeMotion.ApplyPreference(false);
            fixture.Row.Rules.Add(dragged);
            fixture.Motion.EndDrag();
            Assert.Equal(1, fixture.Row.EndCalls);
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            Assert.Null(Before(fixture.Motion));
            fixture.AssertClean();
        }));
        Test("禁动画仍支持拖拽Remove加Add并完整提交两阶段", () => With(fixture =>
        {
            HomeMotion.ApplyPreference(false);
            fixture.Motion.BeginDrag();
            var dragged = fixture.Row.Rules[0];
            fixture.Row.Rules.RemoveAt(0);
            fixture.Row.Rules.Add(dragged);
            fixture.Motion.EndDrag();
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            Assert.Equal(3, fixture.Row.Rules.Count);
            Assert.True(ReferenceEquals(dragged, fixture.Row.Rules.Last()));
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            fixture.AssertClean();
        }));
        Test("拖拽中Stop只取消动画不越权结束业务两阶段", () => With(fixture =>
        {
            fixture.Motion.BeginDrag();
            fixture.Motion.Stop();
            var dragged = fixture.Row.Rules[0];
            fixture.Row.Rules.RemoveAt(0);
            fixture.Row.Rules.Add(dragged);
            Assert.Equal(0, fixture.Row.EndCalls);
            fixture.Motion.EndDrag();
            Assert.Equal(1, fixture.Row.EndCalls);
            fixture.Start();
            fixture.AssertClean();
        }));
        Test("BeginDrag失效上一轮queue且新拖拽快照不被旧callback吃掉", () => With(fixture =>
        {
            fixture.Move();
            fixture.Motion.BeginDrag();
            var dragged = fixture.Row.Rules[0];
            fixture.Row.Rules.RemoveAt(0);
            fixture.Row.Rules.Add(dragged);
            fixture.Motion.EndDrag();
            var before = Before(fixture.Motion);
            fixture.List.DispatcherQueue.DrainOne();
            Assert.True(ReferenceEquals(before, Before(fixture.Motion)));
            Assert.True(fixture.Motion.IsAnimating);
            fixture.List.DispatcherQueue.Drain();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("Detach清理queue和快照且后续移动不产生动画", () => With(fixture =>
        {
            fixture.Move();
            fixture.Motion.Detach();
            Assert.Null(Before(fixture.Motion));
            Assert.False(fixture.Motion.IsAnimating);
            fixture.Row.Rules.Move(0, 1);
            var reads = fixture.LayoutReads;
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(reads, fixture.LayoutReads);
            Assert.Equal(0, Storyboard.Begun.Count);
            Assert.Equal(0, fixture.List.LayoutSubscriberCount);
        }));
        Test("Detach结束尚未结束拖拽恰好一次并不再排queue", () => With(fixture =>
        {
            fixture.Motion.BeginDrag();
            var dragged = fixture.Row.Rules[0];
            fixture.Row.Rules.RemoveAt(0);
            fixture.Row.Rules.Add(dragged);
            fixture.Motion.Detach();
            fixture.Motion.Detach();
            fixture.Motion.EndDrag();
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            fixture.AssertClean();
        }));
        Test("离树callback取消queue后不得TransformToVisual测量", () => With(fixture =>
        {
            fixture.Move();
            fixture.List.XamlRoot = null;
            fixture.List.DispatcherQueue.Drain();
            Assert.False(fixture.Motion.IsAnimating);
            Assert.Null(Before(fixture.Motion));
            Assert.Equal(0, Storyboard.Begun.Count);
        }));
        Test("已经离树的Rules更新不排队", () => With(fixture =>
        {
            fixture.List.XamlRoot = null;
            fixture.Move();
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            Assert.False(fixture.Motion.IsAnimating);
            Assert.Null(Before(fixture.Motion));
        }));
        Test("Dispatcher拒绝入队立即清理before与queue", () => With(fixture =>
        {
            fixture.List.DispatcherQueue.RejectEnqueue = true;
            fixture.Move();
            Assert.False(fixture.Motion.IsAnimating);
            Assert.Null(Before(fixture.Motion));
            Assert.Equal(0, Storyboard.Begun.Count);
        }));
        Test("正常Rules.Move仍同一轮换位两行回弹、380ms关键帧不改", () => With(fixture =>
        {
            var rows = fixture.Row.Rules;
            var rule = rows[0];
            fixture.Move();
            fixture.Start();
            Assert.True(ReferenceEquals(rows, fixture.Row.Rules));
            Assert.True(ReferenceEquals(rule, rows[1]));
            Assert.Equal(2, Storyboard.Active.Count);
            foreach (var board in Storyboard.Active)
            {
                var frames = board.Children.Single();
                Assert.Equal("Y", frames.Property);
                Assert.Equal(380d, frames.Duration.TimeSpan.TotalMilliseconds);
                Assert.True(frames.KeyFrames.Select(frame => frame.KeyTime.TimeSpan.TotalMilliseconds).SequenceEqual(new[] { 0d, 230d, 310d, 380d }));
                Assert.Equal(0d, frames.KeyFrames.Last().Value);
            }
            Storyboard.Advance(379);
            Assert.True(fixture.Motion.IsAnimating);
            Storyboard.Advance(1);
            fixture.AssertClean();
        }));
        Test("同轮两次Rules.Move仅一份queue仍取最终布局", () => With(fixture =>
        {
            fixture.Move();
            fixture.Row.Rules.Move(1, 2);
            Assert.Equal(1, fixture.List.DispatcherQueue.PendingCount);
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
        }));
        Test("活动回弹Stop立即将所有真实模板根Y清零", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            Storyboard.Advance(120);
            fixture.Motion.Stop();
            fixture.AssertClean();
        }));
        Test("已投递旧Completed不得删掉同根的新board或留下非零位移", () => With(fixture =>
        {
            fixture.Move();
            fixture.Start();
            var posted = Storyboard.Active.Select(board => board.CapturePostedCompletion()).ToArray();
            fixture.Motion.Stop();
            fixture.Layout();
            fixture.Row.Rules.Move(1, 0);
            fixture.Start();
            var active = Storyboard.Active.ToArray();
            foreach (var complete in posted) complete();
            Assert.True(fixture.Motion.HasSpring);
            Assert.True(active.SequenceEqual(Storyboard.Active));
            Storyboard.Advance(380);
            fixture.AssertClean();
        }));
        Test("无位移拖拽仍结束一次且不生成假回弹", () => With(fixture =>
        {
            fixture.Motion.BeginDrag();
            fixture.Motion.EndDrag();
            fixture.List.DispatcherQueue.Drain();
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            Assert.Equal(0, Storyboard.Begun.Count);
            fixture.AssertClean();
        }));
        Test("DragItemsStarting边界拒绝非单项或非规则不改业务状态", () => With(fixture =>
        {
            var args = new DragItemsStartingEventArgs();
            fixture.Motion.BeginDrag(args);
            Assert.True(args.Cancel);
            Assert.Equal(0, fixture.Row.BeginCalls);
            args = new DragItemsStartingEventArgs();
            args.Items.Add(new object());
            fixture.Motion.BeginDrag(args);
            Assert.True(args.Cancel);
            Assert.Equal(0, fixture.Row.BeginCalls);
        }));
        Test("布局期间关闭动画不能继续给after开回弹", () => With(fixture =>
        {
            fixture.Move();
            fixture.AfterLayout = () => HomeMotion.ApplyPreference(false);
            fixture.Start();
            fixture.AssertClean();
            Assert.Null(Before(fixture.Motion));
        }));
        foreach (var reduced in new[] { false, true })
            Test($"缓存窗口隐藏时解除排序观察，重开按新位置回弹，精简 {reduced}", () => With(fixture =>
            {
                HomeMotion.SetReduced(reduced);
                for (var round = 0; round < 2; round++)
                {
                    var previous = UISettings.Created.Single().CapturePostedEvent();
                    fixture.Move();
                    fixture.Start();
                    Assert.Equal(!reduced, fixture.Motion.HasSpring);
                    fixture.Motion.Suspend();
                    fixture.Motion.Suspend();
                    fixture.AssertClean();
                    Assert.Equal(0, HomeMotion.Subscribers);
                    Assert.Equal(0, UISettings.Created.Single().SubscriptionCount);
                    Assert.Equal(0, fixture.List.LayoutSubscriberCount);
                    Assert.Equal(0, fixture.List.ContainerSubscriberCount);
                    Assert.Equal(0, fixture.List.SizeSubscriberCount);
                    Assert.True(fixture.Roots.Values.All(root => root.SizeSubscriberCount == 0));
                    var reads = fixture.List.ContainerReads;
                    var calls = fixture.LayoutReads;
                    fixture.Move();
                    HomeMotion.SetReduced(!reduced);
                    HomeMotion.SetReduced(reduced);
                    UISettings.SetAnimationsEnabled(false);
                    UISettings.SetAnimationsEnabled(true);
                    Assert.Equal(calls, fixture.LayoutReads);
                    Assert.Equal(reads, fixture.List.ContainerReads);
                    Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
                    fixture.Motion.Resume();
                    fixture.Motion.Resume();
                    Assert.Equal(1, HomeMotion.Subscribers);
                    Assert.Equal(1, UISettings.Created.Single().SubscriptionCount);
                    Assert.Equal(reduced ? 0 : 1, fixture.List.LayoutSubscriberCount);
                    fixture.List.DispatcherQueue.HasThreadAccess = false;
                    previous();
                    fixture.List.DispatcherQueue.HasThreadAccess = true;
                    Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
                    fixture.AssertClean();
                    var first = fixture.Row.Rules[0];
                    fixture.Move();
                    fixture.Start();
                    Assert.Equal(reduced ? 0d : -50d, fixture.Roots[first].RenderTransform!.Y);
                    Storyboard.Advance(SettingsPriorityMotion.DurationMs);
                    fixture.AssertClean();
                }
            }));
        Test("拖拽中隐藏只提交一次，隐藏时拒绝迟到的开始与完成", () => With(fixture =>
        {
            fixture.Motion.BeginDrag();
            fixture.Move();
            fixture.Motion.Suspend();
            fixture.Motion.EndDrag();
            var args = new DragItemsStartingEventArgs();
            args.Items.Add(fixture.Row.Rules[0]);
            fixture.Motion.BeginDrag(args);
            Assert.True(args.Cancel);
            fixture.Motion.BeginDrag();
            fixture.Motion.EndDrag();
            Assert.Equal(1, fixture.Row.BeginCalls);
            Assert.Equal(1, fixture.Row.EndCalls);
            Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            fixture.Motion.Resume();
            fixture.Motion.BeginDrag();
            fixture.Move();
            fixture.Motion.EndDrag();
            fixture.Start();
            Assert.True(fixture.Motion.HasSpring);
            Assert.Equal(2, fixture.Row.BeginCalls);
            Assert.Equal(2, fixture.Row.EndCalls);
        }));
        Test("隐藏期间才加载的排序列表不订阅，真正离树后重开也不能复活", () => With(fixture =>
        {
            fixture.Motion.Detach();
            var late = new SettingsPriorityMotion(fixture.List, fixture.Row, suspended: true);
            try
            {
                Assert.Equal(0, HomeMotion.Subscribers);
                Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                fixture.Move();
                Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
                late.Resume();
                Assert.Equal(1, HomeMotion.Subscribers);
                fixture.Move();
                Assert.Equal(1, fixture.List.DispatcherQueue.PendingCount);
                late.Suspend();
                late.Detach();
                late.Resume();
                fixture.Start();
                Assert.Equal(0, HomeMotion.Subscribers);
                Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                Assert.Equal(0, Storyboard.Begun.Count);
            }
            finally { late.Detach(); }
        }));
        Test("排序观察退订被拒时不叠挂，静态拖拽仍提交，恢复后仅回弹一轮", () => With(fixture =>
        {
            UISettings.ThrowOnRemove = true;
            try
            {
                fixture.Motion.Suspend();
                fixture.Motion.Resume();
                Assert.Equal(1, UISettings.Created.Single().SubscriptionCount);
                Assert.Equal(0, fixture.List.LayoutSubscriberCount);
                fixture.Motion.BeginDrag();
                fixture.Move();
                fixture.Motion.EndDrag();
                Assert.Equal(1, fixture.Row.EndCalls);
                Assert.Equal(0, fixture.List.DispatcherQueue.PendingCount);
            }
            finally { UISettings.ThrowOnRemove = false; }
            fixture.Motion.Suspend();
            fixture.Motion.Resume();
            Assert.Equal(1, UISettings.Created.Single().SubscriptionCount);
            fixture.Move();
            fixture.Start();
            Assert.Equal(2, Storyboard.Active.Count);
        }));
        PriorityCleanupTests.Register();
        return Run();
    }

    private static object? Before(SettingsPriorityMotion motion) => typeof(SettingsPriorityMotion)
        .GetField("_before", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(motion);

    private static void With(Action<PriorityFixture> run)
    {
        using var fixture = new PriorityFixture();
        run(fixture);
    }
}

internal sealed class PriorityFixture : IDisposable
{
    internal ListView List { get; } = new();
    internal FrameworkElement Panel { get; } = new();
    internal SettingTitleRulesRow Row { get; } = new();
    internal Dictionary<TitleRuleChoice, FrameworkElement> Roots { get; } = [];
    internal SettingsPriorityMotion Motion { get; }
    internal int LayoutReads { get; private set; }
    internal Action? AfterLayout { get; set; }

    internal PriorityFixture(bool reduced = false)
    {
        UISettings.Reset();
        HomeMotion.Reset();
        Storyboard.Reset();
        if (reduced) HomeMotion.SetReduced(true);
        List.ItemsPanelRoot = Panel;
        List.AddChild(Panel);
        foreach (var term in new[] { "双语", "SDH", "简体" })
        {
            var rule = new TitleRuleChoice(term);
            Row.Rules.Add(rule);
            var container = new FrameworkElement();
            var wrapper = new FrameworkElement();
            var root = new FrameworkElement { Name = "PriorityRuleRoot", RenderTransform = new() };
            Panel.AddChild(container);
            container.AddChild(wrapper);
            wrapper.AddChild(root);
            List.Containers.Add(rule, container);
            Roots.Add(rule, root);
        }
        List.LayoutReading = () =>
        {
            LayoutReads++;
            var top = 0d;
            foreach (var rule in Row.Rules)
            {
                if (List.Containers.TryGetValue(rule, out var container)) container.LayoutY = top;
                top += Roots[rule].ActualHeight;
            }
            AfterLayout?.Invoke();
        };
        Motion = new SettingsPriorityMotion(List, Row);
    }

    internal void Move() => Row.Rules.Move(0, 1);
    internal void Layout() => List.UpdateLayout();
    internal void Start() => List.DispatcherQueue.Drain();
    internal void AssertClean()
    {
        Assert.False(Motion.IsAnimating);
        Assert.False(Motion.HasSpring);
        Assert.Equal(0, Storyboard.Active.Count);
        foreach (var root in Roots.Values) Assert.Equal(0d, root.RenderTransform!.Y);
    }
    public void Dispose()
    {
        Motion.Detach();
        Assert.Equal(0, List.LayoutSubscriberCount);
        Assert.Equal(0, List.SizeSubscriberCount);
        Assert.Equal(0, List.ContainerSubscriberCount);
        foreach (var root in Roots.Values) Assert.Equal(0, root.SizeSubscriberCount);
        Assert.Equal(0, HomeMotion.Subscribers);
        Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
        Storyboard.Reset();
        HomeMotion.Reset();
        UISettings.Reset();
    }
}

internal sealed class PriorityControllerLifetime(ListView list, SettingTitleRulesRow row) : IDisposable
{
    internal SettingsPriorityMotion Motion { get; } = new(list, row);
    public void Dispose() => Motion.Detach();
}
