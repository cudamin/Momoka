---
name: "momoka-danmaku"
description: "Use when developing, reviewing or troubleshooting Momoka danmaku (弹幕) from DandanPlay (弹弹play), self-hosted huangxd-/danmu_api, or both: source selection, authentication, matching, aggregation, settings, rendering and sending. Covers Core/Danmaku, DandanPlayClient*, DanmuApiEndpoint, DanmakuSourceRules, DanmakuMatchRules, DanmakuSettings, SettingsViewModel.Danmaku, PlayerViewModel.Danmaku*, momoka_danmaku.lua, uosc DanmakuInput and the separate official-site repository's worker credentials. General subtitle styling belongs to momoka-subtitles; playback pipeline and backend lifetimes belong to momoka-playback."
metadata: {agent_created: true}
---

# Momoka — 弹幕来源与播放

规则归 [CLAUDE.md](../../../CLAUDE.md)，命令以 [开发与验证](../../../docs/开发与验证.md) 为准。功能说明见 [弹幕与快捷键](../../../docs/弹幕与快捷键.md)。本技能统一负责弹弹play、用户自部署的 `danmu_api`、客户端聚合、弹幕设置、独立 OSD 与发送链路；播放后端和管线生命周期归 [momoka-playback](../momoka-playback/SKILL.md)，字幕归 [momoka-subtitles](../momoka-subtitles/SKILL.md)，界面显隐通则归 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)。

## 先确定来源和证据

1. 先查 `DanmakuSettings.Source`、`DanmakuSourceRules` 和本次操作的具体来源。`Both` 是选择模式，每次 HTTP 请求仍只属于一个 `DanmakuSource`；两源的 `episodeId` 可以重号。
2. 按问题读取 [弹弹play 协议](references/protocol.md)、[内置凭据端点](references/credential-endpoint.md) 或 [danmu_api 协议与上游核对](references/danmu-api.md)。后者记录已读上游提交和真实路由，不把 README 的兼容宣称当作 Momoka 已实现的能力。
3. 以当前源码和测试确认本地行为。上游更新时核对受影响路由、鉴权、响应与缓存；服务在线、共享额度和部署参数必须分别核实，源码不证明真实服务可用。

| 边界 | 弹弹play | danmu_api |
| --- | --- | --- |
| 服务地址 | 固定官方 `api.dandanplay.net` | 用户部署的根地址，可含反向代理前缀；Momoka 不提供公共服务 |
| 鉴权 | Momoka 内置应用凭据，三个签名头 | 仅接入允许无令牌请求的部署；旧令牌未清除时不可用 |
| 自动匹配 | TMDB 编号优先，回退标题与集号搜索，再判断唯一 | `POST /api/v2/match`，正文只有 `fileName` |
| 手动搜索 | 一次选择这个来源 | 一次选择这个来源 |
| 弹幕读取 | v2 JSON；可包含关联弹幕 | 兼容的 v2 JSON；不启用弹弹play 的关联选项 |
| 发送 | 只写本应用的 `/app` 私有库 | 当前产品没有发送路径 |
| 重定向 | 搜索和发送拒绝；读取仅允许官方 HTTPS 子域 | 搜索、读取、match 全部拒绝 |

`DandanPlayClient` 这个现有类名承载两源传输。技能改名不要求改类名，也不意味着增加用户 OAuth、主弹幕库写入、文件哈希识别、上游管理或本地弹幕上传能力。

## 代码入口

