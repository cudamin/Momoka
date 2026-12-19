# 实跑取证的判定函数：场景表、程序新鲜度、截图可信度、桌面独占、清单读写。
# 这里只做判定，不启动、不结束任何进程；tools/prove.ps1 与它的测试共用同一份实现。
# 约定：函数返回可判定的对象（Ok/Detail），把「为什么」留在 Detail 里，由调用方决定是硬红还是记录。

function Get-ProofScenarioTable {
    # Window：哪一扇窗是这次的证据窗。settings 是第二个窗口，其余都是主窗。
    # SettleMs：窗口出现之后还要等多久。主页三趟请求约 6 秒；换页的几档多等两秒。
    return [ordered]@{
        home     = @{ Args = @(); Window = 'main'; SettleMs = 6000; What = '主页：真实账号数据、轮播与货架' }
        library  = @{ Args = @('--show-library'); Window = 'main'; SettleMs = 8000; What = '媒体库：分类栏、排序菜单与卡片墙' }
        detail   = @{ Args = @('--show-detail'); Window = 'main'; SettleMs = 8000; What = '详情页：点第一张海报后的详情页' }
        episode  = @{ Args = @('--show-episode'); Window = 'main'; SettleMs = 8000; What = '集页：详情页再点一张卡后的单集页' }
        settings = @{ Args = @('--show-settings'); Window = 'secondary'; SettleMs = 8000; What = '设置窗口：界面分类的卡片' }
        menu     = @{ Args = @('--show-menu'); Window = 'main'; SettleMs = 8000; What = '主页第一张卡的「更多」菜单' }
    }
}

function Get-ProofScenario([string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Name)) { return $null }
    $table = Get-ProofScenarioTable
    if (-not $table.Contains($Name.Trim().ToLowerInvariant())) { return $null }
    return $table[$Name.Trim().ToLowerInvariant()]
}

function Resolve-ProofExecutable([string]$Executable, [string]$RepositoryRoot) {
    # 显式 -Exe 必须看场景：home 可验上架发布件，--show-* 场景由 prove.ps1 默认改指带探针验证件。
    $path = if ([string]::IsNullOrWhiteSpace($Executable)) {
        Join-Path $RepositoryRoot 'artifacts/publish/win-x64/Momoka.exe'
    }
    else { $Executable }
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "取证程序不存在：$path。先发布本树，或用 -Exe 指定已有程序。"
    }
    $resolved = (Resolve-Path -LiteralPath $path).ProviderPath
    if ([IO.Path]::GetFileName($resolved) -ne 'Momoka.exe') {
        throw "取证程序必须叫 Momoka.exe，实际是 $(Split-Path -Leaf $resolved)；别的可执行文件拍不出这个程序的窗口。"
    }
    return $resolved
}

