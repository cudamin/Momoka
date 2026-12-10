using System.Globalization;
using System.Text.Json;
using Momoka.Mpv;
using Momoka.Playback;

namespace Momoka.Shell;

/// <summary>Controlled local text and receipts around the actual playback page's window transactions.</summary>
internal static class DanmakuHandoffProbe
{
    internal sealed record Snapshot(long Hwnd, int X, int Y, int Width, int Height, int MonitorHeight,
        bool Fullscreen, bool OverlayVisible, bool DanmakuAvailable, bool DanmakuShown);

    internal const string FixtureText = "MOMOKA 231 HANDOFF";
    private const string Transfer = "231001";

    internal static async Task RunAsync(IPlaybackHandle handle, string directory, Func<Snapshot> snapshot,
        Func<bool, CancellationToken, Task> changeWindow, Action<string> write, CancellationToken token,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (handle is not IPlayerControl control || handle is not IPlayerHostMessages messages)
            throw new InvalidOperationException("弹幕交接探针缺少真实控制和脚本回执通道");
        delay ??= Task.Delay;
        var originalPaused = control.Status.Paused;
        var ready = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? file = null;
        var sequence = 0;
        var stage = "prepared";
        var cleared = false;
        Exception? failure = null;
        void Message(string key, string value)
        {
            if (key == MpvDanmaku.Ready && long.TryParse(value, out var serial) && serial > 0) ready.TrySetResult(serial);
            if (key == MpvDanmaku.Loaded && file is not null && value == file + ":" + Transfer + ":1") loaded.TrySetResult();
        }
        messages.HostMessageReceived += Message;
        try
        {
            var initial = snapshot();
            Require(initial.DanmakuAvailable && initial.DanmakuShown && !initial.Fullscreen && !initial.OverlayVisible,
                "弹幕交接探针必须从弹幕已启用的稳定窗口化页面开始");
            await Pause(true, token);
            await Send(token, "seek", "1", "absolute+exact");
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Ping);
            file = (await ready.Task.WaitAsync(TimeSpan.FromSeconds(3), token)).ToString(CultureInfo.InvariantCulture);
            var appearance = JsonSerializer.Serialize(new
            {
                show = true,
                opacity = 100,
                fontSize = 36,
                monitorHeight = initial.MonitorHeight,
                scaleWithWindow = true,
                speed = 0.5,
                area = 50,
                density = 10,
                borderStyle = 0,
                preventOverlap = true,
                fontFamily = "Microsoft YaHei Semibold"
            });
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Begin, file, Transfer, appearance);
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Chunk, file, Transfer,
                JsonSerializer.Serialize(new[] { new { time = 0, mode = 5, color = 0xFF00FF, text = FixtureText } }));
            await Send(token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Commit, file, Transfer);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
            Publish("ready");
            await delay(TimeSpan.FromSeconds(2), token);
            foreach (var paused in new[] { false, true })
            {
                await Pause(paused, token);
                foreach (var fullscreen in new[] { true, false })
                {
                    stage = (paused ? "paused-" : "playing-") + (fullscreen ? "fullscreen" : "windowed");
                    sequence++;
                    // Keep the fixed text inside its lifetime without replacing its native file or Lua serial.
                    await Send(token, "seek", "1", "absolute+exact");
                    Require(snapshot().DanmakuAvailable && snapshot().DanmakuShown,
                        "全屏交接前真实页面已失去弹幕可用性");
                    Publish("before");
                    await changeWindow(fullscreen, token);
                    var actual = snapshot();
                    Require(actual.Fullscreen == fullscreen && !actual.OverlayVisible,
                        "真实全屏事务未落定或保留帧未收回");
                    Require(control.Status.Paused == paused, "真实全屏事务改变了本轮要求的暂停状态");
                    Publish("after");
                    await delay(TimeSpan.FromMilliseconds(400), token);
                }
            }
        }
        catch (Exception error) { failure = error; }
        finally
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    if (file is not null)
                    {
                        await Send(cleanup.Token, "script-message-to", MpvDanmaku.ScriptName, MpvDanmaku.Clear, file, "231002");
                        cleared = true;
                    }
                }
                finally { await Pause(originalPaused, cleanup.Token); }
            }
            catch (Exception cleanupError) { failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError); }
            finally { messages.HostMessageReceived -= Message; }
        }
        try { Publish(failure is null ? "complete" : "failed"); }
        catch (Exception reportError)
        {
            failure = failure is null ? reportError : new AggregateException(failure, reportError);
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        write("通过：匿名文字已沿真实播放页完成播放中及暂停全屏往返；字形与交接遮挡由外部实屏采样判断。");

        async Task Send(CancellationToken cancellation, params string[] command)
        {
            if (!await control.CommandAsync(command, cancellation))
                throw new InvalidOperationException("弹幕交接命令被拒绝：" + string.Join(' ', command.Take(3)));
        }
        async Task Pause(bool paused, CancellationToken cancellation)
        {
            await Send(cancellation, "set", "pause", paused ? "yes" : "no");
            for (var attempt = 0; attempt < 50; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (control.Status.Paused == paused) return;
                await delay(TimeSpan.FromMilliseconds(40), cancellation);
            }
            throw new TimeoutException("弹幕交接探针暂停状态未确认");
        }
        void Publish(string phase)
        {
            var current = snapshot();
            Require(current.Hwnd != 0 && current.Width > 0 && current.Height > 0 && current.MonitorHeight > 0,
                "弹幕交接回执缺少实际窗口几何");
            var receipt = new
            {
                phase,
                sequence,
                stage,
                pid = Environment.ProcessId,
                hwnd = current.Hwnd,
                client_rectangle = new { x = current.X, y = current.Y, width = current.Width, height = current.Height },
                monitor_height = current.MonitorHeight,
                font_size = 36,
                fixture_text = FixtureText,
                fixture_color = 0xFF00FF,
                paused = control.Status.Paused,
                fullscreen = current.Fullscreen,
                overlay_visible = current.OverlayVisible,
                danmaku_available = current.DanmakuAvailable,
                danmaku_shown = current.DanmakuShown,
                native_file_serial = file,
                loaded_receipt = loaded.Task.IsCompletedSuccessfully,
                prepared_utc = DateTimeOffset.UtcNow,
                cleanup_accepted = cleared,
                failure = failure?.GetType().Name,
                coverage = "Actual local native text and production PlayerPage window transaction. External screen samples decide glyph size, duplicates and overlay exclusion. PlaybackService freeze ownership is outside this direct-handle probe."
            };
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"danmaku-handoff-{sequence:D2}-{phase}.json");
            var pending = path + ".tmp";
            File.WriteAllText(pending, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(pending, path, overwrite: true);
            write("弹幕全屏交接回执：" + path);
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
