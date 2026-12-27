using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Test("未导航时图片立即放行", () => Assert.True(Gate().IsCompleted));
        Test("最后一个窗口放行后整墙不逐张沿视觉树查找，旧帧与重复停止不提前放行", () =>
        {
            using var first = new Fixture(loaded: true);
            using var second = new Fixture(loaded: true);
            first.Begin();
            first.Attach();
            CompositionTarget.Render();
            second.Begin();
            second.Attach();
            first.Frame.DispatcherQueue.Drain();
            first.Stop();
            first.Stop();
            var image = new FrameworkElement { VisualParent = second.Page };
            Assert.False(OwnerGate(image).IsCompleted);
            CompositionTarget.Render();
            Assert.False(OwnerGate(image).IsCompleted);
            second.Frame.DispatcherQueue.Drain();
            var before = VisualTreeHelper.ParentReads;
            for (var i = 0; i < 30; i++) Assert.True(OwnerGate(image).IsCompletedSuccessfully);
            Assert.Equal(before, VisualTreeHelper.ParentReads);
            second.Begin();
            Assert.False(OwnerGate(image).IsCompleted);
            second.Stop();
            before = VisualTreeHelper.ParentReads;
            Assert.True(OwnerGate(image).IsCompletedSuccessfully);
            Assert.Equal(before, VisualTreeHelper.ParentReads);
        });
        Test("原生回调失去异步上下文时仍取得所属Frame门控", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin();
            var expected = Gate();
            Task<Task> native;
            using (ExecutionContext.SuppressFlow()) native = Task.Run<Task>(() => OwnerGate(fixture.Page));
            while (!native.IsCompleted) Thread.Yield();
            if (native.Exception is { } error) throw error.InnerException ?? error;
            Assert.True(ReferenceEquals(expected, native.Result));
            Assert.False(native.Result.IsCompleted);
        });
        Test("详情尚无视觉父节点时使用Page.Frame取得门控", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin();
            var page = new Page { Frame = fixture.Frame };
            Assert.True(ReferenceEquals(Gate(), OwnerGate(page)));
        });
        Test("同UI线程另一Frame和非浏览窗口不会串入门控", () =>
        {
            using var first = new Fixture();
            using var second = new Fixture();
            first.Begin();
            var firstGate = Gate();
            second.Begin();
            var secondGate = Gate();
            Assert.True(ReferenceEquals(firstGate, OwnerGate(first.Page)));
            Assert.True(ReferenceEquals(secondGate, OwnerGate(second.Page)));
            Assert.True(OwnerGate(new FrameworkElement()).IsCompletedSuccessfully);
            first.Stop();
            Assert.True(firstGate.IsCompletedSuccessfully);
            Assert.False(secondGate.IsCompleted);
            Assert.True(ReferenceEquals(secondGate, OwnerGate(second.Page)));
        });
        Test("owner捕获的旧Task不会被后续Frame门控替换", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin();
            var captured = OwnerGate(fixture.Page);
            fixture.Begin();
            var next = OwnerGate(fixture.Page);
            Assert.True(captured.IsCompletedSuccessfully);
            Assert.False(next.IsCompleted);
            Assert.False(ReferenceEquals(captured, next));
        });
        Test("未进入原生UI树的调用不等待首帧", () =>
        {
            using var fixture = new Fixture();
            fixture.Frame.Unload();
            fixture.Begin();
            Assert.True(Gate().IsCompletedSuccessfully);
        });
        Test("新页先加载并呈现一帧后才在低优先级放行图片", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin();
            var gate = Gate();
            Assert.False(gate.IsCompleted);
            fixture.Attach();
            Assert.False(gate.IsCompleted);
            fixture.Page.Load();
            Assert.True(fixture.Frame.Opacity > 0 && fixture.Frame.Opacity < 1);
            Assert.False(gate.IsCompleted);
            CompositionTarget.Render();
            Assert.False(gate.IsCompleted);
            Assert.Equal(DispatcherQueuePriority.Low, fixture.Frame.DispatcherQueue.LastPriority!.Value);
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("页面动效没有退出等待且只动透明度", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            fixture.Attach();
            var board = Storyboard.Created.Last();
            Assert.True(board.IsRunning);
            Assert.Equal(1, board.Children.Count);
            var fade = board.Children.Single();
            Assert.Equal("Opacity", fade.Property);
            Assert.True(ReferenceEquals(fixture.Frame, fade.Target));
            Assert.True(fade.From is > 0 and < 1);
            Assert.Equal(1d, fade.To!.Value);
            Assert.True(fade.BeginTime is null || fade.BeginTime == TimeSpan.Zero);
            Assert.True(fade.Duration.TimeSpan.TotalMilliseconds <= 200);
        });
        foreach (var mode in new[] { NavigationMode.New, NavigationMode.Refresh })
            Test("非历史导航只淡入，不借用前进位移 " + mode, () =>
            {
                using var fixture = new Fixture(loaded: true);
                fixture.Frame.RenderTransform = new TranslateTransform();
                fixture.Begin(BrowseMotion.Fade, navigationMode: mode);
                fixture.Attach();
                Assert.Equal("Opacity", Storyboard.Created.Last().Children.Single().Property);
            });
        foreach (var direction in new[] { -1, 1 })
            Test("浏览历史方向与中断快速接续 " + direction, () =>
            {
                using var fixture = new Fixture(loaded: true);
                fixture.Frame.RenderTransform = new TranslateTransform();
                fixture.Begin(BrowseMotion.Fade, navigationMode: direction < 0 ? NavigationMode.Back : NavigationMode.Forward);
                fixture.Attach();
                var first = Storyboard.Created.Last();
                var slide = first.Children.Single(child => child.Property == "X");
                Assert.True(ReferenceEquals(fixture.Frame.RenderTransform, slide.Target));
                Assert.Equal(direction * 9d, slide.From!.Value);
                Assert.Equal(0d, slide.To!.Value);
                Assert.False(slide.EnableDependentAnimation);
                var stale = first.LateCompletion();
                fixture.Begin(BrowseMotion.Fade, navigationMode: direction > 0 ? NavigationMode.Back : NavigationMode.Forward);
                fixture.Attach();
                var fast = Storyboard.Created.Last();
                stale();
                Assert.False(first.IsRunning);
                Assert.True(fast.IsRunning);
                Assert.Equal("Opacity", fast.Children.Single().Property);
                Assert.True(fast.Children.Single().Duration.TimeSpan < slide.Duration.TimeSpan);
                HomeMotion.ApplyPreference(false);
                Assert.False(fast.IsRunning);
                Assert.Equal(1d, fixture.Frame.Opacity);
            });
        Test("侧栏库淡入早于Loaded，列表等到目标页首帧后", () =>
        {
            using var fixture = new Fixture();
            var count = Storyboard.Created.Count;
            fixture.Begin(prioritizeFirstFrame: true);
            var page = fixture.OpenPage();
            fixture.Attach();
            Assert.False(page.IsLoaded);
            Assert.Equal(count + 1, Storyboard.Created.Count);
            var fade = Storyboard.Created.Last();
            Assert.True(fade.IsRunning);
            Assert.True(fixture.Frame.Opacity is > 0 and < 1);
            var load = BrowsePresentation.WaitToLoadLibraryAsync(page);
            fade.Complete();
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.False(load.IsCompleted);

            page.Load();
            Assert.Equal(count + 1, Storyboard.Created.Count);
            Assert.False(load.IsCompleted);
            CompositionTarget.Render();
            Assert.False(load.IsCompleted);
            Assert.Equal(DispatcherQueuePriority.Low, fixture.Frame.DispatcherQueue.LastPriority!.Value);
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(load.IsCompletedSuccessfully);
        });
        Test("关闭动效时侧栏库仍先显示首帧，普通导航直接加载列表", () =>
        {
            using var fixture = new Fixture();
            HomeMotion.ApplyPreference(false);
            var count = Storyboard.Created.Count;
            fixture.Begin(BrowseMotion.None, prioritizeFirstFrame: true);
            var page = fixture.OpenPage();
            fixture.Attach();
            var load = BrowsePresentation.WaitToLoadLibraryAsync(page);
            page.Load();
            Assert.Equal(count, Storyboard.Created.Count);
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(load.IsCompleted);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(load.IsCompletedSuccessfully);

            fixture.Begin();
            var ordinary = fixture.OpenPage();
            fixture.Attach();
            Assert.False(OwnerGate(ordinary).IsCompleted);
            Assert.True(BrowsePresentation.WaitToLoadLibraryAsync(ordinary).IsCompletedSuccessfully);
        });
        Test("快速切库使旧列表等待退出，迟到的首帧回调不放行新库", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin(prioritizeFirstFrame: true);
            var first = fixture.OpenPage();
            fixture.Attach();
            var firstLoad = BrowsePresentation.WaitToLoadLibraryAsync(first);
            first.Load();
            var lateRender = CompositionTarget.LateRender();
            CompositionTarget.Render();
            Assert.False(firstLoad.IsCompleted);

            fixture.Begin(prioritizeFirstFrame: true);
            var second = fixture.OpenPage();
            fixture.Attach();
            var secondLoad = BrowsePresentation.WaitToLoadLibraryAsync(second);
            lateRender();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(firstLoad.IsCompletedSuccessfully);
            Assert.False(secondLoad.IsCompleted);
            second.Load();
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(secondLoad.IsCompletedSuccessfully);
        });
        Test("快速换页释放旧图片等待且迟到Loaded不能启动旧页", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin();
            var oldGate = Gate();
            fixture.Attach();
            var late = fixture.Page.LateLoad();
            fixture.Begin();
            var gate = Gate();
            Assert.True(oldGate.IsCompletedSuccessfully);
            Assert.False(gate.IsCompleted);
            var count = Storyboard.Created.Count;
            late();
            Assert.Equal(count, Storyboard.Created.Count);
            Assert.False(gate.IsCompleted);
            Assert.Equal(0, fixture.Page.LoadedHandlers);
        });
        Test("旧渲染和排队放行不能完成下一页的等待", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            fixture.Attach();
            var late = CompositionTarget.LateRender();
            CompositionTarget.Render();
            fixture.Begin();
            var gate = Gate();
            late();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.False(gate.IsCompleted);
        });
        Test("旧动效完成不能把下一次淡入提前落定", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            fixture.Attach();
            var old = Storyboard.Created.Last();
            var late = old.LateCompletion();
            fixture.Begin();
            fixture.Attach();
            var next = Storyboard.Created.Last();
            late();
            Assert.True(next.IsRunning);
            Assert.True(fixture.Frame.Opacity < 1);
            Assert.Equal(0, old.Handlers);
            next.Complete();
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(next.IsRunning);
        });
        Test("离页和身份释放取消动画并放行全部等待", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            var gate = Gate();
            fixture.Attach();
            fixture.Page.Unload();
            Assert.True(gate.IsCompletedSuccessfully);
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.Equal(0, CompositionTarget.HandlerCount);
            Assert.Equal(0, fixture.Page.UnloadedHandlers);
            fixture.Begin();
            gate = Gate();
            fixture.Stop();
            Assert.True(gate.IsCompletedSuccessfully);
            Assert.True(Gate().IsCompletedSuccessfully);
        });
        Test("关闭应用动效即时落定但图片继续等待首帧", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            var gate = Gate();
            fixture.Attach();
            HomeMotion.ApplyPreference(false);
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(Storyboard.Created.Last().IsRunning);
            Assert.False(gate.IsCompleted);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("系统关闭动效即时落定且不阻塞图片", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            var gate = Gate();
            fixture.Attach();
            UISettings.Created.Last().Change(false);
            fixture.Frame.DispatcherQueue.Drain();
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(gate.IsCompleted);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        foreach (var mode in new[] { NavigationMode.New, NavigationMode.Back, NavigationMode.Forward })
            Test("精简浏览只用短淡入，中断后仍无横移 " + mode, () =>
            {
                using var fixture = new Fixture(loaded: true);
                HomeMotion.ApplyPreference(true, reduced: true);
                fixture.Frame.RenderTransform = new TranslateTransform();
                foreach (var interrupted in new[] { false, true })
                {
                    fixture.Begin(BrowseMotion.Fade, navigationMode: mode);
                    fixture.Attach();
                    var board = Storyboard.Created.Last();
                    Assert.True(board.IsRunning);
                    Assert.Equal(1, board.Children.Count);
                    var fade = board.Children.Single();
                    Assert.Equal("Opacity", fade.Property);
                    Assert.Equal(TimeSpan.FromMilliseconds(100), fade.Duration.TimeSpan);
                    Assert.Equal(interrupted ? 0.92 : 0.8, fade.From!.Value);
                    Assert.Equal(1d, fade.To!.Value);
                }
            });
        foreach (var reduced in new[] { false, true })
            Test("切换完整与精简只终止旧转场，不提前放行首帧，原精简=" + reduced, () =>
            {
                using var fixture = new Fixture(loaded: true);
                HomeMotion.ApplyPreference(true, reduced);
                fixture.Frame.RenderTransform = new TranslateTransform();
                fixture.Begin(BrowseMotion.Fade, navigationMode: NavigationMode.Back);
                fixture.Attach();
                var gate = Gate();
                var old = Storyboard.Created.Last();
                var late = old.LateCompletion();
                HomeMotion.ChangeGpu();
                Assert.True(old.IsRunning);
                HomeMotion.ApplyPreference(true, !reduced);
                Assert.False(old.IsRunning);
                Assert.Equal(0, old.Handlers);
                Assert.Equal(1d, fixture.Frame.Opacity);
                Assert.False(gate.IsCompleted);
                CompositionTarget.Render();
                fixture.Frame.DispatcherQueue.Drain();
                Assert.True(gate.IsCompletedSuccessfully);
                fixture.Begin(BrowseMotion.Fade, navigationMode: NavigationMode.Forward);
                fixture.Attach();
                late();
                var next = Storyboard.Created.Last();
                Assert.True(next.IsRunning);
                Assert.Equal(reduced ? 2 : 1, next.Children.Count);
                Assert.Equal(TimeSpan.FromMilliseconds(reduced ? 180 : 100), next.Children[0].Duration.TimeSpan);
            });
        foreach (var changePage in new[] { false, true })
            Test("系统同轮关开只撤销当时的浏览转场，中间换页=" + changePage, () =>
            {
                using var fixture = new Fixture(loaded: true);
                fixture.Begin();
                fixture.Attach();
                var old = Storyboard.Created.Last();
                var settings = UISettings.Created.Last();
                settings.Change(false);
                settings.Change(true);
                if (changePage)
                {
                    fixture.Begin();
                    fixture.Attach();
                }
                var gate = OwnerGate(fixture.Page);
                fixture.Frame.DispatcherQueue.Drain();
                Assert.False(old.IsRunning);
                Assert.Equal(0, old.Handlers);
                Assert.Equal(changePage, Storyboard.Created.Last().IsRunning);
                Assert.Equal(changePage, fixture.Frame.Opacity < 1);
                Assert.Equal(changePage ? 1 : 0, settings.Handlers);
                Assert.False(gate.IsCompleted);
                CompositionTarget.Render();
                fixture.Frame.DispatcherQueue.Drain();
                Assert.True(gate.IsCompletedSuccessfully);
            });
        Test("前台系统关闭动效在通知返回前撤销两个窗口的转场", () =>
        {
            using var first = new Fixture(loaded: true);
            using var second = new Fixture(loaded: true);
            first.Frame.DispatcherQueue.HasThreadAccess = second.Frame.DispatcherQueue.HasThreadAccess = true;
            first.Begin();
            first.Attach();
            second.Begin();
            second.Attach();
            foreach (var settings in UISettings.Created) settings.Change(false);
            Assert.Equal(1d, first.Frame.Opacity);
            Assert.Equal(1d, second.Frame.Opacity);
            Assert.False(OwnerGate(first.Page).IsCompleted);
            Assert.False(OwnerGate(second.Page).IsCompleted);
        });
        foreach (var rejected in new[] { false, true })
            Test("离页后系统事件不保留浏览窗口，退订失败=" + rejected, () =>
            {
                var (frame, drain) = LeaveWithNotification(rejected);
                try
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Assert.False(frame.IsAlive);
                }
                finally
                {
                    drain();
                    UISettings.Created.Last().ReleaseFaultEndpoint();
                }
            });
        Test("动画关闭时首帧门控仍能放行", () =>
        {
            using var fixture = new Fixture(loaded: true);
            HomeMotion.ApplyPreference(false);
            var count = Storyboard.Created.Count;
            fixture.Begin();
            var gate = Gate();
            fixture.Attach();
            Assert.Equal(count, Storyboard.Created.Count);
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(gate.IsCompleted);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("渲染后的队列拒绝不会无限等待", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            var gate = Gate();
            fixture.Attach();
            fixture.Frame.DispatcherQueue.Reject = true;
            CompositionTarget.Render();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("原生动画失败仍显示内容并放行图片", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            var gate = Gate();
            Storyboard.FailNextBegin = true;
            fixture.Attach();
            Assert.Equal(1d, fixture.Frame.Opacity);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("后台延续持有自己的访问等待而不串入后续导航", () =>
        {
            using var queue = new UiQueue();
            queue.Run(async () =>
            {
                using var fixture = new Fixture();
                fixture.Begin();
                var old = Gate();
                var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var background = Task.Run(async () =>
                {
                    await resume.Task.ConfigureAwait(false);
                    return Gate();
                });
                fixture.Begin();
                var next = Gate();
                resume.SetResult();
                Assert.True(ReferenceEquals(old, await background));
                Assert.True(old.IsCompletedSuccessfully);
                Assert.False(next.IsCompleted);
            });
        });
        Test("空导航目标立即取消等待", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin();
            var gate = Gate();
            fixture.Frame.Content = null;
            fixture.Attach();
            Assert.True(gate.IsCompletedSuccessfully);
            Assert.Equal(1d, fixture.Frame.Opacity);
        });
        Test("关联动画成功抑制整页淡入但首帧图片门控保持", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin(deferMotion: true);
            var gate = Gate();
            fixture.Attach();
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(Storyboard.Created.Any(board => board.IsRunning));
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: true);
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(gate.IsCompleted);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("关联动画失败恢复原淡入，图片仍等所属Frame首帧", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin(deferMotion: true);
            var gate = Gate();
            fixture.Attach();
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: false);
            Assert.Equal(0.8d, fixture.Frame.Opacity);
            Assert.True(Storyboard.Created.Any(board => board.IsRunning));
            Assert.False(gate.IsCompleted);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(gate.IsCompletedSuccessfully);
        });
        Test("关联动画先成功再Loaded不重复整页动效", () =>
        {
            using var fixture = new Fixture();
            fixture.Begin(deferMotion: true);
            fixture.Attach();
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: true);
            fixture.Page.Load();
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.False(Storyboard.Created.Any(board => board.IsRunning));
        });
        foreach (var add in new[] { UISettings.EventFailure.Before, UISettings.EventFailure.After })
            foreach (var remove in new[] { UISettings.EventFailure.Before, UISettings.EventFailure.After })
                Test($"首帧系统事件订阅{add}退订{remove}失败不挂住图片门控", () =>
                {
                    using var fixture = new Fixture(loaded: true);
                    fixture.Begin();
                    var gate = Gate();
                    UISettings.AddFailure = add;
                    UISettings.RemoveFailure = remove;
                    fixture.Attach();
                    Assert.Equal(1d, fixture.Frame.Opacity);
                    Assert.False(gate.IsCompleted);
                    var failed = UISettings.Created.Last();
                    var stale = failed.CaptureChange();
                    fixture.Stop();
                    Assert.True(gate.IsCompletedSuccessfully);
                    UISettings.AddFailure = UISettings.EventFailure.None;
                    UISettings.RemoveFailure = UISettings.EventFailure.None;
                    fixture.Begin();
                    fixture.Attach();
                    var latest = Storyboard.Created.Last();
                    UISettings.Enabled = false;
                    stale();
                    fixture.Frame.DispatcherQueue.Drain();
                    Assert.True(latest.IsRunning, "旧失败观察不能停止新动画");
                    UISettings.Enabled = true;
                    Assert.Equal(1, failed.Handlers);
                });
        foreach (var presentation in new[] { BrowseMotion.Native, BrowseMotion.None })
        {
            Test("独立呈现策略仍释放首帧图片，不创建自定义淡入/" + presentation, () =>
            {
                using var fixture = new Fixture(loaded: true);
                var before = Storyboard.Created.Count;
                fixture.Begin(presentation);
                var gate = Gate();
                fixture.Attach();
                Assert.False(gate.IsCompleted);
                Assert.Equal(before, Storyboard.Created.Count);
                BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: false);
                Assert.Equal(before, Storyboard.Created.Count);
                CompositionTarget.Render();
                fixture.Frame.DispatcherQueue.Drain();
                Assert.True(gate.IsCompletedSuccessfully);
                Assert.Equal(1d, fixture.Frame.Opacity);
            });
        }
        Test("关联启动后的迟到失败与完成不再补播整页", () =>
        {
            using var fixture = new Fixture(loaded: true);
            var before = Storyboard.Created.Count;
            fixture.Begin(deferMotion: true);
            fixture.Attach();
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: true);
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: false);
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: true);
            Assert.Equal(before, Storyboard.Created.Count);
            Assert.Equal(1d, fixture.Frame.Opacity);
        });
        Test("关联启动拒绝只补一次淡入，完成后旧失败不能重播", () =>
        {
            using var fixture = new Fixture(loaded: true);
            var before = Storyboard.Created.Count;
            fixture.Begin(deferMotion: true);
            fixture.Attach();
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: false);
            Assert.Equal(before + 1, Storyboard.Created.Count);
            Storyboard.Created.Last().Complete();
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: false);
            Assert.Equal(before + 1, Storyboard.Created.Count);
            Assert.Equal(1d, fixture.Frame.Opacity);
        });
        Test("下一次原生呈现不会继承待决关联的回退", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin(deferMotion: true);
            var oldGate = Gate();
            fixture.Attach();
            var lateFrame = CompositionTarget.LateRender();
            var before = Storyboard.Created.Count;
            fixture.Begin(BrowseMotion.Native);
            var currentGate = Gate();
            fixture.Attach();
            lateFrame();
            BrowsePresentation.ResolveConnectedMotion(fixture.Frame, started: false);
            Assert.True(oldGate.IsCompletedSuccessfully);
            Assert.False(currentGate.IsCompleted);
            Assert.Equal(before, Storyboard.Created.Count);
            CompositionTarget.Render();
            fixture.Frame.DispatcherQueue.Drain();
            Assert.True(currentGate.IsCompletedSuccessfully);
        });
        Test("原生Storyboard.Stop抛错仍放行所有图片与本地透明终值", () =>
        {
            using var fixture = new Fixture(loaded: true);
            fixture.Begin();
            var gate = Gate();
            fixture.Attach();
            var board = Storyboard.Created.Last();
            board.ThrowOnStop = true;
            fixture.Stop();
            Assert.True(gate.IsCompletedSuccessfully);
            Assert.Equal(1d, fixture.Frame.Opacity);
            Assert.Equal(0, board.Handlers);
            board.ThrowOnStop = false;
            board.Stop();
        });
        return Run();
    }

    private static Type Production => Assembly.GetExecutingAssembly().GetType("Momoka.Shell.Presentation.BrowsePresentation")
        ?? throw new AssertionException("Current production BrowsePresentation is missing");

    private static Task Gate() => (Task)Production.GetMethod("WaitForImagesAsync", BindingFlags.Static | BindingFlags.NonPublic, [])!.Invoke(null, null)!;

    private static Task OwnerGate(DependencyObject owner)
    {
        var method = Production.GetMethod("WaitForImagesAsync", BindingFlags.Static | BindingFlags.NonPublic, [typeof(DependencyObject)])
            ?? throw new AssertionException("Current production owner image gate is missing");
        return (Task)method.Invoke(null, [owner])!;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference Frame, Action Drain) LeaveWithNotification(bool rejected)
    {
        var fixture = new Fixture(loaded: true);
        fixture.Begin();
        fixture.Attach();
        var queue = fixture.Frame.DispatcherQueue;
        if (rejected) UISettings.RemoveFailure = UISettings.EventFailure.Before;
        else UISettings.Created.Last().Change(false);
        fixture.Stop();
        // 测试记录器本身保存了轨道的 Target，单独排除这条强引用。
        Storyboard.Created.Last().Children.Clear();
        UISettings.RemoveFailure = UISettings.EventFailure.None;
        UISettings.Enabled = true;
        return (new WeakReference(fixture.Frame), queue.Drain);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly object _presentation;
        public Frame Frame { get; } = new();
        public FrameworkElement Page { get; } = new();
        public Fixture(bool loaded = false)
        {
            HomeMotion.ApplyPreference(true);
            UISettings.Enabled = true;
            UISettings.AddFailure = UISettings.EventFailure.None;
            UISettings.RemoveFailure = UISettings.EventFailure.None;
            Frame.Load();
            Frame.Content = Page;
            Page.VisualParent = Frame;
            if (loaded) Page.Load();
            _presentation = Activator.CreateInstance(Production, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null, [Frame], null)!;
        }
        public void Begin(bool deferMotion = false, bool prioritizeFirstFrame = false) =>
            Begin(deferMotion ? BrowseMotion.ConnectedPending : BrowseMotion.Fade, prioritizeFirstFrame);
        public void Begin(BrowseMotion motion, bool prioritizeFirstFrame = false, NavigationMode navigationMode = NavigationMode.New) =>
            Production.GetMethod("Begin", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_presentation, [motion, prioritizeFirstFrame, navigationMode]);
        public Page OpenPage()
        {
            var page = new Page { Frame = Frame, VisualParent = Frame };
            Frame.Content = page;
            return page;
        }
        public void Attach() => Invoke("Attach");
        public void Stop() => Invoke("Stop");
        private void Invoke(string name) => Production.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_presentation, null);
        public void Dispose()
        {
            Stop();
            Frame.DispatcherQueue.Drain();
            HomeMotion.ApplyPreference(true);
            UISettings.Enabled = true;
            UISettings.AddFailure = UISettings.EventFailure.None;
            UISettings.RemoveFailure = UISettings.EventFailure.None;
        }
    }
}
