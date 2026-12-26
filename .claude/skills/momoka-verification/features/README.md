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
| [通用弹窗](dialogs.md) | `InspectOutsideDismiss` | 内部操作保留弹窗；关闭或点外后回原页 | 2026-12-12 首次证明通过打开、内部按钮、关闭与重开；点外、下拉和菜单待验，历史证据见 PROGRESS |
| [媒体库搜索](library-search.md) | `InspectLibrary` | 用户输入提交后查询词与结果同屏，能再次搜索 | 待验 |
| [音乐列表与随机播放](music-library.md) | `page-tabs` 匿名侧栏与 `music-controls` 播放控件 | 重进歌曲顺序不变，读取失败可重试，随机播放开关在本机保存 | 自动化范围见本次分区报告，实服待验 |
| [剧集与单集详情](detail-view.md) | `InspectDetail`、`InspectFile`、`InspectMoviePilotDetail` | 详情标题与季集正确，MoviePilot 选季取消后操作可用，核对搜索菜单、文件统计与拖窗帧 | 待验 |
| [设置、外观与快捷键](settings-search.md) | `InspectSettingsOpening` | 搜索定位高级项并接收焦点，颜色与字体可恢复，快捷键分类和搜索联动，改绑后刷新，设置窗口可关闭再重开 | 待验 |

地图不是已通过报告。局部页面种子不能覆盖普通首页、侧栏、全局搜索、返回历史等其他用户入口；功能文件列出的其他入口必须分别取证。主技能要求的首次端到端证明可以只选择一个映射功能，剩余项目保持待验。

## 证据与维护

证据保存在本次 `artifacts/verification` 子目录；每份记录写明功能 ID、入口、输入、步骤、预期结果、实际结果和未覆盖路径。按主技能清理进程和临时设置后，复查证据仍可读取。截图核对确实展示目标页和状态；匿名探针的内部 Passed 不替代外部真实操作证据。

修改用户入口、控件名称或流程时，同时维护对应文件。运行 `py tools/test_verification_skill.py` 可检查地图结构、链接、主技能必要章节和当前源码中存在的控件线索；它不能证明 UI 操作、自动技能发现或真实服务已通过。
