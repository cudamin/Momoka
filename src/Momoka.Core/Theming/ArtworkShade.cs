namespace Momoka.Theming;

/// <summary>从剧照中提取稳健的代表色，并按目标对比度柔和收敛高亮颜色。</summary>
public static class ArtworkShade
{
    private const double ReadableLuminance = 0.095;
    private const double CompressionKnee = 0.055;
    private const double SaturationBoost = 1.18;

    /// <summary>整图代表色；分区调用时使用同一套采样和亮度规则。</summary>
    public static ThemeColor Sample(ReadOnlySpan<byte> pixels, int width, int height, ThemeColor fallback)
    {
        if (!TryAverage(pixels, width, height, 0, 0, width, height, out var color)) return fallback;
        return Compress(BoostSaturation(color));
    }

    /// <summary>对图像区域做稳健采样，并限制深色界面上的背景亮度以保证浅色正文可读。</summary>
    internal static ThemeColor SampleRegion(ReadOnlySpan<byte> pixels, int width, int height,
        int left, int top, int regionWidth, int regionHeight, ThemeColor fallback, bool dark)
    {
        if (!TryAverage(pixels, width, height, left, top, regionWidth, regionHeight, out var color)) return fallback;
        color = BoostSaturation(color);
        return dark ? Compress(color) : color;
    }

    private static bool TryAverage(ReadOnlySpan<byte> pixels, int width, int height,
        int left, int top, int regionWidth, int regionHeight, out ThemeColor color)
    {
        color = default;
        if (width <= 0 || height <= 0 || (long)width * height > pixels.Length / 4
            || left < 0 || top < 0 || regionWidth <= 0 || regionHeight <= 0
            || (long)left + regionWidth > width || (long)top + regionHeight > height) return false;

        var step = Math.Max(1, (int)Math.Sqrt((double)regionWidth * regionHeight / 4096));
        Span<double> weights = stackalloc double[16];
        Span<double> reds = stackalloc double[16];
        Span<double> greens = stackalloc double[16];
        Span<double> blues = stackalloc double[16];
        weights.Clear();
        reds.Clear();
        greens.Clear();
        blues.Clear();
        double totalWeight = 0;
        for (var y = top; y < top + regionHeight; y += step)
            for (var x = left; x < left + regionWidth; x += step)
            {
                var at = (y * width + x) * 4;
                var alpha = pixels[at + 3] / 255d;
                if (alpha <= 0) continue;
                var r = pixels[at + 2];
                var g = pixels[at + 1];
                var b = pixels[at];
                var max = Math.Max(r, Math.Max(g, b));
                if (max < 12) continue;

                var bin = max >> 4;
                weights[bin] += alpha;
                reds[bin] += r * alpha;
                greens[bin] += g * alpha;
                blues[bin] += b * alpha;
                totalWeight += alpha;
            }

        if (totalWeight <= 0) return false;

        // 按像素面积统计亮度分布，忽略最亮 4% 的离群样本，不让反光或字幕白边代表整张图。
        var cutoff = 15;
        double cumulative = 0;
        for (var bin = 0; bin < weights.Length; bin++)
        {
            cumulative += weights[bin];
            if (cumulative >= totalWeight * 0.96) { cutoff = bin; break; }
        }
        double red = 0, green = 0, blue = 0, weightSum = 0;
        for (var bin = 0; bin <= cutoff; bin++)
        {
            red += reds[bin];
            green += greens[bin];
            blue += blues[bin];
            weightSum += weights[bin];
        }
        color = ThemeColor.Rgb(Channel(red / weightSum), Channel(green / weightSum), Channel(blue / weightSum));
        return true;
    }

    private static ThemeColor BoostSaturation(ThemeColor color)
    {
        var gray = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
        return ThemeColor.Rgb(Channel(gray + (color.R - gray) * SaturationBoost),
            Channel(gray + (color.G - gray) * SaturationBoost),
            Channel(gray + (color.B - gray) * SaturationBoost));
    }

    private static ThemeColor Compress(ThemeColor color)
    {
        var luminance = color.Luminance;
        if (luminance <= CompressionKnee) return color;

        // 在线性光空间作软肩部压缩，亮度刚超过目标时不突变，纯色通道仍尽量保留。
        var delta = luminance - CompressionKnee;
        var compressed = CompressionKnee + (ReadableLuminance - CompressionKnee) * delta
            / (delta + ReadableLuminance - CompressionKnee);
        var scale = compressed / luminance;
        return ThemeColor.Rgb(Channel(ToSrgb(FromSrgb(color.R) * scale) * 255),
            Channel(ToSrgb(FromSrgb(color.G) * scale) * 255),
            Channel(ToSrgb(FromSrgb(color.B) * scale) * 255));
    }

    private static double FromSrgb(byte channel)
    {
        var value = channel / 255d;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private static double ToSrgb(double value) => value <= 0.0031308
        ? value * 12.92
        : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;

    private static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 255));
}
