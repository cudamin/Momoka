# Momoka 用户流程验证地图

本目录维护可重复执行的用户流程。启动、Doctor、Computer Use 初始化与清理使用[主技能](../SKILL.md)，项目授权和验收边界以 [CLAUDE.md](../../../../CLAUDE.md) 为准。先读本索引，再按待验功能打开对应文件。

## 基线与驱动约定

- 从当前工作树构建的程序启动 `--probe-shell inspect --screen=-2`。它创建匿名设置、内存服务和本次独立目录；不要复制真实设置，不要把普通 `--show-*` 或自检当成离线入口。
- Doctor 核对本次进程和程序路径后，检查台必须显示功能按钮与正文，且本次日志目录的 `shell-probe-ready.txt` 内容是本次 PID。窗口存在只证明进程开窗。
- 使用官方 Computer Use 的 `sky` API。每次观察调用 `sky.get_window_state({window: targetWindow, include_screenshot: false, include_text: true})`，先读取返回树，再在下一次调用中对当轮索引执行一次 `sky.click` 或键盘动作并立即重新观察。索引不能跨动作复用。
- 下文的 AutomationId 和 AccessibleName 是选取目标的稳定线索；输入 `sky.click` 的 `element_index` 必须来自刚返回的树。若工具不显示 ID，结合唯一名称、控件角色和所属窗口判定，不猜索引、不用坐标导航。
- 输入文本前再次确认焦点位于目标输入框。文本用 `sky.type_text`，功能键用 `sky.press_key`；禁止把密码、真实地址或令牌放进证据。
- 先记录入口、动作前状态和输入，再保存动作后 UI 树、截图和结果。检查台选择按钮只准备匿名页面；选择按钮本身不证明页面内的用户操作已经完成。
- 每个子功能单独记录通过、失败、未执行及原因。夹具没有所需数据时写入该功能的 Gotchas；不得删掉该步骤或改成较弱的断言。

## 功能索引与证据状态

