using System.Windows;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>模组冲突检测结果窗口：列出重复模组 / 缺失前置 / 损坏文件。</summary>
public partial class ConflictWindow : Window
{
    public ConflictWindow(string instanceName, IReadOnlyList<ModIssue> issues)
    {
        InitializeComponent();

        var errors = issues.Count(issue => issue.Severity == "error");
        var warns = issues.Count - errors;

        SummaryText.Text = issues.Count == 0
            ? $"已检查「{instanceName}」的模组，没有发现问题。"
            : $"「{instanceName}」共发现 {issues.Count} 个问题（错误 {errors} · 警告 {warns}）。";

        if (issues.Count == 0)
        {
            IssueScroll.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
        }
        else
        {
            IssueList.ItemsSource = issues;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
