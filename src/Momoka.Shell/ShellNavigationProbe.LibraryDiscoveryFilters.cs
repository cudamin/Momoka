using System.Net;
using System.Reflection;
using System.Text.Json;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LibraryDiscoveryFiltersAsync()
    {
        using var fixture = CreateFixture();
        var server = new DiscoveryFiltersServer(await FixtureImageAsync(400, 600));
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("discovery-filters.invalid", kind: MediaServerKind.Plex);
        fixture.Settings.AggregateMode = false;
        var scope = fixture.Session.Capture();
        var frame = AddProbeFrame();
        using var motion = new ProbeMotionScope();
        LibraryPage? page = null;
        var evidence = new List<object>();
        try
        {
            ResizeProbeClient(1280, 900);
            page = NavigateLibrary(frame, fixture.LibraryRoot("匿名 Plex 影片库", "1", "movies", scope));
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy);
            var view = page.ViewModel;
            Require(!view.NoticeOpen && view.FilterVisibility == Visibility.Visible,
                "Plex 未显示服务器声明的筛选入口");
            await LayoutAsync(page);
            var filter = Get<Button>(page, "FilterButton");
            var surface = Get<Border>(page, "PlexFilterPanel");
            HomeMotion.ApplyPreference(true);
            Require(filter.Focus(FocusState.Keyboard) && surface.Visibility == Visibility.Collapsed, "Plex 筛选按钮不能聚焦或面板预先展开");
            InvokeButton(filter);
            if (HomeMotion.AnimationsEnabled)
                await SampleLibraryMotionAsync("Plex 行内筛选", surface, () => surface.Opacity, screen: "discovery-filter-opening-screen.png");
            await UntilAsync(() => view.PlexFilterOpen && !view.PlexFilterLoading && view.PlexFilterRows.Count == 4
                && VisibilityReveal.CurrentBoard(surface) is null);
            Require(surface.Opacity == 1 && filter.FocusState != FocusState.Unfocused, "Plex 筛选展开未复位或夺走按钮焦点");
            foreach (var width in new[] { 1280, 760 })
            {
                await LayoutAtClientSizeAsync(page, width, 1000);
                var panel = Get<Border>(page, "PlexFilterPanel");
                var pickers = Descendants(panel).OfType<ComboBox>().Where(picker => picker.Name == "PlexFilterPicker").ToArray();
                Require(panel.Visibility == Visibility.Visible && pickers.Length == 4 && pickers.All(picker => picker.ActualHeight > 0),
                    "Plex 筛选面板未实际渲染四个服务端字段");
                Require(Bounds(panel, page).Left >= 0 && Bounds(panel, page).Right <= page.ActualWidth + 1,
                    "Plex 筛选面板在窄窗越界");
                // 与飞牛行内面板同一套外框：12 圆角、20,16 内边距、宽度封顶居中，下拉条目接同一套行样式。
                Require(panel.Padding == new Thickness(20, 16, 20, 16)
                    && panel.CornerRadius == (CornerRadius)Application.Current.Resources["EgPickerCornerRadius"]
                    && panel.HorizontalAlignment == HorizontalAlignment.Center
                    && Math.Abs(panel.ActualWidth - Math.Min(1040, Get<Grid>(page, "HeaderLayout").ActualWidth)) <= 1,
                    $"Plex 筛选面板外框没有和飞牛行内面板同一套（宽 {panel.ActualWidth:0.#}）");
                Require(pickers.All(picker => ReferenceEquals(picker.ItemContainerStyle, Application.Current.Resources["EgSelectionItemStyle"])),
                    "Plex 筛选下拉的条目行没有接 EgSelectionItemStyle");
                await SaveProbeScreenAsync($"discovery-filters-{width}-screen.png");
            }
            foreach (var pair in new[] { ("类型", "动画"), ("年份", "2025"), ("已看状态", "未看"), ("分辨率", "4K") })
            {
                var picker = Descendants(Get<Border>(page, "PlexFilterPanel")).OfType<ComboBox>()
                    .Single(control => Equals(control.Header, pair.Item1));
                var chosen = picker.Items.Cast<object>().Single(value =>
                    (string?)value.GetType().GetProperty("Title")?.GetValue(value) == pair.Item2);
                var reads = server.ItemQueries.Count;
                picker.SelectedItem = chosen;
                await UntilAsync(() => server.ItemQueries.Count > reads && !view.Busy);
            }
            Require(view.FilterCount == 4 && server.ItemQueries.Last().Contains("genre=7", StringComparison.Ordinal)
                && server.ItemQueries.Last().Contains("year=2025", StringComparison.Ordinal)
                && server.ItemQueries.Last().Contains("unwatched=1", StringComparison.Ordinal)
                && server.ItemQueries.Last().Contains("resolution=4k", StringComparison.Ordinal),
                "真实选择框没有把组合条件发送到Plex");
            await LayoutAsync(page);
            await SaveProbeScreenAsync("discovery-filters-combined-760-screen.png");
            var titleSort = view.SortEntries().Single(entry => entry.Option.Value == "titleSort");
            view.ChooseSort(titleSort.Option);
            await UntilAsync(() => !view.Busy);
            var collapse = Get<HyperlinkButton>(page, "PlexFilterCollapse");
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(collapse).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => surface.Visibility == Visibility.Collapsed && VisibilityReveal.CurrentBoard(surface) is null);
            await LayoutAsync(page);
            page.ShowSortMenu();
            await LayoutAsync(page);
            var sortList = Get<ListView>(page, "SortList");
            Require(sortList.Items.Cast<SortEntry>().Select(entry => entry.Option.Value).SequenceEqual(new[] { "titleSort", "addedAt" }),
                "真实排序菜单没有使用Plex目录");
            await SaveProbeScreenAsync("discovery-sort-menu-760-screen.png", OpenMenuPopup());
            Get<Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase>(page, "SortMenu").Hide();
            await LayoutAsync(page);
            // 2026-12-10 用户令「这个侧边筛选栏不要压在封面上，给它留空位」：栏浮在右缘、不占列，网格在
            // 右边让出「左空档 10 + 栏宽 28 + 右空档 10」整条 —— 2026-12-24 用户令「选择栏两边太宽了，
            // 特别是右边宽过头了，改成两边空位对齐」：尾差由栏杆平移平分，所以这里同时核「没压到封面」
            // 与「左右空档相等（≤ 1 DIP）」，实际读数带进日志与证据。放在字母按钮那一步之前，免得被该用例
            // 既有的滚动失败盖住。
            var lane = page.AlphaClearance();
            Momoka.Diagnostics.Log.Info("外壳探针", $"字母条让位：{(lane.Applicable ? $"{lane.Clearance:0.#}" : "不适用")}；{page.Landing}");
            Require(lane.Applicable && lane.Clearance >= -0.5 && Math.Abs(lane.LeftGap - lane.RightGap) <= 1,
                $"字母条两侧空档没有对齐或压住了网格：{(lane.Applicable ? $"余量 {lane.Clearance:0.#}，左 {lane.LeftGap:0.#}、右 {lane.RightGap:0.#}，{page.Landing}" : "栏没画出来，量不到")}");
            evidence.Add(new { AlphaClearance = lane.Clearance, lane.LeftGap, lane.RightGap });
            var jump = await view.JumpToAsync("B");
            Require(jump is { Index: DiscoveryFiltersServer.FirstB, Letter: "B" } && server.AlphabetReads == 1,
                "Plex字母跳转没有使用服务端桶计数");
            Require(view.Cards[jump!.Value.Index].Item.Name.StartsWith('B'), "Plex 字母位置没有落在 B 桶");
            var alphabet = Get<AlphaBar>(page, "Alpha");
            var letter = Descendants(alphabet).OfType<Button>().Single(button => Equals(button.Content, "B"));
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(letter).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => server.AlphabetReads == 2 && Get<string?>(alphabet, "_currentLetter") == "B");
            // SetCurrent 先于 StartBringItemIntoView。高亮时尚未必滚动，等 B 桶首张真正到达视口顶端。
            var scroll = Get<ScrollView>(page, "_scroll");
            var repeater = Descendants(Get<ItemsView>(page, "CardWall")).OfType<ItemsRepeater>().First();
            await UntilAsync(() => scroll.VerticalOffset > 0 && scroll.State == ScrollingInteractionState.Idle
                && repeater.TryGetElement(DiscoveryFiltersServer.FirstB) is ItemContainer { IsLoaded: true } first
                && Math.Abs(first.TransformToVisual(scroll).TransformPoint(default).Y) < 3);
            Require(server.AlphabetReads == 2 && Get<string?>(alphabet, "_currentLetter") == "B",
                "实际字母按钮到达 B 行后又跳到其他位置或重复请求");
            evidence.Add(new { AlphaOffset = scroll.VerticalOffset, AlphaTarget = DiscoveryFiltersServer.FirstB });
            await SaveProbeScreenAsync("discovery-alpha-B-760-screen.png");
            page.ShowSortMenu();
            await LayoutAsync(page);
            var reverse = Descendants(sortList).OfType<Button>().Single(button => button.Tag is EmbySortOption option
                && option.Value == "titleSort" && button.Visibility == Visibility.Visible);
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(reverse).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !view.Busy && server.ItemQueries.Last().Contains("titleSort%3Adesc", StringComparison.OrdinalIgnoreCase));
            Require(view.AlphaVisibility == Visibility.Collapsed, "降序仍展示不可用的正向字母跳转");
            Get<Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase>(page, "SortMenu").Hide();
            evidence.Add(new { CombinedFilters = 4, AlphaIndex = jump.Value.Index, Descending = true });
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            HomeMotion.ApplyPreference(false);
            InvokeButton(filter);
            await UntilAsync(() => surface.Visibility == Visibility.Visible && !view.PlexFilterLoading && view.PlexFilterRows.Count == 4);
            Require(VisibilityReveal.CurrentBoard(surface) is null && surface.Opacity == 1, "关闭动画后重新打开 Plex 筛选仍有动画");
            await PlexActionAsync(view, "ClearPlexFiltersAsync");
            Require(view.FilterCount == 0 && !view.NoticeOpen, "清除Plex筛选失败");
            server.FailCatalog = true;
            await PlexActionAsync(view, "RetryPlexFiltersAsync");
            await LayoutAsync(page);
            var retry = Get<HyperlinkButton>(page, "PlexFilterRetry");
            Require(retry.IsLoaded && retry.ActualHeight > 0 && retry.Visibility == Visibility.Visible,
                "Plex 目录失败没有可见重试入口");
            await SaveProbeScreenAsync("discovery-filters-catalog-failure-screen.png");
            server.FailCatalog = false;
            await PlexActionAsync(view, "RetryPlexFiltersAsync");
            Require(view.FilterVisibility == Visibility.Visible && !view.NoticeOpen, "Plex目录恢复未恢复筛选");
            server.EmptyCatalog = true;
            await PlexActionAsync(view, "RetryPlexFiltersAsync");
            Require(!view.NoticeOpen && view.Cards.Count > 0 && view.FilterVisibility == Visibility.Collapsed,
                "空目录应隐藏筛选并继续显示普通库内容");
            server.EmptyCatalog = false;
            await PlexActionAsync(view, "RetryPlexFiltersAsync");
            Require(view.FilterVisibility == Visibility.Visible && !view.NoticeOpen, "空目录恢复后没有恢复入口");
            Require(fixture.Actions.Plays == 0, "Plex筛选探针触发播放");
        }
        finally { ClearAndRemoveProbeFrame(frame, page); }
        await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "discovery-filters-receipt.json"),
            JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    }

    // Resolve the optional feature on the old build too, so the native before-check can fail on its missing affordance.
    private static Task PlexActionAsync(LibraryViewModel view, string method) =>
        view.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(view, null) as Task
        ?? throw new InvalidOperationException("缺少Plex筛选操作：" + method);

    private sealed class DiscoveryFiltersServer(byte[] poster)
    {
        // 760 宽时第一行可放四张卡。把 B 放到后面的行，点击才实际需要滚动。
        public const int FirstB = 8;
        public bool FailCatalog { get; set; }
        public bool EmptyCatalog { get; set; }
        public int AlphabetReads { get; private set; }
        public List<string> ItemQueries { get; } = [];
        public Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get, "Plex筛选探针拒绝写入");
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal)
                || path.EndsWith("/api/v1/sys/version", StringComparison.Ordinal)) return Reply(new(HttpStatusCode.NotFound));
            if (path.EndsWith("/identity", StringComparison.Ordinal) || path is "/media" or "/media/")
                return Reply(Json(new { MediaContainer = new { machineIdentifier = "discovery-filters", friendlyName = "匿名 Plex", version = "1.41.2" } }));
            if (path.EndsWith("/library/sections", StringComparison.Ordinal))
                return Reply(Json(new { MediaContainer = new { Directory = new[] { new { key = "1", type = "movie", title = "影片", filters = true } } } }));
            if (path.EndsWith("/library/sections/1", StringComparison.Ordinal))
            {
                if (FailCatalog) return Reply(new(HttpStatusCode.ServiceUnavailable));
                if (EmptyCatalog) return Reply(Json(new { MediaContainer = new { Type = Array.Empty<object>() } }));
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        Type = new[] { new
                {
                    type = "movie", key = "/library/sections/1/all?type=1", title = "电影",
                    Filter = new object[] {
                        new { filter = "genre", filterType = "string", key = "/library/sections/1/genre?type=1", title = "类型" },
                        new { filter = "year", filterType = "integer", key = "/library/sections/1/year?type=1", title = "年份" },
                        new { filter = "unwatched", filterType = "boolean", title = "已看状态" },
                        new { filter = "resolution", filterType = "string", key = "/library/sections/1/resolution?type=1", title = "分辨率" } },
                    Sort = new object[] {
                        new { key = "titleSort", descKey = "titleSort:desc", title = "标题", defaultDirection = "asc", firstCharacterKey = "firstCharacter" },
                        new { key = "addedAt", descKey = "addedAt:desc", title = "添加时间", defaultDirection = "desc" } }
                } }
                    }
                }));
            }
            foreach (var field in new[] { "genre", "year", "resolution" })
                if (path.EndsWith("/library/sections/1/" + field, StringComparison.Ordinal))
                {
                    var pairs = field switch
                    {
                        "genre" => new[] { ("7", "动画"), ("8", "剧情") },
                        "year" => new[] { ("2024", "2024"), ("2025", "2025") },
                        _ => new[] { ("1080", "1080p"), ("4k", "4K") }
                    };
                    return Reply(Json(new { MediaContainer = new { Directory = pairs.Select(pair => new { key = pair.Item1, title = pair.Item2 }).ToArray() } }));
                }
            if (path.EndsWith("/library/sections/1/firstCharacter", StringComparison.Ordinal))
            {
                AlphabetReads++;
                Require(Query(request, "type") == "1" && Query(request, "genre") == "7" && Query(request, "year") == "2025",
                    "字母索引没有保留媒体类型与当前组合筛选");
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        Directory = new[]
                        {
                            new { key = "A", title = "A", size = FirstB },
                            new { key = "B", title = "B", size = 40 - FirstB }
                        }
                    }
                }));
            }
            if (path.EndsWith("/library/sections/1/all", StringComparison.Ordinal))
            {
                ItemQueries.Add(request.RequestUri.Query);
                var start = request.Headers.TryGetValues("X-Plex-Container-Start", out var starts) ? int.Parse(starts.Single()) : 0;
                var size = request.Headers.TryGetValues("X-Plex-Container-Size", out var sizes) ? int.Parse(sizes.Single()) : 20;
                var movies = Enumerable.Range(start, Math.Max(0, Math.Min(size, 40 - start))).Select(index => new
                {
                    ratingKey = (index + 500).ToString(),
                    title = (index < FirstB ? "A" : "B") + " 影片 " + index,
                    type = "movie",
                    librarySectionID = 1,
                    thumb = "/library/metadata/500/thumb/1"
                }).ToArray();
                return Reply(Json(new { MediaContainer = new { totalSize = 40, Metadata = movies } }));
            }
            if (path.Contains("/thumb/", StringComparison.Ordinal))
                return Reply(new(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) });
            throw new InvalidOperationException("Plex筛选探针出现未登记的读取：" + path);
        }
        private static Task<HttpResponseMessage> Reply(HttpResponseMessage value) => Task.FromResult(value);
    }
}
