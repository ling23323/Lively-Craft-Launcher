using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 「备份与恢复」弹层（应用内模态卡片）：列出当前版本的备份，支持立即备份、恢复、删除、打开位置 / 备份目录。
/// 恢复复用 <see cref="BackupService.Restore"/> 的路径校验，并在恢复前通过
/// <see cref="BackupService.CreateBeforeRestore"/> 自动创建一份安全备份；恢复失败时保留并提示这份安全备份，方便回退。
/// 备份创建 / 恢复在后台线程执行，期间禁用列表与操作按钮并显示全局进度与状态文字。
/// </summary>
public partial class BackupManagerView : UserControl
{
    private readonly Store _store;
    private readonly Instance _instance;
    private readonly string _displayName;
    private readonly string _instanceDir;
    private readonly ObservableCollection<BackupInfo> _backups = new();
    private bool _busy;
    private string _listError = "";

    /// <summary>
    /// 恢复成功后触发：参数为结果说明（备份名、写入文件数、恢复前安全备份名）。
    /// 版本页据此刷新列表（恢复只改版本目录里的文件，不改实例记录，但模组数量等展示需要同步）。
    /// </summary>
    public event Action<string>? Restored;

    public BackupManagerView(Store store, Instance instance)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(instance);
        _store = store;
        _instance = instance;
        _displayName = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name.Trim();
        _instanceDir = BackupService.InstanceDir(store, instance);

