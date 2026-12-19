using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>Real Frame history, ItemsView layout and screen evidence; all HTTP remains anonymous.</summary>
    private async Task PerformanceDeepLibraryReturnAsync()
    {
        var evidence = new List<object>();
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
        {
            using var fixture = CreateFixture();
            var reads = new List<(int Start, int Limit)>();
            var totalItems = 2000;
            var poster = await FixtureImageAsync(170, 255);
            fixture.Transport.Reply = async (message, _) =>
            {
                var path = message.RequestUri!.AbsolutePath;
                Require(message.Method == HttpMethod.Get || kind == MediaServerKind.FnNas
                    && message.Method == HttpMethod.Post && path.EndsWith("/api/v1/item/list", StringComparison.Ordinal),
                    "深返回探针只允许匿名读取，不允许服务端写入");
                if (kind == MediaServerKind.FnNas)
                {
                    if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal)) return new(HttpStatusCode.NotFound);
                    if (path.EndsWith("/api/v1/sys/version", StringComparison.Ordinal)) return FnNasEnvelope(new { version = "0.9.8", mediasrvVersion = "0.9.8" });
                    if (path.EndsWith("/api/v1/sys/config", StringComparison.Ordinal)) return FnNasEnvelope(new { server_guid = "fn-guid", server_name = "匿名飞牛" });
                    if (path.EndsWith("/api/v1/user/info", StringComparison.Ordinal)) return FnNasEnvelope(new { guid = "user", username = "user", is_admin = "1" });
                    if (path.EndsWith("/api/v1/mediadb/list", StringComparison.Ordinal)) return FnNasEnvelope(Array.Empty<object>());
                    if (path.EndsWith("/api/v1/item/list", StringComparison.Ordinal))
                    {
                        using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync());
                        var limit = body.RootElement.GetProperty("page_size").GetInt32();
                        var start = (body.RootElement.GetProperty("page").GetInt32() - 1) * limit;
                        reads.Add((start, limit));
                        return FnNasEnvelope(new
                        {
                            total = totalItems,
                            list = Enumerable.Range(start, Math.Max(0, Math.Min(limit, totalItems - start)))
                                .Select(index => new { guid = "deep-" + index, title = "匿名电影 " + index, type = "Movie" }).ToArray()
                        });
                    }
                    return new(HttpStatusCode.NotFound);
                }
                if (kind == MediaServerKind.Plex)
                {
                    if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal)) return new(HttpStatusCode.NotFound);
                    if (path.EndsWith("/identity", StringComparison.Ordinal)) return Json(new { MediaContainer = new { machineIdentifier = "machine", version = "1.41.2" } });
                    if (path.EndsWith("/library/sections", StringComparison.Ordinal))
                        return Json(new { MediaContainer = new { Directory = new[] { new { key = "library", type = "movie", title = "匿名深返回库" } } } });
                    if (path.EndsWith("/library/sections/library", StringComparison.Ordinal))
                    {
                        var sort = new { key = "titleSort", title = "标题", @default = "asc" };
                        var movie = new { type = "movie", key = "/library/sections/library/all?type=1", title = "电影", Sort = new[] { sort } };
                        return Json(new { MediaContainer = new { Type = new[] { movie } } });
                    }
                    if (path.EndsWith("/library/sections/library/all", StringComparison.Ordinal))
                    {
                        var start = int.Parse(message.Headers.GetValues("X-Plex-Container-Start").Single(), System.Globalization.CultureInfo.InvariantCulture);
                        var limit = int.Parse(message.Headers.GetValues("X-Plex-Container-Size").Single(), System.Globalization.CultureInfo.InvariantCulture);
                        reads.Add((start, limit));
                        return Json(new
                        {
                            MediaContainer = new
                            {
                                totalSize = totalItems,
                                Metadata = Enumerable.Range(start, Math.Max(0, Math.Min(limit, totalItems - start)))
                                .Select(index => new { ratingKey = "deep-" + index, title = "匿名电影 " + index, type = "movie" }).ToArray()
                            }
                        });
                    }
                    return Json(new { MediaContainer = new { friendlyName = "匿名 Plex", version = "1.41.2", machineIdentifier = "machine" } });
                }
                if (path.EndsWith("/Items", StringComparison.Ordinal))
                {
                    var start = int.Parse(Query(message, "StartIndex") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                    var limit = int.Parse(Query(message, "Limit") ?? "20", System.Globalization.CultureInfo.InvariantCulture);
                    reads.Add((start, limit));
                    return Json(new ItemsResult
                    {
                        TotalRecordCount = totalItems,
                        Items = Enumerable.Range(start, Math.Max(0, Math.Min(limit, totalItems - start)))
                            .Select(index => new EmbyItem { Id = "deep-" + index, Name = "匿名电影 " + index, Type = EmbyItemType.Movie }).ToList()
                    });
                }
                return kind == MediaServerKind.Jellyfin ? JellyfinResponse(message, poster) : FakeTransport.Standard(message);
            };
            await fixture.SelectAsync(host: "deep.invalid", kind: kind);
            var frame = AddProbeFrame();
            try
            {
                // 1280 DIP 下使用大海报，按实际布局核对第 1500 项所在行的行首。
                fixture.Settings.Ui.Display[BrowsingPreferences.LibraryKey(fixture.Session.Capture().Connection, "library")]
                    = new LibraryDisplay { CardSize = LibraryCardSize.Large };
                var request = fixture.LibraryRoot("匿名深返回库", "library", "movies", fixture.Session.Capture());
                ResizeProbeClient(1280, 800);
                Require(frame.Navigate(typeof(LibraryPage), request, new SuppressNavigationTransitionInfo()), "深返回首个 Frame 导航失败");
                var page = (LibraryPage)frame.Content;
                await UntilAsync(() => page.ViewModel.IsReady && page.ViewModel.Cards.Count > 0);
                await LayoutAsync(page);
                Require(!page.ViewModel.NoticeOpen, $"{kind} 首次打开媒体库出现错误提示");
                Require(await page.ViewModel.LoadUntilAsync(1500) is not null, "跳转未加载第 1500 项");
                await LayoutAsync(page);
                // 跳转窗口现在只有 30 项。先补齐上方一页，避免定位到第 1500 项时触发自动上翻，
                // 与紧随其后的 17 DIP 用户滚动争用同一位置。返回后仍单独验证双向分页和实测偏移。
                var jumpStart = page.ViewModel.WindowStart;
                await page.ViewModel.LoadPreviousAsync();
                await LayoutAsync(page);
                await UntilAsync(() => page.ViewModel.WindowStart < jumpStart && !page.ViewModel.Busy
                    && !Get<bool>(page, "_restoringAnchor") && Get<object?>(page, "_pendingAnchor") is null);
                var wall = Get<ItemsView>(page, "CardWall");
                // 目标下方只剩约三行。向下的自动追加也会与 17 DIP 滚动重叠，先等新页完成布局。
                var jumpEnd = page.ViewModel.WindowEnd;
                await PrepareDeepTailAsync(wall.ScrollView!, page.ViewModel.LoadMore,
                    () => page.ViewModel.WindowEnd > jumpEnd && !page.ViewModel.Busy);
                var anchorKey = page.ViewModel.Cards[page.ViewModel.LocalIndexOf(1500)].Item.IdentityKey;
                var localTargets = new List<int>();
                await PositionDeepRowAsync(() =>
                {
                    if (page.ViewModel.Busy || Get<bool>(page, "_restoringAnchor") || Get<object?>(page, "_pendingAnchor") is not null)
                        return -1;
                    var index = page.ViewModel.LocalIndexOf(1500);
                    return index >= 0 && index < page.ViewModel.Cards.Count && page.ViewModel.Cards[index].Item.IdentityKey == anchorKey
                        ? index : -1;
                }, index =>
                {
                    localTargets.Add(index);
                    wall.StartBringItemIntoView(index, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                }, () => IsRealized(page, anchorKey, identity: true) && Math.Abs(AnchorY(page, anchorKey)) < 3
                    && wall.ScrollView!.State == ScrollingInteractionState.Idle);
                await ScrollProbeAsync(wall.ScrollView!, wall.ScrollView!.VerticalOffset + 17);
                await LayoutAsync(page);
                try
                {
                    await UntilAsync(() => IsRealized(page, anchorKey, identity: true)
                        && Math.Abs(AnchorY(page, anchorKey) + 17) < 3
                        && wall.ScrollView!.State == ScrollingInteractionState.Idle);
                }
                catch (TimeoutException error)
                {
                    var y = IsRealized(page, anchorKey, identity: true) ? AnchorY(page, anchorKey) : double.NaN;
                    throw new TimeoutException($"深返回局部滚动失败 {kind} Y={y}, offset={wall.ScrollView!.VerticalOffset}, "
                        + $"height={wall.ScrollView.ViewportHeight}, state={wall.ScrollView.State}, columns={page.ViewModel.GridColumns}, "
                        + $"start={page.ViewModel.WindowStart}, restoring={Get<bool>(page, "_restoringAnchor")}, "
                        + $"reads={string.Join(',', reads)}", error);
                }
                var screenshotBeforeY = AnchorY(page, anchorKey);
                var screenshotBeforeOffset = wall.ScrollView!.VerticalOffset;
                var screenshotBeforeState = wall.ScrollView.State.ToString();
                var screenshotBeforeFocus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot)?.GetType().Name;
                await SaveProbeScreenAsync($"performance-deep-before-{kind}-1280-screen.png");
                // Screen capture yields for 300 ms. Release must be compared with the position at
                // that instant, while keeping any drift during capture visible in separate evidence.
                var beforeY = AnchorY(page, anchorKey);
                // 虚拟化和列数变化后，第 1500 项不一定在最左。独立按实际坐标核对生产路径捕获的行首。
                var columns = page.ViewModel.GridColumns;
                var positions = Descendants(wall).OfType<PosterCard>()
                    .Where(card => card.ActualHeight > 0 && card.Card is not null)
                    .Select(card =>
                    {
                        var point = card.TransformToVisual(wall.ScrollView).TransformPoint(default);
                        return (page.ViewModel.Cards.IndexOf(card.Card!), point.X, point.Y);
                    });
                var localStart = PerformanceProbeRules.RowStart(positions, beforeY);
                var rowStart = page.ViewModel.WindowStart + localStart;
                var rowKey = page.ViewModel.Cards[localStart].Item.IdentityKey;
                Require(IsRealized(page, rowKey, identity: true) && Math.Abs(beforeY + 17) < 3,
                    $"第 1500 项或行首在截图期间移位 {kind}, y={beforeY}, row={rowStart}, columns={columns}");
                var beforeOffset = wall.ScrollView.VerticalOffset;
                var beforeState = wall.ScrollView.State.ToString();
                var beforeFocus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot)?.GetType().Name;
                page.Release();
                await WritePerformanceEvidenceAsync($"performance-deep-capture-{kind}.json", new
                {
                    backend = kind.ToString(),
                    targetY = -17,
                    screenshotBeforeY,
                    beforeY,
                    driftY = beforeY - screenshotBeforeY,
                    screenshotBeforeOffset,
                    beforeOffset,
                    screenshotBeforeState,
                    beforeState,
                    screenshotBeforeFocus,
                    beforeFocus,
                    columns,
                    rowStart,
                    capturedIndex = request.AnchorIndex,
                    capturedY = request.AnchorY,
                    realNetwork = false,
                    playback = false,
                    serverWrites = false
                });
                Require(request.AnchorIdentityKey == rowKey && request.AnchorIndex == rowStart
                    && Math.Abs(request.AnchorY - beforeY) < 3,
                    $"页面 Release 未捕获第1500项所在行的行首与局部偏移：backend={kind}, expected={rowStart}, index={request.AnchorIndex}, y={request.AnchorY}, expectedY={beforeY}, screenshotBeforeY={screenshotBeforeY}");
                var savedKey = request.AnchorIdentityKey!;
                var savedY = request.AnchorY;
                Require(frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services), new SuppressNavigationTransitionInfo()), "深返回中间页面导航失败");
                var search = (LibraryPage)frame.Content;
                await LayoutAsync(search);
                search.Release();
                Require(frame.CanGoBack, "真实 Frame 没有返回记录");
                var beforeRead = reads.Count;
                ResizeProbeClient(760, 800);
                frame.GoBack(new SuppressNavigationTransitionInfo());
                var returned = (LibraryPage)frame.Content;
                Require(request.AnchorIndex == rowStart && request.AnchorIdentityKey == savedKey, $"{kind} 返回时丢失第1500项所在行的锚点");
                await UntilAsync(() => returned.ViewModel.IsReady && returned.ViewModel.RestoredFromCache);
                await LayoutAsync(returned);
                await UntilAsync(() => IsRealized(returned, savedKey, identity: true)
                    && Math.Abs(AnchorY(returned, savedKey) - savedY) < 3);
                var targetIndex = returned.ViewModel.LocalIndexOf(1500);
                Require(targetIndex >= 0 && targetIndex < returned.ViewModel.Cards.Count
                    && returned.ViewModel.Cards[targetIndex].Item.IdentityKey == anchorKey, $"{kind} 返回时第1500项身份改变");
                Require(!returned.ViewModel.NoticeOpen, $"{kind} 返回媒体库出现错误提示");
                Require(returned.ViewModel.WindowStart > 0 && returned.ViewModel.Cards.Count <= 400,
                    "真实深返回未恢复有限非零窗口");
                Require(reads.Skip(beforeRead).All(read => read.Start > 1000), "返回核对串读了前缀");
                var cache = fixture.Services.GetRequiredService<BrowseSnapshotStore>();
                Require(cache.TryGetLibrary(cache.LibraryKeys.Single(), [SnapshotSource.Of(fixture.Session.Capture())], out var snapshot)
                    && snapshot.Items.Count <= 400, "真实返回快照超过 400 项");
                await SaveProbeScreenAsync($"performance-deep-return-{kind}-760-screen.png");

                beforeRead = reads.Count;
                var previousStart = returned.ViewModel.WindowStart;
                await returned.ViewModel.LoadPreviousAsync();
                await LayoutAsync(returned);
                await UntilAsync(() => IsRealized(returned, savedKey, identity: true)
                    && Math.Abs(AnchorY(returned, savedKey) - savedY) < 3);
                Require(returned.ViewModel.WindowStart < previousStart && reads[beforeRead].Start < previousStart,
                    "真实上翻没有向前读取");
                var narrowPosition = Position(returned, savedKey);
                await LayoutAtClientSizeAsync(returned, 1280, 800);
                try
                {
                    await UntilAsync(() => !Get<bool>(returned, "_restoringAnchor")
                        && IsRealized(returned, savedKey, identity: true));
                }
                finally
                {
                    await WritePerformanceEvidenceAsync($"performance-deep-resize-{kind}.json", new
                    {
                        savedIndex = request.AnchorIndex,
                        savedY,
                        narrowPosition,
                        widePosition = Position(returned, savedKey)
                    });
                }
                await SaveProbeScreenAsync($"performance-deep-return-{kind}-1280-screen.png");
                var end = returned.ViewModel.WindowEnd;
                beforeRead = reads.Count;
                returned.ViewModel.LoadMore();
                await UntilAsync(() => !returned.ViewModel.Busy && returned.ViewModel.WindowEnd > end);
                // FnNas maps arbitrary ranges to one or two whole server pages before Skip.
                Require(kind == MediaServerKind.FnNas
                        ? reads[beforeRead].Start <= end && end < reads[beforeRead].Start + reads[beforeRead].Limit
                        : reads[beforeRead].Start == end,
                    "真实下翻起点未使用绝对窗口尾部");
                evidence.Add(new
                {
                    backend = kind.ToString(),
                    localTargets,
                    jumpEnd,
                    savedIndex = request.AnchorIndex,
                    savedY,
                    beforeY,
                    screenshotBeforeY,
                    screenshotDriftY = beforeY - screenshotBeforeY,
                    windowStart = returned.ViewModel.WindowStart,
                    windowEnd = returned.ViewModel.WindowEnd,
                    snapshotItems = snapshot.Items.Count,
                    requests = reads.Select(read => new { start = read.Start, limit = read.Limit }).ToArray(),
                    realFrame = true
                });
                Require(fixture.Actions.Plays == 0, "深返回探针触发了播放动作");

                // Empty library is a real window update, followed by a fresh readable first page.
                // The actual page must release its pending anchor so scrolling can load the next page.
                totalItems = 0;
                await returned.ViewModel.RevalidateAsync();
                await LayoutAsync(returned);
                Require(returned.ViewModel.Cards.Count == 0 && !Get<bool>(returned, "_restoringAnchor")
                    && Get<object?>(returned, "_pendingAnchor") is null, "空库仍持有滚动恢复状态");
                totalItems = 2000;
                await returned.ViewModel.ReloadAsync();
                await LayoutAsync(returned);
                var refilledEnd = returned.ViewModel.WindowEnd;
                var refilledScroll = Get<ItemsView>(returned, "CardWall").ScrollView!;
                await TriggerPerformancePageAsync(refilledScroll,
                    () => returned.ViewModel.WindowEnd > refilledEnd && !returned.ViewModel.Busy);
                await UntilAsync(() => returned.ViewModel.WindowEnd > refilledEnd && !returned.ViewModel.Busy);
                evidence.Add(new
                {
                    backend = kind.ToString(),
                    phase = "empty-refill-scroll",
                    beforeEnd = refilledEnd,
                    afterEnd = returned.ViewModel.WindowEnd,
                    pendingAnchorReleased = true
                });

                // Deterministic owner cancellation: old queued restoration clears only its own pending state.
                var query = returned.ViewModel.QueryToken;
                Call(returned, "BeforeWindowChange");
                Call(returned, "RestorePendingAnchor");
                var oldVersion = Get<int>(returned, "_anchorVersion");
                returned.ViewModel.Cancel();
                returned.ViewModel.Resume(false);
                Call(returned, "AnchorContinuationCurrent", oldVersion, Get<int>(returned, "_navigation"), query);
                Require(!Get<bool>(returned, "_restoringAnchor") && Get<object?>(returned, "_pendingAnchor") is null,
                    "旧查询恢复残留标志挡住新分页");
                returned.Release();
                frame.Content = null;
                frame.BackStack.Clear();
            }
            finally
            {
                if (frame.Content is IShellContent content) content.Release();
                frame.Content = null;
                frame.CacheSize = 0;
                frame.BackStack.Clear();
                frame.ForwardStack.Clear();
                _root.Children.Remove(frame);
            }
        }
        await WritePerformanceEvidenceAsync("performance-deep-return.json", new
        { backends = evidence, realNetwork = false, playback = false, serverWrites = false });

        static object Position(LibraryPage page, string key)
        {
            var wall = Get<ItemsView>(page, "CardWall");
            var vm = page.ViewModel;
            var first = wall.TryGetItemIndex(0, 0, out var index) && index >= 0 && index < vm.Cards.Count ? index : -1;
            return new
            {
                vm.WindowStart,
                vm.WindowEnd,
                vm.GridColumns,
                wall.ScrollView?.VerticalOffset,
                pending = Get<object?>(page, "_pendingAnchor") is not null,
                restoring = Get<bool>(page, "_restoringAnchor"),
                firstIndex = first >= 0 ? vm.WindowStart + first : -1,
                targetY = IsRealized(page, key, identity: true) ? AnchorY(page, key) : (double?)null
            };
        }

        static bool IsRealized(LibraryPage page, string key, bool identity = false)
        {
            var card = page.ViewModel.Cards.FirstOrDefault(card => identity ? card.Item.IdentityKey == key : card.Item.Id == key);
            var scroll = Get<ItemsView>(page, "CardWall").ScrollView;
            return card is not null && scroll is not null && Descendants(Get<ItemsView>(page, "CardWall")).OfType<PosterCard>()
                .Any(poster => ReferenceEquals(poster.Card, card) && poster.ActualHeight > 0
                    && poster.TransformToVisual(scroll).TransformPoint(new Point(0, 0)).Y < scroll.ViewportHeight
                    && poster.TransformToVisual(scroll).TransformPoint(new Point(0, 0)).Y + poster.ActualHeight > 0);
        }
        static double AnchorY(LibraryPage page, string identity)
        {
            var wall = Get<ItemsView>(page, "CardWall");
            var card = Descendants(wall).OfType<PosterCard>().First(poster => poster.Card?.Item.IdentityKey == identity);
            return card.TransformToVisual(wall.ScrollView).TransformPoint(new Point(0, 0)).Y;
        }
    }
}
