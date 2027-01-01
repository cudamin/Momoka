---
name: "momoka-upstream-sync"
description: "自动查询 MoviePilot、Emby、Jellyfin、飞牛影视、飞牛音乐和 Plex 的最新版本与更新内容，按项目范围边界输出筛选清单，对边界模糊项停下来询问用户，再执行 Momoka 适配、测试与基线更新；也用于对任一上游的现有功能面按目标版本源码做深度差分对齐（查漏补缺）。用于检查上游媒体服务新版本、排查新版兼容问题、制定或执行上游版本适配时使用。"
---

# Momoka 上游版本查询、筛选与适配

先读 [项目规则](../../../CLAUDE.md) 和 [六大服务筛选边界与取证规则](references/service-rules.md)。本技能维护 [基线版本表](references/baseline.json)，所有查询、筛选、实机抓包与适配都必须遵守以下硬性边界：

- **MoviePilot**：只适配 Momoka 当前已有功能及其子功能；当前项目未添加进去的大型独立功能一律默认不添加。
- **Emby / Jellyfin / 飞牛影视 / Plex**：维护已接入的手动选码率、HLS 播放与会话回收。自动自适应、后台转换与硬件管理仍排除。
- **飞牛音乐**：只保证正常使用（兼容性与破坏性变更修复），暂不新增功能。
- **执行节奏**：**先输出筛选清单**，明确标出纳入、排除和待确认项；遇到边界模糊的改动（`needs_user_decision`）**必须停下来问用户**，不自行拍板。

## Baseline

当前 6 个服务的已适配版本记录在 [references/baseline.json](references/baseline.json)。对应协议细节与支持文档按服务查阅：

- MoviePilot：[momoka-moviepilot](../momoka-moviepilot/SKILL.md) / [MoviePilot订阅](../../../docs/MoviePilot订阅.md)
- Emby：[momoka-emby-api](../momoka-emby-api/SKILL.md)
- Jellyfin：[momoka-jellyfin-api](../momoka-jellyfin-api/SKILL.md) / [Jellyfin支持](../../../docs/Jellyfin支持.md)
- 飞牛影视：[momoka-fnnas-media-api](../momoka-fnnas-media-api/SKILL.md) / [飞牛影视](../../../docs/飞牛影视.md)
- 飞牛音乐：[momoka-fnnas-media-api](../momoka-fnnas-media-api/SKILL.md) / [飞牛音乐协议](../../../docs/飞牛音乐协议.md)
- Plex：[momoka-plex-api](../momoka-plex-api/SKILL.md) / [Plex支持](../../../docs/Plex支持.md)

## Doctor

每次执行前先跑只读预检，确认基线文件完整、引用文档存在且查询通道可用（GitHub 优先 `gh` CLI，自动回退 Releases Atom；Plex 走官方下载接口）：

```powershell
py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py doctor
```

预检失败时先修复基线或环境问题，再继续查询。

## Check & Screen

查询全部 6 个服务（或用 `--service` 指定单个/多个服务），生成结构化 `report.json` 与可读的 `screening-checklist.md`：

```powershell
py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py check
```

按需只查指定服务（可选值：`moviepilot`、`emby`、`jellyfin`、`fnnas-media`、`fnnas-music`、`plex`）：

```powershell
py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py check --service moviepilot emby
```

拿到 `screening-checklist.md` 后，**不要直接改代码**，先按以下步骤向用户输出筛选清单：

1. 核对每个服务的「当前基线 → 最新正式版」及中间所有未适配版本的更新条目。
2. 对照 [筛选边界](references/service-rules.md) 复核脚本预分类：
   - 明确兼容修复 / 已有功能子功能 → `in_scope`
   - 超出当前手动选码率范围的转码新功能（Emby/Jellyfin/飞牛影视/Plex）→ `excluded_transcoding`
   - 飞牛音乐新功能 / MoviePilot 未接入的大型独立功能 → `excluded_no_new_features`
   - 边界模糊项 → `needs_user_decision`
   - 公开日志缺接口细节（尤其飞牛影视/飞牛音乐）→ `needs_live_capture`
3. 把筛选清单呈现给用户；**只要存在 `needs_user_decision` 或需要用户提供实机地址/抓包授权，就停下来等待确认**。

## Deep Alignment（任一上游的深度对齐与查漏补缺）

除了「看版本更新日志」式的适配，本技能也覆盖对**某一个上游某一块现有功能面**（例如某家的媒体库控件、某个详情面板或某类列表）做全量差分审计与查漏补缺。**流程适用于全部 6 个上游**（MoviePilot / Emby / Jellyfin / 飞牛影视 / 飞牛音乐 / Plex），不依赖某一家专有路径；不扩大用户点名的范围，不改其它后端的既有产品行为，UI 层不判断服务器产品名（统一走能力视图）。

