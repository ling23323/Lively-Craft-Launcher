using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>皮肤入口占位页：皮肤库已移除，统一从账户页的「皮肤与披风」管理。</summary>
public partial class SkinView : UserControl
{
    public SkinView(Store store) => InitializeComponent();

    public void RefreshData() { }

    private void OpenAccounts_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("accounts");
}
