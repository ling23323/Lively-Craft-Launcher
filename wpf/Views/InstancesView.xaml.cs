using System.ComponentModel;
using System.IO;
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

    /// <summary>LCL_IMPORT_DIR QA 钩子是否已触发（进程内只导入一次，避免页面重新加载 / 多个版本页重复触发）。</summary>
    private static int _qaImportRequested;

    public InstancesView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new InstancesViewModel(store, sub);
        DataContext = _vm;
        JavaCombo.SelectionChanged += JavaCombo_SelectionChanged;
        Loaded += (_, _) =>
        {
            SyncJavaCombo();
            RunQaImportFromEnvironment();
        };

        // 顶部提示出现后 5 秒自动收起；新的提示会重新计时。
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(NoticeDurationSeconds) };
        _noticeTimer.Tick += NoticeTimer_Tick;
        _vm.PropertyChanged += Vm_PropertyChanged;

        // 版本列表默认按「版本分类」分组（可安装 Mod / 常规版本 / 错误的版本）；
        // 切换分组方式后改按「游戏目录」分组（分组标题就是目录路径）。
        ApplyGrouping();
        // 截图 / 冒烟脚本可通过 LCL_GROUP_MODE=class 直接打开「版本分类」分组。
        var groupModeEnv = Environment.GetEnvironmentVariable("LCL_GROUP_MODE");
        if (!string.IsNullOrWhiteSpace(groupModeEnv))
        {
            _vm.GroupMode = groupModeEnv.Trim().ToLowerInvariant() is "class" or "类型" or "版本分类"
                ? "版本分类"
                : "游戏目录";
        }

        ApplyListFilter();
    }

    /// <summary>
    /// 按当前分组方式重建分组描述：
    /// 「游戏目录」模式按 <see cref="InstanceRow.GameDir"/>（大小写不敏感，避免同一目录被拆成两组）；
    /// 「版本分类」模式按 <see cref="InstanceRow.ClassGroup"/>（可安装 Mod / 常规版本 / 错误的版本）。
    /// 只重建 GroupDescriptions，不动 Filter / SortDescriptions，切换分组时现有筛选与排序继续生效。
    /// </summary>
    private void ApplyGrouping()
    {
        if (CollectionViewSource.GetDefaultView(_vm.Instances) is not ListCollectionView view) return;
        view.GroupDescriptions.Clear();
        if (_vm.IsGroupByClass)
        {
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InstanceRow.ClassGroup)));
            return;
        }
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InstanceRow.GameDir))
        {
            // 路径大小写不敏感，避免同一个目录因大小写差异被拆成两组。
            StringComparison = StringComparison.OrdinalIgnoreCase,
        });
    }

    private void ApplyListFilter()
    {
        if (CollectionViewSource.GetDefaultView(_vm.Instances) is not ListCollectionView view) return;
        view.Filter = row => row is InstanceRow item && MatchesFilter(item);
        view.SortDescriptions.Clear();
        // 分类分组时先把 ClassGroupOrder 升序排在最前面，保证分组顺序稳定为
        // 可安装 Mod → 常规版本 → 错误的版本，再叠加用户选择的排序。
        if (_vm.IsGroupByClass)
        {
            view.SortDescriptions.Add(new SortDescription(nameof(InstanceRow.ClassGroupOrder), ListSortDirection.Ascending));
        }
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
        // 有版本但当前搜索 / 收藏筛选匹配 0 条：显示「没有匹配的版本」空态，而不是一片空白。
        NoMatchRoot.Visibility = view.Count == 0 && !_vm.ShowEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool MatchesFilter(InstanceRow row)
    {
        // 「仅看收藏」与搜索同时生效：两个条件都满足才显示这一行。
        if (OnlyFavoriteVersionsBox?.IsChecked == true && !row.Favorite) return false;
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
        if (e.PropertyName == nameof(InstancesViewModel.GroupMode))
        {
            // 切换分组方式：重建 GroupDescriptions，再按新模式重排（分类模式要补上 ClassGroupOrder 排序键）。
            ApplyGrouping();
            ApplyListFilter();
            return;
        }
        if (e.PropertyName == nameof(InstancesViewModel.ShowEmpty))
        {
            // 列表整体重建（新增 / 删除 / 导入 / 切收藏页）后同步数量与「没有匹配的版本」空态。
            ApplyListFilter();
            return;
        }
        if (e.PropertyName is nameof(InstancesViewModel.JavaOptions) or nameof(InstancesViewModel.SelectedJavaIndex))
        {
            // Java 选项异步检测完成后强制同步一次下拉框选中项（自定义 ComboBox 模板纯绑定不可靠）。
            Dispatcher.BeginInvoke(new Action(SyncJavaCombo));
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

    private void SyncJavaCombo()
    {
        if (JavaCombo is null || _vm.JavaOptions.Count == 0) return;
        var index = _vm.SelectedJavaIndex;
        if (index >= 0 && JavaCombo.SelectedIndex != index) JavaCombo.SelectedIndex = index;
    }

    private void JavaCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (JavaCombo?.SelectedIndex is int index && index >= 0)
        {
            _vm.SelectedJavaIndex = index;
        }
    }

    /// <summary>
    /// QA / 截图辅助：设置 LCL_IMPORT_DIR 指向 .minecraft、versions、Prism / MultiMC 实例目录，
    /// 或 Modrinth App profile / profiles 目录时，
    /// 版本页加载后自动调用一次 <see cref="InstancesViewModel.ImportVersions"/>（等价于点「导入版本…」），
    /// 供自动化验证导入结果；不设置该环境变量时完全不影响正常路径。
    /// </summary>
    private void RunQaImportFromEnvironment()
    {
        var dir = Environment.GetEnvironmentVariable("LCL_IMPORT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;
        if (Interlocked.CompareExchange(ref _qaImportRequested, 1, 0) != 0) return;
        _vm.ImportVersions(dir.Trim());
    }

    /// <summary>当前在版本页选中的版本（主窗口拖拽导入时使用）。</summary>
    public Instance? SelectedInstance => _vm.Selected?.Instance;

    /// <summary>导入 / 检测后刷新版本列表与模组列表。</summary>
    public void RefreshData() => _vm.RefreshFromStore();

    private void New_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateTo("download");

    /// <summary>
    /// 版本列表多选同步：Extended 模式下 SelectedItems 可能有多行，交给 ViewModel 统一记录。
    /// 只在单选时主动同步详情，避免程序化设置 SelectedItem 清空 Extended 模式下的多选。
    /// </summary>
    private void InstanceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list) return;
        var rows = list.SelectedItems.Cast<InstanceRow>().ToList();
        _vm.SyncSelection(rows);
        _vm.Selected = rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>
    /// 卡片网格的键盘操作：Ctrl+A 全选（WPF ListBox 默认不支持，这里补上）；
    /// Delete 删除选中的版本（与批量操作条上的「删除」共用带「删除游戏文件」勾选项的确认框；默认只删记录）。
    /// </summary>
    private void InstanceList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox list) return;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            list.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            _vm.DeleteSelected();
        }
    }

    /// <summary>
    /// 右键菜单打开时把菜单的 DataContext 对齐到当前版本行：
    /// DataTemplate 里的 ContextMenu 不一定能继承到最新行，
    /// 这里与下载页的做法一致显式修正，保证菜单项的 Tag / IsEnabled 绑定拿到当前版本。
    /// </summary>
    private void InstanceList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement source) return;
        var row = source.DataContext as InstanceRow;
        var node = e.OriginalSource as DependencyObject;
        while (node is System.Windows.Media.Visual current)
        {
            if (current is FrameworkElement { ContextMenu: { } menu })
            {
                menu.DataContext = row;
                return;
            }
            node = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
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
        // 行内按钮 / 卡片 / 右键菜单都只删除这一行，避免多选状态下误删其它已选版本；确认框里可勾选一并删除游戏文件。
        _vm.DeleteInstance(row);
    }

    private async void RowLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        await _vm.LaunchAsync();
    }

    /* ---------------- 版本行右键菜单 ---------------- */

    /// <summary>右键菜单「设为当前版本」：写入活动版本并刷新列表。</summary>
    private void RowSetActive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.SetActiveInstance(row);
    }

    /// <summary>右键菜单「打开版本目录」：目录不存在时由 PageUi.OpenFolder 创建后再打开。</summary>
    private void RowOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        _vm.OpenFolder();
    }

    /// <summary>
    /// 右键菜单「复制版本目录」：把 <see cref="PageUi.InstanceDir"/> 解析出的完整路径写入剪贴板；
    /// 不要求目录已存在（方便把路径贴到资源管理器或其它工具里定位）。
    /// </summary>
    private void RowCopyFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        var dir = PageUi.InstanceDir(AppServices.Store, row.Instance);
        try
        {
            Clipboard.SetText(dir);
            MainWindow.ShowToast($"已复制版本目录：{PageUi.ShortPath(dir, 64)}");
        }
        catch (Exception ex)
        {
            // 剪贴板被其它程序占用时 SetText 会抛 COMException：给出明确失败提示，不静默。
            MainWindow.ShowToast($"复制版本目录失败：{ex.Message}", warning: true);
        }
    }

    /// <summary>卡片上的「版本设置」：设为当前版本后打开该版本的设置页。</summary>
    private void RowOpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        OpenDetailPage();
    }

    /// <summary>右键菜单「打开 Mod 目录」：没有 mods 目录时先创建再打开。</summary>
    private void RowOpenModsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        _vm.OpenModsFolder();
    }

    /// <summary>右键菜单「备份当前版本」：与卡片操作共用同一段备份逻辑。</summary>
    private void RowBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        BackupInstance(row.Instance);
    }

    /// <summary>右键菜单「备份与恢复…」：用当前版本打开备份管理弹层（查看 / 恢复 / 删除已有备份）。</summary>
    private void RowBackupManager_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        OpenBackupManager(row.Instance);
    }

    /// <summary>右键菜单「克隆版本」：共享游戏根目录的版本由 ViewModel 拒绝并给出提示。</summary>
    private async void RowClone_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        await _vm.CloneInstanceAsync(row);
    }

    /// <summary>
    /// 右键菜单「导出整合包」：与版本设置「导出」分区使用同一个 <see cref="ModpackExporter"/> 入口，
    /// 版本设置页的导出处理器是私有方法且依赖页面状态，这里复用底层服务并在版本页直接完成导出。
    /// </summary>
    private async void RowExportModpack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        var instance = row.Instance;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出整合包",
            Filter = "Modrinth 整合包 (*.mrpack)|*.mrpack",
            FileName = $"{Paths.SafeFolderName(instance.Name)}-{Paths.SafeFolderName(instance.Version, "version")}.mrpack",
            DefaultExt = ".mrpack",
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            // 导出期间把进度写进页面状态文字（与版本设置页一致）。
            var progress = new Progress<string>(text => _vm.ShowStatus("导出整合包：" + text));
            var result = await ModpackExporter.ExportAsync(AppServices.Store, instance, dialog.FileName, progress);
            if (!result.Ok)
            {
                _vm.ShowStatus(result.Error ?? "导出整合包失败。");
                MessageDialog.Show(Window.GetWindow(this), "导出整合包", result.Error ?? "导出整合包失败。");
                return;
            }

            var extra = result.ManualFiles.Count > 0
                ? $"\n\n{result.ManualFiles.Count} 个文件无法在 Modrinth 找到，已放进 overrides 一起打包。"
                : "";
            _vm.ShowStatus("已导出整合包：" + result.Path);
            MessageDialog.Show(Window.GetWindow(this), "导出整合包",
                $"已导出整合包：\n{result.Path}\n\nModrinth 索引文件：{result.IndexedFiles} 个，覆盖文件：{result.OverrideFiles} 个。{extra}");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "导出整合包", "导出整合包失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 右键菜单「导出启动脚本」：与版本设置「导出」分区复用 <see cref="LauncherService.ExportLaunchScriptAsync"/>，
    /// 脚本里包含账户令牌，导出前必须确认；结果用状态文字 / Toast 反馈，不再弹第二个阻塞对话框。
    /// </summary>
    private async void RowExportLaunchScript_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        var instance = row.Instance;

        var account = AppServices.Store.ActiveAccount;
        if (account is null)
        {
            _vm.ShowStatus("请先在账户页添加账户，再导出启动脚本。");
            MainWindow.ShowToast("请先在账户页添加账户，再导出启动脚本。", warning: true);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出启动脚本",
            Filter = "批处理脚本 (*.bat;*.cmd)|*.bat;*.cmd|所有文件 (*.*)|*.*",
            FileName = Paths.SafeFolderName(instance.Name) + ".bat",
            DefaultExt = ".bat",
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "导出启动脚本",
                "脚本包含当前账户的登录令牌，请勿分享给他人。继续？", "导出", "取消"))
        {
            return;
        }

        try
        {
            _vm.ShowStatus("正在准备启动脚本…");
            var progress = new Progress<LaunchProgress>(p => _vm.ShowStatus("准备启动脚本：" + p.Detail));
            var result = await AppServices.Launcher.ExportLaunchScriptAsync(
                instance, account, dialog.FileName, progress);
            if (!result.Ok)
            {
                var error = result.Error ?? "导出启动脚本失败。";
                _vm.ShowStatus(error);
                MainWindow.ShowToast(error, warning: true);
                return;
            }

            _vm.ShowStatus("已导出启动脚本：" + result.Path);
            MainWindow.ShowToast("已导出启动脚本（包含账户令牌，请勿分享）");
        }
        catch (Exception ex)
        {
            var error = "导出启动脚本失败：" + ex.Message;
            _vm.ShowStatus(error);
            MainWindow.ShowToast(error, warning: true);
        }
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

    /// <summary>
    /// 双击卡片进入版本设置页（原有交互）。卡片之间的空隙 / 分组标题不算，避免双击空白处
    /// 误打开上一次选中的版本。
    /// </summary>
    private void InstanceList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(InstanceList, (DependencyObject)e.OriginalSource)
            is not ListBoxItem { DataContext: InstanceRow row })
        {
            return;
        }
        _vm.Selected = row;
        OpenDetailPage();
    }


    private void FavoriteVersionsFilter_Changed(object sender, RoutedEventArgs e)
    {
        // 「仅看收藏」与搜索都走同一个 Filter 判定（见 MatchesFilter），
        // 否则打开收藏筛选会把搜索条件覆盖掉，两种分组模式下的表现也不一致。
        ApplyListFilter();
    }

    /// <summary>「没有匹配的版本」空态里的「清空搜索与筛选」：重置搜索词并关闭「仅看收藏」。</summary>
    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        OnlyFavoriteVersionsBox.IsChecked = false;
        _vm.SearchText = "";
        ApplyListFilter();
    }

    /// <summary>
    /// 打开当前选中版本的独立设置页。版本设置页按 store.ActiveInstance 取实例，
    /// 所以先把这个版本设为当前版本（与「⚙ 设置」按钮的行为一致），否则会打开别的版本。
    /// </summary>
    private void OpenDetailPage()
    {
        if (_vm.Selected is null) return;
        AppServices.Store.Data.ActiveInstanceId = _vm.Selected.Instance.Id;
        AppServices.Store.Save();
        (Window.GetWindow(this) as MainWindow)?.NavigateTo("instance-settings");
    }

    /// <summary>备份指定版本：卡片操作与右键菜单「备份当前版本」共用。</summary>
    private void BackupInstance(Instance? instance)
    {
        if (instance is null) return;
        try
        {
            var info = AppServices.Backups.Create(AppServices.Store, instance);
            MainWindow.ShowToast($"已创建备份：{info.Name}（{info.SizeText}）");
            _vm.ShowStatus($"已备份「{instance.Name}」：{info.Name}（{info.SizeText}）");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "备份失败", ex.Message);
        }
    }

    /// <summary>
    /// 打开「备份与恢复」弹层：版本目录不存在时给出明确提示（备份与恢复都依赖该目录），
    /// 否则用 <see cref="MainWindow.ShowModal"/> 显示模态卡片；恢复成功后刷新版本列表，
    /// 让模组数量等展示同步（恢复只改版本目录里的文件，不改实例记录）。
    /// </summary>
    private void OpenBackupManager(Instance? instance)
    {
        if (instance is null)
        {
            _vm.ShowStatus("没有可管理的版本。");
            return;
        }

        var dir = BackupService.InstanceDir(AppServices.Store, instance);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            var message = $"版本「{instance.Name}」的目录不存在，无法管理备份：\n{dir}\n\n"
                + "请先确认版本文件是否还在，或重新安装这个版本后再试。";
            _vm.ShowStatus($"版本「{instance.Name}」的目录不存在，无法管理备份。");
            MessageDialog.Show(Window.GetWindow(this), "备份与恢复", message);
            return;
        }

        var view = new BackupManagerView(AppServices.Store, instance);
        view.Restored += _ =>
        {
            // 先刷新版本列表（模组数量等可能随恢复变化），再把恢复结果写进页面状态。
            RefreshData();
            _vm.ShowStatus($"已从备份恢复「{instance.Name}」，版本列表已刷新。");
        };

        var main = MainWindow.Current ?? Window.GetWindow(this) as MainWindow;
        if (main is null || !main.ShowModal(view, "备份与恢复"))
        {
            var error = "无法打开备份与恢复窗口。";
            _vm.ShowStatus(error);
            MainWindow.ShowToast(error, warning: true);
        }
    }

    /* ---------------- 游戏目录 / 导入入口 ---------------- */

    private void OpenGameDir_Click(object sender, RoutedEventArgs e) => _vm.OpenGameDir();

    /// <summary>
    /// 「导入版本…」：选择 .minecraft 目录（或其中的 versions 目录）、Prism / MultiMC 实例目录，
    /// 或 Modrinth App profile / profiles 目录后，把里面已有的版本 / 配置登记到版本列表；
    /// 扫描 / 提示逻辑都在 ViewModel 里，不复制任何文件。
    /// Prism / MultiMC 实例按共享根导入（mods / config / saves / options.txt 沿用实例目录）；
    /// Modrinth App profile 按共享 profile 目录导入（保留当前游戏目录，首次使用需「检查并修复」补全版本文件）。
    /// </summary>
    private void ImportVersions_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择已有 .minecraft 目录、其中的 versions 目录、Prism / MultiMC 实例目录，或 Modrinth App profile / profiles 目录",
        };
        if (dialog.ShowDialog() != true) return;
        _vm.ImportVersions(dialog.FolderName);
    }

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
    /// ✕ 只出现在下拉项里（见 InstancesView.xaml 的 ItemContainerStyle），不会显示在收起状态的选中框中。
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

}
