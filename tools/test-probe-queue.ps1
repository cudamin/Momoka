[CmdletBinding()]
param([switch]$DispatchOnly)

# 独立 Windows PowerShell 进程走客机入口，只替换机器身份、进程、显示器和探针 exe。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $DispatchOnly) { & (Join-Path $PSScriptRoot 'test-probe-order.ps1') }
$repo = Split-Path -Parent $PSScriptRoot
$domain = [guid]::NewGuid().ToString('N')
$work = Join-Path $repo ('artifacts/queue/' + $domain)
$other = Join-Path $work 'other'
$busy = Join-Path $work 'busy.flag'
$events = Join-Path $work 'events.txt'
$entry = Join-Path $work 'entry.ps1'
$utf8 = [Text.UTF8Encoding]::new($false)
Write-Output "排队测试目录 $work"
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'new-probe-queue-fixture.ps1') -Directory $work
if ($LASTEXITCODE) { throw '编译排队夹具失败。' }
[IO.Directory]::CreateDirectory((Join-Path $other 'tools')) | Out-Null
Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'probe-*.ps1' | Copy-Item -Destination (Join-Path $other 'tools')
[IO.File]::WriteAllText((Join-Path $work 'baseline.json'), '{"checks":[{"name":"fixture A","passed":true}]}')
[IO.File]::WriteAllText($entry, @'
param($Section, $Archive, $Mode)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$env:MOMOKA_VM_GUEST_ID = [guid]::NewGuid().ToString('D')
function Get-CimInstance {
    param($ClassName)
    if ($ClassName -ne 'Win32_ComputerSystem') { throw '意外的机器查询。' }
    return @{ Manufacturer = 'Microsoft Corporation'; Model = 'Virtual Machine'; HypervisorPresent = $true }
}
function Get-ItemProperty {
    param($LiteralPath)
    if ($LiteralPath -ne 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters') { throw '意外的机器身份查询。' }
    return @{ VirtualMachineId = $env:MOMOKA_VM_GUEST_ID }
}
function Get-Process {
    [CmdletBinding()]
    param([string]$Name, [int]$Id)
    if ($Name -ne 'Momoka') { Microsoft.PowerShell.Management\Get-Process @PSBoundParameters; return }
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'busy.flag')) {
        [pscustomobject]@{ Id = 24680; Threads = @(1); HasExited = $false; Path = 'fixture.exe' }
    }
}
$options = @{ WaitSeconds = 30 }
if ($Mode -in @('timeout', 'blocked-single', 'blocked-zero', 'different-build', 'different-tree')) { $options.WaitSeconds = 1 }
if ($Mode -eq 'immediate') { $options.WaitSeconds = 0 }
if ($Mode -eq 'separate') { $options.NoCoalesce = $true }
if ($Mode -in @('single', 'blocked-single')) { $options.SingleScreen = $true }
if ($Mode -in @('screen-zero', 'blocked-zero')) { $options.Screen = 0 }
if ($Mode -eq 'render') { $options.CopyScreenshots = $true }
if ($Mode -eq 'baseline') { $options.Baseline = Join-Path $PSScriptRoot 'baseline.json' }
& ./tools/probe-gate.ps1 -Exe (Join-Path $PSScriptRoot 'QueueFixture.exe') -Section $Section -ArchiveDirectory $Archive @options
exit $LASTEXITCODE
'@, [Text.UTF8Encoding]::new($true))

