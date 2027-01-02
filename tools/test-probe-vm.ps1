#requires -Version 5.1
[CmdletBinding()]
param()

# 走正式门禁入口的客机改派与回传。独立 Windows PowerShell 进程只替换机器身份、进程、用户输入读数和调度脚本，
# 绝不调用 Hyper-V、真实桌面或启动应用。回传样本由同一门禁在模拟客机身份下生成。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'regression-output.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$batch = New-RegressionOutput $repo (Join-Path $repo ('artifacts/vm-host-tests/' + [guid]::NewGuid().ToString('N')))
$work = New-RegressionOutput $repo (Join-Path $batch 'work')
$utf8 = [Text.UTF8Encoding]::new($false)
$vmId = 'e697ddf2-88e0-4680-b235-5959c5e76b27'
$cases = [Collections.Generic.List[object]]::new()
$domain = [guid]::NewGuid().ToString('N')
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
# 子进程沿用当前令牌：已是管理员或 Hyper-V 管理员组成员时没有管理员提示，门禁直接运行调度脚本。
$testElevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
    $principal.IsInRole([Security.Principal.SecurityIdentifier]::new('S-1-5-32-578'))
Write-Output "客机改派模拟证据 $batch"

function Check([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "[失败] $Message" }
}
function Pass([string]$Name) {
    $cases.Add([pscustomobject]@{ name = $Name; passed = $true })
    Write-Output "[通过] $Name"
}
function Read-Json([string]$Path) {
    return ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($Path))
}

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'new-probe-queue-fixture.ps1') -Directory (Join-Path $work 'fixture')
if ($LASTEXITCODE) { throw '编译排队夹具失败。' }
$tree = New-RegressionOutput $repo (Join-Path $work 'tree')
$tools = New-RegressionOutput $repo (Join-Path $tree 'tools')
$evidence = Join-Path $tree 'artifacts\evidence'
Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'probe-*.ps1' | Copy-Item -Destination $tools
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'regression-output.ps1'), (Join-Path $PSScriptRoot 'probe-vm-launcher.cs') -Destination $tools
# 真实封包由 test-probe-vm-kit.ps1 单独覆盖。这里保留目标核验，用固定小包代替完整发布件。
$kitPath = Join-Path $tools 'probe-vm-kit.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($kitPath, [ref]$tokens, [ref]$errors)
$node = $ast.Find({ param($item)
    $item -is [Management.Automation.Language.FunctionDefinitionAst] -and $item.Name -eq 'New-ProbeVmKit'
}, $false)
if ($errors.Count -or -not $node) { throw '无法定位验证包函数。' }
$stub = @'
{
    Assert-ProbeVmTarget $Root $Target
    if ($BuildHash -cne (Get-ProbeBuild $Target).Hash) { throw '验证件已改变，请重新发起探针。' }
    $zipPath = Join-Path $Destination 'kit.zip'
    $manifest = Join-Path $Destination 'files.json'
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $zip.CreateEntry('fixture') } finally { $zip.Dispose() }
    [IO.File]::WriteAllText($manifest, '[]')
    [pscustomobject]@{ Archive = $zipPath; ArchiveHash = (Get-FileHash -LiteralPath $zipPath).Hash
        Manifest = $manifest; ManifestHash = (Get-FileHash -LiteralPath $manifest).Hash; BuildHash = $BuildHash; Count = 1 }
}
'@
$source = [IO.File]::ReadAllText($kitPath)
$source = $source.Substring(0, $node.Body.Extent.StartOffset) + $stub + $source.Substring($node.Body.Extent.EndOffset)
[IO.File]::WriteAllText($kitPath, $source, [Text.UTF8Encoding]::new($true))

$publish = New-RegressionOutput $repo (Join-Path $tree 'artifacts/probe-publish/win-x64')
foreach ($name in 'Momoka.exe', 'Momoka.dll') { Copy-Item -LiteralPath (Join-Path $work 'fixture/QueueFixture.exe') -Destination (Join-Path $publish $name) }
$fixtureProfile = New-RegressionOutput $repo (Join-Path $publish 'profile')
$scripts = New-RegressionOutput $repo (Join-Path $fixtureProfile 'MomokaProbeVM/scripts')
$null = New-RegressionOutput $repo (Join-Path $fixtureProfile 'MomokaProbeVM/jobs')
# 其余五个脚本只存在于本机部署，这里用普通占位文件；调度脚本须与工作树逐字节一致。
foreach ($name in 'run-probes', 'reclaim-space', 'guest-connection', 'kit', 'launch') {
    [IO.File]::WriteAllText((Join-Path $scripts "$name.ps1"), "# fixture $name`n", [Text.UTF8Encoding]::new($true))
}
Copy-Item -LiteralPath (Join-Path $tools 'probe-vm-host.ps1') -Destination $scripts
$logRoot = Join-Path $fixtureProfile 'Momoka\logs'

