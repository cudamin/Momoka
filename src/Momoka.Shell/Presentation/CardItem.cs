using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;

namespace Momoka.Shell.Presentation;

/// <summary>
/// One poster card's worth of state: what to draw, and the artwork once it has arrived.
/// <para>
/// Public because <c>x:Bind</c> in a DataTemplate compiles against the type by name. A class rather
/// than a record: the poster arrives after construction, so the type has to raise change
/// notifications, and value equality on something holding a decoded bitmap is not a useful idea.
/// </para>
/// <para>
/// The artwork is loaded from here rather than from the control, and released again from here, because
/// the control is recycled and the item is not. That split is also what makes the release honest: a
/// discarded container drops its reference to the card, but the card is still in the page's list, so
/// nulling <see cref="Poster"/> is the only thing that actually frees the decoded surface.
/// </para>
/// </summary>
public sealed partial class CardItem : INotifyPropertyChanged
{
    private const string Category = "卡片";

    /// <summary>仅由当前合集页准备，不能作为媒体本身的持久属性。</summary>
    internal CollectionMembership? CollectionMembership { get; set; }

    // Only live card groups are retained. Captured scopes share the online identity owner, while
    // another account or a later login cannot inherit its state or in-flight command order.
    private static readonly ConditionalWeakTable<object, UserStateGroups> StateGroups = new();

    /// <summary>
    /// 封面文字对齐是全应用一档（设置 → 界面 → 「封面文字对齐」）：改了以后屏上的卡片各自换排法，不等下一次
    /// 重建。弱引用只为这一声广播服务 —— 卡片本来就跟着页面生灭，订阅、退订都不该成为页面寿命的另一本账。
    /// </summary>
    private static readonly List<WeakReference<CardItem>> CaptionCards = [];
    private UserStateGroup _userState;

    static CardItem()
    {
        CardCaption.Changed += RefreshCaptionLayouts;
    }

    /// <summary>
    /// Segoe Fluent codepoints, spelled as numbers rather than as characters. The characters are in the
    /// Unicode private-use area: pasted into source they are invisible in a diff, and any tool that
    /// re-encodes the file can silently replace them with a replacement character.
    /// </summary>
    private const int MovieGlyph = 0xE8B2;
    private const int SeriesGlyph = 0xE7F4;
    private const int FolderGlyph = 0xE8B7;
    private const int PersonGlyph = 0xE77B;
    /// <summary>音符：与曲目行、音乐播放栏没有封面时的占位同一颗。</summary>
    private const int MusicGlyph = 0xE8D6;

    private readonly EmbyItem _item;

    /// <summary>由继续观看货架或列表授予。普通卡、详情与搜索不会因为复用同一条目而继承移出入口。</summary>
    public bool AllowResumeRemoval { get; init; }
    private readonly EmbyImageStore _images;
    private readonly Action? _navigate;
    private readonly Func<CancellationToken, Task<byte[]>>? _fetchPoster;
    /// <summary>
    /// 当前绘制宽度，也是下一次解码和取图的目标宽度。拖窗口先更新几何，停下后再补图；
    /// 已显示图片由 <see cref="_posterWidth"/> 单独记录，补图期间继续显示，不闪回占位。
    /// </summary>
    private int _width;

    /// <summary>True for a 16:9 card. Kept, not just consumed, because it also decides the height.</summary>
    private bool _wide;

    /// <summary>
    /// 这一张卡自己的高宽比（高 ÷ 宽），null 就是按 <see cref="_wide"/> 走那两档（16:9 或 2:3）。
    /// <para>
    /// 索引页的「类型」是方卡（1:1，服务器拼的四格封面就是方图），而那两档里没有 1 这个值：喂 1 进
    /// <see cref="CardSize.HeightFor"/> 只会拿到 2:3 的 304，屏上是一张图上下各留一大条空白。所以宽高比由
    /// 造卡片的人给（见 <c>LibraryViewModel.NewCard</c> 与 <see cref="LibraryIndexCards.Aspect"/>）。
    /// </para>
    /// </summary>
    private readonly double? _aspect;

    /// <summary>
    /// 这一张卡画不画角标 —— 已看、收藏和未看集数。**不再有开关**：2026-10-16 按用户的话删掉了设置里那
    /// 一行（「删掉这个开关，改为默认开启」），角标从此一直画；说 false 的只剩几处「这一排本来就没有状态
    /// 可言」的地方（演职人员、主页的媒体库那一排、主页音乐库那一排、搜索建议那张小卡），见各自的调用点。
    /// <para>
    /// 它管不着悬浮层里那两颗按钮：按钮是那些状态**改**得动的地方，而一排没有状态可言的卡上那两颗按钮
    /// 由 <see cref="UserStateVisibility"/> 按条目类型收起来，跟这里是不是画角标是两件事。
    /// </para>
    /// </summary>
    private readonly bool _indicators;

    /// <summary>What to write on the second line instead of the item's own; null to use the item's.</summary>
    private string? _subtitle;
    private string? _title;

    /// <summary>
    /// What to write on a 列表 row's information line instead of <see cref="RowInfo"/>'s own reading
    /// (「2016/4/17  ·  46 分钟」). Null to use the item's; the detail page's 集列表 passes the web
    /// client's premiere-and-length line here, while the library's list view keeps the default.
    /// </summary>
    private readonly string? _rowInfo;

    private readonly ArtworkRef? _artwork;

    /// <summary>第三行：勾了宣传语或概要才有，null 就是这一行整行收起。</summary>
    private readonly string? _note;

    /// <summary>
    /// Jellyfin's PosterCard / ThumbCard layouts: the artwork and both text lines sit on a card surface
    /// rather than directly on the page. Only those two views pass true.
    /// </summary>
    private readonly bool _cardLayout;

    /// <summary>详情页集列表（及人物页「集」）固定靠左，不跟全局「封面文字对齐」换边。</summary>
    private readonly bool _captionLeft;

    /// <summary>搜索结果的单集卡画另一档框线，与影片、节目分开（见 <see cref="EpisodeFrame"/>）。</summary>
    private readonly bool _episodeFrame;

    /// <summary>这一张卡在季集信息下面再写一行账号用户名（多账号主页的继续观看）。</summary>
    private readonly bool _sourceLine;

    /// <summary>Whether artwork exists to ask for, or null when the item has none worth asking for.</summary>
    private IReadOnlyList<string> _imageTypes;
    private static readonly string[] PosterTypes = [EmbyImageStore.Primary, EmbyImageStore.Thumb];
    private static readonly string[] StillTypes = [EmbyImageStore.Thumb, EmbyImageStore.Backdrop, EmbyImageStore.Primary];

    /// <summary>
    /// 这一张卡先要剧集那一层的缩略图（见 <see cref="ItemArtwork.InheritedThumb"/>）。主页「继续观看」那一排
    /// 打开它：单集自己只有剧照，而那一排要的是这个剧的缩略图。
    /// </summary>
    private readonly bool _preferShowThumb;

    private ArtworkRef? _loadedArtwork;

    /// <summary>
    /// 飞牛的「横幅海报」：16:9 框里让竖版海报居中，用同一张图铺满作底，再压上评分与清晰度。
    /// 只影响这一种版式，Emby 的缩略图视图仍是原来的满幅剧照。
    /// </summary>
    private readonly bool _fnNasWide;

    private CancellationTokenSource? _loading;
    private Task? _presentation;

    /// <summary>服务器明说没有这张图（404，或这个条目压根没有这一种图）。终局答案，不再问。</summary>
    private bool _missing;

    /// <summary>
    /// 上一次「没取到」（超时、连不上、5xx，重试也没救回来）落在几点，<see cref="DateTime.MinValue"/> 是从没
    /// 失败过。跟 <see cref="_missing"/> 分开记，因为两者的下一步不一样：「没有」再问一万次还是 404；「没取到」
    /// 隔一阵就值得再问（见 <see cref="ImageCachePolicy.WorthRetrying"/>）—— 从前两者混在一个 <c>_missing</c>
    /// 里，一次网络打嗝就把封面永久钉成了灰格子。
    /// </summary>
    private DateTime _failedAt;

    private BitmapImage? _poster;
    private int _posterWidth;

    /// <summary>
    /// 飞牛卡的封面拼图：文件夹的 <c>poster_list</c> 最多四张（官方按 1／2／3／4 格排版），
    /// 媒体库的 <c>posters</c> 最多三张（官方库卡并排三份）。
    /// </summary>
    private readonly BitmapImage?[] _collageTiles = new BitmapImage?[4];
    private readonly int[] _collageWidths = new int[4];

    /// <summary>服务器明说没有的那几格；与单张海报的 <see cref="_missing"/> 同理，不再反复问。</summary>
    private readonly HashSet<int> _missingCollageTiles = [];

    /// <summary>这一种封面墙要几张：文件夹看 <see cref="FolderTileCount"/>，库卡看 <see cref="LibraryTileCount"/>。</summary>
    private int CollageTileCount => FolderCollage ? FolderTileCount : LibraryTileCount;

