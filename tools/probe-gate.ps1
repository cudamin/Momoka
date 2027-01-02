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
    [switch]$DualScreen,
    [switch]$SingleScreen,
    [string]$Baseline = '',
    [switch]$UpdateBaseline,
    [switch]$Strict,
    [switch]$CopyScreenshots,
    [string]$ArchiveDirectory = '',
    [ValidateRange(0, 86400)]
    [int]$WaitSeconds = 600,
    [switch]$NoCoalesce,
    # 默认在本机空闲桌面运行，检测到用户正在使用本机时改派离线客机 Momoka-Probe。
    [switch]$OnGuest,
    [switch]$OnHost
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$defaultProbeExe = Join-Path $root 'artifacts/probe-publish/win-x64/Momoka.exe'
$utf8 = [Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot 'probe-queue.ps1')
. (Join-Path $PSScriptRoot 'probe-plan.ps1')
. (Join-Path $PSScriptRoot 'probe-evidence.ps1')
. (Join-Path $PSScriptRoot 'probe-dual-screen.ps1')
. (Join-Path $PSScriptRoot 'probe-dispatch.ps1')
. (Join-Path $PSScriptRoot 'probe-vm.ps1')

# 带探针验证件标记（AssemblyMetadata：prolog + 键长/键 + 值长/值 + 命名参数数 0），按字节读，不启动进程。
function Test-ProbeMarker([byte[]]$AssemblyBytes, [string]$Key, [string]$Value) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString($AssemblyBytes)
    $blob = [string][char]1 + [char]0 + [char]$Key.Length + $Key + [char]$Value.Length + $Value + [char]0 + [char]0
    return $text.Contains($blob)
}

function Assert-ProbeExecutable([string]$Target, [switch]$RequireDualScreen) {
    $assembly = [IO.Path]::ChangeExtension($Target, '.dll')
    if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
        throw "缺少程序集，无法确认带探针构建：$assembly"
    }
    $bytes = [IO.File]::ReadAllBytes($assembly)
    if (-not (Test-ProbeMarker $bytes 'Momoka.Probes' '1')) {
        throw "该程序不是带探针验证件（缺少 Momoka.Probes=1）：$Target；请用 tools/publish.ps1 -WithProbes 生成验证件，或用 -Exe 指向带探针验证件。"
    }
    if ($RequireDualScreen -and -not (Test-ProbeMarker $bytes 'Momoka.DualScreen' '1')) {
        throw '该验证件不支持双屏（缺少 Momoka.DualScreen=1），请重新构建。'
    }
}

# 这些值与 src/Momoka.Core/Infrastructure/ShellProbeSections.cs 的 CLI 契约一一对应。
# -Selftest 会解析那份源码，任何一边新增或改名都会在这里报红，避免探针门禁悄悄漏分区。
$allSections = @(
    'poster-contrast', 'fnnas-episode-tabs',
    'shell', 'settings', 'settings-scroll', 'shortcuts', 'shaders', 'svp', 'library', 'library-controls', 'page-tabs', 'library-paging', 'detail-cards', 'detail-layout', 'person',
    'search', 'moviepilot', 'moviepilot-popular', 'moviepilot-subscription-detail', 'moviepilot-resources', 'moviepilot-client-features', 'moviepilot-detail-delete', 'calendar', 'anibt', 'accounts', 'covers', 'favorites', 'playback',
    'metadata', 'performance', 'performance-journey', 'performance-scroll', 'performance-lifetime', 'performance-rows', 'motion-rows', 'performance-volume', 'motion-volume', 'performance-posters', 'motion-posters', 'motion-preferences', 'library-return', 'filter-return', 'preview-layout', 'design-tokens', 'more-forms', 'selection-surfaces', 'selection-hosts', 'poster-press', 'sidebar-pointer', 'wall-pointer', 'chapter-pointer', 'materials', 'plex-state', 'plex-menu', 'jellyfin-latest', 'jellyfin-upload',
    'music', 'music-controls', 'music-layout', 'motion', 'micro-motion', 'fnnas-subtitles', 'fnnas-toolbar', 'fnnas-menu', 'jellyfin-filter',
    'emby-card-menu', 'jellyfin-card-menu', 'person-layout', 'search-state'
)

$profiles = @{
    'smoke' = @('shell', 'search-state', 'playback')
    'ui' = @('shell', 'settings', 'shortcuts', 'library', 'detail-cards', 'person', 'search',
        'covers', 'favorites', 'moviepilot', 'moviepilot-resources', 'calendar', 'materials')
    'library' = @('library', 'detail-cards', 'person', 'search', 'covers', 'favorites')
    'moviepilot' = @('moviepilot', 'moviepilot-resources', 'moviepilot-client-features', 'moviepilot-detail-delete', 'calendar')
    'player' = @('playback', 'performance')
    'settings' = @('settings', 'shortcuts', 'materials')
    'accounts' = @('shell', 'accounts', 'plex-state', 'jellyfin-latest', 'jellyfin-upload')
    'all' = $allSections
}

function Resolve-Selection([Collections.IDictionary]$Options) {
    $Profile = $Options['Profile']
    $Section = [string[]]$Options['Section']
    if ($null -eq $Section) { $Section = @() }
    if ($Options['DualScreen'] -and -not $Profile -and -not $Section.Count) { return 'plex-state', 'jellyfin-latest' }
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
    if ($selected -contains 'chapter-pointer' -and ($selected.Count -ne 1 -or $DualScreen -or $Screen -ne 0)) {
        throw 'chapter-pointer 只支持独立主屏，不能混选、双屏或指定枚举编号。'
    }
    return $selected
}

