using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task PerformancePostersAsync() => PosterMotionAsync(screen: false);
    private Task MotionPostersAsync() => PosterMotionAsync(screen: true);

    // 仅匿名 HTTP 取图端替换。媒体库分页、海报到达、绑定、可见性、解码与焦点走正式路径。
    private async Task PosterMotionAsync(bool screen)
    {
        const string library = "apng-library";
        const int count = 6;
        const int steadyMs = 6000;
        using var fixture = CreateFixture();
        var movie = Enumerable.Range(1, 30).Select(index => new EmbyItem
        {
            Id = $"apng-{index:00}",
            Name = $"匿名影片 {index:00}",
            Type = EmbyItemType.Movie,
            ImageTags = index <= count ? new() { ["Primary"] = "motion-v1" } : []
        }).ToArray();
        var image = PosterMotionFixture.Create();
        int downloads = 0;
        fixture.Transport.Reply = WithImages(_ =>
        {
            Interlocked.Increment(ref downloads);
            return image;
        }, (request, path) => Query(request, "ParentId") == library && path.EndsWith("/Items", StringComparison.Ordinal)
            ? Json(new { Items = Query(request, "Limit") == "0" ? [] : movie, TotalRecordCount = movie.Length })
            : null, "动态海报只允许匿名只读请求");
        await fixture.SelectAsync("motion-posters.invalid");
        using var preference = UsePerformanceMotion(fixture.Settings.Ui);
        var policy = ReadPerformanceMotion(fixture.Settings.Ui);
        var animated = HomeMotion.DecorativeAnimationsEnabled;
        var composed = animated && HomeMotion.HardwareAccelerationRequested;
        bool Playing(PosterMotionRead a, PosterMotionRead b, long start) => composed
            ? a.ComposedUntil(b, start) : a.ValidUntil(b, animated, start);
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var frame = AddProbeFrame();
        var errors = new List<string>();
        var windows = new List<object>();
        var stages = new List<object>();
        var switches = new List<object>();
        var stills = new List<object>();
        var resizes = new List<object>();
        var output = screen ? "motion-posters.json" : "performance-posters.json";
        try
        {
            ResizeProbeClient(1100, 760);
            _window!.Activate();
            await UntilAsync(() => Math.Abs(_root.ActualWidth - 1100) < 1 && Math.Abs(_root.ActualHeight - 760) < 1);
            var request = fixture.LibraryRoot("匿名动态封面", library, "movies", fixture.Session.Capture());
            using var initial = new ScrollProbeResources();
            var navigation = Stopwatch.GetTimestamp();
            Require(frame.Navigate(typeof(LibraryPage), request), "无法进入匿名动态海报媒体库");
            var page = (LibraryPage)frame.Content;
            var wall = Get<ItemsView>(page, "CardWall");
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == movie.Length
                && wall.ScrollView is { ScrollableHeight: > 0 }, 240);
            var scroll = wall.ScrollView!;
            var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
            var interactive = Stopwatch.GetTimestamp();
            var covers = await ReadCoversAsync();
            var arrived = Stopwatch.GetTimestamp();
            var second = (ItemContainer)repeater.TryGetElement(1);
            Require(second.Focus(FocusState.Keyboard), "第二张原生海报未获得键盘焦点");
            await UntilAsync(() => Focused() && scroll.State == ScrollingInteractionState.Idle);
            var focused = Stopwatch.GetTimestamp();
            await Task.Delay(1800);
            var prepared = Stopwatch.GetTimestamp();
            var setup = initial.Snapshot(downloads);
            windows.Add(new { name = "posters-open", startQpc = navigation, endQpc = prepared });
            stages.Add(new
            {
                stage = "open",
                navigation,
                interactive,
                arrived,
                focused,
                prepared,
                setup,
                actualWidth = page.ActualWidth,
                actualHeight = page.ActualHeight,
                geometry = covers.Select(c => new
                {
                    c.ConnectedPoster.ActualWidth,
                    c.ConnectedPoster.ActualHeight,
                    stretch = c.ConnectedPoster.Stretch.ToString(),
                    visibleDip2 = VisibleArea(c.ConnectedPoster, _root)
                }).ToArray()
            });

            var before = ReadPosters(covers);
            var initialRequests = downloads;
            var wasFocused = Focused();
            using var live = new ScrollProbeResources();
            var startQpc = Stopwatch.GetTimestamp();
            object? capture = null;
            // 性能窗内不订阅 Rendering，也不遍历控件。停在同一屏，只保留正常播放所需的帧回调。
            if (screen) capture = await CapturePosterFramesAsync(covers[0], animated, errors);
            else await Task.Delay(steadyMs);
            var endQpc = Stopwatch.GetTimestamp();
            var counters = live.Snapshot(downloads - initialRequests);
            var after = ReadPosters(covers);
            var remainsFocused = Focused();
            windows.Add(new { name = screen ? "posters-screen" : "posters-steady", startQpc, endQpc });
            stages.Add(new
            {
                stage = "visible",
                before,
                after,
                wasFocused,
                remainsFocused,
                startQpc,
                endQpc,
                elapsedMs = Stopwatch.GetElapsedTime(startQpc, endQpc).TotalMilliseconds,
                counters,
                capture
            });
            if (!wasFocused || !remainsFocused) errors.Add("播放中丢失键盘焦点");
            if (initialRequests != downloads) errors.Add("稳定窗口内发生额外图片读取");
            for (var i = 0; i < count; i++)
                if (!Playing(before[i], after[i], startQpc))
                    errors.Add($"第 {i + 1} 张播放路径或工作量不符 {before[i].ActualPath} / {after[i].ActualPath} / {after[i].FallbackReason}");
            if (screen) await SaveProbeScreenAsync("motion-posters-visible-screen.png");

            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await UntilAsync(() => scroll.VerticalOffset > scroll.ViewportHeight && scroll.State == ScrollingInteractionState.Idle);
            var left = Stopwatch.GetTimestamp();
            var offBefore = ReadPosters(covers);
            using var parked = new ScrollProbeResources();
            var idleStart = Stopwatch.GetTimestamp();
            await Task.Delay(950);
            var idleEnd = Stopwatch.GetTimestamp();
            var idle = parked.Snapshot(downloads - initialRequests);
            var offAfter = ReadPosters(covers);
            windows.Add(new { name = "posters-offscreen", startQpc = idleStart, endQpc = idleEnd });
            stages.Add(new { stage = "offscreen", left, scroll.VerticalOffset, offBefore, offAfter, idle });
            for (var i = 0; i < count; i++)
                if (offAfter[i].ActualPath != "Static" || offAfter[i].ReservedBytes != 0 || offAfter[i].Layer
                    || offAfter[i].Starts != offAfter[i].Stops
                    || offBefore[i].PaintedFrames != offAfter[i].PaintedFrames || offBefore[i].DecodedFrames != offAfter[i].DecodedFrames
                    || offBefore[i].ReusedFrames != offAfter[i].ReusedFrames)
                    errors.Add($"第 {i + 1} 张离屏后仍在播放或持有预算");
            if (screen)
            {
                await SaveProbeScreenAsync("motion-posters-away-screen.png");
                await ScrollProbeAsync(scroll, 0);
                var restored = await ReadCoversAsync();
                await Task.Delay(1800);
                var again = ReadPosters(restored);
                var current = (ItemContainer)repeater.TryGetElement(1);
                bool CurrentFocused() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), current)
                    && current.FocusState == FocusState.Keyboard && wall.CurrentItemIndex == 1;
                stages.Add(new
                {
                    stage = "restored",
                    again,
                    reused = restored.Zip(covers, (a, b) => ReferenceEquals(a, b)).ToArray(),
                    sameContainer = ReferenceEquals(current, second),
                    focused = CurrentFocused()
                });
                if (!after.Select(x => (x.Id, x.ActualPath)).SequenceEqual(again.Select(x => (x.Id, x.ActualPath))))
                    errors.Add("重新进屏后海报身份或路径发生变化");
                await SaveProbeScreenAsync("motion-posters-return-screen.png");
                // 同档切换与取消原生交接只在实屏轮末尾做，不进入性能窗口，也不改夹具偏好。
                if (animated)
                {
                    await VerifyPosterSwitchesAsync(frame, restored, switches, errors);
                    // 保留原流程回场时的焦点真值，单独给两种偏好建立相同的键盘前置。
                    Require(Descendants(current).Contains(restored[1]) && (CurrentFocused() || current.Focus(FocusState.Keyboard)),
                        "第二张聚焦海报已被替换或无法取得键盘焦点");
                    await UntilAsync(CurrentFocused);
                    bool FocusedAt(int index) => repeater.TryGetElement(index) is ItemContainer item
                        && item.FocusState == FocusState.Keyboard && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), item)
                        && wall.CurrentItemIndex == index;
                    async Task FocusAtAsync(int index)
                    {
                        Require(repeater.TryGetElement(index) is ItemContainer item && Descendants(item).Contains(restored[index])
                            && item.Focus(FocusState.Keyboard), "未能将键盘焦点移到静图对照卡");
                        await UntilAsync(() => FocusedAt(index));
                        await Task.Delay(250);
                    }
                    await VerifyStoppedPostersAsync(restored, gpu, FocusedAt, FocusAtAsync, stills, errors);
                    foreach (var width in new[] { 1094, 1106 })
                    {
                        var requests = downloads;
                        ResizeProbeClient(width, 760);
                        await UntilAsync(() => Math.Abs(page.ActualWidth - width) < 1 && Math.Abs(page.ActualHeight - 760) < 1);
                        await Task.Delay(1800);
                        var changed = await ReadCoversAsync();
                        var geometry = changed.Select(c => new
                        {
                            c.ConnectedPoster.ActualWidth,
                            c.ConnectedPoster.ActualHeight,
                            surfaceWidth = c.ConnectedPosterSurface.ActualWidth,
                            surfaceHeight = c.ConnectedPosterSurface.ActualHeight,
                            stretch = c.ConnectedPoster.Stretch.ToString(),
                            visibleDip2 = VisibleArea(c.ConnectedPoster, _root)
                        }).ToArray();
                        if (geometry.Any(g => g.stretch != "UniformToFill"
                            || !PosterMotionFixture.Resized(width, g.surfaceWidth, g.surfaceHeight,
                                g.ActualWidth, g.ActualHeight, g.visibleDip2, _root.XamlRoot.RasterizationScale)))
                            errors.Add($"宽 {width} 时海报尺寸、裁切或可见区域不符");
                        var prefix = $"motion-posters-{width}";
                        var settled = downloads;
                        var sized = ReadPosters(changed);
                        var begin = Stopwatch.GetTimestamp();
                        var frames = await CapturePosterFramesAsync(changed[0], animated, errors, prefix);
                        var end = Stopwatch.GetTimestamp();
                        var last = ReadPosters(changed);
                        if (settled != downloads || !sized.Zip(last, (a, b) => Playing(a, b, begin)).All(ok => ok))
                            errors.Add($"宽 {width} 时静置后仍在取图或执行路径不符");
                        resizes.Add(new
                        {
                            width,
                            page.ActualWidth,
                            page.ActualHeight,
                            geometry,
                            requests,
                            settled,
                            downloads,
                            before = sized,
                            after = last,
                            startQpc = begin,
                            endQpc = end,
                            capture = frames,
                            reused = changed.Zip(restored, (a, b) => ReferenceEquals(a, b)).ToArray()
                        });
                        await SaveProbeScreenAsync($"{prefix}-visible-screen.png");
                    }

                    // 放在所有计时、离屏和缩放检查之后。Invoke 会真正离开媒体库。
                    ResizeProbeClient(1100, 760);
                    await UntilAsync(() => Math.Abs(page.ActualWidth - 1100) < 1 && Math.Abs(page.ActualHeight - 760) < 1);
                    // 和前两次缩放同样等待换宽取图完成，避免采到上一个尺寸的旧位图。
                    await Task.Delay(1800);
                    var final = await ReadCoversAsync();
                    var cell = (ItemContainer)repeater.TryGetElement(0);
                    Require(Descendants(cell).Contains(final[0]) && (FocusedAt(1)
                        || ((ItemContainer)repeater.TryGetElement(1)).Focus(FocusState.Keyboard)), "进入详情前卡片或焦点不符");
                    await UntilAsync(() => FocusedAt(1) && scroll.State == ScrollingInteractionState.Idle
                        && final[0].PosterAnimation.ActualPath == (composed ? "Composition" : "WriteableBitmap"), 240);
                    fixture.Transport.Reply = CardDetailReplies(() => movie[0], _ =>
                    {
                        Interlocked.Increment(ref downloads);
                        return image;
                    }, "动态海报详情只允许匿名只读请求");
                    await VerifyPosterDetailAsync(fixture, frame, cell, final[0], stages, errors);
                }
            }
            if (!policy.Equals(ReadPerformanceMotion(fixture.Settings.Ui))) errors.Add("海报测量期间设置发生变化");
            if (fixture.Actions.Plays != 0) errors.Add("动态海报误触发播放");

            bool Focused() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), second)
                && second.FocusState == FocusState.Keyboard && wall.CurrentItemIndex == 1;

            async Task<PosterCard[]> ReadCoversAsync()
            {
                PosterCard[] cards = [];
                await UntilAsync(() =>
                {
                    cards = Descendants(wall).OfType<PosterCard>()
                        .Where(c => c.IsLoaded && c.Card?.Poster is not null && !c.PosterArrivalRunning
                            && c.ConnectedPoster.IsLoaded && c.ConnectedPoster.ActualWidth > 0 && VisibleArea(c.ConnectedPoster, _root) > 0)
                        .OrderBy(c => c.Card!.Item.Id, StringComparer.Ordinal).ToArray();
                    return cards.Length == count;
                }, 240);
                for (var i = 0; i < count; i++)
                {
                    var source = cards[i].Card!;
                    Require(source.Item.Id == movie[i].Id && source.Poster is { } poster
                        && poster.PixelWidth == PosterMotionFixture.Width && poster.PixelHeight == PosterMotionFixture.Height
                        && ReferenceEquals(cards[i].PosterAnimation.OriginalSource, poster)
                        && PosterCache.TryGetAnimation(poster, out var bytes) && bytes.AsSpan().SequenceEqual(image),
                        $"第 {i + 1} 张海报没有经过同一张真实原生 APNG 的加载与绑定");
                }
                return cards;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            errors.Add($"海报探针阶段 {stages.Count} / {switches.Count} 异常 {error.GetType().Name}");
            throw;
        }
        finally
        {
            try
            {
                await WritePerformanceEvidenceAsync(output, new
                {
                    motionPolicy = policy,
                    motionImplementation = PerformanceMotionImplementation,
                    processId = Environment.ProcessId,
                    frequency = Stopwatch.Frequency,
                    uiThreadId = Interop.Native.GetCurrentThreadId(),
                    refreshHz = _window!.RefreshHz(),
                    scale = _root.XamlRoot.RasterizationScale,
                    animated,
                    gpu,
                    screen,
                    downloads,
                    count,
                    width = PosterMotionFixture.Width,
                    height = PosterMotionFixture.Height,
                    delayMs = PosterMotionFixture.DelayMs,
                    frames = 6,
                    steadyMs,
                    windows,
                    stages,
                    switches,
                    stills,
                    resizes,
                    errors,
                    mediaLoaded = false,
                    realNetwork = false
                });
            }
            finally
            {
                ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
                ResizeInspect(1420, 980);
            }
        }
        Require(errors.Count == 0, string.Join("；", errors));
    }

    private sealed record PosterFrameWitness(string File, CompositionPlaybackProbe.MotionScreenFrame Frame, long End, int Index, uint Rgb);

    private async Task VerifyStoppedPostersAsync(PosterCard[] cards, bool gpu, Func<int, bool> focused,
        Func<int, Task> focus, List<object> stills, List<string> errors)
    {
        Require(!DualScreenProbe.IsSecondary, "聚焦海报交接需要主屏实拍");
        var window = _window!;
        var topMost = window.TopMost;
        var frames = new List<PosterFrameWitness>();
        var active = HomeMotion.HardwareAccelerationRequested ? "Composition" : "WriteableBitmap";
        var level = HomeMotion.PreferenceLevel;
        try
        {
            window.TopMost = true;
            await Task.Delay(400);
            await SettleUnexpectedPopupsAsync([]);
            RequireIslandMatchesClient();
            var area = PosterRegion(cards[1], errors);
            var region = new MotionCaptureRegion(area, 0);
            var original = Get<Button>(cards[1], "PlayButton").Background;
            var stopped = new List<(UiAnimationLevel Level, int Delay, PosterFrameWitness Sample, List<object> Report)>();
            foreach (var (target, expected) in new[] { (UiAnimationLevel.Reduced, 5), (UiAnimationLevel.Off, 3) })
            {
                var prefix = $"motion-posters-focus-{target}";
                var before = ReadPosters(cards);
                Require(before.All(p => p.ActualPath == active && p.FallbackReason is null), "静止前未走指定动画路径");
                var search = new PosterFocusSearch();
                var clock = Stopwatch.StartNew();
                PosterFrameWitness witness;
                do
                {
                    witness = Capture("before");
                    if (witness.Index == expected) break;
                    await Task.Delay(8);
                } while (clock.ElapsedMilliseconds < 1000);
                frames.Add(witness);
                if (witness.Index != expected)
                {
                    stills.Add(new
                    {
                        target = target.ToString(),
                        gpu,
                        area,
                        expected,
                        search,
                        before,
                        last = ReadPosters(cards),
                        timeout = Describe(witness)
                    });
                    throw new InvalidOperationException("未取得聚焦海报指定色帧");
                }
                var backdrop = new List<object>();
                var writes = 0;
                var restores = 0;
                cards[1].BackdropTrace = (stage, value) =>
                {
                    backdrop.Add(new { stage, value, at = Stopwatch.GetTimestamp() });
                    if (stage == "Applied") writes++;
                    if (stage == "Restored") restores++;
                };
                var change = Stopwatch.GetTimestamp();
                HomeMotion.ApplyPreference(target, gpu);
                var immediate = ReadPosters(cards);
                if (witness.End > change || Stopwatch.GetElapsedTime(witness.Frame.Pixels.At, change).TotalMilliseconds >= PosterMotionFixture.DelayMs)
                    errors.Add($"{target} 采集聚焦海报至换档超过一帧");
                var samples = new List<object> { Describe(witness) };
                var buttonVsStatic = new List<object>();
                var references = new List<object>();
                stills.Add(new { target = target.ToString(), gpu, area, expected, search, before, change, immediate, samples, buttonVsStatic, references, backdrop });
                foreach (var delay in new[] { 180, 480, 960 })
                {
                    int due;
                    while ((due = PosterMotionFixture.Remaining(delay, Stopwatch.GetElapsedTime(change).TotalMilliseconds)) > 0)
                        await Task.Delay(due);
                    var sample = Capture(delay.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    frames.Add(sample);
                    samples.Add(Describe(sample));
                    if (writes != 1 || restores != 1)
                        errors.Add($"{target} 切换后 {delay} ms 遮罩未完整刷新，实际写入 {writes}、恢复 {restores}");
                    if (sample.Index != 0 || HomeMotion.EffectiveLevel != target || HomeMotion.GpuPreferenceEnabled != gpu)
                        errors.Add($"{target} 切换后 {delay} ms 海报或档位不符");
                    stopped.Add((target, delay, sample, buttonVsStatic));
                    CheckSurface(1);
                    var now = ReadPosters(cards);
                    for (var i = 0; i < cards.Length; i++)
                    {
                        var poster = cards[i].ConnectedPoster;
                        if (!immediate[i].AfterSwitch(before[i].Id, immediate[i], now[i], false,
                            ElementCompositionPreview.GetElementChildVisual(poster) is not null,
                            ReferenceEquals(cards[i].Card!.Poster, poster.Source)))
                            errors.Add($"{target} 切换后 {delay} ms 第 {i + 1} 张海报未保持静止");
                    }
                }
                cards[1].BackdropTrace = null;
                // 两档可能都残留相同错色。静止后首次聚焦同片源的第三张，再回到第二张，独立校验底色与内圈。
                if (target == UiAnimationLevel.Off)
                {
                    // 只读字段，FindName 会加载尚未交互的操作层。
                    var fresh = Get<Grid?>(cards[2], "Hover") is null;
                    Require(fresh, "第三张海报的操作层已经加载，缺少首次聚焦对照");
                    await focus(2);
                    var sibling = PosterRegion(cards[2], errors);
                    var still = Capture("sibling", 2, sibling);
                    frames.Add(still);
                    var tint = Tint(still);
                    references.Add(new { index = 2, area = sibling, sample = Describe(still), tint, fresh });
                    CheckSurface(2);
                    await focus(1);
                    var back = Capture("back");
                    frames.Add(back);
                    references.Add(new { index = 1, area, sample = Describe(back), tint = Tint(back) });
                    CheckSurface(1);
                    Require(still.Index == 0 && back.Index == 0 && immediate.SequenceEqual(ReadPosters(cards))
                        && HomeMotion.EffectiveLevel == target && HomeMotion.GpuPreferenceEnabled == gpu, "静图对照时海报或档位变化");
                    if (!PosterMotionFixture.Matches(Tint(back), tint)) errors.Add("交回焦点后播放键底色与相邻静图不符");
                    var first = back.Frame.Pixels;
                    foreach (var (mode, delay, sample, report) in stopped)
                    {
                        var pixels = sample.Frame.Pixels;
                        Require(first.Width == pixels.Width && first.Height == pixels.Height, "切换后聚焦海报尺寸变化");
                        var diff = PosterMotionFixture.ButtonDifference(first.Bytes, pixels.Bytes, pixels.Width, pixels.Height,
                            _root.XamlRoot.RasterizationScale);
                        var actual = Tint(sample);
                        report.Add(new { reference = back.File, sample.File, diff.Pixels, diff.Peak, diff.OverTolerance, tint = actual });
                        if (diff.OverTolerance > 0 || !PosterMotionFixture.Matches(actual, tint))
                            errors.Add($"{mode} 切换后 {delay} ms 播放键与独立静图色差过大，最大通道差 {diff.Peak}");
                    }
                }
                HomeMotion.ApplyPreference(level, gpu);
                await UntilAsync(() => cards.All(c => c.PosterAnimation.ActualPath == active), 240);

                void CheckSurface(int card)
                {
                    var tile = cards[card];
                    var overlay = Get<Grid>(tile, "Hover");
                    var play = Get<Button>(tile, "PlayButton");
                    var shade = Get<Border>(tile, "HoverShade");
                    var face = Descendants(play).OfType<ContentPresenter>().First();
                    var bounds = Bounds(play, _root);
                    var point = new Windows.Foundation.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                    if (overlay.Visibility != Visibility.Visible || overlay.IsHitTestVisible || overlay.Opacity != 1
                        || play.Visibility != Visibility.Visible || play.Opacity != 1 || play.FocusState != FocusState.Unfocused
                        || Math.Abs(shade.Opacity - .78) > .00001 || shade.IsHitTestVisible
                        || Math.Abs(bounds.Width - 48) > 1 || Math.Abs(bounds.Height - 48) > 1
                        || play.Background is not AcrylicBrush { AlwaysUseFallback: false }
                        || play.ReadLocalValue(Control.BackgroundProperty) != DependencyProperty.UnsetValue
                        || !ReferenceEquals(play.Background, face.Background) || (card == 1 && !ReferenceEquals(original, play.Background))
                        || !ReferenceEquals(tile.ConnectedPoster.Source, tile.Card!.Poster)
                        || VisualTreeHelper.FindElementsInHostCoordinates(point, _root).Contains(play))
                        errors.Add($"{target} 第 {card + 1} 张键盘聚焦卡的操作层、材质、静图或命中不符");
                }

                uint Tint(PosterFrameWitness item)
                {
                    var pixels = item.Frame.Pixels;
                    return PosterMotionFixture.ButtonTint(pixels.Bytes, pixels.Width, pixels.Height, _root.XamlRoot.RasterizationScale);
                }

                PosterFrameWitness Capture(string suffix, int card = 1, MotionMarkerRegion? other = null)
                {
                    Require(focused(card) && Interop.Native.GetForegroundWindow() == window.Handle, "聚焦海报采样前不在前台或焦点丢失");
                    var frame = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Stopwatch.GetTimestamp(),
                        other is { } rect ? new MotionCaptureRegion(rect, 0) : region);
                    var end = Stopwatch.GetTimestamp();
                    var pixels = frame.Pixels;
                    Require(pixels.Stable && focused(card) && Interop.Native.GetForegroundWindow() == window.Handle,
                        "聚焦海报采样时窗口或焦点变化");
                    var sample = PosterMotionFixture.Sample(pixels.Bytes, pixels.Width, pixels.Height);
                    var index = PosterMotionFixture.FocusedFrame(sample.Left, sample.Right, sample.TopLeft, sample.BottomRight);
                    if (suffix == "before") search.Observe(Interop.Native.GetForegroundWindow() == window.Handle, index, sample.Valid ? sample.Index : -1);
                    return new PosterFrameWitness($"{prefix}-{suffix}-screen.png", frame, end, index, sample.Left);
                }
            }
        }
        finally
        {
            cards[1].BackdropTrace = null;
            try { HomeMotion.ApplyPreference(level, gpu); }
            finally { window.TopMost = topMost; }
            foreach (var item in frames) await item.Frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, item.File));
        }

        static object Describe(PosterFrameWitness item) => new { item.File, item.Frame.Pixels.At, item.End, item.Index, item.Rgb };
    }

    private async Task VerifyPosterSwitchesAsync(Frame frame, PosterCard[] cards, List<object> switches, List<string> errors)
    {
        var level = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var hardware = HomeMotion.HardwareAccelerationRequested;
        var first = cards[0];
        var ids = cards.Select(c => c.Card!.Item.Id).ToArray();
        var window = _window!;
        var topMost = window.TopMost;
        var captures = new List<PosterFrameWitness>();
        try
        {
            window.TopMost = true;
            var visible = await CaptureAsync("prepare");
            var captured = first.ConnectedPoster.Source as WriteableBitmap;
            Require(captured is not null && HasLayer(first) == hardware, "详情交接前缺少位图或合成层不符");
            var started = first.PosterAnimation.FirstPaintedAt;
            Require(CardDetailTransition.Prepare(frame, first), "动图未能准备原生详情交接");
            var handoff = ReadPosters(cards);
            var (index, rgb, alpha) = ReadCenter(captured!);
            var retained = ReferenceEquals(first.ConnectedPoster.Source, captured);
            var detached = !HasLayer(first);
            var witness = ComparePosterFrame(visible, index, errors);
            switches.Add(new { step = "prepare", handoff, retained, detached, index, rgb, alpha, witness });
            Require(retained && detached && alpha == 255 && PosterMotionFixture.RetainedFrame(index), "详情交接的同一块位图未还原为不透明的动图帧");
            CardDetailTransition.Cancel(frame);
            Require(ReferenceEquals(first.ConnectedPoster.Source, captured) && first.PosterAnimation.FirstPaintedAt == started,
                "取消详情交接导致正在播放的位图被替换或从头解码");
            await VerifyAsync("cancel", level, gpu);
            await VerifyAsync(gpu ? "gpu-off" : "gpu-on", level, !gpu);
            await VerifyAsync(gpu ? "gpu-on" : "gpu-off", level, gpu);
            if (hardware)
            {
                var active = await CaptureAsync("hardware-off");
                var old = ReadPosters(cards);
                var change = Stopwatch.GetTimestamp();
                HomeMotion.ApplyPreference(level, gpu, false);
                var handed = ReadPosters(cards);
                var live = ReadCenter(captured!);
                var current = ComparePosterFrame(active, live.Index, errors);
                Require(ReferenceEquals(first.ConnectedPoster.Source, captured) && live.Alpha == 255, "硬件开关丢失原位图");
                await Task.Delay(180);
                var normal = ReadPosters(cards);
                switches.Add(new { step = "hardware-off", old, change, handed, current, normal });
                for (var i = 0; i < old.Length; i++)
                    Require(old[i].Id == handed[i].Id && old[i].FirstPaintedAt == handed[i].FirstPaintedAt
                        && old[i].Starts == handed[i].Stops && handed[i].End == "Preference"
                        && handed[i].ValidUntil(normal[i], true, change), "未能从当前合成帧接回普通循环");
                HomeMotion.ApplyPreference(level, gpu, true);
                await VerifyAsync("hardware-on", level, gpu);
            }
            await VerifyAsync("reduced", UiAnimationLevel.Reduced, gpu);
            await VerifyAsync("full", level, gpu);
            await VerifyAsync("off", UiAnimationLevel.Off, gpu);
            await VerifyAsync("restore", level, gpu);
        }
        finally
        {
            try
            {
                CardDetailTransition.Cancel(frame);
                HomeMotion.ApplyPreference(level, gpu, hardware);
            }
            finally { window.TopMost = topMost; }
            foreach (var item in captures) await item.Frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, item.File));
        }

        Task<PosterFrameWitness> CaptureAsync(string step) => CaptureMiddlePosterAsync(first, step, captures, errors);

        async Task VerifyAsync(string step, UiAnimationLevel requested, bool preference)
        {
            var active = requested == UiAnimationLevel.Full;
            var composite = active && hardware;
            var path = active ? composite ? "Composition" : "WriteableBitmap" : "Static";
            var hot = active && requested == HomeMotion.EffectiveLevel && preference != HomeMotion.GpuPreferenceEnabled;
            var visible = hot ? await CaptureAsync(step) : null;
            var prior = hot ? cards.Select(c => c.ConnectedPoster.Source as WriteableBitmap).ToArray() : [];
            var old = hot ? ReadPosters(cards) : [];
            var change = Stopwatch.GetTimestamp();
            HomeMotion.ApplyPreference(requested, preference);
            var immediate = ReadPosters(cards);
            var resumed = prior.Select((bitmap, i) =>
            {
                var retained = bitmap is not null && ReferenceEquals(cards[i].ConnectedPoster.Source, bitmap)
                    && old[i] == immediate[i];
                var detached = !HasLayer(cards[i]);
                var (index, rgb, alpha) = retained ? ReadCenter(bitmap!) : (-1, 0u, (byte)0);
                return new { retained, detached, index, rgb, alpha };
            }).ToArray();
            var witness = visible is null || composite ? null : ComparePosterFrame(visible, resumed[0].index, errors);
            if (hot && composite)
            {
                await Task.Delay(80);
                var sample = await CaptureAsync(step + "-after");
                Require(sample.Index != visible!.Index || Stopwatch.GetElapsedTime(visible.End, sample.End).TotalMilliseconds >= 250,
                    "切换旧值后实屏未继续换帧");
            }
            if (active) await UntilAsync(() => cards.All(c => c.PosterAnimation.ActualPath == path), 240);
            var ready = Stopwatch.GetTimestamp();
            var before = ReadPosters(cards);
            await Task.Delay(180);
            var after = ReadPosters(cards);
            var layered = cards.Select(HasLayer).ToArray();
            var original = cards.Select(c => ReferenceEquals(c.Card!.Poster, c.ConnectedPoster.Source)).ToArray();
            switches.Add(new { step, change, ready, level = requested.ToString(), preference, path, immediate, resumed, before, after, layered, original, witness });
            Require(resumed.All(r => r.retained && r.detached != composite && r.alpha == 255 && PosterMotionFixture.RetainedFrame(r.index)), "切换 GPU 时必须原位保留完整帧");
            Require(HomeMotion.EffectiveLevel == requested && HomeMotion.GpuPreferenceEnabled == preference, "切换未作用到当前窗口");
            for (var i = 0; i < after.Length; i++)
            {
                Require(composite ? layered[i] && !original[i]
                    && before[i].AfterCompositionSwitch(ids[i], immediate[i], after[i], ready, hot)
                    : before[i].AfterSwitch(ids[i], immediate[i], after[i], active, layered[i], original[i]),
                    $"{step} 第 {i + 1} 张身份、图层、预算或逐帧工作量不符");
            }
            await SaveProbeScreenAsync($"motion-posters-{step}-screen.png");
        }
    }

    // 取中间一帧，避免误回首图被首帧本身或末帧自然循环掩盖。取样后立即交接，写盘延至切换全部结束。
    private async Task<PosterFrameWitness> CaptureMiddlePosterAsync(PosterCard first, string step,
        List<PosterFrameWitness> captures, List<string> errors)
    {
        var window = _window!;
        Require(!DualScreenProbe.IsSecondary, "海报交接需要主屏实拍");
        await SettleUnexpectedPopupsAsync([]);
        RequireIslandMatchesClient();
        var region = new MotionCaptureRegion(PosterRegion(first, errors), 0);
        var clock = Stopwatch.StartNew();
        do
        {
            var shot = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Stopwatch.GetTimestamp(), region);
            var end = Stopwatch.GetTimestamp();
            var pixels = shot.Pixels;
            Require(pixels.Stable, "交接时窗口发生移动");
            var sample = PosterMotionFixture.Sample(pixels.Bytes, pixels.Width, pixels.Height);
            Require(sample.Valid, "交接前海报颜色、方向标记或圆角异常");
            if (sample.Index > 0 && sample.Index < PosterMotionFixture.Colors.Length - 1)
            {
                var item = new PosterFrameWitness($"motion-posters-{step}-before-screen.png", shot, end, sample.Index, sample.Rgb);
                captures.Add(item);
                return item;
            }
            await Task.Delay(8);
        } while (clock.ElapsedMilliseconds < 750);
        throw new InvalidOperationException("交接前未观察到中间帧");
    }

    private static object ComparePosterFrame(PosterFrameWitness visible, int index, List<string> errors)
    {
        var start = visible.Frame.Pixels.At;
        var readAt = Stopwatch.GetTimestamp();
        var elapsedMs = Stopwatch.GetElapsedTime(start, readAt).TotalMilliseconds;
        var valid = start <= visible.End && visible.End <= readAt
            && PosterMotionFixture.RetainedFrame(index, visible.Index, elapsedMs);
        if (!valid) errors.Add($"{visible.File} 交接前实屏 {visible.Index} 帧，位图 {index} 帧，间隔 {elapsedMs:F3} ms");
        return new { visible.File, start, visible.End, visible.Index, visible.Rgb, readAt, elapsedMs, valid };
    }

    private static bool HasLayer(PosterCard card) => ElementCompositionPreview.GetElementChildVisual(card.ConnectedPoster) is not null;

    private static (int Index, uint Rgb, byte Alpha) ReadCenter(WriteableBitmap bitmap)
    {
        Span<byte> pixel = stackalloc byte[4];
        using var source = bitmap.PixelBuffer.AsStream();
        source.Position = (PosterMotionFixture.Height / 2 * PosterMotionFixture.Width + PosterMotionFixture.Width / 2) * 4;
        source.ReadExactly(pixel);
        var rgb = (uint)(pixel[0] | pixel[1] << 8 | pixel[2] << 16);
        return (PosterMotionFixture.FrameIndex(rgb), rgb, pixel[3]);
    }

    // 同步进入真实 DetailPage，再等所有图片任务结算。只看 TryStart 或首个布局会漏掉迟到的首图。
    private async Task VerifyPosterDetailAsync(Fixture fixture, Frame frame, ItemContainer cell, PosterCard source,
        List<object> stages, List<string> errors)
    {
        var window = _window!;
        var topMost = window.TopMost;
        var captures = new List<PosterFrameWitness>();
        var receipts = new List<CardDetailTransitionReceipt>();
        var events = new List<object>();
        var seed = source.Card!.Item;
        var identity = seed.IdentityKey;
        var peer = new ItemContainerAutomationPeer(cell);
        var handed = -1;
        Action? unsubscribe = null;
        Exception? failed = null;
        var changed = 0;
        try
        {
            window.TopMost = true;
            await LayoutAsync(cell);
            var original = source.ConnectedPoster.Source as WriteableBitmap;
            Require(original is not null && fixture.Actions.Opened == 0, "动态海报缺少原位图或重复进入详情");
            var before = await CaptureMiddlePosterAsync(source, "detail", captures, errors);
            var hardware = HomeMotion.HardwareAccelerationRequested;
            var path = source.PosterAnimation.ActualPath;
            Require(Interop.Native.GetForegroundWindow() == window.Handle && HasLayer(source) == hardware
                && path == (hardware ? "Composition" : "WriteableBitmap"), "详情交接前失去前台或海报执行路径不符");
            fixture.Actions.CaptureOpen = opened =>
            {
                try
                {
                    var pixel = ReadCenter(original!);
                    handed = pixel.Index;
                    var witness = ComparePosterFrame(before, handed, errors);
                    var request = DetailRequest.For(fixture.Services, opened);
                    var prepared = CardDetailTransition.IsPrepared(frame, request);
                    var detached = !HasLayer(source);
                    var sameSource = ReferenceEquals(source.ConnectedPoster.Source, original);
                    var sameIdentity = opened.IdentityKey == identity && opened.Id == "apng-01";
                    var animation = source.PosterAnimation;
                    events.Add(new
                    {
                        step = "open",
                        path,
                        prepared,
                        detached,
                        sameSource,
                        sameIdentity,
                        handed,
                        pixel.Rgb,
                        pixel.Alpha,
                        witness,
                        animation.CompositionEnd,
                        animation.CompositionFallback
                    });
                    Require(prepared && detached && (!hardware || animation is { CompositionEnd: "Navigation", CompositionFallback: null })
                        && pixel.Alpha == 255 && handed > 0 && sameIdentity && sameSource, "动态海报交接来源、路径或帧不符");
                    unsubscribe = CardDetailTransition.Observe(frame, receipts.Add);
                    Require(frame.Navigate(typeof(DetailPage), request, new SuppressNavigationTransitionInfo()), "详情导航失败");
                    var poster = ((DetailPage)frame.Content).ConnectedPoster;
                    if (!ReferenceEquals(poster.Source, original)) errors.Add("详情入口未接住原帧");
                    var token = poster.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
                    {
                        if (!ReferenceEquals(poster.Source, original)) changed++;
                    });
                    var stop = unsubscribe;
                    unsubscribe = () => { poster.UnregisterPropertyChangedCallback(Image.SourceProperty, token); stop?.Invoke(); };
                }
                catch (Exception error) when (error is not OutOfMemoryException) { failed = error; }
            };
            peer.Invoke();
            await UntilAsync(() => failed is not null || frame.Content is DetailPage { IsReady: true, ViewModel.StillPending: false }
                && receipts.Any(r => r.Terminal), 240);
            if (failed is not null) throw new InvalidOperationException("详情交接失败", failed);
            var target = (DetailPage)frame.Content;
            var vm = target.ViewModel;
            var loaded = !vm.NoticeOpen && !vm.Busy && vm.CurrentItem is { } item && !ReferenceEquals(item, seed)
                && item.IdentityKey == identity && vm.StillColorPixels is not null;
            events.Add(new { step = "loaded", loaded, vm.StillPending, vm.NoticeOpen, vm.Busy });
            if (!loaded) errors.Add("未确认完整详情替换预览并加载本条目主图");
            await LayoutAsync(target);
            foreach (var step in new[] { "landed", "settled" })
            {
                if (step == "settled") await Task.Delay(300);
                RequireIslandMatchesClient();
                Require(Interop.Native.GetForegroundWindow() == window.Handle && CardDetailTransition.VisibleImage(target.ConnectedPoster),
                    "详情实屏缺失或窗口失去前台");
                var region = PosterSurfaceRegion(target.ConnectedPosterSurface);
                var shot = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Stopwatch.GetTimestamp(), new MotionCaptureRegion(region, 0));
                var pixels = shot.Pixels;
                var sample = PosterMotionFixture.Sample(pixels.Bytes, pixels.Width, pixels.Height);
                var file = $"motion-posters-detail-{step}-screen.png";
                captures.Add(new(file, shot, Stopwatch.GetTimestamp(), sample.Index, sample.Rgb));
                var same = target.ViewModel.CurrentItem?.IdentityKey == identity;
                var retained = ReferenceEquals(target.ConnectedPoster.Source, original);
                var shape = target.StillShape();
                events.Add(new
                {
                    step,
                    file,
                    pixels.At,
                    region,
                    same,
                    retained,
                    changed,
                    pixels.Stable,
                    shape.Ok,
                    shape.Detail,
                    sample.Valid,
                    sample.Index,
                    sample.Rgb,
                    sample.TopLeft,
                    sample.BottomRight
                });
                if (!same || !retained || changed != 0 || !shape.Ok || !pixels.Stable || !sample.Valid || sample.Index != handed)
                    errors.Add($"详情 {step} 实屏帧 {sample.Index} 与交接帧 {handed} 不符或海报发生替换、裁切");
            }
            var finalPixel = ReadCenter(original!);
            var released = source.PosterAnimation.ReservedBytes == 0 && !HasLayer(source);
            events.Add(new { step = "source", released, source.PosterAnimation.ReservedBytes, finalPixel.Index, finalPixel.Alpha });
            if (!released || finalPixel.Index != handed || finalPixel.Alpha != 255)
                errors.Add("原卡离屏后仍占用动画资源或交接位图被继续改写");
            if (receipts.Where(r => r.Terminal).ToArray() is not [{ Direction: "forward", Started: true, Completed: true }]
                || fixture.Actions.Opened != 1 || fixture.Actions.Plays != 0
                || fixture.Transport.Requests.Any(r => !r.StartsWith("GET ", StringComparison.Ordinal)))
                errors.Add("详情交接未唯一完成或违反匿名只读条件");
            await SaveProbeScreenAsync("motion-posters-detail-page-screen.png");
        }
        finally
        {
            fixture.Actions.CaptureOpen = null;
            unsubscribe?.Invoke();
            CardDetailTransition.Cancel(frame);
            window.TopMost = topMost;
            stages.Add(new { stage = "detail", events, receipts, fixture.Actions.Opened, fixture.Actions.Plays, changed });
            foreach (var capture in captures) await capture.Frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, capture.File));
        }
    }

    private static PosterMotionRead[] ReadPosters(PosterCard[] covers) => covers.Select(c =>
    {
        var animation = c.PosterAnimation;
        return new PosterMotionRead(c.Card?.Item.Id ?? "empty", animation.ActualPath, animation.FallbackReason,
            animation.DecodedFrames, animation.PaintedFrames, animation.FirstPaintedAt, animation.ReservedBytes, animation.ReusedFrames)
        {
            CompositionFrames = animation.CompositionFrames,
            Starts = animation.CompositionStarts,
            Stops = animation.CompositionStops,
            End = animation.CompositionEnd,
            LayerAt = animation.CompositionStartedAt,
            LayerFallback = animation.CompositionFallback,
            Layer = ElementCompositionPreview.GetElementChildVisual(c.ConnectedPoster) is not null
        };
    }).ToArray();

    private MotionMarkerRegion PosterRegion(PosterCard card, List<string> errors)
    {
        var bounds = Bounds(card.ConnectedPosterSurface, _root);
        var center = new Windows.Foundation.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        if (!VisualTreeHelper.FindElementsInHostCoordinates(center, _root).Contains(card)) errors.Add("图层中心未命中真实卡片");
        return PosterSurfaceRegion(card.ConnectedPosterSurface);
    }

    private MotionMarkerRegion PosterSurfaceRegion(Border surface)
    {
        var scale = _root.XamlRoot.RasterizationScale;
        var bounds = Bounds(surface, _root);
        return new MotionMarkerRegion((int)Math.Round(bounds.Left * scale), (int)Math.Round(bounds.Top * scale),
            (int)Math.Round(bounds.Right * scale) - 1, (int)Math.Round(bounds.Bottom * scale) - 1);
    }

    private async Task<object> CapturePosterFramesAsync(PosterCard card, bool animated, List<string> errors,
        string prefix = "motion-posters")
    {
        Require(!DualScreenProbe.IsSecondary, "动态海报连续实屏要求主屏");
        var window = _window!;
        var previous = window.TopMost;
        var handle = window.Handle;
        var frames = new List<(CompositionPlaybackProbe.MotionScreenFrame Frame, MotionCaptureTiming Timing)>();
        try
        {
            window.TopMost = true;
            await WaitForDiagnosticsFrameAsync();
            await SettleUnexpectedPopupsAsync([]);
            RequireIslandMatchesClient();
            var area = PosterRegion(card, errors);
            var region = new MotionCaptureRegion(area, 0);
            var clock = Stopwatch.StartNew();
            await MotionScreenSampler.RunAsync(
                () => CompositionPlaybackProbe.CaptureMotionFrame(handle, Stopwatch.GetTimestamp(), region),
                (frame, timing) => frames.Add((frame, timing)), () => clock.Elapsed.TotalMilliseconds,
                durationMs: 1250, intervalMs: 8, CancellationToken.None);
            RequireIslandMatchesClient();
            await SettleUnexpectedPopupsAsync([]);
            var files = new List<object>();
            var indices = new List<int>();
            var transitions = new List<double>();
            var invalid = 0;
            foreach (var (frame, timing) in frames)
            {
                var pixels = frame.Pixels;
                Require(pixels.Stable && pixels.Width > 20 && pixels.Height > 20, "连续取样中窗口移动或海报尺寸无效");
                var (index, rgb, left, right, topLeft, bottomRight, corner, valid) =
                    PosterMotionFixture.Sample(pixels.Bytes, pixels.Width, pixels.Height);
                if (!valid) invalid++;
                if (indices.Count > 0 && indices[^1] != index) transitions.Add(timing.StartMs);
                indices.Add(index);
                var file = $"{prefix}-{timing.Index:000}-screen.png";
                await frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, file));
                files.Add(new { file, captureQpc = pixels.At, timing, index, rgb, left, right, topLeft, bottomRight, corner });
            }
            if (invalid != 0) errors.Add($"{invalid} 帧存在主色、方向标记、裁切或圆角异常");
            if (!PosterMotionFixture.Ordered(indices, animated)) errors.Add("实屏未确认完整两轮有序帧，或精简和关闭档未静止在首图");
            return new
            {
                area,
                files,
                indices,
                transitions,
                invalid,
                intervalsMs = transitions.Zip(transitions.Skip(1), (a, b) => b - a).ToArray()
            };
        }
        finally { window.TopMost = previous; }
    }
}
