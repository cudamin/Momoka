---
name: "momoka-plex-api"
description: "Momoka 的 Plex 协议层：plex.tv 账号登录与服务器授权、地址归一、`X-Plex-Token` 边界、JSON 形状、分页与通知、媒体映射、播放上报与可选列表。Use when changing PlexEndpoint, PlexHttp, PlexClient, PlexMediaAdapter, PlexPlaybackSelection or PlexRealtimeProtocol, when diagnosing a Plex address, token, redirect, browse or playback problem, or when deciding which features Plex hides. Shared session and playback lifetimes belong to momoka-winui-shell and momoka-playback."
---

# Momoka — Plex 协议层

规则归 [CLAUDE.md](../../../CLAUDE.md)。本技能只记与 Plex Media Server 对话时容易误判的地方，不另立政策。

**没有一条在真实 Plex 服务器或真实 plex.tv 账号上核对过。** 测试套件用假传输，通过只证明 Momoka 对给定答案的行为，不证明服务一定这样回答。v2 账号登录另有 [官方静态证据清单](references/v2-login-official-evidence.json)，记录官方表单的裸对象响应用法与该桌面 UserModel 的字段类型。其余路由是 Momoka 当前的公开接口选择；只能说“协议级、离线验证”，不能说“在 Plex 上可用”。真实覆盖边界见 [Plex 支持](../../../docs/Plex支持.md)。

## 四处一碰就错

### 1. 服务器不校验账号密码，登录是两步

`POST https://plex.tv/api/v2/users/signin` 用账号密码换 **账号 token**；随后带 `X-Plex-Token` 请求 `GET {server}`，才证明这个账号被共享到**这台**服务器。只走第一步的登录看起来成功，随后每次浏览都 401——这种情况抛 `EmbyAuthenticationException`，不采用一个不能用的 token。密码放 JSON 正文，绝不放查询串；账号登录与条件性的 `nonAnonymousAccount` 资料读使用 `PlexHttp` 内的固定 `AccountAuthority`，调用方不能把它们指向别处，外部重定向仍拒绝。

**R-005 响应契约**：官方 v2 密码表单把 JSON 成功对象直接透传，其完成逻辑消费顶层 `id` 与 `authToken`；官方桌面 UserModel 声明整数 `id` 与字符串 `authToken`、`username`、`title`。只读一个裸账号对象，不把它的 token 与未证实的嵌套 `user` 身份拼接，也不拿 PMS 的 XML 字符串强转 helper 去读凭据。没有证据支持字符串账号 id、旧嵌套 signin 信封或 PIN/2FA 流程；URL、版本、哈希与精确标记偏移见 [证据清单](references/v2-login-official-evidence.json)。

Momoka 现有请求体是 JSON，官方表单用 jQuery form data。静态响应契约与假 HTTP 不能证明真实服务接受这个 Content-Type；JSON 正文被接受、真实登录、目标 PMS 权限、两步验证与 PIN/链接流程都明确保持未验证，不把这次响应解析修正扩大成猜想的传输兼容。

### 2. token 只在 `X-Plex-Token`，别处都不放

`PlexHttp` 把 token 作为请求头发送；`MediaServerHeaders.Create` 生成的上游头列表只由 `PlaybackHttpTransport` 附加。`PlexEndpoint` 从不构造带 token 的 URL。内置与外部后端只拿到匿名随机端口 loopback 能力地址，native `http-header-fields` 与 `http-proxy` 清空；带自己的 query、fragment 或 userinfo 的媒体地址被 `PlexPlaybackSelection.MediaUrl` 拒绝，不交给 mpv。

`GET /identity` 是唯一不要 token 的端点，所以用于自动产品探测；不要把它“简化”成 `GET /`，那需要 token，会把探测变成登录。

### 3. 数字与布尔常以字符串到达

Plex 的 JSON 是 XML 的渲染，`"viewCount": "0"`、`"default": "1"` 与真数字一样正常。适配层统一经 `Text` 读 `JsonNode.ToString()`，`Number`/`Integer`/`Flag` 都走它；用强类型 `JsonSerializer` 模型会在服务器换一种写法时坏掉。

同一形状规则也适用于信封：**服务器**的答案都包在 `MediaContainer` 里，`PlexClient.RootAsync` 负责解包；**账号服务**的 v2 成功响应是裸对象，测试夹具把它包进 `MediaContainer` 很容易换来空 `authToken` 和一个难查的失败。

### 4. 分页是头，条目数组按内容命名

Plex 用 `X-Plex-Container-Start` / `X-Plex-Container-Size` **头**分页，不是 query key；`PlexClient` 拥有分页机制，`PlexMediaAdapter.Query` 故意不产生这两个键。

