namespace Momoka.Emby;

/// <summary>
/// Jellyfin 官方网页端（10.10.x / 12.x）<c>itemContextMenu.js</c> 与 <c>itemHelper.js</c> 的条目级判据。
/// <para>
/// 全部收在这里：Jellyfin 专属规则只被 <see cref="ItemMenu"/>、<see cref="ItemBatch"/> 与外壳的 Jellyfin
/// 命令执行路径读取，Emby／飞牛／Plex 的分支不调用它们，避免把 Jellyfin 的网页端细节渗到别的后端。
/// 权限位判断（`IsAdministrator` 等）统一沿用 Momoka 的约定：只有服务器明确答 false 才收起入口，null 表示
/// 还没问到，照旧显示、由服务器最终拒绝。
/// </para>
/// </summary>
public static class JellyfinMenuRules
{
    private static readonly HashSet<string> FolderTypes = new(StringComparer.Ordinal)
    {
        EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.BoxSet, EmbyItemType.Folder,
        EmbyItemType.CollectionFolder, EmbyItemType.Playlist
    };

    private static readonly HashSet<string> MetadataEditExcluded = new(StringComparer.Ordinal)
    {
        "UserRootFolder", "UserView", "Program", "Timer", "SeriesTimer"
    };

    /// <summary>网页端 <c>isLocalItem</c>：本地条目（id 以 <c>local</c> 开头）不参与网页端的编辑/识别/下载路径。</summary>
    public static bool IsLocal(EmbyItem item) =>
        item.Id.StartsWith("local", StringComparison.Ordinal);

    /// <summary>网页端的 <c>item.IsFolder</c>：Momoka 的列表 DTO 不带布尔值，按类型补全。</summary>
    public static bool IsFolderLike(EmbyItem item) =>
        item.IsFolder || FolderTypes.Contains(item.Type);

    private static bool IsUnfinishedRecording(EmbyItem item) =>
        item.Type == "Recording" && !string.Equals(item.Status, "Completed", StringComparison.Ordinal);

    /// <summary>
    /// <c>playbackManager.canPlay(item) &amp;&amp; item.MediaType !== 'Photo'</c>：剧、季、合集在网页端恒可播放，
    /// 其余条目要求是单个文件；音乐与播放列表不在本客户端视频卡片范围内。
    /// </summary>
    public static bool CanPlay(EmbyItem item) => item.MediaType != "Photo"
        && (item.IsPlayable || item.Type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.BoxSet);

    /// <summary>
    /// <c>playallfromhere</c>：卡片菜单调用处 <c>playAllFromHere = Type === 'Season' || !IsFolder</c>，
    /// 且要求 <see cref="CanPlay"/> 成立、不是直播节目/频道。
    /// </summary>
    public static bool CanPlayAllFromHere(EmbyItem item) =>
        CanPlay(item) && item.Type is not ("Program" or "TvChannel")
        && (item.Type == EmbyItemType.Season || !IsFolderLike(item));

    /// <summary><c>shuffle</c>：容器且不是直播库（音乐人与音乐类型不在视频卡片范围）。</summary>
    public static bool CanShuffle(EmbyItem item) =>
        IsFolderLike(item) && item.CollectionType != "livetv";

    /// <summary>
    /// <c>supportsAddingToCollection(item)</c>：排除未完成录制、带 <c>CollectionType</c> 的条目
    /// （媒体库本身）、<c>Photo</c>、本地条目与网页端点名的那组类型；人物沿用 Momoka 既有边界（不加入合集）。
    /// </summary>
    public static bool SupportsAddingToCollection(EmbyItem item)
    {
        if (IsUnfinishedRecording(item) || IsLocal(item)) return false;
        if (!string.IsNullOrEmpty(item.CollectionType) || item.MediaType == "Photo") return false;
        if (item.Type is EmbyItemType.Person or EmbyItemType.Audio or EmbyItemType.Genre or EmbyItemType.Studio
            or EmbyItemType.CollectionFolder or "Genre" or "MusicGenre" or "UserView" or "Program" or "Timer" or "SeriesTimer")
            return false;
        return true;
    }

    /// <summary>
    /// <c>supportsAddingToPlaylist(item)</c>：排除直播节目/频道/计时器、<c>Photo</c>、未完成录制、本地条目与
    /// 直播库；要求有 <c>MediaType</c>、是文件夹容器或音乐类型。Momoka 对媒体库本身仍只放视频库（音乐库归音乐页）。
    /// </summary>
    public static bool SupportsAddingToPlaylist(EmbyItem item)
    {
        if (item.IsDisplayOnly || string.IsNullOrWhiteSpace(item.Id) || IsLocal(item)) return false;
        if (item.MediaType == "Photo" || IsUnfinishedRecording(item)) return false;
        if (item.Type is "Program" or "TvChannel" or "Timer" or "SeriesTimer") return false;
        if (item.CollectionType == "livetv") return false;
        if (item.Type == EmbyItemType.CollectionFolder)
            return item.CollectionType is null or "" or "movies" or "tvshows" or "homevideos" or "mixed";
        return !string.IsNullOrEmpty(item.MediaType) || item.IsPlayable || IsFolderLike(item)
            || item.Type is EmbyItemType.Genre or EmbyItemType.MusicArtist or "MusicGenre";
    }

