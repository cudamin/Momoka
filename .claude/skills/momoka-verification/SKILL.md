---
name: "momoka-verification"
description: "Drive and verify the Momoka Windows WinUI desktop app through real controls: launch an anonymous offline instance, check its identity, follow the feature map, capture evidence and clean up. Also use for 验证 / 跑一遍闸门 / 发新版本, verification-tool changes and delivery evidence under CLAUDE.md."
---

# Momoka — verification evidence

**Policy lives in [CLAUDE.md](../../../CLAUDE.md); commands and report paths live in [docs/开发与验证.md](../../../docs/开发与验证.md).** This skill explains what measurements mean, not a second gate schedule. Architecture is `momoka-winui-shell`; playback is `momoka-playback`; shaders are `mpv-shader-quality`.

## Launch

主界面是 Windows x64 WinUI 3 桌面应用；CLI 开关是导航和诊断入口，不能代替用户操作。先读[功能地图](features/README.md)，选择一条用户路径。以下命令均从当前仓库根目录运行，首次在新工作树还原并构建本树 Shell：

```powershell
& "$HOME/.dotnet/dotnet.exe" restore ./src/Momoka.Shell/Momoka.Shell.csproj --configfile nuget.config -p:Configuration=Release -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw 'Shell 还原失败。' }
& "$HOME/.dotnet/dotnet.exe" build ./src/Momoka.Shell/Momoka.Shell.csproj -c Release -p:Platform=x64 --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Shell 构建失败。' }
$verifyExe = (Resolve-Path ./src/Momoka.Shell/bin/x64/Release/net10.0-windows10.0.19041.0/win-x64/Momoka.exe).Path
$verifyRun = & ./.claude/skills/momoka-verification/scripts/control.ps1 -Action Start -Exe $verifyExe
$verifyRun
```

需要仓库固定的 .NET SDK、Windows SDK、包还原与本机可引导的 Windows App Runtime；以本次构建和启动错误判断缺件，不借用其他树的二进制。无播放的匿名检查台不需要 `libmpv-2.dll`，这不证明发布件或播放可用。纯文档的常规验收遵循文档规则；创建或修改本控制流程时须另外实跑它，不自动发布或刷新桌面快捷方式。

Start 只启动 `--probe-shell inspect --screen=-2`。该[生产诊断入口](../../../src/Momoka.Shell/Program.cs)在 profile 迁移/真实设置加载前，取得共享诊断互斥锁并创建全新匿名目录；检查台用内存服务与假身份，无需真实账号或预置生产数据。不要追加 `--show-*`、`--self-check` 或其他探针。普通启动没有通用的隔离数据目录参数；不要臆造 `--data-dir`，也不要把改环境目录当隔离。

Start 返回的 `ProbeRoot` 是本次临时目录，`Run` 是本树的持久证据目录；磁盘 session.json 将同一目录保存为 `EvidenceRoot`。就绪必须同时满足本次 PID、窗口句柄和 `logs/shell-probe-ready.txt` 内的 PID；再读实际窗口确认有「媒体库」「点外关闭（小表）」等检查台按钮和可用页面。进程存活或端口健康不等于可用。检查台一般等待 8 分钟；需要更长流程时拆成多次独立运行，不能拿超时后的树继续点击。

设置和缓存各自隔离，但输入桌面和诊断互斥锁仍共享，不能并行驱动。Start 发现其他 Momoka 进程会拒绝；锁竞争失败须保留首份失败并等待占用释放，禁止结束他人进程。程序启动会按 [LogProbeArtifacts](../../../src/Momoka.Core/Diagnostics/LogProbeArtifacts.cs) 策略回收旧探针目录；重要的原日志须先归档，后续证据不要依赖原日志一直存在。

## Doctor

异常、窗口不符或恢复任务后，先运行这一项只读检查：

```powershell
& ./.claude/skills/momoka-verification/scripts/control.ps1 -Action Doctor -Run $verifyRun.Run
```

