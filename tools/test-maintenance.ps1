[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$root = Join-Path $repo ('artifacts\tool-tests\' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$utf8 = [System.Text.UTF8Encoding]::new($true)
$passed = 0

function Save-Script([string]$File, [string]$Text) {
    [System.IO.File]::WriteAllText($File, ($Text -replace "`r`n", "`n") + "`n", $utf8)
}

function Check([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "[失败] $Name" }
    $script:passed++
    Write-Output "[通过] $Name"
}

function Run-Script([string]$File, [string[]]$Arguments = @(), [Text.Encoding]$ConsoleEncoding) {
    # A failing child script must not abort the harness before its exit code is checked.
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    # 子进程共用这个控制台、继承它的代码页；传入编码时被调脚本按它写，这里也按它读，结束后还原。
    $savedEncoding = [Console]::OutputEncoding
    if ($ConsoleEncoding) { [Console]::OutputEncoding = $ConsoleEncoding }
    try {
        $output = @(& powershell -NoProfile -ExecutionPolicy Bypass -File $File @Arguments 2>&1)
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = ($output | Out-String) }
    } finally {
        if ($ConsoleEncoding) { [Console]::OutputEncoding = $savedEncoding }
        $ErrorActionPreference = $saved
    }
}

$checker = Join-Path $PSScriptRoot 'check-scripts.ps1'
$good = Join-Path $root 'good.ps1'
Save-Script $good "Write-Output 'fixture'"
Check ((Run-Script $checker @('-Path', $good)).ExitCode -eq 0) '脚本检查接受 BOM/LF 和合法语法'

$noBom = Join-Path $root 'no-bom.ps1'
[System.IO.File]::WriteAllText($noBom, "Write-Output 'fixture'`n", [System.Text.UTF8Encoding]::new($false))
Check ((Run-Script $checker @('-Path', $noBom)).ExitCode -ne 0) '脚本检查拒绝无 BOM'

$crlf = Join-Path $root 'crlf.ps1'
[System.IO.File]::WriteAllText($crlf, "Write-Output 'fixture'`r`n", $utf8)
Check ((Run-Script $checker @('-Path', $crlf)).ExitCode -ne 0) '脚本检查拒绝 CRLF'

$badSyntax = Join-Path $root 'bad-syntax.ps1'
Save-Script $badSyntax 'if ('
Check ((Run-Script $checker @('-Path', $badSyntax)).ExitCode -ne 0) '脚本检查拒绝无效语法'

# 不带 -Path 时靠 git ls-files 枚举脚本，仓库取检查器上一级目录，所以把它复制进夹具仓库。Windows PowerShell 5.1
# 按 [Console]::OutputEncoding 解码原生命令输出，GBK（936）控制台曾把 UTF-8 中文路径解坏，Resolve-Path 找不到文件。
$gbk = [Text.Encoding]::GetEncoding(936)
$scriptRepo = Join-Path $root 'scripts-default'
$null = New-Item -ItemType Directory -Path (Join-Path $scriptRepo 'tools'), (Join-Path $scriptRepo '中文目录')
$repoChecker = Join-Path $scriptRepo 'tools\check-scripts.ps1'
Copy-Item -LiteralPath $checker -Destination $repoChecker
Save-Script (Join-Path $scriptRepo '中文目录\已跟踪脚本.ps1') "Write-Output '中文'"
& git -C $scriptRepo init --quiet
if ($LASTEXITCODE -ne 0) { throw '无法创建脚本检查夹具仓库。' }
& git -C $scriptRepo config core.autocrlf false
& git -C $scriptRepo add --all
if ($LASTEXITCODE -ne 0) { throw '无法暂存脚本检查夹具。' }
$result = Run-Script $repoChecker @() $gbk
Check ($result.ExitCode -eq 0 -and $result.Output -match 'PowerShell 检查通过：2 个脚本') '脚本检查默认模式在 936 控制台下读到中文路径的已跟踪脚本'

[System.IO.File]::WriteAllText((Join-Path $scriptRepo '中文目录\未跟踪脚本.ps1'), "Write-Output 'fixture'`n", [System.Text.UTF8Encoding]::new($false))
$result = Run-Script $repoChecker @() $gbk
Check ($result.ExitCode -ne 0 -and $result.Output -match '中文目录[\\/]未跟踪脚本\.ps1：缺少 UTF-8 BOM') '脚本检查默认模式在 936 控制台下按中文路径报出未跟踪脚本缺 BOM'

$fixture = Join-Path $root 'publish fixture'
foreach ($directory in @('tools', 'src\Momoka.Shell', 'assets\shaders', 'assets\mpv-runtime')) {
    $null = New-Item -ItemType Directory -Path (Join-Path $fixture $directory) -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Destination (Join-Path $fixture 'tools')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'publish.ps1') -Destination (Join-Path $fixture 'tools\publish.ps1')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mpv-payload-common.ps1') -Destination (Join-Path $fixture 'tools\mpv-payload-common.ps1')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'release-ledger-common.ps1') -Destination (Join-Path $fixture 'tools\release-ledger-common.ps1')
[System.IO.File]::WriteAllText((Join-Path $fixture 'Directory.Build.props'), '<Project><PropertyGroup><Version>0.0.0</Version></PropertyGroup></Project>')
foreach ($file in @('src\Momoka.Shell\Momoka.Shell.csproj', 'libmpv-2.dll', 'assets\mpv-runtime\vulkan-1.dll')) {
    [System.IO.File]::WriteAllText((Join-Path $fixture $file), 'fixture')
}
Save-Script (Join-Path $fixture 'tools\verify-publish.ps1') @'
[CmdletBinding()]
param([string]$PublishRoot, [string]$RepositoryRoot, [switch]$SelfContained, [switch]$DesktopPreview)
[System.IO.File]::WriteAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'verify-args.json'),
    (ConvertTo-Json -InputObject @{ publishRoot=$PublishRoot; desktopPreview=$DesktopPreview.IsPresent }))
