[CmdletBinding()]
param(
    [string]$Phase = 'green'
)

$ErrorActionPreference = 'Stop'
if ($Phase -notmatch '^[a-z0-9-]+$') { throw 'Phase 只接受小写字母、数字和连字符。' }
. (Join-Path $PSScriptRoot 'mpv-payload-common.ps1')
$repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
Assert-PlainPath $repo
$run = Get-ChildPath $repo ('artifacts/r067-approved-payload/' + $Phase + '-' + (Get-Date -Format 'yyyyMMdd-HHmmssfff'))
[IO.Directory]::CreateDirectory($run) | Out-Null
. (Join-Path $PSScriptRoot 'mpv-payload-fixture.ps1')
$fixture = New-MpvPayloadFixture $repo (Join-Path $run 'complete-synthetic')
$check = Join-Path $PSScriptRoot 'verify-publish.ps1'
$results = [Collections.Generic.List[object]]::new()
$encoding = [Text.UTF8Encoding]::new($false)

function Assert-FixtureTarget([string]$Path) {
    $resolved = [IO.Path]::GetFullPath($Path)
    if (-not $resolved.StartsWith($run + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "夹具目标越界：$resolved" }
    return $resolved
}

function Save-Result([string]$Name, [bool]$Passed, [int]$ExpectedExit, $Result) {
    $index = $results.Count + 1
    $log = Join-Path $run ('case-' + $index.ToString('D3') + '.log')
    [IO.File]::WriteAllText($log, $Result.output.Replace("`r`n", "`n"), $encoding)
    $results.Add([pscustomobject]@{ name=$Name; passed=$Passed; expectedExit=$ExpectedExit;
        exitCode=$Result.exitCode; executable=$Result.executable; arguments=$Result.arguments; log=$log;
        repository=$fixture.repository; publish=$fixture.publish; nativeLoaded=$false; realPublish=$false; output=$Result.output })
    [IO.File]::WriteAllText((Join-Path $run 'case-results.json'), ($results.ToArray() | ConvertTo-Json -Depth 10).Replace("`r`n", "`n") + "`n", $encoding)
    Write-Output ("{0}: {1}; expected={2}, actual={3}" -f $Name, $Passed, $ExpectedExit, $Result.exitCode)
}

function Invoke-Check([string]$Name, [bool]$Success, [string]$Needle = '', [switch]$SelfContained, [string]$Repository = $fixture.repository, [switch]$DesktopPreview) {
    $result = Invoke-MpvPublishFixture $check $Repository $fixture.publish -SelfContained:$SelfContained -DesktopPreview:$DesktopPreview
    $expected = if ($Success) { 0 } else { 1 }
    $passed = $result.exitCode -eq $expected -and ($Needle.Length -eq 0 -or ($result.output -replace "\r?\n", '').Contains($Needle))
    Save-Result $Name $passed $expected $result
}

function Invoke-FileMutation([string]$Name, [string]$Path, [scriptblock]$Mutation, [string]$Needle, [switch]$DesktopPreview) {
    $target = Assert-FixtureTarget $Path
    $bytes = if (Test-Path -LiteralPath $target -PathType Leaf) { [IO.File]::ReadAllBytes($target) } else { $null }
    try {
        & $Mutation $target
        Invoke-Check $Name $false $Needle -DesktopPreview:$DesktopPreview
    } finally {
        if ($null -ne $bytes) { [IO.File]::WriteAllBytes($target, $bytes) }
        elseif (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath (Assert-FixtureTarget $target) -Force }
    }
}

function Invoke-ManifestMutation([string]$Name, [scriptblock]$Mutation, [string]$Needle) {
    $target = Assert-FixtureTarget $fixture.manifest
    $bytes = [IO.File]::ReadAllBytes($target)
    $manifest = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($target))
    try {
        & $Mutation $manifest
        [IO.File]::WriteAllText($target, ($manifest | ConvertTo-Json -Depth 10).Replace("`r`n", "`n") + "`n", $encoding)
        Invoke-Check $Name $false $Needle
    } finally { [IO.File]::WriteAllBytes($target, $bytes) }
}

# 独立断言真实批准数据，并实际执行生产来源/声明一致性路径；这里没有真实 libmpv，所以必须拒绝。
$approvedPath = Join-Path $repo 'assets\mpv-runtime\approved-payload.json'
$approved = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($approvedPath))
$lib = @($approved.native | Where-Object { $_.path -ceq 'libmpv-2.dll' })
$vulkan = @($approved.native | Where-Object { $_.path -ceq 'vulkan-1.dll' })
$identityMatches = $approved.schemaVersion -eq 1 -and $approved.approvalId -ceq 'mpv-lgpl-2026-12-10-afd386480' -and
    $lib.Count -eq 1 -and $vulkan.Count -eq 1 -and $lib[0].size -eq 102803456 -and
    $lib[0].sha256 -ceq 'e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1' -and
    $lib[0].version -ceq 'mpv v0.42.0-269-gafd386480' -and $lib[0].release -ceq '2026-12-10-afd386480' -and
    $lib[0].asset -ceq 'mpv-dev-lgpl-x86_64-20261210-git-afd386480c.7z' -and
    $lib[0].archiveSha256 -ceq 'cbc707c66e3d8f16abca355a2c36b4fcc8feb0f7a7fbe9c75e11419e5dfa9f75' -and
    $vulkan[0].size -eq 581120 -and $vulkan[0].version -ceq '1.4.359.0' -and
    $vulkan[0].sha256 -ceq '13dd448a97495763b5cce84b8ade84cd2fa13c71f7e871f3c7d509eca845ad0f'