它核对回执中的进程、启动时刻、程序路径/哈希、隔离目录、就绪标记和 HWND。失败时停止输入，保留失败原因并按 Cleanup 结束本次实例。成功后仍须从 Computer Use 返回的窗口中选择本树程序，确认回执和实际窗口一致；Doctor 不证明功能、像素或登录已经通过。匿名实例没有真实鉴权前件。

## Drive

使用当前工具可用的官方 Computer Use，先读其安装的技能与 API。此环境使用持久 `node_repl` 的 `@oai/sky`；只通过它驱动 Windows 控件。先 `sky.list_apps()`/`sky.list_windows()`，按 Doctor 的程序路径和实际检查台内容选择唯一返回窗口，再 `sky.get_window({ id, app })`。禁止猜 HWND、复用旧窗口对象、硬编码 UI 树索引或按进程名选第一个窗口。

```javascript
if (!globalThis.sky) {
  const { sky } = await import('@oai/sky');
  globalThis.sky = sky;
}
nodeRepl.write(JSON.stringify(await sky.list_windows(), null, 2));
```

每次先 `sky.get_window_state({ window: targetWindow, include_text: true, include_screenshot: false })` 输出 UI 树并停止，阅读后在下一次调用用当轮返回的 `element_index` 执行一个 `sky.click`，立即重新抓树。输入前确认焦点，使用 `sky.type_text` 或 `sky.press_key`，再观察结果。实际名称与 AutomationId、前件和预期状态见[各功能配方](features/README.md)，不要用反射、内部 setter、`Invoke` 辅助函数或测试端点代替按钮/键盘动作。

首次最小流程选[通用弹窗](features/dialogs.md)：检查台「点外关闭（小表）」→「内部点击」后弹窗仍在→「关闭」后弹窗消失→原页面仍在。检查台只提供匿名前件，弹窗交互使用真实 ContentDialog 与正常关闭路径。这条通过只覆盖对应子路径；点外取消、下拉和菜单必须另行操作才可记通过。项目禁止坐标导航，优先实际 UI 树中的控件；位置点击还须满足下文指针证据要求。

## Evidence

每轮证据放在 Start 返回的 `Run`，即当前树 `artifacts/verification/` 下唯一子目录。保存 `session.json`、Doctor 输出、动作和前后 UI 树、运行截图、断言结果和 Cleanup 回执。动作日志记录功能 ID、入口、输入、预期、实测、时间和所用窗口；截图需能辨认当前页面/状态。交付时给出实际目录，不用模板路径充当证据。工具自动展示的图像可作为会话截图证据；需要文件归档时按该工具允许的方式保存其截图产物，不能重新生成一张示意图。

本环境 `state.screenshots` 的 `url` 是已返回截图的 data URL，可为证据存档而直接写入文件；不要为了查看图片再解码展示。将 Doctor 输出的实际 `Run` 设为当前 node_repl 的 `verifyEvidence` 后，保存最近一次状态（`evidenceStep` 每个动作使用不同文件名前缀）：

```javascript
var evidenceFs = await import('node:fs/promises');
var evidenceStep = 'dialog-open';
await evidenceFs.writeFile(verifyEvidence + '/' + evidenceStep + '.txt', state.accessibility?.tree || '');
for (var imageIndex = 0; imageIndex < state.screenshots.length; imageIndex++) {
  var captured = state.screenshots[imageIndex];
  await evidenceFs.writeFile(verifyEvidence + '/' + evidenceStep + '-' + imageIndex + '.png',
    Buffer.from(captured.url.split(',')[1], 'base64'));
}
```

图片可能包含遮挡窗口。逐张确认目标内容可见；一次正确 UI 树配上被遮挡截图，不能算像素通过。若输入后有用户活动提示，先重读状态再决定下一步，未知动作不记通过。

