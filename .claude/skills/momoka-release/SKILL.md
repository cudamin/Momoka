---
name: momoka-release
description: >-
  Deliver Momoka batches and ship Windows releases. Use for 待交付批次销账, 四道闸门, release probes,
  triage of 弹幕匹配 / 打格子 / 预告片 logs, version bumps, GitHub Pre-releases, and a requested
  GitHub Latest release with an unsigned Microsoft Store MSIX for the user to upload.
---

# Momoka packaging and release

Read [CLAUDE.md](../../../CLAUDE.md) from the active worktree at the start and after context compaction. Use the [current verification commands](../../../docs/开发与验证.md#现行规范先读这里), [packaging commands](../../../docs/开发与验证.md#发布与交付), and the [verification skill](../momoka-verification/SKILL.md). Open [release details](references/release-details.md) for log triage, artifact checks, and release notes. Apply the stages requested for this run. For log-only investigation, use log triage and the checks affected by any fix. For a request limited to the Microsoft Store package, use the [Store package procedure](references/release-details.md#store-package-only) and the applicable verification level.

## Select the candidate

1. Read the [pending-delivery ledger](../../../docs/待交付批次.md) and confirm the tree, branch, HEAD, index, working changes, and intended commit range under [Git 与协作](../../../docs/rules/协作与文档.md#git-与协作). For delivery, list the included open batches and flag stale items under the current project rules. For each, record the behavior to verify, required checks, actual commands, results, and closure decision. Share identical checks across batches and preserve each unique behavior.
2. [Review existing logs](references/release-details.md#triage-application-logs) and check earlier decisions before deciding which findings warrant a fix. Reproduce applicable regressions through the normal flow with isolated inputs, follow [每次修改的测试与交付](../../../CLAUDE.md#每次修改的测试与交付), and protect [credentials](../../../docs/rules/安全与凭据.md#凭据). Use the [playback authorization tiers](../../../docs/rules/验证与交付.md#播放相关改动的验证三档) for live data and playback.
3. For an authorized GitHub release, apply [发布状态与销账](../../../docs/rules/发布与依赖.md#发布状态与销账). Default to GitHub Pre-release with the EXE, ZIP, and checksums. For an explicitly requested stable release, set GitHub Latest and add a local unsigned Store MSIX for the user. Use `Momoka <version>` as the exact Release title and `v<version>` as the tag in both channels.
4. For a versioned release, use decimal carry when choosing the next version (`0.1.9 → 0.2.0`). Check the proposed version against existing GitHub tags, Releases, and the known Microsoft Store version in each requested channel. Before a GitHub push, verify the remote, the entire outbound commit range, and any tag or Release collision. Use [Directory.Build.props](../../../Directory.Build.props) for the three-part `Version` and the corresponding four-part `AssemblyVersion` and `FileVersion` ending in `.0`. Update the corresponding source tag and link in [NOTICE.txt](../../../assets/mpv-runtime/NOTICE.txt) and review its updated entry in the [approved payload](../../../assets/mpv-runtime/approved-payload.json). Rebuild and run [UpdateTests](../../../tests/Momoka.Tests/UpdateTests.cs). After the commit-level checks, stage only the intended changes, review the staged diff, and use descriptive Chinese commit messages. Use the resulting exact source revision for final release verification.

## Verify and repair

Select the required verification level under the [four-gate policy](../../../docs/rules/验证与交付.md#四道闸门与日常交付). For a new version, use all four gates on the final integrated code. For ledger delivery without a release, apply the unified-delivery requirements. Preserve the reports with the source commit and any worktree diff.

1. Run the full `tools/quality.ps1` including Release compilation. Check all steps and zero compilation warnings and errors.
2. Rebuild the Release tests and run the main suite with zero failures and skips. Run `tools/run-regressions.ps1 -All -IncludeExternal` for the full gate. Check the actual suites and `summary.json` for omissions, failures, skips, and deferrals. Exclude a duplicate suite only within the policy's same-build allowance.
3. Build the candidate with `tools/publish.ps1 -OutputRoot <unique candidate output> -NoArchive` under this worktree’s `artifacts/candidates` directory. Record its source revision, working tree differences and exact `publish/win-x64/Momoka.exe` path. Use `-Exe` to pass that executable to each required runtime check. See the [candidate commands](../../../docs/开发与验证.md#候选件验收与正式目录切换).
4. When gate 4 is required, run `tools/selfcheck-diff.ps1 -Exe <candidate executable>` before switching the published directory. Check new failures, missing checks, and any downgrade from a prior pass. Treat comparison of an existing log as evidence about that log's build.

Run the applicable `tools/probe-gate.ps1` scope under the same policy. For a full release use `-Profile all` and inspect `shell-probe-scope.txt`. Rerun explicitly selected sections for any required cases the full profile skips. Compare to a matching pre-change baseline and record each existing red. If a trustworthy baseline is unavailable, run without one and treat any red as unresolved until fixed or established against comparable pre-change evidence. Serialize shared desktop and publish access under [资源占用与等待](../../../docs/rules/验证与交付.md#资源占用与等待).

After all required checks pass, run `tools/promote-publish.ps1 -CandidateRoot <candidate publish directory>`. Create the shortcut to the promoted executable, read back `TargetPath` and `WorkingDirectory`, and use `-SkipPublish` for release packaging. Use the worktree’s required shortcut name.

[Review the new gate, probe, and runtime logs](references/release-details.md#triage-application-logs) against the earlier decisions and keep the first failing report. Diagnose each red, fix product or test issues in scope, and rerun the affected checks after each fix or environment correction. Update the candidate commit after code fixes, then rebuild, republish, and repeat dependent checks when their inputs change. Record any user-directed scope exception and its coverage. Leave required failures, skips, and missing evidence open under the four-gate policy.

## Package, publish, and close

1. Tie the final tested source and packaged bytes to the release commit and confirm the requested publish scope before remote writes.
2. Finish the requested distributables with [release details](references/release-details.md) using the verified publish directory. Write the [GitHub release notes](references/release-details.md#write-github-release-notes) in plain Simplified Chinese and check them before publication.
3. For an authorized GitHub release, push the tested source and publish the Release at its verified tag in the selected channel. Read back remote master, the tag's commit, the exact title, the Release type, `/releases/latest`, and uploaded assets. For a stable release, hand off the Store MSIX path and SHA-256 for the user to upload.
4. Close only ledger items included in the verified master target whose required checks passed and whose deliverable was checked. Split partially verified items and retain their open portions. Record the checked commit, reports, and actual upload results in [PROGRESS.md](../../../PROGRESS.md). Keep evidence recorded after publication in a follow-up commit and preserve the release tag. Report in Simplified Chinese with the version and Release, commits, gate and probe results and report locations, log decisions, closed and open batches, and the absolute artifact paths and SHA-256 values.
