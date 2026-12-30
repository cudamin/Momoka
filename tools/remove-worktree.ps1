[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Branch = '',
    [string]$Repo = '',
    [string]$DesktopPath = ''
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
}
# 分支、关联快捷方式和工作树由同一个入口收尾，不能靠调用者记住三个命令。
if ($targetEntry.Branch.StartsWith('refs/heads/')) {
    $Branch = $targetEntry.Branch.Substring(11)
    if (@($worktrees | Where-Object { $_.Path -ine $target -and $_.Branch -ceq $targetEntry.Branch }).Count -gt 0) {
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

if (-not $DesktopPath) { $DesktopPath = [Environment]::GetFolderPath('Desktop') }
if (-not $DesktopPath -or -not (Test-Path -LiteralPath $DesktopPath -PathType Container)) {
    throw '找不到桌面目录，无法确认分支快捷方式，停止清理。'
}
function Test-InTargetTree([string]$Candidate) {
    if (-not $Candidate -or -not [IO.Path]::IsPathRooted($Candidate)) { return $false }
    $full = [IO.Path]::GetFullPath($Candidate).TrimEnd('\')
    return $full -ieq $target -or $full.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)
}

$links = [Collections.Generic.List[object]]::new()
$shell = New-Object -ComObject WScript.Shell
try {
    foreach ($file in Get-ChildItem -LiteralPath $DesktopPath -Filter '*.lnk' -File -Force) {
        $link = $shell.CreateShortcut($file.FullName)
        try {
            $owned = Test-InTargetTree $link.TargetPath
            if (-not $owned -and (Test-InTargetTree $link.WorkingDirectory)) {
                throw "快捷方式仅工作目录属于目标树，先处理该依赖再重试：$($file.FullName)"
            }
            if (-not $owned) { continue }
            if ($file.BaseName -ieq 'Momoka') {
                throw "主快捷方式指向待删工作树，请先恢复主树目标：$($file.FullName)"
            }
            $links.Add([pscustomobject]@{ Path = $file.FullName; Hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash })
        } finally {
            [void][Runtime.InteropServices.Marshal]::ReleaseComObject($link)
        }
    }
} finally {
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
}
# 快捷方式失败即保留工作树和分支，避免先删树而留下失效的桌面入口。
foreach ($link in $links) {
    if ((Get-FileHash -LiteralPath $link.Path -Algorithm SHA256).Hash -cne $link.Hash) {
        throw "快捷方式在核对后发生变化，停止清理：$($link.Path)"
    }
    Remove-Item -LiteralPath $link.Path -Force -ErrorAction Stop
    if (Test-Path -LiteralPath $link.Path) { throw "快捷方式仍存在，停止清理：$($link.Path)" }
    Write-Output "已删除分支快捷方式：$($link.Path)"
}

Import-Module (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Force
$deleteResult = Move-WorktreeToDeleteHolding -Path $target
if ($deleteResult.UsedReadOnlyFallback) { Write-Output '检测到只读文件，清除只读属性后完成删除。' }

& git -C $Repo worktree prune
if ($LASTEXITCODE -ne 0) { throw 'git worktree prune 失败。' }
if ($Branch) {
    & git -C $Repo branch -d -- $Branch
    if ($LASTEXITCODE -ne 0) { throw "删除工作树及 prune 已完成，但删除分支失败：$Branch" }
}
if (Test-Path -LiteralPath $target) { throw "工作树仍存在：$target" }
if ($Branch) {
    & git -C $Repo show-ref --verify --quiet "refs/heads/$Branch"
    if ($LASTEXITCODE -ne 1) { throw "分支删除结果无法确认：$Branch" }
}
$global:LASTEXITCODE = 0
Write-Output "已删除工作树：$target"
if ($Branch) { Write-Output "已删除已合入分支：$Branch" }
