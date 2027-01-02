# Jellyfin 媒体库封面与媒体卡片「更多」菜单差距矩阵

- 日期：2026-12-24（差距矩阵快照）；首轮实现对账见 §8（2026-12-25），现行菜单规则见 §9（2026-12-31）。
- 分支：`feat/jellyfin-card-menu`，基线提交 `9a45734f`。下文 §0–§8 保留当时的差距分析、实现与证据；当前菜单以 §9 为准，历史成功不替代本轮验证。
- 一手依据：
  - jellyfin-web **v10.10.7**：`src/components/itemContextMenu.js`、`itemHelper.js`、`itemMediaInfo.js`、`src/controllers/playbackmanager.js`（从发布包 `main.jellyfin.bundle.js` / `12011.23368a00286c479041ba.chunk.js` / `zh-cn-json.9ef4c0ef42cc04d64912.chunk.js` 提取）
  - jellyfin-web **v12.4**：`v12.4-itemContextMenu.js`、`v12.4-itemHelper.js`、`v12.4-itemMediaInfo.js`
    - 边界：v12.4 的 `playbackmanager.js` 完整文件未能取回（本地仅有 4 KB 片段与 14 字节的失败下载），**12.x 的播放队列展开逻辑按 10.10.7 实测为准**，代码注释/字段差异已按两份 `itemMediaInfo.js`、`itemContextMenu.js` diff 核对。
  - Jellyfin OpenAPI **12.2.0**（294 paths 快照）
  - Momoka：`src/Momoka.Core/Emby/ItemMenu.cs`、`ItemBatch.cs`、`ItemBatchPlayback.cs`、`ItemCollections.cs`、`ItemIdentify.cs`、`ServerPlaylistItems.cs`、`EmbyClient.Protocol.cs`、`EmbyClient.Playlists.cs`、`EmbyClient.Collections.cs`、`ServerSubtitles.cs`、`EmbyItem.cs`、`EmbyResponses.cs`、`ItemQuery.cs`、`JellyfinQuery.cs`、`src/Momoka.Shell/Views/ItemCommands*.cs`、`LibraryPage.Selection*.cs`、`ShellPage.xaml.cs`
- 参考文件位于被 `.gitignore` 忽略的 `work/`（原始 js：`work/jfweb/`），不入版本库；差距矩阵与离线原型不属于产品产物。

---

## 0. 先给结论（TL;DR）

1. **Momoka Jellyfin 菜单和官方网页端还有 7 类实打实的缺口**（按影响排序）：
   - **Series / Season / BoxSet 卡片缺「播放」**（网页端 `playbackManager.canPlay` 对 Series/Season/BoxSet/Playlist 恒为 true；Momoka 只给「打开」，而 `ShellPage.PlayAsync` 已具备 Series/Season 找下一未看集的能力，BoxSet 尚未接）。
   - **缺「从这里开始全部播放」**（仅 Season 与非文件夹可播条目；见 §4.2 原型）。
   - **缺「媒体信息」弹窗**（网页端条件 `item.MediaSources && moremediainfo !== false`；Modal 自己再拉一次 item；Momoka 只有播放页的只读「播放信息」与详情页的媒体信息表，不是同一件东西；DTO 缺 24 个字段，见 §4.1）。
   - **缺「全部下载」独立行**以及网页端逐项 `CanDownload` 判定（Momoka 把剧/季下载合进「下载」一行，且 `EmbyItem` 没有 `CanDownload` 属性，`Browse/Detail` 字段也不请求 `CanDelete/CanDownload`）。
   - **缺「复制串流URL地址」**（受令牌边界约束，需用户拍板，见 §6 Q1）。
   - **缺文件夹/季/剧/合集的「随机播放」**（网页端对任意 `IsFolder && CollectionType!=='livetv'` 及 MusicArtist/MusicGenre 给 shuffle；Momoka 只给视频媒体库卡片）。
   - **缺播放列表上下文菜单行**（`编辑播放列表`、`从播放列表中移除`、`移至顶部`、`移至底部`，以及按列表 `GET /Playlists/{id}/Users/{uid}` 的 `CanEdit` 门控）；Core 已有 Jellyfin 路由实现但 Shell 没有播放列表页/菜单接入。
2. **权限位与网页端不一致的 4 处**：字幕（`EnableSubtitleDownloading=true` 但非管理员时 Momoka 会显示「修改字幕」，网页端 `canEditSubtitles` 要求 `EnableSubtitleManagement || IsAdministrator`，且校验 `MediaType==='Video'`、`LocationType!==Virtual`）；删除（网页端只认 `item.CanDelete`，Momoka 只看账号策略 `EnableContentDeletion`）；`AddToPlaylist`（Jellyfin 分支只放 `CanAddVideo`，剧/季/合集/文件夹都不显示，网页端 `supportsAddingToPlaylist` 放这些容器）；`AddToCollection`（网页端 `supportsAddingToCollection` 排除 Audio/Genre/Studio/Photo/local 等，Momoka 仅排 CollectionFolder/Person）。
3. **「选择（多选）」现状**：Momoka 已有「多选」入口，但要求 `ItemBatch.Allowed` 至少一条成立；而 Jellyfin 的 `ItemBatch.Allowed` 把 `Play/PlayFromBeginning/Shuffle/Delete/Reset/Refresh` 全限定为 Emby，导致**媒体库卡片、人物卡片在多选上完全没有入口**（网页端 `multiSelect` 只看是否卡片来源，与批量命令无关）。批量菜单里 Jellyfin 可用的仅 MarkPlayed/MarkUnplayed/Favorite/Unfavorite/AddToCollection/RemoveFromCollection/AddToPlaylist(仅单视频)。
4. **离线基线**：现有 4 个测试组共 **409 项全部通过**（`ItemMenuTests`、`ItemBatchPlaybackTests`、`ServerPlaylistTests`、`EmbyTests`）；自写原型探针（`work/proto/JellyfinMenuProbe`，引用真实 `Momoka.Core`）实测了 DTO 丢字段、菜单现状矩阵与起始项算法，结果见 §4。

---

## 1. jellyfin-web `getCommands` 规则（视频范围，v12.4 与 v10.10.7 对照）

> 网页端上下文菜单**不包含**「标为已播放/未播放/加入收藏」——那些是卡片悬浮按钮；Momoka 菜单里这三条属于客户端既有增强，保留并算作「Momoka 额外行」。

