using Windows.Foundation;
using Windows.UI;
using Momoka.Emby;
using Momoka.Shell.Media;
using Momoka.Theming;

namespace Momoka.Shell.Views;

/// <summary>商店模式的阅读渐变；复用主题窗口色，不读取沉浸模式的亚克力参数。</summary>
internal static class StoreBackdropStyle
{
    // 两页的环境底都和剧照同高，预告接替剧照时仍保留。以它为坐标原点，纵向滚动不影响判断。
    // 2026-12-21 起触发线是图高 90%（底部 10% 边缘渐变带），不再等首行中线越过图底。
    internal static double OverviewWidth(TextBlock text, Grid ambient)
    {
        if (ambient.Visibility == Microsoft.UI.Xaml.Visibility.Visible && ambient.ActualHeight > 0
            && text.IsLoaded && text.ActualHeight > 0
            && DetailHero.OverviewBelowBackdrop(text.TransformToVisual(ambient).TransformPoint(default).Y,
                text.LineHeight, ambient.ActualHeight))
            return (double)Microsoft.UI.Xaml.Application.Current.Resources["EgProseWidth"];
        return 520;
    }

    internal sealed class Tint
    {
        private HeroPictureLoader.HeroPixels? _pixels;
        private ThemeColor _color;
        private ThemeColor _fallback;
        internal void Clear() => _pixels = null;
        internal Color Resolve(HeroPictureLoader.HeroPixels? pixels, bool hasImage, ThemeColor fallback, bool dark)
        {
            if (!hasImage || pixels is null) { _pixels = null; return ThemeHost.ToColor(fallback); }
            // 窄窗的浅色亚克力用主题纸面，不能让旧的暗色取样盖在浅色正文下面。
            if (!dark) { _pixels = null; return ThemeHost.ToColor(fallback); }
            if (!ReferenceEquals(_pixels, pixels) || _fallback != fallback)
            {
                _pixels = pixels;
                _fallback = fallback;
                _color = ArtworkShade.Sample(pixels.Pixels, pixels.Width, pixels.Height, fallback);
            }
            return ThemeHost.ToColor(_color);
        }
    }

    // Gallery Samples/Acrylic/AcrylicPage.xaml/.xaml.cs,
    // v2.9.3 / 14a4a1a2b8ddc527dc4a7d5f7e743d7c2bc97db7：原生页面内亚克力，平台负责回退。
    internal static void ApplyAcrylic(Border surface, Border bottom, Color color, Color pageColor)
    {
        // 下沿最后一档就是窗口色。剧照单独换色或布局重算时沿用这一页自己的渐变。
        if (bottom.Background is not LinearGradientBrush { GradientStops.Count: 4 } edge
            || edge.GradientStops[3].Color != pageColor)
            bottom.Background = Gradient(pageColor, vertical: true, [(0, 0), (0.35, 0.2), (0.7, 0.7), (1, 1)]);
        if (surface.Background is AcrylicBrush existing && existing.TintColor == color) return;
        surface.Background = new AcrylicBrush
        {
            TintColor = color,
            FallbackColor = color,
            TintOpacity = 0.5,
            TintLuminosityOpacity = 0.65,
            TintTransitionDuration = TimeSpan.Zero
        };
    }

    /// <summary>
    /// 商店艺术图那一档的纯色底（2026-11-17 用户令「要纯色，铺满左上角和右上角」）：从封面取<em>一个</em>
    /// 颜色、纵向淡到透明，左右不再收边，两个上角都是一整片同色。
    /// <para>
    /// 颜色仍走 <see cref="ArtworkShade.Sample"/>（保留剧照色相并柔和限制亮度）；浅色主题再把它混进窗口色，
    /// 深墨字压上去仍然读得清。像素、窗口色或深浅翻了才重搭画笔，拖窗口不重建。
    /// </para>
    /// </summary>
    internal sealed class Wash
    {
        private static readonly SolidColorBrush Empty = new(Microsoft.UI.Colors.Transparent);
        private HeroPictureLoader.HeroPixels? _pixels;
        private ThemeColor _window;
        private bool _dark;
        private Brush? _brush;

        internal void Clear()
        {
            _pixels = null;
            _brush = null;
        }

        internal Brush Resolve(HeroPictureLoader.HeroPixels? pixels, UiTheme theme)
        {
            if (pixels is null)
            {
                Clear();
                return Empty;
            }
            if (ReferenceEquals(_pixels, pixels) && _window == theme.Colors.Window
                && _dark == theme.IsDark && _brush is not null) return _brush;

            var color = ArtworkShade.Sample(pixels.Pixels, pixels.Width, pixels.Height, theme.Colors.Window);
            if (!theme.IsDark) color = theme.Colors.Window.Mix(color, 0.35);
            // 从封面色按五档平滑退到透明，首档保留原图缺失时主题回退色的透明度。
            var brush = Gradient(ThemeHost.ToColor(color), vertical: true,
                [(0, color.A / 255d), (0.25, 215 / 255d), (0.5, 155 / 255d), (0.75, 75 / 255d), (1, 0)]);
            _pixels = pixels;
            _window = theme.Colors.Window;
            _dark = theme.IsDark;
            return _brush = brush;
        }
    }

    private static LinearGradientBrush Gradient(Color color, bool vertical, ReadOnlySpan<(double Offset, double Opacity)> stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = vertical ? new Point(0.5, 0) : new Point(0, 0.5),
            EndPoint = vertical ? new Point(0.5, 1) : new Point(1, 0.5)
        };
        foreach (var (offset, opacity) in stops)
            brush.GradientStops.Add(new GradientStop
            {
                Offset = offset,
                Color = Color.FromArgb((byte)Math.Round(255 * opacity), color.R, color.G, color.B)
            });
        return brush;
    }

    /// <summary>
    /// 两页共用固定的横向浅色与竖向淡墨。深色阅读底的位置随剧照移动，每页只保留最近一组几何。
    /// </summary>
    internal sealed class Shade
    {
        private static readonly SolidColorBrush Empty = new(Microsoft.UI.Colors.Transparent);
        private static readonly Color Ink = ThemeHost.ToColor(StoreBackdropBlend.ShadeInk);
        private static readonly Brush Light = Gradient(Ink, vertical: false, StoreBackdropBlend.ShadeAcross);
        private static readonly Brush Down = Gradient(Ink, vertical: true, StoreBackdropBlend.ShadeDown);
        private (double Page, double Left, double Picture) _geometry;
        private Brush? _brush;

        internal void Apply(Border across, Border down, bool dark, double pageWidth, double rightMargin, double pictureWidth)
        {
            across.Background = dark ? Resolve(pageWidth, Math.Max(0, pageWidth - rightMargin - pictureWidth), pictureWidth) : Light;
            down.Background = Down;
        }

        private Brush Resolve(double pageWidth, double leftColumn, double pictureWidth)
        {
            var geometry = (pageWidth, leftColumn, pictureWidth);
            if (_brush is not null && _geometry == geometry) return _brush;
            var stops = StoreBackdropBlend.ShadeDarkStops(pageWidth, leftColumn, pictureWidth);
            _geometry = geometry;
            if (stops.Length == 0) return _brush = Empty;
            return _brush = Gradient(Ink, vertical: false, stops);
        }
    }
}
