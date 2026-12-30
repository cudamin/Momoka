function Get-JsonPath([string]$Directory) {
    $candidates = @(
        (Join-Path $Directory 'logs/shell-probe.json'),
        (Join-Path $Directory 'shell-probe.json')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    throw "目录里没有 shell-probe.json：$Directory"
}

function Assert-UniqueCheckName([hashtable]$Names, [string]$Name, [string]$Source) {
    if ($Names.ContainsKey($Name)) { throw "${Source}存在重名检查，无法按名称比较：$Name" }
    $Names[$Name] = $true
}

function ConvertFrom-ProbeChecks([string]$JsonPath, [string]$Text) {
    try {
        # Windows PowerShell 保留外层数组，PowerShell 7 默认展开它，单项分区会丢失数组身份。
        $options = @{}
        if ($PSVersionTable.PSVersion.Major -ge 7) { $options.NoEnumerate = $true }
        $data = ConvertFrom-Json -InputObject $Text @options
    } catch {
        throw "探针报告不是合法 JSON：$JsonPath；$($_.Exception.Message)"
    }
    if ($null -eq $data) { throw "探针报告没有执行任何检查：$JsonPath" }
    if ($data -isnot [System.Array]) { throw "探针报告必须是检查数组：$JsonPath" }
    if ($data.Count -eq 0) { throw "探针报告没有执行任何检查：$JsonPath" }
    $checks = @()
    $names = @{}
    foreach ($item in $data) {
        $name = [string]$item.Name
        if (-not $name) { throw "探针报告存在空名称：$JsonPath" }
        Assert-UniqueCheckName $names $name '探针报告'
        if ($item.Passed -isnot [bool]) { throw "探针报告缺少布尔 Passed：$name" }
        $checks += [pscustomobject]@{
            Name = $name
            Passed = [bool]$item.Passed
            Detail = [string]$item.Detail
        }
    }
    return $checks
}

function Get-PairMarker([string]$Folder) {
    foreach ($name in @('probe-secondary.json', 'dual-screen.json')) {
        $file = Join-Path $Folder $name
        if (Test-Path -LiteralPath $file -PathType Leaf) { return $file }
    }
    if ((Split-Path $Folder -Leaf) -in @('primary', 'secondary')) {
        $file = Join-Path (Split-Path $Folder -Parent) 'dual-screen.json'
        if (Test-Path -LiteralPath $file -PathType Leaf) { return $file }
    }
}

function Assert-ProbeScope([string]$Text, [string[]]$Selected) {
    $first = ($Text -split '\r\n|\r|\n', 2)[0] -replace '^\s*执行区域：', ''
    $actual = @($first -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
    $expected = @($Selected | ForEach-Object { $_.ToLowerInvariant() })
    if ($actual.Count -eq 1 -and $actual[0] -eq '全量') {
        if ($selected.Count -eq $allSections.Count) { return }
        throw "全量报告不能当作分区报告使用；分区报告必须由 --probe-section 生成。"
    }
    $missing = @($expected | Where-Object { $actual -notcontains $_ })
    $extra = @($actual | Where-Object { $expected -notcontains $_ })
    if ($missing.Count -or $extra.Count) {
        throw "探针实际分区与请求不一致：缺 $($missing -join ',')；多 $($extra -join ',')"
    }
}

# 保留包括 BOM 和换行在内的原始字节。解码、计算摘要和归档都不再打开源文件。
function Read-ProbeEvidenceFile([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $stream = [IO.MemoryStream]::new($bytes, $false)
    $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8, $true)
    try {
        $text = $reader.ReadToEnd()
        $stream.Position = 0
        $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
        return @{ Bytes = $bytes; Text = $text; Sha256 = $hash }
    } finally { $reader.Dispose() }
}

function Get-ScreenLine([string]$RunDirectory) {
    # 只取本轮开窗记录。各页面仍须在操作和截图时核实窗口位置。
    $logs = Join-Path $RunDirectory 'logs'
    if (-not (Test-Path -LiteralPath $logs -PathType Container)) { return '' }
    # 同一轮可能跨午夜，次日的日志通常没有开窗行。只在本轮目录内由新到旧查找。
    $files = Get-ChildItem -LiteralPath $logs -File -Filter 'app-*.log' -ErrorAction Stop |
        Sort-Object LastWriteTimeUtc, Name -Descending
    foreach ($file in $files) {
        $line = Select-String -LiteralPath $file.FullName -Pattern '主窗口开在第' -Encoding utf8 -ErrorAction Stop |
            Select-Object -Last 1
        if ($line) { return ([string]$line.Line -replace '^.*主窗口开在第', '主窗口开在第').Trim() }
    }
    return ''
}

function Read-ArchivedRun([string]$Directory, [string]$ReportSha256, [string]$ScopeSha256) {
    $path = Join-Path $Directory 'summary.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    $summary = Get-Content -LiteralPath $path -Raw -Encoding utf8 | ConvertFrom-Json
    if ($summary.kind -ne 'probe-gate') { throw "不是探针门禁回执：$path" }
    if ($summary.schemaVersion -eq 2) {
        if ($ReportSha256 -cne $summary.reportSha256 -or $ScopeSha256 -cne $summary.scopeSha256) {
            throw "归档报告或分区清单与运行回执不一致：$path"
        }
        return $summary.originalRun
    }
    if ($summary.schemaVersion -ne 1) { throw "不支持的探针门禁回执版本：$path" }

    # 旧版 run 会记录退出码，旧版 analyze 一律留空。
    if ($null -eq $summary.hostExitCode) { return $null }
    return [pscustomobject]@{
        directory = $summary.sourceDirectory
        processId = $null
        executable = $null
        executableSha256 = $null
        assemblySha256 = $null
        exitCode = $summary.hostExitCode
        screen = $summary.screen
        screenActual = $summary.screenActual
        verdict = $summary.verdict
    }
}

function Get-ArchivedScreenLine([string]$Directory, $Receipt) {
    $path = Join-Path $Directory 'screen.txt'
    # 旧归档可能只剩原回执。有 screen.txt 时两行都须与回执一致，不能跳过损坏或重复的记录。
    if (-not (Test-Path -LiteralPath $path)) { return Get-ScreenLine $Directory }
    $lines = [IO.File]::ReadAllLines($path, [Text.Encoding]::UTF8)
    if ($Receipt) {
        # 缺开屏记录的失败归档仍可重判为失败，兼容两版占位文案。
        $expected = if ($Receipt.screenActual) { "实际：$($Receipt.screenActual)" }
            else { '实际：没有开屏记录', '实际：本轮运行日志里没有开屏记录' }
        if ($lines.Length -ne 2 -or $lines[0] -cne "请求：$($Receipt.screen)" -or $lines[1] -cnotin @($expected)) {
            throw "归档开屏记录与运行回执不一致：$Directory"
        }
        return $Receipt.screenActual
    }
    # 只有旧报告时保留最后一条开窗记录供排查，调用方仍按缺原始回执处理。
    for ($index = $lines.Length - 1; $index -ge 0; $index--) {
        if ($lines[$index] -cmatch '^实际：(主窗口开在第 .+)$') { return $Matches[1] }
    }
    return ''
}

# 启动参数和回执使用同一种选屏表示，旧回执也按原请求核对。
function Get-ProbeScreenRequest([int]$Number) {
    if ($Number -eq 0) { return @{ Argument = '--screen=-2'; Note = '主屏（--screen=-2，按 Windows 的 IsPrimary 认）' } }
    return @{ Argument = "--screen=$Number"; Note = "枚举第 $Number 块（--screen=$Number）" }
}

function Test-ProbeScreenRequest([string]$Actual, [string]$Request, [string]$Role, [string]$Display) {
    $observed = [regex]::Match($Actual,
        '^主窗口开在第 (?<index>[1-9][0-9]*) 块屏幕（共 (?<count>[1-9][0-9]*) 块，(?<role>主屏|非主屏)）(?:，(?<details>.*))?\z')
    $index = $count = 0
    if (-not $observed.Success -or -not [int]::TryParse($observed.Groups['index'].Value, [ref]$index) -or
        -not [int]::TryParse($observed.Groups['count'].Value, [ref]$count) -or $index -gt $count) { return $false }
    if ($count -eq 1 -and $observed.Groups['role'].Value -ceq '非主屏') { return $false }

    # 组合和独立派单还须与宿主确认的角色及显示器一致。单屏旧日志没有显示器编号。
    if ($Role) {
        return $count -gt 1 -and $observed.Groups['role'].Value -ceq $Role -and $Display -cmatch '^[0-9]+\z' -and
            $observed.Groups['details'].Value.EndsWith("，显示器 $Display", [StringComparison]::Ordinal)
    }
    if ($Request -ceq (Get-ProbeScreenRequest 0).Note) { return $observed.Groups['role'].Value -ceq '主屏' }
    return $index -le 9 -and $Request -ceq (Get-ProbeScreenRequest $index).Note
}

function Read-ProbeEvidence([string]$Directory, [string[]]$Selected, [string]$Request,
    [string]$Role, [string]$Display, [switch]$Replay) {
    $json = Get-JsonPath $Directory
    $folder = Split-Path $json -Parent
    $scopePath = Join-Path $folder 'shell-probe-scope.txt'
    if (-not (Test-Path -LiteralPath $scopePath -PathType Leaf)) { throw "探针没有写出分区清单：$scopePath" }
    $scope = Read-ProbeEvidenceFile $scopePath
    Assert-ProbeScope $scope.Text $Selected
    $report = Read-ProbeEvidenceFile $json
    $checks = @(ConvertFrom-ProbeChecks $json $report.Text)
    $receipt = $null
    if ($Replay) {
        $receipt = Read-ArchivedRun $Directory $report.Sha256 $scope.Sha256
        $actual = Get-ArchivedScreenLine $Directory $receipt
        if ($receipt) {
            if ($actual -and $actual -cne $receipt.screenActual) { throw "归档开屏记录与运行回执不一致：$Directory" }
            $Request = $receipt.screen
            $actual = $receipt.screenActual
        }
    } else {
        $actual = Get-ScreenLine $Directory
    }
    return [pscustomobject]@{
        Directory = $Directory
        Sections = $Selected
        OriginalRun = $receipt
        Screen = $Request
        ScreenActual = $actual
        ScreenMatches = Test-ProbeScreenRequest $actual $Request $Role $Display
        Checks = $checks
        Failed = @($checks | Where-Object { -not $_.Passed })
        ReportBytes = $report.Bytes
        ScopeBytes = $scope.Bytes
        ReportSha256 = $report.Sha256
        ScopeSha256 = $scope.Sha256
        PairMarker = Get-PairMarker $folder
    }
}

function Write-ProbeEvidence($Evidence, [string]$Archive) {
    $runDirectory = $Evidence.Directory
    [IO.File]::WriteAllBytes((Join-Path $Archive 'shell-probe.json'), $Evidence.ReportBytes)
    [IO.File]::WriteAllBytes((Join-Path $Archive 'shell-probe-scope.txt'), $Evidence.ScopeBytes)
    # 对原始日志或组合子目录重判时也要保留身份，防止诊断副本成为单屏基线。
    if ($Evidence.PairMarker) { Copy-Item -LiteralPath $Evidence.PairMarker -Destination $Archive }
    $requestText = if ($Evidence.Screen) { $Evidence.Screen } else { '缺少原始运行请求记录' }
    $actualText = if ($Evidence.ScreenActual) { $Evidence.ScreenActual } else { '没有开屏记录' }
    [IO.File]::WriteAllText((Join-Path $Archive 'screen.txt'),
        "请求：$requestText`n实际：$actualText`n", $utf8)
    $screens = @(Get-ChildItem -LiteralPath $runDirectory -Recurse -File -Filter '*.png' -ErrorAction SilentlyContinue)
    $lines = @("共 $($screens.Count) 张截图", '原始目录：' + [IO.Path]::GetFullPath($runDirectory))
    foreach ($screen in $screens) {
        $lines += ('{0}  {1} 字节' -f $screen.FullName, $screen.Length)
        if ($CopyScreenshots) {
            $relative = $screen.FullName.Substring([IO.Path]::GetFullPath($runDirectory).Length).TrimStart('\', '/')
            $target = Join-Path $Archive ('screens/' + $relative)
            [IO.Directory]::CreateDirectory((Split-Path $target -Parent)) | Out-Null
            Copy-Item -LiteralPath $screen.FullName -Destination $target
        }
    }
    [IO.File]::WriteAllText((Join-Path $Archive 'screens.txt'), ($lines -join "`n") + "`n", $utf8)
}