$entry = Join-Path $work 'entry.ps1'
[IO.File]::WriteAllText($entry, @'
param([string]$Mode, [string]$Section = '', [string]$Profile = '', [string]$Archive = '')
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$tree = Join-Path $PSScriptRoot 'tree'
$gate = Join-Path $tree 'tools\probe-gate.ps1'
$exe = Join-Path $tree 'artifacts\probe-publish\win-x64\Momoka.exe'
# 只有生成回传样本和客机场景改写机器身份；其余场景按真实主机，不带客机标记。
if ($Mode -eq 'prepare' -or $Mode -eq 'guest') {
    $env:QUEUE_SINGLE_MONITOR = '1'
    $env:MOMOKA_VM_GUEST_ID = [guid]::NewGuid().ToString('D')
    function Get-CimInstance {
        param($ClassName)
        if ($ClassName -ne 'Win32_ComputerSystem') { throw '意外的机器查询。' }
        return @{ Manufacturer = 'Microsoft Corporation'; Model = 'Virtual Machine'; HypervisorPresent = $true }
    }
    function Get-ItemProperty {
        param($LiteralPath)
        if ($LiteralPath -ne 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters') { throw '意外的机器身份查询。' }
        return @{ VirtualMachineId = $env:MOMOKA_VM_GUEST_ID }
    }
}
function Get-Process {
    [CmdletBinding()]
    param([string]$Name, [int]$Id)
    if ($Name -ne 'Momoka') { Microsoft.PowerShell.Management\Get-Process @PSBoundParameters; return }
}
# 用户输入读数按场景给定。同名类型已存在时门禁不再编译真实版本。
Add-Type -TypeDefinition ('using System; public static class MomokaHostInput {' +
    ' static int calls; public static uint Idle() { if (++calls > 1 && "' + $Mode + '" == "returned") return 0; return unchecked((uint)' + [uint32]$env:VM_IDLE + 'U); } }')
$lines = [Collections.Generic.List[string]]::new()
function Save-BridgeRecord([string]$Exit) {
    $lines.Add("exit=$Exit")
    [IO.File]::WriteAllLines($env:VM_RECORD, $lines)
}
# 调度脚本边界：核对请求摘要后，按场景在任务目录写出日志、回执与回传包，不启动任何进程。
function Start-Process {
    param($FilePath, $ArgumentList, $WorkingDirectory, $PassThru, $WindowStyle, $Verb)
    $job = Join-Path (Split-Path $WorkingDirectory -Parent) ('jobs\' + $ArgumentList[[Array]::IndexOf($ArgumentList, '-JobId') + 1])
    $requestHash = $ArgumentList[[Array]::IndexOf($ArgumentList, '-RequestHash') + 1]
    $lines.Add("filePath=$FilePath")
    $lines.Add("verb=$Verb")
    # 提权对象是现场编译的启动器时，记下管理员提示里显示的程序名。
    if ($Verb) { $lines.Add('description=' + (Get-Item -LiteralPath $FilePath).VersionInfo.FileDescription) }
    $lines.Add("workingDirectory=$WorkingDirectory")
    $lines.Add('arguments=' + ($ArgumentList -join '|'))
    $request = Join-Path $job 'request.json'
    if ((Get-FileHash -LiteralPath $request).Hash -cne $RequestHash) { Save-BridgeRecord 'hash-mismatch'; throw 'request-hash' }
    $lines.Add('request=' + [IO.File]::ReadAllText($request))
    if ($env:VM_BRIDGE -eq 'cancel') { Save-BridgeRecord 'cancelled'; throw [InvalidOperationException]::new('The operation was canceled by the user.') }
    $log = Join-Path $job 'run.log'
    $exit = [int]$env:VM_BRIDGE_EXIT
    if ($env:VM_BRIDGE -eq 'missing') {
        [IO.File]::WriteAllText($log, "Request verified. Waiting for Momoka-Probe.`nFAIL reason=guest-preflight line=186 type=RuntimeException`n")
        $exit = 1
    } elseif ($env:VM_BRIDGE -eq 'no-return') {
        [IO.File]::WriteAllText($log, "Request verified.`n")
    } else {
        $zip = Join-Path $job 'evidence.zip'
        Copy-Item -LiteralPath (Join-Path $tree ('artifacts\evidence\' + $env:VM_SET + '\evidence.zip')) -Destination $zip
        $digest = (Get-FileHash -LiteralPath $zip).Hash
        if ($env:VM_BRIDGE -eq 'hash-tamper') { [IO.File]::AppendAllText($zip, 'x') }
        $receipt = [ordered]@{ vmId = $env:VM_VMID; digest = $digest; request = $requestHash; taskCode = [int]$env:VM_TASK }
        if ($env:VM_BRIDGE -eq 'foreign-return') { $receipt.request = ('0' * 64) }
        [IO.File]::WriteAllText((Join-Path $job 'return.json'), (ConvertTo-Json -InputObject $receipt))
        [IO.File]::WriteAllText($log, "Request verified. Waiting for Momoka-Probe.`nGuest task started.`nCompleted.`n")
    }
    Save-BridgeRecord "$exit"
    $process = [pscustomobject]@{ ExitCode = $exit }
    $process | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value { param($milliseconds) return $true }
    $process | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
    return $process
}
$options = @{ WaitSeconds = 20; Exe = $exe }
if ($Section) { $options.Section = $Section }
if ($Profile) { $options.Profile = $Profile }
if ($Mode -eq 'on-guest-idle') { $options.OnGuest = $true }
if ($Mode -eq 'on-host-active') { $options.OnHost = $true }
if ($Mode -eq 'prepare' -or $Mode -eq 'guest') {
    $options.SingleScreen = $true; $options.CopyScreenshots = $true; $options.Strict = $true; $options.NoCoalesce = $true
}
if ($Mode -eq 'lock-held-active') { $options.WaitSeconds = 1 }
if ($Mode -eq 'analyze') { $options.Mode = 'analyze'; $options.Remove('Exe'); $options.ReportDirectory = $Archive }
elseif ($Archive) { $options.ArchiveDirectory = $Archive }
& $gate @options
exit $LASTEXITCODE
'@, [Text.UTF8Encoding]::new($true))

function Invoke-Case([string]$Name, [string]$Mode, [string]$Section = '', [string]$Profile = '', [string]$Archive = '',
    [int]$Idle = 0, [string]$Bridge = 'ok', [string]$Set = 'green', [int]$Task = 0, [int]$BridgeExit = 0, [string]$ReturnVm = $vmId) {
    $record = Join-Path $work "$Name.bridge.txt"
    $info = [Diagnostics.ProcessStartInfo]::new('powershell.exe')
    $info.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Mode {1} -Section "{2}" -Profile "{3}" -Archive "{4}"' -f $entry, $Mode, $Section, $Profile, $Archive
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $utf8
    $info.StandardErrorEncoding = $utf8
    # 父进程可能使用 pwsh，子进程应自行加载 Windows PowerShell 默认模块路径。
    $info.EnvironmentVariables.Remove('PSModulePath')
    $info.EnvironmentVariables['LOCALAPPDATA'] = $fixtureProfile
    $info.EnvironmentVariables['USERDOMAIN'] = $domain
    $info.EnvironmentVariables['VM_IDLE'] = "$Idle"
    $info.EnvironmentVariables['VM_BRIDGE'] = $Bridge
    $info.EnvironmentVariables['VM_SET'] = $Set
    $info.EnvironmentVariables['VM_TASK'] = "$Task"
    $info.EnvironmentVariables['VM_BRIDGE_EXIT'] = "$BridgeExit"
    $info.EnvironmentVariables['VM_VMID'] = $ReturnVm
    $info.EnvironmentVariables['VM_RECORD'] = $record
    foreach ($key in @($info.EnvironmentVariables.Keys)) {
        if ($key -eq 'MOMOKA_VM_GUEST_ID' -or $key -like 'MOMOKA_PROBE_*') { $info.EnvironmentVariables.Remove($key) }
    }
    $process = [Diagnostics.Process]::Start($info)
    try {
        # 两条输出流都要先开始读取，否则子进程写满另一条流时会互相等待。
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(120000)) { $process.Kill(); throw "$Name 未及时退出。" }
        # Windows PowerShell 会按控制台宽度折行，长路径和阻断原因可能被拆开。
        $result = @{ Code = $process.ExitCode; Text = ($stdout.Result + $stderr.Result) -replace '\s+', ' '; Record = $record; Name = $Name }
    } finally { $process.Dispose() }
    [IO.File]::WriteAllText((Join-Path $work "$Name.log"), $result.Text, $utf8)
    return $result
}
function Read-Record($Run) {
    Check ([IO.File]::Exists($Run.Record)) "$($Run.Name) 未调用调度脚本。"
    $record = @{}
    foreach ($line in [IO.File]::ReadAllLines($Run.Record)) { $record[$line.Substring(0, $line.IndexOf('='))] = $line.Substring($line.IndexOf('=') + 1) }
    return $record
}
function Count-HostRuns { return @(Get-ChildItem -LiteralPath $logRoot -Directory -Filter 'shell-probe-*').Count }
function Get-JobDirectory([string]$JobId) { return Join-Path $fixtureProfile "MomokaProbeVM\jobs\$JobId" }
function Assert-NoHostRun([int]$Before, [string]$Name) {
    Check ((Count-HostRuns) -eq $Before) "$Name 在改派客机后仍在本机启动了探针。"
}
# 无论调度成功、失败还是管理员提示被取消，现场编译的提权启动器都应在本轮结束时删除。
function Assert-NoLauncherLeft($Run) {
    if (-not [IO.File]::Exists($Run.Record)) { return }
    $record = Read-Record $Run
    if ($record['verb']) { Check (-not [IO.File]::Exists($record['filePath'])) "$($Run.Name) 结束后提权启动器未删除。" }
}

# 用同一门禁在模拟客机身份下跑匿名宿主，得到真实的归档形状，再按客机执行器的约定组装回传。
function Save-GuestZip([string]$Name, [string]$Result) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $evidence "$Name\evidence.zip"
    if ([IO.File]::Exists($zip)) { [IO.File]::Delete($zip) }
    [IO.Compression.ZipFile]::CreateFromDirectory($Result, $zip, [IO.Compression.CompressionLevel]::Fastest, $false)
}
function Copy-GuestResult([string]$From, [string]$To) {
    $null = New-RegressionOutput $repo (Join-Path $evidence $To)
    Copy-Item -LiteralPath (Join-Path $evidence "$From\result") -Destination (Join-Path $evidence "$To\result") -Recurse
    return Join-Path $evidence "$To\result"
}
function New-GuestEvidence([string]$Name, [string]$Section, [string]$Profile, [int]$Expected) {
    $pending = Join-Path $evidence "$Name\pending"
    $run = Invoke-Case "prepare-$Name" 'prepare' $Section $Profile $pending
    Check ($run.Code -eq $Expected) "准备 $Name 回传样本失败：退出 $($run.Code)。$($run.Text)"
    $result = Join-Path $evidence "$Name\result"
    [IO.Directory]::CreateDirectory("$result\archive\screens\logs") | Out-Null
    Get-ChildItem -LiteralPath $pending -Force | Copy-Item -Destination "$result\archive" -Recurse
    [IO.File]::WriteAllBytes("$result\archive\screens\logs\demo.png", [byte[]](0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10, 1, 2, 3, 4))
    $summary = Read-Json (Join-Path $pending 'summary.json')
    [IO.Directory]::CreateDirectory("$result\logs") | Out-Null
    foreach ($file in 'shell-probe.json', 'shell-probe-scope.txt') {
        Copy-Item -LiteralPath (Join-Path $summary.sourceDirectory "logs\$file") -Destination "$result\logs\$file"
    }
    $view = @{ interactive = $true; session = 1; console = 1; remote = 0; unlocked = $true
        monitors = 1; width = 1920; height = 1080; dpi = 96 }
    $status = [ordered]@{
        success = $true; exitCode = 0; vmId = $vmId; mode = 'all'; error = ''; stage = 'complete'
        startedUtc = '2027-01-02T00:00:00.0000000Z'; completedUtc = '2027-01-02T00:00:01.0000000Z'
        desktop = $view; desktopAfter = $view; gateExitCode = $summary.hostExitCode
        displayBefore = 1; displayAtEntry = 1; displayAfter = 1; displayReleased = $true; wakePointerRestored = $null
        initialDark = $true; darkAtEntry = $true; themeRestored = $true
        total = $summary.total; passed = $summary.passed; failed = $summary.failed
        buildSha256 = $summary.originalRun.buildSha256; line = $null
    }
    if ($Profile -ne 'all') { $status.mode = $summary.sections -join ',' }
    [IO.File]::WriteAllText("$result\status.json", (ConvertTo-Json -InputObject $status), $utf8)
    Save-GuestZip $Name $result
}
New-GuestEvidence 'green' 'shell' '' 0
New-GuestEvidence 'red' 'settings' '' 1
New-GuestEvidence 'all' '' 'all' 0

# 空闲判断只依赖最后输入时间，回绕和时钟异常时仍保护桌面。
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'probe-vm.ps1'), [ref]$tokens, [ref]$errors)
$source = $ast.Find({ param($item)
    $item -is [Management.Automation.Language.StringConstantExpressionAst] -and $item.Value.StartsWith('using System;')
}, $true).Value
$routeName = 'GuestRoute' + [guid]::NewGuid().ToString('N')
Add-Type -TypeDefinition $source.Replace('MomokaHostInput', $routeName)
$routeType = $routeName -as [type]
Check ($routeType -and $routeType.GetMethod('Classify')) '无法加载空闲判定类型。'
Check ($routeType::Classify(1000, 5000) -eq 4000 -and $routeType::Classify(1000, 990) -eq 0 -and
    $routeType::Classify([uint32]4294967040, 256) -eq 512) '空闲判定对最近输入或回绕的处理不符。'
Pass 'idle-classification'

# 本机空闲：沿用本机桌面，不联系调度脚本。
$before = Count-HostRuns
$hostArchive = Join-Path $tree 'artifacts/probes/host-idle'
$run = Invoke-Case 'host-idle' 'host-idle' 'shell' '' $hostArchive -Idle 120000
Check ($run.Code -eq 0 -and -not [IO.File]::Exists($run.Record) -and (Test-Path -LiteralPath (Join-Path $hostArchive 'summary.json'))) "本机空闲时未按默认在本机运行：$($run.Text)"
$summary = Read-Json (Join-Path $hostArchive 'summary.json')
Check ($summary.verdict -eq 'pass' -and -not $summary.originalRun.PSObject.Properties['vmId'] -and
    (Count-HostRuns) -eq $before + 1) '本机运行的回执不应带客机标记，且应新增一份原始日志。'
Pass 'host-when-idle'

$run = Invoke-Case 'host-idle-red' 'host-idle' 'settings' '' (Join-Path $tree 'artifacts/probes/host-idle-red') -Idle 600000
Check ($run.Code -eq 1 -and $run.Text.Contains('结论：阻断')) '本机红项未按原样阻断。'
Pass 'host-red-when-idle'

$run = Invoke-Case 'on-host-active' 'on-host-active' 'shell' '' (Join-Path $tree 'artifacts/probes/on-host-active') -Idle 0
Check ($run.Code -eq 0 -and -not [IO.File]::Exists($run.Record)) "显式 -OnHost 未留在本机：$($run.Text)"
Pass 'on-host-while-active'

$run = Invoke-Case 'guest-active' 'guest' 'shell' '' (Join-Path $tree 'artifacts/probes/guest-active') -Idle 0
Check ($run.Code -eq 0 -and -not [IO.File]::Exists($run.Record)) "客机内运行被再次改派：$($run.Text)"
Pass 'inside-guest-never-rerouted'

# 其他诊断持锁也不能掩盖用户输入。
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("$domain\$env:USERNAME")) } finally { $sha.Dispose() }
$mutex = [Threading.Mutex]::new($true, 'Local\Momoka.SelfCheck.v1.' + ([BitConverter]::ToString($hash) -replace '-', '').Substring(0, 24))
try {
    $before = Count-HostRuns
    $run = Invoke-Case 'lock-held-active' 'lock-held-active' 'shell' '' '' -Idle 0
} finally { $mutex.ReleaseMutex(); $mutex.Dispose() }
Check ($run.Code -eq 0 -and [IO.File]::Exists($run.Record)) "桌面有输入时未改派客机：$($run.Text)"
Assert-NoHostRun $before 'lock-held-active'
Pass 'active-despite-lock'
$run = Invoke-Case 'returned' 'returned' 'shell' '' '' -Idle 120000
Check ($run.Code -eq 0 -and [IO.File]::Exists($run.Record)) "用户返回时未改派客机：$($run.Text)"
Assert-NoHostRun $before 'returned'
Pass 'user-returned-before-launch'

