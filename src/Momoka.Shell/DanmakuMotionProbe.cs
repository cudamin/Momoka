using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;

namespace Momoka.Shell;

/// <summary>Anonymous local motion segment; receipts identify real screen capture, never infer presented frames from Lua.</summary>
internal static class DanmakuMotionProbe
{
    internal readonly record struct Rectangle(int X, int Y, int Width, int Height);
    private sealed record Stamp(DateTimeOffset Utc, long Qpc);
    private sealed record Diagnostic(Stamp ReadingStarted, Stamp ReadingEnded, Dictionary<string, string?> Properties);
    private static readonly string[] DiagnosticProperties =
    [
        "video-sync", "display-sync-active", "display-fps", "estimated-display-fps",
        "user-data/momoka-danmaku-cadence-active", "user-data/momoka-danmaku-cadence-blocked",
        "user-data/momoka-danmaku-cadence-pending", "vf", "interpolation", "current-vo",
        "container-fps", "estimated-vf-fps", "speed", "video-speed-correction", "audio-speed-correction"
    ];

    internal static async Task RunAsync(IPlaybackHandle handle, IntPtr window, Rectangle video,
        string directory, string pipeline, Func<Rectangle, int> whitePixels, Action<string> write,
        CancellationToken token, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (handle is not IPlayerControl control || handle is not IPlayerHostMessages messages)
            throw new InvalidOperationException("弹幕运动探针缺少正式控制及脚本回执通道");
        delay ??= Task.Delay;
        if (!Native.IsWindowVisible(window) || Native.GetWindowThreadProcessId(window, out var process) == 0
            || process != (uint)Environment.ProcessId || !Native.GetClientRect(window, out var client)
            || client.Width <= 0 || client.Height <= 0)
            throw new InvalidOperationException("弹幕运动探针窗口不属于当前进程或客户区无效");
        var screen = new NativePoint();
        if (!Native.ClientToScreen(window, ref screen) || video.X < 0 || video.Y < 0
            || video.Width <= 0 || video.Height <= 0 || video.X + video.Width > client.Width
            || video.Y + video.Height > client.Height)
            throw new InvalidOperationException("弹幕运动探针的视频表面不在实际客户区内");
        const int fontSize = 36;
        var canvasScale = video.Height / 720d;
        var inset = Math.Max(2, (int)Math.Ceiling(4 * canvasScale));
        // The fixture sets a physical pixel font. The renderer scales lane padding in ASS coordinates.
        var glyphHeight = fontSize * 1.4 + 3 * canvasScale;
        var secondLineY = 16 * canvasScale + glyphHeight;
        var captureTop = (int)Math.Ceiling(secondLineY - 4 * canvasScale);
        var captureBottom = (int)Math.Floor(secondLineY + glyphHeight);
        var capture = new Rectangle(video.X + inset, video.Y + captureTop, video.Width - inset * 2,
            captureBottom - captureTop);
        if (capture.Width <= 0 || capture.Height <= 0) throw new InvalidOperationException("弹幕运动采样区域为空");
        var ready = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string transfer = "900001";
        string? file = null;
        Stamp? prepared = null, started = null, ended = null;
        Diagnostic? diagnosticsStarted = null, diagnosticsEnded = null;
        double? mediaStarted = null, mediaEnded = null;
        Exception? failure = null;
        var cleanupVerified = false;
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
        void Message(string key, string value)
        {
            if (key == MpvDanmaku.Ready && long.TryParse(value, out var serial) && serial > 0) ready.TrySetResult(serial);
            if (key == MpvDanmaku.Loaded && file is not null && value == file + ":" + transfer + ":2") loaded.TrySetResult(value);
        }
        messages.HostMessageReceived += Message;
        try
        {
            await Send(token, "set", "pause", "yes");
            await Until(() => Task.FromResult(control.Status.Paused), "暂停未生效", token);
            await Send(token, "seek", "0", "absolute+exact");
            await Until(async () => await handle.GetPositionAsync(token) is { } value && Math.Abs(value) < 0.15, "seek 0未生效", token);
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Ping);
            file = (await ready.Task.WaitAsync(TimeSpan.FromSeconds(3), token)).ToString(CultureInfo.InvariantCulture);
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Begin, file, transfer,
                JsonSerializer.Serialize(new
                {
                    show = true,
                    opacity = 100,
                    fontSize,
                    scaleWithWindow = false,
                    speed = 1,
                    area = 100,
                    density = 10,
                    borderStyle = 0,
                    preventOverlap = true
                }));
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Chunk, file, transfer,
                JsonSerializer.Serialize(Enumerable.Range(0, 2).Select(_ => new
                {
                    time = 0,
                    mode = 1,
                    color = 0xFFFFFF,
                    text = "MOMOKA MOTION 0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ"
                })));
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Commit, file, transfer);
            _ = await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
            prepared = Now();
            Publish("ready");
            // External capture can discover the receipt and attach while media remains paused.
            await delay(TimeSpan.FromSeconds(2), token);
            if (whitePixels(capture) != 0) throw new InvalidOperationException("第二行采样区域仍有其他白字，不能作为运动背景");
            await Send(token, "seek", "1", "absolute+exact");
            await Until(async () => await handle.GetPositionAsync(token) is { } value && Math.Abs(value - 1) < 0.15, "seek 1未生效", token);
            await Send(token, "set", "pause", "no");
            await Until(() => Task.FromResult(!control.Status.Paused), "恢复未生效", token);
            await delay(TimeSpan.FromMilliseconds(500), token);
            if (whitePixels(capture) < 10) throw new InvalidOperationException("第二行运动采样区域没有实际白色弹幕像素");
            // Keep native property queries outside the measured motion interval. Null means
            // unavailable; preserve mpv's own yes/no, numeric, and filter-list text verbatim.
            diagnosticsStarted = await ReadDiagnostic();
            mediaStarted = await handle.GetPositionAsync(token);
            started = Now();
            Publish("measure-start");
            await delay(TimeSpan.FromSeconds(2), token);
            ended = Now();
            mediaEnded = await handle.GetPositionAsync(token);
            diagnosticsEnded = await ReadDiagnostic();
            Publish("measure-end");
            if (mediaStarted is not { } first || mediaEnded is not { } last || !double.IsFinite(first)
                || !double.IsFinite(last) || last - first < 1.5 || last - first > 2.5)
                throw new InvalidOperationException("运动采样期间媒体未按实时连续推进，可能停顿或已跨越片尾");
            write("通过：已执行两秒真实弹幕运动片段；流畅度由外部实屏逐帧采样判定，本回执不宣称呈现帧率通过。");
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                if (file is not null)
                {
                    // Removing the owned overlay must still be attempted if pausing fails.
                    try
                    {
                        await Send(cleanup.Token, "set", "pause", "yes");
                        await Until(() => Task.FromResult(control.Status.Paused), "清除前暂停未生效", cleanup.Token);
                    }
                    catch (Exception pauseError) { failure = failure is null ? pauseError : new AggregateException(failure, pauseError); }
                    await Send(cleanup.Token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Clear, file, "900002");
                    await delay(TimeSpan.FromMilliseconds(250), cleanup.Token);
                    if (whitePixels(capture) != 0) throw new InvalidOperationException("清除后实屏仍残留白色弹幕像素");
                    cleanupVerified = true;
                }
                await Send(cleanup.Token, "set", "pause", "no");
                await Until(() => Task.FromResult(!control.Status.Paused), "探针收尾恢复未生效", cleanup.Token);
            }
            catch (Exception cleanupError) { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            finally { messages.HostMessageReceived -= Message; }
        }
        Publish(failure is null ? "complete" : "failed");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();

        async Task Send(CancellationToken cancellation, params string[] command)
        {
            if (!await control.CommandAsync(command, cancellation))
                throw new InvalidOperationException("弹幕运动探针命令被拒绝：" + string.Join(' ', command.Take(3)));
        }
        async Task<Diagnostic> ReadDiagnostic()
        {
            var readingStarted = Now();
            var properties = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var property in DiagnosticProperties)
                properties.Add(property, await handle.GetTextAsync(property, token));
            return new Diagnostic(readingStarted, Now(), properties);
        }
        async Task Until(Func<Task<bool>> condition, string error, CancellationToken cancellation)
        {
            for (var attempt = 0; attempt < 50; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (await condition()) return;
                await delay(TimeSpan.FromMilliseconds(40), cancellation);
            }
            throw new TimeoutException(error);
        }
        void Publish(string phase)
        {
            if (!Native.GetClientRect(window, out var currentClient) || currentClient.Width != client.Width
                || currentClient.Height != client.Height) throw new InvalidOperationException("运动采样窗口尺寸发生变化，原ROI已失效");
            var currentOrigin = new NativePoint();
            if (!Native.ClientToScreen(window, ref currentOrigin) || currentOrigin.X != screen.X || currentOrigin.Y != screen.Y)
                throw new InvalidOperationException("运动采样窗口位置发生变化，原ROI已失效");
            Directory.CreateDirectory(directory);
            var name = phase == "ready" ? "danmaku-motion-ready.json" : "danmaku-motion-" + phase + ".json";
            var path = Path.Combine(directory, name);
            var receipt = new
            {
                phase,
                pipeline,
                pid = Environment.ProcessId,
                hwnd = window.ToInt64(),
                client_rectangle = new Rectangle(0, 0, client.Width, client.Height),
                client_screen_origin = new { x = screen.X, y = screen.Y },
                video_rectangle_client = video,
                capture_rectangle_client = capture,
                qpc_frequency = Stopwatch.Frequency,
                prepared,
                started,
                ended,
                capture_lane = 2,
                fixture_font_size = fontSize,
                fixture_comment_count = 2,
                media_started_seconds = mediaStarted,
                media_ended_seconds = mediaEnded,
                diagnostics_started = diagnosticsStarted,
                diagnostics_ended = diagnosticsEnded,
                capture_preparation_seconds = 2,
                motion_warmup_milliseconds = 500,
                measurement_seconds = 2,
                cleanup_verified = cleanupVerified,
                failure = failure?.GetType().Name,
                coverage = "Real local playback commands and screen pixel presence; external screen capture must judge presented motion."
            };
            var pending = path + ".tmp";
            File.WriteAllText(pending, JsonSerializer.Serialize(receipt, jsonOptions) + "\n");
            File.Move(pending, path, overwrite: true);
            write("弹幕运动采集回执：" + path);
        }
    }

    private static Stamp Now() => new(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp());
}
