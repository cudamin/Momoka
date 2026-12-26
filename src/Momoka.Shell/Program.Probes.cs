// 探针/自检构建的程序集契约。工具在启动前按字节核对需要的协议，避免旧版忽略双屏请求。
// 精简发布构建（MomokaProbes=false）只在 csproj 写入 Momoka.Probes=0。
[assembly: System.Reflection.AssemblyMetadata("Momoka.Probes", "1")]
[assembly: System.Reflection.AssemblyMetadata("Momoka.SelfCheckIsolation", "1")]
[assembly: System.Reflection.AssemblyMetadata("Momoka.DualScreen", "1")]
[assembly: System.Reflection.AssemblyMetadata("Momoka.ProbeDispatch", "1")]

namespace Momoka.Shell;

/// <summary>
/// 探针与自检专用的启动选项。仅在被 <c>MomokaProbes</c> 打开时参与编译；精简发布构建里
/// 不存在这些字段，由 <see cref="ProbeEntry"/> 的门面桩兜底。
/// </summary>
public sealed partial record StartupOptions
{
    public bool SelfCheck { get; init; }

    public bool DumpUi { get; init; }

    /// <summary>Isolated local-only diagnostic; never creates the shell services or signs in.</summary>
    public bool ProbeComposition { get; init; }

    public string? ProbeCompositionFile { get; init; }

    public bool ProbeShell { get; init; }

    public bool InspectShell { get; init; }

    /// <summary>
    /// Tooling only: write anonymous stage timestamps for navigation gestures. Normal startup is otherwise
    /// unchanged; the output contains no server address, token or item name.
    /// </summary>
    public bool NavigationTiming { get; init; }

    /// <summary>Null runs every shell-probe case; otherwise the selected <c>--probe-section</c> areas.</summary>
    public IReadOnlySet<string>? ProbeSections { get; init; }

    public bool ProbeSubtitles { get; init; }

    public bool InspectSubtitles { get; init; }

    public bool ProbeStandalonePlayback { get; init; }

    public string? ProbeStandaloneFile { get; init; }

    public string? ProbeStandaloneNextFile { get; init; }

    public bool ProbeCursor { get; init; }

    public string? ProbeCursorFile { get; init; }

    public bool ProbePlayerMotion { get; init; }

    public string? ProbePlayerMotionFile { get; init; }

    /// <summary>Anonymous Win32/COM check of the system media card; no playback or settings.</summary>
    public bool ProbeMediaSession { get; init; }

    public bool ProbeResizeOnly { get; init; }
    public bool ProbeResizeManual { get; init; }

    /// <summary>
    /// Tooling only: open the first library and drop its sort menu open. What the screenshot script
    /// uses, since a flyout cannot be captured by waiting for one.
    /// </summary>
    public bool ShowLibrary { get; init; }

    /// <summary>
    /// Tooling only: 把主页第一张卡的「更多」菜单弹开，好给它拍一张。挑的是有续播位置的那张（那一档菜单最长，
    /// 「从继续观看中移除」只在它上面出现），没有就退到第一张能播的。
    /// <para>
    /// 单独用。它留下的是一张浮层，而<see cref="ShowSettings"/>、<see cref="ShowLibrary"/> 和两个详情开关都会
    /// 抢走激活或者换页，那一下浮层自己就散了。
    /// </para>
    /// </summary>
    public bool ShowMenu { get; init; }

    /// <summary>
    /// Tooling only: 把播放器的浮层摆到屏上留着，好给它拍一张 —— 控制条、标题条、音量条一起，一个字节的视频都
    /// 不播。可以跟一个词：<c>pinned</c>（置顶那颗键按下的样子）、<c>paused</c> / <c>playing</c>（正中那颗
    /// 暂停/播放徽标，停在满亮上不让它自己淡出）。
    /// <para>
    /// 和 <see cref="ShowMenu"/> 同一个理由：这几层只有指针走到对应的位置才浮上来，而这台机器注不进鼠标事件
    /// （<c>SendInput</c> 返回 1、指针不动）。没有它，播放浮层上任何看得见的改动都拍不到照 —— 而浮层正是用户
    /// 最常盯着看的一片。
    /// </para>
    /// <para>
    /// 单独用，也别和 <c>--self-check</c> 一起用：浮层会立在自检接着要走的那几页前面。故意不收起导航外壳 ——
    /// 不收，浮层就叠在当前那一页上，照片里有真内容当背景；收起来反倒是一层透明浮层背后什么都没有。
    /// </para>
    /// </summary>
    public bool ShowOsd { get; init; }

    /// <inheritdoc cref="ShowOsd"/>
    public string? OsdState { get; init; }

