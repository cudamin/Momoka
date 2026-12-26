# 专项测试统一入口

截图工具的路径回归使用 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/test-shot-path.ps1`，只原样抽取并执行生产路径选择函数，不启动、附着或拍摄窗口；默认程序来自当前树发布目录，显式路径与 Attach 分别覆盖。

2026-11-10：Windows PowerShell 5.1下原生stderr只记日志，恢复错误偏好后按真实退出码判定；调用前清空退出码，未取得退出码也失败。runner回归使用真实.cmd/PowerShell子进程覆盖stderr成功、退出17及未取得退出码，仍保留编译失败、skip、外部 deferred/-IncludeExternal 实跑和清单完整性检查。


单选架构专项也会编译当前 Shell/Core。回归入口与 `quality.ps1` 均传入清单中的 Shell DLL，专项从该目录读取 Core。`quality.ps1` 在全方案构建失败或出现告警后将架构检查记为未执行。`-SkipBuild` 跳过全方案构建，架构部分仍通过专项入口重新编译当前产品和测试。`test-quality-dependencies.ps1` 覆盖构建失败、告警、成功、架构检查失败、跳过全方案和文档命令语法失败。文档命令使用真实 `check-doc-commands.ps1` 解析，编译端点使用隔离夹具。runner 自测也检查真实仓库的清单完整性。

`regression-suites.json` 显式登记当前全部顶层测试项目，`run-regressions.ps1` 检查清单与实际项目一致。新增或退役项目必须复核并更新清单，不自动猜测参数。既有测试、包装脚本、源码 pins 和断言不迁移；`build.cmd` 行为不变。

`Momoka.MoviePilotSubscriptionHistoryTests` 是 `Momoka.Tests` 中既有历史页夹具的独立 runner 入口：清单显式传入当前 Shell DLL 与工作树根，runner 先构建 x64 Release Shell。该夹具不加入主测试默认入口，避免主 Core 套件隐式依赖 WinUI Shell。

```powershell
# 默认和 -List 都只检查并列出清单，不还原、不构建、不运行。
& ./tools/run-regressions.ps1 -List

# 精确项目名；一次多选时串行执行。
& ./tools/run-regressions.ps1 -Suite @('Momoka.SettingsSearchNavigationTests', 'Momoka.SettingsPersistenceTests')

# 显式选择全部已登记的入口。
& ./tools/run-regressions.ps1 -All

