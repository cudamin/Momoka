using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HomeLibraryCoverLifecycleTests
{
    internal static void Register()
    {
        Case("无图播放列表只在首页库入口显示插画，库内条目保留普通占位", async () =>
        {
            await using var fixture = new CardImageFixture(false);
            fixture.Item.Type = EmbyItemType.Playlist;
            var entry = new CardItem(fixture.Item, fixture.Images, 152);
            await entry.EnsurePosterAsync(Task.CompletedTask);
            Assert.False(entry.NeedsLibraryIllustration, "条目不应套用首页库插画");
            Assert.False(entry.UsesLibraryPresentation);
            Assert.True(entry.Poster is null);
            Assert.Equal(0, fixture.Handler.Count);
            entry.AbandonPoster();

            var library = new CardItem(fixture.Item, fixture.Images, 208, wide: true) { IsHomeLibrary = true };
            Assert.True(library.NeedsLibraryIllustration);
            library.AbandonPoster();
        });

        Case("首页库入口缺图、404 和原图到达时只在没有图片期间显示插画", async () =>
        {
            await using var fixture = new CardImageFixture(false);
            fixture.Item.Type = EmbyItemType.CollectionFolder;
            Assert.False(fixture.Card.NeedsLibraryIllustration, "非首页库卡片保留自己的占位");
            var empty = new CardItem(fixture.Item, fixture.Images, 208, wide: true) { IsHomeLibrary = true };
            await empty.EnsurePosterAsync(Task.CompletedTask);
            Assert.True(empty.NeedsLibraryIllustration);
            Assert.Equal(0, fixture.Handler.Count);
            empty.AbandonPoster();

            fixture.Item.PosterPaths = ["missing", "available"];
            var library = new CardItem(fixture.Item, fixture.Images, 208, wide: true) { IsHomeLibrary = true };
            var changed = false;
            library.PropertyChanged += (_, args) => changed |= args.PropertyName == nameof(CardItem.NeedsLibraryIllustration);
            var load = library.EnsurePosterAsync(Task.CompletedTask);
            (await fixture.Handler.AtAsync(0)).Missing();
            var second = await fixture.Handler.AtAsync(1);
            Assert.True(library.NeedsLibraryIllustration);
            second.Complete("real tile");
            await load;
            Assert.True(changed);
            Assert.Equal("real tile", library.LibraryCoverTile!.FixtureImage);
            Assert.False(library.NeedsLibraryIllustration);
            library.AbandonPoster();
        });

        Case("订阅库封面在取消旧合成图时换预设，只留下最后一次交图", async () =>
        {
            await using var fixture = new CardImageFixture();
            var pending = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            CancellationToken token = default;
            var card = new CardItem(fixture.Item, fixture.Images, 208, wide: true, navigate: () => { }, fetchPoster: stop =>
            {
                reads++;
                token = stop;
                return pending.Task;
            });
            var load = card.EnsurePosterAsync(Task.CompletedTask);
            BitmapImage[] latest = [new() { FixtureImage = "latest" }];
            using var registration = token.Register(() => card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Stack, latest));
            try
            {
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, [new() { FixtureImage = "old" }]);
                pending.SetResult("late"u8.ToArray());
                await load;
                Assert.True(token.IsCancellationRequested);
                Assert.Equal(HomeLibraryCoverPresets.Stack, card.HomeLibraryCoverPreset);
                Assert.True(latest.SequenceEqual(card.HomeLibraryCoverImages));
                Assert.Null(card.Poster);
                card.AbandonPoster();
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.Equal(1, reads, "弃卡丢图后仍不能回到合成图路径");
                Assert.Equal(0, fixture.Handler.Count);
            }
            finally
            {
                pending.TrySetCanceled();
                card.AbandonPoster();
            }
        });

        Case("首页库覆盖封面：换图一次发布完整快照，回收释放显示列表，重挂不泄漏调用方修改", async () =>
        {
            await using var fixture = new CardImageFixture();
            var card = NavigationCard(fixture, () => throw new InvalidOperationException("禁止重读"));
            BitmapImage first = new() { FixtureImage = "first" };
            BitmapImage second = new() { FixtureImage = "second" };
            try
            {
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, [first]);
                var displayed = card.HomeLibraryCoverImages;
                List<string[]> frames = [];
                card.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(CardItem.HomeLibraryCoverImages))
                        frames.Add(card.HomeLibraryCoverImages.Select(image => image.FixtureImage).ToArray());
                };
                BitmapImage[] next = [second, first];
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, next);
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, next);
                Assert.Equal(1, frames.Count, "同组重复交图不重画，换图也不能先画空帧");
                Assert.True(frames.Single().SequenceEqual(["second", "first"]));
                next[0] = first;
                card.ReleaseHomeLibraryCover();
                Assert.Equal(0, displayed.Count);
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.True(ReferenceEquals(displayed, card.HomeLibraryCoverImages));
                Assert.True(card.HomeLibraryCoverImages.SequenceEqual([second, first]));
                Assert.Equal(0, fixture.Handler.Count);
            }
            finally { card.AbandonPoster(); }
        });

        Case("首页库覆盖封面：记住服务器缺图，换组以后重新判定，交图期间不发请求", async () =>
        {
            await using var fixture = new CardImageFixture();
            var card = fixture.Card;
            ArtworkRef[] artwork = [new("a", "Primary", "1"), new("b", "Primary", "2")];
            card.ApplyHomeLibraryCover(HomeLibraryCoverPresets.Stack, artwork);
            var load = card.EnsurePosterAsync(Task.CompletedTask);
            (await fixture.Handler.AtAsync(0)).Missing();
            (await fixture.Handler.AtAsync(1)).Complete("b");
            await load;
            Assert.Equal("b", card.HomeLibraryCoverImages.Single().FixtureImage);
            card.ReleaseHomeLibraryCover();
            await card.EnsurePosterAsync(Task.CompletedTask);
            Assert.Equal("b", card.HomeLibraryCoverImages.Single().FixtureImage);
            Assert.Equal(2, fixture.Handler.Count);
            card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Stack, []);
            await card.EnsurePosterAsync(Task.CompletedTask);
            Assert.Equal(0, card.HomeLibraryCoverImages.Count);
            Assert.Equal(2, fixture.Handler.Count);
            card.ReleaseHomeLibraryCover();
            card.ApplyHomeLibraryCover(HomeLibraryCoverPresets.Stack, [new("a", "Primary", "changed")]);
            var retry = card.EnsurePosterAsync(Task.CompletedTask);
            (await fixture.Handler.AtAsync(2)).Complete("new");
            await retry;
            Assert.Equal("new", card.HomeLibraryCoverImages.Single().FixtureImage);
            Assert.Equal(3, fixture.Handler.Count);
        });

        foreach (var transition in new[] { "暂离树", "换容器", "离屏换宽", "主页保留后重入" })
            Case("订阅库覆盖封面：" + transition + "后恢复原海报且不重读图片", async () =>
            {
                await using var fixture = new CardImageFixture();
                var reads = 0;
                var card = NavigationCard(fixture, () => reads++);
                var container = new object();
                BitmapImage[] pictures = [new() { FixtureImage = "movie-a" }, new() { FixtureImage = "movie-b" }];
                try
                {
                    card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.FilmDrift, pictures);
                    card.ClaimCard(container);
                    await card.EnsurePosterAsync(Task.CompletedTask);
                    Assert.True(pictures.SequenceEqual(card.HomeLibraryCoverImages));
                    if (transition == "主页保留后重入") card.ReleaseHomeLibraryCover();
                    else
                    {
                        card.ReleasePoster(container, keepWaiting: transition == "暂离树");
                        if (transition == "离屏换宽") card.Resize(240);
                    }
                    Assert.Equal(0, card.HomeLibraryCoverImages.Count, "离屏时释放显示图片");
                    if (transition == "换容器") container = new object();
                    card.ClaimCard(container);
                    await card.EnsurePosterAsync(Task.CompletedTask);
                    Assert.True(pictures.SequenceEqual(card.HomeLibraryCoverImages), "重入必须恢复同组海报和顺序");
                    Assert.Equal(0, reads, "覆盖期间不走导航卡合成封面");
                    Assert.Equal(0, fixture.Handler.Count, "订阅海报不能走媒体服务器图片接口");
                }
                finally { card.AbandonPoster(); }
            });

        Case("订阅库覆盖封面：预设替换、关闭与弃卡不恢复旧海报", async () =>
        {
            await using var fixture = new CardImageFixture();
            var card = NavigationCard(fixture, () => { });
            BitmapImage[] previous = [new() { FixtureImage = "old" }];
            BitmapImage[] current = [new() { FixtureImage = "new" }];
            try
            {
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.FilmDrift, previous);
                card.ReleaseHomeLibraryCover();
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Stack, current);
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.True(current.SequenceEqual(card.HomeLibraryCoverImages), "切换预设使用最新海报");
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.FilmDrift, previous);
                card.ReleaseHomeLibraryCover();
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.FilmDrift, []);
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.Equal(0, card.HomeLibraryCoverImages.Count, "同预设重新取图的空结果也必须撤销旧海报来源");
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Stack, current);
                card.ReleaseHomeLibraryCover();
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Gradient, []);
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.Equal(0, card.HomeLibraryCoverImages.Count, "纯文字预设不能复活旧海报");
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.FilmDrift, previous);
                card.ApplyHomeLibraryCover(null, []);
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.Null(card.HomeLibraryCoverPreset);
                Assert.Equal(0, card.HomeLibraryCoverImages.Count, "关闭覆盖不能恢复旧预设图片");
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.FilmDrift, previous);
                card.AbandonPoster();
                await card.EnsurePosterAsync(Task.CompletedTask);
                Assert.Equal(0, card.HomeLibraryCoverImages.Count, "已弃卡不能恢复 owner 的旧图片");
            }
            finally { card.AbandonPoster(); }
        });
    }

    private static CardItem NavigationCard(CardImageFixture fixture, Action read) => new(new EmbyItem
    {
        Id = HomeLayout.MoviePilotMovies,
        Name = "订阅·电影",
        Type = EmbyItemType.CollectionFolder
    }, fixture.Images, 208, wide: true, navigate: () => { }, fetchPoster: _ =>
    {
        read();
        return Task.FromResult("navigation-cover"u8.ToArray());
    });

    private static void Case(string name, Func<Task> body) => Test(name, () => CardImageContext.Run(body));
}