| 位置 | 职责 |
| --- | --- |
| `src/Momoka.Core/Danmaku/DandanPlayClient.cs` | 按来源连接、标题与 TMDB 编号搜索、读取、鉴权、重定向、限长、缓存和关闭时排空请求 |
| `src/Momoka.Core/Danmaku/DandanPlayClient.Match.cs` / `DandanPlayClient.Send.cs` | danmu_api 自动匹配 / 弹弹play私有库发送 |
| `src/Momoka.Core/Danmaku/DanmuApiEndpoint.cs`、`src/Momoka.Core/Configuration/DanmakuSettings.cs` | 自部署地址、旧密文的本机兼容与清除 |
| `src/Momoka.Core/Danmaku/DanmakuSourceRules.cs` / `DanmakuSource.cs` | 模式、来源身份、本地可用性、手动来源与发送能力 |
| `src/Momoka.Core/Danmaku/DandanPlayMatching.cs` / `DanmakuMatchRules.cs` | 官方 TMDB 编号与唯一标题匹配 / 自部署文件名与返回集号校验 |
| `src/Momoka.Core/Danmaku/DanmakuComment.cs` | 两源共用解析、排序合并、屏蔽与去重 |
| `src/Momoka.Core/Danmaku/DanmakuAirDate.cs` | danmu_api 首播日期筛选：完整日期／年份解析与 `startDate` 核对 |
| `src/Momoka.Core/Danmaku/DanmakuMatchStore.cs` | 手动匹配的本机缓存、媒体键、来源身份与覆盖／清除 |
| `src/Momoka.Core/Danmaku/DanmakuHeat.cs` | 进度条热力：按秒聚合、按轨道宽度切桶、95 分位开方归一化与悬停 5 秒计数 |
| `src/Momoka.Core/Danmaku/DandanPlayBuiltIn.cs` / `DandanPlayBuiltInCredentialSource.cs` / `IDandanPlayCredentialSource.cs` | 内置端点参数、解密、刷新、缓存与离线凭据替换点 |
| `src/Momoka.Core/Configuration/DanmakuSettings.cs` / `SettingsPreferences.cs` | 当前默认值、归一化、外观恢复与连接备份边界 |
| `src/Momoka.Shell/ViewModels/SettingsViewModel.Danmaku.cs` | 四张卡、原地更新与显隐恢复 |
| `src/Momoka.Shell/ViewModels/PlayerViewModel.Danmaku.cs` / `PlayerViewModel.DanmakuSend.cs` | 匹配、加载、聚合、播放身份、脚本传输与发送状态 |
| `src/Momoka.Shell/Views/PlayerPage.Danmaku.cs`、`src/Momoka.Shell/Views/DanmakuPanel.xaml` | 集成播放页的弹幕入口和面板 |
| `src/Momoka.Shell/ViewModels/PlayerViewModel.DanmakuPanel.cs`、`assets/mpv-ui/scripts/uosc/elements/DanmakuPanel.lua` | 独占视频内菜单、外观白名单、搜索快照与消息归属 |
| `src/Momoka.Core/Mpv/MpvDanmaku.cs`、`assets/mpv-ui/scripts/momoka_danmaku.lua` | 内置两条管线共用消息契约与独立 OSD |
| `assets/mpv-ui/scripts/uosc/elements/DanmakuInput.lua`、`assets/mpv-ui/scripts/uosc/main.lua` | 独占输入栏与注册；升级 uosc 时保留补丁 |
| `tests/Momoka.Tests/DanmakuTests.cs`、`src/Momoka.Shell/ShellNavigationProbe.Danmaku.cs` | 离线协议、设置与聚合测试；Shell 设置/面板/发送探针 |
| 官网仓库 `cudamin/Mmoka-web-cloudflare-` 的 `worker/credential.js`、`worker/index.js`、`functions/api/danmaku/credential.js` | 凭据加密与 Workers／Pages 路由；本仓库不保留 `website/`，线上部署另行核对 |

## 匹配、加载与聚合

