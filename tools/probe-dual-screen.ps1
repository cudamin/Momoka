# 与 DualScreenProbe.ValidateSections 双层核对。主屏保留系统输入，副屏只做不需激活的匿名检查。
$renderSections = @('plex-state', 'jellyfin-latest', 'shaders', 'person-layout', 'search-state')
$foregroundSections = @('shell', 'accounts', 'jellyfin-upload', 'calendar', 'fnnas-menu', 'jellyfin-card-menu', 'plex-menu', 'svp')

function Split-ProbeSections([string[]]$Selected) {
    $render = $renderSections
    $foreground = $foregroundSections
    $unsupported = @($Selected | Where-Object { $_ -notin $render -and $_ -notin $foreground })
    if ($unsupported.Count) { throw "以下分区需要独占桌面，请单屏运行：$($unsupported -join ',')" }
    $primary = @($Selected | Where-Object { $_ -in $foreground })
    $secondary = @($Selected | Where-Object { $_ -in $render })
    if (-not $primary.Count -and $secondary.Count -gt 1) {
        $primary = @($secondary[0])
        $secondary = @($secondary | Select-Object -Skip 1)
    }
    if (-not $primary.Count -or -not $secondary.Count) { throw '双屏需要两个可分开的分区，至少一个支持副屏渲染。' }
    return @{ Primary = $primary; Secondary = $secondary }
}

function Read-ProbePair([string]$Directory, [int]$ProcessId) {
    $path = Join-Path $Directory 'logs/dual-screen.json'
    $pair = Get-Content -LiteralPath $path -Raw -Encoding utf8 | ConvertFrom-Json
    $expected = [IO.Path]::GetFileName($Directory) -creplace '-[0-9]+$', ('-' + $pair.secondaryPid)
    if ($pair.primaryPid -ne $ProcessId -or $pair.secondaryPid -eq $ProcessId -or
        $pair.secondaryPid -notmatch '^[1-9][0-9]*$' -or $pair.secondaryDirectory -cne $expected) {
        throw "双屏进程或匿名目录不匹配：$path"
    }
    return $pair
}

function Test-SecondaryPictures([string]$Directory, [string[]]$Selected) {
    $pictures = @(Get-ChildItem -LiteralPath (Join-Path $Directory 'logs') -File -Filter '*.png' -Recurse)
    if ($pictures | Where-Object { $_.Name -like '*-screen.png' -or -not $_.Length }) { return $false }
    if ($Selected -ne 'search-state') { return [bool]($pictures | Where-Object { $_.Name -like '*-render.png' }) }
    return $pictures.Count -eq 0
}

function Write-DualScreenResult($Run, $Split) {
    $pair = $Run.Pair
    $archive = New-Archive 'dual-screen'
    Copy-Item -LiteralPath (Join-Path $Run.Directory 'logs/dual-screen.json') -Destination $archive
    $total = 0
    $failed = 0
    $issues = @()
    if ($Run.ExitCode -ne 0 -or $pair.primaryExit -ne 0 -or $pair.secondaryExit -ne 0) { $issues += '宿主退出异常' }
    if (-not (Test-SecondaryPictures $Run.SecondaryDirectory $Split.Secondary)) { $issues += '副屏截图类型或数量不符' }
    if ($pair.primaryDisplay -eq $pair.secondaryDisplay -or $pair.overlapMs -le 0 -or
        $pair.overlapMs -gt $Run.Queue.Result.executionMs) { $issues += '缺少两块不同屏幕同时运行的证据' }
    $reports = [ordered]@{}
    foreach ($role in @('primary', 'secondary')) {
        $isMain = $role -eq 'primary'
        $source = if ($isMain) { $Run.Directory } else { $Run.SecondaryDirectory }
        $display = if ($isMain) { $pair.primaryDisplay } else { $pair.secondaryDisplay }
        $screenType = if ($isMain) { '主屏' } else { '非主屏' }
        $note = if ($isMain) { $Run.Screen } else { '副屏（仅渲染图，不作为主屏实拍）' }
        $line = Get-ScreenLine $source
        if ($display -notmatch '^[0-9]+$' -or $line -notmatch "^主窗口开在第 [1-9][0-9]* 块屏幕（共 [1-9][0-9]* 块，$screenType），.*，显示器 $display$") {
            $issues += "$screenType 窗口实际位置不匹配"
        }
        $folder = Join-Path $archive $role
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        Copy-Evidence $source $folder ([bool]$CopyScreenshots) $note $line
        Assert-Scope $folder $Split[$role]
        $json = Get-JsonPath $folder
        $checks = @(Read-Checks $json)
        $red = @($checks | Where-Object { -not $_.Passed } | ForEach-Object { $_.Name })
        $failed += $red.Count
        $total += $checks.Count
        $reports[$role] = [ordered]@{
            sections = $Split[$role]; screenActual = $line; directory = $source
            total = $checks.Count; failed = $red
            reportSha256 = (Get-FileHash -LiteralPath $json).Hash
            scopeSha256 = (Get-FileHash -LiteralPath (Join-Path $folder 'shell-probe-scope.txt')).Hash
        }
        Write-Host "$note $($checks.Count) 项，失败 $($red.Count) 项 $($red -join '、')"
    }
    # 独立回执不生成单屏 originalRun。子目录即使单独分析也不能把渲染图当作主屏实拍。
    $summary = [ordered]@{
        schemaVersion = 1; kind = 'probe-dual-screen'; generatedAt = [DateTime]::UtcNow.ToString('o')
        verdict = if ($failed -or $issues.Count) { 'fail' } else { 'pass' }
        total = $total; failed = $failed; issues = $issues; reports = $reports
        primaryPid = $pair.primaryPid; secondaryPid = $pair.secondaryPid
        primaryDisplay = $pair.primaryDisplay; secondaryDisplay = $pair.secondaryDisplay
        primaryExit = $pair.primaryExit; secondaryExit = $pair.secondaryExit; hostExitCode = $Run.ExitCode
        overlapMs = $pair.overlapMs; executionMs = $Run.Queue.Result.executionMs
        queueWaitMs = $Run.Queue.QueueWaitMs; sharedCount = $Run.Queue.Result.sharedCount
        buildSha256 = $Run.BuildSha256; executable = $Run.Executable
    }
    [IO.File]::WriteAllText((Join-Path $archive 'summary.json'), (ConvertTo-Json -InputObject $summary -Depth 6) + [Environment]::NewLine, $utf8)
    Write-Host "双屏 $($summary.verdict)，同时运行 $($pair.overlapMs) ms。$($issues -join '、') 证据：$archive"
    return [int]($summary.verdict -ne 'pass')
}
