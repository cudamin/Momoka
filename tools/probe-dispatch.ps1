# 普通开发请求可以使用正在运行的同构建主屏。共享队列只传分区和身份摘要，
# 不接受队列中的启动路径、参数、报告目录或可执行脚本。旧程序、单屏和专用验收沿用原入口。
function Get-ProbeDisplayCount {
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        return [System.Windows.Forms.Screen]::AllScreens.Count
    } catch {
        Write-Verbose '无法确认扩展屏，保留单屏检查。'
        return 1
    }
}

function Test-ProbeDevelopment([string[]]$Selected) {
    return -not ($SingleScreen -or ($DualScreen -and -not $automaticPair) -or $screenSpecified -or $Strict -or $NoCoalesce -or
        $Baseline -or $UpdateBaseline -or $Selected.Count -eq $allSections.Count -or
        ($Selected -match '^(performance(?:-journey|-scroll|-lifetime|-rows|-posters|-volume)?|motion-volume|motion-rows|motion-posters|motion-preferences|library-return|filter-return|preview-layout|design-tokens|more-forms|selection-surfaces|selection-hosts|poster-press|sidebar-pointer|wall-pointer|chapter-pointer|motion|micro-motion|settings-scroll|playback|library-paging)$') -or
        (Get-Item Env:MOMOKA_PROBE_*))
}

function Test-ProbeDispatchBuild([string]$Target) {
    $assembly = [IO.Path]::ChangeExtension($Target, '.dll')
    if (-not [IO.File]::Exists($assembly)) { return $false }
    $bytes = [IO.File]::ReadAllBytes($assembly)
    return (Test-ProbeMarker $bytes 'Momoka.ProbeDispatch' '1') -and (Test-ProbeMarker $bytes 'Momoka.DualScreen' '1')
}

function Test-AutoSplit([string[]]$Selected) {
    if ($Selected.Count -lt 2 -or -not (Test-ProbeDevelopment $Selected)) { return $false }
    if (-not ($Selected | Where-Object { $_ -in $renderSections }) -or
        ($Selected | Where-Object { $_ -notin $renderSections -and $_ -notin $foregroundSections })) { return $false }
    $target = if ($Exe) { [IO.Path]::GetFullPath($Exe) } else { Join-Path $root 'artifacts/probe-publish/win-x64/Momoka.exe' }
    return (Test-ProbeDispatchBuild $target) -and (Get-ProbeDisplayCount) -gt 1
}

function New-ProbePlan([string[]]$Selected, [string]$Target, [string]$BuildHash) {
    $plan = @{ sections = $Selected -join ','; cost = Get-ProbeCost $Selected; priority = Test-ProbeDevelopment $Selected
        dispatchKey = ''; render = $false; host = $false }
    if (-not $plan.priority -or ($Selected | Where-Object { $_ -notin $foregroundSections -and $_ -notin $renderSections }) -or
        -not (Test-ProbeDispatchBuild $Target) -or (Get-ProbeDisplayCount) -lt 2) { return $plan }
    $plan.dispatchKey = Get-ProbeHash (@('dispatch-v1', $root, $Target, $BuildHash, $env:LOCALAPPDATA) -join '|')
    # 组合请求即使首项也可渲染，仍须由自己启动主屏、生成完整的两份报告。
    $plan.render = -not $automaticPair -and -not ($Selected | Where-Object { $_ -notin $renderSections })
    $plan.host = $true
    return $plan
}

# 在与主队列相同的短锁内预留一份存活请求。主屏和副屏各自的调用者负责归档。
function Take-ProbeSecondary($Queue, [string]$Carrier, $Plan) {
    try { $owned = $Queue.Mutex.WaitOne(50) }
    catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { return }
    try {
        $items = @(Read-ProbeQueue $Queue.View)
        $now = Get-ProbeClockMs
        $primary = $Plan.sections -split ','
        foreach ($item in $items) {
            if ($item.leader -or $item.result -or $item.deadline -lt $now -or -not $item.PSObject.Properties['plan'] -or
                -not $item.plan -or -not $item.plan.render -or $item.plan.dispatchKey -cne $Plan.dispatchKey -or
                $item.id -cnotmatch '^[0-9a-f]{32}$' -or -not (Test-ProbeWaiter ($Queue.Name + $item.id))) { continue }
            $sections = @($item.plan.sections -split ',')
            if ($sections.Count -gt $renderSections.Count -or ($sections | Where-Object { $_ -cnotin $renderSections -or $_ -in $primary })) { continue }
            # 只共享派单前已经在等的相同请求。持有者是主屏，首个调用者取消不影响同批其他窗口。
            $batch = @($items | Where-Object {
                $_.key -ceq $item.key -and -not $_.leader -and -not $_.result -and $_.deadline -ge $now -and
                $_.PSObject.Properties['plan'] -and $_.plan -and $_.plan.render -and $_.plan.dispatchKey -ceq $Plan.dispatchKey -and
                ($_.id -eq $item.id -or (Test-ProbeWaiter ($Queue.Name + $_.id)))
            })
            foreach ($member in $batch) {
                $member.leader = $item.id
                $member.carrier = $Carrier
                $member.started = $now
            }
            Write-ProbeQueue $Queue.View $items
            return @{ Id = $item.id; Ids = @($batch.id); Sections = $item.plan.sections; Accepted = $false; Started = $now }
        }
    } finally { $Queue.Mutex.ReleaseMutex() }
}