function Read-Baseline([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "基线不存在：$Path" }
    $folder = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path))
    if (Get-PairMarker $folder) {
        throw '双屏开发检查不可用于单屏基线。'
    }
    try {
        # 与 ConvertFrom-ProbeChecks 一样保留单项数组，也兼容 Windows PowerShell。
        $options = @{}
        if ($PSVersionTable.PSVersion.Major -ge 7) { $options.NoEnumerate = $true }
        $data = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json @options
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
        $tag = $Label.Substring(0, [Math]::Min(48, $Label.Length))
        Join-Path $root ('artifacts/probes/' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + $tag + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    }
    $allowed = [IO.Path]::GetFullPath((Join-Path $root 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    if (-not $base.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) {
        throw '探针归档必须位于本树 artifacts 下。'
    }
    # 先在同一父目录建空目录，再原子改名。两个请求显式指定同一路径时只有一个能创建成功。
    $base = $base.TrimEnd('\', '/')
    if ($base.Length -lt $allowed.Length) { throw '探针归档必须位于本树 artifacts 下。' }
    $temporary = Join-Path ([IO.Path]::GetDirectoryName($base)) ([guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($temporary) | Out-Null
    try { [IO.Directory]::Move($temporary, $base) }
    catch {
        [IO.Directory]::Delete($temporary)
        if (Test-Path -LiteralPath $base) { throw "探针归档目录必须新建，不能覆盖已有证据：$base" }
        throw
    }
    return $base
}

function Invoke-Analysis($Evidence, [string]$Label, $OriginalRun) {
    $RunDirectory = $Evidence.Directory
    $Selected = $Evidence.Sections
    $hostExitCode = if ($OriginalRun) { $OriginalRun.exitCode } else { $null }
    if ($OriginalRun -and ($hostExitCode -isnot [int] -and $hostExitCode -isnot [long])) {
        throw "探针门禁回执缺少有效的宿主退出码：$RunDirectory"
    }
    $checks = $Evidence.Checks
    $failed = $Evidence.Failed
    $passedCount = $checks.Count - $failed.Count
    # 退出 1 可对应已登记的用例红项。宿主收尾失败和异常退出单独阻断。
    $hostCheckFailed = ($failed | ForEach-Object { $_.Name }) -contains '探针宿主'
    $hostFailure = $OriginalRun -and ($hostExitCode -notin @(0, 1) -or $hostCheckFailed -or
        ($hostExitCode -eq 0 -and $failed.Count -gt 0) -or ($hostExitCode -eq 1 -and $failed.Count -eq 0))
    $screenFailure = $OriginalRun -and -not $Evidence.ScreenMatches
    $evidenceFailure = if (-not $OriginalRun) { '缺少带宿主退出码的原始运行回执，归档仅供排查。' }
        elseif ($hostFailure) { "宿主退出码 $hostExitCode 或宿主失败记录与完整用例结果不符。" }
        elseif ($screenFailure) { '原运行缺少有效选屏记录，或实际屏幕与原请求不符。' }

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
        $fixed = @($checks | Where-Object { $_.Passed -and $baselineState.Failed.ContainsKey($_.Name) } |
            ForEach-Object { $_.Name })
        if ($Strict) { $newRed = $failed }
    } else {
        $newRed = $failed
    }

    $verdict = if (-not $OriginalRun) { 'unverified' }
        elseif ($evidenceFailure -or $newRed.Count) { 'fail' }
        else { 'pass' }
    if ($OriginalRun -and -not $OriginalRun.verdict) { $OriginalRun.verdict = $verdict }

    $archive = New-Archive $Label
    Write-ProbeEvidence $Evidence $archive
    if ($Evidence.PSObject.Properties['VmStatus']) {
        Write-ProbeVmReceipts $Evidence $archive
    }
    $summary = [ordered]@{
        schemaVersion = 2
        kind = 'probe-gate'
        generatedAt = [DateTime]::UtcNow.ToString('o')
        sourceDirectory = [IO.Path]::GetFullPath($RunDirectory)
        sections = @($Selected)
        screen = $Evidence.Screen
        screenActual = $Evidence.ScreenActual
        originalRun = $OriginalRun
        reportSha256 = $Evidence.ReportSha256
        scopeSha256 = $Evidence.ScopeSha256
        total = $checks.Count
        passed = $passedCount
        failed = $failed.Count
        hostExitCode = $hostExitCode
        hostFailure = $hostFailure
        screenFailure = $screenFailure
        newRed = @($newRed | ForEach-Object { $_.Name })
        knownRed = @($known | ForEach-Object { $_.Name })
        fixedRed = @($fixed)
        baseline = if ($Baseline) { [IO.Path]::GetFullPath($Baseline) } else { $null }
        strict = [bool]$Strict
        verdict = $verdict
        reason = if ($evidenceFailure) { $evidenceFailure } elseif (-not $baselineState) { '无基线：任何红项都阻断。' } elseif ($Strict) {
            '严格模式：任何红项都阻断。'
        } else { '与基线比较：只阻断新增红项；已知红项列在本次报告中。' }
    }
    $summaryJson = (ConvertTo-Json -InputObject $summary -Depth 6) + "`n"
    [IO.File]::WriteAllText((Join-Path $archive 'summary.json'), $summaryJson, $utf8)

    if ($UpdateBaseline) {
        if (-not $Baseline) { throw '-UpdateBaseline 必须与 -Baseline 一起使用。' }
        if ($evidenceFailure) { throw "不能用不完整证据更新基线。$evidenceFailure 证据：$archive" }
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
        Write-Host "基线已写入：$([IO.Path]::GetFullPath($Baseline))（$($failed.Count) 条红项）"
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
    if ($evidenceFailure) {
        Write-Host "结论：阻断。$evidenceFailure 证据：$archive"
        return 1
    }
    if ($newRed.Count) {
        Write-Host "结论：阻断（新增红 $($newRed.Count) 条）。证据：$archive"
        return 1
    }
    Write-Host "结论：通过（无新增红）。证据：$archive"
    return 0
}

function Test-SelfCheckLock([string]$UserHash) {
    $name = 'Local\Momoka.SelfCheck.v1.' + $UserHash
    try {
        $mutex = [Threading.Mutex]::OpenExisting($name)
    } catch [Threading.WaitHandleCannotBeOpenedException] {
        return $false
    }
    try {
        try { $owned = $mutex.WaitOne(0) }
        catch [Threading.AbandonedMutexException] { $owned = $true }
        if ($owned) { $mutex.ReleaseMutex() }
        return -not $owned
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
    $evidence = Read-ProbeEvidence $Run.Directory $Selected -Request $Run.Screen
    $receipt = [pscustomobject]@{
        directory = $Run.Directory
        processId = $Run.ProcessId
        executable = $Run.Executable
        executableSha256 = $Run.ExecutableSha256
        assemblySha256 = $Run.AssemblySha256
        exitCode = $Run.ExitCode
        screen = $evidence.Screen
        screenActual = $evidence.ScreenActual
        verdict = $null
    }
    if ($Run['Queue']) {
        $receipt | Add-Member -NotePropertyMembers @{
            buildSha256 = $Run.BuildSha256
            queueWaitMs = $Run.Queue.QueueWaitMs
            executionMs = $Run.Queue.Result.executionMs
            sharedCount = $Run.Queue.Result.sharedCount
            busyRetries = $Run.Queue.BusyRetries
            firstBusyPid = $Run.Queue.FirstBusyPid
        }
    }
    return Invoke-Analysis $evidence $Label $receipt
}

function Get-FreshProbeDirectory([string]$LogRoot, [string[]]$Before, [int]$ProcessId, [int]$ExitCode, [string]$NameHash = '') {
    $matches = @(Get-ChildItem -LiteralPath $LogRoot -Directory -Filter "shell-probe-*-$ProcessId" |
        Where-Object { $Before -notcontains $_.FullName -and (-not $NameHash -or (Get-ProbeHash $_.Name) -ceq $NameHash) })
    if ($matches.Count -ne 1) {
        throw "探针宿主 PID $ProcessId 退出 $ExitCode，未找到唯一对应的新日志目录。"
    }
    return $matches[0].FullName
}

function Get-ProbeBuild([string]$Target) {
    $exeHash = (Get-FileHash -LiteralPath $Target).Hash
    $assembly = [IO.Path]::ChangeExtension($Target, '.dll')
    $assemblyHash = (Get-FileHash -LiteralPath $assembly).Hash
    # 只重编 Core 等项目也会改变行为。目录里的其他 Momoka 程序集同样纳入本轮身份。
    $dependencies = Get-ChildItem -LiteralPath ([IO.Path]::GetDirectoryName($Target)) -File -Filter 'Momoka.*.dll' |
        Sort-Object Name | ForEach-Object { $_.Name + '=' + (Get-FileHash -LiteralPath $_.FullName).Hash }
    return @{ Exe = $exeHash; Assembly = $assemblyHash
        Hash = Get-ProbeHash (@($exeHash, $assemblyHash, ($dependencies -join '|')) -join '|') }
}

function Invoke-Run($RunPlan, [bool]$CheckInput) {
    $target = $RunPlan.Target
    $build = $RunPlan.Build
    $screenRequest = Get-ProbeScreenRequest $RunPlan.Screen
    $Selected = $RunPlan.Primary
    $Secondary = $RunPlan.Secondary
    $queuePlan = $RunPlan.Queue

    $logRoot = Join-Path $env:LOCALAPPDATA 'Momoka/logs'
    [IO.Directory]::CreateDirectory($logRoot) | Out-Null
    # 全量走无 --probe-section 的默认入口：应用只在没选分区时把 defaultOff 用例记为
    # 「默认不跑」。显式列出所有分区会绕过这条判定，把商店预告等长期既有红拖进全量。
    $arguments = if ($Selected.Count -eq $allSections.Count) {
        @('--probe-shell', $screenRequest.Argument)
    } else {
        @('--probe-shell', '--probe-section', ($Selected -join ','), $screenRequest.Argument)
    }
    # Windows PowerShell 5.1 的 ProcessStartInfo 没有 ArgumentList；用 Arguments 组装命令行时
    # 逐项转义，--screen=-2 才能作为一个完整参数交给 Momoka（PowerShell 的 & 会把它拆开）。
    $startInfo = [Diagnostics.ProcessStartInfo]::new($target)
    $startInfo.UseShellExecute = $false
    $startInfo.Arguments = (($arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    }) -join ' ')
    $startInfo.RedirectStandardError = $true
    # 配对信息只属于本轮进程，外部环境不能把普通探针变成双屏或子进程。
    $startInfo.EnvironmentVariables.Remove('MOMOKA_PROBE_PARTNER')
    $startInfo.EnvironmentVariables.Remove('MOMOKA_PROBE_SECONDARY')
    $startInfo.EnvironmentVariables.Remove('MOMOKA_PROBE_DISPATCH')
    if ($queuePlan.host) {
        $startInfo.EnvironmentVariables['MOMOKA_PROBE_DISPATCH'] = '1'
        $startInfo.RedirectStandardInput = $true
        $startInfo.RedirectStandardOutput = $true
        $startInfo.StandardOutputEncoding = $utf8
    }
    if ($Secondary.Count) {
        if ($queuePlan.host) { Write-Host '自动选择双屏开发检查。需要逐项主屏实拍时请使用 -SingleScreen。' }
        $startInfo.EnvironmentVariables['MOMOKA_PROBE_SECONDARY'] = $queuePlan.firstSecondary
        Write-Host "双屏并行，主屏 $($Selected -join ',')，副屏 $($Secondary -join ',')（渲染图）。"
    }
    $queued = Invoke-ProbeQueue $RunPlan.Key -Plan $queuePlan -RunHost {
        param($SharedCount, $Queue, $RequestId)
        # 每次启动前重新取快照，排队期间已结束的同 PID 进程不属于这次运行。
        $before = @(Get-ChildItem -LiteralPath $logRoot -Directory -Filter 'shell-probe-*' |
            ForEach-Object { $_.FullName })
        if ((Get-ProbeBuild $target).Hash -ne $build.Hash) {
            throw '排队期间验证件已改变，请重新发起探针。'
        }
        Assert-ProbeExecutable $target -RequireDualScreen:($Secondary.Count -gt 0)
        if ($CheckInput -and (Get-ProbeVmHostIdle) -lt $probeVmIdleMilliseconds) {
            throw 'probe-desktop-active'
        }
        Write-Host ("运行：{0} {1}（{2} 份请求）" -f $target, ($arguments -join ' '), $SharedCount)
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $stderr = $null
        $process = [Diagnostics.Process]::Start($startInfo)
        try {
            $processId = $process.Id
            $stderr = [IO.MemoryStream]::new()
            $drain = $process.StandardError.BaseStream.CopyToAsync($stderr)
            if ($queuePlan.host) {
                Wait-ProbeDispatch $process $Queue $RequestId $queuePlan $target $build.Hash $logRoot $before
            } else {
                while (-not $process.WaitForExit(200)) { continue }
            }
            if (-not $drain.Wait(3000)) { throw "探针宿主 PID $processId 已退出，但错误流未关闭。" }
            $exitCode = $process.ExitCode
            $timer.Stop()
            $busy = $false
            if ($exitCode -eq 1 -and $stderr.Length -gt 0) {
                $diagnostic = '[失败] Shell 探针准备失败（InvalidOperationException）：另一个诊断正在使用桌面；未启动主程序'
                foreach ($encoding in @($utf8, [Console]::OutputEncoding, [Text.Encoding]::GetEncoding(0))) {
                    if ($encoding.GetString($stderr.ToArray()).Trim() -cne $diagnostic) { continue }
                    $logs = @(Get-ChildItem -LiteralPath $logRoot -Directory -Filter "shell-probe-*-$processId" |
                        Where-Object { $before -notcontains $_.FullName })
                    $busy = $logs.Count -eq 0
                    break
                }
            }
            if ($busy) { return @{ processId = $processId; busy = $true } }
            $fresh = Get-FreshProbeDirectory $logRoot $before $processId $exitCode
            $result = @{ processId = $processId; exitCode = $exitCode; busy = $false
                logNameHash = Get-ProbeHash ([IO.Path]::GetFileName($fresh))
                executionMs = $timer.ElapsedMilliseconds; sharedCount = $SharedCount }
            if ($Secondary.Count) {
                $pair = Read-ProbePair $fresh $processId
                $other = Get-FreshProbeDirectory $logRoot $before $pair.secondaryPid $pair.secondaryExit
                if ([IO.Path]::GetFileName($other) -cne $pair.secondaryDirectory) { throw '副屏运行目录不匹配。' }
                $result.secondaryHash = Get-ProbeHash $pair.secondaryDirectory
            }
            return $result
        } finally {
            $process.Dispose()
            if ($stderr) { $stderr.Dispose() }
        }
    }
    if ($queued.Result.PSObject.Properties['dispatchError']) { throw $queued.Result.dispatchError }
    $runDirectory = Get-FreshProbeDirectory $logRoot @() $queued.Result.processId $queued.Result.exitCode $queued.Result.logNameHash
    $run = @{
        Queue = $queued
        Directory = $runDirectory
        ExitCode = $queued.Result.exitCode
        Screen = $screenRequest.Note
        ProcessId = $queued.Result.processId
        Executable = $target
        BuildSha256 = $build.Hash
        ExecutableSha256 = $build.Exe
        AssemblySha256 = $build.Assembly
    }
    if ($queued.Result.PSObject.Properties['ticket']) {
        if (-not $queuePlan.render -or (Get-ProbeBuild $target).Hash -cne $build.Hash) { throw '副屏验证件已改变或分区不支持。' }
        $run.Side = $queued.Result
    } elseif ($Secondary.Count) {
        $run.Pair = Read-ProbePair $runDirectory $run.ProcessId
        $run.SecondaryDirectory = Get-FreshProbeDirectory $logRoot @() $run.Pair.secondaryPid $run.Pair.secondaryExit $queued.Result.secondaryHash
    }
    return $run
}

if ($Mode -eq 'selftest') {
    $hostExe = (Get-Process -Id $PID).Path
    . (Join-Path $PSScriptRoot 'regression-output.ps1')
    $batch = New-RegressionOutput $root (Join-Path $root ('artifacts/probe-gate-tests/' + [guid]::NewGuid().ToString('N')))
    $testRoot = New-RegressionOutput $root (Join-Path $batch 'fixtures')
    $cases = [Collections.Generic.List[object]]::new()
    $primaryNote = '主屏（--screen=-2，按 Windows 的 IsPrimary 认）'
    $primaryScreen = '主窗口开在第 2 块屏幕（共 2 块，主屏），工作区 2560x1440 @ 0,0'
    $otherScreen = '主窗口开在第 1 块屏幕（共 2 块，非主屏），工作区 1920x1080 @ 2560,0'
    $invalidPrimary = $primaryScreen.Replace('第 2 块', '第 3 块')
    $invalidSecondary = $otherScreen.Replace('第 1 块', '第 3 块')
    $zeroSecondary = $otherScreen.Replace('第 1 块', '第 0 块')
    $firstPrimary = $primaryScreen.Replace('第 2 块', '第 1 块')
    $lastSecondary = $otherScreen.Replace('第 1 块', '第 2 块')
    function Check([bool]$Condition, [string]$Message) {
        if (-not $Condition) { throw $Message }
    }
    function Write-Report([string]$Name, [string[]]$Names, [bool[]]$PassedValues, [string]$ActualScreen = $primaryScreen,
        [string[]]$Areas = @('shell')) {
        $directory = Join-Path $testRoot $Name
        [IO.Directory]::CreateDirectory((Join-Path $directory 'logs')) | Out-Null
        $checks = @()
        for ($index = 0; $index -lt $Names.Count; $index++) {
            $checks += [ordered]@{ Name = $Names[$index]; Passed = $PassedValues[$index]; Detail = "fixture detail $index" }
        }
        [IO.File]::WriteAllText((Join-Path $directory 'logs/shell-probe.json'),
            (ConvertTo-Json -InputObject $checks -Depth 4), $utf8)
        [IO.File]::WriteAllText((Join-Path $directory 'logs/shell-probe-scope.txt'),
            "执行区域：$($Areas -join ',')`n未执行区域：无`n未执行检查：0`n默认不跑：0`n", $utf8)
        if ($ActualScreen) {
            [IO.File]::WriteAllText((Join-Path $directory 'logs/app-fixture.log'), "[INFO] $ActualScreen`n", $utf8)
        }
        return $directory
    }
    function Read-Summary([string]$Archive) {
        return Get-Content -LiteralPath (Join-Path $Archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    }
    function Invoke-ProbeCase([string]$Name, [string[]]$Arguments, [int]$ExpectedExit) {
        $archive = Join-Path $testRoot ('archive-' + $Name)
        $log = Join-Path $testRoot ($Name + '.log')
        $saved = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            # 保留原生错误行，避免 PowerShell 把自己的调用栈插入折行的诊断中。
            & $hostExe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath @Arguments -ArchiveDirectory $archive *>&1 |
                ForEach-Object { $_.ToString() } | Out-File -LiteralPath $log -Width 4096
            $code = $LASTEXITCODE
        } finally { $ErrorActionPreference = $saved }
        Check ($code -eq $ExpectedExit) "$Name 退出码 $code，期望 $ExpectedExit；$log"
        $cases.Add([pscustomobject]@{ name = $Name; passed = $true })
        return $archive
    }
    function Invoke-RunCase([string]$Name, [string]$Directory, [int]$HostExitCode, [int]$ExpectedExit,
        [string]$FixtureBaseline = '', [string[]]$FixtureSection = @('shell'), [string]$FixtureScreen = $primaryNote) {
        $savedArchive = $script:ArchiveDirectory
        $savedBaseline = $script:Baseline
        try {
            $script:ArchiveDirectory = Join-Path $testRoot ('archive-' + $Name)
            $script:Baseline = $FixtureBaseline
            $code = Invoke-RunAnalysis @{
                Directory = $Directory
                ExitCode = $HostExitCode
                Screen = $FixtureScreen
                ProcessId = 1234
                Executable = (Join-Path $testRoot 'fixture.exe')
                ExecutableSha256 = ('A' * 64)
                AssemblySha256 = ('B' * 64)
            } $Name @($FixtureSection)
            Check ($code -eq $ExpectedExit) "$Name 退出码 $code，期望 $ExpectedExit；$script:ArchiveDirectory"
            $summary = Read-Summary $script:ArchiveDirectory
            Check ($summary.hostExitCode -eq $HostExitCode -and
                ($summary.verdict -eq 'pass') -eq ($ExpectedExit -eq 0)) "$Name 宿主退出码与门禁回执不一致。"
            $cases.Add([pscustomobject]@{ name = $Name; passed = $true })
            return $script:ArchiveDirectory
        } finally {
            $script:ArchiveDirectory = $savedArchive
            $script:Baseline = $savedBaseline
        }
    }

    # 在建立归档目录时替换原始文件，模拟判读后源日志被覆盖。回执和归档必须来自同一次读取。
    function Test-ProbeEvidenceSnapshot {
        $source = Write-Report 'snapshot' @('最初的检查') @($true)
        $replacement = Write-Report 'replacement' @('后来失败的检查') @($false) $primaryScreen @('library')
        foreach ($file in @('shell-probe.json', 'shell-probe-scope.txt')) {
            $path = Join-Path $source "logs/$file"
            $content = [IO.File]::ReadAllText($path) -replace '\r?\n', "`r`n"
            [IO.File]::WriteAllText($path, $content, [Text.UTF8Encoding]::new($true))
        }
        $originalReport = (Get-FileHash -LiteralPath (Join-Path $source 'logs/shell-probe.json')).Hash
        $originalScope = (Get-FileHash -LiteralPath (Join-Path $source 'logs/shell-probe-scope.txt')).Hash
        $reserve = (Get-Command New-Archive -CommandType Function).ScriptBlock
        function New-Archive([string]$Label) {
            $destination = & $reserve $Label
            foreach ($file in @('shell-probe.json', 'shell-probe-scope.txt')) {
                [IO.File]::Copy((Join-Path $replacement "logs/$file"), (Join-Path $source "logs/$file"), $true)
            }
            return $destination
        }
        $copy = Invoke-RunCase 'source-replaced' $source 0 0
        $result = Read-Summary $copy
        Check ((Get-FileHash -LiteralPath (Join-Path $source 'logs/shell-probe.json')).Hash -cne $originalReport -and
            (Get-FileHash -LiteralPath (Join-Path $source 'logs/shell-probe-scope.txt')).Hash -cne $originalScope) '测试未替换源文件。'
        Check ($result.reportSha256 -ceq $originalReport -and $result.scopeSha256 -ceq $originalScope -and
            (Get-FileHash -LiteralPath (Join-Path $copy 'shell-probe.json')).Hash -ceq $originalReport -and
            (Get-FileHash -LiteralPath (Join-Path $copy 'shell-probe-scope.txt')).Hash -ceq $originalScope) '源文件替换后，归档报告、分区清单与判读时的内容不一致。'
        $null = Invoke-ProbeCase 'replay-source-replaced' @('-Mode','analyze','-ReportDirectory',$copy,'-Section','shell') 0
        # 替换后的清单与请求不符，即使直接从运行入口判读也必须阻断。
        $rejected = $false
        try { $null = Invoke-RunCase 'run-wrong-scope' $source 1 1 }
        catch { $rejected = $_.Exception.Message.Contains('探针实际分区与请求不一致') }
        Check ($rejected -and -not (Test-Path -LiteralPath (Join-Path $testRoot 'archive-run-wrong-scope'))) '未拒绝运行时的分区错配。'
        $cases.Add([pscustomobject]@{ name = 'run-wrong-scope'; passed = $true })
    }
    Test-ProbeEvidenceSnapshot

    # Replace the process boundary with anonymous reports, then reanalyze through the real CLI.
    $overnight = Write-Report 'overnight' @('甲') @($true) ''
    $early = Join-Path $overnight 'logs/app-20261222.log'
    $late = Join-Path $overnight 'logs/app-20261223.log'
    [IO.File]::WriteAllText($early, "[INFO] $primaryScreen", $utf8)
    [IO.File]::SetLastWriteTimeUtc($early, [datetime]::UtcNow.AddDays(-1))
    [IO.File]::WriteAllText($late, '[INFO] 继续执行', $utf8)
    $null = Invoke-RunCase 'after-midnight' $overnight 0 0
    [IO.File]::WriteAllText($late, "[INFO] $primaryScreen`n[INFO] $otherScreen", $utf8)
    $null = Invoke-RunCase 'after-midnight-wrong-screen' $overnight 0 1
    Check ((Get-ScreenLine $overnight) -eq $otherScreen) '跨日后没有采用最近的开屏记录。'
    $noScreen = Write-Report 'no-screen-info' @('甲') @($true) ''
    $null = Invoke-RunCase 'no-screen-info' $noScreen 0 1
    foreach ($singlePassed in @($true, $false)) {
        $fixture = Write-Report "single-$singlePassed" @('独立交互') @($singlePassed)
        $expected = [int](-not $singlePassed)
        $receipt = Invoke-RunCase "run-single-$singlePassed" $fixture $expected $expected
        $single = Read-Summary $receipt
        $fixtureState = Read-Baseline (Join-Path $fixture 'logs/shell-probe.json')
        Check ($fixtureState.Failed.Count -eq $expected -and $fixtureState.Passed.Count -eq (1 - $expected)) '单项数组基线未正确读取。'
        Check ($single.total -eq 1 -and $single.failed -eq $expected -and $single.passed -eq (1 - $expected)) '单项检查被展开成对象或丢失结论。'
        $null = Invoke-ProbeCase "single-$singlePassed" @('-Mode', 'analyze', '-ReportDirectory', $receipt, '-Section', 'shell') $expected
    }
    $green = Write-Report 'green' @('甲', '乙') @($true, $true)
    $greenRun = Invoke-RunCase 'run-green' $green 0 0
    $archive = Invoke-ProbeCase 'green' @('-Mode', 'analyze', '-ReportDirectory', $greenRun, '-Section', 'shell') 0
    $summary = Read-Summary $archive
    Check ($summary.originalRun.processId -eq 1234 -and
        $summary.originalRun.executable -eq (Join-Path $testRoot 'fixture.exe') -and
        $summary.originalRun.executableSha256 -ceq ('A' * 64) -and
        $summary.originalRun.assemblySha256 -ceq ('B' * 64) -and $summary.originalRun.directory -eq $green -and
        $summary.originalRun.verdict -eq 'pass' -and $summary.hostExitCode -eq 0 -and
        $summary.screenActual -eq $primaryScreen -and $summary.verdict -eq 'pass') '归档重判未保留原运行身份、退出码、主屏及结论。'

    foreach ($controls in @('library-controls','music-controls','page-tabs','micro-motion','detail-layout','moviepilot-popular','moviepilot-subscription-detail','performance-journey','performance-scroll','performance-lifetime','performance-rows','motion-rows','performance-volume','motion-volume','performance-posters','motion-posters','motion-preferences','library-return','filter-return','preview-layout','design-tokens','more-forms','selection-surfaces','selection-hosts','poster-press','sidebar-pointer','wall-pointer','chapter-pointer')) {
        $fixture = Write-Report $controls @('甲') @($true)
        [IO.File]::WriteAllText((Join-Path $fixture 'logs/shell-probe-scope.txt'),
            "执行区域：$controls`n未执行检查：1`n默认不跑：0`n", $utf8)
        $receipt = Invoke-RunCase "run-$controls" $fixture 0 0 -FixtureSection $controls
        $null = Invoke-ProbeCase $controls @('-Mode','analyze','-ReportDirectory',$receipt,'-Section',$controls) 0
        $otherScope = switch ($controls) {
            'page-tabs' { 'library-controls' }
            'micro-motion' { 'motion' }
            'detail-layout' { 'detail-cards' }
            'moviepilot-popular' { 'moviepilot' }
            'moviepilot-subscription-detail' { 'moviepilot' }
            'performance-journey' { 'performance' }
            'performance-scroll' { 'performance' }
            'performance-lifetime' { 'performance' }
            'performance-rows' { 'performance' }
            'motion-rows' { 'motion' }
            'performance-volume' { 'performance' }
            'motion-volume' { 'motion' }
            'performance-posters' { 'performance' }
            'motion-posters' { 'motion' }
            'motion-preferences' { 'motion' }
            'library-return' { 'motion' }
            'filter-return' { 'motion' }
            'preview-layout' { 'motion' }
            'design-tokens' { 'motion' }
            'more-forms' { 'metadata' }
            'selection-surfaces' { 'settings' }
            'selection-hosts' { 'settings' }
            'poster-press' { 'library' }
            'sidebar-pointer' { 'library' }
            'wall-pointer' { 'library' }
            'chapter-pointer' { 'playback' }
            default { $controls -replace '-controls$','' }
        }
        $null = Invoke-ProbeCase "$controls-wrong-scope" @('-Mode','analyze','-ReportDirectory',$receipt,'-Section',$otherScope) 2
    }

    $chapterArchive = Join-Path $testRoot 'archive-run-chapter-pointer'
    foreach ($suffix in @('mixed', 'dual', 'numbered')) {
        $invalid = switch ($suffix) {
            'mixed' { @('-Section', 'chapter-pointer,playback') }
            'dual' { @('-Section', 'chapter-pointer', '-DualScreen') }
            'numbered' { @('-Section', 'chapter-pointer', '-Screen', '1') }
        }
        $null = Invoke-ProbeCase "chapter-pointer-$suffix" (@('-Mode', 'analyze', '-ReportDirectory', $chapterArchive) + $invalid) 2
    }
    $red = Write-Report 'red' @('甲', '乙') @($false, $true)
    $redRun = Invoke-RunCase 'run-red-host-nonzero' $red 1 1
    $null = Invoke-ProbeCase 'red-strict' @('-Mode', 'analyze', '-ReportDirectory', $redRun, '-Section', 'shell') 1

    $baselineGreen = Join-Path $testRoot 'baseline-green.json'
    [IO.File]::WriteAllText($baselineGreen,
        (ConvertTo-Json -InputObject ([ordered]@{ schemaVersion = 1; sections = @('shell');
            checks = @([ordered]@{ name = '甲'; passed = $false }, [ordered]@{ name = '乙'; passed = $true }) }) -Depth 5), $utf8)
    $archive = Invoke-ProbeCase 'known-red' @('-Mode', 'analyze', '-ReportDirectory', $redRun, '-Section', 'shell', '-Baseline', $baselineGreen) 0
    $summary = Read-Summary $archive
    Check (@($summary.knownRed).Count -eq 1 -and @($summary.newRed).Count -eq 0 -and
        $summary.verdict -eq 'pass' -and $summary.originalRun.verdict -eq 'fail') '已知红未被识别，或原始严格结论丢失。'

    $duplicateBaseline = Join-Path $testRoot 'baseline-duplicate.json'
    [IO.File]::WriteAllText($duplicateBaseline,
        '{"checks":[{"name":"甲","passed":true},{"name":"甲","passed":false}]}', $utf8)
    $archive = Invoke-ProbeCase 'duplicate-baseline' @('-Mode', 'analyze', '-ReportDirectory', $redRun, '-Section', 'shell',
        '-Baseline', $duplicateBaseline) 2
    $duplicateLog = [IO.File]::ReadAllText((Join-Path $testRoot 'duplicate-baseline.log')) -replace '\s+', ''
    Check ($duplicateLog.Contains('基线存在重名检查') -and -not (Test-Path -LiteralPath $archive)) '歧义基线应在给出结果前被拒绝。'

    $hostFailed = Invoke-RunCase 'run-green-host-failed' $green 1 1
    $archive = Invoke-ProbeCase 'analyze-host-failed' @('-Mode', 'analyze', '-ReportDirectory', $hostFailed,
        '-Section', 'shell', '-Baseline', $baselineGreen) 1
    $summary = Read-Summary $archive
    Check ($summary.hostExitCode -eq 1 -and $summary.originalRun.verdict -eq 'fail' -and
        $summary.verdict -eq 'fail' -and $summary.hostFailure) '宿主退出失败在归档重判中丢失。'
    $null = Invoke-ProbeCase 'analyze-host-failed-again' @('-Mode', 'analyze', '-ReportDirectory', $archive, '-Section', 'shell') 1
    $null = Invoke-RunCase 'run-known-red' $red 1 0 $baselineGreen

    $crash = Invoke-RunCase 'run-process-crash' $red -1073741819 1 $baselineGreen
    $null = Invoke-ProbeCase 'analyze-crash' @('-Mode', 'analyze', '-ReportDirectory', $crash, '-Section', 'shell', '-Baseline', $baselineGreen) 1

    $wrongScreen = Write-Report 'wrong-screen' @('甲','乙') @($true,$true) $otherScreen
    $wrongScreenRun = Invoke-RunCase 'run-on-non-primary' $wrongScreen 0 1
    $archive = Invoke-ProbeCase 'analyze-on-non-primary' @('-Mode', 'analyze', '-ReportDirectory', $wrongScreenRun, '-Section', 'shell') 1
    $summary = Read-Summary $archive
    Check ($summary.screenActual -eq $otherScreen -and $summary.screenFailure -and
        $summary.verdict -eq 'fail') '主屏请求的副屏证据在归档重判中被放行或丢失。'
    $noScreen = Write-Report 'no-screen' @('甲','乙') @($true,$true) ''
    $missingRun = Invoke-RunCase 'run-no-screen' $noScreen 0 1
    $null = Invoke-ProbeCase 'replay-no-screen' @('-Mode','analyze','-ReportDirectory',$missingRun,'-Section','shell') 1
    $enumeratedNote = '枚举第 1 块（--screen=1）'
    $enumeratedRun = Invoke-RunCase 'run-enumerated-secondary' $wrongScreen 0 0 -FixtureScreen $enumeratedNote
    $archive = Invoke-ProbeCase 'analyze-enumerated-secondary' @('-Mode', 'analyze', '-ReportDirectory', $enumeratedRun,
        '-Section', 'shell', '-Screen', '2') 0
    $summary = Read-Summary $archive
    Check ($summary.screen -ceq $enumeratedNote -and $summary.originalRun.screen -ceq $enumeratedNote -and
        $summary.screenActual -ceq $otherScreen -and -not $summary.screenFailure -and
        $summary.verdict -eq 'pass') '归档重判须继承原枚举选屏请求，不能采用本次 CLI 屏幕。'
    $null = Invoke-ProbeCase 'reanalyze-enumerated-secondary' @('-Mode', 'analyze', '-ReportDirectory', $archive,
        '-Section', 'shell', '-Screen', '0') 0
    $mismatchedRun = Invoke-RunCase 'run-enumerated-wrong-screen' $green 0 1 -FixtureScreen $enumeratedNote
    $null = Invoke-ProbeCase 'analyze-enumerated-wrong-screen' @('-Mode', 'analyze', '-ReportDirectory', $mismatchedRun,
        '-Section', 'shell', '-Screen', '2') 1
    $null = Invoke-RunCase 'run-enumerated-no-screen' $noScreen 0 1 -FixtureScreen $enumeratedNote
    $null = Invoke-RunCase 'run-enumerated-primary' $green 0 0 -FixtureScreen '枚举第 2 块（--screen=2）'
    $null = Invoke-RunCase 'run-enumerated-inconsistent-request' $wrongScreen 0 1 -FixtureScreen '枚举第 1 块（--screen=2）'
    $zeroScreen = Write-Report 'screen-zero' @('甲') @($true) $zeroSecondary
    $null = Invoke-RunCase 'run-screen-zero' $zeroScreen 0 1 -FixtureScreen $enumeratedNote
    $lastScreen = Write-Report 'screen-last' @('甲') @($true) $lastSecondary
    $null = Invoke-RunCase 'run-screen-last' $lastScreen 0 0 -FixtureScreen '枚举第 2 块（--screen=2）'
    $outOfRange = Write-Report 'screen-out-of-range' @('甲') @($true) $invalidSecondary
    $invalidRun = Invoke-RunCase 'run-screen-out-of-range' $outOfRange 0 1 -FixtureScreen '枚举第 3 块（--screen=3）'
    $null = Invoke-ProbeCase 'reanalyze-screen-out-of-range' @('-Mode','analyze','-ReportDirectory',$invalidRun,'-Section','shell') 1
    $soleScreen = Write-Report 'sole-screen' @('甲') @($true) '主窗口开在第 1 块屏幕（共 1 块，主屏）'
    $null = Invoke-RunCase 'run-sole-screen' $soleScreen 0 0 -FixtureScreen $enumeratedNote
    $soleSecondary = Write-Report 'sole-secondary' @('甲') @($true) '主窗口开在第 1 块屏幕（共 1 块，非主屏）'
    $null = Invoke-RunCase 'run-sole-secondary' $soleSecondary 0 1 -FixtureScreen $enumeratedNote

    $legacy = Join-Path $testRoot 'legacy'
    [IO.Directory]::CreateDirectory($legacy) | Out-Null
    Copy-Item -LiteralPath (Join-Path $greenRun 'shell-probe.json'), (Join-Path $greenRun 'shell-probe-scope.txt') -Destination $legacy
    [IO.File]::WriteAllText((Join-Path $legacy 'screen.txt'), "请求：$primaryNote`n实际：$primaryScreen`n实际：$otherScreen`n", $utf8)
    $archive = Invoke-ProbeCase 'legacy-no-receipt' @('-Mode', 'analyze', '-ReportDirectory', $legacy, '-Section', 'shell') 1
    $summary = Read-Summary $archive
    Check ($summary.screenActual -eq $otherScreen -and $null -eq $summary.originalRun -and
        $summary.verdict -eq 'unverified') '只剩报告和截屏记录的旧目录应保留最后一条实屏诊断且无法通过。'
    [IO.File]::WriteAllText((Join-Path $legacy 'screen.txt'), "请求：$primaryNote`n实际：$otherScreen`n", $utf8)

    $legacyReceipt = [ordered]@{
        schemaVersion = 1; kind = 'probe-gate'; sourceDirectory = $green
        hostExitCode = 0; screen = $primaryNote; screenActual = $primaryScreen; verdict = 'pass'
    }
    $legacyReceiptPath = Join-Path $legacy 'summary.json'
    [IO.File]::WriteAllText($legacyReceiptPath, (ConvertTo-Json -InputObject $legacyReceipt), $utf8)
    $null = Invoke-ProbeCase 'contradictory-screen-records' @('-Mode', 'analyze', '-ReportDirectory', $legacy, '-Section', 'shell') 2
    $receiptOnly = Join-Path $testRoot 'legacy-receipt-only'
    [IO.Directory]::CreateDirectory($receiptOnly) | Out-Null
    foreach ($file in @('summary.json','shell-probe.json','shell-probe-scope.txt')) {
        Copy-Item -LiteralPath (Join-Path $legacy $file) -Destination $receiptOnly
    }
    $null = Invoke-ProbeCase 'legacy-no-screen-file' @('-Mode','analyze','-ReportDirectory',$receiptOnly,'-Section','shell') 0
    $conflicts = [ordered]@{
        'request' = "请求：$enumeratedNote`n实际：$primaryScreen`n"
        'no-record' = "请求：$primaryNote`n实际：没有开屏记录`n"
        'incomplete' = "请求：$primaryNote`n"
        'duplicate' = "请求：$primaryNote`n实际：$otherScreen`n实际：$primaryScreen`n"
    }
    foreach ($kind in $conflicts.Keys) {
        [IO.File]::WriteAllText((Join-Path $legacy 'screen.txt'), $conflicts[$kind], $utf8)
        $null = Invoke-ProbeCase "legacy-screen-$kind" @('-Mode','analyze','-ReportDirectory',$legacy,'-Section','shell') 2
    }
    [IO.File]::WriteAllText((Join-Path $legacy 'screen.txt'), "请求：$primaryNote`n实际：$primaryScreen`n", $utf8)
    $archive = Invoke-ProbeCase 'legacy-run-primary' @('-Mode', 'analyze', '-ReportDirectory', $legacy, '-Section', 'shell') 0
    $summary = Read-Summary $archive
    Check ($summary.screenActual -eq $primaryScreen -and $summary.originalRun.directory -eq $green -and
        $summary.originalRun.verdict -eq 'pass' -and $summary.verdict -eq 'pass') '有首次运行回执的旧报告应继续支持。'
    $legacyReceipt.hostExitCode = $null
    [IO.File]::WriteAllText($legacyReceiptPath, (ConvertTo-Json -InputObject $legacyReceipt), $utf8)
    $null = Invoke-ProbeCase 'legacy-analysis-only' @('-Mode', 'analyze', '-ReportDirectory', $legacy, '-Section', 'shell') 1

    $unknownBaseline = Join-Path $testRoot 'invalid-baseline.json'
    $null = Invoke-ProbeCase 'baseline-without-run' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Section', 'shell',
        '-Baseline', $unknownBaseline, '-UpdateBaseline') 2
    $null = Invoke-ProbeCase 'baseline-with-host-failure' @('-Mode', 'analyze', '-ReportDirectory', $hostFailed, '-Section', 'shell',
        '-Baseline', $unknownBaseline, '-UpdateBaseline') 2
    $null = Invoke-ProbeCase 'baseline-with-wrong-screen' @('-Mode', 'analyze', '-ReportDirectory', $wrongScreenRun, '-Section', 'shell',
        '-Baseline', $unknownBaseline, '-UpdateBaseline') 2
    Check (-not (Test-Path -LiteralPath $unknownBaseline)) '缺少原始运行证据或已有宿主/主屏失败的归档，不得用来写基线。'

    foreach ($file in @('shell-probe.json', 'shell-probe-scope.txt')) {
        $name = if ($file -eq 'shell-probe.json') { 'changed-report' } else { 'changed-scope' }
        $tampered = Join-Path $testRoot $name
        Copy-Item -LiteralPath $greenRun -Destination $tampered -Recurse
        [IO.File]::AppendAllText((Join-Path $tampered $file), ' ', $utf8)
        $archive = Invoke-ProbeCase $name @('-Mode', 'analyze', '-ReportDirectory', $tampered, '-Section', 'shell') 2
        $diagnostic = [IO.File]::ReadAllText((Join-Path $testRoot "$name.log")) -replace '\s+', ''
        Check ($diagnostic.Contains('归档报告或分区清单与运行回执不一致') -and -not (Test-Path -LiteralPath $archive)) "未拒绝内容已变的 $file。"
    }

    $newRed = Write-Report 'new-red' @('甲', '丙') @($false, $false)
    $candidate = Invoke-RunCase 'run-new-red' $newRed 1 1
    $archive = Invoke-ProbeCase 'new-red' @('-Mode', 'analyze', '-ReportDirectory', $candidate, '-Section', 'shell', '-Baseline', $baselineGreen) 1
    $summary = Get-Content -LiteralPath (Join-Path $archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Check (@($summary.newRed).Count -eq 1 -and @($summary.knownRed).Count -eq 1) '新增红与已知红没有分开计数。'

    $archive = Invoke-ProbeCase 'fixed' @('-Mode', 'analyze', '-ReportDirectory', $greenRun, '-Section', 'shell', '-Baseline', $baselineGreen) 0
    $summary = Get-Content -LiteralPath (Join-Path $archive 'summary.json') -Raw -Encoding utf8 | ConvertFrom-Json
    Check (@($summary.fixedRed).Count -eq 1) '已修复红项没有记录。'

    $smokeAreas = @('shell', 'search-state', 'playback')
    $smoke = Write-Report 'smoke' @('启动', '搜索恢复', '播放控件') @($true, $true, $true) -Areas $smokeAreas
    $smokeRun = Invoke-RunCase 'run-smoke' $smoke 0 0 -FixtureSection $smokeAreas
    $null = Invoke-ProbeCase 'smoke' @('-Mode','analyze','-ReportDirectory',$smokeRun,'-Profile','smoke') 0
    $null = Invoke-ProbeCase 'smoke-missing-areas' @('-Mode','analyze','-ReportDirectory',$greenRun,'-Profile','smoke') 2
    $null = Invoke-ProbeCase 'smoke-is-not-all' @('-Mode','analyze','-ReportDirectory',$smokeRun,'-Profile','all') 2
    $smokeRed = Write-Report 'smoke-red' @('启动', '搜索恢复', '播放控件') @($true, $false, $true) -Areas $smokeAreas
    $smokeRedRun = Invoke-RunCase 'run-smoke-red' $smokeRed 1 1 -FixtureSection $smokeAreas
    $null = Invoke-ProbeCase 'smoke-red' @('-Mode','analyze','-ReportDirectory',$smokeRedRun,'-Profile','smoke') 1

    $unknownProfile = Invoke-ProbeCase 'unknown-profile' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Profile', 'no-such') 2
    $unknownSection = Invoke-ProbeCase 'unknown-section' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Section', 'no-such') 2
    $both = Invoke-ProbeCase 'profile-and-section' @('-Mode', 'analyze', '-ReportDirectory', $green, '-Profile', 'shell', '-Section', 'shell') 2

    $duplicate = Write-Report 'duplicate' @('甲','甲') @($true,$false)
    $null = Invoke-ProbeCase 'duplicate' @('-Mode', 'analyze', '-ReportDirectory', $duplicate, '-Section', 'shell') 2
    Check (([IO.File]::ReadAllText((Join-Path $testRoot 'duplicate.log')) -replace '\s+', '').Contains('探针报告存在重名检查')) '未按重名检查拒绝报告。'

    $broken = Write-Report 'broken' @('甲') @($true)
    [IO.File]::WriteAllText((Join-Path $broken 'logs/shell-probe.json'), '{not json', $utf8)
    $null = Invoke-ProbeCase 'broken' @('-Mode', 'analyze', '-ReportDirectory', $broken, '-Section', 'shell') 2
    Check (([IO.File]::ReadAllText((Join-Path $testRoot 'broken.log')) -replace '\s+', '').Contains('探针报告不是合法JSON')) '未按 JSON 格式错误拒绝报告。'

    $singleObject = Write-Report 'single-object' @('甲') @($true)
    [IO.File]::WriteAllText((Join-Path $singleObject 'logs/shell-probe.json'),
        '{"Name":"甲","Passed":true,"Detail":""}', $utf8)
    $null = Invoke-ProbeCase 'not-an-array' @('-Mode', 'analyze', '-ReportDirectory', $singleObject, '-Section', 'shell') 2
    Check ((Get-Content -Raw -LiteralPath (Join-Path $testRoot 'not-an-array.log')) -match '探针报告必须是检查数组') '单项对象不可伪装成检查数组。'

    $empty = Write-Report 'empty' @() @()
    $null = Invoke-ProbeCase 'empty-report' @('-Mode', 'analyze', '-ReportDirectory', $empty, '-Section', 'shell') 2
    try {
        $null = Invoke-RunCase 'empty-run' $empty 0 0
        throw '空检查报告被运行门禁误判通过。'
    } catch {
        Check ($_.Exception.Message.Contains('探针报告没有执行任何检查')) '空检查报告必须因缺少执行证据而被拒绝。'
    }

    $missing = Join-Path $testRoot 'missing'
    [IO.Directory]::CreateDirectory((Join-Path $missing 'logs')) | Out-Null
    $null = Invoke-ProbeCase 'missing-report' @('-Mode', 'analyze', '-ReportDirectory', $missing, '-Section', 'shell') 2

    $baselinePath = Join-Path $testRoot 'baseline-created.json'
    $null = Invoke-ProbeCase 'update-baseline' @('-Mode', 'analyze', '-ReportDirectory', $redRun, '-Section', 'shell',
        '-Baseline', $baselinePath) 2
    $null = Invoke-ProbeCase 'update-baseline-write' @('-Mode', 'analyze', '-ReportDirectory', $redRun, '-Section', 'shell',
        '-Baseline', $baselinePath, '-UpdateBaseline') 1
    $null = Invoke-ProbeCase 'known-after-update' @('-Mode', 'analyze', '-ReportDirectory', $redRun, '-Section', 'shell',
        '-Baseline', $baselinePath) 0

    $sectionSource = Get-Content -LiteralPath (Join-Path $root 'src/Momoka.Core/Infrastructure/ShellProbeSections.cs') -Raw -Encoding utf8
    $sourceSections = @([regex]::Matches($sectionSource, 'public const string [A-Za-z]+ = "([^"]+)"') |
        ForEach-Object { $_.Groups[1].Value })
    $sourceSections = @($sourceSections | Where-Object { $_ -ne 'search-preview' })
    $missingInTool = @($sourceSections | Where-Object { $allSections -notcontains $_ })
    $extraInTool = @($allSections | Where-Object { $sourceSections -notcontains $_ })
    Check (-not $missingInTool.Count -and -not $extraInTool.Count) "探针分区与源码不一致：漏 $($missingInTool -join ',')；多 $($extraInTool -join ',')"

    $cases.Add([pscustomobject]@{ name = 'section-source-parity'; passed = $true })

    $logFixture = Join-Path $testRoot 'run-identity'
    $staleRun = [IO.Directory]::CreateDirectory((Join-Path $logFixture 'shell-probe-stale-1234')).FullName
    $currentRun = [IO.Directory]::CreateDirectory((Join-Path $logFixture 'shell-probe-current-1234')).FullName
    $null = [IO.Directory]::CreateDirectory((Join-Path $logFixture 'shell-probe-concurrent-1235'))
    Check ((Get-FreshProbeDirectory $logFixture @($staleRun) 1234 0) -eq $currentRun) '只能选取本轮 PID 对应的新日志。'
    $nameHash = Get-ProbeHash ([IO.Path]::GetFileName($currentRun))
    Check ((Get-FreshProbeDirectory $logFixture @() 1234 0 $nameHash) -eq $currentRun) '共享请求必须匹配本轮目录名与 PID，不能误用排队期间同 PID 的旧报告。'
    try {
        Get-FreshProbeDirectory $logFixture @($staleRun, $currentRun) 1234 0
        throw '错误地选了其他运行的日志。'
    } catch {
        Check ($_.Exception.Message.Contains('未找到唯一对应的新日志目录')) '没有对应日志时必须明确报错。'
    }
    $cases.Add([pscustomobject]@{ name = 'run-directory-identity'; passed = $true })

    # 精简发布件（Momoka.Probes=0）必须在启动前被拒绝；带探针验证件（Momoka.Probes=1）通过标记检查。
    $fixtureExe = Join-Path $testRoot 'probe-marker-fixture.exe'
    [IO.File]::WriteAllText($fixtureExe, 'fixture')
    $fixtureDll = [IO.Path]::ChangeExtension($fixtureExe, '.dll')
    function New-MarkerBytes([string]$Value, [string]$MarkerKey = 'Momoka.Probes') {
        $blob = [string][char]1 + [char]0 + [char]$markerKey.Length + $markerKey + [char]1 + $Value + [char]0 + [char]0
        return [Text.Encoding]::GetEncoding(28591).GetBytes($blob)
    }
    [IO.File]::WriteAllBytes($fixtureDll, (New-MarkerBytes '0'))
    $rejectedRelease = $false
    try { Assert-ProbeExecutable $fixtureExe | Out-Null } catch { $rejectedRelease = $_.Exception.Message.Contains('Momoka.Probes=1') }
    Check $rejectedRelease '精简发布件必须被探针门禁拒绝。'
    [IO.File]::WriteAllBytes($fixtureDll, (New-MarkerBytes '1'))
    Assert-ProbeExecutable $fixtureExe
    $cases.Add([pscustomobject]@{ name = 'probe-build-marker-guard'; passed = $true })

    $smokePlan = New-ProbeRunPlan @{ Exe = $fixtureExe; Profile = 'smoke'; SingleScreen = $true }
    Check (($smokePlan.Primary -join ',') -ceq ($smokeAreas -join ',') -and -not $smokePlan.Secondary.Count) '核心冒烟分区与发布计划不符。'
    $cases.Add([pscustomobject]@{ name = 'smoke-plan'; passed = $true })

    # 只替换进程、显示器和计时读数，实际拆分、回执核对、归档与单屏重判走正式入口。
    function Test-DualScreenCases {
        $fixed = @{ Exe = $fixtureExe; DualScreen = $true }
        $rejected = $false
        try { $null = New-ProbeRunPlan $fixed } catch { $rejected = $_.Exception.Message.Contains('Momoka.DualScreen=1') }
        Check $rejected '旧验证件忽略双屏请求时必须在启动前被拒绝。'
        [IO.File]::WriteAllBytes($fixtureDll, ((New-MarkerBytes '1') + (New-MarkerBytes '1' 'Momoka.DualScreen')))
        $split = New-ProbeRunPlan $fixed
        $cases.Add([pscustomobject]@{ name = 'dual-screen-build-marker'; passed = $true })
        Check (($split.Primary -join ',') -ceq 'plex-state' -and ($split.Secondary -join ',') -ceq 'jellyfin-latest') '默认双屏分区不符。'
        $accounts = New-ProbeRunPlan ($fixed + @{ Profile = 'accounts' })
        Check ((($accounts.Primary | Sort-Object) -join ',') -ceq 'accounts,jellyfin-upload,shell' -and
            (($accounts.Secondary | Sort-Object) -join ',') -ceq 'jellyfin-latest,plex-state') '账号预设分区遗漏或需要输入的用例被分到副屏。'
        $custom = New-ProbeRunPlan ($fixed + @{ Section = 'SHADERS,shell,shaders' })
        Check (($custom.Primary -join ',') -ceq 'shell' -and ($custom.Secondary -join ',') -ceq 'shaders') '显式点名必须去重并把交互分区留在主屏。'
        foreach ($scope in @('shell,accounts', 'shaders,shaders', 'performance,shaders', 'motion,plex-state', 'library,jellyfin-latest')) {
            $rejected = $false
            try { $null = New-ProbeRunPlan ($fixed + @{ Section = $scope }) }
            catch { $rejected = $_.Exception.Message -match '独占桌面|两个可分开的分区' }
            Check $rejected "不允许拆分的双屏组合未被正确拒绝：$scope"
        }
        $cases.Add([pscustomobject]@{ name = 'dual-screen-selection'; passed = $true })

        # 归档开始时屏幕日志已被替换。判定、回执和 screen.txt 仍须对应同一份快照。
        $reserve = (Get-Command New-Archive -CommandType Function).ScriptBlock
        function New-Archive([string]$Label) {
            $destination = & $reserve $Label
            if ($scenario -eq 'pass') {
                [IO.File]::WriteAllText((Join-Path $side 'logs/app-fixture.log'), "$primaryScreen，显示器 21", $utf8)
            }
            return $destination
        }
        foreach ($scenario in @('secondary-zero', 'secondary-index', 'primary-index', 'wrong-role', 'missing-display', 'pass', 'same-display',
            'wrong-display', 'no-overlap', 'excess-overlap', 'child-exit', 'child-red', 'missing-render', 'empty-render', 'real-screen')) {
            $name = "dual-screen-$scenario"
            $ArchiveDirectory = Join-Path $testRoot "archive-$name"
            $pair = @{
                primaryPid = 1234; secondaryPid = 1235; secondaryDirectory = 'shell-probe-20261224-123456000-1235'
                primaryDisplay = '21'; secondaryDisplay = '33'; primaryExit = 0; secondaryExit = 0; overlapMs = 60
            }
            switch ($scenario) {
                'same-display' { $pair.secondaryDisplay = $pair.primaryDisplay }
                'no-overlap' { $pair.overlapMs = 0 }
                'excess-overlap' { $pair.overlapMs = 101 }
                'child-exit' { $pair.secondaryExit = 7 }
            }
            $display = if ($scenario -eq 'wrong-display') { '42' } else { $pair.secondaryDisplay }
            $primaryLine = switch ($scenario) {
                'primary-index' { "$invalidPrimary，显示器 21" }
                'pass' { "$firstPrimary，显示器 21" }
                default { "$primaryScreen，显示器 21" }
            }
            $secondaryLine = switch ($scenario) {
                'pass' { "$lastSecondary，显示器 $display" }
                'secondary-zero' { "$zeroSecondary，显示器 $display" }
                'secondary-index' { "$invalidSecondary，显示器 $display" }
                'wrong-role' { "$primaryScreen，显示器 $display" }
                'missing-display' { $otherScreen }
                default { "$otherScreen，显示器 $display" }
            }
            $main = Write-Report "$name/shell-probe-20261224-123456000-1234" @('甲') @($true) $primaryLine $split.Primary
            $side = Write-Report "$name/$($pair.secondaryDirectory)" @('乙') @($scenario -ne 'child-red') $secondaryLine $split.Secondary
            if ($scenario -ne 'missing-render') {
                $contents = if ($scenario -eq 'empty-render') { '' } else { 'render' }
                [IO.File]::WriteAllText((Join-Path $side 'logs/fixture-render.png'), $contents)
            }
            if ($scenario -eq 'real-screen') { [IO.File]::WriteAllText((Join-Path $side 'logs/fixture-screen.png'), 'screen') }
            [IO.File]::WriteAllText((Join-Path $main 'logs/dual-screen.json'), (ConvertTo-Json -InputObject $pair), $utf8)
            $run = @{
                Directory = $main; SecondaryDirectory = $side; Pair = Read-ProbePair $main 1234
                ExitCode = 0; Screen = $primaryNote; BuildSha256 = 'A' * 64; Executable = $fixtureExe
                Queue = @{ QueueWaitMs = 10; Result = @{ executionMs = 100; sharedCount = 1 } }
            }
            $code = Write-DualScreenResult $run $split
            $result = Read-Summary $ArchiveDirectory
            $screenText = [IO.File]::ReadAllText((Join-Path $ArchiveDirectory 'secondary/screen.txt'))
            Check ($result.reports.secondary.screenActual -ceq $secondaryLine -and
                $screenText.Contains("实际：$secondaryLine")) "副屏开窗记录与回执或归档不一致：$name"
            $expected = if ($scenario -eq 'pass') { 'pass' } else { 'fail' }
            Check ($code -eq [int]($expected -eq 'fail') -and $result.verdict -ceq $expected -and
                $result.kind -ceq 'probe-dual-screen' -and $result.total -eq 2 -and $result.overlapMs -eq $pair.overlapMs -and
                $result.secondaryExit -eq $pair.secondaryExit -and $result.failed -eq [int]($scenario -eq 'child-red')) "双屏回执误判：$name"
            if ($scenario -eq 'child-red') { Check (($result.reports.secondary.failed -join ',') -ceq '乙') '副屏失败项丢失。' }
            $cases.Add([pscustomobject]@{ name = $name; passed = $true })
        }

        $dual = Join-Path $testRoot 'archive-dual-screen-pass'
        $baselineFile = Join-Path $testRoot 'dual-invalid-baseline.json'
        $null = Invoke-ProbeCase 'dual-screen-no-replay' @('-Mode','analyze','-ReportDirectory',$dual,'-Section','plex-state') 2
        foreach ($role in @('primary', 'secondary')) {
            $source = Join-Path $dual $role
            $report = (Read-Summary $dual).reports.$role
            Check ($report.reportSha256 -ceq (Get-FileHash -LiteralPath (Join-Path $source 'shell-probe.json')).Hash -and
                $report.scopeSha256 -ceq (Get-FileHash -LiteralPath (Join-Path $source 'shell-probe-scope.txt')).Hash) "双屏 $role 归档与回执摘要不一致。"
            $rejected = $false
            try { $null = Read-Baseline (Join-Path $source 'shell-probe.json') }
            catch { $rejected = $_.Exception.Message.Contains('不可用于单屏基线') }
            Check $rejected "双屏 $role 原始报告不能充当单屏基线。"
            $analysis = Invoke-ProbeCase "dual-screen-no-baseline-$role" @('-Mode','analyze','-ReportDirectory',$source,
                '-Section',($split[$role] -join ','),'-Baseline',$baselineFile,'-UpdateBaseline') 2
            Check ((Read-Summary $analysis).verdict -eq 'unverified' -and -not (Test-Path -LiteralPath $baselineFile)) "双屏 $role 被误用为单屏基线。"
            Check ([bool](Get-PairMarker $analysis)) "双屏 $role 重判时丢失了配对信息。"
        }
        $null = Invoke-ProbeCase 'dual-screen-enumerated' @('-DualScreen', '-Screen', '1', '-Exe', $fixtureExe) 2
        $null = Invoke-ProbeCase 'dual-screen-baseline' @('-DualScreen', '-Baseline', $baselineFile, '-Exe', $fixtureExe) 2
        $null = Invoke-ProbeCase 'dual-screen-performance' @('-DualScreen', '-Section', 'performance,shaders', '-Exe', $fixtureExe) 2
        $null = Invoke-ProbeCase 'conflicting-screens' @('-DualScreen', '-SingleScreen', '-Exe', $fixtureExe) 2
    }
    Test-DualScreenCases

    function Test-DispatchCases {
        function Get-ProbeDisplayCount { return $displays }
        $displays = 2
        $mixed = @{ Exe = $fixtureExe; Section = @('fnnas-menu','person-layout','search-state') }
        $old = New-ProbeRunPlan $mixed
        Check (-not $old.Secondary.Count -and -not $old.Queue.host) '仅支持固定配对的旧构建不能自动双屏。'
        $markers = (New-MarkerBytes '1') + (New-MarkerBytes '1' 'Momoka.DualScreen') + (New-MarkerBytes '1' 'Momoka.ProbeDispatch')
        [IO.File]::WriteAllBytes($fixtureDll, $markers)
        $split = New-ProbeRunPlan $mixed
        Check (($split.Primary -join ',') -ceq 'fnnas-menu' -and ($split.Secondary -join ',') -ceq 'person-layout,search-state' -and
            $split.Queue.firstSecondary -ceq 'person-layout,search-state' -and $split.Queue.cost -eq (Get-ProbeCost $split.Primary)) '自动拆分分区或主屏较长时的估时错误。'
        $accounts = New-ProbeRunPlan @{ Exe = $fixtureExe; Profile = 'accounts' }
        Check ($accounts.Primary.Count -eq 3 -and $accounts.Secondary.Count -eq 2) '完整账号预设应自动拆分。'
        $main = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'accounts' }
        $render = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'search-state' }
        Check ($main.Queue.host -and -not $main.Queue.render -and $render.Queue.render -and $main.Queue.dispatchKey -and
            $main.Queue.dispatchKey -ceq $render.Queue.dispatchKey) '跨窗口派单身份不符。'
        $manual = New-ProbeRunPlan ($mixed + @{ DualScreen = $true })
        Check (-not $manual.Queue.host -and -not $manual.Queue.priority -and $manual.Key -cne $split.Key) '固定配对不能接单或共享自动拆分的宿主。'
        $both = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'search-state,plex-state,shaders' }
        Check ($both.Queue.sections -ceq 'search-state' -and $both.Queue.firstSecondary -ceq 'plex-state,shaders' -and
            $both.Queue.cost -eq (Get-ProbeCost $both.Secondary)) '全渲染组合应留首项在主屏，估时取更长的副屏总耗时。'
        foreach ($combined in @($split, $both)) {
            Check ($combined.Queue.host -and -not $combined.Queue.render -and $combined.Queue.dispatchKey -ceq $main.Queue.dispatchKey) '自动组合应能继续接单，且不能整体派往副屏。'
        }
        $chapter = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'chapter-pointer' }
        Check (-not $chapter.Queue.priority -and -not $chapter.Queue.host) '章节指针等独立分区不得参与双屏派单。'
        $cases.Add([pscustomobject]@{ name = 'dispatch-after-automatic-pair'; passed = $true })
        $same = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'search-state,shaders,plex-state' }
        $swapped = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'shaders,search-state,plex-state' }
        Check ($both.Key -ceq $same.Key -and $both.Key -cne $swapped.Key -and $both.Key -cne $render.Key) '共享须忽略同屏顺序，区分主副屏分工与单屏请求。'
        $cases.Add([pscustomobject]@{ name = 'probe-plan-pair-identity'; passed = $true })
        # 两份组合包含相同分区，只有把 search-state 留在主屏的那份不能再接它。
        Check (-not (Test-ProbeSecondaryMatch $both.Queue $render.Queue) -and
            (Test-ProbeSecondaryMatch $swapped.Queue $render.Queue) -and
            -not (Test-ProbeSecondaryMatch $manual.Queue $render.Queue)) '主屏分工或固定配对的副屏接单资格错误。'
        $cases.Add([pscustomobject]@{ name = 'probe-plan-secondary-match'; passed = $true })
        foreach ($scope in @('accounts','shell,accounts','library,shaders','motion,search-state','performance,person-layout')) {
            $single = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = $scope }
            Check (-not $single.Secondary.Count -and ($single.Primary -join ',') -ceq $scope) "不应自动拆分 $scope。"
        }
        foreach ($flag in @('SingleScreen','Strict','NoCoalesce','Screen','UpdateBaseline','Baseline')) {
            $options = $mixed.Clone()
            $options[$flag] = if ($flag -eq 'Screen') { 0 } else { $true }
            $single = New-ProbeRunPlan $options
            Check (-not $single.Secondary.Count -and -not $single.Queue.host -and -not $single.Queue.priority) "$flag 应禁用自动双屏与优先调度。"
            $shared = $flag -in @('SingleScreen','Strict','Screen')
            Check (($single.Key -ceq (New-ProbeRunPlan $options).Key) -eq $shared) "$flag 的共享策略不符。"
        }
        $displays = 1
        $single = New-ProbeRunPlan $mixed
        Check (-not $single.Secondary.Count -and -not $single.Queue.host -and $single.Queue.priority) '单屏仍可优先，但不能启用双屏调度。'
        $cases.Add([pscustomobject]@{ name = 'automatic-dispatch-selection'; passed = $true })

        $side = Write-Report 'raw-side' @('搜索') @($true) $otherScreen @('search-state')
        [IO.File]::WriteAllText((Join-Path $side 'logs/probe-secondary.json'), '{"isSecondary":true}')
        Check (Test-SecondaryPictures $side @('search-state')) '纯搜索状态检查无需截图。'
        $copy = Invoke-ProbeCase 'reanalyze-raw-secondary' @('-Mode','analyze','-ReportDirectory',$side,'-Section','search-state') 1
        foreach ($source in @($side,$copy)) {
            $rejected = $false
            try { $null = Read-Baseline (Get-JsonPath $source) } catch { $rejected = $_.Exception.Message.Contains('不可用于单屏基线') }
            Check $rejected '副屏原始报告和重判副本均不可作单屏基线。'
        }
        $pair = @{ primaryPid = 1234; secondaryPid = 1235; secondaryDirectory = 'shell-probe-20261224-123456000-1235'
            primaryDisplay = '21'; secondaryDisplay = '33'; secondaryExit = 0; overlapMs = 100; executionMs = 100 }
        $logRoot = Join-Path $testRoot 'dispatch'
        $main = Write-Report 'dispatch/shell-probe-20261224-123456000-1234' @('主') @($true) "$firstPrimary，显示器 21"
        $child = Write-Report "dispatch/$($pair.secondaryDirectory)" @('副') @($true) "$lastSecondary，显示器 33" @('search-state')
        [IO.File]::WriteAllText((Join-Path $child 'logs/probe-secondary.json'),
            '{"isSecondary":true,"primaryPid":1234,"secondaryPid":1235}', $utf8)
        $ticket = @{ Started = (Get-ProbeClockMs) - 1000; Id = 'fixture'; Ids = @('fixture') }
        $result = Read-ProbeSecondaryResult $pair $ticket @{ Id = 1234 } $logRoot @()
        $run = @{ Directory = $child; Side = $result; ExitCode = 0; Queue = @{ QueueWaitMs = 10 }
            Executable = $fixtureExe; BuildSha256 = 'A' * 64 }
        foreach ($scenario in @('pass','secondary-zero','secondary-index','wrong-role','wrong-display')) {
            $line = switch ($scenario) {
                'secondary-zero' { "$zeroSecondary，显示器 33" }
                'secondary-index' { "$invalidSecondary，显示器 33" }
                'wrong-role' { "$primaryScreen，显示器 33" }
                'wrong-display' { "$lastSecondary，显示器 42" }
                default { "$lastSecondary，显示器 33" }
            }
            [IO.File]::WriteAllText((Join-Path $child 'logs/app-fixture.log'), $line, $utf8)
            $ArchiveDirectory = Join-Path $testRoot "archive-dispatch-$scenario"
            $code = Write-ProbeSecondary $run @('search-state')
            $summary = Read-Summary $ArchiveDirectory
            $expected = if ($scenario -eq 'pass') { 'pass' } else { 'fail' }
            Check ($code -eq [int]($expected -eq 'fail') -and $summary.verdict -ceq $expected -and
                $summary.screenActual -ceq $line -and $summary.failed -eq 0) "独立副屏选屏判定错误：$scenario"
            $cases.Add([pscustomobject]@{ name = "dispatch-$scenario"; passed = $true })
        }
        [IO.File]::WriteAllText((Join-Path $main 'logs/app-fixture.log'), "$invalidPrimary，显示器 21", $utf8)
        $rejected = $false
        try { $null = Read-ProbeSecondaryResult $pair $ticket @{ Id = 1234 } $logRoot @() }
        catch { $rejected = $_.Exception.Message.Contains('主屏位置') }
        Check $rejected '主屏序号超过屏幕总数时不能派发成功回执。'
        $cases.Add([pscustomobject]@{ name = 'dispatch-primary-index'; passed = $true })
        foreach ($duration in @(0, 101, 999999)) {
            $pair.overlapMs = $duration
            $rejected = $false
            try { $null = Read-ProbeSecondaryResult $pair @{ Started = Get-ProbeClockMs } @{ Id = 1234 } $testRoot @() }
            catch { $rejected = $_.Exception.Message.Contains('时间不匹配') }
            Check $rejected '副屏无实际重叠或耗时矛盾时不得通过。'
        }
        $cases.Add([pscustomobject]@{ name = 'dispatch-secondary-evidence'; passed = $true })
    }
    Test-DispatchCases

    # 客机路由在联系本机调度脚本前就拒绝不支持的请求；这些路径不依赖部署，也不会启动任何进程。
    foreach ($case in @(
        @{ Name = 'vm-dual-screen'; Arguments = @('-OnGuest', '-DualScreen', '-Exe', $fixtureExe); Reason = '不支持 -DualScreen' },
        @{ Name = 'vm-numbered-screen'; Arguments = @('-OnGuest', '-Screen', '1', '-Exe', $fixtureExe); Reason = '只接受默认主屏' },
        @{ Name = 'vm-both-switches'; Arguments = @('-OnGuest', '-OnHost', '-Exe', $fixtureExe); Reason = '不能一起使用' },
        @{ Name = 'vm-unknown-section'; Arguments = @('-OnGuest', '-Section', 'no-such', '-Exe', $fixtureExe); Reason = '未知探针分区' }
    )) {
        $log = Join-Path $testRoot ($case.Name + '.log')
        $arguments = $case.Arguments
        $savedEa = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & $hostExe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath @arguments -ArchiveDirectory (Join-Path $testRoot ('archive-' + $case.Name)) *>&1 |
                ForEach-Object { $_.ToString() } | Out-File -LiteralPath $log -Width 4096
            $code = $LASTEXITCODE
        } finally { $ErrorActionPreference = $savedEa }
        Check ($code -eq 2 -and ([IO.File]::ReadAllText($log) -replace '\s+', '').Contains(($case.Reason -replace '\s', '')) -and
            -not (Test-Path -LiteralPath (Join-Path $testRoot ('archive-' + $case.Name)))) "客机路由未在调度前拒绝：$($case.Name)；$log"
        $cases.Add([pscustomobject]@{ name = $case.Name; passed = $true })
    }

    function Test-PlanSharing {
        function Get-ProbeDisplayCount { return 2 }
        foreach ($scope in @('performance', 'performance-journey', 'performance-scroll', 'performance-lifetime', 'performance-rows', 'motion-rows', 'performance-volume', 'motion-volume', 'performance-posters', 'motion-posters', 'motion-preferences', 'library-return', 'filter-return', 'preview-layout', 'design-tokens', 'more-forms', 'selection-surfaces', 'selection-hosts', 'poster-press', 'sidebar-pointer', 'wall-pointer', 'motion', 'micro-motion', 'settings-scroll', 'all')) {
            $options = if ($scope -eq 'all') { @{ Profile = 'all' } } else { @{ Section = @('shell', $scope) } }
            $options.Exe = $fixtureExe
            $plan = New-ProbeRunPlan $options
            Check (-not $plan.Queue.priority -and $plan.Key -cne (New-ProbeRunPlan $options).Key) "$scope 不可优先或共用运行结果。"
        }
        $chapter = New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'chapter-pointer' }
        Check (-not $chapter.Queue.priority -and -not $chapter.Queue.host -and $chapter.Key -cne (New-ProbeRunPlan @{ Exe = $fixtureExe; Section = 'chapter-pointer' }).Key) 'chapter-pointer 不可优先、双屏派单或共用运行结果。'
        foreach ($scope in @('playback', 'library-paging')) {
            $options = @{ Exe = $fixtureExe; Section = $scope }
            $plan = New-ProbeRunPlan $options
            Check (-not $plan.Queue.priority -and $plan.Key -ceq (New-ProbeRunPlan $options).Key) "$scope 不可优先，但相同请求仍可共享。"
        }
        $single = @{ Exe = $fixtureExe; Section = 'shell'; Screen = 0 }
        $key = (New-ProbeRunPlan $single).Key
        Check ($key -cne (New-ProbeRunPlan ($single + @{ Strict = $true })).Key) '不同判定条件不可共用运行结果。'
        $single.Screen = 1
        Check ($key -cne (New-ProbeRunPlan $single).Key) '不同屏幕不可共用运行结果。'
        $cases.Add([pscustomobject]@{ name = 'probe-queue-isolation'; passed = $true })
    }
    Test-PlanSharing

    $guide = [IO.File]::ReadAllText((Join-Path $root 'docs/开发与验证.md'))
    $glossary = [IO.File]::ReadAllText((Join-Path $root 'GLOSSARY.md'))
    Check ($glossary.Contains('## 探针运行计划') -and $guide.Contains('../GLOSSARY.md#探针运行计划') -and
        $guide.Contains('仍可共用一次运行')) '缺少探针运行计划与主屏共享说明。'
    Check ($glossary.Contains('## 副屏接单资格') -and $guide.Contains('../GLOSSARY.md#副屏接单资格') -and
        $guide.Contains('shaders,plex-state') -and $guide.Contains('无需让行')) '缺少副屏接单资格与分区冲突示例。'
    Check ($glossary.Contains('## 探针证据快照') -and $guide.Contains('../GLOSSARY.md#探针证据快照') -and
        $glossary.Contains('选屏请求和开窗记录') -and $guide.Contains('屏幕编号必须在 1 到屏幕总数之间') -and
        $guide.Contains('主副屏角色与显示器标识') -and $guide.Contains('重判沿用原始选屏请求') -and
        $guide.Contains('reportSha256') -and $guide.Contains('scopeSha256')) '缺少探针证据快照或重判摘要说明。'
    foreach ($term in @('显式 `-Screen 1..9`', '实际序号与原请求严格相同', '错屏或缺记录仍拒绝',
        '继承原运行回执的选屏请求', '副屏结果只覆盖实际执行范围', '页面自身的主屏、遮挡、屏外和输入守卫保持不变')) {
        Check ($guide.Contains($term)) "缺少单屏选屏核对或证据边界说明：$term"
    }
    $cases.Add([pscustomobject]@{ name = 'documented-enumerated-screen-request'; passed = $true })
    foreach ($term in @('-DualScreen', 'tools/test-dual-screen.ps1', 'overlapMs', 'tools/test-probe-dispatch.ps1',
        'probe-secondary.json', 'probe-dispatch-secondary', 'tools/test-probe-order.ps1', '两次', '副屏可接收', '已分配副屏',
        '未发执行许可', '相同副屏请求合并执行', '-Before', '-SplitFirst', '副屏继续接单', 'excludingInitialQueueMs') + $foregroundSections + $renderSections) {
        Check ($guide.Contains($term)) "缺少双屏检查用法或回执说明：$term"
    }
    $verificationRules = [IO.File]::ReadAllText((Join-Path $root 'docs/rules/验证与交付.md'))
    Check ($verificationRules.Contains('双屏') -and $verificationRules.Contains('副屏')) '验证与交付须写明双屏和副屏证据范围。'
    $cases.Add([pscustomobject]@{ name = 'documented-dual-screen-commands'; passed = $true })
    foreach ($term in @('-WaitSeconds 0', '-NoCoalesce', 'buildSha256', 'queueWaitMs', 'executionMs', 'sharedCount', 'busyRetries', 'firstBusyPid', 'tools/test-probe-queue.ps1')) {
        Check ($guide.Contains($term)) "缺少探针排队用法或回执说明：$term"
    }
    Check ($guide.Contains('-Section moviepilot-subscription-detail -Strict -CopyScreenshots')) '手册须包含订阅详情独立实屏检查命令。'
    $examples = @([regex]::Matches($guide, 'probe-gate\.ps1 -Mode analyze -ReportDirectory (\S+) -Section library -Baseline (\S+)'))
    Check ($examples.Count -eq 2 -and $examples[0].Groups[1].Value -ne $examples[1].Groups[1].Value -and
        $examples[0].Groups[2].Value -eq $examples[1].Groups[2].Value) '手册的两次运行须使用独立归档和同一基线文件。'
    $verificationGuide = [IO.File]::ReadAllText((Join-Path $root 'docs/guides/verification/README.md'))
    foreach ($doc in @($guide, $verificationRules, $verificationGuide)) {
        Check ($doc.Contains('自动双屏') -and $doc.Contains('-SingleScreen')) '开发手册、规则和验证指南须说明自动分配和主屏取证入口。'
    }
    $danmakuVerification = [IO.File]::ReadAllText((Join-Path $root 'docs/guides/danmaku/references/verification.md'))
    Check ($verificationGuide.Contains('--probe-shell inspect --screen=-2') -and
        $danmakuVerification.Contains('--probe-shell --probe-section settings,playback --screen=-2')) '指南中的实屏取证命令须显式按 Windows 主屏标记选屏。'
    $cases.Add([pscustomobject]@{ name = 'documented-probe-commands'; passed = $true })
    $policy = [IO.File]::ReadAllText((Join-Path $root 'CLAUDE.md'))
    foreach ($doc in @($policy, $verificationRules, $guide, $verificationGuide, $danmakuVerification)) {
        Check ($doc.Contains('Momoka-Probe') -and $doc.Contains('禁止回退主机')) '项目入口、验收规则和指南须标明指定客机及无法连接时的处理。'
    }
    foreach ($term in @('probe-vm-host.ps1', 'run-probes.ps1 -LibraryOnly', 'launch.ps1 -Test', '基本会话',
        '不会自动重编', '拒绝 `-DualScreen` 和非零 `-Screen`', 'artifacts/probes/vm-<id>', 'jobs\<id>\run.log',
        '-OnGuest', '-OnHost', '默认在本机', 'Hyper-V 管理员', '启动前复查', '客机桌面自动登录', '9 号入口关闭', 'tools/test-probe-vm.ps1',
        'Momoka 虚拟机探针', 'probe-vm-launcher.cs', 'MomokaProbeVM\launcher', 'archiveMoveRetries')) {
        Check ($guide.Contains($term)) "缺少虚拟机部署、运行或排障说明：$term"
    }
    Check ($verificationRules.Contains('匿名离线') -and $verificationRules.Contains('--probe-shell') -and
        $verificationRules.Contains('检查台') -and $verificationRules.Contains('-Mode analyze') -and
        $verificationRules.Contains('-Mode selftest') -and $verificationRules.Contains('默认在本机') -and
        $verificationRules.Contains('-OnHost')) '须区分本机默认、客机界面操作与本机报告处理。'
    $cases.Add([pscustomobject]@{ name = 'documented-probe-vm'; passed = $true })
    [IO.File]::WriteAllText((Join-Path $batch 'results.json'), ($cases.ToArray() | ConvertTo-Json) + "`n", $utf8)
    # 所有断言及报告写入成功才清理，异常时保留本轮现场。
    Remove-RegressionFixture $batch $testRoot
    $remaining = @(Get-ChildItem -LiteralPath $batch -Force)
    Check ($remaining.Count -eq 1 -and $remaining[0].Name -eq 'results.json' -and -not $remaining[0].PSIsContainer) '成功后应只保留 results.json，请用 Remove-RegressionFixture 收回本轮模拟目录。'
    Write-Output "通过 probe-gate 自测（$($cases.Count) 个路径）。证据 $batch"
    exit 0
}

