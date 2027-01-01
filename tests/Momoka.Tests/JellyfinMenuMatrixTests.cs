using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Jellyfin 卡片「更多」菜单的条目类型 × 权限位矩阵与 10.10.x／12.x 版本漂移。
/// <para>
/// 对照的一段是 jellyfin-web v10.10.7 / v12.4 的 <c>itemContextMenu.js</c>：
/// <c>Opening</c>（播放、从这里开始播放、随机播放、打开）、<c>JellyfinOrganising</c>（选择、合集、列表、下载和删除）、
/// <c>JellyfinMetadata</c>（编辑、图片、字幕、识别、媒体信息、刷新与移出合集）。逐类型核对完整行序。
/// </para>
/// </summary>
internal static class JellyfinMenuMatrixTests
{
    private static readonly ServerCapabilitiesProfile Jellyfin12 = ServerCapabilitiesProfile.For(MediaServerKind.Jellyfin);
    private static readonly ServerCapabilitiesProfile Jellyfin10 = new(MediaServerKind.Jellyfin, usesJellyfin12Routes: false);

    public static void Register()
    {
        RegisterMatrix();
        RegisterPermissions();
        RegisterVersionDrift();
        RegisterOtherBackends();
    }

    private static EmbyItem Movie() => new() { Id = "movie", Name = "电影", Type = EmbyItemType.Movie, MediaType = "Video", CanDelete = true, CanDownload = true };

    private static EmbyItem Item(string type, string? mediaType = null, string? collectionType = null, string? id = "item") => new()
    {
        Id = id!,
        Name = type,
        Type = type,
        MediaType = mediaType,
        CollectionType = collectionType,
        CanDelete = true,
        CanDownload = true,
        IsFolder = type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.BoxSet or EmbyItemType.Folder
            or EmbyItemType.CollectionFolder or EmbyItemType.Playlist
    };

    private static string Labels(EmbyItem item, ServerCapabilitiesProfile? profile = null, ItemMenuPermissions permissions = default) =>
        string.Join(" | ", ItemMenu.For(item, profile ?? Jellyfin12, permissions: permissions)
            .Where(row => !row.IsRule).Select(row => row.Label));

