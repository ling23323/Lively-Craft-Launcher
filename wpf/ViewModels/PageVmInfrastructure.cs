using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.ViewModels;

/// <summary>
/// 页面 ViewModel 的公共基类：只做属性通知，不引入第三方 MVVM 框架。
/// </summary>
public abstract class PageVmBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void Notify(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }
}

/// <summary>反相布尔 → 可见性（Styles.xaml 里的 BoolToVisibility 只支持正向）。</summary>
public sealed class NotBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>页面共用的小工具：文案、路径、打开目录。</summary>
public static class PageUi
{
    public static string LoaderLabel(string? loader) => loader switch
    {
        "vanilla" or null or "" => "原版",
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        _ => loader,
    };

    /// <summary>
    /// 版本展示名：名称已包含版本号 / 加载器时不重复拼接（主页、存档分组、配置目标、下载进度共用）。
    /// </summary>
    public static string InstanceDisplayName(Instance instance, bool includeLoader = true)
    {
        var label = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name.Trim();
        if (!string.IsNullOrWhiteSpace(instance.Version)
            && !label.Contains(instance.Version, StringComparison.OrdinalIgnoreCase))
        {
            label += " · " + instance.Version;
        }
        if (includeLoader)
        {
            var loader = string.IsNullOrWhiteSpace(instance.Loader) ? "" : LoaderLabel(instance.Loader);
            if (loader.Length > 0 && !label.Contains(loader, StringComparison.OrdinalIgnoreCase))
            {
                label += " · " + loader;
            }
        }
        return label;
    }

    public static string FormatDownloads(long count) => count switch
    {
        >= 100_000_000 => $"{count / 100_000_000.0:0.#} 亿次下载",
        >= 10_000 => $"{count / 10_000.0:0.#} 万次下载",
        _ => $"{count} 次下载",
    };

    public static string FormatSpeed(double? bytesPerSecond)
        => bytesPerSecond is > 0
            ? $"{bytesPerSecond.Value / 1024 / 1024:0.0} MB/s"
            : "";

    public static string FormatPercent(double percent)
        => percent is > 0 and <= 100 ? $"{percent:0}%" : "";

    /// <summary>Unix 毫秒 → 相对时间文案。</summary>
    public static string FormatPlayed(long? unixMs, string empty = "从未启动")
    {
        if (unixMs is null or <= 0) return empty;
        var time = DateTimeOffset.FromUnixTimeMilliseconds(unixMs.Value).ToLocalTime();
        var now = DateTimeOffset.Now;
        var days = (now.Date - time.Date).Days;
        return days switch
        {
            0 => $"今天 {time:HH:mm}",
            1 => $"昨天 {time:HH:mm}",
            > 1 and < 30 => $"{days} 天前",
            _ => time.ToString("yyyy-MM-dd"),
        };
    }

    /// <summary>ISO 时间字符串 → 日期文案。</summary>
    public static string FormatDate(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.ToLocalTime().ToString("yyyy-MM-dd")
            : iso;
    }

    /// <summary>解析 host:port，缺省端口回退。</summary>
    public static (string host, int port) ParseAddress(string? address, int fallbackPort = 25565)
    {
        var text = (address ?? "").Trim();
        if (text.Length == 0) return ("", fallbackPort);
        var index = text.LastIndexOf(':');
        if (index > 0 && index < text.Length - 1 && int.TryParse(text[(index + 1)..], out var port))
        {
            return (text[..index], port);
        }
        return (text, fallbackPort);
    }

    public static string AddressText(ServerEntry server)
    {
        var (host, port) = ParseAddress(server.Address, server.Port <= 0 ? 25565 : server.Port);
        if (string.IsNullOrWhiteSpace(host)) return "未填写地址";
        return port == 25565 ? host : $"{host}:{port}";
    }

    /// <summary>游戏根目录（.minecraft）。</summary>
    public static string GameRoot(Store store) => Paths.GameDir(store.Settings.GameDir);

    /// <summary>版本目录：Instance.Path 即版本目录（cwd / mods / options.txt 的根）。</summary>
    public static string InstanceDir(Store store, Instance? instance)
    {
        if (instance is null) return GameRoot(store);
        if (!string.IsNullOrWhiteSpace(instance.Path)) return instance.Path;
        if (!string.IsNullOrWhiteSpace(instance.Name))
            return Path.Combine(GameRoot(store), "versions", Paths.SafeFolderName(instance.Name));
        return GameRoot(store);
    }

    /// <summary>新建版本时使用的默认目录（与核心的版本目录约定一致）。</summary>
    public static string DefaultInstancePath(Store store, string instanceName)
        => Path.Combine(GameRoot(store), "versions", Paths.SafeFolderName(instanceName));

    /// <summary>
    /// 校验版本名能否安全用作目录名：非空、长度合理、不含 Windows 非法字符、
    /// 不是 "." / ".."、不以点或空格结尾。返回空串表示通过。
    /// </summary>
    public static string InstanceNameError(string? name)
    {
        var text = (name ?? "").Trim();
        if (text.Length == 0) return "请输入版本名称。";
        if (text.Length > 64) return "版本名称过长（最多 64 个字符）。";
        if (text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "版本名称包含非法字符（\\ / : * ? \" < > |）。";
        if (text is "." or "..") return "版本名称不能是 . 或 ..。";
        if (text.EndsWith('.') || text.EndsWith(' ')) return "版本名称不能以点或空格结尾。";
        return "";
    }

    public static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开目录失败：" + ex.Message);
        }
    }

    public static string ShortPath(string? path, int max = 42)
    {
        if (string.IsNullOrWhiteSpace(path)) return "未设置";
        return path.Length <= max ? path : path[..(max / 2)] + "…" + path[^(max / 2)..];
    }

    public static string MemoryText(int memoryMb)
        => memoryMb >= 1024 && memoryMb % 1024 == 0 ? $"{memoryMb / 1024} GB" : $"{memoryMb} MB";

    /// <summary>安装 / 启动进度阶段的中文名（下载页、版本页共用）。</summary>
    /// <summary>「自动分配内存」的取值：物理内存的 1/4，限制在 1–8 GB，按 256 MB 取整。</summary>
    public static int AutoMemoryMb()
    {
        try
        {
            var totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (totalBytes > 0)
            {
                var quarter = (int)(totalBytes / (1024L * 1024L) / 4);
                return Math.Clamp(quarter / 256 * 256, 1024, 8192);
            }
        }
        catch
        {
            /* 读取物理内存失败时退回 4 GB */
        }
        return 4096;
    }

    public static string StageLabel(string? stage) => (stage ?? "").Trim().ToLowerInvariant() switch
    {
        "checking" => "检查环境",
        "downloading" => "下载文件",
        "extracting" => "解压资源",
        "verifying" => "校验文件",
        "launching" => "启动游戏",
        "running" => "游戏已启动",
        "done" => "安装完成",
        "failed" => "安装失败",
        "cancelled" => "已取消",
        "exited" => "已退出",
        _ => string.IsNullOrWhiteSpace(stage) ? "正在处理" : stage!,
    };

    public static string OfflineNameError(string? name)
    {
        var text = (name ?? "").Trim();
        if (text.Length < 2) return "名称至少 2 个字符";
        if (text.Length > 16) return "名称最多 16 个字符";
        if (text.Contains(' ')) return "名称不能包含空格";
        if (text.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '_')))
            return "名称只能包含字母、数字与下划线";
        return "";
    }
}
