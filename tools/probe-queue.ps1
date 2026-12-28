# 同一登录会话共用队列。互斥量只保护排队与交接，真正占用桌面的仍是宿主自己的 SelfCheckRun 锁。
. (Join-Path $PSScriptRoot 'probe-order.ps1')

function Get-ProbeHash([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Get-ProbeClockMs {
    return [long]([Diagnostics.Stopwatch]::GetTimestamp() * 1000.0 / [Diagnostics.Stopwatch]::Frequency)
}

function Get-ProbeRequestKey([string[]]$Selected, [string]$Target, [string]$BuildHash) {
    # 全量、基线、计时及自定义取证环境需要各自一次独立运行。
    if ($NoCoalesce -or $Baseline -or $UpdateBaseline -or $Selected.Count -eq $allSections.Count -or
        ($Selected -match '^(performance(?:-journey|-scroll|-lifetime|-rows|-posters|-volume)?|motion-volume|motion-rows|motion-posters|motion-preferences|library-return|filter-return|preview-layout|design-tokens|more-forms|selection-surfaces|selection-hosts|poster-press|sidebar-pointer|wall-pointer|chapter-pointer|motion|micro-motion|settings-scroll)$') -or (Get-Item Env:MOMOKA_PROBE_*)) {
        return [guid]::NewGuid().ToString('N')
    }
    $sections = ($Selected | Sort-Object) -join ','
    return Get-ProbeHash (@($root, $Target, $BuildHash, $env:LOCALAPPDATA, $Screen, $sections, [bool]$Strict) -join '|')
}

function Test-ProbeWaiter([string]$Name) {
    try { $signal = [Threading.EventWaitHandle]::OpenExisting($Name) }
    catch [Threading.WaitHandleCannotBeOpenedException] { return $false }
    $signal.Dispose()
    return $true
}

# 共享内存只存请求摘要、排队状态和运行回执，不接受其他进程传来的路径或命令。
function Read-ProbeQueue($View) {
    $length = $View.ReadInt32(0)
    if ($length -eq 0) { return }
    if ($length -lt 0 -or $length -gt $View.Capacity - 4) { throw '探针队列长度无效。' }
    $bytes = [byte[]]::new($length)
    $null = $View.ReadArray(4, $bytes, 0, $length)
    $state = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($bytes))
    return $state.requests
}

function Write-ProbeQueue($View, [object[]]$Requests) {
    $json = ConvertTo-Json -InputObject @{ requests = $Requests } -Depth 5 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    if ($bytes.Length -gt $View.Capacity - 4) { throw '探针队列已满。' }
    $View.WriteArray(4, $bytes, 0, $bytes.Length)
    $View.Write(0, $bytes.Length)
}

function Get-ProbeBlocker([string]$UserHash) {
    $running = @(Get-LiveMomoka)
    if ($running.Count) { return "Momoka.exe 正在运行（PID $($running[0].Id)）" }
    if (Test-SelfCheckLock $UserHash) { return '当前用户的自检或探针正在使用桌面锁' }
    return ''
}

function Update-ProbeQueue($Queue, $Request, $Completed) {
    # 每个调用独占一个存活句柄。调用取消或进程退出时由系统关闭，其他调用自动跳过它。
    try { $owned = $Queue.Mutex.WaitOne(100) }
    catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { return @{ Pending = $true; Wait = '其他请求正在更新探针队列' } }
    try {
        $items = @(Read-ProbeQueue $Queue.View | Where-Object { Test-ProbeWaiter ($Queue.Name + $_.id) })
        $mine = $items | Where-Object { $_.id -eq $Request.id }
        $new = -not $mine
        if ($new) {
            $mine = $Request
            $items = @(Add-ProbeRequest $items $mine)
            Write-ProbeQueue $Queue.View $items
            Write-Host "queued 已加入探针队列，最多等待 $WaitSeconds 秒（Ctrl+C 取消）。"
        }
        if ($Completed) {
            foreach ($item in $items) {
                if ($item.leader -ne $mine.id) { continue }
                if ($Completed.busy) {
                    $item.leader = ''
                    $item.busyRetries++
                    if (-not $item.firstBusyPid) { $item.firstBusyPid = $Completed.processId }
                } else {
                    $item.result = $Completed
                }
            }
            Write-ProbeQueue $Queue.View $items
            if ($Completed.busy) { return @{ Wait = "宿主 PID $($Completed.processId) 未取得桌面锁" } }
        }
        if ($mine.result) {
            return @{ Result = $mine.result; QueueWaitMs = $mine.started - $mine.arrival
                BusyRetries = $mine.busyRetries; FirstBusyPid = $mine.firstBusyPid }
        }
        if ($mine.leader) {
            if ($mine.carrier) {
                $carrier = $items | Where-Object { $_.id -eq $mine.carrier }
                if (-not $carrier -or $carrier.result -or $carrier.leader -ne $carrier.id) {
                    throw '主屏宿主已退出，未收到副屏运行结果。'
                }
                return @{ Running = $true; Secondary = $true }
            } elseif ($items.id -notcontains $mine.leader) { throw '共享运行的发起方已退出，无法确认本次探针结果。' }
            return @{ Running = $true }
        }
        $now = Get-ProbeClockMs
        $active = @($items | Where-Object { -not $_.result -and ($_.leader -or $_.deadline -ge $now -or $_.id -eq $mine.id) })
        if ($active[0].id -ne $mine.id) { return @{ Wait = Get-ProbeWaitMessage $active $mine $now } }
        $blocker = Get-ProbeBlocker $Queue.UserHash
        if ($blocker) { return @{ Wait = Get-ProbeWaitMessage $active $mine $now $blocker } }
        if (-not $new -and $now -gt $mine.deadline) { return @{ Wait = '等待桌面空闲已超时' } }

        # 此处固定本轮名单，已经启动的检查绝不用于后来排队的请求。
        $batch = @($active | Where-Object { $_.key -eq $mine.key -and -not $_.leader })
        foreach ($item in $batch) {
            $item.leader = $mine.id
            $item.started = $now
        }
        Write-ProbeQueue $Queue.View $items
        return @{ Start = $batch.Count }
    } finally { $Queue.Mutex.ReleaseMutex() }
}

function Invoke-ProbeQueue([string]$Key, [scriptblock]$RunHost, [hashtable]$Plan = @{}) {
    $userHash = (Get-ProbeHash ("{0}\{1}" -f $env:USERDOMAIN, $env:USERNAME)).Substring(0, 24)
    $name = 'Local\Momoka.ProbeQueue.v1.' + $userHash + '.'
    $id = [guid]::NewGuid().ToString('N')
    $mutex = $memory = $view = $live = $null
    try {
        $live = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $name + $id)
        $mutex = [Threading.Mutex]::new($false, $name + 'lock')
        $memory = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateOrOpen($name + 'requests', 1048576)
        $view = $memory.CreateViewAccessor()
        $queue = @{ Mutex = $mutex; Name = $name; View = $view; UserHash = $userHash }
        $arrival = Get-ProbeClockMs
        $details = if ($Plan.Count) { [pscustomobject]$Plan }
        $request = [pscustomobject]@{ plan = $details; passedBy = 0; carrier = ''; id = $id; key = $Key; arrival = $arrival; deadline = $arrival + 1000L * $WaitSeconds
            leader = ''; started = 0; result = $null; busyRetries = 0; firstBusyPid = 0 }
        $completed = $null
        $running = $false
        $reason = ''
        while ($true) {
            $step = Update-ProbeQueue $queue $request $completed
            if ($step['Result']) { return $step }
            if ($step['Start']) {
                $completed = & $RunHost $step.Start $queue $request.id
                continue
            }
            # 等待共享宿主或发布其结果时，短暂的队列锁竞争不应消耗排队期限。
            if (-not $step['Pending']) {
                if (-not $running -and $step['Secondary']) {
                    Write-Host "已分配副屏 $($Plan.sections)，仅收渲染证据，完成后独立返回。"
                    $reason = ''
                }
                $running = $step['Running']
            }
            if ($running -or ($completed -and $step['Pending'])) {
                Start-Sleep -Milliseconds 100
                continue
            }
            $completed = $null
            $now = Get-ProbeClockMs
            if ($now -ge $request.deadline) { throw "探针排队超时（$($now - $arrival) ms）：$($step.Wait)。" }
            if ($reason -ne $step.Wait) {
                $reason = $step.Wait
                Write-Host "等待：$reason。"
            }
            Start-Sleep -Milliseconds ([Math]::Min(200L, $request.deadline - $now))
        }
    } finally {
        foreach ($handle in @($live, $view, $memory, $mutex)) { if ($handle) { $handle.Dispose() } }
    }
}
