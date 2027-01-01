using System.Globalization;
using System.Text.Json;
using Momoka.Theming;

namespace Momoka.Emby;

/// <summary>
/// Emby 与 Jellyfin 两份内嵌控制台皮肤的共同基座：一套 CSS 变量、一份两边都要的规则、一个注入外壳。
/// <para>
/// 分成两半是为了两件事。一是它们本来就该一致 —— 卡片、控件面、字号、滚动条、弹窗这几组规则在两家网页上
/// 指的是同一件事，只是类名不同；写两遍就会漂。二是闸门 1 的重复率预算：原先两份皮肤各写一遍同一段
/// 变量表与同一批规则，扩写任何一边都在推高克隆数。
/// </para>
/// <para>
/// 产品各自的部分留在 <c>EmbyWebConsole.NativeSkin.cs</c>（Emby 的 jQuery／Material 类名）和
/// <c>EmbyWebConsole.JellyfinSkin.cs</c>（Jellyfin 的 React／MUI 类名与旧版表单）。
/// </para>
/// </summary>
public static partial class EmbyWebConsole
{
    /// <summary>
    /// 网页报「皮肤已穿好、内容已画出来」的那句话。宿主据此撤掉原生加载态，不再猜时间。
    /// 纯状态字：不带路由、账号、令牌或任何页面内容。
    /// </summary>
    public const string ContentReadyMessage = "momoka:content-ready";

    /// <summary>深色卡片层的浓度：5% 白，与原生 <c>EgSettingsCardBrush</c> 同一档。</summary>
    private const byte CardVeilDark = 0x0D;

    /// <summary>浅色卡片层的浓度：70% 白，同上。</summary>
    private const byte CardVeilLight = 0xB3;

