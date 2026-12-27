[CmdletBinding()]
param()

# 使用独立共享内存和互斥量，走正式入队、选取、共享和交接。只替换外部桌面占用及进程存活查询。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'probe-queue.ps1')
. (Join-Path $PSScriptRoot 'probe-plan.ps1')
. (Join-Path $PSScriptRoot 'probe-dispatch.ps1')
$WaitSeconds = 30
$busy = $true
function Get-ProbeBlocker { if ($busy) { return '桌面占用' } return '' }
function Test-ProbeWaiter { return $true }
function New-OrderRequest([string]$Id, [string]$Section, [int]$Seconds, [bool]$Priority = $true) {
    $now = Get-ProbeClockMs
    return [pscustomobject]@{ id = $Id; key = $Id; arrival = $now; deadline = $now + 30000
        leader = ''; started = 0; result = $null; busyRetries = 0; firstBusyPid = 0; carrier = ''; passedBy = 0
        plan = [pscustomobject]@{ sections = $Section; cost = $Seconds; priority = $Priority
            dispatchKey = ''; render = $false; host = $false } }
}
function Assert-Order([string]$Expected) {
    $actual = (@(Read-ProbeQueue $queue.View).id -join ',')
    if ($actual -cne $Expected) { throw "队列顺序错误，期望 $Expected，实际 $actual。" }
}

# 同一对请求分别在主屏排队和已经启动时相遇。两者都很短，只有能接单才有理由让行。
function Test-SecondaryMatch([string]$Sections, [bool]$Expected, [string]$Build = 'compatible') {
    $pending = New-OrderRequest ([guid]::NewGuid().ToString('N')) $Sections 15
    $pending.plan.host = $pending.plan.render = $true
    $pending.plan.dispatchKey = $Build
    $primary = New-OrderRequest 'primary' 'shaders' 30
    $primary.plan.host = $true
    $primary.plan.dispatchKey = 'compatible'
    $primary.plan | Add-Member -NotePropertyName firstSecondary -NotePropertyValue 'plex-state'

    Write-ProbeQueue $queue.View @($pending)
    $null = Update-ProbeQueue $queue $primary $null
    $ordered = @(Read-ProbeQueue $queue.View)
    $ahead = $ordered[0].id -eq $primary.id
    $passes = ($ordered | Where-Object { $_.id -eq $pending.id }).passedBy

    $primary.leader = $primary.id
    $primary.started = Get-ProbeClockMs
    Write-ProbeQueue $queue.View @($primary)
    $message = (Update-ProbeQueue $queue $pending $null).Wait
    $promised = $message.Contains('可提前分配副屏')
    $ticket = Take-ProbeSecondary $queue $primary.id $primary.plan
    $accepted = $null -ne $ticket
    $detail = "$Sections ($Build) 提前=$ahead 让行=$passes 提示=$promised 接单=$accepted"
    if ($ahead -ne $Expected -or $passes -ne [int]$Expected -or $promised -ne $Expected -or $accepted -ne $Expected -or
        ($accepted -and ($ticket.Id -ne $pending.id -or $ticket.Sections -cne $Sections))) {
        throw "副屏接单资格与预期 $Expected 不符。$detail"
    }
    Write-Output $detail
}

