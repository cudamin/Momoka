using Momoka.Playback;

namespace Momoka.Mpv;

[Flags]
public enum PlayerMenuRequirement
{
    None = 0,
    Video = 1,
    Audio = 2,
    Subtitle = 4,
    SecondarySubtitle = 8,
    TextSubtitle = 16,
    AssSubtitle = 32,
    ImageSubtitle = 64,
    Hdr = 128,
    D3D11 = 256,
    H264 = 512,
    Chapters = 1024,
    ManagedCapture = 2048,
    CropDetection = 4096,
    SilenceDetection = 8192
}

/// <summary>What one row of the 画面菜单 is.</summary>
public enum PlayerMenuKind
{
    /// <summary>Runs its <see cref="PlayerMenuNode.Commands"/> and echoes its <see cref="PlayerMenuNode.Notice"/>.</summary>
    Command,

    /// <summary>Opens its <see cref="PlayerMenuNode.Children"/>.</summary>
    Group,

    /// <summary>A rule between two runs of items. No label, no command, nothing to click.</summary>
    Separator
}

/// <summary>
/// One row of the 画面菜单: what it is called, what it does, and what to say on screen once it has.
/// </summary>
/// <param name="Kind">Item, submenu or rule.</param>
/// <param name="Label">What the row reads, taken from the bundled <c>input.conf</c>'s own menu text.</param>
/// <param name="Commands">
/// The mpv commands to run, in order, each already split into the argument list
/// <c>PlaybackService.CommandAsync</c> takes. Usually one; a 「重置」 row is several, because mpv has no
/// command that sets six properties at once and <c>input.conf</c>'s <c>;</c> chaining is input syntax
/// rather than something <c>mpv_command</c> understands.
/// </param>
/// <param name="Notice">
/// What to hand to <c>show-text</c> afterwards. May contain <c>${property}</c>, which mpv expands itself
/// — that is the point of routing this through mpv rather than the client's own toast: the value shown is
/// read after the command ran, so 「宽高比:16:9」 cannot disagree with what is actually set.
/// </param>
/// <param name="Children">The submenu's rows, empty for anything else.</param>
public sealed record PlayerMenuNode(
    PlayerMenuKind Kind,
    string Label,
    IReadOnlyList<IReadOnlyList<string>> Commands,
    string Notice,
    IReadOnlyList<PlayerMenuNode> Children)
{
    /// <summary>
    /// How the row shows it is the current one — the property to read and how to read the answer — or null
    /// for the rows that cannot honestly say (rotates, 视频滤镜 链开关, 数值微调, 纯动作). Explicit rather than
    /// derived from <see cref="Commands"/>: see <see cref="PlayerMenuState"/>.
    /// </summary>
    public PlayerMenuState? State { get; init; }

    /// <summary>Runtime capabilities required for this row; hiding never changes preferences.</summary>
    public PlayerMenuRequirement Requirement { get; init; }

    /// <summary>Additional readable properties needed by multi-command or non-property actions.</summary>
    public IReadOnlyList<string> RequireProperties { get; init; } = [];

    /// <summary>Host-owned action for dynamic rows; mutually exclusive with native Commands.</summary>
    public string? HostAction { get; init; }

    /// <summary>Optional stable identifier for automation in the native menu.</summary>
    public string? AutomationId { get; init; }

    /// <summary>
    /// The rebindable action（<see cref="ShortcutCatalog"/>）that does exactly what this row does, or null for
    /// the rows no key reaches. Display only — the row still runs <see cref="Commands"/>. Both menus draw the
    /// action's current key in their right-hand column, so rebinding it in 设置 moves this hint with it.
    /// </summary>
    public string? Shortcut { get; init; }

    /// <summary>
    /// Whether to tick this row, given the values read for <see cref="PlayerMenuCatalog.CheckProperties"/>.
    /// A row with no <see cref="State"/>, or one whose property read back null, is never ticked.
    /// </summary>
    public bool IsCheckedBy(IReadOnlyDictionary<string, string?> values) =>
        State is { } state && values.TryGetValue(state.Property, out var current) && state.IsChecked(current);
}

