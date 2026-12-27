[CmdletBinding()]
param(
    [ValidateSet('Start', 'Doctor', 'Record', 'Cleanup')][string]$Action,
    [string]$Exe,
    [string]$Run,
    [ValidateRange(1, 480)][int]$Seconds = 15,
    [ValidateRange(1, 120)][int]$Fps = 30,
    [long]$WindowHandle = 0,
    [ValidateRange(1, 120)][int]$ReadyTimeoutSeconds = 30
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$script:MvkRepo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$script:MvkLogParent = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Momoka/logs'

function Assert-MvkChildPath([string]$Path, [string]$Parent) {
    $full = [IO.Path]::GetFullPath($Path)
    $boundary = [IO.Path]::GetFullPath($Parent).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($boundary, [StringComparison]::OrdinalIgnoreCase)) {
        throw '路径超出本次验证目录。'
    }
    $cursor = $full
    while ($cursor -and $cursor.Length -ge $boundary.TrimEnd('\', '/').Length) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw '验证目录不能经过重解析路径。'
            }
        }
        $cursor = Split-Path -Parent $cursor
    }
    return $full
}

function Get-MvkProcessIdentity([int]$ProcessId) {
    $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process) { return $null }
    $process.Refresh()
    [pscustomobject]@{
        ProcessId = $process.Id
        Exe = $process.Path
        StartedUtc = $process.StartTime.ToUniversalTime().ToString('o')
        MainWindowHandle = $process.MainWindowHandle.ToInt64().ToString()
    }
}

function Get-MvkRunningInstances {
    @(Get-CimInstance Win32_Process -Filter "Name = 'Momoka.exe'" | Select-Object ProcessId, ExecutablePath)
}

function Start-MvkOwnedProcess([string]$Path, [string]$EvidenceRoot) {
    # This is the real interactive target requested for verification, not a background helper.
    # Hidden suppresses the native host and makes the probe's visible-window checks fail.
    $process = Start-Process -FilePath $Path -ArgumentList @('--probe-shell', 'inspect', '--screen=-2') `
        -WorkingDirectory (Split-Path -Parent $Path) -WindowStyle Normal -PassThru `
        -RedirectStandardOutput (Join-Path $EvidenceRoot 'host.stdout.log') `
        -RedirectStandardError (Join-Path $EvidenceRoot 'host.stderr.log')
    [pscustomobject]@{
        ProcessId = $process.Id
        Exe = $Path
        StartedUtc = $process.StartTime.ToUniversalTime().ToString('o')
        MainWindowHandle = '0'
    }
}

function Stop-MvkOwnedProcess($Identity) {
    # Retain the process object, then recheck identity before terminating that object.
    $process = Get-Process -Id $Identity.ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process) { return }
    if ($process.Path -ine $Identity.Exe -or
        $process.StartTime.ToUniversalTime().ToString('o') -cne $Identity.StartedUtc) {
        throw 'PID 已被其他进程复用；未结束进程。'
    }
    Stop-Process -InputObject $process -ErrorAction Stop
    if (-not $process.WaitForExit(5000)) { throw '本次进程未在五秒内退出。' }
}

function Find-MvkProbeRoot($Session) {
    if (-not (Test-Path -LiteralPath $script:MvkLogParent)) { return $null }
    $pattern = '^shell-probe-\d{8}-\d{9}-' + [regex]::Escape([string]$Session.ProcessId) + '$'
    $earliest = [datetime]::Parse($Session.StartedUtc).ToUniversalTime().AddSeconds(-2)
    $matches = @(Get-ChildItem -LiteralPath $script:MvkLogParent -Directory |
        Where-Object { $_.Name -match $pattern -and $_.CreationTimeUtc -ge $earliest })
    if ($matches.Count -gt 1) { throw '该 PID 对应多个探针目录；拒绝猜测。' }
    if ($matches.Count -eq 1) { return (Assert-MvkChildPath $matches[0].FullName $script:MvkLogParent) }
    return $null
}

function Write-MvkSession($Session) {
    $json = $Session | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText((Join-Path $Session.EvidenceRoot 'session.json'), $json + "`n", [Text.UTF8Encoding]::new($false))
}

