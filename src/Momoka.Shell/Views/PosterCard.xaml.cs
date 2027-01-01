using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 自检：what one card's hover buttons are and where they sit, with the pointer's part of it faked.
/// <paramref name="OffsetX"/> and <paramref name="OffsetY"/> are the play button's centre measured from
/// the artwork's centre, so 「in the middle of the cover」 is 0,0 and nothing else;
/// <paramref name="InsetRight"/> and <paramref name="InsetBottom"/> are the three icons' bottom-right
/// corner measured from the artwork's, so 「贴在封面的右下角」 is a small number and centred is half a
/// card. <paramref name="Chrome"/> is whether any of the three still paints a background in any of its
/// three states — the grey circles and the black pill that 「仅保留白色的图标按钮」 took away.
/// <paramref name="Watch"/> is whether the card can tell where the cursor really is, which is what takes
/// the buttons back down when the pointer leaves the window without saying so.
/// <para>
/// 封面框线、中间播放键与无描边读数分开记录。<paramref name="FrameBorderless"/> 核三态都不画线。<paramref name="FrameRest"/> 是静止时的框线色，
/// <paramref name="FrameActive"/> 是指针上来之后的色 —— 2026-10-27 起两者必须相同：封面不再画那圈绿框。
/// <paramref name="PlayRest"/> 是播放键停着的底色（灰），<paramref name="PlayHover"/> 是指针压到键上的底色
/// （强调色）—— 48 像素的圆在截图里认得出颜色，但「是不是调色板里那一支」还得靠读数。
/// <paramref name="FrameFocus"/> 是键盘那一半接上了没有：卡片自己接不到焦点，得往上找到外层容器，找不到的
/// 话焦点那一半整个不存在，而那是完全没有症状的。
/// </para>
/// </summary>
internal sealed record CardHoverProbe(
    string Title,
    bool Play,
    bool Watched,
    bool Favorite,
    bool More,
    double Size,
    double OffsetX,
    double OffsetY,
    double ArtWidth,
    double ArtHeight,
    double InsetRight,
    double InsetBottom,
    bool Chrome,
    bool HostSurfaceTransparent,
    bool Watch,
    Windows.UI.Color FrameRest,
    Windows.UI.Color FrameActive,
    Windows.UI.Color PlayRest,
    Windows.UI.Color PlayHover,
    bool FrameFocus,
    bool FrameBorderless);

