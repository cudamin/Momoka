namespace Momoka.Emby;

public sealed partial class EmbyClient
{
    public Task<ItemsResult> GetLibraryItemsAsync(string collectionType, LibrarySection section, string? group,
        ItemQuery query, CancellationToken cancellationToken)
    {
        // Emby 的签单由库根 Subviews 决定（4.10.3.0 tv.js / videos.js getTabs），Subviews 只在库根条目上
        // 拿得到，所以 Emby 这一边不在这里按写死的名单拒绝；Jellyfin / Plex / 飞牛 保持各自的名单检查。
        var supported = Connection.ServerKind == MediaServerKind.Emby
            ? Enum.IsDefined(section)
            : LibraryBrowse.Sections(collectionType, Connection.ServerKind).Any(entry => entry.Section == section)
                || Connection.IsJellyfin && section == LibrarySection.Favorites;
        if (!supported) throw new NotSupportedException("当前服务器不支持此媒体库分类");
        if (Connection.IsFnNas || Connection.IsPlex || Connection.IsFnMusic) return GetItemsAsync(query, cancellationToken);
        var path = LibraryBrowse.Path(section, group, Connection.UserId, Connection.ServerKind);
        if (section == LibrarySection.Upcoming)
            return http.GetJsonAsync<ItemsResult>(Url(path, LibraryUpcoming.Parameters(query, Connection.UserId, Connection.ServerKind)),
                Context, cancellationToken);
        return http.GetJsonAsync<ItemsResult>(LibraryUrl(path, query.ToParameters()), Context, cancellationToken);
    }

    private Uri LibraryUrl(string path, (string Key, string? Value)[] parameters) =>
        path is "Genres" or "Studios" or "Trailers"
            ? Url(path, [.. parameters, ("UserId", Connection.UserId)])
            : Url(path, parameters);

    /// <summary>数当前列表中从指定首字起的条目。未指定首字时取整个列表的总数。</summary>
    internal async Task<int> GetAlphaCountAsync(ItemQuery query, LibrarySection section, string? group,
        string? from, CancellationToken cancellationToken)
    {
        // 索引页数类型名或台名。下钻后数条目，预告片也沿用 Items + IncludeItemTypes=Trailer。
        var target = LibraryBrowse.IsIndex(section, group) ? section : LibrarySection.Items;
        var path = LibraryBrowse.Path(target, null, Connection.UserId, Connection.ServerKind);
        var url = LibraryUrl(path, query.AlphaCountParameters(from));
        var result = await http.GetJsonAsync<AlphaCountResult>(url, Context, cancellationToken).ConfigureAwait(false);
        return result.TotalRecordCount switch
        {
            null => throw new EmbyApiException("服务器未返回条目总数，请重试"),
            < 0 => throw new EmbyApiException("服务器返回的条目总数无效，请重试"),
            int count => count
        };
    }

    // 仅计数需要区分缺字段与明确的零条，普通分页仍使用 ItemsResult。
    private sealed record AlphaCountResult(int? TotalRecordCount);

    /// <summary>
    /// 补齐库根条目的 <see cref="EmbyItem.Subviews"/>。实测 4.10.1.0 / 4.10.3.0：<c>/Views</c> 即使点名
    /// <c>Fields=Subviews</c> 也不带它，只有按条目问才发。4.10.3.0 网页端的签单由 <c>Subviews</c> 决定
    /// （电视剧库带 <c>collections</c>、混合内容库带 <c>playlists</c> 与 <c>collections</c>），所以每个
    /// 还没有 Subviews 的 Emby 库都要问，一个请求问齐。
    /// </summary>
    public async Task FetchLibrarySubviewsAsync(IReadOnlyList<EmbyItem> libraries, CancellationToken cancellationToken)
    {
        if (Connection.IsFnNas || Connection.IsPlex || Connection.IsFnMusic) return;
        var ids = libraries
            .Where(item => item.Subviews is null && item.Id.Length > 0)
            .Select(item => item.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (ids.Length == 0) return;
        var url = Url($"Users/{Connection.UserId}/Items",
            ("Ids", string.Join(',', ids)),
            // 没有这个类型筛选时，服务器不把 CollectionFolder 放进 Ids 查询的结果里。
            ("IncludeItemTypes", EmbyItemType.CollectionFolder),
            ("Fields", "Subviews"));
        var result = await http.GetJsonAsync<ItemsResult>(url, Context, cancellationToken).ConfigureAwait(false);
        var found = result.Items
            .Where(item => item.Subviews is not null)
            .ToDictionary(item => item.Id, item => item.Subviews!, StringComparer.Ordinal);
        foreach (var library in libraries)
            if (library.Subviews is null && found.TryGetValue(library.Id, out var subviews))
                library.Subviews = subviews;
    }
}
