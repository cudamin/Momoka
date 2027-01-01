# Emby 媒体库封面与媒体卡片「更多」菜单差距矩阵

> 历史工作分支：`workbuddy/emby-card-menu`（基线 `9a45734f`；当时合入本地 master，合并提交 `c0eaf9cc`，本行不描述当前推送状态）
> 范围：§1–§8 为当时的 Emby 专项；§9 的菜单精简与分组涵盖影视共用入口，服务器转换仅 Emby。
> §1–§8 保留 2026-12-24/25 的差距分析、决定与验收证据。当前菜单以 §9 的最新决定为准。历史成功不替代本轮验证。生产菜单见 `src/Momoka.Core/Emby/ItemMenu.Emby.cs` 与 `src/Momoka.Shell/Views/ItemCommands*.cs`。

## 0. 一手材料与版本

| 材料 | 版本 / 出处 | 用途 |
| --- | --- | --- |
| Emby 官方网页端（hosted web app） | `https://app.emby.media/`，`data-appversion="26.0.60"` | `modules/itemcontextmenu.js`、`modules/commandprocessor.js`、`modules/common/itemmanager/baseitemcontroller.js`、`genericitemcontroller.js`、`modules/common/playback/playbackmanager.js`、`modules/missingepisodesdialog/missingepisodesdialog.js`、`modules/emby-apiclient/apiclient.js` |
| Emby Server | 4.10.3.0（历史核对版本） | 版本门：`Collections/{id}/Missing` ≥ 4.10.0.24；`Shows/Missing` ≥ 4.8.0.59/60；`resetmetadata` ≥ 4.8.0.30；`addtocollection` 对 BoxSet 在 < 4.11.0.25 不显示 |
| Emby OpenAPI 快照 | 4.10.0.40（2026-10-08，[接口清单](../.claude/skills/momoka-emby-api/references/endpoints.md)） | 端点/参数存在性 |
| Emby 官方 SDK 字典 | 4.10.2.0 `f8499bd9d0e356b8a204a27b142765494dc6f450` | `BaseItemDto.cs`（`CanDelete`/`CanDownload`/`CanEditItems`/`SupportsResume`/`SupportsSync`）、`ItemsQuery.cs`、`ItemsServiceApi.cs`（`StartItemId` 参数） |

本地副本：`work/emby-ref/`（已 git 忽略）。

**两个先决结论（纠正任务描述里的假设）：**

1. **Emby Web 26.0.60 没有 `canCopyStreamUrl`，菜单里也没有「复制串流 URL」命令。** `baseitemcontroller.js` / `commandprocessor.js` 只有 `copytoclipboard`（`ApiKey` 类型，复制密钥）与 `copydatatousers`；「复制串流地址」是第三方插件（如 embyWebAddExternalUrl）注入的功能。因此它不属于官方菜单对齐项；若仍要加，必须按红线单独拍板。
2. **Emby Web 菜单里没有独立的「媒体信息」项。** `modules/mediainfo.js` 只是详情页/卡片内嵌的媒体信息渲染组件。Momoka 已有详情页「媒体信息」表（`ItemDetail.MediaInfo`）。若要在卡片「更多」里加「媒体信息」弹窗，属于超出网页端的增强项，同样需要拍板。

## 1. 图例

| 标记 | 含义 |
| --- | --- |
| ✅ | 已对齐（Emby 分支的显隐/行为与网页端一致） |
| 🟡 | 已有底层实现，仅缺菜单入口或接线 |
| 🟠 | 缺失协议/弹窗/交互，或现有判定与网页端有偏差需修正 |
| 🔴 | 触及安全红线或产品取舍，需用户拍板 |
| ⚪ | 刻意保留的 Momoka 产品差异 / 一手材料无此项 / 不适用 |
| — | 网页端与 Momoka 都不显示 |

## 2. 表 A：条目类型 × 菜单命令

> 假设：已登录普通用户或管理员（按列分别判定），条目带标准 BaseItemDto 字段（`CanDelete`/`CanDownload`/`CanEditItems`/`SupportsResume` 由服务器返回），列表上下文（`options.playAllFromHere` 等卡片菜单常见开关打开）。权限细节见表 B。

