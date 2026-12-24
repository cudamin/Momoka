---
name: "momoka-subtitles"
description: "Audit, fix and verify Momoka subtitle settings and playback behavior. Use for subtitle language selection, forced/foreign-audio modes, ASS/SRT/PGS styling, bilingual or secondary subtitles, color inputs, previews, external subtitle management, settings persistence and same-window episode switching; also use when comparing subtitle features with mpv.conf, dyphire/mpv-config, IINA or mpv.net."
---

# Momoka 字幕审查、修复与验证

先读仓库 [AGENTS.md](../../../AGENTS.md)。播放边界、凭据、并行写入和交付要求以它为准；当前命令、开关和报告路径见[开发与验证](../../../docs/开发与验证.md)。本技能只放字幕专项判断与实测陷阱，不另立安全或发布政策。

后端、管线、播放生命周期或 uosc 联读 [momoka-playback](../momoka-playback/SKILL.md)；Emby 请求和鉴权见 [momoka-emby-api](../momoka-emby-api/SKILL.md)，设置页与控件接线见 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)，证据判读见 [momoka-verification](../momoka-verification/SKILL.md)。

## 先判断任务类型

- 只问“审查／缺什么／是否正常”：只给评估，不直接改代码。默认只读，只有任务授权了验证或文件报告才构建、运行探针或写报告；纯审查不发布应用。
- 明确要求修复：只修已确认问题。双字幕面板、AI、独立下载源属于扩展，不混进缺陷修复。补功能先盘点已有能力，明确新增范围、依赖与副作用才实施，不能从参考项目整包推定授权。

## 功能链核对（入口以当前源码为准）

对每个选项记录：**界面含义 → 内存设置 → 保存/归一化 → 起播参数 → 实时应用 → 复位/换片**。

- 设置页与外观默认：`SettingsViewModel.SubtitleCard/Live`、`SettingsPage.xaml`、`AppSettings`、`SettingsMigration`、`MpvOutputOptions`；HDR 字幕亮度另见 `SettingsViewModel.Video.cs`、`HdrOptions`。
- 选轨与规划：`TrackSelection`、`TrackLanguagePriority`、`KeywordFilter`、`MpvTrackMap`、`PlaybackPlanner`；实时与换片：`PlaybackService`、`InlineSwitch`。
- 服务器字幕、预览与颜色、独占次字幕：`SubtitleDialog`、`ItemCommands.Server.cs`、`ServerSubtitles`、`SubtitlePreviewPlan`、`HtmlColorSelection`、`assets/mpv-ui/scripts/uosc`。

不要根据陈旧注释判断功能不存在。尤其区分：内置 libmpv 与外部 mpv.exe；集成管线与独占 uosc；全局持久偏好与本片临时调整；内封文本、外挂文本、内封图形和服务器无法提供的外挂图形轨；“未选中字幕 sid=no”与“轨道已选但 sub-visibility=no”。

## 自动选择的关键不变量

