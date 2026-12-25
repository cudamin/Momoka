using System.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 先证明缓存内的首页仍可用，再在单独的诊断阶段等 WinRT 与托管终结器交替清理。
    private async Task HomeRowsLifetimeAsync()
    {
        using var process = Process.GetCurrentProcess();
        ResizeProbeClient(1040, 800);
        var poster = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1280, 720);
        var pages = new List<WeakReference<object>>();
        var models = new List<WeakReference<object>>();
        var templates = new List<WeakReference<object>>();
        var shelves = new List<WeakReference<object>>();
        var cards = new List<WeakReference<object>>();
        var readings = new List<object>();
        var attached = 0;
        var returns = 0;
        var details = new List<object>();
        var subscriptions = 0;
        var boundRows = 0;
        var errors = new List<string>();
        var expected = Enumerable.Range(0, 4).SelectMany(i => new[] { $"life-slide-{i}", $"life-slide-{i}" }).ToArray();
        for (var visit = 0; visit < 12; visit++)
        {
            try { await VisitAsync(visit); }
            catch (Exception e)
            {
                errors.Add($"{visit}: {e.GetType().Name} {e.Message}");
                await SaveAsync();
                throw;
            }
        }
        var next = AddProbeFrame();
        try
        {
            var button = new Button { Content = "下一页" };
            next.Content = button;
            await LayoutAsync(button);
            await UntilAsync(() => button.IsLoaded);
            Require(button.Focus(FocusState.Programmatic), "不能将焦点交给新页");
            for (var round = 1; round <= 6; round++)
            {
                await Task.Delay(500);
                var pause = GC.GetTotalPauseDuration();
                await CollectAsync();
                process.Refresh();
                readings.Add(new
                {
                    round,
                    pages = Alive(pages),
                    models = Alive(models),
                    selectors = Alive(templates),
                    repeaters = Alive(shelves),
                    cards = Alive(cards),
                    managed = GC.GetTotalMemory(false),
                    alive = Enumerable.Range(0, pages.Count).Where(i => pages[i].TryGetTarget(out _)).ToArray(),
                    selectorIds = Enumerable.Range(0, templates.Count).Where(i => templates[i].TryGetTarget(out _)).ToArray(),
                    pauseMs = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds,
                    privateBytes = process.PrivateMemorySize64
                });
            }
            await SaveAsync();
            Require(errors.Count == 0 && returns == 3 && subscriptions == 4 && boundRows == 12, $"首页内容或位置变化 {string.Join(", ", errors)}");
            Require(attached == 0 && Alive(pages) + Alive(models) + Alive(templates) + Alive(shelves) + Alive(cards) == 0,
                $"淘汰后仍接源 {attached}，主页 {Alive(pages)}，模型 {Alive(models)}，选择器 {Alive(templates)}，货架 {Alive(shelves)}，卡片 {Alive(cards)}");
        }
        finally { ClearAndRemoveProbeFrame(next, null); }

        Task SaveAsync() => WritePerformanceEvidenceAsync("home-lifetime.json", new
        {
            forcedGc = true,
            realNetwork = false,
            visits = pages.Count,
            returns,
            subscriptions,
            boundRows,
            attached,
            details,
            errors,
            readings
        });

        static int Alive(List<WeakReference<object>> targets) => targets.Count(item => item.TryGetTarget(out _));
        static Task CollectAsync() => Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); });

        async Task VisitAsync(int visit)
        {
            var scenario = visit % 4;
            var withSubscriptions = visit >= 8;
            using var fixture = await CreateFixture(withSubscriptions ? new SubscriptionProbeServer { Poster = poster } : null)
                .SelectDefaultAsync();
            var directory = HomePosterLibraries(fixture, "life-home-", 2);
            fixture.Settings.AggregateMode = false;
            var ui = fixture.Settings.Ui;
            ui.ShowHomeBanner = true;
            ui.CarouselLayout = CarouselLayout.Full;
            ui.CarouselCount = 4;
            ui.HomeLibraryPlacement = (visit + visit / 4) % 2 == 0 ? HomeLibraryPlacement.OnCarousel : HomeLibraryPlacement.BelowCarousel;
            ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, directory));
            var replies = HomeReplies(path => path.Contains("Backdrop", StringComparison.Ordinal) ? backdrop : poster,
                latest: HomeMovies("life-slide-", 4), resume: [], views: directory);
            // 非聚合首页还要读取接下来看，空页也必须返回分页对象，裸数组会触发失败后的重建。
            fixture.Transport.Reply = (request, token) => request.RequestUri!.AbsolutePath.EndsWith("/Shows/NextUp", StringComparison.Ordinal)
                ? Task.FromResult(Items(0, 0)) : replies(request, token);
            if (withSubscriptions) await ConnectMoviePilotAsync(fixture);
            var frame = AddProbeFrame();
            frame.CacheSize = scenario == 0 ? 0 : 2;
            try
            {
                var home = NavigateProbeHome(frame, fixture, directory, "匿名主页导航失败");
                var repeater = Get<ItemsRepeater>(home, "ShelfRepeater");
                await UntilAsync(() => home.IsLoaded && home.IsReady && home.HomeRows.OfType<CardShelf>().Count() >= 2
                    && (!withSubscriptions || home.HomeRows.OfType<MoviePilotHomeRow>().Count() == 2));
                await LayoutAsync(home);
                Require(!home.ViewModel.NoticeOpen && Get<string?>(home.ViewModel, "_retainedFingerprint") is not null,
                    $"匿名首页加载失败，无法验证暖返回 {home.ViewModel.NoticeTitle}");
                // 离屏的横向货架允许只实现少量容器。把两排影片真正卷入视口后再核对全部八张海报。
                var scroll = Get<ScrollView>(home, "Scroller");
                var movies = home.HomeRows.OfType<CardShelf>().Where(row => row.Cards.Count == 4).ToArray();
                Require(movies.Length == 2, "两个库应各有一排最近添加");
                var lastRow = repeater.TryGetElement(home.HomeRows.IndexOf(movies[^1])) as FrameworkElement
                    ?? throw new InvalidOperationException("末排没有完成布局");
                await ScrollProbeAsync(scroll, 120);
                var bottom = lastRow.TransformToVisual(scroll).TransformPoint(new(0, lastRow.ActualHeight)).Y;
                await ScrollProbeAsync(scroll, scroll.VerticalOffset + Math.Max(0, bottom - scroll.ViewportHeight + 8));
                var first = await ReadAsync("initial");
                var card = first.First().Control;
                pages.Add(new(home));
                models.Add(new(home.ViewModel));
                templates.Add(new(repeater.ItemTemplate));
                shelves.Add(new(repeater));
                cards.Add(new(card));
                if (withSubscriptions)
                {
                    await CollectAsync();
                    await CheckSubscriptionsAsync("initial");
                    subscriptions++;
                }
                var unloaded = 0;
                void OnUnload(object sender, RoutedEventArgs args) => unloaded++;
                home.Unloaded += OnUnload;
                if (scenario >= 2)
                {
                    var offset = scroll.VerticalOffset;
                    Require(offset > 1, "未滚动到可验证的位置");
                    var original = first;
                    var priorRows = home.HomeRows.ToArray();
                    await LeaveAsync(1);
                    Require(ReferenceEquals(repeater.ItemsSource, home.HomeRows), "缓存中提前断开了首页货架");
                    if (scenario == 3)
                    {
                        await CollectAsync();
                        frame.GoBack(new SuppressNavigationTransitionInfo());
                        await LayoutAsync(home);
                        Require(ReferenceEquals(frame.Content, home), "热返回重建了首页");
                        await UntilAsync(() => home.IsLoaded && Math.Abs(scroll.VerticalOffset - offset) < 1);
                        var current = await ReadAsync("returned");
                        if (withSubscriptions) await CheckSubscriptionsAsync("returned");
                        frame.CacheSize = 0;
                        frame.CacheSize = 2;
                        await LayoutAsync(home);
                        var after = await ReadAsync("active");
                        if (withSubscriptions) await CheckSubscriptionsAsync("active");
                        var kept = original.Count(entry => after.Any(c => ReferenceEquals(c.Model, entry.Model)));
                        var controls = original.Count(entry => after.Contains(entry));
                        var immediate = current.Count(entry => after.Contains(entry));
                        var rows = priorRows.Count(home.HomeRows.Contains);
                        var source = ReferenceEquals(repeater.ItemsSource, home.HomeRows);
                        details.Add(new { visit, offset, y = scroll.VerticalOffset, kept, controls, immediate, rows, priorRows.Length, source });
                        if (!source || rows != priorRows.Length || controls != 8 || kept != 8 || immediate != 8 || Math.Abs(scroll.VerticalOffset - offset) >= 1)
                            errors.Add($"{visit} 热返回丢失卡、模型或滚动位置");
                        returns++;
                        if (visit == 3) await SaveProbeScreenAsync("home-cached-return-screen.png");
                        await LeaveAsync(2);
                    }
                }
                else
                {
                    // 与 Shell 切换账号时一致，直接清 Content 不会触发 OnNavigatedFrom。
                    home.Release();
                    frame.Content = null;
                }
                frame.CacheSize = 0;
                frame.CacheSize = 2;
                await UntilAsync(() => unloaded > 0 && !home.IsLoaded);
                home.Unloaded -= OnUnload;
                if (repeater.ItemsSource is not null) attached++;
                Require(repeater.ItemTemplate is DataTemplate, $"第 {visit} 次淘汰后仍持有原选择器");
                Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.Count > 0
                    && fixture.Transport.Requests.All(r => r.StartsWith("GET ", StringComparison.Ordinal)), "主页未读取匿名内容，或发生了播放或写入");

                async Task<(PosterCard Control, CardItem Model)[]> ReadAsync(string phase)
                {
                    var found = new List<(PosterCard Control, CardItem Model)>();
                    var images = 0;
                    var started = Environment.TickCount64;
                    do
                    {
                        found.Clear();
                        for (var i = 0; i < home.HomeRows.Count; i++)
                        {
                            if (home.HomeRows[i] is not CardShelf shelf || repeater.TryGetElement(i) is not { } row
                                || HomeFoldMotion.Find<ShelfStrip>(row) is not { } strip) continue;
                            foreach (var model in shelf.Cards)
                                if (model.Item.Id.StartsWith("life-slide-", StringComparison.Ordinal)
                                    && strip.CardElement(model) is { IsLoaded: true, ActualWidth: > 0 } poster)
                                    found.Add((poster, model));
                        }
                        images = found.Count(c => c.Control.ConnectedPoster.Source is BitmapSource { PixelWidth: > 0 }
                            && !c.Control.PosterArrivalRunning && !c.Model.ImagePending);
                        if (images == expected.Length) break;
                        await Task.Delay(50);
                    } while (Environment.TickCount64 - started < 2500);
                    var ids = found.Select(c => c.Model.Item.Id).Order(StringComparer.Ordinal).ToArray();
                    details.Add(new
                    {
                        visit,
                        phase,
                        ids,
                        images,
                        home.IsLoaded,
                        count = home.HomeRows.Count,
                        rows = home.HomeRows.OfType<CardShelf>().Select(row => row.Cards.Count).ToArray(),
                        y = Get<ScrollView>(home, "Scroller").VerticalOffset,
                        elapsed = Environment.TickCount64 - started
                    });
                    if (images != expected.Length || !expected.SequenceEqual(ids)) errors.Add($"{visit} {phase} {ids.Length}/{images}");
                    return found.ToArray();
                }

                // 影片热返回可立即就绪，订阅另有异步重载。等两排完成绑定后再清缓存或离页。
                async Task CheckSubscriptionsAsync(string phase)
                {
                    await UntilAsync(() => home.HomeRows.OfType<MoviePilotHomeRow>().Count(row => !row.Owner.ViewModel.Busy) == 2);
                    await LayoutAsync(home);
                    var rows = home.HomeRows.OfType<MoviePilotHomeRow>().ToArray();
                    Require(rows.Length == 2 && rows.Any(r => r.Key == HomeLayout.MoviePilotMovies)
                        && rows.Any(r => r.Key == HomeLayout.MoviePilotSeries), $"{visit} {phase} 订阅行缺失");
                    foreach (var row in rows)
                    {
                        var movie = row.Key == HomeLayout.MoviePilotMovies;
                        var vm = row.Owner.ViewModel;
                        var items = movie ? vm.Movies : vm.Series;
                        Require(repeater.TryGetElement(home.HomeRows.IndexOf(row)) is FrameworkElement element
                            && HomeFoldMotion.Find<MoviePilotSubscriptionsView>(element) is { IsLoaded: true } view
                            && ReferenceEquals(view.Row, row) && ReferenceEquals(view.ViewModel, vm)
                            && HomeFoldMotion.Find<ShelfHead>(element)?.Title == row.Title
                            && HomeFoldMotion.Find<ShelfStrip>(element) is { ActualHeight: > 0 } strip
                            && ReferenceEquals(strip.ItemsSource, items) && items.Count == (movie ? 3 : 2),
                            $"{visit} {phase} 订阅行模板、绑定或条数异常");
                        boundRows++;
                    }
                }

                async Task LeaveAsync(int count)
                {
                    Require(frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo()), "离开主页失败");
                    await UntilAsync(() => unloaded == count && !home.IsLoaded);
                }
            }
            finally
            {
                ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
                frame.CacheSize = 0;
                frame.ForwardStack.Clear();
            }
        }
    }
}
