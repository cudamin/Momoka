using System.Security.Cryptography;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ProbeEvidenceTests
{
    internal static void Register()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
        Assert.NotNull(root);
        foreach (var (path, hash) in ProbeEvidenceInputs.Hashes)
            Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root!.FullName, path)))),
                "建后源码发生变化，拒绝旧探针回归产物：" + path);
        ShellNavigationProbe.RegisterDeleteReturnTests();
        foreach (var mode in Enumerable.Range(0, 8))
            Test($"订阅证据收口：主检查、JSON、PNG失败组合{mode}保留原异常并完成全部输出与保活", () => Run(async () =>
            {
                var boundary = new SubscriptionEvidenceState
                {
                    WorkFailure = (mode & 1) != 0 ? new InvalidOperationException("fixture-continuity-failure") : null,
                    JsonFailure = (mode & 2) != 0 ? new IOException("fixture-json-failure") : null,
                    PngFailure = (mode & 4) != 0 ? new IOException("fixture-png-failure") : null
                };
                var expected = new[] { boundary.WorkFailure, boundary.JsonFailure, boundary.PngFailure }
                    .OfType<Exception>().ToArray();

                var caught = await Failure(() => SubscriptionEvidenceCaller.RunAsync(boundary));

                Assert.Equal("work,json,json-end,flush,flush-end,wall,home", string.Join(',', boundary.Events),
                    "主检查或JSON失败也须刷新PNG，并在刷新结束后保留两入口的像素引用");
                Assert.Equal("mp-subscription-shell-connected.json", boundary.JsonFile);
                Assert.True(ReferenceEquals(boundary.Evidence, boundary.JsonEvidence), "JSON须使用原证据列表");
                if (expected.Length == 0) Assert.Null(caught);
                else if (expected.Length == 1)
                {
                    Assert.True(ReferenceEquals(expected[0], caught), "单个失败不能替换异常实例或套壳");
                    Assert.Contains((mode & 1) != 0 ? nameof(SubscriptionEvidenceState.WorkAsync)
                        : (mode & 2) != 0 ? nameof(SubscriptionEvidenceState.WriteJsonAsync)
                        : nameof(SubscriptionEvidenceState.FlushAsync), caught!.StackTrace, "原失败边界堆栈须保留");
                }
                else
                {
                    Assert.True(caught is AggregateException, "多个失败必须全部回传");
                    var actual = ((AggregateException)caught!).InnerExceptions;
                    Assert.Equal(expected.Length, actual.Count);
                    for (var index = 0; index < expected.Length; index++)
                        Assert.True(ReferenceEquals(expected[index], actual[index]), "主检查、JSON、PNG失败须按原顺序保留原实例");
                }
            }));
        Test("订阅证据收口：重复上抛同一异常仅保留一次且仍刷新PNG和保活", () => Run(async () =>
        {
            var failure = new OperationCanceledException("fixture-same-cancelled-operation");
            var boundary = new SubscriptionEvidenceState { WorkFailure = failure, JsonFailure = failure, PngFailure = failure };

            var caught = await Failure(() => SubscriptionEvidenceCaller.RunAsync(boundary));

            Assert.True(ReferenceEquals(failure, caught), "同一原异常不得重复聚合");
            Assert.Equal("work,json,json-end,flush,flush-end,wall,home", string.Join(',', boundary.Events));
        }));
        Test("采屏归属：仅显式允许本窗的同进程WinUI弹窗", () =>
        {
            var state = NewState();
            state.Owner = ProbeEvidenceState.Popup;
            Assert.Throws<InvalidOperationException>(() => CompositionPlaybackProbe.GuardVisibleForFixture(ProbeEvidenceState.Own, false));
            CompositionPlaybackProbe.GuardVisibleForFixture(ProbeEvidenceState.Own, true);
        });
        Test("外壳仅为实拍前仍打开的已声明弹层启用同窗采样", () =>
        {
            var shell = File.ReadAllText(Path.Combine(root!.FullName, "src", "Momoka.Shell", "ShellNavigationProbe.cs"));
            var capture = shell.Split("private async Task SaveProbeScreenAsync(")[1].Split("finally")[0];
            Assert.Equal(2, capture.Split("await SettleUnexpectedPopupsAsync(allowedPopups);").Length - 1);
            var last = capture.LastIndexOf("await SettleUnexpectedPopupsAsync(allowedPopups);", StringComparison.Ordinal);
            var handoff = capture[(last + 1)..];
            Assert.Contains("allowedPopups.Length > 0", handoff);
            Assert.Contains("popup.IsOpen && popup.XamlRoot == _root.XamlRoot", handoff);
            Assert.Contains("allowOwnedPopups: declared", handoff);
        });
        Test("整窗实拍默认拒绝自有浮层，采样点被覆盖不得编码", () => Run(async () =>
        {
            var state = NewState();
            state.Owner = ProbeEvidenceState.Popup;
            state.Frames.Enqueue(Bars());
            var error = await Failure(() => CompositionPlaybackProbe.SaveScreenAsync(state.Window, "anonymous.png", validateEdges: false));
            Assert.True(error is InvalidOperationException);
            Assert.Equal(0, state.ScreenCopies.Count);
            Assert.True(state.EncodedBytes is null);
        }));
        Test("整窗实拍只接纳声明的同属主 WinUI 弹层，四个采样点中一处遮挡也拒绝编码", () => Run(async () =>
        {
            foreach (var sample in new[] { "allowed", "foreign", "other-owner", "other-process", "other-class", "missing" })
            {
                var state = NewState();
                state.ClientWidth = state.ClientHeight = 100;
                var source = Bars();
                state.Frames.Enqueue(source);
                var target = sample switch { "foreign" => ProbeEvidenceState.Foreign, "missing" => IntPtr.Zero, _ => ProbeEvidenceState.Popup };
                state.OwnerAt = point => point.X < state.CurrentOriginX + 50 && point.Y > state.CurrentOriginY + 50 ? target : ProbeEvidenceState.Own;
                if (sample == "other-owner") state.PopupOwner = ProbeEvidenceState.Foreign;
                if (sample == "other-process") state.PopupProcess++;
                if (sample == "other-class") state.PopupClass = "FixtureWindow";
                var error = await Failure(() => CompositionPlaybackProbe.SaveScreenAsync(state.Window, "anonymous.png",
                    validateEdges: false, allowOwnedPopups: true));
                if (sample == "allowed")
                {
                    Assert.True(error is null && ReferenceEquals(source.Bytes, state.EncodedBytes));
                    Assert.Equal(4, state.OwnerQueries.Count);
                    Assert.Equal(1, state.ScreenCopies.Count);
                }
                else
                {
                    Assert.True(error is InvalidOperationException && state.EncodedBytes is null, sample);
                    Assert.Equal(0, state.ScreenCopies.Count);
                }
            }
        }));
        Test("采屏归属：外部遮挡、同进程其他窗口与非WinUI弹窗仍拒绝", () =>
        {
            foreach (var invalid in new[] { "foreign", "other-owner", "other-process", "other-class", "missing" })
            {
                var state = NewState();
                state.Owner = ProbeEvidenceState.Popup;
                if (invalid == "foreign") state.Owner = ProbeEvidenceState.Foreign;
                if (invalid == "other-owner") state.PopupOwner = ProbeEvidenceState.Foreign;
                if (invalid == "other-process") state.PopupProcess++;
                if (invalid == "other-class") state.PopupClass = "FixtureWindow";
                if (invalid == "missing") state.Owner = IntPtr.Zero;
                Assert.Throws<InvalidOperationException>(() => CompositionPlaybackProbe.GuardVisibleForFixture(ProbeEvidenceState.Own, true), invalid);
            }
        });
        Test("光标探针：外国目标即使本窗在前台也不得注入", () => Run(async () =>
        {
            var state = NewState();
            state.Owner = ProbeEvidenceState.Foreign;
            var error = await Failure(() => Input(state, 30));
            Assert.NotNull(error);
            Assert.Equal(0, state.Moves.Count);
            Assert.Equal(0, state.Warps);
            Assert.Equal(0, state.Nudges);
        }));
        Test("光标探针：相同根句柄但不同进程拒绝且零注入", () => Run(async () =>
        {
            var state = NewState();
            state.OwnerProcess = (uint)Environment.ProcessId + 1;
            Assert.NotNull(await Failure(() => Input(state, 30)));
            Assert.Equal(0, state.Moves.Count);
        }));
        Test("光标探针：等待实际前台，尚未取得时不发送移动", () => Run(async () =>
        {
            var state = NewState();
            state.Foreground = ProbeEvidenceState.Foreign;
            using var stopping = new CancellationTokenSource();
            var input = Input(state, 500, stopping.Token);
            try
            {
                Assert.Equal(0, state.Moves.Count, "前台仍属于外国窗口");
                Assert.False(input.IsCompleted, "准备必须等待真实前台");
                state.Foreground = ProbeEvidenceState.Own;
                await input;
                Assert.Equal(1, state.Moves.Count);
                Assert.Equal((25, 40), state.Moves[0]);
            }
            finally
            {
                stopping.Cancel();
                await Failure(() => input);
            }
        }));
        Test("光标探针：前台截止和取消均不注入", () => Run(async () =>
        {
            var state = NewState();
            state.Foreground = ProbeEvidenceState.Foreign;
            Assert.True(await Failure(() => Input(state, 20)) is TimeoutException);
            Assert.Equal(0, state.Moves.Count);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Assert.True(await Failure(() => Input(state, 20, canceled.Token)) is OperationCanceledException);
            Assert.Equal(0, state.Moves.Count);
        }));
        Test("光标探针：移动中被外国窗口盖住后不再输入", () => Run(async () =>
        {
            var state = NewState();
            await CursorVisibilityProbe.PrepareForFixture(state.Window, [new() { X = 25, Y = 40 }],
                state.Log.Add, CancellationToken.None, 30);
            state.AfterMove = () => state.Owner = ProbeEvidenceState.Foreign;
            var error = await Failure(async () =>
            {
                await CursorVisibilityProbe.MoveForFixture(state.Window, 25, 40, state.Log.Add, CancellationToken.None);
                await CursorVisibilityProbe.MoveForFixture(state.Window, 35, 40, state.Log.Add, CancellationToken.None);
            });
            Assert.NotNull(error);
            Assert.Equal(1, state.Moves.Count);
        }));
        Test("光标探针：输入未到位且失去归属时禁止后备搬运", () => Run(async () =>
        {
            var state = NewState();
            state.MoveReachesTarget = false;
            state.AfterMove = () => state.Owner = ProbeEvidenceState.Foreign;
            Assert.NotNull(await Failure(() => Input(state, 30)));
            Assert.Equal(1, state.Moves.Count);
            Assert.Equal(0, state.Warps);
            Assert.Equal(0, state.Nudges);
        }));
        Test("光标探针：位置读取失败不能当作到位或开始后备搬运", () => Run(async () =>
        {
            var state = NewState();
            state.PositionReadSucceeds = false;
            var failure = await Failure(() => Input(state, 30));
            Assert.NotNull(failure);
            Assert.Equal(1, state.Moves.Count);
            Assert.Equal(0, state.Warps);
            Assert.Equal(0, state.Nudges);
        }));

        Test("保留帧证据：颜色RGB和PNG来自唯一一次捕获", () => Run(async () =>
        {
            var state = NewState();
            var first = Bars();
            state.Frames.Enqueue(first);
            state.Frames.Enqueue(new(100, 100, new byte[40000]));
            var read = await CompositionPlaybackProbe.ReadEdgeEvidenceAsync(state.Window, "retained.png", state.Log.Add);
            Assert.Equal("RGMC", read);
            Assert.Equal(1, state.Captures);
            Assert.True(ReferenceEquals(first.Bytes, state.EncodedBytes));
            Assert.Contains("#00FF00", string.Join("\n", state.Log));
        }));
        Test("保留帧证据：四角正常而真实25%采样点被遮挡也拒绝", () => Run(async () =>
        {
            var state = NewState();
            state.Frames.Enqueue(Bars());
            state.Frames.Enqueue(Bars());
            state.OwnerAt = point => point.X == 1025 && point.Y == 240
                ? ProbeEvidenceState.Foreign : ProbeEvidenceState.Own;
            Assert.NotNull(await Failure(() => CompositionPlaybackProbe.ReadEdgeEvidenceAsync(
                state.Window, "covered.png", state.Log.Add)));
            Assert.NotNull(state.EncodedBytes, "失败那一帧仍须保存");
            Assert.Contains("1025,240", string.Join("\n", state.Log));
            Assert.Equal(1, state.Captures);
            Assert.Equal(4, state.OwnerQueries.Count);
        }));
        Test("保留帧证据：实际采样点按客户区原点换成屏幕坐标", () => Run(async () =>
        {
            var state = NewState();
            state.Frames.Enqueue(Bars());
            state.Frames.Enqueue(Bars());
            Assert.Equal("RGMC", await CompositionPlaybackProbe.ReadEdgeEvidenceAsync(
                state.Window, "owned.png", state.Log.Add));
            Assert.Equal("1008,240;1025,240;1074,240;1091,240",
                string.Join(';', state.OwnerQueries.Select(point => $"{point.X},{point.Y}")));
        }));
        Test("保留帧证据：本窗黑点仍被正式原断言拒绝，完整彩条通过", () => Run(async () =>
        {
            var state = NewState();
            state.Frames.Enqueue(Bars(blackSecond: true));
            state.Frames.Enqueue(Bars(blackSecond: true));
            var read = await CompositionPlaybackProbe.ReadEdgeEvidenceAsync(state.Window, "black.png", state.Log.Add);
            Assert.Equal("RKMC", read);
            Assert.Throws<InvalidOperationException>(() => RetainedEvidenceCaller.Validate(read, state.Log.Add));
            RetainedEvidenceCaller.Validate("RGMC", state.Log.Add);
            Assert.NotNull(state.EncodedBytes);
        }));
        Test("保留帧证据：捕获后窗口位置变化仍检查捕获原点", () => Run(async () =>
        {
            var state = NewState();
            state.Frames.Enqueue(Bars());
            state.CurrentOriginX = 1500;
            state.CurrentOriginY = 500;
            Assert.Equal("RGMC", await CompositionPlaybackProbe.ReadEdgeEvidenceAsync(state.Window, "moved.png", state.Log.Add));
            Assert.Equal("1008,240;1025,240;1074,240;1091,240",
                string.Join(';', state.OwnerQueries.Select(point => $"{point.X},{point.Y}")));
        }));
        Test("保留帧证据：捕获或保存失败不能返回成功", () => Run(async () =>
        {
            var state = NewState();
            state.CaptureFailure = new IOException("capture failed");
            Assert.True(await Failure(() => CompositionPlaybackProbe.ReadEdgeEvidenceAsync(
                state.Window, "capture.png", state.Log.Add)) is IOException);
            state.CaptureFailure = null;
            state.Frames.Enqueue(Bars());
            state.Frames.Enqueue(Bars());
            state.EncodeFailure = new IOException("encode failed");
            Assert.True(await Failure(() => CompositionPlaybackProbe.ReadEdgeEvidenceAsync(
                state.Window, "encode.png", state.Log.Add)) is IOException);
        }));
        Test("实屏取样：真实捕获入口拒绝深浅主题底色旧帧并接受当前画面", () =>
        {
            foreach (var baseColor in new uint[] { 0x0016110C, 0x00FFFFFF })
            {
                var stale = NewState();
                stale.Window.EraseColorRef = baseColor;
                var stripColor = baseColor == 0x0016110C ? 0x00332211u : 0x00CCBB99u;
                var stalePixels = SolidFrame(1000, 720, stripColor);
                for (var y = 32; y < 712; y++)
                    for (var x = 996; x < 1000; x++) SetPixel(stalePixels, 1000, x, y, baseColor);
                stale.Frames.Enqueue(new(1000, 720, stalePixels));
                var error = Assert.Catch<InvalidOperationException>(
                    () => CompositionPlaybackProbe.CaptureForFixture(stale.Window));
                Assert.Contains("露出窗口背景色", error.Message);
                Assert.Equal(1, stale.ScreenCopies.Count);

                var current = NewState();
                current.Window.EraseColorRef = baseColor;
                var currentPixels = SolidFrame(1000, 720, stripColor);
                for (var y = 0; y < 720; y++)
                    for (var x = 996; x < 1000; x++) SetPixel(currentPixels, 1000, x, y, stripColor);
                current.Frames.Enqueue(new(1000, 720, currentPixels));
                CompositionPlaybackProbe.CaptureForFixture(current.Window);
                Assert.Equal(1, current.ScreenCopies.Count);
            }
        });
    }

    private static ProbeEvidenceState NewState()
    {
        var state = new ProbeEvidenceState();
        ProbeEvidenceNative.State = state;
        ProbeDisplay.Observe(1);
        return state;
    }

    private static async Task Input(ProbeEvidenceState state, int timeout, CancellationToken token = default)
    {
        await CursorVisibilityProbe.PrepareForFixture(state.Window, [new() { X = 25, Y = 40 }], state.Log.Add, token, timeout);
        await CursorVisibilityProbe.MoveForFixture(state.Window, 25, 40, state.Log.Add, token);
    }

    private static ProbeEvidenceFrame Bars(bool blackSecond = false)
    {
        var bytes = new byte[40000];
        foreach (var (x, red, green, blue) in new[] { (8, 255, 0, 0), (25, 0, blackSecond ? 0 : 255, 0),
                     (74, 255, 0, 255), (91, 0, 255, 255) })
        {
            var offset = (40 * 100 + x) * 4;
            bytes[offset] = (byte)blue;
            bytes[offset + 1] = (byte)green;
            bytes[offset + 2] = (byte)red;
        }
        return new(100, 100, bytes);
    }

    private static byte[] SolidFrame(int width, int height, uint color)
    {
        var bytes = new byte[checked(width * height * 4)];
        for (var index = 0; index < bytes.Length; index += 4)
        {
            bytes[index] = (byte)(color >> 16);
            bytes[index + 1] = (byte)(color >> 8);
            bytes[index + 2] = (byte)color;
        }
        return bytes;
    }

    private static void SetPixel(byte[] bytes, int width, int column, int row, uint color)
    {
        var offset = (row * width + column) * 4;
        bytes[offset] = (byte)(color >> 16);
        bytes[offset + 1] = (byte)(color >> 8);
        bytes[offset + 2] = (byte)color;
    }

    private static void Run(Func<Task> run) => run().GetAwaiter().GetResult();

    private static async Task<Exception?> Failure(Func<Task> run)
    {
        try { await run(); return null; }
        catch (Exception error) { return error; }
    }
}

