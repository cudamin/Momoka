[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Exe,
    [switch]$Before,
    [ValidateRange(0,86400)][int]$WaitSeconds = 600,
    [switch]$SplitFirst
)

# 仅手动运行时占用扩展桌面。默认三个独立请求，SplitFirst 先自动拆分前两个分区，再提交第三个。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Before -and $SplitFirst) { throw '-Before 和 -SplitFirst 不能同时使用。' }
$root = Split-Path -Parent $PSScriptRoot
$gate = Join-Path $PSScriptRoot 'probe-gate.ps1'
$forceSingle = $Before -and (Get-Command $gate).Parameters.ContainsKey('SingleScreen')
$target = (Resolve-Path -LiteralPath $Exe).Path
$phase = if ($Before) { 'before' } elseif ($SplitFirst) { 'split-first' } else { 'after' }
$sections = if ($SplitFirst) { 'accounts,plex-state', 'jellyfin-latest' } else { 'accounts', 'plex-state', 'jellyfin-latest' }
$archive = Join-Path $root ('artifacts/probes/dispatch-' + $phase + '-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($archive) | Out-Null
Write-Host "三分区实跑归档 $archive"
$jobs = @()
$primaryHost = $null

function Read-DispatchRun($Job, $Summary, [string]$Role = '') {
    $side = $Role -eq 'secondary' -or $Summary.kind -eq 'probe-dispatch-secondary'
    $report = if ($Role) { $Summary.reports.$Role } else { $Summary }
    $folder = if ($Role) { Join-Path $Job.Folder $Role } else { $Job.Folder }
    $record = if ($Role -or $side) { $Summary } else { $Summary.originalRun }
    $display = $report.screenActual -replace '^.*显示器 ', ''
    if ($side) {
        $source = if ($Role) { $report.directory } else { $Summary.sourceDirectory }
        $original = Join-Path $source 'logs/probe-secondary.json'
        $archived = Join-Path $folder 'probe-secondary.json'
        if ((Get-FileHash -LiteralPath $archived).Hash -cne (Get-FileHash -LiteralPath $original).Hash) { throw '副屏身份归档与原始记录不符。' }
        $marker = Get-Content -LiteralPath $archived -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($marker.isSecondary -ne $true -or $marker.primaryPid -ne $Summary.primaryPid -or $marker.secondaryPid -ne $Summary.secondaryPid -or
            $Summary.primaryDisplay -eq $Summary.secondaryDisplay -or $report.screenActual -notmatch '，非主屏）' -or
            $display -ne $Summary.secondaryDisplay) { throw '真实副屏身份或显示器不符。' }
    } elseif ($report.screenActual -notmatch '，主屏）') { throw '实际窗口未在主屏。' }
    $pictures = @(Get-ChildItem -LiteralPath (Join-Path $folder 'screens') -Recurse -Filter '*.png' -File)
    # 组合回执只有整次执行时间和两屏重叠时间，无法单独推算第一份副屏的退出时刻。
    [pscustomobject]@{
        section = $report.sections -join ','; kind = $Summary.kind; exitCode = $Job.Process.ExitCode; verdict = $Summary.verdict; total = $report.total
        primaryPid = if ($Role -or $side) { $Summary.primaryPid } else { $record.processId }
        pid = if ($side) { $Summary.secondaryPid } elseif ($Role) { $Summary.primaryPid } else { $record.processId }
        queueWaitMs = $record.queueWaitMs; executionMs = if ($Role -eq 'secondary') { $null } else { $record.executionMs }
        finishedMs = if ($Role -eq 'secondary') { $null } else { [long]($Job.Process.ExitTime - $jobs[0].Process.StartTime).TotalMilliseconds }
        display = $display; buildSha256 = $record.buildSha256
        overlapMs = if ($side) { $Summary.overlapMs } else { 0 }
        screens = @($pictures | Where-Object { $_.Name -like '*-screen.png' -and $_.Length }).Count
        renders = @($pictures | Where-Object { $_.Name -like '*-render.png' -and $_.Length }).Count
    }
}

$timer = [Diagnostics.Stopwatch]::StartNew()
try {
    foreach ($section in $sections) {
        $folder = Join-Path $archive $section
        $info = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        # 无窗口子进程使用系统 OEM 代码页，与当前终端可能不同。
        $info.StandardOutputEncoding = [Text.Encoding]::GetEncoding([Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage)
        $info.StandardErrorEncoding = $info.StandardOutputEncoding
        $info.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Section {1} -Exe "{2}" -ArchiveDirectory "{3}" -CopyScreenshots -WaitSeconds {4}' -f $gate,$section,$target,$folder,$WaitSeconds
        if ($forceSingle) { $info.Arguments += ' -SingleScreen' }
        $p = [Diagnostics.Process]::Start($info)
        $jobs += @{ Process = $p; Output = $p.StandardOutput.ReadToEndAsync(); Error = $p.StandardError.ReadToEndAsync(); Name = $section; Folder = $folder }
        if ($jobs.Count -eq 1) {
            $child = @()
            do {
                if ($p.HasExited -or $timer.Elapsed.TotalSeconds -gt $WaitSeconds + 60) { break }
                Start-Sleep -Milliseconds 200
                $child = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($p.Id) AND Name = 'Momoka.exe'" | Where-Object { $_.ExecutablePath -eq $target })
            } until ($child.Count)
            if ($SplitFirst -and $child.Count -eq 1) {
                $primaryHost = Get-Process -Id $child[0].ProcessId
                $null = $primaryHost.Handle # 保留实际主屏进程的退出时间，避免把归档耗时算成并行。
            }
        }
        Start-Sleep -Milliseconds 750
    }
    $runs = foreach ($job in $jobs) {
        $p = $job.Process
        $p.WaitForExit()
        [IO.File]::WriteAllText((Join-Path $archive ($job.Name + '.log')), $job.Output.Result + $job.Error.Result)
        $path = Join-Path $job.Folder 'summary.json'
        if (-not (Test-Path -LiteralPath $path)) { throw "缺少 $path，退出码 $($p.ExitCode)" }
        $s = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($SplitFirst -and $job.Name -eq $sections[0]) {
            if ($s.kind -ne 'probe-dual-screen' -or $s.total -ne 7 -or $s.primaryExit -ne 0 -or $s.secondaryExit -ne 0 -or
                -not $primaryHost -or $s.primaryPid -ne $primaryHost.Id -or $s.overlapMs -gt $s.executionMs -or
                ($s.reports.primary.screenActual -replace '^.*显示器 ', '') -ne $s.primaryDisplay) { throw '首份请求没有取得有效的双屏组合回执。' }
            $runsPrimaryDisplay = $s.primaryDisplay
            Read-DispatchRun $job $s 'primary'
            Read-DispatchRun $job $s 'secondary'
        } else {
            if ($SplitFirst -and ($s.kind -ne 'probe-dispatch-secondary' -or $s.primaryDisplay -ne $runsPrimaryDisplay)) {
                throw '后续副屏请求未与组合请求使用同一主屏。'
            }
            Read-DispatchRun $job $s
        }
    }
    $timer.Stop()
    $result = [ordered]@{ phase = $phase; elapsedMs = $timer.ElapsedMilliseconds
        excludingInitialQueueMs = $timer.ElapsedMilliseconds - $runs[0].queueWaitMs; runs = $runs }
    if ($SplitFirst) { $result.primaryHostExitMs = [long]($primaryHost.ExitTime - $jobs[0].Process.StartTime).TotalMilliseconds }
    $json = ConvertTo-Json -InputObject $result -Depth 5
    [IO.File]::WriteAllText((Join-Path $archive 'timings.json'), $json)
    Write-Output $json
    if (@($runs.pid | Sort-Object -Unique).Count -ne 3) { throw '进程身份重复。' }
    if (($runs.section -join ',') -ne 'accounts,plex-state,jellyfin-latest' -or
        @($runs.buildSha256 | Sort-Object -Unique).Count -ne 1 -or $runs[0].total -ne 6 -or
        $runs[1].total -ne 1 -or $runs[2].total -ne 1) { throw '构建或三份分区检查数不符。' }
    if ($SplitFirst -and ($runs[0].screens -ne 33 -or $runs[0].renders -or $runs[1].renders -ne 20 -or $runs[1].screens -or
        $runs[1].overlapMs -le 0 -or $runs[2].display -ne $runs[1].display -or $runs[2].finishedMs -ge $result.primaryHostExitMs)) {
        throw '组合截图、重叠时间不符，或后续请求未在主屏退出前复用同一副屏。'
    }
    foreach ($run in $runs) {
        if ($run.exitCode -ne 0 -or $run.verdict -ne 'pass' -or $run.total -lt 1) { throw "检查失败 $($run.section)" }
        if ($SplitFirst -and $run.section -in @('accounts', 'plex-state')) { continue }
        if ($Before -or $run.section -eq 'accounts') {
            if ($run.kind -ne 'probe-gate' -or $run.screens -lt 1) { throw '缺少主屏实拍。' }
        } elseif ($run.kind -ne 'probe-dispatch-secondary' -or $run.primaryPid -ne $runs[0].pid -or
            $run.overlapMs -le 0 -or $run.finishedMs -ge $runs[0].finishedMs -or $run.display -eq $runs[0].display -or
            $run.renders -ne @{'plex-state'=20; 'jellyfin-latest'=4}[$run.section] -or $run.screens) {
            throw '未在同一主屏运行期间完成两次副屏调度。'
        }
    }
} finally {
    if ($primaryHost) { $primaryHost.Dispose() }
    foreach ($job in $jobs) { $job.Process.Dispose() }
}
