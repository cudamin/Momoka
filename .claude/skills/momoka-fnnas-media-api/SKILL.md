---
name: "momoka-fnnas-media-api"
description: "Develop or review Momoka's 飞牛影视 / fnOS media backend: Core/FnNas transport, authx, login, media mapping and playback, plus the native account and server-settings pages in single- and multi-server layouts. Use when changing FnNasClient, FnNasMediaAdapter, FnNasTaskWatch, HomeViewModel.FnNasTasks, FnNasPasswordViewModel / FnNasPreferencesViewModel, FnNasLibrariesPage / FnNasUsersPage / FnNasSettingsPage / FnNasTasksPage, or investigating library arrival notifications, task polling, trimemedia login and signatures. Excludes the fnOS system WebSocket API; shared playback and shell lifetimes belong to their domain skills."
---

# Momoka — 飞牛影视媒体协议

项目规则以 [CLAUDE.md](../../../CLAUDE.md) 为准。这里只管理飞牛影视媒体服务（`trim.media` / `trimemedia`），不包含 fnOS 的系统用户、文件管理和 WebSocket 管理接口。飞牛音乐库的独立协议证据见 [飞牛音乐协议](../../../docs/飞牛音乐协议.md)，音乐界面与底部播放栏仍按统一音乐库处理。

## 证据与版本

2026-10-15 只读核对用户指定服务器：网页 **0.9.8**、媒体服务 **0.8.43**，读取官方前端及网页设置的四个管理分区，没有修改真实服务器或播放媒体。2026-10-19 重新读取同一版官方前端，确认设置抽屉是「帐号」（修改密码、播放偏好、外观）与「影视服务器」（媒体库、用户、设置、任务计划）两组，并在真实服务器上只读打开七项页面核对渲染与返回。版本是观测值，不是兼容范围承诺；离线测试不证明真实播放或真实写入。

新部署先读 `/v/` HTML 引用的资源，再读 `sys/version`。本次官方资源：SDK/签名 `14a77ac952fc83b785b65592c335e16d-BGXwY7Sz.js`，库编辑/播放 `74c95604043427f0bee1d0e16bfa53af-DZn1lJtt.js`，用户 `7dfb4cf67742cb0660305e56ef816c53-BJTi2E5L.js`，服务器设置 `b3eacd33433b31b5252351032c9b3e7a-DRui1aGd.js`，任务计划 `0ebb429fa86d481c2630fac53db1c91c-Bc6lVx_J.js`。这些仅用于追溯，不能硬编码为下载地址。社区文档和 MoviePilot 只能补充线索，不能覆盖当前官方实现。

## 实现归属

`src/Momoka.Core/FnNas/`：`FnNasEndpoint` 管入口和路径段，`FnNasSigner` 管纯签名/密码摘要，`FnNasHttp` 是唯一 HTTP 边界，`FnNasClient` 管路径和字段。共享目录/详情模型和会话通过适配层接入，不把飞牛 API 路径塞进 Emby 请求逻辑。

条目「更多」菜单的写入面（2026-10-19）：`FnNasItemActions` 拼刷新、删除、手动匹配的正文，`FnNasMetadataEdit` 管编辑元数据四格，`FnNasClient` 管 `media/itemfile`、`item/refresh`、`item/getEditDetail`／`saveEditDetail`、`scrap/*` 与带 `media_guids` 的删除。协议取自官方前端 0.9.8；这些调用的真实写入没有在用户服务器上执行过。

会话/DI/显隐见 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)；播放请求、内置与外部后端和管线见 [momoka-playback](../momoka-playback/SKILL.md)。

**没有片头片尾数据。** `item/{guid}`、`play/info`、`stream/list` 都没有章节或 marker 字段（抓包文档与官方前端 0.9.8 均未见）。跳过的「服务端一半」在飞牛上永远为空，实际只用播放器按文件章节识别；不要为一个猜出来的字段去请求不存在的路由。

