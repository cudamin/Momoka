using System.Diagnostics;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Mpv;

namespace Momoka.Playback;

/// <summary>Launches the user's own <c>mpv.exe</c> and controls it over a named pipe.</summary>
public sealed class MpvProcessBackend(MpvSettings settings) : IPlaybackBackend
{
    private const string Category = "mpv";

    public string DisplayName => "外部 mpv.exe";

    public string? Validate()
    {
        var path = settings.ExecutablePath;
        if (string.IsNullOrWhiteSpace(path)) return "尚未设置 mpv.exe 的路径";
        if (!File.Exists(path)) return $"找不到 mpv.exe：{path}";
        return null;
    }

    public async Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
    {
        if (Validate() is { } problem) throw new InvalidOperationException(problem);

        cancellationToken.ThrowIfCancellationRequested();
        PlaybackHttpTransport? transport = null;
        try
        {
            transport = PlaybackHttpTransport.Create(request);
            var nativeRequest = transport?.Prepare(request) ?? request;
            var pipeName = MpvIpcClient.CreatePipeName();
            var arguments = MpvArgumentBuilder.Build(request, MpvIpcClient.ToPipePath(pipeName));

            var start = new ProcessStartInfo
            {
                FileName = settings.ExecutablePath,
                UseShellExecute = false,
                CreateNoWindow = request.AudioOnly,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                // So that anything mpv itself resolves relative to its own folder — a codec list, a
                // fontconfig cache — behaves as it would if it had been launched from there by hand.
                WorkingDirectory = Path.GetDirectoryName(settings.ExecutablePath) ?? Environment.CurrentDirectory
            };

            foreach (var argument in arguments) start.ArgumentList.Add(argument);

            Log.Info(Category, "启动外部 mpv：通过验证身份的管道传递播放请求");
            if (request.ShaderProfile is { } profile)
                Log.Info(Category, $"着色器配置组：{profile}（{request.ShaderReason}）");

            var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 mpv 进程");
            var handle = new MpvProcessHandle(process) { HttpTransport = transport };
            transport = null;
            try
            {
                await handle.AttachAsync(pipeName, nativeRequest, settings.EnableIpc, cancellationToken).ConfigureAwait(false);
                return handle;
            }
            catch
            {
                // Attach 一失败，这个句柄就没人接了：进程不带自毁，客户端这边一场空，mpv 却在前台继续放。
                // 交给句柄自己收拾 —— DisposeAsync 开头会送还活着的 mpv 走（见它那句注释），所以这里只管
                // 放回去再重抛，让调用方看到真正的失败原因。
                await handle.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            if (transport is not null) await transport.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>One mpv process plus its control channel.</summary>
internal sealed class MpvProcessHandle(Process process) : IPlaybackHandle, IPlayerControl
{
    internal PlaybackHttpTransport? HttpTransport { get; init; }
    private const string Category = "mpv";
    private readonly CancellationTokenSource _finished = new();

    // Always retained until quit/disposal. _ipc is only the optional live-control capability;
    // disabling progress never makes authentication fall back to argv or opens UI control.
    private MpvIpcClient? _startup;
    private MpvIpcClient? _ipc;
    private Task? _outputDrain;
    private int _disposeStarted;
    private Task? _poller;
    private Task? _networkSourceRead;
    /// <summary>
    /// Milliseconds, or -1 for "not known yet". A nullable double cannot be volatile, and the
    /// poller, the session's own polling call and the exit path all touch this from different
    /// threads, so it is one interlocked integer instead of a lock.
    /// </summary>
    private long _lastPositionMs = -1;
    private volatile string? _endReason;
    private volatile bool _stopRequested;
    private volatile bool _inputEnded;
    private long _networkSourceRevision;

    /// <summary>
    /// Written by the pipe's reader thread and by the position poller, both serialised by
    /// <see cref="_statusGate"/>; read by the UI at any time.
    /// </summary>
    private PlayerStatus _status = new();
    private readonly object _statusGate = new();
    private readonly Queue<(PlayerStatus Status, bool Changed, bool PauseChanged)> _statusNotifications = new();
    private bool _publishingStatus;

    public bool HasControlChannel => _ipc is { IsConnected: true };

    /// <summary>
    /// 外部 mpv.exe 的画面永远在它自己的顶层窗口里（<see cref="Mpv.MpvArgumentBuilder"/> 从不传
    /// wid，也没有任何嵌入参数），与渲染管线档位无关 —— 这里直接表态，不再让上层回退到
    /// 「管线设置」去猜：管线档位描述的是内置 libmpv 怎么出画面，对外部后端什么也没说。
    /// </summary>
    public bool? PictureInHostWindow => false;

    public bool IsPaused => _status.Paused;

    public PlayerStatus Status => _status;

    public event Action<bool>? PauseChanged;

    public event Action<PlayerStatus>? StatusChanged;

    public event Action<IReadOnlyList<MpvTrack>>? TracksChanged;

    internal async Task AttachAsync(
        string pipeName, PlaybackRequest request, bool enableControl, CancellationToken cancellationToken)
    {
        // mpv can echo headers in errors. Drain both streams without retaining or publishing their text.
        _outputDrain = Task.WhenAll(
            process.StandardError.BaseStream.CopyToAsync(Stream.Null),
            process.StandardOutput.BaseStream.CopyToAsync(Stream.Null));

        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var loading = 0;
        void OnExited(object? sender, EventArgs arguments)
        {
            if (Volatile.Read(ref loading) == 0) Cancel(giveUp);
        }

        try
        {
            process.EnableRaisingEvents = true;
            process.Exited += OnExited;
            if (process.HasExited) Cancel(giveUp);

            _startup = await MpvIpcClient.ConnectAsync(pipeName, process.Id, TimeSpan.FromSeconds(10), giveUp.Token)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("无法建立 mpv 安全启动通道，未发送播放请求");
            _startup.Closed += () =>
            {
                Cancel(_finished);
                Update(status => status with { NetworkSource = false, NetworkBytesPerSecond = null });
            };

            if (enableControl)
            {
                _ipc = _startup;
                _ipc.FileStarted += () =>
                {
                    Update(status =>
                    {
                        Interlocked.Increment(ref _networkSourceRevision);
                        _inputEnded = false;
                        _endReason = null;
                        return status with { NetworkSource = false, NetworkBytesPerSecond = null };
                    });
                };
                _ipc.FileLoaded += () =>
                {
                    if (_ipc is not { } ipc) return;
                    var read = RefreshNetworkSourceAsync(ipc, Interlocked.Read(ref _networkSourceRevision));
                    // Keep faults from every overlapping file read observable at disposal. Successful
                    // completed batches can be dropped; each request is already bounded/cancellable.
                    _networkSourceRead = _networkSourceRead is { IsCompletedSuccessfully: false } previous
                        ? Task.WhenAll(previous, read) : read;
                };
                _ipc.FileEnded += reason =>
                {
                    Update(status =>
                    {
                        Interlocked.Increment(ref _networkSourceRevision);
                        _inputEnded = true;
                        _endReason = reason switch
                        {
                            MpvEndFileReason.Eof or MpvEndFileReason.Error or MpvEndFileReason.Quit or MpvEndFileReason.Stop => reason,
                            _ => MpvEndFileReason.Unknown
                        };
                        return status with { NetworkSource = false, NetworkBytesPerSecond = null };
                    });
                };
                _ipc.PropertyChanged += OnPropertyChanged;
                // Position stays on the poller: time-pos would notify across the pipe on every frame.
                foreach (var property in (string[])
                         ["pause", "duration", "volume", "mute", "speed", "paused-for-cache", "demuxer-cache-time", "track-list",
                             "demuxer-cache-state", "cache-speed", "cache", "demuxer-via-network", "chapter-list", "ab-loop-a", "ab-loop-b"])
                    await _ipc.ObservePropertyAsync(property, giveUp.Token).ConfigureAwait(false);
            }

            foreach (var command in MpvArgumentBuilder.LoadCommands(request))
            {
                giveUp.Token.ThrowIfCancellationRequested();
                if (command[0] is "loadfile") Volatile.Write(ref loading, 1);
                if (!await _startup.SendAsync(giveUp.Token, command).ConfigureAwait(false))
                    throw new InvalidOperationException("mpv 未确认安全起播命令，已停止启动；请检查外部播放器版本");
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("mpv 在安全起播完成前退出了");
        }
        finally
        {
            process.Exited -= OnExited;
        }

        if (!enableControl)
        {
            // No file-end observation either: reporting EOF upstream would mark the item watched
            // despite opting out of progress. idle=once still lets the process exit on its own.
            Log.Info(Category, "已关闭 mpv 进度与控制，仅保留安全起播和退出通道，本次不上报进度");
            return;
        }

        // External mpv owns its window. This is command acceptance, not proof of a rendered frame.
        Update(status => status with { Loaded = true, PictureStarted = true });
        var stopping = _finished.Token;
        _poller = Task.Run(() => PollPositionAsync(stopping), CancellationToken.None);
    }

    /// <summary>
    /// Both cancellations are raced against disposal — mpv can exit at the same moment the
    /// session tears the handle down — and cancelling a disposed source throws.
    /// </summary>
    private static void Cancel(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RefreshNetworkSourceAsync(MpvIpcClient ipc, long revision)
    {
        try
        {
            // Do not wait on the reader callback: it must remain free to dispatch this reply.
            // A single file-loaded read restores equal-valued network -> network transitions.
            var reply = await ipc.RequestAsync(_finished.Token, "get_property", "demuxer-via-network").ConfigureAwait(false);
            var network = reply is { IsSuccess: true } reading && reading.AsBoolean() == true;
            Update(status => revision == Interlocked.Read(ref _networkSourceRevision)
                && !_inputEnded && !_stopRequested && !_finished.IsCancellationRequested
                    ? status with { NetworkSource = network } : status);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            // Stop/pipe disposal invalidates this file's pending read.
        }
        catch (IOException error)
        {
            Log.Debug(Category, "读取本文件网络来源时控制通道已关闭：" + error.GetType().Name);
        }
    }

    private void OnPropertyChanged(string name, MpvIpcMessage message)
    {
        if (name == "track-list")
        {
            var tracks = HttpTransport?.OriginalTracks(ParseTracks(message.Data)) ?? ParseTracks(message.Data);
            if (tracks.Count > 0) TracksChanged?.Invoke(tracks);
            return;
        }
        if (name == "demuxer-via-network")
        {
            Update(status =>
            {
                // A fresh observed value outranks an earlier file-loaded request, even within
                // one file; its asynchronous reply must not undo this newer observation.
                Interlocked.Increment(ref _networkSourceRevision);
                return status with
                {
                    NetworkSource = !_stopRequested && !_finished.IsCancellationRequested
                    && !_inputEnded && message.AsBoolean() == true
                };
            });
            return;
        }

        Update(status => name switch
        {
            "pause" => message.AsBoolean() is { } paused ? status with { Paused = paused } : status,
            "duration" => message.AsDouble() is { } duration ? status with { Duration = Math.Max(0, duration) } : status,
            "volume" => message.AsDouble() is { } volume && double.IsFinite(volume)
                ? status with { Volume = volume, VolumeKnown = true, VolumeSample = message.SampleTimestamp } : status,
            "mute" => message.AsBoolean() is { } muted ? status with { Muted = muted } : status,
            "speed" => message.AsDouble() is { } speed ? status with { Speed = speed } : status,
            "paused-for-cache" => message.AsBoolean() is { } waiting ? status with { Buffering = waiting } : status,
            "demuxer-cache-time" => message.AsDouble() is { } cache ? status with { CacheEnd = Math.Max(0, cache) } : status,
            "demuxer-cache-state" => status with { Cache = message.Data is { } data ? TimelineCache.Parse(data) : TimelineCache.Empty },
            "cache-speed" => status with
            {
                NetworkBytesPerSecond = !_stopRequested && !_finished.IsCancellationRequested && !_inputEnded
                    && message.AsDouble() is { } rate && double.IsFinite(rate) && rate >= 0 ? rate : null
            },
            "cache" => status with { CacheMode = message.AsString() ?? "auto" },
            "chapter-list" => status with { Chapters = ParseChapters(message.Data) },
            "ab-loop-a" => status with { LoopA = message.AsDouble() },
            "ab-loop-b" => status with { LoopB = message.AsDouble() },
            _ => status
        });
    }

    /// <summary>
    /// Folds a change into the snapshot and tells the chrome, but only when something it draws
    /// actually moved. The reader, poller and file-loaded read can finish concurrently. Queue
    /// under the snapshot lock, then let one drainer notify outside it so subscribers see the
    /// same order as the stored snapshots without running unknown code under the lock.
    /// </summary>
    private void Update(Func<PlayerStatus, PlayerStatus> change)
    {
        lock (_statusGate)
        {
            var previous = _status;
            var status = change(previous);
            var differs = status.DiffersFrom(previous);
            var pauseChanged = status.Paused != previous.Paused;
            _status = status;
            if (!differs && !pauseChanged) return;
            _statusNotifications.Enqueue((status, differs, pauseChanged));
            if (_publishingStatus) return;
            _publishingStatus = true;
        }
        try
        {
            while (true)
            {
                (PlayerStatus Status, bool Changed, bool PauseChanged) next;
                lock (_statusGate)
                {
                    if (!_statusNotifications.TryDequeue(out next))
                    {
                        _publishingStatus = false;
                        return;
                    }
                }
                if (next.Changed) NotifyStatus(StatusChanged, next.Status);
                if (next.PauseChanged) NotifyStatus(PauseChanged, next.Status.Paused);
            }
        }
        catch
        {
            lock (_statusGate) _publishingStatus = false;
            throw;
        }
    }

    private static void NotifyStatus<T>(Action<T>? handlers, T value)
    {
        if (handlers is null) return;
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            try { handler(value); }
            catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
            {
                // A faulty observer must be visible without blocking newer snapshots or other observers.
                Log.Warn(Category, "处理外部播放器状态的订阅者抛出异常", error);
            }
        }
    }

    /// <summary>
    /// One request per second, rather than observing time-pos: mpv notifies observers of that
    /// property on every frame, and nothing here needs 60 updates a second across a pipe. Polling
    /// also means the last value is at most a second stale when mpv exits, which is what the stop
    /// report sent to Emby uses.
    /// </summary>
    private async Task PollPositionAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_ipc is not { IsConnected: true }) break;
                if (await _ipc.GetNumberAsync("time-pos", cancellationToken).ConfigureAwait(false) is { } position)
                {
                    Remember(position);
                    Update(status => status with { Position = Math.Max(0, position) });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Remember(double seconds) =>
        Interlocked.Exchange(ref _lastPositionMs, (long)Math.Max(0, seconds * 1000));

    private double? LastPosition =>
        Interlocked.Read(ref _lastPositionMs) is var milliseconds && milliseconds < 0 ? null : milliseconds / 1000d;

    public async Task<double?> GetPositionAsync(CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return LastPosition;
        var position = await _ipc.GetNumberAsync("time-pos", cancellationToken).ConfigureAwait(false);
        if (position is not null) Remember(position.Value);
        return LastPosition;
    }

    public async Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken)
    {
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        Cancel(_finished);
        Update(status => status with { NetworkSource = false, NetworkBytesPerSecond = null });
        if (_ipc is not null)
        {
            try
            {
                await _ipc.Completion.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Exit is certain even if another inherited pipe handle prevents EOF on the pipe.
            }
        }

        var exitCode = SafeExitCode();
        var reason = Classify(_endReason, exitCode, _stopRequested);
        var message = reason == PlaybackEndReason.Error ? $"mpv 播放失败（退出代码 {exitCode}）" : null;

        Log.Info(Category, $"mpv 已退出（代码 {exitCode}，原因 {_endReason ?? "未知"}）");
        return new PlaybackExit(reason, LastPosition, exitCode, message);
    }

    internal static PlaybackEndReason Classify(string? endReason, int exitCode, bool stopRequested) =>
        stopRequested ? PlaybackEndReason.Stopped : endReason switch
        {
            MpvEndFileReason.Eof => PlaybackEndReason.EndOfFile,
            MpvEndFileReason.Error => PlaybackEndReason.Error,
            MpvEndFileReason.Quit or MpvEndFileReason.Stop => PlaybackEndReason.UserQuit,
            _ => exitCode == 0 ? PlaybackEndReason.Unknown : PlaybackEndReason.Error
        };

    public async Task StopAsync()
    {
        _stopRequested = true;
        Update(status => status with { NetworkSource = false, NetworkBytesPerSecond = null });
        HttpTransport?.Cancel();

        if (_startup is { IsConnected: true })
        {
            await _startup.QuitAsync().ConfigureAwait(false);
            if (await WaitForExitWithinAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false)) return;
        }

        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warn(Category, "结束 mpv 进程失败", error);
        }
    }

    public async Task ShowMessageAsync(string text)
    {
        if (_ipc is { IsConnected: true }) await _ipc.ShowTextAsync(text).ConfigureAwait(false);
    }

    public async Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken)
    {
        if (value is null || _ipc is not { IsConnected: true }) return;
        await _ipc.SetPropertyAsync(name, value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// mpv's IPC takes the same command names as its command line, so an argument list from the
    /// client's chrome goes over the pipe unchanged. True only when mpv answered that it accepted the
    /// command — <see cref="MpvIpcClient.SendAsync"/> already waits for that reply, the answer was just
    /// being dropped here.
    /// </summary>
    public async Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (arguments.Count == 0) return true;
        if (_ipc is not { IsConnected: true }) return false;

        if (arguments.Count >= 3 && arguments[0] == "script-message-to" && arguments[1] == MpvAnalysis.ScriptName)
        {
            var generation = await GetTextAsync("user-data/momoka-analysis-generation", cancellationToken).ConfigureAwait(false);
            if (generation is null) return false;
            return await _ipc.SendAsync(cancellationToken, [.. arguments, generation]).ConfigureAwait(false);
        }
        return await _ipc.SendAsync(cancellationToken, [.. HttpTransport?.MapCommand(arguments) ?? [.. arguments]]).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return [];

        var raw = await _ipc.GetPropertyRawAsync("track-list", cancellationToken).ConfigureAwait(false);
        if (raw is null) return [];

        try
        {
            using var document = JsonDocument.Parse(raw);
            var tracks = ParseTracks(document.RootElement);
            return HttpTransport?.OriginalTracks(tracks) ?? tracks;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<MpvTrack> ParseTracks(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Array } array) return [];
        var tracks = new List<MpvTrack>();
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !TryText(element, "type", out var type) || type is not ("audio" or "sub" or "video")) continue;
            if (!element.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number
                || !id.TryGetInt32(out var trackId)) continue;

            tracks.Add(new MpvTrack(
                trackId,
                type,
                TryText(element, "lang", out var language) ? language : null,
                TryText(element, "title", out var title) ? title : null,
                TryFlag(element, "default"),
                TryFlag(element, "selected"))
            {
                Codec = TryText(element, "codec", out var codec) ? codec : null,
                MainSelection = OptionalIndex(element, "main-selection"),
                FfmpegIndex = OptionalIndex(element, "ff-index"),
                ExternalFilename = TryText(element, "external-filename", out var filename) ? filename : null,
                Channels = TryText(element, "demux-channels", out var channels) ? channels : null,
                ChannelCount = TryNumber(element, "demux-channel-count"),
                SampleRate = TryNumber(element, "demux-samplerate"),
                BitRate = TryNumber(element, "demux-bitrate"),
                Forced = TryFlag(element, "forced"),
                External = TryFlag(element, "external"),
                Image = TryFlag(element, "image"),
                HearingImpaired = TryFlag(element, "hearing-impaired")
            });
        }
        return tracks;
    }

