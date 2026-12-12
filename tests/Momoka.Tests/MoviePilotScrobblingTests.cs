using System.Net;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotScrobblingTests
{
    private const string Series = """
        {"media_source":"themoviedb","media_id":42,"type":"电视剧","title":"示例剧","original_title":"Fixture Show","year":2024}
        """;
    private const string Site = """
        {"media_source":"bangumi","media_id":85,"type":"电视剧","title":"示例剧 第二季","tmdb_id":42,"season":2}
        """;
    private const string Mapping = """
        {"media_source":"bangumi","media_id":"85","type":"tv","season":2,"tmdb_id":42,"tmdb_type":"tv","tmdb_season":2}
        """;
    private const string Episode = """[{"id":700,"show_id":42,"season_number":2,"episode_number":10}]""";
    private const string SeriesDetail = "/media/42?";
    private const string SiteDetail = "/media/85?";
    private const string MappingPath = "/media/mapping?";
    private const string EpisodePath = "/tmdb/42/2";
    private const string SearchPath = "/media/search?";
    private const string Secret = "unique-fixture-not-a-real-key";

    internal static void Register()
    {
        Test("MP 打格子：精确来源详情、原始季集和站点季号各自校验，只读确认 Bangumi 篇目", () =>
        {
            using var transport = new StubTransport()
                .Answer(SeriesDetail, Series.Replace("\"year\":2024", "\"year\":2024,\"bangumi_id\":85", StringComparison.Ordinal))
                .Answer(EpisodePath, Episode).Answer(SiteDetail, Site).Answer(MappingPath, Mapping);
            using var fixture = new ConnectedFixture(transport);
            var result = fixture.Resolve() ?? throw new AssertionException("应唯一确定");
            Assert.Equal("themoviedb", result.MediaSource);
            Assert.Equal("42", result.MediaId);
            Assert.Equal(42, result.TmdbId);
            Assert.Equal(700L, result.TmdbEpisodeId);
            Assert.Equal(2, result.Season);
            Assert.Equal(10, result.Episode);
            Assert.Equal(85L, result.BangumiId);
            Assert.Null(result.TmdbSeasonLastEpisode, "仅一个跳号集时，不能确定季末");
            Assert.True(fixture.Service.IsCurrentScrobblingConnection(result.ConnectionStamp));
            Assert.Contains("?media_source=themoviedb&type_name=%E7%94%B5%E8%A7%86%E5%89%A7", transport.Only(SeriesDetail).Url);
            Assert.Contains("?media_source=bangumi&type_name", transport.Only(SiteDetail).Url);
            Assert.Contains("?media_source=bangumi&media_id=85&type=tv&season=2", transport.Only(MappingPath).Url);
            foreach (var read in transport.SentTo("/api/v1/").Where(request => !request.Url.Contains("/login/", StringComparison.Ordinal)))
            {
                Assert.Equal("GET", read.Method);
                Assert.Equal("", read.Body);
                Assert.DoesNotContain(Secret, read.Url);
                Assert.DoesNotContain("episode_group", read.Url);
            }
        });
        foreach (var (label, detail) in new[]
        {
            ("主来源冲突", Series.Replace("themoviedb", "bangumi", StringComparison.Ordinal)),
            ("编号冲突", Series.Replace("\"media_id\":42", "\"media_id\":43", StringComparison.Ordinal)),
            ("主编号缺失", Series.Replace("\"media_id\":42", "\"tmdb_id\":42", StringComparison.Ordinal)),
            ("辅助编号冲突", Series.Replace("\"year\":2024", "\"year\":2024,\"tmdb_id\":43", StringComparison.Ordinal)),
            ("媒体类型冲突", Series.Replace("电视剧", "电影", StringComparison.Ordinal)),
            ("库的 TVDB 编号冲突", Series.Replace("\"year\":2024", "\"year\":2024,\"tvdb_id\":5", StringComparison.Ordinal))
        })
        {
            Test("MP 打格子：详情拒绝" + label, () =>
            {
                using var transport = new StubTransport().Answer(SeriesDetail, detail).Answer(EpisodePath, Episode);
                using var fixture = new ConnectedFixture(transport);
                Assert.Null(fixture.Resolve(new Dictionary<string, string> { ["Tmdb"] = "42", ["Tvdb"] = "6" }));
                Assert.Equal(0, transport.Count(EpisodePath));
            });
        }
        foreach (var (label, episodes) in new[]
        {
            ("重复集", "[" + Episode[1..^1] + "," + Episode[1..^1] + "]"),
            ("目标季不符", Episode.Replace("\"season_number\":2", "\"season_number\":1", StringComparison.Ordinal)),
            ("未收录目标集", Episode.Replace("\"episode_number\":10", "\"episode_number\":11", StringComparison.Ordinal)),
            ("所属父剧不符", Episode.Replace("\"show_id\":42", "\"show_id\":43", StringComparison.Ordinal)),
            ("显式父剧无效", Episode.Replace("\"show_id\":42", "\"show_id\":0", StringComparison.Ordinal)),
            ("集编号无效", Episode.Replace("\"id\":700", "\"id\":0", StringComparison.Ordinal)),
            ("空季", "[]")
        })
        {
            Test("MP 打格子：仅同步 Bangumi 时拒绝" + label, () =>
            {
                using var transport = new StubTransport().Answer(SeriesDetail, Series).Answer(EpisodePath, episodes);
                using var fixture = new ConnectedFixture(transport);
                Assert.Null(fixture.Resolve());
                Assert.Equal(0, transport.SentTo(SearchPath).Count);
            });
        }
        foreach (var (label, mapping) in new[]
        {
            ("对应不同季", Mapping.Replace("\"tmdb_season\":2", "\"tmdb_season\":1", StringComparison.Ordinal)),
            ("对应不同来源", Mapping.Replace("\"media_source\":\"bangumi\"", "\"media_source\":\"douban\"", StringComparison.Ordinal)),
            ("对应不同来源季", Mapping.Replace("\"season\":2", "\"season\":1", StringComparison.Ordinal)),
            ("对应不同剧", Mapping.Replace("\"tmdb_id\":42", "\"tmdb_id\":43", StringComparison.Ordinal)),
            ("缺少目标季", Mapping.Replace("\"tmdb_season\":2", "\"tmdb_season\":null", StringComparison.Ordinal)),
            ("服务没找到对应关系", "null")
        })
        {
            Test("MP 打格子：站点关系" + label + "只保留核实过的 TMDB 季集", () =>
            {
                using var transport = new StubTransport().Answer(SeriesDetail, Series).Answer(EpisodePath, Episode)
                    .Answer(SearchPath, "[" + Site + "]").Answer(SiteDetail, Site).Answer(MappingPath, mapping);
                using var fixture = new ConnectedFixture(transport);
                var result = fixture.Resolve() ?? throw new AssertionException("应保留独立确认的 TMDB 季集");
                Assert.Equal(700L, result.TmdbEpisodeId);
                Assert.Null(result.BangumiId);
                Assert.DoesNotContain("media/mapping/match", string.Join(',', transport.SentTo("/media/").Select(request => request.Url)));
            });
        }
        Test("MP 打格子：无库 ID 时唯一标题及年份须回读，Bangumi 第二季用明确季名定位并核验共享关系", () =>
        {
            using var transport = new StubTransport()
                .Answer("&media_source=themoviedb", "[" + Series + "]")
                .Answer("&media_source=bangumi", "[" + Site + "]")
                .Answer(SeriesDetail, Series.Replace("\"year\":2024", "\"year\":2024,\"season_info\":[{\"season_number\":2,\"name\":\"独立季名\"}]", StringComparison.Ordinal))
                .Answer(EpisodePath, Episode).Answer(SiteDetail, Site).Answer(MappingPath, Mapping);
            using var fixture = new ConnectedFixture(transport);
            var result = fixture.Resolve(new Dictionary<string, string>()) ?? throw new AssertionException("应识别父剧及对应篇目");
            Assert.Equal(85L, result.BangumiId);
            Assert.Equal(1, transport.Count(SeriesDetail));
            Assert.Contains(Uri.EscapeDataString("独立季名"), transport.Only("&media_source=bangumi").Url);
        });
        Test("MP 打格子：IMDb 原编号识别父剧，不用标题首条结果补猜", () =>
        {
            const string native = """
                {"media_source":"imdb","media_id":"tt0123456","imdb_id":"tt0123456","tmdb_id":42,"type":"电视剧"}
                """;
            using var transport = new StubTransport().Answer("/media/tt0123456?", native)
                .Answer(SeriesDetail, Series).Answer(EpisodePath, Episode);
            using var fixture = new ConnectedFixture(transport);
            var result = fixture.Resolve(new Dictionary<string, string> { ["Imdb"] = "tt0123456" });
            Assert.Equal(700L, result?.TmdbEpisodeId);
            Assert.Contains("media_source=imdb", transport.Only("/media/tt0123456?").Url);
            Assert.Equal(0, transport.Count("&media_source=themoviedb"));
        });
        Test("MP 打格子：同名同年份多候选，无论搜索返回顺序均不采用", () =>
        {
            var other = Series.Replace("\"media_id\":42", "\"media_id\":43", StringComparison.Ordinal);
            using var transport = new StubTransport().Answer("&media_source=themoviedb", "[" + Series + "," + other + "]");
            using var fixture = new ConnectedFixture(transport);
            Assert.Null(fixture.Resolve(new Dictionary<string, string>()));
            Assert.Equal(0, transport.SentTo(SeriesDetail).Count);
        });
        Test("MP 打格子：内嵌章节关系已收录的请求无需额外查 Bangumi 候选", () =>
        {
            const string series = """
                {"media_source":"themoviedb","media_id":"45790","type":"电视剧","title":"示例剧"}
                """;
            const string episodes = """[{"id":42,"season_number":6,"episode_number":10}]""";
            using var transport = new StubTransport().Answer("/media/45790?", series).Answer("/tmdb/45790/6", episodes);
            using var fixture = new ConnectedFixture(transport);
            var result = fixture.Service.ResolveScrobblingEpisodeAsync("示例剧", null, null,
                new Dictionary<string, string> { ["Tmdb"] = "45790" }, 6, 10, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(42L, result?.TmdbEpisodeId);
            Assert.Equal(0, transport.SentTo("&media_source=bangumi").Count);
        });
        Test("MP 打格子：站点读取遇调用方取消时终止匹配", () =>
        {
            using var transport = new StubTransport().Answer(SeriesDetail, Series).Answer(EpisodePath, Episode)
                .Answer(SiteDetail, Site).Answer(MappingPath, Mapping);
            using var fixture = new ConnectedFixture(transport);
            using var cancellation = new CancellationTokenSource();
            transport.When(SiteDetail, cancellation.Cancel);
            var ids = new Dictionary<string, string> { ["Bangumi"] = "85", ["Tmdb"] = "42" };
            Assert.Throws<OperationCanceledException>(() => fixture.Resolve(ids, cancellationToken: cancellation.Token));
            Assert.Equal(0, transport.Count(MappingPath));
        });
        Test("MP 打格子：已有站点编号及明确第一季，老版本缺共享接口仍可核验直给篇目", () =>
        {
            const string firstSeason = """
                {"media_source":"bangumi","media_id":85,"type":"电视剧","title":"示例剧","tmdb_id":42,"season":1}
                """;
            using var transport = new StubTransport().Answer(SeriesDetail, Series)
                .Answer("/tmdb/42/1", Episode.Replace("\"season_number\":2", "\"season_number\":1", StringComparison.Ordinal))
                .Answer(SiteDetail, firstSeason).Fail(MappingPath, HttpStatusCode.NotImplemented);
            using var fixture = new ConnectedFixture(transport);
            var result = fixture.Resolve(new Dictionary<string, string> { ["Tmdb"] = "42", ["Bangumi"] = "85" }, season: 1);
            Assert.Equal(85L, result?.BangumiId);
            Assert.Equal(700L, result?.TmdbEpisodeId);
        });
        Test("MP 打格子：媒体库直给 Bangumi 第一季编号时只核实原作品，不借 TMDB 坐标", () =>
        {
            const string native = """
                {"media_source":"bangumi","media_id":"85","type":"电视剧","title":"示例剧","tmdb_id":42}
                """;
            using var transport = new StubTransport().Answer(SiteDetail, native);
            using var fixture = new ConnectedFixture(transport);
            var result = fixture.Resolve(new Dictionary<string, string> { ["Bangumi"] = "85" }, season: 1, episode: 1);
            Assert.Equal("bangumi", result?.MediaSource);
            Assert.Equal(85L, result?.BangumiId);
            Assert.Null(result?.TmdbId);
            Assert.Null(result?.TmdbEpisodeId);
            Assert.Equal(0, transport.SentTo(MappingPath).Count);
            Assert.Equal(0, transport.Count(SeriesDetail));
            Assert.Equal(1, transport.Count(SiteDetail));
        });
        Test("MP 打格子：来源编号冲突、非法路径、缺失年份、未连接均拦截读请求", () =>
        {
            using var transport = new StubTransport();
            using var fixture = new ConnectedFixture(transport, connect: false);
            Assert.Null(fixture.Resolve());
            Assert.Equal("", fixture.Service.ScrobblingConnectionStamp);
            Assert.Equal(0, transport.Total);
            fixture.Connect();
            Assert.Null(fixture.Resolve(new Dictionary<string, string> { ["Tmdb"] = "42", ["tmdb"] = "43" }));
            Assert.Null(fixture.Resolve(new Dictionary<string, string> { ["Tmdb"] = @"C:\private\data" }));
            Assert.Null(fixture.Resolve(new Dictionary<string, string>(), title: @"C:\private\data", originalTitle: null));
            Assert.Null(fixture.Resolve(new Dictionary<string, string>(), year: null));
            Assert.Equal(2, transport.Total);
        });
        Test("MP 打格子：在途请求遇 A→B→A 同配置回切，旧结果和旧戳均不得恢复", () =>
        {
            using var transport = new StubTransport().Answer(SeriesDetail, Series).Answer(EpisodePath, Episode);
            using var fixture = new ConnectedFixture(transport);
            var stamp = fixture.Service.ScrobblingConnectionStamp;
            transport.When(SeriesDetail, () =>
            {
                fixture.Settings.MoviePilot.Url = "https://another.invalid:3001";
                fixture.Settings.MoviePilot.Url = "https://fixture.invalid:3001";
            });
            Assert.Throws<OperationCanceledException>(() => fixture.Resolve());
            Assert.Equal(0, transport.Count(EpisodePath));
            fixture.Connect();
            Assert.False(fixture.Service.IsCurrentScrobblingConnection(stamp));
            Assert.True(fixture.Service.ScrobblingConnectionStamp.Length > 0);
        });
        Test("MP 打格子：季集连续、无重号且资料总集数一致时提供季末", () =>
        {
            var series = Series.Replace("\"year\":2024",
                "\"year\":2024,\"season_info\":[{\"season_number\":2,\"episode_count\":10}]", StringComparison.Ordinal);
            var season = Enumerable.Range(1, 10).Reverse().Select(number => FormattableString.Invariant(
                $"{{\"id\":{700 + number},\"show_id\":42,\"season_number\":2,\"episode_number\":{number}}}"));
            var consecutive = "[" + string.Join(',', season) + "]";
            using var transport = new StubTransport().Answer(SeriesDetail, series).Answer(EpisodePath, consecutive);
            using var fixture = new ConnectedFixture(transport);
            Assert.Equal(10, fixture.Resolve()?.TmdbSeasonLastEpisode);

            transport.Answer(EpisodePath, consecutive.Replace("\"episode_number\":8", "\"episode_number\":9", StringComparison.Ordinal));
            Assert.Null(fixture.Resolve()?.TmdbSeasonLastEpisode);

            transport.Answer(EpisodePath, consecutive);
            transport.Answer(SeriesDetail, series.Replace("\"episode_count\":10", "\"episode_count\":11", StringComparison.Ordinal));
            Assert.Null(fixture.Resolve()?.TmdbSeasonLastEpisode);
        });
        Test("MP 打格子：上游回显密钥时只将本地错误及状态交给调用方", () =>
        {
            using var transport = new StubTransport().Sequence(SeriesDetail, (HttpStatusCode.Forbidden, "{\"message\":\"" + Secret + "\"}"));
            using var fixture = new ConnectedFixture(transport);
            var error = Assert.Catch<MoviePilotException>(() => fixture.Resolve());
            Assert.Equal(HttpStatusCode.Forbidden, error.Status);
            Assert.DoesNotContain(Secret, error.ToString());
            Assert.DoesNotContain(Secret, transport.Only(SeriesDetail).Url);
            Assert.Null(typeof(MoviePilotException).GetProperty("Body"));
            Assert.Null(error.InnerException);
        });
        Test("MP 打格子：只读识别响应超过大小上限即停止", () =>
        {
            using var transport = new StubTransport().Understate(SeriesDetail, Series, 9 * 1024 * 1024);
            using var fixture = new ConnectedFixture(transport);
            Assert.Throws<MoviePilotException>(() => fixture.Resolve());
            Assert.Equal(0, transport.SentTo(EpisodePath).Count);
        });
    }

    private sealed class ConnectedFixture : IDisposable
    {
        private readonly MoviePilotClient _client;
        internal AppSettings Settings { get; } = new();
        internal MoviePilotService Service { get; }

        internal ConnectedFixture(StubTransport transport, bool connect = true)
        {
            Settings.MoviePilot.Enabled = true;
            Settings.MoviePilot.Url = "https://fixture.invalid:3001";
            Settings.MoviePilot.Username = "fixture";
            var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
            credentials.SetPassword(Settings.MoviePilot, Secret);
            transport.Answer("/login/access-token", "{\"access_token\":\"" + Secret + "\"}");
            transport.Answer("/dashboard/system", "{}");
            _client = new MoviePilotClient(transport);
            Service = new MoviePilotService(_client, credentials, Settings);
            if (connect) Connect();
        }

        internal void Connect() => Assert.True(Service.RefreshAvailabilityAsync().GetAwaiter().GetResult());

        internal MoviePilotScrobblingMatch? Resolve(IReadOnlyDictionary<string, string>? ids = null, int season = 2,
            string title = "示例剧", string? originalTitle = "Fixture Show", int? year = 2024, int episode = 10,
            CancellationToken cancellationToken = default) =>
            Service.ResolveScrobblingEpisodeAsync(title, originalTitle, year,
                ids ?? new Dictionary<string, string> { ["Tmdb"] = "42" }, season, episode,
                cancellationToken).GetAwaiter().GetResult();

        public void Dispose()
        {
            Service.Dispose();
            _client.Dispose();
        }
    }
}
