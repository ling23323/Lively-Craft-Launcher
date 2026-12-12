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

    public ServersView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new ServersViewModel(store, sub);
        DataContext = _vm;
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
        if (sender is FrameworkElement { DataContext: ServerRow row }) _vm.SaveServerVersion(row);
    }

    private void OpenAddServer_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.Current is not { } host) return;
        var view = new AddServerView(_vm.InstancesForServer, (name, address, instanceId) =>
        {
            try
            {
                _vm.NewName = name;
                _vm.NewAddress = address;
                _vm.NewInstanceId = instanceId;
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

    private void Add_Click(object sender, RoutedEventArgs e) => _vm.Add();

    /// <summary>页头「添加服务器」：退出编辑态并把焦点放回表单（非编辑时保留已输入内容）。</summary>
    private void FocusAddForm_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsEditing) _vm.CancelEdit();
        AddNameBox.Focus();
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerRow row }) _vm.ToggleFavorite(row);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ServerRow row }) return;
        _vm.BeginEdit(row);
        AddNameBox.Focus();
        AddNameBox.SelectAll();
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
