using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.Media;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 动手实现之前的三个最小原型（任务书第二节）：只读观察现有生产代码在假 HTTP 夹具上的真实行为，
/// 以及新端点按官方 0.9.8 形状发出去时线上的请求样子。结论写在 docs/飞牛影视-更多菜单对照.md 第五节。
/// </summary>
internal static partial class FnNasMediaTests
{
    internal static void RegisterMenuPrototype()
    {
        Test("飞牛原型：媒体信息取自 stream/list 文件行与 item 详情，时间与采样率原始有而模型未映射", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            fixture.Transport.Override = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/v/api/v1/item/movie")
                    return Task.FromResult(Envelope("""
                        {"guid":"movie","title":"电影","type":"Movie","duration":5400,"trim_id":"trim-1"}
                        """));
                if (path == "/v/api/v1/stream/list/movie")
                    return Task.FromResult(Envelope("""
                        {"files":[{"guid":"file","path":"/影视/电影 (2024)/movie.mkv","size":1234567890,
                          "createTime":1710000000,"fileBirthTime":1700000000,"parentFvGuid":"fv-1","duration":5400}],
                         "video_streams":[{"guid":"video","media_guid":"file","index":0,"codec_name":"hevc","profile":"Main 10",
                          "width":3840,"height":2160,"bps":15000000,"bit_depth":10,"resolution_type":"4K","dv_profile":8,"duration":5400}],
                         "audio_streams":[{"guid":"audio","media_guid":"file","index":1,"codec_name":"eac3","language":"chi",
                          "channel_layout":"5.1(side)","channels":6,"sample_rate":48000,"is_default":1}],
                         "subtitle_streams":[{"guid":"sub","media_guid":"file","index":2,"codec_name":"subrip","language":"chi",
                          "title":"简体中文","is_default":1,"is_external":false}]}
                        """));
                return null;
            };

            var raw = fixture.Session.ExecuteAsync((client, ct) => client.FnNas.GetStreamsAsync(client.FnNasConnection, "movie", ct), default)
                .GetAwaiter().GetResult();
            var file = raw["files"]!.AsArray()[0]!.AsObject();
            Assert.Equal(1234567890L, file["size"]!.GetValue<long>());
            Assert.Equal(1710000000L, file["createTime"]!.GetValue<long>(), "原始文件行带创建时间");
            Assert.Equal(1700000000L, file["fileBirthTime"]!.GetValue<long>(), "原始文件行带文件出生时间（官方详情「更新时间」读它）");
            Assert.Equal("fv-1", file["parentFvGuid"]!.GetValue<string>(), "管理员「打开文件夹」需要父文件夹 GUID");
            Assert.Equal(48000, raw["audio_streams"]!.AsArray()[0]!["sample_rate"]!.GetValue<int>(), "原始音轨带采样率");

            var item = fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult();
            var source = item.MediaSources.Single();
            Assert.Equal(1234567890L, source.Size);
            Assert.Equal("/影视/电影 (2024)/movie.mkv", source.Path);
            Assert.Equal("mkv", source.Container);
            Assert.Equal(5400L, TimeFormat.ToSeconds(source.RunTimeTicks ?? 0));
            var video = source.PrimaryVideoStream!;
            Assert.Equal(15000000, video.BitRate);
            Assert.Equal(10, video.BitDepth);
            Assert.Equal("4K", video.ResolutionType);
            Assert.Equal("DOVI", video.VideoRangeType);
            var audio = source.AudioStreams.Single();
            Assert.Equal("5.1(side)", audio.ChannelLayout);
            Assert.Equal(6, audio.Channels);
            Assert.Equal("chi", audio.Language);
            Assert.Equal("简体中文", source.SubtitleStreams.Single().Title);

            // 实现后：文件时间与采样率进了模型与详情「媒体信息」（官方 fileInfo 的 createTime / fileBirthTime /
            // sampleRate）；其他后端没有这两格，行不会出现。
            var rows = ItemDetail.MediaInfo(item, source);
            var labels = string.Join('|', rows.Select(row => row.Label));
            Assert.True(labels.Contains("创建时间", StringComparison.Ordinal), "媒体信息应有创建时间行");
            Assert.True(labels.Contains("更新时间", StringComparison.Ordinal), "媒体信息应有更新时间行");
            var created = rows.Single(row => row.Label == "创建时间：").Value;
            var updated = rows.Single(row => row.Label == "更新时间：").Value;
            Assert.Equal(source.CreatedAt!.Value.ToLocalTime().ToString("yyyy-MM-dd"), created);
            Assert.Equal(source.UpdatedAt!.Value.ToLocalTime().ToString("yyyy-MM-dd"), updated);
            Assert.True(rows.Any(row => row.Value.Contains("48000 Hz", StringComparison.Ordinal)), "音轨行应带采样率");
        });

        Test("飞牛原型：库根带 exclude_grouped_video，文件夹下钻省略它，分页按偏移折算", () =>
        {
            var root = FnNasMediaAdapter.Query(new ItemQuery
            {
                ParentId = "library",
                IncludeItemTypes = [EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Video, EmbyItemType.Folder],
                Limit = 20
            });
            Assert.Equal("library", root["ancestor_guid"]!.GetValue<string>());
            Assert.Equal(1, root["exclude_grouped_video"]!.GetValue<int>());
            Assert.Equal(1, root["page"]!.GetValue<int>());
            Assert.Equal(20, root["page_size"]!.GetValue<int>());
            Assert.Equal("Movie,TV,Video,Directory",
                string.Join(',', root["tags"]!["type"]!.AsArray().Select(node => node!.GetValue<string>())));

            // 库页文件夹下钻的真实形状（LibraryViewModel.Commands）：ParentId=文件夹、FnNasDirectChildren=true，
            // 类型仍取库页的 All 四类（官方网页端文件夹页省略 tags.type；Momoka 带着四类问，实服 2026-11-01 可用）。
            var folder = FnNasMediaAdapter.Query(new ItemQuery
            {
                ParentId = "folder",
                FnNasDirectChildren = true,
                IncludeItemTypes = FnNasLibraryQuery.Types("movies"),
                StartIndex = 40,
                Limit = 20
            });
            Assert.Equal("folder", folder["parent_guid"]!.GetValue<string>());
            Assert.False(folder.ContainsKey("ancestor_guid"));
            Assert.False(folder.ContainsKey("exclude_grouped_video"), "文件夹下钻带这一位时实服回 total=0");
            Assert.Equal(3, folder["page"]!.GetValue<int>(), "第 3 页 = 偏移 40 ÷ 每页 20 + 1");
            Assert.Equal("Movie,TV,Directory,Video",
                string.Join(',', folder["tags"]!["type"]!.AsArray().Select(node => node!.GetValue<string>())));

            // 媒体库卡片本身来自 mediadb/list，不参与 item/list 分页。
            using var fixture = new Fixture();
            fixture.Login();
            fixture.Transport.Paths.Clear();
            var libraries = fixture.Session.Client.GetViewsAsync(default).GetAwaiter().GetResult();
            Assert.Equal("library", libraries.Single().Id);
            Assert.True(fixture.Transport.Paths.Contains("/v/api/v1/mediadb/list"));
            Assert.False(fixture.Transport.Paths.Contains("/v/api/v1/item/list"), "库卡不从 item/list 取");
        });

        Test("飞牛原型：写操作 code==0 即确认，独立回读失败不重试写入", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            var writes = 0;
            var readFails = false;
            fixture.Transport.Override = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/v/api/v1/item/refresh" && request.Method == HttpMethod.Post)
                {
                    writes++;
                    return Task.FromResult(Envelope("null"));
                }
                if (path == "/v/api/v1/item/movie" && readFails)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    { Content = new StringContent("{\"code\":5000,\"msg\":\"token=secret\"}") });
                return null;
            };

            fixture.Session.ExecuteAsync((client, ct) =>
                client.FnNas.RefreshItemAsync(client.FnNasConnection, FnNasItemActions.Refresh("movie", FnNasItemActions.RefreshMode("all")), ct), default)
                .GetAwaiter().GetResult();
            Assert.Equal(1, writes);
            Assert.Equal("""{"item_guid":"movie","refresh_mode":0}""", fixture.Transport.Bodies[^1].ToJsonString());

            // 确认之后页面独立回读详情：回读失败只报错，不重放已经确认的写请求。
            readFails = true;
            var failed = false;
            try { fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult(); }
            catch (MediaBackendException) { failed = true; }
            Assert.True(failed, "回读失败应抛出");
            Assert.Equal(1, writes);

            // HTTP 200 但业务码 -5：不确认、不重试，消息不照抄服务端 msg。
            writes = 0;
            var refreshes = fixture.Transport.Paths.Count(path => path == "/v/api/v1/item/refresh");
            fixture.Transport.Override = (request, _) =>
                request.RequestUri!.AbsolutePath == "/v/api/v1/item/refresh"
                    ? Task.FromResult(Envelope("null", -5, "token=fixture-token 泄漏"))
                    : null;
            // 经 EmbySession 出口时飞牛错误翻成共享的 EmbyApiException；原始 -5 码与文案在下一个原型的裸 HTTP 用例里核对。
            EmbyApiException? denied = null;
            try
            {
                fixture.Session.ExecuteAsync((client, ct) => client.FnNas.RefreshItemAsync(
                    client.FnNasConnection, FnNasItemActions.Refresh("movie", FnNasItemActions.RefreshMode("missing")), ct), default).GetAwaiter().GetResult();
            }
            catch (EmbyApiException ex) { denied = ex; }
            Assert.True(denied is not null, "HTTP 200 + code -5 必须抛权限错误");
            Assert.Equal("当前飞牛影视账户没有执行此操作的权限", denied!.Message);
            Assert.False(denied.Message.Contains("fixture-token", StringComparison.Ordinal));
            Assert.Equal(refreshes + 1, fixture.Transport.Paths.Count(path => path == "/v/api/v1/item/refresh"), "失败后不重试");
        });

        Test("飞牛原型：库封面、批量改号、批量删除与重播按官方端点形状发送", () =>
        {
            var handler = new Recorder();
            using var http = new FnNasHttp(handler, disposeHandler: false);
            var baseUri = new Uri("https://fnnas.invalid/v/");
            const string token = "fixture-token";

            var refresh = http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/mdb/refresh"),
                new JsonObject { ["mdb_guid"] = "library", ["refresh_mode"] = 0 }, token).GetAwaiter().GetResult();
            Assert.True(refresh is null, "code==0 的 data:null 视为确认成功");

            http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/mdb/getPoster"),
                new JsonObject { ["guid"] = "library" }, token).GetAwaiter().GetResult();
            http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/mdb/setPoster"),
                new JsonObject { ["guid"] = "library", ["poster_type"] = 0, ["poster"] = "/image/temp/abc.jpg" }, token).GetAwaiter().GetResult();
            http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/scrap/rescrap/batch"),
                new JsonObject
                {
                    ["media_items"] = new JsonArray(new JsonObject
                    {
                        ["media_guid"] = "file-a",
                        ["season_number"] = "1",
                        ["episode_number"] = "3",
                        ["source"] = "trim_id",
                        ["source_id"] = "trim-1"
                    })
                }, token).GetAwaiter().GetResult();
            http.SendAsync(HttpMethod.Delete, new Uri(baseUri, "api/v1/item/media/batch"),
                new JsonObject { ["delete_file"] = 0, ["media_guids"] = new JsonArray("file-a") }, token).GetAwaiter().GetResult();
            http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/play/record"),
                new JsonObject { ["media_guid"] = "file", ["item_guid"] = "movie", ["ts"] = 0 }, token).GetAwaiter().GetResult();

            Assert.Equal(6, handler.Requests.Count);
            Assert.Equal("POST /v/api/v1/mdb/refresh", handler.Requests[0].Line);
            Assert.Equal("""{"mdb_guid":"library","refresh_mode":0}""", handler.Requests[0].Body);
            Assert.Equal("POST /v/api/v1/mdb/getPoster", handler.Requests[1].Line);
            Assert.Equal("""{"guid":"library"}""", handler.Requests[1].Body);
            Assert.Equal("POST /v/api/v1/mdb/setPoster", handler.Requests[2].Line);
            Assert.Equal("""{"guid":"library","poster_type":0,"poster":"/image/temp/abc.jpg"}""", handler.Requests[2].Body);
            Assert.Equal("POST /v/api/v1/scrap/rescrap/batch", handler.Requests[3].Line);
            Assert.Equal("trim_id", handler.Requests[3].Body!.Contains("\"source\":\"trim_id\"") ? "trim_id" : "missing");
            Assert.Equal("DELETE /v/api/v1/item/media/batch", handler.Requests[4].Line);
            Assert.Equal("""{"delete_file":0,"media_guids":["file-a"]}""", handler.Requests[4].Body);
            Assert.Equal("POST /v/api/v1/play/record", handler.Requests[5].Line);
            Assert.Equal("""{"media_guid":"file","item_guid":"movie","ts":0}""", handler.Requests[5].Body);
            Assert.True(handler.Requests.All(request => request.Auth == token), "令牌只进 Authorization 头");
            Assert.True(handler.Requests.All(request => !string.IsNullOrEmpty(request.Authx)), "每个请求都带 authx 签名");
            Assert.True(handler.Requests.All(request => !request.PathAndQuery.Contains(token, StringComparison.Ordinal)), "令牌不进 URL");

            handler.Envelope = "{\"code\":-5,\"msg\":\"token=fixture-token 泄漏\"}";
            FnNasApiException? denied = null;
            try
            {
                http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/mdb/getPoster"),
                    new JsonObject { ["guid"] = "library" }, token).GetAwaiter().GetResult();
            }
            catch (FnNasApiException ex) { denied = ex; }
            Assert.True(denied is not null);
            Assert.Equal(-5, denied!.Code);
            Assert.Equal("当前飞牛影视账户没有执行此操作的权限", denied.Message);

            handler.Status = 403;
            handler.Envelope = "{\"code\":0,\"data\":null}";
            FnNasApiException? forbidden = null;
            try
            {
                http.SendAsync(HttpMethod.Post, new Uri(baseUri, "api/v1/mdb/refresh"),
                    new JsonObject { ["mdb_guid"] = "library" }, token).GetAwaiter().GetResult();
            }
            catch (FnNasApiException ex) { forbidden = ex; }
            Assert.True(forbidden is not null, "HTTP 403 先于正文判定");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden!.StatusCode);
        });

        Test("飞牛权限刷新：Probe 用 user/info 的 is_admin 更新来源快照并通知降权", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            var scope = fixture.Session.Capture();
            var revision = scope.PermissionRevision;
            Assert.True(scope.IsAdministrator == true);
            var capabilities = new Momoka.Services.ServerCapabilities(fixture.Session);
            var notified = 0;
            var observed = default(ItemMenuPermissions);
            fixture.Session.PermissionsChanged += (_, source) =>
            {
                notified++;
                observed = capabilities.PermissionsFor(source.Key);
            };
            // 登录后会话快照是管理员；下一次探测 user/info 说普通用户，来源快照必须跟着降权并通知。
            fixture.Transport.Override = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/v/api/v1/user/info")
                    return Task.FromResult(Envelope("""{"guid":"user","username":"fixture","is_admin":0}"""));
                return null;
            };
            capabilities.ProbeAsync().GetAwaiter().GetResult();
            Assert.Equal(1, notified);
            Assert.Equal(false, observed.IsAdministrator);
            Assert.Equal(false, scope.IsAdministrator);
            Assert.True(scope.PermissionRevision > revision, "权限刷新后权限代次未推进");
            Assert.Equal(false, capabilities.IsAdministrator);
            Assert.Equal(false, scope.CanManageCollections);
            // 捕获作用域的 Connection 是捕获当时的快照，按设计保持旧值；重新捕获才拿到降权后的连接。
            Assert.Equal(false, fixture.Session.Capture().Connection.IsAdministrator);
        });
    }

    private static HttpResponseMessage Envelope(string data, int code = 0, string? message = null)
    {
        var body = new JsonObject { ["code"] = code, ["data"] = JsonNode.Parse(data) };
        if (message is not null) body["msg"] = message;
        return new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private sealed record SentRequest(string Line, string PathAndQuery, string? Body, string? Auth, string? Authx);

    private sealed class Recorder : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];
        public int Status { get; set; } = 200;
        public string Envelope { get; set; } = "{\"code\":0,\"data\":null}";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            request.Headers.TryGetValues("Authorization", out var auth);
            request.Headers.TryGetValues("authx", out var authx);
            var target = request.RequestUri!;
            Requests.Add(new($"{request.Method.Method} {target.AbsolutePath}", target.PathAndQuery, body,
                auth?.SingleOrDefault(), authx?.SingleOrDefault()));
            return new HttpResponseMessage((HttpStatusCode)Status)
            { Content = new StringContent(Envelope, Encoding.UTF8, "application/json") };
        }
    }
}
