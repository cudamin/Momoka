using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Security;
using Momoka.Theming;
using Momoka.Updates;

namespace Momoka.Shell.ViewModels;

// 设置卡片：播放器、播放行为、字幕、音频输出、主页与详情界面。

public sealed partial class SettingsViewModel : PageViewModel
{
    // ── Cards ────────────────────────────────────────────────────────────────────────────────────────

    // 2026-10-11 一天数改：先「把播放器移到视频输出里」，再「移回侧边栏」，然后「把渲染管线移到视频输出、
    // 播放器卡分区」，再「两个功能合在一起，播放后端为内置时隐藏外置相关」—— 外置播放器分区并回播放器卡，
    // 路径与 IPC 两行只有外部后端才构造（重建不写回偏好，切回外部后端恢复原值）。渲染管线行归视频输出
    // 「基础输出」卡 —— 与图形接口的显隐联动随行过去，切管线在那一行自己的 after 里重建它所在的卡（那次
    // 重建从此发生在行自己的卡上，探针钉着这条路）；当日早些时候自成分区卡的截图，随「截图分区移到播放
    // 行为里」搬去了播放行为分类。左栏排序同日重排，播放器不再是第一张卡（见 CardCategories）。
    private SettingSection PlayerCard()
    {
        var rows = new List<SettingRow>
        {
            Pick("播放后端", "决定用程序内嵌的 libmpv 播，还是启动电脑里独立安装的 mpv.exe。切换后保留各自的管线与参数，下次播放生效",
                Backends, () => Settings.Mpv.Backend, value => Settings.Mpv.Backend = value,
                EqualityComparer<MpvBackendKind>.Default, after: RefreshPlayerBackend)
        };
        if (Settings.Mpv.Backend == MpvBackendKind.ExternalMpv)
        {
            // 认证只经过核验了服务端进程身份的管道。关闭进度不关闭这个启动必需通道；失败就停止，
            // 不退回命令行或临时明文文件。它仍然信任所选程序和同一 Windows 用户下的代码。
            rows.Add(PathBox("mpv.exe 路径", "mpv.exe 路径", () => Settings.Mpv.ExecutablePath, value => Settings.Mpv.ExecutablePath = value,
                "只有「外部 mpv.exe」后端需要它。访问令牌通过核验进程身份的管道传递，不放进命令行或临时文件；"
                    + "无法建立安全通道就停止起播。请只选择可信的 mpv.exe，同一 Windows 用户下的恶意程序仍可能窃取凭据。"));

            rows.Add(Toggle("启用 IPC 进度通道", "关掉后不读取或上报进度，也不提供客户端控制；安全起播和退出仍需管道", () => Settings.Mpv.EnableIpc, value => Settings.Mpv.EnableIpc = value, after: RefreshSubtitleTranslationAvailability));
        }
        return new SettingSection("播放器", "播放器", "用程序里内置的播放器播，还是调起独立的 mpv.exe 来播。", rows);
    }

    /// <summary>
    /// 播放后端那一行的 after：先重建这一行自己住的播放器卡（外置两行随值进出，与渲染管线行重建自己那
    /// 张卡同一条路），再走视频卡与自定义 mpv.conf 的联动。
    /// </summary>
    private void RefreshPlayerBackend()
    {
        var index = Sections.ToList().FindIndex(section => section.Title == "播放器");
        if (index >= 0) Sections[index].UpdateRows(PlayerCard().Rows);
        RefreshVideoBackend();
        RefreshDanmakuRows();
        RefreshDanmakuAvailability();
        RefreshSubtitleTranslationAvailability();
    }

    /// <summary>
    /// 播放器卡之后的分区卡：<b>内置播放器后端就建卡</b>（用户令 2026-10-16「播放后端选择内置播放器时自定义
    /// mpv.conf 不自动隐藏」）。卡里那一项只在独占模式下可选；集成模式下它固定为关，那一行换成只读文字
    /// （判定在 Core 的 <see cref="MpvCustomConfig.IsAvailable"/>，与视频输出卡上「图形接口」在集成模式下的做法
    /// 同一条路）。外部后端整张卡收起，因为那时读的是 mpv.exe 自己的配置。下次播放生效。
    /// </summary>
    private SettingSection CustomMpvConfigCard()
    {
        var rows = new List<SettingRow>();
        if (MpvCustomConfig.IsAvailable(Settings.Mpv))
        {
            rows.Add(Toggle("启用自定义 mpv.conf", "读取指定文件中的音视频参数，覆盖本程序的常规播放设置；窗口与播放控制仍由 Momoka 管理。",
                () => Settings.Mpv.CustomConfigEnabled, value => Settings.Mpv.CustomConfigEnabled = value,
                after: RefreshVideoBackend));
            if (Settings.Mpv.CustomConfigEnabled)
                rows.Add(PathBox("mpv.conf 路径", "选择并粘贴 mpv.conf 的完整路径",
                    () => Settings.Mpv.CustomConfigPath, value => Settings.Mpv.CustomConfigPath = value,
                    "支持带引号的路径。文件内的 ~~/ 指向配置所在目录；不自动载入该目录的 input.conf 和脚本。"));
        }
        else
        {
            // 集成模式：不读外部配置文件，这一项固定关闭。只读文字展示有效值，不动用户存着的偏好 ——
            // 切回独占模式时原来那个开关和路径都还在（隐藏/不可用不清空偏好）。
            rows.Add(Fact("启用自定义 mpv.conf",
                "集成模式不读取外部配置文件，这一项固定关闭；切成独占模式后可以选择。", UiText.Translate("关")));
        }
        return new SettingSection("播放器", "自定义 mpv.conf",
            "内置播放器可用；只有独占模式会读取这个文件，下次播放生效。", rows);
    }

    private void RefreshCustomMpvConfig()
    {
        var index = Sections.ToList().FindIndex(section => section.Title == "自定义 mpv.conf");
        if (MpvCustomConfig.IsBuiltInBackend(Settings.Mpv))
        {
            if (index >= 0) Sections[index].UpdateRows(CustomMpvConfigCard().Rows);
            else Sections.Insert(Sections.ToList().FindIndex(section => section.Title == "播放器") + 1, CustomMpvConfigCard());
        }
        else if (index >= 0) Sections.RemoveAt(index);
        ShowCategory(SelectedCategory);
    }

