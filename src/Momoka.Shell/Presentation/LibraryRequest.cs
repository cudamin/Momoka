using Momoka.Emby;
using Momoka.Media;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Presentation;

/// <summary>
/// Everything <see cref="LibraryPage"/> needs to show one grid. A library root, a folder, a season and
/// a set of search results differ only in the fields below, which is why there is one page and not
/// four.
/// <para>
/// It carries the container and the shell rather than letting the page reach for a static: a page that
/// can only work when a particular global happens to be set is a page that cannot be tested, and the
/// second window this app will eventually want would silently share the first one's session.
/// </para>
/// </summary>
internal sealed record LibraryRequest
{
    /// <summary>
    /// Where <see cref="LibraryPage.OnNavigatedTo"/> gets its services. The page resolves the four it
    /// needs in that one block and keeps them in fields; nothing else on the page or in its view model
    /// ever sees the container.
    /// </summary>
    public required IServiceProvider Services { get; init; }

    public required string Title { get; init; }

    /// <summary>The navigation pane's tag, so its highlight can be restored. Empty for a drill-down.</summary>
    public string Tag { get; init; } = "";

    public string? ParentId { get; init; }

    /// <summary>限定来源；为空时搜索、收藏和主页清单聚合全部在线账号。</summary>
    public EmbySessionScope? Source { get; init; }

    /// <summary>
    /// Emby's own collection type for a library root ("movies", "tvshows", "mixed"). What decides whether
    /// the query is recursive: see <see cref="ItemQuery.FlattenedTypes"/>.
    /// </summary>
    public string? CollectionType { get; init; }

    /// <summary>
    /// 飞牛「其他」库上下文：库根来自库卡的分类，文件夹下钻由 <see cref="Child"/> 一路带下去。
    /// 只影响飞牛菜单的 canRescrap/canDelete 判据，不改变 Emby/Jellyfin 的查询形状。
    /// </summary>
    public bool FnNasOtherLibrary { get; init; }

    /// <summary>
    /// 库根条目的 <c>Subviews</c>（Emby 4.10.3.0）。网页端的签单由它开关（<c>tv/tv.js</c> 的
    /// <c>TVView.getTabs</c>、<c>videos/videos.js</c> 的 <c>HomeVideosView.getTabs</c>）：
    /// 电视剧库带 <c>collections</c> 才有「合集」，混合内容库带 <c>playlists</c> 才有「播放列表」。
    /// </summary>
    public IReadOnlyList<string>? Subviews { get; init; }

    public string? MusicContainerType { get; init; }
    public string? MusicRootId { get; init; }

    // Navigation history retains the section and its scoped genre/studio drill-down.
    public LibrarySection Section { get; set; }

    public string? BrowseGroup { get; set; }

    /// <summary>
    /// 类型 / 播出平台索引下钻那一格条目自己的 id。Emby 网页端的 <c>getBaseQuery</c> 对 Genre / Studio
    /// 条目发 <c>GenreIds=item.Id</c> / <c>StudioIds=item.Id</c>；没有 id 时退回 <see cref="BrowseGroup"/> 名称键。
    /// </summary>
    public string? BrowseGroupId { get; set; }

    internal string? AlphaPrefix { get; set; }

    public string? SearchTerm { get; set; }

    public LibrarySearchCategory SearchCategory { get; set; }

    /// <summary>搜索页返回时的显示状态；结果快照不含页面和图片资源。</summary>
    public int SearchSource { get; set; }
    public double MoviePilotScrollOffset { get; set; }
    public ViewModels.MoviePilotSearchSnapshot? MoviePilotSearch { get; set; }

    /// <summary>
    /// 从订阅详情「搜索资源」跳来时置真：MoviePilot 资源这一格一进来就用 <see cref="SearchTerm"/> 真搜一次，
    /// 而不是先摆本次运行里保存的上一批结果。
    /// </summary>
    public bool MoviePilotResourceSearchNow { get; set; }
    public (string Type, int? Season, int? Episode)? MoviePilotSubtitleMatch { get; set; }

    /// <summary>
    /// 详情页带入的完整检索身份与方式。资源或字幕面板消费后清空，返回时不会重复发起详情查询。
    /// </summary>
    public MoviePilot.MoviePilotDetailSearch? MoviePilotDetailSearch { get; set; }

    public double ScrollOffset { get; set; }

    public int LoadedCount { get; set; }

    // 返回时先按上次的目录还原自动类型和排序，后台仍会重读目录。
    internal (SnapshotSource Source, long Revision, Plex.PlexLibraryCatalog Catalog)? PlexReturnCatalog { get; set; }

    /// <summary>Scroll anchor belongs to this exact source/query generation, never to a new sort or login.</summary>
    public string? AnchorQueryKey { get; set; }
    public int AnchorIndex { get; set; } = -1;
    public string? AnchorIdentityKey { get; set; }
    public double AnchorY { get; set; }
    public int AnchorColumns { get; set; } = 1;
    internal (string Identity, bool Keyboard)? OpenedCard { get; set; }

