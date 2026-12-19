using System.Net;
using System.Net.Sockets;
using System.Text;
using Momoka.AniBt;
using Momoka.Bangumi;
using Momoka.Configuration;
using Momoka.Infrastructure;

namespace Momoka.Tests;

/// <summary>
/// 设置 → 关于 → 网络的地址解析、设置读写，以及 AniBT 请求的代理出口。
/// </summary>
internal static class ProxySettingsTests
{
    public static void Register()
    {
        TestHarness.Test("代理：认得 http(s)、socks5、socks5h 与不写 scheme 的 host:port", () =>
        {
            foreach (var (input, canonical, browser) in new[]
            {
                ("http://172.17.0.1:8888", "http://172.17.0.1:8888", "--proxy-server=http://172.17.0.1:8888"),
                (" HTTP://Proxy.Example:8080/ ", "http://proxy.example:8080", "--proxy-server=http://proxy.example:8080"),
                ("https://proxy.example:443", "https://proxy.example:443", "--proxy-server=https://proxy.example:443"),
                ("socks5://127.0.0.1:1080", "socks5://127.0.0.1:1080", "--proxy-server=socks5://127.0.0.1:1080"),
                // socks5h 是 curl 的写法（域名也交给代理解析）；Chromium 只认 socks5，换算在 BrowserArgument 里。
                ("socks5h://127.0.0.1:1080", "socks5h://127.0.0.1:1080", "--proxy-server=socks5://127.0.0.1:1080"),
                ("127.0.0.1:8686", "http://127.0.0.1:8686", "--proxy-server=http://127.0.0.1:8686"),
                ("http://[::1]:8686", "http://[::1]:8686", "--proxy-server=http://[::1]:8686")
            })
            {
                Assert.True(ProxyEndpoint.TryParse(input, out _), input);
                Assert.Equal(canonical, ProxyEndpoint.Normalize(input));
                Assert.Equal(browser, ProxyEndpoint.BrowserArgument(input));
            }

            var socks = (WebProxy)ProxyEndpoint.CreateWebProxy("socks5h://127.0.0.1:1080")!;
            Assert.Equal("socks5", socks.Address!.Scheme);
            Assert.Equal("127.0.0.1", socks.Address.Host);
            Assert.Equal(1080, socks.Address.Port);

            var http = (WebProxy)ProxyEndpoint.CreateWebProxy("172.17.0.1:8888")!;
            Assert.Equal("http", http.Address!.Scheme);
            Assert.Equal(8888, http.Address.Port);

            var ipv6 = (WebProxy)ProxyEndpoint.CreateWebProxy("http://[::1]:8686")!;
            Assert.Equal("[::1]", ipv6.Address!.Host);
        });

        TestHarness.Test("代理：空、带凭据、带路径、少端口的 socks 与控制字符都不认", () =>
        {
            foreach (var input in new[]
            {
                "", "   ", "http://user:pass@host:8080", "http://user@host:8080", "http://host:8080/path",
                "ftp://host:21", "socks5://host", "http://host:8080?x=1", "http://host:8080#f",
                "http://host:0", "http://host:70000", "http://host:8080\r\n--evil"
            })
            {
                Assert.False(ProxyEndpoint.TryParse(input, out _), input);
                Assert.Null(ProxyEndpoint.BrowserArgument(input));
                Assert.Null(ProxyEndpoint.CreateWebProxy(input));
            }

            Assert.Equal("", ProxyEndpoint.Normalize(null));
            Assert.Equal("", ProxyEndpoint.Normalize("   "));
            // 认不出的值原样保留，用户可以继续编辑。
            Assert.Equal("还没写完", ProxyEndpoint.Normalize("  还没写完  "));
        });

        TestHarness.Test("代理：缺键为空、手改值读盘归一、null 段回装机默认", () =>
        {
            var missing = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + "}", PassthroughSecretProtector.Instance);
            Assert.Equal("", missing.Network.ProxyServer);

            var typed = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Network\":{\"ProxyServer\":\" 172.17.0.1:8888 \"}}", PassthroughSecretProtector.Instance);
            Assert.Equal("http://172.17.0.1:8888", typed.Network.ProxyServer);

            var damaged = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + ",\"Network\":null}",
                PassthroughSecretProtector.Instance);
            Assert.Equal("", damaged.Network.ProxyServer);

