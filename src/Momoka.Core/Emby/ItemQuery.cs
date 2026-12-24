using Momoka.Media;

namespace Momoka.Emby;

/// <summary>
/// How a library grid lays its rows out — Emby's imageType setting, in the seven shapes the web client
/// offers (see <c>viewsettings.template.html</c>). Which one a library opens in is the user's, remembered
/// per library root alongside the sort (see <c>UiSettings.Display</c>).
/// <para>
/// The values are written out because settings.json stores the number, not the name: 海报/缩略图/列表 were
/// 0/1/2 before this type had seven shapes, and inserting 横幅图 between two of them would silently turn
/// every saved 缩略图 into a 横幅图. New shapes go on the end.
/// </para>
/// </summary>
public enum LibraryView
{
    /// <summary>海报: the 2:3 poster grid every library opens in by default.</summary>
    Poster = 0,

    /// <summary>缩略图: the 16:9 still grid, Emby's thumb view.</summary>
    Thumb = 1,

    /// <summary>列表: compact rows, Emby's list view — a small still and the row's title and info.</summary>
    List = 2,

    /// <summary>横幅图: Emby's banner shape — the wide banner image, roughly 1000×185.</summary>
    Banner = 3,

    /// <summary>光盘封面: Emby's disc shape — the square disc image.</summary>
    Disc = 4,

    /// <summary>徽标: Emby's logo shape — a 16:9 backdrop with the item's logo over it.</summary>
    Logo = 5,

    /// <summary>表格: Emby's datagrid — one row per item, the chosen fields as columns.</summary>
    Table = 6,

    /// <summary>
    /// 海报卡片: Jellyfin Web's PosterCard layout — the same poster, title and year inside a card surface.
    /// Jellyfin-only; Emby's view menu keeps its original seven shapes (see
    /// <see cref="LibraryDisplayCatalog.EmbyViews"/>).
    /// </summary>
    PosterCard = 7,

    /// <summary>缩略图卡片: Jellyfin Web's ThumbCard layout — the 16:9 still inside a card surface.</summary>
    ThumbCard = 8
}

/// <summary>Field sets requested from Emby. Only names that exist in Emby's ItemFields.</summary>
public static class EmbyFields
{
    /// <summary>
    /// Enough to draw a poster card — or an episode list row — without a second round trip.
    /// <para>
    /// <c>PremiereDate</c> is here for the episode list: 「2016/4/17  ·  46 分钟」 is the reference's own
    /// row, and an air date the response did not carry is a row that silently loses half its line.
    /// <c>EndDate</c> and <c>Status</c> supply the series card's year range or “至今”, matching the web client.
    /// </para>
    /// </summary>
    public const string Browse = "PrimaryImageAspectRatio,Overview,ProductionYear,PremiereDate,EndDate,Status,ChildCount,DateCreated,Genres,Tags,CommunityRating";

    /// <summary>
    /// 悬停预览补读的那一趟：媒体库列表按用户勾的显示字段点名，默认只有标题与年份，评分、题材和概要
    /// 都不在里面，预览于是只剩一行年份。<see cref="Browse"/> 又多带标签、图片比例和子项数，预览用不上；
    /// 这里只点预览资料行要的几样。关联预告的数量与远程地址在 BaseItemDto 上，不列进 <c>Fields</c>。
    /// </summary>
    public const string Preview =
        "Overview,ProductionYear,PremiereDate,EndDate,Status,Genres,CommunityRating,OfficialRating";

    /// <summary>
    /// Adds the media sources needed to build a stream URL and list tracks, plus the chapter
    /// markers the seek bar previews.
    /// <para>
    /// <c>Studios</c> and <c>EndDate</c> are the facts line's 「TBS」 and its 「2016 – 2018」. Both are
    /// gated: a request that does not name them gets the item back with an empty studio list and no
    /// end date at all, whatever the server actually holds — which is why they are spelled out here
    /// rather than assumed to ride along with the rest of the item.
    /// </para>
    /// <para>
    /// <c>CriticRating</c> and <c>ProviderIds</c> are the 详情评分 pair: the first is the only rating
    /// on an Emby item that is independent of <c>CommunityRating</c> (so it is what the score falls back to
    /// when the server holds no community rating, see <c>ItemScore</c>), and the second is the only thing that
    /// says which scraper this item was matched against. Both are named here rather than assumed — and naming a field
    /// the server's own <c>Options</c> list does not enumerate is safe, which this line already demonstrates:
    /// eight of the names in it (ProductionYear, PremiereDate, EndDate, ChildCount, Tags, MediaSources,
    /// OfficialRating, CommunityRating) are not on that list either, and this client has always worked.
    /// </para>
    /// <para>
    /// <see cref="Browse"/> requests the community score for hover previews; critic scores and provider
    /// identities remain detail-only.
    /// </para>
    /// </summary>
    public const string Detail =
        "PrimaryImageAspectRatio,Overview,ProductionYear,PremiereDate,EndDate,Status,ChildCount,DateCreated,Genres,Tags,Studios,MediaSources,Path,OfficialRating,CommunityRating,CriticRating,ProviderIds,ParentId,Chapters";

