---
name: "momoka-verification"
description: "Verify Momoka changes using CLAUDE.md: fresh build/test evidence, WinUI material and fallback pixels, responsive layout/DPI, keyboard and Narrator, motion interruption, virtualization, capability restoration and playback coverage boundaries. Use when delivering merged batches, when editing verification tools, or when asked to 验证 / 跑一遍闸门 / 发新版本."
---

# Momoka — verification evidence

**Policy lives in [CLAUDE.md](../../../CLAUDE.md); commands and report paths live in [docs/开发与验证.md](../../../docs/开发与验证.md).** This skill explains what measurements mean, not a second gate schedule. Architecture is `momoka-winui-shell`; playback is `momoka-playback`; shaders are `mpv-shader-quality`.

## Select WinUI evidence by feature

For material, layout/DPI, input/accessibility, binding, collection, animation, window or deployment changes, read the relevant rows of the [WinUI validation matrix](references/winui-validation.md). For Mica/Acrylic also read the [surface and API guide](../momoka-winui-shell/references/materials.md). Source/API support, recommended placement, real pixels and measured performance are separate claims.

Keep unavailable system/monitor/assistive-technology coverage explicit; a simulated configuration is only evidence for the simulated boundary.

For documentation-only skill changes, check routing, links, source assertions and realistic read-only decision scenarios. Use the [document map](../../../docs/架构总览.md#14-文档地图) and [documentation policy](../../../docs/rules/协作与文档.md#文档查阅与维护) to maintain useful notes and remove superseded ones with their active references. Structure validation does not measure actual automatic skill discovery or prove product runtime behavior.

## Change batches and delivery

Use [tests and delivery for every change](../../../CLAUDE.md#每次修改的测试与交付) to choose the cases to add or extend and the evidence to collect, then select the applicable commands and runtime scenarios below.

Select the required checks in the [delivery table](../../../docs/rules/验证与交付.md#四道闸门与日常交付). When the change triggers the high-risk XAML check, the anonymous minimal load must instantiate the affected production view and apply its template. Record the view, theme, result and isolation. Use the [pending ledger](../../../docs/待交付批次.md) for the remaining visual and input checks.

For each changed behavior in the target tree, report the observed result and link to the evidence from this run. Use the runtime screenshot for a visual claim, measurements under matching conditions for a performance claim, and the executed case and its result for a workflow claim. Compare each run’s scope with the expected cases, including deferred external suites and probe sections skipped by default. Keep the first failure and identify the code or environment change before a rerun. When the checking tool changes, exercise its success and failure paths.

Check the actual shortcut target and working directory against this worktree’s published output. Match the target commit and working-tree differences to the artifacts. Follow [Git and worktrees](../../../docs/rules/协作与文档.md#git-与协作) for merge and cleanup, and [release and ledger closure](../../../docs/rules/发布与依赖.md#发布状态与销账) for upload and closure decisions.

The `-DesktopPreview` entry is a local UI preview only: it is not complete gate 3 or playback
verification, cannot feed installers or external distribution, and any copy that actually includes
`libmpv-2.dll` still needs approved size/hash checks. Its command, output directory, forbidden flag
combinations, marker file and shortcut naming rules belong to
[the current commands](../../../docs/开发与验证.md#现行规范先读这里) and
[验证与交付](../../../docs/rules/验证与交付.md#四道闸门与日常交付); read them there instead of duplicating the argument list.

## Before accepting a result

### Waiting for an occupied resource

Use a read-only probe to identify the owning process and executable path, then release the probe's handle before the real operation acquires its own lock. Follow the [waiting policy](../../../docs/rules/验证与交付.md#资源占用与等待) for time limits, retries and reporting.

### Shipped runtime approval

`tools/verify-publish.ps1` delegates complete mpv-ui/native/license approval to `verify-mpv-payload.ps1` against the repo-fixed approved-payload manifest, never a snapshot rebuilt from the tested DLLs. The exact manifest inputs, pinned dependency/runtimepack files and regression entries are enforced in [批准载荷核验（R-067）](../../../docs/开发与验证.md#批准载荷核验r-067); read that section instead of restating the file list here. Two evidence boundaries stay here: a complete synthetic non-PE fixture proves only the verifier path, not that real libmpv was supplied or a full publish/native run passed; and changing an approved package or binary is a separate reviewed change, not an automatic snapshot refresh.


- Confirm tested files and output belong to the current working tree. `--no-build` needs a successful build of the current test code and Core; `-c Release` alone can select stale output. Publishing the Shell does not refresh the test assembly.
- Report observed counts, failures and skips separately. Missing fixtures, unavailable input and known old failures are not passes.
- The Core runner gives each executed case one outcome: passed, failed, or skipped. A skip suppresses its pass, and an exception after `Skip` still fails; optional skips keep exit code 0 but never satisfy a required check. Report the actual total and per-case outcomes, not only the exit code.
- A `--probe-shell --probe-section` run covers only the selected areas. Report the executed and skipped areas from `shell-probe-scope.txt`. An archive without the original run receipt supports diagnosis only. Commands and baseline syntax are in [the development guide](../../../docs/开发与验证.md#现行规范先读这里).
- The local cursor, motion and composition probes select the integrated pipeline. They do not validate the standalone window, uosc, standalone switching or the external mpv backend.
- Self-check uses copied settings and an isolated run directory, but can still sign in and read the real server. It is not an offline probe. Never inspect or print real tokens to validate redaction; use placeholders. `tools/check-report-credentials.py` must report zero findings for the generated report and for `PROGRESS.md` / `docs/archive/` evidence. A zero count proves only the scanner's patterns, not that an unknown credential shape is absent. The settings copy and output isolation are covered by their own fixture without launching the app; its user-level mutex must not overlap another self-check or full Core run. Never edit and restore the real settings file as a workaround.
- Upstream and library behavior is judged from source: the file, condition and branch actually read, not documentation, issues, screenshots or memory. A replica passes when the same input yields the same behavior; differences are recorded as intentional or as defects. When source cannot be obtained, mark the conclusion unverified instead of presenting a guess as fact.
- Before testing a rule, confirm the chosen probe executes it. A motion probe that has stopped the player ticker cannot be used to infer rules inside `OnTick`. If temporary instrumentation is needed, separate its evidence from tests of the final uninstrumented build, and remove it before delivery.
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

Start the offline `--probe-shell inspect --screen=-2` on the Windows primary display. Open the 「点外关闭（小表）」 fixture (it stays open by itself), then click a control behind the dialog with `winapp ui click <automationId> -w <hwnd>` — real input at the element's centre — and confirm with the next `winapp ui inspect` that the dialog is gone and the page is unchanged (the click must not reach the control behind it). First click `InspectDialogInside`, choose a `ComboBox` option and click `InspectDialogMenuItem`; confirm the parent remains open. Reopen after an outside dismissal, and verify `CloseButton` still closes through its own path. Verify the HWND belongs to this run before injecting and follow [Moving the pointer, and proving it moved](#moving-the-pointer-and-proving-it-moved). Prefer an offline fixture button whose action has no server or media side effect.

Keep one checked UI workflow per run and release it with `winapp ui yield`; do not rely on stale foreground state or a process name shared with the user's app. Read dismissal from the parsed UI tree and verify capture encoding before comparing Chinese text. A returned click coordinate alone does not prove that the target handler received the input.

## Screenshots — what property checks cannot see

Correct properties do not prove correct pixels. A clipped poster or blank background can pass geometry checks; pair relevant assertions with actual screen evidence. Capture and launch commands, executable defaults, flag interactions and the settings-window title limitation belong to [本机工具与故障排查](../../../docs/开发与验证.md#本机工具与故障排查) and [命令行开关](../../../docs/开发与验证.md#命令行开关); read them there. Use the Windows primary display and confirm the actual screen in this run’s log.

- For settings, identify the owning application and the settings window by its actual content before capturing it; do not substitute a guessed title or the main window. If no reliable window capture is available, report the screenshot gap.
- An ignored resize helper may support chosen window dimensions, but must be inspected before reuse; do not assume a previous session's scratch file exists.
- `--dump-ui` writes the final page's PNG and visual tree in the isolated run's log directory. It does not composite Mica; use a real screen capture for colors and `shot.ps1` for per-page photography.
- Color changes cover every live theme; spacing/type changes cover the affected page and relevant window sizes. Read the live list from the current theme source, not an old screenshot list.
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

Probe fixture lifetimes, view lists, label counts and layout constants are current source facts. Read them from the probe implementations and this run’s report instead of copying a snapshot here; an old prose list is not coverage. A current self-check keeps the established check names and baseline, and its diagnostic repairs do not change product UX or grant a baseline exception. The source-linked and malformed-reading fixtures do not substitute for final executable runtime evidence.

Visible UI probes are interactive tools, not hidden helpers. Verify an actual HWND and enough screen space before relying on pixels. A timeout, failure, missing screenshot or crashing final process remains a failed runtime result.

## Tool changes

`tools/check-doc-commands.ps1` parses fenced command examples without executing or echoing them; syntax success cannot establish paths, prerequisites or runtime behavior. Incomplete illustrative fragments must be labeled `powershell-example` and explained in prose. Tool parameters, encoding rules and smoke/regression entry points belong to [开发与验证](../../../docs/开发与验证.md#现行规范先读这里) and [自检与冒烟](../../../docs/开发与验证.md#自检与冒烟); read them there instead of restating the scripts here.

A verification-tool edit needs tests of its affected success and failure paths as well as the applicable gates. Encoding/line-ending/syntax checks do not prove runtime correctness; a smoke run proves only process survival, not pages, login or playback; a disposable helper never launches the app or reads production logs. Keep help and messages consistent with current policy.

Report completion is a distinct result boundary: exit code 0 is valid only after the final writer succeeds and the check failure count is zero, and a recovered final write must retain an earlier failure rather than turn it green. Source-boundary tests prove the production finalization path, not a real WinUI run or HWND destruction. The official comparator may be run separately with `-Log` and an isolated fixture baseline; do not run its default saved-account application path or modify the repository baseline. Commands and count/coverage boundaries are in [docs/开发与验证.md](../../../docs/开发与验证.md) and the project's README.
