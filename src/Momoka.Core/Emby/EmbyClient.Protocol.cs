namespace Momoka.Emby;

public sealed partial class EmbyClient
{
    private Uri Url(string path, params (string Key, string? Value)[] query)
    {
        if (Connection.IsFnMusic) throw new NotSupportedException("飞牛音乐不支持此影视操作");
        if (Connection.IsFnNas) throw new NotSupportedException("飞牛影视不支持此 Emby 操作");
        if (Connection.IsPlex) throw new NotSupportedException("Plex 不支持此 Emby 操作");
        if (!Connection.IsJellyfin) return EmbyUrl.Combine(ApiBase, path, query);
        if (path is "Items/Metadata/Reset" or "Images/Remote" or "Items/RemoteSearch/Image" || path.EndsWith("/HideFromResume", StringComparison.Ordinal)
            || query.Any(pair => pair.Key.EndsWith("RefreshMode", StringComparison.OrdinalIgnoreCase)
                && pair.Value == "ValidationOnly")) RequireEmby("此操作");
        var parameters = query.Select(pair => pair.Key.Equals("Fields", StringComparison.OrdinalIgnoreCase)
            ? (pair.Key, pair.Value is null ? null : JellyfinQuery.FilterFields(pair.Value))
            : pair.Key.Equals("SortBy", StringComparison.OrdinalIgnoreCase)
                ? (pair.Key, pair.Value is null ? null : JellyfinQuery.FilterSort(pair.Value)) : pair).ToList();
        parameters.RemoveAll(pair => pair.Key.Equals("ReplaceThumbnailImages", StringComparison.OrdinalIgnoreCase));
        // Jellyfin's /Items has no GroupItemsIntoCollections parameter; grouping is a per-library server
        // setting there. Sending an Emby-only key would be silently ignored at best.
        parameters.RemoveAll(pair => pair.Key.Equals("GroupItemsIntoCollections", StringComparison.OrdinalIgnoreCase));
        // 12.x 的 /Items 已删除 IsVirtualUnaired（12.4 OpenAPI）；10.10 未勾「未播出的剧集」才需要它。
        if (Connection.UsesJellyfin12Routes)
            parameters.RemoveAll(pair => pair.Key.Equals(EmbyFilterBy.Keys.IsVirtualUnaired, StringComparison.OrdinalIgnoreCase));
        var prefix = $"Users/{Connection.UserId}/";
        if (Connection.UsesJellyfin12Routes && path.StartsWith(prefix, StringComparison.Ordinal))
        {
            var relative = path[prefix.Length..];
            path = relative switch
            {
                "Views" => "UserViews",
                "Items/Resume" => "UserItems/Resume",
                "Items/Latest" => "Items/Latest",
                _ when relative.StartsWith("PlayedItems/", StringComparison.Ordinal) => "User" + relative,
                _ when relative.StartsWith("FavoriteItems/", StringComparison.Ordinal) => "User" + relative,
                _ => relative
            };
            parameters.Add(("UserId", Connection.UserId));
            if (relative == "Views" || relative.StartsWith("Items/", StringComparison.Ordinal)
                && relative is not "Items/Resume" and not "Items/Latest")
                parameters.RemoveAll(pair => pair.Key.Equals("Fields", StringComparison.OrdinalIgnoreCase));
        }
        return EmbyUrl.Combine(ApiBase, path, [.. parameters]);
    }

    private void RequireEmby(string feature)
    {
        if (Connection.ServerKind != MediaServerKind.Emby) throw new NotSupportedException($"当前服务器不支持{feature}");
    }

    private Uri EmbyOnlyUrl(string path, params (string Key, string? Value)[] query)
    {
        RequireEmby("通知配置");
        return Url(path, query);
    }

    public Task<EmbyUser> GetCurrentUserAsync(CancellationToken cancellationToken) =>
        Backend is { } backend ? backend.Browse.GetCurrentUserAsync(cancellationToken)
        : http.GetJsonAsync<EmbyUser>(Url(Connection.IsJellyfin ? "Users/Me" : $"Users/{Connection.UserId}"), Context, cancellationToken);
}