# 用户正在使用本机：改派客机，回传后在本机重判，不在本机启动探针。
$before = Count-HostRuns
$run = Invoke-Case 'guest-normal' 'host-active' 'shell' '' '' -Idle 0 -Set green
Check ($run.Code -eq 0 -and $run.Text.Contains('改在客机 Momoka-Probe 运行')) "活跃时未改派客机：$($run.Text)"
Assert-NoHostRun $before 'guest-normal'
$record = Read-Record $run
$jobId = [regex]::Match($record['arguments'], '-JobId\|([a-f0-9]{32})').Groups[1].Value
Check ($jobId -and $record['exit'] -eq '0' -and $record['request'].Contains('"selection":"shell"') -and
    $record['request'].Contains('"waitSeconds":20')) "调度参数不符：$($record['arguments'])"
$arguments = $record['arguments'] -split '\|'
Check ($arguments.Count -ge 4 -and $arguments[-4] -ceq '-JobId' -and $arguments[-3] -ceq $jobId -and
    $arguments[-2] -ceq '-RequestHash' -and $arguments[-1] -cmatch '^[A-F0-9]{64}$' -and
    $record['workingDirectory'] -ceq $scripts) '调度脚本收到了预期以外的参数或工作目录。'
if ($testElevated) {
    # 已是管理员或 Hyper-V 管理员组成员：直接运行调度脚本，没有管理员提示。
    Check ($arguments.Count -eq 7 -and $arguments[0] -ceq '-NoProfile' -and $arguments[1] -ceq '-File' -and
        $arguments[2] -ceq ('"' + (Join-Path $scripts 'probe-vm-host.ps1') + '"') -and
        $record['filePath'] -like '*\System32\WindowsPowerShell\v1.0\powershell.exe' -and $record['verb'] -eq '') "非提权路径的调度命令不符：$($record['arguments'])"
    Pass 'guest-launch-arguments'
} else {
    # 普通权限：提权对象是现场编译的启动器，管理员提示显示的程序名取自它的程序集属性，参数只有任务号与请求摘要。
    $launcher = Join-Path $fixtureProfile "MomokaProbeVM\launcher\$jobId\Momoka 虚拟机探针.exe"
    Check ($arguments.Count -eq 4 -and $record['filePath'] -ceq $launcher -and $record['verb'] -ceq 'RunAs' -and
        $record['description'] -ceq 'Momoka 虚拟机探针') "提权启动器的路径、程序名或参数不符：$($record['arguments'])"
    Pass 'guest-launch-arguments'
    Check (-not [IO.File]::Exists($launcher)) '调度结束后提权启动器未删除。'
    Pass 'guest-launcher-removed'
}
$job = Get-JobDirectory $jobId
$archive = Join-Path $tree "artifacts\probes\vm-$jobId"
Check ((Test-Path -LiteralPath $job) -and (Test-Path -LiteralPath $archive) -and -not [IO.File]::Exists((Join-Path $job 'kit.zip')) -and
    (Test-Path -LiteralPath (Join-Path $job 'request.json')) -and (Test-Path -LiteralPath (Join-Path $job 'return\status.json'))) '客机任务目录缺少回传或未回收临时验证包。'