- 自动入口共用 `DanmakuMatchRules.CanAutoMatch`：电影，或第 1 季及以后且集号为正的单集；第 0 季（特别篇）和其他类型不发自动请求，保留手动选择。
- 弹弹play 优先按 TMDB 编号搜索：电影取条目自身的 `ProviderIds`（`MovieTmdb`），单集取所属剧的编号（`SeriesTmdb`；`DanmakuSeriesFactsAsync` 从当前父条目或 `Browse,ProviderIds` 读取），搜索带 `tmdbId`/`tmdbIdType` 与集号，`UniqueTmdbMatch` 接受译名不同但唯一、季标记一致的作品，并按 `AnimeId` 归并同一作品的平台行（缺失编号才退回完整标题），避免《工作细胞》与《工作细胞!!》被去标点归一化合并。浏览、队列和播放记录入口的电影条目、以及没有编号的同源父剧条目，会按 id 回读一次（电影 `ProviderIds,ProductionYear`，父剧 `Browse,ProviderIds`）补齐编号、年份与剧名；只有 Emby／Jellyfin／Plex 有 TMDB 编号可读，飞牛不白读，回读失败仍按标题搜索。没有编号、编号通道无结果/出错/不唯一时，再按元数据标题搜索：`SeriesName` 优先，Unicode 归一化后只比较字母数字、忽略大小写；`UniqueMatch` 只收唯一结果，`HasMore`、本地截断和多个候选都不能证明唯一。两条通道都按候选标题里的季标记（第二季／第2季／Season 2／2nd Season／S3，含 `(Season 2)`、`[S2]` 括号形式）与当前 `ParentIndexNumber` 核对；裸标题只认第一季，季标记缺失或对不上就留给手动选择。单字片名仍可走 TMDB 编号通道和 danmu_api 文件名匹配，但不发弹弹play 标题搜索。编号通道因限流、鉴权、超时或网络失败而报错时，不再接着发标题搜索（同一服务不会因换查询方式恢复，只会多耗一次额度或等待）；只有其它错误才换标题通道。
- danmu_api 使用 `DanmakuMatchRules.MatchFileName` 拼出 `标题 (年份) S02E06`，电影省略季集号。单集优先用所属剧首播年，取不到才退回本集年份；单集缺 `SeriesName`（飞牛详情只给集名）时由 `MatchTitle` 借用 `DanmakuSeriesFactsAsync` 返回的所属剧名，零弹幕兜底的搜索标题同样如此。换片先提交父条目和来源再启动匹配，仅对同一账号身份且 `SeriesId` 一致的剧条目复用年份。`DanmakuSeriesFactsAsync` 可能只读媒体服务器取得剧年份与 TMDB 编号；不会下载视频来算哈希。`MatchAsync` 只取有效的 `matches[0]`，再由 `Accepts` 拒绝明确集号冲突（第 N 集/话、EP/P、`S01E05` 等形式）；结果未写集号时不据此拒绝，也不能宣称已验证集号一致。续季的季号由文件名携带，客户端不另行核对自动匹配结果标题的季标记。零弹幕兜底 `SameWork` 先核对候选的显式季标记，再清理括号标签；裸标题只对应第 1 季，续季若候选无季标记则须匹配季条目的正式标题。候选年份不早于剧首播年、不晚于当前集播出年；电影按自身 `ProductionYear` 核对。
- `Both` 自动流程依次匹配两源，再由 `LoadSourcesAsync` 依次读取成功匹配的选择。任一源有匹配就继续；另一源的匹配错误目前不会带入加载后的状态。读取阶段一源失败时保留成功来源，并显示读取失败警告。播放中把单来源改成合并来源且自动匹配开启时，保留已经选好的来源，只为新加入的一边补一次匹配；改回单来源只重载保留来源，不补匹配被移除的一边。
- 自动匹配没有选出任何来源时（含特别篇／集号缺失而跳过），开启「显示弹幕」的用户会收到一次提示：集成播放页走外壳通知条，独占窗口用视频内 OSD；关闭显示只写 `danmaku` 分类日志。日志逐通道记录模式、条目与搜索片名、季集、TMDB、弹弹play 编号通道／片名通道与 danmu_api 的结果或错误、保留选择数；编号通道失败后回退片名仍无结果时两段原因都保留，提示只概括主要原因。
- 成功返回空 `comments` 也算已加载，记录为零条；全部读取失败才保持未加载。弹弹play成功但零条仍可建立发送目标。danmu_api 自动匹配的零条兜底沿用成功加载的播放、连接、搜索与加载身份；换片、换连接或手动操作作废旧兜底。合并模式兜底合并结果时保留弹弹play 选择（零条也保留发送目标），两边都零条时状态文案说明两个来源；兜底直接复用自动匹配已取得的所属剧事实，不再重复读取媒体服务器。
- **面板分栏搜索、按行加载。** `AvailableSources` 列出模式包含且本地配置有效的来源；面板按栏调用 `SearchDanmakuSourcesAsync(only: [pane.Source])`，每栏有自己的输入、按钮、结果集与请求代次，`DanmakuSearchHit` 让每行带上所属来源，`LoadDanmakuAsync` 只按选中行的来源加载并替换原加载结果。官方面板通过 `MatchModeBox` 在片名匹配与 TMDB ID 匹配中二选一：片名模式仅按输入标题；编号模式只用显式编号与集数，作品类型跟随正在播放的条目（电影取电影，剧集取剧集），不再另设类型选择框；季与集数随条目类型显隐，电影不显示也不发送，剧集在官方栏显示集数、danmu_api 栏显示季与集数。空或非法编号提示后零请求，不自动改用标题。已有的电影自身编号或同源同剧父条目编号可预填；切换保留草稿并废弃在途结果。合并模式把两个来源做成两个分区：各有自己的片名、集数、搜索按钮和结果栏（danmu_api 另有季与首播日期），两栏互不等待、互不覆盖，选中行按所属来源加载；点哪边只查哪边。danmu_api 隐藏匹配方式与 TMDB 输入，按作品名称和集数，可填季与首播日期：季交给 `/search/anime` 筛选，首播日期按 `startDate` 本地过滤，支持 `YYYY-MM-DD` 或年份；打开面板时从当前电影的首播日期或单集所属剧的首播日期自动填入，之后可改、可清空；结果行显示季号与首播日期。不能把手动选择描述成逐次累加两源，也不能说合并模式仍要用户先挑一个来源。
- **手动匹配持久化。** 仅手动选择并在 `LoadDanmakuAsync` 成功读取后写入 `DanmakuMatchStore`；自动匹配和零条兜底不写。媒体键由媒体服务器身份 + 电影 TMDB（无编号退回条目 id）或剧 id + 季 + 集组成，所以换文件、换版本后同一集仍能对上；danmu_api 记录还绑定规范化的服务根地址，弹弹play 固定为官方身份。下一次播放先查这份缓存，命中且来源模式包含、连接可用时直接 `LoadSourcesAsync`，不再自动匹配或搜索；地址变更、来源被排除时保留记录但不复用，库读取失败则删除记录并在自动匹配开启时回退。手动重选失败不覆盖上一次可用记录。
- 独占 uosc 的 `momoka-danmaku-menu open` 经驻留 VM 下发 `momoka-danmaku-panel-state`，在视频内复用章节菜单和输入控件。`momoka-danmaku-panel` 只回传白名单设置、搜索草稿或结果快照索引；宿主检查面板上下文、播放与连接代次，Lua 用文件 `serial` 拒绝迟到打开。改变字段或匹配方式走 `cancelSearch`；TMDB 模式显式传 `matchMode`，空或非法编号零请求。关闭、换片及连接失效后旧操作不得写入；右键删除顶层“弹幕设置…”行，保留“播放设置 → 弹幕”全局配置入口。控件流程由 `tools/test-uosc.py`、宿主桥接由 `Momoka.DanmakuPanelTests` 覆盖，真实独占实窗像素另验。
- `DanmakuComments.Combine` 按时间排序，先取最终最多 40,000 条；它不去重。随后 `Filter` 根据类型、颜色、屏蔽词和 `Deduplicate` 过滤；开启去重时相同文本忽略大小写、距上次保留项严格小于 10 秒才丢弃。
- 保留来源身份贯穿请求、缓存、选择、数量与发送目标。不要用一个裸 `episodeId` 代替两源选择，也不要把 danmu_api 服务端自己的多平台聚合等同于 Momoka 的 `Both`。

