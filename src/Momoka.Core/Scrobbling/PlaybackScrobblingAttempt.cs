namespace Momoka.Scrobbling;

/// <summary>Two monotonic transitions, serialized away from the player event thread.</summary>
public sealed class PlaybackScrobblingAttempt
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly object _gate = new();
    private readonly double _completionFraction;
    private readonly bool _usePlayerDuration;
    private double _completionSeconds;
    private readonly TimeSpan _syncTimeout;
    private readonly Func<bool> _isAllowed;
    private readonly Func<bool, CancellationToken, Task> _sync;
    private readonly Action<string>? _failed;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _cancellation;
    private Task _tail = Task.CompletedTask;
    private Task? _finish;
    private bool _started;
    private bool _startQueued;
    private bool _completionQueued;
    private bool _closed;

    public PlaybackScrobblingAttempt(long durationTicks, int percent, Func<bool> isAllowed,
        Func<bool, CancellationToken, Task> sync, CancellationToken sourceLifetime, Action<string>? failed = null,
        TimeSpan? syncTimeout = null, CancellationToken additionalLifetime = default)
    {
        _completionFraction = Math.Clamp(percent, 50, 100) / 100d;
        _usePlayerDuration = durationTicks <= 0;
        _completionSeconds = _usePlayerDuration
            ? double.PositiveInfinity
            : durationTicks / (double)TimeSpan.TicksPerSecond * _completionFraction;
        _isAllowed = isAllowed;
        _sync = sync;
        _failed = failed;
        _syncTimeout = syncTimeout is { } requested && requested > TimeSpan.Zero ? requested : Timeout;
        _lifetime = additionalLifetime.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(sourceLifetime, additionalLifetime)
            : CancellationTokenSource.CreateLinkedTokenSource(sourceLifetime);
        _cancellation = _lifetime.Token;
    }

    public void Observe(double? seconds, bool started, double? durationSeconds = null)
    {
        lock (_gate)
        {
            if (_closed) return;
            if (_usePlayerDuration && durationSeconds is > 0 and var duration && double.IsFinite(duration))
                _completionSeconds = duration * _completionFraction;
            ObserveLocked(seconds, started);
        }
    }

    public Task FinishAsync(double? realPosition, bool started) => FinishAsync(realPosition, started, Timeout);

    internal Task FinishAsync(double? realPosition, bool started, TimeSpan waitForSync)
    {
        lock (_gate)
        {
            if (_finish is not null) return _finish;
            ObserveLocked(realPosition, started);
            _closed = true;
            return _finish = FinishCoreAsync(_tail, waitForSync);
        }
    }

    private void ObserveLocked(double? seconds, bool started)
    {
        _started |= started;
        if (!_started) return;
        if (!_startQueued)
        {
            _startQueued = true;
            QueueLocked(false);
        }
        if (!_completionQueued && seconds is { } position && double.IsFinite(position)
            && position >= 0 && position >= _completionSeconds)
        {
            _completionQueued = true;
            QueueLocked(true);
        }
    }

    private void QueueLocked(bool completed)
    {
        var previous = _tail;
        _tail = Task.Run(() => RunAsync(previous, completed));
    }

    private async Task RunAsync(Task previous, bool completed)
    {
        try
        {
            await previous.ConfigureAwait(false);
            if (_cancellation.IsCancellationRequested || !_isAllowed()) return;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_cancellation);
            deadline.CancelAfter(_syncTimeout);
            await _sync(completed, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!_cancellation.IsCancellationRequested && _isAllowed()) ReportFailure("观看记录同步超时，请检查登录状态");
        }
        catch (Exception)
        {
            if (!_cancellation.IsCancellationRequested && _isAllowed()) ReportFailure("观看记录同步失败，请检查登录状态和网络连接");
        }
    }

    private async Task FinishCoreAsync(Task pending, TimeSpan waitForSync)
    {
        // The drain task owns the token source until both queued stages have settled. Playback
        // may return earlier, while source revocation and each stage's own deadline still apply.
        var drain = DisposeAfterAsync(pending);
        try { await drain.WaitAsync(waitForSync).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // Only the foreground wait expired; DisposeAfterAsync still observes the sync result.
        }
    }

    private async Task DisposeAfterAsync(Task pending)
    {
        try { await pending.ConfigureAwait(false); }
        catch (Exception) { ReportFailure("结束观看记录同步时出错"); }
        finally { _lifetime.Dispose(); }
    }

    private void ReportFailure(string message)
    {
        try { _failed?.Invoke(message); }
        catch (Exception) { /* A notice must never interrupt playback. */ }
    }
}
