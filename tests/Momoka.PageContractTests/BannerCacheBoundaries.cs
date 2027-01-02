#if CARD_IMAGE_RESIZE_FIXTURE
using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Momoka.Shell.Media
{
    internal static class HeroPictureLoader
    {
        public sealed record HeroPixels(byte[] Pixels, int Width, int Height);
    }
    // 本工程没有 WinUI 解码器。这里记录 BannerSlide 要了什么，并交出与生产 BMP 同尺寸的假位图；
    // 真正的 WIC 解码、扩边和 BMP 编码由实机 UI 计时验证，不由这个边界冒充。
    internal static class BannerPictureLoader
    {
        public static int Decodes { get; private set; }
        public static List<(string Bytes, int MaxWidth)> Requests { get; } = [];
        public static List<bool> Extensions { get; } = [];
        public static TaskCompletionSource<bool>? HoldRender { get; set; }
        public static bool RenderFails { get; set; }
        public static Func<string, Exception?>? DecodeError { get; set; }
        public static int Renders { get; private set; }
        public static Func<bool, Task>? HoldDecodeByExtension { get; set; }
        public static bool IdentifyExtension { get; set; }
        public static bool UseFullSizePixels { get; set; }
        public static TaskCompletionSource? Rendering { get; set; }
        public static bool IgnoreRenderCancellation { get; set; }

        public static async Task<HeroPictureLoader.HeroPixels?> DecodePixelsAsync(byte[] bytes, int maxWidth, bool extendLeft, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Decodes++;
            Requests.Add((Encoding.UTF8.GetString(bytes), maxWidth));
            Extensions.Add(extendLeft);
            if (DecodeError?.Invoke(Encoding.UTF8.GetString(bytes)) is { } error) throw error;
            if (HoldDecodeByExtension is { } hold) await hold(extendLeft);
            token.ThrowIfCancellationRequested();
            if (UseFullSizePixels)
            {
                var width = extendLeft ? maxWidth + Momoka.Emby.CarouselBackdrop.ExtensionWidth(maxWidth) : maxWidth;
                var height = maxWidth * 9 / 16;
                var color = new byte[width * height * 4];
                for (var i = 0; i < color.Length; i += 4)
                {
                    color[i] = 32;
                    color[i + 1] = 64;
                    color[i + 2] = bytes[0];
                    color[i + 3] = 255;
                }
                return new(color, width, height);
            }
            var pixels = IdentifyExtension ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes) + (extendLeft ? "|extended" : "|original")) : bytes;
            return new(pixels, maxWidth, Math.Max(1, maxWidth * 9 / 16));
        }

        public static async Task<BitmapImage?> RenderAsync(HeroPictureLoader.HeroPixels pixels, CancellationToken token)
        {
            Renders++;
            Rendering?.TrySetResult();
            if (HoldRender is { } hold) await hold.Task;
            if (!IgnoreRenderCancellation) token.ThrowIfCancellationRequested();
            if (RenderFails) throw new InvalidDataException("anonymous rendering failure");
            return new BitmapImage
            {
                DecodePixelWidth = pixels.Width,
                PixelWidth = pixels.Width,
                PixelHeight = pixels.Height,
                FixtureImage = UseFullSizePixels ? pixels.Pixels[2].ToString()
                    : Encoding.UTF8.GetString(pixels.Pixels)
            };
        }

        public static Task<BitmapImage?> DecodeAsync(byte[] bytes, int maxWidth, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Decodes++;

            var image = Encoding.UTF8.GetString(bytes);
            Requests.Add((image, maxWidth));

            var width = Math.Max(1, maxWidth);
            return Task.FromResult<BitmapImage?>(new BitmapImage
            {
                DecodePixelWidth = width,
                PixelWidth = width,
                PixelHeight = Math.Max(1, width * 9 / 16),
                FixtureImage = image
            });
        }

        public static void Reset()
        {
            Decodes = 0;
            Renders = 0;
            HoldRender = null;
            RenderFails = false;
            DecodeError = null;
            HoldDecodeByExtension = null;
            IdentifyExtension = false;
            UseFullSizePixels = false;
            Rendering = null;
            IgnoreRenderCancellation = false;
            Extensions.Clear();
            Requests.Clear();
        }
    }
}
#endif