| 命令（Emby Web id） | 电影 | 剧集 | 季 | 单集 | 合集 | 文件夹 | 媒体库卡 CollectionFolder | Emby Web 判据摘要 | Momoka 现状 / 缺口 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 播放 `resume`/`play` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | `canPlay`：Movie/Series/Season/BoxSet/Folder true；Episode 非 Virtual；CollectionFolder 非 boxsets/playlists/games | `Opening` 已有；媒体库只对视频库放行（音乐/直播/图书等 ⚪ 视频客户端边界） |
| 从头开始播放 `playfrombeginning` | 🟡 | 🟡 | 🟡 | 🟡 | 🟡 | 🟡 | — | 单条目且 `options.playFromBeginning`：`Series` 恒显示；其它类型 `UserData.PlaybackPositionTicks > 0` 时显示 | 仅详情页「更多」由 `restart` 注入「从头开始」；卡片菜单无入口。`ItemCommand.PlayFromBeginning` 枚举、批量 `PlaySelectedAsync` 的 `PlaybackChoice(...,0)` 已存在；`ItemCommands.Invoke` 无 case |
| 从这里开始全部播放 `playallfromhere` | 🟡 | 🟡 | 🟡 | 🟡 | 🟡 | 🟡 | ⚪ | `options.playAllFromHere` 且非 Program/Recording/TvChannel/Chapter；普通网格取当前已加载 DOM 卡片从点击项起，folders 上下文才走 `fetchData(StartItemId)` | 无菜单行。底层 `ItemBatchPlayback.CollectAsync` + `UserPlaybackQueue` + `PlayAsync` 已有；缺列表上下文参数与 Emby 专属行（推荐方案见 §5） |
| 下一项播放 / 加入播放队列 `queuenext`/`queue` | 🟡 | — | — | 🟡 | — | — | — | `canQueue`：当前有播放器且 `canPlay` 且 `MediaType` 可播（Series/Season/BoxSet/Folder/CollectionFolder 的 `MediaType` 为 null → 不显示） | `AddQueueRows` 已实现「下一项播放/追加到队尾/本次播放队列」，但排在菜单末尾（「删除」之后），与网页端紧跟播放组不同；且是 Shell 直插行，未走 `ItemMenu.Allows/Supports`。「本次播放队列」子菜单是 Momoka 自有 ⚪ |
| 随机播放 `shuffle` | — | 🟡 | 🟡 | — | 🟡 | 🟡 | ✅ | `(IsFolder \|\| MusicArtist/MusicGenre)` 且 `CollectionType !== livetv` 且 `canPlay` | 仅媒体库卡有「随机播放」（`PlayLibraryAsync(shuffle:true)`）；剧/季/合集/文件夹缺行。`ItemBatchPlayback.CollectAsync` 与洗牌逻辑已有 |
| 添加到合集 `addtocollection` | ✅ | ✅ | ✅ | ✅ | 🟠 | ✅ | — | 非 invalid 类型且 `canEditInternal(item,user)`；**BoxSet 在服务器 < 4.11.0.25 时被加入 invalidTypes** | Momoka 用 `ItemCollections.CanManage`（Emby：`CanEditItems` 优先，否则 `CanManageCollections`=管理员）；BoxSet 在 4.10.3.0 上仍显示（缺服务器版本门）。交互：网页端子菜单选合集，Momoka 弹 `CollectionDialog`（功能等价，交互形态差异） |
| 加入播放列表 `addtoplaylist` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | 排除 Program/TvChannel/Timer/SeriesTimer/VirtualFolder/ActiveSession/Chapter、未完成录制、Game、livetv/playlists 集合；`IsFolder` 或音乐类型之外还须 `MediaType` 非空 | `ServerPlaylistItems.CanAddVideo/CanAddContainer` 基本对齐；仅 Movie/Episode 未校验 `MediaType` 非空（边界，可顺手补）。媒体库只放视频库/合集库（其它库 ⚪） |
| 添加到收藏 / 取消收藏 `favorite`/`unfavorite` | ✅ | ✅ | 🟠 | ✅ | ✅ | 🟠 | — | `canRate`：须有 `UserData`；排除 Program/Timer/SeriesTimer/CollectionFolder/UserView/Channel/**Season**/Studio/**Folder**/Tag | Momoka `UserState` 按 `TracksUserState`（Season/Folder 为 true）→ 季和文件夹多出收藏行；卡片悬停收藏键同源（`CardItem.CanFavorite`） |
| 标记已观看 / 未观看 `markplayed`/`markunplayed` | ✅ | ✅ | ✅ | ✅ | 🟠 | ✅ | ✅ | `canMarkPlayed`：`SupportsResume` → true；Series/Season/Folder → true；CollectionFolder 非 boxsets/playlists/music → true；MediaType Video → true；BoxSet（MediaType null）→ false | Momoka 对 BoxSet 也显示（`TracksUserState` true）。另外 Momoka 对续播条目同时显示「标记为已观看」与「标记为未观看」（2026-10-15 用户令）⚪，网页端按 `Played` 只显示一条 |
| 多选 `multiselect` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | `options.multiSelect && !layoutManager.tv`，所有类型 | 媒体库页由 `LibraryPage.SelectionCallback` 判断当前卡片能否进入多选。`ItemMenu.For` 将「多选」放在用户状态之后、组织之前，用户点击 `LibrarySelectItem` 时，`ItemCommands` 再次核对资格并选中当前卡片。主页与详情页不提供此入口。 |
| 转到剧集 `series` | — | — | 🟡 | ✅ | — | — | — | `options.showSeries !== false` 且类型为 Episode **或 Season** | Momoka `Navigation` 只给 Episode 且 `SeriesId` 非空；Season 缺行。`OpenSeries` handler 已存在（`item.SeriesId`），仅缺判据放宽 |
| 转到季 `season` | — | — | — | 🟠 | — | — | — | `options.showSeason !== false && Episode && item.SeasonId` | 无入口；缺打开季详情页的动作接线（`IShellActions` 目前只有 `OpenItem(EmbyItem)`） |
| 下载 `download`/`synclocal` | 🟠 | ⚪ | ⚪ | 🟠 | — | — | — | `canDownload`：`item.CanDownload && appHost.supports("filedownload")`；Sync 可用时走 `synclocal` | Momoka 只按账号策略 `CanDownload != false` 且 `IsFile \|\| IsEpisodeSet`：剧/季按账号策略是既有决定（PROGRESS-2026-10，⚪）；电影/单集忽略条目 `CanDownload=false`（且 `EmbyItem` 未解析 `CanDownload`）→ 🟠 |
| 编辑元数据 `edit` | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | — | `canEditInternal`：`CanEditItems != null` 时直接取该值；否则要求管理员且类型不在排除表（CollectionFolder 排除、Person 允许） | Momoka 只看 `IsAdministrator != false`，忽略 `CanEditItems`（模型已有 `CanEditItems` + `PermissionReadRevision` 代次保护）→ 管理员遇到 `CanEditItems=false` 仍显示；非管理员遇到 `CanEditItems=true` 被误藏 |
| 修改封面图 / 编辑图像 `editimages` | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | ✅ | Photo 排除；CollectionFolder 等要求管理员；其它走 `canEditInternal` | 媒体库卡管理员 ✅；其余忽略 `CanEditItems`（同上）。人物「修改照片…」保持 |
| 搜索字幕 / 编辑字幕 `editsubtitles` | 🟠 | — | — | 🟠 | — | — | — | 须 `MediaType Video`（排除 TvChannel/Trailer/Program、LocationType Virtual、未完成录制）或 Audio；`EnableSubtitleDownloading \|\| EnableSubtitleManagement` 为 true 时 `canEditInternal(item,user,checkAdmin:false)`；两者均为 null 时 `canEditInternal(item,user)`（需管理员）；均为 false 时 false | Momoka `IsFile && CanManageSubtitles`：策略位判定基本对齐；差异：Trailer（不在本表 7 类内）、Virtual 位置未排除、忽略 `CanEditItems=false`（应连管理员也隐藏）。`SubtitlesAsync`/`SubtitleDialog` 已有 |
| 删除 `delete` | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | — | `canDelete`：`item.CanDelete === true` 才放行（其余类型分支不适用于本表 7 类） | Momoka 只看 `CanDeleteContent != false`，忽略 `item.CanDelete`（批量 `ItemBatch.CanDelete` 已同时核对两者与权限代次，单卡菜单未同步）→ 条目 `CanDelete=false` 时仍显示 |
| 识别 `identify` | ✅ | ✅ | — | — | ✅ | — | — | Movie/Trailer/Series/Game/BoxSet/Person/Book/MusicAlbum/MusicArtist/MusicVideo 且管理员 | `ItemIdentify.Supports` + 管理员，已对齐 |
| 移除识别 `resetmetadata` | ✅ | ✅ | — | — | ✅ | — | — | `Type !== Person && canIdentify`（服务器 ≥ 4.8.0.30） | `ItemIdentify.SupportsRemoval` + 管理员，已对齐；`ResetMetadataAsync` + 确认框已有 |
| 刷新元数据 `refresh` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | 管理员；排除 CollectionType livetv/boxsets；排除 Timer/Program/TvChannel 等；BoxSet 条目本身（CollectionType null）允许 | 管理员且（非库或 `CanRefreshLibrary`），已对齐；缺 `item.Id` 空值检查（边界） |
| 扫描媒体库文件 `scan` | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | 🟠 | ✅ | `canScanLibraryFiles`：非 Playlist/Genre/MusicGenre/GameGenre/Channel/MusicArtist/**BoxSet**，且 `canRefreshMetadata && item.IsFolder`；执行 `Items/{id}/Refresh`（Recursive=true, Default/Default） | Momoka：媒体库卡已是 `ScanLibraryFiles`（✅）；其它非人物条目一律显示整机 `ScanLibrary`「重新扫描媒体库」（`Library/Refresh`）。与网页端差异：电影/单集/合集不应有；剧/季/文件夹应是单条 `ScanLibraryFiles`。`ScanLibraryFilesAsync` 已存在，只差判据与 switch 接线 |
| 查看遗漏集 `showmissingepisodes` | — | ✅ | ✅ | — | — | — | — | Series（服务器 ≥ 4.8.0.59）、Season（≥ 4.8.0.60） | `ViewMissingEpisodes` + `MissingEpisodesAsync` + `GetMissingEpisodesAsync`（`Shows/Missing`）已对齐 |
| 查看遗漏项 `showmissingitems` | — | — | — | — | 🟠 | — | — | BoxSet（服务器 ≥ 4.10.0.24）；`getMissingCollectionItems` → `GET Collections/{id}/Missing` | 无菜单行、无协议方法、弹窗标题/内容无 BoxSet 变体（`ShowMissingEpisodes` 只面向剧/季遗漏集） |
| 从继续观看移除 `removefromresume` | ✅ | — | — | ✅ | — | — | — | `options.removeFromResume`（通常仅继续观看上下文）；执行 `removeFromResume` | Momoka `HideFromResume`（`HasResumePosition` 时显示，`Users/{id}/Items/{itemId}/HideFromResume`）已对齐 |
| 从接下来移除 `removefromnextup` | — | — | — | 🟠 | — | — | — | `options.removeFromNextUp`；执行 `removeFromResume` | 无入口（低优先；Momoka 有 Next Up 查询但无单条移除接线） |
| 转换 `convert` | ⚪ | ⚪ | ⚪ | ⚪ | ⚪ | ⚪ | ⚪ | `canConvert` 且 `options.convert` | 此表为 2026-12-24 分析时状态；2026-12-30 已决定恢复的范围与权限见 §9.3 |
| 复制串流 URL（第三方插件） | 🔴 | 🔴 | 🔴 | 🔴 | 🔴 | 🔴 | 🔴 | **Emby Web 26.0.60 无此命令**；第三方插件会带 `api_key` | 触及 `docs/rules/安全与凭据.md` 红线；`EmbyUrl.Stream` 本身不带 `api_key`（播放经代理头 `X-Emby-Token`），直接复制出去在浏览器不可用。需拍板（见 §6） |
| 媒体信息弹窗 | 🔴 | 🔴 | 🔴 | 🔴 | 🔴 | 🔴 | 🔴 | **Emby Web 菜单无此项**；`mediainfo.js` 只是详情页组件 | Momoka 详情页已有 `ItemDetail.MediaInfo` 表；若加卡片菜单弹窗需按需详情请求（见 §5 原型 2），属于增强项，需拍板 |

### 2.1 现有菜单的额外差异（非缺行，但影响对齐）

| 项 | Emby Web 26.0.60 | Momoka 当前 | 归类 |
| --- | --- | --- | --- |
| 菜单分组顺序 | 播放组（播放/从头/从这里/队列/随机）→ 合集/播放列表 → 收藏 → 已看 → 多选 → 下载/转换 → 编辑/图像/字幕 → 删除 → 识别/移除识别 → 刷新/扫描 → 移除续播/接下来 | Opening → 遗漏集 → 用户状态 →（多选）→ 组织 → MoviePilot → 元数据 → 导航 → 删除。`ItemMenu.Join` 只在非空分组间加一条分隔线，Shell 把「本次播放队列」放在末尾 | 🟠/🔴（MoviePilot/AniBT 位置见 §6 问题 3） |
| 分隔线 | 网页端按 `needsDivider`/`dividerAfter` 生成 | `ItemMenu.Join` 保证无首尾/连续线 | ✅ 机制已对齐，新增行必须继续走 `Join` |
| 每行图标 | 网页端有图标表 | `ItemCommands.Glyph.Of` 全覆盖，新增命令需补 glyph | 🟡（新命令补登记） |
| 文案长度 | 中文原词（如「从这里开始全部播放」9 字） | 2026-10-27 用户令每行 ≤7 字，弹表项以「…」结尾 | 🔴（见 §6 问题 2） |
| MoviePilot / AniBT 分组 | 无（网页端不认识） | 菜单中部固定一段：MP 搜索字幕 / 搜索其他版本(子菜单) / 重新整理(子菜单) / 媒体管理(子菜单) | 🔴（见 §6 问题 3） |
| 媒体库卡「打开」 | 无（网页端点库卡进库页） | 有「打开」；这是 Momoka 进库页的入口 | ⚪ 保留 |
| 详情页「从头开始」「预告片」 | 无（网页端在详情页按钮上） | 详情页「更多」由 Shell 注入（无 Tag，不进 Core 矩阵） | ⚪ 保留 |

## 3. 表 B：权限位 × 判定矩阵

| 权限位 / 判定 | Emby Web 26.0.60 行为 | Momoka 当前行为 | 结论 / 缺口 |
| --- | --- | --- | --- |
| 管理员 `IsAdministrator=true` | 编辑元数据/编辑图像/识别/移除识别/刷新/扫描/添加到合集按 `canEditInternal`；媒体库编辑图像需管理员；字幕按策略位；删除看 `item.CanDelete`；下载看 `item.CanDownload` | 编辑/封面/识别/移除识别/刷新/扫描看 `IsAdministrator != false`；合集看 `CanManageCollections`（Emby = 管理员）；字幕看策略位；删除看 `CanDeleteContent`；下载看 `CanDownload` | 🟠 `CanEditItems` 覆盖未参与；`item.CanDelete`/`item.CanDownload` 未参与；扫描范围偏差 |
| 非管理员 `IsAdministrator=false` | 编辑/封面/合集默认隐藏（`CanEditItems=true` 时放行）；字幕在 `EnableSubtitleDownloading \|\| EnableSubtitleManagement` 为 true 时经 `canEditInternal(checkAdmin:false)` 放行；播放/队列/收藏/已看/播放列表可用；删除看 `item.CanDelete` | 管理项隐藏；字幕策略位判定一致；播放/收藏/已看/播放列表可用；删除看 `CanDeleteContent`（若账号策略 true 但条目 `CanDelete=false` 仍显示） | 🟠 `CanEditItems=true` 时编辑/封面/合集未放行；`CanEditItems=false` 时字幕未隐藏；删除/下载条目位缺失 |
| `CanDownload` | `item.CanDownload`（DTO 字段） | 账号策略 `EnableContentDownloading`，null 未知照旧显示；剧/季刻意按账号策略 | 🟠 电影/单集补 `item.CanDownload=false` 收起；剧/季保持 ⚪ 既有决定 |
| `CanDeleteContent` | 不直接读该策略位；由服务器下发的 `item.CanDelete` 体现 | 只看 `CanDeleteContent != false` | 🟠 Emby 分支改为：`item.CanDelete == false` 隐藏；`true` 且权限代次一致放行；null 回退策略位（未知仍显示） |
| `CanManageSubtitles` | `EnableSubtitleDownloading \|\| EnableSubtitleManagement`：true → `canEditInternal(checkAdmin:false)`；两者 null → `canEditInternal`（管理员）；两者 false → 隐藏 | `ToPermissions` 合并为一位：true / false / null；`CanManageSubtitles` 判定一致 | ✅ 基本对齐；随 `CanEditItems`/Virtual/Trailer 修正 🟠 |
| `CanManageCollections` | 无独立策略位，走 `canEditInternal`（`CanEditItems` 优先，否则管理员） | Emby：`ItemCollections.CanManage` = `CanEditItems`（代次一致时）否则 `CanManageCollections ?? IsAdministrator != false`；`ToPermissions` 把 Emby 的 `CanManageCollections` 设为 `IsAdministrator` | ✅ 与 `canEditInternal` 等价；仅需在菜单判定里补齐 `CanEditItems` 代次规则（与 `ItemCollections.CanManage` 共用） |
| `null` 未知（策略未探测/旧服务器） | 条目字段缺失时：`canDelete`/`canDownload` 视为 false；`canEditInternal` 回退管理员 | 所有权限位 null 时照旧显示，由服务器最终拒绝（现有测试固定该行为） | ⚪ 刻意保留（Momoka 的安全/体验决定）；与网页端「缺字段即隐藏」不同，需在文档注明 |

## 4. 四类归类清单

### 4.1 已有且已对齐（✅）

- 播放 / 打开 / 详细信息、媒体库卡播放与随机播放、打开所属剧集（单集）
- 添加到合集 / 加入播放列表（主判据；仅 BoxSet 版本门、MediaType 空值边界例外）
- 添加到收藏（电影/剧集/单集/合集）、标记已观看/未观看（除 BoxSet 与既有双行决定）
- 多选（媒体库页；2026-11-12 已接入 `SelectionCallback`）
- 识别 / 移除识别 / 刷新元数据 / 查看遗漏集（剧/季）
- 从继续观看移除
- 媒体库卡：扫描媒体库文件、修改封面图（管理员）、刷新元数据、加入播放列表（视频库/合集库）

### 4.2 已有底层实现、仅缺封面菜单入口或接线（🟡）

| 项 | 可复用的底层 | 缺什么 |
| --- | --- | --- |
| 从头开始播放（卡片菜单） | `ItemCommand.PlayFromBeginning`、`PlaybackChoice(...,0)`、批量 `PlaySelectedAsync`、详情页 `restart` | Emby 专属菜单行 + `ItemCommands` 分发（`shell.PlayAsync(item, choice: 从头)`）；条件：Series 恒有，其余有续播进度时 |
| 从这里开始全部播放 | `ItemBatchPlayback.CollectAsync`、`UserPlaybackQueue`、`IShellActions.PlayAsync` | 列表上下文参数（LibraryPage/DetailPage 传入已加载卡片切片）、Emby 专属行与处理、卡片回收/账号切换守卫 |
| 随机播放（剧/季/合集/文件夹） | `ItemBatchPlayback.CollectAsync` + `PlayLibraryAsync` 的洗牌逻辑 | 容器条目行与通用处理（Emby 专属，仅 IsFolder 且非直播库） |
| 转到剧集（季） | `OpenSeries` handler、`EmbyItem.SeriesId` | `Navigation` 判据放宽到 Season |
| 扫描媒体库文件（剧/季/文件夹） | `EmbyClient.ScanLibraryFilesAsync`、`ItemCommands.ScanLibraryFilesAsync` | Emby 分支把整机 `ScanLibrary` 换成按条目 `ScanLibraryFiles`（并移除电影/单集/合集的扫描行） |
| 队列行顺序与判定 | `AddQueueRows`、`SessionPlaybackQueue.Supports` | Emby 分支把队列行并入播放组（Core 或 Emby 专属装配），并让显隐/执行共用 `ItemMenu.Allows/Supports` |
| 收藏 / 已看 / 字幕 / 删除 / 编辑 / 封面的判据收紧 | `CanEditItems` + `PermissionReadRevision`、`ItemBatch.CanDelete`、`EmbyItem.CanDelete`、`MediaType/LocationType` | 在 Core 判定中为 Emby 分支补齐（不改 Jellyfin/FnNas/Plex 分支） |
| 多选（主页/详情页） | `LibraryPage` 多选与批量工具栏 | 产品边界：主页行非同质列表、详情页单条目 → 默认不做（⚪） |

### 4.3 缺失协议/弹窗/交互，需补齐（🟠）

| 项 | 缺什么 | 备注 |
| --- | --- | --- |
| 查看遗漏项（合集 BoxSet） | `EmbyClient.GetMissingCollectionItemsAsync` → `GET Collections/{id}/Missing`（≥ 4.10.0.24，参数 `UserId/ParentId/ImageTypeLimit/EnableImageTypes/Fields=Overview` + 分页）；菜单行 `ViewMissingItems`；弹窗 BoxSet 标题/无「特别篇/未播出」开关（网页端对 BoxSet 隐藏该行开关） | `ShowMissingEpisodes` 表可复用，需按 BoxSet 分支调整标题与筛选行 |
| 转到季（单集） | 打开季详情页的动作（`IShellActions` 新增 `OpenSeason` 或构造季条目交给 `OpenItem`） | 需要 `SeasonId`（`EmbyItem` 已有） |
| 从接下来移除（单集，低优先） | 菜单行与接口接线 | 网页端 `removefromnextup` 与 `removefromresume` 执行同一动作；Momoka 目前只有 `HideFromResume` |
| 条目字段解析 | `EmbyItem` 增加 `CanDownload`、`SupportsResume`（`BaseItemDto` 标准字段，非 `Fields` 门控） | 供下载/从头播放/已看判定使用 |
| 扫描判据/执行修正 | 见 4.2 | 涉及现有测试断言更新（`ItemMenuTests` 中多处「重新扫描媒体库」） |
| 删除/编辑/封面/字幕判据 | 见 4.2 | 涉及 `CanEditItems` 代次、`CanDelete`、`LocationType` |
| BoxSet 合集添加版本门 | 服务器 < 4.11.0.25 隐藏「添加到合集…」 | 需要读取 `EmbyConnection.ServerVersion`（已有）比较版本 |
| 收藏隐藏（季/文件夹） | Emby 分支 `UserState` 排除 Season/Folder 收藏；同步卡片悬停收藏键需评估 | 卡片键是共享代码，若只改菜单会与卡面按钮不一致，需一并考虑 Emby 分支 |

### 4.4 触及安全红线或产品取舍，需拍板（🔴）

| 项 | 问题 | 选项 |
| --- | --- | --- |
| 复制串流 URL | Emby Web 26.0.60 无此功能（第三方插件带 `api_key`）；Momoka `EmbyUrl.Stream` 不带凭据，直接复制无法在浏览器播放；`docs/rules/安全与凭据.md` 禁止凭据进 URL/日志/报告 | A. 不提供（推荐，官方网页端也没有）；B. 仅复制不含令牌的地址（`Static=true` 原始地址，需说明需 `X-Emby-Token` 头才能播放）；C. 显式风险确认后把令牌拼进 URL 复制（需评估是否突破红线/是否走例外台账） |
| 菜单文案 | 2026-10-27 用户令：每行 ≤7 字，弹表项「…」结尾；Emby 中文原词有 9 字（「从这里开始全部播放」） | A. 严守 ≤7 字约定（推荐：新行用「从头播放」「从这里播放」「扫描媒体库文件」等）；B. 全部按 Emby 原词；C. 仅新增行用 Emby 原词，旧行不动 |
| MoviePilot / AniBT 分组 | 网页端没有这些项；Momoka 目前固定排在组织段与元数据段之间 | A. 保持在原生段之后（元数据之后/删除之前）作为独立尾段（推荐，最小侵入）；B. 保持现状（组织段之后）；C. 仅当开启时插在原生段末尾并加分隔线；D. 其他 |
| 差异对齐策略（含媒体信息弹窗） | 现有 Momoka 增强（整机扫描、双行已看、季/文件夹收藏等）与网页端冲突 | A. 严格对齐网页端（Emby 分支隐藏网页端没有的项；新增「媒体信息」按需详情弹窗作为 Momoka 增强）；B. 只补缺不删已有；C. 严格对齐且不加「媒体信息」菜单项 |

## 5. 技术原型实测与推荐

原型工程：`work/emby-menu-proto/`（独立控制台，引用真实 `Momoka.Core`；匿名离线假传输，无真实服务器/凭据/播放）。运行命令：

```
$HOME/.dotnet/dotnet.exe run --project work/emby-menu-proto/EmbyMenuProto.csproj -c Release
```

### 5.1 「从这里开始全部播放」：复用已加载列表 vs 服务端 StartItemId

模拟：媒体库 500 项，页面已加载 100 项，右键第 41 项（index 40），显示顺序 Name 升序；假传输 RTT 60ms。

| 方案 | 队列项数 | 请求数 | 传输字节 | 实测耗时 | 顺序正确性 | 覆盖范围 |
| --- | --- | --- | --- | --- | --- | --- |
| A. 复用已加载卡片切片 | 60 | 0 | 0 | 0ms | 与屏上完全一致 | 已加载的 60 项（未加载的 400 项不入队） |
| B. 服务端 `StartItemId` 单请求（Limit=1000） | 460 | 1 | 52,474 | 75ms（含假 RTT 60ms） | 查询条件完整时 460/460 正确 | 全量 460 项 |
| B. 服务端 `StartItemId` 分页（每页 100） | 460 | 5 | 52,610 | 448ms | 正确 | 全量 460 项 |
| B. 倒序屏漏带 `SortBy/SortOrder` | 460 | 1 | — | — | **错位 460/460** | — |
| B. 起点条目已失效（`StartItemId` 不在列表） | 0 | 1 | — | — | 空结果，需回退/提示 | — |
| 对照：列表首屏 `GetItemsAsync` | 100 | 1 | 11,434 | — | — | — |

**一手依据**：Emby Web `commandprocessor.js` 的 `playAllFromHere` 对普通网格就是取当前 DOM 卡片（`cards = parent.querySelectorAll(...)`）从点击卡起往后入队，不请求服务器；只有 `folders` 上下文 / `indexOnStartItemId` / playback、played monitor 时才走 `fetchData` 带 `StartItemId` 的全量查询。

**推荐：方案 A（复用已加载列表）为主**，理由：
1. 与 Emby Web 普通网格行为一致；
2. 0 请求、0 延迟、顺序天然等于用户所见（含排序、筛选、字母前缀、分组）；
3. 方案 B 需要完整复刻当前查询条件，漏一个 `SortOrder` 就整列错位（原型 460/460 错位）；分页还要 5 次往返；`StartItemId` 失效时返回空集需额外回退；并且会把队列拉长到用户未滚动到的条目，与「从这里开始」的直觉（从当前这排往后）不完全一致。
4. 队列收集仍走 `ItemBatchPlayback.CollectAsync`：纯电影/单集列表零网络；若列表中含剧/季/合集，才按需展开子项（与批量播放同一收集器）。
5. 仅当存在列表上下文（`LibraryPage` 的 `Cards` / 详情页集列表）时显示该行；主页各排不是同质列表，不显示。

**未覆盖/边界**：真实服务器上 Emby `StartItemId` 的排序语义、`Limit=0` 行为未实测（本次仅按 SDK/网页端调用方式模拟）；方案 A 在「已加载 100 / 共 500」时队列只到已加载末尾，与网页端一致，但用户若期望播完整个库，可后续做「队列末尾自动续页」增强（不建议首版做）。

### 5.2 「媒体信息」：复用列表 DTO vs 按需请求详情

模拟：电影条目（1 视频流 HEVC Main 10 4K HDR、2 音频、3 字幕、4.2GB、mkv、12 章节、Tags/Studios/ProviderIds），假传输按 Emby `Fields` 语义门控返回；`ItemDetail.MediaInfo` 用真实生产代码渲染。

| 数据来源 | 请求数 | 响应字节 | MediaSources | Path | Tags | Studios | ProviderIds | 媒体信息表行数 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 列表 DTO（`EmbyFields.Browse`，100 项首屏） | 1 | 170,118（单项均摊 1,701） | 0 | 无 | 5 | 0 | 0 | **1 行占位**（「服务器没有返回可播放的媒体源」） |
| 按需详情（`EmbyFields.Detail`，单项） | 1 | 3,784 | 1 | 有 | 5 | 1 | 2 | **14 行**（文件/格式/大小/时长/分辨率/码率/HDR/色深/音频×2/字幕/路径/标签） |
| 按需文件（`EmbyFields.Files` = MediaSources,Path，单项） | 1 | 1,536 | 1 | 有 | 0 | 0 | 0 | 13 行（缺「标签」行） |

**结论**：
- 列表 DTO 完全填不出媒体信息表（缺 `MediaSources`/`Path`，流信息全无）→ **必须按需请求**。
- 按需 `Detail` 单项 1 请求、约 3.8KB（合成数据量级；实际随音轨/字幕/章节数变化），完整覆盖 `ItemDetail.MediaInfo` 所需字段；若只要媒体信息表，可新增专用字段集 `EmbyFields.MediaInfo = "MediaSources,Path,Tags"`（约 1.7KB，比 Detail 更省且保留「标签」行）。
- 若把 `MediaSources` 塞进列表：每项约 +2,083 字节，100 项首屏约 +203KB（首屏 166KB → 约 369KB，翻倍以上），且列表根本用不上 → **不采用**。
- 弹窗链路需处理：卡片回收（`card.IsCurrent` + 身份核对）、账号切换（`scope.IsAvailable`/`UserStateOwner`）、权限快照变化、迟到响应丢弃（沿用 `ItemCommands.Server.cs` 的 `PageIsCurrent`/owner 模式与 `CancellationTokenSource` 关闭取消）。

## 6. 用户拍板结论（2026-12-24）

1. **「复制串流URL地址」凭据处理 → 不提供。** Emby Web 26.0.60 官方无此命令；不新增复制入口，不复制带 `api_key` 或 `X-Emby-Token` 的地址，不触及 `docs/rules/安全与凭据.md` 红线。
2. **菜单中文文案 → 严守 ≤7 字约定。** 新增行用「从头播放」「从这里播放」「下一项播放」「追加到队尾」「打开所属季」「查看遗漏项」「媒体信息」「扫描媒体库文件」等，不照抄 Emby 中文原词（如 9 字的「从这里开始全部播放」）。
3. **MoviePilot / AniBT 分组 → 保持现状。** 继续固定在组织段之后、元数据段之前，不改位置、不改显隐规则。
4. **差异对齐策略 → 严格对齐 + 弹窗。** Emby 分支按网页端收紧：电影/单集/合集去掉整机扫描，剧/季/文件夹改单条「扫描媒体库文件」；季/文件夹隐藏收藏；BoxSet 隐藏已看；保留既有用户令（续播条目双行已看、剧/季下载按账号策略）；另加「媒体信息」按需详情弹窗（专用字段集 `EmbyFields.MediaInfo = "MediaSources,Path,Tags"`，原型实测约 1.7KB）。

## 7. 实现时需要同步的现有断言/文档（预估）

- `tests/Momoka.Tests/ItemMenuTests.cs`：多处 Emby 断言（「重新扫描媒体库」出现在电影/剧/单集/合集/文件夹；媒体库卡 `Jellyfin` 与 `Emby` 差异；下载/删除/编辑/收藏等）。
- `tests/Momoka.Tests/AcrylicControlsTests.cs`：主页三处 `presenterStyle: ...EgDetailMenuPresenterStyle` 接线断言与 `ItemCommands.Show(...)` 全文匹配（新增参数会改签名匹配）。
- `src/Momoka.Shell/Views/HomePage.MenuRead.cs`：`ItemCommands.Build` 与 `ItemMenu.For` 行数/内容对账（新增 Emby 行/上下文参数需同步）。
- `docs/开发与验证.md`、`docs/前端一致性.md`、`PROGRESS.md` 按改动面更新。
- 新增 Emby 矩阵测试（Core）与从 `PosterCard` 入口驱动真实 `MenuFlyout` 的夹具测试（参考 `Momoka.ItemUserStateOrderTests` 的真实源夹具模式）。

## 8. 实现结果对照（拍板后）

### 8.1 Core（`src/Momoka.Core`）

| 项 | 落点 | 结果 |
| --- | --- | --- |
| Emby 专属装配 | `Emby/ItemMenu.Emby.cs` 的 `EmbyFor` 与各 `Emby*` 分段 | 菜单顺序：播放组（播放/打开、详细信息、从头播放、从这里播放、下一项播放、追加到队尾、随机播放）→ 遗漏项（查看遗漏集 / 查看遗漏项）→ 用户状态 → 组织（合集/播放列表/下载）→ MoviePilot/AniBT（保持现状）→ 元数据（编辑/封面/字幕/识别/移除识别/刷新/扫描媒体库文件/媒体信息）→ 导航（打开所属剧集 / 打开所属季）→ 删除。全部分段仍经 `ItemMenu.Join`，无首尾/连续分隔线。 |
| 新命令 | `ItemCommand` 新增 `ViewMissingItems`、`MediaInfo`、`OpenSeason`、`PlayAllFromHere`、`PlayNext`、`AppendToQueue` | `Allows` / `Supports` 同步分支，显示与点击共用同一判定；`For` 两重载新增 `listContext`、`canQueue`、`serverVersion`（Emby 之外分支传默认值，行为不变）。 |
| 条目字段 | `EmbyItem.CanDownload`、`EmbyItem.SupportsResume`（`bool?`） | 供下载、从头播放、已看判定；服务器未答时退回既有账号策略/类型判断（未知照旧显示）。 |
| 媒体信息字段集 | `EmbyFields.MediaInfo = "MediaSources,Path,Tags"` | 只在点开弹窗时按需 `GetItemAsync(itemId, fields: MediaInfo)`；列表 DTO 不塞 `MediaSources`。 |
| 合集遗漏项协议 | `EmbyClient.GetMissingCollectionItemsAsync` | `GET Collections/{id}/Missing`，参数 `UserId/ParentId/ImageTypeLimit=1/EnableImageTypes=Primary,Backdrop,Thumb/Fields=Overview/Limit=500`；仅 Emby 连接（`RequireEmby`）。 |
| 遗漏项文案 | `ItemDetail.MissingHeading` BoxSet 变体 | 空态「这个合集没有遗漏的项目」；非空「《名称》 · 共 N 项遗漏」。 |
| 判据收紧（Emby 分支） | `EmbyCanEditItem` / `EmbyCanEditMetadata` / `EmbyCanEditImage` / `EmbyCanManageSubtitles` / `EmbyCanDelete` / `EmbyCanDownload` / `EmbyCanFavorite` / `EmbyCanMarkPlayed` / `EmbyCanScan` / `CanPlayFromBeginning` / `CanPlayAllFromHere` / `EmbyCanShuffle` / `EmbyCanShowMediaInfo` | 电影/单集/合集无扫描行；剧/季/文件夹为单条「扫描媒体库文件」；季/文件夹无收藏；BoxSet 无已看；`CanEditItems` 明确值优先（代次过期退回管理员）；删除/下载看条目位；剧/季下载仍按账号策略；续播条目双行已看保留。版本门：`Collections/{id}/Missing` ≥ 4.10.0.24、BoxSet 添加到合集 ≥ 4.11.0.25、移除识别 ≥ 4.8.0.30；版本未知时放行。 |

### 8.2 Shell（`src/Momoka.Shell`）

| 项 | 落点 | 结果 |
| --- | --- | --- |
| 命令处理 | `Views/ItemCommands.Emby.cs`、`ItemCommands.EmbyLists.cs` | 从头播放（`PlaybackChoice(..., 0)`，剧集带集列表）、从这里播放（`ItemBatchPlayback.CollectAsync` + `UserPlaybackQueue`，按列表顺序从点击卡起）、下一项播放/追加到队尾（`SessionPlaybackQueue`）、打开所属季（`GetItemAsync` 取季条目后 `OpenItem`）、合集遗漏项（取清单交 `IShellActions.ShowMissingEpisodes`）。每步核对卡片当前身份、来源可用与权限快照，迟到响应丢弃。 |
| 菜单行与图标 | `Views/ItemCommands.cs`、`ItemCommands.Queue.cs` | 新增 case 与 `Glyph.Of` 映射；队列两行移入 Core 播放组，Shell 只保留 Momoka 自有的「本次播放队列」子菜单。 |
| 多选位置 | `Emby/ItemMenu.Emby.cs`、`Emby/ItemMenu.cs`、`Views/ItemCommands.cs` | Emby 和 [Jellyfin](Jellyfin封面菜单.md) 都把「多选」单独成组。没有用户状态行时，它仍排在「添加到合集」等操作之前。后续分组全空时，多选排在末尾。只有多选时不加分隔线。Plex 在页面允许时置顶。飞牛媒体库当前不提供多选。 |
| 媒体信息弹窗 | `Views/ItemCommands.MediaInfo.cs`、`ItemCommands.MediaInfoDialog.cs`、`ItemMediaInfoDialog.xaml(.cs)`、`Theme/Styles.xaml` | 取 `EmbyFields.MediaInfo` 后由 `ItemDetail.MediaInfo` 生成行表；取不到 `XamlRoot` 不发请求；弹窗为 `ContentDialog` 派生，套 `EgDialogSurfaceStyle` 隐式样式。 |
| 列表上下文接线 | `LibraryPage.xaml.cs`（右键与悬停更多）、`DetailPage.xaml.cs`（三处）、`HomePage.MenuRead.cs` | 媒体库网格与详情页集列表传 `playFromHere`；主页传 `listContext: false`、`canQueue: card.IsCurrent && _actions.CanQueueVideo(card.Item)`、`serverVersion: card.Scope?.Connection.ServerVersion`。 |
| 合集遗漏项弹窗 | `MissingEpisodesDialog.xaml(.cs)` | BoxSet 时标题「查看遗漏项」、隐藏「特别篇/未播出」筛选行与搜索，其余列表/空态复用。 |

### 8.3 明确不做（拍板或边界）

- **复制串流 URL 地址**：不提供（§6.1）。
- **从接下来移除**：网页端与「从继续观看移除」同一动作，Momoka 无 Next Up 单条移除接线，本批不做。
- **多选**：媒体库页已有；主页各排非同质列表、详情页单条目，不新增（⚪）。
- **转换（历史决定）**：2026-11-21 曾移除；2026-12-30 的恢复范围与权限以 §9.3 为准。
- **双行已看 / 剧季下载按账号策略 / 媒体库卡「打开」/ 详情页「从头开始」「预告片」**：既有用户令或产品差异，保留（⚪）。

### 8.4 验收证据

- **Core 矩阵单测**：`tests/Momoka.Tests/ItemMenuTests.cs` 覆盖 Emby 七类条目 × 权限组合（管理员/非管理员、`CanDownload`/`CanDeleteContent`/`CanManageSubtitles`/`CanManageCollections`、`null` 未知）的行集合、顺序、分隔线无首尾/连续、`Allows`/`Supports` 一致性，以及新增 `CanEditItems`、`CanDelete`、版本门与未知字段放行。运行：`dotnet run --project tests/Momoka.Tests -c Release --no-build -- --group ItemMenuTests`（72/72）。
- **真实 `MenuFlyout` 用户流程**：`tests/Momoka.EmbyCardMenuTests`（31/31，README 列出逐条用例）从 `PosterCard` / 单集行的右键、悬停更多与键盘菜单键驱动 `ItemCommands.Show → Build → 点击 → Invoke`，覆盖成功、失败、取消、卡片改绑/回收、来源退出、换默认与权限快照收紧。运行：`tools/run-regressions.ps1 -Suite Momoka.EmbyCardMenuTests`。
- **匿名离线实跑**：`tools/probe-gate.ps1 -Mode run -Section emby-card-menu -Exe <本树 src/Momoka.Shell/bin/x64/Release/net10.0-windows10.0.19041.0/win-x64/Momoka.exe> -Screen 0 -CopyScreenshots -ArchiveDirectory artifacts/probes/20261225-004348-emby-card-menu`（应用参数 `--probe-shell --probe-section emby-card-menu --screen=-2`，匿名假传输，不登录、不读配置/凭据、不播放）：**总 1，通过 1，红 0**，`summary.json` 判定 `pass`、宿主退出码 0，归档 `artifacts/probes/20261225-004348-emby-card-menu/`（`shell-probe.json`、`summary.json`、`screen.txt`、`screens.txt`、`screens/logs/` 下 4 张截图）。实屏 `emby-card-menu-screen.png`（电影封面悬停更多打开的真实菜单，完整可见：多选、从头播放、从这里播放、媒体信息、删除等）、`emby-media-info-dialog-screen.png`（媒体信息弹窗显示「离线示例.1080p」「1920 x 1080」「科幻、测试」）、`emby-boxset-menu-screen.png`（合集菜单含「查看遗漏项」）、`emby-boxset-missing-dialog-screen.png`（标题「查看遗漏项」、列出 2 项遗漏）均已逐张目视。探针日志 `%LOCALAPPDATA%\Momoka\logs\shell-probe-20261224-164409329-27524\logs\emby-card-menu-ownership.txt` 记录客户区 1100×1240、窗口原点 (730,72)、菜单弹层 (209,134,158,821) 与 4 个守卫取样点均归主窗（弹层不压 5%/95% 两侧取样点）；窗口出现：进程启动 00:44:09.372 → 主窗口创建 00:44:10.230（约 0.86 s）→ 窗口显示前件 00:44:10.520（约 1.15 s），工作集未单独采集（本分区未接入 `prove.ps1` 场景表）。
- **多选位置修正（2026-12-25，用户反馈「多选你放第一个？」）**：Emby 网页端 `getCommands` 的顺序是收藏／已看 → 多选 → 导航／下载／编辑／删除，多选自成一段；此前 Shell 把「多选」一律插在菜单最顶（基线 `9a45734f` 既有行为，本分支未改）。当时由 `ItemCommands.cs` 的 `InsertEmbySelect` 仅在 Emby 分支把它移到用户状态段（标记已观看／未观看、收藏、从继续观看移除）之后、组织段（添加到合集／播放列表／下载）与元数据段之前，前后各一条分隔线；没有用户状态行时退到组织段之前，再没有则接在播放／遗漏项段之后；飞牛／Plex 仍插最顶（Jellyfin 分支随后按同一落点处理，见 [Jellyfin封面菜单](Jellyfin封面菜单.md)）。新增用例「Emby 封面：多选排在用户状态之后、组织与元数据之前，自成一段」，`Momoka.EmbyCardMenuTests` **31/31**；Shell x64 Release **0 警告 0 错误**；探针重跑 `artifacts/probes/20261225-015417-emby-card-menu/` **总 1，通过 1，红 0**，截图 `emby-card-menu-screen.png` 目视：继续播放、详细信息、从头播放、从这里播放 ── 标记为已观看、标记为未观看、添加到收藏、从继续观看移除 ── **多选** ── 添加到合集…、加入播放列表…、下载到设备 ── 编辑元数据…、修改封面图…、搜索字幕…、识别、移除识别…、刷新元数据、媒体信息 ── 删除（焦点框在首项「继续播放」）。主树合并后复跑 `artifacts/probes/20261225-020524-emby-card-menu/` 同样 **总 1，通过 1，红 0**，截图菜单顺序一致。
- **未覆盖（离线实证之外）**：真实 Emby 服务器返回的 `Collections/{id}/Missing` 数据形状与分页、`CanDownload`/`SupportsResume`/`CanDelete`/`CanEditItems` 的真实取值、真实 `Policy` 字段组合、真实 `ItemDetail.MediaInfo` 字节数、真实指针/键盘投递与读屏、页面播放三档验证。

## 9. 当前菜单与转换边界（2026-12-30）

### 9.1 本轮核对的一手源码

本轮仅匿名下载 `https://app.emby.media/` 的公开静态文件；入口 `data-appversion=26.0.60` 是 Web 应用版本，不是服务器版本。副本在忽略目录 `artifacts/detail-menu/upstream/`，未登录、读取真实媒体或执行其中脚本。源码用于独立核对行为，没有复制到产品中。

| 官方路径与符号 | 本轮核实结果 |
| --- | --- |
| `modules/common/itemmanager/baseitemcontroller.js` → `getCommands`、`canConvert` | 菜单按添加次序排列，以 `dividerAfter` 分组；转换检查媒体类型、集合类型、虚拟条目和用户的 `EnableMediaConversion`。文件 SHA256：`BB44C4B09D8EAE2083DA96B05D4D26E899B45E3DC48BF698C3131407D2A95E99`。 |
| `item/item.js` → `getCommandOptions` | 详情更多明确传 `play:false`、`playFromBeginning:true`、`playAllFromHere:false`、`showSeason:true`，`showSeries` 仅在 TV 布局开启。`open:false` 不是当前普通菜单行的判据，转到当前条目实际由 `gotoItem` 控制。 |
| `modules/shortcuts.js` → `showContextMenu` | 卡片菜单默认 `play:true`、`queue:true`、`playAllFromHere:!item.IsFolder`；没有默认启用 `playFromBeginning`，也不以额外的 `listContext` 布尔值决定「从这里播放」显隐。页面命令选项由容器传入。SHA256：`A7121605CC4AE893C292629FDC7134E4F3201B6B9E3318776A83D02D4DE879D7`。 |
| `modules/emby-elements/emby-itemscontainer/emby-itemscontainer.js` → `getCommandOptions`，`modules/tabbedview/{videostab,seriestab,folderstab,itemstab,listcontroller}.js` | 容器读 `currentListOptions.commandOptions`；普通影视库及文件夹页的父类链未默认设置 `gotoItem` 或 `showSeries`。`folderstab` 只把列表 `context` 设为 `folders`。 |
| `home/hometab.js` → `fetchSections`，`modules/tabbedview/sectionscontroller.js` → `getSectionListOptions` | 主页只给继续观看／接下来等分区增加对应移除命令，不默认开启 `gotoItem/showSeries`；分区命令选项原样交给列表容器。 |
| `modules/itemcontextmenu.js`、`modules/common/itemmanager/itemmanager.js`、`modules/actionsheet/actionsheet.js` | 传递并遍历原命令数组，不按文案重新排序；菜单标题链接另由 `play !== false` 决定。 |
| `modules/commandprocessor.js` → `playAllFromHere`、`playAllFromHereFoldersContext` | 点击后从卡片所在 `.itemsContainer` 的索引和 `fetchData` 获取后续项；文件夹上下文、`indexOnStartItemId` 或 `played/playback` 监控在服务器 ≥4.8.0.59 时用 `StartItemId` 定位。没有取数函数时退回当前容器的卡片编号；这是执行取数差异，不是额外的显隐门槛。 |
| `modules/commandprocessor.js` → `convert`，`modules/sync/sync.js` → `showMenu`、`renderForm`、`setJobValues` | 转换打开 `mode:convert` 的动态表单；目标、配置和画质来自 `Sync/Options`。`sync.js` SHA256：`35496D9DBF875D7909CC9F074EEEAED0FE635A1E277D37A77BA35D684FD430A9`。 |
| `modules/emby-apiclient/apiclient.js` → `createSyncJob` | 创建转换任务使用 `POST Sync/Jobs` 和 JSON 正文；接受任务与转换完成是两个状态。 |

### 9.2 按对应页面显隐与用户明确差异

以下决定替代前面历史表中的同类决定。2026-12-30 用户将「详细信息、从这里播放、媒体信息、打开所属剧集、打开所属季」改为参考各自服务网页端的对应页面显隐；不是全局删除五项。下表依据 Emby Web 26.0.60；其他来源不套用此处 Emby 条件。

- [Jellyfin 对照表](Jellyfin封面菜单.md) §1–2：保留可用的「从这里开始播放」与「媒体信息」，网页命令表没有单独的「详细信息」或「打开所属剧集」。[飞牛影视对照表](飞牛影视-更多菜单对照.md) 的 `Eq` 分组没有这五项。
- Plex Web 4.163.0 / 8246fd2：重新取回官方脚本核实，两套卡片菜单 `isGetInfoVisible` 和 `showGetInfo` 保留「媒体信息」；复制父级标识不是打开所属剧集或季，菜单也没有单独的详情导航。脚本和摘要见 [Plex 一手证据](../.claude/skills/momoka-plex-api/references/v2-login-official-evidence.json)，本次 `plex-main.js` 的 SHA256 为 `BDB3E4CE5D49B5EB6BE48E11A4AEA0F33A357561F8BF1E1303D31255F701CD97`。

- Emby 按下面对应页面处理这五项与「打开」。`open:false` 不是普通条目菜单的总开关；独立「详细信息／转到条目／打开」对应 `gotoItem` 生成的 `link`，菜单标题链接另由 `play !== false` 决定，两者不能混为同一行。普通剧集卡片不额外增加「打开」。
- 普通「立即播放／继续播放」菜单入口统一为「从头开始」，走从零开始的正式播放链，不显示两个重复的从头播放行。
- 2026-12-31 起，四端影视卡片和详情页的「更多」菜单不再显示「连播」。设置页和播放器仍可控制自动播放下一集，原有偏好不变。
- 当日重新核对 §9.1 的 Emby Web 26.0.60。`baseitemcontroller.js` 摘要与表中相同。按 `getCommands` 的添加顺序和 `dividerAfter` 分组，依次为播放、合集与播放列表及收藏和观看标记、多选、所属季与下载和转换、元数据管理、移出列表与查看遗漏。删除回到元数据管理组，跟随网页端顺序。MoviePilot 与 AniBT 继续放在元数据管理前。只有相邻非空组之间显示一条分隔线。
- 观看标记按 `UserData.Played` 二选一，未看显示「标记为已观看」，已看显示「标记为未观看」，断点不增加第二行。此前双行安排以本次用户「网页端什么样你就怎么改」的决定为准调整。可用队列操作在播放组内先「追加到队尾」，再「下一项播放」。
- 「从继续观看移除」只向当前继续观看容器授予，同一条目出现在最新、搜索、收藏、普通库或详情时均不提供。卡片带断点或原记录标记不构成容器资格，详情主项也不继承此动作。播放列表成员保留网页端明确传入的条目导航条件。
- 各影视库（含混合库）都保留 MoviePilot 与 AniBT 的既有搜索、字幕、整理和媒体管理入口，继续按当前连接、权限和条目资格显隐。

| Emby 对应入口 | 详细信息／转到当前条目 | 从这里播放 | 媒体信息菜单行 | 打开所属剧集 | 打开所属季 |
| --- | --- | --- | --- | --- | --- |
| 桌面／手机详情主条目的更多 | 无独立行，标题也不链接当前页；未设 `gotoItem` 且 `play:false` | 隐藏，明确 `playAllFromHere:false` | 无；媒体信息由详情正文 `renderMediaInfo` 展示 | 隐藏，`showSeries` 仅 TV 布局开启 | 单集且有 `SeasonId` 时显示，`showSeason:true` |
| 普通影视库、文件夹页、主页卡片及详情中的普通影视子卡片 | 默认无独立行；菜单标题可打开条目 | 单个可播放的非文件夹项显示；排除 `Program/Recording/TvChannel/Chapter` 及播放队列成员 | 无原生命令 | 默认隐藏，页面未设 `showSeries:true` | 单集且有 `SeasonId`，并且页面没有显式 `showSeason:false` 时显示 |
| 播放列表详情的成员列表 | `getPlaylistListOptionsFn` 明确 `gotoItem:true`，有独立转到条目行 | 沿用单卡条件，并按成员列表顺序播放 | 无原生命令 | 默认隐藏 | 单集且有 `SeasonId` 时显示 |
| TV 布局的详情主条目 | 同普通详情主条目 | 隐藏 | 无原生命令 | 季／单集显示，`showSeries:true` | 单集且有 `SeasonId` 时显示 |

网页端的「从这里播放」先合并容器命令选项，再由快捷菜单默认设置 `playAllFromHere:!item.IsFolder`；是否有现成分页回调只影响后续取数方式。表中菜单标题链接描述的是网页端；Momoka 保留详情页主播放键和卡片主体导航。

Momoka 在列表或主页货架中定位当前卡片，从该卡片起按显示顺序取同一来源的已加载条目，不把相邻货架或其他来源并入队列。找不到当前卡片时，不提供无有效队列的「从这里播放」。

### 9.3 服务器后台转换

「转换…」仅向 **Emby 且当前账号明确返回 `EnableMediaConversion=true`** 的入口开放；`false`、缺字段和权限尚未确认均隐藏并阻止提交。它与管理员、下载权限及播放时转码分别判断。适用电影、剧、季、单集、普通视频和影视库（含混合库）；音频、照片、图书、游戏、直播、播放列表库和合集库不在本轮范围。虚拟的非文件夹条目不转换。Jellyfin、飞牛影视和 Plex 不显示此动作。

转换目标只读 `GET Sync/Options` 的 `ConvertSyncProvider`，参数包含当前用户、逗号连接的条目编号，目标变化时带 `TargetId` 重读。表单仅提供服务器声明的配置、画质、仅未观看、自动新增与数量上限；自定义配置可选 `mkv/mp4/ts`、`h264/hevc/h264,hevc/hevc,h264` 和 `aac/mp3/aac,mp3/aac,mp3,ac3`，自定义码率按 Mbps 换算为 bit/s。

本轮只提供单项转换，多选菜单不提供此命令。确认后向同一 Emby 服务器提交 `POST Sync/Jobs`，正文包含用户、条目、转换目标及所选配置字段。提交前复查条目、来源身份、权限与选项；取消表单不创建任务。同一账号同一条目有操作进行时，重复点击不会再提交。若未能确认服务器是否接收，客户端不自动重发；在当前会话中再次操作该条目时，先提示核对服务器任务，默认取消。

服务端接受只表示任务已提交，后台生成和保存转换文件由 Emby 负责。关闭弹窗或客户端不能撤销已经接受的任务，应到服务器转换管理中停止或删除。当前没有真实服务器写入或转换完成的验收证据。
