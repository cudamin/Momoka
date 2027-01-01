using Microsoft.Extensions.DependencyInjection;
using Momoka.Emby;
using Momoka.Shell.Media;
using Windows.Media.Playback;

namespace Momoka.Shell.Views;

public sealed partial class DetailPage
{
    private MediaPlaybackItem? _storeTrailerItem;
    private MenuFlyout? _storeTrailerTracksMenu;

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

    private void UpdateStoreTrailer()
    {
        var subject = ViewModel.CurrentItem;
        var wide = ViewModel.PageWidth >= DetailHero.StoreWideFloor;
        if (StoreTrailer.Suspended || !IsLoaded || !ViewModel.StoreMode || !wide || _actionAccessibility.HighContrast
            || ViewModel.StoreArtSelected
            || !ShellPrefs.Trailers.DetailAutoplay
            || subject is null || subject.Source?.IsAvailable != true
            || !(subject.Source.Connection.Capabilities.HasTrailers(subject)
                || TrailerPreview.YouTubeId(subject) is not null))
        {
            StopStoreTrailer();
            return;
        }
        StoreTrailer.Start(subject);
    }

    private void LayoutStoreTrailer() =>
        StoreTrailer.Arrange(ViewModel.PageWidth, ViewModel.WindowWidth, ViewModel.StorePreviewMargin.Right,
            ViewModel.StoreAmbientHeight, ViewModel.Viewport, _storeAmbientBrush.Frame);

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
        StoreTrailer.UpdateButtons(StoreTrailerPause, StoreTrailerMute);
        StoreTrailerSubtitles.Visibility = SubtitleTracks().Any() || StoreTrailer.YouTube?.Captions.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        StoreTrailerAudio.Visibility = _storeTrailerItem?.AudioTracks.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(StoreTrailerSubtitles, "选择预告片字幕");
        AutomationProperties.SetName(StoreTrailerAudio, "选择预告片音频");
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
