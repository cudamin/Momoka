using Windows.UI.ViewManagement;

namespace Momoka.Shell;

/// <summary>自检与匿名系统外观检查共用的严格读数判据；连接标记不代表材质当前 Active。</summary>
internal static class SettingsBackdropCheck
{
    internal static bool Matches(bool supported, bool assigned, byte alpha, bool highContrast, bool effects) =>
        assigned == supported && alpha == (supported && !highContrast && effects ? 0x00 : 0xFF);

    /// <summary>
    /// 自检里「设置窗口底材」那一条的完整读数与提示。拆成可直引方法，离线夹具执行同一段控制流，
    /// 不必再从 <c>ShellSelfCheck.Run.cs</c> 按文本裁出一段。
    /// </summary>
    internal static void Report((bool Mica, byte CanvasAlpha) backdrop, Action<string, bool, string> check)
    {
        var micaSupported = Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported();
        var backdropOk = Matches(micaSupported, backdrop.Mica, backdrop.CanvasAlpha,
            new AccessibilitySettings().HighContrast,
            new UISettings().AdvancedEffectsEnabled);
        check("设置窗口底材", backdropOk,
            micaSupported
                ? $"窗口 {(backdrop.Mica ? "Mica Base" : "没有材质")}，画布 {backdrop.CanvasAlpha}/255"
                : backdrop.Mica
                    ? "本机说不出支持 Mica，窗口却挂着材质"
                    : $"本机不支持 Mica，已回退纯色底（画布 {backdrop.CanvasAlpha}/255）");
    }
}
