using Momoka.Theming;

namespace Momoka.Shell;

/// <summary>设置卡片内下拉弹层的材质档位；纯规则供无 WinUI 的单测核对。</summary>
internal enum SettingsCardPopupMaterialMode
{
    /// <summary>高对比度：保留原生模板的系统窗口色，不挂底材。</summary>
    Native,
    /// <summary>透明效果开启且 Mica 可用：系统 Mica 上铺卡片自身的半透明叠层。</summary>
    MicaCardVeil,
    /// <summary>透明效果关闭：卡片本身落成主题实色，弹层复用同一实色画刷。</summary>
    SolidCardBrush,
    /// <summary>透明效果开启但 Mica 不可用：按设置窗的窗口色合成不透明卡片色。</summary>
    CompositeFallback
}

internal static class SettingsCardPopupMaterial
{
    internal const string WindowMicaKey = "SettingsCardPopupWindowMica";

    internal static SettingsCardPopupMaterialMode Resolve(bool highContrast, bool transparencyEnabled, bool micaSupported) =>
        highContrast ? SettingsCardPopupMaterialMode.Native
        : !transparencyEnabled ? SettingsCardPopupMaterialMode.SolidCardBrush
        : micaSupported ? SettingsCardPopupMaterialMode.MicaCardVeil
        : SettingsCardPopupMaterialMode.CompositeFallback;

    // 合并两层实色画刷，而不是再铺一次卡片。Mica 在最底下时保留合并后的 alpha；
    // 无底材时以不透明窗口色为 background，结果也是不透明的。
    internal static ThemeColor Over(ThemeColor background, ThemeColor foreground)
    {
        var front = foreground.A / 255d;
        var back = background.A / 255d * (1 - front);
        var alpha = front + back;
        if (alpha == 0) return default;
        byte Channel(byte lower, byte upper) => (byte)Math.Round((upper * front + lower * back) / alpha);
        return ThemeColor.Rgb(Channel(background.R, foreground.R), Channel(background.G, foreground.G),
            Channel(background.B, foreground.B)).WithAlpha((byte)Math.Round(alpha * 255));
    }
}
