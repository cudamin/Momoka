using CommunityToolkit.Mvvm.Input;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

// 命令与记忆：打开卡片、播放全部、筛选/显示偏好读写与查询构造。

public sealed partial class LibraryViewModel : PageViewModel
{
    /// <summary>
    /// Where a card goes when it is invoked: wherever the shell says. <see cref="ShellPage.OpenItem"/>
    /// is the one place the 「detail page or another grid」 choice is made, so a poster in a library, one
    /// on the home page and 打开 in the context menu all agree about the same item.
    /// <para>
    /// This grid used to make that choice again for itself, and made it differently: a series, a season
    /// and a box set all went straight to a child grid. Opening 「99.9 刑事专业律师」 from its own library
    /// therefore landed on a bare grid of two season folders — no 简介, no 演职人员, no 单集列表 — while
    /// the very same poster clicked on the home page opened the series page. A movie went to the player
    /// for the same reason, which is the other half of 点卡片进详情页、点正中央的播放键才播放: the play key
    /// is what plays, and a card without one (a series, a season, a folder, a person) had nothing to lose
    /// by opening instead. A box set and a plain folder still answer with another grid — that is
    /// <see cref="DetailRequest.Supports"/>'s answer, not this page's.
    /// </para>
    /// </summary>
    internal void Open(CardItem card)
    {
        if (_actions is null || !_active || !card.IsCurrent) return;

        if (IsBrowseIndex)
        {
            _request!.BrowseGroup = card.Item.Name;
            _request.BrowseGroupId = card.Item.Id;
            RefreshBrowseChrome();
            _ = ReloadAsync();
            return;
        }
        RememberSearch(card.Item);
        _actions.OpenItem(card.Item);
    }

    /// <summary>
    /// Tooling: invokes the first row that drills down, exactly as a click on it would, and answers which
    /// row that was. Null when this grid holds nothing with a detail page — a library of box sets or of
    /// playlists answers a grid for every row it holds, so this is deliberately not
    /// <see cref="FirstItem"/>, which would leave the caller waiting for a page nobody opened.
    /// <para>
    /// Through <see cref="Open"/> rather than by asking the shell for a detail page directly, because that
    /// substitution is what let the routing above stay wrong: a check that opens the page itself proves
    /// the page works and says nothing about whether clicking a card ever reaches it.
    /// </para>
    /// </summary>
    internal EmbyItem? OpenFirstDetail()
    {
        if (Cards.FirstOrDefault(card => DetailRequest.Supports(card.Item)) is not { } card) return null;

        Open(card);
        return card.Item;
    }

    /// <summary>
    /// Every episode on this page, or null when its rows are not episodes — a mixed grid's neighbours
    /// are not each other's episodes, and offering them as 选集 would be wrong rather than merely
    /// unhelpful. What makes 「选集」 and 上一集/下一集 work off this grid instead of asking the server for a
    /// list it has already sent.
    /// </summary>
    internal IReadOnlyList<EmbyItem>? Episodes()
    {
        // 推荐页没有 Cards（三排各自装着卡），选集要从三排里凑：这一页上的单集本来就散在「继续观看」和
        // 「最近发布的剧集」两排里，右键一张卡时拿到的应该是它自己那一排那一批，不是空。
        var source = IsRecommendedPage
            ? RecommendedShelves.SelectMany(shelf => shelf.Cards)
            : Cards;
        var rows = source.ToList();
        var episodes = rows
            .Select(card => card.Item)
            .Where(item => item.Type == EmbyItemType.Episode)
            .ToList();

        return episodes.Count == rows.Count && episodes.Count > 0 ? episodes : null;
    }

    /// <summary>
    /// Which genres, tags or years the rows this grid is listing actually have.
    /// <para>
    /// The scope is this page's own query, which <see cref="EmbyClient.GetFilterValuesAsync"/> strips
    /// down to where to look: a list narrowed by the selection made from it empties itself as it is used.
    /// </para>
    /// </summary>
    internal async Task<IReadOnlyList<string>> FetchFilterValuesAsync(string key, CancellationToken cancellationToken) =>
        [.. (await FetchFilterOptionsAsync(key, cancellationToken).ConfigureAwait(true)).Select(value => value.Name)];

