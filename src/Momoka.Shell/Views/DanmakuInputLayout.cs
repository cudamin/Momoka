namespace Momoka.Shell.Views;

/// <summary>以控件实际占用的空间分配标题和输入行，不用发送中或译文的字数猜按钮宽度。</summary>
internal readonly record struct DanmakuInputLayout(
    bool Stacked, double TitleWidth, double FileWidth, double Left, double Top, double Right,
    bool ShowFile, double ReceiptHeight, bool HideTransport, double ReceiptRight)
{
    // 编辑区失焦时要恢复完整底栏，但透明的上外边距也会截住下沿的点击。
    internal double TransportClipTop(double inputHeight, double dockTop, double topMargin) =>
        !HideTransport && Top + inputHeight > dockTop ? topMargin : 0;

    internal static DanmakuInputLayout Fit(
        double middle, double backRight, double inset, double titleTop, double commandsBottom,
        double fileBottom, double railInset, double availableHeight, double inputHeight,
        double receiptHeight, double scale, double editingHeight = 0, double lineHeight = 0,
        double skipHeight = 0, double skipInset = 0)
    {
        const double gap = 4;
        var editor = Math.Clamp(middle * 0.48, 280 * scale, 340 * scale);
        var stacked = middle < editor + 2 * gap + 144 * scale;
        var title = Math.Max(0, middle - (stacked ? gap : editor + 3 * gap));
        var file = Math.Max(0, backRight + title - inset);
        var left = stacked ? inset : title + 2 * gap;
        var right = stacked ? Math.Max(inset, railInset + gap) : gap;
        var top = stacked ? Math.Max(commandsBottom, fileBottom) + gap : titleTop;
        var needed = inputHeight + (receiptHeight > 0 ? gap + receiptHeight : 0);
        // 先用完整底栏判断，避免收起控件行后空间变大、下一帧又把同一行展开。
        var first = stacked ? commandsBottom + gap : titleTop;
        var oneLine = receiptHeight > 0 ? gap + Math.Min(receiptHeight, lineHeight) : 0;
        var minimum = first + inputHeight + Math.Max(oneLine, stacked ? skipHeight : 0);
        var hideTransport = editingHeight > 0 && editingHeight > availableHeight && minimum > availableHeight;
        if (hideTransport) availableHeight = editingHeight;
        var showFile = !stacked || top + Math.Max(needed, inputHeight + skipHeight) <= availableHeight;
        if (!showFile) top = first;
        var besideSkip = stacked && skipHeight > 0 && top + needed + skipHeight > availableHeight;
        if (besideSkip && top + inputHeight + skipHeight > availableHeight)
            right = Math.Max(right, skipInset + gap);
        var receiptRight = besideSkip ? Math.Max(0, skipInset + gap - right) : 0;
        return new(stacked, title, file, left, top, right, showFile,
            Math.Max(0, availableHeight - top - inputHeight - gap), hideTransport, receiptRight);
    }
}
