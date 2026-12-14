using System.Globalization;
using Momoka.Diagnostics;
using Momoka.Mpv;

namespace Momoka.Playback;

/// <summary>Only a verified render target is displayed. Screen ids never leave the live session.</summary>
public sealed record HdrPlaybackInfo(VideoRange Source, HdrPreferences Preferences, HdrDisplay Screen,
    HdrOutput Requested, HdrTarget Actual, HdrReason Reason);

/// <summary>One worker per native file, including while paused. Coalesce resize and mode changes here.</summary>
internal sealed class HdrPlayback(IPlaybackHandle handle, IFileScopedPlayerControl file, long generation,
    HdrPreferences initial, Func<bool> current, Func<bool> authorized, Func<nint?, string, HdrDisplay> display,
    Action<HdrPlaybackInfo> publish, HdrDisplayLease lease, long playbackGeneration)
{
    private readonly SemaphoreSlim _changed = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task _worker = Task.CompletedTask;
    private HdrPreferences _preferences = initial;
    private string _screenId = "";
    private readonly long _started = Environment.TickCount64;
    private HdrPlaybackInfo? _last;
    private (string Id, VideoRange Source, HdrPreferences Mode, bool Supported)? _failed;
    private int _retry;
    private int _revoked;
    private volatile HdrDisplay? _screen;
    private nint? _window;
    private bool _needsCheck;
    private string? _track;
    private Task<HdrDisplay>? _displayRead;

    internal HdrDisplay? Screen => _screen;
    internal void Start() => _worker = Task.Run(RunAsync);

    internal async Task StopAsync()
    {
        _stop.Cancel();
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }

    internal void ChangeMode(string? mode)
    {
        if (mode is not null)
            Volatile.Write(ref _preferences, Volatile.Read(ref _preferences) with { Mode = mode, Temporary = false });
        Interlocked.Exchange(ref _retry, 1);
        Wake();
    }

    internal void Revoke()
    {
        Interlocked.Exchange(ref _revoked, 1);
        Wake();
    }

    private void Wake()
    {
        lock (_changed)
        {
            if (_changed.CurrentCount == 0) _changed.Release();
        }
    }

    private bool Current => current() && file.FileGeneration == generation && !handle.WasHandedOver;

    private async Task RunAsync()
    {
        var token = _stop.Token;
        try
        {
            while (Current && !token.IsCancellationRequested)
            {
                try { await RefreshAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception)
                {
                    await RecoverAsync(token).ConfigureAwait(false);
                }
                var delay = _last is null or { Source: VideoRange.Pending } ? 120 : 900;
                await _changed.WaitAsync(delay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task<string?> ReadAsync(string name, CancellationToken token) =>
        await handle.GetTextAsync(name, token).WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);

    private async Task RecoverAsync(CancellationToken token)
    {
        var preferences = Volatile.Read(ref _preferences);
        bool Live() => Current && !token.IsCancellationRequested && ReferenceEquals(preferences, Volatile.Read(ref _preferences));
        if (!Live()) return;
        _screen = null;
        if (lease.OwnerGeneration is { } owner)
        {
            var released = await lease.ReleaseAsync(owner, Live).ConfigureAwait(false);
            _needsCheck |= released.Status is HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed;
        }
        var fallback = HdrOutput.Decide(preferences, VideoRange.Unknown, new());
        var actual = await ApplyAsync(fallback, Live, token).ConfigureAwait(false);
        if (Live()) Publish(new(VideoRange.Unknown, preferences, new(), fallback, actual,
            _needsCheck ? HdrReason.CheckWindows : HdrReason.OutputFailed));
    }

    private async Task<HdrTarget> ReadTargetAsync(CancellationToken token) => HdrOutput.ReadTarget(
        await ReadAsync("video-target-params/gamma", token).ConfigureAwait(false),
        await ReadAsync("video-target-params/primaries", token).ConfigureAwait(false));

    private async Task<VideoRange> SourceAsync(CancellationToken token)
    {
        if (handle is IPlayerControl { Status.Loaded: true })
        {
            var vid = await ReadAsync("vid", token).ConfigureAwait(false);
            if (vid == "no") return VideoRange.NoVideo;
            if (int.TryParse(vid, out var track) && track > 0)
            {
                var range = HdrOutput.Decode(await ReadAsync("video-params/gamma", token).ConfigureAwait(false));
                if (range != VideoRange.Unknown && vid == await ReadAsync("vid", token).ConfigureAwait(false))
                {
                    _track = vid;
                    return range;
                }
            }
        }
        return Environment.TickCount64 - _started < 4000 ? VideoRange.Pending : VideoRange.Unknown;
    }

    private async Task<HdrDisplay> ScreenAsync(CancellationToken token)
    {
        nint? window = null;
        if (handle.PictureInHostWindow != true)
        {
            var id = await ReadAsync("window-id", token).ConfigureAwait(false);
            if (!long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hwnd) || hwnd <= 0)
                return new();
            window = (nint)hwnd;
        }
        _window = window;
        // A slow driver must not hold up Stop or accumulate reads after its deadline.
        if (_displayRead is { IsCompleted: false }) return new();
        var previous = _screenId;
        _displayRead = Task.Run(() => display(window, previous), token);
        HdrDisplay screen;
        try { screen = await _displayRead.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
        catch (Exception) when (!token.IsCancellationRequested) { return new(); }
        if (screen.Id.Length > 0) _screenId = screen.Id;
        return screen;
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref _retry, 0) != 0) { _last = null; _failed = null; }
        var preferences = Volatile.Read(ref _preferences);
        bool Live() => Current && !token.IsCancellationRequested && ReferenceEquals(preferences, Volatile.Read(ref _preferences));
        var source = await SourceAsync(token).ConfigureAwait(false);
        if (!Live()) return;
        if (source == VideoRange.Pending && handle is not IPlayerControl { Status.Loaded: true })
        {
            Publish(new(source, preferences, new(), HdrOutput.Decide(preferences, source, new()), HdrTarget.Unknown, HdrReason.Pending));
            return;
        }
        var screen = await ScreenAsync(token).ConfigureAwait(false);
        if (!Live()) return;
        bool Permission() => Volatile.Read(ref _revoked) == 0 && authorized();
        _screen = screen;
        if (screen.Suspended && Permission() && source is VideoRange.Pq or VideoRange.Hlg) return;
        var path = await SupportedPathAsync(token).ConfigureAwait(false);
        var mode = Permission() ? preferences : preferences with { Temporary = false };
        var key = (screen.Id, source, mode, path);
        if (_failed != key) _failed = null;
        var output = HdrOutput.Decide(mode, source, screen, path);
        var trackSwitch = _failed is null && mode.Temporary && mode.Mode == "passthrough"
            && source is VideoRange.Pq or VideoRange.Hlg
            && output.Reason is HdrReason.WindowsOn or HdrReason.WindowsInactive or HdrReason.SwitchPending;
        if (trackSwitch || lease.OwnerGeneration.HasValue && (source != VideoRange.Pending || !Permission()))
        {
            var expected = screen;
            var track = _track;
            var window = _window;
            async Task<bool> ConfirmSourceAsync() => await SourceAsync(token).ConfigureAwait(false) == source
                && _track == track && await SupportedPathAsync(token).ConfigureAwait(false) && Live();
            bool SameScreen() => display(window, expected.Id).Id == expected.Id;
            var result = await lease.UpdateAsync(playbackGeneration, screen, trackSwitch, Live, Permission,
                ConfirmSourceAsync, SameScreen).ConfigureAwait(false);
            if (!Live() || result.Status == HdrLeaseStatus.Stale) return;
            _needsCheck |= result.Status is HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed;
            if (screen != result.Display) screen = await ScreenAsync(token).ConfigureAwait(false);
            if (screen.Id != expected.Id) { Wake(); return; }
            output = HdrOutput.Decide(mode, source, screen, path);
            if (result.Status is HdrLeaseStatus.Denied or HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed)
                output = Fallback() with { Reason = HdrReason.SwitchFailed };
            else if (result.Status == HdrLeaseStatus.Manual && screen.Enabled == false)
                output = output with { Reason = HdrReason.UserChanged };
        }
        if (_failed is not null) output = Fallback();
        if (_needsCheck) output = output with { Reason = HdrReason.CheckWindows };
        if (!Live()) return;
        _screen = screen;
        var info = new HdrPlaybackInfo(source, mode, screen with { Id = "" }, output, HdrTarget.Unknown, output.Reason);
        if (source == VideoRange.NoVideo) { Publish(info); return; }
        var same = _last is not null && _last with { Actual = HdrTarget.Unknown } == info;
        if (same && _last!.Actual == HdrTarget.Unknown) return;
        if (same && await ReadTargetAsync(token).ConfigureAwait(false) == output.Target) return;
        if (!Live()) return;
        var target = await ApplyAsync(output, Live, token).ConfigureAwait(false);
        if (!Live()) return;
        if (target == HdrTarget.Unknown && output.Target == HdrTarget.Pq)
        {
            _failed = key;
            var release = await lease.ReleaseAsync(lease.OwnerGeneration ?? playbackGeneration, Live).ConfigureAwait(false);
            _needsCheck |= release.Status is HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed;
            screen = await ScreenAsync(token).ConfigureAwait(false);
            output = Fallback();
            target = await ApplyAsync(output, Live, token).ConfigureAwait(false);
        }
        if (!Live()) return;
        if (await ScreenAsync(token).ConfigureAwait(false) != screen || !Live()
            || await SourceAsync(token).ConfigureAwait(false) != source) { Wake(); return; }
        _screen = screen;
        if (target == HdrTarget.Unknown && source != VideoRange.Pending) output = output with { Reason = HdrReason.OutputFailed };
        Publish(info with
        {
            Screen = screen with { Id = "" },
            Requested = output,
            Actual = target,
            Reason = _needsCheck ? HdrReason.CheckWindows : output.Reason
        });

        HdrOutput Fallback() => HdrOutput.Decide(mode, VideoRange.Unknown, screen) with { Reason = HdrReason.OutputFailed };
    }

    private async Task<bool> SupportedPathAsync(CancellationToken token)
    {
        if (await ReadAsync("current-vo", token).ConfigureAwait(false) != "gpu-next") return false;
        var context = await ReadAsync("current-gpu-context", token).ConfigureAwait(false);
        return context == "d3d11" || handle.PictureInHostWindow == false && context == LibMpvPipelinePolicy.VulkanContext;
    }

    private async Task<HdrTarget> ApplyAsync(HdrOutput output, Func<bool> live, CancellationToken token)
    {
        try
        {
            var accepted = true;
            foreach (var (name, value) in HdrOptions.TargetOptions(output))
            {
                if (!live()) return HdrTarget.Unknown;
                if (await ReadAsync(name, token).ConfigureAwait(false) == value) continue;
                if (!live()) return HdrTarget.Unknown;
                accepted &= await file.CommandForFileAsync(generation, ["set", name, value], token)
                    .WaitAsync(token).ConfigureAwait(false);
                if (!accepted && output.Target == HdrTarget.Pq) return HdrTarget.Unknown;
            }
            if (!accepted) return HdrTarget.Unknown;
            for (var i = 0; i < 8 && live(); i++)
            {
                if (i != 0) await Task.Delay(100, token).ConfigureAwait(false);
                if (await ReadTargetAsync(token).ConfigureAwait(false) == output.Target) return output.Target;
            }
        }
        catch (Exception) when (!token.IsCancellationRequested) { Log.Warn("playback", "无法核实渲染目标"); }
        return HdrTarget.Unknown;
    }

    private void Publish(HdrPlaybackInfo info)
    {
        if (!Current || _last == info) return;
        _last = info;
        publish(info);
    }
}