Save-Result 'real approved identity constants (not native execution)' $identityMatches 0 ([pscustomobject]@{
    exitCode=0; output="approved=$approvedPath; libmpv=102803456/e20608e3...; vulkan=581120/13dd448a...; version/release/archive asserted; no native execution.`n";
    executable='in-process assertion'; arguments=@($approvedPath) })
# Pin the source index and archive proof for the approved binary.
$sourceLinks = @(
    'https://github.com/mpv-player/mpv/tree/afd386480c27e8556e9fdef503a9ca82ab754d4f'
    'https://github.com/FFmpeg/FFmpeg/tree/3166f4523bb7c31e18fdcc498d41fc5c284a21ab'
    'https://github.com/zhongfly/mpv-winbuild/tree/4b2acbd735cb8ed6501fdcd910e152a84221163f'
    'https://github.com/zhongfly/mpv-winbuild/actions/runs/48541224249'
    'https://github.com/shinchiro/mpv-winbuild-cmake'
    'https://github.com/KhronosGroup/Vulkan-Loader/tree/fbfe4e7b3126dba48e4551fef5c6a19f15d6de12'
)
$retiredReleaseLinks = @(
    'https://github.com/zhongfly/mpv-winbuild/releases/tag/2026-10-14-270367e8af'
    'https://github.com/cudamin/Momoka/releases/download/v0.4.2/Momoka-0.4.2-libmpv-sources.zip'
    'libmpv-v0.42.0-dev-g97f1d5071-47133079861-x86_64-w64-mingw32-lgpl.zip'
)
foreach ($relative in @('assets/mpv-runtime/NOTICE.txt', 'THIRD-PARTY-NOTICES.md')) {
    $sourcePath = Get-ChildPath $repo $relative
    $sourceText = [IO.File]::ReadAllText($sourcePath)
    $missingLinks = @($sourceLinks | Where-Object { -not $sourceText.Contains($_) })
    $retiredLinkPresent = @($retiredReleaseLinks | Where-Object { $sourceText.Contains($_) }).Count -gt 0
    $passed = $missingLinks.Count -eq 0 -and -not $retiredLinkPresent
    $code = if ($passed) { 0 } else { 1 }
    Save-Result ('pinned source index: ' + $relative) $passed 0 ([pscustomobject]@{
        exitCode=$code; output="Missing pinned links: $($missingLinks -join ', '). Retired release link present: $retiredLinkPresent"
        executable='in-process assertion'; arguments=@($sourcePath) })
}
foreach ($relative in @('assets/mpv-runtime/README.md', 'docs/第三方组件许可合规.md')) {
    $path = Join-Path $repo $relative
    Assert-PlainPath $path
    $content = [IO.File]::ReadAllText($path)
    $expected = @('afd386480c27e8556e9fdef503a9ca82ab754d4f',
        'e20608e3c00a2d4d6329cff1164864cfccbd21ea482832dbbe7fce9989f046d1',
        'cbc707c66e3d8f16abca355a2c36b4fcc8feb0f7a7fbe9c75e11419e5dfa9f75')
    $missing = @($expected | Where-Object { -not $content.Contains($_) })
    Save-Result ('release native source documentation: ' + $relative) ($missing.Count -eq 0) 0 ([pscustomobject]@{
        exitCode=$(if ($missing.Count -eq 0) { 0 } else { 1 }); output="Missing fixed source values: $($missing -join ', ')"
        executable='in-process assertion'; arguments=@($path) })
}
# These are actual embedded dependency versions and their retained upstream notices.
$dependencyMaterials = @{
    'SOURCES.libmpv.txt' = @(
        'https://github.com/mpv-player/mpv/tree/afd386480c27e8556e9fdef503a9ca82ab754d4f'
        'https://github.com/FFmpeg/FFmpeg/tree/3166f4523bb7c31e18fdcc498d41fc5c284a21ab'
        'https://github.com/zhongfly/mpv-winbuild/tree/4b2acbd735cb8ed6501fdcd910e152a84221163f'
        'https://github.com/shinchiro/mpv-winbuild-cmake'
        '-Dgpl=false'
        'Momoka supplies the complete corresponding'
        'three years from the release date'
    )
}
foreach ($name in $dependencyMaterials.Keys) {
    $path = Get-ChildPath $repo ('assets/mpv-runtime/' + $name)
    $content = if (Test-Path -LiteralPath $path -PathType Leaf) { [IO.File]::ReadAllText($path) } else { '' }
    $missing = @($dependencyMaterials[$name] | Where-Object { -not $content.Contains($_) })
    $approvedEntry = @($approved.files | Where-Object { $_.path -ceq $name -and $_.source -ceq ('assets/mpv-runtime/' + $name) })
    $passed = $missing.Count -eq 0 -and $approvedEntry.Count -eq 1
    Save-Result ('embedded dependency materials: ' + $name) $passed 0 ([pscustomobject]@{
        exitCode=$(if ($passed) { 0 } else { 1 }); output="Missing declarations: $($missing -join ', '); approved entries: $($approvedEntry.Count)"
        executable='in-process assertion'; arguments=@($path) })
}
Invoke-Check 'real manifest source/NOTICE consistency and synthetic native rejection' $false '发布载荷 libmpv-2.dll 字节大小与批准清单不一致' -Repository $repo