internal sealed class SubscriptionEvidenceState
{
    internal List<object> Evidence { get; } = [new object()];
    internal object WallBuffers { get; } = new();
    internal object HomeBuffers { get; } = new();
    internal List<string> Events { get; } = [];
    internal Exception? WorkFailure { get; init; }
    internal Exception? JsonFailure { get; init; }
    internal Exception? PngFailure { get; init; }
    internal string? JsonFile { get; private set; }
    internal object? JsonEvidence { get; private set; }

    internal async Task WorkAsync()
    {
        Events.Add("work");
        await Task.Yield();
        if (WorkFailure is { } failure) throw failure;
    }

    internal async Task WriteJsonAsync(string file, object evidence)
    {
        Events.Add("json");
        JsonFile = file;
        JsonEvidence = evidence;
        try
        {
            await Task.Yield();
            if (JsonFailure is { } failure) throw failure;
        }
        finally { Events.Add("json-end"); }
    }

    internal async Task FlushAsync()
    {
        Events.Add("flush");
        try
        {
            await Task.Yield();
            if (PngFailure is { } failure) throw failure;
        }
        finally { Events.Add("flush-end"); }
    }

    internal void KeepAlive(object retained)
    {
        Assert.True(ReferenceEquals(WallBuffers, retained) || ReferenceEquals(HomeBuffers, retained), "不能丢掉原始像素引用");
        Events.Add(ReferenceEquals(WallBuffers, retained) ? "wall" : "home");
    }
}

