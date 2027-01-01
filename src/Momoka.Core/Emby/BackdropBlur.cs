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
            BlurHorizontal(pixels, temp, width, height, radius);
            BlurVertical(temp, pixels, width, height, radius);
        }
    }

    /// <summary>横向一趟：每行每通道一个滑窗，右进一个、左出一个，窗口里是 2r+1 个像素。</summary>
    private static void BlurHorizontal(ReadOnlySpan<byte> source, Span<byte> target, int width, int height, int radius)
    {
        var stride = width * 4;
        var window = radius * 2 + 1;

        for (var y = 0; y < height; y++)
        {
            var row = y * stride;

            for (var channel = 0; channel < 4; channel++)
            {
                var sum = 0;
                for (var x = -radius; x <= radius; x++)
                    sum += source[row + Math.Clamp(x, 0, width - 1) * 4 + channel];

                for (var x = 0; x < width; x++)
                {
                    target[row + x * 4 + channel] = (byte)((sum + window / 2) / window);
                    sum += source[row + Math.Min(width - 1, x + radius + 1) * 4 + channel]
                        - source[row + Math.Max(0, x - radius) * 4 + channel];
                }
            }
        }
    }

    /// <summary>竖向一趟：每个列通道一个滑窗，下一个、上一个，同横向那趟只是把步长换成一整行。</summary>
    private static void BlurVertical(ReadOnlySpan<byte> source, Span<byte> target, int width, int height, int radius)
    {
        var stride = width * 4;
        var window = radius * 2 + 1;

        for (var i = 0; i < stride; i++)
        {
            var sum = 0;
            for (var y = -radius; y <= radius; y++)
                sum += source[Math.Clamp(y, 0, height - 1) * stride + i];

            for (var y = 0; y < height; y++)
            {
                target[y * stride + i] = (byte)((sum + window / 2) / window);
                sum += source[Math.Min(height - 1, y + radius + 1) * stride + i]
                    - source[Math.Max(0, y - radius) * stride + i];
            }
        }
    }
}
