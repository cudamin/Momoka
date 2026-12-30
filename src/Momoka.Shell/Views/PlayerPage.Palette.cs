using Momoka.Playback;
using Momoka.Theming;

namespace Momoka.Shell.Views;

/// <summary>
/// Where the overlay's colours actually get onto the screen: <see cref="PlayerPalette"/>'s table, copied
/// into the empty brushes <c>PlayerPage.xaml</c> declares.
/// <para>
/// The XAML holds shells rather than values — twenty-six <c>SolidColorBrush</c>es with no <c>Color</c> — and
/// this fills them in from the constructor. That
/// works because <c>SolidColorBrush.Color</c> is a dependency property and a brush is a shared object:
/// every <c>StaticResource</c> in the file already points at these instances, so painting one here paints
/// everything drawn with it. Same mechanism as <c>DetailPage.PaintScrim</c>, which was the precedent for
/// keeping a gradient's stops in Core.
/// </para>
/// <para>
/// Why not simply leave the hex in the markup: it was in the markup, thirty-five times, nine distinct
/// colours written between two and seven times each, and no test in the repository could see any of them.
/// The test project cannot reference this assembly — it is <c>net10.0</c> and this is
/// <c>net10.0-windows10.0.19041.0</c> — so a value that lives here is a value nobody can assert on. In
/// Core the ladder, the opacity order and the contrast against the film black are all pinned.
/// </para>
/// <para>
/// The failure mode this arrangement introduces is quiet, which is why <c>ProbePalette</c> lives
/// beside the painter in <c>PlayerPage.SelfCheck.Palette.cs</c> (stripped from release builds): a key that does not resolve throws while
/// the page is being loaded and is therefore impossible to miss, but a brush that resolves and never gets
/// painted is transparent — invisible text over a film, on a page that otherwise works.
/// </para>
/// </summary>
public sealed partial class PlayerPage
{
    /// <summary>
    /// Copies the table onto the page's own brushes. Called from the constructor, immediately after
    /// <c>InitializeComponent</c> and before anything else that might draw.
    /// </summary>
    private void PaintPalette()
    {
        // 输入与发送都是原生控件，未走 TextBlock 上的 InterfaceTypography。按原始字阶重算，避免换档时重复缩放。
        var body = (double)Application.Current.Resources["EgBodyFontSize"];
        DanmakuInputBox.FontSize = SendDanmakuButton.FontSize = ThemeHost.CurrentProfile.Scale(body);
        var contrast = _timelineAccessibility.HighContrast;
        RequestedTheme = contrast ? ElementTheme.Default : ElementTheme.Dark;
        TitleInk.Visibility = SubtitleInk.Visibility = NetworkSpeedInk.Visibility = contrast ? Visibility.Collapsed : Visibility.Visible;
        if (Resources.TryGetValue("PlayerAcrylicBackdrop", out var backdropObj) && backdropObj is SystemBackdrop backdrop)
            SpeedWheelFlyout.SystemBackdrop = !contrast && ThemeHost.TransparencyEnabled ? backdrop : null;

        if (contrast)
        {
            PaintHighContrastPalette();
            PaintExit();
            return;
        }

        foreach (var (key, colour) in PlayerPalette.Brushes)
            ((SolidColorBrush)Resources[key]).Color = ThemeHost.ToColor(MenuBrushColor(key, colour));

        ApplyTopGlass(_topGlassDepth);

        PaintExit();
    }

    private static ThemeColor MenuBrushColor(string key, ThemeColor colour) =>
        key == "PlayerMenuBrush" && !ThemeHost.TransparencyEnabled
            ? colour.WithAlpha(0xFF)
            : colour;

    private void PaintHighContrastPalette()
    {
        var bg = _timelineUiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        var fg = _timelineUiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground);
        var highlight = _timelineUiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.Highlight);
        var highlightText = _timelineUiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.HighlightText);
        var gray = _timelineUiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.GrayText);
        var hotlight = _timelineUiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.Hotlight);

        foreach (var (key, _) in PlayerPalette.Brushes)
        {
            if (Resources[key] is not SolidColorBrush brush) continue;
            brush.Color = key switch
            {
                "PlayerInkBrush" or "PlayerInkSoftBrush" or "PlayerInkMetaBrush"
                    or "PlayerEdgeFaintBrush" or "PlayerEdgeBrush" or "PlayerEdgeStrongBrush"
                    or "PlayerTickBrush" or "PlayerPulseBrush" => fg,
                "PlayerInkDimBrush" or "PlayerInkFaintBrush" => gray,
                "PlayerStripHoverBrush" or "PlayerStripPressedBrush"
                    or "PlayerCloseHoverBrush" or "PlayerClosePressedBrush"
                    or "PlayerSkipHoverBrush" or "PlayerSkipPressedBrush" => highlight,
                "PlayerStripHoverInkBrush" => highlightText,
                "PlayerTrackFillBrush" => highlight,
                "PlayerDanmakuHeatBrush" => hotlight,
                _ => bg
            };
        }
    }

    /// <summary>
    /// 本页此刻给左上角那三块玻璃定的浓度，0 ＝ 与上下两条浮层同一档，1 ＝ 指针贴着画面顶边。
    /// <para>
    /// 记下来只为一件事：<see cref="ProbePalette"/> 要拿它算出「这一刻该是什么值」——
    /// 那一支画刷是全表唯一一支拿不到常数的（见 <see cref="PlayerPalette.TopGlassKey"/>）。
    /// </para>
    /// </summary>
    private double _topGlassDepth;

    /// <summary>
    /// 把左上角那三块（返回键、标题、剧名）共用的玻璃写到 <paramref name="depth"/> 这一档。
    /// <para>
    /// 用户令 2026-09-27 傍晚「加深左上角亚克力背景的颜色，鼠标位置越靠上亚克力背景的颜色越深」。
    /// 曲线是 Core 的 <see cref="PlayerPalette.TopGlassAlphaAt"/>；指针位置换算成 depth 那一半是
    /// <see cref="ChromeReveal.TopGlassDepth"/> 的事（带子与标题条的唤出带是同一条，满深线由页面按左簇
    /// 最下面那块玻璃的下沿量出来 —— 见 <c>TopGlassFullAt</c>）。这一层只做一件事：
    /// 把那一个字节写到画刷上。画刷是共享对象，所以写完这一处，返回键那块、标题那块、剧名那块同时变。
    /// </para>
    /// <para>
    /// 它的主调用点是 <c>NotePointer</c>（每记下一次指针位置就推一档），不是 <c>Render</c>：指针在顶部带里
    /// 上下走的时候显隐规则常常什么都不改，Render 根本不会跑，而玻璃该跟着深。<c>Render</c> 里另外那一处
    /// 管的是另一种变化 —— 窗口换了尺寸，同一个 Y 换算出来的 depth 就变了。
    /// </para>
    /// </summary>
    private void ApplyTopGlass(double depth)
    {
        _topGlassDepth = depth;
        if (_timelineAccessibility.HighContrast) return;

        if (Resources[PlayerPalette.TopGlassKey] is SolidColorBrush brush)
            brush.Color = ThemeHost.ToColor(PlayerPalette.Film.WithAlpha(PlayerPalette.TopGlassAlphaAt(depth)));
    }
}
