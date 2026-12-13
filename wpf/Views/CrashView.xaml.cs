using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Controls;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 游戏崩溃报告卡片（内置模态层的 UserControl 版本，与旧版崩溃窗口内容一致）：
/// 标题 + 摘要 + 各分区（崩溃分析 / 日志末尾等）+ 建议，底部可以打开日志、导出报告。
/// 关闭按钮通过 <see cref="ModalHost.Close"/> 收起卡片；没有主窗口时 <see cref="Show"/> 退回旧的独立窗口。
/// </summary>
public partial class CrashView : UserControl
{
    private readonly CrashReport _report;
    private readonly string? _logPath;

    public CrashView(CrashReport report, string? logPath)
    {
        InitializeComponent();
        _report = report;
        _logPath = logPath;
        TitleText.Text = report.Title;
        SummaryText.Text = report.Summary;

        foreach (var section in report.Sections)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10),
                BorderThickness = new Thickness(1),
            };
            border.Background = (Brush)FindResource("GlassBrush");
            border.BorderBrush = (Brush)FindResource("LineBrush");
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = section.Label,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
            });
            stack.Children.Add(new TextBlock
            {
                Text = section.Text,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("MutedBrush"),
            });
            border.Child = stack;
            Sections.Children.Add(border);
        }

        if (report.Suggestions.Count > 0)
        {
            var tips = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = (Brush)FindResource("MutedBrush"),
                Margin = new Thickness(0, 4, 0, 0),
                Text = "建议：\n" + string.Join('\n', report.Suggestions.Select(s => "· " + s)),
            };
            Sections.Children.Add(tips);
        }
    }

    /// <summary>
    /// 在主窗口的内置模态层里显示崩溃报告（标题「游戏崩溃」）；没有主窗口 / 已有别的模态卡片时
    /// 退回旧的独立崩溃窗口，保证报告不会丢。可从任意线程调用。
    /// </summary>
    public static void Show(CrashReport report, string? logPath)
    {
        if (report is null) return;
        var app = Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => Show(report, logPath)));
            return;
        }

        var main = MainWindow.Current ?? app.MainWindow as MainWindow;
        if (main is not null && !main.IsModalOpen && main.ShowModal(new CrashView(report, logPath), "游戏崩溃"))
        {
            return;
        }

        // 没有主窗口 / 已有别的模态卡片：退回独立窗口，保证崩溃报告不会丢
        // （之前这里只有一行日志，用户正开着登录 / 添加账户等卡片时崩溃就永远看不到报告）。
        try
        {
            var host = new Window
            {
                Title = "游戏崩溃",
                Width = 720,
                Height = 560,
                MinWidth = 520,
                MinHeight = 380,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new CrashView(report, logPath),
            };
            if (main is { IsLoaded: true }) host.Owner = main;
            host.Show();
            return;
        }
        catch (Exception ex)
        {
            AppServices.Log("打开独立崩溃窗口失败：" + ex.Message);
        }

        // 最后兜底：至少告诉用户崩溃了，并把报告位置写进日志。
        AppServices.Log("无法打开崩溃报告窗口：" + report.Title + " / " + (logPath ?? "-"));
        MainWindow.ShowToast("游戏崩溃，但无法打开报告窗口，详情见 logs/launcher.log。", warning: true);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = _report.Title + Environment.NewLine + _report.Summary + Environment.NewLine;
            foreach (var section in _report.Sections)
            {
                text += Environment.NewLine + "== " + section.Label + " ==" + Environment.NewLine + section.Text;
            }
            if (_report.Suggestions.Count > 0)
            {
                text += Environment.NewLine + Environment.NewLine + "建议：" + Environment.NewLine
                        + string.Join(Environment.NewLine, _report.Suggestions.Select(s => "· " + s));
            }
            Clipboard.SetText(text);
            MessageDialog.Show(Window.GetWindow(this), "已复制", "报告已复制到剪贴板。");
        }
        catch (Exception ex)
        {
            AppServices.Log("复制崩溃报告失败：" + ex.Message);
        }
    }

        private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var path = _logPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            path = Path.Combine(Services.Paths.LogsDir, "latest.log");
        }
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo { FileName = Services.Paths.LogsDir, UseShellExecute = true });
        }
        catch
        {
            /* ignore */
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = Path.Combine(Services.Paths.LogsDir, $"crash-{_report.Id}.txt");
            File.WriteAllText(target,
                $"{_report.Title}\n{_report.Summary}\n\n" +
                string.Join("\n\n", _report.Sections.Select(s => $"[{s.Label}]\n{s.Text}")) +
                "\n\n建议：\n" + string.Join('\n', _report.Suggestions));
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 导出失败时用系统消息框提示（此时卡片本身不能替换成另一个模态，否则报告会被顶掉）。
            var owner = Window.GetWindow(this);
            if (owner is not null) MessageDialog.Show(owner, "导出失败", ex.Message);
            else MessageDialog.Show(null, "导出失败", ex.Message);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => ModalHost.Close();
}