    private static void RegisterMatrix()
    {
        Test("Jellyfin 菜单矩阵：电影", () => Assert.Equal(
            "播放 | 从这里开始播放 | 详细信息 | 加入集合 | 加入播放列表… | 下载 | 删除媒体 | 编辑元数据 | 修改图片 | 修改字幕 | 刮削元数据 | 媒体信息 | 刷新元数据",
            Labels(Movie())));

        Test("Jellyfin 菜单矩阵：单集（带所属剧集导航与删除剧集文案）", () =>
        {
            var episode = Item(EmbyItemType.Episode, "Video");
            episode.SeriesId = "series";
            Assert.Equal(
                "播放 | 从这里开始播放 | 详细信息 | 加入集合 | 加入播放列表… | 下载 | 删除剧集 | 编辑元数据 | 修改图片 | 修改字幕 | 媒体信息 | 刷新元数据 | 打开所属剧集",
                Labels(episode));
        });

        Test("Jellyfin 菜单矩阵：视频与预告片", () =>
        {
            var video = Item(EmbyItemType.Video, "Video");
            Assert.Equal("播放 | 从这里开始播放 | 详细信息 | 加入集合 | 加入播放列表… | 下载 | 删除媒体 | 编辑元数据 | 修改图片 | 修改字幕 | 媒体信息 | 刷新元数据", Labels(video));
            var trailer = Item(EmbyItemType.Trailer, "Video");
            Assert.Equal("播放 | 从这里开始播放 | 详细信息 | 加入集合 | 加入播放列表… | 下载 | 删除媒体 | 编辑元数据 | 修改图片 | 修改字幕 | 刮削元数据 | 媒体信息 | 刷新元数据", Labels(trailer));
        });

        Test("Jellyfin 菜单矩阵：剧集（播放、随机播放与全部下载）", () => Assert.Equal(
            "播放 | 随机播放 | 打开 | 加入集合 | 加入播放列表… | 全部下载 | 删除系列 | 编辑元数据 | 修改图片 | 刮削元数据 | 刷新元数据",
            Labels(Item(EmbyItemType.Series))));

        Test("Jellyfin 菜单矩阵：季（多一条从这里开始播放）", () => Assert.Equal(
            "播放 | 从这里开始播放 | 随机播放 | 打开 | 加入集合 | 加入播放列表… | 全部下载 | 删除媒体 | 编辑元数据 | 修改图片 | 刷新元数据",
            Labels(Item(EmbyItemType.Season))));

        Test("Jellyfin 菜单矩阵：合集（12.x 有全部下载）", () => Assert.Equal(
            "播放 | 随机播放 | 打开 | 加入集合 | 加入播放列表… | 全部下载 | 删除 | 编辑元数据 | 修改图片 | 刮削元数据 | 刷新元数据",
            Labels(Item(EmbyItemType.BoxSet))));

        Test("Jellyfin 菜单矩阵：文件夹（无播放，但可随机播放）", () => Assert.Equal(
            "随机播放 | 打开 | 加入集合 | 加入播放列表… | 删除媒体 | 编辑元数据 | 修改图片 | 刷新元数据",
            Labels(Item(EmbyItemType.Folder))));

        Test("Jellyfin 菜单矩阵：播放列表", () => Assert.Equal(
            "随机播放 | 打开 | 加入集合 | 加入播放列表… | 删除 | 编辑元数据 | 修改图片 | 刷新元数据",
            Labels(Item(EmbyItemType.Playlist))));

        Test("Jellyfin 菜单矩阵：视频媒体库卡片", () => Assert.Equal(
            "播放 | 随机播放 | 打开 | 加入播放列表… | 编辑元数据 | 修改图片 | 刷新元数据",
            Labels(Item(EmbyItemType.CollectionFolder, collectionType: "movies"))));

        Test("Jellyfin 菜单矩阵：音乐、合集与播放列表媒体库", () =>
        {
            Assert.Equal("打开 | 编辑元数据 | 修改图片 | 刷新元数据",
                Labels(Item(EmbyItemType.CollectionFolder, collectionType: "music")));
            // jellyfin-web canRefreshMetadata 只排除 livetv，合集库（boxsets）仍可刷新和重扫。
            Assert.Equal("打开 | 编辑元数据 | 修改图片 | 刷新元数据",
                Labels(Item(EmbyItemType.CollectionFolder, collectionType: "boxsets")));
            Assert.Equal("打开 | 编辑元数据 | 修改图片 | 刷新元数据",
                Labels(Item(EmbyItemType.CollectionFolder, collectionType: "playlists")));
        });

        Test("Jellyfin 菜单矩阵：直播库不摆播放、随机播放、播放列表、刷新和扫库", () => Assert.Equal(
            "打开 | 编辑元数据 | 修改图片",
            Labels(Item(EmbyItemType.CollectionFolder, collectionType: "livetv"))));

        Test("Jellyfin 菜单矩阵：演职人员", () => Assert.Equal(
            "打开 | 编辑元数据 | 修改照片 | 刮削元数据 | 刷新元数据",
            Labels(Item(EmbyItemType.Person))));

        Test("Jellyfin 菜单矩阵：音乐与图书", () =>
        {
            Assert.Equal("打开 | 加入播放列表… | 删除媒体 | 编辑元数据 | 修改图片 | 刷新元数据",
                Labels(Item(EmbyItemType.Audio, "Audio")));
            Assert.Equal("打开 | 加入集合 | 加入播放列表… | 删除媒体 | 编辑元数据 | 修改图片 | 刮削元数据 | 刷新元数据",
                Labels(Item(EmbyItemType.Book, "Book")));
        });

        Test("Jellyfin 菜单矩阵：媒体源存在时才摆媒体信息", () =>
        {
            var series = Item(EmbyItemType.Series);
            Assert.False(ItemMenu.Allows(ItemCommand.MoreMediaInfo, default, Jellyfin12, series));
            series.MediaSources = [new MediaSource { Id = "v1" }];
            Assert.True(ItemMenu.For(series, Jellyfin12).Any(row => row.Command == ItemCommand.MoreMediaInfo));
            Assert.True(ItemMenu.Allows(ItemCommand.MoreMediaInfo, default, Jellyfin12, series));
        });

        Test("Jellyfin 菜单矩阵：已看、收藏与断点均不向更多菜单插行", () =>
        {
            foreach (var profile in new[] { Jellyfin10, Jellyfin12 })
            {
                var movie = Movie();
                var expected = Labels(movie, profile);
                movie.UserData = new EmbyUserData { Played = true, IsFavorite = true };
                Assert.Equal(expected, Labels(movie, profile));
                movie.UserData = new EmbyUserData { PlaybackPositionTicks = 120_000_000, PlayedPercentage = 25 };
                Assert.Equal(expected, Labels(movie, profile));
                Assert.False(ItemMenu.For(movie, profile).Any(row => row.Command is ItemCommand.MarkPlayed
                    or ItemCommand.MarkUnplayed or ItemCommand.Favorite or ItemCommand.Unfavorite));
            }
        });

        Test("Jellyfin 菜单矩阵：每个条目的可见行都通过 Allows 与 Supports，分隔线不重不漏", () =>
        {
            foreach (var item in AllItems())
            {
                var menu = ItemMenu.For(item, Jellyfin12);
                Assert.True(menu.Count > 0, item.Type);
                Assert.False(menu[0].IsRule, item.Type);
                Assert.False(menu[^1].IsRule, item.Type);
                for (var index = 1; index < menu.Count; index++)
                    Assert.False(menu[index - 1].IsRule && menu[index].IsRule, item.Type);
                var seen = new HashSet<ItemCommand>();
                foreach (var row in menu.Where(row => !row.IsRule))
                {
                    var command = row.Command!.Value;
                    Assert.True(seen.Add(command), $"{item.Type} 重复 {command}");
                    Assert.True(ItemMenu.Supports(command, Jellyfin12), $"{item.Type} Supports {command}");
                    Assert.True(ItemMenu.Allows(command, default, Jellyfin12, item), $"{item.Type} Allows {command}");
                    Assert.False(string.IsNullOrWhiteSpace(row.Label), $"{item.Type} {command} 无字");
                    Assert.True(row.Label.Length <= 7, $"{item.Type} {command} 超过七字：{row.Label}");
                }
            }
        });

        Test("Jellyfin 菜单矩阵：能力重载与旧参数重载同结果", () =>
        {
            foreach (var item in AllItems())
            {
                var expected = string.Join("|", ItemMenu.For(item, jellyfin: true).Select(row => $"{row.Command}:{row.Label}"));
                var actual = string.Join("|", ItemMenu.For(item, Jellyfin12).Select(row => $"{row.Command}:{row.Label}"));
                Assert.Equal(expected, actual, item.Type);
                foreach (var command in Enum.GetValues<ItemCommand>())
                    Assert.Equal(ItemMenu.Allows(command, default, MediaServerKind.Jellyfin, item),
                        ItemMenu.Allows(command, default, Jellyfin12, item), $"{item.Type} {command}");
            }
        });
    }