function Test-MvkInspectReady($Session, [string]$ProbeRoot) {
    if (-not $ProbeRoot) { return $false }
    $ready = Join-Path $ProbeRoot 'logs/shell-probe-ready.txt'
    return ((Test-Path -LiteralPath $ready -PathType Leaf) -and
        (Get-Content -LiteralPath $ready -Raw -Encoding UTF8).Trim() -ceq [string]$Session.ProcessId)
}

function Read-MvkSession([string]$RunPath) {
    if (-not $RunPath) { throw '-Run 必须指向本次证据目录或 session.json。' }
    $resolved = (Resolve-Path -LiteralPath $RunPath).Path
    if ((Get-Item -LiteralPath $resolved).PSIsContainer) { $resolved = Join-Path $resolved 'session.json' }
    $null = Assert-MvkChildPath $resolved (Join-Path $script:MvkRepo 'artifacts/verification')
    if ([IO.Path]::GetFileName($resolved) -cne 'session.json') { throw '回执必须是 session.json。' }
    $session = Get-Content -LiteralPath $resolved -Raw -Encoding UTF8 | ConvertFrom-Json
    # PowerShell 7 converts ISO timestamps to DateTime; Windows PowerShell preserves strings.
    if ($session.StartedUtc -is [datetime]) { $session.StartedUtc = $session.StartedUtc.ToUniversalTime().ToString('o') }
    if ($session.Schema -ne 1 -or $session.EvidenceRoot -ine (Split-Path -Parent $resolved) -or
        $session.Repo -ine $script:MvkRepo -or $session.Arguments -cne '--probe-shell inspect --screen=-2') {
        throw '回执与当前工作树或隔离入口不匹配。'
    }
    $null = Assert-MvkChildPath $session.Exe $script:MvkRepo
    return $session
}

function Assert-MvkIdentity($Session, $Identity) {
    if ($null -eq $Identity) { throw '本次进程已退出。' }
    if ($Identity.ProcessId -ne $Session.ProcessId -or $Identity.Exe -ine $Session.Exe -or
        $Identity.StartedUtc -cne $Session.StartedUtc) {
        throw '进程身份不匹配；未操作其他进程。'
    }
}

function Get-MvkDoctor($Session) {
    if ($Session.StartStatus -ne 'started' -or $Session.CleanupStatus -eq 'complete') {
        throw '回执没有可驱动的活动实例。'
    }
    $identity = Get-MvkProcessIdentity $Session.ProcessId
    Assert-MvkIdentity $Session $identity
    if ((Get-FileHash -LiteralPath $Session.Exe -Algorithm SHA256).Hash -cne $Session.ExeSha256) {
        throw '程序文件与启动回执的 SHA256 不一致。'
    }
    foreach ($payload in $Session.PayloadFiles) {
        $null = Assert-MvkChildPath $payload.Path (Split-Path -Parent $Session.Exe)
        if ((Get-FileHash -LiteralPath $payload.Path -Algorithm SHA256).Hash -cne $payload.Sha256) {
            throw '应用程序集与启动回执的 SHA256 不一致。'
        }
    }
    $probeRoot = Find-MvkProbeRoot $Session
    if (-not $probeRoot -or $probeRoot -ine $Session.ProbeRoot -or $identity.MainWindowHandle -eq '0' -or
        -not (Test-MvkInspectReady $Session $probeRoot)) {
        throw '本次窗口或匿名数据目录未就绪。'
    }
    [pscustomobject]@{
        Healthy = $true; Run = $Session.EvidenceRoot; ProcessId = $Session.ProcessId
        SessionFile = (Join-Path $Session.EvidenceRoot 'session.json')
        Exe = $Session.Exe; ExeSha256 = $Session.ExeSha256; Commit = $Session.Commit
        ProbeRoot = $probeRoot; MainWindowHandle = $identity.MainWindowHandle
        Readiness = 'window-and-inspect-ready; observe mapped controls before driving'
    }
}

function Invoke-MvkRecorder([int]$ProcessId, [long]$WindowHandle, [int]$Seconds, [int]$Fps, [string]$OutputPath) {
    $tool = Join-Path $script:MvkRepo 'tools/record_window.py'
    $launcher = Join-Path $env:SystemRoot 'py.exe'
    if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) { $launcher = 'py.exe' }
    & $launcher -3 $tool --pid $ProcessId --hwnd $WindowHandle --seconds $Seconds --fps $Fps --out $OutputPath --evidence | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "单窗口录制或解码校验失败，退出码 $LASTEXITCODE。" }
    foreach ($extension in '.jpg', '.json') {
        $file = [IO.Path]::ChangeExtension($OutputPath, $extension)
        if ((Get-Item -LiteralPath $file).Length -le 0) { throw '录屏预览或解码回执为空。' }
    }
}

