using Momoka.Theming;

namespace Momoka.Emby;

public static partial class EmbyWebConsole
{
    /// <summary>
    /// 把 Emby 网页端那套 Material 皮肤往 WinUI 的样子拉：共用基座（见
    /// <see cref="EmbyWebConsole.BaseSkinCss"/>）加这一段 Emby 自己的结构补丁。
    /// <para>
    /// 选择器来自这台服务器 4.10 的真实页面结构（设置页的 <c>fieldset</c>／<c>fieldset-field</c>、
    /// 设备页和用户页的 <c>cardBox</c>、活动列表的 <c>listItem</c>），不是照截图猜的。
    /// </para>
    /// <para>
    /// 页面还留着网页端自己的交互（保存、下拉、开关都还是网页自己的控件）；这里改的是外观，不动行为。
    /// </para>
    /// </summary>
    public static string NativeSkinScript(UiPalette palette) =>
        NativeSkinScript(WebConsoleSkinOptions.FromPalette(palette));

    /// <summary>
    /// 同上，但把深浅、透明效果与画布是否透出底材一并交给皮肤。
    /// </summary>
    public static string NativeSkinScript(WebConsoleSkinOptions options) =>
        SkinScript(options, "momoka-native", EmbyCss);

    /// <summary>
    /// Emby 网页端自己的那几处结构：设置表单的多层包装、控制台首页的分区、媒体库与设备卡片。
    /// 两套皮肤共用的部分一律在 <see cref="EmbyWebConsole.BaseSkinCss"/>。
    /// </summary>
    private const string EmbyCss = """
        /* ---- Emby：设置表单里还写着最大宽度的几层包装 ---- */
        .dashboardGeneralForm, .fieldsets, .fieldset-fields,
        .emby-scroller, .padded-left-page, .padded-right-page,
        .readOnlyContent, form {
          max-width: none !important;
          width: 100% !important;
          margin-inline: 0 !important;
          box-sizing: border-box !important;
        }
        .dashboardGeneralForm > div:last-child { margin-top: 4px !important; }

        /* ---- Emby：控制台首页的分区 ---- */
        .dashboardSection { min-width: 0 !important; flex-basis: calc(50% - 8px) !important; }
        .dashboardSection-mini { padding: 20px 24px !important; }
        .dashboardSection .sectionTitle { font-size: 18px !important; }
        /* 控制台分区本身就是卡片，内层列表沿用外层表面，避免再套一层底色。 */
        .dashboardSection .paperList {
          padding: 0 !important;
          background: transparent !important;
          border: 0 !important;
          border-radius: 0 !important;
          box-shadow: none !important;
        }
        .dashboardSection .btnMore, .dashboardSection .moreButton {
          color: var(--momoka-text-dim) !important;
        }

        /* ---- Emby：设置页分组标题与字段 ---- */
        .fieldset-field > .inputContainer:last-child,
        .fieldset-field > .selectContainer:last-child { margin-bottom: 0 !important; }
        .emby-textarea-labeltext, .emby-input-labeltext {
          font-family: var(--momoka-font-ui) !important;
        }

        /* ---- Emby：活动与用户列表 ---- */
        .listItem-index, .listItemDate, .listItemUserData {
          color: var(--momoka-text-dim) !important;
          font-family: var(--momoka-font-data) !important;
          font-size: 12.5px !important;
        }

        /* ---- Emby：媒体库与设备卡片 ---- */
        .cardBox-bottompadded { margin: 0 0 12px !important; }
        .cardScalable { border-radius: 16px !important; }
        .cardPadder { border-radius: 16px !important; }
        .cardFooter { padding: 8px 4px 0 !important; }

        /* ---- Emby：计划任务与日志表 ---- */
        .taskProgressBar, .progressbar {
          height: 4px !important;
          border-radius: 2px !important;
          background-color: var(--momoka-control-stroke) !important;
        }
        .taskProgressBar .progressbar-foreground,
        .progressbar-foreground { background-color: var(--momoka-accent) !important; }
        /* API 密钥表：表头降一档、行悬停用轻叠层、列线走控件描边。 */
        .tblApiKeys th {
          font-size: 13px !important;
          font-weight: 600 !important;
          color: var(--momoka-text-dim) !important;
        }
        .tblApiKeys td { border-bottom: 1px solid var(--momoka-control-stroke) !important; }
        .tblApiKeys tr:hover td { background-color: var(--momoka-overlay-hover) !important; }

        /* ---- Emby：弹窗内部留白 ---- */
        .dialogHeader { padding: 20px 24px 0 !important; }
        .dialogContentInner { padding: 12px 24px 20px !important; }
        .dialogFooter { padding: 0 24px 20px !important; }
        """;
}
