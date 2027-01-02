# 主机默认沿用本机桌面；检测到用户正在使用时改派离线客机 Momoka-Probe。客机标记本身不授予本地执行权。
$probeVmId = [guid]'e697ddf2-88e0-4680-b235-5959c5e76b27'
$probeVmIdleMilliseconds = 120000

function Test-ProbeVmGuest {
    if (-not $env:MOMOKA_VM_GUEST_ID) { return $false }
    $expected = [guid]::ParseExact($env:MOMOKA_VM_GUEST_ID, 'D')
    $machine = Get-CimInstance -ClassName Win32_ComputerSystem
    $identity = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters'
    if ($expected -eq [guid]::Empty -or $machine.Manufacturer -ne 'Microsoft Corporation' -or
        $machine.Model -ne 'Virtual Machine' -or -not $machine.HypervisorPresent -or
        [guid]$identity.VirtualMachineId -ne $expected) { throw '探针客机身份不匹配。' }
    return $true
}

function Get-ProbeVmHostIdle {
    if (-not ('MomokaHostInput' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MomokaHostInput {
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
    // Windows 只提供最近一次输入时间，无法区分真人和探针输入。
    public static uint Classify(uint last, uint now) {
        int elapsed = unchecked((int)(now - last));
        return elapsed < 0 ? 0U : (uint)elapsed;
    }
    public static uint Idle() {
        var info = new LastInput { Size = 8 };
        if (!GetLastInputInfo(ref info)) return 0;
        return Classify(info.Tick, unchecked((uint)Environment.TickCount));
    }
}
'@
    }
    return [MomokaHostInput]::Idle()
}

# 返回是否改派客机：显式开关优先，否则按用户是否正在使用本机判断。
function Test-ProbeVmRequested([Collections.IDictionary]$Options) {
    if ($Options['OnGuest']) { return $true }
    if ($Options['OnHost']) { return $false }
    return (Get-ProbeVmHostIdle) -lt $probeVmIdleMilliseconds
}

function Get-ProbeVmBridge([string]$HomeDirectory) {
    . (Join-Path $PSScriptRoot 'regression-output.ps1')
    $bridge = Join-Path $HomeDirectory 'scripts\probe-vm-host.ps1'
    Assert-RegressionDirectory (Split-Path $bridge -Parent)
    foreach ($name in 'run-probes','reclaim-space','guest-connection','kit','launch','probe-vm-host') {
        $path = Join-Path $HomeDirectory "scripts\$name.ps1"
        if (-not [IO.File]::Exists($path) -or (Get-Item -LiteralPath $path -Force).LinkType -or
            ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "缺少可用的本机 Hyper-V 调度脚本 $name.ps1。请检查 MomokaProbeVM 部署。"
        }
    }
    if ((Get-FileHash -LiteralPath $bridge).Hash -cne (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'probe-vm-host.ps1')).Hash) {
        throw '本机调度脚本与工作树版本不一致。请核对后更新本机部署。'
    }
    return $bridge
}

# 现场编译本轮的提权启动器。程序集属性决定管理员提示里显示的程序名，本机调度脚本的摘要编入其中，用完即删。
function New-ProbeVmLauncher([string]$Template, [string]$Bridge, [string]$Path) {
    $source = [IO.File]::ReadAllText($Template)
    if (-not $source.Contains('__BRIDGE_SHA256__')) { throw '提权启动器模板无效。' }
    Assert-RegressionDirectory (Split-Path $Path -Parent)
    if ([IO.File]::Exists($Path)) { throw '提权启动器已存在。' }
    [IO.Directory]::CreateDirectory((Split-Path $Path -Parent)) | Out-Null
    $source = $source.Replace('__BRIDGE_SHA256__', (Get-FileHash -LiteralPath $Bridge).Hash)
    if ($PSVersionTable.PSEdition -eq 'Core') {
        # PowerShell 7 不支持输出 EXE。只在普通权限下交给系统自带的 Windows PowerShell 编译。
        $compiler = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        & $compiler -NoProfile -NonInteractive -Command {
            param($text, $output)
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            Add-Type -TypeDefinition $text -OutputAssembly $output -OutputType ConsoleApplication
        } -Args $source, $Path
        if ($LASTEXITCODE -or -not [IO.File]::Exists($Path)) { throw '无法编译虚拟机探针启动器。' }
    } else {
        Add-Type -TypeDefinition $source -OutputAssembly $Path -OutputType ConsoleApplication
    }
    return $Path
}