        InitializeComponent();
        BackupList.ItemsSource = _backups;
        VersionNameText.Text = _displayName;
        VersionNameText.ToolTip = _instanceDir;
        VersionDirText.Text = "版本目录：" + ShortPath(_instanceDir);
        VersionDirText.ToolTip = _instanceDir;
        RefreshList();
    }

    /// <summary>版本目录是否存在：备份与恢复都依赖它，目录被删后给出明确提示并拒绝操作。</summary>
    private bool DirectoryReady => !string.IsNullOrWhiteSpace(_instanceDir) && Directory.Exists(_instanceDir);

    /* ---------------- 列表刷新 / 状态 ---------------- */

    private void RefreshList()
    {
        _listError = "";
        try
        {
            var items = AppServices.Backups.List(_instance);
            _backups.Clear();
            foreach (var item in items) _backups.Add(item);
        }
        catch (Exception ex)
        {
            _backups.Clear();
            _listError = "读取备份列表失败：" + ex.Message;
            AppServices.Log("读取备份列表失败：" + ex);
        }

        UpdateSummary();
        UpdateEmptyState();
        UpdateActions();
        UpdateStatusPanel();
        if (_listError.Length > 0) SetStatus(_listError, warning: true);
    }

    private void UpdateSummary()
    {
        if (_backups.Count == 0)
        {
            SummaryText.Text = DirectoryReady ? "还没有备份" : "版本目录不存在，无法创建备份";
            return;
        }

        var manual = 0;
        var auto = 0;
        var safety = 0;
        long total = 0;
        foreach (var backup in _backups)
        {
            total += Math.Max(0, backup.Size);
            if (backup.IsAuto) auto++;
            else if (backup.IsSafety) safety++;
            else manual++;
        }

        var parts = new List<string> { $"共 {_backups.Count} 份" };
        if (manual > 0) parts.Add($"手动 {manual}");
        if (auto > 0) parts.Add($"自动 {auto}");
        if (safety > 0) parts.Add($"安全 {safety}");
        parts.Add($"合计 {BackupService.FormatSize(total)}");
        SummaryText.Text = string.Join(" · ", parts);
    }

    private void UpdateEmptyState()
    {
        var ready = DirectoryReady;
        DirWarning.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        if (!ready)
        {
            DirWarningText.Text = $"版本目录不存在：{_instanceDir}。请先确认版本文件是否还在，或重新安装这个版本；"
                + "目录恢复后才能创建备份，恢复备份也会被拒绝。";
        }

        var empty = _backups.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ListScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>忙碌时禁用一切会改动 / 依赖备份状态的操作；版本目录缺失时禁止新建备份。</summary>
    private void UpdateActions()
    {
        var canCreate = !_busy && DirectoryReady;
        NewBackupButton.IsEnabled = canCreate;
        EmptyBackupButton.IsEnabled = canCreate;
        OpenDirButton.IsEnabled = !_busy;
        RefreshButton.IsEnabled = !_busy;
        BackupList.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
        UpdateStatusPanel();
    }

    private void SetStatus(string message, bool warning = false)
    {
        StatusText.Text = (message ?? "").Trim();
        var brush = TryFindResource(warning ? "RedBrush" : "MutedBrush") as Brush;
        if (brush is not null) StatusText.Foreground = brush;
        UpdateStatusPanel();
    }

    private void UpdateStatusPanel()
    {
        StatusPanel.Visibility = _busy || StatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /* ---------------- 立即备份 / 打开目录 / 刷新 ---------------- */

    private async void NewBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!DirectoryReady)
        {
            var error = $"版本目录不存在，无法创建备份：{_instanceDir}";
            RefreshList();
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
            return;
        }

        SetBusy(true);
        var progress = GlobalProgress.Begin($"备份版本：{_displayName}");
        var ok = false;
        try
        {
            SetStatus("正在创建备份…");
            GlobalProgress.Report(progress, 0, "正在打包 mods / config / saves / options.txt…");
            var info = await Task.Run(() => AppServices.Backups.Create(_store, _instance));

            ok = true;
            RefreshList();
            var message = $"已创建备份：{info.Name}（{info.SizeText}）";
            SetStatus(message);
            MainWindow.ShowToast(message);
        }
        catch (Exception ex)
        {
            AppServices.Log($"创建备份失败（{_displayName}）：{ex}");
            RefreshList();
            var error = "创建备份失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
        finally
        {
            GlobalProgress.End(progress, ok ? "备份完成" : null);
            SetBusy(false);
        }
    }

    private void OpenBackupDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (OpenFolder(BackupService.BackupDirectory))
        {
            SetStatus("已打开备份目录。");
            return;
        }
        const string error = "打开备份目录失败，请检查目录权限。";
        SetStatus(error, warning: true);
        MainWindow.ShowToast(error, warning: true);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        RefreshList();
        if (_listError.Length == 0) SetStatus("已刷新备份列表。");
    }

    /* ---------------- 恢复 / 删除 / 打开位置 ---------------- */

    /// <summary>
    /// 恢复备份：确认覆盖范围 → 后台创建恢复前安全备份 → 后台 Restore（复用 BackupService 的路径校验）→ 刷新列表。
    /// 安全备份创建失败时不会执行 Restore，当前版本文件保持不动；恢复中途失败则提示安全备份名，方便再次恢复回退。
    /// </summary>
    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (sender is not FrameworkElement { Tag: BackupInfo backup }) return;

        if (!BackupService.IsInsideBackupDirectory(backup.Path) || !File.Exists(backup.Path))
        {
            RefreshList();
            SetStatus("备份文件不存在或已不在备份目录中，已刷新列表。", warning: true);
            return;
        }
        if (!DirectoryReady)
        {
            var error = $"版本目录不存在，无法恢复备份：{_instanceDir}";
            RefreshList();
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
            return;
        }

        var confirm =
            $"将把备份「{backup.Name}」恢复到版本「{_displayName}」。\n\n"
            + "恢复会覆盖以下位置中与备份同名的文件：mods、config、saves、options.txt 等。\n"
            + "不会删除备份里没有的较新文件（只写入 / 覆盖备份中已有的文件）。\n"
            + "恢复前会自动创建一份「恢复前安全备份」，恢复出错或想回到恢复前的状态时可以再恢复它。\n"
            + "请先退出正在运行的游戏，避免文件被占用。\n\n"
            + $"目标目录：{_instanceDir}\n\n"
            + "确定恢复吗？";
        if (!MessageDialog.Confirm(Window.GetWindow(this), "恢复备份", confirm, "恢复", "取消")) return;

        SetBusy(true);
        var progress = GlobalProgress.Begin($"恢复备份：{_displayName}");
        BackupInfo? safety = null;
        var restoreStarted = false;
        var ok = false;
        try
        {
            SetStatus("正在创建恢复前安全备份…");
            GlobalProgress.Report(progress, 0, "正在创建恢复前安全备份…");
            safety = await Task.Run(() => AppServices.Backups.CreateBeforeRestore(_store, _instance));

            restoreStarted = true;
            SetStatus($"已创建安全备份 {safety.Name}，正在恢复「{backup.Name}」…");
            GlobalProgress.Report(progress, 40, "正在解压备份文件…");
            var count = await Task.Run(() => AppServices.Backups.Restore(_store, _instance, backup.Path));

            ok = true;
            RefreshList();
            var message = $"已恢复备份「{backup.Name}」：写入 / 覆盖 {count} 个文件；恢复前安全备份：{safety.Name}。";
            SetStatus(message);
            MainWindow.ShowToast($"已恢复「{_displayName}」：{backup.Name}");
            Restored?.Invoke(message);
        }
        catch (Exception ex)
        {
            AppServices.Log($"恢复备份失败（{_displayName} / {backup.Name}）：{ex}");
            RefreshList();
            // 还没开始解压就失败（安全备份没创建成功）时当前文件未被改动；已开始解压后失败则给出回退备份。
            var hint = safety is null
                ? "恢复前安全备份创建失败，当前版本文件未被改动。"
                : restoreStarted
                    ? $"恢复前安全备份：{safety.Name}（可再次恢复它回到恢复前状态）。"
                    : $"恢复前安全备份：{safety.Name}。";
            var error = $"恢复失败：{ex.Message}\n{hint}";
            SetStatus(error, warning: true);
            MainWindow.ShowToast($"恢复备份失败：{ex.Message}", warning: true);
        }
        finally
        {
            GlobalProgress.End(progress, ok ? "恢复完成" : null);
            SetBusy(false);
        }
    }

    private void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (sender is not FrameworkElement { Tag: BackupInfo backup }) return;
        if (!File.Exists(backup.Path))
        {
            RefreshList();
            SetStatus("备份文件已不存在，已刷新列表。", warning: true);
            return;
        }

        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除备份",
                $"确定删除备份「{backup.Name}」吗？\n\n只删除这份备份文件，不会影响当前版本的文件；删除后无法找回。",
                "删除", "取消"))
        {
            return;
        }

        try
        {
            AppServices.Backups.Delete(backup);
            RefreshList();
            var message = $"已删除备份：{backup.Name}";
            SetStatus(message);
            MainWindow.ShowToast(message);
        }
        catch (Exception ex)
        {
            AppServices.Log($"删除备份失败（{backup.Name}）：{ex}");
            RefreshList();
            var error = "删除备份失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
    }

    private void OpenBackupLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (sender is not FrameworkElement { Tag: BackupInfo backup }) return;
        try
        {
            if (File.Exists(backup.Path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{backup.Path}\"") { UseShellExecute = true });
                return;
            }

            // 文件已不存在：刷新列表并打开备份目录，避免点了没有任何反馈。
            RefreshList();
            if (OpenFolder(BackupService.BackupDirectory))
            {
                SetStatus("备份文件已不存在，已刷新列表并打开备份目录。", warning: true);
            }
            else
            {
                SetStatus("备份文件已不存在，已刷新列表。", warning: true);
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("打开备份位置失败：" + ex);
            var error = "打开备份位置失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
    }

    /* ---------------- 小工具 ---------------- */

    /// <summary>在资源管理器中打开目录（不存在时先创建）；失败写日志并返回 false。</summary>
    private static bool OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppServices.Log("打开备份目录失败：" + ex);
            return false;
        }
    }

    private static string ShortPath(string path, int max = 64)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return path.Length <= max ? path : path[..(max / 2)] + "…" + path[^(max / 2)..];
    }
}
