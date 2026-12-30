---
name: "momoka-emby-api"
description: "Momoka 与 Emby Server 的 REST 协议层：基址、鉴权头、重定向与凭据边界、错误翻译、超时与下载、客户端实际调用的接口与规格缺口。Use when touching Core/Emby transport, address, url, exception or realtime code, or investigating Emby library notifications and Home refresh; feature behavior belongs to domain skills and docs/."
---

# Momoka — Emby Server REST 协议层

规则归 [CLAUDE.md](../../../CLAUDE.md)：授权、凭据与交付以它为准。本技能只记协议面容易误判的地方，不另立政策。

**只管 Emby。** Jellyfin 的基址、`Authorization: MediaBrowser` 头与 12.x 用户作用域路由见 [momoka-jellyfin-api](../momoka-jellyfin-api/SKILL.md)；传输层共用决定（重定向、错误翻译、超时、下载、脱敏）以 [传输与鉴权](references/http-and-auth.md) 为准。

## 先取规格，别猜

`GET {ApiBase}openapi` 不需要凭据，返回服务器自己的 OpenAPI。实测 2026-10-08 的 4.10.0.40 是 3.5 MB、434 条路径；**版本与条数是观测值，不是常量**，用前重取。`work/emby-openapi.json` 只作离线对照，不作事实来源。官方 UI 壳 `https://swagger.emby.media/?url=…` 只用于匿名查看规格，不要把令牌或需鉴权的地址填进这个第三方站点。

规格拿不到时用[官方 SDK 字典](references/official-sdk.md)查字段和枚举，不引用或复制生成代码。

## 最容易猜错的三处

