#requires -Version 5.1
[CmdletBinding()]
param([string]$Exe)

# 默认生成离线合成发布件。指定 -Exe 时只核对和打包本树真实验证件，两种模式均不启动程序。
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'regression-output.ps1')
. (Join-Path $PSScriptRoot 'probe-queue.ps1')
. (Join-Path $PSScriptRoot 'mpv-payload-fixture.ps1')
$repo = Split-Path -Parent $PSScriptRoot
$batch = New-RegressionOutput $repo (Join-Path $repo ('artifacts/vm-kit-tests/' + [guid]::NewGuid().ToString('N').Substring(0,12)))
$scratch = New-RegressionOutput $repo (Join-Path $batch 'tmp')
$destination = New-RegressionOutput $repo (Join-Path $scratch 'kit')
Write-Output "虚拟机验证包测试证据 $batch"
$cases = [Collections.Generic.List[string]]::new()
$canary = 'fixture-' + [guid]::NewGuid().ToString('N')

# 只载入门禁的构建身份函数，避免执行门禁本身。
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'probe-gate.ps1'), [ref]$null, [ref]$null)
$node = $ast.Find({ param($item)
    $item -is [Management.Automation.Language.FunctionDefinitionAst] -and $item.Name -eq 'Get-ProbeBuild'
}, $false)
. ([scriptblock]::Create($node.Extent.Text))

function Assert-Rejected([string]$Case, [string]$Reason, [scriptblock]$Action) {
    try { $null = & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Reason -or $_.Exception.Message.Contains($canary)) { throw }
        if (@(Get-ChildItem -LiteralPath $destination -Force).Count) { throw "拒绝后不应发出验证包：$Case" }
        $cases.Add($Case)
        return
    }
    throw "应拒绝：$Case"
}

