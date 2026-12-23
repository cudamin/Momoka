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
                for (int round = 1; round <= 3; round++)
                {
                    await Task.Delay(100);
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
                        pauseMs = (GC.GetTotalPauseDuration() - start).TotalMilliseconds,
                        managed = GC.GetTotalMemory(false), workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64
                    });
                }
                await WritePerformanceEvidenceAsync("performance-lifetime.json", new
                {
                    forcedGc = true, realNetwork = false, reads, fixture.Actions.Plays, readings
                });
            }
        }
        Require(fixture.Actions.Plays == 0 && reads > 0, "离树检查发生起播或未读取匿名数据");

        static int Alive(List<WeakReference<object>> references) => references.Count(reference => reference.TryGetTarget(out _));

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
