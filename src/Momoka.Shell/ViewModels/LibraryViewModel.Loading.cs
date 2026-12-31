using System.Collections.ObjectModel;
using System.Text.Json;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

// 载入与刷新：推荐页、快照恢复、搜索提交与页面重读。

public sealed partial class LibraryViewModel : PageViewModel
{
    internal async Task LeaveBrowseGroupAsync()
    {
        if (!IsSectionLibrary || _request!.BrowseGroup is null) return;
        _request.BrowseGroup = null;
        _request.BrowseGroupId = null;
        RefreshBrowseChrome();
        await ReloadAsync().ConfigureAwait(true);
    }

    private void RefreshBrowseChrome()
    {
        if (UsesNativeLayout || _gridTarget != MinimumCardWidth) RaiseDisplay();
        // 换页会换字段表（文件夹 / 集 / 索引页 / 其余），生效的字段跟着这一页重算。
        _fields = LibraryDisplayCatalog.Applied(_display.Fields, Section, View, IndexKind, CollectionType);
        RefreshEmptyNotice();

        AnnounceLayout(nameof(SectionVisibility), nameof(BrowseGroupVisibility), nameof(BrowseGroupLabel),
            nameof(DirectPlayVisibility), nameof(PlayRandomVisibility), nameof(SortFilterVisibility), nameof(FilterVisibility),
            nameof(ToolbarVisibility), nameof(SettingsVisibility), nameof(Fields),
            nameof(AlphaVisibility), nameof(FilterChipsVisibility), nameof(TotalLabel),
            nameof(LayoutVisibility), nameof(JellyfinLayoutVisibility), nameof(JellyfinMoreVisibility),
            nameof(SortIconVisibility), nameof(FilterIconVisibility), nameof(ItemCountVisibility),
            nameof(FilterTextVisibility), nameof(ToolbarSortLabel),
            nameof(SortArrowVisibility), nameof(SortChevronVisibility), nameof(FnNasSortDirectionVisibility),
            nameof(FnNasFilterVisibility), nameof(FnNasFilterTextVisibility), nameof(FnNasFilterClearVisibility),
            nameof(FnNasLayoutWide), nameof(FilterButtonWidth), nameof(JellyfinListShowsTitles),
            nameof(FavoriteAccountFilterVisibility), nameof(FavoriteAccountLabel),
            nameof(RecommendedVisibility), nameof(GridVisibility), nameof(UpcomingVisibility), nameof(FavoritesVisibility),
            nameof(SearchGroupsVisibility), nameof(ExtendedSearchCategoriesVisibility));
        RefreshUpcomingState();
        // 查询身份（分区、分组、账号）与排序／筛选／显示条件都在这里落定，缓存键跟着一起更新。
        RefreshSnapshotKey();
    }

    /// <summary>
    /// 空页中间那句话。电影库的「预告片」在网页端有一句专门的提示：这一页空着多半不是库里没有内容，
    /// 而是服务器没装 Trailer 插件；照截图把插件目录写在句子里，别的页仍是「这里没有内容」。
    /// </summary>
    private void RefreshEmptyNotice()
    {
        if (_request is not { } request)
        {
            EmptyNotice = UiText.Translate("这里没有内容");
            return;
        }

        EmptyNotice = request.IsSearch ? UiText.Translate("输入关键字开始搜索")
            : request.Row == HomeLayout.HomeRowTarget.Resume ? UiText.Translate("这里还没有看到一半的内容")
            : IsJellyfinNextUpPage ? UiText.Translate("这里还没有下一集")
            : request.Row is not null ? UiText.Translate("这里还没有看过的内容")
            : UsesListLayout && request.Section is LibrarySection.Trailers or LibrarySection.Collections or LibrarySection.Recommended
                ? JellyfinLibrary.EmptyNotice(request.CollectionType, request.Section)
            : request.CollectionType == "movies" && request.Section == LibrarySection.Trailers
                ? UiText.Translate("未找到预告片。要添加预告片，请在 Emby 插件目录中安装 Trailers 插件。")
            : UiText.Translate("这里没有内容");
    }

    internal int LoadedCount => WindowEnd;

    /// <summary>服务器报告的总数；负数表示还没问到。字母条判据读的是它，不是已加载的那一页。</summary>
    internal int TotalCount => _total;

    /// <summary>The first row this grid loaded, for <c>--play</c>. Null before the first page arrives.</summary>
    internal EmbyItem? FirstItem => Cards.Count > 0 ? Cards[0].Item : null;

    /// <summary>
    /// Whether the server has rows this grid has not asked for yet. True before the first page, because
    /// 「nothing has been asked」 and 「everything has arrived」 must not look the same to the pager.
    /// </summary>
    internal bool HasMore => !IsRecommendedPage && !IsFavoritesPage && !(_request?.IsSearch == true && string.IsNullOrWhiteSpace(_request.SearchTerm))
        && (UsesQueryCursor ? _cursor?.HasMore ?? true : _total < 0
            || (IsUpcomingPage ? _upcomingReadCount : _removed.Count > 0 ? _rawReadEnd : WindowEnd) < _total);