## 登录与签名

入口统一以 `/v/` 结尾；粘贴 `/v/login?redirect_uri=…` 时剥除页面和查询。现行登录 `POST api/v2/user/loginByPassword` 发送 `username`、`password = SHA256(明文)` 小写十六进制、`app_name = trimemedia-web`。返回 token 可用于 v1 业务接口；密码错误不能回退废弃的 v1 明文登录。

官方 authx 已定案：`nonce=<六位数字>&timestamp=<毫秒>&sign=<小写 MD5>`；签名是 `MD5(secret + "_" + pathname + "_" + nonce + "_" + timestamp + "_" + MD5(data) + "_" + appKey)`，不含用户 token。常量是前端公开的应用身份，不是用户凭据。

- GET 遍历 `URLSearchParams`，先跳过值为字面量 `undefined`/`null` 的项，再按 key 存储（后值覆盖），key 排序、重建查询并解码后取摘要。`?a=old&a=null` 仍是 `a=old`。
- POST/PUT/DELETE 对实际发送的 JSON 原文取摘要；空正文与 `{}` 不等价。pathname 包括部署前缀和 `/v`。覆盖非 ASCII、空白、加号、重复 key 和空正文测试。
- 官方 SDK 对 `/sys/img/`、`/img/`、`/concat/`、`/media/` 前缀豁免签名；原始 `media/range` 仍使用 Authorization，免签名不等于免身份。

细节及历史分歧见 [传输与鉴权](references/http-and-auth.md)。

## 响应与凭据

先核 HTTP，再核 `{code,msg,data}` 的 `code == 0`；HTTP 200 不证明业务成功。data 可能是对象、列表或标量。错误文案由客户端生成，不把可能回显凭据的 msg 原样记录或展示。令牌只走 Authorization；图片进程内下载，播放器头走现有安全传递路径；重定向核来源。访问码 Cookie 与 token 分开，`/c/{code}` 在设备根路径，不在 `/v/` 下。

File/operation permission code `-16` is not proof of rejected credentials; `-2`, `-15` and HTTP401 retain identity failure semantics. Explicit permission codes `-5`/`-16` must not be downgraded as optional reads even when accompanied by a transient/503 marker. [Classification tests](../../../tests/Momoka.Tests/README.FnNasErrorClassification.md) (main suite, `R004` cases) run anonymous read/error boundaries, not the authentication chain.

## Library categories, root types and folder drill-down

`mediadb/list.category` classifies the library, not its contents. Live read-only check on 2026-11-01 (0.9.8 / 0.8.43): the library named 混合影片 had `category=Movie` but contained 12 shows + 1 movie + 1 folder (14 items); 电视节目 had `category=TV` but also held 2 movies and 7 folders (54 items). The official library root always asks All — `tags.type=[Movie,TV,Directory,Video]` — and so must Momoka. Narrowing by category showed only 1 of 14. FnNas libraries are also never Emby section libraries in the Shell (no tab strip).

Folders use `poster_list` in `item/list` (BT had four child posters); there is no single `poster`. The official card composes 1–4 of them into a cover wall, and Momoka maps them to `EmbyItem.PosterPaths` and renders the same 1/2/3/4 layouts. Libraries (`mediadb/list`) instead carry `poster_type` (0 = Multiple, 1 = Single) plus a `posters` array; with Multiple the official library card takes the first three unique posters side by side, and only Single uses the uploaded `poster`. Momoka maps those to the same `PosterPaths` (max 3) and draws the three-column library wall; a live read-only check on 2026-11-02 matched the web card's first three posters. Folder drill-down sends `parent_guid` with an empty `tags` object and **must omit `exclude_grouped_video`**: the same server answered `total=0` for `parent_guid + exclude_grouped_video=1`, while omitting it returned BT's 47 videos. Library roots keep `exclude_grouped_video=1` so episodes/seasons stay grouped. `HomeLatest.LibraryTypes` follows the same All set for FnNas shelves.

