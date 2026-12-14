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

    /// <summary>右侧详情面板宽度（与 InstancesView.xaml 里 DetailColumn 的初始宽度保持一致）。</summary>
    private const double DetailPanelWidth = 310;

    /// <summary>
    /// 内容区宽度低于该值时收起右侧详情面板，让卡片网格占满整行。
    /// 阈值按「左侧卡片区要同时放得下工具栏」估算：页面留白 48 + 左栏右边距 18 + 详情列 310 + 左栏内边距 18
    /// 之外还要给分组方式 / 仅看收藏 / 搜索 / 排序这一排控件留出约 600 宽，所以约 1020。
    /// 窗口 1600 宽（内容区约 1364）时详情面板正常显示，左侧正好一行 3 张 300 宽的卡片。
    /// </summary>
    private const double DetailPanelCollapseWidth = 1020;

    private readonly InstancesViewModel _vm;
    private readonly DispatcherTimer _noticeTimer;

    public InstancesView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new InstancesViewModel(store, sub);
        DataContext = _vm;
        JavaCombo.SelectionChanged += JavaCombo_SelectionChanged;
        Loaded += (_, _) => SyncJavaCombo();

        // 窄窗口自适应：内容区变窄时收起右侧详情面板，避免固定 300 宽的卡片被横向裁掉。
        SizeChanged += (_, e) => UpdateDetailPanel(e.NewSize.Width);
        Loaded += (_, _) => UpdateDetailPanel(ActualWidth);

        // 顶部提示出现后 5 秒自动收起；新的提示会重新计时。
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(NoticeDurationSeconds) };
        _noticeTimer.Tick += NoticeTimer_Tick;
        _vm.PropertyChanged += Vm_PropertyChanged;

        // 版本列表默认按「游戏目录」分组（分组标题就是目录路径）；
        // 切换分组方式后改按「版本分类」分组（可安装 Mod / 常规版本 / 错误的版本）。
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
    /// 右侧详情面板的响应式显隐：宽窗口（内容区 ≥ 1020）固定显示 310 宽的详情列，
    /// 1600 宽窗口时左侧正好一行 3 张卡片；窄窗口把详情列宽度收为 0 并隐藏面板，
    /// 让卡片网格占满整行、正常换行（否则左侧工具栏和固定 300 宽的卡片会被横向裁掉）。
    /// </summary>
    private void UpdateDetailPanel(double width)
    {
        if (DetailColumn is null || DetailPanel is null) return;
        // 只有确实选中卡片时才为详情列留空间，避免未选中时右侧出现一块空白。
        var show = width >= DetailPanelCollapseWidth && _vm.ShowDetail;
        DetailPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailColumn.Width = new GridLength(show ? DetailPanelWidth : 0);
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
        _vm.Selected = rows.Count == 1 ? rows[0] : null;
        UpdateDetailPanel(ActualWidth);
    }

    /// <summary>
    /// 卡片网格的键盘操作：Ctrl+A 全选（WPF ListBox 默认不支持，这里补上）；
    /// Delete 删除选中的版本（与批量操作条上的「删除」共用确认框，只删记录不删文件）。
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
        // 行内按钮 / 右键菜单都只删除这一行，避免多选状态下误删其它已选版本。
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

    /// <summary>右键菜单「打开 Mod 目录」：没有 mods 目录时先创建再打开。</summary>
    private void RowOpenModsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        _vm.OpenModsFolder();
    }

    /// <summary>右键菜单「备份当前版本」：与详情面板「备份版本」共用同一段备份逻辑。</summary>
    private void RowBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceRow row }) return;
        _vm.Selected = row;
        BackupInstance(row.Instance);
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
            // 导出期间把进度写进版本详情面板的状态文字（与版本设置页一致）。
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

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenFolder();

    private void Favorite_Click(object sender, RoutedEventArgs e) => _vm.ToggleFavorite();

    /// <summary>详情预览里的「⚙ 设置」：打开版本设置页（版本设置 / 内容 / 管理），关闭后刷新主界面。</summary>
    private void OpenInstanceSettings_Click(object sender, RoutedEventArgs e) => OpenDetailPage();

    private void Backup_Click(object sender, RoutedEventArgs e) => BackupInstance(_vm.Selected?.Instance);

    /// <summary>备份指定版本：详情面板「备份版本」与右键菜单「备份当前版本」共用。</summary>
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

        private void BrowseInstancePath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择版本存放位置" };
        if (dialog.ShowDialog() == true) _vm.NewPath = dialog.FolderName;
    }

    /* ---------------- 游戏目录 / 导入入口 ---------------- */

    private void OpenGameDir_Click(object sender, RoutedEventArgs e) => _vm.OpenGameDir();

    /// <summary>
    /// 「导入版本…」：选择 .minecraft 目录（或其中的 versions 目录）后，
    /// 把里面已有的版本登记到版本列表；扫描 / 提示逻辑都在 ViewModel 里，不复制任何文件。
    /// </summary>
    private void ImportVersions_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择已有 .minecraft 目录（或其中的 versions 目录）",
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

    /* ---------------- 新建面板：版本下拉 ---------------- */

    private async void RefreshVersions_Click(object sender, RoutedEventArgs e) => await _vm.RefreshVersionsAsync();

    private void ToggleManualVersion_Click(object sender, RoutedEventArgs e) => _vm.ToggleManualVersionInput();
}
