using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// One line of the sort menu: a key to choose, whether it is the one in force, and which way it runs.
/// <para>
/// The menu is a <c>ListView</c> in a flyout rather than a <c>MenuFlyout</c>, because the web client's
/// row is 「勾 + 字段名 + 方向箭头」 and a <c>MenuFlyoutItem</c> can draw a check or an icon but not a
/// second pressable thing at the right edge. Every decision that row needs is made here — which keys this
/// grid may offer, their order, which one is ticked, which arrow it carries — so the page's loop is a
/// translation with no judgement in it and the list can be read without a window on screen.
/// </para>
/// </summary>
/// <param name="Option">The key.</param>
/// <param name="IsChecked">Whether this is the key in force.</param>
/// <param name="Descending">Which way it runs; only drawn on the ticked row.</param>
public sealed record SortEntry(EmbySortOption Option, bool IsChecked, bool Descending, bool CanReverse = true)
{
    /// <summary>What the row says.</summary>
    public string Label => Option.Label;

    /// <summary>The tick, or nothing at all — the empty column is what keeps the labels aligned.</summary>
    public Visibility CheckVisibility => IsChecked ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The direction arrow, only on the row in force.</summary>
    public Visibility ArrowVisibility => CanReverse ? CheckVisibility : Visibility.Collapsed;

    /// <summary>The arrow itself: the same two glyphs the toolbar's sort button uses.</summary>
    public string Glyph => char.ConvertFromUtf32(Descending ? 0xE70D : 0xE70E);

    /// <summary>What pressing the arrow does, for its accessible name.</summary>
    public string ArrowName => Descending ? UiText.Translate("改为升序") : UiText.Translate("改为降序");
}

/// <summary>
/// 一格筛选条：屏上那句话，加上点掉它这个动作。<see cref="FilterChip"/> 是 Core 那半（这一格是什么、点掉它
/// 要动哪一处），这里加上的只有 <c>x:Bind</c> 要的那个命令。
/// <para>
/// 单独一个类型而不是直接把 <see cref="FilterChip"/> 摆上屏：那一格是 Core 里的一个记录，给它挂一个
/// <c>RelayCommand</c> 就等于把 UI 的东西装进 Core。
/// </para>
/// </summary>
public sealed partial class FilterChipRow
{
    private readonly Action<FilterChip>? _dropChip;
    private readonly Action? _drop;
    private readonly string? _label;

    internal FilterChipRow(FilterChip chip, Action<FilterChip> drop)
    {
        Chip = chip;
        _dropChip = drop;
    }

    /// <summary>飞牛那一套筛选不是 <see cref="FilterChip"/>：它只给一句屏上的字和一个去掉它的动作。</summary>
    internal FilterChipRow(string label, Action drop)
    {
        _label = label;
        _drop = drop;
    }

    internal FilterChip? Chip { get; }

    public string Label => Chip?.Label ?? _label ?? "";

    /// <summary>读屏软件念出来的那一句：光一个片名念不出「点它会怎样」。</summary>
    public string AutomationName => UiText.Format("去掉筛选：{0}", Label);

    [RelayCommand]
    private void Drop()
    {
        if (Chip is { } chip) _dropChip?.Invoke(chip);
        else _drop?.Invoke();
    }
}

/// <summary>收藏页账号筛选浮层的一行；<see cref="Key"/> 为 null 代表全部账号。</summary>
public sealed record FavoriteAccountEntry(string? Key, string Label, bool IsChecked)
{
    public Visibility CheckVisibility => IsChecked ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// A library, a folder, a season, a person's credits or a set of search results: one grid, whose only
/// difference from the next is the <see cref="LibraryRequest"/> behind it.
/// <para>
/// The paging is hand-written on purpose. <c>ISupportIncrementalLoading</c> is honoured only by the
/// ListViewBase controls; <c>ItemsView</c> and <c>ItemsRepeater</c> ignore it, so the collection would
/// have implemented an interface nothing calls. The page watches its own scroll offset instead and asks
/// here for the next page — which is the one part of this that has to stay in the view, because how far
/// down a list the user is is not something a view model can know.
/// </para>
/// <para>
/// 需求 4 (sort) and 需求 5 (filters) both live here rather than in their controls. Both outlive the
/// flyout they are set from: they go into every query, into the button that shows them, and into
/// settings, so the flyout is the one place that must not own them.
/// </para>
/// </summary>
public sealed partial class LibraryViewModel : PageViewModel
{
    private const string Category = "媒体库";

    /// <summary>Segoe Fluent codepoints; see the note in <see cref="CardItem"/> on why numbers.</summary>
    private const int AscendingIcon = 0xE70E;
    private const int DescendingIcon = 0xE70D;

    /// <summary>
    /// <see cref="_total"/> before the first page comes back, which is what
    /// <see cref="HasMore"/> reads as 「ask and find out」.
    /// </summary>
    private const int NotLoaded = -1;
    private RemovedMedia _removed = new();
    private int _rawReadEnd;

    internal void RememberRemoved(EmbyItem item)
    {
        _rawReadEnd = Math.Max(_rawReadEnd, WindowEnd);
        _removed.Remember(item);
        _queries.Cancel();
        _queryToken = _queries.Begin();
        foreach (var card in Cards.Where(card => _removed.Hides(card.Item)).ToArray())
        {
            card.AbandonPoster();
            Cards.Remove(card);
        }
    }

    /// <summary>An accepted deletion remains true after the initiating page has been released.</summary>
    internal void ConfirmBatchDeletion(EmbyItem item) => _removed.Remember(item);

    /// <summary>
    /// Which grid this is: the navigation payload, and at the same time the witness that
    /// <see cref="Attach"/> has run. The four services below arrive in that same call as non-nullable
    /// parameters, so the one gate every entry point already had covers all five.
    /// </summary>
    private LibraryRequest? _request;
    private IShellActions? _actions;

    private ISettingsService? _settings;
    private EmbyImageStore? _images;
    private IServerCapabilities? _capabilities;

    private Version? SourceServerVersion => _scope?.IsCurrent == true ? _capabilities?.ServerVersion
        : Version.TryParse(_scope?.Connection.ServerVersion, out var version) ? version : null;

    /// <summary>Total the server reported; <see cref="NotLoaded"/> until the first page has come back.</summary>
    private int _total = NotLoaded;

    /// <summary>
    /// 需求 5：what the filter panel is set to. Owned here rather than by the panel, because it outlives
    /// the flyout: it goes into every query, into the badge, and into settings.
    /// </summary>
    private ItemFilters _filters = new();

    /// <summary>
    /// Set while <see cref="SortDescending"/> is being pushed to match a key's default, so its own
    /// change handler does not fire a second reload of the query the key change is already reloading.
    /// </summary>
    private bool _syncingDirection;
    private readonly LoadGeneration _queries = new();
    private readonly LoadGeneration _jumps = new();
    private CancellationToken _queryToken;
    private EmbySessionScope? _scope;
    private EmbySessionScope? _defaultScope;
    private IReadOnlyList<EmbySessionScope> _sources = [];
    private IReadOnlyList<SnapshotSource> _sourceTokens = [];
    private IReadOnlyList<EmbySessionScope> _favoriteAccounts = [];
    private AggregateQueryCursor? _cursor;
    private readonly HashSet<string> _resumeRead = new(StringComparer.Ordinal);
    private BrowseSnapshotStore? _snapshots;
    private string? _snapshotKey;
    private bool _restoredFromCache;
    private string? _retainedNavigationKey;
    private string? _retainedPreferences;
    private long _retainedPermissionRevision;
    private bool Aggregated => _sources.Count > 1;
    // 单来源继续观看同样按服务器消费量计数；补入的下一集只占显示槽，不占 Resume 偏移。
    private bool UsesQueryCursor => Aggregated || IsResumePage || _request?.IsSearch == true;
    private bool SourcesAvailable => _sources.Any(source => source.IsAvailable);
    private bool _active;
    private bool _firstPage;
    private bool _pageFailed;

    public LibraryViewModel()
    {
        Heading = UiText.Translate("媒体库");
        EmptyNotice = UiText.Translate("这里没有内容");
        SearchText = "";
        SortKey = EmbySortBy.Name;
        SortLabel = EmbySortBy.LabelOf(EmbySortBy.Name);
        FilterTooltip = UiText.Translate("筛选");
        CardWidth = Momoka.Infrastructure.CardSize.PosterWidth;
        Cards.CollectionChanged += OnSearchCardsChanged;
        // 每次一页真正到达之后写快照；放在事件里而不是 LoadAsync 里，让「读取」和「记住读到了什么」
        // 各自只有一处，源链接夹具也能继续只提取加载流程。
        PageArrived += CaptureSnapshot;
        UpdateSearchGroupMetrics();
    }

    /// <summary>
    /// Raised after a page of rows has been added. The page answers it by asking for one more if the
    /// window is still not full; see <see cref="LibraryPage"/>.
    /// </summary>
    internal event Action? PageArrived;

    /// <summary>
    /// 筛选、排序或分区切换会把整面墙重查一遍：在旧行被清掉之前发一次，页面据此给第一批结果留一段
    /// 整墙淡入。分页追加不走这里 —— 滚动加载更多只加行，不该整面重播。
    /// </summary>
    internal event Action? ResultsReset;

    public ObservableCollection<CardItem> Cards { get; } = [];

    /// <summary>
    /// 这一页的名字（库名、文件夹名、人名、搜索词）。**页头 2026-09-11 删掉之后它不再上屏** —— 留着是因为
    /// 日志和自检拿它认人（<c>LibraryPage.HeadingText</c>：<c>--show-library</c> 那几行、自检的「媒体库页面
    /// 「电影」N 张卡片」）。要删它得先给这两处另找一个说法。
    /// </summary>
    [ObservableProperty]
    public partial string Heading { get; set; }

