using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;
using Windows.Media.Playback;
using MediaSource = Windows.Media.Core.MediaSource;

namespace Momoka.Shell.Views;

/// <summary>页面决定预览资格、菜单与可用区域。每页的控制器管理预览、画面布局和延后收尾的代次。</summary>
internal sealed class StoreTrailerController(FrameworkElement page, PageViewModel viewModel,
    Grid host, Grid content, Border foundation, Border fade, FrameworkElement controls, Grid backdrop)
{
    internal required string Entry { get; init; }
    internal required Func<EmbyItem?> CurrentItem { get; init; }
    internal required Func<bool> StoreMode { get; init; }
    internal required Func<double> VerticalOffset { get; init; }
    internal required Func<bool, YouTubeSession?> Session { get; init; }
    internal required Func<string> LogDirectory { get; init; }
    internal required Action Update { get; init; }
    internal required Action Layout { get; init; }
    internal required Action RestoreStoreBackdrop { get; init; }
    internal required Action RefreshControls { get; init; }
    internal Action<MediaPlaybackItem, int>? WatchTracks { get; init; }
    internal Action? ResetTracks { get; init; }
    internal bool StopIfMissing { get; init; }
    private StoreVideoBrush Brush { get; } = new();
    private double _controlsHeight;

    private CancellationTokenSource? _storeTrailerLoad;
    private EmbyItem? _storeTrailerSubject;
    private StoreTrailerPreview? _storeTrailerPreview;
    private MediaPlayer? _storeTrailerPlayer;
    private MediaPlayerElement? _storeTrailerElement;
    private MediaSource? _storeTrailerSource;
    private int _storeTrailerGeneration;
    private EmbyItem? _storeTrailerFailed;
    private bool _storeTrailerOpened;
    private bool _storeTrailerSuspended;
    private bool _storeTrailerUserPaused;
    private bool _storeTrailerScrollPaused;
    private CancellationTokenRegistration _storeTrailerCancellation;
    private StoreYouTubePreview? _storeYouTube;
    private bool _storeYouTubeMuted = true;
    /// <summary>右上角画面那一层的淡入淡出，第一次起播时才建。</summary>
    private StoreTrailerPresence? _storeTrailerPresence;

    internal bool Suspended => _storeTrailerSuspended;
    internal bool HasPlayer => _storeTrailerPlayer is not null || _storeYouTube is not null;
    internal StoreYouTubePreview? YouTube => _storeYouTube;
    internal bool IsCurrent(int generation) => generation == _storeTrailerGeneration;
    internal void ClearFailure() => _storeTrailerFailed = null;
    // 网页播放器被浏览器暂停时按钮要反映播放实况，不能只看手动暂停标记。
    private bool Paused => _storeYouTube is { } web ? _storeTrailerOpened && !web.IsPlaying : _storeTrailerUserPaused;
    private bool Muted => _storeYouTube is not null ? _storeYouTubeMuted : _storeTrailerPlayer?.IsMuted != false;

    /// <summary>设置页修改自动预览时立即生效。页面重挂后只保留一份订阅。</summary>
    internal void WatchPreferences()
    {
        page.Loaded += (_, _) =>
        {
            ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;
            ShellPrefs.TrailerChanged += OnTrailerPreferencesChanged;
        };
        page.Unloaded += (_, _) => ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;
        // 轨道出现或收起可能改变控制排实高。只改边距，同高不再触发布局。
        controls.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Height - _controlsHeight) > 0.5) Layout();
        };
    }

    private void OnTrailerPreferencesChanged(TrailerSettings preferences)
    {
        if (!page.IsLoaded) return;
        if (page.DispatcherQueue.HasThreadAccess) Update();
        else page.DispatcherQueue.TryEnqueue(() => Update());
    }

    internal void Arrange(double pageWidth, double windowWidth, double rightMargin, double ambientHeight,
        double viewport, byte[]? frame)
    {
        // 画面大小按内容列，窗口宽只决定右侧空隙和铺满窗口的局部底。
        var window = windowWidth > 0 ? windowWidth : pageWidth;
        var gap = DetailHero.StorePreviewEdgeGap(window);
        host.Width = TrailerPreview.BackgroundWidth(pageWidth);
        host.Height = TrailerPreview.BackgroundHeight(pageWidth);
        _controlsHeight = controls.ActualHeight;
        var (top, right) = DetailHero.StoreTrailerControlsOffset(host.Height, _controlsHeight, rightMargin);
        controls.Margin = new Thickness(0, top, right, 0);
        foundation.Height = host.Height + StoreBackdropBlend.FoundationTail;
        var theme = ThemeHost.Current;
        foundation.Background = Brush.ResolveFoundation(theme.Colors.Window, window, host.Width, host.Height, gap);
        // 淡墨在视频下方。按 XAML 的 Height 与 MinHeight 取较大值，再依深浅补色，避免左沿接缝。
        fade.Background = Brush.Resolve(frame, theme.Colors.Window, window, ambientHeight, host.Width, host.Height,
            gap, window, Math.Max(ambientHeight, viewport), theme.IsDark);
    }

    internal void UpdateButtons(Button pause, Button mute)
    {
        var paused = Paused;
        var muted = Muted;
        SetAction(pause, paused ? "\uE768" : "\uE769", paused ? "播放预告片" : "暂停预告片");
        SetAction(mute, muted ? "\uE74F" : "\uE767", muted ? "取消预告片静音" : "预告片静音");

        static void SetAction(Button button, string glyph, string label)
        {
            if (button is AppBarButton command)
            {
                ((FontIcon)command.Icon).Glyph = glyph;
                command.Label = label;
            }
            else ((FontIcon)button.Content).Glyph = glyph;
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }
    }

    internal void SetStorePreviewActive(bool active)
    {
        _storeTrailerSuspended = !active;
        if (active) Update(); else StopStoreTrailer();
    }

    /// <summary>
    /// 用户关掉预告：标记这个条目不再自动重开，并把「加载失败」提示一起收掉。画面正放着时先收起控制排、把剧照摆回
    /// 底下，画面淡出之后才拆播放器（2026-12-01 动效审查）；还没起播就当场收干净。
    /// </summary>
    internal void CloseStoreTrailer()
    {
        _storeTrailerFailed = CurrentItem();
        if (!_storeTrailerOpened || _storeTrailerPresence is not { } presence)
        {
            StopStoreTrailer();
            viewModel.DismissNotice();
            return;
        }
        // 这一支的迟到回调（起播、失败提示、播放状态）从这一刻起一律作废，淡完再走正式的收尾。
        var generation = ++_storeTrailerGeneration;
        _storeTrailerOpened = false;
        controls.Visibility = Visibility.Collapsed;
        RestoreStoreBackdrop();
        viewModel.DismissNotice();
        presence.Dismiss(() =>
        {
            if (generation == _storeTrailerGeneration) StopStoreTrailer();
        });
    }

    /// <summary>提示条上的「登录 YouTube」：登录窗写进共享配置，回来后清掉失败标记并原地重试这支预告。</summary>
    private async Task SignInYouTubeAsync(EmbyItem subject)
    {
        if (Session(false) is not { } session) return;
        if (!await YouTubeLoginDialog.ShowAsync(page, session)) return;
        if (!page.IsLoaded || !ReferenceEquals(CurrentItem(), subject)) return;
        viewModel.DismissNotice();
        _storeTrailerFailed = null;
        Log.Info("预告", $"《{subject.Name}》已登录 YouTube，重试预告");
        Update();
    }

    internal void Start(EmbyItem subject)
    {
        var current = ReferenceEquals(subject, _storeTrailerSubject);
        if (current || ReferenceEquals(subject, _storeTrailerFailed))
        {
            Layout();
            if (current && CoversBackdrop) backdrop.Visibility = Visibility.Collapsed;
            return;
        }
        // 换片会清空两张画刷，先释放旧画面，避免刚画好就丢弃。
        StopStoreTrailer();
        Layout();
        _storeTrailerSubject = subject;
        var generation = _storeTrailerGeneration;
        _storeTrailerLoad = CancellationTokenSource.CreateLinkedTokenSource(subject.Source!.Lifetime);
        _storeTrailerCancellation = _storeTrailerLoad.Token.Register(() =>
        {
            if (generation == _storeTrailerGeneration) _storeTrailerPreview?.Cancel();
            page.DispatcherQueue.TryEnqueue(() =>
            {
                if (generation == _storeTrailerGeneration) StopStoreTrailer();
            });
        });
        _ = StartStoreTrailerAsync(subject, generation, _storeTrailerLoad.Token);
    }

    private async Task StartStoreTrailerAsync(EmbyItem subject, int generation, CancellationToken token)
    {
        StoreTrailerPreview? preview = null;
        StoreYouTubePreview? youTube = null;
        string? stage = null;
        try
        {
            preview = await StoreTrailerPreview.CreateAsync(subject, token);
            if (token.IsCancellationRequested || generation != _storeTrailerGeneration
                || !ReferenceEquals(CurrentItem(), subject) || !StoreMode() || !page.IsLoaded) return;
            stage = $"{Entry}准备预告画面";
            // 元数据/媒体准备期间文字列可能完成实测，首帧使用当前环境底坐标。
            Layout();
            if (preview is null)
            {
                var id = TrailerPreview.YouTubeId(subject);
                if (id is null)
                {
                    Log.Info(TrailerDiagnostics.Category, $"{Entry}未找到可自动播放的本地或 YouTube 预告");
                    if (StopIfMissing) Fail(subject);
                    return;
                }
                stage = $"{Entry}初始化 YouTube 预告";
                if (Session(true) is not { } session)
                {
                    Log.Warn(TrailerDiagnostics.Category, $"{stage}失败：登录服务不可用");
                    Fail(subject);
                    return;
                }
                var environment = await session.GetEnvironmentAsync(token);
                token.ThrowIfCancellationRequested();
                if (generation != _storeTrailerGeneration || !ReferenceEquals(CurrentItem(), subject)) return;
                youTube = new StoreYouTubePreview(environment);
                _storeYouTube = youTube;
                void Changed() => page.DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _storeTrailerGeneration && ReferenceEquals(_storeYouTube, youTube)) RefreshControls();
                });
                youTube.PlaybackChanged += Changed;
                youTube.CaptionsChanged += Changed;
                _storeTrailerScrollPaused = VerticalOffset() > host.Height * 0.5;
                youTube.SetActive(!_storeTrailerScrollPaused);
                content.Children.Add(youTube.Element);
                host.Visibility = Visibility.Visible;
                host.Opacity = 0;
                RefreshControls();
                stage = $"{Entry}加载 YouTube 预告";
                await youTube.StartAsync(id, Path.Combine(LogDirectory(),
                    "trailer-preview", Guid.NewGuid().ToString("N")), token, playing =>
                {
                    if (token.IsCancellationRequested || generation != _storeTrailerGeneration || subject.Source?.IsAvailable != true) return;
                    if (playing) RevealStoreTrailer();
                    else Fail(subject, youTube);
                }, Entry);
                return;
            }
            stage = $"{Entry}启动本地预告播放器";
            _storeTrailerPreview = preview;
            preview = null;
            StartStoreMedia(MediaSource.CreateFromUri(_storeTrailerPreview.Source), generation);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && generation == _storeTrailerGeneration)
            {
                // 本地预告准备和 YouTube 播放器已记录自身的失败原因。
                if (stage is not null && youTube?.FailureReported != true)
                    TrailerDiagnostics.Failed(stage, error);
                // 播放器超时/失败时，错误回调不一定跑过；预览还在树上就在收起前补一次提示。
                Fail(subject, ReferenceEquals(_storeYouTube, youTube) ? youTube : null);
            }
        }
        finally { if (preview is not null) await preview.DisposeAsync(); }
    }

    private void Fail(EmbyItem subject, StoreYouTubePreview? web = null)
    {
        var signedIn = web?.HasSession;
        _storeTrailerFailed = subject;
        StopStoreTrailer();
        if (signedIn == false) viewModel.NotifyTrailerSignInRequired(() => _ = SignInYouTubeAsync(subject));
        else if (signedIn == true) viewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
    }

    // Gallery Samples/MediaPlayerElement/MediaPlayerElementPage.xaml/.xaml.cs,
    // v2.9.3 / 14a4a1a2b8ddc527dc4a7d5f7e743d7c2bc97db7：独立播放器，无transport控件的自动播放样例。
    private void StartStoreMedia(MediaSource source, int generation)
    {
        _storeTrailerPlayer = new MediaPlayer { IsMuted = true, IsLoopingEnabled = true, AutoPlay = true };
        _storeTrailerPlayer.CommandManager.IsEnabled = false;
        _storeTrailerPlayer.MediaOpened += (_, _) => page.DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _storeTrailerGeneration && page.IsLoaded && StoreMode()) RevealStoreTrailer();
        });
        _storeTrailerPlayer.MediaFailed += (_, error) =>
        {
            var kind = error.Error;
            var hresult = error.ExtendedErrorCode?.HResult;
            page.DispatcherQueue.TryEnqueue(() =>
            {
                if (generation != _storeTrailerGeneration || _storeTrailerLoad?.IsCancellationRequested == true) return;
                TrailerDiagnostics.PlaybackFailed(Entry, kind, hresult);
                _storeTrailerFailed = _storeTrailerSubject;
                StopStoreTrailer();
                viewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
            });
        };
        _storeTrailerElement = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            IsTabStop = false
        };
        _storeTrailerElement.SetMediaPlayer(_storeTrailerPlayer);
        content.Children.Add(_storeTrailerElement);
        _storeTrailerSource = source;
        var item = new MediaPlaybackItem(source);
        WatchTracks?.Invoke(item, generation);
        _storeTrailerPlayer.Source = item;
        RefreshControls();
    }

    /// <summary>
    /// 预告真正起播：画面在剧照上面淡入，整片盖满之后才收起底下的剧照，不再一下子从剧照硬切成视频
    /// （2026-12-01 动效审查）。网页预告此前以 0 不透明度在树上加载、本地预告此前收着，两条路都从 0 淡起。
    /// </summary>
    private void RevealStoreTrailer()
    {
        Layout();
        _storeTrailerOpened = true;
        foundation.Visibility = Visibility.Visible;
        host.Visibility = Visibility.Visible;
        controls.Visibility = Visibility.Visible;
        var generation = _storeTrailerGeneration;
        (_storeTrailerPresence ??= new StoreTrailerPresence(host)).Reveal(() =>
        {
            if (generation == _storeTrailerGeneration) backdrop.Visibility = Visibility.Collapsed;
        });
        ScrollStoreTrailer();
    }

    /// <summary>预告画面已经整片盖住剧照；起播淡入还没盖满时剧照仍留在底下。</summary>
    internal bool CoversBackdrop => _storeTrailerOpened && _storeTrailerPresence?.Revealing != true;

    internal void StopStoreTrailer()
    {
        _storeTrailerGeneration++;
        _storeTrailerCancellation.Dispose();
        _storeTrailerCancellation = default;
        _storeTrailerLoad?.Cancel();
        _storeTrailerLoad?.Dispose();
        _storeTrailerLoad = null;
        _storeTrailerSubject = null;
        ResetTracks?.Invoke();
        _storeTrailerOpened = false;
        _storeTrailerUserPaused = false;
        _storeTrailerScrollPaused = false;
        _storeYouTubeMuted = true;
        _storeYouTube?.Dispose();
        _storeYouTube = null;
        _storeTrailerPresence?.Reset();
        host.Visibility = Visibility.Collapsed;
        foundation.Visibility = Visibility.Collapsed;
        foundation.Background = null;
        controls.Visibility = Visibility.Collapsed;
        Brush.Clear();
        fade.Background = null;
        var player = _storeTrailerPlayer;
        var element = _storeTrailerElement;
        var source = _storeTrailerSource;
        var preview = _storeTrailerPreview;
        _storeTrailerPlayer = null;
        _storeTrailerElement = null;
        _storeTrailerSource = null;
        _storeTrailerPreview = null;
        preview?.Cancel();
        try { player?.Pause(); if (player is not null) player.Source = null; }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        try { element?.SetMediaPlayer(null); content.Children.Clear(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        try { source?.Dispose(); }
        finally
        {
            try { player?.Dispose(); }
            finally { if (preview is not null) _ = DisposeStorePreviewAsync(preview); }
        }
        RestoreStoreBackdrop();
    }

    private static async Task DisposeStorePreviewAsync(StoreTrailerPreview preview)
    {
        try { await preview.DisposeAsync(); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    internal void TogglePause()
    {
        // 网页玩家会自己暂停（自动播放策略、缓冲或用户离开），按钮不能只按上一次内部状态取反，
        // 否则画面上已经停住时再点一次仍然发的是暂停。按实际播放状态决定这一下是暂停还是继续。
        var playing = _storeYouTube is { } youTube ? youTube.IsPlaying : !_storeTrailerUserPaused;
        _storeTrailerUserPaused = playing;
        if (_storeTrailerUserPaused || _storeTrailerScrollPaused) _storeTrailerPlayer?.Pause();
        else _storeTrailerPlayer?.Play();
        _storeYouTube?.SetActive(!_storeTrailerUserPaused && !_storeTrailerScrollPaused);
        RefreshControls();
    }

    internal void ToggleMute()
    {
        if (_storeTrailerPlayer is not null) _storeTrailerPlayer.IsMuted = !_storeTrailerPlayer.IsMuted;
        if (_storeYouTube is not null) { _storeYouTubeMuted = !_storeYouTubeMuted; _storeYouTube.Mute(_storeYouTubeMuted); }
        RefreshControls();
    }

    internal void ScrollStoreTrailer()
    {
        if (_storeTrailerPlayer is null && _storeYouTube is null) return;
        if (VerticalOffset() > content.ActualHeight * 0.5 + host.Margin.Top)
        {
            // 每一次 ViewChanged 都调一遍 Pause／PostWebMessageAsString 是白费：暂停只在下滚越过阈值的那一次
            // 有意义，之后每一帧再发一次就是往播放器和 WebView2 上各塞一条不看结果的消息，滚动越连续塞得越多。
            if (_storeTrailerScrollPaused) return;
            _storeTrailerScrollPaused = true;
            _storeTrailerPlayer?.Pause();
            _storeYouTube?.SetActive(false);
        }
        else if (_storeTrailerScrollPaused)
        {
            _storeTrailerScrollPaused = false;
            if (!_storeTrailerUserPaused) { _storeTrailerPlayer?.Play(); _storeYouTube?.SetActive(true); }
        }
    }
}
