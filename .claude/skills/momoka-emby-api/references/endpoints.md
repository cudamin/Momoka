# 接口清单

下表记录**当前客户端调用**；规格中的其他方法放在备选表，源码在用但规格未登记的方法放在规格缺口表。规格对照使用 2026-10-08 的 `4.10.0.40` 快照；这是静态核对，不证明每条请求已在当前服务器实测。2026-12-24 另以只读方式核对了 4.10.3.0 实服的 `GET /openapi`（434 条路径，`/Users/{UserId}/Items` 99 个 query 参数，快照存 `work/emby-openapi-4.10.3.0.json`，不替换主表基准）。重新取得规格的方法见 [SKILL.md](../SKILL.md)；离线时明确报告快照版本与覆盖限制。

路径写成规格的参数名（`{Id}` / `{UserId}`）；客户端源码里是 `{itemId}` / `{Connection.UserId}`——同一件事，见 SKILL.md「参数名不同不等于接口不同」。

## 浏览与条目

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/Users/{UserId}/Views` | 媒体库视图 |
| GET | `/Users/{UserId}/Items` | 主查询：筛选、排序、分页 |
| GET | `/Users/{UserId}/Items/{Id}` | 单条目详情 |
| GET | `/Users/{UserId}/Items/Resume` | 继续观看 |
| GET | `/Users/{UserId}/Items/Latest` | 最新入库 |
| GET | `/Items` | 按 `Ids` 取得备选版本的 `DateCreated`，用于版本按入库时间排序 |
| GET | `/Items/{Id}/Similar` | 相似条目 |
| GET | `/Genres` · `/Tags` · `/Years` | 筛选可选值；`EmbyFilterBy.Lists` 决定键 |
| GET | `/Shows/NextUp` | 下一集 |
| GET | `/Shows/Upcoming` | 电视节目「预告」：本库 upcoming 单集，带 `UserId` / `ParentId` / 分页，按 `PremiereDate,SortName` 升序；不发库筛选或合集分组 |
| GET | `/Trailers` | Jellyfin 电影库「预告片」；Emby 的预告片签改走 `/Users/{UserId}/Items`（见下节） |
| GET | `/Shows/{Id}/Seasons` · `/Shows/{Id}/Episodes` | 季 / 集列表 |
| GET | `/Items/{ItemId}/MetadataEditor` | Emby 原生编辑器目录；非 Emby 拒绝 |
| POST | `/Items/{Id}` | 更新条目（元数据编辑） |
| POST | `/Items/{Id}/Refresh` | 刷新元数据 / 图片 |
| DELETE | `/Items/{Id}` | 删除条目 |
| GET | `/Items/{Id}/Download` | 下载到设备 |
| GET | `/Users/{Id}` | 当前用户策略：下载、删除、字幕与管理员权限；按在线来源读一次，供「更多」菜单收起无权限入口 |
| POST | `/Collections` | 新建合集并加入条目 |
| POST | `/Collections/{Id}/Items` | 加入已有合集 |
| POST | `/Collections/{Id}/Items/Delete` | 只解除成员关系；不删除媒体文件 |
| GET | `/Sync/Options` | Emby 后台转换目标、配置、画质与可用字段；只选择 `ConvertSyncProvider` |
| POST | `/Sync/Jobs` | 创建 Emby 后台转换任务；用户确认后才提交 |

浏览字段（2026-11-13）：`EmbyFields.Browse` 显式请求 `CommunityRating` 供悬停评分；已读 4.10.1.0 官方 `home/hometab.js` 的评分展示查询分支，固定 SHA 与匿名验证见 [开发与验证](../../../../docs/开发与验证.md)。不因此给 Jellyfin 发送不支持的 `Fields`，也不额外发逐卡详情请求。

## 普通视频播放列表（2026-11-12）

补充来源为固定官方 SDK `f8499bd9`（4.10.2.0）及 Web 4.10.1.0；主表的历史规格基准未更换。目录 `GET Users/{UserId}/Items` 读取 `Playlist` / `Recursive` / `SortName`；成员沿官方 Web 的同用户 `Items?ParentId=&SortBy=ListItemOrder`。服务端 `CanEditItems=true` 才成为可写目标，写前重新读相同账号/ID 的 Playlist DTO。

创建 `POST Playlists`（`Name` / `Ids` / `UserId` / `MediaType=Video`），添加 `POST Playlists/{id}/Items`（`Ids` / `UserId` / `SkipDuplicates` JSON），移除 `POST Playlists/{id}/Items/Delete?EntryIds`，排序 `POST Playlists/{id}/Items/{entryId}/Move/{newIndex}`。`EntryIds` 来自成员 `PlaylistItemId`，不是媒体 `Id`；不触碰 `DeleteItem`。2xx 头确认与可选创建 ID 正文分开，缺回执为独立未知写，不自动重发。固定源码文件与未实服边界见历史批次记录；本仓测试只覆盖匿名实际客户端。

## 服务器后台媒体转换（2026-12-30）

补充来源为本轮匿名读取的官方 hosted Web **26.0.60**，没有替换本表 4.10.0.40 的历史 OpenAPI 基准，也没有执行真实服务器转换。`modules/common/itemmanager/baseitemcontroller.js` 的 `canConvert`、`modules/commandprocessor.js` 的 `convert`、`modules/sync/sync.js` 的 `showMenu/renderForm/setJobValues` 与 `modules/emby-apiclient/apiclient.js` 的 `createSyncJob` 构成可追溯调用链。`sync.js` SHA256 为 `35496D9DBF875D7909CC9F074EEEAED0FE635A1E277D37A77BA35D684FD430A9`；本轮公开静态副本在忽略目录 `artifacts/detail-menu/upstream/`。这些是源码协议证据，不是任务写入或文件生成成功的实证。

入口和执行均要求 Emby 当前账号 `EnableMediaConversion=true`；与管理员、下载权限和播放转码分开。电影、剧、季、单集、普通视频和影视库（含混合库）在范围内；虚拟非文件夹条目、音乐、照片、图书、游戏、直播、播放列表库和合集库不在本轮范围。其他媒体服务不能调用此路径。

`GET Sync/Options` 发送 `UserId`、逗号连接的 `ItemIds`、`IncludeProviders=ConvertSyncProvider`，选目标后增加 `TargetId` 重读。官方表单还接受可选 `ParentId/Category`，本轮按所选条目创建任务，不发送这些额外字段。只展示响应 `Options` 声明的项目；配置与画质分别来自 `ProfileOptions/QualityOptions`，画质还需当前配置的 `EnableQualityOptions`。自定义配置的容器为 `mkv/mp4/ts`，视频编码为 `h264/hevc/h264,hevc/hevc,h264`，音频编码为 `aac/mp3/aac,mp3/aac,mp3,ac3`；自定义画质的 Mbps 乘 `1_000_000` 后发 `Bitrate`。

`POST Sync/Jobs` 使用 JSON 正文：`UserId`、逗号连接的 `ItemIds`、`TargetId`，以及适用的 `Profile/Quality/Bitrate/Container/VideoCodec/AudioCodec/UnwatchedOnly/SyncNewContent/ItemLimit`。提交前重新读目标选项并复查身份与权限；取消不提交。2xx 接受回执与可选任务编号分开保存，缺失或超时正文不能触发重复创建；接受任务不代表转换完成。任务及输出由该 Emby 服务器管理，已接受任务须在服务器转换管理中停止或删除。当前原生表单覆盖和真实服务写入结果分别由本轮报告说明，不能引用旧批次成功充当验证。

## Emby 原生元数据编辑目录（2026-10-28）

此端点与 `MetadataEditorInfo` 已登记在上方 4.10.0.40 快照；本轮同时只读核对官方 Emby.ApiClients `4.10.2.0 Release` 的 `ItemUpdateServiceApi`、`BaseItemDto` 与 `BaseItemPerson`。目录以 `ParentalRatingOptions`、`Cultures`、`Countries`、`ExternalIdInfos` 返回，不硬编码插件的外部 ID 清单。

更新整项锁用 `LockData`；`IsLocked` 是查询过滤字段，不拿它作为编辑写字段。逐字段锁使用 `LockedFields`，人物对应 `Cast`，排序标题对应 `SortName`，标题覆盖写 `ForcedSortName`。原生保存仍是现有 `POST /Items/{Id}`，携带原始整份 JSON 的副本，只更新草稿真正涉及的值。字段名/形状依据官方规格和 SDK，只用于查字典，没有引入或复制 SDK 代码；没有读写真实服务器来确认部署版本。

这两个端点要求管理员。Emby 的令牌恢复不写用户策略；登录响应带 `Policy` 时才写进连接快照（2026-10-30 起），没带就仍是「还没问到」的 `null`（Jellyfin／飞牛在登录时读 `Policy`）。能力探测另按在线来源读一次用户策略，供「更多」菜单收起无权限入口，但不回写连接。权限判断走 `ServerAccess.CanAdminister`：只有服务器明确答「不是管理员」才在本地拒绝，未知时放行，真没权限由服务器以 403 拒绝（2026-10-29 修：此前要求 `== true`，管理员也打不开这张表）。

## 花絮与特典（2026-11-11）

`GET Users/{UserId}/Items/{Id}/SpecialFeatures?Fields=MediaSources,Path`，响应是独立媒体裸数组。官方 4.10.1.0 `modules/common/itemhelper.js` 的 `supportsExtras` 只接受 `!IsFolder`、非 `TvChannel/Program` 且 `MediaType == Video`，不依赖 `SpecialFeatureCount`；`item/item.js` 经 `getSpecialFeatures` 读数组再做前端分页。当前菜单只需要文件字段，复用正式播放链，附加媒体从零开始。

空结果隐藏入口，重新读取详情恢复尝试；错误保留重试。离线夹具、真实详情 VM 与待执行的原生探针各有独立覆盖层，不能据此声称真实服务器播放成功。`AdditionalParts` 与 `SpecialFeatures` 的区别见历史评估记录。

## 图片

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET / POST / DELETE | `/Items/{Id}/Images/{Type}` | 条目图片：读 / 上传 / 删；当前上传正文为原始字节 |
| GET / DELETE | `/Items/{Id}/Images/{Type}/{Index}` | 指定索引的图片；章节图 GET 使用 `Type=Chapter` |
| GET | `/Items/{Id}/RemoteImages` | 远程图片候选 |
| GET | `/Images/Remote` | 由服务器代理下载远程候选图片 |
| POST | `/Items/{Id}/RemoteImages/Download` | 下载远程图片 |
| GET / POST | `/Users/{Id}/Images/Primary` | 用户头像：当前上传正文为 Base64 文本 |
| POST | `/Users/{Id}/Images/Primary/Delete` | 删除用户头像 |

条目图片路径由 `EmbyClient.ImagePath` 拼装，`EmbyUrl.Image` 和 `ChapterImage` 添加 `maxWidth` / `quality` / `tag`。**`tag` 是缓存键**，没换图时不要改它。上传正文描述的是当前实现；规格与实现的编码差异见 [传输与鉴权](http-and-auth.md#正文形状不是一套)。

## 字幕

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/Items/{Id}/RemoteSearch/Subtitles/{Language}` | 按三字母语言码搜字幕，带 `MediaSourceId`；仅强制字幕开启时另带 `IsForced=true` |
| POST | `/Items/{Id}/RemoteSearch/Subtitles/{SubtitleId}` | 下载并挂上，带 `MediaSourceId` |
| DELETE | `/Items/{Id}/Subtitles/{Index}` | 删外挂字幕轨，必带本次捕获的 `MediaSourceId`（内嵌的删不掉，服务器会拒） |
| GET | `/Videos/{Id}/{MediaSourceId}/Subtitles/{Index}/Stream.{Format}` | 取外挂字幕文件 |

