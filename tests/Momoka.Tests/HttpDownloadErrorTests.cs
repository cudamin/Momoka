using System.Net;
using Momoka.AniBt;
using Momoka.Emby;
using Momoka.FnMusic;
using Momoka.FnNas;
using Momoka.Plex;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Runs the real long-download transport against stalled error bodies; never opens a socket.</summary>
internal static class HttpDownloadErrorTests
{
    private static readonly Uri Url = new("https://download-error.example.test/emby/Videos/file");
    private static readonly EmbyHttp.RequestContext Context = new(DeviceIdentity.Create("download-error-test", "1"), null);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(4);
    private static readonly HttpStatusCode[] Statuses =
        [HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable];

    public static void Register()
    {
        Test("HTTP 响应：收到 204 时取消仍只确认一次，普通请求仍报告取消", () =>
        {
            foreach (var upload in new[] { false, true })
            {
                using var caller = new CancellationTokenSource();
                using var body = new TrackedContent(Stream.Null);
                using var http = new EmbyHttp(new ReplyTransport(() =>
                {
                    caller.Cancel();
                    return Reply(HttpStatusCode.NoContent, body);
                }), TestTimeout);
                var confirmations = 0;
                if (upload)
                    http.PostNoContentAsync(Url, new { }, Context, caller.Token, () => confirmations++).GetAwaiter().GetResult();
                else
                    Assert.Throws<OperationCanceledException>(() => http.PostAsync(Url, new { }, Context, caller.Token).GetAwaiter().GetResult());
                Assert.Equal(upload ? 1 : 0, confirmations);
                Assert.True(body.Disposed);
            }
        });
        Test("HTTP 字幕上传：接受请求仍需确切 204，响应在回调失败后释放", () =>
        {
            foreach (var status in new[] { HttpStatusCode.Accepted, HttpStatusCode.NoContent })
            {
                using var body = new TrackedContent(Stream.Null);
                using var http = new EmbyHttp(new ReplyTransport(() => Reply(status, body)), TestTimeout);
                var confirmations = 0;
                void Send() => http.PostNoContentAsync(Url, new { }, Context, default, () =>
                {
                    confirmations++;
                    throw new IOException("offline");
                }).GetAwaiter().GetResult();
                if (status == HttpStatusCode.Accepted) Assert.Throws<InvalidDataException>(Send);
                else Assert.Equal($"读取 {Url.Host} 的响应失败", Assert.Catch<EmbyUnreachableException>(Send).Message);
                Assert.Equal(status == HttpStatusCode.NoContent ? 1 : 0, confirmations);
                Assert.True(body.Disposed);
            }
        });
        Test("有界响应：各来源保留原有字节上限和错误，超限声明不读正文", () =>
        {
            var length = 0L;
            var body = new CountingReadStream([7, 8]);
            using var transport = new ReplyTransport(() =>
            {
                body = new CountingReadStream([7, 8]);
                var content = new StreamContent(body);
                content.Headers.ContentLength = length;
                content.Headers.ContentType = new("image/png");
                return Reply(HttpStatusCode.OK, content);
            });
            using var music = new FnMusicHttp(transport, false);
            using var video = new FnNasHttp(transport, false);
            using var plex = new PlexHttp(transport, false);
            length = 32 * 1024 * 1024;
            Assert.Equal("7,8", string.Join(',', music.GetImageAsync(Url, "fixture", default).GetAwaiter().GetResult()));
            length++;
            Assert.Equal("飞牛音乐响应超过大小限制", Assert.Catch<EmbyApiException>(() =>
                music.GetImageAsync(Url, "fixture", default).GetAwaiter().GetResult()).Message);
            Assert.Equal(0, body.BytesRead);
            Assert.Equal("飞牛影视响应超过大小限制", Assert.Catch<FnNasApiException>(() =>
                video.SendAsync(HttpMethod.Get, Url, null, null).GetAwaiter().GetResult()).Message);
            Assert.Equal(0, body.BytesRead);
            length = 64 * 1024 * 1024;
            Assert.Equal("7,8", string.Join(',', video.GetBytesAsync(Url, null).GetAwaiter().GetResult()));
            Assert.Equal("7,8", string.Join(',', plex.GetBytesAsync(Url, default).GetAwaiter().GetResult()));
            length++;
            Assert.Equal("飞牛影视响应超过大小限制", Assert.Catch<FnNasApiException>(() =>
                video.GetBytesAsync(Url, null).GetAwaiter().GetResult()).Message);
            Assert.Equal(0, body.BytesRead);
            Assert.Equal("Plex 响应超过大小限制", Assert.Catch<PlexApiException>(() =>
                plex.GetBytesAsync(Url, default).GetAwaiter().GetResult()).Message);
            Assert.Equal(0, body.BytesRead);
            var confirmed = 0;
            Assert.Null(plex.WriteAsync(HttpMethod.Post, Url, default, confirmed: () => confirmed++).GetAwaiter().GetResult());
            Assert.Equal(1, confirmed);
            Assert.Equal(0, body.BytesRead);
        });
        Test("有界响应：AniBT 即使声明偏小也在超过八兆的那一块停止并释放流", () =>
        {
            const int limit = 8 * 1024 * 1024;
            using var body = new CountingReadStream(new byte[limit + 32768]);
            using var client = new AniBtClient(new ReplyTransport(() => Reply(HttpStatusCode.OK,
                new StreamContent(body) { Headers = { ContentLength = 1 } })));
            Assert.Equal("AniBT 返回的结果过大", Assert.Catch<AniBtException>(() =>
                client.SearchAsync("fixture", 1, default).GetAwaiter().GetResult()).Message);
            Assert.Equal(limit + 16384, body.BytesRead);
            Assert.False(body.CanRead);
        });
        Test("有界响应：Plex 读取分块正文时调用方取消会释放流并保留取消结果", () =>
        {
            using var body = new StalledReadStream([1]);
            using var http = new PlexHttp(new ReplyTransport(() => Reply(HttpStatusCode.OK, new StreamContent(body))));
            using var caller = new CancellationTokenSource();
            var request = http.GetBytesAsync(Url, default, caller.Token);
            try
            {
                body.Started.WaitAsync(TestTimeout).GetAwaiter().GetResult();
                caller.Cancel();
                Assert.Throws<OperationCanceledException>(() => request.WaitAsync(TestTimeout).GetAwaiter().GetResult());
                Assert.True(body.Disposed);
            }
            finally { body.Resume(); ObserveCompletion(request); }
        });
        Test("有界响应：Bangumi 同步在超出两兆的首块停止，保留错误并释放流", () =>
        {
            const int limit = 2 * 1024 * 1024;
            using var body = new CountingReadStream(new byte[limit + 16384]);
            using var http = new HttpClient(new ReplyTransport(() => Reply(HttpStatusCode.OK,
                new StreamContent(body) { Headers = { ContentLength = 1 } })));
            using var client = new Scrobbling.BangumiClient(http);
            Assert.Equal("Bangumi 条目或章节信息无法识别", Assert.Catch<InvalidOperationException>(() =>
                client.SubjectAsync(8, "fixture", default).GetAwaiter().GetResult()).Message);
            Assert.Equal(limit + 8192, body.BytesRead);
            Assert.False(body.CanRead);
        });
        foreach (var status in Statuses)
        {
            foreach (var prefix in new[] { false, true })
            {
                Test($"HTTP 长下载错误：{(int)status} {(prefix ? "部分正文" : "空正文")}停住仍及时保留原状态", () =>
                    WithPath(path => CheckStalledBody(path, status, prefix)));
            }

            Test($"HTTP 长下载错误：{(int)status} 正文等待时调用方取消优先于状态翻译", () =>
                WithPath(path =>
                {
                    using var body = new StalledReadStream([]);
                    using var content = new TrackedContent(body);
                    using var http = new EmbyHttp(new ReplyTransport(() => Reply(status, content)), RequestTimeout);
                    using var caller = new CancellationTokenSource();
                    var download = http.DownloadToFileAsync(Url, path, Context, null, caller.Token);
                    try
                    {
                        body.Started.WaitAsync(TestTimeout).GetAwaiter().GetResult();
                        caller.Cancel();
                        Assert.Throws<OperationCanceledException>(() => download.WaitAsync(TestTimeout).GetAwaiter().GetResult());
                        Assert.True(content.Disposed);
                        Assert.True(body.Disposed);
                        AssertOldFile(path);
                    }
                    finally { caller.Cancel(); ObserveCompletion(download); }
                }));

            Test($"HTTP 长下载错误：{(int)status} 小正文读完仍按原状态释放响应", () =>
                WithPath(path =>
                {
                    using var content = new TrackedContent(new MemoryStream([1, 2, 3]));
                    using var http = new EmbyHttp(new ReplyTransport(() => Reply(status, content)), RequestTimeout);
                    var error = Assert.Catch<EmbyApiException>(() =>
                        http.DownloadToFileAsync(Url, path, Context, null, CancellationToken.None).GetAwaiter().GetResult());
                    AssertStatus(status, error);
                    Assert.True(content.Disposed);
                    AssertOldFile(path);
                }));
        }

        Test("HTTP 长下载错误：取得错误流时停住也受独立截止约束", () =>
            WithPath(path =>
            {
                using var content = new StalledOpenContent();
                using var http = new EmbyHttp(new ReplyTransport(() => Reply(HttpStatusCode.ServiceUnavailable, content)), RequestTimeout);
                using var cleanup = new CancellationTokenSource();
                var download = http.DownloadToFileAsync(Url, path, Context, null, cleanup.Token);
                try
                {
                    content.Started.WaitAsync(TestTimeout).GetAwaiter().GetResult();
                    var error = Assert.Catch<EmbyApiException>(() => download.WaitAsync(TestTimeout).GetAwaiter().GetResult());
                    AssertStatus(HttpStatusCode.ServiceUnavailable, error);
                    Assert.False(cleanup.IsCancellationRequested);
                    Assert.True(content.Disposed);
                    AssertOldFile(path);
                }
                finally { cleanup.Cancel(); ObserveCompletion(download); }
            }));

        Test("HTTP 长下载错误：可选正文IO失败不覆盖已知503", () =>
            WithPath(path =>
            {
                using var content = new TrackedContent(new FailedReadStream());
                using var http = new EmbyHttp(new ReplyTransport(() => Reply(HttpStatusCode.ServiceUnavailable, content)), RequestTimeout);
                var error = Assert.Catch<EmbyApiException>(() =>
                    http.DownloadToFileAsync(Url, path, Context, null, CancellationToken.None).GetAwaiter().GetResult());
                AssertStatus(HttpStatusCode.ServiceUnavailable, error);
                Assert.True(content.Disposed);
                Assert.DoesNotContain("optional body failure", error.ToString());
                AssertOldFile(path);
            }));

        Test("HTTP 长下载错误：正文忽略取消并返回时仍保留调用方取消", () =>
            WithPath(path =>
            {
                using var caller = new CancellationTokenSource();
                using var content = new TrackedContent(new CancelAndEndStream(caller));
                using var http = new EmbyHttp(new ReplyTransport(() => Reply(HttpStatusCode.Forbidden, content)), RequestTimeout);
                Assert.Throws<OperationCanceledException>(() =>
                    http.DownloadToFileAsync(Url, path, Context, null, caller.Token).GetAwaiter().GetResult());
                Assert.True(content.Disposed);
                AssertOldFile(path);
            }));

        Test("HTTP 长下载错误：大正文最多消耗8000字节且不留下临时文件", () =>
            WithPath(path =>
            {
                using var body = new CountingReadStream(new byte[16000]);
                using var content = new TrackedContent(body);
                using var http = new EmbyHttp(new ReplyTransport(() => Reply(HttpStatusCode.Forbidden, content)), RequestTimeout);
                var error = Assert.Catch<EmbyApiException>(() =>
                    http.DownloadToFileAsync(Url, path, Context, null, CancellationToken.None).GetAwaiter().GetResult());
                AssertStatus(HttpStatusCode.Forbidden, error);
                Assert.Equal(8000, body.BytesRead);
                Assert.True(content.Disposed);
                AssertOldFile(path);
            }));

        Test("HTTP 长下载错误：失败释放后同一客户端的后续排队下载可完成", () =>
            WithPath(path =>
            {
                using var body = new StalledReadStream([1]);
                using var content = new TrackedContent(body);
                var requests = 0;
                using var http = new EmbyHttp(new ReplyTransport(() => ++requests == 1
                    ? Reply(HttpStatusCode.ServiceUnavailable, content)
                    : Reply(HttpStatusCode.OK, new ByteArrayContent([7, 8, 9]))), RequestTimeout);
                using var gate = new SemaphoreSlim(1);
                using var cleanup = new CancellationTokenSource();
                async Task<(long Bytes, string Path)> QueuedDownload(string destination)
                {
                    await gate.WaitAsync(cleanup.Token).ConfigureAwait(false);
                    try { return await http.DownloadToFileAsync(Url, destination, Context, null, cleanup.Token).ConfigureAwait(false); }
                    finally { gate.Release(); }
                }
                var first = QueuedDownload(path);
                Task<(long Bytes, string Path)>? second = null;
                try
                {
                    body.Started.WaitAsync(TestTimeout).GetAwaiter().GetResult();
                    second = QueuedDownload(path + ".next");
                    Assert.Equal(1, requests, "前项仍在等错误正文时后项保持排队");
                    var error = Assert.Catch<EmbyApiException>(() => first.WaitAsync(TestTimeout).GetAwaiter().GetResult());
                    AssertStatus(HttpStatusCode.ServiceUnavailable, error);
                    Assert.Equal(3L, second.WaitAsync(TestTimeout).GetAwaiter().GetResult().Bytes);
                    Assert.True(File.ReadAllBytes(path + ".next").SequenceEqual(new byte[] { 7, 8, 9 }));
                    Assert.Equal(2, requests);
                    Assert.Equal(1, gate.CurrentCount);
                    Assert.True(content.Disposed);
                    AssertOldFile(path);
                    Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part").Length);
                }
                finally
                {
                    cleanup.Cancel();
                    ObserveCompletion(first);
                    if (second is not null) ObserveCompletion(second);
                }
            }));

        Test("HTTP 长下载成功：正文超过错误正文预算和普通期限仍可完成", () =>
            WithPath(path =>
            {
                using var body = new StalledReadStream([4, 5, 6]);
                using var http = new EmbyHttp(new ReplyTransport(() => Reply(HttpStatusCode.OK, new StreamContent(body))), RequestTimeout);
                using var cleanup = new CancellationTokenSource();
                var download = http.DownloadToFileAsync(Url, path, Context, null, cleanup.Token);
                try
                {
                    body.Started.WaitAsync(TestTimeout).GetAwaiter().GetResult();
                    Task.Delay(TimeSpan.FromMilliseconds(2400)).GetAwaiter().GetResult();
                    Assert.False(download.IsCompleted, "成功长下载不能套用短错误正文截止");
                    body.Resume();
                    var saved = download.WaitAsync(TestTimeout).GetAwaiter().GetResult();
                    Assert.Equal(3L, saved.Bytes);
                    Assert.True(File.ReadAllBytes(saved.Path).SequenceEqual(new byte[] { 4, 5, 6 }));
                    AssertOldFile(path);
                    Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part").Length);
                }
                finally { cleanup.Cancel(); ObserveCompletion(download); }
            }));
    }

