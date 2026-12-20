using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuAutoMatchOwnershipTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static readonly DandanPlayEpisode Replacement = new(30, "New work", "Selected");

    internal static void Register()
    {
        RegisterCredentialWorkflows();
        RegisterMatchingWorkflows();
        RegisterEmptyMatchWorkflows();
        RegisterMatchNoticeWorkflows();
        foreach (var (race, count) in new[] { ("换片", 0), ("换片", 2), ("换片", -1), ("手动重选", 0), ("换连接", 0) })
        {
            Test($"Q-014 {race}后的旧加载不能启动兜底，新加载条数 {count}", () => Run(async (vm, transport) =>
            {
                // 醒来的旧加载曾经成功零条，但等待图层期间所有者已变化。
                await SupersedeZeroAsync(vm, transport, race, count, afterFallbackSearch: false);
            }));
        }
        Test("Q-014 换片后清空回执迟到，旧自动匹配不能借用新片的零条状态", () => Run(async (vm, transport) =>
        {
            await SupersedeZeroAsync(vm, transport, "换片", 0, afterFallbackSearch: false, beforeComments: true);
        }));
        foreach (var race in new[] { "手动重选", "换连接", "手动搜索" })
        {
            Test($"Q-014 {race}后迟到的候选搜索不能改变结果或读取候选", () => Run(async (vm, transport) =>
            {
                await SupersedeZeroAsync(vm, transport, race, 0, afterFallbackSearch: true);
            }));
        }
        foreach (var alternateCount in new[] { 0, 2, -1 })
        {
            Test($"Q-014 当前自动匹配零条时尝试同作品候选，候选条数 {alternateCount}", () => Run(async (vm, transport) =>
            {
                var item = Movie();
                transport.AlternateCount = alternateCount;
                vm.SwitchForFixture(item);
                await vm.MatchForFixture(item);
                Assert.Equal(alternateCount > 0 ? 20L : 10L, vm.CustomEpisode!.EpisodeId);
                Assert.Equal(Math.Max(0, alternateCount), vm.Applied.Count);
                Assert.Equal(alternateCount > 0 ? 0 : 1, vm.Candidates.Count);
                Assert.Equal(1, transport.Calls.Count(r => r.Path.EndsWith("/comment/20", StringComparison.Ordinal)));
            }));
        }
        Test("Q-014 备用来源候选逐个试读，空行后继续尝试下一平台", () => Run(async (vm, transport) =>
        {
            var item = Movie();
            transport.DanmuApiSearchRows =
            [
                new(20, "New work (2025) from source-one", "正片", 5),
                new(30, "New work (2025) from source-two", "正片", 6)
            ];
            transport.InitialCount = 0;
            transport.AlternateEmpty = true;
            transport.NewCount = 3;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item);

            Assert.Equal(30L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(3, vm.Applied.Count);
            Assert.True(transport.Calls.Where(call => call.Path.Contains("/comment/", StringComparison.Ordinal))
                .Select(call => call.Path).SequenceEqual(["/api/v2/comment/10", "/api/v2/comment/20", "/api/v2/comment/30"]));
        }));
        Test("Q-014 备用搜索被截断时不读取候选或自动切换", () => Run(async (vm, transport) =>
        {
            var item = Movie();
            transport.InitialCount = 0;
            transport.SearchHasMore = true;
            transport.DanmuApiSearchRows = [new(5, "New work (2025) from source-one", "Episode 2", 20)];
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item);

            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(0, vm.Candidates.Count);
            Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/comment/10"));
            Assert.Equal(0, transport.Calls.Count(call => call.Path == "/api/v2/comment/20"));
            Assert.Contains("不完整", vm.DanmakuStatus);
            Assert.Equal(1, vm.MatchNotices.Count);
        }));
        Test("Q-014 自动匹配失败：打开弹幕面板显示一次原因并保留恢复入口", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            var item = Movie();
            transport.InitialCount = -1;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item);

            Assert.Contains("失败", vm.DanmakuStatus);
            Assert.Equal(1, vm.MatchNotices.Count);
            var status = vm.DanmakuStatus;
            var noticeCount = vm.MatchNotices.Count;
            vm.LoadedForFixture(1, vm.TransferForFixture, 0);
            Assert.Equal(status, vm.DanmakuStatus);
            Assert.Equal(noticeCount, vm.MatchNotices.Count);
        }));
        Test("Q-014 自动匹配加载失败：关闭弹幕显示时保留原因但不通知", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = false;
            var item = Movie();
            transport.InitialCount = -1;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item);

            Assert.Contains("失败", vm.DanmakuStatus);
            Assert.Equal(0, vm.MatchNotices.Count);
        }));
        Test("Q-014 合并模式零弹幕兜底保留弹弹play发送目标", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            transport.TmdbAnimeTitle = "New work";
            transport.TmdbCommentCount = 0;
            transport.InitialCount = 0;
            transport.AlternateCount = 2;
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
            // 弹弹play 匹配到但零条时仍保留发送目标；兜底只替换 danmu_api 这一边。
            Assert.Equal(40L, vm.DandanEpisode?.EpisodeId);
            Assert.Equal(20L, vm.CustomEpisode?.EpisodeId);
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
            Assert.Equal(0, vm.MatchNotices.Count);
            // 合并重载再读弹弹play 会命中两小时缓存，不重复消耗接口。
            Assert.Equal(1, transport.Calls.Count(r => r.Path == "/api/v2/comment/40"));
        }));
        Test("Q-014 合并模式两边都零条时状态说明两个来源", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            transport.TmdbAnimeTitle = "New work";
            transport.TmdbCommentCount = 0;
            transport.InitialCount = 0;
            transport.AlternateCount = 0;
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
            Assert.Contains("弹弹play", vm.DanmakuStatus);
            Assert.Contains("danmu_api", vm.DanmakuStatus);
            Assert.Equal(1, vm.Candidates.Count);
        }));
        Test("Q-014 来源扩充失败提示新来源并保留原来源结果", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Show = true;
            vm.Settings.Danmaku.AutoMatch = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.InitialCount = 2;
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);

            vm.Settings.Danmaku.AutoMatch = true;
            transport.EmptyEpisodeSearch = true;
            vm.ChangeSourceForFixture(DanmakuSourceMode.Both);
            await UntilAsync(() => vm.MatchNotices.Count == 1).WaitAsync(Deadline);

            Assert.Contains("新增弹幕来源匹配失败", vm.MatchNotices[0]);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
        }));

        Test("Q-014 零弹幕兜底复用自动匹配的所属剧事实，不重复读取媒体服务器", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.SeriesResponse =
                """{"Id":"current-series","Type":"Series","Name":"Series title","ProductionYear":2001}""";
            transport.InitialCount = 0;
            transport.AlternateCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "Series title",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
            Assert.Equal(20L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("Q-014 当前匹配加载失败不触发零条兜底", () => Run(async (vm, transport) =>
        {
            var item = Movie();
            transport.InitialCount = -1;
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item);
            Assert.False(vm.Fetched);
            Assert.Null(vm.CustomEpisode);
            Assert.Equal(0, vm.Candidates.Count);
            Assert.Equal(0, transport.Calls.Count(r => r.Path.Contains("/search/", StringComparison.Ordinal)));
        }));
        foreach (var (parentKind, mode, fileName, mediaReads) in new[]
        {
            ("same", DanmakuSourceMode.DanmuApi, "Series title (2001) S01E02", 0),
            ("same", DanmakuSourceMode.Both, "Series title (2001) S01E02", 0),
            ("different series", DanmakuSourceMode.DanmuApi, "Series title (2018) S01E02", 1),
            ("different account", DanmakuSourceMode.DanmuApi, "Series title (2018) S01E02", 1),
            ("none", DanmakuSourceMode.DanmuApi, "Series title (2018) S01E02", 1),
            ("missing series", DanmakuSourceMode.DanmuApi, "Series title (2026) S01E02", 0),
            // 电影绑定来源但没有 ProviderIds：按 id 回读一次，编号对 danmu_api 模式没有影响。
            ("movie", DanmakuSourceMode.DanmuApi, "New work (2025)", 1),
        })
        {
            Test($"Q-015 匹配年份使用当前播放来源和所属剧，父级 {parentKind}，模式 {mode}", () =>
                Run(async (vm, transport) =>
                {
                    vm.Settings.Danmaku.Source = mode;
                    transport.MatchFound = false;
                    var source = transport.Scope("fixture-media");
                    var item = parentKind == "movie" ? Movie() : new EmbyItem
                    {
                        Id = "episode",
                        Name = "Episode title",
                        Type = EmbyItemType.Episode,
                        SeriesId = parentKind == "missing series" ? null : "current-series",
                        SeriesName = "Series title",
                        ParentIndexNumber = 1,
                        IndexNumber = 2,
                        ProductionYear = 2026
                    };
                    source.Bind(item);
                    var parent = new EmbyItem
                    {
                        Id = parentKind == "different series" ? "previous-series" : "current-series",
                        Type = EmbyItemType.Series,
                        ProductionYear = 2001
                    };
                    // 同源同剧且已点名 ProviderIds 时直接采用，不再回读；没有编号的浏览级父条目走回读。
                    if (parentKind == "same") parent.ProviderIds["Imdb"] = "tt1";
                    (parentKind == "different account" ? transport.Scope("other-media") : source).Bind(parent);

                    vm.SwitchForFixture(item, parentKind == "none" ? null : parent);
                    await vm.MatchForFixture(item).WaitAsync(Deadline);
                    Assert.Equal(fileName, transport.MatchFileName);
                    Assert.Equal(mediaReads, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
                    Assert.Equal(0, transport.Calls.Count(r => r.Host == "other-media.invalid"));
                }));
        }
        Test("TMDB 优先：电影按自身编号搜索并直接加载弹幕", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 3;
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "本地译名",
                Type = EmbyItemType.Movie,
                ProductionYear = 2025,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.True(vm.Fetched);
            Assert.Equal(3, vm.Applied.Count);
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(("209867", "1", ""), transport.TmdbSearches[0]);
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Equal(1, transport.Calls.Count(r => r.Path == "/api/v2/comment/40"));
        }));
        Test("TMDB 优先：单集用所属剧编号和集号，标题不一致也能命中", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "本地剧名",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProductionYear = 2001,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(2, vm.Applied.Count);
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(("209867", "0", "2"), transport.TmdbSearches[0]);
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Equal(0, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
        }));
        Test("TMDB 优先：没有父条目时从所属剧读取编号", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.SeriesResponse =
                """{"Id":"current-series","Type":"Series","ProductionYear":2001,"ProviderIds":{"Tmdb":"209867"}}""";
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "本地剧名",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(("209867", "0", "2"), transport.TmdbSearches[0]);
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("跨入口：电影缺 ProviderIds 时回读一次并按 TMDB 编号匹配", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 3;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "本地译名",
                Type = EmbyItemType.Movie,
                ProductionYear = 2025
            };
            source.Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "fixture-media.invalid"
                && r.Path.EndsWith("/Items/movie", StringComparison.Ordinal)));
            Assert.Equal(("209867", "1", ""), transport.TmdbSearches.Single());
            Assert.True(vm.Fetched);
            Assert.Equal(3, vm.Applied.Count);
        }));
        Test("跨入口：电影已有 ProviderIds 时不回读", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "本地译名",
                Type = EmbyItemType.Movie,
                ProductionYear = 2025,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            source.Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(0, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
            Assert.Equal(("209867", "1", ""), transport.TmdbSearches.Single());
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("跨入口：浏览级父剧缺 ProviderIds 时回读补齐 TMDB 编号", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.SeriesResponse =
                """{"Id":"current-series","Type":"Series","Name":"Series title","ProductionYear":2001,"ProviderIds":{"Tmdb":"209867"}}""";
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "本地剧名",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProductionYear = 2001
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
            Assert.Equal(("209867", "0", "2"), transport.TmdbSearches.Single());
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("跨入口：飞牛父剧没有 TMDB 编号时不回读", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            var source = transport.Scope("fixture-media", MediaServerKind.FnNas);
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "剧名",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                Name = "剧名",
                ProductionYear = 2001
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(0, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
            Assert.Equal(0, transport.TmdbSearches.Count);
        }));
        Test("跨入口：单集缺 SeriesName 时用父剧名匹配 danmu_api", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.InitialCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "第 2 集",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                Name = "Series title",
                ProductionYear = 2001,
                ProviderIds = { ["Imdb"] = "tt1" }
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal("Series title (2001) S01E02", transport.MatchFileName);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("跨入口：无父条目时回读所属剧名补进 danmu_api 文件名", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.SeriesResponse =
                """{"Id":"current-series","Type":"Series","Name":"Series title","ProductionYear":2001}""";
            transport.InitialCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "第 2 集",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
            Assert.Equal("Series title (2001) S01E02", transport.MatchFileName);
            Assert.True(vm.Fetched);
        }));
        Test("续作换名：按季条目的正式片名认作品，不要求候选写「第 2 季」", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            // 弹弹play 的候选按作品分条：上一季、剧场版、本季各自一条，本季那条没有季号标记。
            transport.TmdbAnimeRows = JsonSerializer.Serialize(new
            {
                hasMore = false,
                animes = new object[]
                {
                    new { animeId = 1L, animeTitle = "Series title", episodes = new[] { new { episodeId = 11, episodeTitle = "第1话 first" } } },
                    new { animeId = 2L, animeTitle = "Another work", episodes = new[] { new { episodeId = 21, episodeTitle = "第1话 other" } } },
                    new { animeId = 3L, animeTitle = "Sequel title", episodes = new[] { new { episodeId = 30, episodeTitle = "第1话 sequel" } } },
                }
            });
            transport.SeasonsResponse =
                """{"Items":[{"Id":"season-2","Type":"Season","IndexNumber":2,"Name":"Sequel title"}],"TotalRecordCount":1}""";
            transport.NewCount = 5;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "Series title",
                ParentIndexNumber = 2,
                IndexNumber = 1,
                ProductionYear = 2025
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProductionYear = 2018,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.True(vm.Fetched);
            Assert.Equal(30L, vm.DandanEpisode?.EpisodeId);
            Assert.Equal(5, vm.Applied.Count);
            Assert.Equal(1, transport.Calls.Count(r => r.Path.EndsWith("/Items", StringComparison.Ordinal)
                && r.Query.Contains("ParentId=current-series", StringComparison.Ordinal)));
        }));
        Test("首播日期：面板默认留空，只有点自动填充才取条目首播（续季取季条目）", () => Run(async (vm, transport) =>
        {
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProductionYear = 2018,
                PremiereDate = new DateTimeOffset(2018, 10, 4, 0, 0, 0, TimeSpan.Zero)
            };
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "Series title",
                ParentIndexNumber = 2,
                IndexNumber = 1
            };
            var source = transport.Scope("fixture-media");
            source.Bind(item);
            source.Bind(parent);
            transport.SeasonsResponse =
                """{"Items":[{"Id":"season-2","Type":"Season","IndexNumber":2,"Name":"Sequel title","PremiereDate":"2025-07-05T00:00:00.0000000Z"}],"TotalRecordCount":1}""";
            vm.SwitchForFixture(item, parent);
            Assert.Equal("2025-07-05", await vm.DanmakuEntryAirDateAsync());

            // 季条目没有首播日期时不拿上一季的日期去筛这一季（青之箱第 2 季就是这样）。
            transport.SeasonsResponse =
                """{"Items":[{"Id":"season-2","Type":"Season","IndexNumber":2,"Name":"第 2 季"}],"TotalRecordCount":1}""";
            var another = new EmbyItem
            {
                Id = "episode-2",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "other-series",
                SeriesName = "Series title",
                ParentIndexNumber = 2,
                IndexNumber = 2
            };
            source.Bind(another);
            var otherParent = new EmbyItem
            {
                Id = "other-series",
                Type = EmbyItemType.Series,
                ProductionYear = 2018,
                PremiereDate = new DateTimeOffset(2018, 10, 4, 0, 0, 0, TimeSpan.Zero),
                ProviderIds = { ["Imdb"] = "tt2" }
            };
            source.Bind(otherParent);
            vm.SwitchForFixture(another, otherParent);
            Assert.Equal("", await vm.DanmakuEntryAirDateAsync());
            Assert.Null(typeof(DanmakuSession).GetProperty("SearchAirDate",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        }));
        Test("TMDB 优先：编号候选季标记对不上时回退标题搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            transport.DandanTitleMatch = ("Series title", "Series title 第二季", 10);
            transport.InitialCount = 2;
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "Series title",
                ParentIndexNumber = 2,
                IndexNumber = 2
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(("209867", "0", "2"), transport.TmdbSearches[0]);
            Assert.Equal(1, transport.Calls.Count(r => r.Query.Contains("anime=Series%20title", StringComparison.Ordinal)));
            Assert.Equal(1, transport.Calls.Count(r => r.Path == "/api/v2/comment/10"));
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("单字片名：电影仍按 TMDB 编号自动匹配", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            transport.TmdbCommentCount = 3;
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "她",
                Type = EmbyItemType.Movie,
                ProductionYear = 2013,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.True(vm.Fetched);
            Assert.Equal(3, vm.Applied.Count);
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(("209867", "1", ""), transport.TmdbSearches[0]);
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
        }));
        Test("单字片名：danmu_api 仍按文件名自动匹配", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.InitialCount = 2;
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "第1集",
                Type = EmbyItemType.Episode,
                SeriesName = "K",
                ParentIndexNumber = 1,
                IndexNumber = 1,
                ProductionYear = 2012
            };
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal("K (2012) S01E01", transport.MatchFileName);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
        }));
        Test("单字片名：没有 TMDB 编号时不发弹弹play标题搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            var item = new EmbyItem { Id = "movie", Name = "她", Type = EmbyItemType.Movie, ProductionYear = 2013 };
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.False(vm.Fetched);
            Assert.Equal(0, transport.TmdbSearches.Count);
            Assert.Equal(0, transport.Calls.Count(r => r.Path == "/api/v2/search/episodes"));
        }));
        Test("TMDB 面板：电影编号与类型可从当前条目预填", () => Run((vm, transport) =>
        {
            vm.SwitchForFixture(new EmbyItem
            {
                Id = "movie",
                Type = EmbyItemType.Movie,
                ProviderIds = { ["Tmdb"] = "209867" }
            });
            Assert.True(vm.DanmakuSearchIsMovie);
            Assert.Equal(new DandanPlayTmdbId(209867, true), vm.DanmakuSearchTmdb!.Value);
            Assert.Equal(0, transport.Calls.Count);
            return Task.CompletedTask;
        }));
        Test("TMDB 面板：单集只预填同源同剧父条目的编号", () => Run((vm, transport) =>
        {
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                ProviderIds = { ["Tmdb"] = "999999" }
            };
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            source.Bind(item);
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            Assert.False(vm.DanmakuSearchIsMovie);
            Assert.Equal(new DandanPlayTmdbId(209867, false), vm.DanmakuSearchTmdb!.Value);
            parent.Id = "other-series";
            Assert.Null(vm.DanmakuSearchTmdb);
            parent.Id = "current-series";
            transport.Scope("another-media").Bind(parent);
            Assert.Null(vm.DanmakuSearchTmdb);
            Assert.Equal(0, transport.Calls.Count);
            return Task.CompletedTask;
        }));
        Test("TMDB 面板：没有来源身份的父剧不当作同源预填", () => Run((vm, transport) =>
        {
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem { Id = "episode", Type = EmbyItemType.Episode, SeriesId = "series" };
            source.Bind(item);
            vm.SwitchForFixture(item,
                new EmbyItem { Id = "series", Type = EmbyItemType.Series, ProviderIds = { ["Tmdb"] = "209867" } });
            Assert.Null(vm.DanmakuSearchTmdb);
            Assert.Equal(0, transport.Calls.Count);
            return Task.CompletedTask;
        }));
        foreach (var isMovie in new[] { false, true })
            Test($"TMDB 面板：显式编号覆盖当前条目且类型随输入 isMovie={isMovie}", () => Run(async (vm, transport) =>
            {
                vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                transport.TmdbAnimeTitle = "Explicit work";
                vm.SwitchForFixture(new EmbyItem
                {
                    Id = "movie",
                    Name = "Current work",
                    Type = EmbyItemType.Movie,
                    ProviderIds = { ["Tmdb"] = "209867" }
                });
                var result = await vm.SearchDanmakuAsync("Current work", "7", null, null, DanmakuSource.DandanPlay,
                    tmdb: new(123456, isMovie), preferCurrentTmdb: false).WaitAsync(Deadline);
                Assert.Equal(1, result.Episodes.Count);
                Assert.Equal(("123456", isMovie ? "1" : "0", "7"), transport.TmdbSearches.Single());
                Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            }));
        Test("TMDB 面板：用户清空已有编号后按当前标题搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.DandanTitleMatch = ("Current work", "Current work", 10);
            vm.SwitchForFixture(new EmbyItem
            {
                Id = "movie",
                Name = "Current work",
                Type = EmbyItemType.Movie,
                ProviderIds = { ["Tmdb"] = "209867" }
            });
            var result = await vm.SearchDanmakuAsync("Current work", "1", null, null, DanmakuSource.DandanPlay,
                tmdb: null, preferCurrentTmdb: false).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal(0, transport.TmdbSearches.Count);
            Assert.Equal(1, transport.Calls.Count(r => r.Query.Contains("anime=Current%20work", StringComparison.Ordinal)));
        }));
        Test("TMDB 面板：自部署调用忽略显式编号", () => Run(async (vm, transport) =>
        {
            vm.SwitchForFixture(new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie });
            var result = await vm.SearchDanmakuAsync("New work", null, 2, new DanmakuAirDate(2024),
                DanmakuSource.DanmuApi, tmdb: new(123456, true), preferCurrentTmdb: false).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal(0, transport.TmdbSearches.Count);
            Assert.True(transport.Calls.All(r => !r.Query.Contains("tmdb", StringComparison.OrdinalIgnoreCase)));
        }));
        Test("合并搜索：两个来源都查询，候选各自带回来源", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            transport.TmdbAnimeTitle = "Dandan work";
            vm.SwitchForFixture(new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie });
            var batches = await vm.SearchDanmakuSourcesAsync("New work", "7", null, null, new(209867, true))
                .WaitAsync(Deadline);
            Assert.Equal(2, batches.Count);
            Assert.Equal(DanmakuSource.DandanPlay, batches[0].Source);
            Assert.Equal(40L, batches[0].Result.Episodes.Single().EpisodeId);
            Assert.Equal(DanmakuSource.DanmuApi, batches[1].Source);
            Assert.Equal(20L, batches[1].Result.Episodes.Single().EpisodeId);
            Assert.Equal(("209867", "1", "7"), transport.TmdbSearches.Single());
            Assert.Contains("弹弹play 按 TMDB 编号找到 1 个剧集", vm.DanmakuStatus);
            Assert.Contains("danmu_api 找到 1 个剧集", vm.DanmakuStatus);
            Assert.Contains("请选择与当前视频对应的一项", vm.DanmakuStatus);
        }));
        Test("合并搜索：一个来源失败时保留另一来源的候选并写明失败来源", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            transport.TmdbStatus = HttpStatusCode.TooManyRequests;
            vm.SwitchForFixture(new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie });
            var batches = await vm.SearchDanmakuSourcesAsync("New work", "7", null, null, new(209867, true))
                .WaitAsync(Deadline);
            Assert.Equal(1, batches.Count);
            Assert.Equal(DanmakuSource.DanmuApi, batches[0].Source);
            Assert.Contains("弹弹play：", vm.DanmakuStatus);
            Assert.Contains("danmu_api 找到 1 个剧集", vm.DanmakuStatus);
        }));
        Test("合并搜索：单来源模式只查询这一个来源", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Dandan work";
            vm.SwitchForFixture(new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie });
            var batches = await vm.SearchDanmakuSourcesAsync("New work", null, null, null, new(209867, true))
                .WaitAsync(Deadline);
            Assert.Equal(1, batches.Count);
            Assert.Equal(DanmakuSource.DandanPlay, batches[0].Source);
            Assert.Equal(("209867", "1", ""), transport.TmdbSearches.Single());
            Assert.Equal(0, transport.Calls.Count(r => r.Path == "/api/v2/search/anime"));
            Assert.Contains("弹弹play 按 TMDB 编号找到 1 个剧集", vm.DanmakuStatus);
        }));
        Test("合并搜索：换片后合并结果不再回填", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            transport.HoldSearch = () => { reached.TrySetResult(); return release.Task; };
            vm.SwitchForFixture(new EmbyItem { Id = "old-movie", Name = "Old work", Type = EmbyItemType.Movie });
            var search = vm.SearchDanmakuSourcesAsync("Original work", null, null, null, null);
            await reached.Task.WaitAsync(Deadline);
            vm.SwitchForFixture(new EmbyItem { Id = "new-movie", Name = "New work", Type = EmbyItemType.Movie });
            release.TrySetResult();
            Assert.Equal(0, (await search.WaitAsync(Deadline)).Count);
        }));
        Test("Q-016 手动搜索官方：电影按 TMDB 编号和集数，不再发标题", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "本地译名",
                Type = EmbyItemType.Movie,
                ProductionYear = 2025,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            vm.SwitchForFixture(item);
            var result = await vm.SearchDanmakuAsync("本地译名", "2", DanmakuSource.DandanPlay).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal(("209867", "1", "2"), transport.TmdbSearches.Single());
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Contains("TMDB", vm.DanmakuStatus);
        }));
        Test("Q-016 手动搜索官方：单集用所属剧 TMDB 编号和集数", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbAnimeTitle = "Localized work";
            var source = transport.Scope("fixture-media");
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "Episode title",
                Type = EmbyItemType.Episode,
                SeriesId = "current-series",
                SeriesName = "本地剧名",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };
            source.Bind(item);
            var parent = new EmbyItem
            {
                Id = "current-series",
                Type = EmbyItemType.Series,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            source.Bind(parent);
            vm.SwitchForFixture(item, parent);
            var result = await vm.SearchDanmakuAsync("本地剧名", "2", DanmakuSource.DandanPlay).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal(("209867", "0", "2"), transport.TmdbSearches.Single());
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Equal(0, transport.Calls.Count(r => r.Host == "fixture-media.invalid"));
        }));
        Test("Q-016 手动搜索官方：没有 TMDB 编号时回退标题与集数", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            var item = new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie };
            vm.SwitchForFixture(item);
            await vm.SearchDanmakuAsync("New work", "2", DanmakuSource.DandanPlay).WaitAsync(Deadline);
            Assert.Equal(0, transport.TmdbSearches.Count);
            Assert.Equal(1, transport.Calls.Count(r =>
                r.Query.Contains("anime=New%20work", StringComparison.Ordinal)
                && r.Query.Contains("episode=2", StringComparison.Ordinal)));
        }));
        Test("Q-016 手动搜索官方：TMDB 编号没有结果也不改发标题", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "本地译名",
                Type = EmbyItemType.Movie,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            vm.SwitchForFixture(item);
            var result = await vm.SearchDanmakuAsync("本地译名", null, DanmakuSource.DandanPlay).WaitAsync(Deadline);
            Assert.Equal(0, result.Episodes.Count);
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Contains("TMDB", vm.DanmakuStatus);
        }));
        Test("Q-016 手动搜索 danmu_api：仍按标题与集数，不发 TMDB", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie };
            transport.AnimeStartDate = "2024-04-07";
            vm.SwitchForFixture(item);
            var result = await vm.SearchDanmakuAsync("New work", null, DanmakuSource.DanmuApi).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal("2024-04-07", result.Episodes[0].AirDate);
            Assert.Equal(0, transport.TmdbSearches.Count);
            Assert.Equal(1, transport.Calls.Count(r =>
                r.Path == "/api/v2/search/episodes" && r.Host == "old-danmaku.invalid"
                && r.Query.Contains("anime=New%20work", StringComparison.Ordinal)));
            Assert.Equal(1, transport.Calls.Count(r =>
                r.Path == "/api/v2/search/anime" && r.Host == "old-danmaku.invalid"
                && r.Query.Contains("keyword=New%20work", StringComparison.Ordinal)));
        }));
        Test("Q-016 手动搜索 danmu_api：季与首播日期筛选并显示首播日期", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie };
            transport.AnimeStartDate = "2024-04-07";
            vm.SwitchForFixture(item);
            var result = await vm.SearchDanmakuAsync("New work", null, 2, new DanmakuAirDate(2024, 4, 7),
                DanmakuSource.DanmuApi).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal(2, result.Episodes[0].Season);
            Assert.Equal("2024-04-07", result.Episodes[0].AirDate);
            Assert.Equal(1, transport.Calls.Count(r =>
                r.Path == "/api/v2/search/anime" && r.Query.Contains("season=2", StringComparison.Ordinal)));
        }));
        Test("Q-016 手动搜索 danmu_api：首播日期筛空时保留结果并标记忽略日期", () => Run(async (vm, transport) =>
        {
            var item = new EmbyItem { Id = "movie", Name = "New work", Type = EmbyItemType.Movie };
            transport.AnimeStartDate = "2024-04-07";
            vm.SwitchForFixture(item);
            var result = await vm.SearchDanmakuAsync("New work", null, null, new DanmakuAirDate(2025),
                DanmakuSource.DanmuApi).WaitAsync(Deadline);
            // 自动填入的首播日期常是整部剧的首播：筛空时退回不带日期重算，状态里说明日期没参与。
            Assert.Equal(1, result.Episodes.Count);
            Assert.True(result.AirDateIgnored);
            Assert.Contains("已忽略日期", vm.DanmakuStatus);
        }));
        Test("Q-016 手动搜索官方：改写标题后按输入标题搜索，不再用当前条目编号", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.DandanTitleMatch = ("Other work", "Other work", 10);
            transport.InitialCount = 2;
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "本地译名",
                Type = EmbyItemType.Movie,
                ProductionYear = 2025,
                ProviderIds = { ["Tmdb"] = "209867" }
            };
            vm.SwitchForFixture(item);
            var result = await vm.SearchDanmakuAsync("Other work", "1", DanmakuSource.DandanPlay).WaitAsync(Deadline);
            Assert.Equal(1, result.Episodes.Count);
            Assert.Equal(0, transport.TmdbSearches.Count);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "api.dandanplay.net"
                && r.Query.Contains("anime=Other%20work", StringComparison.Ordinal)));
        }));
        Test("SUPP 中途扩充来源：单来源改合并时补匹配新增来源并保留原选择", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.AutoMatch = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.InitialCount = 2;
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(2, vm.Applied.Count);

            vm.Settings.Danmaku.AutoMatch = true;
            transport.DandanTitleMatch = ("New work", "New work", 40);
            transport.TmdbCommentCount = 3;
            vm.ChangeSourceForFixture(DanmakuSourceMode.Both);
            await UntilAsync(() => vm.DandanEpisode is not null).WaitAsync(Deadline);
            Assert.Equal(40L, vm.DandanEpisode?.EpisodeId);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            Assert.Equal(5, vm.Applied.Count);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "old-danmaku.invalid"
                && r.Path == "/api/v2/match"));
        }));
        Test("SUPP 中途扩充来源：自动匹配关闭时只重载保留来源，不补匹配新来源", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.AutoMatch = false;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            transport.InitialCount = 2;
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(2, vm.Applied.Count);

            vm.ChangeSourceForFixture(DanmakuSourceMode.Both);
            await UntilAsync(() => vm.CustomEpisode?.EpisodeId == 10 && vm.Applied.Count == 2).WaitAsync(Deadline);
            Assert.Null(vm.DandanEpisode);
            Assert.Equal(0, transport.Calls.Count(r => r.Host == "api.dandanplay.net"));
        }));
        Test("SUPP 中途收缩来源：合并改单来源只重载保留来源，不补匹配被移除来源", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.AutoMatch = true;
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            transport.InitialCount = 2;
            transport.TmdbCommentCount = 3;
            transport.DandanTitleMatch = ("New work", "New work", 40);
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(40L, vm.DandanEpisode?.EpisodeId);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);
            var dandanSearches = transport.Calls.Count(r => r.Host == "api.dandanplay.net");

            vm.ChangeSourceForFixture(DanmakuSourceMode.DanmuApi);
            await UntilAsync(() => vm.CustomEpisode?.EpisodeId == 10 && vm.DandanEpisode is null).WaitAsync(Deadline);
            Assert.Equal(dandanSearches, transport.Calls.Count(r => r.Host == "api.dandanplay.net"));
        }));
        Test("错误分类：编号通道限流后不再发标题搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbStatus = HttpStatusCode.TooManyRequests;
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
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Contains("受限", vm.DanmakuStatus);
        }));
        Test("错误分类：编号通道鉴权失败后不再发标题搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbStatus = HttpStatusCode.Unauthorized;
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
            Assert.Equal(2, transport.TmdbSearches.Count);
            Assert.Equal(0, transport.Calls.Count(r => r.Query.Contains("anime=", StringComparison.Ordinal)));
            Assert.Contains("鉴权", vm.DanmakuStatus);
        }));
        Test("错误分类：其它编号错误仍回退标题搜索", () => Run(async (vm, transport) =>
        {
            vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            transport.TmdbStatus = HttpStatusCode.BadGateway;
            transport.DandanTitleMatch = ("New work", "New work", 10);
            transport.InitialCount = 2;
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
            Assert.Equal(1, transport.TmdbSearches.Count);
            Assert.Equal(1, transport.Calls.Count(r => r.Host == "api.dandanplay.net"
                && r.Query.Contains("anime=New%20work", StringComparison.Ordinal)));
            Assert.True(vm.Fetched);
            Assert.Equal(2, vm.Applied.Count);
        }));
    }

    private static void RegisterMatchNoticeWorkflows()
    {
        Test("danmu_api：播放中单独打开自动匹配后立即开始匹配", () => Run(async (vm, transport) =>
        {
            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
            vm.Settings.Danmaku.Show = true;
            vm.SwitchForFixture(Movie());
            Assert.Equal(0, transport.Calls.Count);

            vm.ChangeAutoMatchForFixture(true);
            Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/match"));
            await UntilAsync(() => vm.MatchNotices.Count == 1).WaitAsync(Deadline);
            vm.ChangeAutoMatchForFixture(true);
            Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/match"));
            Assert.Contains("手动搜索", vm.MatchNotices.Single());
        }));

        Test("danmu_api：弹幕图层稍后就绪并读回空库时保留失败原因", () => Run(async (vm, transport) =>
        {
            transport.InitialCount = 0;
            transport.AlternateEmpty = true;
            vm.Settings.Danmaku.Show = true;
            var item = Movie();
            vm.HandshakeSwitchForFixture(item, sameWindow: false);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            var result = vm.DanmakuStatus;
            Assert.Contains("没有弹幕", result);
            Assert.Equal(1, vm.MatchNotices.Count);
            vm.ReadyForFixture(1);
            await UntilAsync(() => vm.Host.Commands.OfType<DanmakuCommand.Commit>().Any());
            vm.ConfirmLastCommitForFixture(0);
            Assert.Equal(result, vm.DanmakuStatus);
            Assert.Equal(1, vm.MatchNotices.Count);
        }));

        Test("danmu_api：匹配失败后首次开启弹幕显示会补发一次提示", () => Run(async (vm, transport) =>
        {
            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
            vm.Settings.Danmaku.Show = false;
            var item = Movie();
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.Equal(0, vm.MatchNotices.Count);
            vm.ChangeDanmakuShownForFixture(true);
            Assert.Contains("手动搜索", vm.MatchNotices.Single());
            vm.ChangeDanmakuShownForFixture(false);
            vm.ChangeDanmakuShownForFixture(true);
            Assert.Equal(1, vm.MatchNotices.Count);
        }));

        Test("danmu_api：独占首片的匹配失败等当前文件就绪后通知一次", () => Run(async (vm, transport) =>
        {
            vm.HeadlessPlayback = true;
            vm.Settings.Danmaku.Show = true;
            transport.MatchFound = false;
            transport.EmptyEpisodeSearch = true;
            var item = Movie();
            vm.HandshakeSwitchForFixture(item, sameWindow: false);
            await vm.MatchForFixture(item).WaitAsync(Deadline);

            Assert.False(vm.Host.Commands.OfType<DanmakuCommand.ShowText>().Any());
            vm.ReadyForFixture(1);
            vm.ReadyForFixture(1);
            Assert.Contains("手动搜索", vm.Host.Commands.OfType<DanmakuCommand.ShowText>().Single().Message);
        }));
    }

    private static void RegisterEmptyMatchWorkflows()
    {
        foreach (var (series, season, year) in new[] { ("城市短片", 0, 2025), ("海潮档案", 1, 2021), ("青之箱", 2, 2026) })
        {
            Test($"切换 danmu_api 后按作品、季集找有弹幕的平台：{series}", () => Run(async (vm, transport) =>
            {
                var movie = season == 0;
                var item = movie ? Movie(series) : new EmbyItem
                {
                    Id = "episode",
                    Name = "单集标题",
                    Type = EmbyItemType.Episode,
                    SeriesName = series,
                    ParentIndexNumber = season,
                    IndexNumber = 7,
                    ProductionYear = year
                };
                var work = season > 1 ? $"{series} 第二季" : series;
                var episode = movie ? "正片" : "第07集";
                transport.MatchAnimeTitle = $"{work}({year})【动画】from first";
                transport.MatchEpisodeTitle = episode;
                transport.DanmuApiSearchRows =
                [
                    new(40, movie ? $"{series}({year - 1})" : $"{series} 第三季", episode, 4),
                    new(10, transport.MatchAnimeTitle, episode, 1),
                    new(20, $"{work}({year}) from second", episode, 2),
                    new(30, $"{work}({year}) from third", episode, 3)
                ];
                transport.InitialCount = transport.AlternateCount = 0;
                transport.NewCount = 2;

                vm.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                vm.SwitchForFixture(item);
                Assert.Equal(0, transport.Calls.Count);
                vm.Settings.Danmaku.AutoMatch = true;
                vm.ChangeSourceForFixture(DanmakuSourceMode.DanmuApi);
                await UntilAsync(() => vm.Host.Commands.OfType<DanmakuCommand.Chunk>().Any()
                    || vm.Candidates.Count > 0 || vm.MatchNotices.Count > 0);

                Assert.Equal(30L, vm.CustomEpisode?.EpisodeId);
                Assert.Equal(2, vm.Applied.Count);
                Assert.Equal(0, vm.MatchNotices.Count);
                Assert.Equal(1, transport.Calls.Count(call => call.Path == "/api/v2/match"));
                Assert.True(transport.Calls.Where(call => call.Path.Contains("/comment/", StringComparison.Ordinal))
                    .Select(call => call.Path).SequenceEqual(["/api/v2/comment/10", "/api/v2/comment/20", "/api/v2/comment/30"]));
            }));
        }

        Test("从两者合并改为只有空弹幕的来源后，自动匹配给出手动恢复提示", () => Run(async (vm, transport) =>
        {
            var item = Movie();
            vm.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            transport.DandanTitleMatch = (item.Name, item.Name, 40);
            transport.TmdbCommentCount = 3;
            transport.MatchAnimeTitle = item.Name;
            transport.InitialCount = 0;
            transport.AlternateAnimeTitle = "不相关的作品";
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(3, vm.Applied.Count);
            Assert.Equal(10L, vm.CustomEpisode?.EpisodeId);

            var previousNotices = vm.MatchNotices.Count;
            vm.Settings.Danmaku.AutoMatch = true;
            vm.ChangeSourceForFixture(DanmakuSourceMode.DanmuApi);
            await UntilAsync(() => vm.MatchNotices.Count > previousNotices);

            Assert.Null(vm.DandanEpisode);
            Assert.Equal(0, vm.Applied.Count);
            Assert.Equal(previousNotices + 1, vm.MatchNotices.Count);
            Assert.Contains("danmu_api", vm.MatchNotices.Last());
            vm.ConfirmLastCommitForFixture(0);
            Assert.Contains("手动", vm.DanmakuStatus);
        }));

        foreach (var show in new[] { true, false })
        {
            Test($"自动匹配到空弹幕库，图层回执后仍可看到手动恢复入口：显示={show}", () => Run(async (vm, transport) =>
            {
                var item = Movie("冬日纪事");
                vm.Settings.Danmaku.Show = show;
                transport.MatchAnimeTitle = item.Name;
                transport.EmptyEpisodeSearch = true;
                transport.InitialCount = 0;
                vm.SwitchForFixture(item);
                await vm.MatchForFixture(item).WaitAsync(Deadline);

                Assert.True(vm.Fetched);
                Assert.Equal(0, vm.Applied.Count);
                Assert.Contains("手动", vm.DanmakuStatus);
                vm.ConfirmLastCommitForFixture(0);
                vm.ConfirmLastCommitForFixture(0);
                Assert.Contains("手动", vm.DanmakuStatus);
                Assert.Equal(show ? 1 : 0, vm.MatchNotices.Count);
                if (show) Assert.Contains("danmu_api", vm.MatchNotices.Single());
            }));
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Deadline;
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10).ConfigureAwait(true);
        Assert.True(condition(), "等待弹幕状态超时");
    }

    private static void Run(Func<DanmakuSessionTestFixture, MatchTransport, Task> test)
    {
        using var context = new FifoContext();
        var settings = new AppSettings
        {
            Danmaku = new()
            {
                Enabled = true,
                AutoMatch = false,
                Source = DanmakuSourceMode.DanmuApi,
                DanmuApiBaseUrl = "https://old-danmaku.invalid/"
            }
        };
        using var transport = new MatchTransport(settings);
        using var client = new DandanPlayClient(settings, Path.Combine(Program.OutputRoot, Guid.NewGuid().ToString("N")),
            transport, credentials: new DanmakuFixture.FakeCredentials());
        using var vm = new DanmakuSessionTestFixture(client, settings);
        context.InvokeAsync(async () =>
        {
            await test(vm, transport);
            return true;
        }).WaitAsync(Deadline).GetAwaiter().GetResult();
    }

    private static async Task SupersedeZeroAsync(DanmakuSessionTestFixture vm, MatchTransport transport, string race,
        int newCount, bool afterFallbackSearch, bool beforeComments = false)
    {
        var item = Movie("Original work");
        vm.SwitchForFixture(item);
        transport.NewCount = newCount;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Hold()
        {
            reached.TrySetResult();
            return release.Task;
        }

        if (beforeComments) vm.ClearHook = Hold;
        else if (afterFallbackSearch) transport.HoldSearch = Hold;
        else vm.PresentHook = Hold;
        var old = vm.MatchForFixture(item);
        try
        {
            await reached.Task.WaitAsync(Deadline);
            vm.ClearHook = vm.PresentHook = null;
            if (race == "换片") vm.SwitchForFixture(Movie());
            else if (race == "换连接") vm.ChangeConnectionForFixture("https://new-danmaku.invalid/");

            var replacement = race == "手动搜索"
                ? vm.SearchDanmakuAsync("Manual work", null, DanmakuSource.DanmuApi)
                : vm.LoadDanmakuAsync(Replacement, DanmakuSource.DanmuApi);
            if (!afterFallbackSearch) await replacement.WaitAsync(Deadline);
            var status = vm.DanmakuStatus;
            release.TrySetResult();
            await Task.WhenAll(old, replacement).WaitAsync(Deadline);
            if (race == "手动搜索") Assert.Contains("没有找到对应剧集", vm.DanmakuStatus);
            else
            {
                if (afterFallbackSearch) Assert.Contains("New work", vm.DanmakuStatus);
                else Assert.Equal(status, vm.DanmakuStatus);
                Assert.Equal(Math.Max(0, newCount), vm.Applied.Count);
                Assert.Equal(newCount >= 0, vm.Fetched);
                Assert.Equal(newCount >= 0 ? 30L : (long?)null, vm.CustomEpisode?.EpisodeId);
            }
            Assert.Equal(0, vm.Candidates.Count);
            Assert.Equal(afterFallbackSearch ? 1 : 0, transport.Calls.Count(r => r.Path == "/api/v2/search/episodes"
                && r.Query.Contains("Original%20work", StringComparison.Ordinal)));
            Assert.Equal(0, transport.Calls.Count(r => r.Path.EndsWith("/comment/20", StringComparison.Ordinal)));
        }
        finally
        {
            release.TrySetResult();
            await old.WaitAsync(Deadline);
        }
    }

    private static EmbyItem Movie(string name = "New work") =>
        new() { Id = name, Name = name, Type = EmbyItemType.Movie, ProductionYear = 2025 };

    private sealed class MatchTransport : HttpMessageHandler
    {
        private static readonly BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly HttpMessageHandler _media;
        internal EmbySession Session { get; }
        internal Func<Task>? HoldSearch { get; set; }
        internal int InitialCount { get; set; }
        internal int AlternateCount { get; set; } = 2;
        internal int NewCount { get; set; }
        internal bool MatchFound { get; set; } = true;
        internal bool AlternateEmpty { get; set; }
        internal bool SearchHasMore { get; set; }
        internal string? MatchAnimeTitle { get; set; }
        internal string MatchEpisodeTitle { get; set; } = "Selected";
        internal IReadOnlyList<DandanPlayEpisode>? DanmuApiMatchRows { get; set; }
        internal string? AlternateEpisodeTitle { get; set; }
        internal bool EmptyDanmuApiNumberedSearch { get; set; }
        internal string? MatchFileName { get; private set; }
        internal string? TmdbAnimeTitle { get; set; }
        internal HttpStatusCode? TmdbStatus { get; set; }
        internal int? OfficialTitleErrorCode { get; set; }
        internal string AnimeStartDate { get; set; } = "";
        internal long TmdbEpisodeId { get; set; } = 40;
        internal int TmdbCommentCount { get; set; } = 3;
        internal (string QueryTitle, string AnimeTitle, long EpisodeId)? DandanTitleMatch { get; set; }
        internal string? AlternateAnimeTitle { get; set; }
        internal IReadOnlyList<DandanPlayEpisode>? DanmuApiSearchRows { get; set; }
        /// <summary>TMDB 编号通道的原始响应；多作品候选（续作换名）没法用单条标题表达。</summary>
        internal string? TmdbAnimeRows { get; set; }
        internal string? TmdbEpisodeRows { get; set; }
        internal HttpStatusCode? TmdbCatalogStatus { get; set; }
        internal string? DandanTitleCatalog { get; set; }
        internal bool EmptyEpisodeSearch { get; set; }
        /// <summary>季列表：续作换名的线索就在这里。</summary>
        internal string SeasonsResponse { get; set; } = """{"Items":[],"TotalRecordCount":0}""";
        internal string SeriesResponse { get; set; } =
            """{"Id":"current-series","Type":"Series","ProductionYear":2018}""";
        internal string MovieResponse { get; set; } =
            """{"Id":"movie","Type":"Movie","ProductionYear":2025,"ProviderIds":{"Tmdb":"209867"}}""";
        internal List<(string Id, string Type, string Episode)> TmdbSearches { get; } = [];
        internal ConcurrentQueue<(string Host, string Path, string Query)> Calls { get; } = new();

        internal MatchTransport(AppSettings settings)
        {
            _media = new MediaTransport(Calls, () => SeriesResponse, () => MovieResponse, () => SeasonsResponse);
            Session = (EmbySession)Activator.CreateInstance(typeof(EmbySession), Members, null,
                [settings, null, new CredentialVault(new NoSecrets()), new DeviceIdentity("anonymous", "fixture", "fixture", "0"), _media], null)!;
        }

        internal EmbySessionScope Scope(string name, MediaServerKind kind = MediaServerKind.Emby)
        {
            var account = new AccountProfile { Id = "anonymous", Username = "anonymous" };
            var server = new ServerProfile { Id = name, Name = name, Url = $"https://{name}.invalid/", Accounts = [account] };
            var connection = new EmbyConnection(new Uri(server.Url), "placeholder-only", "anonymous", "anonymous", name, Session.Device)
            { ServerKind = kind };
            var http = (EmbyHttp)typeof(EmbySession).GetField("_http", Members)!.GetValue(Session)!;
            var identityType = typeof(EmbySessionScope).GetNestedType("Identity", BindingFlags.NonPublic)!;
            var identity = Activator.CreateInstance(identityType, Members | BindingFlags.Public, null, [new EmbyClient(http, connection), server, account], null)!;
            var scope = (EmbySessionScope)Activator.CreateInstance(typeof(EmbySessionScope), Members, null, [Session, identity], null)!;
            var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", Members)!.GetValue(Session)!;
            sources.Add(scope.Key, scope);
            return scope;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Calls.Enqueue((uri.Host, uri.AbsolutePath, uri.Query));
            switch (uri.AbsolutePath)
            {
                case "/api/v2/match":
                    using (var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)))
                        MatchFileName = json.RootElement.GetProperty("fileName").GetString();
                    var matchTitle = System.Text.RegularExpressions.Regex.Replace(MatchFileName ?? "",
                        @" S\d+E\d+$", "");
                    matchTitle = System.Text.RegularExpressions.Regex.Replace(matchTitle, @" \(\d{4}\)$", "");
                    var matchRows = DanmuApiMatchRows ?? [new(10, MatchAnimeTitle ?? matchTitle, MatchEpisodeTitle)];
                    return Reply(MatchFound
                        ? JsonSerializer.Serialize(new
                        {
                            isMatched = true,
                            matches = matchRows.Select(row => new
                            { episodeId = row.EpisodeId, animeTitle = row.AnimeTitle, episodeTitle = row.EpisodeTitle })
                        })
                        : """{"isMatched":false}""");
                case "/api/v2/search/anime":
                    if (DanmuApiSearchRows is { } works)
                        return Reply(JsonSerializer.Serialize(new
                        {
                            animes = works.DistinctBy(row => row.AnimeId).Select(row =>
                                new { animeId = row.AnimeId, animeTitle = row.AnimeTitle, startDate = AnimeStartDate })
                        }));
                    var metadataQuery = Query(uri);
                    return Reply(JsonSerializer.Serialize(new
                    {
                        animes = new[]
                        {
                            new
                            {
                                animeId = 5L,
                                animeTitle = metadataQuery.GetValueOrDefault("keyword", ""),
                                startDate = AnimeStartDate
                            }
                        }
                    }));
                case "/api/v2/search/episodes":
                    var query = Query(uri);
                    if (query.TryGetValue("tmdbId", out var tmdbId))
                    {
                        TmdbSearches.Add((tmdbId, query.GetValueOrDefault("tmdbIdType", ""), query.GetValueOrDefault("episode", "")));
                        if (TmdbStatus is { } status) return new(status);
                        if (!query.ContainsKey("episode") && TmdbCatalogStatus is { } catalogStatus) return new(catalogStatus);
                        if (EmptyEpisodeSearch && query.ContainsKey("episode")) return Reply("""{"animes":[]}""");
                        return Reply((query.ContainsKey("episode") ? TmdbEpisodeRows : null) ?? TmdbAnimeRows
                            ?? (TmdbAnimeTitle is { } tmdbTitle
                                ? Row(tmdbTitle, TmdbEpisodeId, "第2话")
                                : """{"animes":[]}"""));
                    }
                    var title = query.GetValueOrDefault("anime", "");
                    if (uri.Host == "api.dandanplay.net" && OfficialTitleErrorCode is { } errorCode)
                        return Reply(JsonSerializer.Serialize(new
                        {
                            success = false,
                            errorCode,
                            errorMessage = "anonymous-title-error-marker"
                        }));
                    if (uri.Host == "api.dandanplay.net" && !query.ContainsKey("episode") && DandanTitleCatalog is { } catalog)
                        return Reply(catalog);
                    if (title == "Original work" && HoldSearch is { } hold) await hold();
                    if (EmptyDanmuApiNumberedSearch && uri.Host == "old-danmaku.invalid" && query.ContainsKey("episode"))
                        return Reply("""{"animes":[]}""");
                    if (EmptyEpisodeSearch) return Reply("""{"animes":[]}""");
                    if (uri.Host == "old-danmaku.invalid" && DanmuApiSearchRows is { } rows)
                        return Reply(JsonSerializer.Serialize(new
                        {
                            hasMore = SearchHasMore,
                            animes = rows.GroupBy(row => row.AnimeId).Select(group => new
                            {
                                animeId = group.Key,
                                animeTitle = group.First().AnimeTitle,
                                episodes = group.Select(row => new { episodeId = row.EpisodeId, episodeTitle = row.EpisodeTitle })
                            })
                        }));
                    if (DandanTitleMatch is { } match && uri.Host == "api.dandanplay.net"
                        && string.Equals(title, match.QueryTitle, StringComparison.Ordinal))
                        return Reply(Row(match.AnimeTitle, match.EpisodeId, "第2话"));
                    return Reply(title == "Manual work" || uri.Host == "api.dandanplay.net"
                        ? """{"animes":[]}"""
                        : Row(AlternateAnimeTitle ?? title, 20, AlternateEpisodeTitle
                            ?? (query.TryGetValue("episode", out var number) ? $"Episode {number}" : "正片")));
                case "/api/v2/comment/10": return Comments(InitialCount);
                case "/api/v2/comment/20": return Comments(AlternateEmpty ? 0 : AlternateCount);
                case "/api/v2/comment/30": return Comments(NewCount);
                case "/api/v2/comment/5": return Comments(AlternateEmpty ? 0 : AlternateCount);
                case "/api/v2/comment/6": return Comments(NewCount);
                case "/api/v2/comment/40": return Comments(TmdbCommentCount);
                default: throw new AssertionException("未登记的匿名弹幕请求 " + uri.AbsolutePath);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Session.Dispose();
            base.Dispose(disposing);
        }

        private static Dictionary<string, string> Query(Uri uri)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = part.IndexOf('=');
                if (separator < 0) result[part] = "";
                else result[Uri.UnescapeDataString(part[..separator])] = Uri.UnescapeDataString(part[(separator + 1)..]);
            }
            return result;
        }

        internal static string Row(string animeTitle, long episodeId, string episodeTitle) =>
            JsonSerializer.Serialize(new
            {
                animes = new[] { new { animeId = 5L, animeTitle, episodes = new[] { new { episodeId, episodeTitle } } } }
            });

        private static HttpResponseMessage Comments(int count) => count < 0
            ? new(HttpStatusCode.InternalServerError)
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(DanmakuFixture.Body(count)) };

        private static HttpResponseMessage Reply(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private sealed class MediaTransport(ConcurrentQueue<(string Host, string Path, string Query)> calls,
            Func<string> series, Func<string> movie, Func<string> seasons) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var uri = request.RequestUri!;
                calls.Enqueue((uri.Host, uri.AbsolutePath, uri.Query));
                if (uri.Host != "fixture-media.invalid")
                    throw new AssertionException("未登记的匿名媒体读取 " + uri.AbsolutePath);
                // 季列表：剧的子条目查询，弹幕自动匹配拿季名核对续作换名。
                if (uri.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal)
                    && uri.Query.Contains("ParentId=", StringComparison.Ordinal))
                    return Task.FromResult(Reply(seasons()));
                if (uri.AbsolutePath.EndsWith("/Items/current-series", StringComparison.Ordinal))
                    return Task.FromResult(Reply(series()));
                // 电影回读的 id 不固定，统一返回同一份匿名电影详情。
                if (uri.AbsolutePath.Contains("/Items/", StringComparison.Ordinal))
                    return Task.FromResult(Reply(movie()));
                throw new AssertionException("未登记的匿名媒体读取 " + uri.AbsolutePath);
            }
        }

        private sealed class NoSecrets : ISecretProtector
        {
            public string Protect(string plainText) => throw new AssertionException("不允许写入测试凭据");
            public string Unprotect(string cipherText) => throw new AssertionException("不允许读取测试凭据");
        }
    }
}
