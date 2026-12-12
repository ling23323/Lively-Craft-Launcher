using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class DownloadView : UserControl
{
    private readonly DownloadViewModel _vm;
    private readonly Store _store;
    private bool _loaded;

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
    }

    /// <summary>Shell 复用页面时刷新已安装标记 / 版本名冲突。</summary>
    public void RefreshData() => _vm.RefreshInstalledState();

    private void OpenResourceSources_Click(object sender, RoutedEventArgs e)
        => MainWindow.Current?.ShowModal(new ResourceSourcesView(_store), "资源来源");

    private void OpenTasks_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("download-tasks");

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
        if (!_vm.IsInstalled && MainWindow.Current is { } host)
        {
            var view = new LoaderChoiceView(_vm.LoaderOptions, _vm.SelectedLoader, _vm.SelectedTitle);
            if (!InAppDialog.TryShowBlocking(host, view, "选择加载器", out var result) || result is not true)
                return;
            if (view.SelectedLoader is { } loader) _vm.SelectedLoader = loader;
        }
        await _vm.InstallAsync();
    }

    /// <summary>安装面板的「取消」：协作式取消当前下载 / 安装。</summary>
    private void CancelInstall_Click(object sender, RoutedEventArgs e) => _vm.CancelInstall();
}
