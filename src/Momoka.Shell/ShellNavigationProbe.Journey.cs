using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 同一外壳，两次走完全相同的库、影片和查询。服务边界固定，不改变页面缓存、动画时长和分页策略。
    private async Task PerformanceJourneyAsync()
    {
        using var fixture = CreateFixture();
        var capture = Environment.GetEnvironmentVariable("MOMOKA_JOURNEY_SCREENS") == "1";
        var posters = new byte[5][];
        var backdrops = new byte[5][];
        for (var i = 0; i < backdrops.Length; i++)
        {
            posters[i] = await StoreCarouselPictureAsync(i, 400, 600);
            backdrops[i] = await StoreCarouselPictureAsync(i);
        }
        var libraries = new[] { ProbeLibrary("small", "小型片库", poster: "cover"), ProbeLibrary("large", "大型片库", poster: "cover") };
        // 匿名目录已知不含子视图，避免每轮多一次补取而改变固定工作量。
        foreach (var library in libraries) library.Subviews = [];
        var totals = new Dictionary<string, int> { ["small"] = 12, ["large"] = 10000 };
        var slides = HomeMovies("slide-", 5);
        foreach (var slide in slides) slide.Overview = "匿名轮播内容，用于观察真实首屏。";
        var reads = 0;
        var images = 0;
        var writes = 0;
        var searches = 0;
        var visible = Array.Empty<PosterCard>();
        var homeIds = libraries.Concat(slides).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var receipts = new List<CardDetailTransitionReceipt>();
        Action? detach = null;
        var iconMs = 0d;
        var searchReused = false;
        ConnectedAnimation? searchAnimation = null;
        var searchCompleted = false;
        var loaded = 0;
        var unloaded = 0;
        fixture.Settings.AggregateMode = false;
        fixture.Settings.Ui.ShowHomeBanner = true;
        fixture.Settings.Ui.CarouselLayout = CarouselLayout.Full;
        fixture.Settings.Ui.CarouselCount = slides.Length;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        fixture.Transport.Reply = ReplyAsync;
        await fixture.SelectAsync("journey.invalid");
        using var preference = UsePerformanceMotion(fixture.Settings.Ui);
        var motionPolicy = ReadPerformanceMotion(fixture.Settings.Ui);
        var refreshHz = _window!.RefreshHz();
        var sink = new BrowseTimingSink();
        var steps = new List<object>();
        var icon = new StartupIconView();
        ResizeProbeClient(1280, 800);
        using var process = Process.GetCurrentProcess();
        var launched = process.StartTime.ToUniversalTime();
        var startup = new List<object>();
        var startupStart = 0L;
        void Mark(string stage) => startup.Add(new
        {
            stage,
            ms = Stopwatch.GetElapsedTime(startupStart).TotalMilliseconds,
            uiJitMs = JitInfo.GetCompilationTime(currentThread: true).TotalMilliseconds,
            uiMethods = JitInfo.GetCompiledMethodCount(currentThread: true),
            uiBytes = GC.GetAllocatedBytesForCurrentThread()
        });
        using var ui = process.Threads.Cast<ProcessThread>().Single(thread => thread.Id == Interop.Native.GetCurrentThreadId());
        using var extra = new ServiceCollection().BuildServiceProvider();
        ShellPage? shell = null;
        KeyboardJourneyActions? actions = null;
        var phase = "start";
        int visit = 0;
        var complete = false;
        var clock = new JourneyProbeClock(Stopwatch.GetTimestamp(), (DateTime.UtcNow - launched).TotalMilliseconds);
        NavigationTiming.Start(new NavigationTimingRecorder(sink));
        try
        {
            await MeasureAsync("home-start", async () =>
            {
                _root.Children.Add(icon);
                Require(await icon.WaitForFrameAsync(), "未提交启动图标");
                iconMs = clock.OffsetMs(Stopwatch.GetTimestamp());
                _root.Children.Remove(icon);
                Mark("icon");
                shell = new ShellPage();
                Mark("shell");
                actions = new KeyboardJourneyActions(shell);
                shell.Attach(new KeyboardJourneyServices(fixture.Services, extra, actions));
                Mark("attach");
                Field(shell, "_window", _window);
                shell.ShowStartup(icon.Source);
                _root.Children.Add(shell);
                Mark("mount");
                await shell.StartAsync();
                Mark("start-returned");
            }, HomeReady, HomeImage);
            var app = shell ?? throw new InvalidOperationException("未创建外壳");
            app.Pages.Navigating += Navigating;
            Require(app.LibraryViews.Count == libraries.Length, "首页目录丢失");
            var search = Get<AutoSuggestBox>(app, "TitleSearchBox");
            var back = Get<Button>(app, "BackButton");
            var sidebar = Get<NavigationView>(app, "Sidebar");
            for (visit = 1; visit <= 2; visit++)
            {
                foreach (var library in libraries)
                {
                    var key = library.Id;
                    var ids = Enumerable.Range(0, 10).Select(i => key + "-" + i).ToHashSet(StringComparer.Ordinal);
                    var target = HomeLayout.LibraryKey(app.LibraryViews.Single(view => view.Id == key));
                    var entry = sidebar.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, target));
                    PosterCard? card = null;
                    bool LibraryReady()
                    {
                        if (app.Pages.Content is not LibraryPage { IsReady: true, IsLoaded: true } page || page.ViewModel.Busy
                            || page.HeadingText != library.Name || page.ViewModel.TotalCount != totals[key]
                            || page.ViewModel.Cards.Count < Math.Min(totals[key], LibraryBrowse.ChunkSize)) return false;
                        card ??= FindPoster(Get<ItemsView>(page, "CardWall"), key + "-0");
                        return card is not null && CanUse(card);
                    }
                    bool LibraryPictures() => HasPoster(card) && AllPictures(Get<ItemsView>((LibraryPage)app.Pages.Content, "CardWall"), ids);
                    await MeasureAsync(key, () => Select(entry), LibraryReady, LibraryPictures);
                    var page = (LibraryPage)app.Pages.Content;
                    var container = FindParent<ItemContainer>(card!) ?? throw new InvalidOperationException("缺少可调用卡片容器");
                    var title = card!.Card!.Title;
                    receipts.Clear();
                    await MeasureAsync(key + "-detail", () =>
                    {
                        new ItemContainerAutomationPeer(container).Invoke();
                        return Task.CompletedTask;
                    }, () => app.Pages.Content is DetailPage { IsReady: true } detail
                        && Get<TextBlock>(detail, "TitleText") is { ActualWidth: > 0 } text && text.Text == title
                        && CanUse(Get<Button>(detail, "ColumnMoreButton")) && CanUse(back),
                        () => app.Pages.Content is DetailPage detail && Get<Grid>(detail, "StoreBackdrop") is { ActualWidth: > 0, Visibility: Visibility.Visible }
                            && Get<ImageBrush>(detail, "StoreBackdropImageBrush").ImageSource is BitmapSource { PixelWidth: > 0 }
                            && detail.ViewModel.StillImage is not null
                            && (detach is null || receipts.Any(r => r.Direction == "forward" && r.Terminal)));
                    card = null;
                    await MeasureAsync(key + "-return", () => Invoke(back), LibraryReady, LibraryPictures);
                    detach?.Invoke();
                    detach = null;
                    Require(ReferenceEquals(page, app.Pages.Content), "从详情返回时首屏库页没有复用");
                }
                receipts.Clear();
                Require(CanUse(search) && Math.Abs(search.ActualWidth - Math.Clamp(app.ActualWidth * 0.30, 220, 420)) < 1,
                    "标题搜索入口宽度错误或被遮挡");
                TitleSearchTransition.ResetOutcome();
                searchCompleted = false;
                TitleSearchTransition.Prepared += Prepared;
                var prior = (LibraryPage)app.Pages.Content;
                loaded = unloaded = 0;
                prior.Loaded += Reloaded;
                prior.Unloaded += Unloaded;
                try
                {
                    await MeasureAsync("search-open", () =>
                    {
                        Call(app, "ActivateTitleSearch");
                        searchReused = ReferenceEquals(prior, app.Pages.Content);
                        return Task.CompletedTask;
                    }, () => app.Pages.Content is LibraryPage { IsReady: true } page
                        && page.SearchState.IsSearch && search.Visibility == Visibility.Collapsed
                        && CanUse(Get<AutoSuggestBox>(page, "SearchInput")) && EditorFocused(),
                        () => app.Pages.Content is LibraryPage page && !Get<bool>(page, "_waitingForNavigationFrame")
                            && PerformanceProbeRules.SearchSettled(TitleSearchTransition.LastOutcome, searchCompleted)
                            && HomeMotion.CurrentBoard(Get<Border>(page, "SearchSurface")) is null);
                }
                finally
                {
                    TitleSearchTransition.Prepared -= Prepared;
                    if (searchAnimation is not null) searchAnimation.Completed -= Completed;
                    searchAnimation = null;
                    prior.Loaded -= Reloaded;
                    prior.Unloaded -= Unloaded;
                }
                var results = (LibraryPage)app.Pages.Content;
                var input = Get<AutoSuggestBox>(results, "SearchInput");
                var editor = Descendants(input).OfType<TextBox>().Single(box => box.Name == "TextBox");
                var group = Get<ScrollViewer>(results, "SearchGroupsScroll");
                foreach (var (name, term, prefix) in new[] { ("search-type", "星旅", "query"), ("search-submit", "海岸", "coast") })
                {
                    PosterCard? found = null;
                    var previous = searches;
                    var ids = Enumerable.Range(0, 8).Select(i => prefix + "-" + i).ToHashSet(StringComparer.Ordinal);
                    await MeasureAsync(name, () =>
                    {
                        // 前者由原生编辑器触发输入防抖，后者从回车与最近搜索共用的提交命令开始。
                        if (name == "search-submit") return results.SubmitSearchAsync(term);
                        editor.Text = term;
                        return Task.CompletedTask;
                    }, () =>
                    {
                        if (searches == previous || results.ViewModel.Busy || results.ViewModel.Cards.Count != 8
                            || input.Text != term || results.ViewModel.Cards[0].Item.Id != prefix + "-0") return false;
                        found ??= FindPoster(group, prefix + "-0");
                        return found is not null && CanUse(found);
                    }, () => HasPoster(found) && HomeMotion.CurrentBoard(group) is null && AllPictures(group, ids));
                    Require(searches == previous + 1, "同一次搜索发生重复读取");
                }
                await MeasureAsync("home-return", () => Select(Get<NavigationViewItem>(app, "SidebarHome")), HomeReady, HomeImage);
            }
            Require(actions?.Plays == 0 && writes == 0 && images > 0, "匿名旅程触发播放、写入或未加载图片");
            complete = true;
        }
        finally
        {
            NavigationTiming.Stop();
            detach?.Invoke();
            if (shell is not null)
            {
                shell.Pages.Navigating -= Navigating;
                Call(shell, "StopMoviePilotMonitoring");
                shell.Favorites.Dispose();
                RemoveProbeShell(shell);
            }
            _root.Children.Remove(icon);
            // 末帧后的清理、步骤间的工作也计入资源总量。各步另带同一时基的起点，
            // 复算用户等待时止于末帧，不把清理时间算入，也不漏掉两步间的停顿。
            process.Refresh();
            var finished = Stopwatch.GetTimestamp();
            var elapsedMs = clock.OffsetMs(finished);
            var ageTotal = clock.ProcessAgeMs(finished);
            var entire = new
            {
                cpu = process.TotalProcessorTime.TotalMilliseconds,
                allocated = GC.GetTotalAllocatedBytes(true),
                pause = GC.GetTotalPauseDuration().TotalMilliseconds,
                gen0 = GC.CollectionCount(0),
                gen2 = GC.CollectionCount(2),
                uiJit = JitInfo.GetCompilationTime(currentThread: true).TotalMilliseconds,
                jit = JitInfo.GetCompilationTime().TotalMilliseconds,
                ws = process.WorkingSet64,
                priv = process.PrivateMemorySize64,
                peak = process.PeakWorkingSet64
            };
            await WritePerformanceEvidenceAsync("performance-journey.json", new
            {
                complete,
                phase,
                totals,
                reads,
                images,
                searches,
                writes,
                plays = actions?.Plays,
                capture,
                motionImplementation = PerformanceMotionImplementation,
                motionPolicy,
                refreshHz,
                uiThreadId = ui.Id,
                iconMs,
                startup,
                runtime = Environment.Version.ToString(),
                processId = Environment.ProcessId,
                width = _root.ActualWidth,
                height = _root.ActualHeight,
                dpi = _root.XamlRoot.RasterizationScale,
                elapsedMs,
                ageTotal,
                entire,
                peakWorkingSet = entire.peak,
                origin = clock.Origin,
                frequency = Stopwatch.Frequency,
                steps,
                stages = sink.Snapshot()
            });
        }

        void Navigating(object sender, NavigatingCancelEventArgs args)
        {
            if (args.SourcePageType == typeof(DetailPage) && sender is Frame frame)
                detach = CardDetailTransition.Observe(frame, receipts.Add);
        }

        void Reloaded(object sender, RoutedEventArgs args) => loaded++;
        void Unloaded(object sender, RoutedEventArgs args) => unloaded++;

        void Prepared(Frame frame, ConnectedAnimation animation)
        {
            if (!ReferenceEquals(frame, shell?.Pages)) return;
            searchAnimation = animation;
            animation.Completed += Completed;
        }

        void Completed(ConnectedAnimation sender, object args) => searchCompleted = true;

        bool EditorFocused() => shell?.Pages.Content is LibraryPage page && page.XamlRoot is { } root
            && FocusManager.GetFocusedElement(root) is TextBox editor
            && ReferenceEquals(FindParent<AutoSuggestBox>(editor), Get<AutoSuggestBox>(page, "SearchInput"));

        bool HomeReady() => shell?.Pages.Content is HomePage { IsReady: true } home && home.ViewModel.Slides.Count == slides.Length
            && Get<Grid>(shell, "StartupCover").Visibility == Visibility.Collapsed && CanUse(Get<AutoSuggestBox>(shell, "TitleSearchBox"));

        bool HomeImage() => shell?.Pages.Content is HomePage home && Get<HomeBanner>(home, "Banner") is { } banner
            && banner.FrontPicture is BitmapSource { PixelWidth: > 0 } && banner.FrontLayer.Opacity >= 0.99
            && banner.FrontLayer.ActualHeight > 0 && Get<Grid>(banner, "TitleRow").Opacity >= 0.99 && AllPictures(home, homeIds);

        bool AllPictures(FrameworkElement parent, HashSet<string> expected)
        {
            // 图片仍在淡入时不逐帧遍历视觉树。交卷前重新命中，校验整组身份而非只看张数。
            if (visible.Length == expected.Count && visible.All(card => card.IsLoaded && card.Card is { } item && expected.Contains(item.Item.Id))
                && visible.Any(card => !HasPoster(card))) return false;
            var bounds = new Windows.Foundation.Rect(0, 0, _root.ActualWidth, _root.ActualHeight);
            visible = VisualTreeHelper.FindElementsInHostCoordinates(bounds, parent).OfType<PosterCard>()
                .Where(card => card.Card is not null && card.ActualHeight > 0 && card.ActualWidth > 0).ToArray();
            return visible.Length == expected.Count && expected.SetEquals(visible.Select(card => card.Card!.Item.Id)) && visible.All(HasPoster);
        }

        static bool HasPoster(PosterCard? card) => card?.ConnectedPoster is { ActualWidth: > 0, Source: BitmapSource { PixelWidth: > 0 } }
            && !card.PosterArrivalRunning && card.Card is { ImagePending: false };

        static PosterCard? FindPoster(DependencyObject parent, string id) => Descendants(parent).OfType<PosterCard>()
            .FirstOrDefault(item => item.Card?.Item.Id == id && item.IsLoaded && item.ActualHeight > 0);

        static T? FindParent<T>(DependencyObject element) where T : DependencyObject
        {
            for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is T parent) return parent;
            return null;
        }

        bool CanUse(FrameworkElement item)
        {
            if (!item.IsLoaded || !item.IsHitTestVisible || item is Control { IsEnabled: false } || item.ActualWidth <= 0 || item.ActualHeight <= 0) return false;
            var point = item.TransformToVisual(_root).TransformPoint(new(item.ActualWidth / 2, item.ActualHeight / 2));
            return _root.XamlRoot.IsHostVisible && point.X > 0 && point.Y > 0 && point.X < _root.ActualWidth && point.Y < _root.ActualHeight
                && VisualTreeHelper.FindElementsInHostCoordinates(point, _root).Contains(item);
        }

        static Task Select(NavigationViewItem entry)
        {
            SelectSidebarItem(entry);
            return Task.CompletedTask;
        }

        static Task Invoke(Button button)
        {
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            return Task.CompletedTask;
        }

        async Task MeasureAsync(string name, Func<Task> start, Func<bool> ready, Func<bool>? settled = null)
        {
            phase = name;
            visible = [];
            var startImages = images;
            var startReads = reads;
            var startUi = ui.TotalProcessorTime;
            var startCpu = process.TotalProcessorTime;
            var startAlloc = GC.GetTotalAllocatedBytes(true);
            var startUiAlloc = GC.GetAllocatedBytesForCurrentThread();
            var startPause = GC.GetTotalPauseDuration();
            var startJit = JitInfo.GetCompilationTime(currentThread: true);
            var startMethods = JitInfo.GetCompiledMethodCount(currentThread: true);
            var gen0 = GC.CollectionCount(0);
            var gen2 = GC.CollectionCount(2);
            var frames = new List<double>();
            var done = Pending<bool>();
            var timing = new JourneyProbeFrames();
            var receiptStart = receipts.Count;
            var checkTicks = 0L;
            var interactive = false;
            double? focusMs = null;
            var painted = false;
            var started = Stopwatch.GetTimestamp();
            void Rendering(object? sender, object args)
            {
                if (done.Task.IsCompleted) return;
                var now = Stopwatch.GetTimestamp();
                var time = Stopwatch.GetElapsedTime(started, now).TotalMilliseconds;
                frames.Add(time);
                try
                {
                    interactive = shell?.Pages.Opacity >= 0.99 && ready();
                    if (interactive && name == "search-open" && focusMs is null && EditorFocused()) focusMs = time;
                    painted = interactive && !CardDetailTransition.Returning(shell!.Pages)
                        && Get<object?>(Get<BrowsePresentation>(shell, "_browsePresentation"), "_motion") is null
                        && (settled is null || settled());
                    timing.Rendering(time, shell?.Pages.Content, interactive, painted);
                    if (timing.FullSignal is not null) done.TrySetResult(true);
                }
                catch (Exception error) { done.TrySetException(error); }
                finally { checkTicks += Stopwatch.GetTimestamp() - now; }
            }
            void Rendered(object? sender, RenderedEventArgs args)
            {
                timing.Rendered(Stopwatch.GetElapsedTime(started).TotalMilliseconds, shell?.Pages.Content);
                if (timing.FullSignal is not null) done.TrySetResult(true);
            }
            CompositionTarget.Rendering += Rendering;
            CompositionTarget.Rendered += Rendered;
            double? ageAtStartMs = null;
            try
            {
                started = Stopwatch.GetTimestamp();
                if (name == "home-start")
                {
                    ageAtStartMs = clock.ProcessAgeMs(started);
                    startupStart = started;
                    Mark("begin");
                }
                await start();
                await done.Task.WaitAsync(TimeSpan.FromSeconds(16));
            }
            finally
            {
                CompositionTarget.Rendering -= Rendering;
                CompositionTarget.Rendered -= Rendered;
                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var pauseMs = (GC.GetTotalPauseDuration() - startPause).TotalMilliseconds;
                var uiAllocated = GC.GetAllocatedBytesForCurrentThread() - startUiAlloc;
                var allocated = GC.GetTotalAllocatedBytes(true) - startAlloc;
                var uiMs = (ui.TotalProcessorTime - startUi).TotalMilliseconds;
                var cpuMs = (process.TotalProcessorTime - startCpu).TotalMilliseconds;
                var uiJitMs = (JitInfo.GetCompilationTime(currentThread: true) - startJit).TotalMilliseconds;
                var uiMethods = JitInfo.GetCompiledMethodCount(currentThread: true) - startMethods;
                var launch = ageAtStartMs is { } age ? timing.SinceLaunch(age) : default;
                process.Refresh();
                var motion = receipts.Skip(receiptStart).ToArray();
                var actualConnectedPath = PerformanceProbeRules.ConnectedPath(name, motion, TitleSearchTransition.LastOutcome, searchCompleted);
                steps.Add(new
                {
                    offsetMs = clock.OffsetMs(started),
                    name,
                    visit,
                    first = timing.First,
                    full = timing.Full,
                    elapsed,
                    pauseMs,
                    allocated,
                    uiAllocated,
                    uiMs,
                    cpuMs,
                    uiJitMs,
                    uiMethods,
                    ageAtStartMs,
                    launchFirst = launch.First,
                    launchFull = launch.Full,
                    timing.FirstSignal,
                    timing.FullSignal,
                    checksMs = checkTicks * 1000d / Stopwatch.Frequency,
                    gen0 = GC.CollectionCount(0) - gen0,
                    gen2 = GC.CollectionCount(2) - gen2,
                    workingSet = process.WorkingSet64,
                    privateBytes = process.PrivateMemorySize64,
                    managed = GC.GetTotalMemory(false),
                    reads = reads - startReads,
                    images = images - startImages,
                    frames,
                    candidate = timing.Candidate,
                    commits = timing.Commits,
                    motion,
                    actualConnectedPath,
                    searchMotion = TitleSearchTransition.LastOutcome,
                    searchReused,
                    loaded,
                    unloaded,
                    searchCompleted,
                    focusMs,
                    focused = name == "search-open" && EditorFocused(),
                    page = shell?.Pages.Content?.GetType().Name,
                    ready = shell?.ActiveContentReady,
                    interactive,
                    painted,
                    title = (shell?.Pages.Content as LibraryPage)?.HeadingText,
                    busy = (shell?.Pages.Content as LibraryPage)?.ViewModel.Busy,
                    posters = visible.Select(card => new { id = card.Card?.Item.Id, painted = HasPoster(card) }).ToArray(),
                    released = shell?.Pages.Content is LibraryPage current && Get<bool>(current, "_released"),
                    cards = (shell?.Pages.Content as LibraryPage)?.ViewModel.Cards.Count,
                    count = (shell?.Pages.Content as LibraryPage)?.ViewModel.TotalCount
                });
                if (timing.FullSignal is null || capture && visit <= 1 && name is "home-start" or "large" or "large-detail" or "search-submit" or "search-open")
                    await SaveProbeScreenAsync($"journey-{name}-{visit}.png");
            }
            Require(motionPolicy.Equals(ReadPerformanceMotion(fixture.Settings.Ui)), "旅程期间动效设置发生改变");
        }

        Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get)
            {
                Interlocked.Increment(ref writes);
                throw new InvalidOperationException("匿名旅程只允许读取");
            }
            Interlocked.Increment(ref reads);
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref images);
                var index = path.Sum(c => (int)c) % backdrops.Length;
                return Task.FromResult(Picture(path.Contains("/Backdrop", StringComparison.Ordinal) ? backdrops[index] : posters[index]));
            }
            if (path.EndsWith("/Views", StringComparison.Ordinal)) return Task.FromResult(Json(new { Items = libraries, TotalRecordCount = libraries.Length }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Task.FromResult(Json(slides));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Task.FromResult(Json(new ItemsResult()));
            if (path.EndsWith("/Items", StringComparison.Ordinal))
            {
                var term = Query(request, "SearchTerm");
                var key = term is null ? Query(request, "ParentId") ?? "other" : term == "星旅" ? "query" : "coast";
                if (term is not null)
                {
                    Require(term is "星旅" or "海岸", "查询输入不符");
                    Interlocked.Increment(ref searches);
                }
                var total = term is null ? totals.GetValueOrDefault(key) : 8;
                int Read(string parameter, int fallback) => int.TryParse(Query(request, parameter), CultureInfo.InvariantCulture, out var n) ? n : fallback;
                var start = Read("StartIndex", 0);
                var length = Math.Clamp(total - start, 0, Read("Limit", LibraryBrowse.ChunkSize));
                return Task.FromResult(Json(new ItemsResult { Items = Enumerable.Range(start, length).Select(i => Film(key + "-" + i)).ToList(), TotalRecordCount = total }));
            }
            if (path.EndsWith("/Items/small-0", StringComparison.Ordinal) || path.EndsWith("/Items/large-0", StringComparison.Ordinal))
                return Task.FromResult(Json(Film(path[(path.LastIndexOf('/') + 1)..])));
            return Task.FromResult(FakeTransport.Standard(request));
        }

        static EmbyItem Film(string id) => ProbeMovie(id, (id.StartsWith("coast-", StringComparison.Ordinal) ? "海岸 " : "星旅 ") + id,
            "poster", "backdrop", "匿名片库中用来测量详情显示的影片。");
    }
}
