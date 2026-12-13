---
name: "momoka-danmaku"
description: "Use when developing, reviewing or troubleshooting Momoka danmaku (弹幕) from DandanPlay (弹弹play), self-hosted huangxd-/danmu_api, or both: source selection, authentication, matching, aggregation, settings, rendering and sending. Covers the source boundaries, credential and redirect rules, measured libmpv/Lua pitfalls, and the official-site credential worker. General subtitle styling belongs to momoka-subtitles; playback pipeline and backend lifetimes belong to momoka-playback."
metadata: {agent_created: true}
---

# Momoka — 弹幕来源与播放

规则归 [CLAUDE.md](../../../CLAUDE.md)，命令以 [开发与验证](../../../docs/开发与验证.md) 为准。产品行为、隐私与网络边界见 [弹幕与快捷键](../../../docs/弹幕与快捷键.md) 与 [PRIVACY](../../../PRIVACY.md)。播放管线归 [momoka-playback](../momoka-playback/SKILL.md)，字幕归 [momoka-subtitles](../momoka-subtitles/SKILL.md)，界面显隐通则归 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)。

## 来源边界

| 边界 | 弹弹play | danmu_api |
| --- | --- | --- |
| 服务地址 | 固定官方 `api.dandanplay.net` | 用户部署的根地址，可含反向代理前缀；Momoka 不提供公共服务 |
| 鉴权 | Momoka 内置应用凭据，三个签名头 | 仅接入允许无令牌请求的部署；旧令牌未清除时不可用 |
| 自动匹配 | 先查 TMDB 或片名，单集可补查全剧目录并核对明确集号 | `POST /api/v2/match` 仅传 `fileName`，未命中或季集冲突时按作品搜索 |
| 手动搜索 | 一次选择这个来源 | 一次选择这个来源 |
| 弹幕读取 | v2 JSON；可包含关联弹幕 | 兼容的 v2 JSON；不启用弹弹play 的关联选项 |
| 发送 | 只写本应用的 `/app` 私有库 | 当前产品没有发送路径 |
| 重定向 | 搜索和发送拒绝；读取仅允许官方 HTTPS 子域 | 搜索、读取、match 全部拒绝 |

`Both` 是选择模式，每次 HTTP 请求仍只属于一个来源；两源的 `episodeId` 可以重号。保留来源身份贯穿请求、缓存、选择、数量与发送目标，不用裸 `episodeId` 代替两源选择，也不要把 danmu_api 服务端自己的多平台聚合等同于 Momoka 的 `Both`。

## 自动匹配的硬边界

- 官方单集常规搜索未确认且结果完整时，才可按剧编号或已知剧名读取全剧目录；目录候选须有明确集号（`S7 … Episode 55` 采用 `Episode 55`，`S02E07` 同时核对季与集）。
- danmu_api 的 `SameWork` 先核对显式季标记，再清理括号标签；候选年份优先取作品标题括号内的年份，缺少时取 `startDate` 的年份。季条目正式标题可确认未写季号的续季候选；候选显式写出错误季号时必须拒绝。
- 首播日期分年、月、日三格，默认留空；只有用户手输或点「自动填充」才参与筛选，`autofill` 只写入三格草稿、不自动搜索。
- 官方单源检索成功但没有匹配（含候选不唯一）只写日志，不弹通知；接口错误、结果过多或合并模式下来源失败仍提示。
- 成功读取空 `comments` 记为已加载零条；无可用弹幕时在面板保留原因，即使随后收到零条图层回执也能看到。

## 资料索引

- 协议、签名、重定向与缓存：[弹弹play 协议](references/protocol.md)。
- 内置凭据端点、信封与密钥轮换：[内置凭据端点](references/credential-endpoint.md)。
- 自部署地址、旧令牌与上游核对：[danmu_api](references/danmu-api.md)。
- 症状判据与复发坑：[踩坑记录](references/pitfalls.md)。
- 跑起来与取证：[验证配方](references/verification.md)。
- 技能复核场景：[复核场景](references/validation.md)。

## 安全与副作用边界

