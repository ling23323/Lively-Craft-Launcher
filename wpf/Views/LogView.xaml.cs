using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 日志查看器卡片（内置模态层的 UserControl 版本，内容 / 逻辑与 <see cref="LogWindow"/> 一致）：
/// 启动器日志 / 最新游戏日志 / 自检日志 / 最近崩溃报告，支持刷新、打开目录与复制全部。
/// </summary>
public partial class LogView : UserControl
{
    private sealed class LogSource
    {
        public string Label { get; init; } = "";
        public Func<string?> Resolve { get; init; } = () => null;
    }

    private readonly List<LogSource> _sources;

    public LogView(int initialSource = 0)
    {
        InitializeComponent();
        _sources = new List<LogSource>
        {
            new() { Label = "启动器日志（launcher.log）", Resolve = () => Path.Combine(Paths.LogsDir, "launcher.log") },
            new() { Label = "最新游戏日志（latest.log）", Resolve = () => Path.Combine(Paths.LogsDir, "latest.log") },
            new() { Label = "自检日志（selftest.log）", Resolve = () => Path.Combine(Paths.LogsDir, "selftest.log") },
            new() { Label = "最近的崩溃报告", Resolve = LatestCrashLog },
        };
        SourceBox.ItemsSource = _sources.Select(source => source.Label).ToList();
        // 调用方可以指定默认来源（启动失败报告默认「最新游戏日志」）；越界时回到第一项。
        SourceBox.SelectedIndex = Math.Clamp(initialSource, 0, _sources.Count - 1);
        LoadSource();
    }

    /// <summary>
    /// 在主窗口的内置模态层里打开日志查看器；没有主窗口 / 已有别的模态卡片时退回旧的独立窗口。
    /// 从启动失败报告（本身是模态卡片）里点「打开日志」时走退回分支，避免把报告顶掉。
    /// </summary>
    public static void Show(int initialSource = 0)
    {
        var app = Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => Show(initialSource)));
            return;
        }

        var main = MainWindow.Current ?? app.MainWindow as MainWindow;
        if (main is not null && !main.IsModalOpen && main.ShowModal(new LogView(initialSource), "日志查看器"))
        {
            return;
        }

        // 没有主窗口 / 已有模态卡片：退回独立日志窗口（旧行为）。
        var window = new LogWindow();
        var owner = main ?? app.MainWindow;
        if (owner is not null && owner.IsLoaded) window.Owner = owner;
        if (initialSource >= 0 && initialSource < window.SourceBox.Items.Count)
        {
            window.SourceBox.SelectedIndex = initialSource;
        }
        window.Show();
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
        PathText.ToolTip = path;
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
