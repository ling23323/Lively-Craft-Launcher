using System.Windows;
using System.Windows.Controls;

namespace LivelyCraft.Views;

/// <summary>「添加服务器」应用内模态：填写名称与地址；使用哪个版本在服务器列表行内选择。</summary>
public partial class AddServerView : UserControl
{
    private readonly Func<string, string, string?, string?> _add;

    /// <param name="add">参数：名称、地址、版本 ID；返回错误文本，空字符串表示成功。</param>
    public AddServerView(Func<string, string, string?, string?> add)
    {
        InitializeComponent();
        _add = add;
        Loaded += (_, _) => AddressBox.Focus();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var error = _add(NameBox.Text.Trim(), AddressBox.Text.Trim(), null);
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