Check (@(Get-ChildItem -LiteralPath $archive -Filter '*.png' -File -Recurse).Count -eq 2) '归档应包含回传的截图与原始 PNG 各一份。'
$summary = Read-Json (Join-Path $archive 'summary.json')
$rawLeaf = [IO.Path]::GetFileName($summary.originalRun.directory)
Check ($summary.verdict -eq 'pass' -and $summary.kind -ceq 'probe-gate' -and $summary.originalRun.vmId -ceq $vmId -and
    $summary.sourceDirectory -ceq $summary.originalRun.directory -and $rawLeaf -match '^shell-probe-\d{8}-\d{9}-\d+$' -and
    $summary.originalRun.guestDirectory -match '\\logs\\shell-probe-\d{8}-\d{9}-\d+$' -and
    $summary.originalRun.executable -ceq (Join-Path $publish 'Momoka.exe') -and
    (Test-Path -LiteralPath (Join-Path $archive 'vm\status.json')) -and (Test-Path -LiteralPath (Join-Path $archive 'vm\run.log')) -and
    (Test-Path -LiteralPath (Join-Path $archive 'raw\shell-probe.json')) -and (Test-Path -LiteralPath (Join-Path $archive 'raw\demo.png')) -and
    (Test-Path -LiteralPath (Join-Path $archive 'screens\logs\demo.png'))) '客机归档缺少重判回执、原始日志、截图或客机回执。'
