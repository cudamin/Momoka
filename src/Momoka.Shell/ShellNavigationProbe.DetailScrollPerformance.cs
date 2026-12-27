using System.Diagnostics;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 详情页竖滚的真实帧节奏：匿名详情页、真实 ScrollView，逐帧滚一小段再折返，记录帧间隔、
    /// 回顶后横幅收起耗时与悬浮卡片是否真的收放。阅读色以前挂在每个 ViewChanged 上重画整页视觉树，
    /// 一个事件能占二十多毫秒；这条检查守住「滚动这一路只做随偏移变的事」。
    /// 只读匿名假数据，不启动播放、不连真实服务器。
    /// </summary>
    private Task PerformanceDetailScrollAsync() => MeasureDetailScrollAsync(false);

    private async Task MeasureDetailScrollAsync(bool fixedLength)
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var poster = await FixtureImageAsync(260, 375);
        var item = new EmbyItem
        {
            Id = "scroll-movie",
            Name = "滚动性能 · 长页面与演职人员",
            Type = EmbyItemType.Movie,
            Genres = ["剧情", "冒险"],
            Overview = string.Join("\n", Enumerable.Repeat("离线剧情说明，用于检验详情页滚动帧节奏与悬浮卡片。", 14)),
            ImageTags = new() { ["Primary"] = "poster", ["Backdrop"] = "backdrop" },
            BackdropImageTags = ["backdrop"],
            People = Enumerable.Range(0, 14).Select(index => new EmbyPerson
            {
                Id = "person-" + index,
                Name = "演职人员 " + index,
                Role = "角色 " + index,
                Type = "Actor",
                PrimaryImageTag = "face-" + index
            }).ToList()
        };
        int requests = 0;
        var reply = DetailReplies([item], _ => poster, similar: (14, "similar-"),
            getOnlyMessage: "详情滚动探针不得写入服务器");
        fixture.Transport.Reply = (message, token) =>
        {
            Interlocked.Increment(ref requests);
            return reply(message, token);
        };
        using var preference = UsePerformanceMotion(fixture.Settings.Ui);
        var motionPolicy = ReadPerformanceMotion(fixture.Settings.Ui);
        var host = new Grid { Margin = new Thickness(0, 68, 0, 0) };
        var frame = new Frame();
        host.Children.Add(frame);
        _root.Children.Add(host);
        DetailPage? page = null;
        try
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item));
            page = (DetailPage)frame.Content;
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && page.ViewModel.StillImage is not null);
            await ResizeResponsiveAsync(page, 1240, 800);
            await UntilAsync(() =>
            {
                page.UpdateLayout();
                return Math.Abs(page.ActualWidth - 1240) < 1;
            });
            await LayoutAsync(page);

            var scroll = Get<ScrollView>(page, "Body");
            var header = Get<Border>(page, "StickyHeader");
            // 悬浮卡片初始是收起的（ActualWidth 为 0），不能拿它当滚动先决条件；这一页够长就能开始。
            await UntilAsync(() => scroll.ScrollableHeight > 400);
            // 图片晚到会在真正的滚动期里改变布局；先等这一页的卡片和图片都落定。
            await Task.Delay(1200);
            page.UpdateLayout();

            if (fixedLength) await ScrollProbeAsync(scroll, 0);
            var intervals = new List<double>(300);
            var offsets = new List<double>(301);
            var target = Math.Min(scroll.ScrollableHeight, 2700);
            var options = new ScrollingScrollOptions(ScrollingAnimationMode.Disabled);
            var requestStart = requests;
            using var resources = new ScrollProbeResources();
            var frames = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var clock = Stopwatch.StartNew();
            var startQpc = 0L;
            var last = 0L;
            var direction = 1d;
            var cycles = 0;
            var headerFlips = 0;
            var headerShown = header.Visibility == Visibility.Visible;
            var topHoldFrames = 0;
            var topHoldSince = 0L;
            var topHoldMaxMs = 0d;
            var offsetAtStart = scroll.VerticalOffset;
            var sampledDurationMs = 0d;

            void OnRendering(object? sender, object args)
            {
                if (frames.Task.IsCompleted) return;
                var now = Stopwatch.GetTimestamp();
                if (last != 0) intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                else startQpc = now;
                last = now;

                var offset = scroll.VerticalOffset;
                offsets.Add(offset);
                var bottom = scroll.ScrollableHeight;
                if (offset <= 0.5) direction = 1;
                else if (offset >= bottom - 0.5) direction = -1;
                if (!fixedLength) scroll.ScrollBy(0, direction * 18, options);
                else if (intervals.Count < 300)
                    scroll.ScrollTo(0, PerformanceProbeRules.DetailOffset(intervals.Count + 1, target), options);

                // 回到页顶时横幅是按设计先播完按钮移回的关联动画再收起，所以这里只量「在同一位置停了多久」。
                // UI 线程被占住时这段会被拉长，正常应该只有动画本身的百来毫秒。
                var shown = header.Visibility == Visibility.Visible;
                if (shown != headerShown) { headerShown = shown; headerFlips++; }
                if (scroll.VerticalOffset <= 0.5 && shown)
                {
                    if (topHoldSince == 0) topHoldSince = now;
                    topHoldFrames++;
                    topHoldMaxMs = Math.Max(topHoldMaxMs, Stopwatch.GetElapsedTime(topHoldSince, now).TotalMilliseconds);
                }
                else topHoldSince = 0;

                if (scroll.VerticalOffset <= 0.5 && direction == 1) cycles++;
                if (intervals.Count >= 300 || (!fixedLength && clock.Elapsed > TimeSpan.FromSeconds(8)))
                {
                    sampledDurationMs = clock.Elapsed.TotalMilliseconds;
                    frames.TrySetResult();
                }
            }

            CompositionTarget.Rendering += OnRendering;
            try { await frames.Task.WaitAsync(TimeSpan.FromSeconds(fixedLength ? 60 : 20)); }
            finally { CompositionTarget.Rendering -= OnRendering; }

            if (fixedLength)
                await UntilAsync(() => scroll.VerticalOffset < 1 && scroll.State == ScrollingInteractionState.Idle);
            var finalOffset = scroll.VerticalOffset;
            var settleMs = clock.Elapsed.TotalMilliseconds - sampledDurationMs;
            var counters = resources.Snapshot(requests - requestStart);
            var travel = fixedLength ? PerformanceProbeRules.Travel(offsets, 300, target, finalOffset) : (double?)null;
            var collapseClock = Stopwatch.StartNew();
            await ScrollProbeAsync(scroll, 0);
            await UntilAsync(() => header.Visibility == Visibility.Collapsed);
            var topCollapseMs = collapseClock.Elapsed.TotalMilliseconds;

            var measured = intervals.Skip(5).Order().ToArray();
            double Percentile(double ratio) => measured.Length == 0 ? 0 : measured[(int)Math.Min(measured.Length - 1, Math.Floor(measured.Length * ratio))];
            Require(motionPolicy.Equals(ReadPerformanceMotion(fixture.Settings.Ui)), "详情滚动期间动效设置发生改变");
            var evidence = new
            {
                motionImplementation = PerformanceMotionImplementation,
                motionPolicy,
                processId = Environment.ProcessId,
                frequency = Stopwatch.Frequency,
                uiThreadId = Interop.Native.GetCurrentThreadId(),
                refreshHz = _window!.RefreshHz(),
                windows = new[] { new { name = "detail-scroll", startQpc, endQpc = last } },
                frames = intervals.Count,
                fixedLength,
                intervals,
                offsets,
                finalOffset,
                settleMs,
                travel,
                counters,
                HomeMotion.AnimationsEnabled,
                page.ActualWidth,
                page.ActualHeight,
                page.XamlRoot.RasterizationScale,
                cycles,
                scrollable = scroll.ScrollableHeight,
                offsetAtStart,
                offsetAtEnd = scroll.VerticalOffset,
                frameP50Ms = Percentile(0.5),
                frameP95Ms = Percentile(0.95),
                frameMaxMs = measured.Length == 0 ? 0 : measured[^1],
                sampledDurationMs,
                slowFrameIntervalsMs = measured.Where(value => value > 33.4).ToArray(),
                framesOver16Ms = measured.Count(value => value > 16.7),
                framesOver33Ms = measured.Count(value => value > 33.4),
                framesOver100Ms = measured.Count(value => value > 100),
                stickyFlips = headerFlips,
                topHoldFrames,
                topHoldMaxMs,
                topCollapseMs,
                realNetwork = false,
                playback = false
            };
            await WritePerformanceEvidenceAsync("performance-detail-scroll.json", evidence);
            Log.Info("详情滚动性能", $"帧 {evidence.frames}，p50 {evidence.frameP50Ms:0.0}ms、"
                + $"p95 {evidence.frameP95Ms:0.0}ms、最大 {evidence.frameMaxMs:0.0}ms；"
                + $"超过 33ms {evidence.framesOver33Ms} 帧；回顶后收起 {topCollapseMs:0}ms");

            Require(evidence.frames >= 60, $"滚动帧数过少：{evidence.frames}");
            Require(evidence.stickyFlips > 0, "整个滚动过程中悬浮卡片一次都没有收放");
            Require(evidence.frameP95Ms < 40,
                $"详情竖滚帧间隔 p95 为 {evidence.frameP95Ms:0.0}ms（应在 40ms 内）");
            Require(fixture.Actions.Plays == 0, "详情滚动探针发生起播");
        }
        finally
        {
            page?.Release();
            _root.Children.Remove(host);
            ResizeInspect(1420, 980);
        }
    }
}
