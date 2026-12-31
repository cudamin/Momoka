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

// 分页与缓存：游标读取、删除/已观看后的局部刷新、页面生命周期。

public sealed partial class LibraryViewModel : PageViewModel
{
    /// <summary>删除原位改变集合并回退所属服务器的消费量，删除前发出的分页响应作废。</summary>
    internal async Task<bool> RemoveAsync(CardItem card, CancellationToken queryToken, bool deleted = true)
    {
        if (!QueryCurrent(queryToken)) return false;
        if (IsRecommendedPage)
        {
            if (!card.IsCurrent || !RecommendedShelves.Any(shelf => shelf.Cards.Contains(card))) return false;
            foreach (var shelf in RecommendedShelves)
                foreach (var existing in shelf.Cards.Where(existing => existing.Item.IdentityKey == card.Item.IdentityKey).ToArray())
                {
                    existing.AbandonPoster();
                    shelf.Cards.Remove(existing);
                }
            foreach (var shelf in RecommendedShelves.Where(shelf => shelf.HomeKey == HomeLayout.Resume && shelf.Cards.Count == 0).ToArray())
                RecommendedShelves.Remove(shelf);
            _total = RecommendedShelves.Sum(shelf => shelf.Cards.Count);
            ShowEmptyNotice = _total == 0;
            RowsArrived();
            return true;
        }
        if (!Cards.Contains(card)) return false;
        if (IsFavoritesPage) return await RemoveFavoriteAsync(card, deleted).ConfigureAwait(true);
        // 容器会连带删除未加载的后代；查询刚切换时屏上也可能仍是旧排序，不能据旧集合推算新分页。
        if (WindowEligible || Aggregated || _request?.IsSearch == true || !_firstPage || deleted && (card.Item.IsFolder || card.Item.Type is EmbyItemType.Series
            or EmbyItemType.Season or EmbyItemType.Folder or EmbyItemType.BoxSet or EmbyItemType.Playlist))
            return await RefreshAfterRemovalAsync(queryToken).ConfigureAwait(true);
        base.Cancel();
        // 保留查询身份，菜单里已发出的其他删除仍属于这一页；只撤销读取和字母跳转。
        _jumps.Cancel();
        card.AbandonPoster();
        Cards.Remove(card);
        if (IsUpcomingPage && _upcomingReadCount > 0) _upcomingReadCount--;
        UpdateUpcomingDays();
        var consumed = !IsResumePage || _resumeRead.Remove(card.Item.IdentityKey);
        if (IsResumePage && consumed && card.Scope is { } source) _cursor?.RemoveConsumed(source.Key);
        if (consumed && _total > 0) _total--;
        _firstPage = true;
        SetPageFailed(false);
        IsReady = true;
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
        return true;
    }

    /// <summary>Accepted batch deletions stay hidden even when the following page refresh fails.</summary>
    internal async Task<bool> RemoveBatchAsync(IReadOnlyList<EmbyItem> deleted, CancellationToken queryToken)
    {
        if (!QueryCurrent(queryToken)) return false;
        _rawReadEnd = Math.Max(_rawReadEnd, WindowEnd);
        foreach (var item in deleted) _removed.Remember(item);
        base.Cancel();
        _jumps.Cancel();
        foreach (var card in Cards.Where(card => _removed.Hides(card.Item)).ToArray())
        {
            card.AbandonPoster();
            Cards.Remove(card);
        }
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
        // Once removals break server-index mapping, retain the prefix through the old viewport.
        // This keeps its anchor available and gives the next page one consistent raw cursor.
        return await RefreshAfterRemovalAsync(queryToken, _rawReadEnd).ConfigureAwait(true);
    }

    /// <summary>
    /// 「继续观看」那一页的一张卡被标成已看之后，把那一格收拾干净 —— 单集换成本剧的下一集，电影、以及没有
    /// 下一集的单集一律撤掉（用户令 2026-10-15）。
    /// <para>
    /// 与主页那一排同一份判据、同一段收尾（<see cref="ResumeSlot"/>）：那两个面子讲的是同一件事，口径必须一样
    /// —— 2026-09-22「一排 1 项、进去 9 项」那次就是两个面子各说各话。
    /// </para>
    /// <para>
    /// 只在继续观看那一页动手：别的页上的卡标记已看只是它自己那个对勾的事，条目还在这一页里。
    /// </para>
    /// </summary>
    internal void MarkedWatched(CardItem card)
    {
        if (IsResumePage) _ = AfterWatchedAsync(card);
    }

