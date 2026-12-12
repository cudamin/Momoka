using System.Text.Json;
using Microsoft.UI.Xaml;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 排序与筛选项：排序菜单、飞牛筛选、Jellyfin 视图切换。

public sealed partial class LibraryViewModel : PageViewModel
{
    /// <summary>
    /// The sort flyout's contents, rebuilt on every open rather than once. Which keys apply depends on
    /// what this grid lists and on a server version that may still have been in flight when the page
    /// opened, and the tick has to follow a sort restored from settings — all three are known at open
    /// time and none of them reliably before it.
    /// </summary>
    internal IReadOnlyList<SortEntry> SortEntries()
    {
        if (_request is null) return [];
        if (IsServerPlaylistPage) return [];

        if (IsPlexSection) return PlexSortEntries();

        if (IsFnNas)
            return [.. FnNasSortCatalog.Options.Select(option =>
                new SortEntry(option, option.Value == SortKey, SortDescending))];

        if (IsJellyfin)
            return [.. JellyfinLibrary.SortOptions(_request.CollectionType, Section)
                .Where(option => SupportsSort(option.Value))
                .Select(option => new SortEntry(option, option.Value == SortKey, SortDescending))];

        var preset = SortPreset;

        return
        [
            .. (UsesLibrarySortCatalog
                    ? LibrarySortCatalog.For(_request.CollectionType, SortSection, SourceServerVersion)
                    : EmbySortBy.For(preset, SourceServerVersion))
                .Where(option => SupportsSort(option.ValueOf(preset)))
                .Select(option => new SortEntry(option, option.ValueOf(preset) == SortKey, SortDescending))
        ];
    }

    /// <summary>
    /// The arrow on the ticked row: same field, other direction. Guarded rather than trusting the caller,
    /// because a menu rebuilt while the query was in flight can be pressed for a key that is no longer it.
    /// </summary>
    internal void FlipSort(EmbySortOption option)
    {
        if (!_active || !SourcesAvailable || _request is null || Aggregated) return;
        if ((IsJellyfin || IsPlex ? option.Value : option.ValueOf(SortPreset)) != SortKey) return;
        if (IsPlexSection && PlexType?.Sorts.Any(sort => sort.Key == SortKey && sort.DescKey.Length > 0) != true) return;

        SortDescending = !SortDescending;
    }

    /// <summary>A key was picked out of the flyout.</summary>
    internal void ChooseSort(EmbySortOption option)
    {
        if (!_active || !SourcesAvailable || _request is null || _actions is null || Aggregated) return;

        var key = IsJellyfin || IsPlex ? option.Value : option.ValueOf(SortPreset);
        if (!SupportsSort(key)) return;

        // Emby's own behaviour, and the only sensible one: a date key opens newest first and a name key
        // A to Z. Choosing 加入日期 and being shown the oldest thing in the library is never what was
        // meant, however the direction happened to be left by the previous key.
        if (SortFilterVisibility != Visibility.Visible) return;
        if (IsJellyfin)
        {
            if (!JellyfinLibrary.SortOptions(_request.CollectionType, Section).Any(entry => entry.Value == key)) return;
        }
        else if (IsPlexSection)
        {
            if (PlexType?.Sorts.Any(sort => sort.Key == key) != true) return;
        }
        else if (!IsFnNas && !option.AppliesTo(SortPreset, SourceServerVersion)) return;
        if (key == SortKey && option.DescendingByDefault == SortDescending) return;

        SortKey = key;
        // 换了排序，字母筛选就不再有落点（那一列只在名称序里）；留着它就成了取消不了的筛选。
        ClearAlphaPrefix();
        ShowSort(option.Label, option.DescendingByDefault);
        RememberSort();
        ResultsReset?.Invoke();
        Requery();

        Log.Debug(Category, $"排序方式：{option.Label}（{key}）{(SortDescending ? "降序" : "升序")}");
    }