## 入库更新与任务轮询

2026-11-10 核对官方网页 **0.9.8**／媒体服务 **0.8.45** 的完整 65 个 JS，未发现影视入库 WebSocket/SSE 通道。该结论只覆盖这版网页，不证明其他客户端或未公开服务端接口不存在。不要把 fnOS 系统 WebSocket、flv 的媒体流 WebSocket 或页面内 `EventEmitter` 当成影视入库推送。

| 帐号 | 官方网页 | Momoka 当前行为 |
| --- | --- | --- |
| 普通账号／非管理员 | 不查 `task/running`，也没有影片列表周期刷新；页面挂载、可见启用、查询变化等按需读取 | 进入／返回首页和手动刷新读取；停留原页不会自动发现入库 |
| 管理员 | 适用页面首次 GET `task/running`；每次请求完成后等 3 秒再读，不重叠 | 只对首页当前在线管理员启用；离页取消，权限变化重新核对 |

- 首页检测的是**任务快照中某库的扫描任务消失**：旧、新列表分别筛精确 `type == "TaskItemScrap"`，取去重 `ancestor`，比较旧集合减新集合。不按 `status` 过滤；任务新增、状态从 Running 变 Success 但仍在列表、同库仍有另一个扫描任务，都不触发。不能把它简化成“任务列表真假”或声称已收到新媒体事件。
- 触发后只重读 `mediadb/list`、`mediadb/sum`。已有非空货架不重拉 `item/list`；计数变零隐藏，新库或空库变非空才首次读取对应货架。管理员任务轮询不是每 3 秒刷新全部影片。
- `media:library:refreshed` 是手动 `mdb.refresh` 成功后发出的页面本地事件，任务轮询不发。`staleTime=5000` 只标记缓存过期；首页返回时的 30 秒常量仅节流继续观看的 `play/list`，两者都不是最新影片的定时刷新。
- 协议与基线归 `src/Momoka.Core/FnNas/FnNasTaskWatch.cs`，首页消费归 `HomeViewModel.FnNasTasks.cs`。保留上次成功快照，读取失败不当成空任务；使用当前 `IsAdministrator`／`PermissionRevision` 和身份寿命，拒绝旧身份或旧权限响应。官方 TaskStore 跨多个路由存活，Momoka 有意收窄到首页，不称全局行为完全一致。
- `task/running` 返回 `{code,msg,data}` 中的任务对象数组；官方免 `authx`，仍需身份。Momoka 既有额外签名的请求已在上述服务版本只读成功，不据此改共享签名策略。实服任务读取、目录和计数成功不证明真实入库通知送达；本次没有安排真实入库，也未实测普通账号请求任务接口会被服务端怎样拒绝。

继续修改时先读仓库 [媒体库实时更新](../../../docs/媒体库实时更新.md)，其中保留官方产物名称、哈希与调用条件；版本变化后重新核对。回归入口为 `FnNasTaskWatchTests`、`HomeFnNasTaskTests`，分别覆盖任务／权限基线和首页目录／货架生命周期。给普通账号补周期拉取或扩大管理员货架刷新属于新的产品行为，不能说是照搬当前官方实现。

## Optional reads and transfer budgets

Ordinary API requests retain a 30-second total deadline. Byte downloads and multipart uploads use a separate five-minute total deadline; caller cancellation, response-size bounds and same-origin redirects still apply. A 32-second fake response test exercises the old deadline boundary without contacting a server.

Post-login configuration, detail stream/progress and translated genre/country labels are supplementary reads. Only named transport failures, server failures, missing resources or unsupported operations may be skipped. Authentication, permissions, signatures, caller cancellation, malformed responses and unknown errors still propagate. Token restore still requires anonymous server detection. Keep the detected server ID when optional configuration is unavailable, and reject a different returned ID. Admin checks share `FnNasMediaAdapter.Flag` with identity mapping.