internal readonly record struct ProbeEvidenceFrame(int Width, int Height, byte[] Bytes)
{
    internal int OriginX { get; init; } = 1000;
    internal int OriginY { get; init; } = 200;
}

internal struct ProbeEvidencePoint
{
    internal int X;
    internal int Y;
}

internal struct ProbeEvidenceRect
{
    internal int Left, Top, Right, Bottom;
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
}

internal sealed class ProbeEvidenceWindow
{
    internal IntPtr Handle => ProbeEvidenceState.Own;
    internal uint EraseColorRef { get; set; } = 0x0016110C;
    internal bool TopMost { get; set; }
    internal void Activate() => ProbeEvidenceNative.State.Activations++;
}

internal sealed class ProbeEvidenceState
{
    internal static readonly IntPtr Own = new(0x101);
    internal static readonly IntPtr Foreign = new(0x202);
    internal static readonly IntPtr Popup = new(0x303);
    internal IntPtr PopupOwner = Own;
    internal uint PopupProcess = (uint)Environment.ProcessId;
    internal string PopupClass = "Microsoft.UI.Content.PopupWindowSiteBridge";
    internal ProbeEvidenceWindow Window { get; } = new();
    internal IntPtr Foreground { get; set; } = Own;
    internal IntPtr Owner { get; set; } = Own;
    internal uint OwnerProcess { get; set; } = (uint)Environment.ProcessId;
    internal Func<ProbeEvidencePoint, IntPtr>? OwnerAt { get; set; }
    internal Action? AfterMove { get; set; }
    internal bool MoveReachesTarget { get; set; } = true;
    internal bool PositionReadSucceeds { get; set; } = true;
    internal ProbeEvidencePoint Pointer;
    internal List<(int X, int Y)> Moves { get; } = [];
    internal List<ProbeEvidencePoint> OwnerQueries { get; } = [];
    internal List<string> Log { get; } = [];
    internal Queue<ProbeEvidenceFrame> Frames { get; } = new();
    internal byte[]? EncodedBytes { get; private set; }
    internal List<(byte[] Bytes, string File)> Encodes { get; } = [];
    internal Exception? CaptureFailure { get; set; }
    internal Exception? EncodeFailure { get; set; }
    internal int Activations;
    internal int Warps;
    internal int Nudges;
    internal int Captures;
    internal int CurrentOriginX = 1000;
    internal int CurrentOriginY = 200;
    internal int ClientWidth = 1000;
    internal int ClientHeight = 720;
    internal bool ClientRectReadSucceeds = true;
    internal bool OriginReadSucceeds = true;
    internal Action? AfterScreenCopy;
    internal List<(int X, int Y, int Width, int Height)> ScreenCopies { get; } = [];

