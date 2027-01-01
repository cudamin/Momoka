---
name: "momoka-jellyfin-api"
description: "Momoka 的 Jellyfin REST 协议层：根基址与 Authorization: MediaBrowser 头、12.x 用户作用域路由映射、产品识别与版本漂移、实时通知与保留的旧版例外。Use when adding, reviewing or debugging Jellyfin server support in Core/Emby; Emby-only behavior belongs to momoka-emby-api, feature semantics to domain skills and docs/."
---

# Momoka — Jellyfin Server REST 协议层

规则归 [CLAUDE.md](../../../CLAUDE.md)：授权档位、凭据、闸门与交付以它为准。先读 [momoka-emby-api](../momoka-emby-api/SKILL.md)：传输、重定向、错误翻译、超时与下载是共用的，本技能只记 Jellyfin 不同之处。功能语义在领域技能与 `docs/`。

## 四处一碰就错

### 1. 基址不要追加 `/emby/`

Jellyfin 在服务器根提供 API，其 OpenAPI 声明 `servers: [{"url": "http://localhost"}]`。基址保留根或反向代理子路径，只补尾斜杠；相对解析依赖它。Jellyfin 12 移除了 `/emby/` 与 `/mediabrowser/` 旧别名：真实代理子路径若恰好叫 `/emby/`，它是用户输入，不能静默剥掉。`ToDisplayString` 也必须与归一化互逆，否则下一次启动会把显示串重新归一成别的地址。

### 2. 鉴权收进一个 `Authorization` 头

Jellyfin 规格只登记一个安全方案：`Authorization` 头，值为 `MediaBrowser Client="Momoka", Device="…", DeviceId="…", Version="…", Token="…"`。Token 是同一个头的属性，不是第二个头；属性名大小写敏感（`deviceid` 能解析但读不到）。Jellyfin 12 默认关闭旧式 `X-Emby-Authorization`、`X-Emby-Token`、`X-MediaBrowser-Token`、`?api_key=` 与 `Emby` scheme；`?ApiKey=` 在源码里仍不受门禁，但把令牌放进 URL 仍被项目凭据规则禁止。只发 Emby 那对头会被 default Jellyfin 12 当作匿名——公开信息探测成功不能证明后续认证请求可用。完整门禁表与解析规则见 [传输与鉴权](references/http-and-auth.md)。

### 3. 用户作用域路由不再带 `userId` 路径段

12.2.0 没有 `/Users/{userId}/Items`、`/Users/{userId}/Views`、`/Users/{userId}/Items/Resume`、`/Users/{userId}/PlayedItems/{itemId}`、`/Users/{userId}/FavoriteItems/{itemId}`；用户来自 token，仍接收用户的路由改走查询参数。主映射：

| Momoka 现在 | Jellyfin 12.2.0 |
| --- | --- |
| `GET /Users/{UserId}/Views` | `GET /UserViews?userId=` |
| `GET /Users/{UserId}/Items` | `GET /Items?userId=` |
| `GET /Users/{UserId}/Items/{Id}` | `GET /Items/{itemId}?userId=` |
| `GET /Users/{UserId}/Items/Resume` | `GET /UserItems/Resume?userId=` |
| `GET /Users/{UserId}/Items/Latest` | `GET /Items/Latest?userId=` |
| `POST/DELETE /Users/{UserId}/PlayedItems/{Id}` | `POST/DELETE /UserPlayedItems/{itemId}` |
| `POST/DELETE /Users/{UserId}/FavoriteItems/{Id}` | `POST/DELETE /UserFavoriteItems/{itemId}` |
| `GET/POST /Users/{Id}/Images/Primary` | `GET/POST /UserImage?userId=` |

完整逐条映射（包括没有 Jellyfin 等价的路由与已退役的管理页）见 [端点映射](references/endpoints.md)。改路径前先读。共享 `EmbyClient.PathSegment` 在版本路由映射前校验条目标识，非法段在发 HTTP 前失败。

### 4. “规格没有”两面都成立

