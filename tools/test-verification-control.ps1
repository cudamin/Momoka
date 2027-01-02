[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'verification/control.ps1')
if ($script:MvkRepo -ne (Split-Path -Parent $PSScriptRoot)) {
    throw '检查台没有定位到当前仓库根目录。'
}
$actualStartBoundary = ${function:Start-MvkOwnedProcess}
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('momoka-verification-control-' + [guid]::NewGuid().ToString('N'))
$script:MvkRepo = Join-Path $testRoot 'repo'
$script:MvkLogParent = Join-Path $testRoot 'local/Momoka/logs'
$script:TestProcess = $null
$script:TestOccupied = $false
$script:TestReady = $true
$script:TestStarts = 0
$script:TestStops = 0
$script:TestRecordings = 0
$script:RecorderMode = 'ok'
$script:TestCases = 0
$script:TestStarted = [datetime]::UtcNow.ToString('o')

# The fixed OS process boundary is replaced; all receipt/archive/hash operations use real files.
function Get-MvkRunningInstances { if ($script:TestOccupied) { [pscustomobject]@{ ProcessId = 99 } } }
function Get-MvkProcessIdentity([int]$ProcessId) { return $script:TestProcess }
function Start-MvkOwnedProcess([string]$Path, [string]$EvidenceRoot) {
    $script:TestStarts++
    $script:TestProcess = [pscustomobject]@{ ProcessId = 4242; Exe = $Path;
        StartedUtc = $script:TestStarted; MainWindowHandle = '5678' }
    $probe = Join-Path $script:MvkLogParent ('shell-probe-' + [datetime]::UtcNow.ToString('yyyyMMdd-HHmmssfff') + '-4242')
    $null = New-Item -ItemType Directory -Path (Join-Path $probe 'logs') -Force
    [IO.File]::WriteAllText((Join-Path $probe 'settings.json'), '{"fixture":true}')
    [IO.File]::WriteAllText((Join-Path $probe 'logs/run.log'), 'anonymous fixture log')
    if ($script:TestReady) { [IO.File]::WriteAllText((Join-Path $probe 'logs/shell-probe-ready.txt'), '4242') }
    return $script:TestProcess
}
function Stop-MvkOwnedProcess($Identity) { $script:TestStops++; $script:TestProcess = $null }
function Invoke-MvkRecorder([int]$ProcessId, [long]$WindowHandle, [int]$Seconds, [int]$Fps, [string]$OutputPath) {
    $script:TestRecordings++
    $null = Assert-MvkChildPath $OutputPath $launched.Run
    if ($script:RecorderMode -eq 'fail') { throw '模拟录制失败。' }
    if ($script:RecorderMode -eq 'missing') { return }
    if ($script:RecorderMode -eq 'empty') { [IO.File]::WriteAllText($OutputPath, ''); return }
    # 仅代替外部录屏进程。将实际收到的参数写入测试文件，便于核对回执和归档。
    [IO.File]::WriteAllText($OutputPath, "$ProcessId $WindowHandle $Seconds $Fps")
}
function Assert-Test([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw ('[失败] ' + $Name) }
    $script:TestCases++
    Write-Output ('[通过] ' + $Name)
}
function Assert-Rejected([scriptblock]$Operation, [string]$Name) {
    $rejected = $false
    try { $null = & $Operation } catch { $rejected = $true }
    Assert-Test $rejected $Name
}

