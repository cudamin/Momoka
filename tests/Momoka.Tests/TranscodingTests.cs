using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Media;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Plex;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class TranscodingTests
{
    private const string Marker = "fixture-header-912ab";
    private const string Allowed = """{"PlaySessionId":"session-b","MediaSources":[{"Id":"first","SupportsTranscoding":true,"TranscodingUrl":"https://another.invalid/other?api_key=private"}]}""";
    private const string Master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=4000000\nmain.m3u8?api_key=private&AudioStreamIndex=2\n";
    private const string Vod = "#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXTINF:6,private\nhls1/0.ts?X-Plex-Token=private&part=1\n#EXT-X-ENDLIST\n";
    private static readonly VideoQuality Target = new(720, 4_000_000);

    public static void Register()
    {
        Case("转码：Emby 和 Jellyfin 绑定版本、会话、权限、音轨和总码率", EmbyAndJellyfinAsync);
        Case("转码：Plex 按原 Media 序号、kbps 与单独的会话请求和关闭", PlexAsync);
        Case("转码：Plex 保留文件轨序和服务器流编号，转码分片限定在当前会话", PlexTracksAsync);
        Case("转码：飞牛按服务端档位和轨道 GUID 播放、记录、退出，支持两种清单前缀", FnNasAsync);
        Case("转码：明确无权限、无视频、媒体源不支持、飞牛音乐均不发请求", UnsupportedAsync);
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            Case($"转码：{kind} 恢复会话后从原画选档、读取分片和停止，关闭进度上报仍释放资源", () => ServerPlaybackAsync(kind));
        RegisterPlayback();
    }

    private static PlaybackTicket Video()
    {
        var ticket = PlaybackLifecycleTests.Ticket("movie");
        ticket.Source.MediaStreams =
        [
            new() { Type = "Video", Index = 0, Width = 1920, Height = 1080, BitRate = 8_000_000, ProviderId = "v1" },
            new() { Type = "Audio", Index = 1, IsDefault = true, ProviderId = "a1" },
            new() { Type = "Audio", Index = 2, ProviderId = "a2" },
            new() { Type = "Subtitle", Index = 3, Codec = "srt", ProviderId = "s3" }
        ];
        return ticket with { AudioStreamIndex = 2, SubtitleStreamIndex = 3 };
    }

    private static void Case(string name, Func<Task> run) => Test(name,
        () => run().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult());

    private static EmbyConnection Connection(MediaServerKind kind) =>
        new(new Uri("https://fixture.invalid/mount/" + (kind == MediaServerKind.FnNas ? "v/" : "")),
            Marker, "user", "fixture", "fixture", DeviceIdentity.Create("fixture", "1"))
        { ServerKind = kind };

    private static async Task EmbyAndJellyfinAsync()
    {
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
        {
            var ticket = Video();
            var reply = Allowed;
            using var handler = new Handler(_ => Json(reply));
            using var http = new EmbyHttp(handler);
            var client = new EmbyClient(http, Connection(kind));
            var options = await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default);
            Assert.True(options.Contains(Target));
            Assert.True(options.All(q => q.Height <= 1080 && q.Bitrate < 8_000_000));
            Assert.Equal("720p · 4 Mbps", Target.Label);
            var probe = handler.Requests.Single();
            Assert.Equal(HttpMethod.Post, probe.Method);
            Assert.Equal("/mount/Items/movie/PlaybackInfo", probe.Url.AbsolutePath);
            Assert.False(probe.Body["IsPlayback"]!.GetValue<bool>());
            Assert.False(probe.Body["AutoOpenLiveStream"]!.GetValue<bool>());
            var input = new TranscodeInput("movie", "first", Target, 2, 3, null, null);
            var stream = await client.OpenTranscodeAsync(input, default);
            var open = handler.Requests.Last();
            Assert.True(open.Body["IsPlayback"]!.GetValue<bool>());
            Assert.False(open.Body["EnableDirectPlay"]!.GetValue<bool>());
            Assert.False(open.Body["EnableDirectStream"]!.GetValue<bool>());
            Assert.Equal(4_000_000, open.Body["MaxStreamingBitrate"]!.GetValue<int>());
            Assert.Equal("first", open.Body["MediaSourceId"]!.ToString());
            Assert.Equal("/mount/Videos/movie/master.m3u8", stream.Url.AbsolutePath);
            Assert.Equal("fixture.invalid", stream.Url.Host);
            foreach (var key in new[] { "PlaySessionId=session-b", "MediaSourceId=first", "AudioStreamIndex=2", "SubtitleStreamIndex=3",
                "SubtitleMethod=Encode", "VideoBitrate=3808000", "AudioBitrate=192000", "MaxHeight=720", "AllowVideoStreamCopy=false" })
                Assert.Contains(key, stream.Url.Query);
            Assert.DoesNotContain(Marker, stream.Url.AbsoluteUri);
            Assert.DoesNotContain("private", stream.Url.AbsoluteUri);
            await client.CloseTranscodeAsync(stream, default);
            var stop = handler.Requests.Last();
            Assert.Equal(HttpMethod.Delete, stop.Method);
            Assert.Equal("/mount/Videos/ActiveEncodings", stop.Url.AbsolutePath);
            Assert.Contains("PlaySessionId=session-b", stop.Url.Query);
            Assert.True(handler.Requests.All(r => r.HasMarker(kind == MediaServerKind.Emby ? "X-Emby-Token" : "Authorization")));
            reply = Allowed.Replace("true", "false");
            Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
            Assert.Throws<VideoTranscodingUnavailableException>(() => client.OpenTranscodeAsync(input, default).GetAwaiter().GetResult());
            foreach (var denied in new[] { """{"ErrorCode":"NoCompatibleStream","MediaSources":[]}""",
                Allowed.Replace("\"PlaySessionId\"", "\"ErrorCode\":\"NotAllowed\",\"PlaySessionId\"") })
            {
                reply = denied;
                Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
                Assert.Throws<VideoTranscodingUnavailableException>(() => client.OpenTranscodeAsync(input, default).GetAwaiter().GetResult());
            }
            foreach (var denied in new[] { "{}", Allowed.Replace("first", "other"), Allowed.Replace("true", "null"),
                """{"ErrorCode":"RateLimitExceeded"}""" })
            {
                reply = denied;
                Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
                Assert.Throws<InvalidDataException>(() => client.OpenTranscodeAsync(input, default).GetAwaiter().GetResult());
            }
        }
    }

    private static async Task UnsupportedAsync()
    {
        Assert.True(VideoQuality.ForSource(null, 640, null).All(q => q.Width <= 640));
        Assert.Equal(0, VideoQuality.ForSource(1080, 1920, 399_999).Count);
        Assert.True(VideoQuality.ForSource(800, 1920, 8_000_000).Contains(new VideoQuality(1080, 6_000_000)));
        using var handler = new Handler(_ => throw new AssertionException("不应访问服务器"));
        using var http = new EmbyHttp(handler);
        var video = Video();
        foreach (var kind in Enum.GetValues<MediaServerKind>())
        {
            var connection = Connection(kind);
            var blocked = new EmbyClient(http, connection with { CanTranscodeVideo = false });
            Assert.Equal(0, (await blocked.GetVideoQualitiesAsync(video.Item, video.Source, default)).Count);
            var client = new EmbyClient(http, connection);
            var empty = PlaybackLifecycleTests.Ticket();
            Assert.Equal(0, (await client.GetVideoQualitiesAsync(empty.Item, empty.Source, default)).Count);
            video.Source.SupportsTranscoding = false;
            Assert.Equal(0, (await client.GetVideoQualitiesAsync(video.Item, video.Source, default)).Count);
            video.Source.SupportsTranscoding = null;
            if (kind == MediaServerKind.FnMusic) Assert.False(client.CanTranscode(video.Item, video.Source));
        }
        Assert.Equal(0, handler.Requests.Count);
    }

    private static async Task PlexAsync()
    {
        var server = "\"transcoderVideo\":true";
        using var handler = new Handler(_ => Json("{\"MediaContainer\":{" + server + "}}"));
        using var http = new EmbyHttp(handler);
        var connection = Connection(MediaServerKind.Plex);
        var client = new EmbyClient(http, connection);
        var ticket = Video();
        Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
        ticket.Source.PlexMediaIndex = 2;
        Assert.True((await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Contains(Target));
        var stream = await client.OpenTranscodeAsync(new("10", "first", Target, 20, null, 2, null), default);
        Assert.Equal("/mount/video/:/transcode/universal/start.m3u8", stream.Url.AbsolutePath);
        Assert.DoesNotContain(Marker, stream.Url.AbsoluteUri);
        foreach (var key in new[] { "path=/library/metadata/10", "mediaIndex=2", "partIndex=0", "directPlay=0", "directStream=0",
            "maxVideoBitrate=4000", "videoResolution=1280x720", "audioStreamID=20", "skipSubtitles=1", "session=" + stream.SessionId })
            Assert.Contains(key, Uri.UnescapeDataString(stream.Url.Query));
        await client.CloseTranscodeAsync(stream, default);
        Assert.Contains("/mount/video/:/transcode/universal/stop?session=" + stream.SessionId, handler.Requests.Last().Url.PathAndQuery);
        Assert.True(handler.Requests.All(r => r.HasMarker("X-Plex-Token")));
        foreach (var capability in new[] { "", "\"transcoderVideo\":false", "\"transcoderVideoQualities\":\"1,2\",\"transcoderVideoRemuxOnly\":1" })
        {
            server = capability;
            Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
        }
    }

    private static async Task PlexTracksAsync()
    {
        using var handler = new Handler(_ => throw new AssertionException("不应访问服务器"));
        using var http = new PlexHttp(handler);
        var connection = new PlexConnection(new Uri("https://fixture.invalid/mount/"), Marker);
        var metadata = JsonNode.Parse("""
            {"Media":[{}, {"Part":[{"id":"55","key":"/library/parts/55/file.mkv","Stream":[
              {"id":21,"index":0,"streamType":1,"width":1920,"height":1080},
              {"id":72,"index":1,"streamType":2}, {"id":32,"index":2,"streamType":2},
              {"id":81,"index":3,"streamType":3,"codec":"srt"}]}]}]}
            """)!.AsObject();
        var source = PlexMediaAdapter.Sources(metadata, "10", new PlexClient(http), connection).Single();
        Assert.Equal(1, source.PlexMediaIndex);
        var tracks = new PlaybackTrackState(source, new() { Title = "fixture", MediaUrl = source.DirectStreamUrl! });
        tracks.Observe([new(2, "audio", null, null, false, true) { FfmpegIndex = 2 },
            new(1, "sub", null, null, false, true) { FfmpegIndex = 3, MainSelection = 0 }]);
        var (audio, sub) = tracks.Selection;
        Assert.Equal(32, audio);
        Assert.Equal(81, sub);
        Assert.Equal(2, MpvTrackMap.Build(source).AudioId(audio));
        using var emby = new EmbyHttp(new Handler(_ => throw new AssertionException("不应访问服务器")));
        var client = new EmbyClient(emby, Connection(MediaServerKind.Plex));
        var stream = await client.OpenTranscodeAsync(new("10", "55", Target, audio, sub, source.PlexMediaIndex, null), default);
        Assert.Contains("audioStreamID=32", stream.Url.Query);
        Assert.Contains("subtitleStreamID=81", stream.Url.Query);
        Assert.Contains("mediaIndex=1", stream.Url.Query);
        var variant = ParseVariant(stream, $"session/{stream.SessionId}/base/index.m3u8");
        Assert.True(variant.AbsolutePath.EndsWith("/base/index.m3u8", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ParseVariant(stream, "session/other/base/index.m3u8"));
        Assert.Throws<InvalidDataException>(() => ParseVariant(stream, "stop?session=other"));
    }

    private static Uri ParseVariant(TranscodeStream stream, string path) => TranscodePlaylist.Parse(stream, stream.Url,
        Encoding.UTF8.GetBytes("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=4000000\n" + path), Marker, 0).FirstVariant!;

    private static async Task FnNasAsync()
    {
        var link = "";
        var qualities = """[{"resolution":"720","bitrate":4000000},{"resolution":"4k","bitrate":20000000},{"resolution":"720","bitrate":4000000},{"resolution":"auto","bitrate":0}]""";
        using var handler = new Handler(request => Json("{\"code\":0,\"data\":" + (request.Url.Segments.Last() switch
        {
            "quality" => qualities,
            "play" => "{\"play_link\":\"" + link + "\"}",
            "p" or "record" => "null",
            _ => throw new AssertionException("未知飞牛路径")
        }) + "}"));
        using var http = new EmbyHttp(handler);
        var client = new EmbyClient(http, Connection(MediaServerKind.FnNas));
        var ticket = Video();
        var options = await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default);
        Assert.Equal(2, options.Count);
        Assert.Equal(2160, options[0].Height);
        Assert.Equal("first", handler.Requests.Single().Body["media_guid"]!.ToString());
        var selection = new FnNasPlaybackSelection("v1", new Dictionary<int, string> { [2] = "a2" },
            new Dictionary<int, string> { [3] = "s3" }, TimeSpan.TicksPerSecond * 100);
        var input = new TranscodeInput("movie", "first", options[1], 2, 3, null, selection);
        foreach (var path in new[] { "/v/api/v1/play/preset/session/index.m3u8", "/v/media/session/preset.m3u8" })
        {
            link = path + "?token=" + Marker;
            var stream = await client.OpenTranscodeAsync(input, default);
            var body = handler.Requests.Last().Body;
            Assert.Equal("/mount" + path, stream.Url.PathAndQuery);
            Assert.Equal(path, stream.PlayLink);
            Assert.Equal("main.m3u8", ParseVariant(stream, "main.m3u8").Segments.Last());
            Assert.Throws<InvalidDataException>(() => ParseVariant(stream, "../other/part.m3u8"));
            Assert.Equal("a2", body["audio_guid"]!.ToString());
            Assert.Equal("v1", body["video_guid"]!.ToString());
            Assert.Equal("s3", body["subtitle_guid"]!.ToString());
            Assert.Equal("720", body["resolution"]!.ToString());
            Assert.Equal(4_000_000, body["bitrate"]!.GetValue<int>());
            await client.ReportPlaybackProgressAsync(new PlaybackReport
            {
                ItemId = "movie",
                MediaSourceId = "first",
                PlaySessionId = stream.SessionId,
                PlayMethod = "Transcode",
                FnNasSelection = selection with { PlayLink = stream.PlayLink, Resolution = "720", Bitrate = 4_000_000 }
            }, default);
            Assert.Equal(path, handler.Requests.Last().Body["play_link"]!.ToString());
            await client.CloseTranscodeAsync(stream, default);
            var stop = handler.Requests.Last();
            Assert.Equal("/mount/v/api/v1/media/p", stop.Url.AbsolutePath);
            Assert.Equal("media.quit", stop.Body["req"]!.ToString());
            Assert.Equal(path, stop.Body["playLink"]!.ToString());
        }
        Assert.True(handler.Requests.All(r => r.HasMarker("Authorization")));
        link = "https://other.invalid/v/media/a.m3u8";
        Assert.Throws<InvalidDataException>(() => client.OpenTranscodeAsync(input, default).GetAwaiter().GetResult());
        qualities = """[{"resolution":"720pp","bitrate":4000000},{"resolution":"720","bitrate":0}]""";
        Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
        qualities = "[]";
        Assert.Equal(0, (await client.GetVideoQualitiesAsync(ticket.Item, ticket.Source, default)).Count);
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK)
    { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private sealed record Sent(Uri Url, HttpMethod Method, JsonObject Body, string[] Credentials)
    {
        public bool HasMarker(string name) => Credentials.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Handler(Func<Sent, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Assert.DoesNotContain(Marker, uri.AbsoluteUri);
            var body = request.Content is null ? new JsonObject() : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
            var sent = new Sent(uri, request.Method, body, request.Headers.Where(h => h.Value.Any(v => v.Contains(Marker, StringComparison.Ordinal)))
                .Select(h => h.Key).ToArray());
            Requests.Add(sent);
            return reply(sent);
        }
    }
}
