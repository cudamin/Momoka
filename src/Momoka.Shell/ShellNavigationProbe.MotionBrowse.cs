using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task PerformanceMotionBrowseAsync()
    {
        const int total = 1000;
        using var fixture = CreateFixture();
        await fixture.SelectAsync("motion-browse.invalid");
        int requests = 0;
        fixture.Transport.Reply = (request, _) =>
        {
            Interlocked.Increment(ref requests);
            Require(request.Method == HttpMethod.Get, "滚动测量仅允许匿名读取");
            if (Query(request, "ParentId") != "motion-browse" || !request.RequestUri!.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(FakeTransport.Standard(request));
            var start = int.Parse(Query(request, "StartIndex") ?? "0", CultureInfo.InvariantCulture);
            var limit = int.Parse(Query(request, "Limit") ?? "0", CultureInfo.InvariantCulture);
            return Task.FromResult(Json(new ItemsResult
            {
                TotalRecordCount = total,
                Items = Enumerable.Range(start, Math.Clamp(total - start, 0, limit)).Select(index => new EmbyItem
                {
                    Id = $"motion-{index}",
                    Name = $"匿名影片 {index + 1}",
                    Type = EmbyItemType.Movie
                }).ToList()
            }));
        };

        var frame = new Frame();
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(1060, 820);
            Require(frame.Navigate(typeof(LibraryPage), new LibraryRequest
            {
                Services = fixture.Services,
                Source = fixture.Session.Capture(),
                Title = "匿名千片库",
                ParentId = "motion-browse",
                CollectionType = "movies",
                Section = LibrarySection.Items
            }), "匿名千片库导航失败");
            var page = (LibraryPage)frame.Content;
            var view = page.ViewModel;
            var wall = Get<ItemsView>(page, "CardWall");
            await UntilAsync(() => page.IsReady && !view.Busy && wall.ScrollView is { ScrollableHeight: > 0 });
            // 走正式分页，保留有限窗口的前缀。只预读覆盖测量路线的页，避免跳到末尾再反向装页。
            while (view.WindowEnd < 160)
            {
                var end = view.WindowEnd;
                view.LoadMore();
                await UntilAsync(() => view.WindowEnd > end && !view.Busy);
            }
            await UntilAsync(() => wall.ScrollView!.ScrollableHeight > 4320);
            var scroll = wall.ScrollView!;
            var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
            var prefix = view.Cards;
            var items = prefix.ToArray();
            Require(items.Length == 180 && items.Select(card => card.Item.Id)
                .SequenceEqual(Enumerable.Range(0, 180).Select(index => $"motion-{index}")),
                "千片库预读范围或顺序已变，不能与原基线比较");
            var runs = new List<object>();
            // 先预热同一条路径。计时区间只读已实现的直接子项数，不遍历海报内容或请求屏外元素。
            for (var pass = 0; pass <= 3; pass++)
            {
                await ScrollProbeAsync(scroll, 0);
                await UntilAsync(() => scroll.VerticalOffset < 1 && scroll.State == ScrollingInteractionState.Idle);
                var intervals = new List<double>(240);
                var offsets = new List<double>(241);
                var requestStart = requests;
                using var resources = new ScrollProbeResources();
                var done = Pending<bool>();
                long started = 0, previous = 0;
                double? feedback = null;
                double farthest = 0;
                var peak = 0;
                var options = new ScrollingScrollOptions(ScrollingAnimationMode.Disabled);
                void Rendered(object? sender, RenderedEventArgs args)
                {
                    if (started != 0 && feedback is null && scroll.VerticalOffset > 0)
                        feedback = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                }
                void Render(object? sender, object args)
                {
                    // UI 调度可能晚于下一帧。收满 240 个间隔便封样，不能把等待续体的空帧计入 P95。
                    if (done.Task.IsCompleted) return;
                    var now = Stopwatch.GetTimestamp();
                    if (previous != 0) intervals.Add(Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds);
                    previous = now;
                    peak = Math.Max(peak, VisualTreeHelper.GetChildrenCount(repeater));
                    var offset = scroll.VerticalOffset;
                    offsets.Add(offset);
                    farthest = Math.Max(farthest, offset);
                    var step = intervals.Count + 1;
                    if (step > 240) { done.TrySetResult(true); return; }
                    if (step == 1) started = Stopwatch.GetTimestamp();
                    scroll.ScrollTo(0, 36 * Math.Min(step, 240 - step), options);
                }
                CompositionTarget.Rendered += Rendered;
                CompositionTarget.Rendering += Render;
                try { await done.Task.WaitAsync(TimeSpan.FromSeconds(12)); }
                finally
                {
                    CompositionTarget.Rendering -= Render;
                    CompositionTarget.Rendered -= Rendered;
                }
                var strict = _options.ProbeSections?.Contains(ShellProbeSections.Scroll) == true;
                await UntilAsync(() => scroll.VerticalOffset < 1 && (!strict || scroll.State == ScrollingInteractionState.Idle));
                var finalOffset = scroll.VerticalOffset;
                var settleMs = Stopwatch.GetElapsedTime(previous).TotalMilliseconds;
                var counters = resources.Snapshot(requests - requestStart);
                var travel = strict ? PerformanceProbeRules.Travel(offsets, 240, 4320, finalOffset) : (double?)null;
                Require(ReferenceEquals(prefix, view.Cards) && prefix.SequenceEqual(items)
                    && view.WindowStart == 0 && view.WindowEnd == items.Length,
                    $"千片库第 {pass} 轮滚动替换了预读集合、卡片或分页范围");
                Require(intervals.Count == 240 && feedback > 0 && farthest > 4000 && peak is > 0 and < total / 2,
                    $"滚动样本无效，反馈 {feedback}ms，最大偏移 {farthest}，容器 {peak}");
                if (pass > 0) runs.Add(new
                {
                    pass,
                    firstRenderedScrollMs = feedback,
                    frameP95Ms = intervals.Order().ElementAt(227),
                    intervals,
                    offsets,
                    finalOffset,
                    settleMs,
                    travel,
                    counters,
                    peakContainers = peak,
                    workingSetMiB = Environment.WorkingSet / 1048576d,
                    farthest,
                    frames = intervals.Count
                });
            }
            await WritePerformanceEvidenceAsync("motion-browse.json", new
            {
                total,
                view.WindowStart,
                view.WindowEnd,
                page.ActualWidth,
                page.ActualHeight,
                page.XamlRoot.RasterizationScale,
                HomeMotion.AnimationsEnabled,
                warmup = 1,
                stepDip = 36,
                halfTripFrames = 120,
                runs
            });
            await SaveRenderAsync(page, "motion-browse.png");
        }
        finally
        {
            if (frame.Content is LibraryPage page) page.Release();
            _root.Children.Remove(frame);
            ResizeInspect(1420, 980);
        }
    }
}
