# Momoka 隐私政策

最后更新：2026-12-05

## 一句话

Momoka 是一个本地播放客户端。**开发者不收集遥测、使用统计或账号数据**。本机设置与凭据保存在你的电脑上。应用会向配置的媒体服务和下文列出的第三方服务发送完成相应功能所需的信息，包括打开符合条件的媒体详情时自动查询 Bangumi 评分。

## 1. 适用范围

本政策适用于 Windows 桌面应用 Momoka（Microsoft Store 上架）。应用运行在你自己的设备上，配合你自己搭建或你已获授权使用的 Emby、Jellyfin、飞牛影视或 Plex 媒体服务器工作。

## 2. 开发者收集的数据

**没有。**

应用不包含遥测、使用统计、广告、崩溃上报或账号回传代码。除第 4 节第 7 项的内置弹幕凭据端点外，应用不访问开发者运营的服务；该端点只返回应用凭据，不接收作品名称、集数、播放记录、媒体服务器地址或弹幕内容。

## 3. 应用在你设备上保存的数据

全部保存在本机，默认位置是 `%LOCALAPPDATA%\Momoka`：

| 内容 | 位置 | 说明 |
| --- | --- | --- |
| 服务器地址、账号名、界面与播放设置 | `settings.json` | 明文保存地址、账号名和各项设置 |
| 密码、访问令牌 | `settings.json` | **用 Windows 数据保护接口（DPAPI）加密**，只有本机当前 Windows 账户能解密；不保存明文 |
| 字幕翻译 API 密钥 | `settings.json` | Windows DPAPI 加密，只在本机当前用户下解密；不回填、不写日志或偏好备份 |
| 旧版本机整理数据 | `local-library.json`、`metadata\` 或原来选择的目录 | 主树不再读写索引或生成元数据；保留原有文件，不自动删除 |
| 内置弹弹play 凭据 | `cache\danmaku\builtin-credential.bin` | 从 Momoka 凭据端点取回后用 DPAPI 加密，到期前自动换新；不是你的账号凭据 |
| 本机设置恢复副本 | `settings.backup.json` | 可恢复原账号，内含的密码和令牌沿用 Windows DPAPI 保护 |
| 手动导出的偏好备份 | 用户选择的位置 | 只含偏好，不含服务器、账号和凭据 |

支持明文访问令牌的旧版设置在首次保存时会转换为受 Windows DPAPI 保护的格式。若主文件和恢复备份都含需保留的设置，应用还会用 `settings.legacy-recovery.json` 留存额外的一份加密副本。加密失败时保留原件，应用提示本次暂停保存，以便检查当前 Windows 用户环境后重启恢复。
| 日志 | `logs\` | 请求地址只记到「协议 + 主机 + 路径」，查询参数被去掉；密码与令牌不写日志 |
| 海报与背景图缓存 | `cache\images\` | 从你自己的服务器下载的图片 |
| 着色器编译缓存 | `cache\shaders\` | 本机生成 |
| 弹幕与搜索结果缓存 | `cache\danmaku\` | 从弹弹play 或 danmu_api 取得的结果，有效期两小时，最多保留 16 份；`manual-matches.json` 保存手动选过的弹幕库编号、来源身份与作品/集标题，供下次播放同一媒体复用，直到被新的手动选择覆盖、库失效或用户删除 |
| 截图 | `screenshots\`（可在设置里改到别处） | 你在播放时主动截的图 |
| 下载的媒体文件 | 系统「视频」文件夹中的 Momoka 子目录 | 你主动发起的下载；目前没有自选下载目录入口 |
| 网页控制台页与 YouTube 登录的浏览数据 | `webview2\`（含 `webview2\youtube\`） | 内嵌 WebView2 打开你服务器自己的网页控制台，或你在预告失败提示里主动登录 YouTube 时产生 |

应用还会读取本机已安装字体列表（用于字幕字体选择），仅在本机显示，不外传。

每次打格子会在本机保存时间、站点、作品和同步结果。Bangumi 的本机记录会保存已知集号。豆瓣的「已跳过」或「失败」记录在集号已知时保存集号，季号也已知时一并保存季号。每站保留最近 100 条，重启后可继续查看。记录及其恢复副本位于 Momoka 数据目录的 `scrobbling-records.json` 和 `scrobbling-records.backup.json`，仅供本机显示。退出应用后可删除这两个文件清除本机记录。启用任一站点后，可在「设置 → MoviePilot」打开「打格子失败或跳过时发送系统通知」。此开关默认关闭，保存在本机设置中，可随无凭据的偏好备份导出和恢复。同步失败或跳过时，应用只把站点和固定原因交给 Windows 通知。可在设置中关闭后续通知，并在 Windows 通知中心清除已显示的通知。

## 4. 网络连接

应用只与以下地址通信：

1. **你自己的 Emby / Jellyfin / 飞牛影视 / Plex 服务器** —— 你在应用里填的地址。用于登录、读取媒体库、上报播放进度、同步续播位置与「看过」标记。
2. **Plex 的账号服务 `plex.tv`**（只有你用 Plex 账号登录时才会连） —— Plex 服务器本身不校验账号密码，账号由 Plex 的账号服务认证，所以填了 Plex 服务器并按下登录时，应用会向 `https://plex.tv/api/v2/users/signin` 发一次请求，正文里是你的 Plex 账号与密码，请求头里是客户端名、应用版本号和本机的设备 ID。这是**由 Plex 运营的第三方服务**，不是开发者运营的，也不是你填的那个地址；不登录 Plex 就不会有任何请求发到那里。
3. **你自己配置的第三方片库管理服务**（可选功能） —— 你在应用里填的地址。用于搜索、订阅与整理。
4. **你的服务器在元数据里给出的图片地址** —— 海报与背景图可能由你的服务器指向第三方图片服务（例如 `image.tmdb.org`）。应用只是按服务器给出的地址取图，不自行决定去哪个第三方。
5. **本项目的发布页**（可关闭，默认开启） —— 应用在每次启动时会向本项目的发布页源（`github.com/cudamin/Momoka/releases.atom`）查询有没有比当前这一版新的版本，并向同一仓库的 `github.com/cudamin/Momoka/releases/latest` 确认哪一版是正式版（这一跳只读它重定向到的版本页地址，不读页面正文）；「设置 → 关于」里的「检查新版本」按钮也会在你按下的那一刻发一次同样的请求。这个请求**不携带任何身份信息**：请求头里只有客户端名与应用版本号，不含账号、令牌、设备 ID、计算机名或你的服务器地址。不想要这个检查，把「设置 → 关于」里的「启动时自动检查新版本」关掉即可 —— 关掉之后，应用不会再向该地址发出任何请求（那一格旁边的手动按钮仍会按你的意思发一次）。

