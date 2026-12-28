using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 有效时长和章节来自匿名播放句柄。只有系统指针经过 SeekTrack 才会触发取图和预览。
    private async Task ChapterPointerAsync()
    {
        Require(_options.ProbeShell && _options.AnonymousProbe && !_options.InspectShell
            && _options.ProbeSections is { Count: 1 } selected && selected.Contains(ShellProbeSections.ChapterPointer)
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary
            && IsBrowsePointerHost(), "章节指针需要独占主屏的匿名探针窗口");
        var window = _window!;
        using var motion = new ProbeMotionScope();
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Danmaku.Enabled = false;
        settings.Playback.ReportProgressToServer = false;
        settings.Playback.SkipSections = SkipSectionMode.Ask;
        var paths = CreateProbePaths("chapter-pointer");
        using var client = new DandanPlayClient(settings, paths.Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("禁止真实播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client)
        { Title = "离线章节预览" };
        var firstImage = await FixtureImageAsync(424, 238);
        var secondImage = await StoreCarouselPictureAsync(3, 424, 238);
        var gates = new[] { Pending<bool>(), Pending<bool>() };
        var counts = new int[2];
        var unexpected = 0;
        fixture.Transport.Reply = (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.Contains("/Images/Chapter/", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(FakeTransport.Standard(request));
            if (request.Method == HttpMethod.Get)
                for (var i = 0; i < gates.Length; i++)
                    if (path.EndsWith($"/Items/chapter-fixture/Images/Chapter/{i}", StringComparison.OrdinalIgnoreCase))
                        return SendImageAsync(i, token);
            Interlocked.Increment(ref unexpected);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        };
        async Task<HttpResponseMessage> SendImageAsync(int chapter, CancellationToken token)
        {
            Interlocked.Increment(ref counts[chapter]);
            await gates[chapter].Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            return Picture(chapter == 0 ? firstImage : secondImage);
        }

        var handle = AttachControlHandle(fixture, playback);
        var page = new PlayerPage();
        var track = Get<Grid>(page, "SeekTrack");
        var peek = Get<Border>(page, "ChapterPeek");
        var line = Get<Border>(page, "SeekHoverLine");
        var clock = Get<TextBlock>(page, "ChapterClock");
        var caption = Get<TextBlock>(page, "ChapterCaption");
        var image = Get<Image>(page, "ChapterImage");
        var skip = Get<Button>(page, "SkipButton");
        var defects = new List<string>();
        var stills = Get<Dictionary<int, BitmapImage?>>(vm, "_chapterStills");
        var pointer = new ShellProbePointer(window.Handle, IsBrowsePointerHost);
        var previousTop = window.TopMost;
        var frames = new List<object>();
        var heightFrames = new List<object>();
        var moves = new List<object>();
        var phase = "attach";
        var received = 0;
        var overTrack = 0;
        var exits = 0;
        Point latest = default, latestTrack = default;
        var trackX = 0d;
        var arrivals = 0;
        var completed = false;
        var pause = false;
        Storyboard? held = null;
        PointerEventHandler rootMoved = (_, args) =>
        {
            latest = args.GetCurrentPoint(_root).Position;
            received++;
        };
        PointerEventHandler trackMoved = (_, args) =>
        {
            latestTrack = args.GetCurrentPoint(_root).Position;
            trackX = args.GetCurrentPoint(track).Position.X;
            overTrack++;
        };
        PointerEventHandler trackExited = (_, _) => exits++;
        void OnStill(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(PlayerViewModel.ChapterStill) || vm.ChapterStill is null) return;
            arrivals++;
            if (!pause) return;
            held = HomeMotion.CurrentBoard(image);
            held?.Pause();
            held?.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(30));
        }

        try
        {
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            page.Attach(vm, new ShellPage(), window);
            _root.Children.Add(page);
            Get<MotionPreferenceWatch>(page, "_playerPreferences").Start();
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(page, 960, 620);
            vm.PropertyChanged += OnStill;
            _root.AddHandler(UIElement.PointerMovedEvent, rootMoved, true);
            track.AddHandler(UIElement.PointerMovedEvent, trackMoved, true);
            track.AddHandler(UIElement.PointerExitedEvent, trackExited, true);
            window.TopMost = true;
            await ActivateBrowsePointerAsync(pointer);
            // 排除起点恰好落在时间轴上的影响，首程移出后才提供可悬停的时长。
            await MoveAsync("origin", null);
            SkipChapter[] marks = [new(0, "第一章"), new(200, "第二章"), new(570, "无图章")];
            Call(vm, "ApplyStatus", handle.Status with { Duration = 600, Position = 60, Chapters = marks });
            Field(vm, "_nowPlaying", new EmbyItem
            {
                Id = "chapter-fixture",
                Name = "离线章节预览",
                Type = EmbyItemType.Movie,
                Chapters = [new() { ImageTag = "still-a" }, new() { StartPositionTicks = TimeSpan.FromSeconds(200).Ticks, ImageTag = "still-b" },
                    new() { StartPositionTicks = TimeSpan.FromSeconds(570).Ticks }]
            });
            Field(vm, "_embyMarks", marks);
            Field(vm, "_playbackScope", fixture.Session.Capture());
            await LayoutAsync(page);
            Require(track.IsLoaded && track.ActualWidth > 400 && track.ActualHeight > 8, "时间轴尚未就位");

            await MoveAsync("text", .15);
            await UntilAsync(() => Volatile.Read(ref counts[0]) > 0);
            await FrameAsync("text", "第一章", null);
            var textHeight = peek.ActualHeight;
            var firstClock = clock.Text;
            var firstLine = line.Margin.Left;
            pause = true;
            gates[0].TrySetResult(true);
            await UntilAsync(() => vm.ChapterStill is not null);
            await FrameAsync("late", "第一章", 0);
            Require(peek.ActualHeight > textHeight + 100 && clock.Text == firstClock && line.Margin.Left == firstLine,
                "指针停住后图片未撑开预览，或读数、竖线意外改变");
            CheckMotion();
            var same = held;
            await MoveAsync("same", .22);
            Require(clock.Text != firstClock && ReferenceEquals(same, HomeMotion.CurrentBoard(image)) && arrivals == 1,
                "同章移动未立即改时刻，或重复触发章图");
            await FrameAsync("same", "第一章", 0);
            CheckMotion();
            pause = false;
            held?.Resume();
            held = null;
            await UntilAsync(() => HomeMotion.CurrentBoard(image) is null);
            CheckStill();
            await FrameAsync("full-end", "第一章", 0);

            await MoveAsync("second-pending", .52);
            await UntilAsync(() => Volatile.Read(ref counts[1]) > 0);
            await FrameAsync("second-pending", "第二章", null);
            await MoveAsync("without", .98);
            gates[1].TrySetResult(true);
            await UntilAsync(() => stills.ContainsKey(1));
            Require(stills[1] is not null && arrivals == 1, "离开后第二章图未入缓存或回填到无图章");
            await FrameAsync("without", "无图章", null);
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
            pause = true;
            await MoveAsync("reduced", .52);
            await FrameAsync("reduced", "第二章", 1);
            CheckMotion();
            HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
            CheckStill();
            held = null;
            await FrameAsync("off-interrupt", "第二章", 1);
            await MoveAsync("off", .03);
            await FrameAsync("off", "第一章", 0);
            CheckStill();
            // 保留同一落点的无提示对照。先让提示在指针静止时出现，再移动到按钮正下方。
            pause = false;
            await MoveAsync("skip-before", .94);
            await FrameAsync("skip-before", "第二章", 1);
            var originalBox = Bounds(peek, _root);
            var originalClock = clock.Text;
            var skips = Get<SkipCoordinator>(vm, "_skips");
            skips.Begin([new SkipSection(SkipSectionKind.Opening, 30, 120, "片头")], 600);
            Field(vm, "_playerUp", true);
            vm.ApplySkipOffer();
            await UntilAsync(() => vm.SkipOffered && skip.Visibility == Visibility.Visible && skip.ActualWidth > 0 && skip.ActualHeight > 0);
            await FrameAsync("skip-arrives", "第二章", 1);
            var offered = Bounds(skip, _root);
            Require(Overlap(originalBox, offered) && originalClock == clock.Text, "未覆盖相同悬停点与跳过按钮争用的区域");
            var rail = Bounds(track, _root);
            // 仅改高时，控件尺寸和按钮边距均不变。记录平台是否补发移动，不能把补发事件当成布局主动对齐。
            var stillBox = Bounds(peek, _root);
            var stillMargin = skip.Margin;
            var stillExits = exits;
            foreach (var (name, height) in new[] { ("height-short", 612), ("height-restored", 620) })
            {
                phase = name;
                Require(pointer.CheckPosition(), $"{name} 改高前指针已易主");
                await LayoutAtClientSizeAsync(page, 960, height);
                await FrameAsync(name, "第二章", 1, heightFrames);
                var bar = Bounds(track, _root);
                var button = Bounds(skip, _root);
                var box = Bounds(peek, _root);
                var delta = height - 620;
                bool Follows(Rect actual, Rect start) => Math.Abs(actual.Top - start.Top - delta) < 1.5
                    && Math.Abs(actual.Left - start.Left) < .6 && Math.Abs(actual.Width - start.Width) < .6
                    && Math.Abs(actual.Height - start.Height) < .6;
                Require(exits == stillExits && clock.Text == originalClock && skip.Margin == stillMargin
                    && Follows(bar, rail) && Follows(button, offered), $"{name} 指针离轨，或时间轴和跳过按钮并非等宽改高");
                if (!Follows(box, stillBox) || button.Left - box.Right < 6.5)
                    defects.Add($"{name} 等宽改高时预览未跟随时间轴，或侵入了按钮间距");
            }
            var underButton = (offered.Left + offered.Width / 2 - rail.Left) / rail.Width;
            Require(underButton is > .68 and < .95 && Math.Abs(underButton - .94) > .005, "跳过按钮不在第二章的可用范围");
            await MoveAsync("skip-overlap", underButton);
            await FrameAsync("skip-overlap", "第二章", 1);
            Require(Bounds(skip, _root).Equals(offered), "悬停预览移动了跳过按钮");
            await MoveAsync("skip-return", .94);
            await FrameAsync("skip-return", "第二章", 1);
            skips.Begin([], 600);
            vm.ApplySkipOffer();
            await UntilAsync(() => !vm.SkipOffered && skip.Visibility == Visibility.Collapsed);
            await FrameAsync("skip-cleared", "第二章", 1);
            if (Math.Abs(Bounds(peek, _root).X - originalBox.X) > 1 || clock.Text != originalClock)
                defects.Add("提示收回后预览未回到同一指针落点");
            Field(vm, "_playerUp", false);
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            CheckStill();
            pause = true;
            await MoveAsync("before-exit", .22);
            await FrameAsync("before-exit", "第一章", 0);
            CheckMotion();
            var beforeExit = exits;
            await MoveAsync("exit", null);
            Require(exits > beforeExit && vm.ChapterStill is null && vm.ChapterClock is null && vm.ChapterCaption is null,
                "指针移出后章节内容未立即清空");
            CheckStill();
            held = null;
            await FrameAsync("exit", null, null);
            Require(counts[0] == 1 && counts[1] == 1 && unexpected == 0 && arrivals == 5, "缓存回看重复取图或图片切换次数错误");
            Require(handle.Commands.Count == 0 && handle.Numbers.Count == 0 && fixture.Actions.Plays == 0,
                "只悬停却发出播放或控制命令");
            pointer.Dispose();
            Require(pointer.Restored && pointer.Interruption is null, "章节探针未归还指针");
            Require(defects.Count == 0, string.Join("，", defects));
            completed = true;
        }
        finally
        {
            try
            {
                try { pointer.Dispose(); }
                finally { window.TopMost = previousTop; }
            }
            finally
            {
                vm.PropertyChanged -= OnStill;
                _root.RemoveHandler(UIElement.PointerMovedEvent, rootMoved);
                track.RemoveHandler(UIElement.PointerMovedEvent, trackMoved);
                track.RemoveHandler(UIElement.PointerExitedEvent, trackExited);
                foreach (var gate in gates) gate.TrySetCanceled();
                Field(playback, "_active", null);
                Field(playback, "_current", null);
                try
                {
                    page.Detach();
                    page.Shutdown();
                    _root.Children.Remove(page);
                    await vm.ShutdownAsync();
                    motion.Restore();
                }
                finally
                {
                    await WritePerformanceEvidenceAsync("chapter-pointer.json", new
                    {
                        completed,
                        phase,
                        moves,
                        frames,
                        heightFrames,
                        defects,
                        counts,
                        unexpected,
                        arrivals,
                        received,
                        overTrack,
                        exits,
                        pointer.Restored,
                        pointer.Interruption,
                        commands = handle.Commands.Count,
                        writes = handle.Numbers.Count,
                        fixture.Actions.Plays,
                        preferencesRestored = motion.IsCurrent
                    });
                }
            }
        }

        async Task MoveAsync(string step, double? fraction)
        {
            phase = step;
            var scale = _root.XamlRoot.RasterizationScale;
            FrameworkElement expected = fraction.HasValue ? track : page;
            var point = expected.TransformToVisual(_root).TransformPoint(new Point(
                expected.ActualWidth * (fraction ?? .4), expected.ActualHeight * .55));
            var target = ProbeScreenPoint(point);
            if (!fraction.HasValue && ShellProbePointer.At(target))
            {
                point = page.TransformToVisual(_root).TransformPoint(new Point(page.ActualWidth * .6, page.ActualHeight * .55));
                target = ProbeScreenPoint(point);
            }
            bool Hits(Point local) => VisualTreeHelper.FindElementsInHostCoordinates(local, _root).Contains(expected);
            var rootStart = received;
            var trackStart = overTrack;
            Require(pointer.CheckPosition() && Hits(point) && pointer.TryMove(target), $"{step} 未获确认的目标或指针");
            var pinned = false;
            NativePoint actual = default;
            await UntilAsync(() =>
            {
                Require(pointer.CheckPosition() && pointer.Owns(target), $"{step} 指针或窗口已易主");
                Require(Native.GetCursorPos(out var at), "无法读取指针");
                if (!pinned && Math.Abs(target.X - at.X) <= 1 && Math.Abs(target.Y - at.Y) <= 1)
                {
                    pinned = pointer.Pin(target, out actual, at);
                    Require(pinned, $"{step} 实际落点已失效");
                }
                if (!pinned) return false;
                var local = BrowsePointerPoint(actual);
                bool Near(Point p) => Math.Abs(p.X - local.X) * scale <= 1 && Math.Abs(p.Y - local.Y) * scale <= 1;
                return received > rootStart && Near(latest) && (!fraction.HasValue || overTrack > trackStart && Near(latestTrack));
            }, attempts: 40);
            var landed = BrowsePointerPoint(actual);
            Require(Hits(landed) && Hits(latest) && pointer.CheckPosition(), $"{step} 事件命中与实际落点不符");
            moves.Add(new { step, fraction, scale, landed.X, landed.Y, eventX = latest.X, eventY = latest.Y, received, overTrack, exits });
            if (fraction.HasValue) CheckReadout();
        }

        void CheckReadout()
        {
            var seconds = Math.Floor(600 * (trackX - .5) / (track.ActualWidth - 1));
            var expected = TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            Require(clock.Text == expected && clock.Visibility == Visibility.Visible && caption.Visibility == Visibility.Visible
                && peek.Visibility == Visibility.Visible && line.Visibility == Visibility.Visible && !peek.IsHitTestVisible
                && clock.Opacity == 1 && caption.Opacity == 1 && peek.Opacity == 1 && Math.Abs(line.Opacity - .33) < .001
                && Math.Abs(line.Margin.Left + .5 - trackX) < .01, $"{phase} 时刻、章名或竖线没有立即跟随指针");
        }

        double Drift() => (image.RenderTransform as TranslateTransform)?.Y ?? 0;
        void CheckStill() => Require(HomeMotion.CurrentBoard(image) is null && image.Opacity == 1 && Drift() == 0,
            $"{phase} 章图没有归位或仍有动画");
        void CheckMotion()
        {
            if (!HomeMotion.AnimationsEnabled)
            {
                CheckStill();
                return;
            }
            var full = HomeMotion.EffectiveLevel == UiAnimationLevel.Full;
            if (!(held is not null && ReferenceEquals(held, HomeMotion.CurrentBoard(image))
                && held.Children.Count == (full ? 2 : 1) && image.Opacity is > .68 and < 1
                && (full ? Drift() is > 0 and < 2 : Drift() == 0)))
                defects.Add($"{phase} 缩略图中帧的轨道、透明度或位移错误");
        }

        static bool Overlap(Rect first, Rect second) => first.Left < second.Right && first.Right > second.Left
            && first.Top < second.Bottom && first.Bottom > second.Top;

        async Task FrameAsync(string step, string? title, int? chapter, List<object>? resized = null)
        {
            phase = step;
            await WaitForDiagnosticsFrameAsync();
            RequireIslandMatchesClient();
            Require(pointer.CheckPosition() && OpenProbePopups().Length == 0, $"{step} 拍屏前存在弹层或指针不稳");
            var shot = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Stopwatch.GetTimestamp(), null).Pixels;
            Require(shot.Stable && pointer.CheckPosition(), $"{step} 拍屏期间窗口移动或指针失效");
            var file = $"chapter-pointer-{step}-screen.png";
            var box = Bounds(peek, _root);
            var bar = Bounds(track, _root);
            var text = Bounds(clock, _root);
            var gap = bar.Top - box.Bottom;
            var board = HomeMotion.CurrentBoard(image);
            var offered = skip.Visibility == Visibility.Visible;
            var button = offered ? Bounds(skip, _root) : default;
            var overlaps = offered && Overlap(box, button);
            var hit = offered && VisualTreeHelper.FindElementsInHostCoordinates(
                new Point(button.Left + button.Width / 2, button.Top + button.Height / 2), _root).Contains(skip);
            Require(Native.GetCursorPos(out var current) && pointer.CheckPosition(current) && pointer.CheckPosition(),
                $"{step} 取证落点已失效");
            var at = BrowsePointerPoint(current);
            var trackHit = VisualTreeHelper.FindElementsInHostCoordinates(at, _root).Contains(track);
            (resized ?? frames).Add(new
            {
                step,
                file,
                shot.Width,
                shot.Height,
                shot.At,
                scale = _root.XamlRoot.RasterizationScale,
                isPrimary = IsBrowsePointerHost(),
                level = HomeMotion.PreferenceLevel.ToString(),
                effective = HomeMotion.EffectiveLevel.ToString(),
                HomeMotion.SystemAnimationsEnabled,
                HomeMotion.GpuPreferenceEnabled,
                trackX,
                lineX = line.Margin.Left,
                lineOpacity = line.Opacity,
                clockOpacity = clock.Opacity,
                clock = clock.Text,
                caption = caption.Text,
                visible = peek.Visibility == Visibility.Visible,
                box.X,
                box.Y,
                widthDip = box.Width,
                heightDip = box.Height,
                offered,
                overlaps,
                hit,
                skipLeft = button.Left,
                skipTop = button.Top,
                skipRight = button.Right,
                skipBottom = button.Bottom,
                trackEvents = overTrack,
                exits,
                trackHit,
                cursorX = at.X,
                cursorY = at.Y,
                barLeft = bar.Left,
                barWidth = bar.Width,
                barHeight = bar.Height,
                skipMarginRight = skip.Margin.Right,
                skipMarginBottom = skip.Margin.Bottom,
                barTop = bar.Top,
                gap,
                clockBottom = text.Bottom,
                picture = image.Source is not null,
                imageOpacity = image.Opacity,
                drift = Drift(),
                tracks = board?.Children.Count ?? 0,
                pausedAtMs = held is null ? (int?)null : 30
            });
            // 先保留旧实现越界的真帧和几何，再做断言。动画时序不从暂停帧推断。
            await shot.SaveAsync(Path.Combine(_options.Paths.LogDirectory, file));
            Require(pointer.CheckPosition() && OpenProbePopups().Length == 0, $"{step} 取证时指针已被接管或弹层开启");
            if (title is null)
            {
                Require(peek.Visibility == Visibility.Collapsed && line.Visibility == Visibility.Collapsed && image.Source is null,
                    "离开时间轴后仍显示预览或竖线");
                return;
            }
            CheckReadout();
            Require(trackHit && Math.Abs(at.X - bar.Left - trackX) * _root.XamlRoot.RasterizationScale <= 1.01,
                $"{step} 实际落点离开时间轴，或与预览读数不一致");
            Require(caption.Text == title, $"{step} 章名错误");
            if (Math.Abs(gap - 12) >= 1.5 || text.Bottom >= bar.Top || text.Top < 0 || box.Left < 7
                || box.Right > _root.ActualWidth - 7 || box.Top < 7)
                defects.Add($"{step} 预览边距错误，与时间轴的间隔为 {gap:0.##} DIP");
            if (vm.SkipOffered != offered || offered && (overlaps || !hit || !skip.IsEnabled || skip.Opacity < .99))
                defects.Add($"{step} 遮挡了跳过提示，或按钮状态、命中异常");
            if (chapter is int index)
                Require(stills.TryGetValue(index, out var still) && still is not null && ReferenceEquals(still, image.Source)
                    && image.Visibility == Visibility.Visible && image.ActualHeight > 100, $"{step} 缩略图与章节不一致");
            else
            {
                Require(image.Source is null && image.Visibility == Visibility.Collapsed, $"{step} 无图时残留了旧图");
                CheckStill();
            }
        }
    }
}
