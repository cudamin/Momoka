using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Theming;
using Windows.Media.Playback;
using MediaSource = Windows.Media.Core.MediaSource;

namespace Momoka.Shell.Views;

/// <summary>
/// 订阅详情的预告片：商店宽版式在右上角自动静音循环，沉浸档由「预告片」键列出条目。
/// 数据只从当前登录身份能看到的媒体库里取（<see cref="ViewModels.MoviePilotMediaViewModel.TrailerSubject"/>），
/// MoviePilot 的媒体详情接口本身不带预告片。
/// </summary>
public sealed partial class MoviePilotSubscriptionPage
{
    private CancellationTokenSource? _trailerLoad;
    private CancellationTokenRegistration _trailerCancellation;
    private EmbyItem? _trailerSubject;
    private EmbyItem? _trailerFailed;
    private StoreTrailerPreview? _trailerPreview;
    private MediaPlayer? _trailerPlayer;
    private MediaPlayerElement? _trailerElement;
    private MediaSource? _trailerSource;
    private StoreYouTubePreview? _trailerYouTube;
    private int _trailerGeneration;
    private bool _trailerOpened;
    private bool _trailerSuspended;
    private bool _trailerUserPaused;
    private bool _trailerScrollPaused;
    private bool _trailerYouTubeMuted = true;
    private MenuFlyout? _trailerMenu;
    private readonly StoreVideoBrush _trailerBrush = new();
    /// <summary>右上角画面那一层的淡入淡出，第一次起播时才建（同媒体详情页）。</summary>
    private StoreTrailerPresence? _trailerPresence;
    /// <summary>上回摆控制排时量到的高；为 0 表示还没排过（当时用的是兜底值）。</summary>
    private double _trailerControlsHeight;

    internal void SetStorePreviewActive(bool active)
    {
        _trailerSuspended = !active;
        if (active) UpdateStoreTrailer(); else StopStoreTrailer();
    }