    private async Task AfterWatchedAsync(CardItem card)
    {
        var queryToken = _queryToken;
        if (!QueryCurrent(queryToken) || card.Scope is not { IsAvailable: true } scope || !Cards.Contains(card)) return;

        var watched = card.Item;
        var watchedRevision = card.WatchedRevision;

        // 写入已确认后原项已经从服务器 Resume 清单移除。先撤销可能还用旧偏移读取的分页，再回退
        // 它所属来源；不能等下一集补读完才记账，更不能把补入的无续播下一集算作原始记录。
        if (_resumeRead.Remove(watched.IdentityKey))
        {
            base.Cancel();
            _jumps.Cancel();
            IsReady = _firstPage;
            _cursor?.RemoveConsumed(scope.Key);
            if (_total > 0) _total--;
            RowsArrived();
        }

        // 下一集先问回来再动屏（同主页那一排）：先撤后插会让这一格空着闪一下。问不出来（最后一集、断线、
        // 离页）都按「没有下一集」办。
        var next = ResumeRow.WantsNext(watched)
            ? await ResumeSlot.NextEpisodeAsync(scope, watched, Category).ConfigureAwait(true)
            : null;

        // 这一趟往返里页面可能已经走了、换了账号、或者换了一次查询：那就一个字都别动。
        if (!QueryCurrent(queryToken) || !card.IsCurrent || !Cards.Contains(card)
            || card.WatchedRevision != watchedRevision || !card.Watched) return;

        var slot = ResumeSlot.Apply(Cards, card, next, NewCard);
        Log.Info(Category, slot is null
            ? $"「{watched.Name}」标记已看，从继续观看撤下"
            : $"「{watched.Name}」标记已看，那一格换成「{slot.Name}」");

        // 总数说的是服务器 Resume 记录，合成显示槽的撤换不再改这份账。
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
    }

    /// <summary>照这一页当前的显示设置造一张卡（同 <see cref="LoadAsync"/> 那一句）。</summary>
    /// <remarks>
    /// 索引页那一支（2026-10-18 用户令）：卡片上只有**一张图 + 居中的一个名字**，没有第二行字、没有角标。
    /// 那几个决定各自都有原因：
    /// <list type="bullet">
    /// <item><c>subtitle: ""</c> 是必须的 —— 不传的话 <see cref="EmbyItem.CardSubtitle"/> 会把
    /// <c>Type</c> 原样写出来，屏上于是变成「动画 / Genre」「AT-X / Studio」这种中英各一半的行。</item>
    /// <item><c>indicators: false</c>：一个类型没有「看过 / 收藏」可言（服务器那边也一样，见
    /// <see cref="EmbyItemType.TracksUserState"/> 对 Genre / Studio 的判据）。</item>
    /// <item><c>containArtwork</c>：只有台标要留边（铺满会把字切掉），四格封面照旧铺满。</item>
    /// </list>
    /// </remarks>
    private CardItem NewCard(EmbyItem item)
    {
        CardItem card = IsUpcomingPage
            ? new(item, _images!, _upcomingCardWidth, wide: true,
                subtitle: LibraryUpcoming.Subtitle(item), title: LibraryUpcoming.Title(item),
                artwork: LibraryUpcoming.Artwork(item), indicators: false, upcoming: true)
            : IndexKind != LibraryIndexKind.None
            ? new(item, _images!, CardBuildWidth, CardBuildWide,
                subtitle: "", indicators: false, imageTypes: CardImageTypes,
                title: item.Name,
                containArtwork: LibraryIndexCards.ContainArtwork(IndexKind),
                aspect: LibraryIndexCards.Aspect(IndexKind))
            : new(item, _images!, CardBuildWidth,
                // 搜索结果的单集按 16:9 剧照摆（用户令 2026-11-01），其余照这一面墙的宽窄。
                CardBuildWide || (_request?.IsSearch == true && item.Type == EmbyItemType.Episode),
                subtitle: CardLine(item),
                // 飞牛横卡把竖版海报摆在正中、同一张图铺底，所以先要 Primary；别的视图照旧。
                imageTypes: UsesNativeLayout && View == LibraryView.Thumb
                    ? [EmbyImageStore.Primary, EmbyImageStore.Thumb] : CardImageTypes,
                tableFields: View == LibraryView.Table ? Fields : null,
                note: LibraryCardText.Note(item, Fields),
                title: Section is LibrarySection.Episodes or LibrarySection.Folders
                    ? LibraryCardText.Title(item, Fields, Section) : null,
                fnNasWide: UsesNativeLayout && View == LibraryView.Thumb,
                folderFrame: Section == LibrarySection.Folders && View == LibraryView.Poster,
                cardLayout: IsCardFrameView,
                // 搜索结果里的单集用另一档框线（见 PosterCard 的 EpisodeFrameStyle）；别的页面不动。
                episodeFrame: _request?.IsSearch == true)
            { AllowResumeRemoval = IsResumePage };
        card.MoviePilotSubscribed = _moviePilotSubscriptionIndex.Contains(item);
        return card;
    }

