# 统一入口和入口自测都只回收自己新建的匿名数据。缺失的目录允许由本轮测试创建。
function Assert-RegressionDirectory([string]$Path) {
    $parent = [IO.Path]::GetDirectoryName($Path)
    if ($parent) { Assert-RegressionDirectory $parent }
    try { $attributes = [IO.File]::GetAttributes($Path) }
    catch [IO.DirectoryNotFoundException] { return }
    catch [IO.FileNotFoundException] { return }
    if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or -not ($attributes -band [IO.FileAttributes]::Directory)) {
        throw "回归输出必须是普通目录，不能是文件或重解析点：$Path"
    }
}

function New-RegressionOutput([string]$Root, [string]$Path) {
    $output = [IO.Path]::GetFullPath($Path)
    $allowed = (Join-Path $Root 'artifacts') + [IO.Path]::DirectorySeparatorChar
    if (-not $output.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) {
        throw '输出必须是所属工作树 artifacts 下的新目录，不覆盖已有证据。'
    }
    Assert-RegressionDirectory $output
    $null = New-Item -Path $output -ItemType Directory -ErrorAction Stop
    return $output
}

function Remove-RegressionFixture([string]$Batch, [string]$Path) {
    $target = [IO.Path]::GetFullPath($Path)
    if (-not $target.StartsWith($Batch + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "临时数据越过本次回归目录：$target"
    }
    Assert-RegressionDirectory $target
    if (-not [IO.Directory]::Exists($target)) { return }
    Import-Module (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -ErrorAction Stop
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $recycle = Join-Path ([IO.Path]::GetPathRoot($target)) ('$Recycle.Bin\' + $sid)
    Assert-RegressionDirectory $recycle
    Assert-WorktreeRecycleDirectory -Path $recycle
    $holding = Join-Path $recycle ('$RZZFIX_' + [guid]::NewGuid().ToString('N'))
    $null = Move-WorktreeToDeleteHolding -Path $target -HoldingPath $holding
}
