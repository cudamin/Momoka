using Momoka.Media;
using Momoka.MoviePilot;

namespace Momoka.Emby;

/// <summary>
/// 「更多」菜单上的一条命令。每一行都是其中一个，行上写什么字由 <see cref="ItemMenu"/> 定 —— 有几条的字跟着
/// 条目自己的状态走（「继续播放」还是「立即播放」、「标记为已观看」还是「标记为未观看」）。
/// </summary>
public enum ItemCommand
{
    /// <summary>立即播放 / 继续播放。</summary>
    Play,

    /// <summary>详细信息：能播的条目才有这一条，落在详情页。</summary>
    Details,

    /// <summary>
    /// 打开：不能播的条目（剧集、合集、媒体库）只有这一条 —— 落在详情页还是另一格网格，不是该问用户的事。
    /// </summary>
    Open,

    MarkPlayed,

    /// <summary>标记为未观看。半途看过的条目也有这一条：它把进度一起清掉，也就是用户说的「标记为未播放」。</summary>
    MarkUnplayed,

    Favorite,

    Unfavorite,

    /// <summary>从继续观看中移除：进度留着，只是这个条目不再出现在那一排里。</summary>
    HideFromResume,

    /// <summary>删除飞牛继续观看的单条播放记录，断点由服务器决定。</summary>
    RemoveContinueWatching,

    /// <summary>飞牛继续观看卡「重新播放」：POST play/record 把进度归零后再起播。</summary>
    RestartPlay,

    AddToCollection,

    /// <summary>下载到设备。一个文件下一个，一部剧或者一季把里头的单集都下下来。</summary>
    Download,

    EditMetadata,

    ChangeCover,

    Subtitles,

    /// <summary>
    /// 识别：把这个条目对到刮削源上的某一条记录（弹那张表，见 <see cref="ItemIdentify"/>）。和「缺什么补什么、
    /// 现有的一个字不动」的 <see cref="RefreshMetadata"/> 是两条不同的话。
    /// <para>
    /// 2026-10-10 由「刮削元数据信息」改来：从前这一条按下去就是一次全量重刮（按名字抓一遍、盖掉现有的），
    /// 而官方网页端那一条是「识别」—— 先把候选摆出来让人挑一条，再落下去。改的是同一个位置的同一件事，
    /// 只是把「服务器自己猜的那一条」换成「用户挑的那一条」。
    /// </para>
    /// </summary>
    Identify,

    /// <summary>管理版本：列出这个条目背后的文件（飞牛的「管理版本」）。</summary>
    ManageVersions,

    /// <summary>手动匹配影片：飞牛的刮削候选表。</summary>
    FnNasMatch,

    /// <summary>解除匹配影片：清掉飞牛上这个条目的识别结果。</summary>
    FnNasUnmatch,

    /// <summary>编辑库封面：飞牛媒体库卡片的 mdb/getPoster + image/temp/upload + mdb/setPoster。</summary>
    FnNasLibraryPoster,

    /// <summary>管理剧集：飞牛季卡片的官方弹窗（批量改季/集号与批量删除）。</summary>
    FnNasManageEpisodes,

    /// <summary>库文件视图：飞牛媒体库卡片的 fileViewAdmin 文件清单。</summary>
    FnNasLibraryFiles,

    /// <summary>库设置：从飞牛媒体库卡片直达设置页的该库编辑。</summary>
    FnNasLibrarySettings,

    RefreshMetadata,

    ScanLibrary,

    OpenSeries,

    /// <summary>
    /// 查看遗漏集：服务器按刮削源的元数据算出这部剧（或这一季）本该有、而库里没有的单集，列在一张表上。
    /// <para>
    /// 只有剧和季有这一条 —— 电影没有「漏集」这回事，单集自己也不是一个装着一叠集的容器（它已经是其中
    /// 一集）。见 <see cref="ItemMenu"/> 里 <c>MissingEpisodes</c> 那一段。
    /// </para>
    /// </summary>
    ViewMissingEpisodes,

    /// <summary>
    /// 查看遗漏项：合集（BoxSet）里服务器按刮削源算出、而库里没有的条目（Emby 4.10.0.24 起
    /// <c>GET Collections/{id}/Missing</c>）。和剧/季的「查看遗漏集」是两张表：标题、筛选行和抬头都不同。
    /// </summary>
    ViewMissingItems,

    /// <summary>媒体信息：按需读一次条目详情，把媒体信息表弹出来（Momoka 增强项，网页端只在详情页内嵌）。</summary>
    MediaInfo,

    /// <summary>打开所属季：单集跳回它所在的那一季详情页。</summary>
    OpenSeason,

    /// <summary>从这里播放：把列表里当前卡片起往后的条目收成队列开始播（Emby 网页端 playAllFromHere）。</summary>
    PlayAllFromHere,

    /// <summary>下一项播放：把条目插到当前播放队列的下一项（Emby 网页端 queuenext）。</summary>
    PlayNext,

    /// <summary>追加到队尾：把条目加到当前播放队列末尾（Emby 网页端 queue）。</summary>
    AppendToQueue,

    /// <summary>
    /// 在 MoviePilot 搜索这个条目的其他版本：新开一个窗口，按条目算好的关键字（见
    /// <see cref="MoviePilotVersionQuery"/>）去 MoviePilot 的站点搜索里找可下载的版本。
    /// 只在用户开了 MoviePilot、且条目对得上一部片时出现。
    /// </summary>
    MoviePilotVersions,

    /// <summary>按作品与季集跳到 MoviePilot 字幕搜索，不修改媒体服务器字幕。</summary>
    MoviePilotSubtitles,

    /// <summary>
    /// 让 MoviePilot 手动整理这个条目背后的文件：识别、改名、搬进媒体库目录（见
    /// <see cref="MoviePilot.MoviePilotTransfer"/>）。同「搜索其他版本」一道，只在开了 MoviePilot 且条目
    /// 对得上一部片时出现 —— 它会移动服务器上的文件，出现的位置比它能做的事保守。
    /// </summary>
    MoviePilotReorganize,

    /// <summary>折叠的「重新整理」子菜单：手动整理、智能整理和 AniBT 识别都收在这里；父项本身不执行动作。</summary>
    MoviePilotReorganizeMenu,

    /// <summary>折叠的 MoviePilot 媒体管理菜单；父项本身不执行删除。</summary>
    MoviePilotMediaManagement,
    MoviePilotDeleteRecord,
    MoviePilotDeleteSource,
    MoviePilotDeleteDestination,
    MoviePilotDeleteAll,

    /// <summary>二次确认后交给 MoviePilot 智能助手按原整理记录重整。</summary>
    MoviePilotSmartReorganize,

    /// <summary>用原文件名交 AniBT 识别；确认后按 MoviePilot 原记录重新整理，没有记录时用 Emby 识别。</summary>
    AniBtScrape,

    /// <summary>直接使用 AniBT Open API 搜索番剧及其资源。</summary>
    AniBtVersions,

    Delete,

    /// <summary>飞牛仅移出媒体库并保留文件；恢复入口在该库的已移除文件目录。</summary>
    RemoveFromLibrary,

    /// <summary>只解除当前合集的成员关系，不删除媒体。</summary>
    RemoveFromCollection,

    /// <summary>批量播放从第一项的开头开始；由播放服务执行。</summary>
    PlayFromBeginning,

    /// <summary>随机播放本次所选项目；由播放服务执行。</summary>
    Shuffle,

    AddToPlaylist,

    /// <summary>清除所选媒体的识别与元数据；确认后调用 Metadata/Reset。</summary>
    ResetMetadata,

    /// <summary>扫描所选文件夹中的媒体库文件，不扫描整台服务器。</summary>
    ScanLibraryFiles,

    /// <summary>Jellyfin 网页端的 <c>downloadall</c>：整部剧、整季（12.x 起还有合集）逐项下载。</summary>
    DownloadAll,

