using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Services;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 电影、剧集、季和单集共用的那一页，as state rather than as assignments to named elements.
/// <para>
/// The page this replaces had one method, <c>LayoutPage()</c>, that assigned twenty-odd
/// <c>Visibility</c> properties from four private flags and from the text of other elements, and every
/// method that changed anything ended by calling it. That arrangement had a documented rule attached —
/// 「可见性只在 LayoutPage() 里赋值，任何地方都不读回 Visibility」 — because reading a visibility back
/// gives the wrong answer while the page is still off screen. The rule is unnecessary here: nothing is
/// assigned, every row's visibility is a property computed from the value it depends on, and the value
/// is what a test can read.
/// </para>
/// <para>
/// The two 「are we the ones assigning this?」 flags are gone too, and were not replaced by one flag with
/// a better name. The season picker is guarded on <see cref="_loadedSeason"/> — the season whose episodes
/// are on screen, which is a fact about the page rather than about the call stack, so it is right no
/// matter who asks and there is nothing left set if an exception unwinds a load. The source picker is
/// guarded by construction: see <see cref="ShowTarget"/>.
/// </para>
/// </summary>
public sealed partial class DetailViewModel : PageViewModel
{
    private const string Category = "详情";

    /// <summary>
    /// 头图的解码宽度。原来是 520 —— WinForms 那一版的数，配的是一格 376 高、四周留边的带子，图铺在里面还
    /// 被 <c>UniformToFill</c> 放大一截，糊一点正好当成免费的模糊。现在这张图铺满整个窗口（背景那一层在滚动
    /// 视图外面），一张 520 宽的图撑到 2560 宽要放大五倍，那就不是模糊而是坏了。
    /// 1280 是「一屏够清楚」和「一页只留一张位图」之间的那一档。
    /// </summary>
    private const int HeroDecodeWidth = 1280;

    /// <summary>
    /// 剧名上方那一枚徽标 —— 徽标 or 横幅图, see <see cref="ItemArtwork.Plate"/>. Decoded at the widest it can be
    /// drawn: the markup caps it at 280×56 and stretches it uniformly, so a wide 横幅图 fills that width exactly
    /// and a squarer 徽标 is shrunk by the height cap instead. 从前它站在角上、按 220 解；再往前它顶替文字标题，
    /// 按将近两倍宽解。
    /// </summary>
    private const int PlateDecodeWidth = 280;

    /// <summary>
    /// 右上角那张艺术图（<see cref="ItemArtwork.Corner"/>）的解码宽度，同它画出来的那个盒子
    /// （<see cref="DetailHero.CornerWidth"/>×<see cref="DetailHero.CornerHeight"/>）。它是一幅装饰画，不是读数，
    /// 按最大档的 540 宽解码，窗口拉大时不需要重新请求图片。
    /// </summary>
    private const int CornerDecodeWidth = (int)(DetailHero.CornerWidth * DetailHero.CornerScaleLimit);

    private double _cornerScale = 1;

    /// <summary>
    /// 页尾那张横幅（<see cref="ItemArtwork.Footer"/>）的解码宽度，同它画出来的那个上限（760）。横幅图上写着片名，
    /// 所以它是这一页上唯一一处「字」由位图承担、又画得很大的地方 —— 解窄了糊的是片名本身。
    /// </summary>
    private const int FooterDecodeWidth = 760;

    /// <summary>其余档的详情封面统一使用集页的 260×375 上限，按原图比例显示（商店档另有自己的实测盒）。</summary>
    private const int PosterStillWidth = 260;

    private const int PosterStillHeight = 375;

    /// <summary>
    /// 按封面画出来的宽取图 —— 取图宽度就是那一格的上限，不会出现「窄窗开出来一张小图、拉宽了再放大」。
    /// 取图不看当前显隐，窗口跨过紧凑断点时可直接显示已有图片。
    /// </summary>
    private static int StillDecodeWidth => PosterStillWidth;

    /// <summary>
    /// 封面取色的解码宽度（2026-11-17 用户令「参考上图使用封面颜色加个渐变」）：艺术图那一档的环境底只
    /// 需要这张封面的大致颜色，64 宽足以让 <see cref="ArtworkAmbient"/> 分出几个色区，解码也几乎不花时间。
    /// 取图字节仍走封面那一档的宽度，命中同一条缓存，不额外下载一张图。
    /// </summary>
    private const int StillColorDecodeWidth = 64;

    /// <summary>How many lines of 简介 are shown before 阅读更多 appears.</summary>
    private const int CollapsedLines = 4;

    private IShellActions? _actions;
    private ISettingsService? _settings;
    private EmbySession? _session;
    private EmbyImageStore? _images;
    private RemovedMedia? _removed;

    /// <summary>What the grid or shelf handed over. Used for its id; everything else is re-fetched.</summary>
    private EmbyItem? _seed;
    private object _browseVisit = new();

    /// <summary>The item as the server describes it in full — the thing the whole page is about.</summary>
    private EmbyItem? _detail;
    private string? _announcedShapeType;

    /// <summary>
    /// 演职人员那一排上一次是按哪一档造的：true 表示当时开着「隐藏没有封面的演职人员」。设置页改的是同一个
    /// 设置对象，屏上这一排却已经按旧值造好了卡，靠这一格分辨「真要重排」和「别的设置顺手喊了一声」。
    /// </summary>
    private bool _castPortraitsOnly;

    /// <summary>
    /// 集页背后那部剧，随取图那一趟一起回来（见 <see cref="LoadShowAsync"/>）。其他信息那一行要的类型、工作室
    /// 和刮削 id 都挂在剧集那一层 —— 单集自己身上这三样是空的 —— 所以缓存起来让取图和这一行共用一趟往返。
    /// </summary>
    private EmbyItem? _show;

    /// <summary>
    /// The season whose episodes are on screen. The 季 picker's changed handler compares against this
    /// rather than consulting a 「syncing」 flag: replacing the picker's items makes it report a
    /// selection it chose itself, and that report has to be distinguishable from a person picking a
    /// season without the two paths having to know about each other. It is updated only after the
    /// episode request succeeds, so a failed switch cannot leave the picker naming one season while
    /// the shelf still contains another.
    /// </summary>
    private EmbyItem? _loadedSeason;
    private bool _active;
    private int _lifetime;
    private bool _syncingSeason;
    private EmbySessionScope? _scope;

    private IReadOnlyList<MediaVersion> _versions = [];
    private int _versionGeneration;
    private CancellationTokenSource? _versionLoad;

    /// <summary>
    /// The episodes on screen, handed to the player so 下一集 works and to the context menu so
    /// 标记本季已看 knows what 本季 is.
    /// </summary>
    private readonly List<EmbyItem> _episodes = [];
    private readonly List<EmbyItem> _shownEpisodes = [];
    private readonly HashSet<string> _deletedItems = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedSourceIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedSourcePaths = new(StringComparer.Ordinal);

    /// <summary>
    /// 剧页「其他信息」卡里的媒体信息描述的那一集（规则在 <see cref="ItemDetail.MediaInfoEpisode"/>：
    /// 有续播取最近播放的续播集，否则当季第一集）。null 表示这一页不是剧页、集还没回来，或者那一集
    /// 没有媒体源可讲。季页不摆媒体信息（2026-11-02 用户令「季页面不要媒体信息」）。
    /// </summary>
    private EmbyItem? _infoEpisode;

    /// <summary>同 <see cref="_infoEpisode"/> —— 那一集这一次用哪一版讲。</summary>
    private MediaSource? _infoSource;

    /// <summary>
    /// Artwork has its own cancellation, separate from the page's load. Switching seasons deliberately
    /// leaves it alone — the hero belongs to the show, not to the season — so cancelling it with the
    /// load would lose the picture on every flick of the drop-down.
    /// </summary>
    private CancellationTokenSource? _art;
    private Task _imagePresentation = Task.CompletedTask;

    /// <summary>
    /// 自检用的三个数，都是**这一页从建出来到扔掉的总数**，不是某一次载入的：先画那一屏落下的片名
    /// （null = 这一页没先画，存根导航），先画过几次，和那四张图被起过几次。
    /// <para>
    /// 两个 1 是对的：先画只该发生一次（第一次载入时屏上是空的），图也只该取一次 —— 完整条目回来时图没变就不重取
    /// （见 <see cref="Apply"/>），而重新读取（标记已看之后、手动刷新）时屏上已经是完整那一份，不该再拿卡片盖一遍
    /// （见 <see cref="Preview"/>）。
    /// </para>
    /// <para>
    /// 屏上都看不出来：图起 2 次是点一张封面进来闪一下，一百毫秒的事，截图抓不住；先画 2 次是「标记为已观看」之后
    /// 那个勾先跳回未看、一趟往返之后才变回来 —— 也抓不住，而那两件正是这一条要修的东西。
    /// </para>
    /// </summary>
    private string? _previewed;

    private int _previews;

    private int _artStarts;