/// <summary>
/// Shared native playback menu for the integrated page and standalone window.
/// Commands originate in dyphire/mpv-config's 2026-08-12 input.conf; script-dependent rows are
/// supplied by the host only when their tools are configured. Typed argument lists, current-value
/// checks and capability requirements keep display, keyboard dispatch and file reset in agreement.
/// </summary>
public static class PlayerMenuCatalog
{
    /// <summary>The menu, top level first. Order is the configuration's.</summary>
    public static IReadOnlyList<PlayerMenuNode> Root { get; } = Describe(
    [
        Group("导航",
            // 2026-11-20 用户令「移到导航里」：这一行原来拼在「更多」尾部，现在进目录树，两条管线一起从
            // 这里取。它不是 mpv 属性行：勾由宿主读 PlaybackSettings 后填值，点中走 HostAction。
            // 2026-12-11 用户令改名并反向：「非前台窗口无法点击画面播放/暂停」，默认打开。
            new PlayerMenuNode(PlayerMenuKind.Command, "非前台窗口无法点击画面播放/暂停", [], "", [])
            {
                HostAction = ActivationClickAction,
                Shortcut = BackgroundClickShortcut,
                State = new PlayerMenuState(ActivationClickSettingProperty, PlayerMenuMatch.Bool)
            },
            new PlayerMenuNode(PlayerMenuKind.Command, "显示实时网速", [], "", [])
            {
                HostAction = NetworkSpeedAction,
                Shortcut = NetworkSpeedAction,
                AutomationId = "PlayerNetworkSpeedToggle",
                State = new PlayerMenuState(NetworkSpeedSettingProperty, PlayerMenuMatch.Bool)
            },
            new PlayerMenuNode(PlayerMenuKind.Command, "显示文件信息", [], "", [])
            {
                HostAction = FileInfoAction,
                Shortcut = FileInfoAction,
                AutomationId = "PlayerFileInfoToggle",
                State = new PlayerMenuState(FileInfoSettingProperty, PlayerMenuMatch.Bool)
            },
            Item("skip-to-silence", "跳到下一个静音位置", "", "script-message-to", MpvAnalysis.ScriptName, "silence")
                with { Requirement = PlayerMenuRequirement.SilenceDetection,
                    RequireProperties = [MpvAnalysis.ReadyProperty, MpvAnalysis.SilenceProperty] },
            Change("osd-timeline", "开/关 显示 OSD 时间轴", "OSD 时间轴", "cycle-values", "osd-level", "3", "1"),
            Item("osd-position", "显示当前播放位置", "播放位置:${time-pos} / ${duration}", "show-progress"),
            Item("seek-start", "跳到片头", "已跳到片头", "seek", "0", "absolute+exact"),
            Item("revert-seek", "回到上次跳转前的位置", "已返回跳转前的位置", "revert-seek"),
            Rule,
            Change("chapter-previous", "上一章节", "章节", "add", "chapter", "-1"),
            Change("chapter-next", "下一章节", "章节", "add", "chapter", "1"),
            Rule,
            Item("seek-backward-fine", "精准后退 1 秒", "后退 1 秒", "seek", "-1", "relative+exact"),
            Item("seek-forward-fine", "精准前进 1 秒", "前进 1 秒", "seek", "1", "relative+exact"),
            Item("frame-backward", "上一帧", "当前帧:${estimated-frame-number}", "frame-back-step"),
            Item("frame-forward", "下一帧", "当前帧:${estimated-frame-number}", "frame-step")),

        Group("画面",
            Group("切换 宽高比",
                Aspect("默认值", "no"),
                Aspect("16:9", "16:9"),
                Aspect("4:3", "4:3"),
                Aspect("2.35:1", "2.35:1"),
                Change("video-aspect-cycle", "循环切换", "宽高比",
                    "cycle-values", "video-aspect-override", "16:9", "4:3", "2.35:1", "no")),
            Change("video-rotate-left", "左旋转", "视频旋转", "cycle-values", "video-rotate", "0", "270", "180", "90"),
            Change("video-rotate-right", "右旋转", "视频旋转", "cycle-values", "video-rotate", "0", "90", "180", "270"),
            Group("画面缩放",
                Change("video-zoom-out", "画面缩小", "画面缩小", "add", "video-zoom", "-0.1"),
                Change("video-zoom-in", "画面放大", "画面放大", "add", "video-zoom", "0.1"),
                Change("video-pan-left", "画面左移动", "画面左移动", "add", "video-pan-x", "-0.1"),
                Change("video-pan-right", "画面右移动", "画面右移动", "add", "video-pan-x", "0.1"),
                Change("video-pan-up", "画面上移动", "画面上移动", "add", "video-pan-y", "-0.1"),
                Change("video-pan-down", "画面下移动", "画面下移动", "add", "video-pan-y", "0.1")),
            // README's 缩放窗口时按画面比例联动 keeps the window the shape of the picture, so there is
            // normally nothing to crop. This row is for the times that is not what someone wants: a 2.35:1
            // film on a 16:9 screen, filled rather than letterboxed.
            Filled("video-crop", "开/关 裁切填充", "裁切填充", "panscan"),
            Steps("video-reset", "重置以上画面操作", "重置画面操作",
                ["set", "video-zoom", "0"],
                ["set", "panscan", "0"],
                ["set", "video-rotate", "0"],
                ["set", "video-pan-x", "0"],
                ["set", "video-pan-y", "0"],
                ["set", "video-aspect-override", "no"]),
            Rule,
            Flag("video-icc", "开/关 自动 ICC 校色", "ICC 自动校色", "icc-profile-auto"),
            Flag("video-nonlinear", "开/关 非线性色彩转换", "非线性色彩转换", "sigmoid-upscaling"),
            ColorControls(),
            Group("去色带",
                Flag("deband-toggle", "deband 开关", "去色带", "deband"),
                Change("deband-increase", "deband 强度 +1", "去色带强度", "add", "deband-iterations", "1"),
                Change("deband-decrease", "deband 强度 -1", "去色带强度", "add", "deband-iterations", "-1")),
            Group("HDR 相关",
                Change("hdr-tone-map", "切换 HDR 映射曲线", "HDR 映射曲线",
                    "cycle-values", "tone-mapping",
                    "auto", "spline", "bt.2390", "hable", "bt.2446a", "st2094-40", "st2094-10"),
                Change("hdr-peak", "切换 HDR 动态映射", "HDR 动态映射", "cycle-values", "hdr-compute-peak", "yes", "no")
                    with { State = new("hdr-compute-peak", PlayerMenuMatch.Bool) },
                Group("输出模式",
                    Steps("hdr-output", "HDR 输出（按显示器能力映射）", "HDR 输出按显示器能力映射；峰值恢复自动，ICC 已关闭",
                        ["set", "icc-profile-auto", "no"],
                        ["set", "target-peak", "auto"],
                        ["set", "target-trc", "auto"],
                        ["set", "target-prim", "auto"],
                        ["set", "target-colorspace-hint-mode", "target"],
                        ["set", "target-colorspace-hint", "auto"]),
                    Steps("hdr-sdr", "映射到 SDR", "已映射到 SDR；HDR 峰值限制与 ICC 已清除",
                        ["set", "icc-profile-auto", "no"],
                        ["set", "target-peak", "auto"],
                        ["set", "target-colorspace-hint", "no"],
                        ["set", "target-trc", "bt.1886"],
                        ["set", "target-prim", "bt.709"])),
                Change("hdr-trc", "切换 显示器传输特性", "显示器传输特性",
                    "cycle-values", "target-trc", "auto", "pq", "gamma2.2"),
                Change("hdr-white", "切换 HDR 参考白亮度", "HDR 参考白亮度",
                    "cycle-values", "hdr-reference-white", "100", "203"),
                Change("hdr-gamut", "切换 色域映射模式", "色域映射模式", "cycle", "gamut-mapping-mode"),
                Flag("hdr-visualize", "切换 色调映射可视化", "色调映射可视化", "tone-mapping-visualize"))),

        Group("视频",
            Item("video-detect-crop", "开/关 去黑边", "", "script-message-to", MpvAnalysis.ScriptName, "crop")
                with { Requirement = PlayerMenuRequirement.CropDetection,
                    RequireProperties = [MpvAnalysis.ReadyProperty, MpvAnalysis.CropProperty] },
            Change("video-next", "切换 视频轨", "视频轨", "cycle", "vid"),
            Group("切换 解码方式",
                Decoder("软解", "no"),
                Decoder("自动选择硬解加速模式", "auto-safe"),
                Decoder("自动选择 copy 硬解模式", "auto-copy-safe"),
                Rule,
                Decoder("nvdec 硬解", "nvdec"),
                Decoder("d3d11va 硬解", "d3d11va"),
                Decoder("nvdec-copy 硬解", "nvdec-copy"),
                Decoder("d3d11va-copy 硬解", "d3d11va-copy"),
                Decoder("d3d12va-copy 硬解", "d3d12va-copy")),
            Group("插值 / 抖动补偿",
                Steps("video-interpolation", "开启（同时使用显示同步）", "插值已开启，使用显示同步",
                    ["set", "video-sync", "display-resample"], ["set", "interpolation", "yes"])
                    with { State = new("interpolation", PlayerMenuMatch.Bool, Radio: true) },
                Pick("关闭", "插值已关闭", "interpolation", "no") with { Shortcut = "video-interpolation-off" }),
            Flag("video-flip", "开/关 flip 模式", "D3D11 flip 模式", "d3d11-flip")
                with { Requirement = PlayerMenuRequirement.D3D11 },
            Flag("video-deinterlace", "开/关 反交错", "去交错", "deinterlace"),
            Group("切换 帧同步模式",
                Sync("audio"),
                Sync("display-resample"),
                Sync("display-tempo"),
                Sync("display-vdrop"),
                Sync("display-resample-vdrop"),
                Change("video-sync-cycle", "循环切换", "帧同步模式", "cycle-values", "video-sync",
                    "display-resample", "display-tempo", "audio", "display-vdrop", "display-resample-vdrop"))),

        Group("视频滤镜",
            Item("vf-clear", "清空", "清空视频滤镜", "vf", "clr", ""),
            Rule,
            Filter("vf-deblock", "去色块滤镜", "deblock=filter=weak:block=4"),
            Filter("vf-range-limit", "动态范围限制", "format=colorlevels=limited"),
            Filter("vf-flip-vertical", "垂直翻转", "vflip"),
            Filter("vf-flip-horizontal", "水平翻转", "hflip"),
            Filter("vf-rotate-180", "旋转 180", "rotate=angle=180*PI/180"),
            Filter("vf-gamma", "伽马修正 2.2", "format:gamma=gamma2.2"),
            Filter("vf-fps", "强制帧数 59.94", "fps=fps=60/1.001"),
            Filter("vf-pad", "填充 16:9 的黑边并居中", "pad=aspect=16/9:x=-1:y=-1"),
            Filter("vf-temperature", "色温修正 6500", "colortemperature=temperature=6500")),

        Group("截屏",
            // The three differ in what ends up in the file, and that is the only thing worth putting on the
            // labels: mpv's own words for them (subtitles / video / window) say nothing to somebody who has
            // not read the manual. 「带着色器」 matters here more than in most players — this client's whole
            // 画质档位 scheme is shaders, so 「what the chain did to this frame」 is a real question, and only
            // the first row answers it.
            Capture("screenshot", "截图 — 当前尺寸（含字幕和着色器）", "scaled+subtitles"),
            Capture("screenshot-original", "截图 — 原始尺寸（不带字幕）", "video"),
            Capture("screenshot-window", "截图 — 整个播放窗口（含控件）", "window"),
            Capture("screenshot-subtitles", "截图 — 原始尺寸（含字幕）", "subtitles"),
            Rule,
            EachFrame("开/关 逐帧截图（原始尺寸，含字幕）", "subtitles"),
            EachFrame("开/关 逐帧截图（原始尺寸，不含字幕）", "video"),
            EachFrame("开/关 逐帧截图（整个播放窗口）", "window")),

        Group("音频",
            Change("audio-next", "切换 音频轨", "音频轨", "cycle", "aid"),
            Flag("toggle-mute", "切换 静音", "静音", "mute"),
            Change("audio-delay-decrease", "延迟 -0.1", "音频延迟", "add", "audio-delay", "-0.1"),
            Change("audio-delay-increase", "延迟 +0.1", "音频延迟", "add", "audio-delay", "0.1"),
            Change("audio-delay-reset", "延迟 重置", "音频延迟", "set", "audio-delay", "0"),
            Rule,
            Group("音频通道输出方式",
                Channels("7.1 声道输出", "7.1"),
                Channels("5.1 声道输出", "5.1"),
                Channels("双通道输出", "stereo"),
                Channels("自动选择以上输出方式", "7.1,5.1,stereo"),
                Change("audio-channels-cycle", "循环切换", "音频通道输出方式",
                    "cycle-values", "audio-channels", "7.1,5.1,stereo", "7.1", "5.1", "stereo", "auto-safe", "auto")),
            // 音量均衡. The two filter strings are MpvOutputOptions', not this file's: 设置 → 音频输出 →
            // 音量均衡 sends the same two at launch, and a menu row that meant something slightly different
            // from the settings row of the same name is the 「界面在骗人」 shape all over again. This row is
            // still worth having — it is the only way to hear the three side by side within one film — but it
            // does not persist, because every playback is a fresh mpv under --no-config.
            Change("audio-normalization", "切换 音量均衡", "音量均衡",
                "cycle-values", "af",
                MpvOutputOptions.DynAudNorm,
                MpvOutputOptions.LoudNorm,
                ""),
            Item("audio-clear-filters", "清空 af 滤镜", "清空音频滤镜", "af", "clr", ""),
            Flag("audio-downmix", "开/关 下混归一化", "5.1 下混归一化", "audio-normalize-downmix"),
            Rule,
            Flag("audio-exclusive", "切换 音频独占模式", "音频独占模式", "audio-exclusive"),
            Flag("audio-hr-seek-drop", "开/关 精确跳转时丢帧", "精确跳转时丢帧", "hr-seek-framedrop")
                with { Requirement = PlayerMenuRequirement.Video }),

        Group("字幕",
            Change("subtitle-next", "切换 字幕轨", "字幕轨", "cycle", "sid"),
            Change("secondary-subtitle-next", "切换 次字幕", "次字幕轨", "cycle", "secondary-sid"),
            Flag("toggle-subtitle", "切换 字幕可见性", "字幕可见性", "sub-visibility"),
            Flag("secondary-subtitle-toggle", "切换 次字幕可见性", "次字幕可见性", "secondary-sub-visibility")
                with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
            Change("subtitle-font", "切换 默认字体", "字幕字体", "cycle-values", "sub-font", "sans-serif", "Microsoft YaHei", "SimSun")
                with { Requirement = PlayerMenuRequirement.TextSubtitle },
            Rule,
            Change("secondary-subtitle-position-up", "次字幕上移", "次字幕位置", "add", "secondary-sub-pos", "-1")
                with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
            Change("secondary-subtitle-position-down", "次字幕下移", "次字幕位置", "add", "secondary-sub-pos", "1")
                with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
            Change("subtitle-delay-decrease", "字幕延迟 -0.1", "字幕延迟", "add", "sub-delay", "-0.1"),
            Change("subtitle-delay-increase", "字幕延迟 +0.1", "字幕延迟", "add", "sub-delay", "0.1"),
            Change("secondary-subtitle-delay-decrease", "次字幕延迟 -0.1", "次字幕延迟", "add", "secondary-sub-delay", "-0.1")
                with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
            Change("secondary-subtitle-delay-increase", "次字幕延迟 +0.1", "次字幕延迟", "add", "secondary-sub-delay", "0.1")
                with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
            Change("secondary-subtitle-delay-reset", "次字幕延迟归零", "次字幕延迟", "set", "secondary-sub-delay", "0")
                with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
            Change("subtitle-position-up", "字幕上移", "字幕上移", "add", "sub-pos", "-1"),
            Change("subtitle-position-down", "字幕下移", "字幕下移", "add", "sub-pos", "1"),
            Change("subtitle-scale-down", "字号 -0.1", "字幕缩小", "add", "sub-scale", "-0.1"),
            Change("subtitle-scale-up", "字号 +0.1", "字幕放大", "add", "sub-scale", "0.1"),
            Rule,
            Item("subtitle-seek-previous", "跳转上一条字幕", "上一条字幕", "sub-seek", "-1"),
            Item("subtitle-seek-next", "跳转下一条字幕", "下一条字幕", "sub-seek", "1"),
            Rule,
            Group("兼容性",
                Change("subtitle-secondary-style", "切换 次字幕样式覆盖", "次字幕样式覆盖", "cycle", "secondary-sub-ass-override")
                    with { Requirement = PlayerMenuRequirement.SecondarySubtitle },
                Change("subtitle-blend", "切换 字幕混合视频帧", "字幕混合视频帧", "cycle", "blend-subtitles")
                    with { Requirement = PlayerMenuRequirement.Video },
                Change("subtitle-color-compat", "切换 字幕颜色转换方式", "字幕颜色转换方式", "cycle", "sub-ass-vsfilter-color-compat")
                    with { Requirement = PlayerMenuRequirement.AssSubtitle },
                Change("subtitle-video-data", "切换 使用视频信息", "字幕使用视频信息", "cycle", "sub-ass-use-video-data")
                    with { Requirement = PlayerMenuRequirement.AssSubtitle },
                Flag("subtitle-bidi", "切换 bidi 双向检测兼容性", "bidi 双向检测兼容性", "sub-vsfilter-bidi-compat")
                    with { Requirement = PlayerMenuRequirement.TextSubtitle },
                Change("subtitle-border-scale", "切换 ass 字幕阴影边框缩放", "ASS 阴影边框缩放", "cycle-values", "sub-ass-style-overrides",
                    "ScaledBorderAndShadow=no", "ScaledBorderAndShadow=yes")
                    with { Requirement = PlayerMenuRequirement.AssSubtitle },
                Change("subtitle-render-style", "切换 渲染样式", "字幕渲染样式", "cycle", "sub-ass-override"),
                Flag("subtitle-timing-fix", "切换 字幕时序修复", "字幕时序修复", "sub-fix-timing"),
                Flag("subtitle-ass-margins", "切换 ass 字幕输出到黑边", "ass 字幕输出黑边", "sub-ass-force-margins"),
                Flag("subtitle-srt-margins", "切换 srt 字幕输出到黑边", "srt 字幕输出黑边", "sub-use-margins"),
                // PGS/VobSub 是位图，mpv 没有 sub-ass-force-margins / sub-use-margins 那样的图形字幕黑边开关；
                // 唯一的内置手段是 stretch-image-subs-to-screen（图形字幕画布铺到整屏、落进黑边，代价是被拉伸）。
                Flag("subtitle-pgs-margins", "切换 pgs 字幕输出到黑边", "pgs 字幕输出黑边", "stretch-image-subs-to-screen"),
                Flag("subtitle-pgs-gray", "切换 pgs 字幕灰度转换", "pgs 字幕灰度", "sub-gray"),
                Item("subtitle-reload", "重载当前字幕", "重载当前字幕", "sub-reload")),
            Steps("subtitle-reset", "恢复初始", "重置字幕状态",
                ["set", "sub-pos", "100"],
                ["set", "sub-scale", "1.0"],
                ["set", "sub-delay", "0"],
                ["set", "secondary-sub-pos", "0"],
                ["set", "secondary-sub-delay", "0"])),

        Group("片段循环",
            Item("toggle-ab-loop", "设定/清除 片段循环", "片段循环:${ab-loop-a} - ${ab-loop-b}", "ab-loop"),
            Toggle("toggle-loop", "开/关 循环播放", "循环播放", "loop-file", "inf"))
    ]);

