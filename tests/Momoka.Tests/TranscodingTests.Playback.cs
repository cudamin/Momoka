using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Media;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;
using Fixture = Momoka.Tests.PlaybackLifecycleTests.Fixture;
using Handle = Momoka.Tests.PlaybackLifecycleTests.Handle;

namespace Momoka.Tests;

internal static partial class TranscodingTests
{
    private static void RegisterPlayback()
    {
        Case("转码：直放、换档、原画保留实际时刻、暂停和源轨道，按会话上报并释放", SwitchAsync);
        Case("转码：拒绝、错误清单、子清单和取消均不停止旧播放，关闭已分配会话", FailuresAsync);
        Case("转码：切片、撤销权限和乱序返回后旧档位不能用于当前文件", RevokedAsync);
        Case("转码：预读清单时切换影片，撤销原请求并释放会话，不中断新片", SupersededAsync);
        Case("转码：选择外挂时不烧录字幕，切回原画保留用户关字幕的操作", ExternalSubtitleAsync);
        Case("转码：主清单、视频清单、分片经真实回环读取，重定向和嵌套清单被拒绝", ProxyAsync);
        Test("转码：只重建清单的安全字段、拒绝越界和不支持的 HLS 地址", PlaylistBoundaries);
    }

    private static void Arrange(Fixture fixture, params Handle[] handles)
    {
        var index = 0;
        fixture.Backend.Next = (_, _) => Task.FromResult<IPlaybackHandle>(handles[index++]);
        fixture.Transport.Reply = (sent, _) => Task.FromResult(Json(BodyFor(sent.Path)));
    }

    private static string BodyFor(string path) => path.Split('/').Last() switch
    {
        "PlaybackInfo" => Allowed,
        "master.m3u8" => Master,
        "main.m3u8" => Vod,
        _ => "{}"
    };

    private static int Closed(Fixture fixture) => fixture.Transport.Requests.Count(x => x.Path.EndsWith("/ActiveEncodings", StringComparison.Ordinal));

    private static async Task<VideoQualityMenu> MenuAsync(Fixture fixture) =>
        await fixture.Service.GetVideoQualityMenuAsync(default) ?? throw new AssertionException("未获得转码菜单");

    private static async Task SwitchAsync()
    {
        using var fixture = new Fixture();
        var ticket = Video();
        var first = new Handle { Status = new() { Paused = true, Position = 12.3, Loaded = true } };
        var second = new Handle { Status = new() { Paused = true, Position = 42.25, Loaded = true } };
        var third = new Handle();
        Arrange(fixture, first, second, third);
        var service = fixture.Service;
        var original = service.PlayAsync(ticket, default);
        try
        {
            await first.Started.Task;
            Assert.True(fixture.Backend.Starts.Single().Transcode is null);
            Assert.False(fixture.Transport.Requests.Any(x => x.Path.Contains("PlaybackInfo", StringComparison.Ordinal)));
            var menu = await MenuAsync(fixture);
            Assert.Null(menu.Current);
            Assert.Null(service.ChooseVideoQuality(menu, null));
            Assert.Null(service.ChooseVideoQuality(menu, new(1080, 12_000_000)));
            var change = service.ChooseVideoQuality(menu, Target);
            Assert.NotNull(change);
            first.Status = first.Status with { Position = 21.75 };
            var playing = service.PlayAsync(ticket.WithChoice(change), default);
            await Task.WhenAny(second.Started.Task, playing);
            if (playing.IsCompleted) await playing;
            await original;
            var current = fixture.Backend.Starts.Last();
            Assert.Equal(Target, current.Transcode?.Stream.Quality);
            Assert.Equal(21.75, current.StartSeconds);
            Assert.True(current.StartPaused);
            Assert.True(MpvArgumentBuilder.Build(current, "fixture").Contains("--pause=yes"));
            Assert.Equal(2, current.AudioStreamIndex);
            Assert.Equal(3, current.SubtitleStreamIndex);
            Assert.Null(current.AudioId);
            Assert.Null(current.SubtitleId);
            var start = JsonNode.Parse(fixture.Transport.Requests.Last(s => s.IsStart).Body)!;
            Assert.Equal("session-b", start["PlaySessionId"]!.ToString());
            Assert.Equal("Transcode", start["PlayMethod"]!.ToString());
            Assert.True(start["IsPaused"]!.GetValue<bool>());
            Assert.False(service.IsCurrentMenu(menu));
            var activeMenu = await MenuAsync(fixture);
            Assert.Equal(Target, activeMenu.Current);
            Assert.Null(service.ChooseVideoQuality(activeMenu, Target));
            var direct = service.ChooseVideoQuality(activeMenu, null);
            Assert.NotNull(direct);
            var restored = service.PlayAsync(ticket.WithChoice(direct), default);
            await Task.WhenAny(third.Started.Task, restored);
            if (restored.IsCompleted) await restored;
            await playing;
            Assert.Equal(1, Closed(fixture));
            var request = fixture.Backend.Starts.Last();
            Assert.Null(request.Transcode);
            Assert.Equal(fixture.Backend.Starts.First().MediaUrl, request.MediaUrl);
            Assert.Equal(42.25, request.StartSeconds);
            Assert.True(request.StartPaused);
            Assert.Equal(2, request.AudioStreamIndex);
            Assert.Equal(3, request.SubtitleStreamIndex);
            var stop = JsonNode.Parse(fixture.Transport.Requests.Last(s => s.IsStop).Body)!;
            Assert.Equal("session-b", stop["PlaySessionId"]!.ToString());
            Assert.Equal("Transcode", stop["PlayMethod"]!.ToString());
            third.End();
            await restored;
            Assert.Null(await service.GetVideoQualityMenuAsync(default));
        }
        finally { await service.StopAsync(); }
    }

