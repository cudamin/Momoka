using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class JellyfinProtocolTests
{
    private static readonly DeviceIdentity Device = DeviceIdentity.Create("jellyfin-fixture", "1");
    private static readonly Uri ApiBase = new("https://jellyfin.invalid/media/");
    private const string Public = """{"ProductName":"Jellyfin","ServerName":"Fixture","Version":"12.2.0","Id":"server-id"}""";

    public static void Register()
    {
        RegisterRestoreCorrections();
        RegisterLatest();
        Test("Jellyfin：反向代理基址和显示地址往返保留路径", () =>
        {
            var address = EmbyServerAddress.Normalize("https://jellyfin.invalid/media/?x=1#view", MediaServerKind.Jellyfin);
            Assert.Equal(ApiBase, address);
            Assert.Equal(address, EmbyServerAddress.Normalize(EmbyServerAddress.ToDisplayString(address, MediaServerKind.Jellyfin), MediaServerKind.Jellyfin));
            Assert.Equal("https://jellyfin.invalid/media/emby/", EmbyServerAddress.Normalize("https://jellyfin.invalid/media").AbsoluteUri);
            Assert.False(EmbySignInIdentity.SameAddress("https://jellyfin.invalid/media", "https://jellyfin.invalid/media/emby", MediaServerKind.Jellyfin));
        });
        Test("Jellyfin：公开信息里的 \"Jellyfin Server\" 也要认成 Jellyfin", () =>
        {
            var info = JsonSerializer.Deserialize<PublicSystemInfo>(
                """{"ProductName":"Jellyfin Server","ServerName":"jellyfin","Version":"10.10.7","Id":"c1"}""")!;
            Assert.Equal(MediaServerKind.Jellyfin, info.ServerKind);
            Assert.Equal(MediaServerKind.Jellyfin,
                JsonSerializer.Deserialize<PublicSystemInfo>("""{"ProductName":"Jellyfin"}""")!.ServerKind);
            Assert.Equal(MediaServerKind.Emby,
                JsonSerializer.Deserialize<PublicSystemInfo>("""{"ProductName":"Emby Server"}""")!.ServerKind);
        });
        Case("Jellyfin：匿名探测先识别产品再构建登录正文与鉴权头", async () =>
        {
            using var handler = new Transport();
            handler.Reply = sent => sent.Path.EndsWith("AuthenticateByName", StringComparison.Ordinal)
                ? Json("""{"AccessToken":"fixture-token","User":{"Id":"u1","Name":"user","Policy":{"IsAdministrator":false,"EnableContentDownloading":false}}}""") : Json(Public);
            using var http = new EmbyHttp(handler);
            var gateway = new EmbyServerGateway(http, Device);
            var detected = await gateway.DetectAsync(ApiBase.AbsoluteUri, default);
            Assert.Equal(MediaServerKind.Jellyfin, detected.ServerKind);
            Assert.Equal(ApiBase, detected.ApiBase);
            var connection = await gateway.AuthenticateAsync(detected.ApiBase!, " user ", "fixture-password", default, detected.ServerKind, detected.Version, detected.Id);
            Assert.True(connection.UsesJellyfin12Routes);
            Assert.Equal(false, connection.IsAdministrator);
            Assert.Equal(false, connection.CanDownload, "登录响应里的下载权限要记到连接上");
            var login = handler.Sent.Single(sent => sent.Path.EndsWith("AuthenticateByName", StringComparison.Ordinal));
            Assert.Contains("MediaBrowser Client=", login.Authorization);
            Assert.Equal("", login.LegacyToken);
            using var json = JsonDocument.Parse(login.Body);
            Assert.Equal("user", json.RootElement.GetProperty("Username").GetString());
            Assert.Equal("fixture-password", json.RootElement.GetProperty("Pw").GetString());
            Assert.True(handler.Sent.All(sent => !sent.Url.Contains("fixture-token", StringComparison.Ordinal)));
        });
        Case("Jellyfin：直接登录后纠正产品但保留成功入口，只有确认地址才换基址", async () =>
        {
            using var handler = new Transport();
            handler.Reply = sent => sent.Path.EndsWith("AuthenticateByName", StringComparison.Ordinal)
                ? Json("""{"AccessToken":"fixture-token","User":{"Id":"u1","Name":"user","Policy":{"IsAdministrator":true}}}""")
                : Json(Public);
            using var http = new EmbyHttp(handler);
            var gateway = new EmbyServerGateway(http, Device);
            var assumed = new Uri("https://jellyfin.invalid/media/emby/");
            var connection = await gateway.AuthenticateAsync(assumed, "user", "fixture-password", default,
                MediaServerKind.Emby);
            Assert.Equal(MediaServerKind.Jellyfin, connection.ServerKind);
            Assert.Equal(assumed, connection.ApiBase, "直接登录时保留已成功请求的完整路径");
            Assert.True(connection.IsJellyfin && connection.IsAdministrator == true);
            Assert.Equal(assumed, EmbyServerAddress.Rebase(assumed, MediaServerKind.Emby, MediaServerKind.Jellyfin));
            Assert.Equal(ApiBase, EmbyServerAddress.Rebase(assumed, MediaServerKind.Emby, MediaServerKind.Jellyfin, ApiBase));
            Assert.Equal(assumed,
                EmbyServerAddress.Rebase(ApiBase, MediaServerKind.Jellyfin, MediaServerKind.Emby),
                "反过来也要把 /emby/ 补回来");
        });
        Case("Jellyfin：保存类型误作 Emby 时，恢复后按公开信息自愈并写回配置", async () =>
        {
            using var handler = new Transport
            {
                Reply = sent => Json(sent.Path.EndsWith("Info/Public", StringComparison.Ordinal)
                    ? Public : sent.Path.EndsWith("Users/Me", StringComparison.Ordinal)
                        ? "{\"Id\":\"u1\",\"Name\":\"user\",\"Policy\":{\"IsAdministrator\":true}}" : "{\"Items\":[]}")
            };
            var settings = new AppSettings();
            var profile = new ServerProfile
            {
                Url = "https://jellyfin.invalid/media",
                ServerKind = MediaServerKind.Emby,
                ServerVersion = "10.10.7"
            };
            var account = new AccountProfile
            {
                UserId = "u1",
                Username = "user",
                ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("fixture-token")
            };
            profile.Accounts.Add(account);
            settings.Servers.Add(profile);
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                using var session = new EmbySession(settings,
                    new SettingsStore(new AppPaths(directory), PassthroughSecretProtector.Instance),
                    new CredentialVault(PassthroughSecretProtector.Instance), Device, handler);
                Assert.True(await session.TryRestoreAsync(profile, account, default));
                Assert.Equal(MediaServerKind.Jellyfin, profile.ServerKind);
                Assert.Equal(MediaServerKind.Jellyfin, session.Connection!.ServerKind);
                Assert.Equal(ApiBase, session.Connection.ApiBase);
                Assert.Equal("https://jellyfin.invalid/media", profile.Url);
                Assert.Equal(ServerInterfaceFlavor.Jellyfin, new ServerCapabilities(session).InterfaceFlavor);
                Assert.Equal(true, session.Connection.IsAdministrator);
            }
        });
        Case("Jellyfin：接下来看问 Shows/NextUp，按 StartIndex/Limit 分页并要总数", async () =>
        {
            // 网页端 list.html?type=nextup 走的正是这条接口；网页端自己关掉总数（分页读数成了「0 的 0-0」），
            // 我们的页面靠总数滚动加载、货架角标也要真实项数，所以显式打开。
            using var handler = new Transport
            {
                Reply = sent => sent.Path.EndsWith("Shows/NextUp", StringComparison.Ordinal)
                    ? Json("""{"Items":[{"Id":"ep-1","Name":"下一集","Type":"Episode"}],"TotalRecordCount":23}""")
                    : Json("{\"Items\":[]}")
            };
            using var http = new EmbyHttp(handler);
            var client = Client(http);

            var page = await client.QueryNextUpAsync(20, 10, default);

            var sent = handler.Sent.Single(request => request.Path.EndsWith("Shows/NextUp", StringComparison.Ordinal));
            Assert.Contains("/media/Shows/NextUp", sent.Path);
            Assert.Contains("StartIndex=20", sent.Url);
            Assert.Contains("Limit=10", sent.Url);
            Assert.Contains("EnableTotalRecordCount=true", sent.Url);
            Assert.Contains("UserId=u1", sent.Url);
            // 网页端那一页（list.js getNextUpEpisodes）不发这两个参数，Momoka 的页也不发：
            // 页面仍是「服务器默认 includeResumable」的清单。把它们钉住，免得日后顺手把首页口径挪到整页。
            Assert.DoesNotContain("EnableResumable", sent.Url, "列表页不是首页，不带 resumable 开关");
            Assert.DoesNotContain("NextUpDateCutoff", sent.Url, "列表页不限日期");
            Assert.Equal(23, page.TotalRecordCount);
            Assert.Equal("ep-1", page.Items.Single().Id);
        });
        Case("Jellyfin：首页接下来照网页端关闭 resumable 并带 365 天日期起点", async () =>
        {
            // 2026-11-28 用户报「接下来那一栏 Momoka 和网页端显示的不一致」：继续观看里的 JoJos S6E4
            // 也在 Momoka 的接下来里排第一，网页端没有。jellyfin-web v10.10.7 的
            // homesections/sections/nextUp.ts 总会发 EnableResumable=false 和
            // NextUpDateCutoff=now-maxDaysForNextUp()（默认 365 天）；服务器端
            // TvShowsController.GetNextUp 的 enableResumable 默认却是 true。
            using var handler = new Transport
            {
                Reply = sent => Json("""{"Items":[],"TotalRecordCount":51}""")
            };
            using var http = new EmbyHttp(handler);
            var client = Client(http);

            var home = await client.QueryHomeNextUpAsync(12, default);

            var sent = handler.Sent.Single(request => request.Path.EndsWith("Shows/NextUp", StringComparison.Ordinal));
            Assert.Contains("Limit=12", sent.Url);
            Assert.Contains("EnableResumable=false", sent.Url, "正在看的那一集不该同时出现在继续观看和接下来");
            var query = sent.Url[(sent.Url.IndexOf('?') + 1)..];
            var parameters = query.Split('&').Select(pair => pair.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]), StringComparer.Ordinal);
            Assert.True(parameters.TryGetValue("NextUpDateCutoff", out var cutoff), "缺 NextUpDateCutoff");
            var days = (DateTime.UtcNow - DateTime.Parse(cutoff!,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal)).TotalDays;
            Assert.True(days is > 364.5 and < 365.5, $"截断点应在 365 天前，实际 {days:F2} 天");
            Assert.Equal(51, home.TotalRecordCount);
        });
        Case("Jellyfin：新版用户路由、字段与字幕路径符合当前契约", async () =>
        {
            using var handler = new Transport { Reply = sent => Json(sent.Path.EndsWith("Latest", StringComparison.Ordinal) ? "[]" : "{\"Items\":[]}") };
            using var http = new EmbyHttp(handler);
            var client = Client(http);
            await client.GetViewsAsync(default);
            await client.GetItemsAsync(new ItemQuery(), default);
            await client.GetItemAsync("item", default);
            await client.GetLatestAsync(null, 4, default);
            await client.QueryResumeAsync(0, 4, default);
            await client.MarkPlayedAsync("item", default);
            await client.SetFavoriteAsync("item", true, default);
            await client.DeleteSubtitleAsync("item", "source", 2, default);
            var expected = new[] { "/media/UserViews", "/media/Items", "/media/Items/item", "/media/Items/Latest", "/media/UserItems/Resume", "/media/UserPlayedItems/item", "/media/UserFavoriteItems/item", "/media/Videos/item/Subtitles/2" };
            Assert.Equal(string.Join('|', expected), string.Join('|', handler.Sent.Select(sent => sent.Path)));
            Assert.DoesNotContain("MediaSourceId", handler.Sent[^1].Url);
            Assert.DoesNotContain("ProductionYear", handler.Sent[1].Url);
            Assert.DoesNotContain("PremiereDate", handler.Sent[1].Url);
            Assert.Contains("UserId=u1", handler.Sent[1].Url);
            Assert.True(handler.Sent.All(sent => sent.Authorization.Contains("Token=\"fixture-token\"", StringComparison.Ordinal) && sent.LegacyToken.Length == 0));
        });
        Case("Jellyfin：旧版保留用户路由但使用标准认证", async () =>
        {
            using var handler = new Transport();
            using var http = new EmbyHttp(handler);
            var client = Client(http, "10.11.0");
            await client.GetViewsAsync(default);
            await client.MarkUnplayedAsync("item", default);
            Assert.Equal("/media/Users/u1/Views", handler.Sent[0].Path);
            Assert.Equal("/media/Users/u1/PlayedItems/item", handler.Sent[1].Path);
            Assert.Contains("Token=", handler.Sent[0].Authorization);
        });
        Case("Jellyfin：普通账号权限由用户 Policy 决定且不请求管理员详情", async () =>
        {
            using var handler = new Transport
            {
                Reply = sent => Json(sent.Path.EndsWith("Users/Me", StringComparison.Ordinal)
                ? """{"Id":"u1","Policy":{"IsAdministrator":false}}""" : Public)
            };
            using var http = new EmbyHttp(handler);
            var info = await Client(http).GetSystemInfoAsync(default);
            Assert.True(info.IsRestricted);
            Assert.False(handler.Sent.Any(sent => sent.Path == "/media/System/Info"));
        });
        Test("Jellyfin：不支持的写操作和通知在请求前拒绝", () =>
        {
            using var handler = new Transport();
            using var http = new EmbyHttp(handler);
            var client = Client(http);
            Assert.Throws<NotSupportedException>(() => client.ValidateItemRefreshAsync("item", default).GetAwaiter().GetResult());
            Assert.Throws<NotSupportedException>(() => client.ResetMetadataAsync("item", default).GetAwaiter().GetResult());
            Assert.Throws<NotSupportedException>(() => client.HideFromResumeAsync("item", true, default).GetAwaiter().GetResult());
            Assert.Throws<NotSupportedException>(() => client.GetNotificationUsersAsync(default).GetAwaiter().GetResult());
            Assert.Throws<NotSupportedException>(() => client.GetNotificationsAsync(default).GetAwaiter().GetResult());
            Assert.Equal(0, handler.Sent.Count);
        });
        Case("Jellyfin：重定向离开来源后移除标准认证", async () =>
        {
            using var handler = new Transport();
            handler.Reply = _ => handler.Sent.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://cdn.invalid/file") } }
                : Json("{}");
            using var http = new EmbyHttp(handler);
            await http.GetBytesAsync(ApiBase, new(Device, "fixture-token", ServerKind: MediaServerKind.Jellyfin), default);
            Assert.Contains("Token=", handler.Sent[0].Authorization);
            Assert.Equal("", handler.Sent[1].Authorization);
            Assert.Equal("", handler.Sent[1].LegacyToken);
        });
        Case("Jellyfin：恢复保存令牌先刷新版本与权限再读取媒体库", async () =>
        {
            using var handler = new Transport
            {
                Reply = sent => Json(sent.Path.EndsWith("Info/Public", StringComparison.Ordinal) ? Public
                : sent.Path.EndsWith("Users/Me", StringComparison.Ordinal) ? """{"Id":"u1","Policy":{"IsAdministrator":true}}""" : "{\"Items\":[]}")
            };
            var settings = new AppSettings();
            var profile = new ServerProfile { Url = ApiBase.AbsoluteUri, ServerKind = MediaServerKind.Jellyfin, ServerVersion = "10.11.0" };
            var account = new AccountProfile { UserId = "u1", Username = "user", ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("fixture-token") };
            profile.Accounts.Add(account);
            settings.Servers.Add(profile);
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                using var session = new EmbySession(settings, new SettingsStore(new AppPaths(directory), PassthroughSecretProtector.Instance),
                    new CredentialVault(PassthroughSecretProtector.Instance), Device, handler);
                Assert.True(await session.TryRestoreAsync(profile, account, default));
                Assert.Equal("/media/System/Info/Public", handler.Sent[0].Path);
                Assert.Equal("/media/Users/Me", handler.Sent[1].Path);
                Assert.Equal("/media/UserViews", handler.Sent[2].Path);
                Assert.Equal("12.2.0", profile.ServerVersion);
                Assert.Equal(true, session.Connection!.IsAdministrator);
                Assert.Equal(MediaServerKind.Jellyfin, new ServerCapabilities(session).ServerKind);
            }
        });
        Case("Jellyfin：封面上传使用 Base64 和正确图片路径", async () =>
        {
            var handler = new Transport();
            using var http = new EmbyHttp(handler);
            await Client(http).UploadImageAsync("item", "Primary", [0, 1, 2, 255], "image/png", default);
            Assert.Equal("AAEC/w==", handler.Sent.Single().Body);
            Assert.Equal("/media/Items/item/Images/Primary", handler.Sent.Single().Path);
        });
        Test("Jellyfin：10.10 起详情读取媒体段，片头片尾进跳过计划", () =>
        {
            using var handler = new Transport
            {
                Reply = sent => Json(sent.Path.EndsWith("/MediaSegments/ep1", StringComparison.Ordinal)
                    ? """{"Items":[{"Type":"Intro","StartTicks":50000000,"EndTicks":950000000},{"Type":"Outro","StartTicks":13800000000,"EndTicks":14900000000},{"Type":"Commercial","StartTicks":6000000000,"EndTicks":6100000000}]}"""
                    : """{"Id":"ep1","Type":"Episode","RunTimeTicks":15000000000,"Chapters":[]}""")
            };
            using var http = new EmbyHttp(handler);
            var item = Client(http).GetItemAsync("ep1", default).GetAwaiter().GetResult();

            Assert.True(handler.Sent.Any(sent => sent.Path.EndsWith("/MediaSegments/ep1", StringComparison.Ordinal)));
            Assert.Equal(2, item.SkipMarkers.Count);
            var sections = SkipSectionPlanner.Resolve(item);
            Assert.Equal((SkipSectionKind.Opening, 5d, 95d), (sections[0].Kind, sections[0].Start, sections[0].End));
            Assert.Equal((SkipSectionKind.Ending, 1380d, 1490d), (sections[1].Kind, sections[1].Start, sections[1].End));
        });
        Test("Jellyfin：10.10 之前不发媒体段请求", () =>
        {
            using var handler = new Transport { Reply = _ => Json("""{"Id":"ep1","Type":"Episode"}""") };
            using var http = new EmbyHttp(handler);
            var item = Client(http, "10.9.11").GetItemAsync("ep1", default).GetAwaiter().GetResult();

            Assert.Equal(0, item.SkipMarkers.Count);
            Assert.False(handler.Sent.Any(sent => sent.Path.Contains("MediaSegments", StringComparison.Ordinal)));
        });
        Test("Jellyfin：媒体段接口缺失时详情照常返回", () =>
        {
            using var handler = new Transport
            {
                Reply = sent => sent.Path.Contains("MediaSegments", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Json("""{"Id":"ep1","Type":"Episode"}""")
            };
            using var http = new EmbyHttp(handler);
            var item = Client(http).GetItemAsync("ep1", default).GetAwaiter().GetResult();

            Assert.Equal("ep1", item.Id);
            Assert.Equal(0, item.SkipMarkers.Count);
        });
        Test("Jellyfin：不兼容排序有显隐判据且保留身份边界", () =>
        {
            Assert.True(JellyfinQuery.SupportsSort(EmbySortBy.DateAdded));
            Assert.False(JellyfinQuery.SupportsSort("TotalBitrate,SortName"));
            var original = Connection();
            Assert.False(original.IsSameIdentityAs(original with { ServerKind = MediaServerKind.Emby }));
            Assert.False(original.IsSameIdentityAs(original with { ServerId = "other-server" }));
            Assert.True(original.IsSameIdentityAs(original with { AccessToken = "replacement" }));
        });
        Case("Jellyfin：列表请求字段补 CanDelete 与 CanDownload，10.x 与 12.x 都生效", async () =>
        {
            foreach (var version in new[] { "10.10.7", "12.2.0" })
            {
                using var handler = new Transport();
                using var http = new EmbyHttp(handler);
                var client = Client(http, version);
                await client.GetItemsAsync(new ItemQuery { Fields = EmbyFields.Browse }, default);

                var fields = Query(handler.Sent[0].Url)["Fields"];
                Assert.Equal(JellyfinQuery.MenuFields(EmbyFields.Browse), fields, version);
                Assert.Contains("CanDelete", fields);
                Assert.Contains("CanDownload", fields);
                Assert.True(fields.Split(',').SequenceEqual(fields.Split(',').Distinct()), "Fields 不应重复");
            }
        });
        Case("Jellyfin：12.x 单条详情不带 Fields，10.x 单条带补全后的字段", async () =>
        {
            using var handler = new Transport { Reply = _ => Json("""{"Id":"item","Type":"Movie"}""") };
            using var http = new EmbyHttp(handler);
            await Client(http, "12.2.0").GetItemAsync("item", default, EmbyFields.Detail);
            await Client(http, "10.10.7").GetItemAsync("item", default, EmbyFields.Detail);
            var modern = handler.Sent.First(sent => sent.Path == "/media/Items/item");
            var legacy = handler.Sent.First(sent => sent.Path == "/media/Users/u1/Items/item");
            Assert.False(Query(modern.Url).ContainsKey("Fields"), "12.x 的 /Items/{id} 返回完整条目，不带 Fields");
            Assert.Equal(JellyfinQuery.MenuFields(EmbyFields.Detail), Query(legacy.Url)["Fields"]);
        });
        Case("Jellyfin：Emby 列表请求字段保持原样，不被追加 CanDelete/CanDownload", async () =>
        {
            using var handler = new Transport();
            using var http = new EmbyHttp(handler);
            var emby = Connection("4.10.3.0") with { ServerKind = MediaServerKind.Emby };
            await new EmbyClient(http, emby).GetItemsAsync(new ItemQuery { Fields = EmbyFields.Browse }, default);
            var fields = Query(handler.Sent[0].Url)["Fields"];
            Assert.Equal(EmbyFields.Browse, fields);
            Assert.False(fields.Contains("CanDelete", StringComparison.Ordinal));
            Assert.False(fields.Contains("CanDownload", StringComparison.Ordinal));
        });
        Test("Jellyfin：媒体信息 DTO 新字段可反序列化且不破坏 Emby 旧响应", () =>
        {
            const string json = """
                {
                  "Id":"movie","Type":"Movie","Name":"片","CanDelete":true,"CanDownload":false,
                  "MediaSources":[{
                    "Id":"v1","Container":"mkv","Formats":["mkv","webm"],"Type":"Default","Timestamp":"2026-01-02T03:04:05Z",
                    "MediaStreams":[{
                      "Type":"Video","Codec":"hevc","CodecTag":"[0][0][0][0]","Level":153,"IsAVC":false,
                      "ReferenceFrameRate":23.976,"IsAnamorphic":true,"IsInterlaced":false,"Rotation":90,
                      "NalLengthSize":"4","ColorSpace":"bt2020nc","ColorTransfer":"smpte2084","ColorPrimaries":"bt2020",
                      "PixelFormat":"yuv420p10le","RefFrames":4,"VideoDoViTitle":"Dolby Vision Profile 8.1",
                      "DvVersionMajor":1,"DvVersionMinor":0,"DvProfile":8,"DvLevel":6,"RpuPresentFlag":1,
                      "ElPresentFlag":0,"BlPresentFlag":1,"DvBlSignalCompatibilityId":1,
                      "SampleRate":48000,"BitRate":8000000,"Index":0
                    }]
                  }]
                }
                """;
            var item = JsonSerializer.Deserialize<EmbyItem>(json, EmbyHttp.Json)!;
            Assert.Equal(true, item.CanDelete);
            Assert.Equal(false, item.CanDownload);
            var source = item.MediaSources.Single();
            Assert.Equal("Default", source.Type);
            Assert.Equal("2026-01-02T03:04:05Z", source.Timestamp);
            Assert.True(source.Formats!.SequenceEqual(["mkv", "webm"]));
            var stream = source.MediaStreams.Single();
            Assert.Equal("[0][0][0][0]", stream.CodecTag);
            Assert.Equal(153, stream.Level);
            Assert.Equal(false, stream.IsAVC);
            Assert.Equal(23.976, stream.ReferenceFrameRate);
            Assert.Equal(true, stream.IsAnamorphic);
            Assert.Equal(false, stream.IsInterlaced);
            Assert.Equal(90, stream.Rotation);
            Assert.Equal("4", stream.NalLengthSize);
            Assert.Equal("bt2020nc", stream.ColorSpace);
            Assert.Equal("smpte2084", stream.ColorTransfer);
            Assert.Equal("bt2020", stream.ColorPrimaries);
            Assert.Equal("yuv420p10le", stream.PixelFormat);
            Assert.Equal(4, stream.RefFrames);
            Assert.Equal("Dolby Vision Profile 8.1", stream.VideoDoViTitle);
            Assert.Equal((1, 0, 8, 6, 1, 0, 1, 1), (stream.DvVersionMajor, stream.DvVersionMinor, stream.DvProfile,
                stream.DvLevel, stream.RpuPresentFlag, stream.ElPresentFlag, stream.BlPresentFlag, stream.DvBlSignalCompatibilityId));
            Assert.Equal(48000, stream.SampleRate);
            // 旧响应（Emby 没有这些位）保持 null，不因新增字段报错或补默认值。
            var legacy = JsonSerializer.Deserialize<EmbyItem>("""{"Id":"x","Type":"Movie","MediaSources":[{"Id":"v","MediaStreams":[{"Type":"Video"}]}]}""", EmbyHttp.Json)!;
            Assert.Equal(null, legacy.CanDownload);
            Assert.Equal(null, legacy.MediaSources[0].Formats);
            Assert.Equal(null, legacy.MediaSources[0].MediaStreams[0].CodecTag);
            Assert.Equal(null, legacy.MediaSources[0].MediaStreams[0].SampleRate);
        });
    }

    private static EmbyConnection Connection(string version = "12.2.0") =>
        new(ApiBase, "fixture-token", "u1", "user", "Fixture", Device)
        { ServerKind = MediaServerKind.Jellyfin, ServerVersion = version, ServerId = "server-id" };

    private static EmbyClient Client(EmbyHttp http, string version = "12.2.0") => new(http, Connection(version));
    private static Dictionary<string, string> Query(string url) => url[(url.IndexOf('?') + 1)..]
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : "", StringComparer.Ordinal);
    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    private static void Case(string name, Func<Task> action) => Test(name, () => action().GetAwaiter().GetResult());

    private sealed record SentRequest(string Url, string Path, string Authorization, string LegacyToken, string Body);
    private sealed class Transport : HttpMessageHandler
    {
        public List<SentRequest> Sent { get; } = [];
        public Func<SentRequest, HttpResponseMessage> Reply { get; set; } = _ => Json("{\"Items\":[]}");
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = new SentRequest(request.RequestUri!.AbsoluteUri, request.RequestUri.AbsolutePath,
                request.Headers.TryGetValues("Authorization", out var authorization) ? string.Join("", authorization) : "",
                request.Headers.TryGetValues("X-Emby-Token", out var legacy) ? string.Join("", legacy) : "",
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            Sent.Add(sent);
            return Reply(sent);
        }
    }
}
