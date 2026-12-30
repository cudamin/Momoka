using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Momoka.Diagnostics;

namespace Momoka.Mpv;

/// <summary>
/// The control channel to a running mpv: JSON commands out, events and replies in, over a
/// Windows named pipe.
/// <para>
/// Connection identity is mandatory. Once connected, live reads are best-effort because mpv is
/// a separate process the user can close at any time; startup commands must instead be checked
/// by the caller and an unanswered command must prevent loading the media.
/// </para>
/// </summary>
public sealed class MpvIpcClient : IAsyncDisposable
{
    private const string Category = "mpv-ipc";

    private readonly NamedPipeClientStream _pipe;
    private readonly MpvIpcLineBuffer _buffer = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<MpvIpcMessage>> _pending = [];
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();

    private int _nextRequestId;
    private int _nextObserverId;
    private Task? _reader;
    private volatile bool _disposed;
    private volatile bool _closed;

    private MpvIpcClient(NamedPipeClientStream pipe) => _pipe = pipe;

    /// <summary>Fired for every observed property that changes.</summary>
    public event Action<string, MpvIpcMessage>? PropertyChanged;

    /// <summary>Fired when mpv finishes a file, with the raw mpv reason.</summary>
    public event Action<string>? FileEnded;

    /// <summary>Fired when mpv begins a file, including playlist expansion and automatic continuation.</summary>
    public event Action? FileStarted;

    /// <summary>Fired when the current file has finished loading.</summary>
    public event Action? FileLoaded;

    /// <summary>Fired once when the pipe closes, whatever the cause.</summary>
    public event Action? Closed;

    public bool IsConnected => !_disposed && !_closed && _pipe.IsConnected;

    /// <summary>Drain the last end-file event after process exit before classifying that exit.</summary>
    internal Task Completion => _reader ?? Task.CompletedTask;

    /// <summary>A pipe name unique to this launch, so it cannot collide with a manually started mpv.</summary>
    public static string CreatePipeName() => $"momoka-{Guid.NewGuid():N}";

    /// <summary>mpv wants the full path form on Windows; <see cref="NamedPipeClientStream"/> wants only the name.</summary>
    public static string ToPipePath(string pipeName) => $@"\\.\pipe\{pipeName}";