Carousel artwork supplements use the same `CanSkipOptionalRead` rule. An expired identity (-2 or HTTP 401) reaches the actual session reauthentication path, while a transient 500 retains the list without inventing artwork. `Momoka.ServerSettingsReviewTests` covers list → artwork failure → actual reauthentication/retry using only anonymous in-memory HTTP.

Duration is per media version. A live 0.9.8 / 0.8.43 response on 2026-10-26 had `item.duration=0` and omitted `play/info.duration`, but the matching `video_streams[].duration` was positive. `Sources` first uses the file's finite positive duration, then a video stream with the same `media_guid`. Only a positive server item/play-info duration may fill unknown sources; afterwards the default source may supplement the item's display duration. That display fallback must not fill another source or a FnNas playback request. The planner takes the selected source duration, or zero when unknown; other backends retain their item fallback. Keep the saved position. `FnNasMediaTests.VersionDurations` runs actual detail → planner → record boundaries for missing, zero, non-finite and multi-version cases; it is not live playback or Finish/EOF verification. Playback reports still floor both time fields to integer seconds.

File size is also per version. The official 0.9.8 details bundle (`74c95604043427f0bee1d0e16bfa53af-DZn1lJtt.js`) loads `R.stream.list`, chooses `files.find(file.guid === currentVideoStream.mediaGuid)` in `gD`, and renders `currentFile.size` in `wle`. `Sources` reads that file's `size` as a positive integer byte count directly, without a double conversion or an extra request. Unknown, non-positive, fractional and overflowing values remain unknown. `media-source-size-fixture` runs actual Core adapters with anonymous HTTP; it is not a live server or playback measurement.

Live token restore, library reads, original playback and persisted resume passed with the built-in libmpv standalone pipeline on that measured version. This is not validation of management mutations, every media file or other versions; see the dated boundary in [飞牛影视](../../../docs/飞牛影视.md).
Password changes are committed by `EmbySession.ChangeFnNasPasswordAsync`: cancellation is accepted before dispatch, but leaving the page after dispatch cannot discard confirmed credentials. Source revocation, a replaced login generation, changed address or changed saved password rejects a late result. Do not revive a signed-out account or silently enable remember-password. Explicit-source native settings pages require source availability, not default-source equality.

## Item fields that are ids or machine readings

`genres` is a list of FnNas's own numeric genre ids in `item/list`, `item/{guid}` and `search/list` — not names. The names live in `GET tag/genres?lan=zh-CN` as `[{id,value}]`, the same table the filter panel uses. `FnNasMediaAdapter.Item` maps ids to names for display (`EmbyItem.Genres`) and keeps the raw ids in `EmbyItem.NativeGenres`, because 「更多类似」 sends the first id as `item/list`'s `tags.genres` — a filter value, never a name. The table is read once per adapter (one `GET`, cached; a failed read is remembered and leaves the raw ids visible rather than inventing or blanking them). Translating here is also what lets `DonghuaRule` and the anime shader tier see 「动画」 on this backend at all.

`subtitle_streams` / `audio_streams` carry only machine readings: `language=chi`, `codec_name=subrip`, and an English title from the muxer (「Simplified, Mandarin Chinese」). Track labels are therefore built in Core, not copied: language code → Chinese name, codec → the player's short name (`subrip` → SRT), title words that name a variant → their Chinese name (`Traditional 1` → 繁体 1, the number kept because it separates two same-language tracks), and a title that only repeats the language is dropped (`bul` + 「Bulgarian」 → 「保加利亚语 · SRT」). A part that is not recognised is copied whole — no word-by-word translation. Display only — `MediaStream.Title` stays untouched, so title keyword rules and language matching read the original.

