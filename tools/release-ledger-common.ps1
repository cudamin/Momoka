# 发布打包入口共用：先确认本版交付记录逐条销账，再允许切换或打开发行包。
function Assert-ReleaseLedger {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Repo
    )

    $checker = Join-Path $PSScriptRoot 'check-release-ledger.py'
    if (-not (Test-Path -LiteralPath $checker -PathType Leaf)) {
        throw "找不到发布台账检查器：$checker"
    }
    $python = Get-Command py -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $python) {
        throw '找不到 py 启动器；发布台账检查需要仓库固定的 Python 运行环境。'
    }
    $global:LASTEXITCODE = 0
    & $python.Source $checker --repo $Repo
    if ($LASTEXITCODE -ne 0) {
        throw '发布台账销账检查未通过；先补齐本版每条批次的销账状态，再切换候选件或打开发行包。'
    }
}