    internal ProbeEvidenceFrame Capture(IntPtr handle)
    {
        Assert.Equal(Own, handle);
        Captures++;
        if (CaptureFailure is { } error) throw error;
        return Frames.Dequeue();
    }

    internal ProbeEvidenceFrame CopyScreen(int x, int y, int width, int height)
    {
        ScreenCopies.Add((x, y, width, height));
        if (CaptureFailure is { } error) throw error;
        var frame = Frames.Dequeue();
        AfterScreenCopy?.Invoke();
        return frame;
    }

    internal Task Encode(byte[] bytes, string file)
    {
        Encodes.Add((bytes, file));
        if (EncodeFailure is { } error) return Task.FromException(error);
        EncodedBytes = bytes;
        return Task.CompletedTask;
    }
}

internal static class ProbeEvidenceNative
{
    internal const uint GaRoot = 2;
    internal static ProbeEvidenceState State { get; set; } = null!;
    internal static IntPtr GetForegroundWindow() => State.Foreground;
    internal static IntPtr WindowFromPoint(ProbeEvidencePoint point)
    {
        State.OwnerQueries.Add(point);
        return State.OwnerAt?.Invoke(point) ?? State.Owner;
    }
    internal static IntPtr GetAncestor(IntPtr handle, uint flags) => flags == 3 && handle == ProbeEvidenceState.Popup ? State.PopupOwner : handle;
    internal static uint GetWindowThreadProcessId(IntPtr handle, out uint process)
    {
        process = handle == ProbeEvidenceState.Own ? State.OwnerProcess : handle == ProbeEvidenceState.Popup ? State.PopupProcess : 0;
        return 1;
    }
    internal static bool ClientToScreen(IntPtr handle, ref ProbeEvidencePoint point)
    {
        point.X += State.CurrentOriginX;
        point.Y += State.CurrentOriginY;
        return State.OriginReadSucceeds;
    }
    internal static bool GetClientRect(IntPtr handle, out ProbeEvidenceRect rect)
    {
        Assert.Equal(ProbeEvidenceState.Own, handle);
        rect = new() { Right = State.ClientWidth, Bottom = State.ClientHeight };
        return State.ClientRectReadSucceeds;
    }
    internal static int GetClassName(IntPtr handle, char[] name, int capacity)
    {
        var value = handle == ProbeEvidenceState.Popup ? State.PopupClass : "FixtureWindow";
        value.CopyTo(0, name, 0, value.Length);
        return value.Length;
    }
    internal static bool GetCursorPos(out ProbeEvidencePoint point) { point = State.Pointer; return State.PositionReadSucceeds; }
    internal static bool MovePointerTo(int x, int y)
    {
        State.Moves.Add((x, y));
        if (State.MoveReachesTarget) State.Pointer = new() { X = x, Y = y };
        State.AfterMove?.Invoke();
        return State.MoveReachesTarget;
    }
    internal static bool SetCursorPos(int x, int y)
    {
        State.Warps++;
        State.Pointer = new() { X = x, Y = y };
        return true;
    }
    internal static bool NudgeCursorState() { State.Nudges++; return true; }
}
