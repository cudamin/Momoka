#requires -Version 5.1
# 仅在客机的交互任务中运行。本轮目录由主机传入并核对过清单，每轮只能使用一次。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][guid]$VmId,
    [Parameter(Mandatory)][ValidatePattern('^[a-z][a-z0-9-]*(,[a-z][a-z0-9-]*)*\z')][string]$Selection,
    [ValidateRange(0, 86400)][int]$WaitSeconds = 600
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-PlainPath([string]$Path, [bool]$IsFile = $false) {
    $item = Get-Item -LiteralPath $Path -Force
    if (($IsFile -and ($item -isnot [IO.FileInfo] -or $item.LinkType)) -or
        (-not $IsFile -and $item -isnot [IO.DirectoryInfo])) {
        throw 'path-type'
    }
    do {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'path-link' }
        if ($item -is [IO.DirectoryInfo]) { $item = $item.Parent } else { $item = $item.Directory }
    } while ($item)
}

function Assert-GuestIdentity {
    $machine = Get-CimInstance -ClassName Win32_ComputerSystem -Property Manufacturer,Model,HypervisorPresent
    $machineInfo = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters'
    if ($machine.Manufacturer -ne 'Microsoft Corporation' -or $machine.Model -ne 'Virtual Machine' -or
        -not $machine.HypervisorPresent -or $VmId -eq [guid]::Empty -or [guid]$machineInfo.VirtualMachineId -ne $VmId) {
        throw 'wrong-machine'
    }
}

# 客机门禁会在启动应用时重新检查桌面锁。唤醒屏幕、切换主题之前也要确认桌面空闲。
function Enter-GuestDesktop {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("$env:USERDOMAIN\$env:USERNAME")) }
    finally { $sha.Dispose() }
    $name = 'Local\Momoka.SelfCheck.v1.' + [BitConverter]::ToString($hash).Replace('-', '').Substring(0, 24)
    $mutex = [Threading.Mutex]::new($false, $name)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        do {
            if (-not (Get-Process -Name Momoka -ErrorAction SilentlyContinue)) {
                try { $owned = $mutex.WaitOne(0) }
                catch [Threading.AbandonedMutexException] { $owned = $true }
                if ($owned) { return $mutex }
            }
            if ($timer.Elapsed.TotalSeconds -ge $WaitSeconds) { throw 'desktop-busy' }
            Start-Sleep -Milliseconds 200
        } while ($true)
    } catch {
        $mutex.Dispose()
        throw
    }
}

