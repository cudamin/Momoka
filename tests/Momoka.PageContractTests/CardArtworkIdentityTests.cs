using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class CardArtworkIdentityTests
{
    internal static void Register()
    {
        foreach (var inFlight in new[] { true, false })
            Test($"旧模板最后加载又先换卡，真实取图和换宽需求仍归在屏的模板，下载在途={inFlight}", () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture();
                var card = fixture.Card;
                var load = fixture.Begin();
                var request = await fixture.Handler.AtAsync(0);
                var old = new object();
                card.ClaimCard(old);
                await fixture.Ensure();
                if (inFlight) card.ReleasePoster(old, false);
                request.Complete("visible");
                await load;
                if (!inFlight) card.ReleasePoster(old, false);
                Assert.Equal("visible", card.Poster?.FixtureImage);
                card.Resize(250);
                (await fixture.Handler.AtAsync(1)).Complete("larger");
                await CardImageFixture.UntilAsync(() => card.Poster?.FixtureImage == "larger", "在屏卡换宽未补图");
                Assert.Equal(2, fixture.Handler.Count);
                card.ReleasePoster(fixture.Container, false);
                Assert.Null(card.Poster);
            }));
        foreach (var upcoming in new[] { false, true })
            Test($"电视库横卡换宽保留剧照、回收不重读、迟到响应不回填，播出日历={upcoming}", () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture();
                var item = fixture.Scope.Bind(new EmbyItem
                {
                    Id = "episode", Name = "匿名", Type = EmbyItemType.Episode,
                    ImageTags = new() { [EmbyImageStore.Thumb] = "still" }
                });
                var width = upcoming ? LibraryUpcoming.CardWidth : LibraryFavorites.EpisodeWidth;
                var card = new CardItem(item, fixture.Images, width, wide: true, indicators: false,
                    artwork: LibraryUpcoming.Artwork(item), upcoming: upcoming, containArtwork: !upcoming);
                try
                {
                    card.Resize(111);
                    Assert.Equal(0, fixture.Handler.Count);
                    card.ClaimCard(fixture.Container);
                    var load = card.EnsurePosterAsync();
                    var original = await fixture.Handler.AtAsync(0);
                    Assert.Contains("Thumb", original.Path);
                    original.Complete("small");
                    await load;
                    var first = card.Poster;
                    Assert.Equal("small", first?.FixtureImage);
                    card.Resize(width);
                    var full = await fixture.Handler.AtAsync(1);
                    Assert.True(ReferenceEquals(first, card.Poster));
                    Assert.Equal(EmbyImageStore.RequestWidth(width), full.Width);
                    card.Resize(153);
                    var current = await fixture.Handler.AtAsync(2);
                    Assert.Contains("Thumb", current.Path);
                    current.Complete("medium");
                    await CardImageFixture.UntilAsync(() => card.Poster?.FixtureImage == "medium", "换宽后未收到新剧照");
                    full.Complete("late");
                    await CardImageFixture.UntilAsync(() => fixture.DownloadRunning == 0, "迟到剧照未结束");
                    Assert.Equal("medium", card.Poster?.FixtureImage);
                    Assert.Equal(LibraryUpcoming.Artwork(item), card.LoadedPosterArtwork);
                    card.ReleasePoster(fixture.Container, keepWaiting: false);
                    card.Resize(width);
                    Assert.Equal(3, fixture.Handler.Count);
                    Assert.Null(card.Poster);
                    fixture.RevokeSource();
                    card.ClaimCard(fixture.Container);
                    await card.EnsurePosterAsync();
                    Assert.Equal(3, fixture.Handler.Count);
                }
                finally { card.AbandonPoster(); }
            }));
        Test("媒体库海报与列表往返保留选择，按新形状取图且旧容器不能清掉新图", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.ImageTags[EmbyImageStore.Thumb] = "thumb-tag";
            var card = fixture.Card;
            card.IsSelecting = true;
            var initial = fixture.Begin();
            (await fixture.Handler.AtAsync(0)).Complete("primary");
            await initial;
            card.SwitchLibraryShape(300, wide: true);
            Assert.True(card.IsSelecting);
            Assert.Equal(300d, card.CardWidth);
            Assert.Equal(169d, card.PosterHeight);
            Assert.Null(card.LoadedPosterArtwork);
            Assert.Equal(1, fixture.Handler.Count);

            var row = new object();
            card.ClaimCard(row);
            var loading = fixture.Ensure();
            var thumb = await fixture.Handler.AtAsync(1);
            Assert.Contains("Thumb", thumb.Path);
            thumb.Complete("thumb");
            await loading;
            card.ReleasePoster(fixture.Container, keepWaiting: false);
            Assert.Equal(EmbyImageStore.Thumb, card.LoadedPosterArtwork!.Value.ImageType);

            card.SwitchLibraryShape(170, wide: false);
            await fixture.Begin();
            card.ReleasePoster(row, keepWaiting: false);
            Assert.Equal(255d, card.PosterHeight);
            Assert.Equal(EmbyImageStore.Primary, card.LoadedPosterArtwork!.Value.ImageType);
            Assert.Equal(2, fixture.Handler.Count);
        }));
        foreach (var gif in new[] { false, true })
        {
            Test($"悬浮预览保留已有{(gif ? "GIF" : "APNG")}封面，不请求静态宽图", () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture();
                fixture.Item.ImageTags[EmbyImageStore.Thumb] = "static-thumb";
                var poster = new BitmapImage { FixtureImage = "animated", IsAnimatedBitmap = gif };
                if (!gif) PosterCache.TrackAnimation(poster, [2]);
                PosterCache.Remember(fixture.Key(170), poster);
                await fixture.Card.EnsurePosterAsync();
                var preview = await fixture.Card.LoadPreviewArtworkAsync(480, CancellationToken.None);
                Assert.True(ReferenceEquals(poster, preview));
                Assert.Equal(0, fixture.Handler.Count);
                fixture.Card.AbandonPoster();
            }));
        }
        Test("悬浮预览原料逐出后只重取原动图类型，不切换静态Thumb", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.ImageTags[EmbyImageStore.Thumb] = "static-thumb";
            var poster = new BitmapImage { FixtureImage = "animated" };
            PosterCache.TrackAnimation(poster, [2]);
            PosterCache.Remember(fixture.Key(170), poster);
            await fixture.Card.EnsurePosterAsync();
            var large = new byte[24 * 1024 * 1024];
            for (var i = 0; i < 3; i++) PosterCache.TrackAnimation(new BitmapImage(), large);
            var loading = fixture.Card.LoadPreviewArtworkAsync(480, CancellationToken.None);
            var request = await fixture.Handler.AtAsync(0);
            request.Complete("reloaded-primary");
            var preview = await loading;
            Assert.NotNull(preview);
            Assert.Equal(1, fixture.Handler.Count);
            Assert.Contains("Primary", request.Path);
            fixture.Card.AbandonPoster();
        }));
        Test("实际封面引用：下载Primary后记录，释放图后不可用，热缓存恢复原引用", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            Assert.Null(fixture.Card.LoadedPosterArtwork);
            var load = fixture.Card.EnsurePosterAsync();
            (await fixture.Handler.AtAsync(0)).Complete("primary");
            await load;
            var expected = new ArtworkRef(fixture.Item.Id, EmbyImageStore.Primary, "image-tag");
            Assert.Equal(expected, fixture.Card.LoadedPosterArtwork!.Value);
            fixture.Card.AbandonPoster();
            Assert.Null(fixture.Card.LoadedPosterArtwork);
            await fixture.Card.EnsurePosterAsync();
            Assert.Equal(expected, fixture.Card.LoadedPosterArtwork!.Value);
            Assert.Equal(1, fixture.Handler.Count);
            fixture.Card.AbandonPoster();
        }));
        Test("实际封面引用：全新卡缓存命中同步记录Primary而不是未知", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            PosterCache.Remember(fixture.Key(170), new BitmapImage { FixtureImage = "cached primary" });
            await fixture.Card.EnsurePosterAsync();
            Assert.Equal(new ArtworkRef(fixture.Item.Id, EmbyImageStore.Primary, "image-tag"), fixture.Card.LoadedPosterArtwork!.Value);
            Assert.Equal(0, fixture.Handler.Count);
            fixture.Card.AbandonPoster();
        }));
        Test("实际封面引用：宽卡Thumb确实成功时记录Thumb，不冒充可用Primary", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.ImageTags[EmbyImageStore.Thumb] = "thumb-tag";
            var card = new CardItem(fixture.Item, fixture.Images, 170, wide: true);
            var load = card.EnsurePosterAsync();
            (await fixture.Handler.AtAsync(0)).Complete("thumb");
            await load;
            Assert.Equal(new ArtworkRef(fixture.Item.Id, EmbyImageStore.Thumb, "thumb-tag"), card.LoadedPosterArtwork!.Value);
            card.AbandonPoster();
        }));
        Test("实际封面引用：Primary失败后Thumb回退明确记录，不按首选候选猜", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.ImageTags[EmbyImageStore.Thumb] = "thumb-tag";
            var load = fixture.Card.EnsurePosterAsync();
            (await fixture.Handler.AtAsync(0)).Missing();
            (await fixture.Handler.AtAsync(1)).Complete("fallback thumb");
            await load;
            Assert.Equal(new ArtworkRef(fixture.Item.Id, EmbyImageStore.Thumb, "thumb-tag"), fixture.Card.LoadedPosterArtwork!.Value);
            fixture.Card.AbandonPoster();
        }));
        Test("实际封面引用：继续观看宽卡先要剧集缩略图并记录真实引用", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.Type = EmbyItemType.Episode;
            fixture.Item.SeriesId = "series-thumb-item";
            fixture.Item.SeriesThumbImageTag = "series-thumb-tag";
            var card = new CardItem(fixture.Item, fixture.Images, 256, wide: true, preferShowThumb: true);
            var load = card.EnsurePosterAsync();
            (await fixture.Handler.AtAsync(0)).Complete("series thumb");
            await load;
            Assert.Equal(new ArtworkRef("series-thumb-item", EmbyImageStore.Thumb, "series-thumb-tag"),
                card.LoadedPosterArtwork!.Value);
            Assert.Equal(1, fixture.Handler.Count);
            card.AbandonPoster();
        }));
        Test("实际封面引用：剧集没有缩略图时继续观看宽卡退回自己的图", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.Type = EmbyItemType.Episode;
            var card = new CardItem(fixture.Item, fixture.Images, 256, wide: true, preferShowThumb: true);
            var load = card.EnsurePosterAsync();
            (await fixture.Handler.AtAsync(0)).Complete("own primary");
            await load;
            Assert.Equal(new ArtworkRef(fixture.Item.Id, EmbyImageStore.Primary, "image-tag"),
                card.LoadedPosterArtwork!.Value);
            card.AbandonPoster();
        }));
        Test("实际封面引用：继续观看货架把缩略图开关交给卡片", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture();
            fixture.Item.Type = EmbyItemType.Episode;
            fixture.Item.SeriesId = "series-thumb-item";
            fixture.Item.SeriesThumbImageTag = "series-thumb-tag";
            var shelf = new CardShelf("继续观看", fixture.Images, 256, wide: true, preferShowThumb: true);
            var card = shelf.NewCard(fixture.Item);
            var load = card.EnsurePosterAsync();
            (await fixture.Handler.AtAsync(0)).Complete("series thumb");
            await load;
            Assert.Equal(new ArtworkRef("series-thumb-item", EmbyImageStore.Thumb, "series-thumb-tag"),
                card.LoadedPosterArtwork!.Value);
            Assert.Equal(1, fixture.Handler.Count);
            card.AbandonPoster();
        }));
    }
}
