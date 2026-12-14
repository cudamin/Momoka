using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;

namespace Momoka.Shell.Media;

/// <summary>将采色延长区和轮播原图一起解码，交叉淡入时两部分始终属于同一张图。</summary>
internal static class BannerPictureLoader
{
    /// <summary>
    /// 解码一张轮播背景。<paramref name="extendLeft"/> 是整宽版式的「左侧采色延长＋过渡高斯」；
    /// 商店版式传 <see langword="false"/> —— 那张图站在圆角卡片里、由 UniformToFill 自己裁，参考图也没有
    /// 左边那条模糊带（2026-11-16 用户实屏指出「没必要加高斯模糊」）。
    /// </summary>
    public static async Task<HeroPictureLoader.HeroPixels?> DecodePixelsAsync(byte[] bytes, int maxWidth,
        bool extendLeft, CancellationToken token)
    {
        var original = await HeroPictureLoader.DecodePixelsAsync(bytes, maxWidth, token, timing: null).ConfigureAwait(true);
        if (original is null || !extendLeft) return original;

        // 像素采样离开 UI 线程，拖动窗口和快速翻页不必等这段循环完成。
        var extended = await Task.Run(() => CarouselBackdrop.ExtendLeft(
            original.Pixels, original.Width, original.Height, token), token).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        return new HeroPictureLoader.HeroPixels(extended.Pixels, extended.Width, original.Height);
    }

    public static Task<BitmapImage?> RenderAsync(HeroPictureLoader.HeroPixels pixels, bool gaussian, CancellationToken token) =>
        HeroPictureLoader.RenderAsync(pixels, gaussian ? GaussianBackdrop.Sigma : 0, token, null, gaussian);
}