    /// <summary>
    /// 只要「这个条目背后是哪个文件」—— 下载到设备和搜索字幕都只需要这一样。
    /// <para>
    /// 单独一份而不是借 <see cref="Detail"/>：下载一整部剧要一次问回二十几集，而 <see cref="Detail"/> 里的
    /// 章节表能把那一趟的响应撑到几百 KB，其中没有一个字节用得上。
    /// </para>
    /// </summary>
    public const string Files = "MediaSources,Path";

    /// <summary>
    /// 卡片菜单「媒体信息」弹窗按需补读的那一趟：只要媒体信息表要的几样。
    /// <para>
    /// 比 <see cref="Detail"/> 少了章节表、演职员和图片比例，实测单项约 1.7KB；列表 DTO 不带
    /// <c>MediaSources</c>/<c>Path</c>，硬塞进列表会让首屏多出约 200KB（见差距矩阵 §5.2），所以只在
    /// 用户真的点开弹窗时问这一趟。带上 <c>Tags</c> 是因为表里最后一行「标签」要它。
    /// </para>
    /// </summary>
    public const string MediaInfo = "MediaSources,Path,Tags";

    /// <summary>
    /// 人物详情：出生/逝世、出生地、简介和刮削源标识。出生日期在 Emby 上也叫 <c>PremiereDate</c>，
    /// 出生地是 <c>ProductionLocations</c>（Jellyfin 的 TMDB 人物提供器把 PlaceOfBirth 放在这里）。
    /// 不点名的请求拿回来的 Person 没有这几项，屏上就只剩一个名字。
    /// </summary>
    public const string Person = "Overview,PremiereDate,EndDate,ProductionLocations,ProviderIds";

    /// <summary>
    /// 人物作品：比 <see cref="Browse"/> 多一个 <c>People</c>，影视作品那一行要读这个人在该条目上的
    /// 角色名。只给人物页的影视作品查询用，媒体库网格不付这份代价。
    /// </summary>
    public const string Credits = Browse + ",People";
}

/// <summary>
/// A browse/search request. Kept as a value object with a testable
/// <see cref="ToQueryString"/> so paging and filter combinations can be asserted
/// without a server.
/// </summary>
public sealed class ItemQuery
{
    public string? ParentId { get; init; }

    /// <summary>
    /// Local routing hint for backends whose library sections and media containers share numeric IDs.
    /// Never sent to Emby/Jellyfin; the server's own ParentId/ArtistIds remain their query contract.
    /// </summary>
    public string? ParentItemType { get; init; }
    /// <summary>音乐艺术家关联的曲目/专辑查询，ID 属于当前服务器。</summary>
    public IReadOnlyList<string> ArtistIds { get; init; } = [];

    public string? SearchTerm { get; init; }

    public bool Recursive { get; init; }

    public IReadOnlyList<string> IncludeItemTypes { get; init; } = [];

    public string Fields { get; init; } = EmbyFields.Browse;

    /// <summary>
    /// 媒体库设置里的「将项目分组到合集中」，发 <c>GroupItemsIntoCollections</c>。
    /// <para>
    /// 只有媒体库那一面墙谈这件事：搜索、演职人员、继续观看都不是「某个库里的条目」，
    /// 服务器那几条接口也不声明这个参数，所以是 <see langword="bool"/>? 而不是布尔 —— null 就是不谈。
    /// 网页端对每一面库墙都显式发这个键（默认 true），这里照做：不发的话服务器的默认值与开关上的字
    /// 是两回事，用户勾了「分组」却看不到合集就是从这里来的。
    /// </para>
    /// </summary>
    public bool? GroupItemsIntoCollections { get; init; }

