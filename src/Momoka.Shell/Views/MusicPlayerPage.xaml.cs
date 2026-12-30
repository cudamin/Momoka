using System.ComponentModel;
using CommunityToolkit.WinUI;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Playback;
using Microsoft.UI.Input;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;
using Momoka.Theming;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 整窗音乐播放页。外壳把它当一个浮层：开合、焦点和播放栏的收起由 <see cref="ShellPage"/> 决定，
/// 页面自己只画当前这一首、把用户的操作转给 <see cref="MusicPlaybackViewModel"/>。
/// 打开期间浏览标题栏与系统标题栏都收起，页顶的 WindowBar 承担拖窗和窗口四键
/// （收起播放页、最小化、最大化/还原、关闭）；关闭键交给 <see cref="HostWindow.Close"/> 正常收尾。
/// </summary>
public sealed partial class MusicPlayerPage : UserControl
{
    private readonly AccessibilitySettings _accessibility = new();
    public MusicControlIcons Icons { get; } = new();
    private HostWindow? _window;
    private SurfaceMotion? _motion;
    private bool _attached;
    private Pointer? _dragPointer;
    private long _lyricsPauseUntil;
    private MusicLyricLine? _litLyric;
    private MusicArtworkCrossfade? _artworkCrossfade;
    private MusicArtworkCrossfade? _ambientCrossfade;
    private MusicArtworkTransition? _artworkTransition;
    private DispatcherTimer? _contrastWatch;
    private string? _lastTrackIdentity;
    private long _favoriteVisit;

    internal bool IsArtworkConnected => _artworkTransition?.IsRunning == true;
    internal Microsoft.UI.Xaml.Media.Animation.Storyboard? CoverFade => _artworkCrossfade?.CurrentBoard;
    internal Microsoft.UI.Xaml.Media.Animation.Storyboard? AmbientFade => _ambientCrossfade?.CurrentBoard;
    internal Image ArtworkImage => CoverImage;
    internal Image FormerArtwork => FormerCover;

    internal event Action? CollapseRequested;

