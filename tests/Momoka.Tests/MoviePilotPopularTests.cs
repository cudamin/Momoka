using System.Text.Json;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 热门订阅（<c>subscribe/popular</c>）的离线测试：查询串逐项对着网页端
/// <c>SubscribePopularView.vue</c>（MoviePilot-Frontend 1da0317）的 <c>filterParams</c> 钉住，
/// 热度字段按 <c>media_info.popularity</c> 读。不读网络，传输层全是假的。
/// </summary>
internal static class MoviePilotPopularTests
{
    internal static void Register()
    {
        Test("热门订阅封面：流光跟随加载状态并位于封面按钮上方", () =>
        {
            var root = FindRoot();
            var view = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var template = view.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "PopularCardTemplate");
            var shimmer = template.Descendants().Single(element => element.Name.LocalName == "Shimmer");
            var cover = template.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "OpenCard");
            Assert.True(ReferenceEquals(cover.Parent, shimmer.Parent), "流光必须留在同一张封面内");
            Assert.True(cover.ElementsAfterSelf().Contains(shimmer), "按钮底色不能盖住流光");
            Assert.Equal("{x:Bind ImagePending, Mode=OneWay}", (string?)shimmer.Attribute("IsActive"));
            Assert.Equal("{StaticResource EgPosterCornerRadius}", (string?)shimmer.Attribute("CornerRadius"));
            var guide = File.ReadAllText(Path.Combine(root, "docs/前端一致性.md"));
            Assert.Contains("热门订阅封面加载", guide);
            Assert.Contains("MoviePilotPosterCard.ImagePending", guide);
        });

        Test("热门订阅封面：加载与详情关联动画的范围保持可查", () =>
        {
            var root = FindRoot();
            var guide = File.ReadAllText(Path.Combine(root, "docs/前端一致性.md"));
            var motion = File.ReadAllText(Path.Combine(root, "docs/封面关联动画.md"));
            Assert.Contains("MoviePilotPosterTransition", guide);
            Assert.Contains("热门订阅进入 MoviePilot 详情", motion);
            Assert.Contains("MoviePilotPosterCard.ImagePending", motion);
            Assert.Contains("连接戳、媒体身份与封面地址", motion);
            Assert.Contains("本入口只接前进", motion);
            Assert.Contains("moviepilot", motion);
            var map = File.ReadAllText(Path.Combine(root, "docs/源码结构.md"));
            Assert.Contains("MoviePilotPosterTransition.cs", map);
            Assert.Contains("ConnectedMotionTicket.cs", map);
        });

        Test("热门订阅查询：默认按热度、全部风格、评分不限", () =>
        {
            var query = new MoviePilotPopularFilter().Query("电影", 1, 30);

            Assert.Equal("stype=%E7%94%B5%E5%BD%B1&page=1&count=30&sort_type=count", query);
            Assert.DoesNotContain("genre_id", query, "「全部」不发送风格");
            Assert.DoesNotContain("min_rating", query, "评分不限不发送下限");
        });

        Test("热门订阅查询：风格、评分与排序照网页端拼", () =>
        {
            var query = new MoviePilotPopularFilter
            {
                SortType = MoviePilotPopularFilter.SortRating,
                GenreId = "18",
                MinRating = 7
            }.Query("电视剧", 3, 30);

            Assert.Contains("stype=%E7%94%B5%E8%A7%86%E5%89%A7", query);
            Assert.Contains("page=3", query);
            Assert.Contains("count=30", query);
            Assert.Contains("sort_type=rating", query);
            Assert.Contains("genre_id=18", query);
            Assert.Contains("min_rating=7", query);
        });

        Test("热门订阅查询：未知排序回热度，页数与条数夹在可用区间", () =>
        {
            Assert.Equal(MoviePilotPopularFilter.SortCount, MoviePilotPopularFilter.NormalizeSort("unknown"));
            Assert.Equal(MoviePilotPopularFilter.SortTime, MoviePilotPopularFilter.NormalizeSort("time"));
            Assert.Equal(MoviePilotPopularFilter.SortRating, MoviePilotPopularFilter.NormalizeSort("rating"));

            var query = new MoviePilotPopularFilter { SortType = "unknown" }.Query("电影", 0, 500);
            Assert.Contains("page=1", query);
            Assert.Contains("count=100", query);
            Assert.Contains("sort_type=count", query);
        });

        Test("热门订阅风格：电影与电视剧各一套，未知类型按电影", () =>
        {
            var movies = MoviePilotPopularGenres.For(MoviePilotTransferRequest.TypeMovie);
            var series = MoviePilotPopularGenres.For(MoviePilotTransferRequest.TypeSeries);

            Assert.True(movies.Any(genre => genre is { Id: "28", Label: "动作" }));
            Assert.True(series.Any(genre => genre is { Id: "10759", Label: "动作冒险" }));
            Assert.False(movies.Any(genre => genre.Id == "10759"), "电视剧的动作冒险不属于电影表");
            Assert.Equal(movies, MoviePilotPopularGenres.For("未知类型"));
        });

        Test("热门订阅解析：popularity 只认正数，0 与缺失都不显示", () =>
        {
            var media = MoviePilotMediaParser.Parse(Json("""
                [{"title":"甲","type":"电影","media_source":"themoviedb","media_id":"1","popularity":8.7},
                 {"title":"乙","type":"电影","media_source":"themoviedb","media_id":"2","popularity":0},
                 {"title":"丙","type":"电影","media_source":"themoviedb","media_id":"3"}]
                """));

            Assert.Equal(3, media.Count);
            Assert.Equal<double?>(8.7, media[0].Popularity);
            Assert.Null(media[1].Popularity);
            Assert.Null(media[2].Popularity);
        });

        Test("热门订阅请求：GET subscribe/popular，并把热度带回媒体", () =>
        {
            var transport = new StubTransport()
                .Answer("login/access-token", """{"access_token":"jwt","super_user":true,"user_name":"docuser","user_id":1}""")
                .Answer("subscribe/popular", """
                    [{"title":"热门片","type":"电影","media_source":"themoviedb","media_id":"42","popularity":12.5,"vote_average":8.2}]
                    """);

            var filter = new MoviePilotPopularFilter
            {
                SortType = MoviePilotPopularFilter.SortRating,
                GenreId = "18",
                MinRating = 7
            };
            var list = ServiceOn(transport).PopularAsync(MoviePilotTransferRequest.TypeMovie, 2, 30, filter, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.Equal(1, list.Count);
            Assert.Equal("热门片", list[0].Title);
            Assert.Equal(12.5, list[0].Popularity);
            Assert.Equal<double?>(8.2, list[0].Rating);
            Assert.NotNull(list[0].ConnectionStamp, "迟到回话必须带当前连接戳");

            var sent = transport.Only("subscribe/popular");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("subscribe/popular?", sent.Url);
            Assert.Contains("stype=%E7%94%B5%E5%BD%B1", sent.Url);
            Assert.Contains("page=2", sent.Url);
            Assert.Contains("count=30", sent.Url);
            Assert.Contains("sort_type=rating", sent.Url);
            Assert.Contains("genre_id=18", sent.Url);
            Assert.Contains("min_rating=7", sent.Url);
        });

        Test("热门订阅请求：没有媒体类型就直接拒绝，不发请求", () =>
        {
            var transport = new StubTransport();
            var error = Assert.Catch<MoviePilotException>(() =>
                ServiceOn(transport).PopularAsync(" ", 1, 30, new MoviePilotPopularFilter(), CancellationToken.None)
                    .GetAwaiter().GetResult());

            Assert.Contains("媒体类型", error.Message);
            Assert.Equal(0, transport.Total);
        });

        Test("汇总库墙排序：只留最后更新与添加时间", () =>
        {
            var options = MoviePilotSubscriptionWall.MixedSortOptions;
            Assert.Equal(2, options.Count);
            Assert.Equal(MoviePilotSubscriptionSort.LastUpdate, options[0]);
            Assert.Equal(MoviePilotSubscriptionSort.AddTime, options[1]);
            Assert.Equal(MoviePilotSubscriptionSort.LastUpdate,
                MoviePilotSubscriptionWall.NormalizeMixedSort(MoviePilotSubscriptionSort.LastUpdate));
            Assert.Equal(MoviePilotSubscriptionSort.AddTime,
                MoviePilotSubscriptionWall.NormalizeMixedSort(MoviePilotSubscriptionSort.Custom));
            Assert.Equal(MoviePilotSubscriptionSort.AddTime,
                MoviePilotSubscriptionWall.NormalizeMixedSort(MoviePilotSubscriptionSort.LackEpisode));
        });
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    /// <summary>一台配好地址账号密码、启用了的 MoviePilot 连接服务，接在给定的假传输层上。</summary>
    private static MoviePilotService ServiceOn(StubTransport transport)
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "192.0.2.10:3001";
        settings.MoviePilot.Username = "docuser";

        var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
        credentials.SetPassword(settings.MoviePilot, "docpass.1");

        return new MoviePilotService(new MoviePilotClient(transport), credentials, settings);
    }
}
