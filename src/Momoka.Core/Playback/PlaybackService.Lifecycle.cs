using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.Playback;

public sealed partial class PlaybackService
{
    private sealed class PlayOperation(CancellationToken cancellationToken, CancellationToken startupCancellation, CancellationToken sourceLifetime,
        CancellationToken continuationCancellation, Task? continuationClosed) : IDisposable
    {
        // Default-source selection does not revoke this captured identity. Actual revocation must
        // cancel both preparation and monitoring, even when server reporting is disabled.
        public CancellationTokenSource Startup { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, startupCancellation, sourceLifetime, continuationCancellation);
        public CancellationToken ContinuationCancellation { get; } = continuationCancellation;
        public Task? ContinuationClosed { get; set; } = continuationClosed;
        public CancellationTokenSource Lifetime { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sourceLifetime);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Established { get; set; }
        public void Dispose() { Startup.Dispose(); Lifetime.Dispose(); }
    }

    private sealed class PlayingAttempt(IPlaybackHandle handle, PlaybackRequest request, long generation, PlaybackTrackState trackState, EmbySessionScope? scope)
    {
        private readonly object _stopGate = new();
        private Task? _stopTask;
        public IPlaybackHandle Handle { get; } = handle;
        public PlaybackRequest Request { get; } = request;
        public long Generation { get; } = generation;
        public PlaybackTrackState TrackState { get; } = trackState;
        public EmbySessionScope? Scope { get; } = scope;
        public string SessionId { get; } = request.Transcode?.Stream.SessionId ?? Guid.NewGuid().ToString("N");
        public volatile VideoQualityMenu? QualityMenu;
        public long QualityQuery;
        public SemaphoreSlim Reports { get; } = new(1, 1);
        public volatile bool Ending;
        public bool StopReported { get; set; }
        public bool HasStarted { get; set; }
        public int ThresholdPending;
        public long PauseRevision;
        public void FinishSubtitleSelection() => TrackState.FinishSubtitleSelection();
        public long? FileGeneration { get; } = (handle as IFileScopedPlayerControl)?.FileGeneration;
        public MpvBackendKind BackendKind { get; init; }
        public Action? Unsubscribe { get; set; }

        public Task StopAsync()
        {
            lock (_stopGate) return _stopTask ??= StopHandleAsync(Handle);
        }

        public Task StopForReplacementAsync() => FileGeneration is { } generation
            ? StopHandleAsync(Handle, generation) : StopAsync();
    }

    public Task<PlaybackResult> PlayAsync(PlaybackTicket ticket, CancellationToken cancellationToken) =>
        PlayAsync(ticket, null, cancellationToken);

    /// <summary>Derived episode/version requests retain the identity that supplied their metadata.</summary>
    public async Task<PlaybackResult> PlayAsync(
        PlaybackTicket ticket, EmbySessionScope? identity, CancellationToken cancellationToken,
        CancellationToken startupCancellation = default, CancellationToken continuationCancellation = default,
        PlaybackContinuation? expectedContinuation = null)
    {
        if (!allowPlayback) throw new InvalidOperationException("自检模式禁止真实播放");
        cancellationToken.ThrowIfCancellationRequested();
        startupCancellation.ThrowIfCancellationRequested();
        continuationCancellation.ThrowIfCancellationRequested();
        if (expectedContinuation?.ContextClosed.IsCompleted == true) throw new OperationCanceledException("接续窗口已关闭");
        EmbySessionScope scope;
        try
        {
            scope = identity ?? session.Capture(ticket.Item);
            if (ticket.Item.Source is { } source && source.Key != scope.Key)
                throw new InvalidOperationException("播放条目与登录来源不一致");
            scope.ThrowIfUnavailable();
            scope.Bind(ticket.Item);
        }
        catch
        {
            if (_current is null) RaiseNowPlaying(null, Generation, ticket.AudioOnly);
            throw;
        }

        using var operation = new PlayOperation(cancellationToken, startupCancellation, scope.Lifetime, continuationCancellation,
            expectedContinuation?.ContextClosed);
        lock (_requestGate)
        {
            if (_shutdownCompletion is not null) throw new OperationCanceledException("播放器正在关闭");
            CheckQualityChange(scope, ticket);
            if (_latestRequest is { Established: false } previous) Cancel(previous.Startup);
            _latestRequest = operation;
            _operations.Add(operation);
        }
        try
        {
            // Capture before stopping the old window, once for every candidate of this request.
            // Kept outside PlayerOptions so changing window state does not break inline compatibility.
            var fullscreen = await ReplacementFullscreenAsync(operation).ConfigureAwait(false);
            ThrowIfSuperseded(operation);

            // 只放用户点的那一版（2026-10-22 用户令：「怎么自动切换了，你要提示无法播放」）。这一版打不开
            // 就把失败如实交回去 —— 换另一版是用户的决定，播放器替他换掉，屏上放的就不是他点的那份文件，
            // 哪怕屏上有提示也不是他要的那件事。多版本的回退（2026-09-16 为「库里挂着文件已不在的那一版」
            // 加的）就此退场。
            return await PlayOneAsync(scope, ticket, operation, fullscreen).ConfigureAwait(false);
        }
        finally
        {
            lock (_requestGate)
            {
                _operations.Remove(operation);
                if (ReferenceEquals(_latestRequest, operation)) _latestRequest = null;
                operation.Completed.TrySetResult();
            }
        }
    }