    /// <summary>标题栏收藏页筛选的账号；null 为全部在线账号。随返回栈保留，重新进入时仍看同一个账号。</summary>
    public string? FavoriteAccountKey { get; set; }

    /// <summary>
    /// Whether this grid is the search page, which is a different question from whether it has anything
    /// to search for: the page opens with an empty box and nothing on it, and 「no term」 has to stay
    /// distinguishable from 「not a search」. Sent as a query, an empty term would fall through to the
    /// folder branch with no parent, and the server answers that with its whole library root.
    /// </summary>
    public bool IsSearch => SearchTerm is not null;

    public bool IsFavorites => Tag == FavoritesTag;

    public const string FavoritesTag = "favorites";

    /// <summary>
    /// 侧栏 / 主页目录里的一个媒体库根。库根条目的 <c>Subviews</c> 一并带上：分区签由它开关（见 <see cref="Subviews"/>）。
    /// <paramref name="source"/> 是目录项所属的在线来源（聚合时按来源提交）。
    /// </summary>
    public static LibraryRequest ForLibrary(IServiceProvider services, EmbyItem view, string tag, EmbySessionScope? source) => new()
    {
        Services = services,
        Title = view.Name,
        Tag = tag,
        ParentId = view.Id,
        Source = source,
        CollectionType = view.CollectionType,
        FnNasOtherLibrary = view.FnNasOtherLibrary,
        Subviews = view.Subviews is { Count: > 0 } subviews ? [.. subviews] : null
    };

    public static LibraryRequest Favorites(IServiceProvider services) => new()
    {
        Services = services,
        Title = UiText.Translate("收藏"),
        Tag = FavoritesTag
    };

    /// <summary>
    /// 按类型浏览的那一格：详情页上那一行类型点一个就到这儿。<see cref="ParentId"/> 是空的 —— 一个类型不是
    /// 一个文件夹，它横跨这个账号能看的所有媒体库，所以查询是全库递归加一个 <c>Genres</c>
    /// （见 <c>ItemQuery.Genre</c>）。
    /// </summary>
    public string? Genre { get; init; }

    /// <summary>
    /// 演职人员：whose credits this grid lists, or null for every other kind of grid. Set only by
    /// <see cref="ForPerson"/>; see <see cref="ItemQuery.PersonId"/> for why it is one id and not a list.
    /// </summary>
    public string? PersonId { get; init; }

    /// <summary>
    /// 人物作品里只看哪一种署名（<c>Actor</c>、<c>Director</c>…）。人物页的影视作品分组点「查看全部」
    /// 时带上它，这一格就只列这一组；不从人物页进来时为空，媒体库网格照旧什么都不加。
    /// </summary>
    public string? PersonType { get; init; }

    public PlexBrowseRelation? PlexRelation { get; init; }

    /// <summary>
    /// 主页某一排点进来的那一页，装的是那一排自己的清单（2026-09-14「新增点击图中红框的标题可以进入对应的
    /// 页面」）。空的时候就是别的四种网格。
    /// <para>
    /// 它属于这一格的理由和 <see cref="Genre"/> 一样：不是文件夹、没有父目录，装的是一句查询的结果。放在这里
    /// 而不是再开一个请求类型，是因为这一页要的东西（排序菜单、筛选面板、三种视图形状、翻页、字母条）别的网格
    /// 全都要 —— 换一个类型就得把那些再写一遍。
    /// </para>
    /// </summary>
    public HomeLayout.HomeRowTarget? Row { get; init; }

    /// <summary>
    /// The item type whose children this grid lists, when it is a drill-down. Null for a library root
    /// and for a search. What tells the sort menu that these rows are seasons or episodes, which
    /// decides both the default order and which keys are worth offering.
    /// </summary>
    public string? ParentType { get; init; }

    /// <summary>Which kind of row this grid holds; see <see cref="EmbySortPreset"/>.</summary>
    public string? SortPreset => CollectionType is not null ? EmbySortPreset.ForCollection(CollectionType)
        : ParentId is not null ? EmbySortPreset.ForChildrenOf(ParentType)
        : null;

    /// <summary>
    /// 页头场记板最上面那行代号 —— 见 <see cref="PageSlate"/>。
    /// <para>
    /// 这一页是五种网格合一的，标题只写「这一格叫什么」（库名、文件夹名、人名、搜索词），代号补的是
    /// 「这一格是什么」。所以它按上面那几个字段一路问下去，而不是写一个常量：往剧里点进去列的是季、
    /// 往季里点进去列的是集，页头因此会说出你正站在树的哪一层，这是标题给不了的一句话。
    /// </para>
    /// </summary>
    public string Eyebrow => IsSearch ? "SEARCH"
        : IsFavorites ? "FAVORITES"
        : PlexRelation is { Field: "genre" } ? "GENRE · PLEX"
        : PlexRelation is not null ? "CREDITS · PLEX"
        : PersonId is not null ? "CREDITS"
        : Genre is not null ? "GENRE"
        : Row is not null ? "CONTINUE"
        : CollectionType is not null ? "LIBRARY"
        : ParentType switch
        {
            "Series" => "SEASONS",
            "Season" => "EPISODES",
            "BoxSet" => "COLLECTION",
            "Playlist" => "PLAYLIST",
            _ => "FOLDER"
        };

