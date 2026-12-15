using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 模组冲突检测结果窗口：列出重复模组 / 缺失前置 / 损坏文件，
/// 底部提供「打开 Mod 文件夹」「复制报告」「关闭」三个操作。
/// </summary>
public partial class ConflictWindow : Window
{
    /// <summary>底部提示的默认文案（复制 / 打开失败后临时替换，随后自动恢复）。</summary>
    private const string DefaultFooterHint = "红色错误会导致启动失败，建议优先处理。";

    private readonly string _instanceName;
    private readonly IReadOnlyList<ModIssue> _issues;
    private readonly string? _modsDir;
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };

    /// <param name="instanceName">版本名，用于标题与报告。</param>
    /// <param name="issues">扫描结果；窗口内部按「错误在前」排序。</param>
    /// <param name="instanceDir">版本目录（可选）。传 null 时按版本名在 Store / 默认 versions 布局里定位 mods 目录。</param>
    public ConflictWindow(string instanceName, IReadOnlyList<ModIssue> issues, string? instanceDir = null)
    {
        InitializeComponent();

        _instanceName = string.IsNullOrWhiteSpace(instanceName) ? "" : instanceName.Trim();
        // 错误排在前面：先处理会导致启动失败的问题。
        _issues = (issues ?? Array.Empty<ModIssue>())
            .OrderByDescending(issue => string.Equals(issue.Severity, "error", StringComparison.OrdinalIgnoreCase))
            .ToList();
        _modsDir = ResolveModsDir(instanceDir);

        var errors = _issues.Count(issue => string.Equals(issue.Severity, "error", StringComparison.OrdinalIgnoreCase));
        var warns = _issues.Count - errors;

        if (_issues.Count == 0)
        {
            SummaryText.Text = string.IsNullOrWhiteSpace(_instanceName)
                ? "已检查这个版本的模组，没有发现问题。"
                : $"版本「{_instanceName}」：已检查，没有发现问题。";
        }
        else
        {
            SummaryText.Text = string.IsNullOrWhiteSpace(_instanceName)
                ? $"共发现 {_issues.Count} 个问题（错误 {errors} · 警告 {warns}）。"
                : $"版本「{_instanceName}」共发现 {_issues.Count} 个问题（错误 {errors} · 警告 {warns}）。";
        }

        ErrorCountText.Text = errors.ToString();
        WarnCountText.Text = warns.ToString();

        if (_issues.Count == 0)
        {
            IssueScroll.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
        }
        else
        {
            IssueList.ItemsSource = _issues;
        }

        if (_modsDir is null)
        {
            OpenFolderButton.IsEnabled = false;
            OpenFolderButton.ToolTip = "无法定位这个版本的 mods 目录。";
        }

        FooterHint.Text = DefaultFooterHint;
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer.Stop();
            FooterHint.Text = DefaultFooterHint;
        };
        // 窗口关闭后不再保留提示计时器。
        Closed += (_, _) => _hintTimer.Stop();
    }

    /// <summary>
    /// 定位 mods 目录：优先用调用方给的版本目录；旧构造函数只有版本名时，
    /// 按名字在 Store 里找实例（支持自定义路径），再按默认 versions 布局兜底；都找不到返回 null。
    /// </summary>
    private string? ResolveModsDir(string? instanceDir)
    {
        if (TryExistingModsDir(instanceDir) is { } fromArgument) return fromArgument;

        try
        {
            var store = AppServices.Store;
            if (store is not null)
            {
                var instance = store.Instances.FirstOrDefault(item =>
                    string.Equals(item.Name, _instanceName, StringComparison.OrdinalIgnoreCase));
                if (instance is not null && TryExistingModsDir(BackupService.InstanceDir(store, instance)) is { } storeDir)
                {
                    return storeDir;
                }

                var defaultDir = Path.Combine(Paths.GameDir(store.Settings.GameDir), "versions", Paths.SafeFolderName(_instanceName));
                if (TryExistingModsDir(defaultDir) is { } fallbackDir) return fallbackDir;
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("定位模组目录失败：" + ex.Message);
        }

        return null;
    }

    /// <summary>版本目录下确实存在 mods/ 时返回 mods 目录，否则返回 null（按钮禁用，不猜路径）。</summary>
    private static string? TryExistingModsDir(string? instanceDir)
    {
        if (string.IsNullOrWhiteSpace(instanceDir)) return null;
        try
        {
            var modsDir = Path.Combine(instanceDir.Trim(), "mods");
            return Directory.Exists(modsDir) ? modsDir : null;
        }
        catch
        {
            return null;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_modsDir is null) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _modsDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开模组目录失败：" + ex.Message);
            ShowHint("无法打开文件夹，请手动到版本目录查看。");
        }
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BuildReport());
            ShowHint("报告已复制到剪贴板。");
        }
        catch (Exception ex)
        {
            // 剪贴板偶尔被其它程序占用：不弹错误框，只提示重试。
            AppServices.Log("复制冲突报告失败：" + ex.Message);
            ShowHint("复制失败，请稍后再试。");
        }
    }

    /// <summary>底部临时提示，2.5 秒后恢复默认文案。</summary>
    private void ShowHint(string text)
    {
        FooterHint.Text = text;
        _hintTimer.Stop();
        _hintTimer.Start();
    }

    /// <summary>生成纯文本报告，便于用户复制到反馈 / 群里求助。</summary>
    private string BuildReport()
    {
        var errors = _issues.Count(issue => string.Equals(issue.Severity, "error", StringComparison.OrdinalIgnoreCase));
        var builder = new StringBuilder();
        builder.AppendLine("Lively Craft Launcher — 模组冲突检测报告");
        builder.AppendLine("版本：" + (string.IsNullOrWhiteSpace(_instanceName) ? "（未知）" : _instanceName));
        builder.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        builder.AppendLine($"问题：{_issues.Count} 个（错误 {errors} · 警告 {_issues.Count - errors}）");
        builder.AppendLine(new string('-', 40));

        if (_issues.Count == 0)
        {
            builder.AppendLine("没有发现重复模组、缺失前置或损坏文件。");
        }
        else
        {
            foreach (var issue in _issues)
            {
                builder.AppendLine($"[{issue.SeverityLabel}] {issue.Title}");
                builder.AppendLine("  " + issue.Detail);
                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd();
    }
}
