---
name: momoka-release
description: >-
  Deliver Momoka batches and ship Windows releases. Use when asked to run 日常维护, or for 待交付批次销账,
  四道闸门, release probes, triage of 弹幕匹配 / 打格子 / 预告片 logs, version bumps, GitHub Pre-releases,
  and a requested GitHub Latest release with an unsigned Microsoft Store MSIX for the user to upload.
---

# Momoka packaging and release

Read [CLAUDE.md](../../../CLAUDE.md) at the start and after context compaction. Command syntax lives in [开发与验证](../../../docs/开发与验证.md); gate policy and release authorization live in [验证与交付](../../../docs/rules/验证与交付.md) and [发布与依赖](../../../docs/rules/发布与依赖.md). This skill covers release sequencing; use [release details](references/release-details.md) for log triage, artifact checks and release notes. For a Store-only request, use the [Store package procedure](references/release-details.md#store-package-only).

所有入口都按[无人值守执行](../../../docs/rules/发布与依赖.md#无人值守执行)办理。依据本轮已有授权做决定、修复和重试，连续完成可执行的步骤，最后汇报结果。远端操作使用已有凭据，在本次 Git/GCM 进程环境设 `GIT_TERMINAL_PROMPT=0` 和 `GCM_INTERACTIVE=0`，使用 GitHub CLI 时设 `GH_PROMPT_DISABLED=1`。

## 日常维护

用户明确要求「跑日常维护」或同义操作时，依次完成以下步骤。升版、发行包、发布标签、GitHub Release 和微软商店发行按明确的发版请求办理。

1. **完成并销账待交付事项。** 读取[待交付批次台账](../../../docs/待交付批次.md)，核对本轮 `master` 目标提交和纳入批次，补齐可完成的事项并按[统一交付验证](../../../docs/rules/验证与交付.md#四道闸门与日常交付)验收。未合并或受阻项目保留并说明原因；将通过项的结果和证据记入台账及 [PROGRESS.md](../../../PROGRESS.md)。
2. **复查新增报错并按需修复。** 按[日志复查流程](references/release-details.md#triage-application-logs)续读本机日志和本轮验证日志。依据复现证据与影响决定是否修复；修复后复验受影响检查。若刚关闭的事项复验失败，将它恢复为待交付，并在 [PROGRESS.md](../../../PROGRESS.md) 记录时段、版本、处理依据和覆盖缺口。
3. **提交并推送到 GitHub。** 按 [Git 与协作](../../../docs/rules/协作与文档.md#git-与协作)执行适用的提交检查并提交本轮改动。核对 `origin` 和远端 `master`，审查整个待推送范围，包括先前未推送的提交。授权范围和提交检查均满足时执行 `git push origin master`，回读远端提交确认。远端已同步时记录核对结果。推送受阻时保留已完成的本地提交并写明原因。

汇报已完成和受阻的交付事项、新增报错及处理结果、GitHub 推送状态和已核对的远端提交。

## Select the candidate

1. Read the [pending-delivery ledger](../../../docs/待交付批次.md), confirm the release target under [Git 与协作](../../../docs/rules/协作与文档.md#git-与协作), and list the open batches included. For each, record its behavior, result and closure decision; share common checks while retaining batch-specific coverage.
2. Before building, [review existing application logs](references/release-details.md#triage-application-logs) and earlier decisions. Select fixes from reproduction and impact, and record why findings remain open or already explained. Protect [credentials](../../../docs/rules/安全与凭据.md#凭据) and follow the [playback authorization tiers](../../../docs/rules/验证与交付.md#播放相关改动的验证三档).
3. For an authorized GitHub release, apply [发布状态与销账](../../../docs/rules/发布与依赖.md#发布状态与销账). Default to GitHub Pre-release with the EXE, ZIP, and checksums. For an explicitly requested stable release, set GitHub Latest and add a local unsigned Store MSIX for the user. Use `Momoka <version>` as the exact Release title and `v<version>` as the tag in both channels.
4. For a versioned release, use decimal carry when choosing the next version (`0.1.9 → 0.2.0`). Check the proposed version against existing GitHub tags, Releases, and the known Microsoft Store version in each requested channel. Before a GitHub push, verify the remote, the entire outbound commit range, and any tag or Release collision. Use [Directory.Build.props](../../../Directory.Build.props) for the three-part `Version` and the corresponding four-part `AssemblyVersion` and `FileVersion` ending in `.0`. Update the corresponding source tag and link in [NOTICE.txt](../../../assets/mpv-runtime/NOTICE.txt) and review its updated entry in the [approved payload](../../../assets/mpv-runtime/approved-payload.json). Rebuild and run [UpdateTests](../../../tests/Momoka.Tests/UpdateTests.cs). After the commit-level checks, stage only the intended changes, review the staged diff, and use descriptive Chinese commit messages. Use the resulting exact source revision for final release verification.

## Verify and repair

Select the applicable level from the [four-gate policy](../../../docs/rules/验证与交付.md#四道闸门与日常交付); a new version uses all four gates on the final integrated code. Keep reports tied to that source commit and worktree diff. Exact command syntax is in [开发与验证](../../../docs/开发与验证.md#现行规范先读这里).

1. Run the required quality and Release test gates; inspect suite coverage, failures, skips and deferrals.
2. Publish a uniquely named candidate under this worktree's `artifacts/candidates`; record its source revision, local diff and executable path. Use that executable for each required runtime check.
3. When gate 4 applies, compare the candidate before switching the published directory. An existing-log comparison describes that report's build only.

Run the applicable probe scope under the same policy. For a full release, inspect its scope report and rerun required sections the profile skips. Compare with a matching baseline; without one, treat red results as unresolved. Serialize shared desktop and publish access under [资源占用与等待](../../../docs/rules/验证与交付.md#资源占用与等待).

Before promoting the candidate, [review the new gate, probe, and runtime logs](references/release-details.md#triage-application-logs) against the earlier decisions and keep the first failing report. Use the same criteria to decide which newly logged errors need a fix. Diagnose each failed check, fix product or test issues in scope, and rerun the affected checks after each fix or environment correction. Update the candidate commit after code fixes, rebuild the candidate, and repeat dependent checks when their inputs change. Record any user-directed scope exception and its coverage. Leave required failures, skips, and missing evidence open under the four-gate policy.

After all required checks pass, [record the directory hashes before switching and use them on restart](references/release-details.md#resume-candidate-promotion). On the first switch, run `tools/promote-publish.ps1 -CandidateRoot <candidate publish directory>`. Create or refresh this worktree's shortcut to the promoted executable, read back `TargetPath` and `WorkingDirectory`, and use `-SkipPublish` for release packaging.

## Close delivery items, package, and publish

1. Apply [发布状态与销账](../../../docs/rules/发布与依赖.md#发布状态与销账) to the verified master target; leave unverified package or upload portions open. Record the checked commit, reports and local deliverable in [PROGRESS.md](../../../PROGRESS.md).
2. Build the [requested distributables](references/release-details.md#assemble-and-verify-the-distributables) from the verified publish directory and tie their bytes to the tested commit. Check the channel, assets and Simplified Chinese [release notes](references/release-details.md#write-github-release-notes) against existing authorization before remote writes.
3. For an authorized GitHub release, push the tested source and publish the Release at its verified tag in the selected channel. Read back remote master, the tag's commit, the exact title, the Release type, `/releases/latest`, and uploaded assets. For a stable release, hand off the Store MSIX path and SHA-256 for the user to upload.
4. Close any items whose only remaining requirement was an upload check that now passes. Record actual upload results in [PROGRESS.md](../../../PROGRESS.md). Keep ledger and progress updates in a follow-up commit and preserve the release tag. Report in Simplified Chinese with the version and Release, commits, gate and probe results and report locations, log decisions, closed and open batches, and the absolute artifact paths and SHA-256 values.
