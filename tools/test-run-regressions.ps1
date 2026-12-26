[CmdletBinding()]
param([string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'regression-output.ps1')
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root ('artifacts/regression-runner-tests/' + [IO.Path]::GetRandomFileName()) }
$output = New-RegressionOutput $root $OutputDirectory
$fixture = Join-Path $output 'test repo'
[IO.Directory]::CreateDirectory((Join-Path $fixture 'tools')) | Out-Null
[IO.Directory]::CreateDirectory((Join-Path $fixture 'packages')) | Out-Null
$utf8 = [Text.UTF8Encoding]::new($false)
function Write-Fixture([string]$Relative, [string]$Text) {
    $path = Join-Path $fixture $Relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    $encoding = if ($path.EndsWith('.ps1')) { [Text.UTF8Encoding]::new($true) } else { $utf8 }
    [IO.File]::WriteAllText($path, $Text, $encoding)
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'run-regressions.ps1') -Destination (Join-Path $fixture 'tools/run-regressions.ps1')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'regression-output.ps1') -Destination (Join-Path $fixture 'tools')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Destination (Join-Path $fixture 'tools')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'regression-suites.json') -Destination (Join-Path $fixture 'tools/regression-suites.json')
Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination (Join-Path $fixture 'global.json')
# External suites run their own wrapper; this anonymous stand-in proves the runner forwards the
# required prerequisites without touching Node, Playwright or a real browser.
Write-Fixture 'tests/Momoka.ServerSettingsTabs.Tests/Run-Fixture.ps1' @'
param([string]$Dotnet, [string]$Node, [string]$NodeModules, [string]$Browser, [string]$OutputRoot, [string]$EmbyManager)
if (-not $Dotnet -or -not $Node -or -not $NodeModules -or -not $Browser -or -not $OutputRoot) { throw 'external prerequisites were not forwarded' }
Write-Output '共 2 项，通过 2，失败 0，跳过 0'
'@
$fakeNode = Join-Path $fixture 'fake-node.exe'
$fakeBrowser = Join-Path $fixture 'fake-browser.exe'
[IO.File]::WriteAllText($fakeNode, '', $utf8)
[IO.File]::WriteAllText($fakeBrowser, '', $utf8)
$manifest = [IO.File]::ReadAllText((Join-Path $fixture 'tools/regression-suites.json')) | ConvertFrom-Json
foreach ($entry in $manifest.suites) {
    Write-Fixture $entry.project '<Project />'
    Write-Fixture $entry.readme 'Anonymous runner fixture. No production code is executed.'
    if ($entry.mode -eq 'wrapper') { Write-Fixture $entry.wrapper 'throw "Wrapper must not run in this fixture."' }
}
Write-Fixture $manifest.shellProject '<Project />'
Write-Fixture $manifest.shellAssembly 'Anonymous placeholder; never loaded.'
$fake = @'
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$root = $PSScriptRoot
$command = if ($args.Count) { [string]$args[0] } else { '' }
[IO.File]::AppendAllText((Join-Path $root 'calls.log'), ((ConvertTo-Json -InputObject @($args) -Compress) + "`n"))
if ($command -eq '--version') {
    $override = Join-Path $root 'sdk-version.txt'
    if (Test-Path -LiteralPath $override -PathType Leaf) { Get-Content -LiteralPath $override -Raw }
    else { (Get-Content (Join-Path $root 'global.json') -Raw -Encoding UTF8 | ConvertFrom-Json).sdk.version }
    exit 0
}
$mode = [IO.File]::ReadAllText((Join-Path $root 'mode.txt'))
if ($mode -eq $command + '-fail') { Write-Output ('synthetic ' + $command + ' failure'); exit 17 }
if ($command -eq 'build') {
    if ($mode -eq 'warning') { Write-Output '1 个警告' } else { Write-Output '0 个警告' }
    Write-Output '0 个错误'
}
if ($command -eq 'run') {
    if ($mode -like 'fixtures-*') {
        $batch = [IO.Path]::GetFullPath($args[-1])
        if ($mode -eq 'fixtures-blocked') {
            [IO.File]::WriteAllText($batch, 'keep')
            Write-Output 'TOTAL 2; PASS 2; FAIL 0; SKIP 0'
            exit 0
        }
        $names = @('0029e22e0d2f4e4ead8ccd525428adfc')
        if ($args[2] -like '*AtomicFileWriteTests.csproj') {
            if ($args[-2] -ne '--evidence-directory') { throw '原子写入必须显式指定本轮证据目录。' }
            [IO.Directory]::CreateDirectory($batch) | Out-Null
            [IO.File]::WriteAllText((Join-Path $batch 'result.json'), '{}')
            $names = @('anonymous-fixtures', 'd', 'n')
        } elseif ($args[2] -like '*DanmakuPerformanceTests.csproj') {
            [IO.Directory]::CreateDirectory($batch) | Out-Null
            [IO.File]::WriteAllText((Join-Path $batch 'cache-measurements.json'), '{}')
            $names += @(('cache-' + $names[0]), 'handoff-success', 'motion-probe-success')
        }
        foreach ($name in $names) {
            $target = Join-Path $batch $name
            [IO.Directory]::CreateDirectory($target) | Out-Null
            [IO.File]::WriteAllText((Join-Path $target 'sample.bin'), 'anonymous')
        }
        if ($mode -eq 'fixtures-failed') { exit 17 }
        if ($mode -eq 'fixtures-skip') { Write-Output 'TOTAL 2; PASS 1; FAIL 0; SKIP 1'; exit 0 }
    }
    if ($mode -in @('stderr-ok', 'stderr-fail')) { [Console]::Error.WriteLine('synthetic expected native stderr') }
    if ($mode -eq 'stderr-fail') { exit 17 }
    if ($mode -eq 'skip') { Write-Output '共 2 项，通过 1，失败 0，跳过 1'; exit 0 }
    switch ($mode) {
        'empty-summary' { Write-Output '共 0 项，通过 0，失败 0，跳过 0'; exit 0 }
        'mismatched-summary' { Write-Output '共 3 项，通过 1，失败 0，跳过 0'; exit 0 }
        'earlier-summary-skip' {
            Write-Output 'TOTAL 2; PASS 1; FAIL 0; SKIP 1'
            Write-Output 'TOTAL 2; PASS 2; FAIL 0; SKIP 0'
            exit 0
        }
        'missing-summary' { Write-Output 'Anonymous run ended without case evidence.'; exit 0 }
        'invalid-summary' { Write-Output 'TOTAL 4294967296; PASS 4294967296; FAIL 0; SKIP 0'; exit 0 }
        'english-summary' { Write-Output 'TOTAL 2; PASS 2; FAIL 0; SKIP 0'; exit 0 }
        'english-without-total' { Write-Output '2 passed, 0 failed, 0 skipped'; exit 0 }
        'atomic-summary' {
            Write-Output '{"complete":true,"productPassed":2,"productFailed":0,"productRequired":2,"productNotExecuted":0,"controlsRequired":1,"controlsNotExecuted":0,"controlsPassed":1,"controlsFailed":0,"skipped":0,"finishedAt":"fixture"}'
            exit 0
        }
        'invalid-atomic-summary' {
            Write-Output '{"complete":true,"productPassed":2,"productFailed":-1,"productRequired":2,"productNotExecuted":0,"controlsRequired":1,"controlsNotExecuted":0,"controlsPassed":1,"controlsFailed":1,"skipped":0,"finishedAt":"fixture"}'
            exit 0
        }
    }
    Write-Output '共 2 项，通过 2，失败 0，跳过 0'
}
exit 0
'@
[IO.File]::WriteAllText((Join-Path $fixture 'fake-dotnet.ps1'), $fake.Replace("`r`n", "`n") + "`n", [Text.UTF8Encoding]::new($true))
& git -C $fixture init --quiet
if ($LASTEXITCODE -ne 0) { throw '匿名 Git 夹具初始化失败。' }
$hostExe = (Get-Process -Id $PID).Path
$runner = Join-Path $fixture 'tools/run-regressions.ps1'
$fakeDotnet = Join-Path $fixture 'fake-dotnet.ps1'
$suite = 'Momoka.SettingsSearchNavigationTests'
$cases = [Collections.Generic.List[object]]::new()

