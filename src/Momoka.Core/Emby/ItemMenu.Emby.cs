namespace Momoka.Emby;

/// <summary>
/// Emby 分支的「更多」菜单装配与判据 —— 对照 Emby Web 26.0.60 的 <c>itemContextMenu</c> 及各 <c>can*</c>
/// 判定（见 <c>docs/Emby封面菜单.md</c>）。单独一份 partial，Jellyfin / 飞牛 / Plex 的分支一行不动。
/// <para>
/// 判据里服务器没答的字段一律「未知照旧显示」（下载/删除/编辑/续播位为 null 时退回 Momoka 既有的账号策略与
/// 管理员判断），只有服务器明确答 false 或条目类型被网页端排除时才收起；这一点和网页端「缺字段即隐藏」不同，
/// 是 Momoka 刻意保留的取舍，矩阵 §3 有记录。
/// </para>
/// </summary>
public static partial class ItemMenu
{
    private static IReadOnlyList<ItemMenuEntry> EmbyFor(
        EmbyItem item,
        IReadOnlyList<ItemMenuEntry> moviePilot,
        ItemMenuPermissions permissions,
        CollectionMembership? collectionMembership,
        bool self,
        bool listContext,
        bool canQueue,
        string? serverVersion,
        bool canSelect)
    {
        var version = ParseVersion(serverVersion) ?? ServerVersionOf(item);

        return Join(
            EmbyOpening(item, self, listContext, canQueue),
            EmbyMissing(item, version),
            EmbyUserState(item),
            Selection(canSelect),
            EmbyOrganising(item, permissions, collectionMembership, version),
            moviePilot,
            EmbyMetadata(item, permissions, version),
            EmbyNavigation(item),
            EmbyDestructive(item, permissions));
    }

    /// <summary>
    /// 播放组：播放/打开、详细信息、从头播放、从这里播放、队列两行、随机播放。
    /// 顺序照网页端播放组排；媒体库卡片仍是「播放 / 随机播放 / 打开」三条。
    /// </summary>
    private static List<ItemMenuEntry> EmbyOpening(EmbyItem item, bool self, bool listContext, bool canQueue)
    {
        if (self) return [];

        var rows = new List<ItemMenuEntry>(8);
        if (item.Type == EmbyItemType.CollectionFolder)
        {
            if (IsVideoLibrary(item))
            {
                rows.Add(new(ItemCommand.Play, "播放"));
                rows.Add(new(ItemCommand.Shuffle, "随机播放"));
            }
            rows.Add(new(ItemCommand.Open, "打开"));
            return rows;
        }

        if (item.IsPlayable)
        {
            rows.Add(new(ItemCommand.Play, item.HasResumePosition ? "继续播放" : "立即播放"));
            rows.Add(new(ItemCommand.Details, "详细信息"));
        }
        else
        {
            rows.Add(new(ItemCommand.Open, "打开"));
        }

        // playfrombeginning：单条目，Series 恒有，其余类型有续播进度才有。
        if (CanPlayFromBeginning(item))
            rows.Add(new(ItemCommand.PlayFromBeginning, "从头播放"));

        // 桌面卡片从当前列表或货架取后续项；详情主条目不传列表。
        if (listContext && CanPlayAllFromHere(item))
            rows.Add(new(ItemCommand.PlayAllFromHere, "从这里播放"));

        // queuenext / queue：当前有播放器且条目本身是一个可播文件（容器条目 MediaType 为空，网页端不显示）。
        if (canQueue && item.IsPlayable)
        {
            rows.Add(new(ItemCommand.PlayNext, "下一项播放"));
            rows.Add(new(ItemCommand.AppendToQueue, "追加到队尾"));
        }

        // shuffle：(IsFolder || MusicArtist/MusicGenre) 且非直播库且 canPlay；本客户端的视频范围只收
        // 剧/季/合集/文件夹这几类容器（音乐由音乐页处理）。
        if (EmbyCanShuffle(item))
            rows.Add(new(ItemCommand.Shuffle, "随机播放"));

        return rows;
    }

