using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Media;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 商店版式：紧凑判定、艺术图与正文几何。载入见 DetailViewModel.Loading.cs，图像见 DetailViewModel.Artwork.cs。

public sealed partial class DetailViewModel : PageViewModel
{
    /// <summary>四类媒体详情中只有窄窗单集将文件选项移到尾部，封面和操作位置不变。</summary>
    public bool IsCompact => !PlainDetail && DetailHero.IsCompact(PageWidth);

    private void AnnounceCoverLayout() => AnnounceLayout(nameof(IsCompact), nameof(StillVisibility),
        nameof(CoverPlayVisibility), nameof(CoverShadeVisibility));

    private void AnnounceStoreArtwork() => AnnounceLayout(nameof(StoreBackdropVisibility), nameof(StoreCornerArtVisibility),
        nameof(StoreArtHeight), nameof(StoreArtWidth), nameof(StoreArtMargin), nameof(StoreArtWashHeight), nameof(StoreArtSelected));

    private void AnnounceHeroSurfaces() => AnnounceLayout(nameof(HeroCardShown), nameof(ScrimVisibility));

    private void AnnounceHeroHeights() => AnnounceLayout(nameof(StoreBackdropHeight), nameof(StoreAmbientHeight),
        nameof(HeroHeight), nameof(ScrimHeight), nameof(BodyMinHeight));

    internal void RefreshAppearance()
    {
        AnnounceLayout(nameof(OverviewMaxLines), nameof(OverviewTrimming), nameof(OverviewVisibility),
            nameof(ReadMoreText), nameof(ReadMoreVisibility),
            nameof(TrailerButtonVisibility), nameof(StoreCoverActionsVisibility));
        AnnounceStoreArtwork();
        AnnounceLayout(nameof(StoreBackdropWidth), nameof(StoreTextWidth), nameof(StoreHeroWidth),
            nameof(StoreContentWidth), nameof(StorePreviewMargin));
        AnnounceCoverLayout();
        OnPropertyChanged(nameof(PickersVisibility));
        // 设置切换不改变条目类型，不能走 AnnounceShape 的同类型早退。
        AnnounceHeroSurfaces();
        AnnounceLayout(nameof(HeroContent), nameof(HeroInset), nameof(TailInset));
        AnnounceHeroHeights();
        AnnounceLayout(nameof(ColumnVideoVisibility),
            nameof(VideoLineVisibility), nameof(ColumnPickersVisibility));
        AnnounceLayout(nameof(TailMinHeight), nameof(TailSpacing), nameof(TailPanelPadding), nameof(SheetPadding));
    }

    /// <summary>文件选项与视频信息走双栏布局，单集窄窗使用尾部布局。</summary>
    private bool HeroCard => (IsEpisodePage || PlainDetail) && !IsCompact;

    /// <summary>商店版式下电影、剧、季三页保留双栏纸面结构；单集走卡面/紧凑分支。</summary>
    private bool PlainDetail => ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season;

    /// <summary>
    /// 头图和尾部的内容按多宽排 —— 页面本身的宽。从前是「至少 1280、窄了由 Viewbox 整体缩下去」：那一版换行的
    /// 落点钉在 1280 上不动，窗口窄了只会整体变小（「组件又小又松」）。现在内容按真实页宽排，行装不下就地换行
    /// （按键行、文件选项那几块 chips），左右再按 <see cref="ContentGutterWidth"/> 收窄（2026-11-17 卡片与
    /// 窗口间距那条规则）。0 表示第一次布局之前还没有测量。
    /// </summary>
    public double HeroLayoutWidth => Math.Max(PageWidth, 0);

    /// <summary>当前剧照的原始像素用于两侧补色和文字取色，换图时作废。</summary>
    internal HeroPictureLoader.HeroPixels? BackdropPixels { get; private set; }

    private DetailHeroCache? _heroCache;

