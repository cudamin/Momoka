using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Mpv;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

// Match, load, and cancellation come from production. Only the UI and playback backend are substitutes.
internal sealed partial class PlayerViewModel(DandanPlayClient client, AppSettings settings, EmbySession? session = null) : IDisposable
{
    private readonly DandanPlayClient _dandanPlay = client;
    private readonly EmbySession _session = session!;
    private bool _disposed;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SyntheticPlayback _playback = new();
    private CancellationTokenSource? _danmakuLoad;
    private CancellationTokenSource? _danmakuSearch;
    private CancellationTokenSource? _danmakuStylePush;
    private int _danmakuRequest, _danmakuSearchRequest, _danmakuTransfer, _danmakuNotifiedMatchRequest;
    private (int Request, string Notice)? _danmakuMatchFailure;
    private long _danmakuSerial = 1;
    private long _danmakuPreviousSerial;
    private long? _danmakuFileGeneration;
    private readonly int _playbackAttempt = 1;
    private readonly int _interactionVersion = 1;
    private int _generation;
    private EmbyItem? _nowPlaying;
    private EmbyItem? _parent;
    private IReadOnlyList<DanmakuComment> _danmakuComments = [];
    private DandanPlayEpisode? _danmakuEpisode;
    private DandanPlayEpisode? _danmakuDanmuApiEpisode;
    private bool _danmakuFetched;
    private int _danmakuDandanCount;
    private int _danmakuDanmuApiCount;
    private double _danmakuDelay;
    private string _danmakuConnection = "";
    private string _danmuApiConnection = "";
    private string _danmakuLabel = "";
    private string _danmakuWarning = "";
    private string _danmakuSourceSummary = "";
    private IReadOnlyList<DandanPlayEpisode> _danmakuCandidates = [];
    private DanmakuSource _danmakuCandidatesSource;
    private DanmakuSourceMode _danmakuSourceMode;
    private bool _danmakuAutoMatch;
    private int _danmakuCandidatesVersion;
    private readonly Dictionary<string, (string? Title, string? Premiere)> _danmakuSeasons = [];
    private int DanmakuConnectionVersion { get; set; }
    private int DanmakuCandidatesVersion => _danmakuCandidatesVersion;
    internal AppSettings Settings { get; } = settings;
    internal bool DanmakuAvailable { get; set; } = true;
    internal bool PictureInHostWindow { get; set; } = true;
    internal bool HeadlessPlayback { get; set; }
    internal bool DanmakuShown => Settings.Danmaku.Show;
    internal DanmakuMatchStore? DanmakuMatches { get; set; }
    internal string DanmakuStatus { get; set; } = "";
    internal List<string> MatchNotices { get; } = [];
    internal int Generation { get => _generation; set => _generation = value; }
    internal int Pushes => _playback.Commands.Count(command =>
        command.Length > 2 && command[2] == MpvDanmaku.Begin);
    internal IReadOnlyList<string[]> Commands => _playback.Commands;
    internal bool Fetched => _danmakuFetched;
    internal async Task WaitForDanmakuReadyAsync()
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (_danmakuFetched || DanmakuStatus.Contains("已保存的弹幕匹配无法加载", StringComparison.Ordinal)) return;
            await Task.Delay(10).ConfigureAwait(true);
        }
        throw new TimeoutException("已保存的弹幕匹配既没有加载成功，也没有报告无法加载：" + DanmakuStatus);
    }
    internal IReadOnlyList<DanmakuComment> Applied => _danmakuComments;
    internal IReadOnlyList<DandanPlayEpisode> Candidates => _danmakuCandidates;
    internal DandanPlayEpisode? CustomEpisode => _danmakuDanmuApiEpisode;
    internal DandanPlayEpisode? DandanEpisode => _danmakuEpisode;
    internal Func<Task>? ClearHook { get; set; }
    internal Func<Task>? PresentHook
    {
        get => _playback.PresentHook;
        set => _playback.PresentHook = value;
    }
    internal List<bool> InputResetPreferences { get; } = [];
    internal void LoadedForFixture(int serial, int transfer, int count) =>
        DanmakuScriptLoaded($"{serial}:{transfer}:{count.ToString(CultureInfo.InvariantCulture)}");
    internal void SwitchForFixture(EmbyItem item, EmbyItem? parent = null, bool sameWindow = false)
    {
        ResetPlaybackForFixture(item, parent, sameWindow);
        // 新起后端时脚本序号从 1 开始；同窗换片保留 0，等生产 DanmakuScriptReady 收到新序号。
        _danmakuSerial = sameWindow ? 0 : 1;
    }

    internal void HandshakeSwitchForFixture(EmbyItem item, bool sameWindow) =>
        ResetPlaybackForFixture(item, null, sameWindow);

    internal void ChangeSourceForFixture(DanmakuSourceMode mode)
    {
        Settings.Danmaku.Source = mode;
        DanmakuSettingsChanged();
    }

    internal void ChangeAutoMatchForFixture(bool value)
    {
        Settings.Danmaku.AutoMatch = value;
        DanmakuSettingsChanged();
    }

    internal void ChangeDanmakuShownForFixture(bool value)
    {
        Settings.Danmaku.Show = value;
        DanmakuSettingsChanged();
    }

    internal void ClearCommandsForFixture() => _playback.Commands.Clear();

    internal Task PushForFixtureAsync(IReadOnlyList<DanmakuComment>? comments = null)
    {
        if (comments is not null) _danmakuComments = comments;
        return PushDanmakuAsync();
    }

    private void ResetPlaybackForFixture(EmbyItem? item, EmbyItem? parent, bool sameWindow)
    {
        _playback.Generation++;
        if (sameWindow) _playback.FileGeneration++;
        else _playback.FileGeneration = 0;
        Generation++;
        _nowPlaying = item;
        _parent = parent;
        ResetDanmaku(item);
    }

    internal long SerialForFixture => _danmakuSerial;
    internal int TransferForFixture => _danmakuTransfer;
    internal long PreviousSerialForFixture => _danmakuPreviousSerial;
    internal void ReadyForFixture(long serial) => DanmakuScriptReady(serial);
    internal void ConfirmLastCommitForFixture(int count)
    {
        var commit = Commands.Last(command => command.Length > 4 && command[2] == MpvDanmaku.Commit);
        DanmakuScriptLoaded($"{commit[3]}:{commit[4]}:{count.ToString(CultureInfo.InvariantCulture)}");
    }

    internal Task MatchForFixture(EmbyItem item) => AutoMatchDanmakuAsync(item);
    internal void ChangeConnectionForFixture(string address)
    {
        Settings.Danmaku.DanmuApiBaseUrl = address;
        DanmakuSettingsChanged();
    }

    private void ResetDanmakuInput(bool preserveDraft = false) => InputResetPreferences.Add(preserveDraft);
    private void RefreshDanmakuInput() { }
    private void RefreshDanmakuHeat() { }
    private void RefreshDanmakuProperties() { }
    private void InvalidateNativeDanmakuPanel() { }
    private void RefreshNativeDanmakuPanel() { }
    private void NativeDanmakuPanelReady() { }
    private enum InfoBarSeverity { Warning }
    private Action<string, InfoBarSeverity> Noticed => (message, _) => MatchNotices.Add(message);
    private void OnPropertyChanged(string property)
    {
        _ = (_danmakuDelay, _danmakuCandidatesSource);
    }
    private Task ClearDanmakuAsync() => ClearHook?.Invoke() ?? Task.CompletedTask;
    private Task PingDanmakuAsync() => Task.CompletedTask;
    private Task PushDanmakuVisibilityAsync() => Task.CompletedTask;
    private Task PushDanmakuInputAsync() => Task.CompletedTask;
    private Task ScheduleDanmakuPushAsync() => Task.CompletedTask;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelDanmakuRequests();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private sealed class SyntheticPlayback
    {
        internal bool IsPlaying { get; } = true;
        internal bool PlayingWithSvp => false;
        internal long Generation { get; set; }
        internal long FileGeneration { get; set; }
        internal long? ActiveFileGeneration => FileGeneration;
        internal bool CanControl => true;
        internal Func<Task>? PresentHook { get; set; }
        internal List<string[]> Commands { get; } = [];
        internal Task<bool> CommandForActiveFileAsync(long generation, long? fileGeneration, params string[] arguments) =>
            generation == Generation && fileGeneration == FileGeneration ? CommandAsync(arguments) : Task.FromResult(false);
        internal Task<bool> CommandAsync(params string[] arguments)
        {
            Commands.Add(arguments);
            return arguments.Length > 2 && arguments[2] == MpvDanmaku.Begin && PresentHook is { } hook
                ? AwaitAsync(hook) : Task.FromResult(true);
        }
        private static async Task<bool> AwaitAsync(Func<Task> hook)
        {
            await hook();
            return true;
        }
    }
}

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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.True(model.InputResetPreferences.SequenceEqual(new[] { true }));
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
            var old = model.LoadDanmakuAsync(Episode);
            reached.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            model.Generation++;
            model.DanmakuStatus = "successor";
            release.SetResult();
            old.GetAwaiter().GetResult();
            Assert.Equal(0, model.Applied.Count);
            Assert.False(model.Fetched);
            Assert.Equal(0, model.Pushes);
            Assert.Equal("successor", model.DanmakuStatus);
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
            var old = model.LoadDanmakuAsync(Episode);
            reached.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            model.Generation++;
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings) { ClearHook = () => release.Task };
            var old = model.LoadDanmakuAsync(Episode);
            model.Generation++;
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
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
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings) { DanmakuAvailable = false };
            model.HandshakeSwitchForFixture(Movie("first"), sameWindow: false);
            model.ReadyForFixture(1);
            Assert.Equal(0, model.SerialForFixture);
        });
        Test("PERF-05 宿主真实推送：后台过滤期间切全屏并跨屏，首条配置采用新窗口状态", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(4));
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
            model.SetDanmakuWindowForm(false, 1080);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            model.ClearCommandsForFixture();
            using var filtering = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            var pending = model.PushForFixtureAsync(new PausedComments(model.Applied, filtering, resume));
            try
            {
                Assert.True(filtering.Wait(TimeSpan.FromSeconds(10)), "后台过滤没有读到弹幕");
                model.SetDanmakuWindowForm(true, 2160);
            }
            finally
            {
                resume.Set();
                pending.GetAwaiter().GetResult();
            }

            var begin = model.Commands.Single(command => command.Length > 5 && command[2] == MpvDanmaku.Begin);
            using var snapshot = JsonDocument.Parse(begin[5]);
            Assert.True(snapshot.RootElement.GetProperty("windowFormBig").GetBoolean(), "迟到的外观传输带回了窗口化状态");
            Assert.Equal(2160, snapshot.RootElement.GetProperty("monitorHeight").GetInt32());
            var live = model.Commands.Single(command => command.Contains(MpvDanmaku.WindowForm));
            Assert.True(model.Commands.TakeWhile(command => command != begin).Contains(live), "夹具没有在 Begin 前完成窗口切换");
            Assert.True(live.TakeLast(3).SequenceEqual(new[] { "yes", "2160",
                snapshot.RootElement.GetProperty("windowRevision").GetInt64().ToString(CultureInfo.InvariantCulture) }));
        });
        Test("弹幕窗口：集成与独占分别从画面所属窗口取得显示器", () =>
        {
            using var fixture = new DanmakuFixture(DanmakuFixture.Body(4));
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
            model.SetDanmakuWindowForm(true, 2160);
            model.SetDanmakuWindowForm(false, 0);
            model.SetDanmakuWindowForm(false, 2160);
            var updates = model.Commands.Where(command => command.Contains(MpvDanmaku.WindowForm)).ToArray();
            Assert.Equal(2, updates.Length);
            Assert.True(updates[0].TakeLast(3).SequenceEqual(new[] { "yes", "2160", "1" }));
            Assert.True(updates[1].TakeLast(3).SequenceEqual(new[] { "no", "2160", "2" }));

            model.PictureInHostWindow = false;
            model.ClearCommandsForFixture();
            model.SetDanmakuWindowForm(true, 1080);
            model.LoadDanmakuAsync(Episode).GetAwaiter().GetResult();
            Assert.False(model.Commands.Any(command => command.Contains(MpvDanmaku.WindowForm)));
            var begin = model.Commands.Single(command => command.Length > 5 && command[2] == MpvDanmaku.Begin);
            using var native = JsonDocument.Parse(begin[5]);
            Assert.False(native.RootElement.GetProperty("windowFormBig").GetBoolean());
            Assert.Equal(0, native.RootElement.GetProperty("monitorHeight").GetInt32());
        });
        Test("PERF-05 宿主真实推送：过滤与分块序列化在后台，中文不转义", () =>
        {
            using var fixture = new DanmakuFixture(ChineseBody(40000));
            using var ui = new FifoContext();
            using var model = new PlayerViewModel(fixture.Client, fixture.Settings);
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
            var chunk = model.Commands.First(command => command.Length > 5 && command[2] == MpvDanmaku.Chunk)[5];
            Assert.Contains("中文弹幕", chunk);
            Assert.DoesNotContain("\\u4E2D", chunk);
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
