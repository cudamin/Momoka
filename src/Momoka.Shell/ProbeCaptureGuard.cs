namespace Momoka.Shell;

internal sealed record ProbePopup(object Identity, string Description);

internal static class ProbeCaptureGuard
{
    // 确认框会把显示回调的任何异常安全地转成取消。探针额外保留原始原因和阶段，
    // 只有表面、实屏和关闭全部成功后收到取消，才是本次匿名确认检查的预期结果。
    internal sealed class LibraryConfirmation(string theme)
    {
        private Exception? _failure;
        private bool _completed;
        internal string Stage { get; set; } = "显示";

        internal async Task ObserveAsync(Func<Task> inspect, Func<Task> close)
        {
            try { await inspect(); }
            catch (Exception error)
            {
                _failure = new InvalidOperationException($"库确认 {theme}/{Stage} 失败", error);
                throw;
            }
            finally
            {
                try { await close(); }
                catch (Exception error)
                {
                    var closing = new InvalidOperationException($"库确认 {theme}/关闭失败", error);
                    _failure = _failure is null ? closing : new AggregateException(_failure, closing);
                    throw;
                }
            }
            _completed = true;
        }

        internal void RequireCancelledAfterCapture(bool accepted)
        {
            if (_failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_failure);
            if (!_completed) throw new InvalidOperationException($"库确认表面检查没有完成（{theme}），不能把安全取消当作检查通过");
            if (accepted) throw new InvalidOperationException($"库确认 {theme} 匿名检查意外返回确认");
        }
    }

    internal static bool PointerInsideWindow(bool hasBounds, (int Left, int Top, int Right, int Bottom) bounds,
        bool hasPointer, (int X, int Y) point)
    {
        if (!hasBounds || bounds.Left >= bounds.Right || bounds.Top >= bounds.Bottom)
            throw new InvalidOperationException("无法读取有效的探针窗口边界");
        if (!hasPointer) throw new InvalidOperationException("无法读取系统指针位置");
        return point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom;
    }

    // 仅允许已知的轻关闭层覆盖原文字。普通页面 Canvas、另一个弹层或只碰巧同名的控件都不能替代。
    internal static bool OwnsWallOverlay(object popup, IReadOnlyList<object> open, object? logicalParent,
        object? visualParent, object? previewParent, bool inPage, bool inPreview,
        object layer, object preview, IReadOnlyList<object> children)
    {
        if (open.Count != 1 || !ReferenceEquals(open[0], popup) || inPage || inPreview) return false;
        if (ReferenceEquals(layer, previewParent))
            return children.Count == 1 && ReferenceEquals(children[0], preview);
        return children.Count == 0 && (ReferenceEquals(logicalParent, popup) || ReferenceEquals(visualParent, popup)
            || visualParent is not null && ReferenceEquals(visualParent, previewParent));
    }

    internal static bool WallExitHits(IReadOnlyList<object> baseline, IReadOnlyList<object> hits, object text, object? overlay)
    {
        var skip = overlay is null ? 0 : 1;
        if (baseline.Count == 0 || !ReferenceEquals(baseline[0], text) || hits.Count != baseline.Count + skip
            || overlay is not null && !ReferenceEquals(hits[0], overlay)) return false;
        for (var i = 0; i < baseline.Count; i++)
            if (!ReferenceEquals(baseline[i], hits[i + skip])) return false;
        return true;
    }

    internal static void RequireOnlyPopups(IReadOnlyList<ProbePopup> open, IReadOnlySet<object> allowed)
    {
        var unexpected = open.Where(popup => !allowed.Contains(popup.Identity)).ToArray();
        if (unexpected.Length == 0) return;

        throw new InvalidOperationException("拍屏前存在未声明的弹层："
            + string.Join("、", unexpected.Select(popup => popup.Description))
            + "；当前打开的弹层：" + string.Join("、", open.Select(popup => popup.Description)));
    }

