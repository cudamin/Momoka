# 进展记录

当月（2027-01）的进行中与已交付记录保留在本文件；更早月份按月份分卷归档：

- [2026-08](docs/archive/progress/PROGRESS-2026-08.md)
- [2026-09](docs/archive/progress/PROGRESS-2026-09.md)
- [2026-10](docs/archive/progress/PROGRESS-2026-10.md)
- [2026-11](docs/archive/progress/PROGRESS-2026-11.md)
- [2026-12](docs/archive/progress/PROGRESS-2026-12.md)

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
