[CmdletBinding()]
param(
    [string[]]$Path
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path

if (-not $Path) {
    # Windows PowerShell 5.1 按 [Console]::OutputEncoding 解码原生命令输出，git 给的是 UTF-8 路径；
    # GBK（936）控制台会把中文文件名解坏，Resolve-Path 随即找不到文件。只在调用 git 期间按 UTF-8 读，
    # 之后还原：汇总仍按调用方控制台的编码输出，控制台代码页也不留改动。
    $previousEncoding = [Console]::OutputEncoding
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    try {
        $relative = @(& git -C $repo -c core.quotepath=false ls-files --cached --others --exclude-standard -- '*.ps1')
        if ($LASTEXITCODE -ne 0) { throw '无法枚举当前工作树的 PowerShell 脚本。' }
    } finally {
        [Console]::OutputEncoding = $previousEncoding
    }
    $Path = @($relative | Sort-Object -Unique | ForEach-Object { Join-Path $repo $_ })
}
if ($Path.Count -eq 0) { throw '没有可检查的 PowerShell 脚本。' }

$failures = [System.Collections.Generic.List[string]]::new()
$utf8 = [System.Text.UTF8Encoding]::new($false, $true)
foreach ($file in $Path) {
    $resolved = (Resolve-Path -LiteralPath $file).Path
    $bytes = [System.IO.File]::ReadAllBytes($resolved)
    if ($bytes.Length -lt 3 -or $bytes[0] -ne 0xEF -or $bytes[1] -ne 0xBB -or $bytes[2] -ne 0xBF) {
        $failures.Add("${resolved}：缺少 UTF-8 BOM。")
    }
    try {
        $text = $utf8.GetString($bytes).TrimStart([char]0xFEFF)
    } catch [System.Text.DecoderFallbackException] {
        $failures.Add("${resolved}：不是有效的 UTF-8。")
        continue
    }
    if ($text.Contains("`r")) { $failures.Add("${resolved}：含 CR 行尾，要求 LF。") }
    if (-not $text.EndsWith("`n")) { $failures.Add("${resolved}：缺少末尾换行。") }

    $tokens = $null
    $errors = $null
    $null = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
    foreach ($error in $errors) {
        $failures.Add("${resolved}:$($error.Extent.StartLineNumber)：$($error.Message)")
    }
}

if ($failures.Count -gt 0) {
    foreach ($failure in $failures) { Write-Output $failure }
    throw "PowerShell 检查失败：$($failures.Count) 个问题。"
}
Write-Output "PowerShell 检查通过：$($Path.Count) 个脚本，UTF-8 BOM、LF、末尾换行和语法均符合要求。"