function Get-ProofTrackedSource([string]$RepositoryRoot, [string[]]$Paths) {
    # 传了 Paths 就只看这些文件（测试用）；否则问 git 要受版本控制的源码，忽略 bin/obj。
    $files = @()
    if ($Paths) {
        $files = @($Paths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
    }
    else {
        $previous = [Console]::OutputEncoding
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        try {
            $raw = @(& git -C $RepositoryRoot -c core.quotepath=false ls-files -- src '*.props' '*.csproj' 'global.json')
            if ($LASTEXITCODE -ne 0) { throw '无法枚举当前工作树的源码文件。' }
        }
        finally { [Console]::OutputEncoding = $previous }
        $files = @($raw | Where-Object { $_ } | ForEach-Object { Join-Path $RepositoryRoot $_ } |
            Where-Object { $_ -match '\.(cs|xaml|csproj|props|json)$' -and $_ -notmatch '[\\/](bin|obj)[\\/]' } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
    }
    if ($files.Count -eq 0) { return $null }
    $newest = $files | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
    return [pscustomobject]@{
        Path     = $newest
        Utc      = (Get-Item -LiteralPath $newest).LastWriteTimeUtc
        Count    = $files.Count
    }
}

function Compare-ProofFreshness([string]$ExePath, [string]$RepositoryRoot, [string[]]$Paths) {
    # 发布件比源码新才算「这份 exe 就是这棵树」。允许 2 秒容差：同一轮构建里 exe 与源码几乎同时落盘。
    $exe = Get-Item -LiteralPath $ExePath
    $newest = Get-ProofTrackedSource $RepositoryRoot $Paths
    if (-not $newest) {
        return [pscustomobject]@{ Ok = $true; Detail = '没有可比对的源码文件，跳过新鲜度'; Seconds = $null }
    }
    $seconds = [math]::Round(($exe.LastWriteTimeUtc - $newest.Utc).TotalSeconds, 1)
    $ok = $seconds -ge -2
    $detail = if ($ok) {
        "程序比最新源码新 $([math]::Ceiling($seconds)) 秒（最新源码 $(Split-Path -Leaf $newest.Path)）"
    }
    else {
        "程序比源码旧 $([math]::Ceiling(-$seconds)) 秒：最新源码 $(Split-Path -Leaf $newest.Path)，先重新发布再取证"
    }
    return [pscustomobject]@{ Ok = $ok; Detail = $detail; Seconds = $seconds }
}

function Get-ProofSha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
        finally { $sha.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Read-ProofImage([string]$Path) {
    # 「文件存在」不等于「拍到东西」。全窗一个颜色的 PNG 说明抓到的是空窗或桌面底色，按失败算。
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return [pscustomobject]@{ Ok = $false; Bytes = 0; Width = 0; Height = 0; Colors = 0; Detail = '截图不存在' }
    }
    $bytes = (Get-Item -LiteralPath $Path).Length
    Add-Type -AssemblyName System.Drawing
    $bitmap = $null
    try { $bitmap = [Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $Path).ProviderPath) }
    catch { return [pscustomobject]@{ Ok = $false; Bytes = $bytes; Width = 0; Height = 0; Colors = 0; Detail = "不是可读的图片：$($_.Exception.Message)" } }
    try {
        $colors = [Collections.Generic.HashSet[int]]::new()
        $stepX = [math]::Max(1, [int]($bitmap.Width / 32))
        $stepY = [math]::Max(1, [int]($bitmap.Height / 32))
        for ($x = 0; $x -lt $bitmap.Width; $x += $stepX) {
            for ($y = 0; $y -lt $bitmap.Height; $y += $stepY) {
                $pixel = $bitmap.GetPixel($x, $y)
                [void]$colors.Add((($pixel.R -band 0xF8) -shl 16) -bor (($pixel.G -band 0xF8) -shl 8) -bor ($pixel.B -band 0xF8))
            }
        }
        $distinct = $colors.Count
        $ok = $bytes -ge 8192 -and $distinct -ge 16 -and $bitmap.Width -ge 320 -and $bitmap.Height -ge 240
        $detail = if ($ok) { "$($bitmap.Width)x$($bitmap.Height)，$distinct 种颜色，$([math]::Round($bytes / 1KB)) KB" }
        else { "画面不像真窗口：$($bitmap.Width)x$($bitmap.Height)，$distinct 种颜色，$([math]::Round($bytes / 1KB)) KB" }
        return [pscustomobject]@{ Ok = $ok; Bytes = $bytes; Width = $bitmap.Width; Height = $bitmap.Height; Colors = $distinct; Detail = $detail }
    }
    finally { $bitmap.Dispose() }
}

function Test-ProofNoRunningInstance([object[]]$Processes) {
    # 单实例互斥锁在场时，新启动的那个会去激活已有窗口然后退出 —— 拍到的会是别人那份程序。
    $alive = @($Processes | Where-Object { $_ -and $null -ne $_.Id })
    if ($alive.Count -eq 0) { return [pscustomobject]@{ Ok = $true; Detail = '没有正在运行的 Momoka' } }
    $names = ($alive | ForEach-Object {
        $path = try { $_.Path } catch { '' }
        "PID $($_.Id)$(if ($path) { "（$path）" } else { '' })"
    }) -join '、'
    return [pscustomobject]@{
        Ok     = $false
        Detail = "Momoka 正在运行：$names。单实例会让本次启动去激活已有窗口，先正常关闭它（不结束他人进程）"
    }
}

function Test-ProofDesktopLock([string]$Identity) {
    # 与 SelfCheckRun 同一个名字：自检、探针和本工具的实跑共用一张桌面，必须串行。
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Identity)) } finally { $sha.Dispose() }
    $name = 'Local\Momoka.SelfCheck.v1.' + ([BitConverter]::ToString($hash) -replace '-', '').Substring(0, 24)
    $mutex = $null
    try {
        $mutex = [Threading.Mutex]::OpenExisting($name)
        if ($mutex.WaitOne(0)) { $mutex.ReleaseMutex(); return [pscustomobject]@{ Ok = $true; Detail = '桌面锁空闲' } }
        return [pscustomobject]@{ Ok = $false; Detail = '已有当前用户的自检或探针占着桌面锁，等它退出再跑' }
    }
    catch [Threading.AbandonedMutexException] {
        return [pscustomobject]@{ Ok = $true; Detail = '桌面锁前任已退出（未释放），视为空闲' }
    }
    catch [Threading.WaitHandleCannotBeOpenedException] {
        return [pscustomobject]@{ Ok = $true; Detail = '桌面锁不存在（无人占用）' }
    }
    finally { if ($mutex) { $mutex.Dispose() } }
}

function New-ProofCheck([string]$Name, [bool]$Ok, [string]$Detail) {
    return [ordered]@{ name = $Name; ok = $Ok; detail = $Detail }
}

function New-ProofManifest([hashtable]$Values) {
    $manifest = [ordered]@{ schema = 1 }
    foreach ($key in $Values.Keys) { $manifest[$key] = $Values[$key] }
    return $manifest
}

function Write-ProofJson($Value, [string]$Path) {
    $json = $Value | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText($Path, $json + "`n", [Text.UTF8Encoding]::new($false))
}

function Format-ProofDuration([double]$Milliseconds) {
    if ($Milliseconds -ge 1000) { return ('{0:N2} 秒' -f ($Milliseconds / 1000)) }
    return ('{0:N0} 毫秒' -f $Milliseconds)
}
