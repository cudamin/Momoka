using System.Net;
using System.Security.Cryptography;
using System.Text;
using Momoka.Mpv;
using Momoka.Playback;

namespace Momoka.Tests;

internal static partial class FnNasMediaTests
{
    internal static int RunNativeSubtitle(string dll)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            PlaybackHttpNativeProbe.LoadApprovedLibrary(dll);
            var path = new FileInfo("tests/fixtures/standalone-red.mp4");
            for (FileSystemInfo? entry = path; entry is not null; entry = entry is FileInfo file ? file.Directory : ((DirectoryInfo)entry).Parent)
                Assert.False((entry.Attributes & FileAttributes.ReparsePoint) != 0, "素材路径不能经过重解析点");
            var video = File.ReadAllBytes(path.FullName);
            Assert.Equal("BFF2E52BB5A21C3C055B234C8EC2BFC0883C40F12F4C36EAEC8F115295078B94", Convert.ToHexString(SHA256.HashData(video)));
            foreach (var status in new[] { HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Forbidden })
                VerifyNativeSubtitleAsync(video, status).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static async Task VerifyNativeSubtitleAsync(byte[] video, HttpStatusCode status)
    {
        using var fixture = new Fixture();
        fixture.Login();
        var ticket = SubtitleTicket(fixture);
        var settings = fixture.Settings;
        settings.Playback.ReportProgressToServer = false;
        settings.Playback.SubtitleLanguages = ["中文"];
        var backend = new PlaybackLifecycleTests.Backend();
        var service = new PlaybackService(fixture.Session, settings, () => backend, new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders)));
        var origin = new SubtitleOrigin(video, status);
        backend.Next = (request, token) => StartNativeSubtitleAsync(request, origin, token);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var playing = service.PlayAsync(ticket, deadline.Token);
        try
        {
            var expected = status switch { HttpStatusCode.OK => "original", HttpStatusCode.NotFound => "replacement", _ => null };
            while (true)
            {
                if (playing.IsCompleted) throw new InvalidOperationException("原生播放提前退出");
                var tracks = await service.GetTracksAsync();
                var selected = tracks.SingleOrDefault(track => track.IsSubtitle && track.Selected && track.MainSelection == 0);
                var text = await service.GetTextAsync("sub-text");
                if (service.Status.Loaded && origin.ReadBoth && tracks.Any(track => track.ExternalFilename?.EndsWith("/replacement", StringComparison.Ordinal) == true)
                    && (expected is null ? selected is null && await service.GetTextAsync("sid") == "no" && string.IsNullOrEmpty(text)
                        : text == expected && selected?.ExternalFilename?.EndsWith(status == HttpStatusCode.OK ? "/gone" : "/replacement", StringComparison.Ordinal) == true))
                    break;
                await Task.Delay(50, deadline.Token);
            }
            Console.WriteLine($"通过 HTTP {(int)status}，原生主字幕与正文 {expected ?? "关闭"}，两个外挂文件均经本地转发");
        }
        finally
        {
            await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(8));
            try { await playing; }
            catch (OperationCanceledException) { }
        }
    }

    private static async Task<IPlaybackHandle> StartNativeSubtitleAsync(PlaybackRequest request, HttpMessageHandler origin, CancellationToken token)
    {
        var proxy = new PlaybackHttpTransport(request, origin);
        var context = LibMpvNative.mpv_create();
        LibMpvHandle? handle = null;
        try
        {
            Assert.True(context != IntPtr.Zero);
            var native = proxy.Prepare(request);
            Assert.True(native.MediaUrl.IsLoopback && native.ExternalSubtitles.All(uri => uri.IsLoopback));
            PlaybackHttpNativeProbe.SetIsolatedOptions(context);
            Assert.True(LibMpvNative.mpv_set_option_string(context, "pause", "yes") >= 0);
            Assert.True(LibMpvNative.mpv_set_option_string(context, "sid", "no") >= 0);
            Assert.True(LibMpvNative.mpv_set_option_string(context, "sub-files", MpvListValue.JoinFiles(native.ExternalSubtitles.Select(uri => uri.AbsoluteUri))) >= 0);
            Assert.True(LibMpvNative.mpv_initialize(context) >= 0);
            handle = new LibMpvHandle(context, null, null, null) { HttpTransport = proxy };
            handle.Start(native, token);
            return handle;
        }
        catch
        {
            if (handle is not null) await handle.DisposeAsync();
            else
            {
                if (context != IntPtr.Zero) LibMpvNative.mpv_terminate_destroy(context);
                await proxy.DisposeAsync();
            }
            throw;
        }
    }

    private sealed class SubtitleOrigin(byte[] video, HttpStatusCode status) : HttpMessageHandler
    {
        private volatile bool _original;
        private volatile bool _replacement;
        internal bool ReadBoth => _original && _replacement;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("fnnas.invalid", request.RequestUri!.Host);
            var path = request.RequestUri.AbsolutePath;
            var original = path.EndsWith("/gone", StringComparison.Ordinal);
            var replacement = path.EndsWith("/replacement", StringComparison.Ordinal);
            if (!original && !replacement) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(video) });
            if (request.Method == HttpMethod.Get)
            {
                if (original) _original = true;
                if (replacement) _replacement = true;
            }
            var cue = original ? "original" : "replacement";
            return Task.FromResult(original && status != HttpStatusCode.OK ? new HttpResponseMessage(status)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"1\n00:00:00,000 --> 00:00:10,000\n{cue}\n\n") });
        }
    }
}