$global:LASTEXITCODE = 0
'@
Save-Script (Join-Path $fixture 'tools\shortcut.ps1') @'
[CmdletBinding()]
param([string]$Exe, [string]$Name)
[System.IO.File]::WriteAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'shortcut-args.json'),
    (ConvertTo-Json -InputObject @{ exe=$Exe; name=$Name }))
$global:LASTEXITCODE = 0
'@
$fakeDotnet = Join-Path $fixture 'dotnet.ps1'
Save-Script $fakeDotnet @'
if ($args -contains '--version') {
    Write-Output '10.0.400'
    $global:LASTEXITCODE = 0
    return
}
[System.IO.File]::WriteAllText((Join-Path $PSScriptRoot 'publish-args.json'), (ConvertTo-Json -InputObject @($args)))
[System.IO.File]::AppendAllText((Join-Path $PSScriptRoot 'publish-calls.txt'), "publish`n")
$index = [array]::IndexOf($args, '-o')
$destination = $args[$index + 1]
$null = New-Item -ItemType Directory -Path $destination -Force
[System.IO.File]::WriteAllText((Join-Path $destination 'Momoka.exe'), 'fixture')
$global:LASTEXITCODE = 0
'@

$publish = Join-Path $fixture 'tools\publish.ps1'
$result = Run-Script $publish @('-NoArchive', '-DotnetPath', $fakeDotnet)
Check ($result.ExitCode -eq 0) '发布脚本可通过隔离 SDK 夹具执行'
$arguments = Get-Content -LiteralPath (Join-Path $fixture 'publish-args.json') -Raw | ConvertFrom-Json
foreach ($flag in @('-m:1', '-p:BuildInParallel=false', '-p:UseSharedCompilation=false', '-p:MSBuildNodeReuse=false')) {
    Check ($arguments -notcontains $flag) "发布不再传递串行 $flag（2026-11-15 改默认并行）"
}