    public string SortBy { get; init; } = EmbySortBy.Name;

    public bool Descending { get; init; }

    public int StartIndex { get; init; }

    public int Limit { get; init; } = 100;

    /// <summary>null = no filter, true = only watched, false = only unwatched.</summary>
    public bool? IsPlayed { get; init; }

    /// <summary>收藏页的固定条件，不受工具栏清除筛选影响。</summary>
    public bool IsFavorite { get; init; }

    /// <summary>
    /// true = 只收<b>有播放进度</b>的，作为 <c>Filters=IsResumable</c> 发出去 —— 和筛选面板里那颗
    /// 「可继续播放」（<see cref="EmbyFilterBy"/> 里 id <c>resumable</c> 那一格）是同一个词，出处也是同一份
    /// 服务器的 OpenAPI 文档。
    /// <para>
    /// Emby 没有「不可续播」的反向值，所以它是 <see langword="bool"/> 而不是可空：false 就是不发这一条，
    /// 与「没有这个概念」同义。它和 <see cref="IsPlayed"/> 一样占 <c>Filters</c> 键，多个值由
    /// <see cref="Filtering"/> 按键分组、逗号连接 —— 面板再勾一颗「收藏」就是
    /// <c>Filters=IsResumable,IsFavorite</c>，Emby 认逗号分隔的这一键。
    /// </para>
    /// <para>
    /// 2026-09-14「继续观看里面为什么里面东西那么多」：那一页从前用 <see cref="IsPlayed"/>=false
    /// （<c>IsUnplayed</c>）装「没看完的」，把一部都没开过头的也装了进来 —— 一整面墙。当时的那一页因此改成了
    /// 「有播放进度」这一条。
    /// </para>
    /// <para>
    /// 2026-09-22 更正：这一条和 Emby 那条 Resume 接口（<c>EmbyClient.QueryResumeAsync</c>）并不是一回事 ——
    /// 它只问「有没有播放进度」，不问「标没标已看」「有没有被移出继续观看」。同一天实测：本接口给 9 条、
    /// 那条接口给 1 条。继续观看那一页因此改问那条接口本身，这一条如今只剩筛选面板上「可继续播放」那一格
    /// 在用。
    /// </para>
    /// </summary>
    public bool IsResumable { get; init; }

    public string? Genre { get; init; }

    /// <summary>
    /// 类型下钻的固定 id（<c>GenreIds</c>）。网页端点进一个 Genre 条目发的是 <c>GenreIds=item.Id</c>
    /// （<c>listcontroller.js</c> 的 <c>getBaseQuery</c>：<c>fields.GenreIds=item.Id</c>），不是名称。
    /// 有它就不发 <see cref="Genre"/>；没有 id 的旧入口（跨库题材页、旧存档）仍退回名称键。
    /// </summary>
    public string? GenreId { get; init; }

    /// <summary>Fixed studio identity of a drill-down, not a removable toolbar filter.</summary>
    public string? Studio { get; init; }

    /// <summary>工作室下钻的固定 id（<c>StudioIds</c>）；无 id 时退回 <see cref="Studio"/> 名称键。</summary>
    public string? StudioId { get; init; }

    /// <summary>
    /// <c>ExcludeLocationTypes</c>：Emby 集页（itemType Episode）固定发 <c>Virtual</c>
    /// （<c>modules/tabbedview/videostab.js</c> 的 <c>getBaseQuery</c>），把虚拟条目排除在集列表之外。
    /// </summary>
    public string? ExcludeLocationTypes { get; init; }

    /// <summary>
    /// <c>MinPremiereDate</c>：预告片签（<c>videos/trailers.js</c> 的 <c>TrailersTab.getBaseQuery</c>）
    /// 只问近 180 天首映的预告片，值是 ISO 8601 时间戳。
    /// </summary>
    public string? MinPremiereDate { get; init; }

