using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Models;

namespace LivelyCraft.Views;

/// <summary>「添加服务器」应用内模态：填写名称、地址并选择启动版本。</summary>
public partial class AddServerView : UserControl
{
    private readonly Func<string, string, string?, string?> _add;

    /// <param name="instances">可选版本。</param>
    /// <param name="add">参数：名称、地址、版本 ID；返回错误文本，空字符串表示成功。</param>
    public AddServerView(IReadOnlyList<Instance> instances, Func<string, string, string?, string?> add)
    {
        InitializeComponent();
        _add = add;
        VersionBox.ItemsSource = instances;
        VersionBox.SelectedIndex = instances.Count > 0 ? 0 : -1;
        Loaded += (_, _) => AddressBox.Focus();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var version = (VersionBox.SelectedItem as Instance)?.Id
                      ?? (VersionBox.ItemsSource as IEnumerable<Instance>)?.FirstOrDefault()?.Id;
        if (string.IsNullOrWhiteSpace(version))
        {
            ShowError("请选择这个服务器使用的版本。");
            return;
        }
        var error = _add(NameBox.Text.Trim(), AddressBox.Text.Trim(), version);
        if (!string.IsNullOrWhiteSpace(error))
        {
            ShowError(error);
            return;
        }
        MainWindow.Current?.CloseModal(true);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}
