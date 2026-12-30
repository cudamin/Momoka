using Momoka.Infrastructure;
using Momoka.Theming;

namespace Momoka.Configuration;

/// <summary>空色值依当前深浅使用默认角色。只保存字体族名，不解析路径或字体 URI。</summary>
public sealed record UiAppearanceProfile
{
    public const int DefaultSize = 14;
    public const int MinimumSize = 12;
    public const int MaximumSize = 20;
    public const string DefaultFamily = "Microsoft YaHei UI";
    public const string Regular = "regular";
    public const string Medium = "medium";
    public const string SemiBold = "semibold";

    public string Preset { get; init; } = "";
    public string Accent { get; init; } = "";
    public string Background { get; init; } = "";
    public string Foreground { get; init; } = "";
    public string FontFamily { get; init; } = "";
    public int FontSize { get; init; } = DefaultSize;
    public string FontWeight { get; init; } = Regular;

    public UiAppearanceProfile Normalize()
    {
        var family = FontFamily?.Trim() ?? "";
        if (!ValidFamily(family) || family.Equals(DefaultFamily, StringComparison.OrdinalIgnoreCase)) family = "";
        return this with
        {
            Preset = AppearancePresets.Normalize(Preset),
            Accent = NormalizeColor(Accent),
            Background = NormalizeColor(Background),
            Foreground = NormalizeColor(Foreground),
            FontFamily = family,
            FontSize = FontSize is >= MinimumSize and <= MaximumSize ? FontSize : DefaultSize,
            FontWeight = FontWeight is Medium or SemiBold ? FontWeight : Regular
        };
    }

    private static bool ValidFamily(string family) => family.Length <= 128 && !family.Any(char.IsControl)
        && family.IndexOfAny([',', '#', ':', '/', '\\']) < 0;

    // 严格读取只校验格式。本机缺字体仍允许导入，由文字控件回退。
    internal void ValidateStored(string name)
    {
        static bool ValidColor(string? color) => color == "" || HtmlColor.TryParseExact(color, out _);
        if (AppearancePresets.Find(Preset) is null)
            throw new InvalidDataException($"外观 {name} 的主题预设无效。");
        if (!ValidColor(Accent) || !ValidColor(Background) || !ValidColor(Foreground))
            throw new InvalidDataException($"外观 {name} 的颜色无效。");
        if (FontFamily is null || !ValidFamily(FontFamily.Trim()) || FontSize is < MinimumSize or > MaximumSize
            || FontWeight is not (Regular or Medium or SemiBold))
            throw new InvalidDataException($"外观 {name} 的字体、字号或字重无效。");
    }

    private static string NormalizeColor(string? color) =>
        HtmlColor.TryParseExact(color, out var rgb) ? HtmlColor.Format(rgb) : "";

    // 只缩放逻辑字号，系统文字缩放和屏幕 DPI 由 WinUI 处理。
    public double Scale(double original) => original * FontSize / DefaultSize;
}

/// <summary>首次分开时克隆共用偏好。再次开关只换活动档，不覆盖另一组配置。</summary>
public sealed record UiAppearance
{
    public bool SeparateModes { get; init; }
    public UiAppearanceProfile Shared { get; init; } = new();
    public UiAppearanceProfile? Dark { get; init; }
    public UiAppearanceProfile? Light { get; init; }

    public UiAppearanceProfile For(bool dark) => (SeparateModes ? dark ? Dark : Light : null) ?? Shared;

    public UiAppearance WithSeparateModes(bool enabled) => enabled
        ? this with { SeparateModes = true, Dark = Dark ?? Shared, Light = Light ?? Shared }
        : this with { SeparateModes = false };

    public UiAppearance WithProfile(bool dark, UiAppearanceProfile profile) => !SeparateModes
        ? this with { Shared = profile }
        : dark ? this with { Dark = profile } : this with { Light = profile };

    public UiAppearance Normalize() => (this with
    {
        Shared = Shared?.Normalize() ?? new(),
        Dark = Dark?.Normalize(),
        Light = Light?.Normalize()
    }).WithSeparateModes(SeparateModes);

    internal static void ValidateStored(UiSettings ui)
    {
        var mode = ui.AppearanceMode?.Trim();
        if (!string.Equals(mode, UiThemes.NormalizeMode(mode), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("颜色模式无效。");
        var appearance = ui.Appearance;
        if (appearance?.Shared is null) throw new InvalidDataException("外观偏好无效。");
        // 分档关闭时也保留深浅值，重新开启会再次使用，必须一起检查。
        appearance.Shared.ValidateStored(nameof(Shared));
        appearance.Dark?.ValidateStored(nameof(Dark));
        appearance.Light?.ValidateStored(nameof(Light));
    }

    internal static UiAppearance FromLegacy(UiTheme theme)
    {
        if (theme.FollowsSystem || theme.Id == UiThemes.DefaultId) return new();
        var colors = theme.Colors;
        return new UiAppearance
        {
            SeparateModes = true,
            Light = new(),
            Dark = new UiAppearanceProfile
            {
                Accent = colors.Accent.ToRgbHex(),
                Background = colors.Window.ToRgbHex(),
                Foreground = colors.Text.ToRgbHex()
            }
        };
    }
}