function Start-Request([string]$Name, [string]$Section, [string]$Mode = 'normal', [string]$Tree = $repo) {
    $archive = if ($Tree -eq $repo) { Join-Path $work $Name } else { Join-Path $Tree "artifacts/$Name" }
    if ($Mode -eq 'collision') { $archive = Join-Path $work 'collision' }
    $info = [Diagnostics.ProcessStartInfo]::new('powershell.exe')
    $info.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" {1} "{2}" {3}' -f $entry,$Section,$archive,$Mode
    $info.WorkingDirectory = $Tree
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $utf8
    $info.StandardErrorEncoding = $utf8
    # 父进程可能使用 pwsh，子进程应自行加载 Windows PowerShell 默认模块路径。
    $info.EnvironmentVariables.Remove('PSModulePath')
    $info.EnvironmentVariables['LOCALAPPDATA'] = Join-Path $work 'profile'
    $info.EnvironmentVariables['USERDOMAIN'] = $domain
    $info.EnvironmentVariables['QUEUE_MODE'] = $Mode
    $info.EnvironmentVariables.Remove('QUEUE_SECONDARY')
    $info.EnvironmentVariables.Remove('QUEUE_PRIMARY_PID')
    foreach ($key in @($info.EnvironmentVariables.Keys)) {
        if ($key -like 'MOMOKA_PROBE_*') { $info.EnvironmentVariables.Remove($key) }
    }
    if ($Mode -eq 'custom') { $info.EnvironmentVariables['MOMOKA_PROBE_FIXTURE'] = '1' }
    $process = [Diagnostics.Process]::Start($info)
    $errors = $process.StandardError.ReadToEndAsync()
    $log = Join-Path $work "$Name.log"
    try {
        do {
            $line = $process.StandardOutput.ReadLineAsync()
            if (-not $line.Wait(15000)) { throw "$Name 未及时入队。" }
            if ($null -eq $line.Result) { throw "$Name 未入队。$($errors.Result)" }
            [IO.File]::AppendAllText($log, $line.Result + [Environment]::NewLine)
        } until ($line.Result -match 'queued')
    } catch { $process.Dispose(); throw }
    return @{ Process = $process; Errors = $errors; Output = $process.StandardOutput.ReadToEndAsync()
        Name = $Name; Archive = $archive; Log = $log; Section = $Section }
}

function Complete-Request($Request, [int]$Expected = 0, [int]$Shared = 1, [switch]$AllowArchiveConflict,
    [int]$CarrierId = 0, [switch]$DuringDispatch, [switch]$LostReceipt) {
    $process = $Request.Process
    try {
        if (-not $process.WaitForExit(45000)) { throw "$($Request.Name) 未及时退出。" }
        [IO.File]::AppendAllText($Request.Log, $Request.Output.Result + $Request.Errors.Result)
        # Windows PowerShell 会按控制台宽度折行，长路径可能使阻断原因也被拆开。
        $diagnostic = $Request.Errors.Result -replace '\s+', ''
        if ($AllowArchiveConflict -and $process.ExitCode -eq 2) {
            if ($diagnostic -notmatch '归档目录必须新建') { throw "同名归档阻断原因不符。$($Request.Log)" }
            return
        }
        if ($process.ExitCode -ne $Expected) { throw "退出码 $($process.ExitCode)，期望 $Expected。$($Request.Log)" }
    } finally { $process.Dispose() }
    $path = Join-Path $Request.Archive 'summary.json'
    if ($Expected -eq 2) {
        if (Test-Path -LiteralPath $path) { throw '被阻断时不应写验收回执。' }
        if (-not $DuringDispatch -and -not $LostReceipt -and (Test-Path -LiteralPath $events)) { throw '启动前被阻断时不应启动宿主。' }
        $reason = if ($LostReceipt) { '副屏已接单但缺少有效回执' } elseif ($Request.Name -like 'stale*') { '验证件已改变' } else { '排队超时' }
        if ($diagnostic -notmatch $reason) { throw "阻断原因不符。$($Request.Log)" }
        return
    }
    $summary = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($summary.reportSha256 -cne (Get-FileHash -LiteralPath (Join-Path $Request.Archive 'shell-probe.json')).Hash -or
        $summary.scopeSha256 -cne (Get-FileHash -LiteralPath (Join-Path $Request.Archive 'shell-probe-scope.txt')).Hash) {
        throw "排队请求归档的报告或分区清单与回执不一致。$path"
    }
    if ($CarrierId) {
        $render = Join-Path $Request.Archive 'screens/logs/fixture-render.png'
        $marker = Join-Path $Request.Archive 'probe-secondary.json'
        $original = Join-Path $summary.sourceDirectory 'logs/probe-secondary.json'
        if ((Get-FileHash -LiteralPath $marker).Hash -cne (Get-FileHash -LiteralPath $original).Hash -or
            $summary.ticket -cnotmatch '^[0-9a-f]{32}$') { throw "副屏身份标记或请求编号丢失。$path" }
        if ($summary.kind -cne 'probe-dispatch-secondary' -or $summary.primaryPid -ne $CarrierId -or
            $summary.secondaryPid -le 0 -or $summary.secondaryPid -eq $CarrierId -or $summary.sharedCount -ne $Shared -or
            $summary.primaryDisplay -ne '101' -or $summary.secondaryDisplay -ne '102' -or
            $summary.queueWaitMs -lt 0 -or $summary.overlapMs -le 0 -or $summary.overlapMs -gt $summary.executionMs -or
            $summary.secondaryExit -ne $Expected -or
            -not (Test-Path -LiteralPath $render) -or (Get-Item -LiteralPath $render).Length -eq 0 -or
            $summary.total -ne (2 + $Expected) -or $summary.failed -ne $Expected -or
            ($summary.verdict -eq 'pass') -ne ($Expected -eq 0) -or ($summary.sections -join ',') -ne $Request.Section) {
            throw "副屏进程、实际显示器、分区或运行结果不符。$path"
        }
        return $summary
    }
    if ($summary.kind -cne 'probe-gate') { throw "预期单屏回执。$path" }
    $run = $summary.originalRun
    if ($run.buildSha256 -notmatch '^[A-F0-9]{64}$' -or $run.sharedCount -ne $Shared -or $run.queueWaitMs -lt 0 -or $run.executionMs -lt 350 -or
        $run.exitCode -ne $Expected -or $summary.failed -ne $Expected -or ($summary.verdict -eq 'pass') -ne ($Expected -eq 0) -or
        ($summary.sections -join ',') -ne $Request.Section) { throw "排队计时、共享数或判定不符。$path" }
    return $run
}