    /// <summary>
    /// Tooling only: 把播放层摆上来然后什么都不动，好观察「鼠标静止两秒后自动隐藏」这件事。不放任何片子。
    /// <para>
    /// 和 <see cref="ShowOsd"/> 正好相反：那一个把浮层钉住不许它收（要拍浮层），这一个让十赫兹那颗计时器照常
    /// 跑（要看它把指针藏掉）。两个别一起用。
    /// </para>
    /// <para>
    /// 也别和 <c>--self-check</c> 一起用：自检跑完就退进程，而这一路要的是留在屏上。指针在哪块屏靠现成的
    /// <c>--screen</c> / <c>--maximized</c> 凑 —— 让窗口去找指针，因为这台机器上指针挪不动。
    /// </para>
    /// </summary>
    public bool HideCursor { get; init; }

    /// <summary>
    /// Tooling only: press 设置 on the way up, on the 界面 card, so the settings window and its six theme
    /// swatches are on screen for a screenshot. Its own flag because 设置 is a second top-level window:
    /// waiting for the app to settle gets the main window and nothing else.
    /// <para>
    /// Meant to be used on its own. Combined with <see cref="ShowLibrary"/> it wins — the settings window
    /// takes activation, which light-dismisses the very flyout that flag exists to leave open.
    /// </para>
    /// </summary>
    public bool ShowSettings { get; init; }

    /// <summary>
    /// Which card <see cref="ShowSettings"/> opens on: <c>--show-settings 关于</c>. Null means 「界面」, which
    /// is what a shot of this window is usually wanted for (the theme swatches). Named as a value on the same
    /// switch rather than a second switch, so 「open the settings window」 and 「on this card」 cannot disagree.
    /// </summary>
    public string? SettingsCategory { get; init; }

    /// <summary>
    /// Tooling only: open the first library and click the first row that drills down, leaving the app on
    /// that detail page. A click rather than a navigation, because 「what does clicking a poster get you」
    /// is the question, and for a series it was once answered with a grid of season folders.
    /// </summary>
    public bool ShowDetail { get; init; }

    /// <summary>
    /// Tooling only: the same two clicks and then one more, onto the first card in 单集, leaving the app on
    /// that episode's page. 媒体信息 lives only on the page of a file, so this is the flag that shows it and
    /// <see cref="ShowDetail"/> the one that shows a page without it.
    /// </summary>
    public bool ShowEpisode { get; init; }

    /// <summary>
    /// Tooling only: with <see cref="ShowDetail"/>, pop the 修改媒体封面图 panel open on that item and leave
    /// it there. A dialog is the one layer nothing can click its way into from outside —— it only exists
    /// while a command is running, and this machine cannot inject mouse input —— so without a switch the six
    /// tiles, the backdrop row and the four buttons have no photograph and no gate that looks at them.
    /// <para>
    /// Meant to be used on its own (<c>--show-cover --show-detail</c>) rather than with the other
    /// <c>--show-*</c> layers, for the reason given on <see cref="ShowSettings"/>: whichever one comes
    /// second finds the screen already occupied.
    /// </para>
    /// </summary>
    public bool ShowCover { get; init; }

    /// <summary>
    /// Tooling only: 把主页上一张看得见的卡的封面预览摆出来留着（<c>--show-preview</c>），好给它拍一张。
    /// <para>
    /// 和 <see cref="ShowMenu"/> 同一个理由：这块面板只在指针停满一秒之后才出现，而这台机器注不进
    /// 鼠标事件。它挑一张有概要、靠窗口中间的卡 —— 空着字的预览拍下来是一块空板，贴着边的那张又看不出
    /// 「从中心向两边扩散」。
    /// </para>
    /// <para>
    /// 单独用：它留下的是一块浮层，而 <see cref="ShowSettings"/>、<see cref="ShowLibrary"/> 和两个详情
    /// 开关都会抢走激活或者换页，那一下浮层自己就散了。
    /// </para>
    /// </summary>
    public bool ShowPreview { get; init; }

    /// <summary>
    /// Tooling only: with a detail page open, pop the 查看遗漏集 panel on that item and leave it there
    /// (<c>--show-missing</c>). Same reason as <see cref="ShowCover"/>: a dialog exists only while a
    /// command is running and this machine cannot inject mouse input, so without a switch the table has
    /// no photograph and no gate that looks at it.
    /// <para>
    /// 和 <see cref="ShowCover"/> 一样落在第一个媒体库的第一张详情页上，所以**它只有在那个库是剧集库、
    /// 而第一张详情页是剧或者季时才弹得出来**：查看遗漏集是剧和季才有的那一条（见 <c>ItemMenu</c>），
    /// 电影和单集上没有它，弹不出来时日志里写一句。
    /// </para>
    /// </summary>
    public bool ShowMissing { get; init; }

    /// <summary>
    /// Tooling only: with a detail page open, pop the 识别 table on that item and leave it there
    /// (<c>--show-identify</c>). Same reason as <see cref="ShowCover"/>: a dialog exists only while a
    /// command is running and this machine cannot inject mouse input, so without a switch the form, the
    /// provider links and the result grid have no photograph and no gate that looks at them.
    /// <para>
    /// 和 <see cref="ShowMissing"/> 一样落在第一个媒体库的第一张详情页上，所以**只有那一张是能识别的那几种
    /// （电影、剧、合集、预告片）时才弹得出来**：识别是这几才有的那一条（见 <c>ItemIdentify.Supports</c>），
    /// 弹不出来时日志里写一句。
    /// </para>
    /// </summary>
    public bool ShowIdentify { get; init; }