# 同一构建已单独跑过主测试时，从全量回归里排除重复套件。
& ./tools/run-regressions.ps1 -All -ExcludeSuite Momoka.Tests
```

所有选择在任何构建前完成校验，未知项目不会导致前面的有效项目先执行。`-ExcludeSuite` 只接受已登记项目，`summary.json` 的 `selected` 不含被排除项、`excluded` 原样记录；排除后为空直接拒绝。排除只用于已单独执行且同一构建的套件（例如主测试），不能把没跑过的专项写成排除。默认用用户目录下 `.dotnet/dotnet.exe` 和 `.nuget/packages`；可用 `-Dotnet`、`-Packages` 指定现有本机路径，不下载工具或替代包。SDK 按 `global.json` 的 `rollForward` 策略校验：同主版本且不低于固定版本即可。普通项目逐一执行本机缓存 restore、当前 Release 并行 build（与 `quality.ps1` 相同；`build.cmd` 的串行参数是兼容例外），成功后才 `--no-build --no-restore` 运行；还原或编译失败不会运行旧产物。一个专项失败后继续记录其余选择，最后总体退出非零。

需要 Shell 的托管夹具先构建本树标准 Release Shell，当前一次成功构建可供后续同批夹具使用，程序本身不启动。`DetailDeleteCommandTests` 保留原 wrapper 的源码和 DLL 构建证明，其证据允许位于本树 artifacts 下，因此沿用统一报告内的子目录。`NaturalContinuationCallerTests` 保留原 wrapper 的固定缓存和构建要求，并使用其默认 `artifacts/r046-caller/verify-*` 新目录，不传统一输出目录越过原约束；完整证据路径保留在统一 `run.log`。用户指定 SDK/缓存不会覆盖后者内部已有固定约束。原 wrapper 失败不会退回裸运行。

`ServerSettingsTabs.Tests` 的完整 DOM 测试需显式 Node、Playwright 和浏览器参数，本入口登记为外部前置项。`-All` 默认把它记为 `deferred` 并以 0 退出，这只是离线全绿；要得到含外部专项的全绿，加 `-IncludeExternal -ExternalNode "C:\nodejs\node.exe" -ExternalNodeModules "C:\playwright\node_modules" -ExternalBrowser "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"`，结果进入同一份 `summary.json`。显式 `-Suite Momoka.ServerSettingsTabs.Tests` 而未提供前置时返回非零。不会将 `contracts` 子集冒充整套通过。`FrameInterpolationTests` 登记的是无参规则入口，原生无媒体探针另按 README 执行；各项目额外的提取器失败场景、真实 UI 或播放探针也不由本脚本冒称覆盖。

每次生成本树 `artifacts/regressions/` 下新目录，可用 `-OutputDirectory` 指定本树 artifacts 下尚不存在的目录。每套保留 restore/build/run 日志，`summary.json` 记录项目、阶段、状态、错误、清单 hash 与可识别的原测试计数。普通测试（清单的 `dotnet`）应在运行结束后输出用例汇总，例如 `TOTAL 2; PASS 2; FAIL 0; SKIP 0`。脚本兼容现有中文、英文和原子写入专项的 JSON 汇总，原子写入专项的对照组通过数另列。用例总数须与各状态合计一致且至少有一项通过。缺少必需汇总、汇总格式无效、零项、计数不符或含失败和跳过时，子进程即使退出 0 也记为 `incomplete`，总体退出非零。包装器和外部专项可各自检查证据并以退出码报告结果，这类入口缺少可识别汇总时计数保留 `null`。套件间覆盖重叠，不相加为总用例数。清单或环境预检错误在输出创建前直接非零并说明原因。`summary.json` 的 `includeExternal` 与 `deferredExternal` 分别记录本次是否运行外部专项、哪些外部专项未运行；离线全绿的 `deferredExternal` 非空，含外部全绿的 `deferredExternal` 必须为空。

这些入口只含现有匿名测试，不加载保存账号或启动产品 UI。主 Core 套件有匿名回环、测试子进程与 `SelfCheckRun` 同用户互斥锁，运行时仍需与其他自检串行。该工具不替代最终主树 UI/运行验证、发布和快捷方式交付。

同一专项输出多份可识别汇总时逐份校验。`counts` 记录首份有问题的汇总或最后一份正常汇总，保留各份原始日志以供核对。

每个专项退出成功且用例汇总全部通过后，统一入口只清理本批指定的匿名目录。用 `tools/test-run-regressions.ps1` 验证清理范围和失败保护。

- 原子写入的 `summary.json` 在对应专项的 `atomicOutput` 字段记录本次 `outputs/run-*` 路径。清理 `anonymous-fixtures` 和设备路径样本 `d`、`n`，保留结果、检查点和运行记录。
- 设置持久化清理 `fixtures`。弹幕性能仅清理 `dynamic` 下以随机标识命名的测试数据和缓存，保留测量结果、交接和运动探针回执。
- 失败、跳过或计数不完整的专项保留现场。清理受阻时对应专项记为 `cleanup` 阶段的 `incomplete`，脚本退出非零。独立运行测试项目和历史批次不受影响。

脚本自身的匿名端点测试：

```powershell
& ./tools/test-run-regressions.ps1
& ./tools/check-scripts.ps1 -Path @('./tools/run-regressions.ps1', './tools/test-run-regressions.ps1')
```

自测复制真实 runner/manifest 到本树 artifacts 下的匿名 Git 目录，使用假 SDK 端点，不编译或运行产品。覆盖默认/List 零调用、成功、restore/build/run 失败停止次序、跳过、零项、缺少汇总、计数不符、现有文本和 JSON 汇总格式、包装器独立证据、外部 deferred 与 -IncludeExternal 实跑、SDK rollForward 接受/拒绝、wrapper 成败、混合未知选择零构建、多套 Shell 依赖只编一次、`-ExcludeSuite` 的跳过/未知/全排除拒绝，以及遗漏新项目即拒绝。NaturalContinuationCaller 的目录回归原样执行其真实 wrapper 预检前缀，只替换后续构建端点；核对默认证据实际位于 `artifacts/r046-caller`，不放宽原守卫。自测全部通过后清理本轮匿名 Git 仓库，保留每项日志和 results.json。自测失败时保留现场。
