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

    internal StoreTrailerController StoreTrailer { get; }

    private StoreTrailerController CreateStoreTrailer() => new(this, MediaViewModel, StoreTrailerHost, StoreTrailerContent,
        StoreTrailerFoundation, StoreTrailerFade, StoreTrailerControls, StoreBackdrop)
    {
        Entry = "订阅详情",
        CurrentItem = () => MediaViewModel.TrailerSubject,
        StoreMode = static () => true,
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

    /// <summary>商店档、宽版式、有图有预告、自动播放开着且不是高对比度时才铺预览；其它情况一律收干净。</summary>
    internal void UpdateStoreTrailer()
    {
        var subject = MediaViewModel.TrailerSubject;
        if (StoreTrailer.Suspended || !IsLoaded || !MediaViewModel.StoreWide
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
        StoreTrailerHost.Margin = MediaViewModel.StorePreviewMargin;
        StoreTrailer.Arrange(MediaViewModel.StorePageWidth, MediaViewModel.PageWidth, MediaViewModel.StorePreviewMargin.Right,
            MediaViewModel.StoreAmbientHeight, MediaViewModel.Viewport, _storeAmbientBrush.Frame);
    }

    /// <summary>预告画面已经整片盖住剧照；起播淡入还没盖满时剧照仍留在底下。</summary>
    private bool TrailerCoversBackdrop => StoreTrailer.CoversBackdrop;

    /// <summary>剧照与环境底回到预告底下那一档；退出商店档、没有剧照或高对比度时仍收着。</summary>
    private void RestoreStoreBackdrop()
    {
        var storeShown = MediaViewModel.Backdrop is not null && !_accessibility.HighContrast;
        StoreBackdrop.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
        StoreAmbient.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateStoreTrailerControls() => StoreTrailer.UpdateButtons(StoreTrailerPause, StoreTrailerMute);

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

        menu.Items.Add(DialogControls.MenuItem(UiText.Translate("正在读取预告片…"), enabled: false));
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_trailerMenu, menu)) return;
            _trailerMenu = null;
            _trailerRead?.Cancel();
        };
        WatchActionMenu(anchor, menu);
        menu.ShowAtMenuAnchor(anchor);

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
            var entry = DialogControls.MenuItem(option.Label + " · " + UiText.Translate(trailer is null ? "在浏览器打开" : "在 Momoka 播放"));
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
            menu.Items.Add(DialogControls.MenuItem(error, enabled: false));
        }
        else if (menu.Items.Count == 0)
        {
            Log.Info(TrailerDiagnostics.Category, "订阅详情的预告列表为空：服务器未返回可用预告");
            menu.Items.Add(DialogControls.MenuItem(UiText.Translate("服务器未返回可用的预告片"), enabled: false));
        }
    }
}