Emby 有客户端在用、规格未登记的缺口；Jellyfin 反过来：12.0 明确说未列在 OpenAPI 的端点不应使用。旧 `/Users/{userId}/…` 形状仍可能回答（有第三方客户端在用），但那是未记录别名，服务器升级可以不告而别。优先用文档化路由；没有文档化路由时，记下实测的服务器版本，别悄悄依赖别名。`/Library/SelectableMediaFolders` 就是“能回答但本仓未验证”的例子。

手动选择播放码率时使用 `PlaybackInfo` 协商当前版本，转码清单和分片仍用当前来源的认证头。参考[接口清单](references/endpoints.md)，原画实测与转码离线验证分开记录。

## 版本与证据

服务器根 `GET /openapi.json`；`GET /System/Info/Public` 匿名返回 `ProductName`、`Version`、`Id`，是“这是不是 Jellyfin、哪一版”的便宜入口（`ProductName` 与 `"Jellyfin"` 忽略大小写比较）。本技能依据的 12.2.0 快照 294 条路径，sha256 `bd31bb194443d1c57616fa0a8521e099b17d096b92794e471c0e0725c50949c8`，与官方 `jellyfin-openapi-stable.json` 逐字节相同；**这是观测不是常量**。12.0 用 Swashbuckle v10 重生成文档并移除路由；对 pre-12 服务器，§3 的表格会反过来。快照、官方发行说明原文与旧路由清单见 [端点映射](references/endpoints.md#version-drift-and-what-it-costs)。

## 保留的旧版例外

- **电影库预告片**：按固定 Web 10.10.7 的 `movietrailers.js`，通过用户条目列表查询 `IncludeItemTypes=Trailer`、`Recursive=true`，不带当前电影库的 `ParentId`，也不发 Emby 的近 180 天限制。不要改用 `/Trailers`；空列表沿用网页端的 Trailer channel 提示，真实 HTTP 错误仍可重试。固定来源和版本边界见[预告片列表](references/endpoints.md#movie-library-trailers-2026-12-31)。
- **媒体段**：排查跳过按钮先读[媒体段协议与版本边界](references/endpoints.md#skip-markers-media-segments-1010)，不要按 Emby 的章节标记找。
- **花絮**：10.10.7 控制器已暴露顶层 `Items/{itemId}/SpecialFeatures?UserId=`，Users 别名已废弃；用这条已核对的路由、裸 DTO 数组和 Web 的 `SpecialFeatureCount > 0` 前提。证据与覆盖边界见 [端点注记](references/endpoints.md#extras-route-exception-2026-11-11)。
- **字幕版本目标**：文件源的 `Id` 就是该版本条目的 GUID；搜索/下载用 `Items/{versionItemId}/RemoteSearch/Subtitles/…`，删除用 `Videos/{versionItemId}/Subtitles/{index}`。这些控制器没有 `MediaSourceId` 查询参数，别用父条目路由加查询去代替。本地上传 `POST Videos/{versionItemId}/Subtitles` 需要明确的 `EnableSubtitleManagement` 授权；204 只表示收到，索引可能滞后，未知响应保持只读。详见 [字幕版本目标](references/endpoints.md#subtitle-version-targets-2026-11-07)。
- **播放列表**：`CanEdit` 按每个列表的 `Playlists/{id}/Users/{currentUserId}` 单独读，管理员/合集/删除授权不能替代；空视频列表不要落成 Audio 或公开默认。10.10.7 的 Move 有首位索引缺陷，保留原生路由并独立回读实际顺序，2xx 不证明位置正确。路由与字段见 [端点映射](references/endpoints.md)。
- **合集权限**：`IsAdministrator` 或 `EnableCollectionManagement` 映射为独立的 `CanManageCollections`，与媒体删除、服务器管理无关；未知保持未知，明确拒绝在写入前拒绝。成员移除用 `DELETE Collections/{collectionId}/Items?Ids=…`。

## 实时通知

WebSocket 挂在已确认基址的 `socket`，保留代理前缀；握手用 `Authorization: MediaBrowser`，令牌不进 URL，也不对关闭旧鉴权的 Jellyfin 12 退回 `api_key`。共享 `EmbyRealtimeConnection` 拒绝所有重定向，重连读原始来源当前连接，源或首页退出即取消。

`ForceKeepAlive` 是应用消息：收到 `{"MessageType":"ForceKeepAlive","Data":60}` 立即回 `{"MessageType":"KeepAlive"}`，按给定周期的一半重复；frame Ping/Pong 不能替代。可接受整数范围 2..3600 秒是本地资源限制，不是服务器承诺。

`LibraryChanged` 才触发首页前 24 个 ID/顺序比较；播放/会话/用户数据消息不触发全量刷新。首页没有周期轮询，也不因 socket 重连额外读取；官方远端变更合并 10 秒，Momoka 保留单队列和指纹检查，读取期间的变更排队，晚到基线不能吞掉未见变更。2026-11-10 的 10.10.7 实测接受头握手（101），150 秒内收到 1 次 ForceKeepAlive、发出 5 次 KeepAlive；没有真实入库或 `LibraryChanged`，这不证明 Jellyfin 12 兼容，详见 [媒体库实时更新](../../../docs/媒体库实时更新.md)。

## 产品身份与已保存标签

Jellyfin 在恢复已保存浏览前刷新版本，升级后可以选中正确路由方言。已保存为 Emby 的配置可能实际是 Jellyfin：只允许通过既有匿名原始地址探测纠正产品标签，并校验保存的服务器 ID 与当前用户；真实代理以 `/emby/` 结尾时保留该后缀，`Rebase` 不推断哪部分后缀由客户端添加。密码回退只接受本次确认的同一连接（产品、API 基址、用户、本次确认的服务器 ID）。共享身份谓词允许旧配置缺 ID，但此恢复分支拒绝丢失本次确认的 ID。该规则与 [momoka-emby-api](../momoka-emby-api/SKILL.md) 一致；两边都是离线测试，不是真实登录或恢复运行。

## 管理界面与 Web 控制台

设置只对确认的管理员（`Policy.IsAdministrator`，不是能否访问 `/System/Info`）给出 `JellyfinServerSettingsMenu` 的五个控制台分组；通知没有 Jellyfin 对应项，网页控制台只作为 `--show-settings` 的别名保留。Jellyfin Web 用 `web/index.html#/dashboard` 和 `jellyfin_credentials`；每条服务器项含 `Id`、`UserId`、`AccessToken` 与小写 `manualAddressOnly`，没有 Emby 的 per-server `Users` 列表。凭据按服务器与用户隔离，只播种到受信任来源和 Web 路径；Emby 主题键不写入 Jellyfin，本地 WinUI 风格由 `JellyfinNativeSkinScript` 在 WebView 内完成。10.10.7 的管理路由、插件页与 `/socket` 清单见 [端点映射](references/endpoints.md)。

## 验证与证据边界

- 路由与快照是静态证据，不代表对运行中的服务器成功；说明你手里是哪一种。
- 改路径先取目标服务器 `/openapi.json`，按结构比较（把每个 `{…}` 归一成占位），不按字面量 grep；参数名在产品之间与 Jellyfin 版本之间都不同。
- 碰 `EmbyHttp` 头、重定向、错误分类或 `EmbyUrl` 跑测试项目，不只跑界面检查。Jellyfin 传输、版本路由与管理守卫有离线测试；真实服务器覆盖单独报告。
- 活服务器核对是新的授权问题，不是 Emby 授权的延续；CLAUDE.md 的播放验证三档与凭据规则照写，只读仍是默认。

2026-10-26 的 10.10.7 实测通过保存令牌恢复、库/详情读取、原片 Range、内置 libmpv 独立播放与续播持久化，服务器报 `DirectStream` 未转码，开始/进度/停止上报无失败；这不验证 Jellyfin 12、管理写入、内嵌 Web 登录、全部文件或集成/外置播放。UIA 读屏在截屏空白时不算视觉证据。日期化边界见 [Jellyfin 支持](../../../docs/Jellyfin支持.md)。

改受支持边界时同步本技能、[momoka-emby-api](../momoka-emby-api/SKILL.md) 的产品边界、[开发与验证](../../../docs/开发与验证.md) 与声明服务器版本的领域文档。别把本技能写成 Jellyfin 规格的副本。
