using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Media;
using Momoka.MoviePilot;
using Momoka.Playback;
namespace Momoka.Shell.Presentation;

/// <summary>视频卡片和播放页共同使用的自动续播偏好。</summary>
internal interface IContinuePlayback
{
    bool ContinuePlay { get; set; }
}

/// <summary>
/// The small set of actions that a page or view model can ask of the browsing shell. Navigation payloads
/// deliberately do not carry this interface: they remain replayable data for <see cref="Frame.Navigate"/>.
/// </summary>
internal interface IShellActions
{
    void OpenItem(EmbyItem item);

    Task PlayAsync(
        EmbyItem item,
        EmbyItem? parent = null,
        PlaybackChoice? choice = null,
        IReadOnlyList<EmbyItem>? episodes = null);

    bool CanQueueVideo(EmbyItem item) => false;
    bool QueueVideo(EmbyItem item, bool next) => false;
    bool HasPendingVideoQueue => false;
    bool CanResumeVideoQueue => false;
    Task ResumeVideoQueueAsync() => Task.CompletedTask;
    void ClearVideoQueue() { }
    event EventHandler? VideoQueueChanged { add { } remove { } }

    void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational);

    /// <summary>
    /// 手动「标记为已看」之后的那一趟补报（用户令 2026-10-09）：「通知接管」开着时替服务器补报一趟播放停止，
    /// 位置固定 100%，好让服务器上那条通知（Webhooks → MoviePilot）立刻把 <c>playback.stop</c> 转发出去。
    /// <para>
    /// 走外壳而不是让页面自己发：这一趟要么借正在播那一场的会话号、要么另开一个，还要跟「到阈值补报」共用同
    /// 一条结账线 —— 三件事都在 <c>PlaybackService</c> 里，而外壳是唯一拿得到它的地方。标记已看本身已经在服务
    /// 器上落地了，这一趟只是附带的通知，失败只写日志，不弹提示。
    /// </para>
    /// </summary>
    void ReportMarkedWatched(EmbyItem item);

    void RefreshFavorites(EmbyItem? changed = null);

    bool TryOpenLibrary(string id, EmbySessionScope? source = null);

    /// <summary>
    /// 按类型浏览：详情页上那一行类型现在是点得动的，点一个类型就是一格「这个类型下的全部影片和剧集」。
    /// <para>
    /// 走外壳而不是页面自己开：跳到哪一页、面包屑怎么写、侧边栏的高亮归谁，这三件事只有外壳知道 —— 同
    /// <see cref="OpenItem"/>。类型是一句话而不是一个 id：Emby 的类型没有 id，查询发的就是这个名字
    /// （<c>ItemQuery.Genre</c>）。
    /// </para>
    /// </summary>
    void OpenGenre(string genre, EmbySessionScope? source = null);

    /// <summary>
    /// 主页某一排点进去的那一页：这一排装的是什么，就列什么。
    /// <para>
    /// 2026-09-14 用户原话「新增点击图中红框的标题可以进入对应的页面」，图里圈的是「继续观看」。它不属于任何
    /// 媒体库，所以走不了 <see cref="TryOpenLibrary"/>（那要一个库 id）；给它一条自己的入口，外壳那一头照
    /// <see cref="OpenGenre"/> 的样子造一个 <c>LibraryRequest</c> 交给同一个 <c>LibraryPage</c> —— 排序、
    /// 筛选、视图形状、翻页、字母条全是现成的，另开一页就得把这些重写一遍。
    /// </para>
    /// <para>
    /// 收的是版面自己的那一档（<c>HomeLayout.HomeRowTarget</c>）而不是一个字符串：哪些排有去处这件事只在
    /// <c>HomeLayout</c> 里有一份说法（<c>TargetOf</c>），别处照抄一份就会有一天两边对不上。
    /// </para>
    /// </summary>
    void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null);

    /// <summary>
    /// 人物页上「影视作品」某一组的「查看全部」：同一格人物作品网格，只多带一种署名。
    /// <para>
    /// 和 <see cref="OpenGenre"/>、<see cref="OpenRow"/> 同一个形状：外壳造一个 <c>LibraryRequest</c>
    /// 交给 <c>LibraryPage</c>，排序、筛选、视图、翻页都跟着来。人物页自己不开 Frame —— 面包屑和返回栈
    /// 只有外壳知道。
    /// </para>
    /// <para>
    /// 默认实现什么都不做，是为了让只实现菜单/播放的测试替身不必为了新入口再写一遍；真正的外壳
    /// （<c>ShellPage</c>）覆盖它。人物页上那颗按钮只在外壳已经附上时出现。
    /// </para>
    /// </summary>
    void OpenPersonCredits(EmbyItem person, string? personType) { }

    void OpenSignIn(ServerProfile? server = null, bool newAccount = false);

    /// <summary>用 Momoka 内的 YouTube 窗口播放一支预告；窗口里可交给系统浏览器。</summary>
    void OpenYouTubeTrailer(string id, string title) { }

    Task SwitchProfileAsync(ServerProfile server, AccountProfile? account);

    /// <summary>
    /// 「这一页顶上那一块现在是什么」。主页那条大图铺到窗口顶边之后（见 <c>HomePage</c>），标题栏那一条是
    /// 透明的，底下就是剧照顶上那层暗罩 —— 浅色主题（晴昼）的墨是深色，画在那层暗罩上就是几颗看不见的按钮，
    /// 其中一颗是关闭。
    /// <para>
    /// 页面自己说而不是外壳自己猜：那一块是不是一张图要等服务器把「最近添加」送回来才知道，而外壳这边
    /// 没有比这一句更早的时机。收到之后怎么用是外壳的事（见 <c>ShellPage.PaintTitleInk</c>）：系统那三颗
    /// 永远在工作区那一列的右上角，我们左边那一排只在侧边栏收起时才压到图上。
    /// </para>
    /// </summary>
    void SetTitleStrip(TitleStrip strip);

    /// <summary>按外壳当前页面刷新顶部滚动状态，不接收旧页面的缓存读数。</summary>
    void RefreshHomeHeader() { }

    /// <summary>
    /// MoviePilot 已在设置启用且连接可用 —— 决定「更多」菜单上给不给「在 MoviePilot 搜索其他版本」那一条。菜单由
    /// Core 的 <see cref="Emby.ItemMenu.For"/> 按条目排，这一位是它唯一够不着、得由外壳递进去的输入（见
    /// <see cref="ItemCommands.Build"/>）。
    /// </summary>
    bool MoviePilotEnabled { get; }

    /// <summary>设置里是否显示 AniBT 入口。默认 true，测试替身不点名这一项时保持原有菜单。</summary>
    bool AniBtEnabled => true;

    bool MoviePilotMediaManagementEnabled { get; }
    bool MoviePilotSmartReorganizeEnabled { get; }
    event EventHandler? MoviePilotAvailabilityChanged;

    /// <summary>
    /// 某个来源确认过的「更多」菜单权限（下载、删除、字幕、管理员）。由能力服务按来源查，菜单据此收起
    /// 服务器明确不允许的入口；未知返回全 null，照旧显示由服务器拒绝。
    /// </summary>
    ItemMenuPermissions MenuPermissionsFor(EmbySessionScope scope) => default;

    /// <summary>
    /// 某个 Plex 来源已确认的 provider 特性位快照；未探测、失败或非 Plex 返回 null，
    /// 菜单退回旧基线而不是凭空放开新入口。
    /// </summary>
    PlexMenuCapabilities? PlexMenuFor(EmbySessionScope scope) => null;

    /// <summary>飞牛保留文件移出能力；未附加外壳时隐藏入口。</summary>
    bool FnNasRemovalAvailable => false;
    Task<Momoka.FnNas.FnNasRemovalReceipt> RemoveFnNasLibraryItemAsync(EmbySessionScope scope, EmbyItem item, IReadOnlyList<Momoka.FnNas.FnNasVersion> versions,
        string? mediaGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException("飞牛移出能力尚未附加");

    /// <summary>打开飞牛媒体库的「库文件视图」表（管理员）；未附加外壳时不打开。</summary>
    void OpenFnNasLibraryFiles(EmbySessionScope scope, EmbyItem item, FrameworkElement owner, Action? changed) { }

    /// <summary>跳到设置里这台飞牛服务器的「媒体库」并定位到该库的编辑表单。</summary>
    void OpenFnNasLibrarySettings(EmbySessionScope scope, EmbyItem item) { }

    /// <summary>
    /// 打开一部 MoviePilot 媒体的订阅页（搜索结果、相关推荐）。给了订阅就开那条订阅的详情，
    /// 没给就开同一页的媒体模式（列季、按季订阅）。走外壳 —— 面包屑、返回栈和标题条只有外壳知道。
    /// </summary>
    void OpenMoviePilotMedia(MoviePilotMedia media, MoviePilotSubscription? subscription = null);

    /// <summary>
    /// 「在 MoviePilot 搜索其他版本」：新开一个窗口，按条目算好的关键字（见
    /// <see cref="Momoka.MoviePilot.MoviePilotVersionQuery"/>）去 MoviePilot 的站点搜索里列可下载的版本。
    /// 集条目发「剧名 年份 S0x」、不带集号，窗口搜完自动按那一集筛（<see cref="Momoka.MoviePilot.MoviePilotVersionQuery.TargetEpisode"/>）。
    /// <para>
    /// 走外壳而不是页面自己开：第二个窗口的生命周期、和设置窗口一样「关掉 X 不等于退出进程」的那套，只有外壳
    /// 管得了（见 <c>ShellPage.SearchMoviePilotVersions</c> / <c>MoviePilotWindow</c>）。
    /// </para>
    /// </summary>
    void SearchMoviePilotVersions(EmbyItem item);

    /// <summary>在原媒体账号下读取父剧身份，跳到 MP 字幕搜索页。</summary>
    void SearchMoviePilotSubtitles(EmbySessionScope scope, EmbyItem item) { }

    /// <summary>按番剧名搜索 AniBT；单集的集号单独传给 RSS。</summary>
    void SearchAniBtVersions(EmbyItem item);

    /// <summary>
    /// 「手动整理」：在 MoviePilot 上把条目背后的文件识别、改名、搬进媒体库目录。走外壳 ——
    /// <see cref="Momoka.MoviePilot.MoviePilotService"/> 在容器里，而对话框要主窗口的 <c>XamlRoot</c>；
    /// 要整理哪些文件、按什么身份，由调用方先用 <see cref="Momoka.MoviePilot.MoviePilotTransferCollect"/>
    /// 收好（那一步要 Emby 会话，外壳不该再碰）。
    /// </summary>
    void ShowMoviePilotReorganize(Momoka.MoviePilot.MoviePilotTransferContext context);

    /// <summary>外壳持有服务与弹窗，读取准确的 MP 历史范围后，在同一对话框二次确认。</summary>
    void ShowMoviePilotHistoryAction(EmbySessionScope scope, EmbyItem item, MoviePilotHistoryAction action);

    /// <summary>读取固定 Emby 身份下的文件并展示 AniBT 识别与刮削确认。</summary>
    void ShowAniBtScrape(EmbySessionScope scope, EmbyItem item);

    /// <summary>
    /// 「查看遗漏集」：把这部剧（或这一季）的遗漏集摆成一张表弹出来。
    /// <para>
    /// 清单由调用方先问好（<c>ItemCommands</c> 手上有 Emby 会话），走外壳只为两样它够不到的东西：表上每一行的
    /// 剧照要容器里的 <c>EmbyImageStore</c>，而弹层要主窗口的 <c>XamlRoot</c>。同
    /// <see cref="ShowMoviePilotReorganize"/> 的理由。
    /// </para>
    /// </summary>
    /// <param name="item">这一页是哪一个条目 —— 抬头要说出对谁做，每行的剧照也要问它要。</param>
    /// <param name="missing">服务器答回来的遗漏集；季那一档由调用方先按季号筛过。</param>
    void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing);
}

