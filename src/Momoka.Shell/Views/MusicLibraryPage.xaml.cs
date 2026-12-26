using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class MusicLibraryPage : Page, IShellContent
{
    private IShellActions? _actions;
    private LibraryRequest? _request;
    private MusicPlaybackViewModel? _music;
    private bool _released;

    public MusicLibraryViewModel ViewModel { get; } = new();
    public object? NavigationRequest => _request;

    public MusicLibraryPage()
    {
        InitializeComponent();
        Toolbar.SizeChanged += (_, _) => PlaceSearchBox();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        if (args.Parameter is not LibraryRequest request) return;
        _request = request;
        // Frame history restores this page, while the shell adopts its destination tag.
        // Music containers keep the request's empty tag and remain drill-down pages.
        Tag = request.Tag;
        _released = false;
        _actions = request.Services.GetRequiredService<IShellActions>();
        _actions.SetTitleStrip(TitleStrip.Plain);
        ViewModel.Attach(request, request.Services.GetRequiredService<EmbySession>(),
            request.Services.GetRequiredService<EmbyImageStore>(), request.Services.GetRequiredService<ISettingsService>());

        // 底部播放栏的视图模型只在应用容器里注册；离线检查台没有它。没有就只是不标「正在放的是哪一首」，
        // 页面其余部分照常 —— 这一行装饰不该让整页解析失败。
        _music = request.Services.GetService(typeof(MusicPlaybackViewModel)) as MusicPlaybackViewModel;
        if (_music is not null)
        {
            _music.PropertyChanged += OnMusicChanged;
            ViewModel.MarkPlaying(_music.CurrentKey);
        }

        PlaceSearchBox();
        try
        {
            var firstFrame = BrowsePresentation.WaitToLoadLibraryAsync(this);
            if (!firstFrame.IsCompleted)
            {
                await firstFrame.ConfigureAwait(true);
                if (_released || !ReferenceEquals(_request, request) || ViewModel.Busy || ViewModel.IsReady) return;
            }
            await ViewModel.ReloadAsync().ConfigureAwait(true);
        }
        catch (Exception error)
        {
            Log.Warn("音乐库", "音乐库导航加载失败", error);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args) { Release(); base.OnNavigatedFrom(args); }

    public void Release()
    {
        _released = true;
        DetachSearchInput();
        DetachWallArtwork();
        SetArtworkRealized(MusicRows, false);
        if (_music is not null) { _music.PropertyChanged -= OnMusicChanged; _music = null; }
        ViewModel.Release();
        _actions = null;
        _request = null;
    }

    /// <summary>
    /// 搜索框的宽度最多 340 DIP。放不下整排时由工具栏换行，窄窗只占可用宽度。
    /// </summary>
    private void PlaceSearchBox()
    {
        var width = Math.Min(Toolbar.ActualWidth, 340);
        if (width > 0 && MusicSearch.Width != width) MusicSearch.Width = width;
    }

    // 表头与已实现的行共用文字区断点。窄窗的副标题已经按容器去掉了重复的专辑名。
    private void OnTrackColumnsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var columns = (Grid)sender;
        var wide = args.NewSize.Width >= 480;
        var album = wide && _request?.MusicContainerType != EmbyItemType.MusicAlbum;
        columns.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        columns.ColumnDefinitions[2].Width = album ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        columns.Children[1].Visibility = Show(wide);
        columns.Children[2].Visibility = Show(album);
        if (columns.FindName("CompactCredits") is Grid credits) credits.Visibility = Show(!wide);
    }

    private async void OnRefresh(object sender, RoutedEventArgs args) => await ViewModel.ReloadAsync();

    private async void OnAutoShuffleToggled(object sender, RoutedEventArgs args)
    {
        try { await ViewModel.SetAutoShuffleAsync(((ToggleSwitch)sender).IsOn); }
        catch (Exception error) { Log.Warn("音乐库", "切换自动乱序失败", error); }
    }

    /// <summary>
    /// 分区互斥由这里保证：<see cref="ToggleButton"/> 只认得自己，点第二颗不会替第一颗取消；
    /// 再点已选中的那一颗则要把它按回去，否则一排里会一颗都不亮。
    /// </summary>
    private async void OnSectionClick(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { Tag: string tag } || !int.TryParse(tag, out var index)) return;
        var section = (MusicSection)index;
        foreach (var tab in SectionTabs.Children.OfType<ToggleButton>())
            tab.IsChecked = ReferenceEquals(tab, sender);
        if (ViewModel.Section == section) return;

        await ViewModel.SelectAsync(section);
        if (_released) return;
        // 只有用户点分区、且分区确实变了才播这一次短入场；首次加载、刷新和探针直接调 SelectAsync 都不经过这里。
        // 关动画或已离树时由 HomeMotion 立即落定，不阻塞分区切换。
        HomeMotion.Reveal(MusicCatalog.UsesCoverWall(section) ? WallHost : TrackView, 0, 140, 6);
        MusicWall.ScrollView?.ScrollTo(0, 0,
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
    }

    private async void OnItemClick(object sender, ItemClickEventArgs args) =>
        await OpenAsync(args.ClickedItem as CardItem);

    private async void OnWallItemInvoked(ItemsView sender, ItemsViewItemInvokedEventArgs args) =>
        await OpenAsync(args.InvokedItem as CardItem);

    /// <summary>曲目行和封面格子是同一件事：歌曲开始播放，容器打开下一层。</summary>
    private async Task OpenAsync(CardItem? card)
    {
        if (card is null || _actions is null) return;
        if (MusicCatalog.IsAudio(card.Item.Type))
        {
            if (_actions is ShellPage shell) await shell.PlayMusicAsync(card.Item, ViewModel.Tracks, ViewModel.CaptureQueueLoader());
            else await _actions.PlayAsync(card.Item, episodes: ViewModel.Tracks);
        }
        else if (_actions is ShellPage shell && _request is not null)
            shell.OpenMusicContainer(card.Item, _request.MusicRootId ?? _request.ParentId);
    }

    /// <summary>底部播放栏换了歌：把曲目表里那一行标出来。播放状态归播放服务所有，这里只跟着画。</summary>
    private void OnMusicChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(MusicPlaybackViewModel.CurrentKey)) return;
        ViewModel.MarkPlaying(_music?.CurrentKey);
    }


}
