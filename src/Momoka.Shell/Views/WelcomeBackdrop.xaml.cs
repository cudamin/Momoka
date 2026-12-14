using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Theming;
using Windows.UI;

namespace Momoka.Shell.Views;

public sealed partial class WelcomeBackdrop : UserControl
{
    // 与两支画刷的停点一一对应。浅色光幕要给登录说明文字留足对比度。
    private static readonly double[] WashFalloff = [1, 0.55, 0.18, 0];
    private static readonly double[] BeamFalloff = [1, 0.35, 0];

    public WelcomeBackdrop()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ThemeHost.Changed -= OnThemeChanged;
            ThemeHost.Changed += OnThemeChanged;
            OnThemeChanged(ThemeHost.Current);
        };
        Unloaded += (_, _) => ThemeHost.Changed -= OnThemeChanged;
    }

    private void OnThemeChanged(UiTheme theme)
    {
        var accent = ThemeHost.ToColor(theme.Colors.Accent);
        Paint(WelcomeWashBrush, accent, theme.IsDark ? 0.30 : 0.05, WashFalloff);
        Paint(WelcomeBeamBrush, accent, theme.IsDark ? 0.22 : 0.04, BeamFalloff);
    }

    private static void Paint(RadialGradientBrush brush, Color accent, double peak, double[] falloff)
    {
        // 2026-12-01 实屏验证，原地改停点颜色时屏幕仍显示旧主题，替换停点才会重画。
        for (var index = 0; index < brush.GradientStops.Count; index++)
        {
            var color = accent;
            color.A = (byte)Math.Round(byte.MaxValue * peak * falloff[index]);
            brush.GradientStops[index] = new GradientStop { Offset = brush.GradientStops[index].Offset, Color = color };
        }
    }
}
