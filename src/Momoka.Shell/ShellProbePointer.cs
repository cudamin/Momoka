using Momoka.Shell.Interop;

namespace Momoka.Shell;

/// <summary>一次匿名探针的鼠标行程。只归还自己移动过、仍停在本窗口上的指针。</summary>
internal sealed class ShellProbePointer(nint window, Func<bool>? checkHost = null) : IDisposable
{
    private NativePoint? _original;
    private NativePoint? _last;
    private NativePoint? _pinned;
    private NativePoint? _focusLanding;
    private bool _lastOwnedPopup;
    internal string? Interruption { get; private set; }
    internal bool Restored { get; private set; }

    // 绝对坐标输入可能舍入一像素。确认投递后，以系统实际落点判断静止。
    internal bool Pin(NativePoint target, out NativePoint actual, NativePoint? observed = null)
    {
        actual = default;
        if (Interruption is not null || _last is not { } last || last.X != target.X || last.Y != target.Y
            || !Holds(target, out actual)) return false;
        if (observed is { } first && (first.X != actual.X || first.Y != actual.Y)) return Interrupt("moved");
        _pinned = actual;
        return checkHost is null || CheckPosition();
    }

    // 窗口可能自行取得焦点。首程也锁定实际位置，让 Move 在核对窗口归属后复查有无用户接管。
    internal bool PinAfterFocus()
    {
        if (Interruption is not null || _pinned is not null || !HostReady() || Native.GetForegroundWindow() != window) return false;
        if (_focusLanding is { } landing && _last is { } target)
        {
            if (!CheckFocusPosition(target, landing)) return false;
            _pinned = landing;
            _focusLanding = null;
            return true;
        }
        if (_last is { } last) return Pin(last, out _);
        if (!Native.GetCursorPos(out var at) || Native.MouseButtonDown()) return false;
        _pinned = at;
        return true;
    }

    // 图标栏和海报墙全程只允许主屏前台主窗。系统舍入后的实际点也必须仍在本窗内。
    // 首次聚焦未发出移动前，用户原来的指针可能在窗外，此时只记录原点，不要求它属于本窗。
    private bool HostReady() => checkHost is null || (checkHost() && Native.GetForegroundWindow() == window)
        || Interrupt("host");

    internal bool CheckPosition()
    {
        if (Interruption is not null || !HostReady()) return false;
        if ((_pinned ?? _focusLanding) is not { } at) return checkHost is null || !Native.MouseButtonDown() || Interrupt("button");
        if (checkHost is not null && _last is { } target)
        {
            if (!CheckPosition(at)) return false;
            if (!Owns(target) || !Owns(at)) return Interrupt("landing-window");
        }
        return CheckPosition(at);
    }

    // 聚焦点击后前台可能晚到。首次实际落点一经确认，哪怕只移动一像素也不再接管。
    internal bool CheckPosition(NativePoint at)
    {
        if (Interruption is not null) return false;
        if (!Native.GetCursorPos(out var now)) return Interrupt("unreadable");
        if (now.X != at.X || now.Y != at.Y) return Interrupt("moved");
        if (Native.MouseButtonDown()) return Interrupt("button");
        return true;
    }

    private bool Interrupt(string reason)
    {
        Interruption ??= reason;
        return false;
    }

    // 初次投递允许系统舍入。实际落点仍须属于主窗，不能点到相邻外窗或弹层。
    internal bool CheckFocusPosition(NativePoint target, NativePoint actual)
    {
        // CanFocus 的容差只用于首次到达。检查实际落点归属前后都须严格静止，不能漏过短暂偏移。
        if (_last is not { } last || last.X != target.X || last.Y != target.Y
            || Math.Abs(actual.X - target.X) > 1 || Math.Abs(actual.Y - target.Y) > 1) return Interrupt("off-target");
        if (_focusLanding is { } landing && (actual.X != landing.X || actual.Y != landing.Y)) return Interrupt("moved");
        if (!OwnsWindow(target)) return Interrupt("target-window");
        if (!CheckPosition(actual)) return false;
        if (!OwnsWindow(actual)) return Interrupt("landing-window");
        return CheckPosition(actual);
    }

    internal bool OwnsWindow(NativePoint point) => Belongs(Native.WindowFromPoint(point), false);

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

    private static bool Near(NativePoint point, NativePoint at) =>
        Math.Abs(at.X - point.X) <= 1 && Math.Abs(at.Y - point.Y) <= 1;

    internal static bool At(NativePoint point) => Native.GetCursorPos(out var at) && Near(point, at) && !Native.MouseButtonDown();

    internal bool Holds(NativePoint point, bool ownedPopup = false) => Holds(point, out _, ownedPopup);