    /// <summary>
    /// One credited person, for 「这个人还演过什么」. Sent as Emby's <c>PersonIds</c>.
    /// <para>
    /// Singular, and named for the one value it carries rather than for the parameter it becomes. The
    /// server's own openapi.json describes this key as 「only those containing the specified person」 and,
    /// alone among the list-shaped keys declared beside it, names no delimiter — <c>PersonTypes</c> says
    /// comma and <c>Studios</c> says pipe, this one says nothing. Guessing wrong would not fail: Emby
    /// drops a query value it cannot parse and answers with the whole library, so a cast card would open
    /// onto every film on the server under one actor's name. One id needs no delimiter, and one id is
    /// what a cast card is.
    /// </para>
    /// </summary>
    public string? PersonId { get; init; }

    /// <summary>
    /// 人物的哪一种署名：<c>Actor</c>、<c>Director</c>…，和 <see cref="PersonId"/> 一起发给
    /// <c>PersonTypes</c>。服务器把这一位定义成逗号分隔的列表；人物页按职务一组一组问，所以这里
    /// 通常只有一项。<see cref="PersonId"/> 为空时它没有意义，也不会发出去。
    /// </summary>
    public IReadOnlyList<string> PersonTypes { get; init; } = [];

    /// <summary>Fixed local Plex tag identity of a drill-down, independent of removable toolbar filters.</summary>
    public PlexBrowseRelation? PlexRelation { get; init; }

    /// <summary>
    /// 需求 5：the filter panel's selection, or null for none. Merged with <see cref="IsPlayed"/> and
    /// <see cref="Genre"/> rather than sent alongside them: those two already occupy <c>Filters</c> and
    /// <c>Genres</c>, and a query string with the same key twice is a query where Emby reads one of them
    /// and drops the other.
    /// </summary>
    public ItemFilters? Filters { get; init; }

    /// <summary>
    /// 飞牛媒体库筛选面板的选择。飞牛那套标签（分辨率、动态范围、音频规格、地区、年代、匹配状态）
    /// 与 Emby 的 <see cref="Filters"/> 不是同一组词，单独一格交给 <c>FnNasMediaAdapter</c> 拼进
    /// <c>item/list</c> 的 <c>tags</c>；其他后端不读它。
    /// </summary>
    public FnNasFilterSelection? FnNasFilters { get; set; }

    /// <summary>Plex's section-scoped native selection, validated against its server directory.</summary>
    public PlexFilterSelection? PlexFilters { get; set; }
    public string? PlexSortKey { get; set; }

    /// <summary>
    /// 飞牛文件夹下钻页：<see cref="ParentId"/> 是文件夹本身，<c>item/list</c> 发 <c>parent_guid</c>
    /// 取直接子项；库根仍发 <c>ancestor_guid</c>（官方 0.9.8 的两种问法）。
    /// </summary>
    public bool FnNasDirectChildren { get; init; }

    /// <summary>
    /// 飞牛当前查询属于「其他」库（<c>homevideos</c>）：适配器据此给结果条目打上官方菜单所需的
    /// 库分类上下文（<see cref="EmbyItem.FnNasOtherLibrary"/> 与 <see cref="EmbyItem.FnNasDeleteBlocked"/>）。
    /// </summary>
    public bool FnNasOtherLibrary { get; init; }

    /// <summary>"Video" restricts a recursive search to things that can actually be played.</summary>
    public string? MediaTypes { get; init; }

    /// <summary>
    /// 字母跳转：<c>NameStartsWithOrGreater</c>, the letter bar's query. Null for the normal browse.
    /// <para>
    /// Only ever used with <see cref="Limit"/> 0 and no <see cref="Fields"/> — the answer wanted is a
    /// count, not rows — so it never appears in a paged query. Its own property rather than a
    /// string-typed flag because the server drops an empty value silently and 「jump to the empty
    /// string」 must not be expressible.
    /// </para>
    /// </summary>
    public string? NameStartsWith { get; init; }

    /// <summary>
    /// Jellyfin 字母条的精准筛选：只留名字**以这个前缀开头**的条目（发给服务器叫 <c>NameStartsWith</c>）。
    /// 与 <see cref="NameStartsWith"/> 不是一回事 —— 那一个发给服务器时叫 <c>NameStartsWithOrGreater</c>，
    /// 是 Emby 网页端「从这里往后」的跳转定位，不是筛选。
    /// <para>
    /// Jellyfin Web 10.10.7（<c>src/controllers/movies/movies.js</c> 的 <c>alphavaluechanged</c> 处理、
    /// <c>src/controllers/list.js</c> 的 <c>modifyQueryWithFilters</c>）点一格字母就把值写进查询的
    /// <c>NameStartsWith</c>，列表整份重查；<c>#</c> 那一格写 <see cref="NameBefore"/>。所以这一格进的是
    /// 分页查询本身，不是 <see cref="Limit"/> 0 的计数趟。
    /// </para>
    /// </summary>
    public string? NamePrefix { get; set; }