    // ---------------------------------------------------------------- 推荐页（若干排货架）

    /// <summary>
    /// 网页端库页「推荐」那一格：横着走的几排货架，不是一面卡片墙。
    /// <para>
    /// 2026-10-17 用户令「复刻网页端的推荐页面，三个分区 继续观看、最新集、最近发布的剧集」，附网页端截图。
    /// 这一页的「说什么、怎么问」在 <see cref="LibraryRecommended"/> 里；这里只管把几份数据装进几排，以及这一页
    /// 该显示什么。
    /// </para>
    /// <para>
    /// **电影库照网页端**（2026-11-01，F3）：Emby 是「继续观看 + 最新影片」两排固定货架，后面接服务器按推荐
    /// 理由给的那几组（<c>Movies/Recommendations</c>，标题由 <see cref="LibraryRecommended.RecommendationRows"/>
    /// 合成）。Jellyfin 电影是「继续观看 + 最新电影 + 为你推荐」三排。别的分类不是推荐页 —— 那些情况
    /// <see cref="IsRecommendedPage"/> 为假，页面照旧是网格，一行标记都不用改。
    /// </para>
    /// </summary>
    public ObservableCollection<CardShelf> RecommendedShelves { get; } = [];

    /// <summary>这一页是货架页而不是网格页。</summary>
    internal bool IsRecommendedPage => IsSectionLibrary && Section == LibrarySection.Recommended
        && Caps.RecommendedRows(_request!.CollectionType).Count > 0;

    /// <summary>
    /// 这一页的排数不固定：电影库还要等服务器那几组推荐回来才知道一共几排。
    /// <para>
    /// 判据必须同时限定分区、服务器与分类。只限定前两条不够 —— Emby 的电视剧推荐页也在同一个分区，
    /// <see cref="LibraryRecommended.Rows"/> 对它同样非空，那一条路必须留在原来的固定三排上；电影这一条
    /// 才会多问一趟 <c>Movies/Recommendations</c>（对电视剧库问它是错的问题）。
    /// </para>
    /// </summary>
    private bool IsEmbyMovieRecommended => IsSectionLibrary && Section == LibrarySection.Recommended
        && Caps.UsesMovieRecommendationShelf && _request?.CollectionType == "movies";

    /// <summary>货架在不在（网格由 <see cref="GridVisibility"/> 收起来，两者互斥）。</summary>
    public Visibility RecommendedVisibility => Show(IsRecommendedPage);

    /// <summary>网格在不在。推荐页把整块网格（含它的滚动器与表格列头）收起，屏上只剩那三排；
    /// 搜索有词时也一样，卡片改由按类型分组的视图来摆。</summary>
    public Visibility GridVisibility => Show(!IsRecommendedPage && !IsUpcomingPage && !IsFavoritesPage && !IsGroupedSearch);

    /// <summary>
    /// 这一面墙此刻在不在：推荐页、预告页、收藏页各自有自己的一块。只有它在的时候才按窗口宽度重造卡片
    /// （<see cref="ResizeGrid"/>）—— 那几块的卡片各有各的量法，拿这一面墙的宽度去改它们就是改错人。
    /// <para>
    /// **索引页也算这一面墙**（2026-10-18 起）：类型与播出平台的卡片走的就是这个网格，格宽同样随窗口变。
    /// 从前这里把它排除在外，因为那时索引页是一块写死 170×72 的文字格、跟宽度没关系。
    /// </para>
    /// </summary>
    private bool IsCardWall => !IsRecommendedPage && !IsUpcomingPage && !IsFavoritesPage;

    internal bool IsUpcomingPage => IsSectionLibrary && Section == LibrarySection.Upcoming;
    public ObservableCollection<UpcomingDay> UpcomingDays { get; } = [];
    public Visibility UpcomingVisibility => Show(IsUpcomingPage);
    public bool UpcomingLoading => IsUpcomingPage && Busy && !_firstPage;
    public Visibility UpcomingLoadingVisibility => Show(UpcomingLoading);
    public Visibility UpcomingErrorVisibility => Show(IsUpcomingPage && !Busy && _pageFailed && !_firstPage);
    private int _upcomingCardWidth = LibraryUpcoming.CardWidth;
    private int _upcomingReadCount;

    private void RefreshUpcomingState() => AnnounceLayout(nameof(UpcomingLoading), nameof(UpcomingLoadingVisibility), nameof(UpcomingErrorVisibility));

    private (int Columns, int Cell) FitGrid(double width) =>
        LibraryCardMetrics.FitWall(width, _gridTarget, LibraryCardMetrics.ColumnSpacing,
            previousColumns: _gridWidth > 0 ? _gridFit.Columns : 0);