    private static IEnumerable<EmbyItem> AllItems()
    {
        yield return Movie();
        var episode = Item(EmbyItemType.Episode, "Video");
        episode.SeriesId = "series";
        yield return episode;
        yield return Item(EmbyItemType.Video, "Video");
        yield return Item(EmbyItemType.Trailer, "Video");
        yield return Item(EmbyItemType.Series);
        yield return Item(EmbyItemType.Season);
        yield return Item(EmbyItemType.BoxSet);
        yield return Item(EmbyItemType.Folder);
        yield return Item(EmbyItemType.Playlist);
        yield return Item(EmbyItemType.CollectionFolder, collectionType: "movies");
        yield return Item(EmbyItemType.CollectionFolder, collectionType: "tvshows");
        yield return Item(EmbyItemType.CollectionFolder, collectionType: "music");
        yield return Item(EmbyItemType.CollectionFolder, collectionType: "livetv");
        yield return Item(EmbyItemType.CollectionFolder, collectionType: "boxsets");
        yield return Item(EmbyItemType.Person);
        yield return Item(EmbyItemType.Audio, "Audio");
        yield return Item(EmbyItemType.Book, "Book");
    }

    private static void RegisterPermissions()
    {
        Test("Jellyfin 权限：非管理员收起编辑、图片、识别、刷新与扫库，保留获准的媒体操作", () =>
        {
            var labels = Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: false));
            Assert.Equal("播放 | 从这里开始播放 | 详细信息 | 加入播放列表… | 下载 | 删除媒体 | 修改字幕 | 媒体信息", labels);
        });

        Test("Jellyfin 权限：字幕管理关闭且非管理员时收起修改字幕，开启或管理员保留", () =>
        {
            Assert.False(Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: false, CanUploadSubtitles: false)).Contains("修改字幕", StringComparison.Ordinal));
            Assert.Contains("修改字幕", Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: false, CanUploadSubtitles: true)));
            Assert.Contains("修改字幕", Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: true, CanUploadSubtitles: false)));
            // 只开 EnableSubtitleDownloading（CanManageSubtitles=true）不足以显示修改字幕。
            Assert.False(Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: false, CanManageSubtitles: true, CanUploadSubtitles: false))
                .Contains("修改字幕", StringComparison.Ordinal));
        });

        Test("Jellyfin 权限：修改字幕要求 MediaType 是 Video 且非 Virtual", () =>
        {
            Assert.Contains("修改字幕", Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: true, CanUploadSubtitles: true)));
            var audio = Movie();
            audio.MediaType = "Audio";
            Assert.False(Labels(audio, permissions: new ItemMenuPermissions(IsAdministrator: true, CanUploadSubtitles: true)).Contains("修改字幕", StringComparison.Ordinal));
            var noType = Movie();
            noType.MediaType = null;
            Assert.False(Labels(noType, permissions: new ItemMenuPermissions(IsAdministrator: true, CanUploadSubtitles: true)).Contains("修改字幕", StringComparison.Ordinal));
            var remote = Movie();
            remote.LocationType = "Virtual";
            Assert.False(Labels(remote, permissions: new ItemMenuPermissions(IsAdministrator: true, CanUploadSubtitles: true)).Contains("修改字幕", StringComparison.Ordinal));
        });

        Test("Jellyfin 权限：下载策略收起下载与全部下载", () =>
        {
            var denied = new ItemMenuPermissions(CanDownload: false);
            Assert.False(Labels(Movie(), permissions: denied).Contains("下载", StringComparison.Ordinal));
            Assert.False(Labels(Item(EmbyItemType.Series), permissions: denied).Contains("全部下载", StringComparison.Ordinal));
            Assert.False(ItemMenu.Allows(ItemCommand.Download, denied, Jellyfin12, Movie()));
            Assert.False(ItemMenu.Allows(ItemCommand.DownloadAll, denied, Jellyfin12, Item(EmbyItemType.Series)));
        });

        Test("Jellyfin 权限：逐项 CanDownload=false 收起单文件下载，但不影响整季全部下载", () =>
        {
            var movie = Movie();
            movie.CanDownload = false;
            Assert.False(Labels(movie).Contains("下载", StringComparison.Ordinal));
            Assert.False(ItemMenu.Allows(ItemCommand.Download, default, Jellyfin12, movie));
            var series = Item(EmbyItemType.Series);
            series.CanDownload = false;
            Assert.Contains("全部下载", Labels(series));
            Assert.True(ItemMenu.Allows(ItemCommand.DownloadAll, default, Jellyfin12, series));
        });

        Test("Jellyfin 单文件：未返回逐项授权时，菜单与迟到点击均不能下载或删除", () =>
        {
            foreach (var version in new[] { Jellyfin10, Jellyfin12 })
            {
                var movie = Movie();
                movie.CanDelete = movie.CanDownload = null;
                var permissions = new ItemMenuPermissions(IsAdministrator: true, CanDownload: true, CanDeleteContent: true);
                var menu = ItemMenu.For(movie, version, permissions: permissions);
                foreach (var command in new[] { ItemCommand.Delete, ItemCommand.Download })
                {
                    Assert.False(menu.Any(row => row.Command == command));
                    Assert.False(ItemMenu.Allows(command, permissions, version, movie));
                }
            }
        });

        Test("Jellyfin 权限：逐项 CanDelete 与删除策略共同决定删除", () =>
        {
            var hidden = Movie();
            hidden.CanDelete = false;
            Assert.False(Labels(hidden).Contains("删除媒体", StringComparison.Ordinal));
            Assert.False(ItemMenu.Allows(ItemCommand.Delete, default, Jellyfin12, hidden));
            var shown = Movie();
            shown.CanDelete = true;
            Assert.Contains("删除媒体", Labels(shown));
            Assert.False(Labels(shown, permissions: new ItemMenuPermissions(CanDeleteContent: false)).Contains("删除媒体", StringComparison.Ordinal));
            Assert.False(ItemMenu.Allows(ItemCommand.Delete, new ItemMenuPermissions(CanDeleteContent: false), Jellyfin12, shown));
        });

        Test("Jellyfin 权限：没有合集管理权限时收起加入集合", () =>
        {
            var denied = new ItemMenuPermissions(IsAdministrator: false, CanManageCollections: false);
            Assert.False(Labels(Movie(), permissions: denied).Contains("加入集合", StringComparison.Ordinal));
            Assert.False(ItemMenu.Allows(ItemCommand.AddToCollection, denied, Jellyfin12, Movie()));
            Assert.Contains("加入集合", Labels(Movie(), permissions: new ItemMenuPermissions(IsAdministrator: false, CanManageCollections: true)));
        });

        Test("Jellyfin 权限：本地条目（local 开头）不摆编辑、字幕、集合与刷新", () =>
        {
            var local = Movie();
            local.Id = "local-movie";
            var labels = Labels(local, permissions: new ItemMenuPermissions(IsAdministrator: true, CanUploadSubtitles: true));
            foreach (var hidden in (string[])["编辑元数据", "修改图片", "修改字幕", "刮削元数据", "刷新元数据", "重新扫描媒体库", "加入集合", "加入播放列表…"])
                Assert.False(labels.Contains(hidden, StringComparison.Ordinal), hidden);
            Assert.True(ItemMenu.Allows(ItemCommand.Play, default, Jellyfin12, local));
        });

        Test("Jellyfin 权限：分页字段里请求 CanDelete 与 CanDownload", () =>
        {
            Assert.Equal(JellyfinQuery.FilterFields(EmbyFields.Browse) + ",CanDelete,CanDownload",
                JellyfinQuery.MenuFields(EmbyFields.Browse));
            Assert.Equal(JellyfinQuery.FilterFields(EmbyFields.Detail) + ",CanDelete,CanDownload",
                JellyfinQuery.MenuFields(EmbyFields.Detail));
            Assert.Equal("CanDelete,CanDownload", JellyfinQuery.MenuFields("UnknownField"));
        });
    }

    private static void RegisterVersionDrift()
    {
        Test("Jellyfin 版本漂移：合集的全部下载仅 12.x 提供，剧与季两版本都有", () =>
        {
            var boxSet = Item(EmbyItemType.BoxSet);
            Assert.Contains("全部下载", Labels(boxSet, Jellyfin12));
            Assert.False(Labels(boxSet, Jellyfin10).Contains("全部下载", StringComparison.Ordinal));
            Assert.False(ItemMenu.Allows(ItemCommand.DownloadAll, default, Jellyfin10, boxSet));
            Assert.True(ItemMenu.Allows(ItemCommand.DownloadAll, default, Jellyfin12, boxSet));
            foreach (var type in new[] { EmbyItemType.Series, EmbyItemType.Season })
            {
                var item = Item(type);
                Assert.Contains("全部下载", Labels(item, Jellyfin12));
                Assert.Contains("全部下载", Labels(item, Jellyfin10));
                Assert.True(ItemMenu.Allows(ItemCommand.DownloadAll, default, Jellyfin10, item));
            }
        });

        Test("Jellyfin 版本漂移：10.x 与 12.x 其余菜单一致", () =>
        {
            foreach (var item in AllItems().Where(item => item.Type != EmbyItemType.BoxSet))
                Assert.Equal(Labels(item, Jellyfin12), Labels(item, Jellyfin10), item.Type);
        });

        Test("Jellyfin 能力位：仅 Jellyfin 默认按 12.x，其余后端没有这条能力", () =>
        {
            Assert.True(Jellyfin12.UsesJellyfin12Routes);
            Assert.False(Jellyfin10.UsesJellyfin12Routes);
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.FnNas, MediaServerKind.Plex, MediaServerKind.FnMusic })
                Assert.False(ServerCapabilitiesProfile.For(kind).UsesJellyfin12Routes);
        });
    }

    private static void RegisterOtherBackends()
    {
        Test("其他后端不借 Jellyfin 专属命令：Supports 恒假且菜单不出现", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.FnNas, MediaServerKind.Plex })
            {
                var profile = ServerCapabilitiesProfile.For(kind);
                // 全部下载与 Jellyfin 媒体信息是 Jellyfin 网页端专属；从这里开始播放两边网页端都有，
                // Emby 由自己的 CanPlayAllFromHere 判据放行，飞牛与 Plex 恒不支持。
                foreach (var command in new[] { ItemCommand.DownloadAll, ItemCommand.MoreMediaInfo })
                {
                    Assert.False(ItemMenu.Supports(command, profile), $"{kind} {command}");
                    Assert.False(ItemMenu.Allows(command, default, profile, Movie()), $"{kind} {command}");
                }
                if (kind == MediaServerKind.Emby)
                    Assert.True(ItemMenu.Supports(ItemCommand.PlayAllFromHere, profile));
                else
                {
                    Assert.False(ItemMenu.Supports(ItemCommand.PlayAllFromHere, profile), $"{kind} PlayAllFromHere");
                    Assert.False(ItemMenu.Allows(ItemCommand.PlayAllFromHere, default, profile, Movie()), $"{kind} PlayAllFromHere");
                }
                foreach (var item in AllItems())
                {
                    var commands = ItemMenu.For(item, profile).Where(row => !row.IsRule).Select(row => row.Command!.Value).ToArray();
                    if (kind != MediaServerKind.Emby)
                        Assert.False(commands.Contains(ItemCommand.PlayAllFromHere), $"{kind} {item.Type}");
                    Assert.False(commands.Contains(ItemCommand.DownloadAll), $"{kind} {item.Type}");
                    Assert.False(commands.Contains(ItemCommand.MoreMediaInfo), $"{kind} {item.Type}");
                }
            }
        });

        Test("其他后端的识别类型表不加入 Book", () =>
        {
            var book = Item(EmbyItemType.Book, "Book");
            Assert.False(ItemIdentify.Supports(book));
            Assert.True(ItemIdentify.Supports(book, jellyfin: true));
            Assert.True(ItemMenu.For(book, Jellyfin12).Any(row => row.Command == ItemCommand.Identify));
            Assert.False(ItemMenu.For(book, ServerCapabilitiesProfile.For(MediaServerKind.Emby)).Any(row => row.Command == ItemCommand.Identify));
        });
    }
}
