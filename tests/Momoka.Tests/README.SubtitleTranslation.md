# 实时字幕翻译 Core 离线用例

用例在 `SubtitleTranslationTests.cs` 及同名前缀的 `.Configuration`、`.Requests`、`.Safety`、`.Cues`、`.Fixture` 文件里，放在子命名空间 `Momoka.Tests.SubtitleTranslation`，随主测试运行，名以「字幕翻译/」开头。所有请求均由 FakeHandler 接管，不加载用户设置、不读真实密钥、不请求翻译服务、不启动 UI 或 mpv。

## 运行

```powershell
& "$HOME/.dotnet/dotnet.exe" build ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-restore
& "$HOME/.dotnet/dotnet.exe" run --project ./tests/Momoka.Tests/Momoka.Tests.csproj -c Release --no-build
```

先成功构建当前源码，再运行 --no-build。失败输出仅给用例名和异常类型，永不打印请求、响应或密钥：`Test.Case`／`Test.Async` 把本组用例里的任何异常换成只含类型名的断言失败，主运行器因此不会打印异常正文；`字幕翻译/harness/failure-reports-only-exception-type` 守住这一点。

## 父任务公开契约

- Momoka.Configuration：SubtitleTranslationProvider { Google, Microsoft, OpenAi }；SubtitleTranslationSettings 保持全部约定默认值，额外 FontSize=32（20–64）、Position=80（10–90），Normalize() 钳制字号/位置、补空值、保留非空 endpoint/model/密文；HasGoogleApiKey / HasMicrosoftApiKey / HasAiApiKey 均 JsonIgnore。
- SubtitleTranslationCredentials(ISecretProtector)：SetGoogleApiKey/GetGoogleApiKey、SetMicrosoftApiKey/GetMicrosoftApiKey、SetAiApiKey/GetAiApiKey；通用 SetApiKey(settings, provider, apiKey)/GetApiKey(settings, provider)。Set 方法的 key 传空表示清除。加密失败只抛固定中文错误并保留旧密文，解密失败返回空并保留密文。父注入 DPAPI；测试 AES-GCM 替身不证明真实 DPAPI。
- Momoka.Translation：SubtitleTranslationClient 默认构造（持有安全 HttpClient）、注入 HttpClient 构造（不接管其 Dispose），TranslateAsync(settings, text, apiKey, cancellationToken) 返回 Task<string>。默认 ctor 或 CreateHttpClient() 禁重定向/禁 cookie；注入 HttpClient 必须同样禁重定向、不得带默认认证或记录敏感头。HttpClient 公共 API 无法在构造后读取或修改内部 handler 的 AllowAutoRedirect；该边界不是一次 3xx 单测可证明的。
- 测试超时重载 SubtitleTranslationClient(HttpClient, TimeSpan)：大于零且不超过 30 秒。默认总预算 15 秒，覆盖请求和响应读取；调用方取消返回带原 token 的 OperationCanceledException。真实 handler 应遵守取消 token。
- SubtitleTranslationException.Error 是固定 SubtitleTranslationError 分类，不携带 inner/body/header/key/URL。关闭或空白句直接返回空；超长句、语言/地址/密钥非法在外发前拒绝。无重试，401/403/429/3xx 均固定错误，错误响应不读 body。
- 输入最多 4000 UTF-16 字符，响应最多 128 KiB，译文最多 16000 UTF-16 字符。Google v2 使用 q 数组、可选 source、target、format=text 和 X-Goog-Api-Key 头；Microsoft v3 使用 /translate、api-version=3.0、from/to 及订阅/区域头。AI 使用 Chat Completions，字幕只在 user JSON 的 subtitle 字段，system 独立可信提示，未启用工具，stream/store=false、输出最多 2048 tokens。此结构不保证模型永远不会受提示注入影响，也不保证第三方兼容实现的数据留存策略。
- TranslationCue(FileGeneration, Revision, Text)、LatestCue.Reset/Update/IsCurrent 是纯规则；文件代次递增，空句/换片/Reset/A→B→A 使旧结果失效。SubtitleTranslationCache(capacity=128) 最大容量 512，Reset() 返回新 scope；TryGet(scope,text,out translated)/Store(scope,text,translated) 只接受当前 scope。父须在换片、换凭据、provider/语言/endpoint/model 后 Reset，缓存不持有密钥、不写磁盘。没有后台循环，未写父的 SubtitleTranslationRuntime.cs。

## 使用代价与未覆盖

- 选择启用才外发字幕原文。Google Cloud Translation / Microsoft Azure Translator 需要用户开通对应官方 API 与密钥，不使用免费网页私有接口；额度和费用由服务账户决定。
- 自定义 AI 仅 HTTPS 或 IP/localhost loopback HTTP，拒绝 URL userinfo（包括空 userinfo）、query、fragment；凭据和字幕会交给用户选中的服务。Google/Microsoft 则限定官方域（含 Microsoft 单标签 Azure 资源域），不向任意自定义站点发它们的密钥。
- 初始适配约定为 gpt-4.1-mini；主窗口在 2026-10-25 核对官方弃用状态后改用 gpt-6-luna 并以 reasoning_effort=none 降低逐句延迟。模型仍可填，第三方服务不会收到该特定模型选项。价格与可用性由实际服务决定，不承诺免费。
- 未验证真实服务账号、Google/Azure 启用/地域/额度、真实 DPAPI、第三方模型、翻译质量、在线延迟与限流恢复。AI 注入测试只证明请求角色与 JSON 数据边界，不能证明模型输出可靠。
- 父负责 AppSettings 根字段、Normalize 接入、备份/重置、Settings 卡片、DI、文件生命周期、mpv/Lua 独立译文 OSD 与迟到响应判定。始终独立译文+原文双语，不写 display mode，不占主/次 sid；本 worker 没有运行覆盖此链路。