    /// <summary>
    /// Jellyfin 的 <c>NameLessThan</c>：字母条 <c>#</c> 那一格的筛选值（网页端固定写 <c>'A'</c>，
    /// 见 <c>movies.js</c> / <c>list.js</c> 的 <c>if (newValue === '#')</c> 分支）。只与
    /// <see cref="NamePrefix"/> 二选一，不单独出现在别的查询里。
    /// </summary>
    public string? NameBefore { get; set; }

    /// <summary>
    /// Jellyfin 10.x 剧集筛选的默认口径：没勾「未播出的剧集」时显式发 <c>IsVirtualUnaired=false</c>
    /// （10.10 filterdialog.js）；12.x 的参数表已删除它，<see cref="EmbyClient"/> 在 12 路由上移除。
    /// null = 不发，其他服务器始终为 null。
    /// </summary>
    public bool? IsVirtualUnaired { get; set; }

    public static ItemQuery Children(string parentId, int startIndex, int limit, string sortBy, bool descending) => new()
    {
        ParentId = parentId,
        StartIndex = startIndex,
        Limit = limit,
        SortBy = sortBy,
        Descending = descending
    };

    /// <summary>入口探测与收藏列表共用类型范围，包含可单独收藏的季、单集和合集。</summary>
    public static ItemQuery Favorites(int startIndex, int limit, string sortBy = EmbySortBy.Name,
        bool descending = false, ItemFilters? filters = null) => new()
        {
            Recursive = true,
            IsFavorite = true,
            IncludeItemTypes = [.. SweptTypes, EmbyItemType.Season, EmbyItemType.BoxSet,
                EmbyItemType.Folder, EmbyItemType.Playlist, EmbyItemType.Trailer],
            StartIndex = startIndex,
            Limit = limit,
            SortBy = sortBy,
            Descending = descending,
            Filters = filters
        };

    /// <summary>
    /// Emby 主页「接下来看」那一排点进去的那张网格。判据是「这部剧一集都没看过」—— Emby 的 NextUp 语义落到通用
    /// 查询上就是 <see cref="IsPlayed"/>=false（<c>Filters=IsUnplayed</c>）加一份把单集排除掉的类型名单：一集
    /// 继承整部剧的已看状态，单集留在名单里，一部看了一半的剧也会满足「没看完」，那一页就和「继续观看」长成
    /// 同一页了。
    /// <para>
    /// 2026-09-14 从当初那个 Resume 工厂里拆出来的另一半（那个工厂 2026-09-22 已删：继续观看那一页改问服务器
    /// 那条 Resume 接口本身，见 <c>EmbyClient.QueryResumeAsync</c>）：那一页的判据从「没看完」换成了「有播放
    /// 进度」，而这一页的语义本来就不该跟着变 —— 两页问的是两个问题，共用一个工厂只会让改其中一个的时候悄悄
    /// 动了另一个。
    /// </para>
    /// <para>
    /// 2026-11-03 起这只服务 Emby：Jellyfin 的「接下来看」页照网页端改问 <c>Shows/NextUp</c> 本身（逐集列下一集，
    /// 见 <c>EmbyClient.QueryNextUpAsync</c> 与 <c>LibraryViewModel.IsJellyfinNextUpPage</c>），原来记在这里的
    /// 「一排 N 项、进去 M 项」隐患在 Jellyfin 上就此消除。Emby 仍走通用查询，两边语义不同是有意的。
    /// </para>
    /// </summary>
    /// <param name="types">这一页认哪几种条目类型；<c>LibraryViewModel.BuildQuery</c> 递的是
    /// <c>[Series, Movie, Video]</c>，理由见上面那段。</param>
    public static ItemQuery NextUp(
        int startIndex,
        int limit,
        string sortBy,
        bool descending,
        ItemFilters? filters,
        IReadOnlyList<string> types) => new()
        {
            Recursive = true,
            IsPlayed = false,
            IncludeItemTypes = types,
            MediaTypes = "Video",
            SortBy = sortBy,
            Descending = descending,
            StartIndex = startIndex,
            Limit = limit,
            Filters = filters
        };

