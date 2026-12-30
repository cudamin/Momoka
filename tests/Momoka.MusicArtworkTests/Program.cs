using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Shell;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MusicArtworkProgram
{
    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Register();
        HomeLibraryCoverLifecycleTests.Register();
        return TestHarness.Run();
    }

    private static void Register()
    {
        Test("悬停取样与指针分离，曲目和专辑不截到圆角或光标尖端", () =>
        {
            foreach (var size in new[] { 44, 68, 196 })
            {
                var (x, y) = MusicArtworkProbeRules.HoverPoint(size, size);
                Assert.True(x >= 4 && x <= size * .2 && y >= size * .8 && y <= size - 4);
                Assert.True(x < size * .35 && y > size * .75);
            }
            foreach (var invalid in new[] { 0d, 18, double.NaN, double.PositiveInfinity })
                Assert.Throws<ArgumentOutOfRangeException>(() => MusicArtworkProbeRules.HoverPoint(invalid, 44));
        });

        Test("音乐悬停实拍拒绝盖住封面、标题、缺少暗罩和越界的画面", () =>
        {
            var frame = new byte[8 * 3 * 4];
            for (var x = 0; x < 8; x++)
                Array.Fill(frame, new byte[] { 20, 100, 20, 60, 10, 150, 28, 28 }[x], (8 + x) * 4, 3);
            double Sample(int x) => MusicArtworkProbeRules.Contrast(frame, 8, x, 1, x + 2, 2);
            var original = Sample(0);
            var shaded = Sample(2);
            var title = Sample(4);
            var opaque = Sample(6);
            Assert.True(MusicArtworkProbeRules.VisibleUnderShade(shaded, title, original, title));
            Assert.False(MusicArtworkProbeRules.VisibleUnderShade(opaque, title, original, title));
            Assert.False(MusicArtworkProbeRules.VisibleUnderShade(shaded, opaque, original, title));
            Assert.False(MusicArtworkProbeRules.VisibleUnderShade(original, title, original, title));
            Assert.False(MusicArtworkProbeRules.VisibleUnderShade(opaque, opaque, opaque, opaque));
            Assert.Throws<ArgumentException>(() => Sample(7));
            Assert.Throws<ArgumentException>(() => MusicArtworkProbeRules.Contrast(frame, 8, 1, 2, 2, 4));
        });

        Test("音乐图片入口：曲目和封面墙各自绑定图片需求与动态首图", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var document = XDocument.Load(Path.Combine(root!.FullName, "src/Momoka.Shell/Views/MusicLibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var dictionary = document.Descendants().Single(element => (string?)element.Attribute(x + "Key") == theme);
                var layers = dictionary.Elements().Where(element => ((string?)element.Attribute(x + "Key"))
                    is "ItemContainerPointerOverBackground" or "ItemContainerPressedBackground").ToArray();
                if (theme == "HighContrast")
                {
                    Assert.Equal(0, layers.Length);
                    continue;
                }
                var hover = layers.Single(element => (string?)element.Attribute(x + "Key") == "ItemContainerPointerOverBackground");
                var press = layers.Single(element => (string?)element.Attribute(x + "Key") == "ItemContainerPressedBackground");
                Assert.Equal("Transparent", (string?)hover.Attribute("Color"));
                Assert.Equal("EgOverlayPressedBrush", (string?)press.Attribute("ResourceKey"));
            }
            foreach (var name in new[] { "MusicTrackTemplate", "MusicTileTemplate" })
            {
                var template = document.Descendants().Single(element => (string?)element.Attribute(x + "Key") == name);
                var image = template.Descendants().Single(element => element.Name.LocalName == "Image");
                Assert.Equal("{x:Bind Mode=OneWay}", (string?)image.Attributes().Single(attribute => attribute.Name.LocalName == "CardArtwork.Item").Value);
                Assert.Null(image.Attribute("Source"), "CardArtwork应是唯一Source属主，重复x:Bind在Recycle后会停监听而保留位图");
                Assert.Equal("UniformToFill", (string?)image.Attribute("Stretch"));
            }
        });

        foreach (var (type, width) in new[]
        {
            (EmbyItemType.Audio, MusicCatalog.TrackArtWidth),
            (EmbyItemType.MusicAlbum, MusicCatalog.WallTileWidth),
            (EmbyItemType.MusicArtist, MusicCatalog.WallTileWidth),
            (EmbyItemType.Playlist, MusicCatalog.WallTileWidth)
        })
            Case("音乐图片：进树后读取并按实际尺寸解码 " + type, async () =>
            {
                await using var fixture = new CardImageFixture();
                var item = fixture.Scope.Bind(new EmbyItem { Id = "music-" + type, Type = type, ImageTags = new() { [EmbyImageStore.Primary] = "music" } });
                var card = new CardItem(item, fixture.Images, width, aspect: 1);
                var image = new Image();
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                BrowsePresentation.Ready = release.Task;
                BrowsePresentation.ExplicitWaits = 0;
                try
                {
                    CardArtwork.SetItem(image, card);
                    Assert.Equal(0, fixture.Handler.Count, "首次离树绑定不能读取整页");
                    image.Load();
                    Assert.Equal(1, BrowsePresentation.ExplicitWaits);
                    Assert.Equal(0, fixture.Handler.Count, "首图等待所属页面首帧放行");
                    release.TrySetResult();
                    var request = await fixture.Handler.AtAsync(0);
                    Assert.Equal(EmbyImageStore.RequestWidth(width), request.Width);
                    request.Complete(type);
                    await CardImageFixture.UntilAsync(() => card.RowPoster is not null, "音乐图未回填");
                    Assert.Equal(width, card.RowPoster!.DecodePixelWidth);
                    Assert.True(ReferenceEquals(card.RowPoster, image.Source));
                    image.Unload();
                    Assert.Null(card.RowPoster);
                    Assert.Null(image.Source);
                    image.Load();
                    Assert.NotNull(card.RowPoster, "缓存图需要同步恢复");
                    Assert.True(ReferenceEquals(card.RowPoster, image.Source));
                    Assert.Equal(1, fixture.Handler.Count);
                }
                finally { CardArtwork.SetItem(image, null); card.AbandonPoster(); BrowsePresentation.Ready = Task.CompletedTask; }
                Assert.Equal(0, ImageArrivalFade.Living);
            });

        // 没有封面时垫在卡底的那颗字形（2026-12-01 审查：音乐墙上的专辑一律垫着电影胶片）。
        // 曲目和专辑是音符，与曲目行、音乐播放栏的占位同一颗；艺术家是人像；音乐视频仍按视频算。
        Case("音乐占位字形：曲目和专辑是音符、艺术家是人像", async () =>
        {
            await using var fixture = new CardImageFixture();
            foreach (var (type, glyph) in new[]
            {
                (EmbyItemType.Audio, 0xE8D6),
                (EmbyItemType.MusicAlbum, 0xE8D6),
                (EmbyItemType.MusicArtist, 0xE77B),
                (EmbyItemType.MusicVideo, 0xE8B2),
                (EmbyItemType.Playlist, 0xE8B7)
            })
            {
                var card = new CardItem(fixture.Scope.Bind(new EmbyItem { Id = "glyph-" + type, Type = type }),
                    fixture.Images, MusicCatalog.WallTileWidth, aspect: 1);
                // 私用区字符印出来是空白，按码位比，失败时读得出是哪一颗。
                Assert.Equal($"U+{glyph:X4}", $"U+{char.ConvertToUtf32(card.Glyph, 0):X4}", type);
            }
        });

        Case("播放页只有旧图淡出时接管本项，新一项和重载仍可使用普通到图", async () =>
        {
            await using var fixture = new CardImageFixture();
            var image = new Image();
            var before = ImageArrivalFade.Suppressed;
            CardArtwork.SettleCoveredArrival(image);
            CardArtwork.SetItem(image, fixture.Card);
            image.Load();
            (await fixture.Handler.AtAsync(0)).Complete("first");
            await CardImageFixture.UntilAsync(() => image.Source is not null, "播放页未显示首图");
            Assert.Equal(before, ImageArrivalFade.Suppressed);
            CardArtwork.SettleCoveredArrival(image);
            Assert.Equal(before + 1, ImageArrivalFade.Suppressed);
            image.Unload();
            Assert.Equal(0, ImageArrivalFade.Living);
            image.Load();
            Assert.Equal(1, ImageArrivalFade.Living);
            Assert.Equal(before + 1, ImageArrivalFade.Suppressed);
            CardArtwork.SetItem(image, null);
            Assert.Equal(0, ImageArrivalFade.Living);
        });
        Case("音乐氛围图独管交接，正常领取与回收但不叠加到图动画", async () =>
        {
            await using var fixture = new CardImageFixture();
            var image = new Image();
            CardArtwork.SuppressArrival(image);
            CardArtwork.SetRealized(image, false);
            CardArtwork.SetItem(image, fixture.Card);
            image.Load();
            Assert.Equal(0, fixture.Handler.Count);
            CardArtwork.SetRealized(image, true);
            (await fixture.Handler.AtAsync(0)).Complete("ambient");
            await CardImageFixture.UntilAsync(() => image.Source is not null, "氛围图未领取图片");
            Assert.Equal(0, ImageArrivalFade.Living);
            CardArtwork.SetRealized(image, false);
            Assert.Null(image.Source);
            CardArtwork.SetRealized(image, true);
            Assert.NotNull(image.Source);
            Assert.Equal(0, ImageArrivalFade.Living);
            CardArtwork.SetItem(image, null);
            var ordinary = new Image();
            ordinary.Load();
            CardArtwork.SetItem(ordinary, fixture.Card);
            Assert.Equal(1, ImageArrivalFade.Living, "普通音乐图片仍需原有到图动画");
            CardArtwork.SetItem(ordinary, null);
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Case("音乐图片：回收幻影不清掉图片且重复 Loaded 不双发", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var request = await f.Handler.AtAsync(0);
            image.Unload(phantom: true);
            image.Load();
            request.Complete("phantom");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "幻影卸载丢图");
            var poster = f.Card.Poster;
            image.Unload(phantom: true);
            Assert.True(ReferenceEquals(poster, f.Card.Poster));
            Assert.Equal(1, f.Handler.Count);
            CardArtwork.SetItem(image, null);
            Assert.Null(f.Card.Poster);
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Case("音乐图片：真离树的晚到图只留有限缓存，回树同步恢复", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var request = await f.Handler.AtAsync(0);
            image.Unload();
            Assert.Equal(0, ImageArrivalFade.Living);
            request.Complete("offscreen");
            await CardImageFixture.UntilAsync(() => PosterCache.TryGet(f.Key(170), out _), "晚到图没有进有限缓存");
            Assert.Null(f.Card.Poster);
            image.Load();
            Assert.Equal("offscreen", f.Card.Poster!.FixtureImage);
            Assert.Equal(1, f.Handler.Count);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐图片：容器换项拒绝旧图回填，新项照常读取", async () =>
        {
            await using var f = new CardImageFixture();
            var second = new CardItem(f.Scope.Bind(new EmbyItem { Id = "second", Type = EmbyItemType.Audio, ImageTags = new() { [EmbyImageStore.Primary] = "other" } }), f.Images, 44, aspect: 1);
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var old = await f.Handler.AtAsync(0);
            CardArtwork.SetItem(image, second);
            var current = await f.Handler.AtAsync(1);
            current.Complete("current");
            await CardImageFixture.UntilAsync(() => second.Poster is not null, "新项图未回填");
            old.Complete("old");
            await CardImageFixture.UntilAsync(() => PosterCache.TryGet(f.Key(170), out _), "旧项有限缓存未完成");
            Assert.Null(f.Card.Poster);
            Assert.Equal("current", second.Poster!.FixtureImage);
            CardArtwork.SetItem(image, null);
            second.AbandonPoster();
        });

        Case("音乐图片：旧容器迟到卸载不能清掉新持有者", async () =>
        {
            await using var f = new CardImageFixture();
            var old = new Image();
            CardArtwork.SetItem(old, f.Card);
            old.Load();
            (await f.Handler.AtAsync(0)).Complete("shared");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "共享图未回填");
            var current = new Image();
            CardArtwork.SetItem(current, f.Card);
            current.Load();
            var poster = f.Card.Poster;
            old.Unload();
            CardArtwork.SetItem(old, null);
            Assert.True(ReferenceEquals(poster, f.Card.Poster));
            current.Unload();
            Assert.Null(f.Card.Poster);
            CardArtwork.SetItem(current, null);
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Case("音乐图片：移除附加项清订阅并拒绝晚到回填", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var request = await f.Handler.AtAsync(0);
            CardArtwork.SetItem(image, null);
            Assert.Equal(0, image.LoadedHandlers);
            Assert.Equal(0, image.UnloadedHandlers);
            Assert.Equal(0, ImageArrivalFade.Living);
            request.Complete("detached");
            await CardImageFixture.UntilAsync(() => PosterCache.TryGet(f.Key(170), out _), "已卸项缓存未完成");
            Assert.Null(f.Card.Poster);
            image.Load();
            Assert.Null(f.Card.Poster);
            CardArtwork.SetItem(image, f.Card);
            Assert.NotNull(f.Card.Poster);
            Assert.Equal(1, image.LoadedHandlers);
            Assert.Equal(1, image.UnloadedHandlers);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐图片：来源撤销取消读取且迟到响应不能回填", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var request = await f.Handler.AtAsync(0);
            f.RevokeSource();
            request.Complete("revoked");
            await CardImageFixture.UntilAsync(() => f.DownloadRunning == 0, "来源撤销未结清");
            Assert.Null(f.Card.Poster);
            image.Load();
            Assert.Equal(1, f.Handler.Count);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐图片：404为终态，重新显示不反复请求", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            (await f.Handler.AtAsync(0)).Missing();
            await CardImageFixture.UntilAsync(() => (bool)typeof(CardItem).GetField("_missing", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(f.Card)!, "缺图未记终态");
            image.Unload();
            image.Load();
            Assert.Null(f.Card.Poster);
            Assert.Equal(1, f.Handler.Count);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐图片：暂态坏解码保留重试，回树按当前需求恢复", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            PosterLoader.ErrorFor = _ => new InvalidDataException("anonymous bad image");
            try
            {
                CardArtwork.SetItem(image, f.Card);
                image.Load();
                (await f.Handler.AtAsync(0)).Complete("bad");
                // 实际图片Store会先丢弃坏缓存并重取一次，两次都坏才交还CardItem的暂态失败。
                (await f.Handler.AtAsync(1)).Complete("bad again");
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                await CardImageFixture.UntilAsync(() => (DateTime)typeof(CardItem).GetField("_failedAt", flags)!.GetValue(f.Card)! != default,
                    "坏图没有保留暂态失败");
                Assert.False((bool)typeof(CardItem).GetField("_missing", flags)!.GetValue(f.Card)!, "坏图不能永久记无图");
                image.Unload();
                PosterLoader.ErrorFor = null;
                typeof(CardItem).GetField("_failedAt", flags)!.SetValue(f.Card, DateTime.UtcNow.AddMinutes(-5));
                image.Load();
                (await f.Handler.AtAsync(2)).Complete("recovered");
                await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "当前容器没有重试坏图");
                Assert.Equal("recovered", f.Card.Poster!.FixtureImage);
            }
            finally { CardArtwork.SetItem(image, null); }
        });

        foreach (var total in new[] { 100, 1_000, 10_000 })
            Case("音乐图片：匿名元数据与20个模拟容器分离，回收不保留全列表 " + total, async () =>
            {
                await using var f = new CardImageFixture();
                var cards = Enumerable.Range(0, total).Select(index => new CardItem(f.Scope.Bind(new EmbyItem
                { Id = "large-" + index, Type = EmbyItemType.MusicAlbum, ImageTags = new() { [EmbyImageStore.Primary] = "large" } }), f.Images, 170, aspect: 1)).ToArray();
                Assert.Equal(0, f.Handler.Count);
                var containers = Enumerable.Range(0, 20).Select(_ => new Image()).ToArray();
                for (var index = 0; index < containers.Length; index++)
                {
                    CardArtwork.SetItem(containers[index], cards[index]);
                    containers[index].Load();
                }
                for (var index = 0; index < containers.Length; index++) (await f.Handler.AtAsync(index)).Complete("visible");
                await CardImageFixture.UntilAsync(() => cards.Take(20).All(card => card.Poster is not null), "首批模拟容器未完成");
                Assert.Equal(20, cards.Count(card => card.Poster is not null));
                for (var index = 0; index < containers.Length; index++)
                {
                    CardArtwork.SetItem(containers[index], cards[20 + index]);
                    (await f.Handler.AtAsync(20 + index)).Complete("next");
                }
                await CardImageFixture.UntilAsync(() => cards.Skip(20).Take(20).All(card => card.Poster is not null), "次批模拟容器未完成");
                Assert.Equal(20, cards.Count(card => card.Poster is not null));
                Assert.True(cards.Take(20).All(card => card.Poster is null));
                Assert.Equal(40, f.Handler.Count);
                foreach (var image in containers) { image.Unload(); CardArtwork.SetItem(image, null); }
                Assert.Equal(0, cards.Count(card => card.Poster is not null));
                Assert.Equal(0, ImageArrivalFade.Living);
                foreach (var card in cards) card.AbandonPoster();
            });

        Test("音乐图片：附加属性误用非Image保持无副作用", () =>
        {
            var target = new Microsoft.UI.Xaml.DependencyObject();
            var card = new CardItem(new EmbyItem { Id = "inert" }, null!, 170, navigate: () => { });
            CardArtwork.SetItem(target, card);
            Assert.True(ReferenceEquals(card, CardArtwork.GetItem(target)));
            Assert.Null(card.Poster);
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Case("音乐回收池：ElementClearing有XamlRoot也释放，Prepared无Loaded也恢复", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var repeater = new ItemsRepeater();
            page.MusicWall.Children.Add(repeater);
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            repeater.Prepare(container, 0);
            page.LoadArtwork();
            (await f.Handler.AtAsync(0)).Complete("pooled");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "初始池图未完成");
            repeater.Clear(container);
            Assert.NotNull(image.XamlRoot, "夹具必须保留真实同属主池模型");
            Assert.True(ReferenceEquals(f.Card, CardArtwork.GetItem(image)), "清layout不抹x:Bind身份");
            Assert.Null(f.Card.Poster);
            Assert.Null(image.Source);
            Assert.Equal(0, ImageArrivalFade.Living);
            image.Unload(phantom: true);
            image.Load();
            Assert.Null(f.Card.Poster, "池元素的幻影Loaded不能恢复需求");
            repeater.Prepare(container, 0);
            Assert.Equal("pooled", f.Card.Poster!.FixtureImage);
            Assert.True(ReferenceEquals(f.Card.RowPoster, image.Source));
            Assert.Equal(1, f.Handler.Count);
            page.ReleaseArtwork();
            Assert.Null(f.Card.Poster);
            Assert.Equal(0, repeater.PreparedHandlers);
            Assert.Equal(0, repeater.ClearingHandlers);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐回收池：x:Bind换项发生在Prepared前不得重启已回收需求", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var repeater = new ItemsRepeater();
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            page.MusicWall.Children.Add(repeater);
            page.LoadArtwork();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            repeater.Prepare(container, 0);
            var old = await f.Handler.AtAsync(0);
            repeater.Clear(container);
            var next = new CardItem(f.Scope.Bind(new EmbyItem
            { Id = "pool-next", Type = EmbyItemType.MusicAlbum, ImageTags = new() { [EmbyImageStore.Primary] = "pool-next" } }), f.Images, 170, aspect: 1);
            CardArtwork.SetItem(image, next);
            Assert.Equal(1, f.Handler.Count, "绑定换项不等于容器已prepared");
            old.Complete("old");
            await CardImageFixture.UntilAsync(() => PosterCache.TryGet(f.Key(170), out _), "旧图片缓存未结清");
            Assert.Null(f.Card.Poster);
            Assert.Null(next.Poster);
            repeater.Prepare(container, 1);
            (await f.Handler.AtAsync(1)).Complete("prepared next");
            await CardImageFixture.UntilAsync(() => next.Poster is not null, "Prepared没有恢复新图");
            page.ReleaseArtwork();
            CardArtwork.SetItem(image, null);
            next.AbandonPoster();
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Case("音乐回收池：首次订阅只领取真实layout项，池项仍在树不领取", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var repeater = new ItemsRepeater();
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            repeater.Children.Add(container);
            page.MusicWall.Children.Add(repeater);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var request = await f.Handler.AtAsync(0);
            page.LoadArtwork();
            request.Complete("before subscription");
            await CardImageFixture.UntilAsync(() => PosterCache.TryGet(f.Key(170), out _), "订阅前图片缓存未结清");
            Assert.Null(f.Card.Poster);
            page.LoadArtwork();
            Assert.Equal(1, repeater.PreparedHandlers, "重复Loaded不能重复订阅");
            repeater.Prepare(container, 0);
            Assert.NotNull(f.Card.Poster);
            page.ReleaseArtwork();
            CardArtwork.SetItem(image, null);
        });

        Case("音乐曲目池：InRecycleQueue释放已在树图，返回准备恢复同项", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            (await f.Handler.AtAsync(0)).Complete("track pool");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "曲目池图未完成");
            MusicLibraryPage.RecycleTrack(container, true);
            Assert.NotNull(image.XamlRoot);
            Assert.Null(f.Card.Poster);
            image.Load();
            Assert.Null(f.Card.Poster);
            MusicLibraryPage.RecycleTrack(container, false);
            Assert.Equal("track pool", f.Card.Poster!.FixtureImage);
            Assert.Equal(1, f.Handler.Count);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐池释放：旧容器Clearing不能清新持有者，离页重入无重复事件", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var repeater = new ItemsRepeater();
            page.MusicWall.Children.Add(repeater);
            var old = new Image();
            var current = new Image();
            var oldContainer = new Microsoft.UI.Xaml.UIElement();
            var currentContainer = new Microsoft.UI.Xaml.UIElement();
            oldContainer.Children.Add(old);
            currentContainer.Children.Add(current);
            page.LoadArtwork();
            CardArtwork.SetItem(old, f.Card);
            old.Load();
            repeater.Prepare(oldContainer, 0);
            (await f.Handler.AtAsync(0)).Complete("owner");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "共享图未完成");
            CardArtwork.SetItem(current, f.Card);
            current.Load();
            repeater.Prepare(currentContainer, 0);
            var poster = f.Card.Poster;
            repeater.Clear(oldContainer);
            Assert.True(ReferenceEquals(poster, f.Card.Poster));
            page.ReleaseArtwork();
            Assert.Null(f.Card.Poster);
            page.LoadArtwork();
            Assert.NotNull(f.Card.Poster);
            Assert.Equal(1, repeater.ClearingHandlers);
            Assert.Equal(1, repeater.PreparedHandlers);
            page.ReleaseArtwork();
            CardArtwork.SetItem(old, null);
            CardArtwork.SetItem(current, null);
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Test("音乐预算：realized与需求分口径，已测池多保留反例必须拒绝", () =>
        {
            Momoka.Shell.MusicArtworkProbeRules.Demands(1_000, 21, 21, 21, 21, 21);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Demands(1_000, 21, 25, 25, 25, 25));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Demands(10_000, 10_000, 10_000, 10_000, 10_000, 10_000));
            foreach (var tuple in new[] { (22, 21, 21, 21), (21, 22, 21, 21), (21, 21, 22, 21), (21, 21, 21, 22) })
                Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Demands(1_000, 21,
                    tuple.Item1, tuple.Item2, tuple.Item3, tuple.Item4));
        });

        Test("音乐预算：有限viewport拒绝实际50576反例，首末项需正确身份及焦点", () =>
        {
            Momoka.Shell.MusicArtworkProbeRules.Viewport(557, 557);
            Momoka.Shell.MusicArtworkProbeRules.Viewport(557, 556.5);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Viewport(557, 50_576));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Viewport(double.NaN, 557));
            Momoka.Shell.MusicArtworkProbeRules.Item("last", "last", true, 400, 100, 557);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Item("last", "old", true, 400, 100, 557));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Item("last", "last", false, 400, 100, 557));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Item("last", "last", true, 557, 100, 557));
        });

        Test("音乐池入口：墙原生prepared/clearing与曲目回收均接正式行为", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var document = XDocument.Load(Path.Combine(root!.FullName, "src/Momoka.Shell/Views/MusicLibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var rows = document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "MusicRows");
            var wall = document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "MusicWall");
            var outer = document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "WallScroll");
            Assert.Equal("OnTrackContentChanging", (string?)rows.Attribute("ContainerContentChanging"));
            Assert.Equal("OnWallLoaded", (string?)wall.Attribute("Loaded"));
            Assert.Equal("OnWallUnloaded", (string?)wall.Attribute("Unloaded"));
            Assert.Equal("Grid", outer.Name.LocalName);
            Assert.False(wall.Ancestors().Any(element => element.Name.LocalName == "ScrollViewer"));
            Assert.Equal("0,0,20,32", (string?)wall.Attribute("Padding"));
        });

        Test("曲目缓存预算按原生总缓存长推导，端点夹取必须仍在当前bottom", () =>
        {
            var maximum = Momoka.Shell.MusicArtworkProbeRules.TrackRealizationBudget(589, 58, 4);
            Assert.Equal(54, maximum);
            Momoka.Shell.MusicArtworkProbeRules.Demands(100, 38, 35, 35, 37, 37, maximum);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.Demands(1000, 1000, 1000, 1000, 1000, 1000, maximum));
            Momoka.Shell.MusicArtworkProbeRules.EndOffset(13485, 13232, 13232, true);
            Momoka.Shell.MusicArtworkProbeRules.EndOffset(0, 13232, 0, false);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.EndOffset(13485, 13232, 13100, true));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.EndOffset(13485, 14000, 13485, true));
        });

        Test("音乐首屏样本：拒绝前组offset锚点、旧项和未完成滚动关联", () =>
        {
            Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 0, "new-0", "new-0", 0, 229, 589);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(false, 0, "new-0", "new-0", 0, 229, 589));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 925, "new-0", "new-0", -925, 229, 589));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 0, "new-0", "old-0", 0, 229, 589));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 0, "new-0", "new-0", 589, 229, 589));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, double.NaN, "new-0", "new-0", 0, 229, 589));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 0, "new-0", "new-0", 0, 229, double.NaN));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 0, "new-0", "new-0", 0, 229, 0));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeadSample(true, 0, "", "", 0, 229, 589));
        });

        Test("音乐页头焦点：等待真实归属且最多重试40次，不能凭Focus返回当通过", () =>
        {
            Momoka.Shell.MusicArtworkProbeRules.HeaderFocus(true, 0);
            Momoka.Shell.MusicArtworkProbeRules.HeaderFocus(true, 39);
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeaderFocus(false, 1));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeaderFocus(true, 40));
            Assert.Throws<InvalidOperationException>(() => Momoka.Shell.MusicArtworkProbeRules.HeaderFocus(true, -1));
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var probe = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/ShellNavigationProbe.MusicArtwork.cs"));
            var focus = File.ReadAllText(Path.Combine(root.FullName, "src/Momoka.Shell/ShellNavigationProbe.MusicScroll.cs"));
            Assert.Contains("await FocusMusicHeaderAsync(page);", probe);
            Assert.False(probe.Contains("Require(Get<Button>(page, \"RefreshButton\").Focus", StringComparison.Ordinal));
            Assert.Contains("await LayoutAsync(page);", focus);
            Assert.Contains("await LayoutAsync(header);", focus);
            Assert.Contains("attempts < MusicArtworkProbeRules.HeaderFocusAttempts", focus);
            Assert.Contains("FocusManager.GetFocusedElement(page.XamlRoot)", focus);
            Assert.Contains("VisualTreeHelper.GetParent(current)", focus);
            Assert.Contains("MusicArtworkProbeRules.HeaderFocus(focused, attempts);", focus);
        });

        Case("音乐池页面：已Release的迟到Loaded不能重订阅，附加恢复仅订阅一次", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var repeater = new ItemsRepeater();
            page.MusicWall.Children.Add(repeater);
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            repeater.Prepare(container, 0);
            page.LoadArtwork();
            (await f.Handler.AtAsync(0)).Complete("released visit");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "离页前图未完成");
            page.ReleaseArtwork();
            page.SetReleased(true);
            page.LoadArtwork();
            Assert.Equal(0, repeater.PreparedHandlers);
            Assert.Null(f.Card.Poster);
            page.SetReleased(false);
            page.LoadArtwork();
            Assert.Equal(1, repeater.PreparedHandlers);
            Assert.NotNull(f.Card.Poster);
            page.ReleaseArtwork();
            CardArtwork.SetItem(image, null);
        });

        Case("曲目原生顺序：CCC先旧绑定后新x:Bind，phase以前不能开旧图GET", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            (await f.Handler.AtAsync(0)).Complete("old displayed");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "旧显示图未完成");
            page.ClearTrack(container);
            PosterCache.Clear();
            // 更换图tag令旧项重领会产生真实GET，而不是偷偷命中磁盘/位图缓存。
            f.Item.ImageTags[EmbyImageStore.Primary] = "old uncached tag";
            var next = new CardItem(f.Scope.Bind(new EmbyItem
            { Id = "next-phase", Type = EmbyItemType.Audio, ImageTags = new() { [EmbyImageStore.Primary] = "next" } }), f.Images, 44, aspect: 1);
            var args = page.PrepareTrack(container, next);
            Assert.Equal(1, f.Handler.Count, "CCC立即重新领取了旧绑定并开GET");
            Assert.Null(f.Card.Poster);
            CardArtwork.SetItem(image, next); // 平台在同步CCC后ProcessBindings phase0。
            Assert.Equal(1, f.Handler.Count, "phase0新绑定不等于下一phase已核身份");
            args.RunCallback();
            (await f.Handler.AtAsync(1)).Complete("new only");
            await CardImageFixture.UntilAsync(() => next.Poster is not null, "下一phase未读取新项");
            Assert.Equal("new only", next.Poster!.FixtureImage);
            Assert.Equal(2, f.Handler.Count);
            CardArtwork.SetItem(image, null);
            next.AbandonPoster();
        });

        Case("曲目phase：旧回调不能抬同容器后一次准备需求，捕获身份和代次都要成立", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetRealized(image, false);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var oldArgs = page.PrepareTrack(container, f.Card);
            var shade = new Border { Name = "TrackHoverShade", XamlRoot = new(), DataContext = f.Card };
            container.Children.Add(shade);
            var next = new CardItem(f.Scope.Bind(new EmbyItem
            { Id = "phase-new-owner", Type = EmbyItemType.Audio, ImageTags = new() { [EmbyImageStore.Primary] = "other" } }), f.Images, 44, aspect: 1);
            var nextArgs = page.PrepareTrack(container, next);
            CardArtwork.SetItem(image, next);
            shade.DataContext = next;
            oldArgs.RunCallback();
            Assert.False(shade.MaskAttached, "迟到的曲目回调不能接管新卡遮罩");
            Assert.Equal(0, f.Handler.Count);
            Assert.Null(next.Poster);
            nextArgs.RunCallback();
            Assert.True(shade.MaskAttached, "新身份确认后没有接入遮罩");
            (await f.Handler.AtAsync(0)).Complete("new owner");
            await CardImageFixture.UntilAsync(() => next.Poster is not null, "新回调未恢复");
            Assert.Null(f.Card.Poster);
            page.ClearTrack(container);
            Assert.False(shade.MaskAttached, "回收时仍持有曲目遮罩");
            CardArtwork.SetItem(image, null);
            next.AbandonPoster();
        });

        Test("封面池保留 XamlRoot 时清掉遮罩，复用后重接且不接管无关边框", () =>
        {
            var page = new MusicLibraryPage();
            var repeater = new ItemsRepeater();
            var container = new Microsoft.UI.Xaml.UIElement();
            var shade = new Border { Name = "TileHoverShade", XamlRoot = new() };
            var other = new Border { XamlRoot = new() };
            container.Children.Add(shade);
            container.Children.Add(other);
            page.MusicWall.Children.Add(repeater);
            page.LoadArtwork();
            repeater.Prepare(container, 0);
            Assert.True(shade.MaskAttached);
            Assert.False(other.MaskAttached);
            repeater.Clear(container);
            Assert.False(shade.MaskAttached);
            Assert.NotNull(shade.XamlRoot);
            repeater.Prepare(container, 72);
            Assert.True(shade.MaskAttached);
            page.ReleaseArtwork();
            Assert.False(shade.MaskAttached);
        });

        Case("曲目phase：回收及离页后已捕获回调均不能恢复需求", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetRealized(image, false);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            var recycled = page.PrepareTrack(container, f.Card);
            page.ClearTrack(container);
            recycled.RunCallback();
            Assert.Equal(0, f.Handler.Count);
            var leaving = page.PrepareTrack(container, f.Card);
            page.SetReleased(true);
            leaving.RunCallback();
            Assert.Equal(0, f.Handler.Count);
            Assert.Null(f.Card.Poster);
            page.SetReleased(false);
            var current = page.PrepareTrack(container, f.Card);
            current.RunCallback();
            (await f.Handler.AtAsync(0)).Complete("reentered phase");
            await CardImageFixture.UntilAsync(() => f.Card.Poster is not null, "重入有效phase未恢复");
            CardArtwork.SetItem(image, null);
        });

        Case("音乐Image唯一source：缓存同项同步恢复且晚图属性变化跟随真实属主", async () =>
        {
            await using var f = new CardImageFixture();
            var image = new Image();
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            (await f.Handler.AtAsync(0)).Complete("source-owner");
            await CardImageFixture.UntilAsync(() => image.Source is not null, "Source未跟随RowPoster");
            var original = image.Source;
            Assert.True(ReferenceEquals(f.Card.RowPoster, original));
            CardArtwork.SetRealized(image, false);
            Assert.Null(image.Source);
            Assert.Null(f.Card.RowPoster);
            CardArtwork.SetRealized(image, true);
            Assert.True(ReferenceEquals(original, image.Source), "缓存同项无需PropertyChanged也必须同步恢复Source");
            CardArtwork.SetItem(image, null);
            var after = new BitmapImage { FixtureImage = "after-dispose" };
            typeof(CardItem).GetProperty(nameof(CardItem.Poster))!.SetValue(f.Card, after);
            Assert.Null(image.Source, "已Dispose的PropertyChanged不能再填Image");
            f.Card.AbandonPoster();
        });

        Case("音乐Image池：绑定已停止监听也显式清Source，旧容器释放不清新容器", async () =>
        {
            await using var f = new CardImageFixture();
            var old = new Image();
            var current = new Image();
            CardArtwork.SetItem(old, f.Card);
            old.Load();
            (await f.Handler.AtAsync(0)).Complete("shared-source");
            await CardImageFixture.UntilAsync(() => old.Source is not null, "旧容器Source未完成");
            CardArtwork.SetItem(current, f.Card);
            current.Load();
            var poster = current.Source;
            CardArtwork.SetRealized(old, false);
            Assert.Null(old.Source, "holder已换到新容器也必须放掉旧Image.Source");
            Assert.True(ReferenceEquals(poster, current.Source));
            Assert.True(ReferenceEquals(poster, f.Card.RowPoster));
            CardArtwork.SetRealized(current, false);
            Assert.Null(current.Source);
            Assert.Null(f.Card.RowPoster);
            CardArtwork.SetItem(old, null);
            CardArtwork.SetItem(current, null);
            Assert.Equal(0, ImageArrivalFade.Living);
        });

        Case("音乐墙晚模板：首次Loaded没有Repeater，原生ScrollView出现后才订阅且回收清图", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            page.LoadArtwork();
            Assert.Equal(1, page.MusicWall.PropertyCallbacks);
            var repeater = new ItemsRepeater();
            page.MusicWall.ApplyTemplate(repeater); // 模板Content存在但还未挂进VisualTree。
            Assert.Equal(1, repeater.PreparedHandlers);
            Assert.Equal(1, repeater.ClearingHandlers);
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            repeater.Prepare(container, 0);
            (await f.Handler.AtAsync(0)).Complete("late template");
            await CardImageFixture.UntilAsync(() => image.Source is not null, "晚模板图片未显示");
            repeater.Clear(container);
            Assert.False(CardArtwork.IsRealized(image));
            Assert.Null(image.Source);
            Assert.Null(f.Card.RowPoster);
            page.LoadArtwork();
            Assert.Equal(1, page.MusicWall.PropertyCallbacks);
            Assert.Equal(1, repeater.PreparedHandlers);
            page.ReleaseArtwork();
            Assert.Equal(0, page.MusicWall.PropertyCallbacks);
            Assert.Equal(0, repeater.ClearingHandlers);
            CardArtwork.SetItem(image, null);
        });

        Case("音乐墙模板替换：旧Repeater解绑、释放Source，新模板只订阅一次", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            page.LoadArtwork();
            var old = new ItemsRepeater();
            page.MusicWall.ApplyTemplate(old);
            var image = new Image();
            var container = new Microsoft.UI.Xaml.UIElement();
            container.Children.Add(image);
            CardArtwork.SetItem(image, f.Card);
            image.Load();
            old.Prepare(container, 0);
            (await f.Handler.AtAsync(0)).Complete("old template");
            await CardImageFixture.UntilAsync(() => image.Source is not null, "旧模板图未完成");
            var next = new ItemsRepeater();
            page.MusicWall.ApplyTemplate(next);
            Assert.Equal(0, old.PreparedHandlers);
            Assert.Equal(0, old.ClearingHandlers);
            Assert.Null(image.Source);
            Assert.Null(f.Card.RowPoster);
            Assert.Equal(1, next.PreparedHandlers);
            Assert.Equal(1, next.ClearingHandlers);
            page.ReleaseArtwork();
            CardArtwork.SetItem(image, null);
        });

        Case("音乐墙晚模板回调：离页移除订阅，已捕获回调不能重连新模板", async () =>
        {
            await using var f = new CardImageFixture();
            var page = new MusicLibraryPage();
            page.LoadArtwork();
            var captured = page.MusicWall.CapturePropertyCallback();
            Assert.NotNull(captured);
            page.ReleaseArtwork();
            page.SetReleased(true);
            var repeater = new ItemsRepeater();
            page.MusicWall.ApplyTemplate(repeater);
            captured!(page.MusicWall, ItemsView.ScrollViewProperty);
            Assert.Equal(0, repeater.PreparedHandlers);
            Assert.Equal(0, page.MusicWall.PropertyCallbacks);
            page.SetReleased(false);
            page.LoadArtwork();
            Assert.Equal(1, repeater.PreparedHandlers);
            Assert.Equal(1, page.MusicWall.PropertyCallbacks);
            page.ReleaseArtwork();
        });
    }

    private static void Case(string name, Func<Task> body) => Test(name, () => CardImageContext.Run(body));
}
