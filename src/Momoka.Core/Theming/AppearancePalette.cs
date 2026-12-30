using Momoka.Configuration;

namespace Momoka.Theming;

/// <summary>在深浅默认值上应用偏好。只调整实际显示的颜色，保留用户选择的 HEX，切换模式可逆。</summary>
public static class AppearancePalette
{
    private static readonly ThemeColor Black = ThemeColor.Rgb(0, 0, 0);
    private static readonly ThemeColor White = ThemeColor.Rgb(255, 255, 255);

    public static bool IsDark(string? mode, bool systemDark) => UiThemes.NormalizeMode(mode) switch
    {
        UiThemes.ModeLight => false,
        UiThemes.ModeSystem => systemDark,
        _ => true
    };

    public static UiTheme Resolve(UiSettings ui, bool systemDark)
    {
        var dark = IsDark(ui.AppearanceMode, systemDark);
        return Compose(ui.Appearance.For(dark), dark, ui.Theme);
    }

    public static UiTheme Compose(UiAppearanceProfile profile, bool dark, string? legacyId = null)
    {
        var values = profile.Normalize();
        var basis = AppearancePresets.Resolve(values.Preset).For(dark);
        var colors = basis.Colors;
        // 只有默认预设兼容老版本迁移的层级色差；清空自定义底色后回到当前预设。
        if (values.Preset.Length == 0 && dark && values.Background.Length > 0 && UiThemes.Find(legacyId) is { FollowsSystem: false } legacy
            && values.Background == legacy.Colors.Window.ToRgbHex()) basis = legacy;
        if (values.Background.Length == 0 && values.Accent.Length == 0 && values.Foreground.Length == 0) return basis;

        var background = dark ? Black : White;
        var ink = dark ? White : Black;
        // 限定窗口的明暗范围，确保标准控件、卡片和半透明叠层仍与 WinUI 模式一致。
        var window = Adjust(Read(values.Background, colors.Window), background,
            color => dark ? color.Luminance <= 0.07 : color.Luminance >= 0.70);
        var original = window == basis.Colors.Window;
        var surface = original ? basis.Colors.Surface : window.Mix(White, dark ? 0.045 : 0.65);
        // 纯白或接近白色时无法继续提亮卡面，向内收一档，保留面和次面之间的差异。
        if (!dark && window.Luminance > 0.96) surface = window.Mix(Black, 0.025);
        var alt = original ? basis.Colors.SurfaceAlt : window.Mix(ink, dark ? 0.09 : 0.05);
        // 选中项用强调色作正文和悬停描边。保留足够醒目的原色，优先在柔光底上补足文字对比度。
        var accent = Adjust(Read(values.Accent, colors.Accent), ink, color =>
            Contrast(color, window, surface, alt) >= 3.0 && ThemeColor.Contrast(color, background) >= 4.5);
        var softAmount = dark ? 0.16 : 0.12;
        var accentSoft = Adjust(window.Mix(accent, softAmount), background, color => ThemeColor.Contrast(accent, color) >= 4.5);
        ThemeColor Status(ThemeColor tone) => Adjust(tone, ink, color =>
            Contrast(color, window, surface, alt, window.Mix(color, softAmount)) >= 3);
        var danger = Adjust(colors.Danger, ink, color => Contrast(color, window, surface, alt) >= 3);
        var info = Status(colors.Info);
        var warning = Status(colors.Warning);
        var foreground = Adjust(Read(values.Foreground, colors.Text), ink, color =>
            Contrast(color, window, surface, alt, surface.Mix(ink, 0.05), alt.Mix(ink, 0.07), accentSoft,
                window.Mix(info, softAmount), window.Mix(warning, softAmount)) >= 4.5);
        var theme = UiThemes.Make(basis.Id, basis.Name, basis.Note, dark, window.ToRgbHex(), surface.ToRgbHex(),
            alt.ToRgbHex(), foreground.ToRgbHex(), accent.ToRgbHex(), danger.ToRgbHex(), warning.ToRgbHex(), info.ToRgbHex());
        var result = theme.Colors;
        var onAccent = ThemeColor.Contrast(result.TextOnAccent, accent) >= 4.5 ? result.TextOnAccent
            : ThemeColor.Contrast(Black, accent) > ThemeColor.Contrast(White, accent) ? Black : White;
        // 靠近纯黑、纯白时悬停和按下不能沿同一方向继续加深或提亮。
        var hover = Adjust(result.AccentHover, accent, color => ThemeColor.Contrast(color, onAccent) >= 4);
        var pressed = Adjust(result.AccentPressed, accent, color => ThemeColor.Contrast(color, onAccent) >= 4);
        if (hover == accent || pressed == accent || hover == pressed)
        {
            var direction = accent.Luminance < 0.02 ? White : accent.Luminance > 0.9 ? Black
                : onAccent.Luminance > accent.Luminance ? Black : White;
            hover = accent.Mix(direction, 0.08);
            pressed = accent.Mix(direction, 0.16);
        }
        return theme with
        {
            Colors = result with
            {
                TextDim = Adjust(result.TextDim, ink, color => Contrast(color, surface, window, alt) >= 4.5),
                TextFaint = Adjust(result.TextFaint, ink, color => Contrast(color, surface, window, alt) >= 3),
                TextOnAccent = onAccent,
                AccentSoft = accentSoft,
                AccentHover = hover,
                AccentPressed = pressed
            }
        };
    }

    /// <summary>海报操作层的暗罩强度。显示与选中图标的配色计算共用。</summary>
    public const double PosterActionShadeOpacity = 0.78;

    public static ThemeColor PosterActionForeground(ThemeColor role, ThemeColor shade)
    {
        var brightest = White.Mix(shade, shade.A / 255d * PosterActionShadeOpacity);
        // 纯黑强调色对白图的对比也可能足够，却会在黑图上消失。向亮侧校准并留出合成取整余量。
        return Adjust(role, White, color => color.Luminance > brightest.Luminance && ThemeColor.Contrast(color, brightest) >= 3.2);
    }

    /// <summary>图片上的状态字保留原角色的色相。以纯白图片为最亮底色，给合成取整留出余量。</summary>
    public static ThemeColor MediaForeground(ThemeColor role, ThemeColor shade)
    {
        var brightest = White.Mix(shade, shade.A / 255d);
        return Adjust(role, White, color => ThemeColor.Contrast(color, brightest) >= 4.8);
    }

    private static ThemeColor Read(string hex, ThemeColor fallback) => hex.Length > 0 ? ThemeColor.Parse(hex) : fallback;
    private static double Contrast(ThemeColor front, params ReadOnlySpan<ThemeColor> surfaces)
    {
        var minimum = double.MaxValue;
        foreach (var surface in surfaces) minimum = Math.Min(minimum, ThemeColor.Contrast(front, surface));
        return minimum;
    }

    internal static ThemeColor Adjust(ThemeColor color, ThemeColor towards, Func<ThemeColor, bool> readable)
    {
        if (readable(color)) return color;
        var low = 0d;
        var high = 1d;
        for (var i = 0; i < 10; i++)
        {
            var middle = (low + high) / 2;
            if (readable(color.Mix(towards, middle))) high = middle;
            else low = middle;
        }
        return color.Mix(towards, high);
    }
}