| 功能 | 本地图种子入口 | 应观察的结果 | 运行状态 |
| --- | --- | --- | --- |
| [设置下拉选择实屏](settings-search.md#设置下拉选择实屏) | `InspectSelectionSurfaces` | 媒体单选可取消、可恢复，版式保持不变 | 按本轮五组六态主屏与 UIA 记录判定，键鼠另验 |
| [设置双宿主实屏](settings-search.md#设置双宿主实屏) | `InspectSelectionHosts` | 页内回退和独立设置窗各自核对下拉及数字框 | 每个宿主五组，含展开中换色共 44 张实屏，材质状态和像素分开 |
| [设置下拉键鼠选择](settings-search.md#设置下拉键鼠选择) | `InspectSelectionInput` | 单击、悬停、取消、焦点往返并用键盘提交 | 八个操作逐步取证，UIA 另验 |
| [设置下拉纯键盘](settings-search.md#设置下拉纯键盘) | `InspectSelectionKeyboard` | Tab 进入、取消、返回、重开与提交 | 八个按键分步取证，鼠标悬停另验 |
| [通用弹窗](dialogs.md) | `InspectOutsideDismiss` | 内部操作保留弹窗；关闭或点外后回原页 | 2026-12-12 首次证明通过打开、内部按钮、关闭与重开；点外、下拉和菜单待验，历史证据见 PROGRESS |
| [更多表单与设置实屏](dialogs.md#更多表单与设置实屏) | `InspectMoreFormsReference` | 同一控件切换主题并恢复，取消后无写入 | 仅按本轮主屏和 UIA 回执判定，实际键鼠另验 |
| [更多表单键鼠取消](dialogs.md#更多表单键鼠取消) | `InspectMoreFormsInput` | 标题与锁定间往返，撤销后再清空，点外取消不穿透 | 须有同轮九步输入和取消回执，读屏另验 |
| [标题栏最近搜索](library-search.md#标题栏最近搜索) | `search` 分区的匿名主窗口 | 展开、筛选、切换来源和删除单条时留在当前页，选词或提交后进入搜索页 | 核对分区回执和主屏截图，实际点击与 Tab 另验 |
| [媒体库搜索](library-search.md) | `InspectLibrary` | 用户输入提交后查询词与结果同屏，能再次搜索 | 待验 |
| [海报预览首键](library-search.md#海报预览首键) | `InspectPreviewKeyboard` | 分两次打开预览，分别按 Tab 与 Shift+Tab，核对焦点归还和零播放 | 待验，直接聚焦不能代替真实按键 |
| [键盘登录到设置](library-search.md#键盘登录到设置) | `InspectKeyboardJourneyManual` | 从匿名登录切换来源，按 Enter 从窄窗搜索到详情，再经侧栏打开独立设置窗并返回原结果 | 待验，续跑只记实际输入的步骤 |
| [片库详情首键](library-search.md#片库详情首键) | `InspectLibraryDetailKeyboard` | 宽窄与切视图后分别验证详情首键和返回原卡 | 待验，程序移焦单列 |
| [筛选键鼠往返](library-search.md#筛选键鼠往返) | `InspectFilterInput` | 鼠标和键盘交替打开、关闭筛选，核对退场反向、遮罩命中、焦点和离页返回 | 按本次实际输入回执与主屏实拍判定 |
| [音乐列表与随机播放](music-library.md) | `page-tabs` 匿名侧栏与 `music-controls` 播放控件 | 重进歌曲顺序不变，读取失败可重试，随机播放开关在本机保存 | 自动化范围见本次分区报告，实服待验 |
| [播放页文件信息与实时网速](players.md) | `playback` 分区「播放辅助信息开关与实时网速」的匿名播放句柄与真实右键菜单控件 | 两个显示开关独立生效，片名保留，关闭与重开后的勾选和显示一致 | 按本轮 `player-display.txt` 和实屏判定；真实网络、独占与外部 mpv 另验 |
| [播放辅助信息快捷键](players.md) | `InspectPlayerDisplayShortcuts`「播放信息快捷键」 | Ctrl+N 与 Ctrl+F 各自切换一项，菜单勾选、当前快捷键提示和持久偏好同步，四步通过后可返回检查台 | 按本轮四次真实按键、`player-display-keyboard-*-screen.png` 和 `player-display.txt` 判定；自动派发、改绑、解绑与真实独占窗口分别记录 |
| [浏览导航与菜单快捷键](settings-search.md#浏览导航快捷键) | `InspectBrowseShortcuts` 与 `shortcuts` 分区的播放选择菜单流程 | Ctrl+K 聚焦搜索、Ctrl+, 打开设置；Ctrl+Enter 播放，Alt+Home 回主页，Ctrl+Shift+F 筛选，F5 刷新，Ctrl+Shift+M 展开音乐。Ctrl+J/Ctrl+P 和其他播放菜单键打开对应列表，F1 在两处可搜索，改绑解绑生效且输入层优先 | 以本轮按键与控件回执判定；[播放菜单步骤](players.md#字幕与选集菜单快捷键)中的宿主命令不证明真实独占窗口 |
| [剧集与单集详情](detail-view.md) | `InspectDetail`、`InspectFile`、`InspectMoviePilotDetail` | 详情标题与季集正确，连播收进更多菜单且开关写回共享设置，电影隐藏，MoviePilot 选季取消后操作可用，核对搜索菜单、文件统计与拖窗帧 | 按本轮详情控件探针及截图判定；实际键鼠另验 |
| [MoviePilot 热门筛选折叠](detail-view.md#moviepilot-热门筛选折叠) | `moviepilot-popular` 分区，从订阅库进入热门 | 排序和风格独立折叠，评分滑块实时显示下限，历史往返保留条件 | 核对分区报告与 `mp-popular-*-screen.png`，物理键鼠和读屏另验 |
| [MoviePilot 热门加载与订阅海报进详情](detail-view.md#moviepilot-热门加载与订阅海报进详情) | `moviepilot` 分区的 `MoviePilotPopularPosterAsync` | 真实 UIA 检查热门加载流光及普通导航；订阅库「详情」海报墙进入详情连续接图并完成原生关联动画 | 2026-12-30 产品提交 `d414b63a` 主屏分区 43/43；`mp-popular-loading-shimmer.json`、`mp-popular-navigation.json`、`mp-subscription-connected.json` 已验，JSON 见 `artifacts/popular-shimmer/scope-correction/native-evidence/`、报告与主屏图见 `artifacts/probes/20261230-111919-moviepilot-e77adc21/`；物理键鼠、读屏及返回动画另验 |
| [设置、外观与快捷键](settings-search.md) | `InspectSettingsOpening` | 搜索定位高级项并接收焦点，颜色与字体可恢复，快捷键分类和搜索联动，改绑后刷新，设置窗口可关闭再重开 | 待验 |
| [主题预设](settings-search.md#主题预设) | `InspectSettingsOpening`；自动流程用 `settings` 分区 | 28 套中文预设按目录顺序展示并按当前模式应用深浅配色，微调显示自定义，字体和透明效果保留，独立档互不覆盖 | 按本轮 `settings-appearance-evidence.txt`、预设主屏图和匿名保存重读判定，实际键鼠与高对比度另验 |
| [版本更新横幅](settings-search.md) | `shell` 分区的匿名更新源和模拟浏览器 | 启动时只提示正式版更新。手动检查可查看预发布版，点击「打开下载页」直达对应版本的发布页 | 自动化结果见本次分区报告，外部浏览器另验 |
| [主窗内设置](settings-search.md#主窗内设置) | `InspectSettingsInlineHost` | 从 `ShellPage.Open` 进入页内设置，核对两档布局和返回主页 | 待验，建窗失败触发另验 |
| [界面动画与旧偏好](settings-search.md) | `InspectSettingsOpening` | 动画三档均可搜索定位，Tab 直接移到封面文字对齐。另用 `motion-preferences` 将两组匿名 GPU 旧值与三档交叉验证六种组合 | 窗口重开、匿名跨进程恢复、系统禁用与实际执行路径分别取证，按本轮回执判定 |

地图不是已通过报告。局部页面种子不能覆盖普通首页、侧栏、全局搜索、返回历史等其他用户入口；功能文件列出的其他入口必须分别取证。主技能要求的首次端到端证明可以只选择一个映射功能，剩余项目保持待验。

## 证据与维护

证据保存在本次 `artifacts/verification` 子目录；每份记录写明功能 ID、入口、输入、步骤、预期结果、实际结果和未覆盖路径。按主技能清理进程和临时设置后，复查证据仍可读取。截图核对确实展示目标页和状态；匿名探针的内部 Passed 不替代外部真实操作证据。

修改用户入口、控件名称或流程时，同时维护对应文件。运行 `py tools/test_verification_skill.py` 可检查地图结构、链接、主技能必要章节和当前源码中存在的控件线索；它不能证明 UI 操作、自动技能发现或真实服务已通过。