字幕搜索在 2026-10-26 匿名重核服务器 **4.10.1.0** 的 OpenAPI 与 Web 编辑器（`modules/subtitleeditor`）：路由声明可选可空的 `IsForced`、`IsPerfectMatch`、`IsHearingImpaired`，但当前 Web 编辑器只暴露语言与仅强制字幕；Momoka 跟随这个可见范围。旧帮助文章截图上仍有 hash 匹配，不能当作当前编辑器有该开关。搜索不发 `IsPerfectMatch` 或 `IsHearingImpaired`；仅强制关闭时省略 `IsForced`。这是字幕专项协议核对，不是刷新其他端点表，也不是真实下载/删除测试。Jellyfin 的 `SubtitleController.SearchRemoteSubtitles` 没有 `IsForced` 查询参数，所以对话框隐藏整行，客户端在 HTTP 前拒绝仅强制请求。

**`{SubtitleId}` 必须 `Uri.EscapeDataString`**：那是字幕插件自己造的记号，含斜杠时不转义会把整条路由打断。语言码同理；字幕操作的条目路径由 `SubtitleItemId` 先拒绝空白、点路径和路由分隔符，再编码。

2026-11-07 按官方 SDK `f8499bd9d0e356b8a204a27b142765494dc6f450`（4.10.2.0）核对：`SubtitleServiceApi.DeleteItemsByIdSubtitlesByIndex` 把 `mediaSourceId` 列为必填并发到查询。Emby 搜索、下载和删除共用原条目路由与已捕获的源 ID；Jellyfin 使用对应版本路由，见其端点技能。离线夹具只证明请求形状，不操作真实服务器或字幕文件。