    private void ThrowIfSuperseded(PlayOperation operation)
    {
        operation.ContinuationCancellation.ThrowIfCancellationRequested();
        if (operation.ContinuationClosed?.IsCompleted == true) throw new OperationCanceledException("接续窗口已关闭");
        operation.Startup.Token.ThrowIfCancellationRequested();
        lock (_requestGate)
        {
            if (!ReferenceEquals(_latestRequest, operation)) throw new OperationCanceledException("播放请求已被撤销");
        }
    }

    private static void Cancel(CancellationTokenSource source)
    {
        // CancelAsync changes IsCancellationRequested synchronously but does not run foreign callbacks under our lock.
        _ = ObserveCancellationAsync(source.CancelAsync());
    }

    private static async Task ObserveCancellationAsync(Task cancellation)
    {
        try { await cancellation.ConfigureAwait(false); }
        catch (Exception error) { Log.Warn(Category, "播放取消回调失败", error); }
    }

    /// <summary>Closes admission and drains both playback and already-admitted manual report pairs.</summary>
    public Task ShutdownAsync()
    {
        TaskCompletionSource completion;
        Task[] reports;
        lock (_requestGate)
        {
            if (_shutdownCompletion is { } existing) return existing.Task;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _shutdownCompletion = completion;
            reports = _manualReports.Select(report => report.Task).ToArray();
        }
        _ = CompleteShutdownAsync(completion, reports);
        return completion.Task;
    }

    private async Task CompleteShutdownAsync(TaskCompletionSource completion, Task[] reports)
    {
        try
        {
            // Do not cancel a manual pair after its start report. Each HTTP report already has a
            // deadline; App keeps the session alive within its existing outer shutdown deadline.
            await Task.WhenAll(StopAsync(), Task.WhenAll(reports)).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception error) { completion.TrySetException(error); }
    }

    public Task StopAsync()
    {
        PlayOperation[] operations;
        PlayingAttempt? active;
        IPlaybackHandle? handle;
        PlaybackContinuation? continuation;
        lock (_requestGate)
        {
            _latestRequest = null;
            operations = [.. _operations];
            foreach (var operation in operations)
            {
                Cancel(operation.Startup);
                Cancel(operation.Lifetime);
            }
            active = _active;
            handle = _current;
            continuation = _continuation?.Lease;
        }
        return StopAndWaitAsync(operations, active, handle, continuation);
    }

    private async Task StopAndWaitAsync(PlayOperation[] operations, PlayingAttempt? active, IPlaybackHandle? handle,
        PlaybackContinuation? continuation)
    {
        // A parked handle can be reused before a delayed stop runs. Only its lease may release it,
        // after the holder/generation recheck; do not issue a bare stop against a possible successor.
        if (continuation is null)
        {
            if (active is not null) await active.StopAsync().ConfigureAwait(false);
            else if (handle is not null) await StopHandleAsync(handle).ConfigureAwait(false);
        }
        await Task.WhenAll(operations.Select(operation => operation.Completed.Task)).ConfigureAwait(false);
        if (continuation is not null) await continuation.DisposeAsync().ConfigureAwait(false);
        if (_hdrLease?.OwnerGeneration is not null && _active is null) await ReleaseIdleHdrAsync().ConfigureAwait(false);
    }

