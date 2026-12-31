[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$run = Join-Path $repo ('artifacts/release-maintenance-tests/' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($run) | Out-Null
$utf8 = [Text.UTF8Encoding]::new($false)
$bom = [Text.UTF8Encoding]::new($true)
$results = [Collections.Generic.List[object]]::new()

function Save([string]$Path, [string]$Value) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    $encoding = if ($Path.EndsWith('.ps1')) { $bom } else { $utf8 }
    [IO.File]::WriteAllText($Path, $Value.Replace("`r`n", "`n"), $encoding)
}
function Check([bool]$Condition, [string]$Name) {
    $results.Add([pscustomobject]@{ name = $Name; passed = $Condition })
    Write-Output ("{0}: {1}" -f $Name, $Condition)
}
function Invoke-Fixture([string]$Name, [string]$Script, [string[]]$Arguments = @()) {
    $log = Join-Path $run ($Name + '.log')
    $saved = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Script @Arguments *> $log
        return $LASTEXITCODE
    } finally { $ErrorActionPreference = $saved }
}

# Full production backup script; a fixed clock proves same-minute collisions deterministically.
# Only the anonymous source file is locked. User backups, repository settings and .git are untouched.
$backupRoot = Join-Path $run 'backup-source'
$backupScript = Join-Path $backupRoot 'tools/backup.ps1'
Save $backupScript ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'backup.ps1')))
$source = Join-Path $backupRoot 'source.txt'
Save $source 'recoverable source'
$backupOutput = Join-Path $run 'backups'
$backupDriver = Join-Path $run 'backup-driver.ps1'
Save $backupDriver @'
param([string]$Source, [string]$Output)
$ErrorActionPreference = 'Stop'
function Get-Date { [datetime]'2026-11-05T12:34:00' }
function git { if ($args -contains 'rev-parse') { 'anonymous' } }
& $Source -OutputRoot $Output -Label same-minute
'@
$first = Invoke-Fixture 'backup-first' $backupDriver @('-Source', $backupScript, '-Output', $backupOutput)
$archives = @(Get-ChildItem -LiteralPath $backupOutput -Filter '*.zip')
Check ($first -eq 0 -and $archives.Count -eq 1) 'first backup is published'
$firstPath = $archives[0].FullName
$firstHash = (Get-FileHash -LiteralPath $firstPath).Hash
$second = Invoke-Fixture 'backup-second' $backupDriver @('-Source', $backupScript, '-Output', $backupOutput)
Check ($second -eq 0 -and @(Get-ChildItem -LiteralPath $backupOutput -Filter '*.zip').Count -eq 2) 'same-minute backup keeps both archives'
$lock = [IO.File]::Open($source, 'Open', 'ReadWrite', 'None')
try { $failed = Invoke-Fixture 'backup-locked' $backupDriver @('-Source', $backupScript, '-Output', $backupOutput) }
finally { $lock.Dispose() }
Check ($failed -ne 0) 'locked source fails backup'
Check ((Test-Path -LiteralPath $firstPath) -and (Get-FileHash -LiteralPath $firstPath).Hash -eq $firstHash) 'failed backup preserves first archive bytes'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($firstPath)
try { Check ($null -ne $zip.GetEntry('source.txt') -and $null -ne $zip.GetEntry('备份说明.txt')) 'original archive stays readable and complete' }
finally { $zip.Dispose() }
Check (@(Get-ChildItem -LiteralPath $backupOutput -Filter '*.partial').Count -eq 0) 'failed temporary archive is removed'
Check (@(Get-ChildItem -LiteralPath $backupOutput -Filter '*.zip').Count -eq 2) 'failed backup does not publish incomplete archive'

