#requires -Version 5.1
[CmdletBinding()]
param()

# 走客机脚本入口。仅模拟系统、显示器和门禁进程，绝不调用真实桌面或 Hyper-V。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'regression-output.ps1')
$repo = Split-Path $PSScriptRoot -Parent
$batch = New-RegressionOutput $repo (Join-Path $repo ('artifacts/vm-guest-tests/' + [guid]::NewGuid().ToString('N')))
$fixtures = New-RegressionOutput $repo (Join-Path $batch 'fixtures')
$runner = Join-Path $PSScriptRoot 'probe-vm-guest.ps1'
$cases = [Collections.Generic.List[object]]::new()
$machineId = [guid]::NewGuid()
$canary = 'guest-private-' + [guid]::NewGuid().ToString('N')
Write-Output "客机调度模拟证据 $batch"

# 另验内嵌适配器可由当前 PowerShell 编译，不装载真实桌面类型。
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($runner, [ref]$null, [ref]$errors)
if ($errors) { throw '客机执行器解析失败。' }
$source = $ast.Find({ param($node)
    $node -is [Management.Automation.Language.StringConstantExpressionAst] -and $node.Value.StartsWith('using System;')
}, $true).Value
Add-Type -TypeDefinition $source.Replace('MomokaGuestDisplay', 'CompileGuest' + [guid]::NewGuid().ToString('N'))

