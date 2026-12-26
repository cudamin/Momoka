using Momoka.FnNas;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class FnNasProtocolTests
{
    internal static void RegisterLibraryPoster()
    {
        Test("飞牛库封面：getPoster 为 POST，setPoster 与库刷新正文照官方", () =>
        {
            using var transport = new FixtureTransport(request =>
            {
                CheckSignature(request);
                var path = request.Uri.AbsolutePath;
                if (path == "/v/api/v1/mdb/getPoster")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("{\"guid\":\"library\"}", request.Body);
                    return Reply("{\"poster_type\":1,\"poster\":\"/image/temp/hash.webp\",\"posters\":[\"/p/a.webp\"]}");
                }
                if (path == "/v/api/v1/mdb/setPoster")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("{\"guid\":\"library\",\"poster_type\":1,\"poster\":\"/image/temp/hash.webp\"}", request.Body);
                    return Reply("null");
                }
                Assert.Equal("/v/api/v1/mdb/refresh", path);
                return Reply("null");
            });
            using var http = new FnNasHttp(transport);
            var client = new FnNasClient(http);
            var poster = FnNasLibraryPoster.Read(client.GetLibraryPosterAsync(Connection, "library").GetAwaiter().GetResult());
            Assert.True(poster.IsSingle);
            Assert.Equal("/image/temp/hash.webp", poster.Poster);
            client.SetLibraryPosterAsync(Connection, FnNasItemActions.SetLibraryPoster("library", poster.PosterType, poster.Poster)).GetAwaiter().GetResult();
            client.RefreshLibraryAsync(Connection, FnNasItemActions.RefreshLibrary("library", FnNasItemActions.RefreshMode("all"))).GetAwaiter().GetResult();
            client.RefreshLibraryAsync(Connection, FnNasItemActions.RefreshLibrary("library")).GetAwaiter().GetResult();
            Assert.Equal(4, transport.Requests.Count);
            Assert.Equal("{\"mdb_guid\":\"library\",\"refresh_mode\":0}", transport.Requests[2].Body);
            Assert.Equal("{\"mdb_guid\":\"library\"}", transport.Requests[3].Body);
            Assert.True(transport.Requests.All(request => !request.Uri.AbsoluteUri.Contains(Secret, StringComparison.Ordinal)),
                "令牌不能进 URL");
        });

        Test("飞牛库封面上传：multipart 带 file 与 image_type=poster，返回 hash_path", () =>
        {
            using var transport = new FixtureTransport(request =>
            {
                // multipart 上传不走 authx 签名（与官方一致），只带 Authorization 头。
                Assert.False(request.Headers.ContainsKey("authx"), "上传表单不签名");
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/v/api/v1/image/temp/upload", request.Uri.AbsolutePath);
                Assert.True(request.Headers.TryGetValue("Authorization", out var auth) && auth == Secret);
                Assert.True(request.Body.Contains("form-data", StringComparison.Ordinal));
                Assert.True(request.Body.Contains("image_type", StringComparison.Ordinal) && request.Body.Contains("poster", StringComparison.Ordinal),
                    "上传表单要带 image_type=poster：" + request.Body);
                Assert.True(request.Body.Contains("file", StringComparison.Ordinal) && request.Body.Contains("cover.png", StringComparison.Ordinal),
                    "文件字段名恒为 file：" + request.Body);
                return Reply("{\"hash_path\":\"/image/temp/hash.webp\"}");
            });
            using var http = new FnNasHttp(transport);
            var hash = new FnNasClient(http).UploadLibraryPosterAsync(Connection, [1, 2, 3], "cover.png").GetAwaiter().GetResult();
            Assert.Equal("/image/temp/hash.webp", hash);
            Assert.Equal(1, transport.Requests.Count);
        });

        Test("飞牛重播与上传校验：play/record ts=0 正文，非法图片不发请求", () =>
        {
            using var transport = new FixtureTransport(request =>
            {
                CheckSignature(request);
                Assert.Equal("/v/api/v1/play/record", request.Uri.AbsolutePath);
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("{\"media_guid\":\"file-a\",\"item_guid\":\"movie\",\"ts\":0}", request.Body);
                return Reply("null");
            });
            using var http = new FnNasHttp(transport);
            var client = new FnNasClient(http);
            client.ReportPlaybackAsync(Connection, FnNasItemActions.RestartRecord("movie", "file-a")).GetAwaiter().GetResult();
            Assert.Throws<ArgumentException>(() => client.UploadLibraryPosterAsync(Connection, [], "cover.png").GetAwaiter().GetResult());
            Assert.Throws<ArgumentException>(() => client.UploadLibraryPosterAsync(Connection, [1], "cover.gif").GetAwaiter().GetResult());
            Assert.Equal(1, transport.Requests.Count);
        });
    }
}
