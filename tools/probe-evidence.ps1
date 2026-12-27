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

function Read-ProbeEvidence([string]$Directory, [string[]]$Selected) {
    $json = Get-JsonPath $Directory
    $folder = Split-Path $json -Parent
    $scopePath = Join-Path $folder 'shell-probe-scope.txt'
    if (-not (Test-Path -LiteralPath $scopePath -PathType Leaf)) { throw "探针没有写出分区清单：$scopePath" }
    $scope = Read-ProbeEvidenceFile $scopePath
    Assert-ProbeScope $scope.Text $Selected
    $report = Read-ProbeEvidenceFile $json
    $checks = @(ConvertFrom-ProbeChecks $json $report.Text)
    return [pscustomobject]@{
        Directory = $Directory
        Sections = $Selected
        Checks = $checks
        Failed = @($checks | Where-Object { -not $_.Passed })
        ReportBytes = $report.Bytes
        ScopeBytes = $scope.Bytes
        ReportSha256 = $report.Sha256
        ScopeSha256 = $scope.Sha256
        PairMarker = Get-PairMarker $folder
    }
}

function Write-ProbeEvidence($Evidence, [string]$Archive, [string]$ScreenNote, [string]$ScreenActual) {
    $runDirectory = $Evidence.Directory
    [IO.File]::WriteAllBytes((Join-Path $Archive 'shell-probe.json'), $Evidence.ReportBytes)
    [IO.File]::WriteAllBytes((Join-Path $Archive 'shell-probe-scope.txt'), $Evidence.ScopeBytes)
    # 对原始日志或组合子目录重判时也要保留身份，防止诊断副本成为单屏基线。
    if ($Evidence.PairMarker) { Copy-Item -LiteralPath $Evidence.PairMarker -Destination $Archive }
    $requestText = if ($ScreenNote) { $ScreenNote } else { '缺少原始运行请求记录' }
    $actualText = if ($ScreenActual) { $ScreenActual } else { '没有开屏记录' }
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