## 官方正文证据

读取日期：2026-10-25（本机 Asia/Shanghai）。仅调用 Invoke-WebRequest 获取公开 primary docs，未调用任何翻译 endpoint、未送凭据。web.run 直开官方页面未返回正文，未重复失败搜索；以下是实际读取正文的证据，非搜索摘要。

原始完整页面当时保存在原独立测试目录 ignored 的 work/official-docs（不在仓库里），只提交此短摘要与正文文件 SHA-256，不提交远程页面副本。

| 本地证据名 | 官方 URL | SHA-256 | 亲自核对的正文内容 |
|---|---|---|---|
| google-v2.html | https://cloud.google.com/translate/docs/reference/rest/v2/translate | F2D3B4543FDC5B85ED187EDA4A3650E986DA23319C6528F85D8C19D060215402 | 官方 POST v2 路径，q/source/target/format 与 translatedText。 |
| google-rest-json.txt | https://cloud.google.com/translate/docs/basic/translating-text | EA18019A66E4BD8BF7FFEC07D0755EC2701ACE6ECAC45813DE4F464714A7057B | 正文示例展示 q JSON 数组/字符串和请求 JSON body。 |
| google-header-best-practice.txt | https://cloud.google.com/docs/authentication/api-keys-best-practices | 6A9B2344345EC61DA764525228403ACCEB971EE8D8D3DE150E6858162139BD50 | API key 不放 query，改用 x-goog-api-key header。 |
| microsoft-v3.html | https://learn.microsoft.com/en-us/azure/ai-services/translator/text-translation/reference/v3/translate | 28676BBCB7C1B36E93C99A1F1C90CF757B7B05ECC597AF6822ADB67F13A7E6E9 | POST /translate?api-version=3.0，from/to，数组 Text 与 translations。 |
| microsoft-auth.html | https://learn.microsoft.com/en-us/azure/ai-services/translator/text-translation/reference/authentication | 0817E359EBA2C6CA8CF955245627735B77B27C6A5C9CCB224275248C8B93A1B3 | 订阅密钥头，global 可无 region，regional/multi-service 使用区域头。 |
| microsoft-endpoints.html | https://learn.microsoft.com/en-us/azure/ai-services/translator/text-translation/reference/v3/reference | A2BD60E0B2CE3909019A733521E743AEDA2F58ED6CE86FA873D1E0999EAE5176 | 全局 URL 和单标签 Azure 自定义资源 /translator/text/v3.0/translate。 |
| microsoft-region-support.html | https://learn.microsoft.com/en-us/azure/ai-services/translator/region-support | 03E76DBE8DCF7B9962756527637DA93718390DA971897A5BAA289050633F5345 | 亲自核对 api-nam/api-apc/api-eur 三个 Geography 官方域。 |
| openai-chat.html | https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create | 6EB79CDAE4A3A5458203638E1767FDD6918B1474FC6813D2893876ABD144ADB8 | POST /chat/completions；model/messages/system/user、Bearer、store、max_completion_tokens。 |
| openai-model-markdown.txt | https://developers.openai.com/api/docs/models/gpt-4.1-mini.md | AC583E48898086366C346ECC76A2F46C489F7144EA4F2482688209238EB0BA3D | gpt-4.1-mini 支持 Chat Completions，标 Deprecated；当次 token 价格。 |
| openai-deprecations.txt | https://developers.openai.com/api/docs/deprecations.md | B5D1CAFEFC8A491F2C095D77359A6CA185498BAA5F65A66BAC1CB722E188855F | 2026-10-14 公告：GPT-4.1 mini 基础快照的停用日期 2027-01-14。 |

核对范围：只建立协议形状与文档事实，不代表账号授权、API 启用、Google header 实际线上成功、Microsoft 区域配置、模型调用、付费额度或翻译质量已验证。部分官方 URL 返回 404（Google 旧 using-api-keys、Microsoft 旧 regions、OpenAI Chat markdown），改读不同的现行官方正文，没有循环重试同一失败 URL。

主窗口最终默认模型核对：2026-10-25 官方 `https://developers.openai.com/api/docs/models/gpt-6-luna.md`，支持 Chat Completions 与 reasoning_effort=none（文档 SHA256 9e5a91be5e5a7f91d1a700907367ea7d261b57ce5b369aa8e3602b9b99239081）。不以历史 gpt-4.1-mini 价格或弃用计划作为当前默认服务可用性的证据。

## 并入主测试（2026-12-01）

原独立工程 `tests/Momoka.SubtitleTranslationTests` 已退役，用例原样移入主测试，119 项断言不变，用例名统一加「字幕翻译/」前缀；原 `OfficialDocs.md` 并入上一节。原工程靠自写运行器只打印异常类型，主运行器会打印非断言异常的全文，所以并入时加了上述包装和守护用例（去掉包装时该用例失败，主运行器随即打印出占位密钥与响应标记）。
