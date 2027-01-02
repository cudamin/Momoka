---
name: momoka-release
description: >-
  Verify Momoka changes and ship Windows releases. Use when asked to run 日常维护, or for
  四道闸门, release probes, triage of 弹幕匹配 / 预告片 logs, version bumps, GitHub Pre-releases,
  and a requested GitHub Latest release with an unsigned Microsoft Store MSIX for the user to upload.
---

# Momoka packaging and release

Read [CLAUDE.md](../../../CLAUDE.md) from the active worktree at the start and after context compaction. Use the [current verification commands](../../../docs/开发与验证.md#现行规范先读这里), [packaging commands](../../../docs/开发与验证.md#发布与交付), and the [verification guide](../../../docs/guides/verification/README.md). Open [release details](references/release-details.md) for log triage, artifact checks, and release notes. Apply the stages requested for this run. For log-only investigation, use log triage and the checks affected by any fix. For a request limited to the Microsoft Store package, use the [Store package procedure](references/release-details.md#store-package-only) and the applicable verification level.

所有入口按[无人值守执行](../../../docs/rules/发布与依赖.md#无人值守执行)办理。远端操作使用已有凭据，在本轮 Git/GCM 进程环境设 `GIT_TERMINAL_PROMPT=0`、`GCM_INTERACTIVE=0`，GitHub CLI 设 `GH_PROMPT_DISABLED=1`。

## 日常维护

用户明确要求「跑日常维护」或同义操作时，依次完成以下步骤。升版、发行包、发布标签、GitHub Release 和微软商店发行按明确的发版请求办理。

1. **复查新增报错并按需修复。** 按[日志复查流程](references/release-details.md#triage-application-logs)只读检查本机应用日志，从每个分卷实际读到的字节位置续查，另按运行编号检查本轮验证日志。AI 根据复现证据和影响自行决定是否修复。需要修复时直接处理，补测试，重跑受影响的检查。在 [PROGRESS.md](../../../PROGRESS.md) 记录复查时段、版本、处理依据和覆盖缺口。
2. **刷新桌面快捷方式。** 运行 `tools/shortcut.ps1` 重建本树主快捷方式 `Momoka.lnk`，默认目标为本工作树 `artifacts/publish/win-x64/Momoka.exe` 对应的发布件；写完回读 `TargetPath` 与 `WorkingDirectory`，核对指向该程序及其所在目录，并记入 [PROGRESS.md](../../../PROGRESS.md)。主快捷方式只能指向含批准 `libmpv-2.dll` 且通过校验的发布件；正式发布目录缺失、发布件未通过校验或写入受阻时保留旧快捷方式，不改为指向候选件或体验件，在汇报中写明阻碍、当前目标与补验入口。
3. **提交并推送到 GitHub。** 按 [Git 与协作](../../../docs/rules/协作与文档.md#git-与协作)执行适用的提交检查并提交本轮改动。核对 `origin` 和远端 `master`，审查整个待推送范围，包括先前未推送的提交。授权范围和提交检查均满足时执行 `git push origin master`，回读远端提交确认。远端已同步时记录核对结果。推送受阻时保留已完成的本地提交并写明原因。

汇报本轮检查及受阻原因、新增报错及处理结果、快捷方式目标与刷新结果、GitHub 推送状态和已核对的远端提交。

## Select the candidate

1. Confirm the tree, branch, HEAD, index, working changes, and intended commit range under [Git 与协作](../../../docs/rules/协作与文档.md#git-与协作). Identify the affected behaviors from the requested scope and the changes in that range. Record the required checks, actual commands, results, and evidence for each behavior. Run identical checks once.
2. Before building the release candidate, [review existing application logs](references/release-details.md#triage-application-logs) and check earlier decisions. Decide independently which new errors warrant a fix based on reproduction and impact. For issues selected for repair, reproduce the problem through the normal flow with isolated inputs, add regression tests under [每次修改的测试与交付](../../../CLAUDE.md#每次修改的测试与交付), and make the fixes directly. Record the reason for any finding left open or already explained. Protect [credentials](../../../docs/rules/安全与凭据.md#凭据) and use the [playback authorization tiers](../../../docs/rules/验证与交付.md#播放相关改动的验证三档) for live data and playback.
3. For an authorized GitHub release, the channel, exact title and tag, Store handoff and preflight evidence follow [发布状态](../../../docs/rules/发布与依赖.md#发布状态); apply that owner text instead of restating it here.
4. For a versioned release, bump the three-part `Version` and the corresponding four-part assembly/file versions in [Directory.Build.props](../../../Directory.Build.props), update the source tag and link in [NOTICE.txt](../../../assets/mpv-runtime/NOTICE.txt), review the changed entry in the [approved payload](../../../assets/mpv-runtime/approved-payload.json), rebuild and run [UpdateTests](../../../tests/Momoka.Tests/UpdateTests.cs), then commit and use the exact resulting source revision for final verification. The suffix and decimal-carry rules are in the linked owner section.

## Verify and repair

Select the required verification level under the [four-gate policy](../../../docs/rules/验证与交付.md#四道闸门与日常交付). For a new version, use all four gates on the final integrated code. For a requested product delivery without a release, apply the unified-delivery requirements. Preserve the reports with the source commit and any worktree diff.

1. Run the full `tools/quality.ps1` including Release compilation; require all steps, zero warnings and zero errors. The gate definition and diagnostic-only flags are in [四道闸门与日常交付](../../../docs/rules/验证与交付.md#四道闸门与日常交付).
2. Rebuild the Release tests and run the [complete gate 2 command](../../../docs/开发与验证.md#现行规范先读这里) with zero failures and skips. Locate the installed Node executable, Playwright modules directory and browser executable, then pass their actual paths via `-ExternalNode`, `-ExternalNodeModules` and `-ExternalBrowser`. Check the actual suites and `summary.json` for omissions, failures, skips and deferrals; if a prerequisite is unavailable, run the available suites and record the external suite as pending. Exclude a duplicate suite only within the policy’s same-build allowance.
3. Build the candidate with `tools/publish.ps1 -OutputRoot <unique candidate output> -NoArchive` under this worktree’s `artifacts/candidates` directory. It explicitly builds with `MomokaProbes=false`, so the release candidate is stripped of probes and self-checks (`Momoka.Probes=0`). Record its source revision, working tree differences and exact `publish/win-x64/Momoka.exe` path. From the same final commit and worktree, build the probe verification artifact with `tools/publish.ps1 -WithProbes -OutputRoot <unique probe output>` under `artifacts/probe-candidates` (default `artifacts/probe-publish/win-x64/Momoka.exe`); pass that `win-x64/Momoka.exe` via `-Exe` to probe, self-check and `--show-*` checks. Never mix artifacts from different commits. See the [candidate commands](../../../docs/开发与验证.md#候选件验收与正式目录切换).
4. When gate 4 is required, run `tools/selfcheck-diff.ps1 -Exe <probe verification executable>` (default `artifacts/probe-publish/win-x64/Momoka.exe`) before switching the published directory; the script refuses a trimmed release build before launching it. Check new failures, missing checks and any downgrade from a prior pass. The release candidate itself receives publish verification and ordinary startup acceptance (for example `prove.ps1 -Scenario home -Exe <candidate executable>`) and must not be replaced by the probe build. The gate 4 criteria and baseline rules are in [四道闸门与日常交付](../../../docs/rules/验证与交付.md#四道闸门与日常交付).

Choose the probe scope from the [risk criteria](../../../docs/rules/验证与交付.md#探针范围与复验) for the entire release diff. For an ordinary release run `tools/probe-gate.ps1 -Exe <probe verification executable> -Profile smoke -SingleScreen` and cover the remaining affected sections with `-Section`. Use `-Profile all` when the full run is required. Check `shell-probe-scope.txt` and explicitly run any required cases skipped by default. Compare with a matching pre-change baseline and record each existing red. Without a trustworthy baseline, treat any red as unresolved until fixed or established against comparable pre-change evidence. Serialize shared desktop and publish access under [资源占用与等待](../../../docs/rules/验证与交付.md#资源占用与等待).

Before promoting the candidate, [review the new gate, probe, and runtime logs](references/release-details.md#triage-application-logs) against the earlier decisions and keep the first failing report. Use the same criteria to decide which newly logged errors need a fix. Diagnose each failed check, fix product or test issues in scope, and rerun the affected checks after each fix or environment correction. Update the candidate commit after code fixes, rebuild the candidate, and repeat dependent checks when their inputs change. Record any user-directed scope exception and its coverage. Leave required failures, skips, and missing evidence open under the four-gate policy.

After all required checks pass, [record the directory hashes before switching and use them on restart](references/release-details.md#resume-candidate-promotion). On the first switch, run `tools/promote-publish.ps1 -CandidateRoot <candidate publish directory>`. Create or refresh this worktree's shortcut to the promoted executable, read back `TargetPath` and `WorkingDirectory`, and use `-SkipPublish` for release packaging.

## Package and publish

1. Before packaging, confirm the required checks passed and the local deliverable was checked against the intended commit. Record the commit, reports, and local deliverable in [PROGRESS.md](../../../PROGRESS.md).
2. Build and verify the [requested distributables](references/release-details.md#assemble-and-verify-the-distributables) from the verified publish directory. Tie the packaged bytes to the exact tested release commit. Match the channel and assets to the existing authorization and check the [GitHub release notes](references/release-details.md#write-github-release-notes) in plain Simplified Chinese before remote writes. For a stable release, carry the previous test version's updates into the notes.
3. For an authorized GitHub release, push the tested source and publish the Release at its verified tag in the selected channel. Read back remote master, the tag's commit, the exact title, the Release type, `/releases/latest`, and uploaded assets. For a stable release, hand off the Store MSIX path and SHA-256 for the user to upload.
4. Record actual upload results in [PROGRESS.md](../../../PROGRESS.md). Commit the progress update separately and preserve the release tag. Report in Simplified Chinese with the version and Release, commits, gate and probe results, report locations, log decisions, and the absolute artifact paths and SHA-256 values.
