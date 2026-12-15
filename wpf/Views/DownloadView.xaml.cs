using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class DownloadView : UserControl
{
    private readonly DownloadViewModel _vm;
    private readonly Store _store;
    private bool _loaded;
    /// <summary>最近一次右键 / 键盘唤出菜单的版本行，供「复制版本号」兜底取数据。</summary>
    private VersionRow? _contextRow;

    public DownloadView(Store store, string sub)
    {
        InitializeComponent();
        _store = store;
        _vm = new DownloadViewModel(store, sub);
        DataContext = _vm;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        await _vm.LoadAsync();
        // 开发 / 截图辅助：LCL_DOWNLOAD_VERSION=26.4&LCL_DOWNLOAD_LOADER=fabric 直接打开安装面板。
        var presetVersion = Environment.GetEnvironmentVariable("LCL_DOWNLOAD_VERSION");
        if (!string.IsNullOrWhiteSpace(presetVersion))
        {
            var row = _vm.Versions.FirstOrDefault(v => string.Equals(v.Id, presetVersion.Trim(), StringComparison.OrdinalIgnoreCase));
            if (row is not null)
            {
                _vm.SelectedVersion = row;
                var presetLoader = Environment.GetEnvironmentVariable("LCL_DOWNLOAD_LOADER");
                if (!string.IsNullOrWhiteSpace(presetLoader))
                {
                    var loader = _vm.LoaderOptions.FirstOrDefault(o =>
                        string.Equals(o.Key, presetLoader.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (loader is not null) _vm.SelectedLoader = loader;
                }
            }
        }
    }

    /// <summary>Shell 复用页面时刷新已安装标记 / 版本名冲突。</summary>
    public void RefreshData() => _vm.RefreshInstalledState();

    private void OpenResourceSources_Click(object sender, RoutedEventArgs e)
        => MainWindow.Current?.ShowModal(new ResourceSourcesView(_store), "资源来源");

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _vm.LoadAsync(forceRefresh: true);

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _vm.SelectedVersion = null;
    }

    private void SelectLoader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LoaderOption option }) _vm.SelectedLoader = option;
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        // 加载器已在面板里选择，点击开始安装直接安装。
        await _vm.InstallAsync();
    }

    /// <summary>安装面板的「取消」：协作式取消当前下载 / 安装。</summary>
    private void CancelInstall_Click(object sender, RoutedEventArgs e) => _vm.CancelInstall();

    /// <summary>版本行右侧按钮：未安装直接安装；已安装则把对应实例设为当前版本并跳到「版本」页。</summary>
    private async void VersionRowAction_Click(object sender, RoutedEventArgs e)
        => await OpenOrInstallAsync(RowFrom(sender));

    private async Task OpenOrInstallAsync(VersionRow? row)
    {
        if (row is null) return;
        if (await _vm.OpenOrInstallAsync(row))
        {
            (Window.GetWindow(this) as MainWindow)?.NavigateTo("instances");
        }
    }

    /// <summary>右键菜单「复制版本号」：把版本号写入剪贴板并提示。</summary>
    private void CopyVersionId_Click(object sender, RoutedEventArgs e)
    {
        var row = RowFrom(sender);
        if (row is null) return;
        try
        {
            Clipboard.SetText(row.Id);
            MainWindow.ShowToast($"已复制版本号：{row.Id}");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "复制版本号", "复制失败：" + ex.Message);
        }
    }

    /// <summary>空态里的「清空搜索」：直接清空搜索框，列表实时恢复。</summary>
    private void ClearSearch_Click(object sender, RoutedEventArgs e) => _vm.SearchText = "";

    /// <summary>常用版本快捷筛选：点一下在列表里筛出该版本，再点一次取消。</summary>
    private void CommonVersion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string version }) _vm.ToggleCommonVersion(version);
    }

    /// <summary>
    /// 右键 / 键盘唤出菜单时把菜单的 DataContext 对齐到当前版本行：
    /// 列表虚拟化回收容器后，DataTemplate 里的 ContextMenu 不一定能继承到最新行，这里显式修正。
    /// </summary>
    private void VersionList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var row = (e.OriginalSource as FrameworkElement)?.DataContext as VersionRow;
        _contextRow = row;
        var node = e.OriginalSource as DependencyObject;
        while (node is Visual current)
        {
            if (current is FrameworkElement { ContextMenu: { } menu } && !ReferenceEquals(menu.DataContext, row))
            {
                menu.DataContext = row;
                break;
            }
            node = VisualTreeHelper.GetParent(current);
        }
    }

    /// <summary>从按钮 / 右键菜单项取回所在版本行：优先 Tag，其次 DataContext，最后用右键时记下的行兜底。</summary>
    private VersionRow? RowFrom(object sender)
        => sender switch
        {
            FrameworkElement { Tag: VersionRow row } => row,
            FrameworkElement { DataContext: VersionRow row } => row,
            _ => _contextRow,
        };
}