    /// <summary>播放行为分类的第三张分区卡（用户令 2026-10-11「截图分区移到播放行为里」；当日早些时候它
    /// 还是播放器分类在播放器卡之后的分区卡，「参考文档新增自定义选项」令下诞生。同日再令「默认要用png」
    /// 「开无损后下面的压缩和质量自动隐藏」「PNG（默认）排第一个 jpg第二webp第三，另外两个删掉」与
    /// 「jpg呢？不用压缩吗？」）。</summary>
    private SettingSection ScreenshotCard()
    {
        var mpv = Settings.Mpv;
        var rows = new List<SettingRow>
        {
            // 「在设置中新增截图保存目录」（用户令 2026-09-29）。空 = 装机落点，裁决在 Core 的
            // AppPaths.ResolveScreenshotDirectory。每敲一键提交一次（SettingTextRow 的节奏），所以这里只做
            // 三件不要钱的事：写设置、刷新「关于」卡那行读数、把裁决后的目录推给正在播的那部 ——
            // 建目录不在这一档（会把路径的每个前缀都建成文件夹），它归启动和「关于」卡的「打开」。
            PathBox("截图保存目录", "例如 D:\\影屏截图", () => mpv.ScreenshotDirectory, value =>
            {
                mpv.ScreenshotDirectory = value;
                AnnounceScreenshotDirectory();
            }, "播放器右键菜单 →「截屏」里三档截图存到这儿，文件名是片名、播放时间和序号。留空用装机落点（数据目录下的 "
                + "screenshots 文件夹）；改完当场生效，正播着的那部也从下一张截图起落进新目录"),

            // 截图画质是参考 mpv 配置里那组参数（webp 质量 85／压缩 6、jpg 质量 100、不标记色彩空间），默认格式按
            // 用户令用 png。每一行写完盘就把整组推给正在播的那部（PushScreenshotOptions），不猜哪条变了 ——
            // 运行中的播放器上「不推」就是「保持我上一分钟发的那条」。范围常量与夹取在 Core 的
            // MpvBaseline.ScreenshotOptions，滑块只是同一套数字的控件端。
            Mpv("截图格式", MpvBaseline.ScreenshotFormats, () => mpv.ScreenshotFormat,
                value => mpv.ScreenshotFormat = value, "screenshot-format",
                "装机默认 png。选 WebP 出现无损、质量与压缩，选 JPG 出现质量；其余格式用 mpv 自己的默认。",
                RefreshScreenshotCard),
            Toggle("色彩空间标记", "默认关。关着或格式不支持时，mpv 把画面转成 sRGB 再落盘，HDR 片源的截图因此是 sRGB 图。",
                () => mpv.ScreenshotTagColorspace, value => mpv.ScreenshotTagColorspace = value,
                "screenshot-tag-colorspace", PushScreenshotOptions),
        };

        // 各格式的画质行只在该它们在场的时候在场（用户令「开无损后下面的压缩和质量要是没用了就自动隐藏」，
        // 同一原则顺着推到格式：不是 WebP，三行整个没用）：换格式或拨无损由各自行的 after 原地更新从属行 ——
        // 与渲染管线行重建基础输出卡同一条机制（那条路径有探针钉着）。
        if (string.Equals(mpv.ScreenshotFormat, MpvBaseline.ScreenshotOptions.WebpFormat, StringComparison.OrdinalIgnoreCase))
        {
            rows.Add(Toggle("WebP 无损", "画质一点不损，文件大得多；开启时下面两行收起来。",
                () => mpv.ScreenshotWebpLossless, value => mpv.ScreenshotWebpLossless = value,
                "screenshot-webp-lossless", RefreshScreenshotCard));
            if (!mpv.ScreenshotWebpLossless)
            {
                rows.Add(Slider("WebP 质量", MpvBaseline.ScreenshotOptions.MinimumQuality, MpvBaseline.ScreenshotOptions.MaximumQuality, 5,
                    () => mpv.ScreenshotWebpQuality, value => mpv.ScreenshotWebpQuality = (int)value,
                    "越高越接近原画面、文件越大。", "screenshot-webp-quality", PushScreenshotOptions));
                rows.Add(Slider("WebP 压缩", MpvBaseline.ScreenshotOptions.MinimumCompression, MpvBaseline.ScreenshotOptions.MaximumCompression, 1,
                    () => mpv.ScreenshotWebpCompression, value => mpv.ScreenshotWebpCompression = (int)value,
                    "越高编码越慢，也影响画质。", "screenshot-webp-compression", PushScreenshotOptions));
            }
        }
        else if (string.Equals(mpv.ScreenshotFormat, MpvBaseline.ScreenshotOptions.JpegFormat, StringComparison.OrdinalIgnoreCase))
        {
            rows.Add(Slider("JPG 质量", MpvBaseline.ScreenshotOptions.MinimumQuality, MpvBaseline.ScreenshotOptions.MaximumQuality, 5,
                () => mpv.ScreenshotJpegQuality, value => mpv.ScreenshotJpegQuality = (int)value,
                "越高越接近原画面；mpv 自己的默认是 90。", "screenshot-jpeg-quality", PushScreenshotOptions));
        }

        return new SettingSection("播放行为", "截图",
            "播放器右键菜单 →「截屏」里三档截图的落点与画质。改完当场生效：正播着的那部从下一张截图起照新值落盘。",
            rows);
    }

    /// <summary>截图格式或无损开关变了，当场重建这张卡：WebP 三行按条件进出场（同渲染管线行重建基础输出卡）。
    /// 更新之外还要推一遍 —— 换成 WebP 要把三条带值发出去、拨无损要把新状态发出去，运行中的播放器上
    /// 「不推」就是「保持我上一分钟发的那条」。</summary>
    private void RefreshScreenshotCard()
    {
        var index = Sections.ToList().FindIndex(section => section.Title == "截图");
        if (index >= 0) Sections[index].UpdateRows(ScreenshotCard().Rows);
        ShowCategory(SelectedCategory);
        PushScreenshotOptions();
    }

    /// <summary>截图画质各行共用的「推给正在播的那部」：整组发，没在播就是无事可做。</summary>
    private void PushScreenshotOptions() => _ = PushScreenshotOptionsAsync();

    private async Task<bool> PushScreenshotOptionsAsync()
    {
        if (_pushScreenshotOptions is null) return true;
        try
        {
            await _pushScreenshotOptions().ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            Report(UiText.Translate("当前播放的截图选项未完全更新"), error);
            return false;
        }
    }