6. **弹弹play 官方开放弹幕网络**（默认关闭；应用凭据由 Momoka 统一提供，你不需要填写任何 AppId 或 AppSecret）—— 开启后的自动匹配与手动搜索会向 `api.dandanplay.net` 发送用于查找作品的信息。条目带 TMDB 编号时优先发送该编号（电影取条目自身，单集取所属剧）与集数。自动匹配没有编号，或编号通道无结果、不唯一、季号不符及出现可回退的其它错误时，会发送作品名称与集数；限流、鉴权、超时和网络失败不触发标题回退。手动搜索可在“片名匹配”和“TMDB ID 匹配”二选一：片名匹配仅发送输入标题与集数，手动改写片名时仍只发送输入标题；TMDB ID 匹配可手动填写或修改 TMDB ID，发送该编号、当前条目的作品类型与集数。作品类型跟随正在播放的条目（电影或剧集），不能另外选择；播放电影时界面不显示集数，也不发送集数。TMDB 模式中的空或无效编号不会发请求，也不会自动改为标题搜索。读取弹幕发送弹幕库 ID 和关联弹幕选项。请求头是应用 ID、时间戳与签名，不直接传明文 AppSecret。官方弹幕接口可能跳转到 `dandanplay.net` 的 HTTPS 加速子域，跨来源不传鉴权头。不上传视频、媒体服务器地址、账号或访问令牌；没有启用时不访问该服务。用户点击发送或在输入栏按回车时，会额外发送弹幕文字、该弹幕库中的时间、固定的白色滚动模式和应用昵称 Momoka，写入本应用的私有弹幕库；不自动重发。登录与播放历史接口没有接入。

