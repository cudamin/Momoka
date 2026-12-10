using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PosterCornerContractTests
{
    internal static void Register()
    {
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