Check ((Get-FileHash -LiteralPath (Join-Path $archive 'raw\shell-probe.json')).Hash -ceq $summary.reportSha256) '归档 raw/ 的报告与回执摘要不符。'
$manifest = [IO.File]::ReadAllLines((Join-Path $archive 'screens.txt'))
Check ($manifest[1] -ceq '原始目录：' -and $manifest[2] -ceq $summary.originalRun.directory -and
    $manifest[3] -ceq ((Join-Path $summary.originalRun.directory 'logs\demo.png') + '  12 字节')) '截图清单未按原始路径列出回传截图。'
Pass 'guest-normal-return'
$run = Invoke-Case 'guest-reanalyze' 'analyze' 'shell' '' $archive
Check ($run.Code -eq 0 -and $run.Text.Contains('结论：通过')) "客机归档无法按原请求重判：$($run.Text)"
Pass 'guest-archive-replays'

# 客机有完整用例红项时照样回传，并按严格模式阻断。
$before = Count-HostRuns
$run = Invoke-Case 'guest-red' 'host-active' 'settings' '' '' -Idle 0 -Set red
Check ($run.Code -eq 1 -and $run.Text.Contains('改在客机 Momoka-Probe 运行')) "客机红项未回传：$($run.Text)"
Assert-NoHostRun $before 'guest-red'
Pass 'guest-red-returned'

# 客机全量沿用 all 预设语义，分区清单与主机展开一致。
$before = Count-HostRuns
$run = Invoke-Case 'guest-all' 'host-active' '' 'all' '' -Idle 0 -Set all
Check ($run.Code -eq 0) "客机全量失败：$($run.Text)"
Assert-NoHostRun $before 'guest-all'
$record = Read-Record $run
$jobId = [regex]::Match($record['arguments'], '-JobId\|([a-f0-9]{32})').Groups[1].Value
$summary = Read-Json (Join-Path $tree "artifacts\probes\vm-$jobId\summary.json")
$sectionSource = Get-Content -LiteralPath (Join-Path $repo 'src/Momoka.Core/Infrastructure/ShellProbeSections.cs') -Raw -Encoding UTF8
$everySection = @([regex]::Matches($sectionSource, 'public const string [A-Za-z]+ = "([^"]+)"') | ForEach-Object { $_.Groups[1].Value } |
    Where-Object { $_ -ne 'search-preview' })
Check ($record['request'].Contains('"selection":"all"') -and $summary.verdict -eq 'pass' -and
    (($summary.sections | Sort-Object) -join ',') -ceq (($everySection | Sort-Object) -join ',')) '客机全量的请求或分区清单不符。'
Pass 'guest-all-profile'

# 显式 -OnGuest 不看空闲读数。
$before = Count-HostRuns
$custom = Join-Path $tree 'artifacts/probes/custom-guest'
$run = Invoke-Case 'on-guest-idle' 'on-guest-idle' 'shell' '' $custom -Idle 600000 -Set green
Check ($run.Code -eq 0 -and $run.Text.Contains('按要求，改在客机')) "显式 -OnGuest 未改派客机：$($run.Text)"
Assert-NoHostRun $before 'on-guest-idle'
Check ([IO.File]::Exists((Join-Path $custom 'vm\status.json'))) '客机忽略了 -ArchiveDirectory。'
Pass 'on-guest-when-idle'

# 取消管理员提示、客机缺失、调度失败或缺少回执：停止且不在本机启动。
$archives = Join-Path $tree 'artifacts/probes'
$archiveCount = @(Get-ChildItem -LiteralPath $archives -Directory).Count
foreach ($scenario in @(
    @{ Name = 'cancel'; Bridge = 'cancel'; Code = 2; Reason = '未启动客机调度'; Exit = 0 },
    @{ Name = 'missing'; Bridge = 'missing'; Code = 2; Reason = 'guest-preflight'; Exit = 0 },
    @{ Name = 'no-return'; Bridge = 'no-return'; Code = 2; Reason = '调度未完成'; Exit = 0 },
    @{ Name = 'bridge-late-failure'; Bridge = 'ok'; Code = 2; Reason = '调度未完成'; Exit = 2 }
)) {
    $before = Count-HostRuns
    $run = Invoke-Case $scenario.Name 'host-active' 'shell' '' '' -Idle 0 -Bridge $scenario.Bridge -BridgeExit ([int]$scenario.Exit)
    Check ($run.Code -eq $scenario.Code -and $run.Text.Contains($scenario.Reason) -and $run.Text.Contains('未在本机运行')) "$($scenario.Name) 的阻断原因不符：$($run.Text)"
    Assert-NoHostRun $before $scenario.Name
    Assert-NoLauncherLeft $run
    Check (@(Get-ChildItem -LiteralPath $archives -Directory).Count -eq $archiveCount -and
        @(Get-ChildItem -LiteralPath (Join-Path $fixtureProfile 'MomokaProbeVM\jobs') -Filter 'kit.zip' -File -Recurse).Count -eq 0) "$($scenario.Name) 不应产生验收归档，且须回收临时验证包。"
    Pass "$($scenario.Name)-stops-without-host"
}

