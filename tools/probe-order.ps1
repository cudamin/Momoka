# 分区以秒为单位的排队粗估，便于识别短检查。既不作为超时依据，也不改变实际用例范围。
function Get-ProbeCost([string[]]$Sections) {
    $seconds = @{
        'calendar' = 20; 'jellyfin-latest' = 5; 'plex-state' = 30; 'shaders' = 15
        'person-layout' = 10; 'search-state' = 5
        'fnnas-menu' = 25; 'emby-card-menu' = 30; 'jellyfin-card-menu' = 30; 'plex-menu' = 30
        'library' = 600; 'library-controls' = 500; 'library-paging' = 70; 'settings' = 400
        'moviepilot' = 500; 'moviepilot-resources' = 130; 'accounts' = 80; 'shell' = 75
        'performance-scroll' = 30; 'performance' = 160; 'music' = 120
    }
    $total = 0
    foreach ($name in $Sections) {
        if ($seconds.ContainsKey($name)) { $total += $seconds[$name] }
        else { $total += 90 }
    }
    return [Math]::Max(1, $total)
}

# 只在入队时调整一次。直接保存队列顺序，让同时运行的旧脚本也看到相同队首。
function Add-ProbeRequest([object[]]$Items, $Request) {
    $position = $Items.Count
    $plan = $Request.plan
    if ($plan -and $plan.priority) {
        for ($i = $Items.Count - 1; $i -ge 0; $i--) {
            $older = $Items[$i]
            if ($older.result) { continue }
            # 禁止越过已启动、旧版、专用检查或已经让行两次的任务。
            if ($older.leader -or -not $older.PSObject.Properties['plan'] -or -not $older.plan -or
                -not $older.plan.priority -or $older.passedBy -ge 2) { break }
            $sameBuild = $plan.dispatchKey -and $plan.dispatchKey -ceq $older.plan.dispatchKey
            $pair = $sameBuild -and $plan.host -and -not $plan.render -and $older.plan.render
            $short = $plan.cost -le 60 -and $older.plan.cost -ge 120
            if (-not $pair -and (-not $short -or ($sameBuild -and $plan.render -and $older.plan.host))) { break }
            $older.passedBy++
            $position = $i
        }
    }
    $ordered = [Collections.Generic.List[object]]::new()
    $ordered.AddRange($Items)
    $ordered.Insert($position, $Request)
    return $ordered
}

function Get-ProbeWaitMessage([object[]]$Active, $Mine, [long]$Now, [string]$Reason) {
    $ahead = 0
    $running = @()
    $estimated = 0
    $remaining = 0
    $known = -not $Reason
    $canDispatch = $false
    $seen = @{}
    $before = $true
    foreach ($item in $Active) {
        if ($item.id -eq $Mine.id) { $before = $false; continue }
        if ($before) { $ahead++ } elseif (-not $item.leader) { continue }
        if (-not $item.PSObject.Properties['plan'] -or -not $item.plan) { $known = $false; continue }
        if ($item.leader) {
            if ($item.id -ne $item.leader) { continue }
            $side = if ($item.carrier) { '副屏' } else { '主屏' }
            if ($item.plan.sections -cmatch '^[a-z0-9,-]+$') { $running += "$side $($item.plan.sections)" }
            if ($item.plan.PSObject.Properties['firstSecondary'] -and $item.plan.firstSecondary -cmatch '^[a-z0-9,-]+$') {
                $running += "组合副屏分区 $($item.plan.firstSecondary)"
            }
            if (-not $item.carrier -and $item.plan.host -and $Mine.plan -and $Mine.plan.render -and
                $item.plan.dispatchKey -ceq $Mine.plan.dispatchKey -and $Mine.plan.sections -notin ($item.plan.sections -split ',')) {
                $canDispatch = $true
            }
            $left = $item.plan.cost - [Math]::Floor(($Now - $item.started) / 1000)
            if ($left -le 0) { $known = $false }
            $remaining = [Math]::Max([double]$remaining, $left)
        } elseif (-not $seen.ContainsKey($item.key) -and $item.key -ne $Mine.key) {
            $seen[$item.key] = $true
            $estimated += $item.plan.cost
        }
    }
    if (-not $Reason) { $Reason = '前面的探针尚未结束' }
    $activity = if ($running.Count) { '，正在运行 ' + ($running -join '、') } else { '' }
    # 半分钟取整，避免每次轮询刷屏。外部占用与旧版请求没有可用的结束时间。
    $estimate = if ($known) { '粗估还需约 ' + ([Math]::Max(1.0, [Math]::Ceiling(($estimated + $remaining) / 30)) * 30) + ' 秒' }
        else { '剩余时间暂无法估算' }
    if ($canDispatch) { $estimate = "可提前分配副屏，主屏队列$estimate" }
    return "$Reason（队列 $($Active.Count) 份，前面 $ahead 份$activity，$estimate）"
}
