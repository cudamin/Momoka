using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 网格与视图：卡片尺寸、视图形状、排序/字母条/筛选栏的呈现。

public sealed partial class LibraryViewModel : PageViewModel
{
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
    [NotifyPropertyChangedFor(nameof(SortGlyph), nameof(SortTooltip))]
    public partial bool SortDescending { get; set; }

    public string SortGlyph => Glyph(SortDescending ? DescendingIcon : AscendingIcon);

    public string SortTooltip => SortDescending ? UiText.Translate("降序，点击改为升序") : UiText.Translate("升序，点击改为降序");

    /// <summary>非飞牛排序键里的方向图标；飞牛拆成独立方向按钮后，主键只留字段名和下拉箭头。</summary>
    public Visibility SortArrowVisibility => Show(!UsesNativeLayout);
    public Visibility SortChevronVisibility => Show(UsesNativeLayout);
    public Visibility FnNasSortDirectionVisibility => Show(UsesNativeLayout && SortFilterVisibility == Visibility.Visible);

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
    public LibraryView View => UsesNativeLayout && _request?.Row is null && _request?.IsSearch != true && _request?.PersonId is null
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
    [NotifyPropertyChangedFor(nameof(FilterBadgeVisibility), nameof(FilterButtonWidth), nameof(FnNasFilterClearVisibility))]
    public partial int FilterCount { get; set; }

    public Visibility FilterBadgeVisibility => Show(FilterCount > 0);
    public double FilterButtonWidth => UsesNativeLayout || UsesListLayoutPage ? FilterCount > 0 ? 84 : 70 : FilterCount > 0 ? 52 : 32;

    /// <summary>飞牛那一套筛选的选择；Emby 的 <see cref="_filters"/> 对它无效。</summary>
    private readonly Momoka.Media.FnNasFilterSelection _fnNasFilters = new();
    private CancellationTokenSource? _fnNasFilterLifetime;

