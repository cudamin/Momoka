namespace Momoka.Shell;

internal sealed record ProbePopup(object Identity, string Description);

internal static class ProbeCaptureGuard
{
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
}
