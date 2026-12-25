using Microsoft.UI;
using Momoka.Shell.Interop;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 把操作系统的物理屏幕光标换算到目标元素在 XamlRoot 内容坐标系中的边界并判断命中。
/// 离窗轮询、封面滚动闸门与侧栏预览共用这一处 Win32 窗口解析、DPI 缩放和
/// <c>TransformToVisual</c> 边界换算，避免几处副本各自漂移。
/// </summary>
internal static class PhysicalCursorHit
{
    /// <summary>目标元素此刻是否被物理光标压中；读不到光标或元素边界时返回 false。</summary>
    internal static bool TryReadOver(FrameworkElement target, out (int X, int Y) position) =>
        TryRead(target, out var over, out position) && over;

    /// <summary>
    /// 读取物理光标并判断是否在目标边界内。<paramref name="position"/> 是转换前的物理屏幕坐标；
    /// 返回 false 表示这次无法完成读取（窗口、DPI、视觉树或光标任一处不可用）。
    /// </summary>
    internal static bool TryRead(FrameworkElement target, out bool over, out (int X, int Y) position)
    {
        over = false;
        position = default;
        if (!TryResolve(target, out var content, out var handle, out var scale, out var size)) return false;
        if (!Native.GetCursorPos(out var cursor)) return false;
        position = (cursor.X, cursor.Y);
        if (!Native.ScreenToClient(handle, ref cursor)) return false;
        // 指针在客户区外是明确未命中。离窗观察器可立即收起遮罩，滚动时也不用逐卡创建变换。
        var point = new Point(cursor.X / scale, cursor.Y / scale);
        if (point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height) return true;
        if (!TryBounds(target, content, out var bounds)) return false;
        over = bounds.Contains(point);
        return true;
    }

    /// <summary>目标元素在 XamlRoot 内容坐标系里的逻辑边界；供离窗观察自检与命中判断共用。</summary>
    internal static bool TryReadBounds(FrameworkElement target, out Rect bounds)
    {
        bounds = default;
        return TryResolve(target, out var content, out _, out _, out _) && TryBounds(target, content, out bounds);
    }

    private static bool TryResolve(FrameworkElement target, out UIElement content, out IntPtr handle, out double scale, out Size size)
    {
        content = null!;
        handle = IntPtr.Zero;
        scale = 1;
        size = default;
        if (target.XamlRoot is not { Content: UIElement rootContent } root
            || target.ActualWidth <= 0 || target.ActualHeight <= 0)
            return false;
        var id = root.ContentIslandEnvironment?.AppWindowId;
        handle = id is { } window ? Win32Interop.GetWindowFromWindowId(window) : IntPtr.Zero;
        scale = root.RasterizationScale;
        if (handle == IntPtr.Zero || scale <= 0) return false;
        content = rootContent;
        size = root.Size;
        return true;
    }

    private static bool TryBounds(FrameworkElement target, UIElement content, out Rect bounds)
    {
        try
        {
            bounds = target.TransformToVisual(content)
                .TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            return true;
        }
        catch (ArgumentException)
        {
            // 容器回收或视觉树脱离时，滞后的指针事件可能晚于元素离树；量不到边界就按未命中处理。
            bounds = default;
            return false;
        }
    }
}
