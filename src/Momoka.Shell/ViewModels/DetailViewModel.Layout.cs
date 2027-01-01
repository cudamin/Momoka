using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Media;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 商店版式：紧凑判定、艺术图与正文几何。载入见 DetailViewModel.Loading.cs，图像见 DetailViewModel.Artwork.cs。
// 沉浸模式 2026-12-21 按用户令退役，详情页只剩商店版式（StoreMode 恒成立），原纸面/沉浸分支一并删除。

public sealed partial class DetailViewModel : PageViewModel
{
    /// <summary>
    /// 这一页这次走哪套版式 —— 页面窄过 <see cref="DetailHero.CompactFloor"/> 就换成单列的紧凑版式：封面按
    /// <see cref="DetailHero.ShowsStill"/> 让位（紧凑版式下四种页面都不画，2026-10-13「窄窗口下不要封面」），
    /// 播放和那排操作挪到画面底下
    /// 的暗区里（<c>DetailPage</c> 标记里的紧凑块）。桌面版式不再缩小任何东西 ——
    /// 「收窄窗口后组件要自动换行」（2026-09-12）：从前 1024 到 1280 那一段整体等比缩小（<c>HeroScale</c>，
    /// 那个属性随之退役），缩到八成的组件又小又松；现在组件保持原大小，行装不下就换行，换行的落点跟着
    /// <see cref="HeroLayoutWidth"/>（就是页面本身的宽）走。
    /// </summary>
    // 商店版式在电影、剧、季页不换紧凑版式；单集在窄窗仍使用原紧凑断点。
    public bool IsCompact => !PlainDetail && DetailHero.IsCompact(PageWidth);

    internal double ControlBackgroundOpacity => _settings?.Settings.Ui.ControlBackgroundOpacity ?? UiSettings.DefaultControlBackgroundOpacity;

    /// <summary>背景亚克力的 TintOpacity（0–1）。背景固定走亚克力，两档浓度不再有别的入口。</summary>
    internal double BackdropTintOpacity => AppearanceOpacity.Tint(
        _settings?.Settings.Ui.BackdropTintOpacity ?? UiSettings.DefaultBackdropTintOpacity,
        UiSettings.DefaultBackdropTintOpacity);

    /// <summary>背景亚克力的 TintLuminosityOpacity（0–1）。</summary>
    internal double BackdropTintLuminosityOpacity => AppearanceOpacity.Tint(
        _settings?.Settings.Ui.BackdropTintLuminosityOpacity ?? UiSettings.DefaultBackdropTintLuminosityOpacity,
        UiSettings.DefaultBackdropTintLuminosityOpacity);

    /// <summary>
    /// 这层材料挡住了画面多少（0–1）：两项浓度都拖到 0 就是「什么都不盖」，图按原样清晰显示。
    /// 只用于「要不要为背景跑裁切模糊」与字色估算，不声称复刻平台的像素合成。
    /// </summary>
    internal double BackdropCoverage => AppearanceOpacity.Coverage(BackdropTintOpacity, BackdropTintLuminosityOpacity);

    private void AnnounceCoverLayout() => AnnounceLayout(nameof(IsCompact), nameof(StillVisibility),
        nameof(CoverPlayVisibility), nameof(CoverShadeVisibility), nameof(CompactVisibility));

    private void AnnounceStoreArtwork() => AnnounceLayout(nameof(StoreBackdropVisibility), nameof(StoreCornerArtVisibility),
        nameof(StoreArtHeight), nameof(StoreArtWidth), nameof(StoreArtMargin), nameof(StoreArtWashHeight), nameof(StoreArtSelected));

    private void AnnounceHeroSurfaces() => AnnounceLayout(nameof(HeroCardVisibility), nameof(HeroCardShown),
        nameof(HeroPlainVisibility), nameof(ScrimVisibility), nameof(HeroContentAlignment), nameof(CoverAlignment));

    private void AnnounceHeroHeights() => AnnounceLayout(nameof(HeroLayoutHeight), nameof(HeroHeight),
        nameof(StoreAmbientHeight), nameof(ScrimHeight), nameof(BodyMinHeight));

    private void AnnounceSheetLayout() => AnnounceLayout(nameof(SheetPadding), nameof(SheetSpacing),
        nameof(BodyPanelPadding), nameof(ShowShelfLines));

