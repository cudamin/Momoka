[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# 非随包检查工具的离线回归。可单独检查探针入口及其队列，不联网、不构建产品。
# 用临时 git 仓库验证行尾/BOM/末尾换行，用模拟的 jscpd 报告验预算。
# 这不是产品行为验收，只证明两个脚本该红时红、该绿时绿。

$repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$root = Join-Path $repo ('artifacts\tool-tests\' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$utf8Bom = [Text.UTF8Encoding]::new($true)
$utf8 = [Text.UTF8Encoding]::new($false)
$gbk = [Text.Encoding]::GetEncoding(936)
$passed = 0

function Check([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "[失败] $Name" }
    $script:passed++
    Write-Output "[通过] $Name"
}

function Save-Bytes([string]$File, [byte[]]$Bytes) {
    $directory = Split-Path -Parent $File
    if ($directory -and -not (Test-Path -LiteralPath $directory)) { $null = New-Item -ItemType Directory -Path $directory }
    [IO.File]::WriteAllBytes($File, $Bytes)
}

function Run-Script([string]$File, [string[]]$Arguments = @(), [Text.Encoding]$ConsoleEncoding = [Text.UTF8Encoding]::new($false), [switch]$ReadCodePage) {
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    # 被调脚本按 UTF-8 写控制台（check-diff 为了读 git 路径会显式设 UTF-8）；父进程若仍按
    # 936 解码，中文断言会拿到乱码。这一小段默认按 UTF-8 收。子进程共用这个控制台、继承它的代码页，
    # 模拟 GBK 控制台时传 936 编码：被调脚本按它写，这里也按它读。
    $savedEncoding = [Console]::OutputEncoding
    [Console]::OutputEncoding = $ConsoleEncoding
    try {
        $output = @(& powershell -NoProfile -ExecutionPolicy Bypass -File $File @Arguments 2>&1)
        $exitCode = $LASTEXITCODE
        # -ReadCodePage 读被调脚本退出后控制台的实际输出代码页。本进程的 [Console]::OutputEncoding 是缓存值，
        # 看不出子进程改过，所以在下面还原之前另起进程读。
        $codePage = $null
        if ($ReadCodePage) { $codePage = [int](@(& powershell -NoProfile -Command '[Console]::OutputEncoding.CodePage')[-1]) }
        return [pscustomobject]@{ ExitCode = $exitCode; Output = ($output | Out-String); CodePage = $codePage }
    } finally {
        [Console]::OutputEncoding = $savedEncoding
        $ErrorActionPreference = $saved
    }
}

# ---- probe-gate -------------------------------------------------------------------------------
$probeGate = Join-Path $PSScriptRoot 'probe-gate.ps1'
$result = Run-Script $probeGate @('-Mode', 'selftest')
if ($result.ExitCode -ne 0) { Write-Output $result.Output }
Check ($result.ExitCode -eq 0) '探针门禁的自测路径全部通过'
Check ($result.Output -match '通过 probe-gate 自测') '探针门禁报告自测结果'
$result = Run-Script (Join-Path $PSScriptRoot 'test-probe-queue.ps1')
Write-Output $result.Output
Check ($result.ExitCode -eq 0 -and $result.Output -match '通过探针排队测试') '探针排队、去重、超时和失败恢复'
# 客机改派的三段各自离线核对：主机路由与回传、客机执行器、验证包封包。都不调用 Hyper-V 或真实桌面。
foreach ($suite in @(
    @{ File = 'test-probe-vm.ps1'; Summary = '通过客机改派模拟'; Name = '客机改派、回传核验、篡改拒绝与禁止主机启动' },
    @{ File = 'test-probe-vm-guest.ps1'; Summary = '通过 .* 个客机调度模拟'; Name = '客机执行器的身份、显示器与主题回执' },
    @{ File = 'test-probe-vm-kit.ps1'; Summary = '通过虚拟机验证包检查'; Name = '虚拟机验证包的目标核验与拒绝路径' }
)) {
    $result = Run-Script (Join-Path $PSScriptRoot $suite.File)
    Write-Output $result.Output
    Check ($result.ExitCode -eq 0 -and $result.Output -match $suite.Summary) $suite.Name
}

$diffChecker = Join-Path $PSScriptRoot 'check-diff.ps1'
$dupChecker = Join-Path $PSScriptRoot 'check-duplication.ps1'

# ---- check-diff -------------------------------------------------------------------------------
$fixture = Join-Path $root 'diff'
$null = New-Item -ItemType Directory -Path $fixture
& git -C $fixture init --quiet
& git -C $fixture config user.email 'fixture@example.invalid'
& git -C $fixture config user.name 'fixture'

# 干净的新文件：UTF-8 无 BOM、LF、末尾有换行。
$clean = Join-Path $fixture 'src/Clean.cs'
Save-Bytes $clean ([Text.Encoding]::UTF8.GetBytes("namespace Fixture;`n`ninternal static class Clean { }`n"))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 0) 'check-diff 接受 LF/UTF-8/末尾换行'
Check ($result.Output -match '检查了 1 个文本文件') 'check-diff 报告检查数量'

# CRLF：上一轮真实事故的形态。
$crlf = Join-Path $fixture 'src/Crlf.cs'
Save-Bytes $crlf ([Text.Encoding]::UTF8.GetBytes("namespace Fixture;`r`n`r`ninternal static class Crlf { }`r`n"))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1) 'check-diff 拒绝 CRLF'
Check ($result.Output -match 'Crlf.cs 使用了 CRLF') 'check-diff 点名 CRLF 文件'
Remove-Item -LiteralPath $crlf

