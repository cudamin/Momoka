using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;

namespace Momoka.Shell.Views;

/// <summary>
/// 订阅详情的预告片：宽版式可在右上角静音预览，手动选择不依赖自动预览开关。
/// 数据只从当前登录身份能看到的媒体库里取（<see cref="ViewModels.MoviePilotMediaViewModel.TrailerSubject"/>），
/// MoviePilot 的媒体详情接口本身不带预告片。
/// </summary>
public sealed partial class MoviePilotSubscriptionPage
{
    private MenuFlyout? _trailerMenu;
    private CancellationTokenSource? _trailerRead;
    /// <summary>上回摆控制排时量到的高；为 0 表示还没排过（当时用的是兜底值）。</summary>
    private double _trailerControlsHeight;

    internal StoreTrailerController StoreTrailer { get; }

    private StoreTrailerController CreateStoreTrailer() => new(this, MediaViewModel, StoreTrailerHost, StoreTrailerContent,
        StoreTrailerFoundation, StoreTrailerFade, StoreTrailerControls, StoreBackdrop)
    {
        Entry = "订阅详情",
        CurrentItem = () => MediaViewModel.TrailerSubject,
        StoreMode = () => MediaViewModel.Plain,
        VerticalOffset = () => DetailScroll.VerticalOffset,
        Session = _ => _request?.YouTube,
        LogDirectory = () => (_request?.Paths ?? AppPaths.Default).LogDirectory,
        StopIfMissing = true,
        Update = UpdateStoreTrailer,
        Layout = LayoutStoreTrailer,
        RestoreStoreBackdrop = RestoreStoreBackdrop,
        RefreshControls = UpdateStoreTrailerControls
    };