    /// <summary>Jellyfin 网页端的 <c>moremediainfo</c>：弹窗列出每个媒体源与媒体流明细。</summary>
    MoreMediaInfo,

    Convert
}

/// <summary>
/// 菜单上的一行。命令带本次的文案，页面提供的多选入口和分隔线都没有条目命令。
/// </summary>
public readonly record struct ItemMenuEntry(ItemCommand? Command, string Label, IReadOnlyList<ItemMenuEntry>? Children = null)
{
    /// <summary>一条分隔线。</summary>
    public static ItemMenuEntry Rule { get; } = new(null, "");

    public static ItemMenuEntry MultiSelect { get; } = new(null, "多选") { IsMultiSelect = true };

    public bool IsMultiSelect { get; private init; }
    public bool IsRule => Command is null && !IsMultiSelect;
}

/// <summary>
/// 菜单上那几条要看权限的入口所依据的账号能力。转换需要明确授权，其他入口沿用各自的未知策略；
/// null 是「还没问到」——照旧显示，由服务器最终拒绝。
/// </summary>
public readonly record struct ItemMenuPermissions(
    bool? IsAdministrator = null,
    bool? CanDownload = null,
    bool? CanDeleteContent = null,
    bool? CanManageSubtitles = null,
    bool? CanManageCollections = null,
    bool? CanUploadSubtitles = null,
    bool? CanConvertMedia = null);

/// <summary>
/// 一张卡片的「更多」菜单上有哪几条、按什么次序、每条写什么字 —— 整个答案由条目自己决定，一个输入一个输出。
/// <para>
/// 放在 Core 而不是留在菜单那段代码里，理由是覆盖：单元测试只够得到 Core，而「这一类条目该有哪几条」正是那种
/// 写错了屏上也看着正常的判断 —— 一部剧上冒出「搜索字幕」（剧集不是一个文件，服务器没处可放）、一张媒体库卡片
/// 上冒出「删除」（那会去删整个库的目录），两样都要有人一条条盯着才看得出来。
/// </para>
/// <para>
/// <b>判据是条目的类型和状态，不是这张卡画在哪一页。</b>同一个条目会同时出现在继续观看、媒体库和搜索结果里，
/// 而「它是不是一个文件」「它有没有看到一半」在三处是同一个答案。按页面分菜单的下场是同一张卡在两个地方点开
/// 来不一样，而两边都说不出道理。
/// </para>
/// <para>
/// <b>每一行的中文措辞不超过七个字（2026-10-27 用户令）</b>，弹表的那几条以「…」收尾；品牌名保持原样，
/// 版本来源的子菜单只留「MoviePilot」和「AniBT」两个名字。菜单宽度由最长的一行决定，一条长的就把整张菜单
/// 撑宽 —— 续播位置不再写进「继续播放」那一条，卡片自己画着进度。
/// </para>
/// <para>
/// 「重新整理」把手动整理、智能整理和 AniBT 识别收成一层子菜单（2026-10-30 用户令）：这三条都是对文件本身
/// 动手的整理动作，平铺时会让菜单更长；分组以后和「媒体管理」的折叠范围并排，找整理入口仍然只有一处。
/// </para>
/// </summary>
public static partial class ItemMenu
{
    public static bool CanContinuePlayback(EmbyItem item) =>
        item.Type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode || IsVideoLibrary(item);

    /// <summary>所有来源的影视菜单共用的显示规则；保留各来源对命令、权限和子菜单的判断。</summary>
    public static IReadOnlyList<ItemMenuEntry> ForDisplay(IReadOnlyList<ItemMenuEntry> plan, EmbyItem item,
        bool detail = false, MediaServerKind? source = null)
    {
        var emby = (source ?? item.Source?.Connection.ServerKind ?? MediaServerKind.Emby) == MediaServerKind.Emby;
        var rows = new List<ItemMenuEntry>(plan.Count);
        var separator = false;
        var restart = false;
        // 飞牛继续观看卡的专用动作先重置断点；普通卡和详情不能触发这次写入。
        var restartCommand = !detail && plan.Any(row => row.Command == ItemCommand.RestartPlay)
            ? ItemCommand.RestartPlay : ItemCommand.PlayFromBeginning;
        foreach (var entry in plan)
        {
            if (entry.IsRule)
            {
                separator = rows.Count > 0;
                continue;
            }
            var command = entry.Command;
            // 四端桌面更多菜单均没有单独的所属剧集行。Emby 播放列表成员显式启用 gotoItem。
            if (command == ItemCommand.Details && (detail || !emby || string.IsNullOrEmpty(item.PlaylistItemId))
                || command == ItemCommand.Open && (detail || item.Type == EmbyItemType.Series)
                || command == ItemCommand.PlayAllFromHere && (detail || emby && (item.IsFolder || !item.IsPlayable))
                || command == ItemCommand.OpenSeries || emby && command == ItemCommand.MediaInfo
                || detail && command == ItemCommand.Play && !item.IsPlayable) continue;

            var row = entry;
            if (command == ItemCommand.PlayFromBeginning || item.IsPlayable && command is (ItemCommand.Play or ItemCommand.RestartPlay))
            {
                if (restart) continue;
                restart = true;
                row = new(restartCommand, "从头开始");
            }
            if (separator && !JoinUserActions(rows[^1].Command, command)) rows.Add(ItemMenuEntry.Rule);
            rows.Add(row);
            separator = false;
        }
        return rows;

        static bool JoinUserActions(ItemCommand? previous, ItemCommand? next) =>
            previous is ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed or ItemCommand.Favorite or ItemCommand.Unfavorite
                or ItemCommand.HideFromResume or ItemCommand.RemoveContinueWatching
            && next is ItemCommand.AddToCollection or ItemCommand.RemoveFromCollection or ItemCommand.AddToPlaylist;
    }

    /// <summary>能力视图入口：页面只交当前来源的能力档，不再直接比较产品。</summary>
    public static bool Allows(ItemCommand command, ItemMenuPermissions permissions,
        ServerCapabilitiesProfile capabilities, EmbyItem? item = null, PlexMenuCapabilities? plexMenu = null)
    {
        if (command is ItemCommand.DownloadAll or ItemCommand.MoreMediaInfo)
        {
            if (!Supports(command, capabilities)) return false;
            if (command == ItemCommand.DownloadAll)
                return CanDownload(permissions) && (item is null
                    || JellyfinMenuRules.SupportsDownloadAll(item, capabilities.UsesJellyfin12Routes));
            return Allows(command, permissions, MediaServerKind.Jellyfin, item, plexMenu);
        }

        return Allows(command, permissions, capabilities.Kind, item, plexMenu);
    }

