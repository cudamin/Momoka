[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# tools/remove-worktree.ps1 的离线回归：临时 git 仓库里建分支和工作树，
# 验证未合入、工作树不干净时拒绝，合入且干净后删除成功、分支与登记一并清掉，
# 且整个过程不往当前用户的 Windows 回收站新增条目（本机工具沙箱的删除钩子会回收）。
# 不联网、不构建产品。

$repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$tool = Join-Path $PSScriptRoot 'remove-worktree.ps1'
$root = Join-Path $repo ('artifacts\worktree-tool-tests\' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$recycle = Join-Path ([IO.Path]::GetPathRoot($repo)) ("`$Recycle.Bin\$sid")
$passed = 0

function Check([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "[失败] $Name" }
    $script:passed++
    Write-Output "[通过] $Name"
}

function Remove-TestRoot([string]$Target) {
    if (-not (Test-Path -LiteralPath $Target)) { return }
    Get-ChildItem -LiteralPath $Target -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReadOnly } |
        ForEach-Object { $_.Attributes = $_.Attributes -bxor [IO.FileAttributes]::ReadOnly }
    if (Test-Path -LiteralPath $recycle -PathType Container) {
        $holding = Join-Path $recycle ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::Move($Target, $holding)
        [IO.Directory]::Delete($holding, $true)
    } else {
        [IO.Directory]::Delete($Target, $true)
    }
}

function Recycle-Count {
    if (-not (Test-Path -LiteralPath $recycle -PathType Container)) { return 0 }
    return @([IO.Directory]::GetFileSystemEntries($recycle)).Count
}

function Invoke-Git([string]$WorkingDirectory, [string[]]$Arguments) {
    $output = @(& git -C $WorkingDirectory @Arguments 2>&1)
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') 失败：$($output -join ' ')" }
    return $output
}

$fixture = Join-Path $root 'repo'
$null = New-Item -ItemType Directory -Path $fixture
try {
    $null = Invoke-Git $fixture @('init', '-q', '-b', 'master')
    $null = Invoke-Git $fixture @('config', 'user.name', 'Fixture')
    $null = Invoke-Git $fixture @('config', 'user.email', 'fixture@example.invalid')
    $null = Invoke-Git $fixture @('config', 'core.autocrlf', 'false')
    Set-Content -LiteralPath (Join-Path $fixture 'README.md') -Value 'fixture' -Encoding utf8
    $null = Invoke-Git $fixture @('add', 'README.md')
    $null = Invoke-Git $fixture @('commit', '-q', '-m', 'init')

    $null = New-Item -ItemType Directory -Path (Join-Path $fixture '.agents\worktrees') -Force
    $worktree = Join-Path $fixture '.agents\worktrees\feature-wt'
    $null = Invoke-Git $fixture @('branch', 'feature')
    $null = Invoke-Git $fixture @('worktree', 'add', '-q', $worktree, 'feature')
    Set-Content -LiteralPath (Join-Path $worktree 'feature.txt') -Value 'feature' -Encoding utf8
    $null = Invoke-Git $worktree @('add', 'feature.txt')
    $null = Invoke-Git $worktree @('commit', '-q', '-m', 'feature work')
    $junk = Join-Path $worktree 'artifacts\junk'
    $null = New-Item -ItemType Directory -Path $junk -Force
    Set-Content -LiteralPath (Join-Path $junk 'a.txt') -Value 'junk' -Encoding utf8

    $refused = $false
    try { & $tool -Path $worktree -Branch feature -Repo $fixture | Out-Null } catch { $refused = $true }
    Check $refused '未合入分支被拒绝'
    Check (Test-Path -LiteralPath $worktree) '拒绝后工作树仍在'
    Check (@(& git -C $fixture branch --list feature).Count -eq 1) '拒绝后分支仍在'

    $null = Invoke-Git $fixture @('merge', '-q', '--no-edit', 'feature')
    $refused = $false
    try { & $tool -Path $worktree -Branch feature -Repo $fixture | Out-Null } catch { $refused = $true }
    Check $refused '工作树有未跟踪内容时被拒绝'
    Check (Test-Path -LiteralPath $worktree) '拒绝后未删除工作树'

    Remove-TestRoot $junk
    $before = Recycle-Count
    & $tool -Path $worktree -Branch feature -Repo $fixture | Out-Null
    $after = Recycle-Count
    Check (-not (Test-Path -LiteralPath $worktree)) '合入且干净后工作树已删除'
    Check (@(& git -C $fixture branch --list feature).Count -eq 0) '已合入分支已删除'
    $listing = @(& git -C $fixture worktree list --porcelain)
    Check (-not ($listing -like "*$worktree*")) '工作树登记已清理'
    Check ($after -eq $before) "回收站条目未增加（前 $before，后 $after）"
} finally {
    Remove-TestRoot $root
}

Write-Output "remove-worktree 回归通过：$passed 项。"