$guard = Join-Path $fixture 'guard.ps1'
Save-Script $guard @'
function Get-Process {
    [pscustomobject]@{ Path = (Join-Path $PSScriptRoot 'artifacts\publish\win-x64\Momoka.exe') }
}
try {
    & (Join-Path $PSScriptRoot 'tools\publish.ps1') -NoArchive -DotnetPath (Join-Path $PSScriptRoot 'dotnet.ps1')
} catch {
    Write-Output $_.Exception.Message
    exit 17
}
exit 0
'@
$sentinel = Join-Path $fixture 'artifacts\publish\win-x64\preserve.txt'
[System.IO.File]::WriteAllText($sentinel, 'keep')
$result = Run-Script $guard
Check ($result.ExitCode -eq 17) '目标程序在运行时发布提前拒绝'
Check (($result.Output -join "`n") -match '等待占用释放后重新核对并发布') '占用提示先等待释放后重查，不反复要求关闭'
Check ((Test-Path -LiteralPath $sentinel) -and [System.IO.File]::ReadAllText($sentinel) -eq 'keep') '发布拒绝时保留原输出目录'

# Run the full production script; only SDK/verifier endpoints above are anonymous. A junction
# and its destination both stay inside this new fixture, and cleanup never follows the junction.
foreach ($level in @('output', 'publish', 'msix-stage', 'target', 'nested')) {
    $outside = Join-Path $root ("outside-$level")
    $output = Join-Path $root ("output-$level")
    [IO.Directory]::CreateDirectory($outside) | Out-Null
    $link = switch ($level) {
        'output' { $output }
        'publish' { Join-Path $output 'publish' }
        'msix-stage' { Join-Path $output 'msix-stage' }
        'target' { Join-Path $output 'publish\win-x64' }
        'nested' { Join-Path $output 'publish\win-x64\nested' }
    }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($link)) | Out-Null
    $relative = if ($level -in @('publish', 'msix-stage')) { 'win-x64\preserve.txt' } else { 'preserve.txt' }
    $marker = Join-Path $outside $relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($marker)) | Out-Null
    [IO.File]::WriteAllText($marker, 'outside bytes')
    $earlier = Join-Path $output 'msix-stage\win-x64\preserve.txt'
    if ($level -eq 'nested') {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($earlier)) | Out-Null
        [IO.File]::WriteAllText($earlier, 'earlier output bytes')
    }
    New-Item -ItemType Junction -Path $link -Target $outside | Out-Null
    try {
        $result = Run-Script $publish @('-NoArchive', '-DotnetPath', $fakeDotnet, '-OutputRoot', $output)
        Check ($result.ExitCode -ne 0 -and $result.Output.Contains('重解析')) "发布提前拒绝 $level 联接"
        Check ((Test-Path -LiteralPath $marker) -and [IO.File]::ReadAllText($marker) -eq 'outside bytes') "发布保留 $level 联接外哨兵"
        if ($level -eq 'nested') {
            Check ((Test-Path -LiteralPath $earlier) -and [IO.File]::ReadAllText($earlier) -eq 'earlier output bytes') '全部路径预检失败时也保留先处理的普通输出'
        }
    } finally {
        # Directory.Delete without recursion removes the link only, even if the assertion failed.
        if (Test-Path -LiteralPath $link) { [IO.Directory]::Delete($link) }
    }
}

$ordinary = Join-Path $root 'ordinary-output'
$oldPublish = Join-Path $ordinary 'publish\win-x64\nested\stale.txt'
$oldStage = Join-Path $ordinary 'msix-stage\win-x64\nested\stale.txt'
foreach ($file in @($oldPublish, $oldStage)) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
    [IO.File]::WriteAllText($file, 'stale bytes')
}
# An in-place recursive deletion can destroy earlier siblings before reaching a locked file.
$lockedFile = Join-Path $ordinary 'msix-stage\win-x64\z-locked.txt'
[IO.File]::WriteAllText($lockedFile, 'locked')
$blocked = [IO.File]::Open($lockedFile, 'Open', 'Read', 'Read')
try {
    $result = Run-Script $publish @('-NoArchive', '-DotnetPath', $fakeDotnet, '-OutputRoot', $ordinary)
    Check ($result.ExitCode -ne 0 -and [IO.File]::Exists($oldStage) -and [IO.File]::Exists($oldPublish) -and
        [IO.File]::ReadAllText($oldStage) -eq 'stale bytes' -and [IO.File]::ReadAllText($oldPublish) -eq 'stale bytes') '暂存目录被占用时保留同级文件并停止发布'
} finally { $blocked.Dispose() }