    internal void RefreshAppearance()
    {
        AnnounceLayout(nameof(OverviewMaxLines), nameof(OverviewTrimming), nameof(OverviewVisibility),
            nameof(ReadMoreText), nameof(ReadMoreVisibility),
            nameof(RemainingTimeVisibility), nameof(TrailerButtonVisibility),
            nameof(StoreCoverActionsVisibility),
            nameof(CompactVisibility), nameof(ColumnActionsVisibility));
        AnnounceStoreArtwork();
        AnnounceLayout(nameof(StoreBackdropHeight), nameof(StoreAmbientHeight), nameof(StoreBackdropWidth),
            nameof(StoreTextWidth), nameof(StoreHeroWidth), nameof(StoreContentWidth),
            nameof(StorePreviewMargin), nameof(TailMinHeight));
        FitCorner();
        AnnounceCoverLayout();
        AnnounceLayout(nameof(CornerVisibility), nameof(ColumnActionsVisibility),
            nameof(WideProgressVisibility), nameof(PickersVisibility));
        // 设置切换不改变条目类型，不能走 AnnounceShape 的同类型早退。
        AnnounceHeroSurfaces();
        AnnounceLayout(nameof(CornerVisibility), nameof(HeroContent), nameof(HeroRoom),
            nameof(HeroInset), nameof(TailInset), nameof(HeroCardTopMargin), nameof(HeroCardBottomMargin),
            nameof(CardTailGapHeight));
        AnnounceHeroHeights();
        AnnounceLayout(nameof(ColumnVideoVisibility),
            nameof(VideoLineVisibility), nameof(ColumnPickersVisibility));
        AnnounceLayout(nameof(PaperMinHeight), nameof(TailMinHeight), nameof(PictureHeight),
            nameof(TailSpacing), nameof(TailPanelPadding), nameof(OverviewPanelPadding));
        AnnounceSheetLayout();
    }

    /// <summary>
    /// 货架标题前那条短强调线照旧画（2026-12-21 沉浸档退役后不再有收起它的那一档）。
    /// </summary>
    public bool ShowShelfLines => true;

    /// <summary>
    /// 集页整段上方合成的那一块面板在不在 —— <see cref="HeroCardVisibility"/>、<see cref="HeroPlainVisibility"/>、
    /// <see cref="ScrimVisibility"/>、<see cref="HeroInset"/> 和 <see cref="TailInset"/> 五处都问它，判据只写一份。
    /// </summary>
    private bool HeroCard => (IsEpisodePage || PlainDetail) && !IsCompact;

    /// <summary>商店版式下电影、剧、季三页保留双栏纸面结构；单集走卡面/紧凑分支。</summary>
    private bool PlainDetail => ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season;

    /// <summary>
    /// 头图和尾部的内容按多宽排 —— 页面本身的宽。从前是「至少 1280、窄了由 Viewbox 整体缩下去」：那一版换行的
    /// 落点钉在 1280 上不动，窗口窄了只会整体变小（「组件又小又松」）。现在内容按真实页宽排，行装不下就地换行
    /// （按键行、文件选项那几块 chips），左右再按 <see cref="ContentGutterWidth"/> 收窄（2026-11-17 卡片与
    /// 窗口间距那条规则）。版面里吃窗口宽的只剩一样，也在 Core：角图的让位
    /// （<see cref="DetailHero.CornerBoxWidth"/>）—— 封面那一格两个数都是定值，而且只画在宽版式上
    /// （<see cref="DetailHero.ShowsStill"/>）。0 是「还没量」（第一次布局之前）。
    /// </summary>
    public double HeroLayoutWidth => Math.Max(PageWidth, 0);