function Test-Pair([string]$Name, [string]$First, [string]$Second, [int]$Shared, [string]$Tree = $repo, [int]$ExitCode = 0) {
    [IO.File]::WriteAllText($busy, 'busy')
    $before = if (Test-Path -LiteralPath $events) { [IO.File]::ReadAllLines($events).Length } else { 0 }
    $a = Start-Request "$Name-a" $First $Name
    $b = Start-Request "$Name-b" $Second $Name $Tree
    $timer = [Diagnostics.Stopwatch]::StartNew()
    [IO.File]::Delete($busy)
    $one = Complete-Request $a $ExitCode $Shared
    $two = Complete-Request $b $ExitCode $Shared
    $timer.Stop()
    $expected = @("start|$($one.processId)|$First", "end|$($one.processId)|$First")
    if ($Shared -eq 1) { $expected += @("start|$($two.processId)|$Second", "end|$($two.processId)|$Second") }
    $actual = [IO.File]::ReadAllLines($events) | Select-Object -Skip $before
    if (($actual -join ',') -ne ($expected -join ',') -or ($one.processId -eq $two.processId) -ne ($Shared -gt 1) -or
        $one.queueWaitMs -le 0) { throw "$Name 宿主次序或排队时间不符。$events" }
    Write-Output "$Name 从释放占用到两份回执完成 $($timer.ElapsedMilliseconds) ms，宿主 $($one.processId)、$($two.processId)"
}

# 模拟的是显示器枚举边界。使用两份隔离的脚本副本，生产门禁无需识别测试参数。
function Set-FixtureDisplays([string]$Tree) {
    $path = Join-Path $Tree 'tools/probe-dispatch.ps1'
    $source = [IO.File]::ReadAllText($path)
    $tokens = $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
    $displayFunction = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-ProbeDisplayCount'
    }, $true)
    if ($errors.Count -or -not $displayFunction) { throw "模拟显示器枚举失败。$path" }
    $body = $displayFunction.Body.Extent
    $source = $source.Substring(0, $body.StartOffset) + '{ return 2 }' + $source.Substring($body.EndOffset)
    [IO.File]::WriteAllText($path, $source, [Text.UTF8Encoding]::new($true))
}

function Start-Carrier([string]$Tree, [string]$Mode) {
    $request = Start-Request "primary-$Mode" 'accounts' $Mode $Tree
    $ready = Join-Path $work "$Mode.ready"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $ready)) {
        if ($request.Process.HasExited -or $timer.ElapsedMilliseconds -gt 10000) {
            if ($request.Process.HasExited) { [IO.File]::AppendAllText($request.Log, $request.Output.Result + $request.Errors.Result) }
            throw "主屏未开启自动调度。$($request.Log)"
        }
        Start-Sleep -Milliseconds 50
    }
    return $request
}

