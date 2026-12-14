using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;

namespace Momoka.Shell;

/// <summary>Run the actual file worker against a mounted window. A write cannot reach the system.</summary>
internal sealed class HdrPlaybackProbe : IHdrDisplayControl
{
    public HdrDisplay Read(string id) => throw new InvalidOperationException("只读探针不允许接管显示器");
    public bool SetEnabled(string id, bool enabled) => throw new InvalidOperationException("只读探针禁止切换 HDR");

    internal static async Task CheckAsync(IPlaybackHandle handle, nint window, bool integrated,
        CancellationToken token, Action<string> write, string expectedContext = "d3d11")
    {
        var file = (IFileScopedPlayerControl)handle;
        var display = new WindowsHdrDisplay();
        var version = await handle.GetTextAsync("mpv-version", token);
        var api = await handle.GetTextAsync("current-gpu-context", token);
        var source = HdrOutput.Decode(await handle.GetTextAsync("video-params/gamma", token));
        var first = await Task.Run(() => display.FromWindow(window, ""), token);
        write($"HDR Windows={Environment.OSVersion.Version} mpv={version} context={api} integrated={integrated} "
            + $"source={source} display={first.Number} supported={first.Supported} enabled={first.Enabled} bits={first.Bits}");
        if (source == VideoRange.Unknown) throw new InvalidOperationException("未核实片源传输曲线");
        if (api != expectedContext) throw new InvalidOperationException($"图形接口不符，期望 {expectedContext}，实际 {api}");
        if (first.Id.Length == 0) throw new InvalidOperationException("未能确认当前视频窗口所在屏幕");
        foreach (var mode in new[] { "", "passthrough", "tonemap" })
        {
            var receipt = new TaskCompletionSource<HdrPlaybackInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prefs = new HdrPreferences(mode, false, false, null, null);
            var session = new HdrPlayback(handle, file, file.FileGeneration, prefs, () => !token.IsCancellationRequested,
                () => false, (native, previous) =>
                {
                    if (integrated ? native.HasValue : native != window) throw new InvalidOperationException("视频窗口不匹配");
                    return display.FromWindow(window, previous);
                }, info => { if (info.Source != VideoRange.Pending) receipt.TrySetResult(info); },
                new HdrDisplayLease(new HdrPlaybackProbe()), 1);
            session.Start();
            try
            {
                var info = await receipt.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
                write(HdrText.Describe(info));
                var expected = first is { Supported: true, Enabled: true } && source is VideoRange.Pq or VideoRange.Hlg
                    && mode != "tonemap" ? HdrTarget.Pq : HdrTarget.Sdr;
                if (info.Source != source || info.Actual != expected || info.Screen.Number != first.Number)
                    throw new InvalidOperationException($"播放或回读不符：期望 {source}/{expected}，实际 {info.Source}/{info.Actual}");
            }
            finally { await session.StopAsync(); }
        }
        var last = await Task.Run(() => display.FromWindow(window, first.Id), token);
        if (last.Id != first.Id || last.Enabled != first.Enabled) throw new InvalidOperationException("探针期间目标屏或系统状态变化");
        write($"HDR display={last.Number} enabledAfter={last.Enabled} writes=0");
    }
}