    /// <summary>查看遗漏集（剧/季）与查看遗漏项（合集）—— 两张表、两条协议，分开判版本。</summary>
    private static List<ItemMenuEntry> EmbyMissing(EmbyItem item, Version? version)
    {
        if (item.Type is EmbyItemType.Series or EmbyItemType.Season && EmbyMissingEpisodesSupported(item, version))
            return [new(ItemCommand.ViewMissingEpisodes, "查看遗漏集")];

        if (item.Type == EmbyItemType.BoxSet && ServerAtLeast(version, 4, 10, 0, 24))
            return [new(ItemCommand.ViewMissingItems, "查看遗漏项")];

        return [];
    }

    /// <summary>
    /// 账号跟条目的关系。对照网页端 canMarkPlayed / canRate：
    /// <list type="bullet">
    /// <item>合集（BoxSet）的 <c>MediaType</c> 为空、也没有续播位，网页端不摆已看 —— 这里也收起；</item>
    /// <item>季与文件夹不在 canRate 的名单里（canRate 排除 Season/Folder），收藏收起；</item>
    /// <item>保留既有用户令：看过的条目仍同时给「标记为已观看」与「标记为未观看」两行。</item>
    /// </list>
    /// </summary>
    private static List<ItemMenuEntry> EmbyUserState(EmbyItem item)
    {
        var rows = new List<ItemMenuEntry>(4);

        if (item.Type == EmbyItemType.Person)
        {
            rows.Add(item.UserData?.IsFavorite == true
                ? new(ItemCommand.Unfavorite, "取消收藏")
                : new(ItemCommand.Favorite, "添加到收藏"));
            return rows;
        }

        if (item.Type == EmbyItemType.CollectionFolder)
        {
            if (IsVideoLibrary(item))
            {
                var libraryPlayed = item.UserData?.Played == true;
                rows.Add(new(libraryPlayed ? ItemCommand.MarkUnplayed : ItemCommand.MarkPlayed,
                    libraryPlayed ? "标记为未观看" : "标记为已观看"));
            }
            return rows;
        }

        if (!item.TracksUserState) return rows;

        var played = item.UserData?.Played == true;
        if (EmbyCanMarkPlayed(item))
        {
            if (!played) rows.Add(new(ItemCommand.MarkPlayed, "标记为已观看"));
            if (played || item.HasResumePosition)
                rows.Add(new(ItemCommand.MarkUnplayed, "标记为未观看"));
        }

        if (EmbyCanFavorite(item))
            rows.Add(item.UserData?.IsFavorite == true
                ? new(ItemCommand.Unfavorite, "取消收藏")
                : new(ItemCommand.Favorite, "添加到收藏"));

        if (item.HasResumePosition)
            rows.Add(new(ItemCommand.HideFromResume, "从继续观看移除"));

        return rows;
    }

    /// <summary>合集、服务器播放列表、下载。合集（BoxSet）在服务器 &lt; 4.11.0.25 上不摆「添加到合集…」。</summary>
    private static List<ItemMenuEntry> EmbyOrganising(EmbyItem item, ItemMenuPermissions permissions,
        CollectionMembership? membership, Version? version)
    {
        var rows = new List<ItemMenuEntry>(4);
        if (membership?.Matches(item) == true && ItemCollections.CanManage(MediaServerKind.Emby, permissions, item))
            rows.Add(new(ItemCommand.RemoveFromCollection, "从合集中移除"));
        if (IsCatalogue(item) && ItemCollections.CanManage(MediaServerKind.Emby, permissions, item)
            && (item.Type != EmbyItemType.BoxSet || ServerAtLeast(version, 4, 11, 0, 25)))
            rows.Add(new(ItemCommand.AddToCollection, "添加到合集…"));
        if (CanAddToPlaylist(item, jellyfin: false))
            rows.Add(new(ItemCommand.AddToPlaylist, "加入播放列表…"));
        if ((IsFile(item) || IsEpisodeSet(item)) && CanDownload(permissions) && EmbyCanDownload(item))
            rows.Add(new(ItemCommand.Download, "下载到设备"));

        if (Allows(ItemCommand.Convert, permissions, MediaServerKind.Emby, item))
            rows.Add(new(ItemCommand.Convert, "转换…"));

        return rows;
    }