    /// <summary>
    /// 封面拼图：与单张海报共用同一套缓存、取消、回收和失败冷却。
    /// 图还没到时先留透明格，字形占位仍透出来。
    /// </summary>
    private async Task EnsureCollageAsync(Task? presentation)
    {
        if (Scope is not { IsAvailable: true } scope || _loading is not null) return;
        if (Enumerable.Range(0, CollageTileCount).All(index => _collageTiles[index] is not null && _collageWidths[index] == _width)) return;
        if (_missingCollageTiles.Count >= CollageTileCount) return;
        if (_failedAt != default && !ImageCachePolicy.WorthRetrying(_failedAt, DateTime.UtcNow)) return;

        var cts = new CancellationTokenSource();
        _loading = cts;
        try
        {
            var width = _width;
            for (var index = 0; index < CollageTileCount; index++)
            {
                if (!ReferenceEquals(_loading, cts) || cts.IsCancellationRequested || !scope.IsAvailable || width != _width) return;
                if ((_collageTiles[index] is not null && _collageWidths[index] == width) || _missingCollageTiles.Contains(index)) continue;
                var path = _item.PosterPaths[index];
                var key = PosterCache.Key(scope.Connection, _item.Id, EmbyImageStore.Primary, path, width);
                if (PosterCache.TryGet(key, out var kept))
                {
                    if (_wanted) SetCollageTile(index, kept);
                    continue;
                }

                presentation ??= BrowsePresentation.WaitForImagesAsync();
                _presentation = presentation;
                if (!await WaitForPresentationAsync(cts, scope, presentation).ConfigureAwait(true)) return;
                var bitmap = await _images.GetDecodedAsync(scope, _item.Id, EmbyImageStore.Primary, path,
                        EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), cts.Token)
                    .ConfigureAwait(true);
                if (!ReferenceEquals(_loading, cts) || cts.IsCancellationRequested || !scope.IsAvailable || width != _width) return;
                if (bitmap is null)
                {
                    _missingCollageTiles.Add(index);
                    continue;
                }
                PosterCache.Remember(key, bitmap);
                if (_wanted) SetCollageTile(index, bitmap);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (cts.IsCancellationRequested || !scope.IsAvailable) return;
            _failedAt = DateTime.UtcNow;
            Log.Debug(Category, $"加载封面拼图失败（{_item.Name}）：{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(_loading, cts)) _loading = null;
            cts.Dispose();
        }
    }

    private async Task<bool> WaitForPresentationAsync(CancellationTokenSource loading, EmbySessionScope scope, Task presentation)
    {
        using var demand = CancellationTokenSource.CreateLinkedTokenSource(loading.Token, scope.Lifetime);
        await presentation.WaitAsync(demand.Token).ConfigureAwait(true);
        return ReferenceEquals(_loading, loading) && !loading.IsCancellationRequested && scope.IsAvailable;
    }

    /// <summary>
    /// 两种封面墙（文件夹的四格、库卡的三格）共用同一批图，所以每一格两个属性名都要通知 ——
    /// 只喊 Folder 那一边，库卡收到图也不会重画。
    /// </summary>
    private void SetCollageTile(int index, BitmapImage bitmap)
    {
        _collageWidths[index] = _width;
        if (ReferenceEquals(_collageTiles[index], bitmap)) return;
        _collageTiles[index] = bitmap;
        RaiseCollageTile(index);
    }

    private void ClearCollageTiles()
    {
        for (var index = 0; index < _collageTiles.Length; index++)
        {
            _collageWidths[index] = 0;
            if (_collageTiles[index] is null) continue;
            _collageTiles[index] = null;
            RaiseCollageTile(index);
        }
    }

    private void RaiseCollageTile(int index)
    {
        if (index == 0) Raise(nameof(RowPoster));
        Raise(index switch
        {
            0 => nameof(FolderTile0),
            1 => nameof(FolderTile1),
            2 => nameof(FolderTile2),
            _ => nameof(FolderTile3)
        });
        if (index > 2) return;
        if (IsHomeLibrary)
        {
            Raise(nameof(LibraryCoverTile));
            Raise(nameof(NeedsLibraryIllustration));
        }
        Raise(index switch
        {
            0 => nameof(LibraryTile0),
            1 => nameof(LibraryTile1),
            _ => nameof(LibraryTile2)
        });
    }

    /// <summary>
    /// 屏上此刻要不要这张图。<see cref="EnsurePosterAsync"/> 把它抬起来、<see cref="ReleasePoster"/> 按下去，而
    /// 在路上那一趟回来时照它决定「塞回这张卡」还是「只留进 <see cref="PosterCache"/>」。
    /// <para>
    /// 存在的理由是回收：容器搬家那一下先卸下、后进树，而卸下不再取消请求（见 <see cref="ReleasePoster"/> 上那段
    /// 2026-09-05 的账），所以「这一趟还有没有人等着」得有个地方记着。
    /// </para>
    /// </summary>
    private bool _wanted;
    /// <summary>
    /// 当前换宽是否需要补图。与 _wanted 分开：容器暂时离树时可以继续等旧请求，
    /// 但不该因窗口换宽另开请求；显式 EnsurePosterAsync（Loaded / 换卡）才重新开启。
    /// </summary>
    private bool _resizeWanted;
    private bool _deferImageRefresh;

    /// <summary>
    /// 当前负责这张卡的容器（可暂时离树）。**弱引用**：卡片活在页面的清单里（<c>CardShelf.Cards</c>），
    /// 攥着一个已经回收掉的容器不放，一页卡片就会拖着几十个容器一起活着。
    /// <para>
    /// 存在的理由是回收的那一下会认错人：同一张卡会短暂地挂在两个容器上 —— 回收池里那个还攥着它，另一个容器已经
    /// 接手了 —— 而旧容器换手时也要喊一声「我放手了」。照单全收的话，屏上那张卡的图会被这一声清掉，之后再没有人
    /// 补回来：2026-09-13 那三张「标题正常、封面永远灰着」的卡就是这么来的。
    /// </para>
    /// </summary>
    private WeakReference<object>? _holder;
    // 换模板时旧容器的 Loaded 可能最后才到。只有实际重叠的卡才分配额外的弱引用列表。
    private List<WeakReference<object>>? _otherHolders;

    /// <param name="width">
    /// The card's initial width in device-independent pixels. Drawing and the next image request
    /// share this target; resizing can keep the previous decoded image until its replacement arrives.
    /// </param>
    /// <param name="wide">
    /// True for a 16:9 card (继续观看, 接下来看, 媒体库), which prefers the episode still over the poster.
    /// </param>
    /// <param name="subtitle">
    /// Overrides the second line. Two rows use it, both for the same reason — the item's own
    /// <c>CardSubtitle</c> would repeat the row's own name: 演职人员 (a person's subtitle is the word
    /// 演职人员, while the useful line is their role) and 主页 的 媒体库 那一排 (a library's subtitle is the
    /// word 媒体库, and there is nothing else to say, so that row passes an empty string).
    /// </param>
    /// <param name="indicators">False to draw no corner badges; see <see cref="_indicators"/>.</param>
    /// <param name="current">
    /// True for the one row that is the page you are already on; see <see cref="IsCurrentEpisode"/>.
    /// </param>
    /// <param name="imageTypes">
    /// 这一面墙要的那几种图，按先后排。媒体库七种视图各要各的（横幅图要 Banner、光盘封面要 Disc、
    /// 徽标要背景图），取不到就往后退一格；null 或空数组表示按卡片的宽窄自己挑。
    /// </param>
    /// <param name="tableFields">
    /// 表格视图的列。非空时卡片同时算出每一格的文字与宽度（<see cref="Cells"/>），行模板只负责摆出来。
    /// </param>
    /// <param name="sourceLine">
    /// True to draw the server name on a third line below the item's own subtitle. Only the home page's
    /// continue-watching row asks for it, and only while more than one account is online.
    /// </param>
    /// <param name="rowInfo">
    /// Overrides the information line of a 列表 row (see <see cref="RowInfo"/>); null to read the item's.
    /// A card ignores it — its second line is <paramref name="subtitle"/>.
    /// </param>
    /// <param name="captionLeft">
    /// True to keep this card's caption left even while 设置 → 界面 →「封面文字对齐」is 居中. The detail page's
    /// 集列表 and the person page's 集 shelf pass it: those two are read as lists, not cover grids, so the
    /// global cover-card preference must not center them (2026-11-28 用户令「集列表要始终向左对齐，不管是不是居中」).
    /// </param>
    public CardItem(
        EmbyItem item,
        EmbyImageStore images,
        int width,
        bool wide = false,
        string? subtitle = null,
        bool indicators = true,
        bool current = false,
        IReadOnlyList<string>? imageTypes = null,
        IReadOnlyList<LibraryField>? tableFields = null,
        string? note = null,
        string? title = null,
        ArtworkRef? artwork = null,
        bool upcoming = false,
        bool containArtwork = false,
        bool folderFrame = false,
        double? aspect = null,
        bool sourceLine = false,
        bool fnNasWide = false,
        bool cardLayout = false,
        bool episodeFrame = false,
        Action? navigate = null,
        Func<CancellationToken, Task<byte[]>>? fetchPoster = null,
        bool preferShowThumb = false,
        string? rowInfo = null,
        bool captionLeft = false)
    {
        _item = item;
        _images = images;
        _navigate = navigate;
        _fetchPoster = fetchPoster;
        Scope = navigate is null ? images.CaptureScope(item) : null;
        if (item.Source is null) Scope?.Bind(item);
        _userState = Scope is { } scope
            ? StateGroups.GetValue(scope.UserStateOwner, static _ => new UserStateGroups()).Join(this)
            : new UserStateGroup(this);
        _width = width;
        _wide = wide;
        _subtitle = subtitle;
        _title = title;
        _rowInfo = rowInfo;
        _artwork = artwork;
        IsUpcoming = upcoming;
        FolderFrame = folderFrame;
        _aspect = aspect;
        _fnNasWide = fnNasWide || MusicLibraryWideCover(item);
        _cardLayout = cardLayout;
        _captionLeft = captionLeft;
        _episodeFrame = episodeFrame && item.Type == EmbyItemType.Episode;
        PosterStretch = PosterStretchFor(item, aspect, wide, containArtwork, _fnNasWide);
        _note = note;
        _indicators = indicators;
        _sourceLine = sourceLine;
        _preferShowThumb = preferShowThumb;
        IsCurrentEpisode = current;

        _imageTypes = imageTypes is { Count: > 0 } wanted
            ? wanted.ToArray()
            : wide ? StillTypes : PosterTypes;

        Cells = tableFields is null
            ? []
            : [.. tableFields.Select(field => new CardCell(
                LibraryCardText.Cell(item, field), LibraryTableColumns.WidthOf(field)))];

        lock (CaptionCards) CaptionCards.Add(new WeakReference<CardItem>(this));
    }

    /// <summary>表格视图这一行的每一格；别的视图是空数组。</summary>
    public IReadOnlyList<CardCell> Cells { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The item behind the card. Whoever opens it needs the real thing, not a projection.</summary>
    public EmbyItem Item => _item;

    public Visibility PersonNavigationVisibility => Show(!_item.IsDisplayOnly);
    public Visibility PersonDisplayVisibility => Show(_item.IsDisplayOnly);

    internal EmbySessionScope? Scope { get; }

    internal bool IsCurrent => Scope?.IsAvailable == true;
    internal bool IsNavigation => _navigate is not null;
    internal bool IsSubscriptionLibrary => IsNavigation && _item.Type == EmbyItemType.CollectionFolder
        && HomeLayout.IsMoviePilot(_item.Id);
    internal void OpenNavigation() => _navigate?.Invoke();
    private bool _menuAvailable = true;
    public Visibility MoreVisibility => Show(_menuAvailable && !IsSelecting && !IsNavigation && !_item.IsDisplayOnly);

    internal void SetMenuAvailability(bool available)
    {
        if (_menuAvailable == available) return;
        _menuAvailable = available;
        Raise(nameof(MoreVisibility));
    }

    private bool _isSelecting;

    /// <summary>库页选择期间，卡片只供勾选；离开选择模式恢复原来的单项动作。</summary>
    public bool IsSelecting
    {
        get => _isSelecting;
        internal set
        {
            if (_isSelecting == value) return;
            _isSelecting = value;
            Raise(nameof(IsSelecting));
            Raise(nameof(PlayVisibility));
            Raise(nameof(UserStateVisibility));
            Raise(nameof(FavoriteActionVisibility));
            Raise(nameof(MoreVisibility));
            Raise(nameof(FavoriteBadgeVisibility));
        }
    }

    internal ItemUserStateOrder UserStateOrder
    {
        get
        {
            if (!_userState.Owns(this))
                _userState = Scope is { } scope
                    ? StateGroups.GetValue(scope.UserStateOwner, static _ => new UserStateGroups()).Join(this)
                    : new UserStateGroup(this);
            return _userState.Order;
        }
    }
    internal long WatchedRevision => _userState.WatchedRevision;

    /// <summary>Publish only confirmed command results to the other live representations.</summary>
    internal void ApplyUserState(EmbyUserData state, bool watched)
    {
        if (!_userState.Owns(this) || !IsCurrent) return;
        if (watched) _userState.WatchedRevision++;
        _userState.Publish(state, Scope!.ConfirmUserStateChange());
    }

    public string Title => _title ?? _item.Name;
    public bool IsUpcoming { get; }
    public bool FolderFrame { get; }
    public Visibility FolderFrameVisibility => Show(FolderFrame);

    /// <summary>飞牛文件夹的封面墙（官方 poster_list）；普通条目和没有这张表的文件夹不画。</summary>
    public bool FolderCollage => _item.Type == EmbyItemType.Folder && _item.PosterPaths.Count > 0;
    public Visibility FolderCollageVisibility => Show(FolderCollage);
    public int FolderTileCount => FolderCollage ? Math.Min(_item.PosterPaths.Count, 4) : 0;
    public Visibility FolderTile0Visibility => Show(FolderTileCount > 0);
    public Visibility FolderTile1Visibility => Show(FolderTileCount > 1);
    public Visibility FolderTile2Visibility => Show(FolderTileCount > 2);
    public Visibility FolderTile3Visibility => Show(FolderTileCount > 3);
    public BitmapImage? FolderTile0 => _collageTiles[0];
    public BitmapImage? FolderTile1 => _collageTiles[1];
    public BitmapImage? FolderTile2 => _collageTiles[2];
    public BitmapImage? FolderTile3 => _collageTiles[3];
    public int FolderTile0Row => FolderTileSlot(0).Row;
    public int FolderTile0Column => FolderTileSlot(0).Column;
    public int FolderTile0RowSpan => FolderTileSlot(0).RowSpan;
    public int FolderTile0ColumnSpan => FolderTileSlot(0).ColumnSpan;
    public int FolderTile1Row => FolderTileSlot(1).Row;
    public int FolderTile1Column => FolderTileSlot(1).Column;
    public int FolderTile1RowSpan => FolderTileSlot(1).RowSpan;
    public int FolderTile1ColumnSpan => FolderTileSlot(1).ColumnSpan;
    public int FolderTile2Row => FolderTileSlot(2).Row;
    public int FolderTile2Column => FolderTileSlot(2).Column;
    public int FolderTile2RowSpan => FolderTileSlot(2).RowSpan;
    public int FolderTile2ColumnSpan => FolderTileSlot(2).ColumnSpan;
    public int FolderTile3Row => FolderTileSlot(3).Row;
    public int FolderTile3Column => FolderTileSlot(3).Column;
    public int FolderTile3RowSpan => FolderTileSlot(3).RowSpan;
    public int FolderTile3ColumnSpan => FolderTileSlot(3).ColumnSpan;

    /// <summary>
    /// 官方 lB 的 1～4 张排版：1 张铺满；竖向 2 张上下叠、3 张第一张横跨顶部；
    /// 横向（飞牛横幅卡）2 张并排、3 张第一张竖跨左侧；4 张都是 2×2。
    /// </summary>
    private (int Row, int Column, int RowSpan, int ColumnSpan) FolderTileSlot(int index)
    {
        var count = FolderTileCount;
        if (count <= 1) return (0, 0, 2, 2);
        if (count == 2)
            return _fnNasWide ? (0, index, 2, 1) : (index, 0, 1, 2);
        if (count == 3)
            return _fnNasWide
                ? index == 0 ? (0, 0, 2, 1) : (index - 1, 1, 1, 1)
                : index == 0 ? (0, 0, 1, 2) : (1, index - 1, 1, 1);
        return (index / 2, index % 2, 1, 1);
    }

    /// <summary>
    /// 飞牛媒体库的封面墙（官方库卡）：<c>poster_type=Multiple</c> 时 <c>posters</c> 去重后最多三张并排，
    /// 每张铺满三分之一。上传过单张封皮的库不走这条（见 <c>FnNasMediaAdapter.Library</c>）。
    /// </summary>
    public bool LibraryWall => _item.Type == EmbyItemType.CollectionFolder && _item.PosterPaths.Count > 0;
    public Visibility LibraryWallVisibility => Show(LibraryWall);
    public int LibraryTileCount => LibraryWall ? Math.Min(_item.PosterPaths.Count, 3) : 0;
    public Visibility LibraryTile0Visibility => Show(LibraryTileCount > 0);
    public Visibility LibraryTile1Visibility => Show(LibraryTileCount > 1);
    public Visibility LibraryTile2Visibility => Show(LibraryTileCount > 2);
    public BitmapImage? LibraryTile0 => _collageTiles[0];
    public BitmapImage? LibraryTile1 => _collageTiles[1];
    public BitmapImage? LibraryTile2 => _collageTiles[2];

    /// <summary>
    /// 飞牛音乐库根条目：宽卡没有库封面接口，用同一张专辑封面压暗铺底、方形封面居中，
    /// 与飞牛影视横卡共用 <see cref="FnNasWideVisibility"/> 那一层画法。
    /// </summary>
    private static bool MusicLibraryWideCover(EmbyItem item) =>
        item.Type == EmbyItemType.CollectionFolder && item.CollectionType == "music"
        && item.Source?.Connection.Capabilities.UsesMusicCatalog == true && item.PrimaryImageTag is { Length: > 0 };

    /// <summary>
    /// 官方列表卡片的 object-cover 判据（前端 <c>aB</c>）：1:1 不裁；图片宽高比在卡片比例的
    /// 0.5～1.5 倍之外就留边（contain），否则裁满。飞牛文件夹里的 16:9／21:9 视频封面因此保留完整画幅，
    /// 不再被 2:3 卡裁掉两侧；普通 2:3 海报仍裁满。别的服务器保持原行为。
    /// </summary>
    private static Stretch PosterStretchFor(EmbyItem item, double? aspect, bool wide, bool containArtwork, bool fnNasWide)
    {
        if (containArtwork || fnNasWide) return Stretch.Uniform;
        if (item.Source?.Connection.Capabilities.UsesNativeLayout != true || item.PrimaryImageAspectRatio is not { } imageAspect
            || !double.IsFinite(imageAspect) || imageAspect <= 0)
            return Stretch.UniformToFill;

        if (Math.Abs(imageAspect - 1) <= 0.03) return Stretch.Uniform;
        // aspect 存的是高 ÷ 宽（见 _aspect），官方判据要的是宽 ÷ 高。
        var cardAspect = aspect is { } heightOverWidth and > 0
            ? 1 / heightOverWidth
            : wide ? 16d / 9d : 2d / 3d;
        return imageAspect >= cardAspect * 0.5 && imageAspect <= cardAspect * 1.5
            ? Stretch.UniformToFill : Stretch.Uniform;
    }

    /// <summary>搜索页的单集卡：<see cref="PosterCard"/> 画强调色粗框，其余卡片没有框线。</summary>
    public bool EpisodeFrame => _episodeFrame;
    public Thickness FrameMargin => FolderFrame ? new Thickness(0, 7, 0, 0) : new Thickness(0);
    public Thickness ArtworkPadding => FolderFrame ? new Thickness(8, 18, 8, 10) : new Thickness(0);
    public string DurationText => FolderFrame && _item.RunTimeTicks > 0
        ? TimeFormat.Clock(_item.RunTimeTicks) : "";
    public Visibility DurationVisibility => Show(DurationText.Length > 0);

    public bool FnNasWide => _fnNasWide;
    public Visibility FnNasWideVisibility => Show(_fnNasWide);

    /// <summary>官方横幅海报左上角那颗黄色评分；没有评分时整颗收起。</summary>
    public string RatingText => _fnNasWide && _item.CommunityRating is > 0 and var rating
        ? rating.ToString("0.0", CultureInfo.InvariantCulture)
        : "";

    public Visibility RatingVisibility => Show(RatingText.Length > 0);

    /// <summary>
    /// 右下角的清晰度，取列表自带的档位，至多两档。横卡一直有；竖卡里的视频文件也写 ——
    /// 官网页端在文件条目上就这么标（2026-11-01 用户参考图里的 1080），剧集与电影卡不抢这个角。
    /// </summary>
    public string ResolutionText => _fnNasWide || _item.Type == EmbyItemType.Video
        ? FnNasResolution(_item.Resolutions) : "";

    public Visibility ResolutionVisibility => Show(ResolutionText.Length > 0);

    private static string FnNasResolution(IEnumerable<string> values)
    {
        var labels = values
            .Select(value => value.Trim())
            .Where(value => value.Length > 0 && !value.Contains("480", StringComparison.OrdinalIgnoreCase))
            .Select(FnNasResolutionLabel)
            .Distinct(StringComparer.Ordinal)
            .Take(2);
        return string.Join(" ", labels);
    }

    private static string FnNasResolutionLabel(string value) => value.ToLowerInvariant() switch
    {
        "4k" or "2160p" => "4K",
        "8k" => "8K",
        "1080p" or "1080i" => "1080",
        "720p" or "720i" => "720",
        _ => value.ToUpperInvariant()
    };

    public Visibility TitleVisibility => Show(Title.Length > 0);
    public Visibility SubtitleVisibility => Show(Subtitle.Length > 0);
    public Stretch PosterStretch { get; private set; }
    /// <summary>
    /// 封面底下那几行字按哪边排：<see cref="CardCaption"/> 那一条设置说的是全应用同一档（装机默认向左），
    /// 详情页集列表等 <c>captionLeft</c> 卡除外 —— 它们始终靠左，用户把全局换成居中也不跟着居中。
    /// <c>PosterCard</c> 的四行说明文字都绑在这里，换档时由 <see cref="RefreshCaptionLayouts"/> 通知重画。
    /// </summary>
    public TextAlignment TitleAlignment =>
        _captionLeft || CardCaption.LeftAligned ? TextAlignment.Left : TextAlignment.Center;
    /// <summary>
    /// 封面底下那块字面的留白：Jellyfin 卡式版式缩在卡面内，其余贴着卡片边。居中那档纵向留 4 DIP，
    /// 向左对齐那档回到当初的 8 DIP —— 两种排法的呼吸本来就不一样，一起跟着设置走。固定靠左的集列表也按 8 DIP。
    /// </summary>
    public Thickness TextMargin => _cardLayout
        ? new(10, 6, 10, 10)
        : new(0, _captionLeft || CardCaption.LeftAligned ? 8 : 4, 0, 0);

    private static void RefreshCaptionLayouts()
    {
        var live = new List<CardItem>();
        lock (CaptionCards)
        {
            for (var index = CaptionCards.Count - 1; index >= 0; index--)
            {
                if (CaptionCards[index].TryGetTarget(out var card)) live.Add(card);
                else CaptionCards.RemoveAt(index);
            }
        }
        foreach (var card in live)
        {
            card.Raise(nameof(TitleAlignment));
            card.Raise(nameof(TextMargin));
        }
    }

    /// <summary>The picture's inset inside a Jellyfin card, or the folder frame's own margin.</summary>
    public Thickness ArtMargin => _cardLayout ? new Thickness(CardArtInset, CardArtInset, CardArtInset, 0) : FrameMargin;

    internal const int CardArtInset = 8;

    public Visibility CardLayoutVisibility => Show(_cardLayout);

    /// <summary>
    /// 列表视图 row's own title: 「1. 集名」. Kept separate from <see cref="Title"/> because the numbered
    /// form belongs to a list read down the left edge, while the card under a hero keeps the plain name.
    /// </summary>
    public string RowTitle => ItemDetail.EpisodeRowTitle(_item);

    /// <summary>
    /// The dim line under a row title (「2016/4/17  ·  46 分钟」), or null when the item gives it nothing to
    /// say. Null rather than empty because <see cref="RowInfoVisibility"/> has to hide the line without
    /// reserving its height. Read off the item, like <see cref="RowTitle"/>: the row is one shape of one
    /// item, and a fill that had to pass the line in could only ever pass this same string.
    /// <para>
    /// A detail page's 集列表 passes its own line (「2025年7月8日  23分钟」, <c>ItemDetail.EpisodeListInfo</c>)
    /// at construction; every other row keeps the item's reading.
    /// </para>
    /// </summary>
    public string? RowInfo => (_rowInfo ?? ItemDetail.EpisodeRowInfo(_item)) is { Length: > 0 } info ? info : null;

    public Visibility RowInfoVisibility => Show(RowInfo is not null);

    /// <summary>
    /// The row's synopsis, clamped to two lines by the row itself rather than shortened here. Null when
    /// the server sent none: an empty string would still claim the second line's height, and a row that
    /// has nothing to say is allowed to be shorter.
    /// </summary>
    public string? RowOverview => string.IsNullOrWhiteSpace(_item.Overview) ? null : _item.Overview.Trim();

    public Visibility RowOverviewVisibility => Show(RowOverview is not null);

    /// <summary>
    /// 「You are here」: this row is the episode whose page is open. An episode page lists its own siblings,
    /// so the list it appears in contains the page itself, and without a mark the reader has to compare
    /// titles with the one at the top of the screen to work out where they are.
    /// <para>
    /// Fixed at construction rather than settable: a fill is where the answer is known, and a card whose
    /// 「this is you」 could change after it was drawn would need a notification path for something that
    /// never happens — a different episode is a different page and a different fill.
    /// </para>
    /// </summary>
    public bool IsCurrentEpisode { get; }

    /// <summary>The accent bar down the row's left edge, which is how <see cref="IsCurrentEpisode"/> reads.</summary>
    public Visibility CurrentVisibility => Show(IsCurrentEpisode);

    private bool _isPlaying;

    /// <summary>
    /// 音乐曲目表里「正在放的就是这一行」。与 <see cref="IsCurrentEpisode"/> 分开：那一位说的是「你正看着这一页」，
    /// 构造时定死；这一位跟着底部播放栏换，所以它要通知。
    /// <para>
    /// 只有音乐页会设它（<c>MusicLibraryViewModel.MarkPlaying</c>）。别的页面从不赋值，永远是 false，
    /// 于是曲目表以外的地方一个像素都不多画。
    /// </para>
    /// </summary>
    public bool IsPlaying
    {
        get => _isPlaying;
        internal set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            Raise(nameof(IsPlaying));
            Raise(nameof(PlayingVisibility));
            Raise(nameof(NotPlayingVisibility));
        }
    }

    /// <summary>正在放的那一行：左缘一条强调色，标题换成强调色。</summary>
    public Visibility PlayingVisibility => Show(IsPlaying);

    /// <summary>其余行的常态。两半互斥，写成一对而不是一个取反转换器。</summary>
    public Visibility NotPlayingVisibility => Show(!IsPlaying);

    public string Subtitle => _subtitle ?? _item.CardSubtitle;

    /// <summary>导航文字变化保持卡片及可见容器，直接通知已绑定文本。</summary>
    internal void UpdateNavigationText(string title, string subtitle)
    {
        if (!IsNavigation) return;
        if (_title != title) { _title = title; Raise(nameof(Title)); Raise(nameof(TitleVisibility)); }
        if (_subtitle != subtitle) { _subtitle = subtitle; Raise(nameof(Subtitle)); Raise(nameof(SubtitleVisibility)); }
    }

    /// <summary>
    /// 第三行：这一项属于哪个账号。空串时整行收起。只有多账号主页的继续观看卡会传
    /// <c>sourceLine: true</c>；浏览、搜索和详情货架一律空着。
    /// </summary>
    public string SourceLine => _sourceLine ? _item.Source?.UserName ?? "" : "";

    public Visibility SourceLineVisibility => Show(SourceLine.Length > 0);

    /// <summary>第三行（宣传语或概要）。媒体库设置里勾了才有；别的页面一律空。</summary>
    public string Note => _note ?? "";

    public Visibility NoteVisibility => Show(Note.Length > 0);

    /// <summary>
    /// Drawn behind the poster, so an item with no artwork still looks deliberate. Albums and tracks get the
    /// music note and artists the person glyph; a music video is still a video.
    /// </summary>
    public string Glyph => char.ConvertFromUtf32(_item.Type switch
    {
        EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode => SeriesGlyph,
        EmbyItemType.BoxSet or EmbyItemType.Folder or EmbyItemType.CollectionFolder
            or EmbyItemType.Playlist => FolderGlyph,
        EmbyItemType.Person or EmbyItemType.MusicArtist => PersonGlyph,
        EmbyItemType.MusicAlbum or EmbyItemType.Audio => MusicGlyph,
        _ => MovieGlyph
    });

    /// <summary>
    /// The size the card is drawn at, bound by the DataTemplate. Image refresh may follow after the
    /// resize settles; the previous bitmap remains visible until its replacement arrives.
    /// </summary>
    public double CardWidth => _width;

    /// <summary>普通媒体库海报与列表互换。新模板接手时才取图，不为屏外卡片创建图片需求。</summary>
    internal void SwitchLibraryShape(int width, bool wide)
    {
        if (_wide == wide && _width == width) return;

        // 与新建普通卡同样的候选顺序。旧容器、旧解码及上次回退图均不能替新模板选图。
        AbandonPoster();
        _wide = wide;
        _width = width;
        _imageTypes = wide ? StillTypes : PosterTypes;
        _loadedArtwork = null;
        _missing = false;
        _failedAt = default;
        PosterStretch = PosterStretchFor(_item, _aspect, wide, containArtwork: false, _fnNasWide);
        Raise(nameof(CardWidth));
        Raise(nameof(PosterHeight));
        Raise(nameof(PosterStretch));
    }

    /// <summary>
    /// 立即更新这张卡的绘制宽高；已有图片保留到新尺寸图片成功后替换。
    /// <paramref name="refreshImage"/> 为 false 时只更新几何，窗口停止拖动后由
    /// <see cref="RefreshPosterSize"/> 补齐解码，避免每一帧重新取图。
    /// <para>
    /// 原地改而不是把卡片换掉：卡片对象活在页面的清单里（<c>LibraryViewModel.Cards</c>），删除、继续观看那一格、
    /// 探针都攥着这些对象；换掉对象等于把那些引用全作废（2026-10-18 探针「删除保持列表位置」就是这么红起来的）。
    /// </para>
    /// </summary>
    internal void Resize(int width, bool refreshImage = true)
    {
        if (width <= 0 || width == _width) return;

        _width = width;
        _deferImageRefresh = !refreshImage;
        Raise(nameof(CardWidth));
        Raise(nameof(PosterHeight));

        // 在路上的那一趟是按旧宽度取的：撤掉，按新宽度重来。
        _loading?.Cancel();
        _loading = null;
        RaiseImagePending();

        // 暂离树后旧请求仍可能填回图片；离屏换宽必须放掉它，但不另开新请求。
        if (!NeedsPosterResize() || Scope is { IsAvailable: false })
        {
            Poster = null;
            ClearCollageTiles();
            ClearHomeLibraryCoverImages();
        }
        if (refreshImage) RefreshPosterSize();
    }

    /// <summary>几何落定后补图；已有目标尺寸图片和仍在途的同尺寸请求均复用。</summary>
    internal void RefreshPosterSize()
    {
        _deferImageRefresh = false;
        if (NeedsPosterResize()) _ = EnsurePosterAsync(_presentation);
    }

    private bool NeedsPosterResize()
    {
        // 预取可以没有容器。已由容器接管的卡则可能在拖动窗口期间丢失最后一个弱引用。
        if (!_resizeWanted) return false;
        if (_holder is null || _holder.TryGetTarget(out _) || TryTransferHolder()) return true;
        AbandonPoster();
        return false;
    }

    /// <summary>画出来的图有多高。索引卡自带宽高比时按它算（见 <see cref="_aspect"/>），否则按两档形状。</summary>
    public double PosterHeight => _aspect is { } aspect ? Math.Round(_width * aspect) : CardSize.HeightFor(_width, _wide);

    public BitmapImage? Poster
    {
        get => _poster;
        private set
        {
            _posterWidth = value is null ? 0 : _width;
            if (ReferenceEquals(_poster, value)) return;
            _poster = value;
            Raise();
            if (CanIllustrate) Raise(nameof(NeedsLibraryIllustration));
            Raise(nameof(RowPoster));
        }
    }

    /// <summary>列表行只显示一张图；目录封面拼图以第一张已到达海报作为首图。</summary>
    public BitmapImage? RowPoster => Poster ?? FolderTile0;

    /// <summary>已显示图片的真实取图引用；仅成功解码或解码缓存命中后有效，不用首选候选猜图。</summary>
    internal ArtworkRef? LoadedPosterArtwork => _poster is not null ? _loadedArtwork : null;
    /// <summary>
    /// 屏上这一格此刻正等着图 —— 海报卡上那道流光问的就是这一句（见 <c>Shimmer</c>）。
    /// <para>
    /// 判据是「有一趟请求在路上」（<see cref="_loading"/>），不是「<see cref="Poster"/> 还是空的」。后者会把三种
    /// 不属于等待的状态一起算进来：服务器明说没有封面的条目（<see cref="_missing"/>，永远空着）、上一次取失败还在
    /// 冷却里的（<see cref="_failedAt"/>），以及容器还没把这张卡递进来的一瞬 —— 那三种都该安安静静地空着，
    /// 闪一道永不消失的光比空着更像坏了。拼图的两档（<see cref="FolderCollage"/>、<see cref="LibraryWall"/>）
    /// 一格一格地填，也不走这一张。
    /// </para>
    /// <para>
    /// 只在请求的起止两处通知：那一趟回来时不管成没成，<c>_loading</c> 都会在 finally 里落回 null —— 失败、缺图、
    /// 取消三条路用的是同一个收尾，于是这道光也一样收得干净。
    /// </para>
    /// </summary>
    public bool ImagePending =>
        _homeLibraryCoverPreset is null && _loading is not null && _poster is null && !FolderCollage && !LibraryWall;

    /// <summary>「在等图」变了就喊一声 —— 绑定它的那道流光据此起停。</summary>
    private void RaiseImagePending() => Raise(nameof(ImagePending));

    public bool Watched => _item.IsWatched;

    public bool IsFavorite => _item.UserData?.IsFavorite ?? false;

    /// <summary>Percent watched, for the bar across the bottom of the poster. Zero hides it.</summary>
    public double Progress => _item.HasResumePosition ? _item.ProgressFraction * 100 : 0;

    /// <summary>
    /// 「看到一半」那条线的两段。压在胶片格下边框上的进度不是一个控件，是两列宽度 —— 一个 Grid 分成
    /// <c>已看 : 还没看</c> 两份星号列，强调色那块 Border 占第一列，于是「长度就是进度」是布局算出来的，
    /// 而不是谁把百分比换算成像素。
    /// <para>
    /// 这么写还有一个用处：海报 170、剧照 300、单集行的图又是另一个宽度，三种宽度共用这一对属性，没有
    /// 哪一处需要知道自己多宽。
    /// </para>
    /// </summary>
    public GridLength ProgressDone => new(Progress, GridUnitType.Star);

    /// <inheritdoc cref="ProgressDone"/>
    public GridLength ProgressLeft => new(100 - Progress, GridUnitType.Star);

    /// <summary>How many episodes of a series are still unwatched, blank when none or not a series.</summary>
    public string UnplayedText =>
        _item.UserData?.UnplayedItemCount is { } count and > 0 ? count.ToString() : string.Empty;

    /// <summary>
    /// 封面右上角的集数（飞牛剧集的本地集数，只写数字「14」）；别的服务器、别的类型是空串。
    /// <para>
    /// 与 <see cref="UnplayedText"/> 共用同一个角：Emby 那边这个角写未看集数，飞牛不给这个数，于是改说这部剧库里
    /// 有多少集（2026-10-25 用户令「参考 Emby 库」）。取数与文案在 <see cref="LibraryCardText.EpisodeCount"/>，
    /// 这里只决定这一排画不画角标（<see cref="_indicators"/>）。
    /// </para>
    /// </summary>
    public string EpisodeCountText => _indicators ? LibraryCardText.EpisodeCount(_item) : string.Empty;

    // Visibility rather than bool plus a converter: these are view-model properties on a view-model
    // that only a view uses, and a converter per flag would be four more files saying less.
    //
    // 角标和按钮各有一对，名字里带 Badge 的那对才受 _indicators 管：角标是这一排画不画状态，悬浮按钮上的
    // 图标不是 —— 一排不画角标的卡上按钮照旧要有图标，两个图标要是都被 _indicators 关掉，那颗按钮就成了
    // 一块什么都不画的空白。
    public Visibility WatchedBadgeVisibility => Show(_indicators && Watched);

    /// <summary>飞牛横卡的左上角让给评分，收藏状态仍可在悬停层里看到。</summary>
    public Visibility FavoriteBadgeVisibility => Show(!IsSelecting && _indicators && IsFavorite && !_fnNasWide);

    /// <summary>
    /// The two halves of each of the hover buttons' icon pairs: the white glyph shows when the state is
    /// off and the coloured one when it is on — same shape either way, so the button does not appear to
    /// change into a different button. Negated here rather than by a converter for the same reason as
    /// above.
    /// </summary>
    public Visibility WatchedVisibility => Show(Watched);

    /// <inheritdoc cref="WatchedVisibility"/>
    public Visibility NotWatchedVisibility => Show(!Watched);

    /// <inheritdoc cref="WatchedVisibility"/>
    public Visibility FavoriteVisibility => Show(IsFavorite);

    /// <inheritdoc cref="WatchedVisibility"/>
    public Visibility NotFavoriteVisibility => Show(!IsFavorite);

    /// <summary>What the hover strip's buttons promise to do, which is the opposite of the state shown.</summary>
    public string WatchedActionTip => Watched ? "标记为未观看" : "标记为已观看";

    public string FavoriteActionTip => IsFavorite ? "取消收藏" : "添加到收藏";

    /// <summary>
    /// The play button in the middle of the artwork. A movie or an episode streams directly; a series
    /// and a season are a stack of files, and the badge on their posters means 「开始看这部」 — the
    /// player resolves them down to the next unwatched episode (StartPlaybackAsync's Series/Season
    /// branch, where the same click from the home shelves, the library, search and the menu lands), so
    /// 「给电视媒体库的封面也加上播放按钮」（2026-09-12） is this line. A folder and a person still open
    /// instead: a button offering to play one of them would be offering nothing.
    /// </summary>
    public Visibility PlayVisibility =>
        Show(!IsSelecting && (!IsUpcoming || !string.Equals(_item.LocationType, "Virtual", StringComparison.OrdinalIgnoreCase))
            && (_item.IsPlayable || _item.Type is EmbyItemType.Series or EmbyItemType.Season));

    /// <summary>
    /// 已观看 and 收藏 on the hover strip, which the 媒体库 row on the home page and the 演职人员 shelf
    /// on a detail page do without: neither a library nor a name has a watched state, so those two
    /// buttons there promised something the server would refuse (「主页的媒体库不要收藏和已观看」).
    /// <para>
    /// The item's type decides it, not the caller: the same library card can appear on another page, and
    /// which buttons make sense is a fact about the item rather than about where it is drawn. Separate
    /// from <see cref="_indicators"/> for the reason given there — that flag is about how the row is drawn
    /// and this one is whether the action exists at all.
    /// </para>
    /// </summary>
    public Visibility UserStateVisibility => Show(!IsSelecting && _item.TracksUserState);

    /// <summary>
    /// 收藏单独按条目所属来源判断；Plex 的已看仍由 UserStateVisibility 保留。
    /// <para>
    /// 演职人员在这里仍是 false：它的 <see cref="EmbyItem.TracksUserState"/> 为 false，人物卡的悬浮层
    /// 不长收藏键。人物页自己那颗心和右键菜单里的「添加到收藏」不走这一位 —— 前者由人物页的视图模型
    /// 直接写，后者在 <c>ItemCommands.SetFavorite</c> 里单独放行。
    /// </para>
    /// </summary>
    internal bool CanFavorite => _item.TracksUserState
        && Scope is { IsAvailable: true, Connection.SupportsFavorites: true };

    public Visibility FavoriteActionVisibility => Show(!IsSelecting && CanFavorite);

    public string PlayActionTip =>
        _item.HasResumePosition ? UiText.Format("继续播放（{0}）", TimeFormat.Clock(_item.ResumeTicks)) : UiText.Translate("立即播放");

    public Visibility ProgressVisibility => Show(Progress > 0);

    /// <summary>The unplayed count is suppressed once everything is watched, so the two never stack.</summary>
    public Visibility UnplayedVisibility => Show(_indicators && !Watched && UnplayedText.Length > 0);

    /// <summary>
    /// 集数角标和「已看对勾」「未看集数」抢同一个角，后两者在的时候它让位 —— 三颗叠在一起就是一团。
    /// 飞牛不带未看数（<see cref="UnplayedText"/> 恒为空），实际争的只有已看对勾；Emby 那边没有本地集数，
    /// 这颗根本不出现，两台的角标于是永远不会同时冒出来。
    /// </summary>
    public Visibility EpisodeCountVisibility =>
        Show(EpisodeCountText.Length > 0 && !Watched && UnplayedText.Length == 0);

    private bool _moviePilotSubscribed;

    /// <summary>
    /// 这一项在 MoviePilot 的订阅清单里（2026-11-13 用户令：媒体库里已订阅的资源在封面加一颗灰色 MP 图标）。
    /// <para>
    /// 订阅清单是这一页打开之后才读的一趟附加数据，卡片可能已经画出来了，所以它是可变的并会发通知；
    /// 只在媒体库页面由 <c>LibraryViewModel</c> 写入，主页、详情页和搜索建议的小卡不会置位。
    /// 角标本身跟随 <see cref="_indicators"/>：搜索建议那张 56 宽的小卡上没有它的位置。
    /// </para>
    /// </summary>
    internal bool MoviePilotSubscribed
    {
        get => _moviePilotSubscribed;
        set
        {
            if (_moviePilotSubscribed == value) return;
            _moviePilotSubscribed = value;
            Raise(nameof(MoviePilotSubscribed));
            Raise(nameof(MoviePilotBadgeVisibility));
        }
    }

    public Visibility MoviePilotBadgeVisibility => Show(_indicators && _moviePilotSubscribed);

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Starts the artwork load if it has not been done. Idempotent, and safe to call again every time
    /// a recycled container is handed this card.
    /// <para>
    /// 第一句是「屏上要这张图」（<see cref="_wanted"/>）：容器回收时 <see cref="ReleasePoster"/> 把它按下去，而
    /// 那一趟请求照旧在路上 —— 容器又回来的时候由这一句把它抬起来，那一趟的结果于是照旧塞得回来。
    /// </para>
    /// </summary>
    public async Task EnsurePosterAsync(Task? presentation = null)
    {
        _wanted = true;
        _resizeWanted = true;
        if (presentation is not null) _presentation = presentation;
        // 重排时容器可能再发 Loaded / 换卡通知。已有画面继续显示，不能借 Ensure 绕过停拖防抖；
        // 首张仍为空时照常加载，避免新进入视口的卡片被迫等待。真正离屏会清图并解除该标记。
        if (_deferImageRefresh && (_poster is not null || _collageTiles.Any(image => image is not null)
            || _homeLibraryCoverImages.Count > 0)) return;

        if (_homeLibraryCoverPreset is not null)
        {
            if (!Configuration.HomeLibraryCoverPresets.RequiresArtwork(_homeLibraryCoverPreset)) return;
            // 订阅海报由属主提供；容器回收后恢复已有来源，不重新合成或请求图片。
            if (_homeLibraryCoverFromOwner)
            {
                RestoreHomeLibraryCoverImages();
                return;
            }
            if (!IsNavigation)
            {
                await EnsureHomeLibraryCoverAsync(presentation).ConfigureAwait(true);
                return;
            }
        }

        if (FolderCollage || LibraryWall)
        {
            await EnsureCollageAsync(presentation).ConfigureAwait(true);
            return;
        }

        if (_missing || (_poster is not null && _posterWidth == _width) || _loading is not null) return;
        if (_fetchPoster is not null)
        {
            await EnsureNavigationPosterAsync().ConfigureAwait(true);
            return;
        }
        if (Scope is not { IsAvailable: true } scope) return;

        // 上一次「没取到」还没隔够冷却时间就不问了：滚动一路会把同一张卡反复递进来，不拦的话一次断网就是每一趟
        // 滚动都朝服务器排一遍车轮战。隔够了才放行 —— 服务器多半已经喘过气来了。
        if (_failedAt != default && !ImageCachePolicy.WorthRetrying(_failedAt, DateTime.UtcNow)) return;

        // Already decoded once this run: hand it straight over. Synchronous on purpose — a container
        // coming back to a poster it has shown before should not flicker through an empty frame first.
        if (PosterArtwork is { } cachedArtwork && PosterKey() is { } key && PosterCache.TryGet(key, out var kept))
        {
            _loadedArtwork = cachedArtwork;
            Poster = kept;
            return;
        }

        var cts = new CancellationTokenSource();
        _loading = cts;
        RaiseImagePending();
        presentation ??= BrowsePresentation.WaitForImagesAsync();
        _presentation = presentation;

        try
        {
            var width = _width;
            var transientFailure = false;
            ArtworkRef? selected = null;
            var bitmap = await ArtworkCandidates.FirstAsync(PosterCandidates(), async (picture, token) =>
            {
                try
                {
                    var candidateKey = PosterCache.Key(scope.Connection, picture.ItemId, picture.ImageType, picture.Tag, width);
                    BitmapImage? image;
                    if (PosterCache.TryGet(candidateKey, out var cached)) image = cached;
                    else
                    {
                        if (!await WaitForPresentationAsync(cts, scope, presentation).ConfigureAwait(true)) return null;
                        image = await _images.GetDecodedAsync(scope, picture.ItemId, picture.ImageType, picture.Tag,
                            EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), token).ConfigureAwait(true);
                    }
                    if (image is not null) selected = picture;
                    return image;
                }
                catch
                {
                    transientFailure = true;
                    throw;
                }
            }, cts.Token).ConfigureAwait(true);

            if (!ReferenceEquals(_loading, cts) || cts.IsCancellationRequested || !scope.IsAvailable || width != _width) return;
            if (bitmap is null)
            {
                _missing = !transientFailure; // 只有全部明确缺图才记死；暂态或坏图仍按冷却重试。
                if (transientFailure) _failedAt = DateTime.UtcNow;
                Log.Debug(Category, $"没有可用的图片候选（{_item.Name}）");
                return;
            }

            _loadedArtwork = selected;
            var cacheKey = PosterCache.Key(scope.Connection, selected!.Value.ItemId, selected.Value.ImageType, selected.Value.Tag, width);
            PosterCache.Remember(cacheKey, bitmap);

            // 屏上还要不要它（见 ReleasePoster）：不要了就只留进上面那份缓存，不塞回这张卡 —— 塞回去就是一张
            // 不在屏上的卡攥着一张解出来的画面，而那正是「放开」要防的事。
            if (_wanted) Poster = bitmap;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            // 旧解码也可能以 IO/codec 等非取消异常结束；换宽已撤销的那一趟不能污染新任务的冷却。
            if (cts.IsCancellationRequested || !scope.IsAvailable) return;
            // 「这次没取到」不是「服务器没有」：不记死，只记下时间。等冷却过了（见开头的 WorthRetrying）、容器
            // 再把这张卡递进来的时候重新问。在屏上纹丝不动的卡不会自己触发重问，但 EmbyImageStore 那头已经先
            // 重试过两轮，短命的网络打嗝根本走不到这里；走得到的是比较长的断连，那种本来就要等下一次滚动或
            // 换页才谈得上恢复。
            _failedAt = DateTime.UtcNow;
            Log.Debug(Category, $"加载图片失败（{_item.Name}）：{error.Message}");
        }
        finally
        {
            // Null first, then dispose: there is no await between the two, so nothing can observe a
            // disposed source through the field.
            if (ReferenceEquals(_loading, cts))
            {
                _loading = null;
                RaiseImagePending();
            }
            cts.Dispose();
        }
    }

