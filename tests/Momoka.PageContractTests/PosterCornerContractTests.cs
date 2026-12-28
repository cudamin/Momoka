using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PosterCornerContractTests
{
    internal static void Register()
    {
        Test("共享圆角表逐项列出样式字典中的角色和当前值", () =>
        {
            var root = RepositoryRoot();
            var manual = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            var start = manual.IndexOf("### 2.4 全部共享圆角", StringComparison.Ordinal);
            var end = manual.IndexOf("### 2.5 ", StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, "缺少共享圆角表");
            var table = manual[start..end];
            var styles = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var role in styles.Root!.Elements().Where(e => e.Name.LocalName == "CornerRadius"))
                Assert.Contains($"`{role.Attribute(x + "Key")?.Value}={role.Value.Trim()}`", table);
        });

        Test("前端一致性手册列出剧集组圆角、独立对照与可执行的三轮检查入口", () =>
        {
            var root = RepositoryRoot();
            var manual = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            Assert.Contains("EgEpisodeGroupCornerRadius=9", manual);
            Assert.Contains("`StorePageLayout` 常规档 35 → 43 → 35 DIP", manual);
            Assert.Contains("`EgPosterCornerRadius` 9 → 13 → 9 DIP", manual);
            Assert.Contains("重采整轮", manual);
            Assert.Contains("`lostForegroundAt` 记录首次失去前台的阶段", manual);
            Assert.Contains("移窗重试单列在 `resizeAttempts`", manual);
            foreach (var item in new[] { "三轮同一场景", "实际顺序", "Theme/Styles.xbf", "Momoka.pri",
                "保持执行状态不变", "同一容器改绑", "hc-resources", "hc-system" })
                Assert.Contains(item, manual);
            Assert.Contains("选季另查选中框、季卡外框和缩略图的四角属性", manual);
            foreach (var role in new[] { "StorePageLayout.HorizontalInset", "LibraryLoadingPosterTemplate", "ClipArtToPosterCorners",
                "EgEpisodeGroupButtonStyle", "10 次指针聚焦", "至少 5 行", "左右沿", "1 个物理像素", "不可辨" })
                Assert.Contains(role, manual);
            foreach (var path in new[] { "src/Momoka.Shell/ShellNavigationProbe.DesignTokens.cs", "tools/probe-gate.ps1",
                "tools/check-design-tokens.py", "src/Momoka.Shell/Views/StorePageLayout.cs", "src/Momoka.Shell/Views/HomePage.Carousel.cs",
                "src/Momoka.Shell/Views/LibraryPage.Header.cs", "src/Momoka.Shell/Views/PosterCard.LibraryCover.cs" })
            {
                Assert.True(File.Exists(Path.Combine(root, path)), path);
                Assert.Contains($"](../{path})", manual);
            }
            Assert.Contains("-Section design-tokens -Strict -SingleScreen -NoCoalesce", manual);
            Assert.Contains("-Exe $exe", manual);
            Assert.Contains("-ArchiveDirectory $archive", manual);
            Assert.Contains("sourceDirectory", manual);
            Assert.Contains("tools/check-design-tokens.py inset $base $inset $insetRestored", manual);
            Assert.Contains("tools/check-design-tokens.py poster $base $poster $posterRestored", manual);
            Assert.Contains("tools/test-design-tokens.py -v", manual);
        });

        Test("MoviePilot 借用海报描边的选中行和整理缩略图各取独立圆角", () =>
        {
            var root = RepositoryRoot();
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var picker = Load(root, "MoviePilotSeasonPicker.xaml");
            var button = picker.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "PickEpisodeGroup");
            var selection = button.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "EpisodeGroupSelection");
            var outline = button.Descendants().Single(e => (string?)e.Attribute("Style") == "{StaticResource EgFrameActiveStyle}");
            foreach (var layer in new[] { selection, outline })
                Assert.Equal("{StaticResource EgListRowCornerRadius}", (string?)layer.Attribute("CornerRadius"));
            var artwork = Load(root, "MoviePilotSeriesReorganizeDialog.xaml").Descendants()
                .Single(e => (string?)e.Attribute(x + "Name") == "SeriesResourceArtwork");
            Assert.Equal("{StaticResource EgSmallArtworkCornerRadius}", (string?)artwork.Attribute("CornerRadius"));
            var manual = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            Assert.Contains("`EpisodeGroupSelection` 和选中描边都取 `EgListRowCornerRadius`", manual);
            Assert.Contains("`SeriesResourceArtwork` 取 `EgSmallArtworkCornerRadius`", manual);
            Assert.Contains("描边和整理缩略图另查 XAML 资源引用", manual);
        });

        Test("剧集组：选季弹窗与媒体页的文字按钮共用独立圆角，封面和评分各按自己的角色取值", () =>
        {
            var root = RepositoryRoot();
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var styles = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            XElement Resource(string key) => styles.Root!.Elements().Single(e => (string?)e.Attribute(x + "Key") == key);
            string? Radius(string key) => Resource(key).Elements().Single(e => (string?)e.Attribute("Property") == "CornerRadius")
                .Attribute("Value")?.Value;

            foreach (var (view, name) in new[] { ("MoviePilotSeasonPicker.xaml", "PickEpisodeGroup"),
                ("MoviePilotMediaSeasonsView.xaml", "SwitchEpisodeGroup") })
            {
                var button = Load(root, view).Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
                Assert.Equal("{StaticResource EgEpisodeGroupButtonStyle}", button.Attribute("Style")?.Value, name);
                Assert.True(button.Attribute("CornerRadius") is null, name);
            }
            Assert.Equal("9", Resource("EgEpisodeGroupCornerRadius").Value.Trim());
            Assert.Equal("{StaticResource EgEpisodeGroupCornerRadius}", Radius("EgEpisodeGroupButtonStyle"));
            Assert.Equal("{StaticResource EgPosterCornerRadius}", Radius("EgArtworkTileStyle"));
            Assert.Equal("9", Resource("EgRatingBadgeCornerRadius").Value.Trim());
            var picker = Load(root, "MoviePilotSeasonPicker.xaml");
            var badge = picker.Descendants().Single(e => (string?)e.Attribute("Visibility") == "{x:Bind RatingVisibility}");
            Assert.Equal("{StaticResource EgRatingBadgeCornerRadius}", badge.Attribute("CornerRadius")?.Value);
            var season = picker.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "SeasonSelection");
            Assert.Equal("{StaticResource EgPosterCornerRadius}", season.Attribute("CornerRadius")?.Value);
        });

        Test("封面圆角：海报、媒体库、继续观看、集列表、音乐列表和人物封面共用 Emby 折算档", () =>
        {
            var root = RepositoryRoot();
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var styles = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            var poster = styles.Root!.Elements()
                .Single(element => (string?)element.Attribute(x + "Key") == "EgPosterCornerRadius");
            Assert.Equal("9", poster.Value.Trim(), "封面圆角应按 Emby Web 4.10.1.0 的 .6em／90.15% 根字号折算取整");
            var frame = styles.Root.Elements()
                .Single(element => (string?)element.Attribute(x + "Key") == "EgFrameStyle");
            Assert.Equal("{StaticResource EgPosterCornerRadius}", frame.Elements()
                .Single(element => (string?)element.Attribute("Property") == "CornerRadius")
                .Attribute("Value")?.Value);

            var posterCard = Load(root, "PosterCard.xaml");
            foreach (var name in new[] { "PosterSurface", "LibraryCoverSurface" })
                Assert.Equal("{StaticResource EgPosterCornerRadius}", posterCard.Descendants()
                    .Single(element => (string?)element.Attribute(x + "Name") == name)
                    .Attribute("CornerRadius")?.Value, name);
            Assert.Equal("{StaticResource EgFrameStyle}", posterCard.Descendants()
                .Single(element => (string?)element.Attribute(x + "Name") == "Art")
                .Attribute("Style")?.Value, "继续观看等普通海报卡");

            foreach (var page in new[] { "EpisodeRow.xaml", "MusicLibraryPage.xaml" })
            {
                var xml = Load(root, page);
                Assert.True(xml.Descendants().Any(element =>
                    (string?)element.Attribute("Style") == "{StaticResource EgFrameStyle}"),
                    page + " 的封面没有读胶片格样式");
            }
            Assert.True(Load(root, "MusicLibraryPage.xaml").Descendants().Any(element =>
                (string?)element.Attribute("CornerRadius") == "{StaticResource EgPosterCornerRadius}"),
                "音乐列表外框没有读封面圆角");

            var personPage = Load(root, "PersonPage.xaml");
            Assert.True(personPage.Descendants().Any(element => element.Name.LocalName == "Border"
                && (string?)element.Attribute("Style") == "{StaticResource EgFrameStyle}"),
                "人物页照片没有读胶片格样式");
            var personCards = personPage.Descendants().Single(element => element.Name.LocalName == "DataTemplate"
                && (string?)element.Attribute(x + "Key") == "CardTemplate");
            Assert.True(personCards.Descendants().Any(element => element.Name.LocalName == "PosterCard"),
                "人物作品卡没有走 PosterCard");
            var detailPerson = Load(root, "DetailPage.xaml").Descendants().Single(element =>
                element.Name.LocalName == "DataTemplate" && (string?)element.Attribute(x + "Key") == "PersonTemplate");
            Assert.True(detailPerson.Descendants().Any(element => element.Name.LocalName == "PosterCard"),
                "详情人物卡没有走 PosterCard");

            var coverSource = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views",
                "PosterCard.LibraryCover.cs"));
            Assert.Contains("ArtContent.SizeChanged += (_, _) => ClipArtToPosterCorners()",
                File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "PosterCard.xaml.cs")));
            Assert.Contains("CreateGeometricClip", coverSource);
            Assert.Contains("EgPosterCornerRadius", coverSource);
        });
    }

    private static XDocument Load(string root, string page) =>
        XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", page));

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Momoka.sln"))) return folder.FullName;
        throw new AssertionException("未找到当前测试工作树");
    }
}