    private static void CheckStalledBody(string path, HttpStatusCode status, bool prefix)
    {
        using var body = new StalledReadStream(prefix ? [1, 2, 3] : []);
        using var content = new TrackedContent(body);
        using var http = new EmbyHttp(new ReplyTransport(() => Reply(status, content)), RequestTimeout);
        using var cleanup = new CancellationTokenSource();
        var download = http.DownloadToFileAsync(Url, path, Context, null, cleanup.Token);
        try
        {
            body.Started.WaitAsync(TestTimeout).GetAwaiter().GetResult();
            var error = Assert.Catch<EmbyApiException>(() => download.WaitAsync(TestTimeout).GetAwaiter().GetResult());
            AssertStatus(status, error);
            Assert.False(cleanup.IsCancellationRequested, "不能依赖用户取消解除错误正文等待");
            Assert.True(content.Disposed, "读取超时必须释放响应正文");
            Assert.True(body.Disposed);
            AssertOldFile(path);
        }
        finally { cleanup.Cancel(); ObserveCompletion(download); }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, HttpContent content) => new(status) { Content = content };

    private static void AssertStatus(HttpStatusCode status, EmbyApiException error)
    {
        Assert.Equal<HttpStatusCode?>(status, error.StatusCode);
        Assert.False(error is EmbyUnreachableException, "状态已知，错误正文短截止不能改成网络超时");
        Assert.Equal(status == HttpStatusCode.Unauthorized, error is EmbyTokenExpiredException);
    }

