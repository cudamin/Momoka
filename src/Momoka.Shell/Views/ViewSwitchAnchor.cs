namespace Momoka.Shell.Views;

/// <summary>换视图后，按真实首行和连续两帧的滚动位置决定何时可以恢复键盘焦点。</summary>
internal struct ViewSwitchAnchor
{
    private int _frame;
    private int? _requested;
    private double? _offset;

    internal bool NextFrame() => ++_frame <= 24;

    internal bool ShouldBringIntoView(int index)
    {
        // 新容器尚未就绪时只在第 8、16 帧补请求，避免每帧重新滚动。
        if (index == _requested && (_offset.HasValue || _frame is not (8 or 16))) return false;
        _requested = index;
        Invalidate();
        return true;
    }

    internal void Invalidate() => _offset = null;

    internal bool Settled(int first, double y, double offset, double scrollableHeight)
    {
        // 键盘焦点框允许首行留出空隙。网格同一行与末屏无法精确对齐时接受就近位置。
        if (first != _requested && y > 1 && offset < scrollableHeight - 1)
        {
            Invalidate();
            return false;
        }

        // 旧虚拟化范围可能留到换模板后的首个空闲帧，交还焦点也可能触发滚动。
        var stable = _offset is double previous && Math.Abs(previous - offset) < 1;
        _offset = offset;
        return stable;
    }
}
