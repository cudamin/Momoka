using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Mpv;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        RegisterParser();
        RegisterWire();
        RegisterPanel();
        return Run();
    }

    private static void RegisterParser()
    {
        var context = new string('a', 32);
        Test("Lua 面板解析：克隆设置值供 JsonDocument 释放后使用", () =>
        {
            var parsed = MpvDanmakuWire.ParsePanelRequest(JsonSerializer.Serialize(new { context, action = "set", key = "fontFamily", value = "匿名字体" }));
            Assert.NotNull(parsed);
            Assert.Equal("匿名字体", parsed!.Value.GetString());
        });
        foreach (var payload in new[]
        {
            "null", "[]", "{", new string('x', 16385),
            JsonSerializer.Serialize(new { context = "bad-context", action = "close" }),
            JsonSerializer.Serialize(new { context, action = "delete" }),
            JsonSerializer.Serialize(new { context, action = "set", key = "show", value = new { nested = true } }),
            JsonSerializer.Serialize(new { context, action = "set", key = "blockedWords", value = new string('字', 4001) }),
            JsonSerializer.Serialize(new { context, action = "search", source = 2 }),
            JsonSerializer.Serialize(new { context, action = "search", source = 0, matchMode = "bad" }),
            JsonSerializer.Serialize(new { context, action = "load", resultId = context, index = 0 }),
            JsonSerializer.Serialize(new { context, action = "load", resultId = "bad-id", index = 1 })
        })
            Test("Lua 面板解析：拒绝非法或越界信封 " + payload[..Math.Min(80, payload.Length)], () =>
                Assert.Null(MpvDanmakuWire.ParsePanelRequest(payload)));
    }

    private static void RegisterWire()
    {
        Test("Lua 面板状态：线协议适配器只序列化白名单字段", () =>
        {
            var state = new DanmakuPanelState(
                "0123456789abcdef0123456789abcdef", 7, true, true, "匿名状态", DanmakuSourceMode.Both,
                [new(2, "两者合并")], [new(0, "弹弹play"), new(1, "danmu_api")],
                new DanmakuPanelPreferences(true, true, false, true, true, false, true, true, true, true, true,
                    80, 36, 1, 50, 40, 0, 1, "匿名字体", ""),
                new DanmakuPanelDefaults("匿名作品", "2", "1", "2020-01-02", "765", false),
                ["匿名字体"], [new("候选作品", "第 2 集")], DanmakuSource.DanmuApi,
                "0123456789abcdef0123456789abcdef", false);
            var args = MpvDanmakuWire.Translate(new DanmakuCommand.PanelState(3, 2, state));
            Assert.Equal(3, args.Count);
            Assert.Equal("script-message", args[0]);
            Assert.Equal(MpvDanmaku.PanelState, args[1]);
            Assert.Equal(MpvDanmakuWire.SerializePanelState(state), args[2]);
            using var json = JsonDocument.Parse(args[2]);
            var root = json.RootElement;
            Assert.Equal("context,serial,open,available,status,sourceMode,sourceModes,sources,preferences,defaults,fonts,results,resultSource,resultId,busy",
                string.Join(",", root.EnumerateObject().Select(property => property.Name)));
            Assert.Equal("show,scaleWithWindow,avoidSubtitles,preventOverlap,speedSyncPlayback,bold,scroll,top,bottom,color,deduplicate,opacity,fontSize,speed,area,density,densityMode,borderStyle,fontFamily,blockedWords",
                string.Join(",", root.GetProperty("preferences").EnumerateObject().Select(property => property.Name)));
            Assert.Equal("title,episode,season,airDate,tmdb,isMovie",
                string.Join(",", root.GetProperty("defaults").EnumerateObject().Select(property => property.Name)));
            Assert.Equal("id,title",
                string.Join(",", root.GetProperty("sourceModes")[0].EnumerateObject().Select(property => property.Name)));
            Assert.Equal("id,title",
                string.Join(",", root.GetProperty("sources")[0].EnumerateObject().Select(property => property.Name)));
            Assert.Equal("title,hint",
                string.Join(",", root.GetProperty("results")[0].EnumerateObject().Select(property => property.Name)));
            Assert.Equal(1, root.GetProperty("resultSource").GetInt32());
            Assert.Equal("0123456789abcdef0123456789abcdef", root.GetProperty("resultId").GetString());
            Assert.Equal(7L, root.GetProperty("serial").GetInt64());
            Assert.DoesNotContain("token", args[2]);
            Assert.DoesNotContain("BaseUrl", args[2]);
        });
    }

    private static void RegisterPanel()
    {
        TestAsync("Lua 面板打开：白名单状态、搜索初值与字体送到视频窗口且无连接凭据", async () =>
        {
            using var f = new PanelFixture();
            f.Settings.Danmaku.ProtectedDanmuApiToken = "fixture-panel-secret-marker";
            await f.OpenAsync();
            var state = f.LastState;
            Assert.Equal(32, f.Context.Length);
            Assert.True(f.PanelStates.Any(panel => panel.GetProperty("open").GetBoolean()));
            Assert.True(state.GetProperty("available").GetBoolean());
            Assert.Equal("匿名作品", state.GetProperty("defaults").GetProperty("title").GetString());
            Assert.Equal("2", state.GetProperty("defaults").GetProperty("episode").GetString());
            Assert.Equal("1", state.GetProperty("defaults").GetProperty("season").GetString());
            Assert.Equal("765", state.GetProperty("defaults").GetProperty("tmdb").GetString());
            Assert.Equal("2020-01-02", state.GetProperty("defaults").GetProperty("airDate").GetString());
            Assert.Contains("匿名字体", f.LastJson);
            Assert.DoesNotContain("fixture-panel-secret-marker", f.LastJson);
            Assert.DoesNotContain("fixture-danmaku.invalid", f.LastJson);
            Assert.DoesNotContain("protectedDanmuApiToken", f.LastJson);
            Assert.DoesNotContain("danmuApiBaseUrl", f.LastJson);
            Assert.Equal("context,serial,open,available,status,sourceMode,sourceModes,sources,preferences,defaults,fonts,results,resultSource,resultId,busy",
                string.Join(",", state.EnumerateObject().Select(property => property.Name)));
        });
        TestAsync("Lua 面板设置：显示、字号与屏蔽词实际交给偏好保存边界并回传", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "set", key = "show", value = false });
            await f.ActAsync(new { context, action = "set", key = "fontSize", value = 48 });
            await f.ActAsync(new { context, action = "set", key = "blockedWords", value = "匿名,屏蔽" });
            Assert.Equal(3, f.Saves);
            Assert.False(f.Settings.Danmaku.Show);
            Assert.Equal(48d, f.Settings.Danmaku.FontSize);
            Assert.Equal("匿名,屏蔽", f.Settings.Danmaku.BlockedWords);
            Assert.Equal(context, f.Context);
            Assert.False(f.LastState.GetProperty("open").GetBoolean());
            Assert.Equal(48d, f.LastState.GetProperty("preferences").GetProperty("fontSize").GetDouble());
        });
        TestAsync("Lua 面板首开：等待当前文件握手后只向同一文件补开菜单", async () =>
        {
            using var f = new PanelFixture(ready: false);
            await f.OpenAsync();
            Assert.Equal(1, f.Pings);
            Assert.False(f.PanelStates.Any(panel => panel.GetProperty("open").GetBoolean()));
            f.Session.OnScriptReady(7);
            Assert.True(f.LastState.GetProperty("open").GetBoolean());
            Assert.Equal(7L, f.LastState.GetProperty("serial").GetInt64());
            using var switched = new PanelFixture(ready: false);
            await switched.OpenAsync();
            switched.SwitchFile();
            switched.Session.OnScriptReady(8);
            Assert.False(switched.PanelStates.Any(panel => panel.GetProperty("open").GetBoolean()));
        });
        TestAsync("Lua 面板打开：等待首播日期期间重开面板，旧等待返回不得覆盖新面板或补发状态", async () =>
        {
            foreach (var ready in new[] { true, false })
            {
                using var f = new PanelFixture(ready: ready, season: 2);
                var oldEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var oldRelease = new TaskCompletionSource<IReadOnlyList<EmbyItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
                var newEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var newRelease = new TaskCompletionSource<IReadOnlyList<EmbyItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
                var calls = 0;
                f.Host.SeasonItemsHandler = async (_, _, token) =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        oldEntered.TrySetResult();
                        return await oldRelease.Task.WaitAsync(token).ConfigureAwait(false);
                    }
                    newEntered.TrySetResult();
                    return await newRelease.Task.WaitAsync(token).ConfigureAwait(false);
                };
                var oldOpen = f.OpenAsync();
                await oldEntered.Task.WaitAsync(Deadline);
                var newOpen = f.OpenAsync();
                await newEntered.Task.WaitAsync(Deadline);
                newRelease.SetResult([SeasonItem("season-new", "第二季", new DateTimeOffset(2021, 5, 6, 0, 0, 0, TimeSpan.Zero))]);
                await newOpen.WaitAsync(Deadline);
                if (ready)
                {
                    Assert.True(f.PanelStates.Any(panel => panel.GetProperty("open").GetBoolean()));
                    Assert.Equal("2021-05-06", f.LastState.GetProperty("defaults").GetProperty("airDate").GetString());
                }
                else Assert.Equal(1, f.Pings);
                var count = f.Commands.Count;
                var lastJson = ready ? f.LastJson : "";
                oldRelease.SetResult([SeasonItem("season-old", "旧季", new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero))]);
                await oldOpen.WaitAsync(Deadline);
                Assert.Equal(count, f.Commands.Count, $"ready={ready} 旧等待返回后不得补发 Ping 或 PanelState");
                if (ready) Assert.Equal(lastJson, f.LastJson, "旧日期不得覆盖新面板");
                else Assert.Equal(1, f.Pings, "旧等待返回后不得补发 Ping");
            }
        });
        TestAsync("Lua 面板打开：等待首播日期期间换片关闭面板，迟到日期不补发状态", async () =>
        {
            using var f = new PanelFixture(season: 2);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<IReadOnlyList<EmbyItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Host.SeasonItemsHandler = async (_, _, token) =>
            {
                entered.TrySetResult();
                return await release.Task.WaitAsync(token).ConfigureAwait(false);
            };
            var open = f.OpenAsync();
            await entered.Task.WaitAsync(Deadline);
            f.Session.Reset(f.Item, f.Parent);
            var count = f.Commands.Count;
            release.SetResult([SeasonItem("season-old", "旧季", new DateTimeOffset(2010, 1, 2, 0, 0, 0, TimeSpan.Zero))]);
            await open.WaitAsync(Deadline);
            Assert.Equal(count, f.Commands.Count, "面板已关闭后旧等待返回不得补发 Ping 或 PanelState");
            Assert.False(f.PanelStates.Any(panel => panel.GetProperty("open").GetBoolean()));
        });
        TestAsync("Lua 面板打开：等待季条目时关闭会话取消令牌且不补发状态", async () =>
        {
            using var f = new PanelFixture(season: 2);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observed = default;
            f.Host.SeasonItemsHandler = async (_, _, token) =>
            {
                observed = token;
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                return [];
            };
            var open = f.OpenAsync();
            await entered.Task.WaitAsync(Deadline);
            f.Session.Dispose();
            var count = f.Commands.Count;
            await open.WaitAsync(Deadline);
            Assert.True(observed.CanBeCanceled, "等待季条目必须传入会话生命周期令牌");
            Assert.True(observed.IsCancellationRequested);
            Assert.Equal(count, f.Commands.Count, "关闭后旧等待返回不得补发状态");
            Assert.False(f.PanelStates.Any(panel => panel.GetProperty("open").GetBoolean()));
        });
        TestAsync("Lua 面板设置：未知字段、错误类型与非法数值不能写盘", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "set", key = "danmuApiBaseUrl", value = "https://foreign.invalid" });
            await f.ActAsync(new { context, action = "set", key = "show", value = "false" });
            await f.ActAsync(new { context, action = "set", key = "fontSize", value = "large" });
            Assert.Equal(0, f.Saves);
            Assert.Equal(36d, f.Settings.Danmaku.FontSize);
            Assert.True(f.Settings.Danmaku.Show);
        });
        TestAsync("Lua 面板边界：数值越界、季号与首播日期格式非法时不写盘且不发请求", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "set", key = "opacity", value = 5 });
            await f.ActAsync(new { context, action = "set", key = "opacity", value = 101 });
            await f.ActAsync(new { context, action = "set", key = "fontSize", value = 65 });
            await f.ActAsync(new { context, action = "set", key = "speed", value = 0.4 });
            await f.ActAsync(new { context, action = "set", key = "area", value = 10 });
            await f.ActAsync(new { context, action = "set", key = "density", value = 10.5 });
            await f.ActAsync(new { context, action = "set", key = "densityMode", value = 3 });
            await f.ActAsync(new { context, action = "set", key = "borderStyle", value = -1 });
            await f.ActAsync(new { context, action = "set", key = "sourceMode", value = 9 });
            Assert.Equal(0, f.Saves);
            Assert.Equal(80d, f.Settings.Danmaku.Opacity);
            Assert.Equal(36d, f.Settings.Danmaku.FontSize);
            Assert.Equal(1d, f.Settings.Danmaku.Speed);
            Assert.Equal(50d, f.Settings.Danmaku.Area);
            Assert.Equal(40, f.Settings.Danmaku.Density);
            Assert.Equal(0, f.Settings.Danmaku.DensityMode);
            Assert.Equal(1, f.Settings.Danmaku.BorderStyle);
            Assert.Equal(DanmakuSourceMode.Both, f.Settings.Danmaku.Source);
            await f.ActAsync(new { context, action = "search", source = 0, title = "匿名作品", matchMode = "tmdb", tmdb = "0" });
            Assert.Equal(0, f.SearchRequests.Length);
            Assert.Contains("TMDB", f.LastState.GetProperty("status").GetString());
            await f.ActAsync(new { context, action = "search", source = 1, title = "匿名作品", season = "-1" });
            Assert.Equal(0, f.SearchRequests.Length);
            Assert.Contains("季数", f.LastState.GetProperty("status").GetString());
            await f.ActAsync(new { context, action = "search", source = 1, title = "匿名作品", airDate = "2020-13-40" });
            Assert.Equal(0, f.SearchRequests.Length);
            Assert.Contains("首播日期", f.LastState.GetProperty("status").GetString());
        });
        TestAsync("Lua 面板搜索加载：结果编号只解析到宿主持有的来源和对象", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 1, title = "匿名搜索", episode = "2", season = "1", airDate = "2020" });
            var call = f.SearchRequests.Single();
            Assert.Equal("fixture-danmaku.invalid", call.Uri.Host);
            Assert.Equal("匿名搜索", QueryValue(call.Uri, "anime"));
            Assert.Equal("2", QueryValue(call.Uri, "episode"));
            var resultId = f.LastState.GetProperty("resultId").GetString();
            Assert.Equal(1, f.LastState.GetProperty("results").GetArrayLength());
            await f.ActAsync(new { context, action = "load", resultId, index = 1, source = 0, episodeId = 9999 });
            Assert.Equal(1, f.CommentRequests.Length);
            var comment = f.CommentRequests.Single();
            Assert.Equal("fixture-danmaku.invalid", comment.Uri.Host);
            Assert.Equal("/api/v2/comment/123", comment.Uri.AbsolutePath);
            Assert.True(f.Session.Fetched);
            Assert.NotNull(f.Session.DanmuApiEpisode);
            Assert.Equal(123L, f.Session.DanmuApiEpisode!.EpisodeId);
            Assert.Equal("匿名作品", f.Session.DanmuApiEpisode.AnimeTitle);
            Assert.Equal("第 2 集", f.Session.DanmuApiEpisode.EpisodeTitle);
            Assert.Equal(1, f.Session.DanmuApiCount);
        });
        TestAsync("Lua 面板匹配：电影 TMDB 查询不发送集数和季，标题模式不补编号", async () =>
        {
            using var f = new PanelFixture(movie: true);
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "匿名电影", episode = "3", season = "2", tmdb = "123" });
            var tmdb = f.SearchRequests.Single();
            Assert.Contains("tmdbId=123", tmdb.Uri.Query);
            Assert.Contains("tmdbIdType=1", tmdb.Uri.Query);
            Assert.DoesNotContain("episode=", tmdb.Uri.Query);
            Assert.DoesNotContain("season=", tmdb.Uri.Query);
            Assert.DoesNotContain("anime=", tmdb.Uri.Query);
            await f.ActAsync(new { context, action = "search", source = 0, title = "匿名电影", tmdb = "" });
            var title = f.SearchRequests.Last();
            Assert.DoesNotContain("tmdbId=", title.Uri.Query);
            Assert.Contains("anime=", title.Uri.Query);
        });
        TestAsync("Lua 面板恢复：重置外观保留开关、来源与屏蔽词", async () =>
        {
            using var f = new PanelFixture();
            f.Settings.Danmaku.FontSize = 50;
            f.Settings.Danmaku.Show = false;
            f.Settings.Danmaku.BlockedWords = "保留";
            await f.OpenAsync();
            await f.ActAsync(new { context = f.Context, action = "restore" });
            Assert.Equal(36d, f.Settings.Danmaku.FontSize);
            Assert.False(f.Settings.Danmaku.Show);
            Assert.Equal("保留", f.Settings.Danmaku.BlockedWords);
            Assert.Equal(DanmakuSourceMode.Both, f.Settings.Danmaku.Source);
            Assert.Equal(1, f.Saves);
        });
        TestAsync("Lua 面板匹配方式：空 TMDB 提示零请求，片名模式忽略残留编号", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "匿名作品", matchMode = "tmdb", tmdb = "" });
            Assert.Equal(0, f.SearchRequests.Length);
            Assert.Contains("TMDB", f.LastState.GetProperty("status").GetString());
            await f.ActAsync(new { context, action = "search", source = 0, title = "匿名作品", matchMode = "title", tmdb = "123" });
            Assert.Equal(1, f.SearchRequests.Length);
            Assert.DoesNotContain("tmdbId=", f.SearchRequests.Single().Uri.Query);
        });
        TestAsync("Lua 面板归属：重新打开、换片和改连接后旧动作均无效", async () =>
        {
            foreach (var reason in new[] { "reopen", "playback", "file", "connection", "unavailable" })
            {
                using var f = new PanelFixture();
                await f.OpenAsync();
                var old = f.Context;
                if (reason == "reopen") await f.OpenAsync();
                else if (reason == "playback") f.SwitchPlayback();
                else if (reason == "file") f.SwitchFile();
                else if (reason == "connection") f.ChangeConnection();
                else f.Host.Playback = f.Host.Playback with { CanRender = false };
                await f.ActAsync(new { context = old, action = "set", key = "show", value = false });
                await f.ActAsync(new { context = old, action = "search", source = 0, title = "旧作品" });
                Assert.Equal(0, f.Saves, reason);
                Assert.Equal(0, f.SearchRequests.Length, reason);
            }
        });
        TestAsync("Lua 面板旧结果：新搜索替换快照，旧 resultId 不得加载", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "第一份" });
            var old = f.LastState.GetProperty("resultId").GetString();
            f.NextResults = [new(456, "第二份", "第二集")];
            await f.ActAsync(new { context, action = "search", source = 0, title = "第二份" });
            await f.ActAsync(new { context, action = "load", resultId = old, index = 1 });
            Assert.Equal(0, f.CommentRequests.Length);
            await f.ActAsync(new { context, action = "load", resultId = f.LastState.GetProperty("resultId").GetString(), index = 1 });
            Assert.Equal(1, f.CommentRequests.Length);
            Assert.Equal("/api/v2/comment/456", f.CommentRequests.Single().Uri.AbsolutePath);
            Assert.Equal("api.dandanplay.net", f.CommentRequests.Single().Uri.Host);
            Assert.Equal(456L, f.Session.DandanEpisode!.EpisodeId);
        });
        TestAsync("Lua 面板加载边界：索引越界与非数字结果编号不能发起加载", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "边界结果" });
            var resultId = f.LastState.GetProperty("resultId").GetString();
            await f.ActAsync(new { context, action = "load", resultId, index = 2 });
            Assert.Equal(0, f.CommentRequests.Length);
            await f.ActAsync(new { context, action = "load", resultId = new string('b', 32), index = 1 });
            Assert.Equal(0, f.CommentRequests.Length);
        });
        TestAsync("Lua 面板自动候选迟到：刷新接收当前候选并保留来源身份", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            f.Session.SetCandidates([new(678, "迟到候选", "第 3 集")], DanmakuSource.DanmuApi);
            Assert.Equal(1, f.LastState.GetProperty("results").GetArrayLength());
            await f.ActAsync(new { context = f.Context, action = "load", resultId = f.LastState.GetProperty("resultId").GetString(), index = 1 });
            Assert.Equal(1, f.CommentRequests.Length);
            var comment = f.CommentRequests.Single();
            Assert.Equal("fixture-danmaku.invalid", comment.Uri.Host);
            Assert.Equal("/api/v2/comment/678", comment.Uri.AbsolutePath);
            Assert.Equal(678L, f.Session.DanmuApiEpisode!.EpisodeId);
        });
        TestAsync("Lua 面板关闭：取消在途搜索且迟到结果不能回填", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observed = default;
            f.Transport.Handler = async (request, token) =>
            {
                if (request.Uri.AbsolutePath.EndsWith("/api/v2/search/episodes", StringComparison.Ordinal))
                {
                    observed = token;
                    reached.TrySetResult();
                    return await release.Task.ConfigureAwait(false);
                }
                return f.DefaultResponse(request);
            };
            var search = f.ActAsync(new { context, action = "search", source = 0, title = "等待结果" });
            await reached.Task.WaitAsync(Deadline);
            await f.ActAsync(new { context, action = "close" });
            Assert.True(observed.IsCancellationRequested);
            var commands = f.Commands.Count;
            release.SetResult(f.SearchResponse());
            await search.WaitAsync(Deadline);
            Assert.Equal(commands, f.Commands.Count);
            await f.ActAsync(new { context, action = "set", key = "show", value = false });
            Assert.Equal(0, f.Saves);
        });
        TestAsync("Lua 面板失败恢复：服务异常有脱敏提示、解除 busy 后可重新搜索", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            f.Transport.Handler = (request, _) => request.Uri.AbsolutePath.EndsWith("/api/v2/search/episodes", StringComparison.Ordinal)
                ? Task.FromException<HttpResponseMessage>(new IOException("fixture-private-response-marker"))
                : Task.FromResult(f.DefaultResponse(request));
            await f.ActAsync(new { context, action = "search", source = 0, title = "失败搜索" });
            Assert.False(f.LastState.GetProperty("busy").GetBoolean());
            Assert.DoesNotContain("fixture-private-response-marker", f.LastJson);
            f.Transport.Handler = (request, _) => Task.FromResult(f.DefaultResponse(request));
            await f.ActAsync(new { context, action = "search", source = 0, title = "重试搜索" });
            Assert.Equal(1, f.LastState.GetProperty("results").GetArrayLength());
            Assert.False(f.LastState.GetProperty("busy").GetBoolean());
        });
        TestAsync("Lua 面板切来源：保留当前面板身份、清旧结果且新来源可继续搜索", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "旧来源" });
            var oldResult = f.LastState.GetProperty("resultId").GetString();
            await f.ActAsync(new { context, action = "set", key = "sourceMode", value = 1 });
            Assert.Equal(DanmakuSourceMode.DanmuApi, f.Settings.Danmaku.Source);
            Assert.Equal(context, f.Context);
            Assert.Equal(1, f.Saves);
            Assert.True(f.LastState.GetProperty("available").GetBoolean());
            Assert.Equal(0, f.LastState.GetProperty("results").GetArrayLength());
            Assert.Equal(1, f.LastState.GetProperty("sources").GetArrayLength());
            Assert.Equal(1, f.LastState.GetProperty("sources")[0].GetProperty("id").GetInt32());
            Assert.True(f.LastState.GetProperty("sourceModes").EnumerateArray().Any(mode => mode.GetProperty("id").GetInt32() == 1));
            await f.ActAsync(new { context, action = "load", resultId = oldResult, index = 1 });
            Assert.Equal(0, f.CommentRequests.Length);
            await f.ActAsync(new { context, action = "search", source = 1, title = "新来源" });
            Assert.Equal(2, f.SearchRequests.Length);
            Assert.Equal("fixture-danmaku.invalid", f.SearchRequests.Last().Uri.Host);
        });
        TestAsync("Lua 面板加载取消：同片取消解除 busy 且可以重新选择结果", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "可恢复加载" });
            var resultId = f.LastState.GetProperty("resultId").GetString();
            var first = 0;
            f.Transport.Handler = (request, _) =>
                request.Uri.AbsolutePath.StartsWith("/api/v2/comment/", StringComparison.Ordinal)
                    && Interlocked.Increment(ref first) == 1
                    ? Task.FromCanceled<HttpResponseMessage>(new CancellationToken(true))
                    : Task.FromResult(f.DefaultResponse(request));
            await f.ActAsync(new { context, action = "load", resultId, index = 1 });
            Assert.False(f.LastState.GetProperty("busy").GetBoolean());
            await f.ActAsync(new { context, action = "load", resultId, index = 1 });
            Assert.Equal(2, f.CommentRequests.Length);
            Assert.False(f.LastState.GetProperty("busy").GetBoolean());
            Assert.Equal(123L, f.Session.DandanEpisode!.EpisodeId);
        });
        TestAsync("Lua 面板编辑搜索草稿：取消在途请求并废弃旧结果编号", async () =>
        {
            using var f = new PanelFixture();
            await f.OpenAsync();
            var context = f.Context;
            await f.ActAsync(new { context, action = "search", source = 0, title = "旧匹配方式" });
            var resultId = f.LastState.GetProperty("resultId").GetString();
            await f.ActAsync(new { context, action = "cancelSearch" });
            Assert.Equal(0, f.LastState.GetProperty("results").GetArrayLength());
            await f.ActAsync(new { context, action = "load", resultId, index = 1 });
            Assert.Equal(0, f.CommentRequests.Length);
            var pendingResult = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            f.Transport.Handler = async (request, cancellation) =>
            {
                if (request.Uri.AbsolutePath.EndsWith("/api/v2/search/episodes", StringComparison.Ordinal))
                {
                    token = cancellation;
                    reached.TrySetResult();
                    return await pendingResult.Task.ConfigureAwait(false);
                }
                return f.DefaultResponse(request);
            };
            var pending = f.ActAsync(new { context, action = "search", source = 0, title = "正在输入" });
            await reached.Task.WaitAsync(Deadline);
            await f.ActAsync(new { context, action = "cancelSearch" });
            Assert.True(token.IsCancellationRequested);
            var commands = f.Commands.Count;
            pendingResult.SetResult(f.SearchResponse());
            await pending.WaitAsync(Deadline);
            Assert.Equal(commands, f.Commands.Count);
            Assert.False(f.LastState.GetProperty("busy").GetBoolean());
            Assert.Equal(0, f.LastState.GetProperty("results").GetArrayLength());
        });
        TestAsync("Lua 面板并发：切来源后旧加载成功或失败不能清掉新搜索 busy", async () =>
        {
            foreach (var fail in new[] { false, true })
            {
                using var f = new PanelFixture();
                await f.OpenAsync();
                var context = f.Context;
                await f.ActAsync(new { context, action = "search", source = 0, title = "旧来源" });
                var resultId = f.LastState.GetProperty("resultId").GetString();
                var loadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var loading = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                var searchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var searching = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                var gateSearch = false;
                f.Transport.Handler = async (request, _) =>
                {
                    if (request.Uri.AbsolutePath.StartsWith("/api/v2/comment/", StringComparison.Ordinal))
                    {
                        loadEntered.TrySetResult();
                        return await loading.Task.ConfigureAwait(false);
                    }
                    if (request.Uri.AbsolutePath.EndsWith("/api/v2/search/episodes", StringComparison.Ordinal) && gateSearch)
                    {
                        searchEntered.TrySetResult();
                        return await searching.Task.ConfigureAwait(false);
                    }
                    return f.DefaultResponse(request);
                };
                var oldLoad = f.ActAsync(new { context, action = "load", resultId, index = 1 });
                await loadEntered.Task.WaitAsync(Deadline);
                Assert.True(f.LastState.GetProperty("busy").GetBoolean());
                await f.ActAsync(new { context, action = "set", key = "sourceMode", value = 1 });
                gateSearch = true;
                // 新搜索在单并发 HTTP 通道外先置 busy，再排队等旧请求释放；旧加载晚到完成时正落在新搜索 busy 期间。
                var newSearch = f.ActAsync(new { context, action = "search", source = 1, title = "新来源" });
                Assert.True(f.LastState.GetProperty("busy").GetBoolean());
                var commandCount = f.Commands.Count;
                if (fail) loading.SetException(new IOException("old-load-private-response"));
                else loading.SetResult(f.CommentResponse());
                await oldLoad.WaitAsync(Deadline);
                await searchEntered.Task.WaitAsync(Deadline);
                Assert.Equal(commandCount, f.Commands.Count);
                Assert.True(f.LastState.GetProperty("busy").GetBoolean());
                searching.SetResult(f.SearchResponse());
                await newSearch.WaitAsync(Deadline);
                Assert.False(f.LastState.GetProperty("busy").GetBoolean());
            }
        });
        TestAsync("Lua 面板在途换片或换连接：晚到成功和失败均不能改写新状态", async () =>
        {
            foreach (var reason in new[] { "playback", "connection" })
                foreach (var fail in new[] { false, true })
                {
                    using var f = new PanelFixture();
                    await f.OpenAsync();
                    var context = f.Context;
                    var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    f.Transport.Handler = async (request, _) =>
                    {
                        if (request.Uri.AbsolutePath.EndsWith("/api/v2/search/episodes", StringComparison.Ordinal))
                        {
                            reached.TrySetResult();
                            return await release.Task.ConfigureAwait(false);
                        }
                        return f.DefaultResponse(request);
                    };
                    var pending = f.ActAsync(new { context, action = "search", source = 0, title = "旧片" });
                    await reached.Task.WaitAsync(Deadline);
                    if (reason == "playback") f.SwitchPlayback();
                    else f.ChangeConnection();
                    var count = f.Commands.Count;
                    if (fail) release.SetException(new IOException("late-private-response"));
                    else release.SetResult(f.SearchResponse());
                    await pending.WaitAsync(Deadline);
                    Assert.Equal(count, f.Commands.Count, reason + "/" + fail);
                    Assert.Equal(0, f.CommentRequests.Length);
                }
        });
    }

    private static EmbyItem SeasonItem(string id, string name, DateTimeOffset premiere) => new()
    {
        Id = id,
        Type = EmbyItemType.Season,
        Name = name,
        IndexNumber = 2,
        PremiereDate = premiere
    };

    private static string QueryValue(Uri uri, string key)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index < 0 || Uri.UnescapeDataString(pair[..index]) != key) continue;
            return Uri.UnescapeDataString(pair[(index + 1)..]);
        }
        return "";
    }

    private static void TestAsync(string name, Func<Task> run) => Test(name, () => run().WaitAsync(Deadline).GetAwaiter().GetResult());
}
