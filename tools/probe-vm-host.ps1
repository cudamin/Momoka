#requires -Version 5.1
# 经审查后单独安装到本机 MomokaProbeVM\scripts。在用户确认的管理员进程里只加载同目录的本机工具。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}\z')][string]$JobId,
    [Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}\z')][string]$RequestHash
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-JobPath([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    do {
        if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'job-link' }
        if ($item -is [IO.FileInfo]) { $item = $item.Directory } else { $item = $item.Parent }
    } while ($item)
}

function Read-ProbeVmRequest([string]$Directory, [string]$Digest) {
    foreach ($name in 'request.json','files.json','kit.zip') { Assert-JobPath "$Directory\$name" }
    $path = "$Directory\request.json"
    if ((Get-Item -LiteralPath $path).Length -gt 8192 -or (Get-FileHash -LiteralPath $path).Hash -cne $Digest) {
        throw 'request-hash'
    }
    $job = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($path))
    if ($job.version -ne 1 -or $job.selection -isnot [string] -or $job.selection.Length -gt 4096 -or
        $job.selection -cnotmatch '^[a-z][a-z0-9-]*(,[a-z][a-z0-9-]*)*\z' -or
        ($job.waitSeconds -isnot [int] -and $job.waitSeconds -isnot [long]) -or
        $job.waitSeconds -lt 0 -or $job.waitSeconds -gt 86400 -or
        $job.archiveHash -cne (Get-FileHash -LiteralPath "$Directory\kit.zip").Hash -or
        $job.manifestHash -cne (Get-FileHash -LiteralPath "$Directory\files.json").Hash) { throw 'request-invalid' }
    return $job
}

function Enter-ProbeVmLock([string]$Path, [int]$Seconds) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { return [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'None') }
        catch [IO.IOException] {
            if (($_.Exception.HResult -band 0xffff) -ne 32) { throw }
            if ($timer.Elapsed.TotalSeconds -ge $Seconds) { throw 'vm-busy' }
            Start-Sleep -Milliseconds 250
        }
    } while ($true)
}

