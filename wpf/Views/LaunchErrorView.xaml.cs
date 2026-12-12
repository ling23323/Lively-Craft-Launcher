using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Services;
using Microsoft.Win32;

namespace LivelyCraft.Views;

/// <summary>
/// PCL2 风格的启动失败报告（内置模态层的 UserControl 版本）：
/// 大标题 + 一句话摘要，内容区依次展示「可能原因 / 建议 / 模组问题 / 日志末尾」，
/// 底部可以打开日志、复制 / 导出报告。只负责展示 <see cref="LaunchFailureReport"/>；
/// 规则分析在 <see cref="CrashAnalyzer"/> 里，报告内容与旧版启动失败窗口一致。
/// </summary>
public partial class LaunchErrorView : UserControl
{
    private readonly LaunchFailureReport _report;

    private LaunchErrorView(LaunchFailureReport report)
    {
        InitializeComponent();
        _report = report;

        TitleText.Text = report.Title;
        SummaryText.Text = report.Summary;
        ContextText.Text = BuildContext(report);
        ContextText.ToolTip = ContextText.Text;

        if (report.ExitCode is { } exitCode)
        {
            ExitBadgeText.Text = $"退出码 {exitCode}";
            ExitBadge.Visibility = Visibility.Visible;
        }

        BuildFactors(report);
        BuildSuggestions(report);
        BuildModIssues(report);
        BuildLogTail(report);
        OpenLogButton.IsEnabled = report.CanOpenLog;
    }

    /// <summary>
    /// 在主窗口的内置模态层里显示启动失败报告；主窗口不存在时（例如启动早期）退回旧的独立窗口，
    /// 保证错误报告不会丢。可从任意线程调用。
    /// </summary>
    public static void Show(LaunchFailureReport report)
    {
        if (report is null) return;
        var app = Application.Current;
        if (app is null) return;

        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => Show(report)));
            return;
        }

        var main = MainWindow.Current ?? app.MainWindow as MainWindow;
        if (main is not null)
        {
            main.ShowModal(new LaunchErrorView(report), null);
            return;
        }

        // 没有主窗口（或主窗口尚未创建）：退回旧的独立窗口，避免报告被静默吞掉。
        AppServices.Log("无法打开启动失败报告：主窗口不可用。");
    }

    private static string BuildContext(LaunchFailureReport report)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(report.InstanceName)) parts.Add("版本：" + report.InstanceName);
        if (!string.IsNullOrWhiteSpace(report.InstanceMeta)) parts.Add(report.InstanceMeta);
        parts.Add("退出码：" + (report.ExitCode?.ToString() ?? "未知"));
        return string.Join("  ·  ", parts);
    }

    private void BuildFactors(LaunchFailureReport report)
    {
        if (report.KeyFactors.Count == 0)
        {
            FactorsCard.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var factor in report.KeyFactors)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(new TextBlock
            {
                Text = factor.Label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextBrush"),
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock
            {
                Text = factor.Text,
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = (Brush)FindResource("MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
            });
            FactorsPanel.Children.Add(panel);
        }
        FactorsCard.Visibility = Visibility.Visible;
    }

    private void BuildSuggestions(LaunchFailureReport report)
    {
        if (report.Suggestions.Count == 0)
        {
            SuggestionsCard.Visibility = Visibility.Collapsed;
            return;
        }

        for (var index = 0; index < report.Suggestions.Count; index++)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new TextBlock
            {
                Text = $"{index + 1}.",
                Width = 22,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentTextBrush"),
                VerticalAlignment = VerticalAlignment.Top,
            });

            var text = new TextBlock
            {
                Text = report.Suggestions[index],
                FontSize = 12,
                Foreground = (Brush)FindResource("MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            SuggestionsPanel.Children.Add(row);
        }
        SuggestionsCard.Visibility = Visibility.Visible;
    }

    private void BuildModIssues(LaunchFailureReport report)
    {
        if (report.ModIssues.Count == 0)
        {
            ModsCard.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var issue in report.ModIssues)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new TextBlock
            {
                Text = "·",
                Width = 22,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("RedBrush"),
                VerticalAlignment = VerticalAlignment.Top,
            });

            var text = new TextBlock
            {
                Text = issue,
                FontSize = 12,
                Foreground = (Brush)FindResource("MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            ModsPanel.Children.Add(row);
        }
        ModsCard.Visibility = Visibility.Visible;
    }

    private void BuildLogTail(LaunchFailureReport report)
    {
        if (string.IsNullOrWhiteSpace(report.LogTail))
        {
            LogCard.Visibility = Visibility.Collapsed;
            return;
        }
        LogBox.Text = report.LogTail;
        // 显示后再滚动，构造函数里调用 ScrollToEnd 时布局还没完成。
        Loaded += (_, _) => LogBox.ScrollToEnd();
        LogCard.Visibility = Visibility.Visible;
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        try
        {
            // 默认切到「最新游戏日志（latest.log）」。启动失败报告本身是模态卡片，
            // LogView 检测到已有模态时会退回独立的日志窗口，避免把报告顶掉。
            LogView.Show(1);
            StatusText.Text = "已打开日志查看器。";
        }
        catch (Exception ex)
        {
            AppServices.Log("打开日志失败：" + ex.Message);
            MessageDialog.Show(owner, "打开日志失败", ex.Message);
        }
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_report.ToText());
            StatusText.Text = "报告已复制到剪贴板。";
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "复制失败", "无法写入剪贴板：" + ex.Message);
        }
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出启动失败报告",
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            DefaultExt = ".txt",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"启动失败报告-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
        };

        var owner = Window.GetWindow(this);
        var confirmed = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (confirmed != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, _report.ToText(), new UTF8Encoding(false));
            StatusText.Text = "报告已保存：" + dialog.FileName;
        }
        catch (Exception ex)
        {
            MessageDialog.Show(owner, "导出失败", ex.Message);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.CloseModal();
}
