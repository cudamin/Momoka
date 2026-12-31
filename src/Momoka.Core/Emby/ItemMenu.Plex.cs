using Momoka.Media;

namespace Momoka.Emby;

/// <summary>
/// Plex 封面与媒体卡片「更多」菜单的专属装配。Plex 的入口由当前账号可读的 library provider
/// 特性位（playlist / collection / manage / playqueue / protocols.stream / scrobble）决定，
/// 与 Emby / Jellyfin / 飞牛分支相互独立；能力快照未知（null）时退回旧基线，不凭空放开新入口。
/// </summary>
public static partial class ItemMenu
{
    private static IReadOnlyList<ItemMenuEntry> PlexMenu(EmbyItem item, IReadOnlyList<ItemMenuEntry> moviePilot,
        PlexMenuCapabilities? plexMenu, bool self, bool canSelect)
    {
        if (plexMenu is null)
            return Join(Selection(canSelect), Opening(item, false, self, libraryPlayback: false, shuffle: false),
                self ? [] : PlexUserState(item, null), moviePilot, Navigation(item));

        // Plex Web 海报的 Add to 接在播放操作后面。观看、刷新和信息共用下一组。
        var actions = PlexOpening(item, plexMenu, self);
        actions.AddRange(PlexOrganising(item, plexMenu));
        var info = self ? new List<ItemMenuEntry>() : PlexUserState(item, plexMenu);
        info.AddRange(PlexMetadata(item, plexMenu));
        return Join(Selection(canSelect), actions, info, moviePilot, Navigation(item));
    }

    private static List<ItemMenuEntry> PlexOpening(EmbyItem item, PlexMenuCapabilities plexMenu, bool self)
    {
        if (self) return [];

        // Plex Web 的媒体库分区卡片没有播放全部、随机播放和已看切换；管理入口（扫描媒体库文件）另行排在信息组。
        if (item.Type == EmbyItemType.CollectionFolder) return [new(ItemCommand.Open, "打开")];

        if (IsPlexContainer(item))
        {
            var playable = CanExpandPlexContainer(item);
            var rows = new List<ItemMenuEntry>(3);
            if (playable && plexMenu.CanPlayAll) rows.Add(new(ItemCommand.Play, "全部播放"));
            if (playable && plexMenu.CanShuffle) rows.Add(new(ItemCommand.Shuffle, "随机播放"));
            rows.Add(new(ItemCommand.Open, "打开"));
            return rows;
        }

        if (item.IsPlayable)
        {
            // 详情页是应用内导航，不依赖服务器特性位；播放与元数据入口才随能力收起。
            var rows = new List<ItemMenuEntry>(2);
            if (plexMenu.CanPlayAll)
                rows.Add(new(ItemCommand.Play, item.HasResumePosition ? "继续播放" : "立即播放"));
            rows.Add(new(ItemCommand.Details, "详细信息"));
            return rows;
        }

        return [new(ItemCommand.Open, "打开")];
    }

    private static List<ItemMenuEntry> PlexUserState(EmbyItem item, PlexMenuCapabilities? plexMenu)
    {
        var rows = new List<ItemMenuEntry>(4);
        if (plexMenu?.CanMarkPlayed != false && PlexCanMarkPlayed(item))
            rows.Add(new(ItemCommand.MarkPlayed, "标记为已观看"));
        if (plexMenu?.CanMarkUnplayed != false && PlexCanMarkUnplayed(item))
            rows.Add(new(ItemCommand.MarkUnplayed, "标记为未观看"));
        return rows;
    }

    private static List<ItemMenuEntry> PlexOrganising(EmbyItem item, PlexMenuCapabilities plexMenu)
    {
        var rows = new List<ItemMenuEntry>(2);
        if (plexMenu.CanAddToPlaylist && PlexCanAddToPlaylist(item))
            rows.Add(new(ItemCommand.AddToPlaylist, "加入播放列表…"));
        if (plexMenu.CanAddToCollection && PlexCanAddToCollection(item))
            rows.Add(new(ItemCommand.AddToCollection, "添加到合集…"));
        return rows;
    }

    private static List<ItemMenuEntry> PlexMetadata(EmbyItem item, PlexMenuCapabilities plexMenu)
    {
        var rows = new List<ItemMenuEntry>(3);
        if (plexMenu.CanRefreshMetadata && PlexCanRefreshMetadata(item))
            rows.Add(new(ItemCommand.RefreshMetadata, "刷新元数据"));
        if (plexMenu.LibraryProvider && PlexCanShowMediaInfo(item))
            rows.Add(new(ItemCommand.MediaInfo, "媒体信息"));
        if (plexMenu.CanScanLibrary && PlexCanScanLibrary(item))
            rows.Add(new(ItemCommand.ScanLibraryFiles, "扫描媒体库文件"));
        return rows;
    }

