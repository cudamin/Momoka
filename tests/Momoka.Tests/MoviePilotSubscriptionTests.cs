using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotSubscriptionTests
{
    private const string Session = """{"access_token":"fixture-token","super_user":true,"user_name":"fixture"}""";
    private const string Series = """{"id":12,"name":"示例剧","year":"2026","type":"电视剧","media_source":"douban","media_id":"42","season":2,"total_episode":4,"start_episode":1,"lack_episode":1,"state":"R","include":"old","sites":[8],"unknown":"keep"}""";
    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);
    private static MoviePilotSubscription Subscription => MoviePilotSubscription.Parse(Json(Series))!;
    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true; settings.MoviePilot.Url = "https://fixture.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(settings.MoviePilot, "fixture-password");
        return settings;
    }
    private static MoviePilotService Service(StubTransport transport, AppSettings? settings = null) =>
        new(new MoviePilotClient(transport), new(PassthroughSecretProtector.Instance), settings ?? Settings());
    private static StubTransport Transport() => new StubTransport().Answer("login/access-token", Session).Answer("subscribe/", "[" + Series + "]");
    private static MoviePilotSubscription Read(MoviePilotService service) => service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult().Single();

    internal static void Register()
    {
        Test("MoviePilot 订阅历史记录：切换账号拦截旧请求，未确认删除不能重发", () =>
        {
            var settings = Settings();
            var path = "subscribe/history/" + Uri.EscapeDataString("电视剧");
            using var transport = Transport().Answer(path, "[" + Series + "]").Header(path, "X-Total-Count", "2")
                .Answer("subscribe/history/12", """{"success":true,"data":{"status":true}}""");
            using var service = Service(transport, settings);
            var ct = CancellationToken.None;
            var page = service.SubscriptionHistoryAsync("电视剧", 1, 1, ct).GetAwaiter().GetResult();
            var item = page.Items.Single();
            Assert.True(page.HasMore && service.IsCurrentSubscription(item));
            Assert.Equal(service.ConnectionStamp, item.Media.ConnectionStamp);
            void Delete() => service.DeleteSubscriptionHistoryAsync(item, ct).GetAwaiter().GetResult();
            settings.MoviePilot.Username = "another";
            Assert.Throws<MoviePilotOperationBlockedException>(Delete);
            Assert.Equal(0, transport.SentTo("subscribe/history/12").Count);
            settings.MoviePilot.Username = "fixture";
            Assert.Throws<MoviePilotOperationUncertainException>(Delete);
            Assert.Throws<MoviePilotOperationBlockedException>(Delete);
            Assert.Equal("DELETE", transport.Only("subscribe/history/12").Method);
        });

        Test("MoviePilot 写入防重：同号历史、订阅墙和当前订阅分别处理，核对不重发", () =>
        {
            const string history = "subscribe/history/12";
            const string wall = "subscribe/refresh?type=";
            const string status = "subscribe/status/12";
            using var transport = Transport()
                .Answer(history, """{"success":true,"data":{"status":"deleted"}}""")
                .Answer(wall, """{"success":true}""")
                .Sequence(status, (HttpStatusCode.OK, """{"success":false}"""), (HttpStatusCode.OK, """{"success":true}"""));
            using var service = Service(transport);
            var item = Read(service);
            void Pause() => service.ManageSubscriptionAsync(item, MoviePilotSubscriptionAction.Pause, default).GetAwaiter().GetResult();
            Assert.Throws<MoviePilotOperationUncertainException>(Pause);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                service.DeleteSubscriptionHistoryAsync(item, default).GetAwaiter().GetResult();
                service.RefreshSubscriptionsAsync(true, default).GetAwaiter().GetResult();
                Assert.Throws<MoviePilotOperationBlockedException>(Pause);
            }
            Assert.Equal(2, transport.Count(history));
            Assert.Equal(2, transport.Count(wall));
            Assert.Equal(1, transport.Count(status));
            var before = transport.Total;
            service.ConfirmSubscriptionReviewed(item);
            Assert.Equal(before, transport.Total);
            Pause();
            Assert.Equal(2, transport.Count(status));
            Assert.False(service.SubscriptionNeedsReview(item));
        });

        Test("MoviePilot 订阅封面：更新相对时间与缺失值", () =>
        {
            var now = DateTimeOffset.Parse("2026-11-09T12:00:00+08:00");
            Assert.Equal("4天前", MoviePilotSubscriptionPresentation.Updated("2026-11-05T12:00:00+08:00", now));
            Assert.Equal("2小时前", MoviePilotSubscriptionPresentation.Updated("2026-11-09T10:00:00+08:00", now));
            Assert.Equal("3分钟内", MoviePilotSubscriptionPresentation.Updated("2026-11-09T12:03:00+08:00", now));
            Assert.Equal("", MoviePilotSubscriptionPresentation.Updated("", now));
            Assert.Equal("", MoviePilotSubscriptionPresentation.Updated("invalid", now));
            foreach (var minute in new[] { -35, 0, 35 })
                Assert.Equal("348天前", MoviePilotSubscriptionPresentation.Updated(
                    now.AddDays(-348).ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture), now.AddMinutes(minute)));
            Assert.Equal("100天前", MoviePilotSubscriptionPresentation.Updated(now.AddDays(-100).ToString("O"), now));
        });
        Test("MoviePilot 订阅封面：内嵌头像支持服务端 ico 类型并拒绝坏数据", () =>
        {
            Assert.True(MoviePilotSubscriptionPresentation.AvatarBytes("data:image/ico;base64,AQID").SequenceEqual(new byte[] { 1, 2, 3 }));
            Assert.Equal(0, MoviePilotSubscriptionPresentation.AvatarBytes("data:image/png;base64,broken!").Length);
            Assert.Equal(0, MoviePilotSubscriptionPresentation.AvatarBytes("https://images.invalid/avatar.png").Length);
            Assert.Equal(0, MoviePilotSubscriptionPresentation.AvatarBytes("data:text/html;base64,AQID").Length);
        });
        Test("MoviePilot 订阅封面：多用户跨分类计数且头像按用户名匹配", () =>
        {
            using var transport = Transport().Answer("subscribe/", "[" + Series.TrimEnd('}') + ",\"username\":\" alice \"},"
                + Series.Replace("\"id\":12", "\"id\":13").Replace("电视剧", "电影").TrimEnd('}') + ",\"username\":\"bob\"}]")
                .Answer("user/", """[{"name":"alice","avatar":"data:image/ico;base64,AQID"},{"name":"bob","avatar":null}]""");
            var items = Service(transport).SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(items.All(item => item.ShowSubscriber));
            Assert.Equal("data:image/ico;base64,AQID", items[0].SubscriberAvatar);
            Assert.Equal("", items[1].SubscriberAvatar);
            Assert.Equal(1, transport.SentTo("user/").Count);
        });
        Test("MoviePilot 订阅封面：单一用户不查头像且空用户名不参与计数", () =>
        {
            using var transport = Transport();
            var item = Read(Service(transport));
            Assert.False(item.ShowSubscriber);
            Assert.Equal(0, transport.SentTo("user/").Count);
        });
        Test("MoviePilot 订阅封面：头像目录失败不收起成功读取的订阅", () =>
        {
            using var transport = Transport().Answer("subscribe/", "[" + Series.TrimEnd('}') + ",\"username\":\"alice\"},"
                + Series.Replace("\"id\":12", "\"id\":13").TrimEnd('}') + ",\"username\":\"bob\"}]")
                .Fail("user/", HttpStatusCode.Forbidden);
            var service = Service(transport);
            var items = service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(2, items.Count);
            Assert.True(service.Available);
            Assert.True(items.All(item => item.ShowSubscriber && item.SubscriberAvatar.Length == 0));
        });
        Test("MoviePilot 订阅封面：头像目录期间切换账号不返回旧账号列表", () =>
        {
            using var transport = Transport().Answer("subscribe/", "[" + Series.TrimEnd('}') + ",\"username\":\"alice\"},"
                + Series.Replace("\"id\":12", "\"id\":13").TrimEnd('}') + ",\"username\":\"bob\"}]").Answer("user/", "[]");
            var settings = Settings();
            var service = Service(transport, settings);
            transport.When("user/", () => settings.MoviePilot.Username = "changed");
            Assert.Throws<OperationCanceledException>(() => service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult());
        });
        Test("MoviePilot 订阅封面：非管理员多来源只显示占位，不查询用户目录", () =>
        {
            using var transport = Transport().Answer("login/access-token", Session.Replace("true", "false"))
                .Answer("subscribe/", "[" + Series.TrimEnd('}') + ",\"username\":\"alice\"},"
                    + Series.Replace("\"id\":12", "\"id\":13").TrimEnd('}') + ",\"username\":\"bob\"}]");
            var items = Service(transport).SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(items.All(item => item.ShowSubscriber && item.SubscriberAvatar.Length == 0));
            Assert.Equal(0, transport.SentTo("user/").Count);
        });
        Test("MoviePilot 订阅封面：用户名去空白去重后单用户隐藏头像", () =>
        {
            using var transport = Transport().Answer("subscribe/", "[" + Series.TrimEnd('}') + ",\"username\":\" alice \"},"
                + Series.Replace("\"id\":12", "\"id\":13").TrimEnd('}') + ",\"username\":\"alice\"}]");
            var items = Service(transport).SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(items.All(item => !item.ShowSubscriber));
            Assert.Equal(0, transport.SentTo("user/").Count);
        });
        MoviePilotSubscriptionActivityTests.Register();
        PlaybackTests();
        Test("MoviePilot 订阅列表：分区保留来源、季号与数字字符串，忽略音乐且不以媒体编号合并", () =>
        {
            var items = MoviePilotSubscription.ParseList(Json("[" + Series + "," + Series.Replace("\"id\":12", "\"id\":13").Replace("电视剧", "电影") + "," + Series.Replace("电视剧", "音乐") + "]"));
            Assert.Equal(2, items.Count); Assert.True(items[0].IsSeries); Assert.False(items[1].IsSeries);
            Assert.Equal("douban", items[0].Media.MediaSource); Assert.Equal("42", items[0].Media.MediaId);
            Assert.Equal(2, items[0].Media.Season); Assert.Equal(2026, items[0].Media.Year);
            Assert.Contains("订阅进度", items[0].ProgressLabel); Assert.DoesNotContain("已入库", items[0].ProgressLabel);
            Assert.Equal("", items[1].ProgressLabel);
            Assert.Throws<MoviePilotException>(() => MoviePilotSubscription.ParseList(Json("{}")));
        });
        Test("MoviePilot 文件统计：下载不冒充入库，服务器条目和实际文件都是入库证据", () =>
        {
            var data = Json("{\"subscribe\":" + Series + """
                , "episodes":{
                "1":{"title":"首集","backdrop":"https://art.invalid/episode-1.jpg","library":[{"file_path":"/library/01.mkv"}],"download":[]},
                "2":{"library":[],"download":[{"file_path":"/downloads/02.mkv"}]},
                "3":{"library":[{"server":"测试库","itemid":"item-3"}]}}}
                """);
            var files = MoviePilotSubscriptionFiles.Parse(data, Subscription);
            Assert.Equal(4, files.Episodes.Count); Assert.Equal(2, files.LibraryCount); Assert.Equal(2, files.MissingCount);
            Assert.Equal("已下载 · 待入库", files.Episodes[1].Status); Assert.Equal("缺集", files.Episodes[3].Status);
            Assert.Equal("https://art.invalid/episode-1.jpg", files.Episodes[0].ArtworkUrl);
            Assert.Contains("item-3", files.Episodes[2].Files);
        });
        Test("MoviePilot 文件统计：按集计数，入库优先，未入库含待入库和补齐的缺集", () =>
        {
            var response = "{\"subscribe\":" + Series + """
                ,"episodes":{
                "1":{"library":"/library/01.mkv","download":"/downloads/01.mkv"},
                "2":{"download":[{"file_path":"/downloads/02.mkv"},{"file_path":"/downloads/02-alt.mkv"}]},
                "3":{"library":[{"server":"测试库","itemid":"item-3"}]},
                "5":{"library":"/library/outside.mkv"}}}
                """;
            using var transport = Transport().Answer("subscribe/files/12", response);
            using var service = Service(transport);
            var files = service.SubscriptionFilesAsync(Read(service), CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal("GET", transport.Only("subscribe/files/12").Method);
            Assert.Equal("1:已入库|2:已下载 · 待入库|3:已入库|4:缺集",
                string.Join("|", files.Episodes.Select(episode => $"{episode.Number}:{episode.Status}")));
            var counts = files.GetCounts();
            Assert.Equal(2, counts.InLibrary);
            Assert.Equal(1, counts.Pending);
            Assert.Equal(1, counts.Missing);
            Assert.Equal("部分入库", counts.Badge(isSeries: true));
            Assert.Equal(2, files.LibraryCount);
            Assert.Equal(2, files.MissingCount);
            Assert.Equal("已入库 2 / 4 项 · 未入库 2 项", files.Summary);

            var subset = files with { Episodes = [files.Episodes[1]] };
            Assert.Equal("已入库 0 / 1 项 · 未入库 1 项", subset.Summary);
            Assert.Equal(1, subset.GetCounts().Pending);
            Assert.Equal(0, subset.GetCounts().Missing);
        });
        Test("MoviePilot 文件统计：仅有下载时电影显示待入库，整季显示未入库，缺少零号记录时电影状态未知", () =>
        {
            var movie = MoviePilotSubscription.Parse(Json(Series.Replace("电视剧", "电影")))!;
            static MoviePilotSubscriptionFiles ParseFiles(MoviePilotSubscription subscription, string episodes) =>
                MoviePilotSubscriptionFiles.Parse(Json("{\"subscribe\":" + subscription.Data.GetRawText()
                    + ",\"episodes\":" + episodes + "}"), subscription);
            var film = ParseFiles(movie, """{"0":{"download":"pending.mkv"},"1":{"library":"unrelated.mkv"}}""");
            Assert.Equal("已下载 · 待入库", film.GetCounts().Badge(movie.IsSeries));
            Assert.Equal(1, film.MissingCount);
            Assert.Equal(0, film.GetCounts().Missing);

            var season = ParseFiles(Subscription, """{"1":{"download":"pending.mkv"}}""");
            Assert.Equal("未入库", season.GetCounts().Badge(Subscription.IsSeries));
            Assert.Equal(4, season.MissingCount);
            Assert.Equal(3, season.GetCounts().Missing);

            var unknown = ParseFiles(movie, """{"1":{"library":"unrelated.mkv"}}""");
            Assert.Equal("", unknown.GetCounts().Badge(movie.IsSeries));
            Assert.Contains("无法判断", unknown.Summary);
        });
        Test("MoviePilot 文件统计：按订阅目标过滤季范围，拒绝错订阅与无统计", () =>
        {
            var sub = MoviePilotSubscription.Parse(Json(Series.Replace("\"start_episode\":1", "\"start_episode\":3")))!;
            var files = MoviePilotSubscriptionFiles.Parse(Json("{\"subscribe\":" + sub.Data.GetRawText() + ",\"episodes\":{\"1\":{},\"3\":{},\"6\":{}}}"), sub);
            Assert.Equal(2, files.Episodes.Count); Assert.Equal(3, files.Episodes[0].Number);
            Assert.Throws<MoviePilotException>(() => MoviePilotSubscriptionFiles.Parse(Json("{\"subscribe\":" + Series.Replace("\"id\":12", "\"id\":19") + ",\"episodes\":{}}"), sub));
            Assert.Throws<MoviePilotException>(() => MoviePilotSubscriptionFiles.Parse(Json("{}"), sub));
        });
        Test("MoviePilot 电影统计：电影零号条目与空数据不能混成已入库", () =>
        {
            var movie = MoviePilotSubscription.Parse(Json(Series.Replace("电视剧", "电影")))!;
            var files = MoviePilotSubscriptionFiles.Parse(Json("{\"subscribe\":" + movie.Data.GetRawText() + ",\"episodes\":{\"0\":{\"library\":[],\"download\":[]}}}"), movie);
            Assert.Equal(1, files.MissingCount); Assert.Equal(0, files.LibraryCount);
            Assert.Contains("无法判断", new MoviePilotSubscriptionFiles([]).Summary);
        });
        Test("MoviePilot 编辑：只发送改动字段和 id，清空为 null，不覆盖站点及运行事实", () =>
        {
            var edit = MoviePilotSubscriptionEdit.From(Subscription);
            Assert.Equal(1, edit.Changes(Subscription).Count);
            var body = (edit with { Include = "", TotalEpisodes = 6 }).Changes(Subscription);
            Assert.Equal(3, body.Count); Assert.Null(body["include"]); Assert.Equal(6, (int)body["total_episode"]!);
            Assert.False(body.ContainsKey("sites")); Assert.False(body.ContainsKey("lack_episode"));
            Assert.Throws<MoviePilotException>(() => (edit with { StartEpisode = 10 }).Changes(Subscription));
        });
        Test("MoviePilot 订阅管理：列表全量读取且五种动作使用准确方法和订阅主键", () =>
        {
            foreach (var (action, method, suffix) in new[] {
                (MoviePilotSubscriptionAction.Pause,"PUT","subscribe/status/12?state=S"),
                (MoviePilotSubscriptionAction.Resume,"PUT","subscribe/status/12?state=R"),
                (MoviePilotSubscriptionAction.Search,"POST","subscribe/search/12"),
                (MoviePilotSubscriptionAction.Reset,"POST","subscribe/reset/12"),
                (MoviePilotSubscriptionAction.Delete,"DELETE","subscribe/12") })
            {
                using var transport = new StubTransport().Answer("login/access-token", Session)
                    .Answer(suffix, "{\"success\":true,\"data\":null}").Answer("subscribe/", "[" + Series + "]");
                var service = Service(transport); var sub = Read(service);
                Assert.Equal("https://fixture.invalid:3001/api/v1/subscribe/", transport.SentTo("subscribe/")[0].Url);
                service.ManageSubscriptionAsync(sub, action, CancellationToken.None).GetAwaiter().GetResult();
                var sent = transport.Only(suffix); Assert.Equal(method, sent.Method); Assert.Equal("", sent.Body);
            }
        });
        Test("MoviePilot 订阅写入：成功后可继续操作，编辑正文只包含改动", () =>
        {
            using var transport = new StubTransport().Answer("login/access-token", Session)
                .Answer("subscribe/status", "{\"success\":true}")
                .Sequence("subscribe/", (HttpStatusCode.OK, "[" + Series + "]"), (HttpStatusCode.OK, "{\"success\":true}"));
            var service = Service(transport); var sub = Read(service);
            service.ManageSubscriptionAsync(sub, MoviePilotSubscriptionAction.Pause, CancellationToken.None).GetAwaiter().GetResult();
            service.ManageSubscriptionAsync(sub, MoviePilotSubscriptionAction.Resume, CancellationToken.None).GetAwaiter().GetResult();
            service.UpdateSubscriptionAsync(sub, MoviePilotSubscriptionEdit.From(sub) with { Keyword = "new" }, CancellationToken.None).GetAwaiter().GetResult();
            var write = transport.SentTo("subscribe/").Last(); Assert.Equal("PUT", write.Method);
            var body = Json(write.Body); Assert.Equal(2, body.EnumerateObject().Count()); Assert.Equal("new", body.GetProperty("keyword").GetString());
        });
        Test("MoviePilot 订阅搜索：仅明确 405 才兼容旧文档 GET", () =>
        {
            using var transport = new StubTransport().Answer("login/access-token", Session)
                .Sequence("subscribe/search/12", (HttpStatusCode.MethodNotAllowed, ""), (HttpStatusCode.OK, "{\"success\":true}"))
                .Answer("subscribe/", "[" + Series + "]");
            var service = Service(transport); var sub = Read(service);
            service.ManageSubscriptionAsync(sub, MoviePilotSubscriptionAction.Search, CancellationToken.None).GetAwaiter().GetResult();
            var requests = transport.SentTo("subscribe/search/12"); Assert.Equal(2, requests.Count);
            Assert.Equal("POST", requests[0].Method); Assert.Equal("GET", requests[1].Method);
        });
        Test("MoviePilot 订阅超时：不重放不退回 GET，其他写操作也等待核对", () =>
        {
            using var transport = new StubTransport().Answer("login/access-token", Session)
                .Throw("subscribe/search/12", new HttpRequestException("fixture timeout")).Answer("subscribe/", "[" + Series + "]");
            var service = Service(transport); var sub = Read(service);
            Assert.Throws<MoviePilotOperationUncertainException>(() => service.ManageSubscriptionAsync(sub, MoviePilotSubscriptionAction.Search, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Throws<MoviePilotOperationBlockedException>(() => service.ManageSubscriptionAsync(sub, MoviePilotSubscriptionAction.Pause, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, transport.Count("subscribe/search/12"));
            Assert.True(service.SubscriptionNeedsReview(sub));
            var before = transport.Total;
            service.ConfirmSubscriptionReviewed(sub);
            Assert.False(service.SubscriptionNeedsReview(sub));
            Assert.Equal(before, transport.Total);
        });
        Test("MoviePilot 订阅身份：切换连接和取消后拒绝旧卡片读取与写入", () =>
        {
            using var transport = Transport(); var settings = Settings(); var service = Service(transport, settings); var sub = Read(service);
            settings.MoviePilot.Username = "other";
            Assert.False(service.IsCurrentSubscription(sub));
            Assert.Throws<MoviePilotException>(() => service.SubscriptionFilesAsync(sub, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Throws<MoviePilotException>(() => service.ManageSubscriptionAsync(sub, MoviePilotSubscriptionAction.Delete, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(2, transport.Total);
            settings.MoviePilot.Enabled = false;
            Assert.Throws<OperationCanceledException>(() => service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(2, transport.Total);
        });
        Test("MoviePilot 订阅详情：路径和文件统计归属固定，读取不会写入", () =>
        {
            using var transport = new StubTransport().Answer("login/access-token", Session)
                .Answer("subscribe/files/12", "{\"subscribe\":" + Series + ",\"episodes\":{}}")
                .Answer("subscribe/12", Series).Answer("subscribe/", "[" + Series + "]");
            var service = Service(transport); var sub = Read(service);
            Assert.Equal(12, service.SubscriptionAsync(sub, CancellationToken.None).GetAwaiter().GetResult().Id);
            Assert.Equal(4, service.SubscriptionFilesAsync(sub, CancellationToken.None).GetAwaiter().GetResult().MissingCount);
            Assert.Equal("GET", transport.Only("subscribe/12").Method); Assert.Equal("GET", transport.Only("subscribe/files/12").Method);
        });
        Test("MoviePilot 订阅详情投影：信息与规则只列服务器确实给出的字段", () =>
        {
            var rich = MoviePilotSubscription.Parse(Json("""
                {"id":12,"name":"示例剧","year":"2026","type":"电视剧","media_source":"douban","media_id":"42",
                 "season":2,"total_episode":4,"start_episode":3,"lack_episode":1,"completed_episode":2,"state":"R",
                 "vote":8.5,"keyword":"示例","include":"WEB-DL","exclude":"CAM","quality":"BluRay",
                 "resolution":"1080p","effect":"HDR","filter":"","custom_words":"",
                 "save_path":"/media/tv","downloader":"qbittorrent","username":"fixture",
                 "search_interval":6,"best_version":1,"sites":[8,9],
                 "date":"2026-07-26T10:00:00","last_update":"2026-07-27 11:30:00","last_search":"2026-07-27T11:30:00"}
                """))!;
            var info = MoviePilotSubscriptionFacts.Info(rich);
            Assert.Equal("订阅编号|订阅状态|年份|总集数|起始集|已完成|订阅进度|搜索间隔|上次搜索|上次更新|创建时间|搜索站点|下载器|保存路径|洗版|订阅用户",
                string.Join('|', info.Select(fact => fact.Label)));
            Assert.Equal("2 集", info.Single(fact => fact.Label == "已完成").Value);
            Assert.Equal("每 6 小时", info.Single(fact => fact.Label == "搜索间隔").Value);
            Assert.Equal("2 个", info.Single(fact => fact.Label == "搜索站点").Value);
            Assert.Equal("2026-07-26 10:00", info.Single(fact => fact.Label == "创建时间").Value);
            Assert.Equal("2026-07-27 11:30", info.Single(fact => fact.Label == "上次搜索").Value);
            Assert.Equal("2026-07-27 11:30", info.Single(fact => fact.Label == "上次更新").Value);
            Assert.Equal("开启", info.Single(fact => fact.Label == "洗版").Value);
            Assert.Equal(8.5, rich.Vote);
            var rules = MoviePilotSubscriptionFacts.Rules(rich);
            Assert.Equal("搜索关键词|包含规则|排除规则|质量规则|分辨率规则|特效规则",
                string.Join('|', rules.Select(fact => fact.Label)));
            Assert.Equal("WEB-DL", rules.Single(fact => fact.Label == "包含规则").Value);
        });
        Test("MoviePilot 订阅详情投影：空字段不造行，评分和站点两种形态都收", () =>
        {
            var bare = MoviePilotSubscription.Parse(Json("""{"id":7,"name":"空订阅","type":"电影","vote":"7.5","sites":[]}"""))!;
            Assert.Equal("订阅编号|订阅状态", string.Join('|', MoviePilotSubscriptionFacts.Info(bare).Select(fact => fact.Label)));
            Assert.Equal(0, MoviePilotSubscriptionFacts.Rules(bare).Count);
            Assert.Equal(7.5, bare.Vote);
            Assert.Equal(0, bare.SiteCount);
            Assert.Equal("", MoviePilotSubscription.Stamp(""));
            Assert.Equal("未识别的时间", MoviePilotSubscription.Stamp("未识别的时间"));
        });
        Test("MP 资料卡订阅摘要：状态、季数、进度、入库与上次更新逐行，取消后只留状态和入库", () =>
        {
            var rich = MoviePilotSubscription.Parse(Json("""
                {"id":12,"name":"示例剧","year":"2026","type":"电视剧","media_source":"douban","media_id":"42",
                 "season":2,"total_episode":4,"lack_episode":1,"state":"R","last_update":"2026-07-27 11:30:00"}
                """))!;
            var summary = MoviePilotSubscriptionFacts.Summary(rich, 2, "部分入库");
            Assert.Equal("订阅状态|订阅季数|订阅进度|入库情况|上次更新",
                string.Join('|', summary.Select(fact => fact.Label)));
            Assert.Equal("订阅中", summary.Single(fact => fact.Label == "订阅状态").Value);
            Assert.Equal("2 季", summary.Single(fact => fact.Label == "订阅季数").Value);
            Assert.Equal("3 / 4 集", summary.Single(fact => fact.Label == "订阅进度").Value);
            Assert.Equal("部分入库", summary.Single(fact => fact.Label == "入库情况").Value);
            Assert.Equal("2026-07-27 11:30", summary.Single(fact => fact.Label == "上次更新").Value);
            Assert.True(summary[^1].Last);
            var deleted = MoviePilotSubscriptionFacts.Summary(rich, 2, "已入库", deleted: true);
            Assert.Equal("订阅状态|入库情况|上次更新", string.Join('|', deleted.Select(fact => fact.Label)));
            Assert.Equal("已取消订阅", deleted[0].Value);
            Assert.Equal(0, MoviePilotSubscriptionFacts.Summary(null, 2, "已入库").Count);
            var localized = MoviePilotSubscriptionFacts.Summary(rich, 2, "用户原文", false, key => $"[{key}]");
            Assert.Equal("[订阅中]|[2 季]|[3 / 4 集]|用户原文|2026-07-27 11:30", string.Join('|', localized.Select(fact => fact.Value)));
            Assert.True(localized.All(fact => fact.Label.StartsWith('[')));
            Assert.Equal(1, localized.Count(fact => fact.Last));
            Assert.True(localized[^1].Last);
            var unknown = MoviePilotSubscription.Parse(Json("""{"id":7,"name":"空订阅","type":"电影","state":"?"}"""))!;
            Assert.Equal(new MoviePilotSubscriptionFact("订阅状态", "状态未知", true),
                MoviePilotSubscriptionFacts.Summary(unknown, 1, " ").Single());
        });
        Test("MoviePilot 播出日期解析：空日期、缺集号、负集号与非数组都跳过", () =>
        {
            Assert.Equal(0, MoviePilotEpisodeAirDates.Parse(Json("{}")).Count);
            Assert.Equal(0, MoviePilotEpisodeAirDates.Parse(Json("[]")).Count);
            var dates = MoviePilotEpisodeAirDates.Parse(Json("""
                [{"episode_number":1,"air_date":"2026-01-01"},{"episode_number":2,"air_date":"  "},
                 {"episode_number":3,"air_date":"不是日期"},{"air_date":"2026-02-02"},
                 {"episode_number":-1,"air_date":"2026-03-03"},{"episode_number":4,"air_date":"2026-04-04"},{"episode_number":1}]
                """));
            Assert.Equal(2, dates.Count);
            Assert.Equal("2026-01-01", dates[1].ToString("yyyy-MM-dd"));
            Assert.Equal("2026-04-04", dates[4].ToString("yyyy-MM-dd"));
        });
        Test("MoviePilot 集播出日期：已播出给「播出」、未播出给「待播出」，没有日期就空着且不算已播出", () =>
        {
            var episode = new MoviePilotSubscriptionEpisode(1, "", "", [], []);
            Assert.Equal("", episode.AirDateLabel); Assert.False(episode.HasAired);
            var past = episode with { AirDate = DateTimeOffset.Now.AddDays(-1) };
            Assert.True(past.HasAired && past.AirDateLabel.StartsWith("播出 ", StringComparison.Ordinal), past.AirDateLabel);
            var future = episode with { AirDate = DateTimeOffset.Now.AddDays(1) };
            Assert.True(!future.HasAired && future.AirDateLabel.StartsWith("待播出 ", StringComparison.Ordinal), future.AirDateLabel);
        });
        Test("MoviePilot 播出日期读取：只对 TMDB 来源的电视剧发 tmdb 季集请求，按集号取日期", () =>
        {
            var tmdb = MoviePilotSubscription.Parse(Json("""
                {"id":12,"name":"示例剧","type":"电视剧","media_source":"themoviedb","media_id":"42","season":2,
                 "episode_group":"grp-9","total_episode":4,"start_episode":1}
                """))!;
            using var transport = new StubTransport().Answer("login/access-token", Session)
                .Answer("tmdb/42/2", """[{"episode_number":1,"air_date":"2020-01-05"},{"episode_number":2,"air_date":""},{"episode_number":3,"air_date":"2999-12-31"}]""")
                .Answer("subscribe/", "[" + tmdb.Data.GetRawText() + "]");
            var service = Service(transport); var sub = Read(service);
            var dates = service.SubscriptionAirDatesAsync(sub, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(2, dates.Count);
            Assert.Equal("2020-01-05", dates[1].ToString("yyyy-MM-dd"));
            Assert.Equal("2999-12-31", dates[3].ToString("yyyy-MM-dd"));
            Assert.False(dates.ContainsKey(2));
            var request = transport.Only("tmdb/42/2");
            Assert.Equal("GET", request.Method);
            Assert.Contains("episode_group=grp-9", request.Url);
        });
        Test("MoviePilot 播出日期读取：非 TMDB 来源、非电视剧或季号缺失时不发请求", () =>
        {
            using var transport = Transport();
            var service = Service(transport); var sub = Read(service);
            // 默认夹具是豆瓣来源的电视剧：这一趟不该产生任何请求（总数为登录 + 列表两趟）。
            Assert.Equal(0, service.SubscriptionAirDatesAsync(sub, CancellationToken.None).GetAwaiter().GetResult().Count);
            Assert.Equal(2, transport.Total);
        });
        Test("MoviePilot 剧集组：默认项永远排第一、计数从季列表算，跳过无编号项并按 id 去重", () =>
        {
            var options = MoviePilotEpisodeGroups.Build(
                Json("""
                    [{"id":"g1","name":"Seasons","group_count":4,"episode_count":110},
                     {"id":"","name":"没有编号","group_count":1,"episode_count":2},
                     {"id":"g1","name":"重复","group_count":1,"episode_count":1},
                     {"id":"g2","name":"","group_count":2,"episode_count":8},
                     {"name":"没有编号","group_count":1,"episode_count":1}]
                    """),
                Json("""[{"season_number":1,"episode_count":12},{"season_number":2,"episode_count":8},{"season_number":3}]"""));
            Assert.Equal("默认|Seasons|g2", string.Join('|', options.Select(option => option.Label)));
            Assert.True(options[0].IsDefault);
            Assert.Equal("3 季 · 20 集", options[0].Summary);
            Assert.Equal("4 季 · 110 集", options[1].Summary);
            // 名字缺了用编号顶上，计数缺了只留拿到的那一半。
            Assert.Equal("2 季 · 8 集", options[2].Summary);
            // 两份回话都不是数组（老版本或读失败）时只剩「默认」一项，且没有计数那一行。
            Assert.Equal("", MoviePilotEpisodeGroups.Build(Json("{}"), Json("{}"))[0].Summary);
        });
        Test("MoviePilot 剧集组当前项：空串落到默认，找不到的组照实说，没有选项就空着", () =>
        {
            var options = MoviePilotEpisodeGroups.Build(
                Json("""[{"id":"g1","name":"Seasons","group_count":4,"episode_count":110}]"""),
                Json("""[{"season_number":1,"episode_count":12},{"season_number":2,"episode_count":8}]"""));
            Assert.Equal("当前：默认 · 2 季 · 20 集", MoviePilotEpisodeGroups.Current(options, ""));
            Assert.Equal("当前：Seasons · 4 季 · 110 集", MoviePilotEpisodeGroups.Current(options, "g1"));
            Assert.Equal("当前：g9（不在服务器的剧集组列表里）", MoviePilotEpisodeGroups.Current(options, "g9"));
            Assert.Equal("", MoviePilotEpisodeGroups.Current([], "g1"));
        });
        Test("MoviePilot 剧集组读取：只对 TMDB 电视剧发两趟，默认项计数来自季列表", () =>
        {
            var tmdb = MoviePilotSubscription.Parse(Json("""
                {"id":12,"name":"示例剧","type":"电视剧","media_source":"themoviedb","media_id":"42","season":2,
                 "episode_group":"grp-9","total_episode":4,"start_episode":1}
                """))!;
            using var transport = new StubTransport().Answer("login/access-token", Session)
                .Answer("media/groups/42", """[{"id":"grp-9","name":"Seasons","group_count":4,"episode_count":110}]""")
                .Answer("media/seasons", """[{"season_number":1,"episode_count":12},{"season_number":2,"episode_count":8}]""")
                .Answer("subscribe/", "[" + tmdb.Data.GetRawText() + "]");
            var service = Service(transport); var sub = Read(service);
            var options = service.SubscriptionEpisodeGroupsAsync(sub, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(2, options.Count);
            Assert.Equal("2 季 · 20 集", options[0].Summary);
            Assert.Equal("当前：Seasons · 4 季 · 110 集", MoviePilotEpisodeGroups.Current(options, sub.EpisodeGroup));
            Assert.Equal("GET", transport.Only("media/groups/42").Method);
            var seasons = transport.Only("media/seasons");
            Assert.Equal("GET", seasons.Method);
            Assert.Contains("media_source=themoviedb", seasons.Url);
            Assert.Contains("media_id=42", seasons.Url);
        });
        Test("MoviePilot 剧集组读取：非 TMDB 来源、电影或编号非数字时不发请求", () =>
        {
            using var transport = Transport();
            var service = Service(transport); var sub = Read(service);
            Assert.Equal(0, service.SubscriptionEpisodeGroupsAsync(sub, CancellationToken.None).GetAwaiter().GetResult().Count);
            Assert.Equal(2, transport.Total);

            foreach (var variant in new[] { "电影", "电视剧" })
            {
                var text = Series.Replace("电视剧", variant).Replace("\"douban\"", "\"themoviedb\"");
                if (variant == "电视剧") text = text.Replace("\"media_id\":\"42\"", "\"media_id\":\"tt42\"");
                using var other = new StubTransport().Answer("login/access-token", Session).Answer("subscribe/", "[" + text + "]");
                var otherService = Service(other);
                Assert.Equal(0, otherService.SubscriptionEpisodeGroupsAsync(Read(otherService), CancellationToken.None).GetAwaiter().GetResult().Count);
                Assert.Equal(2, other.Total);
            }
        });
        Test("MoviePilot 剧集组编辑：只提交 episode_group，清空为 null，电影不发这一格", () =>
        {
            Assert.Equal("", MoviePilotSubscriptionEdit.From(Subscription).EpisodeGroup);
            var body = (MoviePilotSubscriptionEdit.From(Subscription) with { EpisodeGroup = "grp-9" }).Changes(Subscription);
            Assert.Equal(2, body.Count); Assert.Equal("grp-9", body["episode_group"]);
            var grouped = MoviePilotSubscription.Parse(Json(Series.Replace("\"state\":\"R\"", "\"state\":\"R\",\"episode_group\":\"grp-9\"")))!;
            var edit = MoviePilotSubscriptionEdit.From(grouped);
            Assert.Equal("grp-9", edit.EpisodeGroup);
            Assert.Equal(1, edit.Changes(grouped).Count);
            Assert.Null((edit with { EpisodeGroup = "" }).Changes(grouped)["episode_group"]);
            var movie = MoviePilotSubscription.Parse(Json(Series.Replace("电视剧", "电影")))!;
            Assert.False((MoviePilotSubscriptionEdit.From(movie) with { EpisodeGroup = "grp-9" }).Changes(movie).ContainsKey("episode_group"));
        });
    }

    private static void PlaybackTests()
    {
        Test("MoviePilot 入库播放：来源、媒体类型与季集共同匹配，不能按同名或相同数字混播", () =>
        {
            var sub = Subscription;
            var series = new EmbyItem { Id = "show", Name = sub.Media.Title, Type = EmbyItemType.Series, ProviderIds = new() { ["Douban"] = "42" } };
            Assert.True(MoviePilotLibraryPlayback.MatchesMedia(sub, series));
            series.ProviderIds = new() { ["Tmdb"] = "42" };
            Assert.False(MoviePilotLibraryPlayback.MatchesMedia(sub, series));
            series.Type = EmbyItemType.Movie; series.ProviderIds = new() { ["Douban"] = "42" };
            Assert.False(MoviePilotLibraryPlayback.MatchesMedia(sub, series));
            var episode = new MoviePilotSubscriptionEpisode(3, "", "", ["/library/e3.mkv"], []);
            var item = new EmbyItem { Id = "ep", Type = EmbyItemType.Episode, ParentIndexNumber = 2, IndexNumber = 2, IndexNumberEnd = 3, Path = "/library/e3.mkv" };
            Assert.True(MoviePilotLibraryPlayback.MatchesEpisode(sub, episode, item));
            item.ParentIndexNumber = 1;
            Assert.False(MoviePilotLibraryPlayback.MatchesEpisode(sub, episode, item));
            item.ParentIndexNumber = 2;
            Assert.False(MoviePilotLibraryPlayback.MatchesEpisode(sub, episode with { LibraryFiles = [] }, item));
            item.Path = null;
            Assert.False(MoviePilotLibraryPlayback.MatchesEpisode(sub, episode, item));
        });
        Test("MoviePilot 入库播放：路径比对保留 Unix 大小写，Windows 可规范斜线，拒绝缺失路径", () =>
        {
            var episode = new MoviePilotSubscriptionEpisode(1, "", "", ["/library/E01.mkv"], [])
            { LibraryEntries = [new("/library/E01.mkv", "emby", "12")] };
            var item = new EmbyItem { Path = "/library/e01.mkv" };
            Assert.False(MoviePilotLibraryPlayback.MatchesPath(episode, item));
            item.Path = "/library/E01.mkv";
            Assert.True(MoviePilotLibraryPlayback.MatchesPath(episode, item));
            episode = episode with { LibraryEntries = [new("D:\\library\\E01.mkv", "emby", "12")] };
            item.Path = "d:/library/e01.mkv";
            Assert.True(MoviePilotLibraryPlayback.MatchesPath(episode, item));
            Assert.False(MoviePilotLibraryPlayback.MatchesPath(episode with { LibraryEntries = [] }, item));
        });
        Test("MoviePilot 入库播放：当前 Emby 精确查找剧集，不发播放请求，缺集无目标", () =>
        {
            using var transport = new StubTransport()
                .Answer("Shows/show/Episodes", """{"Items":[{"Id":"ep1","Type":"Episode","ParentIndexNumber":2,"IndexNumber":1,"SeriesId":"show","Path":"/library/01.mkv"},{"Id":"other-season","Type":"Episode","ParentIndexNumber":1,"IndexNumber":1,"Path":"/other/01.mkv"}]}""")
                .Answer("Users/user/Items", """{"Items":[{"Id":"show","Type":"Series","ProviderIds":{"Douban":"42"}}]}""");
            using var http = new EmbyHttp(transport);
            var client = new EmbyClient(http, new EmbyConnection(new Uri("https://emby.invalid/emby/"), "fixture-token", "user", "测试", "测试", DeviceIdentity.Create("fixture", "test")));
            var files = new MoviePilotSubscriptionFiles([new(1, "", "", ["/library/01.mkv"], []), new(2, "", "", [], [])]);
            var targets = MoviePilotLibraryPlayback.FindAsync(client, Subscription, files, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(1, targets.Count); Assert.Equal("ep1", targets[1].Item.Id); Assert.Equal("show", targets[1].Parent!.Id);
            Assert.Contains("AnyProviderIdEquals=Douban.42", transport.Only("Users/user/Items").Url);
            Assert.Contains("IncludeItemTypes=Series", transport.Only("Users/user/Items").Url);
            Assert.Equal(2, transport.Total);
        });
        Test("MoviePilot 入库播放：电影可以匹配，外服同 itemid 不同路径不能成为播放目标", () =>
        {
            var movie = MoviePilotSubscription.Parse(Json(Series.Replace("电视剧", "电影")))!;
            using var transport = new StubTransport()
                .Answer("Users/user/Items/12", """{"Id":"12","Type":"Movie","Path":"/other/movie.mkv"}""")
                .Answer("Users/user/Items", "{\"Items\":[]}");
            using var http = new EmbyHttp(transport);
            var client = new EmbyClient(http, new EmbyConnection(new Uri("https://emby.invalid/emby/"), "fixture-token", "user", "测试", "测试", DeviceIdentity.Create("fixture", "test")));
            var episode = new MoviePilotSubscriptionEpisode(0, "", "", ["/library/movie.mkv"], [])
            { LibraryEntries = [new("/library/movie.mkv", "emby", "12")] };
            Assert.True(MoviePilotLibraryPlayback.MatchesEpisode(movie, episode, new() { Type = EmbyItemType.Movie, Path = "/movie.mkv" }));
            var targets = MoviePilotLibraryPlayback.FindAsync(client, movie, new([episode]), CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(0, targets.Count); Assert.Equal(2, transport.Total);
            transport.Answer("Users/user/Items", """{"Items":[{"Id":"movie","Type":"Movie","ProviderIds":{"Douban":"42"},"Path":"/library/movie.mkv"}]}""");
            targets = MoviePilotLibraryPlayback.FindAsync(client, movie, new([episode]), CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("movie", targets[0].Item.Id);
        });
        SubscriptionMarkTests();
    }

    /// <summary>媒体库「已订阅」标记与搜索页同时搜索订阅的两条 Core 判断。</summary>
    private static void SubscriptionMarkTests()
    {
        Test("MoviePilot 已订阅标记：按来源、编号与剧/电影类型对上库条目，季与单集不打标", () =>
        {
            var subscription = Subscription;
            var index = MoviePilotSubscriptionIndex.Build([subscription]);
            Assert.True(index.Contains(new EmbyItem { Type = EmbyItemType.Series, ProviderIds = new() { ["Douban"] = "42" } }));
            Assert.True(index.Contains(new EmbyItem { Type = EmbyItemType.Series, ProviderIds = new() { ["douban"] = "42" } }));
            Assert.False(index.Contains(new EmbyItem { Type = EmbyItemType.Movie, ProviderIds = new() { ["Douban"] = "42" } }));
            Assert.False(index.Contains(new EmbyItem { Type = EmbyItemType.Series, ProviderIds = new() { ["Douban"] = "43" } }));
            Assert.False(index.Contains(new EmbyItem { Type = EmbyItemType.Series, ProviderIds = new() { ["Tmdb"] = "42" } }));
            Assert.False(index.Contains(new EmbyItem { Type = EmbyItemType.Season, ProviderIds = new() { ["Douban"] = "42" } }));
            Assert.False(index.Contains(new EmbyItem { Type = EmbyItemType.Episode, ProviderIds = new() { ["Douban"] = "42" } }));
            Assert.False(MoviePilotSubscriptionIndex.Empty.Contains(
                new EmbyItem { Type = EmbyItemType.Series, ProviderIds = new() { ["Douban"] = "42" } }));
        });
        Test("MoviePilot 已订阅标记：没有可用来源映射的订阅不参与匹配", () =>
        {
            var unknown = MoviePilotSubscription.Parse(Json(Series.Replace("\"douban\"", "\"unknown-source\"")))!;
            var index = MoviePilotSubscriptionIndex.Build([unknown]);
            Assert.False(index.Contains(new EmbyItem { Type = EmbyItemType.Series, ProviderIds = new() { ["Douban"] = "42" } }));
        });
        Test("媒体库搜索同时搜索订阅：按作品名命中，忽略空白与大小写，空词不返回", () =>
        {
            var items = MoviePilotSubscription.ParseList(Json("[" + Series + ","
                + Series.Replace("\"id\":12", "\"id\":13").Replace("示例剧", "Other Show").Replace("电视剧", "电影") + "]"));
            var hit = MoviePilotSubscriptionSearch.Match(items, " 示例 ");
            Assert.Equal(1, hit.Count);
            Assert.Equal(12, hit[0].Id);
            Assert.Equal(1, MoviePilotSubscriptionSearch.Match(items, "other show").Count);
            Assert.Equal(0, MoviePilotSubscriptionSearch.Match(items, "   ").Count);
            Assert.Equal(0, MoviePilotSubscriptionSearch.Match(items, "不存在").Count);
            Assert.Equal(24, MoviePilotSubscriptionSearch.Limit);
        });
    }
}