$result = Run-Script $publish @('-NoArchive', '-DotnetPath', $fakeDotnet, '-OutputRoot', $ordinary)
Check ($result.ExitCode -eq 0 -and -not (Test-Path -LiteralPath $oldPublish) -and -not (Test-Path -LiteralPath $oldStage)) '普通输出正确清理旧发布与打包目录'

$result = Run-Script $publish @('-NoArchive', '-DotnetPath', $fakeDotnet, '-Configuration', 'Debug')
Check ($result.ExitCode -ne 0) '发布拒绝不受支持的 Debug 配置'
Check ((Test-Path -LiteralPath $sentinel) -and [IO.File]::ReadAllText($sentinel) -eq 'keep') '非法配置不清理原输出'

# 用完整生产发布器验证模式边界；只替换 SDK/verifier，不生成或启动可执行应用。
$native = Join-Path $fixture 'libmpv-2.dll'
$nativeBytes = [IO.File]::ReadAllBytes($native)
$releaseZip = Join-Path $fixture 'artifacts\Momoka-0.0.0-win-x64.zip'
$releaseStage = Join-Path $fixture 'artifacts\msix-stage\win-x64\preserve-preview.txt'
[IO.File]::WriteAllText($releaseZip, 'keep ordinary archive')
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($releaseStage)) | Out-Null
[IO.File]::WriteAllText($releaseStage, 'keep ordinary stage')
try {
    Remove-Item -LiteralPath $native
    $result = Run-Script $publish @('-DesktopPreview', '-DotnetPath', $fakeDotnet)
    Check ($result.ExitCode -eq 0) '桌面体验无需根目录 libmpv 即可通过匿名 SDK 发布'
    $previewRoot = Join-Path $fixture 'artifacts\desktop-preview\publish\win-x64'
    Check (Test-Path -LiteralPath (Join-Path $previewRoot 'Momoka.exe') -PathType Leaf) '桌面体验默认使用隔离输出目录'
    $marker = Join-Path $previewRoot 'desktop-preview.json'
    Check (Test-Path -LiteralPath $marker -PathType Leaf) '桌面体验输出带有明确标记'
    $markerObject = Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
    Check ($markerObject.schemaVersion -eq 1 -and $markerObject.desktopPreview -eq $true -and
        $markerObject.playbackVerified -eq $false -and $markerObject.omittedLibMpv -eq $true) '桌面体验标记明确模式、缺少内核和未验证播放状态'
    $verified = Get-Content -LiteralPath (Join-Path $fixture 'verify-args.json') -Raw | ConvertFrom-Json
    Check ($verified.desktopPreview -eq $true -and $verified.publishRoot -eq $previewRoot) '桌面体验模式和目录明确传给发布验证器'
    $archives = @(Get-ChildItem -LiteralPath (Join-Path $fixture 'artifacts\desktop-preview') -Recurse -File |
        Where-Object { $_.Extension -in @('.zip', '.msix', '.msixbundle') })
    Check ($archives.Count -eq 0) '桌面体验隐含 NoArchive 且不生成分发包'
    Check ([IO.File]::ReadAllText($sentinel) -eq 'keep' -and
        [IO.File]::ReadAllText($releaseZip) -eq 'keep ordinary archive' -and
        [IO.File]::ReadAllText($releaseStage) -eq 'keep ordinary stage') '桌面体验不清理普通发布目录、归档和打包暂存'
    $result = Run-Script $publish @('-NoArchive', '-DotnetPath', $fakeDotnet)
    Check ($result.ExitCode -ne 0 -and $result.Output.Contains('libmpv-2.dll')) '普通发布继续拒绝缺失根目录 libmpv'
    Check ([IO.File]::ReadAllText($releaseZip) -eq 'keep ordinary archive') '普通发布缺内核时在清理归档前拒绝'
    $callsBefore = [IO.File]::ReadAllText((Join-Path $fixture 'publish-calls.txt'))
    $result = Run-Script $publish @('-DesktopPreview', '-Shortcut', '-DotnetPath', $fakeDotnet)
    Check ($result.ExitCode -ne 0 -and $result.Output.Contains('Momoka.lnk') -and
        [IO.File]::ReadAllText((Join-Path $fixture 'publish-calls.txt')) -eq $callsBefore) '缺 libmpv 的桌面体验拒绝写入主树 Momoka.lnk'
    $result = Run-Script $publish @('-DesktopPreview', '-Shortcut', '-ShortcutName', '界面预览', '-DotnetPath', $fakeDotnet)
    $shortcutRecorded = [IO.File]::ReadAllText((Join-Path $fixture 'shortcut-args.json')) | ConvertFrom-Json
    Check ($result.ExitCode -eq 0 -and $shortcutRecorded.name -eq '界面预览') '缺 libmpv 的桌面体验允许写入带中文简述的独立快捷方式'
} finally { [IO.File]::WriteAllBytes($native, $nativeBytes) }

