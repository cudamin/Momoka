namespace Momoka.Emby;

public enum LibrarySection
{
    Items, Recommended, Trailers, Genres, Favorites, Studios, Episodes, Folders, Upcoming,

    /// <summary>Jellyfin's 合集 tab: the BoxSets contained in this library. Added at the end so the stored
    /// numeric values of the existing tabs do not move.</summary>
    Collections,

    /// <summary>
    /// Emby 的「播放列表」分区（<c>dashboard-ui/videos/videos.js</c> 的 <c>playlists</c> 签，仅当库根
    /// <c>Subviews</c> 含 <c>playlists</c>；4.10.3.0 的混合内容库就是这一种）。加在末尾，旧存档的数值不动。
    /// </summary>
    Playlists
}

/// <summary>
/// 索引页是哪一种：类型、播出平台，或者根本不是索引页。
/// <para>
/// 存在的理由是这两页的卡片长得不一样，而这份差别被四处读：卡片宽高（<see cref="LibraryCardMetrics"/>）、
/// 显示字段（<see cref="LibraryDisplayCatalog"/>）、设置面板摆哪几行、以及「这一页画不画图」。写成一个枚举而不是
/// 两个布尔，是因为「是索引页」与「是哪一种索引页」永远同时被问到 —— 两个布尔会有第三种真值（都是真的）。
/// </para>
/// <para>
/// **只有没下钻的那一层算索引页。** 点进「类型 → 动画」之后 <see cref="LibrarySection"/> 还是
/// <see cref="LibrarySection.Genres"/>，但那一页装的是剧集，卡片就是普通海报 —— 判据必须同时看
/// <c>BrowseGroup</c>，否则下钻页会被当成索引页之一（2026-10-18 那一轮把它当成了索引页，字段只剩「标题」）。
/// </para>
/// </summary>
public enum LibraryIndexKind
{
    None,

    /// <summary>「类型」那一页：方形卡片，图是服务器按类型拼出来的四格封面。</summary>
    Genre,

    /// <summary>「播出平台」那一页：16:9 宽卡，图是台标（服务器存的是 Thumb）。</summary>
    Studio
}

public sealed record LibrarySectionEntry(LibrarySection Section, string Label);

/// <summary>Library identity scopes section queries and drill-downs, except the global trailer feed.</summary>
public static class LibraryBrowse
{
    /// <summary>
    /// 一次向服务器要多少条 —— Emby 网页端那块虚拟滚动的纵向档，不是用户能调的「每页」。
    /// <para>
    /// 数字照 <c>dashboard-ui/modules/emby-elements/emby-itemscontainer/emby-itemscontainer.js</c> 的
    /// <c>getVirtualChunkSize</c>：横向版面在宽窗口（≥2200）取 16、否则 12；其余版面取 30。Momoka 的库页
    /// （海报、缩略图、列表、表格）都是竖向滚，所以在 30 这一档；一屏没铺满时页面照旧按块补，滚到底再补下一块。
    /// </para>
    /// </summary>
    public const int ChunkSize = 30;