    /// <summary>
    /// 背景那张位图的高 ÷ 宽（16:9 是 0.5625），图解出来时跟着 <see cref="HeroImage"/> 一起换。它喂两个地方：
    /// 紧凑版式的带高（<see cref="DetailHero.CompactHeight"/>）和背景那一张的盒高
    /// （<see cref="DetailHero.PictureHeight"/>）—— 「窗口收窄时背景图要等比例缩放」要的就是图自己的形状。
    /// <para>
    /// 图还没解出来的时候按 16:9 兜底：背景那几张全是横图，第一帧按它布、真图到了再修正，跟别的版面数同一套
    /// 「先按估值布一遍」的道理。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight), nameof(HeroHeight), nameof(StoreAmbientHeight),
        nameof(ScrimHeight), nameof(PictureHeight), nameof(TailMinHeight), nameof(PaperMinHeight),
        nameof(StoreBackdropHeight), nameof(StoreBackdropWidth))]
    public partial double HeroHeightRatio { get; set; } = 9d / 16;

    /// <summary>当前剧照的原始像素用于两侧补色和文字取色，换图时作废。</summary>
    internal HeroPictureLoader.HeroPixels? BackdropPixels { get; private set; }
    internal UiSettings AppearanceSettings => _settings?.Settings.Ui ?? new UiSettings();

    private DetailHeroCache? _heroCache;

    internal void UseHeroCache(DetailHeroCache cache) => _heroCache = cache;

    internal void UseImagePresentation(Task ready) => _imagePresentation = ready;

    /// <summary>
    /// 解好的封面（集页那张剧海报、其余页面的海报）原图像素 —— 按图收窄那一格的原料
    /// （<see cref="FitStill"/>）。换条目、换图时作废。
    /// </summary>
    private (int Width, int Height)? _stillPixels;

    /// <summary>解好的角图原图像素，同 <see cref="_stillPixels"/>（<see cref="FitCorner"/> 的原料）。</summary>
    private (int Width, int Height)? _cornerPixels;

    /// <summary>
    /// 封面取色用的原图像素 —— 艺术图那一档的顶部环境底从封面取色（2026-11-17 用户令「参考上图使用封面
    /// 颜色加个渐变」）。它只喂 <c>StoreAmbient</c> 的颜色场，不上屏；换条目、换图、换封面时作废。
    /// </summary>
    private HeroPictureLoader.HeroPixels? _stillColorPixels;

    internal HeroPictureLoader.HeroPixels? StillColorPixels => _stillColorPixels;

    /// <summary>封面取色像素到了：告诉页面把艺术图那一档的环境底重画一遍。</summary>
    private void RememberStillColor(HeroPictureLoader.HeroPixels pixels)
    {
        _stillColorPixels = pixels;
        OnPropertyChanged(nameof(StillColorPixels));
    }

    /// <summary>海报按原图比例缩放，宽度决定文字和操作栏剩余空间。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StoreTextWidth), nameof(StoreHeroWidth))]
    public partial double StillWidth { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroContent), nameof(HeroRoom), nameof(HeroColumnHeight),
        nameof(HeroLayoutHeight), nameof(HeroHeight), nameof(StoreAmbientHeight), nameof(ScrimHeight),
        nameof(BodyMinHeight), nameof(TailMinHeight), nameof(PictureHeight),
        nameof(StoreArtHeight), nameof(StoreArtWidth), nameof(StoreArtWashHeight))]
    public partial double StillHeight { get; set; }

    /// <summary>
    /// 右上角那张艺术图这一次画多高 —— 图到手时由 <see cref="ShowCorner"/> 按它的形状算进这个上限盒子里
    /// （<see cref="DetailHero.StillBox"/>，默认 360×202.5，宽窗逐步放大），带高就跟着它长。
    /// <para>
    /// 180 → 270 这一档是「放大集页面右侧的艺术图」（2026-09-12）的直接后果：从前的上限 180 比那一叠字键的
    /// 实测高（两百六七）矮，所以它从来不决定带子的高，也就没有这个数；抬到 270 之后它比那一叠还高，不把它算
    /// 进去就是这张画压在底下的音轨那一行上。
    /// </para>
    /// <para>
    /// 图还没到、或者这一条没有艺术图时是 0 —— 那一档带高仍由字键那一叠和剧照给。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroContent), nameof(HeroRoom), nameof(HeroLayoutHeight), nameof(HeroHeight),
        nameof(StoreAmbientHeight), nameof(ScrimHeight), nameof(BodyMinHeight), nameof(TailMinHeight), nameof(PictureHeight))]
    public partial double CornerHeight { get; set; }

    /// <summary>
    /// 这一页要不要按「背后铺着一张图」那一档布 —— 服务器上有没有那张图（<see cref="ItemArtwork.Hero"/> 问标签
    /// 表的结果），加上集页这次的模式：沉浸宽窗铺图，简洁宽窗合成卡面，紧凑版式沿用背景图。
    /// 判据只写一份，在
    /// <see cref="SpreadsBackdrop"/>。
    /// <para>
    /// 分成两个值是为了「点击主页封面后窗口会闪一下，然后才会进入页面」。版面按有没有这张图分档
    /// （背景层、尾部、纸面下限，<see cref="DetailHero.Height"/>）；拿解好的位图当判据，那一下就是先按
    /// 没有图布一遍、图到了再翻一遍，屏上看着就是闪一下。列表接口回来的条目已经带着标签，所以这句话在
    /// <see cref="Attach"/> 那一刻就答得出：第一帧的版面就是最后的版面，之后到的只是画面本身。
    /// </para>
    /// <para>
    /// 「哪套版式」那一半是唯一会在同一页上翻的一次，翻的时机在 <see cref="OnPageWidthChanged"/> 里
    /// （<see cref="SyncBackdrop"/>）；跨过紧凑断点那一帧的版面跟着翻，和整套版式换掉是同一拍。
    /// </para>
    /// </summary>
    [ObservableProperty]
    public partial bool HeroArt { get; set; }

    /// <summary>沉浸/纸面档退役后整屏背景层不再出现；商店版式的顶部画面走 StoreBackdrop*。</summary>
    public bool BackdropShown => false;

    /// <summary>
    /// 这一页看得见的那一段有多高，由视图在每次改尺寸时量给（<c>DetailPage.OnBodySizeChanged</c>）。它自己
    /// 不上屏，是底下那三个下限（<see cref="BodyMinHeight"/>、<see cref="TailMinHeight"/>、
    /// <see cref="PaperMinHeight"/>）共同的那个自变量：视口高只有布好的版面知道，而拿它算什么归这里。
    /// <para>
    /// 头上那一格不看它 —— 三种页面的带高都由内容给（见 <see cref="HeroHeight"/>）。跟着视口走过的两版，一版
    /// 把片名和那排键压到窗口下沿（「图一页面怎么改的一大片空白」），一版在高窗口上把带子撑到 460 而那一叠只有
    /// 两百来高（「集拉大窗口后会导致左上角空空的」）—— 同一个错的两种长相。
    /// </para>
    /// <para>
    /// 反过来，<em>纸的上沿</em>必须跟着它走：不跟的那一版在不同窗口上盖掉的剧照完全不一样（「拉大或拉小窗口
    /// 会导致背景图被遮挡」），见 <see cref="DetailHero.TailHeight"/>。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight), nameof(PaperMinHeight), nameof(PictureHeight))]
    public partial double Viewport { get; set; }

    /// <summary>
    /// 带子里那一叠字和键（片名、副标题、读数、那排键）实测有多高，由视图量给
    /// （<c>DetailPage.OnHeroStackSizeChanged</c>）。它自己不上屏，是 <see cref="HeroRoom"/> 的自变量。
    /// <para>
    /// 量出来而不是写死：片名折成两行的条目、窄窗口上那一叠会长高，写死一个数就会在那些页面上把字和键挤出
    /// 带子；而剧照比那一叠矮的条目上反过来 —— 写死的那个数在那些页面上就是一格空白。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroContent), nameof(HeroRoom), nameof(HeroLayoutHeight), nameof(HeroHeight),
        nameof(StoreAmbientHeight), nameof(ScrimHeight), nameof(BodyMinHeight), nameof(TailMinHeight),
        nameof(PictureHeight), nameof(StoreArtWashHeight))]
    public partial double StackRoom { get; set; }

    internal bool StoreHeaderStacked => StoreMode && DetailHero.StackStoreHeader(PageWidth, ColumnSpacing);

    /// <summary>
    /// 极窄档封面与片名上下排列，其余宽度并排取高。简介、文件选项和操作的实高另计。
    /// </summary>
    public double HeroContent => StoreDetailsRoom + (StoreHeaderStacked
        ? StackRoom + (StillVisibility == Visibility.Visible ? StillHeight + DetailHero.StorePreviewGap : 0)
        : Math.Max(StackRoom, StillHeight));

    // 空框与成图占同一行。只有从未占位到可见、或取图失败收起时才要重算这一行。
    partial void OnStillPendingChanged(bool value)
    {
        if (StoreHeaderStacked && StillImage is null) NotifyStoreRoom();
    }

    partial void OnStillImageChanged(ImageSource? oldValue, ImageSource? newValue)
    {
        if (StoreHeaderStacked && !StillPending && (oldValue is null || newValue is null)) NotifyStoreRoom();
    }

    /// <summary>
    /// 头部内容和上下留白的合计高度。
    /// <para>
    /// 算在这儿而不在视图里：视图量得到的只有那一叠字键有多高（<see cref="StackRoom"/>，那排键 2026-09-13
    /// 起就是它的最后一个孩子，它的高自然在里面），而「剧照也算进去」「右上角那张艺术图也算进去」「加上
    /// 这一格自己的上下留白」三句是规矩。海报按图自己的形状收窄之后（<see cref="DetailHero.StillBox"/>）
    /// 剧照的高会变，写在视图那个尺寸回调里的那一版只在字键那一叠也跟着变的时候才会重算 —— 带子于是比
    /// 内容高出那么一截，正是「左上角空空的」那种坏法。
    /// </para>
    /// </summary>
    public double HeroRoom => HeroContent + HeroInset.Top + HeroInset.Bottom;

    /// <summary>
    /// 头部的高度由可见内容和留白决定，不随视口的可用高度拉伸。
    /// </summary>
    public double HeroLayoutHeight => HeroRoom;

    /// <summary>
    /// 头部在视口中的高度。从前它等于排出来的高乘一个整体缩放（<c>HeroScale</c>，1024 到 1280 那一段最小缩到
    /// 八成）—— 桌面版式不再整体缩小之后（「收窄窗口后组件要自动换行」）没有这一手了，两者同值。
    /// </summary>
    public double HeroHeight => HeroLayoutHeight;

    /// <summary>
    /// 窗口宽变了（<c>DetailPage.OnBodySizeChanged</c> 量完喊）—— 三件事：封面按新宽重排（集页那一格在紧凑
    /// 版式里跟着收）、角图让位、以及重问一句「这一页这次铺不铺背景图」（<see cref="SyncBackdrop"/>）。
    /// 单集沉浸宽窗铺图，简洁宽窗卡面，紧凑版式保留背景。每一像素都喊，和带高、背景盒高那些绑定同一个
    /// 节奏；做的都是几次乘除加几次属性通知，拖窗口的负载不在这里。
    /// </summary>
    partial void OnPageWidthChanged(double value)
    {
        RefitArtwork();
        OnPropertyChanged(nameof(StoreContentWidth));
    }

    // 三个宽度按页面测量顺序分别到达。后到的窗口宽会改变两侧留白，仍须把角图的宽高上限
    // 和喂给头部的高度一起重算；不能只依赖 PageWidth 或倍率变化时的那一次 FitCorner。
    partial void OnWindowWidthChanged(double value) => FitCorner();

    partial void OnFullWindowWidthChanged(double value) => FitCorner();

    partial void OnStillWidthChanged(double value) => FitCorner();

    /// <summary>
    /// 首次加载、切条目和改宽时先更新封面，再按剩余空间限制角图。
    /// </summary>
    private void RefitArtwork()
    {
        FitStill();
        FitCorner();
    }

    /// <summary>
    /// 封面按原图比例放进右栏实测高度，宽度不超过 260。没有实测值时保留首帧占位。
    /// </summary>
    private void FitStill()
    {
        // 2026-11-17 用户令「封面放大一点，上方和徽标上方平行，下方和播放按钮下方平行」：
        // 高取右栏那一段实测（StoreCoverRoom），宽按图自己的比例、收在 260 以内。
        (StillWidth, StillHeight) = DetailHero.StoreStillBox(
            _stillPixels?.Width ?? 0, _stillPixels?.Height ?? 0, StoreCoverRoom);
    }

    /// <summary>
    /// 角图那一格按现在的宽排 —— 让多少位由 <see cref="CornerMaxWidth"/> 给（封面的宽进去，题栏的保底出来），
    /// 高按位图自己的形状收进盒子里、喂带高（<see cref="CornerHeight"/> → <see cref="HeroRoom"/>）。
    /// 没有图的时候高回 0，那一栏收着 —— 同换条目时的那两句清空。
    /// </summary>
    private void FitCorner()
    {
        OnPropertyChanged(nameof(CornerMaxWidth));
        OnPropertyChanged(nameof(CornerMaxHeight));
        OnPropertyChanged(nameof(CornerVisibility));

        var maxW = CornerMaxWidth;

        if (_cornerPixels is { } pixels
            && DetailHero.StillBox(
                pixels.Width, pixels.Height,
                maxW, maxW * DetailHero.CornerHeight / DetailHero.CornerWidth) is { } fit)
        {
            CornerHeight = fit.Height;
        }
        else
        {
            CornerHeight = 0;
        }
    }

    /// <summary>
    /// 头图里那几样东西（封面、片名那一栏）靠上还是靠下站。判据就是 <see cref="HeroCard"/>：只有集页的宽版式靠上。
    /// <para>
    /// 集页靠上：那一格的高本来就是它里面那一叠量出来的（<see cref="HeroRoom"/>），靠上就是「内容从这一格的
    /// 上沿起」—— 「把集页面的封面向上移」（2026-09-12）说的就是它：从前靠下站，于是封面头顶上凭空留着百来
    /// 像素，而那正是他圈出来的那一块。右上角那张艺术图也能把这一格撑高（<see cref="CornerHeight"/> 比那一叠
    /// 还高的时候），靠上站的话多出来的一截落在底下，封面和片名照旧贴在上沿。
    /// </para>
    /// <para>
    /// 别的页面靠下：电影、剧、季那三页的带高常态就是内容的高（<see cref="DetailHero.WideHeight"/>，352
    /// 正好装下海报加两道边，富余只有在封面比那一叠矮的条目上才有一点），靠下站就是海报和那一栏字（连同
    /// 尾上的那排键）的下沿对齐 —— 他夸过的就是这一页的样子（「电影那边处理的就很好」）。紧凑版式同理：
    /// 那一档有画面可铺的时候带子就是那条等比的画面（<see cref="DetailHero.CompactHeight"/>，比内容高出来
    /// 的部分是画面），片名压在画面的下沿上，参考图上正是这个样子；没有画面可铺时带子等于内容的高，两个
    /// 对齐摆出来一模一样。
    /// </para>
    /// <para>
    /// 沉浸宽版式也靠上（2026-11-14 用户令「右侧的徽标要和封面图一样高，没有徽标的时候片名要和封面一样高」）：
    /// 那一档这一栏被撑到封面同高（<see cref="HeroColumnHeight"/>），徽标（没有徽标时是片名）从封面的上沿起排，
    /// 2026-11-15 用户撤回均摊间距后，操作那排键连同「剩余 x 分钟」按常态小间距向上排列；最小高度只保留
    /// 内容下方的空白，不再把按钮推到封面下沿（见 <c>DetailPage.LayoutHeroColumn</c>）。
    /// </para>
    /// </summary>
    public VerticalAlignment HeroContentAlignment => VerticalAlignment.Top;

    /// <summary>沉浸宽版式退役（2026-12-21），片名栏不再按封面高度撑高。</summary>
    public double HeroColumnHeight => 0;

    /// <summary>商店版式下封面一律顶对齐。</summary>
    public VerticalAlignment CoverAlignment => VerticalAlignment.Top;

    /// <summary>
    /// 右上角艺术图这一次的上限盒宽，默认 360，窗口超过 1280 后逐步放大至 540，
    /// （<see cref="DetailHero.CornerWidth"/>，这个数只在那里写一遍），以下让位给题栏
    /// （<see cref="DetailHero.CornerBoxWidth"/>：封面的宽进去，题栏的保底出来）。取图那一头
    /// （<see cref="ShowCorner"/> → <see cref="FitCorner"/>）读的也是它，两处不会分叉。
    /// 输入变化后由 <see cref="FitCorner"/> 同步宽高上限与头部高度；窗口宽晚于页宽到达时也要重算。
    /// </summary>
    public double CornerMaxWidth => DetailHero.CornerBoxWidth(PageWidth - (2 * ContentGutterWidth), StillWidth, _cornerScale);

    /// <inheritdoc cref="CornerMaxWidth"/>
    public double CornerMaxHeight => CornerMaxWidth * DetailHero.CornerHeight / DetailHero.CornerWidth;

    /// <summary>窗口和显示器的宽度都使用 DIP；侧栏只影响题栏让位，不影响放大进度。</summary>
    internal void SetCornerViewport(double windowWidth, double maximumWidth)
    {
        var scale = DetailHero.CornerScale(windowWidth, maximumWidth);
        if (_cornerScale == scale) return;

        _cornerScale = scale;
        FitCorner();
    }

    /// <summary>
    /// 背景那一张这次画多高 —— <see cref="DetailHero.PictureHeight"/>：宽窗铺满视口，窄窗整张等比缩，带子是
    /// 它的下限。画在 <c>DetailPage</c> 标记里那个跟宽走的盒子（<c>BackdropPicture</c>）上，层本身照旧铺满
    /// 整个视口 —— 盒子底下多出来的那段交给压暗的尾部。
    /// <para>
    /// <b>沉浸版式（<see cref="Showcase"/>）里它一律铺到窗口下沿。</b>那一档正文不再有纸面接着，背景要从片名一直
    /// 透到页尾；按页宽给高的话，比 16:9 更竖的窗口上画面只占第一屏上面那一条，下方组件就压在一片页底色上
    /// （2026-10-31 在竖屏上实拍到的黑带）。盒子仍然铺满整页、UniformToFill 照旧裁中间那一段 —— 反正这一层
    /// 是压暗过的模糊背景，裁掉的不是任何要读的东西。
    /// </para>
    /// <para>
    /// 加 <see cref="HeaderLift"/> 是因为背景那一层被顶上去越过标题栏了（<c>DetailPage.LiftBackdrop</c> 给它
    /// 一个负的上边距）：盒子从窗口上沿起画，视口高只到标题栏下面那一线，差的那一截就是窗口下沿的一条黑边
    /// （2026-10-31 实拍：底下 48 像素是页底色）。
    /// </para>
    /// </summary>
    public double PictureHeight => DetailHero.PictureHeight(PageWidth, HeroHeightRatio, Viewport, HeroHeight);

    /// <summary>窄窗也保留封面。等图时先占位，避免图片到达时正文横移，失败后释放占位。</summary>
    public Visibility StillVisibility => Show(StillImage is not null || StillPending);

    // 附加到单集后、详情或预览尚未应用时，ItemType 从列表条目回退，IsEpisodePage 仍为 false。
    // 只有这段时间的非紧凑单集使用原宽度曲线。不能把首载间距也当成已加载后的定值。
    private double Squeeze => !IsCompact && !IsEpisodePage && ItemType == EmbyItemType.Episode
        ? Math.Round(DetailHero.Narrow(PageWidth), 2)
        : 0;

    /// <summary>商店头部宽窗保留顶部空位，窄窗剧照铺满时，上沿和左右同距。</summary>
    public Thickness HeroInset
    {
        get
        {
            var inset = DetailHero.StorePageInset(PageWidth) + ContentGutterWidth;
            return new(inset, DetailHero.StoreHeroInsetTop(PageWidth), inset, 0);
        }
    }

    /// <summary>文件选项面板自带 24 的左右内边距，扣掉它后文字与封面、正文对齐。</summary>
    public Thickness TailInset
    {
        get
        {
            var inset = DetailHero.StorePageInset(PageWidth) - 24 + ContentGutterWidth;
            return new(inset, 2, inset, 0);
        }
    }

    /// <summary>商店版式不需要为旧卡面的底部圆角单独留高。</summary>
    public double CardTailGapHeight => 0d;

    /// <summary>紧凑单集的文件选项在尾部，竖距与面板内边距均为 8。</summary>
    public double TailSpacing => IsCompact
        ? 8
        : DetailHero.Between(DetailHero.TailGapRoom, DetailHero.TailGapTight, Squeeze);

    public Thickness TailPanelPadding
    {
        get
        {
            var vertical = IsCompact ? 8 : DetailHero.Between(DetailHero.TailPadRoom, DetailHero.TailPadTight, Squeeze);
            return new(24, vertical, 24, vertical);
        }
    }

    /// <summary>封面下的两行简介左右与文件选项对齐。</summary>
    public Thickness OverviewPanelPadding => new(0, 2, 0, 0);

    /// <summary>
    /// 正文卡片这一次离窗口左右边还要再收窄多少（<c>HeroInset</c>／<c>TailInset</c>／<c>SheetPadding</c>
    /// 共用这一份）。2026-11-17 用户令「订阅详情页的卡片和媒体详情页的卡片：窗口宽度大于 1500 时卡片和窗口
    /// 的间距自动切换为 170，窗口大于 2250 时拉宽窗口不直接切换间距，而是跟随窗口大小调整」，2026-11-18
    /// 再补「窗口最宽时卡片和侧边栏的间距为 300」：目标间距由 <see cref="DetailHero.CardWindowGap"/> 给
    /// （2K 屏最大化 2560 宽时 300），减掉卡片原来的页边留白（<see cref="BaseCardEdge"/>）就是这一份；
    /// 三处一起加，头部、尾部与卡片的列内对齐因此不变。窗口宽取整扇（<see cref="FullWindowWidth"/>，含侧栏）。
    /// <para>
    /// 2026-11-24 用户令「媒体详情页和订阅详情页的卡片最大宽度，要和主页轮播图的最大宽度一致」：商店档再叠
    /// <see cref="DetailHero.StoreCardCapGutter"/>，自然宽超过 <see cref="DetailHero.StoreCardMaxWidth"/>（1860）
    /// 时两侧平分多出来的那一截，卡片与主页轮播同宽、同行；没超过的窗口这一笔是 0。沉浸、纸面与紧凑档不封顶。
    /// </para>
    /// </summary>
    public double ContentGutterWidth => DetailHero.CardWindowGutter(
        FullWindowWidth > 0 ? FullWindowWidth : StoreWindowWidth, BaseCardEdge)
        + StoreCardCapGutter;

    /// <summary>
    /// 商店档卡片封顶的那一笔（<see cref="DetailHero.StoreCardCapGutter"/>）：页宽、卡片原本的页边留白与整扇
    /// 窗口宽都取与 <see cref="ContentGutterWidth"/> 同一份数，两处相加才是屏上真正写进边距的值。
    /// </summary>
    private double StoreCardCapGutter => DetailHero.StoreCardCapGutter(
        PageWidth, BaseCardEdge, FullWindowWidth > 0 ? FullWindowWidth : StoreWindowWidth);

    /// <summary>
    /// 收窄之前卡片外沿离内容列边缘的距离：商店档是 <c>StorePageInset</c>，沉浸／纸面档是纸面那 10 加
    /// 内边距 8，集页那块板与紧凑档是 10 加 28。只给 <see cref="ContentGutterWidth"/> 做减法用。
    /// </summary>
    private double BaseCardEdge => DetailHero.StorePageInset(PageWidth);

    /// <summary>集页那块板的上半截（<c>HeroCardTop</c>）—— 左右仍比正文卡片多 20，整块跟着同一份收窄走。</summary>
    public Thickness HeroCardTopMargin => new(38 + ContentGutterWidth, 8, 38 + ContentGutterWidth, 0);

    /// <summary>集页那块板的下半截（<c>HeroCardBottom</c>）—— 同 <see cref="HeroCardTopMargin"/>。</summary>
    public Thickness HeroCardBottomMargin => new(38 + ContentGutterWidth, 0, 38 + ContentGutterWidth, 0);

    /// <summary>
    /// 正文纸面那一层的内边距（<c>BodySheet.Padding</c>）—— 默认宽详情左8加面板24，内容与封面左沿32对齐。
    /// <para>
    /// 纸面上沿紧跟着尾部最后一块（剧情说明），28 加上底下第一块自己的 24 就是「简介到 更多来自 之间那一大段
    /// 空」的大半（2026-10-13 的截图里最显眼的一处）。左右同为8，配面板内24形成对称32的内容留白；单集和紧凑档保留原左右28。
    /// </para>
    /// <para>
    /// 沉浸档把上下收到 10 / 14：那一档没有纸，28 只是把第一块货架从剧情说明底下推开。
    /// </para>
    /// <para>
    /// 商店档上沿收到 14（2026-11-16 用户令「媒体详情页下方的卡片往上移，参考订阅详情页的间距」，
    /// 随后补一句「卡片接在背景图下方，留一点点空隙即可」）：尾部那一段自己的上留白还有 2
    /// （<see cref="TailInset"/>），两者合起来正是 <c>StorePreviewGap</c> 那 16 —— 首卡离头部最后一行
    /// （音频下拉）以及右侧剧照下沿都只隔这一道缝，不再多一截空气。原 28 是纸面档给剧情说明留的，
    /// 商店档那条缝由尾部自己（StoreTailHeight）让出来了。左右在 <c>StorePageInset</c> 之外再收
    /// <see cref="ContentGutterWidth"/>（2026-11-17 卡片与窗口间距那条规则），两边仍对称。
    /// </para>
    /// </summary>
    public Thickness SheetPadding
    {
        get
        {
            var inset = DetailHero.StorePageInset(PageWidth) - 10 + ContentGutterWidth;
            return new(inset, 14, inset, 28);
        }
    }

    /// <summary>
    /// 纸面上那几块（单集、媒体信息、剧季、相似、演职人员）之间的竖距（<c>BodySheet.Spacing</c>）——
    /// 四类页面、宽窄窗口共用。
    /// </summary>
    public double SheetSpacing => 10;

    /// <summary>
    /// 正文货架的原模式留白由 DetailSectionCard 写入；商店模式统一采用卡内标题与内容留白。
    /// <para>
    /// 那几块在沉浸档里没有底也没有框（<c>DetailPage.Showcase.cs</c> 把它们的画刷淡到 0），24 的上下留白于是
    /// 只剩「把两块货架隔开」一个作用，而隔着模糊背景读起来就是一截空。左右不动，货架标题和卡片的左沿不变。
    /// </para>
    /// </summary>
    public Thickness BodyPanelPadding => new(24, 12, 24, 12);

    /// <summary>封面与片名的间距也参与上下排列断点计算。</summary>
    public double ColumnSpacing => 22;

    /// <summary>
    /// 带子下沿那道渐深罩子这一次有多高 —— <see cref="DetailHero.ScrimSpan"/>：带子收窄了它就跟着收，
    /// 不然它会从带子的上沿溢出去，而标题条上那层洗（<see cref="DetailHero.TopWash"/>）算的是收完的那一块。
    /// </summary>
    public double ScrimHeight => DetailHero.ScrimSpan(HeroHeight);

    /// <summary>
    /// 正文那张纸的下限 —— 见 <see cref="DetailHero.BodyHeight"/>：内容短的页面上把看得见的那一段补满，
    /// 「滑到下面不用显示背景」靠的是这张纸真的盖住了背后那张图。有剧照的那一档富余高度改由
    /// <see cref="TailMinHeight"/> 吃掉，这一支管的是没有剧照的那一档。
    /// </summary>
    public double BodyMinHeight => DetailHero.BodyHeight(Viewport, HeroHeight);

    /// <summary>
    /// 纸面上沿的线，视口坐标 —— 阈值窗口的高（<see cref="DetailHero.PaperLineFor"/>，跟着显示器走：4K 屏
    /// 1080、2K 屏 900、1080p 屏 768）减掉标题栏加面包屑那截，由页面量好送进来（<c>DetailPage.SyncPaperLine</c>）。
    /// 0 是「还没送到」：那一档不撑尾部（<see cref="DetailHero.TailHeight"/> 的约定），纸面回到由内容定的位置。
    /// <para>
    /// 换显示器、换主题（面包屑那截的高跟着字号走）、窗口换尺寸都会让这个数变，所以由视图在那几处显式重写，
    /// 而不是算出来的属性。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    public partial double PaperLine { get; set; }

    /// <summary>
    /// 标题栏加面包屑让出来的那一截有多高，由页面量好送进来（<c>DetailPage.LiftBackdrop</c>，和
    /// <see cref="PaperLine"/> 同一处量的同一个数）。0 是「还没量到」。它只喂一件事：背景画面盒站在窗口的
    /// 上沿，它的下沿折进滚动内容的坐标要减掉这一截 —— 见 <see cref="TailMinHeight"/>。
    /// </summary>
    [ObservableProperty]
    public partial double HeaderLift { get; set; }

    /// <summary>
    /// 头图底下那段压暗的尾部的下限 —— 见 <see cref="DetailHero.TailHeight"/>：尾部先补满第一屏减掉带子那么多，
    /// 于是正文那张纸从第一屏的下沿起，「拉大或拉小窗口」都不会把那道不透明的边提到剧照上。撑到纸面那条线
    /// （<see cref="PaperLine"/>，窗口高过阈值）就不再撑，富余的高度归纸 —— 不然剧情说明底下那段空画面会跟着
    /// 窗口一起长（「下面越改空位越大」）。过了那条线之后纸就跟着窗口一像素一像素地露出来，中间没有台阶
    /// （「拉大窗口之后下面突然冒出一大截」）。
    /// <para>
    /// 还有第三道上限：背景那一张的下沿。尾部是「压暗的画面」，等比画面条底下已经没有画面，撑过去就是一段
    /// 空位 —— 纸面和货架被压到老下面去，中间空着一大块（他 2026-09-12 指着的那张截图）。撑到画面下沿为止，
    /// 底下的空当交给正文的内容自动补上。坐标系要折一次：画面盒顶在窗口的上沿（<c>DetailPage.LiftBackdrop</c>），
    /// 它的下沿折进滚动内容的坐标得减掉标题栏加面包屑那一截（<see cref="HeaderLift"/>）—— 从前直接拿
    /// <see cref="PictureHeight"/> 当下沿，尾部永远多撑出一截标题栏高的空黑，那截空黑加纸面上的留白正是
    /// 「黑色渐变下方不要留太大的空位」框住的那一块（2026-09-13）。
    /// </para>
    /// </summary>
    public double TailMinHeight => StoreBackdropVisibility == Visibility.Visible
        ? DetailHero.StoreTailHeight(StoreBackdropHeight, HeroHeight, DetailHero.StorePreviewGap)
        : 0;

    /// <summary>
    /// 正文那张纸自己的下限 —— 见 <see cref="DetailHero.PaperHeight"/>：滚到底的那一屏只能有纸。
    /// <para>
    /// 只跟着 <see cref="Viewport"/> 和 <see cref="HeroArt"/> 走，所以不进 <see cref="AnnounceShape"/>：那两个
    /// 都是 observable 的，值真变了就会自己喊一声。<see cref="TailMinHeight"/> 不同 —— 它还看带高，而带高跟着
    /// 页面的种类走。
    /// </para>
    /// </summary>
    public double PaperMinHeight => DetailHero.PaperHeight(Viewport, BackdropShown);

    /// <summary>
    /// The file 播放 would start: the item itself for a film, the next unwatched episode for a show.
    /// Null for a series or season whose episodes have not arrived, which is what collapses the button.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText), nameof(ResumePlay), nameof(NotResumePlay), nameof(PlayVisibility),
        nameof(RestartVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]
    [NotifyPropertyChangedFor(nameof(ProgressValue), nameof(ResumeRemain), nameof(ResumeVisibility),
        nameof(RemainingTimeVisibility), nameof(InfoVisibility), nameof(PickersVisibility),
        nameof(ColumnPickersVisibility), nameof(WideProgressVisibility))]
    // 有断点没断点翻了宽版式进度那一行（WideProgressShown），其余三页的带高跟着给它留房 ——
    // 带高一变，站在带高上的这一串都得重喊一遍（同 PageWidth 的名单）。
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight), nameof(HeroHeight), nameof(StoreAmbientHeight),
        nameof(PictureHeight), nameof(ScrimHeight), nameof(BodyMinHeight), nameof(TailMinHeight))]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand))]
    public partial EmbyItem? PlayTarget { get; set; }
}
