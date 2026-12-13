using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using LivelyCraft.Models;
using Microsoft.Win32;

namespace LivelyCraft.Services;

public sealed class JavaService
{
    /// <summary>检测结果快照（null 表示还没检测过）；volatile 保证 UI 线程能安全读到后台写入的结果。</summary>
    private volatile List<JavaRuntime>? _cache;

    /// <summary>串行化探测：首次检测要扫目录并启动 java.exe，避免 UI 线程与后台任务同时扫两遍。</summary>
    private readonly object _detectLock = new();

    /// <summary>已缓存的检测结果（不触发任何磁盘 / 进程操作，供 UI 属性 getter 使用）。</summary>
    public IReadOnlyList<JavaRuntime>? Cached => _cache;

    public IReadOnlyList<JavaRuntime> Detect(bool force = false)
    {
        var cached = _cache;
        if (cached is not null && !force) return cached;

        lock (_detectLock)
        {
            if (_cache is not null && !force) return _cache;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<JavaRuntime>();

            foreach (var exe in Candidates())
            {
                if (!File.Exists(exe)) continue;
                if (!seen.Add(exe)) continue;
                var runtime = Inspect(exe);
                if (runtime is not null) list.Add(runtime);
            }

            list.Sort((a, b) => b.Major.CompareTo(a.Major));
            _cache = list;
            return list;
        }
    }

    /// <summary>
    /// 后台线程版本的检测：界面加载 Java 信息时用它，避免同步扫盘 + 启动 java.exe 卡住 UI 线程。
    /// </summary>
    public Task<IReadOnlyList<JavaRuntime>> DetectAsync(bool force = false, CancellationToken ct = default)
        => Task.Run(() => Detect(force), ct);

    public JavaRuntime? Prefer(int required, string? preferredPath = null)
    {
        var all = Detect();
        if (!string.IsNullOrWhiteSpace(preferredPath))
        {
            var found = all.FirstOrDefault(j => string.Equals(j.Path, preferredPath, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }
        return all.FirstOrDefault(j => j.Major == required)
            ?? all.Where(j => j.Major >= required).OrderBy(j => j.Major).FirstOrDefault()
            ?? all.FirstOrDefault();
    }

    /// <summary>识别用户手动选择的 java.exe（导入本地 Java 时使用）。</summary>
    public JavaRuntime? InspectExe(string javaExe)
    {
        if (string.IsNullOrWhiteSpace(javaExe) || !File.Exists(javaExe)) return null;
        return Inspect(javaExe);
    }

    public static int RequiredMajor(string versionId, int? javaMajor = null)
    {
        if (javaMajor is > 0) return javaMajor.Value;
        // 远古 Alpha / Beta（a1.2.6、b1.7.3 等）只支持 Java 8，不能被当成新版判成 21。
        if (Regex.IsMatch(versionId.Trim(), @"^[ab]\d", RegexOptions.IgnoreCase)) return 8;
        var match = Regex.Match(versionId, @"^1\.(\d+)(?:\.(\d+))?");
        if (!match.Success) return 21;
        var minor = int.Parse(match.Groups[1].Value);
        var patch = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        if (minor >= 21) return 21;
        if (minor == 20) return patch >= 5 ? 21 : 17;
        if (minor >= 18) return 17;
        if (minor == 17) return 16;
        return 8;
    }

    private static IEnumerable<string> Candidates()
    {
        var result = new List<string>();
        var roots = new List<string>();
        foreach (var programFiles in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
        {
            if (string.IsNullOrEmpty(programFiles)) continue;
            foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto", "Semeru", "GraalVM", "JetBrains" })
            {
                roots.Add(Path.Combine(programFiles, vendor));
            }
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        roots.Add(Path.Combine(local, "Programs", "Eclipse Adoptium"));
        // 启动器自己下载安装的 Java（JavaInstaller 解压到 <数据根>/java/<release_name>）。
        roots.Add(Path.Combine(Paths.Root, "java"));
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".jdks"));
        roots.Add(@"D:\Java");
        roots.Add(@"C:\Java");

        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    result.Add(Path.Combine(dir, "bin", "java.exe"));
                    result.Add(Path.Combine(dir, "Contents", "Home", "bin", "java.exe"));
                }
                var direct = Path.Combine(root, "bin", "java.exe");
                if (File.Exists(direct)) result.Add(direct);
            }
            catch
            {
                /* ignore */
            }
        }

