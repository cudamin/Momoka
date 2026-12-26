using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Emby;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Momoka.Shell.Media;

/// <summary>
/// 详情页头图的解码：先解到像素，按需要过 <see cref="BackdropBlur"/>（集页的常驻模糊，加上「窗口拉宽
/// 裁切越多模糊越重」那道裁切驱动的模糊），再重编码成交给 <c>BitmapImage</c>。管线和 <see
/// cref="BannerPictureLoader"/> 是同一条 —— 解码、取像素、离开 UI 线程处理、BMP 无损交接。
/// <para>
/// 解出的像素留在 <see cref="HeroPixels"/> 里给视图模型：裁切模糊的半径跟着窗口的形状走（<see
/// cref="BackdropBlur.CropRadius"/>），档位一换就要用同一批像素重糊一遍 —— 没有这一手，每次档位切换都是
/// 一趟网络加一趟解码。
/// </para>
/// </summary>
internal static class HeroPictureLoader
{
    /// <summary>解好的原图像素：模糊的原料。Blur 时复制一份，原料本身不动，同一个半径重糊也站得住。</summary>
    public sealed record HeroPixels(byte[] Pixels, int Width, int Height);

    /// <summary>解到像素为止，不模糊。约 1280 宽（<paramref name="maxWidth"/> 封顶）、尊重照片方向。</summary>
    public static Task<HeroPixels?> DecodePixelsAsync(byte[] bytes, int maxWidth, CancellationToken token) =>
        DecodePixelsAsync(bytes, maxWidth, token, NavigationTiming.Capture());

    internal static async Task<HeroPixels?> DecodePixelsAsync(byte[] bytes, int maxWidth, CancellationToken token,
        NavigationTimingRun? timing)
    {
        if (bytes.Length == 0) return null;
        token.ThrowIfCancellationRequested();
        timing?.Mark("hero-stream-begin");

        using var source = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(source))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        source.Seek(0);
        timing?.Mark("hero-stream-end", bytes.Length);
        timing?.Mark("hero-decode-begin");
        var decoder = await BitmapDecoder.CreateAsync(source);
        token.ThrowIfCancellationRequested();

        // 在解码时限制尺寸；尊重照片方向，避免服务器忽略宽度参数时持有原始大图。
        var ratio = Math.Min(1d, Math.Max(1, maxWidth) / (double)decoder.OrientedPixelWidth);
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * ratio)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * ratio)),
            InterpolationMode = BitmapInterpolationMode.Fant
        };

        using var decoded = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        token.ThrowIfCancellationRequested();

        var width = decoded.PixelWidth;
        var height = decoded.PixelHeight;
        timing?.Mark("hero-decode-end", checked(width * height));
        timing?.Mark("hero-pixels-begin");
        // 让 WinRT 直接写进最终的 BGRA 数组，仍从解码后的实际尺寸取长度（含 EXIF 旋转）。
        var pixels = new byte[checked(width * height * 4)];
        decoded.CopyToBuffer(pixels.AsBuffer());
        token.ThrowIfCancellationRequested();
        timing?.Mark("hero-pixels-end", pixels.Length);

        return new HeroPixels(pixels, width, height);
    }

    /// <summary>
    /// 按半径模糊（在像素副本上，原料不动）并重编码成 <see cref="BitmapImage"/>。模糊离开 UI 线程：
    /// 1280 宽的剧照三趟盒式模糊是二十来兆次整数运算，拖窗口和换季不等它。
    /// </summary>
    public static Task<BitmapImage?> RenderAsync(HeroPixels source, int blurRadius, CancellationToken token) =>
        RenderAsync(source, blurRadius, token, NavigationTiming.Capture());

    public static async Task<BitmapImage?> RenderAsync(HeroPixels source, int blurRadius, CancellationToken token,
        NavigationTimingRun? timing, bool gaussian = false)
    {
        token.ThrowIfCancellationRequested();

        timing?.Mark("hero-copy-begin");
        // 编码器只读取像素。清晰图直接借用原料，只有写像素的滤镜才需要独占副本。
        var pixels = blurRadius > 0 ? source.Pixels.ToArray() : source.Pixels;
        timing?.Mark("hero-copy-end", blurRadius > 0 ? pixels.Length : 0);
        if (blurRadius > 0) await Task.Run(Filter, token);
        else Filter(); // 两个滤镜在零半径下只做尺寸和长度校验。
        token.ThrowIfCancellationRequested();

        void Filter()
        {
            timing?.Mark("hero-blur-begin", blurRadius);
            if (gaussian) GaussianBackdrop.Apply(pixels, source.Width, source.Height, blurRadius, token);
            else BackdropBlur.BoxBlur(pixels, source.Width, source.Height, blurRadius);
            // 这里只处理全图效果；正文上沿的渐变由页面绘制，不改图片像素。
            timing?.Mark("hero-blur-end", blurRadius);
        }

        // BMP 是内存中的无损交接，不写缓存、不做有损二次压缩。保持 BitmapImage，现有画刷和尺寸自检可复用。
        timing?.Mark("hero-encode-begin");
        using var rendered = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, rendered);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            (uint)source.Width, (uint)source.Height, 96, 96, pixels);
        await encoder.FlushAsync();
        token.ThrowIfCancellationRequested();
        timing?.Mark("hero-encode-end", checked((int)rendered.Size));

        rendered.Seek(0);
        timing?.Mark("hero-xaml-begin");
        var picture = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Physical,
            DecodePixelWidth = source.Width
        };
        await picture.SetSourceAsync(rendered);
        token.ThrowIfCancellationRequested();
        timing?.Mark("hero-xaml-end", checked(source.Width * source.Height));
        return picture;
    }
}
