using Momoka.Shell.Interop;

namespace Momoka.Shell;

/// <summary>一次匿名探针的鼠标行程。只归还自己移动过、仍停在本窗口上的指针。</summary>
internal sealed class ShellProbePointer(nint window) : IDisposable
{
    private NativePoint? _original;
    private NativePoint? _last;
    private NativePoint? _pinned;
    private bool _interrupted;

    // 绝对坐标输入可能舍入一像素。确认投递后，以系统实际落点判断静止。
    internal bool Pin(NativePoint target, out NativePoint actual)
    {
        actual = default;
        if (_interrupted || _last is not { } last || last.X != target.X || last.Y != target.Y
            || !Holds(target) || !Native.GetCursorPos(out actual)
            || Math.Abs(actual.X - target.X) > 1 || Math.Abs(actual.Y - target.Y) > 1) return false;
        _pinned = actual;
        return true;
    }

    internal bool CheckPosition()
    {
        if (_pinned is { } at && (!Native.GetCursorPos(out var now) || now.X != at.X || now.Y != at.Y || Native.MouseButtonDown()))
            _interrupted = true;
        return !_interrupted;
    }

    internal bool Owns(NativePoint point, bool ownedPopup = false)
    {
        if (!Belongs(Native.WindowFromPoint(point), ownedPopup)) return false;
        var foreground = Native.GetForegroundWindow();
        return foreground == window || ownedPopup && Belongs(foreground, true);
    }

    private bool Belongs(nint handle, bool ownedPopup)
    {
        if (handle == 0 || window == 0) return false;
        Native.GetWindowThreadProcessId(handle, out var pid);
        return pid == (uint)Environment.ProcessId && (Native.GetAncestor(handle, Native.GaRoot) == window
            || ownedPopup && Native.GetAncestor(handle, 3) == window);
    }

    internal static bool At(NativePoint point) => Native.GetCursorPos(out var at)
        && Math.Abs(at.X - point.X) <= 1 && Math.Abs(at.Y - point.Y) <= 1 && !Native.MouseButtonDown();

    internal bool Holds(NativePoint point, bool ownedPopup = false) => Owns(point, ownedPopup) && At(point);

    internal bool TryMove(NativePoint target, bool ownedPopup = false) =>
        Owns(target, ownedPopup) && Move(target);

    // 只给第一次聚焦使用。调用者还须核对实际 XAML 控件，按下前再检查一次命中和位置。
    internal bool TryApproachFocus(NativePoint target) => _last is null
        && Belongs(Native.WindowFromPoint(target), false) && Move(target);

    internal bool CanFocus(NativePoint target) => _last is { } last && last.X == target.X && last.Y == target.Y
        && Belongs(Native.WindowFromPoint(target), false) && At(target);

    private bool Move(NativePoint target, NativePoint? expected = null)
    {
        if (!CheckPosition() || !Native.GetCursorPos(out var at) || !At(_last ?? expected ?? at)) return false;
        _pinned = null;
        if (!Native.MovePointerTo(target.X, target.Y)) return false;
        _original ??= at;
        _last = target;
        return true;
    }

    internal bool Park(NativePoint current, NativePoint target) =>
        _last is null && Holds(current) && Owns(target) && Move(target, current);

    public void Dispose()
    {
        if (_last is not { } last || _original is not { } original) return;
        _last = null;
        _original = null;
        if (CheckPosition() && Holds(last, ownedPopup: true) && (!Native.SetCursorPos(original.X, original.Y) || !At(original)))
            throw new InvalidOperationException("探针指针未能归还到起点");
    }
}
