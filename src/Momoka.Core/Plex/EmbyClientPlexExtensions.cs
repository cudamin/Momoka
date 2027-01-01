using Momoka.Emby;
using Momoka.Media;

namespace Momoka.Plex;

/// <summary>
/// Plex 专属目录、列表与合集操作以扩展方式挂到已认证客户端上；Emby 命名空间不再引用 Plex 类型。
/// </summary>
public static class EmbyClientPlexExtensions
{
    extension(EmbyClient client)
    {
        public PlexClient Plex => PlexOf(client);

        /// <summary>
        /// The Plex view of the same connection. The client identifier is carried across so the server can
        /// attribute a stream to this device instead of inventing a new player per launch.
        /// </summary>
        public PlexConnection PlexConnection => ConnectionOf(client);
    }

    private static PlexClient PlexOf(EmbyClient client) => client.Connection.IsPlex
        ? client.Transport.PlexClient()
        : throw new NotSupportedException("当前连接不是 Plex");

    private static PlexConnection ConnectionOf(EmbyClient client) => client.Connection.IsPlex
        ? client.Connection.PlexConnection()
        : throw new NotSupportedException("当前连接不是 Plex");

    private static PlexMediaAdapter Media(EmbyClient client)
    {
        if (!client.Connection.IsPlex) throw new NotSupportedException("当前连接不是 Plex");
        // 专属目录入口与通用列表共用同一连接的目录缓存和刷新代次。
        return client.BackendSession as PlexMediaAdapter
            ?? throw new NotSupportedException("当前会话不支持 Plex 媒体库目录");
    }

    public static Task<PlexLibraryCatalog> GetPlexLibraryCatalogAsync(this EmbyClient client, string section, CancellationToken ct, bool refresh = false) =>
        Media(client).GetLibraryCatalogAsync(section, ct, refresh);

    public static Task<IReadOnlyList<PlexFilterOption>> GetPlexLibraryFilterOptionsAsync(this EmbyClient client, string section, string type, string field,
        PlexFilterSelection selection, CancellationToken ct) =>
        Media(client).GetLibraryFilterOptionsAsync(section, type, field, selection, ct);

    public static Task<IReadOnlyList<PlexFirstCharacter>> GetPlexLibraryFirstCharactersAsync(this EmbyClient client, string section,
        PlexFilterSelection selection, CancellationToken ct) =>
        Media(client).GetLibraryFirstCharactersAsync(section, selection, ct);

    /// <summary>Plex 已看写入确认后的独立补读；认证重试只重读，不重新提交已确认操作。</summary>
    public static Task<EmbyUserData?> GetPlexUserDataAsync(this EmbyClient client, string itemId, CancellationToken cancellationToken) =>
        client.Connection.IsPlex && client.BackendSession is { } session ? session.Detail.GetUserDataAsync(itemId, cancellationToken)
            : throw new NotSupportedException("当前服务器不是 Plex");

    public static Task<PlexListCapabilities> GetPlexListCapabilitiesAsync(this EmbyClient client, CancellationToken cancellationToken) =>
        PlexOf(client).GetListCapabilitiesAsync(ConnectionOf(client), cancellationToken);

    public static Task<PlexMenuCapabilities> GetPlexMenuCapabilitiesAsync(this EmbyClient client, CancellationToken cancellationToken) =>
        PlexOf(client).GetMenuCapabilitiesAsync(ConnectionOf(client), cancellationToken);

    public static Task RefreshPlexMetadataAsync(this EmbyClient client, string itemId, CancellationToken cancellationToken,
        Action? confirmed = null, Action? beforeWrite = null) =>
        PlexOf(client).RefreshMetadataAsync(ConnectionOf(client), itemId, cancellationToken, confirmed, beforeWrite);

    public static Task ScanPlexLibraryAsync(this EmbyClient client, string sectionId, CancellationToken cancellationToken,
        Action? confirmed = null, Action? beforeWrite = null) =>
        PlexOf(client).ScanLibraryAsync(ConnectionOf(client), sectionId, cancellationToken, confirmed, beforeWrite);

    public static Task<PlexMediaInfo> GetPlexMediaInfoAsync(this EmbyClient client, string itemId,
        CancellationToken cancellationToken) =>
        PlexOf(client).GetMediaInfoAsync(ConnectionOf(client), itemId, cancellationToken);

    public static Task<IReadOnlyList<EmbyItem>> CollectPlexPlayQueueAsync(this EmbyClient client, EmbyItem container,
        CancellationToken cancellationToken) =>
        PlexPlayQueue.CollectAsync(PlexOf(client), ConnectionOf(client), container, cancellationToken);

    public static Task<PlexContainerPage> GetPlexVideoPlaylistsAsync(this EmbyClient client, int start, int limit, CancellationToken cancellationToken) =>
        PlexOf(client).GetVideoPlaylistsAsync(ConnectionOf(client), start, limit, cancellationToken);

    public static Task<PlexContainerPage> GetPlexCollectionsAsync(this EmbyClient client, string sectionId, string itemType, int start, int limit,
        CancellationToken cancellationToken) =>
        PlexOf(client).GetCollectionsAsync(ConnectionOf(client), sectionId, itemType, start, limit, cancellationToken);

    public static Task<PlexContainer> GetPlexContainerAsync(this EmbyClient client, PlexContainerKind kind, string id, CancellationToken cancellationToken) =>
        PlexOf(client).GetContainerAsync(ConnectionOf(client), kind, id, cancellationToken);

    public static Task<PlexContainerMembers> GetPlexContainerMembersAsync(this EmbyClient client, PlexContainer container, int start, int limit,
        CancellationToken cancellationToken) =>
        PlexOf(client).GetContainerMembersAsync(ConnectionOf(client), container, start, limit, cancellationToken);

    public static Task<PlexContainerCreationResult> CreatePlexContainerAsync(this EmbyClient client, PlexContainerKind kind, string name, string? sectionId,
        string? itemType, IReadOnlyList<string> ids, CancellationToken cancellationToken, Action? confirmed = null,
        Action? beforeWrite = null) => PlexOf(client).CreateContainerAsync(ConnectionOf(client), kind, name, sectionId, itemType, ids,
            cancellationToken, confirmed, beforeWrite);

    public static Task AddToPlexContainerAsync(this EmbyClient client, PlexContainer container, IReadOnlyList<string> ids, CancellationToken cancellationToken,
        Action? confirmed = null, Action? beforeWrite = null) =>
        PlexOf(client).AddToContainerAsync(ConnectionOf(client), container, ids, cancellationToken, confirmed, beforeWrite);

    public static Task RemoveFromPlexContainerAsync(this EmbyClient client, PlexContainer container, string entryId, CancellationToken cancellationToken,
        Action? confirmed = null, Action? beforeWrite = null) =>
        PlexOf(client).RemoveFromContainerAsync(ConnectionOf(client), container, entryId, cancellationToken, confirmed, beforeWrite);

    public static Task MovePlexContainerMemberAsync(this EmbyClient client, PlexContainer container, string entryId, string? afterEntryId,
        CancellationToken cancellationToken, Action? confirmed = null, Action? beforeWrite = null) =>
        PlexOf(client).MoveContainerMemberAsync(ConnectionOf(client), container, entryId, afterEntryId, cancellationToken, confirmed, beforeWrite);
}
