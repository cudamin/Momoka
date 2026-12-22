namespace Momoka.Emby;

/// <summary>
/// 实时通道那一条 URL 和它上面过的消息 —— 能被单测钉住的那部分，和 <see cref="LibraryWatch"/> 分开写。
/// <para>
/// 为什么单独一层：URL 怎么拼、什么消息算「有变更」，屏上都看不出来 —— 拼错的那一版只会表现为「一直连不上」，
/// 判错的那一版只会表现为「有新东西却不刷」或者「没事乱刷」。这两件事都是能被单测钉死的，所以放在 Core 里、
/// 不碰网络。
/// </para>
/// <para>
/// 端点本身不在 <c>emby-openapi.json</c> 里（434 条路径里没有一条 socket 路径，<c>LibraryChanged</c> 在文档里
/// 出现 0 次）—— 这一层照的是 Emby Theater 的实现（<c>apiclient.js</c> 的 <c>openWebSocket</c>）：
/// <c>emby/socket</c> 换成 <c>embywebsocket</c>，<c>https</c> 换 <c>wss</c>、<c>http</c> 换 <c>ws</c>，
/// 公开 URL 只携带 <c>deviceId</c>，不含令牌。
/// </para>
/// <para>
/// 唯一例外：Emby 服务端只在 WebSocket 握手 URL 的 <c>api_key</c> 查询参数上把连接挂到会话并下发
/// <c>LibraryChanged</c>（官方 JS 的 <c>openWebSocket</c> 与官方 C# 的 <c>GetWebSocketUrl</c> 都这样拼；
/// 2026-11 实服仅请求头握手虽返回 101，但后续 0 条库变更通知）。含令牌的线缆 URI 只放在内部
/// <see cref="EmbyRealtimeWireUri"/> 中，仅用于 Emby WebSocket 握手，<see cref="object.ToString"/> 强制脱敏；
/// Jellyfin、Plex、飞牛影视、REST 与播放器交接继续禁止 URL 令牌。
/// </para>
/// </summary>
public static class EmbyRealtimeProtocol
{
    public static bool Supports(MediaServerKind kind) => kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex;

    /// <summary>公开/可日志化的实时 URL 只包含端点和设备号，任何产品都不含令牌。</summary>
    public static Uri Build(Uri apiBase, string deviceId, MediaServerKind kind = MediaServerKind.Emby)
    {
        ArgumentNullException.ThrowIfNull(apiBase);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        if (!Supports(kind)) throw new NotSupportedException("该服务器没有受支持的实时通道");
        var scheme = apiBase.Scheme switch
        {
            "https" => "wss",
            "http" => "ws",
            _ => throw new ArgumentException("实时通道只支持 http/https", nameof(apiBase))
        };
        var basePath = apiBase.AbsolutePath.TrimEnd('/');
        // Emby 官方 JS 与 C# 使用不同别名；保留现有 C# 拼法，实服兼容仍需核对。
        var endpoint = kind switch
        {
            MediaServerKind.Jellyfin => "socket",
            MediaServerKind.Plex => ":/websockets/notifications",
            _ => "embywebsocket"
        };
        return new UriBuilder(apiBase)
        {
            Scheme = scheme,
            Path = $"{basePath}/{endpoint}",
            Query = kind == MediaServerKind.Plex ? "" : "deviceId=" + Uri.EscapeDataString(deviceId),
            Fragment = "",
            UserName = "",
            Password = ""
        }.Uri;
    }

    /// <summary>
    /// 各产品握手所需内容。<see cref="Url"/> 是公开/可日志化的无令牌地址；<see cref="WireUrl"/> 是仅供
    /// <c>ClientWebSocket.ConnectAsync</c> 使用的内部线缆地址，只有 Emby 会在其上追加 <c>api_key</c>。
    /// </summary>
    internal sealed record EmbyRealtimeHandshake(
        Uri Url,
        EmbyRealtimeWireUri WireUrl,
        List<KeyValuePair<string, string>> Headers)
    {
        /// <summary>整体打印时也不带出任何请求头值或令牌。</summary>
        public override string ToString() =>
            $"EmbyRealtimeHandshake {{ Url = {Url}, WireUrl = {WireUrl}, Headers = {Headers.Count} 项 }}";
    }