# 订阅当前会话的显示状态。仅对已解锁、空闲、鼠标按键未按下的单屏客机做一像素往返唤醒。
function Read-GuestDesktop {
    if (-not ('MomokaGuestDisplay' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class MomokaGuestDisplay {
    private static Guid sessionDisplay = new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    private static volatile int state = -1;
    private static IntPtr registration;
    private static volatile bool monitoring, interrupted;
    private static uint prior, owner;
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Callback(IntPtr context, uint type, IntPtr setting);
    private static readonly Callback listener = Observe;
    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription { public IntPtr Callback, Context; }
    [DllImport("powrprof.dll")] private static extern uint PowerSettingRegisterNotification(
        ref Guid id, uint flags, ref Subscription subscriber, out IntPtr handle);
    [DllImport("powrprof.dll")] private static extern uint PowerSettingUnregisterNotification(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)]
    private struct Mouse {public int X,Y; public uint Data,Flags,Time; public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)]
    private struct Input {public uint Type; public Mouse Mouse;}
    [StructLayout(LayoutKind.Sequential)]
    private struct Point {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput {public uint Size,Tick;}
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, Input[] inputs, int size);
    private static Input ToPixel(int x,int y) {
        var mouse = new Mouse { X=(x*65536+960)/1920, Y=(y*65536+540)/1080, Flags=0x8001 };
        return new Input { Mouse=mouse };
    }
    public static bool WakeIdleConsole() {
        if (state != 0 || !IsDefaultInputDesktop() || GetSystemMetrics(0x1000) != 0 ||
            GetSystemMetrics(80) != 1 || GetSystemMetrics(0)!=1920 || GetSystemMetrics(1)!=1080 ||
            WTSGetActiveConsoleSessionId() != System.Diagnostics.Process.GetCurrentProcess().SessionId) return false;
        foreach (int button in new int[]{1,2,4,5,6}) if (GetAsyncKeyState(button)<0) return false;
        Point before, after;
        var idle = new LastInput { Size=8 };
        if (!GetCursorPos(out before) || !GetLastInputInfo(ref idle) || before.X<0 || before.X>=1920 ||
            before.Y<0 || before.Y>=1080 || unchecked((uint)Environment.TickCount-idle.Tick)<3000) return false;
        var pair = new Input[]{ToPixel(before.X==1919 ? 1918 : before.X+1, before.Y), ToPixel(before.X,before.Y)};
        if (SendInput(2,pair,Marshal.SizeOf(typeof(Input))) != 2) return false;
        uint previous = idle.Tick;
        for (int i=0;i<40;i++) {
            System.Threading.Thread.Sleep(50);
            if (GetLastInputInfo(ref idle) && idle.Tick!=previous && GetCursorPos(out after) &&
                after.X==before.X && after.Y==before.Y && IsDefaultInputDesktop()) return true;
        }
        return false;
    }
    private static uint Observe(IntPtr context, uint type, IntPtr setting) {
        if (type == 0x8013 && setting != IntPtr.Zero &&
            (Guid)Marshal.PtrToStructure(setting, typeof(Guid)) == sessionDisplay) {
            state = Marshal.ReadInt32(setting, 16) == 4 ? Marshal.ReadInt32(setting, 20) : -2;
            if (monitoring && state != 1) interrupted = true;
        }
        return 0;
    }
    public static int State { get { return interrupted ? -4 : state; } }
    public static int Subscribe() {
        monitoring = interrupted = false;
        state = -1;
        var subscriber = new Subscription { Callback = Marshal.GetFunctionPointerForDelegate(listener) };
        if (PowerSettingRegisterNotification(ref sessionDisplay, 2, ref subscriber, out registration) != 0) {
            registration = IntPtr.Zero;
            return -2;
        }
        for (int i=0; i<60 && state == -1; i++) System.Threading.Thread.Sleep(50);
        return state;
    }
    public static int RequireDisplay() {
        owner = GetCurrentThreadId();
        prior = SetThreadExecutionState(0x80000003u);
        if (prior == 0) return -3;
        int consecutive = 0;
        for (int i=0; i<100; i++) {
            System.Threading.Thread.Sleep(100);
            consecutive = state == 1 ? consecutive+1 : 0;
            if (consecutive >= 20) { monitoring = true; return state; }
        }
        return 0;
    }
    public static bool Release() {
        monitoring = false;
        bool ok = registration == IntPtr.Zero || PowerSettingUnregisterNotification(registration) == 0;
        registration = IntPtr.Zero;
        if (prior != 0) ok = owner == GetCurrentThreadId() && SetThreadExecutionState(prior | 0x80000000u) != 0 && ok;
        prior = 0;
        return ok;
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, string value, uint flags, uint timeout, out IntPtr result);
    public static void RefreshTheme() {
        IntPtr result;
        SendMessageTimeout(new IntPtr(0xffff), 0x001a, IntPtr.Zero, "ImmersiveColorSet", 2, 500, out result);
    }
    [DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder text, uint size, out uint used);
    public static bool IsDefaultInputDesktop() {
        IntPtr desktop = OpenInputDesktop(0, false, 1);
        if (desktop == IntPtr.Zero) return false;
        try {
            var name = new StringBuilder(128);
            uint size;
            return GetUserObjectInformation(desktop, 2, name, 256, out size)
                && String.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        } finally { CloseDesktop(desktop); }
    }
}
'@
    }
    $previous = [MomokaGuestDisplay]::SetThreadDpiAwarenessContext([IntPtr](-4))
    if ($previous -eq [IntPtr]::Zero) { throw 'dpi-context' }
    try {
        [pscustomobject]@{
            interactive = [Environment]::UserInteractive
            session = [Diagnostics.Process]::GetCurrentProcess().SessionId
            console = [MomokaGuestDisplay]::WTSGetActiveConsoleSessionId()
            remote = [MomokaGuestDisplay]::GetSystemMetrics(0x1000)
            unlocked = [MomokaGuestDisplay]::IsDefaultInputDesktop()
            monitors = [MomokaGuestDisplay]::GetSystemMetrics(80)
            width = [MomokaGuestDisplay]::GetSystemMetrics(0)
            height = [MomokaGuestDisplay]::GetSystemMetrics(1)
            dpi = [MomokaGuestDisplay]::GetDpiForSystem()
        }
    } finally {
        $null = [MomokaGuestDisplay]::SetThreadDpiAwarenessContext($previous)
    }
}

