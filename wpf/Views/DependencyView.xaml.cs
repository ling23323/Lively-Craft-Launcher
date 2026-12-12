using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>「缺少前置模组」的应用内模态版本（替代独立窗口）。</summary>
public partial class DependencyView : UserControl
{
    public DependencyView(IReadOnlyList<ModrinthDependency> dependencies)
    {
        InitializeComponent();
        List.ItemsSource = dependencies;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(DependencyResult.Cancel);

    private void Skip_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(DependencyResult.Skip);

    private void Install_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(DependencyResult.Install);
}