步骤和结果要同时保留。写入类功能另以只读方式重读持久值、文件或服务调用；仅成功提示不足。匿名替身仅在现有服务/系统边界使用，并逐项声明真实网络、服务端、播放、DPAPI 或安装环境等未覆盖范围。测试模式名称不自动意味着无副作用：核对实际使用的新 settings/cache 路径、内存传输边界及清理结果，禁止复制真实 token 验证脱敏。截图证明所拍页面；UI 树证明控件状态；源码检查证明接线，各自不能互相替代。

## Cleanup

优先通过当前树中「结束检查」（`InspectDone`）退出，接着始终运行：

```powershell
& ./.claude/skills/momoka-verification/scripts/control.ps1 -Action Cleanup -Run $verifyRun.Run
Test-Path -LiteralPath (Join-Path $verifyRun.Run 'session.json')
Get-ChildItem -LiteralPath $verifyRun.Run -Recurse -File
```

Cleanup 只处理本次回执匹配的实例，先归档本次日志，再移除属于该 PID 的匿名设置/缓存目录，保留证据目录。失败迭代也必须清理，禁止按进程名杀程序。PID 重用、路径或启动时刻不符时停止破坏性动作并报告，不能扩大清理范围。清理后核对进程退出、临时目录移除、截图/动作/UI 树和日志仍在；缺任一必需项就保留失败，不能把“已经退出”当测试通过。

## Helpers