1. **先只读差分审计，不急着改代码**：以目标版本上游官方前端源码（如 Emby `dashboard-ui`、Jellyfin web、飞牛实机 JS 产物、MoviePilot 仓库 tag 源码）、该版本 OpenAPI/接口规格和实服只读探针为唯一真源，逐项对表并记下版本号、文件路径与符号；禁止拿截图猜、禁止拿另一家上游文档代替。产出「已对齐 / 隐性偏差 / 缺失功能 / 有意差异」四类差分清单。
2. **实验先行、划清决策边界**：能用原型或实测决定的工程/交互选择（控件放哪、宽窄窗、键盘焦点、持久化迁移、跨后端隔离成本）先做最小实验再给推荐；不能靠实验决定的产品取舍或偏好停下来列成选项交用户拍板，确认前不写业务代码。
3. **按仓库规则分步实现并收口**：每处改动对应到已核对的源码符号与规格参数，补线缆级与模拟用户流程测试及跨后端零回归，更新 `docs/后端能力矩阵.md` 与对应协议技能，用质量闸门、核心单测、匿名实窗探针截图/回执和（如有授权的）实服只读一致性对照交付。

完整步骤、矩阵模板、各上游真源入口与隐性偏差核对清单见 [深度对齐审计流程](references/alignment-audit.md)。最近一次完整示例：`work/emby-4.10.3.0-audit/Emby-4.10.3.0-媒体库控件差分审计.md`。

## Capture (飞牛实机抓包)

飞牛影视与飞牛音乐没有公开 GitHub Release API。需要核对新版时：

1. 先按 [安全与凭据](../../../docs/rules/安全与凭据.md) 向用户确认实机地址和只读/抓包授权。
2. 可先用临时参数做只读匿名版本与静态 JS 产物探测（地址仅在内存使用，报告自动脱敏）：

```powershell
py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py check --service fnnas-media fnnas-music --fnnas-media-url "<用户提供的地址>" --fnnas-music-url "<用户提供的地址>"
```

3. 若发现版本或 JS 哈希变化，按 [飞牛实机抓包流程](references/service-rules.md#5-飞牛影视与飞牛音乐实机抓包与前端产物核对流程) 直接实机抓包并比对新版官方前端 JS，提取准确的路由、签名、字段与错误码变化；**严禁靠猜测改写协议，严禁将私网 IP、账号、Cookie 或 token 写入仓库**。

## Adapt

对确认纳入本轮的 `in_scope` 变更，按 Momoka 项目规范逐服务适配：

1. 先读对应服务的协议技能、参考文档与专题规则（C# / XAML 读 [架构与代码规范](../../../docs/rules/架构与代码规范.md)，认证/令牌/日志读 [安全与凭据](../../../docs/rules/安全与凭据.md)）。
2. MoviePilot 变动优先按对应 tag/提交核对官方后端与前端源码；Emby/Jellyfin 变动优先核对 OpenAPI 规格；飞牛变动核对实机抓包与官方前端 JS；Plex 保持离线协议证据与未实测边界清晰。
3. 每个逻辑变更随同补充匿名夹具与单元测试（遵循 [每次修改的测试与交付](../../../CLAUDE.md#每次修改的测试与交付)），同步更新对应的协议技能文档与对外支持文档。

## Evidence & Baseline Update

查询与筛选产物默认写入 `.gitignore` 忽略的 `artifacts/upstream-sync/<时间戳>/`（包含 `report.json` 与 `screening-checklist.md`）。

1. 报告与文档更新后，执行凭据脱敏检查：

```powershell
py tools/check-report-credentials.py --file artifacts/upstream-sync/<时间戳>/screening-checklist.md
```

2. 对应服务的代码适配与测试全部通过后，更新 [baseline.json](references/baseline.json)：

```powershell
py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py update-baseline --service moviepilot --version v3.3.6 --upstream-ref "tag v3.3.6" --notes "完成本轮已确认子功能适配"
```

3. 清理临时抓包文件与无关临时目录，保留本次验收证据路径并在交付回复中逐项写明：查到的版本、纳入/排除/待确认清单、实测命令与结果、未覆盖或需实服补验项。

## Helpers

修改本技能脚本、规则或基线后，先运行离线单元测试（不联网、不启动应用），再跑仓库文档检查：

```powershell
py -B -X utf8 .claude/skills/momoka-upstream-sync/scripts/test_check_upstream.py -v
py tools/check-docs.py
py tools/check-agent-docs.py
```
