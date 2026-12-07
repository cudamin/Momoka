using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Mpv;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        RegisterParser();
        RegisterPanel();
        return Run();
    }

    private static void RegisterParser()
    {
        var context = new string('a', 32);
        Test("Lua 面板解析：克隆设置值供 JsonDocument 释放后使用", () =>
        {
            var parsed = MpvDanmaku.ParsePanelRequest(JsonSerializer.Serialize(new { context, action = "set", key = "fontFamily", value = "匿名字体" }));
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
            JsonSerializer.Serialize(new { context, action = "load", resultId = context, index = 0 }),
            JsonSerializer.Serialize(new { context, action = "load", resultId = "bad-id", index = 1 })
        })
            Test("Lua 面板解析：拒绝非法或越界信封 " + payload[..Math.Min(80, payload.Length)], () =>
                Assert.Null(MpvDanmaku.ParsePanelRequest(payload)));
    }

    private static void RegisterPanel()
    {
        TestAsync("Lua 面板打开：白名单状态、搜索初值与字体送到视频窗口且无连接凭据", async () =>
        {
            using var vm = new PlayerViewModel();
            vm.Settings.Danmaku.ProtectedDanmuApiToken = "fixture-panel-secret-marker";
            await vm.OpenForFixtureAsync();
            var state = vm.LastState;
            Assert.Equal(32, vm.Context.Length);
            Assert.True(vm.Commands.Any(command => command[1] == "momoka-danmaku-panel-state"
                && JsonSerializer.Deserialize<JsonElement>(command[2]).GetProperty("open").GetBoolean()));
            Assert.True(state.GetProperty("available").GetBoolean());
            Assert.Equal("匿名作品", state.GetProperty("defaults").GetProperty("title").GetString());
            Assert.Equal("765", state.GetProperty("defaults").GetProperty("tmdb").GetString());
            Assert.Contains("匿名字体", vm.LastJson);
            Assert.DoesNotContain("fixture-panel-secret-marker", vm.LastJson);
            Assert.DoesNotContain("fixture-danmaku.invalid", vm.LastJson);
            Assert.DoesNotContain("protectedDanmuApiToken", vm.LastJson);
            Assert.DoesNotContain("danmuApiBaseUrl", vm.LastJson);
        });
        TestAsync("Lua 面板设置：显示、字号与屏蔽词实际交给偏好保存边界并回传", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "set", key = "show", value = false });
            await vm.ActForFixtureAsync(new { context, action = "set", key = "fontSize", value = 48 });
            await vm.ActForFixtureAsync(new { context, action = "set", key = "blockedWords", value = "匿名,屏蔽" });
            Assert.Equal(3, vm.Saves);
            Assert.False(vm.Settings.Danmaku.Show);
            Assert.Equal(48d, vm.Settings.Danmaku.FontSize);
            Assert.Equal("匿名,屏蔽", vm.Settings.Danmaku.BlockedWords);
            Assert.Equal(context, vm.Context);
            Assert.False(vm.LastState.GetProperty("open").GetBoolean());
            Assert.Equal(48d, vm.LastState.GetProperty("preferences").GetProperty("fontSize").GetDouble());
        });
        TestAsync("Lua 面板首开：等待当前文件握手后只向同一文件补开菜单", async () =>
        {
            using var vm = new PlayerViewModel();
            vm.SetSerialForFixture(0);
            await vm.OpenForFixtureAsync();
            Assert.Equal(1, vm.Pings);
            Assert.False(vm.Commands.Any(command => JsonSerializer.Deserialize<JsonElement>(command[2]).GetProperty("open").GetBoolean()));
            vm.SetSerialForFixture(7);
            vm.ReadyForFixture();
            Assert.True(vm.LastState.GetProperty("open").GetBoolean());
            Assert.Equal(7L, vm.LastState.GetProperty("serial").GetInt64());
            using var switched = new PlayerViewModel();
            switched.SetSerialForFixture(0);
            await switched.OpenForFixtureAsync();
            switched.SwitchFileForFixture();
            switched.SetSerialForFixture(8);
            switched.ReadyForFixture();
            Assert.False(switched.Commands.Any(command => JsonSerializer.Deserialize<JsonElement>(command[2]).GetProperty("open").GetBoolean()));
        });
        TestAsync("Lua 面板设置：未知字段、错误类型与非法数值不能写盘", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "set", key = "danmuApiBaseUrl", value = "https://foreign.invalid" });
            await vm.ActForFixtureAsync(new { context, action = "set", key = "show", value = "false" });
            await vm.ActForFixtureAsync(new { context, action = "set", key = "fontSize", value = "large" });
            Assert.Equal(0, vm.Saves);
            Assert.Equal(36d, vm.Settings.Danmaku.FontSize);
            Assert.True(vm.Settings.Danmaku.Show);
        });
        TestAsync("Lua 面板搜索加载：结果编号只解析到宿主持有的来源和对象", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 1, title = "匿名搜索", episode = "2", season = "1", airDate = "2020" });
            var call = vm.Searches.Single();
            Assert.Equal(DanmakuSource.DanmuApi, call.Source);
            Assert.Equal("匿名搜索", call.Title);
            Assert.Equal("2", call.Episode);
            Assert.Equal(1, call.Season);
            Assert.Equal(new DanmakuAirDate(2020), call.AirDate);
            var resultId = vm.LastState.GetProperty("resultId").GetString();
            Assert.Equal(1, vm.LastState.GetProperty("results").GetArrayLength());
            await vm.ActForFixtureAsync(new { context, action = "load", resultId, index = 1, source = 0, episodeId = 9999 });
            Assert.Equal(1, vm.Loads.Count);
            Assert.True(ReferenceEquals(vm.NextResults[0], vm.Loads[0].Episode));
            Assert.Equal(DanmakuSource.DanmuApi, vm.Loads[0].Source);
        });
        TestAsync("Lua 面板匹配：电影 TMDB 查询不发送集数和季，标题模式不补编号", async () =>
        {
            using var vm = new PlayerViewModel { DanmakuSearchIsMovie = true };
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "匿名电影", episode = "3", season = "2", tmdb = "123" });
            var tmdb = vm.Searches.Single();
            Assert.Equal(new DandanPlayTmdbId(123, true), tmdb.Tmdb);
            Assert.True(string.IsNullOrEmpty(tmdb.Episode));
            Assert.Null(tmdb.Season);
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "匿名电影", tmdb = "" });
            Assert.Null(vm.Searches.Last().Tmdb);
        });
        TestAsync("Lua 面板恢复：重置外观保留开关、来源与屏蔽词", async () =>
        {
            using var vm = new PlayerViewModel();
            vm.Settings.Danmaku.FontSize = 50;
            vm.Settings.Danmaku.Show = false;
            vm.Settings.Danmaku.BlockedWords = "保留";
            await vm.OpenForFixtureAsync();
            await vm.ActForFixtureAsync(new { context = vm.Context, action = "restore" });
            Assert.Equal(36d, vm.Settings.Danmaku.FontSize);
            Assert.False(vm.Settings.Danmaku.Show);
            Assert.Equal("保留", vm.Settings.Danmaku.BlockedWords);
            Assert.Equal(DanmakuSourceMode.Both, vm.Settings.Danmaku.Source);
            Assert.Equal(1, vm.Saves);
        });
        TestAsync("Lua 面板匹配方式：空 TMDB 提示零请求，片名模式忽略残留编号", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "匿名作品", matchMode = "tmdb", tmdb = "" });
            Assert.Equal(0, vm.Searches.Count);
            Assert.Contains("TMDB", vm.LastState.GetProperty("status").GetString());
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "匿名作品", matchMode = "title", tmdb = "123" });
            Assert.Equal(1, vm.Searches.Count);
            Assert.Null(vm.Searches.Single().Tmdb);
        });
        TestAsync("Lua 面板归属：重新打开、换片和改连接后旧动作均无效", async () =>
        {
            foreach (var reason in new[] { "reopen", "playback", "file", "connection", "unavailable" })
            {
                using var vm = new PlayerViewModel();
                await vm.OpenForFixtureAsync();
                var old = vm.Context;
                if (reason == "reopen") await vm.OpenForFixtureAsync();
                else if (reason == "playback") vm.SwitchForFixture();
                else if (reason == "file") vm.SwitchFileForFixture();
                else if (reason == "connection") vm.ChangeConnectionForFixture();
                else vm.DanmakuAvailable = false;
                await vm.ActForFixtureAsync(new { context = old, action = "set", key = "show", value = false });
                await vm.ActForFixtureAsync(new { context = old, action = "search", source = 0, title = "旧作品" });
                Assert.Equal(0, vm.Saves, reason);
                Assert.Equal(0, vm.Searches.Count, reason);
            }
        });
        TestAsync("Lua 面板旧结果：新搜索替换快照，旧 resultId 不得加载", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "第一份" });
            var old = vm.LastState.GetProperty("resultId").GetString();
            vm.NextResults = [new(456, "第二份", "第二集")];
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "第二份" });
            await vm.ActForFixtureAsync(new { context, action = "load", resultId = old, index = 1 });
            Assert.Equal(0, vm.Loads.Count);
            await vm.ActForFixtureAsync(new { context, action = "load", resultId = vm.LastState.GetProperty("resultId").GetString(), index = 1 });
            Assert.Equal(456L, vm.Loads.Single().Episode.EpisodeId);
        });
        TestAsync("Lua 面板自动候选迟到：刷新接收当前候选并保留来源身份", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            vm.DanmakuCandidates = [new(678, "迟到候选", "第 3 集")];
            vm.DanmakuCandidatesSource = DanmakuSource.DanmuApi;
            vm.DanmakuCandidatesVersion++;
            vm.RefreshForFixture();
            Assert.Equal(1, vm.LastState.GetProperty("results").GetArrayLength());
            await vm.ActForFixtureAsync(new { context = vm.Context, action = "load", resultId = vm.LastState.GetProperty("resultId").GetString(), index = 1 });
            Assert.Equal(678L, vm.Loads.Single().Episode.EpisodeId);
            Assert.Equal(DanmakuSource.DanmuApi, vm.Loads.Single().Source);
        });
        TestAsync("Lua 面板关闭：取消在途搜索且迟到结果不能回填", async () =>
        {
            using var vm = new PlayerViewModel();
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<IReadOnlyList<PlayerViewModel.DanmakuSourceSearch>>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observed = default;
            vm.SearchBoundary = (_, token) => { observed = token; reached.TrySetResult(); return release.Task; };
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            var search = vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "等待结果" });
            await reached.Task.WaitAsync(Deadline);
            await vm.ActForFixtureAsync(new { context, action = "close" });
            Assert.True(observed.IsCancellationRequested);
            var commands = vm.Commands.Count;
            release.SetResult([new(DanmakuSource.DandanPlay, new(vm.NextResults, false))]);
            await search.WaitAsync(Deadline);
            Assert.Equal(commands, vm.Commands.Count);
            await vm.ActForFixtureAsync(new { context, action = "set", key = "show", value = false });
            Assert.Equal(0, vm.Saves);
        });
        TestAsync("Lua 面板失败恢复：服务异常有脱敏提示、解除 busy 后可重新搜索", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            vm.SearchBoundary = (_, _) => throw new IOException("fixture-private-response-marker");
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "失败搜索" });
            Assert.False(vm.LastState.GetProperty("busy").GetBoolean());
            Assert.DoesNotContain("fixture-private-response-marker", vm.LastJson);
            vm.SearchBoundary = null;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "重试搜索" });
            Assert.Equal(1, vm.LastState.GetProperty("results").GetArrayLength());
            Assert.False(vm.LastState.GetProperty("busy").GetBoolean());
        });
        TestAsync("Lua 面板切来源：保留当前面板身份、清旧结果且新来源可继续搜索", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "旧来源" });
            var oldResult = vm.LastState.GetProperty("resultId").GetString();
            await vm.ActForFixtureAsync(new { context, action = "set", key = "sourceMode", value = 1 });
            Assert.Equal(DanmakuSourceMode.DanmuApi, vm.Settings.Danmaku.Source);
            Assert.Equal(context, vm.Context);
            Assert.Equal(1, vm.Saves);
            Assert.True(vm.LastState.GetProperty("available").GetBoolean());
            Assert.Equal(0, vm.LastState.GetProperty("results").GetArrayLength());
            Assert.Equal(1, vm.LastState.GetProperty("sources").GetArrayLength());
            Assert.Equal(1, vm.LastState.GetProperty("sources")[0].GetProperty("id").GetInt32());
            Assert.True(vm.LastState.GetProperty("sourceModes").EnumerateArray().Any(mode => mode.GetProperty("id").GetInt32() == 1));
            await vm.ActForFixtureAsync(new { context, action = "load", resultId = oldResult, index = 1 });
            Assert.Equal(0, vm.Loads.Count);
            await vm.ActForFixtureAsync(new { context, action = "search", source = 1, title = "新来源" });
            Assert.Equal(2, vm.Searches.Count);
            Assert.Equal(DanmakuSource.DanmuApi, vm.Searches.Last().Source);
        });
        TestAsync("Lua 面板加载取消：同片取消解除 busy 且可以重新选择结果", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "可恢复加载" });
            var resultId = vm.LastState.GetProperty("resultId").GetString();
            vm.LoadBoundary = (_, _) => Task.FromCanceled(new CancellationToken(true));
            await vm.ActForFixtureAsync(new { context, action = "load", resultId, index = 1 });
            Assert.False(vm.LastState.GetProperty("busy").GetBoolean());
            vm.LoadBoundary = null;
            await vm.ActForFixtureAsync(new { context, action = "load", resultId, index = 1 });
            Assert.Equal(2, vm.Loads.Count);
            Assert.False(vm.LastState.GetProperty("busy").GetBoolean());
        });
        TestAsync("Lua 面板编辑搜索草稿：取消在途请求并废弃旧结果编号", async () =>
        {
            using var vm = new PlayerViewModel();
            await vm.OpenForFixtureAsync();
            var context = vm.Context;
            await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "旧匹配方式" });
            var resultId = vm.LastState.GetProperty("resultId").GetString();
            await vm.ActForFixtureAsync(new { context, action = "cancelSearch" });
            Assert.Equal(0, vm.LastState.GetProperty("results").GetArrayLength());
            await vm.ActForFixtureAsync(new { context, action = "load", resultId, index = 1 });
            Assert.Equal(0, vm.Loads.Count);
            var pendingResult = new TaskCompletionSource<IReadOnlyList<PlayerViewModel.DanmakuSourceSearch>>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            vm.SearchBoundary = (_, cancellation) => { token = cancellation; return pendingResult.Task; };
            var pending = vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "正在输入" });
            await vm.ActForFixtureAsync(new { context, action = "cancelSearch" });
            Assert.True(token.IsCancellationRequested);
            var commands = vm.Commands.Count;
            pendingResult.SetResult([new(DanmakuSource.DandanPlay, new(vm.NextResults, false))]);
            await pending.WaitAsync(Deadline);
            Assert.Equal(commands, vm.Commands.Count);
            Assert.False(vm.LastState.GetProperty("busy").GetBoolean());
            Assert.Equal(0, vm.LastState.GetProperty("results").GetArrayLength());
        });
        TestAsync("Lua 面板并发：切来源后旧加载成功或失败不能清掉新搜索 busy", async () =>
        {
            foreach (var fail in new[] { false, true })
            {
                using var vm = new PlayerViewModel();
                await vm.OpenForFixtureAsync();
                var context = vm.Context;
                await vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "旧来源" });
                var resultId = vm.LastState.GetProperty("resultId").GetString();
                var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var searching = new TaskCompletionSource<IReadOnlyList<PlayerViewModel.DanmakuSourceSearch>>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.LoadBoundary = (_, _) => loading.Task;
                var oldLoad = vm.ActForFixtureAsync(new { context, action = "load", resultId, index = 1 });
                Assert.True(vm.LastState.GetProperty("busy").GetBoolean());
                await vm.ActForFixtureAsync(new { context, action = "set", key = "sourceMode", value = 1 });
                vm.SearchBoundary = (_, _) => searching.Task;
                var newSearch = vm.ActForFixtureAsync(new { context, action = "search", source = 1, title = "新来源" });
                Assert.True(vm.LastState.GetProperty("busy").GetBoolean());
                var commandCount = vm.Commands.Count;
                if (fail) loading.SetException(new IOException("old-load-private-response"));
                else loading.SetResult();
                await oldLoad.WaitAsync(Deadline);
                Assert.Equal(commandCount, vm.Commands.Count);
                Assert.True(vm.LastState.GetProperty("busy").GetBoolean());
                searching.SetResult([new(DanmakuSource.DanmuApi, new(vm.NextResults, false))]);
                await newSearch.WaitAsync(Deadline);
                Assert.False(vm.LastState.GetProperty("busy").GetBoolean());
            }
        });
        TestAsync("Lua 面板在途换片或换连接：晚到成功和失败均不能改写新状态", async () =>
        {
            foreach (var reason in new[] { "playback", "connection" })
                foreach (var fail in new[] { false, true })
                {
                    using var vm = new PlayerViewModel();
                    var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var release = new TaskCompletionSource<IReadOnlyList<PlayerViewModel.DanmakuSourceSearch>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    vm.SearchBoundary = (_, _) => { reached.TrySetResult(); return release.Task; };
                    await vm.OpenForFixtureAsync();
                    var context = vm.Context;
                    var pending = vm.ActForFixtureAsync(new { context, action = "search", source = 0, title = "旧片" });
                    await reached.Task.WaitAsync(Deadline);
                    if (reason == "playback") vm.SwitchForFixture();
                    else vm.ChangeConnectionForFixture();
                    var count = vm.Commands.Count;
                    if (fail) release.SetException(new IOException("late-private-response"));
                    else release.SetResult([new(DanmakuSource.DandanPlay, new(vm.NextResults, false))]);
                    await pending.WaitAsync(Deadline);
                    Assert.Equal(count, vm.Commands.Count, reason + "/" + fail);
                    Assert.Equal(0, vm.Loads.Count);
                }
        });
    }

    private static void TestAsync(string name, Func<Task> run) => Test(name, () => run().WaitAsync(Deadline).GetAwaiter().GetResult());
}