7. **Momoka 内置弹幕凭据端点**（只在启用弹弹play时连接）—— 应用先向 Momoka 官网部署的端点 `https://yuanshenqidon.dpdns.org/api/danmaku/credential` 发一次 GET，应用只主动加上 `Momoka/版本` 的 User-Agent，HTTP 栈可能附带标准的 Accept／编码头；端点返回 AES-GCM 加密的弹弹play 应用凭据，客户端解密后在本机缓存。该端点不接收作品名称、集数、媒体服务器地址、账号、访问令牌或弹幕内容。Cloudflare 作为托管方可能按其政策记录网络层信息（IP、时间）。

8. **你自己部署的 danmu_api**（可选，弹幕默认关闭）。选择该来源或合并来源并配置地址后，自动匹配向你填写的服务地址发送 `fileName`，内容是作品名称、可用年份及单集的季集号（例如 `作品 (2024) S02E06`），不含本机媒体路径。自动匹配结果为零条弹幕时，还会按作品名和集数搜索其它同作品候选。手动搜索发送输入作品名称、集数与填写的季；合并模式下弹弹play 与本来源分成两栏，各有自己的搜索按钮，各自查询、各自列出候选；首播日期从当前电影或所属剧自动填入，也可修改或清空，仅在本机按返回的首播日期过滤，不作为搜索字段发送。手动加载成功后会保存所选弹幕库编号、来源身份与作品/集标题到本机 `cache\danmaku\manual-matches.json`，下次播放同一电影或同一集时优先复用，不再自动匹配或搜索；换服务地址、来源模式不包含该来源或弹幕库失效时不会复用，失效记录会清除。读取弹幕发送所选弹幕库编号；不发送 TMDB 编号。关闭「启用弹幕」或从来源中移除 danmu_api 可停止后续请求。仅支持本身允许无令牌访问的部署。如果保存有旧令牌，应用保留本机的 DPAPI 密文并停止向该来源发请求。你可以在弹幕设置中清除旧令牌。Momoka 不提供公共 danmu_api 服务。合并模式会查询可用的来源。发送弹幕仅走弹弹play。