    /// <summary>
    /// Plex 的迟到点击守卫与菜单共用同一组判据；刷新、扫描和清单能力只来自已探测的
    /// library provider 特性位，未知或探测失败时保持关闭。
    /// </summary>
    private static bool PlexAllows(ItemCommand command, PlexMenuCapabilities? plexMenu, EmbyItem? item)
    {
        if (IsMoviePilot(command) && command != ItemCommand.MoviePilotReorganize || command == ItemCommand.AniBtVersions)
            return true;
        if (command is ItemCommand.Details or ItemCommand.Open or ItemCommand.OpenSeries) return true;
        if (command == ItemCommand.PlayFromBeginning)
            return (item is null || item.IsPlayable) && (plexMenu is null || plexMenu.CanPlayAll);
        if (plexMenu is null)
            return command is ItemCommand.Play or ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed;

        return command switch
        {
            ItemCommand.Play => item is null || PlexCanPlay(item, plexMenu),
            ItemCommand.Shuffle => item is null ? plexMenu.CanShuffle : plexMenu.CanShuffle && CanExpandPlexContainer(item),
            ItemCommand.MarkPlayed => plexMenu.CanMarkPlayed && (item is null || PlexCanMarkPlayed(item)),
            ItemCommand.MarkUnplayed => plexMenu.CanMarkUnplayed && (item is null || PlexCanMarkUnplayed(item)),
            ItemCommand.AddToPlaylist => plexMenu.CanAddToPlaylist && (item is null || PlexCanAddToPlaylist(item)),
            ItemCommand.AddToCollection => plexMenu.CanAddToCollection && (item is null || PlexCanAddToCollection(item)),
            ItemCommand.RefreshMetadata => plexMenu.CanRefreshMetadata && (item is null || PlexCanRefreshMetadata(item)),
            ItemCommand.ScanLibraryFiles => plexMenu.CanScanLibrary && (item is null || PlexCanScanLibrary(item)),
            ItemCommand.MediaInfo => plexMenu.LibraryProvider && (item is null || PlexCanShowMediaInfo(item)),
            _ => false
        };
    }

    private static bool PlexCanPlay(EmbyItem item, PlexMenuCapabilities plexMenu) =>
        IsPlexContainer(item)
            ? plexMenu.CanPlayAll && CanExpandPlexContainer(item)
            : item.IsPlayable && plexMenu.CanPlayAll;

    private static bool IsPlexContainer(EmbyItem item) =>
        item.Type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.BoxSet or EmbyItemType.Playlist;

    private static bool CanExpandPlexContainer(EmbyItem item) =>
        IsPlexContainer(item)
        && (item.Type != EmbyItemType.Playlist || item.PlexPlaylistType is null or "" or "video");

    private static bool PlexCanMarkPlayed(EmbyItem item) => item.Type switch
    {
        // Web 只看 viewOffset；进度条的首尾阈值和总时长不参与两条标记的判定。
        EmbyItemType.Movie or EmbyItemType.Episode => !item.IsWatched || item.ResumeTicks > 0,
        EmbyItemType.Series or EmbyItemType.Season => PlexViewedCount(item) is not null && item.UserData?.UnplayedItemCount is > 0,
        _ => false
    };

    private static bool PlexCanMarkUnplayed(EmbyItem item) => item.Type switch
    {
        EmbyItemType.Movie or EmbyItemType.Episode => item.IsWatched || item.ResumeTicks > 0,
        EmbyItemType.Series or EmbyItemType.Season => PlexViewedCount(item) is > 0,
        _ => false
    };

    private static int? PlexViewedCount(EmbyItem item) =>
        item.ChildCount is { } total && item.UserData?.UnplayedItemCount is { } remaining
        && total >= 0 && remaining >= 0 && remaining <= total ? total - remaining : null;

    private static bool PlexCanAddToPlaylist(EmbyItem item) =>
        item.Type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode
            or EmbyItemType.BoxSet;

    private static bool PlexCanAddToCollection(EmbyItem item) =>
        item.Type is EmbyItemType.Movie or EmbyItemType.Series && IsPlexSectionId(item.PlexSectionId);

    private static bool PlexCanRefreshMetadata(EmbyItem item) =>
        item.Type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Episode or EmbyItemType.Video;

    private static bool PlexCanShowMediaInfo(EmbyItem item) =>
        item.Type is EmbyItemType.Movie or EmbyItemType.Episode or EmbyItemType.Video;

    private static bool PlexCanScanLibrary(EmbyItem item) =>
        item.Type == EmbyItemType.CollectionFolder && IsPlexSectionId(item.PlexSectionId);

    private static bool IsPlexSectionId(string? value) => value is { Length: > 0 }
        && value.All(char.IsAsciiDigit) && value.Any(c => c != '0');
}
