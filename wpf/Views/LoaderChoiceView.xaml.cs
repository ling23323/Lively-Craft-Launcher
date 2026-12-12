using System.Windows;
using System.Windows.Controls;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>下载页点击安装后弹出的加载器选择（应用内模态）。</summary>
public partial class LoaderChoiceView : UserControl
{
    public LoaderChoiceView(IReadOnlyList<LoaderOption> options, LoaderOption? current, string versionTitle)
    {
        InitializeComponent();
        LoaderList.ItemsSource = options;
        LoaderList.SelectedItem = current ?? options.FirstOrDefault();
        VersionText.Text = $"版本：{versionTitle}；选择要安装的加载器后继续。";
    }

    public LoaderOption? SelectedLoader => LoaderList.SelectedItem as LoaderOption;

    private void Confirm_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(true);

    private void Cancel_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}
