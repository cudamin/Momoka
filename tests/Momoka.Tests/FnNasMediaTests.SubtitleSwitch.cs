using System.Net;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class FnNasMediaTests
{
    private static void RegisterSubtitleSwitch()
    {
        foreach (var scenario in new[] { "外挂", "内嵌", "迟到", "拒绝访问", "网络错误", "手动关闭", "换片", "仅强制", "无匹配语言",
            "重复轨", "次字幕", "用户已选", "其他文件", "加载中", "没有候补", "命令拒绝", "起播前失败", "选中后失效", "选中后手动关闭", "仅探测", "重复编号",
            "原生关闭", "原生改选", "候补未确认", "候补被拒", "原轨卸载", "原轨失效无候补", "上个文件快照", "次轨重复身份" })
            Test("飞牛失效字幕：" + scenario, () => VerifySubtitleSwitchAsync(scenario).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
    }

    private static PlaybackTicket SubtitleTicket(Fixture fixture)
    {
        var client = fixture.Session.Client;
        var metadata = JsonNode.Parse("""
            {"files":[{"guid":"file","path":"/media/example.mkv","duration":100}],
             "subtitle_streams":[{"media_guid":"file","index":3,"guid":"inside","codec_name":"subrip","language":"chi"},
                {"media_guid":"file","guid":"gone","format":"srt","is_external":1,"language":"chi"},
                {"media_guid":"file","guid":"replacement","format":"srt","is_external":1,"language":"chi","is_default":1}]}
            """)!.AsObject();
        var source = FnNasMediaAdapter.Sources(metadata, "movie", client.FnNas, client.FnNasConnection).Single();
        var item = new EmbyItem { Id = "movie", Name = "匿名影片", Type = EmbyItemType.Movie, MediaSources = [source] };
        var ticket = new PlaybackTicket { Item = item, Source = source, SubtitleStreamIndex = source.SubtitleStreams.Single(s => s.ProviderId == "gone").Index };
        fixture.Transport.Override = (request, _) => request.RequestUri!.AbsolutePath == "/v/api/v1/play/record"
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":0,"data":null}""") }) : null;
        return ticket;
    }

    private static async Task VerifySubtitleSwitchAsync(string scenario)
    {
        using var fixture = new Fixture();
        fixture.Login();
        var settings = fixture.Settings;
        settings.Playback.ReportProgressToServer = true;
        settings.Playback.SubtitleLanguages = scenario == "无匹配语言" ? ["日语"] : ["中文"];
        settings.Playback.SubtitleFallbackToDefault = false;
        if (scenario == "仅强制") settings.Playback.SubtitleMode = SubtitleMode.ForcedOnly;
        var ticket = SubtitleTicket(fixture);
        var backend = new PlaybackLifecycleTests.Backend();
        var service = new PlaybackService(fixture.Session, settings, () => backend, new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders)));
        var commands = new List<string>();
        var handle = new PlaybackLifecycleTests.Handle
        {
            OnCommand = (args, _) =>
            {
                commands.Add(string.Join(' ', args));
                return Task.FromResult(scenario != "命令拒绝" && !(scenario == "候补被拒" && args[^1] == "7"));
            }
        };
        handle.Publish(0);
        backend.Next = async (request, token) =>
        {
            if (scenario == "起播前失败")
            {
                using var upstream = new Transport { Override = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) };
                await using var proxy = new PlaybackHttpTransport(request, upstream);
                using var local = new HttpClient(new SocketsHttpHandler { UseProxy = false });
                using var response = await local.GetAsync(proxy.Prepare(request).SelectedExternalSubtitle!, token);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                handle.CurrentTracks = [new(4, "sub", null, null, false, false) { FfmpegIndex = 3 }];
            }
            return handle;
        };
        var playing = service.PlayAsync(ticket, default);
        await handle.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            var request = backend.Starts.Single();
            var status = scenario switch
            {
                "拒绝访问" => HttpStatusCode.Forbidden,
                "网络错误" => HttpStatusCode.ServiceUnavailable,
                "内嵌" => HttpStatusCode.Gone,
                "迟到" => HttpStatusCode.UnsupportedMediaType,
                _ => HttpStatusCode.NotFound
            };
            using var upstream = new Transport { Override = (_, _) => Task.FromResult(new HttpResponseMessage(status)) };
            await using var proxy = new PlaybackHttpTransport(request, upstream);
            var native = proxy.Prepare(request);
            using var local = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var replacement = request.ExternalSubtitles.Single(uri => uri.AbsolutePath.EndsWith("/replacement", StringComparison.Ordinal));
            var candidate = new MpvTrack(7, "sub", null, null, false, false) { External = true, ExternalFilename = replacement.AbsoluteUri };
            var inside = new MpvTrack(4, "sub", null, null, false, false) { FfmpegIndex = 3 };
            MpvTrack[] tracks = scenario switch
            {
                "内嵌" => [inside],
                "没有候补" => [new(1, "sub", null, null, false, false) { External = true, ExternalFilename = "file:///C:/anonymous.srt" }],
                "重复轨" => [candidate, candidate with { Id = 8 }],
                "重复编号" => [candidate, inside with { Id = 7 }],
                "次字幕" => [candidate with { Selected = true, MainSelection = 1 }],
                "次轨重复身份" => [candidate, candidate with { Id = 8, Selected = true, MainSelection = 1 }],
                "用户已选" => [candidate, inside with { Selected = true, MainSelection = 0 }],
                _ => [inside, candidate]
            };
            if (scenario is "选中后失效" or "选中后手动关闭" or "原生关闭" or "原生改选" or "候补未确认" or "候补被拒" or "原轨卸载" or "原轨失效无候补")
            {
                var first = candidate with { Id = 12, ExternalFilename = request.SelectedExternalSubtitle!.AbsoluteUri };
                handle.PublishTracks([first, candidate]);
                Assert.Equal("set sid 12", commands.Single());
                commands.Clear();
                tracks = [first with { Selected = true, MainSelection = 0 }, candidate];
            }
            if (scenario == "上个文件快照") handle.Status = new PlayerStatus();
            if (scenario != "迟到") handle.PublishTracks(tracks);
            if (scenario == "上个文件快照") handle.Publish(0);
            if (scenario == "原生关闭") handle.PublishTracks(tracks = [tracks[0] with { Selected = false, MainSelection = null }, candidate]);
            if (scenario == "原生改选") handle.PublishTracks(tracks = [inside with { Selected = true, MainSelection = 0 }, candidate]);
            if (scenario == "原轨卸载") handle.PublishTracks(tracks = [candidate]);
            if (scenario == "原轨失效无候补") handle.PublishTracks(tracks = [tracks[0]]);
            if (scenario is "手动关闭" or "选中后手动关闭")
            {
                await service.SelectTrackAsync(false, null);
                handle.PublishTracks(tracks = [candidate]);
            }
            if (scenario == "换片") handle.FileGeneration++;
            if (scenario is not ("加载中" or "起播前失败"))
            {
                using var get = new HttpRequestMessage(scenario == "仅探测" ? HttpMethod.Head : HttpMethod.Get,
                    scenario == "其他文件" ? native.MediaUrl : native.SelectedExternalSubtitle!);
                using var response = await local.SendAsync(get);
                Assert.Equal(status, response.StatusCode);
                Assert.Equal(1, upstream.Paths.Count);
            }
            if (scenario == "迟到") handle.PublishTracks(tracks);
            if (scenario == "上个文件快照") tracks = [];
            var useInside = scenario is "内嵌" or "起播前失败";
            var switched = useInside || scenario is "外挂" or "迟到" or "命令拒绝" or "选中后失效" or "候补未确认" or "候补被拒" or "原轨卸载";
            if (switched) Assert.Equal(useInside ? "set sid 4" : "set sid 7", commands.Single());
            if (scenario == "加载中") handle.PublishTracks([candidate with { Id = 12, ExternalFilename = request.SelectedExternalSubtitle!.AbsoluteUri }]);
            handle.PublishTracks(tracks);
            if (scenario == "加载中") Assert.Equal("set sid 12", commands.Single());
            else if (scenario is "手动关闭" or "选中后手动关闭") Assert.Equal("set sid no", commands.Single());
            else Assert.Equal(switched ? 1 : 0, commands.Count);
            if (switched && scenario is not ("命令拒绝" or "候补未确认" or "候补被拒"))
                handle.PublishTracks([(useInside ? inside : candidate) with { Selected = true, MainSelection = 0 }]);
        }
        finally
        {
            handle.End(12);
            await playing;
        }
        var reports = fixture.Transport.Bodies.Where(body => body.ContainsKey("subtitle_guid")).ToArray();
        Assert.Equal(2, reports.Length);
        Assert.Equal("_no_display_", reports[0]["subtitle_guid"]!.GetValue<string>());
        var expected = scenario switch
        {
            "外挂" or "迟到" or "选中后失效" or "原轨卸载" => "replacement",
            "内嵌" or "用户已选" or "起播前失败" or "原生改选" => "inside",
            _ => "_no_display_"
        };
        Assert.Equal(expected, reports[^1]["subtitle_guid"]!.GetValue<string>());
    }
}