    /// <summary>
    /// 这个库的分类栏，按网页端的顺序。
    /// <para>
    /// Emby 4.10.3.0 的签单以库根条目的 <c>Subviews</c> 为准 —— <c>tv/tv.js</c> 的 <c>TVView.getTabs</c>
    /// 与 <c>videos/videos.js</c> 的 <c>HomeVideosView.getTabs</c> 都拿 <c>subviews.includes(名称)</c>
    /// 开关每一项（<c>collections</c>、<c>playlists</c>、<c>genres</c>、<c>studios</c>、<c>episodes</c>…）。
    /// 实服 4.10.3.0 的电视剧库带 <c>collections</c>、混合内容库带 <c>playlists</c> 与 <c>collections</c>。
    /// 拿不到 <c>Subviews</c>（别的服务器、离线假数据、读取失败）时退回按库类型的固定名单，不让签栏空着。
    /// </para>
    /// <para>
    /// Jellyfin Web 的签单是另一份（<see cref="JellyfinLibrary.Sections"/>），飞牛与 Plex 只有「内容」一项。
    /// </para>
    /// </summary>
    public static IReadOnlyList<LibrarySectionEntry> Sections(string? collectionType, MediaServerKind serverKind,
        IReadOnlyCollection<string>? subviews = null)
    {
        // Jellyfin Web's tabs are their own list (合集 on movies, no 收藏/文件夹 on series). Keeping this
        // branch ahead of the Emby list is what stops a Jellyfin-only tab from leaking into Emby and
        // vice versa.
        if (serverKind == MediaServerKind.Jellyfin) return JellyfinLibrary.Sections(collectionType);

        List<LibrarySectionEntry> entries;
        if (serverKind == MediaServerKind.Emby && subviews is { Count: > 0 })
        {
            entries = EmbySections(collectionType, subviews);
        }
        else
        {
            entries = collectionType switch
            {
                "movies" =>
                [
                    new(LibrarySection.Items, "影片"), new(LibrarySection.Recommended, "推荐"),
                    new(LibrarySection.Trailers, "预告片"), new(LibrarySection.Genres, "类型"),
                    new(LibrarySection.Favorites, "收藏"), new(LibrarySection.Folders, "文件夹")
                ],
                "tvshows" =>
                [
                    new(LibrarySection.Items, "节目"), new(LibrarySection.Recommended, "推荐"),
                    new(LibrarySection.Upcoming, "预告"), new(LibrarySection.Favorites, "收藏"),
                    new(LibrarySection.Genres, "类型"), new(LibrarySection.Studios, "播出平台"),
                    new(LibrarySection.Episodes, "集"), new(LibrarySection.Folders, "文件夹")
                ],
                "mixed" =>
                [
                    new(LibrarySection.Items, "电影和节目"), new(LibrarySection.Genres, "类型"),
                    new(LibrarySection.Folders, "文件夹")
                ],
                _ => []
            };
        }

        // Other adapters don't implement the named indexes or physical folder hierarchy.
        // 飞牛只留「内容」一项：它的库页不摆分区签（官网页端也没有），库根进来时分区恒为 Items，
        // 留「收藏」只会是一份没有出口的配置 —— 收藏入口在标题栏收藏页、详情页与卡片菜单那边。
        return [.. entries.Where(entry => serverKind switch
        {
            MediaServerKind.Emby => true,
            MediaServerKind.FnNas => entry.Section == LibrarySection.Items,
            MediaServerKind.Plex => entry.Section == LibrarySection.Items,
            _ => entry.Section == LibrarySection.Items
        })];
    }

    /// <summary>
    /// 按库根 <c>Subviews</c> 得到 Emby 的签单，顺序逐项照 <c>videos.js</c> / <c>tv.js</c> 的
    /// <c>getTabs</c>：<c>enabled</c> 为假的签在 <c>tabbedview.js</c> 里不进签栏，因此这里直接不列。
    /// <para>
    /// 默认开的签（没有任何 <c>subviews</c> 条件）：电视剧的 推荐 / 预告 / 收藏 / 文件夹，电影与混合的
    /// 文件夹；电影专属的 推荐 / 预告片 / 收藏 看 <c>CollectionType==="movies"</c>。
    /// </para>
    /// </summary>
    private static List<LibrarySectionEntry> EmbySections(string? collectionType, IReadOnlyCollection<string> subviews)
    {
        bool Has(string name) => subviews.Contains(name, StringComparer.OrdinalIgnoreCase);

        if (collectionType == "tvshows")
        {
            var list = new List<LibrarySectionEntry>();
            if (Has("series")) list.Add(new(LibrarySection.Items, "节目"));
            list.Add(new(LibrarySection.Recommended, "推荐"));
            list.Add(new(LibrarySection.Upcoming, "预告"));
            list.Add(new(LibrarySection.Favorites, "收藏"));
            if (Has("collections")) list.Add(new(LibrarySection.Collections, "合集"));
            if (Has("genres")) list.Add(new(LibrarySection.Genres, "类型"));
            if (Has("studios")) list.Add(new(LibrarySection.Studios, "播出平台"));
            if (Has("episodes")) list.Add(new(LibrarySection.Episodes, "集"));
            list.Add(new(LibrarySection.Folders, "文件夹"));
            return list;
        }

        // movies 与 mixed 都走 videos.js 的 HomeVideosView.getTabs。
        var entries = new List<LibrarySectionEntry>();
        var movies = Has("movies");
        var series = Has("series");
        if (collectionType == "movies" || movies)
            entries.Add(new(LibrarySection.Items, collectionType == "movies" ? "影片" : "电影和节目"));
        else if (series)
            entries.Add(new(LibrarySection.Items, "电影和节目"));
        if (collectionType == "movies")
        {
            entries.Add(new(LibrarySection.Recommended, "推荐"));
            entries.Add(new(LibrarySection.Trailers, "预告片"));
        }
        if (Has("playlists")) entries.Add(new(LibrarySection.Playlists, "播放列表"));
        if (Has("collections")) entries.Add(new(LibrarySection.Collections, "合集"));
        if (Has("genres")) entries.Add(new(LibrarySection.Genres, "类型"));
        if (collectionType == "movies") entries.Add(new(LibrarySection.Favorites, "收藏"));
        entries.Add(new(LibrarySection.Folders, "文件夹"));
        return entries;
    }