    private async Task<bool?> ReplacementFullscreenAsync(PlayOperation operation)
    {
        if (_current is not { PictureInHostWindow: false } live) return null;
        // 未知状态不能把换版本变成自动全屏；只有首次起播才回退到启动偏好。
        if (!live.HasControlChannel) return false;
        try
        {
            return await live.GetTextAsync("fullscreen", operation.Startup.Token).ConfigureAwait(false) switch
            {
                "yes" or "true" => true,
                "no" or "false" => false,
                _ => false
            };
        }
        catch (OperationCanceledException) when (operation.Startup.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            Log.Warn(Category, "换片前未能读取播放器全屏状态", error);
            return false;
        }
    }

    /// <summary>
    /// 播放本地文件。与服务器播放共用窗口、轨道、进度和菜单，但不建立服务器会话、不上报进度。
    /// </summary>
    public async Task<PlaybackResult> PlayLocalAsync(LocalPlaybackTicket ticket, CancellationToken cancellationToken)
    {
        if (!allowPlayback) throw new InvalidOperationException("自检模式禁止真实播放");
        ArgumentNullException.ThrowIfNull(ticket);
        if (!File.Exists(ticket.Path)) throw new FileNotFoundException("本地文件已不在原处。", ticket.Path);
        cancellationToken.ThrowIfCancellationRequested();
        using var operation = new PlayOperation(cancellationToken, cancellationToken, cancellationToken, default, null);
        lock (_requestGate)
        {
            if (_shutdownCompletion is not null) throw new OperationCanceledException("播放器正在关闭");
            if (_latestRequest is { Established: false } previous) Cancel(previous.Startup);
            _latestRequest = operation;
            _operations.Add(operation);
        }
        try
        {
            var audioDevice = await ResolveAudioDeviceAsync(false).WaitAsync(operation.Startup.Token).ConfigureAwait(false);
            ThrowIfSuperseded(operation);
            var request = planner.PlanLocal(ticket, audioDevice);
            var backendKind = settings.Mpv.Backend;
            PlayingAttempt? old;
            IPlaybackHandle? live;
            long predecessorGeneration;
            lock (_requestGate)
            {
                ThrowIfSuperseded(operation);
                old = _active;
                live = _current;
                predecessorGeneration = Generation;
            }
            // An active attempt holds the player gate. An ended/parked handle can wait until we own it.
            if (old is not null) await old.StopForReplacementAsync().ConfigureAwait(false);

            await _gate.WaitAsync().ConfigureAwait(false);
            IPlaybackHandle? handle = ReferenceEquals(_current, live) && Generation == predecessorGeneration ? _current : null;
            PlayingAttempt? attempt = null;
            try
            {
                if (handle is not null) ConsumeContinuation(handle, predecessorGeneration);
                ThrowIfSuperseded(operation);
                await AcceptHdrHandoffAsync(request).ConfigureAwait(false);
                if (handle is not null)
                {
                    await StopHandleAsync(handle).ConfigureAwait(false);
                    await ReleaseAsync(handle).ConfigureAwait(false);
                    handle = null;
                }
                ThrowIfSuperseded(operation);
                handle = await backendFactory().StartAsync(request, operation.Startup.Token).ConfigureAwait(false);
                var trackState = new PlaybackTrackState(ticket.Item.DefaultMediaSource ?? new MediaSource(), request);
                lock (_requestGate)
                {
                    ThrowIfSuperseded(operation);
                    operation.Established = true;
                    _current = handle;
                    attempt = new PlayingAttempt(handle, request, Interlocked.Increment(ref _playbackGeneration), trackState, null)
                    {
                        BackendKind = backendKind,
                        HasStarted = handle is IPlayerControl { Status: { HasPosition: true } status }
                            && double.IsFinite(status.Position) && status.Position > request.StartSeconds + 0.5
                    };
                    _active = attempt;
                }
                ShaderStateKnown = true;
                _launchOptions = request.PlayerOptions;
                _launchGroupOptionCount = 0;
                LaunchShaderProfile = null;
                LaunchShaderDecision = null;
                LaunchShaderReason = null;
                LaunchQualityPreset = null;
                PlayingSource = ticket.Item.DefaultMediaSource;
                AudioDeviceInUse = null;
                LastLaunch = new LaunchRecord(DateTimeOffset.Now, request.Title, null, null, null, request.PlayerOptions);
                Subscribe(attempt);
                StartHdr(attempt, operation.Lifetime.Token);
                RaiseNowPlaying(ticket.Item, attempt.Generation);
                var exit = await MonitorAsync(null, attempt, operation.Lifetime.Token).ConfigureAwait(false);
                attempt.Ending = true;
                return FinishLocal(attempt, exit);
            }
            finally
            {
                if (attempt is not null)
                {
                    attempt.Ending = true;
                    await EndHdrAsync().ConfigureAwait(false);
                    try { attempt.Unsubscribe?.Invoke(); }
                    catch (Exception error) { Log.Warn(Category, "退订播放事件失败", error); }
                    if (ReferenceEquals(_active, attempt)) _active = null;
                }
                lock (_requestGate) operation.Established = false;
                try
                {
                    if (attempt is null) await ReleaseHdrAsync().ConfigureAwait(false);
                    if (handle is not null && attempt is null) await StopHandleAsync(handle).ConfigureAwait(false);
                    if (handle is not null) await ReleaseAsync(handle).ConfigureAwait(false);
                    if (attempt is not null)
                    {
                        _launchOptions = [];
                        _launchGroupOptionCount = 0;
                        PlayingSource = null;
                        RaiseNowPlaying(null, attempt.Generation, attempt.Request.AudioOnly);
                    }
                }
                finally { _gate.Release(); }
            }
        }
        finally
        {
            lock (_requestGate)
            {
                _operations.Remove(operation);
                if (ReferenceEquals(_latestRequest, operation)) _latestRequest = null;
                operation.Completed.TrySetResult();
            }
        }
    }

