using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Momoka.AniBt;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.Media;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Theming;
using Windows.UI;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

internal sealed record MoviePilotSubscriptionRequest(MoviePilotService Service, MoviePilotSubscription? Subscription,
    EmbySessionScope? PlaybackScope = null, Func<MoviePilotPlaybackTarget, Task>? Play = null, Action<string>? OpenResourceSearch = null,
    ISystemLauncher? Launcher = null, Action<MoviePilotMedia>? OpenMedia = null, MoviePilotMedia? Media = null,
    Action<TitleStrip>? SetTitleStrip = null, Action<AniBtSearchQuery>? SearchAniBt = null,
    Action<MoviePilotMedia>? Subscribed = null, ISettingsService? Settings = null,
    Func<EmbyItem, Task>? PlayTrailer = null, Momoka.Infrastructure.AppPaths? Paths = null,
    YouTubeSession? YouTube = null, Action<MoviePilotDetailSearch>? OpenDetailSearch = null);

public sealed partial class MoviePilotSubscriptionPage : Page, IShellContent
{
    private const double FactsSideWidth = 288;
    private const double FactsColumnSpacing = 24;
    private const double FactsSideBreakpoint = 960;

    private MoviePilotSubscriptionRequest? _request;
    private CancellationTokenSource? _pageLifetime;
    private bool _appearanceObserved;
    private ImageArrivalFade? _posterArrival;

    /// <summary>
    /// 封面到图淡入以当前请求为内容身份：订阅状态刷新会重读详情、解出一张新位图，同一条目只当清晰度替换落定；
    /// 换了条目（新的请求）照常淡入。
    /// </summary>
    private ImageArrivalFade CreatePosterArrival() => new(DetailPosterBrush, DetailPosterSurface, () => _request);

    internal FrameworkElement ConnectedPosterSurface => DetailPosterSurface;

    internal void SeedConnectedPoster(MoviePilotSubscriptionRequest request, Microsoft.UI.Xaml.Media.Imaging.BitmapImage picture)
    {
        if (!ReferenceEquals(_request, request) || (request.Subscription?.Media ?? request.Media) is not { } media
            || !MediaViewModel.UseConnectedPoster(media, picture)) return;
        _posterArrival?.Suppress();
        DetailPosterBrush.ImageSource = MediaViewModel.Poster;
    }

    internal bool IsConnectedPosterCurrent(MoviePilotSubscriptionRequest request, MoviePilotMedia media) =>
        ReferenceEquals(_request, request) && request.Service.IsCurrentConnection(media.ConnectionStamp)
        && MediaViewModel.Poster is { PixelWidth: > 0, PixelHeight: > 0 }
        && (MediaViewModel.HasConnectedPoster || MediaViewModel.Detail is null || MediaViewModel.Detail.Media.PosterUrl == media.PosterUrl);

    internal void ForceConnectedPosterLayout()
    {
        if (Frame is { ActualWidth: > 0 } frame) MediaViewModel.PageWidth = frame.ActualWidth;
        Bindings.Update();
        LayoutHeading(MediaViewModel.PageWidth);
        if (XamlRoot is null) return;
        try { UpdateLayout(); }
        catch (Exception) { /* 首次布局仍会重试，导航继续正常呈现。 */ }
    }

    /// <summary>在详情页完成站点选择或读取默认范围，连同影片身份交给搜索页。</summary>
    internal MoviePilotSitePickerViewModel SearchSites { get; } = new();