function Assert-Console($View) {
    if (-not $View.interactive -or $View.session -le 0 -or $View.session -ne $View.console -or $View.remote -ne 0) {
        throw 'console-required'
    }
    if (-not $View.unlocked) { throw 'desktop-locked' }
    if ($View.monitors -ne 1 -or $View.width -ne 1920 -or $View.height -ne 1080 -or $View.dpi -ne 96) {
        throw 'display-requirements'
    }
}

function Start-GuestDisplay { return [MomokaGuestDisplay]::Subscribe() }
function Resume-GuestMonitor { return [MomokaGuestDisplay]::WakeIdleConsole() }
function Request-GuestDisplay { return [MomokaGuestDisplay]::RequireDisplay() }
function Read-GuestDisplay { return [MomokaGuestDisplay]::State }
function Stop-GuestDisplay { return [MomokaGuestDisplay]::Release() }

$personalize = 'Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
function Get-GuestAppMode {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($personalize, $false)
    if (-not $key) { throw 'theme-key' }
    try {
        $value = $key.GetValue('AppsUseLightTheme', $null)
        if ($null -eq $value) { return -1 }
        if ($value -isnot [int] -or $value -notin 0,1) { throw 'theme-value' }
        return $value
    } finally { $key.Dispose() }
}

function Set-GuestAppMode([int]$Value) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($personalize, $true)
    if (-not $key) { throw 'theme-key' }
    try {
        if ($Value -eq -1) { $key.DeleteValue('AppsUseLightTheme', $false) }
        else { $key.SetValue('AppsUseLightTheme', $Value, [Microsoft.Win32.RegistryValueKind]::DWord) }
    } finally { $key.Dispose() }
    [MomokaGuestDisplay]::RefreshTheme()
}

function Test-GuestAppDark {
    $null = [Windows.UI.ViewManagement.UISettings,Windows.UI.ViewManagement,ContentType=WindowsRuntime]
    $null = [Windows.UI.ViewManagement.UIColorType,Windows.UI.ViewManagement,ContentType=WindowsRuntime]
    $ui = [Windows.UI.ViewManagement.UISettings]::new()
    $color = $ui.GetColorValue([Windows.UI.ViewManagement.UIColorType]::Foreground)
    return 5 * $color.G + 2 * $color.R + $color.B -gt 8 * 128
}

