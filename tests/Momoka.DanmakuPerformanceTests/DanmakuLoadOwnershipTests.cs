using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Mpv;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DanmakuLoadOwnershipTests
{
    private static readonly DandanPlayEpisode Episode = new(7, "fixture", "first");
    private static EmbyItem Movie(string name) =>
        new() { Id = name, Name = name, Type = EmbyItemType.Movie, ProductionYear = 2025 };
    internal static void Register()
    {
        Test("PERF-05 宿主真实加载方法：同片重选保稿参数送达输入边界", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings) { HeadlessPlayback = true };
            model.Session.Draft = "未发送草稿";
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.Equal("未发送草稿", model.Session.Draft);
            var inputStates = model.Host.Commands.OfType<DanmakuCommand.InputState>().ToArray();
            Assert.True(inputStates.Length > 0, "同片重选必须把输入状态送到输入边界");
            foreach (var state in inputStates)
                Assert.True(state.PreserveDraft, "同片重选必须把保稿标记送到输入边界");
            Assert.Equal(40, model.Applied.Count);
            Assert.Equal(1, model.Pushes);
            model.ConfirmLastCommitForFixture(40);
            Assert.True(model.DanmakuStatus.StartsWith("弹弹play · 已加载 40 条弹幕 · fixture", StringComparison.Ordinal),
                "长片名之前应先看到实际来源和已加载条数：" + model.DanmakuStatus);
        });
        Test("PERF-05 宿主真实加载方法：缓存迟到结果不应用到换片后的 UI", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40000, 300));
            fixture.WarmAsync().GetAwaiter().GetResult();
            fixture.Transport.Forbid = true;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Credentials.BeforeReturn = async _ => { reached.TrySetResult(); await release.Task.ConfigureAwait(false); };
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            var old = model.LoadDanmakuAsync(Episode);
            reached.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            model.InvalidatePlayback();
            var status = model.DanmakuStatus;
            release.SetResult();
            old.GetAwaiter().GetResult();
            Assert.Equal(0, model.Applied.Count);
            Assert.False(model.Fetched);
            Assert.Equal(0, model.Pushes);
            Assert.Equal(status, model.DanmakuStatus);
            Assert.Equal(1, fixture.Transport.Requests);
        });
        Test("PERF-05 宿主真实加载方法：新请求取消旧后台读，旧结果/错误不覆盖新播放", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.WarmAsync().GetAwaiter().GetResult();
            fixture.Transport.Forbid = true;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            fixture.Credentials.BeforeReturn = async _ =>
            {
                if (Interlocked.Increment(ref reads) == 1) { reached.TrySetResult(); await release.Task.ConfigureAwait(false); }
            };
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            var old = model.LoadDanmakuAsync(Episode);
            reached.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            model.InvalidatePlayback();
            var next = model.LoadDanmakuAsync(Episode with { EpisodeTitle = "successor" });
            release.SetResult();
            Task.WhenAll(old, next).GetAwaiter().GetResult();
            Assert.Equal(40, model.Applied.Count);
            Assert.True(model.Fetched);
            Assert.Equal(1, model.Pushes);
            Assert.DoesNotContain("超时", model.DanmakuStatus);
            Assert.Equal(1, fixture.Transport.Requests);
        });
        Test("PERF-05 宿主真实加载方法：功能收起时迟到缓存不应用，不借用下一次可用性", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.WarmAsync().GetAwaiter().GetResult();
            fixture.Transport.Forbid = true;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Credentials.BeforeReturn = async _ => { reached.TrySetResult(); await release.Task.ConfigureAwait(false); };
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            var old = model.LoadDanmakuAsync(Episode);
            reached.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            model.DanmakuAvailable = false;
            release.SetResult();
            old.GetAwaiter().GetResult();
            Assert.Equal(0, model.Applied.Count);
            Assert.False(model.Fetched);
            Assert.Equal(0, model.Pushes);
            fixture.Credentials.BeforeReturn = null;
            model.DanmakuAvailable = true;
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.Equal(40, model.Applied.Count);
            Assert.Equal(1, model.Pushes);
            Assert.Equal(1, fixture.Transport.Requests);
        });
        Test("PERF-05 宿主真实加载方法：清空边界迟到后不开始旧缓存读", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings) { ClearHook = () => release.Task };
            var old = model.LoadDanmakuAsync(Episode);
            model.InvalidatePlayback();
            release.SetResult();
            old.GetAwaiter().GetResult();
            Assert.Equal(0, fixture.Credentials.Calls);
            Assert.Equal(0, fixture.Transport.Requests);
            Assert.Equal(0, model.Pushes);
        });
        Test("弹幕握手：同窗换片丢弃旧文件序号，新序号到达后才接受", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.Settings.Danmaku.AutoMatch = false;
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            model.SwitchForFixture(Movie("first"));
            model.ReadyForFixture(1);
            Assert.Equal(1, model.SerialForFixture);

            // 同一只 mpv 实例换片：旧文件在 start-file 之前的 ping 回执序号是 1，必须丢弃。
            model.HandshakeSwitchForFixture(Movie("second"), sameWindow: true);
            model.ReadyForFixture(1);
            Assert.Equal(0, model.SerialForFixture);
            model.ReadyForFixture(2);
            Assert.Equal(2, model.SerialForFixture);
            Assert.Equal(2, model.PreviousSerialForFixture);
        });
        Test("弹幕握手：较当前更小的迟到序号不回退图层", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.Settings.Danmaku.AutoMatch = false;
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            model.SwitchForFixture(Movie("first"));
            model.ReadyForFixture(2);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.Equal(2, model.SerialForFixture);
            Assert.Equal(1, model.Pushes);

            // 新文件序号已到 2，换片窗口里迟到的 1 不能再把图层拨回去重推一遍。
            model.ReadyForFixture(1);
            Assert.Equal(2, model.SerialForFixture);
            Assert.Equal(1, model.Pushes);
        });
        Test("弹幕握手：新起后端从 1 重新开始，不被上一条播放的序号挡住", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.Settings.Danmaku.AutoMatch = false;
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            model.SwitchForFixture(Movie("first"));
            model.ReadyForFixture(3);
            Assert.Equal(3, model.PreviousSerialForFixture);

            // 新实例的文件代次从 0 开始：上一文件的序号不能留到这一条播放。
            model.HandshakeSwitchForFixture(Movie("second"), sameWindow: false);
            Assert.Equal(0, model.PreviousSerialForFixture);
            model.ReadyForFixture(1);
            Assert.Equal(1, model.SerialForFixture);
        });
        Test("弹幕握手：重复 ready 只补可见性，不重复推送整库", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.Settings.Danmaku.AutoMatch = false;
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            model.SwitchForFixture(Movie("first"));
            model.ReadyForFixture(1);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.Equal(1, model.Pushes);

            // file-loaded 与 ping 回执连着到：图层已经是这一代，不重发 begin/chunk/commit。
            model.ReadyForFixture(1);
            Assert.Equal(1, model.Pushes);
            Assert.Equal(1, model.SerialForFixture);
        });
        Test("弹幕握手：功能收起时 ready 不建立图层序号", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(40));
            fixture.Settings.Danmaku.AutoMatch = false;
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings) { DanmakuAvailable = false };
            model.HandshakeSwitchForFixture(Movie("first"), sameWindow: false);
            model.ReadyForFixture(1);
            Assert.Equal(0, model.SerialForFixture);
        });
        Test("PERF-05 宿主真实推送：后台过滤期间切全屏并跨屏，首条配置采用新窗口状态", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(4));
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            model.Session.SetWindowForm(false, 1080);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            model.ClearCommandsForFixture();
            using var filtering = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            var pending = model.PushForFixtureAsync(new PausedComments(model.Applied, filtering, resume));
            try
            {
                Assert.True(filtering.Wait(TimeSpan.FromSeconds(10)), "后台过滤没有读到弹幕");
                model.Session.SetWindowForm(true, 2160);
            }
            finally
            {
                resume.Set();
                pending.GetAwaiter().GetResult();
            }

            var commands = model.Host.Commands;
            var begin = commands.OfType<DanmakuCommand.Begin>().Single();
            Assert.True(begin.Options.WindowFormBig, "迟到的外观传输带回了窗口化状态");
            Assert.Equal(2160, begin.Options.MonitorHeight);
            var live = commands.OfType<DanmakuCommand.WindowForm>().Single();
            Assert.True(commands.TakeWhile(command => !ReferenceEquals(command, begin)).Any(command => ReferenceEquals(command, live)),
                "夹具没有在 Begin 前完成窗口切换");
            Assert.True(live.Big);
            Assert.Equal(2160, live.MonitorHeight);
            Assert.Equal(begin.Options.WindowRevision, live.Revision);
        });
        Test("弹幕窗口：集成与独占分别从画面所属窗口取得显示器", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(4));
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            model.Session.SetWindowForm(true, 2160);
            model.Session.SetWindowForm(false, 0);
            model.Session.SetWindowForm(false, 2160);
            var updates = model.Host.Commands.OfType<DanmakuCommand.WindowForm>().ToArray();
            Assert.Equal(2, updates.Length);
            Assert.True(updates[0] is { Big: true, MonitorHeight: 2160, Revision: 1 });
            Assert.True(updates[1] is { Big: false, MonitorHeight: 2160, Revision: 2 });

            model.PictureInHostWindow = false;
            model.ClearCommandsForFixture();
            model.Session.SetWindowForm(true, 1080);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.False(model.Host.Commands.Any(command => command is DanmakuCommand.WindowForm));
            var begin = model.Host.Commands.OfType<DanmakuCommand.Begin>().Single();
            Assert.False(begin.Options.WindowFormBig);
            Assert.Equal(0, begin.Options.MonitorHeight);
        });
        Test("PERF-05 宿主真实推送：过滤与分块序列化在后台，中文不转义", () =>
        {
            using var fixture = new DanmakuFixture(ChineseBody(40000));
            using var ui = new FifoContext();
            using var model = new DanmakuSessionTestFixture(fixture.Client, fixture.Settings);
            var sample = ui.InvokeAsync(async () =>
            {
                await model.LoadDanmakuAsync(Episode);
                model.ClearCommandsForFixture();
                var watch = Stopwatch.StartNew();
                var marker = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                var markerBeforeCompletion = false;
                var finished = false;
                ui.Post(_ => { markerBeforeCompletion = !finished; marker.SetResult(watch.Elapsed.TotalMilliseconds); }, null);
                var pending = model.PushForFixtureAsync();
                var completedAtReturn = pending.IsCompleted;
                await pending;
                finished = true;
                return (CompletedAtReturn: completedAtReturn, MarkerBeforeCompletion: markerBeforeCompletion,
                    MarkerMs: await marker.Task, TotalMs: watch.Elapsed.TotalMilliseconds);
            }).GetAwaiter().GetResult();
            Assert.False(sample.CompletedAtReturn, "推送调用返回前不能同步扫完四万条弹幕。");
            Assert.True(sample.MarkerBeforeCompletion, "推送期间的 UI FIFO 标记被后台过滤堵住。");
            var chunk = model.Host.Commands.OfType<DanmakuCommand.Chunk>().First();
            var payload = MpvDanmakuWire.Translate(chunk)[5];
            Assert.Contains("中文弹幕", payload);
            Assert.DoesNotContain("\\u4E2D", payload);
        });
    }

    private sealed class PausedComments(IReadOnlyList<DanmakuComment> source,
        ManualResetEventSlim filtering, ManualResetEventSlim resume) : IReadOnlyList<DanmakuComment>
    {
        public int Count => source.Count;
        public DanmakuComment this[int index] => source[index];
        public IEnumerator<DanmakuComment> GetEnumerator()
        {
            filtering.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("等待测试放行弹幕过滤超时");
            return source.GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static byte[] ChineseBody(int count)
    {
        using var memory = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memory))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("success", true);
            writer.WriteNumber("errorCode", 0);
            writer.WriteStartArray("comments");
            for (var index = 0; index < count; index++)
            {
                writer.WriteStartObject();
                writer.WriteString("p", (index / 40d).ToString(CultureInfo.InvariantCulture) + ",1,16777215,fixture");
                writer.WriteString("m", index == 0 ? "中文弹幕" : "测试" + index);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return memory.ToArray();
    }
}