function Remove-ProbeVmLauncher([string]$Path) {
    try { Remove-Item -LiteralPath $Path -ErrorAction Stop }
    catch { Write-Warning "提权启动器未能删除（可能仍在运行，可稍后手动删除）：$Path" }
}

function Start-ProbeVmBridge([string]$HomeDirectory, [string]$JobId, [string]$RequestHash) {
    # 调度进程只加载本机部署的脚本，不接受工作树路径、任意命令或账号信息。
    $bridge = Join-Path $HomeDirectory 'scripts\probe-vm-host.ps1'
    $parameters = @{
        FilePath = (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe')
        ArgumentList = @('-NoProfile','-File',('"' + $bridge + '"'),'-JobId',$JobId,'-RequestHash',$RequestHash)
        WorkingDirectory = (Split-Path $bridge -Parent); PassThru = $true; WindowStyle = 'Hidden'
    }
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    # 已是管理员或 Hyper-V 管理员组成员时无需提权；其余情况保留 Windows 管理员提示。
    $elevate = -not ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
        $principal.IsInRole([Security.Principal.SecurityIdentifier]::new('S-1-5-32-578')))
    $launcher = $null
    try {
        if ($elevate) {
            # 提权的是现场编译的启动器而非 PowerShell：提示里显示“Momoka 虚拟机探针”，调度脚本摘要不符时它拒绝运行。
            $launcher = New-ProbeVmLauncher (Join-Path $PSScriptRoot 'probe-vm-launcher.cs') $bridge (Join-Path $HomeDirectory "launcher\$JobId\Momoka 虚拟机探针.exe")
            $parameters.FilePath = $launcher
            $parameters.Verb = 'RunAs'
            $parameters.ArgumentList = @('-JobId', $JobId, '-RequestHash', $RequestHash)
            Write-Host '正在连接 Momoka-Probe。请确认 Windows 管理员提示（程序名：Momoka 虚拟机探针）。'
        }
        Write-Host '若客机已配置自动登录，请等待桌面就绪。若出现连接窗口，用基本会话登录，看到桌面后关闭窗口。'
        $process = Start-Process @parameters
        try {
            while (-not $process.WaitForExit(500)) { continue }
            return $process.ExitCode
        } finally { $process.Dispose() }
    } finally {
        if ($launcher) {
            Remove-ProbeVmLauncher $launcher
            try { [IO.Directory]::Delete([IO.Path]::GetDirectoryName($launcher)) }
            catch { Write-Verbose '临时启动器目录非空或仍被占用。' }
        }
    }
}

function New-ProbeVmJob([string]$HomeDirectory, [string]$JobId) {
    $jobs = Join-Path $HomeDirectory 'jobs'
    Assert-RegressionDirectory $jobs
    if ([IO.DriveInfo]::new($jobs.Substring(0, 3)).DriveType -ne 'Fixed') { throw '客机任务目录须位于本机固定磁盘。' }
    $job = Join-Path $jobs $JobId
    if ([IO.Directory]::Exists($job) -or [IO.File]::Exists($job)) { throw '客机任务目录已存在。' }
    [IO.Directory]::CreateDirectory($job) | Out-Null
    return $job
}