function Confirm-Kit($Kit, [int]$ExpectedFixtures) {
    $list = [IO.File]::ReadAllText($Kit.Manifest)
    # 直接赋值在两版 PowerShell 下都得到数组；5.1 的 @(...) 会把整个数组当成一个元素。
    $rows = ConvertFrom-Json -InputObject $list
    if ($rows -isnot [System.Array]) { throw '验证包清单必须是数组。' }
    if ($Kit.Count -ne $rows.Count -or $Kit.ArchiveHash -cne (Get-FileHash -LiteralPath $Kit.Archive).Hash -or
        $Kit.ManifestHash -cne (Get-FileHash -LiteralPath $Kit.Manifest).Hash -or $Kit.BuildHash -cne $spec.BuildHash -or
        $list.Contains($canary) -or $rows.path -match ':' -or $list.Contains('/')) { throw '封包摘要或清单异常。' }
    $archive = [IO.Compression.ZipFile]::OpenRead($Kit.Archive)
    try {
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($row in $rows) {
            $name = $row.path.Replace('\','/')
            if (-not $names.Add($name)) { throw '清单文件名重复。' }
            $entry = $archive.GetEntry($name)
            $stream = $entry.Open()
            try {
                if ($row.hash -cne (Get-FileHash -InputStream $stream).Hash) { throw '压缩内容与清单字节不符。' }
            } finally { $stream.Dispose() }
            $source = if ($name.StartsWith('artifacts/probe-publish/win-x64/')) {
                Join-Path $publish $name.Substring('artifacts/probe-publish/win-x64/'.Length)
            } else { Join-Path $spec.Root $name }
            if ($row.hash -cne (Get-FileHash -LiteralPath $source).Hash) { throw '压缩内容与本次输入不一致。' }
        }
        if ($archive.Entries.Count -ne $Kit.Count -or
            @($names | Where-Object { $_ -like 'tests/fixtures/*' }).Count -ne $ExpectedFixtures -or
            @($names | Where-Object { $_ -like 'tools/*' }).Count -ne 9 -or
            $Kit.Count -ne (@(Get-ChildItem -LiteralPath $publish -File -Recurse).Count + 9 + $ExpectedFixtures) -or
            -not $names.Contains('tools/probe-vm-guest.ps1') -or -not $names.Contains('tools/probe-gate.ps1')) {
            throw '验证件、门禁工具或夹具数量不符。'
        }
    } finally { $archive.Dispose() }
    $cases.Add('逐项回读 ZIP 对照清单和本树输入')
}

if ($Exe) {
    . (Join-Path $PSScriptRoot 'probe-vm-kit.ps1')
    $target = [IO.Path]::GetFullPath($Exe)
    Assert-ProbeVmTarget $repo $target
    $publish = [IO.Path]::GetDirectoryName($target)
    $spec = @{ Root = $repo; Target = $target; BuildHash = (Get-ProbeBuild $target).Hash
        Destination = $destination; Sections = @('calendar','library','moviepilot-subscription-detail') }
    $kit = New-ProbeVmKit @spec
    Confirm-Kit $kit 8
} else {
    $fixture = & { Set-StrictMode -Off; New-MpvPayloadFixture $repo (Join-Path $scratch 'f') }
    $tree = $fixture.repository
    $publish = New-RegressionOutput $tree (Join-Path $tree 'artifacts/候选 验证件/win-x64')
    $toolDir = Join-Path $tree 'tools'
    [void][IO.Directory]::CreateDirectory($toolDir)
    $files = @('regression-output.ps1','verify-publish.ps1','verify-mpv-payload.ps1','mpv-payload-common.ps1',
        'mpv-payload-dependencies.ps1','mpv-nuget-content-hash.ps1')
    $files += @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'probe-*.ps1' -Name)
    foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $toolDir }
    . (Join-Path $toolDir 'probe-vm-kit.ps1')
    $output = (Get-Item -Path "$tree\src\Momoka.Shell\bin\x64\Release\*\win-x64").FullName
    Get-ChildItem -LiteralPath $fixture.publish | Copy-Item -Destination $publish -Recurse
    # 合成夹具带说明，实际发布不带该说明。补齐验证件的隔离标记和对应编译资源。
    Remove-Item -LiteralPath "$publish\shaders\README.md"
    foreach ($name in 'Momoka.pri','Momoka.runtimeconfig.json') {
        Copy-Item -LiteralPath (Join-Path $publish $name) -Destination $output
    }
    $target = Join-Path $publish 'Momoka.exe'
    $assembly = Join-Path $publish 'Momoka.dll'
    $trimmed = [IO.File]::ReadAllBytes($assembly)
    $markers = foreach ($key in 'Momoka.Probes','Momoka.SelfCheckIsolation') {
        [string][char]1 + [char]0 + [char]$key.Length + $key + [char]1 + '1' + [char]0 + [char]0
    }
    foreach ($dir in $output, $publish) { [IO.File]::WriteAllText((Join-Path $dir 'Momoka.dll'), ($markers -join '')) }
    $spec = @{ Root = $tree; Target = $target; BuildHash = (Get-ProbeBuild $target).Hash
        Destination = $destination; Sections = @('shell') }
    $run = { New-ProbeVmKit @spec }
    Assert-Rejected '其他工作树' '本工作树' { New-ProbeVmKit $repo $target $spec.BuildHash $destination }
    Assert-Rejected '同名前缀越界' '本工作树' { New-ProbeVmKit $tree "$tree\artifacts-more\Momoka.exe" $spec.BuildHash $destination }
    Assert-Rejected '缺少验证件' 'publish.ps1 -WithProbes' { New-ProbeVmKit $tree "$tree\artifacts\missing\Momoka.exe" $spec.BuildHash $destination }
    Assert-Rejected '构建变化' '验证件已改变' { New-ProbeVmKit $tree $target ('0' * 64) $destination }
    $junction = Join-Path $tree 'artifacts\alias'
    $null = New-Item -ItemType Junction -Path $junction -Target $publish
    try {
        Assert-Rejected '目录联接' '重解析' { New-ProbeVmKit $tree "$junction\Momoka.exe" $spec.BuildHash $destination }
    } finally { [IO.Directory]::Delete($junction) }
    $link = Join-Path $scratch 'alias.exe'
    $null = New-Item -ItemType HardLink -Path $link -Target $target
    try { Assert-Rejected '程序硬链接' '普通文件' $run }
    finally { Remove-Item -LiteralPath $link }
    foreach ($name in 'settings.json','private.png','unlisted.txt','unlisted.dll','shaders\unlisted.txt') {
        $path = Join-Path $publish $name
        [IO.File]::WriteAllText($path, $canary)
        try { Assert-Rejected "夹带 $name" '发布范围外|清单之外' $run }
        finally { Remove-Item -LiteralPath $path }
    }
    $config = Join-Path $publish 'Momoka.runtimeconfig.json'
    [IO.File]::AppendAllText($config, $canary)
    try { Assert-Rejected '运行时配置被替换' 'Release 输出不一致' $run }
    finally { Copy-Item -LiteralPath "$output\Momoka.runtimeconfig.json" -Destination $publish -Force }
    [IO.File]::WriteAllBytes($assembly, $trimmed)
    try {
        Assert-Rejected '精简件' 'Momoka.Probes=1' { New-ProbeVmKit $tree $target (Get-ProbeBuild $target).Hash $destination }
    } finally { Copy-Item -LiteralPath "$output\Momoka.dll" -Destination $publish -Force }
    $kit = & $run
    Confirm-Kit $kit 0
    try { $null = & $run; throw '意外覆盖验证包。' }
    catch { if ($_.Exception.Message -notmatch '目录必须为空') { throw } }
    if ((Get-FileHash -LiteralPath $kit.Archive).Hash -cne $kit.ArchiveHash) { throw '原验证包已改变。' }
    $cases.Add('恢复成功且不覆盖已有验证包')
}
$result = [ordered]@{ synthetic = -not $Exe; build = $kit.BuildHash; manifest = $kit.ManifestHash
    archive = $kit.ArchiveHash; files = $kit.Count; passed = $cases.Count; cases = $cases }
[IO.File]::WriteAllText((Join-Path $batch 'results.json'), (ConvertTo-Json -InputObject $result))
Remove-RegressionFixture $batch $scratch
Write-Output "通过虚拟机验证包检查 $($cases.Count) 项，压缩包共 $($kit.Count) 个文件。"