# 篡改与不一致的回传一律阻断。
$result = Copy-GuestResult 'green' 'bad-desktop'
$status = Read-Json (Join-Path $result 'status.json')
$status.desktopAfter.unlocked = $false
[IO.File]::WriteAllText((Join-Path $result 'status.json'), (ConvertTo-Json -InputObject $status -Depth 6), $utf8)
Save-GuestZip 'bad-desktop' $result
$result = Copy-GuestResult 'green' 'status-build'
$status = Read-Json (Join-Path $result 'status.json')
$status.buildSha256 = 'B' * 64
[IO.File]::WriteAllText((Join-Path $result 'status.json'), (ConvertTo-Json -InputObject $status -Depth 6), $utf8)
Save-GuestZip 'status-build' $result
$result = Copy-GuestResult 'green' 'summary-build'
$summary = Read-Json (Join-Path $result 'archive\summary.json')
$summary.originalRun.buildSha256 = 'C' * 64
[IO.File]::WriteAllText((Join-Path $result 'archive\summary.json'), (ConvertTo-Json -InputObject $summary -Depth 6), $utf8)
Save-GuestZip 'summary-build' $result
$result = Copy-GuestResult 'green' 'raw-changed'
[IO.File]::AppendAllText((Join-Path $result 'logs\shell-probe.json'), ' ')
Save-GuestZip 'raw-changed' $result
$result = Copy-GuestResult 'green' 'guest-failure'
$status = Read-Json (Join-Path $result 'status.json')
$status.success = $false; $status.exitCode = 2; $status.error = 'desktop-busy'; $status.stage = 'console'
[IO.File]::WriteAllText((Join-Path $result 'status.json'), (ConvertTo-Json -InputObject $status -Depth 6), $utf8)
Save-GuestZip 'guest-failure' $result
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($craft in @(
    @{ Name = 'zip-escape'; Entry = '../escape.json'; Attributes = 0 },
    @{ Name = 'zip-link'; Entry = 'archive/link.json'; Attributes = [int]0xA1FF0000 }
)) {
    $zip = Join-Path $evidence "$($craft.Name)\evidence.zip"
    $null = New-RegressionOutput $repo (Join-Path $evidence $craft.Name)
    [IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $evidence 'green\result'), $zip, [IO.Compression.CompressionLevel]::Fastest, $false)
    $archiveHandle = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $zipEntry = $archiveHandle.CreateEntry($craft.Entry)
        $zipEntry.ExternalAttributes = $craft.Attributes
        $writer = $zipEntry.Open()
        try { $bytes = [Text.Encoding]::UTF8.GetBytes('{}'); $writer.Write($bytes, 0, $bytes.Length) } finally { $writer.Dispose() }
    } finally { $archiveHandle.Dispose() }
}
foreach ($scenario in @(
    @{ Name = 'bad-desktop'; Bridge = 'ok'; Set = 'bad-desktop'; Reason = '单屏回执不符' },
    @{ Name = 'task-error'; Bridge = 'ok'; Set = 'green'; Reason = '任务退出码'; Task = 2 },
    @{ Name = 'hash-tamper'; Bridge = 'hash-tamper'; Set = 'green'; Reason = '摘要不符' },
    @{ Name = 'foreign-return'; Bridge = 'foreign-return'; Set = 'green'; Reason = '回执与本轮请求不符' },
    @{ Name = 'vm-mismatch'; Bridge = 'ok'; Set = 'green'; Reason = '回执与本轮请求不符'; Vm = '11111111-1111-1111-1111-111111111111' },
    @{ Name = 'zip-escape'; Bridge = 'ok'; Set = 'zip-escape'; Reason = '不允许的条目' },
    @{ Name = 'zip-link'; Bridge = 'ok'; Set = 'zip-link'; Reason = '不允许的条目' },
    @{ Name = 'status-build'; Bridge = 'ok'; Set = 'status-build'; Reason = '显示回执不完整' },
    @{ Name = 'summary-build'; Bridge = 'ok'; Set = 'summary-build'; Reason = '与状态回执不一致' },
    @{ Name = 'raw-changed'; Bridge = 'ok'; Set = 'raw-changed'; Reason = '与归档不一致' },
    @{ Name = 'guest-failure'; Bridge = 'ok'; Set = 'guest-failure'; Reason = '阶段 console：desktop-busy'; Task = 2 }
)) {
    $before = Count-HostRuns
    $returnVm = if ($scenario['Vm']) { $scenario['Vm'] } else { $vmId }
    $task = if ($scenario['Task']) { [int]$scenario['Task'] } else { 0 }
    $run = Invoke-Case $scenario.Name 'host-active' 'shell' '' '' -Idle 0 -Bridge $scenario.Bridge -Set $scenario.Set -Task $task -ReturnVm $returnVm
    Check ($run.Code -eq 2 -and $run.Text.Contains($scenario.Reason) -and $run.Text.Contains('未在本机运行')) "$($scenario.Name) 未按篡改阻断：$($run.Text)"
    Assert-NoHostRun $before $scenario.Name
    Assert-NoLauncherLeft $run
    Check (@(Get-ChildItem -LiteralPath $archives -Directory).Count -eq $archiveCount) "$($scenario.Name) 不应产生验收归档。"
    Pass "$($scenario.Name)-rejected"
}
Check (@(Get-ChildItem -LiteralPath (Join-Path $fixtureProfile 'MomokaProbeVM\jobs') -Filter 'escape.json' -File -Recurse).Count -eq 0) '越界条目被写到了任务目录。'
Pass 'zip-escape-wrote-nothing'