    /// <summary>复用各产品已支持的头部鉴权；仅 Emby 的线缆 URI 额外携带 api_key，其余产品仍只用请求头。</summary>
    internal static EmbyRealtimeHandshake Handshake(EmbyConnection connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection.AccessToken);
        if (connection.AccessToken.Any(char.IsControl)) throw new ArgumentException("实时通道凭据无效");
        var url = Build(connection.ApiBase, connection.Device.DeviceId, connection.ServerKind);
        var headers = MediaServerHeaders.Create(connection.Device, connection.AccessToken, connection.ServerKind);
        var wireUrl = connection.ServerKind == MediaServerKind.Emby
            ? EmbyRealtimeWireUri.WithEmbyApiKey(url, connection.AccessToken)
            : EmbyRealtimeWireUri.TokenFree(url);
        return new(url, wireUrl, headers);
    }

    /// <summary>
    /// 这条消息算不算「服务器上可能有了新东西」。<c>null</c> 或读不出来的一律不算。
    /// <para>
    /// 只认 <c>LibraryChanged</c>。<b>不认 <c>Sessions</c></b> —— 那一类在播放期间是每 2 秒一条（真机实测：
    /// 90 秒窗口里 21 条，电视一开机就变成精确的 2 秒一拍），拿它当刷新的信号，等于看片的时候主页一直在重读。
    /// 也不认 <c>RefreshProgress</c>（那是扫描进度条，扫一遍发十几条，和「有没有新东西」是两回事）。
    /// </para>
    /// <para>
    /// <c>UserDataChanged</c> 同样不算：那是「观看进度变了」——用户自己正在看的那一集，主页那几排本来就该
    /// 由播放回来的那一趟（<c>RefreshActive</c>）管，不该由这里再触发一次整页重读。
    /// </para>
    /// </summary>
    public static bool IsLibraryChanged(string? messageType) =>
        string.Equals(messageType, "LibraryChanged", StringComparison.Ordinal);

    /// <summary>
    /// 从一帧（可能是分片拼起来的）里取出 <c>MessageType</c>；不是 JSON、或者没有这个字段，返回 <c>null</c>。
    /// 只有取字段这一件事 —— 不解析 Data，因为上层只把它当信号用（见 <see cref="IsLibraryChanged"/>）。
    /// </summary>
    public static string? ReadMessageType(ReadOnlySpan<char> frame)
    {
        if (frame.IsEmpty) return null;

        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(frame.ToString()));
            if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartObject) return null;

            while (reader.Read())
            {
                if (reader.TokenType != System.Text.Json.JsonTokenType.PropertyName) continue;
                if (!reader.ValueTextEquals("MessageType")) continue;
                return reader.Read() && reader.TokenType == System.Text.Json.JsonTokenType.String
                    ? reader.GetString()
                    : null;
            }
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        return null;
    }
}

/// <summary>
/// 仅供 Emby WebSocket 握手使用的内部线缆 URI。令牌只存在于私有 <see cref="Uri"/> 中，除显式
/// <see cref="ForConnectAsync"/> 外不暴露任何可打印/可序列化形态；<see cref="object.ToString"/> 强制脱敏，
/// 避免未来日志、异常或诊断文本直接带出查询参数里的 api_key。
/// </summary>
internal sealed class EmbyRealtimeWireUri
{
    private const string RedactedApiKey = "[redacted]";
    private readonly Uri _target;
    private readonly string _display;

    private EmbyRealtimeWireUri(Uri target, string display)
    {
        _target = target;
        _display = display;
    }

    internal static EmbyRealtimeWireUri WithEmbyApiKey(Uri tokenFreeUrl, string token)
    {
        var query = tokenFreeUrl.Query.TrimStart('?');
        var builder = new UriBuilder(tokenFreeUrl)
        {
            Query = (query.Length == 0 ? "" : query + "&") + "api_key=" + Uri.EscapeDataString(token)
        };
        var target = builder.Uri;
        return new(target, EmbyHttp.Redact(tokenFreeUrl) + "?api_key=" + RedactedApiKey);
    }

    internal static EmbyRealtimeWireUri TokenFree(Uri url) => new(url, url.ToString());

    /// <summary>只在 <c>ClientWebSocket.ConnectAsync</c> 调用点显式取用，禁止转交日志、异常或诊断。</summary>
    internal Uri ForConnectAsync() => _target;

    public override string ToString() => _display;
}
