using System.Net;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Media;
using Momoka.Plex;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Plex 封面菜单的协议与模型边界：/media/providers 特性位与账号守卫、刷新/扫描写语义、
/// 媒体信息按 Media→Part 展示、以及「全部播放/随机播放」的分页展开。
/// 全部为离线协议级验证，未在真实 PMS 或 plex.tv 账号上核对。
/// </summary>
internal static partial class PlexProtocolTests
{
    private static void RegisterMenu()
    {
        Test("Plex 菜单能力：Feature/requires/protocols 与时间线动作解析", () =>
        {
            var provider = Providers(
                Feature("playlist", key: "/playlists", requires: "nonAnonymousAccount"),
                Feature("collection", key: "/library/collections"),
                Feature("manage"),
                Feature("playqueue"),
                Feature("timeline", scrobbleKey: "scrobble", reverseKey: "unscrobble"));
            var anonymous = PlexListCapabilities.ParseMenu(provider);
            Assert.True(anonymous.LibraryProvider, "anonymous.LibraryProvider");
            Assert.False(anonymous.Playlist);
            Assert.True(anonymous.Collection, "anonymous.Collection");
            Assert.True(anonymous.Manage, "anonymous.Manage");
            Assert.True(anonymous.PlayQueue, "anonymous.PlayQueue");
            Assert.True(anonymous.Stream, "anonymous.Stream");
            Assert.True(anonymous.Scrobble, "anonymous.Scrobble");
            Assert.True(anonymous.Unscrobble, "anonymous.Unscrobble");
            Assert.True(anonymous.CanPlayAll, "anonymous.CanPlayAll");
            Assert.True(anonymous.CanShuffle, "anonymous.CanShuffle");
            Assert.False(anonymous.CanAddToPlaylist);
            Assert.True(anonymous.CanAddToCollection, "anonymous.CanAddToCollection");

            var authenticated = PlexListCapabilities.ParseMenu(provider, authenticatedAccount: true);
            Assert.True(authenticated.Playlist, "authenticated.Playlist");
            Assert.True(authenticated.CanAddToPlaylist, "authenticated.CanAddToPlaylist");

            // 未知 requires 绝不放行；缺 stream 时容器不能扩展队列。
            var unknown = PlexListCapabilities.ParseMenu(ProvidersWith(null,
                Feature("playlist", key: "/playlists", requires: "futureCapability"),
                Feature("collection", key: "/library/collections", requires: "futureCapability"),
                Feature("manage"),
                Feature("playqueue")), authenticatedAccount: true);
            Assert.False(unknown.Playlist);
            Assert.False(unknown.Collection);
            Assert.True(unknown.Manage, "unknown.Manage");
            Assert.False(unknown.Stream);
            Assert.False(unknown.CanPlayAll);
            Assert.False(unknown.CanShuffle);

            // protocols 可以是逗号字符串，也可以是数组；大小写按原样识别 stream。
            var arrayProtocols = JsonNode.Parse("""
            {"MediaProvider":[{"identifier":"com.plexapp.plugins.library","protocols":["download","stream"],
              "Feature":[{"type":"playlist","key":"/playlists/","requires":"nonAnonymousAccount"}]}]}
            """)!.AsObject();
            var arrayCaps = PlexListCapabilities.ParseMenu(arrayProtocols, authenticatedAccount: true);
            Assert.True(arrayCaps.Stream, "protocols 数组应识别 stream");
            Assert.True(arrayCaps.Playlist, "protocols 数组仍应解析非匿名 playlist");
            Assert.False(arrayCaps.Collection);
            Assert.False(arrayCaps.Scrobble);

            // 旧版 action 与 actions 子 Action 都可合成 scrobble 键，未知 requires 被过滤。
            var action = PlexListCapabilities.ParseMenu(Providers(
                Feature("action", key: "scrobble", id: "scrobble", reverseKey: "unscrobble"),
                Feature("action", key: "ignored", id: "scrobble", requires: "futureCapability"),
                Feature("manage")));
            Assert.True(action.Scrobble, "action id=scrobble 应提供 scrobble");
            Assert.True(action.Unscrobble, "action id=scrobble reverseKey 应提供 unscrobble");
            Assert.Contains("scrobble", action.ToString());

            var nested = JsonNode.Parse("""
            {"MediaProvider":[{"identifier":"com.plexapp.plugins.library","protocols":"stream",
              "Feature":[{"type":"actions","Action":[{"id":"scrobble","key":"mark","reverseKey":"clear"}]},
                {"type":"timeline","scrobbleKey":"a","unscrobbleKey":"b"}]}]}
            """)!.AsObject();
            var nestedCaps = PlexListCapabilities.ParseMenu(nested);
            Assert.True(nestedCaps.Scrobble, "actions 子 Action 应提供 scrobble");
            Assert.True(nestedCaps.Unscrobble, "timeline 应提供 unscrobble");

            // 没有 library provider 时保持全关，并保留验证错误给上层提示。
            var missing = PlexListCapabilities.ParseMenu(new JsonObject { ["MediaProvider"] = new JsonArray() },
                verificationError: "provider 缺失");
            Assert.Equal(PlexMenuCapabilities.None with { VerificationError = "provider 缺失" }, missing);
            Assert.False(missing.LibraryProvider);
            Assert.True(PlexListCapabilities.NeedsAccountProfile(provider));
            Assert.False(PlexListCapabilities.NeedsAccountProfile(Providers(Feature("manage"))));
        });

        Test("Plex 菜单能力：仅 nonAnonymousAccount 才读账号资料，401 不吞而其他失败降级只读", () =>
        {
            var requiring = Providers(Feature("playlist", key: "/playlists", requires: "nonAnonymousAccount"),
                Feature("manage"));
            using var transport = new FixtureTransport(request =>
            {
                if (request.Uri.Host == "plex.tv")
                {
                    Assert.Equal("/api/v2/user", request.Uri.AbsolutePath);
                    Assert.Equal(Secret, request.Headers["X-Plex-Token"]);
                    Assert.DoesNotContain(Secret, request.Uri.AbsoluteUri);
                    return Raw("{\"id\":7,\"anonymous\":false}");
                }
                Assert.Equal("/media/providers", request.Uri.AbsolutePath);
                Assert.Equal(Secret, request.Headers["X-Plex-Token"]);
                return Reply(requiring.ToJsonString());
            });
            using var http = new PlexHttp(transport, disposeHandler: false);
            var client = new PlexClient(http);
            var caps = client.GetMenuCapabilitiesAsync(Connection).GetAwaiter().GetResult();
            Assert.True(caps.Playlist);
            Assert.True(caps.Manage);
            Assert.Equal(2, transport.Requests.Count);

            var anonymous = PlexListCapabilities.ParseMenu(requiring, authenticatedAccount: false);
            Assert.False(anonymous.Playlist);

            using var noProfile = new FixtureTransport(_ => Reply(Providers(Feature("manage")).ToJsonString()));
            using var noProfileHttp = new PlexHttp(noProfile, disposeHandler: false);
            var simple = new PlexClient(noProfileHttp).GetMenuCapabilitiesAsync(Connection).GetAwaiter().GetResult();
            Assert.True(simple.Manage);
            Assert.Equal(1, noProfile.Requests.Count);

            // 账号回执身份不符或 anonymous 非 false：相关 requires 保持关闭并带验证错误。
            foreach (var profile in new[] { "{\"id\":8,\"anonymous\":false}",
                "{\"id\":9,\"anonymous\":true}", "{\"anonymous\":false}", "{\"id\":7,\"anonymous\":\"false\"}" })
            {
                using var mismatch = new FixtureTransport(request => request.Uri.Host == "plex.tv"
                    ? Raw(profile)
                    : Reply(requiring.ToJsonString()));
                using var mismatchHttp = new PlexHttp(mismatch, disposeHandler: false);
                var result = new PlexClient(mismatchHttp).GetMenuCapabilitiesAsync(Connection).GetAwaiter().GetResult();
                Assert.False(result.Playlist, profile);
                Assert.True(result.Manage, profile);
                Assert.NotNull(result.VerificationError, profile);
            }

            // 当前账号是匿名会话（id 对但 anonymous=true）：非匿名特性关闭，不是通信错误。
            using var anonymousProfile = new FixtureTransport(request => request.Uri.Host == "plex.tv"
                ? Raw("{\"id\":7,\"anonymous\":true}")
                : Reply(requiring.ToJsonString()));
            using var anonymousProfileHttp = new PlexHttp(anonymousProfile, disposeHandler: false);
            var anonymousResult = new PlexClient(anonymousProfileHttp).GetMenuCapabilitiesAsync(Connection).GetAwaiter().GetResult();
            Assert.False(anonymousResult.Playlist);
            Assert.True(anonymousResult.Manage);
            Assert.Null(anonymousResult.VerificationError);

            // 非令牌失效的账号读取失败降级为只读；401 令牌失效必须向上抛出供会话重认证。
            using var failure = new FixtureTransport(request => request.Uri.Host == "plex.tv"
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : Reply(requiring.ToJsonString()));
            using var failureHttp = new PlexHttp(failure, disposeHandler: false);
            var degraded = new PlexClient(failureHttp).GetMenuCapabilitiesAsync(Connection).GetAwaiter().GetResult();
            Assert.False(degraded.Playlist);
            Assert.Contains("无法核对", degraded.VerificationError);

            using var expired = new FixtureTransport(request => request.Uri.Host == "plex.tv"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Reply(requiring.ToJsonString()));
            using var expiredHttp = new PlexHttp(expired, disposeHandler: false);
            var error = Assert.Catch<PlexApiException>(() =>
                new PlexClient(expiredHttp).GetMenuCapabilitiesAsync(Connection).GetAwaiter().GetResult());
            Assert.True(error.IsTokenExpired);
            Assert.Equal(2, expired.Requests.Count);
        });

        Test("Plex 刷新元数据：PUT 路由、2xx 确认、失败与未知写不重试", () =>
        {
            var provider = Providers(Feature("manage"));
            using var transport = new FixtureTransport(request =>
            {
                if (request.Uri.AbsolutePath == "/media/providers") return Reply(provider.ToJsonString());
                Assert.Equal(HttpMethod.Put, request.Method);
                Assert.Equal("/library/metadata/10/refresh", request.Uri.AbsolutePath);
                Assert.Equal("", request.Uri.Query);
                Assert.Equal(Secret, request.Headers["X-Plex-Token"]);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"MediaContainer\":{}}") };
            });
            using var http = new PlexHttp(transport, disposeHandler: false);
            var confirmed = 0;
            var guarded = 0;
            new PlexClient(http).RefreshMetadataAsync(Connection, "10", confirmed: () => confirmed++, beforeWrite: () => guarded++)
                .GetAwaiter().GetResult();
            Assert.Equal(1, confirmed);
            Assert.Equal(1, guarded);
            Assert.Equal(2, transport.Requests.Count);

            // 5xx、超时/连接失败、以及需要改请求方式的重定向都按未知写处理且只发一次。
            foreach (var response in new Func<HttpResponseMessage>[]
            {
                () => new(HttpStatusCode.ServiceUnavailable),
                () => new(HttpStatusCode.Found) { Headers = { Location = new Uri("/library/metadata/10/refresh-elsewhere", UriKind.Relative) } },
                () => throw new HttpRequestException("fixture disconnect"),
                () => throw new IOException("fixture io"),
                () => throw new OperationCanceledException()
            })
            {
                using var uncertain = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                    ? Reply(provider.ToJsonString()) : response());
                using var uncertainHttp = new PlexHttp(uncertain, disposeHandler: false);
                var count = 0;
                Assert.Throws<PlexWriteUncertainException>(() => new PlexClient(uncertainHttp)
                    .RefreshMetadataAsync(Connection, "10", confirmed: () => count++).GetAwaiter().GetResult());
                Assert.Equal(0, count);
                Assert.Equal(1, uncertain.Requests.Count(request => request.Method == HttpMethod.Put));
            }