# Replace certificate discovery and native tool lookup only; the entire signing/verification tail
# must remain byte-identical. No certificate store, real signing tool or trust settings are used.
$signRoot = Join-Path $run 'sign-source'
$original = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'sign-release.ps1'))
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseInput($original, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Signing source does not parse.' }
$functions = @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -in @('Get-MomokaCert', 'Get-SignTool') }, $false))
if ($functions.Count -ne 2) { throw 'Signing discovery boundaries changed.' }
$adapted = $original
foreach ($fn in @($functions | Sort-Object { $_.Extent.StartOffset } -Descending)) {
    $replacement = if ($fn.Name -eq 'Get-MomokaCert') {
        'function Get-MomokaCert { param([string]$WantThumbprint) [pscustomobject]@{ Thumbprint="FIXTURE"; NotAfter=[datetime]"2030-01-01" } }'
    } else { 'function Get-SignTool { Join-Path (Split-Path -Parent $PSScriptRoot) "signer.cmd" }' }
    $adapted = $adapted.Remove($fn.Extent.StartOffset, $fn.Extent.EndOffset - $fn.Extent.StartOffset).Insert($fn.Extent.StartOffset, $replacement)
}
$signatureBoundary = @'
function Get-AuthenticodeSignature {
    param([string]$LiteralPath)
    $mode = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'signature.txt'))
    [pscustomobject]@{ Status=$(if ($mode -eq 'invalid') { 'NotSigned' } else { 'Valid' }); SignerCertificate=[pscustomobject]@{ Subject='CN=Fixture'; Thumbprint=$(if ($mode -eq 'wrong') { 'OTHER' } else { 'FIXTURE' }) } }
}
$ErrorActionPreference = 'Stop'
'@
$adapted = $adapted.Replace("`$ErrorActionPreference = 'Stop'", $signatureBoundary)
$tail = '# 收集要签的文件'
if ($original.Substring($original.IndexOf($tail)) -cne $adapted.Substring($adapted.IndexOf($tail))) { throw 'Signing tail was modified by fixture.' }
$signScript = Join-Path $signRoot 'tools/sign-release.ps1'
Save $signScript $adapted
Save (Join-Path $signRoot 'input.exe') 'anonymous non-executable payload'
foreach ($case in @(@{ name='native-failure'; code=23; mode='valid'; expected=1 }, @{ name='invalid-signature'; code=0; mode='invalid'; expected=1 }, @{ name='wrong-signer'; code=0; mode='wrong'; expected=1 }, @{ name='sign-success'; code=0; mode='valid'; expected=0 })) {
    Save (Join-Path $signRoot 'signature.txt') $case.mode
    [IO.File]::WriteAllText((Join-Path $signRoot 'signer.cmd'), "@echo off`r`nexit /b $($case.code)`r`n", [Text.Encoding]::ASCII)
    $code = Invoke-Fixture $case.name $signScript @('-Path', (Join-Path $signRoot 'input.exe'), '-Thumbprint', 'FIXTURE')
    Check (($case.expected -eq 0 -and $code -eq 0) -or ($case.expected -ne 0 -and $code -ne 0)) $case.name
}

