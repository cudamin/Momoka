[CmdletBinding()]
param(
    [switch]$List,
    [string[]]$Suite,
    [string[]]$ExcludeSuite,
    [switch]$All,
    [switch]$IncludeExternal,
    [string]$ExternalNode,
    [string]$ExternalNodeModules,
    [string]$ExternalBrowser,
    [string]$Dotnet = (Join-Path $HOME '.dotnet/dotnet.exe'),
    [string]$Packages = (Join-Path $HOME '.nuget/packages'),
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'regression-output.ps1')
$utf8 = [Text.UTF8Encoding]::new($false)

# dotnet 按 UTF-8 写控制台，而 Windows PowerShell 5.1 默认按当前代码页（本机 936）解码：
# 构建摘要里的「0 个警告」会先变成乱码，Build-Current 的文字判断便永远不匹配。统一按 UTF-8 解码。
$previousOutputEncoding = [Console]::OutputEncoding
[Console]::OutputEncoding = $utf8

# 空仓库（离线夹具）没有 HEAD。返回空串，而不是让 git 的 fatal 在 Stop 模式下变成终止错误。
function Get-TreeHead([string]$Tree) {
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $value = @(& git -C $Tree rev-parse HEAD 2>$null) | Select-Object -First 1
        if ($null -eq $value) { return '' }
        return ([string]$value).Trim()
    } finally {
        $ErrorActionPreference = $saved
    }
}

function Resolve-TreePath([string]$Relative) {
    if ([IO.Path]::IsPathRooted($Relative)) { throw "清单路径必须相对工作树：$Relative" }
    $path = [IO.Path]::GetFullPath((Join-Path $root $Relative))
    if (-not $path.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "清单路径越过工作树：$Relative"
    }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "清单文件不存在：$Relative" }
    return $path
}

function Expand-Arguments($Entry, [string]$Evidence) {
    foreach ($argument in @($Entry.arguments)) {
        $value = ([string]$argument).Replace('{root}', $root).Replace('{shell}', $shell)
        $value = $value.Replace('{output}', $Evidence).Replace('{dotnet}', $dotnetPath).Replace('{packages}', $packagesPath)
        if ($value -match '\{[^}]+\}') { throw "未知清单参数：$argument" }
        $value
    }
}

function Clear-PassedFixtures([string]$SuiteId, [string]$Batch) {
    # 只选取匿名数据，保留报告、测量值、探针回执和独立运行的所有输出。
    switch ($SuiteId) {
        'Momoka.AtomicFileWriteTests' {
            # DevicePrefix 的两个设备路径样本为避免 MAX_PATH 限制，放在批次根下。
            foreach ($name in 'anonymous-fixtures', 'd', 'n') {
                Remove-RegressionFixture $Batch (Join-Path $Batch $name)
            }
        }
        'Momoka.SettingsPersistenceTests' { Remove-RegressionFixture $Batch (Join-Path $Batch 'fixtures') }
        'Momoka.DanmakuPerformanceTests' {
            $dynamic = Join-Path $Batch 'dynamic'
            Assert-RegressionDirectory $dynamic
            if (-not [IO.Directory]::Exists($dynamic)) { return }
            foreach ($path in [IO.Directory]::GetDirectories($dynamic)) {
                if ([IO.Path]::GetFileName($path) -cmatch '^(?:cache-|credential-cache-|manual-match-|metadata-)?[0-9a-f]{32}$') {
                    Remove-RegressionFixture $Batch $path
                }
            }
        }
    }
}

function Invoke-Logged([string]$Executable, [string[]]$Arguments, [string]$Log) {
    # Each argument is passed as its own value. Never evaluate a manifest string as shell code.
    # Windows PowerShell turns redirected native stderr into an ErrorRecord. Expected diagnostics
    # must stay in the log without interrupting the child before its real exit code is observed.
    $savedPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $global:LASTEXITCODE = $null
        & $Executable @Arguments *> $Log
        $code = $global:LASTEXITCODE
    } finally { $ErrorActionPreference = $savedPreference }
    Get-Content -LiteralPath $Log -Tail 8 | ForEach-Object { Write-Host $_ }
    if ($null -eq $code) { throw "未取得进程退出码；日志 $Log" }
    if ($code -ne 0) { throw "退出码 $code；日志 $Log" }
}

