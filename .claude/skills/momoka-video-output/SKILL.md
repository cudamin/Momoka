---
name: "momoka-video-output"
description: "Momoka 视频输出三卡到 mpv 的选项落地、HDR/杜比语义、管线优先级、profile 恢复与运行期着色器切换。用于审查或修改 VideoSettings、MpvOutputOptions、HdrOptions、MpvProfiles、LibMpvPipelinePolicy、ShaderSwitch、画面菜单与视频设置；具体着色器门控和档位表另见 mpv-shader-quality。"
---

# Momoka — 视频输出与 HDR/杜比设置

规则归 [CLAUDE.md](../../../CLAUDE.md)，命令归[开发与验证](../../../docs/开发与验证.md)。本技能只说设置落地与可验证边界，不另立授权或交付豁免。链的资源、许可、组合门控见[着色器说明](../../../assets/shaders/README.md)与 [mpv-shader-quality](../mpv-shader-quality/SKILL.md)。

## 优先级与显示事实

- **写选项的顺序固定：** `MpvBaseline` → `MpvOutputOptions`（profile、视频/HDR、音频、字幕）→ 着色器前置参数；内置后端最后应用 `LibMpvPipelinePolicy`。后写覆盖前写，列表操作不能压成普通字典。
- **内置管线锁 `vo=gpu-next`，Required 失败中止，不回退其他路径。** 集成管线锁 `gpu-api=d3d11`（合成交换链只存在于 D3D11 路径）；独占管线跟随设置页「图形接口」（默认 `vulkan`，配 `gpu-context=winvk`；空＝自动；d3d11 专属选项只在该路径钉出）。换片签名吃进这项设置，改了走重启。以上由 `BackendLifecycleTests`、`PlaybackTests` 钉住。
- **用户指定的显示例外要保留。** 2026-10-11 令：集成模式保留「图形接口」行但不要下拉框，用 `SettingFactRow` 只读显示 D3D11；独占与外部后端恢复可编辑。不把强制有效值写回保存的接口偏好。2026-10-13 令：音频同步保留插值行，只读显示「关闭」，切回自动或显示同步恢复原选择；不把「关闭」加进真实 `tscale` 目录。两条都是展示例外，不扩展到其他无效设置。
- **条件行按有效值显隐。** 显示同步/高帧率回退、抖动位深、去色带强度、画质预设与基础卡的联动，都只按真正会跑的值显隐；隐藏不清空偏好。内置 `fast` 的 `dither=no` 会让继承它的抖动隐藏位深；外部预设内容未知，不套此推断。真实控件切换与宽窄布局由设置页契约测试覆盖。
- **`MpvRenderCheck` 按真正会跑的值问：** 集成按契约强制值（`pipelineOwned`），独占与外部按设置存值。hwdec 不受管线锁定，出厂默认 `auto-copy-safe`；空值「不指定」和 `no`「关闭」合并，旧空值/未知值归一成 `no`；`auto-safe`＝`auto`、`auto-copy-safe`＝`auto-copy` 各列一项，原生与复制不合并（`VideoOutputTests`）。
- **大小写归一。** `SettingsMigration.Choice` 匹配大小写不敏感，但必须返回目录的规范拼法；随包内核拒绝 `YES`、`Spline` 等变体，原样保留会导致起播拒绝或条件规则失效（`VideoOutputTests`）。
- 视频三卡统一「下次播放生效」。本次着色器偏好由 `ShaderAutomationSettings.Snapshot` 固定；候选源共用快照，换屏只重算尺寸，不顺带采用后来修改的设置。固定 Monitor 方案与 `OutputWatch` 用同一目标/分类；同档/全屏仅记尺寸，不因切链在飞而重复排同方案事务（[真实 VM 专项](../../../tests/Momoka.ShaderMonitorPolicyTests/README.md)）。

## profile 与切链恢复

`profile=fast/high-quality` 只是一个名字。恢复必须读运行内核的 `profile-list`，由 `MpvProfiles.Expand` 展开真实选项；缺 profile、循环或无效 JSON 不可当空配置，`default` 不额外套预设。

切链的判断准则：

1. 固定句柄与播放代次，串行切链；检查目标文件，读预设与 `option-info/<名>/default-value`，不把读取失败替成常量。
2. `glsl-shaders` 用无损列表（内置 mpv_node、外部 IPC JSON）；前置选项先设、链最后设，逐条核对返回。失败恢复整套快照；代次变化不回滚；回滚失败置 `ShaderStateKnown=false`。
3. 集成可把八项一次交给受控临时配置并合并 `UPDATE_VIDEO`；`mpv_load_config_file` 部分失败也可能返回 0，必须在同一 native 文件代次闸门内完整读回。独占和外部继续逐项命令。
4. **成功只表示配置完整下发，不表示 GLSL 已编译或执行。** 文件预检、原生日志、`vo-passes` 各自覆盖不同问题；`FileGeneration` 与 service generation 不同，不能用计数推定同文件；服务未接班的空档拒新事务。