    /// <summary>
    /// 这一面网格上每张卡建出来、画出来的宽度，固定是 <see cref="CardSize.PosterWidth"/>（装机那一档 170）。
    /// <para>
    /// The grid used to be the one place the setting did not reach: the markup carried
    /// <c>CardWidth="170" PosterHeight="255" MinItemWidth="170"</c> as literals, so moving 设置 → 海报宽度
    /// resized the home page's rows and left the library — the page the setting is obviously about —
    /// exactly as it was. The view model owned the number from then on; 2026-09-05 the setting itself was
    /// deleted and the number settled back to the one constant every page shares. The property stays
    /// because the pages and the self-check read the width here, and <see cref="RowHeight"/> and
    /// <see cref="CellWidth"/> ride on its announcement.
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowHeight))]
    [NotifyPropertyChangedFor(nameof(CellWidth))]
    public partial int CardWidth { get; set; }

    /// <summary>
    /// How tall one cell of the grid has to be: the picture plus the text under it — the title, the field
    /// line, and the extra line when 宣传语 or 概要 is switched on.
    /// Computed rather than typed in, which is how the old markup's <c>MinItemHeight="308"</c> came to
    /// be six pixels short of the card it was sizing. Same arithmetic as
    /// <see cref="CardShelf.RowHeight"/>, for the same reason.
    /// </summary>
    public double RowHeight => LibraryCardMetrics.Height(View, CardBuildWidth, Section, IndexKind)
        + (IndexKind == LibraryIndexKind.None ? Momoka.Infrastructure.CardSize.Chrome : LibraryIndexCards.TextHeight)
        + NoteHeight
        + (IsCardFrameView ? LibraryCardMetrics.CardFrameChrome : 0);

    /// <summary>Jellyfin's two card layouts draw their artwork and text on a card surface.</summary>
    internal bool IsCardFrameView => View is LibraryView.PosterCard or LibraryView.ThumbCard;

    /// <summary>多出来的那一行字（宣传语或概要）占的高度；没勾这两项就是 0。</summary>
    private double NoteHeight => Fields.Contains(LibraryField.Tagline) || Fields.Contains(LibraryField.Overview) ? 18 : 0;

    /// <summary>The cell width the live layout should be using, in the current view.</summary>
    /// <remarks>
    /// Read by 海报 and 缩略图 only. 列表 lays out with a <c>StackLayout</c> — a row spans the page, and
    /// nothing but the page's own width can say how wide that is — so neither measurement reaches it.
    /// </remarks>
    public double CellWidth => CardBuildWidth;

    /// <summary>The <c>SortBy</c> value currently in effect.</summary>
    internal string SortKey { get; private set; }

    /// <summary>What the sort button says. Set together with <see cref="SortKey"/>; see <see cref="ShowSort"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolbarSortLabel))]
    public partial string SortLabel { get; set; }

    /// <summary>
    /// Bound two-way to the button's toggle half, so clicking it is a sort change rather than a picture
    /// of one. The glyph and the tooltip are derived from it by the generator, which is what stops the
    /// three from ever disagreeing — the old code set all three by hand in one method and had to be
    /// trusted to call it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortGlyph))]
    [NotifyPropertyChangedFor(nameof(SortTooltip))]
    public partial bool SortDescending { get; set; }

    public string SortGlyph => Glyph(SortDescending ? DescendingIcon : AscendingIcon);

    public string SortTooltip => SortDescending ? UiText.Translate("降序，点击改为升序") : UiText.Translate("升序，点击改为降序");

    /// <summary>
    /// 最近一次扣除滚动条和字母条后的墙宽，0 表示尚未测量。
    /// </summary>
    private double _gridWidth;
    private int _gridTarget = Momoka.Infrastructure.CardSize.PosterWidth;
    private (int Columns, int Cell) _gridFit = (1, Momoka.Infrastructure.CardSize.PosterWidth);

    /// <summary>
    /// 这一面墙现在的整套显示设置：视图、图像大小、分组、显示字段。网页端那颗齿轮里的四组东西，
    /// 一个库一份 —— 电视剧库和电影库互不影响（见 <see cref="RestoreDisplay"/>）。
    /// <para>
    /// 换一个形状就要按新尺寸重建卡片：解码宽度必须跟着画出来的宽度走，否则每一张都是糊的。
    /// 两种格子的量法也都挂在它上面：形状决定卡片多大，而一个还按旧形状算的格子会把新卡片裁掉一截。
    /// </para>
    /// </summary>
    private LibraryDisplay _display = new();
    private LibraryView? _fnNasCardView;

    /// <summary>这一面墙的视图形状。改它走 <see cref="ApplyDisplay"/>，不要直接赋值。</summary>
    public LibraryView View => IsFnNas && _request?.Row is null && _request?.IsSearch != true && _request?.PersonId is null
        ? FnNasLibraryDisplay.EffectiveView(_display, CollectionType, IsFolderDrillDown) : _display.View;

    /// <summary>网页端「图像大小」那一档。</summary>
    public LibraryCardSize CardSize => _display.CardSize;

    /// <summary>网页端「将项目分组到合集中」。</summary>
    public bool GroupIntoCollections => _display.GroupIntoCollections;

    /// <summary>
    /// 这一面墙要显示的字段，顺序按这一页的表（见 <see cref="LibraryDisplayCatalog.Applied"/>）。
    /// 存下来的那一份是整库共用的，别的页独有的字段（文件夹页的文件名、集页的集号）在这里被滤掉 ——
    /// 那些字段在别的页上没有开关，漏过来就是一段关不掉的字。
    /// </summary>
    public IReadOnlyList<LibraryField> Fields => _fields;

    private IReadOnlyList<LibraryField> _fields = [];

    /// <summary>设置面板读的那一份副本；改动请走 <see cref="ApplyDisplay"/>。</summary>
    internal LibraryDisplay Display => _display.Clone();

    /// <summary>What the view button shows; see <see cref="ViewGlyphOf"/>.</summary>
    public string ViewGlyph => Glyph(ViewGlyphOf(View));

    public string ViewLabel => UiText.Translate(LibraryDisplayCatalog.LabelOf(View));

    /// <summary>Segoe Fluent codepoints for the view shapes.</summary>
    internal static int ViewGlyphOf(LibraryView view) => view switch
    {
        LibraryView.Thumb or LibraryView.ThumbCard => 0xE8A9,   // 网格（宽格）
        LibraryView.List => 0xE8FD,    // 列表
        LibraryView.Table => 0xE8FD,   // 表格
        LibraryView.Banner => 0xE7C4,  // 横幅
        LibraryView.Disc => 0xE958,    // 光盘
        LibraryView.Logo => 0xE8D2,    // 徽标
        _ => 0xE80A                    // 平铺（海报 / 海报卡片）
    };

    /// <summary>Whether this grid draws a 16:9 still rather than a poster.</summary>
    internal bool ViewIsWide => View is LibraryView.Thumb or LibraryView.ThumbCard or LibraryView.Logo
        or LibraryView.List or LibraryView.Table;

    /// <summary>
    /// 当前窗口给卡片的实际宽度。图像大小只作目标，列数、格宽和行高使用同一份计算；
    /// 量到窗口宽度后原地更新卡片几何，图片刷新单独防抖。
    /// </summary>
    internal int CardBuildWidth => _gridFit.Cell;

    /// <summary>原生布局与现有诊断共用的格宽，不再把图像大小档位当作布局最小宽。</summary>
    internal int CardMinWidth => CardBuildWidth;

    /// <summary>图像大小那一档给的目标宽度；窄窗可以略小，避免少排一列后封面骤大。</summary>
    private int MinimumCardWidth => LibraryCardMetrics.Width(View, CardSize, Section, IndexKind);

    /// <summary>
    /// 这张卡是不是 16:9 的宽卡（<see cref="CardItem"/> 拿它挑图、也拿它算高）。
    /// <para>
    /// 索引页不由「视图」决定，而由**服务器给这两类条目存的图是什么形状**决定：播出平台的台标存在 Thumb 里
    /// （16:9），类型的四格封面是方图。见 <see cref="LibraryIndexCards"/>。
    /// </para>
    /// </summary>
    internal bool CardBuildWide => IndexKind == LibraryIndexKind.Studio
        || IndexKind == LibraryIndexKind.None
        && (ViewIsWide || Section == LibrarySection.Episodes && View is LibraryView.Poster or LibraryView.PosterCard);

    /// <summary>
    /// 这一面墙取图的先后顺序。网页端七种视图各要各的图：海报要竖图、横幅图要 Banner、光盘封面要
    /// Disc、徽标与缩略图要背景图（Backdrop），取不到再往后退一格。空数组就是让卡片按自己的老规矩挑
    /// （竖卡先要 Primary、宽卡先要 Thumb）。
    /// <para>
    /// 索引页也不由视图决定：类型要它自己的 Primary（四格封面），播出平台先要 Thumb（台标存的那一格）。
    /// </para>
    /// </summary>
    internal IReadOnlyList<string> CardImageTypes => IndexKind != LibraryIndexKind.None
        ? LibraryIndexCards.ImageTypes(IndexKind)
        : View switch
        {
            LibraryView.Banner => ["Banner", "Backdrop", "Primary"],
            LibraryView.Disc => ["Disc", "Primary"],
            LibraryView.Logo => ["Backdrop", "Thumb"],
            LibraryView.ThumbCard => [EmbyImageStore.Thumb, EmbyImageStore.Backdrop],
            _ => []
        };

    /// <summary>
    /// 这一页是哪一种索引页（类型 / 播出平台 / 不是）。**一切「索引页特别怎么办」的判断都从它出发**，
    /// 别再各处写一遍 <c>Section == Genres || Section == Studios</c> —— 那样漏掉下钻那一层的情况，就会把
    /// 「类型 → 动画」那一页也当成索引页（2026-10-18 差点那么写）。
    /// </summary>
    internal LibraryIndexKind IndexKind => IsSectionLibrary
        ? LibraryBrowse.IndexKind(Section, _request!.BrowseGroup) : LibraryIndexKind.None;

    /// <summary>How many filters are on, for the badge on the filter button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterBadgeVisibility))]
    [NotifyPropertyChangedFor(nameof(FilterButtonWidth))]
    public partial int FilterCount { get; set; }

    public Visibility FilterBadgeVisibility => Show(FilterCount > 0);
    public double FilterButtonWidth => IsFnNas || IsJellyfinListPage ? FilterCount > 0 ? 84 : 70 : FilterCount > 0 ? 52 : 32;

    /// <summary>飞牛那一套筛选的选择；Emby 的 <see cref="_filters"/> 对它无效。</summary>
    private readonly FnNasFilterSelection _fnNasFilters = new();
    private CancellationTokenSource? _fnNasFilterLifetime;

    /// <summary>飞牛筛选面板在屏上、正在读标签、以及它自己那几行。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FnNasFilterVisibility))]
    public partial bool FnNasFilterOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FnNasFilterLoadingVisibility))]
    public partial bool FnNasFilterLoading { get; set; }

    public ObservableCollection<FnNasFilterRow> FnNasFilterRows { get; } = [];

    public Visibility FnNasFilterVisibility => Show(IsFnNas && _request?.PersonId is null && FnNasFilterOpen);
    public Visibility FnNasFilterTextVisibility => Show(IsFnNas && _request?.PersonId is null);
    public Visibility FnNasFilterLoadingVisibility => Show(FnNasFilterLoading);

    internal bool IsFnNas => _scope?.Connection.IsFnNas == true;

    /// <summary>This grid belongs to a Jellyfin server; its tabs, sorts, filters and layouts are Jellyfin Web's.</summary>
    internal bool IsJellyfin => _scope?.Connection.IsJellyfin == true;

    /// <summary>
    /// 工具栏底下那一行筛选条，一条筛选一格。见 <see cref="EmbyFilterBy.Chips"/>：那颗按钮上的数字说「筛了
    /// 几条」，这一行说「筛的是哪几条」，而且每一格自己能被点掉。
    /// </summary>
    public ObservableCollection<FilterChipRow> FilterChips { get; } = [];

    public Visibility FilterChipsVisibility => Show(
        LibraryFilterChips.ShowsActiveChips(IsFnNas) && FilterChips.Count > 0 && FilterVisibility == Visibility.Visible);

    /// <summary>
    /// Whether the letter bar belongs on this grid — Emby's own rule: name-ordered, and enough rows
    /// that jumping is worth the trip. Recomputed on every page arrival, because the count is what
    /// the second half of the rule reads.
    /// <para>
    /// **索引页也算在内**（2026-10-18 用户令）：类型与播出平台本来就是按名字排的清单，本机 133 个台正是
    /// 最该有字母条的那一页；从前 `!IsBrowseIndex` 把这两页一起挡掉了，理由是「索引页没有排序」，
    /// 而实际上 `LibraryBrowse.Query` 给它们的排序恒为名称升序，判据的第二半（名称序）自己就成立。
    /// 跳转的计数走 `/Genres` 与 `/Studios`（见 <see cref="CountAsync"/>），与这一页翻页的是同一个端点。
    /// </para>
    /// </summary>
    public Visibility AlphaVisibility => Show(
        !Aggregated && !IsUpcomingPage && !IsFavoritesPage && Section != LibrarySection.Recommended
        && Section != LibrarySection.Collections && !IsJellyfinNextUpPage && !IsServerPlaylistPage
        && (IsPlex ? PlexHasAlphabet : SupportsBrowseConditions) && _request?.IsSearch != true && IsNameSortInForce
        && (!IsJellyfin || JellyfinLibrary.HasAlphabetPicker(CollectionType, Section))
        && !SortDescending
        // 筛着的时候总数可能只剩几部，这一列必须留着：再点同一格是唯一的取消方式（Jellyfin 也这样）。
        && (AlphaPrefix is not null || _total is > 30));

    /// <summary>
    /// 字母条这一列到底写什么。**空列表＝照旧写 #、A…Z**（Plex、Jellyfin、飞牛与还没问到的时候）。
    /// <para>
    /// Emby 换成服务器答的**首字**（<c>/Items/Prefixes</c>），这是 2026-12-10 用户令「emby库的侧边筛选栏
    /// 要和网页端一致」的全部内容：网页端那一列在中文库里就是 阿、奥、八…，不是二十六格字母 ——
    /// 它按库里真有的一组组首字画，字母只在真有英文条目时才出现（本机电影库回 46 个前缀，
    /// 末尾的 F、V 就是英文片名的首字母）。
    /// </para>
    /// <para>
    /// 组与组之间按服务器排序分界，所以「第 n 个前缀」既是按钮的文字，也是跳转要找的那一组第一项
    /// （计数仍走 <c>NameStartsWithOrGreater</c>，见 <see cref="JumpToAsync"/>）。
    /// </para>
    /// </summary>
    public IReadOnlyList<string> AlphaLetters => _alphaLetters;

    private IReadOnlyList<string> _alphaLetters = [];

    /// <summary>已经拿到首字的那一份查询的指纹；<c>null</c> 表示这一份还没问过。</summary>
    private string? _alphaKey;

    /// <summary>正在问的那一份，重复的页落定不再发第二趟。</summary>
    private string? _alphaLoading;

    /// <summary>
    /// 正在按哪个首字筛（Jellyfin 网页端 alphaPicker 的 <c>NameStartsWith</c>）。<c>null</c>＝不筛，
    /// 那一列一格都不亮 —— 「默认不选中」就是这一格为空（2026-12-11 用户令）。
    /// </summary>
    internal string? AlphaPrefix => _request?.AlphaPrefix;

    /// <summary>
    /// 点了一格字母，按当前平台各自网页端的口径走。Jellyfin 是**精准筛选**：
    /// <c>alphaPicker.js</c> 的 <c>onAlphaPickerClick</c> 是 <c>(this._currentValue || '').toUpperCase()
    /// === value.toUpperCase() ? this.value(null, true) : this.value(value, true)</c> —— 点同一格＝取消，
    /// 点别的＝换成它；值写进查询的 <c>NameStartsWith</c>（<c>#</c> 写 <c>NameLessThan='A'</c>），列表整份
    /// 重查。<c>updateControls</c> 的高亮也只读这个参数，所以滚到哪儿都不影响亮哪格。
    /// <para>
    /// Emby 不是这套：本机 4.10.1.0 的 <c>modules/tabbedview/listcontroller.js</c> 把点击交给
    /// <c>trySelectValue</c>，用 <c>NameStartsWithOrGreater</c> 数行后 <c>scrollToIndex</c> —— 是跳转，
    /// 不筛掉别的条目。所以这里只接管 Jellyfin，其余平台返回 false，调用方仍走
    /// <see cref="JumpToAsync"/>。两条路径各按各自网页端，2026-12-11 用户令「复刻 emby 和 Jellyfin 各自
    /// 的媒体库侧边栏筛选功能，点击结果和网页端一致」。
    /// </para>
    /// </summary>
    /// <returns>这一页认不认这种筛法。Jellyfin 的库页与 list 页（<c>list.js</c>）认；Emby、Plex、飞牛
    /// 与索引页（问 <c>/Genres</c>、<c>/Studios</c>）返回 false，调用方退回原来的滚动跳转。</returns>
    internal bool ChooseAlphaPrefix(string letter)
    {
        if (_request is not { } request || !CanFilterByAlpha) return false;

        var next = string.Equals(AlphaPrefix, letter, StringComparison.Ordinal) ? null : letter;
        if (string.Equals(next, AlphaPrefix, StringComparison.Ordinal)) return true;

        request.AlphaPrefix = next;
        OnPropertyChanged(nameof(AlphaPrefix));
        OnPropertyChanged(nameof(AlphaVisibility));
        ResultsReset?.Invoke();
        Requery();

        Log.Debug(Category, next is null ? "字母筛选：全部" : $"字母筛选：{next}");
        return true;
    }

    /// <summary>
    /// 换排序、翻方向或切分类时把字母筛选撤掉：那一列只在名称序里出现，筛还留着就成了一颗取消不了的
    /// 筛选。Jellyfin 网页端换排序只把栏藏起来、查询里的 <c>NameStartsWith</c> 仍然生效，这里不学那
    /// 一半 —— 藏起来的筛选没法取消。
    /// </summary>
    private void ClearAlphaPrefix()
    {
        if (_request is not { AlphaPrefix: not null } request) return;

        request.AlphaPrefix = null;
        OnPropertyChanged(nameof(AlphaPrefix));
        OnPropertyChanged(nameof(AlphaVisibility));
    }

    /// <summary>
    /// 哪几页能用 <c>NameStartsWith</c>／<c>NameLessThan</c> 筛：Jellyfin 的库页与 list 页。Emby 点一格
    /// 是滚动跳转（见 <see cref="ChooseAlphaPrefix"/>）；Plex／飞牛各有自己的查询语言；收藏、主页某一排
    /// 点进来的页与索引页也各有身份。这些页都不发筛选参数，继续走滚动跳转。
    /// <para>
    /// 判据挂在 <see cref="AlphaVisibility"/> 上：栏没画出来（不是名称序、页面上没有这一列）就没有可点的
    /// 格子；Jellyfin list 页（<c>list.js</c>）也在这条里，它的查询对文件夹子项同样带
    /// <c>NameStartsWith</c>。
    /// </para>
    /// </summary>
    private bool CanFilterByAlpha => _active && IsJellyfin && (IsSectionLibrary || IsJellyfinListPage)
        && !IsBrowseIndex && AlphaVisibility == Visibility.Visible;

    /// <summary>Jellyfin 库页这一趟要带上的精准筛选；其它页面与平台为 <c>null</c>（不发这两个参数）。</summary>
    private string? JellyfinAlpha => CanFilterByAlpha && AlphaPrefix is { Length: > 0 } prefix ? prefix : null;

    /// <summary>
    /// Jellyfin's name sort carries a year tie-breaker (<c>SortName,ProductionYear</c>) and the mixed
    /// library's default starts with <c>IsFolder</c>; both are still name orderings for the letter bar.
    /// </summary>
    private bool IsNameSortInForce => IsPlex ? PlexHasAlphabet : IsJellyfin ? JellyfinLibrary.IsNameSort(SortKey) : SortKey == EmbySortBy.Name;

    /// <summary>For the self-check: the letter bar's first half, in the active server's own sort language.</summary>
    internal bool NameSortInForce => IsNameSortInForce;

    /// <summary>
    /// 这台服务器认不认 Emby 那套浏览条件 —— 字母跳转、筛选面板、按库记住筛选。飞牛与 Plex 各有自己的
    /// 查询语言，装不出同一套条件，所以这三样在它们名下一起收起来（排序仍按各自支持的那几档单独裁剪，
    /// 见 <see cref="SupportsSort"/>）。
    /// </summary>
    private bool SupportsBrowseConditions => _scope?.Connection.IsFnNas != true && _scope?.Connection.IsPlex != true;

    /// <summary>飞牛有自己的一套标签筛选；Emby 那套条件与 Plex 仍按原样收起。</summary>
    private bool SupportsFilterPanel => IsPlex ? PlexHasFilters : IsFnNas || SupportsBrowseConditions;

    /// <summary>Whether this grid has anything the player could start, for the two play buttons.</summary>
    /// <remarks>
    /// 文件夹页摆的是文件夹本身，它们不可播；可播的东西在下面，播放全部按文件夹递归取（见
    /// <see cref="ReadFolderPlayablePageAsync"/>），所以这一页只要不是空页就有东西可播。
    /// </remarks>
    internal bool HasPlayable => _active && SourcesAvailable && _firstPage && !Busy
        && (Section == LibrarySection.Folders || IsFolderDrillDown
            ? Cards.Count > 0
            : Cards.Any(card => card.Item.IsPlayable));

    protected override void BusyChanged()
    {
        RowsArrived();
        RefreshUpcomingState();
    }

    // ---------------------------------------------------------------- 播放命令

    /// <summary>CanExecute is read off the loaded rows: an empty grid or one of folders only offers
    /// nothing to start, and a button that promises 播放全部 and plays nothing is worse than one that
    /// stays grey until the first page lands.</summary>
    [RelayCommand(CanExecute = nameof(HasPlayable))]
    private Task PlayAll() => PlayAllAsync();

    [RelayCommand(CanExecute = nameof(HasPlayable))]
    private Task PlayRandom() => PlayRandomAsync();

    /// <summary>Called by the page after a page of rows lands, when the two commands' answer and the
    /// letter bar's rule both change. The collection itself is not watched: the page already has an
    /// event for this exact moment.</summary>
    internal void RowsArrived()
    {
        OnPropertyChanged(nameof(WindowStart));
        OnPropertyChanged(nameof(WindowEnd));
        OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(TotalLabel));
        // 两颗播放键在不在，看的是这一页有没有可播的行（见 DirectPlayVisibility）。
        OnPropertyChanged(nameof(DirectPlayVisibility));
        OnPropertyChanged(nameof(PlayRandomVisibility));
        PlayAllCommand.NotifyCanExecuteChanged();
        PlayRandomCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AlphaVisibility));
        OnPropertyChanged(nameof(ExtendedSearchCategoriesVisibility));
        RefreshAlphaLetters();
    }

    /// <summary>
    /// 这一页的字母条该写哪些字：Emby 问服务器，其余照旧。判据、比价与失败都收在这里 ——
    /// 页面只认 <see cref="AlphaLetters"/>。
    /// <para>
    /// 只在栏真的要显示时才问：排序不是名称序、条目不够多、搜索页上，那一列根本不存在，多跑一趟是白花。
    /// 同一份查询只问一次（指纹相同就跳过），翻页不会把它再要一遍；筛选、排序、分区任何一处变了，
    /// 指纹跟着变，自然会重问。
    /// </para>
    /// <para>
    /// **「先别画」不等于「换个字表」**：2026-12-11 用户令「选了其他排序方式后再切回标题侧边栏会变回
    /// # A B C…」。从前这一处与「不支持首字的平台」共用一条清空分支，字表被抹成空、指纹却留了下来，
    /// 于是切回名称序时指纹相同、不再问服务器，栏就落回了 `SetLetters` 的 A–Z 兜底。现在分开：
    /// 只有这台服务器/这一页**本来就不写首字**时才清空并连指纹一起清（下次进来重问）；栏只是暂时
    /// 不该出现时什么都不动，切回来就能直接沿用已拿到的首字。
    /// </para>
    /// </summary>
    private void RefreshAlphaLetters()
    {
        // A–Z 对这几家就是正解，不是「还没问到」：字表要真空着，指纹也一并清掉。
        if (_request is null || IsJellyfin || IsPlex || IsFnNas || _scope?.Connection.IsFnMusic == true || IsBrowseIndex)
        {
            _alphaKey = null;
            _alphaLoading = null;
            PublishAlphaLetters([]);
            return;
        }

        // 栏此刻不该出现（排序不是名称序、条目不够多、搜索页、作用域还没就绪）：保留已经拿到的首字。
        if (AlphaVisibility != Visibility.Visible || _scope is not { IsAvailable: true } scope
            || BuildQuery(0) is not { } source)
        {
            return;
        }

        var key = AlphaKeyOf(source);
        if (key == _alphaKey || key == _alphaLoading) return;

        _alphaLoading = key;
        var token = _queryToken;
        _ = LoadAlphaLettersAsync(scope, source, key, token);
    }

    /// <summary>
    /// 把「这一份查询是不是同一份」压成一个串：排序、作用域与筛选都在里面，翻页参数不在。
    /// <para>
    /// **字母筛选本身不在内**：那一列写的是整库的首字，点 阿 之后不该只剩「阿」一格 ——
    /// 网页端 <c>getPrefixes</c> 也把 <c>NameStartsWith</c>／<c>NameLessThan</c> 一并抹掉。
    /// </para>
    /// </summary>
    private static string AlphaKeyOf(ItemQuery source) => string.Join('&', source.ToParameters()
        .Where(pair => pair.Key is not ("StartIndex" or "Limit" or "Fields" or "NameStartsWith" or "NameLessThan"))
        .Select(pair => $"{pair.Key}={pair.Value}"));

    private void PublishAlphaLetters(IReadOnlyList<string> letters)
    {
        if (_alphaLetters.Count == letters.Count && _alphaLetters.SequenceEqual(letters)) return;
        _alphaLetters = letters;
        OnPropertyChanged(nameof(AlphaLetters));
    }

    private async Task LoadAlphaLettersAsync(EmbySessionScope scope, ItemQuery source, string key, CancellationToken token)
    {
        try
        {
            var letters = await scope
                .ExecuteAsync((client, ct) => client.GetAlphaPrefixesAsync(source, ct), token)
                .ConfigureAwait(true);
            if (!QueryCurrent(token)) return;
            _alphaKey = key;
            PublishAlphaLetters(letters);
            Log.Debug(Category, $"字母条首字 {letters.Count} 个：{string.Join('、', letters)}");
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            // 问不到就照旧写 A–Z：一列字母总比一条空栏好，也不值得为它在页面上报错。
            if (!QueryCurrent(token)) return;
            _alphaKey = key;
            PublishAlphaLetters([]);
            Log.Debug(Category, $"读取字母条首字失败，退回 A–Z：{error.Message}");
        }
        finally
        {
            if (_alphaLoading == key) _alphaLoading = null;
        }
    }

    [ObservableProperty]
    public partial string FilterTooltip { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool ShowEmptyNotice { get; set; }

    public Visibility EmptyVisibility => Show(ShowEmptyNotice && MatchingSubscriptions.Count == 0
        && (_request?.IsSearch != true || SearchText.Length > 0));

    /// <summary>
    /// What the middle of an empty grid says. A property rather than the literal the markup used to
    /// carry, because the search page opens empty on purpose and 「这里没有内容」 would read as a
    /// failed search nobody ran.
    /// </summary>
    [ObservableProperty]
    public partial string EmptyNotice { get; set; }

    /// <summary>
    /// Whether the search box belongs on this grid. Only the search page has one — every other grid is
    /// already 「these rows」, and a box on it would be a second, different question in the same header.
    /// </summary>
    public Visibility SearchVisibility => Show(_request?.IsSearch == true);

    /// <summary>
    /// 搜索页的五个来源（媒体库／MP 订阅／MP 资源／MP 字幕／AniBT）固定显示。连接与开关决定是否可以执行，
    /// 不再决定导航入口在不在。
    /// </summary>
    public Visibility MoviePilotTabsVisibility =>
        Show(_request?.IsSearch == true);

    private MoviePilotService? _moviePilot;

    /// <summary>
    /// 搜索页「媒体库」来源里同时命中的 MoviePilot 订阅（2026-11-13 用户令「搜索媒体库时候同时搜索订阅」）。
    /// 只在本机订阅清单里按标题找，不另发搜索请求 —— 订阅清单在进入媒体库页面时读一次，键入时只做内存过滤。
    /// </summary>
    public ObservableCollection<MoviePilotSubscriptionCard> MatchingSubscriptions { get; } = [];

    public Visibility SubscriptionMatchesVisibility => Show(_request?.IsSearch == true && _embySourceActive
        && SearchText.Trim().Length > 0 && MatchingSubscriptions.Count > 0);

    public string SubscriptionMatchesNote => MatchingSubscriptions.Count == 0 ? "" : UiText.Format("{0} 条订阅", MatchingSubscriptions.Count);

    private MoviePilotSubscriptionsViewModel? _matchingSubscriptionManager;
    private MoviePilotSubscription[] _moviePilotSubscriptions = [];
    private MoviePilotSubscriptionIndex _moviePilotSubscriptionIndex = MoviePilotSubscriptionIndex.Empty;
    private CancellationTokenSource? _moviePilotSubscriptionLoad;
    private int _moviePilotSubscriptionGeneration;
    private bool _moviePilotSubscriptionsLoaded;
    private bool _moviePilotSubscriptionsLoading;
    private bool _moviePilotSubscriptionsAttempted;

    internal void RefreshMoviePilotAvailability()
    {
        OnPropertyChanged(nameof(MoviePilotTabsVisibility));
        if (_moviePilot?.Available == true)
        {
            if (!_moviePilotSubscriptionsLoaded)
            {
                _moviePilotSubscriptionsAttempted = false;
                EnsureMoviePilotSubscriptions();
            }
            else MarkMoviePilotSubscriptions();
            return;
        }

        // 断线或关掉 MoviePilot：标记是附加信息，不能留着旧连接上的结论。
        ReleaseMatchingSubscriptionManager();
        _moviePilotSubscriptionGeneration++;
        _moviePilotSubscriptionLoad?.Cancel();
        _moviePilotSubscriptionLoad = null;
        _moviePilotSubscriptionsLoading = false;
        _moviePilotSubscriptionsLoaded = false;
        _moviePilotSubscriptionsAttempted = false;
        _moviePilotSubscriptions = [];
        _moviePilotSubscriptionIndex = MoviePilotSubscriptionIndex.Empty;
        foreach (var card in Cards) card.MoviePilotSubscribed = false;
        RefreshMatchingSubscriptions();
    }

    /// <summary>
    /// 订阅清单读一趟就够：进入媒体库页面、连接恢复或第一次需要时才开始。失败只让角标缺席，不打断媒体库读取。
    /// </summary>
    private void EnsureMoviePilotSubscriptions()
    {
        if (!_active || _moviePilot?.Available != true || _moviePilotSubscriptionsLoaded || _moviePilotSubscriptionsLoading
            || _moviePilotSubscriptionsAttempted) return;
        _moviePilotSubscriptionsAttempted = true;
        _ = LoadMoviePilotSubscriptionsAsync(_moviePilot);
    }

    /// <summary>换页、换账号或离开媒体库时把上一份订阅快照与命中货架收干净；下一次 Attach 会重读。</summary>
    private void ResetMoviePilotSubscriptionState()
    {
        ReleaseMatchingSubscriptionManager();
        _moviePilotSubscriptionGeneration++;
        _moviePilotSubscriptionLoad?.Cancel();
        _moviePilotSubscriptionLoad = null;
        _moviePilotSubscriptionsLoading = false;
        _moviePilotSubscriptionsLoaded = false;
        _moviePilotSubscriptionsAttempted = false;
        _moviePilotSubscriptions = [];
        _moviePilotSubscriptionIndex = MoviePilotSubscriptionIndex.Empty;
        foreach (var card in Cards) card.MoviePilotSubscribed = false;
        foreach (var card in MatchingSubscriptions) card.Release();
        MatchingSubscriptions.Clear();
        RaiseMoviePilotSubscriptionState();
    }

    private async Task LoadMoviePilotSubscriptionsAsync(MoviePilotService service)
    {
        var generation = ++_moviePilotSubscriptionGeneration;
        var pending = new CancellationTokenSource();
        _moviePilotSubscriptionLoad = pending;
        _moviePilotSubscriptionsLoading = true;
        try
        {
            var items = await service.SubscriptionsAsync(pending.Token).ConfigureAwait(true);
            if (!_active || generation != _moviePilotSubscriptionGeneration || !ReferenceEquals(service, _moviePilot)
                || !service.Available) return;
            _moviePilotSubscriptionsLoaded = true;
            ApplyMoviePilotSubscriptions(items.ToArray());
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            // 附加标记读取失败不影响媒体库；连接恢复时下一次 Refresh 会再试。
            Log.Warn(Category, "读取 MoviePilot 订阅失败，媒体库暂不显示订阅标记", error);
        }
        finally
        {
            if (generation == _moviePilotSubscriptionGeneration)
            {
                _moviePilotSubscriptionsLoading = false;
                _moviePilotSubscriptionLoad = null;
            }
            pending.Dispose();
        }
    }

    private void ApplyMoviePilotSubscriptions(MoviePilotSubscription[] items)
    {
        _moviePilotSubscriptions = items;
        _moviePilotSubscriptionIndex = MoviePilotSubscriptionIndex.Build(items);
        MarkMoviePilotSubscriptions();
        RefreshMatchingSubscriptions();
    }

    private void MarkMoviePilotSubscriptions()
    {
        foreach (var card in Cards) card.MoviePilotSubscribed = _moviePilotSubscriptionIndex.Contains(card.Item);
    }

    /// <summary>
    /// 按当前搜索词在本机订阅清单里挑命中项。集合与卡片都保持稳定：同一个订阅只换位置或更新字段，
    /// 刚命中的才建卡取图 —— 键入时每个字都重建一次会把封面重新下载一遍。
    /// </summary>
    private void RefreshMatchingSubscriptions()
    {
        var matches = _active && _request?.IsSearch == true && _embySourceActive
            ? MoviePilotSubscriptionSearch.Match(_moviePilotSubscriptions, SearchText)
            : [];
        var wanted = matches.Select(subscription => subscription.Id).ToHashSet();
        foreach (var stale in MatchingSubscriptions.Where(card => !wanted.Contains(card.Subscription.Id)).ToArray())
        {
            stale.Release();
            MatchingSubscriptions.Remove(stale);
        }

        var service = _moviePilot;
        for (var index = 0; index < matches.Count; index++)
        {
            var subscription = matches[index];
            var existing = MatchingSubscriptions.FirstOrDefault(card => card.Subscription.Id == subscription.Id);
            if (existing is not null)
            {
                existing.Update(subscription);
                var current = MatchingSubscriptions.IndexOf(existing);
                if (current != index) MatchingSubscriptions.Move(current, index);
            }
            else if (service?.Available == true)
            {
                var card = new MoviePilotSubscriptionCard(subscription);
                card.BindImages(service.CaptureImageFetcher());
                MatchingSubscriptions.Insert(Math.Min(index, MatchingSubscriptions.Count), card);
                _ = card.LoadPosterAsync(service);
            }
        }
        RaiseMoviePilotSubscriptionState();
    }

    private void RaiseMoviePilotSubscriptionState()
    {
        OnPropertyChanged(nameof(SubscriptionMatchesVisibility));
        OnPropertyChanged(nameof(SubscriptionMatchesNote));
        OnPropertyChanged(nameof(EmptyVisibility));
    }

    private bool OwnsMatchingSubscription(MoviePilotSubscriptionCard card) =>
        _active && _embySourceActive && _moviePilot is { Available: true } service
        && service.IsCurrentSubscription(card.Subscription) && MatchingSubscriptions.Contains(card);

    internal MoviePilotSubscriptionsViewModel? GetMatchingSubscriptionManager(MoviePilotSubscriptionCard card, ConfirmRequest confirm)
    {
        if (_moviePilot is not { } service || !OwnsMatchingSubscription(card)) return null;
        if (_matchingSubscriptionManager is null)
        {
            var manager = new MoviePilotSubscriptionsViewModel();
            manager.AttachForSearch(service, OwnsMatchingSubscription, RefreshManagedSubscriptionsAsync);
            manager.UseConfirm(confirm);
            manager.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(manager.NoticeOpen) || !manager.NoticeOpen) return;
                Notify(manager.NoticeTitle, manager.NoticeMessage, manager.NoticeSeverity);
                manager.DismissNotice();
            };
            _matchingSubscriptionManager = manager;
        }
        return _matchingSubscriptionManager;
    }

    private Task RefreshManagedSubscriptionsAsync(int? removedId)
    {
        if (!_active || !_embySourceActive || _moviePilot is not { Available: true } service) return Task.CompletedTask;
        // 已确认取消的订阅立即消失；即使读回失败也不再保留已取消的卡片或角标。
        _moviePilotSubscriptionLoad?.Cancel();
        _moviePilotSubscriptionsLoaded = false;
        if (removedId is { } id)
            ApplyMoviePilotSubscriptions(_moviePilotSubscriptions.Where(subscription => subscription.Id != id).ToArray());
        return LoadMoviePilotSubscriptionsAsync(service);
    }

    private void ReleaseMatchingSubscriptionManager()
    {
        var manager = _matchingSubscriptionManager;
        _matchingSubscriptionManager = null;
        if (manager is null) return;
        if (manager.Working) _moviePilotSubscriptionsLoaded = false;
        manager.Cancel();
        manager.Dispose();
    }

    internal void OpenMatchingSubscription(MoviePilotSubscriptionCard card)
    {
        if (!OwnsMatchingSubscription(card)) return;
        _actions?.OpenMoviePilotMedia(card.Subscription.Media, card.Subscription);
    }

    internal void RequestMatchingSubscriptionPoster(MoviePilotSubscriptionCard card)
    {
        if (_moviePilot is { Available: true } service && MatchingSubscriptions.Contains(card))
            _ = card.LoadPosterAsync(service);
    }

    /// <summary>What the box holds, so it survives the page being rebuilt around it.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; }

    /// <summary>What the filter panel is currently set to; the panel edits it in place.</summary>
    internal ItemFilters Filters => _filters;

    /// <summary>Which kind of row this grid holds, as the sort catalogue sees it.</summary>
    internal MediaServerKind SourceServerKind => _scope?.Connection.ServerKind ?? MediaServerKind.Emby;

    internal string? SortPreset => IsSectionLibrary
        ? LibraryBrowse.SortPreset(_request!.CollectionType, _request.Section) : _request?.SortPreset;

    /// <summary>
    /// 筛选面板用的预设。与 <see cref="SortPreset"/> 分开：电影库的「预告片」排序菜单是电影那份，
    /// 筛选却是 Trailer 那份；混合内容库排序走文件夹菜单，筛选走 Mixed 那份。
    /// </summary>
    internal string? FilterPreset => IsSectionLibrary
        ? LibraryBrowse.FilterPreset(_request!.CollectionType, _request.Section) : _request?.SortPreset;

    /// <summary>
    /// The Jellyfin filter panel for this page, or null for an Emby/FnNas/Plex grid (those keep
    /// <see cref="EmbyFilterBy.For"/> through <see cref="FilterPreset"/>). An empty list is a Jellyfin
    /// page with no filter rows.
    /// </summary>
    internal IReadOnlyList<EmbyFilterField>? FilterFieldsForPage() =>
        IsJellyfin ? JellyfinLibrary.FilterFields(FilterCollectionType, Section) : null;

    internal string? CollectionType => _request?.CollectionType;

    /// <summary>
    /// A library root with the web client's own tab strip. Jellyfin's mixed-content library is not one:
    /// its CollectionType is null in the API (the "mixed" value only exists in the creation options),
    /// and Jellyfin Web routes that root to <c>list.html</c> — one tabless list, see
    /// <see cref="IsJellyfinListPage"/>. Neither is any 飞牛 library: its official page has no tabs, and
    /// its category does not describe the contents (a Movie-category library can be full of shows).
    /// </summary>
    internal bool IsSectionLibrary => !IsFnNas && _request is { ParentId.Length: > 0, IsSearch: false }
        && (_request.CollectionType is "movies" or "tvshows"
            // 飞牛任何分类的库都不摆 Emby 那套分区签：官网页端就是一个 list 页。
            || (!IsJellyfin && _request.CollectionType is "mixed"));

    /// <summary>
    /// 从任一媒体库的「文件夹」点进一个文件夹后的那一页。网页端这一页是 <c>list.html</c>：顶栏是
    /// 返回键加文件夹名，工具条居中，默认按文件名升序，筛选与视图设置都在。
    /// <para>
    /// 默认排序出自 <c>dashboard-ui/modules/tabbedview/listcontroller.js</c> 的
    /// <c>getDefaultSorting</c>：folders 上下文且父条目是 CollectionFolder／Folder 时取
    /// <c>Filename</c>；菜单与「文件夹」分区共用 <see cref="LibrarySortCatalog"/> 那二十五项
    /// （<c>dashboard-ui/list/list.html</c> 的 btnSort／btnFilter／btnViewSettings）。
    /// </para>
    /// </summary>
    internal bool IsFolderDrillDown => _request is
    {
        IsSearch: false, ParentId.Length: > 0,
        ParentType: EmbyItemType.Folder or EmbyItemType.CollectionFolder,
        Row: null, Genre: null, PersonId: null
    }
    && !IsSectionLibrary;

    /// <summary>
    /// The Jellyfin list page — <c>controllers/list.html</c> driven by <c>controllers/list.js</c>. It is
    /// the page Jellyfin Web opens for a mixed-content library root and for every physical folder below
    /// it: no tab strip, one centered toolbar, the generic 10-key sort menu with 文件夹 (IsFolder,SortName)
    /// as the default, the filtermenu.js rows and the six-image-type 视图设置 menu.
    /// <para>
    /// A Jellyfin mixed-content library has no <c>CollectionType</c> in the API. The root request is
    /// therefore not a section library and, unlike a folder drill-down, carries no parent type — those
    /// are the two shapes this predicate accepts. Series/season/episode grids are not list pages and keep
    /// their own query and toolbar.
    /// </para>
    /// </summary>
    internal bool IsJellyfinListPage => IsJellyfin && !Aggregated && _request is
    {
        IsSearch: false, ParentId.Length: > 0, Row: null, Genre: null, PersonId: null
    }
    && (IsFolderDrillDown
        || (!IsSectionLibrary && _request.ParentType is null
            && _request.CollectionType is null or "mixed" or "folders"));

    /// <summary>排序菜单与默认值取哪一页的表：文件夹下钻页与「文件夹」分区是同一份。</summary>
    private LibrarySection SortSection => IsFolderDrillDown ? LibrarySection.Folders : Section;

    /// <summary>这一页的排序用库级目录（逐库、逐分区配置）而不是通用目录。</summary>
    private bool UsesLibrarySortCatalog => IsSectionLibrary || IsFolderDrillDown;

    internal LibrarySection Section => _request?.Section ?? LibrarySection.Items;
    internal bool IsBrowseIndex => IsSectionLibrary && LibraryBrowse.IsIndex(Section, _request!.BrowseGroup);

    internal IReadOnlyList<LibrarySectionEntry> BrowseSections => IsSectionLibrary
        ? LibraryBrowse.Sections(_request!.CollectionType, _scope?.Connection.ServerKind ?? MediaServerKind.Emby) : [];
    /// <summary>飞牛媒体库不摆分区签：官网页端也没有这一条，分区表因此只剩「内容」一项，收藏仍在别处可达。</summary>
    public Visibility SectionVisibility => Show(!IsFnNas && IsSectionLibrary && BrowseSections.Count > 1);

    /// <summary>
    /// 这一页底下那一条工具栏（总数、播放、排序、筛选、设置）在不在。网页端不是每一页都有：
    /// 推荐与预告两页只有内容，总数与按键一起收起；电视剧库的收藏是两排货架，也收起。电影库的
    /// 预告片与收藏是普通网格，网页端照样给总数、排序、筛选与设置（播放/随机播放再看有没有可播的行），
    /// 不能跟着电视剧那两页一起收。索引页（类型、播出平台）留总数与设置；文件夹没有筛选可筛。
    /// </summary>
    private bool HasToolbar => !IsSectionLibrary
        || (Section is not (LibrarySection.Recommended or LibrarySection.Upcoming)
            && !(Section == LibrarySection.Favorites && IsFavoritesPage));

    public Visibility ToolbarVisibility => Show(HasToolbar);
    /// <summary>Emby 的分组与显示字段对飞牛不生效，飞牛使用按页面条件裁剪的原生布局菜单。</summary>
    public Visibility SettingsVisibility => Show((IsSectionLibrary || IsFolderDrillDown) && HasToolbar && !IsFnNas && !IsJellyfin);
    public Visibility LayoutVisibility => Show(CanChooseFnNasLayout);

    private bool CanChooseFnNasLayout => _active && IsFnNas && _scope?.IsAvailable == true && HasToolbar
        && !IsResumePage && !Aggregated && !IsBrowseIndex && _request is { IsSearch: false, PersonId: null, Genre: null, IsFavorites: false }
        && (CollectionType is not null || IsFolderDrillDown);

    /// <summary>
    /// Jellyfin Web's own 视图 button. It replaces Emby's gear on a Jellyfin library: the gear's grouping
    /// and field switches are Emby settings, while Jellyfin's tabs offer the six layout shapes (three on
    /// the episodes tab). Trailers and the index pages have no layout button in the web client.
    /// </summary>
    public Visibility JellyfinLayoutVisibility => Show(IsJellyfin && IsSectionLibrary && HasToolbar
        && !IsResumePage && !Aggregated && !IsBrowseIndex && _request?.IsSearch != true
        && JellyfinLibrary.HasLayout(CollectionType, Section));

    /// <summary>
    /// The list page's last toolbar button: <c>btnViewSettings</c>, the vertical ⋮ (title 更多) that opens
    /// <c>viewSettings.template.html</c>. The movie/series pages keep their 布局 button instead; this one
    /// belongs to <see cref="IsJellyfinListPage"/> only.
    /// </summary>
    public Visibility JellyfinMoreVisibility => Show(IsJellyfinListPage && HasToolbar
        && !IsResumePage && !Aggregated && !IsBrowseIndex && _request?.IsSearch != true);

    public bool FnNasLayoutWide => IsFnNas && View == LibraryView.Thumb;
    public Visibility BrowseGroupVisibility => Show(IsSectionLibrary && _request?.BrowseGroup is not null);
    public string BrowseGroupLabel => _request?.BrowseGroup ?? "";
    /// <summary>
    /// 播放全部与随机播放两颗键在不在。判据是这一页的卡片里有没有能播的：电影库的「影片」、混合内容库的
    /// 「电影和节目」里的电影、以及「集」那一页都有；文件夹页摆的是文件夹本身，可播的内容在下面，按网页端
    /// 保留这两颗键，播放时递归取文件夹里的条目（见 <see cref="ReadFolderPlayablePageAsync"/>）；
    /// 电视剧库的「节目」页装的是剧集本身，一集都播不了 —— 那种页面上两颗键没有意义，整对收起
    /// （原来它们藏在「更多」里，那个菜单 2026-10-17 按用户的话删掉了：菜单里除了这两颗常年灰着的键什么都没有）。
    /// </summary>
    public Visibility DirectPlayVisibility => Show(!SelectingItems && CanDirectPlay);

    private bool _selectingItems;
    internal bool SelectingItems
    {
        get => _selectingItems;
        set
        {
            if (_selectingItems == value) return;
            _selectingItems = value;
            OnPropertyChanged(nameof(DirectPlayVisibility));
            OnPropertyChanged(nameof(PlayRandomVisibility));
            PlayAllCommand.NotifyCanExecuteChanged();
            PlayRandomCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// 随机播放那颗键。Jellyfin 的 list.js 在 nextup 页显式不收它（<c>params.type !== 'nextup'</c>），
    /// 其余页面和「播放」同一判据。
    /// </summary>
    public Visibility PlayRandomVisibility => Show(!SelectingItems && CanDirectPlay && !IsJellyfinNextUpPage);

    private bool CanDirectPlay =>
        // 飞牛官网页端没有这两颗键；2026-11-01 用户令「飞牛媒体库上方只留筛选／排序／布局」。
        !IsFnNas
        // list.js hides 播放/随机播放 on a CollectionFolder unless that collection is Home Videos:
        // `!(itemType === 'CollectionFolder' && item.CollectionType !== Homevideos)`. The mixed root is
        // a CollectionFolder, so the web page shows neither button; a folder drill-down (itemType
        // Folder) shows both and plays its contents recursively.
        && !(IsJellyfinListPage && _request?.ParentType is null)
        && (!IsSectionLibrary
            || (Section == LibrarySection.Folders
                ? _firstPage && Cards.Count > 0
                : !IsBrowseIndex && _firstPage && Cards.Any(card => card.Item.IsPlayable)));

    /// <summary>
    /// The toolbar's count. The list page uses <c>libraryBrowser.getQueryPagingHtml</c>'s
    /// <c>ListPaging</c> string — zh-CN renders it as 「44 的 1-44」 — rather than Emby's 「共 44 项」.
    /// The end is the number of rows loaded so far; the list page scrolls to load more instead of
    /// drawing the web client's previous/next page buttons.
    /// </summary>
    public string TotalLabel => _total < 0
        ? _pageFailed ? UiText.Translate("加载失败") : UiText.Translate("正在加载")
        : IsJellyfinListPage
            ? UiText.Format("{0} 的 {1}-{2}", _total, Cards.Count > 0 ? WindowStart + 1 : 0, Math.Min(_total, WindowEnd))
            : UiText.Format("共 {0} 项", _total);

    /// <summary>库页载入失败后提示条上的「重试」在不在；成功重载或开始重载时收起。</summary>
    public Visibility RetryVisibility => Show(_pageFailed);

    private void SetPageFailed(bool value)
    {
        if (_pageFailed == value) return;
        _pageFailed = value;
        OnPropertyChanged(nameof(RetryVisibility));
    }

    /// <summary>list.js renders its sort text with <c>SortByValue</c> — 「排序方式：文件夹」.</summary>
    public string ToolbarSortLabel => IsJellyfinListPage ? UiText.Format("排序方式：{0}", SortLabel) : SortLabel;

    /// <summary>飞牛与 Jellyfin list 页的排序／筛选都是纯文字按钮，没有前导图标。</summary>
    public Visibility SortIconVisibility => Show(!IsJellyfinListPage && !IsFnNas);
    public Visibility FilterIconVisibility => Show(!IsFnNas);

    /// <summary>飞牛媒体库上方只留筛选、排序、布局三件，总数不着地。</summary>
    public Visibility ItemCountVisibility => Show(!IsFnNas);

    /// <summary>The list page's filter button is a text button so it reads 筛选 like list.html.</summary>
    public Visibility FilterTextVisibility => Show(IsFnNas || IsJellyfinListPage);

    internal async Task ChooseSectionAsync(LibrarySection section)
    {
        if (!IsSectionLibrary || !BrowseSections.Any(entry => entry.Section == section)) return;
        if (_request!.Section == section && _request.BrowseGroup is null) return;
        _request.Section = section;
        _request.BrowseGroup = null;
        _request.ScrollOffset = 0;
        _request.LoadedCount = 0;
        ResetFnNasFilters();
        ResetPlex();
        // 分类签换了，Jellyfin 网页端也是一个标签一份独立查询；筛还留着就会带进另一页。
        ClearAlphaPrefix();
        RestoreSort();
        RestoreFilters();
        RestoreDisplay();
        RefreshBrowseChrome();
        ResultsReset?.Invoke();
        await ReloadAsync().ConfigureAwait(true);
    }

    internal async Task LeaveBrowseGroupAsync()
    {
        if (!IsSectionLibrary || _request!.BrowseGroup is null) return;
        _request.BrowseGroup = null;
        RefreshBrowseChrome();
        await ReloadAsync().ConfigureAwait(true);
    }

    private void RefreshBrowseChrome()
    {
        if (IsFnNas || _gridTarget != MinimumCardWidth) RaiseDisplay();
        // 换页会换字段表（文件夹 / 集 / 索引页 / 其余），生效的字段跟着这一页重算。
        _fields = LibraryDisplayCatalog.Applied(_display.Fields, Section, View, IndexKind, CollectionType);
        RefreshEmptyNotice();

        foreach (var name in new[] { nameof(SectionVisibility), nameof(BrowseGroupVisibility), nameof(BrowseGroupLabel),
            nameof(DirectPlayVisibility), nameof(PlayRandomVisibility), nameof(SortFilterVisibility), nameof(FilterVisibility),
            nameof(ToolbarVisibility), nameof(SettingsVisibility), nameof(Fields),
            nameof(AlphaVisibility), nameof(FilterChipsVisibility), nameof(TotalLabel),
            nameof(LayoutVisibility), nameof(JellyfinLayoutVisibility), nameof(JellyfinMoreVisibility),
            nameof(SortIconVisibility), nameof(FilterIconVisibility), nameof(ItemCountVisibility),
            nameof(FilterTextVisibility), nameof(ToolbarSortLabel),
            nameof(FnNasFilterVisibility), nameof(FnNasFilterTextVisibility),
            nameof(FnNasLayoutWide), nameof(FilterButtonWidth), nameof(JellyfinListShowsTitles),
            nameof(FavoriteAccountFilterVisibility), nameof(FavoriteAccountLabel),
            nameof(RecommendedVisibility), nameof(GridVisibility), nameof(UpcomingVisibility), nameof(FavoritesVisibility),
            nameof(SearchGroupsVisibility), nameof(ExtendedSearchCategoriesVisibility) }) OnPropertyChanged(name);
        RefreshUpcomingState();
        // 查询身份（分区、分组、账号）与排序／筛选／显示条件都在这里落定，缓存键跟着一起更新。
        RefreshSnapshotKey();
    }

    /// <summary>
    /// 空页中间那句话。电影库的「预告片」在网页端有一句专门的提示：这一页空着多半不是库里没有内容，
    /// 而是服务器没装 Trailer 插件；照截图把插件目录写在句子里，别的页仍是「这里没有内容」。
    /// </summary>
    private void RefreshEmptyNotice()
    {
        if (_request is not { } request)
        {
            EmptyNotice = UiText.Translate("这里没有内容");
            return;
        }

        EmptyNotice = request.IsSearch ? UiText.Translate("输入关键字开始搜索")
            : request.Row == HomeLayout.HomeRowTarget.Resume ? UiText.Translate("这里还没有看到一半的内容")
            : IsJellyfinNextUpPage ? UiText.Translate("这里还没有下一集")
            : request.Row is not null ? UiText.Translate("这里还没有看过的内容")
            : IsJellyfin && request.Section is LibrarySection.Trailers or LibrarySection.Collections or LibrarySection.Recommended
                ? JellyfinLibrary.EmptyNotice(request.CollectionType, request.Section)
            : request.CollectionType == "movies" && request.Section == LibrarySection.Trailers
                ? UiText.Translate("未找到预告片。要添加预告片，请在 Emby 插件目录中安装 Trailers 插件。")
            : UiText.Translate("这里没有内容");
    }

    internal int LoadedCount => WindowEnd;

    /// <summary>服务器报告的总数；负数表示还没问到。字母条判据读的是它，不是已加载的那一页。</summary>
    internal int TotalCount => _total;

    /// <summary>The first row this grid loaded, for <c>--play</c>. Null before the first page arrives.</summary>
    internal EmbyItem? FirstItem => Cards.Count > 0 ? Cards[0].Item : null;

    /// <summary>
    /// Whether the server has rows this grid has not asked for yet. True before the first page, because
    /// 「nothing has been asked」 and 「everything has arrived」 must not look the same to the pager.
    /// </summary>
    internal bool HasMore => !IsRecommendedPage && !IsFavoritesPage && !(_request?.IsSearch == true && string.IsNullOrWhiteSpace(_request.SearchTerm))
        && (UsesQueryCursor ? _cursor?.HasMore ?? true : _total < 0
            || (IsUpcomingPage ? _upcomingReadCount : _removed.Count > 0 ? _rawReadEnd : WindowEnd) < _total);

    // ---------------------------------------------------------------- 推荐页（若干排货架）

    /// <summary>
    /// 网页端库页「推荐」那一格：横着走的几排货架，不是一面卡片墙。
    /// <para>
    /// 2026-10-17 用户令「复刻网页端的推荐页面，三个分区 继续观看、最新集、最近发布的剧集」，附网页端截图。
    /// 这一页的「说什么、怎么问」在 <see cref="LibraryRecommended"/> 里；这里只管把几份数据装进几排，以及这一页
    /// 该显示什么。
    /// </para>
    /// <para>
    /// **电影库照网页端**（2026-11-01，F3）：Emby 是「继续观看 + 最新影片」两排固定货架，后面接服务器按推荐
    /// 理由给的那几组（<c>Movies/Recommendations</c>，标题由 <see cref="LibraryRecommended.RecommendationRows"/>
    /// 合成）。Jellyfin 电影是「继续观看 + 最新电影 + 为你推荐」三排。别的分类不是推荐页 —— 那些情况
    /// <see cref="IsRecommendedPage"/> 为假，页面照旧是网格，一行标记都不用改。
    /// </para>
    /// </summary>
    public ObservableCollection<CardShelf> RecommendedShelves { get; } = [];

    /// <summary>这一页是货架页而不是网格页。</summary>
    internal bool IsRecommendedPage => IsSectionLibrary && Section == LibrarySection.Recommended
        && LibraryRecommended.Rows(_request!.CollectionType, SourceServerKind).Count > 0;

    /// <summary>
    /// 这一页的排数不固定：电影库还要等服务器那几组推荐回来才知道一共几排。
    /// <para>
    /// 判据必须同时限定分区、服务器与分类。只限定前两条不够 —— Emby 的电视剧推荐页也在同一个分区，
    /// <see cref="LibraryRecommended.Rows"/> 对它同样非空，那一条路必须留在原来的固定三排上；电影这一条
    /// 才会多问一趟 <c>Movies/Recommendations</c>（对电视剧库问它是错的问题）。
    /// </para>
    /// </summary>
    private bool IsEmbyMovieRecommended => IsSectionLibrary && Section == LibrarySection.Recommended
        && SourceServerKind == MediaServerKind.Emby && _request?.CollectionType == "movies";

    /// <summary>货架在不在（网格由 <see cref="GridVisibility"/> 收起来，两者互斥）。</summary>
    public Visibility RecommendedVisibility => Show(IsRecommendedPage);

    /// <summary>网格在不在。推荐页把整块网格（含它的滚动器与表格列头）收起，屏上只剩那三排；
    /// 搜索有词时也一样，卡片改由按类型分组的视图来摆。</summary>
    public Visibility GridVisibility => Show(!IsRecommendedPage && !IsUpcomingPage && !IsFavoritesPage && !IsGroupedSearch);

    /// <summary>
    /// 这一面墙此刻在不在：推荐页、预告页、收藏页各自有自己的一块。只有它在的时候才按窗口宽度重造卡片
    /// （<see cref="ResizeGrid"/>）—— 那几块的卡片各有各的量法，拿这一面墙的宽度去改它们就是改错人。
    /// <para>
    /// **索引页也算这一面墙**（2026-10-18 起）：类型与播出平台的卡片走的就是这个网格，格宽同样随窗口变。
    /// 从前这里把它排除在外，因为那时索引页是一块写死 170×72 的文字格、跟宽度没关系。
    /// </para>
    /// </summary>
    private bool IsCardWall => !IsRecommendedPage && !IsUpcomingPage && !IsFavoritesPage;

    internal bool IsUpcomingPage => IsSectionLibrary && Section == LibrarySection.Upcoming;
    public ObservableCollection<UpcomingDay> UpcomingDays { get; } = [];
    public Visibility UpcomingVisibility => Show(IsUpcomingPage);
    public bool UpcomingLoading => IsUpcomingPage && Busy && !_firstPage;
    public Visibility UpcomingLoadingVisibility => Show(UpcomingLoading);
    public Visibility UpcomingErrorVisibility => Show(IsUpcomingPage && !Busy && _pageFailed && !_firstPage);
    private int _upcomingCardWidth = LibraryUpcoming.CardWidth;
    private int _upcomingReadCount;

    private void RefreshUpcomingState()
    {
        OnPropertyChanged(nameof(UpcomingLoading));
        OnPropertyChanged(nameof(UpcomingLoadingVisibility));
        OnPropertyChanged(nameof(UpcomingErrorVisibility));
    }

    private (int Columns, int Cell) FitGrid(double width) =>
        LibraryCardMetrics.FitWall(width, _gridTarget, LibraryCardMetrics.ColumnSpacing,
            previousColumns: _gridWidth > 0 ? _gridFit.Columns : 0);

    internal bool GridColumnsWillChange(double width) =>
        View is not (LibraryView.List or LibraryView.Table) && FitGrid(width).Columns != _gridFit.Columns;

    /// <summary>原地更新卡片与网格尺寸；只有几何变化时才安排停拖后的图片刷新。</summary>
    internal bool ResizeGrid(double width)
    {
        if (!(width > 0) || !double.IsFinite(width)) return false;
        if (width == _gridWidth) return false;

        var before = _gridFit;
        var next = FitGrid(width);
        _gridWidth = width;
        if (next == before) return false;

        _gridFit = next;
        if (IsCardWall)
            foreach (var card in Cards) card.Resize(next.Cell, refreshImage: false);
        CardWidth = next.Cell;
        OnPropertyChanged(nameof(CardMinWidth));
        if (before.Columns != next.Columns) OnPropertyChanged(nameof(GridColumns));
        UpdateSearchGroupMetrics();
        return true;
    }

    /// <summary>
    /// 停拖后只刷新当前仍有容器持有的图片；旧图保留到新图成功。几何已由 ResizeGrid 同步更新。
    /// </summary>
    internal void RebuildGrid()
    {
        if (_images is null || Cards.Count == 0 || !IsCardWall) return;

        foreach (var card in Cards)
        {
            card.Resize(CardBuildWidth, refreshImage: false);
            card.RefreshPosterSize();
        }
    }

    internal void ResizeUpcoming(double width)
    {
        if (width <= 0 || !double.IsFinite(width)) return;
        var cardWidth = LibraryUpcoming.WidthFor(width);
        if (_upcomingCardWidth == cardWidth) return;
        _upcomingCardWidth = cardWidth;
        if (!IsUpcomingPage || _images is null) return;
        var items = Cards.Select(card => card.Item).ToArray();
        foreach (var card in Cards) card.AbandonPoster();
        Cards.Clear();
        foreach (var item in items) Cards.Add(NewCard(item));
        UpdateUpcomingDays();
    }

    private void UpdateUpcomingDays()
    {
        if (!IsUpcomingPage)
        {
            UpcomingDays.Clear();
            return;
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        var cards = Cards.ToDictionary(card => card.Item.IdentityKey, StringComparer.Ordinal);
        var groups = LibraryUpcoming.Group(Cards.Select(card => card.Item));
        var existingDays = UpcomingDays.ToDictionary(day => (day.Date, day.Title, day.CardWidth));
        var desired = groups.Select(group =>
        {
            var title = LibraryUpcoming.DateTitle(group.Date, today);
            var day = existingDays.GetValueOrDefault((group.Date, title, _upcomingCardWidth))
                ?? new UpcomingDay(group.Date, title, _upcomingCardWidth);
            day.UpdateCards(group.Items.Select(item => cards[item.IdentityKey]).ToArray());
            return day;
        }).ToArray();
        UpcomingListDiff.Apply(UpcomingDays, desired);
    }

    /// <summary>
    /// 照这一页该有的排数把货架造出来。已经是对的就不重建 —— 每次刷新都 <c>Clear</c> 再 <c>Add</c>，屏上那几排
    /// 会被拆掉重装一遍，滚到一半的位置也会回开头。换库、换分类时排数或标题变了才重造。
    /// </summary>
    /// <param name="rows">
    /// 这一页此刻的排表。电影库要等服务器那几组推荐回来才齐全，所以它由调用方给，不在这里现问
    /// <see cref="LibraryRecommended.Rows"/>。
    /// </param>
    private void EnsureRecommendedShelves(IReadOnlyList<RecommendedRow> rows)
    {
        if (_images is not { } images || _request is null) return;

        if (RecommendedShelves.Count == rows.Count
            && RecommendedShelves.Select(shelf => shelf.Title).SequenceEqual(rows.Select(row => row.Title), StringComparer.Ordinal))
            return;

        RecommendedShelves.Clear();
        foreach (var row in rows)
            RecommendedShelves.Add(new CardShelf(
                row.Title, images, row.Wide ? Momoka.Infrastructure.CardSize.HomeWideWidth : Momoka.Infrastructure.CardSize.PosterWidth, row.Wide));
    }

    /// <summary>
    /// 推荐页那一趟：每一排各问一次，谁也不等谁。和主页那几排同一个理由 —— 一排一趟往返地串起来，这一页就是
    /// 一排一秒；排与排之间没有任何依赖。
    /// </summary>
    /// <remarks>
    /// 不分页：每一排只要 <see cref="LibraryRecommended.Size"/> 条，翻页由货架自己那一对箭头管（它是在已有
    /// 的那些卡里翻，不再问服务器）。
    /// <para>
    /// 电影库多一趟 <c>Movies/Recommendations</c>，而且**排数由它的回答决定**：服务器给几组推荐，这一页就
    /// 多几排。所以它先等这一趟回来，再连同两排固定货架一起把货架造出来。
    /// </para>
    /// </remarks>
    private async Task LoadRecommendedAsync(bool reset)
    {
        if (!reset) return;
        if (!_active || !SourcesAvailable || _request is not { } request || _images is null) return;

        _favoriteLoads.Cancel();
        foreach (var row in FavoriteRows) row.Loading = false;
        _queryToken = _queries.Begin();
        _jumps.Cancel();
        _firstPage = false;
        SetPageFailed(false);
        _total = NotLoaded;
        ShowEmptyNotice = false;
        var queryToken = _queryToken;
        var token = BeginLoad();
        try
        {
            if (IsEmbyMovieRecommended)
            {
                var rows = LibraryRecommended.Rows(request.CollectionType, SourceServerKind);
                var fixedItems = await Task.WhenAll(rows.Select(row => ReadRecommendedAsync(row, request, token))).ConfigureAwait(true);
                var categories = await ReadEmbyMovieRecommendationCategoriesAsync(request, token).ConfigureAwait(true);
                if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;

                var dynamicRows = LibraryRecommended.RecommendationRows(categories);
                var allRows = rows.Concat(dynamicRows.Select(row => row.Row)).ToArray();
                var allItems = fixedItems.Select(items => (IReadOnlyList<EmbyItem>)items)
                    .Concat(dynamicRows.Select(row => row.Items))
                    .ToArray();
                EnsureRecommendedShelves(allRows);
                for (var index = 0; index < allRows.Length && index < RecommendedShelves.Count; index++)
                    RecommendedShelves[index].Fill(allItems[index], LibraryRecommended.Subtitle);
            }
            else
            {
                EnsureRecommendedShelves(LibraryRecommended.Rows(request.CollectionType, SourceServerKind));
                var rows = LibraryRecommended.Rows(request.CollectionType, SourceServerKind);
                var items = await Task.WhenAll(rows.Select(row => ReadRecommendedAsync(row, request, token))).ConfigureAwait(true);
                if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;

                for (var index = 0; index < rows.Count && index < RecommendedShelves.Count; index++)
                    RecommendedShelves[index].Fill(items[index], LibraryRecommended.Subtitle);
            }

            _total = RecommendedShelves.Sum(shelf => shelf.Cards.Count);
            _firstPage = true;
            ShowEmptyNotice = RecommendedShelves.All(shelf => shelf.Cards.Count == 0);
            RowsArrived();
            EndLoad(token);
            PageArrived?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            SetPageFailed(true);
            Log.Warn(Category, $"读取「{Heading}」的推荐失败", error);
            Report($"读取「{Heading}」失败，请刷新重试", error);
        }
        finally { EndLoad(token); }
    }

    /// <summary>
    /// 服务器按推荐理由分好的那几组（网页端电影推荐页的后半段）。多来源时把各账号的组并在一起，
    /// 同名标题由 <see cref="LibraryRecommended.RecommendationRows"/> 合并。
    /// </summary>
    private async Task<List<MovieRecommendation>> ReadEmbyMovieRecommendationCategoriesAsync(
        LibraryRequest request, CancellationToken token)
    {
        if (request.ParentId is not { Length: > 0 } parent) return [];
        var sources = _sources.Where(source => source.IsAvailable).ToArray();
        var results = await Task.WhenAll(sources.Select(scope => scope.ExecuteAsync(
            (client, ct) => client.GetMovieRecommendationsAsync(parent, LibraryRecommended.EmbyMovieRecommendationSize, ct), token)))
            .ConfigureAwait(true);
        return [.. results.SelectMany(result => result)];
    }

    /// <summary>
    /// 一排的数据。多来源时轮流取各来源的一项（同主页那一排）：默认账号的库填满整排、别的账号一条都露不出来，
    /// 是「多服务器」支持里最容易犯的那个错。
    /// </summary>
    private async Task<List<EmbyItem>> ReadRecommendedAsync(RecommendedRow row, LibraryRequest request, CancellationToken token)
    {
        var sources = _sources.Where(source => source.IsAvailable).ToArray();
        if (sources.Length == 0) return [];

        var results = await Task.WhenAll(sources.Select(source => ReadRecommendedSourceAsync(source, row, request, token)))
            .ConfigureAwait(true);

        var items = new List<EmbyItem>();
        for (var index = 0; results.Any(result => result.Count > index); index++)
            foreach (var result in results)
                if (index < result.Count) items.Add(result[index]);
        return items;
    }

    private async Task<List<EmbyItem>> ReadRecommendedSourceAsync(
        EmbySessionScope scope, RecommendedRow row, LibraryRequest request, CancellationToken token)
    {
        try
        {
            if (!scope.IsAvailable) return [];

            // 继续观看整份交给服务器那条 Resume 接口（「有没有播放进度、有没有被移出」的口径都在它手里，
            // 通用查询拼不出来），这一趟只是把它收到本库 —— 见 EmbyClient.QueryResumeAsync 的 parentId。
            if (row.Shelf == RecommendedShelf.ContinueWatching)
            {
                var resume = await scope
                    .ExecuteAsync((client, ct) => client.QueryResumeAsync(0, LibraryRecommended.Size, ct, request.ParentId), token)
                    .ConfigureAwait(true);
                var items = resume.Items.Where(item => !EmbyItemType.IsMusic(item.Type));
                // 这一排只装本页那个分类的条目，与网页端各页的 QueryOptions 一致：电影推荐页的 Resume 是
                // IncludeItemTypes=Movie，电视剧页是单集 —— 否则电影库的「继续观看」会混进别的类型。
                // Jellyfin 把 Video 也算电影，这一条是它原来就有的收法，照旧。
                items = request.CollectionType switch
                {
                    "movies" when scope.Connection.IsJellyfin => items.Where(item => item.Type is EmbyItemType.Movie or EmbyItemType.Video),
                    "movies" => items.Where(item => item.Type == EmbyItemType.Movie),
                    "tvshows" => items.Where(item => item.Type == EmbyItemType.Episode),
                    _ => items
                };
                return [.. items];
            }

            // Jellyfin's movie suggestions are categories from /Movies/Recommendations, each with its own
            // reason. The shelf flattens them into one row titled 为你推荐; the duplicate film can appear
            // under several reasons, so it is kept once.
            if (row.Shelf == RecommendedShelf.MovieRecommendations)
            {
                if (!scope.Connection.IsJellyfin || request.ParentId is not { Length: > 0 } parent) return [];
                var recommendations = await scope.ExecuteAsync((client, ct) =>
                    client.GetMovieRecommendationsAsync(parent, LibraryRecommended.Size, ct), token).ConfigureAwait(true);
                return [.. recommendations
                    .SelectMany(recommendation => recommendation.Items)
                    .Where(item => !EmbyItemType.IsMusic(item.Type))
                    .DistinctBy(item => item.IdentityKey)];
            }

            // Jellyfin's third series row is NextUp, scoped to the library, not a PremiereDate-sorted list.
            if (row.Shelf == RecommendedShelf.NextUp)
            {
                var items = await scope.ExecuteAsync((client, ct) =>
                    client.GetNextUpAsync(LibraryRecommended.Size, ct, parentId: request.ParentId), token).ConfigureAwait(true);
                return [.. items.Where(item => !EmbyItemType.IsMusic(item.Type))];
            }

            // 最新影片 / 最新集走 /Items/Latest 并带上库的作用域 —— Emby 与 Jellyfin 都是这条路（网页端
            // 电影推荐页的 latestmedia 那一段就是 IncludeItemTypes=Movie + ParentId + Recursive）。这条接口
            // 不过滤已看条目，与 Emby 主页轮播用过的同一趟调用不同，所以两个开关都显式关掉。
            if (row.Shelf == RecommendedShelf.LatestMovies)
            {
                var items = await scope.ExecuteAsync((client, ct) => client.GetLatestAsync(
                    request.ParentId, LibraryRecommended.Size, ct, EmbyItemType.Movie,
                    unplayedOnly: false, groupItems: false), token).ConfigureAwait(true);
                return [.. items.Where(item => !EmbyItemType.IsMusic(item.Type))];
            }

            if (row.Shelf == RecommendedShelf.LatestEpisodes && scope.Connection.IsJellyfin)
            {
                var items = await scope.ExecuteAsync((client, ct) => client.GetLatestAsync(
                    request.ParentId, LibraryRecommended.Size, ct, EmbyItemType.Episode,
                    unplayedOnly: false, groupItems: false), token).ConfigureAwait(true);
                return [.. items.Where(item => !EmbyItemType.IsMusic(item.Type))];
            }

            var query = LibraryRecommended.Query(request.ParentId ?? "", row.Shelf);
            var result = await scope
                .ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token)
                .ConfigureAwait(true);
            return [.. result.Items];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"读取{scope.DisplayName}的「{row.Title}」失败", error);
            if (IsCurrent(token) && !NoticeOpen) Report($"读取「{row.Title}」失败", error);
            return [];
        }
    }

    /// <summary>
    /// 这一页是不是主页「继续观看」那一排点进来的。见 <see cref="ReadAsync"/>：这一页的条目整份由服务器那条
    /// Resume 接口给，通用查询一条都不发。
    /// </summary>
    private bool IsResumePage => _request?.Row == HomeLayout.HomeRowTarget.Resume;

    /// <summary>
    /// 这一页是不是 Jellyfin 的「接下来看」页。网页端 <c>list.html?type=nextup</c> 问的就是
    /// <c>Shows/NextUp</c> 本身，逐集列出每部剧的下一集；这里照办，不再是通用查询里「一集都没看过的剧集」。
    /// <para>
    /// 只限单来源：聚合模式开着时主页那一排整个不显示（见 <see cref="HomeLayout.ForSources"/>），多来源这一页
    /// 没有入口；万一被打开，仍走原来的通用查询，不把几家服务器的 NextUp 拼成一份没有服务器名可认的清单。
    /// </para>
    /// </summary>
    private bool IsJellyfinNextUpPage =>
        !Aggregated && IsJellyfin && _request?.Row == HomeLayout.HomeRowTarget.NextUp;

    /// <summary>
    /// 「排序」与「筛选」这两颗键在这一页在不在。
    /// <para>
    /// 继续观看那一页的次序和口径都由服务器那条 Resume 接口定（已看的不列、被移出的不列），两颗键按下去
    /// 什么都不会变 —— <see cref="SortKey"/> 改了不发、<see cref="_filters"/> 也进不了那次请求。与其摆着两颗
    /// 骗人的键（项目规矩：界面不许骗人），不如收起来；Emby 自己的继续观看也不给这两颗。视图切换留着：
    /// 那是这张网格怎么画，与服务器无关。
    /// </para>
    /// <para>
    /// Jellyfin 的「接下来看」页同理：网页端 <c>list.js</c> 在 nextup 页把排序键关掉、筛选目录里也没有任何一行
    /// （<c>getVisibleFilters</c> 对 nextup 返回空数组），这边的接口只认 StartIndex/Limit 与服务器自己的次序。
    /// </para>
    /// </summary>
    public Visibility SortFilterVisibility => Show(HasToolbar && !IsResumePage && !IsJellyfinNextUpPage && !IsServerPlaylistPage && !Aggregated
        && !IsBrowseIndex
        && (!IsPlexSection || PlexHasSorts)
        // 飞牛搜索走 /search/list，排序参数不会随搜索发出；摆一颗按了不动的排序键比不摆更糟。
        && !(IsFnNas && _request?.IsSearch == true));

    /// <summary>
    /// Jellyfin's filter button: its own row catalogue, and its own pages that do not have one. A null
    /// collection type only means the list page; a season or episode grid also has no collection type
    /// and must not borrow the list page's filter menu through <see cref="JellyfinLibrary.HasFilter"/>.
    /// </summary>
    private bool JellyfinFiltersSupported => IsJellyfin
        && (IsJellyfinListPage
            || _request?.IsSearch == true
            || (FilterCollectionType is not null && JellyfinLibrary.HasFilter(FilterCollectionType, Section)));

    /// <summary>
    /// The collection type used for the filter catalogue. A search page has no library root in its
    /// request, so it borrows the movie row set rather than falling back to Emby's.
    /// </summary>
    private string? FilterCollectionType => CollectionType ?? (_request?.IsSearch == true ? "movies" : null);

    public Visibility FilterVisibility => Show(HasToolbar && !IsResumePage && !IsJellyfinNextUpPage && !IsServerPlaylistPage && !Aggregated
        && !IsBrowseIndex
        && Section != LibrarySection.Folders && Section != LibrarySection.Collections
        && (IsJellyfin ? JellyfinFiltersSupported : SupportsFilterPanel)
        // 飞牛搜索走的是 /search/list，它没有标签参数；在搜索页摆一个不起作用的筛选比不摆更糟。
        && !(IsFnNas && (_request?.IsSearch == true || _request?.PersonId is not null)));

    /// <summary>
    /// Handed the navigation payload and the four capabilities one grid draws from, once per navigation to
    /// the page.
    /// <para>
    /// <paramref name="settings"/> is kept rather than only read here, because this grid writes back to it
    /// too — the sort and the filters are remembered per library root. <paramref name="capabilities"/> is
    /// kept for the same shape of reason: the server version may still have been in flight when the page
    /// opened, so the sort menu asks for it when it is opened rather than now.
    /// </para>
    /// </summary>
    internal void Attach(
        LibraryRequest request,
        IShellActions actions,
        ISettingsService settings,
        EmbySession session,
        EmbyImageStore images,
        IServerCapabilities capabilities,
        Momoka.MoviePilot.MoviePilotService? moviePilot = null)
    {
        Cancel();
        _active = true;
        _recentLoaded = false;
        _embySourceActive = !request.IsSearch || request.SearchSource == 0;
        _scope = request.Source ?? images.CaptureScope();
        _defaultScope = _scope;
        _sources = request.Source is { } source ? [source]
            : request.ParentId is not null || request.PersonId is not null ? _scope is null ? [] : [_scope]
            : session.Sources.ToArray();
        _favoriteAccounts = [];
        if (request.IsFavorites)
        {
            _favoriteAccounts = FavoriteAccounts.Applicable(_sources);
            if (request.FavoriteAccountKey is { } selected
                && _favoriteAccounts.All(source => source.Key != selected))
                request.FavoriteAccountKey = null;
            _sources = FavoriteAccounts.Select(_favoriteAccounts, request.FavoriteAccountKey);
            // 收藏页只问一个账号时，这一页的排序、筛选与服务器风味都换成那个账号的。
            if (_sources.Count == 1) _scope = _sources[0];
        }
        _request = request;
        if (request.IsSearch && !_sources.Any(source => LibrarySearch.SupportsCategory(source.Connection.ServerKind, request.SearchCategory)))
            request.SearchCategory = LibrarySearchCategory.TopResults;
        _removed = request.Services.GetService(typeof(RemovedMedia)) as RemovedMedia ?? _removed;
        _sourceTokens = BrowseSnapshotKeys.Sources(_sources);
        _restoredFromCache = false;
        _windowStart = 0;
        _windowRejected = false;
        _windowNeedsPrefix = false;
        _actions = actions;
        _settings = settings;
        _images = images;
        _capabilities = capabilities;
        _moviePilot = moviePilot;
        ResetMoviePilotSubscriptionState();
        // 搜索页等真的有词要搜时再读（见 OnSearchTextChanged）；普通媒体库页进来就要拿它标封面。
        if (request.IsSearch != true) EnsureMoviePilotSubscriptions();

        // 「海报宽度」那一行设置 2026-09-05 删掉了，宽度回到 CardSize 固定的默认档。
        CardWidth = Momoka.Infrastructure.CardSize.PosterWidth;

        Heading = request.IsSearch ? LibraryRequest.SearchTitle(request.SearchTerm!) : request.Title;
        SearchText = request.SearchTerm ?? "";
        // 空搜索框切到收藏或媒体库时词没变，setter 不会发通知；这几块的显隐必须按新请求重算一次。
        RaiseSearchVisibility();

        // 「这里没有内容」读起来像仓库空了，而这一页是「你还没看什么」—— 一部都没看完过的时候，那两句话说的
        // 其实是两件事（2026-09-14「继续观看」那一排接通之后才有人走到这一页）。两排的空页文案也分开：继续观看
        // 那一页装的是「看到一半的」（见 BuildQuery 的 Resume 分支），空了说的是「还没开头」；接下来看那一页
        // 在 Jellyfin 上装的是下一集（Shows/NextUp），空了说的是「没有下一集」；Emby 那一页仍是「没看完的剧集」。
        RefreshEmptyNotice();
        OnPropertyChanged(nameof(SearchVisibility));
        OnPropertyChanged(nameof(MoviePilotTabsVisibility));

        // 这两颗键在不在，也是这一页的身份说的（见 SortFilterVisibility）—— 换一个请求就得重问一次。
        OnPropertyChanged(nameof(SortFilterVisibility));
        OnPropertyChanged(nameof(FilterVisibility));
        OnPropertyChanged(nameof(FnNasFilterTextVisibility));
        OnPropertyChanged(nameof(FilterButtonWidth));
        OnPropertyChanged(nameof(LayoutVisibility));
        OnPropertyChanged(nameof(SortIconVisibility));
        OnPropertyChanged(nameof(FilterIconVisibility));
        OnPropertyChanged(nameof(ItemCountVisibility));

        ResetFnNasFilters();
        ResetPlex();

        if (IsSectionLibrary && !BrowseSections.Any(entry => entry.Section == request.Section))
        {
            request.Section = LibrarySection.Items;
            request.BrowseGroup = null;
        }
        RestoreSort();
        RestoreFilters();
        RestoreDisplay();
        if (!CanFilterByAlpha) ClearAlphaPrefix();
        RefreshBrowseChrome();
        EnsureRecentSearches();
    }

    /// <summary>由页面在 <see cref="Attach"/> 前交给本页。</summary>
    internal void UseSnapshots(BrowseSnapshotStore snapshots) => _snapshots = snapshots;

    /// <summary>这一页的卡片是先从快照恢复的；页面据此跳过串行重读、直接落回滚动位置。</summary>
    internal bool RestoredFromCache => _restoredFromCache;

    /// <summary>Only a complete bounded root can retain its live controls and card state off-tree.</summary>
    internal bool NavigationReuseEligible => WindowEligible && !_windowNeedsPrefix && _active && _firstPage && IsReady && !Busy && !_pageFailed
        && Cards.Count <= BrowseSnapshotStore.MaxItemsPerSnapshot && _scope?.IsAvailable == true;

    private string NavigationContentKey() => BrowseSnapshotKeys.Library(_sourceTokens, _request!, SortKey,
        SortDescending, _filters, _fnNasFilters, _display, _plexFilters, AlphaPrefix);

    private string NavigationPreferencesKey()
    {
        var ui = Settings.Ui;
        var key = MemoryKey()!;
        // Capture just this library's saved preferences: importing settings while the page is off-tree
        // must not retain cards whose query or presentation now belongs to different preferences.
        return JsonSerializer.Serialize(new object?[]
        {
            ui.Sort.GetValueOrDefault(key), ui.Filters.GetValueOrDefault(key),
            ui.Display.GetValueOrDefault(key), ui.Views.GetValueOrDefault(key), ui.PlexFilters.GetValueOrDefault(key)
        }, EmbyHttp.Json);
    }

    internal bool TryResumeNavigation(LibraryRequest request, ISettingsService settings)
    {
        if (_active || _retainedNavigationKey is null || !ReferenceEquals(request, _request)
            || !ReferenceEquals(settings, _settings) || !WindowEligible || _windowNeedsPrefix || !_firstPage
            || !IsReady || Busy || _pageFailed || Cards.Count > BrowseSnapshotStore.MaxItemsPerSnapshot || _scope?.IsAvailable != true
            || _scope.PermissionRevision != _retainedPermissionRevision
            || _sourceTokens.Count != 1 || _sourceTokens[0].Key != _scope.Key
            || !ReferenceEquals(_sourceTokens[0].Owner, _scope.UserStateOwner)
            || _retainedNavigationKey != NavigationContentKey() || _retainedPreferences != NavigationPreferencesKey()) return false;

        Resume(reload: false);
        _restoredFromCache = true;
        RowsArrived();
        return true;
    }

    /// <summary>A cached page type can receive a different request; discard the old content before Attach.</summary>
    internal void ClearNavigationContent()
    {
        Cancel();
        _retainedNavigationKey = null;
        _retainedPreferences = null;
        foreach (var card in Cards) card.AbandonPoster();
        Cards.Clear();
        foreach (var shelf in RecommendedShelves) shelf.Clear();
        RecommendedShelves.Clear();
        foreach (var row in FavoriteRows)
        {
            foreach (var card in row.Cards) card.AbandonPoster();
            row.Cards.Clear();
        }
        FavoriteRows.Clear();
        VisibleFavoriteRows.Clear();
        UpcomingDays.Clear();
        _cursor = null;
        _resumeRead.Clear();
        _windowStart = 0;
        _rawReadEnd = 0;
        _firstPage = false;
        _total = NotLoaded;
        _restoredFromCache = false;
        IsReady = false;
        ShowEmptyNotice = false;
        ClearNotice();
    }

    /// <summary>
    /// 搜索、收藏、推荐和即将播出各有自己的结构或即时语义，不进入快照；普通网格（含聚合与继续观看）
    /// 才按查询键复用条目。收藏页按 <see cref="IsFavoritesPage"/> 判定（分区与来源），不能只看
    /// <see cref="LibraryRequest.IsFavorites"/> —— 从详情页钻进来的收藏分区 Tag 是空的。
    /// </summary>
    private bool CacheEligible => _removed.Count == 0 && _snapshots is not null && _request is { IsSearch: false }
        && !_request.IsFavorites && !IsFavoritesPage && !IsRecommendedPage && !IsUpcomingPage;

    private void RefreshSnapshotKey()
    {
        var previous = _snapshotKey;
        _snapshotKey = _request is not null && _settings is not null && CacheEligible ? NavigationContentKey() : null;
        if (_snapshotKey is not null && _request?.AnchorQueryKey is { } anchorKey && anchorKey != _snapshotKey) ClearAnchor();
        if (_snapshotKey != previous) OnPropertyChanged(nameof(CachedLibraryTotal));
    }

    /// <summary>Previous total for this query and login, without restoring the cards before the first frame.</summary>
    internal int? CachedLibraryTotal =>
        _active && SourcesAvailable && CacheEligible && _snapshotKey is not null && _snapshots is not null
        && _snapshots.TryGetLibrary(_snapshotKey, _sourceTokens, out var snapshot)
        && snapshot is { FirstPage: true, Total: >= 0 } ? snapshot.Total : null;

    /// <summary>
    /// Runs the search page's box. Reloads in place rather than navigating: a new page per search would
    /// stack an entry on the back stack for every word typed, and the grid the user is looking at —
    /// its sort, its view shape, its filters — is the same grid either way.
    /// </summary>
    internal async Task SearchAsync(string term, bool remember = true)
    {
        if (!_active || !SourcesAvailable || _request is not { IsSearch: true } request) return;

        var query = term.Trim();
        request.SearchTerm = query;
        request.ScrollOffset = 0;
        request.LoadedCount = 0;
        SearchText = query;
        Heading = LibraryRequest.SearchTitle(query);

        var loading = ReloadAsync();
        var queryToken = QueryToken;
        await loading.ConfigureAwait(true);
        if (!QueryCurrent(queryToken) || !ReferenceEquals(_request, request) || request.SearchTerm != query || _pageFailed) return;
        if (remember && query.Length > 0) RememberSearch();
        // 记住一条搜索会让按需加载失效；提交空查询时再把刚记住/刚打开过的条目摆出来。
        if (query.Length == 0) EnsureRecentSearches();
    }

    public override Task ReloadAsync() => LoadAsync(reset: true);

    /// <summary>删除原位改变集合并回退所属服务器的消费量，删除前发出的分页响应作废。</summary>
    internal async Task<bool> RemoveAsync(CardItem card, CancellationToken queryToken, bool deleted = true)
    {
        if (!QueryCurrent(queryToken)) return false;
        if (IsRecommendedPage)
        {
            if (!card.IsCurrent || !RecommendedShelves.Any(shelf => shelf.Cards.Contains(card))) return false;
            foreach (var shelf in RecommendedShelves)
                foreach (var existing in shelf.Cards.Where(existing => existing.Item.IdentityKey == card.Item.IdentityKey).ToArray())
                {
                    existing.AbandonPoster();
                    shelf.Cards.Remove(existing);
                }
            _total = RecommendedShelves.Sum(shelf => shelf.Cards.Count);
            ShowEmptyNotice = _total == 0;
            RowsArrived();
            return true;
        }
        if (!Cards.Contains(card)) return false;
        if (IsFavoritesPage) return await RemoveFavoriteAsync(card, deleted).ConfigureAwait(true);
        // 容器会连带删除未加载的后代；查询刚切换时屏上也可能仍是旧排序，不能据旧集合推算新分页。
        if (WindowEligible || Aggregated || _request?.IsSearch == true || !_firstPage || deleted && (card.Item.IsFolder || card.Item.Type is EmbyItemType.Series
            or EmbyItemType.Season or EmbyItemType.Folder or EmbyItemType.BoxSet or EmbyItemType.Playlist))
            return await RefreshAfterRemovalAsync(queryToken).ConfigureAwait(true);
        base.Cancel();
        // 保留查询身份，菜单里已发出的其他删除仍属于这一页；只撤销读取和字母跳转。
        _jumps.Cancel();
        card.AbandonPoster();
        Cards.Remove(card);
        if (IsUpcomingPage && _upcomingReadCount > 0) _upcomingReadCount--;
        UpdateUpcomingDays();
        var consumed = !IsResumePage || _resumeRead.Remove(card.Item.IdentityKey);
        if (IsResumePage && consumed && card.Scope is { } source) _cursor?.RemoveConsumed(source.Key);
        if (consumed && _total > 0) _total--;
        _firstPage = true;
        SetPageFailed(false);
        IsReady = true;
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
        return true;
    }

    /// <summary>Accepted batch deletions stay hidden even when the following page refresh fails.</summary>
    internal async Task<bool> RemoveBatchAsync(IReadOnlyList<EmbyItem> deleted, CancellationToken queryToken)
    {
        if (!QueryCurrent(queryToken)) return false;
        _rawReadEnd = Math.Max(_rawReadEnd, WindowEnd);
        foreach (var item in deleted) _removed.Remember(item);
        base.Cancel();
        _jumps.Cancel();
        foreach (var card in Cards.Where(card => _removed.Hides(card.Item)).ToArray())
        {
            card.AbandonPoster();
            Cards.Remove(card);
        }
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
        // Once removals break server-index mapping, retain the prefix through the old viewport.
        // This keeps its anchor available and gives the next page one consistent raw cursor.
        return await RefreshAfterRemovalAsync(queryToken, _rawReadEnd).ConfigureAwait(true);
    }

    /// <summary>
    /// 「继续观看」那一页的一张卡被标成已看之后，把那一格收拾干净 —— 单集换成本剧的下一集，电影、以及没有
    /// 下一集的单集一律撤掉（用户令 2026-10-15）。
    /// <para>
    /// 与主页那一排同一份判据、同一段收尾（<see cref="ResumeSlot"/>）：那两个面子讲的是同一件事，口径必须一样
    /// —— 2026-09-22「一排 1 项、进去 9 项」那次就是两个面子各说各话。
    /// </para>
    /// <para>
    /// 只在继续观看那一页动手：别的页上的卡标记已看只是它自己那个对勾的事，条目还在这一页里。
    /// </para>
    /// </summary>
    internal void MarkedWatched(CardItem card)
    {
        if (IsResumePage) _ = AfterWatchedAsync(card);
    }

    private async Task AfterWatchedAsync(CardItem card)
    {
        var queryToken = _queryToken;
        if (!QueryCurrent(queryToken) || card.Scope is not { IsAvailable: true } scope || !Cards.Contains(card)) return;

        var watched = card.Item;
        var watchedRevision = card.WatchedRevision;

        // 写入已确认后原项已经从服务器 Resume 清单移除。先撤销可能还用旧偏移读取的分页，再回退
        // 它所属来源；不能等下一集补读完才记账，更不能把补入的无续播下一集算作原始记录。
        if (_resumeRead.Remove(watched.IdentityKey))
        {
            base.Cancel();
            _jumps.Cancel();
            IsReady = _firstPage;
            _cursor?.RemoveConsumed(scope.Key);
            if (_total > 0) _total--;
            RowsArrived();
        }

        // 下一集先问回来再动屏（同主页那一排）：先撤后插会让这一格空着闪一下。问不出来（最后一集、断线、
        // 离页）都按「没有下一集」办。
        var next = ResumeRow.WantsNext(watched)
            ? await ResumeSlot.NextEpisodeAsync(scope, watched, Category).ConfigureAwait(true)
            : null;

        // 这一趟往返里页面可能已经走了、换了账号、或者换了一次查询：那就一个字都别动。
        if (!QueryCurrent(queryToken) || !card.IsCurrent || !Cards.Contains(card)
            || card.WatchedRevision != watchedRevision || !card.Watched) return;

        var slot = ResumeSlot.Apply(Cards, card, next, NewCard);
        Log.Info(Category, slot is null
            ? $"「{watched.Name}」标记已看，从继续观看撤下"
            : $"「{watched.Name}」标记已看，那一格换成「{slot.Name}」");

        // 总数说的是服务器 Resume 记录，合成显示槽的撤换不再改这份账。
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
    }

    /// <summary>照这一页当前的显示设置造一张卡（同 <see cref="LoadAsync"/> 那一句）。</summary>
    /// <remarks>
    /// 索引页那一支（2026-10-18 用户令）：卡片上只有**一张图 + 居中的一个名字**，没有第二行字、没有角标。
    /// 那几个决定各自都有原因：
    /// <list type="bullet">
    /// <item><c>subtitle: ""</c> 是必须的 —— 不传的话 <see cref="EmbyItem.CardSubtitle"/> 会把
    /// <c>Type</c> 原样写出来，屏上于是变成「动画 / Genre」「AT-X / Studio」这种中英各一半的行。</item>
    /// <item><c>indicators: false</c>：一个类型没有「看过 / 收藏」可言（服务器那边也一样，见
    /// <see cref="EmbyItemType.TracksUserState"/> 对 Genre / Studio 的判据）。</item>
    /// <item><c>containArtwork</c>：只有台标要留边（铺满会把字切掉），四格封面照旧铺满。</item>
    /// </list>
    /// </remarks>
    private CardItem NewCard(EmbyItem item)
    {
        CardItem card = IsUpcomingPage
            ? new(item, _images!, _upcomingCardWidth, wide: true,
                subtitle: LibraryUpcoming.Subtitle(item), title: LibraryUpcoming.Title(item),
                artwork: LibraryUpcoming.Artwork(item), indicators: false, upcoming: true)
            : IndexKind != LibraryIndexKind.None
            ? new(item, _images!, CardBuildWidth, CardBuildWide,
                subtitle: "", indicators: false, imageTypes: CardImageTypes,
                title: item.Name,
                containArtwork: LibraryIndexCards.ContainArtwork(IndexKind),
                aspect: LibraryIndexCards.Aspect(IndexKind))
            : new(item, _images!, CardBuildWidth,
                // 搜索结果的单集按 16:9 剧照摆（用户令 2026-11-01），其余照这一面墙的宽窄。
                CardBuildWide || (_request?.IsSearch == true && item.Type == EmbyItemType.Episode),
                subtitle: CardLine(item),
                // 飞牛横卡把竖版海报摆在正中、同一张图铺底，所以先要 Primary；别的视图照旧。
                imageTypes: IsFnNas && View == LibraryView.Thumb
                    ? [EmbyImageStore.Primary, EmbyImageStore.Thumb] : CardImageTypes,
                tableFields: View == LibraryView.Table ? Fields : null,
                note: LibraryCardText.Note(item, Fields),
                title: Section is LibrarySection.Episodes or LibrarySection.Folders
                    ? LibraryCardText.Title(item, Fields, Section) : null,
                fnNasWide: IsFnNas && View == LibraryView.Thumb,
                folderFrame: Section == LibrarySection.Folders && View == LibraryView.Poster,
                cardLayout: IsCardFrameView,
                // 搜索结果里的单集用另一档框线（见 PosterCard 的 EpisodeFrameStyle）；别的页面不动。
                episodeFrame: _request?.IsSearch == true);
        card.MoviePilotSubscribed = _moviePilotSubscriptionIndex.Contains(item);
        return card;
    }

    /// <summary>只在当前合集页生成关系上下文；查询取消后旧菜单立即失效。</summary>
    internal void PrepareCollectionMembers()
    {
        foreach (var card in Cards)
            card.CollectionMembership = _active && _scope is { IsAvailable: true } source
                && _request is { ParentType: EmbyItemType.BoxSet, ParentId.Length: > 0, IsSearch: false, Row: null }
                && source.Connection.ServerKind is MediaServerKind.Emby or MediaServerKind.Jellyfin
                && card.Scope is { } owner && ReferenceEquals(owner.UserStateOwner, source.UserStateOwner)
                    ? new CollectionMembership(source, _request.ParentId, card.Item.Id, _queryToken) : null;
    }

    /// <summary>成员关系已确认移除；只更新当前合集的分页计数，不将媒体列为删除。</summary>
    internal void ForgetCollectionMember(CardItem card, CancellationToken query)
    {
        if (!QueryCurrent(query) || card.CollectionMembership?.Matches(card.Item) != true
            || !Cards.Contains(card)) return;
        base.Cancel();
        _jumps.Cancel();
        card.AbandonPoster();
        Cards.Remove(card);
        if (_total > 0) _total--;
        IsReady = _firstPage;
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
    }

    /// <summary>
    /// 卡片底下那一行字。勾了字段就按勾的拼；一项能说的都没有时交回卡片自己的副标题（
    /// 剧集的「S01E02 · 剧名」、文件夹的「文件夹」），总比留一行空白强。
    /// </summary>
    private string? CardLine(EmbyItem item) => Section is LibrarySection.Episodes or LibrarySection.Folders
        ? LibraryCardText.Subtitle(item, Fields, Section)
        : LibraryCardText.Line(item, Fields) is { Length: > 0 } line ? line : null;

    private async Task<bool> RefreshAfterRemovalAsync(CancellationToken queryToken, int minimumRows = 0)
    {
        if (WindowEligible) return await RefreshWindowAsync(queryToken, background: false).ConfigureAwait(true);
        var wanted = Math.Max(minimumRows, Math.Max(Cards.Count, LibraryBrowse.ChunkSize));
        _firstPage = false;
        _jumps.Cancel();
        var token = BeginLoad();
        try
        {
            var cursor = UsesQueryCursor ? NewCursor() : null;
            var items = new List<EmbyItem>();
            var total = 0;
            do
            {
                var result = cursor is not null
                    ? await ReadCursorAsync(cursor, token).ConfigureAwait(true)
                    : await ReadAsync(items.Count, token).ConfigureAwait(true);
                if (!QueryCurrent(queryToken) || !IsCurrent(token)) return false;
                total = result?.TotalRecordCount ?? 0;
                if (result is null || result.Items.Count == 0) break;
                items.AddRange(result.Items);
            } while (items.Count < Math.Min(wanted, total));

            // 原有卡片原位保留，只移除消失的项并补入需要的项，避免容器、焦点和海报整页重建。
            var retained = Cards.DistinctBy(card => card.Item.IdentityKey).ToDictionary(card => card.Item.IdentityKey, StringComparer.Ordinal);
            var desired = items.Where(item => !_removed.Hides(item)).Select(item => retained.TryGetValue(item.IdentityKey, out var existing) ? existing
                : NewCard(item)).ToArray();
            _cursor = cursor;
            _rawReadEnd = items.Count;
            _windowStart = 0;
            _resumeRead.Clear();
            if (IsResumePage)
                foreach (var item in items) _resumeRead.Add(item.IdentityKey);
            var kept = desired.ToHashSet();
            for (var index = Cards.Count - 1; index >= 0; index--)
                if (!kept.Contains(Cards[index]))
                {
                    Cards[index].AbandonPoster();
                    Cards.RemoveAt(index);
                }
            for (var index = 0; index < desired.Length; index++)
            {
                var current = Cards.IndexOf(desired[index]);
                if (current < 0) Cards.Insert(index, desired[index]);
                else if (current != index) Cards.Move(current, index);
            }
            _total = total;
            if (IsUpcomingPage)
            {
                _upcomingReadCount = items.Count;
                UpdateUpcomingDays();
            }
            _firstPage = true;
            SetPageFailed(false);
            ShowEmptyNotice = Cards.Count == 0;
            RowsArrived();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            if (QueryCurrent(queryToken) && IsCurrent(token))
            {
                SetPageFailed(true);
                Report(UiText.Translate("更新删除后的列表失败，请刷新重试"), error);
            }
            return false;
        }
        finally { EndLoad(token); }
    }

    /// <summary>
    /// 同一身份、同一来源集合与同一查询下，先用上次读到的条目把网格摆出来。命中时这一页不再串行重读
    /// 之前翻过的每一页，滚动由页面按导航请求恢复；服务器是否变化交给 <see cref="RevalidateAsync"/>。
    /// </summary>
    internal bool RestoreSnapshot()
    {
        var timing = NavigationTiming.Capture();
        if (timing is null) return RestoreSnapshotCore();
        timing.Mark("library-restore-begin");
        try { return RestoreSnapshotCore(); }
        finally { timing.Mark("library-restore-end", Cards.Count); }
    }

    private bool RestoreSnapshotCore()
    {
        _restoredFromCache = false;
        if (!CacheEligible || _snapshotKey is null || _snapshots is null || _request is null) return false;
        if (!_snapshots.TryGetLibrary(_snapshotKey, _sourceTokens, out var snapshot)) return false;
        if (snapshot.StartIndex > 0 && !HasSavedAnchor) return false;

        // 缓存只保存有上限的条目；离开时已经翻得比它更深时按未命中处理，不把滚动恢复到被截断的位置。
        if (!snapshot.FirstPage || !WindowEligible && (snapshot.StartIndex != 0 || _request.LoadedCount > snapshot.Items.Count)) return false;
        if (WindowEligible && HasSavedAnchor
            && (_request.AnchorIndex < snapshot.StartIndex || _request.AnchorIndex >= snapshot.StartIndex + snapshot.Items.Count)) return false;

        _queries.Cancel();
        _queryToken = _queries.Begin();
        base.Cancel();
        var timing = NavigationTiming.Capture();
        timing?.Mark("library-cards-begin");
        foreach (var card in Cards) card.AbandonPoster();
        Cards.Clear();
        _windowStart = snapshot.StartIndex;
        foreach (var item in snapshot.Items.Where(item => !_removed.Hides(item))) Cards.Add(NewCard(item));
        timing?.Mark("library-cards-end", Cards.Count);

        _total = snapshot.Total;
        _firstPage = true;
        _pageFailed = false;
        _upcomingReadCount = snapshot.UpcomingReadCount;
        _resumeRead.Clear();
        foreach (var key in snapshot.ResumeRead) _resumeRead.Add(key);
        _cursor = snapshot.Cursor?.Copy();
        SetPageFailed(false);
        EmptyNotice = UiText.Translate("这里没有内容");
        ShowEmptyNotice = Cards.Count == 0;
        RefreshUpcomingState();
        UpdateUpcomingDays();
        UpdateSearchGroupMetrics();
        IsReady = true;
        _restoredFromCache = true;
        RowsArrived();
        Log.Info(Category, $"暖缓存命中：{Heading}，{Cards.Count} 项");
        return true;
    }

    private void CaptureSnapshot()
    {
        if (!CacheEligible || !_active || !_firstPage || _snapshotKey is null || _snapshots is null) return;

        if (!WindowEligible && Cards.Count > BrowseSnapshotStore.MaxItemsPerSnapshot)
        {
            _snapshots.InvalidateLibrary(_snapshotKey);
            return;
        }

        var window = WindowEligible ? SnapshotWindow() : (LocalStart: 0, Count: Cards.Count);
        _snapshots.StoreLibrary(_snapshotKey, _sourceTokens, new LibrarySnapshot
        {
            Items = [.. Cards.Skip(window.LocalStart).Take(window.Count).Select(card => card.Item)],
            StartIndex = _windowStart + window.LocalStart,
            Total = _total,
            FirstPage = _firstPage,
            UpcomingReadCount = _upcomingReadCount,
            ResumeRead = [.. _resumeRead],
            Cursor = _cursor
        });
    }

    /// <summary>
    /// 暖缓存上屏后的核对：先读一页并比较总数与首屏指纹。相同就只续期，不重读后面几页；不同才按缓存深度
    /// 重读到原条数并做一次增量合并。失败保留当前内容；身份／权限失效时清空，不继续展示无权读取的内容。
    /// </summary>
    internal async Task RevalidateAsync()
    {
        if (!_active || !_restoredFromCache || !CacheEligible || _snapshotKey is null || _snapshots is null) return;
        // 用户已经开始翻页时不抢同一趟载入：后台核对可以等下一次导航，不能把正在读的下一页取消掉。
        if (Busy) return;
        if (WindowEligible)
        {
            await RefreshWindowAsync(_queryToken, background: true).ConfigureAwait(true);
            return;
        }

        var token = BeginBackgroundLoad();
        var queryToken = _queryToken;
        try
        {
            var cursor = UsesQueryCursor ? NewCursor() : null;
            var first = await ReadFreshPageAsync(0, cursor, token).ConfigureAwait(true);
            if (first is null || !QueryCurrent(queryToken) || !IsCurrent(token)) return;

            if (first.TotalRecordCount == _total && FirstPageMatches(first.Items))
            {
                CaptureSnapshot();
                return;
            }

            // 新增或删除会改变总数：按差额把原来那段读全，既不少显示一条，也不为一个新条目把上限读满。
            var wanted = Math.Min(
                Cards.Count + Math.Max(0, first.TotalRecordCount - _total),
                BrowseSnapshotStore.MaxItemsPerSnapshot);
            var items = new List<EmbyItem>(first.Items);
            var total = first.TotalRecordCount;
            while (items.Count < wanted)
            {
                var next = await ReadFreshPageAsync(items.Count, cursor, token).ConfigureAwait(true);
                if (next is null || next.Items.Count == 0) break;
                items.AddRange(next.Items);
                total = next.TotalRecordCount;
            }

            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            // A cursor has consumed complete server pages. Dropping the excess here would skip
            // those records on the next append; an oversized result simply won't be cached.
            if (cursor is null && items.Count > wanted) items.RemoveRange(wanted, items.Count - wanted);

            ApplyRefreshed(items, total, cursor);
            Log.Info(Category, $"暖缓存后台核对：{Heading} 内容有变化，已就地更新 {Cards.Count} 项");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!IsCurrent(token)) return;

            if (!SourcesAvailable || FailureDropsContent(error))
            {
                _snapshots.InvalidateLibrary(_snapshotKey);
                foreach (var card in Cards) card.AbandonPoster();
                Cards.Clear();
                _windowStart = 0;
                _total = NotLoaded;
                _firstPage = false;
                SetPageFailed(true);
                ShowEmptyNotice = false;
                Report($"读取「{Heading}」失败，请刷新重试", error);
                return;
            }

            Log.Warn(Category, "暖缓存后台核对失败，保留上次内容", error);
            Notify(null, "后台刷新失败，仍显示上次读取的内容；可稍后刷新重试。",
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
        }
        finally
        {
            EndLoad(token);
        }
    }

    private async Task<ItemsResult?> ReadFreshPageAsync(int start, AggregateQueryCursor? cursor, CancellationToken token)
    {
        if (cursor is null) return await ReadAsync(start, token).ConfigureAwait(true);

        // 核对失败必须整页失败：部分来源空回来会被当成「内容变少了」，把仍有内容的缓存删掉。
        var page = await cursor.ReadAsync((key, offset, ct) =>
                ReadSourceAsync(_sources.First(source => source.Key == key), offset, ct),
            token, allowPartialFailure: false).ConfigureAwait(true);
        return page.Result;
    }

    private bool FirstPageMatches(IReadOnlyList<EmbyItem> items)
    {
        if (items.Count > Cards.Count) return false;
        for (var index = 0; index < items.Count; index++)
            if (!ItemFingerprint.Same(Cards[index].Item, items[index])) return false;
        return true;
    }

    /// <summary>
    /// 把后台重新读到的条目并回现有集合：身份与展示指纹都没变的卡留着，只增删和移动真正变化的那些。
    /// </summary>
    private void ApplyRefreshed(IReadOnlyList<EmbyItem> items, int total, AggregateQueryCursor? cursor)
    {
        CardRefresh.Apply(Cards, Cards.Move, items.Where(item => !_removed.Hides(item)), NewCard);

        _total = total;
        _cursor = cursor;
        _firstPage = true;
        ReconcileAnchor();
        SetPageFailed(false);
        if (IsResumePage)
        {
            _resumeRead.Clear();
            foreach (var item in items) _resumeRead.Add(item.IdentityKey);
        }

        EmptyNotice = UiText.Translate("这里没有内容");
        ShowEmptyNotice = Cards.Count == 0;
        UpdateUpcomingDays();
        UpdateSearchGroupMetrics();
        // RowsArrived 会写快照并通知页面补页；这里不再重复写一次。
        RowsArrived();
    }

    private static bool FailureDropsContent(Exception error) =>
        error is EmbyTokenExpiredException or UnauthorizedAccessException
        || error is EmbyApiException
        {
            StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
        };

    /// <summary>
    /// Reads one page of rows: the first, or the next.
    /// </summary>
    /// <param name="reset">
    /// True to replace what is on screen. A reset supersedes whatever is in flight — the user changed
    /// the sort, and the rows now arriving belong to a query nobody is looking at. An append waits its
    /// turn instead, because two appends at once would both start from the same offset.
    /// </param>
    private async Task LoadAsync(bool reset)
    {
        if (!_active || _request is null || _actions is null) return;
        if (!SourcesAvailable)
        {
            // 收藏页在没有任何能列收藏的来源（例如只登录了 Plex）时给出空态，不留下永远转不完的加载。
            if (_request.IsFavorites && _sources.Count == 0)
            {
                _total = 0;
                _firstPage = true;
                SetPageFailed(false);
                EmptyNotice = UiText.Translate("没有可读取收藏的账号");
                ShowEmptyNotice = true;
                IsReady = true;
                RowsArrived();
            }
            return;
        }
        // 推荐页不是一面网格：三排货架各问一次，没有翻页、没有字母跳转、没有「共 N 项」。整条路分开走，
        // 下面那些分页与游标的账一笔都不记（见 LoadRecommendedAsync）。
        if (IsRecommendedPage)
        {
            await LoadRecommendedAsync(reset).ConfigureAwait(true);
            return;
        }
        if (IsFavoritesPage)
        {
            await LoadFavoritesAsync(reset).ConfigureAwait(true);
            return;
        }
        if (!reset && (Busy || !HasMore || !_firstPage || _pageFailed)) return;
        if (reset)
        {
            var previousKey = _snapshotKey;
            RefreshSnapshotKey();
            if (!_windowNeedsPrefix && WindowEligible && _firstPage && _windowStart > 0 && previousKey == _snapshotKey)
            {
                _queryToken = _queries.Begin();
                _jumps.Cancel();
                await RefreshWindowAsync(_queryToken, background: false).ConfigureAwait(true);
                return;
            }
            _windowStart = 0;
            _rawReadEnd = 0;
            _windowRejected = false;
            _windowNeedsPrefix = false;
            ClearAnchor();
            _favoriteLoads.Cancel();
            foreach (var row in FavoriteRows) row.Loading = false;
            _queryToken = _queries.Begin();
            _jumps.Cancel();
            _firstPage = false;
            SetPageFailed(false);
            _total = NotLoaded;
            _upcomingReadCount = 0;
            ResetCursor();
            ShowEmptyNotice = false;
            UpcomingDays.Clear();
            if (_request.IsSearch || IsSectionLibrary)
            {
                foreach (var card in Cards) card.AbandonPoster();
                Cards.Clear();
            }
        }
        var queryToken = _queryToken;
        var token = BeginLoad();
        RefreshUpcomingState();
        try
        {
            var start = reset ? 0 : IsUpcomingPage ? _upcomingReadCount : _removed.Count > 0 ? _rawReadEnd : WindowEnd;
            // HTTP 可以先完成而页面接收回调仍在队列里。读取只消费副本，在同一 UI 提交点确认
            // 查询/载入仍有效后，才把新游标和它的卡片一起发布；已看/删除取消旧页时原账不受影响。
            var cursor = UsesQueryCursor ? (_cursor ?? NewCursor()).Copy() : null;
            var result = cursor is not null
                ? await ReadCursorAsync(cursor, token).ConfigureAwait(true)
                : await ReadAsync(start, token).ConfigureAwait(true);
            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            if (cursor is not null) _cursor = cursor;
            if (reset)
            {
                foreach (var card in Cards) card.AbandonPoster();
                Cards.Clear();
            }
            _total = result?.TotalRecordCount ?? 0;
            if (WindowEligible && result?.Items.Any(item => item.Type == EmbyItemType.Episode) == true)
            {
                if (_windowStart > 0)
                {
                    _windowNeedsPrefix = true;
                    throw new IOException("媒体库返回了单集，请刷新后重新进入");
                }
                _windowRejected = true;
            }
            if (result is not null)
            {
                _rawReadEnd = start + result.Items.Count;
                // Upcoming pages share one identity set for the whole append, including duplicates
                // within the new page. Source-qualified keys and the existing generation guards stay intact.
                var upcomingKeys = IsUpcomingPage
                    ? Cards.Select(card => card.Item.IdentityKey).ToHashSet(StringComparer.Ordinal) : null;
                foreach (var item in result.Items)
                {
                    if (_removed.Hides(item)) continue;
                    if (IsResumePage) _resumeRead.Add(item.IdentityKey);
                    if (upcomingKeys is not null && !upcomingKeys.Add(item.IdentityKey)
                        || IsResumePage && Cards.Any(card => card.Item.IdentityKey == item.IdentityKey)) continue;
                    Cards.Add(NewCard(item));
                }
                if (IsUpcomingPage) _upcomingReadCount += result.Items.Count;
                if (result.Items.Count == 0 && !UsesQueryCursor) _total = IsUpcomingPage ? _upcomingReadCount : WindowEnd;
            }
            UpdateUpcomingDays();
            _firstPage = true;
            SetPageFailed(false);
            EmptyNotice = result is null ? UiText.Translate("输入关键字开始搜索")
                : _request.IsSearch ? UiText.Format("没有找到“{0}”的匹配结果", SearchText)
                : IsUpcomingPage ? UiText.Translate("暂无即将播出的剧集，可稍后刷新查看") : UiText.Translate("这里没有内容");
            ShowEmptyNotice = Cards.Count == 0;
            EndLoad(token);
            PageArrived?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            SetPageFailed(true);
            Log.Warn(Category, $"读取「{Heading}」失败", error);
            Report($"读取「{Heading}」失败，请刷新重试", error);
        }
        finally { EndLoad(token); }
    }

    internal CancellationToken QueryToken => _queryToken;

    internal bool QueryCurrent(CancellationToken token) =>
        _active && SourcesAvailable && _queries.IsCurrent(token);

    public override void Cancel()
    {
        if (_active)
        {
            _retainedNavigationKey = NavigationReuseEligible ? NavigationContentKey() : null;
            _retainedPreferences = _retainedNavigationKey is null ? null : NavigationPreferencesKey();
            _retainedPermissionRevision = _scope?.PermissionRevision ?? -1;
        }
        CaptureSnapshot();
        _active = false;
        ReleaseMatchingSubscriptionManager();
        _moviePilotSubscriptionGeneration++;
        _moviePilotSubscriptionLoad?.Cancel();
        _moviePilotSubscriptionLoad = null;
        _moviePilotSubscriptionsLoading = false;
        _moviePilotSubscriptionsAttempted = false;
        foreach (var card in MatchingSubscriptions) card.Release();
        MatchingSubscriptions.Clear();
        RaiseMoviePilotSubscriptionState();
        OnPropertyChanged(nameof(LayoutVisibility));
        _queries.Cancel();
        _jumps.Cancel();
        _favoriteLoads.Cancel();
        _fnNasFilterLifetime?.Cancel();
        _plexLifetime?.Cancel();
        PlexFilterOpen = false;
        PlexFilterLoading = false;
        FnNasFilterLoading = false;
        foreach (var row in FavoriteRows) row.Loading = false;
        base.Cancel();
        RowsArrived();
    }

    internal void Resume(bool reload = true)
    {
        if (_active) return;
        _active = SourcesAvailable;
        if (_active && IsPlex) ResumePlex();
        if (_active)
        {
            EnsureMoviePilotSubscriptions();
            MarkMoviePilotSubscriptions();
            RefreshMatchingSubscriptions();
        }
        OnPropertyChanged(nameof(LayoutVisibility));
        OnPropertyChanged(nameof(ExtendedSearchCategoriesVisibility));
        if (_active && !reload) _queryToken = _queries.Begin();
        if (_active && reload) _ = ReloadAsync();
    }

    public override void Dispose()
    {
        Cancel();
        foreach (var card in Cards) card.AbandonPoster();
        foreach (var shelf in RecommendedShelves) shelf.Clear();
        _favoriteLoads.Dispose();
        _fnNasFilterLifetime?.Dispose();
        _fnNasFilterLifetime = null;
        _plexLifetime?.Dispose();
        _plexLifetime = null;
        foreach (var row in RecentSearches) row.Card.AbandonPoster();
        _queries.Dispose();
        _jumps.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// One page of rows, from whichever source this grid's identity says.
    /// <para>
    /// 继续观看那一页（<see cref="IsResumePage"/>）整份交给服务器自己那条 Resume 接口 —— 那一排点进去要的
    /// 就是那一排的整个清单，两边同源才不会「一排 1 项、进去 9 项」（2026-09-22 用户报的正是这个）。别的页
    /// 走通用查询，排序、筛选、翻页、字母跳转照旧。
    /// </para>
    /// </summary>
    /// <returns>null ＝ 这一页没什么可问的（搜索页空着那个框，<see cref="BuildQuery"/> 也为它返回 null）。</returns>
    private async Task<ItemsResult?> ReadAsync(int start, CancellationToken token)
    {
        if (!_active || !SourcesAvailable) throw new OperationCanceledException();
        // 继续观看与 Jellyfin 的「接下来看」都不发通用查询：前者整份由 Resume 接口给，后者由 Shows/NextUp 给。
        if (!IsResumePage && !IsJellyfinNextUpPage && BuildQuery(start) is null) return null;
        return await ReadSourceAsync(_sources[0], start, token).ConfigureAwait(true);
    }

    private AggregateQueryCursor NewCursor() => new(_request?.IsSearch == true
        ? SearchChannels().Select(channel => channel.Key) : _sources.Select(source => source.Key));

    private void ResetCursor()
    {
        _cursor = UsesQueryCursor ? NewCursor() : null;
        _resumeRead.Clear();
    }

    private async Task<ItemsResult> ReadCursorAsync(AggregateQueryCursor cursor, CancellationToken token)
    {
        var page = await cursor.ReadAsync((key, offset, ct) => _request?.IsSearch == true
            ? ReadSearchChannelAsync(key, offset, ct)
            : ReadSourceAsync(_sources.First(source => source.Key == key), offset, ct), token,
            allowPartialFailure: Aggregated).ConfigureAwait(true);
        if (_active && !token.IsCancellationRequested && page.Failures.Count > 0)
        {
            Notify(null, "部分来源暂时无法读取，已显示其他来源；刷新可重试。", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            foreach (var (key, error) in page.Failures) Log.Warn(Category, $"聚合读取来源 {key} 失败", error);
        }
        return page.Result;
    }

    private async Task<ItemsResult> ReadSourceAsync(EmbySessionScope scope, int start, CancellationToken token)
    {
        scope.ThrowIfUnavailable();
        if (IsResumePage)
            return await scope
                .ExecuteAsync((client, ct) => client.QueryResumeAsync(start, LibraryBrowse.ChunkSize, ct), token)
                .ConfigureAwait(true);

        // Jellyfin 的「接下来看」页与网页端 list.html?type=nextup 同源：问 Shows/NextUp 本身，逐集列下一集。
        // 总数打开着回来，滚动加载与「共 N 项」都靠它；排序/筛选不参与这次请求（界面上也收着）。
        if (IsJellyfinNextUpPage)
            return await scope
                .ExecuteAsync((client, ct) => client.QueryNextUpAsync(start, LibraryBrowse.ChunkSize, ct), token)
                .ConfigureAwait(true);

        return await ReadSourceRangeAsync(scope, start, LibraryBrowse.ChunkSize, token).ConfigureAwait(true);
    }

    private async Task<ItemsResult> ReadSourceRangeAsync(EmbySessionScope scope, int start, int limit, CancellationToken token)
    {
        if (IsPlexSection) await EnsurePlexCatalogAsync(token).ConfigureAwait(true);
        if (IsServerPlaylistPage)
            return await scope.ExecuteAsync((client, ct) => client.GetPlaylistItemsAsync(_request!.ParentId!, start, limit, ct), token)
                .ConfigureAwait(true);
        if (_request is { IsSearch: true } search)
            return await scope.ExecuteAsync((client, ct) => client.SearchItemsAsync(search.SearchTerm, search.SearchCategory, start, limit, ct), token)
                .ConfigureAwait(true);
        if (BuildRangeQuery(start, limit) is not { } query) return new ItemsResult();

        if (IsSectionLibrary)
        {
            var request = _request!;
            var section = request.Section;
            var group = request.BrowseGroup;
            return await scope.ExecuteAsync((client, ct) => client.GetLibraryItemsAsync(
                request.CollectionType!, section, group, query, ct), token).ConfigureAwait(true);
        }
        return await scope
            .ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// The next page, if there is one and nothing else is already asking. Called by the page when the
    /// scroll comes within a viewport of the bottom.
    /// </summary>
    internal void LoadMore()
    {
        if (Busy || !HasMore) return;
        _ = LoadAsync(reset: false);
    }

    /// <summary>
    /// Loads pages until <paramref name="index"/> is materialised — the letter bar's request, whose
    /// target the grid may not have scrolled anywhere near yet. Stops at the end; a letter past the
    /// last row lands on the last row.
    /// </summary>
    internal async Task LoadUntilAsync(int index)
    {
        if (WindowEligible && (index < WindowStart || index >= WindowEnd))
        {
            await LoadWindowAtAsync(index).ConfigureAwait(true);
            return;
        }
        var queryToken = _queryToken;
        while (QueryCurrent(queryToken) && !Busy && HasMore && _firstPage && !_pageFailed && WindowEnd <= index)
        {
            var count = Cards.Count;
            await LoadAsync(reset: false).ConfigureAwait(true);
            if (Cards.Count <= count) break;
        }
    }

    /// <summary>
    /// The sort flyout's contents, rebuilt on every open rather than once. Which keys apply depends on
    /// what this grid lists and on a server version that may still have been in flight when the page
    /// opened, and the tick has to follow a sort restored from settings — all three are known at open
    /// time and none of them reliably before it.
    /// </summary>
    internal IReadOnlyList<SortEntry> SortEntries()
    {
        if (_request is null) return [];
        if (IsServerPlaylistPage) return [];

        if (IsPlexSection) return PlexSortEntries();

        if (IsFnNas)
            return [.. FnNasSortCatalog.Options.Select(option =>
                new SortEntry(option, option.Value == SortKey, SortDescending))];

        if (IsJellyfin)
            return [.. JellyfinLibrary.SortOptions(_request.CollectionType, Section)
                .Where(option => SupportsSort(option.Value))
                .Select(option => new SortEntry(option, option.Value == SortKey, SortDescending))];

        var preset = SortPreset;

        return
        [
            .. (UsesLibrarySortCatalog
                    ? LibrarySortCatalog.For(_request.CollectionType, SortSection, SourceServerVersion)
                    : EmbySortBy.For(preset, SourceServerVersion))
                .Where(option => SupportsSort(option.ValueOf(preset)))
                .Select(option => new SortEntry(option, option.ValueOf(preset) == SortKey, SortDescending))
        ];
    }

    /// <summary>
    /// The arrow on the ticked row: same field, other direction. Guarded rather than trusting the caller,
    /// because a menu rebuilt while the query was in flight can be pressed for a key that is no longer it.
    /// </summary>
    internal void FlipSort(EmbySortOption option)
    {
        if (!_active || !SourcesAvailable || _request is null || Aggregated) return;
        if ((IsJellyfin || IsPlex ? option.Value : option.ValueOf(SortPreset)) != SortKey) return;
        if (IsPlexSection && PlexType?.Sorts.Any(sort => sort.Key == SortKey && sort.DescKey.Length > 0) != true) return;

        SortDescending = !SortDescending;
    }

    /// <summary>A key was picked out of the flyout.</summary>
    internal void ChooseSort(EmbySortOption option)
    {
        if (!_active || !SourcesAvailable || _request is null || _actions is null || Aggregated) return;

        var key = IsJellyfin || IsPlex ? option.Value : option.ValueOf(SortPreset);
        if (!SupportsSort(key)) return;

        // Emby's own behaviour, and the only sensible one: a date key opens newest first and a name key
        // A to Z. Choosing 加入日期 and being shown the oldest thing in the library is never what was
        // meant, however the direction happened to be left by the previous key.
        if (SortFilterVisibility != Visibility.Visible) return;
        if (IsJellyfin)
        {
            if (!JellyfinLibrary.SortOptions(_request.CollectionType, Section).Any(entry => entry.Value == key)) return;
        }
        else if (IsPlexSection)
        {
            if (PlexType?.Sorts.Any(sort => sort.Key == key) != true) return;
        }
        else if (!IsFnNas && !option.AppliesTo(SortPreset, SourceServerVersion)) return;
        if (key == SortKey && option.DescendingByDefault == SortDescending) return;

        SortKey = key;
        // 换了排序，字母筛选就不再有落点（那一列只在名称序里）；留着它就成了取消不了的筛选。
        ClearAlphaPrefix();
        ShowSort(option.Label, option.DescendingByDefault);
        RememberSort();
        ResultsReset?.Invoke();
        Requery();

        Log.Debug(Category, $"排序方式：{option.Label}（{key}）{(SortDescending ? "降序" : "升序")}");
    }

    /// <summary>
    /// 设置面板改了东西。按新的一套重建卡片，而不是把旧卡片拉大 —— 为 170 像素解出来的图放到 300 像素上
    /// 就是一张糊图，而换了字段之后服务器还没把新字段送过来，只有重查一次才拿得到。
    /// </summary>
    /// <param name="next">面板上拼出来的那一套。</param>
    /// <param name="remember">探针走查时传 false：看过就走，不把库留在别的形状上。</param>
    /// <param name="requery">
    /// 探针走查传 false：那一趟只想知道每种形状把网格量成什么样，不要顺手把卡片清空重查 ——
    /// 自检随后要数这一页的卡片，重查还没回来时数到的是 0。
    /// </param>
    internal void ApplyDisplay(LibraryDisplay next, bool remember = true, bool requery = true)
    {
        var normalized = next.Normalized();
        if (SameDisplay(normalized, _display)) return;

        _display = normalized;
        if (remember) RememberDisplay();
        RaiseDisplay();
        if (requery) Requery();

        Log.Debug(Category, $"显示设置：{ViewLabel}，{LibraryDisplayCatalog.LabelOf(CardSize)}，"
            + $"字段 {Fields.Count} 项，分组 {(GroupIntoCollections ? "开" : "关")}");
    }

    private static bool SameDisplay(LibraryDisplay left, LibraryDisplay right) =>
        left.View == right.View
        && left.CardSize == right.CardSize
        && left.FnNasPosterView == right.FnNasPosterView
        && left.GroupIntoCollections == right.GroupIntoCollections
        && left.Fields.SequenceEqual(right.Fields);

    /// <summary>
    /// 播放全部: the grid's first playable row, with the whole grid as the playlist — Emby's own
    /// btnPlay. Falls back to the first page's rows when not everything has arrived; the player asks
    /// the server for what follows.
    /// </summary>
    internal async Task PlayAllAsync()
    {
        if (SelectingItems || _request is null || _actions is null || !HasPlayable) return;

        var (items, token) = await PlayableItemsAsync().ConfigureAwait(true);
        if (SelectingItems || items.Count == 0 || !IsCurrent(token)) return;

        Log.Info(Category, $"播放全部：{items.Count} 项，从「{items[0].Name}」开始");
        await _actions.PlayAsync(items[0], episodes: new UserPlaybackQueue(items)).ConfigureAwait(true);
    }

    /// <summary>
    /// 随机播放: the same list, shuffled — Emby's btnShuffle. Shuffled here rather than by asking the
    /// server to sort randomly, so 选集 shows the order the user is actually going to hear.
    /// </summary>
    internal async Task PlayRandomAsync()
    {
        if (SelectingItems || _request is null || _actions is null || !HasPlayable) return;

        var (items, token) = await PlayableItemsAsync().ConfigureAwait(true);
        if (SelectingItems || items.Count == 0 || !IsCurrent(token)) return;

        var random = Random.Shared;
        for (var index = items.Count - 1; index > 0; index--)
        {
            var swap = random.Next(index + 1);
            (items[index], items[swap]) = (items[swap], items[index]);
        }

        Log.Info(Category, $"随机播放：{items.Count} 项，从「{items[0].Name}」开始");
        await _actions.PlayAsync(items[0], episodes: new UserPlaybackQueue(items)).ConfigureAwait(true);
    }

    /// <summary>
    /// The playable rows this grid can hand the player right now. Loaded rows first; when the server
    /// has more than one page and the user has not scrolled, the rest are asked for in one go — 播放
    /// 全部 with only the first hundred is 播放前一百.
    /// </summary>
    private async Task<(List<EmbyItem> Items, CancellationToken Token)> PlayableItemsAsync()
    {
        var loaded = Cards.Select(card => card.Item).ToList();
        var hasMore = HasMore || HasPrevious;
        if (HasPrevious) loaded.Clear();
        var queryToken = _queryToken;
        var token = BeginLoad();
        try
        {
            if (Section == LibrarySection.Folders || IsFolderDrillDown)
            {
                var all = await PlayableList.CollectAsync([], true,
                    (start, ct) => ReadFolderPlayablePageAsync(start, ct),
                    () => IsCurrent(token), token).ConfigureAwait(true);
                return (all, token);
            }
            if (Aggregated)
            {
                var cursor = NewCursor();
                var all = await PlayableList.CollectAsync([], true,
                    async (_, ct) => await ReadCursorAsync(cursor, ct).ConfigureAwait(true),
                    () => IsCurrent(token), token).ConfigureAwait(true);
                return (all, token);
            }
            var items = await PlayableList.CollectAsync(
                loaded, hasMore,
                IsResumePage ? async (start, ct) => await ReadSourceAsync(_sources[0], start, ct).ConfigureAwait(true) : ReadAsync,
                () => IsCurrent(token) && QueryCurrent(queryToken), token,
                startIndex: IsResumePage ? _cursor?.ConsumedCount : HasPrevious ? 0 : null).ConfigureAwait(true);
            return (IsResumePage ? items.DistinctBy(item => item.IdentityKey).ToList() : items, token);
        }
        finally
        {
            EndLoad(token);
        }
    }

    /// <summary>
    /// 文件夹页的播放清单。这一页摆的是文件夹，可播的东西在它们下面；按网页端文件夹页的做法递归问服务器，
    /// 要电影、单集和未识别视频。排序沿用这一页的排序，翻页照 <see cref="PlayableList"/> 那一套。
    /// </summary>
    private async Task<ItemsResult?> ReadFolderPlayablePageAsync(int start, CancellationToken token)
    {
        if (_scope is not { IsAvailable: true } scope || _request?.ParentId is not { Length: > 0 } parent)
            return null;
        var query = new ItemQuery
        {
            ParentId = parent,
            Recursive = true,
            IncludeItemTypes = [EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.Video],
            SortBy = SortKey,
            Descending = SortDescending,
            StartIndex = start,
            Limit = Math.Max(50, LibraryBrowse.ChunkSize)
        };
        return await scope.ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token).ConfigureAwait(true);
    }

    /// <summary>
    /// 字母跳转：which row the letter bar should land on. The count of rows at or after the letter,
    /// in the grid's own sort, tells the index — asked of the server with <c>Limit 0</c> rather than
    /// walked locally, because not every row of the library is in memory. Null when the query cannot
    /// be answered.
    /// </summary>
    /// <returns>The index of the first row at or after the letter, and the letter to light up.</returns>
    internal async Task<(int Index, string Letter)?> JumpToAsync(string letter)
    {
        if (!_active || Aggregated || Busy || !_firstPage || _scope is not { IsAvailable: true } scope || BuildQuery(0) is not { } source)
            return null;
        if (IsPlex) return await JumpPlexAsync(letter).ConfigureAwait(true);
        var queryToken = _queryToken;
        var jumpToken = _jumps.Begin();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(queryToken, jumpToken);
        var token = stopping.Token;
        try
        {
            var total = await CountAsync(scope, source, null, token).ConfigureAwait(true);
            if (!QueryCurrent(queryToken) || token.IsCancellationRequested) return null;
            var before = letter == "#" ? total : await CountAsync(scope, source, letter, token).ConfigureAwait(true);
            if (!QueryCurrent(queryToken) || token.IsCancellationRequested) return null;
            var index = Math.Clamp((int)(total - before), 0, Math.Max(0, (int)total - 1));
            await LoadUntilAsync(index).ConfigureAwait(true);
            var local = LocalIndexOf(index);
            if (!QueryCurrent(queryToken) || token.IsCancellationRequested || local < 0 || local >= Cards.Count) return null;
            return (local, CurrentLetterOf(local));
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error)
        {
            if (QueryCurrent(queryToken)) Report(UiText.Translate("字母跳转失败"), error);
            return null;
        }
    }

    /// <summary>One count query with <c>Limit 0</c>, or null when it cannot be answered. With a
    /// letter, the count is of rows <b>at or after</b> that letter — <c>ItemQuery</c> sends it as
    /// <c>NameStartsWithOrGreater</c>, not a plain prefix count.</summary>
    /// <remarks>
    /// 索引页（类型、播出平台）要问的是 `/Genres` 与 `/Studios`，不是 `Users/{id}/Items` —— 那一页列出来的
    /// 是类型名与台名，拿剧集去数只会数出另一批东西，字母跳转会落在错的行上。请求仍借 <see cref="ItemQuery"/>
    /// 拼：这两个端点接的是同一套查询参数（ParentId / IncludeItemTypes / Recursive / SortBy /
    /// NameStartsWithOrGreater / StartIndex / Limit），差别只在端点和要不要 UserId，而那两件事
    /// <see cref="EmbyClient.GetLibraryItemsAsync"/> 已经知道怎么分（2026-10-18 对着本机 4.10.1.0 实测：
    /// 播出平台 133 项、`NameStartsWithOrGreater=B` 数回 124）。`Fields` 清空：这一趟只读总数。
    /// </remarks>
    private async Task<long> CountAsync(EmbySessionScope scope, ItemQuery source, string? letter, CancellationToken token)
    {
        var query = new ItemQuery
        {
            ParentId = source.ParentId,
            SearchTerm = source.SearchTerm,
            Recursive = source.Recursive,
            IncludeItemTypes = source.IncludeItemTypes,
            SortBy = source.SortBy,
            Descending = source.Descending,
            StartIndex = 0,
            Limit = 0,
            Fields = "",
            IsPlayed = source.IsPlayed,
            IsFavorite = source.IsFavorite,
            Genre = source.Genre,
            Studio = source.Studio,
            PersonId = source.PersonId,
            PersonTypes = source.PersonTypes,
            Filters = source.Filters,
            MediaTypes = source.MediaTypes,
            NameStartsWith = letter
        };

        scope.ThrowIfUnavailable();
        var result = IsBrowseIndex
            ? await scope.ExecuteAsync((client, ct) => client.GetLibraryItemsAsync(
                _request!.CollectionType!, Section, null, query, ct), token).ConfigureAwait(true)
            : await scope.ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token).ConfigureAwait(true);
        scope.ThrowIfUnavailable();

        return result.TotalRecordCount;
    }

    /// <summary>
    /// The letter a given row starts with — what the bar should light up after a jump or a scroll.
    /// SortName when the server sent one, else the name; uppercased, and # for anything that is not a
    /// letter, which is the bar's own first bucket.
    /// <para>
    /// 2026-12-10 起这一列在 Emby 上写的是服务器给的首字（阿、八、F…），所以「这一行属于哪一格」不再只
    /// 有字母与 # 两种答案：首字本身就是组名时点它。空的 <see cref="_alphaLetters"/> 仍是旧的 A–Z
    /// 口径 —— 非字母归 #，别把中文名点成一格不存在的按钮。
    /// </para>
    /// </summary>
    internal string CurrentLetterOf(int index)
    {
        if (index < 0 || index >= Cards.Count) return "#";

        var name = Cards[index].Item.SortName is { Length: > 0 } sort ? sort : Cards[index].Item.Name;
        var first = name.TrimStart().FirstOrDefault();
        if (first == default) return "#";

        var label = char.IsAsciiLetter(first) ? char.ToUpperInvariant(first).ToString() : first.ToString();
        if (_alphaLetters.Count == 0) return char.IsAsciiLetter(first) ? label : "#";
        return _alphaLetters.Contains(label, StringComparer.Ordinal) ? label : "#";
    }

    /// <summary>
    /// 需求 5：something was ticked in the panel, which edits <see cref="Filters"/> in place. Applied at
    /// once, with the panel still open: the grid is right behind it, and it is the answer to the tick.
    /// </summary>
    internal void ApplyFilters()
    {
        ShowFilterState();
        RememberFilters();
        ResultsReset?.Invoke();
        Requery();

        Log.Debug(Category, _filters.IsEmpty ? "清除筛选" : $"筛选：{_filters.Describe()}");
    }

    /// <summary>
    /// 飞牛筛选按钮：面板是页面里的一条（官网页端也是展开在工具栏下面），不是 Emby 那种盖住整页的浮层。
    /// 第一次打开才去问标签；标签失败不关面板，让人能看到失败原因并再点一次。
    /// </summary>
    internal async Task ToggleFnNasFilterAsync()
    {
        if (!IsFnNas || _request?.PersonId is not null) return;
        if (FnNasFilterOpen)
        {
            FnNasFilterOpen = false;
            return;
        }

        FnNasFilterOpen = true;
        OnPropertyChanged(nameof(FnNasFilterVisibility));
        if (FnNasFilterRows.Count > 0 || FnNasFilterLoading) return;
        await LoadFnNasFilterRowsAsync().ConfigureAwait(true);
    }

    internal void CloseFnNasFilter()
    {
        if (FnNasFilterOpen) FnNasFilterOpen = false;
    }

    private async Task LoadFnNasFilterRowsAsync()
    {
        if (!_active || Aggregated || _scope is not { IsAvailable: true } scope || _request is not { } request) return;
        _fnNasFilterLifetime ??= new CancellationTokenSource();
        if (_fnNasFilterLifetime.IsCancellationRequested) _fnNasFilterLifetime = new CancellationTokenSource();
        var token = _fnNasFilterLifetime.Token;
        FnNasFilterLoading = true;
        try
        {
            // 官网页端：库根问 ancestor_guid，文件夹页问 parent_guid；「其他」库附带
            // type=Directory,Video，其余页面不附带类型。
            var folder = IsFolderDrillDown;
            var defaultType = FnNasLibraryQuery.DefaultType(CollectionType, folder);
            var tagListType = FnNasLibraryQuery.TagListType(defaultType);
            var options = await scope.ExecuteAsync((client, ct) => client.GetFnNasFilterOptionsAsync(
                folder ? null : request.ParentId, folder ? request.ParentId : null,
                tagListType, request.IsFavorites, Momoka.FnNas.FnNasMediaAdapter.ContentLanguage, ct), token).ConfigureAwait(true);
            if (!FnNasFilterLoadCurrent(token, scope, request)) return;
            BuildFnNasFilterRows(options, defaultType);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!FnNasFilterLoadCurrent(token, scope, request)) return;
            Log.Warn(Category, "读取飞牛媒体库筛选项失败", error);
            Report(UiText.Translate("读取媒体库筛选项失败，请稍后重试"), error);
        }
        finally
        {
            // 旧来源的 finally 不能把另一个来源仍在读取的面板标为结束。
            if (_fnNasFilterLifetime?.Token == token) FnNasFilterLoading = false;
        }
    }

    private bool FnNasFilterLoadCurrent(CancellationToken token, EmbySessionScope scope, LibraryRequest request) =>
        _active && !token.IsCancellationRequested && _fnNasFilterLifetime?.Token == token
        && ReferenceEquals(_scope, scope) && ReferenceEquals(_request, request) && scope.IsAvailable;

    private void BuildFnNasFilterRows(FnNasFilterOptions options, string? defaultType)
    {
        FnNasFilterRows.Clear();

        // 行集合来自官网页端的筛选组件：库根按默认类型裁剪，文件夹页只剩四行。
        // 官方连没有可选项的行也照画（只有「全部」），这里不按空表跳过。
        foreach (var key in FnNasFilterCatalog.Rows(defaultType, IsFolderDrillDown))
            AddFnNasRow(key, FnNasFilterCatalog.RowLabel(key), FnNasOptions(key, options));

        ShowFilterState();
    }

    private static IEnumerable<FnNasTagOption> FnNasOptions(string key, FnNasFilterOptions options) => key switch
    {
        "type" => [new("Movie", "电影"), new("TV", "电视节目")],
        "genres" => options.Genres,
        "resolutions" => options.Resolutions,
        "color_range" => options.ColorRanges,
        "audio_type" => options.AudioTypes,
        "locate" => options.Locations,
        "decades" => options.Decades,
        "recognition_status" => options.RecognitionStatuses,
        "watched" => [new("1", "已观看"), new("0", "未观看")],
        _ => []
    };

    private void AddFnNasRow(string key, string label, IEnumerable<FnNasTagOption> options)
    {
        var row = new FnNasFilterRow(key, label, ApplyFnNasFilters);
        row.Add("", FnNasFilterLabels.All);
        foreach (var option in options) row.Add(option.Value, option.Label);
        row.Restore(FnNasValue(key));
        FnNasFilterRows.Add(row);
    }

    private string FnNasValue(string key) => key switch
    {
        "type" => _fnNasFilters.Type,
        "genres" => _fnNasFilters.Genres.FirstOrDefault() ?? "",
        "resolutions" => _fnNasFilters.Resolutions.FirstOrDefault() ?? "",
        "color_range" => _fnNasFilters.ColorRanges.FirstOrDefault() ?? "",
        "audio_type" => _fnNasFilters.AudioTypes.FirstOrDefault() ?? "",
        "locate" => _fnNasFilters.Locations.FirstOrDefault() ?? "",
        "decades" => _fnNasFilters.Decades.FirstOrDefault() ?? "",
        "recognition_status" => _fnNasFilters.RecognitionStatuses.FirstOrDefault() ?? "",
        "watched" => _fnNasFilters.Watched,
        _ => ""
    };

    private void ApplyFnNasFilters()
    {
        _fnNasFilters.Clear();
        foreach (var row in FnNasFilterRows)
        {
            var value = row.SelectedValue;
            if (value.Length == 0) continue;
            switch (row.Key)
            {
                case "type": _fnNasFilters.Type = value; break;
                case "genres": _fnNasFilters.Genres.Add(value); break;
                case "resolutions": _fnNasFilters.Resolutions.Add(value); break;
                case "color_range": _fnNasFilters.ColorRanges.Add(value); break;
                case "audio_type": _fnNasFilters.AudioTypes.Add(value); break;
                case "locate": _fnNasFilters.Locations.Add(value); break;
                case "decades": _fnNasFilters.Decades.Add(value); break;
                case "recognition_status": _fnNasFilters.RecognitionStatuses.Add(value); break;
                case "watched": _fnNasFilters.Watched = value; break;
            }
        }

        ShowFilterState();
        ResultsReset?.Invoke();
        Requery();
        Log.Debug(Category, _fnNasFilters.IsBlank
            ? "清除飞牛筛选"
            : "飞牛筛选：" + string.Join("、", FnNasFilterRows
                .Where(row => row.SelectedValue.Length > 0)
                .Select(row => $"{row.Label}：{row.SelectedLabel}")));
    }

    private void ResetFnNasFilters()
    {
        _fnNasFilterLifetime?.Cancel();
        _fnNasFilterLifetime?.Dispose();
        _fnNasFilterLifetime = null;
        FnNasFilterLoading = false;
        _fnNasFilters.Clear();
        FnNasFilterRows.Clear();
        FnNasFilterOpen = false;
        ShowFilterState();
    }

    /// <summary>
    /// 飞牛工具栏的布局。目录只切海报墙/列表，Other 库另外提供列表；电影/电视仍只选横竖海报。
    /// 保留最后的海报形状和首选列表，不把页面暂时不适用时的回退写进偏好。
    /// </summary>
    internal void ChooseFnNasView(LibraryView view)
    {
        if (!CanChooseFnNasLayout || !FnNasViews().Contains(view)) return;
        ApplyDisplay(FnNasLibraryDisplay.Choose(_display, view, CollectionType, IsFolderDrillDown));
    }

    internal IReadOnlyList<LibraryView> FnNasViews() => CanChooseFnNasLayout
        ? FnNasLibraryDisplay.Views(CollectionType, IsFolderDrillDown) : [];

    internal string FnNasViewLabel(LibraryView view) => view switch
    {
        LibraryView.List => UiText.Translate("列表"),
        LibraryView.Thumb => UiText.Translate("横幅海报"),
        _ => IsFolderDrillDown ? UiText.Translate("海报墙") : UiText.Translate("竖幅海报")
    };

    internal void SetFnNasLayout(bool wide) => ChooseFnNasView(wide ? LibraryView.Thumb : LibraryView.Poster);

    /// <summary>The layout choices Jellyfin Web offers on this tab, in the web client's menu order.</summary>
    internal IReadOnlyList<LibraryView> JellyfinViews() =>
        IsJellyfin ? JellyfinLibrary.Views(CollectionType, Section) : [];

    /// <summary>The label the list page's 图片类型 menu puts on a view; the movie tabs keep their own names.</summary>
    internal string JellyfinViewLabel(LibraryView view) => IsJellyfinListPage
        ? JellyfinLibrary.ViewLabel(view) : LibraryDisplayCatalog.LabelOf(view);

    /// <summary>list.js's 显示标题 checkbox. It drives the card's title and year together, as the web
    /// client's <c>showTitle</c> does for a poster card.</summary>
    internal bool JellyfinListShowsTitles => _display.Fields.Contains(LibraryField.Title);

    internal void SetJellyfinListShowTitles(bool show)
    {
        if (!IsJellyfinListPage) return;
        var display = _display.Clone();
        var fields = display.Fields.Where(field => field is not (LibraryField.Title or LibraryField.ProductionYear)).ToList();
        if (show)
        {
            fields.Add(LibraryField.Title);
            fields.Add(LibraryField.ProductionYear);
        }
        display.Fields = fields;
        ApplyDisplay(display);
    }

    /// <summary>Jellyfin's 布局 menu picked a shape. Same display pipeline as every other view change.</summary>
    internal void ChooseJellyfinView(LibraryView view)
    {
        if (!IsJellyfin || !JellyfinViews().Contains(view) || View == view) return;
        var display = _display.Clone();
        display.View = view;
        ApplyDisplay(display);
    }

    /// <summary>
    /// Where a card goes when it is invoked: wherever the shell says. <see cref="ShellPage.OpenItem"/>
    /// is the one place the 「detail page or another grid」 choice is made, so a poster in a library, one
    /// on the home page and 打开 in the context menu all agree about the same item.
    /// <para>
    /// This grid used to make that choice again for itself, and made it differently: a series, a season
    /// and a box set all went straight to a child grid. Opening 「99.9 刑事专业律师」 from its own library
    /// therefore landed on a bare grid of two season folders — no 简介, no 演职人员, no 单集列表 — while
    /// the very same poster clicked on the home page opened the series page. A movie went to the player
    /// for the same reason, which is the other half of 点卡片进详情页、点正中央的播放键才播放: the play key
    /// is what plays, and a card without one (a series, a season, a folder, a person) had nothing to lose
    /// by opening instead. A box set and a plain folder still answer with another grid — that is
    /// <see cref="DetailRequest.Supports"/>'s answer, not this page's.
    /// </para>
    /// </summary>
    internal void Open(CardItem card)
    {
        if (_actions is null || !_active || !card.IsCurrent) return;

        if (IsBrowseIndex)
        {
            _request!.BrowseGroup = card.Item.Name;
            RefreshBrowseChrome();
            _ = ReloadAsync();
            return;
        }
        RememberSearch(card.Item);
        _actions.OpenItem(card.Item);
    }

    /// <summary>
    /// Tooling: invokes the first row that drills down, exactly as a click on it would, and answers which
    /// row that was. Null when this grid holds nothing with a detail page — a library of box sets or of
    /// playlists answers a grid for every row it holds, so this is deliberately not
    /// <see cref="FirstItem"/>, which would leave the caller waiting for a page nobody opened.
    /// <para>
    /// Through <see cref="Open"/> rather than by asking the shell for a detail page directly, because that
    /// substitution is what let the routing above stay wrong: a check that opens the page itself proves
    /// the page works and says nothing about whether clicking a card ever reaches it.
    /// </para>
    /// </summary>
    internal EmbyItem? OpenFirstDetail()
    {
        if (Cards.FirstOrDefault(card => DetailRequest.Supports(card.Item)) is not { } card) return null;

        Open(card);
        return card.Item;
    }

    /// <summary>
    /// Every episode on this page, or null when its rows are not episodes — a mixed grid's neighbours
    /// are not each other's episodes, and offering them as 选集 would be wrong rather than merely
    /// unhelpful. What makes 「选集」 and 上一集/下一集 work off this grid instead of asking the server for a
    /// list it has already sent.
    /// </summary>
    internal IReadOnlyList<EmbyItem>? Episodes()
    {
        // 推荐页没有 Cards（三排各自装着卡），选集要从三排里凑：这一页上的单集本来就散在「继续观看」和
        // 「最近发布的剧集」两排里，右键一张卡时拿到的应该是它自己那一排那一批，不是空。
        var source = IsRecommendedPage
            ? RecommendedShelves.SelectMany(shelf => shelf.Cards)
            : Cards;
        var rows = source.ToList();
        var episodes = rows
            .Select(card => card.Item)
            .Where(item => item.Type == EmbyItemType.Episode)
            .ToList();

        return episodes.Count == rows.Count && episodes.Count > 0 ? episodes : null;
    }

    /// <summary>
    /// Which genres, tags or years the rows this grid is listing actually have.
    /// <para>
    /// The scope is this page's own query, which <see cref="EmbyClient.GetFilterValuesAsync"/> strips
    /// down to where to look: a list narrowed by the selection made from it empties itself as it is used.
    /// </para>
    /// </summary>
    internal async Task<IReadOnlyList<string>> FetchFilterValuesAsync(string key, CancellationToken cancellationToken)
    {
        if (_request is null || Aggregated || _scope is not { IsAvailable: true } source) return [];

        if (BuildQuery(0) is not { } scope) return [];

        return await source
            .ExecuteAsync((client, token) => client.GetFilterValuesAsync(key, scope, token), cancellationToken)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// A sort or filter change: the count the server reported is about a query that no longer exists,
    /// so the pager must not go on believing it.
    /// </summary>
    private void Requery()
    {
        _total = NotLoaded;
        _ = LoadAsync(reset: true);
    }

    partial void OnSortDescendingChanged(bool value)
    {
        if (_syncingDirection) return;
        // 降序时这一列不显示（见 AlphaVisibility），筛还留着就取消不了。
        if (value) ClearAlphaPrefix();
        if (IsPlexSection && value && PlexType?.Sorts.Any(sort => sort.Key == SortKey && sort.DescKey.Length > 0) != true)
        {
            ShowSort(SortLabel, false);
            return;
        }

        RememberSort();
        ResultsReset?.Invoke();
        Requery();
    }

    /// <summary>Puts the button in step with a newly chosen key, without that counting as a second change.</summary>
    private void ShowSort(string label, bool descending)
    {
        SortLabel = label;

        _syncingDirection = true;
        try { SortDescending = descending; }
        finally { _syncingDirection = false; }
    }

    /// <summary>
    /// The live settings object, read through the service every time rather than copied into a field: it is
    /// one instance for the process and the settings page edits it in place, so a copy taken at
    /// <see cref="Attach"/> would go stale the next time the settings window touched anything.
    /// </summary>
    private AppSettings Settings => _settings!.Settings;

    /// <summary>
    /// The sort this grid should open on: what it was last left in, or the key that suits what it lists.
    /// A season opened in alphabetical order is the one ordering that is always wrong, which is why the
    /// default is per preset rather than a single global one.
    /// </summary>
    private void RestoreSort()
    {
        var request = _request!;
        if (IsPlexSection)
        {
            SortKey = EmbySortBy.Name;
            ShowSort("标题", false);
            RestorePlexSort();
            return;
        }
        if (IsServerPlaylistPage)
        {
            SortKey = "ListItemOrder";
            ShowSort("列表顺序", false);
            return;
        }
        if (IsFnNas)
        {
            var fnNasFallback = FnNasSortCatalog.Default;
            SortKey = fnNasFallback.Value;
            var fnNasLabel = fnNasFallback.Label;
            var fnNasDescending = fnNasFallback.DescendingByDefault;

            if (MemoryKey() is { } fnNasMemoryKey
                && Settings.Ui.Sort.TryGetValue(fnNasMemoryKey, out var fnNasSaved)
                && FnNasSortCatalog.Find(fnNasSaved.By) is { } savedOption)
            {
                SortKey = savedOption.Value;
                fnNasLabel = savedOption.Label;
                fnNasDescending = fnNasSaved.Descending;
            }

            ShowSort(fnNasLabel, fnNasDescending);
            return;
        }

        if (IsJellyfin)
        {
            var jellyfinOptions = JellyfinLibrary.SortOptions(request.CollectionType, Section)
                .Where(option => SupportsSort(option.Value)).ToList();
            var jellyfinFallback = JellyfinLibrary.DefaultSort(request.CollectionType, Section);
            if (!jellyfinOptions.Contains(jellyfinFallback)) jellyfinFallback = jellyfinOptions.FirstOrDefault() ?? jellyfinFallback;

            SortKey = jellyfinFallback.Value;
            var jellyfinLabel = jellyfinFallback.Label;
            var jellyfinDescending = jellyfinFallback.DescendingByDefault;

            if (MemoryKey() is { } jellyfinMemoryKey
                && Settings.Ui.Sort.TryGetValue(jellyfinMemoryKey, out var jellyfinSaved)
                && jellyfinOptions.FirstOrDefault(option => option.Value == jellyfinSaved.By) is { } jellyfinSavedOption)
            {
                SortKey = jellyfinSavedOption.Value;
                jellyfinLabel = jellyfinSavedOption.Label;
                jellyfinDescending = jellyfinSaved.Descending;
            }

            ShowSort(jellyfinLabel, jellyfinDescending);
            return;
        }

        var preset = SortPreset;
        var fallback = UsesLibrarySortCatalog
            ? LibrarySortCatalog.Default(request.CollectionType, SortSection)
            : EmbySortBy.Default(preset);
        var options = UsesLibrarySortCatalog
            ? LibrarySortCatalog.For(request.CollectionType, SortSection, SourceServerVersion)
            : EmbySortBy.For(preset, SourceServerVersion);

        if (!SupportsSort(fallback.ValueOf(preset))) fallback = EmbySortBy.Default(preset);
        SortKey = fallback.ValueOf(preset);
        var label = fallback.Label;
        var descending = fallback.DescendingByDefault;

        if (MemoryKey() is { } memoryKey
            && Settings.Ui.Sort.TryGetValue(memoryKey, out var saved)
            && options.FirstOrDefault(option => option.ValueOf(preset) == saved.By) is { } option
            && option.AppliesTo(preset, SourceServerVersion)
            && SupportsSort(saved.By))
        {
            SortKey = saved.By;
            label = option.Label;
            descending = saved.Descending;
        }

        ShowSort(label, descending);
    }

    private bool SupportsSort(string value) => _scope?.Connection.IsFnNas == true
        ? Momoka.FnNas.FnNasMediaAdapter.SupportsSort(value)
        : _scope?.Connection.IsPlex == true
            ? IsPlexSection ? PlexType?.Sorts.Any(sort => sort.Key == value) == true : Momoka.Plex.PlexMediaAdapter.SupportsSort(value)
            : _scope?.Connection.IsJellyfin != true || JellyfinQuery.SupportsSort(value);

    private void RememberSort()
    {
        if (MemoryKey() is not { } memoryKey) return;

        var ui = Settings.Ui;
        ui.Sort[memoryKey] = new LibrarySort { By = SortKey, Descending = SortDescending };

        // Not saved here: the settings file is written on exit, and a sort change is not worth a disk
        // write on every click.
    }

    /// <summary>
    /// 这一面墙打开时用哪一套显示设置，与排序同一套记忆：一个库一份，电影库和电视剧库各是各的。
    /// </summary>
    /// <remarks>
    /// 主页某一排点进来的两页（继续观看、接下来看）不问记忆，直接开在缩略图视图 —— 2026-09-14
    /// 「图片要用背景图」：这两页装的是看了一半的条目，卡片该是 16:9 的剧照（<c>CardItem</c> 宽卡先要 Thumb、
    /// 再要 Backdrop），和主页那两排长得一样，而不是一面 2:3 的海报墙。这两页没有 <see cref="MemoryKey"/>
    /// （不是哪个库的根），视图选择记不住也不该记：每次进来都先给背景图，页内想换海报再换。
    /// <para>
    /// 旧文件里只有 <c>UiSettings.Views</c>（一个库一个形状）。读到它就搬进新的那一份，从此
    /// 视图、图像大小、分组、字段一起记 —— 不迁移的话，升级后每个库都会退回默认。
    /// </para>
    /// </remarks>
    private void RestoreDisplay()
    {
        if (_request?.Row is not null)
        {
            _display = new LibraryDisplay { View = LibraryView.Thumb };
            RaiseDisplay();
            return;
        }

        var saved = MemoryKey() is { } memoryKey ? SavedDisplay(memoryKey) : null;
        if (saved is not null)
        {
            _display = saved.Normalized();
        }
        else
        {
            _display = LibraryDisplayCatalog.DefaultFor(Section, IndexKind);
        }

        // Jellyfin's tabs have their own layout menus; an Emby-only shape (表格, 光盘封面, 徽标) restored
        // from a shared library entry becomes a poster rather than a view the Jellyfin 布局 menu cannot
        // offer or change back from.
        if (IsJellyfin) _display = JellyfinLibrary.Fit(_display, CollectionType, Section);

        RaiseDisplay();
    }

    /// <summary>
    /// 这个库记着的那一份，或者 null。旧字段（<see cref="UiSettings.Views"/>）只在没有新记录时读一次，
    /// 读到就顺手写进新记录，下一次起就走新字段。
    /// </summary>
    private LibraryDisplay? SavedDisplay(string memoryKey)
    {
        if (Settings.Ui.Display.TryGetValue(memoryKey, out var saved)) return saved;
        if (!Settings.Ui.Views.TryGetValue(memoryKey, out var legacy)) return null;

        var migrated = new LibraryDisplay { View = legacy };
        Settings.Ui.Display[memoryKey] = migrated;
        return migrated;
    }

    private void RememberDisplay()
    {
        if (MemoryKey() is not { } memoryKey) return;

        Settings.Ui.Display[memoryKey] = _display.Clone();
    }

    /// <summary>把依赖这套设置的读数一起喊一遍（行高、格宽、视图名、取图顺序）。</summary>
    private void RaiseDisplay()
    {
        var target = MinimumCardWidth;
        if (target != _gridTarget)
        {
            _gridTarget = target;
            _gridFit = LibraryCardMetrics.FitWall(_gridWidth, target);
        }
        if (IsFnNas)
        {
            var changedView = _fnNasCardView is { } previous && previous != View;
            _fnNasCardView = View;
            if (changedView && _images is not null)
                for (var index = 0; index < Cards.Count; index++)
                {
                    var previousCard = Cards[index];
                    var replacement = NewCard(previousCard.Item);
                    previousCard.AbandonPoster();
                    Cards[index] = replacement;
                }
        }
        // 这一页真正生效的字段：换页（文件夹 ↔ 节目 ↔ 集 ↔ 索引页）也要重算，所以放在这里而不是只算一次。
        _fields = LibraryDisplayCatalog.Applied(_display.Fields, Section, View, IndexKind, CollectionType);
        // 卡片宽度就是这一面墙此刻按哪一档画的 —— 自检与探针读的是它，它得跟着图像大小走。
        CardWidth = CardBuildWidth;
        OnPropertyChanged(nameof(View));
        OnPropertyChanged(nameof(CardSize));
        OnPropertyChanged(nameof(GroupIntoCollections));
        OnPropertyChanged(nameof(Fields));
        OnPropertyChanged(nameof(ViewGlyph));
        OnPropertyChanged(nameof(ViewLabel));
        OnPropertyChanged(nameof(FnNasLayoutWide));
        OnPropertyChanged(nameof(RowHeight));
        OnPropertyChanged(nameof(CellWidth));
        OnPropertyChanged(nameof(CardMinWidth));
        OnPropertyChanged(nameof(GridColumns));
        OnPropertyChanged(nameof(CardBuildWidth));
        OnPropertyChanged(nameof(CardImageTypes));
        UpdateSearchGroupMetrics();
    }

    /// <summary>
    /// 需求 5：the filters this grid should open on, restored on the same terms as the sort. A clone,
    /// because the panel edits this object in place and settings must not change under the file writer
    /// until <see cref="RememberFilters"/> says so.
    /// </summary>
    private void RestoreFilters()
    {
        if (IsPlex)
        {
            _filters = new();
            ShowPlexFilterState();
            return;
        }
        _filters = SupportsBrowseConditions && MemoryKey() is { } memoryKey
            && Settings.Ui.Filters.TryGetValue(memoryKey, out var saved)
                ? saved.Clone()
                : new ItemFilters();

        // A library that switched product (or a settings file written while it was Emby) may carry ids
        // Jellyfin's panel cannot show. They would not be counted or drawn, but they would still be sent;
        // pruning keeps the visible selection and the query saying the same thing.
        if (IsJellyfin) _filters = JellyfinLibrary.Prune(_filters);

        ShowFilterState();
    }

    private void RememberFilters()
    {
        if (MemoryKey() is not { } memoryKey) return;

        var ui = Settings.Ui;

        // IsBlank, not IsEmpty: a selection this build cannot read is still the user's, and dropping it
        // the moment they touch the panel would lose it for the build that can.
        if (_filters.IsBlank) ui.Filters.Remove(memoryKey);
        else ui.Filters[memoryKey] = _filters.Clone();
    }

    private void ShowFilterState()
    {
        if (IsPlex) { ShowPlexFilterState(); return; }
        if (IsFnNas)
        {
            ShowFnNasFilterState();
            return;
        }

        FilterCount = _filters.Count;
        var fields = IsJellyfin ? JellyfinLibrary.FilterFields(FilterCollectionType, Section) : EmbyFilterBy.Fields;
        FilterTooltip = FilterCount == 0 ? UiText.Translate("筛选") : _filters.Describe(fields);

        // 工具栏底下那一行：一条筛选一格，点一下去掉那一条。整行重建而不是逐格对账 —— 一次改动最多动一格，
        // 而这一行最长也就十几格，重建一遍比「哪一格该留」这道题便宜得多，也不会算错。
        FilterChips.Clear();
        foreach (var chip in EmbyFilterBy.Chips(_filters, fields))
            FilterChips.Add(new FilterChipRow(chip, DropFilter));

        OnPropertyChanged(nameof(FilterChipsVisibility));
    }

    private void ShowFnNasFilterState()
    {
        var active = FnNasFilterRows.Where(row => row.SelectedValue.Length > 0).ToList();
        FilterCount = active.Count;
        FilterTooltip = FilterCount == 0 ? UiText.Translate("筛选") : string.Join("；", active.Select(row => $"{row.Label}：{row.SelectedLabel}"));

        // 飞牛的筛选面板自己就是「哪几条在生效」：选中的值在面板里保持高亮，收起来的时候按钮上还有数字。
        // 不再往工具栏下面铺一行可点的标签 —— 用户 2026-10-19 令「点击选项后不要在界面添加标签」。
        // 标签条本身留给 Emby，那里筛选面板整块盖住页面，收起后确实只剩那一条能说明筛了什么。
        FilterChips.Clear();
        OnPropertyChanged(nameof(FilterChipsVisibility));
        OnPropertyChanged(nameof(FilterButtonWidth));
    }

    /// <summary>
    /// 点掉一格筛选条。走的是面板打勾去勾的同一条路（<see cref="ApplyFilters"/>）：写进设置、重查、
    /// 那颗按钮上的数跟着变。
    /// </summary>
    private void DropFilter(FilterChip chip)
    {
        chip.Remove(_filters);
        ApplyFilters();
    }

    /// <summary>整行清空 —— 那一行末尾那颗键。</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        if (IsPlex) { _ = ClearPlexFiltersAsync(); return; }
        if (IsFnNas)
        {
            if (FnNasFilterRows.Count == 0) return;
            foreach (var row in FnNasFilterRows) row.Reset();
            ApplyFnNasFilters();
            return;
        }

        if (_filters.IsBlank) return;

        _filters.Toggles.Clear();
        foreach (var list in EmbyFilterBy.Lists) _filters.Values(list.Key).Clear();

        ApplyFilters();
    }

    /// <summary>
    /// Where this grid's sort and filters are remembered, or null for a grid whose state is not worth
    /// keeping. Only library roots qualify: a folder or a season would add an entry to settings.json
    /// every time one was opened.
    /// </summary>
    private string? MemoryKey() =>
        _request is { ParentId: { Length: > 0 } id } && (CollectionType is not null || IsFnNas && IsFolderDrillDown)
            && _scope is { IsAvailable: true } scope
            ? BrowsingPreferences.LibraryKey(scope.Connection, id)
                + (Section == LibrarySection.Items ? "" : "/section/" + Section) : null;

    private string Describe() =>
        _total <= 0 ? (Cards.Count == 0 ? UiText.Translate("没有内容") : UiText.Format("共 {0} 项", Cards.Count))
        : Cards.Count >= _total ? UiText.Format("共 {0} 项", _total)
        : UiText.Format("已加载 {0} / {1} 项", Cards.Count, _total);

    /// <summary>
    /// The query this grid is showing, or null when there is nothing to ask: the search page before a
    /// term is typed. Null rather than a query with an empty term, because Emby answers 「no term, no
    /// parent」 with its library root — a wrong answer that looks like a right one.
    /// </summary>
    private ItemQuery? BuildQuery(int start)
    {
        return BuildRangeQuery(start, LibraryBrowse.ChunkSize);
    }

    private ItemQuery? BuildRangeQuery(int start, int limit)
    {
        var query = BuildQueryCore(start, limit);

        // Jellyfin 的字母精准筛选（alphaPicker 的 NameStartsWith／NameLessThan）：只加在 Jellyfin 库页与
        // list 页那一份查询上，分页与计数都带着它，所以「点 B 只剩 B 开头的」在第二页之后也成立。
        // `#` 那一格照网页端写 NameLessThan='A'（movies.js / list.js 的 if (newValue === '#') 分支）。
        if (query is not null && JellyfinAlpha is { Length: > 0 } prefix)
        {
            if (prefix == "#") query.NameBefore = "A";
            else query.NamePrefix = prefix;
        }

        if (query is not null) query.FnNasFilters = IsFnNas ? _fnNasFilters.Clone() : null;
        if (query is not null && IsPlexSection && (PlexCatalog?.Types.Count > 0 || _plexFilters.HasConditions))
        {
            query.PlexFilters = _plexFilters.Clone();
            query.PlexSortKey = PlexType?.Sorts.Any(sort => sort.Key == SortKey) == true ? SortKey : null;
        }
        return query;
    }

    private ItemQuery? BuildQueryCore(int start, int limit)
    {
        var request = _request!;

        if (request.IsSearch)
        {
            return LibrarySearch.Query(request.SearchTerm, request.SearchCategory, start, limit);
        }

        if (request.IsFavorites)
            return ItemQuery.Favorites(start, limit, SortKey, SortDescending, _filters.Clone());

        // 主页某一排点进来的那一页（2026-09-14「新增点击图中红框的标题可以进入对应的页面」）。和演职人员、
        // 类型那两支并排：它同样不是文件夹、没有父级，落到下面那一支就成了「服务器的媒体库列表」。
        // 排在它们之前是因为这一页的身份最强 —— Row 一填上，别的字段本就该都是空的。
        if (request.Row is { } row)
        {
            return row switch
            {
                // 继续观看这一页没有通用查询可发：它整份由服务器那条 Resume 接口给（见 IsResumePage 与
                // ReadAsync），这里返回 null 是「这一页不发通用查询」，不是「这一页没得问」—— LoadAsync 先问
                // ReadAsync，这一支走不到。
                //
                // 2026-09-22 之前这里发的是 ItemQuery.Resume（Filters=IsResumable）。那一条只问「有没有播放
                // 进度」，不问「标没标已看」「有没有被移出继续观看」：同一天服务器上它给 9 条、Resume 接口给
                // 1 条，于是主页那排 1 项、点进去 9 项。这个差别在通用查询里补不出来 ——
                // Filters=IsResumable,IsUnplayed 只收到 4 条，而「被移出」没有对应的筛选词，把
                // NotHiddenFromResume 塞进去会被服务器静默丢掉（实测）。那个工厂因此一并删了：留着它只会让
                // 下一个人再走一遍这条错路。
                HomeLayout.HomeRowTarget.Resume => null,

                // 接下来看：Emby 的 NextUp 是「这部剧的下一集还没看」，落到通用查询上是「一集都还没看过的
                // 剧集」。所以走自己的工厂（2026-09-14 从 Resume 拆出来的另一半），多给一个把单集排除掉的
                // 类型名单 —— 一集继承整部剧的已看状态，单集留在里面，一部看了一半的剧也会满足「没看完」，
                // 两页就长成同一页了。这一页的判据不跟继续观看那一页走：两页问的是两个问题。
                //
                // Jellyfin 不在这里：它的「接下来看」页照网页端问 Shows/NextUp 本身（见 IsJellyfinNextUpPage
                // 与 ReadSourceAsync），没有通用查询可发 —— 这一支返回 null 是「这一页不走通用查询」，
                // 不是「这一页没得问」。
                HomeLayout.HomeRowTarget.NextUp when IsJellyfinNextUpPage => null,
                HomeLayout.HomeRowTarget.NextUp =>
                    ItemQuery.NextUp(start, limit, SortKey, SortDescending, _filters,
                        [EmbyItemType.Series, EmbyItemType.Movie, EmbyItemType.Video]),

                _ => null
            };
        }

        if (request.PlexRelation is { } relation)
            return new ItemQuery
            {
                ParentId = relation.SectionId,
                PlexRelation = relation,
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };

        // 演职人员：a person's credits. Ahead of the folder query on purpose — a person has no children,
        // so the query below would answer with the server's library list instead of an empty grid, which
        // is a far more confusing wrong answer.
        if (request.PersonId is { Length: > 0 } personId)
        {
            return new ItemQuery
            {
                PersonId = personId,
                PersonTypes = request.PersonType is { Length: > 0 } personType ? [personType] : [],
                Recursive = true,
                IncludeItemTypes = ItemQuery.SweptTypes,
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };
        }

        // 按类型浏览：一个类型横跨所有媒体库，所以没有 ParentId，全库递归加一个 Genres。排在文件夹那一支
        // 前面，理由和演职人员那一支一样 —— 它也没有父级，落到下面就成了「服务器的媒体库列表」。
        // 类型不进 Filters 而是走请求自己那一格：它是「这一页是什么」，不是「在这一页里再筛一下」，所以工具栏
        // 底下那一行筛选条点不掉它 —— 点掉了这一页就没有身份了。
        if (request.Genre is { Length: > 0 } genre)
        {
            return new ItemQuery
            {
                Genre = genre,
                Recursive = true,

                // 不含单集：一集继承整部剧的类型，带上它就是同一部剧在这一格里出现二十遍。音乐同理不在内
                // （同搜索那一支）。
                IncludeItemTypes = [EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Video],
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };
        }

        // Jellyfin's list page asks for the item's children, not the whole library: list.js's getItems
        // sends ParentId + SortBy and leaves Recursive/IncludeItemTypes unset whenever the request has a
        // parent item. That is what turns a mixed-content root into its 44 folder rows.
        if (IsJellyfinListPage)
            return new ItemQuery
            {
                ParentId = request.ParentId,
                Recursive = false,
                IncludeItemTypes = [],
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };

        if (IsSectionLibrary)
            return LibraryBrowse.Query(request.CollectionType!, request.ParentId!, request.Section,
                start, IsUpcomingPage ? LibraryUpcoming.PageSize : limit, SortKey, SortDescending, _filters, request.BrowseGroup, _display);

        // 飞牛库根（电影、节目、混合）都照官网页端问电影、节目、文件夹、视频 —— 飞牛的库分类不描述
        // 内容，按分类收窄会漏项；Emby 的 mixed 预设不含文件夹。
        var types = IsFnNas
            ? FnNasLibraryQuery.Types(request.CollectionType)
            : ItemQuery.FlattenedTypes(request.CollectionType);

        return new ItemQuery
        {
            ParentId = request.ParentId,
            // Recursive only at a library root. Below one, the folder tree is what the user is walking:
            // flattening a series would put every episode of every season on one page.
            Recursive = types.Count > 0,
            IncludeItemTypes = types,
            // 飞牛文件夹下钻页发 parent_guid 取直接子项；库根仍发 ancestor_guid。
            FnNasDirectChildren = IsFolderDrillDown,
            SortBy = SortKey,
            Descending = SortDescending,
            StartIndex = start,
            Limit = limit,
            // Sent unconditionally: an empty selection contributes no parameters, so there is nothing to
            // branch on and no way for the query and the panel to disagree.
            Filters = _filters.Clone()
        };
    }

    private static string Glyph(int codepoint) => char.ConvertFromUtf32(codepoint);
}
