---
name: "momoka-runtime-proof"
description: "Prove a Momoka change by running the real published program and capturing a real-screen screenshot plus startup/memory numbers. Use after a bug fix or before closing a delivery, when asked to 讲实证 / 跑起来看 / 给截图 / 性能对比, and when a claim must be backed by this run's artifact instead of tests alone."
---

# Momoka — 实跑取证

先适用 [用户自行验收](../../../CLAUDE.md#用户自行验收)。用户明确自行验收时不启动本技能的程序、探针、截图或测量流程，改好直接提供用户所需结果。

按[交付规则](../../../CLAUDE.md#每次修改的测试与交付)和[验证技能](../momoka-verification/SKILL.md)选择证据。测试报告只证明用例覆盖的行为。需要实屏或性能证据时，用 `tools/prove.ps1` 运行本树程序。缺证据的项目标为「未验证」，写明阻碍。

## 选场景并预检

1. 从[功能地图](features/README.md)选择入口和目标窗口。新增功能时补上对应场景。命令和产物见[开发与验证](../../../docs/开发与验证.md#实跑取证截图与启动数字)。`home` 场景默认运行本树上架发布件 `artifacts/publish/win-x64/Momoka.exe`；带 `--show-*` / `--play` 的其他场景默认运行同提交的带探针验证件 `artifacts/probe-publish/win-x64/Momoka.exe`（`tools/publish.ps1 -WithProbes` 生成），候选件或体验件用 `-Exe` 指定。
2. 先跑 `-Doctor`，任一项失败就停。遇到单实例或桌面锁占用，等持有者退出，不结束别人的进程。程序过旧时先发布本树。仅在核对旧版时用 `-AllowStale`，并说明版本差异。
3. 需要预览参数、等待时间和目标窗口时用 `-Plan`。两种预检都写 `plan.json`，都不启动程序。

## 按问题核对证据

- **页面**　`--show-*` 只导航。回看主屏截图，确认目标页面和状态。截图只证明所见内容，数据和布局须对照独立预期。跨 DPI、读屏和独占播放另验。
- **交互**　按本轮可用的[输入方式](../momoka-verification/SKILL.md#dialog-dismissal-needs-a-real-press)操作只读控件，确认目标窗口收到输入，再核对结果。权限被拒时不得绕过。写设置、起播或修改服务器数据前，按[授权规则](../../../docs/rules/验证与交付.md#播放相关改动的验证三档)确认范围。
- **性能**　在同机、同场景、同输入下重复测量。用 `-Compare` 指向基准版清单或目录，保留两版报告和 `compare.md`。单次差值无法确定波动范围。差异未超出波动时不宣称优化。

## 收尾与报告

脚本只关闭自己启动的进程。用 `-KeepOpen` 留窗时由调用者关闭，退出检查会失败。清理后的文件数量检查无法确认每个文件都在。逐项核对 `manifest.json` 中的程序 SHA-256、窗口、主屏和检查结果，以及本轮日志和 `screen.png`。保留原始证据，禁止改清单或用 `window-*.png` 替代目标截图。

报告场景、窗口出现耗时（毫秒）和截图时的工作集（MB），附截图和路径。窗口出现时间不能当作页面加载耗时。

## 常见失败

| 现象 | 原因与处理 |
| --- | --- |
| 立即退出或主窗超时 | 核对单实例、程序依赖和启动日志，排查初始化失败或首次迁移耗时 |
| 设置场景仅见主窗 | 查 `plan.json` 的 `arguments` 是否包含 `--show-settings`，核对第二个窗口的内容 |
| 画面空白、被遮挡或落在副屏 | 检查遮挡和显示器布局后重跑。`--screen=-2` 只指定启动屏幕，仍需核实截图所在屏 |
| 本轮日志检查失败 | 核对日志目录和 `app-log-tail.txt`，报告缺失项 |