1. **原画默认直放。** `EmbyUrl.Stream` 使用静态地址。需要确认转码能力或明确选择码率时，`EmbyClient.Transcoding` 对所选版本发 `POST /Items/{Id}/PlaybackInfo`，验证权限、源和会话后生成 HLS 请求。协议和结束会话见[播放接口](references/endpoints.md#播放)。
2. **规格有缺口。** 4.10.0.40 未登记客户端在用的 `Notifications/Services`、`Notifications/Services/Configured`，以及通知选项用的 `GET Users` 和 `GET Library/VirtualFolders`；后两条返回列表，不能换成返回分页的 `*Query`。规格缺项不证明接口不存在，源码调用也不证明当前服务器支持；发现新缺口登记到 [接口清单](references/endpoints.md#规格缺口)。
3. **参数名不同不等于接口不同。** 客户端用 `{itemId}` / `{Connection.UserId}`，规格用 `{Id}` / `{UserId}`；按结构和 HTTP 方法对，别按字面量 grep。例如 `Users/{Connection.UserId}/Items/{itemId}` 对应 `/Users/{UserId}/Items/{Id}`，`Items/{itemId}/Images/{imageType}` 对应 `/Items/{Id}/Images/{Type}`。章节图仍走 `/Items/{Id}/Images/{Type}/{Index}` 且 `Type=Chapter`。

## 传输与凭据不可自行改写

- 基址只在一处归一：`EmbyServerAddress` 把任何输入统一成恒以 `/emby/` 结尾的 `ApiBase`，相对路径不带 `/emby`。
- 凭据走逐请求头 `X-Emby-Authorization` + `X-Emby-Token`；播放由 `PlaybackHttpTransport` 逐请求、逐重定向管理认证。令牌不进 URL、启动参数或日志；离开初始来源后不恢复认证。`EmbyHttp.Redact` 去掉日志 URL 的 query，不能代替这些传递边界。
- 不改 `DefaultRequestHeaders`：每次请求单独设头，并发取海报不会互相抢。
- 条目、用户条目状态、图片和下载的路径段走 `EmbyClient.PathSegment`：拒绝空白、`.`、`..`、控制字符与含 `/ \ ? #` 的值，再用 `Uri.EscapeDataString` 转义；合集列表另拒绝逗号。库和用户管理沿用 `LibraryId` / `UserSegment`。
- 401 分类只靠 `IsAuthenticationAttempt`（只有登录请求本身传 true）；其他状态码不带 ReasonPhrase 和正文，避免回显凭据。重定向的认证边界、错误映射、30 秒总截止、`.part` 下载与可选错误正文的短截止见 [传输与鉴权](references/http-and-auth.md)。
- 改 `EmbyHttp` / `EmbyHttpRedirect` / `EmbyUrl` 后跑 Core 测试项目，不只跑界面检查。

## 协议索引

- [接口清单](references/endpoints.md)：当前调用的端点、规格缺口、容易猜错的写法。
- [传输与鉴权](references/http-and-auth.md)：基址、鉴权、重定向、错误、超时、下载、正文形状。
- [官方 SDK 字典](references/official-sdk.md)：离线查字段/枚举的边界与版本。

字幕：搜索、下载、删除共用原条目路由与打开对话框时捕获的 `MediaSourceId`；仅「仅强制字幕」开启时发 `IsForced=true`，关闭时省略参数而不是发 `false`。Emby 没有本地字幕上传；`IsPerfectMatch` 不由当前编辑器发送。`{SubtitleId}` 必须 `Uri.EscapeDataString`（含斜杠会打断路由）。证据见 [字幕端点注记](references/endpoints.md#字幕)。

原生元数据编辑：`Items/{ItemId}/MetadataEditor` 要求管理员；目录以 `ParentalRatingOptions`、`Cultures`、`Countries`、`ExternalIdInfos` 返回，不硬编码插件清单。整项锁字段是 `LockData`，`IsLocked` 只是查询过滤。保存走 `POST /Items/{Id}` 的整份 JSON，只改草稿涉及的字段；未改动、日期精度、未知锁与原始署名保持原样。证据见 [端点注记](references/endpoints.md#emby-原生元数据编辑目录2026-10-28)。

版本大小：官方 4.10.1 OpenAPI 只把 `Path`/`DateCreated` 列为 `Fields` 选项，`Size` 只是 DTO 属性——不要发 `Fields=Size`。缺尺寸时用已有 `Items?Ids` 批次并读返回 DTO 的 `Size`；补充有 3 秒总截止，失败保留详情与已知尺寸，调用方取消仍传播。Jellyfin 只在 `MediaSourceInfo.Size` 暴露大小，因此尺寸批次是 Emby-only。

服务端视频播放列表：可写前提是 `CanEditItems=true`；成员身份用 `PlaylistItemId`（不是媒体 Id），移除用 `EntryIds`，创建指定 `MediaType=Video`。写请求以 2xx 头确认，可选创建 ID 正文另读；缺回执是独立未知写，必须独立回读，不能自动重发。详见 [接口清单](references/endpoints.md#普通视频播放列表2026-11-12)。

合集：写入按当前条目的 `CanEditItems` 或管理员回退判定，并带产生该授权的 `PermissionReadRevision`；账号快照变化使旧授权失效。移除成员用 `POST Collections/{id}/Items/Delete?Ids=…`，不调用 `DeleteItemAsync`。Jellyfin 的 `EnableCollectionManagement` 不适用于 Emby。

下载入口按 `GET /Users/{Id}` 的账号策略显隐：只有明确 `false` 才收起，`null` 照旧显示，服务器仍是最终闸门；整剧/整季下载看账号策略，不看条目自己的 `CanDownload`。图片上传的两种正文（条目原始字节、用户头像 Base64 文本）与规格冲突见 [传输与鉴权](references/http-and-auth.md#正文形状不是一套)。

媒体转换与下载权限分开：仅 Emby 当前账号明确 `EnableMediaConversion=true` 才显示并允许提交；未知、缺字段和 `false` 都拒绝。2026-12-30 对照官方 Web 26.0.60 的 `baseitemcontroller.canConvert`、`modules/sync/sync.js` 与 `ApiClient.createSyncJob`，接入电影、剧、季、单集、视频及影视库（含混合库）。目标和选项经 `GET Sync/Options?IncludeProviders=ConvertSyncProvider` 读取，确认后以 JSON `POST Sync/Jobs`；成功只表示服务器接受后台任务。入口与执行层都复查来源、权限和当前选项，不能重用旧权限或盲重发。请求字段与固定源码见 [转换端点](references/endpoints.md#服务器后台媒体转换2026-12-30)，菜单按对应页面显隐、用户明确差异和 MoviePilot 保留范围见 [Emby 封面菜单](../../../docs/Emby封面菜单.md#9-当前菜单与转换边界2026-12-30)。

## 实时通知

`EmbyRealtimeProtocol.Handshake` 的公开 `Url` 不携带凭据；唯一例外是 Emby 的 WebSocket 线缆 URI（内部 `EmbyRealtimeWireUri`）在 `deviceId` 外追加 `api_key`（官方 JS `openWebSocket` 与官方 C# `GetWebSocketUrl` 都这样传；服务端只认这个查询参数挂载会话并推送 `LibraryChanged`，仅请求头虽 101 但不挂载）。`ToString()` 强制脱敏，且该 URI 只传给 `ClientWebSocket.ConnectAsync`；Jellyfin、Plex、飞牛影视、REST 与播放器交接仍严禁 URL 令牌。该例外受「设置 → 通知 → Emby 实时库通知」开关门控，**默认关闭**（`UiSettings.EmbyRealtimeNotifications`，缺键旧文件同样关）；那一格只在已连接 Emby 服务器时显示，关闭时 `EmbyRealtimeWatch.Attach(..., allowEmby)` 默认跳过 Emby 来源、不建立仅请求头的 101 空连接，Jellyfin/Plex 照常连接。拨动即保存并经 `ShellPrefs.ApplyEmbyRealtime` 让主页当场重挂实时通道。Emby 的 WebSocket 挂在已确认 API 基址的 `embywebsocket`（通常是 `/emby/embywebsocket`），保留代理前缀，不换成别家客户端猜的别名。`EmbyRealtimeConnection` 与 Jellyfin、Plex 共用，`AllowAutoRedirect=false`，同源与跨源重定向都拒绝；握手异常转成不含原始 URI 的脱敏异常，日志只记类型。重连读原始作用域当前连接，按 1/2/4/8/16/30 秒退避，源或首页退出即取消。例外范围与风险见 [安全与凭据 E-001](../../../docs/rules/安全与凭据.md#规则例外台账)。

只有 `MessageType=LibraryChanged` 触发首页媒体检查；`Sessions`、`RefreshProgress`、`UserDataChanged` 不触发。首页比较前 24 个 ID/顺序，读取期间收到的通知排队，晚到基线不能吞掉未见变更。这是页面级刷新信号，不是操作系统通知，也不代表入库完成。

**2026-11-10 起没有通用 30 秒首页轮询。** 实测 4.10.1.0 的 HomeSections 对四个 `latestmedia` 段没有 `RefreshInterval`，只有直播 `onnow` 给 300000 ms；不要把直播间隔推广到最新媒体，也不要因 socket 重连而额外请求。断线期间错过的事件没有重放保证。官方 Emby 对远端变更合并 3 秒，Momoka 保留自己的队列与指纹检查，不宣称与官方 DOM 行为一致。

2026-11-10 的 4.10.1.0 接受仅请求头的握手（101）并保持 150 秒；后续本机日志累计 650+ 次「实时通道已连接」、0 条「收到库变更通知」，说明 101 不等于会话已挂载。2026-12-22 改为仅 Emby 线缆 URI 携带 `api_key` 查询参数，真实验收见 [媒体库实时更新](../../../docs/媒体库实时更新.md)。

## 会话、身份与标签纠正

会话自动重登按已确认的认证代次判断：权限探测可以更换权限快照，认证代次只由成功登录或凭据替换推进；同账号手动重登即使返回同一令牌，也可接续请求。匿名 Core 测试覆盖权限更新早于 401 或插入重登期间、明确拒绝凭据、无保存密码、并发重登与退出账号。

已保存的 Emby 标签可在匿名探测原始地址并校验身份后纠正为 Jellyfin；不得推断剥掉真实代理的 `/emby/` 后缀。密码回退只接受本次确认的同一连接（产品、API 基址、用户与本次确认的服务器 ID）。共享身份谓词允许旧配置缺 ID，但此恢复分支拒绝丢失本次确认的 ID。该规则与 Jellyfin 技能一致；两边都是离线测试，不是真实登录或恢复运行。

## 验证与证据边界

- 新增或修改请求路径先 `GET {ApiBase}openapi` 校对；取不到时查官方 SDK 并写明版本。规格里没有的，确认是缺口并登记进本技能，而不是改成“规格里有的写法”。
- 活服务器核对默认只读；写操作按 CLAUDE.md 授权档位。
- 报告实测、未覆盖与失败项；不把历史失败当成通过，不用改基线消除未解决红项。
- 改到协议层时同步本技能与 [开发与验证](../../../docs/开发与验证.md) 的相关命令；`references/endpoints.md` 声明对照的服务器版本与快照日期，换基准时一起更新。