/// <summary>
/// The control every card in the app is drawn with. It owns the shape; <see cref="CardItem"/> owns
/// the content.
/// <para>
/// The two size properties are set from the DataTemplate rather than bound, so one control covers both
/// the 2:3 poster in a library grid and the 16:9 still in a 继续观看 row without a second copy of the
/// markup.
/// </para>
/// <para>
/// It is also where the recycling contract is honoured. A container is realized, handed a card, later
/// detached and handed a different one; each of those three moments has to move the artwork along with
/// it, and the events below are the only places that know when they happen.
/// </para>
/// </summary>
public sealed partial class PosterCard : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(
        nameof(Card),
        typeof(CardItem),
        typeof(PosterCard),
        new PropertyMetadata(null, OnCardChanged));

    public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(
        nameof(CardWidth),
        typeof(double),
        typeof(PosterCard),
        new PropertyMetadata(170d));

    public static readonly DependencyProperty PosterHeightProperty = DependencyProperty.Register(
        nameof(PosterHeight),
        typeof(double),
        typeof(PosterCard),
        new PropertyMetadata(255d));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(PosterCard), new PropertyMetadata(false));

    /// <summary>
    /// 这张卡压在一张剧照上，而不是站在页面那张纸上 —— 集页把同季那一带摆在头图底下的画面里
    /// （见 <c>DetailPage.PlaceEpisodes</c>）。底下那两行字于是得换成压在图上那一套不随主题走的墨：
    /// 主题自己的墨在晴昼（唯一那套浅色）下是近黑色，压在七成二的黑罩子上一个字都读不出来。
    /// </summary>
    public static readonly DependencyProperty OnScrimProperty = DependencyProperty.Register(
        nameof(OnScrim),
        typeof(bool),
        typeof(PosterCard),
        new PropertyMetadata(false, OnScrimChanged));

    /// <summary>
    /// Tracked rather than read from <c>IsLoaded</c>: the two events below are the authority on when a
    /// recycled container is in the tree, and a field cannot disagree with them.
    /// </summary>
    private bool _live;
    private int _cardVisit;

    private readonly CoverHoverSession _hover;
    // 自检与侧栏切库探针会直接驱动观察器和静止计时，保留宿主和会话内的原实例。
    private readonly HoverWatch _watch;
    private readonly PosterHoverDwell _hoverDwell;
    private readonly FocusWatch _focus;
    // 视图和探针读取的显示状态。鼠标决定命中，键盘焦点独立保持操作层。
    private bool _hovered;
    private bool _focused;
    private FeedbackMotion? _motion;
    private Action? _cancelBackdrop;
    internal Action<string, double>? BackdropTrace = null;
    internal void CancelPlayBackdrop(string reason = "Manual")
    {
        if (_cancelBackdrop is not { } cancel) return;
        BackdropTrace?.Invoke("Cancel." + reason, 0);
        cancel();
    }
    private PosterPressWatch? _heldPress;
    private (bool Actions, bool Shade, bool Pressed) _motionGoal;
    private readonly ImageArrivalFade _posterArrival;

    // 悬停预览探针单独核对面板开启、关闭、重开时的滚动订阅。
    private PreviewScrollWatch? _previewScrollWatch;
    private Popup? _previewHost;
    private CardPreview? _preview;
    private HoverWatch? _previewWatch;

    /// <summary>
    /// 面板打开之后去取那张宽图的那一趟。收起、换卡或离树就取消 —— 预览后走开的卡片不该在后台
    /// 接着下载一张没人看的图。
    /// </summary>
    private CancellationTokenSource? _previewArtwork;

    /// <summary>
    /// 同一块面板里的预告片那一趟：先补读详情（媒体库列表没有点名评分/题材/概要），再读取服务器内预告。
    /// 与宽图分开取消，宽图到了不该把还在读的预告一并放掉。
    /// </summary>
    private CancellationTokenSource? _previewTrailer;

    private bool _previewOpen;

    /// <summary>
    /// 从悬停面板点进详情时，面板收起之前量到的徽标/片名位置。详情页在导航事务里把它取走
    /// （<see cref="PreviewHeadingTransition"/>）；不带悬停面板的详情动作永远是 null。
    /// </summary>
    private PreviewHeadingCapture? _previewHeading;

    internal bool PosterArrivalRunning => _posterArrival.IsRunning;
    internal AnimatedPoster PosterAnimation { get; }
    internal Image ConnectedPoster => Poster;
    internal Border ConnectedPosterSurface => PosterSurface;

    /// <summary>取走悬停交接；一次点击只有一次详情导航，取走即清。</summary>
    internal PreviewHeadingCapture? TakePreviewHeading()
    {
        var heading = _previewHeading;
        _previewHeading = null;
        return heading;
    }

    /// <summary>平台下一帧才冻结来源；离页清空卡片图片时保留这张图，完成或取消后释放。</summary>
    internal Action RetainConnectedPoster()
    {
        var card = Card;
        var picture = Poster.Source;
        var active = true;
        _posterArrival.Stop();
        var token = Poster.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
        {
            if (active && ReferenceEquals(Card, card) && Poster.Source is null)
            {
                Poster.Source = picture;
                _posterArrival.Stop();
            }
        });
        var release = PosterAnimation.RetainFrame();
        return () =>
        {
            if (!active) return;
            active = false;
            release();
            Poster.UnregisterPropertyChangedCallback(Image.SourceProperty, token);
            // 取消时同一张动图仍在播放。把位图换回首图会重复解码并丢掉当前帧。
            if (ReferenceEquals(Card, card) && ReferenceEquals(Poster.Source, picture)
                && !ReferenceEquals(PosterAnimation.OriginalSource, card?.Poster)) Poster.Source = card?.Poster;
            _posterArrival.Stop();
        };
    }

    internal TimeProvider? BackdropClock = null;

    // 刚交回原图时 XAML 和亚克力底图不一定已同时提交。给原图留 48ms，再让既有遮罩
    // 的微调跨过至少 18ms，避免高刷新率下写入和恢复被合并。中断仍立即交还原值。
    internal void RefreshPlayBackdrop()
    {
        CancelPlayBackdrop("Replaced");
        if (_cancelBackdrop is not null) return; // 旧回调仍未确认退订，不叠加新订阅。
        if (!VisibleGlass() || Card is not { } card)
        {
            BackdropTrace?.Invoke("Ineligible", 0);
            return;
        }
        var source = Poster.Source;
        var brush = PlayButton?.Background;
        var shade = HoverShade;
        var original = shade.Opacity;
        var temporary = (float)(original * .999);
        var clock = BackdropClock ?? TimeProvider.System;
        var phase = clock.GetTimestamp();
        var pendingImage = true;
        var updated = false;
        var ended = false;
        var frame = CreateFrame();
        _cancelBackdrop = End;
        BackdropTrace?.Invoke("Queued", original);
        try { frame.Attach(OnRendering); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn("海报", $"播放键底色回调注册失败（0x{error.HResult:X8}）");
            End(); // 注册可能部分成功。底色刷新失败不影响其他卡片接收换档通知。
        }

        // 静态事件只持有这个独立闭包。先断开对卡片的引用，再请求原生退订。
        static (Action<Action> Attach, Action Detach) CreateFrame()
        {
            Action? apply = null;
            void Tick(object? sender, object args) => apply?.Invoke();
            void Attach(Action render)
            {
                apply = render;
                CompositionTarget.Rendering += Tick;
            }
            void Detach()
            {
                apply = null;
                CompositionTarget.Rendering -= Tick;
            }
            return (Attach, Detach);
        }

        bool VisibleGlass() => Hover is { Visibility: Visibility.Visible, Opacity: 1 } && HoverShade.Opacity > 0
            && PlayButton is { Visibility: Visibility.Visible, Background: AcrylicBrush { AlwaysUseFallback: false } };

        void OnRendering()
        {
            if (ended) return;
            if (pendingImage)
            {
                pendingImage = false; // 首次回调尚不能假设原图已提交。
                BackdropTrace?.Invoke("First", 0);
                return;
            }
            if (clock.GetElapsedTime(phase).TotalMilliseconds < (updated ? 18 : 48)) return;
            try
            {
                if (!updated && ReferenceEquals(card, Card) && ReferenceEquals(source, Poster.Source)
                    && VisibleGlass() && ReferenceEquals(brush, PlayButton?.Background)
                    && _motion?.Current is null && shade.Opacity == original)
                {
                    updated = true;
                    shade.Opacity = temporary;
                    phase = clock.GetTimestamp();
                    BackdropTrace?.Invoke("Applied", shade.Opacity);
                    return;
                }
                if (!updated)
                {
                    var reason = !ReferenceEquals(card, Card) ? "Card" : !ReferenceEquals(source, Poster.Source) ? "Source"
                        : !VisibleGlass() ? "Hidden" : !ReferenceEquals(brush, PlayButton?.Background) ? "Brush"
                        : _motion?.Current is not null ? "Motion" : "Shade";
                    BackdropTrace?.Invoke("Rejected." + reason, shade.Opacity);
                }
            }
            catch (Exception error) when (error is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                BackdropTrace?.Invoke("ApplyError", error.HResult);
                Warn(error);
            }
            End();
        }

        void DetachFrame()
        {
            try
            {
                frame.Detach();
                _cancelBackdrop = null;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _cancelBackdrop = DetachFrame;
                Log.Warn("海报", $"播放键底色回调退订失败（0x{error.HResult:X8}）");
            }
        }

        void End()
        {
            if (ended) return;
            ended = true;
            DetachFrame();
            try
            {
                if (updated && shade.Opacity == temporary)
                {
                    shade.Opacity = original;
                    BackdropTrace?.Invoke("Restored", shade.Opacity);
                }
                else if (updated) BackdropTrace?.Invoke("OwnershipLost", shade.Opacity);
            }
            catch (Exception error) when (error is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            {
                BackdropTrace?.Invoke("RestoreError", error.HResult);
                Warn(error);
            }
            BackdropTrace?.Invoke("End", 0);
        }

        static void Warn(Exception error) => Log.Warn("海报", $"播放键底色刷新时控件已不可用（0x{error.HResult:X8}）");
    }

    internal bool IsRemoving => _focus.IsRemoving;

    public PosterCard()
    {
        InitializeComponent();
        var hoverHost = new WinUiCoverHoverHost(
            Root, supportsPreview: true, cover: Art, scrollAnchor: this,
            applyHoverVisual: (hovered, snapOverlay) =>
            {
                _hovered = hovered;
                ApplyCardMotion(snapOverlay);
            },
            requestOpenPreview: () => _ = OpenPreviewAfterDetailsAsync(),
            requestClosePreview: ClosePreview,
            canOpenPreview: PreviewEligible,
            isLive: () => _live && XamlRoot is not null && Card is not null,
            isAnotherPopupOpen: AnotherPopupOpen,
            isPointerOverActionButton: PointerOnHoverButton);
        _hover = hoverHost.Session;
        _watch = hoverHost.Watch;
        _hoverDwell = _hover.Dwell;

        _focus = new FocusWatch(Root, on =>
        {
            _focused = on;
            AnimateCard();
        });

        // Button 会把按压标成 handled；仍然监听，才能让卡片表面与内部操作按钮有相同的按压反馈。
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
        Root.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPointerReleased), true);
        Root.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnPointerReleased), true);
        Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);

        // 绑定晚到就淡入，不依赖缓存 BitmapImage 不保证重发的 ImageOpened。
        _posterArrival = new ImageArrivalFade(Poster, () => Card);
        PosterAnimation = new AnimatedPoster(Poster, _posterArrival, card: this);
        ArtContent.SizeChanged += (_, _) => ClipArtToPosterCorners();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // ItemsView 在 Measure 中换卡时，WinUI 可能拒绝 UnloadObject。每层按需创建一次，
    // 换卡后收起不用的层并让绑定清空图源，避免隐藏的动图继续占用解码资源。
    private void UpdateArtworkLayers(CardItem? item)
    {
        ShowLayer(WideBackground, nameof(WideBackground), item?.FnNasWide == true);
        var folder = ShowLayer(FolderTiles, nameof(FolderTiles), item?.FolderCollage == true);
        var library = ShowLayer(LibraryTiles, nameof(LibraryTiles), item?.LibraryWall == true);
        if (item is null || (folder ?? library) is not { } layer) return;

        // 只有换卡会改变格子的位置和数量。图片陆续到达只更新图源，库卡始终使用 XAML 中的三列。
        var count = folder is null ? item.LibraryTileCount : item.FolderTileCount;
        for (var index = 0; index < layer.Children.Count; index++)
        {
            var tile = (Border)layer.Children[index];
            tile.Visibility = index < count ? Visibility.Visible : Visibility.Collapsed;
            if (folder is null || index >= count) continue;
            var slot = FolderTileSlot(count, item.FnNasWide, index);
            Grid.SetRow(tile, slot.Row);
            Grid.SetColumn(tile, slot.Column);
            Grid.SetRowSpan(tile, slot.RowSpan);
            Grid.SetColumnSpan(tile, slot.ColumnSpan);
        }

        Grid? ShowLayer(Grid? layer, string name, bool show)
        {
            if (show) layer ??= (Grid)FindName(name);
            if (layer is not null) layer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return show ? layer : null;
        }
    }

    /// <summary>
    /// 官方 lB 的 1～4 张排版：1 张铺满；竖向 2 张上下叠、3 张第一张横跨顶部；
    /// 横向（飞牛横幅卡）2 张并排、3 张第一张竖跨左侧；4 张都是 2×2。
    /// </summary>
    private static (int Row, int Column, int RowSpan, int ColumnSpan) FolderTileSlot(int count, bool wide, int index)
    {
        if (count <= 1) return (0, 0, 2, 2);
        if (count == 2)
            return wide ? (0, index, 2, 1) : (index, 0, 1, 2);
        if (count == 3)
            return wide
                ? index == 0 ? (0, 0, 2, 1) : (index - 1, 1, 1, 1)
                : index == 0 ? (0, 0, 1, 2) : (1, index - 1, 1, 1);
        return (index / 2, index % 2, 1, 1);
    }

    private static BitmapImage? TileSource(bool active, BitmapImage? image) => active ? image : null;

    private void OnTileLoading(FrameworkElement sender, object args)
    {
        var image = (Image)sender;
        image.Loading -= OnTileLoading;
        var arrival = new ImageArrivalFade(image, () => Card);
        _ = new AnimatedPoster(image, arrival);
    }

    /// <summary>
    /// 需求 6：one of the card's hover buttons was pressed. Raised rather than acted on, because a card
    /// has no session to call and no page to notify — see <see cref="ItemCommands"/>, which both grids
    /// hand this straight to.
    /// </summary>
    public event EventHandler<CardActionEventArgs>? ActionRequested;

    public CardItem? Card
    {
        get => (CardItem?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    /// <summary>Card width in device-independent pixels. Must match the layout's MinItemWidth.</summary>
    public double CardWidth
    {
        get => (double)GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    /// <summary>Height of the artwork above the two text lines.</summary>
    public double PosterHeight
    {
        get => (double)GetValue(PosterHeightProperty);
        set => SetValue(PosterHeightProperty, value);
    }

    /// <summary>Selection belongs to the ItemsView container; only its cover outline is drawn here.</summary>
    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <inheritdoc cref="OnScrimProperty"/>
    public bool OnScrim
    {
        get => (bool)GetValue(OnScrimProperty);
        set => SetValue(OnScrimProperty, value);
    }

    /// <summary>
    /// 底下那两行字换一套墨。换的是样式而不是画刷：压在图上那两支是写死的浅墨，可主题那两支是
    /// <c>ThemeResource</c>，抄一份画刷引用过来就再也不跟着换主题了。两个键都 <c>BasedOn</c> 主题那一套，
    /// 只改前景 —— 所以字体和字号在两种底上是同一份。
    /// </summary>
    private static void OnScrimChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (PosterCard)sender;
        card.ApplyCaptionStyles();
    }

    private readonly Dictionary<TextBlock, SolidColorBrush> _backdropInk = [];

    /// <summary>上一次真正写上去的强制墨；null 表示那一次清掉了本地前景。只为下面的去重记账。</summary>
    private Momoka.Theming.ThemeColor? _backdropInkValue;
    private bool _backdropInkApplied;

    /// <summary>
    /// 高对比度时把卡片的两行字换成系统前景。卡片是回收着建的，详情页每次卡片建出来都会重过一遍
    /// （见 <c>DetailPage.PaintReadingColors</c>）：目标墨没变就不必再写同一条本地前景。
    /// </summary>
    internal void ApplyBackdropInk(Momoka.Theming.ThemeColor? ink)
    {
        if (!_backdropInkApplied && ink is null) return;
        if (_backdropInkApplied && _backdropInkValue == ink) return;
        _backdropInkApplied = ink is not null;
        _backdropInkValue = ink;

        foreach (var text in new[] { TitleLine, SubLine, SourceLine, NoteLine })
        {
            if (ink is not { } color)
            {
                text.ClearValue(TextBlock.ForegroundProperty);
                continue;
            }
            if (!_backdropInk.TryGetValue(text, out var brush))
            {
                brush = new SolidColorBrush();
                _backdropInk.Add(text, brush);
            }
            brush.Color = ThemeHost.ToColor(color);
            text.Foreground = brush;
        }
    }

    /// <summary>文字布局就绪或变化时通知主页重算裁切线，卡片自身不重排页面。</summary>
    public event EventHandler? CaptionGeometryChanged;

    private void OnFoldCaptionLoaded(object sender, RoutedEventArgs e) => NotifyFoldCaptionGeometryChanged();

    private void OnFoldCaptionSizeChanged(object sender, SizeChangedEventArgs e) => NotifyFoldCaptionGeometryChanged();

    private void NotifyFoldCaptionGeometryChanged() => CaptionGeometryChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>季集行的稳定布局下沿；没有副标题则保护片名，未排完不提供假读数。</summary>
    internal double? FoldCaptionBottomIn(UIElement space)
    {
        var line = SubLine.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(SubLine.Text)
            ? SubLine : TitleLine;
        if (line.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(line.Text) || line.ActualHeight <= 0) return null;

        // Root 上的悬停缩放/按压/移除位移只改绘制；在 Root 自己的坐标系里量文字，不把它们算进裁切界线。
        var bottom = line.TransformToVisual(Root).TransformPoint(new Point(0, line.ActualHeight)).Y;
        var top = TransformToVisual(space).TransformPoint(new Point(0, 0)).Y;
        for (DependencyObject? node = this; node is not null && !ReferenceEquals(node, space);
            node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement { RenderTransform: TranslateTransform drift }) top -= drift.Y;
        return double.IsFinite(top + bottom) ? top + bottom : null;
    }

    private static void OnCardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (PosterCard)sender;
        ItemMenuAvailability.Refresh(card);
        card.EndStateFeedback();

        // The card being replaced is still in its page's list and would otherwise keep its bitmap.
        // keepWaiting: false —— 「它失去容器了」是这一句说的：这个容器改去装另一张卡了。离树那一声
        // （OnUnloaded）不算，它会对一个仍然在屏上的元素喊出来，见 CardItem.ReleasePoster 上那段。
        //
        // **但「这个容器放手」不等于「它失去了容器」** —— 同一张卡会短暂地挂在两个容器上（回收池里那个还攥着它，
        // 2026-09-13 实测：容器 A 拿到「超常技能」的同一毫秒里，容器 B 正把它换成别的卡，B 那一放手就把 A 屏上
        // 那张卡的图清空了，成了三张「标题正常、封面永远灰着」的卡）。所以交给 ReleasePoster 判断，它只认持有者。
        (args.OldValue as CardItem)?.ReleasePoster(card, keepWaiting: false);
        card.UpdateArtworkLayers(args.NewValue as CardItem);
        card.ApplyCaptionStyles();

        // ItemsRepeater 也会在仍然加载着的容器里换内容；新条目不能继承上一张的悬停、按压或淡入。
        // 预览面板写的是上一张的片名和概要，更不能跟着容器搬过去。
        if (!card._live && PreviewScrollWatch.IsConnected(card))
        {
            // 原容器重新出现在树上时，换卡可能先于 Loaded。
            card._live = true;
            card._focus.Attach();
        }
        card._hover.ResetForCardChange();
        card.ResetMotion();

        // 已在树的容器始终可请求。**信不过 _live 这道门**：回收池会对看得到的容器喊一声 Unloaded 而此后 Loaded 再也不来
        // （2026-09-05、2026-09-12 两回实测，日志里那几批「加载图片失败一个字没有、灰占位卡却在屏上」的封面
        // 就是它），那之后 _live 永远是 false，绑到这个容器上的每一张卡都一次请求都不发。而 Card 会被赋值只有
        // 一种原因：回收池把这个容器交给这一条目摆上屏。首次赋卡尚未挂树时由 Loaded 再请求，
        // 已经显示却收到回收幻影的容器仍有 XamlRoot，Begin 不能把它拦住。
        card.Begin();
        card.NotifyFoldCaptionGeometryChanged();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ItemMenuAvailability.Refresh(this);
        _live = true;
        _hover.Attach();
        _focus.Attach();
        if (_focus.HostControl is { } host
            && AutomationProperties.GetHelpText(Root) is { Length: > 0 } help
            && string.IsNullOrEmpty(AutomationProperties.GetHelpText(host)))
        {
            AutomationProperties.SetHelpText(host, help);
        }

        // 这张卡站在什么底上，问的是它所在的那条带（ShelfStrip.OnScrim）。上树这一刻问是唯一一定问得到的时机：
        // 带那边翻开关时这张卡可能还没建出来，而建出来的那一刻它自己还没套上模板。找不到带就是别处用的卡片
        // （媒体库那一格的网格），保持本来那一档。
        if (Up<ShelfStrip>(this) is { } strip) OnScrim = strip.OnScrim;

        ResumePoster();
    }

    /// <summary>往上找最近的一个 <typeparamref name="T"/>：卡片是模板里的内容，带在它外面好几层。</summary>
    private static T? Up<T>(DependencyObject node) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(node); current is not null;
            current = VisualTreeHelper.GetParent(current))
        {
            if (current is T found) return found;
        }

        return null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // **这一声信不过。** 回收池会对一个仍然画在屏上的容器喊 Unloaded，而 Loaded 从此不再来
        // （2026-09-05 那四张灰卡是它的上半场：在途的那趟靠「继续等着」救回；2026-09-12 这一批是下半场：
        // _live 从此永远 false，之后绑上来的每张卡都发不出请求，屏上是几张标题正常、封面永远灰着的卡）。
        // 已经离开视觉树但仍有 XamlRoot 的容器不应再响应滚动。海报所有权则保留到
        // XamlRoot 消失或 OnCardChanged 确认换卡，避免回收过程中闪回灰色占位。
        _live = PreviewScrollWatch.IsConnected(this);
        if (_live) return;

        EndStateFeedback();
        if (XamlRoot is null) Card?.ReleasePoster(this);

        _hover.Detach();
        _focus.Detach();
        ResetMotion();
    }

    // 侧栏切库探针也会用无参反射调用，不能依赖反射填充可选参数。
    private void AnimateCard() => ApplyCardMotion(snapOverlay: false);

    // 折叠的四个按钮只在这张卡第一次交互时创建。之后留给回收容器，绑定继续跟随 Card。
    internal Grid EnsureActionLayer()
    {
        var hover = Hover ?? FindName(nameof(Hover)) as Grid;
        return hover ?? throw new InvalidOperationException("海报操作层未能按需创建");
    }

    /// <summary>
    /// 操作层遮罩、播放键与按下回弹共享同一段短动画。中途换向从当前值继续，离开时立即停止命中，
    /// 避免透明按钮拦住点击。动画不写宽高和 Margin，虚拟化和横向滚动仍使用原来的卡片尺寸。
    /// <para>
    /// 2026-12-18 用户令「谁让你自作主张添加封面放大的动画了去掉」：悬停、键盘焦点、预览与滚动露出遮罩
    /// 都不再放大整卡或推近封面，卡片与封面保持静止尺寸；只保留暗罩渐显、播放键缩放与按下回弹。
    /// </para>
    /// </summary>
    private void ApplyCardMotion(bool snapOverlay)
    {
        if (IsRemoving) return;
        var pressed = _hover.IsPressed;
        var enabled = HomeMotion.AnimationsEnabled;
        // 预览面板开着也算「这张卡正被看着」：指针移到面板上时卡片不退回静止，否则那一对读起来像
        // 两块无关的东西。操作层仍只跟指针走 —— 指针不在卡片上时那几颗按钮按不到，就不该留在屏上。
        // 焦点来源可能在同一按钮上改变而没有新的 GotFocus；每次动画都核对当前实际焦点。
        var keyboardFocused = XamlRoot is { } root
            && FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard } focusedControl
            && (_focused || IsDescendantOf(focusedControl, Root));
        var actionsVisible = _hovered || keyboardFocused;
        var hover = Hover;
        if (hover is null && !actionsVisible && !pressed) return;
        hover ??= EnsureActionLayer();
        hover.IsHitTestVisible = _hovered;
        if (actionsVisible) hover.Visibility = Visibility.Visible;
        var goal = (actionsVisible, actionsVisible || _previewOpen, pressed);
        if (!snapOverlay && enabled && _motion?.Current is not null && goal == _motionGoal) return;
        _motionGoal = goal;
        CancelPlayBackdrop("ApplyCardMotion");
        var from = (CardMotion.ScaleX, hover.Opacity, HoverShade.Opacity, PlayMotion.ScaleX);
        _heldPress?.Stop();
        _motion?.Stop();

        // 按下保留轻微内缩回弹（0.985），松开回到 1；悬停、键盘焦点、预览与滚动遮罩都不改变卡片或封面尺寸。
        var scale = enabled && pressed ? 0.985 : 1;
        var opacity = actionsVisible ? 1 : 0;
        var shade = actionsVisible || _previewOpen ? Theming.AppearancePalette.PosterActionShadeOpacity : 0;
        var play = enabled && !actionsVisible ? 0.92 : 1;
        // 停表会露出本地值。即使某条轨道刚好到位，不再建动画，也不能退回旧目标。
        CardMotion.ScaleX = CardMotion.ScaleY = scale;
        hover.Opacity = opacity;
        HoverShade.Opacity = shade;
        PlayMotion.ScaleX = PlayMotion.ScaleY = play;
        void Settle()
        {
            if (_motion?.DisabledAtLanding == true || !HomeMotion.AnimationsEnabled)
            {
                CardMotion.ScaleX = CardMotion.ScaleY = 1;
                PlayMotion.ScaleX = PlayMotion.ScaleY = 1;
            }
            else if (pressed && _live && XamlRoot is not null)
                (_heldPress ??= new PosterPressWatch(this, CardMotion)).Start();
            if (!actionsVisible) hover.Visibility = Visibility.Collapsed;
        }

        static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
        {
            for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
                if (ReferenceEquals(current, ancestor)) return true;
            return false;
        }

        // 滚动经过只同步状态，不创建任何计时器，也不让静止指针改变播放键尺寸。
        if (snapOverlay) { Settle(); return; }
        var pressChanges = (float)from.Item1 != (float)scale;
        var playChanges = (float)from.Item4 != (float)play;
        var opacityChanges = from.Item2 != opacity;
        var shadeChanges = (float)from.Item3 != (float)shade;
        if (!_live || XamlRoot is null || !enabled || !(pressChanges || playChanges || opacityChanges || shadeChanges))
        {
            Settle();
            return;
        }

        var board = new Storyboard();
        var duration = pressed ? 90 : actionsVisible ? 185 : 135;
        if (pressChanges)
        {
            board.AddDouble(CardMotion, "ScaleX", from.Item1, scale, duration);
            board.AddDouble(CardMotion, "ScaleY", from.Item1, scale, duration);
        }
        if (opacityChanges) board.AddDouble(hover, "Opacity", from.Item2, opacity, duration);
        if (shadeChanges) board.AddDouble(HoverShade, "Opacity", from.Item3, shade, duration);
        if (playChanges)
        {
            board.AddDouble(PlayMotion, "ScaleX", from.Item4, play, duration);
            board.AddDouble(PlayMotion, "ScaleY", from.Item4, play, duration);
        }
        (_motion ??= new FeedbackMotion(this)).Play(board, Settle);
    }

    /// <summary>
    /// 关联动画返回的落点必须是卡片的静止几何。指针还停在刚点过的卡上时，按下回弹可能仍在收尾，
    /// 平台会按当时的卡片缩放算终点；这里只停这段动画、把整卡缩放归 1，不动 _hovered ——
    /// 指针确实还在卡上，操作层该留着。
    /// </summary>
    internal void SettleForConnectedReturn()
    {
        if (IsRemoving) return;
        _hover.OnPointerReleased();
        _motion?.Stop();
        ApplyCardMotion(snapOverlay: true);
        CardMotion.ScaleX = CardMotion.ScaleY = 1;
    }

    private void ResetMotion()
    {
        _focus.CancelRemoval();
        // 离场可能在绑定清空时结束。复用同一容器不会再触发 Loaded。
        _hover.ResumeAfterRemoval();
        ClearHoverVisual();
        Paint();
        // 续播重读可能复用仍有键盘焦点的宿主。换卡不会再触发 GotFocus，按当前焦点恢复操作层。
        if (Card is not null && _focused && _focus.HostControl?.FocusState == FocusState.Keyboard) AnimateCard();
    }

    private void ClearHoverVisual()
    {
        CancelPlayBackdrop("ClearHoverVisual");
        _heldPress?.Stop();
        _motion?.Stop();
        _hovered = false;
        CardMotion.ScaleX = CardMotion.ScaleY = 1;
        HoverShade.Opacity = 0;
        if (Hover is not null)
        {
            PlayMotion.ScaleX = PlayMotion.ScaleY = 0.92;
            Hover.Opacity = 0;
            Hover.Visibility = Visibility.Collapsed;
            Hover.IsHitTestVisible = false;
        }
    }

    /// <summary>
    /// 删除确认之后的离场：淡出并向内收半步，给「这一张已经没了」一个看得见的落点。页面等它落定才把卡从
    /// 集合里摘掉 —— 先摘再动的话，那一格是凭空消失的（用户令 2026-11-03：删除要有统一的 UI 反馈）。
    /// <para>
    /// 只动不透明度和 <see cref="CardMotion"/> 的缩放／位移，不碰宽高与 Margin：横向带子按布局尺寸摆放，
    /// 改布局的属性在这里既贵、又会让相邻卡片跳一格。
    /// </para>
    /// </summary>
    internal FocusWatch.RemovalHold BeginRemoval()
    {
        var hold = _focus.HoldForRemoval(ResetRemoval);
        if (!hold.First) return hold;
        var fromScale = CardMotion.ScaleX;
        _hover.Detach();
        ClearHoverVisual();
        if (!_live || XamlRoot is null || !HomeMotion.AnimationsEnabled)
        {
            hold.Land();
            return hold;
        }

        var board = new Storyboard();
        if (HomeMotion.IsReduced)
        {
            board.AddDouble(Root, "Opacity", Root.Opacity, 0, HomeMotion.ShortFadeMilliseconds);
        }
        else
        {
            const int duration = 190;
            board.AddDouble(Root, "Opacity", Root.Opacity, 0, duration, new CubicEase { EasingMode = EasingMode.EaseIn });
            board.AddDouble(CardMotion, "ScaleX", fromScale, 0.92, duration);
            board.AddDouble(CardMotion, "ScaleY", fromScale, 0.92, duration);
            board.AddDouble(CardMotion, "TranslateY", CardMotion.TranslateY, -8, duration);
            CardMotion.ScaleX = CardMotion.ScaleY = 0.92;
            CardMotion.TranslateY = -8;
        }

        // 集合还未摘掉这张卡时让本地值保持透明。结束回调不占用原生动画层。
        Root.Opacity = 0;
        (_motion ??= new FeedbackMotion(this)).Play(board, hold.Land);
        return hold;
    }

    private void ResetRemoval()
    {
        _motion?.Stop();
        Root.Opacity = 1;
        CardMotion.ScaleX = CardMotion.ScaleY = 1;
        CardMotion.TranslateY = 0;
        _hover.ResumeAfterRemoval();
        ApplyCardMotion(snapOverlay: true);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed)
        {
            SuppressHoverDwell();
            return;
        }
        _hover.OnPointerPressed(isPrimaryOrSuppressingPress: true);
        NavigationTiming.Press("card");
        AnimateCard();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_hover.IsPressed) return;
        _hover.OnPointerReleased();
        AnimateCard();
    }

    /// <summary>
    /// 封面那圈线：文件夹卡换自己那一张皮，其余一律是词表里的静止档。
    /// <para>
    /// 2026-10-27 用户令「去掉主页所有封面四周绿色的框」之后，指针和键盘焦点都不再换框线：悬停由压暗、
    /// 操作按钮与预览面板说，键盘焦点由外层按钮自己的中性焦点环说。所以这里只剩「是不是文件夹」一个判断，
    /// 换卡时由 <see cref="ResetMotion"/> 叫一次。
    /// </para>
    /// </summary>
    private void Paint() =>
        Art.Style = Card?.FolderFrame == true ? (Style)Resources["FolderFrameStyle"]
            : Card?.EpisodeFrame == true ? (Style)Resources["EpisodeFrameStyle"]
            : (Style)Application.Current.Resources["EgFrameStyle"];

    /// <summary>缓存容器重新显示时恢复图片所有权和需求，不依赖 Card 属性重新赋值。</summary>
    internal void ResumePoster()
    {
        Begin();
    }

    internal bool DeferPoster { get; set; }

    /// <summary>图片请求由卡片观察异常，不阻塞容器布局。</summary>
    private void Begin()
    {
        // 初次赋卡可能早于挂入页面；Loaded 会重试。回收幻影仍有 XamlRoot，不能用 _live 拦它。
        if (XamlRoot is null || DeferPoster) return;
        Card?.ClaimCard(this);
        _ = Card?.EnsurePosterAsync(BrowsePresentation.WaitForImagesAsync(this));
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e) =>
        _hover.OnPointerEntered(e.Pointer.PointerDeviceType == PointerDeviceType.Mouse);

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(Root).Properties;
        _hover.OnPointerMoved(e.Pointer.PointerDeviceType == PointerDeviceType.Mouse,
            buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed);
    }

    private bool PointerOnHoverButton() => _hovered && WinUiCoverHoverHost.IsOverVisibleAction(
        Hover, PlayButton, WatchedButton, FavoriteButton, MoreButton);

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        // 从子按钮冒泡来的离开仍在 Root 内，离窗漏报由宿主的 HoverWatch 兜底。
        var point = e.GetCurrentPoint(Root).Position;
        _hover.OnPointerExited(point.X >= 0 && point.Y >= 0 && point.X < Root.ActualWidth && point.Y < Root.ActualHeight);
    }

    /// <summary>
    /// 选择模式与普通导航不弹预览；订阅媒体库分类入口沿用媒体库封面的展开方式。
    /// <para>
    /// 人物再按类型挡一次：详情页演职人员那一排的人物卡不是导航卡（点击由详情页自己接），照
    /// <see cref="CardItem.IsNavigation"/> 判会漏过去，可它同样没有简介 —— 2026-11-14 用户令
    /// 「演职人员不要这种悬浮」。
    /// </para>
    /// </summary>
    private bool PreviewEligible() => _live && XamlRoot is not null && Card is { IsSelecting: false } card
        && (!card.IsNavigation || card.IsSubscriptionLibrary)
        && !card.Item.IsDisplayOnly && card.Item.Type != EmbyItemType.Person;

    private void SuppressHoverDwell() => _hover.SuppressAndClosePreview();

    /// <summary>
    /// 摆面板之前先补读预览资料：媒体库列表按显示设置只点名标题与年份，而面板的高度在
    /// <see cref="CardPreview.Prepare"/> 那一拍就定死了 —— 评分、题材和概要若是打开之后才长出来，
    /// 封面视口会跟着挪位。补读失败或超时就照现有资料打开，不能为了资料把预览拦住。
    /// </summary>
    private async Task OpenPreviewAfterDetailsAsync()
    {
        if (Card is not { } card) return;
        var read = _hover.BeginPreviewRead();
        if (read.IsCancellationRequested) return;

        try
        {
            // 资料是锦上添花：服务器慢或没回应时最多等一秒，不能把预览本身拦住。
            await EnsurePreviewDetailsAsync(card, read)
                .WaitAsync(TimeSpan.FromSeconds(1), read).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
            return;
        }
        catch (TimeoutException)
        {
            Log.Debug("封面预览", $"预览资料补读超时（{card.Title}），先按列表资料打开");
        }
        catch (Exception error)
        {
            Log.Debug("封面预览", $"预览资料补读失败（{card.Title}）：{error.Message}");
        }

        if (!ReferenceEquals(Card, card) || !_hover.TryCompletePreviewRead(read)) return;
        try { OpenPreview(); }
        catch (Exception error)
        {
            SuppressHoverDwell();
            Log.Debug("封面预览", $"预览打开失败：{error.GetType().Name}");
        }
    }

    /// <summary>
    /// 把面板摆到屏上。面板本身第一次用到才建 —— 一张从没被停住的卡片不该为它多背一棵树。
    /// <para>
    /// 位置自己算，不用 <see cref="Popup.PlacementTarget"/> 的贴边模式：2026-11-12 第二轮用户要的是
    /// 「从卡片中心向两边扩散」，也就是面板中心必须压在卡片中心上，靠边时再夹回窗口里 —— 贴左／贴右那种
    /// 模式给不了这个位置。坐标只问一次 <see cref="UIElement.TransformToVisual"/>，卡片在货架里、在页面滚动里
    /// 都已经被它算进去了。
    /// </para>
    /// </summary>
    private void OpenPreview()
    {
        if (!_hover.IsAttached || _previewOpen || !PreviewEligible() || AnotherPopupOpen()) return;

        if (_previewHost is null)
        {
            _preview = new CardPreview();
            _previewWatch = PreviewPopup.Watch(_preview, _hover.OnPreviewHoverChanged);
            _preview.PlayRequested += (_, _) => Raise(_preview.PlayAnchor, CardAction.Play);
            _preview.DetailsRequested += (_, _) => Raise(_preview.DetailsAnchor, CardAction.Details);
            _previewHost = PreviewPopup.Create(XamlRoot!, _preview, () => ClosePreview(immediately: true));
        }

        var content = (UIElement)XamlRoot!.Content;
        var origin = Root.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, 0));
        if (PreviewPopup.Open(_previewHost, _preview!, content, Root, Art, Card!,
            static (preview, card) => preview.Show(card), Card?.Item.Type == EmbyItemType.MusicAlbum) is not { } size)
        {
            _previewWatch?.Leave();
            CaptionSurface.Opacity = 1;
            SuppressHoverDwell();
            return;
        }
        var (width, height) = size;
        // 卡片居中和贴边夹取都以封面为准。面板下缘穿过原卡文字时，片名已由预览完整承接，
        // 仅暂隐下方的重复文字，不移布局或改变命中。快速重开按新几何重算。
        var caption = CaptionSurface.TransformToVisual(content).TransformBounds(
            new Rect(0, 0, CaptionSurface.ActualWidth, CaptionSurface.ActualHeight));
        var bottom = _previewHost.VerticalOffset + height;
        CaptionSurface.Opacity = caption.Top < bottom && bottom < caption.Bottom ? 0 : 1;
        _previewOpen = true;
        // 浮层以封面为中心，可能只盖住标题的上半行。保留原位，避免货架重新排版。
        CaptionSurface.Opacity = 0;
        _hover.OnPreviewOpened();

        // 原封面边框与图片撑开，内容只通过裁剪显露，文字不拉伸。
        _preview!.PlayEnter();
        WatchPreviewScroll();
        AnimateCard();
        LoadPreviewArtwork(width);
        LoadPreviewTrailer();
        Log.Debug("封面预览", $"打开「{Card?.Title}」：offset=({_previewHost.HorizontalOffset:0},{_previewHost.VerticalOffset:0})，width={width:0}，height={height:0}，card={Root.ActualWidth:0}x{Root.ActualHeight:0}，origin=({origin.X:0},{origin.Y:0})");
    }

    /// <summary>
    /// 去取底下那块宽图（Thumb／Backdrop／Primary）。面板已经开着、字已经在了，这张图到得晚一点只是
    /// 把它自己换上去；取不到就留着手上的海报。
    /// </summary>
    private void LoadPreviewArtwork(double width)
    {
        _previewArtwork?.Cancel();
        if (Card is not { } card || card.UsesLibraryPresentation) return;
        var cts = new CancellationTokenSource();
        _previewArtwork = cts;
        _ = LoadPreviewArtworkAsync(card, _preview!, (int)Math.Round(width), cts);
    }

    private async Task LoadPreviewArtworkAsync(CardItem card, CardPreview preview, int width, CancellationTokenSource cts)
    {
        var logo = LoadPreviewLogoAsync(card, preview, cts.Token);
        try
        {
            var artwork = await card.LoadPreviewArtworkAsync(width, cts.Token).ConfigureAwait(true);

            // 收起之后到点的那一趟不再往上贴：面板可能已经装了另一张卡。
            if (cts.IsCancellationRequested || !_previewOpen || !ReferenceEquals(_preview, preview)) return;
            preview.SetArtwork(artwork);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Debug("封面预览", $"宽图加载失败（{card.Title}）：{error.Message}");
        }
        finally
        {
            await logo.ConfigureAwait(true);
            // 先清字段再释放：中间没有 await，别人看到的要么是空、要么是一个还能用的。
            if (ReferenceEquals(_previewArtwork, cts)) _previewArtwork = null;
            cts.Dispose();
        }
    }

    private async Task LoadPreviewLogoAsync(CardItem card, CardPreview preview, CancellationToken cancellationToken)
    {
        try
        {
            var logo = await card.LoadPreviewLogoAsync(220, cancellationToken).ConfigureAwait(true);
            if (!cancellationToken.IsCancellationRequested && _previewOpen && ReferenceEquals(Card, card)) preview.SetLogo(logo);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Log.Debug("封面预览", $"徽标加载失败：{error.GetType().Name}"); }
    }

    private void LoadPreviewTrailer()
    {
        if (!ShellPrefs.Trailers.HoverAutoplay) return;
        if (Card is not { } card || _preview is not { } preview) return;
        if (card.UsesLibraryPresentation) return;
        _previewTrailer?.Cancel();
        var cts = new CancellationTokenSource();
        _previewTrailer = cts;
        _ = LoadPreviewTrailerAsync(card, preview, cts);
    }

    /// <summary>
    /// 面板已经摆好之后再去取预告：资料在打开前已经补过，这里只负责拿服务器内预告；有就静音循环接到
    /// 面板的媒体视口里，没有、取不到或不是 Emby/Jellyfin 就保持原来那张静态宽图。
    /// </summary>
    private async Task LoadPreviewTrailerAsync(CardItem card, CardPreview preview, CancellationTokenSource cts)
    {
        StoreTrailerPreview? trailer = null;
        string? stage = "悬停预览读取媒体信息";
        try
        {
            var subject = await EnsurePreviewDetailsAsync(card, cts.Token).ConfigureAwait(true);
            if (!ShellPrefs.Trailers.HoverAutoplay || cts.IsCancellationRequested || !_previewOpen
                || !ReferenceEquals(Card, card) || !ReferenceEquals(_preview, preview)) return;

            stage = null; // StoreTrailerPreview 记录请求和媒体流准备失败。
            trailer = await StoreTrailerPreview.CreateAsync(subject, cts.Token).ConfigureAwait(true);
            if (trailer is null || cts.IsCancellationRequested || !_previewOpen
                || !ReferenceEquals(Card, card) || !ReferenceEquals(_preview, preview)) return;

            stage = "悬停预览启动本地预告播放器";
            preview.PlayTrailer(trailer);
            trailer = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (stage is not null && !cts.IsCancellationRequested && _previewOpen
                && ReferenceEquals(Card, card) && ReferenceEquals(_preview, preview))
                TrailerDiagnostics.Failed(stage, error, card.Scope?.Connection);
        }
        finally
        {
            if (trailer is not null)
            {
                try { await trailer.DisposeAsync(); }
                catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
            }
            if (ReferenceEquals(_previewTrailer, cts)) _previewTrailer = null;
            cts.Dispose();
        }
    }

    /// <summary>
    /// 悬停预览需要的资料：列表请求按用户勾的显示字段点名，媒体库那几页默认只要标题与年份。
    /// 缺评分、题材、概要或预告数量时补读一次详情，并进卡片自己那份条目；下一次停在这张卡上不再问。
    /// </summary>
    private async Task<EmbyItem> EnsurePreviewDetailsAsync(CardItem card, CancellationToken cancellationToken)
    {
        if (card.UsesLibraryPresentation) return card.Item;
        if (card.PreviewDetailsLoaded || !NeedsPreviewDetails(card.Item)) return card.Item;
        if (card.Scope is not { IsAvailable: true } scope) return card.Item;

        var detail = await scope.ExecuteAsync((client, token) =>
            client.GetItemAsync(card.Item.Id, token, EmbyFields.Preview), cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        card.ApplyPreviewDetails(detail);
        return card.Item;
    }

    /// <summary>预告数量没有回来时也算缺：详情补读是唯一知道「这个条目有没有预告」的地方。</summary>
    private static bool NeedsPreviewDetails(EmbyItem item) =>
        string.IsNullOrWhiteSpace(item.Overview) || item.Genres.Count == 0
        || item.CommunityRating is null || item.LocalTrailerCount is null;

    /// <summary>
    /// 工具用（<c>--show-preview</c>）：跳过静止半秒的计时，直接把预览摆出来给截图。
    /// 该入口只展示预览状态，不证明真实鼠标输入或静止触发。
    /// </summary>
    internal string? ShowPreviewForShot()
    {
        OpenPreview();
        return _previewOpen ? Card?.Title : null;
    }

    /// <summary>
    /// 收起面板。面板是回收着用的：先停计时与滚动监听，再让动画把它带走；卡片自己按原来的节奏退回静止。
    /// </summary>
    private void ClosePreview(bool immediately = false)
    {
        if (!_previewOpen)
        {
            if (immediately) _hover.FinishPreviewExit();
            return;
        }

        Log.Debug("封面预览", $"收起「{Card?.Title}」：immediate={immediately}");
        _previewOpen = false;
        CaptionSurface.Opacity = 1;
        _hover.OnPreviewClosedExternally();
        _previewWatch?.Leave();
        _previewArtwork?.Cancel();
        _previewTrailer?.Cancel();
        UnwatchPreviewScroll();
        ApplyCardMotion(snapOverlay: immediately);

        if (_preview is null || _previewHost is null) return;
        PreviewPopup.Close(_previewHost, _preview, immediately, _hover, CaptionSurface);
    }

    /// <summary>
    /// 盯住卡片所在的那几条滚动：面板是照打开那一刻的卡片位置摆的，内容一动两者就错位。
    /// 卡片在横向货架里、货架又在页面的纵向滚动里，两条都要盯。
    /// </summary>
    private void WatchPreviewScroll()
        => (_previewScrollWatch ??= new PreviewScrollWatch(this, _hover.OnSurfaceScrolled)).Watch();

    private void UnwatchPreviewScroll() => _previewScrollWatch?.Stop();

    /// <summary>
    /// 有没有别的浮层正开着（更多菜单、对话框、筛选面板）。面板自己不算，工具提示也不算 ——
    /// 提示是「指针正停在这颗按钮上」的副产品，它开着的时候预览该照常出现。
    /// </summary>
    private bool AnotherPopupOpen() => PreviewPopupGate.AnotherOpen(XamlRoot, _previewHost);

    /// <summary>
    /// 自检：reveals the hover buttons for one layout pass and reports what they are and where they
    /// landed, then puts them back. Measured rather than asserted from the markup because
    /// 「播放按钮移动到媒体封面的中心」 and 「已播放、收藏、更多移动到封面的右下角」 are claims about pixels,
    /// and the alignments that produce them are two nested layouts away from the artwork they are
    /// measured against.
    /// </summary>
    internal CardHoverProbe ProbeHover()
    {
        var hover = EnsureActionLayer();
        var restore = hover.Visibility;

        hover.Visibility = Visibility.Visible;
        UpdateLayout();

        var middle = PlayButton
            .TransformToVisual(Art)
            .TransformPoint(new Windows.Foundation.Point(PlayButton.ActualWidth / 2, PlayButton.ActualHeight / 2));

        // The icon group's own bottom-right corner, in the artwork's coordinates. Measured from that
        // corner rather than from the group's origin so the number does not move when a library card
        // drops two of the three buttons and the group becomes a third as wide.
        var corner = Actions
            .TransformToVisual(Art)
            .TransformPoint(new Windows.Foundation.Point(Actions.ActualWidth, Actions.ActualHeight));

        var (rest, hovered, borderless) = ProbeFrame();
        var (playRest, playHover) = ProbePlay();

        var probe = new CardHoverProbe(
            Card?.Title ?? "",
            PlayButton.Visibility == Visibility.Visible,
            WatchedButton.Visibility == Visibility.Visible,
            FavoriteButton.Visibility == Visibility.Visible,
            MoreButton.Visibility == Visibility.Visible,
            PlayButton.ActualWidth,
            middle.X - Art.ActualWidth / 2,
            middle.Y - Art.ActualHeight / 2,
            Art.ActualWidth,
            Art.ActualHeight,
            Art.ActualWidth - corner.X,
            Art.ActualHeight - corner.Y,
            Paints(WatchedButton) || Paints(FavoriteButton) || Paints(MoreButton),
            HostSurfaceIsTransparent(),
            _watch.Probe(),
            rest,
            hovered,
            playRest,
            playHover,
            _focus.Probe(),
            borderless);

        hover.Visibility = restore;
        UpdateLayout();

        return probe;
    }

    /// <summary>
    /// 自检：静止、指针和焦点三态都不画封面外圈，框线角色保持一致。
    /// 实际描边厚度与颜色分别读回，不把「颜色没变」当成「没有描边」。
    /// <para>
    /// 自检既没有指针也没有焦点，所以两个旗子是摆出来的 —— 而且是先摆再读，包括静止那一次：真有指针停在
    /// 这张卡上的时候（自检跑起来鼠标就在屏幕上某处），不摆的话读到的「静止」就是亮的。读完照原样放回去。
    /// </para>
    /// </summary>
    private (Windows.UI.Color Still, Windows.UI.Color Hover, bool Borderless) ProbeFrame()
    {
        var (hovered, focused) = (_hovered, _focused);

        (_hovered, _focused) = (false, false);
        Paint();
        var rest = Colour(Art.BorderBrush);
        var borderless = Art.BorderThickness == new Thickness(0);

        (_hovered, _focused) = (true, false);
        Paint();
        var hover = Colour(Art.BorderBrush);
        borderless &= Art.BorderThickness == new Thickness(0);
        (_hovered, _focused) = (false, true);
        Paint();
        borderless &= Art.BorderThickness == new Thickness(0);

        (_hovered, _focused) = (hovered, focused);
        Paint();

        return (rest, hover, borderless);
    }

    /// <summary>
    /// 自检：中间那颗播放键停着与指针压上去的底色，都是照实读回来的。
    /// <para>
    /// 停着那一档读按钮自己的 <c>Background</c>（样式给的那支灰）；指针那一档得问模板 —— 框架在
    /// <c>PointerOver</c> 里把底色画在模板根上，按钮自己的 <c>Background</c> 一个字都不变。切完照原样放回
    /// <c>Normal</c>，免得自检在屏上留下一颗亮着的键。
    /// </para>
    /// </summary>
    private (Windows.UI.Color Still, Windows.UI.Color Active) ProbePlay()
    {
        PlayButton.ApplyTemplate();
        var still = Colour(PlayButton.Background);
        try
        {
            var applied = VisualStateManager.GoToState(PlayButton, "PointerOver", false);
            var active = applied ? Colour(Presenter(PlayButton)?.Background) : default;
            return (still, active);
        }
        finally
        {
            VisualStateManager.GoToState(PlayButton, "Normal", false);
        }

        static ContentPresenter? Presenter(Button button)
        {
            return VisualTreeHelper.GetChildrenCount(button) > 0
                ? VisualTreeHelper.GetChild(button, 0) as ContentPresenter
                : null;
        }
    }

    /// <summary>
    /// 一支不是纯色的画刷（渐变、图片）在这里就是「没读到颜色」，而全透明的黑正好是自检要判红的东西。
    /// 亚克力报它的 <c>TintColor</c>：一张玻璃没有「一个颜色」，而这里问的是「这套主题的哪一档色写进去了」，
    /// 答法和 ThemeHost.ColorOf 对玻璃那一支一样（2026-11-08 播放键改成玻璃之后多出来的情况）。
    /// </summary>
    private static Windows.UI.Color Colour(Brush? brush) => brush switch
    {
        SolidColorBrush solid => solid.Color,
        AcrylicBrush acrylic => acrylic.TintColor,
        _ => default
    };

    /// <summary>
    /// 自检：whether one of the three corner buttons still fills itself in any of the states the pointer
    /// puts it through — 「仅保留白色的图标按钮」 with nothing behind the glyph.
    /// <para>
    /// The button's own <c>Background</c> answers only for the resting state; the other two are the
    /// template's, set from theme resources that a Style cannot reach and that this card overrides in the
    /// group's own <c>Resources</c> instead. So each state is switched on and the template root — which
    /// for Button *is* the ContentPresenter the states paint — is read back. Getting one of those key
    /// names wrong is silent, and its only symptom is the grey chip coming back under the pointer.
    /// </para>
    /// </summary>
    private static bool Paints(Button button)
    {
        if (button.BorderThickness is { Left: > 0 } or { Top: > 0 } or { Right: > 0 } or { Bottom: > 0 })
            return true;

        var painted = false;

        foreach (var state in new[] { "Normal", "PointerOver", "Pressed" })
        {
            VisualStateManager.GoToState(button, state, false);
            painted |= Filled(Root(button));
        }

        VisualStateManager.GoToState(button, "Normal", false);

        // The button's own brush as well, in case the template has no ContentPresenter to read.
        return painted || Filled(button.Background);

        static Brush? Root(Button button) => VisualTreeHelper.GetChildrenCount(button) > 0
            ? (VisualTreeHelper.GetChild(button, 0) as ContentPresenter)?.Background
            : null;

        // Transparent is a brush, and one that paints nothing; null is no brush at all.
        static bool Filled(Brush? brush) => brush is not null and not SolidColorBrush { Color.A: 0 };
    }

    private void OnPlayClicked(object sender, RoutedEventArgs e) => Raise(sender, CardAction.Play);

    public static string EpisodeStatus(bool current) => current ? UiText.Translate("正在查看") : string.Empty;

    public static string WatchedLabel(bool watched) => UiText.Translate(watched ? "标记为未观看" : "标记为已观看");

    public static string FavoriteLabel(bool favorite) => UiText.Translate(favorite ? "取消收藏" : "添加到收藏");

    private void OnWatchedClicked(object sender, RoutedEventArgs e) => Raise(sender, CardAction.Watched);

    private void OnFavoriteClicked(object sender, RoutedEventArgs e) => Raise(sender, CardAction.Favorite);

    private void EndStateFeedback()
    {
        _cardVisit++;
        // 首次交互前整个操作层尚未加载，换卡只需让旧回执失效。
        if (WatchedGlyphs is { } watched) GlyphPulse.Stop(watched);
        if (FavoriteGlyphs is { } favorite) GlyphPulse.Stop(favorite);
    }

    private Action? StateFeedback(CardAction action, CardItem card)
    {
        if (action is not (CardAction.Watched or CardAction.Favorite)) return null;
        var page = Up<Page>(this);
        // 续播项确认已看后将被移除或由下一集接手；不在等待 NextUp 的旧图标上再起一层动画。
        if (action == CardAction.Watched && !card.Watched
            && (page is LibraryPage { NavigationRequest: LibraryRequest { Row: HomeLayout.HomeRowTarget.Resume } }
                || page is HomePage home && home.ViewModel.Shelves.Any(shelf => shelf.HomeKey == HomeLayout.Resume && shelf.Cards.Contains(card))))
            return null;
        var visit = _cardVisit;
        var frame = page?.Frame;
        return () =>
        {
            if (visit != _cardVisit || !ReferenceEquals(Card, card) || !card.IsCurrent || card.IsSelecting
                || Hover?.Visibility != Visibility.Visible || XamlRoot is null) return;
            if (frame is not null && !ReferenceEquals(frame.Content, page)) return;
            // 大库滚动时不为每张海报预建两个缩放。只在确有回执时替换 WinUI 默认的单位矩阵。
            if (!HomeMotion.AnimationsEnabled) return;
            var glyphs = action == CardAction.Watched ? WatchedGlyphs : FavoriteGlyphs;
            if (glyphs.RenderTransform is MatrixTransform { Matrix.IsIdentity: true })
                glyphs.RenderTransform = new ScaleTransform();
            GlyphPulse.Play(glyphs);
        };
    }

    private void OnMoreClicked(object sender, RoutedEventArgs e) => Raise(sender, CardAction.More);

    /// <summary>
    /// 操作层上的点击不往卡片外面走。媒体库的 <c>ItemContainer</c> 在点击落在卡片上时会把条目
    /// 「调用」一次（打开详情或下一层），而按钮自己已经做完那件事了；Tapped 不吃掉的话，点「更多」
    /// 会在菜单旁边同时打开这一项的页面。
    /// </summary>
    private void OnActionTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    /// <summary>
    /// Nothing here has to mark the press handled: ButtonBase already claims the pointer events it acts
    /// on, so the ItemContainer in a library grid and the wrapping Button on the home page never see the
    /// press as an invoke and never start playing an item the user was only marking watched.
    /// </summary>
    private void Raise(object sender, CardAction action)
    {
        if (IsRemoving || Card is not { } card || card.IsSelecting || sender is not FrameworkElement anchor) return;

        // 详情这一下是从悬停面板里出发的：面板收起之后，那枚徽标和片名要从原位飞进详情页。
        // 位置只有在面板还开着时才量得到，所以先量，再让 SuppressHoverDwell 把它收掉。
        _previewHeading = action == CardAction.Details && _previewOpen && _preview is not null && _previewHost is not null
            && HomeMotion.ConnectedAnimationsEnabled
            ? _preview.CaptureHeading(_previewHost.HorizontalOffset, _previewHost.VerticalOffset, card.Item)
            : null;

        // 面板上的播放键按下去之后，这块预览就该退场：接下来起播、换页，它没有留下来的理由。
        SuppressHoverDwell();
        AnimateCard();
        ActionRequested?.Invoke(this, new CardActionEventArgs(action, anchor) { Confirmed = StateFeedback(action, card) });
    }
}