Two more `item/{guid}` fields exist only on the detail response and are read there (2026-11-08, same official frontend): **`logos`** is the name plate above the title (`heroTitleProps:{logo:_(item.logos)}` — one image path, the same address shape as `posters`/`backdrops`), mapped to `ImageTags["Logo"]`; **`content_ratings`** is the 家长分级 the detail info row shows (`contentRatings` after the generic snake→camel conversion), mapped to `OfficialRating`. The edit form spells the rating `content_rating` (singular) — read both, detail first. A live 0.9.8/0.8.43 detail response carries the whole key set `guid, imdb_id, trim_id, tv_title, parent_title, title, logos, original_title, backdrops, posters, poster_width, poster_height, vote_average, genres, content_ratings, release_date, runtime, production_countries, overview, is_favorite, is_watched, watched_ts, air_date, season_number, number_of_episodes, local_number_of_episodes, local_number_of_seasons, can_play, type, play_error, parent_guid, ancestor_guid, ancestor_name, ancestor_category, play_item_guid, duration, logic_type, media_stream` — **there is no company/studio and no banner**: `production_countries` is 出品国家, and the page-bottom banner stays empty because `ItemArtwork.Footer` only accepts a real `Banner` image. `vote_average=0` means the server holds no score; the score row is hidden rather than invented.

## Confirmed user-state writes and read-back

Native watched/favorite endpoints acknowledge a write with `code == 0` but return no complete user-state DTO. `FnNasMediaAdapter.SetWatchedAsync` / `SetFavoriteAsync` therefore return `null` after the write, just like a successful no-body response, and do not bundle `GET item/{guid}` into the same retryable operation. `EmbyClient.GetFnNasUserDataAsync` is the separate read-back path. A read failure cannot replay or erase the acknowledged write; authentication, permission, signature, malformed responses and cancellation still retain their own error/lifetime boundaries.

Card commands first apply the acknowledged target field and callbacks, then independently read supplementary user state. `ItemUserStateOrder.RefreshConfirmed` enriches only the still-current confirmed field group, preserving target bits and overlapping edits. A transient read error shows a saved-but-refresh-failed warning; hard read errors remain errors. Detail favorite changes only its confirmed flag and does not perform an unnecessary read, while detail watched preserves the target before refreshing server-derived counts/episodes. Unknown derived fields are not guessed. The native state fixtures use memory-only identities and fake HTTP, not real sign-in, mutations, stop notifications or playback.

## 原生设置目录（2026-10-16 曾退役，2026-10-19 接回）

飞牛影视独占时，设置左栏照官方 0.9.8 设置抽屉分成两组：

- **帐号**：修改密码、播放偏好、外观。对所有已登录的飞牛账号可见。
  - 修改密码：`POST /api/v2/user/passwd`，正文 `{password: sha256(明文)}`，`data` 是新令牌。成功后必须同时替换 `EmbySession` 里这条来源的令牌和已保存密码（`ApplyPasswordChange`），否则下一次自动重登会拿旧密码。
  - 播放偏好：读 `GET /api/v1/user/info` 的 `lan` / `audio_lan` 和 `GET /api/v1/sys/config` 的 `supported_languages`；保存 `POST /api/v1/user/info`，正文只含 `{lan, audio_lan}`，空串表示任意语言。
  - Account-save continuations use the click-time snapshot and editor version. A confirmed password clears only its unchanged submitted draft; later password/language edits remain pending with explicit save feedback, never an automatic server replay. Editing away and back is conservatively a new draft. [Momoka.FnNasAccountEditTests](../../../tests/Momoka.FnNasAccountEditTests/README.md) executes the complete VMs and fixed generator against narrow fake confirmation endpoints; it does not run production password/token/DPAPI persistence.
  - Local persistence is a separate completion: every `SettingsStore.Save`, including Session direct saves, updates the shared unsaved state. The password page reports server confirmation separately and exposes **local-save-only** recovery through narrow `ISettingsPersistence`; it never replays `user/passwd`, restores a source, enables Remember or submits the current new draft. Active Settings/password pages marshal save notifications and revoke old visits on release. [Momoka.SettingsPersistenceTests](../../../tests/Momoka.SettingsPersistenceTests/README.md) uses real Store/Service and the complete VM with a fake confirmation endpoint plus NONSECRET in-memory edits; actual password/token/DPAPI persistence and production reauthentication remain unexecuted.
  - 外观：不新增网页外观页，落到 Momoka 自己的「界面」卡（配色、动效、侧边栏等）。