function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Invoke-Case([string]$Name, [string]$Mode, [string[]]$Selection, [int]$ExpectedExit, [string[]]$ExpectedCommands,
    [string]$ExpectedSummaryError = '') {
    Write-Fixture 'mode.txt' $Mode
    Write-Fixture 'calls.log' ''
    $evidence = Join-Path $fixture "artifacts/$Name"
    $log = Join-Path $output "$Name.log"
    $savedPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $hostExe -NoProfile -ExecutionPolicy Bypass -File $runner @Selection -Dotnet $fakeDotnet -Packages (Join-Path $fixture 'packages') -OutputDirectory $evidence *> $log
        $exitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $savedPreference }
    Check ($exitCode -eq $ExpectedExit) "$Name 退出码 $exitCode，期望 $ExpectedExit；$log"
    $commands = @(Get-Content -LiteralPath (Join-Path $fixture 'calls.log') -Encoding UTF8 | Where-Object { $_ } | ForEach-Object {
        $values = @((ConvertFrom-Json -InputObject $_)); [string]$values[0]
    })
    Check (($commands -join ',') -eq ($ExpectedCommands -join ',')) "$Name 调用顺序错误：$($commands -join ',')"
    $report = if (Test-Path -LiteralPath (Join-Path $evidence 'summary.json')) {
        Get-Content -LiteralPath (Join-Path $evidence 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    } else { $null }
    if ($Mode -eq 'skip') { Check ($report.suites[0].counts.skipped -eq 1 -and $report.suites[0].status -eq 'incomplete') '用例 skip 未记录为不完整。' }
    if ($ExpectedSummaryError) {
        Check ($report.suites[0].phase -eq 'run' -and $report.suites[0].status -eq 'incomplete' -and
            $report.suites[0].error.Contains($ExpectedSummaryError)) "$Name 未报告实际汇总缺陷。"
    }
    if ($Mode -in @('english-summary', 'english-without-total', 'atomic-summary')) {
        $counts = $report.suites[0].counts
        Check ($report.suites[0].status -eq 'passed' -and $counts.passed -eq 2 -and
            $counts.failed -eq 0 -and $counts.skipped -eq 0) "$Name 未保留完整的通过数。"
        if ($Mode -eq 'atomic-summary') {
            Check ($counts.total -eq 3 -and $counts.controlsPassed -eq 1) '原子写入专项的对照组和生产组未分别计数。'
        } else {
            Check ($counts.total -eq 2) "$Name 未记录正确总数。"
        }
    }
    if ($Mode -eq 'build-fail') { Check ($report.suites[0].phase -eq 'build' -and $report.suites[0].status -eq 'failed') '编译失败阶段未记录。' }
    if ($Name -eq 'external-deferred') { Check ($report.suites[0].status -eq 'deferred') '外部依赖未记 deferred。' }
    if ($Name -eq 'external-included') { Check ($report.suites[0].status -eq 'passed') '外部专项实际运行未记通过。' }
    if ($Name -like 'native-stderr-*') {
        $runText = [IO.File]::ReadAllText((Join-Path $evidence "$suite/run.log"))
        Check ($runText.Contains('synthetic expected native stderr')) '原生 stderr 证据丢失。'
        if ($Mode -eq 'stderr-ok') {
            Check ($report.suites[0].status -eq 'passed' -and $report.suites[0].counts.passed -eq 2 -and
                $report.suites[0].counts.failed -eq 0 -and $report.suites[0].counts.skipped -eq 0) 'stderr 成功未保留完整用例结论。'
        } else {
            Check ($report.suites[0].status -eq 'failed' -and $report.suites[0].phase -eq 'run' -and
                $report.suites[0].error.Contains('退出码 17')) 'stderr 失败未取得真实退出码17。'
        }
    }
    if ($Mode -eq 'fixtures-blocked') {
        Check ($report.suites[0].status -eq 'incomplete' -and $report.suites[0].phase -eq 'cleanup' -and
            $report.suites[0].error.Contains('普通目录')) '清理受阻必须记录原因并退出非零。'
        Check ([IO.File]::ReadAllText((Join-Path $evidence "$settings/fixtures")) -eq 'keep') '不应删除同名文件。'
        Check (Test-Path -LiteralPath (Join-Path $evidence "$settings/run.log")) '清理受阻时丢失运行日志。'
    } elseif ($Mode -like 'fixtures-*') {
        Assert-FixtureResults $evidence $report ($ExpectedExit -eq 0)
    }
    $cases.Add([pscustomobject]@{ name = $Name; exit = $exitCode; commands = $commands; passed = $true })
    Write-Output "通过 $Name"
}

