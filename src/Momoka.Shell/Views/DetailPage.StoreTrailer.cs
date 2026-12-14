using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Media;
using Windows.Media.Playback;

namespace Momoka.Shell.Views;

public sealed partial class DetailPage
{
    private MediaPlaybackItem? _storeTrailerItem;
    private MenuFlyout? _storeTrailerTracksMenu;
    /// <summary>上回摆控制排时量到的高；为 0 表示还没排过（当时用的是兜底值）。</summary>
    private double _storeTrailerControlsHeight;

    internal StoreTrailerController StoreTrailer { get; }

    private StoreTrailerController CreateStoreTrailer() => new(this, ViewModel, StoreTrailerHost, StoreTrailerContent,
        StoreTrailerFoundation, StoreTrailerFade, StoreTrailerControls, StoreBackdrop)
    {
        Entry = "媒体详情",
        CurrentItem = () => ViewModel.CurrentItem,
        StoreMode = () => ViewModel.StoreMode,
        VerticalOffset = () => Body.VerticalOffset,
        Session = forPreview => forPreview
            ? _request!.Services.GetRequiredService<YouTubeSession>()
            : _request?.Services.GetService<YouTubeSession>(),
        LogDirectory = () => _request!.Services.GetRequiredService<Momoka.Infrastructure.AppPaths>().LogDirectory,
        WatchTracks = WatchStoreTracks,
        ResetTracks = ResetStoreTracks,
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
        if (StoreTrailer.Suspended || !IsLoaded || !ViewModel.StoreMode || !wide || _actionAccessibility.HighContrast
            || ViewModel.StoreArtSelected
            || !ShellPrefs.Trailers.DetailAutoplay
            || subject is null || subject.Source?.IsAvailable != true
            || !(ItemTrailers.HasAny(subject, subject.Source.Connection.ServerKind)
                || TrailerPreview.YouTubeId(subject) is not null))
        {
            StopStoreTrailer();
            return;
        }
        StoreTrailer.Start(subject);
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
        StoreTrailerFoundation.Background = StoreTrailer.Brush.ResolveFoundation(ThemeHost.Current.Colors.Window,
            window, StoreTrailerHost.Width, StoreTrailerHost.Height, gap);
        // 叠图的端点色要跟「压了淡墨之后」的环境底同值：淡墨那道在视频下面（视频不跟着变暗），
        // 所以这里得把它的尺寸一起给进去，否则视频左沿露出一道竖直的接缝。淡墨自己那一格的高取
        // XAML 里 Height（StoreAmbientHeight）与 MinHeight（Viewport）里大的那个。深浅也一起给：
        // 深色主题横向那道浓得多（2026-11-27），按浅色那份补色同样会露接缝。
        StoreTrailerFade.Background = StoreTrailer.Brush.Resolve(_storeAmbientBrush.Frame, ThemeHost.Current.Colors.Window,
            window, ViewModel.StoreAmbientHeight, StoreTrailerHost.Width, StoreTrailerHost.Height, gap,
            window, Math.Max(ViewModel.StoreAmbientHeight, ViewModel.Viewport), ThemeHost.Current.IsDark);
    }

    private void ResetStoreTracks()
    {
        _storeTrailerItem = null;
        _storeTrailerTracksMenu?.Hide();
        _storeTrailerTracksMenu = null;
    }

    private void WatchStoreTracks(MediaPlaybackItem playback, int generation)
    {
        _storeTrailerItem = playback;
        _storeTrailerItem.AudioTracksChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (StoreTrailer.IsCurrent(generation)) UpdateStoreTrailerControls();
        });
        _storeTrailerItem.TimedMetadataTracksChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (StoreTrailer.IsCurrent(generation))
            {
                _storeTrailerTracksMenu?.Hide();
                if (_storeTrailerItem is { } item)
                    foreach (var index in SubtitleTracks()) item.TimedMetadataTracks.SetPresentationMode((uint)index, TimedMetadataTrackPresentationMode.Hidden);
                UpdateStoreTrailerControls();
            }
        });
    }

    /// <summary>剧照回到预告底下那一档；高对比度或视图模型不给剧照时仍收着。</summary>
    private void RestoreStoreBackdrop() =>
        StoreBackdrop.Visibility = _actionAccessibility.HighContrast ? Visibility.Collapsed : ViewModel.StoreBackdropVisibility;

    private void UpdateStoreTrailerControls()
    {
        var youTube = StoreTrailer.YouTube;
        var paused = StoreTrailer.Paused;
        ((FontIcon)StoreTrailerPause.Icon).Glyph = paused ? "\uE768" : "\uE769";
        var muted = StoreTrailer.Muted;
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
        if (StoreTrailer.YouTube is { Captions.Count: > 0 } youTube)
        {
            var web = new MenuFlyout();
            var webGroup = Guid.NewGuid().ToString("N");
            var none = new RadioMenuFlyoutItem
            {
                Text = "关闭字幕",
                GroupName = webGroup,
                IsChecked = string.IsNullOrEmpty(youTube.SelectedCaption)
            };
            none.Click += (_, _) => { if (ReferenceEquals(youTube, StoreTrailer.YouTube)) youTube.SelectCaption(null); };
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
                entry.Click += (_, _) => { if (ReferenceEquals(youTube, StoreTrailer.YouTube)) youTube.SelectCaption(language); };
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
}