function Read-ProbeVmReturn([string]$JobDirectory, [string]$RequestHash) {
    $path = Join-Path $JobDirectory 'return.json'
    $item = Get-Item -LiteralPath $path -Force
    if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt 4096) { throw '客机回执大小异常。' }
    $bytes = [IO.File]::ReadAllBytes($path)
    $receipt = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($bytes))
    if ($receipt.vmId -cne $probeVmId.ToString() -or $receipt.request -cne $RequestHash -or
        $receipt.digest -isnot [string] -or $receipt.digest -cnotmatch '^[0-9A-F]{64}\z' -or ($receipt.taskCode -isnot [int] -and $receipt.taskCode -isnot [long])) {
        throw '客机回执与本轮请求不符。'
    }
    $zip = Join-Path $JobDirectory 'evidence.zip'
    if (-not [IO.File]::Exists($zip) -or (Get-FileHash -LiteralPath $zip).Hash -cne $receipt.digest) {
        throw '客机回传包与回执摘要不符。'
    }
    return $receipt
}

# 只解压客机执行器约定的报告、截图与回执，拒绝越界、链接、重复与覆盖。
function Expand-ProbeVmReturn([string]$Zip, [string]$Destination) {
    Assert-RegressionDirectory $Destination
    if ([IO.Directory]::Exists($Destination) -or [IO.File]::Exists($Destination)) { throw '回传解压目录必须是新目录。' }
    $item = Get-Item -LiteralPath $Zip -Force
    if ($item.PSIsContainer -or $item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt 1GB) {
        throw '客机回传包必须是 1 GB 以内的普通文件。'
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $total = 0L
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $entries = @($archive.Entries)
        foreach ($entry in $entries) {
            $name = $entry.FullName.Replace('\', '/')
            $unixType = ($entry.ExternalAttributes -shr 16) -band 0xf000
            if ($name -cnotmatch '^(?:status\.json|(?:(?:archive|logs)(?:/[a-zA-Z0-9_.-]+)*/)(?:[a-zA-Z0-9_.-]+\.(?:json|png|txt))?)$' -or
                $name -match '(^|/)\.{1,2}(/|$)|[. ](/|$)' -or ($entry.ExternalAttributes -band 0x400) -or
                $unixType -notin 0, 0x8000 -or -not $names.Add($name)) { throw '客机回传包含不允许的条目。' }
            $total += $entry.Length
            if ($total -gt 1GB) { throw '客机回传包解压后过大。' }
        }
        [IO.Directory]::CreateDirectory($Destination) | Out-Null
        foreach ($entry in $entries) {
            $file = Join-Path $Destination ($entry.FullName.Replace('/', '\'))
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
            if ($entry.FullName.EndsWith('/')) { continue }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $false)
        }
    } finally { $archive.Dispose() }
}

function Read-ProbeVmStatus([string]$Returned, [string]$Selection, [string]$BuildHash) {
    $path = Join-Path $Returned 'status.json'
    if ((Get-Item -LiteralPath $path).Length -gt 65536) { throw '客机状态回执过大。' }
    $status = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($path))
    if ($status.success -isnot [bool] -or $status.stage -cnotmatch '^[a-z][a-z-]{0,36}$' -or
        [string]$status.error -cnotmatch '^(?:[a-z][a-z-]{0,36})?$') { throw '客机状态回执无效。' }
    if (-not $status.success) { throw "客机探针未完成（阶段 $($status.stage)：$($status.error)）。" }
    if ($status.stage -cne 'complete' -or $status.error -or $status.exitCode -ne 0 -or $status.vmId -cne $probeVmId.ToString() -or $status.mode -cne $Selection -or
        $status.gateExitCode -notin 0, 1 -or $status.buildSha256 -cne $BuildHash -or $status.total -lt 1 -or
        $status.displayBefore -notin 0,1,2 -or $status.displayReleased -isnot [bool] -or -not $status.displayReleased -or $status.displayAtEntry -ne 1 -or
        $status.displayAfter -ne 1 -or ($status.displayBefore -eq 0 -and
            ($status.wakePointerRestored -isnot [bool] -or -not $status.wakePointerRestored))) { throw '客机显示回执不完整。' }
    foreach ($view in @($status.desktop, $status.desktopAfter)) {
        if ($view.interactive -isnot [bool] -or -not $view.interactive -or $view.session -le 0 -or
            $view.console -ne $view.session -or $view.remote -ne 0 -or $view.unlocked -isnot [bool] -or
            -not $view.unlocked -or $view.monitors -ne 1 -or $view.width -ne 1920 -or
            $view.height -ne 1080 -or $view.dpi -ne 96) { throw '客机控制台或单屏回执不符。' }
    }
    if (($Selection -eq 'all' -or 'shell' -in ($Selection -split ',')) -and
        ($status.darkAtEntry -ne $true -or $status.themeRestored -ne $true)) { throw '客机主题未复原。' }
    return $status
}

# 客机原始日志不在本机。按原目录名镜像一份，供重判、截图清单和分析脚本按原始路径读取。
function New-ProbeVmRawDirectory([string]$Returned, [string]$JobDirectory, $Status, [string[]]$Selected) {
    $archive = Join-Path $Returned 'archive'
    foreach ($name in 'summary.json','screen.txt','shell-probe.json','shell-probe-scope.txt') {
        if (-not [IO.File]::Exists((Join-Path $archive $name))) { throw "客机归档缺少 $name。" }
    }
    $summary = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText((Join-Path $archive 'summary.json')))
    $run = $summary.originalRun
    if ($summary.kind -ne 'probe-gate' -or $summary.schemaVersion -ne 2 -or
        [IO.Path]::GetFileName([string]$run.directory) -cnotmatch ('^shell-probe-\d{8}-\d{9}-' + [int]$run.processId + '$')) {
        throw '客机归档不是有效的探针门禁回执。'
    }
    if (($summary.sections -join ',') -cne ($Selected -join ',') -or $summary.hostExitCode -ne $Status.gateExitCode -or
        $run.exitCode -ne $Status.gateExitCode -or $run.buildSha256 -cne $Status.buildSha256 -or
        $summary.total -ne $Status.total -or $summary.failed -ne $Status.failed -or $summary.passed -ne $Status.passed -or
        $summary.strict -ne $true -or $summary.hostFailure -or $summary.screenFailure) { throw '客机归档与状态回执不一致。' }
    $raw = Join-Path $JobDirectory ([IO.Path]::GetFileName([string]$run.directory))
    if ([IO.Directory]::Exists($raw)) { throw '客机原始日志镜像目录已存在。' }
    $logs = Join-Path $raw 'logs'
    [IO.Directory]::CreateDirectory($logs) | Out-Null
    [IO.File]::Copy((Join-Path $archive 'summary.json'), (Join-Path $raw 'summary.json'))
    [IO.File]::Copy((Join-Path $archive 'screen.txt'), (Join-Path $raw 'screen.txt'))
    $sources = @((Join-Path $Returned 'logs'))
    if ([IO.Directory]::Exists((Join-Path $archive 'screens\logs'))) { $sources += (Join-Path $archive 'screens\logs') }
    foreach ($source in $sources) {
        foreach ($file in Get-ChildItem -LiteralPath $source -File -Recurse -Force) {
            if ($file.LinkType -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '客机回传包含链接。' }
            $target = Join-Path $logs $file.FullName.Substring($source.Length + 1)
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            if ([IO.File]::Exists($target)) { throw '客机回传包含重名文件。' }
            [IO.File]::Copy($file.FullName, $target)
        }
    }
    foreach ($name in 'shell-probe.json','shell-probe-scope.txt') {
        if (-not [IO.File]::Exists((Join-Path $logs $name)) -or
            (Get-FileHash -LiteralPath (Join-Path $logs $name)).Hash -cne (Get-FileHash -LiteralPath (Join-Path $archive $name)).Hash) {
            throw "客机原始 $name 与归档不一致。"
        }
    }
    return $raw
}