    /// <summary>
    /// The request for opening one of this page's own items. Deliberately drops
    /// <see cref="CollectionType"/> and <see cref="Tag"/>: below a library root the folder tree is
    /// what the user is walking, and it is no longer any single pane entry's destination.
    /// </summary>
    public LibraryRequest Child(EmbyItem item) => For(Services, item) with
    {
        Source = item.Source ?? Source,
        FnNasOtherLibrary = item.FnNasOtherLibrary || FnNasOtherLibrary
    };

    /// <summary>
    /// The same thing for a caller that has no request of its own to descend from — the home page, and
    /// the context menu, which both open items without being a grid.
    /// </summary>
    public static LibraryRequest For(IServiceProvider services, EmbyItem item) => new()
    {
        Services = services,
        Title = item.Name,
        Source = item.Source,
        ParentId = item.Id,
        ParentType = item.Type,
        FnNasOtherLibrary = item.FnNasOtherLibrary
    };

    /// <summary>
    /// The search page. The same grid as every other one — sort, filters, view shapes, paging and the
    /// letter bar all come along — which is why searching is a request and not a page of its own.
    /// </summary>
    /// <param name="term">
    /// What to look for, or empty for the page the 搜索 button opens: a box waiting to be typed in.
    /// </param>
    public static LibraryRequest Search(IServiceProvider services, string term = "") => new()
    {
        Services = services,
        Title = SearchTitle(term),
        Tag = SearchTag,
        SearchTerm = term
    };

    /// <summary>
    /// What the search page is called, for whichever term it is showing. One rule and two callers: the
    /// request above, and the box on the page — which retitles itself in place rather than navigating.
    /// </summary>
    public static string SearchTitle(string term) => term.Length == 0 ? UiText.Translate("搜索") : UiText.Format("搜索：{0}", term);

    /// <summary>The pane tag the search page carries. No pane entry points at it; the title bar does.</summary>
    public const string SearchTag = "search";

    /// <summary>
    /// One person's credits, for a portrait tapped on the 详情页's 演职人员 shelf.
    /// <para>
    /// Not <see cref="For"/> with the person's id as the parent, which is the obvious thing and answers an
    /// empty grid: a person is not a folder and has no children. Emby relates people to items by a
    /// separate query parameter, which is what <see cref="PersonId"/> becomes.
    /// </para>
    /// </summary>
    public static LibraryRequest ForPerson(IServiceProvider services, EmbyItem person, string? personType = null) => new()
    {
        Services = services,
        Title = personType is { Length: > 0 } type
            ? $"{person.Name} · {PersonDetail.CreditLabel(type)}"
            : person.Name,
        Source = person.Source,
        PersonId = person.Id,
        PersonType = personType
    };

    public static LibraryRequest ForPlexRelation(IServiceProvider services, EmbyItem item) => new()
    {
        Services = services,
        Title = item.Name + " · 来源库 " + item.PlexRelation!.SectionId,
        Source = item.Source,
        ParentId = item.PlexRelation.SectionId,
        PlexRelation = item.PlexRelation
    };

    /// <summary>
    /// 按类型浏览，见 <see cref="Genre"/>。标题就是那个类型自己 —— 页头那行代号已经说了这是个类型
    /// （GENRE），标题再写一遍「类型：动画」就是同一句话说两遍。
    /// </summary>
    public static LibraryRequest ForGenre(IServiceProvider services, string genre, EmbySessionScope? source = null) => new()
    {
        Services = services,
        Title = genre.Trim(),
        Source = source,
        Genre = genre.Trim()
    };

    /// <summary>
    /// 主页某一排点进来的那一页 —— 见 <see cref="Row"/>。标题直接借版面那一句（「继续观看」），
    /// 它是这一排唯一说得清自己叫什么的地方。
    /// <para>
    /// <see cref="Tag"/> 空着（下钻）：侧边栏没有哪一条指着它，这就是同一张网格又往下走了一层。
    /// </para>
    /// </summary>
    public static LibraryRequest ForRow(IServiceProvider services, HomeLayout.HomeRowTarget target, EmbySessionScope? source = null) => new()
    {
        Services = services,
        Title = HomeLayout.FixedTitle(target switch
        {
            HomeLayout.HomeRowTarget.Resume => HomeLayout.Resume,
            HomeLayout.HomeRowTarget.NextUp => HomeLayout.NextUp,
            _ => null
        }) ?? "继续观看",
        Row = target,
        Source = source
    };
}
