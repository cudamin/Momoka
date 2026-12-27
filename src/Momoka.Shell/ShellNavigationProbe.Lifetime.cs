using System.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task HomeBannerLifetimeAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var image = await FixtureImageAsync(1280, 720);
        fixture.Transport.Reply = HomeReplies(_ => image);
        var unused = Enumerable.Range(0, 6).Select(_ => new WeakReference<HomeBanner>(new HomeBanner())).ToArray();
        var detached = await ReloadAsync();
        // 让 UI 消息与 WinRT 终结器交替清理。回收检查不记录耗时。
        for (var i = 0; i < 6; i++)
        {
            await SettleAsync();
            await Task.Run(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            });
        }
        var unusedAlive = unused.Count(reference => reference.TryGetTarget(out _));
        var detachedAlive = detached.TryGetTarget(out _);
        Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.Count > 0
            && fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)),
            "轮播未读取匿名图片，或发生了播放或写入");
        Require(unusedAlive == 0 && !detachedAlive,
            $"未挂载轮播仍存活 {unusedAlive}/{unused.Length}，重挂后离树的轮播仍存活 {detachedAlive}");

        async Task<WeakReference<HomeBanner>> ReloadAsync()
        {
            var items = HomeMovies("banner-life-", 2, "重挂轮播");
            foreach (var item in items) fixture.Session.Capture().Bind(item);
            var slides = items.Select(item => new BannerSlide(item, fixture.Images)).ToArray();
            var banner = new HomeBanner();
            var timer = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(banner, "_timer");
            var progress = Get<ScaleTransform>(banner, "CountdownScale");
            banner.ApplyLayout(CarouselLayout.Full);
            banner.ApplyDwell(30);
            try
            {
                banner.Apply(slides);
                Require(!timer.IsRunning, "轮播未挂载时已经起表");
                for (var visit = 0; visit < 2; visit++)
                {
                    _root.Children.Add(banner);
                    await LayoutAsync(banner);
                    var appearance = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(banner, "_colorSystemTimer");
                    await WaitAsync(() => banner.IsLoaded && timer.IsRunning && progress.ScaleX > 0
                        && appearance.IsRunning && banner.FrontPicture is BitmapSource { PixelWidth: > 0 }, 8000);
                    Require(ReferenceEquals(banner.Current, slides[0]), "轮播离树期间跳过了首张图片");
                    if (visit == 1)
                    {
                        banner.ApplyDwell(3);
                        await WaitAsync(() => ReferenceEquals(banner.Current, slides[1])
                            && ReferenceEquals(banner.FrontPicture, slides[1].Picture) && slides[1].Picture is not null
                            && banner.FrontLayer.Opacity >= 0.99, 8000);
                        Require(Get<TextBlock>(banner, "TitleText").Text == items[1].Name, "重挂翻页后标题未更新");
                        await SaveProbeScreenAsync("home-banner-reloaded-screen.png");
                    }
                    _root.Children.Remove(banner);
                    await UntilAsync(() => !banner.IsLoaded && !timer.IsRunning && !appearance.IsRunning
                        && banner.FrontPicture is null);
                }
                return new(banner);
            }
            finally
            {
                if (_root.Children.Contains(banner)) _root.Children.Remove(banner);
            }
        }
    }

    // 独立诊断。页面离树后仅保留弱引用，等 UI 线程和终结器分别处理释放消息。
    // 这里主动触发的 GC 不在任何用户操作或帧耗时的计时范围内。
    private async Task PerformanceLifetimeAsync()
    {
        var batches = PerformanceProbeRules.LifetimeBatches(Environment.GetEnvironmentVariable("MOMOKA_PROBE_LIFETIME"),
            _options.ProbeSections is { Count: 1 } sections && sections.Contains(ShellProbeSections.Lifetime)
            && Environment.GetEnvironmentVariable(MotionVariable) is null && Environment.GetEnvironmentVariable(GpuVariable) is null);
        var extended = batches > 3;
        using var fixture = await CreateFixture().SelectDefaultAsync();
        using var preference = extended ? UsePerformanceMotion(fixture.Settings.Ui) : null;
        var policy = extended ? ReadPerformanceMotion(fixture.Settings.Ui) : null;
        using var process = Process.GetCurrentProcess();
        ResizeProbeClient(1280, 800);
        var film = ProbeMovie("lifetime-film", "匿名影片", poster: "poster", backdrop: "image");
        fixture.Session.Capture().Bind(film);
        var picture = await FixtureImageAsync(1280, 720);
        var poster = await FixtureImageAsync(400, 600);
        var detail = DetailReplies([film], DetailImages(poster, picture), getOnlyMessage: "离树检查只允许匿名读取");
        int reads = 0;
        fixture.Transport.Reply = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get, "离树检查出现写请求");
            Interlocked.Increment(ref reads);
            return request.RequestUri!.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal)
                ? Task.FromResult(Items(30, 30, "lifetime-")) : detail(request, token);
        };
        var readings = new List<object>();
        var pages = new List<WeakReference<object>>();
        var models = new List<WeakReference<object>>();
        var cards = new List<WeakReference<object>>();
        var unmounted = new List<WeakReference<object>>();
        var detailPages = new List<WeakReference<object>>();
        var detailModels = new List<WeakReference<object>>();
        int unloads = 0;
        int attachedAfterEviction = 0;
        var appearanceWatchRestored = false;
        var plainCards = new List<WeakReference<object>>();
        var hoverCards = new List<WeakReference<object>>();
        var subCards = new List<WeakReference<object>>();
        var subHoverCards = new List<WeakReference<object>>();
        for (var i = 0; i < 4; i++)
        {
            await ShowCardAsync(false, false, plainCards);
            await ShowCardAsync(true, false, hoverCards);
            await ShowCardAsync(false, true, subCards);
            await ShowCardAsync(true, true, subHoverCards);
        }
        var started = extended ? Stopwatch.GetTimestamp() : 0;
        foreach (var library in new[] { false, true })
        {
            pages.Clear();
            models.Clear();
            cards.Clear();
            unloads = 0;
            for (var batch = 1; batch <= batches; batch++)
            {
                for (var visit = 0; visit < 4; visit++) await VisitAsync(library);
                await UntilAsync(() => unloads == pages.Count);
                // 独立长时轮全程复用进程、图片与夹具。每十二次才移交焦点，先观测自然回落，再强制回收。
                if (extended && batch % 3 != 0) continue;
                // 保留前三轮同工作量对照。最后一批还要覆盖正在收尾的异步图片和原生动效。
                if (!extended)
                    for (var round = 1; round <= 3; round++) await MeasureAsync(library, batch, round);
                if (extended || batch == 3)
                {
                    // 先单独记录离树结果，再像正常换页一样，把焦点交给仍在窗口里的下一个页面。
                    var nextFrame = AddProbeFrame();
                    try
                    {
                        var next = new Button { Content = "下一页" };
                        nextFrame.Content = next;
                        await LayoutAsync(next);
                        await UntilAsync(() => next.IsLoaded);
                        Require(next.Focus(FocusState.Programmatic), "离树后焦点未能转给下个控件");
                        if (extended) await ObserveLifetimeAsync(library);
                        else
                            for (var round = 4; round <= 6; round++) await MeasureAsync(library, batch, round);
                    }
                    finally { ClearAndRemoveProbeFrame(nextFrame, null); }
                }
                if (extended)
                {
                    if (batch == batches)
                        await WritePerformanceEvidenceAsync("performance-lifetime-extended.json", new
                        {
                            processId = Environment.ProcessId,
                            frequency = Stopwatch.Frequency,
                            started,
                            refreshHz = _window!.RefreshHz(),
                            scale = _root.XamlRoot.RasterizationScale,
                            visitsPerPage = batches * 4,
                            idleMs = 3000,
                            forcedPasses = 6,
                            forcedGc = true,
                            realNetwork = false,
                            appearanceWatchRestored,
                            reads,
                            fixture.Actions.Plays,
                            motionImplementation = PerformanceMotionImplementation,
                            motionPolicy = policy,
                            readings
                        });
                    continue;
                }
                await WritePerformanceEvidenceAsync("performance-lifetime.json", new
                {
                    forcedGc = true,
                    realNetwork = false,
                    appearanceWatchRestored,
                    reads,
                    fixture.Actions.Plays,
                    readings
                });
            }
            if (library)
            {
                Require(attachedAfterEviction == 0, $"淘汰后仍有 {attachedAfterEviction} 面卡墙持有源集合");
                Require(Alive(detailPages) == 0 && Alive(detailModels) == 0,
                    $"切库后仍有 {Alive(detailPages)} 个已卸载详情页、{Alive(detailModels)} 个模型存活");
                Require(Alive(unmounted) == 0 && Alive(pages) == 0 && Alive(models) == 0 && Alive(cards) == 0,
                    $"{unloads} 次库页卸载后存活 {Alive(pages)} 页、{Alive(models)} 个模型、{Alive(cards)} 张卡片，另有 {Alive(unmounted)} 个未上树页面存活");
            }
            else
            {
                // 焦点已交给下一个控件。既检查此时的释放，又保留弱引用到完成切库后复查。
                Require(Alive(pages) == 0 && Alive(models) == 0,
                    $"{unloads} 次详情卸载后仍有 {Alive(pages)} 页、{Alive(models)} 个模型存活");
                detailPages.AddRange(pages);
                detailModels.AddRange(models);
                Require(Alive(plainCards) == 0, $"独立卡片离树后仍有 {Alive(plainCards)} 张存活");
                Require(Alive(subCards) == 0 && Alive(hoverCards) == 0 && Alive(subHoverCards) == 0,
                    $"离树后订阅卡 {Alive(subCards)}、悬停过的媒体卡 {Alive(hoverCards)}、悬停过的订阅卡 {Alive(subHoverCards)} 张存活");
            }
        }
        Require(fixture.Actions.Plays == 0 && reads > 0, "离树检查发生起播或未读取匿名数据");

        static int Alive(List<WeakReference<object>> references) => references.Count(reference => reference.TryGetTarget(out _));

        async Task ObserveLifetimeAsync(bool library)
        {
            Require(Equals(policy, ReadPerformanceMotion(fixture.Settings.Ui)), "长时采样期间动效设置发生变化");
            Snapshot("unloaded");
            await Task.Delay(3000);
            Snapshot("idle");
            for (var pass = 0; pass < 6; pass++)
            {
                await Task.Delay(250);
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                });
            }
            Snapshot("collected");
            await Task.Delay(3000);
            Snapshot("cooldown");
            Require(Equals(policy, ReadPerformanceMotion(fixture.Settings.Ui)), "长时采样结束时动效设置发生变化");

            void Snapshot(string phase)
            {
                process.Refresh();
                readings.Add(new
                {
                    page = library ? "library" : "detail",
                    phase,
                    qpc = Stopwatch.GetTimestamp(),
                    visits = pages.Count,
                    unloads,
                    reads = Volatile.Read(ref reads),
                    managed = GC.GetTotalMemory(false),
                    workingSet = process.WorkingSet64,
                    privateBytes = process.PrivateMemorySize64,
                    handles = process.HandleCount,
                    pauseMs = GC.GetTotalPauseDuration().TotalMilliseconds,
                    gen2 = GC.CollectionCount(2),
                    pagesAlive = Alive(pages),
                    modelsAlive = Alive(models),
                    cardsAlive = Alive(cards),
                    plainAlive = Alive(plainCards),
                    hoverAlive = Alive(hoverCards),
                    subAlive = Alive(subCards),
                    subHoverAlive = Alive(subHoverCards),
                    unmountedAlive = Alive(unmounted),
                    attachedAfterEviction,
                    detailPagesAlive = Alive(detailPages),
                    detailModelsAlive = Alive(detailModels)
                });
            }
        }

        async Task MeasureAsync(bool isLibrary, int group, int round)
        {
            await Task.Delay(round <= 3 ? 100 : 500);
            var start = GC.GetTotalPauseDuration();
            await Task.Run(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            });
            process.Refresh();
            readings.Add(new
            {
                page = isLibrary ? "library" : "detail",
                batch = group,
                round,
                visits = pages.Count,
                unloads,
                pagesAlive = Alive(pages),
                modelsAlive = Alive(models),
                cardsAlive = Alive(cards),
                plainAlive = Alive(plainCards),
                hoverAlive = Alive(hoverCards),
                subAlive = Alive(subCards),
                subHoverAlive = Alive(subHoverCards),
                unmountedAlive = Alive(unmounted),
                attachedAfterEviction,
                detailPagesAlive = Alive(detailPages),
                detailModelsAlive = Alive(detailModels),
                survivors = Enumerable.Range(0, pages.Count).Where(i => pages[i].TryGetTarget(out _)).ToArray(),
                pauseMs = (GC.GetTotalPauseDuration() - start).TotalMilliseconds,
                managed = GC.GetTotalMemory(false),
                workingSet = process.WorkingSet64,
                privateBytes = process.PrivateMemorySize64
            });
        }

        async Task ShowCardAsync(bool hover, bool subscription, List<WeakReference<object>> targets)
        {
            var frame = AddProbeFrame();
            try
            {
                FrameworkElement card = subscription ? new MoviePilotSubscriptionPoster() : new PosterCard();
                card.Width = 200;
                card.Height = 320;
                frame.Content = card;
                await LayoutAsync(card);
                // 有尺寸不代表 Loaded 已派发，计时器测试必须在真正上树后开始。
                await UntilAsync(() => card.IsLoaded);
                if (hover)
                {
                    // 单独隔离计时器引用，避免动系统指针。触发、取消和迟到 Tick 由指针夹具另测。
                    var session = Get<CoverHoverSession>(card, "_hover");
                    var host = Get<WinUiCoverHoverHost>(session, "_host");
                    host.StartDwellTimer(PosterHoverDwell.DelayMs);
                    var timer = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(host, "_dwellTimer");
                    Require(timer.IsRunning, "悬停计时没有启动");
                    session.SuppressAndClosePreview();
                    Require(!timer.IsRunning, "悬停计时没有取消");
                }
                targets.Add(new(card));
                frame.Content = null;
                await UntilAsync(() => !card.IsLoaded);
            }
            finally { ClearAndRemoveProbeFrame(frame, null); }
        }

        async Task VisitAsync(bool library)
        {
            var frame = AddProbeFrame();
            var scenario = library ? pages.Count % 4 : 0;
            frame.CacheSize = scenario == 0 ? 0 : 2;
            Page page;
            try
            {
                if (library)
                {
                    // 构造后未上树也不能靠 Loaded/Unloaded 才能解除计时器对页面的持有。
                    if (pages.Count % 4 == 0) unmounted.Add(new(new LibraryPage()));
                    var request = fixture.LibraryRoot("匿名片库", "lifetime-library", "movies", fixture.Session.Capture());
                    Require(frame.Navigate(typeof(LibraryPage), request), "离树检查媒体库导航失败");
                    var grid = (LibraryPage)frame.Content;
                    await UntilAsync(() => grid.IsLoaded && grid.IsReady && grid.ViewModel.Cards.Count == 30);
                    await LayoutAsync(grid);
                    var card = Descendants(grid).OfType<PosterCard>().First(item => item.IsLoaded && item.ActualWidth > 0);
                    cards.Add(new(card));
                    var wall = Get<ItemsView>(grid, "CardWall");
                    Require(ReferenceEquals(wall.ItemsSource, grid.ViewModel.Cards), "卡墙没有连接当前集合");
                    if (scenario == 1)
                    {
                        ResizeProbeClient(900, 800);
                        var timer = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(grid, "_gridResize");
                        await UntilAsync(() => grid.ActualWidth < 1000 && !timer.IsRunning);
                        ResizeProbeClient(1280, 800);
                        await UntilAsync(() => grid.ActualWidth > 1000 && !timer.IsRunning);
                    }
                    if (scenario == 2)
                    {
                        await ScrollProbeAsync(wall.ScrollView!, 320);
                        Require(wall.ScrollView!.VerticalOffset > 1, "未滚动到缓存淘汰区间");
                    }
                    if (scenario >= 2)
                    {
                        var left = false;
                        void MarkLeft(object sender, RoutedEventArgs args) => left = true;
                        grid.Unloaded += MarkLeft;
                        Require(frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo()), "离开媒体库失败");
                        await UntilAsync(() => left && !grid.IsLoaded);
                        grid.Unloaded -= MarkLeft;
                        if (scenario == 3)
                        {
                            Require(ReferenceEquals(wall.ItemsSource, grid.ViewModel.Cards), "热返回前提前卸下卡墙");
                            frame.GoBack(new SuppressNavigationTransitionInfo());
                            await LayoutAsync(grid);
                            await UntilAsync(() => grid.IsLoaded && card.IsLoaded);
                            Require(ReferenceEquals(frame.Content, grid) && grid.IsLoaded && card.IsLoaded && card.Card is not null
                                && Descendants(wall).OfType<PosterCard>().Contains(card), "热返回重建了原页面或可见卡片");
                            if (pages.Count == 3)
                            {
                                frame.CacheSize = 0;
                                frame.CacheSize = 2;
                                Require(ReferenceEquals(wall.ItemsSource, grid.ViewModel.Cards) && card.IsLoaded,
                                    "缓存回调仍影响正在显示的卡墙");
                            }
                        }
                    }
                    page = grid;
                    models.Add(new(grid.ViewModel));
                }
                else
                {
                    var movie = await NavigateDetailAsync(frame, fixture.Services, film);
                    await UntilAsync(() => movie.IsLoaded && movie.ViewModel.StillImage is not null && movie.ViewModel.HeroImage is not null);
                    if (pages.Count == 0)
                    {
                        var timer = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(movie, "_appearanceSystemTimer");
                        Require(timer.IsRunning, "详情初次上树没有监听系统外观");
                        _root.Children.Remove(frame);
                        await UntilAsync(() => !movie.IsLoaded && !timer.IsRunning
                            && Get<object?>(movie, "_appearanceSystemTimer") is null);
                        _root.Children.Add(frame);
                        // StopAppearance 已解绑并清空旧计时器，重挂时要读回这次 Loaded 安装的实例。
                        await UntilAsync(() => PerformanceProbeRules.AppearanceWatchRestored(movie.IsLoaded, timer.IsRunning,
                            Get<Microsoft.UI.Dispatching.DispatcherQueueTimer?>(movie, "_appearanceSystemTimer")?.IsRunning));
                        appearanceWatchRestored = true;
                    }
                    page = movie;
                    models.Add(new(movie.ViewModel));
                }
                pages.Add(new(page));
                if (scenario == 2) unloads++;
                else page.Unloaded += Unloaded;
                if (scenario == 3)
                {
                    Require(frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo()), "热返回后再次离开媒体库失败");
                    await UntilAsync(() => unloads == pages.Count && !page.IsLoaded);
                }
            }
            finally
            {
                ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
                frame.CacheSize = 0;
                frame.CacheSize = 2;
                frame.ForwardStack.Clear();
            }
            if (page is LibraryPage detached)
            {
                // 原生 IsLoaded 会在派发 Unloaded 之前变为 false，清源断言须等该次事件已经交付。
                await UntilAsync(() => unloads == pages.Count && !detached.IsLoaded);
                var wall = Get<ItemsView>(detached, "CardWall");
                // 记下每次未断开的源，整组取证后再判失败，便于和修复前的同一批输入比较。
                if (wall.ItemsSource is not null) attachedAfterEviction++;
            }
        }

        void Unloaded(object sender, RoutedEventArgs args)
        {
            ((Page)sender).Unloaded -= Unloaded;
            unloads++;
        }
    }
}
