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
        // 拖拽处理器只挂一次：页面被导航缓存后会反复 Loaded，每次重挂会累积闭包并让回调重复执行。
        AttachModuleDragHandlers();
        Loaded += (_, _) => ApplySavedLayout();
    }

    private global::System.Windows.UIElement? _dragModule;
    private global::System.Windows.Point _dragStart;

    /// <summary>按住 Alt 拖动首页卡片可调整模块顺序（本次运行内生效）。</summary>
    /// <summary>把保存的模块顺序应用到主页（只重排带 Tag 的卡片）。</summary>
    private void ApplySavedLayout()
    {
        var order = _vm.HomeModuleOrder;
        if (order.Count == 0) return;
        var tagged = HomeModules.Children.OfType<global::System.Windows.FrameworkElement>()
            .Where(e => e.Tag is string).ToList();
        var ordered = new List<global::System.Windows.UIElement>();
        foreach (var key in order)
        {
            var match = tagged.FirstOrDefault(e => string.Equals(e.Tag as string, key, StringComparison.Ordinal));
            if (match is not null) ordered.Add(match);
        }
        foreach (var element in tagged)
        {
            if (!ordered.Contains(element)) ordered.Add(element);
        }
        // 仅移动带 Tag 的卡片，保留其它卡片（标题、空态）的相对位置。
        var slots = HomeModules.Children.Cast<global::System.Windows.UIElement>()
            .Select((child, index) => (child, index))
            .Where(x => x.child is global::System.Windows.FrameworkElement { Tag: string })
            .Select(x => x.index).ToList();
        for (var i = 0; i < slots.Count && i < ordered.Count; i++)
        {
            var slot = slots[i];
            var target = ordered[i];
            var current = HomeModules.Children.IndexOf(target);
            if (current == slot) continue;
            HomeModules.Children.RemoveAt(current);
            HomeModules.Children.Insert(slot, target);
        }
    }

    private void SaveModuleOrder()
    {
        var keys = HomeModules.Children.OfType<global::System.Windows.FrameworkElement>()
            .Where(e => e.Tag is string)
            .Select(e => (string)e.Tag)
            .ToList();
        _vm.SaveHomeModuleOrder(keys);
    }

    private bool _dragHandlersAttached;

    /// <summary>给首页带 Tag 的卡片挂上 Alt+拖拽排序处理器；只调用一次，避免 Loaded 时重复订阅。</summary>
    private void AttachModuleDragHandlers()
    {
        if (_dragHandlersAttached || HomeModules is null) return;
        _dragHandlersAttached = true;
        foreach (global::System.Windows.UIElement child in HomeModules.Children)
        {
            if (child is not global::System.Windows.FrameworkElement element) continue;
            element.AllowDrop = true;
            element.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (global::System.Windows.Input.Keyboard.Modifiers != global::System.Windows.Input.ModifierKeys.Alt) return;
                _dragModule = element;
                _dragStart = e.GetPosition(this);
            };
            element.PreviewMouseMove += (_, e) =>
            {
                if (_dragModule is null || global::System.Windows.Input.Keyboard.Modifiers != global::System.Windows.Input.ModifierKeys.Alt) return;
                if (e.LeftButton != global::System.Windows.Input.MouseButtonState.Pressed) return;
                var now = e.GetPosition(this);
                if (Math.Abs(now.Y - _dragStart.Y) < 12 && Math.Abs(now.X - _dragStart.X) < 12) return;
                global::System.Windows.DragDrop.DoDragDrop(element, element, global::System.Windows.DragDropEffects.Move);
                _dragModule = null;
            };
            element.DragOver += (_, e) =>
            {
                if (_dragModule is not null) e.Effects = global::System.Windows.DragDropEffects.Move;
                e.Handled = true;
            };
            element.Drop += (_, e) =>
            {
                if (_dragModule is null || ReferenceEquals(_dragModule, element)) return;
                var from = HomeModules.Children.IndexOf(_dragModule);
                var to = HomeModules.Children.IndexOf(element);
                if (from < 0 || to < 0) return;
                HomeModules.Children.RemoveAt(from);
                HomeModules.Children.Insert(to, _dragModule);
                _dragModule = null;
                SaveModuleOrder();
                e.Handled = true;
            };
        }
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

    /// <summary>当前版本卡片里的游戏快捷入口：Tag 是游戏页面的分区 key（saves / servers / join / multi / server）。</summary>
    private void OpenGameEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key } || string.IsNullOrWhiteSpace(key)) return;
        (Window.GetWindow(this) as MainWindow)?.NavigateTo(key);
    }
}