## 播放

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/Videos/{Id}/stream` · `/Videos/{Id}/stream.{Container}` | 原始流，容器有值时带扩展名；客户端加 `Static=true` + `MediaSourceId` |
| POST | `/Items/{Id}/PlaybackInfo` | 查询指定源或请求转码，禁止自动打开直播和直放，校验 `SupportsTranscoding` 与 `PlaySessionId` |
| GET | `/Videos/{Id}/master.m3u8` | 重建同源 H.264/AAC 参数，总上限分配给视频和音频，使用完整 VOD 时间轴 |
| DELETE | `/Videos/ActiveEncodings` | 按 `DeviceId` 与 `PlaySessionId` 结束当前转码，独立于进度上报 |
| POST | `/Sessions/Playing` | 开始播放 |
| POST | `/Sessions/Playing/Progress` | 进度 |
| POST | `/Sessions/Playing/Stopped` | 停止 |

正文由 `PlaybackReport` 构造——Emby **忽略它不认识的字段**，所以加字段比想象中安全。播放事件经 `Sessions/Playing*` 报给服务器，由服务器上装的通知服务转发出去；客户端不直接对通知服务说话。

### 章节与片头标记

`Fields=Chapters` 返回的 `ChapterInfo` 除 `StartPositionTicks` / `Name` / `ImageTag` 外还带 `MarkerType`，规格枚举为 `Chapter`、`IntroStart`、`IntroEnd`、`CreditsStart`。后三种是 Emby 自己识别出的片头/片尾标记项，和普通章节共用同一个数组；客户端的跳过 offer 只读这些标记，不靠章节名或时长推测，也不为没有标记的条目显示跳过按钮。章节图仍按这个数组的下标取。

## 用户状态

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| POST / DELETE | `/Users/{UserId}/PlayedItems/{Id}` | 标记已看 / 未看 |
| POST / DELETE | `/Users/{UserId}/FavoriteItems/{Id}` | 收藏 / 取消 |
| POST | `/Users/{UserId}/Items/{Id}/HideFromResume` | 从续播里隐藏 |

这三条走 `PostForJsonAsync` / `DeleteForJsonAsync`：响应体是新的 `UserItemDataDto`，读得到就用，读不到不算失败。

## 媒体库

| 方法 | 路径 | 备注 |
| --- | --- | --- |
| GET | `/Library/VirtualFolders` | 「限定媒体库」选择框的来源；`Notifications.cs` 认这条返回的形状 |
| POST | `/Library/Refresh` | 扫描全部媒体库；条目菜单那一颗 |

2026-10-16 原生媒体库管理页退役，写侧（`/Library/VirtualFolders` 的 POST 一族：新建、`LibraryOptions`、`Name`、`Delete`、`Paths*`）、`/Library/VirtualFolders/Query`、`/Libraries/AvailableOptions`、`/Library/MediaFolders`、`/Library/SelectableMediaFolders`、`/ScheduledTasks*`、`/System/Configuration/{key}` 和整个 `/Environment/*` 目录浏览组都不再由客户端调用。

## 登录

| 方法 | 路径 | 备注 |
| --- | --- | --- |
| POST | `/Users/AuthenticateByName` | 登录，拿 token |
| GET | `/Users/Public` | 公开用户列表 |

2026-10-16 原生用户管理页退役，`/Users/Query`、`/Users/New`、`/Users/{Id}` 及其 `/Policy` · `/Password` · `/Delete` · `/Configuration/Partial`、`/Users/{sourceId}/CopyData`、`/Users/CopyDataOptions`、`/Users/{Id}/Connect/Link*`，以及 `/Auth/Providers` · `/Features?FeatureType=User` · `/Localization/ParentalRatings` · `/Channels` · `/Devices` 这几个编辑页选项来源都不再由客户端调用。

## 系统与通知

| 方法 | 路径 |
| --- | --- |
| GET | `/System/Info` · `/System/Info/Public` |
| GET | `/Notifications/Types` · `/Notifications/Services/Defaults` |
| POST | `/Notifications/Services/Test` |

2026-10-16 原生控制台与媒体库页退役，`/System/Configuration`、`/System/Restart`、`/System/Shutdown`、`/System/ActivityLog/Entries`、`/Sessions`、`/Localization/Cultures` · `/Localization/Countries` 都不再由客户端调用。

## Emby 媒体库控件与列表查询（2026-12-24，对齐 4.10.3.0 dashboard-ui）

真源：局域网 4.10.3.0 实服 `GET /openapi`、`/web/` 的 `dashboard-ui`（`modules/tabbedview/listcontroller.js`、`modules/common/itemmanager/baseitemcontroller.js`、`videos/videos.js`、`tv/tv.js`、`videos/trailers.js`、`modules/filtermenu/*`、`modules/viewsettings/*`、`modules/datagrid/datagrid.js`）。差分审计与 D1–D10 决策记录在 `work/emby-4.10.3.0-audit/Emby-4.10.3.0-媒体库控件差分审计.md`。以下参数均按实服只读探针与源码核对；`StudioIds`、`MinPremiereDate`、`GroupItemsIntoCollections` 在 4.10.3.0 规格内，`GenreIds` / `TagIds` / `ExcludeLocationTypes` 不在（登记进下方规格缺口）。

- **`IncludeItemTypes` 收窄**（`getQueryIncludeItemTypes` → `getDisplayItemTypes`）：Emby 电影库 `Movie`、电视剧库 `Series`、混合内容 `Movie,Series`；混合「类型」索引的 `GET /Genres` 不带 `IncludeItemTypes`（实服 32 vs 带类型 20）；Jellyfin/飞牛/Plex 保留原来的 `Movie,Video` / `Series,Video` / `Movie,Series,Video`。
- **集页 `ExcludeLocationTypes=Virtual`**（`videos/videostab.js` `getBaseQuery`）：仅 Emby 的「集」查询发送。
- **预告片签改走全域 Items**（`videos/trailers.js` `TrailersTab.isGlobalQuery=true`）：Emby 电影库「预告片」为 `GET Users/{UserId}/Items?IncludeItemTypes=Trailer&Recursive=true&MinPremiereDate=<UTC now-180d>`，**不带 `ParentId`**；`MinPremiereDate` 写成 `yyyy-MM-dd'T'HH:mm:ss.fff'Z'`（`Date.now()-15552e6` 即 180 天）。Jellyfin 仍走 `/Trailers?ParentId=…`。
- **类型 / 工作室 / 标签按 id 过滤**（`listcontroller.getQueryInfo`：`GenreIds`/`StudioIds`/`TagIds`）：面板可选值来自 `GET /Genres`、`/Studios`、`/Tags`，带同一 `ParentId`/`Recursive`/`IncludeItemTypes`；勾选后发 `GenreIds=id1,id2`（**逗号**）。旧存档只有名称或清单缺 id 时整组退回名称键 `Genres=名称|名称`（**竖线**，不可与逗号混用）；`Genres=名称1,名称2` 会被当成一个不存在的类型得 0 条。`GenreId`/`StudioId`（类型/平台下钻）同理优先发 `GenreIds`/`StudioIds`，无 id 时退回名称。实服只读核对：`Genres=动画|X` 与 `GenreIds=id1,id2` 同为 16 条；`TagIds` 无数据可验；`GenreIds`/`TagIds` 未入 OpenAPI。
- **分区签由库根 `Subviews` 决定**（`videos/videos.js` / `tv/tv.js` `getTabs`）：4.10.3.0 实服电影库 6=`movies,genres,movies,folders`、电视库 4=`series,playlists,collections,studios,genres,episodes,series,folders`、混合库 13269=`movies,series,playlists,collections,genres,folders`。`Subviews` 缺省时退回按库类型的固定名单。
- **视图设置按库×分区存**（`getSettingsKey` / `getViewSettings`）：网页端 `settingsKey` 如 `{libId}-1-videos`、`-trailers`、`-genres`、`-folders`、`-series`、`-collections`、`-studios`；Momoka 用 `identity:<sha>:<libId>[/section/<Section>]`，只有电影库「收藏」签与「影片」签共用同一个 settingsKey（网页端 `favorites` → `VideosTab`），收藏无存档时继承本库 Items 显示设置（不落盘），改过一次后独立保存；其余分区（如「集」默认只有标题）各有自己的 key 与默认值，不继承。
- **合集分组缺省关闭**（2026-12-31，公开 Emby Web 26.0.60）：`modules/tabbedview/listcontroller.js` 的 `getViewSettings` 只有读到已保存的字符串 `true` 才开启。`usersettings.get` 的第二参表示允许读服务端偏好，不是默认值；`modules/common/baselistcontroller.js` 只在开启时向查询加入 `GroupItemsIntoCollections=true`。Momoka 新建显示设置、缺字段旧配置与旧视图迁移均默认关闭，保留明确保存的开关值；关闭时仍显式发送 `false`，避免客户端在响应后过滤合集而破坏分页与计数。匿名静态源码保存在 `artifacts/collection-grouping/upstream/`，本次未连接真实服务器。
- **表格列头排序**（`modules/datagrid/datagrid.js`）：有 `column.sortBy` 的列头是按钮（`title/aria-label = 排序方式：{列名}`），当前列带方向图标；点同列翻转 `SortOrder`，点别列按该选项默认方向。`baseitemcontroller.js` 的 `getColumns` 里「集号」`EpisodeNumber` 为 `sortBy: null` 不可排；`AudioCodec` 列头有 `sortBy="AudioCodec,SortName"` 但排序菜单不收它。
- **筛选面板字段表**（`getVisibleFilters` + `baseitemcontroller.getAvailableFields`）：按 4.10.3.0 源码字段表裁剪；多类型页 `getDisplayPreset()=null` 只推 IsUnplayed/IsPlayed、IsFavorite、Is3D、Resolution、Containers、Years、Genres、Studios、Tags、OfficialRatings、HasOverview/IsLocked。4.10.3.0 的 `listcontroller.js` / `viewsettings.js` 没有「非管理员隐藏分组到合集」或「按筛选自动禁用分组」的逻辑（`supportsGroupIntoCollections()` 恒为 `true`，`getViewSettings` 直接读用户设置），Momoka 不另行加门控。

## 规格缺口

**客户端在用，但 `4.10.0.40` 规格未登记相应方法**。源码及离线测试只能证明请求形状，服务器支持情况须另有实测证据：

| 方法 | 路径 | 客户端位置 |
| --- | --- | --- |
| GET | `/Notifications/Services` | 通知服务列表，带 `UserId` query |
| GET / POST / DELETE | `/Notifications/Services/Configured` | 通知配置的读 / 存 / 删 |
| GET | `/Users` | 通知页的限定用户列表 |
| GET | `/Library/VirtualFolders` | 通知页的限定媒体库列表；规格登记了同路径的其他方法 |
| GET | `/Users/{UserId}/Items` · `/Items` · `/Genres` | query `GenreIds`、`TagIds`（逗号分隔 id）、`ExcludeLocationTypes`（集页 `Virtual`）在 4.10.3.0 OpenAPI 中未登记；按 4.10.3.0 dashboard-ui（`listcontroller.getQueryInfo`、`videostab.getBaseQuery`）发送，实服只读探针已核 `GenreIds` 并集与 `ExcludeLocationTypes=Virtual` 返回正常，`TagIds` 因实服 `/Tags` 为空未取得数据 |

规格里 `/Notifications/*` 只登记了 `Types`、`Admin`、`Services/Test`、`Services/Defaults`。通知选项的 `/Users` 和 `/Library/VirtualFolders` 返回列表；不要仅为匹配规格改成返回分页结果的 `/Users/Query` 或 `/Library/VirtualFolders/Query`。发现新缺口就补进这张表。

## 规格支持、当前客户端未采用的写法

这些是该版本规格中的备选或额外接口，不计入上面的当前调用清单：

| 方法 | 路径 | 与当前实现的区别 |
| --- | --- | --- |
| POST | `/Items/Delete` | 当前删除条目使用 `DELETE /Items/{Id}` |
| DELETE | `/Collections/{Id}/Items` | 当前仅实现加入合集的 POST 请求 |
| GET | `/Items/{Id}/CriticReviews` · `/Plugins` | 当前产品没有调用 |

## 容易猜错的

| 你可能会猜 | 实际 |
| --- | --- |
| 规格没有 `GET /Users`，所以服务器不支持 | 通知选项正在调用它；这是规格缺口。公开用户列表使用 `/Users/Public` |
| `/Items/{ItemId}/PlaybackInfo` | 实际路径 `/Items/{Id}/PlaybackInfo` 用于播放码率协商 |
| 章节图需要独立的 `/Images/Chapter/…` 规格条目 | 对应已有 `/Items/{Id}/Images/{Type}/{Index}`，`Type=Chapter`；参数名不同不改变路由 |
| 条目图片上传要转 Base64 | 当前条目图片发送原始字节；先核对实现与实测证据 |

## 校对方法

取规格：`GET {ApiBase}/openapi`，不需要凭据；先把 `API_BASE` 设为已核对、不含凭据的服务器基址，逐步检查退出码，下载失败时不要拿旧文件继续校对。然后按**结构和 HTTP 方法**对路径，不要按字面量 grep：参数名在两边不一样（见上）。规格里找不到时登记缺口和证据状态，而不是改成“规格里有的写法”。
