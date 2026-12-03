namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    /// <summary>资源行捕获原连接；站点图标只经此 MoviePilot 读取，同一批卡片复用已读字节。</summary>
    public Func<int, CancellationToken, Task<byte[]>> CaptureSiteIconFetcher()
    {
        SessionIdentity identity;
        try { identity = CaptureIdentity(); }
        catch (MoviePilotException) { return (_, _) => Task.FromCanceled<byte[]>(new CancellationToken(true)); }
        var cache = new Dictionary<int, byte[]>();
        var siteReads = new Dictionary<int, SemaphoreSlim>();
        var uncachedSiteRead = new SemaphoreSlim(1, 1);
        var cachedBytes = 0;
        return async (siteId, cancellationToken) =>
        {
            CheckIdentity(identity, cancellationToken);
            if (siteId <= 0) return [];
            SemaphoreSlim siteRead;
            lock (cache)
            {
                if (cache.TryGetValue(siteId, out var cached)) return cached;
                if (!siteReads.TryGetValue(siteId, out siteRead!))
                    siteRead = siteReads.Count < 128 ? siteReads[siteId] = new(1, 1) : uncachedSiteRead;
            }
            await siteRead.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                CheckIdentity(identity, cancellationToken);
                lock (cache) if (cache.TryGetValue(siteId, out var cached)) return cached;
                await _imageReads.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    CheckIdentity(identity, cancellationToken);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    var icon = await CallAsync((apiBase, token, client) =>
                        client.GetSiteIconAsync(apiBase, token, siteId, timeout.Token), timeout.Token, identity).ConfigureAwait(false);
                    byte[] bytes = [];
                    if (icon.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                    {
                        var comma = icon.IndexOf(',');
                        if (comma is > 0 and < 80 && icon[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                        {
                            try { bytes = Convert.FromBase64String(icon[(comma + 1)..]); }
                            catch (FormatException) { /* 无效图标保留首字占位。 */ }
                        }
                    }
                    else if (Uri.TryCreate(icon, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.UserInfo.Length == 0)
                    {
                        var proxy = MoviePilotAddress.Combine(identity.ApiBase, $"api/v1/system/cache/image?url={Uri.EscapeDataString(url.AbsoluteUri)}");
                        bytes = await identity.Client.GetSiteIconContentAsync(proxy, null, timeout.Token).ConfigureAwait(false);
                    }
                    CheckIdentity(identity, timeout.Token);
                    lock (cache)
                        if (cache.Count < 128 && cachedBytes + bytes.Length <= 8 * 1024 * 1024)
                        {
                            cache[siteId] = bytes;
                            cachedBytes += bytes.Length;
                        }
                    return bytes;
                }
                finally { _imageReads.Release(); }
            }
            finally { siteRead.Release(); }
        };
    }
}
