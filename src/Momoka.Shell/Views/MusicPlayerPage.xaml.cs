using System.ComponentModel;
using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;
using Momoka.Theming;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 全屏音乐播放页。外壳把它当一个浮层：开合、焦点和播放栏的收起由 <see cref="ShellPage"/> 决定，
/// 页面自己只画当前这一首、把用户的操作转给 <see cref="MusicPlaybackViewModel"/>。
/// </summary>
public sealed partial class MusicPlayerPage : UserControl
{
    private readonly AccessibilitySettings _accessibility = new();
    private readonly Dictionary<string, Geometry> _iconGeometry = [];
    private HostWindow? _window;
    private SurfaceMotion? _motion;
    private bool _attached;
    private bool _seeking;
    private bool _enteredFull;
    private long _lyricsPauseUntil;
    private MusicLyricLine? _litLyric;
    private (long Intent, long Track, long Generation) _scrubOwner;

    internal event Action? CollapseRequested;

    public MusicPlayerPage()
    {
        InitializeComponent();
        VolumeButton.Click += (_, _) => VolumeToolTip.IsOpen = false;
        // 用户自己拨歌词时先别抢回滚动位；下一次换句时再看这 8 秒有没有过去。
        LyricsList.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler((_, _) => _lyricsPauseUntil = Environment.TickCount64 + 8000), true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        ThemeHost.Changed -= OnThemeChanged;
        ThemeHost.Changed += OnThemeChanged;
        ApplySurfaceAppearance();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        ThemeHost.Changed -= OnThemeChanged;
        VolumeToolTip.IsOpen = false;
    }

    private void OnThemeChanged(UiTheme _) => ApplySurfaceAppearance();

