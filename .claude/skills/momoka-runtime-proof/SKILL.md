---
name: "momoka-runtime-proof"
description: "Prove a Momoka change by running the real published program and capturing a real-screen screenshot plus startup/memory numbers. Use after a bug fix or before closing a delivery, when asked to 讲实证 / 跑起来看 / 给截图 / 性能对比, and when a claim must be backed by this run's artifact instead of tests alone."
---

# Momoka — 实跑取证

**规则在 [CLAUDE.md](../../../CLAUDE.md)（[每次修改的测试与交付](../../../CLAUDE.md#每次修改的测试与交付)）；量什么、算什么通过看 [momoka-verification](../momoka-verification/SKILL.md)；命令索引在 [开发与验证](../../../docs/开发与验证.md#现行规范先读这里)。** 本技能只讲一件事：怎么用 `tools/prove.ps1` 把本树的程序真跑起来，拿到这一轮自己的截图与数字。

## 口径

改完 bug、批次销账或统一交付时，按 [CLAUDE.md](../../../CLAUDE.md#每次修改的测试与交付) 和适用闸门选择本轮证据。**测试只能证明其覆盖的行为；测试或代码审查不能单独证明实际界面像素、实屏启动或性能指标。** 缺少某项必需证据时写「未验证」并说明阻碍，不写「应该没问题」。

一次取证证明的是：**这份 exe（按 SHA-256）在这台机器上启动成功，在它自己那扇窗里，把某个页面的真实数据画了出来，并且留下了启动耗时与占用数字**。它不证明：某个控件按下去的后果、真实服务器写入、独占播放、跨 DPI 与读屏。

## 一、取证

命令、场景参数与产物字段由[开发与验证的实跑取证](../../../docs/开发与验证.md#实跑取证截图与启动数字)维护；本技能只讲口径与坑。场景怎么选看[功能地图](features/README.md)；默认程序是本树 `artifacts/publish/win-x64/Momoka.exe`，`-Exe` 换成候选件或体验件。

交付回复里写：**场景、截图路径、窗口出现多少毫秒、工作集多少 MB**，并把截图给用户看。数字是这一轮的，不要从旧报告里抄。

## 二、先核对，不核对不跑

启动前先跑 `-Doctor`，入口见[实跑取证](../../../docs/开发与验证.md#实跑取证截图与启动数字)。它只读四项：程序存在且叫 `Momoka.exe`、程序不比最新源码旧、没有别的 `Momoka` 占着单实例、桌面锁（`Local\Momoka.SelfCheck.v1.*`）空闲，外加主屏工作区放得下整窗。**任何一项红，就不启动**：

- **有 Momoka 在跑**：单实例会让这次启动去激活别人那扇窗然后自己退出，拍到的会是另一份程序。请用户正常关闭，不要结束进程。
- **程序比源码旧**：先发布本树。真要拿旧产物取证，加 `-AllowStale`，清单里会写明。
- **桌面锁被占**：另一个会话的自检或探针正在用这张桌面，等它退出。`tools/probe-gate.ps1` 的日志目录名带宿主 PID，可核。

`-Plan` 只解析与核对并写 `plan.json`，不启动；用来确认这次会带什么参数、等多久、证据窗是哪一扇。

## 三、驱动到哪一步算数

`--show-*` 是程序自己的展示开关（见 `src/Momoka.Shell/Program.cs`）：它打开页面并显示当前可见内容，不模拟用户点击，也不代表输入设备在本轮环境中的可用性。所以：

- 确认页面已显示：`--show-*` 只证明所见页面和内容；业务数据和布局正确性须对照独立预期核验。
- 确认控件交互：按 [momoka-verification](../momoka-verification/SKILL.md#dialog-dismissal-needs-a-real-press) 和项目规则，按本轮环境和规则确认可用的输入方式，并核实目标窗口实际收到输入。只操作只读入口；写设置、起播、改服务器数据仍按[播放验证三档](../../../docs/rules/验证与交付.md#播放相关改动的验证三档)取授权。权限或工具拒绝时不得换另一种注入方式绕过。
- 证明「改前改后差多少」：两次都用同一场景、同一台机器，第二次加 `-Compare <上一份 manifest.json 或其目录>`，生成 `compare.md`。同一场景连跑两次的差值就是噪声下限，没超过它就别喊优化。

## 四、收尾

脚本只关自己启动的那个 PID（`CloseMainWindow`，8 秒不走才 `Kill`），并在关窗**之后**重新数一遍证据文件，少一个就算这条取证失败。`-KeepOpen` 留给人工看，进程归调用者关，清单里「退出后进程结束」会是失败项。

不要为了让取证通过去删旧证据、改 `manifest.json`、或拿 `window-*.png` 冒充 `screen.png`。

## 五、常见失败

| 现象 | 原因与处理 |
| --- | --- |
| `程序启动后立刻退出` | 单实例被占（看 `-Doctor`），或 exe 缺依赖。先关旧实例，再重新发布 |
| `三十秒内没有出现主窗口` | 首次启动在解压/迁移数据；或 exe 与目录不配套（只拷了 exe）。看 `app-log-tail.txt` |
| `场景要第二个窗口，但十五秒内只有主窗` | `--show-settings` 没生效：参数被吞、或这版程序不认。核对 `plan.json` 里的 `arguments` |
| `画面不像真窗口` | 抓到了空窗或桌面底色：被别的窗口盖住、或读到的是隐藏窗。确认没有全屏应用压在上面，重跑 |
| `证据窗开在主屏` 失败 | 窗口落在了副屏。检查显示器布局，别用坐标挪窗口；`--screen=-2` 只决定程序开在哪 |
| `运行期写了本轮日志` 失败 | 日志目录被清或程序没写日志；这一次只剩截图，交付时如实写明 |

## 六、功能地图

[features/README.md](features/README.md) 是这张表：每个用户能碰到的面，怎么走到、怎么驱动、什么状态算证明、有什么坑。新功能上线时补一条；一条证明只覆盖一个入口时，别把整张表当成已覆盖。