    /// <summary>只在当前合集页生成关系上下文；查询取消后旧菜单立即失效。</summary>
    internal void PrepareCollectionMembers()
    {
        foreach (var card in Cards)
            card.CollectionMembership = _active && _scope is { IsAvailable: true } source
                && _request is { ParentType: EmbyItemType.BoxSet, ParentId.Length: > 0, IsSearch: false, Row: null }
                && ProfileOf(source).SupportsCollectionMembers
                && card.Scope is { } owner && ReferenceEquals(owner.UserStateOwner, source.UserStateOwner)
                    ? new CollectionMembership(source, _request.ParentId, card.Item.Id, _queryToken) : null;
    }

    /// <summary>成员关系已确认移除；只更新当前合集的分页计数，不将媒体列为删除。</summary>
    internal void ForgetCollectionMember(CardItem card, CancellationToken query)
    {
        if (!QueryCurrent(query) || card.CollectionMembership?.Matches(card.Item) != true
            || !Cards.Contains(card)) return;
        base.Cancel();
        _jumps.Cancel();
        card.AbandonPoster();
        Cards.Remove(card);
        if (_total > 0) _total--;
        IsReady = _firstPage;
        ShowEmptyNotice = Cards.Count == 0;
        RowsArrived();
    }

    /// <summary>
    /// 卡片底下那一行字。勾了字段就按勾的拼；一项能说的都没有时交回卡片自己的副标题（
    /// 剧集的「S01E02 · 剧名」、文件夹的「文件夹」），总比留一行空白强。
    /// </summary>
    private string? CardLine(EmbyItem item) => Section is LibrarySection.Episodes or LibrarySection.Folders
        ? LibraryCardText.Subtitle(item, Fields, Section)
        : LibraryCardText.Line(item, Fields) is { Length: > 0 } line ? line : null;

    internal Task<bool> RefreshResumeAsync(CardItem card, CancellationToken queryToken, Func<CancellationToken, Task> leaving) =>
        IsResumePage && QueryCurrent(queryToken) && card.IsCurrent && Cards.Contains(card)
            ? RefreshAfterRemovalAsync(queryToken, resume: card, leaving: leaving)
            : Task.FromResult(false);

    private async Task<bool> RefreshAfterRemovalAsync(CancellationToken queryToken, int minimumRows = 0,
        CardItem? resume = null, Func<CancellationToken, Task>? leaving = null)
    {
        if (WindowEligible) return await RefreshWindowAsync(queryToken, background: false).ConfigureAwait(true);
        var wanted = Math.Max(minimumRows, Math.Max(Cards.Count, LibraryBrowse.ChunkSize));
        _firstPage = false;
        _jumps.Cancel();
        var token = resume is null ? BeginLoad() : BeginBackgroundLoad();
        try
        {
            var cursor = UsesQueryCursor ? NewCursor() : null;
            var items = new List<EmbyItem>();
            var total = 0;
            do
            {
                var result = cursor is not null
                    ? await ReadCursorAsync(cursor, token, requireAll: resume is not null).ConfigureAwait(true)
                    : await ReadAsync(items.Count, token).ConfigureAwait(true);
                if (!QueryCurrent(queryToken) || !IsCurrent(token)) return false;
                total = result?.TotalRecordCount ?? 0;
                if (result is null || result.Items.Count == 0) break;
                items.AddRange(result.Items);
            } while (items.Count < Math.Min(wanted, total));

            if (resume is not null)
            {
                if (!resume.IsCurrent || !Cards.Contains(resume)) return false;
                if (leaving is not null && !items.Any(item => item.IdentityKey == resume.Item.IdentityKey))
                {
                    await leaving(token).ConfigureAwait(true);
                    if (!QueryCurrent(queryToken) || !IsCurrent(token) || !resume.IsCurrent || !Cards.Contains(resume)) return false;
                }
            }

            // 原有卡片原位保留，只移除消失的项并补入需要的项，避免容器、焦点和海报整页重建。
            var retained = Cards.DistinctBy(card => card.Item.IdentityKey).ToDictionary(card => card.Item.IdentityKey, StringComparer.Ordinal);
            var visible = items.Where(item => !_removed.Hides(item));
            if (resume is not null) visible = visible.DistinctBy(item => item.IdentityKey);
            var desired = visible.Select(item => retained.TryGetValue(item.IdentityKey, out var existing)
                && (resume is null || ItemFingerprint.Same(existing.Item, item)) ? existing : NewCard(item)).ToArray();
            _cursor = cursor;
            _rawReadEnd = items.Count;
            _windowStart = 0;
            _resumeRead.Clear();
            if (IsResumePage)
                foreach (var item in items) _resumeRead.Add(item.IdentityKey);
            var kept = desired.ToHashSet();
            for (var index = Cards.Count - 1; index >= 0; index--)
                if (!kept.Contains(Cards[index]))
                {
                    Cards[index].AbandonPoster();
                    Cards.RemoveAt(index);
                }
            for (var index = 0; index < desired.Length; index++)
            {
                var current = Cards.IndexOf(desired[index]);
                if (current < 0) Cards.Insert(index, desired[index]);
                else if (current != index) Cards.Move(current, index);
            }
            _total = total;
            if (IsUpcomingPage)
            {
                _upcomingReadCount = items.Count;
                UpdateUpcomingDays();
            }
            _firstPage = true;
            SetPageFailed(false);
            ShowEmptyNotice = Cards.Count == 0;
            RowsArrived();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            if (QueryCurrent(queryToken) && IsCurrent(token))
            {
                SetPageFailed(true);
                Report(resume is null ? UiText.Translate("更新删除后的列表失败，请刷新重试") : $"读取「{Heading}」失败，请刷新重试", error);
            }
            return false;
        }
        finally { EndLoad(token); }
    }

