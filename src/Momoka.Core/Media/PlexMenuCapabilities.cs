namespace Momoka.Media;

/// <summary>
/// Plex 封面与媒体卡片「更多」菜单的能力快照，全部来自当前账号可读的 library provider
/// （<c>/media/providers</c>）与账号匿名状态；未知 <c>requires</c> 一律保持不可用。
/// </summary>
public sealed record PlexMenuCapabilities(
    bool LibraryProvider,
    bool Stream,
    bool PlayQueue,
    bool Playlist,
    bool Collection,
    bool Manage,
    bool Scrobble,
    bool Unscrobble,
    string? VerificationError = null)
{
    public static PlexMenuCapabilities None { get; } = new(false, false, false, false, false, false, false, false);

    public bool CanPlayAll => LibraryProvider && Stream;

    public bool CanShuffle => CanPlayAll && PlayQueue;

    public bool CanAddToPlaylist => Playlist;

    public bool CanAddToCollection => Collection && Manage;

    public bool CanManageCollections => Collection && Manage;

    public bool CanRefreshMetadata => Manage;

    public bool CanScanLibrary => Manage;

    public bool CanMarkPlayed => LibraryProvider && Scrobble;

    public bool CanMarkUnplayed => LibraryProvider && Unscrobble;
}
