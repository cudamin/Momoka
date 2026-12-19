[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PublishRoot,

    [switch]$SelfContained,

    [switch]$DesktopPreview,

    [switch]$WithProbes,

    [string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 的 CmdletBinding 参数默认表达式可能尚未设置 PSScriptRoot；在脚本体解析默认根。
if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) { $RepositoryRoot = Split-Path -Parent $PSScriptRoot }

function Require-File([string]$Path, [string]$Description) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "发布验证失败：缺少 $Description：$Path"
    }
}

# 按字节读取 AssemblyMetadata 自定义属性块（prolog 0x0001 + 键长/键 UTF-8 + 值长/值 UTF-8 + 命名参数数 0）。
# 不解码或加载程序集：Windows PowerShell 5.1 无法反射加载 .NET 10 程序集，且这里只认构建写入的标记。
function Test-MomokaMetadata([byte[]]$AssemblyBytes, [string]$Key, [string]$Value) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString($AssemblyBytes)
    $blob = [string][char]1 + [char]0 + [char]$Key.Length + $Key + [char]$Value.Length + $Value + [char]0 + [char]0
    return $text.Contains($blob)
}

$root = (Resolve-Path -LiteralPath $PublishRoot).Path
Require-File (Join-Path $root 'Momoka.exe') '主程序'
Require-File (Join-Path $root 'Momoka.deps.json') '依赖清单'
Require-File (Join-Path $root 'Momoka.runtimeconfig.json') '运行时配置'
if (-not $DesktopPreview -and (Test-Path -LiteralPath (Join-Path $root 'desktop-preview.json'))) {
    throw '发布验证失败：桌面体验件不能作为完整发行包；请重新执行不带 -DesktopPreview 的发布。'
}
if (-not $DesktopPreview) { Require-File (Join-Path $root 'libmpv-2.dll') '内置 libmpv' }
# 当前批准 libmpv 的 47 个静态导入中，非系统的只有 vulkan-1.dll，且无延迟导入。
# 随包 loader 是硬依赖，按清单验收其存在及字节。
Require-File (Join-Path $root 'vulkan-1.dll') 'libmpv 静态导入的 Vulkan loader'

# 许可正文必须随二进制走：libmpv-2.dll 是 LGPL（mpv 自身 LGPL-2.1-or-later，它静态链入的 FFmpeg 是
# LGPL-3.0，判定依据见 assets\mpv-runtime\NOTICE.txt），vulkan-1.dll 是 Apache-2.0，项目自身是 GPL-3.0-or-later，
# 三者都要求把许可文本连同二进制一起交给接收者。2026-10-14 之前发布包里一份许可文本都没有 ——
# libmpv-2.dll 就躺在 exe 旁边，许可正文却不在，这是发行上的缺口。四道闸门里没有一关会读许可证，
# 所以只能在这里守。
Require-File (Join-Path $root 'LICENSE') '项目自身的 GPL 第 3 版许可正文'
Require-File (Join-Path $root 'LICENSE.LGPL-2.1.txt') 'libmpv-2.dll 的 LGPL-2.1 许可文本'
Require-File (Join-Path $root 'LICENSE.LGPL-3.0.txt') 'libmpv-2.dll 链入的 FFmpeg 的 LGPL-3.0 许可文本'
Require-File (Join-Path $root 'LICENSE.GPL-3.0.txt') 'LGPL-3.0 正文引用的 GPL-3.0 条款'
Require-File (Join-Path $root 'LICENSE.Apache-2.0.txt') 'vulkan-1.dll 的 Apache-2.0 许可文本'
Require-File (Join-Path $root 'THIRD-PARTY-NOTICES.md') '第三方组件归属清单'

# 那三份 LGPL/GPL 文本在仓库里有两个位置：assets\mpv-runtime（随 *.txt 拷到 exe 根，给 libmpv-2.dll）
# 与 assets\shaders（着色器源文件指向的那一份）。发布件里同样是两处 —— exe 根与 shaders\。改了一处
# 忘了另一处谁都不会发现，所以两头都比：仓库里那两份必须一致，发布根的那一份必须与源头一致。
$repositoryPath = (Resolve-Path -LiteralPath $RepositoryRoot).Path