9. **YouTube（只有你播放 YouTube 预告时）** —— 详情页右上角的预告预览与「播放」窗会加载 `www.youtube.com` 的公开页面。默认匿名加载；如果 YouTube 要求登录才能播放，详情页的提示条会给你一个「登录 YouTube」按钮，登录在应用内的 WebView2 页面里完成，账号 Cookie 保存在 `webview2\youtube\`，只供这支预告配置使用；不读取、不记录 Cookie 值。登录不是必须的，你也可以不登录而把视频交给系统浏览器打开，那时由浏览器自己的登录态与隐私设置决定。

10. **AniBT 番剧日历**。查看日历中的 AniBT 来源时，应用向 `anibt.net` 匿名查询所需年份和季度，并从 `r2.anibt.net` 读取公开封面。关闭「AniBT 功能」会停止该日历来源的查询。
11. **Bangumi 官方评分**。打开符合条件的影视媒体库详情时，应用自动向 `api.bgm.tv` 发送公开 Bangumi 条目编号查询评分。部分缺少编号的电影和剧集会发送作品原名或显示标题及首播年份范围用于匹配。请求带有应用名和版本，不发送媒体服务器地址、整库清单、账号、访问令牌或播放记录。评分不写入磁盘。离开详情页会取消尚在处理的查询，已经发送的内容无法撤回。此功能没有独立开关，且不受 MoviePilot 和 AniBT 开关控制。
12. **Bangumi 与豆瓣打格子（分别开启，默认关闭）**。播放符合条件的剧集时，应用通过你配置的 MoviePilot 服务只读查询作品。识别请求按需使用媒体库的作品名、原名、来源编号和季集坐标，年份用于核对候选。缺少逐集映射且需要寻找 Bangumi 作品时，应用会把已核实的作品标题或专用季名发给 `api.bgm.tv`，单集标题与播出日期在本机比对。如果只有一个常规季、且 MoviePilot 查不到豆瓣候选，应用会通过豆瓣专用 WebView 将已核实的剧名发给 `search.douban.com`，再从 `movie.douban.com` 读取候选详情核对片名和年份。识别后，Bangumi 接收作品或单集编号及目标状态，豆瓣接收作品的「在看」或「看过」状态。Bangumi Access Token 用 DPAPI 加密保存在本机，认证时只发给 `api.bgm.tv`。豆瓣登录在内嵌浏览器中完成，会话由 `webview2\douban\` 下的独立 WebView2 配置管理。豆瓣更新会向本站提交它预填的收藏表单，以保留已有评分、短评、标签及隐私设置。在「设置 → MoviePilot」关闭对应站点可停用同步，也可清除已保存的 Bangumi 令牌或退出豆瓣。已写入的收藏和观看状态由对应站点保留，可在站点内管理。[打格子功能说明](docs/打格子.md)


2026-12-05 起主树移除本机整理与本地媒体库，不再扫描目录、识别文件、写入本地索引或生成 NFO／图片。旧版留下的 local-library.json、元数据和源视频不会自动删除。旧设置中的本机整理段仅作为不启用的兼容存档原样保存，包含原有加密令牌，不解密且不进入偏好备份；专用常驻开发树可继续读取原配置。

**MoviePilot 站点图标**：显示资源卡片或打开“其他来源”时，Momoka 向已配置的 MoviePilot 发送站点编号读取图标。远程图标地址仅交给该 MoviePilot 的图片代理，Momoka 不直接联系站点，也不向图片地址发送 MoviePilot 登录令牌。图标及本批筛选条件只保存在进程内存，离页取消在飞读取，退出应用清除；在设置中关闭 MoviePilot 可停止后续读取。

**MoviePilot 订阅历史、执行日志和 AI 推荐**：打开这些入口时，Momoka 向你配置的 MoviePilot 发送订阅编号、媒体类型、分页或活动日期等必要参数。历史和日志仅在内存中显示；下载 ZIP 日志时才将 MoviePilot 提供的原始压缩包写入你选择的位置，可自行删除该文件。原始日志可能包含服务器路径或服务端记录的敏感信息，分享前需自行检查。关闭日志弹窗会停止本机实时读取。点击「AI 推荐」时，Momoka 只向 MoviePilot 提交当前筛选资源的原始索引及任务控制参数；MoviePilot 按其配置处理最近搜索缓存，并可能调用其配置的 AI 服务、产生相应费用。Momoka 不直接联系该 AI 服务，不另行保存推荐结果；关闭资源面板会停止轮询，但不能撤回 MoviePilot 已启动的任务或已发送的数据。在设置中关闭 MoviePilot 可停用这些入口。

**MoviePilot 登录与浏览。** 测试连接遇到二步验证时，验证码只作为登录表单字段发给你配置的 MoviePilot。验证码只在内存中用于当次登录，提交结束后清空，设置、备份和日志均不保存。更改连接配置或离开设置会取消尚在处理的测试并清空输入框。验证后的会话留在当前进程中，已发送的请求无法撤回。

资源搜索诊断只使用本次搜索的回包，在内存中保留可显示的站点及规则组标签、计数和原因分类。界面不展示原始规则、请求地址、下载链接或服务端错误原文。按天浏览活动时，应用只向你配置的 MoviePilot 发送所选订阅编号及活动筛选、日期窗口和分页所需参数。关闭弹窗会停止刷新。从影视更多菜单启动字幕搜索时，应用先向此媒体所属服务器读取资料，再按需向 MoviePilot 查询作品名、来源编号、媒体类型或季集。下载字幕须另行确认。

手动整理匹配目标、预览或提交时，应用将所选存储实例的编号（旧服务使用存储类型）和整理所需参数发给你配置的 MoviePilot。存储选项只留在本次整理表单中。取消可阻止尚未提交的整理，已发送的请求无法撤回。

发往媒体服务器的请求带有这些标识：客户端名 `Momoka`、**本机计算机名**、随机生成并保存在本机的设备 ID、应用版本号，以及你的访问令牌。这些只发给**你自己的服务器**，用途是让服务器认出「这是哪台设备」。

**开发者不会接收上述媒体服务凭据与使用数据。** Plex 登录、弹幕、番剧日历、评分和打格子请求由对应服务处理。第 7 项是开发者运营的凭据端点，只用于下发应用凭据，不承载你的作品查询或播放数据。关于页的 GitHub 点星、问题反馈与弹弹play 网站按钮仅在点击后交给默认浏览器打开。

**实时字幕翻译（可选、默认关闭）**：你开启并配置 API 密钥后，当前显示的主文字字幕会逐句发给 Google Cloud Translation、Microsoft Translator，或你配置的兼容 OpenAI AI 服务。请求包含字幕原文、源/目标语言与服务所需配置；密钥只在请求头，不进入 URL、日志或子进程参数。谷歌/微软只允许官方端点，AI 自定义端点只允许 HTTPS 或本机 HTTP 回环地址。第三方可能按量收费并按其隐私政策处理原文。应用仅缓存每片最多 256 句译文于内存，切片清除，不保存字幕原文/译文文件；关闭、注销与切片撤销旧请求。没有文字字幕、PGS/VOBSUB 图形字幕不作 OCR 或语音识别。网络取消不能撤回第三方已经收到的文本。

## 5. 我们不做什么

- 不收集个人信息、使用统计或诊断数据
- 不含广告、内购或用户追踪
- 不向开发者回传播放、账号或媒体数据；唯一请求是第 4 节第 7 项的凭据端点，只带客户端版本与网络层信息
- 不读取与功能无关的文件

## 6. 儿童

应用不面向儿童，也不收集任何年龄相关信息。

## 7. 数据删除

- 卸载应用**不会**删除第 3 节列出的数据。
- 要清除本应用专属数据：退出应用后删除 `%LOCALAPPDATA%\Momoka` 整个目录。
- 自选截图目录可能是共享目录，只删除你确认由 Momoka 生成的截图文件；不要删除整个共享目录。下载文件在系统「视频」下的 Momoka 子目录，也只删除你确认不再需要的文件。
- 要撤销服务器上的登录：在你的媒体服务器上删除对应的设备或访问令牌；用 Plex 账号登录的，还要在 Plex 账号里撤销该设备的授权。

## 8. 第三方组件

应用内包含以下第三方组件，各自遵循其许可，随包附带许可与归属文本（`shaders\`、`mpv-ui\` 目录与 exe 根目录下，清单见 `THIRD-PARTY-NOTICES.md`）：mpv / libmpv（LGPL-2.1-or-later，静态链 LGPL-3.0 的 FFmpeg）、uosc（LGPL-2.1）、Material Icons Round 字体（Apache-2.0）、ArtCNN / CfL（MIT）、ravu 与 igv SSim 系列（LGPL-3.0-or-later）、an3223（LGPL-2.1-or-later）、igv adaptive-sharpen（BSD-2-Clause）、vulkan-1.dll（Apache-2.0），以及 Microsoft Windows App SDK 与 WebView2 Runtime。应用自身按 GPL-3.0-or-later 授权，并附 Windows App SDK / WebView2 的有限链接、组合分发附加许可（见 README 的许可证一节及 THIRD-PARTY-NOTICES.md）。

这些组件同样不收集数据，不改变本政策。

## 9. 政策变更

本政策如有修改，会更新本文件顶部的日期，并在项目仓库中留下记录。

## 10. 联系方式

问题或请求请通过项目仓库的议题页提出：<https://github.com/cudamin/Momoka/issues>

---

# Momoka Privacy Policy

Last updated: 2026-12-05

Momoka is a Windows desktop client for an Emby, Jellyfin, 飞牛影视 or Plex media server that you own or are authorized to use.

**The developer collects no telemetry, analytics, or account data.** The app sends the information required for each feature to the destinations listed below, including automatic Bangumi ratings lookups for eligible library titles. The app contains no telemetry, analytics, advertising, or crash reporting. Apart from the built-in DandanPlay credential endpoint described below — which only returns an application credential — it does not contact any service operated by the developer.

Local application data defaults to `%LOCALAPPDATA%\Momoka`: your server address, account name and preferences (`settings.json`); passwords, access tokens, Translation API keys and any legacy danmu_api token encrypted with Windows DPAPI; logs without credentials; poster/backdrop and shader caches; screenshots; and WebView2 browsing data. Screenshots may use a directory you select; downloaded media goes to the Momoka subdirectory of the system Videos folder. DandanPlay uses only Momoka's built-in application credential, cached under `cache/danmaku/builtin-credential.bin`, encrypted with Windows DPAPI and refreshed before it expires. User-provided DandanPlay AppId/AppSecret settings are retired. Its search/comment cache lives in `cache/danmaku`, expires after two hours, and keeps at most 16 files. The local font list is only displayed locally.

The local recovery copy (`settings.backup.json`) can restore accounts and retains Windows DPAPI protection for passwords and tokens. Manually exported preference backups go to a location you choose and exclude servers, accounts, and credentials. Momoka converts old settings containing plain-text access tokens to the Windows DPAPI format on the first save. If both the main file and recovery backup contain settings that need to be kept, Momoka saves a separate encrypted copy as `settings.legacy-recovery.json`. If encryption fails, Momoka keeps the original file and tells you that saving is paused for the session. Check your Windows user environment and restart the app to recover.

Each scrobble saves the time, site, show title and sync result on your device. Bangumi records include the episode number when known. For skipped or failed Douban syncs, Momoka saves the episode number when available and includes the season number if both are known. Momoka keeps the latest 100 records per site across restarts. Records and their recovery copy are stored in `scrobbling-records.json` and `scrobbling-records.backup.json` in the app data folder for local display. To clear these records, close Momoka and delete both files. Once you enable either scrobbling site, you can turn on Windows notifications for failed or skipped syncs in Settings → MoviePilot. The switch is off by default, is saved locally, and can be exported and restored in a credential-free preference backup. Momoka passes only the site and a standard reason to Windows. You can disable future notifications in Momoka settings and clear existing ones in Windows Notification Center.

Displaying resource cards or opening other sources sends only the site ID to your configured MoviePilot server to read its icon. Remote icons use that server's image proxy; Momoka does not contact the site directly or send the MoviePilot login token to the image URL. Icons and result filters are held only in process memory. Leaving the page cancels pending reads, exiting clears the memory, and disabling MoviePilot stops future reads.

Opening MoviePilot subscription history, activity or execution logs sends the required subscription ID, media type, paging or date parameters to your configured MoviePilot server. History and logs are displayed in memory. Downloading ZIP logs saves the original server archive only to the location you choose; you can delete that file yourself. Raw logs may contain server paths or sensitive information recorded by the server, so review them before sharing. Closing the log dialog stops local live reads. Clicking AI recommendations sends only the original indexes of the filtered resources and task-control parameters to MoviePilot. MoviePilot uses its recent search cache and may call its configured AI provider, with any associated charges. Momoka does not contact that provider directly or separately persist recommendations. Closing the resource panel stops polling but cannot retract a task or data already sent by MoviePilot. Disabling MoviePilot in settings disables these entries.

**MoviePilot sign-in and browsing.** If a connection test prompts for two-factor authentication, Momoka sends the one-time code as a sign-in form field to your configured MoviePilot server. The code is held in memory for that sign-in and is cleared from the input when the test ends. Settings, backups, and logs never store it. Changing the connection settings or leaving Settings cancels the pending test and clears the input. The verified session stays in the current process. Requests already sent cannot be recalled.

Resource search diagnostics use the current search response. They hold displayable site and rule group labels, counts, and reason categories in memory. The interface omits raw rules, request addresses, download links, and original server errors. Browsing activity by day sends the subscription ID and the required filters, date bounds, and pagination parameters to your configured MoviePilot server. Closing the dialog stops refreshes. Starting a subtitle search from a media menu first reads details from that item's media server, then queries MoviePilot with the title, provider ID, media type, or season and episode as needed. Downloading a subtitle requires separate confirmation.

Matching a destination, previewing, or submitting manual organization sends your configured MoviePilot server the selected storage instance ID (the storage type on older servers) and the necessary organization parameters. Storage options stay in the current form. Canceling prevents an unsubmitted operation. Requests already sent cannot be recalled.

From December 5, 2026, the main branch no longer provides local media organization or local libraries. It does not scan folders, recognize files, write the local index, or generate NFO files or artwork. Existing local-library.json files, metadata and source videos are left on disk. Legacy local-media settings, including existing encrypted tokens, are kept as an inactive compatibility archive without decryption and are excluded from preference backups. The dedicated development branch can continue using this configuration.



The app connects to these services, and the optional DandanPlay service described below: (1) your own Emby, Jellyfin, 飞牛影视 or Plex server, at the address you enter, to sign in, browse your library, report playback progress, and sync resume positions; (2) Plex's account service `plex.tv` — only when you sign in with a Plex account: a Plex server does not verify account credentials itself, the account is authenticated by Plex's account service, so when you enter a Plex server and press 登录 the app sends one request to `https://plex.tv/api/v2/users/signin` with your Plex account and password in the body and the client name, app version and this machine's device ID in its headers; that is a third-party service operated by Plex, not by the developer and not the address you entered, and no request goes there unless you choose to sign in with a Plex account; (3) a third-party library-management service that you configure yourself, if you enable that feature, at the address you enter; (4) image URLs that your own server supplies in its metadata (for example `image.tmdb.org`); and (5) the project's own releases page (on by default, can be turned off) — on each launch the app asks the project's releases feed (`github.com/cudamin/Momoka/releases.atom`) whether a newer version exists, and the 「检查新版本」 button in Settings → About sends the same request when you press it. That request carries **no identifying information**: its headers hold only the client name and the app version — no account, no token, no device ID, no machine name, no server address. To stop it, turn off 「启动时自动检查新版本」 in Settings → About; with that switch off the app sends nothing to that address (the manual button next to it still sends one request when you press it).