function Build-Current([string]$Project, [string]$Evidence, [string]$Prefix, [string[]]$Properties = @()) {
    Invoke-Logged $dotnetPath (@('restore', $Project, '--source', $packagesPath, '--disable-parallel',
        '-p:NuGetAudit=false') + $buildFlags + $Properties) (Join-Path $Evidence "$Prefix-restore.log")
    Invoke-Logged $dotnetPath (@('build', $Project, '-c', 'Release', '--no-restore') + $buildFlags + $Properties) (Join-Path $Evidence "$Prefix-build.log")
    $buildLog = Get-Content -LiteralPath (Join-Path $Evidence "$Prefix-build.log") -Raw
    if ($buildLog -notmatch '(?m)^\s*0 (个警告|Warning\(s\))\s*$' -or $buildLog -notmatch '(?m)^\s*0 (个错误|Error\(s\))\s*$') {
        throw "当前 Release 构建未确认零警告零错误；不运行旧产物。日志：$Prefix-build.log"
    }
}

function Read-CaseSummaries([string]$Log) {
    $value = Get-Content -LiteralPath $Log -Raw
    $patterns = @(
        '共\s*(?<total>\d+)\s*项[，,]\s*通过\s*(?<passed>\d+)[，,]\s*失败\s*(?<failed>\d+)[，,]\s*跳过\s*(?<skipped>\d+)',
        'TOTAL\s+(?<total>\d+);\s*PASS\s+(?<passed>\d+);\s*FAIL\s+(?<failed>\d+);\s*SKIP\s+(?<skipped>\d+)',
        '(?<passed>\d+) passed,\s*(?<failed>\d+) failed,\s*(?<skipped>\d+) skipped'
    )
    foreach ($match in [regex]::Matches($value, ($patterns -join '|'))) {
        $passed = [int]$match.Groups['passed'].Value
        $failed = [int]$match.Groups['failed'].Value
        $skipped = [int]$match.Groups['skipped'].Value
        $total = if ($match.Groups['total'].Success) { [int]$match.Groups['total'].Value }
            else { [long]$passed + $failed + $skipped }
        [ordered]@{ passed = $passed; failed = $failed; skipped = $skipped; total = $total }
    }
    foreach ($atomic in [regex]::Matches($value, '(?s)\{\s*"complete"\s*:\s*true,.*?"finishedAt"\s*:\s*"[^"]+"\s*\}')) {
        $summary = $atomic.Value | ConvertFrom-Json
        foreach ($field in @('productPassed', 'productFailed', 'productRequired', 'productNotExecuted',
            'controlsPassed', 'controlsFailed', 'controlsRequired', 'controlsNotExecuted', 'skipped')) {
            $count = $summary.PSObject.Properties[$field].Value
            if (($count -isnot [int] -and $count -isnot [long]) -or $count -lt 0 -or $count -gt [int]::MaxValue) {
                throw "原子写入专项汇总的 $field 不是有效用例计数。"
            }
        }
        [ordered]@{
            passed = $summary.productPassed
            failed = [long]$summary.productFailed + $summary.controlsFailed
            skipped = [long]$summary.skipped + $summary.productNotExecuted + $summary.controlsNotExecuted
            total = [long]$summary.productRequired + $summary.controlsRequired
            controlsPassed = $summary.controlsPassed
        }
    }
}

function Get-CaseCountError($Counts) {
    $controlCount = if ($Counts.Contains('controlsPassed')) { $Counts.controlsPassed } else { 0 }
    if ($Counts.total -ne ([long]$Counts.passed + $Counts.failed + $Counts.skipped + $controlCount)) {
        return '用例计数与总数不符。'
    }
    if ($Counts.failed -gt 0 -or $Counts.skipped -gt 0) {
        return '用例含失败或跳过，不能算该专项全通过。'
    }
    if ($Counts.passed -le 0) { return '没有执行用例。' }
}

