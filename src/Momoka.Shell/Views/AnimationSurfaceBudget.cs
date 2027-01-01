namespace Momoka.Shell.Views;

/// <summary>Retains native pixel reservations until cancelled decoding actually exits or a held frame clears.</summary>
internal sealed class AnimationSurfaceBudget(long capacity)
{
    private readonly object _gate = new();
    private long _used;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // 可选的循环像素不排队，余量不够就沿用流式解码。
    internal IDisposable? TryReserve(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        lock (_gate) return TakeAvailable(bytes);
    }

    private IDisposable? TakeAvailable(long bytes)
    {
        if (bytes > capacity - _used) return null;
        _used += bytes;
        return new Reservation(this, bytes);
    }

    internal async Task<IDisposable> ReserveAsync(long bytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, capacity);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task changed;
            lock (_gate)
            {
                changed = _changed.Task;
                if (TakeAvailable(bytes) is { } reservation) return reservation;
            }
            await changed.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void Release(long bytes)
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            _used -= bytes;
            changed = _changed;
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        changed.TrySetResult();
    }

    private sealed class Reservation(AnimationSurfaceBudget owner, long bytes) : IDisposable
    {
        private AnimationSurfaceBudget? _owner = owner;

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(bytes);
    }
}
