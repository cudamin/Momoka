# 精简发布构建（MomokaProbes=false）的运行时失败关闭回归。
# 实际启动精简件，传入探针/自检/取证开关，断言在迁移、单实例交接和开窗前以非零码退出，
# 且不创建 --self-check-data 目录或新的探针日志目录。同时核对精简件与默认构建的程序集元数据标记。
[CmdletBinding()]
param(
    [string]$DotnetPath,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $repo 'src\Momoka.Shell\Momoka.Shell.csproj'
$trimmedDir = Join-Path $repo 'src\Momoka.Shell\bin\noprobes\x64\Release\net10.0-windows10.0.19041.0\win-x64'
$trimmedExe = Join-Path $trimmedDir 'Momoka.exe'
$trimmedDll = Join-Path $trimmedDir 'Momoka.dll'
$probeDll = Join-Path $repo 'src\Momoka.Shell\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\Momoka.dll'

function Test-Marker([byte[]]$Bytes, [string]$Key, [string]$Value) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString($Bytes)
    $blob = [string][char]1 + [char]0 + [char]$Key.Length + $Key + [char]$Value.Length + $Value + [char]0 + [char]0
    return $text.Contains($blob)
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

if (-not $SkipBuild -and -not (Test-Path -LiteralPath $trimmedExe -PathType Leaf)) {
    $candidates = @(
        $DotnetPath,
        $env:DOTNET_HOST_PATH,
        (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'),
        (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique
    $dotnet = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $dotnet) { throw "找不到 dotnet，且精简件不存在：$trimmedExe" }
    Push-Location -LiteralPath $repo
    try {
        & $dotnet restore $project --configfile (Join-Path $repo 'nuget.config') -p:Configuration=Release -p:Platform=x64 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "精简件还原失败，退出码 $LASTEXITCODE。" }
        & $dotnet build $project -c Release -p:Platform=x64 -p:MomokaProbes=false --no-restore | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "精简件构建失败，退出码 $LASTEXITCODE。" }
    } finally { Pop-Location }
}
Assert-True (Test-Path -LiteralPath $trimmedExe -PathType Leaf) "精简件不存在：$trimmedExe"
Assert-True (Test-Path -LiteralPath $trimmedDll -PathType Leaf) "精简件程序集不存在：$trimmedDll"

$trimmedBytes = [IO.File]::ReadAllBytes($trimmedDll)
Assert-True (Test-Marker $trimmedBytes 'Momoka.Probes' '0') '精简件缺少 Momoka.Probes=0 标记。'
Assert-True (-not (Test-Marker $trimmedBytes 'Momoka.Probes' '1')) '精简件不得含 Momoka.Probes=1 标记。'
Assert-True (-not (Test-Marker $trimmedBytes 'Momoka.SelfCheckIsolation' '1')) '精简件不得含 Momoka.SelfCheckIsolation=1 标记。'
Assert-True (-not (Test-Marker $trimmedBytes 'Momoka.DualScreen' '1')) '精简件不得含 Momoka.DualScreen=1 标记。'
Assert-True (-not (Test-Marker $trimmedBytes 'Momoka.ProbeDispatch' '1')) '精简件不得提供副屏调度。'
if (Test-Path -LiteralPath $probeDll -PathType Leaf) {
    $probeBytes = [IO.File]::ReadAllBytes($probeDll)
    Assert-True (Test-Marker $probeBytes 'Momoka.Probes' '1') '默认构建缺少 Momoka.Probes=1 标记。'
    Assert-True (Test-Marker $probeBytes 'Momoka.DualScreen' '1') '默认构建缺少 Momoka.DualScreen=1 标记。'
    Assert-True (Test-Marker $probeBytes 'Momoka.ProbeDispatch' '1') '默认构建缺少副屏调度标记。'
    Assert-True (Test-Marker $probeBytes 'Momoka.SelfCheckIsolation' '1') '默认构建缺少 Momoka.SelfCheckIsolation=1 标记。'
}

$root = Join-Path $repo ('artifacts\probe-isolation-tests\' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$cases = [Collections.Generic.List[string]]::new()
$settingsProbeDir = Join-Path $root 'selfcheck-data'
$logRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Momoka\logs'
$beforeLogs = @()
if (Test-Path -LiteralPath $logRoot -PathType Container) {
    $beforeLogs = @(Get-ChildItem -LiteralPath $logRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
}

function Invoke-Rejection([string]$Name, [string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($trimmedExe)
    $start.UseShellExecute = $false
    if ($Name -eq 'dual-screen') { $start.EnvironmentVariables['MOMOKA_PROBE_SECONDARY'] = 'jellyfin-latest' }
    if ($Name -eq 'dispatch') { $start.EnvironmentVariables['MOMOKA_PROBE_DISPATCH'] = '1' }
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    # 无控制台的 WinExe 按系统代码页写入重定向的错误流，可能与当前 PowerShell 的 UTF-8 不同。
    $start.StandardErrorEncoding = [Text.Encoding]::GetEncoding(0)
    $start.WorkingDirectory = $trimmedDir
    $start.Arguments = (($Arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    }) -join ' ')
    $process = [Diagnostics.Process]::Start($start)
    try {
        # 先异步读流再等退出：同步 ReadToEnd() 会在进程挂死时永久阻塞，使 15 秒超时形同虚设。
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(15000)) {
            try { $process.Kill() } catch { }
            throw "$Name 未在 15 秒内退出。"
        }
        $stdout = $stdoutTask.Result
        $stderr = $stderrTask.Result
        $code = $process.ExitCode
    } finally { $process.Dispose() }
    $combined = $stdout + $stderr
    Assert-True ($code -ne 0) "$Name 未失败关闭（退出码 $code）：$combined"
    Assert-True ($combined -match '发布精简版') "$Name 未输出精简版拒绝原因：$combined"
    $script:cases.Add($Name)
}

try {
    Invoke-Rejection 'probe-shell' @('--probe-shell')
    Invoke-Rejection 'dual-screen' @('--probe-shell', '--probe-section', 'plex-state', '--screen=-2')
    Invoke-Rejection 'dispatch' @('--probe-shell', '--probe-section', 'accounts', '--screen=-2')
    Invoke-Rejection 'probe-shell-inspect-equals' @('--probe-shell=inspect')
    Invoke-Rejection 'self-check' @('--self-check')
    Invoke-Rejection 'self-check-data' @('--self-check', '--self-check-data', $settingsProbeDir)
    Invoke-Rejection 'probe-section' @('--probe-shell', '--probe-section', 'settings')
    Invoke-Rejection 'probe-subtitles' @('--probe-subtitles')
    Invoke-Rejection 'probe-smtc-slash' @('/probe-smtc')
    Invoke-Rejection 'show-library' @('--show-library')
    Invoke-Rejection 'show-settings-with-value' @('--show-settings', '关于')
    Invoke-Rejection 'theme' @('--theme', 'midnight')
    Invoke-Rejection 'play' @('--play')
    Invoke-Rejection 'dump-ui' @('--dump-ui')
    Invoke-Rejection 'navigation-timing' @('--navigation-timing')
    Assert-True (-not (Test-Path -LiteralPath $settingsProbeDir)) '--self-check-data 目录被创建，说明未在准备隔离目录前拒绝。'
    $afterLogs = @()
    if (Test-Path -LiteralPath $logRoot -PathType Container) {
        $afterLogs = @(Get-ChildItem -LiteralPath $logRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    }
    $newLogs = @($afterLogs | Where-Object { $beforeLogs -notcontains $_ })
    Assert-True ($newLogs.Count -eq 0) ('拒绝探针前创建了新的日志目录：' + ($newLogs -join '、'))
    Write-Output "精简件失败关闭回归：$($cases.Count) 项通过；未创建隔离目录或探针日志目录。"
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
