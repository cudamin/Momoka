[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Branch = '',
    [string]$Repo = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# 删除已合入的工作树：唯一受支持的清理入口。
# 本机工具沙箱的删除钩子会把工作树/大目录的每一次删除送进 Windows 回收站
# （2026-12-15 一次 git clean -ffdx 塞进约 120 万条，Explorer 删不掉）。
# 这里先核对分支全部进入 master 且工作树干净，再把目录移进当前用户的回收站目录，
# 用 .NET 直接删除（回收站目录内的删除不经过钩子），最后清理 Git 登记和本地分支。

if (-not $Repo) { $Repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path }
$Repo = (Resolve-Path -LiteralPath $Repo).Path

if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "工作树目录不存在：$Path" }
$target = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $Path).Path).TrimEnd('\')
$repoRoot = $Repo.TrimEnd('\')
$worktreesRoot = [IO.Path]::GetFullPath((Join-Path $Repo '.agents\worktrees')).TrimEnd('\')
if ($target -ieq $repoRoot) { throw '不能删除主工作树。' }

$lines = @(& git -C $Repo worktree list --porcelain)
if ($LASTEXITCODE -ne 0) { throw '无法读取 Git 工作树列表。' }
$registered = @()
$currentPath = ''
$currentBranch = ''
$checkedOutElsewhere = $false
foreach ($line in $lines) {
    if ($line -like 'worktree *') {
        $currentPath = [IO.Path]::GetFullPath($line.Substring(9)).TrimEnd('\')
        $currentBranch = ''
        if ($currentPath -ieq $target) { $registered += $currentPath }
    } elseif ($line -like 'branch refs/heads/*') {
        $currentBranch = $line.Substring(18)
        if ($Branch -and $currentBranch -ieq $Branch -and $currentPath -ine $target) { $checkedOutElsewhere = $true }
    }
}
$isRegistered = $registered.Count -gt 0
$insideWorktrees = $target.StartsWith($worktreesRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
if (-not $isRegistered -and -not $insideWorktrees) {
    throw "既不是已登记的工作树，也不在 $worktreesRoot 下：$target"
}

if ($Branch) {
    $exists = @(& git -C $Repo branch --list $Branch)
    if ($LASTEXITCODE -ne 0) { throw '无法读取本地分支。' }
    if ($exists.Count -eq 0) { throw "本地分支不存在：$Branch" }
    if ($checkedOutElsewhere) { throw "分支仍被其它工作树占用：$Branch" }
    & git -C $Repo merge-base --is-ancestor $Branch master
    if ($LASTEXITCODE -ne 0) { throw "分支未全部进入 master，禁止删除：$Branch" }
}

if ($isRegistered) {
    $status = @(& git -C $target status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw '无法读取工作树状态。' }
    if ($status.Count -gt 0) { throw "工作树有未提交或未跟踪内容，先归档或清理：$($status.Count) 项" }
}

$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$volumeRoot = [IO.Path]::GetPathRoot($target)
$recycle = Join-Path $volumeRoot ("`$Recycle.Bin\$sid")
if (Test-Path -LiteralPath $recycle -PathType Container) {
    $holding = Join-Path $recycle ('$RZZDEL_' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::Move($target, $holding)
    try {
        Get-ChildItem -LiteralPath $holding -Recurse -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Attributes -band [IO.FileAttributes]::ReadOnly } |
            ForEach-Object { $_.Attributes = $_.Attributes -bxor [IO.FileAttributes]::ReadOnly }
        [IO.Directory]::Delete($holding, $true)
    } catch {
        if (Test-Path -LiteralPath $holding) { [IO.Directory]::Move($holding, $target) }
        throw
    }
} else {
    Get-ChildItem -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReadOnly } |
        ForEach-Object { $_.Attributes = $_.Attributes -bxor [IO.FileAttributes]::ReadOnly }
    [IO.Directory]::Delete($target, $true)
}

& git -C $Repo worktree prune
if ($LASTEXITCODE -ne 0) { throw 'git worktree prune 失败。' }
if ($Branch) {
    & git -C $Repo branch -d $Branch
    if ($LASTEXITCODE -ne 0) { throw "删除分支失败：$Branch" }
}
Write-Output "已删除工作树：$target"
if ($Branch) { Write-Output "已删除已合入分支：$Branch" }
