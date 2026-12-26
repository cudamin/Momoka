[CmdletBinding()]
param(
    [string]$Exe = '',
    [ValidateSet('', 'accounts')]
    [string]$Profile = '',
    [ValidateRange(0, 86400)]
    [int]$WaitSeconds = 600
)

# 仅在已连接两块显示器的交互桌面手动运行。保留每轮独立归档，包括失败现场。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$archive = Join-Path (Split-Path -Parent $PSScriptRoot) ('artifacts/probes/dual-test-' + [guid]::NewGuid().ToString('N'))
Write-Host "双屏实跑归档 $archive"
$selection = @{}
if ($Profile) { $selection.Profile = $Profile }
& (Join-Path $PSScriptRoot 'probe-gate.ps1') -DualScreen -CopyScreenshots -Exe $Exe -ArchiveDirectory $archive -WaitSeconds $WaitSeconds @selection
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$summary = Get-Content -LiteralPath (Join-Path $archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
if ($summary.kind -cne 'probe-dual-screen' -or $summary.verdict -cne 'pass' -or
    $summary.primaryExit -ne 0 -or $summary.secondaryExit -ne 0) {
    throw '双屏回执没有确认两个探针都成功退出。'
}
if ($summary.primaryPid -notmatch '^[1-9]\d*$' -or $summary.secondaryPid -notmatch '^[1-9]\d*$' -or
    $summary.primaryPid -eq $summary.secondaryPid -or [double]$summary.overlapMs -le 0) {
    throw '未记录两个不同进程同时运行的时间。'
}
if ($summary.primaryDisplay -notmatch '^[0-9]+$' -or $summary.secondaryDisplay -notmatch '^[0-9]+$' -or
    $summary.primaryDisplay -eq $summary.secondaryDisplay) {
    throw '窗口没有分别落在两块不同的显示器上。'
}

function Read-DualScreenEvidence([string]$Side) {
    $directory = Join-Path $archive $Side
    $report = Get-Content -LiteralPath (Join-Path $directory 'shell-probe.json') -Raw -Encoding utf8 | ConvertFrom-Json
    if (-not $report) { throw "$Side 没有执行用例。" }
    foreach ($check in $report) {
        if ($check.Passed -isnot [bool] -or -not $check.Passed) { throw "$Side 用例未通过 $($check.Name)" }
    }
    $scope = Get-Content -LiteralPath (Join-Path $directory 'shell-probe-scope.txt') -Encoding utf8 -TotalCount 1
    if ($scope -notmatch '^执行区域：(.+)$') { throw "$Side 缺少实际执行分区。" }
    $sections = @($Matches[1] -split ',\s*')
    $pictures = @(Get-ChildItem -LiteralPath (Join-Path $directory 'screens') -Recurse -File -Filter '*.png')
    if ($pictures | Where-Object { $_.Length -eq 0 }) { throw "$Side 有空截图。" }
    return [pscustomobject]@{
        Sections = $sections
        Screens = @($pictures | Where-Object { $_.Name -like '*-screen.png' }).Count
        Renders = @($pictures | Where-Object { $_.Name -like '*-render.png' }).Count
    }
}

$primary = Read-DualScreenEvidence 'primary'
$secondary = Read-DualScreenEvidence 'secondary'
if ($primary.Screens -lt 1 -or $secondary.Renders -lt 1 -or $secondary.Screens -ne 0) {
    throw "主屏实屏图 $($primary.Screens) 张，副屏渲染图 $($secondary.Renders) 张，副屏实屏图应为 0 张，实际 $($secondary.Screens) 张。"
}
if ($Profile -eq 'accounts') {
    if (($primary.Sections -join ',') -cne 'accounts,jellyfin-upload,shell' -or
        ($secondary.Sections -join ',') -cne 'jellyfin-latest,plex-state') {
        throw "账号预设分区不符，主屏 $($primary.Sections)，副屏 $($secondary.Sections)。"
    }
} elseif (($primary.Sections -join ',') -cne 'plex-state' -or ($secondary.Sections -join ',') -cne 'jellyfin-latest' -or
    $primary.Screens -ne 20 -or $secondary.Renders -ne 4) {
    throw "默认组合应为主屏 plex-state 20 张实屏图、副屏 jellyfin-latest 4 张渲染图。实际 $($primary.Sections) $($primary.Screens) 张、$($secondary.Sections) $($secondary.Renders) 张。"
}
Write-Output "双屏实跑通过，重叠 $($summary.overlapMs) 毫秒，主屏 $($primary.Screens) 张实屏图，副屏 $($secondary.Renders) 张渲染图。归档 $archive"
exit 0