Requests to your media server carry the client name `Momoka`, this computer's machine name, a randomly generated device ID stored locally, the app version, and your access token — sent only to your own server, so it can identify this device. The update feed in item (5) carries none of those identifiers; item (2) is also not an address you entered, but it is only reached when you choose to sign in with a Plex account, and it carries the Plex credentials you type.

When the optional DandanPlay source is enabled, the app also contacts Momoka's credential endpoint at `https://yuanshenqidon.dpdns.org/api/danmaku/credential`. The app adds only the `Momoka/<version>` User-Agent; the HTTP stack may add standard Accept and encoding headers. The endpoint returns an AES-GCM-encrypted application credential and receives no work title, episode number, media-server address, account, token, or comment text. Cloudflare, as the host, may log network-layer information under its own policy.

Uninstalling the app does not delete the data listed above. After exiting the app, you may delete its dedicated `%LOCALAPPDATA%\Momoka` folder. A screenshot location can be a shared folder: remove only files you confirm were generated by Momoka, never the entire shared folder. In the Momoka subdirectory of the system Videos folder, remove only downloaded files you no longer need. To revoke access, remove the corresponding device or token on your media server; for a Plex account, also revoke that device's access in your Plex account.

An additional optional destination is the official DandanPlay open comment network. It is off by default and uses only Momoka's built-in application credential. Once enabled, automatic matching and manual searches prefer the TMDB ID (the movie ID or the parent series ID for an episode) and episode number when available, sent to `api.dandanplay.net`. Automatic matching can fall back to the work title and episode number when the ID is missing, results are empty or not unique, a season mismatch prevents confirmation, or another recoverable error occurs. Rate limits, authentication failures, timeouts and network failures do not trigger title fallback. For manual search, the user chooses either title matching or TMDB ID matching. Title matching sends only the entered title and episode number, including when the user edits the title. In TMDB ID matching, the user can manually enter or change the TMDB ID; the app sends that ID, the media type of the item being played and the episode number. The media type follows the playing item (movie or episode) and cannot be chosen separately; a movie has no episode number, so the episode field is neither shown nor sent. An empty or invalid ID in TMDB mode sends no request and does not silently switch to title search. Disable danmaku or remove DandanPlay from the selected sources to stop subsequent requests. Fetching comments sends the comment-library ID and related-comment preference. Requests carry the application ID, timestamp and signature, not a plaintext AppSecret. Official HTTPS CDN redirects are allowed only within `dandanplay.net`; cross-origin requests carry no authentication headers. No video content, media-server address, media account or access token is sent. The comment network itself is a third-party service; the credential endpoint described above is operated by the developer. Posting is performed only when the user clicks Send or presses Enter in the comment input. It sends the text, comment-library time, fixed white scrolling mode and the application nickname Momoka to the application's private comment library, without automatic retries. DandanPlay login and playback-history APIs are not used. The built-in credential is shared across Momoka users and is not a confidentiality mechanism: it is distributed with the client and can be extracted, but it is kept out of the public source and can be rotated server-side. About-page buttons — Star on GitHub, Feedback, and the DandanPlay website — open the default browser only when clicked; the app itself sends nothing there.

