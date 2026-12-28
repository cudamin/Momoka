using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>集成弹幕面板的换行、滚动与搜索区排版契约。</summary>
internal static class DanmakuPanelLayoutTests
{
    internal static void Register()
    {
        Test("弹幕浮层：开关、分页和加载操作不随表单滚走，显示、匹配和屏蔽互相独立", () =>
        {
            var panel = PanelDocument();
            XElement Find(string name) => panel.Descendants().SingleOrDefault(element => Name(element) == name)
                ?? throw new AssertionException("弹幕面板缺少 " + name);
            foreach (var name in new[] { "ShowToggle", "PanelTabs", "SettingsButton", "LoadButton" })
                Assert.False(Find(name).Ancestors().Any(element => Name(element) == "PanelScroll"), name + " 不能随表单滚动");
            Assert.Equal("DisplayTab,MatchTab,FilterTab", string.Join(',', Find("PanelTabs").Elements().Select(Name)));
            foreach (var (section, control) in new[] { ("Appearance", "OpacitySlider"), ("Filters", "BlockBox"),
                ("Matching", "SourceModeBox"), ("Matching", "SearchButton"), ("Matching", "CustomSearchButton") })
                Assert.True(Find(control).Ancestors().Contains(Find(section)), control + " 分区不正确");
            Assert.Equal("Collapsed", (string?)Find("Matching").Attribute("Visibility"));
            Assert.Equal("Collapsed", (string?)Find("Filters").Attribute("Visibility"));
        });

        Test("弹幕匹配：两库查询表单共用文字框表面，仅季集与日期五格允许小于 64 DIP", () =>
        {
            var panel = PanelDocument();
            var match = panel.Descendants().Single(element => Name(element) == "Matching");
            var ns = match.Name.Namespace;
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            const string source = "ms-appx:///Theme/TextInputs.xaml";
            Assert.Equal(source, (string?)match.Element(ns + "StackPanel.Resources")?
                .Element(ns + "ResourceDictionary")?.Attribute("Source"));
            Assert.Equal(1, panel.Descendants().Count(item => (string?)item.Attribute("Source") == source));
            foreach (var name in new[] { "TitleBox", "CustomTitleBox", "TmdbIdBox", "EpisodeBox" })
            {
                var field = match.Descendants(ns + "TextBox").Single(item => Name(item) == name);
                Assert.True(field.Attribute("Header") is not null && field.Element(ns + "TextBox.Resources") is null
                    && field.Attribute("Background") is null && field.Attribute("BorderBrush") is null, name);
            }
            foreach (var name in new[] { "SearchButton", "CustomSearchButton" })
                Assert.Equal("OnSearch", (string?)match.Descendants().Single(item => Name(item) == name).Attribute("Click"));
            var grid = match.Descendants().Single(item => Name(item) == "SeasonDateRow");
            var minimum = panel.Descendants().Single(item => (string?)item.Attribute(x + "Key") == "TextControlThemeMinWidth");
            Assert.Equal(grid.Element(ns + "Grid.Resources"), minimum.Parent);
            Assert.Equal("0", minimum.Value);
            Assert.Equal(5, grid.Elements(ns + "TextBox").Count());
            Assert.False(grid.Elements(ns + "TextBox").Any(item => item.Attribute("MinWidth") is not null));
        });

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

        Test("R：集成弹幕面板季、集同行且首播日期按年月日分格", () =>
        {
            var grid = SeasonDateRow();
            Assert.True(LayoutIsCorrect(grid), "季、集应在同一行（季前集后），首播日期在下一行按年、月、日分三格，自动填充跟在日后面");

            // 负向：旧布局（日期合成一格、与季同行）必须被同一断言识别。
            var old = new XElement(grid);
            foreach (var name in new[] { "DateMonthBox", "DateDayBox", "AutoFillDateButton" })
                old.Elements().Single(element => Name(element) == name).Remove();
            old.Elements().Single(element => Name(element) == "DateYearBox")
                .SetAttributeValue(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"), "DateBox");
            Assert.False(LayoutIsCorrect(old), "旧布局没有被识别，用例形同虚设");

            // 负向：给季框加回固定宽度，季集大小与间距又会对不上。
            var fixedWidth = new XElement(grid);
            fixedWidth.Elements().Single(element => Name(element) == "SeasonBox").SetAttributeValue("Width", "70");
            Assert.False(LayoutIsCorrect(fixedWidth), "固定宽度没有被识别");
        });

        Test("R：集成弹幕面板季、集、首播年月日都有中英文列名", () =>
        {
            var root = FindRoot();
            AssertHeader(root, "zh-Hans", "DanmakuPanel_SeasonBox.Header", "季数");
            AssertHeader(root, "en-US", "DanmakuPanel_SeasonBox.Header", "Season");
            AssertHeader(root, "zh-Hans", "DanmakuPanel_CustomEpisodeBox.Header", "集数");
            AssertHeader(root, "en-US", "DanmakuPanel_CustomEpisodeBox.Header", "Episode");
            AssertHeader(root, "zh-Hans", "DanmakuPanel_DateYearBox.Header", "首播年");
            AssertHeader(root, "en-US", "DanmakuPanel_DateYearBox.Header", "Air year");
            AssertHeader(root, "zh-Hans", "DanmakuPanel_DateMonthBox.Header", "月");
            AssertHeader(root, "en-US", "DanmakuPanel_DateMonthBox.Header", "Month");
            AssertHeader(root, "zh-Hans", "DanmakuPanel_DateDayBox.Header", "日");
            AssertHeader(root, "en-US", "DanmakuPanel_DateDayBox.Header", "Day");
        });
    }

    private static bool LayoutIsCorrect(XElement grid)
    {
        var columns = grid.Elements().Single(element => element.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements().Select(element => (string?)element.Attribute("Width")).ToList();
        // 三个日期格等分剩余宽度，自动填充按钮按内容宽。
        if (columns.Count != 4 || columns[0] != "*" || columns[1] != "*" || columns[2] != "*"
            || columns[3] != "Auto") return false;
        var boxes = grid.Elements().Where(element => element.Name.LocalName == "TextBox").ToList();
        if (boxes.Count != 5) return false;
        var season = boxes[0];
        var episode = boxes[1];
        var year = boxes[2];
        var month = boxes[3];
        var day = boxes[4];
        if (Name(season) != "SeasonBox" || Name(episode) != "CustomEpisodeBox"
            || Name(year) != "DateYearBox" || Name(month) != "DateMonthBox" || Name(day) != "DateDayBox") return false;
        if (boxes.Any(box => string.IsNullOrWhiteSpace((string?)box.Attribute("Header")))) return false;
        // 两列等分、季集框都拉伸：固定宽度在拉伸格里会居中，季集之间留一大段空档，大小也不一致。
        if ((string?)season.Attribute("Grid.Row") is not null
            || (string?)episode.Attribute("Grid.Row") is not null
            || (string?)episode.Attribute("Grid.Column") != "1"
            || season.Attribute("Width") is not null || season.Attribute("HorizontalAlignment") is not null
            || episode.Attribute("Width") is not null || episode.Attribute("HorizontalAlignment") is not null) return false;
        // 日期三格在下一行，年、月、日依次排开。
        if ((string?)year.Attribute("Grid.Row") != "1" || (string?)year.Attribute("Grid.Column") is not null) return false;
        if ((string?)month.Attribute("Grid.Row") != "1" || (string?)month.Attribute("Grid.Column") != "1") return false;
        if ((string?)day.Attribute("Grid.Row") != "1" || (string?)day.Attribute("Grid.Column") != "2") return false;
        var autoFill = grid.Elements().SingleOrDefault(element => Name(element) == "AutoFillDateButton");
        if (autoFill is null || (string?)autoFill.Attribute("Grid.Row") != "1"
            || (string?)autoFill.Attribute("Grid.Column") != "3") return false;
        var hint = grid.Elements().SingleOrDefault(element => Name(element) == "DateHint");
        return hint is not null && (string?)hint.Attribute("Grid.Row") == "2"
            && (string?)hint.Attribute("Grid.ColumnSpan") == "4";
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
