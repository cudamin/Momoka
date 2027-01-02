# 进展记录

当月（2027-01）的进行中与已交付记录保留在本文件；更早月份按月份分卷归档：

- [2026-08](docs/archive/progress/PROGRESS-2026-08.md)
- [2026-09](docs/archive/progress/PROGRESS-2026-09.md)
- [2026-10](docs/archive/progress/PROGRESS-2026-10.md)
- [2026-11](docs/archive/progress/PROGRESS-2026-11.md)
- [2026-12](docs/archive/progress/PROGRESS-2026-12.md)

## 2027-01-02 动态海报进入详情保留当前帧

修复树 `6d66/Momoka-detail-frame`，分支 `codex/detail-poster-frame`，产品基线 `c2c3dcb1`。已按授权将 `edf5c7b5` 快进合入本地 master，未推送或发版。只处理动态封面交接、离树释放和匿名验证。未访问真实账号、起播或改动视频与设置。默认关闭、帧时钟及单图 1 MiB 整轮缓存上限不变。

- [主屏复验](docs/封面关联动画.md#2027-01-02-主屏复验)列出画质取舍、对照图和逐轮数据。旧版 6 次落回静态首帧，修复件在两种开关状态各 2 次接住第 2 帧，原卡动画预算归零。首次只防静态图覆盖仍继续改写，加离树检查后仍多写一帧，最终在详情接收时停写。仅准备和取消不重置时钟。修复件 `pair6B` 在缩放阶段有一次实屏跳号，整轮失败。保留所有原件，不能据此宣称等画面稳定提速。
- 匿名回归先见 `offline-red-run.log` 163/165、`detach-red-run.log` 169/171、`connected-red-run.log` 与 `handoff-red-run.log` 各 255/256、`pending-red-run.log` 174/175。最后一项复现准备后才解出首帧的缓存卡片返回停播。补测异步覆盖、图源变更、换账号、旧卸载通知、取消和重新进屏。Release 运行 `dotnet run --project tests/Momoka.<专项名> -c Release --no-build --no-restore` 对应的图片到达 175、关联动画 256、页面契约 824、UI 动效 570、字幕取消 91、浏览展示 50、主测试定向 496、三项详情反射 93/11/38、架构 17，合计 2621 项通过，失败及跳过 0。命令和证据清单见本机 `artifacts/detail-frame/replay.md`。
- 日常批次检查。全仓 `tools/quality.ps1` 初次 10/14，修复字幕夹具、收窄当前进程 PATH 后 13/14，Release 构建 0 警告错误。剩余 8 个未改基线文件共 69 处格式问题，见 `whitespace-baseline.log`。后续修复了本次新增循环的格式问题，最终改动的 17 个 C# 文件格式检查退出 0，加载工作区有警告。架构及重复检查通过，31 段、0.15%。全仓质量未全绿。
- 使用 SDK 10.0.400，本树 `tools/publish.ps1 -NoArchive` 的普通件和另加 `-WithProbes` 的验证件均通过发布校验。每轮 `tools/probe-gate.ps1 -Exe <本树验证件> -Section <单个分区> -Strict -SingleScreen -NoCoalesce -CopyScreenshots`。完整档新开关关、开各跑 `motion-posters`，旧值为关。静态 `library-return` 首次截图等前台超时，激活本树匿名窗口后 2/2，`detail-layout` 4/4。探针的真实入口、失败记录、构建标识和脱敏截图均留本机。未重测键盘 P95、逐次呈现、GPU 队列或进程成本。
- 临时诊断版在 1106 DIP 各采 12 秒，旧版 `watchOldB` 复现应用提交 4、5、6 而实屏从 4 到 6，另有开头控件焦点及详情失败。修复版 `watchNewB` 通过并接住第 3 帧。跳号发生在详情导航前，属于旧版也有的持续播放风险，仍需另查呈现链。没有合入诊断代码或放宽断言。
- 主树 `artifacts/detail-frame/` 已归档 24,275 份文件，逐份比对 SHA-256，从归档复算通过，见 `archive-sha256.json`、`check-archive.log`。普通件在 `builds/publish/win-x64/`，另一份验证件在 `builds/candidates/frame5/probe-publish/win-x64/`。修复树用 `tools/promote-publish.ps1` 切换已验候选，创建并回读临时快捷方式。合并后 `tools/remove-worktree.ps1` 已清理本次快捷方式、工作树和分支，见 `cleanup.log`。未改主快捷方式。合并前后另有 9 个工具文件，核对内容未变。

## 2027-01-02 六张动态海报 GPU 加速复测

- 工作树 `6d66/Momoka`，分支 `codex/poster-gpu-study`，产品基线 `ca9351bd`。专项测试提交 `2a92812e`、`92fd6502`。仅保留测试和文档。已按用户确认将三项提交快进合入本地 master（`c65c0a0e`），`src` 相对基线无差异，未推送、未发布。
- [动态海报加速实测](docs/动态海报加速实测.md)列出前台判定、配对差、排除记录、复跑命令和截图位置。六对有效 A/B 的进程 CPU 时间每秒节省中位数为 63.48 毫秒，工作集增加 32.95 MiB。B/C 只有一对有效，A/C 无有效对。预约分配和祖先可见性两个原型均已撤回，保留默认关闭。
- 专项 160/160 通过。完整档实屏观测 12 次均未通过整轮检查，四次进入详情落地都显示静态首帧。输入采样有缺口，未验证应用实际呈现 P95 和同组前台 GPU 净差。匿名原件与系统跟踪已归档到主树 `artifacts/poster/`，仅留本机。核对四份构建、原始读数和七个反例通过，见 `check-archive.log`。旧树清理工具移入暂存目录时被 Windows 拒绝访问，旧树与分支待清理，见 `cleanup-retry.log`。

## 2027-01-02 产品代码减半实验

独立工作树 788a/Momoka，分支 `codex/halve-momoka-jan`，从 `bc3fea04` 开始。按用户要求在第 35 轮停止，`76bdfca2` 已合入本地 master，未推送、未发布。产品有效行从 203,003 降至 201,987，净减 1,016 行。计量、实测、归档与未通过检查见[产品精简实验](docs/产品精简实验.md)。原版主屏全量 301/316，分支只有分区证据，合并未做整合验收。

## 2027-01-01 Momoka 0.4.8 正式版

[Momoka 0.4.8](https://github.com/cudamin/Momoka/releases/tag/v0.4.8) 已发布为 GitHub 最新正式版，标签 `v0.4.8` 对应提交 `7a082a1246c46b203b2dabac558ac2ecc7fd58be`。**完整界面验收未通过。**

以下三个发行附件均已上传并核对。未签名的微软商店 MSIX 已生成，未提交商店。

| 附件 | SHA-256 |
| --- | --- |
| `Momoka-0.4.8-win-x64.zip` | `913ca1309b4950b560e566b2e3c3383e26c3b3d10fd7d918f04fefbc24a022a9` |
| `Momoka_windows-x64_0.4.8.exe` | `bf50f9d3d64abb594cc432fd87a53a7f1621d512304edfd6bafb87689ed73e6c` |
| `SHA256SUMS.txt` | `7aa8f3dc53baf05ce4e82f275a688f6924ad4a1e0f12adf9fbc702af990a9dd3` |

## 2027-01-01 产品精简实验基线

独立工作树 6080/Momoka，分支 `codex/momoka-reduction-6080`，从 `7a082a12` 开始，基线记录时尚未合并或推送。统计入口见 [开发与验证](docs/开发与验证.md#复算源代码行数)，提交 `0515fe26`。基线主测试 6679 项全过，原版主屏详情分区两轮均在截图等待前台时超时，原始记录归档于本地 `evidence-6080-685e9b1a/artifacts.zip` 内的 `artifacts/probes/reduction-base-detail` 和 `reduction-base-detail2`。

分支截至 `685e9b1a` 的 10 个提交已合入本地 `master`，未推送。部分主屏截图曾因等待前台超时而失败，本次仅合并，未复验界面。
