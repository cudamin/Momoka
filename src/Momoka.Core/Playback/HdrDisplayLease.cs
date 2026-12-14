using Momoka.Mpv;

namespace Momoka.Playback;

internal enum HdrLeaseStatus { None, Active, Manual, Denied, Unconfirmed, RestoreFailed, Stale }

internal sealed record HdrLeaseResult(HdrDisplay Display, HdrLeaseStatus Status);

/// <summary>
/// Playback serializes updates and stops the previous file worker before handoff. Only a verified
/// off → on transition creates an obligation. A late native call cannot mutate this state.
/// </summary>
internal sealed class HdrDisplayLease(IHdrDisplayControl control, TimeSpan? timeout = null)
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(2);
    private readonly Dictionary<string, HdrLeaseStatus> _blocked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _observedOn = new(StringComparer.Ordinal);
    private long _generation;
    private HdrDisplay? _owner;
    private Task? _pending;

    internal long? OwnerGeneration { get; private set; }

    internal async Task<HdrLeaseResult> UpdateAsync(long generation, HdrDisplay display, bool requested,
        Func<bool> isCurrent, Func<bool> authorized, Func<Task<bool>>? confirmSource = null,
        Func<bool>? windowMatches = null)
    {
        if (generation < _generation || !isCurrent()) return new(display, HdrLeaseStatus.Stale);
        if (generation != _generation)
        {
            _generation = generation;
            _blocked.Clear();
            _observedOn.Clear();
        }

        if (requested && display.Suspended && authorized()) return new(display, HdrLeaseStatus.None);
        if (_owner is { } owner && (owner.Id != display.Id || !requested || !authorized()))
        {
            var restored = await ReleaseAsync(OwnerGeneration!.Value, isCurrent).ConfigureAwait(false);
            if (owner.Id == display.Id || restored.Status is HdrLeaseStatus.Stale
                or HdrLeaseStatus.RestoreFailed or HdrLeaseStatus.Unconfirmed) return restored;
        }
        if (!requested || !authorized()) return new(display, HdrLeaseStatus.None);
        if (!isCurrent()) return new(display, HdrLeaseStatus.Stale);
        if (display.UserEnabledButInactive && _owner is null)
        {
            // If the user clears the saved preference next, do not turn it back on during this file.
            _observedOn.Add(display.Id);
            return new(display, HdrLeaseStatus.None);
        }
        if (!Usable(display)) return _owner is null ? new(display, HdrLeaseStatus.Denied)
            : Block(display, HdrLeaseStatus.Unconfirmed);
        if (_blocked.TryGetValue(display.Id, out var status)) return new(display, status);
        if (display.Enabled == false && (_owner is not null || _observedOn.Contains(display.Id)))
            return Block(display, HdrLeaseStatus.Manual);
        if (display.Enabled == true)
        {
            _observedOn.Add(display.Id);
            // The worker has just resolved the physical output. A stable observation needs no
            // second enumeration. Transferring an obligation still needs a fresh read below.
            if (_owner is null) return new(display, HdrLeaseStatus.None);
            if (OwnerGeneration == generation) return new(display, HdrLeaseStatus.Active);
        }

        HdrDisplay current;
        try
        {
            current = await InvokeAsync(_ => control.Read(display.Id)).ConfigureAwait(false);
            if (!isCurrent()) return new(display, HdrLeaseStatus.Stale);
            if (current.Id != display.Id || !Usable(current)) return Block(display, HdrLeaseStatus.Unconfirmed);
            if (current.Enabled == true)
            {
                _observedOn.Add(current.Id);
                if (_owner is null) return new(current, HdrLeaseStatus.None);
                if (!authorized()) return await ReleaseAsync(OwnerGeneration!.Value, isCurrent).ConfigureAwait(false);
                OwnerGeneration = generation;
                return new(current, HdrLeaseStatus.Active);
            }
            if (_owner is not null || _observedOn.Contains(current.Id)) return Block(current, HdrLeaseStatus.Manual);
            if (!display.CanSwitch || !current.CanSwitch) return new(current, HdrLeaseStatus.Denied);

            if (confirmSource is not null && !await confirmSource().ConfigureAwait(false))
                return new(current, HdrLeaseStatus.Stale);
            var accepted = await SetAsync(current.Id, true, () => isCurrent() && authorized()
                && (windowMatches?.Invoke() ?? true) && isCurrent() && authorized()).ConfigureAwait(false);
            if (accepted is null) return new(current, HdrLeaseStatus.Stale);
            if (!accepted.Value) return Block(current, HdrLeaseStatus.Denied);
            current = await InvokeAsync(_ => control.Read(display.Id)).ConfigureAwait(false);
            if (current.Id != display.Id || !Usable(current) || current.Enabled != true)
                return Block(display, HdrLeaseStatus.Unconfirmed);
        }
        catch (OperationCanceledException) when (!isCurrent()) { return new(display, HdrLeaseStatus.Stale); }
        catch (Exception)
        {
            // A failed call may have reached Windows. Never infer ownership from a later observation.
            return Block(display, HdrLeaseStatus.Unconfirmed);
        }

        _owner = current;
        OwnerGeneration = generation;
        if (!isCurrent()) return new(current, HdrLeaseStatus.Stale);
        if (!authorized()) return await ReleaseAsync(generation, isCurrent).ConfigureAwait(false);
        return new(current, HdrLeaseStatus.Active);
    }

    internal async Task<HdrLeaseResult> ReleaseAsync(long generation, Func<bool> isCurrent)
    {
        if (_owner is not { } owner) return new(new(), HdrLeaseStatus.None);
        if (generation != OwnerGeneration || !isCurrent()) return new(owner, HdrLeaseStatus.Stale);
        try
        {
            var current = await InvokeAsync(_ => control.Read(owner.Id)).ConfigureAwait(false);
            if (!isCurrent()) return new(owner, HdrLeaseStatus.Stale);
            if (current.Id != owner.Id || !Usable(current)) return Block(owner, HdrLeaseStatus.Unconfirmed);
            if (current.Enabled == false) return Block(current, HdrLeaseStatus.Manual);
            if (!current.CanSwitch) return Block(current, HdrLeaseStatus.RestoreFailed);
            var accepted = await SetAsync(owner.Id, false, isCurrent).ConfigureAwait(false);
            if (accepted is null) return new(current, HdrLeaseStatus.Stale);
            if (!accepted.Value) return Block(current, HdrLeaseStatus.RestoreFailed);
            var verified = await InvokeAsync(_ => control.Read(owner.Id)).ConfigureAwait(false);
            if (verified.Id != owner.Id || !Usable(verified) || verified.Enabled != false)
                return Block(owner, HdrLeaseStatus.RestoreFailed);
            Forget(owner.Id);
            return new(verified, HdrLeaseStatus.None);
        }
        catch (Exception)
        {
            return Block(owner, HdrLeaseStatus.RestoreFailed);
        }
    }

    private static bool Usable(HdrDisplay display) => !string.IsNullOrWhiteSpace(display.Id)
        && display is { Supported: true, Enabled: not null, WideColorOnly: false, Suspended: false, UserEnabledButInactive: false };

    private void Forget(string id)
    {
        _owner = null;
        OwnerGeneration = null;
        _observedOn.Remove(id);
    }

    private HdrLeaseResult Block(HdrDisplay display, HdrLeaseStatus status)
    {
        Forget(display.Id);
        _blocked[display.Id] = status;
        return new(status is HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed
            ? display with { Enabled = null } : display, status);
    }

    // The platform may need to enumerate displays again before the actual write. If the
    // request became stale in that interval, keep a pending restore available for handoff.
    private Task<bool?> SetAsync(string id, bool enabled, Func<bool> allowed) => InvokeAsync<bool?>(token =>
    {
        var current = true;
        bool StillAllowed() => current = current && allowed() && !token.IsCancellationRequested;
        if (!StillAllowed()) return null;
        var accepted = control.SetEnabled(id, enabled, StillAllowed);
        return current ? accepted : null;
    });

    private async Task<T> InvokeAsync<T>(Func<CancellationToken, T> call)
    {
        // WaitAsync cannot stop a synchronous Windows call. Keep its slot occupied even after
        // the deadline, and cancel work that never reached a thread before the timeout.
        if (_pending is { IsCompleted: false }) throw new TimeoutException();
        using var deadline = new CancellationTokenSource(_timeout);
        var token = deadline.Token;
        var task = Task.Run(() => call(token), token);
        _pending = task;
        try { return await task.WaitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }
}
