using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

public sealed partial class MusicLibraryViewModel : PageViewModel
{
    private EmbySessionScope? _scope;
    private EmbyImageStore? _images;
    private LibraryRequest? _request;
    private MusicPage? _next;
    private string _playingKey = "";

    public ObservableCollection<CardItem> Rows { get; } = [];
    [ObservableProperty] public partial string Title { get; set; } = UiText.Translate("音乐");
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrackViewVisibility), nameof(WallVisibility))]
    public partial MusicSection Section { get; set; }
    public bool MoreAvailable => _next.HasValue;
    [ObservableProperty] public partial string CountLabel { get; set; } = "";
    [ObservableProperty] public partial Visibility TabsVisibility { get; set; }
    [ObservableProperty] public partial Visibility EmptyVisibility { get; set; } = Visibility.Collapsed;
    [ObservableProperty] public partial Visibility FavoriteTabVisibility { get; set; }
    [ObservableProperty] public partial Visibility SearchVisibility { get; set; } = Visibility.Visible;
    [ObservableProperty] public partial Visibility ColumnHeaderVisibility { get; set; }
    public IReadOnlyList<EmbyItem> Tracks => Rows.Select(row => row.Item).Where(item => MusicCatalog.IsAudio(item.Type)).ToArray();

    /// <summary>歌曲和收藏是一张曲目表；专辑、艺术家、歌单是一面方形封面墙。</summary>
    public Visibility TrackViewVisibility => Show(!MusicCatalog.UsesCoverWall(Section));

    /// <inheritdoc cref="TrackViewVisibility"/>
    public Visibility WallVisibility => Show(MusicCatalog.UsesCoverWall(Section));

    /// <summary>封面墙一格的尺寸；解码宽度和画出来的宽度都从它来（见 CardItem 的构造参数）。</summary>
    public double TileWidth => MusicCatalog.WallTileWidth;

    public double TileHeight => MusicCatalog.WallTileHeight;

    internal void Attach(LibraryRequest request, EmbySession session, EmbyImageStore images)
    {
        // Frame 复用页面时，首帧等候期间也不能显示上一来源的行或继续翻它的页。
        if (_request is not null) Release();
        if (Rows.Count > 0) Rows.Clear();
        CountLabel = "";
        ColumnHeaderVisibility = EmptyVisibility = Visibility.Collapsed;
        _request = request;
        _scope = request.Source ?? session.Capture();
        _images = images;
        Busy = false;
        IsReady = false;
        Title = request.Title;
        Search = request.SearchTerm ?? "";
        Section = MusicSection.Tracks;
        var capabilities = _scope.Capabilities;
        TabsVisibility = Show(request.MusicContainerType is null);
        FavoriteTabVisibility = Show(!capabilities.UsesSectionCatalog);
        UpdateSearch(capabilities, request);
    }

    private bool UpdateSearch(ServerCapabilitiesProfile capabilities, LibraryRequest request)
    {
        var excluded = capabilities.UsesMusicCatalog && Section == MusicSection.Favorites
            || capabilities.UsesSectionCatalog && Section == MusicSection.Playlists;
        var container = request.MusicContainerType is not null && (capabilities.UsesMusicCatalog || capabilities.UsesSectionCatalog);
        SearchVisibility = Show(!container && !excluded);
        return !excluded;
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

    public override Task ReloadAsync() => LoadAsync();
    internal Task LoadMoreAsync() => _next is { } page && !Busy ? LoadAsync(more: page) : Task.CompletedTask;
    internal Task<bool> SelectAsync(MusicSection section) => LoadAsync(section);

    // 列表和独立队列沿同一条件翻页。即使返回非歌曲，偏移也按服务实际返回的条目数前进。
    private readonly record struct MusicPage(MusicSection Section, string Search, int Offset = 0)
    {
        public Task<ItemsResult> ReadAsync(EmbySessionScope scope, LibraryRequest request, CancellationToken token)
        {
            var query = MusicCatalog.Query(request.MusicRootId ?? request.ParentId,
                request.MusicContainerType is null ? null : request.ParentId,
                request.MusicContainerType, Section, Offset, Search);
            return scope.ExecuteAsync((client, cancellation) => client.GetItemsAsync(query, cancellation), token);
        }

        public MusicPage? Next(ItemsResult page)
        {
            var offset = Offset + page.Items.Count;
            return page.Items.Count > 0 && offset < page.TotalRecordCount ? this with { Offset = offset } : null;
        }
    }

    internal (IReadOnlyList<EmbyItem> Displayed, Func<CancellationToken, Task<IReadOnlyList<EmbyItem>>> Load) CaptureQueue()
    {
        var scope = _scope ?? throw new InvalidOperationException("音乐来源尚未连接");
        var request = _request ?? throw new InvalidOperationException("音乐页面已离开");
        // 点歌只拍一次快照。离开页面后队列补读不能再看页面的搜索框、行或分区。
        var displayed = Tracks;
        var next = _next;
        return (displayed, async token =>
        {
            scope.ThrowIfUnavailable();
            token.ThrowIfCancellationRequested();
            if (next is null) return displayed;
            var items = new List<EmbyItem>(displayed);
            var cursor = next;
            while (cursor is { } page)
            {
                var result = await page.ReadAsync(scope, request, token);
                scope.ThrowIfUnavailable();
                token.ThrowIfCancellationRequested();
                items.AddRange(result.Items.Where(item => MusicCatalog.IsAudio(item.Type)));
                cursor = page.Next(result);
            }
            return items;
        });
    }

    // 只有本次请求真正交付的初始内容才能触发分区入场。切回同名分区时，前一次请求也已经过期。
    private async Task<bool> LoadAsync(MusicSection? selected = null, MusicPage? more = null)
    {
        if (_scope is not { IsAvailable: true } scope || _request is not { } request || _images is null) return false;
        var token = BeginLoad();
        if (!Live()) return false;
        if (selected is { } section)
        {
            Section = section;
            if (!Live()) return false;
            if (!UpdateSearch(scope.Capabilities, request) && Live()) Search = "";
        }
        var page = more ?? new MusicPage(Section, Search);
        if (more is null)
        {
            if (!Live()) return false;
            foreach (var row in Rows)
            {
                row.AbandonPoster();
                if (token.IsCancellationRequested) return false;
            }
            Rows.Clear();
            UpdatePaging(null);
        }
        if (!Live()) return false;
        try
        {
            var result = await page.ReadAsync(scope, request, token);
            if (!Live()) return false;
            var wall = MusicCatalog.UsesCoverWall(page.Section);
            var album = request.MusicContainerType == EmbyItemType.MusicAlbum;
            foreach (var item in result.Items)
            {
                Rows.Add(new CardItem(item, _images, wall ? MusicCatalog.WallTileWidth : MusicCatalog.TrackArtWidth, aspect: 1,
                    subtitle: wall ? MusicCatalog.WallSubtitle(item) : MusicCatalog.RowSubtitle(item, album), indicators: false)
                { IsPlaying = !wall && _playingKey.Length > 0 && item.IdentityKey == _playingKey });
                if (token.IsCancellationRequested) return false;
            }
            UpdatePaging(page.Next(result), result.TotalRecordCount);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || !scope.IsAvailable) { return false; }
        catch (Exception error)
        {
            if (Live()) Report(UiText.Translate("读取音乐失败"), error);
            return false;
        }
        finally
        {
            if (Live()) EndLoad(token);
        }
        return Live();

        bool Live() => IsCurrent(token) && ReferenceEquals(_request, request) && ReferenceEquals(_scope, scope) && scope.IsAvailable;

        void UpdatePaging(MusicPage? next, int? total = null)
        {
            if (Live()) SetNext(next);
            if (Live()) CountLabel = total is int count ? MusicCatalog.CountLabel(Section, count) : "";
            if (Live()) ColumnHeaderVisibility = Show(Rows.Count > 0 && !MusicCatalog.UsesCoverWall(Section));
            if (Live()) EmptyVisibility = Show(total.HasValue && Rows.Count == 0);
        }
    }

    private void SetNext(MusicPage? page)
    {
        var wasAvailable = MoreAvailable;
        _next = page;
        if (wasAvailable != MoreAvailable) OnPropertyChanged(nameof(MoreAvailable));
    }

    internal void Release()
    {
        _request = null;
        SetNext(null);
        Cancel();
        foreach (var row in Rows) row.AbandonPoster();
    }

    public static string Duration(EmbyItem item) => MusicCatalog.IsAudio(item.Type)
        ? TimeFormat.Clock(item.RunTimeTicks ?? 0) : EmbyItemType.ToChinese(item.Type);
}