function Write-ProbeVmRunLog([string]$JobDirectory) {
    $path = Join-Path $JobDirectory 'run.log'
    if (-not [IO.File]::Exists($path)) { Write-Host '调度脚本未产生日志。'; return }
    Get-Content -LiteralPath $path -Tail 8 -Encoding UTF8 | ForEach-Object { Write-Host "  $_" }
}

function Remove-ProbeVmKit([string]$Path, [string]$Hash) {
    if (-not [IO.File]::Exists($Path)) { return }
    try {
        $item = Get-Item -LiteralPath $Path -Force
        if ($item.PSIsContainer -or $item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ($Hash -and (Get-FileHash -LiteralPath $Path).Hash -cne $Hash)) { throw 'changed' }
        Remove-Item -LiteralPath $Path
    } catch { Write-Warning "临时验证包未回收：$Path" }
}

# 客机归档附带调度与显示回执；原始日志与 PNG 另存 raw/，供性能和海报分析脚本读取。
function Write-ProbeVmReceipts($Evidence, [string]$Archive) {
    $vm = $Evidence.VmEvidence
    $folder = Join-Path $Archive 'vm'
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $copies = [ordered]@{
        'status.json' = (Join-Path $vm.Returned 'status.json'); 'return.json' = $vm.ReturnJson
        'run.log' = $vm.RunLog; 'request.json' = $vm.Request
        'guest-summary.json' = (Join-Path $vm.Returned 'archive\summary.json')
        'guest-screens.txt' = (Join-Path $vm.Returned 'archive\screens.txt')
    }
    foreach ($name in $copies.Keys) {
        if ([IO.File]::Exists($copies[$name])) { Copy-Item -LiteralPath $copies[$name] -Destination (Join-Path $folder $name) }
    }
    $raw = Join-Path $Archive 'raw'
    $logs = Join-Path $vm.Raw 'logs'
    foreach ($file in Get-ChildItem -LiteralPath $logs -File -Recurse -Force) {
        $target = Join-Path $raw $file.FullName.Substring($logs.Length + 1)
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target
    }
}

