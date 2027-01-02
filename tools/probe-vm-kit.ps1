# 在普通权限进程内校验并封装本树验证件。客机只接收归一化相对路径和文件摘要。
function Assert-ProbeVmTarget([string]$Root, [string]$Target) {
    $expected = Split-Path -Parent $PSScriptRoot
    $path = [IO.Path]::GetFullPath($Target)
    if ([IO.Path]::GetFullPath($Root) -ne $expected -or $path -notmatch '^[a-z]:\\' -or
        -not $path.StartsWith("$expected\artifacts\", [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($path) -ine 'Momoka.exe' -or $path.Substring(2).Contains(':') -or
        [IO.DriveInfo]::new($path.Substring(0, 3)).DriveType -ne 'Fixed') {
        throw '虚拟机探针只接受本工作树 artifacts 下的 Momoka.exe。'
    }
    . (Join-Path $PSScriptRoot 'regression-output.ps1')
    $directory = [IO.Path]::GetDirectoryName($path)
    Assert-RegressionDirectory $directory
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "带探针验证件不存在：$path；请先运行 tools/publish.ps1 -WithProbes。"
    }
    # 先保护门禁创建运行计划时读取的文件。封包时再检查整个目录。
    foreach ($item in @(Get-ChildItem -LiteralPath $directory -Force -Filter 'Momoka.*')) {
        if ($item.Extension -in '.exe', '.dll' -and ($item.PSIsContainer -or $item.LinkType -or
            ($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw '验证件的程序和程序集必须是本树的普通文件。'
        }
    }
}

function Add-ProbeVmFixtures([string]$Root, [string[]]$Sections) {
    $paths = @()
    if ('calendar' -in $Sections -or 'moviepilot-subscription-detail' -in $Sections) {
        $paths += 'journey', 'orbit', 'orbit-poster', 'poster', 'still-1', 'still-2', 'still-3' |
            ForEach-Object { "tests/fixtures/mp-$_.jpg" }
    }
    if ('library' -in $Sections) { $paths += 'tests/fixtures/store-trailer.mp4' }
    if (-not $paths.Count) { return }
    # 额外夹具与发布根分开。只发送 HEAD 中同名同字节的匿名样本，不接受本地替换或未跟踪文件。
    foreach ($name in $paths) { Open-KitFile (Get-ChildPath $Root $name) $name }
    $tracked = @(& git -C $Root ls-tree HEAD -- @paths)
    if ($LASTEXITCODE -ne 0 -or $tracked.Count -ne $paths.Count) { throw '缺少已提交的匿名探针夹具。' }
    $hashes = @(& git -C $Root hash-object --no-filters -- @paths)
    if ($LASTEXITCODE -ne 0 -or $hashes.Count -ne $paths.Count) { throw '无法读取匿名探针夹具。' }
    for ($i = 0; $i -lt $paths.Count; $i++) {
        if ("100644 blob $($hashes[$i])`t$($paths[$i])" -cnotin $tracked) {
            throw '匿名探针夹具与当前提交不一致，已停止传输。'
        }
    }
}

function New-ProbeVmKit([string]$Root, [string]$Target, [string]$BuildHash, [string]$Destination, [string[]]$Sections) {
    $ErrorActionPreference = 'Stop'
    Assert-ProbeVmTarget $Root $Target
    . (Join-Path $PSScriptRoot 'regression-output.ps1')
    . (Join-Path $PSScriptRoot 'mpv-payload-common.ps1')
    $Destination = [IO.Path]::GetFullPath($Destination)
    if ($Destination -notmatch '^[a-z]:\\' -or [IO.DriveInfo]::new($Destination.Substring(0, 3)).DriveType -ne 'Fixed') {
        throw '需要本机临时目录。'
    }
    Assert-RegressionDirectory $Destination
    if (@(Get-ChildItem -LiteralPath $Destination -Force).Count) { throw '虚拟机任务目录必须为空。' }
    $publish = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Target))
    $zipPath = Join-Path $Destination 'kit.zip'
    $manifest = Join-Path $Destination 'files.json'
    $streams = [ordered]@{}
    function Open-KitFile([string]$Path, [string]$Name) {
        $file = Get-Item -LiteralPath $Path -Force
        if ($file.PSIsContainer -or $file.LinkType -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw '验证包不接受链接。'
        }
        $streams.Add($Name, [IO.File]::OpenRead($Path))
    }

    # 与发布和候选切换串行。保留只读句柄直到封包完毕，防止核验后的文件被替换。
    $lock = Enter-PublishLock $Root
    try {
        $project = [xml]([IO.File]::ReadAllText((Get-ChildPath $Root 'src/Momoka.Shell/Momoka.Shell.csproj')))
        $tfm = $project.SelectSingleNode('/Project/PropertyGroup/TargetFramework').InnerText
        $output = Get-ChildPath $Root "src/Momoka.Shell/bin/x64/Release/$tfm/win-x64"
        foreach ($file in Get-PlainFiles $publish -Recurse) {
            $relative = $file.FullName.Substring($publish.Length + 1).Replace('\','/')
            Assert-RelativePath $relative
            Open-KitFile $file.FullName "artifacts/probe-publish/win-x64/$relative"
            # 验证脚本核对全部可执行文件、mpv 和着色器。额外的资源仅接受对应 Release 输出中的已知类型。
            if ($file.Extension -in '.dll','.exe' -or $relative -match '^(mpv-ui/|shaders/.+\.(glsl|hook|txt)$|LICENSE$|[^/]+\.txt$|THIRD-PARTY-NOTICES\.md$)') {
                continue
            }
            if ($relative -notmatch '^(Momoka\.(deps\.json|runtimeconfig\.json|pri)|app-icon\.png|Assets/bangumi\.png|Microsoft\.[^/]+\.(pri|winmd)|Microsoft\.UI\.Xaml/Assets/(map\.html|NoiseAsset_256x256_PNG\.png)|[a-z-]+/Microsoft\.UI\.Xaml(\.Phone)?\.dll\.mui|fonts/[^/]+\.(otf|ttf|ttc))$') {
                throw '验证件包含发布范围外的文件，已停止传输。'
            }
            $source = Get-ChildPath $output $relative
            if ((Get-FileHash -LiteralPath $source).Hash -cne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw '验证件资源与本树 Release 输出不一致。'
            }
        }
        if ($BuildHash -cne (Get-ProbeBuild $Target).Hash) { throw '验证件已改变，请重新发起探针。' }
        Add-ProbeVmFixtures $Root $Sections
        # 与 publish.ps1 相同的验证入口。原验证器依赖非严格模式读取可选的 NuGet 字段。
        & {
            Set-StrictMode -Off
            $contained = Test-Path -LiteralPath (Join-Path $publish 'hostfxr.dll') -PathType Leaf
            $null = & (Join-Path $PSScriptRoot 'verify-publish.ps1') -PublishRoot $publish -RepositoryRoot $Root -SelfContained:$contained -WithProbes
        }
        foreach ($part in 'gate','queue','plan','evidence','dual-screen','dispatch','order','vm','vm-guest') {
            $name = "tools/probe-$part.ps1"
            Open-KitFile (Get-ChildPath $Root $name) $name
        }
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $rows = foreach ($name in $streams.Keys) {
                $stream = $streams[$name]
                $hash = (Get-FileHash -InputStream $stream).Hash
                $stream.Position = 0
                $data = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Fastest).Open()
                try { $stream.CopyTo($data) } finally { $data.Dispose() }
                [pscustomobject]@{ path = $name.Replace('/','\'); hash = $hash }
            }
        } finally { $zip.Dispose() }
        $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $rows -Compress))
        $list = [IO.File]::Open($manifest, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $list.Write($bytes, 0, $bytes.Length) } finally { $list.Dispose() }
        [pscustomobject]@{
            Archive = $zipPath; ArchiveHash = (Get-FileHash -LiteralPath $zipPath).Hash
            Manifest = $manifest; ManifestHash = (Get-FileHash -LiteralPath $manifest).Hash
            BuildHash = $BuildHash; Count = $rows.Count
        }
    } finally {
        foreach ($stream in $streams.Values) { $stream.Dispose() }
        $lock.ReleaseMutex()
        $lock.Dispose()
    }
}
