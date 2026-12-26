using Momoka.Theming;

namespace Momoka.Shell;

/// <summary>
/// 输入区域的底色规则（2026-10-29 改为输入玻璃）：
/// 选择框的闭合态全用 <c>EgInputGlassBrush</c>；文本输入的静止态由设置页卡片区和媒体库弹窗的局部资源
/// 接到同一支玻璃，聚焦态仍回窗口/侧边栏底色。
/// 聚焦与悬停只加强中性边线；选择文字、开关与下拉选中项仍保留强调色。
/// </summary>
internal static class InputControlTheme
{
    /// <summary>输入玻璃的 tint：深色抬两档、浅色凹一档，Palette 两份字典的浓度各自配。</summary>
    public static ThemeColor Glass(UiTheme theme) =>
        theme.IsDark ? theme.Colors.SurfaceHover : theme.Colors.SurfaceAlt;

    internal static ThemeColor ControlFill(UiTheme theme) =>
        ThemeColor.Rgb(255, 255, 255).WithAlpha(theme.IsDark ? (byte)0x0F : (byte)0xB3);

    // 删除键位于正文或确认卡上。先合成按钮半透明白底，再在较难读的确认卡回退底色上求字色。
    private static ThemeColor DangerActionText(UiTheme theme)
    {
        var fill = ControlFill(theme);
        var background = theme.Colors.SurfaceAlt.Mix(fill, fill.A / 255d);
        return EnsureContrast(theme.Colors.Danger, background,
            theme.IsDark ? ThemeColor.Rgb(255, 255, 255) : ThemeColor.Rgb(0, 0, 0), 4.5);
    }

    // WinUI 在整段选中时以浅字覆盖选区，和按钮能按强调色切换深浅字不同。
    // 保留色相，取可达 5.8∶1 的最亮一档。给半透明的浅色字形留余量，也让选区能从窗口底色中辨认。
    private static ThemeColor Selection(UiTheme theme) =>
        EnsureContrast(theme.Colors.Accent, ThemeColor.Rgb(255, 255, 255), ThemeColor.Rgb(0, 0, 0), 5.8);

    // 分辨率与资源类型使用小号文字。普通信息蓝和危险红在次面上未必满足正文对比度。
    private static ThemeColor TagText(UiTheme theme, ThemeColor color) => EnsureContrast(color, theme.Colors.SurfaceAlt,
        theme.IsDark ? ThemeColor.Rgb(255, 255, 255) : ThemeColor.Rgb(0, 0, 0), 4.5);

    private static ThemeColor EnsureContrast(ThemeColor color, ThemeColor against, ThemeColor toward, double minimum)
    {
        for (var step = 0; step < 100; step++)
        {
            var shade = color.Mix(toward, step / 100d);
            if (ThemeColor.Contrast(shade, against) >= minimum) return shade;
        }
        return toward;
    }

    public static IReadOnlyList<(string Key, Func<UiTheme, ThemeColor> Pick)> Brushes { get; } =
    [
        ("EgInputGlassBrush", Glass),
        ("EgPanelSelectionBrush", Selection),
        ("EgPanelDangerActionTextBrush", DangerActionText),
        ("EgPanelInfoTextBrush", theme => TagText(theme, theme.Colors.Info)),
        ("EgPanelDangerTextBrush", theme => TagText(theme, theme.Colors.Danger)),
        ("ComboBoxBackground", Glass),
        ("ComboBoxBackgroundPointerOver", Glass),
        ("ComboBoxBackgroundPressed", Glass),
        ("ComboBoxBackgroundFocused", Glass),
        ("ComboBoxBackgroundUnfocused", Glass),
        ("ComboBoxBackgroundDisabled", Glass),
        ("ComboBoxBackgroundBorderBrushFocused", theme => theme.Colors.BorderStrong),
        ("TextControlBackground", theme => theme.Colors.Window),
        ("TextControlBackgroundPointerOver", theme => theme.Colors.Window),
        ("TextControlBackgroundFocused", theme => theme.Colors.Window),
        ("TextControlBackgroundDisabled", theme => theme.Colors.Window),
        ("TextControlBorderBrush", theme => theme.Colors.Border),
        ("TextControlBorderBrushPointerOver", theme => theme.Colors.BorderStrong),
        ("TextControlBorderBrushFocused", theme => theme.Colors.BorderStrong),
        ("TextControlBorderBrushDisabled", theme => theme.Colors.Border)
    ];
}