function Wait-GuestAppMode([bool]$Dark) {
    for ($n = 0; $n -lt 10; $n++) {
        if ((Test-GuestAppDark) -eq $Dark) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return $false
}

# 只返回本轮匿名进程的指定回执。PNG 已由门禁收集，不带应用日志、配置或调度输出。
function Copy-GuestReceipts($Summary) {
    $source = [IO.Path]::GetFullPath($Summary.sourceDirectory)
    $logRoot = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Momoka\logs'))
    if ([IO.Path]::GetDirectoryName($source) -ne $logRoot -or $source -ne $Summary.originalRun.directory -or
        [IO.Path]::GetFileName($source) -notmatch '^shell-probe-\d{8}-\d{9}-(\d+)\z' -or
        [int]$Matches[1] -ne $Summary.originalRun.processId) { throw 'unexpected-log-directory' }
    $raw = Join-Path $source 'logs'
    Assert-PlainPath $raw
    $logs = Join-Path $result 'logs'
    New-Item -ItemType Directory -Path $logs | Out-Null
    foreach ($file in Get-ChildItem -LiteralPath $raw -File) {
        if ($file.Name -notin 'shell-probe.json','shell-probe-scope.txt','shell-probe-ready.txt' -and
            $file.Name -cnotmatch '^(?:[a-z0-9-]+-(?:receipt|pointer|pointer-failure)|(?:performance|motion)-[a-zA-Z0-9_.-]+)\.json\z' -and
            $file.Name -cnotmatch '^poster-(?:extremes|extremes-bounds|selected)\.txt\z') { continue }
        Assert-PlainPath $file.FullName $true
        [IO.File]::Copy($file.FullName, (Join-Path $logs $file.Name))
    }
    foreach ($name in @('shell-probe.json','shell-probe-scope.txt')) {
        if ((Get-FileHash -LiteralPath "$logs\$name").Hash -cne (Get-FileHash -LiteralPath "$archive\$name").Hash) {
            throw 'raw-mismatch'
        }
    }
}

$archiveMoveAttempts = 50

# 刚写完的归档可能正被客机的杀毒或索引程序短暂占用，此时改名目录会被拒绝。间隔重试，仍被占用才按失败处理并保留现场。
function Move-GuestArchive([string]$Source, [string]$Destination) {
    for ($attempt = 1; ; $attempt++) {
        try { [IO.Directory]::Move($Source, $Destination); return }
        catch [IO.IOException] {
            $status.archiveMoveRetries = $attempt
            if ($attempt -ge $archiveMoveAttempts) { throw }
            Start-Sleep -Milliseconds 100
        }
    }
}

function Invoke-GuestGate {
    $options = @{
        Exe = $exe; SingleScreen = $true; CopyScreenshots = $true; ArchiveDirectory = $pending
        Strict = $true; NoCoalesce = $true; WaitSeconds = $WaitSeconds
    }
    # 全量要保留默认不跑项，展开全部分区会与 chapter-pointer 的单独执行约定冲突。
    if ($Selection -eq 'all') { $options.Profile = 'all' } else { $options.Section = $Selection -split ',' }
    $previous = $env:MOMOKA_VM_GUEST_ID
    Push-Location -LiteralPath $Root
    try {
        $env:MOMOKA_VM_GUEST_ID = $VmId.ToString('D')
        $global:LASTEXITCODE = $null
        & $gate @options *> "$Root\gate-output.txt"
        if ($null -eq $LASTEXITCODE) { throw 'missing-gate-exit' }
        $status.gateExitCode = [int]$LASTEXITCODE
    } finally {
        $env:MOMOKA_VM_GUEST_ID = $previous
        Pop-Location
        # 即使门禁、显示器或主题复原失败，也保留本轮已生成的证据。
        if (Test-Path -LiteralPath $pending -PathType Container) {
            Assert-PlainPath $pending
            Move-GuestArchive $pending $archive
        }
    }
    if ($status.gateExitCode -notin 0,1) { throw 'gate-failed' }
    $status.stage = 'archive'
    $path = Join-Path $archive 'summary.json'
    Assert-PlainPath $path $true
    $summary = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($path))
    $status.total = $summary.total
    $status.passed = $summary.passed
    $status.failed = $summary.failed
    $status.buildSha256 = $summary.originalRun.buildSha256
    Copy-GuestReceipts $summary
    # 退出 1 仅允许完整的用例红项。构建、分区、基线及最终判定由主机按原始归档复核。
    if ($summary.hostFailure -or $summary.screenFailure -or -not $summary.strict -or $summary.total -lt 1 -or
        $summary.hostExitCode -ne $status.gateExitCode -or $summary.originalRun.exitCode -ne $status.gateExitCode -or
        [int]($summary.failed -gt 0) -ne $status.gateExitCode) { throw 'invalid-gate-result' }
}