# Bare CR is not a valid LF-only line ending either.
$bareCr = Join-Path $fixture 'src/BareCr.cs'
Save-Bytes $bareCr ([Text.Encoding]::UTF8.GetBytes("namespace Fixture;`rinternal static class BareCr { }`n"))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1) 'check-diff 拒绝单独 CR'
Check ($result.Output -match 'BareCr.cs 使用了单独 CR') 'check-diff 点名单独 CR 文件'
Remove-Item -LiteralPath $bareCr

# 末尾没有换行。
$noNewline = Join-Path $fixture 'src/NoNewline.cs'
Save-Bytes $noNewline ([Text.Encoding]::UTF8.GetBytes('namespace Fixture;'))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1) 'check-diff 拒绝缺少末尾换行'
Remove-Item -LiteralPath $noNewline

# 普通文本文件带 BOM。
$bom = Join-Path $fixture 'src/Bom.cs'
Save-Bytes $bom ([byte[]]([Text.Encoding]::UTF8.GetPreamble() + [Text.Encoding]::UTF8.GetBytes("namespace Fixture;`n")))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1) 'check-diff 拒绝 .cs 的 UTF-8 BOM'
Remove-Item -LiteralPath $bom

# PowerShell 脚本缺 BOM。
$ps1 = Join-Path $fixture 'tools/no-bom.ps1'
Save-Bytes $ps1 ([Text.Encoding]::UTF8.GetBytes("Write-Output 'fixture'`n"))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1) 'check-diff 拒绝缺 BOM 的 .ps1'
Remove-Item -LiteralPath $ps1

# 二进制文件不按文本规则看：含 NUL 的 png 应该被跳过。
$binary = Join-Path $fixture 'src/asset.png'
Save-Bytes $binary ([byte[]](0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 0) 'check-diff 跳过二进制文件'
Remove-Item -LiteralPath $binary

# 非法 UTF-8（GBK 写过一次的中文注释）。
$bad = Join-Path $fixture 'src/BadEncoding.cs'
Save-Bytes $bad ([byte[]](0x2F, 0x2F, 0xD6, 0xD0, 0xCE, 0xC4, 0x0A))
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1) 'check-diff 拒绝非法 UTF-8'
Remove-Item -LiteralPath $bad

# 用真实提交区分工作区与提交范围。禁止夹具继承签名、钩子和 CRLF 转换设置。
& git -C $fixture config core.autocrlf false
& git -C $fixture config core.hooksPath (Join-Path $fixture 'no-hooks')
& git -C $fixture config core.whitespace 'blank-at-eol'

function Commit-Fixture([string]$Message) {
    & git -C $fixture add --all
    if ($LASTEXITCODE -ne 0) { throw '无法暂存检查夹具。' }
    & git -C $fixture -c commit.gpgSign=false commit --quiet -m $Message
    if ($LASTEXITCODE -ne 0) { throw '无法提交检查夹具。' }
}

