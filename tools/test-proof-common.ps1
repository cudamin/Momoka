# tools/proof-common.ps1 的判定测试：场景表、程序解析、新鲜度、截图可信度、单实例判定、清单读写。
# 只跑这些纯判定，不启动 Momoka、不碰桌面、不写用户数据；临时文件在 artifacts/proof-common-tests/<guid> 下，跑完删除。
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'proof-common.ps1')
Add-Type -AssemblyName System.Drawing

$root = Join-Path $repo ('artifacts/proof-common-tests/' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$passed = 0
$failed = 0

function Check([string]$Name, [scriptblock]$Body) {
    try { & $Body; $script:passed++; Write-Output "通过 $Name" }
    catch { $script:failed++; Write-Output "失败 $Name：$($_.Exception.Message)" }
}

try {
    Check '场景表认得 home，也认得大小写与空白' {
        $homeScenario = Get-ProofScenario 'HOME '
        if (-not $homeScenario) { throw '没有解析出 home' }
        if ($homeScenario.Args.Count -ne 0) { throw 'home 不该带展示开关' }
        $library = Get-ProofScenario 'library'
        if ($library.Args -notcontains '--show-library') { throw 'library 的场景开关丢了' }
        if ($library.Window -ne 'main') { throw 'library 的证据窗不是主窗' }
        if ((Get-ProofScenario 'settings').Window -ne 'secondary') { throw 'settings 的证据窗该是第二个窗口' }
        if ((Get-ProofScenario 'home').SettleMs -le 0) { throw '等待时间没有给出' }
    }

    Check '未知场景与空场景返回空' {
        if (Get-ProofScenario 'nope') { throw '未知场景不该解析' }
        if (Get-ProofScenario '') { throw '空场景不该解析' }
        if (Get-ProofScenario '   ') { throw '空白场景不该解析' }
    }

    Check '默认程序路径指向本树发布件，缺文件就拒绝' {
        $publish = Join-Path $root 'artifacts/publish/win-x64/Momoka.exe'
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $publish))
        [IO.File]::WriteAllText($publish, 'anonymous fixture, never launched')
        $resolved = Resolve-ProofExecutable '' $root
        if ($resolved -ne $publish) { throw "默认路径不对：$resolved" }
        $explicit = Join-Path $root 'explicit/Momoka.exe'
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $explicit))
        [IO.File]::WriteAllText($explicit, 'anonymous fixture, never launched')
        if ((Resolve-ProofExecutable $explicit $root) -ne $explicit) { throw '显式路径没有生效' }
        $rejected = $false
        try { Resolve-ProofExecutable (Join-Path $root 'missing.exe') $root | Out-Null } catch { $rejected = $true }
        if (-not $rejected) { throw '缺文件时没有拒绝' }
    }

    Check '程序名不是 Momoka.exe 就拒绝' {
        $other = Join-Path $root 'Other.exe'
        [IO.File]::WriteAllText($other, 'anonymous fixture, never launched')
        $rejected = $false
        try { Resolve-ProofExecutable $other $root | Out-Null } catch { $rejected = $true }
        if (-not $rejected) { throw '别的可执行文件没有被拒绝' }
    }

    Check '程序比源码旧就报不新鲜，比源码新就放行' {
        $newer = Join-Path $root 'newer.txt'
        [IO.File]::WriteAllText($newer, 'x')
        [IO.File]::SetLastWriteTimeUtc($newer, [datetime]::UtcNow.AddMinutes(-10))
        $fresh = Compare-ProofFreshness (Join-Path $root 'artifacts/publish/win-x64/Momoka.exe') $root @($newer)
        if (-not $fresh.Ok) { throw "程序较新却被判旧：$($fresh.Detail)" }
        [IO.File]::SetLastWriteTimeUtc($newer, [datetime]::UtcNow.AddMinutes(10))
        $stale = Compare-ProofFreshness (Join-Path $root 'artifacts/publish/win-x64/Momoka.exe') $root @($newer)
        if ($stale.Ok) { throw '程序较旧却判新鲜' }
        if ($stale.Detail -notmatch '旧') { throw "说明没写清旧在什么地方：$($stale.Detail)" }
        $empty = Compare-ProofFreshness (Join-Path $root 'artifacts/publish/win-x64/Momoka.exe') $root @()
        if (-not $empty.Ok) { throw '没有可比文件时不该阻断' }
    }

    Check '全窗一个颜色的截图不算证据' {
        $blank = Join-Path $root 'blank.png'
        $bitmap = New-Object Drawing.Bitmap 800, 600
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear([Drawing.Color]::FromArgb(255, 20, 22, 28))
        $graphics.Dispose()
        $bitmap.Save($blank, [Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        $solid = Read-ProofImage $blank
        if ($solid.Ok) { throw '纯色图被当成真画面' }
        if ($solid.Colors -gt 2) { throw "纯色图数出了 $($solid.Colors) 种颜色" }
    }

    Check '有内容的截图通过，尺寸与颜色都被读出来' {
        $content = Join-Path $root 'content.png'
        $bitmap = New-Object Drawing.Bitmap 900, 640
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear([Drawing.Color]::FromArgb(255, 18, 20, 26))
        $random = [Random]::new(7)
        for ($i = 0; $i -lt 200; $i++) {
            $brush = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, $random.Next(0, 255), $random.Next(0, 255), $random.Next(0, 255)))
            $graphics.FillRectangle($brush, $random.Next(0, 880), $random.Next(0, 620), 12, 12)
            $brush.Dispose()
        }
        $graphics.Dispose()
        $bitmap.Save($content, [Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        $image = Read-ProofImage $content
        if (-not $image.Ok) { throw "有内容的图被判空：$($image.Detail)" }
        if ($image.Width -ne 900 -or $image.Height -ne 640) { throw "尺寸读错：$($image.Width)x$($image.Height)" }
        if ($image.Colors -lt 16) { throw "颜色数太低：$($image.Colors)" }
        $missing = Read-ProofImage (Join-Path $root 'none.png')
        if ($missing.Ok) { throw '不存在的截图被判通过' }
    }

    Check '有 Momoka 在跑就不许取证，明细里带 PID' {
        $none = Test-ProofNoRunningInstance @()
        if (-not $none.Ok) { throw "空列表被判占用：$($none.Detail)" }
        $busy = Test-ProofNoRunningInstance @([pscustomobject]@{ Id = 4242; Path = 'C:\somewhere\Momoka.exe' })
        if ($busy.Ok) { throw '有实例在跑却判空闲' }
        if ($busy.Detail -notmatch '4242') { throw "明细没写 PID：$($busy.Detail)" }
    }

    Check '桌面锁检查给出可判定结果' {
        $lock = Test-ProofDesktopLock ($env:USERDOMAIN + '\' + $env:USERNAME)
        if ($null -eq $lock.Ok) { throw '没有给出 Ok' }
        if ([string]::IsNullOrWhiteSpace($lock.Detail)) { throw '没有给出说明' }
    }

    Check '清单写盘后能原样读回，中文不坏' {
        $manifest = New-ProofManifest ([ordered]@{
                scenario = 'library'
                tag      = '修完弹幕匹配后'
                timings  = [ordered]@{ windowMs = 812; settleMs = 8000 }
                checks   = @((New-ProofCheck '证据窗开在主屏' $true '主屏'))
            })
        $path = Join-Path $root 'manifest.json'
        Write-ProofJson $manifest $path
        $text = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8)
        if ($text -notmatch '修完弹幕匹配后') { throw '中文没有按 UTF-8 落盘' }
        $back = $text | ConvertFrom-Json
        if ($back.schema -ne 1) { throw 'schema 丢了' }
        if ($back.scenario -ne 'library') { throw '场景丢了' }
        if ($back.checks[0].name -ne '证据窗开在主屏') { throw '核对项丢了' }
        if ($back.timings.windowMs -ne 812) { throw '时间读数丢了' }
    }

    Check '时长按毫秒与秒分别显示' {
        if ((Format-ProofDuration 812) -notmatch '毫秒') { throw '毫秒档写法不对' }
        if ((Format-ProofDuration 2400) -notmatch '秒') { throw '秒档写法不对' }
    }
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}

Write-Output "共 $($passed + $failed) 项，通过 $passed，失败 $failed；只跑判定函数，不启动程序、不占用桌面。"
if ($failed -gt 0) { exit 1 }
