using System.Globalization;
using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

// Page geometry contracts. These check ownership and the right edge; actual pixels remain runtime acceptance.
internal static class PageScrollChromeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        Test("页面网格：详情封面、选项、进度与播放器按钮保留各自的伸缩空间", () =>
        {
            var detail = Page("DetailPage.xaml");
            Tracks(TemplateGrid(detail, "emby:InfoRow"), columns: "72,*,*");
            Tracks(Named(detail, "HeroContent"), columns: "Auto,*,Auto", rows: "Auto,Auto,Auto");
            Tracks(Named(detail, "BodyRegion"), rows: "Auto,*");
            Tracks(Named(detail, "StickyHeaderContent"), columns: "Auto,*,Auto");
            foreach (var picker in new[] { "ColumnSourcePicker", "ColumnAudioPicker", "ColumnSubtitlePicker" })
                Tracks(Named(detail, picker).Parent!, columns: "Auto,*");
            foreach (var id in new[] { "WideResumeProgress", "CompactResumeProgress" })
                Assert.False(detail.Descendants().Any(e => e.Attribute("AutomationProperties.AutomationId")?.Value == id));
            foreach (var name in new[] { "ColumnPlayButton", "StickyPlayButton" })
                Assert.True(Named(detail, name).Descendants().Any(e =>
                    e.Attribute("Text")?.Value == "{x:Bind ViewModel.PlayText, Mode=OneWay}"));
            var busy = detail.Descendants(detail.Root!.Name.Namespace + "ProgressBar").Single();
            Assert.Equal("{StaticResource EgActivityBarStyle}", busy.Attribute("Style")?.Value);
            Assert.Equal("{x:Bind ViewModel.BusyVisibility, Mode=OneWay}", busy.Attribute("Visibility")?.Value);
            Assert.Equal("True", busy.Attribute("IsIndeterminate")?.Value);
            Tracks(TemplateGrid(Page("PersonPage.xaml"), "emby:PersonCreditRow"), columns: "48,*,Auto");

            var player = Page("PlayerPage.xaml");
            Tracks(Named(player, "PlayerTitle").Parent!, columns: "Auto,*,Auto");
            Tracks(Named(player, "TransportRow"), columns: "Auto,*,Auto,*,Auto");
            Assert.Equal("2", Named(player, "TransportMiddle").Attribute("Grid.Column")?.Value);
            Assert.Equal("4", Named(player, "TransportRight").Attribute("Grid.Column")?.Value);
        });
        Test("页面网格：卡片固定行列使用原生属性且保留动态进度列", () =>
        {
            var preview = Page("CardPreview.xaml");
            Tracks(Named(preview, "ContentRoot"), rows: "Auto,*,Auto");
            Tracks(Named(preview, "FactsBlock"), columns: "Auto,Auto,*");
            foreach (var name in new[] { "ResumeBlock", "SubscriptionProgressRow", "SubscriptionUserRow", "SubscriptionUpdatedRow" })
            {
                var grid = name == "ResumeBlock"
                    ? Named(preview, name).Descendants().Single(node => node.Name.LocalName == "Grid")
                    : Named(preview, name);
                Tracks(grid, columns: "Auto,*");
            }

            var poster = Page("PosterCard.xaml");
            Tracks(Named(poster, "Root"), rows: "Auto,Auto");
            // 主树按需创建专用图层（x:Name + x:Load），不再挂表面可见性绑定；按图层名核对原生行列声明。
            Tracks(Named(poster, "FolderTiles"), columns: "*,*", rows: "*,*");
            Tracks(Named(poster, "LibraryTiles"), columns: "*,*,*");

            var row = Page("EpisodeRow.xaml");
            Tracks(Named(row, "Root"), columns: "10,Auto,*,Auto");
            Tracks(row.Descendants().Single(node => (node.Attribute("Visibility")?.Value ?? "")
                .Contains("ProgressVisibility", StringComparison.Ordinal)),
                columns: "{x:Bind Card.ProgressDone, Mode=OneWay},{x:Bind Card.ProgressLeft, Mode=OneWay}");
        });
        Test("页面网格：媒体库与设置保留表头、滚动区和操作列", () =>
        {
            var library = Page("LibraryPage.xaml");
            Tracks(Named(library, "PageRoot"), rows: "Auto,Auto,*");
            Tracks(Named(library, "HeaderGrid"), rows: "Auto,Auto,Auto");
            Tracks(Named(library, "HeaderLayout"), columns: "*,Auto", rows: "Auto,Auto,Auto,Auto");
            RequireSearchRows(library);
            Tracks(Named(library, "TableCanvas"), rows: "Auto,*");
            Tracks(TemplateGrid(library, "vm:FavoriteAccountEntry"), columns: "18,*");
            Tracks(TemplateGrid(library, "vm:SortEntry"), columns: "18,*,Auto");
            Tracks(TemplateGrid(library, "vm:FnNasFilterRow"), columns: "96,*");
            Tracks(Named(Page("ShelfHead.xaml"), "Root"), columns: "*,Auto", rows: "Auto,Auto");

            var filter = Page("FilterPanel.xaml");
            Tracks(TemplateGrid(filter, "vm:FilterSwitchRow"), columns: "*,Auto");
            Tracks(TemplateGrid(filter, "vm:FilterValuesRow"), columns: "*,Auto");
            Tracks(Named(filter, "FilterValuesSurface"), rows: "*,Auto");
            var panel = Page("LibrarySettingsPanel.xaml");
            Tracks(Named(panel, "GroupSwitch").Parent!, columns: "*,Auto");
            foreach (var (view, prefix) in new[] { (filter, "Filter"), (panel, "Settings") })
                Tracks(Named(view, prefix + "CloseButton").Parent!, columns: "Auto,*");
            // 筛选面板多了固定底栏（第 3 行），滚动区仍占中间那行星号高度；设置面板保持两行。
            Tracks(Named(filter, "FilterScroll").Parent!, rows: "Auto,*,Auto");
            Tracks(Named(panel, "SettingsScroll").Parent!, rows: "Auto,*");

            Tracks(Named(Page("ServersPage.xaml"), "AccountList").Parent!, columns: "Auto,*");
            var settings = Page("SettingsPage.xaml");
            Tracks(Named(settings, "CardOrderRoot"), columns: "Auto,*,Auto,Auto,Auto");
            Tracks(Named(settings, "PriorityRuleRoot"), columns: "18,24,*,Auto,Auto");
            Assert.Equal("3", Named(settings, "PriorityRuleState").Attribute("Grid.Column")?.Value);
        });
        Test("页面网格：来源挤入编辑行或多留一行时应失败", () =>
        {
            var library = Page("LibraryPage.xaml");
            Named(library, "SourceTabs").SetAttributeValue("Grid.Row", "0");
            Assert.Throws<AssertionException>(() => RequireSearchRows(library));
            library = Page("LibraryPage.xaml");
            Named(library, "SearchForm").SetAttributeValue("RowDefinitions", "Auto,Auto,Auto");
            Assert.Throws<AssertionException>(() => RequireSearchRows(library));
        });
        Test("页面滚动条：所有主滚动视口贴右沿，内容留白放在内部", () =>
        {
            foreach (var (file, owner) in new[]
            {
                ("HomePage.xaml", "Scroller"), ("DetailPage.xaml", "Body"),
                ("PersonPage.xaml", "Body"), ("LibraryPage.xaml", "TableScroll"),
                ("LibraryPage.xaml", "SearchGroupsScroll"), ("LibraryPage.xaml", "RecommendedScroll"),
                ("LibraryPage.xaml", "FavoritesScroll"), ("LibraryPage.xaml", "UpcomingScroll"),
                ("LibraryPage.xaml", "RecentSearchList"),
                ("MusicLibraryPage.xaml", "MusicRows"), ("MusicLibraryPage.xaml", "MusicWall"),
                ("MoviePilotCalendarPage.xaml", "CalendarScroll"), ("MoviePilotSubscriptionPage.xaml", "DetailScroll"),
                ("MoviePilotSubscriptionPage.xaml", "DetailErrorState"), ("SettingsPage.xaml", "SettingsScroll"),
                ("FnNasLibrariesPage.xaml", "FnNasLibrariesList"), ("FnNasLibrariesPage.xaml", "FnNasLibraryEditorScroll"),
                ("FnNasUsersPage.xaml", "FnNasUsersList"), ("FnNasUsersPage.xaml", "FnNasUserEditorScroll"),
                ("FnNasSettingsPage.xaml", "FnNasSettingsScroll"), ("FnNasTasksPage.xaml", "FnNasTasksScroll")
            })
            {
                var node = Named(Page(file), owner);
                RequireRightEdge(node, file + ":" + owner);
                if (node.Name.LocalName is "ScrollView" or "ScrollViewer")
                    Assert.Equal(0d, Right(node.Attribute("Padding")?.Value), file + ":" + owner + " 在视口外裁掉了背景");
            }
            foreach (var file in new[] { "FnNasPasswordPage.xaml", "FnNasPreferencesPage.xaml", "NotificationsPage.xaml", "ServersPage.xaml", "MoviePilotSubscriptionsPage.xaml" })
            {
                var scroll = Page(file).Descendants().Single(node => node.Name.LocalName is "ScrollView" or "ScrollViewer");
                RequireRightEdge(scroll, file);
                Assert.Equal(0d, Right(scroll.Attribute("Padding")?.Value), file + " 把背景裁切放在了外层");
                Assert.True(Right(scroll.Elements().Single().Attribute("Padding")?.Value) >= 20, file + " 未留内容安全带");
            }
        });
        Test("页面滚动条：原生形状和边距统一，拒绝局部模板与资源覆盖", () =>
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "src", "Momoka.Shell", "Views"), "*.xaml"))
            {
                var doc = XDocument.Load(file);
                Assert.False(doc.Descendants().Any(node => node.Name.LocalName == "Style" && node.Attribute("TargetType")?.Value == "ScrollBar"), file);
                Assert.False(doc.Descendants().Any(node => node.Attribute(Xaml + "Key")?.Value is "ScrollViewerScrollBarMargin" or "ScrollViewScrollBarsMargin"), file);
            }
            var styles = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            Assert.False(styles.Contains("EgNarrowScrollBarStyle", StringComparison.Ordinal));
            var home = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "HomePage.xaml.cs"));
            Assert.False(home.Contains("PlaceScrollBar", StringComparison.Ordinal));
        });
        Test("页面滚动条：背景铺满与详情正文对称留白保留", () =>
        {
            var detail = Page("DetailPage.xaml");
            Assert.Equal("10,0,10,0", Named(detail, "BodySheet").Attribute("Margin")?.Value);
            Assert.True(Named(detail, "BodyPaper").Attribute("Margin") is null);
            Assert.Equal("0", Named(Page("SettingsPage.xaml"), "HostedFrame").Attribute("Margin")?.Value);
            Assert.Equal("35,16,35,28", Named(Page("HomePage.xaml"), "Overlay").Attribute("Padding")?.Value);
            foreach (var (file, name) in new[]
            {
                ("LibraryPage.xaml", "CardWall"),
                ("LibraryPage.xaml", "RecommendedRows"), ("LibraryPage.xaml", "FavoritesGroups"),
                ("LibraryPage.xaml", "UpcomingGroups"),
                ("MusicLibraryPage.xaml", "MusicRows"), ("MusicLibraryPage.xaml", "MusicWall"),
                ("MoviePilotCalendarPage.xaml", "MonthGrid"), ("SettingsPage.xaml", "SettingsCardsContent")
            })
            {
                var node = Named(Page(file), name);
                Assert.Equal(20d, Math.Max(Right(node.Attribute("Padding")?.Value), Right(node.Attribute("Margin")?.Value)), file + ":" + name);
            }
        });
        Test("页面滚动条：横向拥有者、虚拟化和媒体库实际内容宽度保留", () =>
        {
            var library = Page("LibraryPage.xaml");
            Assert.Equal("Disabled", Named(library, "TableScroll").Attribute("VerticalScrollMode")?.Value);
            Assert.Equal("ItemsView", Named(library, "CardWall").Name.LocalName);
            Assert.True(Named(library, "RecentSearchSection").Attribute("MaxWidth") is null);
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var source = File.ReadAllText(Path.Combine(views, "LibraryPage.xaml.cs"))
                + "\n" + File.ReadAllText(Path.Combine(views, "LibraryPage.Header.cs"));
            Assert.Contains("-PageRoot.Margin.Right", source);
            Assert.Contains("TableScroll.ActualWidth - CardWall.Padding.Right", source);
            Assert.Contains("UpcomingScroll.ActualWidth - UpcomingGroups.Margin.Right", source);
            Assert.Contains("FavoritesScroll.ActualWidth - FavoritesGroups.Margin.Right", source);
            Assert.Contains("SearchGroupsScroll.ActualWidth - ((StackPanel)SearchGroupsScroll.Content).Padding.Right", source);
            // 字母条照网页端浮在右缘（2026-12-10 用户令「不要压在封面上，给它留空位」；2026-12-24 用户令「选择栏
            // 两边空档收窄对齐」）：右空档 10 = 栏外边距 8 + 栏杆自带的 2，不再跟随页面右边距；栏显示时让位
            // 落在卡片墙右内边距 48（LibraryPage.AlphaReserve = 左空档 10 + 栏宽 28 + 右空档 10），滚动条仍在最右边。
            Assert.Equal(8d, Right(Named(library, "Alpha").Attribute("Margin")?.Value));
            Assert.Equal(20d, Right(Named(library, "CardWall").Attribute("Padding")?.Value));
            Assert.Contains("TableScroll.HorizontalScrollMode = table ? ScrollMode.Enabled : ScrollMode.Disabled", source);
            Assert.Equal("Hidden", Named(Page("ShelfStrip.xaml"), "Scroller").Attribute("VerticalScrollBarVisibility")?.Value);
        });
        Test("页面滚动条：几何检查会拒绝额外右移和外层裁切回归", () =>
        {
            var home = Page("HomePage.xaml");
            Named(home, "Scroller").SetAttributeValue("Margin", "0,0,20,0");
            Assert.Throws<AssertionException>(() => RequireRightEdge(Named(home, "Scroller"), "broken"));
        });
    }

    private static void RequireSearchRows(XDocument library)
    {
        var form = Named(library, "SearchForm");
        var entry = Named(library, "SearchEntry");
        var tabs = Named(library, "SourceTabs");
        Tracks(form, rows: "Auto,Auto");
        Assert.Equal("0", form.Attribute("RowSpacing")?.Value ?? "0");
        Assert.Equal(form, entry.Parent);
        Assert.Equal("0", entry.Attribute("Grid.Row")?.Value ?? "0");
        Assert.Equal(entry, Named(library, "SearchInput").Parent);
        Assert.Equal("SearchSourceTabs", tabs.Name.LocalName);
        Assert.Equal(form, tabs.Parent);
        Assert.Equal("1", tabs.Attribute("Grid.Row")?.Value);
    }

    private static XElement TemplateGrid(XDocument page, string type) => page.Descendants()
        .Single(e => e.Attribute(Xaml + "DataType")?.Value == type).Descendants()
        .Single(e => e.Name.LocalName == "Grid" && e.Elements().Any(child => child.Attribute("Grid.Column") is not null));

    private static void Tracks(XElement grid, string? columns = null, string? rows = null)
    {
        Assert.Equal("Grid", grid.Name.LocalName);
        if (columns is not null) Assert.Equal(columns, Sizes("ColumnDefinitions", "Width"));
        if (rows is not null) Assert.Equal(rows, Sizes("RowDefinitions", "Height"));

        string Sizes(string property, string dimension) => grid.Attribute(property)?.Value
            ?? string.Join(",", grid.Element(grid.Name.Namespace + ("Grid." + property))!.Elements()
                .Select(item => item.Attribute(dimension)!.Value));
    }

    private static void RequireRightEdge(XElement owner, string label)
    {
        var inset = Right(owner.Attribute("Margin")?.Value);
        foreach (var parent in owner.Ancestors())
        {
            inset += Right(parent.Attribute("Margin")?.Value) + Right(parent.Attribute("Padding")?.Value);
            if (parent.Name.LocalName == "Page") break;
        }
        Assert.True(Math.Abs(inset) <= 0.01, label + " 距页面右沿 " + inset.ToString(CultureInfo.InvariantCulture));
    }

    private static double Right(string? value)
    {
        if (value is null) return 0;
        if (value == "{StaticResource EgPageMargin}") return 32;
        if (value == "{StaticResource EgSettingsSubpageMargin}") return 32;
        if (value == "{StaticResource EgScrollBarLane}") return 20;
        if (value.StartsWith('{')) return 0; // VM-owned detail decoration does not position the viewport.
        var parts = value.Split(',').Select(part => double.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        return parts.Length switch { 1 => parts[0], 2 => parts[0], 4 => parts[2], _ => throw new InvalidOperationException(value) };
    }

    private static XDocument Page(string file) => XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", file));
    private static XElement Named(XDocument doc, string name) => doc.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == name);
    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("当前工作树缺失");
    }
}
