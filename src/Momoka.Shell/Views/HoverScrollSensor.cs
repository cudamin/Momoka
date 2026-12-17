using Momoka.Shell.Interop;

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

    internal static void Reset() => HoverScrollGate.Shared.Reset();
}
