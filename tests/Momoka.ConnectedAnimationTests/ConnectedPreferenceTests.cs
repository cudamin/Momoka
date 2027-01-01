using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterConnectedPreferences()
    {
        foreach (var reduced in new[] { true, false })
        {
            var level = reduced ? "精简" : "关闭";
            Test(level + "档点击海报、人物仍导航一次，不保留来源、强制布局或创建关联时钟", () =>
            {
                var animations = ConnectedAnimationService.Created.Count;
                var timers = DispatcherTimer.Created.Count;
                using (var card = new Fixture())
                {
                    HomeMotion.Change(reduced, reduced: reduced);
                    var page = new Page { Frame = card.Frame };
                    card.Source.Parent = page;
                    card.Frame.Content = page;
                    var navigations = 0;
                    CardDetailTransition.Navigate(page, card.Source, () =>
                    {
                        navigations++;
                        card.Frame.Content = card.Target;
                        CardDetailTransition.Attach(card.Target, card.Item);
                    });
                    Assert.Equal(1, navigations);
                    Assert.True(ReferenceEquals(card.Frame.Content, card.Target));
                    Assert.Equal(0, card.Source.Retentions);
                    Assert.Equal(0, card.Target.ForcedLayouts);
                    Assert.False(CardDetailTransition.BeginReturn(card.Target));
                }
                using (var person = new PersonFixture())
                {
                    HomeMotion.Change(reduced, reduced: reduced);
                    var page = new Page { Frame = person.Frame };
                    person.Frame.Content = page;
                    var navigations = 0;
                    PersonTransition.Navigate(page, person.Source, () =>
                    {
                        navigations++;
                        person.Frame.Content = person.TargetPage;
                        PersonTransition.Attach(person.TargetPage, person.Item, person.TargetImage);
                    });
                    Assert.Equal(1, navigations);
                    Assert.True(ReferenceEquals(person.Frame.Content, person.TargetPage));
                    Assert.Equal(0, person.Source.Retentions);
                }
                Assert.Equal(animations, ConnectedAnimationService.Created.Count);
                Assert.Equal(timers, DispatcherTimer.Created.Count);
            });
            Test(level + "档不准备标题搜索或音乐封面，搜索仍呈现并仅在空内容时聚焦", () =>
            {
                using var fixture = new Fixture();
                HomeMotion.Change(reduced, reduced: reduced);
                var animations = ConnectedAnimationService.Created.Count;
                var timers = DispatcherQueueTimer.Created.Count;
                TitleSearchTransition.ResetOutcome();
                try
                {
                    Assert.False(TitleSearchTransition.Prepare(fixture.Frame, fixture.Source));
                    Assert.Equal("idle", TitleSearchTransition.LastOutcome);
                    var surface = fixture.Target;
                    var input = new FrameworkElement { XamlRoot = fixture.Frame.XamlRoot };
                    TitleSearchTransition.Attach(fixture.Frame, input, surface, empty: false, () => true);
                    Assert.True(input.Focused is null);
                    TitleSearchTransition.Attach(fixture.Frame, input, surface, empty: true, () => true);
                    Assert.True(input.Focused is FocusState.Programmatic);
                    Assert.Equal(2, surface.Reveals);
                    Assert.False(new MusicArtworkTransition().Prepare(fixture.Source, fixture.Source.ConnectedPoster,
                        fixture.Target, fixture.Target.ConnectedPoster, "track", () => "track"));
                    Assert.Equal(animations, ConnectedAnimationService.Created.Count);
                    Assert.Equal(timers, DispatcherQueueTimer.Created.Count);
                }
                finally { fixture.Frame.Unload(); }
            });
        }

        foreach (var person in new[] { false, true })
        {
            var path = person ? "人物" : "海报";
            Test(path + "在平台准备中切精简仍解锁图片，恢复完整不能重放旧票", () =>
            {
                using var fixture = new Fixture();
                if (person) fixture.Item.Type = "Person";
                ConnectedAnimationService.Preparing = () => HomeMotion.Change(true, reduced: true);
                var timers = DispatcherTimer.Created.Count;
                Assert.False(person ? PersonTransition.Prepare(fixture.Frame, fixture.Source) : fixture.Prepare());
                HomeMotion.Change(true);
                var animation = ConnectedAnimationService.Created.Last();
                Assert.Equal(1, animation.CancelCalls);
                Assert.Equal(0, animation.StartCalls);
                Assert.Equal(timers, DispatcherTimer.Created.Count);
                Assert.Equal(0, fixture.Source.Retentions);
                Assert.False(fixture.Frame.HasNavigationHandlers);
            });
            foreach (var started in new[] { false, true })
                Test(path + (started ? "启动后" : "等待布局时") + "切精简取消并保持原导航结算", () =>
                {
                    using var fixture = new Fixture();
                    if (person) fixture.Item.Type = "Person";
                    Assert.True(person ? PersonTransition.Prepare(fixture.Frame, fixture.Source) : fixture.Prepare());
                    var animation = ConnectedAnimationService.Created.Last();
                    if (started)
                    {
                        if (person) PersonTransition.Attach(fixture.Target, fixture.Item, fixture.Target.ConnectedPoster);
                        else CardDetailTransition.Attach(fixture.Target, fixture.Item);
                    }
                    var late = animation.LateComplete();
                    HomeMotion.Change(true, reduced: true);
                    Assert.True(HomeMotion.AnimationsEnabled);
                    Assert.Equal(1, animation.CancelCalls);
                    Assert.Equal(0, fixture.Source.Retentions);
                    Assert.Null(animation.Handlers);
                    Assert.Null(HomeMotion.Handlers);
                    HomeMotion.Change(true);
                    late();
                    fixture.Target.Layout();
                    Assert.Equal(started ? 1 : 0, animation.StartCalls);
                    Assert.True(BrowsePresentation.Results.Count > 0 && BrowsePresentation.Results.All(result => result.Started == started));
                });
        }

        foreach (var path in new[] { "海报", "人物", "搜索", "音乐封面" })
            foreach (var started in new[] { false, true })
                Test(path + (started ? "启动后" : "准备后") + "系统关闭又恢复，分派时不能保留旧动画", () =>
                {
                    using var fixture = new Fixture();
                    var frame = fixture.Frame;
                    var music = new MusicArtworkTransition();
                    var input = new FrameworkElement { XamlRoot = frame.XamlRoot };
                    if (path == "人物") fixture.Item.Type = "Person";
                    try
                    {
                        Assert.True(path switch
                        {
                            "人物" => PersonTransition.Prepare(frame, fixture.Source),
                            "搜索" => TitleSearchTransition.Prepare(frame, fixture.Source),
                            "音乐封面" => music.Prepare(fixture.Source, fixture.Source.ConnectedPoster,
                                fixture.Target, fixture.Target.ConnectedPoster, "track", () => "track"),
                            _ => fixture.Prepare()
                        });
                        var animation = ConnectedAnimationService.Created.Last();
                        if (started) Attach();
                        var late = animation.LateComplete();
                        var queue = path == "音乐封面" ? fixture.Target.DispatcherQueue : frame.DispatcherQueue;
                        queue.HasThreadAccess = false;
                        UISettings.Change(false);
                        UISettings.Change(true);
                        queue.HasThreadAccess = true;
                        queue.Drain();
                        Assert.Equal(1, animation.CancelCalls);
                        Assert.Equal(0, fixture.Source.Retentions);
                        Assert.Null(animation.Handlers);
                        Assert.Null(HomeMotion.Handlers);
                        if (!started) Attach();
                        late();
                        fixture.Target.Layout();
                        Assert.Equal(started ? 1 : 0, animation.StartCalls);
                        if (path == "搜索") Assert.True(input.Focused is FocusState.Programmatic);
                    }
                    finally { music.Cancel(); frame.Unload(); }

                    void Attach()
                    {
                        switch (path)
                        {
                            case "人物": PersonTransition.Attach(fixture.Target, fixture.Item, fixture.Target.ConnectedPoster); break;
                            case "搜索": TitleSearchTransition.Attach(frame, input, fixture.Target, empty: true, () => true); break;
                            case "音乐封面": music.Start(); break;
                            default: CardDetailTransition.Attach(fixture.Target, fixture.Item); break;
                        }
                    }
                });

        Test("详情抢排时系统已关动画且通知仍在队列，等 Loaded 再回退普通导航", () =>
        {
            using var fixture = new Fixture();
            Assert.True(fixture.Prepare());
            var animation = ConnectedAnimationService.Created.Last();
            fixture.Target.IsLoaded = false;
            fixture.Target.DuringLayout = () => UISettings.Enabled = false;
            CardDetailTransition.Attach(fixture.Target, fixture.Item);
            Assert.Equal(0, animation.StartCalls);
            Assert.Equal(0, BrowsePresentation.Results.Count);
            fixture.Target.Load();
            Assert.Equal(1, animation.CancelCalls);
            Assert.True(BrowsePresentation.Results.Count > 0 && BrowsePresentation.Results.All(result => !result.Started));
            Assert.Equal(0, fixture.Source.Retentions);
        });

        foreach (var stage in new[] { "准备前", "排队", "启动后" })
            Test("海报返回" + stage + "切精简，旧队列不再补播", () =>
            {
                using var fixture = new Fixture();
                Assert.True(fixture.Prepare());
                CardDetailTransition.Attach(fixture.Target, fixture.Item);
                ConnectedAnimationService.Created.Last().Complete();
                if (stage == "准备前")
                {
                    HomeMotion.Change(true, reduced: true);
                    Assert.False(CardDetailTransition.BeginReturn(fixture.Target));
                    Assert.Equal(0, fixture.Source.ReturnSettles);
                    return;
                }
                Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
                fixture.Frame.Content = fixture.Source;
                CardDetailTransition.CompleteReturn(fixture.Frame);
                var animation = ConnectedAnimationService.Created.Last();
                if (stage == "启动后") fixture.Frame.DispatcherQueue.Drain();
                HomeMotion.Change(true, reduced: true);
                HomeMotion.Change(true);
                fixture.Frame.DispatcherQueue.Drain();
                Assert.False(CardDetailTransition.Returning(fixture.Frame));
                Assert.Equal(stage == "启动后" ? 1 : 0, animation.StartCalls);
                Assert.Equal(1, animation.CancelCalls);
            });

        foreach (var stage in new[] { "准备后", "运行中" })
            Test("音乐封面" + stage + "切精简释放旧封面，恢复完整后不再补播", () =>
            {
                using var fixture = new Fixture();
                var transition = new MusicArtworkTransition();
                try
                {
                    Assert.True(transition.Prepare(fixture.Source, fixture.Source.ConnectedPoster,
                        fixture.Target, fixture.Target.ConnectedPoster, "track", () => "track"));
                    var animation = ConnectedAnimationService.Created.Last();
                    if (stage == "运行中") transition.Start();
                    HomeMotion.Change(true, reduced: true);
                    HomeMotion.Change(true);
                    transition.Start();
                    Assert.Equal(1, animation.CancelCalls);
                    Assert.Equal(stage == "运行中" ? 1 : 0, animation.StartCalls);
                    Assert.False(transition.IsRunning || fixture.Target.HasLayoutHandlers || fixture.Target.HasUnloadedHandlers);
                    Assert.Null(animation.Handlers);
                    Assert.Null(HomeMotion.Handlers);
                }
                finally { transition.Cancel(); }
            });

        RegisterTitleSearchPreferences();
    }

    private static void RegisterTitleSearchPreferences()
    {
        Test("标题搜索从宽窗入口移到页内编辑框，完成后不再占用导航事件", () =>
        {
            using var fixture = new Fixture();
            var frame = fixture.Frame;
            var title = new FrameworkElement { XamlRoot = frame.XamlRoot, ActualWidth = 420 };
            var input = new FrameworkElement { XamlRoot = frame.XamlRoot, ActualWidth = 900 };
            try
            {
                Assert.True(TitleSearchTransition.Prepare(frame, title));
                var animation = ConnectedAnimationService.Created.Last();
                title.Visibility = Visibility.Collapsed;
                TitleSearchTransition.Attach(frame, input, fixture.Target, empty: true, () => true);
                Assert.Equal(input, animation.LastTarget);
                Assert.True(input.Focused is FocusState.Programmatic);
                animation.Complete();
                Assert.Equal(1, animation.StartCalls);
                Assert.Equal(0, fixture.Target.Reveals);
                Assert.False(frame.HasNavigationHandlers || frame.HasUnloadedHandlers || input.HasUnloadedHandlers);
            }
            finally { frame.Unload(); }
        });
        Test("标题搜索等待布局时目标复用，不对新页面的输入框补播", () =>
        {
            using var fixture = new Fixture();
            var current = true;
            var input = new FrameworkElement { XamlRoot = fixture.Frame.XamlRoot, ActualWidth = 0 };
            Assert.True(TitleSearchTransition.Prepare(fixture.Frame, fixture.Source));
            var animation = ConnectedAnimationService.Created.Last();
            try
            {
                TitleSearchTransition.Attach(fixture.Frame, input, fixture.Target, empty: true, () => current);
                current = false;
                input.ActualWidth = 120;
                input.Layout();
                Assert.Equal(0, animation.StartCalls);
                Assert.Equal(1, animation.CancelCalls);
                Assert.Equal(0, fixture.Target.Reveals);
                Assert.False(fixture.Frame.HasNavigationHandlers || input.HasLayoutHandlers || input.HasUnloadedHandlers);
            }
            finally { fixture.Frame.Unload(); }
        });
        Test("标题搜索启动中切页，旧输入框不再接焦点和入场", () =>
        {
            using var fixture = new Fixture();
            var current = true;
            var input = new FrameworkElement { XamlRoot = fixture.Frame.XamlRoot };
            Assert.True(TitleSearchTransition.Prepare(fixture.Frame, fixture.Source));
            var animation = ConnectedAnimationService.Created.Last();
            animation.Starting = () => { current = false; fixture.Frame.StopNavigation(); };
            TitleSearchTransition.Attach(fixture.Frame, input, fixture.Target, empty: true, () => current);
            Assert.Equal(1, animation.CancelCalls);
            Assert.True(input.Focused is null);
            Assert.Equal(0, fixture.Target.Reveals);
            Assert.False(fixture.Frame.HasNavigationHandlers || input.HasLayoutHandlers || input.HasUnloadedHandlers);
        });
        Test("标题搜索重入后旧布局超时、飞行超时和完成事件不能影响新动画", () =>
        {
            using var fixture = new Fixture();
            var frame = fixture.Frame;
            var input = new FrameworkElement { XamlRoot = frame.XamlRoot };
            try
            {
                Assert.True(TitleSearchTransition.Prepare(frame, fixture.Source));
                var first = ConnectedAnimationService.Created.Last();
                var waitingTimeout = DispatcherQueueTimer.Created.Last().CapturePostedTick();
                first.Starting = input.Layout;
                TitleSearchTransition.Attach(frame, input, fixture.Target, empty: true, () => true);
                waitingTimeout();
                Assert.Equal(1, first.StartCalls);
                Assert.Equal(0, first.CancelCalls);
                var late = first.LateComplete();
                var runningTimeout = DispatcherQueueTimer.Created.Last().CapturePostedTick();
                Assert.True(TitleSearchTransition.Prepare(frame, fixture.Source));
                Assert.Equal(1, first.CancelCalls);
                var next = ConnectedAnimationService.Created.Last();
                TitleSearchTransition.Attach(frame, input, fixture.Target, empty: true, () => true);
                late();
                runningTimeout();
                Assert.Equal(1, next.StartCalls);
                Assert.Equal(0, next.CancelCalls);
                Assert.NotNull(next.Handlers);
                next.Complete();
                Assert.Null(next.Handlers);
                Assert.Equal("started", TitleSearchTransition.LastOutcome);
                Assert.Equal(0, fixture.Target.Reveals);
            }
            finally { frame.Unload(); }
        });
        foreach (var title in new[] { true, false })
            Test((title ? "标题搜索" : "音乐封面") + "平台准备时切精简立即取消，不再等待目标", () =>
            {
                using var fixture = new Fixture();
                var music = new MusicArtworkTransition();
                ConnectedAnimationService.Preparing = () => HomeMotion.Change(true, reduced: true);
                try
                {
                    var prepared = title ? TitleSearchTransition.Prepare(fixture.Frame, fixture.Source)
                        : music.Prepare(fixture.Source, fixture.Source.ConnectedPoster, fixture.Target, fixture.Target.ConnectedPoster,
                            "track", () => "track");
                    Assert.False(prepared);
                    Assert.Equal(1, ConnectedAnimationService.Created.Last().CancelCalls);
                    Assert.Null(HomeMotion.Handlers);
                    Assert.False(fixture.Frame.HasNavigationHandlers || fixture.Target.HasUnloadedHandlers);
                }
                finally { fixture.Frame.Unload(); music.Cancel(); }
            });
        foreach (var failure in new[] { ConnectedAnimation.EventFailure.Before, ConnectedAnimation.EventFailure.After })
            Test("标题搜索完成事件订阅异常不影响输入与回退/" + failure, () =>
            {
                using var fixture = new Fixture();
                var input = new FrameworkElement { XamlRoot = fixture.Frame.XamlRoot };
                Assert.True(TitleSearchTransition.Prepare(fixture.Frame, fixture.Source));
                var animation = ConnectedAnimationService.Created.Last();
                animation.AddFailure = failure;
                TitleSearchTransition.Attach(fixture.Frame, input, fixture.Target, empty: true, () => true);
                Assert.True(input.Focused is FocusState.Programmatic);
                Assert.Equal(1, fixture.Target.Reveals);
                Assert.Equal(0, animation.StartCalls);
                Assert.Equal(1, animation.CancelCalls);
                Assert.Null(animation.Handlers);
                Assert.Null(HomeMotion.Handlers);
            });
        foreach (var scenario in new[] { "正常完成", "同步完成", "拒绝", "启动异常", "等待切精简", "启动时关闭", "运行中切精简", "运行中系统关闭", "目标离树", "等待超时", "运行超时", "取消抛错" })
            Test("标题栏搜索关联/" + scenario, () =>
            {
                using var fixture = new Fixture();
                var frame = fixture.Frame;
                var input = new FrameworkElement { XamlRoot = frame.XamlRoot };
                var surface = fixture.Target;
                TitleSearchTransition.ResetOutcome();
                Assert.True(TitleSearchTransition.Prepare(frame, fixture.Source));
                var animation = ConnectedAnimationService.Created.Last();
                var waiting = scenario is "等待切精简" or "等待超时" or "取消抛错";
                input.ActualWidth = waiting ? 0 : 120;
                animation.Starts = scenario != "拒绝";
                animation.ThrowOnStart = scenario == "启动异常";
                animation.ThrowOnCancel = scenario == "取消抛错";
                if (scenario == "同步完成") animation.Starting = animation.Complete;
                if (scenario == "启动时关闭") animation.Starting = () => HomeMotion.Change(false);
                var timerStart = DispatcherQueueTimer.Created.Count - 1;
                try
                {
                    TitleSearchTransition.Attach(frame, input, surface, empty: true, () => true);
                    Assert.True(input.Focused is FocusState.Programmatic);
                    var late = animation.LateComplete();
                    switch (scenario)
                    {
                        case "正常完成": animation.Complete(); break;
                        case "目标离树": input.Unload(); break;
                        case "等待超时" or "运行超时": DispatcherQueueTimer.Created.Last().Fire(); break;
                        case "运行中系统关闭":
                            frame.DispatcherQueue.HasThreadAccess = false;
                            UISettings.Change(false);
                            frame.DispatcherQueue.Drain();
                            break;
                        case "等待切精简" or "运行中切精简" or "取消抛错": HomeMotion.Change(true, reduced: true); break;
                    }
                    var fallback = waiting || scenario is "拒绝" or "启动异常" or "启动时关闭";
                    Assert.Equal(fallback ? 1 : 0, surface.Reveals);
                    Assert.Equal(scenario is "正常完成" or "同步完成" ? 0 : 1, animation.CancelCalls);
                    Assert.Null(HomeMotion.Handlers);
                    Assert.Null(animation.Handlers);
                    Assert.False(frame.HasNavigationHandlers || frame.HasUnloadedHandlers || input.HasLayoutHandlers || input.HasUnloadedHandlers);
                    Assert.True(DispatcherQueueTimer.Created.Skip(timerStart).All(timer => !timer.IsRunning && !timer.HasHandlers));
                    HomeMotion.Change(true);
                    UISettings.Change(true);
                    late();
                    input.ActualWidth = 120;
                    input.Layout();
                    Assert.Equal(waiting ? 0 : 1, animation.StartCalls);
                    Assert.Equal(fallback ? 1 : 0, surface.Reveals);
                }
                finally { animation.ThrowOnCancel = false; frame.Unload(); }
            });
    }
}
