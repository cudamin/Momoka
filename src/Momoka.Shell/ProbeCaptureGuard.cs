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
