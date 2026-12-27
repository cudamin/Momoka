namespace Momoka.Infrastructure;

/// <summary>
/// The areas selectable with <c>--probe-shell --probe-section</c>. Names are part of the CLI
/// contract and are matched case-insensitively; the probe maps every case to one of them.
/// </summary>
public static class ShellProbeSections
{
    public const string Shell = "shell";
    public const string Settings = "settings";
    public const string SettingsScroll = "settings-scroll";
    public const string Shortcuts = "shortcuts";
    public const string Shaders = "shaders";
    public const string Svp = "svp";
    public const string Library = "library";
    public const string LibraryControls = "library-controls";
    public const string PageTabs = "page-tabs";
    public const string LibraryPaging = "library-paging";
    public const string DetailCards = "detail-cards";
    public const string DetailLayout = "detail-layout";
    public const string Person = "person";
    public const string PersonLayout = "person-layout";
    public const string Search = "search";
    public const string SearchState = "search-state";
    public const string MoviePilot = "moviepilot";
    public const string MoviePilotSubscriptionDetail = "moviepilot-subscription-detail";
    public const string MoviePilotResources = "moviepilot-resources";
    public const string MoviePilotClientFeatures = "moviepilot-client-features";
    public const string MoviePilotDetailDelete = "moviepilot-detail-delete";
    public const string Calendar = "calendar";
    public const string AniBt = "anibt";
    public const string Accounts = "accounts";
    public const string Covers = "covers";
    public const string Favorites = "favorites";
    public const string Playback = "playback";
    public const string Metadata = "metadata";
    public const string Performance = "performance";
    public const string Journey = "performance-journey";
    public const string Scroll = "performance-scroll";
    public const string Lifetime = "performance-lifetime";
    public const string PreviewLayout = "preview-layout";
    public const string Materials = "materials";
    public const string PlexState = "plex-state";
    public const string PlexMenu = "plex-menu";
    public const string JellyfinLatest = "jellyfin-latest";
    public const string JellyfinUpload = "jellyfin-upload";
    public const string Music = "music";
    public const string MusicControls = "music-controls";
    public const string MusicLayout = "music-layout";
    public const string Motion = "motion";
    public const string MicroMotion = "micro-motion";
    public const string FnNasSubtitles = "fnnas-subtitles";
    /// <summary>手动离线试用，不属于自动全量探针，也不计自动检查通过数。</summary>
    public const string SearchPreview = "search-preview";
    /// <summary>飞牛媒体库顶部控件：居中、拆分排序方向键、浮层、筛选面板与布局切换。</summary>
    public const string FnNasToolbar = "fnnas-toolbar";
    /// <summary>飞牛媒体卡片更多菜单与新增弹窗：管理剧集、人物编辑、库文件视图、两键删除与库设置直达。</summary>
    public const string FnNasMenu = "fnnas-menu";
    /// <summary>Jellyfin 媒体库筛选面板：紧凑版式、胶囊互斥、双列值浮层、底栏与 10.10 参数缺口。</summary>
    public const string JellyfinFilter = "jellyfin-filter";
    /// <summary>Jellyfin 封面卡片更多菜单：从这里开始播放、全部下载、媒体信息弹窗、多选态与版本/权限差异。</summary>
    public const string JellyfinCardMenu = "jellyfin-card-menu";
    /// <summary>Emby 封面「更多」菜单、媒体信息弹窗与合集遗漏项弹窗（匿名离线）。</summary>
    public const string EmbyCardMenu = "emby-card-menu";

    public static readonly IReadOnlyList<string> All =
    [
        Shell, Settings, SettingsScroll, Shortcuts, Shaders, Svp, Library, LibraryControls, PageTabs, LibraryPaging, DetailCards, DetailLayout, Person, PersonLayout, Search, SearchState, MoviePilot, MoviePilotSubscriptionDetail, MoviePilotResources, MoviePilotClientFeatures, MoviePilotDetailDelete, Calendar, AniBt, Accounts, Covers, Favorites, Playback, Metadata, Performance, Journey, Scroll, Lifetime, PreviewLayout, Materials, PlexState, PlexMenu, JellyfinLatest, JellyfinUpload, Music, MusicControls, MusicLayout, Motion, MicroMotion, FnNasSubtitles, FnNasToolbar, FnNasMenu, JellyfinFilter, EmbyCardMenu, JellyfinCardMenu,
    ];

    /// <summary>复用原分区的控件用例。需要系统鼠标的用例保留原归属，未选时由报告列出。</summary>
    public static string? CaseSection(IReadOnlySet<string>? selected, string? section, bool requiresPointer)
    {
        // 只有显式标记的用例可进入副屏子分区。全量和原分区沿用原归属，父子同选只执行一次。
        if (section is PersonLayout or SearchState)
        {
            if (!requiresPointer && selected?.Contains(section) == true) return section;
            return section == PersonLayout ? Person : Search;
        }
        if (selected is null || section is null || requiresPointer || selected.Contains(section)) return section;
        return section switch
        {
            Library when selected.Contains(LibraryControls) => LibraryControls,
            DetailCards when selected.Contains(DetailLayout) => DetailLayout,
            Music when selected.Contains(MusicControls) => MusicControls,
            MoviePilotSubscriptionDetail when selected.Contains(MoviePilot) => MoviePilot,
            _ => section
        };
    }

    public static bool AllowsPointer(IReadOnlySet<string>? selected) => selected is null
        || selected.Contains(Library) || selected.Contains(Music) || selected.Contains(DetailCards);

    public static bool IsKnown(string name) =>
        All.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.Equals(SearchPreview, StringComparison.OrdinalIgnoreCase);

    public static string Usage => string.Join(", ", All) + $", {SearchPreview}（仅独立手动试用）";
}