    internal void UseHeroCache(DetailHeroCache cache) => _heroCache = cache;

    internal void UseImagePresentation(Task ready) => _imagePresentation = ready;

    /// <summary>
    /// 解好的封面（集页那张剧海报、其余页面的海报）原图像素 —— 按图收窄那一格的原料
    /// （<see cref="FitStill"/>）。换条目、换图时作废。
    /// </summary>
    private (int Width, int Height)? _stillPixels;

    /// <summary>只记录原图形状，商店艺术图与封面同高，不参与标题列测量。</summary>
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
    [NotifyPropertyChangedFor(nameof(HeroContent), nameof(StoreBackdropHeight), nameof(StoreAmbientHeight),
        nameof(HeroHeight), nameof(ScrimHeight),
        nameof(BodyMinHeight), nameof(TailMinHeight),
        nameof(StoreArtHeight), nameof(StoreArtWidth), nameof(StoreArtWashHeight))]
    public partial double StillHeight { get; set; }

    /// <summary>视口只决定正文最小高度。剧照与尾部按页宽和头部实高排版。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    public partial double Viewport { get; set; }

    /// <summary>
    /// 带子里那一叠字和键（片名、副标题、读数、那排键）实测有多高，由视图量给
    /// （<c>DetailPage.OnHeroStackSizeChanged</c>）。它自己不上屏，是 <see cref="HeroHeight"/> 的自变量。
    /// <para>
    /// 量出来而不是写死：片名折成两行的条目、窄窗口上那一叠会长高，写死一个数就会在那些页面上把字和键挤出
    /// 带子；而剧照比那一叠矮的条目上反过来 —— 写死的那个数在那些页面上就是一格空白。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroContent), nameof(StoreBackdropHeight), nameof(StoreAmbientHeight),
        nameof(HeroHeight), nameof(ScrimHeight), nameof(BodyMinHeight), nameof(TailMinHeight),
        nameof(StoreArtWashHeight))]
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

    /// <summary>头部高度由标题、封面、操作和留白决定。封面或文字晚到时各自触发重排。</summary>
    public double HeroHeight => HeroContent + HeroInset.Top + HeroInset.Bottom;

    partial void OnPageWidthChanged(double value)
    {
        FitStill();
        OnPropertyChanged(nameof(StoreContentWidth));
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

    /// <summary>封面与片名的间距也参与上下排列断点计算。</summary>
    public double ColumnSpacing => 22;

    /// <summary>
    /// 带子下沿那道渐深罩子这一次有多高 —— <see cref="DetailHero.ScrimSpan"/>：带子收窄了它就跟着收，
    /// 不然它会从带子的上沿溢出去，而标题条上那层洗（<see cref="DetailHero.TopWash"/>）算的是收完的那一块。
    /// </summary>
    public double ScrimHeight => DetailHero.ScrimSpan(HeroHeight);

    /// <summary>内容短的页面上，正文至少填满视口扣除头部后的剩余空间。</summary>
    public double BodyMinHeight => DetailHero.BodyHeight(Viewport, HeroHeight);

    /// <summary>有剧照时让首卡避开画面下沿，预告控件已经在画面内。</summary>
    public double TailMinHeight => StoreBackdropVisibility == Visibility.Visible
        ? DetailHero.StoreTailHeight(StoreBackdropHeight, HeroHeight, DetailHero.StorePreviewGap)
        : 0;

    /// <summary>
    /// The file 播放 would start: the item itself for a film, the next unwatched episode for a show.
    /// Null for a series or season whose episodes have not arrived, which is what collapses the button.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText), nameof(ResumePlay), nameof(NotResumePlay), nameof(PlayVisibility),
        nameof(RestartVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]
    [NotifyPropertyChangedFor(nameof(InfoVisibility), nameof(PickersVisibility), nameof(ColumnPickersVisibility))]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand))]
    public partial EmbyItem? PlayTarget { get; set; }
}
