[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$Dotnet = (Join-Path $HOME '.dotnet\dotnet.exe'),
    [string]$Packages = (Join-Path $HOME '.nuget\packages')
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$area = Join-Path $root 'artifacts\r046-caller'
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $area ('extractor-' + (Get-Date -Format 'yyyyMMdd-HHmmss-ffff')) }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $output.StartsWith($area + '\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $output)) {
    throw '反例必须写到本树的新目录，不覆盖产品或历史失败。'
}
$null = New-Item -ItemType Directory -Path $output
$utf8 = [Text.UTF8Encoding]::new($false)
$caller = Join-Path $PSScriptRoot 'Run-Caller.ps1'
# Run-Caller 先核 SDK 策略、离线还原并零警告构建当前源再实跑；反例取这次构建记下的完整语法跨度。
& $caller -OutputDirectory (Join-Path $output 'current-before') -Dotnet $Dotnet -Packages $Packages
$dotnet = $Dotnet
$project = Join-Path $PSScriptRoot 'Momoka.NaturalContinuationCallerTests.csproj'
$sources = @((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Sources.json') -Raw | ConvertFrom-Json).sources)
$transportPath = 'src/Momoka.Shell/ViewModels/PlayerViewModel.Transport.cs'
$transport = [IO.File]::ReadAllText((Join-Path $root $transportPath), $utf8)
$factsPath = Join-Path $PSScriptRoot 'obj\Release\net10.0\R046\SourceFacts.json'
if (-not (Test-Path -LiteralPath $factsPath)) { throw '当前 Release 构建没有留下来源事实。' }
$facts = Get-Content -LiteralPath $factsPath -Raw | ConvertFrom-Json
$start = @($facts.members | Where-Object name -EQ 'StartPlaybackAsync')
$next = @($facts.members | Where-Object name -EQ 'NextEpisodeToAutoPlay')
if ($start.Count -ne 1 -or $next.Count -ne 1) { throw '来源清单方法不唯一。' }
$startNode = $transport.Substring($start[0].offset, $start[0].length)
$nextNode = $transport.Substring($next[0].offset, $next[0].length)
$namespaceLine = 'namespace Momoka.Shell.ViewModels;'
$unrelated = "`n// anonymous unrelated edit: comment only, no extracted member changes`n"
$cases = @(
    @{ name = 'missing-start'; expected = 'MEMBER_MISSING_OR_AMBIGUOUS StartPlaybackAsync'; text = $transport.Replace('private async Task StartPlaybackAsync(', 'private async Task MissingCallerAsync(') },
    @{ name = 'missing-episode-step'; expected = 'MEMBER_MISSING_OR_AMBIGUOUS StepEpisodeAsync'; text = $transport.Replace('private async Task StepEpisodeAsync(', 'private async Task MissingEpisodeStepAsync(') },
    @{ name = 'missing-episode-cancel'; expected = 'MEMBER_MISSING_OR_AMBIGUOUS CancelEpisodeLookup'; text = $transport.Replace('private void CancelEpisodeLookup(', 'private void MissingEpisodeCancel(') },
    @{ name = 'duplicate-start'; expected = 'MEMBER_MISSING_OR_AMBIGUOUS StartPlaybackAsync count=2'; text = $transport.Insert($transport.LastIndexOf("`n}"), $startNode) },
    @{ name = 'duplicate-next'; expected = 'MEMBER_MISSING_OR_AMBIGUOUS NextEpisodeToAutoPlay count=2'; text = $transport.Insert($transport.LastIndexOf("`n}"), $nextNode) },
    @{ name = 'invalid-syntax'; expected = 'SOURCE_SYNTAX_INVALID'; text = $transport + "`nnamespace {`n" },
    @{ name = 'wrong-namespace'; expected = 'WRONG_NAMESPACE'; text = $transport.Replace('namespace Momoka.Shell.ViewModels;', 'namespace Momoka.R046Wrong;') },
    @{ name = 'missing-await-using'; expected = 'CONTINUATION_AWAIT_USING_MISSING_OR_AMBIGUOUS'; text = $transport.Replace('await using var continuation = result.Continuation;', 'var continuation = result.Continuation;') },
    @{ name = 'unrelated-edit'; expected = 'BUILD_SUCCEEDS'; text = $transport.Replace($namespaceLine, $namespaceLine + $unrelated) }
)
$envNames = @('DOTNET_CLI_HOME', 'TEMP', 'TMP', 'NUGET_PACKAGES', 'NUGET_HTTP_CACHE_PATH', 'DOTNET_GENERATE_ASPNET_CERTIFICATE',
    'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_NOLOGO', 'DOTNET_SKIP_FIRST_TIME_EXPERIENCE', 'DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE', 'MSBUILDDISABLENODEREUSE', 'Configuration')
$saved = @{}
foreach ($name in $envNames) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$results = [Collections.Generic.List[object]]::new()
try {
    $env:DOTNET_CLI_HOME = Join-Path $area 'cli-home'
    $env:TEMP = Join-Path $area 'temp'
    $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = Join-Path $area 'packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $area 'nuget-http'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:Configuration = 'Release'
    $flags = @('-c', 'Release', '--no-restore', '-m:1', '-p:BuildInParallel=false', '-p:UseSharedCompilation=false', '-p:MSBuildNodeReuse=false', '-p:NuGetAudit=false')
    foreach ($case in $cases) {
        $caseRoot = Join-Path $output $case.name
        $inputs = Join-Path $caseRoot 'readonly-input'
        $null = New-Item -ItemType Directory -Path $inputs
        foreach ($source in $sources) {
            $destination = Join-Path $inputs $source
            $parent = Split-Path -Parent $destination
            if (-not (Test-Path -LiteralPath $parent)) { $null = New-Item -ItemType Directory -Path $parent }
            if ($source -eq $transportPath) { [IO.File]::WriteAllText($destination, $case.text, $utf8) }
            else { Copy-Item -LiteralPath (Join-Path $root $source) -Destination $destination }
            (Get-Item -LiteralPath $destination).IsReadOnly = $true
        }
        $log = Join-Path $caseRoot 'build.log'
        & $dotnet build $project @flags "-p:R046SourceRoot=$inputs" 2>&1 | Tee-Object -FilePath $log
        $code = $LASTEXITCODE
        $content = Get-Content -LiteralPath $log -Raw
        if ($case.expected -eq 'BUILD_SUCCEEDS') {
            # 只在命名空间行后加一行注释：整文件 hash 和成员偏移都变了，提取出的方法必须逐字不变。
            $built = Get-Content -LiteralPath $factsPath -Raw | ConvertFrom-Json
            $edited = @($built.sources | Where-Object path -EQ $transportPath)
            $member = @($built.members | Where-Object name -EQ 'StartPlaybackAsync')
            $inputHash = (Get-FileHash -LiteralPath (Join-Path $inputs $transportPath) -Algorithm SHA256).Hash.ToLowerInvariant()
            $extracted = $code -eq 0 -and -not $content.Contains('R046 ') -and $edited.Count -eq 1 -and $edited[0].sha256 -eq $inputHash -and
                $member.Count -eq 1 -and $member[0].sha256 -eq $start[0].sha256 -and $member[0].offset -eq ($start[0].offset + $unrelated.Length)
            # 这份产物来自改过的输入而不是当前树：运行时来源核对必须拒绝它，一个用例也不跑。
            $staleCode = $null
            $staleRejected = $false
            if ($extracted) {
                $staleRun = Join-Path $caseRoot 'stale-run'
                # 被拒时程序向 stderr 报错；Windows PowerShell 在 Stop 模式下会把它包成终止错误，成败只看退出码与报告。
                $savedEa = $ErrorActionPreference
                $ErrorActionPreference = 'Continue'
                try { & $dotnet run --project $project -c Release --no-build --no-restore -- $root $staleRun *> (Join-Path $caseRoot 'stale-run.log') }
                finally { $ErrorActionPreference = $savedEa }
                $staleCode = $LASTEXITCODE
                $fatal = Join-Path $staleRun 'fatal.txt'
                $staleRejected = $staleCode -eq 2 -and (Test-Path -LiteralPath $fatal) -and -not (Test-Path -LiteralPath (Join-Path $staleRun 'results.json')) -and
                    [IO.File]::ReadAllText($fatal, $utf8).Contains('current source hash ' + $transportPath)
            }
            $matched = $extracted -and $staleRejected
            $results.Add([ordered]@{ case = $case.name; exit = $code; expected = $case.expected; matched = $matched; staleRunExit = $staleCode; readonlyInput = $inputs })
            if (-not $matched) { throw "无关改动未按预期放行，或这份产物未被运行时来源核对拒绝：构建退出 $code，运行退出 $staleCode" }
            continue
        }
        $matched = $content.Contains($case.expected)
        $results.Add([ordered]@{ case = $case.name; exit = $code; expected = $case.expected; matched = $matched; readonlyInput = $inputs })
        if ($code -ne 1 -or -not $matched) { throw "反例未按预期拒绝：$($case.name)，退出 $code" }
    }
    # Rejected before any source read. Do not inspect another worktree or user filesystem.
    $log = Join-Path $output 'foreign-root.log'
    $foreign = [IO.Path]::GetPathRoot($root)
    & $dotnet build $project @flags "-p:R046SourceRoot=$foreign" 2>&1 | Tee-Object -FilePath $log
    $code = $LASTEXITCODE
    $matched = (Get-Content -LiteralPath $log -Raw).Contains('FOREIGN_WORKTREE_INPUT_OR_OUTPUT')
    $results.Add([ordered]@{ case = 'foreign-root'; exit = $code; expected = 'FOREIGN_WORKTREE_INPUT_OR_OUTPUT'; matched = $matched; sourceRead = $false })
    if ($code -ne 1 -or -not $matched) { throw '外树入口未 fail closed。' }
    # The final failed build invalidates no-build eligibility. Rebuild the untouched current source,
    # then run the actual caller; this is never a run of stale output after failed extraction.
    & $caller -OutputDirectory (Join-Path $output 'current-reverified') -Dotnet $Dotnet -Packages $Packages
    $rejected = @($results | Where-Object { $_.expected -ne 'BUILD_SUCCEEDS' }).Count
    Write-Output "提取器反例通过：$rejected 个预期退出 1，1 个无关改动预期构建成功；之后当前源重新零警告错误构建并实际回归。"
} finally {
    [IO.File]::WriteAllText((Join-Path $output 'counterexamples.json'), (($results | ConvertTo-Json -Depth 6).Replace("`r`n", "`n") + "`n"), $utf8)
    foreach ($name in $envNames) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
