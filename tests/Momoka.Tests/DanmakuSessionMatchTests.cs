using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Diagnostics;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuSessionTests
{
    private const string EmptyAnimesJson = """{"success":true,"errorCode":0,"animes":[]}""";

    private static void RegisterMatchRecoveryTests()
    {
        Test("弹幕会话：自动匹配官方按 TMDB、片名与完整目录三级回退", () =>
        {
            foreach (var tier in new[] { "tmdb", "title", "catalog" })
            {
                InFixture(f =>
                {
                    f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    var item = Episode(id: "ep-55", title: "药屋少女的呢喃", episode: 55);
                    var parent = new EmbyItem
                    {
                        Id = "series-1",
                        Type = EmbyItemType.Series,
                        Name = "药屋少女的呢喃",
                        ProviderIds = { ["Tmdb"] = "123456" }
                    };
                    f.CommentBodies["official:40001"] = CommentsJson(("2,1,16777215,user", "TMDB 通道弹幕"));
                    f.CommentBodies["official:40002"] = CommentsJson(("2,1,16777215,user", "片名通道弹幕"));
                    f.CommentBodies["official:40003"] = CommentsJson(("2,1,16777215,user", "目录通道弹幕"));
                    f.TmdbSearchBody = tier == "tmdb"
                        ? """{"success":true,"errorCode":0,"animes":[{"animeId":5,"animeTitle":"药屋少女的呢喃 续篇","episodes":[{"episodeId":40001,"episodeTitle":"第55话"}]}]}"""
                        : EmptyAnimesJson;
                    f.OfficialSearchBody = tier == "title"
                        ? """{"success":true,"errorCode":0,"animes":[{"animeId":5,"animeTitle":"药屋少女的呢喃","episodes":[{"episodeId":40002,"episodeTitle":"第55话"}]}]}"""
                        : EmptyAnimesJson;
                    var catalogBody = """{"success":true,"errorCode":0,"animes":[{"animeId":5,"animeTitle":"药屋少女的呢喃 续篇","episodes":[{"episodeId":40003,"episodeTitle":"S7 Maomao no Hitorigoto Episode 55"}]}]}""";
                    f.Transport.Handler = (request, _) =>
                    {
                        if (request.Uri.AbsolutePath == "/api/v2/search/episodes"
                            && request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)
                            && request.Uri.Query.Contains("tmdbId=", StringComparison.Ordinal)
                            && !request.Uri.Query.Contains("episode=", StringComparison.Ordinal))
                            return Task.FromResult(Reply(catalogBody));
                        return Task.FromResult(f.DefaultResponse(request));
                    };
                    f.Session.Reset(item, parent);
                    Await(f.Session.AutoMatchAsync(item));
                    var searches = f.Transport.Requests
                        .Where(request => request.Uri.AbsolutePath == "/api/v2/search/episodes").ToArray();
                    var expectedId = tier == "tmdb" ? 40001 : tier == "title" ? 40002 : 40003;
                    Assert.Equal(1, f.Session.DandanCount, tier);
                    Assert.Equal(1, f.Session.Comments.Count, tier);
                    Assert.Equal(expectedId, f.Session.DandanEpisode!.EpisodeId, tier);
                    Assert.True(f.Session.Fetched, tier);
                    Assert.Equal(0, f.Host.Notices.Count, tier);
                    Assert.Equal(tier == "tmdb" ? 1 : tier == "title" ? 2 : 3, searches.Length, tier);
                    Assert.Contains("tmdbId=123456", searches[0].Uri.Query, tier);
                    Assert.Contains("episode=55", searches[0].Uri.Query, tier);
                    if (tier != "tmdb")
                    {
                        Assert.DoesNotContain("tmdbId=", searches[1].Uri.Query, tier);
                        Assert.Contains("episode=55", searches[1].Uri.Query, tier);
                    }
                    if (tier == "catalog")
                    {
                        Assert.Contains("tmdbId=123456", searches[2].Uri.Query, tier);
                        Assert.DoesNotContain("episode=", searches[2].Uri.Query, tier);
                    }
                    var comment = f.Transport.Requests.Single(request =>
                        request.Uri.AbsolutePath == $"/api/v2/comment/{expectedId}");
                    Assert.NotNull(comment);
                });
            }
        });

        Test("弹幕会话：播放中打开自动匹配立即匹配当前条目", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                f.Settings.Danmaku.AutoMatch = false;
                var movie = Movie("测试作品", 2025);
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                f.Session.Reset(movie);
                Assert.Null(f.Session.StartupTask);
                f.Settings.Danmaku.AutoMatch = true;
                f.Session.OnSettingsChanged();
                Await(f.Session.SettingsTask);
                Assert.Equal(330001, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.True(f.Session.Fetched);
            });
        });

        Test("弹幕会话：已加载零条弹幕库时开启自动匹配不覆盖用户选择，未加载时仍立即匹配", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                f.Settings.Danmaku.AutoMatch = false;
                f.CommentBodies["official:230001"] = """{"count":0,"comments":[]}""";
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "空库作品", "第1话")).GetAwaiter().GetResult();
                Assert.True(f.Session.Fetched);
                Assert.Equal(0, f.Session.DandanCount);
                Assert.Equal(0, f.Session.Comments.Count);
                Assert.Equal(230001L, f.Session.DandanEpisode!.EpisodeId);
                f.Settings.Danmaku.AutoMatch = true;
                f.Session.OnSettingsChanged();
                Assert.Null(f.Session.SettingsTask);
                Assert.False(f.Transport.Requests.Any(request =>
                    request.Uri.AbsolutePath.Contains("/search/", StringComparison.Ordinal)));
                Assert.True(f.Session.Fetched);
                Assert.Equal(0, f.Session.DandanCount);
                Assert.Equal(230001L, f.Session.DandanEpisode!.EpisodeId);
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                f.Settings.Danmaku.AutoMatch = false;
                var movie = Movie("测试作品", 2025);
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                f.Session.Reset(movie);
                f.Settings.Danmaku.AutoMatch = true;
                f.Session.OnSettingsChanged();
                Assert.NotNull(f.Session.SettingsTask);
                Await(f.Session.SettingsTask);
                Assert.True(f.Session.Fetched);
                Assert.Equal(330001L, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(1, f.Session.DanmuApiCount);
            });
        });

        Test("弹幕会话：官方 TMDB 通道非限流错误回退片名通道", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                var movie = MovieWithTmdb();
                f.OfficialSearchBody = """{"success":true,"errorCode":0,"animes":[{"animeId":23,"animeTitle":"测试作品","episodes":[{"episodeId":230001,"episodeTitle":"正片"}]}]}""";
                f.Transport.Handler = (request, _) =>
                {
                    if (request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        && request.Uri.Query.Contains("tmdbId=", StringComparison.Ordinal))
                        return Task.FromResult(Reply("""{"success":false,"errorCode":500,"errorMessage":"TMDB 通道异常"}"""));
                    return Task.FromResult(f.DefaultResponse(request));
                };
                f.Session.Reset(movie);
                Await(f.Session.AutoMatchAsync(movie));
                Assert.Equal(230001, f.Session.DandanEpisode!.EpisodeId);
                var searches = f.Transport.Requests
                    .Where(request => request.Uri.AbsolutePath == "/api/v2/search/episodes").ToArray();
                Assert.Equal(2, searches.Length, "TMDB 通道出错后换片名通道");
                Assert.Contains("tmdbId=209867", searches[0].Uri.Query);
                Assert.DoesNotContain("tmdbId=", searches[1].Uri.Query);
                Assert.Equal(0, f.Host.Notices.Count);
            });
        });

        Test("弹幕会话：429 限流停止官方后续查询且不回显正文，Both 源继续使用 danmu_api", () =>
        {
            const string sentinel = "RATE_LIMIT_BODY_SENTINEL_9f2c";
            var ring = new RingBufferLogSink(200);
            Log.UseSink(ring);
            try
            {
                InFixture(f =>
                {
                    f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                    f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    var movie = MovieWithTmdb();
                    var limit = $$"""{"success":false,"errorCode":429,"errorMessage":"{{sentinel}}"}""";
                    f.Transport.Handler = (request, _) => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        ? Task.FromResult(Reply(limit))
                        : Task.FromResult(f.DefaultResponse(request));
                    f.Session.Reset(movie);
                    f.Session.OnScriptReady(1);
                    Await(f.Session.AutoMatchAsync(movie));
                    var official = f.Transport.Requests
                        .Where(request => request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    Assert.Equal(1, official.Length, "429 后不应再发片名或目录查询");
                    Assert.Contains("tmdbId=209867", official[0].Uri.Query);
                    Assert.Equal(0, f.Host.Count<DanmakuCommand.Begin>());
                    Assert.False(f.Session.Fetched);
                    Assert.Equal(1, f.Host.Notices.Count);
                    Assert.Equal(DanmakuNoticeLevel.Warning, f.Host.Notices[0].Level);
                    Assert.Contains("受限", f.Session.Status);
                    Assert.Contains("受限", f.Host.Notices[0].Message);
                    Assert.DoesNotContain(sentinel, f.Session.Status);
                    Assert.DoesNotContain(sentinel, f.Host.Notices[0].Message);
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.Contains("弹幕自动匹配失败", logs);
                    Assert.DoesNotContain(sentinel, logs);
                    Assert.DoesNotContain("danmu.test", logs);
                });

                InFixture(f =>
                {
                    f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                    f.Settings.Danmaku.Source = DanmakuSourceMode.Both;
                    var movie = MovieWithTmdb();
                    var limit = $$"""{"success":false,"errorCode":429,"errorMessage":"{{sentinel}}"}""";
                    f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                    f.Transport.Handler = (request, _) => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        && request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)
                            ? Task.FromResult(Reply(limit))
                            : Task.FromResult(f.DefaultResponse(request));
                    f.Session.Reset(movie);
                    f.Session.OnScriptReady(1);
                    Await(f.Session.AutoMatchAsync(movie));
                    var official = f.Transport.Requests
                        .Where(request => request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)
                            && request.Uri.AbsolutePath.StartsWith("/api/v2/search/", StringComparison.Ordinal))
                        .ToArray();
                    Assert.Equal(1, official.Length, "官方 429 不影响另一来源");
                    Assert.Equal(330001, f.Session.DanmuApiEpisode!.EpisodeId);
                    Assert.Equal(1, f.Session.DanmuApiCount);
                    Assert.True(f.Session.Fetched);
                    Assert.Null(f.Session.DandanEpisode);
                    Assert.Equal(0, f.Host.Notices.Count);
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.DoesNotContain(sentinel, logs);
                    Assert.DoesNotContain(sentinel, f.Session.Status);
                });
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Test("弹幕会话：danmu_api 零条弹幕轮换同作品镜像，耗尽时列出候选且截断不切换", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var movie = Movie("测试作品", 2025);
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                f.CustomSearchBody = """
                    {"success":true,"errorCode":0,"animes":[
                      {"animeId":31,"animeTitle":"测试作品 (2025) from mirror-a","episodes":[{"episodeId":330001,"episodeTitle":"正片"}]},
                      {"animeId":32,"animeTitle":"测试作品 (2025) from mirror-b","episodes":[{"episodeId":330005,"episodeTitle":"正片"}]}
                    ]}
                    """;
                f.CommentBodies["custom:330001"] = CommentsJson();
                f.CommentBodies["custom:330005"] = CommentsJson(("6,1,16777215,user", "镜像弹幕"));
                f.Session.Reset(movie);
                f.Session.OnScriptReady(1);
                Await(f.Session.AutoMatchAsync(movie));
                Assert.Equal(330005, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Equal(1, f.Session.Comments.Count);
                Assert.True(f.Session.Fetched);
                Assert.Equal(0, f.Session.Candidates.Count);
                Assert.Equal(0, f.Host.Notices.Count);
                var comments = f.Transport.Requests
                    .Where(request => request.Uri.AbsolutePath.StartsWith("/api/v2/comment/", StringComparison.Ordinal))
                    .Select(request => request.Uri.AbsolutePath).ToArray();
                Assert.Equal(2, comments.Length, "候选先试读再命中缓存，不应重复请求");
                Assert.True(comments.Contains("/api/v2/comment/330001"));
                Assert.True(comments.Contains("/api/v2/comment/330005"));
            });

            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var movie = Movie("测试作品", 2025);
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                f.CustomSearchBody = """
                    {"success":true,"errorCode":0,"animes":[
                      {"animeId":31,"animeTitle":"测试作品 (2025) from mirror-a","episodes":[{"episodeId":330001,"episodeTitle":"正片"}]},
                      {"animeId":32,"animeTitle":"测试作品 (2025) from mirror-b","episodes":[{"episodeId":330005,"episodeTitle":"正片"}]}
                    ]}
                    """;
                f.CommentBodies["custom:330001"] = CommentsJson();
                f.CommentBodies["custom:330005"] = CommentsJson();
                f.Session.Reset(movie);
                f.Session.OnScriptReady(1);
                Await(f.Session.AutoMatchAsync(movie));
                Assert.Equal(330001, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(0, f.Session.Comments.Count);
                Assert.True(f.Session.Fetched);
                Assert.Equal(330005, f.Session.Candidates.Single().EpisodeId);
                Assert.Equal(DanmakuSource.DanmuApi, f.Session.CandidatesSource);
                Assert.Contains("已列出同作品候选", f.Session.Status);
                Assert.Equal(1, f.Host.Notices.Count);
                Assert.True(f.Host.Notices[0].MatchFailed);
                Assert.Contains("已列出同作品候选", f.Host.Notices[0].Message);
            });

            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var movie = Movie("测试作品", 2025);
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                f.CustomSearchBody = HugeSearchJson(1001, "测试作品 (2025) from mirror-a");
                f.CommentBodies["custom:330001"] = CommentsJson();
                f.Session.Reset(movie);
                f.Session.OnScriptReady(1);
                Await(f.Session.AutoMatchAsync(movie));
                Assert.Equal(0, f.Session.Candidates.Count);
                Assert.Contains("备用搜索结果不完整", f.Session.Status);
                Assert.Equal(1, f.Host.Notices.Count);
                Assert.Contains("手动搜索", f.Host.Notices[0].Message);
                var comment = f.Transport.Requests.Single(request =>
                    request.Uri.AbsolutePath.StartsWith("/api/v2/comment/", StringComparison.Ordinal));
                Assert.Equal("/api/v2/comment/330001", comment.Uri.AbsolutePath);
            });
        });

        Test("弹幕会话：续季换名使用季条目正式片名，首播自动填充仅取草稿且缓存不越季", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                var item = new EmbyItem
                {
                    Id = "ep-1",
                    Type = EmbyItemType.Episode,
                    Name = "第1集",
                    SeriesId = "series-1",
                    SeriesName = "星海",
                    ParentIndexNumber = 2,
                    IndexNumber = 1
                };
                var parent = new EmbyItem
                {
                    Id = "series-1",
                    Type = EmbyItemType.Series,
                    Name = "星海",
                    ProductionYear = 2018,
                    ProviderIds = { ["Tmdb"] = "209867" }
                };
                f.Host.Seasons.Add(new EmbyItem
                {
                    Id = "season-2",
                    Type = EmbyItemType.Season,
                    SeriesId = "series-1",
                    IndexNumber = 2,
                    Name = "星海续篇",
                    PremiereDate = new DateTime(2025, 10, 4)
                });
                f.TmdbSearchBody = """
                    {"success":true,"errorCode":0,"animes":[
                      {"animeId":11,"animeTitle":"星海","episodes":[{"episodeId":410001,"episodeTitle":"第1话"}]},
                      {"animeId":12,"animeTitle":"星海续篇","episodes":[{"episodeId":420001,"episodeTitle":"第1话"}]}
                    ]}
                    """;
                f.CommentBodies["official:420001"] = CommentsJson(("3,1,16777215,user", "续篇弹幕"));
                var store = f.NewStore();
                f.Session.Matches = store;
                f.Session.Reset(item, parent);
                Await(f.Session.AutoMatchAsync(item));
                Assert.Equal(1, f.Host.SeasonQueries.Count, "自动匹配读取一次季条目");
                Assert.Equal(420001, f.Session.DandanEpisode!.EpisodeId);
                Assert.True(f.Session.Fetched);
                Assert.Null(store.Find(DanmakuMatchKey.For(item)), "自动匹配不得写入手动匹配存储");
                var mark = f.Transport.Requests.Count;
                Assert.Equal("2025-10-04", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal("2025-10-04", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal(1, f.Host.SeasonQueries.Count, "季首播事实在一次会话内有界缓存");
                Assert.Equal(mark, f.Transport.Requests.Count, "自动填充只返回草稿值，不自动搜索");
            });

            InFixture(f =>
            {
                var item = new EmbyItem
                {
                    Id = "ep-2",
                    Type = EmbyItemType.Episode,
                    Name = "第1集",
                    SeriesId = "series-1",
                    SeriesName = "星海",
                    ParentIndexNumber = 2,
                    IndexNumber = 1
                };
                var parent = new EmbyItem
                {
                    Id = "series-1",
                    Type = EmbyItemType.Series,
                    Name = "星海",
                    PremiereDate = new DateTime(2018, 4, 7),
                    ProductionYear = 2018
                };
                f.Host.Seasons.Add(new EmbyItem
                {
                    Id = "season-2",
                    Type = EmbyItemType.Season,
                    SeriesId = "series-1",
                    IndexNumber = 2,
                    Name = "第二季"
                });
                f.Session.Reset(item, parent);
                Assert.Equal("", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal("", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal(1, f.Host.SeasonQueries.Count, "续季缺失首播不能借第一季日期，重复调用命中缓存");

                var firstSeason = new EmbyItem
                {
                    Id = "ep-1",
                    Type = EmbyItemType.Episode,
                    Name = "第1集",
                    SeriesId = "series-1",
                    SeriesName = "星海",
                    ParentIndexNumber = 1,
                    IndexNumber = 1
                };
                f.Session.Reset(firstSeason, parent);
                Assert.Equal("2018-04-07", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal(1, f.Host.SeasonQueries.Count, "第一季单集取所属剧首播，不查季条目");

                var movie = new EmbyItem
                {
                    Id = "movie-1",
                    Type = EmbyItemType.Movie,
                    Name = "电影",
                    PremiereDate = new DateTime(2024, 12, 25)
                };
                f.Session.Reset(movie);
                Assert.Equal("2024-12-25", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal(0, f.Transport.Requests.Count, "自动填充不发起任何搜索请求");
                Assert.Equal(f.Session.DefaultStatus, f.Session.Status);
            });
        });

        Test("弹幕会话：danmu_api 文件名与作品搜索统一使用电影年份或所属剧首播年", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var item = new EmbyItem
                {
                    Id = "ep-2",
                    Type = EmbyItemType.Episode,
                    Name = "第2集",
                    SeriesId = "series-1",
                    SeriesName = "系列剧",
                    ParentIndexNumber = 1,
                    IndexNumber = 2,
                    ProductionYear = 2024
                };
                var parent = new EmbyItem
                {
                    Id = "series-1",
                    Type = EmbyItemType.Series,
                    Name = "系列剧",
                    ProductionYear = 2001,
                    PremiereDate = new DateTime(2001, 1, 1)
                };
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":false,"matches":[]}""";
                f.CustomSearchBody = """
                    {"success":true,"errorCode":0,"animes":[
                      {"animeId":33,"animeTitle":"系列剧 (2001) from first","episodes":[{"episodeId":330010,"episodeTitle":"第2话"}]}
                    ]}
                    """;
                f.CommentBodies["custom:330010"] = CommentsJson(("7,1,16777215,user", "作品搜索弹幕"));
                f.Session.Reset(item, parent);
                Await(f.Session.AutoMatchAsync(item));
                var match = f.Transport.Requests.Single(request => request.Uri.AbsolutePath == "/api/v2/match");
                using (var json = JsonDocument.Parse(match.Body))
                    Assert.Equal("系列剧 (2001) S01E02", json.RootElement.GetProperty("fileName").GetString());
                Assert.True(f.Transport.Requests.Any(request =>
                    request.Uri.AbsolutePath == "/api/v2/search/episodes"
                    && request.Uri.Host == "danmu.test"
                    && Uri.UnescapeDataString(request.Uri.Query).Contains("anime=系列剧", StringComparison.Ordinal)
                    && request.Uri.Query.Contains("episode=2", StringComparison.Ordinal)));
                Assert.Equal(330010, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.True(f.Session.Fetched);
                Assert.Equal(1, f.Session.Comments.Count);
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var movie = Movie("电影名", 2019);
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330020,"animeTitle":"电影名","episodeTitle":"正片"}]}""";
                f.CommentBodies["custom:330020"] = CommentsJson(("2,1,16777215,user", "电影弹幕"));
                f.Session.Reset(movie);
                Await(f.Session.AutoMatchAsync(movie));
                var match = f.Transport.Requests.Single(request => request.Uri.AbsolutePath == "/api/v2/match");
                using var json = JsonDocument.Parse(match.Body);
                Assert.Equal("电影名 (2019)", json.RootElement.GetProperty("fileName").GetString());
                Assert.Equal(330020, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.True(f.Session.Fetched);
            });
        });

        Test("弹幕会话：所属剧事实经宿主回读并缓存，供匹配与首播填充复用", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var item = new EmbyItem
                {
                    Id = "ep-1",
                    Type = EmbyItemType.Episode,
                    Name = "第1集",
                    SeriesId = "series-1",
                    SeriesName = "",
                    ParentIndexNumber = 2,
                    IndexNumber = 1
                };
                f.Host.Items["series-1"] = new EmbyItem
                {
                    Id = "series-1",
                    Type = EmbyItemType.Series,
                    Name = "宿主剧名",
                    ProductionYear = 2001
                };
                f.Host.Seasons.Add(new EmbyItem
                {
                    Id = "season-2",
                    Type = EmbyItemType.Season,
                    SeriesId = "series-1",
                    IndexNumber = 2,
                    Name = "宿主续篇",
                    PremiereDate = new DateTime(2005, 6, 7)
                });
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":false,"matches":[]}""";
                f.CustomSearchBody = """
                    {"success":true,"errorCode":0,"animes":[
                      {"animeId":33,"animeTitle":"宿主续篇 (2001) from first","episodes":[{"episodeId":330030,"episodeTitle":"第1话"}]}
                    ]}
                    """;
                f.CommentBodies["custom:330030"] = CommentsJson(("3,1,16777215,user", "续季元数据弹幕"));
                f.Session.Reset(item);
                Await(f.Session.AutoMatchAsync(item));
                Assert.Equal(1, f.Host.ItemQueries.Count);
                Assert.Equal("series-1", f.Host.ItemQueries[0].ItemId);
                Assert.Contains("ProviderIds", f.Host.ItemQueries[0].Fields);
                var match = f.Transport.Requests.Single(request => request.Uri.AbsolutePath == "/api/v2/match");
                using (var json = JsonDocument.Parse(match.Body))
                    Assert.Equal("宿主剧名 (2001) S02E01", json.RootElement.GetProperty("fileName").GetString());
                Assert.Equal(330030, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(1, f.Host.SeasonQueries.Count);
                Assert.Equal("2005-06-07", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal("2005-06-07", Await(f.Session.EntryAirDateAsync()));
                Assert.Equal(1, f.Host.SeasonQueries.Count);
                Assert.Equal(1, f.Host.ItemQueries.Count);
                f.Now = f.Now.AddHours(3);
                Await(f.Session.AutoMatchAsync(item));
                Assert.Equal(1, f.Host.ItemQueries.Count, "所属剧事实在一次会话内有界缓存");
                Assert.Equal(1, f.Host.SeasonQueries.Count, "续季事实复用缓存");
            });
        });

        Test("弹幕会话：手动选择成功后按来源身份保存，后续同源恢复优先且变化时保留记录", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.Both;
                var movie = Movie("测试作品", 2025);
                var store = f.NewStore();
                f.Session.Matches = store;
                f.Session.Reset(movie);
                Await(f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话"), DanmakuSource.DandanPlay));
                var key = DanmakuMatchKey.For(movie);
                var saved = store.Find(key);
                Assert.NotNull(saved);
                Assert.Equal(230001, saved!.Episode.EpisodeId);
                Assert.Equal(DanmakuSource.DandanPlay, saved.Source);
                Assert.Equal("dandanplay", saved.SourceIdentity);

                var mark = f.Transport.Requests.Count;
                f.Session.Reset(movie);
                Assert.NotNull(f.Session.StartupTask);
                Await(f.Session.StartupTask);
                Assert.Equal(230001, f.Session.DandanEpisode!.EpisodeId);
                Assert.Equal(2, f.Session.DandanCount);
                Assert.True(f.Session.Fetched);
                Assert.False(f.Transport.Requests.Skip(mark).Any(request =>
                    request.Uri.AbsolutePath.StartsWith("/api/v2/search/", StringComparison.Ordinal)));
                Assert.Equal(0, f.Host.Notices.Count);

                // 来源模式变化：旧记录对应官方源，切换为 danmu_api 后既不复用也不删除记录。
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                mark = f.Transport.Requests.Count;
                f.Session.Reset(movie);
                Assert.Null(f.Session.StartupTask);
                Assert.False(f.Session.Fetched);
                Assert.Equal(mark, f.Transport.Requests.Count);
                Assert.Equal(230001, store.Find(key)!.Episode.EpisodeId);

                // 自部署地址变化：来源身份不同，不复用也不删除原记录。
                f.Session.Matches = store;
                store.Save(new(key, DanmakuSource.DanmuApi, "http://old-danmu.invalid/",
                    new DandanPlayEpisode(330001, "测试作品", "第1话"), f.Now));
                f.Settings.Danmaku.DanmuApiBaseUrl = "http://new-danmu.invalid:9321";
                f.Session.OnSettingsChanged();
                mark = f.Transport.Requests.Count;
                f.Session.Reset(movie);
                Assert.Null(f.Session.StartupTask);
                Assert.Equal(mark, f.Transport.Requests.Count);
                var stale = store.Find(key);
                Assert.NotNull(stale);
                Assert.Equal("http://old-danmu.invalid/", stale!.SourceIdentity);
                Assert.Equal(330001, stale.Episode.EpisodeId);
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var movie = Movie("测试作品", 2025);
                var key = DanmakuMatchKey.For(movie);
                var store = f.NewStore();
                f.Session.Matches = store;
                store.Save(new(key, DanmakuSource.DanmuApi, "http://danmu.test:9321/",
                    new DandanPlayEpisode(330001, "测试作品", "正片"), f.Now));
                f.Settings.Danmaku.ProtectedDanmuApiToken = "cipher-legacy-SECRET";
                f.Session.Reset(movie);
                Assert.Null(f.Session.StartupTask);
                Assert.Equal(0, f.Transport.Requests.Count);
                Assert.Equal(330001, store.Find(key)!.Episode.EpisodeId, "配置失效时不复用但保留原记录");
            });
        });

        Test("弹幕会话：已保存匹配在开启自动匹配时仍优先恢复", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                f.Settings.Danmaku.AutoMatch = true;
                var item = Episode();
                var store = f.NewStore();
                store.Save(new(DanmakuMatchKey.For(item), DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(230002, "已保存作品", "第2话"), f.Now));
                f.Session.Matches = store;
                f.Session.Reset(item);
                Assert.NotNull(f.Session.StartupTask);
                Await(f.Session.StartupTask);
                Assert.Equal(230002, f.Session.DandanEpisode!.EpisodeId);
                Assert.True(f.Session.Fetched);
                Assert.False(f.Transport.Requests.Any(request =>
                    request.Uri.AbsolutePath.StartsWith("/api/v2/search/", StringComparison.Ordinal)));
                Assert.Equal(230002, store.Find(DanmakuMatchKey.For(item))!.Episode.EpisodeId);
            });
        });

        Test("弹幕会话：失效的已保存匹配清除后按开关转入自动匹配", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                f.Settings.Danmaku.AutoMatch = true;
                var item = Episode();
                var store = f.NewStore();
                store.Save(new(DanmakuMatchKey.For(item), DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(999, "旧弹幕库", "第1话"), f.Now));
                f.Session.Matches = store;
                f.Session.Reset(item);
                Assert.NotNull(f.Session.StartupTask);
                Await(f.Session.StartupTask);
                Assert.Equal(230001, f.Session.DandanEpisode!.EpisodeId);
                Assert.True(f.Session.Fetched);
                Assert.Equal(2, f.Session.Comments.Count);
                Assert.Null(store.Find(DanmakuMatchKey.For(item)), "自动匹配不重新写入手动匹配");
                Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/999"));
                Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/230001"));
                Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/search/episodes"));
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                f.Settings.Danmaku.AutoMatch = false;
                var item = Episode();
                var store = f.NewStore();
                store.Save(new(DanmakuMatchKey.For(item), DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(999, "旧弹幕库", "第1话"), f.Now));
                f.Session.Matches = store;
                f.Session.Reset(item);
                Assert.NotNull(f.Session.StartupTask);
                Await(f.Session.StartupTask);
                Assert.Null(store.Find(DanmakuMatchKey.For(item)));
                Assert.False(f.Session.Fetched);
                Assert.Contains("已清除", f.Session.Status);
                Assert.Contains("请手动搜索", f.Session.Status);
                Assert.False(f.Transport.Requests.Any(request =>
                    request.Uri.AbsolutePath.StartsWith("/api/v2/search/", StringComparison.Ordinal)));
            });
        });

        Test("弹幕会话：手动重选失败后迟到的旧匹配恢复不删除上一次成功记录", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                var item = Episode();
                var key = DanmakuMatchKey.For(item);
                var store = f.NewStore();
                store.Save(new(key, DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(77, "旧弹幕库", "第1话"), f.Now));
                f.Session.Matches = store;
                var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var firstClear = 1;
                f.Host.Intercept = command =>
                {
                    if (command is DanmakuCommand.Clear && Interlocked.Exchange(ref firstClear, 0) == 1)
                    {
                        blocked.TrySetResult(true);
                        return release.Task;
                    }
                    return Task.FromResult(true);
                };
                f.Session.Reset(item);
                Assert.NotNull(f.Session.StartupTask);
                Assert.True(blocked.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                f.Host.Intercept = null;
                Await(f.Session.LoadAsync(new DandanPlayEpisode(999, "新弹幕库", "第1话"), DanmakuSource.DandanPlay));
                var manualStatus = f.Session.Status;
                Assert.False(f.Session.Fetched);
                release.TrySetResult(true);
                Await(f.Session.StartupTask);
                Assert.Equal(77, store.Find(key)!.Episode.EpisodeId, "旧恢复迟到失败不能删除旧记录");
                Assert.Equal(manualStatus, f.Session.Status);
                Assert.DoesNotContain("已保存的弹幕匹配无法加载", f.Session.Status);
            });
        });

        Test("弹幕会话：关闭匹配失败提示仍自动匹配、保留原因，恢复后只提示新失败", () =>
        {
            foreach (var standalone in new[] { false, true })
            {
                InFixture(f =>
                {
                    f.Host.Playback = f.Host.Playback with { HeadlessPlayback = standalone, PictureInHostWindow = !standalone };
                    f.MatchBody = """{"success":true,"errorCode":0,"isMatched":false,"matches":[]}""";
                    f.CustomSearchBody = EmptyAnimesJson;
                    f.Settings.Danmaku.ShowMatchFailureNotice = false;
                    f.Session.Reset(Movie("测试作品", 2025));
                    Await(f.Session.StartupTask!);
                    Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/match"));
                    var reason = f.Session.Status;
                    Assert.Contains("没有找到", reason);
                    f.Session.OnScriptReady(1);
                    f.Session.OnScriptLoaded($"1:{f.Session.Transfer}:0");
                    Assert.Equal(reason, f.Session.Status);
                    Assert.Equal(0, f.Host.Notices.Count + f.Host.Count<DanmakuCommand.ShowText>());

                    f.Settings.Danmaku.ShowMatchFailureNotice = true;
                    f.Session.OnSettingsChanged();
                    f.Session.OnScriptReady(1);
                    Assert.Equal(0, f.Host.Notices.Count + f.Host.Count<DanmakuCommand.ShowText>(), "重新打开不补发已静音的失败");
                    f.Session.Reset(Movie("另一部作品", 2026));
                    Await(f.Session.StartupTask!);
                    f.Session.OnScriptReady(2);
                    f.Session.OnScriptReady(2);
                    Assert.Equal(standalone ? 0 : 1, f.Host.Notices.Count);
                    Assert.Equal(standalone ? 1 : 0, f.Host.Count<DanmakuCommand.ShowText>());
                }, DanmakuSourceMode.DanmuApi, autoMatch: true);
            }
        });

        Test("弹幕会话：集成播放区分未匹配与匹配成功后的弹幕读取失败", () =>
        {
            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":false,"matches":[]}""";
                f.CustomSearchBody = EmptyAnimesJson;
                var movie = Movie("测试作品", 2025);
                f.Session.Reset(movie);
                Await(f.Session.AutoMatchAsync(movie));
                var notice = f.Host.Notices.Single();
                Assert.Equal(DanmakuNoticeLevel.Warning, notice.Level);
                Assert.True(notice.MatchFailed);
                Assert.Contains("没有找到匹配", notice.Message);
            }, DanmakuSourceMode.DanmuApi);

            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                f.Settings.Danmaku.ShowMatchFailureNotice = false;
                f.CommentBodies.Remove("custom:330001");
                var item = Episode();
                f.Session.Reset(item);
                Await(f.Session.AutoMatchAsync(item));
                Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/330001"));
                var notice = f.Host.Notices.Single();
                Assert.Equal(DanmakuNoticeLevel.Warning, notice.Level);
                Assert.False(notice.MatchFailed);
                Assert.Contains("弹幕加载提示", notice.Message);
            }, DanmakuSourceMode.DanmuApi);
        });

        Test("弹幕会话：官方单源无匹配只记日志，异常、截断与 Both 单源失败仍提示", () =>
        {
            var ring = new RingBufferLogSink(200);
            Log.UseSink(ring);
            try
            {
                InFixture(f =>
                {
                    f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    var movie = Movie("独角戏", 2025);
                    f.Transport.Handler = (request, _) => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        ? Task.FromResult(Reply(EmptyAnimesJson))
                        : Task.FromResult(f.DefaultResponse(request));
                    f.Session.Reset(movie);
                    f.Session.OnScriptReady(1);
                    Await(f.Session.AutoMatchAsync(movie));
                    Assert.Equal(0, f.Host.Notices.Count, "官方单源检索成功但无匹配不应弹警告");
                    Assert.Equal(f.Session.DefaultStatus, f.Session.Status);
                    Assert.False(f.Session.Fetched);
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.Contains("弹幕自动匹配失败", logs);
                    Assert.Contains("弹弹play：没有匹配", logs);
                });

                InFixture(f =>
                {
                    f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                    f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    var movie = Movie("独角戏", 2025);
                    const string raw = "UPSTREAM_RAW_BODY_502";
                    f.Transport.Handler = (request, _) => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        ? Task.FromResult(Reply(raw, HttpStatusCode.BadGateway))
                        : Task.FromResult(f.DefaultResponse(request));
                    f.Session.Reset(movie);
                    f.Session.OnScriptReady(1);
                    Await(f.Session.AutoMatchAsync(movie));
                    Assert.Equal(1, f.Host.Notices.Count);
                    Assert.Equal(DanmakuNoticeLevel.Warning, f.Host.Notices[0].Level);
                    Assert.Contains("弹幕匹配失败", f.Host.Notices[0].Message);
                    Assert.Contains("手动搜索", f.Host.Notices[0].Message);
                    Assert.DoesNotContain(raw, f.Session.Status);
                    Assert.DoesNotContain(raw, f.Host.Notices[0].Message);
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.Contains("弹幕自动匹配失败", logs);
                    Assert.DoesNotContain(raw, logs);
                });

                InFixture(f =>
                {
                    f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                    f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    var movie = Movie("测试作品", 2025);
                    f.Transport.Handler = (request, _) => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        ? Task.FromResult(Reply(HugeSearchJson(1001)))
                        : Task.FromResult(f.DefaultResponse(request));
                    f.Session.Reset(movie);
                    f.Session.OnScriptReady(1);
                    Await(f.Session.AutoMatchAsync(movie));
                    Assert.Equal(1, f.Host.Notices.Count);
                    Assert.Contains("搜索结果过多", f.Session.Status);
                    Assert.Contains("搜索结果过多", f.Host.Notices[0].Message);
                    Assert.False(f.Session.Fetched);
                });

                InFixture(f =>
                {
                    f.Host.Playback = f.Host.Playback with { HeadlessPlayback = false, PictureInHostWindow = true };
                    f.Settings.Danmaku.Source = DanmakuSourceMode.Both;
                    const string sentinel = "BOTH_RATE_LIMIT_SENTINEL_71ad";
                    var movie = MovieWithTmdb();
                    f.MatchBody = """{"success":true,"errorCode":0,"isMatched":false,"matches":[]}""";
                    f.CustomSearchBody = EmptyAnimesJson;
                    var limit = $$"""{"success":false,"errorCode":429,"errorMessage":"{{sentinel}}"}""";
                    f.Transport.Handler = (request, _) => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                        && request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)
                            ? Task.FromResult(Reply(limit))
                            : Task.FromResult(f.DefaultResponse(request));
                    f.Session.Reset(movie);
                    f.Session.OnScriptReady(1);
                    Await(f.Session.AutoMatchAsync(movie));
                    Assert.Equal(1, f.Host.Notices.Count);
                    Assert.Contains("受限", f.Session.Status);
                    Assert.Contains("danmu_api 没有找到匹配", f.Session.Status);
                    Assert.Contains("受限", f.Host.Notices[0].Message);
                    Assert.Contains("手动搜索", f.Host.Notices[0].Message);
                    Assert.DoesNotContain(sentinel, f.Session.Status);
                    Assert.DoesNotContain(sentinel, f.Host.Notices[0].Message);
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.DoesNotContain(sentinel, logs);
                    Assert.DoesNotContain("danmu.test", logs);
                });
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Test("弹幕会话：自动匹配与零条兜底不覆盖已保存手动匹配", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                var movie = Movie("测试作品", 2025);
                var key = DanmakuMatchKey.For(movie);
                var store = f.NewStore();
                f.Session.Matches = store;
                f.CommentBodies["official:777"] = CommentsJson(("3,1,16777215,user", "手动弹幕"));
                f.Session.Reset(movie);
                Await(f.Session.LoadAsync(new DandanPlayEpisode(777, "手动作品", "正片"), DanmakuSource.DandanPlay));
                Assert.Equal(777, store.Find(key)!.Episode.EpisodeId);
                f.OfficialSearchBody = """{"success":true,"errorCode":0,"animes":[{"animeId":23,"animeTitle":"测试作品","episodes":[{"episodeId":230001,"episodeTitle":"正片"}]}]}""";
                Await(f.Session.AutoMatchAsync(movie));
                Assert.Equal(230001, f.Session.DandanEpisode!.EpisodeId);
                Assert.Equal(777, store.Find(key)!.Episode.EpisodeId, "自动匹配不覆盖手动匹配");
                Assert.Equal(DanmakuSource.DandanPlay, store.Find(key)!.Source);
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var movie = Movie("测试作品", 2025);
                var key = DanmakuMatchKey.For(movie);
                var store = f.NewStore();
                f.Session.Matches = store;
                f.Session.Reset(movie);
                Await(f.Session.LoadAsync(new DandanPlayEpisode(330002, "手动作品", "正片"), DanmakuSource.DanmuApi));
                Assert.Equal(330002, store.Find(key)!.Episode.EpisodeId);

                f.MatchBody = """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
                f.CustomSearchBody = """
                    {"success":true,"errorCode":0,"animes":[
                      {"animeId":31,"animeTitle":"测试作品 (2025) from mirror-a","episodes":[{"episodeId":330001,"episodeTitle":"正片"}]},
                      {"animeId":32,"animeTitle":"测试作品 (2025) from mirror-b","episodes":[{"episodeId":330005,"episodeTitle":"正片"}]}
                    ]}
                    """;
                f.CommentBodies["custom:330001"] = CommentsJson();
                f.CommentBodies["custom:330005"] = CommentsJson(("4,1,16777215,user", "兜底镜像弹幕"));
                f.Now = f.Now.AddHours(3);
                Await(f.Session.AutoMatchAsync(movie));
                Assert.Equal(330005, f.Session.DanmuApiEpisode!.EpisodeId, "零条兜底自动切换镜像");
                Assert.Equal(330002, store.Find(key)!.Episode.EpisodeId, "零条兜底不覆盖手动匹配");
            });
        });
    }

    private static void Await(Task? task)
    {
        Assert.NotNull(task);
        task!.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private static T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

    private static EmbyItem Movie(string name, int? year) =>
        new() { Id = "movie-1", Type = EmbyItemType.Movie, Name = name, ProductionYear = year };

    private static EmbyItem MovieWithTmdb()
    {
        var movie = Movie("测试作品", 2025);
        movie.ProviderIds["Tmdb"] = "209867";
        return movie;
    }

    private static string HugeSearchJson(int count, string animeTitle = "测试作品") =>
        JsonSerializer.Serialize(new
        {
            success = true,
            errorCode = 0,
            animes = new[]
            {
                new
                {
                    animeId = 23,
                    animeTitle,
                    episodes = Enumerable.Range(0, count)
                        .Select(index => new { episodeId = 340000 + index, episodeTitle = $"第{index + 1}话" }).ToArray()
                }
            }
        });
}