    /// <summary>
    /// 这一趟要写进网页的 CSS 变量。键名与 <c>NativeSkin</c>／<c>JellyfinSkin</c> 里的 <c>var(--momoka-*)</c>
    /// 一一对应；值是 CSS 颜色字面量，半透明一律 <c>rgba()</c>，不透明的写 <c>#RRGGBB</c>。
    /// </summary>
    internal static Dictionary<string, string> SkinVariables(WebConsoleSkinOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var palette = options.Theme.Colors;
        var dark = options.Theme.IsDark;
        var white = ThemeColor.Rgb(0xFF, 0xFF, 0xFF);
        var black = ThemeColor.Rgb(0, 0, 0);

        // 半透明的那几档只有「透明效果」开着才有意义：关掉时它们压的是一块实心面色，落回实心角色才与
        // 原生设置页同一档回退。
        var card = options.TransparencyEnabled
            ? white.WithAlpha(dark ? CardVeilDark : CardVeilLight)
            : palette.SurfaceAlt;
        var cardHover = options.TransparencyEnabled
            ? white.WithAlpha(dark ? (byte)0x15 : (byte)0xD9)
            : palette.SurfaceHover;

        // Emby 网页端自己那套 HSL 变量。放在这里而不是只留在 ThemeVariablesScript：换主题时要靠
        // UpdateSkinVariablesScript 一起刷新，否则网页自己拼出来的底色与强调色会停在上一个主题。
        var background = palette.Window.ToHsl();
        var ink = palette.Text.ToHsl();
        var accentHsl = palette.Accent.ToHsl();
        var accentCss = Css(palette.Accent);

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // 画布：透明时直接透出设置窗口的底材（Mica 或它的实色回退），否则铺窗口色。
            ["--momoka-canvas"] = options.TransparentCanvas ? "transparent" : Css(palette.Window),
            ["--momoka-window"] = Css(palette.Window),
            ["--momoka-surface"] = Css(palette.Surface),
            ["--momoka-surface-alt"] = Css(palette.SurfaceAlt),
            ["--momoka-surface-elevated"] = Css(palette.SurfaceElevated),
            ["--momoka-surface-hover"] = Css(palette.SurfaceHover),
            ["--momoka-card-bg"] = Css(card),
            ["--momoka-card-bg-hover"] = Css(cardHover),
            // Dark/Light 下卡片没有描边（与原生 EgCardStrokeBrush 一致）；高对比由 CSS 里的
            // forced-colors 段改成系统文字色。
            ["--momoka-card-border"] = "transparent",
            ["--momoka-control-fill"] = Css(dark ? white.WithAlpha(0x0F) : white.WithAlpha(0xB3)),
            ["--momoka-control-fill-hover"] = Css(dark
                ? white.WithAlpha(0x15)
                : ThemeColor.Rgb(0xF9, 0xF9, 0xF9).WithAlpha(0x80)),
            ["--momoka-control-fill-pressed"] = Css(dark
                ? white.WithAlpha(0x08)
                : ThemeColor.Rgb(0xF9, 0xF9, 0xF9).WithAlpha(0x4D)),
            ["--momoka-control-fill-disabled"] = Css(dark
                ? white.WithAlpha(0x0B)
                : ThemeColor.Rgb(0xF9, 0xF9, 0xF9).WithAlpha(0x4D)),
            ["--momoka-control-stroke"] = Css(dark ? white.WithAlpha(0x12) : black.WithAlpha(0x0F)),
            ["--momoka-control-stroke-hover"] = Css(dark ? white.WithAlpha(0x18) : black.WithAlpha(0x29)),
            ["--momoka-border"] = Css(palette.Border),
            ["--momoka-border-strong"] = Css(palette.BorderStrong),
            ["--momoka-overlay-hover"] = Css(dark ? white.WithAlpha(0x23) : black.WithAlpha(0x19)),
            ["--momoka-overlay-pressed"] = Css(dark ? white.WithAlpha(0x37) : black.WithAlpha(0x2D)),
            // 弹窗与飞出菜单：实心面色，与 CLAUDE.md 的弹窗材质规定一致，不跟画布一起透。
            ["--momoka-flyout-bg"] = Css(palette.Surface),
            ["--momoka-scrim"] = Css(palette.Scrim),
            ["--momoka-header-scrim"] = Css(palette.Window.WithAlpha(0xB8)),
            ["--momoka-text"] = Css(palette.Text),
            ["--momoka-text-dim"] = Css(palette.TextDim),
            ["--momoka-text-faint"] = Css(palette.TextFaint),
            ["--momoka-accent"] = Css(palette.Accent),
            ["--momoka-accent-hover"] = Css(palette.AccentHover),
            ["--momoka-accent-pressed"] = Css(palette.AccentPressed),
            ["--momoka-accent-soft"] = Css(palette.AccentSoft),
            ["--momoka-accent-muted"] = Css(palette.AccentMuted),
            ["--momoka-on-accent"] = Css(palette.TextOnAccent),
            ["--momoka-danger"] = Css(palette.Danger),
            ["--momoka-warning"] = Css(palette.Warning),
            ["--momoka-info"] = Css(palette.Info),
            ["--momoka-info-soft"] = Css(palette.InfoSoft),
            ["--momoka-warning-soft"] = Css(palette.WarningSoft),
            // 滚动条三态：静止 2px、悬停 6px、按下 6px（见下方 ::-webkit-scrollbar-thumb 的 4px 透明边框）。
            ["--momoka-scroll-thumb"] = Css(dark ? white.WithAlpha(0x38) : black.WithAlpha(0x38)),
            ["--momoka-scroll-thumb-hover"] = Css(dark ? white.WithAlpha(0x6B) : black.WithAlpha(0x66)),
            ["--momoka-scroll-thumb-active"] = Css(dark ? white.WithAlpha(0x8F) : black.WithAlpha(0x8A)),
            ["--momoka-font-ui"] = "\"Microsoft YaHei UI\", \"Segoe UI\", system-ui, sans-serif",
            ["--momoka-font-display"] = "\"Bahnschrift SemiCondensed\", \"Microsoft YaHei UI\", sans-serif",
            ["--momoka-font-data"] = "\"Cascadia Mono\", Consolas, \"Microsoft YaHei UI\", monospace",

            // Emby 网页端用 HSL 三元组拼它自己的底色、字色与强调色；这十四个键与 ThemeVariablesScript
            // 一致，重复写一遍是为了让热更新也覆盖到它们（Jellyfin 不用这些名字，多设无副作用）。
            ["--background-hue"] = Number(background.Hue),
            ["--background-saturation"] = Number(background.Saturation) + "%",
            ["--background-lightness"] = Number(background.Lightness) + "%",
            // 网页端还给个别容器（.dialog 等）就地写了 --background-*，元素上的局部值会盖过 :root 的
            // 继承值。这三个别名供 CSS 里那条通配规则压过去，见 BaseSkinCss 第 1 节。
            ["--momoka-canvas-hue"] = Number(background.Hue),
            ["--momoka-canvas-saturation"] = Number(background.Saturation) + "%",
            ["--momoka-canvas-lightness"] = Number(background.Lightness) + "%",
            ["--theme-text-color-hue"] = Number(ink.Hue),
            ["--theme-text-color-saturation"] = Number(ink.Saturation) + "%",
            ["--theme-text-color-lightness"] = Number(ink.Lightness) + "%",
            ["--theme-text-color-alpha"] = "1",
            ["--theme-primary-color-hue"] = Number(accentHsl.Hue),
            ["--theme-primary-color-saturation"] = Number(accentHsl.Saturation) + "%",
            ["--theme-primary-color-lightness"] = Number(accentHsl.Lightness) + "%",
            ["--theme-accent-text-color"] = accentCss,
            ["--theme-accent-text-color-darkbg"] = accentCss,
            ["--theme-accent-text-color-lightbg"] = accentCss,
            ["--theme-accent-text-color-darkbg-alt"] = accentCss,
            ["--theme-accent-text-color-lightbg-alt"] = accentCss,

            // Emby 把键盘焦点那块底写成纯白（自己页面里是 --focus-background-hue:0、saturation:0%、
            // lightness:100%，再压到 .9），深色卡片上就是一整块白板，还越过行界盖住上下两行。这里换成
            // 画布色与正文亮度：焦点那一档不再自带底色，反馈交给 BaseSkinCss 第 10 节那层中性叠层。
            ["--focus-background-hue"] = Number(background.Hue),
            ["--focus-background-saturation"] = Number(background.Saturation) + "%",
            ["--focus-background-lightness"] = Number(background.Lightness) + "%",
            ["--focus-text-color-lightness"] = Number(ink.Lightness) + "%"
        };
    }

    private static string Number(double value) =>
        Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Css(ThemeColor color) => color.A == 0xFF
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : string.Create(CultureInfo.InvariantCulture,
            $"rgba({color.R}, {color.G}, {color.B}, {Alpha(color.A)})");

    private static string Alpha(byte alpha) =>
        Math.Round(alpha / 255.0, 3).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// 两家网页共用的规则。放在这里而不是各写一遍：这些选择器在 Emby 与 Jellyfin 的旧版表单上指的是同一批
    /// 节点，只有 MUI 那一半需要各产品自己补。
    /// </summary>
    internal const string BaseSkinCss = """
        /* ============================================================
           Momoka 内嵌控制台基座（Emby 与 Jellyfin 共用）
           把网页端那套 Material／Emby 皮肤拉成 WinUI 3 的样子。只改这个 WebView 里的文档。
           ============================================================ */

        /* ---- 1. 画布、首帧与网页启动屏 ---- */
        html, body,
        .backgroundContainer, .backgroundContainer-transparent,
        #reactRoot, .skinBody, .mainAnimatedPages {
          background-color: var(--momoka-canvas) !important;
          background-image: none !important;
        }
        html.preload, html.preload body, body.preload {
          background-color: var(--momoka-canvas) !important;
          background-image: none !important;
        }
        main, .view, .content-primary {
          background-color: transparent !important;
          background-image: none !important;
        }
        /* 网页端除了 :root，还给个别容器就地写了 --background-*（.dialog 就是一处）。元素上的局部值
           会盖过 :root 的继承值，整页底色于是又回到它自己的主题 —— 右半边那块中性灰与顶栏横带都是
           这么来的。通配规则带 !important，优先级高于任何元素级声明，网页自己拼的底色、顶栏、描边
           因此全部跟着当前主题走。 */
        * {
          --background-hue: var(--momoka-canvas-hue) !important;
          --background-saturation: var(--momoka-canvas-saturation) !important;
          --background-lightness: var(--momoka-canvas-lightness) !important;
        }
        body {
          font-family: var(--momoka-font-ui) !important;
          font-size: 14px !important;
          line-height: 1.5 !important;
          color: var(--momoka-text) !important;
          -webkit-font-smoothing: antialiased;
          overscroll-behavior: none;
        }
        /* 网页自己的品牌启动屏与纯黑底：首帧不该出现第三方 Logo 和一块黑砖。 */
        .appSplash, #appSplash, .splashLogo, img.splashLogo, #splashScreen {
          display: none !important;
          background: transparent !important;
        }
        /* 网页端自己的底栏：设置窗口右半边没有它的位置。 */
        .appfooter, .dashboardFooter { display: none !important; }

        /* ---- 2. 字体层级 ---- */
        .MuiTypography-root, .MuiButton-root, .MuiInputBase-root, .MuiTab-root,
        .MuiMenuItem-root, .MuiFormControlLabel-label, .MuiDialogTitle-root,
        .MuiDialogContent-root, .MuiTableCell-root, .MuiAlert-message {
          font-family: var(--momoka-font-ui) !important;
        }
        h1, h2, h3, h4, h5, h6, .pageTitle, .sectionTitle, .serverNameHeader,
        .MuiTypography-h4, .MuiTypography-h5, .MuiTypography-h6 {
          font-family: var(--momoka-font-display) !important;
          color: var(--momoka-text) !important;
          letter-spacing: 0 !important;
          text-shadow: none !important;
        }
        h1, .pageTitle, .serverNameHeader, .MuiTypography-h4, .MuiTypography-h5 {
          font-size: 20px !important;
          font-weight: 600 !important;
          line-height: 1.35 !important;
        }
        h2, .sectionTitle, .MuiTypography-h6 {
          font-size: 18px !important;
          font-weight: 600 !important;
          line-height: 1.4 !important;
        }
        h3, .MuiTypography-subtitle1 {
          font-family: var(--momoka-font-ui) !important;
          font-size: 15px !important;
          font-weight: 600 !important;
          line-height: 1.4 !important;
        }
        .inputLabel, .selectLabelText, .emby-textarea-labeltext,
        .emby-toggle-label > span:first-of-type, .checkboxLabel,
        .MuiInputLabel-root, .MuiFormLabel-root, .MuiFormControlLabel-label {
          font-family: var(--momoka-font-ui) !important;
          font-size: 15px !important;
          font-weight: 500 !important;
          line-height: 1.4 !important;
          color: var(--momoka-text) !important;
          text-shadow: none !important;
        }
        /* 标题箭头也带 secondaryText；图标必须保留网页自己的字形映射。 */
        .secondaryText:not(.md-icon):not(.material-icons),
        .fieldDescription, .listItemBodyText-secondary, .cardText-secondary,
        .toggleFieldDescription, .checkboxFieldDescription, .MuiFormHelperText-root,
        .MuiTypography-caption {
          font-family: var(--momoka-font-ui) !important;
          font-size: 13px !important;
          font-weight: 400 !important;
          line-height: 1.45 !important;
          color: var(--momoka-text-dim) !important;
          text-shadow: none !important;
        }
        /* 路径、地址、版本号、日志走等宽字：这是 Momoka 的仪表感，也是这几样东西最好读的样子。 */
        code, pre, kbd, samp, .localUrl, .wanUrl, .serverVersion, .listTotalRecordCount,
        .MuiTypography-root code {
          font-family: var(--momoka-font-data) !important;
          font-size: 12.5px !important;
          line-height: 1.5 !important;
          color: var(--momoka-text-dim) !important;
        }
        a, .button-link, .cardTextActionButton, .textActionButton {
          color: var(--momoka-accent) !important;
          text-shadow: none !important;
        }
        a:hover, .button-link:hover, .cardTextActionButton:hover, .textActionButton:hover {
          color: var(--momoka-accent-hover) !important;
        }

        /* ---- 3. 版式：与原生设置卡片落在同一条竖线上 ---- */
        /* 左 0（原生卡片就贴在这一列左沿）、右 20（滚动条独立安全带）、顶 12；页签固定时再加实测高度。 */
        .scrollSlider, .settingsContainer, .dashboardContainer, .configPage,
        .readOnlyContent, .content-primary {
          box-sizing: border-box !important;
          max-width: none !important;
          width: 100% !important;
          padding: 12px 20px 24px 0 !important;
        }
        /* 短页切长页时右侧卡片不要突然左移 10px。 */
        .scrollSlider { scrollbar-gutter: stable !important; }
        .view > .scrollSlider { padding: 12px 20px 24px 0 !important; }
        .view:not(.padded-top-page) > .scrollSlider,
        .scrollSlider.padded-top-page {
          padding-top: calc(12px + var(--momoka-page-tabs-height, 0px)) !important;
        }
        /* 内层包装不再重复留白，否则一页套三份边距。 */
        .scrollSlider .settingsContainer, .scrollSlider .dashboardContainer,
        .scrollSlider .configPage, .scrollSlider .readOnlyContent,
        .content-primary .settingsContainer, .content-primary .readOnlyContent {
          padding: 0 !important;
        }
        @media (max-width: 600px) {
          /* 窄窗时 SettingsLayout 自己已经留了 16px 左沿，这里不再双倍缩进。 */
          .scrollSlider, .settingsContainer, .dashboardContainer, .configPage,
          .readOnlyContent, .content-primary { padding-inline: 0 16px !important; }
          .scrollSlider .settingsContainer, .scrollSlider .dashboardContainer,
          .scrollSlider .configPage, .scrollSlider .readOnlyContent,
          .content-primary .settingsContainer, .content-primary .readOnlyContent { padding: 0 !important; }
        }

        /* ---- 4. 卡片：16 圆角、半透明卡片层、无阴影 ---- */
        /* .readOnlyContent 在设置页是**整页内容容器**，不是卡片：给它铺卡片层会在真卡片底下再垫
           一张大卡（截图里右半边整块 #2B2B2B 就是它）。只有作为 .fieldsets 一项出现时它才是卡片
           （Emby Premiere 那块）。 */
        fieldset:not(.MuiOutlinedInput-notchedOutline),
        .dashboardSection, .paperList, .readOnlyContent.fieldsets-item, .visualCardBox, .cardBox {
          background-color: var(--momoka-card-bg) !important;
          border: 1px solid var(--momoka-card-border) !important;
          border-radius: 16px !important;
          box-shadow: none !important;
          box-sizing: border-box !important;
          min-width: 0 !important;
        }
        fieldset:not(.MuiOutlinedInput-notchedOutline),
        .dashboardSection, .paperList, .readOnlyContent.fieldsets-item {
          padding: 20px 24px !important;
        }
        /* 媒体卡保留网页的布局原点：会话进度按海报高度绝对定位，额外内边距会压住时间。 */
        .cardBox { overflow: hidden !important; }
        .fieldsets { gap: 16px !important; min-width: 0 !important; }
        .dashboardSections { display: flex !important; flex-wrap: wrap !important; gap: 16px !important; }
        .dashboardSection { min-width: 0 !important; }
        .dashboardSection:not(:has(*)) { display: none !important; }
        fieldset:not(.MuiOutlinedInput-notchedOutline) {
          margin: 0 !important;
        }
        /* 网页顶栏是 fixed，正文默认紧贴它下沿；原生设置卡片与页头之间留 12，这里补同一条呼吸。 */
        .fieldsets > fieldset:first-of-type,
        .readOnlyContent > fieldset:first-of-type {
          margin-top: 12px !important;
        }
        fieldset:not(.MuiOutlinedInput-notchedOutline) > legend {
          position: static !important;
          float: left !important;
          width: 100% !important;
          max-width: 100% !important;
          margin: 0 0 16px !important;
          padding: 0 !important;
          white-space: normal !important;
          overflow-wrap: anywhere !important;
          font-family: var(--momoka-font-display) !important;
          font-size: 18px !important;
          line-height: 1.4 !important;
          font-weight: 600 !important;
          color: var(--momoka-text) !important;
        }
        fieldset:not(.MuiOutlinedInput-notchedOutline) > legend ~ * { clear: both; }
        .fieldset-fields { margin: 0 !important; }
        .fieldset-field, .selectContainer, .inputContainer, .toggleContainer, .checkboxContainer {
          margin: 0 0 16px !important;
        }
        .fieldset-fields > :last-child, .fieldset-field:last-child { margin-bottom: 0 !important; }
        .sectionTitleContainer { margin-bottom: 12px !important; }
        .sectionTitleTextButton, .sectionTitleTextButton-link { color: var(--momoka-text) !important; }
        .sectionTitleMoreIcon { color: var(--momoka-text-dim) !important; }

        /* ---- 5. 输入框、下拉、文本域 ---- */
        .emby-input, .emby-select, .emby-select-withcolor, .emby-textarea {
          box-sizing: border-box !important;
          width: 100% !important;
          height: 32px !important;
          min-height: 32px !important;
          padding: 0 12px !important;
          background-color: var(--momoka-control-fill) !important;
          color: var(--momoka-text) !important;
          border: 1px solid var(--momoka-control-stroke) !important;
          border-radius: 10px !important;
          box-shadow: none !important;
          font-family: inherit !important;
          font-size: 14px !important;
          font-weight: 400 !important;
          transition: background-color 120ms ease, border-color 120ms ease;
        }
        .emby-select, .emby-select-withcolor {
          appearance: none !important;
          -webkit-appearance: none !important;
          padding-right: 32px !important;
          cursor: pointer !important;
          /* 一条细折线箭头，颜色跟着 currentColor，深浅两套都对。 */
          background-image:
            linear-gradient(45deg, transparent 50%, currentColor 50%),
            linear-gradient(135deg, currentColor 50%, transparent 50%) !important;
          background-position: calc(100% - 17px) center, calc(100% - 12px) center !important;
          background-size: 5px 5px, 5px 5px !important;
          background-repeat: no-repeat !important;
        }
        .selectArrowContainer { display: none !important; }
        .emby-textarea {
          height: auto !important;
          min-height: 96px !important;
          padding: 8px 12px !important;
          line-height: 1.45 !important;
        }
        .emby-input:hover:not(:disabled):not(:focus),
        .emby-select:hover:not(:disabled):not(:focus),
        .emby-textarea:hover:not(:disabled):not(:focus) {
          background-color: var(--momoka-control-fill-hover) !important;
          border-color: var(--momoka-control-stroke-hover) !important;
        }
        .emby-select:active:not(:disabled) {
          background-color: var(--momoka-control-fill-pressed) !important;
        }
        /* 文本聚焦走中性 1px 强边线，不包强调色粗框（与原生 InputControlTheme 同一档）。 */
        .emby-input:focus, .emby-select:focus, .emby-select-withcolor:focus, .emby-textarea:focus {
          background-color: var(--momoka-window) !important;
          border-color: var(--momoka-border-strong) !important;
          box-shadow: none !important;
          outline: none !important;
        }
        .emby-input:disabled, .emby-select:disabled, .emby-textarea:disabled,
        .emby-input[readonly], .emby-textarea[readonly] {
          background-color: var(--momoka-control-fill-disabled) !important;
          border-color: var(--momoka-control-stroke) !important;
          color: var(--momoka-text-faint) !important;
          cursor: not-allowed !important;
          opacity: 1 !important;
        }
        .emby-input::placeholder, .emby-textarea::placeholder { color: var(--momoka-text-faint) !important; }
        .emby-select option, .emby-select-withcolor option {
          background-color: var(--momoka-flyout-bg) !important;
          color: var(--momoka-text) !important;
        }
        .emby-select-wrapper { height: 32px !important; }
        .inputLabel, .selectLabelText, .emby-textarea-labeltext {
          display: block !important;
          margin-bottom: 6px !important;
        }
        .fieldDescription { margin-top: 6px !important; }

        /* ---- 6. 开关：WinUI 的 40×20 胶囊 ---- */
        .toggleSwitch {
          position: relative !important;
          width: 40px !important;
          height: 20px !important;
          box-sizing: border-box !important;
          border-radius: 10px !important;
          background-color: var(--momoka-control-fill) !important;
          border: 1px solid var(--momoka-border-strong) !important;
          transition: background-color 120ms ease, border-color 120ms ease;
        }
        .toggleSwitch::before {
          content: "" !important;
          position: absolute !important;
          top: 50% !important;
          width: 12px !important;
          height: 12px !important;
          margin: 0 !important;
          left: 3px !important;
          inset-inline-start: 3px !important;
          transform: translateY(-50%) !important;
          border-radius: 50% !important;
          background-color: var(--momoka-text-dim) !important;
          box-shadow: none !important;
          transition: left 140ms ease, width 120ms ease, height 120ms ease,
            background-color 120ms ease, transform 120ms ease;
        }
        .emby-toggle:hover ~ .toggleSwitch {
          background-color: var(--momoka-control-fill-hover) !important;
        }
        .emby-toggle:hover ~ .toggleSwitch::before {
          width: 14px !important;
          height: 14px !important;
          left: 2px !important;
          inset-inline-start: 2px !important;
          background-color: var(--momoka-text) !important;
        }
        .emby-toggle:active ~ .toggleSwitch::before {
          width: 17px !important;
          height: 14px !important;
        }
        .emby-toggle:checked ~ .toggleSwitch {
          background-color: var(--momoka-accent) !important;
          border-color: var(--momoka-accent) !important;
        }
        .emby-toggle:checked:hover ~ .toggleSwitch { background-color: var(--momoka-accent-hover) !important; }
        .emby-toggle:checked:active ~ .toggleSwitch { background-color: var(--momoka-accent-pressed) !important; }
        .emby-toggle:checked ~ .toggleSwitch::before {
          left: calc(100% - 15px) !important;
          inset-inline-start: calc(100% - 15px) !important;
          background-color: var(--momoka-on-accent) !important;
        }
        .emby-toggle:checked:hover ~ .toggleSwitch::before {
          left: calc(100% - 16px) !important;
          inset-inline-start: calc(100% - 16px) !important;
        }
        .emby-toggle:checked:active ~ .toggleSwitch::before {
          width: 17px !important;
          left: calc(100% - 19px) !important;
          inset-inline-start: calc(100% - 19px) !important;
        }
        .emby-toggle:disabled ~ .toggleSwitch {
          background-color: var(--momoka-control-fill-disabled) !important;
          border-color: var(--momoka-control-stroke) !important;
        }
        .emby-toggle:disabled ~ .toggleSwitch::before { background-color: var(--momoka-text-faint) !important; }
        .emby-toggle-label > span:first-of-type { display: inline !important; margin-bottom: 0 !important; }

        /* ---- 7. 复选框 ---- */
        .emby-checkbox + .checkboxLabel::before {
          width: 20px !important;
          height: 20px !important;
          margin-top: 0 !important;
          border: 1px solid var(--momoka-border-strong) !important;
          border-radius: 4px !important;
          background-color: var(--momoka-control-fill) !important;
          box-sizing: border-box !important;
          transition: background-color 120ms ease, border-color 120ms ease;
        }
        .emby-checkbox + .checkboxLabel:hover::before {
          background-color: var(--momoka-control-fill-hover) !important;
          border-color: var(--momoka-text-dim) !important;
        }
        .emby-checkbox:checked + .checkboxLabel::before {
          background-color: var(--momoka-accent) !important;
          border-color: var(--momoka-accent) !important;
        }
        .emby-checkbox:checked + .checkboxLabel:hover::before {
          background-color: var(--momoka-accent-hover) !important;
          border-color: var(--momoka-accent-hover) !important;
        }
        .emby-checkbox:checked + .checkboxLabel::after {
          color: var(--momoka-on-accent) !important;
          top: 12px !important;
          left: 5px !important;
          height: 4px !important;
          width: 10px !important;
          border-left-width: 2px !important;
          border-bottom-width: 2px !important;
        }
        .checkboxLabel::after {
          left: 5px !important;
          inset-inline-start: 5px !important;
        }
        .emby-checkbox:disabled + .checkboxLabel::before {
          background-color: var(--momoka-control-fill-disabled) !important;
          border-color: var(--momoka-control-stroke) !important;
        }
        .checkboxOutline {
          border-color: var(--momoka-border-strong) !important;
          background-color: var(--momoka-control-fill) !important;
          border-radius: 4px !important;
        }
        .emby-checkbox:checked + span + .checkboxOutline {
          border-color: var(--momoka-accent) !important;
          background-color: var(--momoka-accent) !important;
        }
        .checkboxLabel { color: var(--momoka-text) !important; }

        /* ---- 8. 按钮与链接 ---- */
        .emby-button:not(.md-icon):not(.material-icons) { font-family: inherit !important; }
        .emby-button {
          text-transform: none !important;
          letter-spacing: 0 !important;
          transition: background-color 120ms ease, border-color 120ms ease, color 120ms ease;
        }
        .button-submit, .raised.submit {
          align-items: center !important;
          justify-content: center !important;
          box-sizing: border-box !important;
          height: 32px !important;
          min-height: 32px !important;
          padding: 0 16px !important;
          border: 1px solid var(--momoka-accent) !important;
          border-radius: 4px !important;
          background-color: var(--momoka-accent) !important;
          color: var(--momoka-on-accent) !important;
          font-size: 14px !important;
          font-weight: 600 !important;
          box-shadow: none !important;
        }
        .button-submit:hover, .raised.submit:hover {
          background-color: var(--momoka-accent-hover) !important;
          border-color: var(--momoka-accent-hover) !important;
        }
        .button-submit:active, .raised.submit:active {
          background-color: var(--momoka-accent-pressed) !important;
          border-color: var(--momoka-accent-pressed) !important;
        }
        .button-submit:disabled, .raised.submit:disabled {
          background-color: var(--momoka-control-fill-disabled) !important;
          border-color: var(--momoka-control-stroke) !important;
          color: var(--momoka-text-faint) !important;
        }
        .button-submit .md-icon, .raised.submit .md-icon,
        .button-submit .material-icons, .raised.submit .material-icons {
          color: var(--momoka-on-accent) !important;
          margin: 0 6px 0 0 !important;
        }
        .raised, .fab, .emby-button.block {
          box-sizing: border-box !important;
          height: 32px !important;
          min-height: 32px !important;
          padding: 0 12px !important;
          border: 1px solid var(--momoka-control-stroke) !important;
          border-radius: 4px !important;
          background-color: var(--momoka-control-fill) !important;
          color: var(--momoka-text) !important;
          font-size: 14px !important;
          font-weight: 400 !important;
          box-shadow: none !important;
        }
        .raised:hover, .fab:hover, .emby-button.block:hover {
          background-color: var(--momoka-control-fill-hover) !important;
          border-color: var(--momoka-control-stroke-hover) !important;
        }
        .raised:active, .fab:active, .emby-button.block:active {
          background-color: var(--momoka-control-fill-pressed) !important;
        }
        .raised:disabled, .fab:disabled, .emby-button.block:disabled {
          background-color: var(--momoka-control-fill-disabled) !important;
          color: var(--momoka-text-faint) !important;
        }
        .fab, .fab-mini {
          width: 32px !important;
          min-width: 32px !important;
          padding: 0 !important;
        }
        .button-submit.block {
          width: auto !important;
          min-width: 88px !important;
          margin-left: auto !important;
        }
        form.dashboardGeneralForm > div:last-child {
          display: flex !important;
          justify-content: flex-end !important;
        }
        /* 主按钮放在 .raised 之后再说一遍：网页里「连接帮助」同时带着 raised 类。 */
        .button-submit, .button-submit.block, .raised.submit {
          background-color: var(--momoka-accent) !important;
          border-color: var(--momoka-accent) !important;
          color: var(--momoka-on-accent) !important;
          font-weight: 600 !important;
        }
        .button-submit:hover, .button-submit.block:hover, .raised.submit:hover {
          background-color: var(--momoka-accent-hover) !important;
          border-color: var(--momoka-accent-hover) !important;
        }
        .button-submit:active, .button-submit.block:active, .raised.submit:active {
          background-color: var(--momoka-accent-pressed) !important;
          border-color: var(--momoka-accent-pressed) !important;
        }
        .button-link, .textActionButton, .cardTextActionButton {
          background: transparent !important;
          border: 0 !important;
          box-shadow: none !important;
          padding: 0 !important;
          height: auto !important;
          min-height: 0 !important;
          font-weight: 400 !important;
        }
        /* 危险动作：删除类按钮不抢主按钮的强调色，改用危险色描边。 */
        .button-delete, .btnDelete, .MuiButton-outlinedError {
          background-color: transparent !important;
          border: 1px solid var(--momoka-danger) !important;
          color: var(--momoka-danger) !important;
        }
        .button-delete:hover, .btnDelete:hover, .MuiButton-outlinedError:hover {
          background-color: var(--momoka-overlay-hover) !important;
        }
        .button-delete:active, .btnDelete:active, .MuiButton-outlinedError:active {
          background-color: var(--momoka-overlay-pressed) !important;
        }
        .paper-icon-button-light, .MuiIconButton-root {
          box-sizing: border-box !important;
          border-radius: 4px !important;
          color: var(--momoka-text-dim) !important;
          transition: background-color 120ms ease, color 120ms ease;
        }
        .paper-icon-button-light:hover, .MuiIconButton-root:hover {
          background-color: var(--momoka-overlay-hover) !important;
          color: var(--momoka-text) !important;
        }
        .paper-icon-button-light:active, .MuiIconButton-root:active {
          background-color: var(--momoka-overlay-pressed) !important;
        }
        /* 网页的水波纹一眼就是网页：WinUI 的反馈是即时变色，不是扩散的圆。 */
        .MuiTouchRipple-root { display: none !important; }

        /* ---- 9. 页内页签 ---- */
        /* 顶栏是 fixed：铺上窗口色，滚动时内容从下面过而不会压在标题上；静止时与画布同色，看不出是一条带。
           网页自己那层渐变（.skinHeader-withBackground）在深色画布上就是一条脏影，一并去掉。
           只改底色，不整段隐藏 —— 顶栏里的返回、标题与帮助都还要用。 */
        .skinHeader {
          background-color: var(--momoka-window) !important;
          background-image: none !important;
          backdrop-filter: none !important;
        }
        .skinHeader-withBackground {
          background-color: var(--momoka-window) !important;
          background-image: none !important;
        }
        /* 顶栏那一行自己的左右留白：左缘归 0 与正文卡片对齐，右侧留 20 给滚动条车道。 */
        .skinHeader .headerTop, .skinHeader.headerTop {
          padding-left: 0 !important;
          padding-right: 20px !important;
        }
        .skinHeader .tabs-viewmenubar {
          font-size: 14px !important;
          padding: 4px 20px 4px 0 !important;
          border-radius: 0 !important;
          background: transparent !important;
          backdrop-filter: none !important;
          max-width: 100% !important;
          box-sizing: border-box !important;
        }
        .skinHeader .main-tab-button {
          position: relative !important;
          min-height: 36px !important;
          height: auto !important;
          padding: 0 12px !important;
          color: var(--momoka-text-dim) !important;
          font-weight: 500 !important;
          border-radius: 4px !important;
        }
        .skinHeader .main-tab-button:hover { background-color: var(--momoka-overlay-hover) !important; }
        /* 选中项改成底部一条 2px 圆角指示条，替代原来那块大灰底（同 WinUI 顶部导航）。 */
        .skinHeader .emby-tab-button-active {
          color: var(--momoka-text) !important;
          font-weight: 600 !important;
          border-bottom-color: transparent !important;
        }
        .skinHeader .emby-tab-button-active::after {
          content: "" !important;
          position: absolute !important;
          left: 12px !important;
          right: 12px !important;
          bottom: 0 !important;
          height: 2px !important;
          border-radius: 2px !important;
          background-color: var(--momoka-accent) !important;
        }
        .skinHeader .emby-tabs-selected-background { background: transparent !important; }
        .skinHeader .emby-tabs-focus-background { background: var(--momoka-overlay-hover) !important; }
        .emby-tab-button { color: var(--momoka-text-dim) !important; }
        .emby-tab-button:hover { color: var(--momoka-text) !important; }
        .emby-tab-button-active { color: var(--momoka-text) !important; }

        /* ---- 10. 列表与行 ---- */
        .listItem { border-bottom: 1px solid var(--momoka-control-stroke) !important; }
        .listItem:last-child { border-bottom: 0 !important; }
        .listItem-content, .listItem-content-bg {
          background: transparent !important;
          border: 0 !important;
          border-radius: 8px !important;
        }
        /* 悬停与焦点照网页自己那组几何铺：网页给 .listItem-content::before 的是
           top:0／bottom:0 加 left/right:-.6em（值取自内嵌控制台缓存到的主题样式表）—— 只在行内左右
           各外扩 .6em，上下贴着行。它另给 .listItem-content-bg::before 铺正文色 20%，那层是四周外扩的，
           会越过行界压住上下两行（用户令 2026-12-10「去掉重叠的白色卡片」）。这里统一取前者的几何，
           底色铺在这个伪元素上，行内盒子自己不再着色 —— 只染盒子的话卡片左右各少 .6em，左边比网页窄
           一截（用户令 2026-12-10「这卡片左边的范围不对，参考网页端修改」）。
           网页那两层（悬停正文色 20%、焦点 --focus-background-* 白板）仍然一并收掉。 */
        .listItem-hoverable:hover .listItem-content::before,
        .listItem-hoverable:hover .listItem-content-bg::before,
        .listItem:focus-visible .listItem-content::before,
        .listItem:focus-visible .listItem-content-bg::before,
        .listItem-tv:focus .listItem-content::before,
        .listItem-tv:focus .listItem-content-bg::before {
          content: "" !important;
          position: absolute !important;
          top: 0 !important;
          bottom: 0 !important;
          left: -.6em !important;
          right: -.6em !important;
          border: 0 !important;
          border-radius: .6em !important;
          background-color: var(--momoka-overlay-hover) !important;
          box-shadow: none !important;
          z-index: -1 !important;
        }
        .listItem:focus-visible .listItem-content::before,
        .listItem:focus-visible .listItem-content-bg::before,
        .listItem-tv:focus .listItem-content::before,
        .listItem-tv:focus .listItem-content-bg::before {
          background-color: var(--momoka-overlay-pressed) !important;
        }
        /* 行内盒子本身保持透明，否则网页那条 !important 的焦点底色会把白板又铺回来。 */
        .listItem-hoverable:hover .listItem-content,
        .listItem-hoverable:hover .listItem-content-bg,
        .listItem:focus-visible .listItem-content,
        .listItem:focus-visible .listItem-content-bg,
        .listItem-tv:focus .listItem-content,
        .listItem-tv:focus .listItem-content-bg {
          background-color: transparent !important;
          box-shadow: none !important;
        }
        .listItem-hoverable:hover .listItem-content-bg::after,
        .listItem:focus-visible .listItem-content-bg::after,
        .listItem-tv:focus .listItem-content-bg::after {
          background-color: transparent !important;
          box-shadow: none !important;
        }
        .listItemImageContainer, .defaultCardBackground {
          background-color: var(--momoka-surface-alt) !important;
          background-image: none !important;
        }
        .listItemIcon, .cardImageIcon { color: var(--momoka-text-dim) !important; }
        .listItemBodyText { color: var(--momoka-text) !important; text-shadow: none !important; }
        .itemsViewSettingsContainer {
          justify-content: flex-start !important;
          gap: 8px !important;
          padding: 0 0 16px !important;
        }
        .itemsContainer { justify-content: flex-start !important; }
        .cardContent, .cardContent-button, .cardContent-background,
        .cardImageContainer, .defaultCardBackground {
          border-radius: 16px !important;
          box-shadow: none !important;
          background-color: var(--momoka-surface-alt) !important;
          background-image: none !important;
        }
        .cardText, .cardText-first { color: var(--momoka-text) !important; text-shadow: none !important; }
        .cardTextActionButton { color: var(--momoka-text) !important; font-weight: 600 !important; }
        .cardTextActionButton:hover { color: var(--momoka-accent) !important; }
        .cardText-secondary { color: var(--momoka-text-dim) !important; }
        .cardOverlayButton-fab {
          width: 28px !important;
          height: 28px !important;
          min-height: 28px !important;
          border-radius: 4px !important;
          background-color: var(--momoka-surface-elevated) !important;
          border: 1px solid var(--momoka-border) !important;
        }

        /* ---- 11. 信息条、进度与滑块 ---- */
        /* 信息条不套卡片（用户令 2026-12-10「参考网页去掉卡片」）：网页给 .infoBanner 铺的是
           --card-background，在 paperList 里就是容器自己的面色，所以它读起来是「卡片里的一段字」；
           Momoka 再给它一层 --momoka-card-bg 加一道描边，等于卡片里又嵌一张卡。底色、描边、圆角全撤，
           内容（版本号、端口、两个访问地址、连接帮助按钮）一个不删，语义留在图标上。
           警告条仍走警告色 —— 它是「有事要处理」，不是信息。 */
        .infoBanner, .betaInfoBanner {
          background-color: transparent !important;
          border: 0 !important;
          border-radius: 0 !important;
          color: var(--momoka-text) !important;
          box-shadow: none !important;
        }
        .warningBanner {
          background-color: var(--momoka-warning-soft) !important;
          border: 1px solid var(--momoka-control-stroke) !important;
          border-radius: 8px !important;
          color: var(--momoka-text) !important;
          box-shadow: none !important;
        }
        .infoBannerIcon { color: var(--momoka-info) !important; }
        .warningBannerIcon { color: var(--momoka-warning) !important; }
        .serverUpToDateCheckIcon { color: var(--momoka-accent) !important; }
        .itemProgressBar, progress {
          height: 4px !important;
          border: 0 !important;
          border-radius: 2px !important;
          background-color: var(--momoka-control-stroke) !important;
          overflow: hidden !important;
        }
        .itemProgressBarForeground, progress::-webkit-progress-value {
          background-color: var(--momoka-accent) !important;
          border-radius: 2px !important;
        }
        progress::-webkit-progress-bar { background-color: var(--momoka-control-stroke) !important; }
        .emby-slider {
          height: 4px !important;
          border-radius: 2px !important;
          background-color: var(--momoka-control-stroke) !important;
        }
        .emby-slider::-webkit-slider-thumb {
          width: 16px !important;
          height: 16px !important;
          border-radius: 50% !important;
          background-color: var(--momoka-accent) !important;
          border: 3px solid var(--momoka-flyout-bg) !important;
          box-shadow: none !important;
        }
        .emby-slider-background, .emby-slider-background-upper {
          background-color: var(--momoka-accent) !important;
          border-radius: 2px !important;
        }
        /* 网页自己的加载环：统一成强调色，别再转出一圈多色 Material 动画。 */
        .docspinner, .mdl-spinner, .MuiCircularProgress-root, .MuiCircularProgress-circle {
          color: var(--momoka-accent) !important;
        }
        .docspinner, .mdl-spinner {
          border-color: var(--momoka-control-stroke) !important;
          border-top-color: var(--momoka-accent) !important;
        }

        /* ---- 12. 弹窗与飞出菜单：实心面色，圆角与原生一致 ---- */
        .dialog, .actionSheet, .MuiDialog-paper, .MuiMenu-paper, .MuiPopover-paper,
        .MuiAutocomplete-paper {
          background-color: var(--momoka-flyout-bg) !important;
          border: 1px solid var(--momoka-border) !important;
          box-shadow: 0 16px 40px rgba(0, 0, 0, 0.36) !important;
        }
        .dialog, .MuiDialog-paper { border-radius: 16px !important; }
        .actionSheet, .MuiMenu-paper, .MuiPopover-paper, .MuiAutocomplete-paper {
          border-radius: 8px !important;
        }
        .dialogBackdropOpened, .MuiModal-backdrop { background-color: var(--momoka-scrim) !important; }
        .actionSheetMenuItem, .MuiMenuItem-root {
          min-height: 36px !important;
          border-radius: 4px !important;
          padding: 0 12px !important;
          margin: 4px !important;
          color: var(--momoka-text) !important;
        }
        .actionSheetMenuItem:hover, .MuiMenuItem-root:hover {
          background-color: var(--momoka-overlay-hover) !important;
        }
        .actionSheetMenuItem:active, .MuiMenuItem-root:active {
          background-color: var(--momoka-overlay-pressed) !important;
        }
        /* 轻提示条：实心面色，和弹窗同一档。 */
        .toast {
          background-color: var(--momoka-flyout-bg) !important;
          border: 1px solid var(--momoka-border) !important;
          border-radius: 8px !important;
          color: var(--momoka-text) !important;
          box-shadow: 0 8px 24px rgba(0, 0, 0, 0.32) !important;
        }

        /* ---- 13. 滚动条：静止 2px 胶囊、悬停展开 ---- */
        /* 网页端给 :root 写了 scrollbar-color（主题字色 45%）。Chromium 一旦看到这个标准属性，就整段
           忽略 ::-webkit-scrollbar，滚动条退回 15px 经典样式 —— 带上下箭头、右侧一条灰槽（截图里那根
           就是）。复位成 auto 之后下面这套胶囊才生效；网页自己声明 none 的隐藏滚动区不受影响。 */
        html {
          scrollbar-color: auto !important;
          scrollbar-width: auto !important;
        }
        ::-webkit-scrollbar { width: 10px !important; height: 10px !important; background: transparent !important; }
        ::-webkit-scrollbar-track { background: transparent !important; }
        ::-webkit-scrollbar-thumb {
          background-color: var(--momoka-scroll-thumb) !important;
          border: 4px solid transparent !important;
          background-clip: padding-box !important;
          border-radius: 999px !important;
          min-height: 36px;
        }
        ::-webkit-scrollbar-thumb:hover {
          background-color: var(--momoka-scroll-thumb-hover) !important;
          border-width: 2px !important;
        }
        ::-webkit-scrollbar-thumb:active {
          background-color: var(--momoka-scroll-thumb-active) !important;
          border-width: 2px !important;
        }
        ::-webkit-scrollbar-button { display: none !important; width: 0 !important; height: 0 !important; }
        ::-webkit-scrollbar-corner { background: transparent !important; }
        ::selection { background-color: var(--momoka-accent) !important; color: var(--momoka-on-accent) !important; }

        /* ---- 14. 去网页化：选择、拖拽、焦点与过滚 ---- */
        /* 双击标题或按钮不该整片泛蓝；正文、日志、表格与输入框照常可选、可复制。 */
        body { user-select: none; -webkit-user-select: none; }
        input, textarea, [contenteditable], code, pre, kbd, p, li, td, th,
        .fieldDescription, .listItemBodyText, .serverVersion, .readOnlyContent {
          user-select: text; -webkit-user-select: text;
        }
        img, a, button { -webkit-user-drag: none; }
        * { -webkit-tap-highlight-color: transparent; }
        html, body, .scrollSlider { overscroll-behavior: none; }
        /* 键盘焦点环只在 :focus-visible 上出现，鼠标点过不留突兀轮廓。 */
        button:focus-visible, a:focus-visible, select:focus-visible,
        [role="tab"]:focus-visible, .emby-toggle:focus-visible + .toggleSwitch,
        .emby-checkbox:focus-visible + .checkboxLabel::before {
          outline: 2px solid var(--momoka-accent) !important;
          outline-offset: 2px !important;
        }

        /* ---- 15. 固定页签栏：顶部融入画布，滚起来才上遮罩 ---- */
        [data-momoka-tabs-header][data-momoka-page-tabs] {
          background-color: transparent !important;
          border-bottom: 1px solid transparent !important;
          transition: background-color 140ms ease, border-color 140ms ease;
        }
        html[data-momoka-scrolled] [data-momoka-tabs-header][data-momoka-page-tabs] {
          background-color: var(--momoka-header-scrim) !important;
          backdrop-filter: blur(20px) !important;
          border-bottom: 1px solid var(--momoka-control-stroke) !important;
        }

        /* ---- 16. 高对比与减动效：跟系统设置走，不自己发明一套 ---- */
        @media (forced-colors: active) {
          fieldset:not(.MuiOutlinedInput-notchedOutline),
          .dashboardSection, .paperList, .readOnlyContent.fieldsets-item, .visualCardBox, .cardBox,
          .dialog, .actionSheet, .MuiDialog-paper, .MuiMenu-paper, .MuiPopover-paper {
            border: 1px solid CanvasText !important;
            background-color: Canvas !important;
            box-shadow: none !important;
          }
          .emby-input, .emby-select, .emby-select-withcolor, .emby-textarea {
            border: 1px solid CanvasText !important;
            background-color: Field !important;
            color: FieldText !important;
          }
          a, .button-link { color: LinkText !important; }
          button:focus-visible, a:focus-visible, select:focus-visible, [role="tab"]:focus-visible {
            outline: 2px solid Highlight !important;
          }
          .emby-input:disabled, .emby-select:disabled, .emby-textarea:disabled {
            color: GrayText !important;
            border-color: GrayText !important;
          }
        }
        @media (prefers-reduced-motion: reduce) {
          /* 只关过渡，不关动画：加载指示器本身就是「还在转」这条信息，停下来的圈比转着的更糟。 */
          *, *::before, *::after { transition: none !important; }
          html { scroll-behavior: auto !important; }
        }
        """;

    /// <summary>
    /// 把变量表、共用基座与产品自己的规则装成一段文档开始脚本。
    /// <para>
    /// 三件事都在这里：写变量、插样式、保活。保活是其中唯一不那么显然的一处 —— 网页的主题样式表是启动后
    /// 动态插进 <c>&lt;head&gt;</c> 的，谁最后谁赢，所以我们的那张表必须一直是它的最后一个孩子；空闲时
    /// 它不动，不会每帧重写。
    /// </para>
    /// </summary>
    internal static string SkinScript(WebConsoleSkinOptions options, string styleId, string productCss)
    {
        var variablesJson = JsonSerializer.Serialize(SkinVariables(options));
        var cssLiteral = JsonSerializer.Serialize(BaseSkinCss + "\n" + productCss);
        var idLiteral = JsonSerializer.Serialize(styleId);
        var readyLiteral = JsonSerializer.Serialize(ContentReadyMessage);

        return $$"""
            (function () {
              try {
                var vars = {{variablesJson}};
                var css = {{cssLiteral}};
                var id = {{idLiteral}};
                var readyMessage = {{readyLiteral}};
                var varsSet = false;
                var skinApplied = false;

                function paint() {
                  skinApplied = false;
                  try {
                    var root = document.documentElement;
                    if (!root) return false;
                    // 只写一次；换主题走宿主单独发来的变量更新脚本，不能在这里被旧值盖回去。
                    if (!varsSet && !window.__momokaSkinVarsLocked) {
                      for (var name in vars) root.style.setProperty(name, vars[name], "important");
                      varsSet = true;
                    }
                    var style = document.getElementById(id);
                    if (!style) {
                      style = document.createElement("style");
                      style.id = id;
                      style.textContent = css;
                    }
                    var head = document.head || root;
                    if (style.parentNode !== head || head.lastElementChild !== style) head.appendChild(style);
                    if (style.parentNode !== head || head.lastElementChild !== style
                        || style.textContent !== css || !style.sheet || style.sheet.cssRules.length === 0) return false;
                    skinApplied = true;
                    return true;
                  } catch (e) {
                    // 一次没赶上不要紧，后面还有 DOMContentLoaded 与定时器。
                    return false;
                  }
                }

                // 就绪信号：皮肤样式已安装生效、启动屏已经不在、正文有内容，才告诉宿主可以显形。
                function ready() {
                  if (window.__momokaReady || !skinApplied) return;
                  try {
                    if (!document.body) return;
                    var splash = document.querySelector(".appSplash, #appSplash, .splashLogo, #splashScreen");
                    if (splash && splash.getClientRects().length > 0) {
                      var look = getComputedStyle(splash);
                      if (look.display !== "none" && look.visibility !== "hidden") return;
                    }
                    var main = document.querySelector(
                      ".view:not(.hide) .scrollSlider, .content-primary, .settingsContainer, .dashboardContainer, main");
                    if (!main) return;
                    if ((main.innerText || "").replace(/\s+/g, "").length < 2) return;
                    window.__momokaReady = true;
                    if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(readyMessage);
                  } catch (e) {
                    // 没报成就让宿主按超时兜底，不该把控制台变成白屏。
                  }
                }

                function settle() {
                  paint();
                  requestAnimationFrame(function () { paint(); ready(); });
                }

                settle();
                document.addEventListener("DOMContentLoaded", settle, { once: true });
                window.addEventListener("load", settle, { once: true });
                setTimeout(settle, 300);
                setTimeout(settle, 1200);
                setTimeout(settle, 2500);
                setTimeout(ready, 600);
                setTimeout(ready, 1500);

                try {
                  var frame = 0;
                  var observer = new MutationObserver(function () {
                    if (frame) return;
                    frame = requestAnimationFrame(function () { frame = 0; paint(); ready(); });
                  });
                  if (document.head) observer.observe(document.head, { childList: true });
                  else document.addEventListener("DOMContentLoaded", function () {
                    if (document.head) observer.observe(document.head, { childList: true });
                  }, { once: true });
                } catch (e) {
                  // 没有 MutationObserver 时还有上面那几个定时器。
                }
              } catch (e) {
                // 皮肤没套上不该把控制台变成白屏。
              }
            })();
            """;
    }

    /// <summary>
    /// 换主题时只换 CSS 变量，不重载网页：正在填的表单、滚动位置和已打开的弹窗都留着。
    /// 与 <see cref="SkinScript"/> 里的第一次写入互斥，谁先写谁说了算。
    /// </summary>
    public static string UpdateSkinVariablesScript(WebConsoleSkinOptions options)
    {
        var variablesJson = JsonSerializer.Serialize(SkinVariables(options));
        return $$"""
            (function () {
              try {
                var vars = {{variablesJson}};
                var root = document.documentElement;
                if (!root) return false;
                for (var name in vars) root.style.setProperty(name, vars[name], "important");
                window.__momokaSkinVarsLocked = true;
                return true;
              } catch (e) {
                return false;
              }
            })();
            """;
    }
}
