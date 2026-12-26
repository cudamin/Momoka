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
    // ViewChanged 同步分发给一整面墙。只在这次分发内复用读数，嵌套滚动结束后恢复外层坐标。
    [ThreadStatic] private static ScrollSample _scroll;

    private struct ScrollSample
    {
        internal bool Active, Available;
        internal NativePoint Screen;
        internal XamlRoot? Root;
        internal Point Client;
    }

    internal static void NotifyScroll(Action? listeners)
    {
        if (listeners is null) return;
        var previous = _scroll;
        try
        {
            _scroll = new ScrollSample { Active = true, Available = Native.GetCursorPos(out var cursor), Screen = cursor };
            listeners();
        }
        finally { _scroll = previous; }
    }

    internal static bool TryReadCursor(out NativePoint cursor)
    {
        if (!_scroll.Active) return Native.GetCursorPos(out cursor);
        cursor = _scroll.Screen;
        return _scroll.Available;
    }

    /// <summary>目标元素此刻是否被物理光标压中；读不到光标或元素边界时返回 false。</summary>
    internal static bool TryReadOver(FrameworkElement target, out (int X, int Y) position, PreviewScrollWatch? watch = null) =>
        TryRead(target, out var over, out position, watch) && over;

    /// <summary>
    /// 读取物理光标并判断是否在目标边界内。<paramref name="position"/> 是转换前的物理屏幕坐标；
    /// 返回 false 表示这次无法完成读取（窗口、DPI、视觉树或光标任一处不可用）。
    /// </summary>
    internal static bool TryRead(FrameworkElement target, out bool over, out (int X, int Y) position, PreviewScrollWatch? watch = null)
    {
        over = false;
        position = default;
        if (!TryReadCursor(out var cursor) || target.XamlRoot is not { } root) return false;
        position = (cursor.X, cursor.Y);
        UIElement content;
        Size size;
        Point point;
        if (_scroll.Active && ReferenceEquals(_scroll.Root, root))
        {
            if (root.Content is not UIElement current || target.ActualWidth <= 0 || target.ActualHeight <= 0) return false;
            content = current;
            size = root.Size;
            point = _scroll.Client;
        }
        else
        {
            if (!TryResolve(target, out content, out var handle, out var scale, out size)
                || !Native.ScreenToClient(handle, ref cursor)) return false;
            point = new Point(cursor.X / scale, cursor.Y / scale);
            if (_scroll.Active)
            {
                _scroll.Root = root;
                _scroll.Client = point;
            }
        }
        // 不能缓存卡片位置或命中结论。滚动期间布局和可见范围都可能变化。
        if (point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height) return true;
        if (!TryBounds(target, content, out var bounds)) return false;
        over = bounds.Contains(point) && (watch is null || watch.ContainsPoint(content, point));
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

    internal static bool TryBounds(FrameworkElement target, UIElement content, out Rect bounds)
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