    /// <summary>
    /// 「将项目分组到合集中」只有 Emby 的列表接口认（发 <c>GroupItemsIntoCollections</c>）：
    /// Jellyfin 的请求在协议层被删掉这个参数（<c>EmbyClient.Protocol.cs</c>），Plex 与飞牛的适配器从不读它
    /// （<c>PlexMediaAdapter.Models.cs</c> 只翻排序、类型与播放状态）。媒体库设置面板据此决定这一组收不收。
    /// </summary>
    public static bool SupportsCollectionGrouping(MediaServerKind serverKind) =>
        serverKind == MediaServerKind.Emby;

    /// <summary>
    /// Emby 的「混合内容」库：新建时网页端把选中的 mixed 写成 null
    /// （<c>dashboard-ui/components/medialibrarycreator/medialibrarycreator.js</c>），所以服务器在
    /// <c>/Views</c> 里报 <c>CollectionType: null</c>。网页端自己的判据是「没有 CollectionType，
    /// 且 Subviews 同时含 movies 与 series」（<c>dashboard-ui/videos/videos.js</c> 的
    /// <c>HomeVideosView.getTabs</c>）；Jellyfin 的混合库直接报 "mixed"，不走这一条。
    /// </summary>
    public static bool IsMixedContent(string? collectionType, IReadOnlyCollection<string>? subviews) =>
        collectionType is null
        && subviews is not null
        && subviews.Contains("movies", StringComparer.OrdinalIgnoreCase)
        && subviews.Contains("series", StringComparer.OrdinalIgnoreCase);

    public static bool IsIndex(LibrarySection section, string? group) =>
        group is null && section is LibrarySection.Genres or LibrarySection.Studios;

    /// <summary>
    /// 这一页是哪一种索引页；<see cref="LibraryIndexKind.None"/> 表示不是（含下钻后的「类型 → 动画」）。
    /// 判据与 <see cref="IsIndex"/> 是同一句话，只是把两种分开了 —— 别在这里另写一条，两处会漂。
    /// </summary>
    public static LibraryIndexKind IndexKind(LibrarySection section, string? group) =>
        !IsIndex(section, group) ? LibraryIndexKind.None
        : section == LibrarySection.Genres ? LibraryIndexKind.Genre : LibraryIndexKind.Studio;

    public static string? SortPreset(string? collectionType, LibrarySection section) => section switch
    {
        LibrarySection.Episodes or LibrarySection.Upcoming => EmbySortPreset.Episode,
        // 电影库的「预告片」在网页端用电影那份排序菜单（十九条），不是 Trailer 类型那份。
        LibrarySection.Trailers => EmbySortPreset.ForCollection(collectionType),
        LibrarySection.Collections => EmbySortPreset.BoxSet,
        LibrarySection.Folders or LibrarySection.Playlists => null,
        _ => EmbySortPreset.ForCollection(collectionType)
    };

    /// <summary>
    /// 筛选面板按「这一页装的是什么条目」取预设，和排序菜单不是同一件事：电影库的「预告片」用电影的
    /// 排序菜单，但筛选用的是 Trailer 那一份（网页端只剩播放状态、收藏、分辨率、3D、字幕与元数据）；
    /// 混合内容库排序走文件夹那份，筛选走 <see cref="EmbySortPreset.Mixed"/> 那一份。
    /// </summary>
    public static string? FilterPreset(string? collectionType, LibrarySection section) => section switch
    {
        LibrarySection.Trailers => EmbySortPreset.Trailer,
        LibrarySection.Episodes or LibrarySection.Upcoming => EmbySortPreset.Episode,
        LibrarySection.Collections or LibrarySection.Folders or LibrarySection.Playlists => null,
        // 4.10.3.0 的多类型页 getDisplayPreset() 返回 null（getDisplayItemTypes 在类型多于一种时返回
        // 多种，getDisplayPreset 只在单一类型或空类型时给出字符串）。null 预设拿的是字段表里 "" 那一行。
        LibrarySection.Items or LibrarySection.Genres or LibrarySection.Studios when collectionType == "mixed"
            => null,
        _ => EmbySortPreset.ForCollection(collectionType)
    };

