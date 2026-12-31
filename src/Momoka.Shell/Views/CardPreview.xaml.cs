using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Composition;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;
using Windows.Foundation;
using Windows.Media.Playback;
using MediaSource = Windows.Media.Core.MediaSource;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>固定内容布局，完整档以弹簧撑开边框、裁剪区和原封面，精简档整面短淡变。</summary>
public sealed partial class CardPreview : UserControl
{
    private const int EnterMs = 250;
    private const int ExitMs = 167;
    private const int ArtworkFadeMs = 200;
    private const double PanelPadding = 19;

    /// <summary>右上角那颗动作键与标题之间的空隙（面板内边距之外，另留这一段）。</summary>
    private const double HeadingActionGap = 12;
    private CompositionPropertySet? _state;

    /// <summary>
    /// 弹簧静定之后把面板落定的那一拍。弹簧自己在合成线程上收敛，没有可靠的「完成」回调整到 UI 线程，
    /// 所以时长仍由调用方给的毫秒数决定 —— 与原来那段 keyframe 一样，只是曲线换成了弹簧。
    /// </summary>
    private ViewDebounce? _completion;
    private readonly MotionPreferenceWatch _preferences;

    private RectangleClip? _clip;
    private InsetClip? _hitClip;
    private InsetClip? _contentClip;
    private Action? _exitCompleted;
    private BitmapImage? _pendingArtwork;
    private Storyboard? _artworkFade;
    private Storyboard? _panelFade;
    private EventHandler<object>? _panelCompleted;
    private bool _reduced;
    private CardItem? _card;

    /// <summary>订阅模式下正被画的那张订阅卡；与 <see cref="_card"/> 二选一。</summary>
    private MoviePilotSubscriptionCard? _subscription;

    /// <summary>音乐专辑的封面是正方形：媒体视口按 1:1 量，不把图上下裁掉。</summary>
    private bool _album;
    private bool _running;
    private bool _shown;
    private readonly AnimatedPoster _previewAnimation;

    /// <summary>
    /// 悬停面板里的预告片：静音、循环、不接收指针，盖在静态宽图上面。没有预告、读取失败或面板收起时
    /// 整层藏起来，下面那张宽图原样露出来；播放器与流随面板复用，每次开合都重新建。
    /// </summary>
    private MediaPlayer? _trailerPlayer;
    private MediaPlayerElement? _trailerElement;
    private MediaSource? _trailerSource;
    private StoreTrailerPreview? _trailerPreview;
    private Storyboard? _trailerFade;
    private int _trailerGeneration;