    private static void WithPath(Action<string> check)
    {
        // Preserved inside this test output, not the user's Downloads or product profile.
        var directory = Path.Combine(AppContext.BaseDirectory, "http-download-error-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "download.bin");
        File.WriteAllBytes(path, [91, 92]);
        check(path);
    }

    private static void AssertOldFile(string path)
    {
        Assert.True(File.ReadAllBytes(path).SequenceEqual(new byte[] { 91, 92 }), "错误响应不得覆盖已有目标");
        Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part").Length);
    }

    private static void ObserveCompletion(Task task)
    {
        try { task.WaitAsync(TestTimeout).GetAwaiter().GetResult(); }
        catch (Exception) { }
    }

    private sealed class ReplyTransport(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply());
    }

    private sealed class TrackedContent(Stream body) : StreamContent(body)
    {
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class StalledOpenContent : HttpContent
    {
        private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Started => _started.Task;
        public bool Disposed { get; private set; }
        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return Stream.Null;
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposed = true;
            base.Dispose(disposing);
        }
    }

    private class CountingReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public int BytesRead { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            BytesRead += read;
            return read;
        }
    }

    private sealed class StalledReadStream(byte[] prefix) : Stream
    {
        private readonly MemoryStream _source = new(prefix);
        private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Started => _started.Task;
        public bool Disposed { get; private set; }
        public void Resume() => _resume.TrySetResult(true);
        public override bool CanRead => !Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_source.Position < _source.Length)
                return await _source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            _started.TrySetResult(true);
            await _resume.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disposed = true;
                _resume.TrySetCanceled();
                _source.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class FailedReadStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("optional body failure"));
    }

    private sealed class CancelAndEndStream(CancellationTokenSource caller) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            caller.Cancel();
            return ValueTask.FromResult(0);
        }
    }
}
