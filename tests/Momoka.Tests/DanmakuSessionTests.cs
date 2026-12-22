using System.Collections;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuSessionTests
{
    private const string OfficialSearchJson =
        """{"success":true,"errorCode":0,"animes":[{"animeId":23,"animeTitle":"测试作品","episodes":[{"episodeId":230001,"episodeTitle":"第1话"},{"episodeId":230002,"episodeTitle":"第2话"}]}]}""";
    private const string CustomSearchJson =
        """{"success":true,"errorCode":0,"animes":[{"animeId":33,"animeTitle":"测试作品","episodes":[{"episodeId":330001,"episodeTitle":"第1话"},{"episodeId":330002,"episodeTitle":"第2话"}]}]}""";
    private const string TmdbSearchJson =
        """{"success":true,"errorCode":0,"animes":[{"animeId":29,"animeTitle":"TMDB 作品","episodes":[{"episodeId":290001,"episodeTitle":"第1话"}]}]}""";
    private const string AnimeMetaJson =
        """{"success":true,"errorCode":0,"animes":[{"animeId":23,"startDate":"2024-04-07"},{"animeId":33,"startDate":"2024-04-07"},{"animeId":29,"startDate":"2024-04-07"}]}""";
    private const string MatchJson =
        """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"第1话"}]}""";

    internal static void Register()
    {
        RegisterAdapterTests();
        RegisterSpineTests();
        RegisterMatchRecoveryTests();
        RegisterSendTests();
    }

    private static void RegisterAdapterTests()
    {
        Test("弹幕会话：线协议适配器把强类型选项与分片翻译为既有脚本消息且中文不转义", () =>
        {
            var settings = new DanmakuSettings { FontSize = 42, Opacity = 70 };
            settings.Normalize();
            var options = DanmakuRenderOptions.From(settings, 0.5, preserveVideoSync: true,
                windowFormBig: true, monitorHeight: 2160, windowRevision: 7);
            var begin = MpvDanmakuWire.Translate(new DanmakuCommand.Begin(3, 9, options));
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Begin, "3", "9",
                MpvDanmaku.RenderOptions(settings, 0.5, true, true, 2160, 7)], begin, "Begin");
            using var json = JsonDocument.Parse(begin[5]);
            Assert.Equal(42d, json.RootElement.GetProperty("fontSize").GetDouble());
            Assert.Equal(0.5, json.RootElement.GetProperty("delay").GetDouble());
            Assert.True(json.RootElement.GetProperty("windowFormBig").GetBoolean());
            Assert.Equal(2160, json.RootElement.GetProperty("monitorHeight").GetInt32());
            Assert.Equal(7L, json.RootElement.GetProperty("windowRevision").GetInt64());
            Assert.True(json.RootElement.GetProperty("preserveVideoSync").GetBoolean());

            var comments = new List<DanmakuComment>
            {
                new(1.5, 1, 16777215, "中文弹幕"),
                new(2, 5, 16711680, "顶部")
            };
            var chunk = MpvDanmakuWire.Translate(new DanmakuCommand.Chunk(3, 9, comments));
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Chunk, "3", "9",
                MpvDanmaku.CommentChunk(comments)], chunk, "Chunk");
            Assert.Contains("中文弹幕", chunk[5]);
            Assert.DoesNotContain("\\u4E2D", chunk[5]);
        });

        Test("弹幕会话：线协议适配器翻译清理、探活、窗口形态、可见性、面板与输入指令", () =>
        {
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Ping],
                MpvDanmakuWire.Translate(new DanmakuCommand.Ping()), "Ping");
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Clear, "4", "11"],
                MpvDanmakuWire.Translate(new DanmakuCommand.Clear(4, 11)), "Clear");
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Commit, "4", "11"],
                MpvDanmakuWire.Translate(new DanmakuCommand.Commit(4, 11)), "Commit");
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.WindowForm, "yes", "2160", "7"],
                MpvDanmakuWire.Translate(new DanmakuCommand.WindowForm(true, 2160, 7)), "WindowForm");
            Same(["script-message", MpvDanmaku.Visibility, "no"],
                MpvDanmakuWire.Translate(new DanmakuCommand.Visibility(false)), "Visibility");
            Same(["script-message", MpvDanmaku.Shown, "yes"],
                MpvDanmakuWire.Translate(new DanmakuCommand.Shown(true)), "Shown");
            var panel = SamplePanelState();
            Same(["script-message", MpvDanmaku.PanelState, MpvDanmaku.SerializePanelState(panel)],
                MpvDanmakuWire.Translate(new DanmakuCommand.PanelState(3, 2, panel)), "PanelState");
            Same(["script-message", MpvDanmaku.InputState,
                    """{"visible":true,"canSend":true,"busy":false,"context":"0123456789abcdef0123456789abcdef","preserveDraft":true}"""],
                MpvDanmakuWire.Translate(new DanmakuCommand.InputState(true, true, false,
                    "0123456789abcdef0123456789abcdef", true)), "InputState");
            Same(["script-message", MpvDanmaku.InputResult,
                    """{"context":"0123456789abcdef0123456789abcdef","requestId":"req-1","success":false,"message":"结果未确认，可能已经送达"}"""],
                MpvDanmakuWire.Translate(new DanmakuCommand.InputResult(
                    "0123456789abcdef0123456789abcdef", "req-1", false, "结果未确认，可能已经送达")), "InputResult");
            Same(["show-text", "弹幕延迟：+0.5 秒", "1200"],
                MpvDanmakuWire.Translate(new DanmakuCommand.ShowText("弹幕延迟：+0.5 秒", 1200)), "ShowText");
            Same(["show-text", "独占提示", "2500"],
                MpvDanmakuWire.Translate(new DanmakuCommand.ShowText("独占提示", 2500,
                    new DanmakuFileTarget(8, 3))), "GuardedShowText");
        });

        Test("弹幕会话：线协议适配器经命令接收器派发，面板和守卫 OSD 走当前文件代次", () =>
        {
            var receiver = new RecordingReceiver();
            var wire = new MpvDanmakuWire(receiver);
            var panelState = SamplePanelState();
            var panel = new DanmakuCommand.PanelState(11, 4, panelState);
            Assert.True(wire.DispatchAsync(panel).GetAwaiter().GetResult());
            Assert.Equal(1, receiver.Guarded.Count);
            Assert.Equal(11L, receiver.Guarded[0].Generation);
            Assert.Equal(4L, receiver.Guarded[0].FileGeneration);
            Same(["script-message", MpvDanmaku.PanelState, MpvDanmaku.SerializePanelState(panelState)],
                receiver.Guarded[0].Arguments);

            var guardedText = new DanmakuCommand.ShowText("提示", 2500, new DanmakuFileTarget(7, null));
            Assert.True(wire.DispatchAsync(guardedText).GetAwaiter().GetResult());
            Assert.Equal(2, receiver.Guarded.Count);
            Assert.Null(receiver.Guarded[1].FileGeneration);
            Same(["show-text", "提示", "2500"], receiver.Guarded[1].Arguments);

            Assert.True(wire.DispatchAsync(new DanmakuCommand.Ping()).GetAwaiter().GetResult());
            Assert.Equal(1, receiver.Plain.Count);
            Same(["script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Ping], receiver.Plain[0]);

            receiver.Result = false;
            Assert.False(wire.DispatchAsync(new DanmakuCommand.Clear(1, 2)).GetAwaiter().GetResult());
            Assert.Equal(2, receiver.Plain.Count);
            Assert.Throws<ArgumentOutOfRangeException>(() => MpvDanmakuWire.Translate(new UnknownCommand()));
        });
    }

    private static void RegisterSpineTests()
    {
        Test("弹幕会话：重置推进传输与连接代次，同窗换片保留上一序号，新后端清零上一序号", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                Assert.Equal(0L, f.Session.Serial);
                Assert.Equal(0L, f.Session.PreviousSerial);
                Assert.Equal(1L, f.Session.Transfer);
                Assert.Equal(1, f.Host.Count<DanmakuCommand.Ping>());
                f.Session.OnScriptReady(1);
                Assert.Equal(1L, f.Session.Serial);
                Assert.Equal(1L, f.Session.PreviousSerial);
                var version = f.Session.ConnectionVersion;

                f.Host.Playback = f.Host.Playback with { ActiveFileGeneration = 1 };
                f.Session.Reset(Episode(id: "ep-2"));
                Assert.Equal(1L, f.Session.PreviousSerial, "同窗换片保留上一文件序号");
                Assert.Equal(0L, f.Session.Serial);
                Assert.Equal(version + 1, f.Session.ConnectionVersion);
                Assert.Equal(2L, f.Session.Transfer);
                var commands = f.Host.Commands.Count;
                f.Session.OnScriptReady(1);
                Assert.Equal(0L, f.Session.Serial, "旧文件的迟到握手丢弃");
                Assert.Equal(commands, f.Host.Commands.Count);
                f.Session.OnScriptReady(2);
                Assert.Equal(2L, f.Session.Serial);
                Assert.Equal(2L, f.Session.PreviousSerial);

                f.Host.Playback = f.Host.Playback with { ActiveFileGeneration = 0 };
                f.Session.Reset(Episode(id: "ep-3"));
                Assert.Equal(0L, f.Session.PreviousSerial, "新播放器后端不保留上一序号");
                Assert.Equal(0L, f.Session.Serial);
                f.Session.OnScriptReady(1);
                Assert.Equal(1L, f.Session.Serial, "新后端可从序号 1 重新握手");
            });
        });

        Test("弹幕会话：同序号重复握手只刷新可见性，未就绪序号丢弃，新序号重推整库", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                Assert.True(f.Session.Fetched);
                Assert.Equal(1, f.Host.Count<DanmakuCommand.Begin>());

                var before = f.Host.Commands.Count;
                f.Session.OnScriptReady(1);
                Assert.Equal(before + 3, f.Host.Commands.Count);
                Assert.True(f.Host.Commands.Skip(before)
                    .All(command => command is DanmakuCommand.Visibility or DanmakuCommand.Shown or DanmakuCommand.InputState));
                var handshakeState = f.Host.Commands.Skip(before).OfType<DanmakuCommand.InputState>().Single();
                Assert.Equal(f.Session.InputContext, handshakeState.Context);
                Assert.Equal(1, f.Host.Count<DanmakuCommand.Begin>(), "重复握手不重推整库");

                f.Session.OnScriptReady(0);
                f.Session.OnScriptReady(-3);
                Assert.Equal(1L, f.Session.Serial);
                Assert.Equal(before + 3, f.Host.Commands.Count);

                var repushed = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Serial == 2);
                f.Session.OnScriptReady(2);
                Assert.Equal(2L, f.Session.Serial);
                var pushedBegin = repushed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(2L, pushedBegin.Serial);
                Assert.Equal(2, f.Host.Count<DanmakuCommand.Begin>(), "新序号应重推整库");
            });
        });

        Test("弹幕会话：视频窗就绪补推当前可见性与输入栏状态且不改序号", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                var before = f.Host.Commands.Count;
                f.Session.PushOverlayState();
                var pushed = f.Host.Commands.Skip(before).ToArray();
                Assert.Equal(3, pushed.Length);
                Assert.True(pushed.Any(command =>
                    command is DanmakuCommand.Visibility visibility && visibility.Available == f.Session.Available));
                Assert.True(pushed.Any(command =>
                    command is DanmakuCommand.Shown shown && shown.Visible == f.Session.Shown));
                var input = pushed.OfType<DanmakuCommand.InputState>().Single();
                Assert.Equal(f.Session.InputVisible, input.Visible);
                Assert.Equal(f.Session.CanSend, input.CanSend);
                Assert.Equal(f.Session.Sending, input.Busy);
                Assert.Equal(f.Session.InputContext, input.Context);
                Assert.Equal(1L, f.Session.Serial, "补推外观不改脚本握手序号");

                f.Session.Dispose();
                var afterDispose = f.Host.Commands.Count;
                f.Session.PushOverlayState();
                Assert.Equal(afterDispose, f.Host.Commands.Count, "已释放会话不再推送");
            });
        });

        Test("弹幕会话：多源加载合并保留来源身份、条数与局部失败原因", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                var result = f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话")),
                    new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(330001, "在线作品", "第1话"))
                ]).GetAwaiter().GetResult();
                Assert.NotNull(result);
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Equal(3, f.Session.Comments.Count);
                Assert.Equal(2.0, f.Session.Comments[0].Time);
                Assert.Equal(5.0, f.Session.Comments[1].Time);
                Assert.Equal(10.0, f.Session.Comments[2].Time);
                Assert.Equal(230001L, f.Session.DandanEpisode!.EpisodeId);
                Assert.Equal(330001L, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal("弹弹play + danmu_api", f.Session.SourceSummary);
                Assert.Equal("测试作品 · 第1话", f.Session.Label);
                Assert.Equal("", f.Session.Warning);
                Assert.Contains("弹弹play 2 条 + danmu_api 1 条", f.Session.Status);
                var begin = f.Host.Commands.OfType<DanmakuCommand.Begin>().Last();
                Assert.Equal(1L, begin.Serial);
                Assert.Equal(begin.Transfer, f.Host.Commands.OfType<DanmakuCommand.Commit>().Last().Transfer);

                var official = f.Transport.Requests.Where(request => request.Uri.Host == "api.dandanplay.net").ToList();
                var custom = f.Transport.Requests.Where(request => request.Uri.Host == "danmu.test").ToList();
                Assert.True(official.Count > 0 && custom.Count > 0, "两来源都应被请求");
                Assert.True(official.All(request => request.Headers.ContainsKey("X-AppId")
                    && request.Headers.ContainsKey("X-Signature")), "官方来源应带签名");
                Assert.True(custom.All(request => !request.Headers.ContainsKey("X-AppId")
                    && !request.Headers.ContainsKey("X-Signature")), "danmu_api 不应带官方签名");
                Assert.True(official.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/230001"
                    && request.Uri.Query.Contains("withRelated=true")));
                Assert.True(custom.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/330001"
                    && !request.Uri.Query.Contains("withRelated=true")));

                f.Now = f.Now.AddHours(3);
                f.CommentBodies.Remove("custom:330002");
                var partial = f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话")),
                    new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(330002, "在线作品", "第2话"))
                ]).GetAwaiter().GetResult();
                Assert.NotNull(partial);
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(0, f.Session.DanmuApiCount);
                Assert.Equal("弹弹play", f.Session.SourceSummary);
                Assert.Contains("danmu_api", f.Session.Warning);
                Assert.True(f.Session.Fetched);
                Assert.True(partial!.Value.Error is { Length: > 0 });
                Assert.Contains("弹弹play 2 条", f.Session.Status);
            });
        });

        Test("弹幕会话：无可用弹幕的失败原因在零条图层回执后保留，成功读取零条记为已加载零条", () =>
        {
            InFixture(f =>
            {
                f.CommentBodies.Remove("official:230001");
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                var result = f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话"))
                ]).GetAwaiter().GetResult();
                Assert.NotNull(result);
                Assert.False(f.Session.Fetched);
                Assert.Contains("弹弹play", f.Session.Status);
                Assert.Contains("失败", f.Session.Status);
                var status = f.Session.Status;
                f.Session.OnScriptLoaded($"{f.Session.Serial}:{f.Session.Transfer}:0");
                Assert.Equal(status, f.Session.Status, "零条回执不能覆盖失败原因");

                f.Session.Reset(Episode(id: "ep-2"));
                f.Session.OnScriptReady(1);
                Assert.Equal(f.Session.DefaultStatus, f.Session.Status);
                f.CommentBodies["official:230002"] = """{"count":0,"comments":[]}""";
                f.Session.LoadAsync(new DandanPlayEpisode(230002, "测试作品", "第2话")).GetAwaiter().GetResult();
                Assert.True(f.Session.Fetched);
                Assert.Equal(0, f.Session.DandanCount);
                Assert.Contains("弹弹play 0 条", f.Session.Status);
                f.Session.OnScriptLoaded($"{f.Session.Serial}:{f.Session.Transfer}:0");
                Assert.Contains("已加载 0 条弹幕", f.Session.Status);
            });
        });

        Test("弹幕会话：手动搜索保留来源并走宿主元数据回读 TMDB 编号", () =>
        {
            InFixture(f =>
            {
                var movie = new EmbyItem { Id = "movie-1", Type = EmbyItemType.Movie, Name = "无编号电影" };
                f.Host.Items["movie-1"] = new EmbyItem
                {
                    Id = "movie-1",
                    Type = EmbyItemType.Movie,
                    Name = "无编号电影",
                    ProviderIds = { ["Tmdb"] = "209867" }
                };
                f.Session.Reset(movie);
                f.Session.OnScriptReady(1);
                var byTmdb = f.Session.SearchAsync("", "", DanmakuSource.DandanPlay).GetAwaiter().GetResult();
                Assert.Equal(1, byTmdb.Episodes.Count);
                Assert.Equal(290001L, byTmdb.Episodes[0].EpisodeId);
                Assert.Equal(1, f.Host.ItemQueries.Count);
                Assert.Equal("movie-1", f.Host.ItemQueries[0].ItemId);
                Assert.Contains("ProviderIds", f.Host.ItemQueries[0].Fields);
                Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/search/episodes"
                    && request.Uri.Query.Contains("tmdbId=209867") && request.Uri.Query.Contains("tmdbIdType=1")));
                Assert.Contains("TMDB 编号", f.Session.Status);

                var both = f.Session.SearchSourcesAsync("测试作品", "1", 2, null, null).GetAwaiter().GetResult();
                Assert.Equal(2, both.Count);
                Assert.Equal(DanmakuSource.DandanPlay, both[0].Source);
                Assert.Equal(DanmakuSource.DanmuApi, both[1].Source);
                Assert.Equal(230001L, both[0].Result.Episodes[0].EpisodeId);
                Assert.Equal(330001L, both[1].Result.Episodes[0].EpisodeId);
                Assert.Contains("弹弹play 找到 2 个剧集", f.Session.Status);
                Assert.Contains("danmu_api 找到 2 个剧集", f.Session.Status);

                f.Now = f.Now.AddHours(3);
                f.Transport.Handler = (request, token) =>
                {
                    if (request.Uri.Host == "api.dandanplay.net" && request.Uri.AbsolutePath == "/api/v2/search/episodes")
                        return Task.FromResult(Reply("""{"success":false,"errorCode":500,"errorMessage":"服务器错误"}""",
                            HttpStatusCode.InternalServerError));
                    return Task.FromResult(f.DefaultResponse(request));
                };
                var degraded = f.Session.SearchSourcesAsync("测试作品", "1", null, null, null).GetAwaiter().GetResult();
                Assert.Equal(1, degraded.Count);
                Assert.Equal(DanmakuSource.DanmuApi, degraded[0].Source);
                Assert.Contains("弹弹play", f.Session.Status);
                Assert.Contains("danmu_api 找到 2 个剧集", f.Session.Status);
            });
        });

        Test("弹幕会话：候选缓存按版本更新，重置与连接变化清空，样式变化保留", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                var version = f.Session.CandidatesVersion;
                var rows = new[] { new DandanPlayEpisode(1, "作品", "第1话") };
                f.Session.SetCandidates(rows, DanmakuSource.DanmuApi);
                Assert.Equal(1, f.Session.Candidates.Count);
                Assert.Equal(DanmakuSource.DanmuApi, f.Session.CandidatesSource);
                Assert.Equal(version + 1, f.Session.CandidatesVersion);
                f.Session.ChangePreferences(settings => settings.FontSize = 40);
                f.Session.OnSettingsChanged();
                Assert.Equal(1, f.Session.Candidates.Count, "样式变化不清候选");

                f.Settings.Danmaku.WithRelated = false;
                f.Session.OnSettingsChanged();
                Assert.Equal(0, f.Session.Candidates.Count);
                Assert.Equal(version + 2, f.Session.CandidatesVersion);
                Assert.Equal(DanmakuSource.DandanPlay, f.Session.CandidatesSource);
                f.Session.SetCandidates(rows, DanmakuSource.DandanPlay);
                f.Session.Reset(Episode(id: "ep-2"));
                Assert.Equal(0, f.Session.Candidates.Count);
                Assert.Equal(version + 4, f.Session.CandidatesVersion);
            });
        });

        Test("弹幕会话：热力快照按评论引用与媒体时长增量重算，热力可见性随开关", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                var heat = f.Session.Heatmap;
                var computations = f.Session.HeatRecomputations;
                Assert.True(computations >= 1);
                Assert.False(heat.IsEmpty);
                Assert.True(f.Session.HeatVisible);
                f.Session.RefreshHeat();
                Assert.True(ReferenceEquals(heat, f.Session.Heatmap), "同引用同时长应跳过热力重算");
                Assert.Equal(computations, f.Session.HeatRecomputations);

                f.Session.ChangePreferences(settings => settings.FontSize = 44);
                f.Session.OnSettingsChanged();
                Assert.Equal(computations, f.Session.HeatRecomputations);

                f.Host.Playback = f.Host.Playback with { Duration = 240 };
                f.Session.RefreshHeat();
                Assert.Equal(computations + 1, f.Session.HeatRecomputations);
                Assert.False(ReferenceEquals(heat, f.Session.Heatmap));

                f.Session.ChangePreferences(settings => settings.ShowHeatmap = false);
                f.Session.OnSettingsChanged();
                Assert.False(f.Session.HeatVisible);
                f.Session.ChangePreferences(settings => settings.ShowHeatmap = true);
                f.Session.OnSettingsChanged();
                Assert.True(f.Session.HeatVisible);

                f.Session.Reset(Episode(id: "ep-2"));
                Assert.True(f.Session.Heatmap.IsEmpty);
                Assert.False(f.Session.HeatVisible);
            });
        });

        Test("弹幕会话：样式变更防抖只推送最后一档且不重拉远端弹幕", () =>
        {
            InFixture(f =>
            {
                var gates = new List<(TaskCompletionSource<bool> Gate, CancellationToken Token)>();
                f.Session.StylePushDelay = token =>
                {
                    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    gates.Add((gate, token));
                    token.Register(() => gate.TrySetCanceled(token));
                    return gate.Task;
                };
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                var requests = f.Transport.Requests.Count;
                var begins = f.Host.Count<DanmakuCommand.Begin>();

                f.Session.ChangePreferences(settings => settings.FontSize = 44);
                f.Session.OnSettingsChanged();
                f.Session.ChangePreferences(settings => settings.FontSize = 48);
                f.Session.OnSettingsChanged();
                Assert.Equal(2, gates.Count);
                Assert.True(gates[0].Token.IsCancellationRequested, "前一次防抖应被新变更取消");
                Assert.False(gates[1].Token.IsCancellationRequested);
                f.Session.ChangePreferences(settings => settings.FontSize = 52);
                f.Session.OnSettingsChanged();
                Assert.Equal(3, gates.Count);
                Assert.True(gates[1].Token.IsCancellationRequested);

                var pushed = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Options.FontSize == 52);
                gates[2].Gate.TrySetResult(true);
                var begin = pushed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(52d, begin.Options.FontSize);
                Assert.Equal(begins + 1, f.Host.Count<DanmakuCommand.Begin>(), "防抖三次只推送一次");
                Assert.Equal(requests, f.Transport.Requests.Count, "样式变更不重拉远端弹幕");
            });
        });

        Test("弹幕会话：分片推送按 128 条顺序下发并过滤屏蔽词，换片后迟到分片停止", () =>
        {
            InFixture(f =>
            {
                var rows = Enumerable.Range(0, 300)
                    .Select(index => ($"{index + 1},1,16777215,user",
                        index == 10 ? "屏蔽词" : index == 20 ? "中文弹幕" : $"批量弹幕{index}"))
                    .ToArray();
                f.CommentBodies["official:230001"] = CommentsJsonFrom(rows);
                f.Settings.Danmaku.BlockedWords = "屏蔽词";
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                Assert.True(f.Session.Fetched);
                Assert.Equal(300, f.Session.Comments.Count);

                var commands = f.Host.Commands;
                var beginIndex = commands.ToList().FindLastIndex(command => command is DanmakuCommand.Begin);
                Assert.True(beginIndex >= 0);
                var begin = (DanmakuCommand.Begin)commands[beginIndex];
                Assert.True(commands[beginIndex + 1] is DanmakuCommand.Chunk);
                Assert.True(commands[beginIndex + 2] is DanmakuCommand.Chunk);
                Assert.True(commands[beginIndex + 3] is DanmakuCommand.Chunk);
                Assert.True(commands[beginIndex + 4] is DanmakuCommand.Commit);
                var chunks = commands.Skip(beginIndex + 1).Take(3).Cast<DanmakuCommand.Chunk>().ToArray();
                Assert.Equal(128, chunks[0].Comments.Count);
                Assert.Equal(128, chunks[1].Comments.Count);
                Assert.Equal(43, chunks[2].Comments.Count);
                Assert.True(chunks.All(chunk => chunk.Serial == begin.Serial && chunk.Transfer == begin.Transfer));
                Assert.True(chunks[0].Comments.Any(comment => comment.Text == "中文弹幕"));
                Assert.False(chunks.SelectMany(chunk => chunk.Comments).Any(comment => comment.Text == "屏蔽词"));
                var translated = MpvDanmakuWire.Translate(chunks[0]);
                Assert.Contains("中文弹幕", translated[5]);
                Assert.DoesNotContain("屏蔽词", string.Join("\n", chunks.SelectMany(chunk => chunk.Comments).Select(comment => comment.Text)));

                var pendingTransfer = f.Session.Transfer + 1;
                var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Host.Intercept = command => command switch
                {
                    DanmakuCommand.Begin pending when pending.Transfer == pendingTransfer => blocked.Task,
                    _ => Task.FromResult(true)
                };
                var push = f.Session.PushSnapshotAsync(f.Session.Comments);
                var waiting = f.Host.WaitForAsync<DanmakuCommand.Begin>(pending => pending.Transfer == pendingTransfer);
                waiting.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                f.Session.Reset(Episode(id: "ep-2"));
                blocked.TrySetResult(true);
                push.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(0L, f.Session.Serial);
                Assert.False(f.Host.Commands.OfType<DanmakuCommand.Chunk>()
                    .Any(chunk => chunk.Transfer == pendingTransfer), "换片后不能继续推送旧文件分片");
                Assert.False(f.Host.Commands.OfType<DanmakuCommand.Commit>()
                    .Any(commit => commit.Transfer == pendingTransfer));
                Assert.DoesNotContain("弹幕图层未能更新", f.Session.Status);
            });
        });

        Test("弹幕会话：窗口形态同步修订号，后台过滤期间切换全屏在 Begin 生效", () =>
        {
            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with { PictureInHostWindow = true, HeadlessPlayback = false };
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.SetWindowForm(false, 1080);
                var windows = f.Host.Commands.OfType<DanmakuCommand.WindowForm>().ToArray();
                Assert.Equal(1, windows.Length);
                Assert.False(windows[0].Big);
                Assert.Equal(1080, windows[0].MonitorHeight);
                Assert.Equal(1L, windows[0].Revision);
                f.Session.SetWindowForm(false, 1080);
                Assert.Equal(1, f.Host.Count<DanmakuCommand.WindowForm>(), "相同形态不重复通知");
                f.Session.SetWindowForm(true, 300);
                Assert.Equal(2L, f.Session.WindowRevision);
                Assert.True(f.Session.WindowFormBig);
                Assert.Equal(1080, f.Session.MonitorHeight, "非法高度不覆盖上一有效高度");
                Assert.Equal(2, f.Host.Count<DanmakuCommand.WindowForm>());

                var paused = new PausedComments(
                    [.. Enumerable.Range(0, 200).Select(index => new DanmakuComment(index, 1, 16777215, $"弹{index}"))]);
                var context = new QueueContext();
                var previousContext = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(context);
                try
                {
                    var push = f.Session.PushSnapshotAsync(paused);
                    Assert.True(paused.Entered.Wait(TimeSpan.FromSeconds(5)), "后台过滤应已开始");
                    f.Session.SetWindowForm(false, 2160);
                    Assert.Equal(3L, f.Session.WindowRevision);
                    paused.Release.Set();
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!push.IsCompleted)
                    {
                        context.Drain();
                        Thread.Sleep(1);
                        Assert.True(DateTime.UtcNow < deadline, "等待 Begin 超时");
                    }
                    context.Drain();
                    push.GetAwaiter().GetResult();
                }
                finally
                {
                    paused.Release.Set();
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }
                var begin = f.Host.Commands.OfType<DanmakuCommand.Begin>().Last();
                Assert.False(begin.Options.WindowFormBig);
                Assert.Equal(2160, begin.Options.MonitorHeight);
                Assert.Equal(3L, begin.Options.WindowRevision);
                Assert.Equal(3, f.Host.Count<DanmakuCommand.WindowForm>(), "过滤期间切全屏应同步修订");

                f.Host.Playback = f.Host.Playback with
                {
                    PictureInHostWindow = false,
                    HeadlessPlayback = true,
                    PlayingWithSvp = true
                };
                f.Session.SetWindowForm(true, 1440);
                Assert.Equal(3, f.Host.Count<DanmakuCommand.WindowForm>(), "独占视频窗不属于宿主窗口");
                f.Session.PushSnapshotAsync([new DanmakuComment(1, 1, 16777215, "独占")]).GetAwaiter().GetResult();
                var headless = f.Host.Commands.OfType<DanmakuCommand.Begin>().Last();
                Assert.False(headless.Options.WindowFormBig);
                Assert.Equal(0, headless.Options.MonitorHeight);
                Assert.Equal(0L, headless.Options.WindowRevision);
                Assert.True(headless.Options.PreserveVideoSync);
            });
        });

        Test("弹幕会话：开关广播偏好并推可见性，延迟按边界夹紧并按格式提示", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                var shown = f.Session.Shown;
                var before = f.Host.Commands.Count;
                f.Session.Toggle();
                Assert.Equal(!shown, f.Session.Shown);
                Assert.Equal(1, f.Host.Broadcasts);
                Assert.True(f.Host.Commands.Skip(before).OfType<DanmakuCommand.Visibility>().Single().Available);
                Assert.Equal(!shown, f.Host.Commands.Skip(before).OfType<DanmakuCommand.Shown>().Single().Visible);
                f.Session.Toggle();
                Assert.Equal(shown, f.Session.Shown);
                Assert.Equal(2, f.Host.Broadcasts);
                Assert.Equal(shown, f.Host.Commands.OfType<DanmakuCommand.Shown>().Last().Visible);

                f.Session.NudgeDelay(0.5);
                Assert.Equal(0.5, f.Session.Delay);
                var first = f.Host.Commands.OfType<DanmakuCommand.ShowText>().Last();
                Assert.Equal("弹幕延迟：+0.5 秒", first.Message);
                Assert.Equal(1200, first.DurationMilliseconds);
                Assert.Null(first.Target);
                f.Session.NudgeDelay(400);
                Assert.Equal(300, f.Session.Delay);
                Assert.Equal("弹幕延迟：+300.0 秒", f.Host.Commands.OfType<DanmakuCommand.ShowText>().Last().Message);
                f.Session.NudgeDelay(-1000);
                Assert.Equal(-300, f.Session.Delay);
                Assert.Equal("弹幕延迟：-300.0 秒", f.Host.Commands.OfType<DanmakuCommand.ShowText>().Last().Message);
                f.Session.NudgeDelay(300);
                Assert.Equal(0, f.Session.Delay);
                Assert.Equal("弹幕延迟：0 秒", f.Host.Commands.OfType<DanmakuCommand.ShowText>().Last().Message);

                f.Settings.Danmaku.Enabled = false;
                var count = f.Host.Commands.Count;
                f.Session.NudgeDelay(1);
                f.Session.Toggle();
                Assert.Equal(0, f.Session.Delay);
                Assert.Equal(count, f.Host.Commands.Count);
            });
        });

        Test("弹幕会话：连接指纹变化按来源差量重载，保留有效旧选择并清理失效来源", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话")),
                    new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(330001, "在线作品", "第1话"))
                ]).GetAwaiter().GetResult();
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(1, f.Session.DanmuApiCount);

                f.Now = f.Now.AddHours(3);
                f.Settings.Danmaku.WithRelated = false;
                var transfer = f.Session.Transfer;
                var reload = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                f.Session.OnSettingsChanged();
                reload.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Equal("弹弹play + danmu_api", f.Session.SourceSummary);
                Assert.Equal(230001L, f.Session.DandanEpisode!.EpisodeId);
                Assert.Equal(330001L, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.True(f.Transport.Requests.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/230001"
                    && request.Uri.Query.Contains("withRelated=false")));
                Assert.False(f.Transport.Requests.Any(request => request.Uri.AbsolutePath.Contains("/search/")),
                    "关联弹幕选项变化不触发自动匹配搜索");

                f.Now = f.Now.AddHours(3);
                f.Settings.Danmaku.DanmuApiBaseUrl = "http://other.test:9321";
                var mark = f.Transport.Requests.Count;
                var transferAfterAddress = f.Session.Transfer;
                var addressReload = f.Host.WaitForAsync<DanmakuCommand.Begin>(
                    begin => begin.Transfer > transferAfterAddress);
                f.Session.OnSettingsChanged();
                addressReload.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(0, f.Session.DanmuApiCount);
                Assert.NotNull(f.Session.DandanEpisode);
                Assert.Null(f.Session.DanmuApiEpisode);
                Assert.Equal("弹弹play", f.Session.SourceSummary);
                var afterAddress = f.Transport.Requests.Skip(mark).ToList();
                Assert.True(afterAddress.Count > 0);
                Assert.True(afterAddress.All(request => request.Uri.Host == "api.dandanplay.net"),
                    "danmu_api 地址变化后不能沿用旧选集请求");

                f.Now = f.Now.AddHours(3);
                var token = "cipher-token-for-check";
                f.Settings.Danmaku.ProtectedDanmuApiToken = token;
                var transferAfterToken = f.Session.Transfer;
                var tokenReload = f.Host.WaitForAsync<DanmakuCommand.Begin>(
                    begin => begin.Transfer > transferAfterToken);
                f.Session.OnSettingsChanged();
                tokenReload.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(0, f.Session.DanmuApiCount);
                Assert.DoesNotContain(token, f.Session.Status);
            });
        });

        Test("弹幕会话：单源扩为双源补齐新增来源，关闭自动匹配时只重载旧选择", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话")),
                    new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(330001, "在线作品", "第1话"))
                ]).GetAwaiter().GetResult();
                f.Now = f.Now.AddHours(3);
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                var mark = f.Transport.Requests.Count;
                var transfer = f.Session.Transfer;
                var shrink = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                f.Session.OnSettingsChanged();
                shrink.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(0, f.Session.DandanCount);
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Null(f.Session.DandanEpisode);
                Assert.NotNull(f.Session.DanmuApiEpisode);
                Assert.Equal("danmu_api", f.Session.SourceSummary);
                Assert.True(f.Transport.Requests.Skip(mark).All(request => request.Uri.Host == "danmu.test"));
                Assert.False(f.Transport.Requests.Skip(mark).Any(request => request.Uri.AbsolutePath.Contains("/search/")));
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                f.Settings.Danmaku.AutoMatch = false;
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(330001, "在线作品", "第1话"), DanmakuSource.DanmuApi)
                    .GetAwaiter().GetResult();
                Assert.Equal(1, f.Session.DanmuApiCount);
                f.Now = f.Now.AddHours(3);
                f.Settings.Danmaku.AutoMatch = true;
                f.Settings.Danmaku.Source = DanmakuSourceMode.Both;
                var transfer = f.Session.Transfer;
                var expanded = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                f.Session.OnSettingsChanged();
                expanded.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(330001L, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(230001L, f.Session.DandanEpisode!.EpisodeId);
                Assert.Equal(3, f.Session.Comments.Count);
                Assert.Equal("danmu_api + 弹弹play", f.Session.SourceSummary);
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                f.Settings.Danmaku.AutoMatch = false;
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                Assert.Equal(2, f.Session.DandanCount);
                f.Now = f.Now.AddHours(3);
                f.Settings.Danmaku.AutoMatch = true;
                f.Settings.Danmaku.Source = DanmakuSourceMode.Both;
                var transfer = f.Session.Transfer;
                var expanded = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                f.Session.OnSettingsChanged();
                expanded.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(2, f.Session.DandanCount);
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Equal(330001L, f.Session.DanmuApiEpisode!.EpisodeId);
                Assert.Equal(230001L, f.Session.DandanEpisode!.EpisodeId);
                Assert.Equal(3, f.Session.Comments.Count);
            });

            InFixture(f =>
            {
                f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                f.Settings.Danmaku.AutoMatch = false;
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                f.Session.LoadAsync(new DandanPlayEpisode(330001, "在线作品", "第1话"), DanmakuSource.DanmuApi)
                    .GetAwaiter().GetResult();
                f.Now = f.Now.AddHours(3);
                f.Settings.Danmaku.Source = DanmakuSourceMode.Both;
                var mark = f.Transport.Requests.Count;
                var transfer = f.Session.Transfer;
                var expanded = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                f.Session.OnSettingsChanged();
                expanded.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(1, f.Session.DanmuApiCount);
                Assert.Equal(0, f.Session.DandanCount);
                Assert.Null(f.Session.DandanEpisode);
                Assert.NotNull(f.Session.DanmuApiEpisode);
                Assert.True(f.Transport.Requests.Skip(mark).All(request => request.Uri.Host == "danmu.test"),
                    "关闭自动匹配时不查询新增来源");
            });
        });

        Test("弹幕会话：连接指纹变化不把旧令牌密文写入日志与状态", () =>
        {
            var ring = new RingBufferLogSink(300);
            Log.UseSink(ring);
            try
            {
                InFixture(f =>
                {
                    const string secret = "cipher-SECRET-token-9f3a";
                    f.Session.Reset(Episode());
                    f.Session.OnScriptReady(1);
                    f.Session.LoadSourcesAsync([
                        new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话")),
                        new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(330001, "在线作品", "第1话"))
                    ]).GetAwaiter().GetResult();
                    f.Now = f.Now.AddHours(3);
                    f.Settings.Danmaku.ProtectedDanmuApiToken = secret;
                    var transfer = f.Session.Transfer;
                    var reload = f.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                    f.Session.OnSettingsChanged();
                    reload.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    Assert.Equal(2, f.Session.DandanCount);
                    Assert.Equal(0, f.Session.DanmuApiCount);
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.Contains("弹幕连接变更", logs);
                    Assert.DoesNotContain(secret, logs);
                    Assert.DoesNotContain(secret, f.Session.Status);
                    Assert.DoesNotContain(secret, string.Join("\n", f.Host.Commands.Select(command => command.ToString() ?? "")));
                });

                InFixture(f =>
                {
                    const string secret = "cipher-SECRET-only-custom";
                    f.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                    f.Session.Reset(Episode());
                    f.Session.OnScriptReady(1);
                    f.Session.LoadAsync(new DandanPlayEpisode(330001, "在线作品", "第1话"), DanmakuSource.DanmuApi)
                        .GetAwaiter().GetResult();
                    var mark = f.Transport.Requests.Count;
                    f.Settings.Danmaku.ProtectedDanmuApiToken = secret;
                    f.Session.OnSettingsChanged();
                    Assert.False(f.Session.Available);
                    Assert.False(f.Session.Fetched);
                    Assert.Equal(0, f.Session.Comments.Count);
                    Assert.Equal(f.Session.DefaultStatus, f.Session.Status);
                    Assert.Equal(mark, f.Transport.Requests.Count, "旧令牌状态使来源不可用，不应发请求");
                    Assert.DoesNotContain(secret, string.Join("\n", f.Host.Commands.Select(command => command.ToString() ?? "")));
                    var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                    Assert.DoesNotContain(secret, logs);
                });
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Test("弹幕会话：失败提示经宿主只提示一次，独占播放需握手与文件代次一致", () =>
        {
            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with { PictureInHostWindow = true, HeadlessPlayback = false };
                f.Session.Reset(Episode());
                var request = f.Session.SearchRequest;
                f.Session.ReportLoadFailure(request, "匹配失败原因", "弹幕匹配失败：没有找到；可手动搜索。");
                Assert.Equal(1, f.Host.Notices.Count);
                Assert.Equal(DanmakuNoticeLevel.Warning, f.Host.Notices[0].Level);
                Assert.False(f.Host.Notices[0].MatchFailed, "普通警告不能因文案含有匹配失败就改变材质");
                Assert.Equal("弹幕匹配失败：没有找到；可手动搜索。", f.Host.Notices[0].Message);
                f.Session.ReportLoadFailure(request, "匹配失败原因", "弹幕匹配失败：没有找到；可手动搜索。");
                f.Session.OnScriptReady(1);
                Assert.Equal(1, f.Host.Notices.Count, "同一失败请求只提示一次");
                Assert.Contains("匹配失败原因", f.Session.Status);
                f.Session.OnScriptLoaded($"{f.Session.Serial}:{f.Session.Transfer}:0");
                Assert.Contains("匹配失败原因", f.Session.Status);
            });

            InFixture(f =>
            {
                f.Host.Playback = f.Host.Playback with
                {
                    HeadlessPlayback = true,
                    PictureInHostWindow = false,
                    ActiveFileGeneration = 6
                };
                f.Session.Reset(Episode());
                var request = f.Session.SearchRequest;
                var attempts = 0;
                f.Host.Intercept = command => command is DanmakuCommand.ShowText
                    ? Task.FromResult(++attempts > 1)
                    : Task.FromResult(true);
                f.Session.ReportLoadFailure(request, "匹配失败", "独占失败提示", matchFailed: true);
                Assert.Equal(0, f.Host.Count<DanmakuCommand.ShowText>());
                f.Session.OnScriptReady(1);
                Assert.Equal(1, f.Host.Count<DanmakuCommand.ShowText>());
                Assert.Equal(0, f.Host.Notices.Count);
                var first = f.Host.Commands.OfType<DanmakuCommand.ShowText>().Single();
                Assert.Equal("独占失败提示", first.Message);
                Assert.Equal(2500, first.DurationMilliseconds);
                Assert.NotNull(first.Target);
                Assert.Equal(1L, first.Target!.Value.Generation);
                Assert.Equal(6L, first.Target.Value.FileGeneration);
                f.Session.OnScriptReady(1);
                Assert.Equal(2, f.Host.Count<DanmakuCommand.ShowText>(), "受代次守卫拒绝后下次握手可重试");
            });
        });

        Test("弹幕会话：取消与代次递增阻断过期的加载与搜索结果", () =>
        {
            InFixture(f =>
            {
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Transport.Handler = async (request, token) =>
                {
                    if (request.Uri.AbsolutePath == "/api/v2/comment/230001")
                    {
                        entered.TrySetResult(true);
                        await gate.Task.ConfigureAwait(false);
                    }
                    return f.DefaultResponse(request);
                };
                var load = f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话"))
                ]);
                Assert.True(entered.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                f.Host.CurrentPlayback = false;
                gate.TrySetResult(true);
                load.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.False(f.Session.Fetched);
                Assert.Equal(0, f.Session.Comments.Count);
                Assert.Equal(0, f.Host.Count<DanmakuCommand.Begin>());
                Assert.DoesNotContain("已加载", f.Session.Status);
                f.Host.CurrentPlayback = true;

                f.Now = f.Now.AddHours(3);
                var entered2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gate2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Transport.Handler = async (request, token) =>
                {
                    if (request.Uri.AbsolutePath == "/api/v2/comment/230001")
                    {
                        entered2.TrySetResult(true);
                        await gate2.Task.ConfigureAwait(false);
                    }
                    return f.DefaultResponse(request);
                };
                using var cancel = new CancellationTokenSource();
                var cancelled = f.Session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(230001, "测试作品", "第1话"))
                ], cancel.Token);
                Assert.True(entered2.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                cancel.Cancel();
                gate2.TrySetResult(true);
                Assert.Null(cancelled.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                Assert.False(f.Session.Fetched);
                Assert.Equal(0, f.Session.Comments.Count);

                f.Now = f.Now.AddHours(3);
                var entered3 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gate3 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Transport.Handler = async (request, token) =>
                {
                    if (request.Uri.AbsolutePath == "/api/v2/search/episodes" && !request.Uri.Query.Contains("tmdbId="))
                    {
                        entered3.TrySetResult(true);
                        await gate3.Task.ConfigureAwait(false);
                    }
                    return f.DefaultResponse(request);
                };
                var search = f.Session.SearchAsync("测试作品", "1", DanmakuSource.DandanPlay);
                Assert.True(entered3.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                f.Session.Reset(Episode(id: "ep-2"));
                gate3.TrySetResult(true);
                var stale = search.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(0, stale.Episodes.Count);
                Assert.Equal(f.Session.DefaultStatus, f.Session.Status);

                f.Transport.Handler = (request, _) => Task.FromResult(f.DefaultResponse(request));
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                var fresh = f.Session.SearchAsync("测试作品", "1", DanmakuSource.DandanPlay).GetAwaiter().GetResult();
                Assert.Equal(2, fresh.Episodes.Count);
                Assert.Contains("找到 2 个剧集", f.Session.Status);
            });
        });
    }

    private static void Same(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string label = "")
    {
        Assert.Equal(expected.Count, actual.Count, $"{label} 参数个数");
        for (var index = 0; index < expected.Count; index++)
            Assert.Equal(expected[index], actual[index], $"{label}[{index}]");
    }

    private static EmbyItem Episode(string id = "ep-1", string title = "测试作品", int season = 1, int episode = 1) =>
        new()
        {
            Id = id,
            Type = EmbyItemType.Episode,
            Name = $"第{episode}集",
            SeriesId = "series-1",
            SeriesName = title,
            ParentIndexNumber = season,
            IndexNumber = episode
        };

    private static void InFixture(Action<SessionFixture> action, DanmakuSourceMode mode = DanmakuSourceMode.Both,
        bool autoMatch = false)
    {
        using var fixture = new SessionFixture(mode, autoMatch);
        action(fixture);
    }

    private static HttpResponseMessage Reply(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string CommentsJson(params (string Parameters, string Text)[] rows) =>
        CommentsJsonFrom(rows);

    private static string CommentsJsonFrom(IEnumerable<(string Parameters, string Text)> rows)
    {
        var list = rows.ToArray();
        return JsonSerializer.Serialize(new
        {
            count = list.Length,
            comments = list.Select(row => new { p = row.Parameters, m = row.Text })
        });
    }

    private sealed record Request(Uri Uri, IReadOnlyDictionary<string, string> Headers, HttpMethod Method, string Body);

    private sealed class SessionFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            "momoka-danmaku-session-tests-" + Guid.NewGuid().ToString("N"));

        public DateTimeOffset Now { get; set; } = new(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
        public AppSettings Settings { get; } = new();
        public FakeHost Host { get; } = new();
        public Transport Transport { get; } = new();
        public FixedCredentialSource Credentials { get; } = new("fixture-app", "fixture-secret");
        public DandanPlayClient Client { get; }
        public DanmakuSession Session { get; }
        public Dictionary<string, string> CommentBodies { get; } = [];
        public string StorePath => Path.Combine(_root, "cache", "danmaku", "manual-matches.json");
        public string CacheDirectory => Path.Combine(_root, "cache");
        public DanmakuMatchStore NewStore() => new(StorePath);
        public string OfficialSearchBody { get; set; } = OfficialSearchJson;
        public string CustomSearchBody { get; set; } = CustomSearchJson;
        public string TmdbSearchBody { get; set; } = TmdbSearchJson;
        public string MatchBody { get; set; } = MatchJson;

        public SessionFixture(DanmakuSourceMode mode = DanmakuSourceMode.Both, bool autoMatch = false)
        {
            Settings.Danmaku.Enabled = true;
            Settings.Danmaku.Source = mode;
            Settings.Danmaku.DanmuApiBaseUrl = "http://danmu.test:9321";
            Settings.Danmaku.AutoMatch = autoMatch;
            CommentBodies["official:230001"] = CommentsJson(
                ("2,1,16777215,user", "弹弹弹幕A"), ("10,1,16777215,user", "弹弹弹幕B"));
            CommentBodies["official:230002"] = CommentsJson(("4,5,16777215,user", "弹弹第二集"));
            CommentBodies["custom:330001"] = CommentsJson(("5,1,16777215,user", "接口弹幕"));
            CommentBodies["custom:330002"] = CommentsJson(("8,1,16777215,user", "接口第二集"));
            CommentBodies["official:290001"] = CommentsJson(("1,1,16777215,user", "TMDB 弹幕"));
            Host.Playback = new DanmakuPlaybackSnapshot
            {
                IsPlaying = true,
                CanControl = true,
                CanRender = true,
                HeadlessPlayback = true,
                PictureInHostWindow = false,
                PlayingWithSvp = false,
                Position = 0,
                Duration = 120,
                Generation = 1,
                ActiveFileGeneration = 0,
                Revision = 1
            };
            Client = new(Settings, Path.Combine(_root, "cache"), Transport, () => Now, Credentials);
            Transport.Handler = (request, _) => Task.FromResult(DefaultResponse(request));
            Session = new DanmakuSession(Client, Settings, Host)
            {
                StylePushDelay = static token => Task.Delay(Timeout.Infinite, token)
            };
        }

        public HttpResponseMessage DefaultResponse(Request request)
        {
            var path = request.Uri.AbsolutePath;
            var official = request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase);
            if (path.StartsWith("/api/v2/comment/", StringComparison.Ordinal))
            {
                var id = long.Parse(path["/api/v2/comment/".Length..], CultureInfo.InvariantCulture);
                return CommentBodies.TryGetValue((official ? "official:" : "custom:") + id, out var body)
                    ? Reply(body)
                    : Reply("""{"success":false,"errorCode":404,"errorMessage":"没有这条弹幕库"}""",
                        HttpStatusCode.NotFound);
            }
            if (path == "/api/v2/search/episodes")
                return Reply(official && request.Uri.Query.Contains("tmdbId=", StringComparison.Ordinal)
                    ? TmdbSearchBody
                    : official ? OfficialSearchBody : CustomSearchBody);
            if (path == "/api/v2/search/anime") return Reply(AnimeMetaJson);
            if (path == "/api/v2/match") return Reply(MatchBody);
            return Reply("""{"success":false,"errorCode":404,"errorMessage":"未知路径"}""", HttpStatusCode.NotFound);
        }

        public void Dispose()
        {
            Session.Dispose();
            Client.Dispose();
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FixedCredentialSource(string appId, string secret) : IDandanPlayCredentialSource
    {
        public Task<DandanPlayCredential> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DandanPlayCredential(appId, secret, "fixture-kid"));

        public void Invalidate() { }
    }

    private sealed class Transport : HttpMessageHandler
    {
        private readonly List<Request> _requests = [];

        public IReadOnlyList<Request> Requests
        {
            get { lock (_requests) return [.. _requests]; }
        }

        public Func<Request, CancellationToken, Task<HttpResponseMessage>> Handler { get; set; } =
            (_, _) => throw new InvalidOperationException("测试未设置 HTTP 处理器。");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            var snapshot = new Request(request.RequestUri!,
                request.Headers.ToDictionary(pair => pair.Key, pair => string.Join(',', pair.Value),
                    StringComparer.OrdinalIgnoreCase), request.Method, body);
            lock (_requests) _requests.Add(snapshot);
            return await Handler(snapshot, cancellationToken).ConfigureAwait(false);
        }
    }

    private static DanmakuPanelState SamplePanelState() => new(
        "0123456789abcdef0123456789abcdef", 7, true, true, "匿名状态", DanmakuSourceMode.Both,
        [new(0, "弹弹play")], [new(1, "danmu_api")],
        new DanmakuPanelPreferences(true, true, false, true, true, false, true, true, true, true, true,
            80, 36, 1, 50, 40, 0, 1, "Microsoft YaHei Semibold", ""),
        new DanmakuPanelDefaults("匿名作品", "2", "1", "2020-01-02", "765", false),
        ["匿名字体"], [new("候选作品", "第 2 集")], DanmakuSource.DanmuApi,
        "0123456789abcdef0123456789abcdef", false);

    private sealed class FakeHost : IDanmakuPlaybackHost
    {
        private readonly List<DanmakuCommand> _commands = [];
        private readonly List<DanmakuNotice> _notices = [];
        private readonly List<(Func<DanmakuCommand, bool> Match, TaskCompletionSource<DanmakuCommand> Signal)> _waiters = [];

        public DanmakuPlaybackSnapshot Playback { get; set; }
        public bool CurrentPlayback { get; set; } = true;
        public Func<DanmakuCommand, Task<bool>>? Intercept { get; set; }
        public int Broadcasts { get; private set; }
        public List<(string ItemId, string Fields)> ItemQueries { get; } = [];
        public Dictionary<string, EmbyItem> Items { get; } = new(StringComparer.Ordinal);
        public List<EmbyItem> Seasons { get; } = [];
        public List<string> SeasonQueries { get; } = [];

        public IReadOnlyList<DanmakuCommand> Commands
        {
            get { lock (_commands) return [.. _commands]; }
        }

        public IReadOnlyList<DanmakuNotice> Notices
        {
            get { lock (_notices) return [.. _notices]; }
        }

        public bool IsCurrentPlayback(DanmakuPlaybackSnapshot snapshot) => CurrentPlayback
            && snapshot.Generation == Playback.Generation
            && snapshot.Revision == Playback.Revision
            && snapshot.ActiveFileGeneration == Playback.ActiveFileGeneration;

        public Task<EmbyItem?> GetItemAsync(EmbyItem anchor, string itemId, string fields,
            CancellationToken cancellationToken)
        {
            lock (ItemQueries) ItemQueries.Add((itemId, fields));
            return Task.FromResult(Items.TryGetValue(itemId, out var item) ? item : null);
        }

        public Task<IReadOnlyList<EmbyItem>> GetSeasonItemsAsync(EmbyItem anchor, string seriesId,
            CancellationToken cancellationToken)
        {
            lock (Seasons)
            {
                SeasonQueries.Add(seriesId);
                return Task.FromResult<IReadOnlyList<EmbyItem>>([.. Seasons]);
            }
        }

        public Task<FontCatalogue> GetFontsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(FontCatalogue.Empty);

        public Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default)
        {
            List<TaskCompletionSource<DanmakuCommand>> notify = [];
            lock (_commands)
            {
                _commands.Add(command);
                for (var index = _waiters.Count - 1; index >= 0; index--)
                {
                    if (!_waiters[index].Match(command)) continue;
                    notify.Add(_waiters[index].Signal);
                    _waiters.RemoveAt(index);
                }
            }
            foreach (var signal in notify) signal.TrySetResult(command);
            return Intercept is null ? Task.FromResult(true) : Intercept(command);
        }

        public Task<DanmakuCommand> NextCommandAsync(Func<DanmakuCommand, bool> match)
        {
            lock (_commands)
            {
                var existing = _commands.FirstOrDefault(match);
                if (existing is not null) return Task.FromResult(existing);
                var signal = new TaskCompletionSource<DanmakuCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((match, signal));
                return signal.Task;
            }
        }

        public async Task<T> WaitForAsync<T>(Func<T, bool>? match = null) where T : DanmakuCommand
        {
            var command = await NextCommandAsync(candidate => candidate is T typed
                && (match is null || match(typed))).ConfigureAwait(false);
            return (T)command;
        }

        public int Count<T>() where T : DanmakuCommand
        {
            lock (_commands) return _commands.Count(command => command is T);
        }

        public void Notify(DanmakuNotice notice)
        {
            lock (_notices) _notices.Add(notice);
        }

        public void BroadcastPreferences() => Broadcasts++;
    }

    private sealed class RecordingReceiver : IMpvDanmakuCommandReceiver
    {
        public bool Result { get; set; } = true;
        public List<IReadOnlyList<string>> Plain { get; } = [];
        public List<(long Generation, long? FileGeneration, IReadOnlyList<string> Arguments)> Guarded { get; } = [];

        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            Plain.Add(arguments);
            return Task.FromResult(Result);
        }

        public Task<bool> CommandForActiveFileAsync(long playbackGeneration, long? fileGeneration,
            IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            Guarded.Add((playbackGeneration, fileGeneration, arguments));
            return Task.FromResult(Result);
        }
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback callback, object? state)
        {
            lock (_queue) _queue.Enqueue((callback, state));
        }

        public override void Send(SendOrPostCallback callback, object? state) => callback(state);

        public void Drain()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (_queue)
                {
                    if (_queue.Count == 0) break;
                    item = _queue.Dequeue();
                }
                item.Callback(item.State);
            }
        }
    }

    private sealed class PausedComments : IReadOnlyList<DanmakuComment>
    {
        private readonly IReadOnlyList<DanmakuComment> _items;
        private bool _paused;

        public PausedComments(IReadOnlyList<DanmakuComment> items) => _items = items;

        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public int Count => _items.Count;
        public DanmakuComment this[int index] => _items[index];

        public IEnumerator<DanmakuComment> GetEnumerator()
        {
            if (!_paused)
            {
                _paused = true;
                Entered.Set();
                Release.Wait();
            }
            foreach (var item in _items) yield return item;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed record UnknownCommand : DanmakuCommand;
}