Commit-Fixture 'base'
$base = (& git -C $fixture rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw '无法读取检查夹具的基准提交。' }
$range = @('-Repo', $fixture, '-Base', $base)
$result = Run-Script $diffChecker $range
Check ($result.ExitCode -eq 0 -and $result.Output -match '检查了 0 个文本文件') '同一提交作为基准时允许空差异'
$changed = Join-Path $fixture 'src/已提交 改动.cs'
Save-Bytes $changed ($utf8.GetBytes("namespace Fixture;`r`n"))
Save-Bytes $clean ($utf8.GetBytes("namespace Fixture;  `n"))
Commit-Fixture 'bad formatting'

$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 0 -and $result.Output -match '检查了 0 个文本文件') '干净工作区的默认检查仍不扫描已提交改动'

$attributes = Join-Path $fixture '.gitattributes'
Save-Bytes $attributes ($utf8.GetBytes("*.cs -whitespace`n"))
Save-Bytes $changed ($utf8.GetBytes("namespace Fixture;`n"))
Save-Bytes $clean ($utf8.GetBytes("namespace Fixture;`n"))
$result = Run-Script $diffChecker $range
Check ($result.ExitCode -eq 1 -and $result.Output -match '已提交 改动\.cs 使用了 CRLF') '提交中的 CRLF 不被工作区修正掩盖，中文路径可定位'
Check ($result.Output -match 'src/Clean\.cs:1: trailing whitespace') '提交范围使用提交里的空白规则，工作区改动不能关闭检查'

Remove-Item -LiteralPath $attributes
Remove-Item -LiteralPath $clean
Commit-Fixture 'clean formatting and remove an old file'
Save-Bytes $changed ($utf8.GetBytes("namespace Fixture;`r`n"))
$result = Run-Script $diffChecker $range
Check ($result.ExitCode -eq 0 -and $result.Output -match '检查了 1 个文本文件（1 个变更路径）') '范围检查排除已删除文件，且不受工作区 CRLF 影响'
$result = Run-Script $diffChecker @('-Repo', $fixture)
Check ($result.ExitCode -eq 1 -and $result.Output -match '使用了 CRLF') '默认检查仍能发现工作区 CRLF'

$result = Run-Script $diffChecker @('-Repo', $fixture, '-Base', 'missing-fixture-ref')
Check ($result.ExitCode -ne 0 -and $result.Output -match '找不到提交') '无效基准明确失败'
$result = Run-Script $diffChecker ($range + @('-All'))
Check ($result.ExitCode -ne 0 -and $result.Output -match '不能和 -All 或 -Paths 一起使用') '基准与工作区选项不能混用'

# check-diff 为读 git 路径把控制台输出代码页改成 UTF-8，退出前须还原。原先只在正常结束时还原，出错退出
# （如基准不存在）把 65001 留在控制台：之后在同一控制台启动的脚本都按 UTF-8 解码，chcp 却仍报 936。
foreach ($case in @(
    @{ Name = '通过'; Arguments = $range; ExitCode = 0 },
    @{ Name = '报出问题'; Arguments = @('-Repo', $fixture); ExitCode = 1 },
    @{ Name = '因基准不存在出错'; Arguments = @('-Repo', $fixture, '-Base', 'missing-fixture-ref'); ExitCode = 1 }
)) {
    $result = Run-Script $diffChecker $case.Arguments $gbk -ReadCodePage
    Check ($result.ExitCode -eq $case.ExitCode -and $result.CodePage -eq 936) "check-diff 在 936 控制台下$($case.Name)后还原输出代码页"
}

# ---- check-duplication ------------------------------------------------------------------------
$dupDirectory = Join-Path $root 'dup'
$null = New-Item -ItemType Directory -Path $dupDirectory

function Save-Report([string]$File, [int]$Clones, [double]$Percentage) {
    $json = @{
        duplicates = @()
        statistics = @{
            formats = @{}
            total = @{ clones = $Clones; duplicatedLines = 10; duplicatedTokens = 100; lines = 1000; percentage = $Percentage; sources = 10; tokens = 1000 }
        }
    } | ConvertTo-Json -Depth 6
    [IO.File]::WriteAllText($File, $json, $utf8)
}