            var junk = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Network\":{\"ProxyServer\":\" 随便写的 \"}}", PassthroughSecretProtector.Instance);
            Assert.Equal("随便写的", junk.Network.ProxyServer);
        });

        TestHarness.Test("代理：备份带上、恢复配置盖回、恢复默认清空", () =>
        {
            var live = new AppSettings();
            live.Network.ProxyServer = "socks5://127.0.0.1:1080";

            var backup = SettingsPreferences.ToBackupDocument(live);
            Assert.Equal("socks5://127.0.0.1:1080", backup.Network.ProxyServer);

            live.Network.ProxyServer = "http://other:8080";
            SettingsPreferences.Apply(live, backup);
            Assert.Equal("socks5://127.0.0.1:1080", live.Network.ProxyServer);

            SettingsPreferences.Apply(live, new AppSettings());
            Assert.Equal("", live.Network.ProxyServer);
        });

        TestHarness.Test("代理：Bangumi 同步默认传输固定不跟随重定向且不带 Cookie", () =>
        {
            using var handler = ProxiedHttpClient.CreateHandler("127.0.0.1:1080");
            Assert.False(handler.AllowAutoRedirect);
            Assert.False(handler.UseCookies);
            Assert.Null(handler.Credentials);
            var proxy = (WebProxy)handler.Proxy!;
            Assert.Equal("http://127.0.0.1:1080/", proxy.Address!.ToString());
        });

        TestHarness.Test("代理：注入传输不读代理，关闭 AniBT 中止当前请求，Bangumi 等最后一项完成", async () =>
        {
            static string UnexpectedProxy() => throw new InvalidOperationException("不应读取系统设置");
            const string cover = "https://r2.anibt.net/cover.png";
            var images = new PendingHandler();
            using var ani = new AniBtClient(images, UnexpectedProxy);
            var image = ani.CalendarCoverAsync(cover, default);
            Assert.False(image.IsCompleted);
            ani.Dispose();
            Assert.True(images.Disposed);
            Assert.Equal(0, (await image.WaitAsync(TimeSpan.FromSeconds(2))).Length);
            Assert.Equal(nameof(AniBtClient), Assert.Catch<ObjectDisposedException>(() =>
                ani.CalendarCoverAsync(cover, default).GetAwaiter().GetResult()).ObjectName);

            var scores = new PendingHandler();
            using var bgm = new BangumiClient(scores, UnexpectedProxy);
            using var cancellation = new CancellationTokenSource();
            var first = bgm.RatingAsync(1, cancellation.Token);
            var last = bgm.RatingAsync(2, default);
            bgm.Dispose();
            Assert.Equal(nameof(BangumiClient), Assert.Catch<ObjectDisposedException>(() =>
                bgm.RatingAsync(3, default).GetAwaiter().GetResult()).ObjectName);
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => first.GetAwaiter().GetResult());
            Assert.False(scores.Disposed || last.IsCompleted);
            scores.Response.SetResult(new(HttpStatusCode.NotFound));
            Assert.Null(await last);
            Assert.True(scores.Disposed);
        });

        TestHarness.Test("代理：AniBT 目录搜索使用当前代理，切换地址保留正在进行的请求", async () =>
        {
            using var firstProxy = new TcpListener(IPAddress.Loopback, 0);
            using var secondProxy = new TcpListener(IPAddress.Loopback, 0);
            firstProxy.Start();
            secondProxy.Start();
            var firstPort = ((IPEndPoint)firstProxy.LocalEndpoint).Port;
            var secondPort = ((IPEndPoint)secondProxy.LocalEndpoint).Port;
            var settings = new AppSettings();
            settings.Network.ProxyServer = $"127.0.0.1:{firstPort}";
            using var client = new AniBtClient(readProxyServer: () => settings.Network.ProxyServer);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var firstSearch = ExpectProxyRejectionAsync(client, timeout.Token);
            using var firstTunnel = await firstProxy.AcceptTcpClientAsync(timeout.Token);
            await AssertAniBtConnectAsync(firstTunnel, timeout.Token);

            settings.Network.ProxyServer = $"http://127.0.0.1:{secondPort}";
            var secondSearch = ExpectProxyRejectionAsync(client, timeout.Token);
            using var secondTunnel = await secondProxy.AcceptTcpClientAsync(timeout.Token);
            await AssertAniBtConnectAsync(secondTunnel, timeout.Token);
            await RejectTunnelAsync(secondTunnel, timeout.Token);
            await secondSearch;

            Assert.False(firstSearch.IsCompleted, "切换代理提前中断了旧请求");
            await RejectTunnelAsync(firstTunnel, timeout.Token);
            await firstSearch;
        });

        TestHarness.Test("代理：AniBT 清空地址后恢复系统代理", async () =>
        {
            using var systemProxy = new TcpListener(IPAddress.Loopback, 0);
            using var explicitProxy = new TcpListener(IPAddress.Loopback, 0);
            systemProxy.Start();
            explicitProxy.Start();
            var systemPort = ((IPEndPoint)systemProxy.LocalEndpoint).Port;
            var explicitPort = ((IPEndPoint)explicitProxy.LocalEndpoint).Port;
            var previousProxy = HttpClient.DefaultProxy;
            try
            {
                HttpClient.DefaultProxy = new WebProxy($"http://127.0.0.1:{systemPort}");
                var settings = new AppSettings();
                settings.Network.ProxyServer = $"http://127.0.0.1:{explicitPort}";
                using var client = new AniBtClient(readProxyServer: () => settings.Network.ProxyServer);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

                var explicitSearch = ExpectProxyRejectionAsync(client, timeout.Token);
                using var explicitTunnel = await explicitProxy.AcceptTcpClientAsync(timeout.Token);
                await AssertAniBtConnectAsync(explicitTunnel, timeout.Token);
                await RejectTunnelAsync(explicitTunnel, timeout.Token);
                await explicitSearch;

                SettingsPreferences.Apply(settings, new AppSettings());
                var systemSearch = ExpectProxyRejectionAsync(client, timeout.Token);
                using var systemTunnel = await systemProxy.AcceptTcpClientAsync(timeout.Token);
                await AssertAniBtConnectAsync(systemTunnel, timeout.Token);
                await RejectTunnelAsync(systemTunnel, timeout.Token);
                await systemSearch;
            }
            finally
            {
                HttpClient.DefaultProxy = previousProxy;
            }
        });
    }

    private sealed class PendingHandler : HttpMessageHandler
    {
        internal TaskCompletionSource<HttpResponseMessage> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Response.Task.WaitAsync(token);
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private static async Task ExpectProxyRejectionAsync(AniBtClient client, CancellationToken cancellationToken)
    {
        try { await client.SearchCatalogAsync("Anime", null, cancellationToken); }
        catch (AniBtException error) when (error.InnerException is HttpRequestException) { return; }
        throw new InvalidOperationException("AniBT 没有报告代理拒绝连接");
    }

    private static async Task AssertAniBtConnectAsync(TcpClient tunnel, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(tunnel.GetStream(), Encoding.ASCII, leaveOpen: true);
        var request = await reader.ReadLineAsync(cancellationToken);
        Assert.Equal("CONNECT anibt.net:443 HTTP/1.1", request);
        while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 }) { }
    }

    private static ValueTask RejectTunnelAsync(TcpClient tunnel, CancellationToken cancellationToken) =>
        tunnel.GetStream().WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),
            cancellationToken);
}
