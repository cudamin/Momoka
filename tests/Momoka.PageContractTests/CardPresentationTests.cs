using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class CardPresentationTests
{
    internal static void Register()
    {
        Test("表格表头与排序提示按语言翻译，排序参数保留服务端字段", () =>
        {
            var saved = UiText.Language;
            try
            {
                var fields = LibraryDisplayCatalog.CanonicalOrder;
                var keys = fields.Select(LibrarySortCatalog.ColumnSortBy).ToArray();
                foreach (var locale in new[] { UiLanguages.Chinese, UiLanguages.English })
                {
                    UiText.Language = locale;
                    var english = locale == UiLanguages.English;
                    foreach (var field in fields)
                    {
                        var source = LibraryDisplayCatalog.LabelOf(field);
                        var label = UiText.Translate(source);
                        Assert.True(label.Length > 0 && (english ? label.All(char.IsAscii) : label == source), source);
                        if (LibrarySortCatalog.ColumnSortBy(field) is not null)
                            Assert.Equal((english ? "Sort by: " : "排序方式：") + label, UiText.Format("排序方式：{0}", label));
                    }
                    Assert.True(keys.SequenceEqual(fields.Select(LibrarySortCatalog.ColumnSortBy)));
                    Assert.Equal(english ? "Audio codec" : "音频编解码器",
                        UiText.Translate(LibraryDisplayCatalog.LabelOf(LibraryField.AudioCodec)));
                }
            }
            finally { UiText.Language = saved; }
        });
        Test("原生搜索结果名称：外层导航按钮和全部卡墙容器绑定当前卡片标题", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var page = XDocument.Load(Path.Combine(directory!.FullName, "src/Momoka.Shell/Views/LibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var wall = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "CardWall");
            Assert.Equal("{StaticResource PosterTemplate}", (string?)wall.Attribute("ItemTemplate"));
            var templates = page.Descendants().Where(element => element.Name.LocalName == "DataTemplate"
                && element.Elements().Any(root => root.Name.LocalName == "ItemContainer"
                    && root.Elements().Any(child => child.Name.LocalName == "PosterCard"))).ToArray();
            Assert.True(templates.Length > 0);
            var keys = templates.Select(template => (string)template.Attribute(x + "Key")!).ToArray();
            foreach (var key in keys.Append("ShelfCardTemplate"))
            {
                var template = page.Descendants().Single(element => (string?)element.Attribute(x + "Key") == key);
                var root = template.Elements().Single();
                Assert.True(root.Name.LocalName is "Button" or "ItemContainer");
                Assert.Equal("{x:Bind Title, Mode=OneWay}", (string?)root.Attribute("AutomationProperties.Name"));
                Assert.False(root.Attributes().Any(attribute => attribute.Name.LocalName == "Template"));
                if (key == "ShelfCardTemplate") continue;
                Assert.Equal("ItemContainer", root.Name.LocalName);
                var poster = root.Elements().Single(element => element.Name.LocalName == "PosterCard");
                var name = (string?)root.Attribute(x + "Name");
                Assert.False(string.IsNullOrWhiteSpace(name));
                Assert.Equal($"{{Binding IsSelected, ElementName={name}, Mode=OneWay}}", (string?)poster.Attribute("IsSelected"));
                Assert.Equal("{x:Bind}", (string?)poster.Attribute("Card"));
                Assert.Equal("{x:Bind CardWidth, Mode=OneWay}", (string?)poster.Attribute("CardWidth"));
                Assert.Equal("{x:Bind PosterHeight, Mode=OneWay}", (string?)poster.Attribute("PosterHeight"));
                Assert.Equal("OnCardActionRequested", (string?)poster.Attribute("ActionRequested"));
                Assert.Equal("OnCardContextRequested", (string?)poster.Attribute("ContextRequested"));
            }
            var source = File.ReadAllText(Path.Combine(directory.FullName, "src/Momoka.Shell/Views/LibraryPage.xaml.cs"));
            var apply = source.Split("private void ApplyView()", StringSplitOptions.None)[1].Split("ApplyAlphaResize();")[0];
            foreach (var role in new[] { "ListTemplate", "TableRowTemplate", "ListLayout", "TableLayout", "PosterTemplate" })
                Assert.Contains($"Resources[\"{role}\"]", apply);
            Assert.Contains("CardLayout", apply);
            Assert.True(keys.SequenceEqual(["PosterTemplate"]), "所有海报墙由同一份卡片模板处理，避免换图时重建整面墙");
            Assert.DoesNotContain("ThumbTemplate", apply);
        });
        Test("原生结果命名数据：正式CardItem标题覆盖与来源身份原地通知", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            var item = fixture.Scope.Bind(new EmbyItem { Id = "named-result", Name = "服务器影片名", Type = EmbyItemType.Movie });
            var card = new CardItem(item, fixture.Images, 170, title: "展示影片名");
            Assert.Equal("展示影片名", card.Title);
            Assert.True(ReferenceEquals(item.Source, card.Item.Source));
            Assert.True(card.Title.Length > 0);
            var navigational = new CardItem(new EmbyItem { Id = "navigation", Name = "原名" }, fixture.Images, 170, navigate: () => { });
            var changed = new List<string?>();
            navigational.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            navigational.UpdateCaption("新展示标题", "");
            navigational.UpdateCaption("新展示标题", "");
            Assert.Equal(1, changed.Count(name => name == nameof(CardItem.Title)));
            Assert.Equal("新展示标题", navigational.Title);
            Assert.True(changed.Contains(nameof(CardItem.Title)));
            navigational.AbandonPoster();
            card.AbandonPoster();
        }));
        Test("封面播放动作随界面语言和续播位置刷新，片名与原始时间不被翻译", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            const string title = "播放 {0} · Winter Lights";
            var item = fixture.Scope.Bind(new EmbyItem
            {
                Id = "hover-resume",
                Name = title,
                Type = EmbyItemType.Movie,
                RunTimeTicks = TimeSpan.FromMinutes(24).Ticks
            });
            var card = new CardItem(item, fixture.Images, 170);
            var original = UiText.Language;
            var updates = 0;
            card.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(CardItem.PlayActionTip)) updates++; };
            try
            {
                foreach (var language in new[] { UiLanguages.Chinese, UiLanguages.English })
                {
                    UiText.Language = language;
                    var english = language == UiLanguages.English;
                    Assert.Equal(english ? "Play now" : "立即播放", card.PlayActionTip);
                    item.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(6).Ticks };
                    card.RefreshUserData();
                    Assert.Equal(english ? "Resume (6:00)" : "继续播放（6:00）", card.PlayActionTip);
                    Assert.Equal(title, card.Title);
                    item.UserData = new();
                    card.RefreshUserData();
                    Assert.Equal(english ? "Play now" : "立即播放", card.PlayActionTip);
                }
                Assert.Equal(4, updates);
            }
            finally
            {
                UiText.Language = original;
                card.AbandonPoster();
            }
        }));
        Test("媒体多选：选择时收起单项动作，退出恢复并通知", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            var card = new CardItem(fixture.Scope.Bind(new EmbyItem
            {
                Id = "movie",
                Type = EmbyItemType.Movie,
                Name = "影片",
                UserData = new EmbyUserData { IsFavorite = true }
            }), fixture.Images, 170);
            var original = new[] { card.PlayVisibility, card.UserStateVisibility, card.FavoriteActionVisibility, card.MoreVisibility };
            var selecting = typeof(CardItem).GetProperty("IsSelecting");
            Assert.NotNull(selecting);
            var changed = new HashSet<string>();
            card.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
            selecting!.SetValue(card, true);
            Assert.Equal("Collapsed", card.PlayVisibility.ToString());
            Assert.Equal("Collapsed", card.UserStateVisibility.ToString());
            Assert.Equal("Collapsed", card.FavoriteActionVisibility.ToString());
            Assert.Equal("Collapsed", card.MoreVisibility.ToString());
            Assert.Equal("Collapsed", card.FavoriteBadgeVisibility.ToString());
            foreach (var name in new[] { "PlayVisibility", "UserStateVisibility", "FavoriteActionVisibility", "MoreVisibility", "FavoriteBadgeVisibility" })
                Assert.True(changed.Contains(name));
            selecting.SetValue(card, false);
            Assert.Equal(original[0], card.PlayVisibility);
            Assert.Equal(original[1], card.UserStateVisibility);
            Assert.Equal(original[2], card.FavoriteActionVisibility);
            Assert.Equal(original[3], card.MoreVisibility);
            Assert.Equal("Visible", card.FavoriteBadgeVisibility.ToString());
        }));
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            Test("MP 订阅库导航卡不绑定媒体服务器 " + kind, () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture(false, kind);
                var opens = 0;
                var item = new EmbyItem { Id = "mp-subscriptions", Type = EmbyItemType.CollectionFolder, Name = "MP 订阅库" };
                var card = new CardItem(item, fixture.Images, 208, wide: true, navigate: () => opens++);
                Assert.Null(card.Scope);
                Assert.Null(item.Source);
                Assert.True(card.IsNavigation);
                Assert.Equal("Collapsed", card.PlayVisibility.ToString());
                Assert.Equal("Collapsed", card.UserStateVisibility.ToString());
                Assert.Equal("Collapsed", card.FavoriteActionVisibility.ToString());
                Assert.Equal("Collapsed", card.MoreVisibility.ToString());
                card.OpenNavigation();
                Assert.Equal(1, opens);
                var shelf = new Momoka.Shell.ViewModels.CardShelf("媒体库", fixture.Images, 208, true);
                var library = fixture.Scope.Bind(new EmbyItem { Id = "library", Name = "电影", Type = EmbyItemType.CollectionFolder });
                shelf.Apply([library]);
                var normal = shelf.Cards[0];
                shelf.Cards.Add(card);
                var changes = 0;
                shelf.Cards.CollectionChanged += (_, _) => changes++;
                shelf.Apply([library]);
                Assert.Equal(0, changes);
                Assert.True(ReferenceEquals(normal, shelf.Cards[0]));
                Assert.True(ReferenceEquals(card, shelf.Cards[1]));
                shelf.Apply([]);
                Assert.Equal(1, shelf.Cards.Count);
                Assert.True(ReferenceEquals(card, shelf.Cards[0]));
                shelf.Clear();
                Assert.Equal(0, shelf.Cards.Count);
            }));
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas })
            Test("回退卡片展示：保留服务器原名与单集原文 " + kind, () => CardImageContext.Run(async () =>
            {
                await using var fixture = new CardImageFixture(false, kind);
                var item = fixture.Scope.Bind(new EmbyItem
                {
                    Id = "episode",
                    Type = EmbyItemType.Episode,
                    Name = "延康双雄 (2021) {tmdbid=123}",
                    SeriesName = "牧神记",
                    ProductionYear = 2021
                });
                var card = new CardItem(item, fixture.Images, 170);
                Assert.Equal(item.Name, card.Title);
                Assert.Equal(item.CardSubtitle, card.Subtitle);
                Assert.True(ReferenceEquals(item, card.Item));
            }));
        Test("封面说明文字：四行都跟着「封面文字对齐」走，默认向左", () => CardImageContext.Run(async () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var card = XDocument.Load(Path.Combine(directory!.FullName, "src/Momoka.Shell/Views/PosterCard.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            // 2026-11-28 用户令「在设置中新增居中还是向左对齐的选项」：四行不再写死居中，也不各自判断，全部绑
            // CardItem.TitleAlignment；音乐库专辑格那份模板绑同一个属性。
            foreach (var name in new[] { "TitleLine", "SubLine", "SourceLine", "NoteLine" })
            {
                var text = card.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
                Assert.Contains("Card.TitleAlignment", (string?)text.Attribute("TextAlignment"));
            }
            var music = XDocument.Load(Path.Combine(directory!.FullName, "src/Momoka.Shell/Views/MusicLibraryPage.xaml"));
            var tile = music.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "MusicTileTemplate");
            var lines = tile.Descendants().Where(element => element.Name.LocalName == "TextBlock").ToArray();
            Assert.Equal(2, lines.Length);
            Assert.True(lines.All(line => ((string?)line.Attribute("TextAlignment"))?.Contains("TitleAlignment") == true));

            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            var item = fixture.Scope.Bind(new EmbyItem { Id = "caption", Name = "片名", Type = EmbyItemType.Movie });
            Momoka.Infrastructure.CardCaption.Apply(Momoka.Infrastructure.CardCaption.Left);
            var plain = new CardItem(item, fixture.Images, 170);
            Assert.Equal(Microsoft.UI.Xaml.TextAlignment.Left, plain.TitleAlignment);
            Assert.Equal(new Microsoft.UI.Xaml.Thickness(0, 8, 0, 0), plain.TextMargin);

            // 换档要当场通知到屏上的卡片，而不是等下一次重建。
            var raised = new List<string?>();
            plain.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
            try
            {
                Momoka.Infrastructure.CardCaption.Apply(Momoka.Infrastructure.CardCaption.Center);
                Assert.Equal(Microsoft.UI.Xaml.TextAlignment.Center, plain.TitleAlignment);
                Assert.Equal(new Microsoft.UI.Xaml.Thickness(0, 4, 0, 0), plain.TextMargin);
                Assert.True(raised.Contains("TitleAlignment"), "换档没有通知标题对齐");
                Assert.True(raised.Contains("TextMargin"), "换档没有通知文字留白");
            }
            finally
            {
                Momoka.Infrastructure.CardCaption.Apply(Momoka.Infrastructure.CardCaption.Default);
                plain.AbandonPoster();
            }
        }));
        Test("封面对齐：不切换设置也能释放旧卡和登记项，通知中创建的新卡从下轮接收", () =>
        {
            var saved = Momoka.Infrastructure.CardCaption.LeftAligned;
            var item = new EmbyItem { Id = "caption", Name = "匿名", Type = EmbyItemType.Movie };
            CardItem Create() => new(item, null!, 170, navigate: static () => { });
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            WeakReference Browse()
            {
                var first = Create();
                for (var index = 0; index < 512; index++) Create();
                return new WeakReference(first);
            }

            // 不靠更改偏好触发清扫，验证连续浏览释放后的登记量。
            var cards = (System.Collections.IEnumerable)typeof(CardItem).GetField("CaptionCards",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
            var start = cards.Cast<object>().Count();
            var expired = Browse();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(expired.IsAlive);
            Assert.True(cards.Cast<object>().Count() <= start, "旧卡的对齐登记不能按浏览量无限增长");

            var firstCard = Create();
            var secondCard = Create();
            CardItem? added = null;
            var oldChanges = new List<string?>();
            var newChanges = new List<string?>();
            firstCard.PropertyChanged += (_, args) => oldChanges.Add(args.PropertyName);
            secondCard.PropertyChanged += (_, args) =>
            {
                oldChanges.Add(args.PropertyName);
                if (added is not null) return;
                added = Create();
                added.PropertyChanged += (_, change) => newChanges.Add(change.PropertyName);
            };
            try
            {
                var next = saved ? Momoka.Infrastructure.CardCaption.Center : Momoka.Infrastructure.CardCaption.Left;
                Momoka.Infrastructure.CardCaption.Apply(next);
                Assert.NotNull(added);
                Assert.Equal(firstCard.TitleAlignment, added!.TitleAlignment);
                Assert.True(oldChanges.SequenceEqual(["TitleAlignment", "TextMargin", "TitleAlignment", "TextMargin"]));
                Assert.Equal(0, newChanges.Count);
                Momoka.Infrastructure.CardCaption.Apply(next);
                Assert.Equal(4, oldChanges.Count);
                Momoka.Infrastructure.CardCaption.Apply(saved ? Momoka.Infrastructure.CardCaption.Left : Momoka.Infrastructure.CardCaption.Center);
                Assert.Equal(8, oldChanges.Count);
                Assert.True(newChanges.SequenceEqual(["TitleAlignment", "TextMargin"]));
            }
            finally
            {
                Momoka.Infrastructure.CardCaption.Apply(saved ? Momoka.Infrastructure.CardCaption.Left : Momoka.Infrastructure.CardCaption.Center);
                GC.KeepAlive(firstCard);
                GC.KeepAlive(secondCard);
                GC.KeepAlive(added);
            }
        });
        Test("媒体订阅卡标题固定居中", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var subs = XDocument.Load(Path.Combine(directory!.FullName,
                "src/Momoka.Shell/Views/MoviePilotSubscriptionsView.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var title = subs.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SubscriptionTitle");
            Assert.Equal("Center", (string?)title.Attribute("TextAlignment"));
        });
        Test("集列表卡标题始终向左，不跟全局居中", () => CardImageContext.Run(async () =>
        {
            Momoka.Infrastructure.CardCaption.Apply(Momoka.Infrastructure.CardCaption.Center);
            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            var item = fixture.Scope.Bind(new EmbyItem { Id = "episode-pinned-left", Name = "第 1 集", Type = EmbyItemType.Episode });
            var card = new CardItem(item, fixture.Images, 300, wide: true, captionLeft: true);
            try
            {
                Assert.Equal(Microsoft.UI.Xaml.TextAlignment.Left, card.TitleAlignment);
                Assert.Equal(new Microsoft.UI.Xaml.Thickness(0, 8, 0, 0), card.TextMargin);
            }
            finally
            {
                card.AbandonPoster();
                Momoka.Infrastructure.CardCaption.Apply(Momoka.Infrastructure.CardCaption.Default);
            }
        }));
        Test("回退卡片展示：恢复单行标题与图标缺图占位", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var card = XDocument.Load(Path.Combine(directory!.FullName, "src/Momoka.Shell/Views/PosterCard.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var title = card.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "TitleLine");
            Assert.Equal("1", (string?)title.Attribute("MaxLines"));
            Assert.Null(title.Attribute("Height"));
            Assert.False(card.Descendants().Any(element => (string?)element.Attribute(x + "Name") == "PlaceholderTitle"));
        });
        Test("轮播媒体库：三卡宽度、透明标题且没有底部遮罩或模糊", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var card = XDocument.Load(Path.Combine(directory!.FullName, "src/Momoka.Shell/Views/PosterCard.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var surface = card.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "CaptionSurface");
            Assert.Null(surface.Attribute("Height"));
            Assert.Equal("Transparent", (string?)surface.Attribute("Background"));
            Assert.True(surface.Descendants().Any(element => (string?)element.Attribute(x + "Name") == "TitleLine"));
            var states = card.Descendants().Where(element => element.Name.LocalName == "VisualState").ToArray();
            var plain = states.Single(element => (string?)element.Attribute(x + "Name") == "CaptionPlain");
            Assert.False(plain.Descendants().Any());
            var scrim = states.Single(element => (string?)element.Attribute(x + "Name") == "CaptionOnScrim");
            Assert.False(scrim.Descendants().Any(element => ((string?)element.Attribute("Target"))?.StartsWith("CaptionSurface.", StringComparison.Ordinal) == true));
            var home = XDocument.Load(Path.Combine(directory.FullName, "src/Momoka.Shell/Views/HomePage.xaml"));
            var overlay = home.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "LibraryOverlay");
            Assert.Equal("660", (string?)overlay.Attribute("MaxWidth"));
            Assert.False(overlay.Descendants().Any(element => ((string?)element.Attribute(x + "Name"))?.StartsWith("LibraryReading", StringComparison.Ordinal) == true));
            Assert.True(overlay.Elements().Any(element => (string?)element.Attribute(x + "Name") == "LibraryHost"));
            var palette = XDocument.Load(Path.Combine(directory.FullName, "src/Momoka.Shell/Theme/Palette.xaml"));
            var contrast = palette.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "HighContrast");
            foreach (var (key, color) in new[]
            {
                ("EgCardCaptionForegroundBrush", "SystemColorWindowTextColor"),
                ("EgCardCaptionSecondaryBrush", "SystemColorWindowTextColor")
            })
            {
                var brush = contrast.Descendants().Single(element => (string?)element.Attribute(x + "Key") == key);
                Assert.Equal("{ThemeResource " + color + "}", (string?)brush.Attribute("Color"));
                Assert.False(palette.Root!.Elements().Any(element => (string?)element.Attribute(x + "Key") == key),
                    "顶层同名资源会遮住高对比度字典");
            }
        });
    }
}