$within = Join-Path $dupDirectory 'within.json'
Save-Report $within 10 0.5
$result = Run-Script $dupChecker @('-ExistingReport', $within)
Check ($result.ExitCode -eq 0) 'check-duplication 接受预算内的报告'
Check ($result.Output -match '0\.50%') 'check-duplication 打印实际百分比'

$overPercent = Join-Path $dupDirectory 'over-percent.json'
Save-Report $overPercent 10 2.5
$result = Run-Script $dupChecker @('-ExistingReport', $overPercent)
Check ($result.ExitCode -eq 1) 'check-duplication 拒绝超重复率'
Check ($result.Output -match '超出重复率预算') 'check-duplication 说明超预算项'

$overClones = Join-Path $dupDirectory 'over-clones.json'
Save-Report $overClones 120 0.2
$result = Run-Script $dupChecker @('-ExistingReport', $overClones)
Check ($result.ExitCode -eq 1) 'check-duplication 拒绝超克隆段数'

$missing = Join-Path $dupDirectory 'missing.json'
$result = Run-Script $dupChecker @('-ExistingReport', $missing)
Check ($result.ExitCode -ne 0) 'check-duplication 拒绝不存在的报告'

# ---- check-docs.py & policy / support / review doc guards -------------------------------------
$savedPreference = $ErrorActionPreference
$savedEncoding = [Console]::OutputEncoding
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
try {
    $docOutput = @(& py (Join-Path $PSScriptRoot 'check-docs.py') --self-test 2>&1)
    $docExit = $LASTEXITCODE
    $agentDocOutput = @(& py (Join-Path $PSScriptRoot 'check-agent-docs.py') --self-test 2>&1)
    $agentDocExit = $LASTEXITCODE
    $policyOutput = @(& py (Join-Path $PSScriptRoot 'check-main-tree-policy.py') --self-test 2>&1)
    $policyExit = $LASTEXITCODE
    $pyGuardOutput = @(& py -m unittest `
        (Join-Path $repo 'tests/test_review_docs.py') `
        (Join-Path $repo 'tests/test_server_support_docs.py') `
        (Join-Path $repo 'tests/test_report_credentials.py') `
        (Join-Path $repo 'tests/test_progress_archive.py') 2>&1)
    $pyGuardExit = $LASTEXITCODE
} finally {
    [Console]::OutputEncoding = $savedEncoding
    $ErrorActionPreference = $savedPreference
}
Check ($docExit -eq 0) 'check-docs 自测通过：有效链接、外部链接、代码块与坏链接'
Write-Output ($docOutput | Out-String)
Check ($agentDocExit -eq 0) 'check-agent-docs 自测通过'
Write-Output ($agentDocOutput | Out-String)
Check ($policyExit -eq 0 -and ($policyOutput | Out-String) -match 'rejected negative fixtures') 'check-main-tree-policy 自测通过：分层规则、薄路由与反例拒绝'
Write-Output ($policyOutput | Out-String)
Check ($pyGuardExit -eq 0) '支持说明、审查基线与凭据扫描的 Python 离线单测全部通过'
Write-Output ($pyGuardOutput | Out-String)

# ---- check-doc-commands.ps1 -------------------------------------------------------------------
$commandChecker = Join-Path $PSScriptRoot 'check-doc-commands.ps1'
$commandFixture = Join-Path $root 'commands'
$null = New-Item -ItemType Directory -Path $commandFixture
$commandDoc = Join-Path $commandFixture 'commands.md'
$sentinel = Join-Path $commandFixture 'must-not-exist.txt'
$example = @'
# Commands

```powershell
& "$HOME/.dotnet/dotnet.exe" build ./fixture.csproj `
  -c Release --no-restore
