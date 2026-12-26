# 来源与搜索（TMDB／豆瓣／IMDb）

保留早期 v3.0.1 源码与 v3.0.8 OpenAPI 的审查背景；2026-10-01 又定点核对了官方后端 v3.0.10-1（`0aa857173f77de31c7c8d9d2e12052d99f37bcc1`）与前端 v3.1.0（`42063d1b27d49ff23397fe4df22198db95233eb0`）的相关契约。这不是用户服务器已升级或实机验证通过的证明。协议随版本变化，动手前按 SKILL.md 区分当前服务版本、稳定源码与历史证据。

## media/search 的来源选择

- `GET /api/v1/media/search?title=<词>&type=media&page=1&count=N`。`media_source` 是**数组参数**：官方后端（`app/api/endpoints/media.py` 的 `search`）用 `MediaSourceQuery` 接收重复的 `media_source=<值>` 查询参数；**逗号分隔串只是旧客户端兼容**。客户端应发重复参数，不要自己拼逗号串。
- 不传 `media_source` 就是全部来源，由服务器按它自己的来源顺序设置排序后分页（同一 endpoint 内先排序后切页）。
- 「MoviePilot 订阅」页的最近一次已完成查询保留在本次运行的连接服务中。新面板遇到空框或相同关键词时可恢复作品结果，订阅状态独立补读；手动提交重新发请求。缓存不写入本地文件，退出或切换连接后失效。详情返回仍用自己的导航快照保留滚动位置。
- 合法值是开放集合：内置 `themoviedb`、`douban`、`bangumi`、`anilist`、`imdb`、`tvdb`、`musicbrainz`、`theaudiodb`、`doubanmusic`，加上插件注册的动态标识（格式 `^[a-z][a-z0-9._-]{0,63}$`，见 MediaSource schema）。**不要写死白名单**；显示名来自 `GET /api/v1/media/source` 的 `name`。
- `media/source` 每条带 `name`、`media_source`、`media_types`。影视能力按电影/电视剧/movie/tv 判断；前端 v3.1.0 的 `utils/mediaId.ts` 不再把显式空列表视为可用。后端插件 schema 在省略字段时会补默认类型，不能把省略默认与显式 `[]` 混为一谈。来源下拉以实际目录为准，仅请求失败时才退到内置清单，成功返回空目录不伪造 TMDB。

## 资源搜索的站点范围

- 按官方后端 `v3.1.2-1` 的 `app/api/endpoints/search.py` 核对：`search/title` 与 `search/media/{id}` 的 `sites` 是单个字符串参数，`_parse_site_list` 按逗号拆分站点整数编号。发 `sites=1,2`，不发重复参数或 JSON 数组。
- 省略或空 `sites` 会回退服务器的 `IndexerSites`；该设置也为空时才进一步回退可用索引器。因此界面应称“MoviePilot 默认站点”，不能一概标成“全部站点”。明确全选须传实际编号；明确清空须拦截查询，不能省略参数后扩大范围。
- 关键词搜索目录用 `GET site/`，只投影 `is_active=true` 的 `id`（数字或数字字符串）和 `name`。精确搜索用 `GET site/media/movie` 或 `site/media/tv`，沿用服务端的媒体能力判断。目录可能带 Cookie 等敏感字段，不打印原始响应，也不把完整站点对象放进显示模型。
- 站点编号属于获取目录时的连接与账号，选定编号的请求带同一连接戳；连接改变后拒绝旧编号，重新读取目录。站点选择用于发起搜索，结果列表中的站点筛选用于已取回结果，两者应分开标识。
- 普通关键词窗口与订阅搜索结果中的原精确资源面板，选择按媒体类型（`null`／电影／电视剧）分开存；某一类没有存过时退到 `null` 那一份，所以设置页的“默认搜索站点”对关键词与按类型的精确搜索都生效，某一类单独改过则以那一类为准。存下来的选择经 `MoviePilotService.SearchSitesChanged` 通知还在台上的选择器重读；`Attach` 报的是“接上来的头一次”，不算一次更改，别拿它触发起搜或提示。

## 详情搜索与选站

本节依据 MoviePilot v3.2.9，前端 `dbad4059d158eca46b667db359951ce049563fb8` 的 `MediaDetailView.vue`、`resource.vue`、`SearchSiteDialog.vue`、`useSearchPagination.ts`，后端 `b186df432f2f1657f2e2e70e1fdedf78b4f3bde8` 的 `search.py`、`chain/search/facade.py` 与 `manual.py`。本节描述协议与本地实现，2026-11-23 用户取消了本轮在线结果对比，离线回归不构成实服结果一致性证据。

