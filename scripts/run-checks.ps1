param(
    [string]$Configuration = "Release"
)

# 运行无第三方依赖的自检（NBT / 路径安全 / 下载源映射 / servers.dat / 外观映射）。
# 用法：powershell -ExecutionPolicy Bypass -File scripts\run-checks.ps1
$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path $PSScriptRoot -Parent
$Project = Join-Path $RepoRoot "tests\LivelyCraft.Checks\LivelyCraft.Checks.csproj"
if (-not (Test-Path $Project)) { throw "找不到自检项目：$Project" }

dotnet run --project $Project -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "自检失败（退出码 $LASTEXITCODE）" }
Write-Output "checks: PASS"
