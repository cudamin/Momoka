using System.Net;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Scrobbling;

namespace Momoka.Tests;

internal static partial class ScrobblingServiceTests
{
    private static void RegisterDoubanSiteSearch()
    {
        foreach (var example in new[] { "unique", "ambiguous", "unknown-year", "wrong-detail", "wrong-year", "wrong-count",
            "partial", "moviepilot-error", "rejected-result", "provided-id", "library-year", "multiple-seasons",
            "translated-title", "translated-detail", "translated-ambiguous", "translated-wrong-year", "translated-rejected" })
            Case($"豆瓣网站回退：{example}", async () =>
            {
                const string series = """
                    {"media_source":"themoviedb","media_id":42,"type":"电视剧","title":"示例剧","original_title":"Fixture Original",
                     "year":2024,"number_of_seasons":1,"season_info":[{"season_number":1,"episode_count":1}]}
                    """;
                using var responses = new StubTransport()
                    .Answer("/login/access-token", """{"access_token":"anonymous-only"}""")
                    .Answer("/dashboard/system", "{}")
                    .Answer("/media/42?", example == "multiple-seasons" ? series.Replace("seasons\":1", "seasons\":2") : series)
                    .Answer("/tmdb/42/1", """[{"id":700,"show_id":42,"season_number":1,"episode_number":1}]""");
                if (example == "moviepilot-error") responses.Fail("/media/search?", HttpStatusCode.BadGateway);
                else responses.Answer("/media/search?", example == "rejected-result"
                    ? """[{"media_source":"douban","media_id":2,"type":"电视剧","title":"冲突条目"}]"""
                    : """{"success":true,"data":[]}""");
                using var client = new MoviePilotClient(responses);
                using var fixture = new Fixture { SeriesName = "示例剧" };
                fixture.Enable(ScrobblingProvider.Douban);
                fixture.SeriesProviderIds["Tmdb"] = "42";
                if (example == "provided-id") fixture.SeriesProviderIds["Douban"] = "111";
                if (example == "library-year") fixture.SeriesYear = 2020;
                fixture.Settings.MoviePilot.Enabled = true;
                fixture.Settings.MoviePilot.Url = "https://fixture.invalid:3001";
                fixture.Settings.MoviePilot.Username = "fixture";
                var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
                credentials.SetPassword(fixture.Settings.MoviePilot, "anonymous-only");
                using var moviePilot = new MoviePilotService(client, credentials, fixture.Settings);
                Assert.True(await moviePilot.RefreshAvailabilityAsync());
                var target = new ScrobblingCandidate(84, "示例剧 Fixture Original", 2024, null);
                var translated = new ScrobblingCandidate(84, "译名不同 Original", 2024, null);
                fixture.Douban.SearchPage = example switch
                {
                    "ambiguous" => [target, target with { Id = 85 }],
                    "unknown-year" => [target, target with { Id = 85, Year = null }],
                    "partial" => [],
                    "translated-title" or "translated-detail" => [translated],
                    "translated-ambiguous" => [translated, translated with { Id = 85, Title = "译名不同乙" }],
                    "translated-wrong-year" => [translated with { Year = 2023 }],
                    "translated-rejected" => [target with { Year = 2023 }, translated],
                    _ => [target]
                };
                fixture.Douban.SearchDetail = new(84, example switch
                {
                    "wrong-detail" => "示例剧 续篇",
                    "translated-detail" => "无关条目",
                    _ when example.StartsWith("translated", StringComparison.Ordinal) => "译名不同",
                    _ => "示例剧 Fixture Original"
                }, example == "wrong-count" ? 2 : 1)
                { Year = example == "wrong-year" ? 2023 : 2024 };
                using var service = new ScrobblingService(fixture.Settings, PassthroughSecretProtector.Instance,
                    fixture.Bangumi, fixture.Douban, null, identityLookup: moviePilot);
                await service.CreateAttempt(fixture.Ticket(), fixture.Scope, Request())!.FinishAsync(90, true);
                Assert.Equal(example switch
                {
                    "unique" or "translated-title" => "84:doing,84:done",
                    "wrong-count" => "84:doing",
                    _ => ""
                }, fixture.Douban.Describe());
                var mayQuery = example is "unique" or "ambiguous" or "unknown-year" or "wrong-detail" or "wrong-year"
                    or "wrong-count" or "partial" or "translated-title" or "translated-detail" or "translated-ambiguous"
                    or "translated-wrong-year" or "translated-rejected";
                Assert.Equal(mayQuery ? "示例剧" : "", string.Join(",", fixture.Douban.Searches));
            });
    }
}
