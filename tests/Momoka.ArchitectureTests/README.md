# 架构依赖专项（NetArchTest）

用 NetArchTest 与只读 Mono.Cecil 检查已编译的 Shell（`Momoka.dll`）及与它配套的 `Momoka.Core.dll`，检查分层方向与 Core 命名空间图。检查只读程序集元数据。

## 规则

| 规则 | 想守住的东西 |
| --- | --- |
| Core 不依赖 UI 技术栈 | `Microsoft.UI` / `Windows.UI` / `Microsoft.Windows` / `System.Windows` / `System.Drawing` 都不许进 Core（CLAUDE.md「分层与代码风格 · Core、Shell」） |
| Core 不依赖 Shell | 依赖方向只能是 Shell → Core |
| 播放计划不依赖进程、网络或播放器后端 | 检查 `PlaybackPlanner` 及各层嵌套类型的编译依赖，忽略 `using`、注释及空白。违规夹具只读元数据 |
| Shell 不依赖任何测试程序集 | 测试类型不许漏进发布件 |
| Shell.Services 不依赖 Views | 服务层不回头摸视图 |
| Shell.Media 不依赖 Views | 同上，媒体层 |
| Shell.Windowing 不依赖 Views | 同上，窗口层 |
| Shell.ViewModels 不依赖 Views | 同上，视图模型；呈现/导航契约统一走 `Momoka.Shell.Presentation` |
| Core 的程序集引用只有框架 | 直接读引用表：Core 只允许 `System.*`、`Microsoft.Win32.Primitives`、`netstandard`、`mscorlib`，防止悄悄拖进 NuGet 运行时包 |
| Core.Diagnostics 不依赖其他 Core 命名空间 | 失败措辞层是叶节点，不反向依赖协议或业务命名空间；固定用户措辞由异常的 `IUserFacingException` 自报 |
| Core.Infrastructure 仅允许依赖 Momoka 与 Core.Diagnostics | 基础层（路径、传输、屏幕几何等）不得回依赖 Configuration、Playback 等业务命名空间 |
| Core 命名空间双向环计数不超过基线（13） | 读取 Core IL 构建命名空间有向图，双向依赖对不得超过 13，只减不增；Diagnostics 与 Infrastructure 不得再回到 SCC |
| Core.Emby 不依赖 FnNas/FnMusic/Plex 后端命名空间 | Emby 协议命名空间只通过自身端口接口路由，后端由 `Momoka.Services` 组合根注册；T4 阶段 2 后其出边归零 |

这里只登记当前代码能守住且有明确反例的约束。

## 运行

~~~powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/run-regressions.ps1 -Suite Momoka.ArchitectureTests
~~~

统一回归入口先构建当前工作树的 Release/x64 Shell 和专项，再按 `tools/regression-suites.json` 的 `shellAssembly` 传入构建输出。质量入口 `tools/quality.ps1` 在全方案 Release 构建成功后使用同一路径。

已构建这两个工程时，可从工作树根目录仅运行专项：

~~~powershell
$manifest = Get-Content -LiteralPath tools/regression-suites.json -Raw -Encoding UTF8 | ConvertFrom-Json
$shell = Join-Path (Get-Location).Path $manifest.shellAssembly
& "$HOME/.dotnet/dotnet.exe" run --project 'tests/Momoka.ArchitectureTests/Momoka.ArchitectureTests.csproj' -c Release --no-build --no-restore -- $shell
~~~

专项必填参数为 Shell DLL 路径。Core 固定取 Shell 同目录的 `Momoka.Core.dll`。缺少任一文件时直接失败，成功读到时打印实际路径和程序集标识。

## 边界

- 只证明程序集里的类型依赖与引用表，不证明运行时行为、UI 或真实服务器。
- NetArchTest 的 `HaveDependencyOnAny` 认的是类型全名/命名空间前缀；字段、常量、特性里的引用也在它的扫描范围内，但反射字符串（`Type.GetType("...")`）看不见。
- 依赖 `NetArchTest.eNhancedEdition` 1.4.5（原版 1.3.2 已停更）；升级时按 CLAUDE.md「依赖与分析器升级」单独成轮。