    /// <summary>飞牛筛选面板在屏上、正在读标签、以及它自己那几行。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FnNasFilterVisibility), nameof(FnNasFilterClearVisibility))]
    public partial bool FnNasFilterOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FnNasFilterLoadingVisibility))]
    public partial bool FnNasFilterLoading { get; set; }

    public ObservableCollection<FnNasFilterRow> FnNasFilterRows { get; } = [];

    public Visibility FnNasFilterVisibility => Show(UsesNativeLayout && _request?.PersonId is null && FnNasFilterOpen);
    public Visibility FnNasFilterTextVisibility => Show(UsesNativeLayout && _request?.PersonId is null);
    public Visibility FnNasFilterLoadingVisibility => Show(FnNasFilterLoading);
    /// <summary>「清除筛选」只在有选中条件时出现，避免空面板底部留一颗点了没反应的键。</summary>
    public Visibility FnNasFilterClearVisibility => Show(FnNasFilterVisibility == Visibility.Visible && FilterCount > 0);

    internal ServerCapabilitiesProfile ProfileOf(EmbySessionScope? scope) => _capabilities?.ProfileFor(scope) ?? ServerCapabilitiesProfile.For(scope?.Connection);
    internal ServerCapabilitiesProfile Caps => ProfileOf(_scope);
    internal bool UsesNativeLayout => Caps.UsesNativeLayout;
    internal bool UsesListLayout => Caps.UsesListLayout;
    internal bool UsesSectionCatalog => Caps.UsesSectionCatalog;

    /// <summary>
    /// 工具栏底下那一行筛选条，一条筛选一格。用户 2026-12-24 令 Emby／Jellyfin 媒体库详情页不再显示，
    /// 现仅 Plex 分区目录按能力位保留（<see cref="ServerCapabilitiesProfile.ShowsActiveFilterChips"/>）。
    /// </summary>
    public ObservableCollection<FilterChipRow> FilterChips { get; } = [];

    public Visibility FilterChipsVisibility => Show(
        Caps.ShowsActiveFilterChips && FilterChips.Count > 0 && FilterVisibility == Visibility.Visible);

    /// <summary>
    /// Whether the letter bar belongs on this grid — Emby's own rule: name-ordered, and enough rows
    /// that jumping is worth the trip. Recomputed on every page arrival, because the count is what
    /// the second half of the rule reads.
    /// <para>
    /// **索引页也算在内**（2026-10-18 用户令）：类型与播出平台本来就是按名字排的清单，本机 133 个台正是
    /// 最该有字母条的那一页；从前 `!IsBrowseIndex` 把这两页一起挡掉了，理由是「索引页没有排序」，
    /// 而实际上 `LibraryBrowse.Query` 给它们的排序恒为名称升序，判据的第二半（名称序）自己就成立。
    /// 跳转的计数走 `/Genres` 与 `/Studios`（见 <see cref="EmbyClient.GetAlphaCountAsync"/>），与这一页翻页的是同一个端点。
    /// </para>
    /// </summary>
    public Visibility AlphaVisibility => Show(
        !Aggregated && !IsUpcomingPage && !IsFavoritesPage && Section != LibrarySection.Recommended
        && Section != LibrarySection.Collections && !IsJellyfinNextUpPage && !IsServerPlaylistPage
        && (UsesSectionCatalog ? PlexHasAlphabet : SupportsBrowseConditions) && _request?.IsSearch != true && IsNameSortInForce
        && Caps.HasAlphabetPicker(CollectionType, Section)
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
        AnnounceLayout(nameof(AlphaPrefix), nameof(AlphaVisibility));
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
        AnnounceLayout(nameof(AlphaPrefix), nameof(AlphaVisibility));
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
    private bool CanFilterByAlpha => _active && Caps.FiltersAlphaByPrefix && (IsSectionLibrary || UsesListLayoutPage)
        && !IsBrowseIndex && AlphaVisibility == Visibility.Visible;

    /// <summary>Jellyfin 库页这一趟要带上的精准筛选；其它页面与平台为 <c>null</c>（不发这两个参数）。</summary>
    private string? JellyfinAlpha => CanFilterByAlpha && AlphaPrefix is { Length: > 0 } prefix ? prefix : null;

    /// <summary>
    /// Jellyfin's name sort carries a year tie-breaker (<c>SortName,ProductionYear</c>) and the mixed
    /// library's default starts with <c>IsFolder</c>; both are still name orderings for the letter bar.
    /// </summary>
    private bool IsNameSortInForce => UsesSectionCatalog ? PlexHasAlphabet : Caps.IsNameSort(SortKey);

    /// <summary>For the self-check: the letter bar's first half, in the active server's own sort language.</summary>
    internal bool NameSortInForce => IsNameSortInForce;

    /// <summary>
    /// 这台服务器认不认 Emby 那套浏览条件 —— 字母跳转、筛选面板、按库记住筛选。飞牛与 Plex 各有自己的
    /// 查询语言，装不出同一套条件，所以这三样在它们名下一起收起来（排序仍按各自支持的那几档单独裁剪，
    /// 见 <see cref="SupportsSort"/>）。
    /// </summary>
    private bool SupportsBrowseConditions => Caps.SupportsBrowseConditions;

    /// <summary>飞牛有自己的一套标签筛选；Emby 那套条件与 Plex 仍按原样收起。</summary>
    private bool SupportsFilterPanel => UsesSectionCatalog ? PlexHasFilters : UsesNativeLayout || SupportsBrowseConditions;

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
        AnnounceLayout(nameof(WindowStart), nameof(WindowEnd), nameof(HasPrevious), nameof(TotalLabel));
        // 两颗播放键在不在，看的是这一页有没有可播的行（见 DirectPlayVisibility）。
        AnnouncePlayActions();
        AnnounceLayout(nameof(AlphaVisibility), nameof(ExtendedSearchCategoriesVisibility));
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
        if (_request is null || !Caps.UsesServerAlphaPrefixes || IsBrowseIndex)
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

    private void RaiseMoviePilotSubscriptionState() =>
        AnnounceLayout(nameof(SubscriptionMatchesVisibility), nameof(SubscriptionMatchesNote), nameof(EmptyVisibility));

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
        UsesListLayout ? JellyfinLibrary.FilterFields(FilterCollectionType, Section) : null;

    internal string? CollectionType => _request?.CollectionType;

    /// <summary>
    /// A library root with the web client's own tab strip. Jellyfin's mixed-content library is not one:
    /// its CollectionType is null in the API (the "mixed" value only exists in the creation options),
    /// and Jellyfin Web routes that root to <c>list.html</c> — one tabless list, see
    /// <see cref="UsesListLayoutPage"/>. Neither is any 飞牛 library: its official page has no tabs, and
    /// its category does not describe the contents (a Movie-category library can be full of shows).
    /// </summary>
    internal bool IsSectionLibrary => !UsesNativeLayout && _request is { ParentId.Length: > 0, IsSearch: false }
        && (_request.CollectionType is "movies" or "tvshows"
            // 飞牛任何分类的库都不摆 Emby 那套分区签：官网页端就是一个 list 页。
            || (!UsesListLayout && _request.CollectionType is "mixed"));

    /// <summary>
    /// 从侧栏、主页媒体库卡片或「最近添加」牌子打开的媒体库详情页（含它的所有分区）。这一档的库名交给
    /// 外壳标题栏显示，页内不再重复大标题和右侧空位；搜索、全局收藏、主页某排、类型／人物／Plex 关系和
    /// 文件夹／季集下钻都不算。
    /// </summary>
    internal bool IsLibraryDetailPage => _request is
    {
        IsSearch: false, ParentId.Length: > 0, ParentType: null,
        Row: null, Genre: null, PersonId: null, PlexRelation: null
    };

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
    internal bool UsesListLayoutPage => UsesListLayout && !Aggregated && _request is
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
        ? Caps.BrowseSections(_request!.CollectionType, _request.Subviews) : [];
    /// <summary>飞牛媒体库不摆分区签：官网页端也没有这一条，分区表因此只剩「内容」一项，收藏仍在别处可达。</summary>
    public Visibility SectionVisibility => Show(!UsesNativeLayout && IsSectionLibrary && BrowseSections.Count > 1);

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
    public Visibility SettingsVisibility => Show((IsSectionLibrary || IsFolderDrillDown) && HasToolbar && !UsesNativeLayout && !UsesListLayout);
    public Visibility LayoutVisibility => Show(CanChooseFnNasLayout);

    private bool CanChooseFnNasLayout => _active && UsesNativeLayout && _scope?.IsAvailable == true && HasToolbar
        && !IsResumePage && !Aggregated && !IsBrowseIndex && _request is { IsSearch: false, PersonId: null, Genre: null, IsFavorites: false }
        && (CollectionType is not null || IsFolderDrillDown);

    /// <summary>
    /// Jellyfin Web's own 视图 button. It replaces Emby's gear on a Jellyfin library: the gear's grouping
    /// and field switches are Emby settings, while Jellyfin's tabs offer the six layout shapes (three on
    /// the episodes tab). Trailers and the index pages have no layout button in the web client.
    /// </summary>
    public Visibility JellyfinLayoutVisibility => Show(UsesListLayout && IsSectionLibrary && HasToolbar
        && !IsResumePage && !Aggregated && !IsBrowseIndex && _request?.IsSearch != true
        && JellyfinLibrary.HasLayout(CollectionType, Section));

    /// <summary>
    /// The list page's last toolbar button: <c>btnViewSettings</c>, the vertical ⋮ (title 更多) that opens
    /// <c>viewSettings.template.html</c>. The movie/series pages keep their 布局 button instead; this one
    /// belongs to <see cref="UsesListLayoutPage"/> only.
    /// </summary>
    public Visibility JellyfinMoreVisibility => Show(UsesListLayoutPage && HasToolbar
        && !IsResumePage && !Aggregated && !IsBrowseIndex && _request?.IsSearch != true);

    public bool FnNasLayoutWide => UsesNativeLayout && View == LibraryView.Thumb;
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

    private void AnnouncePlayActions()
    {
        AnnounceLayout(nameof(DirectPlayVisibility), nameof(PlayRandomVisibility));
        PlayAllCommand.NotifyCanExecuteChanged();
        PlayRandomCommand.NotifyCanExecuteChanged();
    }

    private bool _selectingItems;
    internal bool SelectingItems
    {
        get => _selectingItems;
        set
        {
            if (_selectingItems == value) return;
            _selectingItems = value;
            AnnouncePlayActions();
        }
    }

    /// <summary>
    /// 随机播放那颗键。Jellyfin 的 list.js 在 nextup 页显式不收它（<c>params.type !== 'nextup'</c>），
    /// 其余页面和「播放」同一判据。
    /// </summary>
    public Visibility PlayRandomVisibility => Show(!SelectingItems && CanDirectPlay && !IsJellyfinNextUpPage);

    private bool CanDirectPlay =>
        // 飞牛官网页端没有这两颗键；2026-11-01 用户令「飞牛媒体库上方只留筛选／排序／布局」。
        !UsesNativeLayout
        // list.js hides 播放/随机播放 on a CollectionFolder unless that collection is Home Videos:
        // `!(itemType === 'CollectionFolder' && item.CollectionType !== Homevideos)`. The mixed root is
        // a CollectionFolder, so the web page shows neither button; a folder drill-down (itemType
        // Folder) shows both and plays its contents recursively.
        && !(UsesListLayoutPage && _request?.ParentType is null)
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
        : UsesListLayoutPage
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
    public string ToolbarSortLabel => UsesListLayoutPage ? UiText.Format("排序方式：{0}", SortLabel) : SortLabel;

    /// <summary>飞牛与 Jellyfin list 页的排序／筛选都是纯文字按钮，没有前导图标。</summary>
    public Visibility SortIconVisibility => Show(!UsesListLayoutPage && !UsesNativeLayout);
    public Visibility FilterIconVisibility => Show(!UsesNativeLayout);

    /// <summary>飞牛媒体库上方只留筛选、排序、布局三件，总数不着地。</summary>
    public Visibility ItemCountVisibility => Show(!UsesNativeLayout);

    /// <summary>The list page's filter button is a text button so it reads 筛选 like list.html.</summary>
    public Visibility FilterTextVisibility => Show(UsesNativeLayout || UsesListLayoutPage);

    internal async Task ChooseSectionAsync(LibrarySection section)
    {
        if (!IsSectionLibrary || !BrowseSections.Any(entry => entry.Section == section)) return;
        if (_request!.Section == section && _request.BrowseGroup is null) return;
        _request.Section = section;
        _request.BrowseGroup = null;
        _request.BrowseGroupId = null;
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
}
