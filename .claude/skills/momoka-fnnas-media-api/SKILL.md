---
name: "momoka-fnnas-media-api"
description: "Momoka 的飞牛影视（trim.media / trimemedia）协议层：`/v` 入口、v2 登录、authx 签名、响应与权限码、媒体库分类与条目字段、入库任务轮询、播放与用户状态。Use when changing FnNasClient/Adapter/TaskWatch, the native FnNas account and server-settings pages, or investigating trimemedia login, signatures and library arrival notifications; fnOS system WebSocket and shared playback/shell lifetimes belong elsewhere."
---

# Momoka — 飞牛影视媒体协议

规则归 [CLAUDE.md](../../../CLAUDE.md)。这里只管**飞牛影视媒体服务**（`trim.media` / `trimemedia`），不含 fnOS 系统用户、文件管理与 WebSocket 管理接口；飞牛音乐库的独立证据见 [飞牛音乐协议](../../../docs/飞牛音乐协议.md)，音乐界面与底部播放栏仍按统一音乐库处理。

## 证据与版本

2026-10-15 只读核对用户指定服务器：网页 **0.9.8** / 媒体服务 **0.8.43**；2026-10-19 重读同版官方前端并在真实服务器只读打开七项设置页；2026-11-10 核对 0.9.8 / 0.8.45 的全部 65 个 JS，未发现影视入库 WebSocket/SSE。版本是观测值，不是兼容范围承诺；离线测试不证明真实播放或真实写入。官方前端资源哈希、设置分区与逐条证据见 [传输与鉴权](references/http-and-auth.md) 与 [接口清单](references/endpoints.md)。

## 登录与签名

入口恒以 `/v/` 结尾（粘贴 `/v/login?redirect_uri=…` 时剥掉页面和查询）。现行登录 `POST api/v2/user/loginByPassword`，`password = SHA256(明文)` 小写十六进制，`app_name = trimemedia-web`；v1 明文登录在新服务端一律 `-15`，**不回退**。

官方 authx 已定案：`nonce=<六位数字>&timestamp=<毫秒>&sign=<小写 MD5>`，`sign = MD5(secret + "_" + pathname + "_" + nonce + "_" + timestamp + "_" + MD5(data) + "_" + appKey)`，不含 token。GET 先遍历 `URLSearchParams`，跳过值为字面量 `undefined`/`null` 的项，再按 key 存储（后值覆盖），排序、重建查询并解码；`?a=old&a=null` 仍是 `a=old`。POST/PUT/DELETE 对实际发送的 JSON 原文取摘要；空正文与 `{}` 不等价。

`/sys/img/`、`/img/`、`/concat/`、`/media/` 前缀免签名；原始 `media/range` 仍用 `Authorization`——免签名不等于免身份。常量、历史分歧与请求头清单见 [传输与鉴权](references/http-and-auth.md)。

## 响应、错误与凭据

先核 HTTP，再核正文 `{code,msg,data}` 的 `code == 0`；HTTP 200 不证明业务成功。`data` 可能是对象、列表、布尔或标量。错误文案由客户端生成，不把可能回显凭据的 `msg` 原样记录或展示。令牌只走 `Authorization`；图片进程内下载，播放器头走现有安全传递路径；重定向核来源。访问码 Cookie 与 token 分开，`/c/{code}` 在设备根路径，不在 `/v/` 下。

`-16` 文件/操作权限码不等于凭据被拒；`-2`、`-15` 与 HTTP 401 保留身份失败语义。明确权限码 `-5`/`-16` 即使带瞬时/503 标记也不能降级为可选读。匿名读/错误边界见 [错误分类测试](../../../tests/Momoka.Tests/README.FnNasErrorClassification.md)；它不跑认证链。

## 媒体库与条目

`mediadb/list.category` 分类的是库本身，不是库内容。2026-11-01 实测：名为「混合影片」的库 `category=Movie`，实际 12 剧 + 1 电影 + 1 文件夹（14 项）；「电视节目」`category=TV`，却有 2 部电影和 7 个文件夹（54 项）。库根始终按 All 请求 `tags.type=[Movie,TV,Directory,Video]`；按分类收窄只看到 1/14。飞牛库在 Shell 里不是 Emby section library（没有标签条）。`others` 只发 `[Directory,Video]`。

文件夹下钻用 `poster_list`（BT 有四个子海报），没有单一 `poster`；官方卡片按 1–4 张拼封面墙，Momoka 映射到 `EmbyItem.PosterPaths` 并画 1/2/3/4 布局。库列表 `mediadb/list` 另带 `poster_type`（0=Multiple，1=Single）和 `posters` 数组；Multiple 取前三张去重海报，Single 才用上传的 `poster`，映射为最多 3 个 `PosterPaths` 并画三列墙（2026-11-02 只读核对与网页一致）。

