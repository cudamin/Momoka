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
    $snapshots = [ordered]@{
        primary = Read-ProbeEvidence $Run.Directory $Split.Primary -Request $Run.Screen -Role '主屏' -Display $pair.primaryDisplay
        secondary = Read-ProbeEvidence $Run.SecondaryDirectory $Split.Secondary -Request '副屏（仅渲染图，不作为主屏实拍）' -Role '非主屏' -Display $pair.secondaryDisplay
    }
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
    foreach ($role in $snapshots.Keys) {
        $evidence = $snapshots[$role]
        if (-not $evidence.ScreenMatches) {
            $screenType = if ($role -eq 'primary') { '主屏' } else { '非主屏' }
            $issues += "$screenType 窗口实际位置不匹配"
        }
        $folder = Join-Path $archive $role
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        Write-ProbeEvidence $evidence $folder
        $checks = $evidence.Checks
        $red = @($evidence.Failed | ForEach-Object { $_.Name })
        $failed += $red.Count
        $total += $checks.Count
        $reports[$role] = [ordered]@{
            sections = $evidence.Sections; screenActual = $evidence.ScreenActual; directory = $evidence.Directory
            total = $checks.Count; failed = $red
            reportSha256 = $evidence.ReportSha256
            scopeSha256 = $evidence.ScopeSha256
        }
        Write-Host "$($evidence.Screen) $($checks.Count) 项，失败 $($red.Count) 项 $($red -join '、')"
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
