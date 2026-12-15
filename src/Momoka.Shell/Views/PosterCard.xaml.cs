using Microsoft.UI;
using Microsoft.UI.Dispatching;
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
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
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

/// <summary>需求 6：which of the card's hover buttons was pressed.</summary>
public enum CardAction
{
    /// <summary>
    /// Starts the item straight away. In the middle of the artwork, where the eye already is, because
    /// the card body itself opens the detail page (「把播放按钮移动到媒体封面的中心」).
    /// </summary>
    Play,
    Watched,
    Favorite,
    More,
    Details
}

/// <summary>
/// What <see cref="PosterCard.ActionRequested"/> carries. The card itself is not in here: the sender is
/// the <see cref="PosterCard"/>, whose <see cref="PosterCard.Card"/> is the only copy that is certain
/// to be the one on screen after a container has been recycled.
/// </summary>
public sealed class CardActionEventArgs(CardAction action, FrameworkElement anchor) : EventArgs
{
    public CardAction Action { get; } = action;

    /// <summary>The button that was pressed, so 更多 opens its menu at the button and not at the card.</summary>
    public FrameworkElement Anchor { get; } = anchor;

    /// <summary>只随本次按钮写入传递。菜单与共享状态的其他副本没有这份回执。</summary>
    internal Action? Confirmed { get; init; }
}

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

    /// <summary>
    /// 「鼠标移出窗口后不会自动恢复」：the pointer's departure, checked against the OS rather than taken from
    /// the exit event alone. See <see cref="HoverWatch"/> for why the event is not enough.
    /// </summary>
    private readonly HoverWatch _watch;

    /// <summary>键盘焦点那一半，见 <see cref="FocusWatch"/>。</summary>
    private readonly FocusWatch _focus;

    /// <summary>
    /// 「用户此刻在这张卡上」的两个来源：指针停在这张卡上、或者键盘焦点落在它身上。分成两个旗子而不是一个
    /// bool：两者会同时成立，也会一前一后地走，谁都不能替对方回答 —— 用同一个 bool 的话，点了悬浮层里的按钮
    /// 再把指针移开，焦点还在这张卡上，封面却会退回去。
    /// </summary>
    private bool _hovered;

    private bool _focused;

    private bool _pressed;
    private Storyboard? _motion;
    private readonly ImageArrivalFade _posterArrival;

    /// <summary>
    /// 用户令（2026-11-14）：鼠标在封面上连续静止半秒才放大并展开预览；移动重计，离开或按下取消。
    /// Gallery 6de91fe 的 XamlCompInterop / ToolTip 样例没有静止计时，保留现有动画，单独守住触发条件。
    /// </summary>
    private readonly PosterHoverDwell _hoverDwell = new();

    /// <summary>
    /// 卡片与面板之间那一点空隙的宽限：指针从卡片跨到面板上时先经过一小段谁都不属于的地方，
    /// 太短会在半路把面板收掉，太长又像卡住。收起动画本身还要 120 毫秒，两者不叠加。
    /// </summary>
    /// <summary>
    /// 指针停在卡片上时整卡抬起的幅度。参考 WinUI Gallery 的悬停缩放（<c>Samples/XamlCompInterop</c>，
    /// 固定提交 6de91fe）：那份示例把 Scale 从 1 弹到 1.5，但那是单颗按钮的尺度；卡片在货架和网格里
    /// 挨着邻居，取 1.03 —— 一张 208 宽的卡每边只多出三四个像素，不碰邻卡也不改布局步长。
    /// </summary>
    private const double HoverScale = 1.03;

    /// <summary>
    /// 撑开之后那块预览的宽，以及窗口太窄时允许缩到的下限。400 是照商店那块与卡片的比例定的：
    /// 预览比一张竖版海报宽两倍出头，压住左右各一张卡，不至于横跨整条货架。
    /// </summary>
    private const double PreviewWidth = 400;
    private const double PreviewMinWidth = 300;

    /// <summary>面板离窗口左右两边至少留这么多，别贴着边。</summary>
    private const double PreviewMargin = 12;

    /// <summary>静止计时。只在鼠标停在封面上时跑；半秒到了才去建面板。</summary>
    private DispatcherQueueTimer? _hoverDwellTimer;

    /// <summary>离开卡片之后到真正收起之间的宽限，指针进面板或回到卡片就取消。</summary>
    private PreviewCloseDelay? _previewClose;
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

    /// <summary>指针此刻在面板上。宽限到点时它也算「别收」—— 用户正读着那一块。</summary>
    private bool _previewHovered;

    internal bool PosterArrivalRunning => _posterArrival.IsRunning;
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
        return () =>
        {
            active = false;
            Poster.UnregisterPropertyChangedCallback(Image.SourceProperty, token);
            if (ReferenceEquals(Card, card) && ReferenceEquals(Poster.Source, picture)) Poster.Source = card?.Poster;
            _posterArrival.Stop();
        };
    }

    /// <summary>删除确认后的离场动画；<see cref="ResetRemoval"/> 或换卡时停掉。</summary>
    private Storyboard? _removal;

    /// <summary>离场动画落定的信号。停掉动画也要兑现，等它的页面才不会一直等着。</summary>
    private TaskCompletionSource<bool>? _removalDone;

    public PosterCard()
    {
        InitializeComponent();

        _watch = new HoverWatch(Root, up =>
        {
            _hovered = up;
            if (!up) _pressed = false;

            // 操作按钮立即显示，放大另等鼠标静止半秒。收起留宽限，好让指针从卡片走到面板上。
            if (up)
            {
                CancelPreviewClose();
            }
            else
            {
                CancelHoverDwell();
                if (!TryReadCoverPointer(out _)) _hoverDwell.Reset();
                SchedulePreviewClose();
            }
            AnimateCard();
        });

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
        _ = new AnimatedPoster(Poster, _posterArrival);
        ArtContent.SizeChanged += (_, _) => ClipArtToPosterCorners();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // ItemsView 在 Measure 中换卡时，WinUI 可能拒绝 UnloadObject。每层按需创建一次，
    // 换卡后收起不用的层并让绑定清空图源，避免隐藏的动图继续占用解码资源。
    private void UpdateArtworkLayers(CardItem? item)
    {
        ShowLayer(WideBackground, nameof(WideBackground), item?.FnNasWide == true);
        ShowLayer(FolderTiles, nameof(FolderTiles), item?.FolderCollage == true);
        ShowLayer(LibraryTiles, nameof(LibraryTiles), item?.LibraryWall == true);

        void ShowLayer(Grid? layer, string name, bool show)
        {
            if (show) layer ??= (Grid)FindName(name);
            if (layer is not null) layer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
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
        card.EndStateFeedback();

        // 接手新卡：从这一刻起，这张卡的图归这个容器管（见 CardItem.ClaimCard）。
        (args.NewValue as CardItem)?.ClaimCard(card);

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
        card.ClosePreview(immediately: true);
        card.CancelHoverDwell();
        card._watch.Leave();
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
        _live = true;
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
        // 所以「真离树没有」不听它的，按 XamlRoot 现问一遍：还在树上就是幻影，这一声整个不理 —— 对着一张
        // 看得到的卡放掉图、摘掉监听，它就永远停在灰占位上。真离了树（XamlRoot 没了）才走原来那一套；
        // 「容器真的换卡了」另有权威的一句，在 OnCardChanged。
        _live = XamlRoot is not null;
        if (_live) return;

        EndStateFeedback();
        Card?.ReleasePoster(this);

        // A recycled container must not come back with the buttons already up: the pointer that revealed
        // them is nowhere near wherever this container is reused.
        CancelHoverDwell();
        ClosePreview(immediately: true);
        _watch.Leave();
        _hovered = false;
        _focus.Detach();
        ResetMotion();
    }

    // 折叠的四个按钮只在这张卡第一次交互时创建。之后留给回收容器，绑定继续跟随 Card。
    internal Grid EnsureActionLayer()
    {
        var hover = Hover ?? FindName(nameof(Hover)) as Grid;
        return hover ?? throw new InvalidOperationException("海报操作层未能按需创建");
    }

    /// <summary>
    /// 卡片、图片和操作层共享同一段短动画。中途换向从当前值继续，离开时立即停止命中，避免透明按钮拦住点击。
    /// 动画不写宽高和 Margin，虚拟化和横向滚动仍使用原来的卡片尺寸。
    /// <para>
    /// 指针停在卡上时整卡抬到 <see cref="HoverScale"/>，参考 WinUI Gallery 的悬停缩放
    /// （<c>WinUIGallery/Samples/XamlCompInterop/XamlCompInteropPage.xaml.cs</c>，固定提交 6de91fe）。
    /// 那一份用 <c>CreateSpringVector3Animation</c> 直接驱动元素的 Scale；这里不取 Composition 的
    /// visual Scale —— <see cref="HomeMotion"/> 记着 2026-09-16 那次事故：对框架同时也在调 Scale 的元素
    /// 取 visual 并起动画，渲染遍会抛「Calling Scale API is not allowed」把进程带走。弹簧只借它的手感：
    /// 抬起那一下用 <c>BackEase</c> 在终点前过冲一点再落定，其余仍走 <see cref="CardMotion"/>。
    /// </para>
    /// </summary>
    private void AnimateCard()
    {
        var enabled = HomeMotion.AnimationsEnabled;
        // 预览面板开着也算「这张卡正被看着」：指针移到面板上时卡片不退回静止，否则那一对读起来像
        // 两块无关的东西。操作层仍只跟指针走 —— 指针不在卡片上时那几颗按钮按不到，就不该留在屏上。
        // 焦点来源可能在同一按钮上改变而没有新的 GotFocus；每次动画都核对当前实际焦点。
        var keyboardFocused = XamlRoot is { } root
            && FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard } focusedControl
            && (_focused || IsDescendantOf(focusedControl, Root));
        var actionsVisible = _hovered || keyboardFocused;
        var active = _hoverDwell.IsReady || keyboardFocused || _previewOpen;
        // 指针在卡上（或预览面板还开着）整卡抬起一档；键盘焦点只推近封面，不让 Tab 扫过时整排卡片跟着跳。
        // 1.03 只让描边向外多出三四个像素，外层按钮和滚动视口仍按布局尺寸裁剪。
        var lifted = _hoverDwell.IsReady || _previewOpen;
        var hover = Hover;
        if (hover is null && !actionsVisible && !_pressed && !lifted) return;
        hover ??= EnsureActionLayer();
        var from = (CardMotion.ScaleX, PosterMotion.ScaleX,
            hover.Opacity, HoverShade.Opacity, PlayMotion.ScaleX);
        _motion?.Stop();
        _motion = null;

        var scale = enabled && _pressed ? 0.985 : lifted ? HoverScale : 1;
        var zoom = enabled && active ? 1.045 : 1;
        var opacity = actionsVisible ? 1 : 0;
        var shade = actionsVisible || _previewOpen ? 0.78 : 0;
        var play = enabled && !actionsVisible ? 0.92 : 1;

        hover.IsHitTestVisible = _hovered;
        if (actionsVisible) hover.Visibility = Visibility.Visible;

        void Settle()
        {
            CardMotion.ScaleX = CardMotion.ScaleY = scale;
            PosterMotion.ScaleX = PosterMotion.ScaleY = zoom;
            hover.Opacity = opacity;
            HoverShade.Opacity = shade;
            PlayMotion.ScaleX = PlayMotion.ScaleY = play;
            if (!actionsVisible) hover.Visibility = Visibility.Collapsed;
        }

        static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
        {
            for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
                if (ReferenceEquals(current, ancestor)) return true;
            return false;
        }

        // 初次挂焦点监听、回收时重复 Leave 都会要求静止。保留命中与显隐收尾，跳过八条空动画。
        // WinUI 部分变换属性按单精度存储，按实际绘制精度比较两个轴，正在变化的值仍从当前帧接续。
        if (!_live || XamlRoot is null || !enabled
            || (float)from.Item1 == (float)scale && (float)CardMotion.ScaleY == (float)scale
            && (float)from.Item2 == (float)zoom && (float)PosterMotion.ScaleY == (float)zoom
            && from.Item3 == opacity && (float)from.Item4 == (float)shade
            && (float)from.Item5 == (float)play && (float)PlayMotion.ScaleY == (float)play)
        {
            Settle();
            return;
        }

        var board = new Storyboard();
        var duration = _pressed ? 90 : _hovered ? 240 : 180;
        // 抬起那一下借用弹簧的手感：BackEase 在终点前过冲一点再落定（Gallery 的
        // CreateSpringVector3Animation 做的就是这件事，只是它在合成线程上一直弹到静止）；
        // 缩回去和按下去仍是一次 EaseOut，免得离场时先缩过头再弹回来。
        var spring = scale > from.Item1 ? new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut } : null;
        board.AddDouble(CardMotion, "ScaleX", from.Item1, scale, duration, spring);
        board.AddDouble(CardMotion, "ScaleY", from.Item1, scale, duration, spring);
        board.AddDouble(PosterMotion, "ScaleX", from.Item2, zoom, duration);
        board.AddDouble(PosterMotion, "ScaleY", from.Item2, zoom, duration);
        board.AddDouble(hover, "Opacity", from.Item3, opacity, duration);
        board.AddDouble(HoverShade, "Opacity", from.Item4, shade, duration);
        board.AddDouble(PlayMotion, "ScaleX", from.Item5, play, duration);
        board.AddDouble(PlayMotion, "ScaleY", from.Item5, play, duration);
        _motion = board;
        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_motion, board)) return;
            Settle();
            board.Stop();
            _motion = null;
        };
        board.Begin();
    }

    /// <summary>
    /// 关联动画返回的落点必须是卡片的静止几何。指针还停在刚点过的卡上时，整卡 1.045、
    /// 图片推近那一层和 BackEase 的过冲都还在，平台按放大态算终点；指针一动卡片缩回 1，
    /// 封面就跟着缩一下。这里只停这段动画、把两层缩放归 1，不动 _hovered —— 指针确实还在卡上，
    /// 操作层该留着。
    /// </summary>
    internal void SettleForConnectedReturn()
    {
        _motion?.Stop();
        _motion = null;
        CardMotion.ScaleX = CardMotion.ScaleY = 1;
        PosterMotion.ScaleX = PosterMotion.ScaleY = 1;
    }

    private void ResetMotion()
    {
        CancelHoverDwell();
        _hoverDwell.Reset();
        _motion?.Stop();
        _motion = null;
        ResetRemoval();
        _hovered = _pressed = false;
        CardMotion.ScaleX = CardMotion.ScaleY = 1;
        PosterMotion.ScaleX = PosterMotion.ScaleY = 1;
        HoverShade.Opacity = 0;
        if (Hover is not null)
        {
            PlayMotion.ScaleX = PlayMotion.ScaleY = 0.92;
            Hover.Opacity = 0;
            Hover.Visibility = Visibility.Collapsed;
            Hover.IsHitTestVisible = false;
        }
        Paint();
        // 续播重读可能复用仍有键盘焦点的宿主。换卡不会再触发 GotFocus，按当前焦点恢复操作层。
        if (Card is not null && _focused && _focus.HostControl?.FocusState == FocusState.Keyboard) AnimateCard();
    }

    /// <summary>
    /// 删除确认之后的离场：淡出并向内收半步，给「这一张已经没了」一个看得见的落点。页面等它落定才把卡从
    /// 集合里摘掉 —— 先摘再动的话，那一格是凭空消失的（用户令 2026-11-03：删除要有统一的 UI 反馈）。
    /// <para>
    /// 只动不透明度和 <see cref="CardMotion"/> 的缩放／位移，不碰宽高与 Margin：横向带子按布局尺寸摆放，
    /// 改布局的属性在这里既贵、又会让相邻卡片跳一格。
    /// </para>
    /// </summary>
    internal Task PlayRemovalAsync()
    {
        CancelHoverDwell();
        _motion?.Stop();
        _motion = null;
        _removal?.Stop();
        _removal = null;
        _hovered = _pressed = false;
        if (Hover is not null) Hover.IsHitTestVisible = false;

        if (!_live || XamlRoot is null || !HomeMotion.AnimationsEnabled) return Task.CompletedTask;

        var completion = new TaskCompletionSource<bool>();
        var board = new Storyboard();
        const int duration = 190;
        board.AddDouble(Root, "Opacity", Root.Opacity, 0, duration, new CubicEase { EasingMode = EasingMode.EaseIn });
        board.AddDouble(CardMotion, "ScaleX", CardMotion.ScaleX, 0.92, duration);
        board.AddDouble(CardMotion, "ScaleY", CardMotion.ScaleY, 0.92, duration);
        board.AddDouble(CardMotion, "TranslateY", CardMotion.TranslateY, -8, duration);

        _removal = board;
        _removalDone = completion;
        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_removal, board)) return;

            // 不在这里 Stop：Completed 之后 Storyboard 还按 HoldEnd 握着终值，Stop 会把不透明度、
            // 缩放一并弹回 1，等页面接上来的那一拍屏上会闪一下完整的卡。真正的复位在 ResetRemoval。
            _removalDone = null;
            completion.TrySetResult(true);
        };
        board.Begin();
        return completion.Task;
    }

    /// <summary>
    /// 把离场动画留下的状态还原。容器是回收着用的：不还原的话，下一张绑上来的卡会带着透明的底和缩过的
    /// 尺寸出现，而屏幕上看着像「这张卡没图」。
    /// </summary>
    internal void ResetRemoval()
    {
        _removal?.Stop();
        _removal = null;
        _removalDone?.TrySetResult(true);
        _removalDone = null;
        Root.Opacity = 1;
        CardMotion.ScaleX = CardMotion.ScaleY = 1;
        CardMotion.TranslateY = 0;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed) return;

        // 按下去这一下不是「看」，是「用」：预览立刻退场，别挡着接下来要打开的页面或菜单。
        SuppressHoverDwell();
        NavigationTiming.Press("card");
        _pressed = true;
        AnimateCard();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        AnimateCard();
    }

    /// <summary>
    /// 封面那圈线：文件夹卡换自己那一张皮，其余一律是词表里的静止档。
    /// <para>
    /// 2026-10-27 用户令「去掉主页所有封面四周绿色的框」之后，指针和键盘焦点都不再换框线：悬停由封面推近、
    /// 压暗和那层按钮说，键盘焦点由外层按钮自己的中性焦点环说。所以这里只剩「是不是文件夹」一个判断，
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
        if (XamlRoot is null) return;
        // 缓存返回和翻档会复用已绑定的卡；重新认领后，旧模板的迟到释放不能清掉当前封面。
        Card?.ClaimCard(this);
        Begin();
    }

    /// <summary>图片请求由卡片观察异常，不阻塞容器布局。</summary>
    private void Begin()
    {
        // 初次赋卡可能早于挂入页面；Loaded 会重试。回收幻影仍有 XamlRoot，不能用 _live 拦它。
        if (XamlRoot is null) return;
        _ = Card?.EnsurePosterAsync(BrowsePresentation.WaitForImagesAsync(this));
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _watch.Enter();
        OnPointerMoved(sender, e);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        _watch.Enter();
        if (_pressed || _previewOpen || _hoverDwell.IsReady) return;

        // Root 还包含标题区；只在 Art 封面范围内等。使用物理屏幕坐标，不把布局/缩放误认成鼠标移动。
        if (!_live || !TryReadCoverPointer(out var position))
        {
            CancelHoverDwell();
            _hoverDwell.Reset();
            return;
        }
        if (_hoverDwell.Observe(position.X, position.Y, Environment.TickCount64)) StartHoverDwellTimer();
    }

    private bool TryReadCoverPointer(out (int X, int Y) position)
    {
        position = default;
        if (XamlRoot is not { Content: UIElement content } root || Art.ActualWidth <= 0 || Art.ActualHeight <= 0)
            return false;
        if (!Native.GetCursorPos(out var cursor)) return false;
        position = (cursor.X, cursor.Y);
        var id = root.ContentIslandEnvironment?.AppWindowId;
        var handle = id is { } window ? Win32Interop.GetWindowFromWindowId(window) : IntPtr.Zero;
        if (handle == IntPtr.Zero || root.RasterizationScale <= 0 || !Native.ScreenToClient(handle, ref cursor))
            return false;
        var bounds = Art.TransformToVisual(content).TransformBounds(new Rect(0, 0, Art.ActualWidth, Art.ActualHeight));
        return bounds.Contains(new Point(cursor.X / root.RasterizationScale, cursor.Y / root.RasterizationScale));
    }

    /// <summary>
    /// Hides the hover buttons, but only once the pointer has really left the card.
    /// <para>
    /// PointerExited bubbles, so stepping off one of the buttons raises it here too, and a click's
    /// pointer capture raises it without the pointer having moved at all. Either would flicker the
    /// buttons out from under the one being pressed. Where the pointer actually is settles it.
    /// </para>
    /// <para>
    /// And where the event <em>says</em> the pointer is cannot settle it on its own: a pointer that leaves
    /// the window from over the card reports the last position inside it, so this returns and no further
    /// exit ever comes. <see cref="HoverWatch"/> is the net under that — this is only the fast path.
    /// </para>
    /// </summary>
    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root).Position;

        if (point.X >= 0 && point.Y >= 0 && point.X < Root.ActualWidth && point.Y < Root.ActualHeight)
            return;

        _watch.Leave();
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

    private void StartHoverDwellTimer()
    {
        if (_hoverDwellTimer is null)
        {
            _hoverDwellTimer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (_hoverDwellTimer is null) return;
            _hoverDwellTimer.IsRepeating = false;
            _hoverDwellTimer.Tick += OnHoverDwellTick;
        }
        _hoverDwellTimer.Stop();
        _hoverDwellTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _hoverDwell.RemainingMilliseconds(Environment.TickCount64)));
        _hoverDwellTimer.Start();
    }

    private void CancelHoverDwell()
    {
        _hoverDwellTimer?.Stop();
        _hoverDwell.Cancel();
    }

    private void SuppressHoverDwell()
    {
        _hoverDwellTimer?.Stop();
        _hoverDwell.Suppress();
        ClosePreview(immediately: true);
    }

    private void OnHoverDwellTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (!_hoverDwell.IsPending) return;
        // 到点再问系统位置；事件还没送到时的移动、移出和弹窗同样不能触发。
        if (!_hovered || !_live || _pressed || AnotherPopupOpen() || !TryReadCoverPointer(out var position))
        {
            CancelHoverDwell();
            return;
        }
        var now = Environment.TickCount64;
        _hoverDwell.Observe(position.X, position.Y, now);
        if (!_hoverDwell.TryComplete(now))
        {
            StartHoverDwellTimer();
            return;
        }
        AnimateCard();
        _ = OpenPreviewAfterDetailsAsync();
    }

    /// <summary>
    /// 摆面板之前先补读预览资料：媒体库列表按显示设置只点名标题与年份，而面板的高度在
    /// <see cref="CardPreview.Prepare"/> 那一拍就定死了 —— 评分、题材和概要若是打开之后才长出来，
    /// 封面视口会跟着挪位。补读失败或超时就照现有资料打开，不能为了资料把预览拦住。
    /// </summary>
    private async Task OpenPreviewAfterDetailsAsync()
    {
        if (Card is not { } card || !PreviewEligible() || AnotherPopupOpen()) return;

        try
        {
            // 资料是锦上添花：服务器慢或没回应时最多等一秒，不能把预览本身拦住。
            await EnsurePreviewDetailsAsync(card, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            Log.Debug("封面预览", $"预览资料补读超时（{card.Title}），先按列表资料打开");
        }
        catch (Exception error)
        {
            Log.Debug("封面预览", $"预览资料补读失败（{card.Title}）：{error.Message}");
        }

        // 补读期间指针可能已经离开、换了卡或另一块浮层开了。
        if (!_hovered || !_hoverDwell.IsReady || !ReferenceEquals(Card, card) || _previewOpen
            || !PreviewEligible() || AnotherPopupOpen()) return;
        OpenPreview();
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
        if (_previewOpen || !PreviewEligible() || AnotherPopupOpen()) return;

        if (_previewHost is null)
        {
            _preview = new CardPreview();
            _previewWatch = new HoverWatch(_preview, hovered =>
            {
                _previewHovered = hovered;
                if (hovered) CancelPreviewClose();
                else SchedulePreviewClose();
            });
            _preview.PointerEntered += OnPreviewPointerEntered;
            _preview.PointerExited += OnPreviewPointerExited;
            _preview.PlayRequested += (_, _) => Raise(_preview.PlayAnchor, CardAction.Play);
            _preview.DetailsRequested += (_, _) => Raise(_preview.DetailsAnchor, CardAction.Details);

            _previewHost = new Popup
            {
                // 面板里有播放键，按项目约定（CLAUDE.md「弹窗」）点外面就该收起；点到的若是另一张卡，
                // 那一下本来也是导航，两件事不冲突。
                IsLightDismissEnabled = true,
                ShouldConstrainToRootBounds = true,
                Child = _preview,

                // 代码里新建的 Popup 不在任何页面自己的 XAML 树里，XamlRoot 得点名给 —— 不给的话 IsOpen
                // 只是把它记成「想开」，屏上什么都不出来。要在挂进树之前给：挂进去之后再设会抛。
                XamlRoot = XamlRoot,
            };
            _previewHost.Closed += (_, _) =>
            {
                // Closed 可以晚于同一 Popup 的重开投递，不让旧事件收掉新面板。
                if (_previewHost.IsOpen) return;
                ClosePreview(immediately: true);
            };
            // Popup不放进正在缩放的Root：693f472 Popup.cpp会把祖先变换乘进偏移。
            // 独立popup仍以同一XamlRoot定位，宽高和焦点/点外关闭保持原生语义。
        }

        var content = (UIElement)XamlRoot!.Content;
        var rootWidth = content is FrameworkElement page ? page.ActualWidth : 0;
        var rootHeight = content is FrameworkElement frame ? frame.ActualHeight : 0;
        // 音乐专辑的封面是正方形，面板比影视窄一档；宽窗口不给它继续长高。
        var preferredWidth = Card?.Item.Type == EmbyItemType.MusicAlbum
            ? CardPreviewPlacement.AlbumPreviewWidth : PreviewWidth;
        var width = Math.Min(preferredWidth, Math.Max(PreviewMinWidth, rootWidth - (PreviewMargin * 2)));

        // Popup 偏移使用窗口坐标，居中与动画起点都使用不含标题的真实封面矩形。
        var origin = Root.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, 0));
        var art = Art.TransformToVisual(content).TransformBounds(new Windows.Foundation.Rect(0, 0, Art.ActualWidth, Art.ActualHeight));

        _preview!.SetSize(width);
        // 短内容仍保留足够的预览高度。
        _preview.MinHeight = Math.Max(Root.ActualHeight, 0);
        _preview.Show(Card!);

        // 量一遍才知道面板多高：影视图是固定的 2:1，专辑是 1:1 正方形；字有几行却不一定
        // （简介两行封顶，续播那块时有时无）。
        _preview.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        var height = _preview.DesiredSize.Height;

        _preview.IsHitTestVisible = true;
        _previewHost!.HorizontalOffset = CardPreviewPlacement.Horizontal(
            art.Left, art.Width, width, rootWidth, PreviewMargin) + art.Left;
        _previewHost.VerticalOffset = CardPreviewPlacement.Vertical(
            art.Top, art.Height, height, rootHeight, PreviewMargin) + art.Top;
        // Popup 接入活动视觉树后才可测量图片 Canvas；关闭时它的布局处于暂停状态。
        _previewHost.IsOpen = true;
        _preview.Prepare(new Windows.Foundation.Rect(
            art.Left - _previewHost.HorizontalOffset,
            art.Top - _previewHost.VerticalOffset, art.Width, art.Height), height);
        _previewOpen = true;

        // 原封面边框与图片撑开，内容只通过裁剪显露，文字不拉伸。
        _preview.PlayEnter();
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
        if (Card is not { } card || card.HomeLibraryCoverPreset is not null || card.IsSubscriptionLibrary) return;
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
        if (card.HomeLibraryCoverPreset is not null || card.IsSubscriptionLibrary) return;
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
                TrailerDiagnostics.Failed(stage, error, card.Scope?.Connection.ServerKind);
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
        if (card.HomeLibraryCoverPreset is not null || card.IsSubscriptionLibrary) return card.Item;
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

    /// <summary>指针离开卡片：给一小段宽限再收，好让指针跨到面板上。</summary>
    private void SchedulePreviewClose()
    {
        if (!_previewOpen) return;
        (_previewClose ??= new PreviewCloseDelay(() => ClosePreview(), () => _hovered || _previewHovered)).Schedule();
    }

    private void CancelPreviewClose() => _previewClose?.Cancel();

    private void OnPreviewPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _previewWatch?.Enter();
    }

    private void OnPreviewPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_preview is { } preview)
        {
            var point = e.GetCurrentPoint(preview).Position;
            if (point.X >= 0 && point.Y >= 0 && point.X < preview.ActualWidth && point.Y < preview.ActualHeight) return;
        }
        _previewWatch?.Leave();
    }

    /// <summary>
    /// 收起面板。面板是回收着用的：先停计时与滚动监听，再让动画把它带走；卡片自己按原来的节奏退回静止。
    /// </summary>
    private void ClosePreview(bool immediately = false)
    {
        CancelPreviewClose();
        if (!_previewOpen) return;

        Log.Debug("封面预览", $"收起「{Card?.Title}」：immediate={immediately}");
        _previewOpen = false;
        _previewWatch?.Leave();
        _previewHovered = false;
        _previewArtwork?.Cancel();
        _previewTrailer?.Cancel();
        UnwatchPreviewScroll();
        AnimateCard();

        if (_preview is null || _previewHost is null) return;

        // 收回的那一百多毫秒里别再挡住底下的卡片：指针可能已经落到邻居上了。
        _preview.IsHitTestVisible = false;

        if (immediately || !HomeMotion.AnimationsEnabled)
        {
            _previewHost.IsOpen = false;
            _preview.Reset();
            return;
        }

        _preview.PlayExit(() =>
        {
            // 收起途中又被打开：这一次的落点作废，别把新打开的面板关掉。
            if (_previewOpen) return;

            _previewHost!.IsOpen = false;
            _preview!.Reset();
        });
    }

    /// <summary>
    /// 盯住卡片所在的那几条滚动：面板是照打开那一刻的卡片位置摆的，内容一动两者就错位。
    /// 卡片在横向货架里、货架又在页面的纵向滚动里，两条都要盯。
    /// </summary>
    private void WatchPreviewScroll()
        => (_previewScrollWatch ??= new PreviewScrollWatch(this, () => ClosePreview(immediately: true))).Watch();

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
        if (Card is not { } card || card.IsSelecting || sender is not FrameworkElement anchor) return;

        // 详情这一下是从悬停面板里出发的：面板收起之后，那枚徽标和片名要从原位飞进详情页。
        // 位置只有在面板还开着时才量得到，所以先量，再让 SuppressHoverDwell 把它收掉。
        _previewHeading = action == CardAction.Details && _previewOpen && _preview is not null && _previewHost is not null
            ? _preview.CaptureHeading(_previewHost.HorizontalOffset, _previewHost.VerticalOffset, card.Item)
            : null;

        // 面板上的播放键按下去之后，这块预览就该退场：接下来起播、换页，它没有留下来的理由。
        SuppressHoverDwell();
        AnimateCard();
        ActionRequested?.Invoke(this, new CardActionEventArgs(action, anchor) { Confirmed = StateFeedback(action, card) });
    }
}