[IO.File]::WriteAllText('__SENTINEL__', 'must not execute')
throw 'must not execute'
```

~~~pwsh
Write-Output '中文'
~~~

````text
```powershell
"$HOME/.dotnet/dotnet.exe" build
```
````

```powershell-example
if (
```
'@
[IO.File]::WriteAllText($commandDoc, $example.Replace('__SENTINEL__', $sentinel.Replace("'", "''")) + "`n", $utf8Bom)
$result = Run-Script $commandChecker @('-Path', $commandDoc)
Check ($result.ExitCode -eq 0) '文档命令接受 BOM、中文、续行、powershell 与 pwsh，只解析完整示例'
Check ($result.Output -match '2 个 PowerShell/pwsh 代码块') '文档命令跳过其他语言、外层文本中的嵌套示例与标明不完整的片段'
Check (-not (Test-Path -LiteralPath $sentinel)) '文档命令不执行写文件、throw 或构建示例'

$invalid = "# Commands`n`n" + '```powershell' + "`n" + '"$HOME/.dotnet/dotnet.exe" build ./fixture.csproj' + "`n" + '```' + "`n"
[IO.File]::WriteAllText($commandDoc, $invalid, $utf8)
$result = Run-Script $commandChecker @('-Path', $commandDoc)
Check ($result.ExitCode -eq 1) '文档命令拒绝缺少调用运算符的可执行路径'
Check ($result.Output -match 'commands.md:4: UnexpectedToken' -and $result.Output -notmatch 'fixture\.csproj') '文档命令错误定位到原文档行号且不回显命令内容'

$incomplete = '~~~pwsh' + "`nWrite-Output 'fixture'`n"
[IO.File]::WriteAllText($commandDoc, $incomplete, $utf8)
$result = Run-Script $commandChecker @('-Path', $commandDoc)
Check ($result.ExitCode -eq 1) '文档命令拒绝未闭合的 PowerShell 代码块'

$missingCommandDoc = Join-Path $commandFixture 'missing.md'
$result = Run-Script $commandChecker @('-Path', $missingCommandDoc)
Check ($result.ExitCode -ne 0) '文档命令拒绝不存在的输入文件'

# 不带 -Path 时靠 git ls-files 枚举文档。Windows PowerShell 5.1 按 [Console]::OutputEncoding 解码原生命令输出，
# GBK（936）控制台曾把 UTF-8 中文路径解坏，Resolve-Path 找不到文件；quality.ps1 先设了 UTF-8，单独运行才暴露。
$defaultFixture = Join-Path $root 'commands-default'
$null = New-Item -ItemType Directory -Path $defaultFixture
& git -C $defaultFixture init --quiet
if ($LASTEXITCODE -ne 0) { throw '无法创建文档命令夹具仓库。' }
& git -C $defaultFixture config core.autocrlf false
Save-Bytes (Join-Path $defaultFixture '中文目录/已跟踪说明.md') ($utf8.GetBytes("# 中文`n`n" + '```powershell' + "`nWrite-Output '中文'`n" + '```' + "`n"))
& git -C $defaultFixture add --all
if ($LASTEXITCODE -ne 0) { throw '无法暂存文档命令夹具。' }
$result = Run-Script $commandChecker @('-Repo', $defaultFixture) $gbk
Check ($result.ExitCode -eq 0 -and $result.Output -match '：1 个文档，1 个 PowerShell/pwsh 代码块，0 个问题') '文档命令默认模式在 936 控制台下读到中文路径的已跟踪文档'

Save-Bytes (Join-Path $defaultFixture '中文目录/未跟踪坏命令.md') ($utf8.GetBytes($invalid))
$result = Run-Script $commandChecker @('-Repo', $defaultFixture) $gbk
Check ($result.ExitCode -eq 1 -and $result.Output -match '：2 个文档，2 个 PowerShell/pwsh 代码块，1 个问题' -and
    $result.Output -match '中文目录[\\/]未跟踪坏命令\.md:4: UnexpectedToken') '文档命令默认模式在 936 控制台下按中文路径报出未跟踪文档的错误行'

Remove-Item -LiteralPath (Join-Path $defaultFixture '中文目录/未跟踪坏命令.md')
Save-Bytes (Join-Path $defaultFixture '中文目录/待删文档.md') ($utf8.GetBytes("# 待删`n"))
& git -C $defaultFixture add --all
if ($LASTEXITCODE -ne 0) { throw '无法暂存待删文档夹具。' }
Remove-Item -LiteralPath (Join-Path $defaultFixture '中文目录/待删文档.md')
$result = Run-Script $commandChecker @('-Repo', $defaultFixture) $gbk
Check ($result.ExitCode -eq 0 -and $result.Output -match '：1 个文档，1 个 PowerShell/pwsh 代码块，0 个问题') '文档命令默认模式跳过工作区已删除但尚未暂存的已跟踪文档'

Write-Output ''
Write-Output ''
Write-Output "共 $passed 项，全部通过。"
exit 0