    private PlaybackResult FinishLocal(PlayingAttempt attempt, PlaybackExit exit)
    {
        var request = attempt.Request;
        var positionTicks = exit.Reason == PlaybackEndReason.EndOfFile && request.RunTimeTicks > 0
            ? request.RunTimeTicks
            : exit.PositionSeconds is { } seconds && double.IsFinite(seconds) && seconds >= 0
                ? TimeFormat.ToTicks(seconds) : 0;
        attempt.HasStarted |= exit.PositionSeconds is { } started && double.IsFinite(started) && started > request.StartSeconds + 0.5;
        var result = new PlaybackResult(exit, positionTicks, false, false) { HasStarted = attempt.HasStarted };
        Log.Info(Category, $"《{request.Title}》{result.ToChinese()}，位置 {TimeFormat.Clock(positionTicks)}");
        return result;
    }

    private async Task<PlaybackResult> PlayOneAsync(EmbySessionScope scope, PlaybackTicket ticket, PlayOperation operation, bool? fullscreen)
    {
        ThrowIfSuperseded(operation);
        var connection = await scope.ExecuteAsync((client, _) => Task.FromResult(client.Connection), operation.Startup.Token)
            .ConfigureAwait(false);
        var audioDevice = await ResolveAudioDeviceAsync(ticket.AudioOnly).WaitAsync(operation.Startup.Token).ConfigureAwait(false);
        ThrowIfSuperseded(operation);
        var display = await InitialHdrDisplayAsync(ticket, operation.Startup.Token).ConfigureAwait(false);
        ThrowIfSuperseded(operation);
        var request = planner.Plan(ticket, connection, audioDevice, display) with { Fullscreen = fullscreen };
        CheckQualityChange(scope, ticket);
        await using var media = await TranscodeMedia.PrepareAsync(scope, ticket, request, operation.Startup.Token).ConfigureAwait(false);
        ThrowIfSuperseded(operation);
        CheckQualityChange(scope, ticket);
        if (media is not null) request = ApplyTranscode(request, media);
        if (ticket.QualityChange is not null)
        {
            var status = Status;
            var current = scope.CurrentConnection;
            request = request with
            {
                StartPaused = status.Paused,
                StartSeconds = status.HasPosition && double.IsFinite(status.Position) ? status.Position : request.StartSeconds,
                HttpHeaders = MediaServerHeaders.Create(current.Device, current.AccessToken, current.ServerKind)
            };
        }
        var backendKind = ticket.AudioOnly ? MpvBackendKind.BuiltInLibMpv : settings.Mpv.Backend;
        PlayingAttempt? old;
        IPlaybackHandle? live;
        long predecessorGeneration;
        bool parkedPredecessor;
        lock (_requestGate)
        {
            old = _active;
            live = _current;
            predecessorGeneration = Generation;
            parkedPredecessor = old is null && ReferenceEquals(_continuation?.Handle, live)
                && _continuation?.Generation == predecessorGeneration;
        }
        var takeover = !request.AudioOnly && old?.Request.AudioOnly != true
            && backendKind == MpvBackendKind.BuiltInLibMpv && live?.CanSwapTo(request) == true ? live : null;
        ThrowIfSuperseded(operation);
        if (takeover is not null) takeover.HandOver();
        else if (!parkedPredecessor)
        {
            // An incompatible successor intentionally replaces the old context. From this point its
            // own stop signal is cleanup, not a user-close veto against the separate new backend.
            operation.ContinuationClosed = null;
            ConsumeContinuation(live, predecessorGeneration);
            if (old is not null) await old.StopAsync().ConfigureAwait(false);
            else if (live is not null) await StopHandleAsync(live).ConfigureAwait(false);
        }

        // Once an old handle has been handed over, the successor must acquire the gate even if cancelled:
        // it owns disposal of any retained instance the old run has already relinquished.
        await _gate.WaitAsync().ConfigureAwait(false);
        // An older cancelled request may finally acquire this gate after a newer file has already
        // ended and parked the same native handle. Its cleanup authority does not include that file.
        var ownsPredecessor = ReferenceEquals(_current, live) && Generation == predecessorGeneration;
        IPlaybackHandle? handle = ownsPredecessor ? _current : null;
        PlayingAttempt? attempt = null;
        var autoNext = false;
        try
        {
            if (ownsPredecessor) ConsumeContinuation(handle, predecessorGeneration);
            ThrowIfSuperseded(operation);
            await AcceptHdrHandoffAsync(request).ConfigureAwait(false);
            // A parked incompatible predecessor is stopped only while owning the player gate,
            // so a delayed bare Stop cannot land in the next file on this same native handle.
            if (handle is not null && (!ReferenceEquals(handle, takeover)
                || !await handle.SwapToAsync(request, operation.Startup.Token).ConfigureAwait(false)))
            {
                // A closed context must cancel automatic admission even before its asynchronous
                // cancellation callback runs. A merely rejected reset can still use the fallback.
                ThrowIfSuperseded(operation);
                operation.ContinuationClosed = null;
                await StopHandleAsync(handle).ConfigureAwait(false);
                await ReleaseAsync(handle).ConfigureAwait(false);
                handle = null;
            }
            ThrowIfSuperseded(operation);
            if (handle is null) handle = await (ticket.AudioOnly ? audioBackendFactory ?? backendFactory : backendFactory)()
                .StartAsync(request, operation.Startup.Token).ConfigureAwait(false);
            if (request.AudioOnly && !handle.HasControlChannel)
                throw new InvalidOperationException("音乐播放器没有建立控制通道，已停止启动");

            var trackState = new PlaybackTrackState(ticket.Source, request);
            lock (_requestGate)
            {
                ThrowIfSuperseded(operation);
                operation.Established = true;
                _current = handle;
                attempt = new PlayingAttempt(handle, request, Interlocked.Increment(ref _playbackGeneration), trackState, scope)
                {
                    BackendKind = backendKind,
                    HasStarted = handle is IPlayerControl { Status: { HasPosition: true } status }
                        && double.IsFinite(status.Position) && status.Position > request.StartSeconds + 0.5
                };
                // Reserve the start report's place before publishing an attempt that manual
                // watched reporting can borrow. Track discovery must not let a stop overtake it.
                attempt.Reports.Wait();
                _active = attempt;
                // Admission is complete. A later failed candidate destroys this context as normal
                // cleanup; that must not look like the predecessor was closed before handoff.
                operation.ContinuationClosed = null;
            }
            ShaderStateKnown = true;
            _launchOptions = request.PlayerOptions;
            _launchGroupOptionCount = request.ShaderOptionCount;
            LaunchShaderProfile = request.ShaderProfile;
            LaunchShaderDecision = request.ShaderDecision;
            LaunchShaderReason = request.ShaderReason;
            LaunchQualityPreset = request.AudioOnly ? null : settings.Video.QualityPreset;
            PlayingSource = ticket.Source;
            AudioDeviceInUse = null;
            LastLaunch = new LaunchRecord(DateTimeOffset.Now, request.Title, request.ShaderProfile,
                request.ShaderReason, LaunchQualityPreset, request.PlayerOptions);
            var startReserved = true;
            try
            {
                Subscribe(attempt);
                StartHdr(attempt, operation.Lifetime.Token);
                if (attempt.Handle is IPlayerControl trackControl && attempt.Handle.HasControlChannel)
                {
                    var trackRevision = trackState.Revision;
                    var canReadTracks = request.SubtitleLoad is null || trackControl.Status.Loaded;
                    using var snapshotDeadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Lifetime.Token);
                    snapshotDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        var initialTracks = await attempt.Handle.GetTracksAsync(snapshotDeadline.Token)
                            .WaitAsync(snapshotDeadline.Token).ConfigureAwait(false);
                        if (canReadTracks && IsCurrent(attempt)) trackState.ObserveInitial(initialTracks, trackRevision);
                        await SelectInitialExternalSubtitleAsync(attempt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { Log.Warn(Category, "读取起播轨道快照失败，等待下一次轨道通知", error); }
                }
                RaiseNowPlaying(ticket.Item, attempt.Generation, attempt.Request.AudioOnly);
                await ReportAsync(scope, "开始", (client, token) => client.ReportPlaybackStartAsync(
                    Build(attempt, TimeFormat.ToTicks(Math.Max(0, request.StartSeconds)), request.StartPaused, null), token), operation.Lifetime.Token)
                    .ConfigureAwait(false);
                attempt.Reports.Release();
                startReserved = false;
            }
            finally { if (startReserved) attempt.Reports.Release(); }

            var ended = false;
            try
            {
                var exit = await MonitorAsync(scope, attempt, operation.Lifetime.Token).ConfigureAwait(false);
                ended = true;
                attempt.Ending = true;
                var result = await FinishAsync(scope, attempt, exit, ticket).ConfigureAwait(false);
                autoNext = exit.Reason == PlaybackEndReason.EndOfFile && !operation.Lifetime.IsCancellationRequested
                    && (ticket.PendingQueue?.ShouldContinue(settings.Playback.AutoPlayNextEpisode) == true
                        || ticket.RetainForAutomaticContinuation && settings.Playback.AutoPlayNextEpisode);
                return result with { Continuation = RetainAfterEndOfFile(scope, ticket, operation, attempt, result, backendKind) };
            }
            catch (Exception error)
            {
                attempt.Ending = true;
                if (!ended) await attempt.StopAsync().ConfigureAwait(false);
                double? position = null;
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    position = await handle.GetPositionAsync(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
                }
                catch (Exception positionError) { Log.Warn(Category, "收尾读取播放位置失败", positionError); }
                if (error is not OperationCanceledException) Log.Warn(Category, "监视播放失败", error);
                var exit = new PlaybackExit(error is OperationCanceledException ? PlaybackEndReason.Stopped : PlaybackEndReason.Error,
                    position, 0, error is OperationCanceledException ? null : "播放状态监视失败");
                return await FinishAsync(scope, attempt, exit, ticket).ConfigureAwait(false);
            }
        }
        finally
        {
            if (attempt is not null)
            {
                attempt.Ending = true;
                await EndHdrAsync(autoNext || handle?.WasHandedOver == true).ConfigureAwait(false);
                try { attempt.Unsubscribe?.Invoke(); }
                catch (Exception error) { Log.Warn(Category, "退订播放事件失败", error); }
                if (ReferenceEquals(_active, attempt)) _active = null;
            }
            bool retain;
            lock (_requestGate)
            {
                retain = attempt is not null && handle?.WasHandedOver == true
                    && (ReferenceEquals(_continuation?.Handle, handle) && _continuation.Generation == attempt.Generation
                        || _latestRequest is { } next && !ReferenceEquals(next, operation) && !next.Startup.IsCancellationRequested);
                operation.Established = false;
            }
            try
            {
                if (attempt is null && ownsPredecessor) await ReleaseHdrAsync().ConfigureAwait(false);
                if (handle is not null && !retain)
                {
                    if (attempt is null) await StopHandleAsync(handle).ConfigureAwait(false);
                    await ReleaseAsync(handle).ConfigureAwait(false);
                }
                if (ownsPredecessor || attempt is not null)
                {
                    _launchOptions = [];
                    _launchGroupOptionCount = 0;
                    LaunchShaderProfile = null;
                    LaunchShaderDecision = null;
                    LaunchShaderReason = null;
                    LaunchQualityPreset = null;
                    PlayingSource = null;
                    if (attempt is not null) RaiseNowPlaying(null, attempt.Generation, attempt.Request.AudioOnly);
                }
            }
            finally { _gate.Release(); }
        }
    }

