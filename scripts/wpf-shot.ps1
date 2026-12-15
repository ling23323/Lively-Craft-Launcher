param(
    [string]$Out = "wpf-home.png",
    [string]$Page = "",
    [string]$Sub = "",
    [string]$Dialog = "",
    [int]$WaitSeconds = 5,
    [string]$WindowTitle = "",
    [string]$Exe = "",
    [string]$DataDir = ""
)

$ErrorActionPreference = "Stop"

# 以脚本所在目录推导仓库根目录，避免硬编码绝对路径
$RepoRoot = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $RepoRoot "wpf\bin\Release\net10.0-windows\Lively Craft Launcher.exe" }
if (-not $DataDir) { $DataDir = Join-Path $RepoRoot ".wpfdata" }
if (-not (Test-Path $Exe)) { throw "找不到启动器：$Exe（请先构建 wpf/LivelyCraft.csproj）" }
$ShotsDir = Join-Path $RepoRoot "shots"
New-Item -ItemType Directory -Force -Path $ShotsDir | Out-Null

# 数据目录可能不存在：先创建目录（不按进程名强杀旧实例，避免误杀用户打开的启动器）
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null

$env:LCL_DATA_DIR = $DataDir
if ($Page) { $env:LCL_START_PAGE = $Page } else { Remove-Item Env:LCL_START_PAGE -ErrorAction SilentlyContinue }
if ($Sub) { $env:LCL_START_SUB = $Sub } else { Remove-Item Env:LCL_START_SUB -ErrorAction SilentlyContinue }
if ($Dialog) { $env:LCL_START_DIALOG = $Dialog } else { Remove-Item Env:LCL_START_DIALOG -ErrorAction SilentlyContinue }

$errFile = Join-Path $env:TEMP "wpf-shot.err"
$outFile = Join-Path $env:TEMP "wpf-shot.out"
Remove-Item $errFile -ErrorAction SilentlyContinue
Remove-Item $outFile -ErrorAction SilentlyContinue
# 输出重定向到文件，避免子进程继承控制台句柄导致调用方一直等待
# -PassThru 记录 PID：结束时只结束本脚本启动的进程
$proc = Start-Process -FilePath $Exe -RedirectStandardError $errFile -RedirectStandardOutput $outFile -PassThru
Start-Sleep -Seconds $WaitSeconds

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public class WpfCapture
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static IntPtr FindByTitle(string title)
    {
        IntPtr found = IntPtr.Zero;
        IntPtr substring = IntPtr.Zero;
        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            var sb = new StringBuilder(512);
            GetWindowText(hWnd, sb, sb.Capacity);
            if (sb.Length == 0) return true;
            var text = sb.ToString();
            // 精确标题优先：资源管理器窗口标题也包含「Lively Craft Launcher」，不能误截成它。
            if (string.Equals(text, title, StringComparison.OrdinalIgnoreCase))
            {
                found = hWnd;
                return false;
            }
            if (substring == IntPtr.Zero && text.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                substring = hWnd;
            }
            return true;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) found = substring;
        return found;
    }
}
'@ -ErrorAction SilentlyContinue

$handle = [IntPtr]::Zero
if ($WindowTitle) {
    # 对话框 / 第二个窗口按标题查找
    for ($i = 0; $i -lt 10 -and $handle -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 400
        $handle = [WpfCapture]::FindByTitle($WindowTitle)
    }
} else {
    # 进程可能同时有托盘等隐藏窗口，MainWindowHandle 不一定指向主窗口：优先按标题找。
    for ($i = 0; $i -lt 10 -and $handle -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 400
        $handle = [WpfCapture]::FindByTitle("Lively Craft Launcher")
    }
    if ($handle -eq [IntPtr]::Zero) {
        # 只认本脚本启动的 PID，避免把用户手动打开的窗口当成目标
        $proc = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue |
            Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if (-not $proc) {
            $err = if (Test-Path $errFile) { Get-Content $errFile -Raw -Encoding utf8 } else { "" }
            throw "窗口未启动。stderr: $err"
        }
        $handle = $proc.MainWindowHandle
    }
}

if ($handle -eq [IntPtr]::Zero) { throw "找不到目标窗口（$WindowTitle）" }

$rect = New-Object WpfCapture+RECT
[WpfCapture]::GetWindowRect($handle, [ref]$rect) | Out-Null
$dpi = [WpfCapture]::GetDpiForWindow($handle)
$scale = $dpi / 96.0
$w = [int](($rect.Right - $rect.Left) * $scale)
$h = [int](($rect.Bottom - $rect.Top) * $scale)
$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.ScaleTransform([float]$scale, [float]$scale)
$hdc = $g.GetHdc()
[WpfCapture]::PrintWindow($handle, $hdc, 2) | Out-Null
$g.ReleaseHdc($hdc)
$g.Dispose()

$shotsDir = $ShotsDir
$target = Join-Path $shotsDir $Out
$bmp.Save($target, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

# 截完就关闭本脚本启动的应用，避免残留进程影响下一张截图
if ($proc) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
# 等进程退出释放单实例互斥锁，避免连续截图时下一次启动被判定为重复实例
Start-Sleep -Milliseconds 400
Write-Output "saved $target (${w}x${h})"
