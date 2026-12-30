using Momoka.Infrastructure;

namespace Momoka.Media;

/// <summary>只接受当前服务器的转码路径。代理挂载点由连接确定，服务端可能返回不含该挂载点的根路径。</summary>
internal static class TranscodeAddress
{
    private static readonly HashSet<string> CredentialNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "api_key", "apikey", "token", "access_token", "authorization", "x-plex-token", "x-emby-token",
        "x-mediabrowser-token", "x-emby-authorization", "cookie", "password", "authx"
    };

    internal static Uri Resolve(Uri apiBase, string resourcePath, Uri parent, string reference, string? token)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 16_384 || reference.Any(char.IsControl)
            || reference.StartsWith("//", StringComparison.Ordinal) || reference.IndexOfAny(['#', '\\']) >= 0
            || !Uri.TryCreate(parent, reference, out var url) || !ServerEndpoint.SameOrigin(apiBase, url)
            || url.UserInfo.Length > 0 || url.Fragment.Length > 0) throw Invalid();

        var path = url.AbsolutePath;
        var root = apiBase.AbsolutePath + resourcePath;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            // 例如反向代理下的 /v/api/v1/play/...、/emby/Videos/... 和 /video/:/transcode/...。
            var relative = path.TrimStart('/');
            foreach (var mount in new[] { "v/", "emby/" })
                if (apiBase.AbsolutePath.EndsWith("/" + mount, StringComparison.OrdinalIgnoreCase)
                    && relative.StartsWith(mount, StringComparison.OrdinalIgnoreCase)) relative = relative[mount.Length..];
            if (!relative.StartsWith(resourcePath, StringComparison.OrdinalIgnoreCase)) throw Invalid();
            path = apiBase.AbsolutePath + relative;
        }
        if (path[root.Length..].Split('/').Any(segment => UnsafeSegment(Uri.UnescapeDataString(segment)))) throw Invalid();

        // Emby/Jellyfin 可在子清单或分片上附加旧式认证。只沿用非认证参数，逐次重新加请求头。
        var pairs = new List<string>();
        foreach (var pair in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var key = Uri.UnescapeDataString(pair.Split('=', 2)[0]);
            if (CredentialNames.Contains(key)) continue;
            if (key.Length == 0 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ':')))
                throw Invalid();
            pairs.Add(pair);
        }
        var result = new UriBuilder(apiBase) { Path = path, Query = string.Join('&', pairs) }.Uri;
        var decoded = Uri.UnescapeDataString(result.PathAndQuery);
        if (decoded.Any(char.IsControl) || Uri.UnescapeDataString(decoded) != decoded
            || token is { Length: > 0 } && (token.Length >= 8
            ? decoded.Contains(token, StringComparison.Ordinal) : decoded.Split('/', '?', '&', '=').Contains(token))) throw Invalid();
        return result;
    }

    private static bool UnsafeSegment(string value) => value is "." or ".." || value.Any(char.IsControl)
        || value.IndexOfAny(['/', '\\', '?', '#', '%']) >= 0;

    private static InvalidDataException Invalid() => new("服务器返回了无效的转码地址");
}
