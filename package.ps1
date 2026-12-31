param(
    [string]$Runtime = "win-x64",
    [string]$OutputDir = "",
    [string]$InnoSetupDir = "",
    [switch]$SkipPublish
)

# 远程桌面中心（RdpManager）封装脚本：便携版 exe + setup 安装版
# 版本号统一取自 src\RdpManager.App\RdpManager.App.csproj 的 <Version>。
# 用法：
#   .\package.ps1                 # 生成 RdpManager-v<版本>-portable.exe 与 RdpManager-v<版本>-setup.exe 到 releases\v<版本>\
#   .\package.ps1 -SkipPublish    # 复用 .tmp\publish-portable 中已生成的便携版 exe，仅重新编译安装包
#   .\package.ps1 -OutputDir D:\release
# 依赖：.NET 8 SDK（或设置 DOTNET_ROOT）、Inno Setup 7 的 ISCC.exe
#       （默认查找 .tmp\tools\InnoSetup7、INNO_SETUP_HOME、PATH 及默认安装目录）。

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\RdpManager.App\RdpManager.App.csproj"
$iss = Join-Path $root "packaging\installer.iss"
$icon = Join-Path $root "src\RdpManager.App\Assets\app.ico"
$portableDir = Join-Path $root ".tmp\publish-portable"
$portableExe = Join-Path $portableDir "RdpManager.exe"

# 读取版本号（与 csproj / Git 标签统一）
$projText = Get-Content -LiteralPath $proj -Raw -Encoding UTF8
$versionMatch = [regex]::Match($projText, '<Version>\s*([^<]+?)\s*</Version>')
if (-not $versionMatch.Success) { throw "无法从 $proj 读取 <Version>。" }
$version = $versionMatch.Groups[1].Value

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root ("releases\v" + $version)
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
if (-not (Test-Path -LiteralPath $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

Write-Host "RdpManager 封装版本：$version"

# 1. 自包含单文件发布（便携版）
if (-not $SkipPublish) {
    $dotnet = $null
    if ($env:DOTNET_ROOT) {
        $candidate = Join-Path $env:DOTNET_ROOT "dotnet.exe"
        if (Test-Path -LiteralPath $candidate) { $dotnet = $candidate }
    }
    if (-not $dotnet) {
        $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
        if ($cmd) { $dotnet = $cmd.Source }
    }
    if (-not $dotnet) { throw "未找到 dotnet，请安装 .NET 8 SDK 或设置 DOTNET_ROOT 环境变量。" }

    if (Test-Path -LiteralPath $portableDir) {
        Remove-Item -LiteralPath $portableDir -Recurse -Force
    }
    Write-Host "[1/3] 发布自包含单文件便携版..."
    & $dotnet publish $proj -c Release -r $Runtime --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $portableDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }
}
if (-not (Test-Path -LiteralPath $portableExe)) {
    throw "未找到便携版 exe：$portableExe（请去掉 -SkipPublish 重新发布）"
}
$extra = Get-ChildItem -LiteralPath $portableDir -Force | Where-Object { $_.Name -ne "RdpManager.exe" }
if ($extra) {
    throw "便携版发布目录应为单个 exe，但发现额外文件：$((($extra | ForEach-Object Name) -join ', '))"
}

# 2. 查找 Inno Setup 编译器
$iscc = $null
$candidates = @()
if ($InnoSetupDir) { $candidates += (Join-Path $InnoSetupDir "ISCC.exe") }
$candidates += (Join-Path $root ".tmp\tools\InnoSetup7\ISCC.exe")
if ($env:INNO_SETUP_HOME) { $candidates += (Join-Path $env:INNO_SETUP_HOME "ISCC.exe") }
$cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($cmd) { $candidates += $cmd.Source }
if (${env:ProgramFiles(x86)}) {
    $candidates += (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe")
    $candidates += (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe")
}
if ($env:ProgramFiles) { $candidates += (Join-Path $env:ProgramFiles "Inno Setup 7\ISCC.exe") }
foreach ($candidate in $candidates) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) { $iscc = $candidate; break }
}
if (-not $iscc) {
    throw "未找到 Inno Setup 的 ISCC.exe。请安装 Inno Setup 7（https://jrsoftware.org/isdl.php），或通过 -InnoSetupDir 指定目录。"
}

# 3. 编译 setup 安装版
Write-Host "[2/3] 编译 setup 安装版..."
& $iscc "/DAppVersion=$version" "/DSourceExe=$portableExe" "/DOutputDir=$OutputDir" "/DIconFile=$icon" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败，退出码 $LASTEXITCODE" }

$setupExe = Join-Path $OutputDir ("RdpManager-v" + $version + "-setup.exe")
$portableOut = Join-Path $OutputDir ("RdpManager-v" + $version + "-portable.exe")
if (-not (Test-Path -LiteralPath $setupExe)) { throw "未生成安装包：$setupExe" }

# 4. 归档便携版与校验和
Write-Host "[3/3] 归档便携版并更新校验和..."
Copy-Item -LiteralPath $portableExe -Destination $portableOut -Force

$artifacts = Get-ChildItem -LiteralPath $OutputDir -File |
    Where-Object { $_.Name -like ("RdpManager-v" + $version + "-*") } |
    Sort-Object Name
$lines = foreach ($file in $artifacts) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($file.Name)"
}
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines((Join-Path $OutputDir "SHA256SUMS.txt"), $lines, $utf8NoBom)

Write-Host ""
Write-Host "封装完成（版本 $version）："
Write-Host "  便携版：$portableOut"
Write-Host "  安装版：$setupExe"
Write-Host "  校验和：$(Join-Path $OutputDir 'SHA256SUMS.txt')"