# 脚本块只通过已验证的 PowerShell Direct 会话发送到客机。清单路径不得跳出本次解压目录。
$startProbeTask = {
    param($baseDir, $name, $vm, $selection, $waitSeconds, $archiveHash, $manifestHash)
    $ErrorActionPreference = 'Stop'
    if ($selection -cnotmatch '^[a-z][a-z0-9-]*(,[a-z][a-z0-9-]*)*\z' -or
        $name -cnotmatch '^MomokaProbe-[a-f0-9]{10}-1\z' -or
        $baseDir -ne (Join-Path $env:USERPROFILE ('mp-' + $name.Substring(12,10))) -or
        (Get-FileHash -LiteralPath "$baseDir\kit.zip").Hash -cne $archiveHash -or
        (Get-FileHash -LiteralPath "$baseDir\files.json").Hash -cne $manifestHash) { throw 'transfer-mismatch' }
    $vm = [guid]$vm
    $identity = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters'
    if ($vm -eq [guid]::Empty -or [guid]$identity.VirtualMachineId -ne $vm) { throw 'wrong-guest' }
    $folder = Join-Path $baseDir '1'
    New-Item -ItemType Directory -Path $folder | Out-Null
    $rows = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText("$baseDir\files.json"))
    $files = @{}
    foreach ($row in $rows) {
        if ($row.path -cnotmatch '^(?:artifacts\\probe-publish\\win-x64|tools|tests\\fixtures)(?:\\[a-zA-Z0-9_-][a-zA-Z0-9._-]*)+\z' -or
            $row.hash -cnotmatch '^[A-F0-9]{64}\z') { throw 'invalid-entry' }
        $files.Add($row.path, $row.hash)
    }
    if (-not $files.ContainsKey('tools\probe-vm-guest.ps1')) { throw 'missing-runner' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead("$baseDir\kit.zip")
    try {
        $total = 0L
        foreach ($item in $zip.Entries) {
            $total += $item.Length
            $relative = $item.FullName.Replace('/','\')
            if ($total -gt 2GB -or -not $files.ContainsKey($relative)) { throw 'unexpected-entry' }
            $file = Join-Path $folder $relative
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($item, $file, $false)
            if ((Get-FileHash -LiteralPath $file).Hash -cne $files[$relative]) { throw 'guest-file-hash' }
            $files.Remove($relative)
        }
        if ($files.Count) { throw 'guest-file-count' }
    } finally { $zip.Dispose() }
    # 使用已登录客机用户的受限交互桌面。启动参数没有凭据，也没有主机路径。
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-ScheduledTaskPrincipal -UserId $user.User.Value -LogonType Interactive -RunLevel Limited
    $cmd = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "' +
        $folder + '\tools\probe-vm-guest.ps1" -Root "' + $folder + '" -VmId ' + $vm.ToString('D') +
        ' -Selection ' + $selection + ' -WaitSeconds ' + [int]$waitSeconds
    $action = New-ScheduledTaskAction -Execute "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument $cmd -WorkingDirectory $folder
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -Priority 5
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings | Out-Null
    try { Start-ScheduledTask -TaskName $name }
    catch { Unregister-ScheduledTask -TaskName $name -Confirm:$false; throw }
    return $rows.Count
}

function Write-ProbeVmReturn([string]$Directory, [guid]$Machine, [string]$RequestDigest, $Digest, [long]$TaskCode) {
    # PowerShell Direct 给字符串附加远程属性。只序列化摘要本身，避免 5.1 写成嵌套对象。
    if ($Digest -isnot [string] -or $Digest -cnotmatch '^[0-9A-F]{64}\z') { throw 'report-hash' }
    if ((Get-FileHash -LiteralPath "$Directory\evidence.zip").Hash -cne $Digest) { throw 'return-transfer' }
    $receipt = @{ vmId = $Machine.ToString('D'); digest = [string]$Digest; request = $RequestDigest; taskCode = $TaskCode }
    [IO.File]::WriteAllText("$Directory\return.json", (ConvertTo-Json -InputObject $receipt))
}

function Invoke-ProbeVmTransfer($Session, $Request) {
    $remote = Invoke-Command -Session $Session -ScriptBlock $makeGuestRoot -ArgumentList $vmID,$runID
    if ($remote -isnot [string] -or $remote -notmatch ('^C:\\Users\\[^\\/:*?"<>|]+\\mp-' + $runID + '\z')) {
        throw 'unexpected-guest-root'
    }
    foreach ($file in 'kit.zip','files.json') {
        Copy-Item -LiteralPath "$runDir\$file" -Destination "$remote\$file" -ToSession $Session
    }
    Assert-ProbeIsolation
    Wait-GuestConsole $Session
    $folder = "$remote\1"
    $name = "MomokaProbe-$runID-1"
    $parameters = @($remote,$name,$vmID,$Request.selection,$Request.waitSeconds,$Request.archiveHash,$Request.manifestHash)
    $count = Invoke-Command -Session $Session -ScriptBlock $startProbeTask -ArgumentList $parameters
    Write-RunLog "Guest task started after checking $count files."
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $connected = $false
    do {
        Start-Sleep -Milliseconds 1200
        if (@(Get-Process vmconnect -ErrorAction SilentlyContinue | Where-Object {
            -not $_.MainWindowTitle -or $_.MainWindowTitle -like '*Momoka-Probe*'
        }).Count) { $connected = $true }
        $poll = Invoke-Command -Session $Session -ScriptBlock $pollGuest -ArgumentList $name,$folder
        if ($poll.state -notin 'Running','Queued' -and ($poll.done -or $timer.Elapsed.TotalSeconds -gt 20)) { break }
        if ($timer.Elapsed.TotalSeconds -gt (7200 + $Request.waitSeconds)) { throw 'guest-timeout' }
    } while ($true)
    Invoke-Command -Session $Session -ScriptBlock $finishGuest -ArgumentList $name
    if (-not $poll.done) { throw 'missing-status' }
    $digest = Invoke-Command -Session $Session -ScriptBlock $packReport -ArgumentList $folder
    if ($digest -isnot [string] -or $digest -cnotmatch '^[0-9A-F]{64}\z') { throw 'report-hash' }
    Copy-Item -LiteralPath "$folder\evidence.zip" -FromSession $Session -Destination "$runDir\evidence.zip"
    Write-ProbeVmReturn $runDir $vmID $RequestHash $digest $poll.code
    Write-RunLog "Returned guest task exit=$($poll.code) VMConnect=$connected digest=$digest."
    Invoke-Command -Session $Session -ScriptBlock $removePayload -ArgumentList $remote,1,$Request.manifestHash,$digest
    Invoke-Command -Session $Session -ScriptBlock {
        param($folder,$hash)
        $ErrorActionPreference = 'Stop'
        $file = "$folder\kit.zip"
        if ((Get-FileHash -LiteralPath $file).Hash -ceq $hash) { Remove-Item -LiteralPath $file }
    } -ArgumentList $remote,$Request.archiveHash
    if ($connected) { throw 'console-reconnected' }
    Assert-ProbeIsolation
}

# 复用本机开机及基本会话检查，在其连接就绪后派发本次请求，保留原有三轮快捷入口。
function Invoke-CurrentProbeWorkflow {
    function Invoke-ProbeWorkflow([switch]$Compact) {
        Assert-ProbeIsolation -WaitForDisconnect
        Write-RunLog 'Opening PowerShell Direct.'
        $session = Open-GuestSession
        try {
            Wait-GuestConsole $session -Assist
            Assert-ProbeIsolation
            $snapshot = Invoke-Command -Session $session -ScriptBlock $powerControl -ArgumentList $vmID,'read',$null
            try {
                $held = Invoke-Command -Session $session -ScriptBlock $powerControl -ArgumentList $vmID,'hold',$snapshot
                if ($held.seconds -ne 0) { throw 'guest-power' }
                Write-RunLog "Guest AC display idle before=$($snapshot.seconds), during=$($held.seconds). Sending kit."
                Invoke-ProbeVmTransfer $session $request
            } finally {
                $restored = Invoke-Command -Session $session -ScriptBlock $powerControl -ArgumentList $vmID,'restore',$snapshot
                if ($restored.seconds -ne $snapshot.seconds) { throw 'power-restore' }
                Write-RunLog "Guest AC display idle restored=$($restored.seconds)."
            }
        } finally { Remove-PSSession -Session $session }
    }
    Start-ProbeWorkflow $false
}

if ($MyInvocation.InvocationName -eq '.') { return }
$homeDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MomokaProbeVM'
if ($PSScriptRoot -ne "$homeDirectory\scripts") { throw 'install-host-bridge-first' }
Assert-JobPath $PSScriptRoot
. "$PSScriptRoot\launch.ps1" -Test
. "$PSScriptRoot\run-probes.ps1" -LibraryOnly
$runDir = Join-Path $homeDirectory "jobs\$JobId"
$runID = $JobId.Substring(0,10)
Assert-JobPath $runDir
if (@(Get-ChildItem -LiteralPath $runDir -Force).Count -ne 3) { throw 'reused-request' }
$lock = $null
$code = 2
try {
    $request = Read-ProbeVmRequest $runDir $RequestHash
    Write-RunLog "Request $JobId verified. Waiting for Momoka-Probe."
    $lock = Enter-ProbeVmLock "$vmBase\state\probe-batch.lock" $request.waitSeconds
    Import-Module Hyper-V
    Invoke-CurrentProbeWorkflow
    if (-not [IO.File]::Exists("$runDir\return.json")) { throw 'missing-return' }
    Write-RunLog 'Completed.'
    $code = 0
} catch {
    $reason = 'operation-failed'
    if ($_.Exception.Message -cmatch '^[a-z][a-z-]{2,48}\z') { $reason = $_.Exception.Message }
    Write-RunLog "FAIL reason=$reason line=$($_.InvocationInfo.ScriptLineNumber) type=$($_.Exception.GetType().Name)"
} finally {
    if ($lock) { $lock.Dispose() }
}
exit $code
