using Momoka.Media;

namespace Momoka.Plex;

public sealed partial class PlexClient
{
    /// <summary>单条刷新元数据：先核对 provider 的 manage 特性，再按写入语义发送一次 PUT。</summary>
    public async Task RefreshMetadataAsync(PlexConnection c, string ratingKey, CancellationToken ct = default,
        Action? confirmed = null, Action? beforeWrite = null)
    {
        var id = PlexContainerIdentity.Id(ratingKey);
        var capabilities = await GetMenuCapabilitiesAsync(c, ct).ConfigureAwait(false);
        if (!capabilities.CanRefreshMetadata)
            throw new InvalidOperationException(capabilities.VerificationError ?? "当前 Plex 账号没有刷新元数据的权限");
        beforeWrite?.Invoke();
        ct.ThrowIfCancellationRequested();
        c.ThrowIfNotCurrent();
        await http.WriteAsync(HttpMethod.Put,
            PlexEndpoint.Api(c.ApiBase, "library/metadata/" + id + "/refresh"),
            c.Call, ct, confirmed).ConfigureAwait(false);
    }

    /// <summary>
    /// 扫描媒体库分区：沿用 Plex Web 的 GET 路由。服务端接受后只代表已开始后台扫描，
    /// 结果要通过重新刷新页面或条目观察。
    /// </summary>
    public async Task ScanLibraryAsync(PlexConnection c, string sectionId, CancellationToken ct = default,
        Action? confirmed = null, Action? beforeWrite = null)
    {
        var id = PlexContainerIdentity.Id(sectionId);
        var capabilities = await GetMenuCapabilitiesAsync(c, ct).ConfigureAwait(false);
        if (!capabilities.CanScanLibrary)
            throw new InvalidOperationException(capabilities.VerificationError ?? "当前 Plex 账号没有扫描媒体库的权限");
        beforeWrite?.Invoke();
        ct.ThrowIfCancellationRequested();
        c.ThrowIfNotCurrent();
        await http.WriteGetAsync(PlexEndpoint.Api(c.ApiBase, "library/sections/" + id + "/refresh"),
            c.Call, ct, confirmed).ConfigureAwait(false);
    }

    /// <summary>媒体信息只读查询；版本严格按 Media 划分，Part 归属在版本内部。</summary>
    public async Task<PlexMediaInfo> GetMediaInfoAsync(PlexConnection c, string ratingKey,
        CancellationToken ct = default)
    {
        var id = PlexContainerIdentity.Id(ratingKey);
        var root = await GetMetadataAsync(c, id, ct).ConfigureAwait(false);
        return PlexMediaInfo.Parse(root, id);
    }
}