$restricted = Join-Path $root 'preview-restricted-output'
$restrictedFiles = @(
    (Join-Path $restricted 'publish\win-x64\preserve.txt'),
    (Join-Path $restricted 'msix-stage\win-x64\preserve.txt'),
    (Join-Path $restricted 'Momoka-0.0.0-win-x64.zip')
)
foreach ($file in $restrictedFiles) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
    [IO.File]::WriteAllText($file, 'keep before argument rejection')
}
foreach ($option in @('-Msix', '-Store', '-Sign', '-CertPath', '-CertPassword', '-Timestamp', '-SkipPublish')) {
    $flags = @('-DesktopPreview', '-DotnetPath', $fakeDotnet, '-OutputRoot', $restricted, $option)
    if ($option -in @('-CertPath', '-CertPassword', '-Timestamp')) { $flags += 'anonymous-unused-value' }
    $callsBefore = [IO.File]::ReadAllText((Join-Path $fixture 'publish-calls.txt'))
    $result = Run-Script $publish $flags
    Check ($result.ExitCode -ne 0 -and $result.Output.Contains('DesktopPreview')) "桌面体验拒绝组合 $option"
    Check (@($restrictedFiles | Where-Object { -not (Test-Path -LiteralPath $_) -or
        [IO.File]::ReadAllText($_) -ne 'keep before argument rejection' }).Count -eq 0 -and
        [IO.File]::ReadAllText((Join-Path $fixture 'publish-calls.txt')) -eq $callsBefore) "桌面体验组合 $option 在构建和清理前拒绝"
}

$refresh = Join-Path $fixture 'tools\refresh-analyzers.ps1'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'refresh-analyzers.ps1') -Destination $refresh
$source = Join-Path $fixture 'candidate'
$target = Join-Path $fixture 'tools\analyzers'
$null = New-Item -ItemType Directory -Path $source, $target
foreach ($name in @('Microsoft.WindowsAppSDK.Analyzers.dll', 'Microsoft.WindowsAppSDK.Analyzers.targets')) {
    [System.IO.File]::WriteAllText((Join-Path $source $name), 'new candidate')
    [System.IO.File]::WriteAllText((Join-Path $target $name), 'accepted version')
}
$result = Run-Script $refresh @('-Check', '-SkillRoot', $source)
Check ($result.ExitCode -eq 1) '分析器候选不同会返回差异状态'
Check ([System.IO.File]::ReadAllText((Join-Path $target 'Microsoft.WindowsAppSDK.Analyzers.dll')) -eq 'accepted version') '只检查分析器不会覆盖仓库载荷'

Write-Output "维护工具测试：$passed 项通过。夹具与输出：$root"
