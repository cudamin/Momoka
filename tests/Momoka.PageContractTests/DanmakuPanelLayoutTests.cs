using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>集成弹幕面板的换行、滚动与搜索区排版契约。</summary>
internal static class DanmakuPanelLayoutTests
{
    internal static void Register()
    {
        Test("R：集成弹幕面板按视口宽度换行并保留纵向滚动", () =>
        {
            var panel = PanelDocument();
            var scroll = panel.Descendants().SingleOrDefault(element => Name(element) == "PanelScroll")
                ?? throw new AssertionException("缺少弹幕面板的纵向视口");
            Assert.Equal("ScrollViewer", scroll.Name.LocalName);
            Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
            Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));

            var display = scroll.Descendants().SingleOrDefault(element => Name(element) == "DisplayOptionsRow")
                ?? throw new AssertionException("显示复选项仍然没有按可用宽度换行");
            Assert.Equal("WrapRow", display.Name.LocalName);
            Assert.True(display.Descendants().Any(element => Name(element) == "ScaleCheck")
                && display.Descendants().Any(element => Name(element) == "SubtitleCheck"),
                "两个显示复选项应在同一可换行区域");
            var title = scroll.Descendants().SingleOrDefault(element => Name(element) == "SearchHeading")
                ?? throw new AssertionException("缺少弹幕库标题");
            Assert.True(title.Ancestors().Any(ancestor => ancestor.Name.LocalName == "WrapRow"
                && ancestor.Descendants().Any(element => Name(element) == "SingleSourceLabel")),
                "弹幕库标题和单一来源标识应随可用宽度换行");
        });

        Test("R：集成弹幕面板季、集同行且首播日期单独一行", () =>
        {
            var grid = SeasonDateRow();
            Assert.True(LayoutIsCorrect(grid), "季、集应在同一行（季前集后），首播日期独占下一行并跨两列");

            // 负向：旧布局（集数在 Grid 外，日期与季同行）必须被同一断言识别。
            var old = new XElement(grid);
            var episode = old.Elements().Single(element => Name(element) == "CustomEpisodeBox");
            episode.Remove();
            old.Add(episode);
            old.Elements().Single(element => Name(element) == "DateBox").SetAttributeValue("Grid.Row", null);
            Assert.False(LayoutIsCorrect(old), "旧布局没有被识别，用例形同虚设");

            // 负向：给季框加回固定宽度，季集大小与间距又会对不上。
            var fixedWidth = new XElement(grid);
            fixedWidth.Elements().Single(element => Name(element) == "SeasonBox").SetAttributeValue("Width", "70");
            Assert.False(LayoutIsCorrect(fixedWidth), "固定宽度没有被识别");
        });

        Test("R：集成弹幕面板季、集、首播日期都有中英文列名", () =>
        {
            var root = FindRoot();
            AssertHeader(root, "zh-Hans", "DanmakuPanel_SeasonBox.Header", "季数");
            AssertHeader(root, "en-US", "DanmakuPanel_SeasonBox.Header", "Season");
            AssertHeader(root, "zh-Hans", "DanmakuPanel_CustomEpisodeBox.Header", "集数");
            AssertHeader(root, "en-US", "DanmakuPanel_CustomEpisodeBox.Header", "Episode");
            AssertHeader(root, "zh-Hans", "DanmakuPanel_DateBox.Header", "首播日期");
            AssertHeader(root, "en-US", "DanmakuPanel_DateBox.Header", "First air date");
        });
    }

    private static bool LayoutIsCorrect(XElement grid)
    {
        var columns = grid.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements().Select(element => (string?)element.Attribute("Width")).ToList();
        if (columns.Count != 2 || columns.Any(width => width != "*")) return false;
        var boxes = grid.Elements().Where(element => element.Name.LocalName == "TextBox").ToList();
        if (boxes.Count != 3) return false;
        var season = boxes[0];
        var episode = boxes[1];
        var date = boxes[2];
        if (Name(season) != "SeasonBox" || Name(episode) != "CustomEpisodeBox" || Name(date) != "DateBox") return false;
        if (string.IsNullOrWhiteSpace((string?)season.Attribute("Header"))
            || string.IsNullOrWhiteSpace((string?)episode.Attribute("Header"))
            || string.IsNullOrWhiteSpace((string?)date.Attribute("Header"))) return false;
        // 两列等分、两个框都拉伸：固定宽度在拉伸格里会居中，季集之间留一大段空档，大小也不一致。
        return (string?)season.Attribute("Grid.Row") is null
            && (string?)episode.Attribute("Grid.Row") is null
            && (string?)episode.Attribute("Grid.Column") == "1"
            && season.Attribute("Width") is null && season.Attribute("HorizontalAlignment") is null
            && episode.Attribute("Width") is null && episode.Attribute("HorizontalAlignment") is null
            && (string?)date.Attribute("Grid.Row") == "1"
            && (string?)date.Attribute("Grid.ColumnSpan") == "2";
    }

    private static XElement SeasonDateRow()
    {
        return PanelDocument().Descendants().Single(element => element.Name.LocalName == "Grid" && Name(element) == "SeasonDateRow");
    }

    private static XDocument PanelDocument() =>
        XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DanmakuPanel.xaml"));

    private static string? Name(XElement element) =>
        (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"));

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new AssertionException("找不到本次编译所属的工作树");
    }

    private static void AssertHeader(string root, string language, string key, string expected)
    {
        var resources = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Strings", language, "Resources.resw"));
        var value = resources.Root?.Elements("data")
            .Single(element => (string?)element.Attribute("name") == key)
            .Element("value")?.Value;
        Assert.Equal(expected, value);
    }
}