[control.ps1](scripts/control.ps1) 的 Start/Doctor/Cleanup 调用如上；它管理生命周期与归档，不替代窗口的用户操作或功能断言。无桌面的边界回归和技能/地图内容检查入口：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/test-verification-control.ps1
py tools/test_verification_skill.py
```

功能新增或入口变化时先维护 [features/README.md](features/README.md) 与对应配方，再跑受影响路径。通用维护命令为 `/maintain-verification-skill`；只有当前工具安装了该技能才能调用，缺失时按本技能维护地图和实证，不能声称已经运行。

## Select WinUI evidence by feature

For material, layout/DPI, input/accessibility, binding, collection, animation, window or deployment changes, read the relevant rows of the [WinUI validation matrix](references/winui-validation.md). For Mica/Acrylic also read the [surface and API guide](../momoka-winui-shell/references/materials.md). Source/API support, recommended placement, real pixels and measured performance are separate claims.

Keep unavailable system/monitor/assistive-technology coverage explicit; a simulated configuration is only evidence for the simulated boundary.

For documentation-only skill changes, check routing, links, source assertions and realistic read-only decision scenarios. Use the [document map](../../../docs/架构总览.md#14-文档地图) and [documentation policy](../../../docs/rules/协作与文档.md#文档查阅与维护) to maintain useful notes and remove superseded ones with their active references. Structure validation does not measure actual automatic skill discovery or prove product runtime behavior.

## Change batches and delivery

Use [tests and delivery for every change](../../../CLAUDE.md#每次修改的测试与交付) to choose the cases to add or extend and the evidence to collect, then select the applicable commands and runtime scenarios below.

Select the required checks in the [delivery table](../../../docs/rules/验证与交付.md#四道闸门与日常交付). When the change triggers the high-risk XAML check, the anonymous minimal load must instantiate the affected production view and apply its template. Record the view, theme, result and isolation. Use the [pending ledger](../../../docs/待交付批次.md) for the remaining visual and input checks.

For each changed behavior in the target tree, report the observed result and link to the evidence from this run. Use the runtime screenshot for a visual claim, measurements under matching conditions for a performance claim, and the executed case and its result for a workflow claim. Compare each run’s scope with the expected cases, including deferred external suites and probe sections skipped by default. Keep the first failure and identify the code or environment change before a rerun. When the checking tool changes, exercise its success and failure paths.

Check the actual shortcut target and working directory against this worktree’s published output. Match the target commit and working-tree differences to the artifacts. Follow [Git and worktrees](../../../docs/rules/协作与文档.md#git-与协作) for merge and cleanup, and [release and ledger closure](../../../docs/rules/发布与依赖.md#发布状态与销账) for upload and closure decisions.

For a local desktop preview without playback-related changes, use the `-DesktopPreview` entry in
[the current commands](../../../docs/开发与验证.md#现行规范先读这里), for example
`tools/publish.ps1 -DesktopPreview -Shortcut -ShortcutName 媒体库悬停`. Its default executable is
`artifacts/desktop-preview/publish/win-x64/Momoka.exe`, separate from the complete publish directory.
It permits missing `libmpv-2.dll`; any copy actually included still needs approved size/hash checks.
It implies `-NoArchive`; `-Store`, `-Msix`, `-Sign`, `-CertPath`, `-CertPassword`, `-Timestamp` and
`-SkipPublish` are forbidden in this mode. All other resources, licenses and dependencies still
require verification. The output contains `desktop-preview.json`; default complete verification
rejects that marker. Read the shortcut target and working directory against this preview directory. Record this as a
local UI preview, not complete gate 3 or playback verification, and do not use it for installers or
external distribution. The complete publish path still requires the original approved payload under
[验证与交付](../../../docs/rules/验证与交付.md#四道闸门与日常交付). The same section defines what counts as playback-related
and forbids pointing the main `Momoka.lnk` at a preview without `libmpv-2.dll`.

## Before accepting a result

### Waiting for an occupied resource

Use a read-only probe to identify the owning process and executable path. Release the probe's handle before the real operation acquires its own lock. Follow the [waiting policy](../../../docs/rules/验证与交付.md#资源占用与等待) for time limits, retries and reporting.

### Shipped runtime approval

`tools/verify-publish.ps1` delegates complete mpv-ui/native/license approval to
`verify-mpv-payload.ps1`; the repo-fixed approved-payload manifest is not rebuilt from the tested
DLLs. Dependency approval is separate from publish deps: selected pinned restore/package content and
current project outputs constrain DLL bytes and relative paths. SDK download/runtimepack records lack
content digests, so the Windows SDK identity/hash/asset mapping is explicitly pinned in
`assets/mpv-runtime/approved-runtimepack.json`; self-contained .NET uses its separate
`assets/mpv-runtime/approved-dotnet-runtimepack.json`. Select the exact package, never a catch-all
pin or mutable cache metadata. The .NET inventory was reviewed from the independently downloaded
official package RuntimeList.xml, not generated from tested deps. DLLs and executables both require
exact locations/bytes and every approved dependency must be present. Framework-dependent output
must not silently admit the self-contained .NET runtimepack. Official
SDK NuGet content hashing/local signed-archive integrity remains offline; no signer-chain network
check is implied. A complete synthetic non-PE fixture tests this same verifier without proving that
real libmpv was supplied or a complete publish/native run passed. A complete publish or native check
missing required native stays red; the scoped desktop-preview mode above verifies only its declared
UI payload and cannot satisfy those checks. When approved native is supplied, re-run its actual
affected checks and record the changed environment.
Changing an approved package or binary is a separate reviewed change, not automatic snapshot refresh.


- Confirm tested files and output belong to the current working tree. `--no-build` needs a successful build of the current test code and Core; `-c Release` alone can select stale output. Publishing the Shell does not refresh the test assembly.
- Report observed counts, failures and skips separately. Missing fixtures, unavailable input and known old failures are not passes.
- The Core test runner assigns each executed case exactly one outcome: passed, failed, or skipped. A runtime `Skip` suppresses its pass; an exception after `Skip` still fails. Repeated skip reasons within a case count once. Pre-registration skips also appear in the total. Optional skips preserve exit code 0 but never satisfy a required check. `TestHarnessTests` exercises the real runner in isolated test child processes.
- A `--probe-shell --probe-section` run covers the selected areas. Report the executed and skipped areas from `shell-probe-scope.txt`. When comparing an archive, use `summary.json` to verify the first run’s executable, host exit code and screen. An archive without the original run receipt supports diagnosis only. The comparison and baseline commands are in [the development guide](../../../docs/开发与验证.md#现行规范先读这里).
- An isolated worktree's publish is not delivery to the desktop shortcut. Check the actual target as required by CLAUDE.md.
- The local cursor, motion and composition probes select the integrated pipeline. They do not validate the standalone window, uosc, standalone switching or the external mpv backend.
- Self-check uses copied settings and an isolated run directory, but can still sign in and read the real server. It is not an offline probe. Never inspect or print real tokens to validate redaction; use placeholders. `tools/check-report-credentials.py` must report zero findings for the generated report and for `PROGRESS.md` / `docs/archive/` evidence. A zero count proves only the scanner's patterns, not that an unknown credential shape is absent. `SelfCheckRun.Create` saves the isolated screenshot directory and non-maximized preference into the run copy; `ShellServices` reapplies the same policy on a strict reload. The production settings and backup stay untouched. A stalled/failing copy is not a fresh account. `selfcheck-output-isolation-fixture` uses fake configuration and the real copy/read/output code without launching the app; its user-level mutex must not overlap another self-check or full Core run.
- Upstream and library behavior is judged from source: the file, condition and branch actually read, not documentation, issues, screenshots or memory. A replica passes when the same input yields the same behavior; differences are recorded as intentional or as defects. When source cannot be obtained, mark the conclusion unverified instead of presenting a guess as fact.
- Before testing a rule, confirm the chosen probe executes it. In particular, `BeginMotionProbe` has stopped the player ticker; rules inside `OnTick` cannot be inferred from an unmodified motion run that does not tick. If temporary instrumentation is needed, separate its evidence from tests of the final uninstrumented build, and remove it before delivery.
- Helpers under ignored `work/` are local experiments, not clean-checkout prerequisites. Verify their existence and read them before reuse. Mouse probes on the live desktop must verify that their target is this process's window (or the intended desktop) before injecting input; a window covering the target can otherwise receive the click.

## Comparing self-check reports

Run `tools/selfcheck-diff.ps1`. It reads this run's isolated log and compares check names and statuses rather than volatile detail numbers. Non-maximized settings apply to the copy only; never edit and restore the real settings file as a workaround. Concurrent self-checks are rejected; coordinate other desktop-driving verification as well.

`-Log` compares an existing report without launching the app. This proves only what is in that report, not that the current source was built or exercised. Report the source executable and run directory. Missing/incomplete reports and baseline failures are not green.

The [baseline](../../../docs/selfcheck-baseline.txt) can evolve through reviewed additions, renames, merges and retirements under CLAUDE.md. Keep evidence of the old/new coverage and update only the intended entries. Do not use `-UpdateBaseline` to accept a failing run or silently remove someone else's checks.

### Establishing a before/after comparison

The publish script clears old output; it does **not** automatically archive a pre-change build. If a comparison is needed, preserve a complete known pre-change build before replacing it, including native libraries and assets. Record its commit, uncommitted changes and artifact hashes. The previous publish may already contain earlier edits from the same task; different hashes prove different files, not the before/after relationship.

Keep both reports and run under comparable account, server-data and window conditions. Reproduction in the old build is evidence that a symptom existed earlier, not blanket proof that the new change cannot worsen it. A nondeterministic difference needs more evidence than one run per build. If the old executable predates isolated self-check support, do not pass an unknown switch and assume isolation; avoid running it against production data and report that comparison as unavailable until a safe method is established.

Historical diagnoses in PROGRESS.md describe their own runs. They do not waive a current red gate or justify a baseline update. See the development document's “逐行比报告：每次都会变的行” for raw-report interpretation.

**Answering “is this red mine?”** — run `tools/selfcheck-diff.ps1 -Exe <verified pre-change executable>` only after establishing the artifact's source and isolation support as above. An old build reproducing the symptom shows that it predates the change; it does not by itself identify the cause or exclude a regression in unexercised paths. Quote both reports, identify differing runtime conditions, and use separate evidence before attributing the failure to the environment. If no trustworthy pre-change artifact is available, report that limit rather than treating a directory timestamp as provenance. The current gate remains red.

### Retired cursor checks

The three ordinary self-checks retired on 2026-09-22 depended on an undisturbed physical mouse: `藏鼠标真的到了系统`, `鼠标真等两秒就藏`, and `藏匿期净位移走不够一百像素不醒`. Do not register or run them as required gates again. This does not retire `--probe-cursor`, `--hide-cursor`, or valid cursor assertions in other checks.

For the isolated cursor probe, preserve the failing assertion and input evidence before retrying. A diagnostic counter or an internal hidden flag is not proof of visible system-cursor behavior. “指针没挪动，只作参考” means missing coverage, not success.

## Moving the pointer, and proving it moved

Navigation and authorization follow CLAUDE.md. These are measurements from this machine, not permanent guarantees; confirm the current target received input.

| Attempt | Observed messages | Pointer movement |
| --- | --- | --- |
| `SendInput` relative move of (0,0) | No `WM_MOUSEMOVE` or `WM_SETCURSOR`, despite return value 1 | No |
| `SetCursorPos` to the existing position | One of each, including from a background process | No |
| `SendInput` with real displacement | Delivery varied between runs | Must measure |
| `SetCursorPos` with real displacement | Coordinate changed, including across monitors | Yes in the measured runs |

- Moving a coordinate does not prove the XAML island received input. A one-pixel `SendInput` out and back has reached the input queue in earlier runs; check pointer-event counts now. `GetCursorInfo` measures the cursor, not input delivery.
- Do not base screenshots on a parked pointer. The user can move the same mouse; hover-only states use the documented display switches.
- Restore pointer position and input-thread attachments when a probe exits. A denied tool is not permission to try another injection mechanism.

## Dialog dismissal needs a real press

"Clicking outside closes the dialog" is pointer evidence; a probe calling `DialogDismiss.TryDismiss` proves the geometry and that `Hide()` yields `None`, not that the press reaches the handler. The framework moves `SmokeLayerBackground` into its own popup (Shell skill, “Dialogs close on outside click”), which is exactly how the 2026-10-29 attempt passed its own probe while the real click did nothing.

Start the offline `--probe-shell inspect --screen=-2` on the Windows primary display using Launch above. Follow the [dialog recipe](features/dialogs.md) with the current official Computer Use API. Open 「点外关闭（小表）」, first click `InspectDialogInside`, choose a `ComboBox` option and click `InspectDialogMenuItem`; confirm the parent remains open. For outside cancellation, use the latest screenshot to identify the app-owned mask over a harmless control behind the dialog, deliver a real press, then refresh the UI tree and require the dialog to be gone and the page unchanged (the press must not reach the underlying control). Reopen and verify `CloseButton` through its own path. Verify the HWND belongs to this run before input and follow [Moving the pointer, and proving it moved](#moving-the-pointer-and-proving-it-moved).

Keep one checked UI workflow per run and finish with Cleanup above; do not rely on stale foreground state or a process name shared with the user's app. Read dismissal from the parsed UI tree and verify capture encoding before comparing Chinese text. A returned click coordinate alone does not prove that the target handler received the input.

## Screenshots — what property checks cannot see

Correct properties do not prove correct pixels. A clipped poster or blank background can pass geometry checks; pair relevant assertions with actual screen evidence.

- `tools/shot.ps1` can launch, capture and close the main window; its default executable is this tree's `artifacts/publish/win-x64/Momoka.exe`, and `-Exe` selects an explicit executable. `-Attach` resolves no executable path. Its `-WindowTitle` selector requires an exact, nonempty native title. `SettingsWindow` currently sets `Title = string.Empty`, so `-WindowTitle 设置` cannot find it, and passing an empty title just selects the main-window path. For settings, use the available official Computer Use capability to identify the owning application and the settings window by its actual content before capturing it; do not substitute a guessed title or the main window. If no reliable window capture is available, report the screenshot gap. Use the Windows primary display for screen capture. Pass `--screen=-2` when launching the Shell and confirm the actual screen in this run’s log.
- An ignored resize helper may support chosen window dimensions, but must be inspected before reuse; do not assume a previous session's scratch file exists.
- `--dump-ui` writes the final page's PNG and visual tree in the isolated run's log directory. It does not composite Mica; use a real screen capture for colors and `shot.ps1` for per-page photography.
- Color changes cover every live theme; spacing/type changes cover the affected page and relevant window sizes. Read the live list from `UiThemes.cs`, not an old screenshot list.
- “有没有箭头” needs cursor evidence: `tools/cursor-watch.ps1` records `GetCursorInfo` and draws the visible cursor into a capture. It does not change foreground, z-order or pointer position. `shot.ps1` raises a window, which can change which input queue owns the cursor, so the tools are not interchangeable.
- Match the sampling time shown on each cursor capture to a successful `GetCursorInfo` sample in the console log; the filename uses the scheduled capture time, which can differ. The current [cursor-watch.ps1](../../../tools/cursor-watch.ps1) capture branch can label a failed sample “屏幕上没有光标” even though the log says “问不出 GetCursorInfo”; neither the image label nor exit code 0 proves a valid observation. If the matching sample is missing or failed, preserve the log and image and report missing coverage for that observation. To establish automatic hiding, require successful observations of the cursor first visible and then hidden; an already-hidden starting state does not prove that transition.
- Read-only UI Automation can inspect without moving the pointer. In templates, locate the owning item then its local handle; the source scanner skips templates and cannot prove runtime addressability. Interacting verbs remain subject to playback authorization.
- **Measuring a row of controls: do not derive the cells from “flush against the right edge”.** A measurement script that numbers cells that way is off by the whole shift the moment that row is moved sideways, and it silently folds a neighbour's background into the cell being measured. Locate cells from the layout actually reported (uosc's `size` × `buttons`) or, better, use connected components over the region — that also separates two stacked layers (an application glyph under a system caption glyph) that a fixed grid merges into one bounding box.

## Capability-dependent visibility

Verify [the visibility policy](../../../docs/rules/架构与代码规范.md#功能可用性与显隐) through the real controls in an isolated fixture. Use [the Shell skill](../momoka-winui-shell/SKILL.md#capability-dependent-visibility) to locate the notification or rebuild path.

1. Check both initial states, then change the prerequisite through the actual toggle or selector: available → unavailable → restored, without reopening the page. Also check reentry, import and reset when they affect that prerequisite. For an asynchronous service, ensure late results cannot reopen an unavailable surface.
2. Inspect the rendered rows, menus and containers. Hidden controls must leave no dependent note, separator, empty card or layout gap, and keyboard focus must not reach them. Check that the enabling switch or mode selector remains usable and that unrelated content stays visible. `IsEnabled=false` and off-screen placement do not prove hiding.
3. Set nondefault dependent values before hiding, then restore availability and check that the values survived. Verify stored preferences separately from effective backend values; hiding does not prove a runtime option was reset or applied. Do not alter real user settings for this check.
4. Capture the affected visible, hidden and restored layouts at relevant window sizes. Report the assertions and screenshots actually obtained; an existing probe for a similar callback does not cover a new toggle automatically.

Reference transitions:

| Scenario | Expected UI |
| --- | --- |
| MoviePilot available → disabled or disconnected → connected again | Dependent actions disappear and recover; search-page source tabs remain visible with their selected source and recovery notice, and unavailable queries send no requests; configuration remains reachable. Inspect `ShellNavigationProbe.MoviePilotAvailability.cs` for current assertions. |
| WebP lossy → lossless → lossy | Quality and compression disappear together, then return with their previous values; the lossless switch remains reachable. |
| WebP → PNG → WebP | All WebP-only rows disappear, then return according to the preserved lossless preference; format selection remains reachable. |

These are acceptance scenarios, not a claim that every transition already has an automated assertion. A documentation-only update needs document checks under CLAUDE.md, not a desktop run solely to exercise these examples.

## Current probe lifetimes and layout readings

A directly mounted SettingsPage needs a fresh activity ticket, VM activation and the real motion
preference subscription; Attach/Reload alone is not a page visit. HomeOrder uses the same visit entry.
After ReleaseHosted, reenter with a new ticket rather than reviving an old observer. The FnNas library
probe removes only its own Frame in finally so later root-child assertions retain their meaning.
AniBT candidates are previewable, not immediately submit-ready; execute and cancel the actual read-only
preview before testing the second-stage confirmation. Keep placeholder writes explicitly rejected.

A current self-check still uses the established check names/baseline, but validates the seven Emby
views in `LibraryDisplayCatalog.EmbyViews`; the two Jellyfin views belong to their dedicated library probe.
It also validates actual live layout MinItemHeight and independently captured selected-field text
height. HDR optional-number labels are exact four/five according to mode. The episode surface uses
the current card-border resource, not a retired mandatory outline. These diagnostic repairs do not
change product UX or grant a baseline exception. The source-linked/malformed-reading fixtures do not
substitute for final executable runtime evidence.

Visible UI probes are interactive tools, not hidden helpers. Verify an actual HWND and enough screen
space before relying on pixels. The motion probe's direct-fullscreen stage waits for its existing
window transaction, animation and composition handover; it retains identity and geometry assertions.
A timeout, failure, missing screenshot or crashing final process remains a failed runtime result.

## Tool changes

`tools/check-doc-commands.ps1` parses complete fenced `powershell`/`pwsh` examples with the PowerShell parser, reporting file, line and error id without executing or echoing command text. It participates in gate 1. Syntax success cannot establish paths, prerequisite tools or runtime behavior; incomplete illustrative fragments must be labeled `powershell-example` and explained in prose.

A verification-tool edit needs tests of its affected success and failure paths as well as the applicable gates. `tools/check-scripts.ps1` checks PowerShell encoding/line endings/syntax, not runtime correctness. `smoke.ps1` checks process survival, not pages, login or playback. It returns nonzero for early exit (including child code 0), launch failure or unreadable new logs, and preserves a nonzero child exit code. It does not stop the launched process by default; `-StopAfterCheck` is an explicit opt-in to clean up only that retained process handle, not permission to kill an existing user instance. `tools/test-smoke.ps1` compiles a disposable local .NET 10 console helper with fake `LOCALAPPDATA`, exercises those success/failure paths, and cleans up only its own helper receipts. It never launches Momoka or reads production logs. Keep command help and messages consistent with the current policy.


Report completion is a distinct result boundary. `ShellSelfCheck.CompleteReport` publishes exit code 0 only after the final writer returns successfully and the check failure count is zero; the scheduled callback still closes through `FinishAsync`. `ProbeFinalization` executes report/scope attempts and disposal without allowing one IO exception to short-circuit the other report or application exit. The subtitle and Shell probes use `SubtitleProbeReport` / `ShellProbeReport` for their real Record/Case and final paths. A recovered final write must retain an earlier failure, not turn it green.

`Momoka.ProbeFinalizationTests` compile-links those actual implementations and extracts the real self-check final callback and probe entry/Record/Case delegates at build time. It fails if source boundaries are missing/ambiguous; only UI readings/endpoints are substitutes. Its writer/real-lock success and failure results verify the production finalization code, not a real WinUI run or HWND destruction. The official comparator may be run separately with `-Log` and an isolated fixture baseline against this run's generated reports; do not run its default saved-account application path or modify the repository baseline. Commands and count/coverage boundaries are in `docs/开发与验证.md` and the project's README.
