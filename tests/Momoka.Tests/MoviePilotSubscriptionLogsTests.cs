using System.Net;
using System.IO.Compression;
using System.Text;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotSubscriptionLogsTests
{
    private const string Series = """{"id":12,"name":"示例剧","year":"2026","type":"电视剧","media_source":"themoviedb","media_id":"42","season":1,"state":"R"}""";

    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "https://fixture.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(settings.MoviePilot, "fixture-password");
        return settings;
    }

    private static StubTransport Transport() => new StubTransport()
        .Answer("login/access-token", """{"access_token":"fixture-token","super_user":true,"user_name":"fixture"}""")
        .Answer("dashboard/system", "{}")
        .Answer("subscribe/", "[" + Series + "]");

    private static MoviePilotService Service(StubTransport transport, AppSettings? settings = null) =>
        new(new MoviePilotClient(transport), new(PassthroughSecretProtector.Instance), settings ?? Settings());

    private static MoviePilotSubscription Read(MoviePilotService service) =>
        service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult().Single();

    internal static void Register()
    {
        Test("MoviePilot 订阅日志：刷新资源凭据被拒，文本、压缩包和实时流均不发资源请求", () =>
        {
            using var transport = Transport().Fail("dashboard/system", HttpStatusCode.Forbidden);
            using var service = Service(transport);
            var item = Read(service);
            var ct = CancellationToken.None;
            Task[] requests = [service.SubscriptionLogAsync(item, ct), service.SubscriptionLogArchiveAsync(item, ct),
                service.StreamSubscriptionLogAsync(item, () => Assert.True(false), _ => Assert.True(false), ct)];
            foreach (var request in requests)
                Assert.Equal(HttpStatusCode.Forbidden, Assert.Catch<MoviePilotException>(() => request.GetAwaiter().GetResult()).Status);
            Assert.Equal(3, transport.Count("dashboard/system"));
            Assert.Equal(0, transport.SentTo("subscribe/12/logs").Count);
        });

        Test("MoviePilot 订阅日志：文本请求完整日志并绑定订阅路由", () =>
        {
            using var transport = Transport().Answer("subscribe/12/logs?length=-1", "第一行\n第二行");
            using var service = Service(transport);
            var subscription = Read(service);
            var text = service.SubscriptionLogAsync(subscription, CancellationToken.None).GetAwaiter().GetResult();
            var request = transport.Only("subscribe/12/logs?length=-1");
            Assert.Equal("GET", request.Method);
            Assert.Equal("第一行\n第二行", text);
        });

        Test("MoviePilot 订阅日志：同源资源 Cookie 随请求发送且不会泄漏到异源", () =>
        {
            using var transport = Transport()
                .Header("login/access-token", "Set-Cookie", "mp_resource=fixture; Path=/; HttpOnly")
                .Answer("subscribe/12/logs?length=-1", "same-origin log")
                .Answer("external.invalid/logs", "external resource");
            using var client = new MoviePilotClient(transport);
            var baseUri = new Uri("https://fixture.invalid:3001/");
            client.SignInAsync(baseUri, "fixture", "fixture-password", CancellationToken.None).GetAwaiter().GetResult();

            client.GetResourceBytesAsync(new Uri(baseUri, "api/v1/subscribe/12/logs?length=-1"), 1024, "读取订阅日志", CancellationToken.None)
                .GetAwaiter().GetResult();
            client.GetResourceBytesAsync(new Uri("https://external.invalid/logs"), 1024, "读取订阅日志", CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.Equal("mp_resource=fixture", transport.Only("subscribe/12/logs?length=-1").Cookie);
            Assert.Equal<string?>(null, transport.Only("external.invalid/logs").Cookie);
        });

        Test("MoviePilot 订阅日志：Bearer API 读取会在资源 Cookie 过期后刷新日志请求", () =>
        {
            using var transport = Transport()
                .Header("login/access-token", "Set-Cookie", "mp_resource=expired; Expires=Wed, 21 Oct 2015 07:28:00 GMT; Path=/; HttpOnly")
                .Header("dashboard/system", "Set-Cookie", "mp_resource=refreshed; Path=/; HttpOnly")
                .Answer("subscribe/12/logs?length=-1", "refreshed log");
            using var service = Service(transport);
            var subscription = Read(service);
            var text = service.SubscriptionLogAsync(subscription, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("refreshed log", text);
            Assert.Equal<string?>(null, transport.Only("dashboard/system").Cookie);
            Assert.Equal("mp_resource=refreshed", transport.Only("subscribe/12/logs?length=-1").Cookie);
            Assert.Equal("Bearer fixture-token", transport.Only("dashboard/system").Authorization);
        });

        Test("MoviePilot 订阅日志：ZIP 下载先刷新已过期的资源 Cookie", () =>
        {
            using var transport = Transport()
                .Header("login/access-token", "Set-Cookie", "mp_resource=expired; Expires=Wed, 21 Oct 2015 07:28:00 GMT; Path=/; HttpOnly")
                .Header("dashboard/system", "Set-Cookie", "mp_resource=archive-refreshed; Path=/; HttpOnly")
                .AnswerBytes("subscribe/12/logs/download", ZipFixture());
            using var service = Service(transport);
            var subscription = Read(service);
            service.SubscriptionLogArchiveAsync(subscription, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("mp_resource=archive-refreshed", transport.Only("subscribe/12/logs/download").Cookie);
            Assert.Equal("Bearer fixture-token", transport.Only("dashboard/system").Authorization);
        });

        Test("MoviePilot 订阅日志：ZIP 使用日志下载接口并拒绝伪造格式", () =>
        {
            var fixture = ZipFixture();
            using var transport = Transport().AnswerBytes("subscribe/12/logs/download", fixture);
            using var service = Service(transport);
            var subscription = Read(service);
            var bytes = service.SubscriptionLogArchiveAsync(subscription, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("GET", transport.Only("subscribe/12/logs/download").Method);
            Assert.Equal(Convert.ToBase64String(fixture), Convert.ToBase64String(bytes), "有效 ZIP 字节应原样返回");
            using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
                Assert.Equal("anonymous log entry", new StreamReader(archive.Entries.Single().Open()).ReadToEnd());

            using var invalidTransport = Transport().Answer("subscribe/12/logs/download", "not a zip");
            using var invalidService = Service(invalidTransport);
            var invalidSubscription = Read(invalidService);
            Assert.Contains("格式不正确", Assert.Catch<MoviePilotException>(() =>
                invalidService.SubscriptionLogArchiveAsync(invalidSubscription, CancellationToken.None).GetAwaiter().GetResult()).Message);

            foreach (var malformed in new[] { new byte[] { 0x50, 0x4b, 0x03, 0x04 }, fixture[..^8] })
            {
                using var malformedTransport = Transport().AnswerBytes("subscribe/12/logs/download", malformed);
                using var malformedService = Service(malformedTransport);
                var malformedSubscription = Read(malformedService);
                Assert.Contains("格式不正确", Assert.Catch<MoviePilotException>(() =>
                    malformedService.SubscriptionLogArchiveAsync(malformedSubscription, CancellationToken.None).GetAwaiter().GetResult()).Message);
            }
        });

        Test("MoviePilot 订阅日志：文本与 ZIP 响应超过读取上限时拒绝", () =>
        {
            var tooLargeText = new string('x', 2 * 1024 * 1024 + 1);
            using var textTransport = Transport().Answer("subscribe/12/logs?length=-1", tooLargeText);
            using var textService = Service(textTransport);
            var textSubscription = Read(textService);
            Assert.Contains("读取上限", Assert.Catch<MoviePilotException>(() =>
                textService.SubscriptionLogAsync(textSubscription, CancellationToken.None).GetAwaiter().GetResult()).Message);

            var tooLargeArchive = new byte[16 * 1024 * 1024 + 1];
            using var archiveTransport = Transport().AnswerBytes("subscribe/12/logs/download", tooLargeArchive);
            using var archiveService = Service(archiveTransport);
            var archiveSubscription = Read(archiveService);
            Assert.Contains("读取上限", Assert.Catch<MoviePilotException>(() =>
                archiveService.SubscriptionLogArchiveAsync(archiveSubscription, CancellationToken.None).GetAwaiter().GetResult()).Message);
        });

        Test("MoviePilot 订阅日志：HTTP 错误不把服务端日志正文放入异常", () =>
        {
            using var transport = Transport().Answer("subscribe/12/logs?length=-1", HttpStatusCode.Forbidden, "SECRET-LOG-CONTENT");
            using var service = Service(transport);
            var subscription = Read(service);
            var error = Assert.Catch<MoviePilotException>(() =>
                service.SubscriptionLogAsync(subscription, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(HttpStatusCode.Forbidden, error.Status);
            Assert.DoesNotContain("SECRET-LOG-CONTENT", error.Message);
        });

        Test("MoviePilot 订阅日志：连接切换时拒绝迟到的旧订阅日志", () =>
        {
            var settings = Settings();
            using var transport = Transport().Answer("subscribe/12/logs?length=-1", "STALE-LOG")
                .When("subscribe/12/logs?length=-1", () => settings.MoviePilot.Username = "another-user");
            using var service = Service(transport, settings);
            var subscription = Read(service);
            Assert.Throws<OperationCanceledException>(() =>
                service.SubscriptionLogAsync(subscription, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, transport.Count("subscribe/12/logs?length=-1"));
        });

        Test("MoviePilot 订阅日志：响应头到达后正文停住仍按整体期限退出", () =>
        {
            using var body = new PausedReadStream();
            using var client = new MoviePilotClient(new PausedBodyTransport(body), TimeSpan.FromMilliseconds(100));
            var request = client.GetResourceBytesAsync(new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs?length=-1"),
                1024, "读取订阅日志", CancellationToken.None);
            body.Started.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            var error = Assert.Catch<MoviePilotUnreachableException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult());
            Assert.Contains("超时", error.Message);
        });

        Test("MoviePilot 订阅日志：调用方取消正文读取仍保持取消分类", () =>
        {
            using var body = new PausedReadStream();
            using var client = new MoviePilotClient(new PausedBodyTransport(body), TimeSpan.FromSeconds(5));
            using var cancellation = new CancellationTokenSource();
            var request = client.GetResourceBytesAsync(new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs?length=-1"),
                1024, "读取订阅日志", cancellation.Token);
            body.Started.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult());
        });

        Test("MoviePilot 订阅日志实时流：按 SSE data 行追加，忽略心跳且请求绑定登录身份", () =>
        {
            using var transport = new LogStreamTransport("data: 第一行\n\ndata: 第二行\n\n: keepalive\n\n");
            using var client = new MoviePilotClient(transport);
            var connected = false;
            var lines = new List<string>();
            client.SignInAsync(new Uri("https://fixture.invalid:3001/"), "fixture", "fixture-password", CancellationToken.None).GetAwaiter().GetResult();
            client.StreamSubscriptionLogAsync(new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs"), "fixture-token",
                () => connected = true, lines.Add, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(connected);
            Assert.Equal("第一行,第二行", string.Join(',', lines));
            Assert.Equal("Bearer fixture-token", transport.LogAuthorization);
            Assert.Equal("mp_resource=fixture", transport.LogCookie);
        });

        Test("MoviePilot SSE：未用空行确认的末尾事件只交给日志", () =>
        {
            foreach (var ending in new[] { "", "\r\n" })
            {
                var body = ": heartbeat\r\n\r\ndata:\r\n\r\ndata:{\"type\":\"done\",\r\nid: 2\r\ndata:  \"items\":[]}" + ending;
                using var client = new MoviePilotClient(new LogStreamTransport(body));
                var origin = new Uri("https://fixture.invalid:3001/");
                var lines = new List<string>();
                client.StreamSubscriptionLogAsync(new Uri(origin, "api/v1/subscribe/12/logs"), "fixture-token",
                    () => { }, lines.Add, CancellationToken.None).GetAwaiter().GetResult();
                Assert.Equal("{\"type\":\"done\",\n \"items\":[]}", lines.Single());
                var error = Assert.Catch<MoviePilotException>(() => client.SearchStreamAsync(origin, "fixture-token",
                    "search/title", new Progress<MoviePilotSearchProgress>(), CancellationToken.None).GetAwaiter().GetResult());
                Assert.Contains("未完整返回", error.Message);
            }
        });

        Test("MoviePilot 订阅日志实时流：单行和拼接事件分别限长，尾行也计入事件", () =>
        {
            var first = new string('x', 256 * 1024 - 6);
            var body = "data:" + first + "\r\n: keepalive\r\ndata: 12345";
            var lines = new List<string>();
            void ReadLog(string text)
            {
                using var client = new MoviePilotClient(new LogStreamTransport(text));
                client.StreamSubscriptionLogAsync(new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs"),
                    "fixture-token", () => { }, lines.Add, CancellationToken.None).GetAwaiter().GetResult();
            }
            ReadLog(body);
            Assert.Equal(first + "\n12345", lines.Single());
            Assert.Contains("读取上限", Assert.Catch<MoviePilotException>(() => ReadLog(body + "6")).Message);
            Assert.Equal(1, lines.Count);
        });

        Test("MoviePilot 订阅日志实时流：拒绝超限 SSE 事件", () =>
        {
            using var transport = new LogStreamTransport("data: " + new string('x', 256 * 1024 + 1) + "\n\n");
            using var client = new MoviePilotClient(transport);
            var error = Assert.Catch<MoviePilotException>(() => client.StreamSubscriptionLogAsync(
                new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs"), "fixture-token", () => { }, _ => { },
                CancellationToken.None, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult());
            Assert.Contains("读取上限", error.Message);
        });

        Test("MoviePilot 订阅日志实时流：有限时且区分调用方取消", () =>
        {
            using (var body = new PausedReadStream())
            using (var client = new MoviePilotClient(new LogStreamBodyTransport(body)))
            {
                var request = client.StreamSubscriptionLogAsync(new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs"),
                    "fixture-token", () => { }, _ => { }, CancellationToken.None, TimeSpan.FromMilliseconds(100));
                body.Started.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                Assert.Contains("时限", Assert.Catch<MoviePilotUnreachableException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult()).Message);
            }
            using (var body = new PausedReadStream())
            using (var client = new MoviePilotClient(new LogStreamBodyTransport(body)))
            using (var cancellation = new CancellationTokenSource())
            {
                var request = client.StreamSubscriptionLogAsync(new Uri("https://fixture.invalid:3001/api/v1/subscribe/12/logs"),
                    "fixture-token", () => { }, _ => { }, cancellation.Token, TimeSpan.FromSeconds(5));
                body.Started.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                cancellation.Cancel();
                Assert.Throws<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult());
            }
        });
    }

    private static byte[] ZipFixture()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("logs/anonymous.txt").Open())
        {
            var bytes = Encoding.UTF8.GetBytes("anonymous log entry");
            entry.Write(bytes, 0, bytes.Length);
        }
        return output.ToArray();
    }

    private sealed class PausedBodyTransport(PausedReadStream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
    }

    private sealed class LogStreamTransport(string log) : HttpMessageHandler
    {
        public string? LogAuthorization { get; private set; }
        public string? LogCookie { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/dashboard/system", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            if (request.RequestUri!.AbsolutePath.EndsWith("/login/access-token", StringComparison.Ordinal))
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"access_token\":\"fixture-token\",\"super_user\":true,\"user_name\":\"fixture\"}")
                };
                response.Headers.TryAddWithoutValidation("Set-Cookie", "mp_resource=fixture; Path=/; HttpOnly");
                return Task.FromResult(response);
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/dashboard/system", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            LogAuthorization = request.Headers.Authorization?.ToString();
            LogCookie = request.Headers.TryGetValues("Cookie", out var cookies) ? string.Join("; ", cookies) : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(log, Encoding.UTF8, "text/event-stream")
            });
        }
    }

    private sealed class LogStreamBodyTransport(PausedReadStream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/dashboard/system", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            var content = new StreamContent(body);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            });
        }
    }

    private sealed class PausedReadStream : Stream
    {
        private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Started => _started.Task;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _started.TrySetResult(true);
            await _resume.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _resume.TrySetCanceled();
            base.Dispose(disposing);
        }
    }
}
