using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuAutoMatchOwnershipTests
{
    private static void RegisterMatchingWorkflows()
    {
        RegisterBracketedSeasons();
        foreach (var mode in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi })
            foreach (var facts in new[] { "current parent", "read parent", "read failure" })
            {
                Test($"DM-003 缺剧名的单集沿实际自动匹配贯穿父剧名：{mode}，{facts}", () => Run(async (vm, transport) =>
                {
                    vm.Settings.Danmaku.Source = mode;
                    transport.SeriesResponse = facts == "read failure" ? "invalid anonymous metadata"
                        : """{"Id":"current-series","Type":"Series","Name":"Series title","ProductionYear":2001}""";
                    transport.DandanTitleMatch = ("Series title", "Series title", 20);
                    transport.InitialCount = 0;
                    transport.AlternateCount = 2;
                    var scope = transport.Scope("fixture-media");
                    var item = MissingSeriesTitle();
                    scope.Bind(item);
                    var parent = new EmbyItem
                    {
                        Id = "current-series",
                        Name = "Series title",
                        Type = EmbyItemType.Series,
                        ProductionYear = 2001
                    };
                    if (facts == "current parent") parent.ProviderIds["Imdb"] = "tt1";
                    scope.Bind(parent);
                    vm.SwitchForFixture(item, facts == "read parent" ? null : parent);
                    await vm.MatchForFixture(item).WaitAsync(Deadline);

                    Assert.True(vm.Fetched);
                    Assert.Equal(20L, mode == DanmakuSourceMode.DandanPlay
                        ? vm.DandanEpisode?.EpisodeId : vm.CustomEpisode?.EpisodeId);
                    Assert.Equal(2, vm.Applied.Count);
                    Assert.Equal(facts == "current parent" ? 0 : 1,
                        transport.Calls.Count(call => call.Host == "fixture-media.invalid"));
                    Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/search/episodes"
                        && call.Query.Contains("anime=Series%20title", StringComparison.Ordinal)));
                    Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
                    if (mode == DanmakuSourceMode.DanmuApi)
                        Assert.Equal("Series title (2001) S01E02", transport.MatchFileName);
                    Assert.Equal("Episode title", item.Name);
                    Assert.True(string.IsNullOrEmpty(item.SeriesName), "借用父剧名不能改写共享媒体条目");
                }));
            }
        Test("DM-003 无父剧且回读失败时保持标题回退，不借无关剧名", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.SeriesResponse = "invalid anonymous metadata";
            transport.DandanTitleMatch = ("Series title", "Series title", 20);
            var item = MissingSeriesTitle();
            transport.Scope("fixture-media").Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.False(vm.Fetched);
            Assert.Equal(1, transport.Calls.Count(call => call.Query.Contains("anime=Episode%20title", StringComparison.Ordinal)));
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
            Assert.True(string.IsNullOrEmpty(item.SeriesName));
        }));
        foreach (var mode in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi })
        {
            Test($"DM-003 换片取消后父剧名搜索迟到不得加载旧候选：{mode}", () => Run(async (vm, transport) =>
            {
                vm.Settings.Danmaku.Source = mode;
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                transport.HoldSearch = () => { reached.TrySetResult(); return release.Task; };
                transport.DandanTitleMatch = ("Original work", "Original work", 20);
                var scope = transport.Scope("fixture-media");
                var item = MissingSeriesTitle();
                scope.Bind(item);
                var parent = new EmbyItem
                {
                    Id = "current-series",
                    Name = "Original work",
                    Type = EmbyItemType.Series,
                    ProviderIds = { ["Imdb"] = "tt1" }
                };
                scope.Bind(parent);
                vm.SwitchForFixture(item, parent);
                var old = vm.MatchForFixture(item);
                try
                {
                    await reached.Task.WaitAsync(Deadline);
                    vm.SwitchForFixture(Movie());
                    var status = vm.DanmakuStatus;
                    release.TrySetResult();
                    await old.WaitAsync(Deadline);
                    Assert.Equal(status, vm.DanmakuStatus);
                    Assert.False(vm.Fetched);
                    Assert.Equal(0, vm.Applied.Count);
                    Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
                    Assert.True(string.IsNullOrEmpty(item.SeriesName));
                }
                finally
                {
                    release.TrySetResult();
                    await old.WaitAsync(Deadline);
                }
            }));
        }
    }

    private static EmbyItem MissingSeriesTitle() => new()
    {
        Id = "episode",
        Name = "Episode title",
        Type = EmbyItemType.Episode,
        SeriesId = "current-series",
        ParentIndexNumber = 1,
        IndexNumber = 2
    };

    private static void RegisterBracketedSeasons()
    {
        foreach (var (open, close) in new[] { ("(", ")"), ("（", "）"), ("[", "]"), ("【", "】") })
            foreach (var marker in new[] { "Season 2", "第2季", "2nd Season", "S2" })
            {
                var title = $"Series title {open}{marker}{close} (2024) from fixture";
                Test($"DM-004 括号季号在同作品校验中保留：{open}{marker}{close}", () =>
                {
                    var item = MissingSeriesTitle();
                    item.SeriesName = "Series title";
                    item.ProductionYear = 2024;
                    var candidate = new DandanPlayEpisode(20, title, "第2集");
                    item.ParentIndexNumber = 2;
                    Assert.Equal(1, DanmakuMatchRules.Alternatives(item, [candidate], 10, 2024).Count);
                    item.ParentIndexNumber = 1;
                    Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [candidate], 10, 2024).Count);
                    item.ParentIndexNumber = 3;
                    Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [candidate], 10, 2024).Count);
                });
            }
        foreach (var season in new[] { 1, 2, 3 })
        {
            Test($"DM-004 零条兜底流程按括号季号选择，当前第{season}季", () => Run(async (vm, transport) =>
            {
                transport.AlternateAnimeTitle = "Series title (Season 2) (2024) from fixture";
                transport.InitialCount = 0;
                transport.AlternateCount = 2;
                var scope = transport.Scope("fixture-media");
                var item = MissingSeriesTitle();
                item.SeriesName = "Series title";
                item.ProductionYear = 2024;
                item.ParentIndexNumber = season;
                scope.Bind(item);
                var parent = new EmbyItem
                {
                    Id = "current-series",
                    Name = "Series title",
                    Type = EmbyItemType.Series,
                    ProductionYear = 2024,
                    ProviderIds = { ["Imdb"] = "tt1" }
                };
                scope.Bind(parent);
                vm.SwitchForFixture(item, parent);
                await vm.MatchForFixture(item).WaitAsync(Deadline);
                Assert.Equal(season == 2 ? 20L : 10L, vm.CustomEpisode?.EpisodeId);
                Assert.Equal(season == 2 ? 2 : 0, vm.Applied.Count);
                Assert.Equal(season == 2 ? 1 : 0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
            }));
        }
        Test("DM-004 括号第一季允许正确候选，裸标题仍不能确认续季", () =>
        {
            var item = MissingSeriesTitle();
            item.SeriesName = "Series title";
            var first = new DandanPlayEpisode(20, "Series title (Season 1) (2024) from fixture", "第2集");
            Assert.True(DanmakuMatchRules.SameWork(item, first, 2024));
            item.ParentIndexNumber = 2;
            Assert.False(DanmakuMatchRules.SameWork(item, first, 2024));
            Assert.False(DanmakuMatchRules.SameWork(item, first with { AnimeTitle = "Series title (2024) from fixture" }, 2024));
        });
    }
}
