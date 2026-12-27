# 弹幕验证配方

返回 [主技能](../SKILL.md)。本页只回答一件事：**怎么把弹幕功能真的跑起来、怎么知道它已经可以驱动、证据留在哪**。证据判据归 [验证技能](../../momoka-verification/SKILL.md)，命令总表归 [开发与验证](../../../../docs/开发与验证.md#现行规范先读这里)，踩过的坑归 [踩坑记录](pitfalls.md)。

所有命令以当前工作树根为工作目录。滚动的数字与用例名会变，读源码和本轮报告核对，不要凭本页的旧计数下结论。

## Launch

弹幕有两条验证通道，先选通道再动手：

| 通道 | 用什么 | 占桌面 | 能证明什么 |
| --- | --- | --- | --- |
| 离线 | 主测试 `danmaku-fixture`、三个弹幕专项、Lua 工具 | 否 | 规则、匹配、加载归属、面板宿主契约、Lua 绘制 |
| 实窗 | `tools/probe-gate.ps1` 的 `settings` / `playback` 分区 | 是（独占主屏） | 真实 WinUI 控件、面板、热力实屏、显隐恢复 |

离线通道先构建当前树，构建成功是后续一切的前提：

```powershell
& "$HOME/.dotnet/dotnet.exe" restore ./tests/Momoka.Tests/Momoka.Tests.csproj --configfile nuget.config -p:Configuration=Release
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-build --no-restore -- danmaku-fixture
```

实窗通道要先有同提交的带探针验证件，`probe-gate` 默认指向 `artifacts/probe-publish/win-x64/Momoka.exe`（由 `tools/publish.ps1 -WithProbes` 生成）：

```powershell
& ./tools/probe-gate.ps1 -Section settings,playback -CopyScreenshots
```

**就绪判据不是等时间。** 离线看末行通过数与退出码；实窗由工具自己等 `shell-probe-ready.txt` 和宿主 PID，并按本轮日志认屏幕，不要用 `Start-Sleep` 硬等，也不要把「进程起来了」当成「界面可用了」。

## Doctor

每次觉得不对，先做这几项只读核对，再决定要不要重跑：

```powershell
& ./tools/probe-gate.ps1 -Mode selftest
# 路径换成手上真有的归档；还没有归档就先跑一次 -Section playback，再拿它来判
& ./tools/probe-gate.ps1 -Mode analyze -ReportDirectory artifacts/probes/probe-playback -Section playback
```

1. **分区契约**：`-Mode selftest` 解析 `ShellProbeSections` 与脚本内的分区表。分区改名或新增后这里先红，说明是工具契约问题，不是产品问题。
2. **独占前提**：`probe-gate` 运行前会核对没有活着的 `Momoka.exe` 和当前用户的自检锁，有就拒绝。它拒绝时去关掉你自己的实例，**不要按进程名杀**，也不要绕过检查。
3. **产物归属**：`--no-build` 只对同一次构建有效；候选件的路径、时间和本轮源码对不上，结果就作废。预览件带 `desktop-preview.json`，只算本地界面体验。
4. **弹幕侧可用性**：danmu_api 要求地址合法且无旧令牌；弹弹play 依赖内置凭据端点，端点不可用时整条通道失效（2026-12-12 实测过一次 25 秒零响应，而根路径正常）。这类失败要在报告里写成来源不可用，不是「没有弹幕」。
5. **桌面可用性**：实窗像素检查会被前台窗口挡住，主屏被遮挡时先清场再重跑，别把遮挡记成红项。

## Drive

分区与真实用例名（改名前以 `src/Momoka.Shell/ShellNavigationProbe.cs` 为准）：

| 要看什么 | 分区 | 用例 |
| --- | --- | --- |
| 四张设置卡、来源切换、显隐与恢复、快捷键、关于 | `settings` | 「弹弹play 设置、凭据、显隐、快捷键与关于（宽窗）」「…（窄窗）」 |
| 播放页弹幕面板、过期交互、窄窗 | `playback` | 「播放弹幕面板与过期交互（宽窗）」「…（窄窗）」 |
| 输入栏、发送回执、截断搜索 | `playback` | 「弹幕输入栏、发送回执与截断搜索」 |
| 进度条热力、实屏、悬停读数 | `playback` | 「弹幕热力正式加载、宽窄实屏与悬停读数」 |

检查台里可以单独跑其中一项（例如只查热力）：

```powershell
& ./artifacts/probe-publish/win-x64/Momoka.exe --probe-shell inspect
```

定向排查也可以直接跑候选件，但取证与交付走门禁：

```powershell
& ./artifacts/probe-publish/win-x64/Momoka.exe --probe-shell --probe-section settings,playback --screen=-2
```

`--screen=-2` 是按 Windows 的 `IsPrimary` 点名主屏；`probe-gate` 的 `-Screen` 默认 0 是同一件事。副屏放不下 1240 DIP 宽窗，落在副屏或没有主屏记录的轮次不算取证。

`settings` 与 `playback` 分区通过实际开关和匿名 HTTP 应答验证「弹幕匹配失败提示」默认开启、关闭后仍自动匹配并保留原因。匹配分支、零条兜底、独占就绪前的提示以及重新开启不补发旧提示由离线夹具覆盖。按改动面选对应专项，运行方式以各自 README 为准：

```powershell
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.DanmakuPanelTests/Momoka.DanmakuPanelTests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.DanmakuPanelTests/Momoka.DanmakuPanelTests.csproj -c Release --no-build --no-restore
```

`Momoka.DanmakuPerformanceTests` 的 restore 必须用它自己的 `NuGet.Config` 与本地包源、按它的 README 先 restore 再 build，不要套用主测试的命令；`--output` 每次都要全新目录：

```powershell
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.DanmakuPerformanceTests/Momoka.DanmakuPerformanceTests.csproj -c Release --no-build --no-restore -- --output ./work/perf-danmaku/cache-final-new
```

`Momoka.DanmakuSourceBoundaryTests` 覆盖来源边界与发送授权，同样按 README。

Lua 渲染与独占面板控件用两个脚本，输出目录必须尚不存在：

```powershell
py tools/test-danmaku.py --output work/danmaku-lua-new
py tools/test-uosc.py --output work/uosc-new
```

真实服务器读取弹幕、真实发送、真实播放走 [播放验证三档](../../../../docs/rules/验证与交付.md#播放相关改动的验证三档)，需要当轮明确授权；发送会写真实弹幕并消耗共享额度，不能用它做「只是看看」的探测。

## Evidence

- 实窗：报告、分区清单、`screen.txt`、截图清单与 `summary.json` 在 `artifacts/probes/`，`-CopyScreenshots` 另复制 PNG。缺主屏记录、实际落在非主屏、宿主没完整退出，这一轮都算失败。
- 离线：终端里的通过／失败／跳过计数，加 `--output` 目录。只报「跑完了」不算证据。
- 日志：`%LOCALAPPDATA%\Momoka\logs\app-*.log` 里的 `danmaku` 行，成功匹配、各通道候选明细、零条兜底、提示都要能对上。
- 证明标准和别处一致：走真实用户入口而不是内部 setter；同时看动作与结果状态；有副作用就另验副作用；替身只放在服务与系统边界。

## Cleanup

- 实窗跑完由工具收尾并要求宿主完整退出；宿主留在桌面上，这一轮不算过。不要按进程名清理，只关掉本轮自己起的实例。
- 证据不进垃圾桶：`artifacts/probes/` 与本轮 `--output` 目录在清理后必须还在，清理只删临时目录。
- 离线夹具的输出目录要全新，旧结果留着不动，便于对照。

## 功能清单

| 功能 | 用户怎么看到 | 驱动方式 | 什么算通过 |
| --- | --- | --- | --- |
| 自动匹配与零条兜底 | 播放后弹幕自动出现，或面板给出原因 | 离线 `danmaku-fixture` + `Momoka.DanmakuPerformanceTests` 的匹配工作流用例 | 选行正确、换片/失败/空结果分支有对应断言，日志四项一致 |
| 手动搜索与选行 | 播放页弹幕面板两栏搜索 | `playback` 分区面板用例 + `Momoka.DanmakuPanelTests` | 草稿、搜索代次、失败恢复、身份失效都按当前来源生效 |
| 来源与聚合 | 设置「来源与聚合」卡 | `settings` 分区 | 单源/合并切换后行显隐、关联弹幕开关、发送入口都跟着变 |
| 外观与类型屏蔽 | 弹幕实际观感 | `settings` 分区 + Lua 脚本 | 外观字段真实下发、渲染选项与设置一致 |
| 进度条热力 | 滑杆上的热度条 | `playback` 分区热力用例 | 宽窄两档实屏与读数，关闭与恢复清层 |
| 发送 | 输入栏发出自己的弹幕 | `playback` 发送用例 + 授权后的真实验证 | 回执三条件成立、失败不重发、只写本应用私有库 |

功能清单是索引，不是覆盖表：某条没有实窗用例时，如实写「仅离线」或「未验证」，不要用相邻功能的通过顶替。