    /// <summary>
    /// Waits for mpv to create the pipe. mpv opens it a little after the process starts, so a
    /// single attempt would nearly always lose the race; the caller cancels
    /// <paramref name="cancellationToken"/> when the process exits, which stops the wait early
    /// instead of burning the whole timeout on a launch that already failed.
    /// The pipe must belong to the current user and the exact process just launched. Anonymous
    /// impersonation prevents a server from using our identity; no commands/readers precede the PID check.
    /// This does not isolate malicious code already running as the same Windows user.
    /// </summary>
    public static async Task<MpvIpcClient?> ConnectAsync(
        string pipeName, int processId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("安全 mpv 管道需要 Windows");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Anonymous);
            try
            {
                await pipe.ConnectAsync(200, cancellationToken).ConfigureAwait(false);
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverId) || serverId != (uint)processId)
                    throw new InvalidOperationException("mpv 启动通道的进程身份不符，已拒绝发送播放请求");
                var client = new MpvIpcClient(pipe);
                client.Start();
                Log.Debug(Category, $"已连接 mpv 控制通道：{pipeName}（等待 {deadline.ElapsedMilliseconds} ms）");
                return client;
            }
            catch (TimeoutException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            catch (IOException)
            {
                // The pipe exists but is already taken; mpv only serves one client at a time.
                await pipe.DisposeAsync().ConfigureAwait(false);
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        Log.Warn(Category, $"在 {timeout.TotalSeconds:0.#} 秒内未能连接 mpv 安全启动通道");
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    private void Start() => _reader = Task.Run(ReadLoopAsync);

    private async Task ReadLoopAsync()
    {
        var chunk = new byte[8192];

        try
        {
            while (!_closing.IsCancellationRequested)
            {
                var read = await _pipe.ReadAsync(chunk, _closing.Token).ConfigureAwait(false);
                if (read <= 0) break;

                foreach (var line in _buffer.Append(chunk.AsSpan(0, read))) Dispatch(line);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // mpv closed: the expected way for this loop to end.
        }
        catch (Exception error)
        {
            Log.Warn(Category, "读取 mpv 控制通道时出错", error);
        }
        finally
        {
            _closed = true;
            FailPending(new IOException("mpv 控制通道已关闭"));
            Raise(() => Closed?.Invoke());
        }
    }

    private void Dispatch(string line)
    {
        if (!MpvIpcMessage.TryParse(line, out var message))
        {
            // Malformed messages and mpv errors may echo the request, including HTTP headers.
            Log.Debug(Category, "忽略无法解析的 mpv 消息");
            return;
        }

        if (message.IsReply && _pending.TryRemove(message.RequestId!.Value, out var waiter))
        {
            message = message with { SampleTimestamp = System.Diagnostics.Stopwatch.GetTimestamp() };
            waiter.TrySetResult(message);
            return;
        }

        switch (message.Event)
        {
            case "start-file":
                Raise(() => FileStarted?.Invoke());
                break;
            case "file-loaded":
                Raise(() => FileLoaded?.Invoke());
                break;
            case "property-change" when message.PropertyName is { } name:
                message = message with { SampleTimestamp = System.Diagnostics.Stopwatch.GetTimestamp() };
                Raise(() => PropertyChanged?.Invoke(name, message));
                break;
            case "end-file":
                Raise(() => FileEnded?.Invoke(message.Reason ?? MpvEndFileReason.Unknown));
                break;
        }
    }

    /// <summary>An event handler that throws must not kill the reader loop and with it the session.</summary>
    private static void Raise(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            Log.Warn(Category, "处理 mpv 事件的回调抛出异常", error);
        }
    }

    // ---- commands -------------------------------------------------------------

    /// <summary>
    /// Asks mpv to report changes to a property from now on. The first argument is an observer
    /// id the client picks; it comes back on every property-change, and reusing one would make
    /// mpv replace the earlier observation instead of adding another.
    /// </summary>
    public Task<bool> ObservePropertyAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(cancellationToken, "observe_property", Interlocked.Increment(ref _nextObserverId), name);

    public async Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken = default) =>
        (await RequestAsync(cancellationToken, "get_property", name).ConfigureAwait(false))?.AsDouble();
    public async Task<(double? Value, long Sample)> GetNumberSampleAsync(string name, CancellationToken token)
    {
        var reply = await RequestAsync(token, "get_property", name).ConfigureAwait(false);
        return (reply?.AsDouble(), reply?.SampleTimestamp ?? 0);
    }

    public async Task<bool?> GetBooleanAsync(string name, CancellationToken cancellationToken = default) =>
        (await RequestAsync(cancellationToken, "get_property", name).ConfigureAwait(false))?.AsBoolean();

    /// <summary>
    /// A property as mpv's own formatted text. <c>get_property_string</c> rather than
    /// <c>get_property</c>, so properties whose JSON form is a number or an object still arrive as
    /// the string mpv would print — which is what a statistics readout wants to show.
    /// </summary>
    public async Task<string?> GetTextAsync(string name, CancellationToken cancellationToken = default) =>
        (await RequestAsync(cancellationToken, "get_property_string", name).ConfigureAwait(false))?.AsString();

    /// <summary>
    /// A property whose payload is not a number or a flag, kept as its raw JSON — track-list
    /// arrives as an array of objects, which the caller parses itself.
    /// </summary>
    public async Task<string?> GetPropertyRawAsync(string name, CancellationToken cancellationToken = default) =>
        (await RequestAsync(cancellationToken, "get_property", name).ConfigureAwait(false))?.Data?.GetRawText();

    public Task<bool> SetPropertyAsync(string name, object? value, CancellationToken cancellationToken = default) =>
        SendAsync(cancellationToken, "set_property", name, value);

    public Task<bool> ShowTextAsync(string text, int milliseconds = 2500, CancellationToken cancellationToken = default) =>
        SendAsync(cancellationToken, "show-text", text, milliseconds);

    public Task<bool> QuitAsync(CancellationToken cancellationToken = default) =>
        SendAsync(cancellationToken, "quit");

    /// <summary>Sends a command and reports only whether mpv accepted it.</summary>
    public async Task<bool> SendAsync(CancellationToken cancellationToken, params object?[] command)
    {
        var reply = await RequestAsync(cancellationToken, command).ConfigureAwait(false);
        return reply?.IsSuccess ?? false;
    }

    /// <summary>
    /// Sends a command and waits for its reply. Returns null instead of throwing when the pipe
    /// is gone or mpv does not answer. The startup caller treats null as a hard failure; live
    /// property reads can degrade to unknown. Explicit caller cancellation always propagates.
    /// </summary>
    public async Task<MpvIpcMessage?> RequestAsync(CancellationToken cancellationToken, params object?[] command)
    {
        if (!IsConnected) return null;

        var requestId = Interlocked.Increment(ref _nextRequestId);
        var waiter = new TaskCompletionSource<MpvIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = waiter;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await WriteAsync(Encode(command, requestId), timeout.Token).ConfigureAwait(false);

            await using var registration = timeout.Token.Register(() => waiter.TrySetCanceled()).ConfigureAwait(false);
            var reply = await waiter.Task.ConfigureAwait(false);

            if (!reply.IsSuccess)
                Log.Debug(Category, "mpv 拒绝了一条命令");

            return reply;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    internal static byte[] Encode(object?[] command, int requestId)
    {
        var payload = new StringBuilder("{\"command\":[");
        for (var index = 0; index < command.Length; index++)
        {
            if (index > 0) payload.Append(',');
            // The default encoder escapes non-ASCII as \uXXXX, which mpv's JSON parser handles
            // and which makes the whole line pure ASCII — one less thing to disagree about
            // across the pipe. Do not "fix" this with UnsafeRelaxedJsonEscaping.
            payload.Append(JsonSerializer.Serialize(command[index]));
        }

        payload.Append("],\"request_id\":").Append(requestId).Append("}\n");
        return Encoding.UTF8.GetBytes(payload.ToString());
    }

    private async Task WriteAsync(byte[] payload, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _pipe.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await _pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private void FailPending(Exception error)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var waiter)) waiter.TrySetException(error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await _closing.CancelAsync().ConfigureAwait(false);

        try
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
        }

        if (_reader is not null)
        {
            try
            {
                await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException)
            {
            }
        }

        _writeGate.Dispose();
        _closing.Dispose();
    }
}