    private IReadOnlyList<SettingSection> PlaybackSections()
    {
        var playback = Settings.Playback;

        // 2026-10-27 拆卡（用户令「其他页也拆一下」）：原来十四行挤在一张卡里，「一集放完接不接下一集」和
        // 「→ 键跳几秒」隔着半屏。按「这一行在回答哪个问题」分成播放行为、跳转与步长、音轨三张；2026-11-24
        // 用户令把四颗方向键的步长搬到快捷键页、挂在各自的行下面，剩下播放行为与音轨两张（另有下面的资源筛选、截图）。
        var behaviorRows = new List<SettingRow>
        {
            Toggle("向服务器汇报播放进度", "关闭后服务器不再记录本次播放进度", () => playback.ReportProgressToServer, value => playback.ReportProgressToServer = value),
            Toggle("从服务器保存的位置继续", "关掉后每次都从片头放起", () => playback.ResumeFromSavedPosition, value => playback.ResumeFromSavedPosition = value),
            Toggle("自动播放下一集", "一集放完自动接下一集，本季放完退出播放", () => playback.AutoPlayNextEpisode, value => playback.AutoPlayNextEpisode = value),

            // 「在设置中新增一个开始播放后自动全屏的功能」（用户的话，2026-09-13）。这一行只影响「下一个
            // 播放怎么开始」，改完当场生效 —— 设置页里改这一下，播放器那一头下一次起播就认新的了（现读
            // 同一个设置），所以没有 ShellPrefs 那一句：那个东西是给「已经摆在屏上的东西要重排」用的
            // （主页、图片预算），这一行底下没有已经摆着的东西要动。
            // 「用独立窗口播放」那一行曾在这附近（2026-09-13～2026-09-19）：行为并入独占模式后开关随令
            // 删除；同日独立控制窗也随令退场，独占模式以视频窗里的 uosc 为唯一控制面 ——
            // 见 PlayerViewModel.HeadlessPlayback。
            Toggle("开始播放后自动全屏", "起播时自动进全屏，不用再按 F。只在起播那一下：连播的下一集不会把你顶出全屏，"
                + "按 F 退出后也不会被下一集顶回去",
                () => playback.AutoFullscreenOnPlayback, value => playback.AutoFullscreenOnPlayback = value),

            // 「非前台窗口无法点击画面播放/暂停」不在设置页：用户令 2026-11-20 把入口放到播放页右键菜单的
            // 「导航」组（2026-12-11 改名并反向、默认打开；见 PlayerMenuCatalog.Root 的同名行，两条管线共用）。
            // 值仍存在 PlaybackSettings 里，跨重启保留；恢复默认／恢复配置整组抄 Playback 时跟着回默认，
            // 正在播的独占窗口由 ShellPrefs.ApplyActivationClick 推给 uosc。

            // 「调整窗口大小后继续播放」那一行 2026-11-08 按用户令删掉了（「在设置中删掉这个选项，固定设置为打开」）：
            // 拖边收尾一律接着放，那一档没有第二个答案，所以设置页不再给它一行。拖动开始时先冻住那一半照旧
            // （判据在 Core 的 ResizeFreeze.Freezes），只对集成模式有效 —— 独占模式的窗口归 mpv 自己管。

            Number("标记已观看阈值（%）", 50, 100, () => playback.MarkWatchedPercent, value => playback.MarkWatchedPercent = value,
                "放到这个百分比以上，这一条就算看过"),

            // 国漫单独一档（「新增国漫播放进度自定义百分比标记已看」，用户令 2026-09-26）：命中的判定在 Core 的
            // DonghuaRule（类型：动画 ∧ 发行公司带腾讯/哔哩哔哩），这里只管数值。现读设置，下一次播放结束就认。
            Number("国漫标记已观看阈值（%）", 50, 100, () => playback.DonghuaMarkWatchedPercent, value => playback.DonghuaMarkWatchedPercent = value,
                "类型为动画、发行公司带腾讯、哔哩哔哩、优酷或爱奇艺的片子单独按这一档算，不吃上面那行的值"),
            Number("续播自动快退（秒）", 0, 120, () => playback.ResumeRewindSeconds, value => playback.ResumeRewindSeconds = value,
                "每次从保存位置续播时自动往前多退回几秒，方便接上上下文；0 为不快退"),
            Choice("跳过片头片尾", SkipModes, () => playback.SkipSections, value => playback.SkipSections = value,
                "优先用服务器识别出的片头片尾（Emby 的章节标记、Jellyfin 的媒体段、Plex 的标记）；"
                + "服务器只标了其中一类时，缺的那一类由播放器按文件章节补。同一段两边都标了时以服务器为准")
        };

        var trackRows = new List<SettingRow>
        {
            // 音轨语言优先级, the same drop-down as the 字幕 card's since 2026-09-22（「给音轨新增语言优先级和格式
            // 优先级」——语言这栏跟字幕一样改成勾选下拉）. It was a single-pick up to v9, which could not express
            // 「日语 > 粤语 > 英语」 at all; an empty list is 「跟随服务器默认音轨」. Unlike 字幕, 音轨 keeps 普通话／粤语
            // in the menu —— they name a spoken variant, which is exactly an 音轨 distinction.
            LanguagePriority("音轨语言优先级", "未指定，跟随服务器默认音轨", () => playback.AudioLanguages, value => playback.AudioLanguages = value,
                "勾选语言并排序（拖动或箭头换次序），越靠上越优先。空着就是「跟随服务器默认音轨」。"
                    + "「其他语言」这类兜底项对音轨同样代表「前面都没有时，有一条别的语言的总比没有好」。下次播放生效"),

            // 音轨格式筛选（「给音轨新增语言优先级和格式优先级」，2026-09-22）：语言选完之后，在同一语言那批轨里按
            // 编码／声道的关键词再挑一遍。和字幕标题筛选、视频文件名筛选同一套控件与有序优先级（KeywordRules），只是它看的
            // 是 TrueHD／DTS-HD／Atmos／7.1／5.1 这些格式词。出厂几条常见词都设成默认（不生效）。
            KeywordRules("音轨格式筛选", () => playback.AudioFormatRules, value => playback.AudioFormatRules = value,
                "按语言选出候选音轨后，再按编码或声道关键词排序：优先＝含该词排前头，候补＝排到最后（同语言只剩它时仍会保留）。"
                    + "预置 Atmos、TrueHD、DTS-HD、DTS、FLAC、7.1、5.1，可自定义添加。格式筛选仅在同一语言内部生效，不越过语言优先级。下次播放生效")
        };

        return
        [
            new SettingSection("播放行为", "播放行为",
                "断点续播、续播快退、进度上报、连播、自动全屏、已看阈值与跳过片头片尾。", behaviorRows),
            new SettingSection("播放行为", "音轨",
                "选哪条音轨：先按语言挑，再在同一语言里按编码与声道挑。", trackRows)
        ];
    }

    /// <summary>
    /// 播放行为分类的第二张分区卡（用户令 2026-10-11「播放行为里分三个分区…一个是资源筛选」）：一部片子挂
    /// 多版本时挑哪一版 —— 媒体源排序与视频文件名筛选从播放行为卡搬过来凑成这一张，行与说明原样照搬。
    /// 音轨那两行没有跟着来：它们挑的是一部片子<b>里面</b>的轨，不是多版本之间的那一版，归播放行为。
    /// </summary>
    private SettingSection ResourceFilterCard()
    {
        var playback = Settings.Playback;
        return new SettingSection("播放行为", "资源筛选",
            "一部片子有多个版本（多个文件）时挑哪一版：媒体源按什么次序排，默认播的那一版按文件名里的词筛。",
        [
            // 媒体源排序（2026-09-24）：一个条目挂多版本时详情页媒体源行、播放器版本菜单的次序，也顺带决定
            // 没挑到规则时默认播哪一版。现读设置 —— 下一次打开详情页或下一次起播就认新的值，没有已经摆着的
            // 东西要重排。
            Choice("媒体源排序", MediaSourceOrders, () => playback.MediaSourceOrder, value => playback.MediaSourceOrder = value,
                "一部片子有多个版本（多个文件）时，详情页「媒体源」那一行和播放器「版本」菜单的次序："
                    + "默认＝服务器给的次序；新入库在前＝按入库时间把最新那一版排最前（每一版要多问一次服务器）。"
                    + "没有文件名规则可依时，默认播的也是排在最前的那一版。"
                    + "只有一个版本的片子不受影响。下次打开详情页或下次播放生效"),

            // 视频文件名筛选（「参考标题筛选，新增视频文件名筛选」，2026-09-22）：一个条目挂多版本（多个文件）时，
            // 默认播哪一版按文件名里的关键词挑。和字幕标题筛选同一套控件与有序优先级，只是它筛的是版本文件名。
            KeywordRules("视频文件名筛选", () => playback.VideoFileRules, value => playback.VideoFileRules = value,
                "一部片子有多个版本（多个文件）时，按文件名关键词决定默认播放版本：优先＝排前头，候补＝往后排（只剩它时仍会选用）。"
                    + "可自定义添加词，如 REMUX、4K、HDR、枪版；单版本影片不受影响。下次播放生效")
        ]);
    }

