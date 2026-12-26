param(
    [string]$SourceWebUiDir = "D:\Los-TELA-WebUI",
    [string]$OutputDir = "F:\telas\artifacts\release"
)

$ErrorActionPreference = "Stop"

$stagingDir = Join-Path $OutputDir "staging"
$payloadZip = Join-Path $OutputDir "payload.zip"

Write-Host "==> 正在清理暂存目录: $stagingDir"
if (Test-Path $stagingDir) { Remove-Item $stagingDir -Recurse -Force }
New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

# 按 DISTRIBUTION.md 白名单复制，严格排除 data/ uploads/ outputs/ models/ tela_backup_* 等隐私与缓存目录
$itemsToCopy = @(
    "package.json",
    "README.md",
    "DESIGN.md",
    "AGENTS.md",
    "DISTRIBUTION.md",
    "server",
    "web",
    "bin\tela"
)

foreach ($item in $itemsToCopy) {
    $src = Join-Path $SourceWebUiDir $item
    if (!(Test-Path $src)) {
        Write-Warning "跳过不存在的路径: $src"
        continue
    }

    $dst = Join-Path $stagingDir $item
    $dstParent = Split-Path -Parent $dst
    if (!(Test-Path $dstParent)) { New-Item -ItemType Directory -Path $dstParent -Force | Out-Null }

    if ((Get-Item $src).PSIsContainer) {
        robocopy $src $dst /E /XJ /XD .git .cache logs tmp data uploads outputs models /XF *.log *.tmp | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy 复制失败: $src (exit $LASTEXITCODE)" }
    } else {
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
}

# 复制已发布的启动器与 CLI（若存在）
foreach ($bin in @(
    @{ Path = "F:\telas\artifacts\publish\launcher\TELAS.exe"; Name = "TELAS.exe" },
    @{ Path = "F:\telas\artifacts\publish\cli\telas-cli.exe"; Name = "telas-cli.exe" }
)) {
    if (Test-Path $bin.Path) {
        Copy-Item -LiteralPath $bin.Path -Destination (Join-Path $stagingDir $bin.Name) -Force
        Write-Host "已加入 $($bin.Name)"
    }
}

# 复制新手手册与本地智能体维护文档（放到 docs\，避免覆盖 WebUI 仓库根 AGENTS.md）
$docsDst = Join-Path $stagingDir "docs"
New-Item -ItemType Directory -Path $docsDst -Force | Out-Null
foreach ($doc in @("F:\telas\docs\AGENTS.md", "F:\telas\docs\USER_GUIDE.md")) {
    if (Test-Path $doc) {
        Copy-Item -LiteralPath $doc -Destination (Join-Path $docsDst (Split-Path -Leaf $doc)) -Force
    }
}

# 使用 .NET 8 ZipFile (telas-cli pack-zip) 打包 Zip64（无 2GB 限制，兼容安装器解压）
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Write-Host "==> 正在生成 $payloadZip ..."
$packCli = "F:\telas\src\TELAS.Cli\bin\Release\net8.0\telas-cli.exe"
if (!(Test-Path $packCli)) { $packCli = "F:\telas\artifacts\publish\cli\telas-cli.exe" }
& $packCli pack-zip $stagingDir $payloadZip
if ($LASTEXITCODE -ne 0) { throw "pack-zip 压缩失败 (exit $LASTEXITCODE)" }

Write-Host "==> 组包完成: $payloadZip" -ForegroundColor Green
