using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotLocalMediaTests
{
    private static string Media(string source = "themoviedb", string id = "42", string type = "电视剧") =>
        JsonSerializer.Serialize(new { title = "示例作品", media_source = source, media_id = id, type, year = "2026", poster_path = "https://image.fixture.invalid/t/p/original/poster.jpg" });

    private static string Context(string meta, string? media = null) =>
        "{\"meta_info\":" + meta + ",\"media_info\":" + (media ?? Media()) + ",\"media_info_is_target\":false,\"candidate_recognized\":false}";

    private static MoviePilotService Service(StubTransport transport, out AppSettings settings)
    {
        settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "https://fixture.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(settings.MoviePilot, "fixture-password");
        transport.Answer("login/access-token", """{"access_token":"fixture-token"}""");
        return new(new MoviePilotClient(transport), new(PassthroughSecretProtector.Instance), settings);
    }

    private static StubTransport Answers(string context, string? detail = null, string episodes = "[]", string credits = "[]") => new StubTransport()
        .Answer("media/recognize?", context).Answer("media/42?", detail ?? Media()).Answer("tmdb/42/", episodes)
        .Answer("tmdb/credits/42/", credits);

    private static MoviePilotLocalRecognition Recognize(MoviePilotService service, string context = "作品/Season 00/作品.S00E01.mkv", CancellationToken token = default) =>
        service.RecognizeLocalFileAsync(context, token).GetAwaiter().GetResult();

    private static void OnlyReads(StubTransport transport, int count)
    {
        var reads = transport.SentTo("/api/v1/").Where(sent => !sent.Url.Contains("login/access-token", StringComparison.Ordinal)).ToArray();
        Assert.Equal(count, reads.Length);
        Assert.True(reads.All(sent => sent.Method == "GET" && sent.Body.Length == 0));
        Assert.False(reads.Any(sent => sent.Url.Contains("transfer", StringComparison.Ordinal) || sent.Url.Contains("scrape", StringComparison.Ordinal) || sent.Url.Contains("refresh", StringComparison.Ordinal)));
    }

    internal static void Register()
    {
        Test("MP 本机识别：头像上限不截断共享演职列表，后段导演仍保留", () =>
        {
            var actors = Enumerable.Range(1, 35).Select(number => new
            {
                id = number,
                name = $"演员{number}",
                character = $"角色{number}",
                profile_path = $"/actor-{number}.jpg",
                job = "",
                known_for_department = "Acting"
            });
            var credits = JsonSerializer.Serialize(actors.Append(new
            {
                id = 900,
                name = "列表末尾导演",
                character = "",
                profile_path = "/director.jpg",
                job = "Director",
                known_for_department = "Directing"
            }));
            var movie = Media(type: "电影");
            var transport = Answers(Context("{}", movie), movie, credits: credits);
            using var service = Service(transport, out _);

            var result = Recognize(service);
            var shared = service.MediaPeopleAsync(result.Detail.Media, CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal(31, result.People.Count);
            Assert.Equal(30, result.People.Count(person => person.Job != "Director"));
            Assert.Equal("列表末尾导演", result.People.Single(person => person.Job == "Director").Name);
            Assert.Equal(36, shared.Count);
            Assert.Equal("35", shared[34].Id);
            Assert.Equal("900", shared[35].Id);
            Assert.Equal("Director", shared[35].Job);
            OnlyReads(transport, 4);
        });
        Test("MP 本机识别：未命中保留安全解析片名和 S00 单集，不请求详情或入库", () =>
        {
            const string meta = """{"name":"处理后的片名","type":"电视剧","year":"2026","begin_season":0,"begin_episode":1,"episode_list":[1],"title":"private-input-marker","org_string":"private-input-marker"}""";
            var transport = Answers(Context(meta, "null"));
            using var service = Service(transport, out _);

            var error = Assert.Catch<MoviePilotLocalUnrecognizedException>(() => Recognize(service));

            Assert.Equal("处理后的片名", error.ParsedMetadata.Title);
            Assert.Equal("电视剧", error.ParsedMetadata.MediaType);
            Assert.Equal<int?>(2026, error.ParsedMetadata.Year);
            Assert.Equal<int?>(0, error.ParsedMetadata.Season);
            Assert.Equal<int?>(1, error.ParsedMetadata.Episode);
            Assert.DoesNotContain("private-input-marker", error.ToString());
            Assert.Null(error.InnerException);
            Assert.DoesNotContain("private-input-marker", error.Message);
            Assert.Contains("手动校正", error.Message);
            OnlyReads(transport, 1);
        });
        Test("MP 本机识别：未返回媒体字段仍保留解析片名，不能变为可信识别", () =>
        {
            var transport = Answers("""{"meta_info":{"name":"处理后的片名","type":"电影","year":2026,"begin_season":1,"begin_episode":1}}""");
            using var service = Service(transport, out _);
            var error = Assert.Catch<MoviePilotLocalUnrecognizedException>(() => Recognize(service));
            Assert.Equal("处理后的片名", error.ParsedMetadata.Title);
            Assert.Equal("电影", error.ParsedMetadata.MediaType);
            Assert.Equal<int?>(2026, error.ParsedMetadata.Year);
            Assert.Null(error.ParsedMetadata.Season);
            Assert.Null(error.ParsedMetadata.Episode);
            OnlyReads(transport, 1);
        });
        foreach (var coordinates in new[]
        {
            "\"begin_season\":1,\"begin_episode\":1,\"end_episode\":2",
            "\"begin_season\":1,\"begin_episode\":1,\"episode_list\":[1,3]",
            "\"begin_season\":1,\"end_season\":2,\"begin_episode\":1",
            "\"begin_season\":1,\"season_list\":[2],\"begin_episode\":1",
            "\"begin_season\":1,\"begin_episode\":0",
            "\"begin_season\":1,\"begin_episode\":1,\"total_episode\":2",
            "\"begin_season\":1,\"begin_episode\":1,\"episode_list\":[null]",
            "\"begin_season\":1,\"begin_episode\":1,\"end_episode\":\"invalid\"",
            "\"begin_season\":1",
            "\"end_season\":1,\"end_episode\":1",
            "\"begin_season\":1,\"begin_episode\":1,\"episode_group\":\"group-fixture\""
        })
            Test("MP 本机识别：未命中时范围、冲突或组内编号不预填首集 " + coordinates, () =>
            {
                var meta = "{\"name\":\"处理后的片名\",\"type\":\"电视剧\",\"year\":2026," + coordinates + "}";
                var transport = Answers(Context(meta, "null"));
                using var service = Service(transport, out _);
                var error = Assert.Catch<MoviePilotLocalUnrecognizedException>(() => Recognize(service));
                Assert.Equal("处理后的片名", error.ParsedMetadata.Title);
                Assert.Equal<int?>(2026, error.ParsedMetadata.Year);
                Assert.Null(error.ParsedMetadata.Season);
                Assert.Null(error.ParsedMetadata.Episode);
                OnlyReads(transport, 1);
            });
        var unsafeNameCase = 0;
        foreach (var name in new[]
        {
            @"C:\private-fixture\作品.mkv", @"C:private-fixture.mkv", @"\\fixture.invalid\private\作品.mkv",
            "/private-fixture/作品.mkv", "relative/作品.mkv", "https://fixture.invalid/private",
            "private-input-marker\n", "\tprivate-input-marker", "private\0input-marker", new string('x', 513)
        })
            Test("MP 本机识别：未命中解析片名屏蔽路径、控制字符和超长字段 " + ++unsafeNameCase, () =>
            {
                var meta = JsonSerializer.Serialize(new { name, type = "电视剧", year = 2026 });
                var transport = Answers(Context(meta, "null"));
                using var service = Service(transport, out _);
                var error = Assert.Catch<MoviePilotLocalUnrecognizedException>(() => Recognize(service));
                Assert.Equal("", error.ParsedMetadata.Title);
                Assert.DoesNotContain("private-input-marker", error.Message);
                Assert.DoesNotContain(name, error.ToString());
                OnlyReads(transport, 1);
            });
        foreach (var meta in new[]
        {
            """{"name":42,"type":"音乐","year":0}""",
            """{"name":null,"type":"未知","year":1799}""",
            """{"name":{},"year":10000}""",
            """{"title":"private-input-marker","org_string":"private-input-marker","year":"invalid"}""",
            """{"year":2026.5}"""
        })
            Test("MP 本机识别：未命中时不回显原始标题或无效年份类型 " + meta, () =>
            {
                var transport = Answers(Context(meta, "null"));
                using var service = Service(transport, out _);
                var error = Assert.Catch<MoviePilotLocalUnrecognizedException>(() => Recognize(service));
                Assert.Equal("", error.ParsedMetadata.Title);
                Assert.Equal("", error.ParsedMetadata.MediaType);
                Assert.Null(error.ParsedMetadata.Year);
                Assert.Null(error.ParsedMetadata.Season);
                Assert.Null(error.ParsedMetadata.Episode);
                Assert.DoesNotContain("private-input-marker", error.ToString());
                OnlyReads(transport, 1);
            });
        foreach (var info in new[] { "{}", "[]", "42", Media(id: "invalid") })
            Test("MP 本机识别：损坏媒体对象不伪装为仅未命中 " + info, () =>
            {
                var transport = Answers(Context("""{"name":"处理后的片名"}""", info));
                using var service = Service(transport, out _);
                var error = Assert.Catch<MoviePilotException>(() => Recognize(service));
                Assert.False(error is MoviePilotLocalUnrecognizedException);
                OnlyReads(transport, 1);
            });
        foreach (var source in new[] { "example.video", "Example.Video", " example.video ", "example_video-v1", "a" + new string('1', 63) })
            Test("MP 本机识别：接受上游规范的开放插件来源 " + source, () =>
            {
                var candidate = new MoviePilotMedia { Title = "示例作品", MediaSource = source, MediaId = "movie-42", Type = "电影" };
                Assert.True(MoviePilotService.IsValidLocalMediaCandidate(candidate));
            });
        var invalidSourceCase = 0;
        foreach (var source in new[] { "1example", "_example", "-example", ".example", "example/video", "example video", "example\0video", "a" + new string('1', 64) })
            Test("MP 本机识别：拒绝不符合上游首字母和长度规则的来源 " + ++invalidSourceCase, () =>
            {
                var candidate = new MoviePilotMedia { Title = "示例作品", MediaSource = source, MediaId = "42", Type = "电影" };
                Assert.False(MoviePilotService.IsValidLocalMediaCandidate(candidate));
                var transport = Answers(Context("{}", Media(source: source, type: "电影")));
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotException>(() => Recognize(service));
                OnlyReads(transport, 1);
            });
        Test("MP 本机识别：插件电影来源规范化后请求详情，不产生写入", () =>
        {
            var transport = Answers(Context("{}", Media(source: " Example.Video ", type: "电影")), Media(source: "example.video", type: "电影"));
            using var service = Service(transport, out _);
            var result = Recognize(service);
            Assert.Equal("example.video", result.Detail.Media.MediaSource);
            Assert.Contains("media_source=example.video", transport.Only("media/42?").Url);
            OnlyReads(transport, 2);
        });
        Test("MP 本机识别：内建来源别名保持身份校验，音乐别名不能伪装插件", () =>
        {
            var candidate = new MoviePilotMedia { Title = "示例作品", MediaSource = " TMDB ", MediaId = "42", Type = "电影" };
            Assert.True(MoviePilotService.IsValidLocalMediaCandidate(candidate));
            Assert.False(MoviePilotService.IsValidLocalMediaCandidate(candidate with { MediaId = "movie-42" }));
            Assert.False(MoviePilotService.IsValidLocalMediaCandidate(candidate with { MediaSource = "audio_db" }));
            Assert.False(MoviePilotService.IsValidLocalMediaCandidate(candidate with { MediaSource = "douban_music" }));
            var transport = Answers(Context("""{"media_source":"tmdb"}""", Media(source: " TMDB ", type: "电影")), Media(type: "电影"));
            using var service = Service(transport, out _);
            Assert.Equal("themoviedb", Recognize(service).Detail.Media.MediaSource);
            Assert.Contains("media_source=themoviedb", transport.Only("media/42?").Url);
            OnlyReads(transport, 3);
        });
        Test("MP 本机识别：电影固定 GET 查询、详情复核和连接身份，不套资源 false 标志", () =>
        {
            var transport = Answers(Context("{}", Media(type: "电影")), Media(type: "电影"));
            using var service = Service(transport, out _);
            const string fileContext = "电影/示例作品.2026 & 1080p.mkv";
            var result = Recognize(service, fileContext);
            Assert.Equal("42", result.Detail.Media.MediaId);
            Assert.Equal("电影", result.Detail.Media.Type);
            Assert.Null(result.Season);
            Assert.Null(result.Episode);
            Assert.True(service.IsCurrentConnection(result.Detail.Media.ConnectionStamp));
            Assert.Equal("https://fixture.invalid:3001/api/v1/media/recognize?title=" + Uri.EscapeDataString(fileContext), transport.Only("media/recognize?").Url);
            Assert.Contains("media_source=themoviedb&type_name=" + Uri.EscapeDataString("电影"), transport.Only("media/42?").Url);
            OnlyReads(transport, 3);
        });
        Test("MP 本机识别：根目录文件名仍明确作为文件路径解析", () =>
        {
            var transport = Answers(Context("{}", Media(type: "电影")), Media(type: "电影"));
            using var service = Service(transport, out _);
            const string fileName = "示例作品.2026.mkv";

            Recognize(service, fileName);

            var expectedContext = "./" + fileName;
            Assert.Equal("https://fixture.invalid:3001/api/v1/media/recognize?title=" + Uri.EscapeDataString(expectedContext), transport.Only("media/recognize?").Url);
            OnlyReads(transport, 3);
        });
        Test("MP 本机识别：文件名的未知类型不否决已识别电影", () =>
        {
            var transport = Answers(Context("""{"type":"未知"}""", Media(type: "电影")), Media(type: "电影"));
            using var service = Service(transport, out _);
            Assert.Equal("电影", Recognize(service).Detail.Media.Type);
            OnlyReads(transport, 3);
        });
        Test("MP 本机识别：S00 单集保留自身 ID、字段及配置图片域名", () =>
        {
            var transport = Answers(Context("""{"begin_season":"0","end_season":0,"season_list":[0],"begin_episode":"1","end_episode":1,"episode_list":[1],"total_episode":1}"""), episodes:
                """[{"id":701,"season_number":0,"episode_number":1,"name":"特别篇","overview":"单集简介","air_date":"2026-11-10","still_path":"/still.jpg","runtime":24,"vote_average":8}]""", credits:
                """[{"id":101,"name":"演员甲","character":"角色甲","profile_path":"/actor.jpg","job":"","known_for_department":"Acting"}]""");
            using var service = Service(transport, out _);
            var result = Recognize(service);
            Assert.Equal<int?>(0, result.Season);
            Assert.Equal<int?>(1, result.Episode);
            Assert.Equal("701", result.EpisodeId);
            Assert.Equal("特别篇", result.EpisodeTitle);
            Assert.Equal("单集简介", result.EpisodeOverview);
            Assert.Equal("2026-11-10", result.EpisodeAirDate);
            Assert.Equal("https://image.fixture.invalid/t/p/original/still.jpg", result.EpisodeImageUrl);
            Assert.Equal("101", result.People.Single().Id);
            Assert.Equal("演员甲", result.People.Single().Name);
            Assert.Equal("角色甲", result.People.Single().Character);
            Assert.Contains("tmdb/42/0", transport.Only("tmdb/42/").Url);
            OnlyReads(transport, 4);
        });
        Test("MP 本机识别：明确列表可单独提供季集", () =>
        {
            var transport = Answers(Context("""{"season_list":[2],"episode_list":[3]}"""), episodes: """[{"id":"702","season_number":"2","episode_number":"3"}]""");
            using var service = Service(transport, out _);
            var result = Recognize(service);
            Assert.Equal<int?>(2, result.Season);
            Assert.Equal<int?>(3, result.Episode);
            Assert.Equal("702", result.EpisodeId);
        });
        Test("MP 本机识别：剧集组编号映射回原始 TMDB 季集", () =>
        {
            var grouped = "[{\"id\":701,\"show_id\":42,\"season_number\":1,\"episode_number\":1,\"name\":\"组内第一集\"}]";
            var original = "[{\"id\":701,\"show_id\":42,\"season_number\":1,\"episode_number\":3,\"name\":\"原始第三集\"}]";
            var transport = Answers(Context("{\"begin_season\":1,\"begin_episode\":1,\"episode_group\":\"grp-1\"}"), episodes: "[]", credits: "[]")
                .Sequence("tmdb/42/", (HttpStatusCode.OK, grouped), (HttpStatusCode.OK, original));
            using var service = Service(transport, out _);
            var result = Recognize(service, "示例剧/Season 01/示例剧.S01E01.mkv");
            Assert.Equal("701", result.EpisodeId);
            Assert.Equal<int?>(1, result.Season);
            Assert.Equal<int?>(3, result.Episode);
            Assert.Contains("episode_group=grp-1", transport.Only("tmdb/42/1?episode_group=").Url);
            Assert.Equal(2, transport.SentTo("tmdb/42/1").Count);
            OnlyReads(transport, 5);
        });
        Test("MP 本机识别：剧集组单集缺少原始身份时拒绝入库", () =>
        {
            var grouped = "[{\"id\":701,\"show_id\":42,\"episode_number\":1}]";
            var transport = Answers(Context("{\"begin_season\":1,\"begin_episode\":1,\"episode_group\":\"grp-1\"}"), episodes: grouped, credits: "[]");
            using var service = Service(transport, out _);
            Assert.Throws<MoviePilotException>(() => Recognize(service, "示例剧/Season 01/示例剧.S01E01.mkv"));
            var reads = transport.SentTo("tmdb/42/1");
            Assert.Equal(1, reads.Count);
            Assert.True(reads.All(one => one.Url.Contains("episode_group=grp-1", StringComparison.Ordinal)));
            OnlyReads(transport, 3);
        });
        Test("MP 本机识别：剧集组单集电视剧身份冲突时拒绝入库", () =>
        {
            var grouped = "[{\"id\":701,\"show_id\":99,\"season_number\":1,\"episode_number\":1}]";
            var transport = Answers(Context("{\"begin_season\":1,\"begin_episode\":1,\"episode_group\":\"grp-1\"}"), episodes: grouped, credits: "[]");
            using var service = Service(transport, out _);
            Assert.Throws<MoviePilotException>(() => Recognize(service, "示例剧/Season 01/示例剧.S01E01.mkv"));
            var reads = transport.SentTo("tmdb/42/1");
            Assert.Equal(1, reads.Count);
            Assert.True(reads.All(one => one.Url.Contains("episode_group=grp-1", StringComparison.Ordinal)));
            OnlyReads(transport, 3);
        });
        foreach (var meta in new[]
        {
            "{}", "{\"begin_season\":0}", "{\"begin_episode\":1}",
            "{\"begin_season\":0,\"begin_episode\":0}", "{\"begin_season\":-1,\"begin_episode\":1}",
            "{\"begin_season\":0,\"end_season\":1,\"begin_episode\":1}",
            "{\"begin_season\":0,\"begin_episode\":1,\"end_episode\":2}",
            "{\"begin_season\":0,\"begin_episode\":1,\"episode_list\":[1,2]}",
            "{\"begin_season\":0,\"season_list\":[1],\"begin_episode\":1}",
            "{\"season_list\":[0,1],\"episode_list\":[1]}",
            "{\"begin_season\":0,\"begin_episode\":1,\"total_episode\":2}",
            "{\"begin_season\":0,\"begin_episode\":1,\"end_episode\":0}",
            "{\"begin_season\":0,\"begin_episode\":1,\"episode_list\":[1,\"invalid\"]}",
            "{\"begin_season\":0,\"begin_episode\":1,\"episode_list\":[null]}",
            "{\"end_season\":0,\"end_episode\":1}",
            "{\"begin_season\":0,\"begin_episode\":1,\"season_list\":{}}",
            "{\"begin_season\":0,\"begin_episode\":1,\"end_episode\":\"invalid\"}"
        })
            Test("MP 本机识别：季集不明确或范围拒绝 " + meta, () =>
            {
                var transport = Answers(Context(meta));
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotException>(() => Recognize(service));
                Assert.Equal(0, transport.SentTo("media/42?").Count);
                Assert.Equal(0, transport.SentTo("tmdb/42/").Count);
                OnlyReads(transport, 1);
            });
        foreach (var media in new[] { "null", "{}", Media(id: ""), Media(source: ""), Media(id: "invalid"), Media(id: "0"), Media(type: "音乐"), Media(type: ""), Media(source: "musicbrainz") })
            Test("MP 本机识别：无匹配、无有效身份或音乐拒绝 " + media, () =>
            {
                var transport = Answers(Context("""{"begin_season":0,"begin_episode":1}""", media));
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotException>(() => Recognize(service));
                OnlyReads(transport, 1);
            });
        foreach (var context in new[] { "null", "[]", "{}", "{\"meta_info\":null,\"media_info\":" + Media() + "}" })
            Test("MP 本机识别：无有效 Context 可恢复拒绝 " + context, () =>
            {
                var transport = Answers(context);
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotException>(() => Recognize(service));
                OnlyReads(transport, 1);
            });
        foreach (var meta in new[]
        {
            "{\"begin_season\":0,\"begin_episode\":1,\"media_source\":\"douban\",\"media_id\":\"42\"}",
            "{\"begin_season\":0,\"begin_episode\":1,\"media_source\":\"themoviedb\",\"media_id\":\"99\"}",
            "{\"begin_season\":0,\"begin_episode\":1,\"type\":\"电影\"}"
        })
            Test("MP 本机识别：解析身份或类型与识别冲突拒绝 " + meta, () =>
            {
                var transport = Answers(Context(meta));
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotException>(() => Recognize(service));
                OnlyReads(transport, 1);
            });
        Test("MP 本机识别：详情身份冲突不会读取集列表", () =>
        {
            var transport = Answers(Context("""{"begin_season":0,"begin_episode":1}"""), Media(id: "99"));
            using var service = Service(transport, out _);
            Assert.Throws<MoviePilotException>(() => Recognize(service));
            OnlyReads(transport, 2);
        });
        foreach (var episodes in new[]
        {
            "null", "{}", "[]", "[{\"id\":701,\"season_number\":0,\"episode_number\":2}]",
            "[{\"id\":701,\"season_number\":1,\"episode_number\":1}]", "[{\"id\":701,\"episode_number\":1}]",
            "[{\"season_number\":0,\"episode_number\":1}]", "[{\"id\":0,\"season_number\":0,\"episode_number\":1}]",
            "[{\"id\":701,\"season_number\":0,\"episode_number\":1},{\"id\":702,\"season_number\":0,\"episode_number\":1}]"
        })
            Test("MP 本机识别：缺失、错季、错集或重复单集拒绝 " + episodes, () =>
            {
                var transport = Answers(Context("""{"begin_season":0,"begin_episode":1}"""), episodes: episodes);
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotException>(() => Recognize(service));
                OnlyReads(transport, 3);
            });
        Test("MP 本机识别：非 TMDB 电视剧拒绝自动入库，要求改用可核对的 TMDB 候选", () =>
        {
            var media = Media(source: "douban");
            var transport = Answers(Context("""{"begin_season":0,"begin_episode":1}""", media), media);
            using var service = Service(transport, out _);
            Assert.Throws<MoviePilotException>(() => Recognize(service));
            Assert.Equal(0, transport.SentTo("media/42?").Count);
            Assert.Equal(0, transport.SentTo("tmdb/42/").Count);
            OnlyReads(transport, 1);
        });
        foreach (var path in new[] { "media/recognize?", "media/42?", "tmdb/42/" })
            Test("MP 本机识别：每阶段连接 A→B→A 都拒绝迟到结果 " + path, () =>
            {
                var transport = Answers(Context("""{"begin_season":0,"begin_episode":1}"""), episodes: """[{"id":701,"season_number":0,"episode_number":1}]""");
                using var service = Service(transport, out var settings);
                transport.When(path, () =>
                {
                    settings.MoviePilot.Url = "https://changed.invalid:3001";
                    settings.MoviePilot.Url = "https://fixture.invalid:3001";
                });
                Assert.Throws<OperationCanceledException>(() => Recognize(service));
                Assert.Equal(1, transport.SentTo(path).Count);
                OnlyReads(transport, path == "media/recognize?" ? 1 : path == "media/42?" ? 2 : 3);
            });
        Test("MP 本机识别：空文件名与事先取消不发请求", () =>
        {
            var transport = Answers("null");
            using var service = Service(transport, out _);
            Assert.Throws<MoviePilotException>(() => Recognize(service, "   "));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => Recognize(service, token: cancellation.Token));
            Assert.Equal(0, transport.Total);
        });
        Test("MP 本机识别：识别服务错误不继续详情和单集读取", () =>
        {
            var transport = Answers("null").Fail("media/recognize?", HttpStatusCode.ServiceUnavailable);
            using var service = Service(transport, out _);
            Assert.Throws<MoviePilotException>(() => Recognize(service));
            OnlyReads(transport, 1);
        });
        Test("MP 本机校正：真实搜索候选的 S00 单集复用详情核对，不重发识别", () =>
        {
            var transport = Answers("null", episodes: """[{"id":701,"season_number":0,"episode_number":1}]""").Answer("media/search?", "[" + Media() + "]");
            using var service = Service(transport, out _);
            var selected = service.SearchAsync("示例作品", default).GetAwaiter().GetResult().Single();
            var result = service.ResolveLocalMediaAsync(selected, 0, 1).GetAwaiter().GetResult();
            Assert.Equal("701", result.EpisodeId);
            Assert.Equal(0, transport.SentTo("media/recognize?").Count);
            Assert.True(service.IsCurrentConnection(result.Detail.Media.ConnectionStamp));
            OnlyReads(transport, 4);
        });
        Test("MP 本机校正：电影只读取详情，不接受季集编号", () =>
        {
            var movie = Media(type: "电影");
            var transport = Answers("null", movie).Answer("media/search?", "[" + movie + "]");
            using var service = Service(transport, out _);
            var selected = service.SearchAsync("示例作品", default).GetAwaiter().GetResult().Single();
            Assert.Throws<MoviePilotException>(() => service.ResolveLocalMediaAsync(selected, 0, 1).GetAwaiter().GetResult());
            var result = service.ResolveLocalMediaAsync(selected, null, null).GetAwaiter().GetResult();
            Assert.Null(result.Season);
            Assert.Null(result.Episode);
            OnlyReads(transport, 3);
        });
        foreach (var pair in new (int? Season, int? Episode)[] { (null, 1), (0, null), (-1, 1), (0, 0), (10001, 1) })
            Test("MP 本机校正：缺失或无效季集不读取详情 " + pair, () =>
            {
                var transport = Answers("null").Answer("media/search?", "[" + Media() + "]");
                using var service = Service(transport, out _);
                var selected = service.SearchAsync("示例作品", default).GetAwaiter().GetResult().Single();
                Assert.Throws<MoviePilotException>(() => service.ResolveLocalMediaAsync(selected, pair.Season, pair.Episode).GetAwaiter().GetResult());
                OnlyReads(transport, 1);
            });
        Test("MP 本机校正：候选旧连接和无来源候选拒绝，不借当前身份", () =>
        {
            var transport = Answers("null").Answer("media/search?", "[" + Media() + "]");
            using var service = Service(transport, out var settings);
            var selected = service.SearchAsync("示例作品", default).GetAwaiter().GetResult().Single();
            Assert.Throws<MoviePilotException>(() => service.ResolveLocalMediaAsync(selected with { MediaSource = "" }, 0, 1).GetAwaiter().GetResult());
            settings.MoviePilot.Url = "https://changed.invalid:3001";
            Assert.Throws<MoviePilotException>(() => service.ResolveLocalMediaAsync(selected, 0, 1).GetAwaiter().GetResult());
            OnlyReads(transport, 1);
        });
        foreach (var path in new[] { "media/42?", "tmdb/42/" })
            Test("MP 本机校正：详情和单集读取途中切换连接拒绝 " + path, () =>
            {
                var transport = Answers("null", episodes: """[{"id":701,"season_number":0,"episode_number":1}]""").Answer("media/search?", "[" + Media() + "]");
                using var service = Service(transport, out var settings);
                var selected = service.SearchAsync("示例作品", default).GetAwaiter().GetResult().Single();
                transport.When(path, () => settings.MoviePilot.Username = "changed");
                Assert.Throws<OperationCanceledException>(() => service.ResolveLocalMediaAsync(selected, 0, 1).GetAwaiter().GetResult());
                OnlyReads(transport, path == "media/42?" ? 2 : 3);
            });
    }
}
