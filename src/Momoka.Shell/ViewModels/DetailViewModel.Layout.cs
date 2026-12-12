using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Media;
using Momoka.Shell.Services;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 版式与外观：紧凑/沉浸判定、艺术图与正文几何、遮罩和模糊。载入见 DetailViewModel.Loading.cs，图像见 DetailViewModel.Artwork.cs。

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
    // 简洁模式在窄窗也保留封面与双栏操作。沉浸模式和单集仍使用原紧凑断点。
    public bool IsCompact => !PlainDetail && DetailHero.IsCompact(PageWidth);

    /// <summary>沉浸开关开启时，电影、剧、季和单集宽窗让开正文纸面；窄窗仍使用紧凑排版。</summary>
    public bool Showcase => DetailHero.Immersive(ImmersiveEnabled, IsCompact, BackdropShown, ItemType);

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

    internal void RefreshAppearance()
    {
        OnPropertyChanged(nameof(StoreMode));
        // 商店档那颗连播开关与沉浸档的药丸轮流出现，跟着模式一起换。
        OnPropertyChanged(nameof(StoreContinueVisibility));
        OnPropertyChanged(nameof(ColumnContinueVisibility));
        OnPropertyChanged(nameof(OverviewMaxLines));
        OnPropertyChanged(nameof(OverviewTrimming));
        OnPropertyChanged(nameof(OverviewVisibility));
        OnPropertyChanged(nameof(ReadMoreText));
        OnPropertyChanged(nameof(ReadMoreVisibility));
        OnPropertyChanged(nameof(DirectorsVisibility));
        OnPropertyChanged(nameof(RemainingTimeVisibility));
        OnPropertyChanged(nameof(TrailerButtonVisibility));
        OnPropertyChanged(nameof(StoreCoverActionsVisibility));
        OnPropertyChanged(nameof(ColumnWatchedLabelsVisibility));
        OnPropertyChanged(nameof(CompactVisibility));
        OnPropertyChanged(nameof(ColumnActionsVisibility));
        OnPropertyChanged(nameof(StoreBackdropVisibility));
        OnPropertyChanged(nameof(StoreCornerArtVisibility));
        OnPropertyChanged(nameof(StoreArtHeight));
        OnPropertyChanged(nameof(StoreArtWidth));
        OnPropertyChanged(nameof(StoreArtMargin));
        OnPropertyChanged(nameof(StoreArtWashHeight));
        OnPropertyChanged(nameof(StoreBackdropHeight));
        OnPropertyChanged(nameof(StoreAmbientHeight));
        OnPropertyChanged(nameof(StoreBackdropWidth));
        OnPropertyChanged(nameof(StoreTextWidth));
        OnPropertyChanged(nameof(StoreHeroWidth));
        OnPropertyChanged(nameof(StoreContentWidth));
        OnPropertyChanged(nameof(StorePreviewMargin));
        OnPropertyChanged(nameof(TailMinHeight));
        SyncBackdrop();
        RefitArtwork();
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(StillVisibility));
        OnPropertyChanged(nameof(CoverPlayVisibility));
        OnPropertyChanged(nameof(CoverShadeVisibility));
        OnPropertyChanged(nameof(CompactVisibility));
        OnPropertyChanged(nameof(CornerVisibility));
        OnPropertyChanged(nameof(ColumnActionsVisibility));
        OnPropertyChanged(nameof(WideProgressVisibility));
        OnPropertyChanged(nameof(PickersVisibility));
        // 设置切换不改变条目类型，不能走 AnnounceShape 的同类型早退。
        OnPropertyChanged(nameof(HeroCardVisibility));
        OnPropertyChanged(nameof(HeroCardShown));
        OnPropertyChanged(nameof(HeroPlainVisibility));
        OnPropertyChanged(nameof(ScrimVisibility));
        OnPropertyChanged(nameof(HeroContentAlignment));
        OnPropertyChanged(nameof(CoverAlignment));
        OnPropertyChanged(nameof(CornerVisibility));
        OnPropertyChanged(nameof(HeroContent));
        OnPropertyChanged(nameof(HeroRoom));
        OnPropertyChanged(nameof(HeroInset));
        OnPropertyChanged(nameof(TailInset));
        OnPropertyChanged(nameof(HeroCardTopMargin));
        OnPropertyChanged(nameof(HeroCardBottomMargin));
        OnPropertyChanged(nameof(TailMargin));
        OnPropertyChanged(nameof(CardTailGapHeight));
        OnPropertyChanged(nameof(HeroLayoutHeight));
        OnPropertyChanged(nameof(HeroHeight));
        OnPropertyChanged(nameof(StoreAmbientHeight));
        OnPropertyChanged(nameof(ScrimHeight));
        OnPropertyChanged(nameof(BodyMinHeight));
        OnPropertyChanged(nameof(Narrow));
        OnPropertyChanged(nameof(Squeeze));
        OnPropertyChanged(nameof(ColumnVideoVisibility));
        OnPropertyChanged(nameof(VideoLineVisibility));
        OnPropertyChanged(nameof(ColumnPickersVisibility));
        UpdateHeroBlur();
        OnPropertyChanged(nameof(Showcase));
        OnPropertyChanged(nameof(TailMinHeight));
        OnPropertyChanged(nameof(PaperMinHeight));
        OnPropertyChanged(nameof(PictureHeight));
        OnPropertyChanged(nameof(TailSpacing));
        OnPropertyChanged(nameof(TailPanelPadding));
        OnPropertyChanged(nameof(OverviewPanelPadding));
        OnPropertyChanged(nameof(SheetPadding));
        OnPropertyChanged(nameof(SheetSpacing));
        OnPropertyChanged(nameof(BodyPanelPadding));
        OnPropertyChanged(nameof(ShowShelfLines));
    }

    /// <summary>
    /// 货架标题前那条短强调线和底下那条通栏线画不画 —— 沉浸档都不画（2026-10-31 用户令「把线条去掉」）。
    /// 那一档纸面和面板都让开了，一条横贯整页的发丝线压在模糊背景上就是一条没来由的线；还原档照旧画。
    /// </summary>
    public bool ShowShelfLines => !Showcase;

    /// <summary>
    /// 集页整段上方合成的那一块面板在不在 —— <see cref="HeroCardVisibility"/>、<see cref="HeroPlainVisibility"/>、
    /// <see cref="ScrimVisibility"/>、<see cref="HeroInset"/> 和 <see cref="TailInset"/> 五处都问它，判据只写一份。
    /// </summary>
    private bool HeroCard => (IsEpisodePage && !Showcase || PlainDetail) && !IsCompact;

    /// <summary>沉浸总开关只改变外观，不改变单集、海报或播放目标语义。</summary>
    private bool ImmersiveEnabled => _settings?.Settings.Ui.EnableImmersive != false;

    private bool PlainDetail => !ImmersiveEnabled
        && ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season;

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
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(PaperMinHeight))]
    [NotifyPropertyChangedFor(nameof(Showcase))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    [NotifyPropertyChangedFor(nameof(SheetPadding))]
    [NotifyPropertyChangedFor(nameof(SheetSpacing))]
    [NotifyPropertyChangedFor(nameof(BodyPanelPadding))]
    [NotifyPropertyChangedFor(nameof(ShowShelfLines))]
    [NotifyPropertyChangedFor(nameof(StoreBackdropHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(StoreBackdropWidth))]
    public partial double HeroHeightRatio { get; set; } = 9d / 16;

    // 裁切模糊的三个数：门槛（裁切不超过它不糊 —— 「提高拉长窗口后，背景被裁切触发背景图模糊的阈值」，
    // 拉长窗口头几档的轻微裁切不值得整张图陪着糊）、裁到最狠再加多少（BackdropBlur.CropRadius 的 extra）、
    // 按多大一档量化（step）。量化是给拖窗口的：占比一路变，档位不跟着一路变，重糊只发生在换档那一下。
    private const double CropBlurStart = 0.25;
    private const int CropBlurExtra = 32;
    private const int CropBlurStep = 8;

    /// <summary>解好的头图原图像素 —— 裁切模糊的原料。导航换条目、换图时整个作废。</summary>
    private HeroPictureLoader.HeroPixels? _heroPixels;
    internal HeroPictureLoader.HeroPixels? BackdropPixels => _heroPixels;
    internal UiSettings AppearanceSettings => _settings?.Settings.Ui ?? new UiSettings();

    private NavigationTimingRun? _heroTiming;
    private DetailHeroCache? _heroCache;
    private DetailHeroCache.Ticket? _heroCacheTicket;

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

    /// <summary>上一次渲染用的模糊档位；-1 是「还没出过图」。</summary>
    private int _heroBlurRadius = -1;

    /// <summary>重糊的生代号：谁后到谁算数，路上换了档就作废先回来那一张。</summary>
    private int _heroBlurGeneration;

    /// <summary>这一张头图正在重糊 —— 换档之前先拦住「旧的那张盖上来」。</summary>
    private bool _heroRendering;

    /// <summary>
    /// 这一趟重糊的取消牌。拖窗口一次换十几档，旧的一趟要当场停下 —— 1280×720 上一趟 σ=24 的卷积是秒级的，
    /// 不取消就会攒成一队，屏上停在几秒前的读数。条目离开也走它（<see cref="Cancel"/>）。
    /// </summary>
    private CancellationTokenSource? _blurCancel;

    /// <summary>
    /// 当前的模糊档位 —— 按裁切占比（<see cref="DetailHero.PictureCrop"/>）换算半径。电影和剧没有基础
    /// 半径，裁多少加多少；集页只在紧凑版式里画这张图，宽版式上裁切占比算出来照样有值，只是没有一层画它。
    /// <para>
    /// 2026-11-07 起只有这一条路：设置里的高斯模糊选项随「去掉高斯模糊和颜色遮罩」一起退役，压在图上的那层
    /// 亚克力自己会糊，不再另跑一遍 CPU 卷积去调模糊程度。裁切模糊留着 —— 它管的是图自己被窗口裁掉多少，
    /// 和那层材料无关（省电回退成实色时这张图还在）。两项浓度都拖到 0 时那层材料什么都不盖，图按原样清晰
    /// 显示 —— 与 2026-11-06 那句「0 档图原样清晰」是同一件事，只是现在的 0 档由两项染色浓度一起表达。
    /// </para>
    /// </summary>
    private int HeroBlurTarget => StoreMode || BackdropCoverage <= 0 ? 0 : BackdropBlur.CropRadius(
        DetailHero.PictureCrop(PageWidth, HeroHeightRatio, Viewport), CropBlurStart, 0, CropBlurExtra, CropBlurStep);

    /// <summary>
    /// 窗口形状变了（<c>DetailPage.OnBodySizeChanged</c> 量完宽高顺手喊一声）：按新的裁切占比算模糊档位，
    /// 换档就用缓存的那批像素重糊一遍。生代号让「谁后到谁算数」—— 重糊还在路上又换了一档，先回来那一张
    /// 作废。不做可等待：拖窗口不等一次几十毫秒的像素活，屏上短暂停在上一档是这条路的正常形态。
    /// </summary>
    public void UpdateHeroBlur()
    {
        if (!Attached || _heroPixels is null) return;

        var target = HeroBlurTarget;
        if (target == _heroBlurRadius) return;

        var generation = ++_heroBlurGeneration;
        _heroBlurRadius = target;
        _heroRendering = true;

        _blurCancel?.Cancel();
        _blurCancel?.Dispose();
        _blurCancel = new CancellationTokenSource();
        var token = CancellationTokenSource.CreateLinkedTokenSource(
            _art?.Token ?? CancellationToken.None, _blurCancel.Token).Token;
        _ = RenderBlurAsync(generation, _heroPixels, target, token);
    }

    private async Task<BitmapImage?> RenderHeroAsync(HeroPictureLoader.HeroPixels pixels, int radius,
        CancellationToken token, DetailHeroCache.Ticket? ticket, NavigationTimingRun? timing)
    {
        token.ThrowIfCancellationRequested();
        ticket?.Scope.ThrowIfNotAvailable();
        var cache = _heroCache;
        // 详情页不再走高斯那一路：压在图上的亚克力自己会糊，CPU 这边只按裁切占比做盒式模糊。
        if (cache is not null && ticket is not null && cache.TryGetPicture(ticket, pixels, radius, out var kept, false))
        {
            timing?.Mark("hero-picture-hit", 1);
            return kept;
        }
        var picture = await HeroPictureLoader.RenderAsync(pixels, radius, token, timing, false).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        ticket?.Scope.ThrowIfNotAvailable();
        if (picture is not null && cache is not null && ticket is not null)
            cache.RememberPicture(ticket, pixels, radius, picture, false);
        return picture;
    }

    private async Task RenderBlurAsync(int generation, HeroPictureLoader.HeroPixels pixels, int radius,
        CancellationToken token)
    {
        try
        {
            var picture = await RenderHeroAsync(pixels, radius, token, _heroCacheTicket, _heroTiming)
                .ConfigureAwait(true);

            if (Attached && generation == _heroBlurGeneration && picture is not null)
            {
                _heroRendering = false;
                HeroImage = picture;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"背景图按裁切重糊失败：{error.Message}");
        }
        finally
        {
            if (generation == _heroBlurGeneration && _heroRendering)
            {
                _heroRendering = false;
                _heroBlurRadius = -1;
            }
        }
    }

    /// <summary>
    /// 海报那一栏（<c>PosterStill</c>）这一次画多宽 —— 图到手时按它自己的形状收窄
    /// （<see cref="DetailHero.StillBox"/>，见 <see cref="StillHeight"/>）。
    /// <para>
    /// 尾部那一段的内边距也跟着它走（<see cref="TailInset"/> → <see cref="StackLeft"/>）：集页的宽版式上剧情
    /// 说明要和片名那一栏同一条左沿，而那条沿就是这一栏的宽加一格间距决定的 —— 图到得晚一点，那一段也就晚
    /// 一点对齐，两个数读的是同一个来源。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(StoreTextWidth))]
    [NotifyPropertyChangedFor(nameof(StoreHeroWidth))]
    public partial double StillWidth { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroContent))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroColumnHeight))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    [NotifyPropertyChangedFor(nameof(StoreArtHeight))]
    [NotifyPropertyChangedFor(nameof(StoreArtWidth))]
    [NotifyPropertyChangedFor(nameof(StoreArtWashHeight))]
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
    [NotifyPropertyChangedFor(nameof(HeroContent))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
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
    [NotifyPropertyChangedFor(nameof(BackdropShown))]
    [NotifyPropertyChangedFor(nameof(Showcase))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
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
    [NotifyPropertyChangedFor(nameof(ScrimVisibility))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    [NotifyPropertyChangedFor(nameof(SheetPadding))]
    [NotifyPropertyChangedFor(nameof(SheetSpacing))]
    [NotifyPropertyChangedFor(nameof(BodyPanelPadding))]
    [NotifyPropertyChangedFor(nameof(ShowShelfLines))]
    [NotifyPropertyChangedFor(nameof(HeroCardTopMargin))]
    [NotifyPropertyChangedFor(nameof(HeroCardBottomMargin))]
    [NotifyPropertyChangedFor(nameof(CornerMaxWidth))]
    [NotifyPropertyChangedFor(nameof(CornerMaxHeight))]
    public partial bool HeroArt { get; set; }

    /// <summary>
    /// 背景那一层这一次画不画 —— 只问一句：服务器上有这张图（<see cref="HeroArt"/>）。
    /// <para>
    /// 从前这里还有第二句「页面还宽到压得住它」（<c>DetailHero.BackdropFits</c>，窄过 720 整层收起来）。
    /// 「窗口收窄时背景图要等比例缩放」把那个分岔去掉了：图改画在跟宽走的盒子里（<see
    /// cref="DetailHero.PictureHeight"/>）之后，任何宽度都摆得下一张等比的画面，收起来那一档没了 —— 窄到
    /// <see cref="DetailHero.CompactFloor"/> 以下换的是整套紧凑版式，背景那张图照画，只是缩成一条。
    /// </para>
    /// <para>
    /// 所有按「有没有背景图」分档的版面问题照旧问它、不直接问 <see cref="HeroArt"/>：没有图的条目上头图退回
    /// 那一档底色版面，尾部不撑、纸面不整屏、标题栏墨色当没有图处理 —— 那些迁就都还欠着。
    /// </para>
    /// </summary>
    public bool BackdropShown => HeroArt;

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
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(PaperMinHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(Showcase))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    // 视口也会改 Squeeze（FitShare 拿「剧情说明会不会掉出画面」算它），而带高、头部留白和尾部留白都是
    // Squeeze 的派生值 —— 只喊 Squeeze 没有用，没人绑它。只改高度的那一次 resize（620／1120）宽度没变，
    // PageWidth 不喊，这几句是唯一会把新留白送到屏上的地方（2026-11-08 探针「头部带高没有按实际排版更新」
    // 读到的就是漏了这一句：带子停在上一档的 417，视图模型已经是 420）。
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    [NotifyPropertyChangedFor(nameof(SheetPadding))]
    [NotifyPropertyChangedFor(nameof(SheetSpacing))]
    [NotifyPropertyChangedFor(nameof(BodyPanelPadding))]
    [NotifyPropertyChangedFor(nameof(ShowShelfLines))]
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
    [NotifyPropertyChangedFor(nameof(HeroContent))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    [NotifyPropertyChangedFor(nameof(StoreArtWashHeight))]
    public partial double StackRoom { get; set; }

    /// <summary>
    /// 左侧封面（<c>PosterStill</c>）的下沿离带子上沿多远，由视图实测（<c>DetailPage.MeasureCoverBottom</c>）；
    /// 没有封面可画（没图、或者这一档不画）时是 0。它自己不上屏，是 <see cref="TailMargin"/> 那条
    /// 「剧情说明第一行不高于封面最下方」的上限（2026-11-02）。
    /// <para>
    /// 量出来而不是拿 <see cref="StillHeight"/> 加一道留白算：那一格在行里是垂直居中的（按钮撑满整行，里面那张
    /// 封面按自己的高居中），片名那一叠长过封面时封面的下沿会比「上留白 + 封面高」低几像素 —— 差的那一点正好是
    /// 用户要守的那条线。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TailMargin))]
    public partial double CoverBottom { get; set; }

    /// <summary>
    /// 尾部那一段（文件选项、操作那排键、剧情说明）的<em>内容</em>要高多少 —— 已经减掉它自己的内边距、块与块
    /// 之间的竖距和每块面板的上下内边距，由视图量给（<c>DetailPage.OnTailContentSizeChanged</c>）。
    /// 它自己不上屏，只喂 <see cref="Squeeze"/> 里那句「剧情说明快掉出画面了没有」—— <see cref="DetailHero.Fit"/>。
    /// <para>
    /// <see cref="DetailHero.Fit"/> 要拿「常态留白」和「最紧留白」两档的总高去解一个比例，两档用同一份
    /// 内容。视图直接累加各面板里的子元素 DesiredSize 与固定内部间距，不包含响应式父级留白；不能用已取整的
    /// 整段高度反扣未取整的 Padding，否则内容读数随留白变化，拖边框时会形成布局循环。
    /// </para>
    /// <para>
    /// <c>HeroTail</c> 有「补满第一屏」的下限（<see cref="TailMinHeight"/>），也不能用它的实际高测内容。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
    public partial double TailIntrinsic { get; set; }

    /// <summary>
    /// 带子里那一叠东西（剧照、片名、副标题、读数、那排键）和右上角那张艺术图里<em>最高</em>的那一个，
    /// 不算这一格自己的上下留白。带高（<see cref="HeroLayoutHeight"/>）和窄窗口那笔「还差多少」
    /// （<see cref="Squeeze"/>）都读它。
    /// <para>
    /// 艺术图和那一叠是**取大**而不是相加：它占的是右栏（<see cref="CornerVisibility"/>），谁高听谁的；
    /// <see cref="CornerHeight"/> 在这里按 <see cref="CornerShown"/> 分一次档 —— 那一角收着的档（紧凑版式、
    /// 没有图）不该把它的高算进带子。沉浸档 2026-11-08 起也摆这一角，于是这一句不再问「是不是卡面版式」。
    /// </para>
    /// </summary>
    public double HeroContent =>
        // 商店档按两栏里高的那一个加封面下方那一叠：三颗图标与播放键 2026-11-16 起搬进了片名那一栏，
        // 它们已经在 StackRoom 里量到；从前为「封面下常驻行」留的 52 因此在带子底下只剩一截空气，
        // 下方卡片被推低一截（用户 2026-11-16「下方的卡片往上移」）。带高回到内容本身。
        StoreMode ? Math.Max(StackRoom, StillHeight) + StoreDetailsRoom
            : Math.Max(Math.Max(StackRoom, StillHeight), CornerShown ? CornerHeight : 0);

    /// <summary>
    /// 带子里那一叠（剧照、片名、副标题、读数、那排键）连同上下留白实测要占多高。集页那一格的高就是它
    /// （<see cref="DetailHero.EpisodeHeight"/>）；电影、剧、季三页也用它 —— 留白按窗口宽在两档之间取
    /// （<see cref="Squeeze"/>），那一叠长过海报的时候带子跟着长（<see cref="DetailHero.WideHeight"/>）。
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
    /// 头上那一格的高。宽的一侧是老规矩：高由站在它里面那一叠东西加这一格自己的上下留白定，跟窗口无关
    /// （「图一页面怎么改的一大片空白，改回去」）—— 四个页面都量在运行时：电影、剧、季走
    /// <see cref="DetailHero.WideHeight"/>（常态 352，就是海报加两道边；窗口窄下来时那两道边按
    /// <see cref="Squeeze"/> 收，带子跟着矮、下方整体上移），集页走 <see cref="DetailHero.EpisodeHeight"/>
    /// （单集配的是一张 16:9 剧照，比 2:3 海报矮一大截，跟着用写死的档就是在那一叠头上留上百像素只有画面
    /// 的地方）。
    /// <para>
    /// 紧凑版式（<see cref="IsCompact"/>）分两档，判据是有没有画面可铺 —— 都在
    /// <see cref="DetailHero.CompactHeight"/> 里，连同「没有画面那一档按内容给」的理由。那一档不画封面
    /// （<see cref="DetailHero.ShowsStill"/>），<see cref="StillHeight"/> 随 <see cref="FitStill"/> 归零，
    /// <see cref="HeroRoom"/> 自然回落到文字那一叠。
    /// </para>
    /// </summary>
    public double HeroLayoutHeight => StoreMode ? HeroRoom : IsCompact
        ? DetailHero.CompactHeight(PageWidth, HeroHeightRatio, HeroRoom, HeroArt)
        : IsEpisodePage
            ? DetailHero.EpisodeHeight(HeroRoom)
            : DetailHero.WideHeight(HeroContent, HeroInset.Top, HeroInset.Bottom);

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
        SyncBackdrop();
    }

    // 三个宽度按页面测量顺序分别到达。后到的窗口宽会改变两侧留白，仍须把角图的宽高上限
    // 和喂给头部的高度一起重算；不能只依赖 PageWidth 或倍率变化时的那一次 FitCorner。
    partial void OnWindowWidthChanged(double value) => FitCorner();

    partial void OnFullWindowWidthChanged(double value) => FitCorner();

    partial void OnStillWidthChanged(double value) => FitCorner();

    /// <summary>
    /// 页宽跨过紧凑断点之后重问一句「这一页要不要铺背景图」，答案翻了才写 ——
    /// <see cref="SpreadsBackdrop"/> 从 2026-10-13 起读 <see cref="IsCompact"/>，而 <see cref="HeroArt"/> 自己
    /// 那四个赋值点（<see cref="Attach"/>／<see cref="Preview"/>／<see cref="Apply"/>）都是「换条目」的时机，
    /// 没有人会因为窗口变窄再问一遍。写下去之后生成的 setter 把背景层、底色层、罩子、带高、画面盒高和尾部
    /// 下限一起通知出去，视图那一头 <c>DetailPage</c> 也挂了 <see cref="BackdropShown"/>，跟着重画罩子。
    /// <para>
    /// 只在真翻了的时候写：这个 setter 在拖窗口的每一像素上都会被喊到，而它一写就是半个页面的重排。
    /// </para>
    /// </summary>
    private void SyncBackdrop()
    {
        if (_detail is not { } item) return;

        var wanted = SpreadsBackdrop(item);
        if (wanted != HeroArt) HeroArt = wanted;
    }

    /// <summary>
    /// 封面和角图按现在的像素尺寸各排一遍 —— 封面装进自己那一格的上限盒（<see cref="FitStill"/>，集页那一格在
    /// 紧凑版式里按页宽收），角图按题栏保底让位（<see cref="DetailHero.CornerBoxWidth"/>）。两个时机喊：图到手
    /// （<see cref="ShowStill"/>／<see cref="ShowCorner"/> 先把像素尺寸记下来），和这一页讲的东西换了一种
    /// （<see cref="CoverShown"/> 可能跟着翻，<c>Preview</c> 与 <c>Apply</c> 各一次）。先封面后角图：角图让
    /// 多少位（<see cref="CornerMaxWidth"/>）要看封面这一次多宽。
    /// <para>
    /// 窗口宽变了也喊这一支（<see cref="OnPageWidthChanged"/>）：集页那一格在紧凑版式里跟着页宽收，其余两个数
    /// 不变，重排一遍只是把同样的值再算一次。
    /// </para>
    /// </summary>
    private void RefitArtwork()
    {
        FitStill();
        FitCorner();
    }

    /// <summary>
    /// 封面按图片原始比例装入上限盒：其余页面是统一的 260×375（<see cref="PosterStillWidth"/>），商店档是
    /// 右栏「徽标上沿到主播放键下沿」那一段实测高、宽不超过 260（<see cref="DetailHero.StoreStillBox"/>）。
    /// 尺寸不随窗口宽走：简洁模式始终显示封面，其他模式只在宽版式显示。
    /// （<see cref="CoverShown"/> —— 紧凑版式下四种页面都不画，2026-10-13「窄窗口下不要封面」），而宽版式的组件
    /// 本来就不跟着窗口缩（「固定集页面封面的大小，拉窄窗口时不要缩小」，同一天的第一句）。不画的档先把宽高归零，
    /// 避免隐藏封面仍占据头部高度。
    /// <para>
    /// 集页封面不再用文字栏高度封顶，否则宽窗下仍会随文字行数变动。
    /// 按键已经放在文字栏内部，不再等待整行的底边；<see cref="HeroRoom"/> 按封面、文字和角图的实际高度
    /// 取大，让下方内容随之让位。
    /// </para>
    /// </summary>
    private void FitStill()
    {
        // 这一档不画封面（<see cref="CoverShown"/>，规则在 DetailHero.ShowsStill）：那一格整个收掉，宽高一并
        // 归零 —— 带高（HeroRoom 读 StillHeight）和片名那一栏的左沿（StackLeft 读 StillWidth）跟着回落到
        // 没有海报的那一档。摆一个看不见的宽高，带子就多垫一段「空海报」的高度。
        if (!CoverShown)
        {
            StillWidth = 0;
            StillHeight = 0;
            return;
        }

        if (StoreMode)
        {
            // 2026-11-17 用户令「封面放大一点，上方和徽标上方平行，下方和播放按钮下方平行」：
            // 高取右栏那一段实测（StoreCoverRoom），宽按图自己的比例、收在 260 以内。
            (StillWidth, StillHeight) = DetailHero.StoreStillBox(
                _stillPixels?.Width ?? 0, _stillPixels?.Height ?? 0, StoreCoverRoom);
            return;
        }

        if (_stillPixels is { } pixels
            && DetailHero.StillBox(pixels.Width, pixels.Height, PosterStillWidth, PosterStillHeight) is { } fit)
        {
            (StillWidth, StillHeight) = fit;
        }
        else
        {
            StillWidth = PosterStillWidth;
            StillHeight = PosterStillHeight;
        }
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
    public VerticalAlignment HeroContentAlignment =>
        StoreMode || HeroCard || Showcase ? VerticalAlignment.Top : VerticalAlignment.Bottom;

    /// <summary>
    /// 沉浸宽版式里片名为首的那一栏要撑到多高 —— 和左边封面同高（2026-11-14 用户令「右侧的徽标要和封面图一样高，
    /// 没有徽标的时候片名要和封面一样高」）。
    /// <para>
    /// 只在这一档给数：沉浸（<see cref="Showcase"/>）一定是有图、宽版式，封面按 <see cref="DetailHero.ShowsStill"/>
    /// 摆着，<see cref="StillHeight"/> 就是它画出来的高。其余版式给 0（不撑），纸面档与紧凑档的版面一个像素不动。
    /// </para>
    /// <para>
    /// 撑高的是那一栏自己（<c>HeroStack.MinHeight</c>），不是把测出来的高再喂回带高 —— <see cref="StillHeight"/>
    /// 与内容都跟带高无关，所以不会出现「量到的高等于带高」那种自己咬自己的数（同 <c>StackRoom</c> 上那段）。
    /// </para>
    /// </summary>
    public double HeroColumnHeight => Showcase ? StillHeight : 0;

    /// <summary>沉浸单集沿用剧页封面顶对齐；简洁单集保留居中卡面。</summary>
    public VerticalAlignment CoverAlignment => !StoreMode && IsEpisodePage && !Showcase ? VerticalAlignment.Center : VerticalAlignment.Top;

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
    public double PictureHeight => Showcase && Viewport > 0
        ? Math.Round(Viewport + Math.Max(0, HeaderLift))
        : DetailHero.PictureHeight(PageWidth, HeroHeightRatio, Viewport, HeroHeight);

    /// <summary>
    /// 商店模式在窄窗也保留封面（2026-11-14）；沉浸模式按 Core 的
    /// <see cref="DetailHero.ShowsStill"/> 判断，紧凑版式收起。
    /// 图解出来没有不算在这里 —— 那是 <see cref="StillVisibility"/> 自己的另一半。
    /// </summary>
    private bool CoverShown => StoreMode || DetailHero.ShowsStill(IsCompact);

    /// <summary>
    /// 带子左边那张海报（集页上是剧照）显不显 —— 两句话合起来：「这一格现在有东西可画吗」，和「这一档版面要不要它」
    /// （<see cref="CoverShown"/>）。
    /// <para>
    /// 第一句从 2026-11-13 起有两条路：图已经解出来（<see cref="StillImage"/>），或者还在一趟请求上
    /// （<see cref="StillPending"/>）。后者是为了让那一格先以空框站住 —— 空框底下一道光（<c>Shimmer</c>），
    /// 图到了换成画面。从前只认前一条，片名那一栏在图没到时顶在板的内沿、图一到整页右移一格。
    /// 请求空手回来（这条目没有封面，或者这一张没取到）时两条都落了空，框照旧收起，版面回到没有封面的那一档。
    /// </para>
    /// <para>
    /// 第二句的规矩翻过好几回（2026-09-12 一天四句，来龙去脉记在 <see cref="DetailHero.ShowsStill"/> 那边），
    /// 2026-11-14 商店模式改为窄窗也保留；沉浸模式继续使用 2026-10-13 的紧凑版式规则。
    /// <see cref="CoverShown"/> 统一组合这两个模式的判据。
    /// </para>
    /// <para>
    /// 不画的那一档 <see cref="FitStill"/> 把那一格的宽高一并归零：带高（<see cref="HeroRoom"/> 读
    /// <see cref="StillHeight"/>）和片名那一栏的左沿（<see cref="StackLeft"/> 读 <see cref="StillWidth"/>）
    /// 跟着回落到没有海报的那一档。
    /// </para>
    /// </summary>
    public Visibility StillVisibility => Show(CoverShown && (StillImage is not null || StillPending));

    /// <summary>
    /// 窗口窄到什么程度 —— 0 是常态，1 是最紧，曲线在 <see cref="DetailHero.Narrow"/>。
    /// <see cref="Squeeze"/> 拿它当底，再叠上「剧情说明快掉出画面」那一条；它自己也单独可读，好让自检分清
    /// 「窗口窄」和「装不下」两件事。
    /// </summary>
    public double Narrow => Crowdable ? DetailHero.Narrow(PageWidth) : 0;

    /// <summary>
    /// 这一页这一次把竖留白收多紧 —— 0 是常态，1 是最紧。两条来路取大：
    /// <list type="number">
    /// <item><see cref="Narrow"/>：窗口越窄越紧凑（1440 起收，窄到紧凑断点 1024 收到最紧）。</item>
    /// <item><see cref="DetailHero.Fit"/>：尾部最后那一块（剧情说明）快掉出背景图时，整页的竖留白一起再往上
    /// 收 —— 头部两道、尾部上沿、块间距、面板内边距，四组按同一个比例收；收完还不够就让它探出画面
    /// （用户 2026-11-02 的话：「无法再收缩时允许剧情说明超出背景图范围」）。</item>
    /// </list>
    /// 只对电影、剧、季三页的宽版式成立：集页整段合成在一块板上，紧凑版式有自己的那套数。
    /// <para>
    /// 四组用的是同一个比例，屏上才是「整体往上收」而不是某一道先塌。解这个比例的原料是<em>内容</em>高
    /// （<see cref="TailIntrinsic"/> 已经把当前的留白减掉）和两档留白的账 —— 跟这一次收到哪儿无关，所以不会
    /// 出现「收 → 尾变矮 → 算出不用收 → 放」那种来回抖。结果量化到 0.01：尾高是量出来的，会带零点几像素的
    /// 噪声；1% 一档换算成带高不到半个像素。
    /// </para>
    /// </summary>
    public double Squeeze => Crowdable
        ? Math.Round(Math.Max(Narrow, FitShare), 2)
        : 0;

    /// <summary>
    /// 这一页走不走宽窗可收缩留白 —— 沉浸单集与电影、剧、季共用；简洁卡面留白另有一档。
    /// 紧凑版式那一套在 <see cref="DetailHero.CompactHeight"/> 里。
    /// <para>
    /// 沉浸档不在这里单独排除：那一档尾部的 8／8 优先（见 <see cref="TailSpacing"/> 与
    /// <see cref="TailPanelPadding"/>），头部这两道留白仍按宽度收 —— 短窗口上本来就更该紧凑。代价是
    /// <see cref="FitShare"/> 在那一档拿纸面坐标算出来的比例可能偏大，最多把头部收到最紧；那一档画面铺满
    /// 整页，收一点头部不会让任何东西掉出画面。
    /// </para>
    /// </summary>
    private bool Crowdable => !IsCompact && !HeroCard
        && ItemType is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode;

    /// <summary>
    /// 尾部这一段里有几块（文件选项、紧凑块、剧情说明）真的画着 —— <see cref="StackPanel.Spacing"/> 只算在
    /// 可见的孩子之间，面板内边距也只有画出来的那几块才占地方。
    /// </summary>
    private int TailPanels =>
        (PickersVisibility == Visibility.Visible ? 1 : 0)
        + (CompactVisibility == Visibility.Visible ? 1 : 0)
        + (OverviewVisibility == Visibility.Visible ? 1 : 0);

    /// <summary>
    /// 尾部这一段的竖留在某一档收口下共占多少 —— 上沿 <see cref="DetailHero.Between"/> 出来的那一道、底下固定
    /// 的 4、可见块之间的竖距、每块面板的上下内边距。只算竖的：左右那两道不参与窄窗那笔账。
    /// </summary>
    private double TailVertical(double squeeze)
    {
        var panels = TailPanels;
        var top = DetailHero.Between(DetailHero.TailTopRoom, DetailHero.TailTopTight, squeeze);
        var gap = DetailHero.Between(DetailHero.TailGapRoom, DetailHero.TailGapTight, squeeze);
        var pad = DetailHero.Between(DetailHero.TailPadRoom, DetailHero.TailPadTight, squeeze);

        return top + 4 + (Math.Max(panels, 1) - 1) * gap + (panels * 2 * pad);
    }

    /// <summary>背景图下沿在滚动内容里的纵坐标 —— 和 <see cref="TailMinHeight"/> 同一个折算。</summary>
    private double PictureBottom =>
        DetailHero.PictureHeight(PageWidth, HeroHeightRatio, Viewport, 0) - HeaderLift;

    /// <summary>
    /// 「光靠窗口窄还不够、整页得再往上收多少」—— <see cref="DetailHero.Fit"/> 的回答，0..1。
    /// <para>
    /// 两档总高都用 <see cref="TailIntrinsic"/>（已经减掉当前留白的内容高），所以这个数与当前收到哪儿无关；
    /// <see cref="DetailHero.PictureHeight"/> 的带高那一档传 0，量的是<em>图自己</em>能铺多高 —— 带子高的时候
    /// 它会被垫到视口，拿它当「有没有画面」用就成了自己答自己。
    /// </para>
    /// <para>
    /// 尾高还没量到（0）时不收：那一拍按宽度那条曲线布，量到了再补。背后没有那张图时也不收 —— 没有可躲的
    /// 画面，拿一个并不存在的下沿去挤正文只会白收一档（宽度那条曲线照旧）。
    /// </para>
    /// </summary>
    private double FitShare
    {
        get
        {
            if (!Crowdable || !BackdropShown || TailIntrinsic <= 0 || Viewport <= 0) return 0;

            var intrinsic = TailIntrinsic;
            var roomy = HeroContent + DetailHero.HeroTopRoom + DetailHero.HeroBottomRoom
                + intrinsic + TailVertical(0);
            var tight = HeroContent + DetailHero.HeroTopTight + DetailHero.HeroBottomTight
                + intrinsic + TailVertical(1);

            return DetailHero.Fit(roomy, tight, PictureBottom);
        }
    }

    /// <summary>
    /// 带子里那一叠字和键四周的留白。集页把底下那道收到 16 —— 「为什么中间要留空，导致下方的剧情说明
    /// 看不到？」：底下紧跟着音轨那一行和那一带集，多留就是纯粹的空气。
    /// <para>
    /// 其余页面那道底下的留白是同一笔旧账：它本来是给「这一格铺到窗口下沿」写的（贴着窗口边读着像被截了
    /// 一截）。背景改成等比画面之后带子底下紧跟着尾部那几块，「组件不够紧凑」（2026-09-12）说的就是这一截 ——
    /// 收到 24，和页边那 60、顶上那 28 一个量级。
    /// </para>
    /// <para>
    /// 默认宽详情封面与剧情左沿统一42；顶部30接面包屑模板留白（约12），封面上距与左距一致。
    /// 左沿取剧情说明的实际文字左沿；右侧补回同样的距离，保持封面、片名与按钮区域原有宽度。
    /// </para>
    /// <para>
    /// 紧凑版式整档换成窄边：左右 20 是参考图上那种贴边一列的留法，60 的「压在剧照上的内容多让一点」是
    /// 宽页面的讲究 —— 单列的窄页面上它就是把字挤到中间去的空气。
    /// </para>
    /// <para>
    /// 集页那块板上（<see cref="HeroCard"/>）左右收到 58：板的外沿在 38，38 + 20 就是板上内容的左边 ——
    /// 和底下 <see cref="TailInset"/> 那条 <see cref="StackLeft"/> 同一竖线，海报、片名、播放键和音轨那一行
    /// 因此全落在板的同一条边上。60 那一档的讲究是「压在剧照上的内容多让一点」，而板上没有剧照要躲。
    /// </para>
    /// <para>
    /// 集页宽版式连底下那道 16 也收成 0（2026-11-02「自动剪裁下方多余的空白区域」）：剧情说明提上去之后
    /// （见 <see cref="TailMargin"/>），带子底下那一道留白已经没有任何东西可隔 —— 它只剩下封面下沿到板底之间
    /// 的一截空气。板底要的那「少量边距」由 <see cref="CardTailGapHeight"/> 那 16 和说明自己的 8 出，所以这里
    /// 归零不会让字贴到板沿上。其余页面照旧 16／24。
    /// </para>
    /// <para>
    /// 沉浸档底下也收成 0（2026-11-14 用户令「剧情说明要接在剩余 22 分钟下方，留点空位」）：那一档这一栏撑满
    /// 封面（<see cref="HeroColumnHeight"/>），「剩余 x 分钟」就贴在封面下沿上；带子底下再留 24 只是把剧情说明
    /// 往下推。说明的第一行由此落在下沿底下 <see cref="TailInset"/> 那点缝加它自己的内边距上。
    /// </para>
    /// <para>
    /// 商店档（<see cref="StoreMode"/>）分两段：窄档顶部是整幅剧照加亚克力，上留白取
    /// <see cref="DetailHero.StoreHeroInsetTop"/> —— 那一档正好等于左右留白，封面、片名与左沿、上沿
    /// 同距（2026-11-17 用户令「左边跟上面的间距要一致」）；宽版式仍是 <see cref="DetailHero.StoreHeroTop"/>
    /// 那一道空位。
    /// </para>
    /// </summary>
    public Thickness HeroInset
    {
        get
        {
            var gutter = ContentGutterWidth;
            if (StoreMode)
            {
                var inset = DetailHero.StorePageInset(PageWidth) + gutter;
                return new(inset, DetailHero.StoreHeroInsetTop(PageWidth), inset, 0);
            }
            if (IsCompact) return new(20 + gutter, 20, 20 + gutter, 16);
            if (HeroCard) return new(58 + gutter, 28, 58 + gutter, 0);
            if (IsEpisodePage && !Showcase) return new(60 + gutter, 28, 60 + gutter, 16);
            return new(
                TailInset.Left + OverviewPanelPadding.Left,
                DetailHero.Between(DetailHero.HeroTopRoom, DetailHero.HeroTopTight, Squeeze),
                88 + gutter,
                Showcase ? 0 : DetailHero.Between(DetailHero.HeroBottomRoom, DetailHero.HeroBottomTight, Squeeze));
        }
    }

    /// <summary>
    /// 带子底下那一段的内边距。同 <see cref="HeroInset"/>：集页把上面那道收到 12，那一叠键和「音频」
    /// 之间因此只隔一小截，和那一段里几块之间的间距同一个量级；其余页面 14，窗口窄下来时按
    /// <see cref="Squeeze"/> 收到 10。底下 4 —— 和正文纸面之间本来就没有可看的缝，纸面自己那 20 会接着垫。
    /// <para>
    /// 左右 18 是 2026-11-08 那笔「右边空位的太多了，左边加宽一点点，然后两边对齐」之后的位置：正文纸面
    /// （<c>BodySheet</c>）的滚动条车道从「只让右边 20」改成左右各 10（<c>DetailPage</c> 里那一句），
    /// 板内边距 24 加在这里，字落在 42 的竖线上，和底下纸面（10 + 8 + 24）正好同一条。
    /// </para>
    /// <para>
    /// 紧凑版式左右只给 2：这一段里每块板（<c>EgBodyPanelStyle</c>）自带 24 的内边距，2 + 24 正好是头图上
    /// 那一叠的 20（见 <see cref="HeroInset"/>）—— 片名、文件选项和播放键落在同一条竖线上，单列版式靠的
    /// 就是这条线站直。
    /// </para>
    /// <para>
    /// 集页那块板上（<see cref="HeroCard"/>）左右跟着板沿走（<see cref="StackLeft"/>，58 的板内沿加 20），
    /// 底下给到 0 —— 那一块最后只剩剧情说明，而说明被提上去之后（见 <see cref="TailMargin"/>），板底到字之间
    /// 只剩说明自己的 8 加尾部最后那一格的 16（<see cref="OverviewPanelPadding"/>／<see
    /// cref="CardTailGapHeight"/>）：用户 2026-11-02 要的「剪裁下方空位、留点空位」。
    /// </para>
    /// <para>
    /// 集页的宽版式再往右挪一栏（<see cref="StackLeft"/>）：那一页这一段里只剩剧情说明（音频字幕搬进片名
    /// 那一栏了，见 <see cref="ColumnPickersVisibility"/>），它得和片名、那一排键站在同一条左沿上 ——
    /// 截图里那几行就是这么对齐的（「按键布局参考上方截图」，2026-09-12）。
    /// </para>
    /// </summary>
    public Thickness TailInset
    {
        get
        {
            var gutter = ContentGutterWidth;
            if (StoreMode)
            {
                var inset = DetailHero.StorePageInset(PageWidth) - 24 + gutter;
                return new(inset, 2, inset, 0);
            }
            if (IsCompact) return new(2 + gutter, 12, 2 + gutter, 8);
            if (HeroCard) return new(StackLeft, 12, PlainDetail ? 58 + gutter : StackLeft, 0);
            return new(
                18 + gutter,
                IsEpisodePage && !Showcase
                    ? 12
                    : DetailHero.Between(DetailHero.TailTopRoom, DetailHero.TailTopTight, Squeeze),
                22 + gutter,
                4);
        }
    }

    /// <summary>
    /// 集页宽版式：剧情说明那一块的顶要落在「剩余 x 分钟」底下 —— 尾部那一段（<c>TailContent</c>）的负上边距；
    /// 别的页面、紧凑版式、没量到那一叠、没有剧情说明时都是 0。
    /// <para>
    /// 集页的带高按封面和片名那一叠取大（<see cref="HeroHeight"/>）；封面高过那一叠时，带子底下多出来的那一截全落在
    /// 片名那一栏以外的左侧空气里，而剧情说明原本接在带子下沿之后 —— 它离「剩余 x 分钟」隔着一整截空气
    /// （2026-11-02 用户圈出来的那块红框）。提的量见 <see cref="DetailHero.TailPull"/>：有封面时说明的第一行跟随
    /// <see cref="CoverBottom"/> 那条线（2026-11-02 同日「不要固定间距，以封面下沿为准」），封面下沿离那一行比
    /// <see cref="DetailHero.OverviewMinGap"/> 还近、或者没有封面时才退回那一行底下的最小间距。2026-11-05 两种定位都再多留 8。提上来的量同时从尾部
    /// 自己的高里扣掉，所以板底（<c>HeroTail</c> 的下沿）跟着内容收 ——「自动剪裁下方空位」。字底下那「一点空位」
    /// 是说明自己的 <see cref="OverviewPanelPadding"/> 那 8 加尾部最后那一格 <see cref="CardTailGapHeight"/> 的 16：
    /// 单靠说明那 8 撑不出板底那两个 16 的圆角，尾巴收成直角就不像这块板了。
    /// </para>
    /// <para>
    /// 封面的下沿由页面实测（<see cref="CoverBottom"/>）：那一格在行里垂直居中，不能用「上留白加封面高」算 ——
    /// 片名那一叠比封面高时封面会往下让半个差值，算出来的线会比屏上的高一截。
    /// </para>
    /// <para>
    /// 负边距把这一块画到带子下沿以上：那一段背后是集页那块大板的上半截（<c>HeroCardTop</c>，和尾部那张底同一个
    /// 画刷），接缝看不出来；封面在左、说明在片名那一栏的竖线上，两者不重叠。
    /// </para>
    /// </summary>
    public Thickness TailMargin
    {
        get
        {
            if (StoreMode || !HeroCard || OverviewVisibility != Visibility.Visible) return default;

            var pull = DetailHero.TailPull(
                HeroHeight, HeroInset.Top, StackRoom, TailInset.Top, OverviewPanelPadding.Top,
                DetailHero.OverviewMinGap, CoverBottom);

            return pull > 0 ? new Thickness(0, -pull, 0, 0) : default;
        }
    }

    /// <summary>
    /// 尾部最下面那一格的高（<c>CardTailGap</c>）—— 只在集页那块宽版式的板上出现，别的页面是 0，不占一像素。
    /// <para>
    /// 它不是又一段留白，是给板底那两个圆角撑出来的一截板面：<see cref="TailMargin"/> 把尾部整段往上提，提得多时
    /// 尾部自己的高所剩无几，<c>HeroCardBottom</c> 跟着矮，屏上就是一块下沿直角的板。留 16（= 那一份圆角半径），
    /// 圆角照旧画得出来，而字到板底仍然是 <see cref="OverviewPanelPadding"/> 那 8 加这一格的 16。
    /// </para>
    /// </summary>
    public double CardTailGapHeight => !StoreMode && HeroCard ? DetailHero.CardTailGap : 0d;

    /// <summary>
    /// 尾部那几块（文件选项、播放那排键和进度、剧情说明）之间的竖距（<c>TailContent.Spacing</c>）——
    /// 紧凑版式收一档，电影、剧、季三页的宽版式跟着窗口窄下去再收一档。
    /// <para>
    /// 2026-10-13「窄窗口下这些组件上下之间弄紧凑一点，改动包括电影、电视剧、季、集页面」：单列版式里这一段
    /// 是一条从画面下沿一路排到纸面的窄带，12 落在宽版式那 60 的页边和 24 的板内边距之间看不出来，落在紧凑
    /// 版式这 20 的页边和 8 的板内边距之间就是一段接一段的空。四页共用这一支。
    /// </para>
    /// <para>
    /// 2026-10-31「不够紧凑」：沉浸档（启用时的电影/剧/季宽窗）也走 8 —— 那一档纸面和面板都让开了，宽版式那
    /// 24 的内边距不再衬出「板里的板」，留着只是把下方组件往下推。
    /// </para>
    /// <para>
    /// 2026-11-02：电影、剧、季的宽版式再走一档 <see cref="Squeeze"/>（12 收到 6）。收的是「窗口越窄布局
    /// 越紧凑」，最紧那档比沉浸档的 8 还小 —— 那一档有纸面接着，块与块之间不需要那 2 像素的余量。
    /// </para>
    /// </summary>
    public double TailSpacing => IsCompact || Showcase
        ? 8
        : DetailHero.Between(DetailHero.TailGapRoom, DetailHero.TailGapTight, Squeeze);

    /// <summary>
    /// 尾部那三块面板自己的上下内边距 —— <c>EgBodyPanelStyle</c> 那 24 在这里换成 <see cref="IsCompact"/> 的那一档
    /// （标记里三块各绑一次，样式表里的 24 留给别的页面的面板）。
    /// <para>
    /// 那三块外圈和底色都不画（「移除音频和剧情说明那两个栏的框」），内边距因此是它们唯一的可见效果：宽版式上
    /// 24 把一块的字和上下两块隔开，是「板里的板」那一套；紧凑版式里三块一条线叠着，24 上下相加就是一段 48 的
    /// 空，加上 <see cref="TailSpacing"/>，一屏里白白吃掉一百多像素。
    /// </para>
    /// <para>
    /// 左右仍是 24 不动：<see cref="TailInset"/> 那 2 是照着「2 + 24 落在头图那一叠的 20 上」定的
    /// （见那一支的注释），把横向那一份一起收掉，片名、文件选项和播放键那条竖线就散了。
    /// </para>
    /// <para>
    /// 沉浸档同紧凑档：那一档没有纸面，24 的上下留白在模糊背景上就是一块空。
    /// </para>
    /// <para>
    /// 2026-11-02：电影、剧、季的宽版式在窗口窄下来时按 <see cref="Squeeze"/> 从 24 收到 8（就是紧凑档那一档，
    /// 不是新编的数）—— 这三块横着没有底也没有框，上下那 24 是块与块之间唯一的一道缝，收它正是「越窄越紧凑」
    /// 里最值钱的一笔。
    /// </para>
    /// </summary>
    public Thickness TailPanelPadding => IsCompact || Showcase
        ? new(24, 8, 24, 8)
        : new(
            24,
            DetailHero.Between(DetailHero.TailPadRoom, DetailHero.TailPadTight, Squeeze),
            24,
            DetailHero.Between(DetailHero.TailPadRoom, DetailHero.TailPadTight, Squeeze));

    /// <summary>
    /// 剧情说明那一块自己的上下内边距 —— 集页宽版式底下收成 8。
    /// <para>
    /// 说明被提上去之后（<see cref="TailMargin"/>），板底由尾部最后那 16 的收尾格（<c>CardTailGap</c>，专门给
    /// 圆角留的高度）画圆角；8 + 16 = 24 就是「剪裁下方空位（留点空位）」那一句里的「一点空位」。其余页面
    /// 用 <see cref="TailPanelPadding"/> 那一份，一个数都不动。
    /// </para>
    /// <para>
    /// 简洁模式在封面下方，左右归零以便与封面、文件选项对齐；采用两行摘要的内容高度。
    /// </para>
    /// </summary>
    public Thickness OverviewPanelPadding => StoreMode ? new(0, 2, 0, 0) : HeroCard ? new(24, 24 + DetailHero.OverviewExtraGap, 24, 8) : TailPanelPadding;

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
        + (StoreMode ? StoreCardCapGutter : 0);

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
    private double BaseCardEdge => StoreMode
        ? DetailHero.StorePageInset(PageWidth)
        : IsCompact || HeroCard ? 38 : 18;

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
            var gutter = ContentGutterWidth;
            if (StoreMode)
            {
                var inset = DetailHero.StorePageInset(PageWidth) - 10 + gutter;
                return new(inset, 14, inset, 28);
            }
            if (IsCompact) return new(28 + gutter, 18, 28 + gutter, 18);
            if (HeroCard) return new(28 + gutter, 28, 28 + gutter, 28);
            if (Showcase) return new(8 + gutter, DetailHero.ShowcaseSheetTop, 8 + gutter, DetailHero.ShowcaseSheetBottom);
            return new(8 + gutter, 28, 8 + gutter, 28);
        }
    }

    /// <summary>
    /// 纸面上那几块（单集、媒体信息、剧季、相似、演职人员）之间的竖距（<c>BodySheet.Spacing</c>）——
    /// 紧凑版式收一档，同 <see cref="TailSpacing"/>；沉浸档再紧一档（8），理由同 <see cref="TailSpacing"/>。
    /// </summary>
    public double SheetSpacing => StoreMode ? 10 : Showcase ? DetailHero.ShowcaseSheetSpacing : IsCompact ? 14 : 20;

    /// <summary>
    /// 正文货架的原模式留白由 DetailSectionCard 写入；商店模式统一采用卡内标题与内容留白。
    /// <para>
    /// 那几块在沉浸档里没有底也没有框（<c>DetailPage.Showcase.cs</c> 把它们的画刷淡到 0），24 的上下留白于是
    /// 只剩「把两块货架隔开」一个作用，而隔着模糊背景读起来就是一截空。左右不动，货架标题和卡片的左沿不变。
    /// </para>
    /// </summary>
    public Thickness BodyPanelPadding => StoreMode ? new(24, 12, 24, 12) : Showcase
        ? new(24, DetailHero.ShowcasePanelPadding, 24, DetailHero.ShowcasePanelPadding)
        : new(24);

    /// <summary>
    /// 片名那一栏里那两栏之间的一格间距（<c>HeroContent.ColumnSpacing</c>，标记里绑的是这一个数）。
    /// <see cref="StackLeft"/> 要它，所以它不能只写在标记里。
    /// </summary>
    public double ColumnSpacing => 22;

    /// <summary>
    /// 片名那一栏（<c>HeroStack</c>）的左沿离本页左边有多远 —— <see cref="HeroInset"/> 那一道，加上海报那一栏
    /// 自己的宽（<see cref="StillWidth"/>）和两栏之间那一格（<see cref="ColumnSpacing"/>）。
    /// <para>
    /// 海报没画出来的时候不加：那一栏是 Auto、收起来就是 0 宽（<see cref="StillVisibility"/>），片名那一栏
    /// 直接站到板的内沿上 —— 这里照着同一句话算，屏上那一条沿才不会差一格。
    /// </para>
    /// <para>
    /// 尾部那一段（<see cref="TailInset"/>）按它对齐；那排键 2026-09-13 起就站在片名那一栏的叠里，跟着
    /// 同一条左沿，不用再另算 —— 截图里片名、音频字幕、那排键和剧情说明是同一条左沿。
    /// </para>
    /// </summary>
    private double StackLeft => HeroInset.Left
        + (StillVisibility == Visibility.Visible ? StillWidth + ColumnSpacing : 0);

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
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(Squeeze))]
    [NotifyPropertyChangedFor(nameof(HeroInset))]
    [NotifyPropertyChangedFor(nameof(HeroRoom))]
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailInset))]
    [NotifyPropertyChangedFor(nameof(TailSpacing))]
    [NotifyPropertyChangedFor(nameof(TailPanelPadding))]
    [NotifyPropertyChangedFor(nameof(OverviewPanelPadding))]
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
    public double TailMinHeight => StoreMode
        ? StoreBackdropVisibility == Visibility.Visible
            ? DetailHero.StoreTailHeight(StoreBackdropHeight, HeroHeight, DetailHero.StorePreviewGap)
            : 0
        : DetailHero.TailHeight(
            Viewport, HeroHeight, BackdropShown, PaperLine, PictureHeight - HeaderLift, Showcase);

    /// <summary>
    /// 正文那张纸自己的下限 —— 见 <see cref="DetailHero.PaperHeight"/>：滚到底的那一屏只能有纸。
    /// <para>
    /// 只跟着 <see cref="Viewport"/> 和 <see cref="HeroArt"/> 走，所以不进 <see cref="AnnounceShape"/>：那两个
    /// 都是 observable 的，值真变了就会自己喊一声。<see cref="TailMinHeight"/> 不同 —— 它还看带高，而带高跟着
    /// 页面的种类走。
    /// </para>
    /// </summary>
    public double PaperMinHeight => DetailHero.PaperHeight(Viewport, BackdropShown, Showcase);

    /// <summary>
    /// The file 播放 would start: the item itself for a film, the next unwatched episode for a show.
    /// Null for a series or season whose episodes have not arrived, which is what collapses the button.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText))]
    [NotifyPropertyChangedFor(nameof(ResumePlay))]
    [NotifyPropertyChangedFor(nameof(NotResumePlay))]
    [NotifyPropertyChangedFor(nameof(PlayVisibility))]
    [NotifyPropertyChangedFor(nameof(RestartVisibility))]
    [NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    [NotifyPropertyChangedFor(nameof(ResumeRemain))]
    [NotifyPropertyChangedFor(nameof(ResumeVisibility))]
    [NotifyPropertyChangedFor(nameof(RemainingTimeVisibility))]
    [NotifyPropertyChangedFor(nameof(InfoVisibility))]
    [NotifyPropertyChangedFor(nameof(PickersVisibility))]
    [NotifyPropertyChangedFor(nameof(ColumnPickersVisibility))]
    [NotifyPropertyChangedFor(nameof(WideProgressVisibility))]
    // 有断点没断点翻了宽版式进度那一行（WideProgressShown），其余三页的带高跟着给它留房 ——
    // 带高一变，站在带高上的这一串都得重喊一遍（同 PageWidth 的名单）。
    [NotifyPropertyChangedFor(nameof(HeroLayoutHeight))]
    [NotifyPropertyChangedFor(nameof(HeroHeight))]
    [NotifyPropertyChangedFor(nameof(StoreAmbientHeight))]
    [NotifyPropertyChangedFor(nameof(PictureHeight))]
    [NotifyPropertyChangedFor(nameof(ScrimHeight))]
    [NotifyPropertyChangedFor(nameof(BodyMinHeight))]
    [NotifyPropertyChangedFor(nameof(TailMinHeight))]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand))]
    public partial EmbyItem? PlayTarget { get; set; }
}