    /// <summary>
    /// Tooling only: with a detail page open, pop the 刷新元数据 table on that item and leave it there
    /// (<c>--show-refresh</c>). Same reason as <see cref="ShowCover"/>: a dialog exists only while a
    /// command is running and this machine cannot inject mouse input, so without a switch the mode picker,
    /// the two replace switches and their three help lines have no photograph and no gate that looks at
    /// them.
    /// <para>
    /// 这一条对服务器是<b>只读</b>的：它只把表弹开留着，没有人按那颗「刷新」，所以一个字节都不会发出去。
    /// 和 <see cref="ShowMissing"/> 一样落在第一个媒体库的第一张详情页上。
    /// </para>
    /// </summary>
    public bool ShowRefresh { get; init; }

    /// <summary>
    /// Tooling only: with either detail flag, leave the page scrolled all the way down. At scroll 0 the
    /// hero fills the viewport by design, so a screenshot of a fresh detail page shows none of the body —
    /// and the body is what the glass panels and the strip of picture below them have to be looked at in.
    /// Driven from inside the app rather than with a wheel notch because injected pointer input is not
    /// always available (it was blocked outright on the box this was written on).
    /// </summary>
    public bool ScrollEnd { get; init; }

    /// <summary>
    /// Tooling only: with either detail flag, leave the page pulled down half a hero band —— 「往下拉之后标题
    /// 颜色要渐变，变的和下方背景一样」那一条只在这个位置上看得见。滚到 0 时标题栏那一条一点没洗，滚到底时它整条
    /// 就是正文那张纸；而那道横缝出在中间：视口上沿那一行以上只有剧照，以下多了一层罩子。见
    /// <c>DetailPage.ScrollToWash</c>。
    /// </summary>
    public bool ScrollHalf { get; init; }

    /// <summary>
    /// Tooling only: 把详情页的一颗下拉弹开留着，好给它拍一张（<c>--show-picker</c>）。配 <c>--show-detail</c>
    /// 或 <c>--show-episode</c> 用；单独用时自己走到第一个图书馆的第一张详情页。弹哪一颗由
    /// <c>DetailPage.PickerToOpen</c> 定：字幕优先，没有字幕轨的片子退到音频。
    /// <para>
    /// 和 <see cref="ShowMenu"/> 同一条理由：浮层只在点开的那一瞬之后存在，等是等不出来的，而这台机器上注不进
    /// 鼠标事件。弹层开在哪一棵树里、透不透得出底下那一页，是 2026-09-27「音频和字幕的选择栏改成亚克力背景」
    /// 那一轮的事 —— 那张照片是判据本身，不是配图：浮层底下压着的就是头图那张剧照，量得出来它透没透。
    /// </para>
    /// <para>
    /// 单独用，别和 <see cref="ShowSettings"/>、<see cref="ShowLibrary"/>、<see cref="ShowMenu"/> 凑一起：
    /// 那三个要么抢激活要么换页，一次导航就把这张浮层散掉了。
    /// </para>
    /// </summary>
    public bool ShowPicker { get; init; }

    /// <summary>
    /// Tooling only: open the first library and play the first thing in it. The player is the one part of
    /// the shell that cannot be reached by waiting, and a screenshot of a stopped player says nothing.
    /// </summary>
    public bool PlayFirst { get; init; }

    /// <summary>
    /// Tooling only: 这一次运行用哪套主题（<c>--theme midnight</c> 或 <c>--theme=midnight</c>），认不出来的 id 由
    /// <c>UiThemes.Resolve</c> 拨回默认那套。
    /// <para>
    /// 五套主题里换主题的唯一入口是设置页上点一块色板 —— 于是除了默认那套，另外四套一张截图都拍不到。
    /// **只改这一次运行看到的颜色，不写进设置文件**：一次截图不该把用户挑的那套换掉。
    /// </para>
    /// <para>
    /// 这个开关从前还有一份更要紧的用处：<c>--theme daylight</c> 拍一张，「浅色主题下没登记过的画刷会是白底配白
    /// 字」这类毛病只在那一套身上看得见。**「晴昼」2026-09-05 按用户的话删了**（见 <c>UiThemes</c> 的类注释），
    /// 所以那类毛病现在没有东西逮得住了 —— 别再按旧文档去跑 <c>--theme daylight</c>，它只会回落到默认那套。
    /// </para>
    /// </summary>
    public string? Theme { get; init; }

    /// <summary>
    /// 本次运行是否匿名探针：跳过容器与已保存账号的直接读取。由探针开关推导，直接构造
    /// <see cref="StartupOptions"/> 的测试（例如匿名设置编辑器夹具）无需手工填写。
    /// </summary>
    public bool AnonymousProbe => ProbeShell || ProbeSubtitles || ProbeStandalonePlayback
        || ProbeComposition || ProbeCursor || ProbePlayerMotion || ProbeMediaSession;
}