    public static ItemQuery Query(string collectionType, string parentId, LibrarySection section,
        int start, int limit, string sort, bool descending, ItemFilters filters, string? group = null,
        LibraryDisplay? display = null, string? groupId = null, DateTimeOffset? now = null,
        MediaServerKind serverKind = MediaServerKind.Emby)
    {
        if (section == LibrarySection.Upcoming) return LibraryUpcoming.Query(parentId, start, limit);
        var index = IsIndex(section, group);
        var indexKind = IndexKind(section, group);
        var emby = serverKind == MediaServerKind.Emby;
        // 两家网页端的预告片都跨库查询，不带 ParentId。Jellyfin Web 10.10.7 的 movietrailers.js
        // 用 getItems + IncludeItemTypes=Trailer；只有 Emby 的 TrailersTab 再限近 180 天首映。
        var globalTrailers = section == LibrarySection.Trailers
            && serverKind is MediaServerKind.Emby or MediaServerKind.Jellyfin;
        return new ItemQuery
        {
            ParentId = globalTrailers ? null : parentId,
            Recursive = section != LibrarySection.Folders,
            // 只问这一面墙要画的字段。导演要 People、概要要 Overview，勾上才要，没勾就不必替每一页
            // 多拖几十 KB；一条都没勾时退回列表的底座（图、年份、类型）。别的页独有的字段（文件夹页的
            // 文件名、集页的集号）在这里就被滤掉，不会跟着跑到这一页的请求里。
            // 索引页的字段表只有「标题」，所以勾过导演、概要也不会在这两页上问 —— 那两页卡片只写一个名字。
            Fields = display is null
                ? EmbyFields.Browse
                : LibraryDisplayCatalog.RequestFields(
                        LibraryDisplayCatalog.Applied(display.Fields, section, display.View, indexKind, collectionType))
                    + (section == LibrarySection.Folders ? ",Status,EndDate" : ""),
            // 「将项目分组到合集中」只有 Items 那条接口认；推荐走 Suggestions，它不声明这个参数，
            // 发过去只会被丢掉，所以那一支明确不谈这件事。合集页列的就是合集本身，也没有再分组的说法。
            GroupItemsIntoCollections = display is null || section is LibrarySection.Recommended or LibrarySection.Collections
                ? null : display.GroupIntoCollections,
            ExcludeLocationTypes = emby && section == LibrarySection.Episodes ? "Virtual" : null,
            MinPremiereDate = emby && globalTrailers
                ? (now ?? DateTimeOffset.UtcNow).AddDays(-180).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                    System.Globalization.CultureInfo.InvariantCulture)
                : null,
            IncludeItemTypes = section switch
            {
                LibrarySection.Episodes => [EmbyItemType.Episode],
                LibrarySection.Trailers => [EmbyItemType.Trailer],
                LibrarySection.Collections => [EmbyItemType.BoxSet],
                LibrarySection.Playlists => [EmbyItemType.Playlist],
                LibrarySection.Folders => [],
                // 4.10.3.0 网页端的 IncludeItemTypes 只写这一格要画的两种条目（listcontroller.js
                // getQueryIncludeItemTypes → getDisplayItemTypes），混合库的「类型」索引页则不带任何
                // 类型（getGenres 只拿 ParentId/Recursive）。电影/剧/混合三种库收窄，其余库与别的后端保持原样。
                _ when emby && collectionType == "movies" => [EmbyItemType.Movie],
                _ when emby && collectionType == "mixed" => index ? [] : [EmbyItemType.Movie, EmbyItemType.Series],
                _ when emby && collectionType == "tvshows" => [EmbyItemType.Series],
                // 「电影和节目」是同一格里并排的两种条目；电影库与电视剧库各自只要自己那一类。
                _ => collectionType switch
                {
                    "movies" => [EmbyItemType.Movie, EmbyItemType.Video],
                    "mixed" => [EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Video],
                    _ => [EmbyItemType.Series, EmbyItemType.Video]
                }
            },
            SortBy = index ? EmbySortBy.Name : section == LibrarySection.Recommended ? "" : sort,
            Descending = !index && descending,
            StartIndex = start,
            Limit = limit,
            IsFavorite = section == LibrarySection.Favorites,
            // 下钻的固定条件按网页端发 id（item.id → GenreIds / StudioIds），名称只在没有 id
            // （旧存档、跨库题材页等只知名字的入口）时退回名称键。
            Genre = section == LibrarySection.Genres ? group : null,
            GenreId = emby && section == LibrarySection.Genres && group is not null ? groupId : null,
            Studio = section == LibrarySection.Studios ? group : null,
            StudioId = emby && section == LibrarySection.Studios && group is not null ? groupId : null,
            Filters = index || section is LibrarySection.Collections or LibrarySection.Playlists
                ? new ItemFilters() : filters.Clone()
        };
    }

    public static string Path(LibrarySection section, string? group, string userId,
        MediaServerKind serverKind = MediaServerKind.Emby) => section switch
        {
            LibrarySection.Recommended => $"Users/{userId}/Suggestions",
            LibrarySection.Upcoming => "Shows/Upcoming",
            // Emby 与 Jellyfin 网页端的预告片都通过 Items 查询；Jellyfin 的用户路由版本映射由 Url 负责。
            LibrarySection.Trailers when serverKind is not (MediaServerKind.Emby or MediaServerKind.Jellyfin) => "Trailers",
            LibrarySection.Genres when group is null => "Genres",
            LibrarySection.Studios when group is null => "Studios",
            _ => $"Users/{userId}/Items"
        };
}
