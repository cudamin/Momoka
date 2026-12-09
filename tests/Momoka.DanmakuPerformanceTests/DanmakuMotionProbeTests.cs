using System.Text.Json;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DanmakuMotionProbeTests
{
    internal static void Register()
    {
        Test("运动实屏探针：真实宿主流程写准备/采样QPC回执且清除实际像素", () =>
        {
            var handle = new Handle();
            var directory = Path.Combine(Program.OutputRoot, "motion-probe-success");
            Run(handle, directory).GetAwaiter().GetResult();
            using var ready = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "danmaku-motion-ready.json")));
            Assert.Equal(Environment.ProcessId, ready.RootElement.GetProperty("pid").GetInt32());
            Assert.Equal(123L, ready.RootElement.GetProperty("hwnd").GetInt64());
            Assert.Equal(2, ready.RootElement.GetProperty("measurement_seconds").GetInt32());
            var capture = ready.RootElement.GetProperty("capture_rectangle_client");
            Assert.True(capture.GetProperty("y").GetInt32() >= 65, "匿名运动ROI必须避开第一行的原生标题按钮");
            Assert.True(capture.GetProperty("y").GetInt32() + capture.GetProperty("height").GetInt32() <= 125,
                "ROI只容纳第二行滚动弹幕");
            var chunk = handle.Commands.Single(command => command.Length > 2 && command[2] == MpvDanmaku.Chunk);
            using var comments = JsonDocument.Parse(chunk[5]);
            Assert.Equal(2, comments.RootElement.GetArrayLength());
            var begin = handle.Commands.Single(command => command.Length > 2 && command[2] == MpvDanmaku.Begin);
            using var appearance = JsonDocument.Parse(begin[5]);
            Assert.False(appearance.RootElement.GetProperty("scaleWithWindow").GetBoolean());
            Assert.Equal(36, appearance.RootElement.GetProperty("fontSize").GetInt32());
            using var complete = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "danmaku-motion-complete.json")));
            Assert.True(complete.RootElement.GetProperty("cleanup_verified").GetBoolean());
            Assert.True(complete.RootElement.GetProperty("started").GetProperty("qpc").GetInt64()
                <= complete.RootElement.GetProperty("ended").GetProperty("qpc").GetInt64());
            Assert.True(handle.Commands.Any(command => command.SequenceEqual(new[] { "seek", "1", "absolute+exact" })));
            Assert.False(handle.Visible);
            Assert.False(handle.Status.Paused);
            Assert.Equal(0, handle.Subscribers);
        });
        Test("运动实屏探针：360 像素高的样片仍按固定字号采第二行", () =>
        {
            var handle = new Handle();
            var directory = Path.Combine(Program.OutputRoot, "motion-probe-short-canvas");
            Run(handle, directory, videoHeight: 360).GetAwaiter().GetResult();
            using var ready = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "danmaku-motion-ready.json")));
            var capture = ready.RootElement.GetProperty("capture_rectangle_client");
            Assert.Equal(58, capture.GetProperty("y").GetInt32());
            Assert.Equal(53, capture.GetProperty("height").GetInt32());
        });
        foreach (var failure in new[] { "seek", "commit", "pixels", "stalled" })
        {
            Test("运动实屏探针：" + failure + "失败保留红项并清除图层/退订", () =>
            {
                var handle = new Handle { Fail = failure };
                var directory = Path.Combine(Program.OutputRoot, "motion-probe-failed-" + failure);
                var failed = false;
                try { Run(handle, directory).GetAwaiter().GetResult(); }
                catch (InvalidOperationException) { failed = true; }
                Assert.True(failed);
                Assert.False(handle.Visible);
                Assert.False(handle.Status.Paused);
                Assert.Equal(0, handle.Subscribers);
                Assert.True(File.Exists(Path.Combine(directory, "danmaku-motion-failed.json")));
            });
        }
        Test("运动实屏探针：准备期间取消仍独立清除图层并恢复/退订", () =>
        {
            using var canceled = new CancellationTokenSource();
            var handle = new Handle();
            var directory = Path.Combine(Program.OutputRoot, "motion-probe-cancel-ready");
            var observed = false;
            try
            {
                DanmakuMotionProbe.RunAsync(handle, new IntPtr(123), new(0, 0, 1280, 720), directory, "fixture",
                    _ => handle.Visible && handle.Position >= 1 ? 100 : 0, _ => { }, canceled.Token, (elapsed, token) =>
                    {
                        if (elapsed == TimeSpan.FromSeconds(2) && handle.Visible) canceled.Cancel();
                        token.ThrowIfCancellationRequested();
                        return Task.CompletedTask;
                    }).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { observed = true; }
            Assert.True(observed);
            Assert.False(handle.Visible);
            Assert.False(handle.Status.Paused);
            Assert.Equal(0, handle.Subscribers);
            Assert.True(handle.Commands.Any(command => command.Length > 2 && command[2] == MpvDanmaku.Clear));
            Assert.True(File.Exists(Path.Combine(directory, "danmaku-motion-ready.json")));
            Assert.False(File.Exists(Path.Combine(directory, "danmaku-motion-measure-start.json")));
            Assert.True(File.Exists(Path.Combine(directory, "danmaku-motion-failed.json")));
        });
        Test("运动实屏探针：采样起止保存只读播放同步诊断且不把未知值当关闭", () =>
        {
            var handle = new Handle();
            var directory = Path.Combine(Program.OutputRoot, "motion-probe-diagnostics");
            Run(handle, directory).GetAwaiter().GetResult();
            using var start = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "danmaku-motion-measure-start.json")));
            using var end = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "danmaku-motion-measure-end.json")));
            var first = start.RootElement.GetProperty("diagnostics_started");
            var last = end.RootElement.GetProperty("diagnostics_ended");
            var firstValues = first.GetProperty("properties");
            var lastValues = last.GetProperty("properties");
            Assert.Equal("display-vdrop", firstValues.GetProperty("video-sync").GetString());
            Assert.Equal("audio", lastValues.GetProperty("video-sync").GetString());
            Assert.Equal("yes", firstValues.GetProperty("display-sync-active").GetString());
            Assert.Equal("no", lastValues.GetProperty("display-sync-active").GetString());
            Assert.Equal("120", firstValues.GetProperty("display-fps").GetString());
            Assert.Equal("30", lastValues.GetProperty("estimated-display-fps").GetString());
            Assert.Equal("yes", firstValues.GetProperty("user-data/momoka-danmaku-cadence-active").GetString());
            Assert.Equal("no", lastValues.GetProperty("user-data/momoka-danmaku-cadence-active").GetString());
            Assert.Equal("no", firstValues.GetProperty("user-data/momoka-danmaku-cadence-blocked").GetString());
            Assert.Equal(JsonValueKind.Null, firstValues.GetProperty("user-data/momoka-danmaku-cadence-pending").ValueKind);
            Assert.Equal("no", firstValues.GetProperty("interpolation").GetString());
            Assert.Equal("", firstValues.GetProperty("vf").GetString());
            Assert.Equal("gpu-next", firstValues.GetProperty("current-vo").GetString());
            Assert.Equal("24", firstValues.GetProperty("container-fps").GetString());
            Assert.Equal("24", firstValues.GetProperty("estimated-vf-fps").GetString());
            Assert.Equal("1", firstValues.GetProperty("speed").GetString());
            Assert.Equal("1", firstValues.GetProperty("video-speed-correction").GetString());
            Assert.Equal("1", firstValues.GetProperty("audio-speed-correction").GetString());
            Assert.True(first.GetProperty("reading_ended").GetProperty("qpc").GetInt64()
                <= start.RootElement.GetProperty("started").GetProperty("qpc").GetInt64(), "起点诊断必须完成后才开始两秒采样");
            Assert.True(end.RootElement.GetProperty("ended").GetProperty("qpc").GetInt64()
                <= last.GetProperty("reading_started").GetProperty("qpc").GetInt64(), "终点诊断必须在两秒采样结束后读取");
            Assert.True(handle.PropertyReads.Count >= 30);
            Assert.True(handle.PropertyReads.All(read => !read.Paused && read.Position is 1.5 or 3.5),
                "只读诊断必须取自采样起止而非暂停或清除后");
            Assert.False(handle.Commands.Any(command => command.Length > 1 && command[0] == "set" && command[1] != "pause"));
        });
        Test("运动实屏探针：诊断查询异常仍清除图层且保留失败回执", () =>
        {
            var handle = new Handle { Fail = "diagnostic" };
            var directory = Path.Combine(Program.OutputRoot, "motion-probe-diagnostic-failed");
            var observed = false;
            try { Run(handle, directory).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { observed = true; }
            Assert.True(observed);
            Assert.False(handle.Visible);
            Assert.False(handle.Status.Paused);
            Assert.Equal(0, handle.Subscribers);
            Assert.False(File.Exists(Path.Combine(directory, "danmaku-motion-measure-start.json")));
            Assert.True(File.Exists(Path.Combine(directory, "danmaku-motion-failed.json")));
        });
        Test("运动实屏探针：错文件和错条数回执不能建立采样准备", () =>
        {
            using var canceled = new CancellationTokenSource();
            var handle = new Handle { Fail = "foreign-receipt", AfterForeignReceipt = canceled.Cancel };
            var directory = Path.Combine(Program.OutputRoot, "motion-probe-foreign-receipt");
            var observed = false;
            try
            {
                DanmakuMotionProbe.RunAsync(handle, new IntPtr(123), new(0, 0, 1280, 720), directory, "fixture",
                    _ => 0, _ => { }, canceled.Token, (_, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        return Task.CompletedTask;
                    }).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { observed = true; }
            Assert.True(observed);
            Assert.False(handle.Visible);
            Assert.Equal(0, handle.Subscribers);
            Assert.False(File.Exists(Path.Combine(directory, "danmaku-motion-ready.json")));
            Assert.False(File.Exists(Path.Combine(directory, "danmaku-motion-measure-start.json")));
            Assert.True(File.Exists(Path.Combine(directory, "danmaku-motion-failed.json")));
        });
    }

    private static Task Run(Handle handle, string directory, int videoHeight = 720) => DanmakuMotionProbe.RunAsync(handle, new IntPtr(123),
        new DanmakuMotionProbe.Rectangle(0, 0, 1280, videoHeight), directory, "fixture",
        area => handle.Fail == "pixels" ? 0 : handle.Visible && handle.Position >= 1 ? 100 : 0, _ => { },
        CancellationToken.None, (elapsed, token) =>
        {
            token.ThrowIfCancellationRequested();
            handle.Advance(elapsed);
            return Task.CompletedTask;
        });

    private sealed class Handle : IPlaybackHandle, IPlayerControl, IPlayerHostMessages
    {
        private Action<string, string>? _messages;
        internal List<string[]> Commands { get; } = [];
        internal List<(string Name, double Position, bool Paused)> PropertyReads { get; } = [];
        internal string? Fail { get; init; }
        internal Action? AfterForeignReceipt { get; init; }
        internal double Position { get; private set; }
        internal bool Visible { get; private set; }
        internal int Subscribers { get; private set; }
        internal void Advance(TimeSpan elapsed)
        {
            if (!Status.Paused && Fail != "stalled") Position += elapsed.TotalSeconds;
        }
        public bool HasControlChannel => true;
        public bool IsPaused => Status.Paused;
        public PlayerStatus Status { get; private set; } = new() { Loaded = true };
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public event Action<string, string>? HostMessageReceived
        {
            add { _messages += value; Subscribers++; }
            remove { _messages -= value; Subscribers--; }
        }
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var command = arguments.ToArray();
            Commands.Add(command);
            if (command[0] == "seek")
            {
                if (Fail == "seek") return Task.FromResult(false);
                Position = double.Parse(command[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (command[0] == "set") Status = Status with { Paused = command[2] == "yes" };
            else if (command.Length > 2)
            {
                if (command[2] == MpvDanmaku.Ping) _messages?.Invoke(MpvDanmaku.Ready, "1");
                if (command[2] == MpvDanmaku.Commit)
                {
                    if (Fail == "commit") return Task.FromResult(false);
                    Visible = true;
                    _messages?.Invoke(MpvDanmaku.Loaded, "99:900001:1");
                    _messages?.Invoke(MpvDanmaku.Loaded, "1:900001:0");
                    var chunk = Commands.Last(item => item.Length > 2 && item[2] == MpvDanmaku.Chunk);
                    using var entries = JsonDocument.Parse(chunk[5]);
                    var count = entries.RootElement.GetArrayLength();
                    if (Fail == "foreign-receipt") AfterForeignReceipt?.Invoke();
                    else _messages?.Invoke(MpvDanmaku.Loaded, "1:900001:" + count);
                }
                if (command[2] == MpvDanmaku.Clear) Visible = false;
            }
            return Task.FromResult(true);
        }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(Position);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => Task.FromResult(new PlaybackExit(PlaybackEndReason.Stopped, 0, 0, null));
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => throw new InvalidOperationException("Use acknowledged control commands");
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PropertyReads.Add((name, Position, Status.Paused));
            if (Fail == "diagnostic") throw new InvalidOperationException("匿名诊断读取失败");
            return Task.FromResult<string?>(name switch
            {
                "video-sync" => Position < 3 ? "display-vdrop" : "audio",
                "display-sync-active" or "user-data/momoka-danmaku-cadence-active" => Position < 3 ? "yes" : "no",
                "user-data/momoka-danmaku-cadence-blocked" or "interpolation" => "no",
                "display-fps" => "120",
                "estimated-display-fps" => Position < 3 ? "120" : "30",
                "vf" => "",
                "current-vo" => "gpu-next",
                "container-fps" or "estimated-vf-fps" => "24",
                "speed" or "video-speed-correction" or "audio-speed-correction" => "1",
                _ => null
            });
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
