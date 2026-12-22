namespace Momoka.Shell.Views;

/// <summary>
/// 滚轮或滚动条让内容从静止指针下方经过后，指针停在原处不算「重新静止」：只有物理坐标变化才算
/// 指针重新移动并重新放行静止计时，避免滚动突然停在封面上时触发悬停放大或预览。
/// 同时记下最近一次滚动回调的时刻：滚动刚落定的窗口里，补发的指针事件与定时兜底收起的遮罩都要直接落定，
/// 不能因为指针轻微抖动或事件早于回调而退回 180ms 淡出。
/// </summary>
internal sealed class HoverScrollGate
{
    /// <summary>所有封面卡片共用的窗口级闸门；UI 线程专用。</summary>
    internal static HoverScrollGate Shared { get; } = new();

    private bool _blocked;
    private (int X, int Y) _scrolledAt;
    private long _scrolledAtTick = long.MinValue;

    internal bool IsBlocked => _blocked;

    /// <summary>内容在指针下方滚动：以当前物理坐标重新上锁，直到指针真的换了一个位置。</summary>
    internal void Scrolled(int cursorX, int cursorY) => Scrolled(cursorX, cursorY, Environment.TickCount64);

    /// <summary>可注入单调时钟的滚动上锁入口，供会话测试用可控时钟验证 180ms 落定窗口。</summary>
    internal void Scrolled(int cursorX, int cursorY, long now)
    {
        _scrolledAt = (cursorX, cursorY);
        _blocked = true;
        _scrolledAtTick = now;
    }

    /// <summary>指针是否已从最近一次滚动时的位置移开；移开后解除闸门。</summary>
    internal bool Allows(int cursorX, int cursorY)
    {
        if (!_blocked) return true;
        if (_scrolledAt == (cursorX, cursorY)) return false;
        _blocked = false;
        return true;
    }

    /// <summary>最近一次滚动是否还在滚动落定窗口内；超出窗口或已复位即视为普通静止。</summary>
    internal bool ScrolledWithin(long now, long windowMs) =>
        _scrolledAtTick != long.MinValue && (ulong)(now - _scrolledAtTick) <= (ulong)windowMs;

    internal void Reset()
    {
        _blocked = false;
        _scrolledAtTick = long.MinValue;
    }
}
