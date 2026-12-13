---
name: "momoka-moviepilot"
description: "Develop, review and verify Momoka's MoviePilot integration: availability, media-source identity, searches, torrent results and download confirmation, subscriptions, library playback and reorganization. Use for MoviePilot C# or WinUI changes, MP subscription-library refresh and notifications, upstream source comparisons, dependent-entry visibility and safe live troubleshooting. Check the applicable official source when the task compares or relies on upstream behavior. The playback pipeline itself belongs to the playback skill."
---

# Momoka — MoviePilot integration

本技能保存 MoviePilot 接入中容易误判的协议、身份与安全边界。授权、凭据、协作、构建与交付要求以 [CLAUDE.md](../../../CLAUDE.md) 为准；产品行为与接口表见 [MoviePilot订阅](../../../docs/MoviePilot订阅.md)，作品识别见 [打格子](../../../docs/打格子.md)。

## 按问题选择资料

- 搜片、来源选择、跨库编号、同名结果、精确资源与订阅身份：[来源与搜索](references/search-identity.md)。
- 订阅列表与管理、文件统计（已入库／待入库／缺集）、已入库内容的播放入口：[订阅与入库](references/subscriptions.md)。
- 原记录、路径、预览、重新整理、部分成功：[整理与副作用](references/reorganization.md)。
- 下载确认、上游源码路径及本地对应实现：[上游源码和下载确认](references/upstream-download.md)。

## 版本与上游证据

