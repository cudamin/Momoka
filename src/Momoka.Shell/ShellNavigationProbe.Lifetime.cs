using System.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 独立诊断。页面离树后仅保留弱引用，等 UI 线程和终结器分别处理释放消息。
    // 这里主动触发的 GC 不在任何用户操作或帧耗时的计时范围内。
    private async Task PerformanceLifetimeAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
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
        int unloads = 0;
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
        foreach (var library in new[] { false, true })
        {
            pages.Clear();
            models.Clear();
            cards.Clear();
            unloads = 0;
            for (var batch = 1; batch <= 3; batch++)
            {
                for (var visit = 0; visit < 4; visit++) await VisitAsync(library);
                await UntilAsync(() => unloads == pages.Count);
                // 保留前三轮同工作量对照。最后一批还要覆盖正在收尾的异步图片和原生动效。
                var rounds = batch == 3 ? 6 : 3;
                for (int round = 1; round <= rounds; round++)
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
                        page = library ? "library" : "detail", batch, round, visits = pages.Count, unloads,
                        pagesAlive = Alive(pages), modelsAlive = Alive(models), cardsAlive = Alive(cards),
                        plainAlive = Alive(plainCards), hoverAlive = Alive(hoverCards),
                        subAlive = Alive(subCards), subHoverAlive = Alive(subHoverCards),
                        survivors = Enumerable.Range(0, pages.Count).Where(i => pages[i].TryGetTarget(out _)).ToArray(),
                        pauseMs = (GC.GetTotalPauseDuration() - start).TotalMilliseconds,
                        managed = GC.GetTotalMemory(false), workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64
                    });
                }
                await WritePerformanceEvidenceAsync("performance-lifetime.json", new
                {
                    forcedGc = true, realNetwork = false, reads, fixture.Actions.Plays, readings
                });
            }
            if (!library)
            {
                Require(Alive(pages) == 0 && Alive(models) == 0,
                    $"{unloads} 次详情卸载后仍有 {Alive(pages)} 页、{Alive(models)} 个模型存活");
                Require(Alive(plainCards) == 0, $"独立卡片离树后仍有 {Alive(plainCards)} 张存活");
                Require(Alive(subCards) == 0 && Alive(hoverCards) == 0 && Alive(subHoverCards) == 0,
                    $"离树后订阅卡 {Alive(subCards)}、悬停过的媒体卡 {Alive(hoverCards)}、悬停过的订阅卡 {Alive(subHoverCards)} 张存活");
            }
        }
        Require(fixture.Actions.Plays == 0 && reads > 0, "离树检查发生起播或未读取匿名数据");

        static int Alive(List<WeakReference<object>> references) => references.Count(reference => reference.TryGetTarget(out _));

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
                Require(card.IsLoaded, "独立卡片没有上树");
                if (hover)
                {
                    // 单独隔离计时器引用，避免动系统指针。触发、取消和迟到 Tick 由指针夹具另测。
                    Call(card, subscription ? "StartPreviewDwellTimer" : "StartHoverDwellTimer");
                    var timer = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(card, subscription ? "_previewDwellTimer" : "_hoverDwellTimer");
                    Require(timer.IsRunning, "悬停计时没有启动");
                    Call(card, subscription ? "SuppressPreview" : "CancelHoverDwell");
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
            frame.CacheSize = 0;
            try
            {
                Page page;
                if (library)
                {
                    var request = fixture.LibraryRoot("匿名片库", "lifetime-library", "movies", fixture.Session.Capture());
                    Require(frame.Navigate(typeof(LibraryPage), request), "离树检查媒体库导航失败");
                    var grid = (LibraryPage)frame.Content;
                    await UntilAsync(() => grid.IsLoaded && grid.IsReady && grid.ViewModel.Cards.Count == 30);
                    await LayoutAsync(grid);
                    var card = Descendants(grid).OfType<PosterCard>().First(item => item.IsLoaded && item.ActualWidth > 0);
                    cards.Add(new(card));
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
                        await UntilAsync(() => !movie.IsLoaded && !timer.IsRunning);
                        _root.Children.Add(frame);
                        await UntilAsync(() => movie.IsLoaded && timer.IsRunning);
                    }
                    page = movie;
                    models.Add(new(movie.ViewModel));
                }
                pages.Add(new(page));
                page.Unloaded += Unloaded;
            }
            finally
            {
                ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
            }
        }

        void Unloaded(object sender, RoutedEventArgs args)
        {
            ((Page)sender).Unloaded -= Unloaded;
            unloads++;
        }
    }
}
