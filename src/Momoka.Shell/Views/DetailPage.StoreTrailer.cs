using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Media;
using Windows.Media.Playback;
using MediaSource = Windows.Media.Core.MediaSource;

namespace Momoka.Shell.Views;

public sealed partial class DetailPage
{
    private CancellationTokenSource? _storeTrailerLoad;
    private EmbyItem? _storeTrailerSubject;
    private StoreTrailerPreview? _storeTrailerPreview;
    private MediaPlayer? _storeTrailerPlayer;
    private MediaPlayerElement? _storeTrailerElement;
    private MediaSource? _storeTrailerSource;
    private MediaPlaybackItem? _storeTrailerItem;
    private MenuFlyout? _storeTrailerTracksMenu;
    private int _storeTrailerGeneration;
    private EmbyItem? _storeTrailerFailed;
    private bool _storeTrailerOpened;
    private bool _storeTrailerSuspended;
    private bool _storeTrailerUserPaused;
    private bool _storeTrailerScrollPaused;
    private CancellationTokenRegistration _storeTrailerCancellation;
    private StoreYouTubePreview? _storeYouTube;
    private bool _storeYouTubeMuted = true;
    private readonly StoreVideoBrush _storeVideoBrush = new();
    /// <summary>右上角画面那一层的淡入淡出，第一次起播时才建。</summary>
    private StoreTrailerPresence? _storeTrailerPresence;
    /// <summary>上回摆控制排时量到的高；为 0 表示还没排过（当时用的是兜底值）。</summary>
    private double _storeTrailerControlsHeight;

    internal void SetStorePreviewActive(bool active)
    {
        _storeTrailerSuspended = !active;
        if (active) UpdateStoreTrailer(); else StopStoreTrailer();
    }