    /// <summary>
    /// mpv's chapter marks in one read. The count probe stays the caller's readiness gate; this
    /// is the one round trip that replaces walking the list two questions per chapter — over the
    /// pipe, twenty chapters used to be forty-two of them.
    /// </summary>
    public async Task<IReadOnlyList<SkipChapter>> GetChaptersAsync(CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return [];

        var raw = await _ipc.GetPropertyRawAsync("chapter-list", cancellationToken).ConfigureAwait(false);
        if (raw is null) return [];

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

            var chapters = new List<SkipChapter>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (!element.TryGetProperty("time", out var time) || time.ValueKind != JsonValueKind.Number) continue;

                string? title = element.TryGetProperty("title", out var titleElement)
                                && titleElement.ValueKind == JsonValueKind.String
                    ? titleElement.GetString()
                    : null;

                // The time keeps its fraction: rounding it into an int would spend half the skip
                // planner's ±0.5 s tolerance on arithmetic before any real drift.
                chapters.Add(new SkipChapter(time.GetDouble(), title));
            }

            return chapters;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<SkipChapter> ParseChapters(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Array } array) return [];
        var chapters = new List<SkipChapter>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("time", out var time)
                || time.ValueKind != JsonValueKind.Number || !time.TryGetDouble(out var seconds)
                || !double.IsFinite(seconds) || seconds < 0) continue;
            chapters.Add(new(seconds, TryText(item, "title", out var title) ? title : null));
        }
        return chapters.ToArray();
    }

    private static bool TryText(JsonElement element, string name, out string value)
    {
        if (element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString() ?? "";
            return true;
        }

        value = "";
        return false;
    }

    private static int? OptionalIndex(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out var index) && index >= 0 ? index : null;

    private static bool TryFlag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.True;

    /// <summary>
    /// A track-list number, rounded and clamped to an int; 0 when the field is missing or is not one.
    /// mpv writes the bitrate as a JSON double, so <c>GetInt32</c> alone would drop it.
    /// </summary>
    private static int TryNumber(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number) return 0;
        if (property.TryGetInt32(out var whole)) return whole;
        return property.TryGetDouble(out var number) && number > 0 && number < int.MaxValue
            ? (int)Math.Round(number)
            : 0;
    }

    /// <summary>
    /// True: every read here is a JSON line down the pipe carrying a request id, and
    /// <see cref="MpvIpcClient.RequestAsync"/> matches each reply back to its own waiter, so reads
    /// issued together do not confuse one another. What they save is the waiting — a round trip is
    /// mpv's scheduling latency, not this client's, and twenty-one of them in single file can outlast
    /// the second of statistics they were meant to fill.
    /// </summary>
    public bool ReadsOverlap => true;

    public async Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return null;
        var reading = await _ipc.GetNumberSampleAsync(name, cancellationToken).ConfigureAwait(false);
        if (name == "volume" && reading.Value is not null) Interlocked.Exchange(ref _volumeReadSample, reading.Sample);
        return reading.Value;
    }
    private long _volumeReadSample;
    public long VolumeReadSample => Interlocked.Read(ref _volumeReadSample);

    public async Task<bool?> HasOptionAsync(string name, CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return null;
        var reply = await _ipc.RequestAsync(cancellationToken, "get_property", $"option-info/{name}").ConfigureAwait(false);
        if (reply is not { } value) return null;
        if (value.IsSuccess && value.Data is { ValueKind: JsonValueKind.Object }) return true;
        return value.Error == "property not found" ? false : null;
    }

    public async Task<string?> GetTextAsync(string name, CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return null;
        return await _ipc.GetTextAsync(name, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>?> GetStringListAsync(string name, CancellationToken cancellationToken)
    {
        if (_ipc is not { IsConnected: true }) return null;
        var raw = await _ipc.GetPropertyRawAsync(name, cancellationToken).ConfigureAwait(false);
        return MpvListValue.ParseStrings(raw);
    }

    private async Task<bool> WaitForExitWithinAsync(TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private int SafeExitCode()
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        HttpTransport?.Cancel();
        // 句柄一放出去，这个进程就没人管了。正常收尾那一头 mpv 已经退了，这一下只花一次 HasExited 的钱；
        // 句柄还活着就被 Dispose 的那些路（起播失败、上报那一句抛了别的错）却正是 mpv 被漏在外面继续放
        // 的地方 —— 从前这里只拆观察用的管线，从不开口请 mpv 走，两个后端的 Dispose 语义也从此一致。
        try
        {
            if (!process.HasExited) await StopAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Log.Warn(Category, "释放句柄时结束 mpv 进程失败", error);
        }

        Cancel(_finished);

        if (_poller is not null)
        {
            try
            {
                await _poller.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException)
            {
            }
        }

        if (_startup is not null) await _startup.DisposeAsync().ConfigureAwait(false);
        var networkReads = _networkSourceRead;
        if (_outputDrain is not null)
        {
            try
            {
                await _outputDrain.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException)
            {
                // Diagnostic text is deliberately discarded, also on failure.
            }
        }

        _finished.Dispose();
        process.Dispose();
        if (HttpTransport is { } transport) await transport.DisposeAsync().ConfigureAwait(false);
        // Programming faults from any overlapping read remain observable after owned resources
        // have been released. Expected pipe/cancellation failures are handled in the read itself.
        if (networkReads is not null) await networkReads.ConfigureAwait(false);
    }
}
