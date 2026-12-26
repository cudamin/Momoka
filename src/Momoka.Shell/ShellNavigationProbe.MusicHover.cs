using System.Diagnostics;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MusicHoverAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var picture = await FixtureImageAsync(400, 400);
        fixture.Transport.Reply = WithImages(_ => picture, (request, path) =>
        {
            if (!path.EndsWith("/Items", StringComparison.Ordinal)) return null;
            var type = Query(request, "IncludeItemTypes") ?? EmbyItemType.Audio;
            return Json(new ItemsResult
            {
                TotalRecordCount = 80,
                Items = Enumerable.Range(0, 80).Select(i => new EmbyItem
                {
                    Id = $"hover-{type}-{i}",
                    Name = $"匿名音乐 {i + 1}",
                    Type = type,
                    ImageTags = new() { [EmbyImageStore.Primary] = "hover" }
                }).ToList()
            });
        }, "音乐悬停仅允许匿名读取");
        var window = _window!;
        var previousTop = window.TopMost;
        var preference = HomeMotion.PreferenceEnabled;
        var frame = AddProbeFrame();
        var samples = new List<object>();
        var pointer = new ShellProbePointer(window.Handle);
        NativePoint? last = null;
        var scale = _root.XamlRoot.RasterizationScale;
        var moves = 0;
        Point delivered = default;
        PointerEventHandler moved = (_, args) => { moves++; delivered = args.GetCurrentPoint(_root).Position; };
        _root.AddHandler(UIElement.PointerMovedEvent, moved, true);
        try
        {
            ResizeProbeClient(1100, 760);
            var request = fixture.LibraryRoot("音乐封面", "music-hover", "music", fixture.Session.Capture());
            Require(frame.Navigate(typeof(MusicLibraryPage), request), "音乐悬停页未导航");
            var page = (MusicLibraryPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && page.ViewModel.Rows.Count == 80);
            await LayoutAsync(page);
            window.TopMost = true;
            await FocusPointerWindowAsync(pointer, Get<TextBlock>(page, "MusicCount"));
            foreach (var section in new[] { MusicSection.Tracks, MusicSection.Albums })
            {
                HomeMotion.ApplyPreference(true);
                var wall = section == MusicSection.Albums;
                var tab = Get<ToggleButton>(page, wall ? "AlbumsTab" : "TracksTab");
                if (wall)
                {
                    ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(tab)!.GetPattern(PatternInterface.Toggle)).Toggle();
                    await UntilAsync(() => page.ViewModel.Section == section && !page.ViewModel.Busy && tab.IsChecked == true);
                }
                var host = Get<Grid>(page, wall ? "WallHost" : "TrackView");
                await LayoutAsync(host);
                await UntilAsync(() => HomeMotion.CurrentBoard(host) is null && !HoverScrollGate.ScrollingRecently());
                var key = wall ? "TileHoverShade" : "TrackHoverShade";
                Border? shade = null;
                await UntilAsync(() => (shade = Descendants(host).OfType<Border>().FirstOrDefault(element =>
                    element.Name == key && element.IsLoaded && element.ActualHeight > 0 && HoverMask.TryGet(element, out _)
                    && VisualTreeHelper.GetParent(element) is Grid grid && Bounds(host, _root).Contains(Center(grid))
                    && VisualTreeHelper.FindElementsInHostCoordinates(Center(grid), _root).Contains(grid)
                    && grid.Children.OfType<Image>().Any(image => image.Source is not null && CardArtwork.IsRealized(image)))) is not null);
                var cover = (Grid)VisualTreeHelper.GetParent(shade!);
                var rect = Bounds(cover, _root);
                var (x, y) = MusicArtworkProbeRules.HoverPoint(cover.ActualWidth, cover.ActualHeight);
                var hoverPoint = cover.TransformToVisual(_root).TransformPoint(new Point(x, y));
                var card = (Grid)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(cover));
                var title = Descendants(card).OfType<TextBlock>().Single(t => t.Text.StartsWith("匿名音乐 ", StringComparison.Ordinal));
                var originalCover = 0d;
                var originalTitle = 0d;
                // 已选标签没有 ToolTip，停在这里不会唤出刷新提示，也不会压住封面。
                var header = tab;
                Require(HoverMask.TryGet(shade!, out var watch), "真实封面未接入遮罩");
                var mask = watch!;
                var animated = HomeMotion.AnimationsEnabled;
                var clock = Stopwatch.StartNew();
                var rendering = new List<double>();
                void Rendered(object? sender, RenderedEventArgs args)
                {
                    if (mask.Hovered && shade!.Opacity > 0) rendering.Add(clock.Elapsed.TotalMilliseconds);
                }
                await MoveAsync(header);
                await UntilAsync(() => !mask.Hovered && shade!.Opacity == 0);
                await CaptureAsync("before");
                CompositionTarget.Rendered += Rendered;
                try
                {
                    clock.Restart();
                    await MoveAsync(cover, hoverPoint);
                    await UntilAsync(() => mask.Hovered && rendering.Count > 0);
                    await UntilAsync(() => Math.Abs(shade!.Opacity - HoverMask.ShadeOpacity) < .001 && Motion() is null);
                }
                finally { CompositionTarget.Rendered -= Rendered; }
                await CaptureAsync("held");
                await MoveAsync(header);
                await UntilAsync(() => !mask.Hovered && shade!.Opacity == 0 && Motion() is null);
                if (animated)
                {
                    var middle = Pending<Storyboard>();
                    void HoldEntrance()
                    {
                        if (middle.Task.IsCompleted || !mask.Hovered || Motion() is not { } running) return;
                        running.Pause();
                        running.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(44));
                        middle.TrySetResult(running);
                    }
                    void OnEntered(object sender, PointerRoutedEventArgs args) => HoldEntrance();
                    void AtMiddle(object? sender, RenderedEventArgs args) => HoldEntrance();
                    // 首次进入已按实际 Rendered 计时。第二次只冻结生产时钟，独立动画在两次 UI 回调之间也会推进。
                    await UntilAsync(() => !HoverScrollGate.ScrollingRecently());
                    cover.PointerEntered += OnEntered;
                    CompositionTarget.Rendered += AtMiddle;
                    Storyboard board;
                    try
                    {
                        await MoveAsync(cover, hoverPoint);
                        board = await middle.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    }
                    finally
                    {
                        CompositionTarget.Rendered -= AtMiddle;
                        cover.PointerEntered -= OnEntered;
                        samples.Add(new
                        {
                            phase = "interrupt",
                            mask.Hovered,
                            moves,
                            delivered.X,
                            delivered.Y,
                            opacity = shade!.Opacity,
                            started = Motion() is not null,
                            scrolling = HoverScrollGate.ScrollingRecently()
                        });
                    }
                    await WaitForDiagnosticsFrameAsync();
                    await WaitForDiagnosticsFrameAsync();
                    await CaptureAsync("middle");
                    var turn = shade!.Opacity;
                    Require(turn is > 0 and < HoverMask.ShadeOpacity, "遮罩未取到中间帧");
                    await MoveAsync(header);
                    await UntilAsync(() => !mask.Hovered && !ReferenceEquals(board, Motion()));
                    Require(shade.Opacity <= turn + .001, "移出时遮罩跳到全亮");
                    HomeMotion.ApplyPreference(false);
                    Require(Motion() is null && shade.Opacity == 0, "关闭动画后移出未落定");
                }
                HomeMotion.ApplyPreference(false);
                await MoveAsync(cover, hoverPoint);
                await UntilAsync(() => mask.Hovered);
                Require(Motion() is null && Math.Abs(shade!.Opacity - HoverMask.ShadeOpacity) < .001,
                    "关闭动画后悬停反馈丢失");
                await CaptureAsync("disabled");
                await MoveAsync(header);
                await UntilAsync(() => !mask.Hovered && shade!.Opacity == 0);
                if (wall) await ScrollMusicWallAsync(Get<ItemsView>(page, "MusicWall").ScrollView!, true, "hover-tail");
                else await ScrollMusicTracksAsync(Get<ListView>(page, "MusicRows"), 79, "hover-tail");
                await LayoutAsync(host);
                var masks = Descendants(host).OfType<Border>().Where(b => b.Name == key).ToArray();
                Require(masks.Length > 0 && masks.All(b => b.Opacity == 0), "滚动后旧遮罩留在新内容");
                foreach (var border in masks)
                {
                    var image = ((Grid)VisualTreeHelper.GetParent(border)).Children.OfType<Image>().Single();
                    if (!CardArtwork.IsRealized(image)) Require(!HoverMask.TryGet(border, out _), "回收池仍监听悬停");
                }
                samples.Add(new { section = section.ToString(), animated, rendering, moves, masks = masks.Length });

                Storyboard? Motion() => Get<FeedbackMotion?>(mask, "_motion")?.Current;
                async Task CaptureAsync(string phase)
                {
                    Require(last is { } target && pointer.Holds(target), "音乐截图前指针被接管");
                    var bounds = Bounds(cover, _root);
                    Require(Math.Abs(rect.Width - bounds.Width) < .01 && Math.Abs(rect.Height - bounds.Height) < .01
                        && !shade!.IsHitTestVisible, "悬停改变封面尺寸或命中");
                    samples.Add(new
                    {
                        section = section.ToString(),
                        phase,
                        opacity = shade!.Opacity,
                        mask.Hovered,
                        rect.X,
                        rect.Y,
                        rect.Width,
                        rect.Height,
                        moves,
                        elapsed = clock.Elapsed.TotalMilliseconds
                    });
                    var name = $"music-hover-{section}-{phase}-screen.png";
                    await SaveProbeScreenAsync(name);
                    Require(last is { } current && pointer.Holds(current), "音乐截图期间指针被接管");
                    using var stream = File.OpenRead(Path.Combine(_options.Paths.LogDirectory, name)).AsRandomAccessStream();
                    var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
                    var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                        new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
                    var pattern = Contrast(new Rect(bounds.Left + bounds.Width * .35, bounds.Top + bounds.Height * .15,
                        bounds.Width * .5, bounds.Height * .6), 0);
                    var lettering = Contrast(Bounds(title, _root), 0);
                    samples.Add(new { section = section.ToString(), phase, pattern, lettering });
                    if (phase == "before") (originalCover, originalTitle) = (pattern, lettering);
                    else Require(MusicArtworkProbeRules.VisibleUnderShade(pattern, lettering, originalCover, originalTitle),
                        $"{section} {phase} 实拍封面遮罩或标题异常，图案对比 {originalCover:F1} → {pattern:F1}，文字 {originalTitle:F1} → {lettering:F1}");

                    double Contrast(Rect area, double inset) => MusicArtworkProbeRules.Contrast(pixels, (int)decoder.PixelWidth,
                        (int)Math.Ceiling((area.Left + area.Width * inset) * scale), (int)Math.Ceiling((area.Top + area.Height * inset) * scale),
                        (int)Math.Floor((area.Right - area.Width * inset) * scale), (int)Math.Floor((area.Bottom - area.Height * inset) * scale));
                }
            }
            Require(fixture.Actions.Plays == 0, "悬停触发了播放");
            page.Release();
            Require(!Descendants(page).OfType<Border>().Any(b => HoverMask.TryGet(b, out _)), "音乐页离开后仍监听遮罩");
            await WritePerformanceEvidenceAsync("music-hover.json", samples);
        }
        catch (Exception error)
        {
            await WritePerformanceEvidenceAsync("music-hover-failure.json", new { samples, moves, error = error.ToString() });
            throw;
        }
        finally
        {
            _root.RemoveHandler(UIElement.PointerMovedEvent, moved);
            HomeMotion.ApplyPreference(preference);
            try { pointer.Dispose(); }
            finally
            {
                window.TopMost = previousTop;
                ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
                ResizeProbeClient(1420, 980);
            }
        }

        Point Center(FrameworkElement element) => element.TransformToVisual(_root)
            .TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        async Task MoveAsync(FrameworkElement element, Point? destination = null)
        {
            var center = destination ?? Center(element);
            var point = ProbeScreenPoint(center);
            if (ShellProbePointer.At(point)) { point.X += 4; center = new Point(center.X + 4 / scale, center.Y); }
            var count = moves;
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(center, _root).ToArray();
            var owner = pointer.Owns(point);
            var unchanged = last is null || ShellProbePointer.At(last.Value);
            if (!owner || !unchanged || !hits.Contains(element))
            {
                samples.Add(new
                {
                    element.Name,
                    owner,
                    unchanged,
                    center.X,
                    center.Y,
                    hit = HitChain(hits),
                    foreground = Native.GetForegroundWindow().ToInt64(),
                    expected = window.Handle.ToInt64()
                });
                throw new InvalidOperationException($"音乐悬停目标 {element.Name} 未命中或指针已被接管");
            }
            Require(pointer.TryMove(point), "音乐悬停指针未送达");
            last = point;
            await UntilAsync(() => moves > count && Math.Abs(delivered.X - center.X) * scale <= 1 && Math.Abs(delivered.Y - center.Y) * scale <= 1);
            Require(pointer.Pin(point, out _) && VisualTreeHelper.FindElementsInHostCoordinates(delivered, _root).Contains(element),
                "音乐悬停事件与真实指针不一致");
        }
    }
}