    /// <summary>
    /// 悬停预览补读详情只做一次：媒体库列表按用户勾的显示字段点名，默认只有标题和年份，评分、题材、
    /// 概要与预告数量都不在里面。补到之后并进条目，下一次停在同一个封面就不再问服务器。
    /// </summary>
    internal bool PreviewDetailsLoaded { get; set; }

    /// <summary>把详情补读到的预览字段并进列表条目：列表已有的值不覆盖，缺的那样才补。</summary>
    internal void ApplyPreviewDetails(EmbyItem detail)
    {
        if (string.IsNullOrWhiteSpace(_item.Overview)) _item.Overview = detail.Overview;
        if (_item.Genres.Count == 0 && detail.Genres.Count > 0) _item.Genres = detail.Genres;
        _item.CommunityRating ??= detail.CommunityRating;
        _item.OfficialRating ??= detail.OfficialRating;
        _item.ProductionYear ??= detail.ProductionYear;
        _item.PremiereDate ??= detail.PremiereDate;
        _item.EndDate ??= detail.EndDate;
        _item.Status ??= detail.Status;
        _item.LocalTrailerCount = detail.LocalTrailerCount ?? _item.LocalTrailerCount;
        _item.RemoteTrailers ??= detail.RemoteTrailers;
        PreviewDetailsLoaded = true;
    }

