using Momoka.Theming;

namespace Momoka.Emby;

public static partial class EmbyWebConsole
{
    /// <summary>
    /// Jellyfin Web 的原生外观。共用基座见 <see cref="EmbyWebConsole.BaseSkinCss"/>，这一段只补
    /// React／MUI 与旧版 jQuery 表单自己的结构 —— 两家的类名和主题机制不一样，混在一起只会互相盖错。
    /// <para>
    /// 只改这个 WebView 里的 CSS，不写服务器主题，也不改用户其他设备上的 Jellyfin。React 外壳的
    /// 全局导航与抽屉由 Momoka 设置页替代，页签宿主由共用规则判断；内容页自己的标题、标签页、
    /// 保存按钮都留着，网页的交互不变。
    /// </para>
    /// </summary>
    public static string JellyfinNativeSkinScript(UiPalette palette) =>
        JellyfinNativeSkinScript(WebConsoleSkinOptions.FromPalette(palette));

    /// <summary>
    /// 同上，但把深浅、透明效果与画布是否透出底材一并交给皮肤。
    /// </summary>
    public static string JellyfinNativeSkinScript(WebConsoleSkinOptions options) =>
        SkinScript(options, "momoka-jellyfin", JellyfinCss);

    /// <summary>
    /// Jellyfin 自己的那一半：React 外壳的抽屉与顶栏让位、MUI 的输入/开关/按钮/表格，以及旧版设置页
    /// 的 <c>verticalSection</c> 分组。
    /// </summary>
    private const string JellyfinCss = """
        /* ---- Jellyfin：抽屉与顶栏让位（左栏由 Momoka 画） ---- */
        .mainDrawer, .drawer-backdrop,
        .btnOpenNavDrawer, .btnToggleNavDrawer, .btnPinNavDrawer {
          display: none !important;
        }
        body.dashboardDocument .MuiDrawer-root,
        body.dashboardDocument .MuiDrawer-root .MuiBackdrop-root,
        body.dashboardDocument .MuiDrawer-root .MuiDrawer-paper {
          display: none !important;
        }
        body.dashboardDocument [data-momoka-tabs-header='mui'] {
          width: 100% !important;
          margin-left: 0 !important;
        }
        body.dashboardDocument main {
          width: 100% !important;
          margin-left: 0 !important;
          padding-top: var(--momoka-page-tabs-height, 0px) !important;
          /* 短页切长页时右侧内容不要突然左移一个滚动条的宽度。 */
          scrollbar-gutter: stable !important;
        }
        /* AppBody 的旧路由视图是绝对定位，main 的 padding 推不开它；用同一实测偏移。 */
        body.dashboardDocument .mainAnimatedPage {
          top: var(--momoka-page-tabs-height, 0px) !important;
        }
        /* React main 或旧 mainAnimatedPage 已经让过页签，嵌套表单不要再留一份。 */
        body.dashboardDocument main .padded-top-page { padding-top: 0 !important; }
        body.dashboardDocument main .view > .scrollSlider,
        body.dashboardDocument main .content-primary { padding-top: 12px !important; }

        /* ---- Jellyfin：旧版设置页按 verticalSection 分组，有控件的分组各成一张卡片 ---- */
        form.dashboardGeneralForm > .verticalSection:has(.inputContainer),
        form.dashboardGeneralForm > .verticalSection:has(.selectContainer),
        form.dashboardGeneralForm > .verticalSection:has(.checkboxContainer) {
          background-color: var(--momoka-card-bg) !important;
          border: 1px solid var(--momoka-card-border) !important;
          border-radius: 16px !important;
          padding: 20px 24px !important;
          margin: 0 0 16px !important;
          box-sizing: border-box !important;
        }
        form.dashboardGeneralForm .sectionTitleContainer { margin-bottom: 12px !important; }
        .verticalSection:last-child { margin-bottom: 0 !important; }

        /* ---- Jellyfin：MUI 的 Paper 是页面级卡片，弹窗/菜单/顶栏各有自己的规则 ---- */
        .MuiPaper-root:not(.MuiAppBar-root):not(.MuiDialog-paper):not(.MuiMenu-paper):not(.MuiPopover-paper):not(.MuiTooltip-tooltip):not(.MuiSnackbar-root) {
          background-color: var(--momoka-card-bg) !important;
          color: var(--momoka-text) !important;
          border: 1px solid var(--momoka-card-border) !important;
          border-radius: 16px !important;
          box-shadow: none !important;
        }

        /* ---- Jellyfin：MUI 输入框只留一层边框，label 走外置静态标签 ---- */
        .MuiInputBase-root, .MuiOutlinedInput-root {
          box-sizing: border-box !important;
          width: 100% !important;
          min-height: 32px !important;
          padding: 0 12px !important;
          background-color: var(--momoka-control-fill) !important;
          color: var(--momoka-text) !important;
          border: 1px solid var(--momoka-control-stroke) !important;
          border-radius: 10px !important;
          box-shadow: none !important;
          font-family: inherit !important;
          font-size: 14px !important;
          transition: background-color 120ms ease, border-color 120ms ease;
        }
        /* Material 的缺口线：外层已经画了圆角边框，里面那层再画一次就是双层框。 */
        .MuiOutlinedInput-notchedOutline { border: 0 !important; }
        .MuiInputBase-input, .MuiOutlinedInput-input, .MuiSelect-select {
          padding: 6px 0 !important;
          height: auto !important;
          box-sizing: border-box !important;
          color: var(--momoka-text) !important;
          font-family: inherit !important;
        }
        .MuiSelect-select { padding-right: 32px !important; }
        .MuiInputBase-inputMultiline { padding: 8px 0 !important; }
        .MuiInputBase-root:hover:not(.Mui-disabled):not(.Mui-focused),
        .MuiOutlinedInput-root:hover:not(.Mui-disabled):not(.Mui-focused) {
          background-color: var(--momoka-control-fill-hover) !important;
          border-color: var(--momoka-control-stroke-hover) !important;
        }
        .MuiInputBase-root.Mui-focused, .MuiOutlinedInput-root.Mui-focused {
          background-color: var(--momoka-window) !important;
          border-color: var(--momoka-border-strong) !important;
          outline: none !important;
        }
        .MuiInputBase-root.Mui-disabled, .MuiOutlinedInput-root.Mui-disabled {
          background-color: var(--momoka-control-fill-disabled) !important;
          border-color: var(--momoka-control-stroke) !important;
          color: var(--momoka-text-faint) !important;
          opacity: 1 !important;
        }
        .MuiInputBase-input::placeholder, .MuiOutlinedInput-input::placeholder {
          color: var(--momoka-text-faint) !important;
          opacity: 1 !important;
        }
        .MuiFormControl-root:has(> .MuiOutlinedInput-root) {
          width: 100% !important;
          margin: 0 0 16px !important;
        }
        /* 浮动 label 改成外置一行：FormControl 本来就是纵向 flex，静态定位就落在输入框上方。 */
        .MuiInputLabel-root.MuiInputLabel-outlined {
          position: static !important;
          transform: none !important;
          max-width: 100% !important;
          margin: 0 0 6px !important;
          color: var(--momoka-text) !important;
          white-space: normal !important;
        }
        .MuiFormHelperText-root { margin: 6px 0 0 !important; }
        .MuiSelect-icon { color: var(--momoka-text-dim) !important; }

        /* ---- Jellyfin：MUI 开关做成 WinUI 的 40×20 胶囊 ---- */
        .MuiSwitch-root {
          width: 40px !important;
          height: 20px !important;
          padding: 0 !important;
          flex: 0 0 auto !important;
          overflow: visible !important;
        }
        .MuiSwitch-switchBase {
          padding: 4px !important;
          color: var(--momoka-text-dim) !important;
          transition: transform 140ms ease, color 120ms ease !important;
        }
        .MuiSwitch-switchBase.Mui-checked {
          transform: translateX(20px) !important;
          color: var(--momoka-on-accent) !important;
        }
        .MuiSwitch-thumb {
          width: 12px !important;
          height: 12px !important;
          box-shadow: none !important;
          background-color: currentColor !important;
        }
        .MuiSwitch-track {
          border-radius: 10px !important;
          border: 1px solid var(--momoka-border-strong) !important;
          background-color: var(--momoka-control-fill) !important;
          opacity: 1 !important;
        }
        .MuiSwitch-switchBase.Mui-checked + .MuiSwitch-track {
          background-color: var(--momoka-accent) !important;
          border-color: var(--momoka-accent) !important;
        }
        .MuiSwitch-switchBase.Mui-checked:hover + .MuiSwitch-track {
          background-color: var(--momoka-accent-hover) !important;
        }
        .MuiSwitch-switchBase.Mui-disabled + .MuiSwitch-track {
          background-color: var(--momoka-control-fill-disabled) !important;
        }

        /* ---- Jellyfin：复选框与单选框 ---- */
        .MuiCheckbox-root, .MuiRadio-root {
          color: var(--momoka-text-faint) !important;
          padding: 4px !important;
        }
        .MuiCheckbox-root.Mui-checked, .MuiRadio-root.Mui-checked {
          color: var(--momoka-accent) !important;
        }
        .MuiFormControlLabel-root { margin: 0 0 12px !important; }

        /* ---- Jellyfin：MUI 按钮 ---- */
        .MuiButton-root {
          text-transform: none !important;
          letter-spacing: 0 !important;
          height: 32px !important;
          min-height: 32px !important;
          border-radius: 4px !important;
          box-shadow: none !important;
          font-weight: 400 !important;
          transition: background-color 120ms ease, border-color 120ms ease, color 120ms ease;
        }
        .MuiButton-containedPrimary, .MuiButton-contained.MuiButton-colorPrimary {
          background-color: var(--momoka-accent) !important;
          border: 1px solid var(--momoka-accent) !important;
          color: var(--momoka-on-accent) !important;
          font-weight: 600 !important;
        }
        .MuiButton-containedPrimary:hover, .MuiButton-contained.MuiButton-colorPrimary:hover {
          background-color: var(--momoka-accent-hover) !important;
          border-color: var(--momoka-accent-hover) !important;
        }
        .MuiButton-containedPrimary:active, .MuiButton-contained.MuiButton-colorPrimary:active {
          background-color: var(--momoka-accent-pressed) !important;
          border-color: var(--momoka-accent-pressed) !important;
        }
        .MuiButton-outlined, .MuiButton-text, .MuiButton-outlinedPrimary {
          background-color: var(--momoka-control-fill) !important;
          border: 1px solid var(--momoka-control-stroke) !important;
          color: var(--momoka-text) !important;
        }
        .MuiButton-outlined:hover, .MuiButton-text:hover, .MuiButton-outlinedPrimary:hover {
          background-color: var(--momoka-control-fill-hover) !important;
          border-color: var(--momoka-control-stroke-hover) !important;
        }
        .MuiButton-outlined:active, .MuiButton-text:active {
          background-color: var(--momoka-control-fill-pressed) !important;
        }
        .MuiButton-root.Mui-disabled {
          background-color: var(--momoka-control-fill-disabled) !important;
          color: var(--momoka-text-faint) !important;
        }
        .MuiButton-containedError {
          background-color: var(--momoka-danger) !important;
          border: 1px solid var(--momoka-danger) !important;
          color: var(--momoka-on-accent) !important;
        }
        .MuiButton-containedError:hover {
          background-color: var(--momoka-danger) !important;
          filter: brightness(1.08);
        }

        /* ---- Jellyfin：MUI 滑块对齐 WinUI 的 4px 轨道与 16px 圆柄 ---- */
        .MuiSlider-root { color: var(--momoka-accent) !important; height: 4px !important; padding: 12px 0 !important; }
        .MuiSlider-rail { background-color: var(--momoka-control-stroke) !important; opacity: 1 !important; height: 4px !important; border-radius: 2px !important; }
        .MuiSlider-track { border: 0 !important; height: 4px !important; border-radius: 2px !important; }
        .MuiSlider-thumb {
          width: 16px !important;
          height: 16px !important;
          border: 3px solid var(--momoka-flyout-bg) !important;
          box-shadow: none !important;
        }
        .MuiSlider-thumb:hover { box-shadow: none !important; }

        /* ---- Jellyfin：MUI 页签 ---- */
        .MuiTab-root {
          color: var(--momoka-text-dim) !important;
          text-transform: none !important;
          min-height: 36px !important;
          padding: 0 12px !important;
          font-size: 14px !important;
          font-weight: 500 !important;
        }
        .MuiTab-root.Mui-selected { color: var(--momoka-text) !important; font-weight: 600 !important; }
        .MuiTabs-indicator {
          background-color: var(--momoka-accent) !important;
          height: 2px !important;
          border-radius: 2px !important;
        }

        /* ---- Jellyfin：表格、列表与信息条 ---- */
        .MuiTable-root { background: transparent !important; }
        .MuiTableCell-root {
          color: var(--momoka-text) !important;
          border-bottom-color: var(--momoka-control-stroke) !important;
          padding: 10px 12px !important;
        }
        .MuiTableHead-root .MuiTableCell-root {
          color: var(--momoka-text-dim) !important;
          font-size: 13px !important;
          font-weight: 600 !important;
        }
        .MuiListItem-root, .MuiMenuItem-root { color: var(--momoka-text) !important; }
        /* 列表行按钮（React 版设置与插件页最常见的一行一个动作）。 */
        .MuiListItemButton-root { border-radius: 8px !important; }
        .MuiListItemButton-root:hover { background-color: var(--momoka-overlay-hover) !important; }
        .MuiListItemButton-root:active { background-color: var(--momoka-overlay-pressed) !important; }
        .MuiDivider-root { border-color: var(--momoka-control-stroke) !important; }
        .MuiAlert-root { border-radius: 8px !important; }
        .MuiAlert-standardInfo { background-color: var(--momoka-info-soft) !important; color: var(--momoka-text) !important; }
        .MuiAlert-standardWarning { background-color: var(--momoka-warning-soft) !important; color: var(--momoka-text) !important; }
        .MuiAlert-message { color: var(--momoka-text) !important; }

        /* ---- Jellyfin：媒体资料管理器的固定目录树 ---- */
        .editPageSidebar {
          background-color: var(--momoka-card-bg) !important;
          border-right: 1px solid var(--momoka-control-stroke) !important;
        }
        #editItemMetadataPage { padding-top: 12px !important; }
        .metadataSidebarIcon { color: var(--momoka-accent) !important; }
        .jstree-anchor { color: var(--momoka-text) !important; }
        .jstree-anchor.jstree-hovered, .jstree-anchor.jstree-clicked {
          background-color: var(--momoka-overlay-hover) !important;
          color: var(--momoka-text) !important;
          box-shadow: none !important;
        }
        """;
}
