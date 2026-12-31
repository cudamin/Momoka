using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Views;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PosterCaptionTests
{
    internal static void Register()
    {
        Test("详情压图文字：真实样式方法保留标题与副行层级，首页库卡独立", () => CardImageContext.Run(async () =>
        {
            SetStyles();
            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            var poster = new PosterCard { OnScrim = true };
            foreach (var type in new[] { EmbyItemType.Person, EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode })
            {
                poster.Card = new CardItem(fixture.Scope.Bind(new EmbyItem { Id = type, Type = type }), fixture.Images, 170);
                poster.ApplyCaptionStyles();
                Assert.Equal("CaptionOnScrim", poster.CaptionStateReading);
                Assert.Equal("EgOnScrimBodyStyle", poster.TitleStyleReading);
                Assert.Equal("EgOnScrimDataStyle", poster.SubtitleStyleReading);
            }
            poster.Card = new CardItem(fixture.Scope.Bind(new EmbyItem { Id = "library", Type = EmbyItemType.CollectionFolder }), fixture.Images, 208);
            poster.ApplyCaptionStyles();
            Assert.Equal("CaptionLibrary", poster.CaptionStateReading);
            poster.Card = new CardItem(fixture.Scope.Bind(new EmbyItem { Id = "person", Type = EmbyItemType.Person }), fixture.Images, 170);
            poster.ApplyCaptionStyles();
            Assert.Equal("CaptionOnScrim", poster.CaptionStateReading);
            poster.OnScrim = false;
            poster.ApplyCaptionStyles();
            Assert.Equal("CaptionPlain", poster.CaptionStateReading);
            Assert.Equal("EgBodyStyle", poster.TitleStyleReading);
            Assert.Equal("EgDataStyle", poster.SubtitleStyleReading);
            poster.Card = new CardItem(fixture.Scope.Bind(new EmbyItem { Id = "upcoming", Type = EmbyItemType.Episode }), fixture.Images, 170, upcoming: true);
            poster.ApplyCaptionStyles();
            Assert.Equal("EgCaptionStyle", poster.SubtitleStyleReading);
        }));
        Test("详情压图文字：可执行视觉状态资源链与固定副行吻合，高对比度可覆盖", () =>
        {
            var root = FindRoot();
            var card = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/PosterCard.xaml"));
            var palette = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Theme/Palette.xaml"));
            var styles = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Theme/Styles.xaml"));
            var state = Named(card, "CaptionOnScrim");
            var library = Named(card, "CaptionLibrary");
            foreach (var (target, role) in new[] { ("TitleLine.Foreground", "Foreground"), ("SubLine.Foreground", "Secondary"),
                ("SourceLine.Foreground", "Secondary"), ("NoteLine.Foreground", "Secondary") })
            {
                Assert.Equal("{ThemeResource EgMediaCaption" + role + "Brush}", (string?)state.Descendants().Single(element => (string?)element.Attribute("Target") == target).Attribute("Value"));
                Assert.Equal("{ThemeResource EgCardCaption" + role + "Brush}", (string?)library.Descendants().Single(element => (string?)element.Attribute("Target") == target).Attribute("Value"));
            }
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Keyed(palette, theme);
                Assert.Equal("EgOnScrimBrush", (string?)Keyed(dictionary, "EgMediaCaptionForegroundBrush").Attribute("ResourceKey"));
                Assert.Equal("EgOnScrimDimBrush", (string?)Keyed(dictionary, "EgMediaCaptionSecondaryBrush").Attribute("ResourceKey"));
                Assert.Equal("EgTextBrush", (string?)Keyed(dictionary, "EgCardCaptionForegroundBrush").Attribute("ResourceKey"));
                Assert.Equal("EgTextBrush", (string?)Keyed(dictionary, "EgCardCaptionSecondaryBrush").Attribute("ResourceKey"));
            }
            var contrast = Keyed(palette, "HighContrast");
            foreach (var role in new[] { "Foreground", "Secondary" })
            {
                var key = "EgMediaCaption" + role + "Brush";
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Keyed(contrast, key).Attribute("Color"));
                Assert.False(palette.Root!.Elements().Any(element => (string?)element.Attribute(Xaml + "Key") == key), "顶层别名会遮住高对比度资源");
            }
            foreach (var (key, role, _) in MediaRoleSamples.Captions)
            {
                var color = (string?)Keyed(palette, key).Attribute("Color");
                Assert.Equal("{local:PaletteRole Theme=Dark, Role=" + role + "}", color);
                Assert.False(color == "#FFF3F5F8");
            }
            var data = Keyed(styles, "EgOnScrimDataStyle");
            Assert.Equal("{StaticResource EgOnScrimDimBrush}", (string?)data.Elements().Single(element => (string?)element.Attribute("Property") == "Foreground").Attribute("Value"));
            var original = XDocument.Parse(card.ToString());
            Named(original, "CaptionOnScrim").Descendants().Single(element => (string?)element.Attribute("Target") == "SubLine.Foreground")
                .SetAttributeValue("Value", "{ThemeResource EgCardCaptionSecondaryBrush}");
            Assert.False(MediaRoleUsed(Named(original, "CaptionOnScrim")), "反例未检出首页角色覆盖详情副行");
            Assert.True(MediaRoleUsed(state));
        });
        Test("媒体画刷按当前字典和角色解析初始色，拒绝串色、错用另一档和覆盖高对比度", () =>
        {
            var palette = XDocument.Load(Path.Combine(FindRoot(), "src/Momoka.Shell/Theme/Palette.xaml"));
            Assert.Equal("using:Momoka.Shell", palette.Root!.GetNamespaceOfPrefix("local")?.NamespaceName);
            foreach (var (key, _, _) in MediaRoleSamples.Colors)
            {
                var dark = Keyed(Keyed(palette, "Dark"), key);
                var light = Keyed(Keyed(palette, "Light"), key);
                Assert.True(MatchesRole(dark, "Dark", key));
                Assert.True(MatchesRole(light, "Light", key));
                Assert.False(MatchesRole(dark, "Light", key));
                Assert.False(MatchesRole(light, "Light", "EgScrimBrush"));
                var wrong = new XElement(light);
                wrong.SetAttributeValue("Color", "#FFFFFFFF");
                Assert.False(MatchesRole(wrong, "Light", key));
                var system = key is "EgMediaScrimBrush" or "EgTextOnWarningBrush" ? "SystemColorWindowColor" : "SystemColorWindowTextColor";
                Assert.Equal("{ThemeResource " + system + "}", (string?)Keyed(Keyed(palette, "HighContrast"), key).Attribute("Color"));
            }
        });
        Test("媒体遮罩：深浅主题首帧均覆盖亮图，拒绝误用浅色页面遮罩，高对比度用系统窗口色", () =>
        {
            var shell = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            var palette = XDocument.Load(Path.Combine(shell, "Theme", "Palette.xaml"));
            var primary = ThemeColor.Parse(MediaRoleSamples.Captions.Single(entry => entry.Key == "EgOnScrimBrush").Color);
            var secondary = ThemeColor.Parse(MediaRoleSamples.Captions.Single(entry => entry.Key == "EgOnScrimDimBrush").Color);
            var white = ThemeColor.Parse("#FFFFFF");
            foreach (var name in new[] { "Dark", "Light" })
            {
                var dictionary = Keyed(palette, name);
                var brush = Keyed(dictionary, "EgMediaScrimBrush");
                Assert.Equal("SolidColorBrush", brush.Name.LocalName);
                var shade = InitialMediaColor(dictionary, "EgMediaScrimBrush");
                var modal = ThemeColor.Parse(Keyed(dictionary, "EgScrimColor").Value);
                Assert.Equal(UiThemes.System(name == "Dark").Colors.Scrim, modal);
                Assert.Equal("{StaticResource EgScrimColor}", (string?)Keyed(dictionary, "EgScrimBrush").Attribute("Color"));
                Assert.Equal(UiThemes.System(true).Colors.Scrim, shade);
                foreach (var image in new[] { white, ThemeColor.Parse("#000000") })
                {
                    var background = image.Mix(shade, shade.A / 255d);
                    Assert.True(ThemeColor.Contrast(primary, background) >= 4.5);
                    Assert.True(ThemeColor.Contrast(secondary, background) >= 4.5);
                    Assert.True(ThemeColor.Contrast(primary, image.Mix(shade, 0.78 * shade.A / 255d)) >= 3);
                }
                if (name == "Light")
                {
                    Assert.True(ThemeColor.Contrast(secondary, white.Mix(modal, modal.A / 255d)) < 4.5);
                    Assert.True(ThemeColor.Contrast(white, white.Mix(modal, 0.78 * modal.A / 255d)) < 3);
                }
            }
            Assert.False(palette.Root!.Elements().Any(node => (string?)node.Attribute(Xaml + "Key") == "EgMediaScrimBrush"));
            var contrast = Keyed(palette, "HighContrast");
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Keyed(contrast, "EgMediaScrimBrush").Attribute("Color"));
            foreach (var (view, control) in new[] { ("LibraryPage", "SettingsScrim"), ("LibraryPage", "FilterScrim"),
                ("MoviePilotSearchDialog", "DialogRoot") })
            {
                var surface = Named(XDocument.Load(Path.Combine(shell, "Views", view + ".xaml")), control);
                Assert.Equal("{ThemeResource EgScrimBrush}", (string?)surface.Attribute("Background"));
            }
            var subscription = XDocument.Load(Path.Combine(shell, "Views", "MoviePilotSubscriptionPage.xaml"));
            Assert.False(subscription.Descendants().Any(node => (string?)node.Attribute(Xaml + "Name") == "DetailBackdropScrim"));
            Assert.Equal("{ThemeResource EgWindowBrush}", (string?)Named(subscription, "NarrowReadingTint").Attribute("Background"));
        });
        Test("海报选中态只调整操作层实心图标，不改未选字形、角标和订阅墙", () =>
        {
            var root = FindRoot();
            var card = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/PosterCard.xaml"));
            var doc = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            foreach (var (name, off, on) in new[] { ("Watched", "\uE73E", "\uEC61"), ("Favorite", "\uEB51", "\uEB52") })
            {
                var glyphs = Named(card, name + "Glyphs");
                var outline = glyphs.Elements().Single(node => (string?)node.Attribute("Glyph") == off);
                var filled = glyphs.Elements().Single(node => (string?)node.Attribute("Glyph") == on);
                Assert.True(outline.Attribute("Foreground") is null);
                var role = "EgPoster" + name + "Brush";
                Assert.Equal("{ThemeResource " + role + "}", (string?)filled.Attribute("Foreground"));
                Assert.Equal(1, card.Descendants().Attributes().Count(a => a.Value.Contains(role, StringComparison.Ordinal)));
                Assert.Contains(role, doc);
            }
            var badge = card.Descendants().Single(node => (string?)node.Attribute("Visibility") == "{x:Bind Card.FavoriteBadgeVisibility, Mode=OneWay}");
            Assert.Equal("{ThemeResource EgDangerBrush}", (string?)badge.Attribute("Foreground"));
        });
        Test("海报系统底只在高对比度选中图标下出现，按钮模板、焦点与命中仍归原控件", () =>
        {
            var shell = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            var card = XDocument.Load(Path.Combine(shell, "Views", "PosterCard.xaml"));
            var palette = XDocument.Load(Path.Combine(shell, "Theme", "Palette.xaml"));
            foreach (var mode in new[] { "Dark", "Light", "HighContrast" })
                Assert.Equal(mode == "HighContrast" ? "1" : "0", Keyed(Keyed(palette, mode), "EgPosterSelectedSurfaceOpacity").Value);
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Keyed(Keyed(palette, "HighContrast"), "EgWindowBrush").Attribute("Color"));
            var style = Keyed(card, "EgPosterSelectedSurfaceStyle");
            var setters = style.Elements().ToDictionary(node => (string)node.Attribute("Property")!, node => (string)node.Attribute("Value")!);
            Assert.Equal("{ThemeResource EgWindowBrush}", setters["Background"]);
            Assert.Equal("{ThemeResource EgPosterSelectedSurfaceOpacity}", setters["Opacity"]);
            Assert.Equal("False", setters["IsHitTestVisible"]);
            Assert.Equal("-2", setters["Margin"]);
            Assert.Equal(2, card.Descendants().Count(e => (string?)e.Attribute("Style") == "{StaticResource EgPosterSelectedSurfaceStyle}"));
            foreach (var name in new[] { "Watched", "Favorite" })
            {
                var button = Named(card, name + "Button");
                Assert.Equal("{StaticResource EgCardActionButtonStyle}", (string?)button.Attribute("Style"));
                Assert.True(button.Attribute("Background") is null && button.Attribute("UseSystemFocusVisuals") is null);
                var plate = Named(button, name + "Glyphs").Elements().First();
                Assert.Equal("Border", plate.Name.LocalName);
                Assert.Equal("{StaticResource EgPosterSelectedSurfaceStyle}", (string?)plate.Attribute("Style"));
                Assert.Equal("Raw", (string?)plate.Attribute("AutomationProperties.AccessibilityView"));
                Assert.Equal("{x:Bind Card." + name + "Visibility, Mode=OneWay}", (string?)plate.Attribute("Visibility"));
            }
            var window = ThemeColor.Parse("#111111");
            var ink = ThemeColor.Parse("#888888");
            Assert.True(ThemeColor.Contrast(ink, window) >= 4.5);
            Assert.True(ThemeColor.Contrast(ink, ThemeColor.Parse("#FFFFFF").Mix(window, 0.78)) < 3);
        });
        Test("订阅墙执行状态与勾号在媒体层保持可读，批次横幅使用普通页面色", () =>
        {
            var root = FindRoot();
            var shell = Path.Combine(root, "src", "Momoka.Shell");
            var palette = XDocument.Load(Path.Combine(shell, "Theme", "Palette.xaml"));
            var styles = XDocument.Load(Path.Combine(shell, "Theme", "Styles.xaml"));
            var wall = XDocument.Load(Path.Combine(shell, "Views", "MoviePilotSubscriptionWallCard.xaml"));
            var code = File.ReadAllText(Path.Combine(shell, "Views", "MoviePilotSubscriptionWallCard.xaml.cs"));
            Assert.Equal("{x:Bind StateStyle(Card.WallStateTone), Mode=OneWay}", (string?)Named(wall, "CardState").Attribute("Style"));
            Assert.True(Named(wall, "CardState").Attribute("Foreground") is null);
            Assert.Equal("{ThemeResource EgMediaAccentBrush}", (string?)Named(wall, "SubmittedMark").Attribute("Foreground"));
            var badge = Named(wall, "BestVersionBadge");
            Assert.Equal("{ThemeResource EgWarningBrush}", (string?)badge.Attribute("Background"));
            Assert.Equal("{ThemeResource EgTextOnWarningBrush}", (string?)badge.Elements().Single().Attribute("Foreground"));
            Assert.Contains("ToneBrush(ViewModel.WallBatchTone)", File.ReadAllText(Path.Combine(shell, "Views", "MoviePilotSubscriptionWallView.xaml")));
            var doc = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            var white = ThemeColor.Parse("#FFFFFF");
            var worst = white.Mix(ThemeColor.Parse("#0C0E11"), 180d / 255);
            var hc = Keyed(palette, "HighContrast");
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Keyed(hc, "EgTextOnWarningBrush").Attribute("Color"));
            foreach (var role in new[] { "Info", "Accent", "Danger", "Warning", "CaptionSecondary" })
            {
                var styleName = "EgMedia" + role + "Style";
                var key = "EgMedia" + role + "Brush";
                Assert.Contains(styleName, code);
                var style = Keyed(styles, styleName);
                Assert.Equal("{StaticResource EgCaptionStyle}", (string?)style.Attribute("BasedOn"));
                Assert.Equal("{ThemeResource " + key + "}", (string?)style.Elements().Single().Attribute("Value"));
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Keyed(hc, key).Attribute("Color"));
                if (role == "CaptionSecondary") continue;
                Assert.Contains(key, doc);
                foreach (var theme in new[] { "Dark", "Light" })
                {
                    var dictionary = Keyed(palette, theme);
                    var initial = InitialMediaColor(dictionary, key);
                    var warning = ThemeColor.Parse(Keyed(dictionary, "EgWarningColor").Value);
                    var bolt = InitialMediaColor(dictionary, "EgTextOnWarningBrush");
                    Assert.True(ThemeColor.Contrast(initial, worst) >= 4.8);
                    Assert.True(ThemeColor.Contrast(bolt, warning) >= 4.5);
                    if (theme == "Light") Assert.True(ThemeColor.Contrast(ThemeColor.Parse(Keyed(dictionary, "Eg" + role + "Color").Value), worst) < 4.5);
                    else Assert.True(ThemeColor.Contrast(white, warning) < 3);
                }
            }
        });
        Test("飞牛横卡：有评分时使用媒体遮罩，普通卡和无评分横卡不显示", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(kind: MediaServerKind.FnNas);
            foreach (var (wide, score, expected) in new[] { (true, 8.6f, "8.6"), (true, 0f, ""), (false, 8.6f, "") })
            {
                var movie = fixture.Scope.Bind(new EmbyItem { Id = $"film-{wide}-{score}", Type = EmbyItemType.Movie, CommunityRating = score });
                var item = new CardItem(movie, fixture.Images, 320, wide: wide, fnNasWide: wide);
                Assert.Equal(expected, item.RatingText);
                Assert.Equal(expected.Length > 0 ? Visibility.Visible : Visibility.Collapsed, item.RatingVisibility);
            }
            var shell = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            var card = XDocument.Load(Path.Combine(shell, "Views", "PosterCard.xaml"));
            var rating = card.Descendants().Single(node => (string?)node.Attribute("Text") == "{x:Bind Card.RatingText, Mode=OneWay}");
            Assert.Equal("{ThemeResource EgMediaScrimBrush}", (string?)rating.Parent!.Attribute("Background"));
            Assert.Equal("{x:Bind Card.RatingVisibility, Mode=OneWay}", (string?)rating.Parent!.Attribute("Visibility"));
        }));
        Test("飞牛横卡：金色评分在最亮的媒体底板上可读，高对比度跟随系统前景", () =>
        {
            var shell = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            var card = XDocument.Load(Path.Combine(shell, "Views", "PosterCard.xaml"));
            var rating = card.Descendants().Single(node => (string?)node.Attribute("Text") == "{x:Bind Card.RatingText, Mode=OneWay}");
            Assert.Equal("{ThemeResource EgMediaRatingForegroundBrush}", (string?)rating.Attribute("Foreground"));
            var palette = XDocument.Load(Path.Combine(shell, "Theme", "Palette.xaml"));
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Keyed(palette, theme);
                var shade = InitialMediaColor(dictionary, "EgMediaScrimBrush");
                var ink = InitialMediaColor(dictionary, "EgMediaRatingForegroundBrush");
                var lightest = ThemeColor.Parse("#FFFFFF").Mix(shade, shade.A / 255d);
                Assert.True(ink.R > ink.G && ink.G > ink.B && ink.A == 255);
                Assert.True(ThemeColor.Contrast(ink, lightest) >= 4.5);
                Assert.True(ThemeColor.Contrast(UiThemes.System(theme == "Dark").Colors.Warning, lightest) < 4.5);
            }
            Assert.Equal("{ThemeResource SystemColorWindowTextColor}",
                (string?)Keyed(Keyed(palette, "HighContrast"), "EgMediaRatingForegroundBrush").Attribute("Color"));
        });
        Test("海报遮罩：时长、清晰度、订阅进度和操作随系统底色切换，固定渐变与强调标记独立", () =>
        {
            var shell = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            XDocument View(string name) => XDocument.Load(Path.Combine(shell, "Views", name + ".xaml"));
            var palette = XDocument.Load(Path.Combine(shell, "Theme", "Palette.xaml"));
            var contrast = Keyed(palette, "HighContrast");
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Keyed(contrast, "EgScrimBrush").Attribute("Color"));
            foreach (var role in new[] { "EgMediaCaptionForegroundBrush", "EgMediaCaptionSecondaryBrush" })
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Keyed(contrast, role).Attribute("Color"));
            var poster = View("PosterCard");
            var subscription = View("MoviePilotSubscriptionPoster");
            var wall = View("MoviePilotSubscriptionWallCard");
            var popular = View("MoviePilotSubscriptionPopularView");
            var primary = new List<XElement>();
            foreach (var field in new[] { "DurationText", "ResolutionText" })
                primary.Add(poster.Descendants().Single(node => (string?)node.Attribute("Text") == "{x:Bind Card." + field + ", Mode=OneWay}"));
            primary.Add(popular.Descendants().Single(node => (string?)node.Attribute("Text") == "{x:Bind RatingText}"));
            var metadata = Named(subscription, "SubscriptionMetadata");
            var surfaces = primary.Select(label => label.Parent!).Concat([metadata, Named(subscription, "HoverShade"),
                Named(poster, "HoverShade"), Named(wall, "Root").Elements().ElementAt(1)]);
            foreach (var surface in surfaces)
                Assert.Equal("{ThemeResource EgMediaScrimBrush}", (string?)surface.Attribute("Background"));
            var details = metadata.Descendants().Where(node => node.Name.LocalName is "TextBlock" or "FontIcon").ToArray();
            Assert.Equal(3, details.Length);
            primary.AddRange(details);
            primary.Add(Named(subscription, "SubscriptionMore"));
            foreach (var name in new[] { "CardYear", "CardTitle", "CardProgress", "WallDownloadProgressText", "WallUpgradeProgressText", "CardMore" })
                primary.Add(Named(wall, name));
            primary.Add(Named(wall, "CardProgress").Parent!.Elements().Single(node => node.Name.LocalName == "FontIcon"));
            var secondary = Named(wall, "CardUpdated").Parent!.Elements().ToArray();
            Assert.Equal(2, secondary.Length);
            var action = Keyed(poster, "EgCardActionButtonStyle").Elements().Single(node => (string?)node.Attribute("Property") == "Foreground");
            foreach (var element in primary.Append(action).Concat(secondary))
            {
                var attribute = element == action ? "Value" : "Foreground";
                var role = secondary.Contains(element) ? "EgMediaCaptionSecondaryBrush" : "EgMediaCaptionForegroundBrush";
                bool Follows(XElement node) => (string?)node.Attribute(attribute) == "{ThemeResource " + role + "}";
                Assert.True(Follows(element), element.ToString(SaveOptions.DisableFormatting));
                var fixedInk = new XElement(element);
                fixedInk.SetAttributeValue(attribute, "{ThemeResource EgOnScrimBrush}");
                Assert.False(Follows(fixedInk));
                fixedInk.SetAttributeValue(attribute, "{StaticResource " + role + "}");
                Assert.False(Follows(fixedInk));
            }
            Assert.Equal("{ThemeResource EgTextOnAccentBrush}", (string?)Named(wall, "SelectionCheck").Elements().Single().Attribute("Foreground"));
            var banner = Keyed(View("HomeBanner"), "EgBannerStoreTitleStyle");
            Assert.Equal("{StaticResource EgOnScrimBrush}", (string?)banner.Elements().Single(node => (string?)node.Attribute("Property") == "Foreground").Attribute("Value"));
        });
        Test("人物卡双模板：整组卡片都接收货架文字模式", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/Views/ShelfStrip.xaml.cs"));
            var start = source.IndexOf("private void PaintInk", StringComparison.Ordinal);
            var end = source.IndexOf("internal PosterCard? CardElement", start, StringComparison.Ordinal);
            Assert.Contains("foreach (var card in CardsIn(container)) card.OnScrim = OnScrim;", source[start..end]);
            var template = XDocument.Load(Path.Combine(FindRoot(), "src/Momoka.Shell/Views/DetailPage.xaml"));
            var person = template.Descendants().Single(element => (string?)element.Attribute(Xaml + "Key") == "PersonTemplate");
            Assert.Equal(2, person.Descendants().Count(element => element.Name.LocalName == "PosterCard"));
        });
        Test("详情压图文字：OnScrim切换与回收换卡均调用同一生产样式入口", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/Views/PosterCard.xaml.cs"));
            var start = source.IndexOf("private static void OnScrimChanged", StringComparison.Ordinal);
            var end = source.IndexOf("private readonly Dictionary<TextBlock", start, StringComparison.Ordinal);
            Assert.Contains("card.ApplyCaptionStyles();", source[start..end]);
            start = source.IndexOf("private static void OnCardChanged", StringComparison.Ordinal);
            end = source.IndexOf("private void OnLoaded", start, StringComparison.Ordinal);
            Assert.Contains("card.ApplyCaptionStyles();", source[start..end]);
        });
        Test("收藏与预告探针遵循封面文字设置并识别错行反例", () =>
        {
            var root = FindRoot();
            foreach (var (file, method) in new[]
            {
                ("ShellNavigationProbe.LibraryFavorites.cs", "private async Task LibraryFavoritesAsync()"),
                ("ShellNavigationProbe.Upcoming.cs", "private async Task LibraryUpcomingAsync()")
            })
            {
                var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell", file));
                var start = source.IndexOf(method, StringComparison.Ordinal);
                Assert.True(start >= 0);
                var body = source[start..source.IndexOf("\n    }", start, StringComparison.Ordinal)];
                Assert.True(ChecksBothLines(body), file);
                Assert.False(ChecksBothLines(body.Replace("== expectedAlignment", "== TextAlignment.Center")));
                Assert.False(ChecksBothLines(body.Replace("TitleLine", "SubLine")));
                Assert.False(ChecksBothLines(body.Replace("SubLine", "TitleLine")));
            }

            static bool ChecksBothLines(string body) => string.Concat(body.Where(c => !char.IsWhiteSpace(c))).Contains(
                "varexpectedAlignment=CardCaption.LeftAligned?TextAlignment.Left:TextAlignment.Center;"
                + "Require(Get<TextBlock>(card,\"TitleLine\").TextAlignment==expectedAlignment"
                + "&&Get<TextBlock>(card,\"SubLine\").TextAlignment==expectedAlignment,", StringComparison.Ordinal);
        });
        Test("收藏与预告卡片的标题和副行随全局封面文字偏好往返", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(false, MediaServerKind.Emby);
            var template = XDocument.Load(Path.Combine(FindRoot(), "src/Momoka.Shell/Views/PosterCard.xaml"));
            foreach (var line in new[] { "TitleLine", "SubLine" })
                Assert.Equal("{x:Bind Card.TitleAlignment, Mode=OneWay}", (string?)Named(template, line).Attribute("TextAlignment"));
            var saved = CardCaption.LeftAligned ? CardCaption.Left : CardCaption.Center;
            try
            {
                var cards = new[] { false, true }.Select(upcoming => new CardItem(fixture.Scope.Bind(new EmbyItem
                {
                    Id = upcoming ? "preview" : "favorite",
                    Type = EmbyItemType.Episode,
                    UserData = new() { IsFavorite = !upcoming }
                }), fixture.Images, 216, wide: true, upcoming: upcoming)).ToArray();
                foreach (var value in new[] { CardCaption.Default, CardCaption.Center, CardCaption.Left })
                {
                    CardCaption.Apply(value);
                    foreach (var item in cards)
                        Assert.Equal(value == CardCaption.Center ? TextAlignment.Center : TextAlignment.Left, item.TitleAlignment);
                }
            }
            finally { CardCaption.Apply(saved); }
        }));
    }

    private static bool MediaRoleUsed(XElement state) => state.Descendants().Single(element => (string?)element.Attribute("Target") == "SubLine.Foreground")
        .Attribute("Value")?.Value == "{ThemeResource EgMediaCaptionSecondaryBrush}";
    private static bool MatchesRole(XElement brush, string theme, string key) =>
        brush.Name.LocalName == "SolidColorBrush" && (string?)brush.Attribute(Xaml + "Key") == key
        && (string?)brush.Attribute("Color") == "{local:PaletteRole Theme=" + theme + ", Role=" + key + "}";

    private static ThemeColor InitialMediaColor(XElement dictionary, string key)
    {
        var theme = (string)dictionary.Attribute(Xaml + "Key")!;
        Assert.True(theme is "Dark" or "Light" && MatchesRole(Keyed(dictionary, key), theme, key), key);
        var sample = MediaRoleSamples.Colors.Single(color => color.Key == key);
        return ThemeColor.Parse(theme == "Dark" ? sample.Dark : sample.Light);
    }

    private static void SetStyles()
    {
        foreach (var key in new[] { "EgBodyStyle", "EgOnScrimBodyStyle", "EgDataStyle", "EgOnScrimDataStyle", "EgCaptionStyle" })
            Application.Current.Resources[key] = new Style(key);
    }
    private static XElement Named(XContainer document, string name) => document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    private static XElement Keyed(XContainer document, string key) => document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Key") == key);
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("测试不在Momoka树中");
    }
}
