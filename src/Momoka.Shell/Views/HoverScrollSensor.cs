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
    // 只在同一个同步 ViewChanged 内复用屏幕坐标和该窗口的 DIP 坐标。每卡仍按最新布局做命中。
    [ThreadStatic] private static Sample _sample;

    private struct Sample
    {
        internal bool Active, Available, Marked, Outside;
        internal NativePoint Screen;
        internal XamlRoot? Root;
        internal UIElement? Content;
        internal Point Client;
    }

    internal static void Notify(Action? listeners)
    {
        if (listeners is null) return;
        var previous = _sample;
        try
        {
            _sample = new Sample { Active = true, Available = Native.GetCursorPos(out var cursor), Screen = cursor };
            listeners();
        }
        finally { _sample = previous; }
    }

    private static bool TryCursor(out NativePoint cursor)
    {
        if (!_sample.Active) return Native.GetCursorPos(out cursor);
        cursor = _sample.Screen;
        return _sample.Available;
    }

    internal static void Scrolled()
    {
        if (_sample.Marked || !TryCursor(out var cursor)) return;
        if (_sample.Active) _sample.Marked = true;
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
        if (target.XamlRoot is not { } root || !TryCursor(out var cursor)) return false;
        position = (cursor.X, cursor.Y);
        var content = _sample.Content;
        var point = _sample.Client;
        var outside = _sample.Outside;
        if (content is null || !ReferenceEquals(root, _sample.Root))
        {
            content = root.Content;
            if (content is null) return false;
            var id = root.ContentIslandEnvironment?.AppWindowId;
            var handle = id is { } window ? Win32Interop.GetWindowFromWindowId(window) : IntPtr.Zero;
            var scale = root.RasterizationScale;
            if (handle == IntPtr.Zero || scale <= 0 || !Native.ScreenToClient(handle, ref cursor)) return false;
            point = new Point(cursor.X / scale, cursor.Y / scale);
            var size = root.Size;
            outside = point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height;
            if (_sample.Active)
            {
                _sample.Outside = outside;
                _sample.Root = root;
                _sample.Content = content;
                _sample.Client = point;
            }
        }
        if (outside) return false;
        var width = target.ActualWidth;
        var height = target.ActualHeight;
        if (width <= 0 || height <= 0) return false;
        var bounds = target.TransformToVisual(content).TransformBounds(new Rect(0, 0, width, height));
        return bounds.Contains(point);
    }

    internal static void Reset() => HoverScrollGate.Shared.Reset();
}