    /// <summary>
    /// The item types a library kind flattens to, or empty when it has to be browsed folder by folder.
    /// <para>
    /// A movies library whose files sit in sub-directories answers a plain child query with those
    /// directories, so a grid built from it shows a folder's name and no cover art where each film
    /// should be. Emby's own clients ask a library root recursively for the types it exists to hold;
    /// only the levels below it are browsed as folders.
    /// </para>
    /// <para>
    /// <see cref="EmbyItemType.Video"/> is in the list on purpose: a file Emby could not match to
    /// anything is typed Video, not Movie, and those are exactly the items whose name is still a
    /// release filename. Dropping them from the grid would hide the very thing worth fixing.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> FlattenedTypes(string? collectionType) => collectionType switch
    {
        "movies" => [EmbyItemType.Movie, EmbyItemType.Video, EmbyItemType.BoxSet],
        "tvshows" => [EmbyItemType.Series, EmbyItemType.Video],
        "mixed" => [EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Video],
        "musicvideos" => [EmbyItemType.MusicVideo],
        "trailers" => ["Trailer"],
        _ => []
    };

    /// <summary>
    /// The types a whole-server sweep is allowed to come back with — 搜索 and 演职人员, which are the only
    /// two queries that span every library at once. Neither has a <c>ParentId</c>, so neither can lean on a
    /// collection type to say what it should be finding; both have to name the types outright, and there is
    /// no reason for the two answers to differ.
    /// <para>
    /// <see cref="EmbyItemType.Episode"/> is included deliberately. A guest star is credited on the
    /// episodes they appear in and often not on the series at all, so dropping episodes would answer 「没有
    /// 内容」 for precisely the people whose credits are the most interesting to follow.
    /// </para>
    /// <para>
    /// <see cref="EmbyItemType.MusicVideo"/> is deliberately absent, and this is the half that was wrong
    /// until 2026-09-05. <see cref="EmbyItemType.IsMusic"/> counts it as music, and the shell hides music
    /// everywhere it can be reached — music libraries never enter the navigation pane, and the home rows
    /// drop their music items. A sweep is the one query with no library to be filtered by, so asking for
    /// the type here was the single path by which a card the shell is built to hide could still land on
    /// screen: a person with a music-video credit got one in their grid. A test pins this list against
    /// <see cref="EmbyItemType.IsMusic"/> rather than against a second copy of the four names — put a
    /// hidden type back in and it goes red, which is the moment somebody should think about it.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> SweptTypes { get; } =
    [
        EmbyItemType.Movie,
        EmbyItemType.Series,
        EmbyItemType.Episode,
        EmbyItemType.Video
    ];

    public (string Key, string? Value)[] ToParameters() => BuildParameters(Fields, StartIndex, Limit, NameStartsWith);

    // 字母计数沿用列表的全部条件，只替换返回字段、分页和首字下界。
    internal (string Key, string? Value)[] AlphaCountParameters(string? from) => BuildParameters("", 0, 0, from);

