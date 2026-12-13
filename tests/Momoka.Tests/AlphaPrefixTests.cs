using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 字母条那一列在 Emby 上写的是服务器答的首字（<c>/Items/Prefixes</c>），不是 #、A…Z ——
/// 2026-12-10 用户令「emby库的侧边筛选栏要和网页端一致」，参照是本机 4.10.1.0 实测的答复。
/// </summary>
internal static class AlphaPrefixTests
{
    public static void Register()
    {
        Test("字母条首字：照这一页的作用域问 Prefixes，只读 Name 并按服务器顺序", () =>
        {
            using var fixture = new PrefixFixture(MediaServerKind.Emby);
            var scope = new ItemQuery
            {
                ParentId = "6",
                Recursive = true,
                IncludeItemTypes = [EmbyItemType.Movie],
                SortBy = EmbySortBy.Name,
                // 这一页自己的分页不许漏进前缀查询：拿第 200 条起的 60 条去问只会得到半列。
                StartIndex = 200,
                Limit = 60,
                Fields = EmbyFields.Browse
            };

            var letters = fixture.Client.GetAlphaPrefixesAsync(scope, CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal("阿,奥,八,痴,F,V", string.Join(',', letters));
            var sent = fixture.Transport.Sent.Single();
            Assert.Equal("/emby/Items/Prefixes", sent.Uri.AbsolutePath);
            Assert.Equal("user", sent.Query["UserId"]);
            Assert.Equal("6", sent.Query["ParentId"]);
            Assert.Equal("true", sent.Query["Recursive"]);
            Assert.Equal("Movie", sent.Query["IncludeItemTypes"]);
            // 网页端 listcontroller.getPrefixes 把这些「哪一页／排哪边／要哪些字段」的参数全抹掉：
            // 前缀列表要的是整库的分组，不是这一页那一屏。
            Assert.False(sent.Query.ContainsKey("StartIndex"));
            Assert.False(sent.Query.ContainsKey("Limit"));
            Assert.False(sent.Query.ContainsKey("Fields"));
            Assert.False(sent.Query.ContainsKey("SortBy"));
            Assert.False(sent.Query.ContainsKey("SortOrder"));
            Assert.Equal("false", sent.Query["EnableImages"]);
            Assert.Equal("false", sent.Query["EnableUserData"]);
        });

        Test("Emby 字母计数：下钻按条目计数，明确零条有效，原分页条件保持可用", () =>
        {
            using var fixture = new PrefixFixture(MediaServerKind.Emby);
            var query = new ItemQuery
            {
                ParentId = "6",
                StartIndex = 200,
                Limit = 60,
                Fields = "SortName",
                Genre = "剧情",
                MediaTypes = "Video",
                IsResumable = true,
                NameStartsWith = "A",
                GroupItemsIntoCollections = false
            };
            fixture.Transport.Body = """{"TotalRecordCount":0}""";
            var count = fixture.Client.GetAlphaCountAsync(query, LibrarySection.Genres, "剧情", "Z", CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal(0, count);
            var sent = fixture.Transport.Sent.Single();
            Assert.Equal("/emby/Users/user/Items", sent.Uri.AbsolutePath);
            Assert.Equal("0", sent.Query["StartIndex"]);
            Assert.Equal("0", sent.Query["Limit"]);
            Assert.Equal("", sent.Query["Fields"]);
            Assert.Equal("Z", sent.Query["NameStartsWithOrGreater"]);
            Assert.Equal("剧情", sent.Query["Genres"]);
            Assert.Equal("Video", sent.Query["MediaTypes"]);
            Assert.Equal("IsResumable", sent.Query["Filters"]);
            Assert.Equal("false", sent.Query["GroupItemsIntoCollections"]);

            fixture.Transport.Body = """{"Items":[]}""";
            var page = fixture.Client.GetLibraryItemsAsync("movies", LibrarySection.Genres, "剧情", query, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal(0, page.TotalRecordCount);
            var list = fixture.Transport.Sent.Last().Query;
            Assert.Equal("200", list["StartIndex"]);
            Assert.Equal("60", list["Limit"]);
            Assert.Equal("SortName", list["Fields"]);
            Assert.Equal("A", list["NameStartsWithOrGreater"]);
        });

        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
        {
            Test($"{kind} 字母计数：拒绝缺字段、空值与负数，接受零条", () =>
            {
                using var fixture = new PrefixFixture(kind);
                int Count(string body)
                {
                    fixture.Transport.Body = body;
                    return fixture.Client.GetAlphaCountAsync(new ItemQuery(), LibrarySection.Items, null, "M", CancellationToken.None)
                        .GetAwaiter().GetResult();
                }

                Assert.Equal(0, Count("""{"TotalRecordCount":0}"""));
                Assert.Throws<EmbyApiException>(() => Count("{}"));
                Assert.Throws<EmbyApiException>(() => Count("""{"TotalRecordCount":null}"""));
                Assert.Throws<EmbyApiException>(() => Count("""{"TotalRecordCount":-1}"""));
            });
        }

        Test("字母条首字：空名与重名不进这一列", () =>
        {
            using var fixture = new PrefixFixture(MediaServerKind.Emby);
            fixture.Transport.Body = """[{"Name":"阿"},{"Name":" 阿 "},{"Name":""},{"Name":null},{"Name":" 八 "}]""";
            var letters = fixture.Client
                .GetAlphaPrefixesAsync(new ItemQuery { ParentId = "6", Recursive = true }, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal("阿,八", string.Join(',', letters));
        });

        Test("字母条首字：Jellyfin 没有这个端点，直接退回 A–Z 且不发请求", () =>
        {
            using var fixture = new PrefixFixture(MediaServerKind.Jellyfin);
            var letters = fixture.Client
                .GetAlphaPrefixesAsync(new ItemQuery { ParentId = "6", Recursive = true }, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal(0, letters.Count);
            Assert.Equal(0, fixture.Transport.Sent.Count);
        });

        Test("字母筛选：Jellyfin 照旧走 /Users/{id}/Items，筛选用 NameStartsWith／NameLessThan", () =>
        {
            // Jellyfin 网页端的字母条是精准筛选（见 ItemQuery.NamePrefix／NameBefore 的说明）。
            // 这里钉住客户端没有为它换端点、也没有混进 Emby 的 OrGreater 跳转参数。
            using var fixture = new PrefixFixture(MediaServerKind.Jellyfin);
            fixture.Transport.Body = """{"Items":[],"TotalRecordCount":0}""";

            fixture.Client.GetItemsAsync(new ItemQuery
            {
                ParentId = "6",
                Recursive = true,
                NamePrefix = "B"
            }, CancellationToken.None).GetAwaiter().GetResult();
            var prefix = fixture.Transport.Sent.Single();
            Assert.Equal("/Users/user/Items", prefix.Uri.AbsolutePath);
            Assert.Equal("B", prefix.Query["NameStartsWith"]);
            Assert.False(prefix.Query.ContainsKey("NameLessThan"));
            Assert.False(prefix.Query.ContainsKey("NameStartsWithOrGreater"));

            fixture.Client.GetItemsAsync(new ItemQuery
            {
                ParentId = "6",
                Recursive = true,
                NameBefore = "A"
            }, CancellationToken.None).GetAwaiter().GetResult();
            var hash = fixture.Transport.Sent.Last();
            Assert.Equal("/Users/user/Items", hash.Uri.AbsolutePath);
            Assert.Equal("A", hash.Query["NameLessThan"]);
            Assert.False(hash.Query.ContainsKey("NameStartsWith"));
            Assert.False(hash.Query.ContainsKey("NameStartsWithOrGreater"));
        });
    }

    private static EmbyConnection Connection(MediaServerKind kind) => new(
        new Uri(kind == MediaServerKind.Emby ? "https://alpha-fixture.invalid/emby/" : "https://alpha-fixture.invalid/"),
        "placeholder-only", "user", "fixture", "fixture", DeviceIdentity.Create("fixture", "test"))
    { ServerKind = kind, ServerVersion = kind == MediaServerKind.Jellyfin ? "10.10.7" : "4.10.1.0" };

    private sealed class PrefixFixture : IDisposable
    {
        internal PrefixTransport Transport { get; } = new();
        internal EmbyHttp Http { get; }
        internal EmbyClient Client { get; }

        internal PrefixFixture(MediaServerKind kind)
        {
            Http = new EmbyHttp(Transport);
            Client = new(Http, Connection(kind));
        }

        public void Dispose() => Http.Dispose();
    }

    private sealed class PrefixTransport : HttpMessageHandler
    {
        internal sealed record Request(Uri Uri, IReadOnlyDictionary<string, string> Query);

        internal List<Request> Sent { get; } = [];

        internal string Body { get; set; } = """[{"Name":"阿"},{"Name":"奥"},{"Name":"八"},{"Name":"痴"},{"Name":"F"},{"Name":"V"}]""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair.Length > 1 ? pair[1] : ""));
            Sent.Add(new(uri, query));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            });
        }
    }
}
