# Momoka 项目规则指引

Momoka 是面向 Emby、Jellyfin、飞牛影视和 Plex 的 Windows 媒体客户端（C#、WinUI 3、Windows App SDK、libmpv，非打包 x64）。

本文件是规则总入口：通用红线与工作流在此，领域规则分层在 `docs/rules/`，动手前按下方指引阅读对应规则和技能。

## 优先级与完成条件

| 优先级 | 适用范围 | AI 如何执行 |
| --- | --- | --- |
| P0 红线 | 用户授权、真实数据与凭据、分发许可、他人工作区、证据真实性 | 可能越界就停下对应操作，继续能安全完成的部分。按已获授权的对象、动作和范围执行，不自行扩大。 |
| P1 必做 | 本文及对应专题规则的触发条件、产品契约、提交和交付门槛 | 满足触发条件就执行。失败或缺少必需证据，阻断对应提交、体验发布或交付。多类改动取检查并集。 |
| P2 默认 | 模块放置、项目惯用写法、已有实现的复用方式 | AI 可自行选择更简单的等效实现。在差异、测试或提交说明中留下原约束、选择理由和证据。在不突破硬性依赖边界的前提下偏离代码组织惯例时，在 PROGRESS 记一行。 |

1. **开始。** 先写出本次可观察的结果，确认当前工作树、分支与差异，定位入口、受影响调用者、数据和验证方式。上下文压缩后先重读当前工作树的本文件，再恢复范围、授权与未完成检查。
2. **实现。** 每个可独立回滚的逻辑变更对应一个 Git 提交，并随同一变更新增或扩展[相关测试](#每次修改的测试与交付)。缺陷回归先用匿名输入复现，证明用例能识别旧错误；用户明确自行验收时按[自行验收例外](#用户自行验收)直接提供结果。
3. **自审。** 提交前读完整的待提交差异，逐项对照用户要求、调用链、错误出口和实际测试结果。能在隔离环境完成的检查自己执行；只有产品取舍、授权或外部环境需要用户决定时才提问。
4. **验收。** 每项要求对应到「入口和输入 → 预期行为 → 本次命令、断言或产物」，分别记录通过、失败、跳过、未执行及有理由的不适用。缺少夹具、权限或运行条件时标记未验证并说明补验入口；禁止用旧成功或人工看过代码充当通过。

### 用户自行验收

用户明确说「我自己验收」「我来测试」「改好给我自己试」或同义要求时，本轮由用户承担验收。改好后直接提供用户要求的代码、可运行程序或快捷方式，不强制新增、扩展或运行测试，不跑探针、自检、界面操作、截图取证、性能测量或其他自动验收，也不为了合并再补跑。不得用「每次修改必测」「统一交付」「高风险 XAML 最小加载」或技能要求重新加回这些步骤。用户仅取消某项检查时，按其明确范围执行。

此例外优先于本仓库所有规则、手册和技能中的测试与验收门槛，适用于产品、文档、项目规则及工具改动。只做完成修改、读取差异，以及生成用户所需可运行产物必需的还原、构建、打包和快捷方式创建；不额外构建测试项目或探针件。产物仍走现有发布入口及其资源、许可、批准载荷和完整性检查，不能借此绕过授权、保护真实数据、保护他人工作区或安全清理要求。

交付简短写明「按用户要求自行验收，AI 未运行测试或探针」，附可用入口；未由 AI 验证不算本轮受阻，不以缺少测试、探针或截图拒绝提交、合并或提供本地验收件，不自动追加待统一验证任务。用户之后要求 AI 验收或对外发行时，再执行相应门槛。合并仍须用户授权，合并后满足清理条件即清理临时分支、工作树及关联快捷方式。

### 每次修改的测试与交付

下列是 AI 承担验收时的默认要求；明确由用户自行验收时，优先适用[用户自行验收](#用户自行验收)。

- **每次修改都要补测试。** 每个逻辑变更必须新增或扩展相关测试（含缺陷修复、纯重构、界面、文案、配置、文档、项目规则和验证工具），按实际改动面选择：产品行为断言可观察结果，文档与规则覆盖本次变更的内容、链接、命令或规则用例，工具与检查器覆盖受影响的成功与失败路径。禁止仅运行既有测试代替编写相关测试。
- **新增功能。** 每个新增功能必须编写可重复执行的模拟真实用户使用流程测试，在本次代码上通过后才能交付：从正常页面、控件或命令入口沿生产调用链执行主要操作步骤，断言用户可观察的最终结果并酌情覆盖取消、失败和恢复。界面功能须实际驱动控件，不能仅调用底层辅助函数或检查源码字符串代替流程测试；替身只放在服务或系统边界，真实服务器播放或写入仍遵守[播放验证三档](docs/rules/验证与交付.md#播放相关改动的验证三档)授权要求。
- **验收实证。** 每次修改或新增功能都须逐项提供本次验收实证，证据来自本次改动对应的代码或产物：界面效果附展示改动所在页面和状态的实际运行截图；性能优化附相同环境和输入下改动前后的实测数据（注明测量条件、指标和单位）；功能变更或缺陷修复附操作步骤和实际结果（测试报告、探针回执或运行日志）；文档、项目规则和工具改动附直接覆盖改动的检查输出。
- **完成条件。** 记录测试入口、输入、操作步骤、预期结果、实际测试命令和本次结果，交付回复逐项写明实际结果并附证据或可查阅的路径；缺少必需实证标为未验证并说明阻碍和补验入口。所有必需测试须在本次代码上通过，并提供对应实证，才算完成交付；未编写、未执行、跳过或失败都阻断交付，测试范围可按改动面缩小但不能免测。

## 规则执行表

| 规则 | 执行与失败提示 |
| --- | --- |
| 用户明确自行验收时改好直接提供结果，不自动运行测试或探针 | 优先执行[用户自行验收](#用户自行验收)；`tools/check-main-tree-policy.py` 固定该例外及反例，检查器只在适用的验证任务中运行 |
| 统一回归只清理本轮通过专项的指定匿名目录，保留报告、失败和跳过现场 | Windows CI 运行 `tools/test-run-regressions.ps1`，残留或误删时检查 `Clear-PassedFixtures`，清理受阻时查看 `summary.json` 的 `cleanup` 阶段 |
| 探针自测通过后只保留本批 `results.json`，失败时保留现场 | Windows CI 运行 `tools/probe-gate.ps1 -Mode selftest`，发现多余文件或报告缺失时检查 `Remove-RegressionFixture` 的目标和调用时机 |
| 用户点名某页面家族沿用详情「更多」菜单表面时，同族菜单与入口一起改，不得漏掉订阅列表等相邻入口 | `Momoka.Tests` 的 `AcrylicControlsTests`：订阅 `*Subscription*.cs` 直接 `new MenuFlyout` 即失败并提示改用 `MoviePilotMenuBrand.CreateDetailMenu()`；订阅 XAML 的 `MenuFlyout` 必须设 `EgDetailMenuPresenterStyle`；主页三处菜单接线有计数断言 |
| C# 测试临时目录交给 `FixtureDirectory` 按作用域清理，禁止在原地递归删除 | `tools/check-main-tree-policy.py --self-test` 指出文件、行号和替代类型。`TestHarnessTests` 验证整目录移出、身份核对、失败恢复与重试 |
| 用例中断时由外层调度器收回本轮图片和下载目录，独立运行也要清理 | Windows CI 的页面、音乐与条目状态专项覆盖 `CardImageContext` 和 `ItemUserStateContext`。详情与继续观看分别运行 `detail-action-readiness-fixture` 和 `library-resume-paging-fixture`，目录残留时检查 `FixtureDirectory` 的持有者和释放顺序 |
| 清理工作树只走 `tools/remove-worktree.ps1`，未合入、未提交、被占用或检查失败即停。禁止强删、原地递归删除或用空目录镜像清空 | `tools/check-main-tree-policy.py --self-test` 拦截文档和脚本中的危险命令，`tools/test-remove-worktree.ps1` 验证拒绝、恢复与回收站条目数 |
| 已合并临时树的分支、关联桌面快捷方式由同一次清理负责，不能因为当前聊天目录或验收入口继续保留 | `tools/remove-worktree.ps1` 自动推断分支并核对快捷方式目标，`tools/test-remove-worktree.ps1` 在质量入口和 Windows CI 验证三者一起清理及无关入口保留 |
| 发布目录、打包暂存和切换后的旧目录先校验路径，再用 `Move-WorktreeToDeleteHolding` 整目录移出 | `tools/check-main-tree-policy.py --self-test` 指出违规脚本和行号。`tools/test-maintenance.ps1` 与 `tools/test-release-maintenance.ps1` 验证占用、保留和切换 |

## 按改动内容查阅规则

改动具体内容前，先读对应的专题规则文档（多类改动取要求并集）：

| 改动内容 / 任务场景 | 必读专题规则 |
| --- | --- |
| 改 C#、XAML、构建配置、并发/异步、设置迁移、参考外部源码、界面材质/主题、功能显隐或弹窗 | [架构与代码规范](docs/rules/架构与代码规范.md)（含[项目配置](docs/rules/架构与代码规范.md#动手前核对项目配置)、[分层与代码风格](docs/rules/架构与代码规范.md#分层与代码风格)、[异常与并发](docs/rules/架构与代码规范.md#异常并发与数据兼容)、[参考先读源码](docs/rules/架构与代码规范.md#参考与复刻先读源码)、[界面材质与冲突确认](docs/rules/架构与代码规范.md#界面材质与平台冲突确认)、[功能显隐](docs/rules/架构与代码规范.md#功能可用性与显隐)、[弹窗](docs/rules/架构与代码规范.md#弹窗)） |
| 改登录、账号、令牌、代理、导入导出、隐私说明、弹幕/WebView2 会话或诊断日志 | [安全与凭据](docs/rules/安全与凭据.md#凭据) |
| 做播放验证、提交/批次/统一交付/四闸全验、本地体验、处理进程/锁占用或并行冲突 | [验证与交付](docs/rules/验证与交付.md)（含[播放验证三档](docs/rules/验证与交付.md#播放相关改动的验证三档)、[四道闸门与日常交付](docs/rules/验证与交付.md#四道闸门与日常交付)、[资源占用与等待](docs/rules/验证与交付.md#资源占用与等待)、[工程韧性](docs/rules/验证与交付.md#工程韧性与并发冲突防御)） |
| 升版、打包、GitHub/微软商店发布、日志复查、台账销账、升级依赖/分析器/原生库或第三方许可 | [发布与依赖](docs/rules/发布与依赖.md)（含[发布状态与销账](docs/rules/发布与依赖.md#发布状态与销账)、[依赖与分析器升级](docs/rules/发布与依赖.md#依赖与分析器升级)） |
| 管理 Git 分支/工作树、提交/推送/清理，或维护文档、规则与技能 | [协作与文档](docs/rules/协作与文档.md)（含[Git 与协作](docs/rules/协作与文档.md#git-与协作)、[文档查阅与维护](docs/rules/协作与文档.md#文档查阅与维护)） |

## 按任务选用技能

通用技能与本项目规则冲突时，遵循本项目规则。

- 明确要求「跑日常维护」或同义操作时，直接按[日常维护流程](.claude/skills/momoka-release/SKILL.md#日常维护)执行。该运行指令授权将本轮维护范围内通过适用提交检查的变更推送到 GitHub。
- 待交付批次销账、版本打包和 GitHub／微软商店交付读 [Momoka 打包与发布](.claude/skills/momoka-release/SKILL.md)；全项目代码审查、分区续审与集中修复读 [全项目代码审查](.claude/skills/momoka-project-code-review/SKILL.md)。
- C# / XAML 修改、审查或规划先读 [WinUI Shell](.claude/skills/momoka-winui-shell/SKILL.md)。
- WinUI 3 / Windows App SDK 的开发环境、应用结构、界面实现与审查、窗口、无障碍、性能和部署问题，查阅当前工具已安装的通用技能 `winui-app`（在各客户端的用户级技能目录定位其 `SKILL.md` 并按参考索引选读，不绑定特定切换器路径）。Momoka 的构建、运行验收和发布按本项目规则执行。
- 服务协议按来源读 [Emby](.claude/skills/momoka-emby-api/SKILL.md)、[Jellyfin](.claude/skills/momoka-jellyfin-api/SKILL.md)、[飞牛影视](.claude/skills/momoka-fnnas-media-api/SKILL.md)、[Plex](.claude/skills/momoka-plex-api/SKILL.md)。
- 播放按路径读[播放](.claude/skills/momoka-playback/SKILL.md)、[字幕](.claude/skills/momoka-subtitles/SKILL.md)、[弹幕](.claude/skills/momoka-danmaku/SKILL.md)、[视频输出](.claude/skills/momoka-video-output/SKILL.md)、[音频输出](.claude/skills/momoka-audio-output/SKILL.md)、[着色器](.claude/skills/mpv-shader-quality/SKILL.md)。
- 集成及取证读 [MoviePilot](.claude/skills/momoka-moviepilot/SKILL.md) 和[验证技能](.claude/skills/momoka-verification/SKILL.md)。
- 查询 MoviePilot、Emby、Jellyfin、飞牛影视、飞牛音乐与 Plex 最新版本、输出筛选清单并适配新版本时，读 [上游版本同步](.claude/skills/momoka-upstream-sync/SKILL.md)。
- 用匿名数据实跑合集移除、详情预告或音乐分页，读 [Momoka 离线操作验证](.claude/skills/verify-momoka/SKILL.md)。
- 由 AI 承担验收且改完 bug、销账或统一交付要交本轮实证时，用 [实跑取证](.claude/skills/momoka-runtime-proof/SKILL.md) 把本树程序跑起来取截图与启动数字；量什么、算什么通过仍读[验证技能](.claude/skills/momoka-verification/SKILL.md)。用户自行验收时不触发该流程。

**交付回复用简体中文。** 写清改了什么、哪项检查实际通过、失败或待验，必要时附提交、报告、产物位置及代价。用普通用户能理解的说法，不贴代码。
