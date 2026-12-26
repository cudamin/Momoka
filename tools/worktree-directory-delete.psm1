Set-StrictMode -Version Latest

# Check each parent before creating a child. Checking just the leaf may already
# have created directories through an ancestor junction.
function Assert-PlainDirectoryChain {
    param([string]$Path, [switch]$Create)

    $parent = [IO.Path]::GetDirectoryName($Path)
    if ($parent) { Assert-PlainDirectoryChain -Path $parent -Create:$Create }
    if ($Create -and -not [IO.Directory]::Exists($Path)) {
        $null = [IO.Directory]::CreateDirectory($Path)
    }
    $attributes = [IO.File]::GetAttributes($Path)
    if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Directory is a reparse point: $Path"
    }
    if (($attributes -band [IO.FileAttributes]::Directory) -eq 0) { throw "Not a directory: $Path" }
}

function Assert-WorktreeRecycleDirectory {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    Assert-PlainDirectoryChain -Path ([IO.Path]::GetFullPath($Path)) -Create
}

function Invoke-WorktreeRecursiveDelete {
    param([Parameter(Mandatory = $true)][string]$Path)

    [IO.Directory]::Delete($Path, $true)
}

function Move-WorktreeToDeleteHolding {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [string]$HoldingPath,
        [scriptblock]$Delete
    )

    # Callers own the worktree / publication preflight. Only move a local, plain
    # directory into this user's holding area on the same drive. Never delete in place.
    $ErrorActionPreference = 'Stop'
    if ($Path -notmatch '^[a-z]:[\\/]') { throw "Expected an absolute local directory: $Path" }
    $Path = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($Path.Length -le 3 -or $Path -match '^[a-z]:\\\$Recycle\.Bin(?:\\|$)') {
        throw "Invalid source directory: $Path"
    }
    Assert-PlainDirectoryChain -Path $Path
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $recycle = [IO.Path]::Combine([IO.Path]::GetPathRoot($Path), '$Recycle.Bin', $sid)
    if (-not $HoldingPath) {
        $HoldingPath = [IO.Path]::Combine($recycle, '$RZZDEL_' + [guid]::NewGuid().ToString('N'))
    } elseif ([IO.Path]::GetDirectoryName($HoldingPath) -ine $recycle -or
        [IO.Path]::GetFileName($HoldingPath) -cnotmatch '^\$RZZ(DEL|FIX|TEST)_[0-9a-f]{32}$') {
        throw "Invalid staging path: $HoldingPath"
    }
    Assert-WorktreeRecycleDirectory -Path $recycle
    [IO.Directory]::Move($Path, $HoldingPath)
    try {
        Assert-PlainDirectoryChain -Path $HoldingPath
        if ($null -eq $Delete) {
            $result = Remove-WorktreeDirectory -Path $HoldingPath
        } else {
            $result = & $Delete $HoldingPath
        }
        if (Test-Path -LiteralPath $HoldingPath) { throw "Deletion left the staging directory in place: $HoldingPath" }
        return $result
    } catch {
        $deleteError = $_
        if (Test-Path -LiteralPath $HoldingPath -PathType Container) {
            if (Test-Path -LiteralPath $Path) {
                throw "Deletion failed and the original path is occupied. Remaining content is at $HoldingPath. $($deleteError.Exception.Message)"
            }
            try {
                [IO.Directory]::Move($HoldingPath, $Path)
            } catch {
                throw "Deletion failed and restoration failed. Remaining content is at $HoldingPath. Delete error: $($deleteError.Exception.Message). Restore error: $($_.Exception.Message)"
            }
        }
        throw $deleteError
    }
}

function Clear-WorktreeReadOnlyAttributes {
    param([Parameter(Mandatory = $true)][string]$Path)

    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Path)
    $cleared = 0

    while ($pending.Count -gt 0) {
        $current = $pending.Pop()
        $attributes = [IO.File]::GetAttributes($current)
        if (($attributes -band [IO.FileAttributes]::ReadOnly) -ne 0) {
            [IO.File]::SetAttributes($current, $attributes -band (-bnot [IO.FileAttributes]::ReadOnly))
            $cleared++
        }

        if (($attributes -band [IO.FileAttributes]::Directory) -eq 0 -or
            ($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            continue
        }

        foreach ($child in [IO.Directory]::EnumerateFileSystemEntries($current)) {
            $pending.Push($child)
        }
    }

    return $cleared
}

function Remove-WorktreeDirectory {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    $deleteAttempts = 0
    $fallbackScans = 0
    $attributesCleared = 0
    try {
        $deleteAttempts++
        Invoke-WorktreeRecursiveDelete -Path $Path
    } catch {
        $initialError = $_
        $deleteException = $_.Exception
        while ($deleteException.InnerException) { $deleteException = $deleteException.InnerException }
        if ($deleteException -isnot [UnauthorizedAccessException]) {
            throw $initialError
        }
        if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
            return [pscustomobject]@{
                UsedReadOnlyFallback = $false
                FallbackScans = $fallbackScans
                AttributesCleared = $attributesCleared
                DeleteAttempts = $deleteAttempts
            }
        }

        $fallbackScans++
        $attributesCleared = Clear-WorktreeReadOnlyAttributes -Path $Path
        if ($attributesCleared -eq 0) { throw $initialError }

        $deleteAttempts++
        Invoke-WorktreeRecursiveDelete -Path $Path
    }

    return [pscustomobject]@{
        UsedReadOnlyFallback = ($fallbackScans -gt 0)
        FallbackScans = $fallbackScans
        AttributesCleared = $attributesCleared
        DeleteAttempts = $deleteAttempts
    }
}

Export-ModuleMember -Function Assert-WorktreeRecycleDirectory, Move-WorktreeToDeleteHolding