    /// <summary>
    /// 同一身份、同一来源集合与同一查询下，先用上次读到的条目把网格摆出来。命中时这一页不再串行重读
    /// 之前翻过的每一页，滚动由页面按导航请求恢复；服务器是否变化交给 <see cref="RevalidateAsync"/>。
    /// </summary>
    internal bool RestoreSnapshot()
    {
        var timing = NavigationTiming.Capture();
        if (timing is null) return RestoreSnapshotCore();
        timing.Mark("library-restore-begin");
        try { return RestoreSnapshotCore(); }
        finally { timing.Mark("library-restore-end", Cards.Count); }
    }

    private bool RestoreSnapshotCore()
    {
        _restoredFromCache = false;
        if (!CacheEligible || _snapshotKey is null || _snapshots is null || _request is null) return false;
        if (!_snapshots.TryGetLibrary(_snapshotKey, _sourceTokens, out var snapshot)) return false;
        if (snapshot.StartIndex > 0 && !HasSavedAnchor) return false;

        // 缓存只保存有上限的条目；离开时已经翻得比它更深时按未命中处理，不把滚动恢复到被截断的位置。
        if (!snapshot.FirstPage || !WindowEligible && (snapshot.StartIndex != 0 || _request.LoadedCount > snapshot.Items.Count)) return false;
        if (WindowEligible && HasSavedAnchor
            && (_request.AnchorIndex < snapshot.StartIndex || _request.AnchorIndex >= snapshot.StartIndex + snapshot.Items.Count)) return false;

        _queries.Cancel();
        _queryToken = _queries.Begin();
        base.Cancel();
        var timing = NavigationTiming.Capture();
        timing?.Mark("library-cards-begin");
        foreach (var card in Cards) card.AbandonPoster();
        Cards.Clear();
        _windowStart = snapshot.StartIndex;
        foreach (var item in snapshot.Items.Where(item => !_removed.Hides(item))) Cards.Add(NewCard(item));
        timing?.Mark("library-cards-end", Cards.Count);

        _total = snapshot.Total;
        _firstPage = true;
        _pageFailed = false;
        _upcomingReadCount = snapshot.UpcomingReadCount;
        _resumeRead.Clear();
        foreach (var key in snapshot.ResumeRead) _resumeRead.Add(key);
        _cursor = snapshot.Cursor?.Copy();
        SetPageFailed(false);
        EmptyNotice = UiText.Translate("这里没有内容");
        ShowEmptyNotice = Cards.Count == 0;
        RefreshUpcomingState();
        UpdateUpcomingDays();
        UpdateSearchGroupMetrics();
        IsReady = true;
        _restoredFromCache = true;
        RowsArrived();
        Log.Info(Category, $"暖缓存命中：{Heading}，{Cards.Count} 项");
        return true;
    }

    private void CaptureSnapshot()
    {
        if (!CacheEligible || !_active || !_firstPage || _snapshotKey is null || _snapshots is null) return;

        if (!WindowEligible && Cards.Count > BrowseSnapshotStore.MaxItemsPerSnapshot)
        {
            _snapshots.InvalidateLibrary(_snapshotKey);
            return;
        }

        var window = WindowEligible ? SnapshotWindow() : (LocalStart: 0, Count: Cards.Count);
        _snapshots.StoreLibrary(_snapshotKey, _sourceTokens, new LibrarySnapshot
        {
            Items = [.. Cards.Skip(window.LocalStart).Take(window.Count).Select(card => card.Item)],
            StartIndex = _windowStart + window.LocalStart,
            Total = _total,
            FirstPage = _firstPage,
            UpcomingReadCount = _upcomingReadCount,
            ResumeRead = [.. _resumeRead],
            Cursor = _cursor
        });
    }

