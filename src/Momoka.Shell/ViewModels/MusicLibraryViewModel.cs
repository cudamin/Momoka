using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

public sealed partial class MusicLibraryViewModel : PageViewModel
{
    private readonly LoadGeneration _loads = new();
    private EmbySessionScope? _scope;
    private EmbyImageStore? _images;
    private ISettingsService? _settings;
    private LibraryRequest? _request;
    private bool _active;
    private int _offset;
    private int _total;
    private string _loadedSearch = "";
    private MusicSection _loadedSection;
    private MusicLibraryShuffle? _visit;
    private MusicLibraryShuffle? _nextTracks;
    private bool _insideAlbum;
    private string _playingKey = "";

    public ObservableCollection<CardItem> Rows { get; } = [];
    [ObservableProperty] public partial string Title { get; set; } = UiText.Translate("音乐");
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrackViewVisibility), nameof(WallVisibility))]
    public partial MusicSection Section { get; set; }
    [ObservableProperty] public partial bool MoreAvailable { get; set; }
    [ObservableProperty] public partial string CountLabel { get; set; } = "";
    [ObservableProperty] public partial Visibility TabsVisibility { get; set; }
    [ObservableProperty] public partial Visibility EmptyVisibility { get; set; } = Visibility.Collapsed;
    [ObservableProperty] public partial Visibility FavoriteTabVisibility { get; set; }
    [ObservableProperty] public partial Visibility SearchVisibility { get; set; } = Visibility.Visible;
    [ObservableProperty] public partial Visibility ColumnHeaderVisibility { get; set; }
    [ObservableProperty] public partial Visibility AutoShuffleVisibility { get; set; } = Visibility.Collapsed;
    public bool AutoShuffle => _visit is not null;
    public IReadOnlyList<EmbyItem> Tracks => Rows.Select(row => row.Item).Where(item => MusicCatalog.IsAudio(item.Type)).ToArray();

    /// <summary>歌曲和收藏是一张曲目表；专辑、艺术家、歌单是一面方形封面墙。</summary>
    public Visibility TrackViewVisibility => Show(!MusicCatalog.UsesCoverWall(Section));

    /// <inheritdoc cref="TrackViewVisibility"/>
    public Visibility WallVisibility => Show(MusicCatalog.UsesCoverWall(Section));

    /// <summary>封面墙一格的尺寸；解码宽度和画出来的宽度都从它来（见 CardItem 的构造参数）。</summary>
    public double TileWidth => MusicCatalog.WallTileWidth;

    public double TileHeight => MusicCatalog.WallTileHeight;

    internal void Attach(LibraryRequest request, EmbySession session, EmbyImageStore images, ISettingsService settings)
    {
        _request = request;
        _scope = request.Source ?? session.Capture();
        _images = images;
        _settings = settings;
        _active = true;
        Busy = false;
        IsReady = false;
        _visit = request.MusicContainerType is null && settings.Settings.Ui.MusicLibraryAutoShuffle
            ? new MusicLibraryShuffle(_scope, request.MusicRootId ?? request.ParentId) : null;
        OnPropertyChanged(nameof(AutoShuffle));
        _nextTracks = null;
        _insideAlbum = request.MusicContainerType == EmbyItemType.MusicAlbum;
        Title = request.Title;
        Search = request.SearchTerm ?? "";
        AutoShuffleVisibility = Show(request.MusicContainerType is null && string.IsNullOrWhiteSpace(Search));
        Section = MusicSection.Tracks;
        TabsVisibility = request.MusicContainerType is null ? Visibility.Visible : Visibility.Collapsed;
        FavoriteTabVisibility = _scope.Connection.Capabilities.UsesSectionCatalog ? Visibility.Collapsed : Visibility.Visible;
        SearchVisibility = (_scope.Connection.Capabilities.UsesMusicCatalog || _scope.Connection.Capabilities.UsesSectionCatalog) && request.MusicContainerType is not null
            ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 把「正在放的是哪一首」落到曲目表上。页面从底部播放栏那一侧读到变化后调这里 ——
    /// 视图模型不订阅播放服务，播放状态归播放服务所有，这里只负责让已有的行跟着换颜色。
    /// </summary>
    internal void MarkPlaying(string? key)
    {
        _playingKey = key ?? "";
        foreach (var row in Rows)
            row.IsPlaying = _playingKey.Length > 0 && row.Item.IdentityKey == _playingKey;
    }

    public override Task ReloadAsync() => LoadAsync(reset: true, Search);
    internal Task LoadMoreAsync() => MoreAvailable ? LoadAsync(reset: false, _loadedSearch) : Task.CompletedTask;

    internal Task SetAutoShuffleAsync(bool enabled)
    {
        if (!_active || enabled == AutoShuffle || AutoShuffleVisibility != Visibility.Visible
            || _request is not { MusicContainerType: null } request || _scope is null || _settings is null)
            return Task.CompletedTask;

        _visit = enabled ? new MusicLibraryShuffle(_scope, request.MusicRootId ?? request.ParentId) : null;
        OnPropertyChanged(nameof(AutoShuffle));
        _settings.Settings.Ui.MusicLibraryAutoShuffle = enabled;
        _settings.Save();
        // 开关只作用于整库歌曲，不能顺带提交输入框中还没回车的搜索词。
        return LoadAsync(reset: true, "");
    }

    internal Func<CancellationToken, Task<IReadOnlyList<EmbyItem>>> CaptureQueueLoader()
    {
        var scope = _scope ?? throw new InvalidOperationException("音乐来源尚未连接");
        var request = _request ?? throw new InvalidOperationException("音乐页面已离开");
        var section = _loadedSection;
        var search = _loadedSearch;
        if (_visit is not null && section == MusicSection.Tracks && search.Length == 0)
        {
            var displayed = Tracks;
            var remaining = _nextTracks;
            return token => MusicLibraryShuffle.CompleteQueueAsync(scope, displayed, remaining, token);
        }
        // Capture values, never the page lifetime. Navigation must not cancel music's owned preparation.
        return async token =>
        {
            var items = new List<EmbyItem>();
            var offset = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var query = MusicCatalog.Query(request.MusicRootId ?? request.ParentId,
                    request.MusicContainerType is null ? null : request.ParentId,
                    request.MusicContainerType, section, offset, search);
                var page = await scope.ExecuteAsync((client, cancellation) => client.GetItemsAsync(query, cancellation), token);
                scope.ThrowIfUnavailable();
                token.ThrowIfCancellationRequested();
                foreach (var item in page.Items.Where(item => MusicCatalog.IsAudio(item.Type))) { scope.Bind(item); items.Add(item); }
                offset += page.Items.Count;
                if (page.Items.Count == 0 || offset >= page.TotalRecordCount) break;
            }
            return items;
        };
    }

    internal Task<bool> SelectAsync(MusicSection section)
    {
        Section = section;
        if (_scope?.Connection.Capabilities.UsesMusicCatalog == true)
        {
            SearchVisibility = section == MusicSection.Favorites || _request?.MusicContainerType is not null
                ? Visibility.Collapsed : Visibility.Visible;
            if (section == MusicSection.Favorites) Search = "";
        }
        if (_scope?.Connection.Capabilities.UsesSectionCatalog == true)
        {
            SearchVisibility = section == MusicSection.Playlists || _request?.MusicContainerType is not null
                ? Visibility.Collapsed : Visibility.Visible;
            if (section == MusicSection.Playlists) Search = "";
        }
        return LoadAsync(reset: true, Search);
    }

    // 只有本次请求真正交付的初始内容才能触发分区入场。切回同名分区时，前一次请求也已经过期。
    private async Task<bool> LoadAsync(bool reset, string search)
    {
        if (!_active || _scope is not { IsAvailable: true } scope || _request is not { } request || _images is null) return false;
        if (!reset && Busy) return false;
        var token = _loads.Begin();
        Busy = true;
        IsReady = false;
        NoticeOpen = false;
        if (reset)
        {
            foreach (var row in Rows) row.AbandonPoster();
            Rows.Clear();
            _offset = 0;
            _total = 0;
            _nextTracks = null;
            CountLabel = "";
            MoreAvailable = false;
            ColumnHeaderVisibility = Visibility.Collapsed;
            EmptyVisibility = Visibility.Collapsed;
        }
        var section = reset ? Section : _loadedSection;
        var query = MusicCatalog.Query(request.MusicRootId ?? request.ParentId,
            request.MusicContainerType is null ? null : request.ParentId,
            request.MusicContainerType, section, _offset, search);
        var allTracks = request.MusicContainerType is null && section == MusicSection.Tracks && query.SearchTerm is null;
        AutoShuffleVisibility = Show(allTracks);
        var shuffle = allTracks ? (reset ? _visit : _nextTracks) : null;
        try
        {
            ItemsResult result;
            MusicLibraryShuffle? next = null;
            if (shuffle is not null) (result, next) = await shuffle.ReadAsync(token);
            else result = await scope.ExecuteAsync((client, cancellation) => client.GetItemsAsync(query, cancellation), token);
            if (!Live()) return false;
            _nextTracks = next;
            if (reset && result.Items.Count > 0) shuffle?.RememberFirst(result.Items[0]);
            _loadedSearch = query.SearchTerm ?? "";
            _loadedSection = section;
            _offset += result.Items.Count;
            _total = result.TotalRecordCount;
            var wall = MusicCatalog.UsesCoverWall(section);
            foreach (var item in result.Items)
            {
                scope.Bind(item);
                Rows.Add(wall
                    ? new CardItem(item, _images, MusicCatalog.WallTileWidth, aspect: 1,
                        subtitle: MusicCatalog.WallSubtitle(item), indicators: false)
                    : new CardItem(item, _images, MusicCatalog.TrackArtWidth, aspect: 1,
                        subtitle: MusicCatalog.RowSubtitle(item, _insideAlbum), indicators: false)
                    { IsPlaying = _playingKey.Length > 0 && item.IdentityKey == _playingKey });
            }
            MoreAvailable = shuffle is not null ? next is not null : result.Items.Count > 0 && _offset < _total;
            CountLabel = MusicCatalog.CountLabel(_loadedSection, _total);
            ColumnHeaderVisibility = Show(!wall && Rows.Count > 0);
            EmptyVisibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || !scope.IsAvailable) { return false; }
        catch (Exception error)
        {
            if (Live()) Report(UiText.Translate("读取音乐失败"), error);
            return false;
        }
        finally
        {
            if (Live()) { Busy = false; IsReady = true; }
        }

        return Live();

        bool Live() => _active && _loads.IsCurrent(token) && ReferenceEquals(_scope, scope) && scope.IsAvailable;
    }

    internal void Release()
    {
        _active = false;
        _loads.Cancel();
        foreach (var row in Rows) row.AbandonPoster();
    }

    public static string Duration(EmbyItem item) => MusicCatalog.IsAudio(item.Type)
        ? TimeFormat.Clock(item.RunTimeTicks ?? 0) : EmbyItemType.ToChinese(item.Type);
}