    internal void SetStorePreviewActive(bool active) => StoreTrailer.SetStorePreviewActive(active);
    private void StopStoreTrailer() => StoreTrailer.StopStoreTrailer();
    private void ScrollStoreTrailer() => StoreTrailer.ScrollStoreTrailer();
    private void OnStoreTrailerClose(object sender, RoutedEventArgs args) => StoreTrailer.CloseStoreTrailer();
    private void OnStoreTrailerPause(object sender, RoutedEventArgs args) => StoreTrailer.TogglePause();
    private void OnStoreTrailerMute(object sender, RoutedEventArgs args) => StoreTrailer.ToggleMute();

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
        if (StoreTrailer.Suspended || !IsLoaded || !MediaViewModel.Plain || !MediaViewModel.StoreWide
            || !ShellPrefs.Trailers.DetailAutoplay
            || _accessibility.HighContrast || subject is null || subject.Source?.IsAvailable != true
            || (subject.LocalTrailerCount is not > 0 && TrailerPreview.YouTubeId(subject) is null))
        {
            StopStoreTrailer();
            return;
        }
        StoreTrailer.Start(subject);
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
        StoreTrailerFoundation.Background = StoreTrailer.Brush.ResolveFoundation(ThemeHost.Current.Colors.Window,
            window, StoreTrailerHost.Width, StoreTrailerHost.Height, gap);
        // 同媒体详情页：叠图的端点色要把压在环境底上的淡墨补进去，否则视频左沿有一道竖直的接缝；
        // 淡墨那一格的高取 XAML 里 Height（StoreAmbientHeight）与 MinHeight（Viewport）里大的那个。
        // 深浅也一起给（2026-11-27）：深色主题横向那道浓得多，按浅色那份补色同样会露接缝。
        StoreTrailerFade.Background = StoreTrailer.Brush.Resolve(_storeAmbientBrush.Frame, ThemeHost.Current.Colors.Window,
            window, MediaViewModel.StoreAmbientHeight, StoreTrailerHost.Width, StoreTrailerHost.Height, gap,
            window, Math.Max(MediaViewModel.StoreAmbientHeight, MediaViewModel.Viewport), ThemeHost.Current.IsDark);
    }

    /// <summary>预告画面已经整片盖住剧照；起播淡入还没盖满时剧照仍留在底下。</summary>
    private bool TrailerCoversBackdrop => StoreTrailer.CoversBackdrop;

    /// <summary>剧照与环境底回到预告底下那一档；退出商店档、没有剧照或高对比度时仍收着。</summary>
    private void RestoreStoreBackdrop()
    {
        var storeShown = MediaViewModel.Plain && MediaViewModel.Backdrop is not null && !_accessibility.HighContrast;
        StoreBackdrop.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
        StoreAmbient.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateStoreTrailerControls()
    {
        var paused = StoreTrailer.Paused;
        ((FontIcon)StoreTrailerPause.Content).Glyph = paused ? "\uE768" : "\uE769";
        var muted = StoreTrailer.Muted;
        ((FontIcon)StoreTrailerMute.Content).Glyph = muted ? "\uE74F" : "\uE767";
        var pause = paused ? "播放预告片" : "暂停预告片";
        var mute = muted ? "取消预告片静音" : "预告片静音";
        AutomationProperties.SetName(StoreTrailerPause, pause);
        AutomationProperties.SetName(StoreTrailerMute, mute);
        ToolTipService.SetToolTip(StoreTrailerPause, pause);
        ToolTipService.SetToolTip(StoreTrailerMute, mute);
    }

    private void OnMediaNoticeActionClick(object sender, RoutedEventArgs e) => MediaViewModel.InvokeNoticeAction();

    private void CloseTrailerMenu()
    {
        var current = _trailerMenu;
        _trailerMenu = null;
        _trailerRead?.Cancel();
        current?.Hide();
    }

    private async void OnTrailerButtonClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button anchor || _request is not { PlaybackScope: { IsCurrent: true } playback } request
            || _pageLifetime is not { IsCancellationRequested: false } lifetime
            || MediaViewModel.TrailerSubject is not { Source: { IsAvailable: true } scope } subject
            || MediaViewModel.TrailerButtonVisibility != Visibility.Visible || scope.Key != playback.Key) return;
        try { await ShowTrailerMenuAsync(anchor, subject, scope, request, lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested || !scope.IsAvailable) { }
        catch (Exception error)
        {
            if (!ReferenceEquals(_request, request) || !ReferenceEquals(MediaViewModel.TrailerSubject, subject)) return;
            CloseTrailerMenu();
            MediaViewModel.OperationFailed(error);
        }
    }

    private async Task ShowTrailerMenuAsync(Button anchor, EmbyItem subject, EmbySessionScope scope,
        MoviePilotSubscriptionRequest request, CancellationToken lifetime)
    {
        CloseTrailerMenu();
        var menu = MoviePilotMenuBrand.CreateDetailMenu();
        _trailerMenu = menu;
        bool CurrentSubject() => IsLoaded && !lifetime.IsCancellationRequested && ReferenceEquals(request, _request)
            && ReferenceEquals(subject, MediaViewModel.TrailerSubject) && scope.IsAvailable
            && MediaViewModel.TrailerButtonVisibility == Visibility.Visible;
        bool CurrentMenu() => ReferenceEquals(menu, _trailerMenu) && CurrentSubject();

        menu.Items.Add(new MenuFlyoutItem { Text = UiText.Translate("正在读取预告片…"), IsEnabled = false });
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_trailerMenu, menu)) return;
            _trailerMenu = null;
            _trailerRead?.Cancel();
        };
        WatchActionMenu(anchor, menu);
        menu.ShowAt(anchor);

        var options = new List<(string Label, EmbyItem? Item, string? Url)>();
        string? error = null;
        if (subject.LocalTrailerCount > 0 && (request.PlayTrailer is not null || request.Play is not null))
        {
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime, scope.Lifetime);
            _trailerRead = pending;
            try
            {
                var local = await scope.ExecuteAsync((client, token) => client.GetLocalTrailersAsync(subject.Id, token), pending.Token);
                if (pending.IsCancellationRequested || !CurrentMenu()) return;
                foreach (var item in local)
                    if (ItemExtras.IsPlayable(item) && item.Id != subject.Id && item.Source?.Key == scope.Key)
                        options.Add((string.IsNullOrWhiteSpace(item.Name) ? (string)PlaySubscriptionTrailer.Content : item.Name, item, null));
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { return; }
            catch (Exception failure)
            {
                if (CurrentMenu() || failure is EmbyTokenExpiredException)
                    TrailerDiagnostics.Failed("订阅详情读取预告列表", failure, scope.Connection);
                if (!CurrentMenu()) return;
                error = UiText.Format("读取服务器预告片失败：{0}", Failure.Describe(failure));
            }
            finally
            {
                if (ReferenceEquals(_trailerRead, pending)) _trailerRead = null;
            }
        }
        if (request.Launcher is not null)
            foreach (var link in ItemTrailers.Remote(subject))
                options.Add((link.Name ?? (string)PlaySubscriptionTrailer.Content, null, link.Url));

        if (!CurrentMenu()) return;
        menu.Items.Clear();
        foreach (var option in options)
        {
            var trailer = option.Item;
            var entry = new MenuFlyoutItem
            {
                Text = option.Label + " · " + UiText.Translate(trailer is null ? "在浏览器打开" : "在 Momoka 播放")
            };
            AutomationProperties.SetAutomationId(entry, "SubscriptionTrailerOption" + menu.Items.Count);
            entry.Click += async (_, _) =>
            {
                if (!CurrentMenu()) return;
                try
                {
                    if (trailer is null && option.Url is { } url) request.Launcher?.OpenUrl(url);
                    else if (trailer?.Source is { IsAvailable: true } source && source.Key == scope.Key)
                    {
                        if (request.PlayTrailer is { } play) await play(trailer);
                        else if (request.Play is { } fallback) await fallback(new MoviePilotPlaybackTarget(trailer, null, []));
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception failure) { if (CurrentSubject()) MediaViewModel.OperationFailed(failure); }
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
            menu.Items.Add(new MenuFlyoutItem { Text = UiText.Translate("服务器未返回可用的预告片"), IsEnabled = false });
        }
    }
}