- 判断特定 MoviePilot 版本的协议或界面时，先用本轮已有证据确认适用版本。仅在本轮允许读取目标服务器时，用 `dashboard/system` 的 `version` 补证据；`openapi.json` 未必可用，按对应 tag 核对官方源码。版本缺失时标出受影响的结论。
- 上游对比、复现或依赖上游行为的改动，从 [源码地图与比对流程](references/upstream-download.md) 开始，按适用 tag 或提交读官方前端／后端及测试，记录修订、路径、相关符号与观察到的差异；取不到源码的对比标为未验证。只为 Momoka 缺陷追本地调用者时，按 [参考与复刻先读源码](../../../docs/rules/架构与代码规范.md#参考与复刻先读源码)。
- 不整份输出 OpenAPI、设置或资源回话。按当前接口投影字段；`torrent_info` 可能带站点 Cookie、下载凭据和私有 URL。业务测试只用匿名夹具与 `StubTransport`；本机 `work/` 的上游快照不能成为干净检出的前提。

## 三种身份

1. Emby 条目 ID 是库内导航身份，不是 MoviePilot 媒体 ID。`subscribe/files` 里的 `itemid` 属于 MoviePilot 配置的那台媒体服务器，跨服务器播放必须先在当前账号下按主身份或文件路径重新定位。
2. MoviePilot 媒体以 `media_source`、`media_id` 和必要的媒体类型联合定位；相同数字在不同来源、甚至 TMDB 的电影与电视剧中可能表示完全不同作品。
3. `torrent_info` 是可下载资源；站点名称不是媒体数据源，种子 `page_url` 不是媒体详情页，`enclosure` 不是可安全交给系统的网页地址。

主身份和 IMDb 等交叉编号必须分开显示、解析和回传。不能只在画面上贴“豆瓣”标签却仍发 TMDB 的编号。缺少可信身份时隐藏相应操作入口，业务层仍拒绝执行，不按同名作品猜测。打格子的识别、来源核对与 `media/mapping` 归属见 [打格子](../../../docs/打格子.md)；匹配未建立站点身份时记录站点、作品、季集、媒体库编号和原因。

## 可用性与入口显隐

- 入口显隐遵循 [显隐规则](../../../docs/rules/架构与代码规范.md#功能可用性与显隐)，实现与验证联读 [Shell 技能](../momoka-winui-shell/SKILL.md#capability-dependent-visibility)和[验证技能](../momoka-verification/SKILL.md#capability-dependent-visibility)。
- 可用性只认本进程本轮成功连接；开关已开、历史连接时间或缓存令牌都不能单独作为可用证据，配置变化要撤销旧状态。
- 隐藏入口不删除连接配置，也不解除下载、订阅和整理的防重状态；执行入口仍核对当前连接与结果身份，迟到响应不得重新显示旧面板。
- AniBT 开关只收起从属入口；改变它保留 MoviePilot 连接和整理台账。搜索页来源栏按根规则的指定例外保留标签与选择、显示恢复说明并拒绝查询，不改选到媒体库。
- 菜单打开时锁存来源所有权；A→B→A 不能让旧菜单复活旧的点击或读取续体。缺集元数据读取保留原连接戳，不得因连接现在可用就改认新连接。

## 安全与副作用边界

- 登录拒绝所有 300–399 响应：在响应头处拒绝，缓冲或解析正文之前处理；同源、相对／绝对、缺 `Location` 与 HTTPS→HTTP 都算。不转换方法、不重放正文、不信任目的地、不跟随链（上限为零）。保留原状态码与“不自动跳转／最终 API 源”指引，但不附带跳转正文、不回显 `Location`。初始请求可能已到达服务器，拒绝不代表从未提交。
- API 写入与图片请求共用这条传输拒绝；被拒绝或结果不明的副作用不得为方便而重试。用户必须配置最终 API 的 scheme／host／port，不依赖重定向的反代路径改写。
- 资源 Cookie 属于捕获的配置代次，不是共享连接池。原生 handler `UseCookies=false`；独立连接客户端只为精确 scheme／host／port 供给并接收自己的 cookie 头。逐个 `Set-Cookie` 处理，不能按逗号拆；诊断不得输出无效 cookie 值。配置变化立即退休身份，迟到响应只写旧 jar；未知 Bearer 不能借最新 jar。
- 图片绑定捕获时的身份，在读取前后核对；A→B→A 也要挡住。卡片与行保留该委托和原有取消／集合守卫；稳定操作戳不变，图片隔离不能解锁结果不明的写入。
- 订阅、下载和整理的所有写操作按有副作用处理，与 HTTP 方法无关：只提交实际改动的字段，提交中锁住再次提交；结果不明时按条目保留状态，要求用户先在 MoviePilot 核对再显式解除，不自动重发。回执只代表已提交，不代表已找到资源或已入库。
- “种子页面”只接受合法 http(s) 网页地址；不执行本地文件、自定义协议，不把 Cookie 或下载凭据拼进启动参数。外部浏览器登录状态不等于 MoviePilot 的服务会话。
- 真实整理只在明确授权的条目范围执行；`accepted` 不等于 `completed`，Emby 收录不等于已播放。UI 的更多来源按钮采用平台悬停／按下状态，不在模板内用局部 `StaticResource` 前景别名覆盖状态画笔。
- 子代理遇到暂时性限流且允许重试时，保留任务身份和已完成工作，适当退避再续跑；权限拒绝、用户取消、确定性错误或有副作用请求结果不明，都不能盲目自动重放。

## 不可编码的判断

- AniBT 抓取是两段式：先准备实际封存的预览／最终目标并在同一对话框展示，再要求单独确认才能写入。取消或改选不保留旧确认令牌；未知或已尝试的写入不能靠重新准备解锁。来源、目标、方式与旧目标清理影响必须列明。
- AniBT 候选复用库内剧集的 TMDB 身份只限电视剧计划；必须同时核验 Bangumi 候选与 TMDB 作品的来源、编号、类型，再让库内标题与候选标题／别名分别对上该剧。仅同名或单次标题搜索编号不足以授权；证据不足回退 Bangumi，明确身份／类型冲突停止准备。批次内缓存这些事实，文件匹配最多四个并发并保持行序。
- 搜索页的 AI 推荐以原始结果索引提交；启动前用 `check_only=true` 读取全局状态，发现 `running` 不启动。推荐候选来自服务端最近搜索缓存，没有搜索上下文 ID，其他客户端并发搜索可能使索引错配；该限制必须持续显示。预检查与启动也非原子。
- 已入库内容的播放入口必须在当前账号重新定位：按主身份查，电视剧另核季号与集号；文件统计里的 `itemid` 只在服务器类型与文件路径同时对上时才接受。找不到、无权读取、待入库与缺集都隐藏播放入口并拒绝起播；页面只读取，点播放才起播。
- 核对只读验证的白名单：某些 POST（如 `storage/list`、`preview:true`）在对应版本中是只读，必须按请求体核对；不能因为都是 POST 就混入提交，也不能因为都是 GET 就放行 `transfer/now` 等有副作用入口。

## 验证与交付

按 [验证与交付](../../../docs/rules/验证与交付.md#四道闸门与日常交付) 选择本轮要求；命令见 [开发与验证](../../../docs/开发与验证.md)，回归入口与覆盖说明见 [MoviePilot订阅的验证节](../../../docs/MoviePilot订阅.md#验证)。

- 登录跳转、回环所有权与图片隔离的真实回环夹具见 [README.MoviePilotLoginRedirect](../../../tests/Momoka.Tests/README.MoviePilotLoginRedirect.md)；AniBT 确认与入口见 [AniBtConfirmationTests](../../../tests/Momoka.AniBtConfirmationTests/README.md) 和 [AniBtEntryTests](../../../tests/Momoka.AniBtEntryTests/README.md)。
- 报告实测、未覆盖与失败项；不把历史失败当通过，不用改基线消除未解决的红项。项目规则和入口从源码获取，不在技能里固化版本号、测试数、真实账号或媒体路径。