        foreach (var keyPath in new[] { @"SOFTWARE\JavaSoft\JDK", @"SOFTWARE\JavaSoft\JRE", @"SOFTWARE\WOW6432Node\JavaSoft\JDK", @"SOFTWARE\WOW6432Node\JavaSoft\JRE" })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(keyPath);
                if (key is null) continue;
                foreach (var name in key.GetSubKeyNames())
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub?.GetValue("JavaHome") is string home && !string.IsNullOrWhiteSpace(home))
                    {
                        result.Add(Path.Combine(home, "bin", "java.exe"));
                    }
                }
            }
            catch
            {
                /* ignore */
            }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length > 0 && (dir.Contains("java", StringComparison.OrdinalIgnoreCase) || dir.Contains("jdk", StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(Path.Combine(dir, "java.exe"));
            }
        }

        return result;
    }

    /// <summary>读取 java.exe 对应的 JDK 信息；JavaInstaller 安装完成后复用同一套解析。</summary>
    internal static JavaRuntime? Inspect(string javaExe)
    {
        var home = Path.GetDirectoryName(Path.GetDirectoryName(javaExe)) ?? "";
        var releaseFile = Path.Combine(home, "release");
        string? version = null;
        if (File.Exists(releaseFile))
        {
            var text = File.ReadAllText(releaseFile);
            var m = Regex.Match(text, "JAVA_VERSION=\"?([\\d._]+)\"?");
            if (m.Success)
            {
                version = m.Groups[1].Value;
                return new JavaRuntime
                {
                    Path = javaExe,
                    Version = version,
                    Major = MajorOf(version),
                    Vendor = VendorOf(javaExe, text),
                    Supported = MajorOf(version) >= 8,
                };
            }
        }

        try
        {
            var psi = new ProcessStartInfo(javaExe, "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return null;

            // 先异步收输出再等待：旧实现先 ReadToEnd 再 WaitForExit，超时对读取无效，
            // 遇到卡死的 java.exe 会把 UI 线程永久挂住；这里超时后强制结束进程树。
            var output = new System.Text.StringBuilder();
            var outputLock = new object();
            void Append(string? line)
            {
                if (line is null) return;
                lock (outputLock)
                {
                    if (output.Length < 32 * 1024) output.AppendLine(line);
                }
            }
            proc.OutputDataReceived += (_, e) => Append(e.Data);
            proc.ErrorDataReceived += (_, e) => Append(e.Data);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            if (!proc.WaitForExit(4000))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    /* 进程可能已自行退出 */
                }
                AppServices.Log($"读取 Java 版本超时，已结束进程：{javaExe}");
                return null;
            }
            proc.WaitForExit(); // 确保异步输出读取器把剩余行交付

            string text;
            lock (outputLock) text = output.ToString();
            var m = Regex.Match(text, "version \"([^\"]+)\"");
            if (!m.Success) return null;
            version = m.Groups[1].Value;
            return new JavaRuntime
            {
                Path = javaExe,
                Version = version,
                Major = MajorOf(version),
                Vendor = VendorOf(javaExe, text),
                Supported = MajorOf(version) >= 8,
            };
        }
        catch
        {
            return null;
        }
    }

    private static int MajorOf(string version)
    {
        if (version.StartsWith("1.8")) return 8;
        var head = version.Split('.', '_', '-')[0];
        return int.TryParse(head, out var major) ? major : 0;
    }

    private static string VendorOf(string path, string text)
    {
        if (text.Contains("Temurin", StringComparison.OrdinalIgnoreCase) || path.Contains("Adoptium", StringComparison.OrdinalIgnoreCase)) return "Eclipse Adoptium";
        if (text.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return "Microsoft";
        if (path.Contains("Zulu", StringComparison.OrdinalIgnoreCase)) return "Azul Zulu";
        if (path.Contains("Corretto", StringComparison.OrdinalIgnoreCase)) return "Amazon Corretto";
        if (text.Contains("Semeru", StringComparison.OrdinalIgnoreCase)) return "IBM Semeru";
        if (path.Contains("Liberica", StringComparison.OrdinalIgnoreCase) || path.Contains("BellSoft", StringComparison.OrdinalIgnoreCase)) return "BellSoft";
        if (path.Contains("GraalVM", StringComparison.OrdinalIgnoreCase)) return "GraalVM";
        if (path.Contains("Oracle", StringComparison.OrdinalIgnoreCase)) return "Oracle";
        return "OpenJDK";
    }
}