    internal bool GridColumnsWillChange(double width) => View is not (LibraryView.List or LibraryView.Table) && FitGrid(width).Columns != _gridFit.Columns;

    /// <summary>原地更新卡片与网格尺寸；只有几何变化时才安排停拖后的图片刷新。</summary>
    internal bool ResizeGrid(double width)
    {
        if (!(width > 0) || !double.IsFinite(width)) return false;
        if (width == _gridWidth) return false;

        var before = _gridFit;
        var next = FitGrid(width);
        _gridWidth = width;
        if (next == before) return false;

        _gridFit = next;
        if (IsCardWall)
            foreach (var card in Cards) card.Resize(next.Cell, refreshImage: false);
        CardWidth = next.Cell;
        OnPropertyChanged(nameof(CardMinWidth));
        if (before.Columns != next.Columns) OnPropertyChanged(nameof(GridColumns));
        UpdateSearchGroupMetrics();
        return true;
    }

    /// <summary>
    /// 停拖后只刷新当前仍有容器持有的图片；旧图保留到新图成功。几何已由 ResizeGrid 同步更新。
    /// </summary>
    internal void RebuildGrid()
    {
        if (_images is null || Cards.Count == 0 || !IsCardWall) return;

        foreach (var card in Cards)
        {
            card.Resize(CardBuildWidth, refreshImage: false);
            card.RefreshPosterSize();
        }
    }

    internal void ResizeUpcoming(double width)
    {
        if (width <= 0 || !double.IsFinite(width)) return;
        var cardWidth = LibraryUpcoming.WidthFor(width);
        if (_upcomingCardWidth == cardWidth) return;
        _upcomingCardWidth = cardWidth;
        if (!IsUpcomingPage || _images is null) return;
        var items = Cards.Select(card => card.Item).ToArray();
        foreach (var card in Cards) card.AbandonPoster();
        Cards.Clear();
        foreach (var item in items) Cards.Add(NewCard(item));
        UpdateUpcomingDays();
    }