            using var denied = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(provider.ToJsonString())
                : new HttpResponseMessage(HttpStatusCode.Forbidden));
            using var deniedHttp = new PlexHttp(denied, disposeHandler: false);
            var forbidden = Assert.Catch<PlexApiException>(() => new PlexClient(deniedHttp)
                .RefreshMetadataAsync(Connection, "10").GetAwaiter().GetResult());
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal(1, denied.Requests.Count(request => request.Method == HttpMethod.Put));

            using var expired = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(provider.ToJsonString())
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
            using var expiredHttp = new PlexHttp(expired, disposeHandler: false);
            var expiredError = Assert.Catch<PlexApiException>(() => new PlexClient(expiredHttp)
                .RefreshMetadataAsync(Connection, "10").GetAwaiter().GetResult());
            Assert.True(expiredError.IsTokenExpired);
            Assert.Equal(1, expired.Requests.Count(request => request.Method == HttpMethod.Put));
        });

        Test("Plex 刷新与扫描：缺少 manage 特性不发送写请求，预写守卫可取消", () =>
        {
            using var transport = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(Providers(Feature("manage", requires: "futureCapability")).ToJsonString())
                : throw new InvalidOperationException("缺少权限时不得发送写请求：" + request.Uri.AbsolutePath));
            using var http = new PlexHttp(transport, disposeHandler: false);
            var client = new PlexClient(http);
            var refreshError = Assert.Catch<InvalidOperationException>(() =>
                client.RefreshMetadataAsync(Connection, "10").GetAwaiter().GetResult());
            Assert.Contains("刷新元数据", refreshError.Message);
            var scanError = Assert.Catch<InvalidOperationException>(() =>
                client.ScanLibraryAsync(Connection, "1").GetAwaiter().GetResult());
            Assert.Contains("扫描媒体库", scanError.Message);
            Assert.Equal(2, transport.Requests.Count);

            using var writable = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(Providers(Feature("manage")).ToJsonString())
                : throw new InvalidOperationException("预写守卫取消后不得发送"));
            using var writableHttp = new PlexHttp(writable, disposeHandler: false);
            var guarded = new PlexClient(writableHttp);
            Assert.Throws<OperationCanceledException>(() => guarded.RefreshMetadataAsync(Connection, "10",
                beforeWrite: () => throw new OperationCanceledException()).GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() => guarded.ScanLibraryAsync(Connection, "1",
                beforeWrite: () => throw new OperationCanceledException()).GetAwaiter().GetResult());
            Assert.Equal(2, writable.Requests.Count);
            foreach (var bad in new[] { "0", "../10", "10?x=1" })
            {
                Assert.Throws<ArgumentException>(() => guarded.RefreshMetadataAsync(Connection, bad).GetAwaiter().GetResult());
                Assert.Throws<ArgumentException>(() => guarded.ScanLibraryAsync(Connection, bad).GetAwaiter().GetResult());
            }
        });

        Test("Plex 扫描媒体库：GET 刷新路由按写入语义确认、拒绝和不确定", () =>
        {
            var provider = Providers(Feature("manage"));
            using var transport = new FixtureTransport(request =>
            {
                if (request.Uri.AbsolutePath == "/media/providers") return Reply(provider.ToJsonString());
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/library/sections/1/refresh", request.Uri.AbsolutePath);
                Assert.Equal("", request.Uri.Query);
                Assert.Equal(Secret, request.Headers["X-Plex-Token"]);
                Assert.False(request.Headers.ContainsKey("X-Plex-Container-Start"));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            });
            using var http = new PlexHttp(transport, disposeHandler: false);
            var confirmed = 0;
            new PlexClient(http).ScanLibraryAsync(Connection, "1", confirmed: () => confirmed++).GetAwaiter().GetResult();
            Assert.Equal(1, confirmed);
            Assert.Equal(2, transport.Requests.Count);

            using var uncertain = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(provider.ToJsonString())
                : new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("/library/sections/1/refresh2", UriKind.Relative) } });
            using var uncertainHttp = new PlexHttp(uncertain, disposeHandler: false);
            Assert.Throws<PlexWriteUncertainException>(() => new PlexClient(uncertainHttp)
                .ScanLibraryAsync(Connection, "1").GetAwaiter().GetResult());
            Assert.Equal(1, uncertain.Requests.Count(request => request.Uri.AbsolutePath == "/library/sections/1/refresh"));

            using var serverError = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(provider.ToJsonString())
                : new HttpResponseMessage(HttpStatusCode.InternalServerError));
            using var serverErrorHttp = new PlexHttp(serverError, disposeHandler: false);
            Assert.Throws<PlexWriteUncertainException>(() => new PlexClient(serverErrorHttp)
                .ScanLibraryAsync(Connection, "1").GetAwaiter().GetResult());

            using var denied = new FixtureTransport(request => request.Uri.AbsolutePath == "/media/providers"
                ? Reply(provider.ToJsonString())
                : new HttpResponseMessage(HttpStatusCode.Forbidden));
            using var deniedHttp = new PlexHttp(denied, disposeHandler: false);
            Assert.Equal(HttpStatusCode.Forbidden, Assert.Catch<PlexApiException>(() => new PlexClient(deniedHttp)
                .ScanLibraryAsync(Connection, "1").GetAwaiter().GetResult()).StatusCode);
        });

        Test("Plex 媒体信息：多 Media 多 Part 严格分层，字符串数字与异常值容错", () =>
        {
            var root = JsonNode.Parse("""
            {"Metadata":[{"ratingKey":"10","type":"movie","title":"多版本影片","Media":[
              {"id":"m1","container":"mkv","bitrate":"1.5e3","Part":[
                {"id":"p1","file":"/media/movie-cd1.mkv","size":"1000","duration":"300000","Stream":[
                  {"streamType":"1","displayTitle":"1080p"},
                  {"streamType":"3","codec":"srt","language":"zh","displayTitle":"中文"}]}]},
              {"id":"m2","container":"mp4","videoResolution":"4K","duration":"7200000","Part":[
                {"id":"p2","key":"/library/parts/p2","size":"250","duration":"3600000"},
                {"id":"p3","file":"/media/movie-cd2.mp4","size":"-5","duration":"0","Stream":[]}]}]}]}
            """)!.AsObject();
            var info = PlexMediaInfo.Parse(root, "10");
            Assert.Equal("多版本影片", info.Title);
            Assert.Equal(2, info.Versions.Count);
            Assert.Equal(3, info.PartCount);
            Assert.Equal("1080p", info.Versions[0].Resolution);
            Assert.Equal(1500L, info.Versions[0].BitrateKbps);
            Assert.Equal(1000L, info.Versions[0].SizeBytes);
            Assert.Equal(300000L, info.Versions[0].DurationMs);
            Assert.Equal("movie-cd1.mkv", info.Versions[0].Parts[0].FileName);
            Assert.Equal(2, info.Versions[0].Parts[0].Streams.Count);
            Assert.Equal(("视频", "1080p"), (info.Versions[0].Parts[0].Streams[0].Kind, info.Versions[0].Parts[0].Streams[0].Title));
            Assert.Contains("字幕", info.Versions[0].Parts[0].Streams[1].Kind, "字幕轨保留");
            Assert.Contains("zh", info.Versions[0].Parts[0].Streams[1].Title);

            // 第二个版本保留全部 Part；Part 缺失/负数大小与零时长不会丢掉版本。
            Assert.Equal(2, info.Versions[1].Parts.Count);
            Assert.Equal("4K", info.Versions[1].Resolution);
            Assert.Equal("mp4", info.Versions[1].Container);
            Assert.Equal(7200000L, info.Versions[1].DurationMs);
            Assert.Equal(250L, info.Versions[1].SizeBytes, "仅正数分段大小参与求和");
            Assert.Equal("/library/parts/p2", info.Versions[1].Parts[0].Path);
            Assert.Equal("p2", info.Versions[1].Parts[0].FileName);
            Assert.Equal(3600000L, info.Versions[1].Parts[0].DurationMs);
            Assert.Null(info.Versions[1].Parts[1].SizeBytes);
            Assert.Null(info.Versions[1].Parts[1].DurationMs);

            // 单对象 Metadata、字符串/数字混写、NaN/溢出等异常数字忽略，身份不符明确失败。
            var single = JsonNode.Parse("""
            {"Metadata":{"ratingKey":"11","title":"单对象","Media":{"id":"m","container":"mkv","size":"NaN","duration":"1e30",
              "Part":{"id":"p","file":"/media/x.mkv","size":"123","Stream":{"streamType":"2","codec":"aac","channels":"2"}}}}}
            """)!.AsObject();
            var singleInfo = PlexMediaInfo.Parse(single, "11");
            Assert.Equal(1, singleInfo.Versions.Count);
            Assert.Equal(1, singleInfo.Versions[0].Parts.Count);
            Assert.Equal(123L, singleInfo.Versions[0].SizeBytes);
            Assert.Null(singleInfo.Versions[0].DurationMs);
            Assert.Equal("aac 2 声道", singleInfo.Versions[0].Parts[0].Streams.Single().Title);
            var mismatch = Assert.Catch<InvalidDataException>(() => PlexMediaInfo.Parse(single, "12"));
            Assert.Contains("不一致", mismatch.Message);

            // 读取入口走 /library/metadata/{id} 并带动详情参数；令牌只在请求头。
            using var transport = new FixtureTransport(request =>
            {
                Assert.Equal("/library/metadata/10", request.Uri.AbsolutePath);
                Assert.Contains("includeChapters=1", request.Uri.Query);
                Assert.Equal(Secret, request.Headers["X-Plex-Token"]);
                Assert.DoesNotContain(Secret, request.Uri.AbsoluteUri);
                return Reply(root.ToJsonString());
            });
            using var http = new PlexHttp(transport, disposeHandler: false);
            var fetched = new PlexClient(http).GetMediaInfoAsync(Connection, "10").GetAwaiter().GetResult();
            Assert.Equal(2, fetched.Versions.Count);
            Assert.Equal(1, transport.Requests.Count);
        });

        Test("Plex 播放队列：季与剧按容器头分页展开并保持集关联", () =>
        {
            var seen = new List<(int Start, int Size, string Path)>();
            using var transport = new FixtureTransport(request =>
            {
                Assert.Equal(Secret, request.Headers["X-Plex-Token"]);
                Assert.DoesNotContain(Secret, request.Uri.AbsoluteUri);
                var start = int.Parse(request.Headers["X-Plex-Container-Start"], System.Globalization.CultureInfo.InvariantCulture);
                var size = int.Parse(request.Headers["X-Plex-Container-Size"], System.Globalization.CultureInfo.InvariantCulture);
                seen.Add((start, size, request.Uri.AbsolutePath));
                if (request.Uri.AbsolutePath == "/library/metadata/30/children")
                    return Reply(new JsonObject
                    {
                        ["totalSize"] = 1,
                        ["Metadata"] = new JsonArray(new JsonObject
                        { ["ratingKey"] = "31", ["type"] = "season", ["title"] = "第 1 季", ["index"] = 1 })
                    }.ToJsonString());
                Assert.Equal("/library/metadata/31/children", request.Uri.AbsolutePath);
                var all = Enumerable.Range(1, 202).Select(index => new JsonObject
                {
                    ["ratingKey"] = (1000 + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["type"] = "episode",
                    ["title"] = "第 " + index + " 集",
                    ["index"] = index
                }).ToArray();
                return Reply(new JsonObject
                {
                    ["totalSize"] = 202,
                    ["Metadata"] = new JsonArray(all.Skip(start).Take(size).ToArray())
                }.ToJsonString());
            });
            using var http = new PlexHttp(transport, disposeHandler: false);
            var client = new PlexClient(http);
            var series = new EmbyItem { Id = "30", Name = "剧", Type = EmbyItemType.Series };
            var items = PlexPlayQueue.CollectAsync(client, Connection, series).GetAwaiter().GetResult();
            Assert.Equal(202, items.Count);
            Assert.Equal(3, seen.Count);
            Assert.Equal((0, 200, "/library/metadata/30/children"), seen[0]);
            Assert.Equal((0, 200, "/library/metadata/31/children"), seen[1]);
            Assert.Equal((200, 200, "/library/metadata/31/children"), seen[2]);
            var first = items[0];
            Assert.Equal(EmbyItemType.Episode, first.Type);
            Assert.False(first.IsFolder);
            Assert.Equal("31", first.ParentId);
            Assert.Equal("31", first.SeasonId);
            Assert.Equal("30", first.SeriesId);
            Assert.Equal("第 1 集", first.Name);

            // 直接展开一季同样只走 /children，并沿用分页头。
            seen.Clear();
            var season = new EmbyItem { Id = "31", Name = "季", Type = EmbyItemType.Season, SeriesId = "30" };
            var episodes = PlexPlayQueue.CollectAsync(client, Connection, season).GetAwaiter().GetResult();
            Assert.Equal(202, episodes.Count);
            Assert.Equal(2, seen.Count);
            Assert.Equal("30", episodes[0].SeriesId);
        });

        Test("Plex 播放队列：合集与播放列表成员、嵌套展开与重复条目", () =>
        {
            using var transport = new FixtureTransport(request =>
            {
                var start = int.Parse(request.Headers["X-Plex-Container-Start"], System.Globalization.CultureInfo.InvariantCulture);
                var size = int.Parse(request.Headers["X-Plex-Container-Size"], System.Globalization.CultureInfo.InvariantCulture);
                if (request.Uri.AbsolutePath == "/library/collections/90/children")
                    return Reply(new JsonObject
                    {
                        ["totalSize"] = 1,
                        ["Metadata"] = new JsonArray(new JsonObject
                        { ["ratingKey"] = "10", ["type"] = "movie", ["title"] = "合集电影" })
                    }.ToJsonString());
                if (request.Uri.AbsolutePath == "/playlists/80/items")
                {
                    var members = new JsonArray(
                        new JsonObject { ["ratingKey"] = "10", ["type"] = "movie", ["title"] = "重复一", ["playlistItemID"] = "201" },
                        new JsonObject { ["ratingKey"] = "10", ["type"] = "movie", ["title"] = "重复二", ["playlistItemID"] = "202" });
                    return Reply(new JsonObject { ["totalSize"] = 2, ["Metadata"] = members }.ToJsonString());
                }
                if (request.Uri.AbsolutePath == "/playlists/81/items")
                    return Reply(new JsonObject
                    {
                        ["totalSize"] = 2,
                        ["Metadata"] = new JsonArray(
                            new JsonObject { ["ratingKey"] = "30", ["type"] = "show", ["title"] = "嵌套剧", ["playlistItemID"] = "301" },
                            new JsonObject { ["ratingKey"] = "41", ["type"] = "episode", ["title"] = "散集", ["playlistItemID"] = "302" })
                    }.ToJsonString());
                if (request.Uri.AbsolutePath == "/library/metadata/30/children")
                    return Reply(new JsonObject
                    {
                        ["totalSize"] = 1,
                        ["Metadata"] = new JsonArray(new JsonObject { ["ratingKey"] = "31", ["type"] = "season", ["title"] = "第 1 季" })
                    }.ToJsonString());
                if (request.Uri.AbsolutePath == "/library/metadata/31/children")
                    return Reply(new JsonObject
                    {
                        ["totalSize"] = 1,
                        ["Metadata"] = new JsonArray(new JsonObject { ["ratingKey"] = "40", ["type"] = "episode", ["title"] = "嵌套集" })
                    }.ToJsonString());
                throw new InvalidOperationException("Unexpected path: " + request.Uri.AbsolutePath);
            });
            using var http = new PlexHttp(transport, disposeHandler: false);
            var client = new PlexClient(http);

            var collection = new EmbyItem { Id = "90", Type = EmbyItemType.BoxSet };
            var members = PlexPlayQueue.CollectAsync(client, Connection, collection).GetAwaiter().GetResult();
            Assert.Equal("10", members.Single().Id);
            Assert.Equal(EmbyItemType.Movie, members.Single().Type);

            var playlist = new EmbyItem { Id = "80", Type = EmbyItemType.Playlist, PlexPlaylistType = "video" };
            var duplicates = PlexPlayQueue.CollectAsync(client, Connection, playlist).GetAwaiter().GetResult();
            Assert.Equal(2, duplicates.Count);
            Assert.Equal("10", duplicates[0].Id);
            Assert.Equal("10", duplicates[1].Id, "不同 playlistItemID 的重复条目必须保留");

            var nested = new EmbyItem { Id = "81", Type = EmbyItemType.Playlist, PlexPlaylistType = "video" };
            var expanded = PlexPlayQueue.CollectAsync(client, Connection, nested).GetAwaiter().GetResult();
            Assert.Equal("40,41", string.Join(',', expanded.Select(item => item.Id)), "嵌套剧展开后保留散集");
            Assert.Equal("30", expanded[0].SeriesId);
        });

        Test("Plex 播放队列：重复页、总数变化、空页与循环引用中止，音频列表拒绝展开", () =>
        {
            static JsonObject Episodes(int count, string? total = null)
            {
                var metadata = new JsonArray(Enumerable.Range(1, count).Select(index => (JsonNode)new JsonObject
                {
                    ["ratingKey"] = (2000 + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["type"] = "episode",
                    ["title"] = "第 " + index + " 集"
                }).ToArray());
                return new JsonObject { ["Metadata"] = metadata, ["totalSize"] = total };
            }

            // 服务器忽略起始位反复返回同一满页 → 拒绝把半份内容当完整队列。
            using var duplicate = new FixtureTransport(_ => Reply(Episodes(200).ToJsonString()));
            using var duplicateHttp = new PlexHttp(duplicate, disposeHandler: false);
            Assert.Throws<InvalidDataException>(() => PlexPlayQueue.CollectAsync(new PlexClient(duplicateHttp), Connection,
                new EmbyItem { Id = "31", Type = EmbyItemType.Season }).GetAwaiter().GetResult());
            Assert.Equal(2, duplicate.Requests.Count);

            // 第二页声明总数变化 → 中止。
            using var changed = new FixtureTransport(request =>
            {
                var start = int.Parse(request.Headers["X-Plex-Container-Start"], System.Globalization.CultureInfo.InvariantCulture);
                return Reply(Episodes(start == 0 ? 200 : 2, start == 0 ? "202" : "203").ToJsonString());
            });
            using var changedHttp = new PlexHttp(changed, disposeHandler: false);
            Assert.Throws<InvalidDataException>(() => PlexPlayQueue.CollectAsync(new PlexClient(changedHttp), Connection,
                new EmbyItem { Id = "31", Type = EmbyItemType.Season }).GetAwaiter().GetResult());

            // 声明还有剩余却提前返回空页 → 中止。
            using var empty = new FixtureTransport(_ => Reply(new JsonObject { ["totalSize"] = "5", ["Metadata"] = new JsonArray() }.ToJsonString()));
            using var emptyHttp = new PlexHttp(empty, disposeHandler: false);
            var emptyError = Assert.Catch<InvalidDataException>(() => PlexPlayQueue.CollectAsync(new PlexClient(emptyHttp), Connection,
                new EmbyItem { Id = "31", Type = EmbyItemType.Season }).GetAwaiter().GetResult());
            Assert.Contains("没有完整返回", emptyError.Message);

            // 播放列表把自身嵌套为自己的成员 → 循环引用中止，绝不无限递归。
            using var cycle = new FixtureTransport(_ => Reply(new JsonObject
            {
                ["totalSize"] = 1,
                ["Metadata"] = new JsonArray(new JsonObject
                { ["ratingKey"] = "80", ["type"] = "playlist", ["title"] = "自引用", ["playlistItemID"] = "1" })
            }.ToJsonString()));
            using var cycleHttp = new PlexHttp(cycle, disposeHandler: false);
            var cycleError = Assert.Catch<InvalidDataException>(() => PlexPlayQueue.CollectAsync(new PlexClient(cycleHttp), Connection,
                new EmbyItem { Id = "80", Type = EmbyItemType.Playlist, PlexPlaylistType = "video" }).GetAwaiter().GetResult());
            Assert.Contains("循环引用", cycleError.Message);

            // 音频列表和不支持的条目类型不发送请求。
            Assert.Throws<NotSupportedException>(() => PlexPlayQueue.CollectAsync(new PlexClient(duplicateHttp), Connection,
                new EmbyItem { Id = "81", Type = EmbyItemType.Playlist, PlexPlaylistType = "audio" }).GetAwaiter().GetResult());
            Assert.Throws<NotSupportedException>(() => PlexPlayQueue.CollectAsync(new PlexClient(duplicateHttp), Connection,
                new EmbyItem { Id = "10", Type = EmbyItemType.Movie }).GetAwaiter().GetResult());
        });

        Test("Plex 播放队列：随机播放可复现且不修改原序列", () =>
        {
            var source = Enumerable.Range(1, 12).Select(index => new EmbyItem { Id = index.ToString(), Type = EmbyItemType.Episode }).ToArray();
            Assert.Throws<ArgumentNullException>(() => PlexPlayQueue.Shuffle(source, null!));
            Assert.Throws<ArgumentNullException>(() => PlexPlayQueue.Shuffle(null!, new Random(42)));
            Assert.Equal(0, PlexPlayQueue.Shuffle([], new Random(42)).Count);
            var duplicate = PlexPlayQueue.Shuffle([source[0], source[0], source[1]], new Random(42));
            Assert.Equal(2, duplicate.Count(item => ReferenceEquals(item, source[0])));
            Assert.Equal(1, duplicate.Count(item => ReferenceEquals(item, source[1])));
            var first = PlexPlayQueue.Shuffle(source, new Random(42));
            var second = PlexPlayQueue.Shuffle(source, new Random(42));
            Assert.Equal("7,4,6,1,3,12,8,10,5,11,2,9", string.Join(',', first.Select(item => item.Id)));
            Assert.Equal(string.Join(',', first.Select(item => item.Id)), string.Join(',', second.Select(item => item.Id)));
            Assert.Equal(string.Join(',', source.Select(item => item.Id)), string.Join(',', Enumerable.Range(1, 12).Select(index => index.ToString())));
            Assert.Equal(string.Join(',', source.Select(item => item.Id).Order()), string.Join(',', first.Select(item => item.Id).Order()));
            Assert.True(first.Select(item => item.Id).SequenceEqual(second.Select(item => item.Id)));
        });
    }

    private static JsonObject Providers(params JsonObject[] features) => ProvidersWith("stream,download", features);

    private static JsonObject ProvidersWith(string? protocols, params JsonObject[] features)
    {
        var provider = new JsonObject
        {
            ["identifier"] = PlexClient.LibraryIdentifier,
            ["Feature"] = new JsonArray(features)
        };
        if (protocols is not null) provider["protocols"] = protocols;
        return new JsonObject { ["MediaProvider"] = new JsonArray(provider) };
    }

    private static JsonObject Feature(string type, string? key = null, string? requires = null, string? id = null,
        string? scrobbleKey = null, string? reverseKey = null)
    {
        var feature = new JsonObject { ["type"] = type };
        if (key is not null) feature["key"] = key;
        if (requires is not null) feature["requires"] = requires;
        if (id is not null) feature["id"] = id;
        if (scrobbleKey is not null) feature[type == "timeline" ? "scrobbleKey" : "key"] = scrobbleKey;
        if (reverseKey is not null) feature[type == "timeline" ? "unscrobbleKey" : "reverseKey"] = reverseKey;
        return feature;
    }
}