    /// <summary>
    /// 设置页「界面 → 预告片 → 详情页自动播放」改完当场生效：这一页在设置窗口底下若还开着，收掉或重新接上
    /// 右上角那支预告，不用退出重进。订阅详情页走同一根线、同一个判据。
    /// </summary>
    private void PrepareStoreTrailerPreferences()
    {
        Loaded += (_, _) =>
        {
            ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;
            ShellPrefs.TrailerChanged += OnTrailerPreferencesChanged;
        };
        Unloaded += (_, _) => ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;
        // 控制排挂在画框右下角，顶边按它自己的高算；没量到时用的兜底值，量到后重摆一次。
        // 只改边距、不改它的大小，所以同高时不再触发，不会自己套自己。
        StoreTrailerControls.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Height - _storeTrailerControlsHeight) > 0.5) LayoutStoreTrailer();
        };
    }

    /// <summary>
    /// 用户关掉预告：标记这个条目不再自动重开，并把「加载失败」提示一起收掉。画面正放着时先收起控制排、把剧照摆回
    /// 底下，画面淡出之后才拆播放器（2026-12-01 动效审查）；还没起播就当场收干净。
    /// </summary>
    private void CloseStoreTrailer()
    {
        _storeTrailerFailed = ViewModel.CurrentItem;
        if (!_storeTrailerOpened || _storeTrailerPresence is not { } presence)
        {
            StopStoreTrailer();
            ViewModel.DismissNotice();
            return;
        }
        // 这一支的迟到回调（起播、失败提示、播放状态）从这一刻起一律作废，淡完再走正式的收尾。
        var generation = ++_storeTrailerGeneration;
        _storeTrailerOpened = false;
        StoreTrailerControls.Visibility = Visibility.Collapsed;
        RestoreStoreBackdrop();
        ViewModel.DismissNotice();
        presence.Dismiss(() =>
        {
            if (generation == _storeTrailerGeneration) StopStoreTrailer();
        });
    }

    private void OnStoreTrailerClose(object sender, RoutedEventArgs args) => CloseStoreTrailer();

    /// <summary>提示条上的「登录 YouTube」：登录窗写进共享配置，回来后清掉失败标记并原地重试这支预告。</summary>
    private async Task SignInYouTubeAsync(EmbyItem subject)
    {
        if (_request?.Services.GetService<YouTubeSession>() is not { } session) return;
        if (!await YouTubeLoginDialog.ShowAsync(this, session)) return;
        if (!IsLoaded || !ReferenceEquals(ViewModel.CurrentItem, subject)) return;
        ViewModel.DismissNotice();
        _storeTrailerFailed = null;
        Log.Info("预告", $"《{subject.Name}》已登录 YouTube，重试预告");
        UpdateStoreTrailer();
    }

    private void OnTrailerPreferencesChanged(TrailerSettings preferences)
    {
        if (!IsLoaded) return;
        if (DispatcherQueue.HasThreadAccess) UpdateStoreTrailer();
        else DispatcherQueue.TryEnqueue(UpdateStoreTrailer);
    }

    private void UpdateStoreTrailer()
    {
        var subject = ViewModel.CurrentItem;
        var wide = ViewModel.PageWidth >= DetailHero.StoreWideFloor;
        if (_storeTrailerSuspended || !IsLoaded || !ViewModel.StoreMode || !wide || _actionAccessibility.HighContrast
            || ViewModel.StoreArtSelected
            || !ShellPrefs.Trailers.DetailAutoplay
            || subject is null || subject.Source?.IsAvailable != true
            || !(ItemTrailers.HasAny(subject, subject.Source.Connection.ServerKind)
                || TrailerPreview.YouTubeId(subject) is not null))
        {
            StopStoreTrailer();
            return;
        }
        LayoutStoreTrailer();

        if (ReferenceEquals(subject, _storeTrailerSubject))
        {
            if (StoreTrailerCoversBackdrop) StoreBackdrop.Visibility = Visibility.Collapsed;
            return;
        }
        if (ReferenceEquals(subject, _storeTrailerFailed)) return;
        StopStoreTrailer();
        LayoutStoreTrailer();
        _storeTrailerSubject = subject;
        var generation = _storeTrailerGeneration;
        _storeTrailerLoad = CancellationTokenSource.CreateLinkedTokenSource(subject.Source.Lifetime);
        _storeTrailerCancellation = _storeTrailerLoad.Token.Register(() =>
        {
            if (generation == _storeTrailerGeneration) _storeTrailerPreview?.Cancel();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation == _storeTrailerGeneration) StopStoreTrailer();
            });
        });
        _ = StartStoreTrailerAsync(subject, generation, _storeTrailerLoad.Token);
    }

    private void LayoutStoreTrailer()
    {
        // 画面大小仍按内容列（2026-11-17 用户明确「不是放大背景图」）；变的只有它与窗口右边缘之间的距离：
        // 视频局部底随内容列铺满窗口（2026-11-17 起内容列与窗口同宽，见 PlaceStoreComponents 的 bleed），
        // 所以这里的坐标系就是窗口宽，右侧那道缝取 StorePreviewEdgeGap —— 窗口越宽留得越多。
        var window = ViewModel.WindowWidth > 0 ? ViewModel.WindowWidth : ViewModel.PageWidth;
        var gap = DetailHero.StorePreviewEdgeGap(window);
        StoreTrailerHost.Width = TrailerPreview.BackgroundWidth(ViewModel.PageWidth);
        StoreTrailerHost.Height = TrailerPreview.BackgroundHeight(ViewModel.PageWidth);
        // 2026-11-18 用户令「移到右下」：那排控制键在画框的右下角（上两版摆过左下与右上，用户各否一次）。
        // 尾部照旧不替它让位 —— 键在画框里面，卡片的位置与这支预告开没开播无关。
        // 顶边得自己算：这一排与画面是同一格里的兄弟，格子比画面高（下面还有信息区与尾部），
        // 靠 VerticalAlignment=Bottom 会掉到页面底下。键高先按兜底值摆，排过一遍量到真高后
        // 由 SizeChanged 再摆一次（字幕／音频那两颗会随轨道出现或收起）。
        _storeTrailerControlsHeight = StoreTrailerControls.ActualHeight;
        var controlsHeight = _storeTrailerControlsHeight > 0
            ? _storeTrailerControlsHeight
            : DetailHero.StoreTrailerControlsRowHeight;
        StoreTrailerControls.Margin = new Thickness(0,
            Math.Max(0, StoreTrailerHost.Height - controlsHeight - DetailHero.StoreTrailerControlsInset),
            ViewModel.StorePreviewMargin.Right + DetailHero.StoreTrailerControlsInset, 0);
        StoreTrailerFoundation.Height = StoreTrailerHost.Height + StoreBackdropBlend.FoundationTail;
        StoreTrailerFoundation.Background = _storeVideoBrush.ResolveFoundation(ThemeHost.Current.Colors.Window,
            window, StoreTrailerHost.Width, StoreTrailerHost.Height, gap);
        // 叠图的端点色要跟「压了淡墨之后」的环境底同值：淡墨那道在视频下面（视频不跟着变暗），
        // 所以这里得把它的尺寸一起给进去，否则视频左沿露出一道竖直的接缝。淡墨自己那一格的高取
        // XAML 里 Height（StoreAmbientHeight）与 MinHeight（Viewport）里大的那个。深浅也一起给：
        // 深色主题横向那道浓得多（2026-11-27），按浅色那份补色同样会露接缝。
        StoreTrailerFade.Background = _storeVideoBrush.Resolve(_storeAmbientBrush.Frame, ThemeHost.Current.Colors.Window,
            window, ViewModel.StoreAmbientHeight, StoreTrailerHost.Width, StoreTrailerHost.Height, gap,
            window, Math.Max(ViewModel.StoreAmbientHeight, ViewModel.Viewport), ThemeHost.Current.IsDark);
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
                || !ReferenceEquals(ViewModel.CurrentItem, subject) || !ViewModel.StoreMode || !IsLoaded) return;
            stage = "媒体详情准备预告画面";
            // 元数据/媒体准备期间文字列可能完成实测，首帧使用当前环境底坐标。
            LayoutStoreTrailer();
            if (preview is null)
            {
                var id = TrailerPreview.YouTubeId(subject);
                if (id is null)
                {
                    Log.Info(TrailerDiagnostics.Category, "媒体详情未找到可自动播放的本地或 YouTube 预告");
                    return;
                }
                stage = "媒体详情初始化 YouTube 预告";
                var environment = await _request!.Services.GetRequiredService<YouTubeSession>().GetEnvironmentAsync(token);
                token.ThrowIfCancellationRequested();
                if (generation != _storeTrailerGeneration || !ReferenceEquals(ViewModel.CurrentItem, subject)) return;
                youTube = new StoreYouTubePreview(environment);
                _storeYouTube = youTube;
                youTube.PlaybackChanged += () => DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _storeTrailerGeneration && ReferenceEquals(_storeYouTube, youTube)) UpdateStoreTrailerControls();
                });
                youTube.CaptionsChanged += () => DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _storeTrailerGeneration && ReferenceEquals(_storeYouTube, youTube)) UpdateStoreTrailerControls();
                });
                _storeTrailerScrollPaused = Body.VerticalOffset > StoreTrailerHost.Height * 0.5;
                youTube.SetActive(!_storeTrailerScrollPaused);
                StoreTrailerContent.Children.Add(youTube.Element);
                StoreTrailerHost.Visibility = Visibility.Visible;
                StoreTrailerHost.Opacity = 0;
                UpdateStoreTrailerControls();
                stage = "媒体详情加载 YouTube 预告";
                await youTube.StartAsync(id, Path.Combine(_request!.Services.GetRequiredService<Momoka.Infrastructure.AppPaths>().LogDirectory,
                    "trailer-preview", Guid.NewGuid().ToString("N")), token, playing =>
                {
                    if (token.IsCancellationRequested || generation != _storeTrailerGeneration || subject.Source?.IsAvailable != true) return;
                    if (!playing)
                    {
                        var signedIn = youTube.HasSession;
                        _storeTrailerFailed = subject;
                        StopStoreTrailer();
                        if (!signedIn)
                        {
                            ViewModel.NotifyTrailerSignInRequired(() => _ = SignInYouTubeAsync(subject));
                            return;
                        }
                        ViewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
                        return;
                    }
                    RevealStoreTrailer();
                }, "媒体详情");
                return;
            }
            stage = "媒体详情启动本地预告播放器";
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
                if (youTube is not null && ReferenceEquals(_storeYouTube, youTube))
                {
                    var signedIn = youTube.HasSession;
                    _storeTrailerFailed = subject;
                    StopStoreTrailer();
                    if (!signedIn)
                        ViewModel.NotifyTrailerSignInRequired(() => _ = SignInYouTubeAsync(subject));
                    else
                        ViewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
                }
                else
                {
                    _storeTrailerFailed = subject;
                    StopStoreTrailer();
                }
            }
        }
        finally { if (preview is not null) await preview.DisposeAsync(); }
    }

    // Gallery Samples/MediaPlayerElement/MediaPlayerElementPage.xaml/.xaml.cs,
    // v2.9.3 / 14a4a1a2b8ddc527dc4a7d5f7e743d7c2bc97db7：独立播放器，无transport控件的自动播放样例。
    private void StartStoreMedia(MediaSource source, int generation)
    {
        _storeTrailerPlayer = new MediaPlayer { IsMuted = true, IsLoopingEnabled = true, AutoPlay = true };
        _storeTrailerPlayer.CommandManager.IsEnabled = false;
        _storeTrailerPlayer.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _storeTrailerGeneration && IsLoaded && ViewModel.StoreMode) RevealStoreTrailer();
        });
        _storeTrailerPlayer.MediaFailed += (_, error) =>
        {
            var kind = error.Error;
            var hresult = error.ExtendedErrorCode?.HResult;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation != _storeTrailerGeneration || _storeTrailerLoad?.IsCancellationRequested == true) return;
                TrailerDiagnostics.PlaybackFailed("媒体详情", kind, hresult);
                _storeTrailerFailed = _storeTrailerSubject;
                StopStoreTrailer();
                ViewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);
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
        StoreTrailerContent.Children.Add(_storeTrailerElement);
        _storeTrailerSource = source;
        _storeTrailerItem = new MediaPlaybackItem(_storeTrailerSource);
        _storeTrailerItem.AudioTracksChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _storeTrailerGeneration) UpdateStoreTrailerControls();
        });
        _storeTrailerItem.TimedMetadataTracksChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _storeTrailerGeneration)
            {
                _storeTrailerTracksMenu?.Hide();
                if (_storeTrailerItem is { } item)
                    foreach (var index in SubtitleTracks()) item.TimedMetadataTracks.SetPresentationMode((uint)index, TimedMetadataTrackPresentationMode.Hidden);
                UpdateStoreTrailerControls();
            }
        });
        _storeTrailerPlayer.Source = _storeTrailerItem;
        UpdateStoreTrailerControls();

    }


    /// <summary>
    /// 预告真正起播：画面在剧照上面淡入，整片盖满之后才收起底下的剧照，不再一下子从剧照硬切成视频
    /// （2026-12-01 动效审查）。网页预告此前以 0 不透明度在树上加载、本地预告此前收着，两条路都从 0 淡起。
    /// </summary>
    private void RevealStoreTrailer()
    {
        LayoutStoreTrailer();
        _storeTrailerOpened = true;
        StoreTrailerFoundation.Visibility = Visibility.Visible;
        StoreTrailerHost.Visibility = Visibility.Visible;
        StoreTrailerControls.Visibility = Visibility.Visible;
        var generation = _storeTrailerGeneration;
        (_storeTrailerPresence ??= new StoreTrailerPresence(StoreTrailerHost)).Reveal(() =>
        {
            if (generation == _storeTrailerGeneration) StoreBackdrop.Visibility = Visibility.Collapsed;
        });
        ScrollStoreTrailer();
    }

    /// <summary>预告画面已经整片盖住剧照；起播淡入还没盖满时剧照仍留在底下。</summary>
    private bool StoreTrailerCoversBackdrop => _storeTrailerOpened && _storeTrailerPresence?.Revealing != true;

    /// <summary>剧照回到预告底下那一档；高对比度或视图模型不给剧照时仍收着。</summary>
    private void RestoreStoreBackdrop() =>
        StoreBackdrop.Visibility = _actionAccessibility.HighContrast ? Visibility.Collapsed : ViewModel.StoreBackdropVisibility;

    private void StopStoreTrailer()
    {
        _storeTrailerGeneration++;
        _storeTrailerCancellation.Dispose();
        _storeTrailerCancellation = default;
        _storeTrailerLoad?.Cancel();
        _storeTrailerLoad?.Dispose();
        _storeTrailerLoad = null;
        _storeTrailerSubject = null;
        _storeTrailerItem = null;
        _storeTrailerTracksMenu?.Hide();
        _storeTrailerTracksMenu = null;
        _storeTrailerOpened = false;
        _storeTrailerUserPaused = false;
        _storeTrailerScrollPaused = false;
        _storeYouTubeMuted = true;
        _storeYouTube?.Dispose();
        _storeYouTube = null;
        _storeTrailerPresence?.Reset();
        StoreTrailerHost.Visibility = Visibility.Collapsed;
        StoreTrailerFoundation.Visibility = Visibility.Collapsed;
        StoreTrailerFoundation.Background = null;
        StoreTrailerControls.Visibility = Visibility.Collapsed;
        _storeVideoBrush.Clear();
        StoreTrailerFade.Background = null;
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
        try { element?.SetMediaPlayer(null); StoreTrailerContent.Children.Clear(); }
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

    private void OnStoreTrailerPause(object sender, RoutedEventArgs args)
    {
        // 网页玩家会自己暂停（自动播放策略、缓冲或用户离开），按钮不能只按上一次内部状态取反，
        // 否则画面上已经停住时再点一次仍然发的是暂停。按实际播放状态决定这一下是暂停还是继续。
        var playing = _storeYouTube is { } youTube ? youTube.IsPlaying : !_storeTrailerUserPaused;
        _storeTrailerUserPaused = playing;
        if (_storeTrailerUserPaused || _storeTrailerScrollPaused) _storeTrailerPlayer?.Pause();
        else _storeTrailerPlayer?.Play();
        _storeYouTube?.SetActive(!_storeTrailerUserPaused && !_storeTrailerScrollPaused);
        UpdateStoreTrailerControls();
    }

    private void OnStoreTrailerMute(object sender, RoutedEventArgs args)
    {
        if (_storeTrailerPlayer is not null) _storeTrailerPlayer.IsMuted = !_storeTrailerPlayer.IsMuted;
        if (_storeYouTube is not null) { _storeYouTubeMuted = !_storeYouTubeMuted; _storeYouTube.Mute(_storeYouTubeMuted); }
        UpdateStoreTrailerControls();
    }

    private void UpdateStoreTrailerControls()
    {
        var youTube = _storeYouTube;
        // 网页预告以播放器回报的状态为准：取消静音被浏览器拦下时画面会停住，按钮必须跟着变成「播放」。
        var paused = youTube is not null
            ? _storeTrailerOpened && !youTube.IsPlaying
            : _storeTrailerUserPaused;
        ((FontIcon)StoreTrailerPause.Icon).Glyph = paused ? "\uE768" : "\uE769";
        var muted = youTube is not null ? _storeYouTubeMuted : _storeTrailerPlayer?.IsMuted != false;
        ((FontIcon)StoreTrailerMute.Icon).Glyph = muted ? "\uE74F" : "\uE767";
        StoreTrailerSubtitles.Visibility = SubtitleTracks().Any() || (youTube?.Captions.Count ?? 0) > 0
            ? Visibility.Visible : Visibility.Collapsed;
        StoreTrailerAudio.Visibility = _storeTrailerItem?.AudioTracks.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var pause = paused ? "播放预告片" : "暂停预告片";
        var mute = muted ? "取消预告片静音" : "预告片静音";
        StoreTrailerPause.Label = pause;
        StoreTrailerMute.Label = mute;
        AutomationProperties.SetName(StoreTrailerSubtitles, "选择预告片字幕");
        AutomationProperties.SetName(StoreTrailerAudio, "选择预告片音频");
        AutomationProperties.SetName(StoreTrailerPause, pause);
        AutomationProperties.SetName(StoreTrailerMute, mute);
        ToolTipService.SetToolTip(StoreTrailerPause, pause);
        ToolTipService.SetToolTip(StoreTrailerMute, mute);
    }

    private IEnumerable<int> SubtitleTracks()
    {
        if (_storeTrailerItem is not { } item) yield break;
        for (var i = 0; i < item.TimedMetadataTracks.Count; i++)
            if (item.TimedMetadataTracks[i].TimedMetadataKind is Windows.Media.Core.TimedMetadataKind.Subtitle
                or Windows.Media.Core.TimedMetadataKind.Caption or Windows.Media.Core.TimedMetadataKind.ImageSubtitle) yield return i;
    }

    private void OnStoreTrailerAudio(object sender, RoutedEventArgs args)
    {
        if (_storeTrailerItem is not { } item || item.AudioTracks.Count <= 1) return;
        var menu = new MenuFlyout();
        var group = Guid.NewGuid().ToString("N");
        for (var i = 0; i < item.AudioTracks.Count; i++)
        {
            var index = i;
            var track = item.AudioTracks[i];
            var entry = new RadioMenuFlyoutItem
            {
                Text = TrackLabel(track.Label, track.Language, "音轨", i),
                GroupName = group,
                IsChecked = item.AudioTracks.SelectedIndex == i
            };
            entry.Click += (_, _) => { if (ReferenceEquals(item, _storeTrailerItem) && index < item.AudioTracks.Count) item.AudioTracks.SelectedIndex = index; };
            menu.Items.Add(entry);
        }
        ShowStoreTrackMenu(menu, StoreTrailerAudio);
    }

    private void OnStoreTrailerSubtitles(object sender, RoutedEventArgs args)
    {
        // 官方网页预告的字幕由IFrame API的captions模块提供；音轨没有对应接口，所以只列字幕。
        if (_storeYouTube is { Captions.Count: > 0 } youTube)
        {
            var web = new MenuFlyout();
            var webGroup = Guid.NewGuid().ToString("N");
            var none = new RadioMenuFlyoutItem
            {
                Text = "关闭字幕",
                GroupName = webGroup,
                IsChecked = string.IsNullOrEmpty(youTube.SelectedCaption)
            };
            none.Click += (_, _) => { if (ReferenceEquals(youTube, _storeYouTube)) youTube.SelectCaption(null); };
            web.Items.Add(none);
            foreach (var track in youTube.Captions)
            {
                var language = track.Language;
                var entry = new RadioMenuFlyoutItem
                {
                    Text = track.Name,
                    GroupName = webGroup,
                    IsChecked = string.Equals(youTube.SelectedCaption, language, StringComparison.Ordinal)
                };
                entry.Click += (_, _) => { if (ReferenceEquals(youTube, _storeYouTube)) youTube.SelectCaption(language); };
                web.Items.Add(entry);
            }
            ShowStoreTrackMenu(web, StoreTrailerSubtitles);
            return;
        }
        if (_storeTrailerItem is not { } item || !SubtitleTracks().Any()) return;
        var menu = new MenuFlyout();
        var group = Guid.NewGuid().ToString("N");
        void Select(int selected)
        {
            if (!ReferenceEquals(item, _storeTrailerItem) || selected >= item.TimedMetadataTracks.Count) return;
            foreach (var index in SubtitleTracks()) item.TimedMetadataTracks.SetPresentationMode((uint)index,
                index == selected ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.Hidden);
        }
        var off = new RadioMenuFlyoutItem
        {
            Text = "关闭字幕",
            GroupName = group,
            IsChecked = SubtitleTracks().All(index => item.TimedMetadataTracks.GetPresentationMode((uint)index) == TimedMetadataTrackPresentationMode.Hidden)
        };
        off.Click += (_, _) => Select(-1);
        menu.Items.Add(off);
        foreach (var index in SubtitleTracks())
        {
            var track = item.TimedMetadataTracks[index];
            var entry = new RadioMenuFlyoutItem
            {
                Text = TrackLabel(track.Label, track.Language, "字幕", index),
                GroupName = group,
                IsChecked = item.TimedMetadataTracks.GetPresentationMode((uint)index) == TimedMetadataTrackPresentationMode.PlatformPresented
            };
            entry.Click += (_, _) => Select(index);
            menu.Items.Add(entry);
        }
        ShowStoreTrackMenu(menu, StoreTrailerSubtitles);
    }

    private static string TrackLabel(string label, string language, string kind, int index) =>
        !string.IsNullOrWhiteSpace(label) ? label : !string.IsNullOrWhiteSpace(language) ? language : $"{kind} {index + 1}";

    private void ShowStoreTrackMenu(MenuFlyout menu, AppBarButton anchor)
    {
        _storeTrailerTracksMenu?.Hide();
        _storeTrailerTracksMenu = menu;
        menu.ShowAt(anchor);
    }

    private void ScrollStoreTrailer()
    {
        if (_storeTrailerPlayer is null && _storeYouTube is null) return;
        if (Body.VerticalOffset > StoreTrailerContent.ActualHeight * 0.5 + StoreTrailerHost.Margin.Top)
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