# 部署缺失或版本不一致：在联系调度脚本前拒绝。
$launch = Join-Path $scripts 'launch.ps1'
[IO.File]::Move($launch, "$launch.bak")
try {
    $before = Count-HostRuns
    $run = Invoke-Case 'undeployed' 'host-active' 'shell' '' '' -Idle 0
} finally { [IO.File]::Move("$launch.bak", $launch) }
Check ($run.Code -eq 2 -and $run.Text.Contains('缺少可用的本机 Hyper-V 调度脚本') -and -not [IO.File]::Exists($run.Record)) "部署缺失未被拒绝：$($run.Text)"
Assert-NoHostRun $before 'undeployed'
$bridgePath = Join-Path $scripts 'probe-vm-host.ps1'
[IO.File]::AppendAllText($bridgePath, "`n# stale")
try {
    $before = Count-HostRuns
    $run = Invoke-Case 'stale-bridge' 'host-active' 'shell' '' '' -Idle 0
} finally { Copy-Item -LiteralPath (Join-Path $tools 'probe-vm-host.ps1') -Destination $bridgePath -Force }
Check ($run.Code -eq 2 -and $run.Text.Contains('版本不一致') -and -not [IO.File]::Exists($run.Record)) "部署版本不一致未被拒绝：$($run.Text)"
Assert-NoHostRun $before 'stale-bridge'
Pass 'deployment-checked-before-launch'
Check (@(Get-ChildItem -LiteralPath (Join-Path $fixtureProfile 'MomokaProbeVM\launcher') -Filter '*.exe' -File -Recurse -ErrorAction SilentlyContinue).Count -eq 0) '前面的改派场景留下了提权启动器。'
Pass 'no-launcher-left-behind'

# 本机调度脚本按摘要、大小和形状核对请求，拒绝链接与被改写的请求。
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'probe-vm-host.ps1'), [ref]$tokens, [ref]$errors)
foreach ($name in 'Assert-JobPath', 'Read-ProbeVmRequest', 'Write-ProbeVmReturn') {
    $node = $ast.Find({ param($item)
        $item -is [Management.Automation.Language.FunctionDefinitionAst] -and $item.Name -eq $name
}, $false)
    . ([scriptblock]::Create($node.Extent.Text))
}
$requestRoot = New-RegressionOutput $repo (Join-Path $work 'requests')
function New-RequestFixture([string]$Name, [string]$Selection = 'shell', [int]$Wait = 600) {
    $dir = New-RegressionOutput $repo (Join-Path $requestRoot $Name)
    [IO.File]::WriteAllText((Join-Path $dir 'kit.zip'), 'kit')
    [IO.File]::WriteAllText((Join-Path $dir 'files.json'), '[]')
    $request = [ordered]@{ version = 1; selection = $Selection; waitSeconds = $Wait
        archiveHash = (Get-FileHash -LiteralPath (Join-Path $dir 'kit.zip')).Hash
        manifestHash = (Get-FileHash -LiteralPath (Join-Path $dir 'files.json')).Hash }
    [IO.File]::WriteAllText((Join-Path $dir 'request.json'), (ConvertTo-Json -InputObject $request -Compress))
    return $dir
}
function Get-RequestDigest([string]$Dir) { return (Get-FileHash -LiteralPath (Join-Path $Dir 'request.json')).Hash }
function Assert-RequestRejected([string]$Case, [string]$Reason, [scriptblock]$Action) {
    $rejected = $false
    try { $null = & $Action } catch {
        if (-not $_.Exception.Message.EndsWith($Reason)) { throw }
        $rejected = $true
    }
    Check $rejected "请求校验未拒绝：$Case"
    Pass "request-$Case"
}
$valid = New-RequestFixture 'valid'
$job = Read-ProbeVmRequest $valid (Get-RequestDigest $valid)
Check ($job.selection -ceq 'shell' -and $job.waitSeconds -eq 600) '合法请求未通过校验。'
Pass 'request-valid'
$changed = New-RequestFixture 'changed'
$digest = Get-RequestDigest $changed
[IO.File]::AppendAllText((Join-Path $changed 'request.json'), ' ')
Assert-RequestRejected 'changed' 'request-hash' { Read-ProbeVmRequest $changed $digest }
$oversize = New-RequestFixture 'oversize'
[IO.File]::WriteAllText((Join-Path $oversize 'request.json'), (' ' * 8193))
Assert-RequestRejected 'oversize' 'request-hash' { Read-ProbeVmRequest $oversize (Get-RequestDigest $oversize) }
foreach ($shape in @(
    @{ Name = 'upper'; Selection = 'Shell' }, @{ Name = 'traversal'; Selection = '../x' }, @{ Name = 'comma'; Selection = 'shell,,' }
)) {
    $dir = New-RequestFixture $shape.Name $shape.Selection
    Assert-RequestRejected $shape.Name 'request-invalid' { Read-ProbeVmRequest $dir (Get-RequestDigest $dir) }
}
$negative = New-RequestFixture 'negative' 'shell' -1
Assert-RequestRejected 'negative' 'request-invalid' { Read-ProbeVmRequest $negative (Get-RequestDigest $negative) }
$mismatch = New-RequestFixture 'mismatch'
[IO.File]::WriteAllText((Join-Path $mismatch 'kit.zip'), 'changed')
Assert-RequestRejected 'mismatch' 'request-invalid' { Read-ProbeVmRequest $mismatch (Get-RequestDigest $mismatch) }
$linked = New-RequestFixture 'linked'
[IO.File]::Move((Join-Path $linked 'request.json'), (Join-Path $linked 'original.txt'))
$null = New-Item -ItemType HardLink -Path (Join-Path $linked 'request.json') -Target (Join-Path $linked 'original.txt')
Assert-RequestRejected 'linked' 'job-link' { Read-ProbeVmRequest $linked (Get-RequestDigest $linked) }

# Windows PowerShell 5.1 与 PowerShell 7 的 JSON 整数类型不同，长整型退出码不能掩盖请求不匹配。
. (Join-Path $PSScriptRoot 'probe-vm.ps1')
$sampleJob = New-RegressionOutput $repo (Join-Path $work 'receipt-long')
[IO.File]::WriteAllText("$sampleJob\evidence.zip", 'test')
$hash = (Get-FileHash -LiteralPath "$sampleJob\evidence.zip").Hash
[IO.File]::WriteAllText("$sampleJob\return.json", (ConvertTo-Json -InputObject @{
    vmId = $vmId; request = '0' * 64; digest = $hash; taskCode = 2147483648L }))
Assert-RequestRejected 'long-receipt' '客机回执与本轮请求不符。' { Read-ProbeVmReturn $sampleJob ('A' * 64) }
$remoteJob = New-RegressionOutput $repo (Join-Path $work 'receipt-remote')
[IO.File]::WriteAllText("$remoteJob\evidence.zip", 'test')
$decorated = Add-Member -InputObject $hash -MemberType NoteProperty -Name PSComputerName -Value fixture -PassThru
Write-ProbeVmReturn $remoteJob $vmId ('A' * 64) $decorated 0
$remoteReceipt = Read-ProbeVmReturn $remoteJob ('A' * 64)
Check ($remoteReceipt.digest -is [string] -and $remoteReceipt.digest -ceq $hash -and
    -not [IO.File]::ReadAllText("$remoteJob\return.json").Contains('PSComputerName')) '远程摘要附加信息混入回执。'