    public static bool Allows(ItemCommand command, ItemMenuPermissions permissions,
        MediaServerKind kind = MediaServerKind.Emby, EmbyItem? item = null, PlexMenuCapabilities? plexMenu = null) =>
        kind == MediaServerKind.Plex ? PlexAllows(command, plexMenu, item) : command switch
        {
            // Emby 分支：电影/单集等条目自带逐项下载位时以它为准（剧/季仍按账号策略，既有决定）；
            // 删除同时核对条目逐项删除位（与 ItemBatch.CanDelete 同一判据）；收藏排除季与文件夹。
            // Jellyfin 分支：下载看条目自带 CanDownload 与「单个可播文件且非电子书」，删除看条目 CanDelete；
            // 全部下载与媒体信息只在 Jellyfin 成立。
            // 飞牛：删除与管理版本只看 isAdmin（官方 Dq）；其余后端仍按 CanDeleteContent。
            ItemCommand.Download => CanDownload(permissions) && (kind switch
            {
                MediaServerKind.Emby when item is not null => EmbyCanDownload(item),
                MediaServerKind.Jellyfin when item is not null =>
                    item.CanDownload != false && item.IsPlayable && item.Type != "Book",
                _ => true
            }),
            ItemCommand.DownloadAll => kind == MediaServerKind.Jellyfin && CanDownload(permissions)
                && (item is null || JellyfinMenuRules.SupportsDownloadAll(item, uses12: true)),
            ItemCommand.MoreMediaInfo => kind == MediaServerKind.Jellyfin
                && (item is null || JellyfinMenuRules.SupportsMediaInfo(item)),
            ItemCommand.Delete => kind == MediaServerKind.Emby && item is not null
                ? EmbyCanDelete(item, permissions)
                : CanDelete(permissions)
                    && (kind != MediaServerKind.Jellyfin || item is null || item.CanDelete != false)
                    && (kind != MediaServerKind.FnNas || IsAdministrator(permissions)),
            ItemCommand.ManageVersions => CanDelete(permissions)
                && (kind != MediaServerKind.FnNas || IsAdministrator(permissions)),
            ItemCommand.RemoveFromLibrary => kind == MediaServerKind.FnNas && permissions.IsAdministrator == true
                && CanDelete(permissions) && (item is null || IsFile(item)),
            ItemCommand.Subtitles => kind switch
            {
                MediaServerKind.FnNas => permissions.CanManageSubtitles != false,
                MediaServerKind.Emby when item is not null => EmbyCanManageSubtitles(item, permissions),
                MediaServerKind.Jellyfin => JellyfinMenuRules.CanEditSubtitles(permissions)
                    && (item is null || JellyfinMenuRules.CanEditSubtitlesItem(item)),
                _ => CanManageSubtitles(permissions)
            },
            ItemCommand.AddToCollection => ItemCollections.CanManage(kind, permissions, item)
                && (kind != MediaServerKind.Jellyfin || item is null || JellyfinMenuRules.SupportsAddingToCollection(item))
                && (kind != MediaServerKind.Emby || item is null || item.Type != EmbyItemType.BoxSet || ServerAtLeast(ServerVersionOf(item), 4, 11, 0, 25)),
            ItemCommand.RemoveFromCollection => ItemCollections.CanManage(kind, permissions, item)
                && (kind != MediaServerKind.Emby || item is null || item.Type != EmbyItemType.BoxSet || ServerAtLeast(ServerVersionOf(item), 4, 11, 0, 25)),
            ItemCommand.AddToPlaylist => kind switch
            {
                MediaServerKind.Emby => item is null || CanAddToPlaylist(item, jellyfin: false),
                MediaServerKind.Jellyfin => item is null || JellyfinMenuRules.SupportsAddingToPlaylist(item),
                _ => false
            },
            ItemCommand.ResetMetadata => kind == MediaServerKind.Emby && IsAdministrator(permissions)
                && (item is null || ItemIdentify.SupportsRemoval(item, jellyfin: false))
                && ServerAtLeast(ServerVersionOf(item), 4, 8, 0, 30),
            ItemCommand.ScanLibraryFiles => kind == MediaServerKind.Emby && IsAdministrator(permissions)
                && (item is null || EmbyCanScan(item)),
            ItemCommand.EditMetadata => kind == MediaServerKind.Emby && item is not null
                ? EmbyCanEditMetadata(item, permissions)
                : IsAdministrator(permissions) && (kind != MediaServerKind.Jellyfin || item is null || JellyfinMenuRules.CanEdit(item)),
            ItemCommand.ChangeCover => kind == MediaServerKind.Emby && item is not null
                ? EmbyCanEditImage(item, permissions)
                : IsAdministrator(permissions) && (kind != MediaServerKind.Jellyfin || item is null || JellyfinMenuRules.CanEditImages(item)),
            ItemCommand.Identify => IsAdministrator(permissions)
                && (kind != MediaServerKind.Jellyfin || item is null || JellyfinMenuRules.CanIdentify(item)),
            ItemCommand.RefreshMetadata or ItemCommand.ScanLibrary => IsAdministrator(permissions)
                && (kind != MediaServerKind.Jellyfin || item is null || JellyfinMenuRules.CanRefresh(item)),
            ItemCommand.FnNasMatch or ItemCommand.FnNasUnmatch => IsAdministrator(permissions),
            ItemCommand.FnNasLibraryPoster or ItemCommand.FnNasManageEpisodes
                or ItemCommand.FnNasLibraryFiles or ItemCommand.FnNasLibrarySettings => IsAdministrator(permissions),
            ItemCommand.Favorite or ItemCommand.Unfavorite => kind != MediaServerKind.Emby || item is null || EmbyCanFavorite(item),
            ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed => kind != MediaServerKind.Emby || item is null || EmbyCanMarkPlayed(item),
            ItemCommand.OpenSeries => kind != MediaServerKind.Emby || item is null
                || (item.Type is EmbyItemType.Episode or EmbyItemType.Season && item.SeriesId is { Length: > 0 }),
            ItemCommand.OpenSeason => kind == MediaServerKind.Emby
                && (item is null || item.Type == EmbyItemType.Episode && item.SeasonId is { Length: > 0 }),
            ItemCommand.PlayFromBeginning => kind != MediaServerKind.FnMusic && (item is null || item.IsPlayable
                || kind == MediaServerKind.Emby && CanPlayFromBeginning(item)),
            ItemCommand.Convert => kind == MediaServerKind.Emby && permissions.CanConvertMedia == true
                && (item is null || EmbyCanConvert(item)),
            ItemCommand.PlayAllFromHere => kind switch
            {
                MediaServerKind.Emby => item is null || CanPlayAllFromHere(item),
                MediaServerKind.Jellyfin => item is null || JellyfinMenuRules.CanPlayAllFromHere(item),
                _ => false
            },
            ItemCommand.PlayNext or ItemCommand.AppendToQueue => kind == MediaServerKind.Emby && (item is null || item.IsPlayable),
            ItemCommand.Shuffle => kind != MediaServerKind.Emby || item is null || EmbyCanShuffle(item),
            ItemCommand.ViewMissingEpisodes => kind != MediaServerKind.Emby || item is null || EmbyMissingEpisodesSupported(item),
            ItemCommand.ViewMissingItems => kind == MediaServerKind.Emby && (item is null
                || item.Type == EmbyItemType.BoxSet && ServerAtLeast(ServerVersionOf(item), 4, 10, 0, 24)),
            ItemCommand.MediaInfo => kind == MediaServerKind.Emby && (item is null || item.IsPlayable),
            _ => true
        };
    /// <summary>
    /// 这个条目的菜单，从上到下。分隔线已经摆好：空的那一段不会留下一条线，也不会有两条线挨在一起、
    /// 或者一条线开头结尾（见 <see cref="Join"/>）。
    /// </summary>
    /// <param name="capabilities">通过当前来源的能力决定飞牛、Jellyfin 和 Plex 的菜单布局。</param>
    /// <param name="moviePilotEnabled">
    /// 用户在设置里开没开 MoviePilot。开了才给「在 MoviePilot 搜索其他版本」那一条 —— 没开就和从前一模一样，
    /// 免得点下去弹个连不上的窗口。默认关：全新装机没有 MoviePilot，测试里不点名这一项的也照旧只看基础菜单。
    /// </param>
    /// <param name="aniBtScrapeAvailable">识别要求当前管理来源；独立版本搜索不受此限制，Shell 传本次来源能力。</param>
    /// <param name="permissions">
    /// 账号确认过的能力（<see cref="ItemMenuPermissions"/>）。只有服务器明确答 false 才收起对应入口；
    /// 默认全是 null，也就是「还没问到」——照旧显示，由服务器最终拒绝。
    /// </param>
    /// <param name="self">
    /// 省略整个打开和播放组。只去掉个别行时由 ForDisplay 按页面筛选。
    /// </param>
    /// <param name="canSelect">页面当前允许从这张卡片进入多选。只控制排版，点击时由页面再次核对。</param>
    public static IReadOnlyList<ItemMenuEntry> For(EmbyItem item, ServerCapabilitiesProfile capabilities,
        bool moviePilotEnabled = false, bool animeGenre = false, bool aniBtScrapeAvailable = true,
        bool moviePilotManagementAvailable = false, bool moviePilotSmartAvailable = false,
        ItemMenuPermissions permissions = default, bool aniBtEnabled = true, bool allowResumeRemoval = true,
        CollectionMembership? collectionMembership = null, bool self = false,
        bool listContext = false, bool canQueue = false, string? serverVersion = null,
        PlexMenuCapabilities? plexMenu = null, bool canSelect = false) =>
        For(item, moviePilotEnabled, animeGenre, jellyfin: capabilities.UsesListLayout, fnNas: capabilities.UsesNativeLayout,
            plex: capabilities.UsesSectionCatalog, aniBtScrapeAvailable, moviePilotManagementAvailable, moviePilotSmartAvailable,
            permissions, aniBtEnabled, allowResumeRemoval, collectionMembership, self, listContext, canQueue, serverVersion, plexMenu,
            jellyfin12Routes: capabilities.UsesJellyfin12Routes, canSelect: canSelect);