    /// <summary>
    /// 暖缓存上屏后的核对：先读一页并比较总数与首屏指纹。相同就只续期，不重读后面几页；不同才按缓存深度
    /// 重读到原条数并做一次增量合并。失败保留当前内容；身份／权限失效时清空，不继续展示无权读取的内容。
    /// </summary>
    internal async Task RevalidateAsync()
    {
        if (!_active || !_restoredFromCache || !CacheEligible || _snapshotKey is null || _snapshots is null) return;
        // 用户已经开始翻页时不抢同一趟载入：后台核对可以等下一次导航，不能把正在读的下一页取消掉。
        if (Busy) return;
        if (WindowEligible)
        {
            await RefreshWindowAsync(_queryToken, background: true).ConfigureAwait(true);
            return;
        }

        var token = BeginBackgroundLoad();
        var queryToken = _queryToken;
        try
        {
            var cursor = UsesQueryCursor ? NewCursor() : null;
            var first = await ReadFreshPageAsync(0, cursor, token).ConfigureAwait(true);
            if (first is null || !QueryCurrent(queryToken) || !IsCurrent(token)) return;

            if (first.TotalRecordCount == _total && FirstPageMatches(first.Items))
            {
                CaptureSnapshot();
                return;
            }

            // 新增或删除会改变总数：按差额把原来那段读全，既不少显示一条，也不为一个新条目把上限读满。
            var wanted = Math.Min(
                Cards.Count + Math.Max(0, first.TotalRecordCount - _total),
                BrowseSnapshotStore.MaxItemsPerSnapshot);
            var items = new List<EmbyItem>(first.Items);
            var total = first.TotalRecordCount;
            while (items.Count < wanted)
            {
                var next = await ReadFreshPageAsync(items.Count, cursor, token).ConfigureAwait(true);
                if (next is null || next.Items.Count == 0) break;
                items.AddRange(next.Items);
                total = next.TotalRecordCount;
            }

            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            // A cursor has consumed complete server pages. Dropping the excess here would skip
            // those records on the next append; an oversized result simply won't be cached.
            if (cursor is null && items.Count > wanted) items.RemoveRange(wanted, items.Count - wanted);

            ApplyRefreshed(items, total, cursor);
            Log.Info(Category, $"暖缓存后台核对：{Heading} 内容有变化，已就地更新 {Cards.Count} 项");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!IsCurrent(token)) return;

            if (!SourcesAvailable || FailureDropsContent(error))
            {
                _snapshots.InvalidateLibrary(_snapshotKey);
                foreach (var card in Cards) card.AbandonPoster();
                Cards.Clear();
                _windowStart = 0;
                _total = NotLoaded;
                _firstPage = false;
                SetPageFailed(true);
                ShowEmptyNotice = false;
                Report($"读取「{Heading}」失败，请刷新重试", error);
                return;
            }

            Log.Warn(Category, "暖缓存后台核对失败，保留上次内容", error);
            Notify(null, "后台刷新失败，仍显示上次读取的内容；可稍后刷新重试。",
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
        }
        finally
        {
            EndLoad(token);
        }
    }

    private async Task<ItemsResult?> ReadFreshPageAsync(int start, AggregateQueryCursor? cursor, CancellationToken token)
    {
        if (cursor is null) return await ReadAsync(start, token).ConfigureAwait(true);

        // 核对失败必须整页失败：部分来源空回来会被当成「内容变少了」，把仍有内容的缓存删掉。
        var page = await cursor.ReadAsync((key, offset, ct) =>
                ReadSourceAsync(_sources.First(source => source.Key == key), offset, ct),
            token, allowPartialFailure: false).ConfigureAwait(true);
        return page.Result;
    }

    private bool FirstPageMatches(IReadOnlyList<EmbyItem> items)
    {
        if (items.Count > Cards.Count) return false;
        for (var index = 0; index < items.Count; index++)
            if (!ItemFingerprint.Same(Cards[index].Item, items[index])) return false;
        return true;
    }

    /// <summary>
    /// 把后台重新读到的条目并回现有集合：身份与展示指纹都没变的卡留着，只增删和移动真正变化的那些。
    /// </summary>
    private void ApplyRefreshed(IReadOnlyList<EmbyItem> items, int total, AggregateQueryCursor? cursor)
    {
        CardRefresh.Apply(Cards, Cards.Move, items.Where(item => !_removed.Hides(item)), NewCard);

        _total = total;
        _cursor = cursor;
        _firstPage = true;
        ReconcileAnchor();
        SetPageFailed(false);
        if (IsResumePage)
        {
            _resumeRead.Clear();
            foreach (var item in items) _resumeRead.Add(item.IdentityKey);
        }

        EmptyNotice = UiText.Translate("这里没有内容");
        ShowEmptyNotice = Cards.Count == 0;
        UpdateUpcomingDays();
        UpdateSearchGroupMetrics();
        // RowsArrived 会写快照并通知页面补页；这里不再重复写一次。
        RowsArrived();
    }

    private static bool FailureDropsContent(Exception error) =>
        error is EmbyTokenExpiredException or UnauthorizedAccessException
        || error is EmbyApiException
        {
            StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
        };

    private (string? Term, LibrarySearchCategory Category) _emptySearch;