    /// <summary>筛选面板读取一个字段的可选值（含 id，Emby 的 GenreIds/StudioIds/TagIds 与 Jellyfin list 页 GenreIds 要发 id）；查询范围就是本页当前的 <see cref="BuildQuery"/>。</summary>
    internal async Task<IReadOnlyList<FilterValue>> FetchFilterOptionsAsync(string key, CancellationToken cancellationToken)
    {
        if (_request is null || Aggregated || _scope is not { IsAvailable: true } source) return [];
        if (BuildQuery(0) is not { } scope) return [];
        return await source.ExecuteAsync((client, token) => client.GetFilterOptionsAsync(key, scope, token), cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// A sort or filter change: the count the server reported is about a query that no longer exists,
    /// so the pager must not go on believing it.
    /// </summary>
    private void Requery()
    {
        _total = NotLoaded;
        _ = LoadAsync(reset: true);
    }

    partial void OnSortDescendingChanged(bool value)
    {
        if (_syncingDirection) return;
        // 降序时这一列不显示（见 AlphaVisibility），筛还留着就取消不了。
        if (value) ClearAlphaPrefix();
        if (IsPlexSection && value && PlexType?.Sorts.Any(sort => sort.Key == SortKey && sort.DescKey.Length > 0) != true)
        {
            ShowSort(SortLabel, false);
            return;
        }

        RememberSort();
        ResultsReset?.Invoke();
        Requery();
    }

    /// <summary>Puts the button in step with a newly chosen key, without that counting as a second change.</summary>
    private void ShowSort(string label, bool descending)
    {
        SortLabel = label;

        _syncingDirection = true;
        try { SortDescending = descending; }
        finally { _syncingDirection = false; }
    }

    /// <summary>
    /// The live settings object, read through the service every time rather than copied into a field: it is
    /// one instance for the process and the settings page edits it in place, so a copy taken at
    /// <see cref="Attach"/> would go stale the next time the settings window touched anything.
    /// </summary>
    private AppSettings Settings => _settings!.Settings;

    /// <summary>
    /// The sort this grid should open on: what it was last left in, or the key that suits what it lists.
    /// A season opened in alphabetical order is the one ordering that is always wrong, which is why the
    /// default is per preset rather than a single global one.
    /// </summary>
    private void RestoreSort()
    {
        var request = _request!;
        if (IsPlexSection)
        {
            SortKey = EmbySortBy.Name;
            ShowSort("标题", false);
            RestorePlexSort();
            return;
        }
        if (IsServerPlaylistPage)
        {
            SortKey = "ListItemOrder";
            ShowSort("列表顺序", false);
            return;
        }
        if (UsesNativeLayout)
        {
            var fnNasFallback = IsFolderDrillDown ? FnNasSortCatalog.FolderDefault : FnNasSortCatalog.Default;
            SortKey = fnNasFallback.Value;
            var fnNasLabel = fnNasFallback.Label;
            var fnNasDescending = fnNasFallback.DescendingByDefault;

            if (MemoryKey() is { } fnNasMemoryKey
                && Settings.Ui.Sort.TryGetValue(fnNasMemoryKey, out var fnNasSaved)
                && FnNasSortCatalog.Find(fnNasSaved.By) is { } savedOption)
            {
                SortKey = savedOption.Value;
                fnNasLabel = savedOption.Label;
                fnNasDescending = fnNasSaved.Descending;
            }

            ShowSort(fnNasLabel, fnNasDescending);
            return;
        }

        if (UsesListLayout)
        {
            var jellyfinOptions = JellyfinLibrary.SortOptions(request.CollectionType, Section)
                .Where(option => SupportsSort(option.Value)).ToList();
            var jellyfinFallback = JellyfinLibrary.DefaultSort(request.CollectionType, Section);
            if (!jellyfinOptions.Contains(jellyfinFallback)) jellyfinFallback = jellyfinOptions.FirstOrDefault() ?? jellyfinFallback;

            SortKey = jellyfinFallback.Value;
            var jellyfinLabel = jellyfinFallback.Label;
            var jellyfinDescending = jellyfinFallback.DescendingByDefault;

            if (MemoryKey() is { } jellyfinMemoryKey
                && Settings.Ui.Sort.TryGetValue(jellyfinMemoryKey, out var jellyfinSaved)
                && jellyfinOptions.FirstOrDefault(option => option.Value == jellyfinSaved.By) is { } jellyfinSavedOption)
            {
                SortKey = jellyfinSavedOption.Value;
                jellyfinLabel = jellyfinSavedOption.Label;
                jellyfinDescending = jellyfinSaved.Descending;
            }

            ShowSort(jellyfinLabel, jellyfinDescending);
            return;
        }

        var preset = SortPreset;
        var fallback = UsesLibrarySortCatalog
            ? LibrarySortCatalog.Default(request.CollectionType, SortSection)
            : EmbySortBy.Default(preset);
        var options = UsesLibrarySortCatalog
            ? LibrarySortCatalog.For(request.CollectionType, SortSection, SourceServerVersion)
            : EmbySortBy.For(preset, SourceServerVersion);

        if (!SupportsSort(fallback.ValueOf(preset))) fallback = EmbySortBy.Default(preset);
        SortKey = fallback.ValueOf(preset);
        var label = fallback.Label;
        var descending = fallback.DescendingByDefault;

        if (MemoryKey() is { } memoryKey
            && Settings.Ui.Sort.TryGetValue(memoryKey, out var saved)
            && options.FirstOrDefault(option => option.ValueOf(preset) == saved.By) is { } option
            && option.AppliesTo(preset, SourceServerVersion)
            && SupportsSort(saved.By))
        {
            SortKey = saved.By;
            label = option.Label;
            descending = saved.Descending;
        }

        ShowSort(label, descending);
    }

    private bool SupportsSort(string value) => Caps.UsesFixedSortCatalog
        ? Momoka.FnNas.FnNasMediaAdapter.SupportsSort(value)
        : Caps.UsesSectionSortCatalog
            ? IsPlexSection ? PlexType?.Sorts.Any(sort => sort.Key == value) == true : Momoka.Plex.PlexMediaAdapter.SupportsSort(value)
            : !Caps.UsesListLayout || JellyfinQuery.SupportsSort(value);

    private void RememberSort()
    {
        if (MemoryKey() is not { } memoryKey) return;

        var ui = Settings.Ui;
        ui.Sort[memoryKey] = new LibrarySort { By = SortKey, Descending = SortDescending };

        // Not saved here: the settings file is written on exit, and a sort change is not worth a disk
        // write on every click.
    }

    /// <summary>
    /// 这一面墙打开时用哪一套显示设置，与排序同一套记忆：一个库一份，电影库和电视剧库各是各的。
    /// </summary>
    /// <remarks>
    /// 主页某一排点进来的两页（继续观看、接下来看）不问记忆，直接开在缩略图视图 —— 2026-09-14
    /// 「图片要用背景图」：这两页装的是看了一半的条目，卡片该是 16:9 的剧照（<c>CardItem</c> 宽卡先要 Thumb、
    /// 再要 Backdrop），和主页那两排长得一样，而不是一面 2:3 的海报墙。这两页没有 <see cref="MemoryKey"/>
    /// （不是哪个库的根），视图选择记不住也不该记：每次进来都先给背景图，页内想换海报再换。
    /// <para>
    /// 旧文件里只有 <c>UiSettings.Views</c>（一个库一个形状）。读到它就搬进新的那一份，从此
    /// 视图、图像大小、分组、字段一起记 —— 不迁移的话，升级后每个库都会退回默认。
    /// </para>
    /// </remarks>
    private void RestoreDisplay()
    {
        if (_request?.Row is not null)
        {
            _display = new LibraryDisplay { View = LibraryView.Thumb };
            RaiseDisplay();
            return;
        }

        var saved = MemoryKey() is { } memoryKey ? SavedDisplay(memoryKey) : null;
        // 网页端电影库的「收藏」签与「影片」签共用同一个 settingsKey（videos.js：favorites → VideosTab，
        // 都是 «库»-1-videos），所以这一格没写过自己的显示设置时先继承「影片」那一格，改过后独立保存（审计 D8）。
        // 其余分区在网页端各有自己的 key 与默认值（「集」默认只有标题），不继承。
        if (saved is null && Section == LibrarySection.Favorites && Caps.SharesFavoritesDisplayWithItems(CollectionType)
            && MemoryKey() is { } sectionKey && BrowsingPreferences.DisplayOwnerKey(sectionKey) is { } ownerKey)
            saved = SavedDisplay(ownerKey);
        if (saved is not null)
        {
            _display = saved.Normalized();
        }
        else
        {
            _display = LibraryDisplayCatalog.DefaultFor(Section, IndexKind);
        }

        // Jellyfin's tabs have their own layout menus; an Emby-only shape (表格, 光盘封面, 徽标) restored
        // from a shared library entry becomes a poster rather than a view the Jellyfin 布局 menu cannot
        // offer or change back from.
        if (UsesListLayout) _display = JellyfinLibrary.Fit(_display, CollectionType, Section);

        RaiseDisplay();
    }

    /// <summary>
    /// 这个库记着的那一份，或者 null。旧字段（<see cref="UiSettings.Views"/>）只在没有新记录时读一次，
    /// 读到就顺手写进新记录，下一次起就走新字段。
    /// </summary>
    private LibraryDisplay? SavedDisplay(string memoryKey)
    {
        if (Settings.Ui.Display.TryGetValue(memoryKey, out var saved)) return saved;
        if (!Settings.Ui.Views.TryGetValue(memoryKey, out var legacy)) return null;

        var migrated = new LibraryDisplay { View = legacy };
        Settings.Ui.Display[memoryKey] = migrated;
        return migrated;
    }

    private void RememberDisplay()
    {
        if (MemoryKey() is not { } memoryKey) return;

        Settings.Ui.Display[memoryKey] = _display.Clone();
    }

    /// <summary>把依赖这套设置的读数一起喊一遍（行高、格宽、视图名、取图顺序）。</summary>
    private void RaiseDisplay(bool switchShape = false)
    {
        var target = MinimumCardWidth;
        if (target != _gridTarget)
        {
            _gridTarget = target;
            _gridFit = LibraryCardMetrics.FitWall(_gridWidth, target);
        }
        if (switchShape)
        {
            if (UsesNativeLayout) _fnNasCardView = View;
            var wide = CardBuildWide;
            foreach (var card in Cards) card.SwitchLibraryShape(CardBuildWidth, wide);
        }
        else if (UsesNativeLayout)
        {
            var changedView = _fnNasCardView is { } previous && previous != View;
            _fnNasCardView = View;
            if (changedView && _images is not null)
                for (var index = 0; index < Cards.Count; index++)
                {
                    var previousCard = Cards[index];
                    var replacement = NewCard(previousCard.Item);
                    previousCard.AbandonPoster();
                    Cards[index] = replacement;
                }
        }
        // 这一页真正生效的字段：换页（文件夹 ↔ 节目 ↔ 集 ↔ 索引页）也要重算，所以放在这里而不是只算一次。
        _fields = LibraryDisplayCatalog.Applied(_display.Fields, Section, View, IndexKind, CollectionType);
        // 卡片宽度就是这一面墙此刻按哪一档画的 —— 自检与探针读的是它，它得跟着图像大小走。
        CardWidth = CardBuildWidth;
        AnnounceLayout(
            nameof(View), nameof(CardSize), nameof(GroupIntoCollections), nameof(Fields),
            nameof(ViewGlyph), nameof(ViewLabel), nameof(FnNasLayoutWide),
            nameof(RowHeight), nameof(CellWidth), nameof(CardMinWidth),
            nameof(GridColumns), nameof(CardBuildWidth), nameof(CardImageTypes));
        UpdateSearchGroupMetrics();
    }

    /// <summary>
    /// 需求 5：the filters this grid should open on, restored on the same terms as the sort. A clone,
    /// because the panel edits this object in place and settings must not change under the file writer
    /// until <see cref="RememberFilters"/> says so.
    /// </summary>
    private void RestoreFilters()
    {
        if (UsesSectionCatalog)
        {
            _filters = new();
            ShowPlexFilterState();
            return;
        }
        _filters = SupportsBrowseConditions && MemoryKey() is { } memoryKey
            && Settings.Ui.Filters.TryGetValue(memoryKey, out var saved)
                ? saved.Clone()
                : new ItemFilters();

        // A library that switched product (or a settings file written while it was Emby) may carry ids
        // Jellyfin's panel cannot show. They would not be counted or drawn, but they would still be sent;
        // pruning keeps the visible selection and the query saying the same thing.
        if (UsesListLayout) _filters = JellyfinLibrary.Prune(_filters, FilterCollectionType, Section);

        ShowFilterState();
    }

    private void RememberFilters()
    {
        if (MemoryKey() is not { } memoryKey) return;

        var ui = Settings.Ui;

        // IsBlank, not IsEmpty: a selection this build cannot read is still the user's, and dropping it
        // the moment they touch the panel would lose it for the build that can.
        if (_filters.IsBlank) ui.Filters.Remove(memoryKey);
        else ui.Filters[memoryKey] = _filters.Clone();
    }

    private void ShowFilterState()
    {
        if (UsesSectionCatalog) { ShowPlexFilterState(); return; }
        if (UsesNativeLayout)
        {
            ShowFnNasFilterState();
            return;
        }

        FilterCount = _filters.Count;
        var fields = UsesListLayout ? JellyfinLibrary.FilterFields(FilterCollectionType, Section) : EmbyFilterBy.Fields;
        FilterTooltip = FilterCount == 0 ? UiText.Translate("筛选") : _filters.Describe(fields);

        // 用户 2026-12-24 令 Emby／Jellyfin 媒体库详情页不显示生效筛选标签行，只保留按钮上的数字与提示。
        FilterChips.Clear();
        OnPropertyChanged(nameof(FilterChipsVisibility));
    }

    private void ShowFnNasFilterState()
    {
        var active = FnNasFilterRows.Where(row => row.SelectedValue.Length > 0).ToList();
        FilterCount = active.Count;
        FilterTooltip = FilterCount == 0 ? UiText.Translate("筛选") : string.Join("；", active.Select(row => $"{row.Label}：{row.SelectedLabel}"));

        // 飞牛的筛选面板自己就是「哪几条在生效」：选中的值在面板里保持高亮，收起来的时候按钮上还有数字。
        // 不再往工具栏下面铺一行可点的标签 —— 用户 2026-10-19 令「点击选项后不要在界面添加标签」。
        FilterChips.Clear();
        AnnounceLayout(nameof(FilterChipsVisibility), nameof(FilterButtonWidth), nameof(FnNasFilterClearVisibility));
    }

    /// <summary>整行清空 —— 飞牛面板底部那颗键；Plex 的清除走自己的命令。</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        if (UsesSectionCatalog) { _ = ClearPlexFiltersAsync(); return; }
        if (UsesNativeLayout)
        {
            if (FnNasFilterRows.Count == 0) return;
            foreach (var row in FnNasFilterRows) row.Reset();
            ApplyFnNasFilters();
            return;
        }

        if (_filters.IsBlank) return;

        _filters.Clear();
        ApplyFilters();
    }

    /// <summary>
    /// Where this grid's sort and filters are remembered, or null for a grid whose state is not worth
    /// keeping. Only library roots qualify: a folder or a season would add an entry to settings.json
    /// every time one was opened.
    /// </summary>
    private string? MemoryKey() =>
        _request is { ParentId: { Length: > 0 } id } && (CollectionType is not null || UsesNativeLayout && IsFolderDrillDown)
            && _scope is { IsAvailable: true } scope
            ? BrowsingPreferences.LibraryKey(scope.Connection, id)
                + (Section == LibrarySection.Items ? "" : "/section/" + Section) : null;

    private string Describe() =>
        _total <= 0 ? (Cards.Count == 0 ? UiText.Translate("没有内容") : UiText.Format("共 {0} 项", Cards.Count))
        : Cards.Count >= _total ? UiText.Format("共 {0} 项", _total)
        : UiText.Format("已加载 {0} / {1} 项", Cards.Count, _total);

    /// <summary>
    /// The query this grid is showing, or null when there is nothing to ask: the search page before a
    /// term is typed. Null rather than a query with an empty term, because Emby answers 「no term, no
    /// parent」 with its library root — a wrong answer that looks like a right one.
    /// </summary>
    private ItemQuery? BuildQuery(int start)
    {
        return BuildRangeQuery(start, LibraryBrowse.ChunkSize);
    }

    private ItemQuery? BuildRangeQuery(int start, int limit)
    {
        var query = BuildQueryCore(start, limit);

        // Jellyfin 的字母精准筛选（alphaPicker 的 NameStartsWith／NameLessThan）：只加在 Jellyfin 库页与
        // list 页那一份查询上，分页与计数都带着它，所以「点 B 只剩 B 开头的」在第二页之后也成立。
        // `#` 那一格照网页端写 NameLessThan='A'（movies.js / list.js 的 if (newValue === '#') 分支）。
        if (query is not null && JellyfinAlpha is { Length: > 0 } prefix)
        {
            if (prefix == "#") query.NameBefore = "A";
            else query.NamePrefix = prefix;
        }

        if (query is not null) query.FnNasFilters = UsesNativeLayout ? _fnNasFilters.Clone() : null;
        if (query is not null && IsPlexSection && (PlexCatalog?.Types.Count > 0 || _plexFilters.HasConditions))
        {
            query.PlexFilters = _plexFilters.Clone();
            query.PlexSortKey = PlexType?.Sorts.Any(sort => sort.Key == SortKey) == true ? SortKey : null;
        }
        // Jellyfin 10.x 剧集网格：未勾「未播出的剧集」时显式排除虚拟未播集（10.10 filterdialog.js）；
        // 12.x 由 EmbyClient 的 12 路由门控移除。
        if (query is not null && UsesListLayout && !_filters.Has("futureEpisode")
            && JellyfinLibrary.HasFutureEpisodeFilter(FilterCollectionType, Section))
            query.IsVirtualUnaired = false;
        return query;
    }

    private ItemQuery? BuildQueryCore(int start, int limit)
    {
        var request = _request!;

        if (request.IsSearch)
        {
            return LibrarySearch.Query(request.SearchTerm, request.SearchCategory, start, limit);
        }

        if (request.IsFavorites)
            return ItemQuery.Favorites(start, limit, SortKey, SortDescending, _filters.Clone());

        // 主页某一排点进来的那一页（2026-09-14「新增点击图中红框的标题可以进入对应的页面」）。和演职人员、
        // 类型那两支并排：它同样不是文件夹、没有父级，落到下面那一支就成了「服务器的媒体库列表」。
        // 排在它们之前是因为这一页的身份最强 —— Row 一填上，别的字段本就该都是空的。
        if (request.Row is { } row)
        {
            return row switch
            {
                // 继续观看这一页没有通用查询可发：它整份由服务器那条 Resume 接口给（见 IsResumePage 与
                // ReadAsync），这里返回 null 是「这一页不发通用查询」，不是「这一页没得问」—— LoadAsync 先问
                // ReadAsync，这一支走不到。
                //
                // 2026-09-22 之前这里发的是 ItemQuery.Resume（Filters=IsResumable）。那一条只问「有没有播放
                // 进度」，不问「标没标已看」「有没有被移出继续观看」：同一天服务器上它给 9 条、Resume 接口给
                // 1 条，于是主页那排 1 项、点进去 9 项。这个差别在通用查询里补不出来 ——
                // Filters=IsResumable,IsUnplayed 只收到 4 条，而「被移出」没有对应的筛选词，把
                // NotHiddenFromResume 塞进去会被服务器静默丢掉（实测）。那个工厂因此一并删了：留着它只会让
                // 下一个人再走一遍这条错路。
                HomeLayout.HomeRowTarget.Resume => null,

                // 接下来看：Emby 的 NextUp 是「这部剧的下一集还没看」，落到通用查询上是「一集都还没看过的
                // 剧集」。所以走自己的工厂（2026-09-14 从 Resume 拆出来的另一半），多给一个把单集排除掉的
                // 类型名单 —— 一集继承整部剧的已看状态，单集留在里面，一部看了一半的剧也会满足「没看完」，
                // 两页就长成同一页了。这一页的判据不跟继续观看那一页走：两页问的是两个问题。
                //
                // Jellyfin 不在这里：它的「接下来看」页照网页端问 Shows/NextUp 本身（见 IsJellyfinNextUpPage
                // 与 ReadSourceAsync），没有通用查询可发 —— 这一支返回 null 是「这一页不走通用查询」，
                // 不是「这一页没得问」。
                HomeLayout.HomeRowTarget.NextUp when IsJellyfinNextUpPage => null,
                HomeLayout.HomeRowTarget.NextUp =>
                    ItemQuery.NextUp(start, limit, SortKey, SortDescending, _filters,
                        [EmbyItemType.Series, EmbyItemType.Movie, EmbyItemType.Video]),

                _ => null
            };
        }

        if (request.PlexRelation is { } relation)
            return new ItemQuery
            {
                ParentId = relation.SectionId,
                PlexRelation = relation,
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };

        // 演职人员：a person's credits. Ahead of the folder query on purpose — a person has no children,
        // so the query below would answer with the server's library list instead of an empty grid, which
        // is a far more confusing wrong answer.
        if (request.PersonId is { Length: > 0 } personId)
        {
            return new ItemQuery
            {
                PersonId = personId,
                PersonTypes = request.PersonType is { Length: > 0 } personType ? [personType] : [],
                Recursive = true,
                IncludeItemTypes = ItemQuery.SweptTypes,
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };
        }

        // 按类型浏览：一个类型横跨所有媒体库，所以没有 ParentId，全库递归加一个 Genres。排在文件夹那一支
        // 前面，理由和演职人员那一支一样 —— 它也没有父级，落到下面就成了「服务器的媒体库列表」。
        // 类型不进 Filters 而是走请求自己那一格：它是「这一页是什么」，不是「在这一页里再筛一下」，所以工具栏
        // 底下那一行筛选条点不掉它 —— 点掉了这一页就没有身份了。
        if (request.Genre is { Length: > 0 } genre)
        {
            return new ItemQuery
            {
                Genre = genre,
                Recursive = true,

                // 不含单集：一集继承整部剧的类型，带上它就是同一部剧在这一格里出现二十遍。音乐同理不在内
                // （同搜索那一支）。
                IncludeItemTypes = [EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Video],
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };
        }

        // Jellyfin's list page asks for the item's children, not the whole library: list.js's getItems
        // sends ParentId + SortBy and leaves Recursive/IncludeItemTypes unset whenever the request has a
        // parent item. That is what turns a mixed-content root into its 44 folder rows.
        if (UsesListLayoutPage)
            return new ItemQuery
            {
                ParentId = request.ParentId,
                Recursive = false,
                IncludeItemTypes = [],
                SortBy = SortKey,
                Descending = SortDescending,
                StartIndex = start,
                Limit = limit,
                Filters = _filters.Clone()
            };

        if (IsSectionLibrary)
            return LibraryBrowse.Query(request.CollectionType!, request.ParentId!, request.Section,
                start, IsUpcomingPage ? LibraryUpcoming.PageSize : limit, SortKey, SortDescending, _filters,
                request.BrowseGroup, _display, request.BrowseGroupId, serverKind: SourceServerKind);

        // 飞牛库根（电影、节目、混合）都照官网页端问电影、节目、文件夹、视频 —— 飞牛的库分类不描述
        // 内容，按分类收窄会漏项；Emby 的 mixed 预设不含文件夹。
        var types = UsesNativeLayout
            ? FnNasLibraryQuery.Types(request.CollectionType)
            : ItemQuery.FlattenedTypes(request.CollectionType);

        return new ItemQuery
        {
            ParentId = request.ParentId,
            // Recursive only at a library root. Below one, the folder tree is what the user is walking:
            // flattening a series would put every episode of every season on one page.
            Recursive = types.Count > 0,
            IncludeItemTypes = types,
            // 飞牛文件夹下钻页发 parent_guid 取直接子项；库根仍发 ancestor_guid。
            FnNasDirectChildren = IsFolderDrillDown,
            // 「其他」库上下文：菜单按官方 canRescrap/canDelete 判据收起入口。
            FnNasOtherLibrary = UsesNativeLayout && request.FnNasOtherLibrary,
            SortBy = SortKey,
            Descending = SortDescending,
            StartIndex = start,
            Limit = limit,
            // Sent unconditionally: an empty selection contributes no parameters, so there is nothing to
            // branch on and no way for the query and the panel to disagree.
            Filters = _filters.Clone()
        };
    }
}