- 弹弹play 只使用内置凭据。内置密文下发和 DPAPI 缓存不提供应用密钥的保密保证，额度由所有内置用户共享。
- danmu_api 只接入服务原本允许的无令牌方式；要求路径令牌的部署保持未支持。根地址允许 HTTP／HTTPS、端口和反向代理路径前缀，拒绝账号信息、查询串和片段。旧令牌未清除时停止该来源请求，密文只留本机到用户主动清除；清除保存失败时保持阻断。不发送官方三签名头，搜索／读取／match 均禁止重定向。
- 内置凭据端点只下发应用凭据，不代理搜索、读取或发送；客户端 GET 不带查询内容。四项 Secret 任一缺失返回 503；AES key 随客户端分发，轮换要同步 Worker、客户端常量与测试向量。
- 发送只写本应用的 `/app` 私有库，且要求正在播放、显示与输入栏开启、已成功加载弹弹play库；`Both` 仅加载 danmu_api 时不能发送。必须同时 `success=true`、`errorCode=0`、`cid>0` 才确认成功。不跟随重定向、不自动重试；超时或读回执失败提示“结果未确认，可能已送达”。请求一旦发出，无论成功或不明都清该库的两种关联 GET 缓存。
- 官方 GET 的 401／403 才使内置凭据失效并换一份重试一次；发送 POST 不自动重发。错误正文与未知鉴权头不回显；失败不缓存。
- `Enabled`、`Source`、自部署地址与旧令牌密文属于本机连接，不导出、不被偏好恢复覆盖。
- Lua 只做时间轴、轨道与 ASS OSD，不联网、不读媒体或凭据，不占主／次字幕轨。

## 不可编码的渲染判断

- 两条内置管线把 `momoka_danmaku.lua` 并入 `mpv_initialize` 之前的 `scripts` 启动项；运行期 `load-script` 异步，可能错过 `start-file`／`file-loaded`，不要再用。同窗换片保留上一文件序号，丢弃没有前进的旧握手。
- 平滑度必须覆盖 OSD 合成：普通 audio 同步只在视频帧合成 OSD。滚动且非插值／SVP 会话临时申请 `display-vdrop`，异步绘制最多一笔在途并合并最新帧。隐藏／清空恢复原值，用户选择保留恢复权；清除失败只重试一次。名义与实测刷新率持续一秒偏离超过 25% 时恢复原模式、本片不再尝试。
- 实际展示用 `tests/Momoka.DanmakuPerformanceTests/screen-capture.py`，按明确窗口的局部 ROI 与 `LastPresentTime`／`AccumulatedFrames` 检查；`vo-passes/count` 是着色器计时样本环长度，不是累计合成帧数，禁止按其总和或差值报合成 Hz。假时钟、真实 Lua timer 与未附着 GPU 的结果不能替代实屏观感。
- 共用物理行时，防重叠按实际行等待其它类型评论离开，同类型仍用追尾／固定占用；空间不足丢弃冲突项。同时间先排滚动弹幕；测试用不同文本，避免默认去重提前删掉碰撞输入。`DanmakuInput` 只编辑草稿并把消息交回宿主，发送校验、HTTP 与回执都在宿主；升级 uosc 后核对 `main.lua` 仍实例化它。

## 验证与维护

按 CLAUDE.md 选择检查。**要跑什么、怎么起、证据落哪，读[验证配方](references/verification.md)**：它按离线与实窗两条通道给出入口与就绪判据。

- 只认本轮构建与本轮报告；`--no-build` 只对同一次构建有效。
- 实窗取证在 Windows 主屏跑；缺主屏记录、实际落在非主屏或宿主没完整退出都算这一轮失败。
- 内置凭据端点的 Worker 测试在官网仓库 `cudamin/Mmoka-web-cloudflare-` 的检出目录运行；本仓库不保留 `website/`。改凭据信封时同步该仓库、客户端解析与跨语言向量。
- 真实发送会写入真实弹幕并消耗共享额度；真实播放按 [播放验证三档](../../../docs/rules/验证与交付.md#播放相关改动的验证三档)的授权执行。
- 遇到“明明有这一集却没弹幕”“续季匹配到上一季”这类复发问题时，先读 [踩坑记录](references/pitfalls.md)；修完把新坑追加进去，不重写旧条目。
- 技能改名同步规则索引与 `tools/check-review-docs.py`；使用 [复核场景](references/validation.md) 检查两源边界与触发范围，人工走读不等于测得自动触发率。
