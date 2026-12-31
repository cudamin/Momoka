using System.Diagnostics;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 从正式 Shell 的货架按钮、已实现的 ItemContainer 和返回按钮走完同一张封面的往返。
    private async Task PosterRoundTripsAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Settings.Ui.ShowHomeBanner = false;
        var libraries = Enumerable.Range(0, 4).Select(i => ProbeLibrary("fly-library-" + i, "匿名库 " + i)).ToArray();
        foreach (var library in libraries) fixture.Session.Capture().Bind(library);
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in fixture.Settings.Ui.HomeRows)
            row.Visible = row.Key == HomeLayout.Libraries || libraries.Any(library => row.Key == HomeLayout.LibraryKey(library));
        var groups = libraries.Select((_, i) => HomeMovies($"fly-{i}-", 50)).ToArray();
        var marked = await CoverMarkedImageAsync(260, 375);
        var neutral = await FixtureImageAsync(260, 375);
        var homeId = groups[1][1].Id;
        const int libraryIndex = 15;
        var libraryId = groups[0][libraryIndex].Id;
        fixture.Transport.Reply = WithImages(path => path.Contains("/Images/Primary", StringComparison.Ordinal)
            && (path.Contains("/" + homeId + "/", StringComparison.Ordinal) || path.Contains("/" + libraryId + "/", StringComparison.Ordinal))
            ? marked : neutral, (request, path) =>
        {
            if (path.EndsWith("/Views", StringComparison.Ordinal)) return Json(new { Items = libraries, TotalRecordCount = libraries.Length });
            var index = Array.FindIndex(libraries, entry => entry.Id == Query(request, "ParentId"));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Json(groups[Math.Max(0, index)].Take(6));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Json(new ItemsResult());
            if (path.EndsWith("/Items", StringComparison.Ordinal))
            {
                if (index < 0) return Json(new ItemsResult());
                var start = int.Parse(Query(request, "StartIndex") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                var limit = int.Parse(Query(request, "Limit") ?? "30", System.Globalization.CultureInfo.InvariantCulture);
                return Json(new ItemsResult { Items = groups[index].Skip(start).Take(limit).ToList(), TotalRecordCount = groups[index].Length });
            }
            return groups.SelectMany(group => group).FirstOrDefault(item => path.EndsWith("/Items/" + item.Id, StringComparison.Ordinal)) is { } movie
                ? Json(movie) : null;
        }, "封面往返只允许读取匿名片库");
        var shell = DiscoveryShell(fixture);
        fixture.Actions.CaptureOpen = shell.OpenItem;
        var frame = shell.Pages;
        var window = _window!;
        var handle = window.Handle;
        var topMost = window.TopMost;
        var failures = new List<string>();
        var notes = new List<object>();
        var stage = "home";
        var screen = Environment.GetEnvironmentVariable("MOMOKA_PROBE_COVER_FRAMES") == "1";
        var selected = ConnectedPosterContinuity.SelectRoundTrip(
            Environment.GetEnvironmentVariable("MOMOKA_PROBE_COVER_CASE"), screen);
        using var preference = UsePerformanceMotion(fixture.Settings.Ui);
        var enabled = HomeMotion.ConnectedAnimationsEnabled;
        var sink = NavigationTiming.Enabled ? null : new BrowseTimingSink();
        if (sink is not null) NavigationTiming.Start(new NavigationTimingRecorder(sink));
        _root.Children.Add(shell);
        try
        {
            ResizeProbeClient(1280, 800);
            if (screen) window.TopMost = true;
            await LayoutAsync(shell);
            Require(frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries, null), new SuppressNavigationTransitionInfo()), "无法进入主页");
            var home = (HomePage)frame.Content;
            var scroller = Get<ScrollView>(home, "Scroller");
            await UntilAsync(() => home.IsReady && !home.ViewModel.Busy && scroller.ScrollableHeight > 300, 240);
            await LayoutAsync(home);
            await ScrollProbeAsync(scroller, Math.Min(470, scroller.ScrollableHeight));
            await UntilAsync(() => scroller.State == ScrollingInteractionState.Idle);
            notes.Add(new { scroller.VerticalOffset, scroller.ScrollableHeight, groups = home.ViewModel.Shelves.Select(s => s.Cards.Select(c => c.Item.Id).ToArray()).ToArray() });
            for (var i = 0; i < 3; i++)
            {
                stage = "home-" + i;
                await UntilAsync(() => FindCard(home, homeId) is { PosterArrivalRunning: false } p && CardDetailTransition.ArrangedImage(p.ConnectedPoster), 180);
                var tile = FindCard(home, homeId)!;
                if (i == 1)
                {
                    var strip = Descendants(home).OfType<ShelfStrip>().Single(s => Descendants(s).Contains(tile));
                    var horizontal = Get<ScrollView>(strip, "Scroller");
                    horizontal.ScrollTo(Math.Min(110, horizontal.ScrollableWidth), 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                    await ScrollProbeAsync(scroller, 555);
                    await UntilAsync(() => horizontal.State == ScrollingInteractionState.Idle && scroller.State == ScrollingInteractionState.Idle);
                }
                var button = Descendants(home).OfType<Button>().Single(b => ReferenceEquals(b.Content, tile));
                if (selected is null || selected == stage)
                    await RoundTripAsync(home, tile, () => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke());
            }
            ResizeProbeClient(1280, 800);
            await LayoutAsync(home);
            stage = "library";
            var request = fixture.LibraryRoot(libraries[0].Name, libraries[0].Id, "movies", fixture.Session.Capture());
            Require(frame.Navigate(typeof(LibraryPage), request, new SuppressNavigationTransitionInfo()), "无法进入匿名媒体库");
            for (var i = 0; i < 3; i++)
            {
                stage = "library-" + i;
                var page = (LibraryPage)frame.Content;
                var wall = Get<ItemsView>(page, "CardWall");
                await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count > libraryIndex
                    && wall.ScrollView is { ScrollableHeight: > 0 }, 240);
                notes.Add(new { stage, ready = true, page.ViewModel.Cards.Count });
                var index = page.ViewModel.Cards.ToList().FindIndex(card => card.Item.Id == libraryId);
                Require(index >= 0, "中段卡片缺失");
                if (i == 0) wall.StartBringItemIntoView(index, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .5 });
                var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
                await UntilAsync(() => repeater.TryGetElement(index) is ItemContainer && wall.ScrollView!.State == ScrollingInteractionState.Idle
                    && FindCard(page, libraryId) is { PosterArrivalRunning: false } p && CardDetailTransition.ArrangedImage(p.ConnectedPoster), 240);
                notes.Add(new { stage, index, wall.ScrollView!.VerticalOffset });
                var cell = (ItemContainer)repeater.TryGetElement(index);
                var tile = Descendants(cell).OfType<PosterCard>().Single();
                Require(cell.Focus(FocusState.Keyboard), "无法聚焦实际海报");
                await UntilAsync(() => wall.CurrentItemIndex == index && wall.ScrollView!.State == ScrollingInteractionState.Idle);
                if (selected is null || selected == stage)
                    await RoundTripAsync(page, tile, () => new ItemContainerAutomationPeer(cell).Invoke());
            }
            Require(fixture.Actions.Plays == 0 && fixture.Actions.Opened == (selected is null ? 6 : 1), "海报往返误起播或重复导航");
            Require(failures.Count == 0, string.Join("；", failures));
        }
        finally
        {
            window.TopMost = topMost;
            if (sink is not null) NavigationTiming.Stop();
            CardDetailTransition.Cancel(frame);
            Call(shell, "ReleaseContent");
            frame.Content = null;
            fixture.Actions.CaptureOpen = null;
            Get<DispatcherTimer>(shell, "_toast").Stop();
            _root.Children.Remove(shell);
            await WritePerformanceEvidenceAsync("poster-trips.json", new { stage, enabled, screen, selected, notes, events = sink?.Snapshot(), failures, fixture.Actions.Plays, fixture.Actions.Opened });
        }

        PosterCard? FindCard(FrameworkElement page, string id) => Descendants(page).OfType<PosterCard>()
            .FirstOrDefault(card => card.Card?.Item.Id == id && card.ConnectedPoster.XamlRoot == _root.XamlRoot);

        async Task RoundTripAsync(Page page, PosterCard tile, Action open)
        {
            await Task.Delay(480);
            var id = tile.Card!.Item.Id;
            var identity = tile.Card.Item.IdentityKey;
            var from = Bounds(tile.ConnectedPosterSurface, _root);
            var observations = new List<object>();
            var receipts = new List<CardDetailTransitionReceipt>();
            var start = Stopwatch.GetTimestamp();
            var returnAt = 0L;
            Action? detach = null;
            var current = stage;
            var resize = current == "home-2";
            var continuity = new List<object>();
            var opening = true;
            var prefix = "poster-" + current;
            var samples = new List<object>();
            void Navigating(object sender, Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs args)
            {
                observations.Add(new { at = Stopwatch.GetTimestamp(), mode = args.NavigationMode.ToString(), prepared = CardDetailTransition.IsPrepared(frame, args.Parameter), returning = CardDetailTransition.Returning(frame) });
                detach ??= CardDetailTransition.Observe(frame, receipt =>
                {
                    receipts.Add(receipt);
                    observations.Add(new { at = Stopwatch.GetTimestamp(), receipt, reason = receipt.Reason.ToString() });
                });
            }
            void Sample(object? sender, object args)
            {
                var at = Stopwatch.GetTimestamp();
                var active = frame.Content as FrameworkElement;
                var source = active is HomePage ? tile : null;
                if (active is LibraryPage library)
                {
                    var wall = Get<ItemsView>(library, "CardWall");
                    if (Descendants(wall).OfType<ItemsRepeater>().FirstOrDefault()?.TryGetElement(libraryIndex) is ItemContainer container)
                        source = Descendants(container).OfType<PosterCard>().FirstOrDefault(p => p.Card?.Item.Id == id);
                }
                var surface = (active as DetailPage)?.ConnectedPosterSurface ?? source?.ConnectedPosterSurface;
                var box = surface?.XamlRoot is null ? default : Bounds(surface, _root);
                var scroll = active is HomePage h ? Get<ScrollView>(h, "Scroller") : active is LibraryPage l ? Get<ItemsView>(l, "CardWall").ScrollView : null;
                samples.Add(new
                {
                    at,
                    active = active?.GetType().Name,
                    samePage = ReferenceEquals(active, page),
                    sameCard = ReferenceEquals(source, tile),
                    pending = source?.Card?.ImagePending,
                    offset = scroll?.VerticalOffset,
                    box.X,
                    box.Y,
                    box.Width,
                    box.Height,
                    pose = scroll?.State.ToString(),
                    started = CardDetailTransition.Started(frame),
                    returning = CardDetailTransition.Returning(frame)
                });
            }
            void Departed(object sender, RoutedEventArgs args) => observations.Add(new { at = Stopwatch.GetTimestamp(), stage = "unloaded", host = page.Frame is not null, attached = page is LibraryPage l && Get<ItemsView>(l, "CardWall").ItemsSource is not null });
            var client = window.ClientSize;
            var frames = new List<(CompositionPlaybackProbe.MotionScreenFrame Frame, MotionCaptureTiming Timing, string Direction)>();
            var scale = _root.XamlRoot.RasterizationScale;
            // 只拍本窗口内红条经过的区域。自有像素留到双向都结束再编码，以免 GC 打断飞行。
            var width = Math.Min(client.Width, (int)((Math.Max(390, from.Left + 45) + 42) * scale));
            var height = Math.Min(client.Height, (int)((Math.Max(427, from.Bottom) + 85) * scale));
            var region = new MotionCaptureRegion(new((int)(238 * scale), (int)(65 * scale), width - 1, height - 1), 0);
            var w = width - region.Area.Left;
            var h = height - region.Area.Top;
            var buffers = screen ? new MotionFrameBuffers(w, h, Math.Min(300, 126 * 1024 * 1024 / (w * h * 4 + 128))) : null;
            var endpoints = new List<object>();
            var deferredCollection = false;
            if (screen)
            {
                // 只在非计时的采屏预热期回收上一段已写出的位图，减少 LOH 干扰。
                await Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); });
                await WaitForDiagnosticsFrameAsync();
                RequireIslandMatchesClient();
            }
            try
            {
                page.Unloaded += Departed;
                frame.Navigating += Navigating;
                if (screen) CompositionTarget.Rendering += Sample;
                if (screen) deferredCollection = GC.TryStartNoGCRegion(96L * 1024 * 1024, disallowFullBlockingGC: true);
                await TravelAsync("forward", open, () => frame.Content is DetailPage { IsReady: true } detail && detail.ViewModel.CurrentItem?.IdentityKey == identity);
                if (resize)
                {
                    ResizeProbeClient(1140, 740);
                    await LayoutAsync(shell);
                    await Task.Delay(260);
                }
                opening = false;
                var back = Get<Button>(shell, "BackButton");
                Require(back.IsEnabled && back.IsLoaded, "返回按钮不可用");
                await TravelAsync("return", () => ((IInvokeProvider)new ButtonAutomationPeer(back).GetPattern(PatternInterface.Invoke)).Invoke(),
                    () => frame.Content is Page active && active.GetType() == page.GetType() && FindCard(active, id) is { PosterArrivalRunning: false } p
                        && p.Card?.Item.IdentityKey == identity && CardDetailTransition.ArrangedImage(p.ConnectedPoster));
                var arrived = FindCard((Page)frame.Content, id)!;
                Require(arrived.ConnectedPosterSurface.Opacity == 1 && arrived.IsHitTestVisible, "返回卡片未恢复可见与命中");
                if (frame.Content is LibraryPage returned)
                {
                    var wall = Get<ItemsView>(returned, "CardWall");
                    var cell = Descendants(wall).OfType<ItemsRepeater>().First().TryGetElement(libraryIndex);
                    Require(ReferenceEquals(FocusManager.GetFocusedElement(returned.XamlRoot), cell)
                        && wall.CurrentItemIndex == libraryIndex, "返回未保留打开卡片的键盘焦点");
                }
                var to = Bounds(arrived.ConnectedPosterSurface, _root);
                endpoints.Add(new { from.X, from.Y, endX = to.X, endY = to.Y, samePage = ReferenceEquals(frame.Content, page), sameCard = ReferenceEquals(arrived, tile) });
                if (!resize && (Math.Abs(from.X - to.X) > 2 || Math.Abs(from.Y - to.Y) > 2)) failures.Add(current + " 返回后原卡位置改变");
            }
            finally
            {
                if (screen) CompositionTarget.Rendering -= Sample;
                page.Unloaded -= Departed;
                frame.Navigating -= Navigating;
                detach?.Invoke();
                if (deferredCollection)
                {
                    try { GC.EndNoGCRegion(); }
                    catch (InvalidOperationException) { deferredCollection = false; }
                }
                var pixels = new List<object>();
                foreach (var (shot, timing, direction) in frames)
                {
                    var file = $"{prefix}-{direction}-{timing.Index:000}-screen.png";
                    var marker = ReadSubscriptionMarker(timing, shot.Pixels, region.Area, minimumRed: 90);
                    pixels.Add(new { direction, file, shot.Pixels.At, marker, shot.Diagnostic });
                    await shot.SaveAsync(Path.Combine(_options.Paths.LogDirectory, file));
                }
                await WritePerformanceEvidenceAsync(prefix + ".json", new { start, returnAt, frequency = Stopwatch.Frequency, observations, endpoints, samples, pixels, region, continuity, deferredCollection });
                notes.Add(new { current, receipts, endpoints });
            }

            async Task TravelAsync(string direction, Action invoke, Func<bool> ready)
            {
                using var stop = new CancellationTokenSource();
                var epoch = Stopwatch.GetTimestamp();
                double Time(long qpc) => Stopwatch.GetElapsedTime(epoch, qpc).TotalMilliseconds;
                var source = screen ? SubscriptionMarkerBounds(opening ? tile.ConnectedPosterSurface : ((DetailPage)frame.Content).ConnectedPosterSurface) : default;
                double invokeAt = 0, settledAt = 0;
                var count = 0;
                var sampler = screen ? MotionScreenSampler.RunAsync(
                    () => CompositionPlaybackProbe.CaptureMotionFrame(handle, Stopwatch.GetTimestamp(), region, buffers),
                    (shot, timing) => { frames.Add((shot, timing, direction)); Interlocked.Increment(ref count); },
                    () => Time(Stopwatch.GetTimestamp()), 2300, 1, stop.Token) : null;
                try
                {
                    if (sampler is not null) await UntilAsync(() => Volatile.Read(ref count) >= 2);
                    using var process = Process.GetCurrentProcess();
                    var cpu = process.TotalProcessorTime;
                    using var stats = new ScrollProbeResources();
                    var input = Stopwatch.GetTimestamp();
                    invokeAt = Time(input);
                    if (opening) start = input;
                    else returnAt = input;
                    invoke();
                    var invoked = Stopwatch.GetTimestamp();
                    await UntilAsync(ready, 240);
                    var loaded = Stopwatch.GetTimestamp();
                    if (enabled && detach is not null)
                        await UntilAsync(() => receipts.Any(r => r.Direction == direction && r.Terminal)
                            || !opening && !CardDetailTransition.Returning(frame), 180);
                    process.Refresh();
                    var settled = Stopwatch.GetTimestamp();
                    settledAt = Time(settled);
                    endpoints.Add(new { direction, input, invoked, loaded, settled, resources = stats.Snapshot(0), cpu = (process.TotalProcessorTime - cpu).TotalMilliseconds });
                    await Task.Delay(resize && !opening ? 650 : 180);
                    if (enabled && receipts.Count(r => r.Direction == direction && r.Started && r.Completed) != 1) failures.Add(current + " " + direction + " 未完成关联动画");
                    if (!enabled && receipts.Count > 0) failures.Add(current + " 禁用时仍启动关联动画");
                }
                finally
                {
                    stop.Cancel();
                    if (sampler is not null) await sampler;
                }
                if (screen && enabled)
                {
                    var target = SubscriptionMarkerBounds(opening ? ((DetailPage)frame.Content).ConnectedPosterSurface
                        : FindCard((Page)frame.Content, id)!.ConnectedPosterSurface);
                    var markers = frames.Where(f => f.Direction == direction)
                        .Select(f => ReadSubscriptionMarker(f.Timing, f.Frame.Pixels, region.Area, minimumRed: 90)).ToArray();
                    var tolerance = (int)Math.Ceiling(4 * scale);
                    var decision = opening && page is HomePage
                        ? ConnectedPosterContinuity.Evaluate(markers, source, target, invokeAt, settledAt, positionTolerance: tolerance)
                        : ConnectedPosterContinuity.EvaluateDirect(markers, source, target, invokeAt, settledAt, tolerance);
                    continuity.Add(new { direction, source, target, invokeAt, settledAt, decision });
                    if (decision.Outcome != "passed") failures.Add(current + " " + direction + " " + decision.Reason);
                }
            }
        }
    }
}