function Test-Dispatch {
    $main = Join-Path $work 'main'
    [IO.Directory]::CreateDirectory((Join-Path $main 'tools')) | Out-Null
    Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'probe-*.ps1' | Copy-Item -Destination (Join-Path $main 'tools')
    Set-FixtureDisplays $main
    Set-FixtureDisplays $other
    # 两种主屏选法都应保留完整分区。等两份请求入队后才释放占用，验证仍能共享同一次运行。
    [IO.File]::WriteAllText($busy, 'busy')
    try {
        $single = Start-Request 'single-mixed' 'accounts,shaders' 'single' $main
        $zero = Start-Request 'zero-mixed' 'accounts,shaders' 'screen-zero' $main
    } finally { [IO.File]::Delete($busy) }
    $one = Complete-Request $single -Shared 2
    $two = Complete-Request $zero -Shared 2
    if ($one.processId -ne $two.processId) { throw '指定主屏的相同分区未共享宿主。' }
    Write-Output "-SingleScreen 和显式 -Screen 0 均保留 accounts,shaders，共享主屏宿主 $($one.processId)。"

    $serve = Join-Path $work 'dispatch.flag'
    $before = if (Test-Path -LiteralPath $events) { [IO.File]::ReadAllLines($events).Length } else { 0 }
    [IO.File]::WriteAllText($serve, 'serve')
    try {
        $primary = Start-Carrier $main 'serve'
        $carrierId = [int][IO.File]::ReadAllText((Join-Path $work 'serve.ready'))
        # 同一路径替换 DLL 改变构建身份，新请求不应获派。恢复后原宿主仍可接单。
        $dll = Join-Path $work 'QueueFixture.dll'
        $assembly = [IO.File]::ReadAllBytes($dll)
        [IO.File]::AppendAllText($dll, 'different-build')
        try { Complete-Request (Start-Request 'blocked-build' 'shaders' 'different-build' $main) 2 -DuringDispatch }
        finally { [IO.File]::WriteAllBytes($dll, $assembly) }
        # 第一个副屏任务执行时入队两份相同请求。第二个任务应只启动一次，分别归档。
        $hold = Join-Path $work 'hold.flag'
        [IO.File]::WriteAllText($hold, 'hold')
        try {
            $redRequest = Start-Request 'secondary-red' 'jellyfin-latest' 'render' $main
            $greenRequest = Start-Request 'secondary-green' 'plex-state' 'render' $main
            $duplicate = Start-Request 'secondary-duplicate' 'plex-state' 'render' $main
        } finally { [IO.File]::Delete($hold) }
        $first = Complete-Request $redRequest 1 -CarrierId $carrierId
        $second = Complete-Request $greenRequest -Shared 2 -CarrierId $carrierId
        $shared = Complete-Request $duplicate -Shared 2 -CarrierId $carrierId
        if ($greenRequest.Archive -eq $duplicate.Archive -or $shared.secondaryPid -ne $second.secondaryPid -or $shared.ticket -cne $second.ticket -or
            $shared.reportSha256 -cne $second.reportSha256 -or $shared.scopeSha256 -cne $second.scopeSha256) {
            throw '相同的待执行副屏请求未共享进程和检查结果，或未分别归档。'
        }
        if ($primary.Process.HasExited) { throw '副屏请求一直等到了主屏退出。' }
        # 这些请求在主屏占用期间只能等待，既不能走副屏也不能自行启动。
        Complete-Request (Start-Request 'blocked-tree' 'shaders' 'different-tree' $other) 2 -DuringDispatch
        Complete-Request (Start-Request 'blocked-screen' 'shaders' 'blocked-single' $main) 2 -DuringDispatch
        Complete-Request (Start-Request 'blocked-zero' 'shaders' 'blocked-zero' $main) 2 -DuringDispatch
    } finally { [IO.File]::Delete($serve) }
    $run = Complete-Request $primary
    if ([IO.File]::ReadAllText($primary.Log) -notmatch '副屏可接收' -or
        [IO.File]::ReadAllText($primary.Log) -notmatch '副屏接收 plex-state（2 份请求）' -or
        [IO.File]::ReadAllText($redRequest.Log) -notmatch '已分配副屏 jellyfin-latest') {
        throw '主屏和提交窗口未显示实际的分配状态。'
    }
    $expected = @("start|$carrierId|accounts",
        "start|$($first.secondaryPid)|jellyfin-latest", "end|$($first.secondaryPid)|jellyfin-latest",
        "start|$($second.secondaryPid)|plex-state", "end|$($second.secondaryPid)|plex-state", "end|$carrierId|accounts")
    $actual = [IO.File]::ReadAllLines($events) | Select-Object -Skip $before
    if ($run.processId -ne $carrierId -or ($actual -join ',') -ne ($expected -join ',')) {
        throw "主副屏执行顺序不符或隔离请求意外启动。$events"
    }
    Write-Output '副屏首项失败后继续接单，同一检查只执行一次、独立归档两份，主屏通过。跨树、不同构建和指定单屏均隔离。'

    # 未确认，或确认后明确拒绝首帧许可，均未执行检查。回到原队列后只启动一次。
    foreach ($mode in @('decline', 'no-frame')) {
        [IO.File]::WriteAllText($serve, $mode)
        try {
            $before = [IO.File]::ReadAllLines($events).Length
            $primary = Start-Carrier $main $mode
            $pending = Start-Request "pending-$mode" 'plex-state' 'render' $main
            $first = Complete-Request $primary
            $second = Complete-Request $pending
        } finally { [IO.File]::Delete($serve) }
        $expected = @("start|$($first.processId)|accounts", "end|$($first.processId)|accounts",
            "start|$($second.processId)|plex-state", "end|$($second.processId)|plex-state")
        $actual = [IO.File]::ReadAllLines($events) | Select-Object -Skip $before
        if ([IO.File]::ReadAllText((Join-Path $work "$mode.txt")) -ne 'plex-state' -or
            (Test-Path -LiteralPath (Join-Path $pending.Archive 'probe-secondary.json')) -or ($actual -join ',') -ne ($expected -join ',')) {
            throw "$mode 未按原队列重新执行一次。$events"
        }
        Write-Output "$mode 未在副屏启动检查，原请求回到队列并仅执行一次。"
    }

    # 副屏已执行成功却缺少有效回执，不能误报成功或在主屏重跑。
    [IO.File]::WriteAllText($serve, 'lost')
    try {
        $before = [IO.File]::ReadAllLines($events).Length
        $primary = Start-Carrier $main 'lost'
        $pending = Start-Request 'lost-receipt' 'plex-state' 'render' $main
        $run = Complete-Request $primary
        Complete-Request $pending 2 -LostReceipt
    } finally { [IO.File]::Delete($serve) }
    $actual = @([IO.File]::ReadAllLines($events) | Select-Object -Skip $before)
    if ($actual.Count -ne 4) { throw "副屏回执丢失时执行次数不符。$events" }
    $secondaryId = [regex]::Match($actual[1], '^start\|([1-9][0-9]*)\|plex-state$').Groups[1].Value
    if (-not $secondaryId -or [int]$secondaryId -eq $run.processId -or $actual[0] -ne "start|$($run.processId)|accounts" -or
        $actual[2] -ne "end|$secondaryId|plex-state" -or $actual[3] -ne "end|$($run.processId)|accounts") {
        throw "副屏回执丢失时进程身份或执行次数不符。$events"
    }
    Write-Output '副屏已接单但回执丢失时仅阻断该请求，主屏独立通过，副屏没有重复执行。'
}

