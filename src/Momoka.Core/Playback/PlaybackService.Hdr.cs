using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Mpv;

namespace Momoka.Playback;

public sealed partial class PlaybackService
{
    // null HWND explicitly denotes the integrated client area. A missing standalone HWND never does.
    private Func<nint?, string, HdrDisplay>? _readDisplay;
    private volatile HdrPlayback? _hdr;
    private volatile HdrPlaybackInfo? _hdrInfo;
    private HdrDisplayLease? _hdrLease;
    private CancellationTokenSource? _hdrHandoff;

    public HdrPlaybackInfo? HdrInfo => _hdrInfo;
    public bool HasHdrDisplay => _readDisplay is not null;
    public bool ManagesHdr => _hdr is not null;
    public event Action<long, HdrPlaybackInfo>? HdrChanged;
    public event Action? HdrRestoreUnconfirmed;

    public void AttachHdr(Func<nint?, string, HdrDisplay> readDisplay, IHdrDisplayControl control)
    {
        _readDisplay = readDisplay;
        _hdrLease = new(control);
    }

    public Task<HdrDisplay> ReadHdrDisplayAsync()
    {
        if (_readDisplay is not { } query || settings.Mpv.Backend != MpvBackendKind.BuiltInLibMpv)
            return Task.FromResult(new HdrDisplay());
        var integrated = settings.Mpv.Pipeline == VideoPipelineKind.Integrated;
        if (!integrated && _current?.PictureInHostWindow == false && _hdr?.Screen is { } current) return Task.FromResult(current);
        if (!integrated || _current?.PictureInHostWindow == false)
            return Task.FromResult(new HdrDisplay());
        return Task.Run(() => query(null, ""));
    }

    private async Task<HdrDisplay?> InitialHdrDisplayAsync(PlaybackTicket ticket, CancellationToken token)
    {
        if (ticket.AudioOnly || _readDisplay is not { } query || settings.Mpv.Backend != MpvBackendKind.BuiltInLibMpv
            || settings.Mpv.Pipeline != VideoPipelineKind.Integrated) return null;
        try { return await Task.Run(() => query(null, ""), token).WaitAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false); }
        catch (Exception) when (!token.IsCancellationRequested) { return new(); }
    }

    public void RevokeTemporaryHdr()
    {
        if (_hdr is { } active) active.Revoke();
        else _ = ReleaseIdleHdrAsync();
    }

    public bool SetHdrMode(long generation, long? fileGeneration, string? mode)
    {
        var hdr = _hdr;
        if (hdr is null || mode is not (null or "" or "tonemap" or "passthrough") || _active is not { } attempt
            || !IsCurrent(attempt) || generation != attempt.Generation || fileGeneration != attempt.FileGeneration
            || fileGeneration != ActiveFileGeneration || !ReferenceEquals(hdr, _hdr)) return false;
        hdr.ChangeMode(mode);
        return true;
    }

    private void StartHdr(PlayingAttempt attempt, CancellationToken lifetime)
    {
        if (attempt.Request.Hdr is not { } preferences || _readDisplay is not { } query || _hdrLease is not { } lease
            || attempt.Handle is not IFileScopedPlayerControl file || attempt.FileGeneration is not { } generation
            || attempt.BackendKind != MpvBackendKind.BuiltInLibMpv || attempt.Handle.PictureInHostWindow is null
            || !attempt.Handle.HasControlChannel || attempt.Handle.UsesCustomConfig) return;
        bool Current() => IsCurrent(attempt) && !lifetime.IsCancellationRequested;
        _hdr = new(attempt.Handle, file, generation, preferences, Current,
            () => settings.Video.TemporaryWindowsHdr, query, info =>
            {
                if (!Current()) return;
                _hdrInfo = info;
                Log.Debug(Category, $"HDR display={info.Screen.Number} source={info.Source} enabled={info.Screen.Enabled} "
                    + $"target={info.Actual} reason={info.Reason}");
                HdrChanged?.Invoke(attempt.Generation, info);
            }, lease, attempt.Generation);
        _hdr.Start();
    }

    private async Task EndHdrAsync(bool handoff = false)
    {
        if (_hdr is { } hdr) await hdr.StopAsync().ConfigureAwait(false);
        _hdr = null;
        _hdrInfo = null;
        if (_hdrLease?.OwnerGeneration is null) return;
        if (!handoff) await ReleaseHdrAsync().ConfigureAwait(false);
        else
        {
            // A caller may abandon auto-next before the next StartAsync. Bound the ownership gap.
            _hdrHandoff = new();
            _ = ReleaseIdleHdrAsync(_hdrHandoff.Token);
        }
    }

    private async Task AcceptHdrHandoffAsync(PlaybackRequest request)
    {
        _hdrHandoff?.Cancel();
        _hdrHandoff?.Dispose();
        _hdrHandoff = null;
        if (request.Hdr is not { Temporary: true } || !settings.Video.TemporaryWindowsHdr)
            await ReleaseHdrAsync().ConfigureAwait(false);
    }

    private async Task ReleaseIdleHdrAsync(CancellationToken handoff = default)
    {
        try
        {
            if (handoff.CanBeCanceled) await Task.Delay(TimeSpan.FromSeconds(5), handoff).ConfigureAwait(false);
            // A successor holds the gate throughout its playback and owns cleanup from admission.
            // A late stop must not wait until the successor exits or release its display privilege.
            if (!await _gate.WaitAsync(0, handoff).ConfigureAwait(false)) return;
            try { if (_active is null && !handoff.IsCancellationRequested) await ReleaseHdrAsync().ConfigureAwait(false); }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (handoff.IsCancellationRequested) { }
    }

    // Only under the playback gate, after the preceding file worker has drained.
    private async Task ReleaseHdrAsync()
    {
        if (_hdrLease is not { OwnerGeneration: { } owner } lease) return;
        var result = await lease.ReleaseAsync(owner, () => lease.OwnerGeneration == owner).ConfigureAwait(false);
        if (result.Status is HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed)
        {
            Log.Warn(Category, "Windows HDR 恢复未确认，请在系统显示设置检查");
            HdrRestoreUnconfirmed?.Invoke();
        }
    }
}