    /// <summary>
    /// 悬停预览底下那块宽缩略图（2026-11-12「图片统一显示缩略图」）。先 Thumb、再 Backdrop、最后 Primary，
    /// 取第一张服务器确实有的 —— 竖版海报裁成宽条会切掉大半张脸，有一张宽图就用宽图。
    /// <para>
    /// 只在预览真的撑开时才问，且走 <see cref="PosterCache"/> 与图片库自己的磁盘缓存：停在同一张卡上两次，
    /// 第二次不再下载；路过的卡片一次都不问。取不到就返回 null，调用方留着手上那张海报，不留空框。
    /// </para>
    /// <para>
    /// 宽度按面板宽度要（<see cref="EmbyImageStore.RequestWidth"/> 会再翻一倍给高 DPI），不用卡片那档 ——
    /// 170 宽的卡把图放大到 480 宽的面板里会糊，而这张图正是面板的主角。
    /// </para>
    /// </summary>
    internal async Task<BitmapImage?> LoadPreviewArtworkAsync(int width, CancellationToken cancellationToken)
    {
        if (width <= 0 || Scope is not { IsAvailable: true } scope) return null;

        // Keep the animated cover rather than replacing it with a server's static Thumb/Backdrop.
        if (Poster is { } poster && PosterCache.IsAnimated(poster))
        {
            if (poster.IsAnimatedBitmap || PosterCache.TryGetAnimation(poster, out _)) return poster;
            // The active card can outlive compressed-cache eviction. Reload its exact artwork for
            // the preview, never replace an animated Primary with a static Thumb in that case.
            if (PosterArtwork is not { } animated) return poster;
            return await _images.GetDecodedAsync(scope, animated.ItemId, animated.ImageType, animated.Tag,
                EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width),
                cancellationToken).ConfigureAwait(true) ?? poster;
        }