    private void ApplySurfaceAppearance()
    {
        var contrast = _accessibility.HighContrast;
        RequestedTheme = contrast ? ElementTheme.Default : ElementTheme.Dark;
        Ambient.Visibility = contrast ? Visibility.Collapsed : Visibility.Visible;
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
        _window = window;
        Bindings.Update();
        _attached = true;

        SeekSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            _seeking = true;
            _scrubOwner = ViewModel.BeginScrub();
        }), true);
        SeekSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnSeekReleased), true);
        SeekSlider.PointerCanceled += (_, _) => { _seeking = false; ViewModel.CancelScrub(); };
        SeekSlider.KeyUp += async (_, _) => { if (_attached) await ViewModel.SeekAsync(SeekSlider.Value); };
        ViewModel.PropertyChanged += OnViewModelChanged;
        ApplyLayout();
    }

    /// <summary>
    /// 打开播放页。<paramref name="covered"/> 在页面淡入、整片盖住下面之后才调（关动画时当场调），
    /// 外壳等这一刻再收起下面的内容 —— 淡入途中先收，透出来的是一片空窗。淡入途中被收起则不再调。
    /// </summary>
    internal void Open(Action? covered = null)
    {
        // 正在收起时 Visibility 还是 Visible，但 SurfaceMotion 已经不在「显示着」那一档：
        // 这一下要把退场打断，不能因为 Visibility 还亮着就直接返回（否则落定回调会把页面收掉）。
        if (Visibility == Visibility.Visible && (_motion is null || _motion.IsShown))
        {
            // 已经显示着：盖住的时刻跟着手上这一次淡入走，早已落定就是现在。
            if (_motion is null) covered?.Invoke();
            else _motion.Enter(landed: covered);
            return;
        }
        Visibility = Visibility.Visible;
        _motion ??= new SurfaceMotion(this);
        _motion.Enter(landed: covered);
        ApplyLayout();
        UpdateFullscreenChrome();
        DispatcherQueue.TryEnqueue(() =>
        {
            CollapseButton.Focus(FocusState.Programmatic);
            ScrollToActive(force: true);
        });
    }

    internal void Close()
    {
        if (Visibility != Visibility.Visible) return;
        VolumeToolTip.IsOpen = false;
        // 从播放页进的全屏，收起时还给窗口化；进页前本来就全屏的不动。
        if (_enteredFull && _window is { Fullscreen: true }) _window.Fullscreen = false;
        _enteredFull = false;
        _motion ??= new SurfaceMotion(this);
        _motion.Exit(landed: () => Visibility = Visibility.Collapsed);
    }

    public Geometry ShuffleGeometry => IconGeometry("ShuffleData");
    public Geometry RepeatGeometry(string label) => IconGeometry(label == "单曲循环" ? "RepeatOneData" : "RepeatData");
    public static Visibility RepeatIndicator(string label) => ModeIndicator(label != "顺序播放");
    public static Visibility ModeIndicator(bool enabled) => enabled ? Visibility.Visible : Visibility.Collapsed;
    public Geometry FavoriteGeometry(bool value) => IconGeometry(value ? "HeartFilledData" : "HeartData");

    public static string FavoriteLabel(bool value) => MusicPlayerBar.FavoriteLabel(value);
    public static string VolumeGlyph(bool value) => char.ConvertFromUtf32(value ? 0xE74F : 0xE767);
    public static string RepeatMenuLabel(string label) => UiText.Format("循环：{0}", UiText.Translate(label));
    public static string QueueDuration(long? ticks) => TimeFormat.Clock(ticks);

    // Geometry不能跨控件关联；播放页只为自己的PathIcon创建并复用状态路径。
    private Geometry IconGeometry(string key)
    {
        if (_iconGeometry.TryGetValue(key, out var geometry)) return geometry;
        geometry = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), Resources[key]);
        _iconGeometry.Add(key, geometry);
        return geometry;
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs args)
    {
        ApplyLayout();
        UpdateFullscreenChrome();
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs args) => ApplyLayout();

    private void ApplyLayout()
    {
        if (!_attached || ActualWidth <= 0) return;
        // 大封面或歌词仍可能撑着内容网格，收窄判据只看宿主分配给播放页的宽度。
        var width = ActualWidth;
        var height = Stage.ActualHeight;
        var lyrics = MusicPlayerLayout.ShowsLyrics(width, height);
        var cover = MusicPlayerLayout.CoverSize(width, height, Credits.ActualHeight);
        CoverFrame.Width = CoverFrame.Height = cover;
        NowPlaying.Width = Math.Max(cover, Math.Clamp(width - 48, 0, MusicPlayerLayout.MinCover));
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

        // 对称的两组辅助键，让播放键始终落在窗口中线。
        var side = width < 344 ? 32 : 40;
        var step = width < 408 ? side : 48;
        ShuffleButton.Width = RepeatButton.Width = VolumeButton.Width = QueueButton.Width = side;
        PreviousButton.Width = NextButton.Width = width < 408 ? side : 56;
        RepeatButton.Margin = new Thickness(step, 0, 0, 0);
        VolumeButton.Margin = new Thickness(0, 0, step, 0);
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
        if (_litLyric is null || Visibility != Visibility.Visible) return;
        if (previous is not null) LyricMotion.Fade(LyricText(previous), MusicLyricLine.LitOpacity, previous.ActiveOpacity);
        LyricMotion.Fade(LyricText(_litLyric), MusicLyricLine.DimOpacity, _litLyric.ActiveOpacity);
    }

    /// <summary>这一句已经实现的那一行文字；不在列表里或还没实现时为空。</summary>
    private UIElement? LyricText(MusicLyricLine line) =>
        LyricsList.ContainerFromItem(line) is ListViewItem { ContentTemplateRoot: UIElement text } ? text : null;

    /// <summary>
    /// 把正在唱的那一句送进视野。用户刚刚自己滚过就等一会儿再接管，免得每换一句都把人拽回来。
    /// 纯文本歌词没有「正在唱」，这里退到第一句，只保证换曲后回到开头。
    /// 换句时跟着滑过去；开页、换曲和刚装好歌词是重新定位，直接跳到位。
    /// </summary>
    private void ScrollToActive(bool force = false)
    {
        if (Visibility != Visibility.Visible || LyricsHost.Visibility != Visibility.Visible || !_attached) return;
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
                    if (IsLoaded && Visibility == Visibility.Visible && LyricsHost.Visibility == Visibility.Visible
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
        LyricsList.Padding = new Thickness(0, 16, 16, args.NewSize.Height / 2);
        if (Environment.TickCount64 >= _lyricsPauseUntil) ScrollToActive(force: true);
    }

    private void UpdateFullscreenChrome()
    {
        var fullscreen = _window?.Fullscreen == true;
        FullscreenIcon.Glyph = char.ConvertFromUtf32(fullscreen ? 0xE73F : 0xE740);
        var label = UiText.Translate(fullscreen ? "退出全屏" : "全屏显示");
        AutomationProperties.SetName(FullscreenButton, label);
        ToolTipService.SetToolTip(FullscreenButton, label);
    }

    private void OnCollapse(object sender, RoutedEventArgs args) => CollapseRequested?.Invoke();

    private void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CollapseRequested?.Invoke();
    }

    private void OnFullscreen(object sender, RoutedEventArgs args)
    {
        if (_window is null) return;
        _window.Fullscreen = !_window.Fullscreen;
        _enteredFull = _window.Fullscreen;
        UpdateFullscreenChrome();
        ApplyLayout();
    }

    private async void OnPrevious(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.PreviousAsync(); }
    private async void OnPlay(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.TogglePauseAsync(); }
    private async void OnTogglePause(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.TogglePauseAsync(); }
    private async void OnNext(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.NextAsync(); }
    private async void OnFavorite(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.ToggleFavoriteAsync(); }
    private async void OnMute(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.ToggleMuteAsync(); }
    private void OnShuffle(object sender, RoutedEventArgs args) { if (_attached) ViewModel.ToggleShuffle(); }
    private void OnRepeat(object sender, RoutedEventArgs args) { if (_attached) ViewModel.CycleRepeat(); }

    private void OnQueue(object sender, RoutedEventArgs args)
    {
        if (QueueButton.Flyout is { } flyout) flyout.ShowAt(QueueButton);
    }

    private async void OnStop(object sender, RoutedEventArgs args) { if (_attached) await ViewModel.StopAsync(); }

    private async void OnQueueItem(object sender, ItemClickEventArgs args)
    {
        if (_attached && args.ClickedItem is EmbyItem item) await ViewModel.SelectAsync(ViewModel.Queue.IndexOf(item));
    }

    private void OnSeek(object sender, RangeBaseValueChangedEventArgs args)
    {
        // 绑定来的 Position 只是观察值；只有指针释放或键盘操作才真正提交 seek。
    }

    private async void OnSeekReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!_attached || !_seeking) return;
        _seeking = false;
        await ViewModel.EndScrubAsync(_scrubOwner, SeekSlider.Value);
    }

    private async void OnVolume(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_attached && Math.Abs(args.NewValue - ViewModel.Volume) > 0.1) await ViewModel.SetVolumeAsync(args.NewValue);
    }

    private async void OnVolumeWheel(object sender, PointerRoutedEventArgs args)
    {
        if (!_attached || args.Handled) return;
        var properties = args.GetCurrentPoint(VolumeButton).Properties;
        if (properties.IsHorizontalMouseWheel || properties.MouseWheelDelta == 0) return;
        args.Handled = true;
        try
        {
            VolumeToolTip.IsOpen = true;
            await ViewModel.StepVolumeAsync(properties.MouseWheelDelta / 120d * 2);
        }
        catch (Exception error) { Log.Warn("音乐", "滚轮调整音量失败", error); }
    }

    private void OnVolumePointerExited(object sender, PointerRoutedEventArgs args) => VolumeToolTip.IsOpen = false;
}