try {
    # -File 调用时 "A,B" 是一个字符串；按逗号拆开后 -Suite A,B 才是真正的两个专项。
    if ($Suite) { $Suite = @($Suite | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
    if ($ExcludeSuite) { $ExcludeSuite = @($ExcludeSuite | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
    if (($All -and $Suite) -or ($List -and ($All -or $Suite))) { throw '-List、-Suite 和 -All 不能混用。' }
    if ($ExcludeSuite -and -not $All -and -not $Suite) { throw '-ExcludeSuite 需要与 -Suite 或 -All 一起使用。' }
    if ($List -and $ExcludeSuite) { throw '-List 不能与 -ExcludeSuite 混用。' }
    $gitRoot = (& git -C $root rev-parse --show-toplevel).Trim()
    if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath($gitRoot) -ne $root) { throw '只能运行所属 Git 工作树的脚本。' }
    $manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'regression-suites.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.schemaVersion -ne 1) { throw '不支持的专项清单版本。' }
    $entries = @($manifest.suites)
    $ids = @{}
    foreach ($entry in $entries) {
        if ($entry.id -notmatch '^Momoka\.[A-Za-z0-9.]+$' -or $ids.ContainsKey($entry.id)) { throw "专项名称无效或重复：$($entry.id)" }
        $ids[$entry.id] = $entry
        if ($entry.project -ne "tests/$($entry.id)/$($entry.id).csproj") { throw "专项项目路径不匹配：$($entry.id)" }
        $null = Resolve-TreePath $entry.project
        $null = Resolve-TreePath $entry.readme
        if ($entry.mode -notin @('dotnet', 'wrapper', 'external')) { throw "未知执行方式：$($entry.id)" }
        if ($entry.mode -in @('wrapper', 'external')) { $null = Resolve-TreePath $entry.wrapper }
        if ([string]::IsNullOrWhiteSpace($entry.notes)) { throw "专项缺少范围说明：$($entry.id)" }
        foreach ($argument in @($entry.arguments)) {
            if ([string]$argument -match '\{(?!root\}|shell\}|output\}|dotnet\}|packages\})[^}]+\}') {
                throw "未知清单参数：$argument"
            }
        }
    }
    $projects = @(Get-ChildItem -LiteralPath (Join-Path $root 'tests') -Directory | ForEach-Object {
        Get-ChildItem -LiteralPath $_.FullName -Filter '*.csproj' -File | ForEach-Object { $_.BaseName }
    })
    if (@(Compare-Object @($ids.Keys | Sort-Object) @($projects | Sort-Object)).Count -ne 0) {
        throw '清单与当前顶层测试项目不一致；请登记新增专项或复核退役，不能静默漏跑。'
    }
    $shellProject = Resolve-TreePath $manifest.shellProject
    $shell = [IO.Path]::GetFullPath((Join-Path $root $manifest.shellAssembly))
    if (-not $All -and -not $Suite) {
        $entries | Select-Object id, mode, requiresShell, notes | Format-Table -AutoSize -Wrap
        Write-Output "共 $($entries.Count) 个专项。默认只列清单；使用 -Suite 精确名称或 -All 显式执行。"
        exit 0
    }
    # Validate the entire requested selection before creating output, restoring or building anything.
    if ($Suite) {
        foreach ($name in $Suite) { if (-not $ids.ContainsKey($name)) { throw "未登记的专项：$name" } }
        $selected = @($Suite | ForEach-Object { $ids[$_].id } | Select-Object -Unique | ForEach-Object { $ids[$_] })
    } else { $selected = $entries }
    $excluded = @()
    if ($ExcludeSuite) {
        foreach ($name in $ExcludeSuite) { if (-not $ids.ContainsKey($name)) { throw "未登记的排除专项：$name" } }
        $excluded = @($ExcludeSuite | Select-Object -Unique)
        $selected = @($selected | Where-Object { $excluded -notcontains $_.id })
        if (-not $selected.Count) { throw '排除后没有可运行的专项；至少保留一套。' }
    }
    $dotnetPath = (Resolve-Path -LiteralPath $Dotnet).Path
    $packagesPath = (Resolve-Path -LiteralPath $Packages).Path
    if (-not (Test-Path -LiteralPath $dotnetPath -PathType Leaf) -or -not (Test-Path -LiteralPath $packagesPath -PathType Container)) {
        throw 'SDK 必须是文件，本机包缓存必须是目录。'
    }
    if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root ('artifacts/regressions/' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff') + '-' + [guid]::NewGuid().ToString('N')) }
    $output = New-RegressionOutput $root $OutputDirectory
    # 2026-11-15：改为默认并行与共享编译（全方案重编实测 7 分 22 秒 → 2 分 33 秒）。
    $buildFlags = @()
    $hostExe = (Get-Process -Id $PID).Path
    $results = [Collections.Generic.List[object]]::new()
    $savedEnvironment = @{}
    $environment = @{ DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; DOTNET_CLI_TELEMETRY_OPTOUT = '1';
        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'; NUGET_CERT_REVOCATION_MODE = 'offline';
        RestoreSources = $packagesPath }
    foreach ($name in $environment.Keys) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    Push-Location -LiteralPath $root
    try {
        # Match global.json's rollForward policy rather than an exact patch string: latestMinor may
        # resolve to a newer installed 10.x SDK, and that is not a reason to refuse the suites.
        $sdk = (& $dotnetPath --version).Trim()
        if ($LASTEXITCODE -ne 0) { throw '读取 SDK 版本失败。' }
        $sdkSpec = (Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk
        $expectedSdk = [version]'0.0'
        $actualSdk = [version]'0.0'
        if (-not [version]::TryParse([string]$sdkSpec.version, [ref]$expectedSdk)) { throw "global.json 的 SDK 版本无效：$($sdkSpec.version)" }
        if (-not [version]::TryParse($sdk, [ref]$actualSdk)) { throw "无法解析 SDK 版本：$sdk" }
        $rollForward = if ($sdkSpec.PSObject.Properties.Name -contains 'rollForward') { [string]$sdkSpec.rollForward } else { '' }
        $withinPolicy = $actualSdk.Major -eq $expectedSdk.Major -and
            ($actualSdk.Minor -gt $expectedSdk.Minor -or
                ($actualSdk.Minor -eq $expectedSdk.Minor -and $actualSdk.Build -ge $expectedSdk.Build))
        if (-not $withinPolicy) {
            throw "SDK 为 $sdk，不符合 global.json 固定版本 $($sdkSpec.version)（rollForward=$rollForward）。"
        }
        # External entries are not part of the offline green path. A selection that explicitly asks
        # for one still fails when its prerequisites were not supplied; -All just records them as
        # deferred so the offline summary can be green without pretending the DOM suite ran.
        $externalEntries = @($selected | Where-Object { $_.mode -eq 'external' })
        $requiredExternalDeferred = $false
        if ($IncludeExternal -and $externalEntries.Count -gt 0) {
            foreach ($path in @($ExternalNode, $ExternalNodeModules, $ExternalBrowser)) {
                if ([string]::IsNullOrWhiteSpace($path)) { throw '运行外部专项需要同时提供 -ExternalNode、-ExternalNodeModules 和 -ExternalBrowser。' }
            }
            if (-not (Test-Path -LiteralPath $ExternalNode -PathType Leaf)) { throw "外部 Node 不存在：$ExternalNode" }
            if (-not (Test-Path -LiteralPath $ExternalNodeModules -PathType Container)) { throw "外部 NodeModules 目录不存在：$ExternalNodeModules" }
            if (-not (Test-Path -LiteralPath $ExternalBrowser -PathType Leaf)) { throw "外部浏览器不存在：$ExternalBrowser" }
        }
        $shellBuilt = $false
        foreach ($entry in $selected) {
            $evidence = New-RegressionOutput $root (Join-Path $output $entry.id)
            $result = [ordered]@{ suite = $entry.id; status = 'failed'; phase = 'preflight'; counts = $null;
                notes = $entry.notes; evidence = $evidence; error = $null }
            $runLog = Join-Path $evidence 'run.log'
            try {
                Write-Host "正在执行 $($entry.id)"
                if ($entry.mode -eq 'external' -and -not $IncludeExternal) {
                    $result.status = 'deferred'
                    $result.error = "$($entry.notes) 外部前置未提供；本次离线汇总不计为通过。"
                    if (-not $All) { $requiredExternalDeferred = $true }
                    continue
                }
                $batch = $evidence
                if ($entry.id -eq 'Momoka.AtomicFileWriteTests') {
                    # 专项只接受它自己在项目 outputs 下创建的新目录。
                    $batch = Join-Path $root ('tests/Momoka.AtomicFileWriteTests/outputs/run-' + [guid]::NewGuid().ToString('N'))
                    Assert-RegressionDirectory $batch
                    if (Test-Path -LiteralPath $batch) { throw '原子写入专项输出已存在。' }
                    $result['atomicOutput'] = $batch
                }
                $runArguments = @(Expand-Arguments $entry $batch)
                if ($entry.mode -eq 'external') {
                    $result.phase = 'external'
                    Invoke-Logged $hostExe (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Resolve-TreePath $entry.wrapper),
                        '-Dotnet', $dotnetPath, '-Node', [IO.Path]::GetFullPath($ExternalNode),
                        '-NodeModules', [IO.Path]::GetFullPath($ExternalNodeModules),
                        '-Browser', [IO.Path]::GetFullPath($ExternalBrowser),
                        '-OutputRoot', (Join-Path $evidence 'external')) + $runArguments) $runLog
                } elseif ($entry.mode -eq 'wrapper') {
                    $result.phase = 'wrapper'
                    Invoke-Logged $hostExe (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Resolve-TreePath $entry.wrapper)) + $runArguments) $runLog
                } else {
                    if ($entry.requiresShell -and -not $shellBuilt) {
                        $result.phase = 'shell-build'
                        # 清单里的 Shell 路径固定在 bin\x64：Platform 必须作为全局属性传下去，
                        # 否则引用的 Core 会按 AnyCPU 再编一次（PE 头与 PDB 路径都不同），
                        # 与按 x64 核对来源的夹具（R052）对不上。
                        Build-Current $shellProject $evidence 'shell' @('-p:Platform=x64')
                        if (-not (Test-Path -LiteralPath $shell -PathType Leaf)) { throw '当前构建未产生清单指定的 Shell DLL。' }
                        $shellBuilt = $true
                    }
                    $project = Resolve-TreePath $entry.project
                    $result.phase = 'build'
                    Build-Current $project $evidence 'suite'
                    $result.phase = 'run'
                    Invoke-Logged $dotnetPath (@('run', '--project', $project, '-c', 'Release', '--no-build', '--no-restore', '--') + $runArguments) $runLog
                }
                $result.status = 'passed'
            } catch {
                $result.error = $_.Exception.Message
                Write-Host "$($entry.id) 失败：$($result.error)"
            } finally {
                $caseSummaries = @()
                if (Test-Path -LiteralPath $runLog -PathType Leaf) {
                    try {
                        $caseSummaries = @(Read-CaseSummaries $runLog)
                        if ($caseSummaries.Count) { $result.counts = $caseSummaries[-1] }
                    } catch {
                        # Child exit failures retain their original diagnostic and log.
                        if ($result.status -eq 'passed') {
                            $result.status = 'incomplete'
                            $result.error = '用例汇总格式无效，详见运行日志。'
                        }
                    }
                }
                if ($result.status -eq 'passed') {
                    if (-not $caseSummaries.Count -and $entry.mode -eq 'dotnet') {
                        $result.status = 'incomplete'
                        $result.error = '缺少用例汇总。'
                    }
                    foreach ($caseSummary in $caseSummaries) {
                        $countError = Get-CaseCountError $caseSummary
                        if ($countError) {
                            $result.status = 'incomplete'
                            $result.counts = $caseSummary
                            $result.error = $countError
                            break
                        }
                    }
                }
                if ($result.status -eq 'passed') {
                    try { Clear-PassedFixtures $entry.id $batch }
                    catch {
                        $result.phase = 'cleanup'
                        $result.status = 'incomplete'
                        $result.error = "本轮临时目录清理失败，检查文件占用与路径：$($_.Exception.Message)"
                    }
                }
                $results.Add([pscustomobject]$result)
                $report = [ordered]@{ root = $root; head = (Get-TreeHead $root); sdk = $sdk;
                    manifestSha256 = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'regression-suites.json') -Algorithm SHA256).Hash;
                    includeExternal = [bool]$IncludeExternal;
                    deferredExternal = @($results | Where-Object { $_.status -eq 'deferred' } | ForEach-Object { $_.suite });
                    selected = @($selected | ForEach-Object { $_.id }); excluded = @($excluded); suites = @($results.ToArray()) }
                [IO.File]::WriteAllText((Join-Path $output 'summary.json'), ($report | ConvertTo-Json -Depth 8) + "`n", $utf8)
            }
        }
    } finally {
        Pop-Location
        foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
        [Console]::OutputEncoding = $previousOutputEncoding
    }
    $results | Select-Object suite, status, phase, error | Format-Table -AutoSize -Wrap
    $failedCount = @($results | Where-Object { $_.status -in @('failed', 'incomplete') }).Count
    $deferredCount = @($results | Where-Object { $_.status -eq 'deferred' }).Count
    if ($deferredCount -gt 0) {
        Write-Output "外部专项 deferred（$deferredCount 套）：本次离线汇总不算外部通过；用 -IncludeExternal 同时提供 -ExternalNode、-ExternalNodeModules、-ExternalBrowser 运行。"
    } elseif ($failedCount -eq 0) {
        Write-Output '本次选择的专项全部通过。'
    }
    if ($excluded.Count -gt 0) { Write-Output "本次显式排除（$($excluded.Count) 套）：$($excluded -join ', ')" }
    Write-Output "报告：$(Join-Path $output 'summary.json')。各套覆盖可能重叠，不合计用例数。"
    if ($failedCount -gt 0 -or $requiredExternalDeferred) { exit 1 }
    exit 0
} catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
