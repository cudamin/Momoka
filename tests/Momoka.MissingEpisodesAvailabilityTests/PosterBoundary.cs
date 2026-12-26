using Microsoft.UI.Xaml.Media.Imaging;

namespace Momoka.Shell.Media;

internal static class PosterLoader
{
    public static int Decodes { get; set; }
    public static Task<BitmapImage?>? Pending { get; set; }
    public static Task<BitmapImage?> DecodeAsync(byte[] bytes, int width)
    {
        if (bytes is not [41, 7] || width != Momoka.Infrastructure.CardSize.MissingWidth)
            throw new InvalidOperationException("R041 fixture forbids native/image decoding");
        Decodes++;
        return Pending ?? Task.FromResult<BitmapImage?>(new());
    }
}