    private void Subscribe(PlayingAttempt attempt)
    {
        if (attempt.Handle is not IPlayerControl control) return;
        void OnStatus(PlayerStatus status)
        {
            if (!IsCurrent(attempt)) return;
            attempt.HasStarted |= status.PictureStarted || status.HasPosition && double.IsFinite(status.Position) && status.Position > attempt.Request.StartSeconds + 0.5;
            Raise(StatusUpdated, new PlaybackUpdate<PlayerStatus>(attempt.Generation, status) { AudioOnly = attempt.Request.AudioOnly });
            Raise(StatusChanged, status);
        }
        void OnTracks(IReadOnlyList<MpvTrack> tracks)
        {
            if (!IsCurrent(attempt)) return;
            // 同窗换片在 file-loaded 前仍可能读到上一集的轨道，不能拿来替换新片字幕。
            if (attempt.Request.SubtitleLoad is null || control.Status.Loaded) attempt.TrackState.Observe(tracks);
            _ = SelectInitialExternalSubtitleAsync(attempt);
            Raise(TracksUpdated, new PlaybackUpdate<IReadOnlyList<MpvTrack>>(attempt.Generation, tracks) { AudioOnly = attempt.Request.AudioOnly });
            Raise(TracksChanged, tracks);
        }
        void OnHost(string key, string value)
        {
            if (!IsCurrent(attempt)) return;
            Raise(VideoWindowUpdated, new PlaybackUpdate<(string Key, string Value)>(attempt.Generation, (key, value)) { AudioOnly = attempt.Request.AudioOnly });
            try { VideoWindowMessage?.Invoke(key, value); }
            catch (Exception error) { Log.Warn(Category, "视频窗口通知失败", error); }
        }
        // 独占窗口的置顶：这是用户的选择（那颗图钉或 T 键），不是播放状态 —— 原样转出去记账，谁落盘谁
        // 负责（见 PlayerViewModel）。订阅排在 StatusChanged 之前，好让句柄那只 Listening 信号连同这一条
        // 一起算数（测试拿它当「已经接上了」的凭据）。
        void OnTopMost(bool pinned)
        {
            if (!IsCurrent(attempt)) return;
            Raise(WindowPinChanged, pinned);
        }
        if (attempt.Handle is IPlayerWindowPin pin) pin.TopMostChanged += OnTopMost;
        void OnSubtitleUnavailable() => _ = SelectInitialExternalSubtitleAsync(attempt);
        var load = attempt.Request.SubtitleLoad;
        if (load is not null) load.Unavailable += OnSubtitleUnavailable;
        control.StatusChanged += OnStatus;
        control.TracksChanged += OnTracks;
        if (attempt.Handle is IPlayerHostMessages host) host.HostMessageReceived += OnHost;
        attempt.Unsubscribe = () =>
        {
            if (load is not null) load.Unavailable -= OnSubtitleUnavailable;
            if (attempt.Handle is IPlayerWindowPin unpin) unpin.TopMostChanged -= OnTopMost;
            control.StatusChanged -= OnStatus;
            control.TracksChanged -= OnTracks;
            if (attempt.Handle is IPlayerHostMessages messages) messages.HostMessageReceived -= OnHost;
        };
    }
}
