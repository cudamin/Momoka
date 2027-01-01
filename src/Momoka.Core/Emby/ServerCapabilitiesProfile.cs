namespace Momoka.Emby;

/// <summary>
/// 后端能力的声明式视图：页面与服务问「这台服务器支不支持这件事」，而不是直接比较服务器品牌。
/// 同一个后端可以有多套呈现（Jellyfin 的目录筛选、飞牛的标签筛选、Plex 的分区目录），
/// 这里把它们展开成各自独立的能力位，调用点只依赖自己需要的那一项。
/// </summary>
public sealed record ServerCapabilitiesProfile
{
    public ServerCapabilitiesProfile(MediaServerKind kind, bool? usesJellyfin12Routes = null)
    {
        Kind = kind;
        // 无版本号的 Jellyfin（历史夹具、未探测完成）按 12.x 对待，和 EmbyConnection.UsesJellyfin12Routes 同一口径；
        // 其余产品没有这一位，恒为 false，For(kind) 与 For(connection) 才能逐位相等。
        UsesJellyfin12Routes = kind == MediaServerKind.Jellyfin && (usesJellyfin12Routes ?? true);
    }

    /// <summary>内部保留的产品标识；页面逻辑不应直接比较它，而应读取下方能力位。</summary>
    public MediaServerKind Kind { get; }

    /// <summary>
    /// 当前 Jellyfin 是否按 12.x 路由与能力呈现（10.10.x 为 false）。只门控真实协议差异
    /// （如「全部下载」在 12.x 才覆盖合集）；纯展示格式差异两版本同一份代码。
    /// </summary>
    public bool UsesJellyfin12Routes { get; }

    public static ServerCapabilitiesProfile Default { get; } = new(MediaServerKind.Emby);

    public static ServerCapabilitiesProfile For(MediaServerKind kind) => new(kind);

    public static ServerCapabilitiesProfile For(EmbyConnection? connection) => connection is null
        ? For(MediaServerKind.Emby)
        : new(connection.ServerKind, connection.UsesJellyfin12Routes);

    public static ServerCapabilitiesProfile For(EmbySessionScope? scope) => For(scope?.Connection);

    /// <summary>飞牛影视官方布局：宽幅卡片、标签筛选、固定四档排序、工具栏只留筛选/排序/布局。</summary>
    public bool UsesNativeLayout => Kind == MediaServerKind.FnNas;

    /// <summary>Jellyfin 网页端 list 页与字段筛选目录。</summary>
    public bool UsesListLayout => Kind == MediaServerKind.Jellyfin;

    /// <summary>Jellyfin 10.10 紧凑筛选面板：560 宽上限、胶囊多选、双列值浮层与固定底栏。</summary>
    public bool UsesCompactFilterPanel => Kind == MediaServerKind.Jellyfin;

    /// <summary>Plex 分区目录筛选与排序（由该分区服务器目录动态给出）。</summary>
    public bool UsesSectionCatalog => Kind == MediaServerKind.Plex;

    /// <summary>飞牛音乐独立应用。</summary>
    public bool UsesMusicCatalog => Kind == MediaServerKind.FnMusic;

    /// <summary>Emby 原生元数据编辑器（仅 Emby 协议提供完整字段表单）。</summary>
    public bool UsesEmbyMetadataEditor => Kind == MediaServerKind.Emby;

    /// <summary>支持服务器播放列表页（Emby/Jellyfin 的原生列表接口）。</summary>
    public bool SupportsServerPlaylists => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>合集成员关系可读写（Emby/Jellyfin）。</summary>
    public bool SupportsCollectionMembers => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>库页支持多选批处理（Emby/Jellyfin/Plex）。</summary>
    public bool SupportsBatchSelection => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex;

    /// <summary>继续观看页使用紧凑页头（Emby/Jellyfin）。</summary>
    public bool UsesCompactResumeHeader => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>演职人员卡可直接打开人物页（Emby/Jellyfin）。</summary>
    public bool SupportsPersonNavigation => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>多选后可交给主播放器顺序/随机播放（Emby/Jellyfin；Jellyfin 走同一条收集器与队列）。</summary>
    public bool SupportsSelectionPlayback => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;
    public bool SupportsVideoTranscoding => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin
        or MediaServerKind.FnNas or MediaServerKind.Plex;