    private (string Key, string? Value)[] BuildParameters(string fields, int start, int limit, string? from)
    {
        var parameters = new List<(string, string?)>(16)
        {
            ("Fields", fields),
            ("StartIndex", start.ToString()),
            ("Limit", limit.ToString()),
            ("Recursive", Recursive ? "true" : "false")
        };

        if (!string.IsNullOrWhiteSpace(SortBy))
        {
            parameters.Add(("SortBy", SortBy));
            parameters.Add(("SortOrder", Descending ? "Descending" : "Ascending"));
        }

        if (!string.IsNullOrWhiteSpace(ParentId)) parameters.Add(("ParentId", ParentId));
        if (GroupItemsIntoCollections is { } group) parameters.Add(("GroupItemsIntoCollections", group ? "true" : "false"));
        if (!string.IsNullOrWhiteSpace(SearchTerm)) parameters.Add(("SearchTerm", SearchTerm!.Trim()));
        if (!string.IsNullOrWhiteSpace(PersonId)) parameters.Add(("PersonIds", PersonId!.Trim()));
        // 只有真的带着人物 id 时 PersonTypes 才有意义；没有 id 的一份类型列表会被服务器当成
        // 「这一页只要这几种署名」，于是演职人员原来那一格会答出半个库。服务器自己规定的是逗号。
        if (!string.IsNullOrWhiteSpace(PersonId) && PersonTypes.Count > 0)
            parameters.Add(("PersonTypes", string.Join(',', PersonTypes)));
        if (ArtistIds.Count > 0) parameters.Add(("ArtistIds", string.Join(',', ArtistIds)));
        if (IncludeItemTypes.Count > 0) parameters.Add(("IncludeItemTypes", string.Join(',', IncludeItemTypes)));
        if (!string.IsNullOrWhiteSpace(MediaTypes)) parameters.Add(("MediaTypes", MediaTypes));
        if (!string.IsNullOrWhiteSpace(ExcludeLocationTypes)) parameters.Add(("ExcludeLocationTypes", ExcludeLocationTypes));
        if (!string.IsNullOrWhiteSpace(MinPremiereDate)) parameters.Add(("MinPremiereDate", MinPremiereDate));
        if (!string.IsNullOrWhiteSpace(from)) parameters.Add(("NameStartsWithOrGreater", from.Trim()));
        if (!string.IsNullOrWhiteSpace(NamePrefix)) parameters.Add(("NameStartsWith", NamePrefix!.Trim()));
        if (!string.IsNullOrWhiteSpace(NameBefore)) parameters.Add(("NameLessThan", NameBefore!.Trim()));
        if (IsVirtualUnaired is { } virtualUnaired)
            parameters.Add((EmbyFilterBy.Keys.IsVirtualUnaired, virtualUnaired ? "true" : "false"));

        foreach (var filter in Filtering()) parameters.Add(filter);

        return [.. parameters];
    }

    /// <summary>
    /// The filtering parameters, one entry per key.
    /// <para>
    /// Several filters share a key — the four 状态 options are all <c>Filters</c>, the four disc types
    /// all <c>VideoTypes</c> — and Emby wants them as one parameter holding a delimited list. Which
    /// delimiter is per key and not negotiable: see <see cref="EmbyFilterBy.Delimiter"/>.
    /// </para>
    /// <para>
    /// A key that takes only one value keeps the first, which is catalogue order and therefore stable.
    /// That case only arises from a contradiction the panel prevents (高清 and 标清 are mutually
    /// exclusive) and settings.json could still contain from an older build, where answering 高清 is a
    /// better failure than sending <c>IsHD=true,false</c> for the server to reject.
    /// </para>
    /// </summary>
    private IEnumerable<(string Key, string? Value)> Filtering()
    {
        var pairs = new List<(string Key, string Value)>(8);

        if (IsPlayed is { } played) pairs.Add((EmbyFilterBy.Keys.Filters, played ? "IsPlayed" : "IsUnplayed"));
        if (IsResumable) pairs.Add((EmbyFilterBy.Keys.Filters, "IsResumable"));
        if (IsFavorite) pairs.Add((EmbyFilterBy.Keys.Filters, "IsFavorite"));
        if (!string.IsNullOrWhiteSpace(GenreId)) pairs.Add((EmbyFilterBy.Keys.GenreIds, GenreId!.Trim()));
        else if (!string.IsNullOrWhiteSpace(Genre)) pairs.Add((EmbyFilterBy.Keys.Genres, Genre!.Trim()));
        if (!string.IsNullOrWhiteSpace(StudioId)) pairs.Add((EmbyFilterBy.Keys.StudioIds, StudioId!.Trim()));
        else if (!string.IsNullOrWhiteSpace(Studio)) pairs.Add((EmbyFilterBy.Keys.Studios, Studio.Trim()));
        if (Filters is not null) pairs.AddRange(Filters.Contributions());

        // GroupBy yields groups in the order their keys were first seen, so the query string stays the
        // same from one call to the next.
        foreach (var group in pairs.GroupBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var values = group.Select(pair => pair.Value).Distinct(StringComparer.Ordinal).ToList();
            var delimiter = EmbyFilterBy.Delimiter(group.Key);

            yield return (group.Key, delimiter is null ? values[0] : string.Join(delimiter, values));
        }
    }

    public string ToQueryString()
    {
        var pairs = ToParameters()
            .Where(pair => pair.Value is not null)
            .Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value!)}");
        return string.Join('&', pairs);
    }
}
