using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>日志查看器：启动器日志 / 最新游戏日志 / 最近崩溃报告 / 自检日志。</summary>
public partial class LogWindow : Window
{
    private sealed class LogSource
    {
        public string Label { get; init; } = "";
        public Func<string?> Resolve { get; init; } = () => null;
    }

    private readonly List<LogSource> _sources;

    public LogWindow()
    {
        InitializeComponent();
        _sources = new List<LogSource>
        {
            new() { Label = "启动器日志（launcher.log）", Resolve = () => Path.Combine(Paths.LogsDir, "launcher.log") },
            new() { Label = "游戏最新日志（.minecraft/logs/latest.log）", Resolve = GameLatestLog },
            new() { Label = "启动器数据目录日志（latest.log）", Resolve = () => Path.Combine(Paths.LogsDir, "latest.log") },
            new() { Label = "自检日志（selftest.log）", Resolve = () => Path.Combine(Paths.LogsDir, "selftest.log") },
            new() { Label = "最近的崩溃报告", Resolve = LatestCrashLog },
        };
        SourceBox.ItemsSource = _sources.Select(source => source.Label).ToList();
        SourceBox.SelectedIndex = GameLatestLog() is not null ? 1 : 0;
        LoadSource();
    }

    private static string? GameLogsDir()
    {
        try
        {
            var store = AppServices.Store;
            var instance = store.ActiveInstance;
            var gameDir = instance is not null
                ? PageUi.InstanceDir(store, instance)
                : Paths.GameDir(store.Settings.GameDir);
            var dir = Path.Combine(gameDir, "logs");
            return Directory.Exists(dir) ? dir : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? GameLatestLog()
    {
        var dir = GameLogsDir();
        if (dir is null) return null;
        var latest = Path.Combine(dir, "latest.log");
        if (File.Exists(latest)) return latest;
        try
        {
            return Directory.EnumerateFiles(dir, "*.log")
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

        private static string? LatestCrashLog()
    {
        try
        {
            if (!Directory.Exists(Paths.LogsDir)) return null;
            return Directory.EnumerateFiles(Paths.LogsDir, "crash-*.log")
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private void Source_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SourceBox.SelectedIndex >= 0) LoadSource();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => LoadSource();

    private void LoadSource()
    {
        if (SourceBox.SelectedIndex < 0 || SourceBox.SelectedIndex >= _sources.Count) return;
        var source = _sources[SourceBox.SelectedIndex];
        var path = source.Resolve();
        PathText.Text = path ?? "";
        ToolTip = path;

        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            ContentBox.Text = "（暂时还没有这个日志文件）";
            StatusText.Text = source.Label + " · 文件不存在";
            return;
        }

        try
        {
            var text = ReadShared(path);
            ContentBox.Text = text;
            ContentBox.ScrollToEnd();
            var info = new FileInfo(path);
            var size = info.Length > 1024 * 1024
                ? $"{info.Length / 1024.0 / 1024.0:0.0} MB"
                : $"{Math.Max(1, info.Length / 1024)} KB";
            StatusText.Text = $"{source.Label} · {size} · 最后修改 {info.LastWriteTime:yyyy-MM-dd HH:mm:ss}";
        }
        catch (Exception ex)
        {
            ContentBox.Text = "读取日志失败：" + ex.Message;
            StatusText.Text = "读取失败";
        }
    }

    /// <summary>游戏进程会持续写 latest.log，读取时必须允许共享写入；日志很大时只读末尾 1 MB，避免卡死 UI。</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        const int maxBytes = 1024 * 1024;
        var truncated = stream.Length > maxBytes;
        if (truncated)
        {
            stream.Seek(-maxBytes, SeekOrigin.End);
        }
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        return truncated ? "（日志过大，仅显示最后 1 MB）" + Environment.NewLine + text : text;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Paths.EnsureCreated();
            // 直接传给 explorer 的路径必须带引号或用 UseShellExecute 打开目录，否则含空格时会被拆成多个参数
            LivelyCraft.ViewModels.PageUi.OpenFolder(Paths.LogsDir);
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开目录失败：" + ex.Message;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrEmpty(ContentBox.Text)) return;
            Clipboard.SetText(ContentBox.Text);
            StatusText.Text = "已复制到剪贴板";
        }
        catch (Exception ex)
        {
            StatusText.Text = "复制失败：" + ex.Message;
        }
    }
}