    public CardPreview()
    {
        InitializeComponent();
        ThemeHost.Register(this);
        _preferences = new(this, OnMotionPreferenceChanged);
        _previewAnimation = new AnimatedPoster(PreviewImage, preview: true);
        _ = new AnimatedPoster(LogoImage, preview: true);
        // 只跟随图源交接，不在 APNG 写入每帧像素时重建表达式。
        PreviewImage.RegisterPropertyChangedCallback(Image.SourceProperty, OnPictureChanged);
        TransitionImage.RegisterPropertyChangedCallback(Image.SourceProperty, OnPictureChanged);
        Panel.Visibility = Visibility.Collapsed;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
        => WatchPreferences();

    private void WatchPreferences()
    {
        _preferences.Start();
        ShellPrefs.TrailerChanged -= OnTrailerPreferenceChanged;
        ShellPrefs.TrailerChanged += OnTrailerPreferenceChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        // Popup 快速关闭后重开也会迟到投递 Unloaded；仍在活动树上的新预览不能被旧事件清空。
        if (XamlRoot is not null && (IsLoaded || _shown)) return;
        Reset();
    }

    internal event EventHandler? PlayRequested;
    internal event EventHandler? DetailsRequested;

    /// <summary>订阅面板右上角「编辑订阅」被点：由宿主接上这条订阅的编辑窗口。</summary>
    internal event EventHandler? EditRequested;
    internal FrameworkElement PlayAnchor => PlayButton;
    internal FrameworkElement DetailsAnchor => DetailsButton;

    internal void SetSize(double width)
    {
        Width = width;
        Height = double.NaN;
        // Popup 打开前就需固定媒体视口及合成层坐标，首测不能用默认字号。
        InterfaceTypography.PrepareForMeasurement(TitleText, ArtistText, RatingText, MetaText, GenresText,
            OverviewText, ResumeLabel, SubscriptionProgressLabel, SubscriptionUserLabel, SubscriptionUpdatedLabel);
        ApplyMediaHeight();
    }

    /// <summary>影视是 2:1 的宽条；音乐专辑按 1:1 的正方形封面量，不上下裁切。</summary>
    private void ApplyMediaHeight()
    {
        var inner = Math.Max(0, Width - (PanelPadding * 2));
        // 空资料时面板下限来自原卡，星号行多出的高度留给间距，不把宽图或专辑撑高。
        Media.Height = _album
            ? CardPreviewPlacement.SquareMediaHeight(inner)
            : CardPreviewPlacement.MediaHeight(inner);
    }

    internal void Show(CardItem card)
    {
        StopTrailer();
        Panel.Visibility = Visibility.Visible;
        if (!ReferenceEquals(_card, card))
        {
            DetachLibraryCoverCard();
            StopArtworkFade();
            _pendingArtwork = null;
            PreviewImage.Source = card.Poster ?? card.LibraryCoverTile;
            _card = card;
            card.PropertyChanged += OnLibraryCoverCardChanged;
        }
        _subscription = null;
        UpdateLibraryCover();
        _album = card.Item.Type == EmbyItemType.MusicAlbum;
        ApplyMediaHeight();
        SubscriptionBlock.Visibility = Visibility.Collapsed;
        LogoImage.Source = null;
        LogoSlot.Visibility = Shown(!UsesLibraryPresentation && ItemArtwork.Plate(card.Item) is not null);
        TitleText.Text = card.Title;
        ApplyFacts(card.Item);
        if (card.IsSubscriptionLibrary)
            FactsBlock.Visibility = OverviewText.Visibility = Visibility.Collapsed;
        ArtistText.Text = _album ? card.Subtitle : "";
        ArtistText.Visibility = Shown(_album && ArtistText.Text.Length > 0 && ArtistText.Text != MetaText.Text);
        ResumeText.Text = CardPreviewText.Resume(card.Item);
        ResumeBlock.Visibility = Shown(ResumeText.Text.Length > 0);
        ResumeProgress.Value = CardPreviewText.Progress(card.Item);
        AutomationProperties.SetName(ResumeProgress, UiText.Format("观看进度 {0}", ResumeText.Text));
        PlayButton.Visibility = card.IsSubscriptionLibrary ? Visibility.Collapsed : card.PlayVisibility;
        EditSubscriptionSlot.Visibility = Visibility.Collapsed;
        PlayText.Text = UiText.Translate(CardPreviewText.PlayLabel(card.Item));
        AutomationProperties.SetName(PlayButton, card.Item.HasResumePosition ? card.PlayActionTip : PlayText.Text);
        ToolTipService.SetToolTip(PlayButton, PlayText.Text);
        AutomationProperties.SetName(DetailsButton, card.IsSubscriptionLibrary
            ? UiText.Format("打开{0}", card.Title) : UiText.Format("查看{0}详情", card.Title));
        ReserveActionWidth(PlayButton);
    }

    /// <summary>
    /// 订阅封面的悬停预览（2026-11-24 用户令「给主页订阅列表也加悬浮」）。面板、撑开动画与摆位都沿用
    /// 媒体卡那一份；订阅没有播放与续播，右上播放键换成「编辑订阅」，底部列订阅进度、订阅用户与上次更新
    /// （订阅状态行同日按用户令整行删除）。
    /// </summary>
    internal void ShowSubscription(MoviePilotSubscriptionCard card)
    {
        StopTrailer();
        DetachLibraryCoverCard();
        PreviewLibraryCoverHost.Content = null;
        Panel.Visibility = Visibility.Visible;
        if (!ReferenceEquals(_subscription, card))
        {
            StopArtworkFade();
            _pendingArtwork = null;
            PreviewImage.Source = card.Poster;
            _subscription = card;
            _card = null;
        }
        LogoSlot.Visibility = Visibility.Collapsed;
        LogoImage.Source = null;
        TitleText.Text = card.Title;
        _album = false;
        ApplyMediaHeight();
        ArtistText.Text = "";
        ArtistText.Visibility = Visibility.Collapsed;
        ApplySubscriptionFacts(card);
        ResumeBlock.Visibility = Visibility.Collapsed;
        SubscriptionBlock.Visibility = Visibility.Visible;
        SubscriptionProgressText.Text = card.ProgressCount;
        SubscriptionUserText.Text = card.SubscriberName;
        SubscriptionUpdatedText.Text = card.UpdatedText;
        SubscriptionProgressRow.Visibility = Shown(SubscriptionProgressText.Text.Length > 0);
        SubscriptionUserRow.Visibility = Shown(card.SubscriberVisibility == Visibility.Visible && SubscriptionUserText.Text.Length > 0);
        SubscriptionUpdatedRow.Visibility = Shown(SubscriptionUpdatedText.Text.Length > 0);
        PlayButton.Visibility = Visibility.Collapsed;
        EditSubscriptionSlot.Visibility = Visibility.Visible;
        ReserveActionWidth(EditSubscriptionButton);
        AutomationProperties.SetName(DetailsButton, UiText.Format("查看{0}订阅详情", card.Title));
    }

    // 翻译、续播状态和系统字号都会改变按钮宽度。扣除播放键与正文共用的外边距，
    // 编辑键由外层负责留白。两种模式都在预览定高前给标题留好实际空间。
    private void ReserveActionWidth(Button action)
    {
        if (action.Visibility != Visibility.Visible)
        {
            Heading.Margin = default;
            return;
        }
        action.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = action.DesiredSize.Width - action.Margin.Left - action.Margin.Right;
        Heading.Margin = new Thickness(0, 0, width + HeadingActionGap, 0);
    }

    /// <summary>订阅的资料行：评分、来源／编号／类型／季，概要单独一行；没有的项不占位。</summary>
    private void ApplySubscriptionFacts(MoviePilotSubscriptionCard card)
    {
        // 订阅没有题材列，让编号在剩余宽度内自行省略；Auto 列会以完整长编号为宽。
        Grid.SetColumn(MetaText, 2);
        MetaText.Text = card.Meta;
        MetaText.Visibility = Shown(MetaText.Text.Length > 0);
        GenresText.Text = "";
        GenresText.Visibility = Visibility.Collapsed;
        RatingText.Text = card.HasRating ? card.RatingText : "";
        RatingBlock.Visibility = Shown(card.HasRating);
        AutomationProperties.SetName(RatingText, UiText.Format("评分 {0}", RatingText.Text));
        FactsBlock.Visibility = Shown(card.HasRating || MetaText.Text.Length > 0);
        OverviewText.Text = card.Overview;
        OverviewText.Visibility = Shown(OverviewText.Text.Length > 0);
    }

    /// <summary>
    /// 预览的资料行：年份、题材、评分为一行，概要单独一行。媒体库列表按显示设置只点名卡片底下那几项，
    /// 悬停时会先补读详情再打开面板，所以这里拿到的已经是和主页同一份资料。
    /// </summary>
    private void ApplyFacts(EmbyItem item)
    {
        Grid.SetColumn(MetaText, 1);
        MetaText.Text = CardPreviewText.Date(item);
        MetaText.Visibility = Shown(MetaText.Text.Length > 0);
        GenresText.Text = CardPreviewText.Genres(item);
        GenresText.Visibility = Shown(GenresText.Text.Length > 0);
        RatingText.Text = CardPreviewText.Rating(item);
        RatingBlock.Visibility = Shown(RatingText.Text.Length > 0);
        AutomationProperties.SetName(RatingText, UiText.Format("评分 {0}", RatingText.Text));
        FactsBlock.Visibility = Shown(MetaText.Text.Length + GenresText.Text.Length + RatingText.Text.Length > 0);
        OverviewText.Text = CardPreviewText.Overview(item);
        OverviewText.Visibility = Shown(OverviewText.Text.Length > 0);
    }

    /// <summary>订阅海报晚到时补上主图；横版背景已经铺好时不替换。</summary>
    internal void SetSubscriptionPoster(BitmapImage? poster)
    {
        if (poster is null || !_shown || _subscription is null) return;
        if (ReferenceEquals(_previewAnimation.OriginalSource, poster)) return;
        if (PreviewImage.Source is not null) return;
        PreviewImage.Source = poster;
    }

    internal void SetArtwork(BitmapImage? artwork)
    {
        if (artwork is null || !_shown || UsesLibraryPresentation) return;
        if (_running || _artworkFade is not null) { _pendingArtwork = artwork; return; }
        if (ReferenceEquals(_previewAnimation.OriginalSource, artwork)) return;
        if (!_preferences.AnimationsEnabled || PreviewImage.Source is null)
        {
            PreviewImage.Source = artwork;
            return;
        }

        // 过渡层保持首帧，交给主图后才播放，避免淡入结束时动画倒回第一帧。
        TransitionImage.Source = artwork;
        var board = new Storyboard();
        var milliseconds = HomeMotion.IsReduced ? HomeMotion.ShortFadeMilliseconds : ArtworkFadeMs;
        var animation = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(milliseconds) };
        Storyboard.SetTarget(animation, TransitionImage);
        Storyboard.SetTargetProperty(animation, "Opacity");
        board.Children.Add(animation);
        _artworkFade = board;
        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_artworkFade, board)) return;
            PreviewImage.Source = artwork;
            StopArtworkFade();
            ApplyPendingArtwork();
        };
        try { board.Begin(); }
        catch (Exception)
        {
            // 离树或关闭过程中平台可能拒绝动画；新图仍正常显示，后续请求也不能卡在队列里。
            if (!ReferenceEquals(_artworkFade, board)) return;
            PreviewImage.Source = artwork;
            StopArtworkFade();
            ApplyPendingArtwork();
        }
    }

    private void ApplyPendingArtwork()
    {
        if (_running || _artworkFade is not null || !_shown) return;
        var artwork = _pendingArtwork;
        _pendingArtwork = null;
        SetArtwork(artwork);
    }

    private void StopArtworkFade()
    {
        var board = _artworkFade;
        _artworkFade = null;
        board?.StopForCleanup(nameof(CardPreview));
        TransitionImage.Opacity = 0;
        TransitionImage.Source = null;
    }

    internal void SetLogo(BitmapImage? logo)
    {
        if (!UsesLibraryPresentation) LogoImage.Source = logo;
    }

    private bool UsesLibraryPresentation => _card?.UsesLibraryPresentation == true;

    private void DetachLibraryCoverCard()
    {
        if (_card is not null) _card.PropertyChanged -= OnLibraryCoverCardChanged;
    }

    private void OnLibraryCoverCardChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, _card)) return;
        if (args.PropertyName == nameof(CardItem.Poster) && !UsesLibraryPresentation && PreviewLibraryCoverHost.Content is null)
        {
            // 关闭覆盖后原封面可能才到；已显示宽图时仍保留现有预览。
            if (PreviewImage.Source is null) PreviewImage.Source = _card?.Poster;
            return;
        }
        if (args.PropertyName is nameof(CardItem.HomeLibraryCoverPreset) or nameof(CardItem.HomeLibraryCoverImages)
            or nameof(CardItem.Poster) or nameof(CardItem.LibraryCoverTile)) UpdateLibraryCover();
    }

    private void OnPreviewLibraryCoverThemeChanged(FrameworkElement sender, object args) => UpdateLibraryCover();

    private void UpdateLibraryCover()
    {
        if (_card is not { } card) return;
        // 库内播放列表仍可加载预览宽图，只在没有真实图像时补插画。
        if (card.NeedsLibraryIllustration && !UsesLibraryPresentation && PreviewImage.Source is not null) return;
        var hadCover = PreviewLibraryCoverHost.Content is not null;
        PreviewLibraryCoverHost.Content = PosterCard.CreateLibraryCover(card);
        if (!UsesLibraryPresentation && !hadCover) return;
        // 覆盖开关和图片可在面板展开后变化；旧宽图、淡入和预告不能盖回预设封面。
        StopArtworkFade();
        _pendingArtwork = null;
        PreviewImage.Source = card.HomeLibraryCoverPreset is null ? card.Poster ?? card.LibraryCoverTile : null;
        if (!UsesLibraryPresentation) return;
        LogoImage.Source = null;
        LogoSlot.Visibility = Visibility.Collapsed;
        StopTrailer();
    }

    /// <summary>
    /// 服务器内有本地预告时把它接到面板的媒体视口里：静音、循环、自动播放都按设置页「界面 → 预告片」
    /// 那三项来，不显示传输控件，也不接指针。流由调用方准备好并交出所有权；停止时这一层藏起来，静态宽图仍在下面。
    /// </summary>
    internal void PlayTrailer(StoreTrailerPreview preview)
    {
        StopTrailer();
        var preferences = ShellPrefs.Trailers;
        if (!_shown || !preferences.HoverAutoplay || UsesLibraryPresentation)
        {
            _ = DisposeTrailerAsync(preview);
            return;
        }

        var generation = ++_trailerGeneration;
        _trailerPreview = preview;
        var player = new MediaPlayer
        {
            IsMuted = preferences.HoverMuted,
            IsLoopingEnabled = preferences.HoverLoop,
            AutoPlay = true
        };
        player.CommandManager.IsEnabled = false;
        var source = MediaSource.CreateFromUri(preview.Source);
        var element = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            IsTabStop = false
        };
        element.SetMediaPlayer(player);
        TrailerHost.Children.Add(element);
        _trailerPlayer = player;
        _trailerElement = element;
        _trailerSource = source;
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _trailerGeneration) RevealTrailer();
        });
        player.MediaFailed += (_, error) =>
        {
            var kind = error.Error;
            var hresult = error.ExtendedErrorCode?.HResult;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation != _trailerGeneration) return;
                TrailerDiagnostics.PlaybackFailed("悬停预览", kind, hresult);
                StopTrailer();
            });
        };
        player.Source = source;
    }

    private void RevealTrailer()
    {
        TrailerHost.Visibility = Visibility.Visible;
        if (!_preferences.AnimationsEnabled)
        {
            TrailerHost.Opacity = 1;
            return;
        }

        var board = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(ArtworkFadeMs) };
        Storyboard.SetTarget(fade, TrailerHost);
        Storyboard.SetTargetProperty(fade, "Opacity");
        board.Children.Add(fade);
        _trailerFade = board;
        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_trailerFade, board)) return;
            _trailerFade = null;
            TrailerHost.Opacity = 1;
        };
        try { board.Begin(); }
        catch (Exception)
        {
            // 离树或关闭过程中平台可能拒绝动画；视频本身照常显示。
            _trailerFade = null;
            TrailerHost.Opacity = 1;
        }
    }

    /// <summary>收起或换卡：停播、断开媒体源、释放流，整层重新藏到静态图后面。</summary>
    internal void StopTrailer()
    {
        ++_trailerGeneration;
        var board = _trailerFade;
        _trailerFade = null;
        board?.Stop();
        TrailerHost.Opacity = 0;
        TrailerHost.Visibility = Visibility.Collapsed;

        var player = _trailerPlayer;
        var element = _trailerElement;
        var source = _trailerSource;
        var preview = _trailerPreview;
        _trailerPlayer = null;
        _trailerElement = null;
        _trailerSource = null;
        _trailerPreview = null;

        preview?.Cancel();
        try { element?.SetMediaPlayer(null); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        TrailerHost.Children.Clear();
        try { player?.Pause(); if (player is not null) player.Source = null; }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        try { source?.Dispose(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        try { player?.Dispose(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        if (preview is not null) _ = DisposeTrailerAsync(preview);
    }

    private static async Task DisposeTrailerAsync(StoreTrailerPreview preview)
    {
        try { await preview.DisposeAsync(); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private void OnMediaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        PreviewImage.Width = TransitionImage.Width = e.NewSize.Width;
        PreviewImage.Height = TransitionImage.Height = e.NewSize.Height;
    }

    // 源矩形与目标同为 Popup 内的 DIP。先固定最终布局，再安装只在合成线程求值的表达式。
    internal void Prepare(Rect source, double height)
    {
        Height = height;
        // 可复用 Popup 的图片表面必须参加本次测量；撑开后再显现会偶发保留上一轮零尺寸。
        TransitionCover.Visibility = Visibility.Visible;
        Measure(new Size(Width, height));
        Arrange(new Rect(0, 0, Width, height));
        UpdateLayout();
        var compositor = ElementCompositionPreview.GetElementVisual(Panel).Compositor;
        if (_state is null)
        {
            _state = compositor.CreatePropertySet();
            _state.InsertScalar("Progress", 0);
            _state.InsertScalar("Expansion", 0);
            // 同一条曲线同时推进边框、封面和命中范围。反向仍从当前弹簧位置接续。
            using var expansion = compositor.CreateExpressionAnimation(
                "1 - (1 - state.Progress) * (1 - state.Progress) * (1 - state.Progress)");
            expansion.SetReferenceParameter("state", _state);
            _state.StartAnimation("Expansion", expansion);
        }
        if (!_running) _state.InsertScalar("Progress", _shown ? 1 : 0);
        _clip ??= compositor.CreateRectangleClip();
        var corners = Surface.CornerRadius;
        _clip.TopLeftRadius = new Vector2((float)corners.TopLeft);
        _clip.TopRightRadius = new Vector2((float)corners.TopRight);
        _clip.BottomRightRadius = new Vector2((float)corners.BottomRight);
        _clip.BottomLeftRadius = new Vector2((float)corners.BottomLeft);
        ElementCompositionPreview.GetElementVisual(Panel).Clip = _clip;
        // XAML 命中测试会读取 InsetClip；RectangleClip 只负责圆角绘制。
        _hitClip ??= compositor.CreateInsetClip();
        ElementCompositionPreview.GetElementVisual(HitRoot).Clip = _hitClip;
        Bind(_hitClip, "LeftInset", (float)source.Left, 0);
        Bind(_hitClip, "TopInset", (float)source.Top, 0);
        Bind(_hitClip, "RightInset", (float)(Width - source.Right), 0);
        Bind(_hitClip, "BottomInset", (float)(height - source.Bottom), 0);
        Bind(_clip, "Left", (float)source.Left, 0);
        Bind(_clip, "Top", (float)source.Top, 0);
        Bind(_clip, "Right", (float)source.Right, (float)Width);
        Bind(_clip, "Bottom", (float)source.Bottom, (float)height);
        Morph(Surface, source, new Rect(0, 0, Width, height));

        var media = Media.TransformToVisual(Panel).TransformBounds(new Rect(0, 0, Media.ActualWidth, Media.ActualHeight));
        // 起步时原封面还覆盖着标题，先让出边缘，避免沿着图顶露出残缺的字形。
        _contentClip ??= compositor.CreateInsetClip();
        ElementCompositionPreview.GetElementVisual(ContentRoot).Clip = _contentClip;
        using var reveal = compositor.CreateExpressionAnimation("top * Clamp(1 - state.Expansion / 0.62, 0.0, 1.0)");
        reveal.SetReferenceParameter("state", _state);
        reveal.SetScalarParameter("top", (float)media.Top);
        _contentClip.StartAnimation("TopInset", reveal);
        TransitionCover.Width = media.Width;
        TransitionCover.Height = media.Height;
        PreviewImage.Width = TransitionImage.Width = media.Width;
        PreviewImage.Height = TransitionImage.Height = media.Height;
        Canvas.SetLeft(TransitionCover, media.Left);
        Canvas.SetTop(TransitionCover, media.Top);
        TransitionCover.Measure(new Size(media.Width, media.Height));
        TransitionCover.Arrange(media);
        UpdateLayout();
        Morph(TransitionCover, source, media);
        FitPicture(PreviewImage);
        FitPicture(TransitionImage);
    }

    private void OnPictureChanged(DependencyObject sender, DependencyProperty property)
    {
        if (sender == PreviewImage && PreviewImage.Source is not null && _card?.NeedsLibraryIllustration == true
            && !UsesLibraryPresentation) PreviewLibraryCoverHost.Content = null;
        // Reset 后沿用已量好的弹层时，新图先于 PlayEnter 到达。
        if (_state is not null) FitPicture((Image)sender);
    }

    // 外框在竖图和宽图之间非等比变形。用当前框的两轴比例还原居中填充，每帧由合成器裁掉多余的部分。
    // 两张图各用自己的像素尺寸，交叉淡化中途收起时也不会把旧图、新图一起压扁。
    private void FitPicture(Image image)
    {
        var visual = ElementCompositionPreview.GetElementVisual(image);
        var width = image.Width;
        var height = image.Height;
        if (image.Source is not BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } picture
            || !(width > 0 && height > 0))
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            image.Stretch = Stretch.UniformToFill;
            return;
        }
        image.Stretch = Stretch.Fill;
        visual.CenterPoint = new Vector3((float)(width / 2), (float)(height / 2), 0);
        using var fit = visual.Compositor.CreateExpressionAnimation(
            "Vector3(Max(1.0, ratio * cover.Scale.Y / Max(0.001, cover.Scale.X)), "
            + "Max(1.0, cover.Scale.X / Max(0.001, ratio * cover.Scale.Y)), 1.0)");
        fit.SetScalarParameter("ratio", (float)(picture.PixelWidth * height / (picture.PixelHeight * width)));
        fit.SetReferenceParameter("cover", ElementCompositionPreview.GetElementVisual(TransitionCover));
        visual.StartAnimation("Scale", fit);
    }

    internal void PlayEnter()
    {
        if (_state is null) return;
        // Popup 已经打开，但首帧可能早于 Loaded。先接上双开关，关闭时由 Reset 成对退订。
        WatchPreferences();
        var opening = !_shown && !_running;
        _shown = true;
        Panel.Visibility = Visibility.Visible;
        TransitionCover.Visibility = Visibility.Visible;
        Animate(1, EnterMs, null, opening);
    }

    internal void PlayExit(Action closed)
    {
        if (_state is null) { Reset(); closed(); return; }
        _shown = false;
        // 新旧图片一起收回，保持当前交叉淡化画面，退出第一帧不换图。
        TransitionCover.Visibility = Visibility.Visible;
        Animate(0, ExitMs, closed);
    }

    private void Animate(float target, int milliseconds, Action? closed, bool opening = false)
    {
        _completion?.Stop();
        _completion = null;
        var from = opening ? 0 : Panel.Opacity;
        StopPanelFade();
        _exitCompleted = closed;
        _reduced = HomeMotion.IsReduced;
        if (!_preferences.AnimationsEnabled)
        {
            Finish(target, closed);
            return;
        }
        _running = true;
        if (_reduced)
        {
            // 复用同一组圆角、命中区和按原图比例裁切的表达式，固定在展开端，不再启动弹簧或计时器。
            _state!.StopAnimation("Progress");
            _state.InsertScalar("Progress", 1);
            if (from == target) { Finish(target, closed); return; }
            Panel.Opacity = from; // 首拍可能推迟到下一帧，反向时先保留刚才读到的中帧。
            var board = _panelFade = new Storyboard();
            board.AddDouble(Panel, "Opacity", from, target, HomeMotion.ShortFadeMilliseconds);
            _panelCompleted = (_, _) =>
            {
                if (ReferenceEquals(_panelFade, board)) Finish(target, closed);
            };
            board.Completed += _panelCompleted;
            try { board.Begin(); }
            catch (Exception)
            {
                if (ReferenceEquals(_panelFade, board)) Finish(target, closed);
            }
            return;
        }
        var stage = "SpringCreate";
        try
        {
            var compositor = _state!.Compositor;
            // 弹簧驱动同一个 Progress，边框、裁剪区、命中区和封面的表达式一个都不用改。
            // 参考 WinUI Gallery 的自然运动（Samples/XamlCompInterop，固定提交 6de91fe）：那一份把
            // CreateSpringVector3Animation 挂在元素的 Scale 上；这块面板的 Scale 是一组读 Progress 的
            // 表达式，所以弹簧落在 Progress 这一层。收回用更短的周期和临界阻尼，先贴合封面再关闭。
            using var spring = compositor.CreateSpringScalarAnimation();
            stage = "SpringConfigure";
            spring.Target = "Progress";
            spring.FinalValue = target;
            spring.DampingRatio = target >= 1 ? 0.82f : 1f;
            spring.Period = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds / (target >= 1 ? 6.0 : 7.5)));
            spring.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
            // 弹簧没有跨线程的完成回调；落定仍按原来那段 keyframe 的时长走，反转与关闭动画都在这里接住。
            stage = "SpringTimer";
            _completion = new(DispatcherQueue, TimeSpan.FromMilliseconds(milliseconds), () => Finish(target, closed));
            stage = "SpringStart";
            _state.StartAnimation("Progress", spring);
            stage = "SpringTimer";
            _completion.Restart();
            stage = "SpringDispose";
        }
        catch (Exception error)
        {
            // 创建、配置和启动都可能在窗口收起时失败。沿当前方向收尾，释放上一程或部分启动的轨道。
            Momoka.Diagnostics.Log.Warn("动效", $"{nameof(CardPreview)} 预览弹簧失败，直接落定 ({stage}, 0x{error.HResult:X8})");
            Finish(target, closed);
        }
    }

    private void StopPanelFade()
    {
        if (_panelFade is not { } board) return;
        _panelFade = null;
        board.Completed -= _panelCompleted;
        _panelCompleted = null;
        board.StopForCleanup(nameof(CardPreview));
        Panel.Opacity = 1;
    }

    private void Finish(float target, Action? closed)
    {
        _completion?.Stop();
        _completion = null;
        _state?.StopAnimation("Progress");
        _state?.InsertScalar("Progress", target);
        _running = false;
        _exitCompleted = null;
        Panel.Visibility = target == 1 ? Visibility.Visible : Visibility.Collapsed;
        StopPanelFade();
        if (target == 1) ApplyPendingArtwork();
        closed?.Invoke();
    }

    internal void ResetFailedPreparation()
    {
        // 反向重开可能仍有旧弹簧。先断开未完成的状态，下次 Prepare 按新几何重新创建表达式与裁切。
        var previous = _state;
        _state = null;
        _clip = null;
        _hitClip = _contentClip = null;
        try { previous?.StopAnimation("Progress"); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException
            or NotSupportedException or ArgumentException)
        {
            Momoka.Diagnostics.Log.Warn("动效", $"旧预览合成状态已失效，继续收尾 (PreviewRelease, 0x{error.HResult:X8})");
        }
        Reset();
    }

    internal void Reset()
    {
        _preferences.Stop();
        ShellPrefs.TrailerChanged -= OnTrailerPreferenceChanged;
        _completion?.Stop();
        _completion = null;
        _state?.StopAnimation("Progress");
        _state?.InsertScalar("Progress", 0);
        _running = _shown = false;
        _exitCompleted = null;
        _pendingArtwork = null;
        StopArtworkFade();
        StopTrailer();
        DetachLibraryCoverCard();
        PreviewLibraryCoverHost.Content = null;
        _card = null;
        _subscription = null;
        _album = false;
        Panel.Visibility = Visibility.Collapsed;
        StopPanelFade();
        PreviewImage.Source = TransitionImage.Source = LogoImage.Source = null;
    }

    /// <summary>设置页改了预告片那三项：已经在播的面板当场换静音/循环，总开关关掉就收掉视频层。</summary>
    private void OnTrailerPreferenceChanged(TrailerSettings preferences)
    {
        if (!preferences.HoverAutoplay)
        {
            StopTrailer();
            return;
        }
        if (_trailerPlayer is not { } player) return;
        player.IsMuted = preferences.HoverMuted;
        player.IsLoopingEnabled = preferences.HoverLoop;
    }

    private void OnMotionPreferenceChanged()
    {
        var enabled = _preferences.AnimationsEnabled;
        if (enabled && _reduced == HomeMotion.IsReduced) return;
        _reduced = HomeMotion.IsReduced;
        if (!enabled && _trailerFade is { } trailer)
        {
            _trailerFade = null;
            trailer.Stop();
            TrailerHost.Opacity = 1;
        }
        var artwork = _pendingArtwork ?? TransitionImage.Source;
        _pendingArtwork = null;
        if (artwork is not null) PreviewImage.Source = artwork;
        StopArtworkFade();
        if (_running) Finish(_shown ? 1 : 0, _exitCompleted);
    }

    private void Morph(FrameworkElement element, Rect source, Rect target)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        visual.CenterPoint = Vector3.Zero;
        using var scale = _state!.Compositor.CreateExpressionAnimation("Lerp(start, finish, state.Expansion)");
        scale.SetReferenceParameter("state", _state);
        scale.SetVector3Parameter("start", new Vector3((float)(source.Width / target.Width), (float)(source.Height / target.Height), 1));
        scale.SetVector3Parameter("finish", Vector3.One);
        visual.StartAnimation("Scale", scale);
        using var offset = _state.Compositor.CreateExpressionAnimation("Lerp(start, finish, state.Expansion)");
        offset.SetReferenceParameter("state", _state);
        offset.SetVector3Parameter("start", new Vector3((float)(source.Left - target.Left), (float)(source.Top - target.Top), 0));
        offset.SetVector3Parameter("finish", Vector3.Zero);
        visual.StartAnimation("Translation", offset);
    }

    private void Bind(CompositionObject target, string property, float start, float finish)
    {
        using var expression = _state!.Compositor.CreateExpressionAnimation("Lerp(start, finish, state.Expansion)");
        expression.SetReferenceParameter("state", _state);
        expression.SetScalarParameter("start", start);
        expression.SetScalarParameter("finish", finish);
        target.StartAnimation(property, expression);
    }

    /// <summary>
    /// 把屏上那枚徽标和片名的位置交出去，好让详情页从同一个地方把它们接过去（2026-11-16）。
    /// 坐标是窗口内容坐标：面板在 Popup 里，偏移由调用方手里的两个数补上。只交真的画出来的那几样 ——
    /// 徽标没图或还没解出来时只有片名飞。
    /// </summary>
    internal PreviewHeadingCapture? CaptureHeading(double offsetX, double offsetY, EmbyItem item)
    {
        if (!_shown || !Drawn(TitleText) || !double.IsFinite(offsetX) || !double.IsFinite(offsetY)) return null;
        var title = Bounds(TitleText);
        Rect? plate = null;
        ArtworkRef? artwork = null;
        BitmapImage? picture = null;
        if (Drawn(LogoImage) && LogoImage.Source is BitmapImage source && ItemArtwork.Plate(item) is { } reference)
        {
            plate = Bounds(LogoImage);
            artwork = reference;
            picture = source;
        }
        return new PreviewHeadingCapture(item, title, TitleText.FontSize, plate, artwork, picture);

        // 面板里的字不吃动画，实际尺寸就是最终尺寸；量的是它自己的版面框，不是整个面板。
        static bool Drawn(FrameworkElement element) => element.XamlRoot is not null
            && element.ActualWidth > 0 && element.ActualHeight > 0;

        Rect Bounds(FrameworkElement element)
        {
            var bounds = element.TransformToVisual(Panel).TransformBounds(
                new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return new Rect(bounds.X + offsetX, bounds.Y + offsetY, bounds.Width, bounds.Height);
        }
    }

    private void OnPlayClicked(object sender, RoutedEventArgs e)
    {
        if (CanInvoke(PlayButton)) PlayRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDetailsClicked(object sender, RoutedEventArgs e)
    {
        if (CanInvoke(DetailsButton)) DetailsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnEditSubscriptionClicked(object sender, RoutedEventArgs e)
    {
        if (CanInvoke(EditSubscriptionSlot)) EditRequested?.Invoke(this, EventArgs.Empty);
    }

    // 退场起点即作废排队的操作。指针命中与 UIA 相互独立，已展开的面板仍允许键盘操作。
    private bool CanInvoke(FrameworkElement action) => _shown
        && Panel.Visibility == Visibility.Visible && action.Visibility == Visibility.Visible;

    private static Visibility Shown(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
