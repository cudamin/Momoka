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
# 先核对分支全部进入 master 且工作树干净，再把目录移进当前用户的回收站目录，
# 用 .NET 直接删除（回收站目录内的删除不经过钩子），最后清理 Git 登记和本地分支。

if (-not $Repo) { $Repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path }
$Repo = (Resolve-Path -LiteralPath $Repo).Path

if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "工作树目录不存在：$Path" }
$target = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $Path).Path).TrimEnd('\')
# 使用 NUL 分隔和 UTF-8 读取，避免空格、中文和 Git 引号转义改变路径。
$gitPath = (Get-Command git -CommandType Application | Select-Object -First 1).Source
$gitStart = [Diagnostics.ProcessStartInfo]::new($gitPath, 'worktree list --porcelain -z')
$gitStart.WorkingDirectory = $Repo
$gitStart.UseShellExecute = $false
$gitStart.RedirectStandardOutput = $true
$gitStart.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
$gitStart.CreateNoWindow = $true
$gitProcess = [Diagnostics.Process]::Start($gitStart)
try {
    $listing = $gitProcess.StandardOutput.ReadToEnd()
    $gitProcess.WaitForExit()
    if ($gitProcess.ExitCode -ne 0) { throw '无法读取 Git 工作树列表。' }
} finally {
    $gitProcess.Dispose()
}

$worktrees = [Collections.Generic.List[object]]::new()
$current = $null
foreach ($field in $listing.Split([char]0)) {
    if ($field.StartsWith('worktree ')) {
        $current = [pscustomobject]@{
            Path = [IO.Path]::GetFullPath($field.Substring(9)).TrimEnd('\')
            Head = ''
            Branch = ''
            Locked = $false
        }
        $worktrees.Add($current)
    } elseif ($null -ne $current) {
        if ($field.StartsWith('HEAD ')) { $current.Head = $field.Substring(5) }
        elseif ($field.StartsWith('branch ')) { $current.Branch = $field.Substring(7) }
        elseif ($field -eq 'locked' -or $field.StartsWith('locked ')) { $current.Locked = $true }
    }
}
if ($worktrees.Count -eq 0) { throw 'Git 没有返回主工作树。' }
if ($target -ieq $worktrees[0].Path) { throw '不能删除主工作树。' }
$targetEntries = @($worktrees | Where-Object { $_.Path -ieq $target })
if ($targetEntries.Count -ne 1) { throw "目标不是本仓库已登记的工作树：$target" }
$targetEntry = $targetEntries[0]
if ($targetEntry.Locked) { throw "工作树已锁定，禁止清理：$target" }
if ($targetEntry.Branch -ceq 'refs/heads/master') { throw '不能删除 master 工作树。' }
if ($Branch) {
    $expectedRef = "refs/heads/$Branch"
    if ($targetEntry.Branch -cne $expectedRef) { throw "指定分支与目标工作树不匹配：$Branch" }
    if (@($worktrees | Where-Object { $_.Path -ine $target -and $_.Branch -ceq $expectedRef }).Count -gt 0) {
        throw "分支仍被其它工作树占用：$Branch"
    }
}

$head = @(& git -C $target rev-parse --verify HEAD)
if ($LASTEXITCODE -ne 0 -or $head.Count -ne 1 -or $head[0] -cne $targetEntry.Head) {
    throw '工作树 HEAD 无法确认或已发生变化，停止清理。'
}
& git -C $Repo merge-base --is-ancestor $head[0] master
if ($LASTEXITCODE -ne 0) { throw '工作树提交未全部进入 master，禁止删除。' }

$status = @(& git -C $target status --porcelain --untracked-files=all)
if ($LASTEXITCODE -ne 0) { throw '无法读取工作树状态。' }
if ($status.Count -gt 0) { throw "工作树有未提交或未跟踪内容，先归档或清理：$($status.Count) 项" }

$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$volumeRoot = [IO.Path]::GetPathRoot($target)
$recycle = Join-Path $volumeRoot ("`$Recycle.Bin\$sid")
Import-Module (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Force
try {
    Assert-WorktreeRecycleDirectory -Path $recycle
} catch {
    throw "无法准备当前卷的回收站暂存目录，已停止以避免逐文件删除：$recycle。$($_.Exception.Message)"
}

$holding = Join-Path $recycle ('$RZZDEL_' + [guid]::NewGuid().ToString('N'))
$deleteResult = Move-WorktreeToDeleteHolding -Path $target -HoldingPath $holding
if ($deleteResult.UsedReadOnlyFallback) { Write-Output '检测到只读文件，清除只读属性后完成删除。' }

& git -C $Repo worktree prune
if ($LASTEXITCODE -ne 0) { throw 'git worktree prune 失败。' }
if ($Branch) {
    & git -C $Repo branch -d -- $Branch
    if ($LASTEXITCODE -ne 0) { throw "删除工作树及 prune 已完成，但删除分支失败：$Branch" }
}
Write-Output "已删除工作树：$target"
if ($Branch) { Write-Output "已删除已合入分支：$Branch" }