Pass 'remote-digest-roundtrip'
$longWait = New-RequestFixture 'long-wait' 'Shell'
[IO.File]::WriteAllText("$longWait\request.json", [IO.File]::ReadAllText("$longWait\request.json").Replace('"waitSeconds":600','"waitSeconds":2147483648'))
Assert-RequestRejected 'long-wait' 'request-invalid' { Read-ProbeVmRequest $longWait (Get-RequestDigest $longWait) }

# 提权启动器本身（不触发管理员提示，直接运行）：程序名取自程序集属性，只运行摘要一致的本机调度脚本并透传退出码，
# 参数不符或脚本被改动时拒绝运行。
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'probe-vm.ps1'), [ref]$tokens, [ref]$errors)
foreach ($name in 'New-ProbeVmLauncher', 'Remove-ProbeVmLauncher') {
    $node = $ast.Find({ param($item)
        $item -is [Management.Automation.Language.FunctionDefinitionAst] -and $item.Name -eq $name
    }, $false)
    . ([scriptblock]::Create($node.Extent.Text))
}
$template = Join-Path $PSScriptRoot 'probe-vm-launcher.cs'
# 目录名带空格，核对启动器给脚本路径加了引号。
$launcherProfile = Join-Path $work 'launcher profile'
$launcherScripts = New-RegressionOutput $repo (Join-Path $launcherProfile 'MomokaProbeVM\scripts')
$launcherBridge = Join-Path $launcherScripts 'probe-vm-host.ps1'
$stubBridge = 'param($JobId, $RequestHash)' + "`n" +
    '[IO.File]::WriteAllText("$PSScriptRoot\ran.txt", "$JobId|$RequestHash")' + "`n" + 'exit 7' + "`n"
[IO.File]::WriteAllText($launcherBridge, $stubBridge, $utf8)
$marker = Join-Path $launcherScripts 'ran.txt'
$launcherExe = Join-Path $launcherProfile 'MomokaProbeVM\launcher\direct.exe'
$jobId = [guid]::NewGuid().ToString('N')
$requestHash = 'A1' * 32
$local = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = $launcherProfile
    $null = New-ProbeVmLauncher $template $launcherBridge $launcherExe
    $launcherHash = (Get-FileHash -LiteralPath $launcherExe).Hash
    $version = (Get-Item -LiteralPath $launcherExe).VersionInfo
    Check ($version.FileDescription -ceq 'Momoka 虚拟机探针' -and $version.ProductName -ceq 'Momoka' -and
        $version.CompanyName -ceq 'Momoka') '管理员提示显示的程序名不是 Momoka 虚拟机探针。'
    Pass 'launcher-named'
    if ($PSVersionTable.PSEdition -eq 'Core') { Pass 'pwsh-launcher-compiled' }
    & $launcherExe -JobId $jobId -RequestHash $requestHash
    Check ($LASTEXITCODE -eq 7 -and [IO.File]::Exists($marker) -and
        [IO.File]::ReadAllText($marker) -ceq "$jobId|$requestHash") '启动器未按原样运行调度脚本或未透传退出码。'
    Pass 'launcher-runs-bridge'
    Remove-Item -LiteralPath $marker
    $rejected = $true
    foreach ($bad in @(@(), @('-JobId', 'XYZ', '-RequestHash', $requestHash),
        @('-JobId', $jobId, '-RequestHash', $requestHash.ToLower()),
        @('-JobId', $jobId, '-RequestHash', $requestHash, 'extra'))) {
        & $launcherExe @bad
        if ($LASTEXITCODE -ne 2 -or [IO.File]::Exists($marker)) { $rejected = $false }
    }
    Check $rejected '启动器接受了非法参数或运行了调度脚本。'
    Pass 'launcher-rejects-arguments'
    [IO.File]::AppendAllText($launcherBridge, "`n# changed")
    & $launcherExe -JobId $jobId -RequestHash $requestHash
    Check ($LASTEXITCODE -eq 2 -and -not [IO.File]::Exists($marker)) '调度脚本被改动后启动器仍运行了它。'
    Pass 'launcher-refuses-changed-bridge'
    [IO.File]::Delete($launcherBridge)
    & $launcherExe -JobId $jobId -RequestHash $requestHash
    Check ($LASTEXITCODE -eq 2) '缺少调度脚本时启动器未拒绝。'
    Pass 'launcher-missing-bridge'
    [IO.File]::WriteAllText($launcherBridge, $stubBridge, $utf8)
    $badTemplate = Join-Path $work 'bad-launcher.cs'
    [IO.File]::WriteAllText($badTemplate, 'class C { static void Main() {} }')
    $reason = ''
    try { $null = New-ProbeVmLauncher $badTemplate $launcherBridge (Join-Path $launcherProfile 'MomokaProbeVM\launcher\other.exe') }
    catch { $reason = $_.Exception.Message }
    Check ($reason -match '模板无效' -and -not [IO.File]::Exists((Join-Path $launcherProfile 'MomokaProbeVM\launcher\other.exe'))) '模板缺少摘要占位符时不应编译启动器。'
    $reason = ''
    try { $null = New-ProbeVmLauncher $template $launcherBridge $launcherExe } catch { $reason = $_.Exception.Message }
    Check ($reason -match '已存在' -and (Get-FileHash -LiteralPath $launcherExe).Hash -ceq $launcherHash) '编译不得覆盖已有的提权启动器。'
    Remove-ProbeVmLauncher $launcherExe
    Check (-not [IO.File]::Exists($launcherExe)) '提权启动器未删除。'
    Pass 'launcher-template-and-path-checked'
} finally { $env:LOCALAPPDATA = $local }

[IO.File]::WriteAllText((Join-Path $batch 'results.json'), (ConvertTo-Json -InputObject $cases.ToArray()) + "`n", $utf8)
Remove-RegressionFixture $batch $work
Write-Output "通过客机改派模拟（$($cases.Count) 项），未调用 Hyper-V 或启动应用。"
