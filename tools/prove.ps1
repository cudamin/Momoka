# 实跑取证：启动本树的 Momoka，等它把真实数据画到屏幕上，截一张实屏，量一组启动与占用数字，
# 清理后把证据写进 artifacts/proofs/<时间>-<场景>/（manifest.json、proof.md、屏幕截图、日志尾巴）。
# 这里只证明「跑起来、画出来、量到了」；某个控件按下去的后果仍要用 winapp 的真实输入另跑，见 docs/guides/runtime-proof/README.md。
[CmdletBinding()]
param(
    # 场景见 tools/proof-common.ps1 的场景表：home / library / detail / episode / settings / menu
    [string]$Scenario = '',
    [string]$Exe = '',
    [string]$Out = '',
    # 覆盖场景里的等待秒数；0 表示用场景自己的值
    [int]$SettleMs = 0,
    # 与上一份 manifest.json（或其所在目录）对比启动时间与占用
    [string]$Compare = '',
    # 自由备注，例如「修完弹幕匹配后」，会写进清单与报告
    [string]$Tag = '',
    # 只做只读核对：程序、桌面、主屏、输出目录，不启动也不截图
    [switch]$Doctor,
    # 只解析与核对，写出 plan.json，不启动程序
    [switch]$Plan,
    # 允许程序比源码旧（旧产物也能跑，但清单里会写明）
    [switch]$AllowStale,
    # 拍完不关窗口，留给人工看；清单会记一笔，进程归调用者处理
    [switch]$KeepOpen
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'proof-common.ps1')
Add-Type -AssemblyName System.Drawing

if (-not ('ProofWin32' -as [type])) {
    Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class ProofWin32 {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    public delegate bool EnumProc(IntPtr window, IntPtr state);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr state);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out RECT rect, int size);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }

    // 屏幕这一点上最靠前的顶层窗口。窗口被判「在最前面」时，三个取样点都得落回它自己。
    public static IntPtr TopAt(int x, int y) {
        var point = new POINT();
        point.X = x;
        point.Y = y;
        IntPtr hit = WindowFromPoint(point);
        if (hit == IntPtr.Zero) return IntPtr.Zero;
        return GetAncestor(hit, 2);
    }

    // 一进程的可见顶层窗口，按面积从大到小。设置窗口是第二个，所以不能只看 MainWindowHandle。
    public static IntPtr[] WindowsOf(int process) {
        var list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr window, IntPtr state) {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != (uint)process || !IsWindowVisible(window)) return true;
            RECT rect;
            if (GetWindowRect(window, out rect) && rect.Right - rect.Left >= 200 && rect.Bottom - rect.Top >= 150) list.Add(window);
            return true;
        }, IntPtr.Zero);
        list.Sort(delegate(IntPtr a, IntPtr b) { return Area(b).CompareTo(Area(a)); });
        return list.ToArray();
    }

    static int Area(IntPtr window) {
        RECT rect;
        if (!GetWindowRect(window, out rect)) return 0;
        return (rect.Right - rect.Left) * (rect.Bottom - rect.Top);
    }

    public static string TitleOf(IntPtr window) {
        var text = new StringBuilder(256);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    public static string MonitorOf(IntPtr window, out bool primary) {
        primary = false;
        var info = new MONITORINFO();
        info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
        IntPtr monitor = MonitorFromWindow(window, 2);
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return "";
        primary = (info.dwFlags & 1u) == 1u;
        return string.Format("{0}x{1} @ {2},{3}", info.rcMonitor.Right - info.rcMonitor.Left,
            info.rcMonitor.Bottom - info.rcMonitor.Top, info.rcMonitor.Left, info.rcMonitor.Top);
    }
}
"@
}

$topmost = [IntPtr]::new(-1)
$noTopmost = [IntPtr]::new(-2)
$keepPlace = 0x0001 -bor 0x0002

function Get-ProofWindowRect([IntPtr]$Handle) {
    $rect = New-Object ProofWin32+RECT
    if ([ProofWin32]::DwmGetWindowAttribute($Handle, 9, [ref]$rect, 16) -ne 0) {
        [void][ProofWin32]::GetWindowRect($Handle, [ref]$rect)
    }
    return $rect
}

