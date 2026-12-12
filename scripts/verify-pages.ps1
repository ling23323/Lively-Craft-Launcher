param(
    [string]$Exe = "",
    [string]$DataDir = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $RepoRoot "wpf\bin\Release\net10.0-windows\LivelyCraftLauncher.exe" }
if (-not $DataDir) { $DataDir = Join-Path $RepoRoot ".verifydata" }
if (-not (Test-Path $Exe)) { throw "找不到启动器：$Exe（请先构建 wpf/LivelyCraft.csproj）" }
$pages = @(
    @{ Page = "home"; Sub = "" },
    @{ Page = "instances"; Sub = "" },
    @{ Page = "instance-settings"; Sub = "" },
    @{ Page = "download"; Sub = "modpack" },
    @{ Page = "download"; Sub = "shader" },
    @{ Page = "instances"; Sub = "favorite" },
    @{ Page = "download"; Sub = "vanilla" },
    @{ Page = "download-tasks"; Sub = "" },
    @{ Page = "download"; Sub = "mod" },
    @{ Page = "download"; Sub = "modpack" },
    @{ Page = "download"; Sub = "resourcepack" },
    @{ Page = "download"; Sub = "shader" },
    @{ Page = "download"; Sub = "datapack" },
    @{ Page = "games"; Sub = "saves" },
    @{ Page = "games"; Sub = "join" },
    @{ Page = "games"; Sub = "multi" },
    @{ Page = "games"; Sub = "server" },
    @{ Page = "games"; Sub = "servers" },
    @{ Page = "games"; Sub = "screenshots" },
    @{ Page = "accounts"; Sub = "" },
    @{ Page = "skin"; Sub = "" },
    @{ Page = "settings"; Sub = "launch" },
    @{ Page = "settings"; Sub = "config" },
    @{ Page = "settings"; Sub = "download" },
    @{ Page = "settings"; Sub = "community" },
    @{ Page = "settings"; Sub = "appearance" },
    @{ Page = "settings"; Sub = "account" },
    @{ Page = "settings"; Sub = "join" },
    @{ Page = "settings"; Sub = "tools" },
    @{ Page = "settings"; Sub = "cleanup" },
    @{ Page = "settings"; Sub = "help" },
    @{ Page = "settings"; Sub = "data" },
    @{ Page = "settings"; Sub = "about" }
)

New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
$results = @()
foreach ($item in $pages) {
    Get-Process -Name 'LivelyCraftLauncher' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 300
    $env:LCL_DATA_DIR = $DataDir
    $env:LCL_START_PAGE = $item.Page
    if ($item.Sub) { $env:LCL_START_SUB = $item.Sub } else { Remove-Item Env:LCL_START_SUB -ErrorAction SilentlyContinue }
    $errFile = Join-Path $env:TEMP ("verify-" + $item.Page + "-" + $item.Sub + ".err")
    Remove-Item $errFile -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe -RedirectStandardError $errFile | Out-Null
    Start-Sleep -Seconds 5
    $proc = Get-Process -Name 'LivelyCraftLauncher' -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    $errText = if (Test-Path $errFile) { (Get-Content $errFile -Raw) } else { "" }
    $ok = [bool]$proc
    $results += [pscustomobject]@{
        Page = $item.Page
        Sub = if ($item.Sub) { $item.Sub } else { "-" }
        Window = if ($ok) { "OK" } else { "MISSING" }
        Errors = if ([string]::IsNullOrWhiteSpace($errText)) { 0 } else { 1 }
    }
    if (-not $ok -or -not [string]::IsNullOrWhiteSpace($errText)) {
        Write-Output "--- $($item.Page)/$($item.Sub) ---"
        Write-Output $errText.Substring(0, [Math]::Min(600, $errText.Length))
    }
    Get-Process -Name 'LivelyCraftLauncher' -ErrorAction SilentlyContinue | Stop-Process -Force
}
$results | Format-Table -AutoSize
$fail = $results | Where-Object { $_.Window -ne "OK" -or $_.Errors -ne 0 }
Write-Output ("pages: {0}, failed: {1}" -f $results.Count, $fail.Count)
