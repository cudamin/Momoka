using System.ComponentModel;
using Microsoft.UI.Input;
using Momoka.Infrastructure;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionPoster : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(nameof(Card),
        typeof(MoviePilotSubscriptionCard), typeof(MoviePilotSubscriptionPoster), new PropertyMetadata(null, OnCardChanged));

    /// <summary>
    /// 悬停、滚动闸门、500ms 静止计时、右下角更多按钮抑制与预览宽限全部委托无 UI 依赖的
    /// <see cref="CoverHoverSession"/>；本类只把 WinUI 指针事件转交给会话并执行其显隐、落定与预览指令。
    /// </summary>
    private readonly WinUiCoverHoverHost _hoverHost;
    private readonly CoverHoverSession _hover;
    private Popup? _previewHost;
    private CardPreview? _preview;
    private HoverWatch? _previewWatch;
    private PreviewScrollWatch? _previewScrollWatch;
    private bool _previewOpen;

    private Storyboard? _motion;
    private MoviePilotSubscriptionCard? _observedCard;
    private MoviePilotSubscriptionCard? _requestedCard;
    private bool _live;
    private bool _hovered;
    private bool _focused;
    private bool _pressed;
    private const double HoverShadeOpacity = 0.78;

    public MoviePilotSubscriptionPoster()
    {
        InitializeComponent();
        _hoverHost = new WinUiCoverHoverHost(
            Root,
            applyHoverVisual: OnHoverVisual,
            requestOpenPreview: OpenPreview,
            requestClosePreview: ClosePreview,
            canOpenPreview: () => _live && Card is not null,
            isLive: () => _live && Card is not null,
            isAnotherPopupOpen: () => AnotherPopupOpen(),
            isPointerOverActionButton: PointerOnMoreButton);
        _hover = new CoverHoverSession(_hoverHost, supportsPreview: true);
        _hoverHost.Bind(_hover);
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        Root.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        Loaded += (_, _) => { _live = true; _hover.ResetForCardChange(); ObserveCard(Card); RequestPoster(); };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is not null) return;
            _live = false; _requestedCard = null; ObserveCard(null);
            _hover.Detach();
            ResetMotion();
        };
    }

    public MoviePilotSubscriptionCard? Card
    {
        get => (MoviePilotSubscriptionCard?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }
    public event EventHandler? OpenRequested;
    public event EventHandler? MenuRequested;
    public event EventHandler? PosterRequested;

    /// <summary>预览面板打开后向宿主取那张横版背景图；宿主读不到就留着手上的海报。</summary>
    public event EventHandler? PreviewRequested;

    /// <summary>点预览面板正文：进这条订阅的详情页（不是封面本身的编辑入口）。</summary>
    public event EventHandler? DetailsRequested;

    /// <summary>点预览面板右上角「编辑订阅」：先收起面板，再交给宿主打开编辑窗口。</summary>
    public event EventHandler? EditRequested;
    internal FrameworkElement MenuAnchor => SubscriptionMore.Visibility == Visibility.Visible ? SubscriptionMore : SubscriptionCover;
    /// <summary>封面图片的缩放倍数。2026-12-18 用户令去掉悬停放大后恒为 1，保留读数供探针核对没有回潮。</summary>
    internal double Zoom => (Picture.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
    internal void SetHovered(bool value) => OnHoverVisual(value, snapOverlay: false);

    private static void OnCardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var poster = (MoviePilotSubscriptionPoster)sender;
        poster.ResetMotion();
        poster.ObserveCard(poster.Card);
        poster.RequestPoster();
    }

    private void ObserveCard(MoviePilotSubscriptionCard? card)
    {
        if (ReferenceEquals(card, _observedCard)) return;
        if (_observedCard is not null) _observedCard.PropertyChanged -= OnCardUpdated;
        _observedCard = card;
        if (card is not null) card.PropertyChanged += OnCardUpdated;
    }

    private void OnCardUpdated(object? sender, PropertyChangedEventArgs args)
    {
        // Update 的统一通知发生在新订阅快照赋值之后；清图和解码完成都不触发重试。
        if (string.IsNullOrEmpty(args.PropertyName))
        {
            RequestPoster(refresh: true);
            if (_previewOpen && Card is { } current) _preview?.ShowSubscription(current);
        }
        if (_previewOpen && args.PropertyName == nameof(MoviePilotSubscriptionCard.Backdrop) && Card?.Backdrop is { } backdrop)
            _preview?.SetArtwork(backdrop);
        if (_previewOpen && args.PropertyName == nameof(MoviePilotSubscriptionCard.Poster))
            _preview?.SetSubscriptionPoster(Card?.Poster);
    }

    private void RequestPoster(bool refresh = false)
    {
        if (PosterRequested is null || Card is null || !refresh && ReferenceEquals(Card, _requestedCard)) return;
        _requestedCard = Card;
        PosterRequested.Invoke(this, EventArgs.Empty);
    }

    private void OnOpen(object sender, RoutedEventArgs args) => OpenRequested?.Invoke(this, EventArgs.Empty);
    private void OnMore(object sender, RoutedEventArgs args) => MenuRequested?.Invoke(this, EventArgs.Empty);
    private void OnContext(UIElement sender, ContextRequestedEventArgs args)
    { args.Handled = true; MenuRequested?.Invoke(this, EventArgs.Empty); }
    private void OnPointerEntered(object sender, PointerRoutedEventArgs args)
        => _hover.OnPointerEntered(args.Pointer.PointerDeviceType == PointerDeviceType.Mouse);
    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(Root).Position;
        var inside = point.X >= 0 && point.Y >= 0 && point.X < Root.ActualWidth && point.Y < Root.ActualHeight;
        _hover.OnPointerExited(inside);
    }
    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        var buttons = args.GetCurrentPoint(Root).Properties;
        var pressed = buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed;
        _hover.OnPointerMoved(args.Pointer.PointerDeviceType == PointerDeviceType.Mouse, pressed);
    }
    private void OnGotFocus(object sender, RoutedEventArgs args) { _focused = true; Animate(); }
    private void OnLostFocus(object sender, RoutedEventArgs args) { _focused = false; Animate(); }
    private void OnPressed(object sender, PointerRoutedEventArgs args)
    {
        _pressed = true;
        _hover.OnPointerPressed(isPrimaryOrSuppressingPress: true);
        Animate();
    }
    private void OnReleased(object sender, PointerRoutedEventArgs args)
    {
        _pressed = false;
        _hover.OnPointerReleased();
        Animate();
    }

    private void OnHoverVisual(bool hovered, bool snapOverlay)
    {
        _hovered = hovered;
        SubscriptionMore.Visibility = hovered ? Visibility.Visible : Visibility.Collapsed;
        if (!hovered) _pressed = false;
        Animate(snapOverlay);
    }

    private void Animate(bool snapOverlay = false)
    {
        // 2026-12-18 用户令「去掉订阅列表 鼠标移到封面上时封面会稍微放大的动画」：悬停、聚焦与滚动露出遮罩时
        // 只压暗罩、露出管理按钮，按下仍有回弹；封面图片不再缩放。
        var fromPress = PressMotion.ScaleX;
        var fromShade = HoverShade.Opacity;
        _motion?.Stop();
        _motion = null;
        // 半秒静止只说明何时弹预览；滚动经过封面时遮罩立即落定。
        var active = _hovered || _focused;
        var enabled = HomeMotion.AnimationsEnabled;
        var press = enabled && _pressed ? 0.985 : 1;
        var shade = _hovered ? HoverShadeOpacity : 0;
        // 与媒体库封面使用相同的暗罩和过渡，关闭动画后仍提供悬停反馈。
        Art.Style = (Style)Application.Current.Resources["EgFrameStyle"];
        void Settle()
        {
            PressMotion.ScaleX = PressMotion.ScaleY = press;
            HoverShade.Opacity = shade;
        }
        if (!_live || XamlRoot is null || !enabled) { Settle(); return; }
        if (snapOverlay) { Settle(); return; }
        if (Math.Abs(fromPress - press) < 0.0001 && Math.Abs(fromShade - shade) < 0.0001) { Settle(); return; }
        var board = new Storyboard();
        var duration = _pressed ? 90 : active ? 240 : 180;
        board.AddDouble(PressMotion, "ScaleX", fromPress, press, duration);
        board.AddDouble(PressMotion, "ScaleY", fromPress, press, duration);
        board.AddDouble(HoverShade, "Opacity", fromShade, shade, duration);
        _motion = board;
        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_motion, board)) return;
            Settle(); board.Stop(); _motion = null;
        };
        board.Begin();
    }

    /// <summary>
    /// 指针此刻是否停在封面右下角的更多按钮上。停在更多按钮上只保留暗罩与按钮自己的悬停反馈，
    /// 不开始也不继续 500ms 静止计时，避免悬浮预览在正要打开管理菜单时盖住封面；按钮收起或未加载时照常悬浮。
    /// </summary>
    private bool PointerOnMoreButton() =>
        SubscriptionMore.Visibility == Visibility.Visible
        && HoverScrollSensor.TryReadPointerOver(SubscriptionMore, out _);

    /// <summary>
    /// 与 <see cref="PosterCard"/> 同一套摆位：面板中心压在封面中心上，靠边再夹回窗口里；Popup 独立于
    /// 正在缩放的卡片，不把祖先变换再乘一遍进偏移。
    /// </summary>
    private void OpenPreview()
    {
        if (_previewOpen || !_live || XamlRoot is null || Card is not { } card || AnotherPopupOpen()) return;

        if (_previewHost is null)
        {
            _preview = new CardPreview();
            _previewWatch = PreviewPopup.Watch(_preview, hovered => _hover.OnPreviewHoverChanged(hovered));
            _preview.DetailsRequested += (_, _) =>
            {
                ClosePreview(immediately: true);
                DetailsRequested?.Invoke(this, EventArgs.Empty);
            };
            _preview.EditRequested += (_, _) =>
            {
                ClosePreview(immediately: true);
                EditRequested?.Invoke(this, EventArgs.Empty);
            };

            _previewHost = PreviewPopup.Create(XamlRoot, _preview, () => ClosePreview(immediately: true));
        }

        PreviewPopup.Open(_previewHost, _preview!, XamlRoot.Content, Root, Art, card,
            static (preview, subscription) => preview.ShowSubscription(subscription));
        _previewOpen = true;
        _hover.OnPreviewOpened();

        _preview!.PlayEnter();
        WatchPreviewScroll();
        if (card.Backdrop is { } backdrop) _preview.SetArtwork(backdrop);
        else PreviewRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ClosePreview(bool immediately = false)
    {
        if (!_previewOpen)
        {
            _hover.OnPreviewClosedExternally();
            return;
        }

        _previewOpen = false;
        _hover.OnPreviewClosedExternally();
        _previewWatch?.Leave();
        UnwatchPreviewScroll();

        if (_preview is null || _previewHost is null) return;
        PreviewPopup.Close(_previewHost, _preview, immediately, () => _previewOpen);
    }

    /// <summary>卡片在横向货架里、货架又在页面纵向滚动里：两条都盯，内容一动就收起面板。</summary>
    private void WatchPreviewScroll()
        => (_previewScrollWatch ??= new PreviewScrollWatch(this, () => ClosePreview(immediately: true))).Watch();

    private void UnwatchPreviewScroll() => _previewScrollWatch?.Stop();

    /// <summary>别的浮层（更多菜单、对话框、筛选面板）开着时不弹；工具提示不算。</summary>
    private bool AnotherPopupOpen() => PreviewPopupGate.AnotherOpen(XamlRoot, _previewHost);

    private void ResetMotion()
    {
        _motion?.Stop(); _motion = null;
        _hovered = _focused = _pressed = false;
        SubscriptionMore.Visibility = Visibility.Collapsed;
        PressMotion.ScaleX = PressMotion.ScaleY = 1;
        HoverShade.Opacity = 0;
        Art.Style = (Style)Application.Current.Resources["EgFrameStyle"];
        _hover.ResetForCardChange();
    }
}
