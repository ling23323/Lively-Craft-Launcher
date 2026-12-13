using System.Diagnostics;
using System.IO;
using System.Text;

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
        var workingDirectory = Path.GetDirectoryName(exePath)!;
        // 参数逐项放进 ArgumentList，不再拼成一整条命令行：路径含空格 / 引号时也不会被拆错。
        var startArguments = new List<string>();
        if (exePath.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            var configured = AppServices.Store.Settings.JavaPath;
            fileName = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured) ? configured : "javaw";
            startArguments.Add("-jar");
            startArguments.Add(exePath);
            workingDirectory = Path.GetDirectoryName(exePath)!;
        }
        startArguments.AddRange(SplitArguments(arguments));

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? workingDirectory : workingDir,
        };
        foreach (var argument in startArguments) psi.ArgumentList.Add(argument);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Exited += (_, _) => Append("[隧道进程已退出]");
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                return false;
            }
        }
        catch
        {
            // 启动抛异常（例如找不到 javaw）时同样要释放 Process，避免句柄泄漏。
            process.Dispose();
            throw;
        }

        // 替换 _process 前先释放旧对象：旧进程可能早已退出，但 Process 句柄一直没释放。
        var previous = Interlocked.Exchange(ref _process, process);
        previous?.Dispose();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        Append($"[已启动] {Path.GetFileName(exePath)} {arguments}");
        return true;
    }

    public void Stop()
    {
        var process = Interlocked.Exchange(ref _process, null);
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                Append("[已停止]");
            }
        }
        catch
        {
            /* ignore */
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>
    /// 按空格拆分参数模板，保留引号内的内容（引号本身去掉），规则与 Windows 命令行一致：
    /// <c>-c "C:\my dir\frp.toml" --local_port 25565</c> → <c>-c</c> / <c>C:\my dir\frp.toml</c> / <c>--local_port</c> / <c>25565</c>。
    /// </summary>
    private static List<string> SplitArguments(string template)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(template)) return result;
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        foreach (var c in template)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            current.Append(c);
            hasToken = true;
        }
        if (hasToken) result.Add(current.ToString());
        return result;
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
