namespace Momoka.Shell;

/// <summary>Reads a single captured top-down BGRA frame without another screen synchronisation.</summary>
internal static class CompositionProbePixels
{
    /// <summary>Six-bar resize fixture: include both near edges and the bottom, outside the moving top strip.</summary>
    internal static int ResizeErrors(byte[] bytes, int width, int height)
    {
        _ = ColorRef(bytes, width, height, 0, 0);
        var errors = 0;
        var nearX = Math.Min(3d / Math.Max(1, width - 1), 0.02);
        var bottom = 1 - Math.Min(3d / Math.Max(1, height - 1), 0.03);
        double[] columns = [nearX, 1d / 12, 0.25, 5d / 12, 7d / 12, 0.75, 11d / 12, 1 - nearX];
        uint[] expected = [0x0000FF, 0x0000FF, 0x00FF00, 0x00FFFF, 0xFF0000, 0xFF00FF, 0xFFFF00, 0xFFFF00];
        foreach (var row in new[] { 0.22, 0.5, 0.78, bottom })
            for (var index = 0; index < columns.Length; index++)
            {
                var actual = ColorRef(bytes, width, height,
                    (int)Math.Round((width - 1) * columns[index]), (int)Math.Round((height - 1) * row));
                for (var shift = 0; shift <= 16; shift += 8)
                    if (Math.Abs((int)((actual >> shift) & 255) - (int)((expected[index] >> shift) & 255)) > 90)
                    {
                        errors++;
                        break;
                    }
            }
        return errors;
    }

    internal static int ExposedBaseEdgeErrors(byte[] bytes, int width, int height, uint baseColor)
    {
        _ = ColorRef(bytes, width, height, 0, 0);
        var errors = 0;
        var edge = Math.Min(4, Math.Min(width, height));
        // 详情页这类整页背景就是用窗口色画的（EgWindowBrush = Colors.Window），边缘本来就是本色；
        // 只看边缘会把「页面本身是深色」误报成「岛没提交当前尺寸」。再量一条内侧带：页面上有内容时
        // 内侧带是内容色，边缘纯色才说明露底；内外同色则分不出露底和纯色页面，交给 RequireIslandSize 兜底。
        var inset = Math.Min(24, Math.Min(width, height) - edge - 4);
        var rightMatches = 0;
        var rightSamples = 0;
        var rightInnerMatches = 0;
        var rightInnerSamples = 0;
        for (var y = 32; y < height - 8; y++)
            for (var x = width - edge; x < width; x++)
            {
                rightSamples++;
                if (ColorRef(bytes, width, height, x, y) == baseColor) rightMatches++;
            }
        if (inset > 0)
            for (var y = 32; y < height - 8; y++)
                for (var x = width - edge - inset; x < width - edge - inset + 4; x++)
                {
                    rightInnerSamples++;
                    if (ColorRef(bytes, width, height, x, y) == baseColor) rightInnerMatches++;
                }
        if (rightSamples > 0 && rightMatches >= rightSamples * 0.99
            && !(rightInnerSamples > 0 && rightInnerMatches >= rightInnerSamples * 0.99)) errors++;

        var bottomMatches = 0;
        var bottomSamples = 0;
        var bottomInnerMatches = 0;
        var bottomInnerSamples = 0;
        for (var y = height - edge; y < height; y++)
            for (var x = 24; x < width - 24; x++)
            {
                bottomSamples++;
                if (ColorRef(bytes, width, height, x, y) == baseColor) bottomMatches++;
            }
        if (inset > 0)
            for (var y = height - edge - inset; y < height - edge - inset + 4; y++)
                for (var x = 24; x < width - 24; x++)
                {
                    bottomInnerSamples++;
                    if (ColorRef(bytes, width, height, x, y) == baseColor) bottomInnerMatches++;
                }
        if (bottomSamples > 0 && bottomMatches >= bottomSamples * 0.99
            && !(bottomInnerSamples > 0 && bottomInnerMatches >= bottomInnerSamples * 0.99)) errors++;
        return errors;
    }

    internal static uint ColorRef(byte[] bytes, int width, int height, int column, int row)
    {
        if (width <= 0 || height <= 0 || bytes.Length != checked(width * height * 4))
            throw new ArgumentException("像素探针帧尺寸或完整数据无效");
        if ((uint)column >= (uint)width || (uint)row >= (uint)height)
            throw new ArgumentOutOfRangeException(nameof(column), "像素探针采样点在帧外");
        var index = checked((row * width + column) * 4);
        // GDI COLORREF has red in its low byte; the captured DIB stores blue first.
        return (uint)(bytes[index + 2] | bytes[index + 1] << 8 | bytes[index] << 16);
    }

    internal static string Rgb(byte[] bytes, int width, int height, int column, int row)
    {
        var color = ColorRef(bytes, width, height, column, row);
        return $"#{(color & 0xFF):X2}{((color >> 8) & 0xFF):X2}{((color >> 16) & 0xFF):X2}";
    }
}