    /// <summary>
    /// 设置面板改了东西。按新的一套重建卡片，而不是把旧卡片拉大 —— 为 170 像素解出来的图放到 300 像素上
    /// 就是一张糊图，而换了字段之后服务器还没把新字段送过来，只有重查一次才拿得到。
    /// </summary>
    /// <param name="next">面板上拼出来的那一套。</param>
    /// <param name="remember">探针走查时传 false：看过就走，不把库留在别的形状上。</param>
    /// <param name="requery">
    /// 探针走查传 false：那一趟只想知道每种形状把网格量成什么样，不要顺手把卡片清空重查 ——
    /// 自检随后要数这一页的卡片，重查还没回来时数到的是 0。
    /// </param>
    internal void ApplyDisplay(LibraryDisplay next, bool remember = true, bool requery = true)
    {
        var normalized = next.Normalized();
        if (SameDisplay(normalized, _display)) return;

        _display = normalized;
        if (remember) RememberDisplay();
        RaiseDisplay();
        if (requery) Requery();

        Log.Debug(Category, $"显示设置：{ViewLabel}，{LibraryDisplayCatalog.LabelOf(CardSize)}，"
            + $"字段 {Fields.Count} 项，分组 {(GroupIntoCollections ? "开" : "关")}");
    }

    private static bool SameDisplay(LibraryDisplay left, LibraryDisplay right) =>
        left.View == right.View
        && left.CardSize == right.CardSize
        && left.FnNasPosterView == right.FnNasPosterView
        && left.GroupIntoCollections == right.GroupIntoCollections
        && left.Fields.SequenceEqual(right.Fields);

    /// <summary>
    /// 播放全部: the grid's first playable row, with the whole grid as the playlist — Emby's own
    /// btnPlay. Falls back to the first page's rows when not everything has arrived; the player asks
    /// the server for what follows.
    /// </summary>
    internal async Task PlayAllAsync()
    {
        if (SelectingItems || _request is null || _actions is null || !HasPlayable) return;

        var (items, token) = await PlayableItemsAsync().ConfigureAwait(true);
        if (SelectingItems || items.Count == 0 || !IsCurrent(token)) return;

        Log.Info(Category, $"播放全部：{items.Count} 项，从「{items[0].Name}」开始");
        await _actions.PlayAsync(items[0], episodes: new UserPlaybackQueue(items)).ConfigureAwait(true);
    }

    /// <summary>
    /// 随机播放: the same list, shuffled — Emby's btnShuffle. Shuffled here rather than by asking the
    /// server to sort randomly, so 选集 shows the order the user is actually going to hear.
    /// </summary>
    internal async Task PlayRandomAsync()
    {
        if (SelectingItems || _request is null || _actions is null || !HasPlayable) return;

        var (items, token) = await PlayableItemsAsync().ConfigureAwait(true);
        if (SelectingItems || items.Count == 0 || !IsCurrent(token)) return;

        var random = Random.Shared;
        for (var index = items.Count - 1; index > 0; index--)
        {
            var swap = random.Next(index + 1);
            (items[index], items[swap]) = (items[swap], items[index]);
        }

        Log.Info(Category, $"随机播放：{items.Count} 项，从「{items[0].Name}」开始");
        await _actions.PlayAsync(items[0], episodes: new UserPlaybackQueue(items)).ConfigureAwait(true);
    }

    /// <summary>
    /// The playable rows this grid can hand the player right now. Loaded rows first; when the server
    /// has more than one page and the user has not scrolled, the rest are asked for in one go — 播放
    /// 全部 with only the first hundred is 播放前一百.
    /// </summary>
    private async Task<(List<EmbyItem> Items, CancellationToken Token)> PlayableItemsAsync()
    {
        var loaded = Cards.Select(card => card.Item).ToList();
        var hasMore = HasMore || HasPrevious;
        if (HasPrevious) loaded.Clear();
        var queryToken = _queryToken;
        var token = BeginLoad();
        try
        {
            if (Section == LibrarySection.Folders || IsFolderDrillDown)
            {
                var all = await PlayableList.CollectAsync([], true,
                    (start, ct) => ReadFolderPlayablePageAsync(start, ct),
                    () => IsCurrent(token), token).ConfigureAwait(true);
                return (all, token);
            }
            if (Aggregated)
            {
                var cursor = NewCursor();
                var all = await PlayableList.CollectAsync([], true,
                    async (_, ct) => await ReadCursorAsync(cursor, ct).ConfigureAwait(true),
                    () => IsCurrent(token), token).ConfigureAwait(true);
                return (all, token);
            }
            var items = await PlayableList.CollectAsync(
                loaded, hasMore,
                IsResumePage ? async (start, ct) => await ReadSourceAsync(_sources[0], start, ct).ConfigureAwait(true) : ReadAsync,
                () => IsCurrent(token) && QueryCurrent(queryToken), token,
                startIndex: IsResumePage ? _cursor?.ConsumedCount : HasPrevious ? 0 : null).ConfigureAwait(true);
            return (IsResumePage ? items.DistinctBy(item => item.IdentityKey).ToList() : items, token);
        }
        finally
        {
            EndLoad(token);
        }
    }

