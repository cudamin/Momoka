using System.Net;
using System.Text.Json;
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
        RegisterNoMatchFallbacks();
        RegisterOfficialTitleTagWorkflows();
        RegisterDanmuApiSearchFallbacks();
        RegisterDanmuApiCandidateConfirmation();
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

    private static void RegisterOfficialTitleTagWorkflows()
    {
        foreach (var (kind, name, providerId, tmdbId) in new[]
        {
            (MediaServerKind.Jellyfin, "Series title {tmdbid=123456}", "", "123456"),
            (MediaServerKind.Jellyfin, "Series title {TMDBID=123456}", "234567", "234567"),
            (MediaServerKind.Jellyfin, "Series title {tmdbid=123456}", "not-a-number", "123456"),
            (MediaServerKind.Jellyfin, "Series title {tmdbid=123456} {tmdbid=234567}", "", ""),
            (MediaServerKind.Jellyfin, "Series title {tmdbid=0}", "", ""),
            (MediaServerKind.Jellyfin, "Series title {tmdbid=2147483648}", "", ""),
            (MediaServerKind.Emby, "Series title {tmdbid=123456}", "", "")
        })
        {
            Test($"官方自动匹配从父剧确认编号：{kind}，{name}，字段={providerId}", () => Run(async (vm, transport) =>
            {
                vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                var providers = new Dictionary<string, string> { ["Imdb"] = "tt1" };
                if (providerId.Length > 0) providers["Tmdb"] = providerId;
                transport.SeriesResponse = JsonSerializer.Serialize(new
                {
                    Id = "current-series",
                    Type = "Series",
                    Name = name,
                    ProviderIds = providers
                });
                transport.TmdbAnimeTitle = "Localized series";
                var queryTitle = kind == MediaServerKind.Jellyfin ? "Series title" : name;
                transport.DandanTitleMatch = (queryTitle, queryTitle, 20);
                var item = MissingSeriesTitle();
                item.ProviderIds["Tmdb"] = "345678"; // 这是单集编号，不是父剧编号。
                transport.Scope("fixture-media", kind).Bind(item);
                vm.SwitchForFixture(item);
                await vm.MatchForFixture(item).WaitAsync(Deadline);

                if (tmdbId.Length > 0)
                {
                    Assert.Equal((tmdbId, "0", "2"), transport.TmdbSearches.Single());
                    Assert.Equal(40L, vm.DandanEpisode?.EpisodeId);
                }
                else
                {
                    Assert.Equal(0, transport.TmdbSearches.Count);
                    var titleQuery = transport.Calls.Single(call => call.Path == "/api/v2/search/episodes").Query;
                    Assert.Contains("anime=" + Uri.EscapeDataString(queryTitle), titleQuery);
                    Assert.Equal(kind != MediaServerKind.Jellyfin,
                        titleQuery.Contains("tmdbid", StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(20L, vm.DandanEpisode?.EpisodeId);
                }
                Assert.True(string.IsNullOrEmpty(item.SeriesName), "匹配不能改写共享媒体条目的剧名");
            }));
        }

        foreach (var hasSeriesName in new[] { false, true })
        {
            Test($"Jellyfin 编号未命中时按净剧名搜索，单集自带剧名={hasSeriesName}", () => Run(async (vm, transport) =>
            {
                const string tagged = "Series title (2021) {tmdbid=123456}";
                vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                transport.SeriesResponse = """{"Id":"current-series","Type":"Series","Name":"Series title (2021) {tmdbid=123456}"}""";
                transport.DandanTitleMatch = ("Series title", "Series title", 20);
                var item = MissingSeriesTitle();
                if (hasSeriesName) item.SeriesName = tagged;
                var jellyfinScope = transport.Scope("fixture-media", MediaServerKind.Jellyfin);
                jellyfinScope.Bind(item);
                vm.SwitchForFixture(item);
                await vm.MatchForFixture(item).WaitAsync(Deadline);

                var search = transport.Calls.Where(call => call.Path == "/api/v2/search/episodes").ToArray();
                Assert.Contains("tmdbId=123456", search[0].Query);
                Assert.Contains("anime=Series%20title&", search[1].Query);
                Assert.Equal(2, search.Length, "片名已确认，不应再按编号读取目录");
                Assert.Equal(("123456", "0", "2"), transport.TmdbSearches.Single());
                Assert.Equal(20L, vm.DandanEpisode?.EpisodeId);
                Assert.Equal("Series title (2021) S01E02", DanmakuMatchRules.MatchFileName(item, 2021, tagged));
                Assert.Equal("Series title (2021) S01E02", DanmakuMatchRules.MatchFileName(item, seriesTitle: tagged));
                Assert.Equal(hasSeriesName ? tagged : null, item.SeriesName);

                var plain = MissingSeriesTitle();
                jellyfinScope.Bind(plain);
                plain.SeriesName = "Series title (2021)";
                Assert.Equal("Series title (2021)", DanmakuMatchRules.Title(plain));

                var emby = MissingSeriesTitle();
                transport.Scope("fixture-media-emby", MediaServerKind.Emby).Bind(emby);
                emby.SeriesName = tagged;
                Assert.Equal(tagged, DanmakuMatchRules.Title(emby));
            }));
        }

        Test("官方自动匹配识别 Jellyfin 电影标题编号，不改已有手动匹配键", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.MovieResponse = """{"Id":"movie","Type":"Movie","Name":"Movie title"}""";
            transport.TmdbAnimeTitle = "Localized movie";
            var item = Movie("Movie title (2025) {tmdbid=123456}");
            item.Id = "movie";
            transport.Scope("fixture-media", MediaServerKind.Jellyfin).Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(("123456", "1", ""), transport.TmdbSearches.Single());
            Assert.Equal(40L, vm.DandanEpisode?.EpisodeId);
            var key = DanmakuMatchKey.For(item);
            Assert.True(key.EndsWith("|movie|id:movie", StringComparison.Ordinal));
            Assert.Equal("Movie title", vm.DanmakuSearchTitle);
            item.Name = "Movie title (2025)";
            Assert.Equal(item.Name, vm.DanmakuSearchTitle);
            Assert.Equal(key, DanmakuMatchKey.For(item));
        }));
    }

    private static void RegisterNoMatchFallbacks()
    {
        void CheckCatalog(string work, int season, int index, string catalogTitle, string episodeTitle,
            bool emptyFilteredResult, bool matched, HttpStatusCode? catalogStatus = null, bool hasTmdb = true) =>
            Test($"DM-019 弹弹play 全剧目录中的明确季集：{work} S{season}E{index} / {catalogTitle}", () => Run(async (vm, transport) =>
            {
                vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                transport.TmdbCatalogStatus = catalogStatus;
                transport.TmdbEpisodeRows = emptyFilteredResult ? """{"animes":[]}"""
                    : MatchTransport.Row(catalogTitle, 30, $"Episode {index - 1}");
                var catalog = JsonSerializer.Serialize(new
                {
                    animes = new[]
                    {
                        new
                        {
                            animeId = 5L, animeTitle = catalogTitle,
                            episodes = new[]
                            {
                                new { episodeId = 30L, episodeTitle = $"Episode {index - 1}" },
                                new { episodeId = 40L, episodeTitle },
                                new { episodeId = 10L, episodeTitle = "节目预告" }
                            }
                        }
                    }
                });
                transport.TmdbAnimeRows = catalog;
                if (!hasTmdb) transport.DandanTitleCatalog = catalog;
                var scope = transport.Scope("fixture-media", hasTmdb ? MediaServerKind.Emby : MediaServerKind.FnNas);
                var item = MissingSeriesTitle();
                item.SeriesName = work;
                item.ParentIndexNumber = season;
                item.IndexNumber = index;
                var parent = new EmbyItem
                {
                    Id = "current-series",
                    Name = work,
                    Type = EmbyItemType.Series
                };
                if (hasTmdb) parent.ProviderIds["Tmdb"] = "123456";
                scope.Bind(item);
                scope.Bind(parent);
                vm.SwitchForFixture(item, parent);
                await vm.MatchForFixture(item).WaitAsync(Deadline);

                Assert.Equal(hasTmdb ? 2 : 0, transport.TmdbSearches.Count);
                var catalogs = transport.Calls.Where(call => call.Path == "/api/v2/search/episodes"
                    && !call.Query.Contains("episode=", StringComparison.Ordinal)).ToArray();
                Assert.Equal(1, catalogs.Length);
                Assert.Contains(hasTmdb ? "tmdbId=123456" : "anime=" + Uri.EscapeDataString(work), catalogs[0].Query);
                Assert.Equal(matched ? 40L : (long?)null, vm.DandanEpisode?.EpisodeId);
                Assert.Equal(matched ? 3 : 0, vm.Applied.Count);
                // 弹弹play 单源检索成功但没有匹配是常态，只记日志不弹提示；只有接口出错才提示。
                Assert.Equal(catalogStatus is null ? 0 : 1, vm.MatchNotices.Count);
                Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/30"));
                if (catalogStatus is not null)
                {
                    Assert.Contains("受限", vm.MatchNotices.Single());
                    Assert.Contains("受限", vm.DanmakuStatus);
                    Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
                }
            }));
        CheckCatalog("药屋少女的呢喃", 1, 55, "药屋少女的呢喃 续篇", "S7 Maomao no Hitorigoto Episode 55",
            emptyFilteredResult: true, matched: true);
        CheckCatalog("旅行纪录片", 2, 8, "Travel diary Season 2", "E08 山间的早晨", emptyFilteredResult: false, matched: true);
        CheckCatalog("家庭剧", 1, 12, "家庭剧 第三季", "第12集", emptyFilteredResult: true, matched: false);
        CheckCatalog("目录受限", 1, 13, "可确认作品", "第13集", emptyFilteredResult: true, matched: false,
            catalogStatus: HttpStatusCode.TooManyRequests);
        CheckCatalog("山川漫游", 1, 15, "山川漫游", "EP15 远行", emptyFilteredResult: true, matched: true, hasTmdb: false);
        CheckCatalog("城市音乐会", 1, 15, "另一部音乐会", "EP15 夜场", emptyFilteredResult: true, matched: false, hasTmdb: false);
        CheckCatalog("药屋少女的呢喃", 1, 55, "药屋少女的呢喃 续篇", "S7 Maomao Episode 55",
            emptyFilteredResult: true, matched: true, hasTmdb: false);
        CheckCatalog("山川纪行", 1, 15, "山川纪行S02E15", "S01E15",
            emptyFilteredResult: true, matched: false, hasTmdb: false);
        CheckCatalog("山川纪行", 1, 15, "山川纪行 S02E15山间篇", "S01E15",
            emptyFilteredResult: true, matched: false, hasTmdb: false);
        CheckCatalog("山川纪行", 1, 15, "山川纪行（S02E15）", "S01E15",
            emptyFilteredResult: true, matched: false, hasTmdb: false);
        CheckCatalog("山川纪行", 1, 15, "山川纪行S02山间篇", "S01E15",
            emptyFilteredResult: true, matched: false, hasTmdb: false);
        CheckCatalog("山川纪行", 1, 15, "山川纪行S00", "S01E15",
            emptyFilteredResult: true, matched: false, hasTmdb: false);
        CheckCatalog("山川纪行", 1, 15, "山川纪行（S00）", "S01E15",
            emptyFilteredResult: true, matched: false, hasTmdb: false);

        CheckCatalog("山川纪行", 2, 15, "山川纪行S02", "S02E15",
            emptyFilteredResult: false, matched: true, hasTmdb: false);
        foreach (var suffix in new[] { "S2", "Series 2", "第二部", "第 2 期", "山间篇", "S02E15", "S00", "Series 0" })
            CheckCatalog("山川纪行", 1, 15, $"山川纪行 {suffix}", "第15集",
                emptyFilteredResult: true, matched: suffix == "山间篇", hasTmdb: false);

        Test("DM-019 danmu_api 自动匹配失败时提示可手动搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
            var item = new EmbyItem
            {
                Id = "episode-55",
                Name = "打赌",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "药屋少女的呢喃",
                ParentIndexNumber = 1,
                IndexNumber = 55,
                ProductionYear = 2023
            };
            transport.Scope("fixture-media").Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("danmu_api", vm.MatchNotices[0]);
            Assert.Contains("没有找到匹配", vm.MatchNotices[0]);
            Assert.Contains("手动搜索", vm.MatchNotices[0]);
        }));

        Test("DM-019 来源切换至 danmu_api 后仍自动匹配并提示失败", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.AutoMatch = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            var item = Movie();
            vm.SwitchForFixture(item);
            Assert.Equal(0, transport.Calls.Count);

            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
            vm.Settings.Danmaku.AutoMatch = true;
            vm.ChangeSourceForFixture(DanmakuSourceMode.DanmuApi);
            await UntilAsync(() => vm.MatchNotices.Count > 0 || transport.Calls.Any(call => call.Path == "/api/v2/match"))
                .WaitAsync(Deadline);
            await UntilAsync(() => vm.MatchNotices.Count > 0).WaitAsync(Deadline);

            Assert.Equal(1, transport.Calls.Count(call => call.Host == "old-danmaku.invalid" && call.Path == "/api/v2/match"));
            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("danmu_api", vm.MatchNotices[0]);
            Assert.Contains("没有找到匹配", vm.MatchNotices[0]);
        }));
        foreach (var type in new[] { EmbyItemType.Video, EmbyItemType.MusicVideo, EmbyItemType.Trailer, EmbyItemType.Audio })
        {
            Test($"DM-019 非目标媒体类型 {type} 跳过自动匹配且不提示失败", () => Run(async (vm, transport) =>
            {
                vm.Settings.Danmaku.Show = true;
                using var log = new CapturedLog();
                var item = new EmbyItem { Id = "standalone", Name = "独立视频", Type = type, ProductionYear = 2025 };
                vm.SwitchForFixture(item);
                await vm.MatchForFixture(item).WaitAsync(Deadline);

                Assert.Equal(0, transport.Calls.Count);
                Assert.Null(vm.CustomEpisode);
                Assert.Null(vm.DandanEpisode);
                Assert.Equal(0, vm.MatchNotices.Count);
                Assert.Contains("不参与自动匹配", vm.DanmakuStatus);
                Assert.Contains($"类型 {type}", log.Single("danmaku", "自动匹配未进行").Message);
            }));
        }
    }

    private static void RegisterDanmuApiSearchFallbacks()
    {
        Test("danmu_api 续季裸集名需要明确季集候选，目录无结果时不保留初始合集", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "第7集",
                Type = EmbyItemType.Episode,
                SeriesName = "城际线",
                ParentIndexNumber = 2,
                IndexNumber = 7
            };
            transport.MatchAnimeTitle = "城际线 Season 2 from first";
            transport.MatchEpisodeTitle = "全集合集";
            transport.EmptyEpisodeSearch = true;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
            Assert.Equal(1, vm.MatchNotices.Count);
        }));
        Test("danmu_api 续季集号搜索被截断时不采用初始合集或部分候选", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "第7集",
                Type = EmbyItemType.Episode,
                SeriesName = "城际线",
                ParentIndexNumber = 2,
                IndexNumber = 7
            };
            transport.MatchAnimeTitle = "城际线 Season 2 from first";
            transport.MatchEpisodeTitle = "全集合集";
            transport.SearchHasMore = true;
            transport.DanmuApiSearchRows = [new(20, "城际线 Season 2 from first", "S02E07", 5)];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("不完整", vm.DanmakuStatus);
        }));
        Test("danmu_api 文件名命中裸系列名时不能把第一季当续季", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "本集",
                Type = EmbyItemType.Episode,
                SeriesName = "城际线",
                ParentIndexNumber = 2,
                IndexNumber = 7
            };
            transport.MatchAnimeTitle = "城际线(2024)【剧集】from one";
            transport.MatchEpisodeTitle = "第7集";
            transport.InitialCount = 3;
            transport.EmptyEpisodeSearch = true;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
            Assert.Equal(1, vm.MatchNotices.Count);
        }));
        foreach (var (work, season, index, matchFound, returnedLabel, expectedId) in new[]
        {
            ("夜航", 0, 0, false, "正片", 20),
            ("山野纪录片", 1, 18, false, "Episode 18 峡谷", 20),
            ("乐队现场", 2, 7, false, "第07期", 20),
            ("科幻连载", 1, 55, false, "S7 The serial Episode 55", 20),
            ("漫长旅行", 1, 8, true, "第八站 Episode 8", 20),
            ("山野纪录片", 1, 18, false, "Episode 17 峡谷", 0),
            ("山野纪录片", 1, 18, false, "峡谷", 0),
            ("夜航", 0, 0, false, "第18集", 0)
        })
        {
            Test($"danmu_api 文件名未确认后搜索同一作品：{work} S{season}E{index}，{returnedLabel}", () =>
                Run(async (vm, transport) =>
                {
                    var item = season == 0 ? Movie(work) : new EmbyItem
                    {
                        Id = "episode",
                        Name = "本集标题",
                        Type = EmbyItemType.Episode,
                        SeriesName = work,
                        ParentIndexNumber = season,
                        IndexNumber = index
                    };
                    transport.MatchFound = matchFound;
                    transport.EmptyDanmuApiNumberedSearch = index == 55;
                    transport.MatchEpisodeTitle = "第3集";
                    transport.AlternateAnimeTitle = season > 1 ? $"{work} Season {season}" : work;
                    transport.AlternateEpisodeTitle = returnedLabel;
                    vm.SwitchForFixture(item);
                    await vm.MatchForFixture(item).WaitAsync(Deadline);

                    var queries = transport.Calls.Where(call => call.Path == "/api/v2/search/episodes")
                        .Select(call => call.Query).ToArray();
                    Assert.Equal(season > 0, queries[0].Contains("&episode=", StringComparison.Ordinal));
                    Assert.Equal(season > 0 && (expectedId == 0 || index == 55) ? 2 : 1, queries.Length);
                    if (queries.Length == 2 && !matchFound) Assert.DoesNotContain("episode=", queries[1]);
                    Assert.Equal(expectedId == 0 ? null : (long?)expectedId, vm.CustomEpisode?.EpisodeId);
                    Assert.Equal(expectedId == 0 ? 0 : 2, vm.Applied.Count);
                    Assert.Equal(expectedId == 0 ? 1 : 0, vm.MatchNotices.Count);
                    Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
                }));
        }
    }

    private static void RegisterDanmuApiCandidateConfirmation()
    {
        Test("danmu_api 对同年异日的同作品同季集镜像自动匹配", () => Run(async (vm, transport) =>
        {
            var item = CurrentSeriesEpisode();
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            transport.AnimeStartDate = "2026-01-01";
            transport.DanmuApiSearchRows =
            [
                new(20, "边城巡航2099(2026)【电视剧】from renren", "[renren] 第05集", 1),
                new(30, "边城巡航2099【电视剧】from second", "[second] S01E05", 2)
            ];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(20L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(2, vm.Applied.Count);
            Assert.Equal(0, vm.MatchNotices.Count);
        }));

        Test("danmu_api 搜索到同平台的不同弹幕库时报告歧义", () => Run(async (vm, transport) =>
        {
            var item = CurrentSeriesEpisode();
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            transport.AnimeStartDate = "2026-01-01";
            transport.DanmuApiSearchRows =
            [
                new(20, "边城巡航2099(2026) from renren", "[renren] 第05集", 1),
                new(30, "边城巡航2099(2026) from renren", "[renren] 第05集", 2)
            ];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
            Assert.Contains("无法唯一确认", vm.DanmakuStatus);
            Assert.Contains("手动搜索", vm.MatchNotices.Single());
        }));

        Test("danmu_api 文件名命中其他年份时只读取同年同季集", () => Run(async (vm, transport) =>
        {
            var item = CurrentSeriesEpisode();
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchAnimeTitle = "边城巡航2099(2099)【电视剧】from first";
            transport.MatchEpisodeTitle = "S01E05";
            transport.InitialCount = 3;
            transport.AnimeStartDate = "2026-01-01";
            transport.DanmuApiSearchRows =
            [
                new(20, "边城巡航2099(2026)【电视剧】from renren", "[renren] 第05集", 1),
                new(30, "边城巡航2099(2026)【电视剧】from second", "[second] S02E05", 2)
            ];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(20L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/30"));
        }));

        Test("Jellyfin 电影标题年份贯穿自动匹配与作品搜索核对", () => Run(async (vm, transport) =>
        {
            var item = Movie("Same title (2025) {tmdbid=123456}");
            item.ProductionYear = null;
            item.PremiereDate = null;
            item.Id = "movie";
            transport.MovieResponse = """{"Id":"movie","Type":"Movie","Name":"Same title (2025) {tmdbid=123456}"}""";
            transport.MatchAnimeTitle = "Same title (2012)【电影】from first";
            transport.MatchEpisodeTitle = "正片";
            transport.DanmuApiSearchRows = [new(20, "Same title (2012)【电影】from second", "正片", 2)];
            var scope = transport.Scope("fixture-media", MediaServerKind.Jellyfin);
            scope.Bind(item);
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal("Same title (2025)", transport.MatchFileName);
            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
        }));

        Test("Jellyfin 电影标题年份保护零条兜底不换到异年同名库", () => Run(async (vm, transport) =>
        {
            var item = Movie("Same title (2025) {tmdbid=123456}");
            item.ProductionYear = null;
            item.PremiereDate = null;
            item.Id = "movie";
            transport.MovieResponse = """{"Id":"movie","Type":"Movie","Name":"Same title (2025) {tmdbid=123456}"}""";
            transport.MatchAnimeTitle = "Same title (2025)【电影】from first";
            transport.MatchEpisodeTitle = "正片";
            transport.InitialCount = 0;
            transport.DanmuApiSearchRows = [new(20, "Same title (2012)【电影】from second", "正片", 2)];
            transport.Scope("fixture-media", MediaServerKind.Jellyfin).Bind(item);
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
            Assert.Equal(0, vm.Candidates.Count);
        }));

        Test("Jellyfin 剧名年份优先于单集播出年并拒绝异年匹配", () => Run(async (vm, transport) =>
        {
            const string taggedSeries = "Series title (2021) {tmdbid=123456}";
            var item = MissingSeriesTitle();
            item.Name = "Episode 2";
            item.SeriesName = taggedSeries;
            item.ProductionYear = 2024;
            transport.SeriesResponse = JsonSerializer.Serialize(new { Id = "current-series", Type = "Series", Name = "Series title" });
            transport.MatchAnimeTitle = "Series title (2012) from first";
            transport.MatchEpisodeTitle = "S01E02";
            transport.DanmuApiSearchRows = [new(20, "Series title (2012) from second", "S01E02", 2)];
            transport.Scope("fixture-media", MediaServerKind.Jellyfin).Bind(item);
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal("Series title (2021) S01E02", transport.MatchFileName);
            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
        }));

        Test("Jellyfin 剧名年份保护零条兜底不替换异年同集库", () => Run(async (vm, transport) =>
        {
            const string taggedSeries = "Series title (2021) {tmdbid=123456}";
            var item = MissingSeriesTitle();
            item.Name = "Episode 2";
            item.SeriesName = taggedSeries;
            item.ProductionYear = 2024;
            transport.SeriesResponse = JsonSerializer.Serialize(new { Id = "current-series", Type = "Series", Name = "Series title" });
            transport.MatchAnimeTitle = "Series title (2021) from first";
            transport.MatchEpisodeTitle = "S01E02";
            transport.InitialCount = 0;
            transport.DanmuApiSearchRows = [new(20, "Series title (2012) from second", "S01E02", 2)];
            var scope = transport.Scope("fixture-media", MediaServerKind.Jellyfin);
            scope.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Name = "Series title",
                Type = EmbyItemType.Series,
                ProductionYear = 2021
            };
            scope.Bind(parent);
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal("Series title (2021) S01E02", transport.MatchFileName);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
            Assert.Equal(0, vm.Candidates.Count);
        }));

        Test("danmu_api 文件名返回多条时核对后面的同作品同季集候选", () => Run(async (vm, transport) =>
        {
            var item = CurrentSeriesEpisode();
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.DanmuApiMatchRows =
            [
                new(10, "边城巡航2099(2026) from first", "S02E05"),
                new(20, "边城巡航2099(2026) from second", "[second] 第05集")
            ];
            transport.EmptyEpisodeSearch = true;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(20L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/search/episodes"));
        }));

        Test("danmu_api 文件名返回同平台的不同弹幕库时不按第一条加载", () => Run(async (vm, transport) =>
        {
            var item = CurrentSeriesEpisode();
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.DanmuApiMatchRows =
            [
                new(10, "边城巡航2099(2026) from renren", "[renren] 第05集"),
                new(20, "边城巡航2099(2026) from renren", "[renren] 第05集")
            ];
            transport.EmptyEpisodeSearch = true;
            transport.InitialCount = 3;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Contains("无法唯一确认", vm.DanmakuStatus);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
        }));

        Test("danmu_api 候选只有首播日期且年份与所属剧不符时不加载", () => Run(async (vm, transport) =>
        {
            var item = CurrentSeriesEpisode();
            item.SeriesId = "current-series";
            transport.Scope("fixture-media").Bind(item);
            transport.SeriesResponse = """
                {"Id":"current-series","Type":"Series","Name":"边城巡航2099","ProductionYear":2026}
                """;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            transport.AnimeStartDate = "2025-11-24";
            transport.DanmuApiSearchRows = [new(20, "边城巡航2099 from renren", "[renren] 第05集", 1)];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, transport.Calls.Count(call => call.Path.Contains("/comment/", StringComparison.Ordinal)));
            Assert.Contains("手动搜索", vm.MatchNotices.Single());
        }));

        Test("danmu_api 文件名命中错集预告后回退目录，长篇年番跳过同集预告选中唯一正片", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem
            {
                Id = "episode-110",
                Name = "第 110 集",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "牧野长篇",
                ParentIndexNumber = 1,
                IndexNumber = 110,
                ProductionYear = 2026
            };
            transport.Scope("fixture-media").Bind(item);
            transport.SeriesResponse = """
                {"Id":"current-series","Type":"Series","Name":"牧野长篇","ProductionYear":2024}
                """;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.DanmuApiMatchRows =
            [
                new(10, "牧野长篇 年番1(2024)【国漫】from bilibili", "【bilibili1】第58集预告")
            ];
            transport.AnimeStartDate = "2024-01-01";
            transport.DanmuApiSearchRows =
            [
                new(10, "牧野长篇 年番1(2024)【国漫】from bilibili", "【bilibili1】第58集预告", 1),
                new(20, "牧野长篇 年番1(2024)【国漫】from bilibili", "【bilibili1】第110集", 1),
                new(30, "牧野长篇 年番1(2024)【国漫】from bilibili", "【bilibili1】第110集预告", 1)
            ];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(20L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(2, vm.Applied.Count);
            Assert.Equal(0, vm.MatchNotices.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/30"));
        }));

        static EmbyItem CurrentSeriesEpisode() => new()
        {
            Id = "episode-5",
            Name = "归航",
            Type = EmbyItemType.Episode,
            SeriesName = "边城巡航2099",
            ParentIndexNumber = 1,
            IndexNumber = 5,
            ProductionYear = 2026,
            PremiereDate = new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero)
        };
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
            transport.MatchFound = false;
            transport.SeasonsResponse =
                """{"Items":[{"Id":"season-2","Type":"Season","IndexNumber":2,"Name":"Sequel title"}],"TotalRecordCount":1}""";
            transport.InitialCount = 0;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            vm.SwitchForFixture(item, parent);

            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
            var episodeSearches = transport.Calls.Where(call => call.Path == "/api/v2/search/episodes"
                && call.Query.Contains("anime=Original%20series", StringComparison.Ordinal))
                .Select(call => call.Query).ToArray();
            Assert.Equal(2, episodeSearches.Length);
            Assert.True(episodeSearches.Any(query => query.Contains("episode=7", StringComparison.Ordinal)));
            Assert.True(episodeSearches.Any(query => !query.Contains("episode=", StringComparison.Ordinal)));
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
                Assert.Equal(season == 2 ? 20L : season == 1 ? 10L : (long?)null, vm.CustomEpisode?.EpisodeId);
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
        Test("DM-004 合并规则：归一化后的篇章候选只接受更长前缀", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "山川·纪行",
                Name = "第15集",
                IndexNumber = 15,
                ParentIndexNumber = 1,
                ProductionYear = 2025
            };
            var arc = new DandanPlayEpisode(20, "山川纪行 山间篇(2024)【国漫】from bilibili", "第15话");
            Assert.Equal(arc, DanmakuMatchRules.UniqueMatch(item, [arc], seriesTitle: "山川纪行"));
            Assert.Equal(1, DanmakuMatchRules.Alternatives(item, [arc], 0, 2024, "山川纪行").Count);
            item.SeriesName = "山";
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [arc], seriesTitle: "山"));
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [arc], 0, 2024, "山").Count);
        });
    }

    /// <summary>自动匹配失败时提示手动搜索，并验证来源切换入口。</summary>
    private static void RegisterMatchFailureReporting()
    {
        Test("官方片名搜索收到 HTTP 200 正文 429 时不改搜目录或读取", () => Run(async (vm, transport) =>
        {
            const string sentinel = "anonymous-title-error-marker";
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            vm.Settings.Danmaku.Show = true;
            transport.OfficialTitleErrorCode = 429;
            using var log = new CapturedLog();
            var item = MissingSeriesTitle();
            item.SeriesName = "Rate limited work";
            transport.Scope("fixture-media").Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            var official = transport.Calls.Where(call => call.Host == "api.dandanplay.net").ToArray();
            Assert.Equal(1, official.Length);
            Assert.Contains("anime=Rate%20limited%20work", official[0].Query);
            Assert.Contains("episode=2", official[0].Query);
            Assert.Null(vm.DandanEpisode);
            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("受限", vm.MatchNotices.Single());
            Assert.DoesNotContain(sentinel, vm.DanmakuStatus);
            Assert.DoesNotContain(sentinel, log.Single("danmaku", "自动匹配失败").Message);
        }));

        foreach (var (code, mode) in new[]
        {
            (429, DanmakuSourceMode.DandanPlay), (429, DanmakuSourceMode.Both), (500, DanmakuSourceMode.DandanPlay)
        })
        {
            Test($"官方 HTTP 200 正文错误 {code}：{mode} 保留各来源匹配边界", () => Run(async (vm, transport) =>
            {
                const string sentinel = "anonymous-error-body-marker";
                vm.Settings.Danmaku.Source = mode;
                vm.Settings.Danmaku.Show = true;
                transport.TmdbAnimeRows = JsonSerializer.Serialize(new { success = false, errorCode = code, errorMessage = sentinel });
                transport.DandanTitleMatch = ("New work", "New work", 20);
                transport.MatchAnimeTitle = "New work";
                using var log = new CapturedLog();
                var item = Movie();
                item.ProviderIds["Tmdb"] = "209867";
                vm.SwitchForFixture(item);
                await vm.MatchForFixture(item).WaitAsync(Deadline);

                var official = transport.Calls.Where(call => call.Host == "api.dandanplay.net").ToArray();
                Assert.Equal(code == 429 ? 1 : 3, official.Length);
                Assert.Contains("tmdbId=209867", official[0].Query);
                Assert.Equal(code == 429 ? (long?)null : 20L, vm.DandanEpisode?.EpisodeId);
                if (code == 429 && mode == DanmakuSourceMode.DandanPlay)
                {
                    Assert.Contains("受限", vm.MatchNotices.Single());
                    Assert.Contains("受限", vm.DanmakuStatus);
                    var failure = log.Single("danmaku", "自动匹配失败");
                    Assert.Contains("受限", failure.Message);
                    Assert.DoesNotContain(sentinel, failure.Message);
                }
                if (mode == DanmakuSourceMode.Both) Assert.NotNull(vm.CustomEpisode);
                Assert.DoesNotContain(sentinel, vm.DanmakuStatus);
            }));
        }

        Test("DM-018 自动匹配失败：开启弹幕时提示一次并记录日志", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
            using var log = new CapturedLog();
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(1, vm.MatchNotices.Count);
            Assert.Contains("弹幕匹配失败", vm.MatchNotices[0]);
            Assert.Contains("danmu_api", vm.MatchNotices[0]);
            Assert.Contains("没有找到匹配", vm.MatchNotices[0]);
            Assert.Contains("danmu_api 没有找到匹配", vm.DanmakuStatus);
            var entry = log.Single("danmaku", "自动匹配失败");
            Assert.Contains("搜索「New work」", entry.Message);
            Assert.Contains("danmu_api：danmu_api 没有找到匹配", entry.Message);
        }));

        Test("DM-018 自动匹配失败：关闭弹幕时只记日志，不弹提示", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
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

        Test("DM-018 自动匹配失败：弹弹play 单源没有匹配只记日志，不弹提示", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            using var log = new CapturedLog();
            var item = MissingSeriesTitle();
            var scope = transport.Scope("fixture-media");
            scope.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Name = "Series title",
                Type = EmbyItemType.Series
            };
            scope.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(0, vm.MatchNotices.Count);
            Assert.DoesNotContain("没有找到", vm.DanmakuStatus);
            Assert.Contains("搜索作品后选择对应剧集", vm.DanmakuStatus);
            var entry = log.Single("danmaku", "自动匹配失败");
            Assert.Contains("弹弹play：没有匹配", entry.Message);
        }));

        Test("DM-020 官方篇章行：唯一明确集号的候选自动匹配并写入采用日志", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.DandanTitleMatch = ("Series title", "Series title 慕兰之战", 20);
            using var log = new CapturedLog();
            var item = MissingSeriesTitle();
            item.SeriesName = "Series title";
            var scope = transport.Scope("fixture-media");
            scope.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Name = "Series title",
                Type = EmbyItemType.Series
            };
            scope.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.True(vm.Fetched);
            Assert.Equal(20L, vm.DandanEpisode?.EpisodeId);
            Assert.Equal(2, vm.Applied.Count);
            var entry = log.Single("danmaku", "自动匹配成功");
            Assert.Contains("弹弹play 「Series title 慕兰之战」第2话（20）", entry.Message);
            Assert.Contains("片名通道：「Series title 慕兰之战」第2话（20）", entry.Message);
        }));

        Test("DM-018 自动匹配失败：日志给出被拒候选的编号、作品名与集名", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.DandanTitleMatch = ("Series title", "Series title 第二季", 10);
            using var log = new CapturedLog();
            var item = MissingSeriesTitle();
            item.SeriesName = "Series title";
            var scope = transport.Scope("fixture-media");
            scope.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Name = "Series title",
                Type = EmbyItemType.Series
            };
            scope.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            var entry = log.Single("danmaku", "自动匹配失败");
            Assert.Contains("片名通道：「Series title 第二季」第2话（10）", entry.Message);
            Assert.Contains("目录通道：「Series title 第二季」第2话（10）", entry.Message);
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