function Complete-ProbeSecondary($Queue, [string]$Carrier, $Ticket, $Result) {
    try { $owned = $Queue.Mutex.WaitOne(5000) }
    catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { throw '未能交还副屏运行结果。' }
    try {
        $items = @(Read-ProbeQueue $Queue.View)
        foreach ($item in $items) {
            if ($item.id -notin $Ticket.Ids) { continue }
            if ($item.carrier -ne $Carrier -or $item.leader -ne $Ticket.Id) { throw '副屏请求与宿主不匹配。' }
            if (-not $Ticket.Accepted) {
                # 尚未开始用例，保留原排队期限。已开始的副屏绝不隐式重试。
                $item.leader = ''
                $item.carrier = ''
                $item.started = 0
            } else {
                $item.result = if ($Result) { $Result } else { @{ dispatchError = '副屏已接单但缺少有效回执' } }
            }
        }
        Write-ProbeQueue $Queue.View $items
    } finally { $Queue.Mutex.ReleaseMutex() }
}

function Read-ProbeSecondaryResult($Pair, $Ticket, $Process, [string]$LogRoot, [string[]]$Before) {
    if ($Pair.primaryPid -ne $Process.Id -or $Pair.secondaryPid -eq $Process.Id -or $Pair.secondaryPid -notmatch '^[1-9][0-9]*$' -or
        $Pair.secondaryDirectory -cnotmatch ('^shell-probe-[0-9]{8}-[0-9]{9}-' + $Pair.secondaryPid + '$') -or
        $Pair.primaryDisplay -notmatch '^[0-9]+$' -or $Pair.secondaryDisplay -notmatch '^[0-9]+$' -or
        $Pair.primaryDisplay -eq $Pair.secondaryDisplay -or $Pair.executionMs -le 0 -or $Pair.overlapMs -le 0 -or
        $Pair.overlapMs -gt $Pair.executionMs -or $Pair.executionMs -gt ((Get-ProbeClockMs) - $Ticket.Started + 1)) {
        throw '副屏进程、显示器或时间不匹配。'
    }
    $main = Get-FreshProbeDirectory $LogRoot $Before $Process.Id 0
    $nameHash = Get-ProbeHash $Pair.secondaryDirectory
    $child = Get-FreshProbeDirectory $LogRoot $Before $Pair.secondaryPid $Pair.secondaryExit $nameHash
    $marker = Get-Content -LiteralPath (Join-Path $child 'logs/probe-secondary.json') -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($marker.isSecondary -isnot [bool] -or -not $marker.isSecondary -or $marker.primaryPid -ne $Pair.primaryPid -or
        $marker.secondaryPid -ne $Pair.secondaryPid -or (Get-ScreenLine $main) -notmatch
        ('^主窗口开在第 [1-9][0-9]* 块屏幕（共 [1-9][0-9]* 块，主屏），.*，显示器 ' + $Pair.primaryDisplay + '$')) {
        throw '主屏位置或副屏身份不匹配。'
    }
    return @{ processId = $Pair.secondaryPid; exitCode = $Pair.secondaryExit; busy = $false; sharedCount = $Ticket.Ids.Count
        logNameHash = $nameHash; executionMs = $Pair.executionMs
        primaryPid = $Pair.primaryPid; primaryDisplay = $Pair.primaryDisplay; secondaryDisplay = $Pair.secondaryDisplay
        overlapMs = $Pair.overlapMs; ticket = $Ticket.Id }
}

