using Microsoft.UI.Windowing;
using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 专用子分区只接受独占主屏。原 library 仍可在双屏任务的主屏上运行。
    private bool IsBrowsePointerHost()
    {
        var selected = _options.ProbeSections;
        var dedicated = selected is not null && !selected.Contains(ShellProbeSections.Library)
            && (selected.Contains(ShellProbeSections.SidebarPointer) || selected.Contains(ShellProbeSections.WallPointer)
                || selected.Contains(ShellProbeSections.ChapterPointer));
        if (!_options.ProbeShell || _options.InspectShell || !ShellProbeSections.AllowsPointer(selected)
            || DualScreenProbe.IsSecondary || dedicated && (DualScreenProbe.IsPaired || _options.Screen != ScreenPlacement.Primary)
            || _window is not { } window || !Native.IsWindowVisible(window.Handle) || Native.IsIconic(window.Handle)
            || !Native.GetWindowRect(window.Handle, out var rect)) return false;
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        var display = DisplayArea.GetFromWindowId(id, DisplayAreaFallback.Nearest);
        var area = display.OuterBounds;
        return display.IsPrimary && rect.Width > 0 && rect.Height > 0 && rect.Left >= area.X && rect.Top >= area.Y
            && rect.Right <= area.X + area.Width && rect.Bottom <= area.Y + area.Height;
    }

    // 这些行程不需要按键，激活失败时不能用点击控件补救。
    private async Task ActivateBrowsePointerAsync(ShellProbePointer pointer)
    {
        Require(IsBrowsePointerHost(), "需要主屏可见的匿名探针窗口，指针子分区须独占主屏");
        var window = _window!;
        window.Activate();
        await UntilAsync(() => Native.GetForegroundWindow() == window.Handle);
        Require(pointer.PinAfterFocus() && pointer.CheckPosition(), "主屏前台窗口或指针起点不稳定");
    }

    // 收起时封面会被移出视觉树。用移出前保存的控件集合核对旧落点和焦点，避免漏掉已脱树的按钮。
    private void VerifyBrowseExit(ShellProbePointer pointer, TextBlock away, Point former,
        HashSet<DependencyObject> hidden, List<object> evidence, string stage, FrameworkElement? poster = null)
    {
        Require(Native.GetCursorPos(out var at) && pointer.CheckPosition(at) && pointer.CheckPosition(), "移出取证时指针或前台已易主");
        var destination = BrowsePointerPoint(at);
        var landed = VisualTreeHelper.FindElementsInHostCoordinates(destination, _root).Contains(away);
        var hits = VisualTreeHelper.FindElementsInHostCoordinates(former, _root).ToArray();
        var staleHit = hits.Any(hidden.Contains);
        var focus = FocusManager.GetFocusedElement(_root.XamlRoot) as DependencyObject;
        var staleFocus = focus is not null && hidden.Contains(focus);
        var originalCard = poster is null || hits.Contains(poster);
        evidence.Add(new { stage, landed, former.X, former.Y, staleHit, staleFocus, originalCard, focus = focus?.GetType().Name });
        Require(landed && originalCard && !staleHit && !staleFocus && pointer.CheckPosition(),
            "移出后目标改变，或收起层仍占用命中或焦点");
    }

    private Point BrowsePointerPoint(NativePoint actual)
    {
        var scale = _root.XamlRoot.RasterizationScale;
        Require(scale > 0 && Native.ScreenToClient(_window!.Handle, ref actual), "无法换算实际指针落点");
        return new Point(actual.X / scale, actual.Y / scale);
    }

    private NativePoint ProbeScreenPoint(Point point)
    {
        var scale = _root.XamlRoot.RasterizationScale;
        var target = new NativePoint { X = (int)Math.Round(point.X * scale), Y = (int)Math.Round(point.Y * scale) };
        Require(Native.ClientToScreen(_window!.Handle, ref target), "无法换算探针屏幕坐标");
        return target;
    }

    // 激活可能异步完成。仅在键鼠分区点指定的无操作文字取得焦点。
    private async Task FocusPointerWindowAsync(ShellProbePointer pointer, TextBlock label)
    {
        var window = _window!;
        window.Activate();
        await WaitForDiagnosticsFrameAsync();
        if (Native.GetForegroundWindow() == window.Handle) return;
        Require(ShellProbeSections.AllowsPointer(_options.ProbeSections)
            && label.IsLoaded && !label.IsTextSelectionEnabled && label.ActualWidth > 0 && label.ActualHeight > 0,
            $"没有可安全聚焦的页面文字 {label.Name}");
        var local = label.TransformToVisual(_root).TransformPoint(new Point(label.ActualWidth / 2, label.ActualHeight / 2));
        var target = ProbeScreenPoint(local);
        bool HitLabel(NativePoint? landed = null)
        {
            var live = ProbeScreenPoint(local);
            if (live.X != target.X || live.Y != target.Y || !HitsText(local)) return false;
            if (landed is not { } at) return true;
            var scale = _root.XamlRoot.RasterizationScale;
            return scale > 0 && Native.ScreenToClient(window.Handle, ref at) && HitsText(new Point(at.X / scale, at.Y / scale));
        }
        bool HitsText(Point at)
        {
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(at, _root).ToArray();
            return hit.FirstOrDefault() == label && !hit.Any(element => element is ButtonBase or SelectorItem or TextBox);
        }
        var stage = "approach";
        var clicked = false;
        var polls = 0;
        try
        {
            Require(HitLabel() && pointer.TryApproachFocus(target), $"聚焦文字 {label.Name} 被遮挡或已离开");
            stage = "arrival";
            await UntilAsync(() => pointer.CanFocus(target), attempts: 20);
            Require(Native.GetCursorPos(out var landed) && pointer.CheckFocusPosition(target, landed), "无法确认聚焦文字的实际落点");
            if (Native.GetForegroundWindow() != window.Handle)
            {
                stage = "click";
                Require(HitLabel(landed), "聚焦文字点击前命中失效");
                Require(pointer.CheckFocusPosition(target, landed), "聚焦文字点击前指针被接管或落点失效");
                clicked = MusicVolumeInput.Click();
                Require(clicked, "匿名探针未收到页面聚焦点击");
            }
            stage = "activation";
            await UntilAsync(() =>
            {
                polls++;
                Require(pointer.CheckFocusPosition(target, landed), "等待前台时指针被接管或聚焦文字被遮挡");
                var active = pointer.Holds(target);
                Require(pointer.Interruption is null, "窗口激活时聚焦落点已变化");
                return active;
            }, attempts: 80);
            stage = "confirm";
            Require(HitLabel(landed) && pointer.Holds(target) && pointer.CheckFocusPosition(target, landed), "聚焦后文字或落点已变化");
            stage = "ready";
        }
        catch (TimeoutException error)
        {
            throw new TimeoutException($"聚焦文字 {label.Name} 在 {stage} 阶段超时，详见 pointer-focus.txt", error);
        }
        finally
        {
            var located = Native.GetCursorPos(out var at);
            var near = located && Math.Abs(at.X - target.X) <= 1 && Math.Abs(at.Y - target.Y) <= 1;
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "pointer-focus.txt"),
                $"label={label.Name} stage={stage} clicked={clicked} polls={polls} located={located} near={near} " +
                $"stable={pointer.CheckPosition()} down={Native.MouseButtonDown()} ownWindow={pointer.OwnsWindow(target)} " +
                $"actualWindow={located && pointer.OwnsWindow(at)} foreground={Native.GetForegroundWindow() == window.Handle} " +
                $"interruption={pointer.Interruption ?? "none"}\n");
        }
    }
}
