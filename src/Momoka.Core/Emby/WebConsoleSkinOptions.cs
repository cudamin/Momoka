using Momoka.Theming;

namespace Momoka.Emby;

/// <summary>
/// 内嵌控制台这一趟要用的主题事实：哪一套色板、透明效果开没开、网页画布要不要透出窗口底材。
/// <para>
/// 为什么要多这两位，而不只是 <see cref="UiPalette"/>：卡片与控件面在 Momoka 里是「半透明白压在本窗口
/// 底材上」算出来的，深色 5% 白、浅色 70% 白 —— 同一份色板在「透明效果」关掉时要落回实心面色
/// （<c>SurfaceAlt</c>），网页那边必须跟着换，否则右半边会比左半边多一层灰。画布同理：窗口开着 Mica 时
/// 网页铺不透明底色就是一块黑砖，透出来才和左栏是同一块底材。
/// </para>
/// <para>
/// 仍然放在 Core、仍然零 UI 依赖：这里只有色值与布尔，换算成 CSS 变量的是
/// <see cref="EmbyWebConsole.SkinVariables"/>。
/// </para>
/// </summary>
/// <param name="Theme">当前生效的那套主题。深浅由 <see cref="UiTheme.IsDark"/> 给，不从色值反推。</param>
/// <param name="TransparencyEnabled">
/// 设置页那颗「透明效果」开关。关掉时卡片、控件面与画布一起落回实心面色，与原生设置页同一档回退。
/// </param>
/// <param name="TransparentCanvas">
/// 网页画布是否透出宿主底材。只在沉浸模式、透明效果开着、且这台机器支持 Mica 时为真；宿主那层底材
/// 本身在 Mica 不可用时会自动落成不透明窗口色，所以这里不必再区分「Mica 是否真的挂上」。
/// </param>
public sealed record WebConsoleSkinOptions(
    UiTheme Theme,
    bool TransparencyEnabled = true,
    bool TransparentCanvas = false)
{
    /// <summary>
    /// 老调用方只给一份色板（测试与离线夹具）：深浅按窗口色亮度推，透明效果按开着算，画布实色。
    /// </summary>
    public static WebConsoleSkinOptions FromPalette(UiPalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        return new WebConsoleSkinOptions(new UiTheme(UiThemes.DefaultId, "Momoka", "", palette.Window.Luminance < 0.5, palette));
    }
}
