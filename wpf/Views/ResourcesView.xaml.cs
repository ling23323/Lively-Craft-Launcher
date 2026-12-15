using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class ResourcesView : UserControl
{
    private readonly ResourcesViewModel _vm;
    private bool _loaded;

    public ResourcesView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new ResourcesViewModel(store, sub);
        DataContext = _vm;
        // 多个下载页各有一套同名分段按钮：按页面生成唯一 GroupName，避免 Shell 缓存页面之间互相取消选中。
        var sourceGroup = "ResourceSource_" + Guid.NewGuid().ToString("N");
        SourceAllButton.GroupName = sourceGroup;
        SourceCurseForgeButton.GroupName = sourceGroup;
        SourceModrinthButton.GroupName = sourceGroup;
        Loaded += OnLoaded;
        // Shell 复用页面：重新可见时对齐「设置 → 下载 → 资源平台」里最新的来源（其它下载页 / 设置页可能改过）。
        IsVisibleChanged += OnVisibleChanged;
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) _vm.SyncSourceFromSettings();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 每次重新加载都对齐来源；首次加载时这里不改变来源（构造函数已按设置初始化）。
        _vm.SyncSourceFromSettings();
        if (_loaded) return;
        _loaded = true;
        await _vm.SearchAsync();
    }

    /// <summary>Shell 复用页面时刷新目标版本列表（新建 / 删除版本后保持一致）。</summary>
    public void RefreshData() => _vm.Refresh();

    private void Refresh_Click(object sender, RoutedEventArgs e) => Search_Click(sender, e);

    private async void Search_Click(object sender, RoutedEventArgs e) => await _vm.SearchAsync();

    private async void Reset_Click(object sender, RoutedEventArgs e) => await _vm.ResetAsync();

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await _vm.SearchAsync();
    }

    /// <summary>展开版本下拉：清空上次的搜索词，等弹层显示后把焦点放到搜索框并滚动到当前选中版本。</summary>
    private void VersionFilterToggle_Checked(object sender, RoutedEventArgs e)
    {
        _vm.PrepareVersionPicker();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (!VersionFilterPopup.IsOpen) return;
                VersionSearchBox.Focus();
                if (VersionFilterList.SelectedItem is { } selected) VersionFilterList.ScrollIntoView(selected);
            }
            catch
            {
                // 弹层刚打开就关闭时元素可能尚未就绪，忽略即可。
            }
        }), DispatcherPriority.Input);
    }

    /// <summary>版本下拉搜索框：回车应用（精确匹配 → 第一个匹配 → 按输入值筛选），Esc 关闭弹层。</summary>
    private void VersionSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            VersionFilterToggle.IsChecked = false;
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _vm.CommitVersionSearch();
        VersionFilterToggle.IsChecked = false;
    }

    /// <summary>版本弹层内任意位置按 Esc 都关闭弹层，并把焦点还给版本筛选按钮。</summary>
    private void VersionFilterPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        VersionFilterToggle.IsChecked = false;
        VersionFilterToggle.Focus();
    }

    /// <summary>
    /// 版本下拉列表鼠标点选：选中项已通过 SelectedVersionOption 双向绑定应用并触发重搜，
    /// 这里只负责关闭弹层；分组标题不可点（IsHitTestVisible=False），点到滚动条等位置不处理。
    /// </summary>
    private void VersionFilterList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not VersionFilterOption { IsGroupHeader: false } option) return;
        if (!ReferenceEquals(_vm.SelectedVersionOption, option)) _vm.SelectedVersionOption = option;
        VersionFilterToggle.IsChecked = false;
    }

    /// <summary>版本下拉列表键盘操作：Esc 关闭；回车应用当前高亮项。</summary>
    private void VersionFilterList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            VersionFilterToggle.IsChecked = false;
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        if (VersionFilterList.SelectedItem is not VersionFilterOption { IsGroupHeader: false } option) return;
        if (!ReferenceEquals(_vm.SelectedVersionOption, option)) _vm.SelectedVersionOption = option;
        VersionFilterToggle.IsChecked = false;
        e.Handled = true;
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProjectRow row }) await _vm.InstallAsync(row);
    }

    private void Detail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProjectRow row }) return;
        // 资源详情改为主窗口内的模态卡片，不再新开窗口。
        ResourceDetailView.Show(row.Project, row.Kind, _vm.SelectedInstance);
    }

    private async void ImportModPack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择整合包",
            Filter = "整合包 (*.mrpack;*.zip)|*.mrpack;*.zip|Modrinth 整合包 (*.mrpack)|*.mrpack|压缩包 (*.zip)|*.zip",
        };
        if (dialog.ShowDialog() != true) return;
        await _vm.ImportExistingModPackAsync(dialog.FileName);
    }

    /// <summary>
    /// 导入本地资源包 / 光影：多选 .zip 后复制到启动器当前活动版本的 resourcepacks / shaderpacks 目录
    /// （版本隔离的版本用独立版本目录，共用游戏根目录的版本写到游戏根目录）。
    /// 复制在 ViewModel 里交给后台线程，这里只负责选文件与非阻塞 Toast 反馈。
    /// </summary>
    private async void ImportLocalPack_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.ShowImportLocalPack) return;
        var isShader = _vm.Kind == "shader";
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = isShader ? "选择要导入的光影" : "选择要导入的资源包",
            Filter = isShader ? "光影 (*.zip)|*.zip" : "资源包 (*.zip)|*.zip",
            Multiselect = true,
        };
        if (dialog.ShowDialog() != true) return;
        var result = await _vm.ImportLocalPacksAsync(dialog.FileNames);
        if (result is null) return;
        MainWindow.ShowToast(result.ToastText, warning: result.HasProblems);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenInstanceFolder();
}