    public static IReadOnlyList<ItemMenuEntry> For(EmbyItem item, bool moviePilotEnabled = false, bool animeGenre = false,
        bool jellyfin = false, bool fnNas = false, bool plex = false, bool aniBtScrapeAvailable = true,
        bool moviePilotManagementAvailable = false, bool moviePilotSmartAvailable = false,
        ItemMenuPermissions permissions = default, bool aniBtEnabled = true, bool allowResumeRemoval = true,
        CollectionMembership? collectionMembership = null, bool self = false,
        bool listContext = false, bool canQueue = false, string? serverVersion = null,
        PlexMenuCapabilities? plexMenu = null, bool jellyfin12Routes = true, bool canSelect = false)
    {
        IReadOnlyList<ItemMenuEntry> moviePilot = [];
        if (moviePilotEnabled && MoviePilotVersionQuery.Supports(item))
        {
            var manualReorganize = !fnNas && !plex;
            moviePilot = MoviePilotBlock(item, new(
                AniBtVersions: aniBtEnabled && AniBt.AniBtEligibility.Supports(item)
                    && (animeGenre || AniBt.AniBtEligibility.HasGenre(item)),
                ManualReorganize: manualReorganize,
                SmartReorganize: moviePilotManagementAvailable && moviePilotSmartAvailable,
                AniBtScrape: manualReorganize && aniBtEnabled && aniBtScrapeAvailable
                    && AniBt.AniBtEligibility.CanIdentify(item, animeGenre),
                MediaManagement: moviePilotManagementAvailable));
        }

        // 旧入口可能同时指定多个来源，保留飞牛、Plex、Jellyfin、Emby 的优先顺序。
        if (fnNas)
            return Join(Selection(canSelect), Opening(item, false, self, libraryPlayback: false, shuffle: false),
                FnNasUserState(item, allowResumeRemoval), FnNasManagement(item, permissions), moviePilot, Navigation(item));
        if (plex) return PlexMenu(item, moviePilot, plexMenu, self, canSelect);
        if (!jellyfin)
            return EmbyFor(item, moviePilot, permissions, collectionMembership, self, listContext, canQueue, serverVersion, canSelect);

        return Join(
            Opening(item, jellyfin, self),
            MissingEpisodes(item),
            UserState(item, jellyfin),
            Selection(canSelect),
            Organising(item, jellyfin, permissions, collectionMembership, jellyfin12Routes),
            moviePilot,
            Metadata(item, jellyfin, permissions),
            Navigation(item),
            Destructive(item, jellyfin, permissions));
    }

    /// <summary>
    /// 菜单和迟到的点击共用同一能力判断；Jellyfin 没有保留续播点的隐藏接口，飞牛没有合集与
    /// HideFromResume，Plex 既没有收藏也没有保留续播点。
    /// </summary>
    /// <summary>能力视图入口：判断某条命令在当前来源的支持范围内。</summary>
    public static bool Supports(ItemCommand command, ServerCapabilitiesProfile capabilities) =>
        Supports(command, capabilities.UsesListLayout, capabilities.UsesNativeLayout, capabilities.UsesSectionCatalog);

    public static bool Supports(ItemCommand command, bool jellyfin, bool fnNas = false, bool plex = false)
    {
        if (command == ItemCommand.PlayFromBeginning) return true;
        if (command == ItemCommand.RemoveFromLibrary) return fnNas;
        if (command == ItemCommand.RemoveContinueWatching) return fnNas;

        // 移除识别只有 Emby 有那条接口；Jellyfin、飞牛和 Plex 都没有能替代它的一趟。
        if (command == ItemCommand.ResetMetadata) return !jellyfin && !fnNas && !plex;
        // 媒体信息只有 Emby 与 Plex 有接入；Jellyfin 的「媒体信息」走 MoreMediaInfo，飞牛不摆这一条。
        if (command == ItemCommand.MediaInfo) return !jellyfin && !fnNas;

        // 「从这里开始播放」Emby 与 Jellyfin 都有（各自网页端的 playallfromhere），飞牛与 Plex 没有。
        if (command == ItemCommand.PlayAllFromHere) return !fnNas && !plex;
        // 「全部下载」「媒体信息」是 Jellyfin 网页端专属行（Emby 的媒体信息是上面的 MediaInfo）。
        if (command is ItemCommand.DownloadAll or ItemCommand.MoreMediaInfo) return jellyfin;

        // 这一批是 Emby 分支专属（网页端对应行或 Momoka 的 Emby 增强项），其余来源没有接线的入口不摆。
        if (command is ItemCommand.Convert or ItemCommand.PlayNext
            or ItemCommand.AppendToQueue or ItemCommand.OpenSeason or ItemCommand.ViewMissingItems)
            return !jellyfin && !fnNas && !plex;

        if (IsMoviePilot(command) && command != ItemCommand.MoviePilotReorganize || command == ItemCommand.AniBtVersions) return true;
        if (fnNas) return command is ItemCommand.Play or ItemCommand.Details or ItemCommand.Open or ItemCommand.MarkPlayed
            or ItemCommand.MarkUnplayed or ItemCommand.Favorite or ItemCommand.Unfavorite or ItemCommand.OpenSeries
            or ItemCommand.ManageVersions or ItemCommand.FnNasMatch or ItemCommand.FnNasUnmatch or ItemCommand.Subtitles
            or ItemCommand.RefreshMetadata or ItemCommand.EditMetadata or ItemCommand.Delete
            or ItemCommand.ScanLibrary or ItemCommand.FnNasLibraryPoster or ItemCommand.RestartPlay
            or ItemCommand.FnNasManageEpisodes or ItemCommand.FnNasLibraryFiles or ItemCommand.FnNasLibrarySettings
            or ItemCommand.MoviePilotVersions or ItemCommand.AniBtVersions;
        if (plex) return command is ItemCommand.Play or ItemCommand.Details or ItemCommand.Open or ItemCommand.MarkPlayed
            or ItemCommand.MarkUnplayed or ItemCommand.OpenSeries or ItemCommand.MoviePilotVersions or ItemCommand.AniBtVersions
            or ItemCommand.Shuffle or ItemCommand.AddToPlaylist or ItemCommand.AddToCollection
            or ItemCommand.RefreshMetadata or ItemCommand.ScanLibraryFiles or ItemCommand.MediaInfo;
        return !jellyfin || command != ItemCommand.HideFromResume;
    }

