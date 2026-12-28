# 与 DualScreenProbe.ValidateSections 双层核对。主屏保留系统输入，副屏只做不需激活的匿名检查。
$renderSections = @('plex-state', 'jellyfin-latest', 'shaders', 'person-layout', 'search-state')
$foregroundSections = @('shell', 'accounts', 'jellyfin-upload', 'calendar', 'fnnas-menu', 'jellyfin-card-menu', 'plex-menu', 'svp')

# 排队、等待提示和实际派单共用同一对计划。首份副屏检查结束后可以再接相同分区，
# 只有主屏分区始终占用。与宿主 ValidateSections 一致，拒绝重复或未获准的副屏分区。
function Test-ProbeSecondaryMatch($Primary, $Candidate) {
    if (-not $Primary -or -not $Candidate -or -not $Primary.host -or -not $Candidate.render -or
        -not $Primary.dispatchKey -or $Primary.dispatchKey -cne $Candidate.dispatchKey) { return $false }

    $occupied = @($Primary.sections -split ',')
    foreach ($section in ($Candidate.sections -split ',')) {
        if ($section -cnotin $renderSections -or $section -in $occupied) { return $false }
        $occupied += $section
    }
    return $true
}

function Test-ProbeDispatchBuild([string]$Target) {
    $assembly = [IO.Path]::ChangeExtension($Target, '.dll')
    if (-not [IO.File]::Exists($assembly)) { return $false }
    $bytes = [IO.File]::ReadAllBytes($assembly)
    return (Test-ProbeMarker $bytes 'Momoka.ProbeDispatch' '1') -and (Test-ProbeMarker $bytes 'Momoka.DualScreen' '1')
}

# 从门禁的绑定参数生成一次运行计划。只有 Queue 和 Key 进入共享内存，路径与构建细节留在本进程。
function New-ProbeRunPlan([Collections.IDictionary]$Options) {
    $selected = @(Resolve-Selection $Options)
    $fixedPair = [bool]$Options['DualScreen']
    $screen = [int]$Options['Screen']
    $foreground = @()
    $render = @()
    $unsupported = @()
    foreach ($section in $selected) {
        if ($section -in $foregroundSections) { $foreground += $section }
        elseif ($section -in $renderSections) { $render += $section }
        else { $unsupported += $section }
    }
    $canSplit = $selected.Count -gt 1 -and $render.Count -gt 0 -and -not $unsupported.Count
    if ($fixedPair) {
        if ($unsupported.Count) { throw "以下分区需要独占桌面，请单屏运行：$($unsupported -join ',')" }
        if (-not $canSplit) { throw '双屏需要两个可分开的分区，至少一个支持副屏渲染。' }
    }

    $target = if ($Options['Exe']) { [IO.Path]::GetFullPath($Options['Exe']) } else { $defaultProbeExe }
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "带探针验证件不存在：$target；请先运行 tools/publish.ps1 -WithProbes。" }
    Assert-ProbeExecutable $target -RequireDualScreen:$fixedPair
    $build = Get-ProbeBuild $target

    # 不参与开发调度的请求仍可共享相同运行，例如显式指定主屏或开启严格判定。
    $independent = $Options['NoCoalesce'] -or $Options['Baseline'] -or $Options['UpdateBaseline'] -or
        $selected.Count -eq $allSections.Count -or (Get-Item Env:MOMOKA_PROBE_*) -or
        ($selected -match '^(performance(?:-journey|-scroll|-lifetime|-rows|-posters|-volume)?|motion-volume|motion-rows|motion-posters|motion-preferences|library-return|filter-return|preview-layout|design-tokens|more-forms|selection-surfaces|selection-hosts|poster-press|sidebar-pointer|wall-pointer|chapter-pointer|motion|micro-motion|settings-scroll)$')
    $priority = -not ($independent -or $fixedPair -or $Options['SingleScreen'] -or $Options.ContainsKey('Screen') -or
        $Options['Strict'] -or ($selected -match '^(playback|library-paging)$'))
    $dispatch = $priority -and -not $unsupported.Count -and (Test-ProbeDispatchBuild $target) -and (Get-ProbeDisplayCount) -gt 1
    $primary = $selected
    $secondary = @()
    if ($fixedPair -or ($dispatch -and $canSplit)) {
        $primary = $foreground
        $secondary = $render
        if (-not $primary.Count) {
            $primary = @($render[0])
            $secondary = @($render | Select-Object -Skip 1)
        }
    }

    # 保持队列 v1 的字段和摘要顺序。分区顺序不参与共享判断，但主副屏分工必须相同。
    $identity = @($root, $target, $build.Hash, $env:LOCALAPPDATA)
    $key = if ($independent) { [guid]::NewGuid().ToString('N') } else {
        $sections = ($primary | Sort-Object) -join ','
        Get-ProbeHash (($identity + @($screen, $sections, [bool]$Options['Strict'])) -join '|')
    }
    $queue = @{ sections = $primary -join ','; cost = Get-ProbeCost $primary; priority = $priority
        dispatchKey = ''; render = $false; host = $dispatch }
    if ($dispatch) {
        $queue.dispatchKey = Get-ProbeHash ((@('dispatch-v1') + $identity) -join '|')
        # 自动组合可以继续接单，但不能把整份组合交给其他主屏。
        $queue.render = -not $secondary.Count -and -not $foreground.Count
        $key = Get-ProbeHash ("dispatch|$key")
    }
    if ($secondary.Count) {
        $queue.firstSecondary = $secondary -join ','
        $queue.cost = [Math]::Max($queue.cost, (Get-ProbeCost $secondary))
        $key = Get-ProbeHash ("dual|$key|" + (($secondary | Sort-Object) -join ','))
    }
    return @{ Target = $target; Build = $build; Screen = $screen; Primary = $primary; Secondary = $secondary
        Queue = $queue; Key = $key }
}