    /// <summary>类型名可点开浏览（Emby/Jellyfin；Plex 走本地关联、飞牛/音乐没有这套查询）。</summary>
    public bool SupportsGenreBrowse => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>详情元数据编辑入口（Emby/Jellyfin）。</summary>
    public bool SupportsMetadataEditing => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>详情页可执行字幕/播放类宿主动作（Emby/Jellyfin）。</summary>
    public bool SupportsHostSubtitleActions => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin;

    /// <summary>推荐 TMDB 片单（Emby/Jellyfin/Plex）。</summary>
    public bool SupportsTmdbRecommendations => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex;

    /// <summary>播放队列可跨来源共享（飞牛音乐只有自身队列）。</summary>
    public bool SupportsQueueSharing => Kind != MediaServerKind.FnMusic;

    /// <summary>支持服务器实时事件通道（Emby/Jellyfin/Plex）。</summary>
    public bool SupportsRealtimeEvents => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex;

    /// <summary>Emby 那套通用浏览条件（字母跳转、筛选面板、按库记住筛选）。</summary>
    public bool SupportsBrowseConditions => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnMusic;

    /// <summary>
    /// 工具栏下方另铺一条「生效中的筛选」标签行（含「全部清除」）。用户 2026-12-24 令 Emby／Jellyfin
    /// 媒体库详情页不再显示这一行；飞牛面板在工具栏下展开，本就不铺；Plex 分区目录保留原有行为。
    /// </summary>
    public bool ShowsActiveFilterChips => Kind == MediaServerKind.Plex;

    /// <summary>升序/降序由目录项自带，还是沿用 Emby 的通用排序表。</summary>
    public bool UsesFixedSortCatalog => Kind == MediaServerKind.FnNas;
    public bool UsesServerSortCatalog => Kind == MediaServerKind.Jellyfin;
    public bool UsesSectionSortCatalog => Kind == MediaServerKind.Plex;

    /// <summary>字母条首字由服务器按当前库答出（Emby /Items/Prefixes）。</summary>
    public bool UsesServerAlphaPrefixes => Kind == MediaServerKind.Emby;

    /// <summary>点字母是按 <c>NameStartsWith</c> 精准筛选（Jellyfin alphaPicker）。</summary>
    public bool FiltersAlphaByPrefix => Kind == MediaServerKind.Jellyfin;

    /// <summary>
    /// 电影库的「收藏」签与「影片」签共用一份显示设置（Emby 4.10.3.0 <c>videos.js</c>：<c>favorites</c> 与
    /// <c>videos</c> 都走 <c>VideosTab</c>，<c>getSettingsKey</c> 同为 <c>«库»-1-videos</c>）。只有这一格在
    /// 没写过自己的显示设置时继承「影片」那一格；其余分区（如「集」默认只有标题）各有自己的 key 与默认值。
    /// </summary>
    public bool SharesFavoritesDisplayWithItems(string? collectionType) =>
        Kind == MediaServerKind.Emby && collectionType == "movies";

    public bool SupportsAlphabetBar => SupportsBrowseConditions;

    /// <summary>字母条可执行跳转或按首字筛选（Emby/Jellyfin/Plex）。</summary>
    public bool SupportsAlphabetJump => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex;

    /// <summary>Emby 电影推荐页额外询问 Movies/Recommendations。</summary>
    public bool UsesMovieRecommendationShelf => Kind == MediaServerKind.Emby;

    /// <summary>Jellyfin 电影库「继续观看」同时收 Video 类型。</summary>
    public bool UsesJellyfinMovieRows => Kind == MediaServerKind.Jellyfin;

    /// <summary>支持飞牛官方任务轮询面板。</summary>
    public bool SupportsNativeTaskPanel => Kind == MediaServerKind.FnNas;

    /// <summary>续播写回后需要提示失败的详情刷新口径。</summary>
    public bool UsesServerUserStateWrites => Kind is MediaServerKind.FnNas or MediaServerKind.Plex;