    private static bool EmbyCanConvert(EmbyItem item) => !string.IsNullOrWhiteSpace(item.Id)
        && item.MediaType is not ("Book" or "Photo" or "Game" or "Audio")
        && item.CollectionType is not ("livetv" or "playlists" or "boxsets")
        && (item.IsFolder || !string.Equals(item.LocationType, "Virtual", StringComparison.OrdinalIgnoreCase))
        && (IsVideoLibrary(item) || item.Type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season
            or EmbyItemType.Episode or EmbyItemType.Video);

    /// <summary>
    /// 元数据与文件这一叠：编辑元数据、修改封面图、搜索字幕、识别/移除识别、刷新元数据、扫描媒体库文件、
    /// 媒体信息。
    /// <para>
    /// 对齐网页端的几处收紧：CollectionFolder 不摆「编辑元数据」（canEditInternal 排除它，只留「修改封面图…」）；
    /// 编辑/封面/字幕都先看条目的 <c>CanEditItems</c>（明确值优先，代次过期退回管理员判断）；字幕排除预告片、
    /// 虚拟位置与非视频/音频条目；扫库只在文件夹类条目上摆单条「扫描媒体库文件」，电影/单集/合集没有扫描行，
    /// 整机「重新扫描媒体库」不再出现在 Emby 菜单。
    /// </para>
    /// </summary>
    private static List<ItemMenuEntry> EmbyMetadata(EmbyItem item, ItemMenuPermissions permissions, Version? version)
    {
        var rows = new List<ItemMenuEntry>(8);
        var person = item.Type == EmbyItemType.Person;
        var library = item.Type == EmbyItemType.CollectionFolder;

        if (!library && EmbyCanEditMetadata(item, permissions))
            rows.Add(new(ItemCommand.EditMetadata, "编辑元数据…"));

        if (IsCatalogue(item) || person || library)
        {
            if (EmbyCanEditImage(item, permissions))
                rows.Add(new(ItemCommand.ChangeCover, person ? "修改照片…" : "修改封面图…"));
            if (IsFile(item) && EmbyCanManageSubtitles(item, permissions))
                rows.Add(new(ItemCommand.Subtitles, "搜索字幕…"));
            if (ItemIdentify.Supports(item) && IsAdministrator(permissions))
            {
                rows.Add(new(ItemCommand.Identify, "识别"));
                if (ItemIdentify.SupportsRemoval(item, jellyfin: false) && ServerAtLeast(version, 4, 8, 0, 30))
                    rows.Add(new(ItemCommand.ResetMetadata, "移除识别…"));
            }
            if (IsAdministrator(permissions) && (!library || CanRefreshLibrary(item)))
                rows.Add(new(ItemCommand.RefreshMetadata, "刷新元数据"));
        }

        if (item.Type != EmbyItemType.Person && IsAdministrator(permissions) && EmbyCanScan(item))
            rows.Add(new(ItemCommand.ScanLibraryFiles, "扫描媒体库文件"));

        if (IsFile(item) && EmbyCanShowMediaInfo(item))
            rows.Add(new(ItemCommand.MediaInfo, "媒体信息"));

        return rows;
    }

    /// <summary>
    /// 导航：单集可以回到所属剧集（网页端 Episode 或 Season 都有），单集还能转到所属季。
    /// </summary>
    private static List<ItemMenuEntry> EmbyNavigation(EmbyItem item)
    {
        var rows = new List<ItemMenuEntry>(2);
        if (item.Type is EmbyItemType.Episode or EmbyItemType.Season && item.SeriesId is { Length: > 0 })
            rows.Add(new(ItemCommand.OpenSeries, "打开所属剧集"));
        if (item.Type == EmbyItemType.Episode && item.SeasonId is { Length: > 0 })
            rows.Add(new(ItemCommand.OpenSeason, "打开所属季"));
        return rows;
    }

