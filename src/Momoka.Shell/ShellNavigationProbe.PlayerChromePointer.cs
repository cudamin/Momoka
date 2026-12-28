using System.Diagnostics;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 与章节悬停共享独占主屏入口。实际鼠标只移动，不点击、不起播、不发送快捷键。
    private async Task PlayerChromePointerAsync()
    {
        Require(_options.ProbeShell && _options.AnonymousProbe && !_options.InspectShell
            && _options.ProbeSections is { Count: 1 } selected && selected.Contains(ShellProbeSections.ChapterPointer)
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary
            && IsBrowsePointerHost(), "播放边缘显隐需要独占主屏的匿名探针窗口");
        var window = _window!;
        using var motion = new ProbeMotionScope();
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Danmaku.Enabled = false;
        settings.Playback.ReportProgressToServer = false;
        var paths = CreateProbePaths("player-chrome-pointer");
        using var client = new DandanPlayClient(settings, paths.Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("禁止真实播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client)
        { Title = "离线播放控件", Subtitle = "第 2 集 · 本地验证" };
        var page = new PlayerPage();
        var reveal = Get<ChromeReveal>(page, "_chrome");
        var title = Get<Grid>(page, "TitleStrip");
        var bar = Get<Grid>(page, "Bar");
        var row = Get<Grid>(page, "TransportRow");
        var rail = Get<Border>(page, "Rail");
        var seek = Get<Grid>(page, "SeekTrack");
        var back = Get<Button>(page, "BackButton");
        var subtitles = Get<Button>(page, "SubtitleButton");
        var pointer = new ShellProbePointer(window.Handle, IsBrowsePointerHost);
        var originalTop = window.TopMost;
        var moves = new List<object>();
        var frames = new List<object>();
        var defects = new List<string>();
        var phase = "setup";
        var completed = false;
        var received = 0;
        var stamp = 0L;
        Point latest = default;
        PointerEventHandler moved = (_, args) =>
        {
            latest = args.GetCurrentPoint(_root).Position;
            stamp = Stopwatch.GetTimestamp();
            received++;
        };
        try
        {
            page.Attach(vm, new ShellPage(), window);
            _root.Children.Add(page);
            Get<MotionPreferenceWatch>(page, "_playerPreferences").Start();
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(page, 960, 620);
            _root.AddHandler(UIElement.PointerMovedEvent, moved, true);
            window.TopMost = true;
            await ActivateBrowsePointerAsync(pointer);
            var shotHold = Enum.Parse(Get<object>(page, "_holds").GetType(), "Shot");
            Call(page, "Hold", false, shotHold, null);
            reveal.Reset(Environment.TickCount64);
            Call(page, "Render");
            Require(!reveal.HoldChrome && !reveal.KeepChrome, "匿名播放页仍被钉住");
            await MoveAsync("origin", .56, .52);
            foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            {
                HomeMotion.ApplyPreference(level, false);
                foreach (var upper in new[] { true, false })
                {
                    var label = $"{level}-{(upper ? "title" : "bar")}";
                    var strip = upper ? title : row;
                    var host = upper ? title : bar;
                    var button = upper ? back : subtitles;
                    var edge = upper ? .04 : .92;
                    await MoveAsync($"{label}-open", .43, edge);
                    await Task.Delay(300);
                    Require((upper ? reveal.State.Title : reveal.State.Bar) && host.Visibility == Visibility.Visible
                        && strip.IsHitTestVisible && strip.Opacity > .5 && button.IsEnabled, $"{label} 边缘未唤出控件");
                    Require(button.Focus(FocusState.Keyboard) && ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), button),
                        $"{label} 未能聚焦可见按钮");
                    var area = Bounds(button, _root);
                    var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
                    Require(Hits(button, center), $"{label} 可见按钮没有实际命中位置");
                    await CaptureAsync($"{label}-open", host, strip, area, 0);
                    var start = await MoveAsync($"{label}-leave", .49, .48);
                    Require(!(upper ? reveal.State.Title : reveal.State.Bar), $"{label} 指针到达画面中心后控件仍在激活状态");
                    var enabled = HomeMotion.AnimationsEnabled;
                    var expected = !enabled ? 0 : HomeMotion.IsReduced ? 100 : 220;
                    var duration = strip.OpacityTransition.Duration.TotalMilliseconds;
                    if (duration != expected || rail.OpacityTransition.Duration.TotalMilliseconds != expected)
                        defects.Add($"{label} 边缘档位期望 {expected}ms，实际 {duration}ms/{rail.OpacityTransition.Duration.TotalMilliseconds}ms");
                    if (strip.IsHitTestVisible || strip.Opacity != 0 || Hits(button, center) || (!upper && bar.IsHitTestVisible && bar.Visibility == Visibility.Visible))
                        defects.Add($"{label} 退场后仍命中");
                    if (ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), button) || button.Focus(FocusState.Keyboard))
                        defects.Add($"{label} 退场时保留或重新获得了键盘焦点");
                    if ((host.Visibility == Visibility.Visible) != enabled)
                        defects.Add($"{label} 退出首帧的可见性与档位不一致");
                    if (enabled) await Task.Delay(10);
                    await CaptureAsync($"{label}-leaving", host, strip, area, start);
                    await Task.Delay(310);
                    await CaptureAsync($"{label}-closed", host, strip, area, start);
                    if (host.Visibility != Visibility.Collapsed || strip.IsHitTestVisible || Hits(button, center))
                        defects.Add($"{label} 退场后还在树上接收输入");
                    await MoveAsync($"{label}-again", .43, edge);
                    await Task.Delay(270);
                    var reversed = await MoveAsync($"{label}-reverse-out", .49, .48);
                    var backAt = await MoveAsync($"{label}-reverse-in", .43, edge);
                    if (enabled && Stopwatch.GetElapsedTime(reversed, backAt).TotalMilliseconds >= expected)
                        defects.Add($"{label} 反向未落在退场时段");
                    await Task.Delay(310);
                    await CaptureAsync($"{label}-reopened", host, strip, area, backAt);
                    if (host.Visibility != Visibility.Visible || !strip.IsHitTestVisible || !Hits(button, center)
                        || !button.Focus(FocusState.Keyboard)) defects.Add($"{label} 折返后旧收尾影响了新一轮输入");
                    await MoveAsync($"{label}-switch", .49, .48);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
                    if (host.Visibility != Visibility.Collapsed || strip.Opacity != 0 || strip.IsHitTestVisible)
                        defects.Add($"{label} 中途关闭动画未立即落定");
                    HomeMotion.ApplyPreference(level, false);
                }
            }
            Require(fixture.Actions.Plays == 0, "显隐探针意外起播");
            pointer.Dispose();
            Require(pointer.Restored && pointer.Interruption is null, "播放控件显隐探针未归还指针");
            Require(defects.Count == 0, string.Join("，", defects));
            completed = true;
        }
        finally
        {
            try
            {
                try { pointer.Dispose(); }
                finally { window.TopMost = originalTop; }
            }
            finally
            {
                _root.RemoveHandler(UIElement.PointerMovedEvent, moved);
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
                    await WritePerformanceEvidenceAsync("player-chrome-pointer.json", new
                    {
                        completed,
                        phase,
                        moves,
                        frames,
                        defects,
                        received,
                        pointer.Restored,
                        pointer.Interruption,
                        fixture.Actions.Plays,
                        preferencesRestored = motion.IsCurrent,
                        frequency = Stopwatch.Frequency
                    });
                }
            }
        }

        bool Hits(FrameworkElement element, Point at) => VisualTreeHelper.FindElementsInHostCoordinates(at, _root).Contains(element);

        async Task<long> MoveAsync(string step, double x, double y)
        {
            phase = step;
            var scale = _root.XamlRoot.RasterizationScale;
            Point Local(double fraction) => page.TransformToVisual(_root).TransformPoint(new Point(
                page.ActualWidth * fraction, page.ActualHeight * y));
            var point = Local(x);
            if (step == "origin" && ShellProbePointer.At(ProbeScreenPoint(point))) point = Local(.39);
            var target = ProbeScreenPoint(point);
            var before = received;
            Require(pointer.CheckPosition() && Hits(page, point) && pointer.TryMove(target), $"{step} 播放页未接管目标位置");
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
                if (!pinned || received == before) return false;
                var local = BrowsePointerPoint(actual);
                return Math.Abs(latest.X - local.X) * scale <= 1 && Math.Abs(latest.Y - local.Y) * scale <= 1;
            }, attempts: 40);
            var landed = BrowsePointerPoint(actual);
            Require(Hits(page, landed) && Hits(page, latest) && pointer.CheckPosition(), $"{step} 实际命中不符");
            moves.Add(new { step, scale, landed.X, landed.Y, eventX = latest.X, eventY = latest.Y, received, stamp });
            return stamp;
        }

        async Task CaptureAsync(string step, FrameworkElement host, FrameworkElement strip, Rect area, long start)
        {
            phase = step;
            await WaitForDiagnosticsFrameAsync();
            RequireIslandMatchesClient();
            Require(pointer.CheckPosition() && OpenProbePopups().Length == 0 && IsBrowsePointerHost(), $"{step} 拍屏前窗口或指针失效");
            var shot = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Stopwatch.GetTimestamp(), null).Pixels;
            Require(shot.Stable && pointer.CheckPosition(), $"{step} 拍屏期间窗口或指针移动");
            var file = $"player-chrome-{step}-screen.png";
            frames.Add(new
            {
                step,
                file,
                shot.Width,
                shot.Height,
                shot.At,
                scale = _root.XamlRoot.RasterizationScale,
                area.Left,
                area.Top,
                area.Right,
                area.Bottom,
                elapsed = start == 0 ? 0 : Stopwatch.GetElapsedTime(start, shot.At).TotalMilliseconds,
                level = HomeMotion.PreferenceLevel.ToString(),
                effective = HomeMotion.EffectiveLevel.ToString(),
                HomeMotion.SystemAnimationsEnabled,
                duration = strip.OpacityTransition.Duration.TotalMilliseconds,
                visible = host.Visibility == Visibility.Visible,
                strip.IsHitTestVisible,
                strip.Opacity,
                railOpacity = rail.Opacity,
                seekOpacity = seek.Opacity,
                title = reveal.State.Title,
                bar = reveal.State.Bar,
                tab = (FocusManager.GetFocusedElement(_root.XamlRoot) as FrameworkElement)?.Name
            });
            await shot.SaveAsync(Path.Combine(_options.Paths.LogDirectory, file));
        }
    }
}