try {
    if ($DualScreen -and $SingleScreen) { throw '-DualScreen 和 -SingleScreen 不能一起使用。' }
    if ($DualScreen -and ($Mode -ne 'run' -or $Screen -ne 0 -or $Baseline -or $UpdateBaseline)) {
        throw '双屏仅用于默认选屏的独立开发检查，不支持单屏归档重判或基线。'
    }
    if ($OnGuest -and $OnHost) { throw '-OnGuest 和 -OnHost 不能一起使用。' }
    if (($OnGuest -or $OnHost) -and $Mode -ne 'run') { throw '-OnGuest 和 -OnHost 只用于探针运行。' }
    if ($Mode -eq 'run') {
        # 客机内直接本地执行；主机默认沿用本机桌面，用户正在使用时改派客机，客机不可用就停止。
        $inGuest = Test-ProbeVmGuest
        $useGuest = -not $inGuest -and (Test-ProbeVmRequested $PSBoundParameters)
        if (-not $useGuest) {
            $plan = New-ProbeRunPlan $PSBoundParameters
            try { $run = Invoke-Run $plan (-not $inGuest -and -not $OnHost) }
            catch {
                if ($_.Exception.Message -cne 'probe-desktop-active') { throw }
                # 排队期间用户回到电脑前。先释放队列，再派发原始请求。
                $useGuest = $true
            }
        }
        if ($useGuest) {
            try {
                $code = Invoke-ProbeVm $PSBoundParameters
            } catch {
                Write-Error "客机运行未完成，未在本机运行。$($_.Exception.Message)" -ErrorAction Continue
                exit 2
            }
            exit $code
        }
        if ($plan.Secondary.Count) { $code = Write-DualScreenResult $run $plan; exit $code }
        $selected = $plan.Primary
        if ($run['Side']) { $code = Write-ProbeSecondary $run $selected; exit $code }
        $label = if ($Profile) { $Profile } else { ($selected -join '-') }
        $code = Invoke-RunAnalysis $run $label $selected
        exit $code
    }
    if ($Mode -eq 'analyze') {
        if (-not $ReportDirectory) { throw '-Mode analyze 需要 -ReportDirectory。' }
        $selected = @(Resolve-Selection $PSBoundParameters)
        $directory = [IO.Path]::GetFullPath($ReportDirectory)
        $evidence = Read-ProbeEvidence $directory $selected -Replay
        $label = if ($Profile) { $Profile } else { ($selected -join '-') }
        $code = Invoke-Analysis $evidence $label $evidence.OriginalRun
        exit $code
    }
} catch {
    Write-Error $_.Exception.Message -ErrorAction Continue
    exit 2
}