# 匿名测试夹具（tests/fixtures/*.mp4）不得混入发布件：商店预告夹具只在探测/开发配置复制到输出目录
# （Debug 或 -p:MomokaProbeAssets=true，且 CopyToPublishDirectory=Never），发布根里既不许出现
# ProbeAssets 目录，也不许出现视频文件、夹具同名文件或与仓库夹具逐字节相同的改名副本。
$probeDirectories = @(Get-ChildItem -LiteralPath $root -Recurse -Directory -Force -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ieq 'ProbeAssets' })
if ($probeDirectories.Count -gt 0) {
    $relative = $probeDirectories[0].FullName.Substring($root.Length).TrimStart('\', '/')
    throw "发布验证失败：发布根里混入测试夹具目录：$relative"
}
$fixtureHashes = @{}
$fixtureSizes = @{}
$fixtureDirectory = Join-Path $repositoryPath 'tests\fixtures'
if (Test-Path -LiteralPath $fixtureDirectory -PathType Container) {
    foreach ($fixture in @(Get-ChildItem -LiteralPath $fixtureDirectory -File -Force -Recurse -ErrorAction SilentlyContinue)) {
        $fixtureHash = (Get-FileHash -LiteralPath $fixture.FullName -Algorithm SHA256).Hash
        $fixtureHashes[$fixtureHash] = $fixture.Name
        $fixtureSizes[[long]$fixture.Length] = $true
    }
}
$fixtureNames = @('store-trailer.mp4', 'standalone-red.mp4', 'standalone-cyan.mp4')
foreach ($published in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue)) {
    $relative = $published.FullName.Substring($root.Length).TrimStart('\', '/')
    if ($published.Extension -ieq '.mp4' -or $fixtureNames -contains $published.Name) {
        throw "发布验证失败：发布根里混入测试视频或夹具文件：$relative"
    }
    if ($fixtureHashes.Count -gt 0 -and $fixtureSizes.ContainsKey([long]$published.Length) -and
        $fixtureHashes.ContainsKey((Get-FileHash -LiteralPath $published.FullName -Algorithm SHA256).Hash)) {
        throw "发布验证失败：发布根里出现与匿名测试夹具同字节的文件：$relative"
    }
}
foreach ($shared in @('LICENSE.LGPL-2.1.txt', 'LICENSE.LGPL-3.0.txt', 'LICENSE.GPL-3.0.txt')) {
    $runtimeCopy = Join-Path $repositoryPath "assets\mpv-runtime\$shared"
    $shaderCopy = Join-Path $repositoryPath "assets\shaders\$shared"
    Require-File $runtimeCopy '运行时许可正文'
    Require-File $shaderCopy '着色器许可正文'
    $runtimeHash = (Get-FileHash -LiteralPath $runtimeCopy -Algorithm SHA256).Hash
    if ($runtimeHash -ne (Get-FileHash -LiteralPath $shaderCopy -Algorithm SHA256).Hash) {
        throw "发布验证失败：同一份许可正文在仓库的两个位置内容不一致：$shared"
    }
    if ($runtimeHash -ne (Get-FileHash -LiteralPath (Join-Path $root $shared) -Algorithm SHA256).Hash) {
        throw "发布验证失败：发布件里的许可正文与仓库不一致：$shared"
    }
}

$shaderSource = Join-Path (Resolve-Path -LiteralPath $RepositoryRoot).Path 'assets\shaders'
$shaderRoot = Join-Path $root 'shaders'
$expectedShaders = @(Get-ChildItem -LiteralPath $shaderSource -Recurse -File |
    Where-Object { $_.Extension -in @('.glsl', '.hook', '.txt') })
if (@($expectedShaders | Where-Object { $_.Extension -in @('.glsl', '.hook') }).Count -eq 0) {
    throw "发布验证失败：仓库 assets\shaders 没有可核对的着色器清单。"
}
foreach ($license in @('LICENSE.LGPL-3.0.txt', 'LICENSE.GPL-3.0.txt', 'LICENSE.LGPL-2.1.txt', 'NOTICE.txt')) {
    Require-File (Join-Path $shaderSource $license) '着色器许可与归属说明'
}
$expectedPaths = @{}
foreach ($source in $expectedShaders) {
    $relative = $source.FullName.Substring($shaderSource.Length + 1)
    $expectedPaths[$relative] = $true
    $target = Join-Path $shaderRoot $relative
    Require-File $target '着色器或许可文件'
    if ((Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash) {
        throw "发布验证失败：着色器或许可文件内容与仓库不一致：$relative"
    }
}
foreach ($file in @(Get-ChildItem -LiteralPath $shaderRoot -Recurse -File)) {
    if ($file.Extension -notin @('.glsl', '.hook', '.txt')) { continue }
    $relative = $file.FullName.Substring($shaderRoot.Length + 1)
    if (-not $expectedPaths.ContainsKey($relative)) {
        throw "发布验证失败：出现清单之外的着色器或许可文件：$relative"
    }
}
$shaderCount = @($expectedShaders | Where-Object { $_.Extension -eq '.glsl' }).Count
$hookCount = @($expectedShaders | Where-Object { $_.Extension -eq '.hook' }).Count

# 先按程序集元数据区分上架件与带探针验证件：标记只读 Momoka.dll 字节，不依赖当前编译资产。
# 两种产物混用时立即按标记拒绝，不能等到载荷比对阶段才以「字节不符」间接失败。
$assemblyPath = Join-Path $root 'Momoka.dll'
Require-File $assemblyPath '应用程序集'
$assemblyBytes = [IO.File]::ReadAllBytes($assemblyPath)
$hasProbeMarker = Test-MomokaMetadata $assemblyBytes 'Momoka.Probes' '1'
$hasReleaseMarker = Test-MomokaMetadata $assemblyBytes 'Momoka.Probes' '0'
$hasIsolationMarker = Test-MomokaMetadata $assemblyBytes 'Momoka.SelfCheckIsolation' '1'
if ($WithProbes) {
    if (-not $hasProbeMarker -or -not $hasIsolationMarker -or $hasReleaseMarker) {
        throw '发布验证失败：带探针验证件必须声明 Momoka.Probes=1 与 Momoka.SelfCheckIsolation=1，且不得含 Momoka.Probes=0。'
    }
} elseif (-not $hasReleaseMarker -or $hasProbeMarker -or $hasIsolationMarker) {
    throw '发布验证失败：上架发布件必须是剥离探针的构建（Momoka.Probes=0），不得含 Momoka.Probes=1 或 Momoka.SelfCheckIsolation=1；带探针验证件只能留在 artifacts\probe-publish。'
}

# R-067：完整 shipping 清单逐路径/size/SHA256 核验 UI、原生内核及 LICENSE/NOTICE 批准来源。
# 不从待供应 DLL 生成批准值，不影响用户外部 mpv；无真实批准载荷就拒绝真实发布。
$payloadVerification = @{ PublishRoot = $root; RepositoryRoot = $repositoryPath; SelfContained = $SelfContained }
if ($DesktopPreview) { $payloadVerification.DesktopPreview = $true }
if ($WithProbes) { $payloadVerification.WithProbes = $true }
$mpvPayload = & (Join-Path $PSScriptRoot 'verify-mpv-payload.ps1') @payloadVerification

# Momoka.pri 必须把框架那几份 .pri 并进来，否则程序在 App.xaml 那一步就崩：
# 「Cannot locate resource from 'ms-appx:///Microsoft.UI.Xaml/Themes/themeresources.xaml'」。
#
# 2026-09-05 的第一版归因是错的（写成「第二次发布就好」），2026-09-11 挖到底：并进来这一步的输入是 obj 里的
# pri.resfiles，它来自 @(_PriFilesFromPayload)，而那个变体读的是 **@(PriOutputs)** —— 由 GetPriOutputs 填，
# 只含项目自己的 xbf/内容加 ProjectReference。框架那三份（Microsoft.UI.Xaml.Controls.pri 在 WinUI 包里、
# Microsoft.UI.pri 在 InteractiveExperiences 包里、Microsoft.WindowsAppRuntime.pri 在 Foundation 包里）
# 走的是 runtimes-framework 那套 NuGet 资产，**从来不进 PriOutputs**，所以 pri.resfiles 恒为 0 字节、
# Momoka.pri 只有 103~135 KB（并进来是 2.2 MB），发布件少 2 MB，程序一启动就死。
#
# **跟「清没清过 bin」「跑第几次」无关**：2026-09-11 对着刚清过的 bin 连跑四次发布，四次都是 135 KB，
# 没有一次「第二次就好」。修法在 Shell 项目的 csproj 里（AddWindowsAppSdkFrameworkPriToPayload 目标，
# 把三份框架 .pri 手动塞进 PriOutputs），不是在这里重跑。
#
# 谁都不会去数 Momoka.pri 有多大，而这个坏法的唯一症状是「程序打不开」，所以这一关在这里守。
# 判据是它索引里有没有 themeresources 这个名字，不是大小 —— 大小会随 XAML 增减浮动，那个名字不会。
$appPri = Join-Path $root 'Momoka.pri'
Require-File $appPri '应用资源索引'
$priBytes = [System.IO.File]::ReadAllBytes($appPri)
# GetEncoding(28591) 而不是 [Encoding]::Latin1：这个脚本跑在 Windows PowerShell 5.1（.NET Framework）上，
# 那里没有 Latin1 这个静态属性。要的只是「一个字节一个字符」，好在二进制里找一个 ASCII 名字。
$priText = [System.Text.Encoding]::GetEncoding(28591).GetString($priBytes)
if ($priText -notmatch 'themeresources') {
    $kb = [math]::Round($priBytes.Length / 1KB)
    throw ("发布验证失败：Momoka.pri（$kb KB）里没有框架的 themeresources，程序启动时会在 App.xaml 崩掉。" +
        "原因是框架那三份 .pri 从来没被并进来（PriOutputs 里没有它们）。修法在 Shell 项目的 csproj 里：" +
        "AddWindowsAppSdkFrameworkPriToPayload 目标。**重跑这个发布脚本没用** —— 2026-09-11 连跑四次都是这个大小。")
}

if ($SelfContained) {
    Require-File (Join-Path $root 'Microsoft.WindowsAppRuntime.Bootstrap.dll') 'Windows App SDK 自包含运行时'
    Require-File (Join-Path $root 'hostfxr.dll') '.NET 自包含运行时'
}

$solution = Join-Path (Resolve-Path -LiteralPath $RepositoryRoot).Path 'Momoka.sln'
$legacyApp = Join-Path (Resolve-Path -LiteralPath $RepositoryRoot).Path 'src\Momoka.App'
if (Test-Path -LiteralPath $legacyApp) {
    throw "发布验证失败：迁移期 WinForms 目录仍存在：$legacyApp"
}
if (Test-Path -LiteralPath $solution -PathType Leaf) {
    $solutionText = Get-Content -LiteralPath $solution -Raw
    if ($solutionText -match '(?m)^Project\([^\r\n]+\)\s*=\s*"Momoka\.App"\s*,' -or
        $solutionText -match '(?m)^Project\([^\r\n]+\)\s*=\s*"[^"]+"\s*,\s*"src[\\/]Momoka\.App[\\/]') {
        throw "发布验证失败：解决方案仍包含已移除的 WinForms 外壳。"
    }
}

$files = @(Get-ChildItem -LiteralPath $root -Recurse -File)
$bytes = ($files | Measure-Object -Property Length -Sum).Sum
if ($DesktopPreview) {
    Write-Output ("桌面体验验证通过：{0} 个文件，{1:N1} MB；资源、许可与依赖校验通过，libmpv 省略={2}。未验证播放，不作为完整闸门 3 或发行包验收。" -f $files.Count, ($bytes / 1MB), $mpvPayload.omittedLibMpv)
    return
}
Write-Output ("发布验证通过：{0} 个文件，{1:N1} MB，{2} 个 GLSL、{3} 个 HOOK 着色器（含许可逐文件校验）；批准 mpv 清单 {4} 个文件（{5} 个 UI、{6} 个 native），来源 {7}。" -f $files.Count, ($bytes / 1MB), $shaderCount, $hookCount, $mpvPayload.fileCount, $mpvPayload.uiCount, $mpvPayload.nativeCount, $mpvPayload.approvalId)