function Invoke-MvkRecording($Session, [int]$Seconds, [int]$Fps, [long]$WindowHandle = 0) {
    $doctor = Get-MvkDoctor $Session
    if ($WindowHandle -eq 0) { $WindowHandle = [long]$doctor.MainWindowHandle }
    if ($WindowHandle -le 0) { throw '目标窗口句柄无效。' }
    $name = 'window-' + [guid]::NewGuid().ToString('N') + '.mp4'
    $video = Assert-MvkChildPath (Join-Path $doctor.Run $name) $doctor.Run
    Invoke-MvkRecorder $doctor.ProcessId $WindowHandle $Seconds $Fps $video
    if ((Get-Item -LiteralPath $video).Length -le 0) { throw '录屏文件为空。' }
    [pscustomobject]@{
        Run = $doctor.Run; ProcessId = $doctor.ProcessId; WindowHandle = $WindowHandle
        Seconds = $Seconds; Fps = $Fps; Video = $video
        Preview = [IO.Path]::ChangeExtension($video, '.jpg')
        Report = [IO.Path]::ChangeExtension($video, '.json')
    }
}

function Complete-MvkCleanup($Session) {
    if ($Session.ProcessId) {
        $identity = Get-MvkProcessIdentity $Session.ProcessId
        if ($null -ne $identity) {
            Assert-MvkIdentity $Session $identity
            Stop-MvkOwnedProcess $identity
        }
        $probeRoot = Find-MvkProbeRoot $Session
        if ($probeRoot) {
            if ($Session.ProbeRoot -and $Session.ProbeRoot -ine $probeRoot) { throw '匿名目录与回执不一致。' }
            $Session.ProbeRoot = $probeRoot
            # Refuse nested junctions before archiving or recursively removing scratch state.
            $reparse = @(Get-ChildItem -LiteralPath $probeRoot -Force -Recurse |
                Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
            if ($reparse.Count) { throw '匿名目录内有重解析项；未删除。' }
            $sourceLogs = Join-Path $probeRoot 'logs'
            if (Test-Path -LiteralPath $sourceLogs) {
                $null = Assert-MvkChildPath $sourceLogs $script:MvkLogParent
                $destination = Join-Path $Session.EvidenceRoot 'logs'
                $null = Assert-MvkChildPath $destination $Session.EvidenceRoot
                if (-not (Test-Path -LiteralPath $destination)) {
                    $null = New-Item -ItemType Directory -Path $destination
                }
                Get-ChildItem -LiteralPath $sourceLogs -Force | ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination $destination -Recurse -Force
                }
                foreach ($source in Get-ChildItem -LiteralPath $sourceLogs -File -Recurse) {
                    $relative = $source.FullName.Substring($sourceLogs.Length).TrimStart('\', '/')
                    $copy = Join-Path $destination $relative
                    if ((Get-FileHash -LiteralPath $source.FullName).Hash -cne (Get-FileHash -LiteralPath $copy).Hash) {
                        throw '日志归档校验失败；未删除匿名目录。'
                    }
                }
            }
            $null = Assert-MvkChildPath $probeRoot $script:MvkLogParent
            Remove-Item -LiteralPath $probeRoot -Recurse -Force
        }
    }
    $Session.CleanupStatus = 'complete'
    $Session.CleanupUtc = [datetime]::UtcNow.ToString('o')
    Write-MvkSession $Session
    $files = @(Get-ChildItem -LiteralPath $Session.EvidenceRoot -File -Recurse |
        Where-Object { $_.Name -ne 'evidence-files.json' } | ForEach-Object {
            [pscustomobject]@{ Path = $_.FullName.Substring($Session.EvidenceRoot.Length + 1);
                Length = $_.Length; Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
        })
    [IO.File]::WriteAllText((Join-Path $Session.EvidenceRoot 'evidence-files.json'),
        (ConvertTo-Json -InputObject $files -Depth 5) + "`n", [Text.UTF8Encoding]::new($false))
    [pscustomobject]@{ Cleaned = $true; Run = $Session.EvidenceRoot; EvidenceFiles = $files.Count; ProbeRoot = $Session.ProbeRoot }
}

function Start-MvkVerification([string]$ExePath, [int]$TimeoutSeconds) {
    if (-not $ExePath) { throw '-Exe 必须指向当前工作树的 Momoka.exe。' }
    $resolvedExe = (Resolve-Path -LiteralPath $ExePath).Path
    $null = Assert-MvkChildPath $resolvedExe $script:MvkRepo
    if ([IO.Path]::GetFileName($resolvedExe) -ine 'Momoka.exe') { throw '入口必须是 Momoka.exe。' }
    if (@(Get-MvkRunningInstances).Count) { throw '已有 Momoka.exe 使用共享桌面；未启动或结束任何实例。' }
    $evidence = Join-Path $script:MvkRepo ('artifacts/verification/' + [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))
    $null = Assert-MvkChildPath $evidence (Join-Path $script:MvkRepo 'artifacts/verification')
    $null = New-Item -ItemType Directory -Path $evidence
    $commit = @(& git -C $script:MvkRepo rev-parse HEAD)
    if ($LASTEXITCODE -ne 0) { throw '无法读取当前提交。' }
    $changes = @(& git -C $script:MvkRepo status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw '无法读取工作区差异。' }
    # The apphost bytes alone do not identify the managed application build.
    $payloadFiles = @(Get-ChildItem -LiteralPath (Split-Path -Parent $resolvedExe) -Filter 'Momoka*.dll' -File |
        ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
    $session = [pscustomobject]@{
        Schema = 1; Repo = $script:MvkRepo; EvidenceRoot = $evidence; Exe = $resolvedExe
        ExeSha256 = (Get-FileHash -LiteralPath $resolvedExe -Algorithm SHA256).Hash
        PayloadFiles = $payloadFiles
        Commit = ($commit -join ''); WorkingTreeChanges = $changes
        Arguments = '--probe-shell inspect --screen=-2'; ProcessId = 0; StartedUtc = ''; ProbeRoot = ''
        StartStatus = 'preparing'; CleanupStatus = 'pending'; CleanupUtc = ''; Failure = ''
    }
    Write-MvkSession $session
    try {
        $identity = Start-MvkOwnedProcess $resolvedExe $evidence
        $session.ProcessId = $identity.ProcessId
        $session.StartedUtc = $identity.StartedUtc
        Write-MvkSession $session
        $deadline = [datetime]::UtcNow.AddSeconds($TimeoutSeconds)
        do {
            $identity = Get-MvkProcessIdentity $session.ProcessId
            Assert-MvkIdentity $session $identity
            $probeRoot = Find-MvkProbeRoot $session
            if ($probeRoot -and $identity.MainWindowHandle -ne '0' -and (Test-MvkInspectReady $session $probeRoot)) {
                $session.ProbeRoot = $probeRoot
                $session.StartStatus = 'started'
                Write-MvkSession $session
                return (Get-MvkDoctor $session)
            }
            Start-Sleep -Milliseconds 200
        } while ([datetime]::UtcNow -lt $deadline)
        throw '等待本次窗口及匿名目录超时。'
    } catch {
        $session.StartStatus = 'failed'
        $session.Failure = $_.Exception.Message
        Write-MvkSession $session
        try { $null = Complete-MvkCleanup $session }
        catch { Write-Warning ('清理未完成，回执：' + (Join-Path $evidence 'session.json')) }
        throw
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    switch ($Action) {
        'Start' {
            $target = if ([string]::IsNullOrWhiteSpace($Exe)) {
                Join-Path $script:MvkRepo 'artifacts/probe-publish/win-x64/Momoka.exe'
            } else { $Exe }
            Start-MvkVerification $target $ReadyTimeoutSeconds
        }
        'Doctor' { Get-MvkDoctor (Read-MvkSession $Run) }
        'Record' { Invoke-MvkRecording (Read-MvkSession $Run) $Seconds $Fps $WindowHandle }
        'Cleanup' { Complete-MvkCleanup (Read-MvkSession $Run) }
        default { throw '请指定 -Action Start、Doctor、Record 或 Cleanup。' }
    }
}
