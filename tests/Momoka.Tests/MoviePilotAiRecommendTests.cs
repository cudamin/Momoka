using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotAiRecommendTests
{
    private const string Session = "{\"access_token\":\"anonymous-ai-token\",\"token_type\":\"bearer\",\"user_name\":\"fixture\",\"super_user\":false}";

    public static void Register()
    {
        Test("MoviePilot AI 推荐：资源过滤后仍保留服务端原始索引", () =>
        {
            var rows = MoviePilotMediaParser.ParseResources(Json("[{\"torrent_info\":{\"title\":\"第一条\"}},{\"torrent_info\":{\"site_name\":\"缺标题，解析时跳过\"}},{\"torrent_info\":{\"title\":\"第三条\"}}]"), null, null);

            Assert.Equal(2, rows.Count);
            Assert.Equal<int?>(0, rows[0].SearchResultIndex);
            Assert.Equal<int?>(2, rows[1].SearchResultIndex, "索引指向上游结果数组，不是解析后行号");
        });

        Test("MoviePilot AI 推荐：筛选索引按 POST 原样传给推荐端点", () =>
        {
            using var transport = Transport().Answer("search/recommend", "{\"success\":true,\"data\":{\"status\":\"running\"}}");
            using var service = Service(transport);
            var status = service.RecommendSearchResultsAsync(service.ConnectionStamp, [2, 0], false, false, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.Equal("running", status.State);
            var sent = transport.Only("search/recommend");
            Assert.Equal("POST", sent.Method);
            Assert.Equal("{\"filtered_indices\":[2,0]}", sent.Body);
            Assert.Contains("/api/v1/search/recommend", sent.Url);
        });

        Test("MoviePilot AI 推荐：只读轮询仅发送 check_only", () =>
        {
            using var transport = Transport().Answer("search/recommend", "{\"success\":true,\"data\":{\"status\":\"completed\",\"results\":[3,1]}}");
            using var service = Service(transport);
            var status = service.RecommendSearchResultsAsync(service.ConnectionStamp, null, true, false, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.Equal("completed", status.State);
            Assert.Equal("3,1", string.Join(',', status.Results));
            Assert.Equal("{\"check_only\":true}", transport.Only("search/recommend").Body);
        });

        Test("MoviePilot AI 推荐：状态集合正确解析并拒绝无效响应与索引", () =>
        {
            foreach (var state in new[] { "disabled", "idle", "running", "completed", "error" })
                Assert.Equal(state, MoviePilotAiRecommendStatus.Parse(Json("{\"status\":\"" + state + "\"}")).State);
            foreach (var invalid in new[]
            {
                "null", "[]", "{}", "{\"status\":\"unknown\"}",
                "{\"status\":\"completed\",\"results\":{} }",
                "{\"status\":\"completed\",\"results\":[-1]}",
                "{\"status\":\"completed\",\"results\":[1.5]}"
            })
                Assert.Catch<MoviePilotException>(() => MoviePilotAiRecommendStatus.Parse(Json(invalid)));
        });

        Test("MoviePilot AI 推荐：check_only 错误状态可安全投影以便重试", () =>
        {
            using (var transport = Transport().Answer("search/recommend", "{\"success\":false,\"message\":\"anonymous-recommend-error\",\"data\":{\"status\":\"error\"}}"))
            using (var service = Service(transport))
            {
                var status = service.RecommendSearchResultsAsync(
                    service.ConnectionStamp, null, true, false, CancellationToken.None).GetAwaiter().GetResult();
                Assert.Equal("error", status.State);
                Assert.Equal(1, transport.Count("search/recommend"));
            }

            using (var transport = Transport().Answer("search/recommend", "{\"success\":false,\"message\":\"anonymous-recommend-error\",\"data\":{\"status\":\"idle\"}}"))
            using (var service = Service(transport))
            {
                var error = Assert.Catch<MoviePilotException>(() => service.RecommendSearchResultsAsync(
                    service.ConnectionStamp, null, true, false, CancellationToken.None).GetAwaiter().GetResult());
                Assert.DoesNotContain("anonymous-recommend-error", error.ToString());
            }

            using (var cancellation = new CancellationTokenSource())
            using (var transport = Transport().Answer("search/recommend", "{\"success\":true,\"data\":{\"status\":\"running\"}}")
                .When("search/recommend", cancellation.Cancel))
            using (var service = Service(transport))
            {
                Assert.Catch<OperationCanceledException>(() => service.RecommendSearchResultsAsync(
                    service.ConnectionStamp, null, true, false, cancellation.Token).GetAwaiter().GetResult());
            }
        });

        Test("MoviePilot AI 推荐：空、重复和越界筛选均不发送请求", () =>
        {
            using var transport = Transport();
            using var service = Service(transport);
            foreach (var indices in new IReadOnlyList<int>[] { [], [1, 1], [-1], [100_001], Enumerable.Range(0, 2001).ToArray() })
                Assert.Catch<MoviePilotException>(() => service.RecommendSearchResultsAsync(
                    service.ConnectionStamp, indices, false, false, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(0, transport.Count("search/recommend"));
        });
    }

    private static StubTransport Transport() => new StubTransport().Answer("login/access-token", Session);

    private static MoviePilotService Service(StubTransport transport)
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "https://fixture.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(settings.MoviePilot, "fixture");
        return new(new MoviePilotClient(transport), new MoviePilotCredentials(PassthroughSecretProtector.Instance), settings);
    }

    private static JsonElement Json(string source)
    {
        using var document = JsonDocument.Parse(source);
        return document.RootElement.Clone();
    }
}