# Execute the full publish script against anonymous build/packaging endpoints. The test checks
# parameter delivery, not MSIX validity, certificates, installation or publication.
$packageRoot = Join-Path $run 'package-source'
foreach ($directory in @('tools', 'src/Momoka.Shell', 'assets/shaders', 'assets/mpv-runtime', 'artifacts/publish/win-x64')) {
    [IO.Directory]::CreateDirectory((Join-Path $packageRoot $directory)) | Out-Null
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Destination (Join-Path $packageRoot 'tools')
Save (Join-Path $packageRoot 'tools/publish.ps1') ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'publish.ps1')))
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mpv-payload-common.ps1') -Destination (Join-Path $packageRoot 'tools/mpv-payload-common.ps1')
Copy-Item -LiteralPath (Join-Path $repo 'src/Momoka.Shell/Package.appxmanifest') -Destination (Join-Path $packageRoot 'src/Momoka.Shell/Package.appxmanifest')
Copy-Item -LiteralPath (Join-Path $repo 'app.ico') -Destination (Join-Path $packageRoot 'app.ico')
foreach ($file in @('src/Momoka.Shell/Momoka.Shell.csproj', 'libmpv-2.dll', 'assets/mpv-runtime/vulkan-1.dll', 'artifacts/publish/win-x64/Momoka.exe', 'requested.pfx')) { Save (Join-Path $packageRoot $file) 'anonymous placeholder' }
Save (Join-Path $packageRoot 'Directory.Build.props') '<Project><PropertyGroup><Version>0.0.0</Version></PropertyGroup></Project>'
Save (Join-Path $packageRoot 'tools/verify-publish.ps1') '$global:LASTEXITCODE = 0'
Save (Join-Path $packageRoot 'fake-dotnet.ps1') "Write-Output '10.0.400'`n`$global:LASTEXITCODE = 0"
Save (Join-Path $packageRoot 'fake-winapp.ps1') @'
param([Parameter(ValueFromRemainingArguments=$true)][string[]]$Captured)
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'captured.json'), (ConvertTo-Json -InputObject @($Captured)))
$global:LASTEXITCODE = 0
'@
Save (Join-Path $packageRoot 'tools/shortcut.ps1') @'
param([string]$Exe, [string]$Name)
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'shortcut-captured.json'), (ConvertTo-Json -InputObject ([ordered]@{ Exe=$Exe; Name=$Name })))
$global:LASTEXITCODE = 0
'@
$packageDriver = Join-Path $packageRoot 'invoke.ps1'
Save $packageDriver @'
param([switch]$WithSign, [switch]$Store, [switch]$WithoutCertificate, [switch]$Shortcut, [string]$ShortcutName)
$ErrorActionPreference = 'Stop'
function Get-Command {
    param([string]$Name, [string]$ErrorAction)
    if ($Name -eq 'winapp') { return [pscustomobject]@{ Path=(Join-Path $PSScriptRoot 'fake-winapp.ps1') } }
    if ($Name -eq 'dotnet') { return [pscustomobject]@{ Source=(Join-Path $PSScriptRoot 'fake-dotnet.ps1') } }
    throw 'Unexpected command lookup'
}
$options = @{ SkipPublish=$true; NoArchive=$true; Msix=$true; DotnetPath=(Join-Path $PSScriptRoot 'fake-dotnet.ps1'); CertPath=(Join-Path $PSScriptRoot 'requested.pfx'); OutputRoot=(Join-Path $PSScriptRoot 'artifacts'); Sign=$WithSign; Store=$Store }
if ($WithoutCertificate) { $options.Remove('CertPath') }
if ($Shortcut) { $options.Shortcut = $true }
if ($ShortcutName) { $options.ShortcutName = $ShortcutName }
& (Join-Path $PSScriptRoot 'tools/publish.ps1') @options
'@
$oldStage = Join-Path $packageRoot 'artifacts/msix-stage/win-x64/nested/stale.txt'
Save $oldStage 'discard stale staging'
$preserved = Join-Path $packageRoot 'artifacts/publish/win-x64/nested/keep.txt'
Save $preserved 'preserve verified output'
foreach ($explicit in @($false, $true)) {
    $flags = if ($explicit) { @('-WithSign') } else { @() }
    $code = Invoke-Fixture ("certificate-explicit-$explicit") $packageDriver $flags
    $captured = Get-Content -LiteralPath (Join-Path $packageRoot 'captured.json') -Raw | ConvertFrom-Json
    Check ($code -eq 0 -and ($captured -contains '--cert') -and ($captured -contains (Join-Path $packageRoot 'requested.pfx'))) "certificate delivered with explicit Sign=$explicit (exit=$code)"
}
Check (-not [IO.File]::Exists($oldStage) -and [IO.File]::ReadAllText($preserved) -ceq 'preserve verified output') 'SkipPublish rebuilds only the staging directory and preserves nested published files'
$code = Invoke-Fixture 'store-certificate-rejected' $packageDriver @('-Store')
Check ($code -ne 0) 'Store rejects certificate before packaging'
Save (Join-Path $packageRoot 'tools/store-identity.json') '{"identityName":"Fixture.App","publisher":"CN=Fixture","publisherDisplayName":"Fixture"}'
$code = Invoke-Fixture 'store-unsigned' $packageDriver @('-Store', '-WithoutCertificate')
$captured = Get-Content -LiteralPath (Join-Path $packageRoot 'captured.json') -Raw | ConvertFrom-Json
Check ($code -eq 0 -and $captured -contains '--no-sign' -and $captured -notcontains '--cert') 'Store packages verified output unsigned without repository docs'
$code = Invoke-Fixture 'shortcut-name-delivered' $packageDriver @('-Shortcut','-ShortcutName','通知接管')
$capturedShortcut = [IO.File]::ReadAllText((Join-Path $packageRoot 'tools/shortcut-captured.json')) | ConvertFrom-Json
Check ($code -eq 0 -and $capturedShortcut.Name -eq '通知接管' -and $capturedShortcut.Exe -like '*Momoka.exe') "shortcut name delivered (exit=$code)"
$code = Invoke-Fixture 'shortcut-name-rejects-prefix' $packageDriver @('-Shortcut','-ShortcutName','Momoka-test')
Check ($code -ne 0) 'publish shortcut name rejects Momoka- prefix'
$code = Invoke-Fixture 'shortcut-name-rejects-path' $packageDriver @('-Shortcut','-ShortcutName','bad/name')
Check ($code -ne 0) 'shortcut name rejects path separators'
$realShortcut = Join-Path $PSScriptRoot 'shortcut.ps1'
$code = Invoke-Fixture 'shortcut-script-rejects-prefix' $realShortcut @('-Name','Momoka-test')
Check ($code -ne 0) 'shortcut.ps1 rejects Momoka- prefix before touching Desktop'
$code = Invoke-Fixture 'shortcut-script-rejects-spaces' $realShortcut @('-Name','bad name')
Check ($code -ne 0) 'shortcut.ps1 rejects spaces and punctuation'

