using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>导出整合包前的二级菜单：选择要包含的内容。</summary>
public partial class ModpackExportOptionsView : UserControl
{
    private readonly Action<ModpackExportOptions?> _done;

    public ModpackExportOptionsView(Action<ModpackExportOptions?> done)
    {
        InitializeComponent();
        _done = done;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        _done(new ModpackExportOptions
        {
            IncludeMods = ModsSwitch.IsChecked == true,
            IncludeResourcePacks = PacksSwitch.IsChecked == true,
            IncludeShaderPacks = ShadersSwitch.IsChecked == true,
        });
        MainWindow.Current?.CloseModal(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _done(null);
        MainWindow.Current?.CloseModal(null);
    }
}
