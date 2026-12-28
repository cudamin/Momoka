using System.Diagnostics;
using System.Net;
using Microsoft.UI.Composition;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task PerformanceSidebarLibraryNavigationAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Session.TakeRestoredViews();
        var firstLibrary = ProbeLibrary("sidebar-library-a", "匿名媒体库甲");
        var secondLibrary = ProbeLibrary("sidebar-library-b", "匿名媒体库乙");
        var gridLibrary = ProbeLibrary("sidebar-grid", "匿名海报墙");
        var libraries = new[] { firstLibrary, secondLibrary, gridLibrary };
        fixture.Settings.Ui.AnimationsEnabled = true;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in fixture.Settings.Ui.HomeRows) row.Visible = row.Key == HomeLayout.Libraries;

        var firstRead = Pending<CancellationToken>();
        var releaseFirst = Pending<bool>();
        var firstReply = Pending<bool>();
        var posters = Enumerable.Range(1, 2).Select(index => (
            Film: ProbeMovie($"sidebar-film-{index}", $"乙库电影 {index}", "sidebar-poster"),
            Requested: Pending<bool>(), Release: Pending<bool>())).ToArray();
        var secondFilms = posters.Select(poster => poster.Film).ToList();
        var posterBytes = await FixtureImageAsync();
        fixture.Transport.Reply = async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Json(new ItemsResult { Items = [.. libraries], TotalRecordCount = libraries.Length });
            var poster = posters.FirstOrDefault(entry => path.Contains($"/Items/{entry.Film.Id}/Images/Primary", StringComparison.Ordinal));
            if (poster.Film is not null)
            {
                poster.Requested.TrySetResult(true);
                await poster.Release.Task.WaitAsync(token).ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(posterBytes) };
            }
            if (!path.EndsWith("/Items", StringComparison.Ordinal)) return FakeTransport.Standard(request);
            var parentId = Query(request, "ParentId");
            if (parentId == gridLibrary.Id) return Items(30, 30, "grid-");
            if (parentId == firstLibrary.Id)
            {
                firstRead.TrySetResult(token);
                // 模拟服务端已经在处理请求，客户端取消后仍能收到迟到的旧响应。
                await releaseFirst.Task.ConfigureAwait(false);
                firstReply.TrySetResult(true);
                var firstFilm = ProbeMovie("sidebar-film-a", "甲库电影");
                return Json(new ItemsResult { Items = [firstFilm], TotalRecordCount = 1 });
            }
            return parentId == secondLibrary.Id
                ? Json(new ItemsResult { Items = secondFilms, TotalRecordCount = secondFilms.Count })
                : FakeTransport.Standard(request);
        };

        var preference = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var shell = AddProbeShell(fixture);
        var sink = new BrowseTimingSink();
        string? firstRun = null;
        string? secondRun = null;
        var animationsEnabled = false;
        var motionAtFirstSelectionReturn = false;
        var firstCanceled = false;
        var placeholderSizes = new List<object>();
        var cardsWaitingForPosters = 0;
        var firstPosterSettledIndependently = false;
        var postersArrived = 0;
        var warmWaitingPosters = 0;
        var switches = new List<object>();
        var completed = false;
        try
        {
            HomeMotion.ApplyPreference(true);
            animationsEnabled = HomeMotion.AnimationsEnabled;
            await LayoutAtClientSizeAsync(shell, 1280, 1020);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady && shell.LibraryViews.Count == libraries.Length);
            await LayoutAsync(shell);
            Require(!firstRead.Task.IsCompleted, "打开侧栏前已发出甲库列表请求，无法观察点击后的加载");

            var sidebar = Get<NavigationView>(shell, "Sidebar");
            NavigationViewItem FindLibrary(EmbyItem library)
            {
                var tag = HomeLayout.LibraryKey(shell.LibraryViews.Single(view => view.Id == library.Id));
                return sidebar.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, tag));
            }

            var firstItem = FindLibrary(firstLibrary);
            var secondItem = FindLibrary(secondLibrary);
            NavigationTiming.Start(new NavigationTimingRecorder(sink));
            firstRun = SelectLibrary(firstItem);
            motionAtFirstSelectionReturn = sink.Has(firstRun, "browse-motion-start");
            var firstToken = await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await UntilAsync(() => sink.Has(firstRun, "browse-first-frame"));
            AssertStages(firstRun);
            Require(!animationsEnabled || motionAtFirstSelectionReturn, "侧栏选择返回时页面动画尚未启动");
            var firstPage = shell.Pages.Content as LibraryPage ?? throw new InvalidOperationException("侧栏没有打开甲库");
            Require(firstPage.HeadingText == firstLibrary.Name && firstPage.ViewModel.Cards.Count == 0
                && !firstPage.IsReady && !firstReply.Task.IsCompleted
                && ReferenceEquals(sidebar.SelectedItem, firstItem), "甲库响应挂起时侧栏没有切到正确的库页");
            Require(Get<object?>(firstPage, "SourceTabs") is null, "普通库提前创建了搜索来源栏");
            Require(firstPage.FindName("LibraryBusyBar") is null, "甲库等待列表时仍显示顶部进度条");
            var firstPlaceholders = Get<FrameworkElement>(firstPage, "LibraryLoadingPosters");
            var viewport = Get<ScrollViewer>(firstPage, "TableScroll");
            var tall = await MeasurePlaceholdersAsync("宽高", 1280, 1020);
            Require(tall.Rows > 1 && tall.Columns > 1, "甲库等待列表时占位封面没有铺到首屏的多行");
            await SaveProbeScreenAsync("sidebar-library-loading-screen.png");
            ResizeProbeClient(1280, 580);
            var shortWindow = await MeasurePlaceholdersAsync("宽矮", 1280, 580);
            Require(shortWindow.Rows < tall.Rows && shortWindow.Columns == tall.Columns, "占位行数没有随视口高度调整");
            ResizeProbeClient(860, 1020);
            var narrow = await MeasurePlaceholdersAsync("窄高", 860, 1020);
            Require(narrow.Columns < tall.Columns && narrow.Rows > 1, "占位列数没有随视口宽度调整");
            HomeMotion.ApplyPreference(false);
            Require(firstPlaceholders.Visibility == Visibility.Visible
                && Descendants(firstPlaceholders).OfType<Shimmer>()
                    .All(shimmer => shimmer.IsActive && ElementCompositionPreview.GetElementChildVisual(shimmer) is null),
                "关闭动画后静态封面占位消失或流光仍在运行");
            HomeMotion.ApplyPreference(true);
            await LayoutAtClientSizeAsync(firstPage, 1280, 800);

            secondRun = SelectLibrary(secondItem);
            firstCanceled = firstToken.IsCancellationRequested;
            Require(firstCanceled, "切换到乙库没有取消甲库列表请求");
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true });
            AssertStages(secondRun);
            await Task.WhenAll(posters.Select(poster => poster.Requested.Task)).WaitAsync(TimeSpan.FromSeconds(3));

            releaseFirst.TrySetResult(true);
            await firstReply.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await LayoutAsync(shell);
            var secondPage = (LibraryPage)shell.Pages.Content;
            var secondPlaceholders = Get<FrameworkElement>(secondPage, "LibraryLoadingPosters");
            Require(secondPlaceholders.Visibility == Visibility.Collapsed && !Descendants(secondPlaceholders).OfType<Shimmer>().Any(),
                "乙库列表回来后仍显示临时占位封面");
            var secondTitle = Get<TextBlock>(secondPage, "LibraryTitle");
            var appTitle = Get<TextBlock>(shell, "AppTitleLabel");
            Require(ReferenceEquals(sidebar.SelectedItem, secondItem) && Equals(shell.CurrentTag, secondItem.Tag)
                && secondPage.ViewModel.IsLibraryDetailPage
                && secondTitle.Text == secondLibrary.Name && secondTitle.Visibility == Visibility.Collapsed
                && appTitle.Text == secondLibrary.Name && appTitle.Visibility == Visibility.Visible
                && secondPage.ViewModel.Cards.Select(card => card.Item.Id).SequenceEqual(secondFilms.Select(film => film.Id)),
                "甲库的迟到响应覆盖了乙库标题、选中项或列表，或标题栏未换成库名／页内仍重复库名");

            var shownCards = secondFilms.Select(film =>
            {
                var card = Descendants(secondPage).OfType<PosterCard>()
                    .First(card => card.Card?.Item.Id == film.Id && card.ActualHeight > 0);
                return (Card: card, Shimmer: Descendants(card).OfType<Shimmer>().Single());
            }).ToArray();
            cardsWaitingForPosters = shownCards.Count(CardHasPendingPoster);
            Require(cardsWaitingForPosters == secondFilms.Count, "乙库没有按返回的条目逐张显示待图流光");
            posters[0].Release.TrySetResult(true);
            await UntilAsync(() => CardHasSettledPoster(shownCards[0]));
            firstPosterSettledIndependently = CardHasPendingPoster(shownCards[1]) && !posters[1].Release.Task.IsCompleted;
            Require(firstPosterSettledIndependently, "第一张封面到达后仍在等图的第二张也停止了流光");
            posters[1].Release.TrySetResult(true);
            await UntilAsync(() => shownCards.All(CardHasSettledPoster));
            postersArrived = shownCards.Length;

            // 保留真实列表快照，从侧栏再次打开全新的页控件，观察快照回填前的首帧。
            shell.Pages.CacheSize = 0;
            SelectSidebarItem(Get<NavigationViewItem>(shell, "SidebarHome"));
            await UntilAsync(() => shell.Pages.Content is HomePage);
            await LayoutAsync((FrameworkElement)shell.Pages.Content);
            Require(Get<TextBlock>(shell, "AppTitleLabel").Text == "Momoka", "离开媒体库回主页后标题栏没有恢复应用名");
            var warmFirstFrame = Pending<int>();
            void MeasureWarmFirstFrame(object? sender, object args)
            {
                if (shell.Pages.Content is not LibraryPage { IsLoaded: true } page || page.HeadingText != secondLibrary.Name) return;
                var panel = Get<FrameworkElement>(page, "LibraryLoadingPosters");
                warmFirstFrame.TrySetResult(panel.Visibility == Visibility.Visible && page.ViewModel.Cards.Count == 0
                    ? Descendants(panel).OfType<Shimmer>().Count(shimmer => shimmer.IsActive && shimmer.ActualHeight > 0)
                    : 0);
            }

            CompositionTarget.Rendering += MeasureWarmFirstFrame;
            try
            {
                var warmRun = SelectLibrary(FindLibrary(secondLibrary));
                warmWaitingPosters = await warmFirstFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Require(warmWaitingPosters == secondFilms.Count, "暖库首帧的占位数没有跟随上一次准确的条目数");
                await UntilAsync(() => sink.Has(warmRun, "snapshot-hit"));
            }
            finally { CompositionTarget.Rendering -= MeasureWarmFirstFrame; }

            // 固定 1280×800、30 张无网络图片的卡。沿用上面的零页面缓存，分开记录首次和快照回填。
            for (var visit = 0; visit < 7; visit++)
            {
                SelectSidebarItem(Get<NavigationViewItem>(shell, "SidebarHome"));
                await UntilAsync(() => shell.Pages.Content is HomePage { IsLoaded: true });
                await Task.Delay(300);
                var item = FindLibrary(gridLibrary);
                var frames = new List<double>();
                var ready = Pending<bool>();
                var firstCardMs = 0d;
                var pauseStart = GC.GetTotalPauseDuration();
                var allocationStart = GC.GetAllocatedBytesForCurrentThread();
                var fullCollections = GC.CollectionCount(2);
                ItemsView? wall = null;
                var start = Stopwatch.GetTimestamp();
                string? run = null;
                string? failure = null;
                void Rendering(object? sender, object args)
                {
                    if (shell.Pages.Content is not LibraryPage { IsLoaded: true } page) return;
                    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    frames.Add(ms);
                    if (firstCardMs == 0 && page.ViewModel.Cards.Count == 30 && wall is not null
                        && wall.TryGetItemIndex(0, 0, out var index) && index == 0) firstCardMs = ms;
                    if (ms - frames[0] >= 230 && firstCardMs > 0) ready.TrySetResult(true);
                }

                CompositionTarget.Rendering += Rendering;
                using var deadline = new CancellationTokenSource();
                try
                {
                    start = Stopwatch.GetTimestamp();
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    var selectedRun = SelectLibrary(item);
                    run = selectedRun;
                    wall = Get<ItemsView>(shell.Pages.Content, "CardWall");
                    await ready.Task.WaitAsync(deadline.Token);
                    AssertStages(selectedRun);
                    var page = (LibraryPage)shell.Pages.Content;
                    await UntilAsync(() => shell.Pages.Opacity == 1);
                    Require(page.HeadingText == gridLibrary.Name && page.FirstItem?.Id == "grid-0"
                        && ReferenceEquals(sidebar.SelectedItem, item), "连续切库后标题、首卡或选中项不正确");
                }
                catch (Exception error)
                {
                    failure = error.GetType().Name + ": " + error.Message;
                    throw;
                }
                finally
                {
                    CompositionTarget.Rendering -= Rendering;
                    var samples = run is null ? Array.Empty<NavigationTimingEvent>()
                        : sink.Snapshot().Where(entry => entry.RunId == run).ToArray();
                    double? Stage(string name) => samples.Where(entry => entry.Stage == name)
                        .Select(entry => (double?)entry.ElapsedMs).FirstOrDefault();
                    var firstCard = Stage("library-first-card");
                    var reload = Stage("reload-start");
                    var ctor = Stage("page-ctor-begin");
                    var init = Stage("init-end");
                    switches.Add(new
                    {
                        visit,
                        run,
                        snapshot = run is not null && sink.Has(run, "snapshot-hit"),
                        waitCompleted = ready.Task.IsCompletedSuccessfully,
                        failure,
                        clickToFirstFrameMs = frames.Count > 0 ? frames[0] : (double?)null,
                        clickToFirstCardMs = firstCardMs > 0 ? firstCardMs : (double?)null,
                        firstFrameMs = frames.Count > 0 ? frames[0] : (double?)null,
                        firstCardMs = firstCardMs > 0 ? firstCardMs : (double?)null,
                        maxGapMs = failure is null ? PerformanceProbeRules.SwitchFrameGap(frames, firstCardMs) : (double?)null,
                        totalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                        clickTimeoutMs = 3000,
                        frames,
                        initMs = ctor is double ctorMs && init is double initMs ? initMs - ctorMs : (double?)null,
                        reloadToCardMs = firstCard is double cardMs && reload is double reloadMs
                            ? cardMs - reloadMs : (double?)null,
                        gcPauseMs = (GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds,
                        gen2Collections = GC.CollectionCount(2) - fullCollections,
                        uiAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocationStart,
                        stages = samples
                    });
                }
                var completedStages = sink.Snapshot().Where(entry => entry.RunId == run).ToArray();
                var completedCard = completedStages.FirstOrDefault(entry => entry.Stage == "library-first-card");
                var completedReload = completedStages.FirstOrDefault(entry => entry.Stage == "reload-start");
                Require(frames.Count >= 2
                    && completedStages.Any(entry => entry.Stage == "library-first-card")
                    && completedStages.Any(entry => entry.Stage == "reload-start")
                    && completedCard.ElapsedMs > completedReload.ElapsedMs,
                    "侧栏切库计时缺少渲染间隔或首卡进入布局早于加载");
            }
            await SaveProbeScreenAsync("sidebar-grid-settled-screen.png");

            // 主页「最近添加 · 库名」牌子与库卡片共用 TryOpenLibrary；从这里进乙库，标题栏同样换成库名，
            // 页内标题行收起；回主页后换回应用名。先于海报图层检查执行，避免无关的悬停回归挡住本次标题栏断言。
            SelectSidebarItem(Get<NavigationViewItem>(shell, "SidebarHome"));
            await UntilAsync(() => shell.Pages.Content is HomePage { IsLoaded: true });
            Require(shell.TryOpenLibrary(secondLibrary.Id, null), "从主页无法重新打开乙库");
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true } && shell.Pages.Opacity == 1);
            await LayoutAsync(shell);
            var recentPage = (LibraryPage)shell.Pages.Content;
            Require(recentPage.ViewModel.IsLibraryDetailPage
                && Get<TextBlock>(recentPage, "LibraryTitle").Visibility == Visibility.Collapsed
                && Get<TextBlock>(shell, "AppTitleLabel").Text == secondLibrary.Name,
                "从主页「最近添加」牌子进入媒体库后，标题栏没有换成库名或页内仍重复库名");
            SelectSidebarItem(Get<NavigationViewItem>(shell, "SidebarHome"));
            await UntilAsync(() => shell.Pages.Content is HomePage { IsLoaded: true });
            await LayoutAsync(shell);
            Require(Get<TextBlock>(shell, "AppTitleLabel").Text == "Momoka", "从媒体库返回主页后标题栏没有恢复应用名");

            await CheckPosterLayersAsync(fixture, posterBytes);

            Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "侧栏切库探针发生播放或服务写入");
            completed = true;

            async Task<(int Columns, int Rows)> MeasurePlaceholdersAsync(string window, int width, int height)
            {
                // SetWindowPos 返回时 XAML 岛可能仍是上一次的尺寸。布局非零不足以证明已经切到目标视口。
                await UntilAsync(() => Math.Abs(_root.ActualWidth - width) < 1 && Math.Abs(_root.ActualHeight - height) < 1);
                await LayoutAsync(firstPage);
                var shimmers = Descendants(firstPlaceholders).OfType<Shimmer>().ToArray();
                Require(firstPlaceholders.Visibility == Visibility.Visible && shimmers.Length > 0
                    && (!firstPlaceholders.IsHitTestVisible || firstPlaceholders.Parent is UIElement { IsHitTestVisible: false })
                    && shimmers.All(shimmer => shimmer is { IsActive: true, ActualWidth: > 0, ActualHeight: > 0 }
                        && HasExpectedShimmerVisual(shimmer)), $"甲库等待列表时没有按动画设置显示占位封面（{window}）");
                var positions = shimmers.Select(shimmer => shimmer.TransformToVisual(viewport).TransformPoint(default)).ToArray();
                Require(positions.All(point => point.X >= -1 && point.X < viewport.ActualWidth
                    && point.Y >= -1 && point.Y < viewport.ActualHeight), $"首屏占位封面摆到了视口外（{window}）");
                var columns = positions.Select(point => Math.Round(point.X, 1)).Distinct().Count();
                var rows = positions.Select(point => Math.Round(point.Y, 1)).Distinct().Count();
                placeholderSizes.Add(new { window, viewport.ActualWidth, viewport.ActualHeight, columns, rows, count = shimmers.Length });
                return (columns, rows);
            }

            string SelectLibrary(NavigationViewItem item)
            {
                var before = sink.Snapshot().Count(IsSidebarClick);
                // 基线没有侧栏专用 click 标记时，仍可从同一控件入口读取旧导航时序。
                var baselineRun = NavigationTiming.Click("probe-sidebar-library")!;
                SelectSidebarItem(item);
                var clicks = sink.Snapshot().Where(IsSidebarClick).ToArray();
                var run = clicks.Length > before ? clicks[^1].RunId : baselineRun.RunId;
                Require(clicks.Length <= before + 1, "侧栏一次选择启动了多次切库");
                return run;
            }

            void AssertStages(string run)
            {
                var entries = sink.Snapshot().Where(entry => entry.RunId == run).ToArray();
                var stages = entries.Select(entry => entry.Stage).ToArray();
                var first = Array.IndexOf(stages, "browse-first-frame");
                var reload = Array.IndexOf(stages, "reload-start");
                Require(first >= 0 && first < reload, "库页首帧之前已开始加载列表：" + string.Join(',', stages));
                var motion = Array.IndexOf(stages, "browse-motion-start");
                var attach = Array.IndexOf(stages, "attach-begin");
                Require(animationsEnabled ? motion >= 0 && motion < attach : motion < 0,
                    "侧栏切库动画与页面初始化的顺序错误：" + string.Join(',', stages));
                Require(entries.Any(IsSidebarClick), "侧栏切库阶段没有使用实际点击的计时记录");
            }
        }
        finally
        {
            try
            {
                await WritePerformanceEvidenceAsync("sidebar-library-navigation.json", new
                {
                    completed,
                    animationsEnabled,
                    motionAtFirstSelectionReturn,
                    firstRun,
                    secondRun,
                    firstCanceled,
                    firstResponseReturned = firstReply.Task.IsCompleted,
                    placeholderSizes,
                    cardsWaitingForPosters,
                    firstPosterSettledIndependently,
                    postersArrived,
                    warmWaitingPosters,
                    switches,
                    events = sink.Snapshot()
                });
            }
            finally
            {
                Call(shell, "StopMoviePilotMonitoring");
                RemoveProbeShell(shell);
                releaseFirst.TrySetResult(true);
                foreach (var poster in posters) poster.Release.TrySetResult(true);
                NavigationTiming.Stop();
                HomeMotion.ApplyPreference(preference, gpu);
            }
        }

        static bool IsSidebarClick(NavigationTimingEvent entry) => entry.Scenario == "sidebar-library" && entry.Stage == "click";
        bool CardHasPendingPoster((PosterCard Card, Shimmer Shimmer) item) =>
            item.Card.Card is { ImagePending: true, Poster: null } && item.Shimmer.IsActive && HasExpectedShimmerVisual(item.Shimmer);
        static bool CardHasSettledPoster((PosterCard Card, Shimmer Shimmer) item) =>
            item.Card.Card is { Poster: not null, ImagePending: false } && !item.Shimmer.IsActive
            && ElementCompositionPreview.GetElementChildVisual(item.Shimmer) is null;

        bool HasExpectedShimmerVisual(Shimmer shimmer)
        {
            var visual = ElementCompositionPreview.GetElementChildVisual(shimmer);
            return HomeMotion.DecorativeAnimationsEnabled ? visual is SpriteVisual { Size.X: > 0, Size.Y: > 0 } : visual is null;
        }
    }

    private async Task CheckPosterLayersAsync(Fixture fixture, byte[] picture)
    {
        fixture.Transport.Reply = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.Contains("/Images/", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(picture) }
            : FakeTransport.Standard(request));
        CardItem Item(string id, string type, int tiles = 0, bool wide = false) => new(new EmbyItem
        {
            Id = id,
            Name = id,
            Type = type,
            PosterPaths = [.. Enumerable.Range(0, tiles).Select(index => $"tile-{index}")],
            ImageTags = new() { [EmbyImageStore.Primary] = "picture" }
        }, fixture.Images, 170, fnNasWide: wide);
        var poster = new PosterCard { Card = Item("ordinary", EmbyItemType.Movie), IsHitTestVisible = false };
        var host = new Button { Content = poster, IsHitTestVisible = false };
        var exit = new Button { Content = "移出焦点", IsHitTestVisible = false };
        var surface = new StackPanel();
        surface.Children.Add(exit);
        surface.Children.Add(host);
        _root.Children.Add(surface);
        try
        {
            var main = poster.ConnectedPoster;
            Image[] Extras() => Descendants(poster).OfType<Image>().Where(image => image.Name is "FnNasPosterBackground"
                || image.Name.StartsWith("FolderPoster", StringComparison.Ordinal)
                || image.Name.StartsWith("LibraryPoster", StringComparison.Ordinal)).ToArray();
            await LayoutAsync(poster);
            await UntilAsync(() => main.Source is not null);
            Require(Extras().Length == 0, "普通卡创建了隐藏横幅或拼图");
            var watch = Get<HoverWatch>(poster, "_watch");
            bool Moving() => Get<FeedbackMotion?>(poster, "_motion")?.Current is not null;
            Require(exit.Focus(FocusState.Keyboard), "无法移出卡片焦点");
            await UntilAsync(() => !Moving());
            watch.Leave();
            Require(!Moving() && Get<Grid?>(poster, "Hover") is null, "静止卡片提前创建操作层或空动画");
            watch.Enter();
            var hover = Get<Grid>(poster, "Hover");
            Require(Get<Button>(poster, "PlayButton") is not null && Get<Button>(poster, "MoreButton") is not null,
                "首次悬停没有同步创建操作按钮");
            Require(hover.IsHitTestVisible && hover.Visibility == Visibility.Visible && Moving() == HomeMotion.AnimationsEnabled,
                "悬停进入未遵循动画设置或操作层不可用");
            if (HomeMotion.AnimationsEnabled)
            {
                var feedback = Get<FeedbackMotion>(poster, "_motion");
                var first = feedback.Current!;
                first.Pause();
                first.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(55));
                await UntilAsync(() => hover.Opacity is > 0 and < 1);
                var middle = hover.Opacity;
                Call(poster, "AnimateCard");
                Require(ReferenceEquals(first, feedback.Current) && Get<CompositeTransform>(poster, "CardMotion").ScaleX == 1,
                    "重复悬停重启了操作层或缩放了整卡");
                watch.Leave();
                var reverse = feedback.Current ?? throw new InvalidOperationException("操作层没有从半途反向");
                reverse.Pause();
                reverse.SeekAlignedToLastTick(TimeSpan.Zero);
                await UntilAsync(() => Math.Abs(hover.Opacity - middle) < .001);
                Require(!hover.IsHitTestVisible, "收起中仍命中透明的海报操作层");
                var saved = HomeMotion.PreferenceLevel;
                var savedGpu = HomeMotion.GpuPreferenceEnabled;
                try
                {
                    HomeMotion.ApplyPreference(false);
                    Require(!Moving() && hover.Visibility == Visibility.Collapsed && hover.Opacity == 0,
                        "关动画后遮罩未立即落到收起态");
                }
                finally { HomeMotion.ApplyPreference(saved, savedGpu); }
            }
            else watch.Leave();
            await UntilAsync(() => !Moving() && hover.Visibility == Visibility.Collapsed && !hover.IsHitTestVisible);
            Require(host.Focus(FocusState.Keyboard), "无法聚焦海报宿主");
            await UntilAsync(() => !Moving() && hover.Visibility == Visibility.Visible && hover.Opacity == 1);
            // 键盘已聚焦，悬停计时到点：2026-12-18 用户令移除封面放大动画后，悬停不再改变卡片或封面尺寸，
            // 只保留操作层遮罩。模拟资料补读晚于动画完成后，预览再次请求同一个目标。
            var dwell = Get<PosterHoverDwell>(poster, "_hoverDwell");
            Require(dwell.Observe(0, 0, 0) && dwell.TryComplete(PosterHoverDwell.DelayMs), "未进入封面悬停状态");
            Call(poster, "AnimateCard");
            await UntilAsync(() => !Moving());
            var lift = Get<CompositeTransform>(poster, "CardMotion");
            var shown = main.TransformToVisual(host).TransformBounds(new(0, 0, main.ActualWidth, main.ActualHeight));
            Require((float)lift.ScaleX == 1f && (float)lift.ScaleY == 1f
                && main.RenderTransform is null or MatrixTransform { Matrix.IsIdentity: true }
                && main.ActualWidth > 0 && main.ActualHeight > 0
                && Math.Abs(shown.Width - main.ActualWidth) < 0.01 && Math.Abs(shown.Height - main.ActualHeight) < 0.01,
                $"悬停后的媒体库封面尺寸错误：{main.ActualWidth}×{main.ActualHeight} → {shown.Width}×{shown.Height}");
            Call(poster, "AnimateCard");
            Require(!Moving(), "悬停已经落定，重复请求仍创建空动画");
            dwell.Reset();
            Call(poster, "AnimateCard");
            Require(!Moving() && (float)lift.ScaleX == 1f && (float)lift.ScaleY == 1f,
                "悬停状态重复请求仍触发缩放动画");
            Require(!hover.IsHitTestVisible && exit.Focus(FocusState.Keyboard), "键盘焦点改变了指针命中或无法移出");
            await UntilAsync(() => !Moving() && hover.Visibility == Visibility.Collapsed);

            if (HomeMotion.AnimationsEnabled)
            {
                using var removal = poster.BeginRemoval();
                using var repeated = poster.BeginRemoval();
                Require(ReferenceEquals(removal.Completion, repeated.Completion), "重复离场丢失前一次等待");
                removal.Dispose();
                var motion = Get<FeedbackMotion>(poster, "_motion");
                var leaving = motion.Current;
                watch.Enter();
                Require(ReferenceEquals(leaving, motion.Current) && !hover.IsHitTestVisible, "悬停夺走了离场时钟");
                var saved = HomeMotion.PreferenceLevel;
                var savedGpu = HomeMotion.GpuPreferenceEnabled;
                try
                {
                    HomeMotion.ApplyPreference(false);
                    Require(repeated.Completion.IsCompletedSuccessfully && !Moving() && Get<Grid>(poster, "Root").Opacity == 0,
                        "关闭动画后移除仍等待或闪回完整卡");
                }
                finally
                {
                    watch.Leave();
                    repeated.Dispose();
                    HomeMotion.ApplyPreference(saved, savedGpu);
                }
                Require(Get<Grid>(poster, "Root").Opacity == 1 && lift.ScaleX == 1 && lift.TranslateY == 0,
                    "移除后容器没有恢复初始姿态");
                Require(!host.IsHitTestVisible, "移除后错误启用了禁用的宿主");
                host.IsHitTestVisible = true;
                using var shared = poster.BeginRemoval();
                var sharedClock = motion.Current!;
                sharedClock.Pause();
                using (var stop = new CancellationTokenSource())
                {
                    var pending = new ResumeRemoval(surface, [poster.Card!], () => [poster]).LeaveAsync(poster.Card!, stop.Token);
                    Require(!pending.IsCompleted, "续播核对没有复用离场");
                    stop.Cancel();
                    await pending;
                }
                Require(!shared.Completion.IsCompleted && ReferenceEquals(sharedClock, motion.Current) && !host.IsHitTestVisible,
                    "取消续播核对不应中断仍在等待的删除离场");
                shared.Dispose();
                Require(shared.Completion.IsCompletedSuccessfully && host.IsHitTestVisible, "最后一个删除等待者没有释放宿主");
                using var stale = poster.BeginRemoval();
                Require(!host.IsHitTestVisible && poster.IsRemoving, "移除期间外层仍可命中");
                poster.Card = Item("recycled", EmbyItemType.Movie);
                Require(stale.Completion.IsCompletedSuccessfully && host.IsHitTestVisible, "回收时没有唤醒旧离场的等待者或恢复命中");
                using var next = poster.BeginRemoval();
                stale.Dispose();
                Require(!next.Completion.IsCompleted && Moving() && !host.IsHitTestVisible, "旧离场收尾干扰了新卡片的离场或命中");
                next.Dispose();
                Require(next.Completion.IsCompletedSuccessfully && host.IsHitTestVisible && !poster.IsRemoving && !Moving() && Get<Grid>(poster, "Root").Opacity == 1,
                    "复用后的离场没有正常复位");
            }
            // 同一容器清空再绑定时不会重新触发 Loaded。空档不接输入，下一张要能立即接住悬停。
            var session = Get<CoverHoverSession>(poster, "_hover");
            var wasHitTestVisible = host.IsHitTestVisible;
            using (var interrupted = poster.BeginRemoval())
            {
                poster.Card = null;
                Require(interrupted.Completion.IsCompletedSuccessfully && !session.IsAttached && !poster.IsRemoving
                    && host.IsHitTestVisible == wasHitTestVisible, "空卡仍接收输入或离场没有结束");
                poster.Card = Item("after-clear", EmbyItemType.Movie);
                try
                {
                    watch.Enter();
                    Require(session.IsAttached && session.Hovered && hover.IsHitTestVisible && lift.ScaleX == 1 && lift.ScaleY == 1,
                        "离场期间清空再绑定后新卡不能悬停，或整张封面被放大");
                }
                finally { watch.Leave(); }
            }
            Require(!session.Hovered && !hover.IsHitTestVisible, "换卡后移出仍有操作层拦截输入");
            Grid? firstFolder = null;
            foreach (var card in new[] { Item("folder", EmbyItemType.Folder, 4), Item("library", EmbyItemType.CollectionFolder, 3),
                Item("wide", EmbyItemType.Movie, wide: true), Item("folder-again", EmbyItemType.Folder, 4) })
            {
                poster.Card = card;
                await LayoutAsync(poster);
                var layerName = card.FolderCollage ? "FolderTiles" : card.LibraryWall ? "LibraryTiles" : "WideBackground";
                var active = Get<Grid>(poster, layerName);
                Require(active.Visibility == Visibility.Visible, "换卡后专用图层未显示");
                if (card.FolderCollage)
                {
                    firstFolder ??= active;
                    Require(ReferenceEquals(firstFolder, active), "回收时重复创建文件夹拼图");
                }
                var tiles = Descendants(active).OfType<Image>().ToArray();
                Require(tiles.Length == (card.FolderCollage ? 4 : card.LibraryWall ? 3 : 1), "换卡后专用封面数量不符");
                Require(Extras().Except(tiles).All(tile => tile.Source is null), "不可见图层仍持有封面");
                await UntilAsync(() => tiles.All(tile => tile.Source is not null && tile.ActualWidth > 0 && tile.ActualHeight > 0));
                if (card.FnNasWide)
                {
                    await UntilAsync(() => Math.Abs(tiles.Single().Opacity - 0.55) < 0.001);
                    Require(ReferenceEquals(tiles.Single().Source, main.Source), "横幅背景未跟随主图");
                }
                else Require(tiles.All(tile => tile.Name.StartsWith(card.LibraryWall ? "LibraryPoster" : "FolderPoster", StringComparison.Ordinal)),
                    "文件夹和库卡混用了拼图层");
            }
            poster.Card = Item("ordinary-again", EmbyItemType.Movie);
            await LayoutAsync(poster);
            await UntilAsync(() => main.Source is not null);
            Require(new[] { "FolderTiles", "LibraryTiles", "WideBackground" }.All(name => Get<Grid>(poster, name).Visibility == Visibility.Collapsed)
                && Extras().All(tile => tile.Source is null) && ReferenceEquals(main, poster.ConnectedPoster)
                && ReferenceEquals(main.Source, poster.Card.Poster), "回收为普通卡后专用封面未清空或丢失主图");
            Require(ReferenceEquals(hover, Get<Grid>(poster, "Hover")) && hover.Visibility == Visibility.Collapsed
                && !hover.IsHitTestVisible, "换卡后重复创建操作层或残留命中");
            var keyboardCard = new PosterCard { Card = Item("keyboard", EmbyItemType.Movie) };
            var focusWatch = Get<FocusWatch>(poster, "_focus");
            Call(poster, "OnUnloaded", poster, new RoutedEventArgs());
            Require(focusWatch.Probe() && main.Source is not null, "迟到的离树通知切断了在屏卡片的图片或焦点");
            host.Content = keyboardCard;
            await LayoutAsync(keyboardCard);
            await UntilAsync(() => focusWatch.HostControl is null);
            Require(Get<Grid?>(keyboardCard, "Hover") is null && host.Focus(FocusState.Keyboard), "新卡未通过键盘首次聚焦");
            await UntilAsync(() => Get<Grid?>(keyboardCard, "Hover") is { Visibility: Visibility.Visible, Opacity: 1, IsHitTestVisible: false });
            Require(exit.Focus(FocusState.Keyboard), "无法离开新卡");
            await UntilAsync(() => Get<Grid>(keyboardCard, "Hover").Visibility == Visibility.Collapsed);
            host.Content = poster;
            await LayoutAsync(poster);
            Require(focusWatch.Probe() && host.Focus(FocusState.Keyboard), "回收重挂后未恢复焦点监听");
            await UntilAsync(() => main.Source is not null && hover.Visibility == Visibility.Visible && hover.Opacity == 1);
            Require(!hover.IsHitTestVisible && exit.Focus(FocusState.Keyboard), "重挂后焦点误启用指针或无法移走");
            await UntilAsync(() => !Moving() && hover.Visibility == Visibility.Collapsed);
        }
        finally { _root.Children.Remove(surface); }
    }
}