    private static List<ItemMenuEntry> FnNasUserState(EmbyItem item, bool allowResumeRemoval)
    {
        // 飞牛的人物只有 person_guid，没有可收藏的媒体条目；人物菜单那一行只在 Emby/Jellyfin 成立。
        var rows = UserState(item, true, personFavorites: false);
        if (allowResumeRemoval && item.IsFnNasResumeRecord && !string.IsNullOrWhiteSpace(item.Id))
        {
            rows.Add(new(ItemCommand.RemoveContinueWatching, "从继续观看移除"));
            // 官方继续观看卡 Bhe 的第三项 RestartPlay：把断点归零再从头播（不删记录）。
            rows.Add(new(ItemCommand.RestartPlay, "重新播放"));
        }
        return rows;
    }

    /// <summary>
    /// 飞牛的「更多」管理段照官方 0.9.8 的 <c>Dq</c> 权限函数与 <c>Eq</c> 分组排：
    /// [管理剧集, 管理版本, 手动匹配影片, 解除匹配影片] ｜ [刷新元数据, 编辑元数据] ｜ [删除]。
    /// 条目自己的播放／已看／收藏仍排在它们前面；字幕入口（文件可播时）不属于官方管理组，放在最前。
    /// <para>
    /// 管理剧集只落在季上；管理版本与解除匹配要求条目已刮削（<c>trim_id</c> 非空）；手动匹配、刷新、编辑
    /// 只落在电影／剧／文件夹／视频上；人物只有刷新（要求 <c>trim_id</c>）与编辑。官方 <c>canRescrap</c>
    /// 排除「其他」库，<c>canDelete</c> 在「其他」库的库卡/库根列表页也不给（文件夹下钻与详情页照常）。
    /// 全部管理项都先看 <c>isAdmin</c>：普通用户只剩状态行与字幕入口。
    /// </para>
    /// </summary>
    private static List<ItemMenuEntry> FnNasManagement(EmbyItem item, ItemMenuPermissions permissions)
    {
        if (item.Type == EmbyItemType.CollectionFolder) return FnNasLibraryManagement(permissions);
        if (item.Type == EmbyItemType.Person)
        {
            if (!IsAdministrator(permissions)) return [];
            var personRows = new List<ItemMenuEntry>(2);
            // 官方 canRefreshMetadata 对人物要求 trim_id 非空；canEditMetadata 只要是管理员即可。
            if (!string.IsNullOrWhiteSpace(item.FnNasTrimId)) personRows.Add(new(ItemCommand.RefreshMetadata, "刷新元数据"));
            personRows.Add(new(ItemCommand.EditMetadata, "编辑元数据"));
            return personRows;
        }

        var rows = new List<ItemMenuEntry>(8);
        // 字幕挂在文件上；它不属于官方 Dq 那几组管理项，普通用户也照旧可用。
        if (IsFile(item) && permissions.CanManageSubtitles != false) rows.Add(new(ItemCommand.Subtitles, "管理字幕…"));
        // 官方 Dq 的管理项全部先看 isAdmin：普通用户只留状态行与字幕入口。
        if (!IsAdministrator(permissions)) return rows;

        var type = item.Type;
        var season = type == EmbyItemType.Season;
        var movie = type == EmbyItemType.Movie;
        var series = type == EmbyItemType.Series;
        var episode = type == EmbyItemType.Episode;
        var folder = type == EmbyItemType.Folder;
        var video = type == EmbyItemType.Video;
        // trim_id 是官方 canManageVersions / canUnscrap 的前置条件（!!trimId）。
        var scraped = !string.IsNullOrWhiteSpace(item.FnNasTrimId);
        // 官方 canRescrap 排除「其他」库（LT(library)）；canDelete 在「其他」库的库卡/库根列表页也不给。
        var otherLibrary = item.FnNasOtherLibrary;
        // 飞牛服务端没有 CanDeleteContent 这一位；Momoka 账号若明确说不能删（策略/降权），仍照旧收起删除类入口。
        var canDelete = CanDelete(permissions);
        // 官方 canDelete 在「其他」库的库卡/库根列表页不给；这只影响删除与移出，不影响管理版本（只看 isAdmin+trimId）。
        var deleteAllowed = canDelete && !item.FnNasDeleteBlocked;

        void Group(Action fill)
        {
            var start = rows.Count;
            fill();
            if (rows.Count > start && start > 0) rows.Insert(start, ItemMenuEntry.Rule);
        }

        // 组一照官方 Eq：管理剧集 ｜ 管理版本 ｜ 手动匹配 ｜ 解除匹配。
        Group(() =>
        {
            if (season) rows.Add(new(ItemCommand.FnNasManageEpisodes, "管理剧集"));
            if ((movie || episode) && scraped && canDelete) rows.Add(new(ItemCommand.ManageVersions, "管理版本"));
            if ((movie || series || folder || video) && !otherLibrary) rows.Add(new(ItemCommand.FnNasMatch, "手动匹配影片"));
            if ((movie || series) && scraped) rows.Add(new(ItemCommand.FnNasUnmatch, "解除匹配影片"));
        });
        // 组二：刷新与编辑元数据（电影、剧、文件夹、视频）。
        Group(() =>
        {
            if (!(movie || series || folder || video)) return;
            rows.Add(new(ItemCommand.RefreshMetadata, "刷新元数据"));
            rows.Add(new(ItemCommand.EditMetadata, "编辑元数据"));
        });
        // 组三：删除。官方删除确认里另给「仅移出」；Momoka 保留独立的「移出媒体库…」入口（仅文件）。
        Group(() =>
        {
            if (!deleteAllowed) return;
            // 「移出媒体库…」只在账号明确是管理员时出现（Allows 同一条判据），未知权限不猜。
            if (IsFile(item) && permissions.IsAdministrator == true) rows.Add(new(ItemCommand.RemoveFromLibrary, "移出媒体库…"));
            rows.Add(new(ItemCommand.Delete, "删除"));
        });
        return rows;
    }

    /// <summary>
    /// 媒体库卡片的管理项，照官方 0.9.8 的库卡菜单 <c>Gq</c>（管理员、非直播）：
    /// 扫描媒体库 → 刷新元数据 → 库文件视图 → 编辑库封面 → 库设置。非管理员照官方给空。
    /// </summary>
    private static List<ItemMenuEntry> FnNasLibraryManagement(ItemMenuPermissions permissions) =>
        IsAdministrator(permissions)
            ? [
                new(ItemCommand.ScanLibrary, "扫描媒体库"),
                new(ItemCommand.RefreshMetadata, "刷新元数据"),
                new(ItemCommand.FnNasLibraryFiles, "库文件视图"),
                new(ItemCommand.FnNasLibraryPoster, "编辑库封面…"),
                new(ItemCommand.FnNasLibrarySettings, "库设置")
            ]
            : [];

    /// <summary>
    /// 查看遗漏集。**只有剧和季**：一部剧、一季是一叠文件，服务器按刮削源的元数据算得出「本该有哪几集、
    /// 库里缺哪几集」；电影没有「漏集」这回事，而单集自己就是那一叠里的一集，问它「你还缺谁」没有意义。
    /// <para>
    /// 和「缺失剧集」那个筛选（<c>IsMissing</c>）不是一回事 —— 那一位是 Jellyfin 的，Emby 会静默丢掉
    /// （见 <c>EmbyFilterBy</c> 那段）。这一条走的是 Emby 自己那条 <c>/Shows/Missing</c>，4.8 起就有，
    /// 官方网页端那三点的菜单里也挂着同一件事。
    /// </para>
    /// <para>
    /// 摆在「打开」之后：它是这一部剧／这一季上最想先看的一件事，埋在「删除」旁边就找不着了。
    /// </para>
    /// </summary>
    private static List<ItemMenuEntry> MissingEpisodes(EmbyItem item) =>
        item.Type is EmbyItemType.Series or EmbyItemType.Season
            ? [new(ItemCommand.ViewMissingEpisodes, "查看遗漏集")]
            : [];