文件夹下钻发 `parent_guid` + 空 `tags`，**必须省略 `exclude_grouped_video`**：同服务器带 `exclude_grouped_video=1` 返回 `total=0`，省略才返回 BT 的 47 个视频。库根保留 `exclude_grouped_video=1`，让集/季保持分组。`HomeLatest.LibraryTypes` 对飞牛货架沿用同一 All 集合。

`genres` 是飞牛自己的数字题材 id，不是名字；名字在 `GET tag/genres?lan=zh-CN` 的 `[{id,value}]`。适配层把 id 映射成 `EmbyItem.Genres` 显示，同时把原始 id 留在 `EmbyItem.NativeGenres`，因为「更多类似」把首个 id 当 `tags.genres` 发送；该表每个适配器只读一次并缓存，读取失败保留原始 id，不臆造或清空。也正因这层翻译，`DonghuaRule` 与动画着色档才能在这个后端看到「动画」。

`subtitle_streams`/`audio_streams` 只有机器读数（`language=chi`、`codec_name=subrip`、muxer 给的英文 title）；轨道标签在 Core 里构造：语言码→中文名，codec→播放器短名，能区分的 variant 词→中文名（`Traditional 1`→繁体 1，数字保留），只重复语言的 title 丢掉；未识别片段整段保留，不逐词翻译。只影响显示，`MediaStream.Title` 不改，供标题关键词与语言匹配读取原文。详情 `item/{guid}` 另只在该响应出现的 `logos`（标题上方名牌，映射 `ImageTags["Logo"]`）与 `content_ratings`（家长分级，映射 `OfficialRating`）；编辑表单写单数 `content_rating`，两处都读、详情优先。实测 0.9.8/0.8.43 详情键集没有公司/工作室也没有 banner：`production_countries` 是出品国家，页底 banner 保持空，因为 `ItemArtwork.Footer` 只接受真实 `Banner`；`vote_average=0` 表示服务器没有评分，评分行隐藏而不是编一个。

**没有片头片尾数据。** `item/{guid}`、`play/info`、`stream/list` 都没有章节或 marker 字段；跳过的服务端一半在飞牛上永远为空，只用播放器按文件章节识别。完整字段清单、`item/list` 的 `tags` 形状与筛选行集合见 [接口清单](references/endpoints.md)。

## 播放、时长与大小