$atomic = 'Momoka.AtomicFileWriteTests'
$settings = 'Momoka.SettingsPersistenceTests'
$danmaku = 'Momoka.DanmakuPerformanceTests'
function Assert-FixtureResults($Run, $Report, [bool]$Passed) {
    $atomicRun = $Report.suites[0].atomicOutput
    $dynamic = Join-Path $Run "$danmaku/dynamic"
    $id = '0029e22e0d2f4e4ead8ccd525428adfc'
    foreach ($path in @("$atomicRun/anonymous-fixtures", "$atomicRun/d", "$atomicRun/n", "$Run/$settings/fixtures", "$dynamic/$id", "$dynamic/cache-$id")) {
        if ($Passed) { Check (-not (Test-Path -LiteralPath $path)) "通过后仍残留临时目录 $path，请检查 Clear-PassedFixtures。" }
        else {
            $sample = if ($path -like '*/fixtures') { "$path/$id/sample.bin" } else { "$path/sample.bin" }
            Check (Test-Path -LiteralPath $sample) "失败或跳过时丢失现场 $path"
        }
    }
    foreach ($file in @("$atomicRun/result.json", "$dynamic/cache-measurements.json", "$dynamic/handoff-success/sample.bin",
        "$dynamic/motion-probe-success/sample.bin", "$Run/$settings/run.log", "$fixture/tests/$atomic/outputs/previous/anonymous-fixtures/keep.bin")) {
        Check (Test-Path -LiteralPath $file) "丢失报告或旧批次 $file"
    }
}
Write-Fixture "tests/$atomic/outputs/previous/anonymous-fixtures/keep.bin" 'previous'
foreach ($mode in 'fixtures-failed', 'fixtures-skip', 'fixtures-ok') {
    $code = if ($mode -eq 'fixtures-ok') { 0 } else { 1 }
    Invoke-Case $mode $mode @('-Suite', "$atomic,$settings,$danmaku") $code (@('--version') + @('restore','build','run') * 3)
}
foreach ($mode in 'fixtures-failed', 'fixtures-skip') {
    $run = Join-Path $fixture "artifacts/$mode"
    Assert-FixtureResults $run (Get-Content -LiteralPath "$run/summary.json" -Raw -Encoding UTF8 | ConvertFrom-Json) $false
}
Invoke-Case 'fixtures-blocked' 'fixtures-blocked' @('-Suite', $settings) 1 @('--version', 'restore', 'build', 'run')
Invoke-Case 'same-suite' 'ok' @('-Suite', "$suite,$($suite.ToLowerInvariant())") 0 @('--version', 'restore', 'build', 'run')
Invoke-Case 'list' 'ok' @('-List') 0 @()
Invoke-Case 'default-list' 'ok' @() 0 @()
Invoke-Case 'success' 'ok' @('-Suite', $suite) 0 @('--version', 'restore', 'build', 'run')
Write-Fixture 'sdk-version.txt' '10.0.500'
Invoke-Case 'sdk-rollforward' 'ok' @('-Suite', $suite) 0 @('--version', 'restore', 'build', 'run')
Write-Fixture 'sdk-version.txt' '10.0.300'
Invoke-Case 'sdk-older-patch' 'ok' @('-Suite', $suite) 1 @('--version')
Write-Fixture 'sdk-version.txt' '11.0.100'
Invoke-Case 'sdk-wrong-major' 'ok' @('-Suite', $suite) 1 @('--version')
Remove-Item -LiteralPath (Join-Path $fixture 'sdk-version.txt') -Force
Invoke-Case 'site-dialog-flow' 'ok' @('-Suite', 'Momoka.SiteDialogFlowTests') 0 @('--version', 'restore', 'build', 'run')
Invoke-Case 'exclude-suite' 'ok' @('-Suite', "$suite,Momoka.SiteDialogFlowTests", '-ExcludeSuite', 'Momoka.SiteDialogFlowTests') 0 @('--version', 'restore', 'build', 'run')
$excludeReport = Get-Content -LiteralPath (Join-Path $fixture 'artifacts/exclude-suite/summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Check (@($excludeReport.selected).Count -eq 1 -and @($excludeReport.selected)[0] -eq $suite) '排除后 selected 仍包含被排除专项。'
Check (@($excludeReport.excluded) -contains 'Momoka.SiteDialogFlowTests') '排除项没有写进 summary。'
Invoke-Case 'exclude-unknown' 'ok' @('-Suite', $suite, '-ExcludeSuite', 'Momoka.NoSuchTests') 1 @()
Invoke-Case 'exclude-all' 'ok' @('-Suite', $suite, '-ExcludeSuite', $suite) 1 @()
Invoke-Case 'exclude-with-list' 'ok' @('-List', '-ExcludeSuite', $suite) 1 @()
Invoke-Case 'architecture-current-products' 'ok' @('-Suite', 'Momoka.ArchitectureTests') 0 @('--version', 'restore', 'build', 'restore', 'build', 'run')
$architectureCalls = @(Get-Content -LiteralPath (Join-Path $fixture 'calls.log') -Encoding UTF8 | Where-Object { $_ })
Check ($architectureCalls[2].Contains('Momoka.Shell.csproj')) '架构专项必须先构建当前 Shell 及其 Core 引用。'
$architectureRun = ConvertFrom-Json -InputObject $architectureCalls[-1]
$expectedShell = [IO.Path]::GetFullPath((Join-Path $fixture $manifest.shellAssembly))
Check ($architectureRun[-2] -eq '--' -and $architectureRun[-1] -eq $expectedShell) '架构专项必须直接接收本次构建的 Shell DLL 路径。'
Invoke-Case 'restore-failure' 'restore-fail' @('-Suite', $suite) 1 @('--version', 'restore')
Invoke-Case 'build-failure' 'build-fail' @('-Suite', $suite) 1 @('--version', 'restore', 'build')
Invoke-Case 'build-warning' 'warning' @('-Suite', $suite) 1 @('--version', 'restore', 'build')
Invoke-Case 'run-failure' 'run-fail' @('-Suite', $suite) 1 @('--version', 'restore', 'build', 'run')
Invoke-Case 'case-skip' 'skip' @('-Suite', $suite) 1 @('--version', 'restore', 'build', 'run')
$runCommands = @('--version', 'restore', 'build', 'run')
Invoke-Case 'empty-summary' 'empty-summary' @('-Suite', $suite) 1 $runCommands '没有执行用例'
Invoke-Case 'mismatched-summary' 'mismatched-summary' @('-Suite', $suite) 1 $runCommands '用例计数与总数不符'
Invoke-Case 'missing-summary' 'missing-summary' @('-Suite', $suite) 1 $runCommands '缺少用例汇总'
Invoke-Case 'invalid-summary' 'invalid-summary' @('-Suite', $suite) 1 $runCommands '用例汇总格式无效'
Invoke-Case 'earlier-summary-skip' 'earlier-summary-skip' @('-Suite', $suite) 1 $runCommands '用例含失败或跳过'
Invoke-Case 'invalid-atomic-summary' 'invalid-atomic-summary' @('-Suite', $suite) 1 $runCommands '用例汇总格式无效'
foreach ($summaryMode in @('english-summary', 'english-without-total', 'atomic-summary')) {
    Invoke-Case $summaryMode $summaryMode @('-Suite', $suite) 0 $runCommands
}
$scriptDotnet = $fakeDotnet
$fakeDotnet = Join-Path $fixture 'native-dotnet.cmd'
[IO.File]::WriteAllText($fakeDotnet, '@echo off' + "`r`n" +
    '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0fake-dotnet.ps1" %*' + "`r`n" +
    'exit /b %ERRORLEVEL%' + "`r`n", [Text.Encoding]::ASCII)
try {
    Invoke-Case 'native-stderr-success' 'stderr-ok' @('-Suite', $suite) 0 @('--version', 'restore', 'build', 'run')
    Invoke-Case 'native-stderr-failure' 'stderr-fail' @('-Suite', $suite) 1 @('--version', 'restore', 'build', 'run')
} finally { $fakeDotnet = $scriptDotnet }
# Exercise the actual invocation function with no process exit code after an earlier successful call.
$invokeTokens = $null
$invokeErrors = $null
$invokeTree = [Management.Automation.Language.Parser]::ParseFile($runner, [ref]$invokeTokens, [ref]$invokeErrors)
$invokeFunction = $invokeTree.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-Logged' }, $true)
Check ($null -ne $invokeFunction -and $invokeErrors.Count -eq 0) '无法定位真实 Invoke-Logged。'
& {
    Invoke-Expression $invokeFunction.Extent.Text
    Write-Fixture 'no-exit.ps1' 'return'
    $global:LASTEXITCODE = 0
    $rejection = ''
    try { Invoke-Logged (Join-Path $fixture 'no-exit.ps1') @() (Join-Path $output 'missing-exit-code.log') }
    catch { $rejection = $_.Exception.Message }
    Check ($rejection.Contains('未取得进程退出码')) '未取得退出码时沿用了旧退出码0。'
}
$cases.Add([pscustomobject]@{ name = 'missing-exit-code'; passed = $true })
Invoke-Case 'unknown' 'ok' @('-Suite', 'Momoka.DoesNotExist') 1 @()
Invoke-Case 'external-deferred' 'ok' @('-Suite', 'Momoka.ServerSettingsTabs.Tests') 1 @('--version')
Invoke-Case 'external-included' 'ok' @('-Suite', 'Momoka.ServerSettingsTabs.Tests', '-IncludeExternal',
    '-ExternalNode', $fakeNode, '-ExternalNodeModules', (Join-Path $fixture 'packages'), '-ExternalBrowser', $fakeBrowser) 0 @('--version')
Invoke-Case 'wrapper-failure' 'ok' @('-Suite', 'Momoka.DetailDeleteCommandTests') 1 @('--version')
$deleteSource = [IO.File]::ReadAllText((Join-Path $root 'tests/Momoka.DetailDeleteCommandTests/Run-Fixture.ps1')).TrimStart([char]0xFEFF)
$deleteBoundary = '$commands = [Collections.Generic.List[string]]::new()'
$deleteEnd = $deleteSource.IndexOf($deleteBoundary, [StringComparison]::Ordinal)
Check ($deleteEnd -gt 0 -and $deleteSource.IndexOf($deleteBoundary, $deleteEnd + $deleteBoundary.Length, [StringComparison]::Ordinal) -lt 0) 'Delete 预检提取边界缺失或不唯一。'
$wrapper = @'
[IO.File]::WriteAllText((Join-Path $root 'delete-output.txt'), $evidence)
Write-Output '共 2 项，通过 2，失败 0，跳过 0'
'@
Write-Fixture 'tests/Momoka.DetailDeleteCommandTests/Run-Fixture.ps1' ($deleteSource.Substring(0, $deleteEnd) + $wrapper)
Invoke-Case 'wrapper-success' 'ok' @('-Suite', 'Momoka.DetailDeleteCommandTests') 0 @('--version')
Check ([IO.File]::ReadAllText((Join-Path $fixture 'delete-output.txt')) -eq [IO.Path]::GetFullPath((Join-Path $fixture 'artifacts/wrapper-success/Momoka.DetailDeleteCommandTests/delete'))) 'Delete 未采用原允许范围内的统一证据目录。'

# Execute the actual caller wrapper's complete path preflight, with only the build/run tail inert.
# The previous manifest supplied artifacts/regressions/... and this unchanged guard rejects it.
$callerSource = [IO.File]::ReadAllText((Join-Path $root 'tests/Momoka.NaturalContinuationCallerTests/Run-Caller.ps1')).TrimStart([char]0xFEFF)
$callerBoundary = '$utf8 = [Text.UTF8Encoding]::new($false)'
$callerEnd = $callerSource.IndexOf($callerBoundary, [StringComparison]::Ordinal)
Check ($callerEnd -gt 0 -and $callerSource.IndexOf($callerBoundary, $callerEnd + $callerBoundary.Length, [StringComparison]::Ordinal) -lt 0) 'Caller 预检提取边界缺失或不唯一。'
$callerTail = @'
[IO.File]::WriteAllText((Join-Path $root 'caller-output.txt'), $output)
Write-Output ('Caller evidence: ' + $output)
'@
Write-Fixture 'tests/Momoka.NaturalContinuationCallerTests/Run-Caller.ps1' ($callerSource.Substring(0, $callerEnd) + $callerTail)
Invoke-Case 'caller-output-preflight' 'ok' @('-Suite', 'Momoka.NaturalContinuationCallerTests') 0 @('--version')
$callerOutput = [IO.File]::ReadAllText((Join-Path $fixture 'caller-output.txt'))
$callerReport = Get-Content -LiteralPath (Join-Path $fixture 'artifacts/caller-output-preflight/summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Check ($callerReport.suites[0].status -eq 'passed' -and $null -eq $callerReport.suites[0].counts) '自管证据的 wrapper 通过时可以保留空计数。'
Check ($callerOutput.StartsWith((Join-Path $fixture 'artifacts/r046-caller') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -and
    (Test-Path -LiteralPath $callerOutput -PathType Container)) 'Caller 未采用原允许目录内的实际新输出。'

# -File transports scalar CLI values; use a separate script to exercise PowerShell's actual array
# binding, including a valid selection followed by an invalid one before any SDK call.
$arrayDriver = @'
param([string]$Name, [string]$Kind)
$root = $PSScriptRoot
$selected = if ($Kind -eq 'unknown') { @('Momoka.SettingsSearchNavigationTests', 'Momoka.DoesNotExist') }
    else { @('Momoka.HomeOrderProbeTests', 'Momoka.SettingsLifetimeTests') }
& (Join-Path $root 'tools/run-regressions.ps1') -Suite $selected -Dotnet (Join-Path $root 'fake-dotnet.ps1') -Packages (Join-Path $root 'packages') -OutputDirectory (Join-Path $root "artifacts/$Name")
exit $LASTEXITCODE
'@
Write-Fixture 'array-driver.ps1' $arrayDriver
foreach ($kind in @('unknown', 'shell')) {
    Write-Fixture 'calls.log' ''
    Write-Fixture 'mode.txt' 'ok'
    $name = "array-$kind"
    $savedPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $hostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $fixture 'array-driver.ps1') -Name $name -Kind $kind *> (Join-Path $output "$name.log")
        $exitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $savedPreference }
    $calls = @(Get-Content -LiteralPath (Join-Path $fixture 'calls.log') -Encoding UTF8 | Where-Object { $_ })
    if ($kind -eq 'unknown') { Check ($exitCode -eq 1 -and $calls.Count -eq 0) '混合未知选择开始了部分执行。' }
    else {
        Check ($exitCode -eq 0) '多 Shell 专项调度失败。'
        $shellBuilds = @($calls | ForEach-Object { ,@((ConvertFrom-Json -InputObject $_)) } | Where-Object { $_[0] -eq 'build' -and $_[1] -like '*Momoka.Shell.csproj' })
        Check ($shellBuilds.Count -eq 1) '同次两个 Shell 专项没有共享当前成功构建。'
        $report = Get-Content -LiteralPath (Join-Path $fixture "artifacts/$name/summary.json") -Raw -Encoding UTF8 | ConvertFrom-Json
        Check (@($report.suites).Count -eq 2) '多选专项报告不完整。'
    }
    $cases.Add([pscustomobject]@{ name = $name; exit = $exitCode; passed = $true })
    Write-Output "通过 $name"
}

Write-Fixture 'tests/Momoka.NewUnregistered/Momoka.NewUnregistered.csproj' '<Project />'
Invoke-Case 'manifest-incomplete' 'ok' @('-Suite', $suite) 1 @()
# Unlike the anonymous tree above, this checks the real repository project inventory.
& $hostExe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'run-regressions.ps1') -List *> (Join-Path $output 'actual-manifest.log')
Check ($LASTEXITCODE -eq 0) '实际仓库的顶层测试项目必须全部登记。'
$cases.Add([pscustomobject]@{ name = 'actual-manifest-complete'; exit = 0; passed = $true })
foreach ($file in 'CLAUDE.md', 'tools/README.Regressions.md', 'docs/开发与验证.md') {
    Check ([bool](Select-String -LiteralPath (Join-Path $root $file) -Encoding UTF8 -Pattern '匿名目录.*test-run-regressions\.ps1')) "请在 $file 标明匿名目录清理的验证入口 test-run-regressions.ps1。"
}
Check ([bool](Select-String -LiteralPath (Join-Path $root '.github/workflows/windows-ci.yml') -Pattern '^\s+run: \.\\tools\\test-run-regressions\.ps1\s*$')) 'Windows CI 须运行 tools/test-run-regressions.ps1。'
$cases.Add([pscustomobject]@{ name = 'runner-policy-entrypoints'; passed = $true })
Remove-RegressionFixture $output $fixture
Check (-not (Test-Path -LiteralPath $fixture)) '入口自测成功后仍残留匿名仓库。'
$cases.Add([pscustomobject]@{ name = 'runner-fixture-cleanup'; passed = $true })
[IO.File]::WriteAllText((Join-Path $output 'results.json'), ($cases.ToArray() | ConvertTo-Json -Depth 5) + "`n", $utf8)
Write-Output "共 $($cases.Count) 项，通过 $($cases.Count)，失败 0，跳过 0。匿名脚本边界，不执行 .NET 或生产测试；证据 $output"