    private IReadOnlyList<SettingSection> SubtitleSections()
    {
        var playback = Settings.Playback;

        // 「参考图2新增字幕外观功能」（2026-09-06）：外观卡顶上这条「字幕示例」，照外观各行的当前值实时画。
        // 重画的线只有 Live<T> 那一条 —— 外观每一行写完设置都从那儿过，所以预览不可能停在旧样子上。
        var preview = new SettingSubtitlePreviewRow("字幕示例",
            "纯文本字幕的样式示意，两行文字可比较逐行盒与整体背景盒。不是 libass 播放画面；"
                + "实际尺寸还受窗口大小与字幕格式影响。", playback);
        _subtitlePreview = preview;

        // 2026-10-27 拆卡（用户令「其他页也拆一下」）：语言怎么挑、外观长什么样、编码与图形字幕怎么处理，
        // 原来二十行挤在一张卡里。挑轨的三行和「这条字幕长什么样」本来就不是同一个问题。
        var languageRows = new List<SettingRow>
        {
            LanguagePriority("字幕语言优先级", "未指定，跟随文件默认字幕", () => playback.SubtitleLanguages, value => playback.SubtitleLanguages = value,
                "勾选语言并排序（拖动或箭头换次序），越靠上越优先。「其他语言」是一个预设项，代表任何别的语言的字幕 —— "
                    + "排在最后就是「前面都不匹配时，有一条别的语言的总比没有好」。空列表只跟随明确的默认轨；"
                    + "仍服从字幕显示模式，没有默认轨就不显示。下次播放生效",
                // 普通话、粤语是「说的是哪种」，那是音轨的区分，字幕轨不按这个标；字幕表不列它们（音轨那份仍可用）。
                exclude: ["普通话", "粤语"]),

            // 标题筛选：语言选完之后按标题里的关键词再挑一遍（「先确定哪几条是中文，再决定不要双语和特效」）。
            // 语言和标题从此分家 —— 语言只看轨的语言字段，这里只看标题；表内次序就是优先级。
            KeywordRules("标题筛选", () => playback.SubtitleTitleRules, value => playback.SubtitleTitleRules = value,
                "按语言选出候选字幕后，再按标题关键词排序：优先＝含该词排前头，候补＝排到最后（同语言只剩它时仍会保留，不至于没字幕）。"
                    + "可自定义添加词。另：字幕语言里选了「简体中文」时，会自动将标题带「繁 / 繁体」的排为候补。下次播放生效"),
            Choice("字幕显示模式", SubtitleModes, () => playback.SubtitleMode, value => playback.SubtitleMode = value,
                "决定何时自动挂载字幕：总是显示匹配字幕、只显示强制字幕（标为 forced 的台词或铭文轨）、音轨为外语时显示，或从不显示。下次播放生效"),
            Toggle("没有匹配语言时使用默认字幕", "只回退服务器指定或文件标记的默认字幕，不再按标题改选别的轨道；没有默认轨就不显示。"
                + "要任意语言兜底，请在语言列表末尾加入「其他语言」。空语言列表不受本开关影响", () => playback.SubtitleFallbackToDefault, value => playback.SubtitleFallbackToDefault = value)
        };

        var appearanceRows = new List<SettingRow>
        {
            preview,

            // 这一行管着它下面那一整组。放在这儿而不是外观末尾：番剧和压制组的内封字幕大量是 ASS，
            // 而 mpv 默认让 ASS 自己的样式说话 —— 也就是说下面九行对那些文件一个字都改不动。
            Mpv("外观应用范围", MpvOutputOptions.SubtitleStyleScopes,
                () => playback.SubtitleAssOverride, Live<string>(value => playback.SubtitleAssOverride = value),
                "sub-ass-override",
                "ASS/SSA 字幕自带字体和颜色，默认由它自己说了算，下面这些外观只对纯文本字幕（srt/vtt）生效；"
                    + "强制覆盖可能破坏 ASS 的定位与特效。图形字幕（PGS/VOBSUB）是图片，改不了它的字体和文字颜色"),

            Font("字体", "列出这台机器装的字体和程序自带的字体，可搜索；mpv 认的是字体族名，不是文件路径",
                () => playback.SubtitleFontFamily, Live<string>(value => playback.SubtitleFontFamily = value), "sub-font"),

            // 字号那一行原本能存 0（「不指定，mpv 自己是 38」），滑块没有「不指定」这个状态，所以装值时把 0
            // 落到 38 上 —— 那是同一个大小换了个写法；拖一下就把 38 写实了（见 UnitSlider 那条注释，同一件事）。
            Slider("字幕字号", PlaybackSettings.MinimumSubtitleFontSize, PlaybackSettings.MaximumSubtitleFontSize, 1,
                () => playback.SubtitleFontSize > 0 ? playback.SubtitleFontSize : SubtitlePreviewPlan.MpvDefaultFontSize,
                Live<double>(value => playback.SubtitleFontSize = PlaybackSettings.ClampFontSize((int)value)),
                "字幕文字的大小，出厂 50；mpv 自己是 38", "sub-font-size"),
            Slider("字幕缩放（%）", PlaybackSettings.MinimumSubtitleScale, PlaybackSettings.MaximumSubtitleScale, 5,
                () => playback.SubtitleScalePercent, Live<double>(value => playback.SubtitleScalePercent = (int)value),
                "在字号之上再乘一次，100 就是不缩放。ASS/SSA 字幕不用「强制」也认这一项，是唯一能把它们调大的旋钮", "sub-scale"),

            // 字幕加粗（2026-09-22「删掉字重选项，改为 sub-bold」）。mpv 没有连续字重可调，能开关的只有
            // sub-bold 这一个，所以早先那个三档字重（v18–v19）退回成一个开关：开了字体用粗体、没真粗体的由
            // libmpv 合成。选值经 Live 走，一改就把整套字幕外观重发给正在播的片子（sub-bold 在
            // SubtitleStyleOptions 里，一起被重推）。
            Toggle("字幕加粗", "开了字幕用粗体：字体有真粗体就用真的，没有的由 libmpv 合成",
                () => playback.SubtitleBold, Live<bool>(value => playback.SubtitleBold = value), "sub-bold"),
            ColorRow("文字颜色", () => playback.SubtitleColor, Live<string>(value => playback.SubtitleColor = value), "sub-color",
                "HTML 颜色代码（#RRGGBB），点色块从拾色器里挑"),
            UnitSlider("描边大小", SubtitlePreviewPlan.MpvDefaultBorderSize,
                () => playback.SubtitleBorderSize, Live<string>(value => playback.SubtitleBorderSize = value),
                "文字外那一圈边的宽度，0 就是没有描边。出厂 0.5，mpv 自己是 1.65", "sub-border-size"),
            ColorRow("描边颜色", () => playback.SubtitleBorderColor, Live<string>(value => playback.SubtitleBorderColor = value), "sub-border-color",
                "HTML 颜色代码（#RRGGBB），点色块从拾色器里挑；逐行盒模式下描边盒也使用这一颜色"),
            SubtitleShadowRow(),

            Mpv("字幕底板", MpvOutputOptions.SubtitleBackStyles, () => playback.SubtitleBackStyle,
                Live<string>(value => playback.SubtitleBackStyle = value),
                "sub-border-style", "文字背后的底板样式：关着时只有描边和阴影；可选包住整段的多行整体背景盒（使用底板颜色），或逐行描边与阴影盒（分别使用描边颜色与底板颜色）", RefreshSubtitleBackRows)
        };
        appearanceRows.InsertRange(appearanceRows.FindIndex(row => row.Label == "字幕底板") + 1, SubtitleBackRows());

        var encodingRows = new List<SettingRow>
        {
            Mpv("字幕编码", MpvOutputOptions.SubtitleCodepages, () => playback.SubtitleCodepage, value => playback.SubtitleCodepage = value,
                "sub-codepage", "只对不是 UTF-8 的文本字幕有意义。选了具体编码就不再自动识别了，"
                    + "所以简体那一档会把 Big5 的繁体字幕读成乱码。下次播放生效"),
            Toggle("拉伸图形字幕到画面", "画面比 16:9 更宽的电影，把图形字幕（PGS/VOBSUB）拉伸到画面里，"
                + "免得字幕落到画面外头去。下次播放生效", () => playback.StretchWideImageSubtitles, value => playback.StretchWideImageSubtitles = value,
                "stretch-image-subs-to-screen")
        };

        return
        [
            new SettingSection("字幕", "字幕",
                "挑哪条字幕轨：先按语言，再按标题关键词；找不到匹配语言时可回退默认轨或用「其他语言」兜底。这几行下次播放生效。", languageRows),
            new SettingSection("字幕", "字幕外观",
                "字幕长什么样。这一组改完立刻作用到正在播的片子；ASS/SSA 字幕要不要被覆盖由第一行说了算。",
                appearanceRows),
            new SettingSection("字幕", "编码与画面",
                "不是 UTF-8 的老字幕读成乱码时改这里；图形字幕跑到画面外头也在这儿拉回来。下次播放生效。",
                encodingRows)
        ];
    }

