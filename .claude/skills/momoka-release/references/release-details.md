# Release details

## Triage application logs

For a reported symptom, locate the relevant version and time window in [the application log directory](../../../../docs/开发与验证.md#数据与路径). Use the operation, input, outcome, fallback, and retry evidence together. Read the relevant info and warning entries as well as errors.

For maintenance and release reviews, enumerate all retained parts each time, including numbered parts for earlier dates. On the first review, or when the previous record has only a time window, read the available parts from the beginning, match known findings to their prior decisions, and record any coverage already lost to rotated files.

Keep the positions in this worktree's local `artifacts/maintenance/log-review.json`. For each source and part name, read up to the byte length observed when opening it. Save the byte offset after the last complete record actually reviewed and the SHA-256 of the reviewed prefix. Include multiline details. If a partial UTF-8 record or an ambiguous multiline tail ends the snapshot, review what is readable and resume at the start of that record next time. Atomically replace the checkpoint after recording the findings or their outstanding follow-up. Store only file identifiers, positions and digests in it.

Read a new part from byte zero. If it is shorter than the saved offset or the prefix has changed, record the gap and rescan that part. On a read failure retain its last confirmed position and continue with the other parts. Record a missing part's unverified tail as a coverage gap. Check the gate, probe and isolated runtime reports by their own run ID, including any rerun after a fix.

| Symptom | Diagnose and verify |
| --- | --- |
| 弹幕自动匹配失败 | Use the [danmaku skill](../../momoka-danmaku/SKILL.md) and the `danmaku` entries from [PlayerViewModel.Danmaku](../../../../src/Momoka.Shell/ViewModels/PlayerViewModel.Danmaku.cs). Check media eligibility, source (弹弹play or danmu_api), title/season/episode evidence, ambiguity, timeout, and the manual search result. Reproduce with the relevant anonymous matching fixture. |
| 打格子失败 | Read [打格子](../../../../docs/打格子.md#验证) and `scrobbling` entries from [ScrobblingService](../../../../src/Momoka.Core/Scrobbling/ScrobblingService.cs). Find the stage (MoviePilot identification, Bangumi or 豆瓣 match, account/eligibility, or sync response). Verify the in-scope match, result, and history with the documented offline flow. Real site writes follow CLAUDE.md. |
| 预告片加载失败 | Read the `预告` entries for the observed stage and safe error code. Use [the trailer verification entry](../../../../docs/开发与验证.md#详情页预告片2026-11-10) to check media-library replies, YouTube login, page load, playback, timeouts, and fallback. Compare the user's visible result and distinguish missing trailers and cancellation from failed requests or playback. |

Apply the log review rule in [发布状态与销账](../../../../docs/rules/发布与依赖.md#发布状态与销账). Search [PROGRESS.md](../../../../PROGRESS.md) and the [pending-delivery ledger](../../../../docs/待交付批次.md) by operation, failing stage, and cause. Group repeated entries when the evidence points to the same cause.

Use the original fix record for old-build occurrences after confirming the candidate includes the fix. Reopen a fixed issue when it reproduces on the candidate. Confirm that previously recorded no-match, ambiguity, environment, or upstream explanations still fit this run. Investigate new causes, changed triggers, and changed impact. Decide independently which findings warrant a fix based on the current build, reproduction evidence, and user impact. Make those fixes directly within the authorized scope and rerun the affected checks.

Record the reviewed build, evidence, impact, and any new diagnosis or rerun result. Link the earlier entry for confirmed repeats. Apply the required gate and probe criteria to this run. Run [the report credential checker](../../../../tools/check-report-credentials.py) on generated evidence before sharing it publicly.

## Resume candidate promotion

After candidate acceptance, take the worktree's [publish lock](../../../../tools/mpv-payload-common.ps1) with `Enter-PublishLock`. Save `promotion.json` in the unique candidate output root, outside `publish/win-x64`, before moving either directory. Record the tested commit, worktree differences, verification reports, candidate and official paths, the worktree's shortcut name, and the complete relative paths and SHA-256 of their files. Record an absent official directory explicitly and list existing `win-x64.previous-*` names. Use `Get-PlainFiles -Recurse` for the file list. Finish writing the receipt atomically before invoking [the promotion script](../../../../tools/promote-publish.ps1) in the same PowerShell session. Release and dispose of the lock in `finally`.

On restart, read the receipt, confirm the intended revision and reports, reacquire the same lock and compare the actual directories to the recorded file lists and hashes.

- If the official directory matches the verified candidate, the switch succeeded. Check the shortcut, correct it if needed, read back the target and working directory, and finish outstanding ledger or packaging steps.
- If the candidate still matches and the official directory is the recorded previous official version, run `promote-publish.ps1` normally. The same applies when the official directory was absent before the switch and is still absent.
- If the official directory is missing but the receipt records an old version, identify one new backup by comparing the before-and-after names and matching its entire contents to the old version. Under the lock, confirm both paths are directly inside this worktree's `artifacts/publish`, check them with `Assert-PlainPath` and check occupancy with `Assert-PublishProcessesStopped`. Then restore that backup to the official path and resume the normal switch with the verified candidate.
- For a conflicting directory or an unidentifiable backup, preserve the files and record the exact conflict. If only the candidate is missing or damaged, keep the previous official version in place and rebuild and verify a fresh candidate for the intended source. For an older run without a receipt, use equivalent existing acceptance evidence or repeat the missing verification on a fresh candidate.

## Assemble and verify the distributables

Follow [the packaging commands](../../../../docs/开发与验证.md#发布与交付) on the same tree and source as the passed checks. Check the prerequisites for the requested artifacts. Supply the approved `libmpv-2.dll` for a complete x64 publish, `winapp` for the Store MSIX, and Inno Setup's `ISCC.exe` for the GitHub EXE. Use the directory and archives from gate 3. On master, `publish.ps1 -SkipPublish` generates the ZIP from the promoted directory for a Pre-release. For a stable release, `publish.ps1 -SkipPublish -Store` also generates the unsigned Store MSIX. Build the EXE with `installer.ps1 -SkipPublish` after confirming the directory's provenance and hashes. The installer's default publish uses `-NoArchive` and removes the same-version ZIP. Keep the merged `Momoka.pri` through the packaging script's existing `--skip-pri` path.

| Output | Expected default artifact and checks |
| --- | --- |
| GitHub installation EXE | `artifacts/Momoka_windows-x64_<version>.exe`. Inspect the embedded version and executable signature state. |
| GitHub portable ZIP | `artifacts/Momoka-<version>-win-x64.zip`. Check its layout and that the main executable and payload match the tested publish directory. |
| GitHub checksums | Write `artifacts/SHA256SUMS.txt` for the exact EXE and ZIP to upload. Compare local hashes with the uploaded digest or read-back bytes. |
| Microsoft Store MSIX | `artifacts/Momoka-<version>-win-x64-store.msix`. Inspect the packaged manifest for x64, the four-part version, and Name, Publisher, and PublisherDisplayName from [store-identity.json](../../../../tools/store-identity.json). Verify the expected unsigned state and record the SHA-256 for handoff. The source manifest retains its version placeholder. |

Verify the local package contents and available corresponding source and build materials before publishing. Check `origin` against the repository specified by CLAUDE.md. Confirm the tag resolves to the verified commit. Before the first remote write, record the already authorized channel and actions, intended tag and commit, previous Latest tag (or its absence), and expected asset names and SHA-256 alongside the local evidence. Read back the GitHub Release URL, tag, publication type, Latest status, and attachment names, sizes, and SHA-256. After an interrupted remote write, compare the remote commit, tag, Release state, and asset hashes with that record. Reuse matching results and complete missing steps. Leave conflicting tags or existing assets intact and resolve the conflict before advancing. If using a draft to stage assets, verify their contents and complete authorized publication. Hand off the Store MSIX directly to the user. Report Store generation, submission, installation, and certification according to the actual result.

## GitHub channel and title

Apply the selected channel through GitHub release metadata. When using GitHub CLI, pass `--prerelease --latest=false` for a Pre-release and `--prerelease=false --latest` for the requested stable release. In either channel, set the title to exactly `Momoka <version>` (for example `Momoka 0.4.1`), with the channel shown by GitHub's own status. Before publishing, note the existing Latest tag. After a Pre-release confirm the Latest pointer is unchanged. After a stable release confirm it resolves to the new tag.

## Store package only

Use the requested version and [the applicable verification level](../../../../docs/rules/验证与交付.md#四道闸门与日常交付). Follow the [isolated Store-only command](../../../../docs/开发与验证.md#单独生成商店包) to package the verified directory and check the MSIX against the table above. Give the user the absolute MSIX path and SHA-256 for upload. Invoke the GitHub, shortcut, installer, and ledger steps only if the request or the applicable verification level calls for them.

## Write GitHub release notes

Before drafting, read the user-level `bro` skill at `C:\Users\89400\.cc-switch\skills\bro\SKILL.md` (on another machine, locate `bro/SKILL.md` in that client's user-level skills directory) and apply its rule: restate in plain human language without jargon.

Write concise Simplified Chinese for Momoka users. Use one short sentence per change in the tagged range. Structure the release notes in this order.

1. **新增功能**. Say what users can now do.
2. **问题修复**. Describe the problem users encountered and what now works. Omit either change heading when it has no entries. Keep installation steps, validation details, known issues, and code in their project records. Put any required migration instructions in the relevant user documentation. Use everyday words in the notes.
3. **适配版本**. At the bottom, list MoviePilot and the media libraries Emby, Jellyfin, 飞牛影视, and Plex. Give a short feature qualifier when evidence covers only that feature. Use 版本未确认 where a specific version cannot be established.
4. End with “GitHub 安装包未签名，推荐从微软商店下载 Momoka。” Link “微软商店下载 Momoka” to the direct Store download URL in [README](../../../../README.md#下载与运行).

Check compatibility claims against [MoviePilot 接口与版本](../../../../docs/MoviePilot订阅.md#接口与版本), [the MoviePilot skill](../../momoka-moviepilot/SKILL.md), and [the media-library evidence index](../../../../docs/后端能力矩阵.md#证据入口). For 飞牛影视 include both web and media service versions where confirmed. Use historical live evidence within its verified scope after checking that the feature remains compatible on the release candidate. Treat upstream snapshots as source comparisons and use minimum versions only with a confirmed feature-specific requirement. Keep the evidence trail in the project records.