function Save-ProofWindow([IntPtr]$Handle, [string]$Path) {
    # 实屏拷贝：XAML 岛由 DWM 合成，PrintWindow 只会拿到擦干净的底。
    $rect = Get-ProofWindowRect $Handle
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { throw "窗口没有可拍的区域：${width}x${height}" }
    $bitmap = New-Object Drawing.Bitmap $width, $height
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try { $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size) } finally { $graphics.Dispose() }
    try { $bitmap.Save($Path, [Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
    return [ordered]@{ left = $rect.Left; top = $rect.Top; width = $width; height = $height }
}

function Get-ProofLogSnapshot {
    $root = Join-Path $env:LOCALAPPDATA 'Momoka/logs'
    $map = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Filter 'app-*.log' -File -ErrorAction SilentlyContinue)) {
        $map[$file.FullName] = $file.Length
    }
    return $map
}

function Get-ProofLogTail([hashtable]$Before, [string]$Destination) {
    $root = Join-Path $env:LOCALAPPDATA 'Momoka/logs'
    $candidates = @(Get-ChildItem -LiteralPath $root -Filter 'app-*.log' -File -ErrorAction SilentlyContinue |
        ForEach-Object { $_.Refresh(); $_ } |
        Where-Object { -not $Before.ContainsKey($_.FullName) -or $_.Length -gt $Before[$_.FullName] } |
        Sort-Object LastWriteTime -Descending)
    if ($candidates.Count -eq 0) {
        return [ordered]@{ path = ''; copied = ''; bytes = 0; detail = '这次运行没有写到新的 app-*.log' }
    }
    $file = $candidates[0]
    $lines = @(Get-Content -LiteralPath $file.FullName -Encoding UTF8 -Tail 120)
    $bytes = (Get-Item -LiteralPath $file.FullName).Length
    [IO.File]::WriteAllText($Destination, (($lines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))
    return [ordered]@{
        path   = $file.FullName
        copied = Split-Path -Leaf $Destination
        bytes  = $bytes
        detail = "取 $(Split-Path -Leaf $file.FullName) 的最后 $($lines.Count) 行（$bytes 字节）"
    }
}

function Get-ProofWindowInfo([IntPtr]$Handle) {
    $rect = Get-ProofWindowRect $Handle
    $primary = $false
    $monitor = [ProofWin32]::MonitorOf($Handle, [ref]$primary)
    return [ordered]@{
        handle  = $Handle.ToInt64()
        title   = [ProofWin32]::TitleOf($Handle)
        bounds  = [ordered]@{ left = $rect.Left; top = $rect.Top; width = $rect.Right - $rect.Left; height = $rect.Bottom - $rect.Top }
        monitor = $monitor
        primary = $primary
    }
}

function Test-ProofOnTop([IntPtr]$Handle, $Bounds) {
    # 窗口在 DWM 里的位置不等于它的像素在屏幕上。设置窗口是第二个窗口，主窗完全可能压在它上面，
    # 那时 CopyFromScreen 拍到的是主窗 —— 这张图就不是那扇窗的证据。三个取样点各避开中心（浮层多半在中间）。
    $samples = @(
        @{ name = '左上'; x = $Bounds.left + [int]($Bounds.width * 0.12); y = $Bounds.top + [int]($Bounds.height * 0.12) },
        @{ name = '右上'; x = $Bounds.left + [int]($Bounds.width * 0.88); y = $Bounds.top + [int]($Bounds.height * 0.12) },
        @{ name = '左下'; x = $Bounds.left + [int]($Bounds.width * 0.12); y = $Bounds.top + [int]($Bounds.height * 0.88) }
    )
    $wrong = @()
    $wanted = $Handle.ToInt64()
    foreach ($sample in $samples) {
        $hit = [ProofWin32]::TopAt($sample.x, $sample.y)
        $actual = $hit.ToInt64()
        if ($actual -ne $wanted) { $wrong += "$($sample.name)命中 $(if ($actual -eq 0) { '桌面' } else { "0x$($actual.ToString('X'))" })" }
    }
    return [pscustomobject]@{ Ok = $wrong.Count -eq 0; Detail = if ($wrong.Count -eq 0) { '三个取样点都落在证据窗上' } else { $wrong -join '；' } }
}

function Stop-ProofWindow($Process, [IntPtr]$Raise) {
    if ($Process.HasExited) { return $true }
    if ($Raise -ne [IntPtr]::Zero) { [void][ProofWin32]::SetWindowPos($Raise, $noTopmost, 0, 0, 0, 0, $keepPlace) }
    try { [void]$Process.CloseMainWindow() } catch { }
    if ($Process.WaitForExit(8000)) { return $true }
    try { $Process.Kill() } catch { }
    return $Process.WaitForExit(5000)
}

function Get-GitFacts {
    $commit = (& git -C $repo rev-parse HEAD 2>$null | Select-Object -First 1)
    $branch = (& git -C $repo rev-parse --abbrev-ref HEAD 2>$null | Select-Object -First 1)
    $dirty = @(& git -C $repo status --porcelain 2>$null)
    return [ordered]@{
        root    = $repo
        commit  = if ($commit) { $commit.Trim() } else { '' }
        branch  = if ($branch) { $branch.Trim() } else { '' }
        dirty   = $dirty
        dirtyCount = $dirty.Count
    }
}

function Resolve-ProofOutput([string]$Requested, [string]$Name) {
    $target = if ([string]::IsNullOrWhiteSpace($Requested)) {
        Join-Path $repo ('artifacts/proofs/' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $Name)
    }
    elseif ([IO.Path]::IsPathRooted($Requested)) { $Requested }
    else { Join-Path $repo $Requested }
    [void][IO.Directory]::CreateDirectory($target)
    return (Resolve-Path -LiteralPath $target).ProviderPath
}

function New-ProofCompare([string]$Previous, [string]$Destination) {
    $path = if (Test-Path -LiteralPath $Previous -PathType Container) { Join-Path $Previous 'manifest.json' } else { $Previous }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "对比基准不存在：$path" }
    $old = Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json
    $rows = @()
    $pairs = @(
        @{ label = '窗口出现'; old = $old.timings.windowMs; new = $script:result.timings.windowMs; unit = '毫秒' },
        @{ label = '到截图为止'; old = $old.timings.captureMs; new = $script:result.timings.captureMs; unit = '毫秒' },
        @{ label = '工作集'; old = $old.process.workingSetMB; new = $script:result.process.workingSetMB; unit = 'MB' },
        @{ label = 'CPU 时间'; old = $old.process.cpuMs; new = $script:result.process.cpuMs; unit = '毫秒' }
    )
    foreach ($pair in $pairs) {
        if ($null -eq $pair.old -or $null -eq $pair.new) { continue }
        $delta = [math]::Round(($pair.new - $pair.old), 1)
        $sign = if ($delta -gt 0) { '+' } else { '' }
        $rows += "| $($pair.label) | $($pair.old) $($pair.unit) | $($pair.new) $($pair.unit) | $sign$delta $($pair.unit) |"
    }
    $header = @(
        '# 与上一份取证对比',
        '',
        "- 基准：$path（场景 $($old.scenario)，程序 $($old.exe.fileVersion)）",
        "- 本次：场景 $($script:result.scenario)，程序 $($script:result.exe.fileVersion)",
        '- 同一台机器、同一场景、同一等待；两次之间的差值包含系统噪声，只有明显超出噪声的差值才值得当成变化。',
        '',
        '| 指标 | 基准 | 本次 | 差值 |',
        '| --- | --- | --- | --- |'
    )
    $text = (($header + $rows) -join "`n") + "`n"
    [IO.File]::WriteAllText($Destination, $text, [Text.UTF8Encoding]::new($false))
    return [ordered]@{
        baseline = $path
        baselineScenario = $old.scenario
        baselineVersion = $old.exe.fileVersion
        rows = $rows
        file = Split-Path -Leaf $Destination
    }
}

