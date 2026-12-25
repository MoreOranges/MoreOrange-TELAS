param(
    [string]$SourceWebUiDir = "D:\Los-TELA-WebUI",
    [string]$OutRoot = "F:\telas\artifacts"
)

$ErrorActionPreference = "Stop"

$publishRoot = Join-Path $OutRoot "publish"
$releaseDir = Join-Path $OutRoot "release"
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (!(Test-Path $dotnet)) { $dotnet = "dotnet" }

$projects = @(
    @{ Proj = "F:\telas\src\TELAS.Setup\TELAS.Setup.csproj"; Out = (Join-Path $publishRoot "setup"); Name = "TELAS-Setup" },
    @{ Proj = "F:\telas\src\TELAS.Launcher\TELAS.Launcher.csproj"; Out = (Join-Path $publishRoot "launcher"); Name = "TELAS" },
    @{ Proj = "F:\telas\src\TELAS.Cli\TELAS.Cli.csproj"; Out = (Join-Path $publishRoot "cli"); Name = "telas-cli" }
)

foreach ($p in $projects) {
    Write-Host "==> 正在发布自包含单文件: $($p.Name) (win-x64) ..."
    & $dotnet publish $p.Proj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -o $p.Out -m:1 --disable-build-servers
    if ($LASTEXITCODE -ne 0) {
        throw "发布失败: $($p.Name) (exit $LASTEXITCODE)"
    }
}

# 复制安装程序到发布目录
Copy-Item -LiteralPath (Join-Path $publishRoot "setup\TELAS-Setup.exe") -Destination (Join-Path $releaseDir "TELAS-Setup.exe") -Force

# 复制使用手册
foreach ($doc in @("F:\telas\docs\USER_GUIDE.md", "F:\telas\docs\AGENTS.md")) {
    if (Test-Path $doc) {
        Copy-Item -LiteralPath $doc -Destination (Join-Path $releaseDir (Split-Path -Leaf $doc)) -Force
    }
}

# 组装干净的 payload.zip
& "F:\telas\build\stage-payload.ps1" -SourceWebUiDir $SourceWebUiDir -OutputDir $releaseDir

Write-Host ""
Write-Host "==> 发布目录已生成: $releaseDir" -ForegroundColor Green
Get-ChildItem $releaseDir -File | Select-Object Name, @{ N = "Size(MB)"; E = { [Math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize
