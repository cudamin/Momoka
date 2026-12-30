using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.AniBt;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotMediaEpisodeRow(MoviePilotMediaEpisode episode, bool? exists, Action search) : ObservableObject
{
    public MoviePilotMediaEpisode Episode { get; } = episode;
    public string Title => Episode.Title;
    public string Overview => Episode.Overview;
    public Visibility OverviewVisibility => string.IsNullOrWhiteSpace(Overview) ? Visibility.Collapsed : Visibility.Visible;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Meta))]
    public partial bool? Exists { get; set; } = exists;
    public string Meta => string.Join(" · ", new[]
    {
        Episode.AirDate, Episode.Vote is > 0 ? $"★ {Episode.Vote:0.0}" : "",
        UiText.Translate(Exists switch { true => "已入库", false => "缺失", _ => "入库状态未知" })
    }.Where(value => value.Length > 0));
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    public partial BitmapImage? Artwork { get; set; }
    public Visibility ArtworkVisibility => Artwork is null ? Visibility.Collapsed : Visibility.Visible;
    public IRelayCommand SearchCommand { get; } = new RelayCommand(search);
}

public sealed partial class MoviePilotMediaSeasonRow(MoviePilotMediaSeason season, MoviePilotSubscription? subscription,
    Action<MoviePilotMediaSeasonRow> expand, Action<MoviePilotMediaSeasonRow> subscribe,
    MoviePilotSubscribeMode defaultMode = MoviePilotSubscribeMode.Normal) : ObservableObject
{
    public MoviePilotMediaSeason Season { get; } = season;
    public MoviePilotSubscription? Subscription { get; } = subscription;
    public bool IsMovie { get; init; }
    public string Title => IsMovie ? Season.Name : Season.Number == 0
        ? UiText.Translate("第 0 季 · 特别篇") : UiText.Format("第 {0} 季", Season.Number);
    public string PickerTitle => IsMovie ? Season.Name : Season.PickerLabel;
    public string AirDateText => DateOnly.TryParseExact(Season.AirDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.None, out var date) ? $"首播于 {date:yyyy年M月d日}" : Season.AirDate.Length > 0 ? "首播于 " + Season.AirDate : "";
    public string RatingText => Season.Vote is > 0 and <= 10 ? $"★ {Season.Vote:0.#}" : "";
    public string EpisodeCountText => $"{Season.EpisodeCount} 集";
    public Visibility AirDateVisibility => AirDateText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RatingVisibility => RatingText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Summary => (IsMovie ? "电影" : $"{Season.EpisodeCount} 集") + (Season.AirDate.Length > 0 ? $" · 首播于 {Season.AirDate}" : "") + (Season.Vote is > 0 ? $" · ★ {Season.Vote:0.0}" : "");
    public string EpisodeCountLabel => Season.EpisodeCount == 1 ? UiText.Translate("1 集") : UiText.Format("{0} 集", Season.EpisodeCount);
    public string SeasonMeta => string.Join(" · ", new[] { Season.AirDate.Length > 0 ? $"首播于 {Season.AirDate}" : "", Season.Vote is > 0 ? $"★ {Season.Vote:0.0}" : "" }.Where(value => value.Length > 0));
    public Visibility SeasonMetaVisibility => SeasonMeta.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string SubscribeLabel => CurrentSubscription is null ? UiText.Translate("未订阅")
        : UiText.Format("已订阅 · {0}", UiText.Translate(MoviePilotSubscriptionPlan.ModeLabel(MoviePilotSubscriptionPlan.Mode(CurrentSubscription))));
    public Visibility SubscriptionVisibility => CurrentSubscription is null ? Visibility.Collapsed : Visibility.Visible;
    public string HeartGlyph => CurrentSubscription is null ? "\uEB51" : "\uEB52";
    public ObservableCollection<MoviePilotMediaEpisodeRow> Episodes { get; } = [];
    [ObservableProperty] public partial BitmapImage? Poster { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(HeaderStatus), nameof(StatusBrush))]
    internal partial int? InLibraryCount { get; set; }

    // 选季与画刷仍读原状态。详情只翻固定状态和计数模板，不从展示文字反推入库数。
    public string Status => LibraryState(null);
    private string LibraryState(Func<string, string>? translate)
    {
        string Text(string key) => translate?.Invoke(key) ?? key;
        if (InLibraryCount is not { } count) return Text("入库状态未知");
        if (count == 0) return Text("缺失");
        if (count >= Season.EpisodeCount && Season.EpisodeCount > 0) return Text("已入库");
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, Text("部分入库 · {0} / {1} 集"), count, Season.EpisodeCount);
    }

    /// <summary>缺失／部分入库／已入库分别用错误、警告和强调色；状态未知用暗字。</summary>
    public Brush? StatusBrush => Status switch
    {
        "缺失" => Paint("EgPanelDangerTextBrush"),
        "已入库" => Paint("AccentTextFillColorPrimaryBrush"),
        _ when Status.StartsWith("部分入库", StringComparison.Ordinal) => Paint("EgWarningBrush"),
        _ => Paint("EgTextDimBrush")
    };
    private static Brush? Paint(string key) => Application.Current?.Resources.TryGetValue(key, out var found) == true ? found as Brush : null;

    /// <summary>
    /// 订阅季的折叠栏直接装这条订阅的文件统计（用户令 2026-10-12）。订阅详情的视图模型由
    /// <see cref="MoviePilotMediaSeasonsView"/> 挂到匹配季号的这一行上：它既是「这一季装文件统计」的标志
    /// （媒体侧据此跳过通用集列表），也带来下面几项显示快照。不走嵌套 x:Bind（bind 基线只许减），
    /// 数值由视图推进来，<see cref="FilesEpisodes"/> 与订阅视图模型共享同一个集合实例，筛选原地生效。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesHostVisibility), nameof(MediaEpisodesVisibility),
        nameof(MediaEpisodeNoticeVisibility), nameof(HeaderStatus), nameof(HeaderRemainder))]
    public partial MoviePilotSubscriptionsViewModel? Files { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderStatus), nameof(HeaderRemainder))]
    public partial string FilesSummary { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesPlaybackStatusVisibility))]
    public partial string FilesPlaybackStatus { get; set; } = "";
    public Visibility FilesPlaybackStatusVisibility => FilesPlaybackStatus.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesEmptyNoticeVisibility))]
    public partial string FilesEmptyNotice { get; set; } = "";
    public Visibility FilesEmptyNoticeVisibility => FilesEmptyNotice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    [ObservableProperty] public partial int FilesFilterIndex { get; set; }
    [ObservableProperty] public partial ObservableCollection<MoviePilotSubscriptionEpisodeRow>? FilesEpisodes { get; set; }
    // 空筛选结果也要能切回「全部」。只有整份统计没有集范围时才用刷新入口替换筛选器。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesHostVisibility))]
    public partial bool HasFileRange { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilesRetryVisibility))]
    public partial IAsyncRelayCommand? FilesRetryCommand { get; set; }
    public Visibility FilesRetryVisibility => FilesRetryCommand is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FilesHostVisibility => Files is not null && HasFileRange ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MediaEpisodesVisibility => Files is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MediaEpisodeNoticeVisibility => Files is null && EpisodeNotice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    // 订阅按自己的目标范围统计；只在季标题显示一次，加载和失败提示也沿用同一来源。
    public string HeaderStatus => Files is null ? LibraryState(UiText.Translate) : FilesSummary;
    public string HeaderRemainder => Files?.FileRemainder ?? "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EpisodeNoticeVisibility), nameof(MediaEpisodeNoticeVisibility))]
    public partial string EpisodeNotice { get; set; } = UiText.Translate("展开后加载剧集");
    public Visibility EpisodeNoticeVisibility => EpisodeNotice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    [ObservableProperty] public partial bool Expanded { get; set; }
    [ObservableProperty] public partial bool Selected { get; set; } = subscription is not null;
    [ObservableProperty] public partial int ModeIndex { get; set; } = (int)(subscription is null ? defaultMode : MoviePilotSubscriptionPlan.Mode(subscription));
    /// <summary>用户亲手点过这一季的模式；入库状态迟到或不可用时，只有这种选择才不需要状态背书。</summary>
    public bool ModeTouched { get; private set; }
    internal void MarkModePicked()
    {
        if (ModeTouched) return;
        ModeTouched = true;
        OnPropertyChanged(nameof(ModeTouched));
    }
    public string ModeGroup => "mode-" + GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool NormalMode { get => ModeIndex == 0; set { if (value) ModeIndex = 0; } }
    public bool EpisodesMode { get => ModeIndex == 1; set { if (value) ModeIndex = 1; } }
    public bool FullMode { get => ModeIndex == 2; set { if (value) ModeIndex = 2; } }
    partial void OnModeIndexChanged(int value) { OnPropertyChanged(nameof(NormalMode)); OnPropertyChanged(nameof(EpisodesMode)); OnPropertyChanged(nameof(FullMode)); }
    [ObservableProperty] public partial bool Editable { get; set; } = true;
    public Visibility SelectedVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubscribeLabel), nameof(SubscriptionVisibility), nameof(HeartGlyph))]
    public partial MoviePilotSubscription? CurrentSubscription { get; set; } = subscription;
    partial void OnSelectedChanged(bool value) => OnPropertyChanged(nameof(SelectedVisibility));
    partial void OnExpandedChanged(bool value) { if (value) expand(this); }
    public IRelayCommand SubscribeCommand => new RelayCommand(() => subscribe(this));
}

/// <summary>媒体详情与季选择共用读取流程，弹窗持有独立实例，草稿不会改动详情页或远程订阅。</summary>
public sealed partial class MoviePilotMediaViewModel : PageViewModel
{
    private MoviePilotService? _service;
    private MoviePilotMedia? _media;
    private BitmapImage? _connectedPoster;
    private string? _connectedPosterUrl;
    private EmbySessionScope? _playbackScope;
    private EmbyItem? _trailerSubject;
    private CancellationTokenSource? _trailerLookup;
    private Func<string, CancellationToken, Task<byte[]>>? _fetchImage;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _groupLoad;
    private CancellationTokenSource? _detailImages;
    private CancellationTokenSource? _seasonImages;
    private readonly HashSet<MoviePilotMediaSeasonRow> _loadingEpisodes = [];
    // null 表示尚未成功读取。已读到空清单才可以按「未订阅」生成新增计划。
    private MoviePilotMediaSubscriptions? _subscriptions;

    /// <summary>
    /// 资料卡「订阅季数」沿用整部作品的记录数，按钮另按当前剧集组去重计季。
    /// 订阅状态还没读到时给 0：那一行由「有没有值」决定画不画，不拿上一部作品的旧计数冒充。
    /// </summary>
    internal int SubscriptionSeasonCount => _subscriptions?.RecordCount ?? 0;
    private IReadOnlyDictionary<int, IReadOnlySet<int>>? _existing;
    private Action<int?, int?>? _search;
    private Action<int?>? _subscribe;
    private bool _picker;
    private int? _preselect;
    private bool _initialSelection;
    private bool _libraryStatesKnown;
    private MoviePilotSubscribeMode _defaultSubscribeMode = MoviePilotSubscribeMode.Normal;
    private readonly Dictionary<(string Group, int Season), (MoviePilotSeasonChoice Choice, bool Touched)> _seasonDrafts = [];
    private bool Live => _service is { Available: true } && _media is not null && _lifetime is { IsCancellationRequested: false }
        && _service.IsCurrentConnection(_media.ConnectionStamp);