- 详情按标题和 IMDb 均通过 `search/media/{id}` 保留媒体来源、原生编号、类型、标题、年份与已有季号，分别传 `area=title/imdbid`。IMDb 缺失的标题回退交给后端。资源接口不传 episode，初始列表保留完整最终快照；普通集版本关键词窗口继续沿用原有自动选集行为。
- 首轮事件流带 `manual_paging=true&page=0`，完整 replace、最后 replace_batch 或 done 上的 sources 决定可继续的来源与页号，完整结果确认后才发布摘要。续页按 source 追加，保留筛选与排序；失败保留该页号，其余来源继续。改站点取消旧请求并撤销旧续页，已经显示的结果保留。
- 字幕走 `search/subtitle/media/{id}/stream`，携带已有季号及集号。详情资源与字幕的首轮流连接、解析失败可回退普通 GET；明确的 HTTP 403 和显式 error 事件不换接口重放，会话过期交给既有重连机制。续页失败保留待重试状态。
- 详情标题、IMDb 与字幕先在详情页打开选站，和搜索页的资源、字幕共享本机不限类型偏好。弹窗每次打开读取目录，失败可关闭后重开。确认保存本机选择，再跳转开搜；默认模式省略 `sites`，自选零站点阻止搜索。
- 跨页详情搜索是一次性指令，面板实际消费后清掉导航请求字段，返回时恢复资源缓存，避免再次覆盖续页或用户的新查询。

## 三种身份各自是什么

1. **主身份**：`media_source` + `media_id` 成对。同一个数字在不同来源下是不同作品；TMDB 内部电影和电视剧还共享同一编号空间，所以除来源外还要媒体类型（`电影`/`电视剧`）。
2. **辅助编号**：`MediaInfo` 上的 `tmdb_id`、`imdb_id`、`tvdb_id`、`douban_id`、`bangumi_id`、`anilist_id`、`anidb_id` 只是元数据（`app/schemas/context.py`），**不能当主身份回传**——除非它就是当前主来源自己的编号（例如 `media_source=imdb` 时的 `imdb_id`）。
3. **资源**：`torrent_info` 是种子，站点名（`site_name`）不是媒体来源；`page_url` 是种子站详情页，不是媒体详情页。`MoviePilotResource.DetailsUri` 只接受不含用户名/密码部分的绝对 HTTP(S) 站点详情地址；`enclosure` 是下载链接，不能作为网页入口，也不能把 Cookie 交给系统打开。该属性不检查任意查询参数是否含密钥，不能据此宣称所有带凭据的 URL 都已被过滤。

## IMDb 的特别之处

- `imdb` 是**独立的 MediaSource**（`app/schemas/types.py` 的 `MediaSource.IMDb`），由 `app/modules/imdb` 模块提供，走 IMDb 自己的 suggestion/GraphQL 接口，不经过 TMDB。
- IMDb 的编号是 **`tt` 开头加数字**（模块内 `_IMDB_ID_PATTERN` 校验；前端同一规则 `^tt\d+$`）。所以「IMDb 的编号」永远带 tt 前缀；把纯数字当 IMDb 编号发过去会被拒。
- 按显式编号识别时（`_recognition_plan`）：**给了 `media_id` 就要求 `media_source=imdb` 且编号合法**，否则该模块直接不响应。跨编号自动换算（例如 IMDb→TMDB）不是它的职责。
- 官方前端对来源编号有格式校验（`isValidMediaSourceId`）：imdb 要求 tt 格式，musicbrainz 要求 UUID，doubanmusic 要求 `数字:数字`；其余来源只要求非空且非 "0"。客户端校验与它保持一致。

## 搜索回话与订阅

- `media/search` 回的是裸数组（被信封或 `list`/`items`/`data` 包一层也要认）。每条是 `MediaInfo.to_dict()`：标题、年份（字符串或数字）、`type`（`电影`/`电视剧`）、简介、海报、主身份对和辅助编号。**没有标题的条目按噪声跳过**，别让一条脏数据把整页清空。
- 结果卡片必须显示来源：同一部片在 TMDB 和豆瓣下会各出一条，来源是区分它们的第一线索；来源名用 `media/source` 的 `name`，标识认识的说人话、不认识的原样。
- 订阅正文带 `name`、`type`、`media_source`、`media_id`，电视剧明确指定季时另带 `season`。**故意不发 year**：订阅 schema 的 year 是字符串，发数字会被拒绝。主身份与类型唯一定位作品，服务器自己取元数据。
- 保留用户选中的来源及媒体编号。业务拒绝或 HTTP 失败时，显示客户端生成的提示。按凭据规则处理服务端响应正文。[凭据规则](../../../../docs/rules/安全与凭据.md#凭据)

## 精确资源与下载

- `search/media/{id}` 是已选媒体的精确搜索，带 `media_source`、类型 `mtype` 和已指定的 `season`（0 是特别篇，缺失不猜 1）；`search/title` 是关键词搜索，不能借用前一次选择的媒体身份。
- 精确搜索只保留与所选来源、编号和类型一致的完整 `media_info`。即使身份一致，回话显式返回 `media_info_is_target=false`，或解析得到的非空 `match_status` 不是 `exact`，仍须拒绝下载并隐藏下载入口，保留不匹配的状态说明。缺少这两个标志或 `match_status` 为空字符串本身不构成否决，仍须核对身份、类型和媒体快照。
- 带可信媒体信息的下载走 `download/` 的 `media_in`，不能退回 `download/add` 再按种子标题猜片；后者没有影视 `mtype` 参数。