Optional self-hosted danmu_api receives automatic matching requests containing only `fileName`: the work title, available year and season/episode coordinates for an episode (for example, `Title (2024) S02E06`), without the local media path. If automatic matching loads zero comments, the app also searches for alternative candidates by title and episode number. Manual search sends the entered title, episode number and optional season to the configured service; in combined mode DandanPlay and this source are separate sections with their own search button, so each is queried and listed separately. The premiere-date field is prefilled from the playing movie or parent series and can be edited or cleared; the filter is applied locally using the returned premiere date, without sending that date as a search field. A successful manual load stores the selected comment-library ID, source identity, work/episode titles and premiere date in `cache\danmaku\manual-matches.json` so the same movie or episode reuses it on the next playback; it is replaced by a later manual selection, removed when the library is no longer usable, or can be deleted by the user. Reading comments sends the selected comment-library ID. No TMDB ID is sent to danmu_api. Disable danmaku or remove danmu_api from the selected sources to stop subsequent requests. It supports deployments that already allow tokenless access. If a legacy token is saved, the app keeps the DPAPI-encrypted value on the device and stops sending requests to that source. You can select **Clear previous token** in the danmaku settings to remove it. Momoka provides no public danmu_api service. Combined mode queries available sources. Comment posting uses only DandanPlay.

