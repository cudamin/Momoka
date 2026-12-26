using System.ComponentModel;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Windows.UI;

namespace Momoka.Shell.Views;

/// <summary>
/// 订阅详情的商店（简洁）卡面与外观材质即时更新。2026-12-21 用户令「移除沉浸模式和相关代码」后只剩这一档：
/// 原沉浸档的整屏图、透明面板与 <c>Showcase</c>/<c>Immersive</c> 通知一并退役。
/// </summary>
public sealed partial class MoviePilotSubscriptionPage
{
    private UiSettings _appearanceSettings = new();
    private readonly List<ControlBackgroundBrushes> _actionBackgrounds = [];
    private readonly AcrylicBrush _backdropFill = new() { TintTransitionDuration = TimeSpan.Zero };
    private readonly SolidColorBrush _backdropShade = new();
    private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibility = new();
    private readonly Windows.UI.ViewManagement.UISettings _systemAppearance = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _appearanceSystemTimer;
    private bool _lastHighContrast;
    private bool _lastAdvancedEffects;

    private void PrepareActionAppearance()
    {
        foreach (var button in DetailActions.Children.OfType<Button>().Prepend(SearchSubscription).Prepend(PlayMediaLibraryItem))
            _actionBackgrounds.Add(ControlBackgroundBrushes.ForDetail(button, lightSurface: true));
        ApplyMaterialAppearance();
    }

    private void StartMaterialWatch()
    {
        _lastHighContrast = _accessibility.HighContrast;
        _lastAdvancedEffects = _systemAppearance.AdvancedEffectsEnabled;
        _appearanceSystemTimer ??= DispatcherQueue.CreateTimer();
        _appearanceSystemTimer.Interval = TimeSpan.FromSeconds(1);
        _appearanceSystemTimer.Tick -= CheckMaterialSystem;
        _appearanceSystemTimer.Tick += CheckMaterialSystem;
        _appearanceSystemTimer.Start();
        ApplyMaterialAppearance();
    }

    private void StopMaterialWatch()
    {
        _appearanceObserved = false;
        ShellPrefs.AppearanceChanged -= OnAppearanceChanged;
        if (_appearanceSystemTimer is not { } timer) return;
        _appearanceSystemTimer = null;
        timer.Stop();
        timer.Tick -= CheckMaterialSystem;
    }

