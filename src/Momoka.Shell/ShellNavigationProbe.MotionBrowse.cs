using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task PerformanceMotionBrowseAsync() => MotionBrowseAsync(pointer: false);
    private Task PointerMotionBrowseAsync() => MotionBrowseAsync(pointer: true);

    private async Task MotionBrowseAsync(bool pointer)
    {
        const int total = 1000;
        using var fixture = CreateFixture();
        await fixture.SelectAsync("motion-browse.invalid");
        int requests = 0;
        var cover = pointer ? await FixtureImageAsync(170, 255) : null;
        fixture.Transport.Reply = (request, _) =>
        {
            Interlocked.Increment(ref requests);
            Require(request.Method == HttpMethod.Get, "滚动测量仅允许匿名读取");
            if (cover is not null && request.RequestUri!.AbsolutePath.Contains("/Images/Primary", StringComparison.Ordinal))
                return Task.FromResult(Picture(cover));
            if (pointer && MotionDetail(request.RequestUri!.AbsolutePath, total) is { } detail)
                return Task.FromResult(Json(detail));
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
                    Type = EmbyItemType.Movie,
                    ImageTags = pointer ? new() { ["Primary"] = "motion" } : []
                }).ToList()
            }));
        };

        using var preference = pointer ? null : UsePerformanceMotion(fixture.Settings.Ui);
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
            if (pointer)
            {
                await CheckWallPointerAsync(wall, scroll, Get<TextBlock>(page, "LibraryItemCount"));
                Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)),
                    "海报墙滚轮触发播放或服务器写入");
                return;
            }
            var motionPolicy = ReadPerformanceMotion(fixture.Settings.Ui);
            var windows = new List<object>();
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
                long started = 0, previous = 0, startQpc = 0;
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
                    else startQpc = now;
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
                Require(motionPolicy.Equals(ReadPerformanceMotion(fixture.Settings.Ui)), "千片库滚动期间动效设置发生改变");
                windows.Add(new { name = pass == 0 ? "library-warmup" : $"library-scroll-{pass}", startQpc, endQpc = previous });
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
                motionImplementation = PerformanceMotionImplementation,
                motionPolicy,
                processId = Environment.ProcessId,
                frequency = Stopwatch.Frequency,
                uiThreadId = Interop.Native.GetCurrentThreadId(),
                refreshHz = _window!.RefreshHz(),
                windows,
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

    // 真实滚轮独立运行。计时分区不用系统指针，也不在 Rendering 中枚举控件或截屏。
    private async Task CheckWallPointerAsync(ItemsView wall, ScrollView scroll, TextBlock countLabel)
    {
        var window = _window!;
        var previousTop = window.TopMost;
        var pointer = new ShellProbePointer(window.Handle);
        var moved = 0;
        var wheels = 0;
        var changes = 0;
        var trace = new List<object>();
        void RecordPointer(string phase)
        {
            var read = Native.GetCursorPos(out var cursor);
            trace.Add(new
            {
                phase,
                moved,
                changes,
                read,
                cursor.X,
                cursor.Y,
                stationary = pointer.CheckPosition(),
                blocked = HoverScrollGate.Shared.IsBlocked,
                scrolling = HoverScrollGate.ScrollingRecently(),
                scroll.VerticalOffset
            });
        }
        void Changed(ScrollView sender, object args)
        {
            changes++;
            pointer.CheckPosition();
            if (changes == 1) RecordPointer("first-scroll");
        }
        scroll.ViewChanged += Changed;
        Windows.Foundation.Point lastMove = default;
        PointerEventHandler movement = (_, args) =>
        {
            lastMove = args.GetCurrentPoint(_root).Position;
            moved++;
            RecordPointer("moved");
        };
        PointerEventHandler wheel = (_, _) => wheels++;
        _root.AddHandler(UIElement.PointerMovedEvent, movement, true);
        wall.AddHandler(UIElement.PointerWheelChangedEvent, wheel, true);
        try
        {
            window.TopMost = true;
            trace.Add(new { requested = window.Handle.ToInt64(), foreground = Native.GetForegroundWindow().ToInt64() });
            await FocusPointerWindowAsync(pointer, countLabel);
            trace.Add(new { pid = Environment.ProcessId, foreground = Native.GetForegroundWindow().ToInt64() });
            await UntilAsync(() => Math.Abs(_root.ActualWidth - 1060) < 1 && Math.Abs(_root.ActualHeight - 820) < 1);
            await LayoutAsync(wall);
            PosterCard? candidate = null;
            await UntilAsync(() =>
            {
                if (HomeMotion.CurrentBoard(wall) is not null || scroll.State != ScrollingInteractionState.Idle) return false;
                var visible = Bounds(wall, _root);
                candidate = Posters().FirstOrDefault(p =>
                {
                    var rect = Bounds(Get<FrameworkElement>(p, "Art"), _root);
                    return p.Card?.Poster is not null && rect.Width > 70 && rect.Height > 90 && rect.Left >= visible.Left + 40
                        && rect.Right < visible.Right && rect.Top >= visible.Top && rect.Bottom < visible.Bottom
                        && VisualTreeHelper.FindElementsInHostCoordinates(new Windows.Foundation.Point(rect.Left + 34, rect.Top + 45), _root).Contains(p);
                });
                return candidate is not null;
            });
            var first = candidate!;
            var viewport = Bounds(wall, _root);
            var originalCard = first.Card;
            var art = Bounds(Get<FrameworkElement>(first, "Art"), _root);
            var origin = new NativePoint();
            Require(Native.ClientToScreen(window.Handle, ref origin), "无法换算实际窗口原点");
            var scale = _root.XamlRoot.RasterizationScale;
            var point = new NativePoint
            {
                X = origin.X + (int)Math.Round((art.Left + 22) * scale),
                Y = origin.Y + (int)Math.Round((art.Top + 45) * scale)
            };
            var started = Stopwatch.StartNew();
            if (ShellProbePointer.At(point)) point.X += 12;
            await MoveAsync(point, first);
            await UntilAsync(() => Get<bool>(first, "_hovered"));
            Guard(point);
            Record("entered", first);
            await Task.Delay(235);
            Record("settled", first);
            Require(Get<Border>(first, "HoverShade").Opacity > .75, "悬停未亮遮罩");
            await CaptureAsync("before");
            // 拍屏可能占去部分静止窗口，再实移一小段，滚轮不能误发给已经弹出的预览。
            point.X += 6;
            await MoveAsync(point, first);
            Require(pointer.Pin(point, out var actual), "滚轮前未确认指针实际落点");
            var before = scroll.VerticalOffset;
            var local = new Windows.Foundation.Point((actual.X - origin.X) / scale, (actual.Y - origin.Y) / scale);
            for (var i = 0; i < 12; i++)
            {
                Guard(point);
                RequireStationary(point);
                Require(VisualTreeHelper.FindElementsInHostCoordinates(local, _root).Contains(wall), "滚轮目标已离开海报墙");
                var count = changes;
                var start = scroll.VerticalOffset;
                Require(!Get<bool>(first, "_previewOpen"), "滚轮目标已被预览覆盖");
                Require(MusicVolumeInput.Wheel(-120, false), "滚轮未送达");
                // ScrollPresenter 能在合成层消费滚轮，不保证冒泡。要求目标墙实收 ViewChanged 且位移增加。
                await UntilAsync(() => changes > count && scroll.VerticalOffset > start);
                if (scroll.VerticalOffset < before + art.Height - 110) continue;
                await UntilAsync(() => scroll.State == ScrollingInteractionState.Idle);
                trace.Add(new { notch = i + 1, scroll.VerticalOffset, wheels, changes });
                if (Posters().Any(p => !ReferenceEquals(p.Card, originalCard)
                    && Bounds(Get<FrameworkElement>(p, "Art"), _root).Contains(local))) break;
            }
            Require(scroll.VerticalOffset > before && changes > 0, "目标墙未发生实际滚动");
            RecordPointer("end-wheel");
            await Task.Delay(620);
            RecordPointer("settled-wheel");
            Guard(point);
            RequireStationary(point);
            var active = Posters().Where(p => Get<bool>(p, "_hovered")).ToArray();
            Require(active.Length == 1, $"滚轮停下有 {active.Length} 个悬停项");
            var current = active.Single();
            var hit = Get<FrameworkElement>(current, "Root");
            var rect = Bounds(hit, _root);
            Record("after-wheel", current);
            var dwell = Get<PosterHoverDwell>(current, "_hoverDwell");
            Require(rect.Contains(local) && !ReferenceEquals(current.Card, originalCard)
                && Get<Border>(current, "HoverShade").Opacity > .75 && !Get<bool>(current, "_previewOpen")
                && !dwell.IsPending && !dwell.IsReady && HoverScrollGate.Shared.IsBlocked,
                "滚动落定的遮罩位置、计时或预览不符合预期");
            await CaptureAsync("after");
            var next = Bounds(Get<FrameworkElement>(current, "Art"), _root);
            point.X = origin.X + (int)Math.Round((next.Left + 32) * scale);
            point.Y = origin.Y + (int)Math.Round((Math.Max(next.Top, viewport.Top) + 35) * scale);
            started.Restart();
            await MoveAsync(point, current);
            Require(pointer.Pin(point, out _), "新卡上的指针未停稳");
            // 分开记录首次观察到静止计时完成、弹出及资料到达，轮询间隔不能当作计时器精度。
            await UntilAsync(() => dwell.IsReady);
            Record("dwell-observed", current);
            Require(started.ElapsedMilliseconds >= PosterHoverDwell.DelayMs && !HoverScrollGate.Shared.IsBlocked,
                "实际指针移动后未满静止时间就触发了预览，或滚动仍在抑制预览");
            await UntilAsync(() => Get<bool>(current, "_previewOpen")
                && Get<Microsoft.UI.Xaml.Controls.Primitives.Popup>(current, "_previewHost").IsOpen);
            Record("preview-open", current);
            await LayoutAsync(Get<CardPreview>(current, "_preview"));
            Require(current.Card is { PreviewDetailsLoaded: true } card
                && card.Item.Overview?.StartsWith(card.Item.Name + "讲述", StringComparison.Ordinal) == true,
                "悬停预览没有补读当前匿名影片的概要");
            await CaptureAsync("preview");
            await WritePerformanceEvidenceAsync("wall-pointer.json", new { moved, wheels, changes, trace, handle = window.Handle.ToInt64() });

            void Record(string label, PosterCard card)
            {
                var transform = Get<CompositeTransform>(card, "CardMotion");
                var shade = Get<Border>(card, "HoverShade").Opacity;
                var state = Get<PosterHoverDwell>(card, "_hoverDwell");
                trace.Add(new
                {
                    label,
                    moved,
                    wheels,
                    ms = started.Elapsed.TotalMilliseconds,
                    scroll.VerticalOffset,
                    state.IsPending,
                    state.IsReady,
                    blocked = HoverScrollGate.Shared.IsBlocked,
                    card.Card?.Title,
                    shade,
                    transform.ScaleX,
                    transform.ScaleY,
                    preview = Get<bool>(card, "_previewOpen")
                });
                Require(transform.ScaleX == 1 && transform.ScaleY == 1, "悬停或滚动放大了海报");
            }
            async Task CaptureAsync(string phase)
            {
                Guard(point);
                RequireStationary(point);
                await CompositionPlaybackProbe.SaveScreenAsync(window,
                    Path.Combine(_options.Paths.LogDirectory, $"wall-pointer-{phase}-screen.png"), validateEdges: false);
                Guard(point);
                RequireStationary(point);
            }
        }
        catch (Exception error)
        {
            await WritePerformanceEvidenceAsync("wall-pointer-failure.json", new { moved, wheels, changes, scroll.VerticalOffset, trace, error = error.ToString() });
            throw;
        }
        finally
        {
            _root.RemoveHandler(UIElement.PointerMovedEvent, movement);
            scroll.ViewChanged -= Changed;
            wall.RemoveHandler(UIElement.PointerWheelChangedEvent, wheel);
            try { pointer.Dispose(); }
            finally { window.TopMost = previousTop; }
        }

        void RequireStationary(NativePoint target) => Require(pointer.CheckPosition() && ShellProbePointer.At(target), "指针已被移动，停止本次输入");

        IEnumerable<PosterCard> Posters() => Descendants(wall).OfType<PosterCard>().Where(p => p.IsLoaded && p.Card is not null);
        void Guard(NativePoint target) => Require(pointer.Owns(target), "目标不在本次探针前台窗口，停止输入");
        async Task MoveAsync(NativePoint target, PosterCard expected)
        {
            Guard(target);
            var count = moved;
            var origin = new NativePoint();
            Require(Native.ClientToScreen(window.Handle, ref origin), "无法读取客户区");
            var scale = _root.XamlRoot.RasterizationScale;
            var local = new Windows.Foundation.Point((target.X - origin.X) / scale, (target.Y - origin.Y) / scale);
            await UntilAsync(() => VisualTreeHelper.FindElementsInHostCoordinates(local, _root).Contains(wall));
            Guard(target);
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(local, _root).ToArray();
            trace.Add(new
            {
                screenX = target.X, screenY = target.Y, localX = local.X, localY = local.Y,
                scale,
                bounds = Bounds(wall, _root).ToString(),
                hits = hits.Select(h => h.GetType().Name).ToArray()
            });
            Require(hits.Contains(wall) && hits.Contains(expected), "指针目标没有命中海报墙和目标卡片");
            Require(pointer.TryMove(target), "指针移动被拒绝");
            // 激活、排版和前一次输入也会补发 PointerMoved，只有本次目标的事件与系统位置都对才可继续。
            for (var i = 0; i < 16; i++)
            {
                Guard(target);
                Require(Native.GetCursorPos(out var at), "读取实际指针失败");
                var arrived = Math.Abs(at.X - target.X) <= 1 && Math.Abs(at.Y - target.Y) <= 1;
                var received = moved > count && Math.Abs(lastMove.X - local.X) * scale <= 1
                    && Math.Abs(lastMove.Y - local.Y) * scale <= 1;
                if (i == 0 || i == 15 || arrived && received)
                    trace.Add(new { i, moved, actualX = at.X, actualY = at.Y, lastMove.X, lastMove.Y, arrived, received });
                if (arrived && received) return;
                await Task.Delay(16);
            }
            throw new InvalidOperationException("XAML 指针未到位");
        }
    }
}