# 执行实际占用守卫，只替换进程枚举边界。
. (Join-Path $PSScriptRoot 'mpv-payload-common.ps1')
function Check-PublishProcessGuard([string]$Name, [object]$Candidate, [bool]$Blocked) {
    $publishRoot = Join-Path $packageRoot 'artifacts/publish/win-x64'
    function Get-Process { param([string]$Name, [string]$ErrorAction) $Candidate }
    $rejected = $false
    try { Assert-PublishProcessesStopped (Join-Path $publishRoot 'Momoka.exe') } catch { $rejected = $true }
    Check ($rejected -eq $Blocked) $Name
}
$targetExe = Join-Path $packageRoot 'artifacts/publish/win-x64/Momoka.exe'
Check-PublishProcessGuard 'exited process remnants do not block publishing' ([pscustomobject]@{ HasExited=$true; Threads=@(1); Path=$targetExe }) $false
Check-PublishProcessGuard 'threadless process remnants do not block publishing' ([pscustomobject]@{ HasExited=$false; Threads=@(); Path=$targetExe }) $false
Check-PublishProcessGuard 'live target process still blocks publishing' ([pscustomobject]@{ HasExited=$false; Threads=@(1); Path=$targetExe }) $true
Check-PublishProcessGuard 'unidentifiable live process still blocks publishing' ([pscustomobject]@{ HasExited=$false; Threads=@(1); Path=$null }) $true
Check-PublishProcessGuard 'live process from another output permits publishing' ([pscustomobject]@{ HasExited=$false; Threads=@(1); Path=(Join-Path $run 'other/Momoka.exe') }) $false
$unknownProcess = [pscustomobject]@{ Threads=@(1); Path=$targetExe }
$unknownProcess | Add-Member -MemberType ScriptProperty -Name HasExited -Value { throw 'anonymous status read failure' }
Check-PublishProcessGuard 'unreadable process status still blocks publishing' $unknownProcess $true
$unknownThreads = [pscustomobject]@{ HasExited=$false; Path=$targetExe }
$unknownThreads | Add-Member -MemberType ScriptProperty -Name Threads -Value { throw 'anonymous thread read failure' }
Check-PublishProcessGuard 'unreadable thread inventory still blocks publishing' $unknownThreads $true