    private static IReadOnlyList<PlayerMenuNode> Describe(IReadOnlyList<PlayerMenuNode> nodes,
        PlayerMenuRequirement inherited = PlayerMenuRequirement.None)
    {
        return nodes.Select(node =>
        {
            var requirement = inherited | node.Requirement;
            if (node.Kind == PlayerMenuKind.Group)
            {
                requirement |= node.Label switch
                {
                    "画面" or "视频" or "视频滤镜" or "截屏" => PlayerMenuRequirement.Video,
                    "音频" => PlayerMenuRequirement.Audio,
                    "字幕" => PlayerMenuRequirement.Subtitle,
                    "HDR 相关" => PlayerMenuRequirement.Hdr,
                    _ => PlayerMenuRequirement.None
                };
                return node with { Requirement = requirement, Children = Describe(node.Children, requirement) };
            }
            if (node.Kind != PlayerMenuKind.Command) return node;
            requirement |= node.Shortcut switch
            {
                "chapter-previous" or "chapter-next" => PlayerMenuRequirement.Chapters,
                "screenshot-each-frame-subtitles" or "screenshot-each-frame-video" or "screenshot-each-frame-window"
                    => PlayerMenuRequirement.ManagedCapture,
                "frame-forward" or "frame-backward" => PlayerMenuRequirement.Video,
                "subtitle-ass-margins" => PlayerMenuRequirement.AssSubtitle,
                "subtitle-pgs-margins" or "subtitle-pgs-gray" => PlayerMenuRequirement.ImageSubtitle,
                "subtitle-position-up" or "subtitle-position-down" or "subtitle-scale-down" or "subtitle-scale-up"
                    or "subtitle-seek-previous" or "subtitle-seek-next" or "subtitle-render-style"
                    or "subtitle-timing-fix" or "subtitle-srt-margins" => PlayerMenuRequirement.TextSubtitle,
                _ => PlayerMenuRequirement.None
            };
            var properties = node.RequireProperties.Concat(node.Commands.SelectMany(command =>
                command.Count > 1 && command[0] is "set" or "cycle" or "cycle-values" or "add" or "multiply" or "toggle"
                    ? new[] { command[1] }
                    : command.Count > 0 && command[0] is "vf" or "af" ? new[] { command[0] } : []))
                .Where(property => property != "chapter").Distinct(StringComparer.Ordinal).ToArray();
            return node with { Requirement = requirement, RequireProperties = properties };
        }).ToArray();
    }