    private void UpdateUpcomingDays()
    {
        if (!IsUpcomingPage)
        {
            UpcomingDays.Clear();
            return;
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        var cards = Cards.ToDictionary(card => card.Item.IdentityKey, StringComparer.Ordinal);
        var groups = LibraryUpcoming.Group(Cards.Select(card => card.Item));
        var existingDays = UpcomingDays.ToDictionary(day => (day.Date, day.Title, day.CardWidth));
        var desired = groups.Select(group =>
        {
            var title = LibraryUpcoming.DateTitle(group.Date, today);
            var day = existingDays.GetValueOrDefault((group.Date, title, _upcomingCardWidth))
                ?? new UpcomingDay(group.Date, title, _upcomingCardWidth);
            day.UpdateCards(group.Items.Select(item => cards[item.IdentityKey]).ToArray());
            return day;
        }).ToArray();
        UpcomingListDiff.Apply(UpcomingDays, desired);
    }

    /// <summary>
    /// 照这一页该有的排数把货架造出来。已经是对的就不重建 —— 每次刷新都 <c>Clear</c> 再 <c>Add</c>，屏上那几排
    /// 会被拆掉重装一遍，滚到一半的位置也会回开头。换库、换分类时排数或标题变了才重造。
    /// </summary>
    /// <param name="rows">
    /// 这一页此刻的排表。电影库要等服务器那几组推荐回来才齐全，所以它由调用方给，不在这里现问
    /// <see cref="LibraryRecommended.Rows"/>。
    /// </param>
    private void EnsureRecommendedShelves(IReadOnlyList<RecommendedRow> rows)
    {
        if (_images is not { } images || _request is null) return;

        if (RecommendedShelves.Count == rows.Count
            && RecommendedShelves.Select(shelf => shelf.Title).SequenceEqual(rows.Select(row => row.Title), StringComparer.Ordinal))
            return;

        RecommendedShelves.Clear();
        foreach (var row in rows)
            RecommendedShelves.Add(new CardShelf(
                row.Title, images, row.Wide ? Momoka.Infrastructure.CardSize.HomeWideWidth : Momoka.Infrastructure.CardSize.PosterWidth, row.Wide)
            {
                HomeKey = row.Shelf == RecommendedShelf.ContinueWatching ? HomeLayout.Resume : ""
            });
    }

    /// <summary>
    /// 推荐页那一趟：每一排各问一次，谁也不等谁。和主页那几排同一个理由 —— 一排一趟往返地串起来，这一页就是
    /// 一排一秒；排与排之间没有任何依赖。
    /// </summary>
    /// <remarks>
    /// 不分页：每一排只要 <see cref="LibraryRecommended.Size"/> 条，翻页由货架自己那一对箭头管（它是在已有
    /// 的那些卡里翻，不再问服务器）。
    /// <para>
    /// 电影库多一趟 <c>Movies/Recommendations</c>，而且**排数由它的回答决定**：服务器给几组推荐，这一页就
    /// 多几排。所以它先等这一趟回来，再连同两排固定货架一起把货架造出来。
    /// </para>
    /// </remarks>
    private async Task LoadRecommendedAsync(bool reset)
    {
        if (!reset) return;
        if (!_active || !SourcesAvailable || _request is not { } request || _images is null) return;

        _favoriteLoads.Cancel();
        foreach (var row in FavoriteRows) row.Loading = false;
        _queryToken = _queries.Begin();
        _jumps.Cancel();
        _firstPage = false;
        SetPageFailed(false);
        _total = NotLoaded;
        ShowEmptyNotice = false;
        var queryToken = _queryToken;
        var token = BeginLoad();
        try
        {
            if (IsEmbyMovieRecommended)
            {
                var rows = Caps.RecommendedRows(request.CollectionType);
                var fixedItems = await Task.WhenAll(rows.Select(row => ReadRecommendedAsync(row, request, token))).ConfigureAwait(true);
                var categories = await ReadEmbyMovieRecommendationCategoriesAsync(request, token).ConfigureAwait(true);
                if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;

                var dynamicRows = LibraryRecommended.RecommendationRows(categories);
                var allRows = rows.Concat(dynamicRows.Select(row => row.Row)).ToArray();
                var allItems = fixedItems.Select(items => (IReadOnlyList<EmbyItem>)items)
                    .Concat(dynamicRows.Select(row => row.Items))
                    .ToArray();
                EnsureRecommendedShelves(allRows);
                for (var index = 0; index < allRows.Length && index < RecommendedShelves.Count; index++)
                    RecommendedShelves[index].Fill(allItems[index], LibraryRecommended.Subtitle);
            }
            else
            {
                EnsureRecommendedShelves(Caps.RecommendedRows(request.CollectionType));
                var rows = Caps.RecommendedRows(request.CollectionType);
                var items = await Task.WhenAll(rows.Select(row => ReadRecommendedAsync(row, request, token))).ConfigureAwait(true);
                if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;

                for (var index = 0; index < rows.Count && index < RecommendedShelves.Count; index++)
                    RecommendedShelves[index].Fill(items[index], LibraryRecommended.Subtitle);
            }

            _total = RecommendedShelves.Sum(shelf => shelf.Cards.Count);
            _firstPage = true;
            ShowEmptyNotice = RecommendedShelves.All(shelf => shelf.Cards.Count == 0);
            RowsArrived();
            EndLoad(token);
            PageArrived?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            SetPageFailed(true);
            Log.Warn(Category, $"读取「{Heading}」的推荐失败", error);
            Report($"读取「{Heading}」失败，请刷新重试", error);
        }
        finally { EndLoad(token); }
    }

    /// <summary>
    /// 服务器按推荐理由分好的那几组（网页端电影推荐页的后半段）。多来源时把各账号的组并在一起，
    /// 同名标题由 <see cref="LibraryRecommended.RecommendationRows"/> 合并。
    /// </summary>
    private async Task<List<MovieRecommendation>> ReadEmbyMovieRecommendationCategoriesAsync(
        LibraryRequest request, CancellationToken token)
    {
        if (request.ParentId is not { Length: > 0 } parent) return [];
        var sources = _sources.Where(source => source.IsAvailable).ToArray();
        var results = await Task.WhenAll(sources.Select(scope => scope.ExecuteAsync(
            (client, ct) => client.GetMovieRecommendationsAsync(parent, LibraryRecommended.EmbyMovieRecommendationSize, ct), token)))
            .ConfigureAwait(true);
        return [.. results.SelectMany(result => result)];
    }

    /// <summary>
    /// 一排的数据。多来源时轮流取各来源的一项（同主页那一排）：默认账号的库填满整排、别的账号一条都露不出来，
    /// 是「多服务器」支持里最容易犯的那个错。
    /// </summary>
    private async Task<List<EmbyItem>> ReadRecommendedAsync(RecommendedRow row, LibraryRequest request, CancellationToken token)
    {
        var sources = _sources.Where(source => source.IsAvailable).ToArray();
        if (sources.Length == 0) return [];

        var results = await Task.WhenAll(sources.Select(source => ReadRecommendedSourceAsync(source, row, request, token)))
            .ConfigureAwait(true);

        var items = new List<EmbyItem>();
        for (var index = 0; results.Any(result => result.Count > index); index++)
            foreach (var result in results)
                if (index < result.Count) items.Add(result[index]);
        return items;
    }

    private async Task<List<EmbyItem>> ReadRecommendedSourceAsync(
        EmbySessionScope scope, RecommendedRow row, LibraryRequest request, CancellationToken token)
    {
        try
        {
            if (!scope.IsAvailable) return [];

            // 继续观看整份交给服务器那条 Resume 接口（「有没有播放进度、有没有被移出」的口径都在它手里，
            // 通用查询拼不出来），这一趟只是把它收到本库 —— 见 EmbyClient.QueryResumeAsync 的 parentId。
            if (row.Shelf == RecommendedShelf.ContinueWatching)
            {
                var resume = await scope
                    .ExecuteAsync((client, ct) => client.QueryResumeAsync(0, LibraryRecommended.Size, ct, request.ParentId), token)
                    .ConfigureAwait(true);
                var items = resume.Items.Where(item => !EmbyItemType.IsMusic(item.Type));
                // 这一排只装本页那个分类的条目，与网页端各页的 QueryOptions 一致：电影推荐页的 Resume 是
                // IncludeItemTypes=Movie，电视剧页是单集 —— 否则电影库的「继续观看」会混进别的类型。
                // Jellyfin 把 Video 也算电影，这一条是它原来就有的收法，照旧。
                items = request.CollectionType switch
                {
                    "movies" when ProfileOf(scope).UsesListLayout => items.Where(item => item.Type is EmbyItemType.Movie or EmbyItemType.Video),
                    "movies" => items.Where(item => item.Type == EmbyItemType.Movie),
                    "tvshows" => items.Where(item => item.Type == EmbyItemType.Episode),
                    _ => items
                };
                return [.. items];
            }

            // Jellyfin's movie suggestions are categories from /Movies/Recommendations, each with its own
            // reason. The shelf flattens them into one row titled 为你推荐; the duplicate film can appear
            // under several reasons, so it is kept once.
            if (row.Shelf == RecommendedShelf.MovieRecommendations)
            {
                if (!ProfileOf(scope).UsesListLayout || request.ParentId is not { Length: > 0 } parent) return [];
                var recommendations = await scope.ExecuteAsync((client, ct) =>
                    client.GetMovieRecommendationsAsync(parent, LibraryRecommended.Size, ct), token).ConfigureAwait(true);
                return [.. recommendations
                    .SelectMany(recommendation => recommendation.Items)
                    .Where(item => !EmbyItemType.IsMusic(item.Type))
                    .DistinctBy(item => item.IdentityKey)];
            }

            // Jellyfin's third series row is NextUp, scoped to the library, not a PremiereDate-sorted list.
            if (row.Shelf == RecommendedShelf.NextUp)
            {
                var items = await scope.ExecuteAsync((client, ct) =>
                    client.GetNextUpAsync(LibraryRecommended.Size, ct, parentId: request.ParentId), token).ConfigureAwait(true);
                return [.. items.Where(item => !EmbyItemType.IsMusic(item.Type))];
            }

            // 最新影片 / 最新集走 /Items/Latest 并带上库的作用域 —— Emby 与 Jellyfin 都是这条路（网页端
            // 电影推荐页的 latestmedia 那一段就是 IncludeItemTypes=Movie + ParentId + Recursive）。这条接口
            // 不过滤已看条目，与 Emby 主页轮播用过的同一趟调用不同，所以两个开关都显式关掉。
            if (row.Shelf == RecommendedShelf.LatestMovies)
            {
                var items = await scope.ExecuteAsync((client, ct) => client.GetLatestAsync(
                    request.ParentId, LibraryRecommended.Size, ct, EmbyItemType.Movie,
                    unplayedOnly: false, groupItems: false), token).ConfigureAwait(true);
                return [.. items.Where(item => !EmbyItemType.IsMusic(item.Type))];
            }

            if (row.Shelf == RecommendedShelf.LatestEpisodes && ProfileOf(scope).UsesListLayout)
            {
                var items = await scope.ExecuteAsync((client, ct) => client.GetLatestAsync(
                    request.ParentId, LibraryRecommended.Size, ct, EmbyItemType.Episode,
                    unplayedOnly: false, groupItems: false), token).ConfigureAwait(true);
                return [.. items.Where(item => !EmbyItemType.IsMusic(item.Type))];
            }

            var query = LibraryRecommended.Query(request.ParentId ?? "", row.Shelf);
            var result = await scope
                .ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token)
                .ConfigureAwait(true);
            return [.. result.Items];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"读取{scope.DisplayName}的「{row.Title}」失败", error);
            if (IsCurrent(token) && !NoticeOpen) Report($"读取「{row.Title}」失败", error);
            return [];
        }
    }

    /// <summary>
    /// 这一页是不是主页「继续观看」那一排点进来的。见 <see cref="ReadAsync"/>：这一页的条目整份由服务器那条
    /// Resume 接口给，通用查询一条都不发。
    /// </summary>
    private bool IsResumePage => _request?.Row == HomeLayout.HomeRowTarget.Resume;

    /// <summary>
    /// 这一页是不是 Jellyfin 的「接下来看」页。网页端 <c>list.html?type=nextup</c> 问的就是
    /// <c>Shows/NextUp</c> 本身，逐集列出每部剧的下一集；这里照办，不再是通用查询里「一集都没看过的剧集」。
    /// <para>
    /// 只限单来源：聚合模式开着时主页那一排整个不显示（见 <see cref="HomeLayout.ForSources"/>），多来源这一页
    /// 没有入口；万一被打开，仍走原来的通用查询，不把几家服务器的 NextUp 拼成一份没有服务器名可认的清单。
    /// </para>
    /// </summary>
    private bool IsJellyfinNextUpPage => !Aggregated && UsesListLayout && _request?.Row == HomeLayout.HomeRowTarget.NextUp;

    /// <summary>
    /// 「排序」与「筛选」这两颗键在这一页在不在。
    /// <para>
    /// 继续观看那一页的次序和口径都由服务器那条 Resume 接口定（已看的不列、被移出的不列），两颗键按下去
    /// 什么都不会变 —— <see cref="SortKey"/> 改了不发、<see cref="_filters"/> 也进不了那次请求。与其摆着两颗
    /// 骗人的键（项目规矩：界面不许骗人），不如收起来；Emby 自己的继续观看也不给这两颗。视图切换留着：
    /// 那是这张网格怎么画，与服务器无关。
    /// </para>
    /// <para>
    /// Jellyfin 的「接下来看」页同理：网页端 <c>list.js</c> 在 nextup 页把排序键关掉、筛选目录里也没有任何一行
    /// （<c>getVisibleFilters</c> 对 nextup 返回空数组），这边的接口只认 StartIndex/Limit 与服务器自己的次序。
    /// </para>
    /// </summary>
    public Visibility SortFilterVisibility => Show(HasToolbar && !IsResumePage && !IsJellyfinNextUpPage && !IsServerPlaylistPage && !Aggregated
        && !IsBrowseIndex
        && (!IsPlexSection || PlexHasSorts)
        // 飞牛搜索走 /search/list，排序参数不会随搜索发出；摆一颗按了不动的排序键比不摆更糟。
        && !(UsesNativeLayout && _request?.IsSearch == true));

    /// <summary>
    /// Jellyfin's filter button: its own row catalogue, and its own pages that do not have one. A null
    /// collection type only means the list page; a season or episode grid also has no collection type
    /// and must not borrow the list page's filter menu through <see cref="JellyfinLibrary.HasFilter"/>.
    /// </summary>
    private bool JellyfinFiltersSupported => UsesListLayout
        && (UsesListLayoutPage
            || _request?.IsSearch == true
            || (FilterCollectionType is not null && JellyfinLibrary.HasFilter(FilterCollectionType, Section)));

    /// <summary>
    /// The collection type used for the filter catalogue. A search page has no library root in its
    /// request, so it borrows the movie row set rather than falling back to Emby's.
    /// </summary>
    private string? FilterCollectionType => CollectionType ?? (_request?.IsSearch == true ? "movies" : null);

    public Visibility FilterVisibility => Show(HasToolbar && !IsResumePage && !IsJellyfinNextUpPage && !IsServerPlaylistPage && !Aggregated
        && !IsBrowseIndex
        && Section != LibrarySection.Folders && Section != LibrarySection.Collections
        && (UsesListLayout ? JellyfinFiltersSupported : SupportsFilterPanel)
        // 飞牛搜索走的是 /search/list，它没有标签参数；在搜索页摆一个不起作用的筛选比不摆更糟。
        && !(UsesNativeLayout && (_request?.IsSearch == true || _request?.PersonId is not null)));

    /// <summary>
    /// Handed the navigation payload and the four capabilities one grid draws from, once per navigation to
    /// the page.
    /// <para>
    /// <paramref name="settings"/> is kept rather than only read here, because this grid writes back to it
    /// too — the sort and the filters are remembered per library root. <paramref name="capabilities"/> is
    /// kept for the same shape of reason: the server version may still have been in flight when the page
    /// opened, so the sort menu asks for it when it is opened rather than now.
    /// </para>
    /// </summary>
    internal void Attach(
        LibraryRequest request,
        IShellActions actions,
        ISettingsService settings,
        EmbySession session,
        EmbyImageStore images,
        IServerCapabilities capabilities,
        Momoka.MoviePilot.MoviePilotService? moviePilot = null)
    {
        Cancel();
        _active = true;
        _recentLoaded = false;
        _embySourceActive = !request.IsSearch || request.SearchSource == 0;
        _scope = request.Source ?? images.CaptureScope();
        _defaultScope = _scope;
        _sources = request.Source is { } source ? [source]
            : request.ParentId is not null || request.PersonId is not null ? _scope is null ? [] : [_scope]
            : session.Sources.ToArray();
        _favoriteAccounts = [];
        if (request.IsFavorites)
        {
            _favoriteAccounts = FavoriteAccounts.Applicable(_sources);
            if (request.FavoriteAccountKey is { } selected
                && _favoriteAccounts.All(source => source.Key != selected))
                request.FavoriteAccountKey = null;
            _sources = FavoriteAccounts.Select(_favoriteAccounts, request.FavoriteAccountKey);
            // 收藏页只问一个账号时，这一页的排序、筛选与服务器风味都换成那个账号的。
            if (_sources.Count == 1) _scope = _sources[0];
        }
        _request = request;
        if (request.IsSearch && !_sources.Any(source => ProfileOf(source).SupportsSearchCategory(request.SearchCategory)))
            request.SearchCategory = LibrarySearchCategory.TopResults;
        _removed = request.Services.GetService(typeof(RemovedMedia)) as RemovedMedia ?? _removed;
        _sourceTokens = BrowseSnapshotKeys.Sources(_sources);
        _restoredFromCache = false;
        _windowStart = 0;
        _windowRejected = false;
        _windowNeedsPrefix = false;
        _actions = actions;
        _settings = settings;
        _images = images;
        _capabilities = capabilities;
        _moviePilot = moviePilot;
        ResetMoviePilotSubscriptionState();
        // 搜索页等真的有词要搜时再读（见 OnSearchTextChanged）；普通媒体库页进来就要拿它标封面。
        if (request.IsSearch != true) EnsureMoviePilotSubscriptions();

        // 「海报宽度」那一行设置 2026-09-05 删掉了，宽度回到 CardSize 固定的默认档。
        CardWidth = Momoka.Infrastructure.CardSize.PosterWidth;

        Heading = request.IsSearch ? LibraryRequest.SearchTitle(request.SearchTerm!) : request.Title;
        SearchText = request.SearchTerm ?? "";
        // 空搜索框切到收藏或媒体库时词没变，setter 不会发通知；这几块的显隐必须按新请求重算一次。
        RaiseSearchVisibility();

        // 「这里没有内容」读起来像仓库空了，而这一页是「你还没看什么」—— 一部都没看完过的时候，那两句话说的
        // 其实是两件事（2026-09-14「继续观看」那一排接通之后才有人走到这一页）。两排的空页文案也分开：继续观看
        // 那一页装的是「看到一半的」（见 BuildQuery 的 Resume 分支），空了说的是「还没开头」；接下来看那一页
        // 在 Jellyfin 上装的是下一集（Shows/NextUp），空了说的是「没有下一集」；Emby 那一页仍是「没看完的剧集」。
        RefreshEmptyNotice();
        AnnounceLayout(nameof(SearchVisibility), nameof(MoviePilotTabsVisibility));

        // 这两颗键在不在，也是这一页的身份说的（见 SortFilterVisibility）—— 换一个请求就得重问一次。
        AnnounceLayout(
            nameof(SortFilterVisibility), nameof(FilterVisibility),
            nameof(FnNasFilterTextVisibility), nameof(FilterButtonWidth),
            nameof(LayoutVisibility), nameof(SortIconVisibility),
            nameof(SortArrowVisibility), nameof(SortChevronVisibility), nameof(FnNasSortDirectionVisibility),
            nameof(FilterIconVisibility), nameof(ItemCountVisibility));

        ResetFnNasFilters();
        ResetPlex();

        if (IsSectionLibrary && !BrowseSections.Any(entry => entry.Section == request.Section))
        {
            request.Section = LibrarySection.Items;
            request.BrowseGroup = null;
            request.BrowseGroupId = null;
        }
        RestoreSort();
        RestoreDisplay();
        RestoreFilters(); // Plex 会在这里按当前显示设置核对锚点。
        if (!CanFilterByAlpha) ClearAlphaPrefix();
        RefreshBrowseChrome();
        EnsureRecentSearches();
    }

    /// <summary>由页面在 <see cref="Attach"/> 前交给本页。</summary>
    internal void UseSnapshots(BrowseSnapshotStore snapshots) => _snapshots = snapshots;

    /// <summary>这一页的卡片是先从快照恢复的；页面据此跳过串行重读、直接落回滚动位置。</summary>
    internal bool RestoredFromCache => _restoredFromCache;

    /// <summary>Only a complete bounded root can retain its live controls and card state off-tree.</summary>
    internal bool NavigationReuseEligible => WindowEligible && !_windowNeedsPrefix && _active && _firstPage && IsReady && !Busy && !_pageFailed
        && Cards.Count <= BrowseSnapshotStore.MaxItemsPerSnapshot && _scope?.IsAvailable == true;

    private string NavigationContentKey() => BrowseSnapshotKeys.Library(_sourceTokens, _request!, SortKey,
        SortDescending, _filters, _fnNasFilters, _display, _plexFilters, AlphaPrefix);

    private string NavigationPreferencesKey()
    {
        var ui = Settings.Ui;
        var key = MemoryKey()!;
        // Capture just this library's saved preferences: importing settings while the page is off-tree
        // must not retain cards whose query or presentation now belongs to different preferences.
        return JsonSerializer.Serialize(new object?[]
        {
            ui.Sort.GetValueOrDefault(key), ui.Filters.GetValueOrDefault(key),
            ui.Display.GetValueOrDefault(key), ui.Views.GetValueOrDefault(key), ui.PlexFilters.GetValueOrDefault(key)
        }, EmbyHttp.Json);
    }

    internal bool TryResumeNavigation(LibraryRequest request, ISettingsService settings)
    {
        if (_active || _retainedNavigationKey is null || !ReferenceEquals(request, _request)
            || !ReferenceEquals(settings, _settings) || !WindowEligible || _windowNeedsPrefix || !_firstPage
            || !IsReady || Busy || _pageFailed || Cards.Count > BrowseSnapshotStore.MaxItemsPerSnapshot || _scope?.IsAvailable != true
            || _scope.PermissionRevision != _retainedPermissionRevision
            || _sourceTokens.Count != 1 || _sourceTokens[0].Key != _scope.Key
            || !ReferenceEquals(_sourceTokens[0].Owner, _scope.UserStateOwner)
            || _retainedNavigationKey != NavigationContentKey() || _retainedPreferences != NavigationPreferencesKey()) return false;

        Resume(reload: false);
        _restoredFromCache = true;
        RowsArrived();
        return true;
    }

    /// <summary>A cached page type can receive a different request; discard the old content before Attach.</summary>
    internal void ClearNavigationContent()
    {
        Cancel();
        _retainedNavigationKey = null;
        _retainedPreferences = null;
        foreach (var card in Cards) card.AbandonPoster();
        Cards.Clear();
        foreach (var shelf in RecommendedShelves) shelf.Clear();
        RecommendedShelves.Clear();
        foreach (var row in FavoriteRows)
        {
            foreach (var card in row.Cards) card.AbandonPoster();
            row.Cards.Clear();
        }
        FavoriteRows.Clear();
        VisibleFavoriteRows.Clear();
        UpcomingDays.Clear();
        _cursor = null;
        _resumeRead.Clear();
        _windowStart = 0;
        _rawReadEnd = 0;
        _firstPage = false;
        _total = NotLoaded;
        _restoredFromCache = false;
        IsReady = false;
        ShowEmptyNotice = false;
        ClearNotice();
    }

    /// <summary>
    /// 搜索、收藏、推荐和即将播出各有自己的结构或即时语义，不进入快照；普通网格（含聚合与继续观看）
    /// 才按查询键复用条目。收藏页按 <see cref="IsFavoritesPage"/> 判定（分区与来源），不能只看
    /// <see cref="LibraryRequest.IsFavorites"/> —— 从详情页钻进来的收藏分区 Tag 是空的。
    /// </summary>
    private bool CacheEligible => _removed.Count == 0 && _snapshots is not null && _request is { IsSearch: false }
        && !_request.IsFavorites && !IsFavoritesPage && !IsRecommendedPage && !IsUpcomingPage;

    private void RefreshSnapshotKey()
    {
        var previous = _snapshotKey;
        _snapshotKey = _request is not null && _settings is not null && CacheEligible ? NavigationContentKey() : null;
        if (_snapshotKey is not null && _request?.AnchorQueryKey is { } anchorKey && anchorKey != _snapshotKey) ClearAnchor();
        if (_snapshotKey != previous) OnPropertyChanged(nameof(CachedLibraryTotal));
    }

    /// <summary>Previous total for this query and login, without restoring the cards before the first frame.</summary>
    internal int? CachedLibraryTotal =>
        _active && SourcesAvailable && CacheEligible && _snapshotKey is not null && _snapshots is not null
        && _snapshots.TryGetLibrary(_snapshotKey, _sourceTokens, out var snapshot)
        && snapshot is { FirstPage: true, Total: >= 0 } ? snapshot.Total : null;

    /// <summary>
    /// Runs the search page's box. Reloads in place rather than navigating: a new page per search would
    /// stack an entry on the back stack for every word typed, and the grid the user is looking at —
    /// its sort, its view shape, its filters — is the same grid either way.
    /// </summary>
    internal async Task SearchAsync(string term, bool remember = true)
    {
        if (!_active || !SourcesAvailable || _request is not { IsSearch: true } request) return;

        var query = term.Trim();
        request.SearchTerm = query;
        request.ScrollOffset = 0;
        request.LoadedCount = 0;
        SearchText = query;
        Heading = LibraryRequest.SearchTitle(query);

        var loading = ReloadAsync();
        var queryToken = QueryToken;
        await loading.ConfigureAwait(true);
        if (!QueryCurrent(queryToken) || !ReferenceEquals(_request, request) || request.SearchTerm != query || _pageFailed) return;
        if (remember && query.Length > 0) RememberSearch();
        // 记住一条搜索会让按需加载失效；提交空查询时再把刚记住/刚打开过的条目摆出来。
        if (query.Length == 0) EnsureRecentSearches();
    }

    public override Task ReloadAsync() => LoadAsync(reset: true);
}