    public DetailViewModel()
    {
        StillWidth = PosterStillWidth;
        StillHeight = PosterStillHeight;

        PropertyChanged += (_, args) =>
        {
            // 标题、封面和操作晚到都会改变顶部实测高度，窄窗背景与亚克力一起跟随。
            if (args.PropertyName == nameof(HeroHeight))
            {
                OnPropertyChanged(nameof(StoreBackdropHeight));
                OnPropertyChanged(nameof(StoreAmbientHeight));
            }
            if (args.PropertyName == nameof(Showcase))
            {
                RefitArtwork();
                OnPropertyChanged(nameof(HeroCardShown));
                OnPropertyChanged(nameof(HeroCardVisibility));
                OnPropertyChanged(nameof(HeroContentAlignment));
                OnPropertyChanged(nameof(CoverAlignment));
                OnPropertyChanged(nameof(CornerVisibility));
                OnPropertyChanged(nameof(HeroContent));
                OnPropertyChanged(nameof(HeroColumnHeight));
                OnPropertyChanged(nameof(HeroRoom));
                OnPropertyChanged(nameof(HeroInset));
                OnPropertyChanged(nameof(TailInset));
                OnPropertyChanged(nameof(OverviewPanelPadding));
                OnPropertyChanged(nameof(TailMargin));
                OnPropertyChanged(nameof(CardTailGapHeight));
                OnPropertyChanged(nameof(ColumnVideoVisibility));
                OnPropertyChanged(nameof(VideoLineVisibility));
                OnPropertyChanged(nameof(ColumnPickersVisibility));
                UpdateHeroBlur();
            }
        };

        // Four rows whose visibility is a count. [NotifyPropertyChangedFor] cannot watch a collection's
        // Count — it hangs off a property's setter, and these collections are never re-assigned — so the
        // notification is hung off the collection itself, where it cannot be forgotten at a call site.
        Seasons.CollectionChanged += (_, _) =>
        {
            PickerChanged(nameof(SeasonVisibility));
            OnPropertyChanged(nameof(EpisodeVisibility));
            OnPropertyChanged(nameof(CanPickEpisodeSeason));
        };

        // 媒体源那一行多喊一声「视频：…」那一行：头图上那一行在下拉出现时收起来（同一份读数不在一屏上说两遍，
        // 见 VideoVisibility），所以这个集合一变，两处的显隐都可能翻。
        Sources.CollectionChanged += (_, _) =>
        {
            PickerChanged(nameof(SourceVisibility));
            OnPropertyChanged(nameof(VideoVisibility));
        };

        AudioTracks.CollectionChanged += (_, _) =>
        {
            PickerChanged(nameof(AudioVisibility));
            OnPropertyChanged(nameof(AudioPickerVisibility));
            OnPropertyChanged(nameof(AudioTextVisibility));
            OnPropertyChanged(nameof(AudioText));
        };
        SubtitleTracks.CollectionChanged += (_, _) => PickerChanged(nameof(SubtitleVisibility));

        // 媒体信息 is the same problem and not a picker: its own visibility only, without the pickers row's.
        // 分割线跟着这张表和下面那一行一起决定（见 OtherInfoRuleVisibility），所以这一份也归它。
        InfoRows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(InfoVisibility));
            OnPropertyChanged(nameof(MediaInfoVisibility));
            OnPropertyChanged(nameof(OtherInfoRuleVisibility));
        };
    }

    // ---------------------------------------------------------------- 头部

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleTip))]
    public partial string? Title { get; set; }

    /// <summary>
    /// Where the headline leads, or null when the headline is only a headline. On an episode page the
    /// title is the show's name rather than the episode's (see <see cref="ItemDetail.Title"/>), so it is
    /// a promise the reader can follow; on every other page the title names the page you are already on
    /// and the button is disabled by <see cref="CanOpenTitle"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleTip))]
    [NotifyCanExecuteChangedFor(nameof(OpenTitleCommand))]
    public partial EmbyItem? TitleLink { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SublineVisibility))]
    [NotifyPropertyChangedFor(nameof(SublineFontSize))]
    [NotifyPropertyChangedFor(nameof(SublineFontWeight))]
    [NotifyPropertyChangedFor(nameof(SublineBrush))]
    public partial string? Subline { get; set; }

    /// <summary>
    /// 大众分那一格：0–10 的数，屏上跟一枚星。旁边不再有「公众评分」那四个字 —— 图标自己说明这一格是谁给的
    /// （2026-11-15 用户令「两个评分不要文字，用图标表示平台」）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScoreVisibility))]
    [NotifyPropertyChangedFor(nameof(CommunityVisibility))]
    public partial string? CommunityScore { get; set; }

    /// <summary>影评指数那一格：百分数，屏上跟一枚番茄。两个槽各画各的，哪一槽没分就只收哪一格。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScoreVisibility))]
    [NotifyPropertyChangedFor(nameof(CriticVisibility))]
    public partial string? CriticScore { get; set; }

    /// <summary>
    /// 自检用：规矩说这两格该画什么。屏上那两格由绑定填，而「该是什么」只有视图模型算得出来 —— 探针拿这一份和屏上
    /// 比，两边一致才算这一格真的接上了。
    /// </summary>
    internal Emby.ScoreBadge CommunityBadge { get; private set; } = Emby.ScoreBadge.None;

    internal Emby.ScoreBadge CriticBadge { get; private set; } = Emby.ScoreBadge.None;

    /// <summary>
    /// 自检用：服务器在这个条目上到底给了什么评分字段。**只报不判** —— 有没有影评指数是服务器上装了哪些插件的
    /// 事，判它就是把一关的成败交给别人的配置。可它是这一关最值得读的一句：这台服务器有没有影评指数，从此每次
    /// 自检都自己答一遍。
    /// </summary>
    internal string ScoreFacts { get; private set; } = "还没读到条目";

    /// <summary>首播日期、时长、分级、季数, already joined. Empty is a row with nothing in it, not a gap.</summary>
    [ObservableProperty]
    public partial string? Facts { get; set; }

    /// <summary>
    /// 顶部悬浮栏副标题那一行：集号／季名、评分、类型、首播日期、时长（2026-11-16 用户令
    /// 「给悬浮栏上点东西」）。取值规则在 <see cref="ItemDetail.HeaderFacts"/>，季页在剧集那一层
    /// 回来后由 <see cref="ApplySeasonSeries"/> 再写一遍 —— 与 <see cref="Facts"/> 同一处时机。
    /// </summary>
    [ObservableProperty]
    public partial string? HeaderFacts { get; set; }

    /// <summary>
    /// 导演, the prose line under 简介. Empty for an item with no director credited, which collapses
    /// the line — same convention as every other string on this page. 商店模式不摆这一行（2026-11-17
    /// 用户令「去掉商店模式导演哪一行，把导演添加到演职人员列表里，排第一个」），沉浸模式照旧。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectorsVisibility))]
    [NotifyPropertyChangedFor(nameof(OverviewVisibility))]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    public partial string? Directors { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(VideoLineVisibility))]
    [NotifyPropertyChangedFor(nameof(ColumnVideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ColumnPickersVisibility))]
    public partial string? VideoLine { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroVisibility))]
    [NotifyPropertyChangedFor(nameof(StoreBackdropVisibility))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    public partial ImageSource? HeroImage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StillVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverShadeVisibility))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    public partial ImageSource? StillImage { get; set; }

    /// <summary>
    /// 这一页的封面还在路上 —— 那一格底下的流光问它（见 <c>Shimmer</c>）。
    /// <para>
    /// 存在的理由是那一格原来要等图到了才站住：从前它按「<see cref="StillImage"/> 有没有值」显隐，图没到时整格
    /// 收着，片名那一栏直接顶到板的内沿，图一到又整页往右挪一格 —— 画面上就是开页之后抖一下。现在这一格先以
    /// 空框站好（260×375 的兜底尺寸本来就占着带高，见 <see cref="FitStill"/>），底下一道光，图到了换成画面。
    /// </para>
    /// <para>
    /// 由取图那一趟自己抬起来、自己按下去（<see cref="LoadArtworkAsync"/> 起止那两句），所以「这条目没有封面」
    /// 和「这一张没取到」都不会让空框一直站着 —— 那两种收尾走的是同一条路，框跟着收，版面回到没有封面的那一档。
    /// 换条目时新一代那一趟会重新抬起，旧的一趟按代次比对，不把新的那一次按下去。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StillVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverShadeVisibility))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    public partial bool StillPending { get; set; }

    /// <summary>
    /// 徽标 or 横幅图 —— 剧名上方那一枚（「统一改为在剧名上方显示徽标」）。四种页面同一个位置，不再按页面的种类
    /// 分左上角右上角。服务器两种都没有的条目上是 null，那一格就空着 —— 片名那一行照旧把名字说全，这一页没有
    /// 一样东西等这张图。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlateVisibility))]
    public partial ImageSource? PlateImage { get; set; }

    /// <summary>
    /// 右上角那张艺术图 —— 「给集页面右上角添加艺术图」（2026-09-12）。哪一张归这儿是
    /// <see cref="ItemArtwork.Corner"/> 的事（这一集自己的，没有就借剧集那一层的）；这里只存解出来的那张。
    /// 电影、剧、集三页仅在沉浸模式显示（见 <see cref="CornerVisibility"/>），没有艺术图时收起。
    /// <para>
    /// 图到没到也算进带高（<see cref="HeroContent"/> 按 <c>CornerShown</c> 分档）：<see cref="ShowCorner"/> 先
    /// 排尺寸再换图，所以这一句把带高那几支一并喊上 —— 否则「尺寸没变、只是图来了」的那一次，带子会留在没有
    /// 这一角的那一档上。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CornerVisibility))]
    [NotifyPropertyChangedFor(nameof(StoreCornerArtVisibility))]
    [NotifyPropertyChangedFor(nameof(StoreArtWidth))]
    [NotifyPropertyChangedFor(nameof(HeroContent))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    public partial ImageSource? CornerImage { get; set; }

    /// <summary>
    /// 页面最底下那张横幅 —— 「在电影页面 剧页面 集页面的底部添加横幅」。哪一张归这儿是
    /// <see cref="ItemArtwork.Footer"/> 的事（这个条目自己的横幅图，而剧名上方那一枚已经用掉它时空着）；这里
    /// 只存解出来的那张。摆在哪儿用户点过名：整页最底下、演职人员那一排之后，滑到底才看得见。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FooterVisibility))]
    public partial ImageSource? FooterImage { get; set; }

    /// <summary>
    /// 页尾那张横幅这一次取的是哪一张 —— 自己的，还是借剧集那一层的（见 <see cref="ItemArtwork.Footer"/>）。
    /// null 就是「这一页没有」。自检读它：屏上那张图自己说不出它走了哪条路，而「借来的那一档到底走没走」正是这
    /// 一处唯一看不见的判断。
    /// </summary>
    public ArtworkRef? FooterPick { get; private set; }

    /// <summary>
    /// 这一页看得见的那一段有多宽，由视图在每次改尺寸时量给（<c>DetailPage.OnBodySizeChanged</c>）。它自己不上屏，
    /// 是两件事的自变量：紧凑版式换不换（<see cref="IsCompact"/>）、以及背景那一张画多高（<see cref="PictureHeight"/>）。
    /// <para>
    /// 量的是页面而不是窗口：将来哪一侧再长出占据宽度的东西，挤的也是页面这一头。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompact))]
    [NotifyPropertyChangedFor(nameof(Showcase))]
    [NotifyPropertyChangedFor(nameof(Narrow))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutWidth))]
    [NotifyPropertyChangedFor(nameof(BackdropShown))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(PaperMinHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(HeroArtVisibility))]
    [NotifyPropertyChangedFor(nameof(HeroPlainVisibility))]
    [NotifyPropertyChangedFor(nameof(HeroCardVisibility))]
    [NotifyPropertyChangedFor(nameof(HeroCardShown))]
    [NotifyPropertyChangedFor(nameof(ScrimVisibility))]
    [NotifyPropertyChangedFor(nameof(StillVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverShadeVisibility))]
    [NotifyPropertyChangedFor(nameof(CompactVisibility))]
    [NotifyPropertyChangedFor(nameof(StoreCoverActionsVisibility))]
    [NotifyPropertyChangedFor(nameof(CornerVisibility))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    [NotifyPropertyChangedFor(nameof(SheetPadding))]
    [NotifyPropertyChangedFor(nameof(SheetSpacing))]
    [NotifyPropertyChangedFor(nameof(BodyPanelPadding))]
    [NotifyPropertyChangedFor(nameof(ShowShelfLines))]
    [NotifyPropertyChangedFor(nameof(ColumnPickersVisibility))]
    [NotifyPropertyChangedFor(nameof(PickersVisibility))]
    [NotifyPropertyChangedFor(nameof(VideoLineVisibility))]
    [NotifyPropertyChangedFor(nameof(ColumnVideoVisibility))]
    [NotifyPropertyChangedFor(nameof(HeroContentAlignment))]
    [NotifyPropertyChangedFor(nameof(ColumnActionsVisibility))]
    [NotifyPropertyChangedFor(nameof(WideProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    [NotifyPropertyChangedFor(nameof(CardTailGapHeight))]
    [NotifyPropertyChangedFor(nameof(StoreBackdropHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(StoreTextWidth))]
    [NotifyPropertyChangedFor(nameof(StoreHeroWidth))]
    [NotifyPropertyChangedFor(nameof(StoreBackdropWidth))]
    [NotifyPropertyChangedFor(nameof(StoreCornerArtVisibility))]
    [NotifyPropertyChangedFor(nameof(StoreArtMargin))]
    [NotifyPropertyChangedFor(nameof(StoreArtWashHeight))]
    [NotifyPropertyChangedFor(nameof(StorePreviewMargin))]
    [NotifyPropertyChangedFor(nameof(HeroCardTopMargin))]
    [NotifyPropertyChangedFor(nameof(HeroCardBottomMargin))]
    [NotifyPropertyChangedFor(nameof(CornerMaxWidth))]
    [NotifyPropertyChangedFor(nameof(CornerMaxHeight))]
    public partial double PageWidth { get; set; }

    /// <summary>
    /// 这一页看得见的宽（窗口内容区，<c>Body.ActualWidth</c>）。与 <see cref="PageWidth"/> 不同：后者是排版用的
    /// 宽，商店档仍按窗口宽排（2026-11-17 起不再收进 1840 内容列，改由 <see cref="ContentGutterWidth"/> 把整列
    /// 内容收窄；2026-11-24 起再叠 1860 的卡片上限），这个数保留窗口真实宽 —— 右侧剧照／预告与<em>窗口右边缘</em>
    /// 之间的空隙据此随窗口不断加大（2026-11-17 用户令「加大背景图和右边窗口边缘之间的间距，跟随窗口不断变宽」）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StoreBackdropWidth))]
    [NotifyPropertyChangedFor(nameof(StoreBackdropHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(StorePreviewMargin))]
    [NotifyPropertyChangedFor(nameof(ContentGutterWidth))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(SheetPadding))]
    [NotifyPropertyChangedFor(nameof(HeroCardTopMargin))]
    [NotifyPropertyChangedFor(nameof(HeroCardBottomMargin))]
    [NotifyPropertyChangedFor(nameof(StoreContentWidth))]
    [NotifyPropertyChangedFor(nameof(StoreTextWidth))]
    [NotifyPropertyChangedFor(nameof(StoreHeroWidth))]
    [NotifyPropertyChangedFor(nameof(StoreArtMargin))]
    [NotifyPropertyChangedFor(nameof(CornerMaxWidth))]
    [NotifyPropertyChangedFor(nameof(CornerMaxHeight))]
    public partial double WindowWidth { get; set; }

    /// <summary>
    /// 整扇窗口的宽（<c>XamlRoot.Size.Width</c>，含左侧栏）—— 卡片与侧边栏／窗口边的间距按它判「窗口最宽」：
    /// 2K 屏最大化 2560 时左右各 300；侧栏拖宽只收窄内容列，不改变这个判定。0 表示还没量，退回内容区宽。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContentGutterWidth))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(SheetPadding))]
    [NotifyPropertyChangedFor(nameof(HeroCardTopMargin))]
    [NotifyPropertyChangedFor(nameof(HeroCardBottomMargin))]
    [NotifyPropertyChangedFor(nameof(StoreContentWidth))]
    [NotifyPropertyChangedFor(nameof(StoreTextWidth))]
    [NotifyPropertyChangedFor(nameof(StoreHeroWidth))]
    [NotifyPropertyChangedFor(nameof(StoreArtMargin))]
    [NotifyPropertyChangedFor(nameof(CornerMaxWidth))]
    [NotifyPropertyChangedFor(nameof(CornerMaxHeight))]
    public partial double FullWindowWidth { get; set; }

    /// <summary>
    /// 自检：「点封面进详情页要空等一趟服务器往返」那一条修好了没有，而且没修出新毛病来。三句话 —— 第一屏是拿点
    /// 进来那张卡片画的（落下的片名就是证据）、**这一整页只先画过一次**、那四张图**这一整页只取过一次**。
    /// <para>
    /// 三件屏上都看不出来。第一屏画得早不早，截图只能拍到已经载完的那一页。另两件是次数：图起 2 次是点一张封面进
    /// 来闪一下；先画 2 次说明重新读取时又拿卡片那一份盖了一遍，屏上是「标记为已观看」之后那个勾先跳回未看、一趟
    /// 往返之后才变回来 —— 两件都是一百毫秒的事，截图抓不住。所以这里报的是数，而自检会先重新读取一遍再问。
    /// </para>
    /// <para>
    /// 存根导航（集页那行剧名、演职人员那一排）故意不先画，那一档报「没先画」并且不判红 —— 见 <c>Preview</c>。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) PreviewRead()
    {
        if (_seed is { IsStub: true })
            return (true, $"存根导航（{_seed.Type}），故意不先画；图起了 {_artStarts} 次");

        var painted = _previewed is { Length: > 0 };
        var onceEach = _previews == 1 && _artStarts == 1;

        return (painted && onceEach,
            (painted ? $"第一屏用卡片画的，片名「{_previewed}」" : "第一屏没先画（片名是空的）")
                + $"；这一页先画了 {_previews} 次、图起了 {_artStarts} 次"
                + (onceEach
                    ? "（各一次 —— 完整条目回来没重取，重新读取也没拿卡片盖一遍）"
                    : _previews > 1
                        ? "，先画多于 1 次 —— 重新读取时又拿卡片那一份盖了一遍，那个勾会先跳回旧值"
                        : "，图多于 1 次 —— 完整条目回来把图白重取了一遍"));
    }

    /// <summary>
    /// 按钮跟的是「主体已经确认」而不是整页 Busy：剧集／相似推荐这些附属链还在读时，
    /// 已经成立的播放目标、已观看和收藏不该跟着一起等。首次读取、换条目和读取失败仍从 false 开始。
    /// </summary>
    private bool _actionsReady;
    private CardItem? _subjectStateCard;

    private void ObserveSubjectState(EmbyItem item)
    {
        if (_subjectStateCard is { } previous) previous.PropertyChanged -= OnSubjectStateChanged;
        _subjectStateCard = new CardItem(item, _images!, CardSize.PosterWidth);
        _subjectStateCard.PropertyChanged += OnSubjectStateChanged;
    }

    private void OnSubjectStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!Attached || !ReferenceEquals(sender, _subjectStateCard) || _detail is not { } item) return;
        if (args.PropertyName == nameof(CardItem.Watched)) Watched = item.IsWatched;
        if (args.PropertyName == nameof(CardItem.IsFavorite)) Favorite = item.UserData?.IsFavorite == true;
    }

    private bool CanAct => Attached && _actionsReady;

    private bool CanToggleWatched => CanAct;

    private bool CanFavorite => CanAct && FavoritesApplicable && _detail is { } item
        && item.Id == _seed?.Id && (item.Source is null || item.Source.Key == _scope!.Key);

    private bool CanPlay => CanAct && PlayTarget is not null;

    /// <summary>
    /// Not gated on <see cref="PageViewModel.Busy"/>, unlike the buttons: following the headline is
    /// navigation, same as pressing a card, and leaving a page that is still loading is a reasonable
    /// thing to want.
    /// </summary>
    private bool CanOpenTitle => TitleLink is not null;

    /// <inheritdoc />
    protected override void BusyChanged() => NotifyActionAvailability();

    private void NotifyActionAvailability()
    {
        PlayCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
        ToggleWatchedCommand.NotifyCanExecuteChanged();
        ToggleFavoriteCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- 载入

    /// <summary>
    /// Whether <see cref="Attach"/> has run. The five services arrive in that one call as non-nullable
    /// parameters, so this single question answers for all of them; past this gate they are dereferenced
    /// with <c>!</c>. <see cref="_seed"/> is a separate question — 「which item」 — and the loads ask both.
    /// </summary>
    private bool Attached => _active && _settings is not null && _scope?.IsAvailable == true;

    /// <summary>
    /// The live settings object, read through the service rather than copied: it is one instance for the
    /// process and the settings page edits it in place, so a snapshot taken here would go stale the moment
    /// 恢复上次播放位置 was switched off.
    /// </summary>
    private AppSettings Settings => _settings!.Settings;

    /// <summary>
    /// Handed the item to show, the shell it opens things through, the three services this page reads —
    /// the settings for the score source and the two playback preferences, the session for every round
    /// trip, and the image store for the shelves.
    /// </summary>
    internal void Attach(
        DetailRequest request,
        IShellActions actions,
        ISettingsService settings,
        EmbySession session,
        EmbyImageStore images)
    {
        Cancel();
        _browseVisit = new();
        _deletedItems.Clear();
        _deletedSourceIds.Clear();
        _deletedSourcePaths.Clear();
        _actionsReady = false;
        _announcedShapeType = null;
        _active = true;
        _heroCacheTicket = null;
        _heroTiming = null;
        _scope = images.CaptureScope(request.Item);
        _actions = actions;
        _seed = request.Item;
        _settings = settings;
        RefreshCardLayout();

        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(StillVisibility));
        OnPropertyChanged(nameof(CoverPlayVisibility));
        OnPropertyChanged(nameof(CoverShadeVisibility));
        OnPropertyChanged(nameof(CompactVisibility));
        _session = session;
        _images = images;
        _removed = request.Services?.GetService(typeof(RemovedMedia)) as RemovedMedia;
        _trailerLauncher = request.Services?.GetService(typeof(Platform.ISystemLauncher)) as Platform.ISystemLauncher;
        AttachBangumiRating(request.Services);

        // 版面高在这一句就定了下来，早于任何一次网络往返 —— 「点击主页封面后窗口会闪一下」说的就是这一句以前
        // 得等图。列表接口回来的条目已经带着 ImageTags，而这一页正是从那张列表上点进来的。
        HeroArt = SpreadsBackdrop(request.Item);

        var episodes = new CardShelf(UiText.Translate("更多单集"), images, CardSize.WideWidth, wide: true,
            captionLeft: true);
        var cast = new CardShelf(UiText.Translate("演职人员"), images, CardSize.CastWidth,
            wide: false, indicators: false);
        var seasons = new CardShelf(UiText.Translate("全部剧季"), images, CardSize.PosterWidth, wide: false);

        var similar = new CardShelf(UiText.Translate("更多类似"), images, CardSize.PosterWidth, wide: false);

        if (EpisodeShelf is { } previous) previous.Cards.CollectionChanged -= OnEpisodeCardsChanged;
        if (CastShelf is { } before) before.Cards.CollectionChanged -= OnCastCardsChanged;
        if (SeasonShelf is { } oldSeasons) oldSeasons.Cards.CollectionChanged -= OnSeasonShelfChanged;
        if (SimilarShelf is { } oldSimilar) oldSimilar.Cards.CollectionChanged -= OnSimilarCardsChanged;

        episodes.Cards.CollectionChanged += OnEpisodeCardsChanged;
        cast.Cards.CollectionChanged += OnCastCardsChanged;
        seasons.Cards.CollectionChanged += OnSeasonShelfChanged;
        similar.Cards.CollectionChanged += OnSimilarCardsChanged;

        EpisodeShelf = episodes;
        CastShelf = cast;
        SeasonShelf = seasons;
        SimilarShelf = similar;
        AnnounceAffordances();
    }

    /// <inheritdoc />
    private new bool IsCurrent(CancellationToken token) => Attached && base.IsCurrent(token);

    public override Task ReloadAsync() => LoadAsync();

    /// <summary>Re-reads the item and everything hanging off it. The one entry point; every path lands here.</summary>
    private async Task LoadAsync(string? committedNotice = null)
    {
        if (!Attached || _seed is not { } seed) return;
        if (_removed?.Hides(seed) == true)
        {
            ClearDeletedSubject();
            return;
        }

        var token = BeginLoad(_ => { ResetTrailers(); ResetExtras(); ResetBangumiRating(); });
        NavigationTiming.Mark("load-begin");

        try
        {
            // 先用点进来那张卡片画一屏，**在这一趟往返之前**。片名、副标题那一行类型、简介、已看和收藏、还有那四张
            // 图，卡片手上全都有（列表接口那份字段集就带着 Overview / ProductionYear / Genres / ImageTags），从前
            // 它们一律在等详情接口 —— 于是点一张封面进来先看一屏「正在读取」，而这是整个客户端里点得最多的动作。
            NavigationTiming.Mark("preview-begin");
            Preview(seed);
            NavigationTiming.Mark("preview-end");

            NavigationTiming.Mark("get-begin");
            var detail = await _scope!
                .ExecuteAsync((client, ct) => client.GetItemAsync(
                    seed.Id, ct, order: Settings.Playback.MediaSourceOrder), token).ConfigureAwait(true);
            NavigationTiming.Mark("get-end");
            if (!IsCurrent(token)) return;

            NavigationTiming.Mark("apply-begin");
            Apply(detail);
            if (!IsCurrent(token)) return;
            UpdateBangumiRatingSubject(detail);
            NavigationTiming.Mark("apply-end");

            // 更多类似 only needs the item this page is about, so it has no business waiting behind the
            // 剧季 → 单集 → 播放目标 chain — which is three round trips on a series page. Started here and
            // awaited at the end: one fewer trip on the way to a finished page, and it still has to be
            // finished before the page calls itself loaded. Started after Apply, which clears the shelf
            // it fills.
            var similar = LoadSimilarAsync(detail, token);
            var extras = LoadExtrasAvailabilityAsync();

            NavigationTiming.Mark("branch-begin");
            switch (detail.Type)
            {
                case EmbyItemType.Series:
                    await LoadSeriesAsync(detail, token).ConfigureAwait(true);
                    break;

                case EmbyItemType.Season:
                    // 季页背后那部剧与这一季的集同时起：大标题、点得回的剧名、类型和事实那一行都取剧的
                    // （见 ApplySeasonSeries），和集那一趟互不依赖。两趟都得在 EndLoad 之前落地 —— 页面说
                    // 自己加载完的时候，屏上那几行字就该是最终的；失败各自吞掉（剧取不到就少一行事实）。
                    var parent = LoadSeasonSeriesAsync(detail, token);
                    await LoadEpisodesAsync(detail, retarget: true, token).ConfigureAwait(true);
                    await parent.ConfigureAwait(true);
                    break;

                // An episode page lists its own siblings, which is what anyone who just finished one is
                // looking for. It keeps itself as the play target, so retarget is false.
                case EmbyItemType.Episode:
                    // 先取得季边界，再发布单季列表，避免特别篇先显示在 S00 后又跳到正片季。
                    await LoadSeasonShelfAsync(detail, token).ConfigureAwait(true);
                    await LoadEpisodesAsync(null, retarget: false, token).ConfigureAwait(true);
                    break;
            }
            NavigationTiming.Mark("branch-end");

            // Cannot throw: it swallows its own failures, on purpose — see its own note.
            NavigationTiming.Mark("similar-wait-begin");
            await similar.ConfigureAwait(true);
            NavigationTiming.Mark("similar-wait-end");
            await extras.ConfigureAwait(true);

            NavigationTiming.Mark("end-load-begin");
            EndLoad(token);
            NavigationTiming.Mark("end-load-end");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            NavigationTiming.Mark("load-error");
            Log.Warn(Category, "加载详情失败", error);
            if (!IsCurrent(token)) return;

            if (committedNotice is null) Report(UiText.Translate("加载详情失败"), error);
            else
            {
                var transient = error is EmbyUnreachableException || error is EmbyApiException { StatusCode: { } status }
                    && (int)status is >= 500 and <= 599;
                var severity = transient ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
                Notify(committedNotice, Failure.Describe(error), severity);
                _actions?.Notify($"{committedNotice}：{Failure.Describe(error)}", severity);
            }

            // Ready, not stuck: IsReady means the first load finished, whether it found anything or not,
            // and the startup self-check waits on it before it reads the page.
            NavigationTiming.Mark("end-load-begin");
            EndLoad(token);
            NavigationTiming.Mark("end-load-end");
        }
    }

    /// <summary>
    /// 用点进来那张卡片先画一屏，早于详情那一趟往返。只写卡片真的知道的那几样 —— 列表接口要的字段集
    /// （<c>EmbyFields.Browse</c>）带着 Overview、ProductionYear、Genres、Tags 和全部图片标签，所以片名、副标题
    /// 那一行类型、简介、已看与收藏、以及四张图在这一拍就都齐了。
    /// <para>
    /// **不写详情接口才有的那几样**：评分（CommunityRating）、事实那一行（分级、完结年份、工作室）、导演和演职
    /// 人员（People）、还有播放目标和它那三个文件选项（MediaSources）。那些字段在卡片上不是「空的」而是「没问过」
    /// —— 拿空值先画一遍，屏上就是一行事实凭空长出来、一个播放按钮先指着一个没有片源的目标。
    /// </para>
    /// <para>
    /// <see cref="Apply"/> 紧接着会用完整条目把整页重写一遍，包括这里写过的每一样；那时候相同的值不会再通知一次
    /// （生成的 setter 只在真变了的时候通知），而那四张图在图没变的时候整个留着（见 <see cref="Apply"/>）。
    /// </para>
    /// </summary>
    private void Preview(EmbyItem seed)
    {
        // **只在第一次载入时画。** 屏上已经有东西了就一个字都不许改：重新读取（「标记为已观看」之后那一次、手动
        // 刷新）走的是同一个 LoadAsync，而手上那张卡片是当初点进来时的那一份 —— 拿它盖一遍就是把整页退回旧值。
        // 看得见的那一处是那个勾：点「标记为已观看」之后它会先跳回未看，一趟往返之后才变回来；而那一趟要是失败
        // （服务器打个嗝），屏上就一直停在「未看」，可服务器上已经是看过了。
        if (_detail is not null) return;

        // 存根不够画一屏：集页那行剧名点过去、演职人员那一排点过去，交出来的只有 id、名字和类型（见
        // EmbyItem.IsStub）。拿它先画就是先写一遍「暂无简介」、头图的位置先空一下再长出来 —— 那是闪，不是快。
        if (seed.IsStub) return;

        _previews++;
        _detail = seed;

        // 这一页讲的是哪一类东西，从这一拍起就定了 —— 带子的高、名牌落哪个角、那一行文件选项开不开。少喊这一句的
        // 下场是第一屏用「没有条目」那一档的答案画，详情回来再跳一次。
        NavigationTiming.Mark("announce-begin");
        AnnounceShape();
        NavigationTiming.Mark("announce-end");

        // 这一份和 Apply 里那一段同源，所以两处的答案不会分叉 —— 这里少的正是「卡片答不出的那几样」。
        ApplyHeading(seed);
        Overview = ItemDetail.Prose(seed.Overview) is { Length: > 0 } prose ? prose : UiText.Translate("暂无简介。");

        Watched = seed.IsWatched;
        Favorite = seed.UserData?.IsFavorite == true;

        // 这一格先按上限盒摆（集页那一格 260×375，见 FitStill）；图到手再按它自己的形状收窄。
        _stillPixels = null;
        _cornerPixels = null;
        RefitArtwork();

        HeroArt = SpreadsBackdrop(seed);

        // 四张图现在就开始取 —— 它们是最慢的一样，而卡片手上的标签和详情接口给的是同一批。
        _art?.Cancel();
        _art?.Dispose();
        _art = new CancellationTokenSource();
        _artStarts++;
        NavigationTiming.Mark("art-start");
        _ = LoadArtworkAsync(seed, _art);

        _previewed = Title;
    }

    private void AnnounceAffordances()
    {
        OnPropertyChanged(nameof(TrailerVisibility));
        OnPropertyChanged(nameof(TailMinHeight));
        OnPropertyChanged(nameof(TrailerButtonVisibility));
        OnPropertyChanged(nameof(ExtraVisibility));
        OnPropertyChanged(nameof(FavoriteActionVisibility));
        OnPropertyChanged(nameof(CanOpenGenre));
        ToggleFavoriteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 「这一页讲的是哪一类东西」变了之后要重新问一遍的那一批算得属性。<see cref="Preview"/> 和
    /// <see cref="Apply"/> 都会核对 —— 前者是第一次（在这之前 <see cref="_detail"/> 是 null，那几个属性答的是
    /// 「没有条目」那一档），后者只在完整条目更正了类型时再通知。同类型刷新由字段和集合自己的通知更新内容。
    /// <para>
    /// 一处集中而不是散在两边：这几个属性的共同点是它们跟着**条目的种类**走，不跟着任何一个字段走，所以生成的
    /// setter 一个都不会替它们通知。少喊一个的下场是屏上某一格停在上一档 —— 编译看不见，测试也进不来。
    /// </para>
    /// <para>
    /// 剧名上方那枚徽标<em>不在</em>这一批里，从「统一改为在剧名上方显示徽标」那次起就不在了：它的显隐只问一句
    /// 「图解出来了没有」（见 <see cref="PlateVisibility"/>），而那一句跟着 <see cref="PlateImage"/> 自己的
    /// setter 走。从前名牌摆哪个角是按页面的种类分的，那时候它确实要在这儿喊一声。（右上角那张艺术图也是这一句
    /// 的老主顾 —— 2026-09-12 整个退场，连着那一问一起走了。）
    /// </para>
    /// </summary>
    private void AnnounceShape()
    {
        OnPropertyChanged(nameof(StoreMode));
        OnPropertyChanged(nameof(StoreBackdropVisibility));
        OnPropertyChanged(nameof(StoreCornerArtVisibility));
        OnPropertyChanged(nameof(StoreArtHeight));
        OnPropertyChanged(nameof(StoreArtWidth));
        OnPropertyChanged(nameof(StoreArtMargin));
        OnPropertyChanged(nameof(StoreArtWashHeight));
        OnPropertyChanged(nameof(StoreTextWidth));
        OnPropertyChanged(nameof(StoreHeroWidth));
        OnPropertyChanged(nameof(StoreCoverActionsVisibility));
        OnPropertyChanged(nameof(ColumnWatchedLabelsVisibility));
        AnnounceAffordances();
        // 能力跟来源和活动状态走，每次都重问；版式只在本访问首次确定或类型改变时整批通知。
        // 不能读 ItemType：它会回退到 seed，让存根首次 Apply 被误认为已经通知过。
        // 单独记字符串也能发现同一个可变 DTO 的 Type 被原地更正。
        var type = _detail?.Type;
        if (type is not null && type == _announcedShapeType) return;
        _announcedShapeType = null;
        var lifetime = _lifetime;
        RefreshCardLayout();
        RefitArtwork();
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(StillVisibility));
        OnPropertyChanged(nameof(CoverPlayVisibility));
        OnPropertyChanged(nameof(CoverShadeVisibility));
        OnPropertyChanged(nameof(CompactVisibility));

        // 单集 changes shape with the kind of page this is, and that is a fact about the item rather than
        // about the shelf — no collection has changed here, so nothing else would say it. Raised right after
        // the assignment, before anything can read a visibility off the item that is no longer showing.
        OnPropertyChanged(nameof(EpisodeListVisibility));
        OnPropertyChanged(nameof(EpisodeStripVisibility));
        OnPropertyChanged(nameof(CanPickEpisodeSeason));

        // 带子的高也跟着页面的种类走（集页按里面那一叠实测给，见 HeroHeight），那一带集摆在图上还是纸上同理。
        // 同样是「条目的事」而不是「谁的值变了」：从一部电影翻到一集时 HeroArt 和视口都可能一个字没改，
        // 那两处的通知一次都不会来。
        OnPropertyChanged(nameof(HeroLayoutHeight));
        OnPropertyChanged(nameof(HeroHeight));
        OnPropertyChanged(nameof(StoreAmbientHeight));
        OnPropertyChanged(nameof(ScrimHeight));
        OnPropertyChanged(nameof(BodyMinHeight));
        OnPropertyChanged(nameof(TailMinHeight));
        OnPropertyChanged(nameof(PaperMinHeight));
        // 「这一页是不是电影/剧/季」也是沉浸版式（Showcase）和窄窗紧凑（Squeeze）的一句话；从一集翻到一部剧时
        // HeroArt 和视口可能一个字没改，那两处的通知一次都不会来。TailMinHeight / PaperMinHeight 读它，一并重喊。
        OnPropertyChanged(nameof(Showcase));
        OnPropertyChanged(nameof(Narrow));
        OnPropertyChanged(nameof(Squeeze));
        OnPropertyChanged(nameof(HeroContent));
        OnPropertyChanged(nameof(TailSpacing));
        OnPropertyChanged(nameof(TailPanelPadding));
        OnPropertyChanged(nameof(SheetPadding));
        OnPropertyChanged(nameof(SheetSpacing));
        OnPropertyChanged(nameof(BodyPanelPadding));
        OnPropertyChanged(nameof(ShowShelfLines));
        OnPropertyChanged(nameof(PictureHeight));
        OnPropertyChanged(nameof(HeroInset));
        OnPropertyChanged(nameof(TailInset));
        OnPropertyChanged(nameof(HeroCardTopMargin));
        OnPropertyChanged(nameof(HeroCardBottomMargin));
        OnPropertyChanged(nameof(TailMargin));
        OnPropertyChanged(nameof(OverviewPanelPadding));
        OnPropertyChanged(nameof(CardTailGapHeight));
        OnPropertyChanged(nameof(HeroRoom));

        // 集页那块面板、以及它替掉的两层（头图的底色和带子下沿的罩子），三句判据里都有一句是「这一页是不是
        // 集页」，所以和上面那五个同宗：从一集翻到一部电影时 HeroArt 和视口可能一个字没改。
        OnPropertyChanged(nameof(HeroCardVisibility));
        OnPropertyChanged(nameof(HeroCardShown));
        OnPropertyChanged(nameof(HeroPlainVisibility));
        OnPropertyChanged(nameof(ScrimVisibility));

        // 片名那一叠靠上还是靠下（HeroContentAlignment）也是这句「是不是集页」的一句话，同一宗。
        OnPropertyChanged(nameof(HeroContentAlignment));
        OnPropertyChanged(nameof(CoverAlignment));

        // 片名那一栏里的那排键和那一条断点进度（ColumnActions/WideProgress）如今只按宽窄收放
        // （PageWidth 那一头有通知），跟「是不是集页」不再相干；还相干的是「视频：…」那一行让不让位给
        // 片名那一栏的 chips（VideoLineVisibility），以及文件选项那一行是搬在片名那一栏里还是在尾部
        // （两份只有一份在屏上）。
        OnPropertyChanged(nameof(ColumnActionsVisibility));
        OnPropertyChanged(nameof(WideProgressVisibility));
        OnPropertyChanged(nameof(ColumnPickersVisibility));
        OnPropertyChanged(nameof(VideoLineVisibility));
        OnPropertyChanged(nameof(ColumnVideoVisibility));

        // 那一行文件选项跟着播放键的落点开合（见 PickersVisibility）：落点是空的（人物页、集还没回来）就收起来。
        // 轨道那几个集合是上一个条目留下的，从一部剧翻到一集时它们可能一个都没变，那边的通知一次不会来。
        OnPropertyChanged(nameof(PickersVisibility));

        // 连播那颗跟着页面的种类收放（电影不画，见 ContinueVisibility）：从一部电影翻到一部剧时别的通知
        // 一次都不会来，这里不喊它就停在上一颗的状态。商店开关与沉浸药丸各自那一份同理。
        OnPropertyChanged(nameof(ContinueVisibility));
        OnPropertyChanged(nameof(StoreContinueVisibility));
        OnPropertyChanged(nameof(ColumnContinueVisibility));

        // 页尾那张横幅只摆在三种页面上（电影、剧、集，见 FooterVisibility），也就是跟着页面的种类走。图本身可能
        // 还是上一个条目那张，那边的通知一次不会来。
        OnPropertyChanged(nameof(FooterVisibility));

        // 右上角那张艺术图只摆在集页上（见 CornerVisibility），同一句话对它也成立。
        OnPropertyChanged(nameof(CornerVisibility));

        // 头两行的那两格也读「这一页是不是季页」（见 SublineVisibility：季页的季名和类型行同时画出来）。
        // 从别的页面翻到季、或者从季翻走时，Subline 和 SublineGenres 可能一个字都没改 —— 那两处的通知
        // 一次不会来，屏上就停在上一档：季页只剩一行孤零零的季名，类型那一行不见了。
        OnPropertyChanged(nameof(SublineVisibility));
        OnPropertyChanged(nameof(GenreVisibility));

        // 中途通知失败不能记成完成；处理器若重新 Attach，也不能把旧访问的类型写回新访问。
        if (lifetime == _lifetime) _announcedShapeType = type;
    }

    /// <inheritdoc />
    public override void Cancel()
    {
        _imagePresentation = Task.CompletedTask;
        if (_subjectStateCard is { } card) card.PropertyChanged -= OnSubjectStateChanged;
        _subjectStateCard = null;
        _active = false;
        _actionsReady = false;
        DetachBangumiRating();
        ResetTrailers();
        ResetExtras();
        _versionLoad?.Cancel();
        _lifetime++;
        base.Cancel();
        _art?.Cancel();
        // 还在路上的那趟重糊也别让它回来把图换掉 —— 页面都走了。
        _blurCancel?.Cancel();
        // Frame can still measure the departing page. Clearing this deferred source prevents a late
        // GetAt from creating a new current-account card and restarting its image request after leave.
        EpisodeShelf?.Clear();
        BusyChanged();
        AnnounceAffordances();
        _heroTiming = null;
        _heroCacheTicket = null;
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        Cancel();
        _bangumiRatingLoads.Dispose();
        base.Dispose();

        _art?.Cancel();
        _art?.Dispose();
        _art = null;
        _blurCancel?.Cancel();
        _blurCancel?.Dispose();
        _blurCancel = null;
        _heroTiming = null;
        _heroCacheTicket = null;
    }
}
