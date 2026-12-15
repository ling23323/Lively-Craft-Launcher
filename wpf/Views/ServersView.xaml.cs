using System.IO;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class ServersView : UserControl
{
    private readonly ServersViewModel _vm;
    private bool _loaded;

    public ServersView(Store store, string sub, bool embedded = false)
    {
        InitializeComponent();
        _vm = new ServersViewModel(store, sub);
        DataContext = _vm;
        // 作为「游戏 → 服务器列表」子页嵌入时，外边距由 GamesView 提供，页头只保留一份。
        if (embedded) Root.Margin = new Thickness(0);
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        if (_vm.IsServerPage && _vm.Servers.Count > 0)
        {
            await _vm.RefreshAllAsync();
        }
    }

    /// <summary>Shell 复用页面时重新 ping（旧实现只在首次显示时刷新）。</summary>
    public void RefreshData()
    {
        if (_vm.IsServerPage) _ = _vm.RefreshAllAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _vm.RefreshAllAsync();

    private void ServerVersion_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { DataContext: ServerRow row } box && box.SelectedItem is ServerVersionOption option)
        {
            // 直接从选择框读值：TwoWay 绑定更新 Entry 的时机在不同 WPF 版本下可能晚于 SelectionChanged，
            // 旧实现读 row.Entry.InstanceId 会读到旧值，导致选了版本但没有写盘、下次打开又变回去。
            row.CommitOption(option);
            _vm.SaveServerVersion(row);
        }
    }

    private void OpenAddServer_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.Current is not { } host) return;
        var view = new AddServerView((name, address, instanceId) =>
        {
            try
            {
                _vm.NewName = name;
                _vm.NewAddress = address;
                _vm.Add();
                return _vm.AddError ?? "";
            }
            catch (Exception ex)
            {
                AppServices.Log("添加服务器失败：" + ex);
                return "添加服务器失败：" + ex.Message;
            }
        });
        InAppDialog.TryShowBlocking(host, view, "添加服务器", out _);
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRow row }) _vm.ToggleFavorite(row);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ServerRow row }) return;
        _vm.BeginEdit(row);
        // 编辑表单在绑定刷新后才变为可见，等布局完成再聚焦并全选名称。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            AddNameBox.Focus();
            AddNameBox.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void SaveEdit_Click(object sender, RoutedEventArgs e) => _vm.SaveEdit();

    private void CancelEdit_Click(object sender, RoutedEventArgs e) => _vm.CancelEdit();

    private void ClearFilters_Click(object sender, RoutedEventArgs e) => _vm.ClearFilters();

    private async void Join_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRow row }) await _vm.JoinAsync(row);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRow row }) _vm.Delete(row);
    }

    private void ImportServersDat_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入 servers.dat",
            Filter = "Minecraft 服务器列表 (servers.dat)|servers.dat|所有文件 (*.*)|*.*",
        };
        try
        {
            var defaultPath = _vm.DefaultServersDatPath;
            if (File.Exists(defaultPath)) dialog.InitialDirectory = Path.GetDirectoryName(defaultPath);
        }
        catch
        {
            /* 路径不可用时使用系统默认目录 */
        }
        if (dialog.ShowDialog() == true) _vm.ImportServersDat(dialog.FileName);
    }

    private void ExportServersDat_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出 servers.dat",
            FileName = "servers.dat",
            Filter = "Minecraft 服务器列表 (servers.dat)|servers.dat",
            DefaultExt = ".dat",
        };
        try
        {
            var defaultPath = _vm.DefaultServersDatPath;
            var directory = Path.GetDirectoryName(defaultPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
                dialog.InitialDirectory = directory;
            }
        }
        catch
        {
            /* 路径不可用时使用系统默认目录 */
        }
        if (dialog.ShowDialog() == true) _vm.ExportServersDat(dialog.FileName);
    }
}