    /// <summary>
    /// 一个文件：能播的那几种类型（电影、单集、视频……）背后正好是服务器上的一个文件。剧和季是一叠文件 ——
    /// 字幕挂在文件上，所以那两条对它们没有意义。
    /// </summary>
    private static bool IsFile(EmbyItem item) => item.IsPlayable;

    /// <summary>
    /// 目录里的一个条目：不是媒体库本身，也不是一个人名。
    /// <para>
    /// 「删除」尤其要看这一位：<c>DELETE /Items/{Id}</c> 连磁盘上的文件一起删，落在一张媒体库卡片上就是去删
    /// 整个库的目录。演职人员那一排是存根（只有 id、名字和类型），照它去刮削或者改封面是拿一个人名当影片使。
    /// </para>
    /// </summary>
    private static bool IsCatalogue(EmbyItem item) =>
        item.Type is not EmbyItemType.CollectionFolder and not EmbyItemType.Person;

    /// <summary>
    /// 这一张媒体库卡片展开得出一列能播的视频。混合内容库没有 <c>CollectionType</c>；
    /// 音乐、合集、播放列表、直播和图书那一类库不在其中 —— 本客户端没有把它们当视频队列播的入口。
    /// 音乐视频库（<c>musicvideos</c>）也在这里收起：外壳不入库、不进媒体库列表（见 ShellPage 的目录策略），
    /// 库卡本身不出现，页面上只剩「打开」也没有去处。
    /// </summary>
    private static bool IsVideoLibrary(EmbyItem item) => item.Type == EmbyItemType.CollectionFolder
        && item.CollectionType is null or "" or "movies" or "tvshows" or "homevideos" or "mixed";

    /// <summary>网页端 <c>canRefreshMetadata</c> 对库的排除项：直播库和合集库不刷新、也不扫。</summary>
    private static bool CanRefreshLibrary(EmbyItem item) => item.CollectionType is not ("livetv" or "boxsets");

    /// <summary>
    /// 加入播放列表：Emby 会把剧、季、文件夹和视频库整个展开，电影单集也直接收；合集库本身也能收进去
    /// （网页端 <c>canAddToPlaylist</c> 只排直播库和播放列表库）。Jellyfin 那一侧同样收文件夹，
    /// 但本客户端只在视频库上摆这一条 —— 音乐库归音乐页，不进视频播放列表。
    /// </summary>
    private static bool CanAddToPlaylist(EmbyItem item, bool jellyfin) => item.Type == EmbyItemType.CollectionFolder
        ? (IsVideoLibrary(item) || !jellyfin && item.CollectionType == "boxsets")
            && ServerPlaylistItems.CanAddContainer(item)
        : ServerPlaylistItems.CanAddVideo(item) || !jellyfin && ServerPlaylistItems.CanAddContainer(item);

    /// <summary>
    /// 一叠文件的容器，下载时要把里头的单集一个个下下来：剧和季。
    /// <para>
    /// 合集不算 —— 那是用户自己攒的一篮子东西，可以横跨几个库、几种类型，「下载这个合集」不是一句说得清的话。
    /// </para>
    /// </summary>
    public static bool IsEpisodeSet(EmbyItem item) =>
        item.Type is EmbyItemType.Series or EmbyItemType.Season;

    private static List<ItemMenuEntry> Opening(EmbyItem item, bool jellyfin, bool self = false,
        bool libraryPlayback = true, bool shuffle = true)
    {
        if (self) return [];

        // 媒体库卡片照网页端那三点菜单排：先把整个库展开成播放队列，再是「打开」——本客户端进库页的入口。
        // 音乐、合集、播放列表和直播那一类库展开不出视频队列，这两条不摆（见 IsVideoLibrary）。
        // Emby 与 Jellyfin 网页端都放行整库播放；飞牛和 Plex 的批量收集只收单个可播条目，
        // 库卡上没有接线（见 ItemBatchPlayback.CanCollect），所以连「播放」也不摆。
        if (item.Type == EmbyItemType.CollectionFolder)
        {
            var rows = new List<ItemMenuEntry>(3);
            if (libraryPlayback && IsVideoLibrary(item))
            {
                rows.Add(new(ItemCommand.Play, "播放"));
                if (shuffle) rows.Add(new(ItemCommand.Shuffle, "随机播放"));
            }
            rows.Add(new(ItemCommand.Open, "打开"));
            return rows;
        }

        // Jellyfin 网页端把剧/季/合集这类容器也当可播条目：播放组照 playallfromhere / shuffle / open 排。
        if (jellyfin && !item.IsPlayable && (JellyfinMenuRules.CanPlay(item) || JellyfinMenuRules.CanShuffle(item)))
        {
            var rows = new List<ItemMenuEntry>(4);
            if (JellyfinMenuRules.CanPlay(item)) rows.Add(new(ItemCommand.Play, "播放"));
            if (JellyfinMenuRules.CanPlayAllFromHere(item)) rows.Add(new(ItemCommand.PlayAllFromHere, "从这里开始播放"));
            if (JellyfinMenuRules.CanShuffle(item)) rows.Add(new(ItemCommand.Shuffle, "随机播放"));
            rows.Add(new(ItemCommand.Open, "打开"));
            return rows;
        }

        if (!item.IsPlayable) return [new(ItemCommand.Open, "打开")];

        var playRows = new List<ItemMenuEntry>(3)
        {
            new(ItemCommand.Play, jellyfin ? "播放" : item.HasResumePosition ? "继续播放" : "立即播放")
        };
        if (jellyfin && JellyfinMenuRules.CanPlayAllFromHere(item))
            playRows.Add(new(ItemCommand.PlayAllFromHere, "从这里开始播放"));
        playRows.Add(new(ItemCommand.Details, "详细信息"));
        return playRows;
    }

    /// <summary>
    /// 已观看、收藏、从继续观看中移除 —— 都是「这个账号跟这个条目的关系」，服务器上存在用户数据那一头。
    /// <para>
    /// 「标记为已观看」和「标记为未观看」不是一个开关的两头，两条会同时出现：看到一半的条目既可以说「看完了」，
    /// 也可以说「没看过」（那一下把进度清掉）。从前这里只有一条、按 <c>Played</c> 翻面，于是继续观看那一排上
    /// 永远只有「标记为已观看」—— 用户要的「标记为未播放」在那儿根本没有。
    /// </para>
    /// <para>
    /// 「从继续观看中移除」只在真看到一半的条目上出现，而它和上面那条不重复：这一条把进度<b>留着</b>，只是那一排
    /// 里不再列它（服务器上是 <c>HideFromResume</c>），下次还能接着看；「标记为未观看」是把进度清成零。
    /// </para>
    /// </summary>
    private static List<ItemMenuEntry> UserState(EmbyItem item, bool jellyfin, bool favorites = true,
        bool personFavorites = true)
    {
        var rows = new List<ItemMenuEntry>(4);

        // 人物只有「收藏」这一种账号关系：没有已观看、没有续播点。服务器那边
        // Users/{userId}/FavoriteItems/{itemId} 对任何条目都成立，Emby 网页端的人物页也挂着这颗心；
        // 演职人员从前因为 TracksUserState=false 连收藏都被一起收掉，从人物页开始只放开这一条。
        if (item.Type == EmbyItemType.Person)
        {
            if (favorites && personFavorites)
                rows.Add(item.UserData?.IsFavorite == true
                    ? new(ItemCommand.Unfavorite, "取消收藏")
                    : new(ItemCommand.Favorite, jellyfin ? "加入收藏" : "添加到收藏"));
            return rows;
        }

        // 媒体库本身：网页端给「标记为已播放／未播放」（合集库、播放列表库和音乐库没有这一条），
        // 但没有收藏 —— 库是架子，不是能收进收藏的一张片子。
        if (item.Type == EmbyItemType.CollectionFolder)
        {
            if (!jellyfin && IsVideoLibrary(item))
            {
                var libraryPlayed = item.UserData?.Played == true;
                rows.Add(new(libraryPlayed ? ItemCommand.MarkUnplayed : ItemCommand.MarkPlayed,
                    libraryPlayed ? "标记为未观看" : "标记为已观看"));
            }
            return rows;
        }

        if (!item.TracksUserState) return rows;

        var played = item.UserData?.Played == true;
        if (!played) rows.Add(new(ItemCommand.MarkPlayed, jellyfin ? "标为已播放" : "标记为已观看"));
        if (played || item.HasResumePosition)
            rows.Add(new(ItemCommand.MarkUnplayed, jellyfin ? "标为未播放" : "标记为未观看"));

        if (favorites)
            rows.Add(item.UserData?.IsFavorite == true
                ? new(ItemCommand.Unfavorite, "取消收藏")
                : new(ItemCommand.Favorite, jellyfin ? "加入收藏" : "添加到收藏"));

        if (item.HasResumePosition && Supports(ItemCommand.HideFromResume, jellyfin))
            rows.Add(new(ItemCommand.HideFromResume, "从继续观看移除"));

        return rows;
    }