# Run the actual promotion and full publish verifier on a pinned synthetic package.
. (Join-Path $PSScriptRoot 'mpv-payload-fixture.ps1')
$publishFixture = New-MpvPayloadFixture $repo (Join-Path $run 'promotion')
$fixtureTools = Join-Path $publishFixture.repository 'tools'
[IO.Directory]::CreateDirectory($fixtureTools) | Out-Null
foreach ($file in @('promote-publish.ps1', 'worktree-directory-delete.psm1', 'verify-publish.ps1', 'verify-mpv-payload.ps1',
        'mpv-payload-common.ps1', 'mpv-payload-dependencies.ps1', 'mpv-nuget-content-hash.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $fixtureTools
}

$candidateRelative = 'artifacts/candidates/fixture candidate/publish/win-x64'
$candidate = Join-Path $publishFixture.repository $candidateRelative
$official = Join-Path $publishFixture.repository 'artifacts/publish/win-x64'
[IO.Directory]::CreateDirectory((Split-Path -Parent $candidate)) | Out-Null
[IO.Directory]::Move($publishFixture.publish, $candidate)
$mainExe = Join-Path $candidate 'Momoka.exe'
$oldMarker = Join-Path $official 'nested/old-publish.txt'
Save $oldMarker 'old publish bytes'
$promoteScript = Join-Path $fixtureTools 'promote-publish.ps1'

function Snapshot-Files([string]$Directory) {
    foreach ($file in @(Get-PlainFiles $Directory -Recurse | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($Directory.Length + 1)
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        Write-Output "$relative $hash"
    }
}
function Keeps-OldPublish {
    return (Test-Path -LiteralPath $oldMarker -PathType Leaf) -and
        ([IO.File]::ReadAllText($oldMarker) -ceq 'old publish bytes') -and
        @(Get-ChildItem -LiteralPath (Split-Path -Parent $official) -Filter 'win-x64.previous-*').Count -eq 0
}
$beforePromotion = @(Snapshot-Files $candidate)
$code = Invoke-Fixture 'promote-outside' $promoteScript @('-CandidateRoot', $official)
Check ($code -ne 0 -and (Keeps-OldPublish)) 'candidate outside the allowed root preserves the published directory'
$code = Invoke-Fixture 'promote-wrong-shape' $promoteScript @('-CandidateRoot', (Split-Path -Parent $candidate))
Check ($code -ne 0 -and (Keeps-OldPublish)) 'incomplete candidate path preserves the published directory'

$redirect = Join-Path $publishFixture.repository 'artifacts/candidates/redirect'
$fixtureSourceParent = Split-Path -Parent (Split-Path -Parent $candidate)
New-Item -ItemType Junction -Path $redirect -Target $fixtureSourceParent | Out-Null
try {
    $code = Invoke-Fixture 'promote-junction' $promoteScript @('-CandidateRoot', (Join-Path $redirect 'publish/win-x64'))
    Check ($code -ne 0 -and (Keeps-OldPublish)) 'candidate directory junction is refused without writing through it'
} finally { [IO.Directory]::Delete($redirect) }

$desktopMarker = Join-Path $candidate 'desktop-preview.json'
Save $desktopMarker '{"desktopPreview":true}'
try {
    $code = Invoke-Fixture 'promote-reject-preview' $promoteScript @('-CandidateRoot', $candidate)
    Check ($code -ne 0 -and (Keeps-OldPublish)) 'complete verifier rejects a desktop preview and preserves the old output'
} finally { Remove-Item -LiteralPath $desktopMarker }

$hostfxr = Join-Path $candidate 'hostfxr.dll'
$hideHost = Join-Path (Split-Path -Parent $candidate) 'fixture-hostfxr.dll'
[IO.File]::Move($hostfxr, $hideHost)
try {
    $code = Invoke-Fixture 'promote-missing-runtime' $promoteScript @('-CandidateRoot', $candidate)
    Check ($code -ne 0 -and (Keeps-OldPublish)) 'promotion requires the complete self-contained runtime'
} finally { [IO.File]::Move($hideHost, $hostfxr) }

$held = Enter-PublishLock $publishFixture.repository
try {
    $code = Invoke-Fixture 'promote-lock' $promoteScript @('-CandidateRoot', $candidate)
    Check ($code -ne 0 -and (Keeps-OldPublish)) 'another publish task owns the promotion lock'
} finally {
    $held.ReleaseMutex()
    $held.Dispose()
}
$held = Enter-PublishLock $packageRoot
try {
    $code = Invoke-Fixture 'ordinary-publish-lock' $packageDriver
    Check ($code -ne 0) 'ordinary publisher observes the same checkout lock'
} finally {
    $held.ReleaseMutex()
    $held.Dispose()
}

# Windows allows reading this marker but refuses the directory rename until the handle closes.
$handle = [IO.File]::Open($mainExe, 'Open', 'Read', 'Read')
try {
    $code = Invoke-Fixture 'promote-rollback' $promoteScript @('-CandidateRoot', $candidate, '-Verbose')
    $log = [IO.File]::ReadAllText((Join-Path $run 'promote-rollback.log'))
    Check ($code -ne 0 -and (Keeps-OldPublish) -and $log.Contains('已恢复旧发布件') -and
        (Test-Path -LiteralPath $mainExe -PathType Leaf)) 'blocked candidate rename restores old output and keeps candidate'
} finally { $handle.Dispose() }

$otherBackup = Join-Path (Split-Path -Parent $official) 'win-x64.previous-existing'
Save (Join-Path $otherBackup 'sentinel.txt') 'prior recovery files'
Push-Location -LiteralPath $publishFixture.repository
try {
    $code = Invoke-Fixture 'promote-success' $promoteScript @('-CandidateRoot', $candidateRelative)
} finally { Pop-Location }
$promoted = Test-Path -LiteralPath (Join-Path $official 'Momoka.exe') -PathType Leaf
$afterPromotion = if ($promoted) { @(Snapshot-Files $official) } else { @() }
Check ($code -eq 0 -and $promoted -and (($beforePromotion -join [char]10) -ceq ($afterPromotion -join [char]10))) 'promotion installs the exact verified bytes'
Check ($code -eq 0 -and (-not (Test-Path -LiteralPath $candidate)) -and
    (-not (Test-Path -LiteralPath $oldMarker)) -and
    ([IO.File]::ReadAllText((Join-Path $otherBackup 'sentinel.txt')) -ceq 'prior recovery files') -and
    @(Get-ChildItem -LiteralPath (Split-Path -Parent $official) -Filter 'win-x64.previous-*').Count -eq 1) 'successful promotion consumes the candidate and clears only its own rollback directory'

# Reuse the promoted synthetic output and the production verifier. Only ISCC is a stand-in.
$installerScript = Join-Path $fixtureTools 'installer.ps1'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'installer.ps1') -Destination $installerScript
Save (Join-Path $fixtureTools 'installer/Momoka.iss') 'fixture'
Save (Join-Path $fixtureTools 'installer/Languages/ChineseSimplified.isl') 'fixture'
$compiler = Join-Path $fixtureTools 'fixture-iscc.ps1'
Save $compiler @'
$version = ([string]@($args[0])[0]) -replace '^/DMyAppVersion=', ''
[IO.File]::WriteAllText((Join-Path $PSScriptRoot "../artifacts/Momoka_windows-x64_$version.exe"), 'fixture')
$global:LASTEXITCODE = 0
'@
$installArgs = @('-SkipPublish', '-ISCCPath', $compiler)
$installerOutput = Join-Path $publishFixture.repository 'artifacts/Momoka_windows-x64_*.exe'
$core = Join-Path $official 'Momoka.Core.dll'
$heldCore = Join-Path $run 'held-core.dll'
[IO.File]::Move($core, $heldCore)
try {
    $code = Invoke-Fixture 'installer-incomplete' $installerScript $installArgs
    Check ($code -ne 0 -and -not (Test-Path $installerOutput)) 'incomplete published files block the installer before compilation'
} finally { [IO.File]::Move($heldCore, $core) }
$code = Invoke-Fixture 'installer-complete' $installerScript $installArgs
Check ($code -eq 0 -and (Test-Path $installerOutput)) 'installer accepts the verified promoted files without repository docs'

[IO.File]::WriteAllText((Join-Path $run 'results.json'), ($results.ToArray() | ConvertTo-Json) + "`n", $utf8)
$failed = @($results | Where-Object { -not $_.passed }).Count
Write-Output "共 $($results.Count) 项，通过 $($results.Count - $failed)，失败 $failed，跳过 0。匿名脚本验证：$run"
if ($failed) { exit 1 }
exit 0