if ($DispatchOnly) { Test-Dispatch; exit 0 }

[IO.File]::WriteAllText($busy, 'busy')
Complete-Request (Start-Request 'immediate' 'shell' 'immediate') 2
$timeout = Start-Request 'timeout' 'shell' 'timeout'
$timer = [Diagnostics.Stopwatch]::StartNew()
Complete-Request $timeout 2
if ($timer.ElapsedMilliseconds -lt 600) { throw '等待超时不应立即退出。' }

# 候选件在排队期间被替换，不能启动新版本并给旧请求记通过。
$dll = Join-Path $work 'QueueFixture.dll'
$stale = Start-Request 'stale' 'shell'
[IO.File]::AppendAllText($dll, 'changed')
[IO.File]::Delete($busy)
Complete-Request $stale 2
[IO.File]::Copy((Join-Path $work 'QueueFixture.exe'), $dll, $true)

[IO.File]::WriteAllText($busy, 'busy')
$core = Join-Path $work 'Momoka.Core.dll'
$staleCore = Start-Request 'stale-core' 'shell'
[IO.File]::Copy($dll, $core)
[IO.File]::Delete($busy)
Complete-Request $staleCore 2

# 匿名用户的自检锁与队列锁分开，前者未释放时禁止启动。
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("$domain\$env:USERNAME")) } finally { $sha.Dispose() }
$mutexName = 'Local\Momoka.SelfCheck.v1.' + ([BitConverter]::ToString($hash) -replace '-', '').Substring(0, 24)
$mutex = [Threading.Mutex]::new($true, $mutexName)
try {
    $locked = Start-Request 'locked' 'shell'
    Start-Sleep -Milliseconds 500
    if ((Test-Path -LiteralPath $events) -or $locked.Process.HasExited) { throw '自检锁占用时未等待。' }
} finally { $mutex.ReleaseMutex(); $mutex.Dispose() }
if ((Complete-Request $locked).queueWaitMs -lt 350) { throw '自检锁等待未计时。' }

