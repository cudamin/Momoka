using System.Text.Json;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 同一发布跨站点归组：卡片只留一条代表，其余进入「更多来源」弹窗（网页端 TorrentCard 的 more）。
/// 这里执行真实浏览器视图模型并核对本树模板；弹窗的像素、焦点与真实下载确认由 Shell 探针覆盖。
/// </summary>
internal static class ResourceGroupingCardTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register(string sourceRoot)
    {
        Test("R-036 同发布跨站点折成一张卡，其余来源进入更多来源且仍可下载", () =>
        {
            var browser = Browser(out var a, out var b, out var c);
            Assert.Equal(2, browser.Rows.Count);
            var card = browser.Rows[0];
            Assert.True(ReferenceEquals(card, a), "卡片代表不是排序最前的那一条");
            Assert.Equal(1, card.More.Count);
            Assert.True(ReferenceEquals(card.More[0], b));
            Assert.Equal("Visible", Read(card, "MoreVisibility")?.ToString());
            Assert.Equal("更多来源 (1)", card.MoreLabel);
            Assert.Equal("3 个资源", browser.CountText, "资源计数不能只数卡片");
            Assert.Equal(3, browser.VisibleRows.Count);
            Assert.True(browser.ContainsVisibleRow(b), "组内其它站点不在可下载范围里");
            Assert.True(browser.ContainsVisibleRow(c));
            Assert.Equal("Collapsed", Read(c, "MoreVisibility")?.ToString(), "没有同发布的卡片不该出现折叠栏");
            Assert.Equal(2, browser.Groups.Count);
        });
        Test("R-036 站点筛选后成员变化会重算更多来源，旧成员立即失效", () =>
        {
            var browser = Browser(out var a, out var b, out _);
            Choice(browser.SiteFacet, "站点乙").Selected = true;
            Assert.Equal("1 / 3 个资源", browser.CountText);
            Assert.Equal(1, browser.Rows.Count);
            Assert.True(ReferenceEquals(browser.Rows[0], b), "只剩 B 时卡片代表应切到 B");
            Assert.Equal(0, b.More.Count);
            Assert.Equal("Collapsed", Read(b, "MoreVisibility")?.ToString());
            Assert.False(browser.ContainsVisibleRow(a), "被筛掉的旧代表仍能下载");
            Assert.True(browser.ContainsVisibleRow(b));

            browser.ResetCommand.Execute(null);
            Assert.Equal(2, browser.Rows.Count);
            Assert.True(ReferenceEquals(browser.Rows[0], a));
            Assert.True(ReferenceEquals(a.More[0], b));
            Assert.True(browser.ContainsVisibleRow(a) && browser.ContainsVisibleRow(b));
        });
        Test("R-036 更多来源标签与说明随界面语言切换", () =>
        {
            var previous = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                var browser = Browser(out var a, out _, out _);
                Assert.Equal("More sources (1)", a.MoreLabel);
                Assert.True(a.MoreAutomationName.Contains("1", StringComparison.Ordinal));
                Assert.True(a.MoreHint.Contains("download", StringComparison.OrdinalIgnoreCase));
            }
            finally { UiText.Language = previous; }
        });
        Test("R-036 卡片折叠栏与“其他来源”弹窗接真实行", () =>
        {
            var browser = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var more = Named(browser, "MoreSources");
            Assert.Equal("Button", more.Name.LocalName);
            Assert.Equal("OnMoreSources", more.Attribute("Click")?.Value);
            Assert.Equal("{x:Bind MoreVisibility, Mode=OneWay}", more.Attribute("Visibility")?.Value);
            Assert.Equal("{x:Bind MoreAutomationName, Mode=OneWay}", more.Attribute("AutomationProperties.Name")?.Value);
            Assert.Equal("{x:Bind MoreHint}", more.Attribute("ToolTipService.ToolTip")?.Value);
            Assert.True(more.Descendants().Any(node => node.Name.LocalName == "TextBlock"
                && node.Attribute("Text")?.Value == "{x:Bind MoreLabel, Mode=OneWay}"), "折叠栏没有显示来源数量");
            var footer = more.Ancestors().First(node => node.Name.LocalName == "Grid" && node.Attribute("Grid.Row")?.Value == "1");
            Assert.True(footer.Descendants().Any(node => node.Attribute("Text")?.Value == "{x:Bind SizeText}"), "底栏体积被折叠栏挤掉");
            Assert.NotNull(footer.Descendants().SingleOrDefault(node => node.Attribute(X + "Name")?.Value == "OpenTorrentPage"));

            var dialog = Load(sourceRoot, "MoviePilotMoreSourcesDialog.xaml");
            Assert.Equal("ContentDialog", dialog.Root!.Name.LocalName);
            Assert.Equal("其他来源", dialog.Root.Attribute("Title")?.Value);
            Assert.Equal("关闭", dialog.Root.Attribute("CloseButtonText")?.Value);
            var list = Named(dialog, "SourceList");
            Assert.Equal("ListView", list.Name.LocalName);
            Assert.Equal("True", list.Attribute("IsItemClickEnabled")?.Value);
            Assert.Equal("OnSourceClick", list.Attribute("ItemClick")?.Value);
            Assert.Equal("{x:Bind Rows}", list.Attribute("ItemsSource")?.Value);
            Assert.True(list.Descendants().Any(node => node.Name.LocalName == "MoviePilotSiteIcon"
                && node.Attribute("Row")?.Value == "{x:Bind}"), "其他来源没有使用站点图标");
            Assert.True(list.Descendants().Any(node => node.Attribute("AutomationProperties.HelpText")?.Value == "{x:Bind SourceHint, Mode=OneWay}"),
                "来源行没有把可点/不可点说明交给读屏");
            Assert.True(list.Descendants().Any(node => node.Attribute("Command")?.Value == "{x:Bind OpenDetailsCommand}"
                && node.Attribute(X + "Name")?.Value == "OpenSourcePage"), "来源行缺少站点网页方钮");
            Assert.True(list.Descendants().Any(node => node.Attribute("Text")?.Value == "{x:Bind SourceStatusText, Mode=OneWay}"),
                "来源行缺少身份或下载状态说明");
            Assert.Equal("Style", XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Theme/Styles.xaml"))
                .Descendants().Single(node => node.Attribute("TargetType")?.Value == "local:MoviePilotMoreSourcesDialog").Name.LocalName);
        });
    }

    private static MoviePilotResourceBrowserViewModel Browser(out MoviePilotResourceRow a,
        out MoviePilotResourceRow b, out MoviePilotResourceRow c)
    {
        var browser = new MoviePilotResourceBrowserViewModel();
        a = Row("同一发布.S01E01.1080p", "站点甲");
        b = Row("同一发布.S01E01.1080p", "站点乙");
        c = Row("不同发布.S01E02.1080p", "站点丙");
        browser.SetResults([a, b, c]);
        return browser;
    }

    private static MoviePilotResourceRow Row(string title, string site) => new(new MoviePilotResource
    {
        Title = title,
        SiteName = site,
        Size = 2147483648,
        Seeders = 12,
        Seasons = [1],
        Episodes = [1],
        TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous fixture" })
    }, _ => Task.CompletedTask);

    private static XDocument Load(string sourceRoot, string file) =>
        XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Views", file));

    private static XElement Named(XContainer xml, string name) =>
        xml.Descendants().Single(node => node.Attribute(X + "Name")?.Value == name);

    private static MoviePilotResourceChoice Choice(MoviePilotResourceFacet facet, string value) =>
        facet.Choices.Single(choice => choice.Value == value);

    private static object? Read(object row, string property) => row.GetType().GetProperty(property)?.GetValue(row);
}