    public ObservableCollection<MoviePilotEpisodeGroupRow> Groups { get; } = [];
    public ObservableCollection<MoviePilotMediaSeasonRow> Seasons { get; } = [];
    public ObservableCollection<MoviePilotMediaFact> Facts { get; } = [];
    public ObservableCollection<MoviePilotMediaLink> Links { get; } = [];
    public MoviePilotMediaDetail? Detail { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailErrorVisibility), nameof(DetailContentVisibility))]
    public partial string DetailError { get; set; } = "";
    public Visibility DetailErrorVisibility => Show(!Busy && Detail is null && DetailError.Length > 0);
    public Visibility DetailContentVisibility => Show(DetailErrorVisibility != Visibility.Visible);

    private void AnnounceDetailState()
    {
        OnPropertyChanged(nameof(DetailErrorVisibility));
        OnPropertyChanged(nameof(DetailContentVisibility));
    }

    /// <summary>
    /// 首次详情尚未返回。与媒体详情页一样，只在封面位置显示局部流光，已有内容刷新时保持可见。
    /// </summary>
    public bool InitialLoading => Busy && _firstDetailLoad && Detail is null;

    /// <summary>这一趟是不是这台媒体的头一次详情读取；<see cref="InitialLoading"/> 只认头一次。</summary>
    private bool _firstDetailLoad;

    /// <summary>首次加载状态的两个自变量：<see cref="PageViewModel.Busy"/> 与详情是否已到。</summary>
    private void AnnounceInitialLoading()
    {
        OnPropertyChanged(nameof(InitialLoading));
        AnnouncePosterLoading();
    }

    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadMoreVisibility), nameof(OverviewTipVisibility))]
    public partial string Overview { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverviewMaxLines), nameof(OverviewTrimming), nameof(ReadMoreText),
        nameof(ReadMoreVisibility))]
    public partial bool OverviewExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadMoreVisibility), nameof(OverviewTipVisibility))]
    public partial bool OverviewTrimmed { get; set; }

    // 2026-12-21 沉浸模式退役：MoviePilot 订阅详情只剩简洁（商店）版式，Plain 恒成立。
    public int OverviewMaxLines => 2;
    public TextTrimming OverviewTrimming => TextTrimming.CharacterEllipsis;
    public string ReadMoreText => UiText.Translate(OverviewExpanded ? "收起" : "阅读更多");
    public Visibility ReadMoreVisibility => Visibility.Collapsed;
    public Visibility OverviewTipVisibility => Show(OverviewTrimmed && !string.IsNullOrWhiteSpace(Overview));

    [RelayCommand]
    private void ToggleOverview() => OverviewExpanded = !OverviewExpanded;

    [ObservableProperty] public partial string Tagline { get; set; } = "";
    [ObservableProperty] public partial string Meta { get; set; } = "";
    [ObservableProperty] public partial string Rating { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PosterEmptyVisibility), nameof(PosterPending))]
    public partial BitmapImage? Poster { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackdropVisibility), nameof(BackdropHeight), nameof(HeroMinHeight),
        nameof(StoreBackdropHeight), nameof(StoreAmbientHeight), nameof(StoreTailHeight))]
    public partial BitmapImage? Backdrop { get; set; }
    internal HeroPictureLoader.HeroPixels? BackdropPixels { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StoreTailHeight))]
    internal partial bool BackdropPending { get; private set; }
    private bool _posterLoading;
    public bool PosterPending => Poster is null && (InitialLoading || _posterLoading);
    public Visibility PosterEmptyVisibility => Show(Poster is null && !PosterPending);

    private void SetPosterLoading(bool value)
    {
        if (_posterLoading == value) return;
        _posterLoading = value;
        AnnouncePosterLoading();
    }

    private void AnnouncePosterLoading()
    {
        OnPropertyChanged(nameof(PosterPending));
        OnPropertyChanged(nameof(PosterEmptyVisibility));
    }

    /// <summary>
    /// 沉浸模式退役（2026-12-21）后订阅详情不再铺整屏背景图，这一层恒收起；商店装饰背景走 Store 那一支。
    /// </summary>
    public Visibility BackdropVisibility => Visibility.Collapsed;

    /// <summary>
    /// 背景那张位图的高 ÷ 宽（16:9 是 0.5625），图解出来时跟着 <see cref="Backdrop"/> 一起换。它喂背景
    /// 盒高（<see cref="BackdropHeight"/>）：用户令 2026-10-13「参考电影页面的背景图修改订阅页面的背景图」
    /// —— 电影详情页那张是「宽的窗口上铺满第一屏、窄下来整张等比缩小」，按的就是图自己的形状
    /// （<c>DetailViewModel.HeroHeightRatio</c> 同一套账）。图还没解出来时按 16:9 兜底：背景那几张全是横图，
    /// 第一帧按它布、真图到了再修正。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackdropHeight), nameof(HeroMinHeight))]
    public partial double BackdropRatio { get; set; } = 9d / 16;

    /// <summary>
    /// 这一页看得见的那一段有多宽／多高，由页面在每次改尺寸时量给
    /// （<c>MoviePilotSubscriptionPage.OnDetailScrollSizeChanged</c>）。背景那张画多高、尾部让开多少都问它。
    /// 0 是「还没量」（第一次布局之前），<see cref="DetailHero.PictureHeight"/> 按那个档给。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackdropHeight), nameof(HeroMinHeight), nameof(BodySheetPadding),
        nameof(HeaderPadding), nameof(ContentGutterWidth), nameof(StorePageWidth), nameof(StoreBackdropWidth),
        nameof(StoreBackdropHeight), nameof(StoreAmbientHeight), nameof(StorePreviewMargin), nameof(StoreWide),
        nameof(StoreTailHeight))]
    public partial double PageWidth { get; set; }

    /// <summary>
    /// 整扇窗口的宽（<c>XamlRoot.Size.Width</c>，含左侧栏）—— 卡片与侧边栏／窗口边的间距按它判「窗口最宽」：
    /// 2K 屏最大化 2560 时左右各 300；侧栏拖宽只收窄内容列，不改变这个判定。0 表示还没量，退回内容区宽。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BodySheetPadding), nameof(HeaderPadding), nameof(ContentGutterWidth))]
    public partial double FullWindowWidth { get; set; }

    /// <inheritdoc cref="PageWidth"/>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackdropHeight), nameof(HeroMinHeight))]
    public partial double Viewport { get; set; }

    /// <summary>
    /// 头部那一叠（封面、片名、操作、资料卡、简介）连上下留白实测有多高，由页面量给
    /// （<c>MoviePilotSubscriptionPage.OnHeroContentSizeChanged</c>）。它是背景盒高的下限：图比这一叠矮的话，
    /// 头部的下半截就落到图外面那段页底色上，而压在图上那几行字用的是固定浅墨（<c>EgOnScrim*</c>），
    /// 在那里读不出来。同电影详情页 <c>DetailViewModel.HeroRoom</c>。
    /// <para>
    /// 量的是头部里面那一叠、不是让它让开高度的那一层（<c>HeroSection</c>）—— 那一层的高由
    /// <see cref="HeroMinHeight"/> 定，拿它当自变量就成了自己喂自己。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackdropHeight), nameof(HeroMinHeight), nameof(StoreBackdropHeight),
        nameof(StoreAmbientHeight), nameof(StoreTailHeight))]
    public partial double HeroBandHeight { get; set; }

    /// <summary>
    /// 背景那一层被顶上窗口上沿的那一截（标题栏加页面在窗口里的偏移，见
    /// <c>MoviePilotSubscriptionPage.LiftBackdrop</c>）。滚动内容的坐标比窗口坐标低这一截，所以「图的下沿」
    /// 折进内容坐标要减掉它 —— 不减的话尾部永远多让出一截标题栏高的空画面（同电影详情页
    /// <c>DetailViewModel.HeaderLift</c>）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroMinHeight))]
    public partial double HeaderLift { get; set; }

    /// <summary>
    /// 背景那一张这次画多高 —— 常态走 <see cref="DetailHero.PictureHeight"/>：宽的窗口上被视口封顶、照旧铺满
    /// 第一屏；窄到「页宽 × 图的高宽比」够不着视口之后整张等比缩小、一像素不裁。下限是头部那一叠的实测高，
    /// 别让压在图上那几行字落到图外面去。
    /// <para>
    /// 沉浸档（<see cref="Showcase"/>）里直接铺到窗口下沿（<see cref="DetailHero.ImmersivePictureHeight"/>）：
    /// 那一档正文纸面变成半透明洗色，背景要从片名一直透到页尾。商店模式另有装饰背景，这个数不参与商店布局。
    /// </para>
    /// </summary>
    public double BackdropHeight => DetailHero.PictureHeight(PageWidth, BackdropRatio, Viewport, HeroBandHeight);

    /// <summary>头部按内容量高，背景图不会给正文增加首屏占位。</summary>
    public double HeroMinHeight => 0;

    /// <summary>
    /// 商店档装饰背景与右侧剧照／预告的取宽基准：与媒体详情页同一档，最多按 <see cref="DetailHero.StoreCardMaxWidth"/>
    /// （1860，与主页轮播同一个上限）算（2026-11-17 起内容列本身已经铺满窗口，收窄由
    /// <see cref="ContentGutterWidth"/> 管，这个数只留给装饰画面的大小）。
    /// </summary>
    public double StorePageWidth => Math.Min(DetailHero.StoreCardMaxWidth, PageWidth);

    // 从完整窄窗背景逐渐收至右上角的 16:9 画框。宽窗的画框和预告沿用相同尺寸和边距。
    private const double BackdropTransitionStart = 760;
    private const double OverviewTransitionStart = 840;
    internal double BackdropTransition => Ramp(PageWidth, BackdropTransitionStart, DetailHero.StoreWideFloor);
    internal double OverviewTransition => Ramp(PageWidth, OverviewTransitionStart, DetailHero.StoreWideFloor);

    private double BlendBackdrop(double narrow, double wide) => narrow + (wide - narrow) * BackdropTransition;

    public double StoreBackdropWidth => StoreWide ? DetailHero.StoreBackdropWidth(StorePageWidth)
        : BlendBackdrop(StorePageWidth, TrailerPreview.BackgroundWidth(StorePageWidth));

    public double StoreBackdropHeight
    {
        get
        {
            if (StoreWide) return DetailHero.StoreBackdropHeight(StorePageWidth, HeroBandHeight);
            // 先解除图高对正文的依赖，随后才允许简介根据图底放宽，避免行数与图高反复影响对方。
            var cover = DetailHero.StoreBackdropHeight(StorePageWidth, HeroBandHeight);
            var minimum = DetailHero.StoreBackdropHeight(StorePageWidth, 0);
            var height = cover + (minimum - cover) * Ramp(PageWidth, BackdropTransitionStart, OverviewTransitionStart);
            return BlendBackdrop(height, TrailerPreview.BackgroundHeight(StorePageWidth));
        }
    }

    /// <summary>
    /// 环境底跟剧照盒同高，在画面下沿收口 —— 同媒体详情页 <see cref="DetailViewModel.StoreAmbientHeight"/>。
    /// <para>
    /// 2026-12-03 用户令「收窄窗口时，背景图下方的渐变太亮了」：原先取「剧照盒」与头部内容里更高的一个，
    /// 宽版式下资料卡那一叠比 16:9 的剧照高，画面下沿到资料卡底部之间就留出一条亮的环境色渐变；窗口
    /// 越窄剧照越矮，这条越显眼。收成剧照盒高之后，遮罩在画面下沿收干，下面的内容落到页面底色上。
    /// </para>
    /// </summary>
    public double StoreAmbientHeight => StoreBackdropHeight;

    /// <summary>
    /// 剧照、预告与亚克力视口共用的右边距。2026-11-17 用户令「加大背景图和右边窗口边缘之间的间距，
    /// 跟随窗口不断变宽」：画面大小仍按 1860 的内容基准，右沿那道缝由
    /// <see cref="DetailHero.StorePreviewEdgeGap"/> 按窗口宽给。内容列与窗口同宽（2026-11-17 起不再收进
    /// 1840 居中），所以这一份就是相对窗口右沿的距离。
    /// </summary>
    public Thickness StorePreviewMargin => new(0, 0, StoreWide ? DetailHero.StorePreviewRightMargin(PageWidth, PageWidth)
        : BlendBackdrop(DetailHero.StorePreviewGap, DetailHero.StorePreviewEdgeGap(DetailHero.StoreWideFloor)), 0);

    /// <summary>商店宽版式：页面宽过 <see cref="DetailHero.StoreWideFloor"/> 才在右上角摆剧照／预告视口。</summary>
    public bool StoreWide => PageWidth >= DetailHero.StoreWideFloor;

    /// <summary>
    /// 商店宽版给右侧剧照／预告留出高度。窄版只有装饰背景，内容卡紧跟操作排。
    /// 同媒体详情页 <c>DetailViewModel.TailMinHeight</c>：内容已经高过画面时返回 0；
    /// 预告那排控制键 2026-11-18 起在画框里面，不再让位。
    /// </summary>
    public double StoreTailHeight => StoreWide && (BackdropPending || Backdrop is not null || TrailerSubject is not null)
        ? DetailHero.StoreTailHeight(StoreBackdropHeight, HeroBandHeight, DetailHero.StorePreviewGap)
        : 0;

    /// <summary>只给当前媒体库已核对的预告片提供手动选择，不依赖右侧静音预览的开关。</summary>
    public Visibility TrailerButtonVisibility => Show(Live && TrailerSubject?.Source?.IsAvailable == true && _playbackScope?.IsCurrent == true);

    /// <summary>
    /// 订阅媒体在当前 Emby／Jellyfin 里找到的那一条（电影是电影条目、电视剧是剧条目），
    /// 预告片从这里读；没有登录身份、来源没有可对上的提供者 ID 或库里没有这一条时为 null。
    /// </summary>
    public EmbyItem? TrailerSubject
    {
        get => _trailerSubject;
        private set
        {
            if (ReferenceEquals(_trailerSubject, value)) return;
            _trailerSubject = value;
            OnPropertyChanged(nameof(TrailerSubject));
            OnPropertyChanged(nameof(TrailerButtonVisibility));
            OnPropertyChanged(nameof(StoreTailHeight));
        }
    }

    /// <summary>2026-12-21 沉浸模式退役：订阅详情只剩简洁（商店）版式，这一格恒成立。</summary>
    public bool Plain => true;

    /// <summary>
    /// 作品资料是否与季区并排，由页面的 <c>ApplyBodyLayout</c> 按正文实际宽度决定。
    /// </summary>
    [ObservableProperty]
    public partial bool WideLayout { get; set; }

    partial void OnWideLayoutChanged(bool value) => AnnouncePresentation();

    public double BackdropOpacity => DetailHero.BackdropOpacity;

    /// <summary>沉浸模式退役后不再有纸面版式的图下沿渐变，恒收起。</summary>
    public Visibility BackdropFadeVisibility => Visibility.Collapsed;

    // 360 / 760 / 宽版保持既有 32 / 56 / 96 边距，中间连续过渡。
    // 921.6 以下顶边和左边保持一致，切换右侧剧照后顶边停在 72。
    private double PageInset => 32 + 24 * Ramp(PageWidth, 520, 720)
        + (DetailHero.StoreHeroTop - 56) * Ramp(PageWidth, 800, DetailHero.StoreWideFloor)
        + (96 - DetailHero.StoreHeroTop) * Ramp(PageWidth, DetailHero.StoreWideFloor, 1040);

    private static double Ramp(double value, double start, double end) => Math.Clamp((value - start) / (end - start), 0, 1);

    // 以整窗（含侧栏）计算宽窗留白，在 1500 之前逐渐收至 170，保持原有大窗间距与卡片上限。
    public double ContentGutterWidth
    {
        get
        {
            var window = FullWindowWidth > 0 ? FullWindowWidth : PageWidth;
            var gap = Math.Max(DetailHero.CardWindowGap(window),
                DetailHero.CardWindowGapValue * Ramp(window, 1100, DetailHero.CardWindowGapFrom));
            return Math.Max(0, Math.Max(gap, (PageWidth - DetailHero.StoreCardMaxWidth) / 2) - PageInset);
        }
    }

    private double SideInset => PageInset + ContentGutterWidth;
    public Thickness BodySheetPadding => new(SideInset, 8, SideInset, 8);
    public Thickness HeaderPadding => new(SideInset, Math.Min(PageInset, DetailHero.StoreHeroTop), SideInset, 0);
    public double BodySheetSpacing => 10;
    public Thickness BodyPanelPadding => new(12);

    /// <summary>商店版式货架标题前照旧画强调条（沉浸档退役后不再有收起它的那一档）。</summary>
    public bool ShowShelfLines => true;

    /// <summary>版面上这几样都从版式派生，尺寸或图变化时由这一处一起喊一声。</summary>
    private void AnnouncePresentation() => AnnounceLayout(nameof(Plain),
        nameof(BackdropVisibility), nameof(BackdropHeight), nameof(HeroMinHeight),
        nameof(BackdropOpacity), nameof(BackdropFadeVisibility),
        nameof(BodySheetPadding), nameof(HeaderPadding), nameof(ContentGutterWidth),
        nameof(BodySheetSpacing), nameof(BodyPanelPadding), nameof(ShowShelfLines),
        nameof(StorePageWidth), nameof(StoreBackdropWidth), nameof(StoreBackdropHeight),
        nameof(StoreAmbientHeight), nameof(StorePreviewMargin), nameof(StoreWide),
        nameof(StoreTailHeight), nameof(TrailerButtonVisibility));

    /// <summary>页面内边距（<c>EgPageMargin</c>）—— 页面标记与这里读同一个资源，不在两处各写一套数。</summary>
    private static Thickness PageMargin => Application.Current is { } app
        && app.Resources.TryGetValue("EgPageMargin", out var value) && value is Thickness margin
        ? margin
        : new(32, 28, 32, 28);

    /// <summary>解出来的那张图的高宽比上屏（同电影详情页 <c>DetailViewModel.ShowHero</c> 那一手）。量不成话
    /// （0 或负）就不动兜底的那 0.5625。</summary>
    partial void OnBackdropChanged(BitmapImage? value)
    {
        if (value is { PixelWidth: > 0, PixelHeight: > 0 })
            BackdropRatio = value.PixelHeight / (double)value.PixelWidth;

        // 图的来去能翻大窗模式（没有图就没有可透的东西），版面上的派生值跟着一起喊。
        AnnouncePresentation();
    }
    [ObservableProperty] public partial string SubscribeLabel { get; private set; } = UiText.Translate("订阅");
    [ObservableProperty] public partial string SubscribeGlyph { get; private set; } = "\uEB51";
    [ObservableProperty] public partial bool IsFullySubscribed { get; private set; }

    // 取消操作沿用生成按钮文案的那次订阅快照。预读只校验，不能把新建的同片订阅当成旧目标。
    internal MoviePilotSubscription? MovieSubscription => Detail is { SupportsSeasons: false }
        ? _subscriptions?.Find(null, "") : null;

    // MoviePilot-Frontend 0779088 MediaDetailView.vue 按季号计数。这里还要隔离当前剧集组，
    // 只有实际读到季表并且每行均匹配订阅时，才把部分订阅升级为全部订阅。
    private void UpdateSubscribeButton()
    {
        if (_subscriptions is null || Detail is null)
        {
            IsFullySubscribed = false;
            SubscribeGlyph = "\uEB51";
            SubscribeLabel = UiText.Translate(Detail is null ? "订阅" : "订阅状态未知");
            return;
        }
        if (!Detail.SupportsSeasons)
        {
            IsFullySubscribed = MovieSubscription is not null;
            SubscribeGlyph = IsFullySubscribed ? "\uEB52" : "\uEB51";
            SubscribeLabel = UiText.Translate(IsFullySubscribed ? "取消订阅" : "订阅");
            return;
        }
        var count = _subscriptions.SeasonCount(GroupId);
        IsFullySubscribed = Seasons.Count > 0 && Seasons.All(row => row.CurrentSubscription is not null);
        SubscribeGlyph = count > 0 ? "\uEB52" : "\uEB51";
        SubscribeLabel = count switch
        {
            0 => UiText.Translate("订阅"),
            _ when IsFullySubscribed => UiText.Translate("已全部订阅"),
            1 => UiText.Translate("已订阅 1 季"),
            _ => UiText.Format("已订阅 {0} 季", count)
        };
    }

    [ObservableProperty] public partial string GroupId { get; set; } = "";
    [ObservableProperty] public partial string GroupSummary { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SeasonNoticeVisibility))]
    public partial string SeasonNotice { get; set; } = "正在读取季信息…";
    public Visibility SeasonNoticeVisibility => Show(SeasonNotice.Length > 0);
    [ObservableProperty] public partial bool Submitting { get; set; }
    [ObservableProperty] public partial bool Submitted { get; set; }
    [ObservableProperty] public partial bool ReviewConfirmed { get; set; }
    [ObservableProperty] public partial string SubmitSummary { get; set; } = "选择季和订阅模式，提交后 MoviePilot 将按配置处理订阅。取消订阅会保留已入库文件。";
    public bool CanInteract => Live && _subscriptions is not null && !Busy && _groupLoad is null && !Submitting && !Submitted;
    public bool CanSubmit
    {
        get
        {
            if (!CanInteract || Detail is null || Seasons.Count == 0) return false;
            if (!_libraryStatesKnown && Seasons.Any(row => row.Selected && !ExplicitMode(row))) return false;
            try { return Plan().Count > 0; }
            catch (MoviePilotException) { return false; }
        }
    }

    /// <summary>网页端按钮文案：没有任何选择且没有差量时是「请选择订阅季」，其余时候是「提交订阅」。</summary>
    public string SubmitButtonText
    {
        get
        {
            try { return Seasons.Any(row => row.Selected) || Plan().Count > 0 ? "提交订阅" : "请选择订阅季"; }
            catch (MoviePilotException) { return "提交订阅"; }
        }
    }

    private static bool ExplicitMode(MoviePilotMediaSeasonRow row) => row.ModeTouched
        || row.CurrentSubscription is { } subscription
        && MoviePilotSubscriptionPlan.Mode(subscription) == (MoviePilotSubscribeMode)row.ModeIndex;
    public Visibility SeasonStateRetryVisibility => Show(!_libraryStatesKnown && _groupLoad is null && Detail is not null && Seasons.Count > 0);
    public Visibility SubscribeProgressVisibility => Show(Busy || _groupLoad is not null || Submitting);

    /// <summary>
    /// 订阅详情页上「搜索AniBT」那一颗。只有订阅详情（不是从搜索或推荐打开的纯媒体页）
    /// 才把这一位打开；具体是否日本动画要等媒体详情回来才知道，见
    /// <see cref="AniBtEligibility.IsJapaneseAnime"/>。
    /// </summary>
    [ObservableProperty] public partial bool AniBtSearch { get; set; }
    public Visibility AniBtVisibility => Show(AniBtSearch && Live && _service?.AniBtAvailable == true
        && Detail is not null && AniBtEligibility.IsJapaneseAnime(Detail));
    public bool CanSearchAniBt => CanInteract && AniBtVisibility == Visibility.Visible;
    public Visibility SeasonsVisibility => Show(Detail?.SupportsSeasons == true);
    public Visibility GroupsVisibility => Show(Groups.Count > 1 || _picker && Detail?.SupportsEpisodeGroups == true && Groups.Count > 0);
    public Visibility SubmitReviewVisibility => Show(Submitted);
    public Visibility ReviewVisibility => Show(Submitted || Detail is { } detail && Seasons.Any(row => _service?.SeasonSubscribeState(detail.Media with
    { Season = detail.Media.Type == "电视剧" ? row.Season.Number : null }, GroupId) == MoviePilotOperationState.Uncertain
        || row.CurrentSubscription is { } subscription && _service?.SubscriptionNeedsReview(subscription) == true));
    partial void OnSubmittingChanged(bool value) => NotifyState();
    partial void OnSubmittedChanged(bool value) => NotifyState();
    partial void OnAniBtSearchChanged(bool value) => NotifyState();
    protected override void BusyChanged() { AnnounceInitialLoading(); AnnounceDetailState(); NotifyState(); }
    private void NotifyState()
    {
        OnPropertyChanged(nameof(CanInteract)); OnPropertyChanged(nameof(CanSubmit)); OnPropertyChanged(nameof(SubmitReviewVisibility));
        OnPropertyChanged(nameof(ReviewVisibility)); OnPropertyChanged(nameof(AniBtVisibility)); OnPropertyChanged(nameof(CanSearchAniBt));
        OnPropertyChanged(nameof(SubscribeProgressVisibility)); OnPropertyChanged(nameof(SeasonStateRetryVisibility)); OnPropertyChanged(nameof(SubmitButtonText));
        foreach (var row in Groups) row.Refresh();
        foreach (var row in Seasons) row.Editable = CanInteract;
    }

    internal void Attach(MoviePilotService service, MoviePilotMedia media, string group = "", bool picker = false,
        int? preselect = null, Action<int?, int?>? search = null, Action<int?>? subscribe = null, CancellationToken lifetimeToken = default)
    {
        Cancel();
        _service = service; _media = media; GroupId = group; _picker = picker; _preselect = preselect;
        service.AniBtAvailabilityChanged += OnAniBtAvailabilityChanged;
        _fetchImage = service.CaptureImageFetcher();
        _search = search; _subscribe = subscribe; _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        _initialSelection = picker;
        _seasonDrafts.Clear();
        OverviewExpanded = false;
        Title = media.Display; Overview = media.Overview ?? ""; Meta = media.SourceLabel + " · " + media.MediaId + " · " + media.Type;
        SetHeading(media, "");
        Submitted = false;
        AniBtSearch = false;
    }

    /// <summary>
    /// 订阅详情把当前登录的 Emby／Jellyfin 身份交给这一页：预告片只从这条身份能看到的库里找，
    /// 不跨账号、不借 MoviePilot 的连接去猜播放条目。
    /// </summary>
    internal void AttachPlayback(EmbySessionScope? scope) => _playbackScope = scope;

    // 已解码的来源封面直接成为详情封面；同地址不再换一张位图，避免原生转场落位后再次交接表面。
    internal bool UseConnectedPoster(MoviePilotMedia media, BitmapImage picture)
    {
        if (!Live || _media is not { } current || Poster is not null || Detail is not null
            || current.ConnectionStamp != media.ConnectionStamp || !MoviePilotSubscriptionPlan.SameMedia(current, media)
            || current.Season != media.Season || current.PosterUrl != media.PosterUrl
            || picture.PixelWidth <= 0 || picture.PixelHeight <= 0) return false;
        _connectedPoster = picture;
        _connectedPosterUrl = media.PosterUrl;
        Poster = picture;
        return true;
    }

    internal void SyncSubscriptionIdentity(MoviePilotSubscription subscription)
    {
        if (!Live || _media is null || !MoviePilotSubscriptionPlan.SameMedia(_media, subscription.Media)
            || MoviePilotSubscriptionIdentity.Of(_media, GroupId) == MoviePilotSubscriptionIdentity.Of(subscription)) return;
        _groupLoad?.Cancel();
        _media = subscription.Media;
        GroupId = subscription.EpisodeGroup;
        // Reload owns cancellation/generation checks and rebuilds both season membership and group choices.
        _ = ReloadAsync();
    }

    private void OnAniBtAvailabilityChanged(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, _service) || !Live) return;
        OnPropertyChanged(nameof(AniBtVisibility));
        OnPropertyChanged(nameof(CanSearchAniBt));
    }

    public override async Task ReloadAsync()
    {
        if (_lifetime is not { IsCancellationRequested: false } || _media is null || _service is null || Submitting
            || !_service.IsCurrentConnection(_media.ConnectionStamp)) return;
        var lifetime = _lifetime!;
        var load = BeginLoad();
        if (!ReferenceEquals(lifetime, _lifetime) || !IsCurrent(load)) return;
        DetailError = "";
        TrailerSubject = null;
        _firstDetailLoad = Detail is null;
        Detail = null;
        BackdropPending = false;
        SetPosterLoading(false);
        AnnounceInitialLoading();
        Seasons.Clear();
        _libraryStatesKnown = false;
        _subscriptions = null;
        _defaultSubscribeMode = MoviePilotSubscribeMode.Normal;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(load, lifetime.Token);
        _detailImages?.Cancel(); _detailImages?.Dispose();
        _trailerLookup?.Cancel(); _trailerLookup?.Dispose(); _trailerLookup = null;
        // 图像任务晚于 Reload 完成，不能借用结束时会 Dispose 的 linked 取消链。
        _detailImages = CancellationTokenSource.CreateLinkedTokenSource(load, lifetime.Token);
        var imageToken = _detailImages.Token;
        try
        {
            var detail = await _service.MediaDetailAsync(_media, linked.Token);
            if (!Live || !IsCurrent(load)) return;
            Detail = detail;
            _firstDetailLoad = false;
            AnnounceInitialLoading();
            _ = LoadTrailerSubjectAsync(detail, imageToken);
            _ = LoadHeroImagesAsync(detail, imageToken);
            // 演职员／相关推荐／相似作品只依赖这条媒体详情，从这一拍就并行去取（2026-11-29 用户报「订阅详情页加载慢」）：
            // 从前它们排在订阅列表、剧集组和入库状态读完之后，整条链一条接一条地等，屏上要等全部跑完才长出这三段
            // 货架，而这三段恰恰是三趟可以立刻发出的独立请求。三路各自吞掉自己的失败、不参与 Busy，读到一条填一条；
            // 离页或换片由 imageToken 一并作废，迟到的结果按 Live 与 Detail 身份丢弃（见 LoadRelatedAsync）。
            _ = LoadRelatedAsync(imageToken);
            // 剧集组同样只依赖详情：与订阅列表并行发出，不再等订阅读完才去问。
            var groupChoices = LoadGroupChoicesAsync(detail, linked.Token);
            try
            {
                var subscriptions = await _service.SubscriptionsAsync(linked.Token);
                if (!IsCurrent(load) || linked.IsCancellationRequested) return;
                _subscriptions = new(detail.Media, subscriptions);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                if (IsCurrent(load)) Report("读取订阅状态失败", error);
            }
            if (!IsCurrent(load) || linked.IsCancellationRequested) return;
            if (_picker && detail.Media.Type == "电视剧")
            {
                try { _defaultSubscribeMode = await _service.DefaultTvSubscribeModeAsync(detail.Media, linked.Token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { _defaultSubscribeMode = MoviePilotSubscribeMode.Normal; }
            }
            if (!IsCurrent(load) || linked.IsCancellationRequested) return;
            OnPropertyChanged(nameof(AniBtVisibility)); OnPropertyChanged(nameof(CanSearchAniBt));
            Title = detail.Media.Display; Overview = detail.Media.Overview ?? ""; Tagline = detail.Tagline;
            Meta = string.Join(" · ", new[] { detail.Media.Type, detail.Genres, detail.Media.SourceLabel + " " + detail.Media.MediaId }.Where(value => !string.IsNullOrEmpty(value)));
            SetHeading(detail.Media, detail.Genres);
            Rating = detail.Vote is > 0 and <= 10 ? $"★ {detail.Vote:0.0} / 10" : "";
            Facts.Clear();
            foreach (var fact in detail.DisplayFacts(UiText.Translate))
            {
                // 主编号已与来源放在资料标题旁。保留不同来源的辅助编号。
                if (fact.Value == detail.Media.MediaId && (detail.Media.MediaSource, fact.Label) is
                    ("themoviedb", "ID") or ("douban", "豆瓣 ID")) continue;
                Facts.Add(fact with { Label = UiText.Translate(fact.Label) });
            }
            Links.Clear(); foreach (var link in detail.Links) Links.Add(link);
            if (_subscriptions is null || !detail.SupportsSeasons) UpdateSubscribeButton();
            if (!Live) return;
            if (!IsCurrent(load)) return;
            FillGroups(await groupChoices);
            await LoadSeasonsAsync(linked.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (ReferenceEquals(lifetime, _lifetime) && IsCurrent(load) && !linked.IsCancellationRequested)
            {
                SeasonNotice = "媒体详情读取失败，可刷新重试。";
                if (Detail is null)
                {
                    DetailError = Failure.Describe(error);
                    if (_picker) Report("媒体详情读取失败", error);
                    else ClearNotice();
                }
                else Report("媒体详情读取失败", error);
            }
        }
        finally
        {
            if (IsCurrent(load))
            {
                EndLoad(load); AnnounceDetailState(); OnPropertyChanged(nameof(SeasonsVisibility)); NotifyState();
            }
        }
    }

    /// <summary>
    /// 剧集组清单与订阅列表并行读（2026-11-29 用户报「订阅详情页加载慢」）：两样都只依赖媒体详情，
    /// 从前是「读完订阅才去问剧集组」。失败仍按原来的语义退回「默认」一组，不把整页打成失败；取消抛给调用方。
    /// </summary>
    private async Task<List<MoviePilotEpisodeGroup>> LoadGroupChoicesAsync(MoviePilotMediaDetail detail, CancellationToken token)
    {
        var groups = new List<MoviePilotEpisodeGroup>();
        if (_service is null || !detail.SupportsEpisodeGroups) return groups;
        try { groups.AddRange(await _service.MediaGroupsAsync(detail, token)); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { groups.Add(new("", "默认", detail.Seasons.Count, detail.Seasons.Sum(season => season.EpisodeCount))); }
        return groups;
    }

    // 选季与确认继续使用带年份的 Title。详情把年份放到评分旁，资料区保留原始来源和编号。
    [ObservableProperty] public partial string Heading { get; private set; } = "";
    [ObservableProperty] public partial string HeadingMeta { get; private set; } = "";
    [ObservableProperty] public partial string SourceIdentity { get; private set; } = "";

    private void SetHeading(MoviePilotMedia media, string genres)
    {
        Heading = media.Title;
        HeadingMeta = string.Join("  ·  ", new[] { media.Year?.ToString(), UiText.Translate(media.Type ?? ""), genres }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        SourceIdentity = $"{media.SourceLabel} {media.MediaId}".Trim();
    }

    private async Task LoadHeroImagesAsync(MoviePilotMediaDetail detail, CancellationToken token)
    {
        if (_service is null) return;
        var keepConnectedPoster = _connectedPoster is { PixelWidth: > 0, PixelHeight: > 0 }
            && ReferenceEquals(Poster, _connectedPoster) && _connectedPosterUrl == detail.Media.PosterUrl;
        if (!keepConnectedPoster) { _connectedPoster = null; _connectedPosterUrl = null; }
        BackdropPending = _fetchImage is not null && !string.IsNullOrWhiteSpace(detail.Media.BackdropUrl);
        SetPosterLoading(!keepConnectedPoster && _fetchImage is not null && !string.IsNullOrWhiteSpace(detail.Media.PosterUrl));
        async Task LoadAsync(string? url, bool backdrop)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            try
            {
                if (_fetchImage is null) return;
                var bytes = await _fetchImage(url, token);
                var image = await PosterLoader.DecodeAsync(bytes, backdrop ? 1200 : 240);
                var pixels = backdrop ? await HeroPictureLoader.DecodePixelsAsync(bytes, 1200, token) : null;
                if (!Live || token.IsCancellationRequested || !ReferenceEquals(detail, Detail)) return;
                if (backdrop) { BackdropPixels = pixels; Backdrop = image; }
                else Poster = image;
            }
            catch (Exception)
            {
                // 装饰图片失败不影响已读详情；封面在 finally 停止流光并回落到缺图图标。
            }
            finally
            {
                // 旧请求不得撤销当前剧照的留位或封面的加载态。
                if (!token.IsCancellationRequested && ReferenceEquals(detail, Detail))
                {
                    if (backdrop) BackdropPending = false;
                    else SetPosterLoading(false);
                }
            }
        }
        await Task.WhenAll(keepConnectedPoster ? Task.CompletedTask : LoadAsync(detail.Media.PosterUrl, false),
            LoadAsync(detail.Media.BackdropUrl, true));
    }

    /// <summary>
    /// 在当前 Emby／Jellyfin 身份下按提供者 ID 找这条媒体自己的条目，供右上角预告片与沉浸档的「预告片」键使用。
    /// <para>
    /// MoviePilot 的媒体详情接口不带预告片数据（上游 TMDB 详情只追加 images／credits 等，没有 videos），
    /// 所以预告片只能从媒体库这一条取：电影取电影条目、电视剧取剧条目，按提供者 ID 与类型核对。
    /// 库里没有这一条、来源没有可对上的 ID 或身份不可用时就是 null —— 不猜一条同名条目充数。
    /// </para>
    /// </summary>
    private async Task LoadTrailerSubjectAsync(MoviePilotMediaDetail detail, CancellationToken token)
    {
        _trailerLookup?.Cancel(); _trailerLookup?.Dispose();
        _trailerLookup = CancellationTokenSource.CreateLinkedTokenSource(token);
        var lookup = _trailerLookup;
        try
        {
            if (_playbackScope is not { IsCurrent: true } scope
                || !scope.Connection.Capabilities.SupportsTrailers) return;
            var series = detail.Media.Type == "电视剧";
            var primary = MoviePilotLibraryPlayback.Provider(detail.Media);
            var subject = await FindTrailerSubjectAsync(scope, primary, detail.Media.MediaId, series, lookup.Token);
            if (subject is null && detail.Text("tmdb_id") is { Length: > 0 } tmdb && tmdb.All(char.IsAsciiDigit)
                && (primary != "Tmdb" || detail.Media.MediaId != tmdb))
                subject = await FindTrailerSubjectAsync(scope, "Tmdb", tmdb, series, lookup.Token);
            if (lookup.IsCancellationRequested || token.IsCancellationRequested
                || !ReferenceEquals(detail, Detail) || !Live || !scope.IsCurrent) return;
            if (ReferenceEquals(lookup, _trailerLookup)) TrailerSubject = subject;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (ReferenceEquals(lookup, _trailerLookup)) TrailerSubject = null; }
    }

    /// <summary>
    /// 按一个提供者 ID 在当前库里找同类型的媒体条目；主来源对不上时调用方会拿详情附带的 TMDB ID 再试一次。
    /// 仍然要求提供者键值相等且有预告片，不按标题猜。
    /// </summary>
    private static async Task<EmbyItem?> FindTrailerSubjectAsync(EmbySessionScope scope, string? provider,
        string? mediaId, bool series, CancellationToken token)
    {
        if (provider is null || string.IsNullOrWhiteSpace(mediaId)) return null;
        var matches = await scope.ExecuteAsync((client, cancellationToken) =>
            client.FindByProviderAsync(provider, mediaId, series, cancellationToken), token);
        token.ThrowIfCancellationRequested();
        return matches.Items.FirstOrDefault(item =>
            item.Type == (series ? EmbyItemType.Series : EmbyItemType.Movie)
            && item.ProviderIds.Any(pair => pair.Key.Equals(provider, StringComparison.OrdinalIgnoreCase)
                && pair.Value == mediaId)
            && scope.Connection.Capabilities.HasTrailers(item));
    }

    private void FillGroups(IEnumerable<MoviePilotEpisodeGroup> groups)
    {
        var options = groups.ToArray();
        Groups.Clear();
        foreach (var group in options)
            Groups.Add(new(group, group.Id == GroupId, () => Live && !Submitting && !Submitted, SelectGroupAsync) { ForPicker = _picker });
        GroupSummary = MoviePilotEpisodeGroups.Current(options, GroupId);
        OnPropertyChanged(nameof(GroupsVisibility));
    }

    internal async Task SelectGroupAsync(MoviePilotEpisodeGroupRow row)
    {
        if (!Live || Submitting || Submitted || !Groups.Contains(row) || row.IsCurrent) return;
        if (_picker)
            foreach (var season in Seasons)
                _seasonDrafts[(GroupId, season.Season.Number)] =
                    (new(season.Season.Number, season.Selected, (MoviePilotSubscribeMode)season.ModeIndex), season.ModeTouched);
        GroupId = row.Group.Id;
        FillGroups(Groups.Select(item => item.Group).ToArray());
        await LoadSeasonsAsync(_lifetime!.Token);
    }

    private async Task LoadSeasonsAsync(CancellationToken cancellationToken)
    {
        if (_service is null || Detail is null) return;
        _groupLoad?.Cancel(); _groupLoad?.Dispose();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _groupLoad = pending;
        var group = GroupId;
        _seasonImages?.Cancel(); _seasonImages?.Dispose();
        _seasonImages = CancellationTokenSource.CreateLinkedTokenSource(_detailImages?.Token ?? _lifetime!.Token, _lifetime!.Token);
        var imageToken = _seasonImages.Token;
        Seasons.Clear(); _existing = null; _libraryStatesKnown = false; _loadingEpisodes.Clear();
        NotifyState();
        SeasonNotice = "正在读取季信息…";
        try
        {
            var seasons = Detail.SupportsSeasons ? await _service.MediaSeasonsAsync(Detail, group, pending.Token)
                : _picker && Detail.Media.Type == "电影" ? new[] { new MoviePilotMediaSeason(0, Detail.Media.Title, 0, "", Detail.Media.PosterUrl ?? "", Detail.Vote) } : [];
            if (!Live || pending.IsCancellationRequested || !ReferenceEquals(_groupLoad, pending)) return;
            foreach (var season in seasons)
            {
                var subscription = _subscriptions?.Find(Detail.SupportsSeasons ? season.Number : null, group);
                var row = new MoviePilotMediaSeasonRow(season, subscription, row => _ = LoadEpisodesAsync(row), row =>
                { if (CanInteract && Seasons.Contains(row)) _subscribe?.Invoke(row.Season.Number); }, _defaultSubscribeMode)
                { IsMovie = Detail.Media.Type == "电影", Editable = CanInteract };
                if (_picker && _seasonDrafts.TryGetValue((group, season.Number), out var draft))
                {
                    row.Selected = draft.Choice.Selected;
                    row.ModeIndex = (int)draft.Choice.Mode;
                    if (draft.Touched) row.MarkModePicked();
                }
                else if (_picker && _initialSelection && _preselect == season.Number) row.Selected = true;
                Seasons.Add(row);
                row.PropertyChanged += (_, args) => { if (_picker && args.PropertyName is nameof(row.Selected) or nameof(row.ModeIndex) or nameof(row.ModeTouched)) UpdatePlanSummary(); };
                _ = LoadSeasonImageAsync(row, imageToken);
            }
            if (Detail.SupportsSeasons) UpdateSubscribeButton();
            _preselect = null; _initialSelection = false;
            if (_picker) UpdatePlanSummary();
            SeasonNotice = seasons.Count > 0 ? "" : "此剧集组没有可用的季信息。";
            if (Detail.SupportsSeasons) await LoadSeasonStatesAsync(group, Seasons.ToArray(), pending.Token);
            else _libraryStatesKnown = true;
            if (!Live || pending.IsCancellationRequested || !ReferenceEquals(_groupLoad, pending)) return;
            if (_picker) UpdatePlanSummary();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Live && ReferenceEquals(_groupLoad, pending))
            {
                Seasons.Clear();
                if (Detail?.SupportsSeasons == true) UpdateSubscribeButton();
                SeasonNotice = "季列表读取失败，请重新选择或刷新。";
                Report("季列表读取失败", error);
            }
        }
        finally { if (ReferenceEquals(_groupLoad, pending)) _groupLoad = null; NotifyState(); }
    }

    private async Task LoadSeasonStatesAsync(string group, IReadOnlyList<MoviePilotMediaSeasonRow> rows, CancellationToken token)
    {
        if (_service is null || Detail is null) return;
        IReadOnlyDictionary<int, IReadOnlySet<int>>? existing = null;
        try { existing = await _service.MediaExistingEpisodesAsync(Detail, group, token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            if (!Live || token.IsCancellationRequested || group != GroupId || !SameRows(rows)) return;
            _existing = null; _libraryStatesKnown = false;
            foreach (var row in rows)
            {
                row.InLibraryCount = null;
                foreach (var episode in row.Episodes) episode.Exists = null;
            }
            if (rows.Count > 0) SeasonNotice = "入库状态暂不可用；仍可浏览季集，选择模式后提交。";
            NotifyState();
            return;
        }
        if (!Live || token.IsCancellationRequested || group != GroupId || !SameRows(rows)) return;
        _existing = existing; _libraryStatesKnown = true;
        if (rows.Count > 0) SeasonNotice = "";
        foreach (var row in rows)
        {
            var count = existing.GetValueOrDefault(row.Season.Number)?.Count ?? 0;
            row.InLibraryCount = count;
            foreach (var episode in row.Episodes) episode.Exists = existing.GetValueOrDefault(row.Season.Number)?.Contains(episode.Episode.Number) == true;
            // 网页端按入库状态给新订阅预选模式：整季都在库里时默认全集洗版，否则用公开默认配置。
            if (_picker && row.CurrentSubscription is null && !row.ModeTouched)
                row.ModeIndex = (int)MoviePilotSubscriptionPlan.DefaultSeasonMode(IsComplete(row, existing), _defaultSubscribeMode);
        }
        if (_picker) UpdatePlanSummary();
        NotifyState();
    }

    /// <summary>入库状态读取失败后的显式重试；不重读季列表，也不清掉用户已经点过的模式。</summary>
    internal async Task RetrySeasonStatesAsync()
    {
        if (!Live || _groupLoad is not null || _service is null || Detail is null || Seasons.Count == 0) return;
        var group = GroupId;
        var rows = Seasons.ToArray();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime!.Token);
        _groupLoad = pending;
        NotifyState();
        SeasonNotice = "正在读取入库状态…";
        try { await LoadSeasonStatesAsync(group, rows, pending.Token); }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_groupLoad, pending)) _groupLoad = null;
            if (Live) { UpdatePlanSummary(); NotifyState(); }
        }
    }

    private bool SameRows(IReadOnlyList<MoviePilotMediaSeasonRow> rows) =>
        rows.Count == Seasons.Count && rows.SequenceEqual(Seasons);

    private static bool IsComplete(MoviePilotMediaSeasonRow row, IReadOnlyDictionary<int, IReadOnlySet<int>> existing) =>
        row.Season.EpisodeCount > 0 && existing.GetValueOrDefault(row.Season.Number) is { } episodes
        && episodes.Count >= row.Season.EpisodeCount;

    private async Task LoadSeasonImageAsync(MoviePilotMediaSeasonRow row, CancellationToken token)
    {
        if (_service is null || row.Season.PosterUrl.Length == 0) return;
        try
        {
            if (_fetchImage is null) return;
            var bytes = await _fetchImage(row.Season.PosterUrl, token);
            var image = await PosterLoader.DecodeAsync(bytes, 120);
            if (Live && !token.IsCancellationRequested && Seasons.Contains(row)) row.Poster = image;
        }
        catch (Exception) { }
    }

    internal async Task LoadEpisodesAsync(MoviePilotMediaSeasonRow row)
    {
        // 订阅季的展开内容由文件统计渲染（row.Files 由 MoviePilotMediaSeasonsView 挂上），不再拉通用集列表。
        if (row.Files is not null || !Live || _service is null || Detail is null || !Seasons.Contains(row) || row.Episodes.Count > 0 || !_loadingEpisodes.Add(row)) return;
        var group = GroupId;
        var token = _lifetime!.Token;
        row.EpisodeNotice = UiText.Translate("正在读取剧集…");
        try
        {
            var episodes = await _service.MediaEpisodesAsync(Detail, group, row.Season.Number, token);
            if (!Live || group != GroupId || !Seasons.Contains(row)) return;
            foreach (var episode in episodes)
            {
                var item = new MoviePilotMediaEpisodeRow(episode, _existing is null ? null : _existing.GetValueOrDefault(row.Season.Number)?.Contains(episode.Number) == true,
                    () => { if (CanInteract && Seasons.Contains(row)) _search?.Invoke(row.Season.Number, episode.Number); });
                row.Episodes.Add(item);
                _ = LoadEpisodeImageAsync(row, item, _seasonImages?.Token ?? token);
            }
            row.EpisodeNotice = episodes.Count == 0 ? UiText.Translate("暂无剧集信息") : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (Live && Seasons.Contains(row)) row.EpisodeNotice = UiText.Translate("读取失败，收起后重新展开可重试。"); }
        finally { _loadingEpisodes.Remove(row); }
    }

    private async Task LoadEpisodeImageAsync(MoviePilotMediaSeasonRow season, MoviePilotMediaEpisodeRow row, CancellationToken token)
    {
        if (_service is null || row.Episode.ImageUrl.Length == 0) return;
        try
        {
            if (_fetchImage is null) return;
            var bytes = await _fetchImage(row.Episode.ImageUrl, token);
            var image = await PosterLoader.DecodeAsync(bytes, 144);
            if (Live && Seasons.Contains(season) && !token.IsCancellationRequested) row.Artwork = image;
        }
        catch (Exception) { }
    }

    internal IReadOnlyList<MoviePilotSubscribeChange> Plan() => _subscriptions is null ? [] : MoviePilotSubscriptionPlan.Build(_subscriptions, GroupId,
        Seasons.Select(row => new MoviePilotSeasonChoice(row.IsMovie ? null : row.Season.Number, row.Selected, (MoviePilotSubscribeMode)row.ModeIndex)).ToArray());

    private void UpdatePlanSummary()
    {
        try
        {
            var plan = Plan();
            SubmitSummary = plan.Count == 0 ? "订阅没有变化。" : "提交后将执行：\n" + string.Join("\n", plan.Select(change => change.Description));
        }
        catch (Exception error) { SubmitSummary = error.Message; }
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(SubmitButtonText));
    }

    /// <summary>
    /// 把当前草稿提交给 MoviePilot，并把结果整理成一句能直接上屏的话。
    /// <para>
    /// 调用它的时候弹窗已经收起来了（<c>MoviePilotSeasonPicker</c>），所以这里不再往自己的提示条上写东西 ——
    /// 那句话跟结果一起交回调用方。中途断线也算「没完成」而不是「取消」：写请求可能已经发出去了，
    /// 静默地把这一趟抹掉等于让用户以为没订。
    /// </para>
    /// </summary>
    internal async Task<MoviePilotSubscribeReport> SubmitAsync()
    {
        if (!CanSubmit || _service is null) return MoviePilotSubscribeReport.Cancelled;
        var plan = Plan();
        var title = Title;
        var lifetime = _lifetime!;
        var token = lifetime.Token;
        Submitting = true;
        var completed = new List<string>();
        try
        {
            if (!ReferenceEquals(lifetime, _lifetime) || token.IsCancellationRequested) return MoviePilotSubscribeReport.Cancelled;
            if (!Live) return Disconnected(title, completed);
            if (plan.Count == 0) { SubmitSummary = "订阅没有变化。"; return MoviePilotSubscribeReport.Cancelled; }
            foreach (var change in plan)
            {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(lifetime, _lifetime)) return MoviePilotSubscribeReport.Cancelled;
                if (!Live) return Disconnected(title, completed);
                await _service.ApplySubscriptionChangeAsync(change, token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(lifetime, _lifetime)) return MoviePilotSubscribeReport.Cancelled;
                if (!Live) return Disconnected(title, completed);
                completed.Add(change.Description);
            }
            SubmitSummary = string.Join("\n", completed.Select(value => "已提交：" + value));
            Submitted = true;
            return new(MoviePilotSubscribeReportKind.Succeeded, "已提交订阅",
                $"《{title}》{string.Join("；", completed)}", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { return MoviePilotSubscribeReport.Cancelled; }
        catch (Exception error)
        {
            if (!ReferenceEquals(lifetime, _lifetime)) return MoviePilotSubscribeReport.Cancelled;
            Submitted = true;
            SubmitSummary = string.Join("\n", completed.Select(value => "已提交：" + value)) + (completed.Count > 0 ? "\n\n" : "") + error.Message + "\n未继续提交后续季。";
            await RefreshFailedSubscriptionStateAsync(lifetime, token);
            return new(MoviePilotSubscribeReportKind.Failed, "订阅未完成", FailureText(title, completed, Failure.Describe(error), Submitted),
                Submitted ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
        }
        finally { if (ReferenceEquals(lifetime, _lifetime)) Submitting = false; }
    }

    /// <summary>提交途中连接断了：写请求可能已经落地，只能请用户先去 MoviePilot 看一眼。</summary>
    private static MoviePilotSubscribeReport Disconnected(string title, IReadOnlyList<string> completed) => new(
        MoviePilotSubscribeReportKind.Failed, "订阅未完成",
        FailureText(title, completed, "与 MoviePilot 的连接已中断，无法确认这一趟是否已经提交", true), InfoBarSeverity.Warning);

    private static string FailureText(string title, IReadOnlyList<string> completed, string reason, bool uncertain)
    {
        var text = $"《{title}》" + (completed.Count > 0 ? "部分订阅未提交：" : "订阅未提交：") + reason;
        if (!text.EndsWith('。')) text += "。";
        if (completed.Count > 0) text += $"已提交：{string.Join("；", completed)}。";
        return text + (uncertain ? "结果不明，请先在 MoviePilot 核对订阅和下载任务，再决定是否重试。" : "可以重试。");
    }

    private async Task RefreshFailedSubscriptionStateAsync(CancellationTokenSource lifetime, CancellationToken token)
    {
        if (_service is null || Detail is null || !Live) return;
        var group = GroupId;
        var summary = SubmitSummary;
        try
        {
            var subscriptions = await _service.SubscriptionsAsync(token);
            if (!ReferenceEquals(lifetime, _lifetime) || !Live || group != GroupId) return;
            _subscriptions = new(Detail.Media, subscriptions);
            _seasonDrafts.Clear();
            foreach (var row in Seasons)
            {
                var current = _subscriptions.Find(row.IsMovie ? null : row.Season.Number, group);
                row.CurrentSubscription = current;
                row.Selected = current is not null;
                row.ModeIndex = (int)(current is null
                    ? _libraryStatesKnown && _existing is not null
                        ? MoviePilotSubscriptionPlan.DefaultSeasonMode(IsComplete(row, _existing), _defaultSubscribeMode)
                        : _defaultSubscribeMode
                    : MoviePilotSubscriptionPlan.Mode(current));
            }
            UpdateSubscribeButton();
            var uncertain = Seasons.Any(row => _service.SeasonSubscribeState(Detail.Media with { Season = row.IsMovie ? null : row.Season.Number }, group)
                == MoviePilotOperationState.Uncertain || row.CurrentSubscription is { } current && _service.SubscriptionNeedsReview(current));
            Submitted = uncertain;
            SubmitSummary = summary + "\n已重新读取服务器实际订阅状态；已完成季不会重发。";
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (ReferenceEquals(lifetime, _lifetime) && Live) SubmitSummary = summary + "\n状态读取失败，未解除提交限制；请关闭后重新读取。";
        }
        NotifyState();
    }

    internal async Task ReviewAsync()
    {
        if (!Live || !ReviewConfirmed || Submitting || _service is null || Detail is null) return;
        foreach (var row in Seasons)
        {
            var media = Detail.Media with { Season = Detail.Media.Type == "电视剧" ? row.Season.Number : null };
            _service.ConfirmSeasonSubscriptionReviewed(media, GroupId);
            if (row.CurrentSubscription is { } subscription) _service.ConfirmSubscriptionReviewed(subscription);
        }
        _seasonDrafts.Clear();
        Submitted = false; ReviewConfirmed = false; ClearNotice();
        await ReloadAsync();
    }

    internal void OperationFailed(Exception error) => Report("订阅操作失败", error);

    /// <summary>
    /// 把季选择弹窗带回来的那句话放到这一页的提示条上。弹窗自己已经收起来了，说结果的地方只能是它背后这一页。
    /// </summary>
    internal void Announce(MoviePilotSubscribeReport report)
    {
        if (report.NoticeMessage.Length == 0) return;
        Notify(report.NoticeTitle, report.NoticeMessage, report.Severity);
    }

    public override void Cancel()
    {
        if (_service is not null) _service.AniBtAvailabilityChanged -= OnAniBtAvailabilityChanged;
        _trailerLookup?.Cancel(); _trailerLookup?.Dispose(); _trailerLookup = null;
        _playbackScope = null;
        TrailerSubject = null;
        _detailImages?.Cancel(); _detailImages?.Dispose(); _detailImages = null;
        _seasonImages?.Cancel(); _seasonImages?.Dispose(); _seasonImages = null;
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null;
        _fetchImage = null;
        _groupLoad?.Cancel(); _groupLoad = null;
        Seasons.Clear(); Groups.Clear(); Facts.Clear(); Links.Clear(); Detail = null;
        DetailError = "";
        Tagline = Rating = Heading = HeadingMeta = SourceIdentity = "";
        _subscriptions = null;
        UpdateSubscribeButton();
        _firstDetailLoad = false;
        BackdropPending = false;
        SetPosterLoading(false);
        AnnounceInitialLoading();
        BackdropPixels = null;
        _connectedPoster = null; _connectedPosterUrl = null;
        Poster = Backdrop = null; ClearRelated(); Submitting = false;
        _loadingEpisodes.Clear();
        base.Cancel(); NotifyState();
        OnPropertyChanged(nameof(AniBtVisibility)); OnPropertyChanged(nameof(CanSearchAniBt));
    }
}