容器的数组按内容命名：电影和单集是 `Metadata`，剧、季和媒体库分区是 `Directory`，部分单集列表是 `Video`。适配层三种都读；只读 `Metadata` 是经典错误——它会让剧集库静默变空。

媒体库分区不是媒体条目：分区把 `key` 赋给 `EmbyItem.Id`，`key` 缺失、null 或空白时抛 `InvalidDataException`，不返回可点击的空 ID 库；不要退回用 `ratingKey`，也不要把 `Item` 全局改成读 `key`——电影、剧、季仍用媒体的 `ratingKey`。

## 地址归一

显示地址必须能往返归一，不能把显式端口当成省略。反向代理、IPv6 与端口的具体边界见[传输与凭据](references/http-and-auth.md#地址归一)。

## 通知

Plex 用已确认服务器/代理基址下的 `/:/websockets/notifications`；头带 `X-Plex-Token` 与 `X-Plex-Client-Identifier`，不复制官方浏览器的查询串 token。连接后无需发订阅命令即可收通知。`PlexRealtimeProtocol` 解析事件，共享 `EmbyRealtimeConnection` 负责 socket 生命周期、拒绝重定向、最新身份重连与 1/2/4/8/16/30 秒退避。

- `NotificationContainer.type=timeline`：只考虑 `identifier=com.plexapp.plugins.library`、正 `itemID/sectionID` 且 state 为整数 0/5/9 的 `TimelineEntry`。State 5 是元数据处理完成，不是新入库完成的证据。
- `type=status`：`StatusNotification.notificationName=LIBRARY_UPDATE` 也唤醒检查。保留官方较老的 `_elementType` / `_children` 信封支持；无关的播放/进度/DVR 消息不算。
- 首页比较前 24 个 ID/顺序后再刷新货架与轮播。它没有通用 30 秒媒体轮询、没有重连触发的 HTTP 补偿、也没有错过事件的重放保证；页面进入和手动刷新仍读取。
- 官方 Plex Web **4.163.0 / 8246fd2** 用通知使首页 hubs 失效；它的 10 秒扫描轮询只属于 `DirectoryHubsPageContent`，扫描结束后再刷新。Momoka 暴露的是 Plex `Items`，不是那个推荐 hubs 页；不要把它的定时器搬到首页，也不要为了兜底新增活动/hubs。

固定来源/字节证据与本地过滤差异见 [媒体库实时更新](../../../docs/媒体库实时更新.md)。Plex 只做过**协议测试**：没有配置的真实 Plex 来源、实时握手或真实入库送达结果；匿名消息、头与生命周期测试不证明真实 PMS 可用。

## 媒体映射与操作面

- 手动选码率使用 PMS 的 `transcoderVideo` 或 `transcoderVideoQualities`，仅重新封装和多 Part 版本隐藏。保留原始 Media 数组序号。`video/:/transcode/universal/start.m3u8` 带 `mediaIndex`、`partIndex=0`、`maxVideoBitrate`（kbps）和单独的会话标识，结束用同会话 `stop`。核对 `plexinc/plex-for-kodi` 的 `97191f248a20`（`plexplayer.py`、`plexserver.py`）和 `iwalton3/plex-mpv-shim` 的 `22696d876a43`（`media.py`）。仅有离线转码证据。

- 媒体与流的 `bitrate` 是 Plex 的 kbps；适配层保持整数解析，用宽中间值换算成 bit/s，超出共享整型表示就返回 `null`。不要为了补偿 Plex 改共享显示单位。
- 剧/季已看状态用有效的整数 `leafCount` 与 `viewedLeafCount`；空、缺失或矛盾计数不构成全看状态；`UnplayedItemCount` 只在计数有效时提供。电影/单集仍用 `viewCount`。
- **详情请求带 `includeChapters=1&includeMarkers=1`**（`GetMetadataAsync`）；不点名服务器就不发。`Chapter` 折成 `EmbyItem.Chapters`（`startTimeOffset` 是毫秒，只有名字和起点，没有章节图）；`Marker` 的 `type=intro|credits` 折成 `EmbyItem.SkipMarkers`（两端都有，`commercial` 丢掉）。一部片可能有先后两条 `credits`（片中彩蛋前、片尾名单前），两条都留，播到哪条按哪条跳。Plex 的 JSON 由 XML 折成：重复元素是数组，单条可能是对象，读章节与 marker 两种都要认。缺章节与标记时，跳过的服务端一半为空，播放器按 mpv 章节兜底。
- 收藏是与已看状态分开的能力：`CardItem.CanFavorite` 与详情可见性用条目捕获的作用域和 `SupportsFavorites`，不能拿共享的 UserState 标志把 Plex 的 scrobble/unscrobble 一起藏掉。旧命令路径在 HTTP、状态排序、DTO 更新或通知前就拒绝收藏；详情命令在重附加期间保留活动/Busy、种子 ID 与详情来源一致性。
- `SetWatchedAsync` 只确认自己那次成功 HTTP 写入并返回 `null`，不伪造完整 UserData；`GetPlexUserDataAsync` 单独读元数据，读侧 401 可以只重登并重试读。卡片命令用 `RefreshConfirmed` 补进度/计数而不撤销已确认位；详情先保留该位再独立重载，读失败报“已保存但刷新失败”。
- 人物与题材链接用 `PlexBrowseRelation`，取元数据里的本地 `librarySectionID`、数字电影/剧类型和原生 tag id；`Role`/`Director`/`Writer` 映射可读署名，没有身份的署名保持静态文本。本地导航用分区的 `/all` 查询加 `actor/director/writer/genre=id`；官方模块 3632 的 `/library/people` 指向 `myPlex` 云元数据，不是 PMS 路由。题材链接逐条判断：缺 id 保持文本，过期详情事件不能借新作用域。跨库导航仍未实现。

路由与未调用清单见 [端点映射](references/endpoints.md)；头、重定向、错误和响应形状见 [传输与凭据](references/http-and-auth.md)。

## 可选列表：播放列表与合集

`PlexClient.Containers` 管视频播放列表与每个分区的合集目录、原生成员关系，以及来自本地库提供者 `/media/providers` Feature 目录的显式权限。播放列表只有明确的 `smart=false`、`readOnly=false` 和可用 playlist feature 才可编辑；合集还要求 collection + manage feature 及同分区电影/剧元数据。`nonAnonymousAccount` 通过 `PlexHttp.GetAccountProfileAsync` 读固定 `https://plex.tv/api/v2/user`，要求严格数字 id 匹配与显式 `anonymous=false`；已保存的 AccountId 不能证明这个标志。其他未知 `requires` 保持不可用。资料读失败/畸形留下 VerificationError，受影响操作只读，但不掩盖 PMS provider 失败；缺标志的限制故意窄于官方 Web 的 `!readOnly` 分支，不臆造所有权。

`playlistItemID` 与媒体 `ratingKey` 分开，包括重复条目；移除与 `after` 排序都用条目身份。合集从 children 路由移除某个 `ratingKey`，保留磁盘媒体；当前合集只暴露 create/add/remove，不支持自定义排序。创建需要初始媒体选择，没有建立空 URI 支持。`PlexPlaylistType` 把视频列表与现有共享音乐浏览器分开。

`PlexContainerPage.Consumed` 即使本地 smart 过滤删行也按原始条目前进；`HasMore` 在缺 `totalSize` 时仍能处理满页。每次写入都重新核对当前 provider/container/member 状态，并在异步预检读之后调用可选 `beforeWrite` 守卫；`PlexHttp.WriteAsync` 在可选回调里先确认 2xx 头，再读回执元数据；没有可用创建身份也算确认成功。`PlexWriteUncertainException` 不是可重试的 token 失败。会话调用方在晚到取消后保留已确认状态并单独刷新。没有真实 PMS 或渲染 UI 覆盖。

### 封面与媒体卡片「更多」菜单

- 装配集中在 `Core/Emby/ItemMenu.Plex.cs`，解析在 `Core/Plex/PlexContainers.cs`（`PlexMenuCapabilities` 来自 `/media/providers` 的 library provider Feature 与 protocols），Shell 执行集中在 `Views/ItemCommands.Plex.cs`、`Views/PlexMenuDialogs.cs`；`ItemMenu.cs` 只加 `plexMenu` 参数与 Plex 分支，`ItemCommands.cs` 只在 `scope.Connection.IsPlex` 时让 Plex 专属处理接手，不能改动 Emby/Jellyfin/飞牛分支。
- 菜单以官方 Plex Web 4.163.0 / 8246fd2 卡片动作表为准：电影／单集／视频有刷新元数据与媒体信息；季没有刷新元数据和媒体信息；合集没有已看切换和添加到合集；播放列表没有已看切换与加入播放列表；分区卡片只有打开与扫描。`playlist` 的 `requires` 为 `nonAnonymousAccount` 时先请求 `https://plex.tv/api/v2/user` 核对当前账号数字 id 与 `anonymous=false`，失败只关闭受影响功能并保留 `VerificationError`；未知 `requires` 不可用。只读共享或匿名账号、`smart/readOnly` 容器不显示对应写入口。添加到合集当前只开放电影／剧集（比官方 4.163 新选择器的季／集更窄，受本客户端合集协议限制）。
- 全部播放／随机播放用 `PlexPlayQueue` 展开容器（剧→季→集、合集、视频播放列表），按 `X-Plex-Container-Start/Size` 分页，保留重复成员并停止异常分页；随机播放只洗本地顺序。媒体信息用 `PlexMediaInfo` 按 `Media` 版本、`Part` 分段建模，Part 不升级成版本，弹窗不出现令牌或 View XML。刷新元数据为 `PUT /library/metadata/{id}/refresh`（不需要二次确认），分区扫描为 `GET /library/sections/{id}/refresh`（先确认，按写语义处理状态码与未知结果）；两者都要求 `manage`。不提供「复制串流URL地址」，令牌只放请求头。
- 写入区分确认 2xx 与 `PlexWriteUncertainException`，未知写不自动重试并保留核对提示；会话层同身份 401 重认证允许重试已确定拒绝的请求，写前重新读取 provider／容器能力。`ServerCapabilities` 异步预检并按权限版本缓存只读快照，`PlexMenuFor` 在账号身份或权限版本变化后失效。以上均为协议级离线验证，未在真实 PMS 或 plex.tv 账号上核对。

### 多版本（Multipart）

一个 `Media` 是一个可选版本；`Part` 不能展开成版本，也不能拿第一个 Part 代替完整时间线。多 Part 的服务端外挂字幕隐藏，内嵌与单 Part 外挂保留；时长缺失/非正/非有限/溢出或内部流布局不兼容的版本拒绝，其他可用版本保留。EDL 构造、固定 mpv/Kodi 源码证据与离线探针边界见 [多版本参考](references/multipart.md)。

## 验证与证据边界

- `PlexProtocolTests` 覆盖地址归一、转义守卫、token 位置、重定向、错误翻译、账号交换、分页头与查询构造；其 `PlexProtocolTests.Menu` 覆盖 provider Feature／requires／protocols／scrobble 解析、匿名账号资料核对、刷新 PUT 与扫描 GET 的确认／拒绝／301-302／取消／503 未知写、401、多 Media/Part 与字符串数值边界、播放队列分页和异常响应。
- `PlexMediaTests` 通过 `EmbySession` + 假传输覆盖登录、401 后重认证、无二次账号登录的恢复、库筛选、搜索、详情映射、季/集、next-up、播放计划、上报与菜单；其 `PlexMediaTests.Menu` 覆盖全部条目类型 × 特性位／账号权限的菜单矩阵、顺序、分隔线、Allows/Supports 一致性、只读／smart 容器、会话级 401 写重认证、未知写不重试，以及 `ServerCapabilities` 能力预检缓存与权限版本失效。
- 匿名离线探针 `--probe-section plex-menu` 从真实 `PosterCard` 的 More 按钮驱动真实 `MenuFlyout`，走通媒体信息、加入播放列表／合集、刷新、扫描确认、全部／随机播放、只读用户与只读／智能清单、取消、错误提示、卡片回收和多选态，保存截图与 `plex-menu-receipt.json`；全部为协议级离线验证，未连接真实 PMS 或 plex.tv 账号。
- `PlexV2LoginTests.Register()` 由现有 `PlexMediaTests.Register()` 调用；专用 `plex-login-fixture` 只需调 `PlexV2LoginTests.Register()` 再 `TestHarness.Run()`。它走当前 `EmbySession`、gateway 与 Core/Plex 路径和合成 handler，不打开真实 socket；持久化隔离在当前工作树的 `artifacts/staged-repair/batch07/r005/fixtures`。
- R-005 覆盖顶层账号→PMS 握手、PMS 批准前不采纳/不持久化、401/403、缺失/错误类型身份或 token、资料名归属、未证实的嵌套/字符串 id 拒绝、token 头与重定向/取消、重认证身份变化、保存令牌/密码恢复；媒体/协议夹具用同一裸 v2 形状，不是只让测试变绿的包装。
- 全部套件离线：它们说明本客户端发什么、如何读被交给它的答案。官方静态代码佐证 v2 响应契约与通知行为；源码阅读和假 HTTP 都不等于真实账号、PMS、DPAPI、播放、2FA 或 PIN 通过。
- 活服务器核对是 CLAUDE.md 三档下的新授权问题，Plex 服务器不是用户的 Emby 库：先只读——地址 →「连接」→ 确认产品与服务器名 → 再登录。把服务器版本与观察到的响应形状记进 [Plex 支持](../../../docs/Plex支持.md)。
- 碰 `PlexHttp` 头、重定向、错误分类或 `PlexEndpoint` 要跑测试项目，不只跑界面检查。没有真实服务器覆盖，就把它报告为缺口。

改受支持边界时同步本技能、[Plex 支持](../../../docs/Plex支持.md)、`README.md` 的受支持服务器清单，以及技能新增/改名时的 CLAUDE.md 索引。别把本技能写成 Plex API 文档的副本：写清你选了哪条路由，以及手里是哪一种证据。
