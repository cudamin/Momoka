[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Import-Module (Join-Path $PSScriptRoot 'worktree-directory-delete.psm1') -Force

# tools/remove-worktree.ps1 的离线回归：临时 git 仓库里建分支和工作树，
# 验证未合入、工作树不干净时拒绝，合入且干净后删除成功、关联快捷方式、分支与登记一并清掉，
# 且整个过程不往当前用户的 Windows 回收站新增条目（本机工具沙箱的删除钩子会回收）。
# 不联网、不构建产品。

$repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$tool = Join-Path $PSScriptRoot 'remove-worktree.ps1'
$root = Join-Path $repo ('artifacts\worktree-tool-tests\' + [guid]::NewGuid().ToString('N'))
# WScript.Shell 在英文 Windows 上会把无法用系统代码页表示的文件名写成问号。
# 仅快捷方式夹具使用 ASCII；下方继续用中文和空格验证 Git 工作树路径。
$desktop = Join-Path $root 'fixture desktop'
$retainedShortcuts = Join-Path $root 'retained-shortcuts'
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
    $null = Remove-TestDirectory $Target
}

function Remove-TestDirectory([string]$Target) {
    $resolved = [IO.Path]::GetFullPath($Target).TrimEnd('\')
    if ($resolved -ine $root -and
        -not $resolved.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "测试只能清理自己的夹具目录：$resolved"
    }
    $testHolding = Join-Path $recycle ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
    return Move-WorktreeToDeleteHolding -Path $resolved -HoldingPath $testHolding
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

function New-TestShortcut([string]$Name, [string]$Target, [string]$WorkingDirectory) {
    $link = Join-Path $desktop ($Name + '.lnk')
    if ($link.Substring($root.Length) -match '[^\x00-\x7F]') {
        throw "快捷方式夹具路径必须兼容英文 Windows：$link"
    }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $null
    try {
        $shortcut = $shell.CreateShortcut($link)
        $shortcut.TargetPath = $Target
        $shortcut.WorkingDirectory = $WorkingDirectory
        $shortcut.Save()
        if (-not [IO.File]::Exists($link)) { throw "快捷方式没有保存到预期位置：$link" }
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut)
        $shortcut = $null
        $shortcut = $shell.CreateShortcut($link)
        if ($shortcut.TargetPath -ine $Target -or $shortcut.WorkingDirectory -ine $WorkingDirectory) {
            throw "快捷方式目标或工作目录回读不一致：$link"
        }
    } finally {
        if ($null -ne $shortcut) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut) }
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
    return $link
}

Assert-WorktreeRecycleDirectory -Path $recycle
$recycleBefore = Recycle-Count
$holdingBefore = @(Get-ChildItem -LiteralPath $recycle -Directory -Filter '$RZZ*' -ErrorAction Stop).Count
$null = New-Item -ItemType Directory -Path $root
$null = New-Item -ItemType Directory -Path $desktop
$null = New-Item -ItemType Directory -Path $retainedShortcuts
$fixture = Join-Path $root 'repo'
$null = New-Item -ItemType Directory -Path $fixture
try {
    $null = Invoke-Git $fixture @('init', '-q', '-b', 'master')
    $null = Invoke-Git $fixture @('config', 'user.name', 'Fixture')
    $null = Invoke-Git $fixture @('config', 'user.email', 'fixture@example.invalid')
    $null = Invoke-Git $fixture @('config', 'core.autocrlf', 'false')
    Set-Content -LiteralPath (Join-Path $fixture 'README.md') -Value 'fixture' -Encoding utf8
    Set-Content -LiteralPath (Join-Path $fixture '.gitignore') -Value "artifacts/`n" -Encoding utf8
    $null = Invoke-Git $fixture @('add', 'README.md', '.gitignore')
    $null = Invoke-Git $fixture @('commit', '-q', '-m', 'init')

    $null = New-Item -ItemType Directory -Path (Join-Path $fixture '.agents\worktrees') -Force
    $worktree = Join-Path $fixture '.agents\worktrees\feature-wt'
    $null = Invoke-Git $fixture @('branch', 'feature')
    $null = Invoke-Git $fixture @('worktree', 'add', '-q', $worktree, 'feature')
    Set-Content -LiteralPath (Join-Path $worktree 'feature.txt') -Value 'feature' -Encoding utf8
    $null = Invoke-Git $worktree @('add', 'feature.txt')
    $null = Invoke-Git $worktree @('commit', '-q', '-m', 'feature work')
    $ownFolder = Join-Path $worktree 'artifacts\publish\win-x64'
    $ownShortcut = New-TestShortcut 'branch preview' (Join-Path $ownFolder 'Momoka.exe') $ownFolder
    [IO.File]::SetAttributes($ownShortcut, [IO.FileAttributes]::Hidden)
    $otherFolder = Join-Path $root 'other-tree\publish'
    $otherShortcut = New-TestShortcut 'other preview' (Join-Path $otherFolder 'Momoka.exe') $otherFolder
    $prefixFolder = $worktree + '-other\publish'
    $prefixShortcut = New-TestShortcut 'same prefix' (Join-Path $prefixFolder 'Momoka.exe') $prefixFolder
    $refused = $false
    try { & $tool -Path $worktree -Repo $fixture -DesktopPath $desktop | Out-Null } catch {
        $refused = $_.Exception.Message -match '未全部进入 master'
        if (-not $refused) { throw }
    }
    Check ($refused -and (Test-Path -LiteralPath (Join-Path $worktree 'feature.txt'))) '不传分支时仍拒绝未合入的工作树 HEAD'
    Check (Test-Path -LiteralPath $ownShortcut) '未合入前检失败时保留关联快捷方式'
    $junk = Join-Path $worktree '.scratch\junk'
    for ($index = 0; $index -lt 512; $index++) {
        $nested = Join-Path $junk ("nested\level-$index")
        $null = New-Item -ItemType Directory -Path $nested -Force
        Set-Content -LiteralPath (Join-Path $nested "item-$index.txt") -Value "fixture $index" -Encoding utf8
    }

    $refused = $false
    try { & $tool -Path $worktree -Branch feature -Repo $fixture -DesktopPath $desktop | Out-Null } catch { $refused = $_.Exception.Message -match '未全部进入 master' }
    Check $refused '未合入分支被拒绝'
    Check (Test-Path -LiteralPath $worktree) '拒绝后工作树仍在'
    Check (@(& git -C $fixture branch --list feature).Count -eq 1) '拒绝后分支仍在'
    Check ([IO.File]::ReadAllText((Join-Path $junk 'nested\level-511\item-511.txt')).Trim() -eq 'fixture 511') '拒绝前多层未跟踪样例完整'

    $null = Invoke-Git $fixture @('merge', '-q', '--no-edit', 'feature')
    $null = Invoke-Git $fixture @('config', 'status.showUntrackedFiles', 'no')
    $refused = $false
    try { & $tool -Path $worktree -Branch feature -Repo $fixture -DesktopPath $desktop | Out-Null } catch { $refused = $_.Exception.Message -match '未提交或未跟踪' }
    Check $refused '工作树有大量未跟踪内容时被拒绝'
    Check (Test-Path -LiteralPath $worktree) '拒绝后未删除工作树'
    Check (Test-Path -LiteralPath (Join-Path $junk 'nested\level-511\item-511.txt')) '拒绝后多层未跟踪样例完整'
    Check (Test-Path -LiteralPath $ownShortcut) '不干净前检失败时保留关联快捷方式'
    $null = Invoke-Git $fixture @('config', '--unset', 'status.showUntrackedFiles')

    Remove-TestRoot $junk
    $null = Invoke-Git $fixture @('branch', 'other-feature')
    $refused = $false
    try { & $tool -Path $worktree -Branch other-feature -Repo $fixture -DesktopPath $desktop | Out-Null } catch { $refused = $_.Exception.Message -match '不匹配' }
    Check ($refused -and (Test-Path -LiteralPath $worktree) -and
        @(& git -C $fixture branch --list other-feature).Count -eq 1) '错误的分支参数被拒绝且两个目标均保留'

    $null = Invoke-Git $fixture @('worktree', 'lock', '--reason', 'fixture active session', $worktree)
    $refused = $false
    try { & $tool -Path $worktree -Branch feature -Repo $fixture -DesktopPath $desktop | Out-Null } catch { $refused = $_.Exception.Message -match '已锁定' }
    Check ($refused -and (Test-Path -LiteralPath $worktree)) '带原因的 Git 工作树锁阻止清理'
    Check (Test-Path -LiteralPath $ownShortcut) '锁定前检失败时保留关联快捷方式'
    $null = Invoke-Git $fixture @('worktree', 'unlock', $worktree)

    $refused = $false
    try { & $tool -Path $fixture -Repo $worktree -DesktopPath $desktop | Out-Null } catch { $refused = $_.Exception.Message -match '主工作树' }
    Check ($refused -and (Test-Path -LiteralPath (Join-Path $fixture 'README.md'))) '通过附属树调用也不能删除真正主树'

    $unregistered = Join-Path $fixture '.agents\worktrees\unregistered'
    $null = New-Item -ItemType Directory -Path $unregistered
    [IO.File]::WriteAllText((Join-Path $unregistered 'keep.txt'), 'preserve unregistered fixture')
    $refused = $false
    try { & $tool -Path $unregistered -Repo $fixture -DesktopPath $desktop | Out-Null } catch { $refused = $_.Exception.Message -match '已登记' }
    Check ($refused -and (Test-Path -LiteralPath (Join-Path $unregistered 'keep.txt'))) '未登记目录即使位于旧工作树目录内也保留'

    $mainShortcut = New-TestShortcut 'Momoka' (Join-Path $ownFolder 'Momoka.exe') $ownFolder
    $refused = $false
    try { & $tool -Path $worktree -Repo $fixture -DesktopPath $desktop | Out-Null } catch {
        $refused = $_.Exception.Message -match 'Momoka|主快捷方式'
        if (-not $refused) { throw }
    }
    Check ($refused -and (Test-Path -LiteralPath $mainShortcut) -and (Test-Path -LiteralPath $ownShortcut) -and
        (Test-Path -LiteralPath $worktree) -and @(& git -C $fixture branch --list feature).Count -eq 1) '主快捷方式指向待删树时拒绝，关联快捷方式、树和分支均保留'
    Move-Item -LiteralPath $mainShortcut -Destination $retainedShortcuts

    $dependentShortcut = New-TestShortcut 'external dependency' (Join-Path $otherFolder 'Momoka.exe') $ownFolder
    $refused = $false
    try { & $tool -Path $worktree -Repo $fixture -DesktopPath $desktop | Out-Null } catch {
        $refused = $_.Exception.Message -match '工作目录|WorkingDirectory'
        if (-not $refused) { throw }
    }
    Check ($refused -and (Test-Path -LiteralPath $dependentShortcut) -and (Test-Path -LiteralPath $ownShortcut) -and
        (Test-Path -LiteralPath $worktree) -and @(& git -C $fixture branch --list feature).Count -eq 1) '外部目标仍依赖待删树工作目录时阻断并保留全部目标'
    Move-Item -LiteralPath $dependentShortcut -Destination $retainedShortcuts

    $junk = Join-Path $worktree 'artifacts\junk'
    for ($index = 0; $index -lt 512; $index++) {
        $nested = Join-Path $junk ("nested\level-$index")
        $null = New-Item -ItemType Directory -Path $nested -Force
        Set-Content -LiteralPath (Join-Path $nested "item-$index.txt") -Value "fixture $index" -Encoding utf8
    }
    $readOnlyFile = Join-Path $junk 'nested\level-511\item-511.txt'
    [IO.File]::SetAttributes($readOnlyFile, [IO.FileAttributes]::ReadOnly)
    $before = Recycle-Count
    $beforeHolding = @(Get-ChildItem -LiteralPath $recycle -Directory -Filter '$RZZDEL_*' -ErrorAction SilentlyContinue).Count
    & $tool -Path $worktree -Branch feature -Repo $fixture -DesktopPath $desktop | Out-Null
    $after = Recycle-Count
    $afterHolding = @(Get-ChildItem -LiteralPath $recycle -Directory -Filter '$RZZDEL_*' -ErrorAction SilentlyContinue).Count
    Check (-not (Test-Path -LiteralPath $worktree)) '合入且干净后工作树已删除'
    Check (@(& git -C $fixture branch --list feature).Count -eq 0) '已合入分支已删除'
    Check (-not (Test-Path -LiteralPath $ownShortcut)) '自动删除目标位于待删树下的分支快捷方式'
    Check ((Test-Path -LiteralPath $otherShortcut) -and (Test-Path -LiteralPath $prefixShortcut)) '保留其他工作树和同名前缀路径的快捷方式'
    $listing = @(& git -C $fixture worktree list --porcelain)
    Check (@($listing | Where-Object { $_ -like 'worktree *' }).Count -eq 1) '工作树登记已清理且仅保留主树'
    Check ($after -eq $before -and $afterHolding -eq $beforeHolding) "普通清理及只读回退都未增加回收站条目或残留暂存目录（前 $before/$beforeHolding，后 $after/$afterHolding）"

    $outsideWorktree = Join-Path $root 'codex 工作树\带 空格'
    $null = Invoke-Git $fixture @('worktree', 'add', '-q', '-b', 'codex-fixture', $outsideWorktree, 'master')
    & $tool -Path $outsideWorktree -Repo $fixture -DesktopPath $desktop | Out-Null
    Check (-not (Test-Path -LiteralPath $outsideWorktree) -and
        @(& git -C $fixture branch --list codex-fixture).Count -eq 0) '旧工作树目录外的已登记中文空格路径可以清理'

    $fastPath = Join-Path $root 'fast-path'
    $null = New-Item -ItemType Directory -Path (Join-Path $fastPath 'nested') -Force
    [IO.File]::WriteAllText((Join-Path $fastPath 'nested\item.txt'), 'fixture')
    $fastPathResult = Remove-TestDirectory $fastPath
    Check (-not $fastPathResult.UsedReadOnlyFallback -and $fastPathResult.FallbackScans -eq 0 -and
        $fastPathResult.DeleteAttempts -eq 1 -and -not (Test-Path -LiteralPath $fastPath)) '普通目录直接递归删除，不触发只读扫描'

    $readOnlyPath = Join-Path $root 'readonly-path'
    $null = New-Item -ItemType Directory -Path (Join-Path $readOnlyPath 'nested') -Force
    $readOnlyFixture = Join-Path $readOnlyPath 'nested\readonly.txt'
    [IO.File]::WriteAllText($readOnlyFixture, 'fixture')
    [IO.File]::SetAttributes($readOnlyFixture, [IO.FileAttributes]::ReadOnly)
    $readOnlyResult = Remove-TestDirectory $readOnlyPath
    Check ($readOnlyResult.UsedReadOnlyFallback -and $readOnlyResult.FallbackScans -eq 1 -and
        $readOnlyResult.AttributesCleared -gt 0 -and $readOnlyResult.DeleteAttempts -eq 2 -and
        -not (Test-Path -LiteralPath $readOnlyPath)) '只读文件仅在首次删除失败后回退清理'

    $restorePath = Join-Path $root 'restore-path'
    $restoreFile = Join-Path $restorePath 'nested\keep.txt'
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $restoreFile) -Force
    [IO.File]::WriteAllText($restoreFile, 'preserve this fixture')
    $restoreHolding = Join-Path $recycle ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
    $restoreFailed = $false
    try {
        Move-WorktreeToDeleteHolding -Path $restorePath -HoldingPath $restoreHolding -Delete {
            param([string]$Path)
            throw [IO.IOException]::new('Fixture sharing violation.')
        }
    } catch { $restoreFailed = $_.Exception.Message -match 'Fixture sharing violation' }
    Check ($restoreFailed -and (Test-Path -LiteralPath $restoreFile) -and
        [IO.File]::ReadAllText($restoreFile) -eq 'preserve this fixture' -and -not (Test-Path -LiteralPath $restoreHolding)) '删除开始前失败会恢复原目录并保留内容'

    $partialPath = Join-Path $root 'partial-delete'
    $null = New-Item -ItemType Directory -Path $partialPath
    [IO.File]::WriteAllText((Join-Path $partialPath 'disposable.txt'), 'disposable fixture')
    [IO.File]::WriteAllText((Join-Path $partialPath 'remaining.txt'), 'preserve remaining fixture')
    $partialHolding = Join-Path $recycle ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
    $partialFailed = $false
    try {
        Move-WorktreeToDeleteHolding -Path $partialPath -HoldingPath $partialHolding -Delete {
            param([string]$Path)
            [IO.File]::Delete((Join-Path $Path 'disposable.txt'))
            throw [IO.IOException]::new('Fixture partial deletion.')
        }
    } catch { $partialFailed = $_.Exception.Message -match 'Fixture partial deletion' }
    Check ($partialFailed -and (Test-Path -LiteralPath (Join-Path $partialPath 'remaining.txt')) -and
        [IO.File]::ReadAllText((Join-Path $partialPath 'remaining.txt')) -eq 'preserve remaining fixture' -and
        -not (Test-Path -LiteralPath (Join-Path $partialPath 'disposable.txt')) -and
        -not (Test-Path -LiteralPath $partialHolding)) '部分删除失败后原路径仅恢复剩余内容'

    $noopPath = Join-Path $root 'noop-delete'
    $null = New-Item -ItemType Directory -Path $noopPath
    [IO.File]::WriteAllText((Join-Path $noopPath 'keep.txt'), 'preserve no-op fixture')
    $noopHolding = Join-Path $recycle ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
    $noopFailed = $false
    try {
        Move-WorktreeToDeleteHolding -Path $noopPath -HoldingPath $noopHolding -Delete { param([string]$Path) }
    } catch { $noopFailed = $_.Exception.Message -match 'Deletion left the staging directory in place' }
    Check ($noopFailed -and (Test-Path -LiteralPath (Join-Path $noopPath 'keep.txt')) -and
        [IO.File]::ReadAllText((Join-Path $noopPath 'keep.txt')) -eq 'preserve no-op fixture' -and
        -not (Test-Path -LiteralPath $noopHolding)) '删除委托未清除目录时按失败恢复内容'

    $occupiedPath = Join-Path $root 'occupied-original'
    $null = New-Item -ItemType Directory -Path $occupiedPath
    [IO.File]::WriteAllText((Join-Path $occupiedPath 'keep.txt'), 'preserve held fixture')
    $occupiedHolding = Join-Path $recycle ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
    $occupiedFailed = $false
    try {
        try {
            Move-WorktreeToDeleteHolding -Path $occupiedPath -HoldingPath $occupiedHolding -Delete {
                param([string]$Path)
                $null = New-Item -ItemType Directory -Path $occupiedPath
                [IO.File]::WriteAllText((Join-Path $occupiedPath 'marker.txt'), 'preserve replacement fixture')
                throw [IO.IOException]::new('Fixture original path is occupied.')
            }
        } catch {
            $occupiedFailed = $_.Exception.Message.Contains($occupiedHolding)
        }
        Check ($occupiedFailed -and (Test-Path -LiteralPath (Join-Path $occupiedPath 'marker.txt')) -and
            [IO.File]::ReadAllText((Join-Path $occupiedPath 'marker.txt')) -eq 'preserve replacement fixture' -and
            (Test-Path -LiteralPath (Join-Path $occupiedHolding 'keep.txt')) -and
            [IO.File]::ReadAllText((Join-Path $occupiedHolding 'keep.txt')) -eq 'preserve held fixture') '原路径被占用时保留两侧内容并报告暂存路径'
    } finally {
        if (Test-Path -LiteralPath $occupiedHolding -PathType Container) {
            [IO.Directory]::Move($occupiedHolding, (Join-Path $root 'recovered-occupied-holding'))
        }
    }

    $junctionTarget = Join-Path $root 'junction-target'
    $junctionPath = Join-Path $root 'junction-staging'
    $null = New-Item -ItemType Directory -Path $junctionTarget
    [IO.File]::WriteAllText((Join-Path $junctionTarget 'keep.txt'), 'preserve junction target fixture')
    try {
        $null = New-Item -ItemType Junction -Path $junctionPath -Target $junctionTarget
        $junctionRefused = $false
        try { Assert-WorktreeRecycleDirectory -Path $junctionPath } catch {
            $junctionRefused = $_.Exception.Message -match 'reparse point'
        }
        Check ($junctionRefused -and
            [IO.File]::ReadAllText((Join-Path $junctionTarget 'keep.txt')) -eq 'preserve junction target fixture') '重解析暂存目录被拒绝且链接目标内容不变'
        $junctionChild = Join-Path $junctionPath 'staging'
        $refusedAncestor = $false
        try { Assert-WorktreeRecycleDirectory -Path $junctionChild } catch {
            $refusedAncestor = $_.Exception.Message -match 'reparse point'
        }
        Check ($refusedAncestor -and -not [IO.Directory]::Exists((Join-Path $junctionTarget 'staging'))) '暂存目录的上级为联接时先拒绝，不向链接目标写入'
        $refusedSource = $false
        try { Move-WorktreeToDeleteHolding -Path $junctionPath -Delete { throw 'Unexpected move.' } } catch {
            $refusedSource = $_.Exception.Message -match 'reparse point'
        }
        Check ($refusedSource -and [IO.File]::Exists((Join-Path $junctionPath 'keep.txt'))) '源目录是联接时拒绝暂存'
    } finally {
        if (Test-Path -LiteralPath $junctionPath) { [IO.Directory]::Delete($junctionPath) }
    }

    $wrongHolding = Join-Path $root ('$RZZTEST_' + [guid]::NewGuid().ToString('N'))
    $refusedHolding = $false
    try { Move-WorktreeToDeleteHolding -Path $restorePath -HoldingPath $wrongHolding -Delete { throw 'Unexpected move.' } }
    catch { $refusedHolding = $_.Exception.Message -match 'Invalid staging path' }
    Check ($refusedHolding -and [IO.File]::Exists($restoreFile) -and -not [IO.Directory]::Exists($wrongHolding)) '拒绝将任意目录当作回收站暂存位置'

    $observed = [pscustomobject]@{ Path = '' }
    try {
        Move-WorktreeToDeleteHolding -Path $restorePath -Delete {
            param([string]$Path)
            if ([IO.Directory]::Exists($restorePath) -or -not [IO.File]::Exists((Join-Path $Path 'nested\keep.txt'))) {
                throw 'Expected the entire directory to be moved first.'
            }
            $observed.Path = $Path
            throw 'Simulated failure after staging.'
        }
    } catch { if ($_.Exception.Message -notmatch 'Simulated failure after staging') { throw } }
    Check ([IO.Path]::GetDirectoryName($observed.Path) -eq $recycle -and
        [IO.Path]::GetFileName($observed.Path) -cmatch '^\$RZZDEL_[0-9a-f]{32}$' -and
        [IO.File]::Exists($restoreFile) -and -not [IO.Directory]::Exists($observed.Path)) '删除前原路径已移至本卷当前用户专属随机目录，失败原样移回'

    $blockedRecycle = Join-Path $root 'recycle-is-a-file'
    [IO.File]::WriteAllText($blockedRecycle, 'fixture')
    $refusedRecycle = $false
    try { Assert-WorktreeRecycleDirectory -Path $blockedRecycle } catch { $refusedRecycle = $true }
    Check ($refusedRecycle -and [IO.File]::ReadAllText($blockedRecycle) -eq 'fixture') '暂存目录不可用时拒绝操作并保留源数据'

    $unavailablePath = Join-Path $root 'unavailable-tree\tree'
    $unavailableFile = Join-Path $unavailablePath 'keep.txt'
    $null = New-Item -ItemType Directory -Path $unavailablePath -Force
    [IO.File]::WriteAllText($unavailableFile, 'preserve this fixture')
    $fixtureHolding = Join-Path $recycle ('$RZZFIX_' + [guid]::NewGuid().ToString('N'))
    $handle = [IO.File]::Open($unavailableFile, 'Open', 'Read', 'Read')
    $unavailableFailed = $false
    try {
        Move-WorktreeToDeleteHolding -Path $unavailablePath -HoldingPath $fixtureHolding -Delete { throw 'Unexpected move.' }
    } catch { $unavailableFailed = $_.Exception.GetBaseException() -is [IO.IOException] }
    finally { $handle.Dispose() }
    Check ($unavailableFailed -and -not [IO.Directory]::Exists($fixtureHolding) -and (Test-Path -LiteralPath $unavailableFile) -and
        [IO.File]::ReadAllText($unavailableFile) -eq 'preserve this fixture') '暂存失败时原工作树和文件均保留'
    $null = Move-WorktreeToDeleteHolding -Path $unavailablePath -HoldingPath $fixtureHolding
    Check (-not [IO.Directory]::Exists($fixtureHolding) -and -not [IO.Directory]::Exists($unavailablePath)) '占用释放后可使用夹具专属暂存名称重试'
} finally {
    Remove-TestRoot $root
}
Check ((Recycle-Count) -eq $recycleBefore -and
    @(Get-ChildItem -LiteralPath $recycle -Directory -Filter '$RZZ*' -ErrorAction Stop).Count -eq $holdingBefore) "全部夹具与自清理均未新增回收站条目（前 $recycleBefore，后 $(Recycle-Count)）"

Write-Output "remove-worktree 回归通过：$passed 项。"
