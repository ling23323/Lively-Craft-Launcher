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
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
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
