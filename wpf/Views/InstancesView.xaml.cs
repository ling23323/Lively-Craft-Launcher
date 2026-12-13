using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class InstancesView : UserControl
{
    /// <summary>页面顶部内联提示的停留时长（秒）。</summary>
    private const int NoticeDurationSeconds = 5;

    private readonly InstancesViewModel _vm;
    private readonly DispatcherTimer _noticeTimer;

    public InstancesView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new InstancesViewModel(store, sub);
        DataContext = _vm;

        // 顶部提示出现后 5 秒自动收起；新的提示会重新计时。
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(NoticeDurationSeconds) };
        _noticeTimer.Tick += NoticeTimer_Tick;
        _vm.PropertyChanged += Vm_PropertyChanged;

        // 版本列表按「游戏目录」分组，分组标题就是目录路径。
        if (CollectionViewSource.GetDefaultView(_vm.Instances) is ListCollectionView view)
        {
            view.GroupDescriptions.Clear();
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InstanceRow.GameDir))
            {
                // 路径大小写不敏感，避免同一个目录因大小写差异被拆成两组。
                StringComparison = StringComparison.OrdinalIgnoreCase,
            });
        }
        ApplyListFilter();
    }

    private void ApplyListFilter()
    {
        if (CollectionViewSource.GetDefaultView(_vm.Instances) is not ListCollectionView view) return;
        view.Filter = row => row is InstanceRow item && MatchesFilter(item);
        view.SortDescriptions.Clear();
        switch (_vm.SortMode)
        {
            case "名称":
                view.SortDescriptions.Add(new SortDescription(nameof(InstanceRow.Name), ListSortDirection.Ascending));
                break;
            case "最近游玩":
                view.SortDescriptions.Add(new SortDescription("Instance.LastPlayed", ListSortDirection.Descending));
                break;
            case "创建时间":
                view.SortDescriptions.Add(new SortDescription("Instance.CreatedAt", ListSortDirection.Descending));
                break;
        }
        if (ListCountText is not null) ListCountText.Text = $"共 {view.Count} 个";
    }

    private bool MatchesFilter(InstanceRow row)
    {
        var query = (_vm.SearchText ?? "").Trim();
        if (query.Length == 0) return true;
        var instance = row.Instance;
        return (row.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || (instance.Version?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || (instance.Loader?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
               || (instance.Path?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InstancesViewModel.SearchText) or nameof(InstancesViewModel.SortMode))
        {
            ApplyListFilter();
            return;
        }
        if (e.PropertyName != nameof(InstancesViewModel.NoticeText)) return;
        _noticeTimer.Stop();
        if (_vm.HasNotice) _noticeTimer.Start();
    }

    private void NoticeTimer_Tick(object? sender, EventArgs e)
    {
        _noticeTimer.Stop();
        _vm.ClearNotice();
    }

    private void DismissNotice_Click(object sender, RoutedEventArgs e)
    {
        _noticeTimer.Stop();
        _vm.ClearNotice();
    }

    /// <summary>当前在版本页选中的版本（主窗口拖拽导入时使用）。</summary>
    public Instance? SelectedInstance => _vm.Selected?.Instance;

    /// <summary>导入 / 检测后刷新版本列表与模组列表。</summary>
    public void RefreshData() => _vm.RefreshFromStore();

    private void New_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateTo("download");

    private void CancelCreate_Click(object sender, RoutedEventArgs e) => _vm.CancelCreate();

    private async void Create_Click(object sender, RoutedEventArgs e) => await _vm.CreateAsync();

    private async void Launch_Click(object sender, RoutedEventArgs e) => await _vm.LaunchAsync();

    /// <summary>
    /// 版本列表多选同步：Extended 模式下 SelectedItems 可能有多行，交给 ViewModel 统一记录。
    /// 只在单选时主动同步详情，避免程序化设置 SelectedItem 清空 Extended 模式下的多选。
    /// </summary>
    private void InstanceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list) return;
        var rows = list.SelectedItems.Cast<InstanceRow>().ToList();
        _vm.SyncSelection(rows);
        if (rows.Count == 1) _vm.Selected = rows[0];
    }

    /// <summary>Ctrl+A 全选列表里的版本（WPF ListBox 默认不支持，这里补上）。</summary>
    private void InstanceList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (e.Key != Key.A || Keyboard.Modifiers != ModifierKeys.Control) return;
        list.SelectAll();
        e.Handled = true;
    }

    /* ---------------- 多选批量操作 ---------------- */

    private async void BatchLaunch_Click(object sender, RoutedEventArgs e)
    {
        var count = _vm.MultiSelectedCount;
        if (count == 0) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "批量启动",
                $"将依次启动选中的 {count} 个版本，确定继续吗？", "开始启动", "取消"))
        {
            return;
        }
        await _vm.LaunchSelectedAsync();
    }

        private void RowFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        _vm.ToggleFavoriteSelected();
    }

    private void RowDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        _vm.DeleteSelected();
    }

    private async void RowLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        await _vm.LaunchAsync();
    }

    private void BatchFavorite_Click(object sender, RoutedEventArgs e) => _vm.ToggleFavoriteSelected();

    private void BatchDelete_Click(object sender, RoutedEventArgs e) => _vm.DeleteSelected();

    private void ClearSelection_Click(object sender, RoutedEventArgs e) => _vm.ClearSelection();

    /// <summary>版本列表行尾的「修复」按钮：选中该版本并重新安装缺失文件。</summary>
    private async void RepairInstance_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        await _vm.CheckAndRepairAsync();
    }

    private void OpenDetail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InstanceRow row }) _vm.Selected = row;
        OpenDetailPage();
    }

    private void InstanceList_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        if (System.Windows.Input.Keyboard.Modifiers is System.Windows.Input.ModifierKeys.Control
            or System.Windows.Input.ModifierKeys.Shift) return;
        if (FindAncestor<Button>((DependencyObject)e.OriginalSource) is not null) return;
        if (ItemsControl.ContainerFromElement(InstanceList, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: InstanceRow row })
            return;
        _vm.Selected = row;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }

        private void InstanceList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_vm.Selected is not null) OpenDetailPage();
    }

    private void JavaPicker_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var auto = new MenuItem { Header = "自动选择（推荐）", IsCheckable = true, IsChecked = string.IsNullOrWhiteSpace(AppServices.Store.Settings.JavaPath) };
        auto.Click += (_, _) =>
        {
            AppServices.Store.Settings.JavaPath = "";
            AppServices.Store.Save();
            _vm.Reload();
        };
        menu.Items.Add(auto);
        var group = new MenuItem { Header = "检测到的 Java" };
        foreach (var runtime in AppServices.Java.Detect())
        {
            var item = new MenuItem
            {
                Header = $"Java {runtime.Major} · {runtime.Vendor}\n{runtime.Path}",
                IsCheckable = true,
                IsChecked = string.Equals(AppServices.Store.Settings.JavaPath, runtime.Path, StringComparison.OrdinalIgnoreCase),
            };
            var path = runtime.Path;
            item.Click += (_, _) =>
            {
                AppServices.Store.Settings.JavaPath = path;
                AppServices.Store.Save();
                _vm.Reload();
            };
            group.Items.Add(item);
        }
        if (group.Items.Count == 0) group.Items.Add(new MenuItem { Header = "未检测到 Java", IsEnabled = false });
        menu.Items.Add(group);
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private void FavoriteVersionsFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (InstanceList?.ItemsSource is null) return;
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(InstanceList.ItemsSource);
        if (view is null) return;
        view.Filter = OnlyFavoriteVersionsBox?.IsChecked == true
            ? o => o is InstanceRow row && row.Favorite
            : null;
        view.Refresh();
    }

    private void OpenDetailPage_Click(object sender, RoutedEventArgs e) => OpenDetailPage();

        private void OpenDetailPage()
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("instance-settings");

        private void OpenFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenFolder();

    private void Favorite_Click(object sender, RoutedEventArgs e) => _vm.ToggleFavorite();

    /// <summary>详情预览里的「⚙ 设置」：打开版本设置弹窗（版本设置 / 内容 / 管理），关闭后刷新主界面。</summary>
    private void OpenInstanceSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is null) return;
        // 版本设置改为独立页面（参照 HMCL 的版本设置），不再弹窗。
        AppServices.Store.Data.ActiveInstanceId = _vm.Selected.Instance.Id;
        AppServices.Store.Save();
        (Window.GetWindow(this) as MainWindow)?.NavigateTo("instance-settings");
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        var instance = _vm.Selected?.Instance;
        if (instance is null) return;
        try
        {
            var info = AppServices.Backups.Create(AppServices.Store, instance);
            MainWindow.ShowToast($"已创建备份：{info.Name}（{info.SizeText}）");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "备份失败", ex.Message);
        }
    }

    /// <summary>打开备份管理弹层：创建 / 恢复 / 删除都在里面完成。</summary>
    private void OpenBackupManager()
    {
        var instance = _vm.Selected?.Instance;
        if (instance is null || MainWindow.Current is null) return;
        MainWindow.Current.ShowModal(new BackupManagerView(AppServices.Store, instance), "备份管理");
    }

    /// <summary>版本目录是否就是它所属的游戏根目录（不隔离的已有 .minecraft），备份前提醒一下体积。</summary>
    private static bool IsSharedRoot(Instance instance)
    {
        try
        {
            var dir = System.IO.Path.GetFullPath(BackupService.InstanceDir(AppServices.Store, instance));
            var root = System.IO.Path.GetFullPath(
                Paths.OwnerGameDir(instance.Path, AppServices.Store.Settings.GameDir));
            var comparison = StringComparison.OrdinalIgnoreCase;
            return string.Equals(
                dir.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
                root.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
                comparison);
        }
        catch
        {
            return false;
        }
    }

        private void BrowseInstancePath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择版本存放位置" };
        if (dialog.ShowDialog() == true) _vm.NewPath = dialog.FolderName;
    }

    /* ---------------- 游戏目录 / 导入入口 ---------------- */

    private void CopyGameDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_vm.GameDirForClipboard);
            _vm.ShowStatus("游戏目录路径已复制到剪贴板。");
            MainWindow.ShowToast("游戏目录路径已复制到剪贴板。");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "复制路径", "复制路径失败：" + ex.Message);
        }
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e) => _vm.OpenGameDir();

    /// <summary>添加游戏目录：选文件夹后扫描 versions 下的所有版本，结果显示在页面顶部的提示条。</summary>
    private void AddGameDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择游戏目录（包含 versions 文件夹，或 .minecraft 的父目录）",
        };
        if (dialog.ShowDialog() != true) return;
        _vm.AddGameDirAndScan(dialog.FolderName);
    }

    /// <summary>
    /// 游戏目录下拉框每行行尾的 ✕：移除这一条目录记录（不一定是当前目录，只删记录不删文件）。
    /// ✕ 是 Button，鼠标按下时事件已经被 ButtonBase 标记为已处理，ComboBoxItem 不会顺带选中这一行；
    /// 这里再收一下下拉框，避免移除过程中弹确认框 / 重建列表时下拉还开着。
    /// </summary>
    private void RemoveGameDir_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: GameDirOption option }) return;
        e.Handled = true;
        GameDirCombo.IsDropDownOpen = false;
        _vm.RemoveGameDir(option);
    }

    /* ---------------- 新建面板：版本下拉 ---------------- */

    private async void RefreshVersions_Click(object sender, RoutedEventArgs e) => await _vm.RefreshVersionsAsync();

    private void ToggleManualVersion_Click(object sender, RoutedEventArgs e) => _vm.ToggleManualVersionInput();
}
