using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Momoka.Mpv;
using Momoka.Playback;
using Fixture = Momoka.Tests.PlaybackLifecycleTests.Fixture;
using Handle = Momoka.Tests.PlaybackLifecycleTests.Handle;

namespace Momoka.Tests;

internal static partial class TranscodingTests
{
    internal static int RunNative(string dll)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            PlaybackHttpNativeProbe.LoadApprovedLibrary(dll);
            NativeAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static async Task NativeAsync()
    {
        using var temp = new FixtureDirectory();
        var file = Path.GetFullPath("tests/fixtures/standalone-red.mp4");
        Assert.Equal("BFF2E52BB5A21C3C055B234C8EC2BFC0883C40F12F4C36EAEC8F115295078B94",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
        var remux = new ProcessStartInfo("ffmpeg") { WorkingDirectory = temp.FullName, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-loglevel", "error", "-nostdin", "-protocol_whitelist", "file", "-stream_loop", "2", "-i", file,
            "-map", "0:v", "-c", "copy", "-f", "hls", "-hls_time", "4", "-hls_playlist_type", "vod", "-hls_segment_filename", "part%d.ts", "main.m3u8" })
            remux.ArgumentList.Add(arg);
        using var process = Process.Start(remux) ?? throw new InvalidOperationException("未启动本地 FFmpeg");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, process.ExitCode);
        var segments = Enumerable.Range(0, 3).ToDictionary(i => "part" + i + ".ts", i => File.ReadAllBytes(Path.Combine(temp.FullName, "part" + i + ".ts")));
        var manifest = File.ReadAllText(Path.Combine(temp.FullName, "main.m3u8"));
        using var fixture = new Fixture();
        var first = new Handle { Status = new() { Position = 5, Loaded = true, Paused = true } };
        var second = new Handle();
        Arrange(fixture, first, second);
        fixture.Transport.Reply = (sent, _) => Task.FromResult(Json(sent.Path.EndsWith("/main.m3u8", StringComparison.Ordinal)
            ? manifest : BodyFor(sent.Path)));
        var ticket = Video();
        var service = fixture.Service;
        var original = service.PlayAsync(ticket, default);
        try
        {
            await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var choice = service.ChooseVideoQuality(await MenuAsync(fixture), Target);
            var playing = service.PlayAsync(ticket.WithChoice(choice), default);
            await Task.WhenAny(playing, second.Started.Task).WaitAsync(TimeSpan.FromSeconds(4));
            if (playing.IsCompleted) await playing;
            var request = fixture.Backend.Starts.Last() with { HttpHeaders = [new("X-Emby-Token", Marker)] };
            using var handler = new Handler(sent =>
            {
                Assert.True(sent.HasMarker("X-Emby-Token"));
                var name = sent.Url.Segments.Last();
                if (!segments.TryGetValue(name, out var buffer)) return Json(name == "main.m3u8" ? manifest : Master);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(buffer) { Headers = { ContentType = new("video/mp2t") } } };
            });
            await using var proxy = new PlaybackHttpTransport(request, handler);
            var player = proxy.Prepare(request);
            var context = LibMpvNative.mpv_create();
            Assert.True(context != IntPtr.Zero);
            try
            {
                PlaybackHttpNativeProbe.SetIsolatedOptions(context);
                // HLS 仅包含本探针经受管代理逐项重写的本机分片，和产品播放路径一样需要访问子资源。
                Assert.True(LibMpvNative.mpv_set_option_string(context, "access-references", "yes") >= 0);
                Assert.True(LibMpvNative.mpv_set_option_string(context, "pause", player.StartPaused ? "yes" : "no") >= 0);
                Assert.True(LibMpvNative.mpv_set_option_string(context, "start", player.StartSeconds.ToString(CultureInfo.InvariantCulture)) >= 0);
                Assert.True(LibMpvNative.mpv_initialize(context) >= 0);
                LibMpvNative.mpv_request_log_messages(context, "warn");
                Assert.True(LibMpvBackend.Run(context, "loadfile", player.MediaUrl.AbsoluteUri, "replace"));
                WaitForPosition(5);
                Assert.True(LibMpvNative.mpv_get_property_flag(context, "pause", LibMpvNative.FormatFlag, out var pause) >= 0 && pause != 0);
                Assert.Equal(640d, Number("video-params/w"));
                Assert.True(Number("duration") is >= 11.9 and <= 12.1);
                Assert.True(LibMpvBackend.Run(context, "seek", "9", "absolute+exact"));
                WaitForPosition(9);
                Assert.True(LibMpvBackend.Run(context, "seek", "1", "absolute+exact"));
                WaitForPosition(1);
                Console.WriteLine("通过：本树 libmpv 读取双层 HLS、解码 640×360，暂停起播 5 秒、定位 9 秒再回到 1 秒，全长 12 秒。");
            }
            finally
            {
                proxy.Cancel();
                LibMpvNative.mpv_terminate_destroy(context);
            }
            second.End();
            await playing;
            Assert.Equal(1, Closed(fixture));
            Console.WriteLine("通过：清单和分片均经回环转发，匿名上游头生效，关闭会话一次。无实服、声音或窗口。");

            double? Number(string property) => LibMpvNative.mpv_get_property_double(context, property, LibMpvNative.FormatDouble, out var number) >= 0
                ? number : null;

            void WaitForPosition(double target)
            {
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed < TimeSpan.FromSeconds(8))
                {
                    var current = Marshal.PtrToStructure<LibMpvNative.MpvEvent>(LibMpvNative.mpv_wait_event(context, 0.02));
                    if (current.EventId == LibMpvNative.EventLogMessage)
                    {
                        var message = Marshal.PtrToStructure<LibMpvNative.MpvEventLogMessage>(current.Data);
                        var text = Marshal.PtrToStringUTF8(message.Text) ?? "";
                        Assert.False(text.Contains(Marker, StringComparison.Ordinal), "原生日志中出现了上游认证头");
                        if (!text.Contains("http", StringComparison.OrdinalIgnoreCase)) Console.Write(text);
                    }
                    if (current.EventId == LibMpvNative.EventEndFile)
                    {
                        var end = Marshal.PtrToStructure<LibMpvNative.MpvEventEndFile>(current.Data);
                        throw new InvalidOperationException($"原生播放提前结束，reason={end.Reason}，error={end.Error}");
                    }
                    if (Number("time-pos") is { } position && Math.Abs(target - position) < 0.2 && Number("video-params/w") == 640) return;
                }
                throw new TimeoutException($"目标 {target}s，当前 {Number("time-pos")}s，时长 {Number("duration")}s");
            }
        }
        finally { await service.StopAsync(); await original; }
    }
}
