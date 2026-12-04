using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;

namespace Momoka.Shell.ViewModels;

public enum LocalLibraryBrowseMode { Content, Genres, Studios, GenreItems, StudioItems, Episodes }

public sealed record LocalLibraryBrowseTab(string Key, string Label);

public sealed partial class LocalLibraryViewModel : PageViewModel
{
    private LocalLibraryCoordinator? _service;
    private ISystemLauncher? _launcher;
    private Func<LocalMediaLibraryEntry, Task>? _play;
    private Func<LocalLibraryGroup, Task>? _open;
    private EventHandler? _changed;
    private string _libraryId = "";
    private bool _active;
    private long _visit;
    private long _filterVersion;
    private bool _changingBrowseState;
    private LocalLibraryGenre? _selectedFacet;
    private string _sortKey = "name";
    private bool? _watchedFilter;
    private int _cardWidth = CardSize.PosterWidth;

    public ObservableCollection<LocalLibraryGenre> Genres { get; } = [];
    public ObservableCollection<LocalLibraryGenre> Studios { get; } = [];
    public IEnumerable<LocalLibraryGenre> BrowseFacetOptions => BrowseMode is LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.GenreItems ? Genres : Studios;
    public IReadOnlyList<LocalLibraryBrowseTab> BrowseTabs => ContentType switch
    {
        LocalMediaLibraryType.Movies =>
        [
            new("movies", UiText.Translate("电影")),
            new("recommended", UiText.Translate("建议")),
            new("favorites", UiText.Translate("我的最爱")),
            new("genres", UiText.Translate("类型"))
        ],
        LocalMediaLibraryType.Series =>
        [
            new("shows", UiText.Translate("节目")),
            new("recommended", UiText.Translate("建议")),
            new("genres", UiText.Translate("类型")),
            new("studios", UiText.Translate("制片发行商")),
            new("episodes", UiText.Translate("剧集"))
        ],
        _ => []
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrowseTabs), nameof(BrowseTabsVisibility), nameof(BrowseFacetOptions),
        nameof(LayoutVisibility), nameof(MoreVisibility), nameof(CoverTitlesVisible))]
    public partial LocalMediaLibraryType ContentType { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FacetVisibility), nameof(EmptyVisibility), nameof(ItemsVisibility), nameof(BrowseFacetOptions),
        nameof(BrowseGroupVisibility), nameof(BrowseGroupLabel), nameof(SortVisibility), nameof(LayoutVisibility),
        nameof(MoreVisibility), nameof(WideCards))]
    public partial LocalLibraryBrowseMode BrowseMode { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrowseGroupVisibility), nameof(BrowseGroupLabel), nameof(SortVisibility), nameof(LayoutVisibility),
        nameof(MoreVisibility), nameof(WideCards))]
    public partial string SelectedBrowseTabKey { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FacetVisibility), nameof(BrowseTabsVisibility))]
    public partial bool HasBrowseFacets { get; set; }
    [ObservableProperty]
    public partial string EmptyText { get; set; } = UiText.Translate("还没有已入库的影视文件。后台扫描与刮削完成后会显示在这里。");
    public Visibility FacetVisibility => BrowseMode is (LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.Studios) && Available
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ItemsVisibility => BrowseMode is LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.Studios
        ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BrowseGroupVisibility => Available && _selectedFacet is not null
        && BrowseMode is (LocalLibraryBrowseMode.GenreItems or LocalLibraryBrowseMode.StudioItems)
        ? Visibility.Visible : Visibility.Collapsed;
    public string BrowseGroupLabel => _selectedFacet?.Label ?? "";
    public LocalLibraryGenre? SelectedBrowseFacet => _selectedFacet;
    public string SortKey => _sortKey;
    internal bool? WatchedFilter => _watchedFilter;
    public Visibility SortVisibility => Available && BrowseMode is (LocalLibraryBrowseMode.Content or LocalLibraryBrowseMode.Episodes)
        && SelectedBrowseTabKey != "recommended" ? Visibility.Visible : Visibility.Collapsed;
    private bool CanChooseImageType => SortVisibility == Visibility.Visible && BrowseMode == LocalLibraryBrowseMode.Content;
    public Visibility LayoutVisibility => CanChooseImageType && ContentType != LocalMediaLibraryType.Mixed
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MoreVisibility => CanChooseImageType && ContentType == LocalMediaLibraryType.Mixed
        ? Visibility.Visible : Visibility.Collapsed;
    public bool WideCards => BrowseMode == LocalLibraryBrowseMode.Episodes || ShowThumbnails && CanChooseImageType;
    public bool CoverTitlesVisible => ContentType != LocalMediaLibraryType.Mixed || ShowTitles;
    internal int GridColumns { get; private set; } = 1;
    internal int GridCardWidth => _cardWidth;
    internal double GridRowHeight => CardSize.HeightFor(_cardWidth, WideCards) + (CoverTitlesVisible ? CardSize.Chrome : 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WideCards))]
    public partial bool ShowThumbnails { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverTitlesVisible))]
    public partial bool ShowTitles { get; private set; } = true;

    public LocalLibraryViewModel()
    {
    }

    internal void ChooseSort(string key)
    {
        if (!_active || SortVisibility != Visibility.Visible || key is not ("name" or "added" or "rating") || _sortKey == key) return;
        _sortKey = key;
        _filterVersion++;
        Sync();
    }

    internal void ChooseWatchedFilter(bool? watched)
    {
        if (!_active || SortVisibility != Visibility.Visible || _watchedFilter == watched) return;
        _watchedFilter = watched;
        _filterVersion++;
        Sync();
    }

    internal void ChooseLayout(bool thumbnails)
    {
        if (!_active || !CanChooseImageType || ShowThumbnails == thumbnails) return;
        ShowThumbnails = thumbnails;
    }

    internal void ChooseTitles(bool show)
    {
        if (_active && MoreVisibility == Visibility.Visible) ShowTitles = show;
    }

    internal void ResizeGrid(double width)
    {
        (GridColumns, _cardWidth) = LibraryCardMetrics.FitWall(width, WideCards ? CardSize.WideWidth : CardSize.PosterWidth);
        foreach (var group in Groups.ToArray())
        {
            group.SetCardSize(_cardWidth, WideCards);
            group.CaptionVisibility = CoverTitlesVisible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    internal void SelectBrowseTab(string key)
    {
        var tab = BrowseTabs.FirstOrDefault(option => option.Key == key);
        if (tab is null) return;
        _changingBrowseState = true;
        SelectedBrowseTabKey = tab.Key;
        _selectedFacet = null;
        OnPropertyChanged(nameof(BrowseGroupVisibility));
        OnPropertyChanged(nameof(BrowseGroupLabel));
        BrowseMode = tab.Key switch
        {
            "genres" => LocalLibraryBrowseMode.Genres,
            "studios" => LocalLibraryBrowseMode.Studios,
            "episodes" => LocalLibraryBrowseMode.Episodes,
            _ => LocalLibraryBrowseMode.Content
        };
        _changingBrowseState = false;
        OnPropertyChanged(nameof(EmptyVisibility));
        _filterVersion++;
        Sync();
    }

    internal void ChooseBrowseFacet(LocalLibraryGenre facet)
    {
        if (facet is null || BrowseMode is not (LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.Studios)
            || !BrowseFacetOptions.Contains(facet)) return;
        _selectedFacet = facet;
        _changingBrowseState = true;
        BrowseMode = BrowseMode == LocalLibraryBrowseMode.Genres
            ? LocalLibraryBrowseMode.GenreItems : LocalLibraryBrowseMode.StudioItems;
        _changingBrowseState = false;
        OnPropertyChanged(nameof(BrowseGroupVisibility));
        OnPropertyChanged(nameof(BrowseGroupLabel));
        _filterVersion++;
        Sync();
    }

    internal void LeaveBrowseGroup()
    {
        if (_selectedFacet is null) return;
        var tab = BrowseTabs.FirstOrDefault(option => option.Key == SelectedBrowseTabKey);
        _changingBrowseState = true;
        BrowseMode = tab?.Key switch
        {
            "genres" => LocalLibraryBrowseMode.Genres,
            "studios" => LocalLibraryBrowseMode.Studios,
            _ => LocalLibraryBrowseMode.Content
        };
        _selectedFacet = null;
        _changingBrowseState = false;
        OnPropertyChanged(nameof(BrowseGroupVisibility));
        OnPropertyChanged(nameof(BrowseGroupLabel));
        OnPropertyChanged(nameof(EmptyVisibility));
        _filterVersion++;
        Sync();
    }

    partial void OnBrowseModeChanged(LocalLibraryBrowseMode oldValue, LocalLibraryBrowseMode newValue)
    {
        if (!Enum.IsDefined(newValue)) { BrowseMode = oldValue; return; }
        OnPropertyChanged(nameof(EmptyVisibility));
        if (!_changingBrowseState)
        {
            _filterVersion++;
            Sync();
        }
    }

    /// <summary>墙上的作品卡：同一部作品的已入库文件合到一张。</summary>
    public ObservableCollection<LocalLibraryGroup> Groups { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = "本地媒体库";
    [ObservableProperty]
    public partial string SourceDirectory { get; set; } = "";
    [ObservableProperty]
    public partial string Status { get; set; } = "";
    [ObservableProperty]
    public partial string CountText { get; set; } = UiText.Format("{0} 部作品 · {1} 个文件", 0, 0);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FacetVisibility), nameof(RetryVisibility), nameof(BrowseTabsVisibility), nameof(BrowseGroupVisibility),
        nameof(SortVisibility), nameof(LayoutVisibility), nameof(MoreVisibility))]
    public partial bool Available { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool Empty { get; set; } = true;
    [ObservableProperty]
    public partial bool CanPlay { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RetryVisibility))]
    public partial bool HasIncomplete { get; set; }
    public Visibility EmptyVisibility => Empty ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RetryVisibility => HasIncomplete && Available ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BrowseTabsVisibility => Available && BrowseTabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    internal void Attach(LocalLibraryCoordinator service, string id, ISystemLauncher launcher,
        Func<Action, bool> dispatch, Func<LocalMediaLibraryEntry, Task>? play = null,
        Func<LocalLibraryGroup, Task>? open = null)
    {
        var visit = _visit + 1;
        Cancel();
        if (_visit != visit) return;
        _service = service;
        _launcher = launcher;
        if (_libraryId != id)
        {
            _sortKey = "name";
            _watchedFilter = null;
            ShowThumbnails = false;
            ShowTitles = true;
        }
        _libraryId = id;
        ContentType = service.Libraries.FirstOrDefault(library => library.Id == id)?.ContentType ?? LocalMediaLibraryType.Mixed;
        SelectedBrowseTabKey = BrowseTabs.FirstOrDefault()?.Key ?? "";
        _selectedFacet = null;
        _changingBrowseState = true;
        BrowseMode = LocalLibraryBrowseMode.Content;
        _changingBrowseState = false;
        OnPropertyChanged(nameof(BrowseGroupVisibility));
        OnPropertyChanged(nameof(BrowseGroupLabel));
        if (_visit != visit) return;
        _play = play;
        _open = open;
        _active = true;
        _changed = (_, _) => dispatch(() =>
        {
            if (_active && visit == _visit && ReferenceEquals(service, _service)) Sync();
        });
        service.Changed += _changed;
        Sync();
    }

    private void Sync()
    {
        if (!_active || _service is not { } service) return;
        var visit = _visit;
        var filterVersion = _filterVersion;
        var id = _libraryId;
        var library = service.Libraries.FirstOrDefault(library => library.Id == id && !string.IsNullOrWhiteSpace(library.SourceDirectory));
        if (!Current()) return;
        Available = library is not null;
        if (!Current()) return;
        CanPlay = Available && _play is not null;
        if (!Current()) return;
        if (library is null)
        {
            if (!ClearGroups(Current)) return;
            Title = "本地媒体库";
            if (!Current()) return;
            SourceDirectory = "";
            if (!Current()) return;
            Status = "这个本地媒体库已移除。";
            if (!Current()) return;
            CountText = UiText.Format("{0} 部作品 · {1} 个文件", 0, 0);
            if (!Current()) return;
            EmptyText = UiText.Translate("这个本地媒体库已移除。");
            if (!Current()) return;
            Empty = true;
            if (!Current()) return;
            HasBrowseFacets = false;
            if (!Current()) return;
            HasIncomplete = false;
            IsReady = true;
            return;
        }

        Title = library.Name;
        if (!Current()) return;
        SourceDirectory = library.SourceDirectory;
        if (!Current()) return;
        Status = service.StatusFor(id);
        if (!Current()) return;
        ContentType = library.ContentType;
        if (!Current()) return;
        if (!BrowseTabs.Any(tab => tab.Key == SelectedBrowseTabKey))
        {
            var first = BrowseTabs.FirstOrDefault();
            SelectedBrowseTabKey = first?.Key ?? "";
            _selectedFacet = null;
            _changingBrowseState = true;
            BrowseMode = LocalLibraryBrowseMode.Content;
            _changingBrowseState = false;
            OnPropertyChanged(nameof(BrowseGroupVisibility));
            OnPropertyChanged(nameof(BrowseGroupLabel));
        }
        var entries = service.EntriesFor(id).Where(entry => entry.IsInLibrary)
            .OrderByDescending(entry => entry.AddedAt).ThenBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
        if (!Current()) return;
        if (!SyncFacets(entries, Current)) return;
        var isEpisodeList = BrowseMode == LocalLibraryBrowseMode.Episodes;
        var candidateGroups = isEpisodeList ? LocalLibraryGrouping.BuildEpisodes(entries) : LocalLibraryGrouping.Build(entries);
        var indexMode = BrowseMode is LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.Studios;
        var matchingGroups = candidateGroups.Where(group => MatchesCurrent(group, isEpisodeList));
        var recommended = SelectedBrowseTabKey == "recommended";
        if (SortVisibility == Visibility.Visible && _watchedFilter is { } watched)
            matchingGroups = matchingGroups.Where(group => group.Watched == watched);
        LocalLibraryGroup[] wanted = indexMode ? [] : (recommended
            ? matchingGroups.Where(group => !group.Watched).OrderByDescending(group => group.AddedAt)
            : _sortKey switch
            {
                "added" when SortVisibility == Visibility.Visible => matchingGroups.OrderByDescending(group => group.AddedAt),
                "rating" when SortVisibility == Visibility.Visible => matchingGroups.OrderByDescending(group => group.Entries[0].Metadata.CommunityRating),
                _ => matchingGroups
            }).ToArray();
        var keys = wanted.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
        for (var index = Groups.Count - 1; index >= 0; index--)
        {
            var current = Groups[index];
            var matching = keys.Contains(current.Id) ? wanted.First(group => group.Id == current.Id) : null;
            if (matching is not null && matching.IsEpisodeItem == current.IsEpisodeItem && matching.Stamp == current.Stamp) continue;
            current.ReleasePoster();
            if (!Current()) return;
            Groups.RemoveAt(index);
            if (!Current()) return;
        }
        for (var index = 0; index < wanted.Length; index++)
        {
            var group = wanted[index];
            var existing = Groups.FirstOrDefault(current => current.Id == group.Id);
            LocalLibraryGroup item;
            if (existing is not null && existing.IsEpisodeItem == group.IsEpisodeItem && existing.Stamp == group.Stamp)
            {
                existing.RefreshEntries(group.Entries);
                item = existing;
            }
            else item = group;
            item.SetCardSize(_cardWidth, WideCards);
            item.CaptionVisibility = CoverTitlesVisible ? Visibility.Visible : Visibility.Collapsed;
            item.CanPlay = CanPlay;
            if (!Current()) return;
            var position = Groups.IndexOf(item);
            if (position < 0) Groups.Insert(index, item);
            else if (position != index) Groups.Move(position, index);
            if (!Current()) return;
        }
        var filtered = BrowseMode is LocalLibraryBrowseMode.Episodes or LocalLibraryBrowseMode.GenreItems or LocalLibraryBrowseMode.StudioItems
            || SelectedBrowseTabKey is "favorites" or "recommended"
            || (SortVisibility == Visibility.Visible && _watchedFilter.HasValue);
        var visibleFiles = wanted.Sum(group => group.Entries.Count);
        CountText = BrowseMode is LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.Studios
            ? UiText.Format("{0} 个分类", BrowseFacetOptions.Count())
            : filtered
                ? UiText.Format("{0} 部作品 · {1} 个文件（共 {2} 个文件）", wanted.Length, visibleFiles, entries.Length)
                : UiText.Format("{0} 部作品 · {1} 个文件", wanted.Length, visibleFiles);
        if (!Current()) return;
        EmptyText = UiText.Translate(entries.Length == 0
            ? "还没有已入库的影视文件。后台扫描与刮削完成后会显示在这里。"
            : indexMode ? "当前媒体库没有可用分类。"
            : recommended ? "没有可用的建议。"
            : SortVisibility == Visibility.Visible && _watchedFilter.HasValue ? "没有符合当前观看状态的作品。"
            : "没有符合当前分类的作品，请更换分类或返回分类列表。");
        if (!Current()) return;
        Empty = BrowseMode is LocalLibraryBrowseMode.Genres or LocalLibraryBrowseMode.Studios
            ? !HasBrowseFacets : Groups.Count == 0;
        if (!Current()) return;
        HasIncomplete = entries.Any(entry => !entry.Complete);
        if (!Current()) return;
        IsReady = true;
        bool Current() => _active && visit == _visit && filterVersion == _filterVersion
            && ReferenceEquals(service, _service) && id == _libraryId;
    }

    private bool MatchesCurrent(LocalLibraryGroup group, bool episodes)
    {
        // Existing index entries survive a library type change. A movie library's
        // Jellyfin-style Favorites view must therefore scope favorites to movies too.
        if (SelectedBrowseTabKey == "favorites")
            return ContentType == LocalMediaLibraryType.Movies
                && group.Favorite
                && LocalLibraryBrowse.Matches(group.Entries, LocalLibraryCategory.Movies, null);

        var category = SelectedBrowseTabKey switch
        {
            "movies" => LocalLibraryCategory.Movies,
            "shows" or "episodes" => LocalLibraryCategory.Series,
            "recommended" when ContentType == LocalMediaLibraryType.Movies => LocalLibraryCategory.Movies,
            "recommended" when ContentType == LocalMediaLibraryType.Series => LocalLibraryCategory.Series,
            "genres" when ContentType == LocalMediaLibraryType.Movies => LocalLibraryCategory.Movies,
            "genres" when ContentType == LocalMediaLibraryType.Series => LocalLibraryCategory.Series,
            "studios" => LocalLibraryCategory.Series,
            _ => LocalLibraryCategory.All
        };
        if (episodes) return category == LocalLibraryCategory.Series;
        if (BrowseMode == LocalLibraryBrowseMode.GenreItems && _selectedFacet is { } genre)
            return LocalLibraryBrowse.Matches(group.Entries, category, genre.Value);
        if (BrowseMode == LocalLibraryBrowseMode.StudioItems && _selectedFacet is { } studio)
            return LocalLibraryBrowse.Matches(group.Entries, category, null)
                && LocalLibraryBrowse.MatchesStudio(group.Entries, studio.Value);
        return LocalLibraryBrowse.Matches(group.Entries, category, null);
    }

    private bool SyncFacets(IReadOnlyList<LocalMediaLibraryEntry> entries, Func<bool> current)
    {
        var facetEntries = ContentType switch
        {
            LocalMediaLibraryType.Movies => entries.Where(entry => entry.Metadata.MediaType == LocalMediaType.Movie).ToArray(),
            LocalMediaLibraryType.Series => entries.Where(entry => entry.Metadata.MediaType == LocalMediaType.Episode).ToArray(),
            _ => entries
        };
        if (!SyncFacetCollection(Genres, LocalLibraryBrowse.Genres(facetEntries), current)) return false;
        if (!SyncFacetCollection(Studios, LocalLibraryBrowse.Studios(facetEntries), current)) return false;
        HasBrowseFacets = BrowseMode switch
        {
            LocalLibraryBrowseMode.Genres => Genres.Count > 0,
            LocalLibraryBrowseMode.Studios => Studios.Count > 0,
            _ => false
        };
        return current();
    }

    private bool SyncFacetCollection(ObservableCollection<LocalLibraryGenre> collection, IReadOnlyList<string> names, Func<bool> current)
    {
        var selected = SelectedBrowseTabKey == "genres" && ReferenceEquals(collection, Genres)
            || SelectedBrowseTabKey == "studios" && ReferenceEquals(collection, Studios)
            ? _selectedFacet : null;
        var values = names.ToList();
        Func<string, string, bool> compare = ReferenceEquals(collection, Studios)
            ? static (left, right) => LocalLibraryBrowse.SameStudio(left, right)
            : static (left, right) => LocalLibraryBrowse.SameGenre(left, right);
        if (selected is not null && !values.Any(name => compare(name, selected.Value))) values.Add(selected.Value);
        var wanted = values.Select(name => collection.FirstOrDefault(option => compare(option.Value, name))
            ?? new LocalLibraryGenre(name, name)).ToArray();
        try
        {
            _changingBrowseState = true;
            for (var index = collection.Count - 1; index >= 0; index--)
            {
                if (wanted.Any(item => ReferenceEquals(item, collection[index]))) continue;
                collection.RemoveAt(index);
                if (!current()) return false;
            }
            for (var index = 0; index < wanted.Length; index++)
            {
                var position = collection.IndexOf(wanted[index]);
                if (position < 0) collection.Insert(index, wanted[index]);
                else if (position != index) collection.Move(position, index);
                if (!current()) return false;
            }
        }
        finally { _changingBrowseState = false; }
        OnPropertyChanged(nameof(BrowseFacetOptions));
        return current();
    }

    public override async Task ReloadAsync()
    {
        if (!_active || Busy || !Available || _service is not { } service) return;
        var id = _libraryId;
        var visit = _visit;
        var token = BeginLoad();
        if (!Current()) return;
        try
        {
            await service.RefreshAsync(id).WaitAsync(token);
            if (Current()) Sync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (Current()) Report("无法刷新本地媒体库", error); }
        finally { if (Current()) EndLoad(token); }
        bool Current() => _active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token);
    }

    /// <summary>重试本库未完成的附属文件：只补缺失项，已写好的同作品元数据复用不覆盖。</summary>
    public Task RetryIncompleteAsync() => RetryIncompleteAsync(null);

    /// <summary>卡片菜单传入作品或单集，工具栏命令作用于全库。</summary>
    internal async Task RetryIncompleteAsync(LocalLibraryGroup? group)
    {
        if (!_active || Busy || !Available || _service is not { } service) return;
        if (group is not null && (!Groups.Contains(group) || !group.Incomplete)) return;
        var id = _libraryId;
        var entry = group?.Entries[0];
        var visit = _visit;
        var token = BeginLoad();
        if (!Current()) return;
        try
        {
            var count = 0;
            if (entry is null)
                await service.RetryIncompleteAsync(id).WaitAsync(token);
            else
                count = await service.RetryIncompleteAsync(id, LocalMediaEntryArtwork.GroupKey(entry),
                    group?.IsEpisodeItem == true ? entry.Id : null, token);
            if (!Current()) return;
            Sync();
            if (group is not null && Current())
            {
                Notify(UiText.Translate("补全缺失元数据"), UiText.Translate(count == 0
                    ? "此作品没有需要补全的元数据。"
                    : "已补全此作品缺失的元数据。"), InfoBarSeverity.Success);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (Current()) Report(group is null ? "无法重试未完成项" : "补全元数据失败", error); }
        finally { if (Current()) EndLoad(token); }
        bool Current() => _active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token);
    }

    /// <summary>卡上的已看：作品卡改整部作品，单集卡只改该集，不向任何服务器上报。</summary>
    internal Task ToggleWatchedAsync(LocalLibraryGroup group)
    {
        if (!_active || !Available || _service is not { } service || !Groups.Contains(group)) return Task.CompletedTask;
        var visit = _visit;
        var filterVersion = _filterVersion;
        var id = _libraryId;
        var watched = !group.Watched;
        try
        {
            if (!service.SetLocalUserState(id, LocalMediaEntryArtwork.GroupKey(group.Entries[0]), watched, null,
                group.IsEpisodeItem ? group.Entries[0].Id : null))
                return Task.CompletedTask;
            if (!Current() || !Groups.Contains(group)) return Task.CompletedTask;
            group.SetUserState(watched, null);
            if (Current() && (SelectedBrowseTabKey == "recommended" || _watchedFilter.HasValue)) Sync();
        }
        catch (Exception error) { if (Current()) Report("无法保存观看状态", error); }
        return Task.CompletedTask;
        bool Current() => _active && visit == _visit && filterVersion == _filterVersion
            && ReferenceEquals(service, _service) && id == _libraryId;
    }

    /// <summary>卡上的收藏与当前卡片范围一致。</summary>
    internal Task ToggleFavoriteAsync(LocalLibraryGroup group)
    {
        if (!_active || !Available || _service is not { } service || !Groups.Contains(group)) return Task.CompletedTask;
        var visit = _visit;
        var filterVersion = _filterVersion;
        var id = _libraryId;
        var favorite = !group.Favorite;
        try
        {
            if (!service.SetLocalUserState(id, LocalMediaEntryArtwork.GroupKey(group.Entries[0]), null, favorite,
                group.IsEpisodeItem ? group.Entries[0].Id : null))
                return Task.CompletedTask;
            if (!Current() || !Groups.Contains(group)) return Task.CompletedTask;
            group.SetUserState(null, favorite);
            if (!Current()) return Task.CompletedTask;
            if (SelectedBrowseTabKey == "favorites" && !group.Favorite)
            {
                group.ReleasePoster();
                Groups.Remove(group);
                if (!Current()) return Task.CompletedTask;
                Empty = Groups.Count == 0;
                if (!Current()) return Task.CompletedTask;
                CountText = UiText.Format("{0} 部作品 · {1} 个文件（共 {2} 个文件）", Groups.Count,
                    Groups.Sum(item => item.Entries.Count), service.EntriesFor(id).Count(entry => entry.IsInLibrary));
            }
        }
        catch (Exception error) { if (Current()) Report("无法保存收藏状态", error); }
        return Task.CompletedTask;
        bool Current() => _active && visit == _visit && filterVersion == _filterVersion
            && ReferenceEquals(service, _service) && id == _libraryId;
    }

    internal void OpenLocation(LocalLibraryGroup group)
    {
        if (!_active || !Available || _launcher is null || !Groups.Contains(group)) return;
        try { OpenFolder(Path.GetDirectoryName(group.Entries[0].TargetPath) ?? ""); }
        catch (Exception error) { Report("无法打开文件夹", error); }
    }

    internal async Task RemoveGroupAsync(LocalLibraryGroup group)
    {
        if (!_active || !Available || _service is not { } service || !Groups.Contains(group)) return;
        var visit = _visit;
        var title = UiText.Translate("移出媒体库");
        var primary = UiText.Translate("移出");
        var message = UiText.Format("确定将「{0}」从本地媒体库移出吗？视频文件和元数据会保留，之后刷新也不会自动重新加入。", group.Title);
        LocalMediaRemovalRequest request;
        try
        {
            request = service.PrepareRemoval(_libraryId, group.Entries,
                scope: group.IsEpisodeItem ? LocalMediaRemovalScope.Episode : LocalMediaRemovalScope.Work);
        }
        catch (Exception error) { Report(title, error); return; }
        if (!await ConfirmAsync(title, message, primary)) return;
        if (!_active || visit != _visit || !ReferenceEquals(service, _service)) return;
        var token = BeginLoad();
        if (!_active || visit != _visit || !ReferenceEquals(service, _service) || !IsCurrent(token)) return;
        try
        {
            var result = await service.RemoveAsync(request).WaitAsync(token);
            if (_active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token))
            {
                if (!result.Success) Notify(title, string.Join("\n", result.Items
                    .Where(item => !item.Removed).Select(item => item.Message)), InfoBarSeverity.Error);
                Sync();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token)) Report(title, error);
        }
        finally
        {
            if (_active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token)) EndLoad(token);
        }
    }

    internal async Task DeleteGroupFilesAsync(LocalLibraryGroup group)
    {
        if (!_active || !Available || _service is not { } service || !Groups.Contains(group)) return;
        var visit = _visit;
        var title = UiText.Translate("删除本地文件");
        var primary = UiText.Translate("永久删除");
        var fileNames = string.Join("\n", group.Entries.Select(entry => "• " + Path.GetFileName(entry.Source.Path)));
        var message = UiText.Format("确定永久删除「{0}」的本地视频文件吗？\n{1}\n此操作无法撤销。NFO、海报和其他元数据会保留。", group.Title, fileNames);
        LocalMediaRemovalRequest request;
        try
        {
            request = service.PrepareRemoval(_libraryId, group.Entries, deleteSourceFiles: true,
                scope: group.IsEpisodeItem ? LocalMediaRemovalScope.Episode : LocalMediaRemovalScope.Work);
        }
        catch (Exception error) { Report(title, error); return; }
        if (!await ConfirmAsync(title, message, primary)) return;
        if (!_active || visit != _visit || !ReferenceEquals(service, _service)) return;
        var token = BeginLoad();
        if (!_active || visit != _visit || !ReferenceEquals(service, _service) || !IsCurrent(token)) return;
        try
        {
            var result = await service.DeleteSourceFilesAsync(request).WaitAsync(token);
            if (!_active || visit != _visit || !ReferenceEquals(service, _service) || !IsCurrent(token)) return;
            Sync();
            if (!result.Success)
            {
                var detail = string.Join("\n", result.Items.Where(item => !item.FileDeleted || !item.IndexUpdated)
                    .Select(item => Path.GetFileName(item.SourcePath) + "：" + item.Message));
                Notify(title, detail.Length == 0 ? UiText.Translate("部分删除结果待核对，请刷新媒体库查看。") : detail, InfoBarSeverity.Error);
            }
            else Notify(title, UiText.Format("已永久删除 {0} 个视频文件；NFO、海报和其他元数据已保留。", result.DeletedCount), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token)) Report(title, error);
        }
        finally
        {
            if (_active && visit == _visit && ReferenceEquals(service, _service) && IsCurrent(token)) EndLoad(token);
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            // launcher 会创建目录；媒体库浏览不能创建已丢失或被移除的路径。
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("文件夹已不存在，请刷新媒体库。");
            _launcher!.OpenFolder(path);
        }
        catch (Exception error) { Report("无法打开文件夹", error); }
    }

    /// <summary>点开一张作品卡：交给外壳走现有的详情页，不在本页另造一套详情。</summary>
    internal async Task OpenAsync(LocalLibraryGroup group, bool openSeries = false)
    {
        if (!_active || !Available || _open is null || !Groups.Contains(group)) return;
        var visit = _visit;
        try
        {
            if (openSeries)
            {
                if (!group.IsEpisodeItem || _service is not { } service) return;
                var key = LocalMediaEntryArtwork.GroupKey(group.Entries[0]);
                var series = LocalLibraryGrouping.Build(service.EntriesFor(_libraryId)
                    .Where(entry => entry.IsInLibrary && LocalMediaEntryArtwork.GroupKey(entry) == key)).SingleOrDefault();
                if (series is null) return;
                group = series;
            }
            await _open(group);
        }
        catch (Exception error) { if (_active && visit == _visit) Report("无法打开媒体详情", error); }
    }

    /// <summary>直接播放这张作品卡的第一集/电影（详情页不可用时的兜底入口）。</summary>
    internal async Task PlayAsync(LocalLibraryGroup group)
    {
        if (!_active || !Available || _play is null || !Groups.Contains(group)) return;
        var visit = _visit;
        try { await _play(group.Entries[0]); }
        catch (Exception error) { if (_active && visit == _visit) Report("无法播放本地文件", error); }
    }

    private bool ClearGroups(Func<bool> current)
    {
        foreach (var group in Groups.ToArray())
        {
            group.ReleasePoster();
            if (!current()) return false;
        }
        Groups.Clear();
        return current();
    }

    public override void Cancel()
    {
        _active = false;
        var visit = ++_visit;
        if (_service is { } service && _changed is not null) service.Changed -= _changed;
        _changed = null;
        _service = null;
        _launcher = null;
        _play = null;
        _open = null;
        CanPlay = false;
        if (visit != _visit) return;
        foreach (var group in Groups.ToArray())
        {
            group.CanPlay = false;
            if (visit != _visit) return;
            group.ReleasePoster();
            if (visit != _visit) return;
        }
        base.Cancel();
    }

    public override void Dispose() { Cancel(); base.Dispose(); }
}

public sealed record LocalLibraryGenre(string Value, string Label);
