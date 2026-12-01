using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ResourceFilterBlackBoxTests
{
    [ModuleInitializer]
    internal static void Register()
    {
        Test("MoviePilot 资源筛选：同一筛选项多选为并集，不同筛选项组合为交集", MultipleFiltersCombineVisibleResults);
        Test("MoviePilot 资源筛选：零匹配保留筛选提示，清除后恢复全部结果", EmptyResultsCanBeCleared);
        Test("MoviePilot 资源筛选：追加一页结果时继续筛选，清除后显示所有页", AppendedResultsKeepCurrentFilter);
    }

    private static void MultipleFiltersCombineVisibleResults()
    {
        WithChinese(() =>
        {
            var browser = Browser();
            Choice(browser.SiteFacet, "A").Selected = true;
            Choice(browser.SiteFacet, "B").Selected = true;

            Assert.Equal("3 / 4 个资源", browser.CountText);
            Assert.Equal("alpha,beta,gamma", Titles(browser));

            Choice(browser.ResolutionFacet, "1080p").Selected = true;
            Assert.Equal("2 / 4 个资源", browser.CountText);
            Assert.Equal("alpha,beta", Titles(browser));
            Assert.True(browser.ActiveChoicesVisibility == Visibility.Visible);
        });
    }

    private static void EmptyResultsCanBeCleared()
    {
        WithChinese(() =>
        {
            var browser = Browser();
            Choice(browser.SiteFacet, "A").Selected = true;
            browser.Text = "no matching resource";

            Assert.Equal("0 / 4 个资源", browser.CountText);
            Assert.Equal(Visibility.Visible, browser.NoMatchesVisibility);
            Assert.Equal(1, browser.ActiveChoices.Count);

            browser.ResetCommand.Execute(null);

            Assert.Equal("4 个资源", browser.CountText);
            Assert.Equal("alpha,beta,delta,gamma", Titles(browser));
            Assert.Equal(Visibility.Collapsed, browser.NoMatchesVisibility);
            Assert.Equal(Visibility.Collapsed, browser.ActiveChoicesVisibility);
        });
    }

    private static void AppendedResultsKeepCurrentFilter()
    {
        WithChinese(() =>
        {
            var browser = Browser(includeSecondPage: false);
            Choice(browser.SiteFacet, "A").Selected = true;
            browser.AppendResults(new[]
            {
                Resource("gamma", "A", "2160p"),
                Resource("delta", "C", "1080p")
            }.Select(resource => new MoviePilotResourceRow(resource, _ => Task.CompletedTask)));

            Assert.Equal("2 / 4 个资源", browser.CountText);
            Assert.Equal("alpha,gamma", Titles(browser));

            browser.ResetCommand.Execute(null);
            Assert.Equal("4 个资源", browser.CountText);
            Assert.Equal("alpha,beta,delta,gamma", Titles(browser));
        });
    }

    private static MoviePilotResourceBrowserViewModel Browser(bool includeSecondPage = true)
    {
        var browser = new MoviePilotResourceBrowserViewModel();
        var rows = new[]
        {
            Resource("alpha", "A", "1080p"),
            Resource("beta", "B", "1080p")
        }.Select(resource => new MoviePilotResourceRow(resource, _ => Task.CompletedTask));
        if (includeSecondPage)
            rows = rows.Concat(new[]
            {
                Resource("gamma", "A", "2160p"),
                Resource("delta", "C", "1080p")
            }.Select(resource => new MoviePilotResourceRow(resource, _ => Task.CompletedTask)));
        browser.SetResults(rows);
        return browser;
    }

    private static MoviePilotResource Resource(string title, string site, string resolution) => new()
    {
        Title = title,
        SiteName = site,
        Resolution = resolution,
        Size = 10,
        TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous fixture" })
    };

    private static MoviePilotResourceChoice Choice(MoviePilotResourceFacet facet, string value) =>
        facet.Choices.Single(choice => choice.Value == value);

    private static string Titles(MoviePilotResourceBrowserViewModel browser) =>
        string.Join(',', browser.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));

    private static void WithChinese(Action test)
    {
        var previousLanguage = UiText.Language;
        try
        {
            UiText.Language = UiLanguages.Chinese;
            test();
        }
        finally { UiText.Language = previousLanguage; }
    }
}
