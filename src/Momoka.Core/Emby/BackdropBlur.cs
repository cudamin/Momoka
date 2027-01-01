namespace Momoka.Emby;

/// <summary>
/// 详情页头图的模糊 —— 「增加集页面背景图的模糊程度」。
/// <para>
/// 算法是分离式盒式模糊跑三趟，近似高斯：一趟盒式模糊的轮廓是方波、亮边上看得出台阶，三趟卷积出来就
/// 是一条平滑的钟形曲线，而每一趟都是滑动窗口加减两个数，1280 宽的剧照整段做完也就二十来兆次整数加减，
/// 比真高斯（每像素一次二维卷积）便宜两个数量级。
/// </para>
/// <para>
/// 放在这里而不是视图那一层：它是「给一张图，回答一张图」的纯函数，和 <see cref="CarouselBackdrop"/> 同
/// 一类 —— 屏上那一半（解码、重编码、<c>BitmapImage</c>）归 Shell 的 HeroPictureLoader，这里只碰像素。
/// </para>
/// </summary>
public static class BackdropBlur
{
    /// <summary>
    /// 对顶行在前的 BGRA 像素做三趟分离式盒式模糊，结果写回原数组。边沿按最近的像素夹住，不外延黑色。
    /// </summary>
    /// <param name="pixels">整张图的 BGRA 像素，长度必须是 宽 × 高 × 4。</param>
    /// <param name="width">像素宽。</param>
    /// <param name="height">像素高。</param>
    /// <param name="radius">模糊半径，0 或负数原样不动。</param>
    public static void BoxBlur(Span<byte> pixels, int width, int height, int radius)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var stride = checked(width * 4);
        if (pixels.Length != checked(stride * height))
            throw new ArgumentException("像素数与尺寸不一致。", nameof(pixels));
        if (radius <= 0) return;

        var temp = new byte[pixels.Length];

        for (var pass = 0; pass < 3; pass++)
        {
            for (var row = 0; row < pixels.Length; row += stride)
                BlurLines(pixels.Slice(row, stride), temp.AsSpan(row, stride), width, 4, radius);
            BlurLines(temp, pixels, height, stride, radius);
        }
    }

    /// <summary>
    /// 每个通道用一个 2r+1 的滑窗，前端进一个、后端出一个。
    /// 横向在单行内跨一个 BGRA 像素，竖向在整张图里跨一行。
    /// </summary>
    private static void BlurLines(ReadOnlySpan<byte> source, Span<byte> target, int length, int step, int radius)
    {
        var window = radius * 2 + 1;

        for (var i = 0; i < step; i++)
        {
            var sum = 0;
            for (var position = -radius; position <= radius; position++)
                sum += source[Math.Clamp(position, 0, length - 1) * step + i];

            for (var position = 0; position < length; position++)
            {
                target[position * step + i] = (byte)((sum + window / 2) / window);
                sum += source[Math.Min(length - 1, position + radius + 1) * step + i]
                    - source[Math.Max(0, position - radius) * step + i];
            }
        }
    }
}