- **影视服务器**：媒体库、用户、设置、任务计划。只对 `is_admin == 1` 的账号显示；四页是 WinUI 原生页，不是网页内嵌。
  - Administrator eligibility reads the scope's current `IsAdministrator`, not its captured
    playback/token `Connection`. Same-identity confirmations advance `PermissionRevision`; old
    capability reads and management operations cannot apply across it. All four current pages follow
    downgrade/restore notifications without discarding preferences; `TracksPermissions=false`
    account pages keep password confirmation and local-save listeners. See
    [current permission tests](../../../tests/Momoka.CurrentPermissionSnapshotTests/README.md).
    Production authentication success wiring is only statically inspected; anonymous no-credential
    replacement and command guards do not prove real server writes or reauthentication.
  - 媒体库：`mdb/*` 与管理端目录浏览；页面还包含 IPTV 源，但没有恢复网盘/直链。 普通库切为 IPTV 不证明旧库已有直播源；只在原文档明确是 IPTV 且 `iptv.source_type` 为 text／local_file／upload 时，改名可省略源字段保留原源。URL仍走可编辑校验，未知/缺源模式须填写新源，不强制重传已存的文本/文件。文件大小过滤校验仅用于非IPTV且开启过滤；隐藏偏好保留，切回普通库仍拒绝NaN等无效值。`fnnas-library-editor-fixture` 调真实VM与假HTTP，不能据此声明类别转换的真实服务端兼容或实际NumberBox/文件框验收。
  - 用户：`manager/user/*` 与默认媒体库权限。`FnNasUsersViewModel` 为库选项和默认模板分别记录本次读取成功，两项齐备且权限有效才允许新增／默认权限编辑与保存；未读不等于零权限。显式刷新和重附加清旧来源缓存并关闭编辑，普通保存失败保留草稿。执行入口同样守卫，不仅靠 CanExecute／按钮显隐；未知 JSON 与未知库 ID 随原模板保留。`Momoka.FnNasDefaultPermissionTests` 编译实际 Users／Session／Admin／Page／Rows 和固定 MVVM 生成器，仅展示枚举／匿名 HTTP 是边界，不代表真实用户或权限写入验收。
  - 设置：服务器名称、语言、元数据/缓存存储空间、文件监控、搜索索引重建；保存时保留未知字段。**不要**恢复网盘直链开关、GPU 转码或流解析。
  - 任务计划：`task/schedule/*` 与每日开关。

多服务器在线时，设置左栏为每台飞牛建立可折叠组。服务器组默认收起，展开后可见「帐号」三项。绑定的当前服务器账号是管理员时，还会显示「影视服务器」四项。入口绑定对应服务器的会话与权限。[飞牛影视支持](../../../docs/飞牛影视.md)

飞牛独占时可用 `--show-settings` 指定当前账号有权访问的页名。左栏选择、身份刷新和页面缓存见 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)。

浏览与播放仍按 [momoka-verification](../momoka-verification/SKILL.md) 验证协议、错误、重定向、身份/取消、分页和播放进度。区分只读服务器证据、离线测试和真实播放/写入覆盖。

协议变化记录版本与一手来源；维护本技能按 [project skill maintenance](../../../docs/开发与验证.md#项目技能维护) 做结构/事实检查。不得将本机地址、账号、Cookie 或 token 写入仓库。
