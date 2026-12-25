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
        robocopy $src $dst /E /XD .git .cache logs tmp /XF *.log *.tmp | Out-Null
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

# 压缩为 payload.zip
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Write-Host "==> 正在生成 $payloadZip ..."
Compress-Archive -Path (Join-Path $stagingDir "*") -DestinationPath $payloadZip -CompressionLevel Optimal

Write-Host "==> 组包完成: $payloadZip" -ForegroundColor Green