- 自动流程取得的有效父剧名须贯穿 `UniqueMatch`、`Alternatives` 和 `SameWork`，不只用于生成查询；不要回填共享媒体条目来修补匹配。自部署零条兜底在清理括号标签前核对显式季标记；季条目正式标题可接受无季标记的续季候选，但候选显式写出错误季号时必须拒绝。

## 连接、凭据与缓存

- 公开搜索入口的活动登记覆盖 `/search/episodes` 和 `/search/anime` 两阶段及结果处理，第二阶段继承关闭令牌；每次 HTTP 仍分别使用现有 30 秒预算。内置凭据端点的 429、401/403、网络／读取失败和超时分别映射限流、鉴权、网络和超时，自动匹配不再因此换标题重试；未过期缓存回退保留。

- `IsSourceReady` / `IsAvailable` 核对本地配置。danmu_api 要求地址合法且无旧令牌。`Both` 在该来源不可用时仍可使用弹弹play。搜索、匹配和读取都在 `ResolveAsync` 再检查，拒绝读取旧缓存或发请求。
- 弹弹play只使用内置凭据。内置密文下发和 DPAPI 缓存不提供应用密钥的保密保证，额度由所有内置用户共享。
- `DanmuApiEndpoint` 保留根地址前缀。旧令牌密文只保留在本机，用于判断是否需要提示清除。实际支持范围见[自部署来源](references/danmu-api.md#地址与鉴权)。
- 两源 GET 共用每次 30 秒排队与读取预算、32 MiB 响应上限、两小时缓存和最多 16 份 JSON。缓存文件名用哈希，官方按应用与凭据身份隔离，自部署按无令牌地址隔离。失败不缓存，`MatchAsync` 的 POST 不走 GET 缓存。
- `DandanPlayException.Kind` 区分 `RateLimited`、`AuthFailed`、`Timeout`、`Network` 与 `Other`：HTTP 429 归限流，401/403 归鉴权，超时归 `Timeout`，连接／读取失败归 `Network`。自动匹配只在 `Other` 时换标题通道；发送已派发后的超时或断连仍按“结果未确认”处理，不因分类变成可安全重试。
- 只有官方 GET 的 401/403 会使内置凭据失效并换一份重试一次。danmu_api 鉴权失败提示仅支持允许无令牌访问的部署。发送不自动重试。错误正文和未知鉴权头不回显。
- 修改客户端关闭流程时，保持 `ShutdownAsync` 停止接收、取消并等待所有活动操作退出后再释放 HTTP 和请求闸门，包含缓存解析和已被新请求替代的旧操作。

## 设置、渲染与发送

- 分类 `弹幕` 下是四张卡：`弹幕`、`来源与聚合`、`显示与外观`、`类型与屏蔽`。以当前 `DanmakuSettings` 读取默认值；本次核对值为 `Enabled=false`、`Source=Both`、`ShowInput=false`，不要沿用早期“默认单源、输入栏开启”的说明。
- 内置后端关闭服务时保留启用行；danmu_api 地址无效时保留来源配置恢复入口。外部 mpv 隐藏整个弹幕分类、播放入口和快捷键，切回恢复偏好。稳定卡片按标题 `UpdateRows`，空卡完整收起；使用 `DanmakuCards` / `DanmakuRows`，不要 `Single(Category == "弹幕")`。
- `WithRelated` 及其设置只属于弹弹play，Shell 向 danmu_api 传 `false`。纯 danmu_api 隐藏输入栏和发送相关设置；`CanSend(mode)` 仅表示模式包含弹弹play。真正发送还要求正在播放、显示和输入栏开启、读取已成功，且 `_danmakuEpisode` 指向已加载的弹弹play库。Both 仅加载 danmu_api 时不能发送。
- 发送提示在 Both 下写“发到弹弹play”；只写 `/api/v2/comment/{episodeId}/app` 本应用私有库。必须同时有 `success=true`、`errorCode=0`、`cid>0` 才确认成功；未确认结果可能已经送达。请求派发后清两种关联 GET 缓存，成功只追加本地评论，不额外读取。
- `Enabled`、`Source`、自部署地址和旧令牌密文属于本机连接，不导出、不被偏好恢复覆盖。仅有旧令牌时显示清除按钮，保存成功才恢复来源。`RestoreAppearance` 保留连接、匹配、显示开关、类型与屏蔽列表。
- 分类名和设置跳转是跨文件契约：修改时一起核对 `CardCategories`、`SettingsCategoryGlyphConverter`、`PlayerSettingsLinks`、探针与 `MpvUiTests`；跳转令牌保持 `danmaku`，服务名“弹弹play”不等于分类名。
- 两源都解析 `p/m`：模式只接受 1/4/5，时间 0–86400 秒且有限，颜色 24 位，去控制字符、文本最多 300 字符。宿主过滤后按 `begin → chunk(128 条) → commit` 传给 Lua；文件序号与传输序号拒绝迟到数据。过滤使用 `DanmakuFilter.From` 拍下的设置快照，并在后台线程完成过滤与分块序列化，不阻塞 UI；分块 JSON 使用 `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`，中文按原字符下发，不改写成 `\uXXXX`。
- 进度条热力由 `DanmakuHeat` 从已加载弹幕本地算出，不受颜色、类型和屏蔽词影响，也不额外请求；快照在加载、发送、换片和时长变化时重建，集成页由 `PlayerPage.DanmakuHeat.cs` 画在滑杆之上、缓存之下，独占 uosc 不画。`ShowHeatmap` 默认开，随 `Show` 一起收起。
- Lua 只做时间轴、轨道和 ASS OSD，不联网、不读媒体或凭据；不占用主/次字幕轨。外观共用 `MpvDanmaku.RenderOptions`；智能防挡指本地防重叠，屏蔽词是本机列表，不承诺人像遮罩、平台账号同步或高级脚本弹幕。
- `Speed` 默认 1，缺字段与 `RestoreAppearance` 都回到 1；有效的已保存速度（如 0.6）仍保留。Lua 用 `mp.get_time()` 单调时钟在 `time-pos` 采样间插值，微小回退不硬重置，普通新采样逐步纠偏且不倒退，缺采样最多领先 250 ms。刷新优先 `display-fps`，其次 `estimated-display-fps`，无有效值回退 60 Hz，上限 480 Hz；按显示栅格的绝对截止时间重排，回调迟到跳过错过的旧帧、只画当前帧，绘制耗时不累积进下一拍。暂停、缓冲与 `core-idle` 冻结，seek、playback-restart 与换片重锚，同片外观重传和替换保留时钟。确定性 Lua 回归覆盖运动与生命周期；真实 timer 专项以合成媒体和 OSD 边界验证绝对截止与迟到跳过，不是 GPU 或实屏证据。
- 两条内置管线都把 `momoka_danmaku.lua` 并入 `scripts` 启动选项（独占模式与 uosc 目录用分号列表合并，集成模式只有弹幕脚本），在 `mpv_initialize` 与 `loadfile` 之前完成事件注册；运行期 `load-script` 是异步的，可能错过 `start-file`/`file-loaded` 而导致图层等不到文件序号，不再使用。`file-loaded` 与启动补发保证序号 ≥ 1；同窗换片保留上一文件序号，宿主丢弃没有前进的旧握手，重复 `ready` 只补可见性与输入态，不重推整库。小区域或大字号下至少保留一条滚动轨道，顶/底与滚动共用边缘行而不是清空滚动弹幕。
- 实际平滑度必须覆盖 OSD 合成：普通 audio 同步只在视频帧合成 OSD。滚动且非插值／SVP 会话临时申请 `display-vdrop`，异步绘制最多一笔在途并合并最新帧；隐藏／清空恢复原值，同值用户选择由宿主 `user-data/momoka-danmaku-cadence-blocked` 撤销恢复权。用户选择以 `cadence-pending` 保留恢复权，失败归还标记、成功交接；user-data 的 `yes/no` 字符串须显式解析。清除失败仅重试一次、后继帧优先，退出同步移除。Swap 在逐片参数写入前标记交接，新 start-file 在旧释放后清标记；SVP 用当前播放票据的 `preserveVideoSync`，不能只等滤镜出现才避让。名义和实测显示刷新率持续一秒偏离超过 25% 时恢复原模式、本片不再尝试。`run-presentation.py --output <全新目录>` 只作未附着 GPU 绘制诊断；`vo-passes/count` 是着色器计时样本环长度，不是累计合成帧数，禁止按其总和或差值报合成 Hz。报告保留原始 shader 数据，缺实际展示采样必须未验证并失败，媒体快放／慢放和 display-sync 失效不能通过。实际展示用 `tests/Momoka.DanmakuPerformanceTests/screen-capture.py`，按明确窗口的局部 ROI 及 `LastPresentTime`／`AccumulatedFrames` 检查运动与漏帧；集成、独占和哔哩哔哩当前网页在同屏、同刷新率、DPI、可视区和相近速度／密度下比较。历史 GPU 失败保留，假时钟、真实 Lua timer 和未附着 GPU 结果都不能替代实屏观感。
- 宿主负责发送校验、HTTP 与回执；`DanmakuInput` 只编辑草稿并回传消息。输入时播放快捷键让路，换片、换库及输入上下文变化隔离旧回执。临时隐藏保留恢复入口与偏好。升级 uosc 后检查 `main.lua` 仍实例化 `DanmakuInput`。

共用物理行时，防重叠按实际行等待其它类型的评论离开，同类型仍用原有追尾／固定占用规则；空间不足丢弃冲突项。同时间先排滚动弹幕，关闭防重叠或选择重叠密度仍允许重叠。测试使用不同文本，避免默认去重提前删掉碰撞输入；真实 libass 字形边界通过不等于实屏验收。

## 验证与维护

按 CLAUDE.md 选择改动对应检查；技能文字维护只检查内容、链接、命令和差异。产品逻辑改动先编译当前 Release 测试项目，再运行正式测试或 `danmaku-fixture` 参数；该参数属于测试程序，不是 Shell 开关。

```powershell
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-build -- danmaku-fixture
py tools/test-danmaku.py --output work/danmaku-lua-new
py tools/test-uosc.py --output work/uosc-new
```

- 内置凭据端点的 Worker 测试在官网仓库 `cudamin/Mmoka-web-cloudflare-` 的检出目录运行 `node --test tests/danmaku-credential.test.mjs`；本仓库不保留 `website/`，不在这里跑该测试。

- Lua 检查使用尚不存在的输出目录。协议测试用假 HTTP、固定凭据和临时缓存；真实发送会写入真实弹幕并消耗共享额度，按 CLAUDE.md 的授权边界执行。
- 统一验收设置、入口或发送 UI 时，用正式 Shell 的 `--probe-shell --probe-section settings,playback --screen 1` 核对报告和截图，另列真实服务、独占播放或外部 mpv 的覆盖边界。
- 改凭据信封时同步官网仓库的 `worker/credential.js`、客户端解析、该仓库 `tests/danmaku-credential.test.mjs` 和 `DanmakuTests` 跨语言向量；仓库文件与生产部署分别核对。
- 更新功能文档、PROGRESS、本技能和受影响参考，按 CLAUDE.md 提交。技能改名同步规则索引与 `tools/check-review-docs.py`；历史报告中的旧路径作为当时证据保留，用户级技能安装另行处理。
- 使用 [技能复核场景](references/validation.md) 检查两源边界和触发范围；人工走读不等于测得自动触发率。
