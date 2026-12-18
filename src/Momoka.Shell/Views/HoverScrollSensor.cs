using Microsoft.UI;
using Momoka.Shell.Interop;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 把操作系统的物理光标读数接到 <see cref="HoverScrollGate"/>。WinUI 会在内容滚动或树变化时
/// 给并未移动的指针补发移动/进入事件，只有 <c>GetCursorPos</c> 的坐标变化才代表手真的动了。
/// </summary>
internal static class HoverScrollSensor
{
    internal static void Scrolled()
    {
        if (!Native.GetCursorPos(out var cursor)) return;
        HoverScrollGate.Shared.Scrolled(cursor.X, cursor.Y);
    }

    internal static bool AllowsPointer()
    {
        var gate = HoverScrollGate.Shared;
        if (!gate.IsBlocked) return true;
        if (!Native.GetCursorPos(out var cursor)) return true;
        return gate.Allows(cursor.X, cursor.Y);
    }

    /// <summary>
    /// 滚动落定窗口：滚动动画的每一拍都会刷新闸门时刻，静止指针下补发的指针事件或 100ms 兜底收起
    /// 都落在这个窗口内，遮罩必须当场落定，不再等 180ms／240ms 淡入淡出。指针轻微抖动或补发事件
    /// 早于同一拍滚动回调时坐标闸门可能已经放行，时间窗口仍然成立。
    /// </summary>
    internal const long ScrollSnapWindowMs = 180;

    internal static bool ScrollingRecently() =>
        HoverScrollGate.Shared.ScrolledWithin(Environment.TickCount64, ScrollSnapWindowMs);

    /// <summary>
    /// 按物理光标判断指针此刻是否压在目标元素上；滚动时内容从静止指针下方经过也立即算数，
    /// 不等待 WinUI 补发的进入／移动事件。
    /// </summary>
    internal static bool TryReadPointerOver(FrameworkElement target, out (int X, int Y) position)
    {
        position = default;
        if (target.XamlRoot is not { Content: UIElement content } root
            || target.ActualWidth <= 0 || target.ActualHeight <= 0)
            return false;
        if (!Native.GetCursorPos(out var cursor)) return false;
        position = (cursor.X, cursor.Y);
        var id = root.ContentIslandEnvironment?.AppWindowId;
        var handle = id is { } window ? Win32Interop.GetWindowFromWindowId(window) : IntPtr.Zero;
        if (handle == IntPtr.Zero || root.RasterizationScale <= 0 || !Native.ScreenToClient(handle, ref cursor))
            return false;
        var bounds = target.TransformToVisual(content)
            .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
        return bounds.Contains(new Point(cursor.X / root.RasterizationScale, cursor.Y / root.RasterizationScale));
    }

    internal static void Reset() => HoverScrollGate.Shared.Reset();
}
