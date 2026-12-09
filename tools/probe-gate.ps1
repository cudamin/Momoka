[CmdletBinding()]
param(
    [ValidateSet('run', 'analyze', 'selftest')]
    [string]$Mode = 'run',
    [string]$Profile = '',
    [string[]]$Section = @(),
    [string]$ReportDirectory = '',
    [string]$Exe = '',
    # 0 是主屏（按 Windows 的 IsPrimary 认，不看枚举顺序）；1..9 是枚举序号。
    [ValidateRange(0, 9)]
    [int]$Screen = 0,
    [string]$Baseline = '',
    [switch]$UpdateBaseline,
    [switch]$Strict,
    [switch]$CopyScreenshots,
    [string]$ArchiveDirectory = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$utf8 = [Text.UTF8Encoding]::new($false)
$script:screenActual = ''

# 这些值与 src/Momoka.Core/Infrastructure/ShellProbeSections.cs 的 CLI 契约一一对应。
# -Selftest 会解析那份源码，任何一边新增或改名都会在这里报红，避免探针门禁悄悄漏分区。
$allSections = @(
    'shell', 'settings', 'shortcuts', 'shaders', 'svp', 'library', 'detail-cards', 'person',
    'search', 'moviepilot', 'moviepilot-resources', 'moviepilot-client-features', 'calendar', 'anibt', 'accounts', 'covers', 'favorites', 'playback',
    'metadata', 'performance', 'materials', 'plex-state', 'jellyfin-latest', 'jellyfin-upload',
    'music', 'motion', 'fnnas-subtitles'
)

$profiles = @{
    'ui' = @('shell', 'settings', 'shortcuts', 'library', 'detail-cards', 'person', 'search',
        'covers', 'favorites', 'moviepilot', 'moviepilot-resources', 'calendar', 'materials')
    'library' = @('library', 'detail-cards', 'person', 'search', 'covers', 'favorites')
    'moviepilot' = @('moviepilot', 'moviepilot-resources', 'moviepilot-client-features', 'calendar')
    'player' = @('playback', 'performance')
    'settings' = @('settings', 'shortcuts', 'materials')
    'accounts' = @('shell', 'accounts', 'plex-state', 'jellyfin-latest', 'jellyfin-upload')
    'all' = $allSections
}

function Resolve-Selection {
    if ($Profile -and $Section.Count) { throw '-Profile 与 -Section 不能同时使用。' }
    if (-not $Profile -and -not $Section.Count) { throw '需要 -Profile，或 -Section 指定至少一个分区。' }
    if ($Profile) {
        if (-not $profiles.ContainsKey($Profile)) {
            throw "未知探针预设：$Profile；可用：$((($profiles.Keys | Sort-Object) -join ', '))"
        }
        return @($profiles[$Profile])
    }
    $selected = @()
    foreach ($name in $Section) {
        foreach ($part in ($name -split ',')) {
            $value = $part.Trim().ToLowerInvariant()
            if (-not $value) { continue }
            if ($allSections -notcontains $value) {
                throw "未知探针分区：$part；可用：$($allSections -join ', ')"
            }
            if ($selected -notcontains $value) { $selected += $value }
        }
    }
    if (-not $selected.Count) { throw '-Section 没有给出有效分区。' }
    return $selected
}

function Get-JsonPath([string]$Directory) {
    $candidates = @(
        (Join-Path $Directory 'logs/shell-probe.json'),
        (Join-Path $Directory 'shell-probe.json')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    throw "目录里没有 shell-probe.json：$Directory"
}

function Assert-UniqueCheckName([hashtable]$Names, [string]$Name, [string]$Source) {
    if ($Names.ContainsKey($Name)) { throw "${Source}存在重名检查，无法按名称比较：$Name" }
    $Names[$Name] = $true
}

function Read-Checks([string]$JsonPath) {
    try {
        $data = Get-Content -LiteralPath $JsonPath -Raw -Encoding utf8 | ConvertFrom-Json
    } catch {
        throw "探针报告不是合法 JSON：$JsonPath；$($_.Exception.Message)"
    }
    # PowerShell 7 把 JSON 的 [] 读成 $null；空报告与「不是数组」必须分开报，
    # 否则自测与真实运行都会把「没执行任何检查」误报成格式错误。
    if ($null -eq $data) { throw "探针报告没有执行任何检查：$JsonPath" }
    if ($data -isnot [System.Array]) { throw "探针报告必须是检查数组：$JsonPath" }
    if ($data.Count -eq 0) { throw "探针报告没有执行任何检查：$JsonPath" }
    $checks = @()
    $names = @{}
    foreach ($item in $data) {
        $name = [string]$item.Name
        if (-not $name) { throw "探针报告存在空名称：$JsonPath" }
        Assert-UniqueCheckName $names $name '探针报告'
        if ($item.Passed -isnot [bool]) { throw "探针报告缺少布尔 Passed：$name" }
        $checks += [pscustomobject]@{
            Name = $name
            Passed = [bool]$item.Passed
            Detail = [string]$item.Detail
        }
    }
    return $checks
}

function Read-Baseline([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "基线不存在：$Path" }
    try {
        $data = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json
    } catch {
        throw "基线不是合法 JSON：$Path；$($_.Exception.Message)"
    }
    $items = if ($data -is [System.Array]) { $data } elseif ($data.PSObject.Properties.Name -contains 'checks') { @($data.checks) } else {
        throw "基线格式不认识：$Path"
    }
    $passed = @{}
    $failed = @{}
    $names = @{}
    foreach ($item in $items) {
        $name = [string]$item.name
        if (-not $name) { $name = [string]$item.Name }
        if (-not $name) { throw "基线存在空名称：$Path" }
        Assert-UniqueCheckName $names $name '基线'
        if ($item.passed -is [bool]) { $value = [bool]$item.passed }
        elseif ($item.Passed -is [bool]) { $value = [bool]$item.Passed }
        else { throw "基线缺少布尔 passed：$name" }
        if ($value) { $passed[$name] = $true } else { $failed[$name] = $true }
    }
    $sections = @()
    if ($data.PSObject.Properties.Name -contains 'sections') { $sections = @($data.sections | ForEach-Object { [string]$_ }) }
    return [pscustomobject]@{ Passed = $passed; Failed = $failed; Sections = $sections }
}

function New-Archive([string]$Label) {
    $base = if ($ArchiveDirectory) { [IO.Path]::GetFullPath($ArchiveDirectory) } else {
        Join-Path $root ('artifacts/probes/' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + $Label)
    }
    $allowed = [IO.Path]::GetFullPath((Join-Path $root 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    if (-not $base.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) {
        throw '探针归档必须位于本树 artifacts 下。'
    }
    if (Test-Path -LiteralPath $base) { throw "探针归档目录必须新建，不能覆盖已有证据：$base" }
    [IO.Directory]::CreateDirectory($base) | Out-Null
    return $base
}

function Get-ScreenLine([string]$RunDirectory) {
    # 探针宿主把「主窗口开在第 N 块屏幕（共 M 块，主屏/非主屏）」写进本轮 logs/app-*.log；
    # 归档里留下这一行，报告才说得出实屏证据拍在哪块屏上。
    $logs = Join-Path $RunDirectory 'logs'
    if (-not (Test-Path -LiteralPath $logs -PathType Container)) { return '' }
    $log = @(Get-ChildItem -LiteralPath $logs -File -Filter 'app-*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1)
    if (-not $log.Count) { return '' }
    $line = @(Select-String -LiteralPath $log[0].FullName -Pattern '主窗口开在第' -Encoding utf8 -ErrorAction SilentlyContinue)
    if (-not $line.Count) { return '' }
    return ([string]$line[-1].Line -replace '^.*主窗口开在第', '主窗口开在第').Trim()
}

function Copy-Evidence([string]$RunDirectory, [string]$Archive, [bool]$CopyPng, [string]$ScreenNote) {
    $json = Get-JsonPath $RunDirectory
    Copy-Item -LiteralPath $json -Destination (Join-Path $Archive 'shell-probe.json')
    $scope = Join-Path (Split-Path $json -Parent) 'shell-probe-scope.txt'
    if (Test-Path -LiteralPath $scope -PathType Leaf) {
        Copy-Item -LiteralPath $scope -Destination (Join-Path $Archive 'shell-probe-scope.txt')
    }
    $actual = Get-ScreenLine $RunDirectory
    $requestText = if ($ScreenNote) { $ScreenNote } else { '未指定（归档分析）' }
    $actualText = if ($actual) { $actual } else { '本轮运行日志里没有开屏记录' }
    [IO.File]::WriteAllText((Join-Path $Archive 'screen.txt'),
        "请求：$requestText`n实际：$actualText`n", $utf8)
    $script:screenActual = $actual
    $screens = @(Get-ChildItem -LiteralPath $RunDirectory -Recurse -File -Filter '*.png' -ErrorAction SilentlyContinue)
    $lines = @("共 $($screens.Count) 张截图", '原始目录：' + [IO.Path]::GetFullPath($RunDirectory))
    foreach ($screen in $screens) {
        $lines += ('{0}  {1} 字节' -f $screen.FullName, $screen.Length)
        if ($CopyPng) {
            $relative = $screen.FullName.Substring([IO.Path]::GetFullPath($RunDirectory).Length).TrimStart('\', '/')
            $target = Join-Path $Archive ('screens/' + $relative)
            [IO.Directory]::CreateDirectory((Split-Path $target -Parent)) | Out-Null
            Copy-Item -LiteralPath $screen.FullName -Destination $target
        }
    }
    [IO.File]::WriteAllText((Join-Path $Archive 'screens.txt'), ($lines -join "`n") + "`n", $utf8)
}

function Assert-Scope([string]$RunDirectory, [string[]]$Selected) {
    $scope = Join-Path (Split-Path (Get-JsonPath $RunDirectory) -Parent) 'shell-probe-scope.txt'
    if (-not (Test-Path -LiteralPath $scope -PathType Leaf)) { throw "探针没有写出分区清单：$scope" }
    $first = (Get-Content -LiteralPath $scope -TotalCount 1 -Encoding utf8) -replace '^\s*执行区域：', ''
    $actual = @($first -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
    $expected = @($Selected | ForEach-Object { $_.ToLowerInvariant() })
    if ($actual.Count -eq 1 -and $actual[0] -eq '全量') {
        if ($selected.Count -eq $allSections.Count) { return }
        throw "全量报告不能当作分区报告使用；分区报告必须由 --probe-section 生成。"
    }
    $missing = @($expected | Where-Object { $actual -notcontains $_ })
    $extra = @($actual | Where-Object { $expected -notcontains $_ })
    if ($missing.Count -or $extra.Count) {
        throw "探针实际分区与请求不一致：缺 $($missing -join ',')；多 $($extra -join ',')"
    }
}

function Invoke-Analysis([string]$RunDirectory, [string]$Label, [string[]]$Selected,
    [Nullable[int]]$HostExitCode = $null, [string]$ScreenNote, [bool]$ExpectPrimary) {
    $json = Get-JsonPath $RunDirectory
    $checks = @(Read-Checks $json)
    $failed = @($checks | Where-Object { -not $_.Passed })
    $passedCount = $checks.Count - $failed.Count
    # Final cleanup can fail after the last JSON save. An all-green file cannot override that exit.
    # A nonzero exit with recorded case failures may still use the explicit known-red baseline.
    $hostFailure = $null -ne $HostExitCode -and $HostExitCode -ne 0 -and $failed.Count -eq 0

    $baselineState = $null
    if ($Baseline) {
        if (Test-Path -LiteralPath $Baseline -PathType Leaf) {
            $baselineState = Read-Baseline $Baseline
        } elseif (-not $UpdateBaseline) {
            throw "基线不存在：$Baseline；首次建立基线请加 -UpdateBaseline。"
        }
    }

    $known = @()
    $newRed = @()
    $fixed = @()
    if ($baselineState) {
        $known = @($failed | Where-Object { $baselineState.Failed.ContainsKey($_.Name) })
        $newRed = @($failed | Where-Object { -not $baselineState.Failed.ContainsKey($_.Name) })
        $fixed = @($baselineState.Failed.Keys | Where-Object { $name = $_; -not ($checks | Where-Object { $_.Name -eq $name -and -not $_.Passed }) })
        if ($Strict) { $newRed = $failed }
    } else {
        $newRed = $failed
    }

    $archive = New-Archive $Label
    Copy-Evidence $RunDirectory $archive ([bool]$CopyScreenshots) $ScreenNote

    # 实屏证据只在主屏算数（2026-12-02 用户令）：副屏 1080 宽，1240 DIP 的宽窗会被裁掉右边。
    if ($ExpectPrimary) {
        if (-not $script:screenActual) { throw "本轮运行日志里没有开屏记录，不能声称在主屏取证：$RunDirectory" }
        if ($script:screenActual -notmatch '块，主屏）') { throw "本轮没有开在主屏，实屏证据不成立：$($script:screenActual)" }
    }

    $summary = [ordered]@{
        schemaVersion = 1
        kind = 'probe-gate'
        generatedAt = [DateTime]::UtcNow.ToString('o')
        sourceDirectory = [IO.Path]::GetFullPath($RunDirectory)
        sections = @($Selected)
        screen = $ScreenNote
        screenActual = $script:screenActual
        total = $checks.Count
        passed = $passedCount
        failed = $failed.Count
        hostExitCode = $HostExitCode
        hostFailure = $hostFailure
        newRed = @($newRed | ForEach-Object { $_.Name })
        knownRed = @($known | ForEach-Object { $_.Name })
        fixedRed = @($fixed)
        baseline = if ($Baseline) { [IO.Path]::GetFullPath($Baseline) } else { $null }
        strict = [bool]$Strict
        verdict = if ($newRed.Count -eq 0 -and -not $hostFailure) { 'pass' } else { 'fail' }
        reason = if ($hostFailure) { '宿主非零退出，但报告没有红项；报告不能证明探针完整结束。' } elseif (-not $baselineState) { '无基线：任何红项都阻断。' } elseif ($Strict) {
            '严格模式：任何红项都阻断。'
        } else { '与基线比较：只阻断新增红项；已知红仍须在台账登记。' }
    }
    $summaryJson = (ConvertTo-Json -InputObject $summary -Depth 6) + "`n"
    [IO.File]::WriteAllText((Join-Path $archive 'summary.json'), $summaryJson, $utf8)

    if ($UpdateBaseline) {
        if (-not $Baseline) { throw '-UpdateBaseline 必须与 -Baseline 一起使用。' }
        if ($hostFailure) { throw '宿主异常退出且报告没有红项，不能用不完整证据更新基线。' }
        $baselineObject = [ordered]@{
            schemaVersion = 1
            kind = 'probe-baseline'
            generatedAt = [DateTime]::UtcNow.ToString('o')
            sections = @($Selected)
            checks = @($checks | ForEach-Object { [ordered]@{ name = $_.Name; passed = $_.Passed } })
        }
        [IO.Directory]::CreateDirectory((Split-Path ([IO.Path]::GetFullPath($Baseline)) -Parent)) | Out-Null
        [IO.File]::WriteAllText([IO.Path]::GetFullPath($Baseline),
            (ConvertTo-Json -InputObject $baselineObject -Depth 6) + "`n", $utf8)
        Write-Host "基线已写入：$([IO.Path]::GetFullPath($Baseline))（$($failed.Count) 条红需在台账登记）"
    }

    Write-Host ("探针 {0}：总 {1}，通过 {2}，红 {3}" -f $Label, $checks.Count, $passedCount, $failed.Count)
    if ($baselineState) {
        Write-Host ("已知红 {0}，新增红 {1}，已修复 {2}" -f $known.Count, $newRed.Count, $fixed.Count)
        if ($baselineState.Sections.Count -and (($baselineState.Sections -join ',') -ne ($Selected -join ','))) {
            Write-Host ("注意：基线分区为 {0}，本次为 {1}；只比较同名检查。" -f ($baselineState.Sections -join ','), ($Selected -join ','))
        }
    }
    if ($failed.Count) {
        $newRedNames = @($newRed | ForEach-Object { $_.Name })
        foreach ($item in $failed) {
            $first = (($item.Detail -replace "`r", '') -split "`n" | Select-Object -First 1)
            if ($first.Length -gt 160) { $first = $first.Substring(0, 160) + '…' }
            $mark = if ($newRedNames -contains $item.Name) { '[新增]' } else { '[已知]' }
            Write-Host ("  {0} {1} — {2}" -f $mark, $item.Name, $first)
        }
    }
    if ($hostFailure) {
        Write-Host "结论：阻断（宿主退出码 $HostExitCode，报告未记录失败）。证据：$archive"
        return 1
    }
    if ($newRed.Count) {
        Write-Host "结论：阻断（新增红 $($newRed.Count) 条）。证据：$archive"
        return 1
    }
    Write-Host "结论：通过（无新增红）。证据：$archive"
    return 0
}

function Test-SelfCheckLock {
    $identity = '{0}\{1}' -f $env:USERDOMAIN, $env:USERNAME
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($identity)) } finally { $sha.Dispose() }
    $name = 'Local\Momoka.SelfCheck.v1.' + ([BitConverter]::ToString($hash) -replace '-', '').Substring(0, 24)
    try {
        $mutex = [Threading.Mutex]::OpenExisting($name)
    } catch {
        return $false
    }
    try {
        $owned = $mutex.WaitOne(0)
        if ($owned) { $mutex.ReleaseMutex(); return $false }
        return $true
    } catch [Threading.AbandonedMutexException] {
        return $false
    } finally {
        $mutex.Dispose()
    }
}

function Get-LiveMomoka {
    # 已经退出、但内核对象还挂着的 Momoka（HasExited、无线程、无句柄）不占桌面也不占单实例锁：
    # 2026-12-02 卡死在 home-store-carousel 的那次探针就留下这么一个 PID 28960。只有真活着的进程才阻断；
    # 问不出来的（权限不足）按活着算，宁可多等一轮也不并发占桌面。
    @(Get-Process -Name 'Momoka' -ErrorAction SilentlyContinue | Where-Object {
        try { -not $_.HasExited -and @($_.Threads).Count -gt 0 } catch { $true }
    })
}

function Invoke-RunAnalysis($Run, [string]$Label, [string[]]$Selected) {
    return Invoke-Analysis $Run.Directory $Label $Selected $Run.ExitCode $Run.Screen ([bool]$Run.ExpectPrimary)
}

function Invoke-Run([string[]]$Selected) {
    $target = if ($Exe) { [IO.Path]::GetFullPath($Exe) } else {
        Join-Path $root 'artifacts/publish/win-x64/Momoka.exe'
    }
    if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "发布件不存在：$target" }
    $running = @(Get-LiveMomoka)
    if ($running.Count) {
        throw "Momoka.exe 正在运行（PID $($running[0].Id)）；探针需要独占单实例与桌面，请先正常关闭，不结束他人进程。"
    }
    if (Test-SelfCheckLock) { throw '已有当前用户的自检或探针占着桌面锁；等它退出后再跑。' }

    $screenArgument = if ($Screen -eq 0) { '--screen=-2' } else { "--screen=$Screen" }
    $screenNote = if ($Screen -eq 0) { '主屏（--screen=-2，按 Windows 的 IsPrimary 认）' } else { "枚举第 $Screen 块（--screen=$Screen）" }

    $logRoot = Join-Path $env:LOCALAPPDATA 'Momoka/logs'
    [IO.Directory]::CreateDirectory($logRoot) | Out-Null
    $before = @(Get-ChildItem -LiteralPath $logRoot -Directory -Filter 'shell-probe-*' -ErrorAction SilentlyContinue |
        ForEach-Object { $_.FullName })
    # 全量走无 --probe-section 的默认入口：应用只在没选分区时把 defaultOff 用例记为
    # 「默认不跑」。显式把 26 个分区全列上会绕过这条判定，把商店预告等长期既有红拖进全量。
    $arguments = if ($Selected.Count -eq $allSections.Count) {
        @('--probe-shell', $screenArgument)
    } else {
        @('--probe-shell', '--probe-section', ($Selected -join ','), $screenArgument)
    }
    Write-Host ("运行：{0} {1}" -f $target, ($arguments -join ' '))
    # Windows PowerShell 5.1 的 ProcessStartInfo 没有 ArgumentList；用 Arguments 组装命令行时
    # 逐项转义，--screen=-2 才能作为一个完整参数交给 Momoka（PowerShell 的 & 会把它拆开）。
    $startInfo = [Diagnostics.ProcessStartInfo]::new($target)
    $startInfo.UseShellExecute = $false
    $startInfo.Arguments = (($arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    }) -join ' ')
    $process = [Diagnostics.Process]::Start($startInfo)
    $process.WaitForExit()
    if ($process.ExitCode -notin @(0, 1)) { throw "探针宿主退出码 $($process.ExitCode)，未生成可判读报告。" }
    $after = @(Get-ChildItem -LiteralPath $logRoot -Directory -Filter 'shell-probe-*' -ErrorAction SilentlyContinue)
    $fresh = @($after | Where-Object { $before -notcontains $_.FullName } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1)
    if (-not $fresh.Count) { throw '探针结束了，但没有找到本轮新日志目录。' }
    $runDirectory = $fresh[0].FullName
    Assert-Scope $runDirectory $Selected
    return @{ Directory = $runDirectory; ExitCode = $process.ExitCode; Screen = $screenNote; ExpectPrimary = ($Screen -eq 0) }
}

if ($Mode -eq 'selftest') {
    $hostExe = (Get-Process -Id $PID).Path
    $testRoot = Join-Path $root ('artifacts/probe-gate-tests/' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($testRoot) | Out-Null
    $cases = [Collections.Generic.List[object]]::new()
    function Check([bool]$Condition, [string]$Message) {
        if (-not $Condition) { throw $Message }
    }
    function Write-Report([string]$Name, [string[]]$Names, [bool[]]$PassedValues) {
        $directory = Join-Path $testRoot $Name
        [IO.Directory]::CreateDirectory((Join-Path $directory 'logs')) | Out-Null
        $checks = @()
        for ($index = 0; $index -lt $Names.Count; $index++) {
            $checks += [ordered]@{ Name = $Names[$index]; Passed = $PassedValues[$index]; Detail = "fixture detail $index" }
        }
        [IO.File]::WriteAllText((Join-Path $directory 'logs/shell-probe.json'),
            (ConvertTo-Json -InputObject $checks -Depth 4), $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'logs/shell-probe-scope.txt'),
            "执行区域：shell`n未执行区域：无`n未执行检查：0`n默认不跑：0`n", $utf8)
        return $directory
    }
    function Invoke-ProbeCase([string]$Name, [string[]]$Arguments, [int]$ExpectedExit) {
        $archive = Join-Path $testRoot ('archive-' + $Name)
        $log = Join-Path $testRoot ($Name + '.log')
        $saved = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & $hostExe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath @Arguments -ArchiveDirectory $archive *>&1 | Out-File -LiteralPath $log -Width 4096
            $code = $LASTEXITCODE
        } finally { $ErrorActionPreference = $saved }
        Check ($code -eq $ExpectedExit) "$Name 退出码 $code，期望 $ExpectedExit；$log"
        return $archive
    }
    function Invoke-RunCase([string]$Name, [string]$Directory, [int]$HostExitCode, [int]$ExpectedExit,
        [string]$FixtureBaseline = '') {
        $savedArchive = $script:ArchiveDirectory
        $savedBaseline = $script:Baseline
        try {
            $script:ArchiveDirectory = Join-Path $testRoot ('archive-' + $Name)
            $script:Baseline = $FixtureBaseline
            $code = Invoke-RunAnalysis @{ Directory = $Directory; ExitCode = $HostExitCode; Screen = ''; ExpectPrimary = $false } $Name @('shell')
            Check ($code -eq $ExpectedExit) "$Name 退出码 $code，期望 $ExpectedExit；$script:ArchiveDirectory"
            $summary = Get-Content -LiteralPath (Join-Path $script:ArchiveDirectory 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
            Check ($summary.hostExitCode -eq $HostExitCode -and
                ($summary.verdict -eq 'pass') -eq ($ExpectedExit -eq 0)) "$Name 宿主退出码与门禁回执不一致。"
        } finally {
            $script:ArchiveDirectory = $savedArchive
            $script:Baseline = $savedBaseline
        }
    }

    $green = Write-Report 'green' @('甲', '乙') @($true, $true)
    $null = Invoke-ProbeCase 'green' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Section', 'shell') 0

    $red = Write-Report 'red' @('甲', '乙') @($false, $true)
    $null = Invoke-ProbeCase 'red-strict' @('-Mode', 'analyze', '-ReportDirectory', $red, '-Section', 'shell') 1

    $baselineGreen = Join-Path $testRoot 'baseline-green.json'
    [IO.File]::WriteAllText($baselineGreen,
        (ConvertTo-Json -InputObject ([ordered]@{ schemaVersion = 1; sections = @('shell');
            checks = @([ordered]@{ name = '甲'; passed = $false }, [ordered]@{ name = '乙'; passed = $true }) }) -Depth 5), $utf8)
    $archive = Invoke-ProbeCase 'known-red' @('-Mode', 'analyze', '-ReportDirectory', $red, '-Section', 'shell', '-Baseline', $baselineGreen) 0
    $summary = Get-Content -LiteralPath (Join-Path $archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Check (@($summary.knownRed).Count -eq 1 -and @($summary.newRed).Count -eq 0 -and $summary.verdict -eq 'pass') '已知红没有被识别。'

    $duplicateBaseline = Join-Path $testRoot 'baseline-duplicate.json'
    [IO.File]::WriteAllText($duplicateBaseline,
        '{"checks":[{"name":"甲","passed":true},{"name":"甲","passed":false}]}', $utf8)
    $archive = Invoke-ProbeCase 'duplicate-baseline' @('-Mode', 'analyze', '-ReportDirectory', $red, '-Section', 'shell',
        '-Baseline', $duplicateBaseline) 2
    $duplicateLog = [IO.File]::ReadAllText((Join-Path $testRoot 'duplicate-baseline.log'))
    Check ($duplicateLog.Contains('基线存在重名检查') -and -not (Test-Path -LiteralPath $archive)) '歧义基线应在给出结果前被拒绝。'

    # Replace only the process boundary: run-mode report and host-status handling stay production code.
    Invoke-RunCase 'run-green' $green 0 0
    Invoke-RunCase 'run-green-host-failed' $green 1 1
    Invoke-RunCase 'run-red-host-failed' $red 1 1
    Invoke-RunCase 'run-known-red' $red 1 0 $baselineGreen
    Invoke-RunCase 'run-green-host-failed-with-baseline' $green 1 1 $baselineGreen

    $newRed = Write-Report 'new-red' @('甲', '丙') @($false, $false)
    $archive = Invoke-ProbeCase 'new-red' @('-Mode', 'analyze', '-ReportDirectory', $newRed, '-Section', 'shell', '-Baseline', $baselineGreen) 1
    $summary = Get-Content -LiteralPath (Join-Path $archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Check (@($summary.newRed).Count -eq 1 -and @($summary.knownRed).Count -eq 1) '新增红与已知红没有分开计数。'

    $fixed = Write-Report 'fixed' @('甲', '乙') @($true, $true)
    $archive = Invoke-ProbeCase 'fixed' @('-Mode', 'analyze', '-ReportDirectory', $fixed, '-Section', 'shell', '-Baseline', $baselineGreen) 0
    $summary = Get-Content -LiteralPath (Join-Path $archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Check (@($summary.fixedRed).Count -eq 1) '已修复红项没有记录。'

    $unknownProfile = Invoke-ProbeCase 'unknown-profile' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Profile', 'no-such') 2
    $unknownSection = Invoke-ProbeCase 'unknown-section' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Section', 'no-such') 2
    $both = Invoke-ProbeCase 'profile-and-section' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Profile', 'shell', '-Section', 'shell') 2

    $duplicate = Join-Path $testRoot 'duplicate'
    [IO.Directory]::CreateDirectory((Join-Path $duplicate 'logs')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $duplicate 'logs/shell-probe.json'),
        '[{"Name":"甲","Passed":true,"Detail":""},{"Name":"甲","Passed":false,"Detail":""}]', $utf8)
    $null = Invoke-ProbeCase 'duplicate' @('-Mode', 'analyze', '-ReportDirectory', $duplicate, '-Section', 'shell') 2

    $broken = Join-Path $testRoot 'broken'
    [IO.Directory]::CreateDirectory((Join-Path $broken 'logs')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $broken 'logs/shell-probe.json'), '{not json', $utf8)
    $null = Invoke-ProbeCase 'broken' @('-Mode', 'analyze', '-ReportDirectory', $broken, '-Section', 'shell') 2

    $empty = Write-Report 'empty' @() @()
    $null = Invoke-ProbeCase 'empty-report' @('-Mode', 'analyze', '-ReportDirectory', $empty, '-Section', 'shell') 2
    try {
        Invoke-RunAnalysis @{ Directory = $empty; ExitCode = 0; Screen = ''; ExpectPrimary = $false } 'empty-run' @('shell')
        throw '空检查报告被运行门禁误判通过。'
    } catch {
        Check ($_.Exception.Message.Contains('探针报告没有执行任何检查')) '空检查报告必须因缺少执行证据而被拒绝。'
    }

    $missing = Join-Path $testRoot 'missing'
    [IO.Directory]::CreateDirectory((Join-Path $missing 'logs')) | Out-Null
    $null = Invoke-ProbeCase 'missing-report' @('-Mode', 'analyze', '-ReportDirectory', $missing, '-Section', 'shell') 2

    $baselinePath = Join-Path $testRoot 'baseline-created.json'
    $null = Invoke-ProbeCase 'update-baseline' @('-Mode', 'analyze', '-ReportDirectory', $red, '-Section', 'shell',
        '-Baseline', $baselinePath) 2
    $null = Invoke-ProbeCase 'update-baseline-write' @('-Mode', 'analyze', '-ReportDirectory', $red, '-Section', 'shell',
        '-Baseline', $baselinePath, '-UpdateBaseline') 1
    $null = Invoke-ProbeCase 'known-after-update' @('-Mode', 'analyze', '-ReportDirectory', $red, '-Section', 'shell',
        '-Baseline', $baselinePath) 0

    $sectionSource = Get-Content -LiteralPath (Join-Path $root 'src/Momoka.Core/Infrastructure/ShellProbeSections.cs') -Raw -Encoding utf8
    $sourceSections = @([regex]::Matches($sectionSource, 'public const string [A-Za-z]+ = "([^"]+)"') |
        ForEach-Object { $_.Groups[1].Value })
    $sourceSections = @($sourceSections | Where-Object { $_ -ne 'search-preview' })
    $missingInTool = @($sourceSections | Where-Object { $allSections -notcontains $_ })
    $extraInTool = @($allSections | Where-Object { $sourceSections -notcontains $_ })
    Check (-not $missingInTool.Count -and -not $extraInTool.Count) "探针分区与源码不一致：漏 $($missingInTool -join ',')；多 $($extraInTool -join ',')"

    $cases.Add([pscustomobject]@{ name = 'probe-gate'; passed = $true })
    [IO.File]::WriteAllText((Join-Path $testRoot 'results.json'), ($cases.ToArray() | ConvertTo-Json) + "`n", $utf8)
    Write-Output "通过 probe-gate 自测（23 个路径）。证据 $testRoot"
    exit 0
}

try {
    if ($Mode -eq 'run') {
        $selected = @(Resolve-Selection)
        $run = Invoke-Run $selected
        $label = if ($Profile) { $Profile } else { ($selected -join '-') }
        $code = Invoke-RunAnalysis $run $label $selected
        exit $code
    }
    if ($Mode -eq 'analyze') {
        if (-not $ReportDirectory) { throw '-Mode analyze 需要 -ReportDirectory。' }
        $selected = @(Resolve-Selection)
        $directory = [IO.Path]::GetFullPath($ReportDirectory)
        Assert-Scope $directory $selected
        $label = if ($Profile) { $Profile } else { ($selected -join '-') }
        $code = Invoke-Analysis $directory $label $selected $null '' $false
        exit $code
    }
} catch {
    Write-Error $_.Exception.Message -ErrorAction Continue
    exit 2
}
