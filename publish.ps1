param(
    [string]$Runtime = "win-x64",
    [switch]$SelfContained,
    [string]$Output = ""
)

# 远程桌面中心（RdpManager）发布脚本
# 用法：
#   .\publish.ps1                      # 依赖本机 .NET 8 Desktop Runtime，输出到 dist\
#   .\publish.ps1 -SelfContained       # 自包含发布（无需预装 .NET，体积约 150MB+）
#   .\publish.ps1 -Output D:\release   # 指定输出目录

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\RdpManager.App\RdpManager.App.csproj"
if ([string]::IsNullOrWhiteSpace($Output)) { $Output = Join-Path $root "dist" }

$pubArgs = @(
    "publish", $proj,
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", $SelfContained.IsPresent.ToString().ToLowerInvariant(),
    "-o", $Output
)

# 定位 dotnet：优先 DOTNET_ROOT，其次 PATH
$dotnet = $null
if ($env:DOTNET_ROOT) {
    $candidate = Join-Path $env:DOTNET_ROOT "dotnet.exe"
    if (Test-Path $candidate) { $dotnet = $candidate }
}
if (-not $dotnet) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}
if (-not $dotnet) { throw "未找到 dotnet，请安装 .NET 8 SDK 或设置 DOTNET_ROOT 环境变量。" }

& $dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }
Write-Host ""
Write-Host "发布完成：$(Join-Path $Output 'RdpManager.exe')"
Write-Host "注意：Interop.MSTSCLib.dll 必须与 RdpManager.exe 位于同一目录。"
