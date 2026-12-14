using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class HomeView : UserControl
{
    private readonly HomeViewModel _vm;

    public HomeView(Store store)
    {
        InitializeComponent();
        _vm = new HomeViewModel(store);
        DataContext = _vm;
    }

    public void Refresh() => _vm.Refresh();

    /// <summary>页面重新进入可视树时刷新最近存档 / 最近服务器（游戏里新建世界、添加服务器后回来即可看到）。</summary>
    private void HomeView_Loaded(object sender, RoutedEventArgs e) => _vm.Refresh();

    private async void Launch_Click(object sender, RoutedEventArgs e)
    {
        await _vm.LaunchAsync();
        _vm.RefreshGameState();
    }

    private void StopGame_Click(object sender, RoutedEventArgs e) => _vm.StopGame();

    private void CancelLaunch_Click(object sender, RoutedEventArgs e) => _vm.CancelLaunch();

    private async void Recent_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: RecentInstanceVm row }) return;
        var store = AppServices.Store;
        var instance = store.Instances.FirstOrDefault(i => i.Name == row.Name);
        if (instance is null) return;
        // 点击最近版本直接启动对应游戏（不再只是跳到版本页）
        await _vm.LaunchInstanceAsync(instance);
    }

    private void OpenInstance_Click(object sender, RoutedEventArgs e)
    {
        var main = Window.GetWindow(this) as MainWindow;
        main?.NavigateTo("instances");
    }

    /// <summary>「版本设置」：跳到当前（活动）版本的设置页；没有版本时按钮已禁用，这里再兜底。</summary>
    private void OpenInstanceSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.HasInstance) return;
        (Window.GetWindow(this) as MainWindow)?.NavigateTo("instance-settings");
    }

    private void OpenInstances_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("instances");

    /// <summary>
    /// 右上角账户卡片：有账户 → 打开账户页；没有账户 → 在主窗口内置模态层里弹出「添加账户」选择器，
    /// 添加成功后立即刷新卡片（不必等切页）。
    /// </summary>
    private async void Account_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm.HasAccount)
        {
            (Window.GetWindow(this) as MainWindow)?.NavigateTo("accounts");
            return;
        }

        var added = await AccountPrompt.EnsureAccountAsync(AppServices.Store, Window.GetWindow(this));
        if (added is null) return;
        _vm.Refresh();
    }

    /* 最近存档 / 最近服务器：整行点击直接启动，不再只是跳到游戏页 */

    private async void RecentSave_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: RecentSaveRow row }) return;
        await _vm.LaunchRecentSave(row);
    }

    private async void RecentServer_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: RecentServerRow row }) return;
        await _vm.LaunchRecentServer(row.Entry);
    }

    /// <summary>「↻」：重新扫描 saves 目录与服务器列表（同时刷新账户 / 最近版本）。</summary>
    private void RefreshRecent_Click(object sender, RoutedEventArgs e) => _vm.Refresh();

    /* 「查看全部」：跳到对应的游戏页（单人存档 / 服务器列表） */

    private void OpenSaves_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateTo("saves");
    private void OpenServers_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateTo("servers");
}
