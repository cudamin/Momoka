global using Microsoft.UI.Xaml.Media;
global using Microsoft.UI.Xaml.Controls;
using Momoka.Theming;
using Windows.Foundation;
using Windows.UI;

// 只替代系统画刷、控件与颜色转换。尺寸计算、采样、缓存和画刷赋值均执行生产代码。
namespace Windows.UI
{
    internal readonly record struct Color(byte A, byte R, byte G, byte B)
    {
        internal static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    }
}

namespace Microsoft.UI
{
    internal static class Colors
    {
        internal static Color Transparent => new(0, 255, 255, 255);
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    internal sealed class TextBlock : Microsoft.UI.Xaml.FrameworkElement
    {
        internal bool IsLoaded { get; set; }
        internal double LineHeight { get; set; }
    }
    internal sealed class Grid : Microsoft.UI.Xaml.FrameworkElement
    {
        internal Microsoft.UI.Xaml.Visibility Visibility { get; set; }
    }
    internal sealed class Border
    {
        internal Brush? Background { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    internal sealed class AcrylicBrush : Brush
    {
        internal Color TintColor { get; init; }
        internal Color FallbackColor { get; init; }
        internal double TintOpacity { get; init; }
        internal double TintLuminosityOpacity { get; init; }
        internal TimeSpan TintTransitionDuration { get; init; }
    }
    internal sealed class SolidColorBrush(Color color) : Brush
    {
        internal Color Color => color;
    }
    internal sealed class LinearGradientBrush : Brush
    {
        internal Point StartPoint { get; init; }
        internal Point EndPoint { get; init; }
        internal List<GradientStop> GradientStops { get; } = [];
    }
    internal sealed class GradientStop
    {
        internal double Offset { get; init; }
        internal Color Color { get; init; }
    }
}

namespace Momoka.Shell
{
    internal static class ThemeHost
    {
        internal static Color ToColor(ThemeColor color) => new(color.A, color.R, color.G, color.B);
    }
}
