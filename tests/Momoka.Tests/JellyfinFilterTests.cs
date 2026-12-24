using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class JellyfinFilterTests
{
    public static void Register()
    {
        Test("Jellyfin 筛选解析：对象取 Id 作值、Name 作显示，裸字符串两者相同，缺失兜底并去重排序", () =>
        {
            var objects = JsonNode.Parse("""
                [
                  {"Id":"g2","Name":"动作"},
                  {"Id":"g1","Name":"动画"},
                  {"Id":"g2","Name":"动作（重复）"},
                  {"Id":"","Name":"无编号"},
                  {"Name":"只有名字"},
                  {"Id":"g3"},
                  "裸字符串",
                  "   ",
                  42
                ]
                """)!.AsArray();
            var options = JellyfinQuery.ParseFilterValues(EmbyFilterBy.Keys.GenreIds, objects);
            Assert.Equal("42=42|g3=g3|动作=g2|动画=g1|只有名字=只有名字|无编号=无编号|裸字符串=裸字符串",
                string.Join('|', options.Select(option => $"{option.Label}={option.Value}")));

            var years = JellyfinQuery.ParseFilterValues(EmbyFilterBy.Keys.Years,
                JsonNode.Parse("""["2024","1999","2025"]""")!.AsArray());
            Assert.Equal("2025,2024,1999", string.Join(',', years.Select(option => option.Label)));

            Assert.Equal(0, JellyfinQuery.ParseFilterValues(EmbyFilterBy.Keys.Tags, null).Count);
            Assert.Equal(0, JellyfinQuery.ParseFilterValues(EmbyFilterBy.Keys.Tags, []).Count);
        });

        Test("Jellyfin 筛选列表：list 页 GenreIds 读 /Items/Filters 的 Genres 对象，其余列表把裸字符串当值与名", () =>
            RequestsAsync().GetAwaiter().GetResult());

        Test("列表页类型筛选：GenreIds 写查询、显示名、计数与清除都走同一份选择", () =>
        {
            var filters = new ItemFilters();
            var key = EmbyFilterBy.Keys.GenreIds;
            Assert.True(filters.SetValue(key, "g1", true, "动画"));
            Assert.False(filters.SetValue(key, "g1", true, "动画"), "同一显示名重复勾选不应再报变化");
            Assert.True(filters.SetValue(key, "g1", true, "动画新名"), "服务端改名后应更新显示名");
            Assert.Equal("动画新名", filters.DisplayValue(key, "g1"));
            Assert.True(filters.SetValue(key, "g2", true, "动作"));
            Assert.Equal(2, filters.Count);

            var parameters = new ItemQuery { Filters = filters }.ToParameters().ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("g1,g2", parameters[key]);
            Assert.False(parameters.ContainsKey("Genres"));
            Assert.Contains("GenreIds=g1%2Cg2", new ItemQuery { Filters = filters }.ToQueryString());

            var fields = JellyfinLibrary.FilterFields(null, LibrarySection.Items);
            Assert.Equal("类型：动画新名、动作", filters.Describe(fields));
            var chips = EmbyFilterBy.Chips(filters, fields);
            Assert.Equal(2, chips.Count);
            Assert.Equal("类型：动画新名", chips[0].Label);
            Assert.Equal(key, chips[0].Key);
            chips[0].Remove(filters);
            Assert.Equal("g2", string.Join(',', filters.GenreIds));
            Assert.False(filters.GenreIdNames.ContainsKey("g1"));

            var clone = filters.Clone();
            Assert.Equal("g2", string.Join(',', clone.GenreIds));
            Assert.Equal("动作", clone.DisplayValue(key, "g2"));
            Assert.True(filters.ClearValues(key));
            Assert.Equal(0, filters.Count);
            Assert.Equal(0, filters.GenreIdNames.Count);
            Assert.False(filters.ClearValues(key));

            // 仅有残留显示名也不能让 ClearValues 假报「没变」而留在 IsBlank 里。
            filters.GenreIdNames["ghost"] = "幽灵";
            Assert.False(filters.IsBlank);
            Assert.True(filters.ClearValues(key));
            Assert.True(filters.IsBlank);
        });

        Test("Jellyfin 媒体库：list 页类型用 GenreIds，我的最爱上下文隐藏「我的最爱」开关", () =>
        {
            var listFields = JellyfinLibrary.FilterFields(null, LibrarySection.Items);
            Assert.Equal("类型", listFields.Single(field => field.Id == "jellyfinGenres").Label);
            Assert.Equal(EmbyFilterBy.Keys.GenreIds, listFields.Single(field => field.Id == "jellyfinGenres").ListKey);
            Assert.Contains("我的最爱", string.Join(',', JellyfinLibrary.FilterFields(null, LibrarySection.Items)
                .Single(field => field.Id == "jellyfinListStatus").Choices.Select(choice => choice.Label)));

            var favoriteFields = JellyfinLibrary.FilterFields(null, LibrarySection.Favorites);
            Assert.Equal("播放状态,类型,视频类型,功能", string.Join(',', favoriteFields.Select(field => field.Label)));
            Assert.Equal("未播放,已播放,继续观看", string.Join(',',
                favoriteFields.Single(field => field.Id == "jellyfinListStatus").Choices.Select(choice => choice.Label)));
            Assert.False(favoriteFields.Single(field => field.Id == "jellyfinListStatus").Choices
                .Any(choice => choice.Label == "我的最爱"));
            Assert.Equal(EmbyFilterBy.Keys.GenreIds,
                favoriteFields.Single(field => field.Id == "jellyfinGenres").ListKey);

            // 非 list 页（电影库）仍是名称列表。
            var movieFields = JellyfinLibrary.FilterFields("movies", LibrarySection.Items);
            Assert.Equal(EmbyFilterBy.Keys.Genres,
                movieFields.Single(field => field.Id == "jellyfinGenres").ListKey);
        });

        Test("Jellyfin 媒体库：切库/切分区裁剪只留本页认得的筛选项", () =>
        {
            var filters = new ItemFilters
            {
                Toggles = ["played", "unplayed", "favorite", "resumable"],
                Genres = ["动画"],
                GenreIds = ["g1"],
                GenreIdNames = { ["g1"] = "动画" },
                MediaValues = { ["Containers"] = ["mkv"] }
            };

            var list = JellyfinLibrary.Prune(filters, null, LibrarySection.Items);
            Assert.Equal("played,unplayed,favorite,resumable", string.Join(',', list.Toggles));
            Assert.Equal(0, list.Genres.Count);
            Assert.Equal("g1", string.Join(',', list.GenreIds));
            Assert.Equal("动画", list.DisplayValue(EmbyFilterBy.Keys.GenreIds, "g1"));
            Assert.Equal(0, list.MediaValues.Count);

            var favorites = JellyfinLibrary.Prune(filters, null, LibrarySection.Favorites);
            Assert.Equal("played,unplayed,resumable", string.Join(',', favorites.Toggles));
            Assert.Equal("g1", string.Join(',', favorites.GenreIds));

            var movie = JellyfinLibrary.Prune(filters, "movies", LibrarySection.Items);
            Assert.Equal("动画", string.Join(',', movie.Genres));
            Assert.Equal(0, movie.GenreIds.Count);
            Assert.Equal(0, movie.GenreIdNames.Count);
            Assert.Equal("favorite", string.Join(',', movie.Toggles.Where(id => id == "favorite")));

            // 旧的单参裁剪保持原口径：未知选项与 Emby 媒体值去掉，两者都保留由页面裁剪分流。
            var legacy = JellyfinLibrary.Prune(filters);
            Assert.Equal("played,unplayed,favorite,resumable", string.Join(',', legacy.Toggles));
            Assert.Equal(1, legacy.Genres.Count);
            Assert.Equal(1, legacy.GenreIds.Count);
        });

        Test("Jellyfin 剧集网格：只有提供「未播出的剧集」的那一页才默认发 IsVirtualUnaired=false", () =>
        {
            Assert.True(JellyfinLibrary.HasFutureEpisodeFilter("tvshows", LibrarySection.Episodes));
            Assert.False(JellyfinLibrary.HasFutureEpisodeFilter("tvshows", LibrarySection.Items));
            Assert.False(JellyfinLibrary.HasFutureEpisodeFilter("movies", LibrarySection.Items));
            Assert.False(JellyfinLibrary.HasFutureEpisodeFilter("movies", LibrarySection.Trailers));
            Assert.False(JellyfinLibrary.HasFutureEpisodeFilter(null, LibrarySection.Items));
            Assert.False(JellyfinLibrary.HasFutureEpisodeFilter("mixed", LibrarySection.Items));

            var query = new ItemQuery { IsVirtualUnaired = false };
            Assert.Contains("IsVirtualUnaired=false", query.ToQueryString());
            Assert.Contains("IsVirtualUnaired=true", new ItemQuery { IsVirtualUnaired = true }.ToQueryString());
            Assert.DoesNotContain("IsVirtualUnaired", new ItemQuery().ToQueryString());
        });

        Test("Jellyfin 协议版本边界：10.10 发送 IsVirtualUnaired，12.x 门控移除", () =>
            IsVirtualUnairedGateAsync().GetAwaiter().GetResult());
    }

    private static EmbyConnection Connection(Version? version, MediaServerKind kind = MediaServerKind.Jellyfin) =>
        new(new Uri("https://fixture.invalid/"), "fixture-token", "user", "User", "Fixture", DeviceIdentity.Create("filter-fixture", "1"))
        {
            ServerKind = kind,
            ServerVersion = version?.ToString()
        };

    private static async Task RequestsAsync()
    {
        using var handler = new Transport();
        using var http = new EmbyHttp(handler);
        var client = new EmbyClient(http, Connection(new Version(10, 10, 11)));
        var scope = new ItemQuery
        {
            ParentId = "library-a",
            IncludeItemTypes = [EmbyItemType.Episode],
            MediaTypes = "Video",
            Filters = new ItemFilters { Genres = ["动画"] }
        };

        var genres = await client.GetFilterValueOptionsAsync(EmbyFilterBy.Keys.GenreIds, scope, default);
        Assert.Equal("Items/Filters", handler.Last!.AbsolutePath.TrimStart('/'));
        Assert.Contains("UserId=user", handler.Last.Query);
        Assert.Contains("ParentId=library-a", handler.Last.Query);
        Assert.Contains("IncludeItemTypes=Episode", handler.Last.Query);
        Assert.Contains("MediaTypes=Video", handler.Last.Query);
        Assert.DoesNotContain("Filters=", handler.Last.Query);
        Assert.Equal("动作=g2|动画=g1", string.Join('|', genres.Select(option => $"{option.Label}={option.Value}")));

        var namedGenres = await client.GetFilterValueOptionsAsync(EmbyFilterBy.Keys.Genres, scope, default);
        Assert.Equal("动作=g2|动画=g1", string.Join('|', namedGenres.Select(option => $"{option.Label}={option.Value}")));

        var tags = await client.GetFilterValuesAsync(EmbyFilterBy.Keys.Tags, scope, default);
        Assert.Equal("科幻", string.Join(',', tags));
        var tagOptions = await client.GetFilterValueOptionsAsync(EmbyFilterBy.Keys.Tags, scope, default);
        Assert.Equal("科幻", tagOptions.Single().Value);

        Assert.Throws<ArgumentException>(() => client.GetFilterValueOptionsAsync("MediaContainers", scope, default).GetAwaiter().GetResult());

        using var httpEmby = new EmbyHttp(new Transport());
        var emby = new EmbyClient(httpEmby, Connection(new Version(4, 9), MediaServerKind.Emby));
        Assert.Throws<ArgumentException>(() => emby.GetFilterValueOptionsAsync(EmbyFilterBy.Keys.GenreIds, scope, default).GetAwaiter().GetResult());
    }

    private static async Task IsVirtualUnairedGateAsync()
    {
        using var handler = new Transport();
        using var http = new EmbyHttp(handler);
        var q10 = new EmbyClient(http, Connection(new Version(10, 10, 11)));
        await q10.GetItemsAsync(new ItemQuery { IsVirtualUnaired = false, Filters = new ItemFilters() }, default);
        Assert.Contains("IsVirtualUnaired=false", handler.Last!.Query);

        using var handler12 = new Transport();
        using var http12 = new EmbyHttp(handler12);
        var q12 = new EmbyClient(http12, Connection(new Version(12, 0, 0)));
        await q12.GetItemsAsync(new ItemQuery { IsVirtualUnaired = false }, default);
        Assert.DoesNotContain("IsVirtualUnaired", handler12.Last!.Query);

        // Emby 4.9 的 IsVirtualUnaired 已经存在但不是 Jellyfin 门控范围，仍原样发送。
        using var handlerEmby = new Transport();
        using var httpEmby = new EmbyHttp(handlerEmby);
        var emby = new EmbyClient(httpEmby, Connection(new Version(4, 9), MediaServerKind.Emby));
        await emby.GetItemsAsync(new ItemQuery { IsVirtualUnaired = false }, default);
        Assert.Contains("IsVirtualUnaired=false", handlerEmby.Last!.Query);
    }

    private sealed class Transport : HttpMessageHandler
    {
        public Uri? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Last = request.RequestUri;
            var body = Last!.AbsolutePath.Contains("Items/Filters", StringComparison.Ordinal)
                ? """
                  {"Genres":[{"Name":"动作","Id":"g2"},{"Id":"g1","Name":"动画"}],"Tags":["科幻"],"Years":["2024","2025"]}
                  """
                : """{"Items":[],"TotalRecordCount":0}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}