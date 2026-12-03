using Momoka.Theming;

namespace Momoka.Shell;

/// <summary>
/// 主题宿主的轻量替身：只保留页面那 5 段源码切片真正碰到的那几位 —— 换主题的通知、当前主题与透明效果。
/// 真正的 <c>Momoka.Shell.ThemeHost</c> 要 WinUI 与整套调色板字典，这里只要签名对得上。
/// </summary>
internal static class ThemeHost
{
    internal static UiTheme Current { get; set; } = UiThemes.Default;

    internal static bool TransparencyEnabled { get; set; } = true;

    internal static event Action<UiTheme>? Changed;

    internal static void Raise(UiTheme theme) => Changed?.Invoke(theme);
}