        foreach (var imageType in PreviewImageTypes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (EmbyImageStore.TagFor(_item, imageType) is not { } tag) continue;

            var itemId = EmbyImageStore.ImageItemId(_item, imageType);
            var key = PosterCache.Key(scope.Connection, itemId, imageType, tag, width);
            if (PosterCache.TryGet(key, out var cached)) return cached;

            try
            {
                var bitmap = await _images.GetDecodedAsync(scope, itemId, imageType, tag,
                    EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width),
                    cancellationToken).ConfigureAwait(true);
                if (bitmap is null) continue;

                PosterCache.Remember(key, bitmap);
                return bitmap;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                // 这一种取不到就换下一种；三种都没有时返回 null，面板留着卡片自己那张图。
                Log.Debug(Category, $"预览宽图取不到（{_item.Name} / {imageType}）：{error.Message}");
            }
        }

        return null;
    }

    internal async Task<BitmapImage?> LoadPreviewLogoAsync(int width, CancellationToken cancellationToken)
    {
        if (Scope is not { IsAvailable: true } scope || ItemArtwork.Plate(_item) is not { } logo) return null;
        var key = PosterCache.Key(scope.Connection, logo.ItemId, logo.ImageType, logo.Tag, width);
        if (PosterCache.TryGet(key, out var cached)) return cached;
        var bitmap = await _images.GetDecodedAsync(scope, logo.ItemId, logo.ImageType, logo.Tag,
            EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), cancellationToken).ConfigureAwait(true);
        if (bitmap is not null) PosterCache.Remember(key, bitmap);
        return bitmap;
    }

    /// <summary>预览按这个顺序找宽图：缩略图最像「一格画面」，背景图次之，海报最后兜底。</summary>
    private static readonly string[] PreviewImageTypes =
        [EmbyImageStore.Thumb, EmbyImageStore.Backdrop, EmbyImageStore.Primary];

    /// <summary>
    /// 由已挂树、准备取图的容器调用。重排时两个模板都可能再次 Loaded，不能依赖先后顺序判断哪一个会留下。
    /// </summary>
    public void ClaimCard(object container)
    {
        if (HeldBy(container)) return;
        var next = RemoveOtherHolder(container);
        // 仅暂离树、仍在等旧请求的容器没有换宽需求，不应在新模板退出时重新接管。
        if (_resizeWanted && _holder is { } previous && previous.TryGetTarget(out _))
            (_otherHolders ??= []).Add(previous);
        _holder = next ?? new WeakReference<object>(container);
    }

    private WeakReference<object>? RemoveOtherHolder(object container)
    {
        if (_otherHolders is not { } holders) return null;
        WeakReference<object>? found = null;
        for (var index = holders.Count - 1; index >= 0; index--)
        {
            var entry = holders[index];
            if (entry.TryGetTarget(out var owner))
            {
                if (!ReferenceEquals(owner, container)) continue;
                found = entry;
            }
            holders.RemoveAt(index);
        }
        return found;
    }

    private bool TryTransferHolder()
    {
        while (_otherHolders is { Count: > 0 } holders)
        {
            var remaining = holders[^1];
            holders.RemoveAt(holders.Count - 1);
            if (!remaining.TryGetTarget(out _)) continue;
            _holder = remaining;
            return true;
        }
        _otherHolders = null;
        return false;
    }

    /// <summary>
    /// 放开手上那张解出来的画面。容器离树时走这里：不放开的话，一次长滚动结束时手上攥着一路经过的每一张海报。
    /// <para>
    /// **不取消在路上那一趟，也默认继续等着它**（2026-09-05 修的那四张灰占位卡）。两件事各有原因：
    /// </para>
    /// <para>
    /// ①不取消 —— 取消掉的那一趟没有人会再发起：重新发起只有两个入口（容器进树、容器换卡），而回收进来的这一张
    /// 两个都不会再走一遍。触发它的是 WinUI 的回收池：<c>CardTemplate</c> 这一份 DataTemplate 同时挂在主页每一条
    /// 横带的 <c>ItemsRepeater</c> 上，容器于是在几排之间搬家（日志里是「继续观看」的容器变成了「最近添加 · 电视
    /// 节目」那一排的卡）。
    /// </para>
    /// <para>
    /// ②继续等着 —— **<c>Unloaded</c> 会对一个仍然在屏上的元素喊一声**。那四张卡的实测时序是：容器换到这张卡
    /// （45 毫秒后）进树、发出请求，59 毫秒后一声 <c>Unloaded</c>，而**此后再没有 <c>Loaded</c>**，卡却好好地画在
    /// 屏上。所以「卸下了」不等于「不要了」，照它把结果扔掉就是永久的灰占位图。真正权威的那一句是
    /// <paramref name="keepWaiting"/>=false：容器改去装另一张卡了，那张卡确确实实失去了容器。
    /// </para>
    /// <para>
    /// **③ 但「这个容器放手」也不等于「它失去了容器」** —— 还要问一句：放手的是不是此刻拿着它的那一个。同一张卡
    /// 会短暂地挂在两个容器上（回收池里那个仍攥着它，另一个已经接手），旧容器换手时也会来喊这一声；照单全收就把
    /// 屏上那张卡的图清掉了，而在此之后没有任何人会补回来 —— 2026-09-13 实测的那三张「标题正常、封面永远灰着」
    /// 的卡（最近添加·电视节目 那一排的第 3、4、5 张）就是这一声的产物，日志里它们是：容器 B 拿到这张卡 → 容器 A
    /// 把它换走、顺手放掉了这张共享的卡 → 屏上那张卡当场变空。
    /// </para>
    /// <para>
    /// 在路上那一趟照旧跑完、结果照旧进 <see cref="PosterCache"/>（那份缓存自己有上限）；不等了的那一档就只进
    /// 缓存、不塞回这张卡（见 <see cref="EnsurePosterAsync"/> 末尾那句）。
    /// </para>
    /// </summary>
    /// <param name="container">要放手的那个容器 —— 只有它正是持有者时这一声才算数。</param>
    /// <param name="keepWaiting">
    /// 这张卡还是那个容器在装吗。默认是（只是暂时离树）；容器改去装别的卡时传 false —— 那时它的结果没人在等，
    /// 而一张不在屏上的卡攥着一张解出来的画面正是这个方法要防的事。
    /// </param>
    public void ReleasePoster(object container, bool keepWaiting = true)
    {
        if (!RelinquishPoster(container)) return;
        // 暂离树时仍认得同一容器随后的换卡通知。新容器接手时不再保留此项。
        if (!keepWaiting)
        {
            _holder = null;
            _wanted = false;
        }
        Poster = null;
        ClearCollageTiles();
        ClearHomeLibraryCoverImages();
    }

    /// <summary>撤销这个容器的补图需求。只有它是最后一个有效持有者时，调用方才能清图或取消请求。</summary>
    private bool RelinquishPoster(object container)
    {
        if (!HeldBy(container))
        {
            var releasing = RemoveOtherHolder(container);
            if (releasing is null || _holder?.TryGetTarget(out _) == true) return false;
            // 主容器已被回收。若这次只是暂离树，仍要能认出最后一个容器随后的换卡通知。
            _holder = releasing;
        }
        // 后认领的模板先释放时让剩下的容器接管。保留原位图、在途请求和停拖补图状态，避免闪回占位。
        if (TryTransferHolder()) return false;
        _resizeWanted = false;
        _deferImageRefresh = false;
        return true;
    }

    /// <summary>导航封面由其属主读取，不捕获媒体服务器来源；保留取消、尺寸和容器需求守卫。</summary>
    private async Task EnsureNavigationPosterAsync()
    {
        if (_failedAt != default && !ImageCachePolicy.WorthRetrying(_failedAt, DateTime.UtcNow)) return;
        var loading = new CancellationTokenSource();
        var width = _width;
        _loading = loading;
        RaiseImagePending();
        try
        {
            var bytes = await _fetchPoster!(loading.Token).ConfigureAwait(true);
            if (!Current()) return;
            var bitmap = await PosterLoader.DecodeAsync(bytes, width).ConfigureAwait(true);
            if (Current() && _wanted) Poster = bitmap;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException
            or ArgumentException or HttpRequestException or Momoka.MoviePilot.MoviePilotException
            or System.Runtime.InteropServices.COMException)
        {
            if (Current()) _failedAt = DateTime.UtcNow;
        }
        finally
        {
            if (ReferenceEquals(loading, _loading))
            {
                _loading = null;
                RaiseImagePending();
            }
            loading.Dispose();
        }
        bool Current() => !loading.IsCancellationRequested && ReferenceEquals(loading, _loading) && width == _width;
    }

    /// <summary>主页横排明确回收了卡位。让出有限的下载队列，保留已经显示的图和其他容器的需求。</summary>
    internal void CancelPendingPoster(object container)
    {
        if (!RelinquishPoster(container) || !ImagePending || _loading is not { } loading) return;
        _loading = null;
        loading.Cancel();
        RaiseImagePending();
    }

    /// <summary>这个容器是不是此刻拿着这张卡的那一个。</summary>
    private bool HeldBy(object container) =>
        _holder is { } weak && weak.TryGetTarget(out var target) && ReferenceEquals(target, container);

    /// <summary>
    /// 这张卡不要了：连在路上那一趟一起取消。<see cref="CardShelf.Clear"/> 和媒体库换整页时走这里 —— 那时这些
    /// <see cref="CardItem"/> 整批作废，没有任何容器会再要它们的图。
    /// </summary>
    public void AbandonPoster()
    {
        _homeLibraryCoverOwnerImages = [];
        _presentation = null;
        _holder = null;
        _otherHolders = null;
        _wanted = false;
        _resizeWanted = false;
        _deferImageRefresh = false;
        _loading?.Cancel();
        _loading = null;
        RaiseImagePending();
        Poster = null;
        ClearCollageTiles();
        ClearHomeLibraryCoverImages();
    }

    /// <summary>
    /// The name this card's decoded picture goes under, or null when the item has no artwork of the kind
    /// this card wants. Built each time rather than kept: the tag in it is the server's, and artwork
    /// replaced there has to read as a different picture.
    /// </summary>
    private IEnumerable<ArtworkRef> PosterCandidates()
    {
        if (_artwork is { } explicitArtwork) { yield return explicitArtwork; yield break; }
        if (_preferShowThumb && ItemArtwork.InheritedThumb(_item) is { } inherited) yield return inherited;
        foreach (var type in _imageTypes.Distinct(StringComparer.OrdinalIgnoreCase))
            if (EmbyImageStore.TagFor(_item, type) is { } tag)
                yield return new(EmbyImageStore.ImageItemId(_item, type), type, tag);
    }

    private ArtworkRef? PosterArtwork => _loadedArtwork ?? _artwork ?? PosterCandidates().Cast<ArtworkRef?>().FirstOrDefault();

    private string? PosterKey() =>
        Scope is { } scope && PosterArtwork is { } picture
            ? PosterCache.Key(scope.Connection, picture.ItemId, picture.ImageType, picture.Tag, _width)
            : null;

    /// <summary>Re-reads the badges after the item's user data changes. Requirement 6 calls this.</summary>
    public void RefreshUserData()
    {
        Raise(nameof(Watched));
        Raise(nameof(IsFavorite));
        Raise(nameof(Progress));
        Raise(nameof(ProgressDone));
        Raise(nameof(ProgressLeft));
        Raise(nameof(UnplayedText));
        Raise(nameof(EpisodeCountText));
        Raise(nameof(EpisodeCountVisibility));
        Raise(nameof(WatchedBadgeVisibility));
        Raise(nameof(FavoriteBadgeVisibility));
        Raise(nameof(WatchedVisibility));
        Raise(nameof(FavoriteVisibility));
        Raise(nameof(NotWatchedVisibility));
        Raise(nameof(NotFavoriteVisibility));
        Raise(nameof(WatchedActionTip));
        Raise(nameof(FavoriteActionTip));
        Raise(nameof(PlayActionTip));
        Raise(nameof(ProgressVisibility));
        Raise(nameof(UnplayedVisibility));
    }

    private sealed class UserStateGroups
    {
        private readonly Dictionary<string, WeakReference<UserStateGroup>> _groups = new(StringComparer.Ordinal);
        private int _joins;

        public UserStateGroup Join(CardItem card)
        {
            // Prune keys as well as targets; scrolling through a large library must not build an
            // application-lifetime catalogue of every item the user has ever displayed.
            if (_joins++ % 64 == 0)
                foreach (var key in _groups.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray())
                    _groups.Remove(key);
            if (_groups.TryGetValue(card.Item.Id, out var weak) && weak.TryGetTarget(out var group))
            {
                group.Add(card);
                return group;
            }
            group = new UserStateGroup(card);
            _groups[card.Item.Id] = new(group);
            return group;
        }
    }

    private sealed class UserStateGroup
    {
        private readonly List<WeakReference<CardItem>> _cards = [];
        private readonly string _itemId;
        private readonly object? _owner;
        private EmbyUserData? _confirmed;
        private long _confirmedAt;
        public ItemUserStateOrder Order { get; } = new();
        public long WatchedRevision { get; set; }

        public UserStateGroup(CardItem card)
        {
            _itemId = card.Item.Id;
            _owner = card.Scope?.UserStateOwner;
            Add(card);
        }

        public bool Owns(CardItem card) => card.Item.Id == _itemId
            && ReferenceEquals(card.Scope?.UserStateOwner, _owner)
            && (card.Item.Source is null || ReferenceEquals(card.Item.Source.UserStateOwner, _owner));

        public void Add(CardItem card)
        {
            if (!Owns(card)) return;
            _cards.RemoveAll(weak => !weak.TryGetTarget(out _));
            // A list request started before the confirmation may arrive afterwards. Its stale DTO
            // must not become the base of the next edit and undo another card's confirmed fields.
            if (_confirmed is not null && card.Item.UserStateReadRevision < _confirmedAt)
                card.Item.UserData = ItemUserStateOrder.Copy(_confirmed);
            _cards.Add(new(card));
        }

        public void Publish(EmbyUserData state, long revision)
        {
            _confirmed = ItemUserStateOrder.Copy(state);
            _confirmedAt = revision;
            _cards.RemoveAll(weak => !weak.TryGetTarget(out _));
            // A property callback may create another card. Keep this publication's targets stable.
            foreach (var weak in _cards.ToArray())
                if (weak.TryGetTarget(out var card) && card.IsCurrent && Owns(card))
                {
                    card.Item.UserData = ItemUserStateOrder.Copy(state);
                    card.RefreshUserData();
                }
        }
    }

    private void Raise([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property ?? string.Empty));
}

/// <summary>
/// 表格视图的一格：这一项字段的文字，以及这一列多宽。宽度与列头同源（<see cref="LibraryTableColumns"/>），
/// 所以行和列头不会各算一套。
/// </summary>
public sealed class CardCell(string text, double width)
{
    public string Text { get; } = text;

    public double Width { get; } = width;
}
