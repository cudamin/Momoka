using System.Text.Json;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DanmakuHandoffProbeTests
{
    internal static void Register()
    {
        Test("弹幕交接探针：真实命令和一条回执覆盖播放及暂停四个生产窗口事务", () =>
        {
            var fixture = new Fixture("handoff-success");
            fixture.Run().GetAwaiter().GetResult();
            Assert.Equal(4, fixture.Transactions.Count);
            Assert.Equal("False:True,False:False,True:True,True:False", string.Join(',', fixture.Transactions));
            Assert.Equal(0, fixture.Handle.Subscribers);
            Assert.False(fixture.Handle.Visible);
            Assert.False(fixture.Handle.Status.Paused);
            using var ready = fixture.Read("00-ready");
            Assert.True(ready.RootElement.GetProperty("loaded_receipt").GetBoolean());
            Assert.Equal("1", ready.RootElement.GetProperty("native_file_serial").GetString());
            Assert.Equal(Environment.ProcessId, ready.RootElement.GetProperty("pid").GetInt32());
            Assert.Equal(123L, ready.RootElement.GetProperty("hwnd").GetInt64());
            using var complete = fixture.Read("04-complete");
            Assert.True(complete.RootElement.GetProperty("cleanup_accepted").GetBoolean());
            foreach (var sequence in Enumerable.Range(1, 4))
            {
                using var before = fixture.Read($"{sequence:D2}-before");
                using var after = fixture.Read($"{sequence:D2}-after");
                Assert.Equal(sequence, after.RootElement.GetProperty("sequence").GetInt32());
                Assert.False(after.RootElement.GetProperty("overlay_visible").GetBoolean());
            }
            var chunk = fixture.Handle.Commands.Single(command => command.Length > 2 && command[2] == MpvDanmaku.Chunk);
            using var comments = JsonDocument.Parse(chunk[5]);
            Assert.Equal(1, comments.RootElement.GetArrayLength());
            Assert.Equal(0xFF00FF, comments.RootElement[0].GetProperty("color").GetInt32());
            Assert.Equal(DanmakuHandoffProbe.FixtureText, comments.RootElement[0].GetProperty("text").GetString());
        });
        foreach (var failure in new[] { "unavailable", "commit", "window", "overlay", "pause", "geometry", "clear" })
        {
            Test("弹幕交接探针：" + failure + "不写通过且退订并保留失败回执", () =>
            {
                var fixture = new Fixture("handoff-" + failure) { Failure = failure };
                var rejected = false;
                try { fixture.Run().GetAwaiter().GetResult(); }
                catch (Exception error) when (error is InvalidOperationException or AggregateException) { rejected = true; }
                Assert.True(rejected);
                Assert.Equal(0, fixture.Handle.Subscribers);
                Assert.False(fixture.Handle.Status.Paused);
                Assert.False(Directory.Exists(fixture.Directory)
                    && Directory.EnumerateFiles(fixture.Directory, "*-complete.json").Any());
                Assert.True(failure == "geometry"
                    || Directory.EnumerateFiles(fixture.Directory, "*-failed.json").Any());
            });
        }
        Test("弹幕交接探针：错误文件和条数回执不准进入窗口事务，取消仍清除图层", () =>
        {
            var fixture = new Fixture("handoff-foreign") { Failure = "foreign" };
            using var stopping = new CancellationTokenSource();
            fixture.Handle.ForeignReceipt = stopping.Cancel;
            var rejected = false;
            try { fixture.Run(stopping.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { rejected = true; }
            Assert.True(rejected);
            Assert.Equal(0, fixture.Transactions.Count);
            Assert.Equal(0, fixture.Handle.Subscribers);
            Assert.False(fixture.Handle.Visible);
            Assert.False(File.Exists(Path.Combine(fixture.Directory, "danmaku-handoff-00-ready.json")));
        });
        Test("弹幕交接探针：实际motion末尾接入匿名素材、设置和生产SetFullscreen", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var source = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/PlayerMotionProbe.cs"));
            var start = source.IndexOf("Write(\"阶段：匿名弹幕实际全屏交接\");", StringComparison.Ordinal);
            Assert.True(start >= 0, "旧探针没有任何受控弹幕交接入口");
            var finish = source.IndexOf("            ExitCode = 0;", start, StringComparison.Ordinal);
            Assert.True(finish > start);
            var stage = source[start..finish];
            Assert.True(stage.Contains("StandalonePlaybackProbe.ValidateFixtures", StringComparison.Ordinal));
            Assert.True(stage.Contains("danmakuSettings.Enabled = true;", StringComparison.Ordinal));
            Assert.True(stage.Contains("danmakuSettings.AutoMatch = false;", StringComparison.Ordinal));
            Assert.True(stage.Contains("await DanmakuHandoffProbe.RunAsync(handle", StringComparison.Ordinal));
            Assert.True(stage.Contains("page.SetFullscreen(fullscreen);", StringComparison.Ordinal));
            Assert.True(stage.Contains("await page.WindowChange.WaitAsync", StringComparison.Ordinal));
            Assert.False(stage.Contains("window.Fullscreen =", StringComparison.Ordinal));
            Assert.True(stage.Contains("danmakuSettings.Enabled = originalEnabled;", StringComparison.Ordinal));
        });
        Test("弹幕交接探针：准备后取消保留ready与failed并恢复原暂停", () =>
        {
            var fixture = new Fixture("handoff-cancel-ready") { Failure = "cancel" };
            fixture.Handle.Status = new PlayerStatus { Loaded = true, Paused = true };
            using var stopping = new CancellationTokenSource();
            fixture.Cancel = stopping.Cancel;
            var rejected = false;
            try { fixture.Run(stopping.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { rejected = true; }
            Assert.True(rejected);
            Assert.True(fixture.Handle.Status.Paused);
            Assert.Equal(0, fixture.Handle.Subscribers);
            Assert.False(fixture.Handle.Visible);
            using var failed = fixture.Read("00-failed");
            Assert.Equal("OperationCanceledException", failed.RootElement.GetProperty("failure").GetString());
        });
    }

    private sealed class Fixture(string name)
    {
        internal string Directory { get; } = Path.Combine(Program.OutputRoot, name);
        internal Handle Handle { get; } = new();
        internal string? Failure { get; init; }
        internal Action? Cancel { get; set; }
        internal List<string> Transactions { get; } = [];
        private bool _fullscreen;

        internal Task Run(CancellationToken token = default)
        {
            Handle.Failure = Failure;
            return DanmakuHandoffProbe.RunAsync(Handle, Directory, () =>
                new(123, 100, 100, Failure == "geometry" ? 0 : _fullscreen ? 2560 : 1280,
                    _fullscreen ? 1440 : 720, 1440, _fullscreen, Failure == "overlay" && Transactions.Count > 0,
                    Failure != "unavailable", true), (fullscreen, cancellation) =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    Transactions.Add(Handle.Status.Paused + ":" + fullscreen);
                    if (Failure != "window") _fullscreen = fullscreen;
                    if (Failure == "pause") Handle.Status = Handle.Status with { Paused = !Handle.Status.Paused };
                    return Task.CompletedTask;
                }, _ => { }, token, (elapsed, cancellation) =>
                {
                    if (Failure == "cancel" && elapsed == TimeSpan.FromSeconds(2)) Cancel?.Invoke();
                    cancellation.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                });
        }

        internal JsonDocument Read(string suffix) => JsonDocument.Parse(
            File.ReadAllText(Path.Combine(Directory, "danmaku-handoff-" + suffix + ".json")));
    }

    private sealed class Handle : IPlaybackHandle, IPlayerControl, IPlayerHostMessages
    {
        private Action<string, string>? _messages;
        internal List<string[]> Commands { get; } = [];
        internal string? Failure { get; set; }
        internal Action? ForeignReceipt { get; set; }
        internal bool Visible { get; private set; }
        internal int Subscribers { get; private set; }
        public bool HasControlChannel => true;
        public bool IsPaused => Status.Paused;
        public PlayerStatus Status { get; internal set; } = new() { Loaded = true };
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
            if (command[0] == "set") Status = Status with { Paused = command[2] == "yes" };
            if (command.Length > 2)
            {
                if (command[2] == MpvDanmaku.Ping) _messages?.Invoke(MpvDanmaku.Ready, "1");
                if (command[2] == MpvDanmaku.Commit)
                {
                    if (Failure == "commit") return Task.FromResult(false);
                    Visible = true;
                    _messages?.Invoke(MpvDanmaku.Loaded, "99:231001:1");
                    _messages?.Invoke(MpvDanmaku.Loaded, "1:231001:2");
                    if (Failure == "foreign") ForeignReceipt?.Invoke();
                    else _messages?.Invoke(MpvDanmaku.Loaded, "1:231001:1");
                }
                if (command[2] == MpvDanmaku.Clear)
                {
                    if (Failure == "clear") return Task.FromResult(false);
                    Visible = false;
                }
            }
            return Task.FromResult(true);
        }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(1);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => Task.FromResult(new PlaybackExit(PlaybackEndReason.Stopped, 0, 0, null));
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => throw new InvalidOperationException("Use acknowledged commands");
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