    /// <summary>
    /// 底板颜色 那一行的说明，照 <see cref="PlaybackSettings.SubtitleBackStyle"/> 的当前值写：mpv 把底板和
    /// 阴影用的是同一个颜色，所以这一行到底在给什么上色，只有上面那一行能回答。
    /// </summary>
    private static string BackColorNote(PlaybackSettings playback) =>
        playback.SubtitleBackStyle switch
        {
            "background-box" => "给包住所有文字行的背景盒上色；不设置时使用黑色，透明度由下一行控制",
            "opaque-box" => "给逐行盒的阴影上色；描边盒使用描边颜色。不设置时使用黑色",
            _ => "给文字阴影上色；字幕底板关闭时不画背景盒。不设置时使用黑色"
        };

    /// <summary>
    /// 字幕外观那一组的写入口：写完设置，再推给正在播的那部片子，再喊卡顶那条「字幕示例」重画一遍。
    /// <para>
    /// 包一层而不是给十一行各挂一个 <c>after</c>：那几个行工厂里只有一半带 <c>after</c> 这个参数（Toggle、
    /// Slider、Font 都没有），补齐参数是为一件小事改四个签名。这一层还顺手把「哪些行是外观」画在了一处 ——
    /// 语言、显示模式、字幕编码和图形字幕拉伸没有从这儿过，因为它们本来就只能下次播放生效。预览也只从
    /// 这儿跟：它照的是这张卡的外观，语言那些行动了它本来就不该动。
    /// </para>
    /// </summary>
    private Action<T> Live<T>(Action<T> write) =>
        value =>
        {
            write(value);
            _subtitlePreview?.Refresh();
            _ = PushSubtitleStyleAsync();
        };

    private async Task<bool> PushSubtitleStyleAsync()
    {
        if (_pushSubtitleStyle is null) return true;
        try
        {
            await _pushSubtitleStyle().ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            Report(UiText.Translate("当前播放的字幕外观未完全更新"), error);
            return false;
        }
    }

    private IReadOnlyList<SettingSection> AudioSections()
    {
        var audio = Settings.Audio;

        // 直通说明的共同尾巴。直通绕过 mpv 的混音与处理链这件事比「原样解码」四个字更要紧：开了直通还
        // 指望音量均衡、下混归一化或音量条起作用，是这一页最容易被骗的一处（mpv 手册对 audio-spdif 的
        // 警告也是同一句）。逐格式只说差别，共同代价写一遍。
        const string PassthroughTail =
            "需要功放/电视支持这一格式；直通后音量均衡、下混归一化和音量条都不再作用于这条音轨";
        var passthroughNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ac3"] = UiText.Translate("交给功放原样解码（杜比数字）。") + UiText.Translate(PassthroughTail),
            ["eac3"] = UiText.Translate("交给功放原样解码（杜比数字加）。") + UiText.Translate(PassthroughTail),
            ["dts"] = UiText.Translate("交给功放原样解码（DTS 核心流）。") + UiText.Translate(PassthroughTail),
            ["dts-hd"] = UiText.Translate("交给功放原样解码（DTS-HD MA；与「直通 DTS」同时勾选时按这一档处理）。") + UiText.Translate(PassthroughTail),
            ["truehd"] = UiText.Translate("交给功放原样解码（杜比 TrueHD，仅 HDMI）。") + UiText.Translate(PassthroughTail),
        };

        var passthrough = MpvOutputOptions.PassthroughCodecs
            .Select(codec => Toggle($"直通 {codec.Label}",
                passthroughNotes.GetValueOrDefault(codec.Value, "交给功放原样解码"),
                () => audio.PassthroughCodecs.Contains(codec.Value, StringComparer.OrdinalIgnoreCase),
                value =>
                {
                    if (value && !audio.PassthroughCodecs.Contains(codec.Value, StringComparer.OrdinalIgnoreCase))
                        audio.PassthroughCodecs.Add(codec.Value);
                    if (!value)
                        audio.PassthroughCodecs.RemoveAll(item => string.Equals(item, codec.Value, StringComparison.OrdinalIgnoreCase));
                },
                "audio-spdif"))
            .ToList();

        // 2026-10-27 拆卡（用户令「其他页也拆一下」）：设备与独占、响度、直通三件事原来挤在一张十二行的卡里。
        // 生效时机写在分类说明那一句上，不逐行重复：这一页的行只改设置并保存，没有字幕外观那种实时推送 ——
        // 正在放的片子不因这里而变（2026-09-30 审查补的说明，免得「改了却听不出变化」被当成坏了）。
        // 音频输出设备. Built from whatever has already been enumerated — nothing on the first frame — and
        // refilled by FillAudioDevicesAsync a moment later. Held in a field for exactly that. 单列一句 Add：
        // 写进下面的集合初始化器会被当成对象初始化器的成员（「名字 = 值」那副样子）。
        var deviceRows = new List<SettingRow>();
        _audioDevice = DeviceRow(audio);
        deviceRows.Add(_audioDevice);
        deviceRows.AddRange(
        [
            Mpv("扬声器布局", MpvOutputOptions.Channels, () => audio.Channels, value => audio.Channels = value,
                "audio-channels", "默认「不指定（等同自动·安全）」；「自动（安全）」按当前输出设备稳妥混音，也可固定立体声 2.0 或 5.1 / 7.1 环绕"),
            Toggle("音频独占模式", "播放时把声卡占下来、绕过系统混音，声音更原样；代价是放片的时候别的程序出不了声",
                () => audio.ExclusiveMode, value => audio.ExclusiveMode = value,
                "audio-exclusive"),
            Number("全局音频延迟（毫秒）", -5000, 5000, () => audio.DelayMilliseconds, value => audio.DelayMilliseconds = value,
                "正值＝声音推迟，负值＝声音提前；清空输入框不会归零，灰字是仍在生效的值", null, "audio-delay")
        ]);