$memory = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew(('Momoka.TestOrder.' + [guid]::NewGuid().ToString('N')), 1048576)
$queue = @{ Mutex = [Threading.Mutex]::new(); Name = ''; View = $memory.CreateViewAccessor(); UserHash = 'fixture' }
try {
    $long = New-OrderRequest 'long' 'library,search' 600
    $one = New-OrderRequest 'one' 'calendar' 20
    $two = New-OrderRequest 'two' 'fnnas-menu' 25
    $three = New-OrderRequest 'three' 'calendar' 20
    foreach ($item in @($long, $one, $two, $three)) { $null = Update-ProbeQueue $queue $item $null }
    Assert-Order 'one,two,long,three'
    if ((Get-ProbeCost @('calendar')) -ge (Get-ProbeCost @('library', 'search'))) { throw '单个日历检查应优先于长检查。' }
    $busy = $false
    $start = Update-ProbeQueue $queue $one $null
    if ($start.Start -ne 1) { throw '短任务未获得执行权。' }
    $info = Update-ProbeQueue $queue $long $null
    if ($info.Wait -notmatch '队列 4' -or $info.Wait -notmatch '前面 2' -or $info.Wait -notmatch 'calendar' -or $info.Wait -notmatch '粗估') {
        throw "缺少队列信息。$($info.Wait)"
    }
    $null = Update-ProbeQueue $queue $one @{ busy = $false; exitCode = 0 }
    if ((Update-ProbeQueue $queue $two $null).Start -ne 1) { throw '第二份短任务未启动。' }
    $null = Update-ProbeQueue $queue $two @{ busy = $false; exitCode = 0 }
    if ((Update-ProbeQueue $queue $long $null).Start -ne 1) { throw '长任务被连续越过。' }
    $null = Update-ProbeQueue $queue (New-OrderRequest 'late' 'calendar' 20) $null
    Assert-Order 'one,two,long,three,late'

    $busy = $true
    foreach ($type in @('performance', 'legacy')) {
        $barrier = New-OrderRequest 'barrier' $type 300 $false
        if ($type -eq 'legacy') {
            foreach ($key in @('plan', 'passedBy', 'carrier')) { $barrier.PSObject.Properties.Remove($key) }
        }
        Write-ProbeQueue $queue.View @($barrier)
        $null = Update-ProbeQueue $queue $one $null
        Assert-Order 'barrier,one'
    }

    Test-SecondaryMatch 'shaders' $false
    Test-SecondaryMatch 'search-state' $true
    Test-SecondaryMatch 'plex-state' $true
    Test-SecondaryMatch 'search-state' $false 'other-build'
    Test-SecondaryMatch 'search-state,shaders' $false
    Test-SecondaryMatch 'accounts' $false
    Test-SecondaryMatch 'search-state,search-state' $false

    $render = New-OrderRequest 'render' 'plex-state' 30
    $render.plan.render = $true
    $render.plan.host = $true
    $render.plan.dispatchKey = 'compatible'
    $later = New-OrderRequest 'later' 'search-state' (Get-ProbeCost @('search-state'))
    $later.plan.render = $later.plan.host = $true
    $later.plan.dispatchKey = 'compatible'
    Write-ProbeQueue $queue.View @($render)
    $null = Update-ProbeQueue $queue $later $null
    Assert-Order 'render,later'
    $main = New-OrderRequest 'main' 'accounts' 90
    $main.plan.host = $true
    $main.plan.dispatchKey = 'compatible'
    $main.plan.cost = 160
    Write-ProbeQueue $queue.View @($main)
    $null = Update-ProbeQueue $queue $render $null
    Assert-Order 'main,render'
    $main.plan.dispatchKey = 'other-build'
    Write-ProbeQueue $queue.View @($render)
    $null = Update-ProbeQueue $queue $main $null
    Assert-Order 'render,main'
    $main.plan.dispatchKey = 'compatible'
    Write-ProbeQueue $queue.View @($render)
    $null = Update-ProbeQueue $queue $main $null
    Assert-Order 'main,render'
    $render.leader = $render.id
    $render.carrier = $main.id
    $main.leader = $main.id
    $main.started = $render.started = Get-ProbeClockMs
    Write-ProbeQueue $queue.View @($main, $one, $render)
    $message = (Update-ProbeQueue $queue $one $null).Wait
    if ($message -notmatch '主屏 accounts、副屏 plex-state' -or $message -notmatch '180 秒') { throw "双屏未并行估算。$message" }
    if ($message -match '可提前分配副屏') { throw '主屏专用检查不应承诺副屏分配。' }
    $main.plan | Add-Member -NotePropertyName firstSecondary -NotePropertyValue 'plex-state'
    Write-ProbeQueue $queue.View @($main, $later)
    $message = (Update-ProbeQueue $queue $later $null).Wait
    if ($message -notmatch '组合副屏分区 plex-state' -or $message -notmatch '可提前分配副屏，主屏队列粗估') {
        throw "副屏等待提示未区分主屏队列和提前分配。$message"
    }
    Write-ProbeQueue $queue.View @($main, $one, $render)
    if (-not (Update-ProbeQueue $queue $render $null).Running) { throw '副屏应等待有效的主屏宿主。' }
    Write-ProbeQueue $queue.View @($render)
    $rejected = $false
    try { $null = Update-ProbeQueue $queue $render $null } catch { $rejected = $_.Exception.Message.Contains('副屏') }
    if (-not $rejected) { throw '副屏不能无限等待已消失的主屏。' }
    $main.result = @{ exitCode = 0 }
    Write-ProbeQueue $queue.View @($main, $render)
    $rejected = $false
    try { $null = Update-ProbeQueue $queue $render $null } catch { $rejected = $_.Exception.Message.Contains('副屏') }
    if (-not $rejected) { throw '副屏不能无限等待已结束的主屏。' }
    $render.result = @{ exitCode = 0 }
    Write-ProbeQueue $queue.View @($render)
    if ((Update-ProbeQueue $queue $render $null).Result.exitCode -ne 0) { throw '副屏完成后丢失回执。' }

    # 派单后第一位调用者取消。在主屏仍持有这批请求时，同伴不依赖其存活句柄。
    $main.result = $null
    $batch = @(foreach ($i in 1..2) {
        $member = New-OrderRequest ([guid]::NewGuid().ToString('N')) 'plex-state' 30
        $member.key = 'same-request'
        $member.plan = $render.plan
        $member
    })
    # 同键不能代替接单资格。即使夹在同批请求中，主屏专用分区也必须留下。
    $ineligible = New-OrderRequest ([guid]::NewGuid().ToString('N')) 'accounts' 80
    $ineligible.key = $batch[0].key
    $ineligible.plan.dispatchKey = 'compatible'
    $ineligible.plan.render = $true
    Write-ProbeQueue $queue.View @($main, $batch[0], $ineligible, $batch[1])
    $ticket = Take-ProbeSecondary $queue $main.id $main.plan
    if (($ticket.Ids -join ',') -cne ($batch.id -join ',')) { throw '副屏应只合并符合接单条件的两份请求。' }
    $ticket.Accepted = $true
    $remaining = @(Read-ProbeQueue $queue.View | Where-Object { $_.id -ne $ticket.Id })
    Write-ProbeQueue $queue.View $remaining
    if (-not (Update-ProbeQueue $queue $batch[1] $null).Running) { throw '首位取消影响已合并的同伴。' }
    Complete-ProbeSecondary $queue $main.id $ticket @{ ticket = $ticket.Id; exitCode = 0 }
    if ((Update-ProbeQueue $queue $batch[1] $null).Result.ticket -ne $ticket.Id) { throw '首位取消丢失同伴回执。' }
    Write-Output '通过探针队列顺序、两次让行上限、旧版兼容、等待提示、双屏调度和主屏退出检查。'
} finally {
    $queue.View.Dispose()
    $queue.Mutex.Dispose()
    $memory.Dispose()
}
