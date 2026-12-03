using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ResourceSiteIconTests
{
    [ModuleInitializer]
    internal static void Register()
    {
        Test("站点图标：资源解析保留数字和字符串站点编号", () =>
        {
            using var document = JsonDocument.Parse("""
                [{"torrent_info":{"title":"A","site":7}},{"torrent_info":{"title":"B","site":"8"}},
                 {"torrent_info":{"title":"C","site":-1}},{"torrent_info":{"title":"D","site":"invalid"}}]
                """);
            var resources = MoviePilotMediaParser.ParseResources(document.RootElement, null, null);
            var property = typeof(MoviePilotResource).GetProperty("SiteId");
            Assert.NotNull(property, "站点编号在资源投影时丢失");
            Assert.Equal(7, property!.GetValue(resources[0]));
            Assert.Equal(8, property.GetValue(resources[1]));
            Assert.Null(property.GetValue(resources[2]));
            Assert.Null(property.GetValue(resources[3]));
        });

        Test("站点图标：内嵌图读取一次且连接换代拒绝旧缓存", () =>
        {
            using var fixture = new IconFixture();
            var fetch = Capture(fixture.Service);
            Assert.Equal("1,2,3", string.Join(',', fetch(7, CancellationToken.None).GetAwaiter().GetResult()));
            Assert.Equal("1,2,3", string.Join(',', fetch(7, CancellationToken.None).GetAwaiter().GetResult()));
            Assert.Equal(1, fixture.Transport.Paths.Count);
            Assert.Equal("/api/v1/site/icon/7", fixture.Transport.Paths[0]);
            fixture.Settings.MoviePilot.Username = "another-anonymous-user";
            Assert.Throws<OperationCanceledException>(() => fetch(7, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Transport.Paths.Count);
        });

        Test("站点图标：外部图经原连接代理且不把令牌交给图片地址", () =>
        {
            using var fixture = new IconFixture();
            fixture.Transport.Icon = "https://artwork.invalid/site.png";
            var fetch = Capture(fixture.Service);
            Assert.Equal("4,5,6", string.Join(',', fetch(7, CancellationToken.None).GetAwaiter().GetResult()));
            Assert.Equal(2, fixture.Transport.Paths.Count);
            Assert.Contains("/api/v1/system/cache/image?url=", fixture.Transport.Paths[1]);
            Assert.DoesNotContain("anonymous-icon-token", fixture.Transport.Paths[1]);
        });

        Test("站点图标：取消、无编号、无图和无效图片只保留占位", () =>
        {
            using var fixture = new IconFixture();
            var fetch = Capture(fixture.Service);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => fetch(7, cancelled.Token).GetAwaiter().GetResult());
            Assert.Equal(0, fetch(0, CancellationToken.None).GetAwaiter().GetResult().Length);
            Assert.Equal(0, fixture.Transport.Paths.Count);
            foreach (var icon in new[] { "", "data:image/png;base64,invalid", "file:///C:/private.png", "https://user:password@artwork.invalid/icon.png" })
            {
                fixture.Transport.Icon = icon;
                var isolated = Capture(fixture.Service);
                Assert.Equal(0, isolated(8, CancellationToken.None).GetAwaiter().GetResult().Length);
            }
            Assert.Equal(4, fixture.Transport.Paths.Count);
        });

        Test("站点图标：同站点并发只读一次，等待者取消不影响原请求", () =>
        {
            using var fixture = new IconFixture();
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.Reply = (_, _) => pending.Task;
            var fetch = Capture(fixture.Service);
            var first = fetch(7, CancellationToken.None);
            var second = fetch(7, CancellationToken.None);
            using var cancelled = new CancellationTokenSource();
            var third = fetch(7, cancelled.Token);
            Assert.Equal(1, fixture.Transport.Paths.Count);
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => third.GetAwaiter().GetResult());
            pending.SetResult(IconTransport.JsonIcon("data:image/png;base64,AQID"));
            Assert.Equal("1,2,3", string.Join(',', first.GetAwaiter().GetResult()));
            Assert.Equal("1,2,3", string.Join(',', second.GetAwaiter().GetResult()));
            Assert.Equal(1, fixture.Transport.Paths.Count);
        });

        Test("站点图标：在飞读取取消后可重新请求，旧连接迟到不能回填", () =>
        {
            using var fixture = new IconFixture();
            var fetch = Capture(fixture.Service);
            fixture.Transport.Reply = (_, token) => Task.Delay(Timeout.Infinite, token).ContinueWith(
                task => { task.GetAwaiter().GetResult(); return IconTransport.JsonIcon(""); }, TaskScheduler.Default);
            using var cancelled = new CancellationTokenSource();
            var first = fetch(7, cancelled.Token);
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => first.GetAwaiter().GetResult());
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.Reply = (_, _) => pending.Task;
            var late = fetch(7, CancellationToken.None);
            fixture.Settings.MoviePilot.Username = "another-anonymous-user";
            pending.SetResult(IconTransport.JsonIcon("data:image/png;base64,AQID"));
            Assert.Throws<OperationCanceledException>(() => late.GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() => fetch(7, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(2, fixture.Transport.Paths.Count);
        });

        Test("站点图标：超过上限与跨源重定向均拒绝，不读取下一来源", () =>
        {
            using var fixture = new IconFixture();
            fixture.Transport.Reply = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(new byte[2 * 1024 * 1024 + 1]) });
            var fetch = Capture(fixture.Service);
            Assert.Throws<MoviePilotException>(() => fetch(7, CancellationToken.None).GetAwaiter().GetResult());
            fixture.Transport.Reply = (_, _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found) { Content = new StringContent("must not parse or follow") };
                response.Headers.Location = new Uri("https://other-origin.invalid/icon.png");
                return Task.FromResult(response);
            };
            Assert.Throws<MoviePilotException>(() => fetch(7, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(2, fixture.Transport.Paths.Count);
        });

        Test("站点图标：旧行和解码后的身份核对拒绝连接换代", () =>
        {
            using var fixture = new IconFixture();
            var resource = new MoviePilotResource
            { Title = "anonymous resource", SiteId = 7, TorrentInfo = JsonSerializer.SerializeToElement(new { }) };
            var row = new MoviePilotResourceRow(resource, _ => Task.CompletedTask, fetchSiteIcon: Capture(fixture.Service));
            Assert.Equal(3, row.FetchSiteIconAsync(CancellationToken.None).GetAwaiter().GetResult().Length);
            fixture.Settings.MoviePilot.Enabled = false;
            Assert.Throws<OperationCanceledException>(() => row.FetchSiteIconAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() => row.ValidateSiteIconAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Transport.Paths.Count);
        });

        Test("站点图标：同一资源页换连接重搜后新行捕获新身份，旧行保持失效", () =>
        {
            using var fixture = new IconFixture();
            fixture.Transport.Reply = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/stream", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                if (path.StartsWith("/api/v1/site/icon/", StringComparison.Ordinal))
                    return Task.FromResult(IconTransport.JsonIcon("data:image/png;base64,AQID"));
                Assert.True(path.StartsWith("/api/v1/search/", StringComparison.Ordinal));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        [{"torrent_info":{"title":"anonymous resource","site_name":"anonymous site","site":7,"size":1024}}]
                        """, Encoding.UTF8, "application/json")
                });
            };
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("first"));
            var old = vm.Versions.Single();
            Assert.Equal(3, old.FetchSiteIconAsync(CancellationToken.None).GetAwaiter().GetResult().Length);

            fixture.Settings.MoviePilot.Username = "another-anonymous-user";
            fixture.SeedSession();
            vm.SearchSites.ReloadPreference();
            ResourceFixture.Complete(vm.SearchAsync("second"));

            Assert.Equal(3, vm.Versions.Single().FetchSiteIconAsync(CancellationToken.None).GetAwaiter().GetResult().Length);
            Assert.Throws<OperationCanceledException>(() => old.FetchSiteIconAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(2, fixture.Transport.Paths.Count(path => path.StartsWith("/api/v1/site/icon/", StringComparison.Ordinal)));
        });
    }

    private static Func<int, CancellationToken, Task<byte[]>> Capture(MoviePilotService service)
    {
        var method = typeof(MoviePilotService).GetMethod("CaptureSiteIconFetcher");
        Assert.NotNull(method, "资源页没有站点图标读取入口");
        return (Func<int, CancellationToken, Task<byte[]>>)method!.Invoke(service, null)!;
    }

    private sealed class IconFixture : IDisposable
    {
        internal AppSettings Settings { get; } = new();
        internal IconTransport Transport { get; } = new();
        internal MoviePilotService Service { get; }
        private readonly MoviePilotClient _client;

        internal IconFixture()
        {
            Settings.MoviePilot.Enabled = true;
            Settings.MoviePilot.Url = "http://192.0.2.10:3001";
            Settings.MoviePilot.Username = "anonymous-icon-user";
            Settings.MoviePilot.ProtectedPassword = "placeholder";
            _client = new MoviePilotClient(Transport);
            Service = new(_client, new MoviePilotCredentials(new Protector()), Settings);
            SeedSession();
        }

        internal void SeedSession()
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var identity = typeof(MoviePilotService).GetMethod("CaptureIdentity", flags)!.Invoke(Service, null)!;
            var sessionType = typeof(MoviePilotService).GetNestedType("CachedSession", BindingFlags.NonPublic)!;
            var session = Activator.CreateInstance(sessionType, flags | BindingFlags.Public, null,
                [identity, new MoviePilotSession(new Uri("http://192.0.2.10:3001/"), "anonymous-icon-token", "anonymous-icon-user", true)], null);
            typeof(MoviePilotService).GetField("_session", flags)!.SetValue(Service, session);
            typeof(MoviePilotService).GetField("_availableIdentity", flags)!.SetValue(Service, identity);
        }

        public void Dispose() { Service.Dispose(); _client.Dispose(); }
    }

    private sealed class Protector : ISecretProtector
    {
        public string Protect(string text) => throw new AssertionException("不写凭据");
        public string Unprotect(string text) => throw new AssertionException("不解密或登录");
    }

    private sealed class IconTransport : HttpMessageHandler
    {
        internal string Icon { get; set; } = "data:image/png;base64,AQID";
        internal List<string> Paths { get; } = [];
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Reply { get; set; }

        internal static HttpResponseMessage JsonIcon(string icon) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new { success = true, data = new { icon } }), Encoding.UTF8, "application/json") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("192.0.2.10", request.RequestUri!.Host);
            Paths.Add(request.RequestUri.PathAndQuery);
            if (Reply is { } reply) return reply(request, cancellationToken);
            if (request.RequestUri.AbsolutePath.StartsWith("/api/v1/site/icon/", StringComparison.Ordinal))
            {
                Assert.Equal("anonymous-icon-token", request.Headers.Authorization?.Parameter);
                return Task.FromResult(JsonIcon(Icon));
            }
            Assert.Equal("/api/v1/system/cache/image", request.RequestUri.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([4, 5, 6]) });
        }
    }
}