function Get-CimInstance($ClassName, $Property) {
    if ($ClassName -ne 'Win32_ComputerSystem') { throw 'unexpected-query' }
    $model = if ($caseName -eq 'host') { 'Physical' } else { 'Virtual Machine' }
    [pscustomobject]@{ Manufacturer = 'Microsoft Corporation'; Model = $model; HypervisorPresent = $true }
}
function Get-ItemProperty($LiteralPath) {
    if ($LiteralPath -ne 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters') { throw 'unexpected-key' }
    if ($caseName -eq 'missing-kvp') { throw $canary }
    $id = if ($caseName -eq 'wrong-vm') { [guid]::NewGuid() } else { $machineId }
    [pscustomobject]@{ VirtualMachineId = $id }
}
function Get-Process($Name) {
    if ($Name -ne 'Momoka') { throw 'unexpected-process' }
    if ($caseName -eq 'busy') { [pscustomobject]@{ Id = 123 } }
}
function Read-SimulatedDesktop {
    $view = [ordered]@{ interactive = $true; session = 1; console = 1; remote = 0; unlocked = $true
        monitors = 1; width = 1920; height = 1080; dpi = 96 }
    switch ($caseName) {
        'session-zero' { $view.session = 0 }
        'disconnected' { $view.console = 2 }
        'rdp' { $view.remote = 1 }
        'non-interactive' { $view.interactive = $false }
        'locked' { $view.unlocked = $false }
        'multi-display' { $view.monitors = 2 }
        'wrong-dpi' { $view.dpi = 144 }
        'wrong-size' { $view.height = 768 }
        'late-lock' { $view.unlocked = -not $sim.ran }
    }
    [pscustomobject]$view
}
function Start-SimulatedDisplay {
    if ($sim.held) { throw 'duplicate-request' }
    $sim.held = $true
    $sim.calls++
    return $sim.display
}
function Resume-SimulatedMonitor {
    if (-not $sim.held -or $sim.display -ne 0) { throw 'unexpected-wake' }
    $sim.wakes++
    return $caseName -ne 'wake-denied'
}
function Request-SimulatedDisplay {
    if (-not $sim.held) { throw 'unexpected-display' }
    if ($caseName -ne 'stay-off') { $sim.display = 1 }
    return $sim.display
}
function Read-SimulatedDisplay { return $sim.display }
function Stop-SimulatedDisplay {
    if (-not $sim.held) { throw 'unexpected-release' }
    $sim.held = $false
    return $caseName -ne 'release-failure'
}
function Get-SimulatedAppMode { return $sim.theme }
function Set-SimulatedAppMode($Value) {
    if ($caseName -eq 'theme-refused' -and $Value -eq 0) { throw 'theme-refused' }
    $sim.changes++
    $sim.theme = $Value
}
function Test-SimulatedDark { return $sim.theme -eq 0 }

$fakeGate = @'
[CmdletBinding()]
param([string]$Exe, [switch]$SingleScreen, [switch]$CopyScreenshots, [switch]$NoCoalesce, [switch]$Strict,
    [string]$ArchiveDirectory, [string]$Profile, [string[]]$Section, [int]$WaitSeconds)
$kit = Split-Path $PSScriptRoot -Parent
$sim.ran = $true
if (-not $sim.held -or $sim.display -ne 1 -or $env:MOMOKA_VM_GUEST_ID -cne $machineId.ToString('D') -or
    -not $SingleScreen -or -not $CopyScreenshots -or -not $Strict -or -not $NoCoalesce -or
    $Exe -ne "$kit\artifacts\probe-publish\win-x64\Momoka.exe" -or $ArchiveDirectory -ne "$kit\artifacts\probes\guest" -or
    (Get-Location).Path -ne $kit -or $WaitSeconds -ne $expectedWait) { throw 'mock-options' }
if ($target -eq 'all') {
    if ($Profile -cne 'all' -or $Section) { throw 'mock-profile' }
} elseif ($Profile -or ($Section -join ',') -cne $target) { throw 'mock-section' }
if ($needsDark -and $sim.theme -ne 0) { throw 'expected-dark' }
if ($caseName -eq 'off-during') { $sim.display = 0 }
if ($caseName -eq 'gate-throw') { throw $canary }
if ($caseName -eq 'gate-error') { Write-Error $canary -ErrorAction Continue; exit 2 }
if ($caseName -eq 'no-archive') { exit 0 }
if ($caseName -eq 'theme-changed') { $sim.theme = -1 }
$folder = "$env:LOCALAPPDATA\Momoka\logs\shell-probe-20270102-012345678-987"
[IO.Directory]::CreateDirectory($ArchiveDirectory) | Out-Null
[IO.Directory]::CreateDirectory("$folder\logs") | Out-Null
foreach ($name in @('private.txt', 'private.json', 'app-secret.log')) {
    [IO.File]::WriteAllText("$folder\logs\$name", $canary)
}
foreach ($file in $receiptNames) { [IO.File]::WriteAllText("$folder\logs\$file", 'fixture') }
foreach ($file in @('shell-probe.json', 'shell-probe-scope.txt')) {
    [IO.File]::Copy("$folder\logs\$file", "$ArchiveDirectory\$file")
}
if ($caseName -eq 'raw-changed') { [IO.File]::WriteAllText("$folder\logs\shell-probe.json", 'changed') }
if ($caseName -eq 'shot') {
    [IO.Directory]::CreateDirectory("$ArchiveDirectory\screens\logs") | Out-Null
    [IO.File]::WriteAllText("$ArchiveDirectory\screens\logs\demo.png", 'fixture')
}
$code = [int]($caseName -in 'red','wrong-screen','host-failure','inconsistent')
$report = @{
    sourceDirectory = $folder; total = 1; failed = $code; passed = (1 - $code); strict = $true
    originalRun = @{ directory = $folder; processId = 987; buildSha256 = 'A'*64; exitCode = $code }
    hostExitCode = $code; screenFailure = ($caseName -eq 'wrong-screen'); hostFailure = ($caseName -eq 'host-failure')
}
if ($caseName -eq 'inconsistent') { $report.failed = 0 }
if ($caseName -eq 'foreign-log') { $report.sourceDirectory = $kit; $report.originalRun.directory = $kit }
if ($caseName -eq 'wrong-pid') { $report.originalRun.processId = 654 }
[IO.File]::WriteAllText("$ArchiveDirectory\summary.json", (ConvertTo-Json -InputObject $report -Depth 6))
if ($caseName -in 'archive-busy','archive-locked') {
    # 模拟客机的杀毒或索引程序占用刚写完的归档文件：另一个运行空间持有句柄，短暂占用后自行释放或一直占用。
    $hold = if ($caseName -eq 'archive-busy') { 'Start-Sleep -Milliseconds 600' } else { 'Start-Sleep -Seconds 60' }
    $sim.holder = [PowerShell]::Create()
    $null = $sim.holder.AddScript("`$s = [IO.File]::Open('$ArchiveDirectory\summary.json','Open','Read','Read'); try { [IO.File]::WriteAllText('$kit\held.txt','x'); $hold } finally { `$s.Dispose() }")
    $sim.handle = $sim.holder.BeginInvoke()
    $limit = [DateTime]::UtcNow.AddSeconds(10)
    while (-not [IO.File]::Exists("$kit\held.txt")) {
        if ([DateTime]::UtcNow -gt $limit -or $sim.handle.IsCompleted) { throw 'holder-not-ready' }
        Start-Sleep -Milliseconds 20
    }
}
exit $code
'@

$receiptNames = @('shell-probe.json','shell-probe-scope.txt','shell-probe-ready.txt','performance-journey.json',
    'poster-selection-receipt.json','poster-extremes-bounds.txt','poster-extremes.txt','poster-selected.txt',
    'jellyfin-latest-receipt.json','chapter-pointer.json','player-chrome-pointer.json','motion-rows.json')
function Test-GuestRequest([string]$CaseName, [string]$Target, [string]$Failure = '', [switch]$NoRun) {
    $kit = Join-Path $fixtures $CaseName
    $env:LOCALAPPDATA = "$kit\profile"
    $env:MOMOKA_VM_GUEST_ID = $canary
    $publish = "$kit\artifacts\probe-publish\win-x64"
    [IO.Directory]::CreateDirectory($publish) | Out-Null
    [IO.Directory]::CreateDirectory("$kit\tools") | Out-Null
    $entry = "$kit\tools\probe-vm-guest.ps1"
    [IO.File]::Copy($runner, $entry)
    foreach ($suffix in @('exe','dll')) { [IO.File]::WriteAllText("$publish\Momoka.$suffix", 'inert') }
    [IO.File]::WriteAllText("$kit\tools\probe-gate.ps1", $fakeGate, [Text.UTF8Encoding]::new($true))
    if ($CaseName -eq 'stale') { [IO.Directory]::CreateDirectory("$kit\artifacts\probes") | Out-Null }
    $prior = if ($CaseName -eq 'theme-dark') { 0 } elseif ($CaseName -eq 'theme-absent') { -1 } else { 1 }
    $expectedWait = if ($CaseName -eq 'busy') { 0 } else { 17 }
    $off = $CaseName -in 'off-at-entry','stay-off','wake-denied'
    $display = if ($off) { 0 } elseif ($CaseName -eq 'unknown') { -1 } else { 1 }
    $needsDark = $Target -eq 'all' -or 'shell' -in ($Target -split ',')
    $sim = @{ theme = $prior; display = $display; held = $false; ran = $false; changes = 0; calls = 0; wakes = 0; holder = $null }
    $start = (Get-Location).Path
    try { & $entry -Root $kit -VmId $machineId -Selection $Target -WaitSeconds $expectedWait }
    finally {
        # 占用句柄的运行空间必须先停下，否则回收到回收站会失败。
        if ($sim.holder) {
            try { $sim.holder.Stop() } catch { }
            try { $null = $sim.holder.EndInvoke($sim.handle) } catch { }
            $sim.holder.Dispose()
        }
    }
    $code = $LASTEXITCODE
    $receipt = "$kit\result\status.json"
    $status = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($receipt))
    $expected = if ($Failure) { 2 } else { 0 }
    if ($status.success -ne ($expected -eq 0) -or $code -ne $expected -or $status.exitCode -ne $expected -or
        $status.mode -cne $Target -or $status.vmId -cne $machineId.ToString('D') -or $status.error -cne $Failure -or
        (Test-Path -LiteralPath "$kit\result\status.tmp") -or $sim.ran -eq [bool]$NoRun) {
        throw "$CaseName expected=$expected $Failure actual=$code $($status.stage) $($status.error) line=$($status.line)"
    }
    if ($env:MOMOKA_VM_GUEST_ID -cne $canary -or $start -ne (Get-Location).Path -or
        $sim.held -or $sim.wakes -ne [int]$off -or ($sim.ran -and $sim.calls -ne 1)) { throw "环境未还原 $CaseName" }
    if ($status.stage -in 'identity','kit','console' -and $sim.calls) { throw "提前操作显示器 $CaseName" }
    if ($CaseName -eq 'theme-changed') {
        if ($sim.theme -ne -1) { throw '覆盖了其他操作的主题设置。' }
    } elseif ($sim.theme -ne $prior -or ((-not $needsDark -or $prior -eq 0) -and $sim.changes) -or
        ($sim.ran -and $needsDark -and $prior -ne 0 -and $sim.changes -ne 2)) { throw "主题处理不符 $CaseName" }
    if (-not $Failure) {
        if (-not $status.displayReleased -or $status.displayAfter -ne 1 -or $status.displayAtEntry -ne 1 -or
            $status.gateExitCode -ne [int]($CaseName -eq 'red') -or $status.buildSha256 -cne ('A'*64) -or
            ($off -and -not $status.wakePointerRestored) -or
            ($needsDark -and (-not $status.themeRestored -or -not $status.darkAtEntry))) { throw "缺少回执 $CaseName" }
        foreach ($file in $receiptNames) {
            if (-not (Test-Path -LiteralPath "$kit\result\logs\$file")) { throw "遗漏 $file $CaseName" }
        }
    }
    if ($CaseName -eq 'shot' -and -not (Test-Path -LiteralPath "$kit\result\archive\screens\logs\demo.png")) {
        throw '截图丢失。'
    }
    if ($sim.ran -and $CaseName -notin 'gate-throw','gate-error','no-archive','archive-locked' -and
        -not (Test-Path -LiteralPath "$kit\result\archive\summary.json")) { throw "遗漏门禁结果 $CaseName" }
    # 归档目录改名被短暂占用时应重试成功；一直被占用则按失败处理，现场归档留在原处。
    $retries = [int]$status.archiveMoveRetries
    if ($CaseName -eq 'archive-busy') {
        if ($retries -lt 1 -or -not (Test-Path -LiteralPath "$kit\result\archive\summary.json")) { throw '归档被短暂占用时未重试改名。' }
    } elseif ($CaseName -eq 'archive-locked') {
        if ($retries -ne 50 -or (Test-Path -LiteralPath "$kit\result\archive") -or
            -not (Test-Path -LiteralPath "$kit\artifacts\probes\guest\summary.json")) { throw '改名持续被拒时未按失败处理并保留现场归档。' }
    }
    foreach ($file in Get-ChildItem -LiteralPath "$kit\result" -File -Recurse) {
        if ([IO.File]::ReadAllText($file.FullName).Contains($canary)) { throw "无关数据外泄 $CaseName" }
    }
    if ($CaseName -eq 'duplicate') {
        $digest = (Get-FileHash -LiteralPath $receipt).Hash
        $denied = $false
        try { & $entry -Root $kit -VmId $machineId -Selection $Target } catch { $denied = $true }
        if (-not $denied -or $digest -cne (Get-FileHash -LiteralPath $receipt).Hash) { throw '重复调用覆盖回执。' }
    }
    $cases.Add([pscustomobject]@{ name = $CaseName; selection = $Target; gate = $status.gateExitCode
        expected = $expected; actual = $code; reason = $status.error })
}

