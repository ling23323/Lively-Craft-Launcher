using System.Windows;
using System.Windows.Controls;

namespace LivelyCraft.Views;

/// <summary>「添加服务器」应用内模态：顶部按钮打开，填写名称与地址后添加。</summary>
public partial class AddServerView : UserControl
{
    private readonly Func<string, string, string?> _add;

    /// <param name="add">返回错误文本；空字符串表示添加成功。</param>
    public AddServerView(Func<string, string, string?> add)
    {
        InitializeComponent();
        _add = add;
        Loaded += (_, _) => AddressBox.Focus();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var error = _add(NameBox.Text.Trim(), AddressBox.Text.Trim());
        if (!string.IsNullOrWhiteSpace(error))
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        MainWindow.Current?.CloseModal(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}