    /// <summary><c>canEdit(user, item)</c> 的条目级部分：排除用户根/视图、直播节目与计时器、未完成录制、本地条目。</summary>
    public static bool CanEdit(EmbyItem item) =>
        !MetadataEditExcluded.Contains(item.Type) && !IsUnfinishedRecording(item) && !IsLocal(item);

    public static bool CanEdit(EmbyItem item, ItemMenuPermissions permissions) =>
        permissions.IsAdministrator != false && CanEdit(item);

    /// <summary>
    /// <c>canEditImages</c>：照片不行，<c>UserView</c> 看管理员，未完成录制不行，计时器不行，且要求
    /// <see cref="CanEdit(EmbyItem, ItemMenuPermissions)"/> 与非本地。
    /// </summary>
    public static bool CanEditImages(EmbyItem item, ItemMenuPermissions permissions)
    {
        if (item.MediaType == "Photo" || IsUnfinishedRecording(item)) return false;
        if (item.Type == "UserView") return permissions.IsAdministrator != false;
        if (item.Type is "Timer" or "SeriesTimer") return false;
        return CanEdit(item, permissions);
    }

    /// <summary><c>canEditImages</c> 的条目级部分（管理员位另判）。</summary>
    public static bool CanEditImages(EmbyItem item) =>
        item.MediaType != "Photo" && !IsUnfinishedRecording(item)
        && item.Type is not ("UserView" or "Timer" or "SeriesTimer") && CanEdit(item);

    /// <summary>
    /// <c>canEditSubtitles</c> 的权限部分：<c>EnableSubtitleManagement || IsAdministrator</c>。
    /// <c>CanUploadSubtitles</c> 映射自 <c>EnableSubtitleManagement</c>；只有两位都明确答 false 才收起。
    /// </summary>
    public static bool CanEditSubtitles(ItemMenuPermissions permissions) =>
        permissions.CanUploadSubtitles != false || permissions.IsAdministrator != false;

    /// <summary>
    /// <c>canEditSubtitles</c> 的条目部分：要求 <c>MediaType === 'Video'</c>，排除未完成录制、直播/节目/计时器/
    /// 用户视图、本地条目与 <c>LocationType === 'Virtual'</c>。
    /// </summary>
    public static bool CanEditSubtitlesItem(EmbyItem item) =>
        item.MediaType == "Video" && !IsUnfinishedRecording(item) && !IsLocal(item)
        && item.Type is not ("TvChannel" or "Program" or "Timer" or "SeriesTimer" or "UserRootFolder" or "UserView")
        && item.LocationType != "Virtual";

    public static bool CanEditSubtitles(EmbyItem item, ItemMenuPermissions permissions) =>
        CanEditSubtitles(permissions) && CanEditSubtitlesItem(item);

    /// <summary><c>canIdentify</c> 的条目部分（类型范围由 <see cref="ItemIdentify.Supports(EmbyItem, bool)"/> 管）。</summary>
    public static bool CanIdentify(EmbyItem item) => !IsLocal(item);

    /// <summary>
    /// <c>canRefreshMetadata</c> 的条目部分：排除直播库、计时器、节目/频道、未完成录制与本地条目；
    /// 管理员位另判。jellyfin-web 只排除 <c>CollectionType === livetv</c>，合集库（<c>boxsets</c>）仍可刷新。
    /// </summary>
    public static bool CanRefresh(EmbyItem item) =>
        item.CollectionType != "livetv" && !IsUnfinishedRecording(item) && !IsLocal(item)
        && item.Type is not ("Timer" or "SeriesTimer" or "Program" or "TvChannel");

    /// <summary>
    /// <c>moremediainfo</c>：网页端看 <c>item.MediaSources</c>；Momoka 的卡片来自列表接口不带媒体源，
    /// 按条目是否可播显示，弹窗内再按 id 重拉完整条目（见外壳 <c>ItemCommands.Jellyfin.cs</c>）。
    /// </summary>
    public static bool SupportsMediaInfo(EmbyItem item) => item.IsPlayable || item.MediaSources.Count > 0;

    /// <summary>
    /// <c>downloadall</c> 的类型集：10.10.7 只有剧和季；12.x 起增加合集（音乐专辑不在视频卡片范围）。
    /// </summary>
    public static bool SupportsDownloadAll(EmbyItem item, bool uses12) =>
        item.Type is EmbyItemType.Series or EmbyItemType.Season
        || uses12 && item.Type == EmbyItemType.BoxSet;
}
