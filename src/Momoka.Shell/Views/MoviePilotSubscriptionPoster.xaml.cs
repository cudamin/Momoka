using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Momoka.Infrastructure;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionPoster : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(nameof(Card),
        typeof(MoviePilotSubscriptionCard), typeof(MoviePilotSubscriptionPoster), new PropertyMetadata(null, OnCardChanged));
    private readonly HoverWatch _watch;

    /// <summary>
    /// 悬停预览沿用媒体卡的触发条件（2026-11-24 用户令「给主页订阅列表也加悬浮」）：指针连续静止半秒才弹，
    /// 移动重计，按下、菜单、离卡都取消；面板本身与摆位复用 <see cref="CardPreview"/> 那一套。
    /// </summary>
    private readonly PosterHoverDwell _previewDwell = new();
    private DispatcherQueueTimer? _previewDwellTimer;
    private PreviewCloseDelay? _previewClose;
    private Popup? _previewHost;
    private CardPreview? _preview;
    private HoverWatch? _previewWatch;
    private PreviewScrollWatch? _previewScrollWatch;

    /// <summary>常驻盯住卡片所在的滚动：内容滚过静止指针时取消预览计时并挡住未真实移动的指针。</summary>
    private readonly PreviewScrollWatch _hoverScrollWatch;
    private bool _previewOpen;
    private bool _previewHovered;

    private Storyboard? _motion;
    private MoviePilotSubscriptionCard? _observedCard;
    private MoviePilotSubscriptionCard? _requestedCard;
    private bool _live;
    private bool _hovered;

    /// <summary>滚动同步出来的遮罩透明度要立即落定，不等待 240ms 淡入；由下一次 _watch 回调消费。</summary>
    private bool _snapHoverShade;
    private bool _focused;
    private bool _pressed;
    private const double HoverShadeOpacity = 0.78;

    public MoviePilotSubscriptionPoster()
    {
        InitializeComponent();
        _hoverScrollWatch = new PreviewScrollWatch(this, OnSurfaceScrolled);
        _watch = new HoverWatch(Root, OnHoverRevealed);
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        Root.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnReleased), true);
        Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        Loaded += (_, _) => { _live = true; _hoverScrollWatch.Watch(); ObserveCard(Card); RequestPoster(); };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is not null) return;
            _hoverScrollWatch.Stop();
            _live = false; _requestedCard = null; ObserveCard(null); ResetMotion();
            ClosePreview(immediately: true);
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
    internal int PointerEntries { get; private set; }
    private static void OnCardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var poster = (MoviePilotSubscriptionPoster)sender;
        poster.ClosePreview(immediately: true);
        poster._previewDwell.Reset();
        poster._hoverScrollWatch.Watch();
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
    {
        PointerEntries++;
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !HoverScrollSensor.AllowsPointer())
        {
            RevealScrollMask();
            return;
        }
        _watch.Enter();
        OnPointerMoved(sender, args);
    }
    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(Root).Position;
        if (point.X < 0 || point.Y < 0 || point.X >= Root.ActualWidth || point.Y >= Root.ActualHeight)
        {
            _watch.Leave();
            _previewDwell.Reset();
            SchedulePreviewClose();
        }
    }
    private void OnGotFocus(object sender, RoutedEventArgs args) { _focused = true; Animate(); }
    private void OnLostFocus(object sender, RoutedEventArgs args) { _focused = false; Animate(); }
    private void OnPressed(object sender, PointerRoutedEventArgs args)
    {
        _pressed = true;
        SuppressPreview();
        Animate();
    }
    private void OnReleased(object sender, PointerRoutedEventArgs args) { _pressed = false; Animate(); }
    internal void SetHovered(bool value) => ApplyHovered(value, snapOverlay: false);

    private void OnHoverRevealed(bool up)
    {
        // 滚动刚落定：补发的离开或定时兜底收起也直接落定遮罩，不再等 180ms 淡出。
        var snap = _snapHoverShade || HoverScrollSensor.ScrollingRecently();
        _snapHoverShade = false;
        ApplyHovered(up, snap);
    }

    private void ApplyHovered(bool value, bool snapOverlay)
    {
        _hovered = value;
        SubscriptionMore.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        if (!value)
        {
            _pressed = false;
            _previewDwell.Reset();
            SchedulePreviewClose();
        }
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
    /// 卡片所在的任一滚动改变时：按物理光标同步遮罩（停在哪张封面就立即亮哪张），
    /// 同时取消静止计时与关闭预览。静止指针要等真实移动后才重新开始半秒预览计时。
    /// </summary>
    private void OnSurfaceScrolled()
    {
        HoverScrollSensor.Scrolled();
        if (_previewOpen) ClosePreview(immediately: true);
        _previewDwellTimer?.Stop();
        _previewDwell.Cancel();
        var over = _live && Card is not null && HoverScrollSensor.TryReadPointerOver(Root, out _);
        if (over)
        {
            if (!_hovered)
            {
                _snapHoverShade = true;
                try { _watch.Enter(); } finally { _snapHoverShade = false; }
                return;
            }
            if (Math.Abs(HoverShade.Opacity - HoverShadeOpacity) > 0.001) Animate(snapOverlay: true);
            return;
        }
        if (_hovered)
        {
            _snapHoverShade = true;
            try { _watch.Leave(); } finally { _snapHoverShade = false; }
        }
    }

    /// <summary>滚动闸门未放行时由补发的进入／移动事件走到这里：保留遮罩，但不开始半秒计时。</summary>
    private void RevealScrollMask()
    {
        _previewDwellTimer?.Stop();
        _previewDwell.Cancel();
        if (!HoverScrollSensor.TryReadPointerOver(Root, out _))
        {
            if (_hovered)
            {
                _snapHoverShade = true;
                try { _watch.Leave(); } finally { _snapHoverShade = false; }
            }
            return;
        }
        if (!_hovered)
        {
            _snapHoverShade = true;
            try { _watch.Enter(); } finally { _snapHoverShade = false; }
            return;
        }
        if (Math.Abs(HoverShade.Opacity - HoverShadeOpacity) > 0.001) Animate(snapOverlay: true);
    }

    /// <summary>
    /// 指针此刻是否停在封面右下角的更多按钮上。停在更多按钮上只保留暗罩与按钮自己的悬停反馈，
    /// 不开始也不继续 500ms 静止计时，避免悬浮预览在正要打开管理菜单时盖住封面；按钮收起或未加载时照常悬浮。
    /// </summary>
    private bool PointerOnMoreButton() =>
        _hovered
        && SubscriptionMore.Visibility == Visibility.Visible
        && HoverScrollSensor.TryReadPointerOver(SubscriptionMore, out _);

    /// <summary>鼠标移动才重计时；触控与触控笔不弹预览，菜单和按压期间也不开始计时。</summary>
    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!_live || Card is null) return;
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        if (!HoverScrollSensor.AllowsPointer())
        {
            RevealScrollMask();
            return;
        }
        _watch.Enter();
        if (PointerOnMoreButton())
        {
            // 指针停在右下角更多按钮上：保留暗罩与按钮悬停反馈，取消静止计时，不弹悬浮预览。
            _previewDwellTimer?.Stop();
            _previewDwell.Cancel();
            return;
        }
        if (_previewOpen) return;
        var point = args.GetCurrentPoint(Root);
        var buttons = point.Properties;
        if (buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed)
        {
            SuppressPreview();
            return;
        }
        var position = point.Position;
        if (position.X < 0 || position.Y < 0 || position.X >= Root.ActualWidth || position.Y >= Root.ActualHeight)
        {
            _previewDwell.Cancel();
            return;
        }
        if (!_previewDwell.Observe((int)position.X, (int)position.Y, Environment.TickCount64)) return;
        StartPreviewDwellTimer();
    }

    private void StartPreviewDwellTimer()
    {
        if (_previewDwellTimer is null)
        {
            _previewDwellTimer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (_previewDwellTimer is null) return;
            _previewDwellTimer.IsRepeating = false;
            // 与媒体卡相同，停用后原生 Tick 不能继续持有整张订阅卡。
            var owner = new WeakReference<MoviePilotSubscriptionPoster>(this);
            _previewDwellTimer.Tick += (sender, args) =>
            {
                if (owner.TryGetTarget(out var card)) card.OnPreviewDwellTick(sender, args);
            };
        }
        _previewDwellTimer.Stop();
        _previewDwellTimer.Interval = TimeSpan.FromMilliseconds(
            Math.Max(1, _previewDwell.RemainingMilliseconds(Environment.TickCount64)));
        _previewDwellTimer.Start();
    }

    private void OnPreviewDwellTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (!_previewDwell.IsPending) return;
        if (!_hovered || !_live || _pressed || AnotherPopupOpen() || !HoverScrollSensor.AllowsPointer()
            || PointerOnMoreButton())
        {
            _previewDwell.Cancel();
            return;
        }
        if (!_previewDwell.TryComplete(Environment.TickCount64))
        {
            StartPreviewDwellTimer();
            return;
        }
        OpenPreview();
    }

    private void SuppressPreview()
    {
        _previewDwellTimer?.Stop();
        _previewDwell.Suppress();
        ClosePreview(immediately: true);
    }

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
            _previewWatch = PreviewPopup.Watch(_preview, hovered =>
            {
                _previewHovered = hovered;
                if (hovered) CancelPreviewClose();
                else SchedulePreviewClose();
            });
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

        _preview!.PlayEnter();
        WatchPreviewScroll();
        if (card.Backdrop is { } backdrop) _preview.SetArtwork(backdrop);
        else PreviewRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SchedulePreviewClose()
    {
        if (!_previewOpen) return;
        (_previewClose ??= new PreviewCloseDelay(() => ClosePreview(), () => _hovered || _previewHovered)).Schedule();
    }

    private void CancelPreviewClose() => _previewClose?.Cancel();

    private void ClosePreview(bool immediately = false)
    {
        CancelPreviewClose();
        if (!_previewOpen) return;

        _previewOpen = false;
        _previewWatch?.Leave();
        _previewHovered = false;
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
        _watch?.Leave();
        _hovered = _focused = _pressed = _snapHoverShade = false;
        SubscriptionMore.Visibility = Visibility.Collapsed;
        _motion?.Stop(); _motion = null;
        PressMotion.ScaleX = PressMotion.ScaleY = 1;
        HoverShade.Opacity = 0;
        Art.Style = (Style)Application.Current.Resources["EgFrameStyle"];
    }
}