| 顺序 | 网页端 id / 中文 | 显示条件（v12.4，除注明外 10.10.7 相同） | v10.10.7 ↔ v12.4 差异 | Momoka Jellyfin 现状 |
|---|---|---|---|---|
| 1 | `resume` / 播放 | `canPlay(item) && MediaType!=='Photo'`；`canPlay` 对 PhotoAlbum/MusicGenre/**Season/Series/BoxSet**/MusicAlbum/MusicArtist/**Playlist** 恒真，其余 `LocationType==='Virtual'` 假，最终退回 `getPlayer(item)` | 一致 | 仅 `IsPlayable`（Movie/Episode/Video/MusicVideo/Trailer）与视频库卡有；**Series/Season/BoxSet/Playlist 缺** |
| 2 | `playallfromhere` / 从这里开始全部播放 | 同上 + `options.playAllFromHere && Type!=='Program' && Type!=='TvChannel'`；卡片菜单调用处 `playAllFromHere = Type==='Season' \|\| !IsFolder` | 一致 | **完全没有**（见 §4.2 原型） |
| 3 | `queue` / `queuenext`（添加至播放队列 / 下一个播放） | `playbackManager.canQueue(item)`（必须有当前播放器且支持该 MediaType）且 `options.queue!==false` | 一致 | Shell 另有「下一项播放 / 追加到队尾」（`ItemCommands.Queue.cs`），仅在 `card.IsCurrent` 时显示；不是网页端语义 |
| 4 | `shuffle` / 随机播放 | `(IsFolder \|\| MusicArtist \|\| MusicGenre) && CollectionType!=='livetv' && options.shuffle!==false` | 一致 | 仅视频 `CollectionFolder` 有；Folder/Series/Season/BoxSet 没有 |
| 5 | 分隔线 | 前面已有命令才加 | 一致 | `ItemMenu.Join` 同规则 |
| 6 | `multiSelect` / 选择 | `!browser.tv && options.positionTo && parentWithClass(positionTo,'card')` | 一致 | 有「多选」但排在**所有行最前**，且被 `ItemBatch.Allowed` 间接限制（见 §4.3） |
| 7 | `addtocollection` / 加入集合 | `supportsAddingToCollection(item) && (IsAdministrator \|\| EnableCollectionManagement)`；`supportsAddingToCollection` 排除未完成 Recording、类型 `Genre/MusicGenre/Studio/UserView/CollectionFolder/Audio/Program/Timer/SeriesTimer`、`CollectionType` 非空、`MediaType==='Photo'`、`isLocalItem` | 一致 | 有；Jellyfin 用 `IsCatalogue && CanManage`，**未排除** Audio/Genre/Studio/Photo/local/带 CollectionType 的非库条目；批量 `ItemBatch.Allowed` 只排 CollectionFolder/Person |
| 8 | `addtoplaylist` / 添加至播放列表 | `supportsAddingToPlaylist(item)`：排除 Program/TvChannel/Timer/SeriesTimer/未完成 Recording/local/`CollectionType==='livetv'`/`MediaType==='Photo'`，要求 `MediaType \|\| IsFolder \|\| Genre \|\| MusicGenre \|\| MusicArtist` | 一致 | Jellyfin：非库卡只放 `ServerPlaylistItems.CanAddVideo`（Movie/Episode/Video/MusicVideo/Trailer），**Series/Season/BoxSet/Folder/Playlist 不行**；视频库卡放行（`CanAddContainer`）；音乐库被有意排除 |
| 9 | `downloadall` / 全部下载 | `appHost.supports(FileDownload) && EnableContentDownloading && DOWNLOAD_ALL_TYPES.includes(Type)` | 10.10.7 仅 **Season/Series**；12.4 增加 **BoxSet/MusicAlbum**；12.4 过滤 `i.CanDownload` 后才列下载项，10.10.7 直接 Download；12.4 对 BoxSet/MusicAlbum 走 `getItems({ParentId, Fields:'CanDownload,Path'})` | **没有**独立行；剧/季的「下载」走 `DownloadAsync` 收齐逐集下 |
| 10 | `download` / 下载 | `item.CanDownload && Type!=='Book'` | 10 用 `apiClient.getItemDownloadUrl(itemId)`；12 用 SDK `getLibraryApi(api).getDownloadUrl({itemId})` | 仅 `(IsFile \|\| IsEpisodeSet) && CanDownload(账号策略)`；**不读 `item.CanDownload`**（DTO 无此属性，Fields 也未请求） |
| 11 | `copy-stream` / 复制串流URL地址 | 同上（与下载同门控） | 同上下载 URL 来源差异；12 默认关闭旧式 `?api_key=`，剪贴板的裸 URL 外部无法直接播 | **没有**（见 §6 Q1） |
| 12 | `delete` / 删除系列·删除剧集·删除·删除媒体 | `item.CanDelete && options.deleteItem!==false`；`getDeleteLabel`: Series→删除系列，Episode→删除剧集，Playlist/BoxSet→删除，其余→删除媒体 | 一致 | 文案已对齐（`JellyfinDeleteLabel`）；门控是 `IsCatalogue && EnableContentDeletion`，**不读 `item.CanDelete`** |
| 13 | 分隔线 | 前面已有命令才加 | 一致 | 同 |
| 14 | `editplaylist` / 编辑 | `Type==='Playlist'` 且 `GET /Playlists/{playlistId}/Users/{userId}` 返回 `CanEdit` | 10 用 `getPlaylistsApi`，12 用 `getPlaylistApi` | **没有**（Core 有 `GetPlaylistEditPermissionAsync`，Shell 无播放列表菜单） |
| 15 | `edit` / 编辑元数据 | `canEdit(user,item)`（排除 UserRootFolder/UserView/Program/Timer/SeriesTimer/未完成 Recording/local，返回 `IsAdministrator`）且 `Type!=='SeriesTimer'` | 一致 | 有（`CanEdit && (!library \|\| jellyfin)`）；Jellyfin 下媒体库卡也显示；null 权限按允许处理 |
| 16 | `editimages` / 修改图片 | `canEditImages`：`MediaType==='Photo'` 假；`UserView` 看管理员；未完成 Recording 假；`Type!=='Timer/SeriesTimer' && canEdit && !local` | 一致 | 有（人物→「修改照片」；库卡→「修改图片」） |
| 17 | `editsubtitles` / 修改字幕 | `canEditSubtitles`：`MediaType==='Video'`，排除未完成 Recording 与 TvChannel/Program/Timer/SeriesTimer/UserRootFolder/UserView，非 local，`LocationType!=='Virtual'`，`EnableSubtitleManagement \|\| IsAdministrator` | 一致 | 用 `IsFile && CanManageSubtitles(permissions)`；`CanManageSubtitles` 来自 `EnableSubtitleDownloading \|\| EnableSubtitleManagement`——**只开字幕下载也会显示**（与网页端不一致）；未校验 `LocationType` |
| 18 | `editlyrics` / 编辑歌词 | `MediaType==='Audio' && !local && IsAdministrator` | 一致 | 音乐范围，未做（不在本次视频卡片范围） |
| 19 | `identify` / 刮削元数据 | `canIdentify`：类型 ∈ Movie/Trailer/Series/BoxSet/Person/Book/MusicAlbum/MusicArtist/MusicVideo 且 `IsAdministrator && !local` | 一致 | `ItemIdentify.Identifiable` 为 Movie/Series/BoxSet/Trailer/MusicVideo/MusicAlbum/MusicArtist/Person（**不含 Book**，网页端含）；季/集无 ✓ |
| 20 | `moremediainfo` / 媒体信息 | `item.MediaSources && options.moremediainfo!==false` | 一致（字段与格式差异见 §4.1） | **没有**（只有 `MediaInfoDialog` 播放页信息） |
| 21 | `record` / 录制 | `Type==='Program'` 等直播范围 | 一致 | 未做（范围外） |
| 22 | `refresh` / 刷新元数据 | `canRefreshMetadata`：`IsAdministrator && CollectionType!=='livetv'`，排除 Timer/SeriesTimer/Program/TvChannel/未完成 Recording/local | 一致 | 有：`IsAdministrator && (!library \|\| CollectionType is not (livetv or boxsets))`；未排除 Program/TvChannel；对 livetv 库：Refresh 隐藏 ✓ 但「重新扫描媒体库」仍会出现 |
| 23 | `removefromplaylist` / `movetotop` / `movetobottom` | 需 `PlaylistItemId && options.playlistId`；Top 需 `PlaylistIndex>0`，Bottom 需 `PlaylistIndex<PlaylistItemCount-1` | **12.4 三条全部额外要求 `options.canEditPlaylist`**；10.10.7 后两条不检查 `canEditPlaylist` | 无（Core 有 `RemoveFromPlaylistAsync`/`MovePlaylistItemAsync`） |
| 24 | `removefromcollection` / 从集合中移除 | `options.collectionId`（在合集页打开时） | 一致 | 有「从合集中移除」，由 `card.CollectionMembership`（合集页进入时绑定）驱动，执行走 `DELETE Collections/{id}/Items?Ids=` ✓ |
| 25 | `share` / 共享 | `!browser.tv && options.share===true && canShare`（`EnablePublicSharing && appHost.supports(Sharing)`，排除 live/local） | URL 拼法 `web/index.html#…` vs `web/#…` | 未做（Momoka 桌面端无 sharing host，范围外） |

---

## 2. 条目类型 × 菜单矩阵（权限「全开且字段齐全」时应有 vs Momoka 现状）

图例：✅ 有且条件对齐 ｜ ❌ 缺失/不显示 ｜ ⚠️ 有但条件不一致 ｜ ➕ Momoka 额外（网页端菜单没有）｜ — 不适用

### 2.1 默认权限未知（全 null）下 Momoka 实测输出（来自探针 §4.3 的 A 部分）

| 类型 | Momoka 当前行（`—` = 分隔线） |
|---|---|
| Movie | 播放 / 详细信息 / — / 标为已播放 / 加入收藏 / — / 加入集合 / 加入播放列表… / 下载 / — / 编辑元数据 / 修改图片 / 修改字幕 / 刮削元数据 / 刷新元数据 / 重新扫描媒体库 / — / 删除媒体 |
| Series | 打开 / — / 查看遗漏集 / — / 标为已播放 / 加入收藏 / — / 加入集合 / 下载 / — / 编辑元数据 / 修改图片 / 刮削元数据 / 刷新元数据 / 重新扫描媒体库 / — / 删除系列 |
| Season | 打开 / — / 查看遗漏集 / — / 标为已播放 / 加入收藏 / — / 加入集合 / 下载 / — / 编辑元数据 / 修改图片 / 刷新元数据 / 重新扫描媒体库 / — / 删除媒体 |
| Episode | 播放 / 详细信息 / — / 标为已播放 / 加入收藏 / — / 加入集合 / 加入播放列表… / 下载 / — / 编辑元数据 / 修改图片 / 修改字幕 / 刷新元数据 / 重新扫描媒体库 / — / 打开所属剧集 / — / 删除剧集 |
| BoxSet | 打开 / — / 标为已播放 / 加入收藏 / — / 加入集合 / — / 编辑元数据 / 修改图片 / 刮削元数据 / 刷新元数据 / 重新扫描媒体库 / — / 删除 |
| Folder | 打开 / — / 标为已播放 / 加入收藏 / — / 加入集合 / — / 编辑元数据 / 修改图片 / 刷新元数据 / 重新扫描媒体库 / — / 删除媒体 |
| CollectionFolder(movies) | 播放 / 随机播放 / 打开 / — / 加入播放列表… / — / 编辑元数据 / 修改图片 / 刷新元数据 / 重新扫描媒体库 |
| CollectionFolder(music) | 打开 / — / 编辑元数据 / 修改图片 / 刷新元数据 / 重新扫描媒体库 |
| Person | 打开 / — / 加入收藏 / — / 编辑元数据 / 修改照片 / 刮削元数据 / 刷新元数据 |
| Video / Trailer | 同 Movie（Trailer 有刮削；Video 无刮削） |

### 2.2 各条目类型应补/需改的菜单项

| 命令 | Movie | Series | Season | Episode | BoxSet | Folder | CollectionFolder(视频) | CollectionFolder(音乐/直播) |
|---|---|---|---|---|---|---|---|---|
| 播放 | ✅ | ❌ 缺（应可播：自动找下一未看集） | ❌ 缺（同上） | ✅ | ❌ 缺（网页端 canPlay 恒真；Momoka `PlayAsync` 只处理 Series/Season，BoxSet 需先收子项） | — (网页端无 MediaType 通常不显示) | ✅ 既有 | ❌ 音乐库网页端 IsFolder→shuffle 才有 Play? 无 MediaType；Momoka 有意不放 |
| 从这里开始全部播放 | ❌ 缺（网页端有） | — (IsFolder 且非 Season，网页端不给) | ❌ 缺（网页端给） | ❌ 缺（网页端给，仅非文件夹条目/季） | — (IsFolder，网页端不给) | — | — | — |
| 随机播放 | — | ❌ 缺 | ❌ 缺 | — | ❌ 缺 | ❌ 缺 | ✅ | ❌ 音乐库网页端有（Momoka 有意排除音乐库） |
| 选择（多选） | ✅（有，但排在首位） | ✅ | ✅ | ✅ | ✅ | ✅ | ❌ **缺**：`ItemBatch.Allowed` 对 Jellyfin 库卡零条命令→`SelectionCallback` 返回 null | ❌ 同左；人物也缺 |
| 加入集合 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | — (网页端排除 CollectionFolder ✓) | — |
| 添加至播放列表… | ✅ | ❌ 缺（Jellyfin 只放 CanAddVideo） | ❌ 缺 | ✅ | ❌ 缺 | ❌ 缺 | ✅ 既有 | ❌（Momoka 有意不放音乐库） |
| 下载 | ✅（但未看 item.CanDownload、未请求字段） | ❌ 只有合并的「下载」，网页端是「全部下载」 | ⚠️ 同左：Momoka 显示「下载」，网页端是「全部下载」（10/12 都有） | ✅（同 Movie 问题） | ❌ 缺「全部下载」（仅 12.4 起；10.10.7 无此类型） | — | ❌ 缺「全部下载」（12.4 起 MusicAlbum） | — |
| 复制串流URL地址 | ❌ 缺（待拍板） | ❌（通常 item.CanDownload=false） | ❌（同左） | ❌ 缺（待拍板） | ❌（同左） | — | — | — |
| 删除（按类型文案） | ✅ 删除媒体 | ✅ 删除系列 | ✅ 删除媒体 | ✅ 删除剧集 | ✅ 删除 | ✅ 删除媒体 | ✅ 无删除（网页端库卡 CanDelete 通常 false） | ✅ 同左 |
| 编辑元数据 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅（直播库网页端 canEdit 仍为真） |
| 修改图片 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| 修改字幕 | ✅（⚠️ 权限来源偏宽：开字幕下载即显示；未校验 Virtual） | — (无 MediaType Video) | — | ✅（同 Movie 的 ⚠️） | — | — | — | — |
| 刮削元数据 | ✅ | ✅ | — (网页端 Season 不在 canIdentify) ✅ | — ✅ | ✅ | — (网页端 Folder 不在列表；Momoka 也不显示) ✅ | — (网页端 CollectionFolder 不在列表；Momoka 也不显示) ✅ | — |
| 移除识别… | ➕ Momoka 额外（Emby 专属，Jellyfin 已隐藏 ✓） | — | — | — | — | — | — | — |
| 媒体信息 | ❌ 缺 | ❌ 缺 | ❌ 缺 | ❌ 缺 | ❌ 缺 | ❌ 缺（若 MediaSources 为空网页端也不显示） | ❌ 库卡一般无 MediaSources | ❌ 同左 |
| 刷新元数据 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ 直播库 Momoka 隐藏刷新 ✓ 但「重新扫描媒体库」仍显示；网页端直播库两者都无 |
| 查看遗漏集 | — | ➕ 额外 | ➕ 额外 | — | — | — | — | — |
| 打开（Open） | — | ➕ 代替了网页端「播放」的位置 | ➕ 同左 | — | ➕ 同左 | ➕（网页端无 Open） | ➕（Momoka 进库页入口） | ➕ |
| 打开所属剧集 | — | — | — | ➕ 额外 | — | — | — | — |
| 标为已播放/未播放、加入收藏 | ➕ 既有 | ➕ | ➕ | ➕ | ➕（网页端 canMarkPlayed 对 BoxSet 真） | ➕（网页端对 Folder 真） | ❌ Jellyfin 库卡无标记（网页端 canMarkPlayed 对 CollectionFolder false ✓） | — |
| 编辑播放列表 / 从播放列表移除 / 移至顶部/底部 | — | — | — | — | — | — | — | Playlist 类型：❌ 全缺（见 §3 与范围说明） |

> 备注：Series/Season 探针构造时给了 `MediaType="Video"`，而 Jellyfin 的 Series/Season 实际 `MediaType` 为 null；因此网页端「修改字幕」对它们本就不成立，Momoka 用 `IsFile` 同样不显示，结果一致。

### 2.3 权限位 × 生效行（Jellyfin）

| 权限位 | jellyfin-web 判据 | Momoka 现状（Jellyfin） | 差距/动作 |
|---|---|---|---|
| `IsAdministrator` | `canEdit` / `canEditImages` / `canIdentify` / `canRefreshMetadata` / `canEditLyrics` 及 `canEditSubtitles` 的 `\|\|` 分支；`addtocollection` 的 `\|\|` 分支 | `IsAdministrator != false` 即放行（null=待问照旧显示）；`ItemMenuPermissions.IsAdministrator=false` 会收起编辑/图片/识别/刷新/扫库；Collections 走 `ItemCollections.CanManage` | 设计上 null=显示、由服务器拒绝，保留；无需改 |
| `CanManageCollections` ← `EnableCollectionManagement` | `IsAdministrator \|\| EnableCollectionManagement`，再叠 `supportsAddingToCollection` | `CanManage = IsAdmin==true \|\| (CanManageCollections ?? IsAdmin!=false)`；仅排 CollectionFolder/Person | 补 `supportsAddingToCollection` 的排除集（Audio/Genre/MusicGenre/Studio/UserView/带 CollectionType/Photo/local）；批量侧同上 |
| `CanDownload` ← `EnableContentDownloading` | 「全部下载」看策略+类型；「下载/复制URL」看**条目** `CanDownload`（策略由服务端折算进条目字段） | 只有策略位；`(IsFile \|\| IsEpisodeSet)`；没有 `DownloadAll`；DTO 无 `CanDownload`、Fields 不请求 | Jellyfin 侧补 `EmbyItem.CanDownload`、在 Jellyfin 的 Fields 里请求 `CanDownload`（不改 Emby 分支）；按类型拆「全部下载」与「下载」；下载仍走带认证头的流，不经 URL |
| `CanDeleteContent` ← `EnableContentDeletion` | 菜单只看 `item.CanDelete`（服务端按策略+库权限算好） | `IsCatalogue && CanDeleteContent != false`；不读 `item.CanDelete` | Jellyfin 补请求 `CanDelete` 并按 `item.CanDelete != false` 再收起（null 保持现状），可解决虚拟/只读库仍显示删除的问题 |
| `CanManageSubtitles` ← `EnableSubtitleDownloading \|\| EnableSubtitleManagement` | `canEditSubtitles` 要求 `EnableSubtitleManagement \|\| IsAdministrator`、`MediaType==='Video'`、非 Virtual、排除直播/人物/用户视图等 | `IsFile && CanManageSubtitles(permissions)`（只开字幕下载也会显示） | Jellyfin 的 `修改字幕` 显示条件改为 `CanManageSubtitles == true` 对应 `EnableSubtitleManagement` 或管理员，并补 `MediaType`/`LocationType`；`CanUploadSubtitles` 继续只认 `EnableSubtitleManagement`（弹窗内上传另行门控）；Emby 不动 |
| `CanUploadSubtitles` ← `EnableSubtitleManagement` | 弹窗内上传权限 | 已有，仅弹窗上传用 | 保留，不用于菜单行显示 |
| 播放列表每表 `CanEdit` | `GET /Playlists/{playlistId}/Users/{userId}` → `CanEdit`；控制编辑播放列表 + 播放列表内条目三条操作 | `GetPlaylistEditPermissionAsync` 已实现并按条目写 `CanEditItems`（列播放列表时逐表读），但无菜单行接入 | 若纳入范围：在播放列表条目上按 `item.CanEditItems`（当前账号）显示；注意 12.4 三条操作都要求它 |
| null（未知） | 网页端 policy 是同步加载好的布尔值，不存在 null 分支 | 默认全 null = 照旧显示，由服务器拒绝（`ItemMenuPermissions` 注释约定） | 保留约定；新增行同样遵循（`item.CanDelete`/`CanDownload` null 不回退成隐藏） |

---

## 3. Jellyfin vs Emby 真实协议差异（核对结论）

| 事项 | Jellyfin（10.10.x / 12.x） | Emby | Momoka 现状 |
|---|---|---|---|
| 鉴权 | 单一 `Authorization: MediaBrowser Client=…, Device=…, DeviceId=…, Version=…, Token=…`；12.x 移除 `/emby`、`/mediabrowser` 前缀与旧式登录，默认关闭 `?api_key=`；10.10.x 仍兼容旧前缀与 `?api_key=` | `X-Emby-Token` / `?api_key=` | `EmbyHttp` 已统一；`JellyfinProtocolTests` 有断言（Authorization 含 Token、无 LegacyToken） |
| 用户作用域路由 | 12.x 顶层：`/UserViews?userId=`、`/Items?userId=`、`/Items/{itemId}?userId=`、`/UserItems/Resume?userId=`、`/UserItems/{id}/UserData`、`/UserPlayedItems/{id}`、`/UserFavoriteItems/{id}`；10.x 仍 `/Users/{userId}/…` | `/Users/{userId}/…` | `EmbyClient.Protocol.Url` 已做 12.x 方言映射；**新增路由必须走 `Url` + `PathSegment`/`CollectionSegment`/`PlaylistSegment` 校验** |
| 继续观看移除（HideFromResume） | **不存在** | `DELETE Users/{uid}/Items/{id}/HideFromResume` 等 | Jellyfin `Supports(HideFromResume)=false`，菜单隐藏 ✓ |
| 重置识别（ResetMetadata） | **不存在**（`Items/Metadata/Reset` 在 Jellyfin 上 `RequireEmby` 抛 `NotSupportedException`） | 有 | Jellyfin `Supports=false`，`SupportsRemoval=false`，行隐藏 ✓ |
| 遗漏集 | 无 `Shows/Missing`；用 `GET /Items?IsMissing=true&…` | `GET /Shows/Missing` | `EmbyClient.GetMissingEpisodesAsync` 已分方言 ✓（网页端菜单本身没有「查看遗漏集」，属 Momoka 额外项） |
| 图片远程搜索（Images/Remote、RemoteSearch/Image） | 不存在 | 有 | `RequireEmby` 拒绝；`CoverAsync`/`IdentifyAsync` 对 Jellyfin 不传远程图片代理 ✓ |
| 字幕路由 | 以**版本条目号** `versionItemId` 为路由条目：`GET /Items/{versionItemId}/RemoteSearch/Subtitles/{language}`、`POST /Items/{versionItemId}/RemoteSearch/Subtitles/{subtitleId}`、`DELETE /Videos/{versionItemId}/Subtitles/{index}`、`POST /Videos/{versionItemId}/Subtitles`（上传需 `EnableSubtitleManagement`），**没有 MediaSourceId 查询参数** | 用 Item/MediaSourceId 区分版本 | `ServerSubtitles` 构造时对 Jellyfin 强制校验 `source.Id` 为 GUID 版本条目并据此路由 ✓ |
| 合集移除 | `DELETE /Collections/{collectionId}/Items?ids=…`（查询参数 `Ids`） | `POST /Collections/{id}/Items/Delete?Ids=…` | `EmbyClient.Collections.RemoveFromCollectionAsync` 已按方言分支 ✓；执行前 `CollectionManagement.Check` 复查权限与账号 ✓ |
| 播放列表权限/写入 | 权限 `GET /Playlists/{playlistId}/Users/{userId}` 返回 `{CanEdit}`；移除 `DELETE /Playlists/{id}/Items?EntryIds=`；移动 `POST /Playlists/{id}/Items/{itemId}/Move/{newIndex}`（`itemId` 即成员 `PlaylistItemId`）；查询成员 `GET /Playlists/{id}/Items`（分页） | 权限与删除走 Emby 路由（`POST …/Items/Delete`） | Core 已有 `GetPlaylistEditPermissionAsync`、`RemoveFromPlaylistAsync`、`MovePlaylistItemAsync`；**菜单/Shell 未接入** |
| 删除文案 | Series→删除系列；Episode→删除剧集；Playlist/BoxSet→删除；其余→删除媒体 | 统一「删除」 | `ItemMenu.JellyfinDeleteLabel` ✓；`DeletePrompt` 仍用 `ItemMenu.DeletePrompt` |
| 多版本 / MediaSources | `MediaSources[].Id` = 版本条目 GUID（`ItemId` 亦为版本条目）；`GET /Items/{itemId}` 返回完整 `MediaSources`/`MediaStreams`；`Path` 仅管理员在媒体信息弹窗里显示（字段本身管理员可见） | 版本模型相同但每版是独立条目合并进主条目 | `MediaSource.Id/ItemId` ✓；DTO 字段缺口见 §4.1 |
| 字段请求 | 12.2 `ItemFields` 枚举含 `CanDelete`、`CanDownload`、`MediaSources`、`MediaStreams`、`Path`、`Chapters` 等；`JellyfinQuery.Fields` 白名单已含 `CanDelete/CanDownload` | 同名基本存在 | **`EmbyFields.Browse`/`Detail`/`Files` 均不含 `CanDelete`/`CanDownload`**；`Browse` 也不含 `MediaSources` |

---

## 4. 三项技术选择：离线原型/夹具实测与推荐

原型代码：`work/proto/JellyfinMenuProbe/`（`net10.0` 控制台，`ProjectReference` 引用真实 `src/Momoka.Core/Momoka.Core.csproj`，不修改任何源码），运行命令：

```bash
C:/Users/89400/.dotnet/dotnet.exe run -c Release  # 在 work/proto/JellyfinMenuProbe
```

### 4.1 「媒体信息」在 10.10.x / 12.x 的字段与多版本 MediaSources

**实测（真实 DTO 反序列化示例 JSON，字段取自 v12.4 `itemMediaInfo.js` 与 OpenAPI 12.2 `MediaStream`/`MediaSourceInfo`）**

- 读不到、返回 `<无此属性>`：
  - `EmbyItem`：`CanDownload` 属性不存在（`CanDelete` 存在）
  - `MediaSource`：`Formats`、`Type`、`Timestamp`
  - `MediaStream`：`CodecTag`、`Level`、`IsAVC`、`IsAnamorphic`、`IsInterlaced`、`ReferenceFrameRate`、`SampleRate`、`VideoDoViTitle`、`DvVersionMajor`、`DvVersionMinor`、`DvProfile`、`DvLevel`、`RpuPresentFlag`、`ElPresentFlag`、`BlPresentFlag`、`DvBlSignalCompatibilityId`、`ColorSpace`、`ColorTransfer`、`ColorPrimaries`、`PixelFormat`、`RefFrames`、`Rotation`、`NalLengthSize`
  - 能读到的：`MediaStream` 原有 `BitDepth/Profile/ChannelLayout/BitRate/VideoRange/VideoRangeType/IsDefault/IsForced/IsExternal` 等；`Audio.SampleRate` 丢、`Subtitle.CodecTag` 丢、`Subtitle.Profile` 为 null（JSON 没给）
- `EmbyFields.Browse` / `Detail` 都不请求 `CanDelete`、`CanDownload`（实测字符串包含为 False/False）
- 弹窗行为：网页端 `loadMediaInfo` **点击后重新 `getItem(user, itemId)`** 再渲染（不依赖卡片上的部分字段），所以「媒体信息」的显示门控虽然用 `item.MediaSources`，内容总是最新完整条目；Momoka 卡片来自 `Browse` 列表，**`MediaSources` 为空**，若照抄 `item.MediaSources` 门控会永远不显示。两条路：
  - A. 在 Jellyfin 的卡片请求 `Fields` 增加 `MediaSources`（每张卡多背全部流 JSON，网格页变重）；
  - B. 菜单按条目类型/可播性显示「媒体信息」（或结合详情已带的 `MediaSources`），点开弹窗时按 `Id` 拉 `GET /Items/{id}`（`EmbyClient.Protocol.Url` 自动映射 12.x 顶层路由）再渲染——**推荐 B**，与网页端先例一致、流量可控。
- 10.10.7 与 12.4 的展示差异（只影响弹窗渲染，不影响路由）：
  - 文件大小：10.10.7 `${(Size/1048576).toFixed(0)} MB`；12.4 `getReadableSize(Size)`
  - 帧率：10.10.7 `AverageFrameRate || RealFrameRate`；12.4 `ReferenceFrameRate`
  - 其余字段集合一致；流排序一致：`sortTracks` → `IsExternal` 升序（外挂在后）、`IsForced` 降序、`IsDefault` 降序、`Index` 升序；`Type==='Data'` 跳过；`EmbeddedImage` 显示成 Image；字幕/音轨额外显示 Default/Forced/External；视频额外显示 IsAnamorphic/IsInterlaced/Rotation/Timestamp/VideoRange/DoVi*；`Path` 仅管理员显示；多版本用分隔线拼接（`MediaSources.length>1` 时前面多一个换行）。
- **推荐**：新增 Jellyfin 专属菜单项「媒体信息」+ 独立弹窗（遵守 `EgDialogSurfaceStyle`、点外关闭返回取消、只读文本可复制）；在 Jellyfin DTO 与 `JellyfinQuery` 字段白名单补上表缺失字段（保持 Emby 反序列化不受影响）；弹窗内按当前版本分区渲染 `MediaSources`，复制按钮复制该分区文本；大小/帧率按 12.x 习惯优先（12.x 用 `ReferenceFrameRate`，10.x 用 `Average||Real`，字段都在时给出 Presented 值即可），两种版本都不因缺字段报错；`Path` 行由本次权限 `IsAdministrator==true` 控制，不落日志。

### 4.2 「从这里开始全部播放」的队列构建与集数排序

**网页端真实实现（10.10.7 发布包提取，12.4 菜单代码一致）**

- 菜单：`playAllFromHere = Type==='Season' || !IsFolder`；调用 `playbackManager.play({ ids: 同容器全部卡片 ids, startIndex: 当前卡片在容器内的下标 })`。
- `translateItemsForPlayback` **只展开 `items[0]` 一张卡**：
  - 首卡为 Series/Season → `D`：`getEpisodes(SeriesId||Id, {IsVirtualUnaired:false, IsMissing:false, SeasonId: 仅当只有 1 张 Season 卡且首卡是 Season ? 该季 : undefined, SortBy: undefined})`；不 shuffle 时从头扫描，**第一集 `UserData.Played===false`** 记为该集下标 `StartIndex`；多卡且首卡是 Season 时只统计当前点击那张季的集，找不到未看则退回该季第一集下标，再退回 0；结果**整表替换为这一部剧/季的集列表**（其余卡片被丢掉）。
  - 首卡为 Episode 且列表里只有它 → 拉全剧集列表找自己下标；首卡为 Folders/Playlist 等 → 子项列表。
  - 其余首卡（电影等）保持原列表。
- `startIndex` 换算：展平前按「在起始项之前的分组长度」累加；`U()` 取 `items[startIndex]`，越界回退 0。
- 播放队列实测原型结果（`WebPlan` 复刻 10.10.7 上述规则 vs `RecommendedPlan`）：

| 场景 | web 规则实测 | 推荐规则实测 |
|---|---|---|
| 电影网格 `[m1,m2,m3]` 点 m2 | queue=[m1,m2,m3] start=1 → m2 | queue=[m2,m3] start=0 → m2 |
| 季内单集 `[e1,e2(已看),e3(已看),e4]` 点 e2 | queue=[e1..e4] start=1 → e2 | queue=[e2,e3,e4] start=0 → e2 |
| 季页单卡 `[se1]`（e2 已看） | queue=[e1..e4] start=0 → e1 | queue=[e1..e4] start=0 → e1 |
| 剧页季卡 `[se1,se2]` 点 se2（se2 全未看） | queue=**整剧 6 集** start=4 → x1 | queue=[x1,x2] start=0 → x1 |
| 剧页季卡 `[se1,se2]` 点 se1（e2,e3 已看） | queue=整剧 6 集 start=0 → e1 | queue=整剧 6 集 start=0 → e1 |
| 剧页整剧卡 `[series]`（e2,e3 已看） | queue=全剧 start=0 → e1 | queue=全剧 start=0 → e1 |
| 合集/文件夹首卡 `[box,m3]` 点 m3 | queue=[b1,m3] start=1 → m3 | queue=[m3] start=0 → m3 |
| 全部已看 `[e2,e3]` 点 e2 | start=0 → e2 | start=0 → e2 |

- 观测到的网页端怪癖：① 把起点之前的卡片也放进队列（为了「上一项」能退回去），但容器卡在起点之前不会被展开，展平后可能退到一张不可播的卡；② 只有首卡参与展开，多卡时点第 2 张季卡得到的是整剧列表而不是那一季；③ 多卡时用 `ids` 排序还原顺序。
- **推荐给 Momoka 的实现（`RecommendedPlan`）**：
  1. `LibraryPage` 把当前可见卡片序列 + 点击下标传给 Shell（现有 `siblings` 只在整页全是 Episode 时非 null，不够用；可仿 `select` 回调另加一个只读回调，或复用 `ViewModel` 当前卡片集合）。
  2. 起点 = 点击卡片；从点击卡开始（不含之前的卡）展开：可播条目直接入队；Season/Series 用 `ItemBatchPlayback.CollectAsync` 同源分页读取并校验（`TotalRecordCount`/重复页/身份代次），起点取该容器内第一集 `Played!=true`（全部已看取第一集）；Folder/BoxSet 递归收集子项，起点=容器首项；空容器沿用 CollectAsync 抛错路径转 `Notify` 警告，不静默跳过。
  3. 集数排序对齐播放器：Series 用 `ItemDetail.AirOrder`；Season 目前 `CollectAsync` 用 `SortBy=Number` 保留服务器顺序——与 `PlayerViewModel.LoadSeriesEpisodesAsync` 把单集列表统一成 `GetEpisodes(seriesId,null)+AirOrder` 的口径不同，**建议「从这里」在季卡上也先取全剧集再按 AirOrder 定起点**，或在 `CollectAsync` 增加排序选项，避免「播完一集后上一集/下一集」列表与起点错位。
  4. 调用 `shell.PlayAsync(queue[start], episodes: new UserPlaybackQueue(queue) { CurrentIndex = start })`；`UserPlaybackQueue` 会触发 `HasAggregateQueue`，播放器不会把它换成全剧列表（自动连播按该队列走）；确认 `PlayerViewModel.StartPlaybackAsync` 对 `episodes` 的 `Rebind` 保留 `CurrentIndex`（已实现：`queue.Rebind(boundEpisodes)`）。
  5. 异步守卫沿用 `PlayLibraryAsync`：`card.IsCurrent && IdentityKey 一致 && session.IsAvailable`，取消/超时/权限变化代次由 `EmbySessionScope` 托管；只对 Jellyfin 显示（通过 `Supports`/`jellyfin` 分支）。

### 4.3 「选择（多选）」接入 LibraryPage 的状态同步

**现状（代码 + 既有离线探针 `ShellNavigationProbe.LibraryBatch.cs` / `LibraryPage.Selection.cs`）**

- 菜单「多选」在 `ItemCommands.Rows()` 最前面插入（`AutomationId=LibrarySelectItem`，glyph `\uE762`，文字「多选」），点击 → `select(card)` → `LibraryPage.SelectionCallback()` → `BeginSelection(); CardWall.Select(currentIndex)`。
- `SelectionCallback` 返回 null 的条件：页面已卸载/正在选择/导航代次变化/查询不再是当前查询/`!CanSelectItems`/`!CanSelectCard(card)`；`CanSelectCard` 要求 `card.Scope.IsAvailable` 且 `ItemBatch.Commands.Any(cmd => ItemBatch.Allowed(cmd, source, new(card.Item, card.CollectionMembership), perms))`。
- 进入多选后：`CardWall.SelectionMode=Multiple`、`LibraryBatchSurface` 可见、`ApplySelectingToCards()`、`OnBatchMenuOpening` 用 `ItemBatch.Commands` 生成批量菜单（Play 子菜单 Play/PlayFromBeginning 等）；选中/取消由 `CardWall.SelectedItems` 驱动计数徽标；`OnCardContextRequested` 在多选态改走批量选择逻辑；`EndSelection` 还原。既有离线探针已覆盖 Jellyfin PosterCard/ThumbCard 多选态截图与 `LibraryBatchSurface` 可见性断言（前序工作，无本次改动）。
- **实测缺口**：探针输出（§2.1 与 `ItemBatch.Allowed` 源码）显示 Jellyfin 下 `CollectionFolder`（以及 `Person`，`TracksUserState=false` 且 `AddToCollection` 排除）没有任何 allowed 批量命令 → `CanSelectCard=false` → 媒体库卡片/人物卡片上「多选」不出现；而网页端 `multiSelect` 只要求来自 card 且非 TV 浏览器。
- 此外 Jellyfin 批量命令集比网页端/Emby 少：`Play/PlayFromBeginning/Shuffle/Delete` 仅 Emby；`AddToPlaylist` 仅 `CanAddVideo`；`RefreshMetadata/ScanLibraryFiles` 仅 Emby；`ResetMetadata` Jellyfin 恒 false（正确）。
- **推荐**：
  1. 把「能否开始多选」与「是否有批量命令可执行」解耦：`CanSelectCard` 在 Jellyfin 改为卡片来源 + 可用作用域即可（多选态下如果某卡没有任何可用批量命令，批量菜单相应行隐藏/置灰，但选择本身可用）；至少让媒体库卡片能进入多选（选中后可执行的批量项用 `ItemBatch.Allowed` 逐项过滤）。
  2. 对齐 Jellyfin 的 `ItemBatch.Allowed` 与新的 Jellyfin 菜单规则（同一份 helper：`supportsAddingToCollection`、`supportsAddingToPlaylist`、`CanDelete(item.CanDelete)`、下载、`PlayFromBeginning/Shuffle` 用 `ItemBatchPlayback.CanCollect` 允许 Jellyfin）。
  3. 「多选」行的顺序是否按网页端放在播放/队列之后；若保持首位，需要在验收截图说明差异（现有测试可能已断言其位置，改动前先查 `ItemMenuTests`/探针断言）。

---

## 5. 建议的改动面（待拍板后落地）

- **Core（Jellyfin 专属规则收拢到独立 helper/partial，如 `ItemMenu.Jellyfin.cs`，不改 Emby/FnNas/Plex 分支返回值）**：
  - 新增 `ItemCommand`：`PlayAllFromHere`、`MoreMediaInfo`、`DownloadAll`（以及若拍板保留则 `CopyStreamURL`）；播放列表三条/编辑播放列表视范围决定。
  - Jellyfin 规则：Series/Season/BoxSet/Playlist 的 `Play` 条件；`PlayAllFromHere` 仅 Season/非目录可播；`Shuffle` 对 IsFolder 非 livetv；`MoreMediaInfo` 条件；`DownloadAll` 按类型（10.10.x: Series/Season；12.x: +BoxSet/MusicAlbum）；`Download` 用 `item.CanDownload`；`Delete` 用 `item.CanDelete`；`AddToCollection` 用网页端 `supportsAddingToCollection`；`AddToPlaylist` 用 `supportsAddingToPlaylist`（含容器）；`Subtitles` 用 `EnableSubtitleManagement || IsAdmin` 对应位 + Video/Virtual 校验；`Refresh` 排除 Program/TvChannel 且直播库不显示扫库。
  - `EmbyItem` 补 `CanDownload`；`MediaStream`/`MediaSource` 补齐 §4.1 字段；Jellyfin 请求字段扩展（仅在 Jellyfin 分支追加 `CanDelete,CanDownload` 等，不改 Emby 请求）。
  - 保持：`HideFromResume`、`ResetMetadata` 对 Jellyfin `Supports=false`；`Supports(newCmd, jellyfin)` 仅放行新 Jellyfin 行。
- **Shell（独立 partial，如 `ItemCommands.Jellyfin.cs` + 新弹窗视图）**：
  - `Rows`/`Invoke`/`Glyph`/`AutomationId` 补新命令；`MediaInfoDialog` 新只读弹窗（不能用现有播放页 50 行的 `MediaInfoDialog` 语义）；`PlayAllFromHere` 队列执行（需页面传可见卡序列/下标）；`DownloadAll` 复用 `DownloadAsync` 收集逻辑但按网页端选类型；若选 CopyStream 则仅写剪贴板不写日志/URL 不带令牌（按 Q1 结果）。
  - 所有异步动作：执行时重查 `ItemMenu.Allows/Supports`、scope 可用/身份/权限代次、取消与错误分类、迟到结果丢弃、卡片回收（`card.IsCurrent`）守卫；弹窗遵守 `EgDialogSurfaceStyle`、点外关闭返回取消。
- **路由**：只经 `EmbyClient.Url` + `PathSegment`/`CollectionSegment`/`PlaylistSegment`，禁止手拼 `/Users/{uid}/…`（12.x 顶层映射由 `Url` 负责）；不改 Emby/FnNas/Plex 既有分支。

---

## 6. 需要你拍板的三项产品/安全取舍

### Q1 「复制串流URL地址」的令牌边界
Jellyfin 12 默认关闭旧式 `?api_key=`；项目红线禁止令牌进 URL/日志。可选：
- **A（推荐）取消该项**：不提供复制串流 URL，媒体信息弹窗里可复制路径/文本信息即可（保持零令牌泄漏面）。
- B 复制无令牌直链（`/Videos/{id}/stream…`，无任何凭证）：用户粘贴到外部播放器会 401，但满足「给个地址」；需明确接受此限制。
- C 复制带令牌的 URL：与红线冲突，**不建议**（Jellyfin 也无短期 URL 令牌机制）。
- D 改成「复制播放信息文本」（不含令牌）。

### Q2 菜单措辞：完全采用 jellyfin-web 中文习惯 vs 七字宽度约定
- **A（推荐）网页措辞 + 仅超限项缩写**：采用「加入集合」「添加至播放列表」「修改图片」「修改字幕」「删除系列/删除剧集/删除/删除媒体」「编辑元数据」「刷新元数据」「刮削元数据」「媒体信息」「全部下载」「从这里开始全部播放」中 ≤7 字的全部原样；唯一超过 7 字的「从这里开始全部播放」（9 字）缩为「从这里开始播放」（7 字）或「从这里播放」（5 字）。
- B 完全照抄网页端（「从这里开始全部播放」9 字，突破七字约定）。
- C 全部沿用 Momoka 现有短文案，只给新行起新名（例如「从此播放」「媒体信息」「全部下载」），不追求与网页端逐字一致。

### Q3 Jellyfin 10.10.x 与 12.x 能力漂移项的呈现
已知漂移：`全部下载` 类型集（10.10.7 Series/Season；12.4 +BoxSet/MusicAlbum）、下载/复制 URL 的令牌与实现（12 无 `?api_key=`）、播放列表移动三条是否统一要求 `CanEdit`、分享 URL 拼法、媒体信息大小/帧率显示字段。
- **A（推荐）按版本感知，仅对真实协议差异显隐**：用现有 `ServerCapabilitiesProfile.UsesJellyfin12Routes`/`ServerVersion` 门控（如 BoxSet「全部下载」只在 12+ 显示；10.x 仍显示 Series/Season 的）；纯展示差异（大小/帧率格式）不做隐藏，按收到的字段渲染；安全类（令牌）两版本统一遵守红线。
- B 统一按 10.10.x 能力（更保守，12.x 也少给 BoxSet 全部下载等）。
- C 统一按 12.x 新能力（菜单一致，但 10.10.x 上某些新项可能点下去 404）。
- D 不按版本显隐，全部依赖 `item.CanDelete/CanDownload` 等字段与权限位；没有字段支撑的项默认隐藏。

> 另有一项建议随实现一并修正、如你不同意请说明：Jellyfin 的「修改字幕」显示条件由 `EnableSubtitleDownloading || EnableSubtitleManagement` 收紧为网页端的 `EnableSubtitleManagement || IsAdministrator`（并校验 `MediaType==='Video'`、`LocationType!=='Virtual'`）；`CanUploadSubtitles` 仍只认 `EnableSubtitleManagement`。

---

## 7. 范围外（明确不做 / 单列）
- 直播（Timer/SeriesTimer/Program/TvChannel/Record）、音乐（Audio/MusicAlbum/MusicArtist/MusicGenre/InstantMix/EditLyrics/ViewAlbum/ViewArtist/ViewLyrics）、分享（Share）、评分（Rate）、播放队列（AddToQueue/PlayNext 的网页端语义）：不属视频媒体卡片范围；Momoka 既有 `ItemCommands.Queue.cs` 保留。
- 播放列表内条目菜单（编辑播放列表/移除/置顶/置底）在本次历史专项中未接入。当前播放列表视图入口已存在，现行边界见 §9。
- 真实 Jellyfin 10.10.x / 12.x 服务器联调：本轮仅离线原型、离线夹具与开源源码核对；实现交付时再补匿名离线实例的真实菜单/弹窗/多选截图（按 [实跑取证](guides/runtime-proof/README.md)），并标注未连接真实服务器。


---

## 8. 实现结果对照（2026-12-25，拍板后）

用户拍板 `1A 2A 3A`：**不做「复制串流 URL 地址」**；其余行采用 jellyfin-web 中文习惯，仅把超过 7 字的「从这里开始全部播放」缩成 7 字 **「从这里开始播放」**；**按版本感知**只对真实协议差异显隐（合集「全部下载」仅 12.x+，剧/季两版都有；纯展示格式差异按收到的字段渲染），令牌安全两版统一。默认修正一并落地：Jellyfin 的「修改字幕」收紧为 `EnableSubtitleManagement || IsAdministrator`，并要求 `MediaType == Video`、非 `Virtual`、排除直播/人物/用户视图/计时器/本地条目；`CanUploadSubtitles` 仍只认 `EnableSubtitleManagement`。

### 8.1 Core（`src/Momoka.Core/Emby`）

- `JellyfinMenuRules.cs`：Jellyfin 专属判据集中一处（`CanPlay`、`CanPlayAllFromHere`、`CanShuffle`、`SupportsAddingToCollection` / `SupportsAddingToPlaylist`、`CanEdit*`、`CanEditSubtitles*`、`CanIdentify`、`CanRefresh`、`SupportsMediaInfo`、`SupportsDownloadAll(item, uses12)`、`IsLocal`）；Emby／飞牛／Plex 分支不调用。
- `ItemMenu.cs`：新增 `DownloadAll`、`MoreMediaInfo` 两条 Jellyfin 行（`PlayAllFromHere` 与 Emby 共用枚举，由 `Supports`/`Allows` 按后端分派各自判据）；Jellyfin 的剧/季/合集卡在 `Opening` 得到播放、从这里开始播放、随机播放、打开；组织段给「全部下载」「下载」（单文件且非 Book、`CanDownload != false`）；元数据段给「媒体信息」；`Allows` 增加条目级 `CanDownload` / `CanDelete`、版本感知的 `SupportsDownloadAll` 与 `UsesJellyfin12Routes` 透传；新增 `For(..., jellyfin12Routes)` 参数（Emby 专属装配在 `ItemMenu.Emby.cs`，Plex 在 `ItemMenu.Plex.cs`，互不越界）。
- `JellyfinMediaInfo.cs`：按 jellyfin-web `itemMediaInfo.js`（10.10.7／12.4）生成弹窗模型：容器/格式/路径（仅管理员显示路径）/大小（10.x 与 12.x 大小文案不同）、流排序（外挂最后 → 强制 → 默认 → Index）、按版本取帧率字段（10.x `AverageFrameRate || RealFrameRate`，12.x `ReferenceFrameRate`）、跳过 `Data` 流；复制文本只含标签与值，**不含 URL、路径凭据或令牌**。
- `EmbyItem.cs` 增加 Jellyfin 媒体信息所需字段与 `CanDownload`；`ItemIdentify.Supports(item, jellyfin)` 为 Jellyfin 收录 `Book`；`JellyfinQuery.MenuFields` 在列表请求白名单后补 `CanDelete,CanDownload`（Emby 请求不变）；`ServerCapabilitiesProfile` 增 `UsesJellyfin12Routes`，`SupportsSelectionPlayback` 扩到 Jellyfin；`ItemBatch` 的 Jellyfin 批量规则对齐 `JellyfinMenuRules`（Play/Shuffle/Delete/Refresh/AddToCollection/AddToPlaylist）。

### 8.2 Shell（`src/Momoka.Shell`）

- `Views/ItemCommands.Jellyfin.cs`：`PlayAllFromHereAsync`（只收点击卡及其后当前可见、同来源可收集卡，季/剧展开并按播出顺序从未看那一集起播，空容器给出提示条）、`DownloadAllAsync`（复用 `DownloadGate`／`SaveAsync` 逐项落盘，剧/季走单集列表、12.x 合集走 `ItemBatchPlayback.CollectAsync`）、`JellyfinMediaInfoAsync`（按 id 重拉完整条目再建模，卡片回收／换号／权限回收后丢弃迟到结果）。
- `Views/ItemCommands.Download.cs`：下载链（队列、落点、保存与进度提示）从 `ItemCommands.Server.cs` 拆出共用，`ItemCommand.DownloadAll` 每个文件前仍重查「全部下载」与单条下载权限。
- `Views/JellyfinMediaInfoDialog.cs`：只读媒体信息 `ContentDialog`，按版本分区渲染并支持逐块/整版复制。
- `Views/ItemCommands.cs` 把 Jellyfin 容器卡的「播放」展开为队列，处理新增三条命令的执行与图标。菜单打开或重排时通过 `LibraryPage.SelectionCallback` 判断当前卡片能否多选，点击时再次核对。
- `ItemMenu.For` 将 Emby 和 Jellyfin 的「多选」放在用户状态之后、组织之前。`Join` 跳过空组，只在非空组之间留一条分隔线。Plex 在页面允许时置顶，飞牛媒体库当前不提供多选。
- `Views/LibraryPage.Selection.cs`：能否进入多选改看能力位 `SupportsBatchSelection`（卡片来源与作用域），Jellyfin 媒体库卡与人物卡也能进入多选态，批量命令仍逐项过滤；`LibraryPage.xaml.cs` 把当前可见卡片传给菜单，多选回调与 Emby `PlayFromHere` 并存。
- 范围外：不做复制串流 URL、不做 Jellyfin 独有播放列表页/菜单、不覆盖直播与音乐页。

### 8.3 测试与验收证据

- Core 单测：`ItemMenuTests` 72/72、`JellyfinMenuMatrixTests` 31/31、`JellyfinMediaInfoTests` 6/6、`ItemBatchPlaybackTests` 36/36、`ServerCapabilitiesProfileTests` 5/5、`JellyfinSubtitleUploadTests` 55/55、`ServerPlaylistTests` 98/98、`EmbyTests` 226/226。
- 真实 `MenuFlyout` 用户流程：`Momoka.ItemUserStateOrderTests` 100/100（含新增两条：「多选」排在用户状态段之后、组织段之前并自成一段；无用户状态行的媒体库卡退到组织段之前），覆盖从这里开始播放、全部下载（10.x/12.x 合集差异）、媒体信息弹窗与复制、取消、403、权限回收与卡片回收；`Momoka.EmbyCardMenuTests` 31/31、`Momoka.AniBtEntryTests` 51/51、`Momoka.PlexAffordanceTests` 85/85、`Momoka.DetailDeleteCommandTests` 51/51 一并复跑通过。
- 匿名离线实跑探针：`tools/publish.ps1 -WithProbes` 后运行 `tools/probe-gate.ps1 -Mode run -Section jellyfin-card-menu -Screen 1 -CopyScreenshots -ArchiveDirectory artifacts/probes/jellyfin-card-menu-v2`，**总 1，通过 1，红 0**，`summary.json` 判定 `pass`、退出码 0；归档含 `shell-probe.json`、`summary.json`、`screens/logs/jellyfin-card-menu-{movie,series,mediainfo,selection,limited}-{10,12}-screen.png` 共 10 张真实窗口截图与假服务器回执（含请求路径、从这里开始播放队列、下载落盘文件名、多选批量命令）。截图目视：电影菜单顺序为 播放 → 从这里开始播放 → 详细信息 ── 标为已播放 → 加入收藏 ── **多选** ── 加入集合 → 加入播放列表… → 下载 ── 编辑元数据… → 媒体信息 → 删除媒体；媒体信息弹窗显示 4K HDR、容器/格式/路径/大小、视频与音频分块；多选态显示已选 4 项；权限收紧后的菜单只剩播放、从这里开始播放、详细信息、标为已播放、加入收藏、加入播放列表…、媒体信息。
- 边界：全部是匿名离线假服务器的实跑与单元/流程证据；**未连接真实 Jellyfin 10.10.x／12.x 服务器**，真实服务器权限字段与 `CanDownload/CanDelete` 取值、真实媒体文件下载、真实播放与网络条件未验证；探针只读假 HTTP，不登录、不读配置/凭据、不写入真实服务器。

## 9. 当前菜单与证据范围（2026-12-31）

用户明确按各自网页端调整观看操作。以下规则替代 §0–§8 中相应的历史安排，适用于媒体库、主页货架、搜索、收藏、合集、文件夹与详情子卡片的普通更多菜单，详情主项另按页面过滤。

### 9.1 已核对的官方源码

本轮只读核对 Jellyfin Web v10.10.7、v12.2 与 v12.4 的公开源码。v12.2 和 v12.4 的 `src/components/itemContextMenu.js` 逐字一致，SHA256 均为 `56581F99740CD9F8D09B7DB783CE3EB21797906241E273697F5CD7255785A279`。归档在忽略目录 `artifacts/menu-check/jelly/`，包含普通菜单、卡片构造、详情调用及独立观看按钮的相关文件。菜单源码只用于核对，没有复制进产品。

普通更多菜单没有观看和收藏行。网页使用独立悬浮按钮切换观看与收藏，观看按钮按 `Played` 二选一，断点不增加第二个观看方向。Momoka 保留卡片和详情已有的独立状态入口，普通更多菜单同步移除这两类行。

### 9.2 分组、权限与页面

| 非空分组 | 当前顺序及条件 |
| --- | --- |
| 播放 | 从头开始、从这里开始播放、可用时追加到队尾、下一项播放、随机播放。队列行依赖当前可操作播放器，失效后重排并在执行前复查。 |
| 组织 | 页面允许时先多选，再加入集合、加入播放列表、全部下载或单文件下载、删除。删除属于这一组。 |
| 元数据 | 编辑元数据、修改图片、修改字幕、刮削元数据、媒体信息、刷新元数据、当前合集允许时移出成员。 |

只有相邻非空组之间显示一条分隔线，空组不留空白。MoviePilot／AniBT 保留既有独立组与资格判断。详情主项关闭普通播放、从这里开始播放及随机播放，保留客户端从头开始等原有详情入口。普通更多不加入整机扫描或查看遗漏集。

单文件下载要求条目明确返回 `CanDownload=true`，删除要求 `CanDelete=true`，同时继续核对当前来源和账号权限。缺字段、`null` 或 `false` 都不显示对应行，直接调用命令也被拒绝。剧／季的「全部下载」按账号下载权限，12.x 额外允许合集，逐文件执行时仍重查该文件的下载资格。

播放列表视图入口已存在，可阅读列表及其成员。网页独有的成员编辑、移除、置顶和置底菜单仍未接入，不能从已有协议方法推断 UI 已交付。「复制串流 URL 地址」沿用用户已经明确排除的决定。

### 9.3 验证边界

官方静态源码、匿名夹具测试与实际 Momoka 窗口截图分别记账。相关可重复入口为 `JellyfinMenuMatrixTests`、`ItemUserStateOrderTests` 和 `jellyfin-card-menu` 探针，具体本轮结果以交付记录为准。未连接真实 Jellyfin 10.10.x／12.x 服务器，尚无真实账号下的逐页菜单、播放、下载或写入验收。
