using System.Diagnostics;
using System.IO;

namespace LivelyCraft.Services;

/// <summary>公网联机隧道接入层：调用用户配置的 FRP / VoxLink / 陶瓦 可执行文件。
/// 启动器不内置这些第三方程序，只负责拼参数、启动与转发日志。</summary>
public sealed class TunnelService
{
    private Process? _process;
    private readonly List<string> _lines = new();

    public bool IsRunning => _process is { HasExited: false };
    public IReadOnlyList<string> Lines
    {
        get { lock (_lines) return _lines.ToList(); }
    }

    public event Action<string>? LogReceived;

    /// <summary>可用预设：名称 → 参数模板（{port} 本地端口，{address} 服务器地址，{code} 房间码）。
    /// 参数里不要再写程序名：<see cref="ProcessStartInfo.FileName"/> 已经是可执行文件本身。</summary>
    public static readonly (string Key, string Name, string Template)[] Presets =
    {
        ("frp", "FRP", "-c \"{address}\" --local_port {port}"),
        ("voxlink", "VoxLink", "\"{address}\" --port {port} --room {code}"),
        ("terracotta", "陶瓦", ""),
    };

    public bool Start(string exePath, string arguments, string workingDir = "")
    {
        if (IsRunning) return false;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            throw new FileNotFoundException("找不到隧道程序，请先选择可执行文件。" + exePath);
        }

        var fileName = exePath;
        var startArgs = arguments;
        var workingDirectory = Path.GetDirectoryName(exePath)!;
        if (exePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            var configured = AppServices.Store.Settings.JavaPath;
            fileName = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured) ? configured : "javaw";
            startArgs = $"-jar \"{exePath}\" {arguments}";
            workingDirectory = Path.GetDirectoryName(exePath)!;
        }

        var psi = new ProcessStartInfo(fileName, startArgs)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? workingDirectory : workingDir,
        };
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Exited += (_, _) => Append("[隧道进程已退出]");
        if (!process.Start()) return false;
        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Append($"[已启动] {Path.GetFileName(exePath)} {arguments}");
        return true;
    }

    public void Stop()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
                Append("[已停止]");
            }
        }
        catch
        {
            /* ignore */
        }
    }

    private void Append(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_lines)
        {
            _lines.Add(line);
            if (_lines.Count > 200) _lines.RemoveAt(0);
        }
        LogReceived?.Invoke(line);
    }
}