    public MusicPlayerPage()
    {
        InitializeComponent();
        ((SolidColorBrush)Resources["MusicWindowCloseHoverBrush"]).Color = ThemeHost.ToColor(PlayerPalette.CloseRed);
        ((SolidColorBrush)Resources["MusicWindowClosePressedBrush"]).Color = ThemeHost.ToColor(PlayerPalette.CloseRedPressed);
        CardArtwork.SuppressArrival(Ambient);
        CardArtwork.SetRealized(Ambient, false);
        VolumeButton.Click += (_, _) => VolumeToolTip.IsOpen = false;
        if (VolumeButton.Flyout is { } volumeFlyout)
        {
            volumeFlyout.Opening += (_, _) => { VolumeToolTip.IsOpen = false; ToolTipService.SetToolTip(VolumeButton, null); };
            volumeFlyout.Closed += (_, _) => ToolTipService.SetToolTip(VolumeButton, VolumeToolTip);
        }
        // 用户自己拨歌词时先别抢回滚动位；下一次换句时再看这 8 秒有没有过去。
        LyricsList.ContainerContentChanging += (_, args) =>
        {
            if (args.InRecycleQueue) LyricMotion.Stop(LyricTextIn(args.ItemContainer));
        };
        LyricsList.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler((_, _) => _lyricsPauseUntil = Environment.TickCount64 + 8000), true);
        GettingFocus += (_, args) => { if (!IsHitTestVisible) args.TryCancel(); };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        ThemeHost.Changed -= OnThemeChanged;
        ThemeHost.Changed += OnThemeChanged;
        if (_attached && _motion?.IsShown == true && Visibility == Visibility.Visible) BeginInput();
        WatchSurfaceAppearance();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        ThemeHost.Changed -= OnThemeChanged;
        EndInput();
        EndFeedback();
    }

    private void OnThemeChanged(UiTheme _) => ApplySurfaceAppearance(_accessibility.HighContrast);

    private void WatchSurfaceAppearance()
    {
        ApplySurfaceAppearance(_accessibility.HighContrast);
        if (!_attached || Visibility != Visibility.Visible || _motion?.IsShown != true) return;
        // 桌面版 HighContrastChanged 可能拒绝订阅，沿用详情页仅在显示期间按秒核对的做法。
        if (_contrastWatch is null)
        {
            _contrastWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _contrastWatch.Tick += CheckContrast;
        }
        _contrastWatch.Start();
    }

    private void CheckContrast(object? sender, object args)
    {
        if (_contrastWatch?.IsEnabled != true) return;
        var contrast = _accessibility.HighContrast;
        if (contrast != (Ambient.Visibility == Visibility.Collapsed)) ApplySurfaceAppearance(contrast);
    }

    private void ApplySurfaceAppearance(bool contrast)
    {
        RequestedTheme = contrast ? ElementTheme.Default : ElementTheme.Dark;
        Ambient.Visibility = contrast ? Visibility.Collapsed : Visibility.Visible;
        if (contrast) _ambientCrossfade?.Cancel();
        CardArtwork.SetRealized(Ambient, !contrast && _attached && Visibility == Visibility.Visible && _motion?.IsShown != false);
        if (Resources is ResourceDictionary root
            && root.ThemeDictionaries.TryGetValue("Dark", out var darkEntry)
            && darkEntry is ResourceDictionary dark
            && dark.TryGetValue("MusicPageGlassBrush", out var brush)
            && brush is AcrylicBrush glass)
            glass.AlwaysUseFallback = !ThemeHost.TransparencyEnabled;
    }

    public MusicPlaybackViewModel ViewModel { get; private set; } = null!;

    internal void Attach(MusicPlaybackViewModel viewModel, HostWindow window)
    {
        if (_attached) return;
        ViewModel = viewModel;
        VolumePanel.Attach(viewModel);
        _window = window;
        Bindings.Update();
        _lastTrackIdentity = ViewModel.CurrentKey;
        _artworkCrossfade = new MusicArtworkCrossfade(CoverImage, FormerCover, this, () => ViewModel.CurrentKey);
        _ambientCrossfade = new MusicArtworkCrossfade(Ambient, FormerAmbient, this, () => ViewModel.CurrentKey, ambient: true);
        _artworkTransition = new MusicArtworkTransition();
        _attached = true;

        _window.GeometryChanged += OnWindowGeometryChanged;
        AttachSeekInput();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ApplyLayout();
        UpdateWindowChrome();
    }

    /// <summary>
    /// 打开播放页。<paramref name="covered"/> 在页面淡入、整片盖住下面之后才调（关动画时当场调），
    /// 外壳等这一刻再收起下面的内容 —— 淡入途中先收，透出来的是一片空窗。淡入途中被收起则不再调。
    /// </summary>
    internal void Open(Action? covered = null)
    {
        if (!_attached) return;
        // 正在收起时 Visibility 还是 Visible，但 SurfaceMotion 已经不在「显示着」那一档：
        // 这一下要把退场打断，不能因为 Visibility 还亮着就直接返回（否则落定回调会把页面收掉）。
        if (Visibility == Visibility.Visible && (_motion is null || _motion.IsShown))
        {
            // 已经显示着：盖住的时刻跟着手上这一次淡入走，早已落定就是现在。
            if (_motion is null) covered?.Invoke();
            else _motion.Enter(landed: covered);
            return;
        }
        BeginInput();
        _motion ??= new SurfaceMotion(this);
        _motion.Enter(landed: covered);
        // 关闭时已撤销行时钟。原地重开也要从当前句交给下一句，不能只点亮新行。
        _litLyric = ViewModel.ActiveLyric;
        WatchSurfaceAppearance();
        ApplyLayout();
        UpdateWindowChrome();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_attached || _motion?.IsShown != true || !IsLoaded) return;
            CollapseButton.Focus(FocusState.Programmatic);
            ScrollToActive(force: true);
        });
    }

    internal void Close()
    {
        if (Visibility != Visibility.Visible) return;
        EndInput();
        EndFeedback();
        _motion ??= new SurfaceMotion(this);
        _motion.Exit(landed: () => Visibility = Visibility.Collapsed);
    }

    internal void Release()
    {
        if (!_attached) return;
        _attached = false;
        if (_window is not null) _window.GeometryChanged -= OnWindowGeometryChanged;
        EndWindowDrag();
        ViewModel.PropertyChanged -= OnViewModelChanged;
        EndInput();
        EndFeedback();
        if (_contrastWatch is not null) _contrastWatch.Tick -= CheckContrast;
        _contrastWatch = null;
        _artworkTransition?.Cancel();
        _artworkCrossfade?.Dispose();
        _ambientCrossfade?.Dispose();
    }

    private void EndFeedback()
    {
        _contrastWatch?.Stop();
        EndLyricFeedback();
        ++_favoriteVisit;
        GlyphPulse.Stop(FavoriteIcon);
        _artworkCrossfade?.Cancel();
        _ambientCrossfade?.Cancel();
        HomeMotion.Stop(TrackTitle);
        CardArtwork.SetRealized(Ambient, false);
    }

    /// <summary>先准备当前小/大封面中可用的一端；目标端显示后再调用 StartArtworkTransition。</summary>
    internal bool PrepareArtworkTransition(MusicPlayerBar bar, bool returning)
    {
        if (!_attached || _artworkTransition is null) return false;
        var source = returning ? CoverFrame : bar.ArtworkFrame;
        var sourceImage = returning ? CoverImage : bar.ArtworkImage;
        var target = returning ? bar.ArtworkFrame : CoverFrame;
        var targetImage = returning ? bar.ArtworkImage : CoverImage;
        return _artworkTransition.Prepare(source, sourceImage, target, targetImage,
            ViewModel.CurrentKey, () => ViewModel.CurrentKey);
    }

    internal void StartArtworkTransition() => _artworkTransition?.Start();

    public static Visibility ModeIndicator(bool enabled) => enabled ? Visibility.Visible : Visibility.Collapsed;

    public static string FavoriteLabel(bool value) => MusicPlayerBar.FavoriteLabel(value);
    public static string RepeatMenuLabel(string label) => UiText.Format("循环：{0}", UiText.Translate(label));

    /// <summary>页顶三颗窗口命令的读屏名与悬停提示，随界面语言切换；最大化/还原的实时换档走 UpdateWindowChrome。</summary>
    public static string WindowButtonLabel(string label) => UiText.Translate(label);
    public static string QueueDuration(long? ticks) => TimeFormat.Clock(ticks);

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs args)
    {
        ApplyLayout();
        UpdateWindowChrome();
    }

    private void OnWindowGeometryChanged() => UpdateWindowChrome();

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs args) => ApplyLayout();

    private void ApplyLayout()
    {
        if (!_attached || ActualWidth <= 0) return;
        // 大封面或歌词仍可能撑着内容网格，收窄判据只看宿主分配给播放页的宽度。
        var width = ActualWidth;
        var height = MusicPlayerLayout.StageHeight(ActualHeight);
        var lyrics = MusicPlayerLayout.ShowsLyrics(width, height);
        var cover = MusicPlayerLayout.CoverSize(width, height, Credits.ActualHeight);
        CoverFrame.Width = CoverFrame.Height = cover;
        // 短窗只缩封面，保证同列的五颗键有足够宽度。
        NowPlaying.Width = Math.Max(cover, Math.Clamp(width - 56, 0, MusicPlayerLayout.MinCover));
        if (lyrics)
        {
            LyricsHost.Width = MusicPlayerLayout.LyricsWidth(width);
            LyricsHost.Visibility = Visibility.Visible;
            Stage.ColumnDefinitions[1].Width = new GridLength(MusicPlayerLayout.Gap(width));
        }
        else
        {
            LyricsHost.Visibility = Visibility.Collapsed;
            Stage.ColumnDefinitions[1].Width = new GridLength(0);
        }

        PreviousButton.Width = NextButton.Width = NowPlaying.Width < 248 ? 40 : 56;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(MusicPlaybackViewModel.ActiveLyric):
                LightActiveLyric();
                ScrollToActive();
                break;
            case nameof(MusicPlaybackViewModel.Title):
                _lyricsPauseUntil = 0;
                DispatcherQueue.TryEnqueue(() => ScrollToActive(force: true));
                break;
            case nameof(MusicPlaybackViewModel.CurrentKey):
                EndLyricFeedback();
                ++_favoriteVisit;
                GlyphPulse.Stop(FavoriteIcon);
                _artworkTransition?.Cancel();
                var showing = _motion?.IsShown == true && Visibility == Visibility.Visible && IsLoaded;
                if (showing && CardArtwork.IsRealized(Ambient))
                    _ambientCrossfade?.TrackChanged(_lastTrackIdentity, ViewModel.CurrentKey);
                if (showing) _artworkCrossfade?.TrackChanged(_lastTrackIdentity, ViewModel.CurrentKey);
                _lastTrackIdentity = ViewModel.CurrentKey;
                if (showing && !string.IsNullOrEmpty(ViewModel.CurrentKey))
                    HomeMotion.Reveal(TrackTitle, delay: 0, durationMs: MusicArtworkCrossfade.DurationMilliseconds, distance: 6);
                break;
            case nameof(MusicPlaybackViewModel.AmbientArtwork):
                _ambientCrossfade?.WatchAmbientArrival(ViewModel.AmbientArtwork);
                break;
            case nameof(MusicPlaybackViewModel.HasLyrics):
                if (ViewModel.HasLyrics) DispatcherQueue.TryEnqueue(() => ScrollToActive(force: true));
                break;
        }
    }

    /// <summary>
    /// 换句时两行明暗交接：亮暗由绑定写定，这里只补一段从另一档过来的过渡（见 <see cref="LyricMotion"/>）。
    /// 换曲或停止把正在唱的那一句清空时不播，页面收着时也不播。
    /// </summary>
    private void LightActiveLyric()
    {
        var previous = _litLyric;
        _litLyric = ViewModel.ActiveLyric;
        if (_litLyric is null || Visibility != Visibility.Visible || _motion?.IsShown != true)
        {
            if (previous is not null) LyricMotion.Stop(LyricText(previous));
            return;
        }
        if (previous is not null) LyricMotion.Fade(LyricText(previous), MusicLyricLine.LitOpacity, previous.ActiveOpacity);
        LyricMotion.Fade(LyricText(_litLyric), MusicLyricLine.DimOpacity, _litLyric.ActiveOpacity);
    }

    private void EndLyricFeedback()
    {
        _litLyric = null;
        // 切歌和关闭时只访问已实现行；未进入视口的歌词没有时钟。
        foreach (var item in LyricsList.ItemsPanelRoot?.Children.OfType<ListViewItem>() ?? [])
            LyricMotion.Stop(LyricTextIn(item));
    }

    /// <summary>这一句已经实现的那一行文字；不在列表里或还没实现时为空。</summary>
    private UIElement? LyricText(MusicLyricLine line) =>
        LyricsList.ContainerFromItem(line) is ListViewItem item ? LyricTextIn(item) : null;

    // ListViewItemPresenter 可以另包一层。只动带 ActiveOpacity 绑定的歌词，不动容器或根面板。
    private static TextBlock? LyricTextIn(FrameworkElement item) =>
        (item as ListViewItem)?.ContentTemplateRoot as TextBlock ?? item.FindDescendant<TextBlock>();

    /// <summary>
    /// 把正在唱的那一句送进视野。用户刚刚自己滚过就等一会儿再接管，免得每换一句都把人拽回来。
    /// 纯文本歌词没有「正在唱」，这里退到第一句，只保证换曲后回到开头。
    /// 换句时跟着滑过去；开页、换曲和刚装好歌词是重新定位，直接跳到位。
    /// </summary>
    private void ScrollToActive(bool force = false)
    {
        if (Visibility != Visibility.Visible || LyricsHost.Visibility != Visibility.Visible || !_attached || _motion?.IsShown != true) return;
        var line = ViewModel.ActiveLyric ?? (ViewModel.Lyrics.Count > 0 ? ViewModel.Lyrics[0] : null);
        if (line is null) return;
        if (!force && Environment.TickCount64 < _lyricsPauseUntil) return;
        try
        {
            if (!LyricMotion.Glide(LyricsList.FindDescendant<ScrollViewer>(), LyricsList.ContainerFromItem(line) as FrameworkElement, force))
            {
                LyricsList.ScrollIntoView(line, ScrollIntoViewAlignment.Leading);
                // 跳到未实现的行时，先让 ListView 创建容器，下一帧再根据真实行高居中。
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_attached && IsLoaded && _motion?.IsShown == true && Visibility == Visibility.Visible && LyricsHost.Visibility == Visibility.Visible
                        && ReferenceEquals(line, ViewModel.ActiveLyric)
                        && Environment.TickCount64 >= _lyricsPauseUntil)
                        LyricMotion.Glide(LyricsList.FindDescendant<ScrollViewer>(), LyricsList.ContainerFromItem(line) as FrameworkElement, true);
                });
            }
        }
        catch (Exception) { /* 列表还没量过时平台会拒绝，下一次换句再试。 */ }
    }

    private void OnLyricsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_attached || args.NewSize.Height <= 0) return;
        LyricsList.Padding = new Thickness(0, 24, 16, args.NewSize.Height / 2);
        if (Environment.TickCount64 >= _lyricsPauseUntil) ScrollToActive(force: true);
    }

    /// <summary>
    /// 右上角那一颗的真实状态：最大化时显示还原图标（E923），否则显示最大化（E922）。名称与提示
    /// 同步换档，读屏和鼠标悬停问的是同一句话；窗口被系统最大化、贴靠或拉回时由 GeometryChanged 更新。
    /// </summary>
    private void UpdateWindowChrome()
    {
        var maximized = _window?.IsMaximized == true;
        MaximizeGlyph.Glyph = maximized ? "\uE923" : "\uE922";
        var label = UiText.Translate(maximized ? "还原" : "最大化");
        AutomationProperties.SetName(MaximizeButton, label);
        ToolTipService.SetToolTip(MaximizeButton, label);
    }

    private void OnCollapse(object sender, RoutedEventArgs args)
    {
        if (AcceptsInput) CollapseRequested?.Invoke();
    }

    private void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!AcceptsInput) return;
        args.Handled = true;
        CollapseRequested?.Invoke();
    }

    // ---- 页顶窗口条：最小化、最大化/还原、关闭与拖动 ------------------------------------
    // 音乐页打开时 HostWindow.PlaybackTitleBar 把整条顶栏交还给 XAML（系统三键不再画，也不响应），
    // 所以这四颗窗口键由页面自己摆；空白处也由页面拖动窗口。拖窗的按下/移动/松手沿用 PlayerPage
    // 那套屏幕坐标方案：窗口跟手时局部坐标不会变，松手后窗口才落在指针上。按钮上的按下会先被
    // Button 自己接走，不会冒泡到 WindowBar。

    private void OnMinimizeWindow(object sender, RoutedEventArgs args)
    {
        if (AcceptsInput) _window?.Minimize();
    }

    private void OnToggleMaximizeWindow(object sender, RoutedEventArgs args)
    {
        if (!AcceptsInput || _window is null) return;
        _window.ToggleMaximize();
        UpdateWindowChrome();
    }

    private void OnCloseWindow(object sender, RoutedEventArgs args) => _window?.Close();

    private void OnWindowBarPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!AcceptsInput || _window?.PlaybackTitleBar != true) return;
        var point = args.GetCurrentPoint(WindowBar);
        if (point.PointerDeviceType != PointerDeviceType.Mouse || !point.Properties.IsLeftButtonPressed) return;
        if (!Native.GetCursorPos(out var grab) || !_window.BeginDrag(grab)) return;
        _dragPointer = WindowBar.CapturePointer(args.Pointer) ? args.Pointer : null;
        args.Handled = true;
    }

    private void OnWindowBarPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_window?.Dragging != true) return;
        if (!Native.LeftButtonDown())
        {
            EndWindowDrag();
            return;
        }
        if (Native.GetCursorPos(out var cursor)) _window.DragTo(cursor);
        args.Handled = true;
    }

    private void OnWindowBarPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_window?.Dragging != true) return;
        EndWindowDrag();
        args.Handled = true;
    }

    private void OnWindowBarPointerCaptureLost(object sender, PointerRoutedEventArgs args) => EndWindowDrag();

    private void OnWindowBarPointerCanceled(object sender, PointerRoutedEventArgs args) => EndWindowDrag();

    private void EndWindowDrag()
    {
        if (_window is null) return;
        _window.EndDrag();
        if (_dragPointer is { } pointer)
        {
            _dragPointer = null;
            WindowBar.ReleasePointerCapture(pointer);
        }
    }

    private async void OnPrevious(object sender, RoutedEventArgs args) { if (AcceptsInput) await ViewModel.PreviousAsync(); }
    private async void OnTogglePause(object sender, RoutedEventArgs args) { if (AcceptsInput) await ViewModel.TogglePauseAsync(); }
    private async void OnNext(object sender, RoutedEventArgs args) { if (AcceptsInput) await ViewModel.NextAsync(); }
    private async void OnFavorite(object sender, RoutedEventArgs args)
    {
        if (!AcceptsInput) return;
        var visit = _favoriteVisit;
        try
        {
            if (await ViewModel.ToggleFavoriteAsync() && visit == _favoriteVisit && IsLoaded && _motion?.IsShown == true)
                GlyphPulse.Play(FavoriteIcon);
        }
        catch (Exception error) { Log.Warn("音乐", "播放页收藏反馈失败", error); }
    }
    private void OnShuffle(object sender, RoutedEventArgs args) { if (AcceptsInput) ViewModel.ToggleShuffle(); }
    private void OnRepeat(object sender, RoutedEventArgs args) { if (AcceptsInput) ViewModel.CycleRepeat(); }

    private void OnQueue(object sender, RoutedEventArgs args)
    {
        if (AcceptsInput && QueueButton.Flyout is { } flyout) flyout.ShowAt(QueueButton);
    }

    private async void OnStop(object sender, RoutedEventArgs args) { if (AcceptsInput) await ViewModel.StopAsync(); }

    private async void OnQueueItem(object sender, ItemClickEventArgs args)
    {
        if (AcceptsInput && args.ClickedItem is EmbyItem item) await ViewModel.SelectAsync(ViewModel.Queue.IndexOf(item));
    }

    private void OnSeek(object sender, RangeBaseValueChangedEventArgs args)
    {
        // 绑定来的 Position 只是观察值；只有指针释放或键盘操作才真正提交 seek。
    }

    private async void OnVolumeWheel(object sender, PointerRoutedEventArgs args)
    {
        if (!AcceptsInput || args.Handled) return;
        var properties = args.GetCurrentPoint(VolumeButton).Properties;
        if (MusicVolumeWheel.Step(properties.MouseWheelDelta, properties.IsHorizontalMouseWheel) is not { } step) return;
        args.Handled = true;
        try
        {
            VolumeToolTip.IsOpen = VolumeButton.Flyout?.IsOpen != true;
            await ViewModel.StepVolumeAsync(step);
        }
        catch (Exception error) { Log.Warn("音乐", "滚轮调整音量失败", error); }
    }

    private void OnVolumePointerExited(object sender, PointerRoutedEventArgs args) => VolumeToolTip.IsOpen = false;
}
