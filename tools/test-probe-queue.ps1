[CmdletBinding()]
param()

# 两个独立的 Windows PowerShell 进程走正式入口。只替换系统进程查询和探针 exe。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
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
function Get-Process {
    [CmdletBinding()]
    param([string]$Name, [int]$Id)
    if ($Name -ne 'Momoka') { Microsoft.PowerShell.Management\Get-Process @PSBoundParameters; return }
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'busy.flag')) {
        [pscustomobject]@{ Id = 24680; Threads = @(1); HasExited = $false; Path = 'fixture.exe' }
    }
}
$options = @{ WaitSeconds = 30 }
if ($Mode -eq 'timeout') { $options.WaitSeconds = 1 }
if ($Mode -eq 'immediate') { $options.WaitSeconds = 0 }
if ($Mode -eq 'separate') { $options.NoCoalesce = $true }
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
    $info.EnvironmentVariables['LOCALAPPDATA'] = Join-Path $work 'profile'
    $info.EnvironmentVariables['USERDOMAIN'] = $domain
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

function Complete-Request($Request, [int]$Expected = 0, [int]$Shared = 1, [switch]$AllowArchiveConflict) {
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
        if ((Test-Path -LiteralPath $path) -or (Test-Path -LiteralPath $events)) { throw '启动前被阻断时不应启动宿主或写验收回执。' }
        $reason = if ($Request.Name -like 'stale*') { '验证件已改变' } else { '排队超时' }
        if ($diagnostic -notmatch $reason) { throw "阻断原因不符。$($Request.Log)" }
        return
    }
    $summary = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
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
Write-Output '通过探针排队测试'