    private void CheckMaterialSystem(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!ReferenceEquals(sender, _appearanceSystemTimer)) return;
        var contrast = _accessibility.HighContrast;
        var effects = _systemAppearance.AdvancedEffectsEnabled;
        if (!_appearanceObserved || contrast == _lastHighContrast && effects == _lastAdvancedEffects) return;
        _lastHighContrast = contrast;
        _lastAdvancedEffects = effects;
        PaintBackdropFade();
        ApplyMaterialAppearance();
    }

    // 背景与窄窗遮罩读背景图外观参数；操作按钮固定走商店面色，高对比度落系统实色。
    private void ApplyMaterialAppearance()
    {
        PaintStoreBackdrop();
        var heroInk = _accessibility.HighContrast
            ? _systemAppearance.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground)
            : !ThemeHost.Current.IsDark
                ? ThemeHost.ToColor(ThemeHost.Current.Colors.Text)
                : BrushColor("EgOnScrimBrush");
        MediaTitle.Foreground = new SolidColorBrush(heroInk);
        MediaMeta.Foreground = new SolidColorBrush(heroInk);
        var ui = _appearanceSettings;
        var contrast = _accessibility.HighContrast;
        var tint = contrast ? _systemAppearance.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
            : ThemeHost.ToColor(ShellPrefs.AppearanceColor(true, ui));
        tint.A = byte.MaxValue;
        var narrow = MediaViewModel.PageWidth is > 0 and < DetailHero.CompactFloor;
        var material = !narrow;
        if (contrast || !material)
        {
            _backdropShade.Color = contrast ? tint : Color.FromArgb(
                AppearanceOpacity.ScrimAlpha(DetailHero.ScrimCeiling, AppearanceOpacity.ReadingVeil), tint.R, tint.G, tint.B);
            DetailBackdropScrim.Background = _backdropShade;
        }
        else
        {
            _backdropFill.TintColor = tint;
            _backdropFill.FallbackColor = tint;
            _backdropFill.TintOpacity = AppearanceOpacity.Tint(ui.BackdropTintOpacity, UiSettings.DefaultBackdropTintOpacity);
            _backdropFill.TintLuminosityOpacity = AppearanceOpacity.Tint(ui.BackdropTintLuminosityOpacity, UiSettings.DefaultBackdropTintLuminosityOpacity);
            _backdropFill.Opacity = 1;
            _backdropFill.AlwaysUseFallback = false;
            DetailBackdropScrim.Background = _backdropFill;
        }

        ApplyActionAppearance();
    }

    private bool PrimaryAction(Control button) => button == PlayMediaLibraryItem
        || button == SearchSubscription && PlayMediaLibraryItem.Visibility != Visibility.Visible;

    private MenuFlyout? _activeActionMenu;
    private Button? _activeMenuButton;

    private void WatchActionMenu(Button anchor, MenuFlyout menu)
    {
        menu.Opening += (_, _) =>
        {
            _activeActionMenu = menu;
            _activeMenuButton = anchor;
            ApplyActionAppearance();
        };
        menu.Closed += (_, _) =>
        {
            // 另一颗按钮可能已展开，旧菜单的退场不能清除新入口的反馈。
            if (!ReferenceEquals(menu, _activeActionMenu)) return;
            _activeActionMenu = null;
            _activeMenuButton = null;
            ApplyActionAppearance();
        };
    }

    private void ApplyActionAppearance()
    {
        // 同一颗搜索键和弹层留在原树里，播放匹配结果只改变主次关系。
        var play = PlayMediaLibraryItem.Visibility == Visibility.Visible;
        Grid.SetColumn(ManagementBar, play ? 1 : 2);
        Grid.SetColumnSpan(ManagementBar, play ? 2 : 1);
        SearchSubscription.Margin = play ? default : PlayMediaLibraryItem.Margin;
        SearchSubscription.CornerRadius = play ? MoreActions.CornerRadius : PlayMediaLibraryItem.CornerRadius;
        var contrast = _accessibility.HighContrast;
        var controlTint = contrast ? _systemAppearance.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
            : ThemeHost.ToColor(ShellPrefs.AppearanceColor(false, _appearanceSettings));
        foreach (var brushes in _actionBackgrounds)
        {
            if (contrast) brushes.Apply(100, tint: controlTint);
            else if (PrimaryAction(brushes.Control)) brushes.ApplyAccentSurface();
            else
            {
                // 整组一层固定面，菜单展开期间保持对应按钮的悬停反馈。
                brushes.ApplyFixedSurface();
                if (brushes.Control.Background is AcrylicBrush rest)
                    rest.Opacity = brushes.Control == _activeMenuButton ? ControlBackgroundBrushes.FixedHover : 0;
            }
        }
        RefreshActionInk();
    }

    private void OnDetailViewChanged(object sender, ScrollViewerViewChangedEventArgs args)
    {
        RefreshActionInk();
        ScrollStoreTrailer();
    }

    // 滚动改变按钮背后的固定画面，只重算文字颜色，不重建或重置材质。
    private void RefreshActionInk()
    {
        var foreground = _accessibility.HighContrast
            ? _systemAppearance.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground) : (Color?)null;
        foreach (var brushes in _actionBackgrounds)
            brushes.ApplyDefaultForeground(foreground ?? BrushColor(PrimaryAction(brushes.Control)
                ? "EgTextOnAccentBrush" : "EgTextBrush"));
    }

    private readonly SolidColorBrush _sheetBrush = new();

    private IEnumerable<StackPanel> BodyPanels => [PeoplePanel, RecommendationsPanel, SimilarPanel];

    private void PrepareShowcase()
    {
        StoreAmbient.SizeChanged += (_, _) => UpdateOverviewWidth();
        HeroGrid.SizeChanged += (_, _) => UpdateOverviewWidth();
        HeroOverviewText.Loaded += (_, _) => UpdateOverviewWidth();
        _storeBackdropFade = new StoreBackdropFade(StoreBackdropContent, StoreBackdrop, StoreBackdropMask);
        // 2026-11-17 用户令「订阅详情页左上角也要跟媒体详情页一样的渐变」：环境底与媒体详情页同一张
        // 左右对称遮罩，左沿按右沿同一条曲线收到画布上，左上角才有一条从窗口底色升起来的渐变。
        _storeAmbientFade = new StoreBackdropFade(StoreAmbientContent, StoreAmbient, StoreAmbientMask,
            StoreBackdropFadeShape.AmbientSymmetric);
        _sheetBrush.Color = Microsoft.UI.Colors.Transparent;
        BodySheet.Background = _sheetBrush;
        DetailBackdropBand.Opacity = DetailHero.BackdropOpacity;

        // 展示卡面跟随外壳资源换色：换主题、高对比度都重铺一遍面板底。
        StoreCardMaterialSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => ApplyPlainMica());
        MicaLayerSource.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, _) => ApplyPlainMica());
    }

    private void WatchShowcaseTheme()
    {
        Loaded += (_, _) =>
        {
            ThemeHost.Changed -= OnShowcaseThemeChanged;
            ThemeHost.Changed += OnShowcaseThemeChanged;
        };
        Unloaded += (_, _) => ThemeHost.Changed -= OnShowcaseThemeChanged;
    }

    private void OnShowcaseThemeChanged(Momoka.Theming.UiTheme theme)
    {
        PaintBackdropFade();
        _sheetBrush.Color = Microsoft.UI.Colors.Transparent;
        ApplyMaterialAppearance();
        SubscribeHeart.Foreground = SubscribeBrush(MediaViewModel.IsFullySubscribed, MediaViewModel.SeasonsVisibility);
        ApplyPlainMica();
    }

    private static Color BrushColor(string key) => Application.Current is { } app
        && app.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush
        ? brush.Color
        : Color.FromArgb(255, 0xEE, 0xF2, 0xF6);

    private void OnShowcaseChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MoviePilotMediaViewModel.BackdropPending)) UpdateOverviewWidth();
        if (args.PropertyName is nameof(MoviePilotMediaViewModel.Backdrop)
            or nameof(MoviePilotMediaViewModel.PageWidth) or nameof(MoviePilotMediaViewModel.BackdropRatio)
            or nameof(MoviePilotMediaViewModel.HeroBandHeight) or nameof(MoviePilotMediaViewModel.BackdropPixels))
            PaintStoreBackdrop();
        if (args.PropertyName is nameof(MoviePilotMediaViewModel.TrailerSubject))
        {
            CloseTrailerMenu();
            UpdateStoreTrailer();
        }
    }

    private void ApplyPlainMica()
    {
        // 2026-12-21 沉浸模式退役：正文面板固定用商店卡面底，不再有透明/卡面切换。
        foreach (var panel in BodyPanels)
        {
            DetailSectionCard.Apply(panel, true, MediaViewModel.BodyPanelPadding);
            panel.Background = StoreCardMaterialSource.Background;
            panel.BorderThickness = default;
        }
        DetailSectionCard.Apply(SeasonPanel, true, MediaViewModel.BodyPanelPadding, 16);
        SeasonPanelHeader.Visibility = Visibility.Visible;
        SeasonPanel.Background = StoreCardMaterialSource.Background;
        SeasonPanel.BorderThickness = default;
        // 2026-11-28：简洁档的「其他信息」也用同一块官方实色卡片。
        HeroFacts.Background = StoreCardMaterialSource.Background;
    }

    private void SettleShowcase()
    {
        PaintStoreBackdrop();
        _sheetBrush.Color = Microsoft.UI.Colors.Transparent;
        ApplyPlainMica();
        DetailBackdropBand.Opacity = DetailHero.BackdropOpacity;
    }
}