The AniBT calendar source sends the requested years and quarters to `anibt.net` and fetches public covers from `r2.anibt.net`. Turning off AniBT stops these calendar requests.

Opening an eligible library detail page automatically queries official ratings from `api.bgm.tv` using a public Bangumi subject ID. For some movies or series without an ID, the app sends the original or displayed title and the premiere-year range to match the work. Requests include the app name and version. They omit the media server address, library inventory, account, access token and playback history. Ratings are held in memory. Leaving the detail page cancels an in-progress lookup. Information already sent cannot be recalled. The lookup has no separate switch and runs independently of MoviePilot and AniBT settings.

Bangumi and Douban scrobbling are separate options and both are off by default. During eligible episode playback, Momoka uses read-only lookups on your configured MoviePilot service to identify the show. The requests can use show titles, original titles, provider identifiers and season or episode numbers from your media library. The release year is used to verify candidates. When an episode mapping is unavailable and a Bangumi subject search is needed, the app sends the verified show or season title to `api.bgm.tv`. It compares episode titles and air dates locally. If a show has one regular season and MoviePilot returns an empty Douban search result, the dedicated Douban WebView sends the verified title to `search.douban.com` and reads the candidate page on `movie.douban.com` to check its title and year. Bangumi updates include a show or episode identifier and watch status. Douban updates set the show's status to watching or watched. A Bangumi access token is encrypted locally with Windows DPAPI and sent only to `api.bgm.tv` for authentication. Douban sign-in runs in the embedded browser, and WebView2 manages its session in a separate profile under `webview2\douban\`. Douban updates submit the site's prefilled collection form back to Douban to preserve the existing rating, review, tags and privacy settings. In Settings → MoviePilot, you can turn off a site to stop syncing, clear the saved Bangumi token or sign out of Douban. Existing collection and watch updates remain on their respective sites, where you can manage them. [Scrobbling feature details](docs/打格子.md)

