using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>版本备份管理：列出备份、创建、恢复、删除；在应用内模态层中显示。</summary>
public partial class BackupManagerView : UserControl
{
    private readonly Store _store;
    private readonly Instance _instance;
    private readonly ObservableCollection<BackupRow> _rows = new();
    private bool _busy;

    public BackupManagerView(Store store, Instance instance)
    {
        InitializeComponent();
        _store = store;
        _instance = instance;
        BackupList.ItemsSource = _rows;
        SubtitleText.Text = $"版本「{instance.Name}」的备份；恢复会覆盖版本目录里的同名文件，建议恢复前先新建备份。";
        LoadAutoBackupSettings();
        RefreshList();
    }

    /// <summary>自动备份开关 / 保留份数：直接从设置初始化，避免触发 SelectionChanged 写盘。</summary>
    private void LoadAutoBackupSettings()
    {
        _loadingAutoBackup = true;
        try
        {
            AutoBackupToggle.IsChecked = _store.Settings.AutoBackupOnExit;
            var keep = Math.Clamp(_store.Settings.AutoBackupKeep, 1, 10);
            foreach (var item in AutoBackupKeepBox.Items.OfType<ComboBoxItem>())
            {
                if (int.TryParse(item.Tag as string, out var value) && value == keep)
                {
                    AutoBackupKeepBox.SelectedItem = item;
                    break;
                }
            }
            if (AutoBackupKeepBox.SelectedItem is null && AutoBackupKeepBox.Items.Count > 0)
            {
                AutoBackupKeepBox.SelectedIndex = 1;
            }
        }
        finally
        {
            _loadingAutoBackup = false;
        }
    }

    /// <summary>初始化期间不要写盘（与服务器列表版本下拉同样的处理）。</summary>
    private bool _loadingAutoBackup;

    private void AutoBackup_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingAutoBackup) return;
        _store.Settings.AutoBackupOnExit = AutoBackupToggle.IsChecked == true;
        _store.Save();
    }

    private void AutoBackupKeep_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAutoBackup) return;
        if (AutoBackupKeepBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !int.TryParse(tag, out var keep)) return;
        _store.Settings.AutoBackupKeep = Math.Clamp(keep, 1, 10);
        _store.Save();
    }

    private void RefreshList()
    {
        _rows.Clear();
        try
        {
            foreach (var info in AppServices.Backups.List(_instance))
                _rows.Add(new BackupRow(info));
        }
        catch (Exception ex)
        {
            AppServices.Log("读取备份列表失败：" + ex.Message);
        }
        var empty = _rows.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyCard.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync("正在创建备份…", () => AppServices.Backups.Create(_store, _instance),
            info => $"备份已创建：{info.Name}（{info.SizeText}）");
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshList();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(Paths.Root, "backups");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageDialog.Show(MainWindow.Current, "打开备份目录失败", ex.Message);
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not FrameworkElement { Tag: BackupRow row }) return;
        if (!MessageDialog.Confirm(MainWindow.Current, "恢复备份",
                $"恢复「{row.Name}」会覆盖版本目录中的同名文件，继续吗？\n建议先「新建备份」保留当前状态。", "恢复", "取消"))
        {
            return;
        }
        await RunAsync("正在恢复备份…",
            () => AppServices.Backups.Restore(_store, _instance, row.Info.Path),
            count => $"已恢复 {count} 个文件。");
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not FrameworkElement { Tag: BackupRow row }) return;
        if (!MessageDialog.Confirm(MainWindow.Current, "删除备份",
                $"确定删除备份「{row.Name}」吗？文件会被永久删除。", "删除", "取消")) return;
        try
        {
            File.Delete(row.Info.Path);
            AppServices.Log($"已删除备份：{row.Info.Path}");
            RefreshList();
        }
        catch (Exception ex)
        {
            MessageDialog.Show(MainWindow.Current, "删除备份失败", ex.Message);
        }
    }

    private async Task RunAsync<T>(string busyText, Func<T> action, Func<T, string> success)
    {
        if (_busy) return;
        _busy = true;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = busyText;
        try
        {
            var result = await Task.Run(action);
            MainWindow.ShowToast(success(result));
            RefreshList();
        }
        catch (Exception ex)
        {
            MessageDialog.Show(MainWindow.Current, "操作失败", ex.Message);
        }
        finally
        {
            _busy = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
    }
}

public sealed class BackupRow
{
    public BackupRow(BackupInfo info) => Info = info;
    public BackupInfo Info { get; }
    /// <summary>自动备份加标记，便于和手动备份区分（恢复 / 删除行为一致）。</summary>
    public string Name => Info.IsAuto ? "自动 · " + Info.Name : Info.Name;
    public string SizeText => Info.SizeText;
    public string CreatedText => Info.CreatedAt.ToString("yyyy-MM-dd HH:mm");
}