Invoke-Check 'complete synthetic approved payload' $true
# 匿名测试夹具不得混入发布根：ProbeAssets 目录、视频扩展名、夹具同名文件或仓库夹具的同字节改名副本都拒绝。
$probeAssetDirectory = Assert-FixtureTarget (Join-Path $fixture.publish 'ProbeAssets')
$probeAssetFile = Assert-FixtureTarget (Join-Path $probeAssetDirectory 'store-trailer.mp4')
try {
    [IO.Directory]::CreateDirectory($probeAssetDirectory) | Out-Null
    [IO.File]::WriteAllText($probeAssetFile, 'anonymous probe fixture', $encoding)
    Invoke-Check 'probe asset directory rejects publish' $false 'ProbeAssets'
} finally {
    if (Test-Path -LiteralPath $probeAssetDirectory) { Remove-Item -LiteralPath $probeAssetDirectory -Recurse -Force }
}
Invoke-FileMutation 'video extension rejects publish' (Join-Path $fixture.publish 'shaders\nested\clip.mp4') {
    param($target); [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    [IO.File]::WriteAllText($target, 'anonymous video', $encoding)
} 'clip.mp4'
Invoke-FileMutation 'known fixture name rejects publish' (Join-Path $fixture.publish 'standalone-red.mp4') {
    param($target); [IO.File]::WriteAllText($target, 'anonymous fixture', $encoding)
} 'standalone-red.mp4'
$fixtureRepositoryDirectory = Assert-FixtureTarget (Join-Path $fixture.repository 'tests\fixtures')
$fixtureRepositoryFile = Join-Path $fixtureRepositoryDirectory 'store-trailer.mp4'
$renamedFixture = Assert-FixtureTarget (Join-Path $fixture.publish 'renamed-fixture.dat')
try {
    [IO.Directory]::CreateDirectory($fixtureRepositoryDirectory) | Out-Null
    [IO.File]::WriteAllText($fixtureRepositoryFile, 'anonymous synthetic fixture bytes', $encoding)
    [IO.File]::WriteAllText($renamedFixture, 'anonymous synthetic fixture bytes', $encoding)
    Invoke-Check 'renamed same-byte fixture copy rejects publish' $false '同字节'
} finally {
    if (Test-Path -LiteralPath $renamedFixture) { Remove-Item -LiteralPath $renamedFixture -Force }
    if (Test-Path -LiteralPath $fixtureRepositoryDirectory) { Remove-Item -LiteralPath $fixtureRepositoryDirectory -Recurse -Force }
}
Invoke-Check 'complete synthetic payload still accepted after fixture guard checks' $true

# 上架发布件必须剥离探针：合成 Momoka.dll 只有 Momoka.Probes=0 标记时通过；出现探针标记或隔离协议标记一律拒绝。
# 负例同时改动待验发布件与仓库当前编译资产，让载荷字节校验通过，从而验证元数据标记断言本身。
function New-ProbeMarkerBytes([string]$Key, [string]$Value) {
    $valueBytes = $encoding.GetBytes($Value)
    return [byte[]](@([byte]1, [byte]0, [byte]$Key.Length) + $encoding.GetBytes($Key) +
        @([byte]$valueBytes.Length) + $valueBytes + @([byte]0, [byte]0))
}
$probeAssetDll = (Get-ChildItem -LiteralPath (Join-Path $fixture.repository 'src\Momoka.Shell\bin') -Recurse -Filter 'Momoka.dll' -File |
    Select-Object -First 1).FullName
$originalProbeAsset = [IO.File]::ReadAllBytes($probeAssetDll)
$releaseDll = Join-Path $fixture.publish 'Momoka.dll'
$originalReleaseDll = [IO.File]::ReadAllBytes($releaseDll)
foreach ($case in @(
    @{ name='probe build Momoka.Probes=1 rejected from release publish'; key='Momoka.Probes'; value='1'; needle='Momoka.Probes=0' },
    @{ name='self-check isolation marker rejected from release publish'; key='Momoka.SelfCheckIsolation'; value='1'; needle='Momoka.SelfCheckIsolation=1' }
)) {
    $mutated = [byte[]]($originalProbeAsset + (New-ProbeMarkerBytes $case.key $case.value))
    [IO.File]::WriteAllBytes($probeAssetDll, $mutated)
    [IO.File]::WriteAllBytes($releaseDll, $mutated)
    try {
        $result = Invoke-MpvPublishFixture $check $fixture.repository $fixture.publish
        Save-Result $case.name ($result.exitCode -eq 1 -and ($result.output -replace "\r?\n", '').Contains($case.needle)) 1 $result
    } finally {
        [IO.File]::WriteAllBytes($probeAssetDll, $originalProbeAsset)
        [IO.File]::WriteAllBytes($releaseDll, $originalReleaseDll)
    }
}
# 合成夹具没有第二个发布根，直接复制一份只验证带探针条款的正例与缺失标记负例。
$probeRoot = Join-Path $run 'probe-publish-fixture'
Copy-Item -LiteralPath $fixture.publish -Destination $probeRoot -Recurse
try {
    $probeDll = Join-Path $probeRoot 'Momoka.dll'
    $head = $encoding.GetBytes('R067 fixed synthetic compiled Momoka DLL -- never launch')
    $probeAssembly = [byte[]]($head + (New-ProbeMarkerBytes 'Momoka.Probes' '1') + (New-ProbeMarkerBytes 'Momoka.SelfCheckIsolation' '1'))
    [IO.File]::WriteAllBytes($probeDll, $probeAssembly)
    [IO.File]::WriteAllBytes($probeAssetDll, $probeAssembly)
    $probeVerify = Invoke-MpvPublishFixture $check $fixture.repository $probeRoot -WithProbes
    Save-Result 'probe verification artifact accepted only with probe marker' ($probeVerify.exitCode -eq 0) 0 $probeVerify
    [IO.File]::WriteAllBytes($probeDll, [byte[]]($head + (New-ProbeMarkerBytes 'Momoka.SelfCheckIsolation' '1')))
    [IO.File]::WriteAllBytes($probeAssetDll, [byte[]]($head + (New-ProbeMarkerBytes 'Momoka.SelfCheckIsolation' '1')))
    $missing = Invoke-MpvPublishFixture $check $fixture.repository $probeRoot -WithProbes
    Save-Result 'probe verification artifact missing Momoka.Probes=1 rejected' ($missing.exitCode -eq 1 -and $missing.output.Contains('Momoka.Probes=1')) 1 $missing
} finally {
    [IO.File]::WriteAllBytes($probeAssetDll, $originalProbeAsset)
    Remove-Item -LiteralPath $probeRoot -Recurse -Force
}

Invoke-ManifestMutation 'wrong danmaku source approval hash' {
    param($m); ($m.files | Where-Object { $_.path -ceq 'mpv-ui/scripts/momoka_danmaku.lua' }).sha256=('0' * 64)
} '批准来源 assets/mpv-ui/scripts/momoka_danmaku.lua'
Invoke-Check 'reviewed danmaku source hash accepts after rejection' $true
Invoke-Check 'complete synthetic self-contained payload' $true -SelfContained
# 桌面体验只允许缺失精确路径的 libmpv；其余依赖、资源和批准摘要仍执行真实 verifier。
$previewNative = Assert-FixtureTarget (Join-Path $fixture.publish 'libmpv-2.dll')
$previewNativeSource = Assert-FixtureTarget (Join-Path $fixture.repository 'libmpv-2.dll')
$previewNativeBytes = [IO.File]::ReadAllBytes($previewNative)
$previewNativeSourceBytes = [IO.File]::ReadAllBytes($previewNativeSource)
try {
    Remove-Item -LiteralPath $previewNative, $previewNativeSource
    Invoke-Check 'desktop preview accepts missing libmpv source and payload' $true -DesktopPreview
    Invoke-Check 'self-contained desktop preview accepts missing libmpv only' $true -SelfContained -DesktopPreview
    Invoke-Check 'ordinary verifier still rejects missing preview libmpv' $false 'libmpv-2.dll'
    foreach ($name in @('Momoka.dll', 'Momoka.Core.dll', 'Momoka.pri', 'vulkan-1.dll', 'LICENSE.LGPL-3.0.txt')) {
        Invoke-FileMutation ('desktop preview still requires ' + $name) (Join-Path $fixture.publish $name) {
            param($target); Remove-Item -LiteralPath $target
        } $name -DesktopPreview
    }
    Invoke-FileMutation 'desktop preview rejects corrupt supplied libmpv bytes' $previewNative {
        param($target); $bytes = [byte[]]$previewNativeBytes.Clone(); $bytes[0] = $bytes[0] -bxor 1
        [IO.File]::WriteAllBytes($target, $bytes)
    } 'SHA256' -DesktopPreview
    Invoke-FileMutation 'desktop preview rejects unapproved nested DLL' (Join-Path $fixture.publish 'deep\preview-extra.dll') {
        param($target); [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
        [IO.File]::WriteAllText($target, 'unapproved preview dependency')
    } 'preview-extra.dll' -DesktopPreview
} finally {
    [IO.File]::WriteAllBytes($previewNative, $previewNativeBytes)
    [IO.File]::WriteAllBytes($previewNativeSource, $previewNativeSourceBytes)
}
$previewMarker = Assert-FixtureTarget (Join-Path $fixture.publish 'desktop-preview.json')
try {
    [IO.File]::WriteAllText($previewMarker, '{"purpose":"desktop-preview"}', $encoding)
    Invoke-Check 'desktop preview marker rejects ordinary verification even with full native payload' $false '桌面体验件'
    $direct = Invoke-MpvPublishFixture (Join-Path $PSScriptRoot 'verify-mpv-payload.ps1') $fixture.repository $fixture.publish
    Save-Result 'direct native verifier rejects desktop preview marker' ($direct.exitCode -eq 1 -and $direct.output.Contains('桌面体验件')) 1 $direct
    Invoke-Check 'explicit desktop preview accepts marked complete payload' $true -DesktopPreview
} finally { Remove-Item -LiteralPath $previewMarker }
Invoke-Check 'complete synthetic payload restored after desktop preview checks' $true
foreach ($entry in $approved.files | Where-Object { $_.path.StartsWith('mpv-ui/') }) {
    Invoke-FileMutation ('missing UI ' + $entry.path) (Join-Path $fixture.publish $entry.path.Replace('/', '\')) {
        param($target); Remove-Item -LiteralPath $target
    } $entry.path.Split('/')[-1]
}
foreach ($name in @('libmpv-2.dll', 'vulkan-1.dll', 'LICENSE', 'LICENSE.Apache-2.0.txt', 'NOTICE.txt', 'THIRD-PARTY-NOTICES.md',
    'SOURCES.libmpv.txt')) {
    Invoke-FileMutation ('missing runtime ' + $name) (Join-Path $fixture.publish $name) {
        param($target); Remove-Item -LiteralPath $target
    } $name
}
foreach ($relative in @('mpv-ui/scripts/uosc/lib/std.lua', 'mpv-ui/scripts/uosc/lib/utils.lua',
    'mpv-ui/fonts/MaterialIconsRound-Regular.otf', 'mpv-ui/scripts/uosc/intl/zh-hans.json',
    'mpv-ui/scripts/stats.lua', 'mpv-ui/LICENSE-MaterialIcons.txt', 'libmpv-2.dll', 'vulkan-1.dll',
    'LICENSE.Apache-2.0.txt', 'NOTICE.txt', 'THIRD-PARTY-NOTICES.md',
    'SOURCES.libmpv.txt')) {
    Invoke-FileMutation ('same-size corrupt ' + $relative) (Join-Path $fixture.publish $relative.Replace('/', '\')) {
        param($target); $bytes = [IO.File]::ReadAllBytes($target); $bytes[0] = $bytes[0] -bxor 1; [IO.File]::WriteAllBytes($target, $bytes)
    } 'SHA256'
}
Invoke-FileMutation 'non-PE supplied native placeholder' (Join-Path $fixture.publish 'libmpv-2.dll') {
    param($target); [IO.File]::WriteAllText($target, 'not the approved DLL')
} 'libmpv-2.dll'
Invoke-FileMutation 'old/other native bytes with approved-looking MZ signature' (Join-Path $fixture.publish 'libmpv-2.dll') {
    param($target); $bytes = [IO.File]::ReadAllBytes($target); $bytes[0]=0x4D; $bytes[1]=0x5A; [IO.File]::WriteAllBytes($target, $bytes)
} 'SHA256'
Invoke-FileMutation 'unapproved supply in repository root cannot define approval' (Join-Path $fixture.repository 'libmpv-2.dll') {
    param($target); $bytes = [IO.File]::ReadAllBytes($target); $bytes[0] = $bytes[0] -bxor 1; [IO.File]::WriteAllBytes($target, $bytes)
} '供应 libmpv-2.dll'
Invoke-FileMutation 'damaged repository module cannot refresh expected bytes' (Join-Path $fixture.repository 'assets\mpv-ui\scripts\uosc\lib\std.lua') {
    param($target); $bytes = [IO.File]::ReadAllBytes($target); $bytes[0] = $bytes[0] -bxor 1; [IO.File]::WriteAllBytes($target, $bytes)
} 'std.lua'
Invoke-FileMutation 'missing repository module cannot shrink shipping list' (Join-Path $fixture.repository 'assets\mpv-ui\scripts\uosc\lib\std.lua') {
    param($target); Remove-Item -LiteralPath $target
} 'std.lua'

foreach ($relative in @('mpv-ui/extra.lua', 'mpv-ui/README.md', 'mpv-ui/scripts/uosc/lib/hidden.lua',
    'extra.dll', 'mpv.exe', 'libmpv-old.dll', 'lua51.dll', 'LICENSE.extra.txt', 'NOTICE.extra.txt')) {
    Invoke-FileMutation ('extra payload ' + $relative) (Join-Path $fixture.publish $relative.Replace('/', '\')) {
        param($target); [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
        [IO.File]::WriteAllText($target, 'unapproved extra payload')
        if ($target.EndsWith('hidden.lua')) { [IO.File]::SetAttributes($target, [IO.FileAttributes]::Hidden) }
    } $relative.Split('/')[-1]
}
Invoke-FileMutation 'extra runtime source DLL' (Join-Path $fixture.repository 'assets\mpv-runtime\extra.dll') {
    param($target); [IO.File]::WriteAllText($target, 'unapproved source DLL')
} 'extra.dll'
Invoke-FileMutation 'extra UI source file' (Join-Path $fixture.repository 'assets\mpv-ui\extra.lua') {
    param($target); [IO.File]::WriteAllText($target, 'unapproved source UI')
} 'extra.lua'
Invoke-FileMutation 'dependencies do not grant approval to old Lua DLL' (Join-Path $fixture.publish 'Momoka.deps.json') {
    param($target); $deps=Get-Content -LiteralPath $target -Raw | ConvertFrom-Json
    $deps.targets.($deps.runtimeTarget.name).'R067.Offline.Native/1.0.0'.native | Add-Member -NotePropertyName 'lua51.dll' -NotePropertyValue ([pscustomobject]@{})
    [IO.File]::WriteAllText($target, ($deps | ConvertTo-Json -Depth 14))
    [IO.File]::WriteAllText((Join-Path $fixture.publish 'lua51.dll'), 'unapproved Lua')
} 'lua51.dll'
Remove-Item -LiteralPath (Assert-FixtureTarget (Join-Path $fixture.publish 'lua51.dll'))
$framework = Assert-FixtureTarget (Join-Path $fixture.publish 'Momoka.Core.dll')
$frameworkBytes = [IO.File]::ReadAllBytes($framework)
try { [IO.File]::WriteAllText($framework, 'registered dependency fixture'); Invoke-Check 'registered framework dependency remains compatible' $true }
finally { [IO.File]::WriteAllBytes($framework, $frameworkBytes) }
Invoke-Check 'complete synthetic payload restored after framework mutation' $true

Invoke-ManifestMutation 'empty UI manifest array' { param($m); $m.files=@() } '非空数组'
Invoke-ManifestMutation 'empty native manifest array' { param($m); $m.native=@() } '非空数组'
Invoke-ManifestMutation 'empty evidence manifest array' { param($m); $m.evidence=@() } '非空数组'
Invoke-ManifestMutation 'manifest omission cannot hide required std' { param($m); $m.files=@($m.files | Where-Object { $_.path -ne 'mpv-ui/scripts/uosc/lib/std.lua' }) } 'std.lua'
Invoke-ManifestMutation 'manifest omission cannot hide native' { param($m); $m.native=@($m.native | Where-Object { $_.path -ne 'vulkan-1.dll' }) } '完整包含'
Invoke-ManifestMutation 'duplicate path' { param($m); $m.files += $m.files[0] } '重复载荷路径'
Invoke-ManifestMutation 'case-insensitive duplicate path' { param($m); $copy=$m.files[0] | ConvertTo-Json | ConvertFrom-Json; $copy.path=$copy.path.ToUpperInvariant(); $m.files += $copy } '重复载荷路径'
Invoke-ManifestMutation 'duplicate source' { param($m); $m.files[0].source=$m.files[1].source } '重复来源路径'
foreach ($invalid in @('', '../outside.lua', 'mpv-ui/../outside.lua', 'C:/outside.lua', '/outside.lua',
    '//server/share.lua', 'mpv-ui\scripts\escape.lua', 'mpv-ui//double.lua', 'mpv-ui/end.', 'mpv-ui/NUL.lua', 'mpv-ui/std.lua:ads')) {
    $bad = $invalid
    Invoke-ManifestMutation ('invalid manifest path ' + $invalid) { param($m); $m.files[0].path=$bad } '非法清单路径'
}
Invoke-ManifestMutation 'source traversal' { param($m); $m.files[0].source='../outside' } '非法清单路径'
Invoke-ManifestMutation 'zero approved size' { param($m); $m.files[0].size=0 } 'size'
Invoke-ManifestMutation 'fractional approved size' { param($m); $m.files[0].size=1.5 } 'size'
Invoke-ManifestMutation 'string approved size' { param($m); $m.files[0].size='70' } 'size'
Invoke-ManifestMutation 'empty SHA256' { param($m); $m.files[0].sha256='' } 'sha256'
Invoke-ManifestMutation 'unknown schema version' { param($m); $m.schemaVersion=2 } 'schemaVersion'
Invoke-ManifestMutation 'unknown bypass field' { param($m); $m | Add-Member -NotePropertyName SkipNativeCheck -NotePropertyValue $true } '未知字段'
Invoke-ManifestMutation 'wrong version approval cannot ignore NOTICE' { param($m); $m.native[0].version='mpv v99.0.0-unapproved' } '声明不一致'
Invoke-ManifestMutation 'wrong native size approval cannot ignore NOTICE' { param($m); $m.native[0].size=71 } '字节大小'
Invoke-ManifestMutation 'wrong native hash approval cannot ignore NOTICE' { param($m); $m.native[0].sha256=('0' * 64) } 'SHA256'
Invoke-ManifestMutation 'wrong vulkan hash approval cannot ignore NOTICE' { param($m); $m.native[1].sha256=('0' * 64) } 'vulkan-1.dll'
Invoke-ManifestMutation 'wrong vulkan size approval' { param($m); $m.native[1].size=71 } 'vulkan-1.dll'
Invoke-ManifestMutation 'wrong license binding' { param($m); $m.native[0].licenses=@('LICENSE.Apache-2.0.txt') } '许可索引'
Invoke-ManifestMutation 'wrong release approval index' { param($m); $m.native[0].release='unapproved-release' } '批准来源'
Invoke-ManifestMutation 'wrong native source path' { param($m); $m.native[0].source='arbitrary.dll' } 'shipping inclusion'
Invoke-ManifestMutation 'evidence omission' { param($m); $m.evidence[0].source='README.md' } '批准证据'
foreach ($raw in @('', '{}', '{"schemaVersion":1,"schemaVersion":1}', '{"path":"one","p\u0061th":"two"}', '{"files":[],}')) {
    $value=$raw
    Invoke-FileMutation ('raw malformed/duplicate JSON ' + $raw) $fixture.manifest {
        param($target); [IO.File]::WriteAllText($target, $value)
    } '清单'
}
Invoke-FileMutation 'NOTICE evidence drift' (Join-Path $fixture.repository 'assets\mpv-runtime\NOTICE.txt') {
    param($target); [IO.File]::AppendAllText($target, 'drift')
} 'NOTICE.txt'
Invoke-FileMutation 'README evidence drift' (Join-Path $fixture.repository 'assets\mpv-runtime\README.md') {
    param($target); [IO.File]::AppendAllText($target, 'drift')
} 'README.md'
$noticePath = Assert-FixtureTarget (Join-Path $fixture.repository 'assets\mpv-runtime\NOTICE.txt')
$noticeBytes = [IO.File]::ReadAllBytes($noticePath)
$publishedNotice = Assert-FixtureTarget (Join-Path $fixture.publish 'NOTICE.txt')
$publishedNoticeBytes = [IO.File]::ReadAllBytes($publishedNotice)
$props = [xml]([IO.File]::ReadAllText((Join-Path $fixture.repository 'Directory.Build.props')))
$tag = 'v' + $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$notice = [IO.File]::ReadAllText($noticePath)
$incorrectTag = if ($tag -ceq 'v0.0.0') { 'v0.0.1' } else { 'v0.0.0' }
$sourceTagCases = [ordered]@{
    'stale corresponding source tag with current link' = $notice.Replace("fixed by tag $tag", "fixed by tag $incorrectTag")
    'stale corresponding source link with current tag' = $notice.Replace("/tree/$tag", "/tree/$incorrectTag")
}
foreach ($case in $sourceTagCases.GetEnumerator()) {
    try {
        [IO.File]::WriteAllText($noticePath, $case.Value, $encoding)
        [IO.File]::WriteAllText($publishedNotice, $case.Value, $encoding)
        Invoke-ManifestMutation $case.Key {
            param($m)
            $entry = $m.files | Where-Object { $_.path -ceq 'NOTICE.txt' }
            $entry.size = (Get-Item -LiteralPath $noticePath).Length
            $entry.sha256 = (Get-FileHash -LiteralPath $noticePath -Algorithm SHA256).Hash.ToLowerInvariant()
        } 'Momoka 对应源码标签与链接'
    } finally {
        [IO.File]::WriteAllBytes($noticePath, $noticeBytes)
        [IO.File]::WriteAllBytes($publishedNotice, $publishedNoticeBytes)
    }
}
try {
    [IO.File]::WriteAllText($noticePath, [IO.File]::ReadAllText($noticePath).Replace('mpv v0.0.0-r067-fixture', 'mpv v99.0.0-unapproved'), $encoding)
    Invoke-ManifestMutation 'updated NOTICE byte hash still rejects conflicting version evidence' {
        param($m); $entry=$m.files | Where-Object { $_.path -eq 'NOTICE.txt' }; $entry.size=(Get-Item -LiteralPath $noticePath).Length;
        $entry.sha256=(Get-FileHash -LiteralPath $noticePath -Algorithm SHA256).Hash.ToLowerInvariant()
    } '声明不一致'
} finally { [IO.File]::WriteAllBytes($noticePath, $noticeBytes) }
Invoke-FileMutation 'Shell shipping exclusion drift' (Join-Path $fixture.repository 'src\Momoka.Shell\Momoka.Shell.csproj') {
    param($target); $text=[IO.File]::ReadAllText($target); [IO.File]::WriteAllText($target, $text.Replace('Exclude="..\..\assets\mpv-ui\**\*.md"', 'Exclude=""'))
} 'shipping inclusion'
# 重解析目标完全留在夹具内。只删单个 junction/link 本身，不递归、不跟随、不清理整轮证据。
$link = Assert-FixtureTarget (Join-Path $fixture.publish 'mpv-ui\fixture-link')
try {
    New-Item -ItemType Junction -Path $link -Target (Join-Path $fixture.repository 'assets\mpv-ui') | Out-Null
    Invoke-Check 'reparse UI directory cannot escape payload inventory' $false '重解析'
} finally {
    if (Test-Path -LiteralPath $link) { [IO.Directory]::Delete((Assert-FixtureTarget $link)) }
}
foreach ($name in @('empty', 'duplicate-case', 'duplicate-escaped')) {
    $value = switch ($name) {
        'empty' { '{"schemaVersion":1,"approvalId":"","native":[],"files":[],"evidence":[]}' }
        'duplicate-case' { '{"schemaVersion":1,"SchemaVersion":1}' }
        'duplicate-escaped' { '{"path":"one","p\u0061th":"two"}' }
    }
    Invoke-FileMutation ('strict manifest JSON ' + $name) $fixture.manifest {
        param($target); [IO.File]::WriteAllText($target, $value)
    } '清单'
}
Invoke-FileMutation 'invalid UTF8 manifest' $fixture.manifest {
    param($target); [IO.File]::WriteAllBytes($target, [byte[]]@(0xFF, 0xFE, 0xFF))
} 'JSON 无效'
Invoke-ManifestMutation 'boolean approved size' { param($m); $m.files[0].size=$true } 'size'
Invoke-ManifestMutation 'null approved array element' { param($m); $m.files += $null } '非法清单路径'
Invoke-ManifestMutation 'empty approved version' { param($m); $m.native[0].version='' } '空版本'
Invoke-FileMutation 'unlisted framework DLL rejects in framework-dependent mode' (Join-Path $fixture.publish 'Microsoft.UI.Xaml.Controls.dll') {
    param($target); [IO.File]::WriteAllText($target, 'framework dependent mode should not carry self-contained-only DLL')
} 'Microsoft.UI.Xaml.Controls.dll'
$framework = Assert-FixtureTarget (Join-Path $fixture.publish 'Microsoft.UI.Xaml.Controls.dll')
try {
    [IO.File]::WriteAllText($framework, 'fixed SDK target copied DLL fixture')
    Invoke-Check 'fixed SDK self-contained framework DLL remains compatible' $true -SelfContained
} finally { Remove-Item -LiteralPath $framework }
$webview = Assert-FixtureTarget (Join-Path $fixture.publish 'Microsoft.Web.WebView2.Core.dll')
$depsPath = Assert-FixtureTarget (Join-Path $fixture.publish 'Momoka.deps.json')
$depsBytes = [IO.File]::ReadAllBytes($depsPath)
try {
    [IO.File]::WriteAllText($webview, 'fixed WebView2 target copied DLL fixture')
    # WebView2 许可只来自隔离固定包/实际项目引用；这里不篡改待验 deps 建立授权。
    Invoke-Check 'selected WebView2 native content remains compatible' $true
} finally {
    Remove-Item -LiteralPath $webview
    [IO.File]::WriteAllBytes($depsPath, $depsBytes)
}
Invoke-ManifestMutation 'abbreviated libmpv version cannot match declaration prefix' { param($m); $m.native[0].version='mpv' } '声明不一致'
Invoke-ManifestMutation 'abbreviated vulkan version cannot match declaration prefix' { param($m); $m.native[1].version='0.0' } '声明不一致'
Invoke-ManifestMutation 'abbreviated release cannot match declaration substring' { param($m); $m.native[0].release='r067'; $m.approvalId='mpv-lgpl-r067' } '声明不一致'
Invoke-ManifestMutation 'abbreviated release asset cannot match declaration substring' { param($m); $m.native[0].asset='r067' } '声明不一致'
$noticeBytes = [IO.File]::ReadAllBytes($noticePath)
try {
    $notice = [IO.File]::ReadAllText($noticePath).Replace('LICENSE.Apache-2.0.txt   vulkan-1.dll', 'LICENSE.Apache-2.0.txt   libmpv-2.dll')
    [IO.File]::WriteAllText($noticePath, $notice, $encoding)
    Invoke-ManifestMutation 'updated NOTICE byte hash cannot move Apache ownership to libmpv' {
        param($m); $entry=$m.files | Where-Object { $_.path -eq 'NOTICE.txt' }; $entry.size=(Get-Item -LiteralPath $noticePath).Length
        $entry.sha256=(Get-FileHash -LiteralPath $noticePath -Algorithm SHA256).Hash.ToLowerInvariant()
    } '归属索引'
} finally { [IO.File]::WriteAllBytes($noticePath, $noticeBytes) }
# A reviewed source-file hash cannot authorize a different native identity.
$sourceIndexPath = Assert-FixtureTarget (Join-Path $fixture.repository 'assets\mpv-runtime\SOURCES.libmpv.txt')
$sourceIndexBytes = [IO.File]::ReadAllBytes($sourceIndexPath)
$sourceIdentityMutations = @(
    @{ name='binary SHA256'; value='  d6374aff98695bac2538b24b1708806cd626202c2c1786212784e88aa62e9dd0'; needle='SOURCES libmpv SHA256' }
    @{ name='archive asset'; value='r067-offline-fixture-v1.txt'; needle='SOURCES libmpv archive' }
    @{ name='archive SHA256'; value='Official archive SHA256 ecc03910db2f181665a30d98cf1ba2e7263ad5944bdf93f6885325011ee0e6d9'; needle='SOURCES archive SHA256' }
    @{ name='version'; value='Version mpv v0.0.0-r067-fixture'; needle='SOURCES libmpv version' }
    @{ name='approval identity'; value='Approval identity r067-offline-fixture-v1'; needle='SOURCES libmpv approval identity' }
)
foreach ($mutation in $sourceIdentityMutations) {
    try {
        $content = [IO.File]::ReadAllText($sourceIndexPath).Replace($mutation.value, 'unapproved-source-identity')
        [IO.File]::WriteAllText($sourceIndexPath, $content, $encoding)
        Invoke-ManifestMutation ('reviewed SOURCES hash still rejects wrong ' + $mutation.name) {
            param($m)
            $entry = $m.files | Where-Object { $_.path -ceq 'SOURCES.libmpv.txt' }
            $entry.size = (Get-Item -LiteralPath $sourceIndexPath).Length
            $entry.sha256 = (Get-FileHash -LiteralPath $sourceIndexPath -Algorithm SHA256).Hash.ToLowerInvariant()
        } $mutation.needle
    } finally { [IO.File]::WriteAllBytes($sourceIndexPath, $sourceIndexBytes) }
}
Invoke-Check 'complete fixture restored after all mutations' $true

$failed = @($results | Where-Object { -not $_.passed }).Count
$summary = [ordered]@{ phase=$Phase; localDate=(Get-Date -Format 'yyyy-MM-dd HH:mm:ss K'); timezone='Asia/Shanghai';
    total=$results.Count; passed=($results.Count-$failed); failed=$failed; skipped=0; warnings=0;
    syntheticManifest=$fixture.manifest; realApprovedManifest=$approvedPath; realNativeGatePassed=$false;
    boundaries='Production verify-publish/verify-mpv-payload executed. Complete synthetic approval only; no native load, media, config, account, publish, shortcut or network.';
    cases=$results.ToArray() }
[IO.File]::WriteAllText((Join-Path $run 'results.json'), ($summary | ConvertTo-Json -Depth 12).Replace("`r`n", "`n") + "`n", $encoding)
Write-Output ("mpv payload checks: {0} total, {1} failed, 0 skipped; {2}" -f $results.Count, $failed, $run)
if ($failed -gt 0) { exit 1 }
exit 0
