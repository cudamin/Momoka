using System.Net;

namespace Momoka.Infrastructure;

/// <summary>匿名请求按当前代理复用连接池。代理切换后，旧池等最后一个请求读完正文再释放。</summary>
internal sealed class ProxiedHttpClient(string owner, HttpMessageHandler? handler, Func<string?>? readProxyServer,
    Func<HttpMessageHandler, HttpClient> createHttp)
{
    private readonly Lock _gate = new();
    private readonly Func<string?>? _readProxyServer = handler is null ? readProxyServer : null;
    private Connection? _current = new(createHttp(handler ?? CreateHandler(null)), null);

    internal static SocketsHttpHandler CreateHandler(string? proxy) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        Proxy = ProxyEndpoint.CreateWebProxy(proxy),
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    internal Connection Acquire()
    {
        lock (_gate)
        {
            var current = _current ?? throw new ObjectDisposedException(owner);
            var proxy = _readProxyServer?.Invoke();
            if (current.Proxy != proxy)
            {
                _current = new(createHttp(CreateHandler(proxy)), proxy);
                if (current.Active == 0) current.Http.Dispose();
                current = _current;
            }
            current.Active++;
            return current;
        }
    }

    internal void Release(Connection connection)
    {
        lock (_gate)
            if (--connection.Active == 0 && connection != _current) connection.Http.Dispose();
    }

    internal void Close(bool cancelPending)
    {
        lock (_gate)
        {
            var current = _current;
            if (cancelPending) current?.Http.Dispose();
            _current = null;
            if (!cancelPending && current?.Active == 0) current.Http.Dispose();
        }
    }

    internal sealed class Connection(HttpClient http, string? proxy)
    {
        internal HttpClient Http { get; } = http;
        internal string? Proxy { get; } = proxy;
        internal int Active { get; set; }
    }
}