    /// <summary>上一次算正文两列时 BodyRow 的宽；只按宽度重算，避免高度变化回灌成布局回路。</summary>
    private double _bodyLayoutWidth = double.NaN;
    internal MoviePilotSubscriptionsViewModel ViewModel { get; } = new();
    internal MoviePilotMediaViewModel MediaViewModel { get; } = new();
    public Visibility SubscriptionVisibility => SubscriptionSectionVisibility(ViewModel.Deleted);
    public Visibility SubscriptionSectionVisibility(bool deleted) => _request?.Subscription is not null && !deleted ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// 2026-11-29 与媒体详情页统一：顶部浮层进度、封面局部流光及到图淡入。
    /// 读取期间保留真实头部，刷新不重新遮住整页；失败仍使用可重试的错误页。
    /// </summary>
    public MoviePilotSubscriptionPage()
    {
        InitializeComponent();
        StoreTrailer = CreateStoreTrailer();
        _posterArrival = CreatePosterArrival();
        // 资源搜索这一页不再自己铺结果（用户令 2026-11-22「舍弃当前的订阅详情页资源搜索界面」）：
        // 点搜索只在本页弹站点表，确认后交给外壳跳到搜索页的 MoviePilot 资源／MoviePilot 字幕。
        SearchSitePicker.Attach(SearchSites);
        SearchSitePicker.SearchOnConfirm = true;
        PaintBackdropFade();
        PrepareShowcase();
        PrepareActionAppearance();
        WatchActionMenu(SearchSubscription, (MenuFlyout)SearchSubscription.Flyout);
        PlayMediaLibraryItem.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            ApplyActionAppearance();
            LayoutActions();
        });
        foreach (var button in new[] { SearchAniBt, PlaySubscriptionTrailer })
            button.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => LayoutActions());
        foreach (var label in new[] { PlayLabel, CompactPlayLabel, SubscribeText })
            label.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => LayoutActions());
        foreach (var button in new[] { SearchSubscription, SearchAniBt, PlaySubscriptionTrailer })
        {
            AutomationProperties.SetName(button, (string)button.Content);
            ToolTipService.SetToolTip(button, button.Content);
        }
        WatchTrailerPreferences();
        WatchShowcaseTheme();
        WatchAppearance();
        DetailErrorState.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            // 说明图文与重试热区分开，刷新立刻收回旧时钟。切换主题和窗口尺寸无需重新入场。
            StopErrorMotion();
            if (DetailErrorState.Visibility != Visibility.Visible || !IsLoaded || _request is null
                || !HomeMotion.AnimationsEnabled) return;
            // 第一次从折叠展开时，ScrollViewer 模板可能还没有把说明图文接入可视树。
            if (DetailErrorCopy.IsLoaded) ShowErrorCopy();
            else DetailErrorCopy.Loaded += OnErrorCopyLoaded;
        });
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MoviePilotSubscriptionsViewModel.SelectedIdentity)
                && ViewModel.Selected is { } selected)
                MediaViewModel.SyncSubscriptionIdentity(selected.Subscription);
        };
        MediaViewModel.PropertyChanged += OnShowcaseChanged;
        MediaViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MediaViewModel.Backdrop) or nameof(MediaViewModel.DetailErrorVisibility))
                SyncTitleStrip();
            // 资料卡的「订阅季数」跟媒体详情一起读回来（见 MoviePilotMediaViewModel.SubscriptionSeasonCount）；
            // 只认读取结束那一刻，读取开始时那一拍还拿着上一部作品的计数。
            if (args.PropertyName == nameof(MediaViewModel.Busy) && !MediaViewModel.Busy)
                ViewModel.SubscribedSeasons = MediaViewModel.SubscriptionSeasonCount;
        };
    }

    /// <summary>
    /// 图下沿那道渐变 —— 与媒体详情页 <c>DetailPage.PaintBackdropFade</c> 的 <c>BackdropEdgeFade</c> 同一支：
    /// 整张图从上面透明，最后 20% 用 smoothstep 收到主题窗口色，末色与正文纸面同色，图被视口或纸面截断时
    /// 不再留下一条硬边。
    /// <para>
    /// 在代码里画而不是在标记里写停点：这一页此前一处硬编码颜色都没有，写三十几个色值会往「Shell XAML 里的
    /// 硬编码颜色只减不增」那条基线上加一大串。颜色跟主题与高对比度走（同媒体详情页）。
    /// </para>
    /// </summary>
    private void PaintBackdropFade()
    {
        var color = _accessibility.HighContrast
            ? _systemAppearance.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
            : ThemeHost.ToColor(ThemeHost.Current.Colors.Window);
        BackdropFadeBrush.GradientStops.Clear();
        BackdropFadeBrush.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(0, color.R, color.G, color.B) });
        for (var step = 0; step <= 32; step++)
        {
            var t = step / 32d;
            var alpha = (byte)Math.Round(255 * t * t * (3 - 2 * t));
            BackdropFadeBrush.GradientStops.Add(new GradientStop
            {
                Offset = 0.8 + 0.2 * t,
                Color = Color.FromArgb(alpha, color.R, color.G, color.B)
            });
        }
    }

    public object? NavigationRequest => _request is { Subscription: { } subscription } request
        ? request with { Subscription = ViewModel.Deleted ? null : ViewModel.Selected?.Subscription ?? subscription, Media = subscription.Media }
        : _request;

    private void OnDetailLoaded(object sender, RoutedEventArgs args)
    {
        LiftBackdrop();
        UpdateStoreTrailer();
    }
    private void OnDetailSizeChanged(object sender, SizeChangedEventArgs args)
    {
        LiftBackdrop();
        UpdateStoreTrailer();
    }

    /// <summary>
    /// 这一页看得见的那一段有多宽、多高 —— 背景那张画多高（<c>MoviePilotMediaViewModel.BackdropHeight</c>）
    /// 和头部那一段让开多少（<c>HeroMinHeight</c>）都问它。只有布好的滚动视图知道自己的视口，怎么用这个数
    /// 是 Core 那两支纯函数的事，不在这个处理器里。
    /// <para>
    /// 0 不写回去：首次排版或页面暂时不在台上时这一层量出来是 0，写进去会让背景图当场消失；真正布好时
    /// SizeChanged 会再量一次。
    /// </para>
    /// </summary>
    private void OnDetailScrollSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // 宽高各自写回视图模型，派生值（背景盒高、头部下限）跟着它们自己重算。正文两列的宽高由
        // BodyRow 自己的 SizeChanged 处理（见 OnBodyRowSizeChanged），这里不再顺手调版面。
        if (args.NewSize.Width > 0)
        {
            MediaViewModel.PageWidth = args.NewSize.Width;
        }
        // 卡片与侧边栏／窗口边的间距按整扇窗口（含侧栏）判「窗口最宽」：2K 最大化 2560 时左右各 300。
        var fullWidth = XamlRoot?.Size.Width ?? 0;
        if (fullWidth > 0) MediaViewModel.FullWindowWidth = fullWidth;
        LayoutHeading(MediaViewModel.PageWidth);
        ApplyMaterialAppearance();
        if (args.NewSize.Height > 0) MediaViewModel.Viewport = args.NewSize.Height;
    }

    // 只用视口和可见命令计算尺寸。海报按 2:3 缩放，长片名、统计换行都不改变图片的裁切。
    private void LayoutHeading(double width)
    {
        if (width <= 0) return;
        var room = Math.Max(0, width - 2 * MediaViewModel.HeaderPadding.Left);
        const double summaryBreakpoint = 460;
        var stacked = room < summaryBreakpoint;
        var cover = Math.Round(Math.Clamp(width * 0.154, 98, 156));
        DetailPoster.Width = cover;
        DetailPoster.Height = cover * 1.5;
        HeroGrid.ColumnSpacing = Math.Clamp(width / 46, 14, 26);
        HeroGrid.Width = Math.Min(room, Math.Clamp(width * 0.49, 510, 840));
        // 统计从整行移回右栏时，先与海报下沿对齐，再随可用宽度逐步收回空隙。
        // 长标题仍由 Auto 行自行增高，不能用固定高度截掉来源链接。
        HeroInfo.RowDefinitions[0].MinHeight = Math.Max(0, DetailPoster.Height - Math.Max(0, room - summaryBreakpoint));
        // 左栏海报只参与一行测量，避免 ScrollViewer 的无限高度把跨行海报重复计入两行。
        var host = stacked ? HeroGrid : HeroInfo;
        if (!host.Children.Contains(SummaryMetrics))
        {
            (stacked ? HeroInfo : HeroGrid).Children.Remove(SummaryMetrics);
            Grid.SetColumnSpan(SummaryMetrics, stacked ? 2 : 1);
            host.Children.Add(SummaryMetrics);
        }
        var title = (double)Application.Current.Resources["EgHeaderFontSize"];
        var floor = (double)Application.Current.Resources["EgTitleFontSize"];
        var titleSize = Math.Round(Math.Clamp(width / 22, floor, title));
        InterfaceTypography.SetBaseSize(MediaTitle, titleSize, Math.Round(titleSize * 1.16));
        // 纯媒体页没有订阅状态和统计。大海报旁还能容下第三行，不必提前截掉片名。
        MediaTitle.MaxLines = _request is { Subscription: null } && cover >= 150 ? 3 : 2;
        HeroContent.Spacing = Math.Clamp((width - 360) / 200 + 5, 5, 8);
        LayoutActions();
    }

    // 文字由 WinUI 按当前字体、语言和系统缩放测量。只切换按钮的内容，保持命令、焦点和弹层锚点。
    private readonly TextBlock _measureLabel = new();

    private void LayoutActions()
    {
        var room = MediaViewModel.PageWidth - 2 * MediaViewModel.HeaderPadding.Left;
        if (room <= 0) return;
        var play = PlayMediaLibraryItem.Visibility == Visibility.Visible;
        var cell = MoreActions.Width;
        var free = room - cell * DetailActions.Children.Count(child => child.Visibility == Visibility.Visible)
            - (play ? 2 : 1) * cell - PlayMediaLibraryItem.Margin.Right;
        // 每颗先保留最小点击区，再计入图标、间隔、两侧内边距和文字多占的宽度。
        double Extra(Button button, string label, double icons, double padding)
        {
            _measureLabel.Text = label;
            _measureLabel.FontFamily = button.FontFamily;
            _measureLabel.FontSize = button == PlayMediaLibraryItem ? PlayLabel.FontSize : button.FontSize;
            _measureLabel.FontWeight = button.FontWeight;
            _measureLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Max(0, Math.Ceiling(_measureLabel.DesiredSize.Width + icons + 2 * padding - cell));
        }
        bool Fit(Button button, string label, double icons, double padding)
        {
            if (button.Visibility != Visibility.Visible || string.IsNullOrEmpty(label)) return false;
            var extra = Extra(button, label, icons, padding);
            if (extra > free) return false;
            free -= extra;
            return true;
        }

        // 电影的心形是直接切换订阅。先为动词留位置，空间差一点时均匀收紧两颗按钮的内边距。
        var movie = MediaViewModel.MovieSubscription is not null;
        var inset = 0d;
        if (movie && play)
        {
            var excess = Extra(PlayMediaLibraryItem, PlayLabel.Text, 23, 18) + Extra(ChooseSubscribeSeasons, SubscribeText.Text, 24, 14) - free;
            if (excess is > 0 and <= 28) inset = Math.Ceiling(excess / 4);
        }
        var playPadding = 18 - inset;
        var subscribePadding = 14 - inset;
        var showPlay = Fit(PlayMediaLibraryItem, PlayLabel.Text, 23, playPadding);
        var compact = !showPlay && Fit(PlayMediaLibraryItem, CompactPlayLabel.Text, 23, 8);
        PlayLabel.Visibility = FactVisibility(showPlay);
        CompactPlayLabel.Visibility = FactVisibility(compact);
        PlayMediaLibraryItem.Padding = showPlay ? new Thickness(playPadding, 0, playPadding, 0) : compact ? new Thickness(8, 0, 8, 0) : default;
        var showSubscribe = movie && Fit(ChooseSubscribeSeasons, SubscribeText.Text, 24, subscribePadding);
        SetAction(SearchSubscription, Fit(SearchSubscription, (string)SearchSubscription.Content, 45, 14), "SearchSymbol", "EgSearchActionContent");
        if (!movie) showSubscribe = Fit(ChooseSubscribeSeasons, SubscribeText.Text, 24, subscribePadding);
        ChooseSubscribeSeasons.Padding = showSubscribe ? new Thickness(subscribePadding, 0, subscribePadding, 0) : default;
        SubscribeText.Visibility = FactVisibility(showSubscribe);
        SetAction(PlaySubscriptionTrailer, Fit(PlaySubscriptionTrailer, (string)PlaySubscriptionTrailer.Content, 24, 14), "TrailerSymbol", "EgTrailerActionContent");
        SetAction(SearchAniBt, Fit(SearchAniBt, (string)SearchAniBt.Content, 24, 14), "SiteSymbol", "EgSiteSearchActionContent");
    }

    private void SetAction(Button button, bool showText, string symbol, string full)
    {
        var template = (DataTemplate)Resources[showText ? full : symbol];
        if (ReferenceEquals(button.ContentTemplate, template)) return;
        button.ContentTemplate = template;
        button.Padding = showText ? new Thickness(14, 0, 14, 0) : default;
    }

    private void OnHeroContentSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Height > 0) MediaViewModel.HeroBandHeight = args.NewSize.Height + HeroBlock.Margin.Bottom;
    }

    private void LiftBackdrop()
    {
        if (XamlRoot?.Content is not UIElement root) return;
        var lift = Math.Max(0, TransformToVisual(root).TransformPoint(default).Y);

        // 头部那一段让开的高度是「图的下沿折进滚动内容坐标」，所以要减掉这一截（赶在提前返回之前写：
        // 换主题、面包屑显隐都会挪它，而那些时候边距未必变）。
        MediaViewModel.HeaderLift = lift;
        // 简洁档不再有页面级的局部材质要挪（2026-11-12 起底是外壳那块画布，它本来就铺满窗口）；
        // 只有背景图那一层还要顶到窗口上沿。
        if (Math.Abs(DetailBackdropRoot.Margin.Top + lift) > 0.5)
            DetailBackdropRoot.Margin = new Thickness(0, -lift, 0, 0);
    }

    // 多个出品国家、公司和平台在同一格内自然折行，不让每个短名称都独占一整行。
    public static string FactValue(string value) => value.ReplaceLineEndings(Localization.UiText.Translate("、"));
    public static Visibility FactVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility TextVisibility(string text) => FactVisibility(!string.IsNullOrWhiteSpace(text));
    public static Visibility ReleaseCountryVisibility(string country) => FactVisibility(country.Length > 0);
    public static HorizontalAlignment FactAlignment(bool cloud, string country) => cloud || country.Length > 0
        ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
    private void OnBodyRowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // 只认宽度：ApplyBodyLayout 会调整资料卡的位置，正文高度跟着变；要是高度变化也回
        // 到这里，就成了「自己改版面 → 自己再算一遍」的回路，拖边框或切模式时能打成 LayoutCycle。
        if (args.NewSize.Width <= 0) return;
        if (!double.IsNaN(_bodyLayoutWidth) && Math.Abs(args.NewSize.Width - _bodyLayoutWidth) < 0.5) return;
        _bodyLayoutWidth = args.NewSize.Width;
        ApplyBodyLayout(args.NewSize.Width);
    }

    private void OnOverviewTrimmedChanged(object sender, object args) =>
        MediaViewModel.OverviewTrimmed = ((TextBlock)sender).IsTextTrimmed;

    private void ApplyBodyLayout(double width)
    {
        var series = (_request?.Subscription?.Media ?? _request?.Media)?.Type == "电视剧";
        var side = series && width >= FactsSideBreakpoint;
        // 单列剧集页把同一份资料紧接在季区之后，不让三条推荐货架隔开订阅摘要。
        // Attach 时页面还没进可视树，Parent 可能为空。只移动资料卡，选季、剧集和货架保留原实例。
        var inline = series && !side;
        if (inline != BodyFlow.Children.Contains(HeroFacts))
        {
            var source = inline ? BodyRow.Children : BodyFlow.Children;
            source.Remove(HeroFacts);
            if (inline) BodyFlow.Children.Insert(1, HeroFacts);
            else BodyRow.Children.Add(HeroFacts);
        }
        Grid.SetRow(BodyFlow, series ? 0 : 1);
        Grid.SetColumn(HeroFacts, side ? 1 : 0);
        FactsColumn.Width = side ? new GridLength(FactsSideWidth) : new GridLength(0);
        // 窄窗右列宽 0 时列间距也跟着归零：留 24 的话左列会比改动前窄一截，600 宽下的集行会被挤到换行。
        BodyRow.ColumnSpacing = side ? FactsColumnSpacing : 0;
        BodyRow.RowSpacing = series ? 0 : MediaViewModel.BodySheetSpacing;
        MediaViewModel.WideLayout = side;
    }

    public static Brush SubscribeBrush(bool fullySubscribed, Visibility seasons) =>
        (Brush)Application.Current.Resources[fullySubscribed && seasons == Visibility.Visible ? "EgDangerBrush" : "EgTextBrush"];

    /// <summary>
    /// 设置 → 详情页外观里那条「显示模式」改了：这一页和电影／剧／季详情页一样当场跟上，不要求重开页面。
    /// 设置窗口在另一条线上喊这一声，所以照详情页那一支把落定排回 UI 线程。
    /// </summary>
    private void WatchAppearance()
    {
        Loaded += (_, _) =>
        {
            _appearanceObserved = true;
            StartMaterialWatch();
            SettleShowcase();
            ShellPrefs.AppearanceChanged -= OnAppearanceChanged;
            ShellPrefs.AppearanceChanged += OnAppearanceChanged;
        };
        Unloaded += (_, _) =>
        {
            StopMaterialWatch();
            StopErrorMotion();
        };
    }

    private void OnErrorCopyLoaded(object sender, RoutedEventArgs args)
    {
        DetailErrorCopy.Loaded -= OnErrorCopyLoaded;
        if (DetailErrorState.Visibility == Visibility.Visible && _request is not null) ShowErrorCopy();
    }

    private void ShowErrorCopy() => HomeMotion.RevealSection(DetailErrorCopy, 160, 8);

    private void StopErrorMotion()
    {
        DetailErrorCopy.Loaded -= OnErrorCopyLoaded;
        HomeMotion.Stop(DetailErrorCopy);
    }

    private void OnAppearanceChanged(UiSettings ui)
    {
        if (!_appearanceObserved) return;
        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyDisplayMode(ui);
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appearanceObserved) ApplyDisplayMode(ui);
        });
    }

    /// <summary>设置变了：把当前外观设置写回并重铺卡面、材质与标题条（2026-12-21 起不再有显示模式开关）。</summary>
    private void ApplyDisplayMode(UiSettings ui)
    {
        _appearanceSettings = ui;
        ApplyMaterialAppearance();
        SettleShowcase();
        SyncTitleStrip();
    }

    /// <summary>标题栏那一行字：商店版式由页面自己上底色。</summary>
    private void SyncTitleStrip() => _request?.SetTitleStrip?.Invoke(TitleStrip.PagePainted);

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is MoviePilotSubscriptionRequest request) Attach(request);
    }

    internal void Attach(MoviePilotSubscriptionRequest request)
    {
        _posterArrival ??= CreatePosterArrival();
        CloseTrailerMenu();
        _pageLifetime?.Cancel(); _pageLifetime?.Dispose(); _pageLifetime = new();
        _request = request;
        MediaViewModel.PropertyChanged -= OnShowcaseChanged;
        MediaViewModel.PropertyChanged += OnShowcaseChanged;
        var media = request.Subscription?.Media ?? request.Media;
        if (media is null) return;
        if (request.Subscription is not null) ViewModel.Attach(request.Service, request.Subscription);
        else ViewModel.Cancel();
        ViewModel.AttachPlayback(request.PlaybackScope, request.Play);
        ViewModel.AttachSearch(request.OpenResourceSearch is null ? null : SearchSubscriptionEpisode);
        ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, request.Service)));
        MediaViewModel.Attach(request.Service, media, request.Subscription?.EpisodeGroup ?? "",
            search: (season, episode) => _ = SearchResourcesAsync(season, episode), subscribe: season => _ = ChooseSeasonsAsync(season));
        MediaViewModel.AttachPlayback(request.PlaybackScope);
        // 换到另一条订阅时先收起上一部作品的季数，读完这一部的订阅列表再写回（见构造函数里的 Busy 监听）。
        ViewModel.SubscribedSeasons = 0;
        // 只有订阅详情才接这一颗；从搜索/推荐打开的纯媒体页没有订阅，也没有可交给 AniBT 的那条路。
        MediaViewModel.AniBtSearch = request.Subscription is not null && request.SearchAniBt is not null;
        MediaViewModel.OpenMedia = request.OpenMedia;
        MediaViewModel.OpenPerson = url => request.Launcher?.OpenUrl(url);
        // 外观设置跟着请求走；没带设置（探针、旧入口）时按出厂值。
        _appearanceSettings = request.Settings?.Settings.Ui ?? new UiSettings();
        // 订阅详情才把订阅视图模型交给季列表：匹配季号的折叠栏改装文件统计；纯媒体详情的季浏览照旧。
        MediaSeasons.Attach(MediaViewModel, request.Subscription is null ? null : ViewModel);
        Bindings.Update();
        // 尺寸没变时 SizeChanged 不会再发一次，这里按当前实际宽度补算一遍。尚未排版时读到 0，
        // 随后的 SizeChanged 会把它纠正过来。
        LayoutHeading(MediaViewModel.PageWidth);
        ApplyBodyLayout(BodyRow.ActualWidth);
        _bodyLayoutWidth = BodyRow.ActualWidth > 0 ? BodyRow.ActualWidth : double.NaN;
        ApplyMaterialAppearance();
        SettleShowcase();
        MoviePilotPosterTransition.Attach(this, request, media);
        SyncTitleStrip();
        if (request.Subscription is not null) _ = ViewModel.ReloadAsync();
        _ = MediaViewModel.ReloadAsync();
    }

    /// <summary>
    /// 操作排末尾的「更多」提供编辑和管理订阅的入口。
    /// <para>
    /// **这一层不再折叠**（用户令 2026-10-12：「订阅页面的更多按钮不要折叠，去掉重复的选项」，随后指明说的是
    /// 「管理订阅」那一条）：原先「管理订阅」是一个 <c>MenuFlyoutSubItem</c>，摊开之后里面还有一条「暂停」一条
    /// 「重置」与外面那两条是同一个动作，而「媒体详情」在这页上与「文件统计」同去一处（都滚到订阅季的折叠栏）。
    /// 现在整组摊平成一层：暂停／恢复订阅、重置订阅、编辑、搜索、文件统计（只电视剧）、刷新，末尾一条分隔线后
    /// 是取消订阅 —— 重复的两条去掉，「媒体详情」由落点准确的「文件统计」替掉（电影上它本来无处可去）。
    /// </para>
    /// <para>
    /// 摊平之后这一份与封面更多键上的那一份（<see cref="MoviePilotSubscriptionMenu.Fill"/>）不再是同一组项：
    /// 封面那边点「媒体详情」是打开这一页，这儿是滚到折叠栏，两处的落点本来就不同，不再共用一个集合。
    /// </para>
    /// <para>
    /// 菜单现开现造：暂停那颗的文案跟着当前订阅状态走（「暂停订阅」／「恢复订阅」），可用性跟着
    /// <see cref="MoviePilotSubscriptionsViewModel.CanManage"/>，两者都会在页面停留期间变；菜单是一次性的
    /// 浮层，没必要挂一套绑定去追它。「刷新」什么时候都在 —— 纯媒体详情（没有订阅）也要靠它重读。
    /// </para>
    /// <para>
    /// 单独留一个方法给探针走：那颗键点下去弹出来的就是这一份，探针据此断言收起来的是哪几项，不必去按浮层。
    /// </para>
    /// </summary>
    internal MenuFlyout BuildMoreMenu()
    {
        var menu = MoviePilotMenuBrand.CreateDetailMenu();
        MoviePilotSubscriptionMenu.Watch(menu, _request?.Service);
        var reviewMovie = MovieNeedsReview;
        var manage = !reviewMovie && ViewModel.CanWriteSelected;
        if (reviewMovie)
            Add("核对后继续", "\uE946", MediaViewModel.CanInteract, (_, _) => { _ = ReviewMovieAsync(); });
        if (SubscriptionVisibility == Visibility.Visible)
        {
            if (!reviewMovie && ViewModel.Selected is { } selected && ViewModel.NeedsReview(selected))
                Add("核对后继续", "\uE946", ViewModel.CanManage, OnReviewSubscription);
            Add(ViewModel.DetailPauseLabel, ViewModel.DetailPaused ? "\uE768" : "\uE769", manage, OnTogglePause);
            Add("重置订阅", "\uE777", manage, OnReset);
            Add("编辑", "\uE70F", manage, OnEdit);
            Add("搜索", "\uE721", manage, OnSearchSubscription);
            // 「文件统计」只在电视剧上有落点：它滚到订阅季折叠栏里那份统计。电影那块独立面板已按用户令
            // （2026-10-12）删掉，这一项在电影上无处可去，跟着一起收起（不是置灰）。
            if (MediaSeasons.HasSubscriptionFiles) Add("文件统计", "\uE9F9", true, OnOpenFilesSection);
            Add("刷新", "\uE72C", true, OnRefreshDetails);
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("取消订阅", "\uE74D", manage, OnCancelSubscription);
        }
        else Add("刷新", "\uE72C", true, OnRefreshDetails);
        return menu;

        void Add(string text, string glyph, bool enabled, RoutedEventHandler handler)
        {
            var item = new MenuFlyoutItem { Text = Localization.UiText.Translate(text), Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            // 句柄跟封面更多键上那一份同一个写法：这两处从前共用 Fill，摊平之后各自建项，读屏名不能跟着丢。
            AutomationProperties.SetAutomationId(item, "Subscription" + text);
            MoviePilotMenuBrand.Apply(item);
            item.Click += handler;
            menu.Items.Add(item);
        }
    }

    private void OnMoreActions(object sender, RoutedEventArgs args)
    {
        if (sender is not Button anchor) return;
        var menu = BuildMoreMenu();
        WatchActionMenu(anchor, menu);
        menu.ShowAtMenuAnchor(anchor);
    }

    /// <summary>「更多」菜单的「文件统计」：展开订阅季并滚到它的折叠栏。菜单只在电视剧上给这一项 ——
    /// 电影那块独立面板已按用户令（2026-10-12）删掉，没有可滚过去的地方。</summary>
    private void OpenFilesSection() => MediaSeasons.ShowSubscriptionFiles();

    private void OnOpenFilesSection(object sender, RoutedEventArgs args) => OpenFilesSection();

    private void OnEdit(object sender, RoutedEventArgs args) => _ = EditSubscriptionAsync();

    private async Task EditSubscriptionAsync()
    {
        if (_request is not { } request || !ViewModel.CanWriteSelected || ViewModel.Selected is not { } card) return;
        bool IsCurrent() => ReferenceEquals(_request, request) && request.Service.Available && ViewModel.Owns(card);
        try
        {
            await ViewModel.EditAsync(card,
                (subscription, save, remove) => MoviePilotSubscriptionEditor.ShowAsync(this, subscription, request.Service, save, remove));
            // 编辑器的删除也会关闭窗口。只有收到明确的删除回执后，才与菜单取消共用同一条状态刷新路径。
            if (ViewModel.Deleted && IsCurrent()) await RefreshSubscriptionStateAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (IsCurrent()) MediaViewModel.OperationFailed(error); }
    }

    /// <summary>「更多」菜单的「搜索」：立即搜这条订阅（服务端动作，可能自动加入下载，有确认）。
    /// 它与排上那颗「搜索资源」不是一回事 —— 那颗只读地打开资源窗口，不会触发订阅搜索。</summary>
    private void OnSearchSubscription(object sender, RoutedEventArgs args)
    {
        _ = ManageSubscriptionAsync(MoviePilotSubscriptionAction.Search);
    }

    /// <summary>「更多」菜单的「取消订阅」：与封面更多键上那一项同一个动作，保留已入库文件。</summary>
    private void OnCancelSubscription(object sender, RoutedEventArgs args)
    {
        _ = ManageSubscriptionAsync(MoviePilotSubscriptionAction.Delete);
    }

    private Task<bool> ConfirmMovieReviewAsync(string title, string message, string primary) => _request is { } request
        ? ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, request.Service))(title, message, primary)
        : Task.FromResult(false);

    private void OnReviewSubscription(object sender, RoutedEventArgs args)
    {
        if (ViewModel.Selected is { } card) _ = ViewModel.ReviewAsync(card);
    }

    internal async Task ManageSubscriptionAsync(MoviePilotSubscriptionAction action)
    {
        if (_request is not { } request || ViewModel.Selected is not { } card) return;
        if (await ViewModel.ManageAsync(card, action) && ReferenceEquals(_request, request)
            && action == MoviePilotSubscriptionAction.Delete) await RefreshSubscriptionStateAsync();
    }

    internal async Task RefreshSubscriptionStateAsync()
    {
        if (_request is not { } request) return;
        try
        {
            await MediaViewModel.ReloadAsync();
            if (ReferenceEquals(_request, request)) await ViewModel.RefreshAfterMediaChangesAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (ReferenceEquals(_request, request)) MediaViewModel.OperationFailed(error); }
    }

    private void OnSearch(object sender, RoutedEventArgs args) => _ = SearchResourcesAsync(null, null);

    /// <summary>
    /// 订阅详情里的番剧名交给外壳的 AniBT 窗口。这里不判断媒体类型 —— 是否显示这颗键由
    /// <see cref="MoviePilotMediaViewModel.AniBtVisibility"/> 决定，执行前再核对一次详情身份。
    /// </summary>
    private void OnSearchAniBt(object sender, RoutedEventArgs args)
    {
        if (_request is not { SearchAniBt: { } search, Subscription: not null } || MediaViewModel.Detail is not { } detail) return;
        search(new AniBtSearchQuery(detail.Media.Title, null));
    }

    private void OnSearchImdb(object sender, RoutedEventArgs args) => _ = SearchResourcesAsync(null, null, "imdbid");
    private void OnSearchSubtitles(object sender, RoutedEventArgs args) => _ = SearchSubtitlesAsync();

    private Task SearchSubtitlesAsync() => SearchFromDetailAsync(null, new(Subtitles: true));

    private Task SearchResourcesAsync(int? season, int? episode, string area = "title") =>
        SearchFromDetailAsync(season, new(area, episode));

    // 入库集来自订阅快照，不依赖媒体详情能否加载，仍按原剧名与季集拼好的关键词搜索。
    private void SearchSubscriptionEpisode(string keyword)
    {
        if (_request is not { OpenResourceSearch: { } open } request
            || ViewModel.Selected?.Subscription is not { } subscription || string.IsNullOrWhiteSpace(keyword)) return;
        _ = ConfirmPageSearchAsync(request,
            () => ViewModel.CanManage && ReferenceEquals(ViewModel.Selected?.Subscription, subscription),
            () => open(keyword));
    }

    private Task SearchFromDetailAsync(int? season, MoviePilotMediaSearchOptions options)
    {
        if (_request is not { OpenDetailSearch: { } open } request
            || !MediaViewModel.CanInteract || MediaViewModel.Detail is not { } detail
            || detail.Media.Type is not ("电影" or "电视剧") || !detail.Media.CanSubscribe) return Task.CompletedTask;
        var media = detail.Media with
        {
            Season = season ?? detail.Media.Season
            ?? request.Subscription?.Media.Season ?? request.Media?.Season
        };
        return ConfirmPageSearchAsync(request,
            () => ReferenceEquals(MediaViewModel.Detail, detail) && MediaViewModel.CanInteract
                && request.Service.IsCurrentConnection(media.ConnectionStamp),
            () => open(new(media, options, SearchSites.Selection)));
    }

    private bool _choosingSearchSites;

    private async Task ConfirmPageSearchAsync(MoviePilotSubscriptionRequest request, Func<bool> targetCurrent, Action navigate)
    {
        if (_choosingSearchSites || _pageLifetime is not { } lifetime) return;
        var token = lifetime.Token;
        bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(_request, request)
            && request.Service.Available && targetCurrent();
        _choosingSearchSites = true;
        try
        {
            SearchSites.Attach(request.Service);
            if (!IsCurrent() || !await SearchSitePicker.ConfirmSearchAsync()) return;
            if (!IsCurrent()) return;
            await SearchSites.PrepareSelectionAsync();
            if (!IsCurrent()) return;
            if (!SearchSites.HasSelection)
            {
                var message = SearchSites.HasPendingSelection && SearchSites.NoticeOpen
                    ? Localization.UiText.Translate("读取搜索站点失败，点击“搜索资源”重试") : SearchSites.MissingSelectionPrompt;
                MediaViewModel.OperationFailed(new InvalidOperationException(message));
                return;
            }
            navigate();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (IsCurrent()) MediaViewModel.OperationFailed(error); }
        finally { _choosingSearchSites = false; }
    }

    private void OnChooseSeasons(object sender, RoutedEventArgs args) => _ = ChooseSeasonsAsync(null);
    private void OnRefreshDetails(object sender, RoutedEventArgs args)
    {
        _ = RefreshSubscriptionStateAsync();
    }

    /// <summary>「更多」菜单里的暂停那一项：同一个动作按当前状态换说法，暂停过的订阅上它说的是「恢复订阅」
    /// （见 <c>DetailPauseLabel</c>，菜单项的文案就在 <see cref="BuildMoreMenu"/> 里现取）。</summary>
    private void OnTogglePause(object sender, RoutedEventArgs args)
    {
        if (ViewModel.Selected is { } card)
            _ = ManageSubscriptionAsync(card.Subscription.Paused ? MoviePilotSubscriptionAction.Resume : MoviePilotSubscriptionAction.Pause);
    }

    private void OnReset(object sender, RoutedEventArgs args)
    {
        _ = ManageSubscriptionAsync(MoviePilotSubscriptionAction.Reset);
    }

    public void Release()
    {
        MoviePilotPosterTransition.Release(this);
        _posterArrival?.Dispose();
        _posterArrival = null;
        CloseTrailerMenu();
        StopStoreTrailer();
        StoreTrailer.ClearFailure();
        _storeAmbientBrush.Clear();
        _storeTint.Clear();
        StoreBackdropSides.Background = null;
        _request?.SetTitleStrip?.Invoke(TitleStrip.Plain);
        _pageLifetime?.Cancel(); _pageLifetime?.Dispose(); _pageLifetime = null;
        ThemeHost.Changed -= OnShowcaseThemeChanged;
        StopMaterialWatch();
        _bodyLayoutWidth = double.NaN;
        MediaViewModel.PropertyChanged -= OnShowcaseChanged;
        StopErrorMotion();
        SearchSitePicker.ClosePopup();
        SearchSites.Cancel();
        _request = null; ViewModel.Cancel(); MediaViewModel.Cancel();
    }
    protected override void OnNavigatedFrom(NavigationEventArgs e) { Release(); base.OnNavigatedFrom(e); }
}
