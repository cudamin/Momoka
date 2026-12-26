[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$CandidateRoot
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'mpv-payload-common.ps1')
Import-Module (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Force
. (Join-Path $PSScriptRoot 'release-ledger-common.ps1')

$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Assert-ReleaseLedger -Repo $repo
$source = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($CandidateRoot)
$source = [IO.Path]::GetFullPath($source).TrimEnd('\', '/')
$candidates = (Join-Path $repo 'artifacts\candidates') + '\'
if (-not $source.StartsWith($candidates, [StringComparison]::OrdinalIgnoreCase)) {
    throw '候选目录必须位于本树 artifacts/candidates/<唯一名>/publish/win-x64。'
}
$parts = $source.Substring($candidates.Length).Split('\')
if ($parts.Length -ne 3 -or $parts[1] -ne 'publish' -or $parts[2] -ne 'win-x64') {
    throw '候选目录须指向 artifacts/candidates/<唯一名>/publish/win-x64。'
}

$target = Join-Path $repo 'artifacts\publish\win-x64'
$parent = Split-Path -Parent $target
$lock = Enter-PublishLock $repo
try {
    $null = @(Get-PlainFiles $source -Recurse)
    Assert-PlainPath $target
    $hadPrevious = Test-Path -LiteralPath $target
    if ($hadPrevious) { $null = @(Get-PlainFiles $target -Recurse) }

    & (Join-Path $PSScriptRoot 'verify-publish.ps1') -PublishRoot $source -RepositoryRoot $repo -SelfContained
    if (-not $?) { throw '候选件发布验证失败。' }

    Assert-PublishProcessesStopped @((Join-Path $source 'Momoka.exe'), (Join-Path $target 'Momoka.exe'))

    # Both roots are in this checkout. Directory.Move performs a rename without copying any files.
    [IO.Directory]::CreateDirectory($parent) | Out-Null
    $previous = $null
    if ($hadPrevious) {
        $previous = Join-Path $parent ('win-x64.previous-' + [guid]::NewGuid().ToString('N'))
        Write-Verbose "暂存旧发布件至 $previous"
        [IO.Directory]::Move($target, $previous)
    }
    try {
        [IO.Directory]::Move($source, $target)
    } catch {
        if ($previous) {
            try {
                [IO.Directory]::Move($previous, $target)
                Write-Verbose "已恢复旧发布件至 $target"
            }
            catch { throw "切换失败，旧发布件保留在 $previous。请先核对占用并恢复到 $target。" }
        }
        throw
    }

    if ($previous) {
        try {
            # This exact path was created by renaming the preflighted previous output.
            Assert-PlainPath $previous
            $null = Move-WorktreeToDeleteHolding -Path $previous
        } catch {
            Write-Warning "已切换正式发布件。旧目录待清理：$previous。$($_.Exception.Message)"
        }
    }
    Write-Output "候选件已原样切换至 $target"
} finally {
    $lock.ReleaseMutex()
    $lock.Dispose()
}