手动选择码率先按媒体文件查询 `play/quality`，再用视频和音轨 GUID 请求 `play/play`。仅转码会话的记录附 `play_link`，退出时调用 `media.quit`。见[播放与进度](references/endpoints.md#播放与进度)。网盘和 GPU 管理仍排除。

时长按版本。2026-10-26 的 0.9.8/0.8.43 实测 `item.duration=0` 且 `play/info` 省略 `duration`，但匹配的 `video_streams[].duration` 为正。`Sources` 先用文件自身的有限正时长，再用同一 `media_guid` 的 video stream；只有服务器条目/播放信息的正时长能补未知来源，之后默认来源可补条目显示时长；这条显示回退不能填别的来源或飞牛播放请求。计划器取所选来源时长，未知按 0；其他后端保留条目回退。保存的位置不变。播放上报仍把两个时间字段向下取整到秒。

文件大小也按版本。官方 0.9.8 详情包用 `R.stream.list`，在 `gD` 里 `files.find(file.guid === currentVideoStream.mediaGuid)`，在 `wle` 渲染 `currentFile.size`；`Sources` 直接读该文件的正整数字节数，不做二次换算或额外请求。未知、非正、小数与溢出保持未知。证据、字段与离线边界见 [接口清单](references/endpoints.md)。

## 入库更新与任务轮询

2026-11-10 核对官方网页 0.9.8 / 媒体服务 0.8.45 的全部 65 个 JS，未发现影视入库 WebSocket/SSE；该结论只覆盖这版网页，不证明其他客户端或未公开服务端接口不存在。不要把 fnOS 系统 WebSocket、flv 媒体流 WebSocket 或页面内 `EventEmitter` 当成影视入库推送。

| 帐号 | 官方网页 | Momoka |
| --- | --- | --- |
| 普通/非管理员 | 不查 `task/running`，无影片列表周期刷新；页面挂载、可见、查询变化按需读取 | 进入/返回首页和手动刷新读取；停留原页不会自动发现入库 |
| 管理员 | 适用页面首次 GET `task/running`；每次请求完成后等 3 秒再读，不重叠 | 只对首页当前在线管理员启用；离页取消，权限变化重新核对 |

首页检测的是**任务快照中某库的扫描任务消失**：旧、新列表各筛精确 `type == "TaskItemScrap"`，取去重 `ancestor`，比较旧集合减新集合。不按 `status` 过滤；任务新增、Running→Success 但仍在列表、同库还有另一个扫描任务都不触发。不能简化成“任务列表真假”，也不能声称已收到新媒体事件。触发后只重读 `mediadb/list`、`mediadb/sum`；已有非空货架不重拉 `item/list`；计数变零隐藏，新库或空库变非空才首次读对应货架。管理员任务轮询不是每 3 秒刷新全部影片。`media:library:refreshed` 是手动 `mdb.refresh` 成功后的页面本地事件，轮询不发；`staleTime=5000` 只标记缓存过期，首页返回时的 30 秒常量只节流继续观看的 `play/list`。保留上次成功快照，读取失败不当空任务；使用当前 `IsAdministrator`/`PermissionRevision` 与身份寿命，拒绝旧身份或旧权限响应。官方 TaskStore 跨多个路由存活，Momoka 有意收窄到首页，不称全局一致。`task/running` 返回任务对象数组；官方免 authx，仍需身份。实服任务读取、目录与计数成功不证明真实入库通知送达；普通账号请求任务接口会被服务端怎样拒绝未实测。回归入口 `FnNasTaskWatchTests`、`HomeFnNasTaskTests`；继续修改前读 [媒体库实时更新](../../../docs/媒体库实时更新.md)。

## 可选读、预算与用户状态

普通 API 请求 30 秒总截止；字节下载与 multipart 上传另用 5 分钟总截止，调用方取消、响应大小上限与同源重定向仍生效。登录后配置、详情流/进度、题材/国家翻译是补充读：只有具名传输失败、服务器失败、资源缺失或不支持操作可跳过；认证、权限、签名、调用方取消、畸形响应与未知错误必须传播。令牌恢复仍要匿名服务器探测；可选配置不可用时保留检测到的服务器 ID，拒绝返回的不同 ID。管理员判定与身份映射共用 `FnNasMediaAdapter.Flag`。轮播图补充走同一 `CanSkipOptionalRead`：过期身份（-2 或 401）进真实会话重登，瞬时 500 保留列表不造图。

原生已看/收藏端点用 `code == 0` 确认写入但不返回完整用户状态；`SetWatchedAsync`/`SetFavoriteAsync` 因此写后返回 `null`，不把 `GET item/{guid}` 并进同一个可重试操作。独立回读走 `GetFnNasUserDataAsync`；读失败不能重放或抹掉已确认的写入，认证、权限、签名、畸形响应与取消保留各自边界。卡片命令先落已确认字段和回调，再独立补读用户状态；`ItemUserStateOrder.RefreshConfirmed` 只补仍当前的确认字段组，保留目标位与重叠编辑。瞬时读错误显示“已保存但刷新失败”，硬读错误仍是错误；详情收藏只改确认位，详情已看先保留目标再刷新服务器派生的计数/集数，未知派生字段不猜。离线夹具只用内存身份与假 HTTP。

## 原生设置

飞牛独占时，设置左栏按官方 0.9.8 抽屉分两组：**帐号**（修改密码、播放偏好、外观；所有已登录账号可见）与**影视服务器**（媒体库、用户、设置、任务计划；只对 `is_admin == 1` 显示，四页是 WinUI 原生页，不是网页内嵌）。多服务器在线时，每台飞牛一个可折叠组，默认收起，展开见「帐号」三项，管理员另见「影视服务器」四项；入口绑定对应服务器的会话与权限。

协议要点：修改密码 `POST /api/v2/user/passwd`，正文 `{password: sha256(明文)}`，`data` 是新令牌；成功必须同时替换 `EmbySession` 里该来源的令牌与保存密码（`ApplyPasswordChange`），否则下次自动重登会拿旧密码。播放偏好读 `GET /api/v1/user/info` 的 `lan`/`audio_lan` 与 `GET /api/v1/sys/config` 的 `supported_languages`，保存 `POST /api/v1/user/info` 只发 `{lan, audio_lan}`，空串表示任意语言；外观落到 Momoka 自己的「界面」卡，不新增网页外观页。

管理员判定读作用域当前 `IsAdministrator`，不读捕获的播放/令牌连接；同身份确认推进 `PermissionRevision`，旧能力读与管理操作不能跨代生效，四页跟随降权/恢复通知且不丢偏好。媒体库、用户、设置与任务计划的路由、字段和保留未知字段的规则见 [接口清单](references/endpoints.md#原生管理接口)。**不要**恢复网盘直链开关、GPU 转码或流解析。飞牛独占时 `--show-settings` 可指定当前账号有权访问的页名；左栏选择、身份刷新与页面缓存见 [momoka-winui-shell](../momoka-winui-shell/SKILL.md)；浏览与播放验证按 [momoka-verification](../momoka-verification/SKILL.md)。

## 证据边界

2026-10-26 的同一实测版本通过内置 libmpv 独立管线的保存令牌恢复、媒体库读取、原片播放与续播持久化；这不验证管理写入、全部媒体文件或其他版本。日期化边界见 [飞牛影视](../../../docs/飞牛影视.md)。协议变化记录版本与一手来源；维护本技能按 [项目技能维护](../../../docs/开发与验证.md#项目技能维护) 做结构/事实检查。不得把本机地址、账号、Cookie 或 token 写进仓库。
