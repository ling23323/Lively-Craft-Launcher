using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>下载页内的「资源来源」设置：默认平台与 CurseForge API Key。</summary>
public partial class ResourceSourcesView : UserControl
{
    private readonly Store _store;

    public ResourceSourcesView(Store store)
    {
        InitializeComponent();
        _store = store;
        KeyBox.Text = _store.Settings.CurseForgeApiKey ?? "";
        var platform = (_store.Settings.ResourcePlatform ?? "all").Trim().ToLowerInvariant();
        foreach (var child in PlatformPanel.Children)
        {
            if (child is RadioButton { Tag: string tag })
                radioCheck(child, tag);
        }

        void radioCheck(object child, string tag)
        {
            ((RadioButton)child).IsChecked = string.Equals(tag, platform, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void Platform_Click(object sender, RoutedEventArgs e) { }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var platform = "all";
        foreach (var child in PlatformPanel.Children)
        {
            if (child is RadioButton { IsChecked: true, Tag: string tag })
            {
                platform = tag;
                break;
            }
        }

        _store.Settings.CurseForgeApiKey = KeyBox.Text.Trim();
        _store.Settings.ResourcePlatform = platform;
        _store.Save();
        AppServices.NotifySettingsChanged();
        MainWindow.Current?.CloseModal(true);
        MainWindow.ShowToast("资源来源设置已保存");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}
