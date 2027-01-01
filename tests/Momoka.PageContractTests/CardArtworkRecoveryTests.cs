using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class CardArtworkRecoveryTests
{
    internal static void Register()
    {
        Test("飞牛拼图横竖版都按类型限制图片，文件夹最多四格，媒体库始终最多三列", () =>
        {
            foreach (var wide in new[] { false, true })
                for (var count = 0; count <= 5; count++)
                {
                    var item = new EmbyItem
                    {
                        Type = EmbyItemType.Folder,
                        PosterPaths = Enumerable.Range(0, count).Select(i => $"tile-{i}").ToList()
                    };
                    var card = new CardItem(item, null!, 170, fnNasWide: wide, navigate: () => { });
                    Assert.Equal(Math.Min(count, 4), card.FolderTileCount);
                    Assert.Equal(0, card.LibraryTileCount);
                    Assert.Equal(count > 0, card.FolderCollage);
                    Assert.False(card.LibraryWall);
                    item.Type = EmbyItemType.CollectionFolder;
                    Assert.Equal(Math.Min(count, 3), card.LibraryTileCount);
                    Assert.Equal(0, card.FolderTileCount);
                    Assert.Equal(count > 0, card.LibraryWall);
                    Assert.False(card.FolderCollage);
                    item.Type = EmbyItemType.Movie;
                    Assert.Equal(0, card.FolderTileCount);
                    Assert.Equal(0, card.LibraryTileCount);
                }
        });
        foreach (var firstMissing in new[] { true, false })
            Test($"R16-003：首选图{(firstMissing ? "404" : "坏图")}后继续备用，返回容器复用成功图", () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture();
                fixture.Item.ImageTags[EmbyImageStore.Thumb] = "thumb-tag";
                var card = new CardItem(fixture.Item, fixture.Images, 170, imageTypes: [EmbyImageStore.Thumb, EmbyImageStore.Primary]);
                if (!firstMissing) PosterLoader.ErrorFor = value => value == "bad first" ? new InvalidDataException("bad image") : null;
                var load = card.EnsurePosterAsync();
                var first = await fixture.Handler.AtAsync(0);
                if (firstMissing) first.Missing();
                else
                {
                    first.Complete("bad first");
                    (await fixture.Handler.AtAsync(1)).Complete("bad first");
                }
                (await fixture.Handler.AtAsync(firstMissing ? 1 : 2)).Complete("good fallback");
                await load;
                Assert.Equal("good fallback", card.Poster!.FixtureImage);
                Assert.Equal(firstMissing ? 2 : 3, fixture.Handler.Count);
                var holder = new object();
                card.ClaimCard(holder);
                card.ReleasePoster(holder, false);
                await card.EnsurePosterAsync();
                Assert.Equal("good fallback", card.Poster!.FixtureImage);
                Assert.Equal(firstMissing ? 2 : 3, fixture.Handler.Count);
                card.AbandonPoster();
            }));

        foreach (var badFirst in new[] { false, true })
            Test($"R16-003：全部候选失败时只将明确全404记为永久缺图 {badFirst}", () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture();
                fixture.Item.ImageTags[EmbyImageStore.Thumb] = "thumb-tag";
                var card = new CardItem(fixture.Item, fixture.Images, 170, imageTypes: [EmbyImageStore.Thumb, EmbyImageStore.Primary]);
                if (badFirst) PosterLoader.ErrorFor = _ => new InvalidDataException("bad image");
                var load = card.EnsurePosterAsync();
                if (badFirst)
                {
                    (await fixture.Handler.AtAsync(0)).Complete("bad first");
                    (await fixture.Handler.AtAsync(1)).Complete("bad first");
                }
                else (await fixture.Handler.AtAsync(0)).Missing();
                (await fixture.Handler.AtAsync(badFirst ? 2 : 1)).Missing();
                await load;
                Assert.Null(card.Poster);
                var missing = (bool)typeof(CardItem).GetField("_missing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(card)!;
                Assert.Equal(!badFirst, missing);
                var requests = fixture.Handler.Count;
                await card.EnsurePosterAsync();
                Assert.Equal(requests, fixture.Handler.Count, "明确缺图不重试；暂态失败尚在冷却也不重试");
                card.AbandonPoster();
            }));

        foreach (var type in new[] { EmbyItemType.Folder, EmbyItemType.CollectionFolder })
            foreach (var keepWaiting in new[] { false, true })
                Test($"R16-004：{type} 在飞后缓存命中遵守等待所有权 {keepWaiting}", () => CardImageContext.Run(async () =>
                {
                    await using var fixture = new CardImageFixture(false);
                    fixture.Item.Type = type;
                    fixture.Item.PosterPaths = ["tile-zero", "tile-one"];
                    var key = PosterCache.Key(fixture.Scope.Connection, fixture.Item.Id, EmbyImageStore.Primary, "tile-one", 170);
                    PosterCache.Remember(key, new BitmapImage { PixelWidth = 170, PixelHeight = 170, FixtureImage = "cached tile" });
                    var load = fixture.Begin();
                    var first = await fixture.Handler.AtAsync(0);
                    fixture.Card.ReleasePoster(fixture.Container, keepWaiting);
                    first.Complete("downloaded tile");
                    await load;
                    var tile0 = fixture.Card.CollageTile0;
                    var tile1 = fixture.Card.CollageTile1;
                    Assert.Equal(keepWaiting, tile0 is not null);
                    Assert.Equal(keepWaiting, tile1 is not null);
                    Assert.Equal(1, fixture.Handler.Count);
                    if (!keepWaiting)
                    {
                        await fixture.Card.EnsurePosterAsync();
                        Assert.NotNull(fixture.Card.CollageTile1);
                        Assert.Equal(1, fixture.Handler.Count);
                    }
                }));
        Test("R16-005：飞牛音乐库横卡压暗铺底、方形封面居中", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(kind: MediaServerKind.FnMusic);
            var music = fixture.Scope.Bind(new EmbyItem
            {
                Id = "music",
                Name = "音乐",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "music",
                PrimaryImageAspectRatio = 1,
                ImageTags = new() { [EmbyImageStore.Primary] = "cover" }
            });
            var card = new CardItem(music, fixture.Images, 208, wide: true);
            Assert.Equal(Stretch.Uniform, card.PosterStretch);
            Assert.Equal(Visibility.Visible, card.FnNasWideVisibility);

            var movies = fixture.Scope.Bind(new EmbyItem
            {
                Id = "movies",
                Name = "电影",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies",
                ImageTags = new() { [EmbyImageStore.Primary] = "poster" }
            });
            var ordinary = new CardItem(movies, fixture.Images, 208, wide: true);
            Assert.Equal(Stretch.UniformToFill, ordinary.PosterStretch);
            Assert.Equal(Visibility.Collapsed, ordinary.FnNasWideVisibility);
        }));
    }
}