        var loudnessRows = new List<SettingRow>
        {
            // 「只对 AC-3 / E-AC-3 有效」 is the whole point of this note. The option itself is fine and stays —
            // it really does work on an AC-3 track that carries DRC metadata — but the row used to read as the
            // general 「让对白清楚一点」 control, and on a DTS or TrueHD track it does exactly nothing. That is
            // the 「界面在骗人」 class of defect, so the row now names its own range and points at the next one.
            Mpv("动态范围压缩", MpvOutputOptions.DynamicRange, () => audio.DynamicRange, value => audio.DynamicRange = value,
                "ad-lavc-ac3drc",
                "只对 AC-3 / E-AC-3 音轨有效，而且要片源自带 DRC 信息；DTS、TrueHD、AAC、FLAC 一律没有反应，"
                + "那些请用下面的「音量均衡」"),
            Mpv("音量均衡", MpvOutputOptions.VolumeNormalizers, () => audio.VolumeNormalize, value => audio.VolumeNormalize = value,
                "af", "对解码后的音频有效（直通除外），代价是动态范围被压窄；播放器右键菜单里可以当场试听这三档"),
            Toggle("5.1 下混到两声道时归一化",
                "多声道下混时防削波：把混音系数整体压到不超载，代价是整体变轻。它不单独抬高对白 —— "
                + "想要对白清楚请用上面的「音量均衡」。只在下混由 mpv 完成时有效",
                () => audio.NormalizeDownmix, value => audio.NormalizeDownmix = value,
                "audio-normalize-downmix")
        };

        var passthroughRows = new List<SettingRow>(passthrough);