    /// <summary>把它放进哪儿、拿到哪儿去：合集、服务器播放列表和下载。</summary>
    private static List<ItemMenuEntry> Organising(EmbyItem item, bool jellyfin, ItemMenuPermissions permissions,
        CollectionMembership? membership, bool jellyfin12Routes = true)
    {
        var kind = jellyfin ? MediaServerKind.Jellyfin : MediaServerKind.Emby;
        var rows = new List<ItemMenuEntry>(4);
        if (membership?.Matches(item) == true && ItemCollections.CanManage(kind, permissions, item))
            rows.Add(new(ItemCommand.RemoveFromCollection, "从合集中移除"));
        if (IsCatalogue(item) && (!jellyfin || JellyfinMenuRules.SupportsAddingToCollection(item))
            && ItemCollections.CanManage(kind, permissions, item))
            rows.Add(new(ItemCommand.AddToCollection, jellyfin ? "加入集合" : "添加到合集…"));
        if (jellyfin ? JellyfinMenuRules.SupportsAddingToPlaylist(item) : CanAddToPlaylist(item, jellyfin: false))
            rows.Add(new(ItemCommand.AddToPlaylist, "加入播放列表…"));
        if (jellyfin)
        {
            if (CanDownload(permissions) && JellyfinMenuRules.SupportsDownloadAll(item, jellyfin12Routes))
                rows.Add(new(ItemCommand.DownloadAll, "全部下载"));
            if (CanDownload(permissions) && item.IsPlayable && item.Type != "Book" && item.CanDownload != false)
                rows.Add(new(ItemCommand.Download, "下载"));
        }
        else if ((IsFile(item) || IsEpisodeSet(item)) && CanDownload(permissions))
        {
            rows.Add(new(ItemCommand.Download, "下载到设备"));
        }

        return rows;
    }

    private readonly record struct MoviePilotMenuCapabilities(
        bool AniBtVersions, bool ManualReorganize, bool SmartReorganize, bool AniBtScrape, bool MediaManagement);

    /// <summary>
    /// 三条整理入口（手动整理、智能整理、AniBT 识别）收进「重新整理」子菜单，和删除范围一样用折叠收窄菜单宽度；
    /// 子菜单一个可用条目都没有时整组不出现。删除范围在确认表完整说明，菜单仍遵守七字以内的既有约定。
    /// </summary>
    private static IReadOnlyList<ItemMenuEntry> MoviePilotBlock(EmbyItem item, MoviePilotMenuCapabilities capabilities)
    {
        List<ItemMenuEntry> rows =
        [
            new(ItemCommand.MoviePilotSubtitles, "MP搜索字幕"),
            capabilities.AniBtVersions
                ? new(ItemCommand.MoviePilotVersions, "搜索不同版本",
                    [new(ItemCommand.MoviePilotVersions, "MoviePilot"), new(ItemCommand.AniBtVersions, "AniBT")])
                : new(ItemCommand.MoviePilotVersions, "搜索其他版本")
        ];

        var reorganize = new List<ItemMenuEntry>(3);
        if (capabilities.ManualReorganize) reorganize.Add(new(ItemCommand.MoviePilotReorganize, "手动整理…"));
        if (capabilities.SmartReorganize)
            reorganize.Add(new(ItemCommand.MoviePilotSmartReorganize,
                item.Type is EmbyItemType.Series or EmbyItemType.Season ? "智能批量整理" : "智能整理"));
        if (capabilities.AniBtScrape) reorganize.Add(new(ItemCommand.AniBtScrape, "AniBT 识别"));
        if (reorganize.Count > 0)
            rows.Add(new(ItemCommand.MoviePilotReorganizeMenu, "重新整理", reorganize));

        if (capabilities.MediaManagement)
            rows.Add(new(ItemCommand.MoviePilotMediaManagement, "媒体管理",
            [
                new(ItemCommand.MoviePilotDeleteRecord, "仅删除记录"),
                new(ItemCommand.MoviePilotDeleteSource, "删记录和源文件"),
                new(ItemCommand.MoviePilotDeleteDestination, "删记录和库文件"),
                new(ItemCommand.MoviePilotDeleteAll, "删除记录及两端")
            ]));
        return rows;
    }

    public static bool IsMoviePilot(ItemCommand command) => command is ItemCommand.MoviePilotVersions
        or ItemCommand.MoviePilotSubtitles
        or ItemCommand.MoviePilotReorganize or ItemCommand.MoviePilotReorganizeMenu or ItemCommand.MoviePilotMediaManagement
        or ItemCommand.MoviePilotDeleteRecord or ItemCommand.MoviePilotDeleteSource
        or ItemCommand.MoviePilotDeleteDestination or ItemCommand.MoviePilotDeleteAll or ItemCommand.MoviePilotSmartReorganize;

