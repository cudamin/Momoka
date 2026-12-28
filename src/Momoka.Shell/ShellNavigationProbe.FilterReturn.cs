using Microsoft.UI.Windowing;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Views;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task FilterReturnAsync() => FilterJourneyAsync(manual: false);

    private async Task FilterJourneyAsync(bool manual)
    {
        Require(!manual || _options.InspectShell && !DualScreenProbe.IsPaired, "筛选键鼠交替只在独立匿名检查台记录");
        using var fixture = CreateFixture();
        var server = new LibraryBatchServer(MediaServerKind.Emby, await FixtureImageAsync());
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("filter-return.invalid");
        var capabilities = new ServerCapabilities(fixture.Session);
        await capabilities.ProbeAsync();
        fixture.Actions.MenuPermissions = scope => capabilities.PermissionsFor(scope.Key);
        var frame = new Frame { CacheSize = 2 };
        var failures = new List<string>();
        var log = Path.Combine(_options.Paths.LogDirectory, manual ? "filter-input.txt" : "filter-return.txt");
        using var stop = new CancellationTokenSource();
        KeyboardManualPrompt? prompt = null;
        FrameworkElement host = frame;
        if (manual)
        {
            prompt = new KeyboardManualPrompt(_ => stop.Cancel());
            prompt.Surface.Margin = new Thickness(0, 40, 0, 0);
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(frame, 1);
            grid.Children.Add(frame);
            grid.Children.Add(prompt.Surface);
            host = grid;
        }
        _root.Children.Add(host);
        try
        {
            ResizeProbeClient(1060, 820);
            var request = fixture.LibraryRoot("电影", "1", "movies", fixture.Session.Capture());
            Require(frame.Navigate(typeof(LibraryPage), request, new SuppressNavigationTransitionInfo()), "匿名电影库导航失败");
            var page = (LibraryPage)frame.Content;
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 3);
            await LayoutAsync(page);
            File.WriteAllText(log, $"动画={HomeMotion.AnimationsEnabled} 缩放={page.XamlRoot.RasterizationScale}\n");
            await ExerciseAsync(page, settings: false);
            if (!manual) await ExerciseAsync(page, settings: true);
            Require(server.Writes.Count == 0 && server.ExtendedWrites.Count == 0 && fixture.Actions.Plays == 0,
                "面板流程产生了媒体写入或播放");
            Require(failures.Count == 0, string.Join("，", failures));
            stop.Token.ThrowIfCancellationRequested();
            if (manual) File.AppendAllText(log, "complete writes=0 plays=0\n");
        }
        finally
        {
            if (frame.Content is LibraryPage page) page.Release();
            _root.Children.Remove(host);
            ResizeInspect(1420, 980);
        }

        async Task ExerciseAsync(LibraryPage page, bool settings)
        {
            var name = settings ? "settings" : "filter";
            var entry = Get<Button>(page, settings ? "LibrarySettingsButton" : "FilterButton");
            var overlay = settings ? page.SettingsOverlay : page.FilterOverlay;
            var scrim = settings ? page.SettingsScrim : page.FilterScrim;
            await UntilAsync(() => entry.IsLoaded && entry.ActualWidth > 0 && page.XamlRoot.IsHostVisible);
            if (manual)
            {
                AutomationProperties.SetAutomationId(entry, "FilterButton");
                await ObserveAsync(entry, null, "用鼠标单击工具栏的筛选。",
                    () => overlay.IsHitTestVisible && overlay.Visibility == Visibility.Visible);
            }
            else
            {
                Require(entry.Focus(FocusState.Keyboard) && Focused() == entry, name + " 入口没有键盘焦点");
                Invoke(entry);
            }
            await UntilAsync(() => overlay.Visibility == Visibility.Visible && page.OverlayMotionSettled);
            await LayoutAsync(overlay);
            UserControl pane = settings ? page.SettingsPane : page.FilterPane;
            var close = Get<Button>(pane, settings ? "SettingsCloseButton" : "FilterCloseButton");
            if (manual) AutomationProperties.SetAutomationId(close, "FilterCloseButton");
            var motion = Get<SurfaceMotion>(page, settings ? "_settingsMotion" : "_filterMotion");
            var shade = Get<SurfaceMotion>(page, settings ? "_settingsScrimMotion" : "_filterScrimMotion");
            Check("open", inside: true);
            await CaptureAsync("open");

            if (manual) await ObserveAsync(close, VirtualKey.Escape, "按 Esc 关闭筛选。退场会暂停在第 70 毫秒。", () => !motion.IsShown);
            else Invoke(close);
            await UntilAsync(() => !motion.IsShown);
            FreezeExit();
            Check("exit", inside: false);
            await CaptureAsync("exit");
            // 即使 UIA 可穿过遮罩，也要单独检查实际命中。
            if (manual) await ObserveAsync(entry, VirtualKey.Enter, "按 Enter 再次打开筛选。", () => motion.IsShown);
            else Invoke(entry);
            await UntilAsync(() => motion.IsShown && page.OverlayMotionSettled);
            await LayoutAsync(overlay);
            Check("reverse", inside: true);
            await CaptureAsync("reverse");
            if (manual) await ObserveAsync(close, null, "用鼠标单击面板标题旁的关闭筛选按钮。", () => !motion.IsShown);
            else Invoke(scrim);
            await UntilAsync(() => overlay.Visibility == Visibility.Collapsed && page.OverlayMotionSettled);
            Check("closed", inside: false);
            if (!manual) await CaptureAsync("closed");

            if (manual) await ObserveAsync(entry, VirtualKey.Enter, "按 Enter 打开筛选。", () => motion.IsShown);
            else Invoke(entry);
            await UntilAsync(() => motion.IsShown && page.OverlayMotionSettled);
            if (manual) await ObserveAsync(close, VirtualKey.Escape, "按 Esc 关闭。检查台将自动离页、返回并核对排序焦点。", () => !motion.IsShown);
            else Invoke(scrim);
            await UntilAsync(() => !motion.IsShown);
            FreezeExit();
            Require(page.ViewModel.NavigationReuseEligible && frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo()),
                name + " 缓存根库离页失败");
            Require(overlay.Visibility == Visibility.Collapsed && page.OverlayMotionSettled, name + " 离页遗留面板动画");
            await LayoutAsync((Page)frame.Content);
            await UntilAsync(() => !page.IsLoaded);
            frame.GoBack(new SuppressNavigationTransitionInfo());
            Require(ReferenceEquals(frame.Content, page), name + " 未复用匿名电影库");
            await LayoutAsync(page);
            await UntilAsync(() => page.IsLoaded && page.IsReady && !page.ViewModel.Busy && entry.ActualWidth > 0);
            var next = Get<Button>(page, "SortButton");
            Require(next.Focus(FocusState.Keyboard), name + " 返回后排序入口无法接收焦点");
            await CaptureAsync("return", settle: true);
            Check("return", inside: false, afterReturn: next);

            async Task CaptureAsync(string stage, bool settle = false)
            {
                var prefix = $"filter-return-{name}-{stage}";
                if (settle) await SaveSettledFrameAsync(frame, prefix + ".png");
                else await SaveReturnFrameAsync(frame, prefix + ".png");
                // 检查台只观察外部输入，避免在操作期间主动置顶、处理悬停提示或打断鼠标。
                if (!manual) await SaveProbeScreenAsync(prefix + "-screen.png");
            }

            FrameworkElement? Focused() => FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;

            // 只观察控件收到的真实事件。动作和按键由检查台外发起；UIA Invoke 不能替代鼠标按放。
            async Task ObserveAsync(Button button, VirtualKey? key, string instruction, Func<bool> changed)
            {
                var input = new FilterInputWitness();
                PointerEventHandler press = (_, e) =>
                {
                    if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                        && e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) input.Press(e.Pointer.PointerId);
                };
                PointerEventHandler release = (_, e) =>
                {
                    if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                        && !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) input.Release(e.Pointer.PointerId);
                };
                KeyEventHandler down = (_, e) =>
                {
                    if (e.Key is VirtualKey.Enter or VirtualKey.Escape or VirtualKey.Space)
                        input.Key(e.Key == key && Focused() == button, e.KeyStatus.WasKeyDown);
                };
                button.AddHandler(UIElement.PointerPressedEvent, press, true);
                button.AddHandler(UIElement.PointerReleasedEvent, release, true);
                button.AddHandler(UIElement.PreviewKeyDownEvent, down, true);
                try
                {
                    var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle);
                    Require(DisplayArea.GetFromWindowId(id, DisplayAreaFallback.Nearest).IsPrimary,
                        "请在主屏单独执行筛选键鼠复验");
                    prompt!.ShowInstruction(instruction);
                    await UntilAsync(() =>
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        return changed();
                    }, attempts: 2400);
                    Require(Interop.Native.GetForegroundWindow() == _window.Handle
                        && DisplayArea.GetFromWindowId(id, DisplayAreaFallback.Nearest).IsPrimary, "筛选操作未落在主屏前台检查台");
                    Require(input.Complete(key.HasValue), $"{button.Name} 未收到预期的鼠标按放或按键");
                }
                finally
                {
                    button.RemoveHandler(UIElement.PointerPressedEvent, press);
                    button.RemoveHandler(UIElement.PointerReleasedEvent, release);
                    button.RemoveHandler(UIElement.PreviewKeyDownEvent, down);
                    File.AppendAllText(log, $"input={button.Name} key={key?.ToString() ?? "mouse"} "
                        + $"press={input.Presses} release={input.Releases} keys={input.Keys} valid={input.Complete(key.HasValue)}\n");
                }
            }

            void FreezeExit()
            {
                if (HomeMotion.AnimationsEnabled)
                    Require(motion.IsAnimating && overlay.Visibility == Visibility.Visible, name + " 未捕获退场");
                foreach (var board in new[] { motion.CurrentBoard, shade.CurrentBoard })
                {
                    board?.Pause();
                    board?.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(70));
                }
            }

            void Check(string stage, bool inside, Button? afterReturn = null)
            {
                var point = entry.TransformToVisual(_root).TransformPoint(new(entry.ActualWidth / 2, entry.ActualHeight / 2));
                var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).ToArray();
                var focus = Focused();
                var expected = inside ? close : afterReturn ?? entry;
                var ok = focus == expected && (inside ? hits.Contains(scrim) : hits.Contains(entry) && !hits.Contains(scrim));
                File.AppendAllText(log, $"{name} {stage} 可见={overlay.Visibility} 退场={!motion.IsShown && motion.IsAnimating} "
                    + $"焦点={focus?.Name}/{focus?.GetType().Name} 预期={expected.Name} 入口命中={hits.Contains(entry)} "
                    + $"遮罩命中={hits.Contains(scrim)} 通过={ok}\n");
                if (!ok) failures.Add($"{name} {stage} 焦点或命中错误");
            }
        }
    }
}