function Invoke-Prove {
    $scenarioName = if ([string]::IsNullOrWhiteSpace($Scenario)) { '' } else { $Scenario.Trim().ToLowerInvariant() }
    $definition = Get-ProofScenario $scenarioName

    if (-not $definition) {
        if ($Doctor) { $scenarioName = 'home'; $definition = Get-ProofScenario 'home' }
        elseif ($scenarioName) { throw "未知场景「$scenarioName」；可用：$((Get-ProofScenarioTable).Keys -join '、')" }
        else { throw "缺少 -Scenario；可用：$((Get-ProofScenarioTable).Keys -join '、')" }
    }

    # --show-* 取证开关只存在于带探针验证件；home 场景仍默认验证上架发布件。
    if ([string]::IsNullOrWhiteSpace($Exe) -and $scenarioName -ne 'home') {
        $Exe = Join-Path $repo 'artifacts/probe-publish/win-x64/Momoka.exe'
    }
    $exePath = Resolve-ProofExecutable $Exe $repo
    $exeItem = Get-Item -LiteralPath $exePath
    $freshness = Compare-ProofFreshness $exePath $repo
    $running = @(Get-Process -Name 'Momoka' -ErrorAction SilentlyContinue)
    $instance = Test-ProofNoRunningInstance $running
    $lock = Test-ProofDesktopLock ($env:USERDOMAIN + '\' + $env:USERNAME)

    $checks = [Collections.Generic.List[object]]::new()
    $checks.Add((New-ProofCheck '取证程序存在且叫 Momoka.exe' $true $exePath))
    $freshDetail = $freshness.Detail
    if (-not $freshness.Ok -and $AllowStale) { $freshDetail = $freshDetail + '（-AllowStale 放行）' }
    $checks.Add((New-ProofCheck '程序不比源码旧' ($freshness.Ok -or [bool]$AllowStale) $freshDetail))
    $checks.Add((New-ProofCheck '没有别的 Momoka 占着单实例' $instance.Ok $instance.Detail))
    $checks.Add((New-ProofCheck '桌面锁空闲' $lock.Ok $lock.Detail))

    $settle = if ($SettleMs -gt 0) { $SettleMs } else { $definition.SettleMs }
    $target = Resolve-ProofOutput $Out $scenarioName
    $arguments = @('--screen=-2') + @($definition.Args)
    $facts = Get-GitFacts

    # 主屏工作区：窗口摆不下的屏幕上拍不到整窗，先用 Win32 量一次。
    $info = $null
    $probe = [ProofWin32]::MonitorFromWindow([IntPtr]::Zero, 2)
    if ($probe -ne [IntPtr]::Zero) {
        $info = New-Object ProofWin32+MONITORINFO
        $info.cbSize = [Runtime.InteropServices.Marshal]::SizeOf([type][ProofWin32+MONITORINFO])
        if (-not [ProofWin32]::GetMonitorInfo($probe, [ref]$info)) { $info = $null }
    }
    $monitor = ''
    $workWidth = 0
    $workHeight = 0
    if ($info) {
        $monitor = ('{0}x{1} @ {2},{3}' -f ($info.rcMonitor.Right - $info.rcMonitor.Left), ($info.rcMonitor.Bottom - $info.rcMonitor.Top), $info.rcMonitor.Left, $info.rcMonitor.Top)
        $workWidth = $info.rcWork.Right - $info.rcWork.Left
        $workHeight = $info.rcWork.Bottom - $info.rcWork.Top
    }
    $sizeOk = $workWidth -ge 1024 -and $workHeight -ge 700
    $checks.Add((New-ProofCheck '主屏放得下整窗' $sizeOk "主屏工作区 ${workWidth}x${workHeight}"))

    if ($Compare) {
        $comparePath = if (Test-Path -LiteralPath $Compare -PathType Container) { Join-Path $Compare 'manifest.json' } else { $Compare }
        $compareOk = Test-Path -LiteralPath $comparePath -PathType Leaf
        $checks.Add((New-ProofCheck '对比基准存在' $compareOk $(if ($compareOk) { $comparePath } else { "找不到 $comparePath；对比要在跑之前就确认，别等拍完才发现" })))
    }

    $record = [ordered]@{
        schema      = 1
        mode        = 'plan'
        scenario    = $scenarioName
        what        = $definition.What
        exe         = [ordered]@{ path = $exePath; fileVersion = $exeItem.VersionInfo.FileVersion; bytes = $exeItem.Length; lastWrite = $exeItem.LastWriteTime.ToString('o'); sha256 = (Get-ProofSha256 $exePath) }
        arguments   = $arguments
        settleMs    = $settle
        window      = $definition.Window
        output      = $target
        repo        = $facts
        primaryScreen = $monitor
        checks      = $checks
        result      = if (@($checks | Where-Object { -not $_.ok }).Count -eq 0) { 'pass' } else { 'fail' }
    }
    Write-ProofJson $record (Join-Path $target 'plan.json')

    foreach ($check in $checks) {
        Write-Output ("[{0}] {1}：{2}" -f $(if ($check.ok) { '通过' } else { '失败' }), $check.name, $check.detail)
    }
    if ($Doctor) {
        Write-Output "只看不跑：清单在 $(Join-Path $target 'plan.json')"
        if ($record.result -ne 'pass') { exit 1 }
        return
    }
    if ($Plan) {
        Write-Output "计划已写入 $(Join-Path $target 'plan.json')：$($arguments -join ' ')；等 $settle 毫秒；证据窗 $($definition.Window)"
        if ($record.result -ne 'pass') { exit 1 }
        return
    }
    if ($record.result -ne 'pass') { throw '核对没过，不启动程序。上面每一条失败都写明了原因。' }

    $logBefore = Get-ProofLogSnapshot
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    $startInfo = [Diagnostics.ProcessStartInfo]::new($exePath)
    $startInfo.UseShellExecute = $true
    $startInfo.WorkingDirectory = Split-Path -Parent $exePath
    $startInfo.Arguments = ($arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $process = [Diagnostics.Process]::Start($startInfo)

    $handle = [IntPtr]::Zero
    $evidence = [IntPtr]::Zero
    $images = @()
    try {
        $deadline = $stopwatch.ElapsedMilliseconds + 30000
        while ($stopwatch.ElapsedMilliseconds -lt $deadline) {
            if ($process.HasExited) {
                throw "程序启动后立刻退出（退出码 $($process.ExitCode)）：多半是单实例被别人占着，或初始化失败。"
            }
            $process.Refresh()
            if ($process.MainWindowHandle -ne [IntPtr]::Zero) { $handle = $process.MainWindowHandle; break }
            Start-Sleep -Milliseconds 100
        }
        if ($handle -eq [IntPtr]::Zero) { throw '三十秒内没有出现主窗口。' }
        $windowMs = $stopwatch.ElapsedMilliseconds

        if ($definition.Window -eq 'secondary') {
            $deadline = $stopwatch.ElapsedMilliseconds + 15000
            while ($stopwatch.ElapsedMilliseconds -lt $deadline) {
                $others = @([ProofWin32]::WindowsOf($process.Id) | Where-Object { $_ -ne $handle })
                if ($others.Count -gt 0) { $evidence = $others[0]; break }
                Start-Sleep -Milliseconds 200
            }
            if ($evidence -eq [IntPtr]::Zero) { throw '场景要第二个窗口，但十五秒内只有主窗。' }
        }
        else { $evidence = $handle }

        [void][ProofWin32]::SetWindowPos($evidence, $topmost, 0, 0, 0, 0, $keepPlace)
        [void][ProofWin32]::SetForegroundWindow($evidence)
        Start-Sleep -Milliseconds $settle

        # 等待这几秒里别的窗口可能又抢到前面（设置窗口就被主窗压过一次）。截图前再抬一次并核对取样点，
        # 三次都不在自己身上就把这条核对记成失败 —— 那种图不能当证据。
        $bounds = (Get-ProofWindowInfo $evidence).bounds
        $onTop = Test-ProofOnTop $evidence $bounds
        for ($attempt = 0; $attempt -lt 3 -and -not $onTop.Ok; $attempt++) {
            [void][ProofWin32]::SetWindowPos($evidence, $topmost, 0, 0, 0, 0, $keepPlace)
            [void][ProofWin32]::SetForegroundWindow($evidence)
            Start-Sleep -Milliseconds 500
            $bounds = (Get-ProofWindowInfo $evidence).bounds
            $onTop = Test-ProofOnTop $evidence $bounds
        }

        $screenFile = Join-Path $target 'screen.png'
        $bounds = Save-ProofWindow $evidence $screenFile
        $captureMs = $stopwatch.ElapsedMilliseconds

        $index = 1
        foreach ($window in @([ProofWin32]::WindowsOf($process.Id))) {
            if ($window -eq $evidence) { continue }
            $index++
            if ($index -gt 4) { break }
            $extra = Join-Path $target ("window-$index.png")
            try { [void](Save-ProofWindow $window $extra) }
            catch { continue }
        }

        $primaryFlag = $false
        $windowMonitor = [ProofWin32]::MonitorOf($evidence, [ref]$primaryFlag)
        $process.Refresh()
        $metrics = [ordered]@{
            id            = $process.Id
            workingSetMB  = [math]::Round($process.WorkingSet64 / 1MB, 1)
            privateMB     = [math]::Round($process.PrivateMemorySize64 / 1MB, 1)
            cpuMs         = [math]::Round($process.TotalProcessorTime.TotalMilliseconds, 0)
            threads       = $process.Threads.Count
            handles       = $process.HandleCount
        }

        $image = Read-ProofImage $screenFile
        $title = [ProofWin32]::TitleOf($evidence)
        $log = Get-ProofLogTail $logBefore (Join-Path $target 'app-log-tail.txt')

        $checks.Add((New-ProofCheck '证据窗在最前面' $onTop.Ok $onTop.Detail))
        $checks.Add((New-ProofCheck '证据窗开在主屏' $primaryFlag "窗口所在屏 $windowMonitor（主屏=$primaryFlag）"))

        $windows = @()
        foreach ($window in @([ProofWin32]::WindowsOf($process.Id))) {
            $windows += (Get-ProofWindowInfo $window)
        }
        $checks.Add((New-ProofCheck '截到的是真窗口画面' $image.Ok $image.Detail))
        $checks.Add((New-ProofCheck '运行期写了本轮日志' ($log.bytes -gt 0) $log.detail))
        $script:result = [ordered]@{
            schema     = 1
            mode       = 'run'
            scenario   = $scenarioName
            what       = $definition.What
            tag        = $Tag
            startedAt  = (Get-Date).ToString('o')
            repo       = $facts
            exe        = $record.exe
            arguments  = $arguments
            window     = $definition.Window
            windowTitle = $title
            screen     = [ordered]@{ primary = $primaryFlag; monitor = $windowMonitor; bounds = $bounds; request = '--screen=-2（按 IsPrimary 认主屏）' }
            timings    = [ordered]@{ windowMs = [int]$windowMs; settleMs = $settle; captureMs = [int]$captureMs }
            process    = $metrics
            log        = $log
            windows    = $windows
            image      = $image
            checks     = $checks
        }
    }
    catch {
        # 跑挂了也要留一份可查的现场：哪一步、什么错、参数是什么。截图可能是半张，仍然留着。
        $failure = [ordered]@{
            schema    = 1
            mode      = 'run'
            scenario  = $scenarioName
            result    = 'error'
            error     = $_.Exception.Message
            arguments = $arguments
            at        = (Get-Date).ToString('o')
            output    = $target
        }
        Write-ProofJson $failure (Join-Path $target 'manifest.json')
        throw
    }
    finally {
        if ($KeepOpen) {
            Write-Output "窗口留在屏上（-KeepOpen），PID $($process.Id) 由调用者关。"
        }
        else {
            $closed = Stop-ProofWindow $process $evidence
            if (-not $closed) { Write-Output "警告：进程 $($process.Id) 没有按预期退出。" }
        }
        $process.Dispose()
    }

    if ($KeepOpen) {
        $checks.Add((New-ProofCheck '退出后进程结束' $false '-KeepOpen：故意不关，退出这一项不成立'))
    }
    else {
        $stillThere = @(Get-Process -Id $script:result.process.id -ErrorAction SilentlyContinue).Count
        $checks.Add((New-ProofCheck '退出后进程结束' ($stillThere -eq 0) $(if ($stillThere -eq 0) { '进程已退出' } else { '进程仍在' })))
    }

    $kept = @(Get-ChildItem -LiteralPath $target -File)
    $keptNames = ($kept | ForEach-Object { $_.Name }) -join '、'
    $checks.Add((New-ProofCheck '证据文件拍完仍在' ($kept.Count -ge 3) "$($kept.Count) 个文件：$keptNames"))

    if ($Compare) { $script:result['compare'] = (New-ProofCompare $Compare (Join-Path $target 'compare.md')) }

    $script:result['checks'] = $checks
    $failed = @($checks | Where-Object { -not $_.ok })
    $script:result['result'] = if ($failed.Count -eq 0) { 'pass' } else { 'fail' }
    $script:result['artifacts'] = @($kept | ForEach-Object {
            [ordered]@{ name = $_.Name; bytes = $_.Length; sha256 = (Get-ProofSha256 $_.FullName) }
        })

    $manifestPath = Join-Path $target 'manifest.json'
    Write-ProofJson $script:result $manifestPath

    $tagText = ''
    if ($Tag) { $tagText = "；备注：$Tag" }
    $verdict = '通过'
    if ($failed.Count -gt 0) { $verdict = "未通过（$($failed.Count) 条失败）" }
    $commitShort = '-'
    if ($facts.commit) { $commitShort = $facts.commit.Substring(0, [math]::Min(8, $facts.commit.Length)) }
    # 第一项要自己加括号：PowerShell 里逗号比 + 先结合，不括起来会变成「字符串 + 整个数组」，一行就没了。
    $markdown = @(
        ('# 实跑取证：' + $definition.What),
        '',
        "- 场景：``$scenarioName``$tagText",
        "- 结论：$verdict",
        "- 程序：$($script:result.exe.path)（版本 $($script:result.exe.fileVersion)，SHA-256 $($script:result.exe.sha256.Substring(0, 16))…）",
        "- 源码：$($facts.branch) @ $commitShort；未提交改动 $($facts.dirtyCount) 个",
        "- 启动参数：$($arguments -join ' ')",
        "- 窗口出现：$([math]::Round($script:result.timings.windowMs, 0)) 毫秒；再等 $settle 毫秒后截图；窗口 $($script:result.screen.bounds.width)x$($script:result.screen.bounds.height) 于 $($script:result.screen.monitor)，主屏=$($script:result.screen.primary)",
        "- 稳定时占用：工作集 $($metrics.workingSetMB) MB，私有 $($metrics.privateMB) MB，CPU 累计 $($metrics.cpuMs) 毫秒，线程 $($metrics.threads)",
        '',
        '![截图](screen.png)',
        '',
        '| 核对 | 结果 | 说明 |',
        '| --- | --- | --- |'
    )
    foreach ($check in $checks) {
        $markdown += "| $($check.name) | $(if ($check.ok) { '通过' } else { '失败' }) | $($check.detail -replace '\|', '/') |"
    }
    [IO.File]::WriteAllText((Join-Path $target 'proof.md'), (($markdown -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))

    Write-Output ''
    Write-Output "取证目录：$target"
    Write-Output "截图：$(Join-Path $target 'screen.png')（$($image.Width)x$($image.Height)，$($image.Colors) 种颜色）"
    Write-Output "启动：窗口 $([int]$script:result.timings.windowMs) 毫秒出现，$([int]$script:result.timings.captureMs) 毫秒时截下；工作集 $($metrics.workingSetMB) MB，CPU 累计 $($metrics.cpuMs) 毫秒"
    if ($script:result.compare) { Write-Output "对比：$($script:result.compare.file)（基准 $($script:result.compare.baseline)）" }
    if ($failed.Count -gt 0) {
        foreach ($check in $failed) { Write-Output "失败：$($check.name) —— $($check.detail)" }
        exit 1
    }
}

Invoke-Prove