    /// <summary>
    /// 元数据那一叠。<see cref="ItemCommand.Identify"/> 和 <see cref="ItemCommand.RefreshMetadata"/> 是两条不同的话：
    /// 识别是「把候选摆出来，挑一条落下去」，刷新是「缺什么补什么，现有的一个字不动」。
    /// <para>
    /// 识别还要再看 <see cref="ItemIdentify.Supports"/>：服务器的 <c>Items/RemoteSearch</c> 只认电影、剧、合集、
    /// 预告片和音乐那几种 —— 季和单集没有「单独对哪一部片子」这回事（它们跟着所属的剧一起识别），文件夹和播放
    /// 列表也没有可对上的片子。给那几种摆一条「识别」，点下去只有 404。
    /// </para>
    /// </summary>
    private static List<ItemMenuEntry> Metadata(EmbyItem item, bool jellyfin, ItemMenuPermissions permissions)
    {
        // 编辑元数据对媒体库自己成立与否按服务器分：Emby 的 canEditInternal 把 CollectionFolder 列为
        // 不可编辑，网页端库卡上只有「编辑图像」；Jellyfin 的 canEdit 不排它，库卡上有「编辑元数据」。
        // 人物两边都成立（有名字、简介和照片），所以它不看 IsCatalogue。
        var rows = new List<ItemMenuEntry>(7);
        var person = item.Type == EmbyItemType.Person;
        var library = item.Type == EmbyItemType.CollectionFolder;
        var canEditMetadata = jellyfin ? JellyfinMenuRules.CanEdit(item, permissions) : CanEdit(permissions);
        if (canEditMetadata && (!library || jellyfin))
            rows.Add(new(ItemCommand.EditMetadata, jellyfin ? "编辑元数据" : "编辑元数据…"));

        // 人物不是「目录里的条目」，但它的照片、识别和刷新都作用在人物自己身上：从前和合集、删除、
        // 扫库一起被 IsCatalogue 收掉，是因为手上只有一张演职人员存根。现在人物页按 id 读回了完整条目，
        // 这三条才跟着放出来（Emby 网页端的人物菜单也有它们）。
        // 媒体库自己那张卡也一样：Emby 与 Jellyfin 网页端都有「编辑图像／修改图片」「刷新元数据」，
        // 它们作用在这个库身上；单库扫描仍只有 Emby 有独立的「扫描媒体库文件」。
        if (IsCatalogue(item) || person || library)
        {
            if (jellyfin ? JellyfinMenuRules.CanEditImages(item, permissions) : CanEdit(permissions))
                rows.Add(new(ItemCommand.ChangeCover, person
                    ? jellyfin ? "修改照片" : "修改照片…"
                    : jellyfin ? "修改图片" : "修改封面图…"));
            if (IsFile(item) && (jellyfin
                    ? JellyfinMenuRules.CanEditSubtitles(item, permissions)
                    : CanManageSubtitles(permissions)))
                rows.Add(new(ItemCommand.Subtitles, jellyfin ? "修改字幕" : "搜索字幕…"));
            if (ItemIdentify.Supports(item, jellyfin) && IsAdministrator(permissions)
                && (!jellyfin || JellyfinMenuRules.CanIdentify(item)))
            {
                rows.Add(new(ItemCommand.Identify, jellyfin ? "刮削元数据" : "识别"));

                // 2026-11-28 用户令：识别那一叠里加一条「移除识别…」。范围照网页端 canIdentify 那一份
                // （集和季都没有，它们跟着所属的剧走），另加服务器这一层：重置只有 Emby 有，人物不在
                // 其中（同 ItemBatch.Allowed）。确认之后才发，话在 ItemIdentify.RemovePrompt。
                if (ItemIdentify.SupportsRemoval(item, jellyfin))
                    rows.Add(new(ItemCommand.ResetMetadata, "移除识别…"));
            }
            if (jellyfin && JellyfinMenuRules.SupportsMediaInfo(item))
                rows.Add(new(ItemCommand.MoreMediaInfo, "媒体信息"));
            if (IsAdministrator(permissions) && (!jellyfin || JellyfinMenuRules.CanRefresh(item))
                && (jellyfin || !library || CanRefreshLibrary(item)))
                rows.Add(new(ItemCommand.RefreshMetadata, "刷新元数据"));
        }

        // 扫库：媒体库卡片扫的是这一个库（网页端的「扫描媒体库文件」），其余条目仍是整台服务器的
        // 「重新扫描媒体库」；演职人员不是库里的东西。
        if (library && !jellyfin)
        {
            if (IsAdministrator(permissions) && CanRefreshLibrary(item))
                rows.Add(new(ItemCommand.ScanLibraryFiles, "扫描媒体库文件"));
        }
        else if (item.Type != EmbyItemType.Person && IsAdministrator(permissions)
            && (!jellyfin || JellyfinMenuRules.CanRefresh(item)))
        {
            rows.Add(new(ItemCommand.ScanLibrary, "重新扫描媒体库"));
        }

        return rows;
    }

    private static List<ItemMenuEntry> Navigation(EmbyItem item) =>
        item.Type == EmbyItemType.Episode && item.SeriesId is { Length: > 0 }
            ? [new(ItemCommand.OpenSeries, "打开所属剧集")]
            : [];

    /// <summary>删除，单独一段摆在最后：它连磁盘上的文件一起删，不该和「刷新元数据」贴在一起被误点。</summary>
    private static List<ItemMenuEntry> Destructive(EmbyItem item, bool jellyfin, ItemMenuPermissions permissions) =>
        IsCatalogue(item) && CanDelete(permissions) && (!jellyfin || item.CanDelete != false)
            ? [new(ItemCommand.Delete, jellyfin ? JellyfinDeleteLabel(item) : "删除")]
            : [];

    /// <summary>
    /// 编辑这一条（编辑元数据、改封面）。官方网页端在条目没答 <c>CanEditItems</c> 时要求管理员；
    /// 这里只按账号策略判断，管理员未知就照旧显示，由服务器拒绝。
    /// </summary>
    private static bool CanEdit(ItemMenuPermissions permissions) => permissions.IsAdministrator != false;

    /// <summary>删这一条：看账号的删除策略；未知按可用处理。</summary>
    private static bool CanDelete(ItemMenuPermissions permissions) => permissions.CanDeleteContent != false;

    /// <summary>下载：看账号的下载策略；未知按可用处理。剧和季也走这一条。</summary>
    private static bool CanDownload(ItemMenuPermissions permissions) => permissions.CanDownload != false;

    /// <summary>
    /// 字幕：账号明确答能管字幕就放行；两个策略位都没答时退回管理员判断（官方网页端在没答时也要求管理员）。
    /// </summary>
    private static bool CanManageSubtitles(ItemMenuPermissions permissions) =>
        permissions.CanManageSubtitles == true
        || (permissions.CanManageSubtitles is null && permissions.IsAdministrator != false);

    /// <summary>识别、刷新元数据、扫库都要求管理员；未知按可用处理，由服务器拒绝。</summary>
    private static bool IsAdministrator(ItemMenuPermissions permissions) => permissions.IsAdministrator != false;

    /// <summary>The context-specific wording Jellyfin Web uses for its delete command.</summary>
    private static string JellyfinDeleteLabel(EmbyItem item) => item.Type switch
    {
        EmbyItemType.Series => "删除系列",
        EmbyItemType.Episode => "删除剧集",
        EmbyItemType.Playlist or EmbyItemType.BoxSet => "删除",
        _ => "删除媒体"
    };

    /// <summary>
    /// 删除之前那一句问话：标题和正文。
    /// <para>
    /// <b>这是整个客户端上唯一一句「按下去就没得恢复」的话</b>（<c>DELETE /Items/{id}</c> 连服务器磁盘上的文件
    /// 一起删），而它从前只活在外壳的代码后置里、一条测试都碰不到。2026-09-05 搬进 Core，钉的是三件事：话里
    /// 说清了删的是什么（片名）、说清了删到哪一步（磁盘上的文件、不可撤销），以及**一叠单集要多一句**。
    /// </para>
    /// <para>
    /// 那多出来的一句不是客套：在一部剧或者一季上按下删除，删掉的是里面每一集，而标题里的「剧」「季」两个字
    /// 说不出这件事 —— 少了它，一次点击和用户以为的事情差着二十四个文件。
    /// </para>
    /// <para>
    /// 类型名问不出来时退到「条目」而不是留空：标题会变成「删除这个」，读起来像句子断在半截上。
    /// </para>
    /// </summary>
    public static (string Title, string Body) DeletePrompt(EmbyItem item)
    {
        var what = item.DisplayTypeName is { Length: > 0 } kind ? kind : "条目";

        return ($"删除这个{what}",
            $"将从媒体库中删除「{item.Name}」，并把它在服务器磁盘上的文件一起删掉。此操作无法撤销。"
                + (IsEpisodeSet(item) ? "里面的所有单集都会被删除。" : ""));
    }

    private static IReadOnlyList<ItemMenuEntry> Selection(bool canSelect) =>
        canSelect ? [ItemMenuEntry.MultiSelect] : [];

    /// <summary>
    /// 把几段拼成一张菜单，段与段之间摆一条分隔线。空的段整段跳过 —— 不然屏上就是两条挨着的线，或者一条
    /// 开头、结尾的线，而那正是「哪几条不出现」这件事唯一会留下的痕迹。
    /// </summary>
    private static IReadOnlyList<ItemMenuEntry> Join(params IReadOnlyList<ItemMenuEntry>[] blocks)
    {
        var rows = new List<ItemMenuEntry>(16);

        foreach (var block in blocks)
        {
            if (block.Count == 0) continue;
            if (rows.Count > 0) rows.Add(ItemMenuEntry.Rule);
            rows.AddRange(block);
        }

        return rows;
    }
}
