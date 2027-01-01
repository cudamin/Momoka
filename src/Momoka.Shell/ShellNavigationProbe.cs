using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;

namespace Momoka.Shell;

/// <summary>真实 Shell 状态和控件的离线回归；只允许假传输、临时设置及拒绝播放的外壳。</summary>
internal sealed partial class ShellNavigationProbe
{
    internal static int ExitCode { get; private set; } = 1;
    private readonly StartupOptions _options;
    private readonly ShellProbeReport _report;
    private readonly Grid _root = new();
    private HostWindow? _window;

    private ShellNavigationProbe(StartupOptions options)
    {
        _options = options;
        _report = new ShellProbeReport(options.Paths.LogDirectory, options.ProbeSections, ShellProbeSections.All);
    }
    internal static Task RunAsync(StartupOptions options) => new ShellNavigationProbe(options).RunAsync();

    private async Task RunAsync()
    {
        await _report.RunAsync(RunChecksAsync, _options.InspectShell || SearchPreviewRequested,
            () =>
            {
                // 最后一个框架窗口关闭会终止应用，整轮结束后统一关闭。
                foreach (var settingsWindow in _shortcutProbeWindows) settingsWindow.Close();
                foreach (var settingsWindow in _openingProbeWindows) settingsWindow.Close();
                DetachLibraryForegroundTrace();
                _window?.Dispose();
                FlushLibraryForegroundTrace();
            },
            () => Application.Current.Exit(), code => ExitCode = code);

        async Task RunChecksAsync()
        {
            ThemeHost.Apply(_options.Theme ?? "midnight");
            await InitializeProbeWindowAsync();
            if (_options.ProbeSections is { } selected)
            {
                if (selected.Contains(ShellProbeSections.ChapterPointer))
                {
                    await CaseAsync("时间轴悬停、迟到章图与指针离开", ChapterPointerAsync, 75,
                        ShellProbeSections.ChapterPointer, requiresPointer: true);
                    await CaseAsync("播放页标题与底排离开、折返与焦点", PlayerChromePointerAsync, 75,
                        ShellProbeSections.ChapterPointer, requiresPointer: true);
                    return;
                }
                // 父分区和全量仍从原页面运行同一套检查，避免同名回执或截图被第二次运行覆盖。
                if (selected.Contains(ShellProbeSections.PosterContrast) && !selected.Contains(ShellProbeSections.MoviePilotClientFeatures))
                {
                    await CaseAsync("MoviePilot 搜索有图与缺图三主题", PosterContrastSearchAsync, 60, ShellProbeSections.PosterContrast);
                    await CaseAsync("海报操作、订阅墙与飞牛评分三主题", PosterContrastCardsAsync, 120, ShellProbeSections.PosterContrast);
                }
                if (selected.Contains(ShellProbeSections.FnNasEpisodeTabs) && !selected.Contains(ShellProbeSections.Metadata))
                    await CaseAsync("飞牛管理剧集页签确认与取消三主题", FnNasEpisodeTabsAsync, 90, ShellProbeSections.FnNasEpisodeTabs);
                if (selected.All(section => section is ShellProbeSections.PosterContrast or ShellProbeSections.FnNasEpisodeTabs)) return;
                if (selected.Contains(ShellProbeSections.Scroll))
                {
                    await CaseAsync("定长滚动：千片库预热及三次往返", PerformanceMotionBrowseAsync, 90, ShellProbeSections.Scroll);
                    await CaseAsync("定长滚动：详情页完整 300 帧往返", () => MeasureDetailScrollAsync(true), 90, ShellProbeSections.Scroll);
                }
                if (selected.Contains(ShellProbeSections.Lifetime))
                {
                    await CaseAsync("轮播卸载停表、重挂翻页与回收", HomeBannerLifetimeAsync, 60, ShellProbeSections.Lifetime);
                    await CaseAsync("资源：匿名详情和媒体库离树后回收", PerformanceLifetimeAsync, 240, ShellProbeSections.Lifetime);
                    await CaseAsync("资源：匿名主页暖返回保留货架、缓存淘汰后回收", HomeRowsLifetimeAsync, 120, ShellProbeSections.Lifetime);
                }
                if (selected.Contains(ShellProbeSections.Journey))
                    await CaseAsync("性能：匿名主页、双库、详情和搜索可交互实帧", PerformanceJourneyAsync, 180, ShellProbeSections.Journey);
                if (selected.Contains(ShellProbeSections.PerformanceVolume))
                    await CaseAsync("性能·音量图标静音往返", () => VolumeMotionAsync(capture: false), 120, ShellProbeSections.PerformanceVolume);
                if (selected.Contains(ShellProbeSections.MotionVolume))
                    await CaseAsync("动效·音量图标静音往返", () => VolumeMotionAsync(capture: true), 120, ShellProbeSections.MotionVolume);
                if (selected.Contains(ShellProbeSections.PerformanceRows))
                    await CaseAsync("性能：设置轮播从属行连续展开收起", PerformanceSettingsRowsAsync, 120, ShellProbeSections.PerformanceRows);
                if (selected.Contains(ShellProbeSections.MotionRows))
                    await CaseAsync("实屏：从属行补位、焦点和半程反向", SettingsRowsFramesAsync, 120, ShellProbeSections.MotionRows);
                if (selected.Contains(ShellProbeSections.PerformancePosters))
                    await CaseAsync("动态海报稳定播放与离屏资源", PerformancePostersAsync, 120, ShellProbeSections.PerformancePosters);
                if (selected.Contains(ShellProbeSections.MotionPosters))
                    await CaseAsync("动态海报连续实屏、裁切、焦点和重入", MotionPostersAsync, 120, ShellProbeSections.MotionPosters);
                if (selected.Contains(ShellProbeSections.MotionPreferences))
                    await CaseAsync("设置动画与独立加速十二组合、可达焦点与跨进程恢复", SettingsAnimationMatrixAsync, 120, ShellProbeSections.MotionPreferences);
                if (selected.Contains(ShellProbeSections.LibraryReturn))
                {
                    await CaseAsync("主页滚动与媒体库重建后同图往返", PosterRoundTripsAsync, 120, ShellProbeSections.LibraryReturn);
                    await CaseAsync("媒体库深滚、详情返回与断点定位", LibraryReturnAsync, 120, ShellProbeSections.LibraryReturn);
                }
                if (selected.Contains(ShellProbeSections.FilterReturn))
                    await CaseAsync("媒体库筛选与设置反向、命中和离页", FilterReturnAsync, 120, ShellProbeSections.FilterReturn);
                if (selected.Contains(ShellProbeSections.PreviewLayout))
                {
                    await CaseAsync("影视与订阅预览名称、长标题与窄窗", PreviewAccessibilityAsync, 180, ShellProbeSections.PreviewLayout);
                    await CaseAsync("侧栏、轮播、搜索、排序与轨道读屏名", BrowseAccessibilityAsync, 180, ShellProbeSections.PreviewLayout);
                    if (!selected.Contains(ShellProbeSections.Library))
                        await CaseAsync("悬停预览布局与关闭重开", HoverPreviewAsync, 180, ShellProbeSections.PreviewLayout);
                }
                if (selected.Contains(ShellProbeSections.MoreForms))
                    await CaseAsync("海报更多与设置输入框、编辑取消及窄窗布局", MoreFormsAsync, 240, ShellProbeSections.MoreForms);
                if (selected.Contains(ShellProbeSections.SelectionSurfaces))
                    await CaseAsync("设置轮播版式与媒体下拉同屏、选中及回读", SelectionSurfacesAsync, 240, ShellProbeSections.SelectionSurfaces);
                if (selected.Contains(ShellProbeSections.SelectionHosts))
                    await CaseAsync("正式设置窗和页内回退的下拉与数字框", SelectionHostsAsync, 240, ShellProbeSections.SelectionHosts);
                if (selected.Contains(ShellProbeSections.DesignTokens))
                    await CaseAsync("主页与媒体库留白、海报裁切与例外", DesignTokensAsync, 240, ShellProbeSections.DesignTokens);
                if (selected.All(section => section is ShellProbeSections.Scroll or ShellProbeSections.Lifetime or ShellProbeSections.Journey
                    or ShellProbeSections.PerformancePosters or ShellProbeSections.MotionPosters
                    or ShellProbeSections.PerformanceVolume or ShellProbeSections.MotionVolume
                    or ShellProbeSections.PerformanceRows or ShellProbeSections.MotionRows or ShellProbeSections.MotionPreferences or ShellProbeSections.LibraryReturn
                    or ShellProbeSections.FilterReturn or ShellProbeSections.PreviewLayout or ShellProbeSections.DesignTokens or ShellProbeSections.MoreForms
                    or ShellProbeSections.SelectionSurfaces or ShellProbeSections.SelectionHosts)) return;
            }
            if (_options.ProbeSections is { } detailSections && detailSections.Contains(ShellProbeSections.DetailLayout)
                && !detailSections.Contains(ShellProbeSections.Performance))
                await CaseAsync("电影与单集宽窄布局、更多菜单分组与重开", PerformanceDetailShapeAsync, 60, section: ShellProbeSections.DetailLayout);
            if (_options.ProbeSections is { Count: 1 } cardOnly
                && (cardOnly.Contains(ShellProbeSections.DetailCards) || cardOnly.Contains(ShellProbeSections.DetailLayout)))
            {
                await CaseAsync("详情九张卡片的身份、样式和主题恢复", DetailCardLifetimeAsync, 60, section: ShellProbeSections.DetailCards);
                await CaseAsync("商店媒体与订阅详情卡片、留白和恢复", StoreDetailCardsAsync, 90, section: ShellProbeSections.DetailCards, requiresPointer: true);
                await CaseAsync("订阅详情剧情随图底和标语重排", SubscriptionOverviewWidthAsync, 30, section: ShellProbeSections.DetailCards);
                await CaseAsync("商店详情左右下渐隐、右沿空隙、首卡避让与首字实屏", StoreDetailBackdropAsync, 90, section: ShellProbeSections.DetailCards);
                return;
            }
            if (_options.ProbeSections is { Count: 1 } layoutOnly && layoutOnly.Contains(ShellProbeSections.MusicLayout))
            {
                await MusicLayoutChecksAsync();
                return;
            }
            // Music also exercises the real navigation shell; the music controls themselves cannot
            // establish directory dispatch or sidebar integration. Keep this under the same selected scope.
            if (_options.ProbeSections is { Count: 1 } musicOnly
                && (musicOnly.Contains(ShellProbeSections.Music) || musicOnly.Contains(ShellProbeSections.MusicControls)))
            {
                await CaseAsync("音乐播放栏悬停滚轮音量与失败恢复", MusicVolumeAsync, 75, section: ShellProbeSections.Music, requiresPointer: true);
                await CaseAsync("音乐播放页百分比、滚轮与滑杆用户流程", MusicPageVolumeAsync, 90, section: ShellProbeSections.Music, requiresPointer: true);
                await CaseAsync("音乐曲目与专辑真实悬停、折返和回收", MusicHoverAsync, 60, section: ShellProbeSections.Music, requiresPointer: true);
                await MusicLayoutChecksAsync();
                await CaseAsync("音乐分区快切、搜索、刷新与离页中断", MusicSectionMotionAsync, 45, section: ShellProbeSections.Music);
                await CaseAsync("音乐墙分页、原生入口与重试", () => MusicPagingAsync(), 120, section: ShellProbeSections.Music);
                await CaseAsync("音乐图片读取、回收与列表量测", MusicArtworkAsync, 120, section: ShellProbeSections.Music);
                await CaseAsync("标题搜索框：程序化焦点不导航、用户激活导航", TitleSearchActivationAsync, 45, section: ShellProbeSections.Music);
                return;
            }
            if (_options.ProbeSections is { Count: 1 } motionOnly && motionOnly.Contains(ShellProbeSections.Motion))
            {
                // 独立分区先取连续实帧，避免此前多轮整窗截图的回收暂停跨过整个过渡。
                await CaseAsync("动效：原生页面过渡候选实帧与中断评估", MotionPageTransitionsAsync, 90, ShellProbeSections.Motion);
                await CaseAsync("动效：媒体库分类、排序、筛选、显示与多选", LibraryMotionAsync, 45, ShellProbeSections.Motion);
                await CaseAsync("动效：海报前进、正式返回与失败回退", CardDetailConnectedAnimationAsync, 120, ShellProbeSections.Motion);
                await CaseAsync("动效：人物前进与完成回执", PersonTransitionAsync, 60, ShellProbeSections.Motion);
                await CaseAsync("动效：详情悬浮卡片与关闭动画", DetailStickyHeaderAsync, 120, ShellProbeSections.Motion);
                await CaseAsync("动效：主页真实历史、滚动与入场抑制", FoundationHomeDirectoryReturnAsync, 45, ShellProbeSections.Motion);
                await CaseAsync("动效：首页货架顺序、滚动与关闭动画", ShelfMotionAsync, 60, ShellProbeSections.Motion);
                await CaseAsync("动效：登录连接、返回和输入焦点", FormStepMotionAsync, 60, ShellProbeSections.Motion);
                await CaseAsync("动效：侧栏选库、返回与前进", HistoryButtonsMotionAsync, 60, ShellProbeSections.Motion);
                await CaseAsync("动效：首页手动换片、反向、焦点与关动画", HomeInteractionMotionAsync, 90, ShellProbeSections.Motion);
                return;
            }
            // inspect 是留给人手点的那一版检查台：它自己建假身份和假数据，前面的整套用例既拖时间又
            // 会占着同一块桌面。直接进检查台，截图和手动操作都只针对它。
            if (_options.InspectShell)
            {
                await InspectAsync();
                return;
            }
            if (SearchPreviewRequested)
            {
                await SearchPreviewAsync();
                return;
            }
            await CaseAsync("媒体与订阅封面操作按钮悬停不触发预览", PreviewButtonDwellAsync, 90, section: ShellProbeSections.PosterPress, requiresPointer: true);
            // 多分区也先看原生过渡和海报飞行。多轮整窗截图后的回收暂停会吞掉整段中间帧。
            await CaseAsync("MoviePilot 主页与订阅库封面连续进入详情", SubscriptionConnectedShellAsync, 60, ShellProbeSections.MoviePilot);
            await CaseAsync("动效：原生页面过渡候选实帧与中断评估", MotionPageTransitionsAsync, 90, ShellProbeSections.Motion);
            await CaseAsync("动效：海报前进、正式返回与失败回退", CardDetailConnectedAnimationAsync, 120, ShellProbeSections.Motion);
            await CaseAsync("微动效：搜索结果、空态与重试", SearchMotionAsync, 60, ShellProbeSections.MicroMotion);
            await CaseAsync("微动效：最近搜索移除、焦点与清空", RecentSearchMotionAsync, 60, ShellProbeSections.MicroMotion);
            await CaseAsync("微动效：订阅搜索提交、无结果与失败", SubscriptionMotionAsync, 45, ShellProbeSections.MicroMotion);
            await CaseAsync("微动效：播放与静音切换", TransportMotionAsync, 45, ShellProbeSections.MicroMotion);
            await CaseAsync("微动效：音乐封面往返、切歌与收藏", MusicMotionAsync, 90, ShellProbeSections.MicroMotion);
            await CaseAsync("微动效：资源加入下载反馈", TaskMotionAsync, 60, ShellProbeSections.MicroMotion);
            // 连续改变窗口 1170 次，先测稳定性再创建其他页面，避免前序窗口状态干扰逐步量宽。
            await CaseAsync("电影/剧/季页连续缩放跨断点后布局稳定", DetailResizeAsync, 120, section: ShellProbeSections.Library);
            await CaseAsync("微动效：收藏与已看只确认当前操作", ProbeUserStateMotionAsync, 90, ShellProbeSections.MicroMotion);
            await CaseAsync("微动效：单集详情标记、快速返回与跨季横滚", EpisodeHandoffAsync, 60, ShellProbeSections.MicroMotion);
            // 定向分页检查复用正式用例，不进入商店预告等需要移动系统指针的流程。
            var paging = _options.ProbeSections?.Contains(ShellProbeSections.LibraryPaging) == true
                ? ShellProbeSections.LibraryPaging : ShellProbeSections.Library;
            await CaseAsync("动效：媒体库分类、排序、筛选、显示与多选", LibraryMotionAsync, 45,
                TabSection(_options.ProbeSections?.Contains(ShellProbeSections.Motion) == true ? ShellProbeSections.Motion : paging));
            await CaseAsync("媒体库收起的卡片墙展开后滚动翻页", LibraryDelayedScrollAsync, 30, section: paging);
            await CaseAsync("媒体库封面拖窗：断点往返与连续收窄", LibraryWallResizeAsync, 30, section: ShellProbeSections.Library);
            await CaseAsync("Emby 中文首字跳转与计数失败保留原位", LibraryAlphaJumpAsync, 30, section: paging);
            await CaseAsync("MoviePilot 二步验证正常控件与会话复用", MoviePilotTwoFactorAsync, 45, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 整理选择同路径的不同存储实例", MoviePilotStorageInstancesAsync, 60, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 更多菜单字幕搜索与断线保护", MoviePilotSubtitleMenuAsync, 45, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 搜索诊断与分页恢复", MoviePilotSearchDiagnosticsAsync, 45, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 订阅活动按天浏览", MoviePilotSubscriptionActivityDaysAsync, 60, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 洗版与下载进度分开显示", MoviePilotSubscriptionUpgradeProgressAsync, 25, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 与 AniBT 同窗搜索及子表取消", MoviePilotSearchDialogAsync, 60, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 更多来源弹窗加载、促销与关闭重开", MoviePilotMoreSourcesAsync, 30, section: ShellProbeSections.MoviePilotResources);
            await CaseAsync("Plex 观看写后确认、真实卡片与宽窄详情刷新失败", PlexUserStateAsync, 90, section: ShellProbeSections.PlexState);
            await CaseAsync("Plex 封面更多菜单、弹窗、写确认与多选态", PlexMenuAsync, 120, section: ShellProbeSections.PlexMenu);
            await CaseAsync("播放画面本次队列搜索、确认与取消", PlayerQueueAsync, 90,
                _options.ProbeSections?.Contains(ShellProbeSections.MicroMotion) == true
                    ? ShellProbeSections.MicroMotion : ShellProbeSections.Library);
            await CaseAsync("媒体库搜索人物、合集、播放列表与实际导航", LibraryDiscoverySearchAsync, 90, section: TabSection(ShellProbeSections.Search));
            await CaseAsync("标题搜索：新建和复用页移交输入焦点、切换来源、提交并缩放", TitleSearchNavigationAsync, 60, section: ShellProbeSections.Search);
            await CaseAsync("Plex 人物题材身份与同库作品导航", LibraryDiscoveryPeopleAsync, 90, section: ShellProbeSections.Library);
            await CaseAsync("人物页：资料、作品带、影视作品与人物菜单", PersonPageAsync, 90, section: ShellProbeSections.PersonLayout);
            await CaseAsync("人物页：演职人员卡到人物页关联动画", PersonTransitionAsync, 60, section: ShellProbeSections.Person);
            await CaseAsync("Plex 服务端筛选排序、字母跳转与目录恢复", LibraryDiscoveryFiltersAsync, 90, section: paging);
            await CaseAsync("亚克力操作按钮、翻页圆钮与手写设置卡片", AcrylicControlsAsync, 180, section: ShellProbeSections.Materials);
            await CaseAsync("材质目标、浏览恢复与菜单打开期间切主题", MaterialLifecycleAsync, 90, section: ShellProbeSections.Materials);
            await CaseAsync("音乐播放栏悬停滚轮音量与失败恢复", MusicVolumeAsync, 75, section: ShellProbeSections.Music, requiresPointer: true);
            await CaseAsync("音乐播放页百分比、滚轮与滑杆用户流程", MusicPageVolumeAsync, 90, section: ShellProbeSections.Music, requiresPointer: true);
            await CaseAsync("音乐曲目与专辑真实悬停、折返和回收", MusicHoverAsync, 60, section: ShellProbeSections.Music, requiresPointer: true);
            await MusicLayoutChecksAsync();
            await CaseAsync("音乐分区快切、搜索、刷新与离页中断", MusicSectionMotionAsync, 45, section: ShellProbeSections.Music);
            await CaseAsync("音乐墙分页、原生入口与重试", () => MusicPagingAsync(), 120, section: ShellProbeSections.Music);
            await CaseAsync("音乐图片读取、回收与列表量测", MusicArtworkAsync, 120, section: ShellProbeSections.Music);
            await CaseAsync("筛选多选下拉等宽、滚动与单字段全选", FilterValuesAsync, 60, section: ShellProbeSections.Library);
            if (!DualScreenProbe.IsSecondary)
                await CaseAsync("更新横幅键盘聚焦暂停与离焦自动关闭", () => UpdateBannerAsync(checkFocus: true), 35, section: ShellProbeSections.Shell);
            await CaseAsync("更新横幅、手动预发布与下载链接", () => UpdateBannerAsync(checkFocus: false), 30, section: ShellProbeSections.Shell);
            await CaseAsync("登录页两步流程、主题与宽窄布局", SignInAppearanceAsync, 45, section: ShellProbeSections.Shell);
            await CaseAsync("标题搜索框：程序化焦点不导航、用户激活导航", TitleSearchActivationAsync, 45, section: ShellProbeSections.Music);
            await CaseAsync("侧边栏媒体库预览封面按钮与宽窄布局", SidebarLibraryPreviewAsync, 30, section: ShellProbeSections.Shell);
            await CaseAsync("图标栏静止预览、晚图与播放键折返", SidebarPreviewPointerAsync, 45, section: ShellProbeSections.SidebarPointer, requiresPointer: true);
            await CaseAsync("主页固定侧栏与标题栏、滚动焦点和原生三键", HomeHeaderChromeAsync, 90, section: ShellProbeSections.Shell);
            await CaseAsync("启动时侧边栏模式已经开着", SidebarAtStartupAsync, 45, section: ShellProbeSections.Shell);
            await CaseAsync("侧栏 MoviePilot 订阅入口、可用性显隐与订阅列表页", MoviePilotSidebarAsync, 45, section: TabSection(ShellProbeSections.MoviePilot));
            await CaseAsync("日历：匿名双来源、首屏、真实宽窄布局和恢复操作", MoviePilotCalendarAsync, 90, TabSection(ShellProbeSections.Calendar));
            await CaseAsync("首页 MP 订阅库入口、汇总与连接恢复", HomeMoviePilotLibraryAsync, 60, section: TabSection(ShellProbeSections.MoviePilot));
            await CaseAsync("商店详情封面与正文对齐", DetailCoverGapAsync, 60, section: ShellProbeSections.Library);
            // 长期无信号：预告网页起播在匿名夹具里等不到（台账多轮记为既有超时）。保留分区单跑入口，
            // 默认全量不再用这一条红掩盖真回归。
            await CaseAsync("商店预告实帧、轨道菜单与离页关闭", StoreTrailerAsync, 60, section: ShellProbeSections.Library, defaultOff: true, requiresPointer: true);
            await CaseAsync("详情预告片：宽窄菜单、错误与隐藏恢复", DetailTrailersAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("飞牛详情：父剧标识、演职人员和更多类似宽窄与空态恢复", FnNasDetailAsync, 120, section: ShellProbeSections.Library);
            await CaseAsync("剧页面无封面播放按钮", () => DetailArtworkActionsAsync(EmbyItemType.Series), 30, section: ShellProbeSections.Library);
            await CaseAsync("季页面无封面播放按钮", () => DetailArtworkActionsAsync(EmbyItemType.Season), 30, section: ShellProbeSections.Library);
            await CaseAsync("电影页面无封面播放按钮", () => DetailArtworkActionsAsync(EmbyItemType.Movie), 30, section: ShellProbeSections.Library);
            // 2026-11-02 用户令：只有一季的剧页不画「全部剧季」；剧页集列表下方补一张与集页同一条规矩的
            // 「其他信息」卡，媒体信息表跟着播放记录走（有续播取最近播放的续播集，否则当季第一集）。
            // 同日追加：季页面不要媒体信息（整块其他信息卡收起）。
            await CaseAsync("剧页单季不画全部剧季、其他信息卡与集页一致", DetailSeriesInfoAsync, 30, section: ShellProbeSections.Library);
            await CaseAsync("详情自定义设置：卡片排序、隐藏、拖拽提交与重入", DetailCustomizationSettingsAsync, 90, section: ShellProbeSections.Settings);
            foreach (var type in DetailCustomizationProbeCases.Types)
                await CaseAsync($"详情自定义页面（{type}）：实际顺序、隐藏恢复、遮罩强度与沉浸开关",
                    () => DetailCustomizationPagesAsync(type), 120, section: ShellProbeSections.Library);
            // 「当拉窄窗口导致剧情说明接近移出背景图时，自动将组件向上移动……无法再收缩时允许剧情说明超出背景图
            // 范围」「当拉长窗口导致背景图接近被裁剪时，自动切换到最大化（无遮挡）页面状态」（2026-11-02）：
            // 电影、剧、季三页在六档宽度上各量一遍竖留白、带高与简介下沿，再单独量裁切触发与最大化两档。
            // 截图 `detail-responsive-<类型>-<宽度>.png` 与 `detail-responsive-crop-*`／`-maximized`。
            await CaseAsync("简洁详情底材与卡面的主题、宽窄和导航恢复", DetailMicaAsync, 120, section: ShellProbeSections.Library);
            await CaseAsync("电影/剧/季页面的商店版式宽窄与紧凑恢复", DetailResponsiveAsync, 150, section: ShellProbeSections.Library);
            await CaseAsync("详情滚动悬浮亚克力卡片", DetailStickyHeaderAsync, 120, section: ShellProbeSections.Library);
            await CaseAsync("电视媒体库封面显示网页版年份", SeriesCardDatesAsync, 30, section: ShellProbeSections.Library);
            await CaseAsync("悬停预览布局与关闭重开", HoverPreviewAsync, 90, section: ShellProbeSections.Library);
            await CaseAsync("海报墙真实滚轮换卡与静止预览", PointerMotionBrowseAsync, 45, section: ShellProbeSections.WallPointer, requiresPointer: true);
            var covers = _options.ProbeSections?.Contains(ShellProbeSections.Covers) == true;
            await CaseAsync("媒体库覆盖封面一致与订阅入口悬停展开", HomeLibraryHoverAsync, 60,
                section: covers ? ShellProbeSections.Covers : ShellProbeSections.Library);
            await CaseAsync("Emby 元数据表单字段、锁定和宽窄布局", MetadataLayoutAsync, 75, section: ShellProbeSections.Metadata);
            await CaseAsync("Emby 元数据列表编辑、重排和取消", MetadataListsAsync, 45, section: ShellProbeSections.Metadata);
            await CaseAsync("Emby 元数据保存失败、取消和重试", MetadataSaveAsync, 45, section: ShellProbeSections.Metadata);
            await CaseAsync("识别失败保稿、在飞关闭保护与迟到搜索（匿名UIA）", IdentifyRecoveryAsync, 45, section: ShellProbeSections.Metadata);
            await CaseAsync("飞牛元数据失败保稿、在飞关闭保护与确认（匿名UIA）", FnNasMetadataRecoveryAsync, 45, section: ShellProbeSections.Metadata);
            await CaseAsync("飞牛人物保存失败与缩放后清除键命中（匿名UIA）", () => FnNasSiblingFieldsAsync(person: true), 45, section: ShellProbeSections.Metadata);
            await CaseAsync("飞牛匹配无结果与缩放后清除键命中（匿名UIA）", () => FnNasSiblingFieldsAsync(person: false), 45, section: ShellProbeSections.Metadata);
            await CaseAsync("Jellyfin 元数据草稿、标签与宽窄保存（匿名UIA）", ReviewMetadataEditorAsync, 60, section: ShellProbeSections.Metadata);
            await CaseAsync("通知事件、失败名单与宽窄保存（匿名UIA）", ReviewNotificationEditorAsync, 60, section: ShellProbeSections.Metadata);
            await CaseAsync("通知保存与测试在飞关闭保护及失败留稿（匿名UIA）", NotificationInFlightRecoveryAsync, 30, section: ShellProbeSections.Metadata);
            await CaseAsync("海报菜单四端深浅及高对比度模板", PosterMenuThemesAsync, 120, section: ShellProbeSections.Metadata);
            await CaseAsync("海报元数据、图片、字幕与编辑浮层三主题", PosterMetadataAsync, 180, section: ShellProbeSections.Metadata);
            await CaseAsync("四端文件、剧集、版本、播放列表和媒体信息三主题", PosterServiceDialogsAsync, 180, section: ShellProbeSections.Metadata);
            await CaseAsync("MoviePilot 资源筛选、来源、站点与下载三主题", PosterResourcesAsync, 150, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 和 AniBT 搜索、诊断与识别三主题", PosterSearchAsync, 150, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 订阅编辑、活动、分享、选季与日志三主题", PosterSubscriptionsAsync, 150, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("MoviePilot 整理、批量与媒体管理三主题", PosterTransferAsync, 150, ShellProbeSections.MoviePilotClientFeatures);
            await CaseAsync("媒体库弹窗各色板与 MoviePilot 整理控件、表面和底栏", LibraryDialogChromeAsync, 240, section: ShellProbeSections.Metadata);
            // 2026-10-29 用户令：所有弹窗点外面就关，字幕管理右上角一颗 ✕、右下角那颗去掉。真模板真弹窗，
            // 遮罩那一层只能验到「找得到、铺满、不在弹窗树里」；真实按下那一米归 UIA 鼠标回归（见 DialogDismissAsync 头上那段）。
            await CaseAsync("弹窗点外面关闭与字幕弹窗右上角关闭钮", DialogDismissAsync, 45, section: ShellProbeSections.Metadata);
            await CaseAsync("字幕无确认回执、只读恢复与关闭（匿名UIA）", SubtitleDownloadReceiptAsync, 45, section: ShellProbeSections.Metadata);
            await CaseAsync("飞牛字幕版本、权限、取消及未知回执（匿名宽窄控件）", FnNasSubtitlesAsync, 120, section: ShellProbeSections.FnNasSubtitles);
            await CaseAsync("电影与电视剧网页分类、工具栏、作用域及主题", LibraryBrowseAsync, 120, section: TabSection(ShellProbeSections.Library));
            await CaseAsync("Emby与Jellyfin合集菜单权限、移除和恢复（匿名UIA）", LibraryCollectionsAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("媒体库多选、权限恢复、取消剩余与逐项结果（匿名UIA）", LibraryBatchAsync, 90, section: ShellProbeSections.Library);
            await CaseAsync("Jellyfin 媒体库标签、排序、筛选、布局与建议", JellyfinLibraryAsync, 90, section: paging);
            await CaseAsync("Jellyfin 筛选面板：紧凑版式、双列类型浮层、底栏与 10.10 参数", JellyfinFilterPanelAsync, 180, section: ShellProbeSections.JellyfinFilter);
            await CaseAsync("Jellyfin 卡片更多菜单：从头开始、从这里播放、媒体信息与多选（匿名）", JellyfinCardMenuAsync, 180, section: ShellProbeSections.JellyfinCardMenu);
            await CaseAsync("Emby 封面更多菜单、媒体信息与合集遗漏项弹窗（匿名离线）", EmbyCardMenuAsync, 180, section: ShellProbeSections.EmbyCardMenu);
            await CaseAsync("Jellyfin 两版最新剧集逐集保留（匿名宽窄货架）", JellyfinLatestShelfAsync, 90, section: ShellProbeSections.JellyfinLatest);
            await CaseAsync("Emby与Jellyfin继续观看紧凑页头", LibraryHeaderPolishAsync, 90, section: ShellProbeSections.Library);
            await CaseAsync("飞牛媒体库工具栏到封面的间距与筛选面板", FnNasLibrarySpacingAsync, 45, section: ShellProbeSections.Library);
            await CaseAsync("飞牛媒体库顶部控件居中、拆分排序、浮层、筛选与布局切换", FnNasToolbarAsync, 120, section: ShellProbeSections.FnNasToolbar);
            var resumeSection = _options.ProbeSections?.Contains(ShellProbeSections.MicroMotion) == true
                ? ShellProbeSections.MicroMotion : ShellProbeSections.Library;
            var embyResumeSection = _options.ProbeSections?.Contains(ShellProbeSections.EmbyCardMenu) == true
                ? ShellProbeSections.EmbyCardMenu : resumeSection;
            var fnNasResumeSection = _options.ProbeSections?.Contains(ShellProbeSections.FnNasMenu) == true
                ? TabSection(ShellProbeSections.FnNasMenu) : resumeSection;
            await CaseAsync("续播隐藏仅影响匹配来源与货架", ResumeRemovalAsync, 60, section: embyResumeSection);
            await CaseAsync("飞牛单条续播移除与取消失败恢复", FnNasContinueRemovalAsync, 60, section: fnNasResumeSection);
            await CaseAsync("飞牛保留文件移出、版本与已移除恢复", FnNasRemovalAsync, 90, section: ShellProbeSections.Library);
            await CaseAsync("飞牛卡片更多菜单、管理剧集、人物编辑、库文件视图与两键删除", FnNasMenuAsync, 150, section: TabSection(ShellProbeSections.FnNasMenu));
            await CaseAsync("飞牛混合库与文件夹页的列表类型、父级参数和筛选行", FnNasMixedLibraryAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("飞牛剧集卡片右上角的集数角标", FnNasEpisodeCountAsync, 45, section: ShellProbeSections.Library);
            await CaseAsync("飞牛主页货架标题、无单集封面与轮播", FnNasHomeAsync, 45, section: ShellProbeSections.Library);
            await CaseAsync("电视节目收藏分排、分页、失败恢复与宽窄布局", LibraryFavoritesAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("电视节目预告日期分组、加载动画、分页和恢复", LibraryUpcomingAsync, 45, section: ShellProbeSections.Library);
            await CaseAsync("切回 Emby 恢复查询代次", ResumeQueryAsync, section: ShellProbeSections.SearchState);
            await CaseAsync("当前搜索来源、迟到旧查询与 Frame 返回（匿名UI）", FoundationSearchReturnAsync, 45, section: ShellProbeSections.Search);
            await CaseAsync("空搜索切收藏：最近搜索退场、收藏结果接位（匿名UI）", FoundationFavoritesAfterEmptySearchAsync, 45, section: ShellProbeSections.Search);
            await CaseAsync("剧页换季只换锚点与集带起点", EpisodeSeasonAnchorAsync, section: ShellProbeSections.Library);
            await CaseAsync("旧导航恢复不补新搜索", NavigationRestoreRaceAsync, section: ShellProbeSections.Search);
            await CaseAsync("分页失败立即停止", PagingFailureAsync, section: ShellProbeSections.SearchState);
            await CaseAsync("离页不会复活补页", PagingCancelAsync, section: ShellProbeSections.SearchState);
            await CaseAsync("新查询失败不混旧页", QueryFailureAsync, section: ShellProbeSections.SearchState);
            await CaseAsync("同词重试并保留导航参数", SearchStateAsync, section: ShellProbeSections.SearchState);
            await CaseAsync("搜索分类、最近搜索和三种来源分流", SearchInteractionAsync, section: ShellProbeSections.Search);
            await CaseAsync("AniBT 搜索、资源、取消下载和连接隔离", AniBtSearchAsync, 45, section: TabSection(ShellProbeSections.AniBt));
            await CaseAsync("遗漏集来源菜单、AniBT 分集查询与下载选项", AniBtEpisodeSearchAsync, 30, section: ShellProbeSections.AniBt);
            // 多候选恢复加五套真实主题截图已超过原12秒单场景预算；与其他多主题UI用例同为45秒。
            await CaseAsync("AniBT 逐文件识别、候选绑定和取消重新整理", AniBtScrapeAsync, 45, section: ShellProbeSections.AniBt);
            await CaseAsync("MoviePilot 连接控制入口、断线回退与恢复", MoviePilotAvailabilityAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("主页媒体库与订阅混排、显隐及偏好恢复", HomeOrderAsync, 120, section: ShellProbeSections.MoviePilot);
            await CaseAsync("主页排序只列当前来源、聚合切换与偏好恢复", HomeSourcesAsync, 60,
                section: ShellProbeSections.Settings);
            await CaseAsync("所有账号的媒体库与最近添加、聚合搜索分页与详情来源", AggregateBrowsingAsync, 45, section: ShellProbeSections.Accounts);
            await CaseAsync("聚合主页多库滚到底，最后一排最近添加仍在", AggregateHomeRowsScrollAsync, 60,
                section: ShellProbeSections.Accounts);
            await CaseAsync("主页多账号标账号用户名、浏览不标且版本仅多服务器显示", SourceCaptionTransitionsAsync, 45, section: ShellProbeSections.Accounts);
            await CaseAsync("指定账号登录、添加账号与取消返回", MultiSourceSignInAsync, 30, section: ShellProbeSections.Accounts);
            await CaseAsync("顶部账号菜单聚合开关、下线与紧凑布局", AccountAggregateMenuAsync, 120, section: ShellProbeSections.Accounts);
            await CaseAsync("默认账号失效后保留其他来源主页", MultiSourceDefaultExpiryAsync, 30, section: ShellProbeSections.Accounts);
            // 「继续观看」那一格标记已看之后的去处（用户令 2026-10-15）：主页那一排与点进去的那一页各走一遍。
            await CaseAsync("继续观看标记已看后换成下一集或撤掉", WatchedResumeSlotAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("MoviePilot 关闭后清理历史与操作弹窗", MoviePilotUnavailableNavigationAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 关闭后收起菜单且保留普通菜单", MoviePilotMenusAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 能力到达时更多菜单原地补齐", MoviePilotMenuFillAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 媒体管理四档、智能整理确认与条目菜单无品牌图标", MoviePilotMediaManagementAsync, 90, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 媒体管理逐条回执与待核对提示", MoviePilotReceiptsAsync, 90,
                _options.ProbeSections?.Contains(ShellProbeSections.MicroMotion) == true
                    ? ShellProbeSections.MicroMotion : ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 剧卡片默认全选、缩小范围与逐项结果", MoviePilotMediaCardsAsync, 120, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 删库文件后主页原地摘卡、保持滚动且重读不回来", MoviePilotDeleteRefreshAsync, 60, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 第五集删除切到第四集、唯一集回主页与多版本选择", MoviePilotEpisodeDeleteAcceptanceAsync, 90, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 详情页三项删除后丝滑回首页并保留或摘卡", MoviePilotDetailDeleteReturnAsync, 150,
                section: ShellProbeSections.MoviePilotDetailDelete);
            await CaseAsync("MoviePilot 搜索站点多选、清空、默认及离页取消", MoviePilotSearchSitesAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 订阅详情搜索跳转后自动搜（资源、字幕与站点）", MoviePilotSearchJumpAsync, 60, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 搜索进度流、五主题与窄窗卡片", MoviePilotSearchProgressAsync, 60, ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 未识别媒体、错误区分与重试恢复", MoviePilotMediaErrorAsync, 60, ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 应用内搜索区与默认搜索站点", MoviePilotSearchShellAsync, 90, ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 资源卡片、季集筛选和下载选项", MoviePilotResourceOptionsAsync, 30, section: ShellProbeSections.MoviePilot);
            // 长期无信号：TMDB 剧资源筛选自 2026-11-11 起在 master 基线与发布件上多轮超时或被桌面遮挡。
            // 保留单跑，默认全量不跑。
            await CaseAsync("MoviePilot 剧资源按 TMDB 筛选、多选与批量预览", MoviePilotSeriesReorganizeAsync, 120, section: ShellProbeSections.MoviePilot, defaultOff: true);
            await CaseAsync("MoviePilot 手动整理自动路径、季集与宽窄窗口", MoviePilotManualOrganizeAsync, 45, ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 搜索海报、资源卡片与多选筛选布局", MoviePilotSearchCardsAsync, 60, ShellProbeSections.MoviePilot);
            await CaseAsync("搜索宽窄布局和媒体库工具栏隔离", SearchHeaderLayoutAsync, 45, section: TabSection(ShellProbeSections.Search));
            // 搜索与独立资源分区共用同一组场景，合跑时只执行一次。
            var resources = _options.ProbeSections?.Contains(ShellProbeSections.MoviePilotResources) == true
                ? ShellProbeSections.MoviePilotResources : ShellProbeSections.Search;
            await CaseAsync("资源卡显示发布名、副标题与站点描述", ResourceCardContentAsync, 45, section: resources);
            await CaseAsync("资源卡换列保留首项与长规格", ResourceGridResizeAsync, 45, section: resources);
            await CaseAsync("资源筛选短窗保留结果、勾选和焦点", ResourceFilterResizeAsync, 60, section: resources);
            await CaseAsync("资源筛选文字、下拉和综合筛选各状态可读", ResourceFilterContrastAsync, 90, section: resources);
            await CaseAsync("从订阅搜索进入精确资源面板", ExactResourceLayoutAsync, 45, section: resources);
            await CaseAsync("精确资源的中英文标题、推荐范围和快速返回", ExactResourceAdaptiveAsync, 50, section: resources);
            await CaseAsync("精确资源选择站点、保留结果与换片", ExactResourceSitesAsync, 45, section: resources);
            await CaseAsync("加载中禁止播放全部", PlaybackBusyAsync, section: ShellProbeSections.Playback);
            await CaseAsync("字母查询过期不继续", JumpCancelAsync, section: ShellProbeSections.SearchState);
            await CaseAsync("离页后写操作不重开详情", DetailWriteAsync, section: ShellProbeSections.Library);
            await CaseAsync("文件选项长名称、断点与隐藏行", DetailPickerLayoutAsync, 45, section: ShellProbeSections.Library);
            // 三行的竖距（用户 2026-11-08「让它们不管有没有选择框间距都一致」）：音轨一条时那一行是文字、
            // 多条时是下拉，两种状态量同一套行高与空隙。
            // 展开态：框架在弹层打开那一拍把选中项的文本收掉，框的宽度塌回 MinWidth，右邻被弹层压住
            // （用户 2026-10-16）。这一条量的是展开态的宽度与弹层右沿。
            await CaseAsync("文件选项下拉展开的位置与宽度", PickerDropDownAsync, section: ShellProbeSections.Library);
            await CaseAsync("主页标题点击范围与封面悬停态", HomeHeaderAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("多媒体库避让轮播读数与进度条", HomeBannerLibrariesAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("自动上移判定线：继续观看季集行临近裁切", HomeFoldThresholdAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("轮播读秒连续、悬停不停与无图摘除", HomeBannerClockAsync, 60, section: ShellProbeSections.Library);
            await CaseAsync("商店版式轮播：参考四档宽度的主卡、推荐卡、圆点与翻页键", () => HomeStoreCarouselAsync(), 120,
                section: ShellProbeSections.Library);
            await CaseAsync("隐藏首页行不请求", HiddenHomeAsync, section: ShellProbeSections.Library);
            await CaseAsync("通知空态属性通知", NotificationEmptyAsync, section: ShellProbeSections.Shell);
            await CaseAsync("离开通知页不弹旧编辑器", NotificationCancelAsync, section: ShellProbeSections.Shell);
            await CaseAsync("过期卡片不发送菜单命令", StaleCardAsync, section: ShellProbeSections.Shell);
            await CaseAsync("封面选择取消不接受迟到上传", CoverPickRaceAsync, section: ShellProbeSections.Covers);
            await CaseAsync("图片来源语言筛选、旧结果取消与光盘空态", CoverSearchFiltersAsync, 45, section: ShellProbeSections.Covers);
            await CaseAsync("封面列表及绑定跟随刷新", CoverRefreshAsync, section: ShellProbeSections.Covers);
            await CaseAsync("背景图空列表搜索、取消与连续追加", CoverBackdropSearchAsync, section: ShellProbeSections.Covers);
            await CaseAsync("封面确认复用对话框且取消安全", CoverCancelAsync, section: ShellProbeSections.Covers);
            await CaseAsync("封面写入期间等待关闭", CoverWriteAsync, section: ShellProbeSections.Covers);
            await CaseAsync("封面结果不明须先刷新", CoverUncertainAsync, section: ShellProbeSections.Covers);
            await CaseAsync("封面迟到图片不复活", CoverLateImageAsync, section: ShellProbeSections.Covers);
            await CaseAsync("封面所有图种完整预览与缩放清晰度", CoverPreviewLayoutAsync, 45, section: ShellProbeSections.Covers);
            await CaseAsync("候选图并行加载、回退、失败重试和取消", CoverRemotePreviewAsync, 45, section: ShellProbeSections.Covers);
            await CaseAsync("当前封面预览失败反馈与原标签刷新恢复", CoverCurrentFailureAsync, 30, section: ShellProbeSections.Covers);
            await CaseAsync("候选完整60张列表与四路并发上限", CoverCandidateLimitAsync, 30, section: ShellProbeSections.Covers);
            await CaseAsync("迟到目录的历史主页、固定标题与滚动恢复（匿名UI）", FoundationHomeDirectoryReturnAsync, 45, section: ShellProbeSections.Shell);
            await CaseAsync("收藏入口显隐、跳转及取消最后一项", FavoritesNavigationAsync, 60, section: ShellProbeSections.Favorites);
            await CaseAsync("收藏页聚合所有在线账号与分账号筛选", FavoriteAccountsAsync, 30, section: ShellProbeSections.Favorites);
            await CaseAsync("收藏刷新、切服和退出的迟到结果隔离", FavoritesRaceAsync, section: ShellProbeSections.Favorites);
            await CaseAsync("删除确认、失败和成功保持列表位置", DeletePreservesListAsync, section: ShellProbeSections.Favorites);
            await CaseAsync("删除与分页、查询切换交错", DeletePagingRaceAsync, section: ShellProbeSections.Favorites);
            await CaseAsync("整剧删除清除后代并保留新查询", DeleteContainerAsync, section: ShellProbeSections.Favorites);
            await CaseAsync("详情封面删除保持其他货架与播放目标", DeleteDetailCardAsync, section: ShellProbeSections.Favorites);
            await CaseAsync("播放返回主页不补播入场", HomePlaybackReturnAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("普通返回主页不误压上轮播与自动下移", HomeNavigationReturnAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("叠轮播媒体库封面返回、重入与迟到回收", HomeLibraryCoverReturnAsync, 45, section: ShellProbeSections.Shell);
            // 2026-10-11 起该用例多四帧分区截图（播放行为分类的资源筛选、截图卡滚进视口各两帧），12 秒的
            // 默认限时不够了 —— 与视频基础输出用例同款理由（多轮控件切换与截图设 45 秒）。
            await CaseAsync("Anime4K 固定配置组选择与恢复（宽窗）", () => SettingsVideoAvailabilityAsync(1100, anime4KOnly: true), 30, section: ShellProbeSections.Shaders);
            await CaseAsync("Anime4K 固定配置组选择与恢复（窄窗）", () => SettingsVideoAvailabilityAsync(760, anime4KOnly: true), 30, section: ShellProbeSections.Shaders);
            await CaseAsync("聚合设置窗口首开与缓存重开", SettingsOpeningAsync, 180, section: ShellProbeSections.Settings);
            // 整套预设的深浅重绘、保存重读及字号和选色恢复单独计时，不占用开窗检查的预算。
            await CaseAsync("设置外观预设、字号、配色与恢复",
                () => SettingsOpeningAsync(inspect: false, appearanceOnly: true), 600, section: ShellProbeSections.Settings);
            await CaseAsync("可选目录故障与设置读取受阻提示", SettingsDirectoryRecoveryAsync, section: ShellProbeSections.Settings);
            await CaseAsync("性能：匿名设置长页往返滚动、三轮帧节奏与UI线程成本", PerformanceSettingsScrollAsync, 120, section: ShellProbeSections.SettingsScroll);
            await CaseAsync("设置分类动效与快速切换", SettingsEntranceAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("卡片焦点宿主与设置控件具体名称", CardFocusAndSettingNamesAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("设置搜索、无标题分隔线与滚动条避让", SettingsSearchLayoutAsync, 60, section: ShellProbeSections.Settings);
            await CaseAsync("设置输入框其余配色与焦点恢复", SettingsSearchThemesAsync, 60, section: ShellProbeSections.Settings);
            await CaseAsync("关闭 MoviePilot 后仍可调整 AniBT 开关", SettingsMoviePilotAniBtAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("全站输入框五主题中性焦点与窄窗", InputFocusControlsAsync, 90, section: ShellProbeSections.Search);
            await CaseAsync("字幕实时翻译的服务显隐、密钥及宽窄布局", SettingsTranslationAsync, 90, section: ShellProbeSections.Settings);
            // 先在同一主窗完成实键流程，避免两轮设置实拍结束时再向桌面申请前台。
            await CaseAsync("新增快捷键命令、失败回执与队列隔离", PlayerAdditionalShortcutsAsync, 60, section: ShellProbeSections.Shortcuts);
            await CaseAsync("浏览搜索与设置快捷键、改绑解绑和输入层所有权", BrowseShortcutsAsync, 60, section: ShellProbeSections.Shortcuts);
            // 两档都要建独立设置窗、跑三主题对比并逐张拍屏：2026-12-29 实测宽窗约 73 秒、窄窗约 85 秒，均完整通过，180 秒留足余量。
            await CaseAsync("快捷键搜索、改绑、空态与恢复（宽窗）", () => SettingsShortcutSearchAsync(1100), 180, section: ShellProbeSections.Shortcuts);
            await CaseAsync("快捷键搜索、改绑、空态与恢复（窄窗）", () => SettingsShortcutSearchAsync(760), 180, section: ShellProbeSections.Shortcuts);
            await CaseAsync("弹弹play 设置、凭据、显隐、快捷键与关于（宽窗）", () => SettingsDanmakuAsync(1100), 60, section: ShellProbeSections.Settings);
            // 长期无信号：窄窗这一档在台账里连续多轮记为既有超时；宽窗仍照常进全量。
            await CaseAsync("弹弹play 设置、凭据、显隐、快捷键与关于（窄窗）", () => SettingsDanmakuAsync(760), 60, section: ShellProbeSections.Settings, defaultOff: true);
            await CaseAsync("审查修复设置显隐与偏好恢复（宽窗）", () => ReviewSettingsAvailabilityAsync(1100), 60, section: ShellProbeSections.Settings);
            await CaseAsync("审查修复设置显隐与偏好恢复（窄窗）", () => ReviewSettingsAvailabilityAsync(760), 60, section: ShellProbeSections.Settings);
            await CaseAsync("集成弹幕未匹配提示与关闭快捷键", DanmakuNoticeAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("独占弹幕消息与视频内 Lua 面板归属", DanmakuStandalonePanelAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("弹幕热力正式加载、宽窄实屏与悬停读数", DanmakuHeatAsync, 60, section: ShellProbeSections.Playback);
            await CaseAsync("播放弹幕面板与过期交互（宽窗）", () => DanmakuPanelAsync(1100), 30, section: TabSection(ShellProbeSections.Playback));
            await CaseAsync("播放弹幕面板与过期交互（窄窗）", () => DanmakuPanelAsync(360), 30, section: TabSection(ShellProbeSections.Playback));
            await CaseAsync("播放控制条宽窄布局与负向溢出", PlayerTransportAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("播放版本与字幕菜单、快捷键交接和换片旧回调", PlayerVersionMenuAsync, 45, section: ShellProbeSections.Playback);
            await CaseAsync("播放码率菜单、换流失败恢复和不支持时隐藏", PlayerBitrateAsync, 60, section: ShellProbeSections.Playback);
            await CaseAsync("集成倍速尺、时间轴底色与前后跳章", () => PlayerSpeedAsync(inspect: false), 30, section: ShellProbeSections.Playback);
            await CaseAsync("置顶图钉中空轮廓与跟随影子", PlayerPinInkAsync, 30, section: ShellProbeSections.Playback);
            await CaseAsync("播放辅助信息开关与实时网速", PlayerDisplayAsync, 90, section: ShellProbeSections.Playback);
            await CaseAsync("播放画面 HDR 输出模式、失败回退、重新检测与播放信息", PlayerHdrPlaybackAsync, 45, section: ShellProbeSections.Playback);
            await CaseAsync("集成跳过按钮单行、缩放、点击与键盘", PlayerSkipAsync, 45, section: ShellProbeSections.Playback);
            await CaseAsync("三处关键词拖拽优先级与弹簧（宽窗）", () => SettingsPriorityFiltersAsync(1100), 45, section: ShellProbeSections.Settings);
            await CaseAsync("三处关键词拖拽优先级与弹簧（窄窗）", () => SettingsPriorityFiltersAsync(760), 45, section: ShellProbeSections.Settings);
            // Includes carousel, five HDR inputs, backend restoration and supporting-note screenshots.
            await CaseAsync("从属设置显隐动画与偏好恢复（宽窗）", () => SettingsConditionalRowsAsync(1100), 75, section: ShellProbeSections.Settings);
            await CaseAsync("从属设置显隐动画与偏好恢复（窄窗）", () => SettingsConditionalRowsAsync(760), 75, section: ShellProbeSections.Settings);
            // 主页卡新增一行「主页媒体库位置」（2026-10-16 从界面卡挪来、同时改名），宽窄两帧截图 + 三档写回。
            await CaseAsync("主页卡上的主页媒体库位置三档", SettingsHomeLibraryPlacementAsync, 30, section: ShellProbeSections.Settings);
            await CaseAsync("主页封面真实设置控件选择与即时保存两款动态预设", SettingsHomeLibraryCoverAsync, 45,
                section: covers ? ShellProbeSections.Covers : ShellProbeSections.Settings);
            // 设置 → 关于的「启动」卡新增一行「开机自启」：拨开关写的是机器上的启动项（假实现），办不到时整行不显示，
            // 另留宽窄两帧截图。
            await CaseAsync("关于启动卡上的开机自启开关", SettingsStartupRegistrationAsync, 30, section: ShellProbeSections.Settings);
            await CaseAsync("通知页 Emby 实时库通知开关默认关闭、仅 Emby 显示且拨动即保存并通知主页",
                SettingsNotificationsEmbyRealtimeAsync, 45, section: ShellProbeSections.Settings);
            // 每档包含多轮真实控件切换与截图，单独计时，原有用例仍保持 12 秒超时。
            await CaseAsync("视频基础输出显隐与偏好恢复（宽窗）", () => SettingsVideoAvailabilityAsync(1100), 45, section: ShellProbeSections.Settings);
            await CaseAsync("视频基础输出显隐与偏好恢复（窄窗）", () => SettingsVideoAvailabilityAsync(760), 45, section: ShellProbeSections.Settings);
            await CaseAsync("Windows HDR 屏幕读数、授权与撤销（宽窗）", () => SettingsVideoAvailabilityAsync(1100, hdrOnly: true), 45, section: ShellProbeSections.Settings);
            await CaseAsync("Windows HDR 屏幕读数、授权与撤销（窄窗）", () => SettingsVideoAvailabilityAsync(760, hdrOnly: true), 45, section: ShellProbeSections.Settings);
            await CaseAsync("自定义 mpv.conf 显隐与恢复（宽窗）", () => SettingsVideoAvailabilityAsync(1100, true), 30, section: ShellProbeSections.Settings);
            await CaseAsync("自定义 mpv.conf 显隐与恢复（窄窗）", () => SettingsVideoAvailabilityAsync(760, true), 30, section: ShellProbeSections.Settings);
            await CaseAsync("SVP 补帧显隐与偏好恢复（宽窗）", () => SettingsVideoAvailabilityAsync(1100, svpOnly: true), 45, section: ShellProbeSections.Svp);
            await CaseAsync("SVP 补帧显隐与偏好恢复（窄窗）", () => SettingsVideoAvailabilityAsync(760, svpOnly: true), 45, section: ShellProbeSections.Svp);
            await CaseAsync("非管理员账号隐藏服务器管理入口", SettingsAdministrationGateAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("多服务器设置按服务器分组、默认收起与权限隐藏", MultiServerSettingsGroupsAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("飞牛六个原生设置页的读取、模板、错页拒绝和重入", FnNasSessionPagesAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("飞牛非默认来源读取保存与改密离页确认", FnNasExplicitSourceAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("服务器页聚合模式开关、在线账号与凭据保留", ServersPageSummaryAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("Jellyfin 控制台只走外层路由并落到 Jellyfin Web 地址", JellyfinConsoleNavigationAsync, 45, section: ShellProbeSections.Settings);
            await CaseAsync("Jellyfin 通用对话框能力显隐", JellyfinDialogCapabilitiesAsync, 30, section: ShellProbeSections.Settings);
            await CaseAsync("Jellyfin 本地字幕上传、权限恢复和版本绑定", JellyfinUploadAsync, 90,
                section: ShellProbeSections.JellyfinUpload);
            await CaseAsync("Jellyfin 字幕未知上传只读恢复", JellyfinUploadRecoveryAsync, 60,
                section: ShellProbeSections.JellyfinUpload);
            await CaseAsync("MoviePilot 订阅分区、封面与管理操作", MoviePilotSubscriptionsAsync, 30, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 热门订阅排序、风格菜单和评分滑块", MoviePilotPopularFiltersAsync, 60, ShellProbeSections.MoviePilotPopular);
            await CaseAsync("MoviePilot 热门订阅封面常态显示与打开详情", MoviePilotPopularPosterAsync, 60, ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 订阅首屏、季内统计与异常恢复", SubscriptionScenesAsync, 90, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            await CaseAsync("MoviePilot 订阅操作排连续调宽与预告菜单", SubscriptionActionsAsync, 90, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            await CaseAsync("MoviePilot 订阅等待条同帧恢复动画", SubscriptionProgressToggleAsync, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            // 剧集包含异步头像加载和滚动，电影跨八个宽度并打开两次菜单。定向与整组共用同一份检查。
            await CaseAsync("MoviePilot 订阅详情、入库缺集与编辑", MoviePilotSubscriptionDetailAsync, 90, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            await CaseAsync("MoviePilot 编辑订阅双页、目录与宽窄主题", MoviePilotSubscriptionEditorAsync, 30, section: TabSection(ShellProbeSections.MoviePilot));
            await CaseAsync("MoviePilot 电影订阅详情不再有入库面板与空季卡", MoviePilotMovieSubscriptionDetailAsync, 45, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            await CaseAsync("MoviePilot 电影取消回执不明时只核对不重发", MoviePilotMovieReviewAsync, 30, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            await CaseAsync("MoviePilot 日本动画订阅的 AniBT 入口", MoviePilotAnimeSubscriptionDetailAsync, 30, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 订阅切服、旧确认与离页取消", MoviePilotSubscriptionIdentityAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 海报刷新重试与原地更新", MoviePilotSubscriptionPosterRefreshAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 订阅同号季隔离、播放恢复与最窄布局", MoviePilotSubscriptionFilesRecoveryAsync, 25, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 无图季列表、筛选空态与图片恢复", MoviePilotCompactSeasonsAsync, 45, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 取消后重新订阅同步新编号", MoviePilotSubscriptionRecreateAsync, 25, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 详情操作待核对与恢复", MoviePilotSubscriptionReviewAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 媒体详情、剧集组浏览和集搜索交给搜索页", MoviePilotMediaBrowsingAsync, section: ShellProbeSections.MoviePilot);
            // 长期无信号：按季订阅的完整模式切换在台账里连续多轮超时；同功能的「部分失败与核对」
            // 用例仍进全量，这一条按 moviepilot 分区单跑复核。
            await CaseAsync("MoviePilot 按季订阅、三种模式与取消草稿", MoviePilotSeasonSelectionAsync, 60, section: ShellProbeSections.MoviePilot, defaultOff: true);
            await CaseAsync("MoviePilot 剧集组与入库状态迟到隔离", MoviePilotMediaReadRacesAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 订阅详情商店版式、环境底与长货架", MoviePilotSubscriptionShowcaseAsync, 60, section: ShellProbeSections.MoviePilotSubscriptionDetail);
            await CaseAsync("MoviePilot 按季提交部分失败与核对", MoviePilotSeasonPartialSubmitAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("MoviePilot 字幕列表、保存路径、取消与站点变更", MoviePilotMediaSubtitlesAsync, section: ShellProbeSections.MoviePilot);
            await CaseAsync("季页面右侧播放图标与原播放路由", SeasonTrailingPlayAsync, 30, section: ShellProbeSections.Library);
            await CaseAsync("旧登录目录不覆盖新身份", ShellIdentityAsync, section: ShellProbeSections.Shell);
            await CaseAsync("切服逆序完成不退旧登录", ShellSwitchRaceAsync, section: ShellProbeSections.Shell);
            await CaseAsync("目录首次失败可重试", ShellDirectoryRetryAsync, section: ShellProbeSections.Shell);
            await CaseAsync("日志淘汰后显示空态", DiagnosticsEmptyAsync, section: ShellProbeSections.Shell);
            await CaseAsync("运行状态紧凑布局、筛选与详情", DiagnosticsLayoutAsync, 30, section: ShellProbeSections.Shell);
            await CaseAsync("诊断首次进入显示当前标题并拒绝旧场次（匿名状态）", DiagnosticsInitialTitleAsync, 20, section: ShellProbeSections.Shell);
            await CaseAsync("对话框构造自检路径", DialogConstructionAsync, section: ShellProbeSections.Shell);
            await CaseAsync("启动空白期拦截搜索，首屏后首次搜索可用", StartupInputAsync, 30, section: ShellProbeSections.Shell);
            await CaseAsync("无账号关动画启动后登录表单可输入", StartupSignInAsync, 15, section: ShellProbeSections.Shell);
            // 四轮各收 240 个真实帧间隔并记录证据；机器被外部任务拖慢时单轮可达十几秒，外层时限留足四轮余量。
            await CaseAsync("性能：千条匿名影片往返滚动与首帧反馈", PerformanceMotionBrowseAsync, 120,
                _options.ProbeSections?.Contains(ShellProbeSections.LibraryPaging) == true ? ShellProbeSections.LibraryPaging : ShellProbeSections.Performance);
            // 逐页滚动、多选、七次拍屏、视图往返与重进读回的总时限。每步仍分别等待真实布局与焦点。
            // 千片库上二十余次真实动效往返在 170Hz 正常机器约需一至两分钟，整机被外部任务拖慢时 120 秒不够跑完。
            await CaseAsync("媒体库视图往返保留阅读位置、选择与焦点", LibraryViewSwitchAsync, 180, section: paging);
            await CaseAsync("性能：匿名导航阶段计时、顺序与隐私边界", PerformanceNavigationTimingAsync, 60, section: ShellProbeSections.Performance);
            // 先量七次禁用页面缓存的切库，再构造四种后端的长列表和大量实屏截图。
            await CaseAsync("性能：侧栏切库即时淡入、先首帧及拒绝迟到列表", PerformanceSidebarLibraryNavigationAsync, 30, section: ShellProbeSections.Performance);
            await CaseAsync("性能：普通库深返回窗口、双向分页与宽窄锚点", PerformanceDeepLibraryReturnAsync, 90, section: ShellProbeSections.Performance);
            await CaseAsync("性能：普通根缓存返回、换库清空与搜索淘汰", PerformanceLibraryCacheAsync, 60, section: ShellProbeSections.Performance);
            await CaseAsync("性能：真实首帧先呈现、晚图淡入与导航取消", PerformanceBrowsePresentationAsync, 90, section: ShellProbeSections.Performance);
            await CaseAsync("性能：详情同类型通知去重与真实绑定更新", PerformanceDetailShapeAsync, 60, section: ShellProbeSections.Performance);
            await CaseAsync("性能：详情竖滚帧节奏、悬浮卡片当帧同步与分段耗时", PerformanceDetailScrollAsync, 60, section: ShellProbeSections.Performance);
            await CaseAsync("性能：2000集长剧按需卡、全局季跳与长季首屏", PerformanceLongSeriesAsync, 90, section: ShellProbeSections.Performance);
            await CaseAsync("性能：真实搜索页往返退订、来源切换与迟到通知", PerformanceSearchVisitsAsync, 45, section: ShellProbeSections.Performance);
            await CaseAsync("资源：真实飞牛匹配框关闭取消、重入与迟到结果", PerformanceMatchCloseAsync, 30, section: ShellProbeSections.Performance);
            await CaseAsync("性能：真实诊断 UI 队列洪峰合并、拒绝与访问归属", PerformanceDiagnosticsAsync, 30, section: ShellProbeSections.Performance);
            await CaseAsync("资源：真实XAML封面解码预算、快速换片与队列响应", PerformanceCoverAsync, 30, section: ShellProbeSections.Performance);
            await CaseAsync("性能：真实设置滑块合并保存、失败重试与离页排空", PerformanceSettingsAsync, 30, section: ShellProbeSections.Performance);
            await CaseAsync("详情九张卡片的身份、样式和主题恢复", DetailCardLifetimeAsync, 60, section: ShellProbeSections.DetailCards);
            await CaseAsync("商店媒体与订阅详情卡片、留白和恢复", StoreDetailCardsAsync, 90, section: ShellProbeSections.DetailCards, requiresPointer: true);
            await CaseAsync("订阅详情剧情随图底和标语重排", SubscriptionOverviewWidthAsync, 30, section: ShellProbeSections.DetailCards);
            await CaseAsync("商店详情左右下渐隐、右沿空隙、首卡避让与首字实屏", StoreDetailBackdropAsync, 90, section: ShellProbeSections.DetailCards);
            await CaseAsync("动效：首页货架顺序、滚动与关闭动画", ShelfMotionAsync, 60, ShellProbeSections.Motion);
            await CaseAsync("动效：登录连接、返回和输入焦点", FormStepMotionAsync, 60, ShellProbeSections.Motion);
            await CaseAsync("动效：侧栏选库、返回与前进", HistoryButtonsMotionAsync, 60, ShellProbeSections.Motion);
            await CaseAsync("动效：首页手动换片、反向、焦点与关动画", HomeInteractionMotionAsync, 90, ShellProbeSections.Motion);
        }
    }

    // 显式选中时复用各页面的真实控件流程，和原分区同时选择时也只执行一次。
    private string TabSection(string original) => _options.ProbeSections?.Contains(ShellProbeSections.PageTabs) == true
        ? ShellProbeSections.PageTabs : original;

    // defaultOff 留给「默认全量不跑、按分区单跑才执行」的用例：长期必红或本机环境做不到的检查
    // 仍保留代码与分区归属，但不让它每一次全量都用同一条红掩盖真回归（见 ProbeReports.Deferred）。
    private Task CaseAsync(string name, Func<Task> run, int timeoutSeconds, string section,
        bool defaultOff = false, bool requiresPointer = false)
    {
        var selected = ShellProbeSections.CaseSection(_options.ProbeSections, section, requiresPointer);
        if (!_libraryTraceComplete && _libraryForegroundTrace is not null && selected is not null && _options.ProbeSections!.Contains(selected))
        {
            _libraryTraceCase++;
            TraceLibraryForeground("case-enter");
        }
        return _report.CaseAsync(name, run, timeoutSeconds, selected, defaultOff);
    }

    private Task CaseAsync(string name, Func<Task> run, string section, bool defaultOff = false) =>
        CaseAsync(name, run, 12, section, defaultOff);

    // 手动试用只接受显式独立分区：默认全量既不等待人手操作，也不把试用当成自动测试通过。
    private bool SearchPreviewRequested => _options.ProbeSections is { Count: 1 }
        && _options.ProbeSections.Contains(ShellProbeSections.SearchPreview);

    private Fixture CreateFixture(HttpMessageHandler? moviePilot = null, HttpMessageHandler? aniBt = null,
        DeviceIdentity? device = null) =>
        new(Path.Combine(_options.Paths.Root, "fixtures", Guid.NewGuid().ToString("N")), moviePilot, aniBt, device);

    private Frame AddProbeFrame()
    {
        var frame = new Frame();
        _root.Children.Add(frame);
        return frame;
    }

    private void RemoveProbeFrame(Frame frame)
    {
        (frame.Content as IShellContent)?.Release();
        _root.Children.Remove(frame);
    }

    // 导航或类型转换失败时，已接手的页和 Frame 当前内容可能不同，由调用者明确指定。
    private void ClearAndRemoveProbeFrame(Frame frame, IShellContent? page, bool clearBackStack = false)
    {
        page?.Release();
        frame.Content = null;
        if (clearBackStack) frame.BackStack.Clear();
        _root.Children.Remove(frame);
    }

    private async Task WithProbeFrameAsync(Func<Frame, Task> check, bool restoreWindow = false)
    {
        var frame = AddProbeFrame();
        try { await check(frame); }
        finally
        {
            RemoveProbeFrame(frame);
            if (restoreWindow) ResizeInspect(1420, 980);
        }
    }

    private AppPaths CreateProbePaths(string folder)
    {
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, folder));
        paths.EnsureCreated();
        return paths;
    }

    private sealed class ProbePageScope(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    // 保存用户选择，不能从 Windows 当前是否允许动画反推档位。提前恢复用于中段复核或有序清理，
    // using 兜住挂载或清理本身失败的路径。三项均未改变时，ApplyPreference 不重复发通知。
    internal sealed class ProbeMotionScope : IDisposable
    {
        private readonly UiAnimationLevel _level = HomeMotion.PreferenceLevel;
        private readonly bool _gpu = HomeMotion.GpuPreferenceEnabled;
        private readonly bool _hardware = HomeMotion.HardwareAccelerationRequested;

        internal bool IsCurrent => HomeMotion.PreferenceLevel == _level && HomeMotion.GpuPreferenceEnabled == _gpu
            && HomeMotion.HardwareAccelerationRequested == _hardware;
        internal void Restore() => HomeMotion.ApplyPreference(_level, _gpu, _hardware);
        public void Dispose() => Restore();
    }

    private IDisposable MountProbePage<T>(T page, bool restoreWindow = false, Action? afterRemove = null)
        where T : Page, IShellContent
    {
        _root.Children.Add(page);
        return new ProbePageScope(() => RemoveProbePage(page, restoreWindow, afterRemove));
    }

    // 部分订阅页在挂载后、try 之前 Attach，只共用原 finally 中的清理。
    private void RemoveProbePage<T>(T page, bool restoreWindow = false, Action? afterRemove = null)
        where T : Page, IShellContent
    {
        page.Release();
        _root.Children.Remove(page);
        afterRemove?.Invoke();
        if (restoreWindow) ResizeInspect(1420, 980);
    }

    private void FinishDetailProbe(Frame frame, string report, List<string> readings)
    {
        try { File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, report), readings); }
        finally
        {
            RemoveProbeFrame(frame);
            ResizeInspect(1420, 980);
        }
    }

    private static async Task<DetailPage> NavigateDetailAsync(Frame frame, IServiceProvider services, EmbyItem item)
    {
        frame.Navigate(typeof(DetailPage), DetailRequest.For(services, item));
        var page = (DetailPage)frame.Content!;
        await UntilAsync(() => page.IsReady);
        await LayoutAsync(page);
        return page;
    }

    private ShellPage AddProbeShell(Fixture fixture)
    {
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        _root.Children.Add(shell);
        return shell;
    }

    private void RemoveProbeShell(ShellPage shell)
    {
        Call(shell, "ReleaseContent");
        shell.SignInRoot.Detach();
        _root.Children.Remove(shell);
    }

    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static object? Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static void Field(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static T Get<T>(object target, string name)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) is { } field)
                return (T)field.GetValue(target)!;
        }
        throw new MissingFieldException(target.GetType().FullName, name);
    }

    private static CancellationToken CurrentLoadToken(PageViewModel viewModel) =>
        Get<CancellationTokenSource>(Get<LoadGeneration>(viewModel, "_loads"), "_current").Token;
    private static async Task SettleAsync() => await Task.Delay(80);
    private static async Task UntilAsync(Func<bool> ready, int attempts = 80)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (ready()) return;
            await Task.Delay(25);
        }
        throw new TimeoutException("未等到预期状态");
    }
    private static async Task LayoutAsync(FrameworkElement element)
    {
        await UntilAsync(() =>
        {
            element.UpdateLayout();
            return element.XamlRoot is not null && element.ActualWidth > 0 && element.ActualHeight > 0;
        });
        await Task.Delay(150);
    }

    private async Task InitializeProbeWindowAsync()
    {
        // 探针模式把界面线程异常的完整堆栈留在日志里：App 的处理器只记 e.Message，
        // LayoutCycle 这类没有消息文本的异常就只剩一句「布局环」，找不到是哪一次排版触发的。
        // 放在这里而不是 RunAsync：ProbeFinalizationTests 会逐字提取 RunAsync，那边的宿主没有 XAML 事件。
        void OnProbeUnhandled(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e) =>
            Log.Error("probe", "探针界面线程未处理异常：" + e.Exception);
        if (Application.Current is { } application) application.UnhandledException += OnProbeUnhandled;
        // 空根岛仅有 Loaded/Rendering 时尚未建立可呈现的内容。用未 Attach 的登录页等到提交后移除，
        // 不靠动画或位图渲染催过断言。正式启动的图标首帧另由 StartupInputAsync 验证。
        using var motion = new ProbeMotionScope();
        // 登录页 Loaded 时会尝试聚焦地址框，副屏的首帧内容不能接收键盘焦点。
        var page = new SignInPage { IsEnabled = !DualScreenProbe.IsSecondary };
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendered(object? sender, RenderedEventArgs args) => rendered.TrySetResult();
        CompositionTarget.Rendered += OnRendered;
        try
        {
            HomeMotion.ApplyPreference(false);
            _root.Children.Add(page);
            _window = new HostWindow { Content = _root, FreeSizing = true };
            _window.Closed += DualScreenProbe.WindowClosed;
            BeginLibraryForegroundTrace();
            _window.Show(false, _options.Screen, new WindowBounds(80, 80, 1420, 980),
                activate: !DualScreenProbe.IsSecondary, requireScreen: DualScreenProbe.IsPaired);
            TraceLibraryForeground("after-show");
            await LayoutAsync(page);
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(page.IsLoaded && _root.IsLoaded && _root.XamlRoot.IsHostVisible,
                "探针窗口没有完成可见内容初始化：" + ProbeHostState(_root));
            Log.Info("外壳探针", "窗口显示前件：" + ProbeHostState(_root));
            TraceLibraryForeground("host-visible");
            if (DualScreenProbe.IsPaired)
            {
                var (displayId, _, _) = RequirePairedWindow();
                _pairedDisplayId = displayId;
                await DualScreenProbe.WindowReadyAsync(_options.Paths.LogDirectory, displayId);
                RequirePairedWindow();
            }
        }
        finally
        {
            CompositionTarget.Rendered -= OnRendered;
            _root.Children.Remove(page);
            page.Detach();
            page.ViewModel.Dispose();
            motion.Restore();
        }
        var startupDelay = PerformanceProbeRules.StartDelayMilliseconds(
            Environment.GetEnvironmentVariable("MOMOKA_PROBE_START_DELAY_MS"));
        if (startupDelay > 0)
        {
            Log.Info("外壳探针", $"诊断启动等待 {startupDelay} ms，尚未开始场景与计时");
            await Task.Delay(startupDelay);
        }
    }

    /// <summary>ScrollTo 是异步操作；按返回的关联号等完成，不把固定延时当成已经滚到目标。</summary>
    private static async Task ScrollProbeAsync(ScrollView scroll, double verticalOffset)
    {
        scroll.ApplyTemplate();
        await UntilAsync(() =>
        {
            scroll.UpdateLayout();
            return scroll.IsLoaded && scroll.ScrollPresenter is { IsLoaded: true }
                && scroll.Content is not null && scroll.ViewportHeight > 0;
        });
        await WaitForDiagnosticsFrameAsync();
        var target = Math.Clamp(verticalOffset, 0, scroll.ScrollableHeight);
        var completed = Pending<bool>();
        var seen = new HashSet<int>();
        var correlation = -1;
        var trace = new List<string>();
        void Record(string what)
        {
            var content = scroll.Content as FrameworkElement;
            var focus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(scroll.XamlRoot) as FrameworkElement;
            if (trace.Count < 40)
                trace.Add($"{what}: offset={scroll.VerticalOffset:0.0} presenter={scroll.ScrollPresenter?.VerticalOffset:0.0} "
                    + $"extent={scroll.ExtentHeight:0.0} viewport={scroll.ViewportHeight:0.0} content={content?.ActualHeight:0.0} "
                    + $"focus={focus?.Name} {ProbeHostState(scroll)}");
        }
        void OnChanged(ScrollView sender, object args) => Record("ViewChanged");
        void OnBringing(ScrollView sender, ScrollingBringingIntoViewEventArgs args) =>
            Record($"BringIntoView {args.CorrelationId} target={args.TargetVerticalOffset:0.0} element={(args.RequestEventArgs.TargetElement as FrameworkElement)?.Name}");
        void OnCompleted(ScrollView sender, ScrollingScrollCompletedEventArgs args)
        {
            Record($"Completed {args.CorrelationId}");
            seen.Add(args.CorrelationId);
            if (args.CorrelationId == correlation) completed.TrySetResult(true);
        }
        scroll.ScrollCompleted += OnCompleted;
        scroll.ViewChanged += OnChanged;
        scroll.BringingIntoView += OnBringing;
        try
        {
            Record("Before");
            // 元素刚由收起变可见、入场短动画还在跑时，WinUI 会把这紧接着的一次 ScrollTo 吞掉：
            // 关联号照给、Completed 也到，偏移却一步不动（2026-11-16 实测 276 回不到 0，等动画落定后同一请求即成功）。
            // 这不是产品滚动失效，也不能靠固定延时蒙混：没到目标就再请一次，最终偏移仍按目标严格核对。
            for (var attempt = 0; attempt < 4; attempt++)
            {
                correlation = scroll.ScrollTo(0, target, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                if (correlation != -1 && !seen.Contains(correlation))
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                scroll.UpdateLayout();
                if (Math.Abs(scroll.VerticalOffset - target) < 1) break;
                // 同一关联号不会重来；下一轮换一支等待对象，迟到的旧回执由 ID 比对挡掉。
                completed = Pending<bool>();
                await Task.Delay(120);
            }
            Require(Math.Abs(scroll.VerticalOffset - target) < 1,
                $"滚动请求未到达目标：id={correlation} loaded={scroll.IsLoaded} visibility={scroll.Visibility} "
                + $"offset={scroll.VerticalOffset:0.0} target={target:0.0}/{scroll.ScrollableHeight:0.0} "
                + $"viewport={scroll.ViewportHeight:0.0} state={scroll.State}\n" + string.Join("\n", trace));
        }
        finally
        {
            scroll.ScrollCompleted -= OnCompleted;
            scroll.ViewChanged -= OnChanged;
            scroll.BringingIntoView -= OnBringing;
        }
    }

    private static string ProbeHostState(FrameworkElement element)
    {
        var root = element.XamlRoot;
        var island = root?.ContentIsland;
        return $"host={root?.IsHostVisible} size={root?.Size} connected={island?.IsConnected} "
            + $"visible={island?.IsIslandVisible}/{island?.IsSiteVisible} enabled={island?.IsIslandEnabled}/{island?.IsSiteEnabled} "
            + $"islandSize={island?.ActualSize} opacity={element.Opacity:0.0}";
    }

    /// <summary>设置页使用标准 ScrollViewer；复验实际最终偏移，不把 ChangeView 受理当作完成。</summary>
    private static async Task ScrollProbeAsync(ScrollViewer scroll, double verticalOffset)
    {
        var target = Math.Clamp(verticalOffset, 0, scroll.ScrollableHeight);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (!args.IsIntermediate && Math.Abs(scroll.VerticalOffset - target) < 1) complete.TrySetResult();
        }
        scroll.ViewChanged += OnChanged;
        try
        {
            var accepted = scroll.ChangeView(0, target, null, disableAnimation: true);
            if (Math.Abs(scroll.VerticalOffset - target) >= 1)
            {
                if (!accepted) throw new InvalidOperationException("设置页滚动请求未受理");
                await complete.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            scroll.UpdateLayout();
        }
        finally { scroll.ViewChanged -= OnChanged; }
    }

    private Task LayoutAtClientSizeAsync(FrameworkElement element, int widthDip, int heightDip)
    {
        ResizeProbeClient(widthDip, heightDip);
        return LayoutAsync(element);
    }

    private Task LayoutAtWindowSizeAsync(FrameworkElement element, int widthPixels, int heightPixels)
    {
        ResizeInspect(widthPixels, heightPixels);
        return LayoutAsync(element);
    }

    private ulong? _pairedDisplayId;

    // 每次调窗和取图都重新读 HWND，屏幕热拔插或系统挪窗后不能沿用启动时的落点。
    private (ulong DisplayId, WindowBounds Work, List<WindowBounds> Others) RequirePairedWindow(WindowBounds? expected = null)
    {
        var handle = _window!.Handle;
        Require(Interop.Native.IsWindowVisible(handle) && !Interop.Native.IsIconic(handle), "双屏探针窗口不可见");
        Require(!DualScreenProbe.IsSecondary || Interop.Native.GetForegroundWindow() != handle, "副屏窗口取得了前台");
        Require(Interop.Native.GetWindowRect(handle, out var rect), "无法核验双屏探针窗口位置");
        var here = DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle), DisplayAreaFallback.Nearest);
        var displayId = here.DisplayId.Value;
        Require(here.IsPrimary != DualScreenProbe.IsSecondary && (_pairedDisplayId is null || displayId == _pairedDisplayId),
            "双屏探针窗口落在错误的显示器上");
        var areas = DisplayArea.FindAll();
        var others = new List<WindowBounds>();
        var primaryCount = 0;
        var index = -1;
        for (var i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            if (area.IsPrimary) primaryCount++;
            if (area.DisplayId.Value == displayId) index = i;
            else
            {
                var bounds = area.OuterBounds;
                others.Add(new WindowBounds(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height));
            }
        }
        Require(index >= 0 && primaryCount == 1 && others.Count > 0, "双屏探针需要能独立定位的主屏和副屏");
        var areaWork = here.WorkArea;
        var work = new WindowBounds(areaWork.X, areaWork.Y, areaWork.X + areaWork.Width, areaWork.Y + areaWork.Height);
        var actual = new WindowBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
        Require(actual == PairedSeat(work, others, rect.Width, rect.Height, DualScreenProbe.IsSecondary)
            && (expected is null || expected == actual), $"双屏探针窗口尺寸或位置不符：{actual}，工作区 {work}");
        if (_pairedDisplayId is null)
            Log.Info("外壳探针", $"主窗口开在第 {index + 1} 块屏幕（共 {areas.Count} 块，{(here.IsPrimary ? "主屏" : "非主屏")}），"
                + $"工作区 {work.Width}x{work.Height} @ {work.Left},{work.Top}，实际窗口 {actual}，显示器 {displayId}");
        return (displayId, work, others);
    }

    private void RequirePairedCaptureTarget(nint target)
    {
        var (displayId, work, _) = RequirePairedWindow();
        var display = DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(target), DisplayAreaFallback.Nearest);
        Require(Interop.Native.GetWindowRect(target, out var rect), "无法核验双屏弹窗位置");
        Require(!DualScreenProbe.IsSecondary && display.IsPrimary && display.DisplayId.Value == displayId
            && WithinWorkArea(work, new WindowBounds(rect.Left, rect.Top, rect.Right, rect.Bottom)), "实拍目标未完整落在主屏工作区");
    }

    // 副屏宽窗仅取 XAML 渲染图，可向桌面外展开。先试右侧，再试左侧，不能遮挡任何相邻屏。
    private static WindowBounds PairedSeat(WindowBounds work, IReadOnlyList<WindowBounds> others, int width, int height, bool secondary)
    {
        var seat = ScreenPlacement.Centre(work, width, height);
        if (seat.Width <= 0 || seat.Height != height || (!secondary && seat.Width != width))
            throw new InvalidOperationException($"双屏探针工作区 {work.Width}x{work.Height} 放不下 {width}x{height} 窗口");
        var right = seat with { Right = seat.Left + width };
        if (Clear(right)) return right;
        var left = seat with { Left = seat.Right - width };
        if (Clear(left)) return left;
        throw new InvalidOperationException($"双屏探针 {width}x{height} 窗口会遮挡相邻显示器");

        bool Clear(WindowBounds candidate) => !others.Any(other => candidate.Left < other.Right && candidate.Right > other.Left
            && candidate.Top < other.Bottom && candidate.Bottom > other.Top);
    }

    private static bool WithinWorkArea(WindowBounds work, WindowBounds target) =>
        target.Width > 0 && target.Height > 0 && target.Left >= work.Left && target.Top >= work.Top
        && target.Right <= work.Right && target.Bottom <= work.Bottom;

    private void ResizeProbeClient(int width, int height, bool discardOldPixels = false)
    {
        var scale = _root.XamlRoot.RasterizationScale;
        var handle = _window!.Handle;
        Require(Interop.Native.GetClientRect(handle, out var client), "探针无法读取客户区尺寸");
        Require(Interop.Native.GetWindowRect(handle, out var outer), "探针无法读取窗口尺寸");
        // HostWindow 自绘标题栏，AppWindow.ResizeClient 按系统标题栏重复增加了31px。
        // 只按当前真实非客户区差值换算，避免高矮断点和屏外守卫验证了错误尺寸。
        ResizeProbeWindow(
            (int)Math.Round(width * scale) + outer.Width - client.Width,
            (int)Math.Round(height * scale) + outer.Height - client.Height,
            discardOldPixels);
    }

    private void ResizeProbeWindow(int width, int height, bool discardOldPixels = false)
    {
        var flags = Interop.Native.SwpNoZOrder | Interop.Native.SwpNoActivate
            | (discardOldPixels ? Interop.Native.SwpNoCopyBits : 0);
        WindowBounds seat = default;
        if (DualScreenProbe.IsPaired)
        {
            var (_, work, others) = RequirePairedWindow();
            seat = PairedSeat(work, others, width, height, DualScreenProbe.IsSecondary);
        }
        else flags |= Interop.Native.SwpNoMove;
        Require(Interop.Native.SetWindowPos(_window!.Handle, IntPtr.Zero, seat.Left, seat.Top, width, height, flags),
            "探针窗口缩放失败");
        if (DualScreenProbe.IsPaired) RequirePairedWindow(seat);
    }

    private Task SaveProbeScreenAsync(string name, params Popup[] allowedPopups) =>
        SaveProbeScreenAsync(name, deferred: null, allowedPopups);

    private async Task SaveProbeScreenAsync(string name, MotionImageWrites? deferred, params Popup[] allowedPopups)
    {
        if (_window is null) throw new InvalidOperationException("探针窗口尚未创建");
        RequireIslandMatchesClient();
        var lostForeground = false;
        bool HasForeground()
        {
            var foreground = Interop.Native.GetForegroundWindow();
            if (foreground == _window.Handle) return true;
            if (allowedPopups.Length == 0 || !allowedPopups.All(popup => popup.IsOpen && popup.XamlRoot == _root.XamlRoot)) return false;
            Interop.Native.GetWindowThreadProcessId(foreground, out var process);
            var className = new char[128];
            var length = Interop.Native.GetClassName(foreground, className, className.Length);
            return process == (uint)Environment.ProcessId && Interop.Native.GetAncestor(foreground, 3) == _window.Handle
                && new string(className, 0, Math.Max(length, 0)) == "Microsoft.UI.Content.PopupWindowSiteBridge";
        }
        void WatchForeground(bool active) { if (!active && !HasForeground()) lostForeground = true; }
        void RequireForeground() => Require(!lostForeground && HasForeground(), "截图时探针窗口失去前台，不能作为激活画面证据");
        try
        {
            await SettleUnexpectedPopupsAsync(allowedPopups);
            if (DualScreenProbe.IsPaired) RequirePairedWindow();
            if (DualScreenProbe.IsSecondary)
            {
                const string suffix = "-screen.png";
                Require(name.EndsWith(suffix, StringComparison.Ordinal) && allowedPopups.Length == 0, "副屏只允许无弹层的页面渲染图");
                await SaveSettledFrameAsync(_root, name[..^suffix.Length] + "-render.png");
                RequireIslandMatchesClient();
                RequirePairedWindow();
                return;
            }

            if (!HasForeground()) _window.Activate();
            await UntilAsync(HasForeground, attempts: 120);
            _window.FocusChanged += WatchForeground;
            RequireForeground();
            await Task.Delay(300);
            RequireIslandMatchesClient();
            await SettleUnexpectedPopupsAsync(allowedPopups);
            if (DualScreenProbe.IsPaired) RequirePairedWindow();
            RequireForeground();
            // 详情页这类整页背景就是窗口色（EgWindowBrush = Colors.Window = EraseColorRef），边缘校验分不出
            // 页面底色和露出的窗口底色，必然误报；尺寸由 RequireIslandSize 兜底，边缘交给画面本身。
            // 菜单可能用独立 HWND 命中采样点。上面已排除未声明的 XAML 浮层，原生层仍检查进程、根宿主和窗口类。
            var declared = allowedPopups.Length > 0 && allowedPopups.All(popup => popup.IsOpen && popup.XamlRoot == _root.XamlRoot);
            await CompositionPlaybackProbe.SaveScreenAsync(_window, Path.Combine(_options.Paths.LogDirectory, name),
                validateEdges: false, allowOwnedPopups: declared, deferred: deferred);
            RequireForeground();
        }
        finally
        {
            _window.FocusChanged -= WatchForeground;
            RestoreParkedPointer();
        }
    }

    private ShellProbePointer? _parkedPointer;
    private ShellProbePointer? _heldCapturePointer;

    private void RestoreParkedPointer()
    {
        var parked = _parkedPointer;
        _parkedPointer = null;
        parked?.Dispose();
    }

    /// <summary>
    /// 允许正在收起的弹层走完退出动画：菜单、对话框的 Hide 返回时 Popup 往往还在打开列表里，
    /// 立刻判「未声明」会把正常收尾误报成遮挡。真正一直开着的弹层仍会在等待窗口结束后被守卫拒绝。
    /// ToolTip 是悬停/焦点产生的临时表面，不是残留画面；拍屏前先关掉，避免遮住要取的那一格。
    /// </summary>
    private async Task SettleUnexpectedPopupsAsync(Popup[] allowedPopups)
    {
        var allowed = allowedPopups.Cast<object>().ToHashSet();
        for (var attempt = 0; ; attempt++)
        {
            var open = OpenProbePopups();
            var unexpected = open.Where(popup => !allowed.Contains(popup.Identity)).ToArray();
            if (unexpected.Length == 0) return;
            if (attempt >= 15)
            {
                ProbeCaptureGuard.RequireOnlyPopups(open, allowed);
                return;
            }

            if (unexpected.Any(popup => popup.Identity is Popup { Child: ToolTip }))
            {
                CloseToolTipsAndParkPointer();
                if (_parkedPointer is { } parked)
                {
                    await UntilAsync(() => parked.Interruption is not null || parked.ConfirmParking(), attempts: 20);
                    Require(parked.Interruption is null, "截图停放期间用户接管了指针");
                }
            }
            await Task.Delay(100);
        }
    }

    private ProbePopup[] OpenProbePopups() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
        .Where(popup => !IsFocusVisualPopup(popup))
        .Select(popup => new ProbePopup(popup, DescribePopup(popup))).ToArray();

    private void CloseToolTipsAndParkPointer()
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot))
            if (popup.Child is ToolTip { IsOpen: true } tip)
            {
                tip.IsOpen = false;
                popup.IsOpen = false;
            }

        // 不需要系统输入的定向检查只关提示框，仍按相同的弹层遮挡规则验收截图。
        if (DualScreenProbe.IsSecondary || !ShellProbeSections.AllowsPointer(_options.ProbeSections)) return;

        // 真实悬停时，移到标题栏再归还会触发退出。只关闭提示，仍由拍屏前的两轮检查拒绝遮挡。
        if (_heldCapturePointer is { } held)
        {
            Require(held.CheckPosition(), "关闭提示时预览光标已被接管");
            return;
        }

        // 指针停在卡片上时 ToolTip 会重新弹出；先挪到标题栏空白处，让悬停态退出。
        // 原位置留到截图之后还原，否则这次拍屏会把后续悬停/滚动断言所在的指针状态改掉。
        if (_parkedPointer is null && _window is not null && Interop.Native.GetCursorPos(out var at)
            && Interop.Native.GetClientRect(_window.Handle, out var client))
        {
            var target = new Interop.NativePoint { X = client.Width / 2, Y = 8 };
            var pointer = new ShellProbePointer(_window.Handle);
            if (Interop.Native.ClientToScreen(_window.Handle, ref target) && pointer.Park(at, target)) _parkedPointer = pointer;
        }
    }

    // WinUI 的键盘焦点框是一个承载 Rectangle 的 Popup，不参与命中测试。它只是焦点指示，
    // 不遮挡内容：按「未声明弹层」拒绝会把任何带焦点的普通页面误杀（2026-12-02 AniBT 三案）。
    private static bool IsFocusVisualPopup(Popup popup) =>
        popup.Child is Microsoft.UI.Xaml.Shapes.Rectangle && !popup.IsHitTestVisible;

    private void RequireIslandMatchesClient()
    {
        if (_window is null) throw new InvalidOperationException("拍屏前探针窗口尚未创建");
        if (_window.IslandHandle == IntPtr.Zero) throw new InvalidOperationException("拍屏前 XAML 岛尚未创建");
        if (!Interop.Native.GetClientRect(_window.Handle, out var client))
            throw new InvalidOperationException("拍屏前无法读取客户区尺寸");
        if (!Interop.Native.GetClientRect(_window.IslandHandle, out var island))
            throw new InvalidOperationException("拍屏前无法读取 XAML 岛尺寸");
        ProbeCaptureGuard.RequireIslandSize(client.Width, client.Height, island.Width, island.Height);
    }

    /// <summary>声明菜单画面的弹层：父菜单和子菜单可能同时打开，全部算已声明。</summary>
    private Popup[] OpenMenuPopups()
    {
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .Where(popup => popup.Child is DependencyObject child
                && Descendants(child).Any(element => element is MenuFlyoutPresenter or FlyoutPresenter))
            .ToArray();
        return popups;
    }

    private Popup OpenMenuPopup()
    {
        var popups = OpenMenuPopups();
        if (popups.Length != 1)
            throw new InvalidOperationException($"截图声明的是单个菜单，实际打开了 {popups.Length} 个；多级菜单用 OpenMenuPopups()");
        return popups[0];
    }

    /// <summary>
    /// 声明拍屏时允许的弹层。ContentDialog 的遮罩是紧贴在对话框下面的一层独立 Popup
    /// （Rectangle#SmokeLayerBackground），和对话框同属一张画面；只声明对话框本身会把遮罩误报为遮挡。
    /// </summary>
    private Popup[] PopupContaining(DependencyObject element)
    {
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot);
        var index = -1;
        for (var i = 0; i < popups.Count; i++)
        {
            if (popups[i].Child is DependencyObject child && Descendants(child).Contains(element))
            {
                index = i;
                break;
            }
        }
        if (index < 0) throw new InvalidOperationException("截图声明的控件不在任何打开的弹层里");
        var allowed = new List<Popup> { popups[index] };
        if (element is ContentDialog)
        {
            // 遮罩和对话框在打开列表里可能前后相邻，两个方向都认这一层。
            foreach (var neighbor in new[] { index - 1, index + 1 })
            {
                if (neighbor < 0 || neighbor >= popups.Count) continue;
                if (popups[neighbor].Child is Microsoft.UI.Xaml.Shapes.Rectangle { Name: "SmokeLayerBackground" })
                    allowed.Add(popups[neighbor]);
            }
        }
        return allowed.ToArray();
    }

    private static string DescribePopup(Popup popup)
    {
        if (popup.Child is not DependencyObject child) return "未知弹层";
        var dialog = Descendants(child).OfType<ContentDialog>().FirstOrDefault();
        if (dialog is not null)
            return $"{dialog.GetType().Name}「{dialog.Title?.ToString() ?? "无标题"}」";
        if (Descendants(child).Any(element => element is MenuFlyoutPresenter)) return "MenuFlyout";
        if (Descendants(child).Any(element => element is FlyoutPresenter)) return "Flyout";
        // 未声明时把类型之外的线索也带上：WinUI 内部匿名弹层光看类型名分不出是谁。
        var frame = child as FrameworkElement;
        var name = string.IsNullOrEmpty(frame?.Name) ? "" : $"#{frame.Name}";
        var parent = VisualTreeHelper.GetParent(child)?.GetType().Name ?? "无父级";
        var size = frame is null ? "?" : $"{frame.ActualWidth:0}x{frame.ActualHeight:0}";
        return $"{child.GetType().Name}{name}（父={parent}，{size}）";
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    private sealed class Fixture : IDisposable
    {
        public AppSettings Settings { get; } = new();
        public FakeTransport Transport { get; } = new();
        public FakeActions Actions { get; }
        public EmbySession Session { get; }
        public ISettingsService SettingsService { get; }
        public EmbyImageStore Images { get; }
        public FakeCapabilities Capabilities { get; } = new();
        public ISystemLauncher Launcher { get; } = new FakeLauncher();
        public FakeStartup Startup { get; } = new FakeStartup();

        /// <summary>
        /// 探针跑在自己的线程上、没有 UI 队列，所以给一个「就地跑」的实现。<c>HomeViewModel</c> 的实时通道要
        /// 用它把通知排回页面那一头 —— 离线探针里那条通道本来就连不上（实时通道走真 WebSocket，而这里的
        /// FakeTransport 只管假的 HTTP），所以这个实现实际只保证「真要排的时候排得动」。
        /// </summary>
        public IUiDispatcher Dispatcher { get; } = new InlineDispatcher();

        public IServiceProvider Services { get; }
        public Fixture(string root, HttpMessageHandler? moviePilotTransport = null, HttpMessageHandler? aniBtTransport = null,
            DeviceIdentity? device = null)
        {
            Settings.Servers.Clear();
            // 探针绝大多数场景要两台服务器同时在线；聚合模式在设置里默认关着，所以这里显式打开。
            // 非聚合模式的收口由单测与「服务器页」那一条探针单独核对。
            Settings.AggregateMode = true;
            // 普通离线夹具不再预设显示模式（2026-12-21 沉浸模式退役，外壳只剩商店侧边栏版式）。
            Settings.Ui.ShowHomeBanner = false;
            var paths = new AppPaths(root);
            paths.EnsureCreated();
            var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
            var vault = new CredentialVault(PassthroughSecretProtector.Instance);
            SettingsService = new SettingsService(store, Settings);
            Actions = new FakeActions();
            Session = new EmbySession(Settings, store, vault, device ?? DeviceIdentity.Create("offline-shell", "test"), Transport);
            Images = new EmbyImageStore(Session, Path.Combine(root, "images"));
            var moviePilot = new MoviePilotService(new MoviePilotClient(moviePilotTransport ?? new RejectNetwork()),
                new MoviePilotCredentials(PassthroughSecretProtector.Instance), Settings);
            Services = new ServiceCollection().AddSingleton(Session).AddSingleton(SettingsService).AddSingleton(paths)
                .AddSingleton(new Momoka.AniBt.AniBtClient(aniBtTransport ?? new RejectNetwork()))
                .AddSingleton<Momoka.AniBt.AniBtService>()
                // 按接口注册，不按 FakeCapabilities：页面解析的是 IServerCapabilities，而泛型参数写死之后
                // 注册进去的就是那个具体类型。
                .AddSingleton(Images).AddSingleton<IServerCapabilities>(Capabilities).AddSingleton(vault).AddSingleton(moviePilot)
                .AddSingleton<BrowseSnapshotStore>()
                // 搜索页的「MoviePilot 资源」这一格会去取本次运行内的结果缓存；正式外壳里也是单例。
                .AddSingleton<Momoka.Shell.ViewModels.MoviePilotResourceSearchCache>()
                // 订阅详情页现在要交一份 YouTube 会话（预告共用登录态）；探针不建 WebView2 环境，
                // 只把服务登记齐，页面解析得到即可。
                .AddSingleton(_ => new Media.YouTubeSession(
                    Path.Combine(root, "webview2", "youtube"), () => Settings.Network.ProxyServer))
                .AddSingleton(_ => new Media.DetailHeroCache(Session))
                .AddSingleton<RemovedMedia>()
                .AddSingleton<HiddenWatchedMedia>()
                .AddSingleton<Momoka.Shell.Services.FnNasLibraryRemovalService>()
                .AddSingleton<ISecretProtector>(PassthroughSecretProtector.Instance)
                .AddSingleton<IShellActions>(Actions).AddSingleton(Launcher).AddSingleton<IStartupRegistration>(Startup)
                .AddSingleton(Dispatcher)
                .BuildServiceProvider();
        }
        public async Task SelectAsync(string host = "a.invalid", string user = "user", MediaServerKind kind = MediaServerKind.Emby)
        {
            var server = new ServerProfile { Name = host, Url = $"https://{host}/media", ServerKind = kind };
            var account = new AccountProfile
            {
                Username = user,
                UserId = user,
                ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("offline-fixture-token")
            };
            server.Accounts.Add(account);
            Settings.Servers.Add(server);
            Require(await Session.TryRestoreAsync(server, account, CancellationToken.None), "假身份恢复失败");
        }

        // 只有成功返回后，调用方的 using 才接手释放夹具。
        public async Task<Fixture> SelectDefaultAsync()
        {
            try
            {
                await SelectAsync();
                return this;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public LibraryRequest LibraryRoot(string title, string id, string? collectionType = null, EmbySessionScope? source = null) => new()
        {
            Services = Services,
            Title = title,
            ParentId = id,
            CollectionType = collectionType,
            Source = source
        };

        public LibraryRequest LibraryFolder(string title, string id) =>
            LibraryRoot(title, id) with { ParentType = EmbyItemType.Folder };

        public LibraryViewModel Library(string term = "first")
        {
            var vm = new LibraryViewModel();
            vm.Attach(LibraryRequest.Search(Services, term), Actions, SettingsService, Session, Images, Capabilities);
            return vm;
        }
        public DetailViewModel Detail()
        {
            var vm = new DetailViewModel();
            vm.UseHeroCache(Services.GetRequiredService<Media.DetailHeroCache>());
            vm.Attach(DetailRequest.For(Services, Series()), Actions, SettingsService, Session, Images);
            return vm;
        }
        public void Dispose()
        {
            Session.Dispose();
            (Services as IDisposable)?.Dispose();
        }
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new InvalidOperationException("离线探针禁止真实网络"));
    }

    /// <summary>
    /// <see cref="IUiDispatcher"/> 的就地版：两个成员都当场执行。探针线程就是它自己的「UI 线程」，没有队列可排。
    /// </summary>
    private sealed class InlineDispatcher : IUiDispatcher
    {
        public bool Post(Action work)
        {
            work();
            return true;
        }

        public void Run(Action work) => work();
    }

    private static HttpResponseMessage Picture(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    // 图片按请求取值且优先于条目和查询参数。其他路径返回 null 时沿用标准应答。
    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> WithImages(
        Func<string, byte[]> image, Func<HttpRequestMessage, string, HttpResponseMessage?> other, string? getOnlyMessage = null) =>
        (request, _) =>
        {
            if (getOnlyMessage is not null) Require(request.Method == HttpMethod.Get, getOnlyMessage);
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(path.Contains("/Images/", StringComparison.Ordinal)
                ? Picture(image(path)) : other(request, path) ?? FakeTransport.Standard(request));
        };

    private sealed class FakeTransport : HttpMessageHandler
    {
        internal bool AllowPlexProfile { get; set; }
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Reply { get; set; }
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Require(request.RequestUri!.Host.EndsWith(".invalid", StringComparison.Ordinal)
                || AllowPlexProfile && request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == "https://plex.tv/api/v2/user",
                "探针拒绝真实网络目标");
            Requests.Add(request.Method.Method + " " + request.RequestUri.PathAndQuery);
            return Reply?.Invoke(request, cancellationToken) ?? Task.FromResult(Standard(request));
        }
        internal static HttpResponseMessage Standard(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Views", StringComparison.Ordinal)) return Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 });
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal)) return Json(new { ServerName = "离线服务器", Version = "4.10.1.0" });
            if (path.Contains("/Images/", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path.EndsWith("/Seasons", StringComparison.Ordinal)) return Json(new { Items = new[] { Season("a"), Season("b") } });
            if (path.EndsWith("/Episodes", StringComparison.Ordinal))
            {
                var season = Query(request, "SeasonId") ?? "a";
                return Json(new { Items = new[] { Episode(season) } });
            }
            if (path.EndsWith("/Similar", StringComparison.Ordinal)) return Items(0, 0);
            if (path.EndsWith("/Items/show", StringComparison.Ordinal)) return Json(Series());
            if (path.Contains("/Items/ep-", StringComparison.Ordinal)) return Json(Episode(path.Split("ep-")[1]));
            if (path.Contains("PlayedItems", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (path.EndsWith("/Items", StringComparison.Ordinal)) return Items(2, 2);
            return Json(Array.Empty<object>());
        }
    }

    private static string? Query(HttpRequestMessage request, string name) => request.RequestUri!.Query.TrimStart('?')
        .Split('&').Select(value => value.Split('=', 2)).Where(pair => pair.Length == 2 && pair[0].Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(pair => Uri.UnescapeDataString(pair[1])).FirstOrDefault();
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Items(int count, int total, string prefix = "item") => Json(new
    {
        Items = Enumerable.Range(0, count).Select(index => new EmbyItem { Id = prefix + index, Name = prefix + index, Type = EmbyItemType.Movie }).ToArray(),
        TotalRecordCount = total
    });
    private static EmbyItem Series() => new() { Id = "show", Name = "离线测试剧集", Type = EmbyItemType.Series };
    private static EmbyItem Season(string id) => new() { Id = id, Name = "第 " + id + " 季", Type = EmbyItemType.Season, SeriesId = "show", IndexNumber = id == "a" ? 1 : 2 };
    private static EmbyItem Episode(string season) => new()
    { Id = "ep-" + season, Name = "离线单集 " + season, Type = EmbyItemType.Episode, SeriesId = "show", SeasonId = season, IndexNumber = 1 };

    private sealed class FakeCapabilities : IServerCapabilities
    {
        public MediaServerKind ServerKind { get; set; }
        public bool IsConnected { get; set; } = true;

        /// <summary>多来源探针要能拨「通用界面」，好核服务端管理入口整组收起。</summary>
        public ServerInterfaceFlavor InterfaceFlavor { get; set; } = ServerInterfaceFlavor.Emby;

        /// <summary>假服务器报的账号身份。设置页左栏那一组的显隐靠它拨；可写，好让一条探针走两种账号。</summary>
        public bool? IsAdministrator { get; set; } = true;

        /// <summary>服务器插件页；空表时设置左栏只有固定三段。</summary>
        public IReadOnlyList<ServerSettingsPluginPage> AdminPages { get; set; } = [];

        /// <summary>多服务器探针用的在线来源表；空表沿用单服务器路径。</summary>
        public IReadOnlyList<ServerSettingsSource> Sources { get; set; } = [];

        /// <summary>假服务器报的版本。照用户那一台 4.10.1.0 —— 排序里的「导演」（4.9.0.48 起）、
        /// 「上次发布集日期」（4.9.0.17 起）与筛选里的「重制」（4.9.0.42 起）都靠它才放得出来。</summary>
        public Version? ServerVersion => new(4, 10, 1, 0);
        public Task<IReadOnlyList<ServerSettingsPluginPage>> GetAdminMenuPagesAsync(CancellationToken token = default) =>
            Task.FromResult(AdminPages);
        public Task ProbeAsync(CancellationToken token = default) => Task.CompletedTask;
    }
    private sealed class FakeLauncher : ISystemLauncher
    {
        public void OpenFolder(string path) => throw new InvalidOperationException("探针不打开外部程序");
        public void OpenUrl(string url) => throw new InvalidOperationException("探针不打开外部程序");
    }

    /// <summary>
    /// 假的启动项：探针绝不能真写 HKCU 里那条开机自启 —— 那会在跑探针这台机器上留下一条真的启动项。拨一下只
    /// 记在内存里，并照真实实现那样「写完读回来」，好让用例验得动「写进去了没有」这条线。
    /// </summary>
    private sealed class FakeStartup : IStartupRegistration
    {
        /// <summary>这一台机器上办不办得到。置假就是打包安装那一档，设置页上那一行该整个不显示。</summary>
        public bool Available { get; set; } = true;

        /// <summary>置真时 <see cref="Apply"/> 什么都不改，模拟组策略或安全软件挡下 —— 走「开关拨回去」那条路。</summary>
        public bool Refuse { get; set; }

        public bool IsEnabled { get; private set; }

        /// <summary>拨过哪几档，按次序。探针拿它验「拨一下真写下去了没有」。</summary>
        public List<bool> Requests { get; } = [];

        public bool Apply(bool enabled)
        {
            Requests.Add(enabled);
            if (Refuse) return false;

            IsEnabled = enabled;
            return true;
        }
    }

    private sealed class FakeActions : IShellActions, IJellyfinProbeClipboardOwner
    {
        public JellyfinProbeClipboard MediaInfoClipboard { get; } = new();
        public int Plays { get; private set; }
        public bool HasPendingVideoQueue { get; set; }
        public bool CanResumeVideoQueue { get; set; }
        public Momoka.Media.PlexMenuCapabilities? PlexMenu { get; set; }
        public Momoka.Media.PlexMenuCapabilities? PlexMenuFor(EmbySessionScope scope) => PlexMenu;
        public int QueueCommands { get; private set; }
        public Task ResumeVideoQueueAsync()
        {
            QueueCommands++;
            return Task.CompletedTask;
        }
        public void ClearVideoQueue() => QueueCommands++;
        public (EmbyItem Item, EmbyItem? Parent, PlaybackChoice? Choice, IReadOnlyList<EmbyItem>? Episodes)? LastPlayback { get; private set; }
        public int Opened { get; private set; }
        public Action<EmbyItem>? CaptureOpen { get; set; }
        public Action<EmbyItem, IReadOnlyList<EmbyItem>?>? CapturePlay { get; set; }
        public void OpenItem(EmbyItem item)
        {
            Opened++;
            CaptureOpen?.Invoke(item);
        }
        public Task PlayAsync(EmbyItem item, EmbyItem? parent = null, PlaybackChoice? choice = null, IReadOnlyList<EmbyItem>? episodes = null)
        {
            Plays++;
            LastPlayback = (item, parent, choice, episodes);
            if (CapturePlay is { } capture) { capture(item, episodes); return Task.CompletedTask; }
            throw new InvalidOperationException("探针禁止播放");
        }
        public Action<string, InfoBarSeverity>? CaptureNotify { get; set; }
        public void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational) => CaptureNotify?.Invoke(message, severity);
        public void ReportMarkedWatched(EmbyItem item) { }
        public Action<EmbyItem?>? FavoritesChanged { get; set; }
        public void RefreshFavorites(EmbyItem? changed = null) => FavoritesChanged?.Invoke(changed);
        public bool TryOpenLibrary(string id, EmbySessionScope? source = null) => false;
        public void OpenGenre(string genre, EmbySessionScope? source = null) { }
        public void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null) { }
        public ServerProfile? SignInServer { get; private set; }
        public bool SignInNewAccount { get; private set; }
        public void OpenSignIn(ServerProfile? server = null, bool newAccount = false)
        {
            SignInServer = server;
            SignInNewAccount = newAccount;
        }
        public (ServerProfile Server, AccountProfile? Account)? SwitchedProfile { get; private set; }
        public Task SwitchProfileAsync(ServerProfile server, AccountProfile? account)
        {
            SwitchedProfile = (server, account);
            return Task.CompletedTask;
        }
        public Action<TitleStrip>? TitleStripChanged { get; set; }
        public void SetTitleStrip(TitleStrip strip) => TitleStripChanged?.Invoke(strip);
        public Action? HomeHeaderChanged { get; set; }
        public void RefreshHomeHeader() => HomeHeaderChanged?.Invoke();
        /// <summary>「更多」菜单的能力补齐探针要拨这几档：开机探测是异步的，菜单先开、能力后到。</summary>
        public bool MoviePilotEnabled { get; set; }
        public Func<EmbySessionScope, ItemMenuPermissions>? MenuPermissions { get; set; }
        public Func<EmbySessionScope, EmbyItem, IReadOnlyList<Momoka.FnNas.FnNasVersion>, string?, CancellationToken, Task<Momoka.FnNas.FnNasRemovalReceipt>>? FnNasRemove { get; set; }
        public bool FnNasRemovalAvailable => FnNasRemove is not null;
        public Task<Momoka.FnNas.FnNasRemovalReceipt> RemoveFnNasLibraryItemAsync(EmbySessionScope scope, EmbyItem item, IReadOnlyList<Momoka.FnNas.FnNasVersion> versions,
            string? mediaGuid, CancellationToken cancellationToken = default) =>
            (FnNasRemove ?? throw new InvalidOperationException("离线移出能力尚未附加"))(scope, item, versions, mediaGuid, cancellationToken);
        public (EmbySessionScope Scope, EmbyItem Item)? LastLibrarySettings { get; private set; }
        public void OpenFnNasLibrarySettings(EmbySessionScope scope, EmbyItem item) => LastLibrarySettings = (scope, item);
        public (EmbySessionScope Scope, EmbyItem Item)? LastLibraryFiles { get; private set; }
        public void OpenFnNasLibraryFiles(EmbySessionScope scope, EmbyItem item, FrameworkElement owner, Action? changed) =>
            LastLibraryFiles = (scope, item);
        public ItemMenuPermissions MenuPermissionsFor(EmbySessionScope scope) => MenuPermissions?.Invoke(scope) ?? default;
        public event EventHandler? MoviePilotAvailabilityChanged;
        public void RaiseMoviePilotAvailabilityChanged() => MoviePilotAvailabilityChanged?.Invoke(this, EventArgs.Empty);
        public void OpenMoviePilotMedia(Momoka.MoviePilot.MoviePilotMedia media, Momoka.MoviePilot.MoviePilotSubscription? subscription = null) { }
        public void SearchMoviePilotVersions(EmbyItem item) { }
        public void SearchAniBtVersions(EmbyItem item) { }
        public bool MoviePilotMediaManagementEnabled { get; set; }
        public bool MoviePilotSmartReorganizeEnabled { get; set; }
        public void ShowMoviePilotHistoryAction(Momoka.Emby.EmbySessionScope scope, Momoka.Emby.EmbyItem item, Momoka.MoviePilot.MoviePilotHistoryAction action) { }
        public void ShowMoviePilotReorganize(Momoka.MoviePilot.MoviePilotTransferContext context) { }
        public void ShowAniBtScrape(EmbySessionScope scope, EmbyItem item) { }
        public void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) { }
    }
}