    /// <summary>
    /// 设置页「界面 → 预告片 → 详情页自动播放」改完当场生效：这一页若还开着，收掉或重新接上右上角那支预告。
    /// </summary>
    private void WatchTrailerPreferences()
    {
        Loaded += (_, _) =>
        {
            ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;
            ShellPrefs.TrailerChanged += OnTrailerPreferencesChanged;
        };
        Unloaded += (_, _) => ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;
        // 同媒体详情页：控制排的顶边按它自己的高算，量到新高度后重摆一次（只改边距，同高不再触发）。
        StoreTrailerControls.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Height - _trailerControlsHeight) > 0.5) LayoutStoreTrailer();
        };
    }

    /// <summary>
    /// 用户关掉预告：同媒体详情页，画面正放着时先收起控制排、把剧照与环境底摆回底下，画面淡出之后才拆播放器
    /// （2026-12-01 动效审查）；还没起播就当场收干净。
    /// </summary>
    private void CloseStoreTrailer()
    {
        _trailerFailed = MediaViewModel.TrailerSubject;
        if (!_trailerOpened || _trailerPresence is not { } presence)
        {
            StopStoreTrailer();
            MediaViewModel.DismissNotice();
            return;
        }
        // 这一支的迟到回调（起播、失败提示、播放状态）从这一刻起一律作废，淡完再走正式的收尾。
        var generation = ++_trailerGeneration;
        _trailerOpened = false;
        StoreTrailerControls.Visibility = Visibility.Collapsed;
        RestoreStoreBackdrop();
        MediaViewModel.DismissNotice();
        presence.Dismiss(() =>
        {
            if (generation == _trailerGeneration) StopStoreTrailer();
        });
    }

    private void OnStoreTrailerClose(object sender, RoutedEventArgs args) => CloseStoreTrailer();

    /// <summary>提示条上的「登录 YouTube」：登录后清掉失败标记，原地重试这支预告。</summary>
    private async Task SignInYouTubeAsync(EmbyItem subject)
    {
        if (_request?.YouTube is not { } session) return;
        if (!await YouTubeLoginDialog.ShowAsync(this, session)) return;
        if (!IsLoaded || !ReferenceEquals(MediaViewModel.TrailerSubject, subject)) return;
        MediaViewModel.DismissNotice();
        _trailerFailed = null;
        Log.Info("预告", $"《{subject.Name}》已登录 YouTube，重试预告");
        UpdateStoreTrailer();
    }

    private void OnTrailerPreferencesChanged(TrailerSettings preferences)
    {
        if (!IsLoaded) return;
        if (DispatcherQueue.HasThreadAccess) UpdateStoreTrailer();
        else DispatcherQueue.TryEnqueue(UpdateStoreTrailer);
    }

    /// <summary>商店档、宽版式、有图有预告、自动播放开着且不是高对比度时才铺预览；其它情况一律收干净。</summary>
    internal void UpdateStoreTrailer()
    {
        var subject = MediaViewModel.TrailerSubject;
        if (_trailerSuspended || !IsLoaded || !MediaViewModel.Plain || !MediaViewModel.StoreWide
            || !ShellPrefs.Trailers.DetailAutoplay
            || _accessibility.HighContrast || subject is null || subject.Source?.IsAvailable != true
            || (subject.LocalTrailerCount is not > 0 && TrailerPreview.YouTubeId(subject) is null))
        {
            StopStoreTrailer();
            return;
        }
        LayoutStoreTrailer();

        if (ReferenceEquals(subject, _trailerSubject))
        {
            if (TrailerCoversBackdrop) StoreBackdrop.Visibility = Visibility.Collapsed;
            return;
        }
        if (ReferenceEquals(subject, _trailerFailed)) return;
        StopStoreTrailer();
        LayoutStoreTrailer();
        _trailerSubject = subject;
        var generation = _trailerGeneration;
        _trailerLoad = CancellationTokenSource.CreateLinkedTokenSource(subject.Source.Lifetime);
        _trailerCancellation = _trailerLoad.Token.Register(() =>
        {
            if (generation == _trailerGeneration) _trailerPreview?.Cancel();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation == _trailerGeneration) StopStoreTrailer();
            });
        });
        _ = StartStoreTrailerAsync(subject, generation, _trailerLoad.Token);
    }

    private void LayoutStoreTrailer()
    {
        // 同媒体详情页（2026-11-17 用户令「订阅详情页一起改」）：画面大小仍按内容列，右边那道缝按窗口宽给；
        // 视频局部底已铺满窗口，所以这里的坐标系就是窗口宽。
        var window = MediaViewModel.PageWidth > 0 ? MediaViewModel.PageWidth : MediaViewModel.StorePageWidth;
        var gap = DetailHero.StorePreviewEdgeGap(window);
        StoreTrailerHost.Width = TrailerPreview.BackgroundWidth(MediaViewModel.StorePageWidth);
        StoreTrailerHost.Height = TrailerPreview.BackgroundHeight(MediaViewModel.StorePageWidth);
        StoreTrailerHost.Margin = MediaViewModel.StorePreviewMargin;
        // 2026-11-18 同媒体详情页：控制排挂在画框右下角（用户令「移到右下」），尾部仍不替它让位。
        // 顶边按画面的高算 —— 它与画面同格，格子比画面高，VerticalAlignment=Bottom 会掉到页面底下；
        // 键高先按兜底值摆，量到真高后由 SizeChanged 再摆一次。
        _trailerControlsHeight = StoreTrailerControls.ActualHeight;
        var controlsHeight = _trailerControlsHeight > 0
            ? _trailerControlsHeight
            : DetailHero.StoreTrailerControlsRowHeight;
        StoreTrailerControls.Margin = new Thickness(0,
            Math.Max(0, StoreTrailerHost.Height - controlsHeight - DetailHero.StoreTrailerControlsInset),
            MediaViewModel.StorePreviewMargin.Right + DetailHero.StoreTrailerControlsInset, 0);
        StoreTrailerFoundation.Height = StoreTrailerHost.Height + StoreBackdropBlend.FoundationTail;
        StoreTrailerFoundation.Background = _trailerBrush.ResolveFoundation(ThemeHost.Current.Colors.Window,
            window, StoreTrailerHost.Width, StoreTrailerHost.Height, gap);
        // 同媒体详情页：叠图的端点色要把压在环境底上的淡墨补进去，否则视频左沿有一道竖直的接缝；
        // 淡墨那一格的高取 XAML 里 Height（StoreAmbientHeight）与 MinHeight（Viewport）里大的那个。
        // 深浅也一起给（2026-11-27）：深色主题横向那道浓得多，按浅色那份补色同样会露接缝。
        StoreTrailerFade.Background = _trailerBrush.Resolve(_storeAmbientBrush.Frame, ThemeHost.Current.Colors.Window,
            window, MediaViewModel.StoreAmbientHeight, StoreTrailerHost.Width, StoreTrailerHost.Height, gap,
            window, Math.Max(MediaViewModel.StoreAmbientHeight, MediaViewModel.Viewport), ThemeHost.Current.IsDark);
    }

    private async Task StartStoreTrailerAsync(EmbyItem subject, int generation, CancellationToken token)
    {
        StoreTrailerPreview? preview = null;
        StoreYouTubePreview? youTube = null;
        string? stage = null;
        try
        {
            preview = await StoreTrailerPreview.CreateAsync(subject, token);
            if (token.IsCancellationRequested || generation != _trailerGeneration
                || !ReferenceEquals(MediaViewModel.TrailerSubject, subject) || !MediaViewModel.Plain || !IsLoaded) return;
            stage = "订阅详情准备预告画面";
            LayoutStoreTrailer();
            if (preview is null)
            {
                var id = TrailerPreview.YouTubeId(subject);
                if (id is null)
                {
                    Log.Info(TrailerDiagnostics.Category, "订阅详情未找到可自动播放的本地或 YouTube 预告");
                    _trailerFailed = subject;
                    StopStoreTrailer();
                    return;
                }
                if (_request?.YouTube is not { } session)
                {
                    Log.Warn(TrailerDiagnostics.Category, "订阅详情初始化 YouTube 预告失败：登录服务不可用");
                    _trailerFailed = subject;
                    StopStoreTrailer();
                    return;
                }
                stage = "订阅详情初始化 YouTube 预告";
                var environment = await session.GetEnvironmentAsync(token);
                token.ThrowIfCancellationRequested();
                if (generation != _trailerGeneration || !ReferenceEquals(MediaViewModel.TrailerSubject, subject)) return;
                youTube = new StoreYouTubePreview(environment);
                _trailerYouTube = youTube;
                youTube.PlaybackChanged += () => DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _trailerGeneration && ReferenceEquals(_trailerYouTube, youTube)) UpdateStoreTrailerControls();
                });
                youTube.CaptionsChanged += () => DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _trailerGeneration && ReferenceEquals(_trailerYouTube, youTube)) UpdateStoreTrailerControls();
                });
                _trailerScrollPaused = DetailScroll.VerticalOffset > StoreTrailerHost.Height * 0.5;
                youTube.SetActive(!_trailerScrollPaused);
                StoreTrailerContent.Children.Add(youTube.Element);
                StoreTrailerHost.Visibility = Visibility.Visible;
                StoreTrailerHost.Opacity = 0;
                UpdateStoreTrailerControls();
                stage = "订阅详情加载 YouTube 预告";
                await youTube.StartAsync(id, Path.Combine((_request?.Paths ?? AppPaths.Default).LogDirectory,
                    "trailer-preview", Guid.NewGuid().ToString("N")), token, playing =>
                {
                    if (token.IsCancellationRequested || generation != _trailerGeneration
                        || subject.Source?.IsAvailable != true) return;
                    if (!playing)
                    {
                        var signedIn = youTube.HasSession;
                        _trailerFailed = subject;
                        StopStoreTrailer();
                        if (!signedIn)
                        {
                            MediaViewModel.NotifyTrailerSignInRequired(() => _ = SignInYouTubeAsync(subject));
                            return;
                        }
                        MediaViewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
                        return;
                    }
                    RevealStoreTrailer();
                }, "订阅详情");
                return;
            }
            stage = "订阅详情启动本地预告播放器";
            _trailerPreview = preview;
            preview = null;
            StartStoreMedia(MediaSource.CreateFromUri(_trailerPreview.Source), generation);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && generation == _trailerGeneration)
            {
                if (stage is not null && youTube?.FailureReported != true)
                    TrailerDiagnostics.Failed(stage, error);
                // 错误回调不一定跑过；预览还在树上就在收起前补一次提示。
                if (youTube is not null && ReferenceEquals(_trailerYouTube, youTube))
                {
                    var signedIn = youTube.HasSession;
                    _trailerFailed = subject;
                    StopStoreTrailer();
                    if (!signedIn)
                        MediaViewModel.NotifyTrailerSignInRequired(() => _ = SignInYouTubeAsync(subject));
                    else
                        MediaViewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
                }
                else
                {
                    _trailerFailed = subject;
                    StopStoreTrailer();
                }
            }
        }
        finally { if (preview is not null) await preview.DisposeAsync(); }
    }

    /// <summary>Gallery Samples/MediaPlayerElement/MediaPlayerElementPage.xaml：独立播放器，无传输控件。</summary>
    private void StartStoreMedia(MediaSource source, int generation)
    {
        _trailerPlayer = new MediaPlayer { IsMuted = true, IsLoopingEnabled = true, AutoPlay = true };
        _trailerPlayer.CommandManager.IsEnabled = false;
        _trailerPlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _trailerGeneration && IsLoaded && MediaViewModel.Plain) RevealStoreTrailer();
        });
        _trailerPlayer.MediaFailed += (_, error) =>
        {
            var kind = error.Error;
            var hresult = error.ExtendedErrorCode?.HResult;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation != _trailerGeneration || _trailerLoad?.IsCancellationRequested == true) return;
                TrailerDiagnostics.PlaybackFailed("订阅详情", kind, hresult);
                _trailerFailed = _trailerSubject;
                StopStoreTrailer();
                MediaViewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
            });
        };
        _trailerElement = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
            IsTabStop = false
        };
        _trailerElement.SetMediaPlayer(_trailerPlayer);
        StoreTrailerContent.Children.Add(_trailerElement);
        _trailerSource = source;
        _trailerPlayer.Source = new MediaPlaybackItem(source);
        UpdateStoreTrailerControls();
    }

    /// <summary>
    /// 预告真正起播：同媒体详情页，画面在剧照上面淡入，整片盖满之后才收起底下的剧照（2026-12-01 动效审查）；
    /// 环境底照旧垫在视频下面。网页预告此前以 0 不透明度在树上加载、本地预告此前收着，两条路都从 0 淡起。
    /// </summary>
    private void RevealStoreTrailer()
    {
        LayoutStoreTrailer();
        _trailerOpened = true;
        StoreTrailerFoundation.Visibility = Visibility.Visible;
        StoreTrailerHost.Visibility = Visibility.Visible;
        StoreTrailerControls.Visibility = Visibility.Visible;
        var generation = _trailerGeneration;
        (_trailerPresence ??= new StoreTrailerPresence(StoreTrailerHost)).Reveal(() =>
        {
            if (generation == _trailerGeneration) StoreBackdrop.Visibility = Visibility.Collapsed;
        });
        ScrollStoreTrailer();
    }

    /// <summary>预告画面已经整片盖住剧照；起播淡入还没盖满时剧照仍留在底下。</summary>
    private bool TrailerCoversBackdrop => _trailerOpened && _trailerPresence?.Revealing != true;

    private void StopStoreTrailer()
    {
        _trailerGeneration++;
        _trailerCancellation.Dispose();
        _trailerCancellation = default;
        _trailerLoad?.Cancel();
        _trailerLoad?.Dispose();
        _trailerLoad = null;
        _trailerSubject = null;
        _trailerOpened = false;
        _trailerUserPaused = false;
        _trailerScrollPaused = false;
        _trailerYouTubeMuted = true;
        _trailerYouTube?.Dispose();
        _trailerYouTube = null;
        _trailerPresence?.Reset();
        StoreTrailerHost.Visibility = Visibility.Collapsed;
        StoreTrailerFoundation.Visibility = Visibility.Collapsed;
        StoreTrailerFoundation.Background = null;
        StoreTrailerControls.Visibility = Visibility.Collapsed;
        _trailerBrush.Clear();
        StoreTrailerFade.Background = null;
        var player = _trailerPlayer;
        var element = _trailerElement;
        var source = _trailerSource;
        var preview = _trailerPreview;
        _trailerPlayer = null;
        _trailerElement = null;
        _trailerSource = null;
        _trailerPreview = null;
        preview?.Cancel();
        try { player?.Pause(); if (player is not null) player.Source = null; }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        try { element?.SetMediaPlayer(null); StoreTrailerContent.Children.Clear(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        try { source?.Dispose(); }
        finally
        {
            try { player?.Dispose(); }
            finally { if (preview is not null) _ = DisposeTrailerPreviewAsync(preview); }
        }
        RestoreStoreBackdrop();
    }

    /// <summary>剧照与环境底回到预告底下那一档；退出商店档、没有剧照或高对比度时仍收着。</summary>
    private void RestoreStoreBackdrop()
    {
        var storeShown = MediaViewModel.Plain && MediaViewModel.Backdrop is not null && !_accessibility.HighContrast;
        StoreBackdrop.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
        StoreAmbient.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
    }

    private static async Task DisposeTrailerPreviewAsync(StoreTrailerPreview preview)
    {
        try { await preview.DisposeAsync(); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private void OnStoreTrailerPause(object sender, RoutedEventArgs args)
    {
        var playing = _trailerYouTube is { } youTube ? youTube.IsPlaying : !_trailerUserPaused;
        _trailerUserPaused = playing;
        if (_trailerUserPaused || _trailerScrollPaused) _trailerPlayer?.Pause();
        else _trailerPlayer?.Play();
        _trailerYouTube?.SetActive(!_trailerUserPaused && !_trailerScrollPaused);
        UpdateStoreTrailerControls();
    }

    private void OnStoreTrailerMute(object sender, RoutedEventArgs args)
    {
        if (_trailerPlayer is not null) _trailerPlayer.IsMuted = !_trailerPlayer.IsMuted;
        if (_trailerYouTube is not null) { _trailerYouTubeMuted = !_trailerYouTubeMuted; _trailerYouTube.Mute(_trailerYouTubeMuted); }
        UpdateStoreTrailerControls();
    }

    private void UpdateStoreTrailerControls()
    {
        var paused = _trailerYouTube is { } youTube
            ? _trailerOpened && !youTube.IsPlaying
            : _trailerUserPaused;
        ((FontIcon)StoreTrailerPause.Content).Glyph = paused ? "\uE768" : "\uE769";
        var muted = _trailerYouTube is not null ? _trailerYouTubeMuted : _trailerPlayer?.IsMuted != false;
        ((FontIcon)StoreTrailerMute.Content).Glyph = muted ? "\uE74F" : "\uE767";
        var pause = paused ? "播放预告片" : "暂停预告片";
        var mute = muted ? "取消预告片静音" : "预告片静音";
        AutomationProperties.SetName(StoreTrailerPause, pause);
        AutomationProperties.SetName(StoreTrailerMute, mute);
        ToolTipService.SetToolTip(StoreTrailerPause, pause);
        ToolTipService.SetToolTip(StoreTrailerMute, mute);
    }

    private void ScrollStoreTrailer()
    {
        if (_trailerPlayer is null && _trailerYouTube is null) return;
        if (DetailScroll.VerticalOffset > StoreTrailerContent.ActualHeight * 0.5 + StoreTrailerHost.Margin.Top)
        {
            if (_trailerScrollPaused) return;
            _trailerScrollPaused = true;
            _trailerPlayer?.Pause();
            _trailerYouTube?.SetActive(false);
        }
        else if (_trailerScrollPaused)
        {
            _trailerScrollPaused = false;
            if (!_trailerUserPaused) { _trailerPlayer?.Play(); _trailerYouTube?.SetActive(true); }
        }
    }

    private void OnMediaNoticeActionClick(object sender, RoutedEventArgs e) => MediaViewModel.InvokeNoticeAction();

    private void OnTrailerButtonClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button anchor && MediaViewModel.TrailerSubject is { } subject)
            _ = ShowTrailerMenuAsync(anchor, subject);
    }

    /// <summary>
    /// 沉浸档的「预告片」：先列服务器上的本地预告（在 Momoka 里播），再列远程链接（交系统浏览器）。
    /// 商店宽版式不显示这颗键 —— 那一档预告片已经铺在右上角自动播放。
    /// </summary>
    private async Task ShowTrailerMenuAsync(Button anchor, EmbyItem subject)
    {
        _trailerMenu?.Hide();
        var menu = new MenuFlyout();
        _trailerMenu = menu;
        menu.Items.Add(new MenuFlyoutItem { Text = "正在读取预告片…", IsEnabled = false });
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trailerMenu, menu)) _trailerMenu = null;
        };
        menu.ShowAt(anchor);

        var options = new List<(string Label, EmbyItem? Item, string? Url)>();
        string? error = null;
        if (subject.LocalTrailerCount > 0 && subject.Source is { IsAvailable: true } scope
            && _pageLifetime is { } lifetime)
        {
            try
            {
                var local = await scope.ExecuteAsync((client, token) => client.GetLocalTrailersAsync(subject.Id, token),
                    lifetime.Token);
                foreach (var item in local)
                    if (item.IsPlayable && item.Id != subject.Id && item.Source?.Key == scope.Key
                        && !string.IsNullOrWhiteSpace(item.Id))
                        options.Add((string.IsNullOrWhiteSpace(item.Name) ? "预告片" : item.Name, item, null));
            }
            catch (Exception failure)
            {
                var current = !lifetime.IsCancellationRequested && scope.IsAvailable && ReferenceEquals(_trailerMenu, menu);
                if (current || failure is EmbyTokenExpiredException)
                    TrailerDiagnostics.Failed("订阅详情读取预告列表", failure, scope.Connection.ServerKind);
                if (!current) return;
                error = "读取服务器预告片失败：" + Failure.Describe(failure);
            }
        }
        foreach (var link in ItemTrailers.Remote(subject))
            options.Add((link.Name ?? "预告片", null, link.Url));

        if (!ReferenceEquals(_trailerMenu, menu)) return;
        menu.Items.Clear();
        foreach (var option in options)
        {
            var trailer = option.Item;
            var entry = new MenuFlyoutItem
            {
                Text = option.Label + (trailer is null ? " · 在浏览器打开" : " · 在 Momoka 播放")
            };
            AutomationProperties.SetAutomationId(entry, "SubscriptionTrailerOption" + menu.Items.Count);
            entry.Click += (_, _) =>
            {
                if (trailer is not null) _ = PlaySubscriptionTrailerAsync(trailer);
                else if (option.Url is { } url) _request?.Launcher?.OpenUrl(url);
            };
            menu.Items.Add(entry);
        }
        if (error is not null)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(new MenuFlyoutItem { Text = error, IsEnabled = false });
        }
        else if (menu.Items.Count == 0)
        {
            Log.Info(TrailerDiagnostics.Category, "订阅详情的预告列表为空：服务器未返回可用预告");
            menu.Items.Add(new MenuFlyoutItem { Text = "服务器未返回可用的预告片", IsEnabled = false });
        }
    }

    private async Task PlaySubscriptionTrailerAsync(EmbyItem trailer)
    {
        try
        {
            if (_request?.PlayTrailer is { } play) await play(trailer);
            else if (_request?.Play is { } playSubscribed)
                await playSubscribed(new MoviePilotPlaybackTarget(trailer, null, []));
        }
        catch (Exception error) { MediaViewModel.OperationFailed(error); }
    }
}
