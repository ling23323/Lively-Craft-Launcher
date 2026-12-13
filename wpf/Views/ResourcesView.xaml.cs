using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    public void RefreshData() => _vm.ReloadInstances();

        private void Refresh_Click(object sender, RoutedEventArgs e) => Search_Click(sender, e);

    private async void Search_Click(object sender, RoutedEventArgs e) => await _vm.SearchAsync();

    private async void Reset_Click(object sender, RoutedEventArgs e) => await _vm.ResetAsync();

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await _vm.SearchAsync();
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

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenInstanceFolder();
}
