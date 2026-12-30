using System.ComponentModel;
using Microsoft.UI.Input;
using Momoka.Infrastructure;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionPoster : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(nameof(Card),
        typeof(MoviePilotSubscriptionCard), typeof(MoviePilotSubscriptionPoster), new PropertyMetadata(null, OnCardChanged));

    private readonly CoverHoverSession _hover;
    private Popup? _previewHost;
    private CardPreview? _preview;
    private HoverWatch? _previewWatch;
    private bool _previewOpen;

    private FeedbackMotion? _motion;
    private PosterPressWatch? _heldPress;
    private (bool Hovered, bool Pressed) _motionGoal;
    private MoviePilotSubscriptionCard? _observedCard;
    private MoviePilotSubscriptionCard? _requestedCard;
    private bool _live;
    // SetHovered 也供订阅布局探针单独展示操作层。
    private bool _hovered;
    private bool _focused;
    private const double HoverShadeOpacity = 0.78;

    public MoviePilotSubscriptionPoster()
    {
        InitializeComponent();
        var hoverHost = new WinUiCoverHoverHost(
            Root, supportsPreview: true,
            applyHoverVisual: OnHoverVisual,
            requestOpenPreview: OpenPreview,
            requestClosePreview: ClosePreview,
            canOpenPreview: () => Card is not null,
            isLive: () => _live && XamlRoot is not null && Card is not null,
            isAnotherPopupOpen: AnotherPopupOpen,
            isPointerOverActionButton: PointerOnMoreButton);
        _hover = hoverHost.Session;
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        Root.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        Loaded += (_, _) =>
        {
            _live = true;
            _hover.Attach();
            ObserveCard(Card);
            RequestPoster();
        };
        Unloaded += (_, _) =>
        {
            if (PreviewScrollWatch.IsConnected(this)) return;
            DetachCard();
        };
    }

    private void DetachCard()
    {
        _live = false;
        _requestedCard = null;
        ObserveCard(null);
        _hover.Detach();
        ResetMotion();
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
    internal FrameworkElement ConnectedPosterSurface => Picture;
    internal ImageBrush? ConnectedPosterBrush => Picture.Background as ImageBrush;
    /// <summary>封面图片的缩放倍数。2026-12-18 用户令去掉悬停放大后恒为 1，保留读数供探针核对没有回潮。</summary>
    internal double Zoom => (Picture.RenderTransform as ScaleTransform)?.ScaleX ?? 1;
    internal void SetHovered(bool value) => OnHoverVisual(value, snapOverlay: false);

    private static void OnCardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var poster = (MoviePilotSubscriptionPoster)sender;
        // 移出后 IsLoaded 可能先变，Unloaded 事件稍后才送达。换卡时不能沿用上一帧的 _live。
        if (!PreviewScrollWatch.IsConnected(poster))
        {
            poster.DetachCard();
            return;
        }
        poster._requestedCard = null;
        poster.ResetMotion();
        if (!poster._live)
        {
            poster._live = true;
            poster._hover.Attach();
        }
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
        if (!_live || !ReferenceEquals(sender, _observedCard)) return;
        if (!IsLoaded && !PreviewScrollWatch.IsConnected(this))
        {
            DetachCard();
            return;
        }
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
        _hover.OnPointerPressed(isPrimaryOrSuppressingPress: true);
        Animate();
    }
    private void OnReleased(object sender, PointerRoutedEventArgs args)
    {
        _hover.OnPointerReleased();
        Animate();
    }

    private void OnHoverVisual(bool hovered, bool snapOverlay)
    {
        _hovered = hovered;
        SubscriptionMore.Visibility = hovered ? Visibility.Visible : Visibility.Collapsed;
        Animate(snapOverlay);
    }

    private void Animate(bool snapOverlay = false)
    {
        // 2026-12-18 用户令「去掉订阅列表 鼠标移到封面上时封面会稍微放大的动画」：悬停、聚焦与滚动露出遮罩时
        // 只压暗罩、露出管理按钮，按下仍有回弹；封面图片不再缩放。
        var enabled = HomeMotion.AnimationsEnabled;
        var goal = (_hovered, _hover.IsPressed);
        if (!snapOverlay && enabled && _motion?.Current is not null && goal == _motionGoal) return;
        _motionGoal = goal;
        var fromPress = PressMotion.ScaleX;
        var fromShade = HoverShade.Opacity;
        _heldPress?.Stop();
        _motion?.Stop();
        var active = _hovered || _focused;
        var press = enabled && _hover.IsPressed ? 0.985 : 1;
        var shade = _hovered ? HoverShadeOpacity : 0;
        PressMotion.ScaleX = PressMotion.ScaleY = press;
        HoverShade.Opacity = shade;
        void Settle()
        {
            if (_motion?.DisabledAtLanding == true || !HomeMotion.AnimationsEnabled) PressMotion.ScaleX = PressMotion.ScaleY = 1;
            else if (_hover.IsPressed && _live && XamlRoot is not null)
                (_heldPress ??= new PosterPressWatch(this, PressMotion)).Start();
        }
        if (snapOverlay) { Settle(); return; }
        var pressChanges = (float)fromPress != (float)press;
        var shadeChanges = (float)fromShade != (float)shade;
        if (!_live || XamlRoot is null || !enabled || !(pressChanges || shadeChanges)) { Settle(); return; }
        var board = new Storyboard();
        var duration = _hover.IsPressed ? 90 : active ? 185 : 135;
        if (pressChanges)
        {
            board.AddDouble(PressMotion, "ScaleX", fromPress, press, duration);
            board.AddDouble(PressMotion, "ScaleY", fromPress, press, duration);
        }
        if (shadeChanges) board.AddDouble(HoverShade, "Opacity", fromShade, shade, duration);
        (_motion ??= new FeedbackMotion(this)).Play(board, Settle);
    }

    /// <summary>
    /// 指针此刻是否停在封面右下角的更多按钮上。停在更多按钮上只保留暗罩与按钮自己的悬停反馈，
    /// 不开始也不继续 500ms 静止计时，避免悬浮预览在正要打开管理菜单时盖住封面；按钮收起或未加载时照常悬浮。
    /// </summary>
    private bool PointerOnMoreButton() =>
        SubscriptionMore.Visibility == Visibility.Visible
        && PhysicalCursorHit.TryReadOver(SubscriptionMore, out _);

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
            _previewWatch = PreviewPopup.Watch(_preview, _hover.OnPreviewHoverChanged);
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

        if (PreviewPopup.Open(_previewHost, _preview!, XamlRoot.Content, Root, Art, card,
            static (preview, subscription) => preview.ShowSubscription(subscription)) is null)
        {
            _previewWatch?.Leave();
            _hover.SuppressAndClosePreview();
            return;
        }
        _previewOpen = true;
        _hover.OnPreviewOpened();

        _preview!.PlayEnter();
        if (card.Backdrop is { } backdrop) _preview.SetArtwork(backdrop);
        else PreviewRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ClosePreview(bool immediately = false)
    {
        if (!_previewOpen)
        {
            if (immediately) _hover.FinishPreviewExit();
            return;
        }
        _previewOpen = false;
        _hover.OnPreviewClosedExternally();
        _previewWatch?.Leave();

        if (_preview is null || _previewHost is null) return;
        PreviewPopup.Close(_previewHost, _preview, immediately, _hover);
    }

    /// <summary>别的浮层（更多菜单、对话框、筛选面板）开着时不弹；工具提示不算。</summary>
    private bool AnotherPopupOpen() => PreviewPopupGate.AnotherOpen(XamlRoot, _previewHost);

    private void ResetMotion()
    {
        _heldPress?.Stop();
        _motion?.Stop();
        _hovered = _focused = false;
        SubscriptionMore.Visibility = Visibility.Collapsed;
        PressMotion.ScaleX = PressMotion.ScaleY = 1;
        HoverShade.Opacity = 0;
        Art.Style = (Style)Application.Current.Resources["EgFrameStyle"];
        _hover.ResetForCardChange();
    }
}
