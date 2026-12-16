Set-StrictMode -Version Latest

function Assert-WorktreeRecycleDirectory {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    $null = [IO.Directory]::CreateDirectory($Path)
    $attributes = [IO.File]::GetAttributes($Path)
    if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Recycle staging directory is a reparse point: $Path"
    }
}

function Invoke-WorktreeRecursiveDelete {
    param([Parameter(Mandatory = $true)][string]$Path)

    [IO.Directory]::Delete($Path, $true)
}

function Move-WorktreeToDeleteHolding {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$HoldingPath,
        [scriptblock]$Delete
    )

    [IO.Directory]::Move($Path, $HoldingPath)
    try {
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