Test-Pair 'separate' 'shell' 'shell' 1
Test-Pair 'duplicate' 'shell' 'shell' 2
Test-Pair 'reordered' 'shell,library' 'library,shell' 2
Test-Pair 'shared-red' 'settings' 'settings' 2 -ExitCode 1
Test-Pair 'distinct' 'shell' 'library' 1
Test-Pair 'cross-tree' 'shell' 'shell' 1 $other
Test-Pair 'performance' 'performance' 'performance' 1
Test-Pair 'journey' 'performance-journey' 'performance-journey' 1
Test-Pair 'performance-rows' 'performance-rows' 'performance-rows' 1
Test-Pair 'motion-rows' 'motion-rows' 'motion-rows' 1
Test-Pair 'performance-posters' 'performance-posters' 'performance-posters' 1
Test-Pair 'motion-posters' 'motion-posters' 'motion-posters' 1
Test-Pair 'motion-preferences' 'motion-preferences' 'motion-preferences' 1
Test-Pair 'library-return' 'library-return' 'library-return' 1
Test-Pair 'filter-return' 'filter-return' 'filter-return' 1
Test-Pair 'preview-layout' 'preview-layout' 'preview-layout' 1
Test-Pair 'design-tokens' 'design-tokens' 'design-tokens' 1
Test-Pair 'more-forms' 'more-forms' 'more-forms' 1
Test-Pair 'selection-surfaces' 'selection-surfaces' 'selection-surfaces' 1
Test-Pair 'selection-hosts' 'selection-hosts' 'selection-hosts' 1
Test-Pair 'motion-volume' 'motion-volume' 'motion-volume' 1
Test-Pair 'performance-volume' 'performance-volume' 'performance-volume' 1
Test-Pair 'sidebar-pointer' 'sidebar-pointer' 'sidebar-pointer' 1
Test-Pair 'wall-pointer' 'wall-pointer' 'wall-pointer' 1
Test-Pair 'chapter-pointer' 'chapter-pointer' 'chapter-pointer' 1
Test-Pair 'poster-press' 'poster-press' 'poster-press' 1
Test-Pair 'baseline' 'shell' 'shell' 1
Test-Pair 'custom' 'shell' 'shell' 1

# 共享一个宿主也需要各自的归档目录，两个写入者只能有一个成功。
[IO.File]::WriteAllText($busy, 'busy')
$writers = @(
    Start-Request 'collision-a' 'shell' 'collision'
    Start-Request 'collision-b' 'shell' 'collision'
)
[IO.File]::Delete($busy)
$saved = @(foreach ($writer in $writers) { Complete-Request $writer -Shared 2 -AllowArchiveConflict })
if ($saved.Count -ne 1) { throw '同名归档应只允许一份回执写入。' }
Write-Output '同名归档一份通过，另一份拒绝覆盖。'

# 相同范围的请求只能在宿主启动前共享。
$hold = Join-Path $work 'hold.flag'
[IO.File]::WriteAllText($hold, 'hold')
try {
    $before = [IO.File]::ReadAllLines($events).Length
    $first = Start-Request 'running' 'shell'
    $timer.Restart()
    while ([IO.File]::ReadAllLines($events).Length -eq $before) {
        if ($timer.ElapsedMilliseconds -gt 10000) { throw '未等到首个宿主启动。' }
        Start-Sleep -Milliseconds 50
    }
    $late = Start-Request 'late' 'shell'
} finally { [IO.File]::Delete($hold) }
$earlyRun = Complete-Request $first
$lateRun = Complete-Request $late
if ($earlyRun.processId -eq $lateRun.processId) { throw '迟到请求复用了已启动的宿主。' }

[IO.File]::WriteAllText((Join-Path $work 'busy-once.txt'), 'busy')
$retry = Complete-Request (Start-Request 'retry' 'library')
if ($retry.busyRetries -ne 1 -or $retry.firstBusyPid -ne [int][IO.File]::ReadAllText((Join-Path $work 'busy-seen.txt'))) {
    throw '抢锁失败未重试一次或丢失争用进程号。'
}
$red = Complete-Request (Start-Request 'red' 'settings') 1
if ($red.busyRetries -ne 0 -or $red.verdict -ne 'fail') { throw '真实红项被重试或未阻断。' }
Test-Dispatch
Write-Output '通过探针排队测试'