    internal static void RequireMenuBounds(double x, double y, double width, double height, double clientWidth, double clientHeight)
    {
        if (x >= 0 && y >= 0 && width > 0 && height > 0 && x + width <= clientWidth && y + height <= clientHeight) return;
        throw new InvalidOperationException($"菜单超出截图范围，菜单 {x},{y} {width}×{height}，客户区 {clientWidth}×{clientHeight}");
    }

    // 从最终客户区坐标独立判定位置，不用被测的边距算法反推期望值。允许一次 DIP 圆整。
    internal static void RequireDialogWidth(double viewport, double left, double width,
        double footerLeft, double footerRight, double overlayWidth)
    {
        var expectedLeft = (viewport - width) / 2;
        if (width > 0 && left >= -1 && left + width <= viewport + 1 && Math.Abs(left - expectedLeft) <= 1
            && footerLeft >= left - 1 && footerRight > footerLeft && footerRight <= left + width + 1
            && overlayWidth >= viewport - 1) return;
        throw new InvalidOperationException($"窗口宽 {viewport}，弹窗 {left} 至 {left + width}，应从 {expectedLeft} 开始，"
            + $"底栏 {footerLeft} 至 {footerRight}，遮罩宽 {overlayWidth}");
    }

    internal static void RequireDialogHeight(double viewport, double caption, double gap, double top, double height,
        double footerTop, double footerBottom, double overlayHeight)
    {
        var expectedTop = Math.Max(caption + gap, (viewport - height) / 2);
        if (caption > 0 && gap > 0 && Math.Abs(top - expectedTop) <= 1 && top + height <= viewport - gap + 1
            && footerTop > top && footerBottom > footerTop && footerBottom <= top + height + 1
            && overlayHeight >= viewport - 1) return;
        throw new InvalidOperationException($"窗口高 {viewport}，标题栏 {caption}，间距 {gap}，弹窗 {top} 至 {top + height}，"
            + $"应从 {expectedTop} 开始，底栏 {footerTop} 至 {footerBottom}，遮罩高 {overlayHeight}");
    }

    internal readonly record struct ShimmerRegion(double Left, double Top, double Width, double Height);
    internal sealed record ShimmerLine(int Y, int[] Columns, int[] Sums);

    // 同相扫动时两格读数可以完全相同。用各自的弹窗内边界定位，在同一份实屏像素上取值。
    internal static ShimmerLine[] ReadShimmerLines(byte[] bytes, int width, int height, double scale,
        double popupX, double popupY, IReadOnlyList<ShimmerRegion> regions)
    {
        if (regions.Count == 0 || !double.IsFinite(scale) || scale <= 0)
            throw new InvalidOperationException("流光采样缺少候选或缩放比例无效");
        var lines = new ShimmerLine[regions.Count];
        for (var index = 0; index < regions.Count; index++)
        {
            var card = regions[index];
            var left = popupX + card.Left;
            var top = popupY + card.Top;
            if (!(left >= 0 && top >= 0 && card.Width * scale >= 10 && card.Height * scale >= 4
                && (left + card.Width) * scale <= width && (top + card.Height) * scale <= height))
                throw new InvalidOperationException($"候选 {index} 的流光区域无效或超出实屏");
            for (var prior = 0; prior < index; prior++)
            {
                var other = regions[prior];
                if (card.Left < other.Left + other.Width && other.Left < card.Left + card.Width
                    && card.Top < other.Top + other.Height && other.Top < card.Top + card.Height)
                    throw new InvalidOperationException($"候选 {index} 与 {prior} 的流光取样区域重叠");
            }

            var y = (int)((top + card.Height / 4) * scale);
            var columns = new int[9];
            var sums = new int[columns.Length];
            for (var i = 0; i < columns.Length; i++)
            {
                var x = (int)((left + card.Width * (i + 1) / 10) * scale);
                if (i > 0 && x <= columns[i - 1])
                    throw new InvalidOperationException($"候选 {index} 的流光取样坐标重复");
                columns[i] = x;
                var color = CompositionProbePixels.ColorRef(bytes, width, height, x, y);
                sums[i] = (int)((color & 255) + (color >> 8 & 255) + (color >> 16 & 255));
            }
            lines[index] = new ShimmerLine(y, columns, sums);
        }
        return lines;
    }