    private static async Task FailuresAsync()
    {
        using var fixture = new Fixture();
        fixture.Settings.Playback.ReportProgressToServer = false;
        var ticket = Video();
        var first = new Handle();
        Arrange(fixture, first);
        var service = fixture.Service;
        var playing = service.PlayAsync(ticket, default);
        try
        {
            await first.Started.Task;
            var menu = await MenuAsync(fixture);
            var change = ticket.WithChoice(service.ChooseVideoQuality(menu, Target));
            foreach (var scenario in new[] { "denied", "malformed", "child", "redirect", "cancel", "backend" })
            {
                using var cancellation = new CancellationTokenSource();
                var previous = Closed(fixture);
                fixture.Transport.Reply = (sent, token) =>
                {
                    if (sent.Path.EndsWith("/PlaybackInfo", StringComparison.Ordinal) && scenario == "denied")
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                    if (sent.Path.EndsWith("/main.m3u8", StringComparison.Ordinal))
                    {
                        if (scenario == "cancel") { cancellation.Cancel(); token.ThrowIfCancellationRequested(); }
                        if (scenario == "child") return Task.FromResult(Json("#EXTM3U\n#EXTINF:6,\nhttps://another.invalid/file.ts"));
                        if (scenario == "redirect") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found));
                    }
                    if (scenario == "malformed" && sent.Path.EndsWith("/master.m3u8", StringComparison.Ordinal)) return Task.FromResult(Json("bad"));
                    return Task.FromResult(Json(BodyFor(sent.Path)));
                };
                fixture.Backend.Next = (_, _) => throw new IOException("offline");
                var failure = service.PlayAsync(change, cancellation.Token);
                try { await failure; throw new AssertionException("错误的转码请求竟起播成功"); }
                catch (Exception error) when (error is InvalidDataException or EmbyApiException or OperationCanceledException or IOException)
                {
                    Assert.True(scenario switch
                    {
                        "denied" => error is EmbyApiException { StatusCode: HttpStatusCode.Forbidden },
                        "cancel" => error is OperationCanceledException,
                        "redirect" => error is EmbyApiException,
                        "backend" => error is IOException,
                        _ => error is InvalidDataException
                    }, scenario + " " + error.GetType().Name);
                }
                Assert.Equal(previous + (scenario == "denied" ? 0 : 1), Closed(fixture));
                if (scenario == "backend") break;
                Assert.True(service.IsCurrentMenu(menu));
                Assert.Equal(0, first.StopCount);
                Assert.Equal(1, fixture.Backend.Starts.Count);
            }
            Assert.False(fixture.Transport.Requests.Any(x => x.IsProgress || x.IsStart || x.IsStop));
        }
        finally { await service.StopAsync(); await playing; }
    }

    private static async Task RevokedAsync()
    {
        using var fixture = new Fixture();
        var first = new Handle();
        var next = new Handle();
        Arrange(fixture, first, next);
        var service = fixture.Service;
        var ticket = Video();
        var old = service.PlayAsync(ticket, default);
        try
        {
            await first.Started.Task;
            var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.Reply = (_, _) => delayed.Task;
            var pending = service.GetVideoQualityMenuAsync(default);
            fixture.Transport.Reply = (sent, _) => Task.FromResult(Json(BodyFor(sent.Path)));
            var menu = await MenuAsync(fixture);
            delayed.SetResult(Json(Allowed));
            Assert.Null(await pending);
            Assert.True(service.IsCurrentMenu(menu));
            var change = ticket.WithChoice(service.ChooseVideoQuality(menu, Target));
            var scope = fixture.Session.Capture(ticket.Item);
            fixture.Session.ConfirmCollectionPermission(scope, null, scope.PermissionRevision, transcodeVideo: false);
            Assert.False(service.IsCurrentMenu(menu));
            Assert.Null(await service.GetVideoQualityMenuAsync(default));
            Assert.Null(service.ChooseVideoQuality(menu, Target));
            Assert.Throws<OperationCanceledException>(() => service.PlayAsync(change, default).GetAwaiter().GetResult());
            Assert.Equal(0, first.StopCount);
            var nextTask = service.PlayAsync(PlaybackLifecycleTests.Ticket("two"), default);
            await next.Started.Task;
            Assert.Null(await service.GetVideoQualityMenuAsync(default));
            Assert.Throws<OperationCanceledException>(() => service.PlayAsync(change, default).GetAwaiter().GetResult());
            Assert.Equal(0, next.StopCount);
            next.End();
            await nextTask;
        }
        finally { await service.StopAsync(); await old; }
    }

    private static async Task SupersededAsync()
    {
        using var fixture = new Fixture();
        var first = new Handle();
        var next = new Handle();
        Arrange(fixture, first, next);
        var service = fixture.Service;
        var ticket = Video();
        var original = service.PlayAsync(ticket, default);
        var manifest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await first.Started.Task;
            var change = service.ChooseVideoQuality(await MenuAsync(fixture), Target);
            fixture.Transport.Reply = (sent, token) =>
            {
                if (!sent.Path.EndsWith("/main.m3u8", StringComparison.Ordinal)) return Task.FromResult(Json(BodyFor(sent.Path)));
                manifest.TrySetResult();
                return delayed.Task.WaitAsync(token);
            };
            var pending = service.PlayAsync(ticket.WithChoice(change), default);
            await manifest.Task;
            Assert.Equal(0, first.StopCount);
            var replacement = service.PlayAsync(PlaybackLifecycleTests.Ticket("next"), default);
            await next.Started.Task;
            try { await pending; throw new AssertionException("迟到的转码请求没有撤销"); }
            catch (OperationCanceledException) { }
            Assert.Equal(1, Closed(fixture));
            Assert.Equal(2, fixture.Backend.Starts.Count);
            Assert.Equal("next", service.NowPlaying?.Id);
            Assert.Equal(0, next.StopCount);
            next.End();
            await replacement;
        }
        finally { delayed.TrySetCanceled(); await service.StopAsync(); await original; }
    }

    private static async Task ExternalSubtitleAsync()
    {
        using var fixture = new Fixture();
        var ticket = Video();
        ticket.Source.MediaStreams.Single(s => s.Index == 3).IsExternal = true;
        var first = new Handle();
        var second = new Handle();
        var third = new Handle();
        Arrange(fixture, first, second, third);
        var service = fixture.Service;
        var original = service.PlayAsync(ticket, default);
        try
        {
            await first.Started.Task;
            var change = service.ChooseVideoQuality(await MenuAsync(fixture), Target);
            var playing = service.PlayAsync(ticket.WithChoice(change), default);
            await second.Started.Task;
            await original;
            var request = fixture.Backend.Starts.Last();
            Assert.True(request.Transcode is { EmbeddedSubtitle: false });
            Assert.DoesNotContain("SubtitleStreamIndex", request.MediaUrl.Query);
            Assert.NotNull(request.SelectedExternalSubtitle);
            Assert.Equal(fixture.Backend.Starts.First().SelectedExternalSubtitle, request.SelectedExternalSubtitle);
            var external = new MpvTrack(1, "sub", null, null, true, true)
            {
                External = true,
                MainSelection = 0,
                ExternalFilename = request.SelectedExternalSubtitle!.AbsoluteUri
            };
            second.PublishTracks([external]);
            var menu = await MenuAsync(fixture);
            Assert.Equal(3, service.ChooseVideoQuality(menu, null)?.SubtitleStreamIndex);
            second.PublishTracks([external with { Selected = false }]);
            var direct = service.ChooseVideoQuality(menu, null);
            Assert.True(direct is { SubtitlesDisabled: true, SubtitleStreamIndex: null });
            var restored = service.PlayAsync(ticket.WithChoice(direct), default);
            await third.Started.Task;
            await playing;
            Assert.True(fixture.Backend.Starts.Last() is { Transcode: null, SelectedExternalSubtitle: null, SubtitlesDisabled: true });
            third.End();
            await restored;
        }
        finally { await service.StopAsync(); }
    }

    private static async Task ProxyAsync()
    {
        using var fixture = new Fixture();
        var first = new Handle();
        var second = new Handle();
        Arrange(fixture, first, second);
        var ticket = Video();
        var service = fixture.Service;
        var original = service.PlayAsync(ticket, default);
        try
        {
            await first.Started.Task;
            var choice = service.ChooseVideoQuality(await MenuAsync(fixture), Target);
            var playing = service.PlayAsync(ticket.WithChoice(choice), default);
            await Task.WhenAny(playing, second.Started.Task);
            if (playing.IsCompleted) await playing;
            await original;
            var request = fixture.Backend.Starts.Last() with { HttpHeaders = [new("X-Emby-Token", Marker)] };
            var response = new Func<HttpResponseMessage>(() => Json("segment"));
            using var handler = new Handler(_ => response());
            await using var proxy = new PlaybackHttpTransport(request, handler);
            var player = proxy.Prepare(request);
            Assert.Null(player.Transcode);
            Assert.Equal(0, player.HttpHeaders.Count);
            Assert.True(player.MediaUrl.IsLoopback);
            Assert.DoesNotContain(Marker, string.Join(" ", MpvArgumentBuilder.Build(player, "test")));
            using var local = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var master = await local.GetStringAsync(player.MediaUrl);
            var variant = LocalPath(master);
            var media = await local.GetStringAsync(variant);
            var segment = LocalPath(media);
            Assert.Equal(0, handler.Requests.Count, "优先用准备阶段已验证的清单");
            Assert.Equal("segment", await local.GetStringAsync(segment));
            var sent = handler.Requests.Single();
            Assert.True(sent.HasMarker("X-Emby-Token"));
            Assert.Equal("a.invalid", sent.Url.Host);
            Assert.True(sent.Url.PathAndQuery.EndsWith("/Videos/movie/hls1/0.ts?part=1", StringComparison.Ordinal));
            response = () => new(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new("https://another.invalid/segment") } };
            using var redirect = await local.GetAsync(segment);
            Assert.False(redirect.IsSuccessStatusCode);
            Assert.Equal(2, handler.Requests.Count);
            response = () => Json(Vod);
            using var nested = await local.GetAsync(segment);
            Assert.False(nested.IsSuccessStatusCode);
            second.End();
            await playing;
        }
        finally { await service.StopAsync(); }
    }

    private static Uri LocalPath(string manifest)
    {
        Assert.DoesNotContain("private", manifest);
        Assert.DoesNotContain(Marker, manifest);
        Assert.DoesNotContain(".invalid", manifest);
        var result = new Uri(manifest.Split('\n').Single(line => line.StartsWith("http", StringComparison.Ordinal)));
        Assert.True(result.IsLoopback);
        return result;
    }

    private static void PlaylistBoundaries()
    {
        var api = new Uri("https://fixture.invalid/reverse/emby/");
        var source = new TranscodeStream(Target, new(api, "Videos/movie/master.m3u8"), "one", api, "Videos/movie/");
        TranscodePlaylist Parse(string value, int depth = 0) => TranscodePlaylist.Parse(source, source.Url, Encoding.UTF8.GetBytes(value), Marker, depth);
        foreach (var bad in new[] { "../elsewhere.ts", "//other.invalid/file.ts", "file:///C:/other.ts", "https://other.invalid/0.ts",
            "https://user@fixture.invalid/Videos/movie/0.ts", "/Videos/other/0.ts", "evil%2Ffile.ts", "evil%252ffile.ts",
            "0.ts?trace=" + Marker, "0.ts?trace=%2566" + Marker[1..], "0.ts#fragment", "playlist.m3u8",
            "./stream.mkv", "./metadata", "0.ts?trace=%250a" })
            Assert.Throws<InvalidDataException>(() => Parse("#EXTM3U\n#EXTINF:5,\n" + bad), bad);
        Assert.Throws<InvalidDataException>(() => Parse(Master, 2));
        Assert.Throws<InvalidDataException>(() => Parse(Master + "#EXTINF:4,\npart.ts"));
        Assert.Throws<InvalidDataException>(() => Parse("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nstream.mkv"));
        Assert.Throws<InvalidDataException>(() => Parse("#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"key\"\n#EXTINF:4,\nfile.ts"));
        Assert.Throws<InvalidDataException>(() => Parse("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=100"));
        Assert.Throws<InvalidDataException>(() => Parse("#EXTM3U\n#EXTINF:NaN,\nfile.ts"));
        var parsed = Parse($"#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"{Marker}\",URI=\"audio.m3u8?api_key={Marker}\"\n"
            + $"#EXT-X-STREAM-INF:BANDWIDTH=45,AUDIO=\"{Marker}\"\n/emby/Videos/movie/main.m3u8?token={Marker}&id=123");
        var result = Encoding.UTF8.GetString(parsed.Render((link, manifest) =>
        {
            Assert.True(manifest);
            Assert.True(link.AbsolutePath.StartsWith("/reverse/emby/Videos/movie/", StringComparison.Ordinal));
            Assert.DoesNotContain(Marker, link.AbsoluteUri);
            return "http://127.0.0.1/stream.m3u8";
        }));
        Assert.DoesNotContain(Marker, result);
        Assert.Contains("GROUP-ID=\"g0\"", result);
        Assert.Contains("AUDIO=\"g0\"", result);
    }
}
