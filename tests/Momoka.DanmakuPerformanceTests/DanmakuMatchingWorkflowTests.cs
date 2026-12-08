using System.Net;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Diagnostics;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuAutoMatchOwnershipTests
{
    private static void RegisterMatchingWorkflows()
    {
        RegisterBracketedSeasons();
        RegisterMatchFailureReporting();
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
        Test("DM-004 danmu_api：续季正式名称相同也不接收括号内的错误季号", () => Run(async (vm, transport) =>
        {
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "Original series",
                ParentIndexNumber = 2,
                IndexNumber = 7,
                ProductionYear = 2026
            };
            var parent = new EmbyItem
            {
                Id = "current-series",
                Name = "Original series",
                Type = EmbyItemType.Series,
                ProductionYear = 2018,
                ProviderIds = { ["Imdb"] = "tt1" }
            };
            source.Bind(item);
            source.Bind(parent);
            transport.MatchAnimeTitle = "Sequel title (2025)";
            transport.MatchEpisodeTitle = "第7集";
            transport.AlternateAnimeTitle = "Sequel title (Season 3) (2025) from fixture";
            transport.SeasonsResponse =
                """{"Items":[{"Id":"season-2","Type":"Season","IndexNumber":2,"Name":"Sequel title"}],"TotalRecordCount":1}""";
            transport.InitialCount = 0;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            vm.SwitchForFixture(item, parent);

            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
            Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/search/episodes"
                && call.Query.Contains("anime=Original%20series", StringComparison.Ordinal)));
        }));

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

    /// <summary>自动匹配失败对用户可见的提示与日志原因；实际 InfoBar／OSD 呈现不在本离线夹具内。</summary>
    private static void RegisterMatchFailureReporting()
    {
        Test("DM-018 自动匹配失败：开启弹幕时提示一次，日志记录来源、查询与结果", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            using var log = new CapturedLog();
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("弹幕匹配失败", vm.MatchNotices[0]);
            Assert.Contains("danmu_api", vm.MatchNotices[0]);
            Assert.Contains("没有找到能唯一对应", vm.MatchNotices[0]);
            Assert.Contains("danmu_api 没有找到匹配", vm.DanmakuStatus);
            var entry = log.Single("danmaku", "自动匹配失败");
            Assert.Contains("搜索「New work」", entry.Message);
            Assert.Contains("danmu_api：danmu_api 没有找到匹配", entry.Message);
            Assert.Contains("已保留 0 项", entry.Message);
        }));

        Test("DM-018 自动匹配失败：关闭弹幕时只记日志，不弹提示", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            using var log = new CapturedLog();
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(0, vm.MatchNotices.Count);
            Assert.Contains("自动匹配失败", log.Single("danmaku", "自动匹配失败").Message);
        }));

        Test("DM-018 自动匹配跳过：特别篇提示手动搜索并记录原因，不发请求", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            using var log = new CapturedLog();
            var item = new EmbyItem
            {
                Id = "special",
                Name = "Special episode",
                Type = EmbyItemType.Episode,
                SeriesName = "Series title",
                ParentIndexNumber = 0,
                IndexNumber = 1
            };
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(0, transport.Calls.Count);
            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("特别篇或集号缺失", vm.MatchNotices[0]);
            Assert.Contains("未进行", log.Single("danmaku", "自动匹配未进行").Message);
        }));

        Test("DM-018 自动匹配失败：编号通道出错后回退片名仍无结果时保留原始错误", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbStatus = HttpStatusCode.BadGateway;
            using var log = new CapturedLog();
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "New work",
                Type = EmbyItemType.Movie,
                ProductionYear = 2025,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            var entry = log.Single("danmaku", "自动匹配失败");
            Assert.Contains("TMDB 通道出错", entry.Message);
            Assert.Contains("HTTP 502", entry.Message);
            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("HTTP 502", vm.MatchNotices[0]);
        }));
    }

    /// <summary>进程内日志捕获；用完恢复为默认空日志，避免跨用例残留。</summary>
    private sealed class CapturedLog : ILogSink, IDisposable
    {
        private readonly List<LogEntry> _entries = [];
        internal CapturedLog() => Log.UseSink(this);
        public void Write(in LogEntry entry)
        {
            lock (_entries) _entries.Add(entry);
        }
        internal LogEntry Single(string category, string fragment) =>
            _entries.Single(entry => entry.Category == category && entry.Message.Contains(fragment, StringComparison.Ordinal));
        public void Dispose() => Log.UseSink(NullLogSink.Instance);
    }
}