- 先解析用户最终选定的音轨，再判 `ForeignAudioOnly`；默认中文、手选日语和反方向都要测。`其他字幕` 是字幕候选通配项，不代表用户能听懂任何语言。
- 自动候选必须可加载；无编号的轨道不能成为看似成功的自动结果。按[显隐规则](../../../docs/rules/架构与代码规范.md#功能可用性与显隐)隐藏不可加载入口，执行层仍拒绝。
- `SubtitleChoice.None` 与 `Off` 不可混用：前者把选轨交给 mpv，后者发 `--sid=no`。`ForcedOnly` 元数据缺失时保守：没有可确认且可加载的强制轨就返回 `Off`，不普通 `auto`；显式有效选轨/关闭优先。
- 语言、标题关键词、forced/default 是不同维度。语言匹配只看语言字段；标题关键词按固定次序排优先级，“候补”只软降权；不恢复标题猜语言或硬排除。默认轨回退不等于任意语言兜底，检查无默认、空语言表、回退关闭、强制模式及不可用默认轨的组合。
- 交给 mpv 时不能只发 `slang`：`SubtitleMpvConfig.From` 一并推导 `subs-match-os-language=no`（始终屏蔽 OS 语言隐式加入，空语言表也不例外）、`subs-with-matching-audio`（`ForeignAudioOnly` 下发 `no`，其余 `yes`）、`subs-fallback` 与 `subs-fallback-forced`（空语言表恒 `default/yes`，不受回退开关影响；含「其他语言」时 `yes/yes`；仅强制模式 `no/always`；其余按开关 `default/yes` 或 `no/no`，关开关必须同时关 forced 避免异语强制轨冒出来）。四条选项随 `PlayerOptions` 进内置 libmpv、外部 mpv.exe 与本地文件计划；`InlineSwitch.PerFilmNames` 在换片时按新票重写或恢复 mpv 出厂值，且不进启动签名。已知 mpv 边界：(1) `subs-fallback-forced=always` 不能阻止 mpv 选中仅有普通轨且匹配 `slang` 的字幕，因此无元数据的 `PlanLocal` 与缺元数据的服务器流一样在 `ForcedOnly` 下保守关闭（`--sid=no`）；(2) 容器同时含 `zh-Hans`/`zh-Hant` 时能精确区分，但仅有单条 `zh-Hant` 时 `slang=zh-Hans` 仍会按主语言码 `zh` 前缀命中；(3) mpv 只有单层 `slang` 与全局 `subs-fallback`，把「其他语言」排在具体语言之前时只有客户端选轨按排序截断，mpv 侧仍先匹配具体语言码、无匹配才接受任意轨，不能宣传成「先任意再指定语言」。
- 更新实际选择时也更新“自动”行说明，不能实际播日语、下拉却还说按中文音轨不显示字幕。
- **下拉标签是拼出来的，不是服务器原话。** `MediaStream.ToDisplayLabel` 把语言码、编码短名和可识别标题换成人话；飞牛只给 `chi`/`subrip` 时显示「中文 · SRT」（2026-11-08 用户反馈）。**只改显示**：标题匹配、语言匹配读的仍是 `Title` 与 `Language` 原文（`EmbyTests` 钉住组合规则与反例）。

## 外观：测内核，别照抄注释

查询随包内核的 `mpv-version`、`option-info/<name>/default-value`、`choices` 与范围；版本不同，默认值和别名也可能不同。

- `sub-ass-override` 默认 `scale` 让 ASS/SSA 自带样式优先、设置行大面积失效；盒样式的几何与实测陷阱见 [momoka-playback](../momoka-playback/SKILL.md) 指向的「实测 mpv/libass 陷阱」参考，这里不重抄。PGS/VobSub 是图片，字体/文字颜色本来就不能像 SRT 一样改。
- 颜色：HEX/RGB 原值保留；整数 HSV 只作显示值或用户主动编辑 HSV 时的输入。内核 `#AARRGGBB` 按字节下发，三位小数 RGB 会产生一阶色差，透明度量化到最近的 8 位 alpha；典型回归值由 `HtmlColorTests`、`SubtitleBehaviorTests` 钉住。
- WinUI `TextChanged` 延后触发，不能只靠赋值期间的 `_quiet` 抑制回填；同步 `TextChanging` 记录是否用户输入，异步阶段再刷新预览和保存。捕获丢失要取消未提交的拖色。
- 预览不是 libass 真帧，不把字形/实际屏幕大小近似伪装成精确效果。
- **未指定值的实时路径要显式恢复默认。** 仅停止发送一个选项不会清除播放中已设置的旧值。

## 生命周期与危险操作

- 恢复默认、导入备份与逐项编辑共用外观应用逻辑；检查画面、预览和持久值一致。同片外观批次按编辑版本串行，已知默认值先收集再写；不支持的选项跳过，读数未知或写入拒绝在应用其余已知项后返回可见的部分失败，不猜默认值、不无声废弃整批。同窗换片并入完整 `SubtitleStyleOptions`，不能只复位菜单碰到的两项。
- 备用源重试可以清源相关的流索引，不可撤销用户明确关闭字幕；缺字幕元数据不等于缺音轨信息，已知母语仍先执行 `ForeignAudioOnly` 的关闭规则。
- `track-list/selected` 同时含主次字幕；上报用 `main-selection`（0 主、1 次）、容器 `ff-index` 或实际 `external-filename`，未知/本地外挂不猜服务器索引。`PlaybackTrackState` 关闭 -1、未知 null。保存失败留可见未保存状态与重试入口；重试保存当前内存值，不重新导入、不重复删除、不静默回滚整份真实配置。
- 集成页拖入字幕：WinRT 读取前捕获原页面、VM 与 `InteractionContext`，读取/交接路径前后和每次 `sub-add` 前后复核；绝不在 await 后改用替换文件。Detach/Re-Attach、替换 VM 或文件结束旧批次及其反馈（[Momoka.SubtitleDropOwnershipTests](../../../tests/Momoka.SubtitleDropOwnershipTests/README.md) 跑生产节点与真实 Core 命令，不证明真实 Windows 拖拽）。
- 区分 `sub-remove`（本次卸载）与 Emby DELETE（服务器文件删除）。删除前显示媒体文件、字幕名、影响和不可撤销性，确认前请求数必须为零；确认后重读完整字幕快照，变化或无法区分的同标签文件拒绝删除。GET/DELETE 不是原子操作，不宣称防住服务器并发替换。
- 文件绑定包含最终协议目标：Emby 三种操作用原条目及已捕获的 `MediaSourceId`；Jellyfin 三种操作和复读用源 `Id` 对应的版本条目，不把默认首源当主条目。无有效版本目标时拒绝，不能退回另一个版本（`subtitle-target-fixture` 覆盖）。
- Jellyfin 下载 204 没有可靠确认：保留未确认状态，只允许刷新与关闭，不显示“已添加”；回读没有候选 ID，新增数量/语言/标题不能追认成功；新列表通过 `NeedsRefresh` 交回原详情，不自动重发下载。
- 字幕写与其自动确认读阻止关闭和并发写。写入回执不明时先记 `NeedsRefresh` 再允许关闭；立即关闭、恢复 GET 失败或关闭时该手动读仍在途，都必须把欠项交给当前父页。`Touched` 只表示显式完成的写，不是成功读；恢复只读、不重放写。本地校验、权限异常和明确 4xx 不新添欠项；原调用者同时核对 `(Touched || NeedsRefresh)` 与原 scope（[Momoka.SubtitleDialogTests](../../../tests/Momoka.SubtitleDialogTests/README.md) 每次编译提取当前 caller/parent 生命周期方法；不代表真实 WinUI 输入或服务器处理）。
- WinUI 同一 UI 线程不能叠两个 ContentDialog；已有字幕管理对话框内用明确的内联确认或关闭后串联确认，取消优先，Enter 不默认执行删除。

## 参考开源项目的方式

只读用户指定的配置，不导入或覆盖；引用固定版本/提交，区分发布版与开发分支。[mpv 文档](https://mpv.io/manual/stable/)按实际内核匹配的提交解释语义；[dyphire/mpv-config](https://github.com/dyphire/mpv-config)、[IINA](https://github.com/iina/iina)、[mpv.net](https://github.com/mpvnet-player/mpv.net)、[mpv-sub-select](https://github.com/CogentRedTester/mpv-sub-select) 参考操作分类、主次控制、精确同步和音轨/字幕配对。

不把本地 `sub-auto=fuzzy`／字幕目录扫描直接套到 Emby HTTP 流；不默认固定 GB18030 处理所有非 UTF-8 字幕。

## 网页端字幕编辑器

- Jellyfin 本地上传用逐版 ComboBox、系统选择器和原始字节 Base64；没有当前 `CanUploadSubtitles` 就隐藏整段，下载/管理员权限不能授予上传。仅权限隐藏保留草稿；切版清空草稿/候选/删除确认。写、未知回执和过期读锁定版本；成功 GET 只解锁已确认写。重载仅在对话框接受当前读 owner 时推进服务快照；页面/选择器守卫覆盖每个 WinRT 读取边界。六种扩展名跟随 Jellyfin Web；10 MiB 是本地上限（`JellyfinSubtitleUploadTests`）。
- Emby 用当前网页编辑器（不是手册旧图）核对可见搜索表单：保留语言、“仅强制字幕”、整行搜索按钮和空结果配置帮助；不恢复已删除的“要求哈希匹配”行。Jellyfin 无法应用该搜索过滤，整行强制字幕收折；条件变化时清空过期结果，不能清掉用户已选语言或仅强制偏好。
- `SubtitleDialog.ProbeSearchAsync` 用真实控件＋假操作检查条件、空/结果/错误/重试、互斥和迟到拒绝；捕获回调覆盖宽窄布局，分别保存 `subtitle-search-*-render.png` 与 `-screen.png`。留屏必须启动可见窗口，隐藏进程给不了屏幕像素证据；用例见[验证矩阵](references/test-matrix.md#网页端字幕搜索)。

## 验证阶梯

1. **纯规则。** 先编译当前 Core＋测试，再跑 `SubtitleBehaviorTests`、`SubtitleForcedOnlyTests`、`SubtitleManagementTests`、`SubtitleTargetTests`、`SubtitlePreviewTests`、`HtmlColorTests`、`ServiceTests`、`PlaybackTests`、`InlineSwitchTests`。
2. **裸内核与真实控件离线探针。** 裸内核无媒体上下文读参数；换片只用本地临时 SRT＋合成画面，禁用户配置、脚本和网络。`--probe-subtitles` 在真实设置加载前分流，用临时默认设置、假操作委托和禁止 HTTP 的处理器；`inspect` 留屏，用 `--screen`、`--theme`，不与播放/导航/自检开关混用。
3. **视觉和 UI 操作。** 用官方 Computer Use 技能先语义定位；验证取消仍留字幕、未保存/重试、双行背景盒、窄窗口与缩放。没有挂树的 TextBox 可能不发 TextChanged，先让真实控件 Loaded 再检查。
4. **项目交付门禁。** 按当前 AGENTS.md 执行；测试与桌面探针串行。已有失败照实报，不因为归因旧版称全绿。

详细组合见[验证矩阵](references/test-matrix.md)。

## 汇报格式

先说结果，再列：修复范围、实际通过/失败/跳过数、发布是否更新、未覆盖部分、可复现证据路径。审查时分开“已确认缺陷”“已有但入口分散”“新功能建议”。不以测试数量代替用户可见行为，也不把预览断言当内核渲染真值。