    /// <summary>删除单独一段收尾；Emby 分支同时看条目逐项删除位（<c>item.CanDelete</c>）。</summary>
    private static List<ItemMenuEntry> EmbyDestructive(EmbyItem item, ItemMenuPermissions permissions) =>
        IsCatalogue(item) && EmbyCanDelete(item, permissions)
            ? [new(ItemCommand.Delete, "删除")]
            : [];

    // ---- 判据 ----------------------------------------------------------------

    private static Version? ParseVersion(string? text) =>
        Version.TryParse(text?.Split('-')[0], out var version) ? version : null;

    /// <summary>条目所属来源答过的服务器版本；没绑来源就是未知。</summary>
    private static Version? ServerVersionOf(EmbyItem? item) => ParseVersion(item?.Source?.Connection.ServerVersion);

    /// <summary>版本未知（还没探测/旧测试桩）时放行：认错版本的代价是点下去 404，误藏则是功能凭空消失。</summary>
    private static bool ServerAtLeast(Version? version, int major, int minor, int build, int revision) =>
        version is null || version >= new Version(major, minor, build, revision);

    /// <summary>Emby <c>canEditInternal</c>：条目明确答过 CanEditItems 时以它为准；未答或代次过期退回管理员。</summary>
    private static bool EmbyCanEditItem(EmbyItem item, ItemMenuPermissions permissions) =>
        EmbyItemEditGrant(item) ?? IsAdministrator(permissions);

    private static bool? EmbyItemEditGrant(EmbyItem item)
    {
        if (item.CanEditItems is not { } allowed) return null;
        if (!allowed) return false;
        return item.Source is { } source && item.PermissionReadRevision != source.PermissionRevision ? null : true;
    }

    private static bool EmbyCanEditMetadata(EmbyItem item, ItemMenuPermissions permissions) =>
        item.Type != EmbyItemType.CollectionFolder && EmbyCanEditItem(item, permissions);

    /// <summary>Emby <c>canEditImages</c>：照片排除；媒体库/类型/播出平台要求管理员；其余走 canEditInternal。</summary>
    private static bool EmbyCanEditImage(EmbyItem item, ItemMenuPermissions permissions)
    {
        if (string.Equals(item.MediaType, "Photo", StringComparison.OrdinalIgnoreCase)) return false;
        if (item.Type is EmbyItemType.CollectionFolder or EmbyItemType.Genre or EmbyItemType.Studio)
            return permissions.IsAdministrator != false;
        return EmbyCanEditItem(item, permissions);
    }

    /// <summary>
    /// Emby <c>canEditSubtitles</c>：须是视频（排除预告片、虚拟位置）或音频；账号字幕策略为 true 时只核对条目
    /// 的 CanEditItems，策略位未知时再要求管理员，明确 false 时收起。
    /// </summary>
    private static bool EmbyCanManageSubtitles(EmbyItem item, ItemMenuPermissions permissions)
    {
        if (item.Type is EmbyItemType.Trailer or EmbyItemType.Playlist or EmbyItemType.BoxSet) return false;
        if (string.Equals(item.LocationType, "Virtual", StringComparison.OrdinalIgnoreCase)) return false;
        var eligible = item.MediaType is null
            ? item.IsPlayable
            : string.Equals(item.MediaType, "Video", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase);
        if (!eligible) return false;

        if (permissions.CanManageSubtitles == false) return false;
        if (permissions.CanManageSubtitles == true) return EmbyItemEditGrant(item) != false;
        return EmbyItemEditGrant(item) ?? IsAdministrator(permissions);
    }

    /// <summary>Emby <c>canDelete</c>：条目明确答 true 放行、答 false 收起；未答退回账号删除策略。</summary>
    private static bool EmbyCanDelete(EmbyItem item, ItemMenuPermissions permissions)
    {
        if (item.CanDelete == false) return false;
        if (item.CanDelete == true)
            return item.Source is not { } source || item.PermissionReadRevision == source.PermissionRevision
                || permissions.CanDeleteContent != false;
        return permissions.CanDeleteContent != false;
    }