# 一次只写入一份分区清单。主屏退出时仍排空已发出的确认和回执，避免把已运行任务误放回队列。
function Wait-ProbeDispatch($Process, $Queue, [string]$Carrier, $Plan, [string]$Target, [string]$BuildHash,
    [string]$LogRoot, [string[]]$Before) {
    $ticket = $null
    $ready = $false
    try {
        $pending = $Process.StandardOutput.ReadLineAsync()
        while ($true) {
            $exited = $Process.HasExited
            $waitMs = if ($exited) { 3000 } else { 100 }
            if ($pending.Wait($waitMs)) {
                $line = $pending.Result
                if ($null -eq $line) { break }
                $pending = $Process.StandardOutput.ReadLineAsync()
                if ($line -ceq 'MOMOKA-READY') {
                    $ready = $true
                    Write-Host "主屏 $($Plan.sections) 已就绪，副屏可接收同构建的渲染检查。"
                } elseif ($ticket -and $line -ceq ('MOMOKA-ACCEPT ' + $ticket.Id)) {
                    $ticket.Accepted = $true
                    Write-Host "副屏接收 $($ticket.Sections)（$($ticket.Ids.Count) 份请求），主屏进程 $($Process.Id)。"
                }
                elseif ($ticket -and $ticket.Accepted -and $line -ceq ('MOMOKA-DECLINE ' + $ticket.Id)) {
                    # 主窗在副屏首帧之前已关闭，宿主明确确认未发运行许可。
                    $ticket.Accepted = $false
                    break
                }
                elseif ($ticket -and $ticket.Accepted -and $line.StartsWith('MOMOKA-RESULT ' + $ticket.Id + ' ')) {
                    $result = $null
                    try {
                        $pair = ($line -split ' ', 3)[2] | ConvertFrom-Json
                        $result = Read-ProbeSecondaryResult $pair $ticket $Process $LogRoot $Before
                    } catch { Write-Warning "无法确认副屏结果：$($_.Exception.Message)" }
                    Complete-ProbeSecondary $Queue $Carrier $ticket $result
                    $ticket = $null
                }
            } elseif ($exited) { throw '主屏已退出但调度通道未关闭。' }
            if (-not $ready -or $ticket -or $Process.HasExited) { continue }
            $ticket = Take-ProbeSecondary $Queue $Carrier $Plan
            if (-not $ticket) { continue }
            if ((Get-ProbeBuild $Target).Hash -cne $BuildHash -or (Get-ProbeDisplayCount) -lt 2) {
                $ready = $false
                break
            }
            try {
                $Process.StandardInput.WriteLine($ticket.Id + '|' + $ticket.Sections)
                $Process.StandardInput.Flush()
            } catch [IO.IOException] { $ready = $false }
        }
    } catch {
        # 读写通道异常时没有可靠的未接单证明。停止派单，不能影响主屏的独立判定。
        if ($ticket) { $ticket.Accepted = $true }
        Write-Warning "副屏调度停止：$($_.Exception.Message)"
    } finally {
        try {
            if ($ticket) { Complete-ProbeSecondary $Queue $Carrier $ticket $null }
        } finally {
            while (-not $Process.WaitForExit(200)) { continue }
        }
    }
}

function Write-ProbeSecondary($Run, [string[]]$Selected) {
    $side = $Run.Side
    $line = Get-ScreenLine $Run.Directory
    $issues = @()
    if ($line -notmatch ('^主窗口开在第 [1-9][0-9]* 块屏幕（共 [1-9][0-9]* 块，非主屏），.*，显示器 ' + $side.secondaryDisplay + '$')) {
        $issues += '副屏窗口实际位置不匹配'
    }
    if ($Run.ExitCode -ne 0) { $issues += '副屏进程非零退出' }
    $archive = New-Archive 'secondary'
    Copy-Evidence $Run.Directory $archive ([bool]$CopyScreenshots) '副屏（仅渲染图）' $line
    Assert-Scope $archive $Selected
    $json = Get-JsonPath $archive
    $checks = @(Read-Checks $json)
    $failed = @($checks | Where-Object { -not $_.Passed } | ForEach-Object { $_.Name })
    if (-not (Test-SecondaryPictures $Run.Directory $Selected)) { $issues += '副屏截图类型或数量不符' }
    $summary = [ordered]@{
        schemaVersion = 1; kind = 'probe-dispatch-secondary'; generatedAt = [DateTime]::UtcNow.ToString('o')
        verdict = if ($issues.Count -or $failed.Count) { 'fail' } else { 'pass' }
        total = $checks.Count; failed = $failed.Count; failedNames = $failed; issues = $issues; sections = $Selected
        primaryPid = $side.primaryPid; secondaryPid = $side.processId; secondaryExit = $Run.ExitCode
        primaryDisplay = $side.primaryDisplay; secondaryDisplay = $side.secondaryDisplay; screenActual = $line
        overlapMs = $side.overlapMs; executionMs = $side.executionMs; queueWaitMs = $Run.Queue.QueueWaitMs
        sharedCount = $side.sharedCount; ticket = $side.ticket
        buildSha256 = $Run.BuildSha256; executable = $Run.Executable; sourceDirectory = $Run.Directory
        reportSha256 = (Get-FileHash -LiteralPath $json).Hash
        scopeSha256 = (Get-FileHash -LiteralPath (Join-Path $archive 'shell-probe-scope.txt')).Hash
    }
    [IO.File]::WriteAllText((Join-Path $archive 'summary.json'), (ConvertTo-Json -InputObject $summary -Depth 5) + [Environment]::NewLine, $utf8)
    Write-Host "副屏 $($summary.verdict)，$($checks.Count) 项，失败 $($failed.Count) 项，重叠 $($side.overlapMs) ms。证据：$archive"
    return [int]($summary.verdict -ne 'pass')
}