Optional real-time Subtitle Translation is off by default. When enabled with an API key, the currently displayed primary text subtitle is sent to Google Cloud Translation, Microsoft Translator, or your configured OpenAI-compatible AI service. Requests contain the subtitle text, source/target language and required service configuration. Keys go in request headers, never URLs, logs or process arguments. Google/Microsoft use official endpoints; AI endpoints allow HTTPS or local HTTP loopback. Services may impose usage charges and process the text under their privacy policies. Up to 256 translated lines per file are held in memory and cleared on file changes; no original/translated subtitle file is saved. Disabling the feature, signing out or switching files cancels old requests, but cancellation cannot retract text already received by the provider. Image subtitles are not transcribed or processed with OCR.

Bundled third-party components — mpv / libmpv (LGPL-2.1-or-later, statically linked against an LGPL-3.0 FFmpeg), uosc (LGPL-2.1), the Material Icons Round font (Apache-2.0), the ArtCNN and CfL shaders (MIT), the ravu and igv SSim shaders (LGPL-3.0-or-later), the an3223 shaders (LGPL-2.1-or-later), igv's adaptive-sharpen (BSD-2-Clause), vulkan-1.dll (Apache-2.0), and the Microsoft Windows App SDK and WebView2 Runtime — follow their own licenses, with license and attribution texts shipped alongside the app (see `THIRD-PARTY-NOTICES.md`). mpv / libmpv remains an LGPL build; Momoka's own code is licensed under GPL-3.0-or-later with the limited additional permission for Microsoft Windows App SDK / WebView2 components in THIRD-PARTY-NOTICES.md (see the license section of the README). They do not collect data.

Questions: <https://github.com/cudamin/Momoka/issues>
