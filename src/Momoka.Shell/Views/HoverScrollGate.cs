namespace Momoka.Shell.Views;

/// <summary>
/// 滚轮或滚动条让内容从静止指针下方经过后，指针停在原处不算「重新静止」：只有物理坐标变化才算
/// 指针重新移动并重新放行静止计时，避免滚动突然停在封面上时触发悬停放大或预览。
/// </summary>
internal sealed class HoverScrollGate
{
    /// <summary>所有封面卡片共用的窗口级闸门；UI 线程专用。</summary>
    internal static HoverScrollGate Shared { get; } = new();

    private bool _blocked;
    private (int X, int Y) _scrolledAt;

    internal bool IsBlocked => _blocked;

    /// <summary>内容在指针下方滚动：以当前物理坐标重新上锁，直到指针真的换了一个位置。</summary>
    internal void Scrolled(int cursorX, int cursorY)
    {
        _scrolledAt = (cursorX, cursorY);
        _blocked = true;
    }

    /// <summary>指针是否已从最近一次滚动时的位置移开；移开后解除闸门。</summary>
    internal bool Allows(int cursorX, int cursorY)
    {
        if (!_blocked) return true;
        if (_scrolledAt == (cursorX, cursorY)) return false;
        _blocked = false;
        return true;
    }

    internal void Reset() => _blocked = false;
}
