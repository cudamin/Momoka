using System.Net;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class TranscodingTests
{
    // 走实际来源识别、认证头、后端分派和播放器交接，仅在 HTTP 和原生句柄边界放替身。
    private static async Task ServerPlaybackAsync(MediaServerKind kind)
    {
        using var temp = new FixtureDirectory();
        var settings = new AppSettings();
        settings.Playback.ReportProgressToServer = false;
        var server = new ServerProfile { ServerKind = kind, Url = kind == MediaServerKind.FnNas ? "https://fixture.invalid/v" : "https://fixture.invalid" };
        var account = new AccountProfile { Username = "fixture", UserId = "user", ProtectedAccessToken = Marker };
        server.Accounts.Add(account);
        settings.Servers.Add(server);
        var header = kind switch { MediaServerKind.Emby => "X-Emby-Token", MediaServerKind.Plex => "X-Plex-Token", _ => "Authorization" };
        var opened = 0;
        var closed = 0;
        var sessionId = "";
        using var handler = new Handler(Reply);
        var protector = PassthroughSecretProtector.Instance;
        using var session = new EmbySession(settings, new SettingsStore(new AppPaths(temp.FullName), protector),
            new CredentialVault(protector), DeviceIdentity.Create("fixture", "1"), handler);
        Assert.True(await session.TryRestoreAsync(server, account, default), string.Join(",", handler.Requests.Select(s => s.Url.AbsolutePath)));
        Assert.Equal(kind, session.Connection!.ServerKind);
        var original = new PlaybackLifecycleTests.Handle { Status = new() { Loaded = true, Paused = true, Position = 18.5 } };
        var converted = new PlaybackLifecycleTests.Handle();
        var backend = new PlaybackLifecycleTests.Backend
        {
            Next = (request, _) => Task.FromResult<IPlaybackHandle>(request.Transcode is null ? original : converted)
        };
        var service = new PlaybackService(session, settings, () => backend, new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders)));
        var ticket = Video();
        if (kind == MediaServerKind.Plex)
        {
            ticket.Source.PlexMediaIndex = 2;
            ticket.Source.DirectStreamUrl = new(session.Connection.ApiBase, "library/parts/25/1/file.mkv");
        }
        if (kind == MediaServerKind.FnNas) ticket.Source.DirectStreamUrl = new(session.Connection.ApiBase, "media/range/first");
        var direct = service.PlayAsync(ticket, default);
        try
        {
            await Task.WhenAny(direct, original.Started.Task);
            if (direct.IsCompleted) await direct;
            var menu = await service.GetVideoQualityMenuAsync(default);
            Assert.NotNull(menu);
            Assert.Equal(0, opened);
            var quality = menu!.Options.Single(q => q.Height == 720 && q.Bitrate == 4_000_000);
            var choice = service.ChooseVideoQuality(menu, quality);
            Assert.NotNull(choice);
            var playing = service.PlayAsync(ticket.WithChoice(choice), default);
            await Task.WhenAny(playing, converted.Started.Task);
            if (playing.IsCompleted) await playing;
            await direct;
            var request = backend.Starts.Last();
            Assert.Equal(1, opened);
            Assert.True(request.StartPaused && request.StartSeconds == 18.5);
            Assert.Equal(quality, request.Transcode?.Stream.Quality);
            Assert.Equal(quality, (await service.GetVideoQualityMenuAsync(default))?.Current);
            using var upstream = new Handler(sent =>
            {
                Assert.True(sent.HasMarker(header));
                Assert.Equal("fixture.invalid", sent.Url.Host);
                Assert.True(sent.Url.AbsolutePath.EndsWith("/part.ts", StringComparison.Ordinal));
                return Json("sample");
            });
            await using var proxy = new PlaybackHttpTransport(request, upstream);
            var local = proxy.Prepare(request);
            Assert.True(local.MediaUrl.IsLoopback && local.HttpHeaders.Count == 0 && local.Transcode is null);
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var playlist = await http.GetStringAsync(local.MediaUrl);
            var variant = LocalPath(playlist);
            var segment = LocalPath(await http.GetStringAsync(variant));
            Assert.Equal("sample", await http.GetStringAsync(segment));
            Assert.Equal(1, upstream.Requests.Count);
            converted.End();
            await playing;
            Assert.Equal(1, closed);
            Assert.False(handler.Requests.Any(s => s.Url.AbsolutePath.Contains("/Sessions/Playing", StringComparison.Ordinal)
                || s.Url.AbsolutePath.EndsWith("/record", StringComparison.Ordinal) || s.Url.AbsolutePath.EndsWith("/timeline", StringComparison.Ordinal)));
        }
        finally { await service.StopAsync(); }

        HttpResponseMessage Reply(Sent sent)
        {
            Assert.Equal("fixture.invalid", sent.Url.Host);
            var path = sent.Url.AbsolutePath;
            if (path.EndsWith("/System/Info/Public", StringComparison.OrdinalIgnoreCase)) return kind switch
            {
                MediaServerKind.Jellyfin => Json("""{"ProductName":"Jellyfin","ServerName":"Fixture","Version":"10.10.7","Id":"server"}"""),
                MediaServerKind.Emby => Json("""{"ProductName":"Emby Server","ServerName":"Fixture","Version":"4.9.0.0","Id":"server"}"""),
                _ => new(HttpStatusCode.NotFound)
            };
            if (path.EndsWith("/identity", StringComparison.Ordinal)) return kind == MediaServerKind.Plex
                ? Json("""{"MediaContainer":{"machineIdentifier":"machine","version":"1.41.2"}}""") : new(HttpStatusCode.NotFound);
            if (path.EndsWith("/sys/config", StringComparison.Ordinal)) return kind == MediaServerKind.FnNas
                ? Json("""{"code":0,"data":{"server_guid":"server","server_name":"Fixture"}}""") : new(HttpStatusCode.NotFound);
            if (path.EndsWith("/sys/version", StringComparison.Ordinal)) return kind == MediaServerKind.FnNas
                ? Json("""{"code":0,"data":{"version":"0.9.8","mediasrvVersion":"0.8.43"}}""") : new(HttpStatusCode.NotFound);
            Assert.True(sent.HasMarker(header), path);
            switch (sent.Url.Segments.Last())
            {
                case "Me": return Json("""{"Id":"user","Name":"fixture","Policy":{"EnableVideoPlaybackTranscoding":true}}""");
                case "Views": return Json("""{"Items":[]}""");
                case "info": return Json("""{"code":0,"data":{"guid":"user","username":"fixture"}}""");
                case "list": return Json("""{"code":0,"data":[]}""");
                case "sum": return Json("""{"code":0,"data":{}}""");
                case "/": return Json("""{"MediaContainer":{"machineIdentifier":"machine","transcoderVideo":true}}""");
                case "sections": return Json("""{"MediaContainer":{"Directory":[]}}""");
                case "PlaybackInfo": return Json(Allowed);
                case "quality": return Json("""{"code":0,"data":[{"resolution":"720p","bitrate":4000000}]}""");
                case "play": return Json("""{"code":0,"data":{"play_link":"/v/media/sample/preset.m3u8"}}""");
                case "start.m3u8":
                    sessionId = System.Web.HttpUtility.ParseQueryString(sent.Url.Query)["session"]!;
                    Assert.True(!string.IsNullOrEmpty(sessionId));
                    opened++;
                    return Json(Master.Replace("main.m3u8", $"session/{sessionId}/base/main.m3u8"));
                case "master.m3u8" or "preset.m3u8": opened++; return Json(Master);
                case "main.m3u8": return Json(Vod.Replace("hls1/0.ts", "part.ts"));
                case "ActiveEncodings" or "stop" or "p":
                    if (kind == MediaServerKind.Plex) Assert.Contains("session=" + sessionId, sent.Url.Query);
                    if (kind == MediaServerKind.FnNas) Assert.Equal("/v/media/sample/preset.m3u8", sent.Body["playLink"]!.ToString());
                    closed++;
                    return Json("""{"code":0,"data":null}""");
                default: throw new AssertionException("未安排的请求 " + path);
            }
        }
    }
}