        return
        [
            new SettingSection("音频输出", "输出设备",
                "声音从哪张声卡出来、几个声道、独占还是共享，以及整体的音画对齐。这一页的改动保存后从下一次播放开始生效。",
                deviceRows),
            new SettingSection("音频输出", "响度",
                "对白太轻、爆炸太响时调这里。这几行对解码后的音频生效，直通的音轨不受影响。", loudnessRows),
            new SettingSection("音频输出", "直通",
                "把原样码流交给功放或电视解码。直通之后音量均衡、下混归一化和音量条都不再作用于这条音轨。",
                passthroughRows)
        ];
    }

    /// <summary>
    /// 音频输出设备. Its own factory rather than an inline <see cref="Pick"/> call because the note is the point
    /// of the row: 独占模式 without this could only ever take over 「whatever Windows calls the default right
    /// now」, and the whole reason to choose a device by hand is to say which one that is.
    /// </summary>
    private SettingChoiceRow DeviceRow(AudioSettings audio)
    {
        var (choices, selected) = DeviceChoices(audio, _audioDevices?.Known ?? []);

        return new SettingChoiceRow(
            "音频输出设备",
            Annotate("每次打开设置重新读取内置 libmpv 的设备名单，起播前再核对一次；未找到时本次用系统默认，"
                + "不改已保存的选择。外部 mpv 用自己的设备表，不保证这些名称可用，也不回退。"
                + "播放中拔插或设备打不开仍可能无声", "audio-device"),
            choices,
            selected,
            Save);
    }

    /// <summary>
    /// 主页：那几排的次序和显示与否 —— 「把媒体库的列表也添加到主页之中，新增页里拖拽决定这些列表的顺序，勾选
    /// 显示或者不勾选取消显示」。
    /// <para>
    /// 库名从设置文件里归一化过的版面读，排序表只取当前在线来源；切走的服务器偏好留在存档，不混入可选项。
    /// 不再请求库列表，所以服务器暂时读不到时仍能显示当前来源的缓存标题。拖拽或勾选只替换当前可用行，
    /// 然后立刻保存并通知 <see cref="ShellPrefs"/>，不会清空隐藏来源或不可用订阅的偏好。
    /// </para>
    /// </summary>
    private IReadOnlyList<SettingSection> HomeSections()
    {
        var ui = Settings.Ui;
        var libraryEntries = CreateHomeLibraryEntries(ui);

        HomeRows = new SettingHomeLayoutRow(
            "主页栏目顺序",
            HomeRowsNote(ui),
            CurrentHomeChoices(libraryEntries),
            rows =>
            {
                // 来源切换与刷新之间，旧列表也可能交来一次编辑；只接收此刻仍适用的键。
                var available = CurrentHomeRows().Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
                ui.HomeRows = Emby.HomeLayout.Save(Emby.HomeLayout.MergeEdits(
                    Emby.HomeLayout.Plan(ui.HomeRows, null, ui.ShowHomeBanner),
                    rows.Where(row => available.Contains(row.Key))
                        .Select(row => new Emby.HomeRowPlan(row.Key, row.Title, row.Visible)).ToArray()));

                Save();
                // 侧边栏里「媒体库 + 订阅」那一段也照这张表排（2026-11-18 用户令「订阅按照媒体库顺序排序」）：
                // 单独喊一声 SidebarChanged，让外壳按新次序重排栏里的条目。Apply 那一根是给主页重新查询的，
                // 外壳不订阅它，搭不上这趟车。
                ShellPrefs.ApplySidebar(ui);
                ShellPrefs.Apply(ui);
            }, libraryEntries: libraryEntries);

        // 「新增在设置中设置轮播图要使用什么媒体，和要使用最近添加还是随机的还有数量的选项。还有封面的
        // 轮换的秒数」（用户的话，2026-09-13）。四行照他点的名落：站哪一类、从哪来、几张、一张站几秒。
        // 全部当场生效（ShellPrefs）：来源、媒体和张数是主页重新取数的事，秒数是那条带换钟的事 ——
        // 改完不用回主页，也不用重启。
        (string Label, Emby.CarouselMediaType Value)[] carouselMedia =
        [
            ("全部媒体", Emby.CarouselMediaType.All),
            ("只看电影", Emby.CarouselMediaType.Movies),
            ("只看剧集", Emby.CarouselMediaType.Series)
        ];

        (string Label, Emby.CarouselSource Value)[] carouselSource =
        [
            ("最近添加", Emby.CarouselSource.Recent),
            ("随机挑选", Emby.CarouselSource.Random)
        ];

        // 「参考上图在设置中再添加一版轮播图」（用户的话，2026-11-16；附图是商店轮播在不同窗口大小下的状态）。
        // 两档：现有的整宽大图仍是默认，商店版式把大图收到左侧、右边一列显示接下来的三张，窗口窄到放不下
        // 右栏时自动回到整宽。改完当场生效（ShellPrefs），主页那一头照新档重摆。
        (string Label, Emby.CarouselLayout Value)[] carouselLayout =
        [
            ("全宽大图", Emby.CarouselLayout.Full),
            ("商店版式", Emby.CarouselLayout.Store)
        ];

        // 2026-10-27 拆卡（用户令「其他页也拆一下」）：轮播图那几行自己一张，主页版面（媒体库那一排摆在哪、
        // 各排什么次序）一张。原来七行挤在一张卡里，两种问题（大图怎么走 / 版面怎么排）各读一半。
        // 2026-11-16 起这张卡多一行「轮播图版式」；2026-12-16 用户令把「主页媒体库位置」也挪进这张卡、
        // 紧接「轮播图版式」下面，并且只在全宽大图时显示（商店版式固定在下方，不需要问位置）：全宽时七行，
        // 商店版式六行。关掉轮播时整卡只留开关，位置行跟着收；切版式由 RefreshHomeCarouselRows 当场增删。
        var carouselRows = new List<SettingRow>
        {
            // 「在设置中新增关闭轮播图的功能」（用户的话，2026-09-05）。摆在其余轮播设置和拖拽表上面，
            // 因为它管的是整个第一屏：关掉之后顶上那张大图整个没有，那张表里的每一排照旧横着排在各自的
            // 位置上。改完当场喊一声（ShellPrefs），主页那一头照新的重排 —— 和下面几行走同一条路。
            Toggle("显示主页轮播大图",
                "主页最上面那张会自己走的大图，剧照铺满整张卡、下面那几排接在它下面。关掉之后这张图整个没有，"
                    + "整页就是一叠横着排的普通货架。大图上放哪些条目，由下面四行轮播设置说了算。",
                () => ui.ShowHomeBanner,
                value =>
                {
                    ui.ShowHomeBanner = value;
                    // 轮播开关也管「主页栏目顺序」那一排的固定：开着时它钉在第一位，关掉就放开。说明和那张表
                    // 当场一起换，不等重开这一页（同页状态变化当场更新的规矩）。
                    HomeRows?.Restate(HomeRowsNote(ui));
                    RefreshHomeRows();
                    RefreshHomeCarouselRows();
                    ShellPrefs.Apply(ui);
                }),

            Choice("轮播图版式", carouselLayout,
                () => ui.CarouselLayout,
                value =>
                {
                    ui.CarouselLayout = value;
                    RefreshHomeCarouselRows();
                    ShellPrefs.Apply(ui);
                },
                "全宽大图是一张整宽轮播；商店版式宽窗左主图、右侧三张推荐，窄窗推荐移到圆点下方。"
                    + "商店版式的媒体库固定在轮播下方，切回全宽大图恢复原位置偏好"),

            Choice("轮播图用什么媒体", carouselMedia,
                () => ui.CarouselMedia,
                value =>
                {
                    ui.CarouselMedia = value;
                    ShellPrefs.Apply(ui);
                },
                "顶上那张大图站哪一类；音乐类从不出现在轮播里"),

            Choice("轮播图条目来源", carouselSource,
                () => ui.CarouselSource,
                value =>
                {
                    ui.CarouselSource = value;
                    ShellPrefs.Apply(ui);
                },
                "最近添加按服务器记录的入库时间从新到旧；随机挑选拿到的是服务器随手给的一批，回到主页就可能换一批"),

            Number("轮播图张数", Emby.HomeCarousel.MinSlots, Emby.HomeCarousel.MaxSlots,
                () => ui.CarouselCount,
                value =>
                {
                    ui.CarouselCount = value;
                    ShellPrefs.Apply(ui);
                },
                UiText.Format("这条带最多摆几张，{0}–{1}；筛掉没有宽图的条目之后可能不足这个数",
                    Emby.HomeCarousel.MinSlots, Emby.HomeCarousel.MaxSlots)),

            Number("封面轮换秒数", Emby.HomeCarousel.MinDwellSeconds, Emby.HomeCarousel.MaxDwellSeconds,
                () => ui.CarouselSeconds,
                value =>
                {
                    ui.CarouselSeconds = value;
                    ShellPrefs.Apply(ui);
                },
                "一张封面站多少秒再换下一张，指针停在带上的时候不计时"),
        };

        // 「主页媒体库位置」（用户 2026-10-12 令，当时叫「首页媒体库位置」、摆在界面卡上；2026-10-16 令改名
        // 并挪进主页卡；2026-12-16 令从「主页版面」挪进「轮播图」卡、紧接「轮播图版式」下面，且只在全宽大图时
        // 显示）。三档的判定在 Core（<see cref="Emby.HomeFold.LibraryOnBanner"/>），主页那一头只管量几何和搬
        // 那一排。改完当场喊一声（ShellPrefs）：主页在另一个窗口里，它照这一档重新摆一次，不等回到主页、不用重启。
        if (ui.CarouselLayout == Emby.CarouselLayout.Full)
            carouselRows.Insert(2, Pick("主页媒体库位置",
                "媒体库那一排（进各媒体库的入口）摆在主页第一屏的哪儿。「随窗口高度变换」是装机默认：继续观看卡片的季集文字行快被裁切时，"
                    + "媒体库上移到轮播封面的左下角，文字行有足够空间时落回下方；按内容实际位置判断，不设窗口宽高门槛。另两档固定位置。"
                    + "轮播收起来时（关掉大图，或一张幻灯片都没有），「固定在轮播图中」按「在下方」显示。",
                [
                    ("随窗口高度变换", Emby.HomeLibraryPlacement.Auto),
                    ("固定在轮播图中", Emby.HomeLibraryPlacement.OnCarousel),
                    ("固定在轮播图下方", Emby.HomeLibraryPlacement.BelowCarousel)
                ],
                () => ui.HomeLibraryPlacement,
                value => ui.HomeLibraryPlacement = value,
                EqualityComparer<Emby.HomeLibraryPlacement>.Default,
                after: () => ShellPrefs.Apply(ui)));

        var layoutRows = new List<SettingRow>();
        // 「主页的封面列表新增支持拖拽封面翻页」＋「在设置中新增一个开关来开启和关闭拖拽翻页」（2026-11-23
        // 用户令）。摆在版面表前面：它管的是所有主页封面排的交互，不是某一排的次序。改完当场喊一声专用通知，
        // 主页把新档交给每一排，不用回主页、不用重载。
        layoutRows.Add(Toggle("拖动封面翻页",
            "打开后按住封面用鼠标左右拖动，内容跟手走，松手翻到上一页或下一页；拖得太短会回到原位。"
                + "关掉后仍可用两边箭头、键盘和触摸屏手势翻页。",
            () => ui.HomeDragPaging,
            value =>
            {
                ui.HomeDragPaging = value;
                // 专用通知：只换首页封面排的交互开关，不借 Changed 触发整页重载。
                ShellPrefs.ApplyHomeDragPaging(ui);
            }));
        layoutRows.Add(HomeRows);

        return
        [
            new SettingSection("主页", "轮播图",
                "主页顶部的轮播大图：是否显示、使用哪种版式（全宽大图时还能选媒体库那一排摆在哪）、展示哪类媒体、条目来源、张数与轮换秒数。",
                ui.ShowHomeBanner ? carouselRows : carouselRows.Take(1).ToArray()),
            new SettingSection("主页", "主页版面",
                "封面列表是否支持拖动翻页，以及主页各栏目的显示与排列顺序。",
                layoutRows),
            HomeLibraryCoverCard()
        ];
    }

    private void RefreshHomeCarouselRows()
    {
        var homeRows = HomeRows;
        try
        {
            // 主页卡是同级：版式和开关同时决定位置行是否生效。原地更新保留排序行、输入焦点与搜索索引。
            foreach (var desired in HomeSections())
                Sections.FirstOrDefault(section => section.Category == desired.Category && section.Title == desired.Title)
                    ?.UpdateRows(desired.Rows);
        }
        finally { HomeRows = homeRows; }
    }

    /// <summary>自检用：那张可拖拽的表这一次建出来的那一行。</summary>
    internal SettingHomeLayoutRow? HomeRows { get; private set; }

    /// <summary>
    /// 「主页栏目顺序」那一行的说明。轮播图开着时多一句：那一排固定在第一位（2026-10-31 用户令）。
    /// 轮播开关一拨这句就换，见那把 <c>Toggle</c> 的 <c>write</c>。
    /// </summary>
    private static string HomeRowsNote(UiSettings ui) =>
        "拖动一行或用右边那两颗箭头决定次序，取消勾选就不显示。"
            + (ui.ShowHomeBanner ? "轮播图开着时「媒体库」固定在第一位、不能挪动。" : "")
            + "展开「媒体库」可选择首页要显示的入口，并调整入口顺序。各库的最近添加可在下方单独设置。";

    /// <summary>这一排现在是不是钉住的：轮播图开着时的「媒体库」那一排（见 <see cref="Emby.HomeLayout.Plan"/>）。</summary>
    private static bool IsPinnedHomeRow(UiSettings ui, string key) =>
        ui.ShowHomeBanner && key == Emby.HomeLayout.Libraries;

    private IReadOnlyList<Emby.HomeRowPlan> CurrentHomeRows() => Emby.HomeLayout.ForSources(
        Emby.HomeLayout.Plan(Settings.Ui.HomeRows, null, Settings.Ui.ShowHomeBanner),
        _capabilities?.Sources.Where(source => source.IsAvailable).Select(source => source.Key) ?? [],
        _moviePilot?.Available == true,
        aggregateMode: Settings.AggregateMode);

    /// <summary>
    /// 排序表这一份：哪几排、什么标题、勾没勾、钉没钉。屏上那句另存一份 <see cref="HomeRowChoice.Caption"/> ——
    /// 聚合模式多账号时库排前面写账号用户名（<see cref="Emby.HomeLayout.Caption"/>），拖拽与勾选写回设置文件的
    /// 仍是不带前缀的库名。两处造表（首次建卡与来源变化后重填）共用这一份，判定不会各说各话。
    /// </summary>
    private IReadOnlyList<HomeRowChoice> CurrentHomeChoices(SettingHomeLayoutRow? libraryEntries)
    {
        // 与主页 ShowAccountNames 取同一份来源（会话里的全部在线来源）：这里按 IsAvailable 先筛一遍，
        // 撤销中的来源会让「主页写用户名、设置表不写」在同一刻出现两种字。
        var sources = _capabilities?.Sources.Select(source => source.Scope).ToArray() ?? [];

        return [.. CurrentHomeRows().Select(row => new HomeRowChoice(
            row.Key,
            row.Title,
            row.Visible,
            IsPinnedHomeRow(Settings.Ui, row.Key),
            Emby.HomeLayout.Caption(row.Key, row.Title, sources))
        {
            LibraryEntries = row.Key == Emby.HomeLayout.Libraries ? libraryEntries : null
        })];
    }

    private Func<IReadOnlyList<EmbyItem>>? _readHomeLibraryDirectory;

    internal void UseHomeLibraryDirectory(Func<IReadOnlyList<EmbyItem>>? readDirectory) =>
        _readHomeLibraryDirectory = readDirectory;

    private IReadOnlyList<HomeRowPlan> HomeLibraryDirectory()
    {
        var available = _readHomeLibraryDirectory?.Invoke() is { } libraries
            ? HomeLibraryLayout.FromItems(libraries.Where(library => library.Source is { IsAvailable: true }))
            : [];
        var sources = _capabilities?.Sources.Where(source => source.IsAvailable)
            .Select(source => source.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        var current = available.Where(row => HomeLayout.LibrarySourceKey(row.Key) is { } source && sources.Contains(source))
            .ToList();
        if (_moviePilot?.Available == true)
            current.Add(new HomeRowPlan(HomeLibraryLayout.SubscriptionLibraryKey, "订阅库", Visible: true));
        return current;
    }

    private IReadOnlyList<HomeRowChoice> CurrentHomeLibraryChoices(UiSettings ui)
    {
        var sources = _capabilities?.Sources.Select(source => source.Scope).ToArray() ?? [];
        return [.. HomeLibraryLayout.Plan(ui.HomeLibraryEntries, HomeLibraryDirectory())
            .Select(row => new HomeRowChoice(row.Key, row.Title, row.Visible,
                caption: Emby.HomeLayout.Caption(row.Key, row.Title, sources)))];
    }

    private SettingHomeLayoutRow CreateHomeLibraryEntries(UiSettings ui) => new(
        "媒体库入口", "勾选要在主页与侧边栏显示的媒体库入口，并拖动或用箭头调整顺序。", CurrentHomeLibraryChoices(ui), rows =>
        {
            var directory = HomeLibraryDirectory();
            var current = directory.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
            var edits = rows.Where(row => current.Contains(row.Key))
                .Select(row => new HomeRowPlan(row.Key, row.Title, row.Visible)).ToArray();
            if (edits.Length == 0) return;

            ui.HomeLibraryEntries = HomeLibraryLayout.MergeEdits(ui.HomeLibraryEntries, directory, edits);
            Save();
            ShellPrefs.ApplyHomeLibraryEntries(ui);
        });

    internal void RefreshHomeRows()
    {
        if (_settings is null || HomeRows is null) return;

        // 只在这一页显示着的时候重填。MoviePilot 那两排是连接状态落定之后才进表的，那一刻用户可能正开在
        // 别的分类上：卡收着的时候 ListView 不重排，重填进来的那两排只建得出容器、套不上模板，等用户切回
        // 主页看到的就是两个空盒子（2026-10-12 实测：7 个容器里只有 5 个带模板）。收着就先不动，ShowCategory
        // 把这一页摆到前面时会再喊一次。
        if (!string.Equals(SelectedCategory, FirstCardCategory, StringComparison.Ordinal)) return;

        if (HomeRows.LibraryEntries is { } entries)
            RefreshHomeChoices(entries, CurrentHomeLibraryChoices(Settings.Ui));
        RefreshHomeChoices(HomeRows, CurrentHomeChoices(HomeRows.LibraryEntries));
    }

    private static void RefreshHomeChoices(SettingHomeLayoutRow table, IReadOnlyList<HomeRowChoice> wanted)
    {
        // 名单没变就别重填。重填是一记 Reset，会把这一页上正看着的容器整批拆了重建 —— 而「切回主页」这一次
        // 调用绝大多数时候名单就是一个没变（见 ShowCategory），白拆一遍只会把切分类那点动效搅乱。固定项也算
        // 「名单变了」：轮播开关一拨，那一排的箭头和把手要跟着锁上或放开；账号名也算 —— 聚合开关一拨，
        // 那几排的库名前面要添上或去掉用户名，不重建就还是上一份的字。
        if (table.Rows.Count == wanted.Count
            && table.Rows.Zip(wanted).All(pair => pair.First.Key == pair.Second.Key
                && pair.First.Title == pair.Second.Title
                && pair.First.Caption == pair.Second.Caption
                && pair.First.Visible == pair.Second.Visible
                && pair.First.Pinned == pair.Second.Pinned
                && ReferenceEquals(pair.First.LibraryEntries, pair.Second.LibraryEntries)))
        {
            return;
        }

        table.Seed(wanted);
    }

    /// <summary>
    /// 自检用：「图片缓存上限（MB）」那一行。
    /// <para>
    /// 存着它是因为这件事真会坏的地方不在这一页上：设置页开在另一个窗口里，它只把数字写进设置文档然后喊一声
    /// （<see cref="ShellPrefs"/>），是主窗口那一头把新预算交给图片仓库的。那根绳子断了的样子是「三处读数全对、
    /// 缓存照旧按旧上限清」—— 屏上没有任何东西说得出现在生效的是哪个数。
    /// </para>
    /// </summary>
    internal SettingNumberRow? ImageBudget { get; private set; }

    /// <summary>自检读的：「关于」卡上图片缓存那一行此刻的文字。</summary>
    internal string ImageCacheSummary => _imageCache?.Value ?? "未读取";
}