$local = $env:LOCALAPPDATA
$domain = $env:USERDOMAIN
$previousId = $env:MOMOKA_VM_GUEST_ID
try {
    $env:USERDOMAIN = [guid]::NewGuid().ToString('N')
    Set-Alias -Name Read-GuestDesktop -Value Read-SimulatedDesktop -Scope Script
    Set-Alias -Name Start-GuestDisplay -Value Start-SimulatedDisplay -Scope Script
    Set-Alias -Name Resume-GuestMonitor -Value Resume-SimulatedMonitor -Scope Script
    Set-Alias -Name Request-GuestDisplay -Value Request-SimulatedDisplay -Scope Script
    Set-Alias -Name Read-GuestDisplay -Value Read-SimulatedDisplay -Scope Script
    Set-Alias -Name Stop-GuestDisplay -Value Stop-SimulatedDisplay -Scope Script
    Set-Alias -Name Get-GuestAppMode -Value Get-SimulatedAppMode -Scope Script
    Set-Alias -Name Set-GuestAppMode -Value Set-SimulatedAppMode -Scope Script
    Set-Alias -Name Test-GuestAppDark -Value Test-SimulatedDark -Scope Script
    $denied = $false
    try { & $runner -Root $fixtures -VmId $machineId -Selection 'all' }
    catch { if ($_.Exception.Message -ne 'foreign-kit') { throw }; $denied = $true }
    if (-not $denied -or (Test-Path -LiteralPath "$fixtures\result")) { throw '跨目录使用执行器未被拒绝。' }
    $cases.Add([pscustomobject]@{ name = 'foreign-kit'; reason = 'foreign-kit' })
    $smoke = 'shell,search-state,playback'
    Test-GuestRequest 'host' $smoke 'wrong-machine' -NoRun
    Test-GuestRequest 'wrong-vm' $smoke 'wrong-machine' -NoRun
    Test-GuestRequest 'missing-kvp' $smoke 'identity-error' -NoRun
    Test-GuestRequest 'stale' $smoke 'reused-kit' -NoRun
    Test-GuestRequest 'busy' $smoke 'desktop-busy' -NoRun
    foreach ($case in @('session-zero','disconnected','rdp','non-interactive')) {
        Test-GuestRequest $case 'chapter-pointer' 'console-required' -NoRun
    }
    Test-GuestRequest 'locked' 'chapter-pointer' 'desktop-locked' -NoRun
    foreach ($case in @('multi-display','wrong-dpi','wrong-size')) {
        Test-GuestRequest $case 'chapter-pointer' 'display-requirements' -NoRun
    }
    Test-GuestRequest 'stay-off' $smoke 'display-off' -NoRun
    Test-GuestRequest 'wake-denied' $smoke 'guest-idle-wake' -NoRun
    Test-GuestRequest 'unknown' $smoke 'display-unknown' -NoRun
    Test-GuestRequest 'theme-refused' $smoke 'theme-error' -NoRun
    Test-GuestRequest 'theme-changed' $smoke 'theme-restore-failed'
    Test-GuestRequest 'off-during' 'chapter-pointer' 'display-interrupted'
    Test-GuestRequest 'release-failure' 'jellyfin-latest' 'display-cleanup'
    Test-GuestRequest 'late-lock' $smoke 'desktop-locked'
    Test-GuestRequest 'gate-error' $smoke 'gate-failed'
    Test-GuestRequest 'gate-throw' $smoke 'gate-error'
    Test-GuestRequest 'no-archive' $smoke 'archive-error'
    Test-GuestRequest 'archive-busy' 'shell'
    Test-GuestRequest 'archive-locked' 'shell' 'gate-error'
    foreach ($case in @('wrong-screen','host-failure','inconsistent')) {
        Test-GuestRequest $case $smoke 'invalid-gate-result'
    }
    Test-GuestRequest 'foreign-log' $smoke 'unexpected-log-directory'
    Test-GuestRequest 'wrong-pid' $smoke 'unexpected-log-directory'
    Test-GuestRequest 'raw-changed' $smoke 'raw-mismatch'
    Test-GuestRequest 'red' 'chapter-pointer'
    Test-GuestRequest 'shot' 'poster-contrast'
    Test-GuestRequest 'no-shot' 'search-state'
    Test-GuestRequest 'off-at-entry' $smoke
    Test-GuestRequest 'theme-dark' 'all'
    Test-GuestRequest 'theme-absent' 'shell'
    Test-GuestRequest 'full' 'all'
    Test-GuestRequest 'multiple' 'accounts,playback,settings'
    Test-GuestRequest 'duplicate' 'performance-journey'
} finally {
    $env:LOCALAPPDATA = $local
    $env:USERDOMAIN = $domain
    $env:MOMOKA_VM_GUEST_ID = $previousId
}
[IO.File]::WriteAllText("$batch\results.json", (ConvertTo-Json -InputObject $cases.ToArray()))
Remove-RegressionFixture $batch $fixtures
Write-Output "通过 $($cases.Count) 个客机调度模拟，未操作真实桌面或运行应用。"
