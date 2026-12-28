using System.Diagnostics;
using System.Net;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ShelfMotionAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var poster = await FixtureImageAsync(260, 375);
        var libraries = HomePosterLibraries(fixture, "theater-", 9);
        foreach (var library in libraries) library.CollectionType = "movies";
        fixture.Settings.Ui.ShowHomeBanner = false;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        fixture.Transport.Reply = HomeSettingsReplies(HomeSettingsMovie("evening"), () => poster, libraries);
        var frame = AddProbeFrame();
        using var saved = new ProbeMotionScope();
        HomePage? page = null;
        try
        {
            HomeMotion.ApplyPreference(true);
            await LayoutAtClientSizeAsync(frame, 1120, 810);
            page = NavigateProbeHome(frame, fixture, libraries);
            await UntilAsync(() => page.IsLoaded && page.IsReady && page.HomeRows.Count >= 6);
            var scroller = Get<ScrollView>(page, "Scroller");
            var rows = Get<ItemsRepeater>(page, "ShelfRepeater");
            await UntilAsync(() => scroller.ScrollableHeight > 500);
            var count = page.HomeRows.Count;
            FrameworkElement? Target(int i) => rows.TryGetElement(i) is FrameworkElement row ? HomeMotion.TargetOf(row) : null;
            var targets = Enumerable.Range(0, count).Select(Target).OfType<FrameworkElement>().ToArray();
            Require(targets.Length >= 6, "首屏与末屏需要不同的真实货架");
            await UntilAsync(() => targets.All(row => HomeMotion.CurrentBoard(row) is null));
            await SaveProbeScreenAsync("shelf-before-screen.png");
            // 暖好图片后，只重跑本页 Loaded 使用的入场路径。与首屏 HTTP、解码、整窗截图分别计时。
            HomeMotion.StopEnter(rows);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            HomeMotion.Enter(page, rows, count);
            var setupMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var setupBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var active = targets.Select(HomeMotion.CurrentBoard).OfType<Storyboard>().ToArray();
            Require(active.Length == (HomeMotion.AnimationsEnabled ? 4 : 0), $"首屏货架时钟数异常 {active.Length}");
            Require(targets.Skip(4).All(row => HomeMotion.CurrentBoard(row) is null && row.Opacity == 1),
                "屏外货架等待入场，快速滚动会看到空白");
            var samples = new List<object>();
            foreach (var clock in active) clock.Pause();
            foreach (var ms in new[] { 0, 90, 205, 320 })
            {
                foreach (var clock in active) clock.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                await Task.Delay(55);
                var states = targets.Select(row => new { row.Opacity, y = (row.RenderTransform as TranslateTransform)?.Y ?? 0 }).ToArray();
                if (active.Length > 0)
                {
                    Require(states.All(row => row.Opacity is >= 0.55 and <= 1 && row.y is >= 0 and <= 15),
                        $"货架 {ms}ms 亮度或位移越界");
                    if (ms == 90) Require(states[0].Opacity > states[2].Opacity && states[2].Opacity > states[3].Opacity
                        && states[0].y < states[2].y && states[2].y < states[3].y, "首屏货架没有按顺序交接");
                }
                samples.Add(new { ms, rows = states });
                await SaveProbeScreenAsync($"shelf-{ms:000}-screen.png");
            }
            await ScrollProbeAsync(scroller, scroller.ScrollableHeight);
            var bottomOpacity = targets[^1].Opacity;
            Require(bottomOpacity == 1 && scroller.VerticalOffset > 500, "滚到底部时货架未立即可读");
            await SaveProbeScreenAsync("shelf-bottom-screen.png");
            HomeMotion.ApplyPreference(false);
            Require(targets.All(row => HomeMotion.CurrentBoard(row) is null && row.Opacity == 1), "关动画留下了淡入中的货架");
            await SaveProbeScreenAsync("shelf-disabled-screen.png");
            await ScrollProbeAsync(scroller, 0);
            HomeMotion.ApplyPreference(true);
            await WritePerformanceEvidenceAsync("motion-shelf.json", new { setupMs, setupBytes, count, clocks = active.Length, samples, bottomOpacity });
        }
        finally
        {
            page?.Release();
            _root.Children.Remove(frame);
            saved.Restore();
        }
    }

    // 以两个等亮度色块和固定的地平线区分底色泄漏与素材本身的色差。录屏、停表和连续计时互不重叠。
    private async Task HomeInteractionMotionAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var pictures = new[] { await LandscapeAsync(0), await LandscapeAsync(1), await LandscapeAsync(2) };
        var slides = new[] { "云隙", "潮汐", "归途" }.Select((title, i) => new BannerSlide(fixture.Session.Capture().Bind(new EmbyItem
        {
            Id = "motion-slide-" + i,
            Name = title,
            Type = EmbyItemType.Movie,
            Overview = "海岸边的灯塔亮起，远处的山峦隐没在夜色里。",
            ProductionYear = 2026,
            BackdropImageTags = ["backdrop"]
        }), fixture.Images)).ToArray();
        fixture.Transport.Reply = (request, _) =>
        {
            Require(request.Method == HttpMethod.Get, "轮播动效只能读取匿名数据");
            var path = request.RequestUri!.AbsolutePath;
            var index = Array.FindIndex(slides, slide => path.Contains(slide.Item.Id, StringComparison.Ordinal));
            return Task.FromResult(index >= 0 ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pictures[index])
            } : FakeTransport.Standard(request));
        };

        using var original = new ProbeMotionScope();
        var banner = new HomeBanner();
        var head = new ShelfHead { Title = "最近添加", Note = "3 项", Offer = true, ShowRule = false };
        var host = new StackPanel { Padding = new Thickness(32), Spacing = 24 };
        host.Children.Add(banner);
        host.Children.Add(head);
        _root.Children.Add(host);
        var times = new List<double>();
        var intervals = new List<double>();
        var samples = new List<object>();
        try
        {
            HomeMotion.ApplyPreference(true);
            await LayoutAtClientSizeAsync(host, 1180, 740);
            banner.ApplyDwell(30);
            banner.Apply(slides);
            await WaitAsync(() => slides.All(slide => slide.Picture is not null) && !banner.ImageArrivalRunning, 8000);
            var boards = Get<Dictionary<string, (Storyboard Board, Action Settle)>>(banner, "_motions");
            var next = Get<Button>(banner, "NextButton");
            var previous = Get<Button>(banner, "PrevButton");
            var actions = Get<FrameworkElement>(banner, "Actions");
            var title = Get<FrameworkElement>(banner, "TitleRow");
            var shift = Get<TranslateTransform>(banner, "TitleShift");
            var layerA = Get<Grid>(banner, "LayerA");
            var layerB = Get<Grid>(banner, "LayerB");
            var focus = Get<Button>(banner, "PlayButton");
            var scope = Get<Button>(head, "Scope");
            var line = Get<Border>(head, "Underline");
            Require(focus.Focus(FocusState.Keyboard), "轮播无法聚焦");
            await UntilAsync(() => next.ActualWidth > 0 && previous.ActualWidth > 0 && boards.Count == 0);
            await SaveProbeScreenAsync("motion-home-before-screen.png");
            var animated = HomeMotion.AnimationsEnabled;
            if (animated)
            {
                Invoke(next);
                await UntilAsync(() => banner.Current == slides[1]);
                Require(boards.ContainsKey("image") && boards.ContainsKey("text"), "手动翻页未交接文字和图片");
                foreach (var entry in boards.Values) entry.Board.Pause();
                foreach (var ms in new[] { 0, 80, 140, 240 })
                {
                    foreach (var entry in boards.Values) entry.Board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                    await Task.Delay(65);
                    var a = layerA.Opacity;
                    var b = layerB.Opacity;
                    var coverage = 1 - (1 - a) * (1 - b);
                    Require(coverage >= 0.999 && actions.Opacity == 1 && actions.IsHitTestVisible
                        && layerA.Background is ImageBrush { ImageSource: not null } && layerB.Background is ImageBrush { ImageSource: not null },
                        $"换片 {ms}ms 透出底色或操作键失去命中，覆盖 {coverage:F3}");
                    Require(shift.Y == 0 && shift.X is > 0 and <= 14 && title.Opacity is >= 0.5 and < 1,
                        $"换片 {ms}ms 标题没有顺着前进方向入场");
                    samples.Add(new { ms, a, b, coverage, title = title.Opacity, actions = actions.Opacity, shift.X });
                    await SaveProbeScreenAsync($"motion-home-{ms:000}-screen.png");
                }
                foreach (var entry in boards.Values) entry.Board.Resume();
                await UntilAsync(() => boards.Count == 0);
                await SaveProbeScreenAsync("motion-home-after-screen.png");
                Invoke(previous);
                await UntilAsync(() => banner.Current == slides[0]);
                SeekSwitch(80);
                await Task.Delay(60);
                var mix = layerB.Opacity;
                Require(mix is > 0 and < 1 && shift.X < 0 && actions.Opacity == 1, "后退方向、混合比例或操作排不正确");
                await SaveProbeScreenAsync("motion-home-reversing-screen.png");
                Invoke(next);
                await UntilAsync(() => banner.Current == slides[1]);
                SeekSwitch(0);
                await Task.Delay(60);
                Require(Math.Abs(layerB.Opacity - mix) < 0.01 && layerA.Opacity == 1 && shift.X is > 0 and <= 5,
                    $"快速反向没有从原比例接续 {mix:F3} → {layerB.Opacity:F3}，标题 {shift.X:F2}");
                await SaveProbeScreenAsync("motion-home-reversed-screen.png");
                var completeImage = boards["image"].Board;
                var completeText = boards["text"].Board;
                var gpu = HomeMotion.GpuPreferenceEnabled;
                var cycle = Get<long>(banner, "_cycleStarted");
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, !gpu);
                Require(ReferenceEquals(completeImage, boards["image"].Board) && ReferenceEquals(completeText, boards["text"].Board)
                    && Get<long>(banner, "_cycleStarted") == cycle, "只切 GPU 不应截断完整档或重置倒计时");
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                Require(boards.Count == 0 && banner.FrontLayer.Opacity == 1 && actions.Opacity == 1 && title.Opacity == 1
                    && shift.X == 0 && shift.Y == 0 && Get<long>(banner, "_cycleStarted") == cycle,
                    "反向换片中切精简未落定或重置了倒计时");
                Invoke(previous);
                await UntilAsync(() => banner.Current == slides[0]);
                var shortImage = boards["image"].Board;
                shortImage.Pause();
                shortImage.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(40));
                await Task.Delay(65);
                var track = shortImage.Children.Single();
                Require(track.Duration.TimeSpan == TimeSpan.FromMilliseconds(100) && !boards.ContainsKey("text")
                    && layerB.Opacity is > 0 and < 1 && layerA.Opacity == 1 && title.Opacity == 1
                    && shift.X == 0 && shift.Y == 0 && actions.Opacity == 1 && actions.IsHitTestVisible,
                    "精简交接须为 100ms 单轨淡入，文字和操作键应已就位");
                var shortCycle = Get<long>(banner, "_cycleStarted");
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, !gpu);
                Require(ReferenceEquals(shortImage, boards["image"].Board) && Get<long>(banner, "_cycleStarted") == shortCycle,
                    "只切 GPU 不应截断精简档或重置倒计时");
                samples.Add(new
                {
                    reduced = true,
                    ms = 40,
                    a = layerA.Opacity,
                    b = layerB.Opacity,
                    duration = track.Duration.TimeSpan.TotalMilliseconds,
                    title = title.Opacity,
                    actions = actions.Opacity,
                    shift.X,
                    shift.Y
                });
                await SaveProbeScreenAsync("motion-home-reduced-screen.png");
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                Require(boards.Count == 0 && banner.FrontLayer.Opacity == 1 && Get<long>(banner, "_cycleStarted") == shortCycle
                    && focus.FocusState != FocusState.Unfocused && fixture.Actions.Plays == 0,
                    "精简换片中关闭动效没有保持当前条目、焦点和读数");
                Invoke(next);
                await UntilAsync(() => banner.Current == slides[1]);
            }
            HomeMotion.ApplyPreference(false);
            Invoke(next);
            await UntilAsync(() => banner.Current == slides[animated ? 2 : 1]);
            Require(boards.Count == 0 && ReferenceEquals(banner.FrontPicture, banner.Current?.Picture), "关动画后上下张错位");
            await SaveProbeScreenAsync("motion-home-disabled-screen.png");
            HomeMotion.ApplyPreference(true);
            var feedback = Pending<double>();
            long start = 0, last = 0;
            var current = banner.Current;
            void OnRendered(object? sender, RenderedEventArgs e)
            {
                if (current != banner.Current && start != 0 && !feedback.Task.IsCompleted)
                    feedback.TrySetResult(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            void OnRendering(object? sender, object e)
            {
                var now = Stopwatch.GetTimestamp();
                if (last != 0) intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                last = now;
            }
            using var process = Process.GetCurrentProcess();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var cpu = process.TotalProcessorTime;
            CompositionTarget.Rendered += OnRendered;
            CompositionTarget.Rendering += OnRendering;
            try
            {
                for (var step = 0; step < 13; step++)
                {
                    current = banner.Current;
                    feedback = Pending<double>();
                    start = Stopwatch.GetTimestamp();
                    Invoke(step % 2 == 0 ? next : previous);
                    var elapsed = await feedback.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    if (step != 0) times.Add(elapsed);
                    await Task.Delay(125);
                    if (step == 0) { intervals.Clear(); last = 0; }
                }
            }
            finally
            {
                CompositionTarget.Rendering -= OnRendering;
                CompositionTarget.Rendered -= OnRendered;
            }
            var totalAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var usedCpu = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            var workingSet = Environment.WorkingSet;
            await UntilAsync(() => boards.Count == 0);
            Require(banner.Current == slides[animated ? 0 : 2] && ReferenceEquals(banner.FrontPicture, banner.Current.Picture)
                && focus.FocusState != FocusState.Unfocused && fixture.Actions.Plays == 0, "连按结束后轮播画面、焦点或播放状态不正确");
            Require(scope.Focus(FocusState.Keyboard), "可打开的标题无法获得焦点");
            await UntilAsync(() => Get<FeedbackMotion?>(head, "_feedback")?.Current is null && line.Opacity == 1);
            Require(scope.UseSystemFocusVisuals && AutomationProperties.GetName(scope) == head.Title
                && Get<ScaleTransform>(head, "LineScale").ScaleX == 1 && Get<TranslateTransform>(head, "ArrowShift").X == 3,
                "货架标题的焦点反馈、读屏名称或下划线没有落定");
            await SaveProbeScreenAsync("motion-home-focus-screen.png");
            await WritePerformanceEvidenceAsync("motion-home.json", new
            {
                animated,
                host.ActualWidth,
                host.ActualHeight,
                host.XamlRoot.RasterizationScale,
                samples,
                focusLine = line.Opacity,
                scope.UseSystemFocusVisuals,
                input = "button UIA invoke to Rendered with changed slide, one warmup + 12 alternations at feedback + 125ms",
                responseMs = times,
                renderingIntervalsMs = intervals,
                totalAllocated,
                usedCpu,
                workingSet
            });
            var opened = 0;
            head.Invoked += (_, _) => opened++;
            Invoke(scope);
            await UntilAsync(() => opened == 1);
            Require(focus.Focus(FocusState.Keyboard), "标题取消前焦点没有移回播放按钮");
            head.Offer = false;
            Require(scope.Visibility == Visibility.Collapsed && line.Opacity == 0, "取消入口后仍保留命中或下划线");
            head.Offer = true;
            await LayoutAsync(head);
            var reactivated = Get<FeedbackMotion?>(head, "_feedback")?.Current;
            var reopenedScale = Get<ScaleTransform>(head, "LineScale").ScaleX;
            Require(scope.Visibility == Visibility.Visible && !Get<bool>(head, "_hovered") && line.Opacity == 0
                && (float)reopenedScale == .18f && reactivated is null,
                $"重开入口未复位，悬停={Get<bool>(head, "_hovered")} 焦点={scope.FocusState} 线={line.Opacity}/{reopenedScale:R} 时钟={reactivated is not null}");
            Require(scope.Focus(FocusState.Keyboard), "重开后标题无法聚焦");
            scope.IsEnabled = false;
            Require(line.Opacity == 0 && Get<TranslateTransform>(head, "ArrowShift").X == 0, "禁用标题后箭头或线条未收回");
            scope.IsEnabled = true;

            void SeekSwitch(int ms)
            {
                foreach (var key in new[] { "image", "text" })
                {
                    var board = boards[key].Board;
                    board.Pause();
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                }
            }
        }
        finally
        {
            _root.Children.Remove(host);
            original.Restore();
            foreach (var slide in slides) slide.Release();
        }

        static Task<byte[]> LandscapeAsync(int index)
        {
            const int width = 960, height = 540;
            var bytes = new byte[width * height * 4];
            for (var x = 0; x < width; x++)
            {
                var horizon = 320 + (int)(Math.Sin(x / 75d + index) * 44 + Math.Cos(x / 32d) * 12);
                for (var y = 0; y < height; y++)
                {
                    var i = (y * width + x) * 4;
                    var sky = y < horizon;
                    bytes[i] = (byte)(sky ? 208 - index * 55 : 78);
                    bytes[i + 1] = (byte)(sky ? 120 + y / 5 : 56);
                    bytes[i + 2] = (byte)(sky ? 98 + index * 55 : 30);
                    bytes[i + 3] = 255;
                }
            }
            return EncodeFixturePngAsync(bytes, width, height);
        }
    }
}
