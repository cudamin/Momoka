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
            Test(level + "档不准备音乐封面，也不创建关联时钟", () =>
            {
                using var fixture = new Fixture();
                HomeMotion.Change(reduced, reduced: reduced);
                var animations = ConnectedAnimationService.Created.Count;
                var timers = DispatcherQueueTimer.Created.Count;
                try
                {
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

        foreach (var path in new[] { "海报", "人物", "音乐封面" })
            foreach (var started in new[] { false, true })
                Test(path + (started ? "启动后" : "准备后") + "系统关闭又恢复，分派时不能保留旧动画", () =>
                {
                    using var fixture = new Fixture();
                    var frame = fixture.Frame;
                    var music = new MusicArtworkTransition();
                    if (path == "人物") fixture.Item.Type = "Person";
                    try
                    {
                        Assert.True(path switch
                        {
                            "人物" => PersonTransition.Prepare(frame, fixture.Source),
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
                    }
                    finally { music.Cancel(); frame.Unload(); }

                    void Attach()
                    {
                        switch (path)
                        {
                            case "人物": PersonTransition.Attach(fixture.Target, fixture.Item, fixture.Target.ConnectedPoster); break;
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

        Test("音乐封面平台准备时切精简立即取消，不再等待目标", () =>
        {
            using var fixture = new Fixture();
            var music = new MusicArtworkTransition();
            ConnectedAnimationService.Preparing = () => HomeMotion.Change(true, reduced: true);
            try
            {
                Assert.False(music.Prepare(fixture.Source, fixture.Source.ConnectedPoster, fixture.Target,
                    fixture.Target.ConnectedPoster, "track", () => "track"));
                Assert.Equal(1, ConnectedAnimationService.Created.Last().CancelCalls);
                Assert.Null(HomeMotion.Handlers);
                Assert.False(fixture.Frame.HasNavigationHandlers || fixture.Target.HasUnloadedHandlers);
            }
            finally { fixture.Frame.Unload(); music.Cancel(); }
        });
    }
}
