---
name: verify-momoka
description: "在当前工作树离线验证 Momoka 的 WinUI 3 桌面交互。用户要求实跑合集移除、详情花絮选择或音乐分页重试，或需要匿名 UIA 操作、主屏截图与副作用回执时使用。"
---

# Momoka 匿名桌面操作验证

先读[功能地图](features/README.md)，逐个确认要验的用户入口。按[项目规则](../../../CLAUDE.md)和[验证口径](../momoka-verification/SKILL.md)判定结果。若要量发布件启动或查看已配置的真实库，另读[实跑取证](../momoka-runtime-proof/SKILL.md)并核实授权。

## Launch

在当前树根目录用 Windows PowerShell，准备 Git、Python 3.11+、WinApp CLI 0.7+、[指定 .NET SDK](../../../global.json) 与 [Shell](../../../src/Momoka.Shell/Momoka.Shell.csproj) 对应的 Windows App Runtime。保持桌面解锁、主屏可见、可容纳目标尺寸。启动和截屏会短暂前置窗口。与其他树、自检和桌面测试串行，不接管已有实例。

先构建当前 x64 Release。以下用本机已有 NuGet 包离线还原，关闭审计仅限这次离线命令。缓存不全时按[开发与验证](../../../docs/开发与验证.md#现行规范先读这里)用仓库源正常还原。保留本轮构建输出，要求 0 警告、0 错误。

```powershell
$sdk = "$HOME/.dotnet/dotnet.exe"
$project = 'src/Momoka.Shell/Momoka.Shell.csproj'
& $sdk restore $project -p:Configuration=Release --source "$HOME/.nuget/packages" -p:NuGetAudit=false
if ($LASTEXITCODE) { throw '还原失败' }
& $sdk build $project -c Release --no-restore -m:1
if ($LASTEXITCODE) { throw '编译失败' }
```

运行下方任一功能命令即完成预检、启动、操作、取证和退出。脚本固定启动带探针验证件 `artifacts/probe-publish/win-x64/Momoka.exe --probe-shell inspect --screen=-2`（先用 `tools/publish.ps1 -WithProbes` 生成）。不要另开一份。检查台在全新目录生成临时设置、内存服务与匿名媒体，不用端口、账号、真实库、libmpv 或手工迁移。禁止拼接其他模式，普通启动、`--show-*` 和 `--self-check` 可能读真实账号。

## Doctor

遇到异常先做只读预检。它不启动程序，不写计划文件。已有进程或桌面锁时按[占用规则](../../../docs/rules/验证与交付.md#资源占用与等待)等待。同一轮程序运行期间，重新预检也会报占用。

```powershell
py -X utf8 .claude/skills/verify-momoka/scripts/verify.py doctor
```

核对当前提交、差异、程序路径和三个 SHA-256。时间戳只用于发现过期构建。启动后还须在唯一新增的 `shell-probe-时间-PID/logs` 中读到同 PID 的 `shell-probe-ready.txt`，找到该进程唯一的 `MomokaHost` 窗口、可调用的 `InspectDone` 和目标按钮。按钮触发前已有报告时停止，排查共享桌面的其他操作。

## Drive

从下表选一条完整命令。按地图核对全部相关入口，缺少数据或操作失败就记录失败与原因，不换成更简单的断言。不要在脚本运行时手动操作检查台。

| 用户行为 | 在树根执行 |
| --- | --- |
| [从合集中移除一部影片](features/collections.md) | `py -X utf8 .claude/skills/verify-momoka/scripts/verify.py collections` |
| [选择花絮与特典](features/extras.md) | `py -X utf8 .claude/skills/verify-momoka/scripts/verify.py extras` |
| [音乐墙加载更多与重试](features/music.md) | `py -X utf8 .claude/skills/verify-momoka/scripts/verify.py music` |

[驱动脚本](scripts/verify.py)通过 `winapp ui list-windows` 复核 PID 和 HWND，按 AutomationId 执行 `wait-for` 与 `invoke --action invoke`。[检查台](../../../src/Momoka.Shell/ShellNavigationProbe.Inspect.cs)准备起始页，实际控件通过 WinUI 自动化调用。仅在服务与播放边界使用替身。不要用内部赋值、测试接口、坐标或点击海报代替待验操作。要证明物理输入、登录、选择分类等未走过的入口，单独取证。真实播放和写入遵守[授权分档](../../../docs/rules/验证与交付.md#播放相关改动的验证三档)。

## Evidence

打开命令打印的 `artifacts/verify-momoka/时间-功能-随机值/`。逐条报告入口、输入、动作、预期、实际和未覆盖范围。

1. 核对 `run.json` 的构建、PID、窗口、两次操作和退出结果。`verified` 只表示自动检查通过。核对 `logs/app-*.log` 中的“主屏”和本轮数据路径。
2. 核对 `logs/shell-probe.json` 恰好一项、名称匹配且 `Passed=true`。检查台空跑也可能退出 0，`shell-probe-scope.txt` 在 inspect 下可能写“全量”，只报告实际执行的单项。
3. 逐张查看 `logs/*-screen.png`，核对操作与结果、可见性、裁切和遮挡。对照相应 `*-receipt.json` 核对写操作、重试序列或播放交接。区分匿名请求与实服，不能从“离线”推断没有任何磁盘、网络或系统活动。若要声称没有外联，另取进程级网络证据。应用启动会按[保留策略](../../../src/Momoka.Core/Diagnostics/LogProbeArtifacts.cs)回收过期探针目录。

## Cleanup

成功和失败都走清理。脚本等报告后调用 `InspectDone`，只在无法正常退出时终止自己持有句柄的子进程，释放 `winapp ui yield`。禁止按进程名结束程序。确认 `exit=0`、`cleaned=true`、没有 `forcedStop`，并复查归档仍在。

原始目录为 `%LOCALAPPDATA%/Momoka/logs/shell-probe-时间-PID/`。先复制本轮 `logs`，再核对归属并移除同轮 `fixtures`、`cache`、`screenshots`，保留日志和归档。目录歧义、归属不符或清理失败时保留现场，标明阻碍。重跑用新目录，保留首份失败。

## Helpers

修改地图或脚本后运行下列离线回归，再按上面命令实跑受影响项。此测试不启动应用。

```powershell
py -B -X utf8 .claude/skills/verify-momoka/scripts/test_verify.py -v
```