空列表与 `set glsl-shaders ""` 读回的单个空项不等于失败，`null` 才是不可读。切链与画面菜单按提交次序共用队列；「恢复自动」出队读当前方案，换屏成功后补交最新方案；静态菜单可缓存，动态子树每次重建，单选组隔离（`VideoOutputTests`、`ShaderTransactionTests`、[执行点专项](../../../tests/Momoka.ShaderCommandGenerationTests/README.md)）。

## HDR 与杜比

- HDR 源且模式为 tonemap/passthrough 时接管目标空间，启动选项不让自动 ICC 覆盖；映射到 SDR 用 `target-trc=bt.1886`、`target-prim=bt.709`，不套 HDR `target-peak`。
- HDR 输出：hint=auto、hint-mode=target，按显示器能力映射，不强制 `tone-mapping=clip`。显示设备是否真正收到 HDR，不能靠选项接受证明。
- **四个独立亮度：** target-peak、hdr-reference-white、sub-hdr-peak、image-subs-hdr-peak。内核只收 10–10000 的整数 nits（带 `.0` 的文本也拒绝），`ClampNits` 在存储、控件与下发端统一四舍五入；`hdr-contrast-recovery` 是 0–2 小数，不能沿用整数规则；图形字幕默认 1000；参考白不等于显示器背光（`VideoOutputTests`）。
- 杜比/HDR10+ 关闭项组成单条带标签 `vf=@momoka-hdr:format=…` 链。关 RPU 不等于 HDR10 回退；Profile 5 可能偏色；增强层开关不是全部 Profile 7 FEL 已支持的证明。
- 临时菜单「输出模式」成套切换目标曲线、色域、hint、峰值和 ICC；切模式把峰值恢复自动并关闭 ICC，不改全局设置、参考白、字幕亮度或映射算法（`VideoOutputTests` 的 HDR 菜单反例）。

## 其他容易冲突的选项

- 抖动算法与 dither-depth 独立；继承 profile 可能得到 `dither=no`，不等于强制关闭全部抖动。
- hdeband 由高度 ≤576 的老片源轴决定，要求 `deband=no`；运行期菜单同样要尊重 `ShaderChainRules.ConflictsWith`，不能打破互斥。
- 插值和同步由 `ResolveSync` 一处决定；音频同步下显式抑制插值，高帧率/高刷新率回退用实际起播输入。
- 网络缓冲按 `NetworkScopeRule` 分内网/外网两组，四条一起下发（`cache=yes`、`demuxer-max-bytes`、后向取其一半的 `demuxer-max-back-bytes`、`cache-secs`）；装机默认 256 MB/30 秒，没有「0＝跟随内核默认」。改完下次起播生效，同窗换片按新计划重发（`PlaybackTests`）。
- 独占先 Detach 播放页，显示器尺寸/刷新率委托仍属宿主窗口，不能随页面清空；外部独立视频窗口跨显示器的读数覆盖另验。

## 验证阶梯

1. **规则。** 当前编译的 `VideoOutputTests`、`ShaderTransactionTests`、`PlaybackTests`、`SettingsTests`、`InlineSwitchTests`、`MpvUiTests`；覆盖拒绝/异常、快照、profile、列表、门控和代次，不只正常返回。
2. **随包内核与离线宿主。** 无媒体句柄隔离 config/scripts/audio/video，问默认值/候选/范围，再用真实 `LibMpvHandle`＋服务核对列表/切链/恢复；退出 0 必须配断言结果。真实控件宿主用临时默认数据、不走普通启动/DI/登录，检查三卡、自动/手动、失焦/清空、保存失败重试、后端切换、独占 Detach。
3. **实际画面与门禁。** 官方 Computer Use 语义定位；用已核实位深/色域/帧率的素材，固定尺寸和时间点，记录 `vo-passes`、日志和截图。命令接受、pass 存在、像素变化、耗时不是同一种结论。发布按 CLAUDE 与 `tools/test-shader-publish.ps1` 验哈希/缺失/损坏/多余。

`--show-settings 视频输出` 是普通启动，**不是离线入口**；`--dump-ui` 仅自检消费。不能操作真实设置后整份恢复来假装隔离。三条播放探针固定集成，不覆盖独占/uosc 或外部真实进程。

## 来源

选项语义先问随包内核；版本、上游配置和其他播放器参考的边界见 [references/sources.md](references/sources.md)。当随包 DLL 版本变化，重新核对钉版文档、profile 与所有新增候选值，不把本地 mpv.conf 等同于上游当前配置。
