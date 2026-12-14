using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HdrSourceTests
{
    internal static void Register()
    {
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
        {
            Test($"HDR 起播预判：{kind} 按所选版本的主视频流区分 10 位 SDR、HDR10、HLG 与杜比视界", () =>
            {
                var (item, connection) = Movie(kind);
                var settings = new AppSettings();
                settings.Video.HdrMode = "passthrough";
                settings.Video.IccProfileAuto = true;
                settings.Video.TemporaryWindowsHdr = true;
                var planner = new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders));
                var screen = new HdrDisplay("A", 1, true, true, true, 850, 180);
                Assert.Equal("1", item.DefaultMediaSource!.Id);

                foreach (var (id, label) in new[] { ("1", ""), ("2", "HDR"), ("3", "HDR"), ("4", "DV") })
                {
                    var source = item.MediaSources.Single(version => version.Id == id);
                    Assert.Equal(label, source.PrimaryVideoStream!.DynamicRangeLabel, id);
                    var ticket = new PlaybackTicket { Item = item, Source = source };
                    foreach (var enabled in new[] { true, false })
                    {
                        var request = planner.Plan(ticket, connection, display: screen with { Enabled = enabled });
                        Assert.Equal(id, request.MediaSourceId);
                        // 即使已授权，标签也只作预判。系统关闭时先用安全目标，等待当前文件解码。
                        var pq = enabled && id != "1";
                        string Option(string key) => request.PlayerOptions.Last(pair => pair.Key == key).Value;
                        var context = $"{kind} 版本 {id}，Windows HDR={enabled}";
                        Assert.Equal(pq ? "pq" : "bt.1886", Option("target-trc"), context);
                        Assert.Equal(pq ? "bt.2020" : "bt.709", Option("target-prim"), context);
                        Assert.Equal(pq ? "yes" : "no", Option("target-colorspace-hint"), context);
                        Assert.Equal(pq ? "850" : "auto", Option("target-peak"), context);
                        Assert.Equal(id == "1" ? "yes" : "no", Option("icc-profile-auto"), context);
                    }
                }
            });
        }
    }

    // 只替换 HTTP 应答，仍从四家的详情入口读取各自原始字段。默认版文件名故意与视频流相反。
    internal static (EmbyItem Item, EmbyConnection Connection) Movie(MediaServerKind kind = MediaServerKind.Emby)
    {
        var apiBase = kind switch
        {
            MediaServerKind.Emby => "https://fixture.invalid/emby/",
            MediaServerKind.FnNas => "https://fixture.invalid/v/",
            _ => "https://fixture.invalid/"
        };
        var connection = new EmbyConnection(new Uri(apiBase), "offline", "user", "user", "fixture",
            new DeviceIdentity("Momoka", "fixture", "device", "1"))
        { ServerKind = kind };
        var replies = new StubTransport();
        if (kind == MediaServerKind.FnNas)
        {
            replies.Answer("/tag/genres", """{"code":0,"data":[]}""")
                .Answer("/item/movie", """{"code":0,"data":{"guid":"movie","title":"Fixture","type":"Movie"}}""")
                .Answer("/play/info", """{"code":0,"data":{}}""")
                .Answer("/stream/list/movie", """
                    {"code":0,"data":{"files":[{"guid":"1","path":"/media/HDR10.mkv"},{"guid":"2","path":"/media/b.mkv"},
                        {"guid":"3","path":"/media/c.mkv"},{"guid":"4","path":"/media/d.mkv"}],"video_streams":[
                        {"media_guid":"1","guid":"v1","bit_depth":10,"color_range_type":"SDR"},
                        {"media_guid":"2","guid":"v2","color_range_type":["HDR10"]},
                        {"media_guid":"3","guid":"v3","color_range_type":"HLG"},
                        {"media_guid":"4","guid":"v4","dv_profile":5}]}}
                    """);
        }
        else if (kind == MediaServerKind.Plex)
        {
            replies.Answer("/library/metadata/movie", """
                {"MediaContainer":{"Metadata":[{"ratingKey":"movie","type":"movie","title":"Fixture","Media":[
                    {"Part":[{"id":"1","key":"/library/parts/1/file.mkv","file":"/media/HDR10.mkv",
                        "Stream":[{"id":1,"streamType":1,"bitDepth":10,"videoRange":"SDR"}]}]},
                    {"Part":[{"id":"2","key":"/library/parts/2/file.mkv","Stream":[{"id":2,"streamType":1,"videoDynamicRangeType":"HDR10"}]}]},
                    {"Part":[{"id":"3","key":"/library/parts/3/file.mkv","Stream":[{"id":3,"streamType":1,"videoRange":"HLG"}]}]},
                    {"Part":[{"id":"4","key":"/library/parts/4/file.mkv","Stream":[{"id":4,"streamType":1,"DOVIPresent":"1"}]}]}
                ]}]}}
                """);
        }
        else
        {
            var detail = kind == MediaServerKind.Emby ? "ExtendedVideoType" : "VideoRangeType";
            replies.Answer("/Items/movie", $$"""
                {"Id":"movie","Name":"Fixture","Type":"Movie","MediaSources":[
                    {"Id":"1","Path":"/media/HDR10.mkv","MediaStreams":[{"Type":"Video","BitDepth":10,"VideoRange":"SDR"}]},
                    {"Id":"2","MediaStreams":[{"Type":"Video","{{detail}}":"HDR10"}]},
                    {"Id":"3","MediaStreams":[{"Type":"Video","{{detail}}":"{{(kind == MediaServerKind.Emby ? "HyperLogGamma" : "HLG")}}"}]},
                    {"Id":"4","MediaStreams":[{"Type":"Video","{{detail}}":"{{(kind == MediaServerKind.Emby ? "DolbyVision" : "DOVI")}}"}]}
                ]}
                """);
        }
        using var http = new EmbyHttp(replies);
        var client = new EmbyClient(http, connection);
        return (client.GetItemAsync("movie", default, fields: "MediaSources").GetAwaiter().GetResult(), connection);
    }
}