/// <summary>
/// 标题栏加面包屑那一条底下是什么，一共三档。墨和底两件事都跟着它走，而这两件事并不是同一个开关的两头，
/// 所以是三档而不是一个 bool（见 <c>ShellPage.PaintTitleInk</c>）。
/// <para>
/// 公开的，只因为 <c>ShellPage</c> 是公开类而它实现这个接口的方法就得是公开的；这仍旧是外壳自己的一件事。
/// </para>
/// </summary>
public enum TitleStrip
{
    /// <summary>页面自己的底色，什么都没铺过来：墨走主题那支。底色由外壳那份画布（ContentHost）出，这一行不涂。</summary>
    Plain,

    /// <summary>一张剧照铺到了窗口顶边：那一行不上底色（一条实心条压在图上就是那道要去掉的横边），墨走图上那支浅墨。</summary>
    OnScrim,

    /// <summary>
    /// 图还在，可页面已经自己把这一条洗成正文那张纸的颜色了（详情页往下拉之后，见 <c>DetailPage.PaintWash</c>）：
    /// 墨要回到主题那支，底却仍旧不能上 —— 页面洗出来的正是「和下方背景一样」那个色，外壳再涂一层页面底色，
    /// 这一条就比正文亮出四五级，洗出来的那道横缝又回来了。
    /// </summary>
    PagePainted
}
