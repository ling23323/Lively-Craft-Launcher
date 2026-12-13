param(
    [string]$Exe = "",
    [string]$DataDir = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $RepoRoot "wpf\bin\Release\net10.0-windows\LivelyCraftLauncher.exe" }
if (-not $DataDir) { $DataDir = Join-Path $RepoRoot ".verifydata" }
if (-not (Test-Path $Exe)) { throw "launcher executable not found: $Exe" }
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
# 只结束本脚本启动的进程：不按进程名强杀，避免误杀用户手动打开的启动器
foreach ($item in $pages) {
    $env:LCL_DATA_DIR = $DataDir
    $env:LCL_START_PAGE = $item.Page
    if ($item.Sub) { $env:LCL_START_SUB = $item.Sub } else { Remove-Item Env:LCL_START_SUB -ErrorAction SilentlyContinue }
    $errFile = Join-Path $env:TEMP ("verify-" + $item.Page + "-" + $item.Sub + ".err")
    Remove-Item $errFile -ErrorAction SilentlyContinue
    # -PassThru 记录 PID：结束时只结束本次启动的进程
    $launcher = Start-Process -FilePath $Exe -RedirectStandardError $errFile -PassThru
    Start-Sleep -Seconds 5
    $proc = Get-Process -Id $launcher.Id -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    $errText = if (Test-Path $errFile) { (Get-Content $errFile -Raw -Encoding utf8) } else { "" }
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
    Stop-Process -Id $launcher.Id -Force -ErrorAction SilentlyContinue
    # 等进程退出释放单实例互斥锁，避免下一轮新进程被判定为重复实例直接退出
    Start-Sleep -Milliseconds 400
}
$results | Format-Table -AutoSize
$fail = $results | Where-Object { $_.Window -ne "OK" -or $_.Errors -ne 0 }
Write-Output ("pages: {0}, failed: {1}" -f $results.Count, $fail.Count)