function Invoke-GuestConsole {
    $prior = $null
    $status.stage = 'console'
    $lock = Enter-GuestDesktop
    try {
        try {
            $status.desktop = Read-GuestDesktop
            Assert-Console $status.desktop
            $status.stage = 'display'
            $status.displayBefore = Start-GuestDisplay
            if ($status.displayBefore -notin 0,1,2) { throw 'display-unknown' }
            if ($status.displayBefore -eq 0) {
                Assert-Console (Read-GuestDesktop)
                $status.wakePointerRestored = Resume-GuestMonitor
                if (-not $status.wakePointerRestored) { throw 'guest-idle-wake' }
            }
            $status.displayAtEntry = Request-GuestDisplay
            if ($status.displayAtEntry -ne 1) { throw 'display-off' }
            Assert-Console (Read-GuestDesktop)
            # Shell 登录页检查从系统取深色参考色；其余独立分区不更换外观。
            if ($Selection -eq 'all' -or 'shell' -in ($Selection -split ',')) {
                $status.stage = 'theme'
                $status.initialDark = Test-GuestAppDark
                $prior = Get-GuestAppMode
                if ($prior -ne 0) { Set-GuestAppMode 0 }
                if (-not (Wait-GuestAppMode $true)) { throw 'theme-not-dark' }
                $status.darkAtEntry = $true
                Assert-Console (Read-GuestDesktop)
            }
        } finally {
            # 之后由应用自己获取同一个互斥量；不可在启动时继续持有。
            $lock.ReleaseMutex()
            $lock.Dispose()
        }
        $status.stage = 'gate'
        Invoke-GuestGate
    } finally {
        try {
            if ($null -ne $prior) {
                if ($prior -ne 0 -and (Get-GuestAppMode) -eq 0) { Set-GuestAppMode $prior }
                if ((Get-GuestAppMode) -ne $prior -or -not (Wait-GuestAppMode $status.initialDark)) {
                    throw 'theme-restore-failed'
                }
                $status.themeRestored = $true
            }
        } finally {
            if ($null -ne $status.displayBefore) {
                try { $status.displayAfter = Read-GuestDisplay }
                finally { $status.displayReleased = Stop-GuestDisplay }
                if (-not $status.displayReleased) { throw 'display-cleanup' }
            }
        }
    }
    if ($status.displayAfter -ne 1) { throw 'display-interrupted' }
    $status.stage = 'recheck'
    $status.desktopAfter = Read-GuestDesktop
    Assert-Console $status.desktopAfter
}

if ($Root -notmatch '^[a-zA-Z]:\\' -or [IO.DriveInfo]::new($Root.Substring(0,3)).DriveType -ne 'Fixed') {
    throw 'local-root-required'
}
$Root = [IO.Path]::GetFullPath($Root)
Assert-PlainPath $Root
if ($PSScriptRoot -ne (Join-Path $Root 'tools')) { throw 'foreign-kit' }
Assert-PlainPath $PSCommandPath $true
$result = Join-Path $Root 'result'
$archive = Join-Path $result 'archive'
$pending = Join-Path $Root 'artifacts\probes\guest'
$exe = Join-Path $Root 'artifacts\probe-publish\win-x64\Momoka.exe'
$gate = Join-Path $Root 'tools\probe-gate.ps1'
New-Item -ItemType Directory -Path $result | Out-Null
$status = [ordered]@{
    success = $false; exitCode = 2; vmId = $VmId.ToString('D'); mode = $Selection; error = ''; stage = 'identity'
    startedUtc = [DateTime]::UtcNow.ToString('o'); completedUtc = $null
    desktop = $null; desktopAfter = $null; gateExitCode = $null
    displayBefore = $null; displayAtEntry = $null; displayAfter = $null; displayReleased = $false
    wakePointerRestored = $null; initialDark = $null; darkAtEntry = $null; themeRestored = $null
    total = $null; passed = $null; failed = $null; buildSha256 = $null; line = $null
    archiveMoveRetries = 0
}
try {
    Assert-GuestIdentity
    $status.stage = 'kit'
    foreach ($file in @($exe, [IO.Path]::ChangeExtension($exe, '.dll'), $gate)) { Assert-PlainPath $file $true }
    if ((Test-Path -LiteralPath "$Root\artifacts\probes") -or (Test-Path -LiteralPath "$Root\gate-output.txt")) {
        throw 'reused-kit'
    }
    Invoke-GuestConsole
    $status.stage = 'complete'
    $status.exitCode = 0
    $status.success = $true
} catch {
    # 不把系统异常、账号、门禁原始输出写入可回传的状态。
    $status.error = $status.stage + '-error'
    if ($_.InvocationInfo.ScriptName -eq $PSCommandPath -and $_.Exception.Message -cmatch '^[a-z][a-z-]{1,36}\z') {
        $status.error = $_.Exception.Message
    }
    $status['line'] = $_.InvocationInfo.ScriptLineNumber
} finally {
    $status.completedUtc = [DateTime]::UtcNow.ToString('o')
    $temp = Join-Path $result 'status.tmp'
    [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $status -Depth 6), [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($temp, (Join-Path $result 'status.json'))
}
exit $status.exitCode