    // 玻璃材质的相邻像素会有少量噪声。差值 3～4 的过渡帧两态都不采信。
    internal static bool TitleFillMatches(uint title, uint resting, bool focused)
    {
        var delta = 0;
        for (var shift = 0; shift <= 16; shift += 8)
            delta = Math.Max(delta, Math.Abs((int)(title >> shift & 255) - (int)(resting >> shift & 255)));
        return focused ? delta >= 5 : delta <= 2;
    }

    internal static void RequireIslandSize(int clientWidth, int clientHeight, int islandWidth, int islandHeight)
    {
        if (clientWidth != islandWidth || clientHeight != islandHeight)
            throw new InvalidOperationException($"拍屏前 XAML 岛尺寸没有跟上客户区：客户区={clientWidth}x{clientHeight}，岛={islandWidth}x{islandHeight}");
    }

    // A captioned WinUI settings window can reserve one physical row above its XAML content.
    // Check both layout and real pixels. A plain page with no visible controls is invalid here.
    internal static void RequireSettingsFrame(byte[] bytes, int width, int height, int rootWidth, int rootHeight)
    {
        if (width != rootWidth || height - rootHeight is < 0 or > 1 || rootHeight <= 0)
            throw new InvalidOperationException($"设置窗口与内容尺寸不符：客户区={width}x{height}，内容={rootWidth}x{rootHeight}");
        var first = CompositionProbePixels.ColorRef(bytes, width, height, width / 4, height / 4);
        for (var y = height / 4; y < height * 3 / 4; y += 4)
            for (var x = width / 4; x < width * 3 / 4; x += 4)
                if (CompositionProbePixels.ColorRef(bytes, width, height, x, y) != first) return;
        throw new InvalidOperationException("设置窗口中央区域没有可见内容");
    }

    // The scaling experiment deliberately exposes the base outside a reduced or offset visual.
    // Still require a visible picture inside it, and full coverage for the initial and restored frames.
    internal static void RequireScalingSample(byte[] bytes, int width, int height, uint baseColor, bool fullFrame)
    {
        if (fullFrame) RequireFreshEdges(bytes, width, height, baseColor);
        var painted = 0;
        for (var y = 1; y < 8; y++)
            for (var x = 1; x < 8; x++)
                if (CompositionProbePixels.ColorRef(bytes, width, height, width * x / 8, height * y / 8) != baseColor) painted++;
        if (painted == 0 || fullFrame && painted < 40)
            throw new InvalidOperationException($"缩放实验视频覆盖范围不符，非底色采样点 {painted}/49");
    }

    internal static void RequireFreshEdges(byte[] bytes, int width, int height, uint baseColor)
    {
        if (CompositionProbePixels.ExposedBaseEdgeErrors(bytes, width, height, baseColor) > 0)
        {
            var midX = width / 2;
            var midY = height / 2;
            var innerX = Math.Max(0, width - 24);
            var innerY = Math.Max(0, height - 24);
            throw new InvalidOperationException(
                "实屏取样客户区右边或下边露出窗口背景色：XAML 岛可能没有提交当前尺寸的画面"
                + $"（底色 #{baseColor:X6}，右缘 #{CompositionProbePixels.ColorRef(bytes, width, height, width - 1, midY):X6}"
                + $"，右内 #{CompositionProbePixels.ColorRef(bytes, width, height, innerX, midY):X6}"
                + $"，底缘 #{CompositionProbePixels.ColorRef(bytes, width, height, midX, height - 1):X6}"
                + $"，底内 #{CompositionProbePixels.ColorRef(bytes, width, height, midX, innerY):X6}）");
        }
    }

    // 悬停时间轴时底排按钮与倍速尺会被 uosc 收起；从悬停帧里扣掉非悬停帧测得的片尾按钮净增量，
    // 剩下的才是预览新增亮字。无悬停变化、预览缺失或按钮随悬停消失都必须判红。
    internal static bool PreviewInkVisible(int empty, int buttonOnly, int preview) =>
        Math.Abs(preview - buttonOnly) >= 12 && preview - (buttonOnly - empty) >= 24;
}