try {
    # Run the real launch boundary with only Start-Process replaced, preserving its actual arguments.
    $launchStyle = & {
        param([scriptblock]$Boundary)
        function Start-Process {
            param($FilePath, $ArgumentList, $WorkingDirectory, $WindowStyle, [switch]$PassThru,
                $RedirectStandardOutput, $RedirectStandardError)
            $script:ObservedWindowStyle = $WindowStyle
            [pscustomobject]@{ Id = 4242; StartTime = [datetime]::UtcNow }
        }
        $null = & $Boundary 'C:\fixture\Momoka.exe' 'C:\fixture\evidence'
        return $script:ObservedWindowStyle
    } $actualStartBoundary
    Assert-Test ($launchStyle -eq 'Normal') 'Start 真实可交互目标使用 Normal 窗口，禁止隐藏被测 UI'
    $null = New-Item -ItemType Directory -Path $script:MvkRepo -Force
    $null = New-Item -ItemType Directory -Path $script:MvkLogParent -Force
    & git -C $script:MvkRepo init --quiet
    if ($LASTEXITCODE) { throw '测试 Git 初始化失败。' }
    & git -C $script:MvkRepo -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet --allow-empty -m fixture
    if ($LASTEXITCODE) { throw '测试 Git 提交失败。' }
    $fixtureExe = Join-Path $script:MvkRepo 'Momoka.exe'
    [IO.File]::WriteAllText($fixtureExe, 'not executable; process boundary is replaced')
    $fixtureAssembly = Join-Path $script:MvkRepo 'Momoka.dll'
    [IO.File]::WriteAllText($fixtureAssembly, 'managed app fixture')
    Assert-Rejected { Start-MvkVerification '' 1 } 'Start 缺少程序时拒绝'
    $outsideExe = Join-Path $testRoot 'Momoka.exe'
    [IO.File]::WriteAllText($outsideExe, 'outside')
    Assert-Rejected { Start-MvkVerification $outsideExe 1 } 'Start 拒绝其他树程序'
    $script:TestOccupied = $true
    Assert-Rejected { Start-MvkVerification $fixtureExe 1 } '共享桌面被占用时拒绝'
    Assert-Test ($script:TestStarts -eq 0 -and $script:TestStops -eq 0) '拒绝启动不结束已有进程'
    $script:TestOccupied = $false
    $launched = Start-MvkVerification $fixtureExe 1
    Assert-Test ($launched.Healthy -and $launched.ProcessId -eq 4242 -and (Test-Path -LiteralPath $launched.Run)) 'Start 返回就绪检查台与本树回执'
    $session = Read-MvkSession $launched.Run
    Assert-Test ($session.Commit -match '^[0-9a-f]{40}$' -and $session.ExeSha256.Length -eq 64 -and
        $session.WorkingTreeChanges.Count -gt 0) '启动回执保存 HEAD、SHA256 和脏工作区'
    $receiptHash = (Get-FileHash -LiteralPath (Join-Path $launched.Run 'session.json')).Hash
    $doctor = Get-MvkDoctor (Read-MvkSession $launched.Run)
    Assert-Test ($doctor.Healthy -and $receiptHash -ceq (Get-FileHash -LiteralPath (Join-Path $launched.Run 'session.json')).Hash) 'Doctor 成功且不改回执'
    $script:TestProcess.MainWindowHandle = '6789'
    $main = Invoke-MvkRecording $session 2 30
    $secondary = Invoke-MvkRecording $session 3 60 -WindowHandle 7890
    Assert-Test ($main.ProcessId -eq 4242 -and $main.WindowHandle -eq 6789 -and $main.Seconds -eq 2 -and $main.Fps -eq 30 -and
        [IO.File]::ReadAllText($main.Video) -ceq '4242 6789 2 30') 'Record 默认使用最新 Doctor 窗口并传入秒数和帧率'
    Assert-Test ($secondary.ProcessId -eq 4242 -and $secondary.WindowHandle -eq 7890 -and $secondary.Seconds -eq 3 -and $secondary.Fps -eq 60 -and
        [IO.File]::ReadAllText($secondary.Video) -ceq '4242 7890 3 60') 'Record 指定副窗仍绑定同一回执进程'
    Assert-Test ($main.Video -ine $secondary.Video -and $script:TestRecordings -eq 2) '同一回执连续录制使用不同文件'
    $script:RecorderMode = 'fail'
    Assert-Rejected { Invoke-MvkRecording $session 2 30 } 'Record 传递录制进程失败'
    $script:RecorderMode = 'missing'
    Assert-Rejected { Invoke-MvkRecording $session 2 30 } 'Record 缺少成片时不报成功'
    $script:RecorderMode = 'empty'
    Assert-Rejected { Invoke-MvkRecording $session 2 30 } 'Record 生成空文件时不报成功'
    $script:RecorderMode = 'ok'
    Assert-Test ($script:TestRecordings -eq 5) '三次失败均到达录制边界且没有自动重录'
    $script:TestProcess.MainWindowHandle = '0'
    Assert-Rejected { Get-MvkDoctor (Read-MvkSession $launched.Run) } 'Doctor 拒绝失去窗口的进程'
    Assert-Rejected { Invoke-MvkRecording $session 2 30 -WindowHandle 7890 } 'Record 指定副窗不能绕过失效的主窗口检查'
    $script:TestProcess.MainWindowHandle = '5678'
    $readyFile = Join-Path $launched.ProbeRoot 'logs/shell-probe-ready.txt'
    [IO.File]::WriteAllText($readyFile, '9999')
    Assert-Rejected { Get-MvkDoctor (Read-MvkSession $launched.Run) } 'Doctor 拒绝其他 PID 的 ready 标志'
    Assert-Rejected { Invoke-MvkRecording $session 2 30 } 'Record 拒绝其他 PID 的 ready 标志'
    [IO.File]::WriteAllText($readyFile, '4242')
    [IO.File]::WriteAllText($fixtureExe, 'changed')
    Assert-Rejected { Get-MvkDoctor (Read-MvkSession $launched.Run) } 'Doctor 拒绝启动后被替换的程序'
    [IO.File]::WriteAllText($fixtureExe, 'not executable; process boundary is replaced')
    [IO.File]::WriteAllText($fixtureAssembly, 'changed app fixture')
    Assert-Rejected { Get-MvkDoctor (Read-MvkSession $launched.Run) } 'Doctor 检查应用程序集，不能只依赖 apphost'
    [IO.File]::WriteAllText($fixtureAssembly, 'managed app fixture')
    $script:TestProcess.StartedUtc = [datetime]::UtcNow.AddDays(1).ToString('o')
    Assert-Rejected { Invoke-MvkRecording $session 2 30 } 'Record 拒绝复用 PID'
    Assert-Rejected { Complete-MvkCleanup (Read-MvkSession $launched.Run) } 'Cleanup 拒绝复用 PID'
    Assert-Test ($script:TestStops -eq 0 -and (Test-Path -LiteralPath $launched.ProbeRoot)) '身份不符时不终止或删除'
    $script:TestProcess.StartedUtc = $script:TestStarted
    $script:TestProcess.Exe = $outsideExe
    Assert-Rejected { Complete-MvkCleanup (Read-MvkSession $launched.Run) } 'Cleanup 拒绝不同可执行路径'
    $script:TestProcess.Exe = $fixtureExe
    $clean = Complete-MvkCleanup (Read-MvkSession $launched.Run)
    Assert-Test ($clean.Cleaned -and $script:TestStops -eq 1 -and -not (Test-Path -LiteralPath $launched.ProbeRoot)) 'Cleanup 结束本次进程并删除匿名设置缓存'
    Assert-Test ((Get-Content -LiteralPath (Join-Path $launched.Run 'logs/run.log') -Raw) -ceq 'anonymous fixture log' -and
        (Test-Path -LiteralPath (Join-Path $launched.Run 'evidence-files.json'))) 'Cleanup 归档日志并保留证据清单'
    Assert-Rejected { Get-MvkDoctor (Read-MvkSession $launched.Run) } 'Doctor 拒绝已清理回执'
    Assert-Rejected { Invoke-MvkRecording (Read-MvkSession $launched.Run) 2 30 } 'Record 拒绝已清理回执'
    Assert-Test ($script:TestRecordings -eq 5) '失效和过期回执均未启动录制进程'
    $manifest = Get-Content -LiteralPath (Join-Path $launched.Run 'evidence-files.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($video in @($main.Video, $secondary.Video)) {
        $entry = @($manifest | Where-Object { (Join-Path $launched.Run $_.Path) -ieq $video })
        Assert-Test ($video -like '*.mp4' -and $entry.Count -eq 1 -and $entry[0].Length -gt 0 -and
            $entry[0].Sha256 -ceq (Get-FileHash -LiteralPath $video).Hash) 'Cleanup 保留本次 MP4 并按相对路径和哈希归档'
    }
    $null = Complete-MvkCleanup (Read-MvkSession $launched.Run)
    Assert-Test ($script:TestStops -eq 1) '重复 Cleanup 不重复结束进程'
    Assert-Rejected { Read-MvkSession $outsideExe } '拒绝证据目录外的回执'
    $script:TestReady = $false
    Assert-Rejected { Start-MvkVerification $fixtureExe 1 } '缺少真正 ready 标志时启动失败'
    $failed = @(Get-ChildItem -LiteralPath (Join-Path $script:MvkRepo 'artifacts/verification') -Filter session.json -Recurse |
        ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json } |
        Where-Object { $_.StartStatus -eq 'failed' })
    Assert-Test ($failed.Count -eq 1 -and $failed[0].CleanupStatus -eq 'complete' -and $script:TestStops -eq 2) '失败启动也清理所建进程与匿名目录'
    Assert-Test ((Test-Path -LiteralPath (Join-Path $failed[0].EvidenceRoot 'logs/run.log')) -and
        (Test-Path -LiteralPath (Join-Path $failed[0].EvidenceRoot 'session.json'))) '失败证据在清理后仍存在'
    Write-Output ('验证控制脚本测试通过：' + $script:TestCases + ' 项；未启动应用或接触真实设置。')
} finally {
    $expected = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $resolvedTest = [IO.Path]::GetFullPath($testRoot)
    if ($resolvedTest.StartsWith($expected, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolvedTest).StartsWith('momoka-verification-control-')) {
        if (Test-Path -LiteralPath $resolvedTest) { Remove-Item -LiteralPath $resolvedTest -Recurse -Force }
    } else { throw '测试目录不在预期临时目录内；未清理。' }
}
