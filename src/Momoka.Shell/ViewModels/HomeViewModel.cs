using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// The home page: 继续观看, 媒体库, 接下来看, 加上每个媒体库自己那一排最近添加 —— each from its own
/// source. 排哪几排、什么次序、哪几排显示，由设置里那份版面说（<see cref="HomeLayout"/>，「新增页里拖拽决定这些
/// 列表的顺序，勾选显示或者不勾选取消显示」）。整个服务器的「最近添加」那一排 2026-09-12 去掉了：
/// 「去掉最近添加，保留最近添加 电视节目、最近添加 电影」。
/// <para>
/// The server rows go out together and are reported on separately. They fail independently on a
/// real server — 接下来看 is empty for an account that only watches films, and some endpoints are
/// administrator-only — so one of them returning nothing must not cost the page the others.
/// </para>
/// <para>
/// 媒体库 costs no request at all: the shell already read the account's view list once, and this row is
/// that same list drawn as cards. It is the one row that is always there, even for an account that has
/// never played anything — and since the top tab strip was removed (2026-09-08), clicking one of these
/// cards is how a library is opened, so it earns its place on the page.
/// </para>
/// <para>
/// 勾掉的那一排连请求一起省掉：媒体库那几排各是一次「这个库的最近添加」，不看的库不该每次开主页都问一遍。
/// </para>
/// <para>
/// 设置 → 界面 → 「显示主页轮播大图」关掉之后这一页就是一叠普通的货架（<see cref="_banner"/>）：顶上那张大图
/// 没有了，所有内容都横着排、按各自在版面表上的位置站着。
/// </para>
/// </summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private const string Category = "主页";

    /// <summary>How many items each of the two 「what you were doing」 rows asks for.</summary>
    private const int ShelfSize = 12;

    /// <summary>最近添加 gets more, because posters are narrower than stills and the row looks thin.</summary>
    private const int LatestSize = 24;

    /// <summary>
    /// <see cref="LoadedCount"/> before the first load. The self-check already speaks this language —
    /// it reports a negative count as 未读取 — and it keeps 「nothing came back」 distinct from
    /// 「nothing has been asked yet」, which is the difference between an empty server and a slow one.
    /// </summary>
    private const int NotLoaded = -1;

    private EmbySession? _session;
    private IShellActions? _actions;
    private EmbyImageStore? _images;
    private ISettingsService? _settings;
    private IReadOnlyList<EmbyItem> _libraryViews = [];

    /// <summary>
    /// 本次运行里已经删掉媒体库文件的条目。服务器元数据要等下一次扫描才消失，重读时这些条目仍会回来；
    /// 这一页在装配和构建货架时把它们滤掉（见 <see cref="RemovedMedia"/>）。
    /// </summary>
    private RemovedMedia? _removed;

    /// <summary>
    /// 本次运行里在主页「最近添加」上手动标成已看的条目。服务器仍会把这些条目发回来，所以重读与暖缓存
    /// 在这一层滤掉（见 <see cref="HiddenWatchedMedia"/>）；它只挡这几排，不参与删除。
    /// </summary>
    private HiddenWatchedMedia? _watchedHidden;

    /// <summary>
    /// 每个库排右端读数用的库总数，按版面钥匙记。读不出来时这里没有那一格，读数退回「这一排装了多少张」。
    /// <para>
    /// 从前只有飞牛拿得到库总数（<c>mediadb/sum</c>），Emby／Jellyfin 的牌子上于是写着货架的张数 —— 上限 24，
    /// 播放量大的库看起来像「库里只有 24 项」（2026-11-01 用户报「主页的电影和电视剧都是 24 项」）。
    /// 现在两家各问一条 <c>Limit=1</c> 的空查询取 <c>TotalRecordCount</c>，口径见 <see cref="LibraryTotal"/>。
    /// </para>
    /// </summary>
    private readonly Dictionary<string, int> _libraryTotals = new(StringComparer.Ordinal);

    /// <summary>
    /// 「接下来看」那一排的服务器总数（所有在线来源相加），牌子右端写它，不写货架上那 12 张预览。
    /// 2026-11-03 用户报「网页端的接下来看不止 12 项，momoka 识别有误」：12 只是这一排的取数上限，
    /// 服务器实际有多少项由 <c>Shows/NextUp</c> 回包里的 <c>TotalRecordCount</c> 说（见
    /// <see cref="LoadAsync"/> 里的 ReadNextUpSourceAsync）。读不出来（接口没给总数）时留在 0，牌子退回卡片张数。
    /// </summary>
    private int _nextUpTotal;

    private Task _supplement = Task.CompletedTask;
    private Task _watchBaseline = Task.CompletedTask;
    private int? _watchCarouselLimit;

    private readonly HomeRefresh _refresh = new();

    /// <summary>
    /// 「服务器上有没有新入库的东西」的账（<see cref="LibraryWatch"/>）：整页重读时记下每个来源此刻最新的一批，
    /// 收到通知后由 <see cref="AutoRefreshAsync"/> 比较；只有数据变化才重读货架和轮播。
    /// </summary>
    private readonly LibraryWatch _watch = new();

    /// <summary>已有核对或后台刷新在途，通知合并到完成之后。</summary>
    private bool _watchBusy;

    /// <summary>
    /// 服务器推了「有库变更」但这一趟还没去核对。<see cref="EmbyRealtimeWatch"/> 收到 <c>LibraryChanged</c> 时立起来，
    /// 由 <see cref="PumpRealtimeAsync"/> 消费。
    /// <para>
    /// 为什么要中间这一格而不是收到就直接重读：一条库变更常常连着推好几条（Emby 扫一遍会为一集、一季、一部各发一条），
    /// 直接重读就是几秒钟里把整页海报拆装好几遍。立脏位、再在一拍之后统一核对一次，是让那几条并成一次重读。
    /// </para>
    /// </summary>
    private bool _realtimeDirty;

    /// <summary>
    /// 实时通道报上来的来源钥匙（<see cref="EmbySessionScope.Key"/>）。只是日志里要说清是哪个来源变了；
    /// 重读走的还是整页那一趟（<see cref="LoadAsync"/>），不按来源分开。
    /// </summary>
    private readonly HashSet<string> _realtimeSources = new(StringComparer.Ordinal);

    /// <summary>这一拍的通知已经排上了。连着收到几条不该排好几个一拍。</summary>
    private bool _realtimeScheduled;

    /// <summary>
    /// 实时通道。<c>HomePage</c> 导航进来时开、离开时收（<see cref="Attach"/> / <see cref="Cancel"/>）。
    /// <para>
    /// 收到库通知后核对列表，不再另设固定 30 秒媒体列表轮询。
    /// </para>
    /// </summary>
    private readonly EmbyRealtimeWatch _realtime = new();

    /// <summary>上一次挂载实时通道时 Emby 实时库通知开关的档位，用于忽略无变化的 ShellPrefs 通知。</summary>
    private bool _embyRealtimeEnabled;

    /// <summary>一次连续读取故障只记一条日志。</summary>
    private bool _watchReported;

    private EmbySessionScope? _scope;
    private IReadOnlyList<EmbySessionScope> _sources = [];
    private IReadOnlyList<SnapshotSource> _sourceTokens = [];
    private IUiDispatcher? _dispatcher;
    private bool _active;
    private BrowseSnapshotStore? _snapshots;
    private string? _snapshotKey;
    private bool _restoredFromCache;
    private bool _backgroundLoad;
    private int _backgroundFailures;
    private Exception? _backgroundFatal;
    private bool _quietLoad;
    private long _visit;
    private long _watchOperation;
    private string? _retainedFingerprint;
    private bool _disposed;
    private bool Live => _active && _sources.Any(source => source.IsAvailable);
    private bool Visible(string key) => _all.Any(entry => entry.Row.Key == key && entry.Row.Visible);

    /// <summary>
    /// 两个及以上在线账号时，主页那三处要写账号用户名：继续观看卡季集下面的第三行、每个库「最近添加」的货架
    /// 标题、媒体库那一排的卡片名称。只有一个账号时一律不写 —— 多出来的用户名不区分任何东西。
    /// 飞牛音乐不算一个会带来影视库的来源（用户令 2026-11-17「只登录了一个库+飞牛音乐的情况下，不需要给首页的
    /// 库改名」）：它只交出「音乐」这一格，不跟影视库撞名，用户名在那里只会变成噪声。
    /// </summary>
    private bool ShowAccountNames => SourceCaption.ShowsAccountNames(_sources);

    /// <summary>
    /// 这一页上有没有东西会因为「服务器新入库」而换掉（<see cref="HomeLayout.CanRefresh"/>）：轮播开着，或者
    /// 至少有一排读服务器条目清单的货架勾着。都不是的时候入库核对和实时通道都不该再问服务器 —— 隐藏的行不联网。
    /// </summary>
    private bool ShowsAnything => HomeLayout.CanRefresh(_all.Select(entry => entry.Row), _banner);

    /// <summary>
    /// 设置 → 界面 → 「显示主页轮播大图」（<c>UiSettings.ShowHomeBanner</c>）。关掉的时候顶上那张大图没有：
    /// 一张幻灯片都不造（<see cref="Slides"/> 空着，带子自己就收起来了），页面就是一叠横着排的货架。
    /// <para>
    /// 每次 <see cref="BuildShelves"/> 重读，而不是 <see cref="Attach"/> 时取一次快照 —— 拖拽次序和勾选是
    /// 改完当场生效的（<c>ShellPrefs</c>），这一项和它们同一张表上的东西，「改完要重开这一页才算」读起来就是坏的。
    /// 卡片尺寸那三个数不同：它们决定卡片按多宽解码，见 <see cref="_all"/>。
    /// </para>
    /// </summary>
    private bool _banner = true;

    /// <summary>
    /// 这一次要排哪几排、什么次序、哪几排显示（<see cref="HomeLayout.Plan"/>），和它们各自那一排。
    /// 每次 <see cref="Attach"/> 和每次版面改过（<see cref="ApplyLayoutAsync"/>）都重建：拖出来的新次序要在这里落地。
    /// </summary>
    private (HomeRowPlan Row, CardShelf Shelf)[] _all = [];

    /// <summary>
    /// 矮窗档开没开：开了就是把 <see cref="LibraryShelf"/> 从 <see cref="Shelves"/> 里摘掉、让它压到轮播左下角，
    /// 摘掉之后横排里它那个位置由下面那一排补上。判定（量窗口、量货架）在 <c>HomePage</c>，这一头只管执行和记状态
    /// —— 重载重建 <see cref="Shelves"/> 之后由 <see cref="ApplyLibraryOverlay"/> 原样恢复，重载前后不跳档。
    /// </summary>
    private bool _libraryOnBanner;

    /// <summary>矮窗档现在开没开。读数用（自检的版面比对、货号摘要要说清媒体库去了哪儿）。</summary>
    internal bool LibraryOnBanner => _libraryOnBanner;

    /// <summary>
    /// 刚刚那次 <see cref="Shelves"/> 的增删是矮窗档自己搬的（<see cref="ApplyLibraryOverlay"/> 里的搬进搬出），
    /// 不是重新装货。页面据此**不排重查**。
    /// <para>
    /// 少了这一格就是自己喂自己：翻档 → 集合变化 → 页面排一次重查 → 重查又翻档。2026-09-18 两场、09-21 一场
    /// 「矮窗档来回翻」都是这个环在滚，最后那场刷了三万行日志、把界面线程吃干二十七秒（见 <c>HomePage</c> 的
    /// <c>Shelves.CollectionChanged</c>）。
    /// </para>
    /// <para>
    /// 重建货架（<see cref="BuildShelves"/> 里那次 <c>Clear</c> 与逐个 <c>Add</c>）不落在这个记号里 —— 那才是
    /// 页面该重查的「货架集合真变了」。
    /// </para>
    /// </summary>
    internal bool ShelvesChangeIsOverlay { get; private set; }

    /// <summary>
    /// 媒体库那一排（版面钥匙 <see cref="HomeLayout.Libraries"/>），装到了东西才记 —— 勾掉或者空的账号没有这一排，
    /// 矮窗档整个不参与。它和 <see cref="LibraryFlowIndex"/> 都是每次 <see cref="LoadAsync"/> 重建横排时落定的。
    /// </summary>
    internal CardShelf? LibraryShelf { get; private set; }

    /// <summary>
    /// <see cref="LibraryShelf"/> 在横排里的位置（默认摆法，不是压上档的）。压上档要回默认时按它插回去，插错了
    /// 次序就是「拖拽版面被窗口高度改写」。
    /// </summary>
    internal int LibraryFlowIndex { get; private set; } = -1;

    /// <summary>
    /// 设置 → 主页 → 「主页媒体库位置」（<c>UiSettings.HomeLibraryPlacement</c>）：媒体库那一排该压在轮播里、
    /// 还是待在轮播下面。
    /// <para>
    /// **每次问设置要，不存快照**：它和轮播那几项同一张表上的东西，改完当场生效（<c>ShellPrefs</c>），
    /// 存成快照就得等下次开这一页 —— 而那正是用户会当成「设置没生效」的样子。
    /// </para>
    /// <para>
    /// 商店版式或轮播关闭时有效位置固定在下方，保留用户给整宽版式选的偏好；其余档由
    /// <see cref="HomeFold.LibraryOnBanner"/> 结合几何定，屏上量那几样在 <c>HomePage.UpdateLibraryOverlay</c>。还没 <see cref="Attach"/> 时没有设置可问，
    /// 交回装机默认那一档。
    /// </para>
    /// </summary>
    internal Emby.HomeLibraryPlacement LibraryPlacement => _settings?.Settings.Ui is { } ui
        ? HomeFold.EffectivePlacement(ui.CarouselLayout, ui.ShowHomeBanner, ui.HomeLibraryPlacement)
        : Emby.HomeLibraryPlacement.Auto;

    /// <summary>
    /// 视图（量完几何之后）对矮窗档下的判断。开、关都走 <see cref="ApplyLibraryOverlay"/> 搬那一排；没有媒体库
    /// 那一排时开不了。
    /// </summary>
    internal void SetLibraryOverlay(bool on)
    {
        on &= LibraryPlacement != Emby.HomeLibraryPlacement.BelowCarousel;
        if (_libraryOnBanner == on) return;
        if (on && LibraryShelf is null) return;

        _libraryOnBanner = on;
        ApplyLibraryOverlay();
    }

    /// <summary>
    /// 按当前开关把媒体库那一排搬进搬出横排。重载（<see cref="LoadAsync"/> 重建 <see cref="Shelves"/>）之后也走
    /// 这一句恢复原状 —— 开着的时候重建出来的那一排立刻再摘掉，屏上不出现「先回横排再压回去」的一跳。
    /// </summary>
    private void ApplyLibraryOverlay()
    {
        if (LibraryPlacement == Emby.HomeLibraryPlacement.BelowCarousel) _libraryOnBanner = false;
        if (LibraryShelf is not { } shelf)
        {
            _libraryOnBanner = false;
            return;
        }

        // 搬的时候挂记号：这一下集合变化是翻档自己造成的，页面据此不排重查（见 ShelvesChangeIsOverlay）。
        ShelvesChangeIsOverlay = true;
        try
        {
            if (_libraryOnBanner)
            {
                if (Shelves.Contains(shelf)) Shelves.Remove(shelf);
            }
            else if (!Shelves.Contains(shelf) && LibraryFlowIndex >= 0)
            {
                Shelves.Insert(Math.Min(LibraryFlowIndex, Shelves.Count), shelf);
            }
        }
        finally
        {
            ShelvesChangeIsOverlay = false;
        }
    }

    public HomeViewModel()
    {
        LoadedCount = NotLoaded;
        Slides = [];
    }

    /// <summary>
    /// 横着排的那几排，只留装到了东西的。Only the non-empty ones, rather than all four with the
    /// empty ones collapsed: an <c>ItemsRepeater</c> still spends its <c>StackLayout</c> spacing on a
    /// collapsed item, so an account with no 接下来看 would get a blank gap where the row would be.
    /// </summary>
    public ObservableCollection<CardShelf> Shelves { get; } = [];

    /// <summary>
    /// 需求 5 的那条大图轮播（<see cref="HomeCarousel"/>）：设置里那个来源（最近添加或随机）、那一类媒体
    /// （全部、电影或剧集）的头几张，each drawn as one full-width backdrop instead of a card.
    /// 2026-09-13「轮播图改用前十个最近添加」之后继续观看不再参加，同日下午来源、媒体、张数三样进了设置。
    /// 设置里关掉轮播（<see cref="_banner"/>）时这里是空的，带子自己就收起来。
    /// <para>
    /// A whole new list per load rather than a collection edited in place. The band swaps its slides as
    /// one thing — old artwork released, index back to the first, dots rebuilt — and an
    /// <c>ObservableCollection</c> cleared and refilled would put it through that eight times in a row,
    /// once per <c>Add</c>, restarting the fade each time.
    /// </para>
    /// <para>
    /// 从前这里还挂着一个 <c>HeroFilled</c>（「顶上那块是不是一张图」，页眉和标题栏墨色的联动靠它）—— 2026-09-10
    /// 「框成卡片」之后页眉和标题栏都不再压在图上，联动删了，它跟着删。
    /// </para>
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<BannerSlide> Slides { get; set; }

    /// <summary>Which server, and how much of it is on the page.</summary>
    [ObservableProperty]
    public partial string? Subheading { get; set; }

    /// <summary>
    /// How many cards the server's own rows produced — 媒体库 excluded, because it is this account's
    /// shelf list rather than anything on it. What the self-check counts to prove real data arrived.
    /// </summary>
    [ObservableProperty]
    public partial int LoadedCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool ShowEmptyNotice { get; set; }

    public Visibility EmptyVisibility => Show(ShowEmptyNotice);

    /// <summary>
    /// Handed the shell and the three capabilities this page draws from, once per navigation to it.
    /// <para>
    /// <paramref name="settings"/> is read here and not kept: the card sizes are a snapshot per
    /// navigation, on purpose (see <see cref="_all"/>). The session and the image store are kept — every
    /// row's request goes through the one, and the carousel builds a slide per load out of the other.
    /// </para>
    /// </summary>
    internal void Attach(
        IShellActions actions,
        IReadOnlyList<EmbyItem> libraryViews,
        ISettingsService settings,
        EmbySession session,
        EmbyImageStore images,
        IUiDispatcher dispatcher)
    {
        Cancel();
        ClearRetainedContent();
        _active = true;
        _scope = images.CaptureScope();
        _sources = session.Sources.ToArray();
        _sourceTokens = BrowseSnapshotKeys.Sources(_sources);
        // 换了一趟会话，上一次那份「服务器长什么样」不再作数（连账号都可能是另一个了）。
        _watch.Clear();
        _watchReported = false;
        _realtimeDirty = false;
        _realtimeSources.Clear();
        if (_scope is not null) BrowsingPreferences.SelectIdentity(settings.Settings.Ui, _scope.Connection);
        _actions = actions;
        _libraryViews = libraryViews;
        _session = session;
        _images = images;
        _settings = settings;
        _dispatcher = dispatcher;

        // 实时通道跟着这一页走；官方最新媒体栏目没有常驻轮询兜底。
        StartRealtime();

        BuildShelves();
    }

    /// <summary>同配置成功主页只重新认领活动，不重建货架、卡片或轮播。</summary>
    internal bool TryReactivate(IShellActions actions, IReadOnlyList<EmbyItem> libraryViews,
        ISettingsService settings, EmbySession session, EmbyImageStore images, IUiDispatcher dispatcher)
    {
        var sources = session.Sources;
        var sameSources = _sources.Count == sources.Count && _sources.Count > 0
            && _sources.Select((source, index) => source.IsAvailable && sources[index].IsAvailable
                && source.Key == sources[index].Key
                && ReferenceEquals(source.UserStateOwner, sources[index].UserStateOwner)).All(same => same);
        if (_disposed || !IsReady || Busy || _retainedFingerprint is null || !sameSources
            || !ReferenceEquals(_actions, actions) || !ReferenceEquals(_settings, settings)
            || !ReferenceEquals(_session, session) || !ReferenceEquals(_images, images)
            || !ReferenceEquals(_dispatcher, dispatcher)
            || _retainedFingerprint != RetainedFingerprint(libraryViews, settings, sources))
        {
            Cancel();
            ClearRetainedContent();
            return false;
        }

        Cancel();
        _active = true;
        _scope = images.CaptureScope();
        _sources = sources;
        _sourceTokens = BrowseSnapshotKeys.Sources(sources);
        _libraryViews = libraryViews;
        _watchBusy = false;
        _watchBaseline = Task.CompletedTask;
        StartRealtime();
        SyncMoviePilotLibrary();
        SyncLibraryCovers();
        return true;
    }

    private string RetainedFingerprint(IReadOnlyList<EmbyItem> libraries, ISettingsService settings,
        IReadOnlyList<EmbySessionScope> sources) => JsonSerializer.Serialize(new
        {
            sources = sources.Select(source => new { source.Key, source.DisplayName, source.Connection.Capabilities.ProductName }),
            libraries = libraries.Select(item => new
            {
                source = item.Source?.Key,
                item.Id,
                item.Name,
                item.Type,
                item.CollectionType,
                item.RecursiveItemCount,
                item.PrimaryImageItemId,
                item.PrimaryImageTag,
                item.ImageTags,
                item.BackdropImageTags,
                item.PosterPaths,
                item.ParentLogoItemId,
                item.ParentLogoImageTag,
                item.ParentBackdropItemId,
                item.ParentBackdropImageTags,
                item.ParentThumbItemId,
                item.ParentThumbImageTag
            }),
            settings.Settings.Ui.HomeRows,
            settings.Settings.Ui.HomeLibraryEntries,
            settings.Settings.Ui.ShowHomeBanner,
            settings.Settings.Ui.CarouselSource,
            settings.Settings.Ui.CarouselMedia,
            settings.Settings.Ui.CarouselCount,
            settings.Settings.Ui.CarouselSeconds,
            settings.Settings.Ui.CarouselLayout,
            settings.Settings.Ui.HomeLibraryPlacement,
            settings.Settings.Ui.ControlBackgroundColor,
            settings.Settings.Ui.ControlBackgroundOpacity,
            settings.Settings.Ui.UseAcrylicControls,
            settings.Settings.AggregateMode,
            removed = _removed?.Count ?? 0
        });

    private void ClearRetainedContent()
    {
        _retainedFingerprint = null;
        ClearMoviePilotLibraries();
        foreach (var (_, shelf) in _all) shelf.Clear();
        Shelves.Clear();
        _settledLibraryRows.Clear();
        Slides = [];
        LibraryShelf = null;
        _libraryOnBanner = false;
        LoadedCount = NotLoaded;
        IsReady = false;
    }

    private void StartRealtime()
    {
        RestartRealtime();
        StartFnNasTasks();
    }

    /// <summary>
    /// 按设置 → 通知 →「Emby 实时库通知」（默认关闭）重挂主页实时通道。关闭时只跳过 Emby，
    /// Jellyfin 与 Plex 连接照常，且两者仍只走请求头。FnNas 任务不受此开关影响。
    /// </summary>
    private void RestartRealtime()
    {
        var visit = _visit;
        var allowEmby = _settings?.Settings.Ui.EmbyRealtimeNotifications == true;
        _embyRealtimeEnabled = allowEmby;
        _realtime.Attach(_sources, key =>
        {
            if (Volatile.Read(ref _visit) == visit) OnRealtimeLibraryChanged(key);
        }, allowEmby);
    }

    /// <summary>
    /// 「Emby 实时库通知」开关拨动后立即生效：只重挂实时通道，不重读货架。如果主页不在前台或者
    /// 档位没变就什么都不做；下一次 <see cref="Attach"/> / <see cref="TryReactivate"/> 会读到新档位。
    /// </summary>
    internal void ApplyEmbyRealtime(UiSettings ui)
    {
        if (!Live || _settings is not { } settings || !ReferenceEquals(settings.Settings.Ui, ui)) return;
        if (_embyRealtimeEnabled == ui.EmbyRealtimeNotifications) return;
        RestartRealtime();
    }

    /// <summary>由页面在 <see cref="Attach"/> 前交给本页；暖缓存命中与否都不改变它的生命周期。</summary>
    internal void UseSnapshots(BrowseSnapshotStore snapshots) => _snapshots = snapshots;

    /// <summary>由页面在 <see cref="Attach"/> 前交给本页：这一趟运行里已经删掉、不该再显示的那些条目。</summary>
    internal void UseRemovedMedia(RemovedMedia removed) => _removed = removed;

    /// <summary>
    /// 由页面在 <see cref="Attach"/> 前交给本页：这一趟运行里在「最近添加」上标成已看、不该再显示的条目。
    /// 页面被缓存回收后重建时，换进来的仍是同一个单例，隐藏状态因此跟着整个运行走。
    /// </summary>
    internal void UseWatchedHidden(HiddenWatchedMedia hidden) => _watchedHidden = hidden;

    /// <summary>这一页是先从快照上屏的；页面据此决定首读还是后台核对。</summary>
    internal bool RestoredFromCache => _restoredFromCache;

    /// <summary>
    /// 按存档里那份版面（<see cref="HomeLayout.Plan"/>）造出这一次的每一排。归一化之后的版面顺手写回设置文件 ——
    /// 服务器上新加的媒体库因此自己排到末尾、删掉的自己消失、改了名的把新名字带回去，而拖拽那张表读的就是这一份。
    /// </summary>
    private void BuildShelves()
    {
        if (_images is not { } images || !Live) return;

        _refresh.Invalidate();
        _settledLibraryRows.Clear();
        var ui = _settings?.Settings.Ui;

        // 轮播图开着时「媒体库」那一排固定在第一位（2026-10-31 用户令）：它的落点由「主页媒体库位置」和窗口
        // 高度决定，次序表里排第几对屏上没有影响。这一档和下面的 _banner 是同一个开关，先读再排。
        _banner = ui?.ShowHomeBanner ?? true;
        var savedPlan = HomeLayout.Plan(ui?.HomeRows, _libraryViews, _banner);

        if (ui is not null && !HomeLayout.Same(ui.HomeRows, savedPlan))
        {
            ui.HomeRows = HomeLayout.Save(savedPlan);
            _settings?.Save();
        }

        // 存档保留切走或离线来源的顺序，但当前主页只造在线来源的货架，不能把隐藏记录变成空排。
        // 聚合模式开着时「接下来看」整排不排（见 HomeLayout.ForSources），勾选状态留在存档里。
        var plan = HomeLayout.ForSources(savedPlan, _sources.Where(source => source.IsAvailable).Select(source => source.Key),
            aggregateMode: _settings?.Settings.AggregateMode == true);

        // 继续观看、媒体库、接下来看走 16:9 的宽卡（那三排讲的是「你在看的那一格画面」）；每个媒体库自己那一排
        // 走海报 —— 一整排新片的封面比一整排剧照读得快。媒体库那一排不上角标：一个库没有「已看」。
        // 媒体库现在也是横着排的普通一排（2026-09-08「移除轮播图右边的媒体库」之后，右边那一列没了），站在页面
        // 自己的纸上、走主题的墨（OnScrim 默认关）。点它的卡进库 —— 顶部标签栏删掉之后，这一排就是进各媒体库的入口。
        // 媒体库那一排比别的宽卡窄一档（2026-09-13「参考上图缩小媒体库图标的大小」，比例记在
        // CardSize.LibraryWidth 上）：一排「进哪座库」的入口格子，不需要剧照那么大。形状和宽度从一个 switch
        // 里出，两边分头写就会有一天各说各话。
        // 继续观看 / 接下来看 那一档 2026-09-14 从 CardSize.WideWidth(300) 收到 CardSize.HomeWideWidth(256)
        // （「缩小首页中的媒体库卡片和继续观看卡片，调整其尺寸使其更紧凑，同时保持布局对齐、间距协调以及各屏幕
        // 尺寸下的响应式显示效果」）—— 主页单独一档，不动 WideWidth，详情页的 更多单集 和媒体库网格那两处照旧。
        // **继续观看 2026-11-13 起先要剧集那一层的缩略图**（用户令「主页继续观看那一列改用缩略图」）：那一排
        // 全是单集，而单集自己只有一张从视频里截的剧照，缩略图挂在剧那一层（判据在 HomeLayout.WantsShowThumb，
        // 卡片怎么接在 CardItem.preferShowThumb）。接下来看不动。
        // **音乐库那一排 2026-11-18 起是方形专辑卡**（用户令「在主页新增 最近添加·音乐 / 最近添加·飞牛音乐
        // 媒体库列表」）：专辑封面是 1:1，和音乐墙同一形状，套进 2:3 会上下裁掉。判据与行高都在 NewShelf 里。
        _all = [.. plan.Select(row => (row, NewShelf(row, images)))];
        RefreshSnapshotKey();
    }

    /// <summary>
    /// 按版面造一排货架。形状、角标、标题前缀和去处都在这里定 —— 主页初次装货（<see cref="BuildShelves"/>）
    /// 与飞牛的目录重读（<see cref="RefreshFnNasDirectoryAsync"/>）共用同一份，两处各写一套就会出现
    /// 「目录刷新之后音乐那一排变回竖卡」。
    /// </summary>
    private CardShelf NewShelf(HomeRowPlan row, EmbyImageStore images)
    {
        var library = _libraryViews.FirstOrDefault(candidate => HomeLayout.LibraryKey(candidate) == row.Key);
        var music = IsMusicRow(row.Key);
        var (wide, width) = row.Key switch
        {
            HomeLayout.Libraries => (true, CardSize.LibraryWidth),
            HomeLayout.Resume or HomeLayout.NextUp => (true, CardSize.HomeWideWidth),
            _ => (false, CardSize.PosterWidth)
        };
        var badges = row.Key != HomeLayout.Libraries && !music;

        // 多账号时这一排属于哪个账号要写在标题前面；媒体库那几排各自带着自己的来源。固定排没有来源，
        // Prefix 原样交回标题。
        var source = library?.Source;

        // 这一排点进哪儿由版面说了算（HomeLayout.TargetOf）：库那几排认库，继续观看 / 接下来看各有
        // 自己的一页，详情页造出来的那些排是 None —— 牌子右端跟不跟大于号就看它。2026-09-14 之前这里
        // 只递一个库 id，于是那两排没有 id、牌子一直是死的。
        return new CardShelf(
            SourceCaption.Prefix(row.Title, source, ShowAccountNames), images, width, wide, badges,
            HomeLayout.LibraryId(row.Key), HomeLayout.TargetOf(row.Key),
            sourceLine: row.Key == HomeLayout.Resume && ShowAccountNames,
            preferShowThumb: HomeLayout.WantsShowThumb(row.Key),
            aspect: music ? 1 : null)
        {
            HomeKey = row.Key,
            Source = source,
            // 设置 → 主页的「拖动封面翻页」：每一排都按这个开关，改完由 ApplyDragPaging 当场补到已建的排上。
            DragPaging = _settings?.Settings.Ui.HomeDragPaging == true
        };
    }

    /// <summary>
    /// 「拖动封面翻页」拨过之后，把新档交给已经建好的每一排。只换开关、不重读数据 ——
    /// 这一项不影响取数和版式，没必要为它重排整页。
    /// </summary>
    internal void ApplyDragPaging(UiSettings ui)
    {
        if (!Live || _settings is not { } settings || !ReferenceEquals(settings.Settings.Ui, ui)) return;
        foreach (var (_, shelf) in _all) shelf.DragPaging = ui.HomeDragPaging;
    }

    /// <summary>
    /// 这一排是不是音乐库的「最近添加」。音乐库 2026-11-18 起排进主页（见 <see cref="HomeLayout.Plan"/>）：
    /// 卡片是方形专辑封面，取数走 <see cref="HomeLatest.MusicQuery"/>，不再过 <see cref="WithoutMusic"/> 那道滤网。
    /// </summary>
    private bool IsMusicRow(string key) =>
        _libraryViews.Any(library => HomeLayout.LibraryKey(library) == key
            && MusicCatalog.IsLibrary(library.CollectionType));

    private void RefreshSnapshotKey()
    {
        if (_snapshots is null || _settings is null || _sourceTokens.Count == 0)
        {
            _snapshotKey = null;
            return;
        }

        _snapshotKey = BrowseSnapshotKeys.Home(
            _sourceTokens,
            _libraryViews,
            [.. _all.Select(entry => (entry.Row.Key, entry.Row.Visible))],
            _settings.Settings.Ui,
            _settings.Settings.AggregateMode == true);
    }

    /// <summary>
    /// 版面改过了（拖拽排序、或者勾掉了一排）：重建每一排再读一遍。设置窗口那一头改完喊一声
    /// （<c>ShellPrefs</c>），主页这一头照这句话重排 ——「改完要重启才算」的设置读起来就是坏的。
    /// </summary>
    internal Task ApplyLayoutAsync()
    {
        _retainedFingerprint = null;
        BuildShelves();
        return LoadAsync();
    }

    private IReadOnlyList<EmbyItem> LibraryEntryItems() =>
        HomeLibraryLayout.VisibleItems(_settings?.Settings.Ui.HomeLibraryEntries, _libraryViews);

    internal void ApplyLibraryEntries(UiSettings ui)
    {
        if (!Live || _settings is not { } settings || !ReferenceEquals(settings.Settings.Ui, ui)) return;
        var (row, shelf) = _all.FirstOrDefault(entry => entry.Row.Key == HomeLayout.Libraries);
        if (!row.Visible || shelf is null) return;

        shelf.Apply(LibraryEntryItems(), ShelfSubtitle(row.Key), ShelfTitle(row.Key));
        PublishShelves();
        if (IsReady && !Busy) ShowEmptyNotice = Shelves.Count == 0 && LibraryShelf is null;
        if (_retainedFingerprint is not null) _retainedFingerprint = RetainedFingerprint(_libraryViews, settings, _sources);
    }

    /// <summary>
    /// 同一身份、同一版面和轮播配置下，先用上次的条目把货架摆出来。命中时页面立即可读，网络检查交给
    /// <see cref="BackgroundRefreshAsync"/>；未命中照旧首读。
    /// <para>
    /// 只复用条目 DTO：卡片在这里按当前设置重新造，封面走磁盘与解码缓存。旧页面、旧卡片和旧位图都不跨页保留。
    /// </para>
    /// </summary>
    internal bool RestoreSnapshot()
    {
        var timing = NavigationTiming.Capture();
        if (timing is null) return RestoreSnapshotCore();
        timing.Mark("home-restore-begin");
        try { return RestoreSnapshotCore(); }
        finally { timing.Mark("home-restore-end", _all.Sum(entry => entry.Shelf.Cards.Count)); }
    }

    private bool RestoreSnapshotCore()
    {
        _restoredFromCache = false;
        if (_snapshots is null || _snapshotKey is null || _images is null || !Live) return false;
        if (!_snapshots.TryGetHome(_snapshotKey, _sourceTokens, out var snapshot)) return false;

        var timing = NavigationTiming.Capture();
        timing?.Mark("home-cards-begin");
        foreach (var (row, shelf) in _all)
        {
            if (row.Key == HomeLayout.Libraries && row.Visible)
            {
                // 库列表已经随导航拿到，按本次偏好摆放，不让缓存里的旧次序或勾选覆盖它。
                shelf.Apply(LibraryEntryItems(), ShelfSubtitle(row.Key), ShelfTitle(row.Key));
                continue;
            }
            if (!row.Visible || snapshot.Rows.FirstOrDefault(entry => entry.Key == row.Key) is not { } cached)
            {
                shelf.Clear();
                continue;
            }

            shelf.Apply(Visible(row.Key, cached.Items), ShelfSubtitle(row.Key), ShelfTitle(row.Key));
            shelf.NoteOverride = cached.Note;
            if (HomeLayout.LibraryId(row.Key) is not null) _settledLibraryRows.Add(row.Key);
        }
        timing?.Mark("home-cards-end", _all.Sum(entry => entry.Shelf.Cards.Count));

        timing?.Mark("home-slides-begin");
        Slides = snapshot.Banner
            ? [.. Shown(snapshot.SlideItems).Select(item => new BannerSlide(item, _images))]
            : [];
        timing?.Mark("home-slides-end", Slides.Count);
        PublishShelves();
        LoadedCount = snapshot.LoadedCount;
        Subheading = snapshot.Subheading;
        ShowEmptyNotice = Shelves.Count == 0;
        IsReady = true;
        _restoredFromCache = true;

        Log.Info(Category, $"暖缓存命中：{Shelves.Count} 排、{LoadedCount} 项");
        return true;
    }

    /// <summary>暖缓存上屏后的后台核对；不写加载状态，失败保留当前内容。</summary>
    internal Task BackgroundRefreshAsync()
    {
        if (!Live) return Task.CompletedTask;
        var visit = _visit;
        var operation = ++_watchOperation;
        _watchBusy = true;
        _quietLoad = true;
        var loading = LoadAsync();
        // LoadAsync 在第一个 await 之前已经把 quiet 读进局部变量；这里马上复位，
        // 之后手动刷新或通知核对都不会被误当成后台核对。
        _quietLoad = false;
        return CompleteAsync(loading);

        async Task CompleteAsync(Task inner)
        {
            try { await inner; }
            finally
            {
                if (visit == _visit && operation == _watchOperation)
                {
                    _watchBusy = false;
                    ScheduleRealtime();
                }
            }
        }
    }

    private void CaptureSnapshot()
    {
        if (_snapshots is null || _snapshotKey is null || !_active || !IsReady || _all.Length == 0) return;

        _snapshots.StoreHome(_snapshotKey, _sourceTokens, new HomeSnapshot
        {
            Rows = [.. _all.Where(entry => entry.Row.Visible && entry.Row.Key != HomeLayout.Libraries).Select(entry => new HomeRowSnapshot(
                entry.Row.Key, [.. entry.Shelf.Cards.Where(card => !card.IsNavigation).Select(card => card.Item)], entry.Shelf.NoteOverride))],
            SlideItems = [.. Slides.Select(slide => slide.Item)],
            LoadedCount = LoadedCount,
            Subheading = Subheading,
            Banner = _banner
        });
    }

    private Func<EmbyItem, string?>? ShelfSubtitle(string key) => key switch
    {
        HomeLayout.Libraries => _ => "",
        HomeLayout.Resume => HomeResumeText.Subtitle,
        HomeLayout.NextUp => item => HomeNextUpText.Subtitle(item, SourceKind(item)),
        // 专辑卡的第二行和音乐墙一样写艺术家；专辑名已经在标题那一行。
        _ => IsMusicRow(key) ? (Func<EmbyItem, string?>)(item => MusicCatalog.WallSubtitle(item)) : null
    };

    private Func<EmbyItem, string?>? ShelfTitle(string key) => key switch
    {
        HomeLayout.Libraries => item => SourceCaption.Prefix(item.Name, item.Source, ShowAccountNames),
        HomeLayout.Resume => HomeResumeText.Title,
        HomeLayout.NextUp => item => HomeNextUpText.Title(item, SourceKind(item)),
        _ => null
    };

    private static MediaServerKind SourceKind(EmbyItem item) =>
        item.Source?.Connection.ServerKind ?? MediaServerKind.Emby;

    /// <summary>
    /// 装到了东西的排一律横着排，并把矮窗档那一排按当前开关搬进搬出。重载和暖恢复共用这一段，
    /// 两边各写一份就会出现「缓存恢复后媒体库没有压上轮播」。
    /// </summary>
    private void PublishShelves()
    {
        // 迟到的刷新也按此刻有效版式发布，不能沿用切到商店前压在主卡上的状态。
        if (LibraryPlacement == Emby.HomeLibraryPlacement.BelowCarousel) _libraryOnBanner = false;
        SyncMoviePilotLibrary();
        PublishShelfLayout();
    }

    private void PublishShelfLayout()
    {
        SyncLibraryCovers();
        var timing = NavigationTiming.Capture();
        timing?.Mark("home-shelves-begin");
        var visibleShelves = _all.Where(entry => entry.Row.Visible && entry.Shelf.Cards.Count > 0)
            .Select(entry => entry.Shelf).ToList();
        LibraryShelf = visibleShelves.FirstOrDefault(shelf => shelf.HomeKey == HomeLayout.Libraries);
        LibraryFlowIndex = LibraryShelf is { } libraryShelf ? visibleShelves.IndexOf(libraryShelf) : -1;
        if (LibraryShelf is null) _libraryOnBanner = false;
        else if (_libraryOnBanner) visibleShelves.Remove(LibraryShelf);

        // 保留原有行容器与位置：Clear/Add 会让页面每一声集合通知都重新计算混排并拆装所有货架。
        UpcomingListDiff.Apply(Shelves, visibleShelves);
        timing?.Mark("home-shelves-end", Shelves.Count);
    }

    private new bool IsCurrent(CancellationToken token) => Live && base.IsCurrent(token);

    public override Task ReloadAsync() => LoadAsync();

    /// <summary>
    /// 服务器已经删掉、但这一页手里还留着的那一件：把它的卡从每一排和轮播里摘掉。
    /// <para>
    /// 光重读整页不够：Emby 的元数据可能还没随文件一起消失，重读会把它原样带回来；这一手保证已经删掉的
    /// 条目在刷新完成之前也不会重新出现（用户令 2026-10-31）。真正的离场动画在页面那一头
    /// （<c>HomePage.RemoveAsync</c>），三个删除入口共用。
    /// </para>
    /// </summary>
    internal void Remove(EmbyItem removed)
    {
        // 记住发生在判据之前：服务器那边文件已经没了，这一页留在不在都不影响「以后不要再显示」。
        Remember(removed);
        if (!Live) return;
        RemoveItem(removed);
    }

    /// <summary>把这一件记成「本次运行里已经删掉」，之后每一次重读和暖缓存恢复都不再显示它。</summary>
    internal void Remember(EmbyItem removed) => _removed?.Remember(removed);

    /// <summary>
    /// 这一件在屏上还占着哪几张卡（同一排最多一张，跨排可能各有一张）。页面照它找元素做离场动画，
    /// 再交给 <see cref="Remove(EmbyItem)"/> 真正摘掉。
    /// </summary>
    internal IReadOnlyList<CardItem> CardsOf(EmbyItem removed) =>
        [.. _all.SelectMany(entry => entry.Shelf.Cards).Where(card => RemovedMedia.Covers(removed, card.Item))];

    private void RemoveItem(EmbyItem removed)
    {
        base.Cancel();
        bool Deleted(EmbyItem item) => RemovedMedia.Covers(removed, item);
        var removedAny = false;
        foreach (var (_, shelf) in _all)
        {
            foreach (var card in shelf.Cards.Where(card => Deleted(card.Item)).ToArray())
            {
                card.AbandonPoster();
                shelf.Cards.Remove(card);
                removedAny = true;
            }
        }
        if (Slides.Any(slide => Deleted(slide.Item)))
        {
            Slides = Slides.Where(slide => !Deleted(slide.Item)).ToArray();
            removedAny = true;
        }
        if (!removedAny) return;
        ReconcileRows();
        IsReady = true;
    }

    /// <summary>
    /// 主页「继续观看」那一排的一张卡被标成已看之后，把那一格收拾干净 —— 单集换成本剧的下一集，电影、以及
    /// 没有下一集的单集一律撤掉（用户令 2026-10-15「主页的继续观看标记已看之后要自动切换为下一集，如果没有下一集
    /// 或者是电影标记已看后要移出继续观看」）。
    /// </summary>
    /// <remarks>
    /// 两件事分开办：「继续观看」那一排里这一件换成下一集或撤掉；「最近添加」那几排（每个媒体库自己那一排）
    /// 把这一件撤下并记住，本次运行里不再回来（后者见 <see cref="HideFromRecent"/>）。接下来看、媒体库与轮播
    /// 不跟着动。
    /// <para>
    /// 不重读整排、也不走整页重读：服务器那条 Resume 接口只认「有没有播放进度」，标记已看之后那一集从清单里消失
    /// 是对的，可下一集没有播放进度、它不会给 —— 「切换为下一集」得自己问（<see cref="ResumeSlot"/>，服务器那条
    /// <c>Shows/NextUp</c> 缩到这一部剧上）。重读整页换不来下一集，却要重建一页海报和轮播。
    /// </para>
    /// </remarks>
    internal void MarkedWatched(CardItem card) => _ = AfterWatchedAsync(card);

    private async Task AfterWatchedAsync(CardItem card)
    {
        if (!Live || card.Scope is not { IsAvailable: true } scope) return;
        if (!card.IsCurrent || !card.Watched) return;

        // 最近添加那几排：先撤下这一件，重读时也不再带回来。它和继续观看那一格是两回事，两条路都走。
        HideFromRecent(card);

        if (ResumeShelf() is not { } shelf) return;
        // The command may come from another shelf's DTO for this same item. Its confirmed state
        // has already been published; the resume representation owns the slot to update.
        var resumeCard = shelf.Cards.FirstOrDefault(candidate => candidate.IsCurrent
            && ReferenceEquals(candidate.Scope?.UserStateOwner, scope.UserStateOwner)
            && candidate.Item.IdentityKey == card.Item.IdentityKey);
        if (resumeCard is null || !resumeCard.Watched) return;
        card = resumeCard;

        var watched = card.Item;
        var visit = _visit;
        var watchedRevision = card.WatchedRevision;

        // 下一集先问回来再动屏：问的这段时间那张卡还在原处（它已经带上已看的对勾了），回来才一次换掉 ——
        // 先撤后插会让那一排空着闪一下。问不出来（最后一集、断线、离页）都按「没有下一集」办。
        var next = ResumeRow.WantsNext(watched)
            ? await ResumeSlot.NextEpisodeAsync(scope, watched, Category).ConfigureAwait(true)
            : null;

        // 这一趟往返里页面可能已经走了、或者换了账号：那就一个字都别动。
        if (visit != _visit || !Live || !card.IsCurrent || !shelf.Cards.Contains(card)
            || card.WatchedRevision != watchedRevision || !card.Watched) return;

        var slot = ResumeSlot.Apply(shelf.Cards, card, next, shelf.NewCard);
        Log.Info(Category, slot is null
            ? $"「{watched.Name}」标记已看，从继续观看撤下"
            : $"「{watched.Name}」标记已看，那一格换成「{slot.Name}」");

        ReconcileRows();
    }

    /// <summary>
    /// 「最近添加」那几排（每个媒体库自己那一排）：一条被手动标成已看之后，从每一排撤下同一件，并记进
    /// <see cref="HiddenWatchedMedia"/>，之后这次运行里的重读与暖缓存也不再把它带回来（用户令 2026-11-17
    /// 「在主页的最近添加 点击标记为已观看之后，要自动隐藏」）。
    /// <para>
    /// 只认这一件本身（来源 + Id），不动它的季或单集：这里说的是「这张卡标了已看」，不是删除。继续观看、
    /// 接下来看与轮播不归这一条管 —— 继续观看那一格由 <see cref="AfterWatchedAsync"/> 的下一集逻辑处理。
    /// </para>
    /// </summary>
    private void HideFromRecent(CardItem card)
    {
        _watchedHidden?.Remember(card.Item);
        var identity = card.Item.IdentityKey;
        var removed = false;
        foreach (var (row, shelf) in _all)
        {
            if (HomeLayout.LibraryId(row.Key) is null) continue;
            foreach (var candidate in shelf.Cards
                .Where(held => string.Equals(held.Item.IdentityKey, identity, StringComparison.Ordinal)).ToArray())
            {
                candidate.AbandonPoster();
                shelf.Cards.Remove(candidate);
                removed = true;
            }
        }
        if (!removed) return;
        Log.Info(Category, $"「{card.Item.Name}」标记已看，从最近添加撤下");
        ReconcileRows();
    }

    /// <summary>「继续观看」那一排；勾掉了、或者这个账号一条都没有时是 null。</summary>
    private CardShelf? ResumeShelf() =>
        _all.FirstOrDefault(entry => entry.Row.Key == HomeLayout.Resume).Shelf;

    /// <summary>
    /// 某一排的卡片增减过之后的账：装载数、空态，以及空掉的那几排从横排里收起来（装到了东西才排，见
    /// <see cref="LoadAsync"/>）。删除和「标记已看之后那一格撤掉」共用这一份。
    /// </summary>
    private void ReconcileRows()
    {
        foreach (var (_, shelf) in _all)
        {
            if (shelf.Cards.Count == 0) Shelves.Remove(shelf);
        }

        if (LibraryFlowIndex >= 0)
            LibraryFlowIndex = _all.TakeWhile(entry => entry.Row.Key != HomeLayout.Libraries)
                .Count(entry => entry.Row.Visible && entry.Shelf.Cards.Count > 0);
        LoadedCount = _all.Where(entry => entry.Row.Key != HomeLayout.Libraries).Sum(entry => entry.Shelf.Cards.Count);
        ShowEmptyNotice = Shelves.Count == 0;
    }

    /// <summary>播放只改变观看状态，不重建轮播，以免返回时丢掉已解码背景并重置轮播位置。</summary>
    internal Task RefreshPlaybackAsync() => LoadAsync(refreshSlides: false);

    /// <summary>
    /// 收到通知后核对新入库（见 <see cref="LibraryWatch"/>）：有新内容才整页重读一遍，货架和
    /// 轮播一起换；没变化就什么都不动。
    /// <para>
    /// 用户令（2026-10-16）「有新媒体入库时主页不会自动刷新」：从别的页面返回时这一页本来就会重读一次
    /// （<c>ShellPage.RefreshActive</c>），缺的正是「就停在这一页上」那一档 —— 主页只在导航进来时读一次，
    /// 之后服务器新入库的内容不会自己出现。
    /// </para>
    /// <para>
    /// 这一趟只问「最新的一批变没变」（每个来源一次）。真变了才走 <see cref="LoadAsync"/>，
    /// 和用户自己按刷新、从别的页面返回时走的
    /// 是同一条路（含轮播，用户 2026-10-16 选定「货架+轮播一起更新」）。
    /// </para>
    /// <para>
    /// 正在读取或基线未完成时保留通知，完成后再执行；离页后不再请求。
    /// </para>
    /// </summary>
    internal async Task AutoRefreshAsync()
    {
        if (!Live || _session is null || _actions is null || _all.Length == 0) return;
        if (Busy || _watchBusy || _directoryBusy || !_watchBaseline.IsCompleted) return;

        // 空页面（全不勾、轮播也关着）没有东西可换：这一拍连那一句「变了没有」都不问。
        if (!ShowsAnything) return;

        _watchBusy = true;
        var visit = _visit;
        var operation = ++_watchOperation;
        try
        {
            if (await ProbeStampsAsync(CancellationToken.None).ConfigureAwait(true) is not { } stamps) return;
            if (visit != _visit || !Live) return;

            var changed = _watch.Changed(stamps);
            if (changed.Count == 0) return;

            // 先记下新的一批再重读：重读那一趟自己也会记一遍，但万一它读不成（比如最新那一条接口刚好抽风），
            // 避免同一批连续通知反复触发相同变化。
            _watch.Reset(stamps);
            Log.Info(Category, $"入库核对：{string.Join('、', changed.Select(SourceName))} 内容变化，重读主页");
            await LoadAsync().ConfigureAwait(true);
        }
        finally
        {
            if (visit == _visit && operation == _watchOperation)
            {
                _watchBusy = false;
                ScheduleRealtime();
            }
        }
    }

    /// <summary>
    /// 实时通道报上来了：服务器说某个来源上有库变更（<c>LibraryChanged</c>）。
    /// <para>
    /// **不直接重读**，只立脏位、排一拍，由 <see cref="PumpRealtimeAsync"/> 统一消费。理由见
    /// <see cref="_realtimeDirty"/>：一次库变更常连着推好几条，直接重读会把整页海报拆装好几遍。
    /// </para>
    /// <para>
    /// 这一句可能在任意线程上被叫到（通道的循环跑在线程池上），所以脏位和集合只做最轻的写、不碰 UI：
    /// 真正读 UI 的那一步在 <see cref="PumpRealtimeAsync"/> 里，它已经回到了这一页的同步上下文。
    /// </para>
    /// </summary>
    private void OnRealtimeLibraryChanged(string sourceKey)
    {
        var visit = Volatile.Read(ref _visit);
        lock (_realtimeSources)
        {
            if (!_active || visit != _visit) return;
            _realtimeDirty = true;
            if (sourceKey.Length > 0) _realtimeSources.Add(sourceKey);
        }
        ScheduleRealtime();
    }

    private void ScheduleRealtime()
    {
        var visit = Volatile.Read(ref _visit);
        lock (_realtimeSources)
        {
            if (!_active || visit != _visit || !_realtimeDirty || _realtimeScheduled) return;
            _realtimeScheduled = true;
        }
        // 读取尚未完成时只保留脏位；对应读取完成后会再次排队，不借定时器补漏。
        if (_dispatcher?.Post(() =>
            {
                if (visit == _visit && Live) _ = PumpRealtimeAsync();
            }) != true) ClearRealtimeScheduled(visit);
    }

    /// <summary>
    /// 把攒下的实时通知折成一趟核对。<see cref="AutoRefreshAsync"/> 本来就是「问一句变了没有、真变了才重读」，
    /// 没有定时兜底；忙碌期间保留脏位，由读取完成重新唤醒。
    /// </summary>
    private async Task PumpRealtimeAsync()
    {
        var visit = _visit;
        string[] sources;
        string[] directories;
        lock (_realtimeSources)
        {
            if (!_realtimeDirty) { _realtimeScheduled = false; return; }
            if (!Live || Busy || _watchBusy || _directoryBusy || !_watchBaseline.IsCompleted)
            {
                _realtimeScheduled = false;
                return;
            }
            _realtimeDirty = false;
            directories = [.. _directorySources];
            _directorySources.Clear();
            // 目录刷新要 await；这期间媒体通知仍保留在集合里，不能被新的首读基线吸收。
            sources = directories.Length == 0 ? [.. _realtimeSources] : [];
            if (directories.Length == 0) _realtimeSources.Clear();
            else _realtimeDirty = _realtimeSources.Count > 0;
            _realtimeScheduled = false;
        }

        if (sources.Length > 0)
            Log.Info(Category, $"实时通道：{string.Join('、', sources.Select(SourceName))} 有库变更，核对一次");

        foreach (var source in directories)
        {
            if (visit != _visit || !Live) return;
            await RefreshFnNasDirectoryAsync(source).ConfigureAwait(true);
        }
        if (visit != _visit || !Live) return;
        if (directories.Length > 0) { ScheduleRealtime(); return; }
        if (sources.Length > 0) await AutoRefreshAsync().ConfigureAwait(true);
    }

    protected override void BusyChanged()
    {
        base.BusyChanged();
        if (!Busy) ScheduleRealtime();
    }

    /// <summary>把这一拍交出去失败之后把「已排」放回去，否则下一批通知会被那一格挡住、再也排不上。</summary>
    private void ClearRealtimeScheduled(long visit)
    {
        lock (_realtimeSources)
            if (visit == _visit) _realtimeScheduled = false;
    }

    /// <summary>
    /// 每个来源此刻最新的一批入库，折成一行字（<see cref="LibraryWatch.Stamp"/>）。
    /// <para>
    /// 读不出来的来源**不放进结果里**：调用方拿它和上一次的读数比，缺了一个来源会被读成「变了」，那正是多账号
    /// 聚合时把失败误判为删除的来源（见 <see cref="LibraryWatch"/>）。这一趟失败也不弹提示条 —— 用户没让做什么
    /// 事，一个后台的例行问询不该在屏上留一条红 —— 只记日志，而且同一场故障只记一条（<see cref="_watchReported"/>）。
    /// </para>
    /// </summary>
    private async Task<Dictionary<string, string>?> ProbeStampsAsync(CancellationToken token,
        IReadOnlyDictionary<string, string>? carouselStamps = null)
    {
        var visit = _visit;
        var sources = _sources.Where(scope => scope.IsAvailable && scope.Connection.Capabilities.SupportsRealtimeEvents).ToArray();
        if (sources.Length == 0) return null;

        async Task<(string Key, string? Stamp, Exception? Error)> ReadAsync(EmbySessionScope scope)
        {
            try
            {
                async Task<string> LatestStampAsync(int limit, string? types = null)
                {
                    var items = await scope.ExecuteAsync((client, ct) =>
                        client.GetLatestAsync(null, limit, ct, types), token).ConfigureAwait(true);
                    return LibraryWatch.Stamp(items.Take(LatestSize));
                }

                if (_watchCarouselLimit is not { } limit)
                    return (scope.Key, await LatestStampAsync(LatestSize).ConfigureAwait(true), null);

                var watchesMusic = _libraryViews.Any(library => (library.Source ?? _scope)?.Key == scope.Key
                    && HomeLatest.UsesMusicQuery(library) && Visible(HomeLayout.LibraryKey(library)));
                string stamp;
                if (carouselStamps is null)
                    stamp = await LatestStampAsync(limit, string.Join(',', HomeCarousel.LatestTypes(CarouselMediaType.All))).ConfigureAwait(true);
                else if (!carouselStamps.TryGetValue(scope.Key, out stamp!))
                    return (scope.Key, null, null);

                // 影视指纹复用轮播结果；同一来源还有音乐货架时也核对全库，专辑入库仍能触发刷新。
                if (watchesMusic) stamp += "\u001e" + await LatestStampAsync(LatestSize).ConfigureAwait(true);
                return (scope.Key, stamp, null);
            }
            catch (Exception error)
            {
                return (scope.Key, null, error);
            }
        }

        var results = await Task.WhenAll(sources.Select(ReadAsync)).ConfigureAwait(true);
        if (visit != _visit || !Live) return null;

        var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
        Exception? failure = null;

        foreach (var result in results)
        {
            if (result.Stamp is { } stamp) stamps[result.Key] = stamp;
            else if (result.Error is not OperationCanceledException) failure ??= result.Error;
        }

        if (failure is null)
        {
            _watchReported = false;
        }
        else if (!_watchReported)
        {
            _watchReported = true;
            Log.Warn(Category, "通知核对服务器最新入库失败，这一趟按没有变化处理（同一场故障只记这一条）", failure);
        }

        return stamps.Count > 0 ? stamps : null;
    }

    /// <summary>一个来源的显示名（日志用）；认不出来就照钥匙报。</summary>
    private string SourceName(string key) =>
        _sources.FirstOrDefault(scope => scope.Key == key)?.DisplayName ?? key;

    /// <summary>
    /// 一排在这一趟里的读取状态：按来源分片，每一片到达就按现有的轮流规则合并。不是每一排都真有多个来源 ——
    /// 媒体库自己的那几排各只有一个，媒体库那一排没有请求（<see cref="Parts"/> 为空）。
    /// </summary>
    private sealed class RowRead(HomeRowPlan row, CardShelf shelf, int sources)
    {
        public HomeRowPlan Row { get; } = row;
        public CardShelf Shelf { get; } = shelf;
        public List<EmbyItem>?[] Parts { get; } = new List<EmbyItem>?[sources];
        public int Remaining { get; set; } = sources;

        /// <summary>「接下来看」各来源回包里的 <c>TotalRecordCount</c> 之和；别的排不用。</summary>
        public int Total { get; set; }

        public bool Complete => Remaining == 0;
    }

    /// <summary>
    /// 按各来源轮流取一项连成一排 —— 和 <see cref="FetchAsync"/> 一直是同一条规则，只是现在可以在来源还没到齐时
    /// 先拿已到的几片算一遍。没到的片按空表算；最后一片到达后的结果与整排等齐时完全一致。
    /// </summary>
    private static List<EmbyItem> MergeParts(IReadOnlyList<List<EmbyItem>?> parts)
    {
        var longest = 0;
        foreach (var part in parts)
            if (part is { Count: > 0 }) longest = Math.Max(longest, part.Count);

        var items = new List<EmbyItem>();
        for (var index = 0; index < longest; index++)
            foreach (var part in parts)
                if (part is { Count: > 0 } && index < part.Count) items.Add(part[index]);

        return items;
    }

    private async Task LoadAsync(bool refreshSlides = true)
    {
        var quiet = _quietLoad;
        if (!Live || _session is null || _actions is null || _all.Length == 0) return;
        CancelResumeReads();
        _readingResume = null;
        _directoryVersion++;
        if (!quiet) _retainedFingerprint = null;

        var token = quiet ? BeginBackgroundLoad() : BeginLoad();
        _backgroundLoad = quiet;
        _backgroundFailures = 0;
        _backgroundFatal = null;
        var refreshVersion = _refresh.Begin();
        refreshSlides = _refresh.NeedsSlides(refreshSlides);
        if (!quiet) Subheading = UiText.Translate("正在读取…");

        // 每一排这一趟的读取状态。各排、各来源的请求照旧一起发出去；新的地方在于不再等所有请求齐了才
        // 统一落屏 —— 哪一片先回来，就先把这一排按现有轮流合并规则重算一遍。
        var loads = new List<RowRead>(_all.Length);
        var loadsByKey = new Dictionary<string, RowRead>(StringComparer.Ordinal);
        var pending = new List<Task>();

        RowRead Track(HomeRowPlan row, CardShelf shelf, int sourcesCount)
        {
            var load = new RowRead(row, shelf, sourcesCount);
            loads.Add(load);
            loadsByKey[row.Key] = load;
            return load;
        }

        // 一排装什么由它那把钥匙说，不再是「数组第几个」—— 次序现在是用户拖出来的，位置说明不了任何事。
        // 轮播不在这张表里：它认的是 latest 那一次请求，跟这几排谁勾谁不勾、拖成什么次序都没有关系。
        // 这一趟运行里已经删掉的条目不进屏：服务器元数据要等下一次扫描才消失，重读仍会带回来（见 RemovedMedia）。
        // 逐片回填也走这里，所以删掉一件之后，任何一片迟到的结果都不会把它重新摆回货架。
        // 音乐库那一排不过 WithoutMusic：它装的本来就是专辑（查询侧已经限定 MusicAlbum）。
        IReadOnlyList<EmbyItem> ItemsOf(RowRead load) =>
            load.Row.Key == HomeLayout.Libraries ? LibraryEntryItems()
            : IsMusicRow(load.Row.Key) ? Visible(load.Row.Key, MergeParts(load.Parts))
            : WithoutMusic(Visible(load.Row.Key, MergeParts(load.Parts)));

        IReadOnlyList<EmbyItem> Items(string key) =>
            loadsByKey.TryGetValue(key, out var load) ? ItemsOf(load) : [];

        // 库排的读数用库的总条目数，不是货架张数 —— 货架上限 24，牌子上写「24 项」会被读成
        // 「库里只有 24 项」。飞牛读 mediadb/sum（见 FnNasMediaAdapter.GetViewsAsync）；Emby／Jellyfin 读
        // 本趟问回来的 TotalRecordCount（见 LibraryTotal 与 FetchTotalAsync）。两边都读不出来时退回卡片张数。
        string? LibraryNote(string key)
        {
            if (HomeLayout.LibraryId(key) is not { Length: > 0 }) return null;
            if (_libraryViews.FirstOrDefault(library => HomeLayout.LibraryKey(library) == key) is not { } library) return null;
            if (library.Source?.Connection.Capabilities.UsesNativeLayout == true && library.RecursiveItemCount is > 0 and var count)
                return $"{count} 项";
            return _libraryTotals.TryGetValue(key, out var total) && total > 0 ? $"{total} 项" : null;
        }

        // 媒体库那一排的第二行空着：一个库自己的 CardSubtitle 就是「媒体库」三个字，而那正是这一排牌子上写的
        // 词（同 CardItem 那个 subtitle 参数上写的演职人员那条 —— 一整排卡片底下重复一遍排名，一个字的信息
        // 都不多）。空串而不是 null：null 是「按条目自己算」。多账号时卡片标题前面写账号用户名，和货架标题
        // 同一份来源。
        // 继续观看的剧名在上、季集与集名在下；同一排换成下一集时沿用这两个选择器。
        // 增量填充：身份和展示指纹都没变的卡留着，只动真正变了的那些。后台刷新因此不会把整页海报
        // 拆了重装，暖缓存命中时也只是把现成条目接回原来的集合。
        void ApplyShelf(HomeRowPlan row, CardShelf shelf, IReadOnlyList<EmbyItem> items)
        {
            shelf.Apply(items, ShelfSubtitle(row.Key), ShelfTitle(row.Key));
            // 后台刷新也可能首次补齐快照中缺少的库排，此时封面可以使用本排海报。
            if (HomeLayout.LibraryId(row.Key) is not null) _settledLibraryRows.Add(row.Key);
            shelf.NoteOverride = row.Key == HomeLayout.NextUp
                ? _nextUpTotal > 0 ? $"{_nextUpTotal} 项" : null
                : LibraryNote(row.Key);
        }

        void PublishRow(RowRead load)
        {
            if (!IsCurrent(token)) return;

            var items = ItemsOf(load);

            // 慢来源还没回来时，空结果先不落屏：否则这一排会先被清掉、等最后一片回来再长回去。
            if (items.Count == 0 && load.Parts.Length > 0 && !load.Complete) return;

            ApplyShelf(load.Row, load.Shelf, items);
            PublishShelves();
            LoadedCount = _all.Where(entry => entry.Row.Key != HomeLayout.Libraries)
                .Sum(entry => entry.Shelf.Cards.Count);
        }

        async Task ReadRowSourceAsync(RowRead load, int index, string what,
            Func<EmbyClient, CancellationToken, Task<List<EmbyItem>>> operation, EmbySessionScope? source = null)
        {
            var scope = source ?? _sources[index];
            var items = await FetchSourceAsync(scope, what, operation, token).ConfigureAwait(true);
            // 当菜单成功后的局部核对先返回，整页读取的旧分片不能覆盖它。
            load.Parts[index] ??= items;
            load.Remaining--;
            if (quiet || !IsCurrent(token)) return;
            PublishRow(load);
        }

        // 「接下来看」多带一份服务器总数；后台失败与成功空列表必须区分，避免删掉暖缓存。
        async Task ReadNextUpSourceAsync(RowRead load, int index)
        {
            var scope = _sources[index];
            try
            {
                if (!Live || !scope.IsAvailable) return;
                var result = await scope
                    .ExecuteAsync((client, ct) => client.QueryHomeNextUpAsync(ShelfSize, ct), token)
                    .ConfigureAwait(true);
                load.Parts[index] = result.Items;
                load.Total += result.TotalRecordCount;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                Log.Warn(Category, $"读取{scope.DisplayName}的接下来看失败", error);
                if (IsCurrent(token) && _backgroundLoad)
                {
                    _backgroundFailures++;
                    if (_backgroundFatal is null && FailureDropsContent(error)) _backgroundFatal = error;
                }
                if (IsCurrent(token) && !NoticeOpen) Report(UiText.Translate("接下来看"), error);
            }
            finally
            {
                load.Parts[index] ??= [];
                load.Remaining--;
                if (IsCurrent(token)) _nextUpTotal = loads.Where(state => state.Row.Key == HomeLayout.NextUp).Sum(state => state.Total);
                if (!quiet && IsCurrent(token)) PublishRow(load);
            }
        }

        // 轮播自己的那一次请求（2026-09-13「轮播图改用前十个最近添加」；同日补上设置里的四行 ——
        // 「新增在设置中设置轮播图要使用什么媒体，和要使用最近添加还是随机的还有数量的选项。还有封面的
        // 轮换的秒数」）。来源和媒体类型照设置走：最近添加走 /Items/Latest（不带 parentId，和主页那几排
        // 的勾选、次序互不相干），随机走 /Items SortBy=Random。请求条数跟着设置里的张数放大 —— 筛掉没有
        // 宽图、并掉同一部剧之后还得凑得出那个数。
        var carouselUi = _settings?.Settings.Ui;
        var carouselCount = Emby.HomeCarousel.ClampSlots(
            carouselUi?.CarouselCount ?? Emby.HomeCarousel.Slots);
        var carouselMedia = carouselUi?.CarouselMedia ?? Emby.CarouselMediaType.All;
        var latestSize = Math.Max(LatestSize, carouselCount * 3);

        var reuseCarouselStamps = refreshSlides && _banner && carouselMedia == Emby.CarouselMediaType.All
            && carouselUi?.CarouselSource != Emby.CarouselSource.Random;
        // 基线和下一次通知核对使用相同Limit，避免服务器按数量分组时前缀发生差异。
        _watchCarouselLimit = reuseCarouselStamps ? latestSize : null;
        var carouselStamps = new Dictionary<string, string>(StringComparer.Ordinal);
        var latest = refreshSlides && _banner ? FetchAsync("轮播", CarouselAsync, token,
            onRead: reuseCarouselStamps ? (scope, items) => carouselStamps[scope.Key] = LibraryWatch.Stamp(items.Take(LatestSize)) : null)
            : Task.FromResult(new List<EmbyItem>());

        // 轮播这一趟的取数：来源和媒体类型照设置走，回来再补宽图。飞牛的列表只发 2:3 海报，宽图在条目详情里
        // （见 EmbyClient.WithCarouselArtworkAsync）—— 不补这一手，只登录飞牛的主页一张幻灯片都站不起来。
        async Task<List<EmbyItem>> CarouselAsync(EmbyClient client, CancellationToken ct)
        {
            var items = carouselUi is not null && carouselUi.CarouselSource == Emby.CarouselSource.Random
                ? await client.GetRandomAsync(latestSize, Emby.HomeCarousel.RandomTypes(carouselMedia), ct).ConfigureAwait(true)
                : await client.GetLatestAsync(
                    null,
                    latestSize,
                    ct,
                    string.Join(',', HomeCarousel.LatestTypes(carouselMedia))).ConfigureAwait(true);
            return await client.WithCarouselArtworkAsync(items, carouselCount, ct).ConfigureAwait(true);
        }

        // 媒体库那几排各问一次自己那个库的最近添加。只问勾着的那几排 —— 勾掉一排就是连这次请求一起省掉。
        // 整个服务器的「最近添加」那一排 2026-09-12 从版面上退役了，但它没有断请求 —— 轮播 2026-09-13 起
        // 单独问一次（见上面 latest）。
        var libraryTotals = new Dictionary<string, Task<int>>(StringComparer.Ordinal);
        foreach (var (row, shelf) in _all)
        {
            if (!row.Visible)
            {
                // 后台核对失败时要保留暖缓存内容，所以清空留到确认这一趟能发布之后。
                if (!quiet) shelf.Clear();
                continue;
            }

            // 媒体库那一排没有请求：这一排就是外壳已经读到的账号库列表，先把它摆出来。
            if (row.Key == HomeLayout.Libraries)
            {
                var librariesLoad = Track(row, shelf, 0);
                if (!quiet) PublishRow(librariesLoad);
                continue;
            }

            // 继续观看和接下来看跨所有来源；每个来源一片，先到的先上屏。
            if (row.Key is HomeLayout.Resume or HomeLayout.NextUp)
            {
                var load = Track(row, shelf, _sources.Count);
                if (row.Key == HomeLayout.Resume) _readingResume = load;
                for (var index = 0; index < _sources.Count; index++)
                {
                    var sourceIndex = index;
                    pending.Add(row.Key == HomeLayout.Resume
                        ? ReadRowSourceAsync(load, sourceIndex, "继续观看",
                            (client, ct) => client.GetResumeAsync(ShelfSize, ct))
                        : ReadNextUpSourceAsync(load, sourceIndex));
                }
                continue;
            }

            if (HomeLayout.LibraryId(row.Key) is not { Length: > 0 } id) continue;
            if (_libraryViews.FirstOrDefault(library => HomeLayout.LibraryKey(library) == row.Key) is not { } library) continue;
            // 飞牛官方首页只挂载 sum>0 的货架；其他来源推送引起的整页刷新也不能把已知空库重新读回来。
            if (library.Source?.Connection.Capabilities.UsesNativeLayout == true && library.RecursiveItemCount == 0)
            {
                shelf.Clear();
                shelf.NoteOverride = UiText.Translate("0 项");
                continue;
            }

            // Jellyfin 的剧集库走 /Items/Latest 会只认单集、电影：只有剧集（还没扫出单集）的库回空表，
            // 这一排就被当成空排摘掉。改用条目查询直接列剧集，见 HomeLatest。
            var source = shelf.Source ?? _scope;
            var title = HomeLayout.LibraryTitle(library.Name, HomeLayout.ShowsRecentPrefix(library));
            // 飞牛的「最近添加」要带类型：不带时服务器把单集也发回来，货架上并排摆着剧和它自己的某一集
            // （2026-10-25 用户令「不要再显示单集封面」）。见 HomeLatest.LibraryTypes。
            var types = HomeLatest.LibraryTypes(library);
            var libraryLoad = Track(row, shelf, source is null ? 0 : 1);
            if (source is not null)
            {
                // 音乐库列专辑（飞牛音乐的 Items/Latest 直接回空），Jellyfin 剧集库列剧集，其余照旧问 Latest。
                Func<EmbyClient, CancellationToken, Task<List<EmbyItem>>>? read = null;
                if (HomeLatest.UsesMusicQuery(library))
                    read = async (client, ct) =>
                        (await client.GetItemsAsync(HomeLatest.MusicQuery(id, LatestSize), ct).ConfigureAwait(true)).Items;
                else if (HomeLatest.UsesSeriesQuery(library))
                    read = async (client, ct) =>
                        (await client.GetItemsAsync(HomeLatest.SeriesQuery(id, LatestSize), ct).ConfigureAwait(true)).Items;

                pending.Add(read is null
                    ? ReadRowSourceAsync(libraryLoad, 0, title,
                        (client, ct) => client.GetLatestAsync(id, LatestSize, ct, types), source)
                    : ReadRowSourceAsync(libraryLoad, 0, title, read, source));
            }

            // 牌子右端的读数：库一共有多少项，不是这一排装了多少张（见 _libraryTotals）。
            if (LibraryTotal.Query(library) is { } countQuery)
                libraryTotals[row.Key] = FetchTotalAsync(library, countQuery, token, source);
        }

        // 通知核对（见 AutoRefreshAsync）的基线也是这一趟记下的：整页重读之后，屏上这一份就是「服务器此刻的
        // 样子」。和别的请求一起发出去，不另起一趟往返。空页面上没有可换的东西，这一句省掉 —— 否则「隐藏的行
        // 不联网」就在这一句上破功（见 ShowsAnything）。
        var watch = ShowsAnything
            ? reuseCarouselStamps ? ReadCarouselStampsAsync() : ProbeStampsAsync(token)
            : Task.FromResult<Dictionary<string, string>?>(null);

        async Task<Dictionary<string, string>?> ReadCarouselStampsAsync()
        {
            await latest.ConfigureAwait(true);
            if (!IsCurrent(token)) return null;
            return await ProbeStampsAsync(token, carouselStamps).ConfigureAwait(true);
        }

        // 轮播清单不等慢排：自己的列表和补图回来就发布。后台核对那一档仍走「全部成功才发布」的旧规矩，
        // 所以这里只服务首次读取和手动刷新。
        async Task PublishSlidesWhenReadyAsync()
        {
            if (quiet || !refreshSlides || !_banner) return;
            var newest = WithoutMusic(Shown(await latest.ConfigureAwait(true)));
            if (!IsCurrent(token)) return;
            Slides = BuildSlides(newest, carouselCount);
        }

        _ = PublishSlidesWhenReadyAsync();

        // 库总数和入库核对的基线是辅助读数：慢来源不能让已经取到的内容一直留在加载状态。
        await Task.WhenAll(pending.Append<Task>(latest)).ConfigureAwait(true);

        if (!IsCurrent(token)) return;
        _readingResume = null;

        // 暖缓存的后台核对只要有一路读失败，就不发布这一趟：部分来源空回来会把屏上已经有效的排清掉。
        // 首次读取保留原有语义（哪个来源失败只影响自己那一排）。
        if (quiet && _backgroundFailures > 0)
        {
            Log.Warn(Category, $"后台刷新有 {_backgroundFailures} 路读取失败，保留暖缓存内容");

            // 身份或权限失效时不能继续展示旧内容：这一页整体清空并让错误提示接管，等用户刷新或重新登录。
            if (_backgroundFatal is not null)
            {
                _retainedFingerprint = null;
                if (_snapshots is not null && _snapshotKey is not null) _snapshots.InvalidateHome(_snapshotKey);
                foreach (var (_, shelf) in _all) shelf.Clear();
                Slides = [];
                PublishShelves();
                LoadedCount = 0;
                Subheading = null;
                ShowEmptyNotice = true;
                EndLoad(token);
                return;
            }

            if (!NoticeOpen)
                Notify(null, "后台刷新失败，仍显示上次读取的内容；可稍后刷新重试。", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            EndLoad(token);
            return;
        }

        _nextUpTotal = loadsByKey.TryGetValue(HomeLayout.NextUp, out var nextUpLoad) ? nextUpLoad.Total : 0;

        // 收尾再按最终分片重算一遍：逐片回填时中途的次序只代表「当时到了哪几片」，这里落定的是与整排等齐
        // 时完全相同的结果；后台核对成功的那一档也在这里一次性发布。
        foreach (var (row, shelf) in _all)
        {
            if (!row.Visible)
            {
                shelf.Clear();
                continue;
            }

            ApplyShelf(row, shelf, Items(row.Key));
        }

        PublishShelves();

        // 继续观看 and 接下来看 span every item the account has touched — music included. This app has no
        // music face, so a track card would open onto nothing; the rows are filtered here rather than by
        // asking the server, because Emby's own endpoints for these two take no type filter. Each library
        // row's own latest list is filtered the same way, at Items.
        var resumed = Items(HomeLayout.Resume);
        var next = Items(HomeLayout.NextUp);

        // 服务端若忽略影视类型条件，客户端仍会滤掉音乐。
        var newest = WithoutMusic(Shown(latest.Result));

        // 各媒体库自己那排按版面次序连成的一串。从前轮播的补位从这儿来，2026-09-13 轮播改用整服最近添加
        // （见上面 latest）之后，这一串只剩一个读者：LoadedCount 的那个数。
        List<EmbyItem> added = [.. _all
            .Where(entry => HomeLayout.LibraryId(entry.Row.Key) is not null)
            .SelectMany(entry => Items(entry.Row.Key))];

        // 需求 5 → 2026-09-13「轮播图改用前十个最近添加」，同日下午张数进了设置：轮播不再站在继续观看上，
        // 只站设置里那个来源发回来的头若干张（筛掉没有宽图、并掉同一部剧，是 HomeCarousel 的事）。关掉轮播
        // 就一张都不造，带子自己收起来。
        if (refreshSlides)
        {
            var nextSlides = _banner ? BuildSlides(newest, carouselCount) : [];
            Slides = nextSlides.Select(slide => Slides.FirstOrDefault(previous =>
                previous.Signature == slide.Signature && previous.Item.IdentityKey == slide.Item.IdentityKey) ?? slide).ToArray();
        }
        _refresh.Complete(refreshVersion, refreshSlides);

        LoadedCount = resumed.Count + next.Count + added.Count;

        // Only when there is nothing at all. An account whose libraries are listed but which has never
        // played anything is not an empty account, and telling it so under a row of its own libraries
        // would be plainly untrue.
        ShowEmptyNotice = Shelves.Count == 0;

        Subheading = LoadedCount == 0 ? null : UiText.Format("{0} 项", LoadedCount);

        EndLoad(token);
        if (IsCurrent(token) && !NoticeOpen && _settings is not null)
            _retainedFingerprint = RetainedFingerprint(_libraryViews, _settings, _sources);
        CaptureSnapshot();
        _supplement = CompleteSupplementAsync(libraryTotals, watch, token);
    }

    /// <summary>辅助请求仍属于本次加载；换代、离页或来源下线后不能回填旧读数。</summary>
    private async Task CompleteSupplementAsync(Dictionary<string, Task<int>> totals,
        Task<Dictionary<string, string>?> watch, CancellationToken token)
    {
        _watchBaseline = CompleteWatchAsync();
        await Task.WhenAll(totals.Select(pair => CompleteTotalAsync(pair.Key, pair.Value))
            .Append(_watchBaseline)).ConfigureAwait(true);
        if (IsCurrent(token)) CaptureSnapshot();

        async Task CompleteWatchAsync()
        {
            try
            {
                var stamps = await watch.ConfigureAwait(true);
                if (!IsCurrent(token)) return;
                if (stamps is not null)
                {
                    // 货架与基线并行读取。通知后的较晚基线可能已含新条目，不能当成货架也已显示。
                    lock (_realtimeSources)
                        _watch.Reset(stamps.Where(pair => !_realtimeSources.Contains(pair.Key))
                            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
                }
            }
            finally
            {
                if (IsCurrent(token)) ScheduleRealtime();
            }
        }

        async Task CompleteTotalAsync(string key, Task<int> request)
        {
            var count = await request.ConfigureAwait(true);
            if (!IsCurrent(token)) return;
            var (row, shelf) = _all.FirstOrDefault(entry => entry.Row.Key == key);
            if (shelf is null || !row.Visible || shelf.Source is not { IsAvailable: true }) return;
            _libraryTotals[key] = count;
            shelf.NoteOverride = count > 0 ? $"{count} 项" : null;
        }
    }

    /// <summary>
    /// 自检：这一次的版面 ——「轮播开；继续观看✓›、媒体库✓、最近添加 · 电影✗」。屏上那几排
    /// （<see cref="Shelves"/>）只有装到了东西的才在，所以这一句是唯一能看出「勾掉的那一排真的没排」和「拖出来的
    /// 次序真的生效了」的地方。轮播那个开关也报在这儿：它只管顶上那张大图在不在，不再动媒体库的位置。
    /// <para>
    /// 标题后面那个 › 是「这一排的牌子点得动」—— 2026-09-14「新增点击图中红框的标题可以进入对应的页面」之后
    /// 「继续观看」也该带一个，所以它必须能从这一行读出来：从前这一句只报标题，那一排到底有没有去处，报告里
    /// 一个字也看不出来。
    /// </para>
    /// </summary>
    internal string LayoutSummary => _all.Length == 0
        ? "未读取"
        : $"轮播{(_banner ? "开" : "关")}；" + string.Join("、", _all.Select(entry =>
            $"{entry.Shelf.Title}{(entry.Row.Visible ? "✓" : "✗")}"
                + $"{(entry.Shelf.CanOpen ? "›" : "")}"
                + $"{(entry.Shelf.Cards.Count > 0 ? "" : "（空）")}"));

    /// <summary>
    /// 自检：屏上那几排真按版面来的 —— 次序一样、勾掉的那几排真没排。两边各算一次再比：版面那一份是设置文件说的
    /// （<see cref="HomeLayout.Plan"/>），屏上那一份是 <see cref="Shelves"/>，中间隔着「装到了东西才排」这一条。
    /// 媒体库 2026-09-08 从右栏改回横排之后，它和别的排一样参加比对，没有单独一档。
    /// <para>
    /// 矮窗档（<see cref="LibraryOnBanner"/>）是唯一的例外：媒体库那一排真在屏上，只是压在轮播左下角、不在横排
    /// 里 —— 这是这一页对矮窗口的安排，不是版面丢了哪一排。比对时按**钥匙**把它从期望里摘掉（按标题摘，撞上一个
    /// 恰好叫「媒体库」的媒体库名就比对不出真丢了排的那天），读数里单独交代它去了哪儿。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) LayoutRead()
    {
        var wanted = _all
            .Where(entry => entry.Row.Visible && entry.Shelf.Cards.Count > 0)
            .Select(entry => (entry.Row.Key, entry.Shelf.Title))
            .Where(entry => !_libraryOnBanner || LibraryShelf is null || entry.Key != HomeLayout.Libraries)
            .Select(entry => entry.Title)
            .ToList();

        var onScreen = Shelves.Select(shelf => shelf.Title).ToList();

        // 牌子上那个大于号该有的排：库那几排各有各的库，加上 2026-09-14 起接通的「继续观看」/「接下来看」。
        // 详情页那几排也会走到这儿（同一个 CardShelf），它们的目标是 None，约定上不在这一页上，所以按标题
        // 对不上也无所谓 —— 这一句问的是「这一页该有牌子的排，牌子是不是真有」。
        var opensWanted = _all
            .Where(entry => HomeLayout.TargetOf(entry.Row.Key) != HomeLayout.HomeRowTarget.None)
            .Select(entry => entry.Shelf.Title)
            .ToList();
        var opensMissing = opensWanted.Where(title => !CardOpen(title)).ToList();

        var ok = _all.Length > 0
            && wanted.SequenceEqual(onScreen, StringComparer.Ordinal)
            && opensMissing.Count == 0;

        return (ok, $"版面 {LayoutSummary}；横着排的 {(onScreen.Count == 0 ? "无" : string.Join('、', onScreen))}"
            + $"{(_all.Length == 0 ? "" : $"，该带大于号的 {opensWanted.Count} 排，没带的 {(opensMissing.Count == 0 ? "0" : string.Join('、', opensMissing))}")}"
            + (_libraryOnBanner ? "；媒体库那一排压在轮播左下角（矮窗档）" : ""));
    }

    /// <summary>
    /// 自检：这一页上标题叫 <paramref name="title"/> 的那一排，牌子报不报得可进。按标题找而不是按钥匙找，
    /// 因为屏上那份（<see cref="Shelves"/>）只有标题；标题在这一页是唯一的 —— 版面就是这么造的。
    /// </summary>
    private bool CardOpen(string title) =>
        _all.Any(entry => entry.Shelf.CanOpen
            && string.Equals(entry.Shelf.Title, title, StringComparison.Ordinal));

    /// <summary>
    /// 视频那几排里不带音乐类条目（继续观看、接下来看、视频库那一排、轮播）。音乐库自己那一排不走这里 ——
    /// 它装的就是专辑，见 <see cref="IsMusicRow"/> 与 <see cref="EmbyItemType.IsMusic"/>。
    /// </summary>
    private static List<EmbyItem> WithoutMusic(List<EmbyItem> items) =>
        items.Where(item => !EmbyItemType.IsMusic(item.Type)).ToList();

    /// <summary>
    /// 这一趟运行里已经删掉的那些条目不进屏。服务器元数据要等下一次扫描才消失，重读仍会带回来；
    /// 滤在这一层，货架、轮播和快照捕获就都拿到了同一份干净清单。
    /// </summary>
    private List<EmbyItem> Shown(IEnumerable<EmbyItem> items) =>
        _removed is null ? [.. items] : items.Where(item => !_removed.Hides(item)).ToList();

    /// <summary>
    /// 某一排实际能上屏的条目：已删的照旧滤掉；媒体库那几排「最近添加」还要再挡掉本次运行里手动标成
    /// 已看的（用户令 2026-11-17「在主页的最近添加 点击标记为已观看之后，要自动隐藏」）。继续观看、
    /// 接下来看与轮播不读这一条 —— 那里显示的是一件事的另一面，不跟着消失。
    /// </summary>
    private List<EmbyItem> Visible(string rowKey, IEnumerable<EmbyItem> items)
    {
        // 同一媒体即使在回包里出现多次，同一货架也只留第一次。身份包含来源，不能按标题合并：
        // 不同账号的同编号条目、同剧的不同单集都仍是各自独立的卡。缺少 Id 的条目无法确认身份，原样保留。
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var shown = Shown(items).Where(item => string.IsNullOrEmpty(item.Id) || identities.Add(item.IdentityKey)).ToList();
        if (HomeLayout.LibraryId(rowKey) is null || _watchedHidden is null) return shown;
        return shown.Where(item => !_watchedHidden.Hides(item)).ToList();
    }

    /// <summary>这一趟失败是否意味着当前身份已经读不到内容，而不是服务器暂时抽风。</summary>
    private static bool FailureDropsContent(Exception error) =>
        error is EmbyTokenExpiredException or UnauthorizedAccessException
        || error is EmbyApiException
        {
            StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
        };

    /// <summary>
    /// The carousel's slides, out of the batch the band asked for itself
    /// (<see cref="HomeCarousel.Slides"/>). Empty until the page has been attached: a slide holds
    /// artwork, and there is nothing to fetch it with before then.
    /// </summary>
    private IReadOnlyList<BannerSlide> BuildSlides(IReadOnlyList<EmbyItem> latest, int slots) =>
        _images is not { } images
            ? []
            : [.. HomeCarousel.Slides(latest, slots).Select(item => new BannerSlide(item, images))];

    /// <summary>
    /// 带子报上来「这一张取不到宽图」：把它从清单里去掉 —— 「刚入库的资源如果没有背景图或可用于轮播图的图片
    /// 就不要放到轮播列表里」（2026-11-02 用户令）。服务器发下来的标签说它有背景图、真取却 404 或解不出来的
    /// 那一类只能在这一步认出来，<see cref="HomeCarousel.Slides"/> 在 Core 里只看得到元数据。
    /// <para>
    /// 摘掉引起的那次 <c>Slides</c> 变更会再走一遍带子的 <c>Apply</c>；那边按条目沿用旧对象，台上那张和倒计时
    /// 都不会重来（见 <c>HomeBanner.Apply</c>）。
    /// </para>
    /// </summary>
    internal void DropSlide(EmbyItem item)
    {
        var key = item.IdentityKey;
        if (!Slides.Any(slide => string.Equals(slide.Item.IdentityKey, key, StringComparison.Ordinal))) return;

        Slides = Slides.Where(slide => !string.Equals(slide.Item.IdentityKey, key, StringComparison.Ordinal)).ToArray();
    }

    /// <summary>
    /// 播放 on the carousel. Straight to the shell with no parent and no sibling list, same as a card on
    /// this page: a slide is one item out of three unrelated rows, so there is no 选集 it belongs to.
    /// </summary>
    internal Task PlayAsync(BannerSlide slide) =>
        _actions is null || !Live ? Task.CompletedTask : _actions.PlayAsync(slide.Item);

    /// <summary>详情 on the carousel, and the same routing decision as <see cref="Open(CardItem)"/>.</summary>
    internal void Open(BannerSlide slide)
    {
        if (Live) _actions?.OpenItem(slide.Item);
    }

    /// <summary>
    /// 自检: how many slides the band got, and what artwork the items behind them actually have
    /// (<see cref="ItemArtwork.Census"/>). The census is the empirical half — 主页轮播 stands on 背景图,
    /// an episode almost never has one of its own, and whether this server hands down its series'
    /// backdrop is a question only a real account can answer.
    /// <para>
    /// 轮播被设置关掉那一档单说一句：那时张数为零是对的，而「0 张」和「服务器上一个宽图都没有」在报告里长得一样。
    /// </para>
    /// </summary>
    internal string BannerSummary => LoadedCount < 0
        ? "未读取"
        : !_banner
            ? "设置里关掉了（继续观看回到横着排的那一叠里）"
            : Slides.Count == 0
                ? "0 张（最近添加里没有带宽图的条目）"
                : $"{Slides.Count} 张，{ItemArtwork.Census([.. Slides.Select(slide => slide.Item)])}";

    /// <summary>
    /// Where a card goes when it is clicked.
    /// <para>
    /// Everything that is not a library defers to <see cref="ShellPage.OpenItem"/>, which is the one
    /// place the 「detail page or another grid」 choice is made. This page used to make that choice
    /// again for itself and get it wrong: it sent a series or a season straight to a child grid, so
    /// clicking a series on the home page skipped the series page — the synopsis, the cast and the
    /// episode list — and dropped the user into a bare grid of season folders.
    /// </para>
    /// </summary>
    internal void Open(CardItem card)
    {
        if (card.IsNavigation)
        {
            if (_active && _moviePilotLibraries.Values.Any(entry => ReferenceEquals(entry.Card, card))) card.OpenNavigation();
            return;
        }
        if (_actions is null || !Live || !card.IsCurrent) return;

        // A library's own card routes through the pane entry that opens it, so the pane highlight and
        // the breadcrumb end up exactly where clicking it in the pane would have put them.
        if (card.Item.Type is EmbyItemType.CollectionFolder && _actions.TryOpenLibrary(card.Item.Id, card.Scope)) return;

        _actions.OpenItem(card.Item);
    }

    /// <summary>
    /// 点一排的牌子（标题或者它右边那个大于号）时去哪儿。
    /// </summary>
    /// <remarks>
    /// 2026-09-13 用户原话「在最近添加右边添加一个大于号，点击标题后可以进入对应媒体库」。走的是和点这一排
    /// 卡片完全同一个入口（<see cref="IShellActions.TryOpenLibrary"/>），所以磁盘栏的高亮和面包屑落点一致 ——
    /// 从牌子进库和从卡片进库是同一件事，只是不用先挑一张卡。
    /// <para>
    /// 库那几排之外，2026-09-14「新增点击图中红框的标题可以进入对应的页面」把「继续观看」也接上了：它不属于
    /// 任何库，进的是自己那一张列着「没看完」的网格（<see cref="IShellActions.OpenRow"/>）。那一头照旧构造一个
    /// <c>LibraryRequest</c> 交给同一个 <c>LibraryPage</c>，所以排序、筛选、翻页这些是现成的。
    /// </para>
    /// <para>
    /// 没有去处的排（<see cref="HomeLayout.HomeRowTarget.None"/>，也就是详情页那几排）这里什么也不做，
    /// UI 那一头也不会给它们画出大于号。
    /// </para>
    /// </remarks>
    internal void OpenShelf(CardShelf shelf)
    {
        if (!Live) return;
        if (_actions is null)
        {
            Log.Warn(Category, $"{shelf.Title} 的牌子点了，但外壳动作还没接上");
            return;
        }

        switch (shelf.Target)
        {
            case HomeLayout.HomeRowTarget.Library:
                if (shelf.LibraryId is { Length: > 0 } id)
                {
                    Log.Info(Category, $"进库（牌子）：{id}");
                    _actions.TryOpenLibrary(id, shelf.Source);
                }
                else
                {
                    Log.Warn(Category, $"{shelf.Title} 的目标是库却没有库 id，牌子点了个寂寞");
                }
                break;

            case HomeLayout.HomeRowTarget.Resume:
            case HomeLayout.HomeRowTarget.NextUp:
                Log.Info(Category, $"开一排的页面：{shelf.Target}");
                _actions.OpenRow(shelf.Target, shelf.Source);
                break;

            default:
                Log.Warn(Category, $"{shelf.Title} 的牌子收到了点击，但目标是无处可去的 {shelf.Target}");
                break;
        }
    }

    public override void Cancel()
    {
        CaptureSnapshot();
        Interlocked.Increment(ref _visit);
        CancelResumeReads();
        _readingResume = null;
        _watchOperation++;
        _watchBusy = false;
        _directoryBusy = false;
        _directoryVersion++;
        _directoryRead?.Cancel();
        _directoryRead = null;
        _active = false;
        foreach (var (_, shelf) in _all)
            foreach (var card in shelf.Cards.Materialized) card.ReleaseHomeLibraryCover();
        foreach (var entry in _moviePilotLibraries.Values) entry.Suspend();
        // 这一页走了，实时通道一起收：它听的是这一页上的数据，页都不在了没人接这个结果。
        _realtime.Release();
        _fnNasTasks.Release();
        if (_session is not null && _taskPermissionsChanged is not null)
            _session.PermissionsChanged -= _taskPermissionsChanged;
        _taskPermissionsChanged = null;
        lock (_realtimeSources)
        {
            _realtimeDirty = false;
            _realtimeScheduled = false;
            _realtimeSources.Clear();
            _directorySources.Clear();
        }
        base.Cancel();
    }

    public override void Dispose()
    {
        _disposed = true;
        Cancel();
        ClearMoviePilotLibraries();
        base.Dispose();
    }

    /// <summary>
    /// One row's worth of items, with its own failure kept to itself. Returns an empty list rather than
    /// throwing, so <c>Task.WhenAll</c> above never has to decide which failure won.
    /// </summary>
    private async Task<List<EmbyItem>> FetchAsync(
        string what,
        Func<EmbyClient, CancellationToken, Task<List<EmbyItem>>> operation,
        CancellationToken token,
        EmbySessionScope? source = null,
        Action<EmbySessionScope, List<EmbyItem>>? onRead = null)
    {
        var sources = source is not null ? [source] : _sources;
        var results = await Task.WhenAll(sources.Select(scope => FetchSourceAsync(scope, what, operation, token, onRead))).ConfigureAwait(true);
        var items = new List<EmbyItem>();
        // 轮流取各来源的一项，避免默认账号填满轮播或首屏，其他来源永远看不到。
        for (var index = 0; results.Any(result => result.Count > index); index++)
            foreach (var result in results)
                if (index < result.Count) items.Add(result[index]);
        return items;
    }

    /// <summary>
    /// 库排读数那一趟：只要回包里的 <c>TotalRecordCount</c>。失败回 0，读数退回货架张数（<see cref="LibraryNote"/>）。
    /// <para>
    /// 它和 <see cref="FetchSourceAsync"/> 分开：那一趟失败会在屏上弹一条「读取某某失败」，而这一条只是牌子上
    /// 一个数字的补充，主请求还在、页面也还有内容 —— 为它弹提示条是打扰。失败只记一条 Debug。
    /// </para>
    /// </summary>
    private async Task<int> FetchTotalAsync(EmbyItem library, ItemQuery query, CancellationToken token, EmbySessionScope? source)
    {
        var scope = source ?? _scope;
        if (scope is null) return 0;

        try
        {
            if (!Live || !scope.IsAvailable) return 0;
            var result = await scope.ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token).ConfigureAwait(true);
            return result.TotalRecordCount;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"读取「{library.Name}」的库总数失败，牌子退回卡片张数：{error.Message}");
            return 0;
        }
    }

    private async Task<List<EmbyItem>> FetchSourceAsync(
        EmbySessionScope scope,
        string what,
        Func<EmbyClient, CancellationToken, Task<List<EmbyItem>>> operation,
        CancellationToken token,
        Action<EmbySessionScope, List<EmbyItem>>? onRead = null)
    {
        try
        {
            if (!Live || !scope.IsAvailable) return [];
            var items = await scope.ExecuteAsync(operation, token).ConfigureAwait(true);
            onRead?.Invoke(scope, items);
            return items;
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"读取{scope.DisplayName}的{what}失败", error);
            if (IsCurrent(token) && _backgroundLoad)
            {
                _backgroundFailures++;
                if (_backgroundFatal is null && FailureDropsContent(error)) _backgroundFatal = error;
            }

            // First failure wins the bar: three stacked messages saying the server is unreachable is
            // two more than anyone needs, and the other two are in the log either way.
            if (IsCurrent(token) && !NoticeOpen) Report(what, error);

            return [];
        }
    }
}