# 普通权限的主机流程：核验并封包本树验证件，经本机部署的调度脚本送入客机，回传后在本机重判。
function Invoke-ProbeVm([Collections.IDictionary]$Options) {
    . (Join-Path $PSScriptRoot 'regression-output.ps1')
    . (Join-Path $PSScriptRoot 'probe-vm-kit.ps1')
    if ($Options['DualScreen']) { throw '客机 Momoka-Probe 为单屏，不支持 -DualScreen。' }
    if ([int]$Options['Screen'] -ne 0) { throw '客机 Momoka-Probe 为单屏，只接受默认主屏（-Screen 0）。' }
    $selected = @(Resolve-Selection $Options)
    $selection = if ($selected.Count -eq $allSections.Count) { 'all' } else { $selected -join ',' }
    $label = if ($Options['Profile']) { $Options['Profile'] } else { ($selected -join '-') }
    $target = if ($Options['Exe']) { [IO.Path]::GetFullPath($Options['Exe']) } else { $defaultProbeExe }
    Assert-ProbeVmTarget $root $target
    Assert-ProbeExecutable $target
    $build = Get-ProbeBuild $target
    $homeDirectory = Join-Path $env:LOCALAPPDATA 'MomokaProbeVM'
    $null = Get-ProbeVmBridge $homeDirectory
    $jobId = [guid]::NewGuid().ToString('N')
    $jobDirectory = New-ProbeVmJob $homeDirectory $jobId
    $kit = $null
    try {
        $reason = if ($Options['OnGuest']) { '按要求' } else { '检测到正在使用本机' }
        Write-Host "$reason，改在客机 Momoka-Probe 运行：$selection。任务目录：$jobDirectory"
        $kit = New-ProbeVmKit $root $target $build.Hash $jobDirectory $selected
        $requestPath = Join-Path $jobDirectory 'request.json'
        $request = [ordered]@{ version = 1; selection = $selection; waitSeconds = [int]$WaitSeconds
            archiveHash = $kit.ArchiveHash; manifestHash = $kit.ManifestHash }
        [IO.File]::WriteAllText($requestPath, (ConvertTo-Json -InputObject $request -Compress), $utf8)
        $requestHash = (Get-FileHash -LiteralPath $requestPath).Hash
        try { $bridgeCode = Start-ProbeVmBridge $homeDirectory $jobId $requestHash }
        catch { throw "未启动客机调度（管理员提示被取消、提权失败或启动器不可用）：$($_.Exception.Message)" }
        $returnPath = Join-Path $jobDirectory 'return.json'
        if ($bridgeCode -ne 0 -or -not [IO.File]::Exists($returnPath)) {
            Write-ProbeVmRunLog $jobDirectory
            throw "客机 Momoka-Probe 调度未完成（退出码 $bridgeCode）。日志：$jobDirectory\run.log"
        }
        $returnedJob = Read-ProbeVmReturn $jobDirectory $requestHash
        $returned = Join-Path $jobDirectory 'return'
        Expand-ProbeVmReturn (Join-Path $jobDirectory 'evidence.zip') $returned
        $status = Read-ProbeVmStatus $returned $selection $kit.BuildHash
        if ($returnedJob.taskCode -ne $status.exitCode) { throw '客机任务退出码与状态回执不一致。' }
        $raw = New-ProbeVmRawDirectory $returned $jobDirectory $status $selected
        $evidence = Read-ProbeEvidence $raw $selected -Replay
        $run = $evidence.OriginalRun
        if ($evidence.Checks.Count -ne $status.total -or $evidence.Failed.Count -ne $status.failed -or
            $evidence.Checks.Count - $evidence.Failed.Count -ne $status.passed) { throw '客机检查数量与原始报告不符。' }
        if ((Get-ProbeBuild $target).Hash -cne $build.Hash -or $run.executableSha256 -cne $build.Exe -or $run.assemblySha256 -cne $build.Assembly -or
            $run.buildSha256 -cne $build.Hash) { throw '客机运行的验证件与本树当前构建不一致，请重新发起探针。' }
        if ($evidence.ScreenActual -cnotmatch '^主窗口开在第 1 块屏幕（共 1 块，主屏）' -or
            $evidence.Screen -notlike '*--screen=-2*' -or -not $evidence.ScreenMatches) { throw '客机回执缺少单屏主屏记录。' }
        $receipt = [ordered]@{}
        foreach ($property in $run.PSObject.Properties) { $receipt[$property.Name] = $property.Value }
        $receipt.directory = $raw
        $receipt.guestDirectory = $run.directory
        $receipt.executable = $target
        $receipt.vmId = $probeVmId.ToString()
        $evidence | Add-Member -NotePropertyName VmStatus -NotePropertyValue $status
        $evidence | Add-Member -NotePropertyName VmEvidence -NotePropertyValue @{
            Returned = $returned; Raw = $raw; ReturnJson = $returnPath; RunLog = (Join-Path $jobDirectory 'run.log'); Request = $requestPath }
        $CopyScreenshots = $true
        if (-not $ArchiveDirectory) { $ArchiveDirectory = Join-Path $root "artifacts/probes/vm-$jobId" }
        Assert-RegressionDirectory ([IO.Path]::GetFullPath($ArchiveDirectory))
        return Invoke-Analysis $evidence $label ([pscustomobject]$receipt)
    } finally {
        # 核验后回收本轮临时包；请求、日志与回传保留作失败现场。
        Remove-ProbeVmKit (Join-Path $jobDirectory 'kit.zip') $(if ($kit) { $kit.ArchiveHash } else { '' })
    }
}