    /// <summary>
    /// Reads one page of rows: the first, or the next.
    /// </summary>
    /// <param name="reset">
    /// True to replace what is on screen. A reset supersedes whatever is in flight — the user changed
    /// the sort, and the rows now arriving belong to a query nobody is looking at. An append waits its
    /// turn instead, because two appends at once would both start from the same offset.
    /// </param>
    private async Task LoadAsync(bool reset, bool preserveNotice = false)
    {
        if (!_active || _request is null || _actions is null) return;
        if (!SourcesAvailable)
        {
            // 收藏页在没有任何能列收藏的来源（例如只登录了 Plex）时给出空态，不留下永远转不完的加载。
            if (_request.IsFavorites && _sources.Count == 0)
            {
                _total = 0;
                _firstPage = true;
                SetPageFailed(false);
                EmptyNotice = UiText.Translate("没有可读取收藏的账号");
                ShowEmptyNotice = true;
                IsReady = true;
                RowsArrived();
            }
            return;
        }
        // 推荐页不是一面网格：三排货架各问一次，没有翻页、没有字母跳转、没有「共 N 项」。整条路分开走，
        // 下面那些分页与游标的账一笔都不记（见 LoadRecommendedAsync）。
        if (IsRecommendedPage)
        {
            await LoadRecommendedAsync(reset).ConfigureAwait(true);
            return;
        }
        if (IsFavoritesPage)
        {
            await LoadFavoritesAsync(reset).ConfigureAwait(true);
            return;
        }
        if (!reset && (Busy || !HasMore || !_firstPage || _pageFailed)) return;
        if (reset)
        {
            var previousKey = _snapshotKey;
            RefreshSnapshotKey();
            if (!_windowNeedsPrefix && WindowEligible && _firstPage && _windowStart > 0 && previousKey == _snapshotKey)
            {
                _queryToken = _queries.Begin();
                _jumps.Cancel();
                await RefreshWindowAsync(_queryToken, background: false).ConfigureAwait(true);
                return;
            }
            _windowStart = 0;
            _rawReadEnd = 0;
            _windowRejected = false;
            _windowNeedsPrefix = false;
            ClearAnchor();
            _favoriteLoads.Cancel();
            foreach (var row in FavoriteRows) row.Loading = false;
            _queryToken = _queries.Begin();
            _jumps.Cancel();
            _firstPage = false;
            SetPageFailed(false);
            _total = NotLoaded;
            _upcomingReadCount = 0;
            ResetCursor();
            // 同词、同分类刷新时继续显示已确认的空态。即使请求跨帧，也不先隐藏再重播进场。
            if (!_request.IsSearch || _emptySearch != (_request.SearchTerm, _request.SearchCategory))
                ShowEmptyNotice = false;
            UpcomingDays.Clear();
            if (_request.IsSearch || IsSectionLibrary)
            {
                foreach (var card in Cards) card.AbandonPoster();
                Cards.Clear();
            }
        }
        var queryToken = _queryToken;
        var token = BeginLoad(null, preserveNotice);
        RefreshUpcomingState();
        try
        {
            var start = reset ? 0 : IsUpcomingPage ? _upcomingReadCount : _removed.Count > 0 ? _rawReadEnd : WindowEnd;
            // HTTP 可以先完成而页面接收回调仍在队列里。读取只消费副本，在同一 UI 提交点确认
            // 查询/载入仍有效后，才把新游标和它的卡片一起发布；已看/删除取消旧页时原账不受影响。
            var cursor = UsesQueryCursor ? (_cursor ?? NewCursor()).Copy() : null;
            var result = cursor is not null
                ? await ReadCursorAsync(cursor, token).ConfigureAwait(true)
                : await ReadAsync(start, token).ConfigureAwait(true);
            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            if (cursor is not null) _cursor = cursor;
            if (reset)
            {
                foreach (var card in Cards) card.AbandonPoster();
                Cards.Clear();
            }
            _total = result?.TotalRecordCount ?? 0;
            if (WindowEligible && result?.Items.Any(item => item.Type == EmbyItemType.Episode) == true)
            {
                if (_windowStart > 0)
                {
                    _windowNeedsPrefix = true;
                    throw new IOException("媒体库返回了单集，请刷新后重新进入");
                }
                _windowRejected = true;
            }
            if (result is not null)
            {
                _rawReadEnd = start + result.Items.Count;
                // Upcoming pages share one identity set for the whole append, including duplicates
                // within the new page. Source-qualified keys and the existing generation guards stay intact.
                var upcomingKeys = IsUpcomingPage
                    ? Cards.Select(card => card.Item.IdentityKey).ToHashSet(StringComparer.Ordinal) : null;
                foreach (var item in result.Items)
                {
                    if (_removed.Hides(item)) continue;
                    if (IsResumePage) _resumeRead.Add(item.IdentityKey);
                    if (upcomingKeys is not null && !upcomingKeys.Add(item.IdentityKey)
                        || IsResumePage && Cards.Any(card => card.Item.IdentityKey == item.IdentityKey)) continue;
                    Cards.Add(NewCard(item));
                }
                if (IsUpcomingPage) _upcomingReadCount += result.Items.Count;
                if (result.Items.Count == 0 && !UsesQueryCursor) _total = IsUpcomingPage ? _upcomingReadCount : WindowEnd;
            }
            UpdateUpcomingDays();
            _firstPage = true;
            SetPageFailed(false);
            EmptyNotice = result is null ? UiText.Translate("输入关键字开始搜索")
                : _request.IsSearch ? UiText.Format("没有找到“{0}”的匹配结果", SearchText)
                : IsUpcomingPage ? UiText.Translate("暂无即将播出的剧集，可稍后刷新查看") : UiText.Translate("这里没有内容");
            _emptySearch = _request.SearchTerm is { Length: > 0 } && Cards.Count == 0
                ? (_request.SearchTerm, _request.SearchCategory) : default;
            ShowEmptyNotice = Cards.Count == 0;
            EndLoad(token);
            PageArrived?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!QueryCurrent(queryToken) || !IsCurrent(token)) return;
            if (_request.IsSearch) ShowEmptyNotice = false;
            SetPageFailed(true);
            Log.Warn(Category, $"读取「{Heading}」失败", error);
            Report($"读取「{Heading}」失败，请刷新重试", error);
        }
        finally { EndLoad(token); }
    }

    internal CancellationToken QueryToken => _queryToken;

    internal bool QueryCurrent(CancellationToken token) =>
        _active && SourcesAvailable && _queries.IsCurrent(token);

    public override void Cancel()
    {
        if (_active)
        {
            _retainedNavigationKey = NavigationReuseEligible ? NavigationContentKey() : null;
            _retainedPreferences = _retainedNavigationKey is null ? null : NavigationPreferencesKey();
            _retainedPermissionRevision = _scope?.PermissionRevision ?? -1;
        }
        CaptureSnapshot();
        _active = false;
        ReleaseMatchingSubscriptionManager();
        _moviePilotSubscriptionGeneration++;
        _moviePilotSubscriptionLoad?.Cancel();
        _moviePilotSubscriptionLoad = null;
        _moviePilotSubscriptionsLoading = false;
        _moviePilotSubscriptionsAttempted = false;
        foreach (var card in MatchingSubscriptions) card.Release();
        MatchingSubscriptions.Clear();
        RaiseMoviePilotSubscriptionState();
        OnPropertyChanged(nameof(LayoutVisibility));
        _queries.Cancel();
        _jumps.Cancel();
        _favoriteLoads.Cancel();
        _fnNasFilterLifetime?.Cancel();
        _plexLifetime?.Cancel();
        PlexFilterOpen = false;
        PlexFilterLoading = false;
        FnNasFilterLoading = false;
        foreach (var row in FavoriteRows) row.Loading = false;
        base.Cancel();
        RowsArrived();
    }

    internal void Resume(bool reload = true)
    {
        if (_active) return;
        _active = SourcesAvailable;
        if (_active && UsesSectionCatalog) ResumePlex();
        if (_active)
        {
            EnsureMoviePilotSubscriptions();
            MarkMoviePilotSubscriptions();
            RefreshMatchingSubscriptions();
        }
        AnnounceLayout(nameof(LayoutVisibility), nameof(ExtendedSearchCategoriesVisibility));
        if (_active && !reload) _queryToken = _queries.Begin();
        if (_active && reload) _ = ReloadAsync();
    }

    public override void Dispose()
    {
        Cancel();
        foreach (var card in Cards) card.AbandonPoster();
        foreach (var shelf in RecommendedShelves) shelf.Clear();
        _favoriteLoads.Dispose();
        _fnNasFilterLifetime?.Dispose();
        _fnNasFilterLifetime = null;
        _plexLifetime?.Dispose();
        _plexLifetime = null;
        foreach (var row in RecentSearches) row.Card.AbandonPoster();
        _queries.Dispose();
        _jumps.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// One page of rows, from whichever source this grid's identity says.
    /// <para>
    /// 继续观看那一页（<see cref="IsResumePage"/>）整份交给服务器自己那条 Resume 接口 —— 那一排点进去要的
    /// 就是那一排的整个清单，两边同源才不会「一排 1 项、进去 9 项」（2026-09-22 用户报的正是这个）。别的页
    /// 走通用查询，排序、筛选、翻页、字母跳转照旧。
    /// </para>
    /// </summary>
    /// <returns>null ＝ 这一页没什么可问的（搜索页空着那个框，<see cref="BuildQuery"/> 也为它返回 null）。</returns>
    private async Task<ItemsResult?> ReadAsync(int start, CancellationToken token)
    {
        if (!_active || !SourcesAvailable) throw new OperationCanceledException();
        // 继续观看与 Jellyfin 的「接下来看」都不发通用查询：前者整份由 Resume 接口给，后者由 Shows/NextUp 给。
        if (!IsResumePage && !IsJellyfinNextUpPage && BuildQuery(start) is null) return null;
        return await ReadSourceAsync(_sources[0], start, token).ConfigureAwait(true);
    }

    private AggregateQueryCursor NewCursor() => new(_request?.IsSearch == true
        ? SearchChannels().Select(channel => channel.Key) : _sources.Select(source => source.Key));

    private void ResetCursor()
    {
        _cursor = UsesQueryCursor ? NewCursor() : null;
        _resumeRead.Clear();
    }

    private async Task<ItemsResult> ReadCursorAsync(AggregateQueryCursor cursor, CancellationToken token, bool requireAll = false)
    {
        var page = await cursor.ReadAsync((key, offset, ct) => _request?.IsSearch == true
            ? ReadSearchChannelAsync(key, offset, ct)
            : ReadSourceAsync(_sources.First(source => source.Key == key), offset, ct), token,
            allowPartialFailure: Aggregated && !requireAll).ConfigureAwait(true);
        if (_active && !token.IsCancellationRequested && page.Failures.Count > 0)
        {
            Notify(null, "部分来源暂时无法读取，已显示其他来源；刷新可重试。", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            foreach (var (key, error) in page.Failures) Log.Warn(Category, $"聚合读取来源 {key} 失败", error);
        }
        return page.Result;
    }

    private async Task<ItemsResult> ReadSourceAsync(EmbySessionScope scope, int start, CancellationToken token)
    {
        scope.ThrowIfUnavailable();
        if (IsResumePage)
            return await scope
                .ExecuteAsync((client, ct) => client.QueryResumeAsync(start, LibraryBrowse.ChunkSize, ct), token)
                .ConfigureAwait(true);

        // Jellyfin 的「接下来看」页与网页端 list.html?type=nextup 同源：问 Shows/NextUp 本身，逐集列下一集。
        // 总数打开着回来，滚动加载与「共 N 项」都靠它；排序/筛选不参与这次请求（界面上也收着）。
        if (IsJellyfinNextUpPage)
            return await scope
                .ExecuteAsync((client, ct) => client.QueryNextUpAsync(start, LibraryBrowse.ChunkSize, ct), token)
                .ConfigureAwait(true);

        return await ReadSourceRangeAsync(scope, start, LibraryBrowse.ChunkSize, token).ConfigureAwait(true);
    }

    private async Task<ItemsResult> ReadSourceRangeAsync(EmbySessionScope scope, int start, int limit, CancellationToken token)
    {
        if (IsPlexSection) await EnsurePlexCatalogAsync(token).ConfigureAwait(true);
        if (IsServerPlaylistPage)
            return await scope.ExecuteAsync((client, ct) => client.GetPlaylistItemsAsync(_request!.ParentId!, start, limit, ct), token)
                .ConfigureAwait(true);
        if (_request is { IsSearch: true } search)
            return await scope.ExecuteAsync((client, ct) => client.SearchItemsAsync(search.SearchTerm, search.SearchCategory, start, limit, ct), token)
                .ConfigureAwait(true);
        if (BuildRangeQuery(start, limit) is not { } query) return new ItemsResult();

        if (IsSectionLibrary)
        {
            var request = _request!;
            var section = request.Section;
            var group = request.BrowseGroup;
            return await scope.ExecuteAsync((client, ct) => client.GetLibraryItemsAsync(
                request.CollectionType!, section, group, query, ct), token).ConfigureAwait(true);
        }
        return await scope
            .ExecuteAsync((client, ct) => client.GetItemsAsync(query, ct), token)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// The next page, if there is one and nothing else is already asking. Called by the page when the
    /// scroll comes within a viewport of the bottom.
    /// </summary>
    internal void LoadMore()
    {
        if (Busy || !HasMore) return;
        _ = LoadAsync(reset: false);
    }

    /// <summary>
    /// Loads pages until <paramref name="index"/> is materialised — the letter bar's request, whose
    /// target the grid may not have scrolled anywhere near yet. Stops at the end; a letter past the
    /// last row lands on the last row.
    /// </summary>
    /// <returns>窗口内的可用下标。未读到目标，也未确认新末条时返回 null。</returns>
    internal async Task<int?> LoadUntilAsync(int index, bool preserveNotice = false)
    {
        if (WindowEligible && (index < WindowStart || index >= WindowEnd))
        {
            if (!await LoadWindowAtAsync(index, preserveNotice).ConfigureAwait(true)) return null;
            // 计数和取窗口之间可能删了片。只有新窗口确实读到了末尾，才能改落到末卡。
            if (index >= _total && WindowEnd == _total && Cards.Count > 0) index = _total - 1;
        }
        else
        {
            var queryToken = _queryToken;
            while (QueryCurrent(queryToken) && !Busy && HasMore && _firstPage && !_pageFailed && WindowEnd <= index)
            {
                var count = Cards.Count;
                await LoadAsync(reset: false, preserveNotice).ConfigureAwait(true);
                if (Cards.Count <= count) break;
            }
            if (!QueryCurrent(queryToken)) return null;
        }
        var local = LocalIndexOf(index);
        return local >= 0 && local < Cards.Count ? local : null;
    }
}