    // 容差只用于首次投递。返回同一次核过归属的实际点，后续命中、输入和归还都必须仍在这个点。
    internal bool Holds(NativePoint point, out NativePoint actual, bool ownedPopup = false)
    {
        actual = default;
        if (Interruption is not null || !Owns(point, ownedPopup)) return false;
        if ((_pinned ?? _focusLanding) is { } landing)
        {
            if (!Near(point, landing) || !CheckPosition(landing)) return false;
            actual = landing;
        }
        else
        {
            if (!Native.GetCursorPos(out actual)) return Interrupt("unreadable");
            if (Native.MouseButtonDown()) return Interrupt("button");
            if (!Near(point, actual)) return false;
        }
        if (!Owns(actual, ownedPopup)) return Interrupt("landing-window");
        if (!CheckPosition(actual)) return false;
        if (checkHost is null && _focusLanding is null && _last is { } sent && sent.X == point.X && sent.Y == point.Y)
            _pinned = actual;
        return true;
    }

    internal bool TryMove(NativePoint target, bool ownedPopup = false) =>
        (checkHost is null || _pinned is not null && CheckPosition()) && Owns(target, ownedPopup) && Move(target, ownedPopup: ownedPopup);

    // 只有这一程已确认的悬停点可以接收滚轮，拒绝未到达、旧目标或用户接管后的补发。
    internal bool TryWheel(NativePoint target, Func<bool> send) => checkHost is not null
        && _pinned is not null && _last is { } last && last.X == target.X && last.Y == target.Y
        && CheckPosition() && send() && CheckPosition();

    // 只给第一次聚焦使用。调用者还须核对实际 XAML 控件，按下前再检查一次命中和位置。
    internal bool TryApproachFocus(NativePoint target) => _last is null
        && OwnsWindow(target) && Move(target);

    // 首次落到文字内就记住实际点，避免下一次读取把用户的位移当作系统舍入。
    internal bool CanFocus(NativePoint target)
    {
        if (Interruption is not null || _last is not { } last || last.X != target.X || last.Y != target.Y
            || !OwnsWindow(target)) return false;
        if (_focusLanding is { } landing) return CheckFocusPosition(target, landing);
        if (!Native.GetCursorPos(out var at) || !Near(target, at) || Native.MouseButtonDown()) return false;
        if (!CheckFocusPosition(target, at)) return false;
        _focusLanding = at;
        return true;
    }

    private bool Move(NativePoint target, NativePoint? expected = null, bool ownedPopup = false)
    {
        if (!CheckPosition()) return false;
        if (_last is { } previous && ((_pinned ?? _focusLanding) is null || !Holds(previous, _lastOwnedPopup))) return false;
        if (!Native.GetCursorPos(out var at)) return Interrupt("unreadable");
        if ((_pinned ?? _focusLanding) is { } landing)
        {
            // 保存起点和最后发送前都不能把已确认的落点重新放宽到一像素。
            if (at.X != landing.X || at.Y != landing.Y) return Interrupt("moved");
            if (!CheckPosition(landing)) return false;
        }
        else
        {
            // 停放前知道原点，未投递过绝对坐标，不能套用系统舍入容差。
            if (expected is { } start && (start.X != at.X || start.Y != at.Y)) return Interrupt("moved");
            if (!CheckPosition(at)) return false;
        }
        if (!Native.MovePointerTo(target.X, target.Y)) return false;
        _pinned = null;
        _focusLanding = null;
        _original ??= at;
        _last = target;
        _lastOwnedPopup = ownedPopup;
        return true;
    }

    internal bool Park(NativePoint current, NativePoint target) =>
        _last is null && CheckPosition(current) && Owns(current) && Owns(target) && Move(target, current);

    internal bool ConfirmParking() => _last is { } target && Holds(target);

    // 系统只接收按下时，仅补一次释放。即使释放成功，本次点击仍按失败处理。
    internal static bool CompleteClick(uint accepted, Func<bool> release)
    {
        if (accepted == 1 && !release())
            throw new InvalidOperationException("探针点击只送达按下，未能释放鼠标左键");
        return accepted == 2;
    }

    public void Dispose()
    {
        if (_last is not { } last || _original is not { } original) return;
        try
        {
            // 未确认投递的行程不在清理时补认领。只有明确允许的那一次移动可落在自有弹层。
            if (_pinned is null && (checkHost is not null || _focusLanding is null)) return;
            if (!CheckPosition() || !Holds(last, ownedPopup: checkHost is null && _lastOwnedPopup)) return;
            // SetCursorPos 使用屏幕像素，不能套用绝对输入首次投递时的舍入容差。
            var accepted = Native.SetCursorPos(original.X, original.Y) || Interrupt("restore-refused");
            if (!accepted || !CheckPosition(original))
                throw new InvalidOperationException("探针指针未能归还到起点");
            Restored = true;
        }
        finally
        {
            _last = null;
            _original = null;
        }
    }
}