    /// <summary>
    /// 文件夹页的播放清单。这一页摆的是文件夹，可播的东西在它们下面；按网页端文件夹页的做法递归问服务器，
    /// 要电影、单集和未识别视频。排序沿用这一页的排序，翻页照 <see cref="PlayableList"/> 那一套。
    /// </summary>
    private async Task<ItemsResult?> ReadFolderPlayablePageAsync(int start, CancellationToken token)
    {
        if (_scope is not { IsAvailable: true } scope || _request?.ParentId is not { Length: > 0 } parent)
            return null;
        var query = new ItemQuery
        {
            ParentId = parent,
            Recursive = true,
            IncludeItemTypes = [EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.Video],
            SortBy = SortKey,
            Descending = SortDescending,
            StartIndex = start,
            Limit = Math.Max(50, LibraryBrowse.ChunkSize)
        };
        return await scope.ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token).ConfigureAwait(true);
    }

    /// <summary>
    /// 字母跳转：which row the letter bar should land on. The count of rows at or after the letter,
    /// in the grid's own sort, tells the index — asked of the server with <c>Limit 0</c> rather than
    /// walked locally, because not every row of the library is in memory. Null when the query cannot
    /// be answered.
    /// </summary>
    /// <returns>The index of the first row at or after the letter, and the letter to light up.</returns>
    internal async Task<(int Index, string Letter)?> JumpToAsync(string letter)
    {
        if (!_active || Aggregated || Busy || !_firstPage || _scope is not { IsAvailable: true } scope || BuildQuery(0) is not { } source)
            return null;
        if (IsPlex) return await JumpPlexAsync(letter).ConfigureAwait(true);
        var queryToken = _queryToken;
        var jumpToken = _jumps.Begin();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(queryToken, jumpToken);
        var token = stopping.Token;
        try
        {
            var total = await CountAsync(scope, source, null, token).ConfigureAwait(true);
            if (!QueryCurrent(queryToken) || token.IsCancellationRequested) return null;
            var before = letter == "#" ? total : await CountAsync(scope, source, letter, token).ConfigureAwait(true);
            if (!QueryCurrent(queryToken) || token.IsCancellationRequested) return null;
            var index = Math.Clamp((int)(total - before), 0, Math.Max(0, (int)total - 1));
            await LoadUntilAsync(index).ConfigureAwait(true);
            var local = LocalIndexOf(index);
            if (!QueryCurrent(queryToken) || token.IsCancellationRequested || local < 0 || local >= Cards.Count) return null;
            return (local, CurrentLetterOf(local));
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error)
        {
            if (QueryCurrent(queryToken)) Report(UiText.Translate("字母跳转失败"), error);
            return null;
        }
    }

    /// <summary>One count query with <c>Limit 0</c>, or null when it cannot be answered. With a
    /// letter, the count is of rows <b>at or after</b> that letter — <c>ItemQuery</c> sends it as
    /// <c>NameStartsWithOrGreater</c>, not a plain prefix count.</summary>
    /// <remarks>
    /// 索引页（类型、播出平台）要问的是 `/Genres` 与 `/Studios`，不是 `Users/{id}/Items` —— 那一页列出来的
    /// 是类型名与台名，拿剧集去数只会数出另一批东西，字母跳转会落在错的行上。请求仍借 <see cref="ItemQuery"/>
    /// 拼：这两个端点接的是同一套查询参数（ParentId / IncludeItemTypes / Recursive / SortBy /
    /// NameStartsWithOrGreater / StartIndex / Limit），差别只在端点和要不要 UserId，而那两件事
    /// <see cref="EmbyClient.GetLibraryItemsAsync"/> 已经知道怎么分（2026-10-18 对着本机 4.10.1.0 实测：
    /// 播出平台 133 项、`NameStartsWithOrGreater=B` 数回 124）。`Fields` 清空：这一趟只读总数。
    /// </remarks>
    private async Task<long> CountAsync(EmbySessionScope scope, ItemQuery source, string? letter, CancellationToken token)
    {
        var query = new ItemQuery
        {
            ParentId = source.ParentId,
            SearchTerm = source.SearchTerm,
            Recursive = source.Recursive,
            IncludeItemTypes = source.IncludeItemTypes,
            SortBy = source.SortBy,
            Descending = source.Descending,
            StartIndex = 0,
            Limit = 0,
            Fields = "",
            IsPlayed = source.IsPlayed,
            IsFavorite = source.IsFavorite,
            Genre = source.Genre,
            Studio = source.Studio,
            PersonId = source.PersonId,
            PersonTypes = source.PersonTypes,
            Filters = source.Filters,
            MediaTypes = source.MediaTypes,
            NameStartsWith = letter
        };

        scope.ThrowIfUnavailable();
        var result = IsBrowseIndex
            ? await scope.ExecuteAsync((client, ct) => client.GetLibraryItemsAsync(
                _request!.CollectionType!, Section, null, query, ct), token).ConfigureAwait(true)
            : await scope.ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token).ConfigureAwait(true);
        scope.ThrowIfUnavailable();

        return result.TotalRecordCount;
    }

    /// <summary>
    /// The letter a given row starts with — what the bar should light up after a jump or a scroll.
    /// SortName when the server sent one, else the name; uppercased, and # for anything that is not a
    /// letter, which is the bar's own first bucket.
    /// <para>
    /// 2026-12-10 起这一列在 Emby 上写的是服务器给的首字（阿、八、F…），所以「这一行属于哪一格」不再只
    /// 有字母与 # 两种答案：首字本身就是组名时点它。空的 <see cref="_alphaLetters"/> 仍是旧的 A–Z
    /// 口径 —— 非字母归 #，别把中文名点成一格不存在的按钮。
    /// </para>
    /// </summary>
    internal string CurrentLetterOf(int index)
    {
        if (index < 0 || index >= Cards.Count) return "#";

        var name = Cards[index].Item.SortName is { Length: > 0 } sort ? sort : Cards[index].Item.Name;
        var first = name.TrimStart().FirstOrDefault();
        if (first == default) return "#";

        var label = char.IsAsciiLetter(first) ? char.ToUpperInvariant(first).ToString() : first.ToString();
        if (_alphaLetters.Count == 0) return char.IsAsciiLetter(first) ? label : "#";
        return _alphaLetters.Contains(label, StringComparer.Ordinal) ? label : "#";
    }

    /// <summary>
    /// 需求 5：something was ticked in the panel, which edits <see cref="Filters"/> in place. Applied at
    /// once, with the panel still open: the grid is right behind it, and it is the answer to the tick.
    /// </summary>
    internal void ApplyFilters()
    {
        ShowFilterState();
        RememberFilters();
        ResultsReset?.Invoke();
        Requery();

        Log.Debug(Category, _filters.IsEmpty ? "清除筛选" : $"筛选：{_filters.Describe()}");
    }

    /// <summary>
    /// 飞牛筛选按钮：面板是页面里的一条（官网页端也是展开在工具栏下面），不是 Emby 那种盖住整页的浮层。
    /// 第一次打开才去问标签；标签失败不关面板，让人能看到失败原因并再点一次。
    /// </summary>
    internal async Task ToggleFnNasFilterAsync()
    {
        if (!IsFnNas || _request?.PersonId is not null) return;
        if (FnNasFilterOpen)
        {
            FnNasFilterOpen = false;
            return;
        }

        FnNasFilterOpen = true;
        OnPropertyChanged(nameof(FnNasFilterVisibility));
        if (FnNasFilterRows.Count > 0 || FnNasFilterLoading) return;
        await LoadFnNasFilterRowsAsync().ConfigureAwait(true);
    }

    internal void CloseFnNasFilter()
    {
        if (FnNasFilterOpen) FnNasFilterOpen = false;
    }

    private async Task LoadFnNasFilterRowsAsync()
    {
        if (!_active || Aggregated || _scope is not { IsAvailable: true } scope || _request is not { } request) return;
        _fnNasFilterLifetime ??= new CancellationTokenSource();
        if (_fnNasFilterLifetime.IsCancellationRequested) _fnNasFilterLifetime = new CancellationTokenSource();
        var token = _fnNasFilterLifetime.Token;
        FnNasFilterLoading = true;
        try
        {
            // 官网页端：库根问 ancestor_guid，文件夹页问 parent_guid；「其他」库附带
            // type=Directory,Video，其余页面不附带类型。
            var folder = IsFolderDrillDown;
            var defaultType = FnNasLibraryQuery.DefaultType(CollectionType, folder);
            var tagListType = FnNasLibraryQuery.TagListType(defaultType);
            var options = await scope.ExecuteAsync((client, ct) => client.GetFnNasFilterOptionsAsync(
                folder ? null : request.ParentId, folder ? request.ParentId : null,
                tagListType, request.IsFavorites, Momoka.FnNas.FnNasMediaAdapter.ContentLanguage, ct), token).ConfigureAwait(true);
            if (!FnNasFilterLoadCurrent(token, scope, request)) return;
            BuildFnNasFilterRows(options, defaultType);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!FnNasFilterLoadCurrent(token, scope, request)) return;
            Log.Warn(Category, "读取飞牛媒体库筛选项失败", error);
            Report(UiText.Translate("读取媒体库筛选项失败，请稍后重试"), error);
        }
        finally
        {
            // 旧来源的 finally 不能把另一个来源仍在读取的面板标为结束。
            if (_fnNasFilterLifetime?.Token == token) FnNasFilterLoading = false;
        }
    }

    private bool FnNasFilterLoadCurrent(CancellationToken token, EmbySessionScope scope, LibraryRequest request) =>
        _active && !token.IsCancellationRequested && _fnNasFilterLifetime?.Token == token
        && ReferenceEquals(_scope, scope) && ReferenceEquals(_request, request) && scope.IsAvailable;

    private void BuildFnNasFilterRows(FnNasFilterOptions options, string? defaultType)
    {
        FnNasFilterRows.Clear();

        // 行集合来自官网页端的筛选组件：库根按默认类型裁剪，文件夹页只剩四行。
        // 官方连没有可选项的行也照画（只有「全部」），这里不按空表跳过。
        foreach (var key in FnNasFilterCatalog.Rows(defaultType, IsFolderDrillDown))
            AddFnNasRow(key, FnNasFilterCatalog.RowLabel(key), FnNasOptions(key, options));

        ShowFilterState();
    }

    private static IEnumerable<FnNasTagOption> FnNasOptions(string key, FnNasFilterOptions options) => key switch
    {
        "type" => [new("Movie", "电影"), new("TV", "电视节目")],
        "genres" => options.Genres,
        "resolutions" => options.Resolutions,
        "color_range" => options.ColorRanges,
        "audio_type" => options.AudioTypes,
        "locate" => options.Locations,
        "decades" => options.Decades,
        "recognition_status" => options.RecognitionStatuses,
        "watched" => [new("1", "已观看"), new("0", "未观看")],
        _ => []
    };

    private void AddFnNasRow(string key, string label, IEnumerable<FnNasTagOption> options)
    {
        var row = new FnNasFilterRow(key, label, ApplyFnNasFilters);
        row.Add("", FnNasFilterLabels.All);
        foreach (var option in options) row.Add(option.Value, option.Label);
        row.Restore(FnNasValue(key));
        FnNasFilterRows.Add(row);
    }

    private string FnNasValue(string key) => key switch
    {
        "type" => _fnNasFilters.Type,
        "genres" => _fnNasFilters.Genres.FirstOrDefault() ?? "",
        "resolutions" => _fnNasFilters.Resolutions.FirstOrDefault() ?? "",
        "color_range" => _fnNasFilters.ColorRanges.FirstOrDefault() ?? "",
        "audio_type" => _fnNasFilters.AudioTypes.FirstOrDefault() ?? "",
        "locate" => _fnNasFilters.Locations.FirstOrDefault() ?? "",
        "decades" => _fnNasFilters.Decades.FirstOrDefault() ?? "",
        "recognition_status" => _fnNasFilters.RecognitionStatuses.FirstOrDefault() ?? "",
        "watched" => _fnNasFilters.Watched,
        _ => ""
    };

    private void ApplyFnNasFilters()
    {
        _fnNasFilters.Clear();
        foreach (var row in FnNasFilterRows)
        {
            var value = row.SelectedValue;
            if (value.Length == 0) continue;
            switch (row.Key)
            {
                case "type": _fnNasFilters.Type = value; break;
                case "genres": _fnNasFilters.Genres.Add(value); break;
                case "resolutions": _fnNasFilters.Resolutions.Add(value); break;
                case "color_range": _fnNasFilters.ColorRanges.Add(value); break;
                case "audio_type": _fnNasFilters.AudioTypes.Add(value); break;
                case "locate": _fnNasFilters.Locations.Add(value); break;
                case "decades": _fnNasFilters.Decades.Add(value); break;
                case "recognition_status": _fnNasFilters.RecognitionStatuses.Add(value); break;
                case "watched": _fnNasFilters.Watched = value; break;
            }
        }

        ShowFilterState();
        ResultsReset?.Invoke();
        Requery();
        Log.Debug(Category, _fnNasFilters.IsBlank
            ? "清除飞牛筛选"
            : "飞牛筛选：" + string.Join("、", FnNasFilterRows
                .Where(row => row.SelectedValue.Length > 0)
                .Select(row => $"{row.Label}：{row.SelectedLabel}")));
    }

    private void ResetFnNasFilters()
    {
        _fnNasFilterLifetime?.Cancel();
        _fnNasFilterLifetime?.Dispose();
        _fnNasFilterLifetime = null;
        FnNasFilterLoading = false;
        _fnNasFilters.Clear();
        FnNasFilterRows.Clear();
        FnNasFilterOpen = false;
        ShowFilterState();
    }

    /// <summary>
    /// 飞牛工具栏的布局。目录只切海报墙/列表，Other 库另外提供列表；电影/电视仍只选横竖海报。
    /// 保留最后的海报形状和首选列表，不把页面暂时不适用时的回退写进偏好。
    /// </summary>
    internal void ChooseFnNasView(LibraryView view)
    {
        if (!CanChooseFnNasLayout || !FnNasViews().Contains(view)) return;
        ApplyDisplay(FnNasLibraryDisplay.Choose(_display, view, CollectionType, IsFolderDrillDown));
    }

    internal IReadOnlyList<LibraryView> FnNasViews() => CanChooseFnNasLayout
        ? FnNasLibraryDisplay.Views(CollectionType, IsFolderDrillDown) : [];

    internal string FnNasViewLabel(LibraryView view) => view switch
    {
        LibraryView.List => UiText.Translate("列表"),
        LibraryView.Thumb => UiText.Translate("横幅海报"),
        _ => IsFolderDrillDown ? UiText.Translate("海报墙") : UiText.Translate("竖幅海报")
    };

    internal void SetFnNasLayout(bool wide) => ChooseFnNasView(wide ? LibraryView.Thumb : LibraryView.Poster);

    /// <summary>The layout choices Jellyfin Web offers on this tab, in the web client's menu order.</summary>
    internal IReadOnlyList<LibraryView> JellyfinViews() =>
        IsJellyfin ? JellyfinLibrary.Views(CollectionType, Section) : [];

    /// <summary>The label the list page's 图片类型 menu puts on a view; the movie tabs keep their own names.</summary>
    internal string JellyfinViewLabel(LibraryView view) => IsJellyfinListPage
        ? JellyfinLibrary.ViewLabel(view) : LibraryDisplayCatalog.LabelOf(view);

    /// <summary>list.js's 显示标题 checkbox. It drives the card's title and year together, as the web
    /// client's <c>showTitle</c> does for a poster card.</summary>
    internal bool JellyfinListShowsTitles => _display.Fields.Contains(LibraryField.Title);

    internal void SetJellyfinListShowTitles(bool show)
    {
        if (!IsJellyfinListPage) return;
        var display = _display.Clone();
        var fields = display.Fields.Where(field => field is not (LibraryField.Title or LibraryField.ProductionYear)).ToList();
        if (show)
        {
            fields.Add(LibraryField.Title);
            fields.Add(LibraryField.ProductionYear);
        }
        display.Fields = fields;
        ApplyDisplay(display);
    }

    /// <summary>Jellyfin's 布局 menu picked a shape. Same display pipeline as every other view change.</summary>
    internal void ChooseJellyfinView(LibraryView view)
    {
        if (!IsJellyfin || !JellyfinViews().Contains(view) || View == view) return;
        var display = _display.Clone();
        display.View = view;
        ApplyDisplay(display);
    }
}