    /// <summary>
    /// Every node in the tree, parents before children. For anything that has to look at all of them —
    /// the tests that check no submenu is empty and every row runs something.
    /// </summary>
    public static IEnumerable<PlayerMenuNode> Flatten(IEnumerable<PlayerMenuNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;

            foreach (var child in Flatten(node.Children)) yield return child;
        }
    }

    /// <summary>
    /// The runnable rows, flattened in the tree's own DFS pre-order — groups and separators dropped.
    /// <para>
    /// This is the addressing the 独占模式 picture menu uses: the shell serialises <see cref="Root"/> to the
    /// uosc menu and gives each command row a 1-based index into <b>this</b> list; a click sends that index
    /// back (<see cref="Mpv.VideoWindowContract.MenuIndex"/>) and the host runs <c>Commands[index-1]</c>
    /// through the same <c>RunMenuNodeAsync</c> the integrated menu uses. One catalogue, one execution — so
    /// the two pipelines cannot describe different menus. The serialiser must number command rows in this
    /// same order (a test pins that the two walks agree).
    /// </para>
    /// </summary>
    public static IReadOnlyList<PlayerMenuNode> Commands { get; } =
        [.. Flatten(Root).Where(node => node.Kind == PlayerMenuKind.Command)];

    /// <summary>
    /// 「更多」里「播放信息…」那一行执行的快捷键动作。那一行不在目录树里，而集成侧与独占侧的「更多」都要
    /// 从同一个 Id 取当前键，所以它留在这里，和目录行的 <see cref="PlayerMenuNode.Shortcut"/> 是同一份词汇。
    /// </summary>
    public const string PlaybackInfoShortcut = "show-playback-info";

    /// <summary>
    /// 目录里「非前台窗口无法点击画面播放/暂停」那一行的宿主动作（2026-11-20 从「更多」移进「导航」，
    /// 2026-12-11 改名并反向）。与 <see cref="BackgroundClickShortcut"/> 同一个 Id：菜单行、快捷键、uosc 的
    /// MenuIndex 回包走的是同一件事。
    /// </summary>
    public const string ActivationClickAction = "toggle-background-click";

    /// <summary>
    /// 「非前台窗口无法点击画面播放/暂停」那一行的快捷键动作（2026-11-20 用户令「记得加快捷键」）。
    /// 与 <see cref="PlaybackInfoShortcut"/> 同一个道理：菜单行的右列都要从同一个 Id 取当前键。
    /// </summary>
    public const string BackgroundClickShortcut = ActivationClickAction;

    /// <summary>
    /// 上面那一行打勾用的键 —— 不是 mpv 属性，宿主读 <c>PlaybackSettings.BlockInactiveClickPlayback</c>
    /// 后以 yes/no 填进读数表（<c>PlayerViewModel.ReadMenuChecksAsync</c>），两条管线据此显示当前档。
    /// </summary>
    public const string ActivationClickSettingProperty = "momoka/settings/activation-click";

    /// <summary>Host action and setting key for the current video download-rate readout.</summary>
    public const string NetworkSpeedAction = "toggle-network-speed";

    public const string NetworkSpeedSettingProperty = "momoka/settings/network-speed";

    /// <summary>Host action and setting key for the file metadata subline.</summary>
    public const string FileInfoAction = "toggle-file-info";

    public const string FileInfoSettingProperty = "momoka/settings/file-info";

    /// <summary>
    /// 目录行右列要显示的快捷键文字：动作 Id → 当前生效键的屏上写法。取自 <see cref="ShortcutCatalog.Resolve"/>，
    /// 所以设置页重绑后这里跟着变；显式解绑的动作不进表，那一行就不显示右列，而不是显示一个按下去没用的键。
    /// </summary>
    public static IReadOnlyDictionary<string, string> ShortcutTexts(IReadOnlyDictionary<string, string> bindings) =>
        ShortcutCatalog.Resolve(bindings)
            .Where(pair => !pair.Value.IsEmpty)
            .ToDictionary(pair => pair.Key, pair => ShortcutCatalog.Format(pair.Value), StringComparer.Ordinal);

    /// <summary>
    /// The distinct property keys any row's <see cref="PlayerMenuNode.State"/> reads, deduplicated — 解码方式's
    /// eight rows share one 「hwdec」 read. The client reads exactly these when the 画面菜单 opens and ticks each
    /// row against the answers（<see cref="PlayerMenuNode.IsCheckedBy"/>）, so the read cost is one round trip
    /// per property however many rows use it. Host setting keys such as
    /// <see cref="ActivationClickSettingProperty"/>, <see cref="NetworkSpeedSettingProperty"/> and
    /// <see cref="FileInfoSettingProperty"/> are filled from preferences rather than queried from mpv.
    /// </summary>
    public static IReadOnlyList<string> CheckProperties { get; } =
        [.. Flatten(Root)
            .Where(node => node.State is not null)
            .Select(node => node.State!.Property)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// A rule between two runs of items. A property rather than a shared instance so that
    /// <see cref="Root"/> can use it: a static initializer reading another one declared below it gets
    /// null, and a null separator is a crash rather than a missing line.
    /// </summary>
    private static PlayerMenuNode Rule => new(PlayerMenuKind.Separator, string.Empty, [], string.Empty, []);

    private static PlayerMenuNode Item(string shortcut, string label, string notice, params string[] command) =>
        Steps(shortcut, label, notice, command);

    private static PlayerMenuNode Change(string shortcut, string label, string caption, string verb, string property,
        params string[] values) =>
        Item(shortcut, label, caption + ":${" + property + "}", [verb, property, .. values]);

    private static PlayerMenuNode Steps(string shortcut, string label, string notice, params string[][] commands) =>
        new(PlayerMenuKind.Command, label, commands, notice, []) { Shortcut = shortcut };

    /// <summary>A radio choice: ticked when <paramref name="property"/> reads back exactly <paramref name="value"/>.</summary>
    private static PlayerMenuNode Pick(string label, string notice, string property, string value,
        PlayerMenuMatch match = PlayerMenuMatch.Equals) =>
        new(PlayerMenuKind.Command, label, [["set", property, value]], notice, [])
        {
            State = new PlayerMenuState(property, match, value, Radio: true)
        };

    /// <summary>A 宽高比 radio choice: ticked when video-aspect-override matches the ratio（「no」＝关）.</summary>
    private static PlayerMenuNode Aspect(string label, string value) =>
        Pick(label, "宽高比:${video-aspect-override}", "video-aspect-override", value, PlayerMenuMatch.Ratio);

    private static PlayerMenuNode Decoder(string label, string value) => Pick(label, "解码方式:${hwdec}", "hwdec", value);

    private static PlayerMenuNode Sync(string value) => Pick(value, "帧同步模式:${video-sync}", "video-sync", value);

    private static PlayerMenuNode Channels(string label, string value) =>
        Pick(label, "音频通道输出方式:${audio-channels}", "audio-channels", value);

    /// <summary>An on/off row: ticked when <paramref name="property"/> reads truthy（mpv 的 flag 回 「yes」）.</summary>
    private static PlayerMenuNode Flag(string shortcut, string label, string caption, string property) =>
        Change(shortcut, label, caption, "cycle", property) with { State = new(property, PlayerMenuMatch.Bool) };

    /// <summary>An on/off row whose 「on」 is a positive number（裁切填充 panscan 0↔1）.</summary>
    private static PlayerMenuNode Filled(string shortcut, string label, string caption, string property) =>
        Change(shortcut, label, caption, "cycle-values", property, "0.0", "1.0") with
        {
            State = new(property, PlayerMenuMatch.Positive)
        };

    /// <summary>An on/off row whose 「on」 is one named value（loop-file 的 inf↔no）—— toggle, not radio.</summary>
    private static PlayerMenuNode Toggle(string shortcut, string label, string caption, string property, string on) =>
        Change(shortcut, label, caption, "cycle-values", property, on, "no") with
        {
            State = new(property, PlayerMenuMatch.Equals, on)
        };

    private static PlayerMenuNode Filter(string shortcut, string label, string filter) =>
        Item(shortcut, "开/关 " + label, "视频滤镜:${vf}", "vf", "toggle", filter);

    private static PlayerMenuNode Capture(string shortcut, string label, string mode) =>
        Item(shortcut, label, "截图已保存到 ${screenshot-directory}", "screenshot", mode);

    private static PlayerMenuNode EachFrame(string label, string mode) =>
        Item("screenshot-each-frame-" + mode, label, "已切换逐帧截图；再次执行停止，目录:${screenshot-directory}",
            "screenshot", mode + "+each-frame");

    private static PlayerMenuNode ColorControls()
    {
        (string Property, string Label)[] colors =
        [
            ("contrast", "对比度"), ("brightness", "明度"), ("gamma", "伽马"), ("saturation", "饱和度"), ("hue", "色相")
        ];
        var rows = new List<PlayerMenuNode>();
        foreach (var (property, label) in colors)
        {
            rows.Add(Change(property + "-decrease", label + " -1", label, "add", property, "-1"));
            rows.Add(Change(property + "-increase", label + " +1", label, "add", property, "1"));
        }
        rows.Add(Rule);
        rows.Add(Steps("color-reset", "重置", "重置调色", [.. colors.Select(color => new[] { "set", color.Property, "0" })]));
        return Group("调色", [.. rows]);
    }

    private static PlayerMenuNode Group(string label, params PlayerMenuNode[] children) =>
        new(PlayerMenuKind.Group, label, [], string.Empty, children);
}