    /// <summary>版本管理按本地文件增删更新；没有文件的版本立即从播放目标中移除。</summary>
    public bool TracksVersionFiles => Kind == MediaServerKind.FnNas;

    /// <summary>类型可点开按关联筛选（Plex 用本地关联，其余按题材参数）。</summary>
    public bool UsesGenreRelations => Kind == MediaServerKind.Plex;

    /// <summary>音乐库收藏页签是否可用（Plex 没有逐曲收藏）。</summary>
    public bool SupportsMusicFavorites => Kind != MediaServerKind.Plex;

    /// <summary>音乐搜索仅在指定容器时隐藏。</summary>
    public bool CollapsesMusicSearchInContainer => Kind is MediaServerKind.FnMusic or MediaServerKind.Plex;

    /// <summary>网页控制台使用 Jellyfin 的脚本与登录种子规则。</summary>
    public bool UsesJellyfinWebConsole => Kind == MediaServerKind.Jellyfin;

    /// <summary>服务器管理目录可展示（Emby/Jellyfin/飞牛）。</summary>
    public bool SupportsServerAdministrationDirectory => Kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnNas;

    /// <summary>服务器目录只由 Emby 提供通知入口。</summary>
    public bool SupportsNotificationsCategory => Kind == MediaServerKind.Emby;

    /// <summary>飞牛设置页有独立的「帐号」分组。</summary>
    public bool SupportsNativeAccountSettings => Kind == MediaServerKind.FnNas;

    /// <summary>产品显示名（品牌文案统一出口）。</summary>
    public string ProductName => ServerAccess.KindName(Kind);

    /// <summary>详情附加内容（花絮）可读。</summary>
    public bool CanReadExtras(EmbyItem item) => ItemExtras.CanRead(item, Kind);

    /// <summary>详情预告入口可显示。</summary>
    public bool HasTrailers(EmbyItem item) => ItemTrailers.HasAny(item, Kind);

    /// <summary>预告片接口是否受支持。</summary>
    public bool SupportsTrailers => ItemTrailers.Supports(Kind);

    /// <summary>搜索分类是否可用。</summary>
    public bool SupportsSearchCategory(LibrarySearchCategory category) => LibrarySearch.SupportsCategory(Kind, category);

    /// <summary>当前库的官方分区入口。</summary>
    public IReadOnlyList<LibrarySectionEntry> BrowseSections(string? collectionType,
        IReadOnlyCollection<string>? subviews = null) => LibraryBrowse.Sections(collectionType, Kind, subviews);

    /// <summary>推荐页货架清单。</summary>
    public IReadOnlyList<RecommendedRow> RecommendedRows(string? collectionType) => LibraryRecommended.Rows(collectionType, Kind);

    /// <summary>收藏页货架清单。</summary>
    public IReadOnlyList<LibraryFavoriteRow> FavoriteRows(string? collectionType) => LibraryFavorites.Rows(collectionType, Kind);

    /// <summary>字母条规则：Jellyfin 按各自的名称序判断，Emby 固定看 Name，其余平台不用这条判据。</summary>
    public bool IsNameSort(string sortKey) =>
        Kind == MediaServerKind.Jellyfin ? JellyfinLibrary.IsNameSort(sortKey) : sortKey == EmbySortBy.Name;

    /// <summary>显示用的服务器地址（保持产品自己的路径/端口规则）。</summary>
    public string DisplayAddress(Uri apiBase) => EmbyServerAddress.ToDisplayString(apiBase, Kind);

    /// <summary>
    /// 这一页要不要摆字母选择器。Jellyfin 按自己的目录规则；Emby 4.10.3.0 <c>tv.js</c>
    /// <c>getTabControllerOptions</c> 把「集」签的 <c>enableAlphaPicker</c> 显式关掉，其余签（电影/混合/
    /// 文件夹/类型索引）都是开的；其它后端沿用原来的行为（由页面上的版式判据决定，这里放行）。
    /// </summary>
    public bool HasAlphabetPicker(string? collectionType, LibrarySection section) => Kind switch
    {
        MediaServerKind.Jellyfin => JellyfinLibrary.HasAlphabetPicker(collectionType, section),
        MediaServerKind.Emby => section != LibrarySection.Episodes,
        _ => true
    };
}
