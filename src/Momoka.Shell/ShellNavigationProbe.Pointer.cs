using Momoka.Infrastructure;
using Momoka.Shell.Interop;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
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
        bool HitLabel()
        {
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(local, _root).ToArray();
            var live = ProbeScreenPoint(local);
            return live.X == target.X && live.Y == target.Y && hit.FirstOrDefault() == label
                && !hit.Any(element => element is ButtonBase or SelectorItem or TextBox);
        }
        Require(HitLabel() && pointer.TryApproachFocus(target), $"聚焦文字 {label.Name} 被遮挡或已离开");
        await UntilAsync(() => pointer.CanFocus(target), attempts: 20);
        if (Native.GetForegroundWindow() != window.Handle)
            Require(HitLabel() && pointer.CanFocus(target) && MusicVolumeInput.Click(), "匿名探针未收到页面聚焦点击");
        await UntilAsync(() => pointer.Holds(target), attempts: 80);
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "pointer-focus.txt"),
            $"label={label.Name}, at={target.X},{target.Y}, host={window.Handle}, foreground={Native.GetForegroundWindow()}\n");
    }
}
