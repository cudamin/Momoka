using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ResourceFacetStateTests
{
    [ModuleInitializer]
    internal static void Register()
    {
        Test("资源筛选联动：候选忽略自身维度、服从其余维度并沿用结果顺序", () =>
        {
            var browser = Browser();
            Assert.Equal("Z,A,B", Values(browser.SiteFacet));
            Choice(browser.PromotionFacet, "FREE").Selected = true;
            Assert.Equal("Z,B", Values(browser.SiteFacet));
            Assert.Equal("FREE,NORMAL", Values(browser.PromotionFacet));
            Choice(browser.SiteFacet, "Z").Selected = true;
            Assert.Equal("Netflix", Values(browser.WebSourceFacet));
            Assert.Equal(Visibility.Visible, browser.WebSourceFacet.Visibility, "仅一个候选也显示标签");
            Assert.Equal("FREE,NORMAL", Values(browser.PromotionFacet), "忽略本维时仍可切换促销");
        });
        Test("资源筛选联动：矛盾组合保留已选值且清除一维恢复其它候选", () =>
        {
            var browser = Browser();
            Choice(browser.SiteFacet, "Z").Selected = true;
            Choice(browser.SiteFacet, "A").Selected = true;
            Choice(browser.WebSourceFacet, "Disney+").Selected = true;
            Choice(browser.SiteFacet, "A").Selected = false;
            Assert.Equal(0, browser.Rows.Count);
            Assert.Equal("Netflix,Disney+", Values(browser.WebSourceFacet));
            Assert.Equal("Disney+", string.Join(',', browser.WebSourceFacet.Selected));
            Assert.Equal("A,Z", Values(browser.SiteFacet));
            browser.SiteFacet.ClearCommand.Execute(null);
            Assert.Equal("second", string.Join(',', browser.Rows.Select(row => row.Title)));
            Assert.Equal("Disney+", string.Join(',', browser.WebSourceFacet.Selected));
        });
        Test("资源筛选联动：无候选维度收起且筛选后清除保留行与选择集合身份", () =>
        {
            var browser = Browser();
            var choices = browser.SubtitleFacet.Choices;
            var first = browser.Rows[0];
            Choice(browser.SiteFacet, "A").Selected = true;
            Assert.Equal(Visibility.Collapsed, browser.SubtitleFacet.Visibility);
            Assert.False(browser.DialogFacets.Contains(browser.SubtitleFacet));
            browser.SiteFacet.ClearCommand.Execute(null);
            Choice(browser.SiteFacet, "Z").Selected = true;
            Choice(browser.SiteFacet, "A").Selected = true;
            Choice(browser.SubtitleFacet, "中字").Selected = true;
            Choice(browser.SiteFacet, "Z").Selected = false;
            Assert.Equal(Visibility.Visible, browser.SubtitleFacet.Visibility);
            Assert.True(browser.DialogFacets.Contains(browser.SubtitleFacet));
            Assert.Equal("中字", Values(browser.SubtitleFacet));
            browser.ResetCommand.Execute(null);
            Assert.True(ReferenceEquals(choices, browser.SubtitleFacet.Choices));
            Assert.True(browser.Rows.Contains(first));
            Assert.Equal("中字,特效", Values(browser.SubtitleFacet));
        });
        Test("资源筛选联动：季候选保持整季优先和季集降序", () =>
        {
            var browser = Browser();
            Assert.Equal("S02,S01,S02E03,S01E02", Values(browser.SeasonFacet));
            Choice(browser.SiteFacet, "Z").Selected = true;
            Assert.Equal("S01,S01E02", Values(browser.SeasonFacet));
        });
        Test("资源筛选联动：续页保留单集选择，仅缺少季集原文时按季号匹配", () =>
        {
            var browser = new MoviePilotResourceBrowserViewModel();
            var episode = Resource("episode", "A", "Netflix", "FREE", "S01E05", []) with { Seasons = [1] };
            browser.SetResults([Row(episode)]);
            var selected = Choice(browser.SeasonFacet, "S01E05");
            selected.Selected = true;

            browser.AppendResults([
                Row(episode with { Title = "legacy", SiteName = "B", SeasonEpisode = null }),
                Row(episode with { Title = "whole", SiteName = "C", SeasonEpisode = "S01" }),
                Row(episode with { Title = "other", SiteName = "D", SeasonEpisode = "S02", Seasons = [2] })
            ]);

            Assert.True(ReferenceEquals(selected, Choice(browser.SeasonFacet, "S01E05")) && selected.Selected);
            Assert.Equal("S02,S01,S01E05", Values(browser.SeasonFacet));
            Assert.Equal("A,B", Values(browser.SiteFacet));
            Assert.Equal("episode,legacy", string.Join(',', browser.Rows.Select(row => row.Title)));
            Choice(browser.SeasonFacet, "S01").Selected = true;
            selected.Selected = false;
            Assert.Equal("B,C", Values(browser.SiteFacet));
            Assert.Equal("legacy,whole", string.Join(',', browser.Rows.Select(row => row.Title)));
        });
        Test("资源筛选联动：只差一项的资源补充该项候选，差两项的资源不补充候选", () =>
        {
            var browser = new MoviePilotResourceBrowserViewModel();
            var match = Resource("match", "A", "Netflix", "FREE", "S01", []) with
            {
                VideoCodec = "H265",
                Edition = "WEB-DL",
                Resolution = "1080p",
                ReleaseGroup = "G1"
            };
            browser.SetResults([
                Row(match),
                Row(match with { Title = "one", Resolution = "2160p" }),
                Row(match with { Title = "two", VideoCodec = "H264", ReleaseGroup = "G2", WebSource = "Disney+" })
            ]);
            Choice(browser.SiteFacet, "A").Selected = true;
            Choice(browser.VideoFacet, "H265").Selected = true;
            Choice(browser.EditionFacet, "WEB-DL").Selected = true;
            Choice(browser.ResolutionFacet, "1080p").Selected = true;
            Choice(browser.GroupFacet, "G1").Selected = true;

            Assert.Equal("match", browser.Rows.Single().Title);
            Assert.Equal("1080p,2160p", Values(browser.ResolutionFacet));
            Assert.Equal("H265", Values(browser.VideoFacet));
            Assert.Equal("G1", Values(browser.GroupFacet));
            Assert.Equal("Netflix", Values(browser.WebSourceFacet));
        });
        Test("资源筛选联动：本地关键词和做种等附加条件不改网页九维候选", () =>
        {
            var browser = Browser();
            browser.Text = "unmatched";
            browser.SeededOnly = true;
            browser.ExcludeHitAndRun = true;
            browser.DateIndex = 1;
            Assert.Equal(0, browser.Rows.Count);
            Assert.Equal("Z,A,B", Values(browser.SiteFacet));
            Assert.Equal("Netflix,Disney+,Amazon", Values(browser.WebSourceFacet));
            Assert.Equal("中字,特效", Values(browser.SubtitleFacet));
        });
        Test("资源筛选快照：九维及附加标量在重建后完整恢复且不发变更通知", () =>
        {
            var browser = Browser();
            var filter = new MoviePilotResourceFilter
            {
                Text = "anonymous",
                Sites = ["missing site"],
                SeasonEpisodes = ["S09E03"],
                Seasons = [9],
                WebSources = ["missing source"],
                Subtitles = ["中字"],
                Promotions = ["FREE"],
                VideoCodecs = ["H265"],
                Editions = ["WEB-DL"],
                Resolutions = ["2160p"],
                ReleaseGroups = ["GROUP"],
                Label = "附加标签",
                Season = 9,
                Episode = 3,
                Sort = MoviePilotResourceSort.Size,
                SortDescending = false,
                PublishedWithinDays = 30,
                SeededOnly = true,
                ExcludeHitAndRun = true
            };
            var changes = 0;
            browser.FilterChanged += () => changes++;
            browser.RestoreFilter(filter);
            var restored = browser.CaptureFilter();
            Assert.Equal(0, changes, "重建恢复不能把中间默认状态写回缓存");
            Assert.Equal(0, browser.Rows.Count);
            Assert.Equal("anonymous", restored.Text);
            Assert.Equal("附加标签", restored.Label);
            Assert.Equal(9, restored.Season);
            Assert.Equal(3, restored.Episode);
            Assert.Equal(MoviePilotResourceSort.Size, restored.Sort);
            Assert.False(restored.SortDescending);
            Assert.Equal(30, restored.PublishedWithinDays);
            Assert.True(restored.SeededOnly && restored.ExcludeHitAndRun);
            Assert.Equal("missing site,S09E03,missing source,中字,FREE,H265,WEB-DL,2160p,GROUP",
                string.Join(',', browser.Facets.SelectMany(facet => facet.Selected)));
            Assert.True(browser.Episodes.Contains("E03"), "元数据缺失也保留已选集号");
            browser.ResetCommand.Execute(null);
            Assert.Equal(1, changes);
            Assert.Equal(4, browser.Rows.Count);
            Assert.Equal(MoviePilotResourceSort.Size, browser.CaptureFilter().Sort);
        });
        Test("资源筛选快照：结果刷新和推荐切换不通知，用户最终选择每次只通知一次", () =>
        {
            var browser = Browser();
            var changes = 0;
            browser.FilterChanged += () => changes++;
            browser.SetResults(browser.Rows.ToArray(), 3);
            browser.AppendResults([]);
            browser.RestoreFilter(null);
            browser.ClearRecommendations();
            Assert.Equal(0, changes);
            Choice(browser.SiteFacet, "Z").Selected = true;
            Assert.Equal(1, changes);
            browser.SiteFacet.SelectAllCommand.Execute(null);
            Assert.Equal(2, changes);
            browser.SiteFacet.SelectAllCommand.Execute(null);
            Assert.Equal(2, changes, "重复全选无最终状态变化");
            browser.SortIndex = (int)MoviePilotResourceSort.Size;
            Assert.Equal(3, changes, "排序改变即使结果顺序相同也需要保存");
        });
        Test("资源筛选快照：捕获与恢复不共享多选数组", () =>
        {
            var browser = Browser();
            Choice(browser.SiteFacet, "Z").Selected = true;
            var captured = browser.CaptureFilter();
            browser.SiteFacet.ClearCommand.Execute(null);
            Assert.Equal("Z", string.Join(',', captured.Sites));
            var supplied = new[] { "Z" };
            browser.RestoreFilter(captured with { Sites = supplied });
            supplied[0] = "A";
            Assert.Equal("Z", string.Join(',', browser.CaptureFilter().Sites));
        });
    }

    private static MoviePilotResourceBrowserViewModel Browser()
    {
        var browser = new MoviePilotResourceBrowserViewModel();
        browser.SetResults(new[]
        {
            Resource("first", "Z", "Netflix", "FREE", "S01", ["中字"]),
            Resource("second", "A", "Disney+", "NORMAL", "S02E03", []),
            Resource("third", "B", "Amazon", "FREE", "S02", ["特效"]),
            Resource("fourth", "Z", "Netflix", "NORMAL", "S01E02", ["中字"])
        }.Select(Row));
        return browser;
    }

    private static MoviePilotResourceRow Row(MoviePilotResource resource) => new(resource, _ => Task.CompletedTask);

    private static MoviePilotResource Resource(string title, string site, string source, string promotion,
        string season, string[] labels) => new()
        {
            Title = title,
            SiteName = site,
            WebSource = source,
            Promotion = promotion,
            SeasonEpisode = season,
            Labels = labels,
            Size = 10,
            TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous fixture" })
        };

    private static MoviePilotResourceChoice Choice(MoviePilotResourceFacet facet, string value) =>
        facet.Choices.Single(choice => choice.Value == value);

    private static string Values(MoviePilotResourceFacet facet) => string.Join(',', facet.Choices.Select(choice => choice.Value));
}
