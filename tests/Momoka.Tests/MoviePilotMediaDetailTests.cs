using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotMediaDetailTests
{
    private static JsonElement Json(string value) => JsonSerializer.Deserialize<JsonElement>(value);
    private static MoviePilotMedia Media => new() { Title = "示例剧", Type = "电视剧", MediaSource = "themoviedb", MediaId = "42" };
    private static MoviePilotSubscription Subscription(int id, int season, string group, int mode = 0, string source = "themoviedb") =>
        MoviePilotSubscription.Parse(JsonSerializer.SerializeToElement(new
        {
            id,
            name = "示例剧",
            type = "电视剧",
            media_source = source,
            media_id = "42",
            season,
            episode_group = group,
            best_version = mode > 0 ? 1 : 0,
            best_version_full = mode == 2 ? 1 : 0
        }))!;
    private static MoviePilotService Service(StubTransport transport)
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true; settings.MoviePilot.Url = "https://fixture.invalid:3001"; settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(settings.MoviePilot, "fixture-password");
        transport.Answer("login/access-token", """{"access_token":"fixture-token"}""");
        return new(new MoviePilotClient(transport), new(PassthroughSecretProtector.Instance), settings);
    }

    internal static void Register()
    {
        Test("MP 资料卡：网页来源字段之外补规格、季集、评分人数、热度与播出平台，国家公司逐行", () =>
        {
            var detail = MoviePilotMediaDetail.Parse(Json("""
                {"title":"示例剧","media_source":"themoviedb","media_id":42,"tmdb_id":42,"type":"电视剧",
                 "original_name":"Example","status":"Returning Series","first_air_date":"2026-10-01","last_air_date":"2026-11-08",
                 "original_language":"ja","runtime":24,"episode_run_time":[25],"genres":[{"name":"动画"}],
                 "number_of_seasons":3,"number_of_episodes":36,"vote_count":12345,"popularity":88.5,
                 "networks":["富士电视台","TOKYO MX"],
                 "production_countries":[{"name":"Japan"},{"name":"France"}],
                 "production_companies":[{"name":"Studio A"},{"name":"Studio B"}]}
                """), Media);
            Assert.Equal("ID|原始标题|状态|上映日期|最近播出|片长|类型|季数|集数|评分人数|热度|原始语言|出品国家|制作公司|播出平台",
                string.Join('|', detail.Facts.Select(fact => fact.Label)));
            Assert.Equal("2026-11-08", detail.Facts.Single(fact => fact.Label == "最近播出").Value);
            Assert.Equal("24 分钟/集", detail.Facts.Single(fact => fact.Label == "片长").Value);
            Assert.Equal("动画", detail.Facts.Single(fact => fact.Label == "类型").Value);
            Assert.Equal("3 季", detail.Facts.Single(fact => fact.Label == "季数").Value);
            Assert.Equal("36 集", detail.Facts.Single(fact => fact.Label == "集数").Value);
            Assert.Equal("12,345 人", detail.Facts.Single(fact => fact.Label == "评分人数").Value);
            Assert.Equal("88.5", detail.Facts.Single(fact => fact.Label == "热度").Value);
            Assert.Equal("富士电视台\nTOKYO MX", detail.Facts.Single(fact => fact.Label == "播出平台").Value);
            Assert.Equal("Japan\nFrance", detail.Facts.Single(fact => fact.Label == "出品国家").Value);
            Assert.Equal("Studio A\nStudio B", detail.Facts.Single(fact => fact.Label == "制作公司").Value);
            Assert.True(detail.Facts[^1].Last);
        });
        Test("MP 资料卡：电视剧缺 runtime 时片长取 episode_run_time，字符串与数字都认", () =>
        {
            var numeric = MoviePilotMediaDetail.Parse(Json("""{"title":"示例剧","media_source":"themoviedb","media_id":42,"tmdb_id":42,"type":"电视剧","episode_run_time":[24]}"""), Media);
            Assert.Equal("24 分钟/集", numeric.Facts.Single(fact => fact.Label == "片长").Value);
            var text = MoviePilotMediaDetail.Parse(Json("""{"title":"示例剧","media_source":"themoviedb","media_id":42,"tmdb_id":42,"type":"电视剧","episode_run_time":["23"]}"""), Media);
            Assert.Equal("23 分钟/集", text.Facts.Single(fact => fact.Label == "片长").Value);
            var missing = MoviePilotMediaDetail.Parse(Json("""{"title":"示例剧","media_source":"themoviedb","media_id":42,"tmdb_id":42,"type":"电视剧","episode_run_time":[]}"""), Media);
            Assert.False(missing.Facts.Any(fact => fact.Label == "片长"));
        });
        Test("MP 网页资料卡：辅助 TMDB 优先而订阅主身份不变，豆瓣不加 TMDB 字段", () =>
        {
            var media = Media with { MediaSource = "douban" };
            var data = Json("""{"title":"示例剧","media_source":"douban","media_id":42,"douban_id":42,"tmdb_id":99,"type":"电视剧","status":"Ended","original_language":"ja"}""");
            var detail = MoviePilotMediaDetail.Parse(data, media);
            Assert.Equal("99", detail.Facts[0].Value);
            Assert.Equal("douban", detail.Media.MediaSource);
            var bare = MoviePilotMediaDetail.Parse(Json("""{"title":"示例剧","media_source":"douban","media_id":42,"douban_id":42,"type":"电视剧","status":"Ended","original_language":"ja"}"""), media);
            Assert.Equal("豆瓣 ID", bare.Facts.Single().Label);
        });
        Test("MP 网页资料卡：电影发行日期取对应类型最早有效值，最后字段无分隔线", () =>
        {
            var movie = Media with { Type = "电影" };
            var detail = MoviePilotMediaDetail.Parse(Json("""{"title":"示例剧","media_source":"themoviedb","media_id":42,"tmdb_id":42,"type":"电影","runtime":132,"release_dates":[{"type":4,"date":"2026-11-10T00:00:00Z","iso_code":"US"},{"type":4,"date":"2026-11-01T00:00:00Z","iso_code":"JP"},{"type":5,"date":"2026-12-01T00:00:00Z","iso_code":"DE"},{"type":4,"date":"invalid","iso_code":"FR"}]}"""), movie);
            Assert.Equal("132 分钟", detail.Facts.Single(fact => fact.Label == "片长").Value);
            Assert.Equal("2026-11-01", detail.Facts.Single(fact => fact.Label == "数字发行").Value);
            Assert.Equal("JP", detail.Facts.Single(fact => fact.Label == "数字发行").ReleaseCountry);
            Assert.Equal("2026-12-01", detail.Facts.Single(fact => fact.Label == "实体发行").Value);
            Assert.True(detail.Facts[^1].Last);
            Assert.Equal(1, detail.Facts.Count(fact => fact.Last));
        });
        Test("MP 选季名称：保留篇名、特别篇，通用季号不重复", () =>
        {
            foreach (var generic in new[] { "第 2 季", "Season 2", "season02", "S02", "s2", "" })
                Assert.Equal("第 2 季", new MoviePilotMediaSeason(2, generic, 6, "", "", null).PickerLabel);
            Assert.Equal("第 2 季 · 学前篇", new MoviePilotMediaSeason(2, " 学前篇 ", 6, "", "", 8).PickerLabel);
            Assert.Equal("第 0 季 · 特别篇", new MoviePilotMediaSeason(0, "特别篇", 5, "", "", null).PickerLabel);
            Assert.Equal("第 3 季 · Season of light", new MoviePilotMediaSeason(3, "Season of light", 6, "", "", null).PickerLabel);
        });
        foreach (var missing in new[] { "null", "{}", "{\"title\":\"未识别条目\"}" })
        {
            Test("MP 媒体详情：缺失身份与明确身份冲突分别处理 " + missing, () =>
            {
                Assert.Throws<MoviePilotMediaNotRecognizedException>(() => MoviePilotMediaDetail.Parse(Json(missing), Media));
                try
                {
                    MoviePilotMediaDetail.Parse(Json("""{"title":"另一部剧","media_source":"themoviedb","media_id":"99","type":"电视剧"}"""), Media);
                    throw new AssertionException("明确冲突必须拒绝");
                }
                catch (MoviePilotException error)
                {
                    Assert.False(error is MoviePilotMediaNotRecognizedException);
                    Assert.True(error.Message.Contains("身份不匹配", StringComparison.Ordinal));
                }
            });
        }
        Test("MP 媒体详情：原始标题国家公司与类型身份匹配", () =>
        {
            var data = Json("""{"title":"示例剧","media_source":"themoviedb","media_id":42,"tmdb_id":42,"type":"电视剧","original_name":"Example","production_countries":[{"name":"日本"}],"production_companies":[{"name":"Studio"}],"poster_path":"/poster.jpg","season_info":[]}""");
            var detail = MoviePilotMediaDetail.Parse(data, Media);
            Assert.True(detail.Facts.Any(item => item.Value == "Example"));
            Assert.True(detail.Facts.Any(item => item.Value == "日本"));
            Assert.Equal("日本", detail.Countries);
            Assert.Equal("", detail.OriginalLanguage);
            Assert.Equal("https://image.tmdb.org/t/p/original/poster.jpg", detail.Media.PosterUrl);
            Assert.Throws<MoviePilotException>(() => MoviePilotMediaDetail.Parse(data, Media with { Type = "电影" }));
            Assert.Throws<MoviePilotException>(() => MoviePilotMediaDetail.Parse(data, Media with { MediaSource = "douban" }));
        });
        Test("MP 季列表：保留组的稀疏季号及特别篇，不按位置重新编号", () =>
        {
            var seasons = MoviePilotMediaSeason.Parse(Json("""[{"season_number":0,"episode_count":2},{"season_number":3,"episode_count":"12"},{"season_number":7,"episode_count":8}]"""));
            Assert.Equal(3, seasons[0].Number); Assert.Equal(7, seasons[1].Number); Assert.Equal(0, seasons[2].Number);
            var episodes = MoviePilotMediaEpisode.Parse(Json("""[{"episode_number":2,"season_number":99,"name":"组内第二集"}]"""));
            Assert.Equal(2, episodes[0].Number);
            Assert.Throws<MoviePilotException>(() => MoviePilotMediaSeason.Parse(Json("{}")));
        });
        Test("MP 作品订阅：来源忽略大小写，异源同号、电影和缺少身份的记录不算新增", () =>
        {
            var special = Subscription(1, 0, "", source: "TheMovieDB");
            MoviePilotSubscription[] rows = [special, Subscription(2, 0, "", source: "douban"),
                Subscription(3, 0, "") with { Media = Media with { Type = "电影" } },
                Subscription(4, 0, "") with { Media = Media with { MediaId = null } }];
            var current = new MoviePilotMediaSubscriptions(Media, rows);
            Assert.Equal(1, current.RecordCount);
            Assert.Equal(special, current.Find(0, ""));
            Assert.False(MoviePilotMediaSubscriptions.HasNewSubscription(Media, rows, new HashSet<int> { 1 }));
            Assert.True(MoviePilotMediaSubscriptions.HasNewSubscription(Media, rows, new HashSet<int>()));
            Assert.False(MoviePilotMediaSubscriptions.MatchSearch(Media with { MediaId = null }, rows).Subscribed);
        });
        Test("MP 作品订阅：整剧和指定季跨组汇总，特别篇与未订阅季各自匹配", () =>
        {
            MoviePilotSubscription[] rows = [Subscription(1, 1, ""), Subscription(2, 1, "alternate"), Subscription(3, 0, "")];
            foreach (var media in new[] { Media, Media with { Season = 1 } })
            {
                var match = MoviePilotMediaSubscriptions.MatchSearch(media, rows);
                Assert.True(match.Subscribed);
                Assert.Null(match.Unique);
            }
            Assert.Equal(3, MoviePilotMediaSubscriptions.MatchSearch(Media with { Season = 0 }, rows).Unique!.Id);
            Assert.False(MoviePilotMediaSubscriptions.MatchSearch(Media with { Season = 2 }, rows).Subscribed);
        });
        Test("MP 作品订阅：电影搜索忽略传入季号，只认空组无季记录，重复则要求核对", () =>
        {
            var movie = Media with { Type = "电影" };
            var hit = movie with { Season = 1 };
            var current = Subscription(5, 1, "") with { Media = movie };
            MoviePilotSubscription[] rows = [current, Subscription(6, 1, "") with { Media = hit },
                Subscription(7, 1, "other") with { Media = movie }];
            Assert.Equal(current, MoviePilotMediaSubscriptions.MatchSearch(hit, rows).Unique);
            Assert.Throws<MoviePilotException>(() => MoviePilotMediaSubscriptions.MatchSearch(hit, [.. rows, current with { Id = 8 }]));
        });
        Test("MP 作品订阅：同组同季重复只阻断该目标的计划，其他组或未显示季仍可独立处理", () =>
        {
            var current = new MoviePilotMediaSubscriptions(Media, [Subscription(1, 1, "A"), Subscription(2, 1, "A"),
                Subscription(3, 1, "a"), Subscription(4, 0, "A"), Subscription(5, -1, "A")]);
            Assert.Equal(5, current.RecordCount);
            Assert.Equal(2, current.SeasonCount("A"));
            Assert.Equal(1, current.SeasonCount("a"));
            Assert.Throws<MoviePilotException>(() => current.Find(1, "A"));
            var cancel = new MoviePilotSeasonChoice(1, false, MoviePilotSubscribeMode.Normal);
            Assert.Throws<MoviePilotException>(() => MoviePilotSubscriptionPlan.Build(current, "A", [cancel]));
            Assert.Equal(3, MoviePilotSubscriptionPlan.Build(current, "a", [cancel]).Single().Original!.Id);
            Assert.Equal(4, MoviePilotSubscriptionPlan.Build(current, "A", [cancel with { Season = 0 }]).Single().Original!.Id);
        });
        Test("MP 作品订阅：回读时同编号必须仍属原季和组，原记录消失后只认唯一替代", () =>
        {
            var original = Subscription(11, 0, "A");
            var replacement = Subscription(12, 0, "A");
            var refreshed = Subscription(11, 0, "A", mode: 1);
            Assert.Equal(refreshed, MoviePilotMediaSubscriptions.ResolveAfterRefresh(original, [replacement, refreshed]));
            Assert.Equal(replacement, MoviePilotMediaSubscriptions.ResolveAfterRefresh(original, [Subscription(11, 1, "A"), replacement]));
            Assert.Null(MoviePilotMediaSubscriptions.ResolveAfterRefresh(original, [Subscription(11, 0, "B"), replacement, Subscription(13, 0, "A")]));
            Assert.Null(MoviePilotMediaSubscriptions.ResolveAfterRefresh(original, []));
        });
        Test("MP 季订阅：仅当前组和可见季参与差量，异源异组不被取消", () =>
        {
            var plan = MoviePilotSubscriptionPlan.Build(Media, "group-a", [new(1, false, MoviePilotSubscribeMode.Normal), new(2, true, MoviePilotSubscribeMode.FullSeason)],
                [Subscription(1, 1, "group-a"), Subscription(2, 1, "group-b"), Subscription(3, 3, "group-a"), Subscription(4, 2, "group-a", source: "douban")]);
            Assert.Equal(2, plan.Count); Assert.Equal(1, plan[0].Original!.Id); Assert.Equal(MoviePilotSubscribeChangeKind.Delete, plan[0].Kind);
            Assert.Equal(MoviePilotSubscribeChangeKind.Add, plan[1].Kind); Assert.Equal("group-a", plan[1].EpisodeGroup);
        });
        Test("MP 季订阅：三种模式真实参数与仅模式修改的最小正文", () =>
        {
            foreach (var mode in Enum.GetValues<MoviePilotSubscribeMode>())
            {
                var add = MoviePilotSubscriptionPlan.Build(Media, "group", [new(0, true, mode)], []).Single();
                var body = MoviePilotSubscriptionPlan.Body(add);
                Assert.Equal(0, (int)body["season"]!); Assert.Equal("group", body["episode_group"]);
                Assert.Equal(mode == MoviePilotSubscribeMode.Normal ? 0 : 1, (int)body["best_version"]!);
                Assert.Equal(mode == MoviePilotSubscribeMode.FullSeason ? 1 : 0, (int)body["best_version_full"]!);
            }
            var update = MoviePilotSubscriptionPlan.Build(Media, "group", [new(1, true, MoviePilotSubscribeMode.Episodes)], [Subscription(7, 1, "group")]).Single();
            var patch = MoviePilotSubscriptionPlan.Body(update);
            Assert.Equal(3, patch.Count); Assert.Equal(7, (int)patch["id"]!); Assert.False(patch.ContainsKey("episode_group"));
            Assert.Equal(0, MoviePilotSubscriptionPlan.Build(Media, "group", [new(1, true, MoviePilotSubscribeMode.Normal)], [Subscription(7, 1, "group")]).Count);
        });
        Test("MP 默认订阅模式：公开配置三档与布尔/数字/字符串开关", () =>
        {
            Assert.Equal(MoviePilotSubscribeMode.Normal, MoviePilotSubscriptionPlan.DefaultMode(Json("""{"value":null}""")));
            Assert.Equal(MoviePilotSubscribeMode.Normal, MoviePilotSubscriptionPlan.DefaultMode(Json("""{"value":{}}""")));
            Assert.Equal(MoviePilotSubscribeMode.Normal, MoviePilotSubscriptionPlan.DefaultMode(Json("""{}""")));
            Assert.Equal(MoviePilotSubscribeMode.Episodes, MoviePilotSubscriptionPlan.DefaultMode(Json("""{"value":{"best_version":true,"best_version_full":false}}""")));
            Assert.Equal(MoviePilotSubscribeMode.Episodes, MoviePilotSubscriptionPlan.DefaultMode(Json("""{"value":{"best_version":1,"best_version_full":0}}""")));
            Assert.Equal(MoviePilotSubscribeMode.FullSeason, MoviePilotSubscriptionPlan.DefaultMode(Json("""{"value":{"best_version":"1","best_version_full":"1"}}""")));
            Assert.Equal(MoviePilotSubscribeMode.FullSeason, MoviePilotSubscriptionPlan.DefaultMode(Json("""{"best_version":1,"best_version_full":1}""")));
        });
        Test("MP 已入库季默认全集洗版，其余沿用公开默认", () =>
        {
            Assert.Equal(MoviePilotSubscribeMode.FullSeason, MoviePilotSubscriptionPlan.DefaultSeasonMode(true, MoviePilotSubscribeMode.Normal));
            Assert.Equal(MoviePilotSubscribeMode.FullSeason, MoviePilotSubscriptionPlan.DefaultSeasonMode(true, MoviePilotSubscribeMode.Episodes));
            Assert.Equal(MoviePilotSubscribeMode.Episodes, MoviePilotSubscriptionPlan.DefaultSeasonMode(false, MoviePilotSubscribeMode.Episodes));
        });
        Test("MP 季订阅：电影空季号和非法选择保护", () =>
        {
            var movie = Media with { Type = "电影" };
            var body = MoviePilotSubscriptionPlan.Body(MoviePilotSubscriptionPlan.Build(movie, "", [new(null, true, MoviePilotSubscribeMode.Normal)], []).Single());
            Assert.Null(body["season"]);
            Assert.Throws<MoviePilotException>(() => MoviePilotSubscriptionPlan.Build(Media, "", [new(null, true, MoviePilotSubscribeMode.Normal)], []));
            Assert.Throws<MoviePilotException>(() => MoviePilotSubscriptionPlan.Build(Media, "", [new(1, true, (MoviePilotSubscribeMode)9)], []));
        });
        Test("MP 非 TMDB 季列表：按原来源查询且不猜季号", () =>
        {
            using var transport = new StubTransport().Answer("media/seasons", """[{"season_number":4,"episode_count":12},{"episode_count":99}]""");
            using var service = Service(transport);
            var media = Media with { MediaSource = "douban", ConnectionStamp = service.ConnectionStamp };
            var detail = new MoviePilotMediaDetail(media, Json("{}"));
            var seasons = service.MediaSeasonsAsync(detail, "", CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(4, seasons.Single().Number);
            Assert.Contains("media_source=douban&media_id=42", transport.Only("media/seasons").Url);
            Assert.Throws<MoviePilotException>(() => service.MediaSeasonsAsync(detail, "tmdb-group", CancellationToken.None).GetAwaiter().GetResult());
        });
        Test("MP 组集读取：组参数属于 Query，响应原始季号不覆盖请求季号", () =>
        {
            using var transport = new StubTransport().Answer("tmdb/42/3", """[{"episode_number":1,"season_number":99,"name":"第一集"}]""");
            using var service = Service(transport);
            var media = Media with { ConnectionStamp = service.ConnectionStamp };
            var detail = new MoviePilotMediaDetail(media, Json("{}"));
            var episodes = service.MediaEpisodesAsync(detail, "group a", 3, CancellationToken.None).GetAwaiter().GetResult();
            var request = new Uri(transport.Only("tmdb/42/3").Url);
            Assert.Equal("/api/v1/tmdb/42/3", request.AbsolutePath); Assert.Equal("?episode_group=group%20a", request.Query);
            Assert.Equal(1, episodes.Single().Number);
        });
        Test("MP 新增季：读回明确 ID 核实真实模式，不能将重复 POST 当模式已改变", () =>
        {
            using var transport = new StubTransport().Answer("subscribe/9", Subscription(9, 1, "", 0).Data.GetRawText())
                .Sequence("subscribe/", (HttpStatusCode.OK, "[]"), (HttpStatusCode.OK, """{"success":true,"data":{"id":9}}"""));
            using var service = Service(transport);
            var media = Media with { ConnectionStamp = service.ConnectionStamp };
            var add = MoviePilotSubscriptionPlan.Build(media, "", [new(1, true, MoviePilotSubscribeMode.FullSeason)], []).Single();
            Assert.Throws<MoviePilotException>(() => service.ApplySubscriptionChangeAsync(add, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(MoviePilotOperationState.Uncertain, service.SeasonSubscribeState(add.Media));
            Assert.Throws<MoviePilotOperationBlockedException>(() => service.ApplySubscriptionChangeAsync(add, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, transport.SentTo("subscribe/").Count(item => item.Method == "POST"));
            service.ConfirmSeasonSubscriptionReviewed(add.Media);
            Assert.Equal(MoviePilotOperationState.Idle, service.SeasonSubscribeState(add.Media));
        });
        Test("MP 新增季：回执缺编号进入待核对，切换组或模式不能绕过防重", () =>
        {
            using var transport = new StubTransport().Sequence("subscribe/", (HttpStatusCode.OK, "[]"), (HttpStatusCode.OK, """{"success":true,"data":null}"""));
            using var service = Service(transport);
            var media = Media with { ConnectionStamp = service.ConnectionStamp };
            var add = MoviePilotSubscriptionPlan.Build(media, "a", [new(0, true, MoviePilotSubscribeMode.Normal)], []).Single();
            Assert.Throws<MoviePilotException>(() => service.ApplySubscriptionChangeAsync(add, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Throws<MoviePilotOperationBlockedException>(() => service.ApplySubscriptionChangeAsync(add with { EpisodeGroup = "b", Mode = MoviePilotSubscribeMode.FullSeason }, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, transport.SentTo("subscribe/").Count(item => item.Method == "POST"));
        });
        foreach (var keyword in new[] { false, true })
        {
            var path = keyword ? "search/title" : "search/media/42";
            Test($"MP 搜索：{path} 流接口不存在才回退，保留首轮参数和原始索引", () =>
            {
                using var transport = new StubTransport()
                    .Fail(path + "/stream", HttpStatusCode.NotFound)
                    .Answer(path + "?", """[null,{"torrent_info":{"title":"示例资源"}}]""");
                using var service = Service(transport);
                var sites = new MoviePilotSiteSelection(service.ConnectionStamp, [8]);
                var progress = new Progress<MoviePilotSearchProgress>();
                var resources = keyword
                    ? service.SearchByKeywordAsync(" A&B ", default, sites, progress).GetAwaiter().GetResult()
                    : service.SearchResourcesAsync(Media with { Season = 0 }, default, sites, new("imdbid", 3), progress).GetAwaiter().GetResult();
                var item = resources.Single();
                Assert.Equal(1, item.SearchResultIndex);
                Assert.Equal(keyword ? null : Media.MediaId, item.MediaId);
                Assert.Equal(service.ConnectionStamp, item.ConnectionStamp);
                var stream = transport.Only(path + "/stream").Url;
                var plain = transport.Only(path + "?").Url;
                Assert.Contains("sites=8", plain);
                Assert.DoesNotContain("manual_paging", plain);
                if (keyword)
                {
                    Assert.Contains("manual_paging=true", stream);
                    Assert.Contains("keyword=A%26B", plain);
                    Assert.Contains("page=0", plain);
                }
                else
                {
                    Assert.DoesNotContain("manual_paging", stream);
                    Assert.DoesNotContain("page=", stream);
                    Assert.DoesNotContain("episode=", plain);
                    Assert.Contains("area=imdbid", plain);
                    Assert.Contains("season=0", plain);
                }
            });
            Test($"MP 搜索：{path} 收到无效进度流不重发", () =>
            {
                using var transport = new StubTransport().Answer(path + "/stream", "[]").Answer(path + "?", "[]");
                using var service = Service(transport);
                var progress = new Progress<MoviePilotSearchProgress>();
                Assert.Throws<MoviePilotException>(() =>
                {
                    if (keyword) service.SearchByKeywordAsync("示例", default, progress: progress).GetAwaiter().GetResult();
                    else service.SearchResourcesAsync(Media, default, options: new(), progress: progress).GetAwaiter().GetResult();
                });
                Assert.Equal(1, transport.Count(path + "/stream"));
                Assert.Equal(0, transport.Count(path + "?"));
            });
            Test($"MP 搜索：{path} 续页缺少流接口时报错且不回退首轮", () =>
            {
                using var transport = new StubTransport().Fail(path + "/stream", HttpStatusCode.MethodNotAllowed).Answer(path + "?", "[]");
                using var service = Service(transport);
                var progress = new Progress<MoviePilotSearchProgress>();
                var page = new MoviePilotSearchPage("A&B", 2);
                var error = Assert.Catch<MoviePilotException>(() =>
                {
                    if (keyword) service.SearchKeywordPageAsync("示例", default, null, progress, page).GetAwaiter().GetResult();
                    else service.SearchDetailResourcesAsync(new(Media, new(), null), default, progress, page).GetAwaiter().GetResult();
                });
                Assert.Contains("下一页", error.Message);
                var stream = transport.Only(path + "/stream").Url;
                Assert.Contains("manual_paging=true", stream);
                Assert.Contains("page=2", stream);
                Assert.Contains("source=A%26B", stream);
                Assert.Equal(0, transport.Count(path + "?"));
            });
        }
        Test("MP 搜索：详情流会话过期只重登并重试同一流一次", () =>
        {
            using var transport = new StubTransport().Fail("search/media/42/stream", HttpStatusCode.Unauthorized)
                .Answer("search/media/42?", "[]");
            using var service = Service(transport);
            Assert.Throws<MoviePilotTokenExpiredException>(() => service.SearchDetailResourcesAsync(
                new(Media, new(), null), default, new Progress<MoviePilotSearchProgress>()).GetAwaiter().GetResult());
            Assert.Equal(2, transport.Count("login/access-token"));
            Assert.Equal(2, transport.Count("search/media/42/stream"));
            Assert.Equal(0, transport.Count("search/media/42?"));
        });
        Test("MP 搜索：字幕流接口缺失时已取消，不再发送普通请求", () =>
        {
            using var cancellation = new CancellationTokenSource();
            using var transport = new StubTransport().Fail("search/subtitle/media/42/stream", HttpStatusCode.NotImplemented)
                .When("search/subtitle/media/42/stream", cancellation.Cancel)
                .Answer("search/subtitle/media/42?", "[]");
            using var service = Service(transport);
            var media = Media with { ConnectionStamp = service.ConnectionStamp };
            Assert.Throws<OperationCanceledException>(() => service.SearchSubtitlesAsync(
                media, null, null, cancellation.Token, new Progress<MoviePilotSearchProgress>()).GetAwaiter().GetResult());
            Assert.Equal(1, transport.Count("search/subtitle/media/42/stream"));
            Assert.Equal(0, transport.Count("search/subtitle/media/42?"));
        });
        foreach (var subtitles in new[] { false, true })
        {
            var path = subtitles ? "search/subtitle/media/42" : "search/media/42";
            Test($"MP 权限：{path} 进度流明确拒绝时只请求一次，保留状态和连接", () =>
            {
                using var transport = new StubTransport()
                    .Answer(path + "/stream", HttpStatusCode.Forbidden, "private-denial-detail")
                    .Answer(path + "?", "[]")
                    .Answer("dashboard/system", "{}");
                using var service = Service(transport);
                Assert.True(service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
                var media = Media with { ConnectionStamp = service.ConnectionStamp };
                var progress = new Progress<MoviePilotSearchProgress>();
                var error = Assert.Catch<MoviePilotException>(() =>
                {
                    if (subtitles) service.SearchSubtitlesAsync(media, null, 2, default, progress).GetAwaiter().GetResult();
                    else service.SearchDetailResourcesAsync(new(media, new(), null), default, progress).GetAwaiter().GetResult();
                });
                Assert.Equal(HttpStatusCode.Forbidden, error.Status);
                Assert.Contains("权限", error.Message);
                Assert.False(error.Message.Contains("private-denial-detail", StringComparison.Ordinal));
                Assert.Equal(1, transport.Count(path + "/stream"));
                Assert.Equal(0, transport.Count(path + "?"));
                Assert.Equal(1, transport.Count("login/access-token"));
                Assert.True(service.Available);
            });
        }
        Test("MP 旧版：进度接口不存在时仍能通过普通接口搜索字幕", () =>
        {
            using var transport = new StubTransport()
                .Fail("search/subtitle/media/42/stream", HttpStatusCode.NotFound)
                .Answer("search/subtitle/media/42?", "[{\"title\":\"示例字幕\"}]");
            using var service = Service(transport);
            var media = Media with { ConnectionStamp = service.ConnectionStamp };
            var items = service.SearchSubtitlesAsync(media, null, 2, default, new Progress<MoviePilotSearchProgress>()).GetAwaiter().GetResult();
            Assert.Equal("示例字幕", items.Single().Title);
            Assert.Equal(1, transport.Count("search/subtitle/media/42?"));
        });
        Test("MP 字幕：单集搜索与原始签名对象下载，回执文件数和重复保护", () =>
        {
            using var transport = new StubTransport()
                .Answer("search/subtitle/media/42", """[{"title":"示例字幕","site":8,"language":"简中","enclosure":"https://fixture.invalid/signed?sig=fixture","site_cookie":"fixture-secret"}]""")
                .Answer("download/subtitle", """{"success":true,"data":{"files":["/字幕/示例.srt"]}}""");
            using var service = Service(transport);
            var media = Media with { ConnectionStamp = service.ConnectionStamp, Season = 0 };
            var subtitle = service.SearchSubtitlesAsync(media, new(service.ConnectionStamp, [8]), 2, CancellationToken.None).GetAwaiter().GetResult().Single();
            var query = transport.Only("search/subtitle/media/42").Url;
            Assert.Contains("season=0", query); Assert.Contains("episode=2", query); Assert.Contains("sites=8", query);
            Assert.Equal(1, service.DownloadSubtitleAsync(subtitle, "/字幕", CancellationToken.None).GetAwaiter().GetResult());
            var body = Json(transport.Only("download/subtitle").Body);
            Assert.True(JsonElement.DeepEquals(subtitle.Data, body.GetProperty("subtitle_in")));
            Assert.Equal("/字幕", body.GetProperty("save_path").GetString());
            Assert.Throws<MoviePilotOperationBlockedException>(() => service.DownloadSubtitleAsync(subtitle, null, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, transport.Count("download/subtitle"));
        });
    }
}