    /// <summary>电影/单集等单文件条目看条目下载位；剧/季按账号策略（服务器给它们回 false，既有决定）。</summary>
    private static bool EmbyCanDownload(EmbyItem item) =>
        item.Type is EmbyItemType.Series or EmbyItemType.Season || item.CanDownload != false;

    /// <summary>Emby <c>canRate</c> 排除季与文件夹（其余条目照旧显示，UserData 缺失时也不误藏）。</summary>
    private static bool EmbyCanFavorite(EmbyItem item) =>
        item.TracksUserState && item.Type is not (EmbyItemType.Season or EmbyItemType.Folder);

    /// <summary>
    /// Emby <c>canMarkPlayed</c>：续播位为真、剧/季/文件夹、视频库卡为真；合集（BoxSet）与字段明确非视频的
    /// 条目为假。条目没带 MediaType（旧服务器/测试桩）时照旧按 TracksUserState 显示。
    /// </summary>
    private static bool EmbyCanMarkPlayed(EmbyItem item)
    {
        if (item.Type == EmbyItemType.CollectionFolder) return IsVideoLibrary(item);
        if (item.SupportsResume == true) return true;
        if (item.Type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Folder) return true;
        if (item.Type == EmbyItemType.BoxSet) return false;
        if (item.MediaType is { Length: > 0 } mediaType)
            return mediaType is "Video" or "Game" or "Book";
        return item.TracksUserState;
    }

    /// <summary>Emby <c>canScanLibraryFiles</c>：非排除类型、管理员且条目是文件夹（剧/季/文件夹/媒体库卡）。</summary>
    private static bool EmbyCanScan(EmbyItem item)
    {
        if (item.Type is EmbyItemType.Playlist or EmbyItemType.Genre or EmbyItemType.Studio or EmbyItemType.Person
            or EmbyItemType.BoxSet or EmbyItemType.MusicArtist)
            return false;
        if (item.Type == EmbyItemType.CollectionFolder) return CanRefreshLibrary(item);
        if (!item.IsFolder && item.Type is not (EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Folder))
            return false;
        return CanRefreshLibrary(item);
    }

    /// <summary>Emby <c>playfrombeginning</c>：单条目；Series 恒有，其余有续播进度才有。</summary>
    private static bool CanPlayFromBeginning(EmbyItem item) =>
        item.Type == EmbyItemType.Series || (item.UserData?.PlaybackPositionTicks ?? 0) > 0;

    /// <summary>Emby <c>playallfromhere</c> 的类型排除项。</summary>
    private static bool CanPlayAllFromHere(EmbyItem item) =>
        item.Type is not ("Program" or "Recording" or "TvChannel" or "Chapter");

    /// <summary>Emby <c>shuffle</c>：文件夹类容器且不在直播库；本客户端只对视频库/容器摆这一条。</summary>
    private static bool EmbyCanShuffle(EmbyItem item)
    {
        if (item.Type == EmbyItemType.CollectionFolder) return IsVideoLibrary(item);
        var container = item.IsFolder || item.Type is EmbyItemType.Series or EmbyItemType.Season
            or EmbyItemType.BoxSet or EmbyItemType.Folder;
        return container && item.CollectionType != "livetv";
    }

    /// <summary>查看遗漏集的版本门：Series ≥ 4.8.0.59、Season ≥ 4.8.0.60。</summary>
    private static bool EmbyMissingEpisodesSupported(EmbyItem item, Version? version) => item.Type switch
    {
        EmbyItemType.Series => ServerAtLeast(version, 4, 8, 0, 59),
        EmbyItemType.Season => ServerAtLeast(version, 4, 8, 0, 60),
        _ => false
    };

    private static bool EmbyMissingEpisodesSupported(EmbyItem item) =>
        EmbyMissingEpisodesSupported(item, ServerVersionOf(item));

    /// <summary>媒体信息弹窗只对单文件条目（电影/单集/视频等）摆 —— 容器条目没有自己的媒体源。</summary>
    private static bool EmbyCanShowMediaInfo(EmbyItem item) => item.IsPlayable;
}
