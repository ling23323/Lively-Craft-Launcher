using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>「选择安装到哪个版本」的应用内弹层版本（替代独立窗口）。</summary>
public partial class InstancePickerView : UserControl
{
    private readonly List<InstancePickRow> _rows = new();
    private bool _finished;

    public InstancePickerView(Store store, Instance? defaultInstance)
    {
        InitializeComponent();

        var defaultId = defaultInstance?.Id;
        foreach (var instance in store.Instances)
        {
            _rows.Add(new InstancePickRow(
                instance,
                PageUi.InstanceDir(store, instance),
                defaultId is not null && string.Equals(instance.Id, defaultId, StringComparison.Ordinal)));
        }

        InstanceList.ItemsSource = _rows;
        if (_rows.Count == 0)
        {
            InstanceList.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Visible;
            DoubleClickHint.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = false;
            return;
        }

        var selected = _rows.FirstOrDefault(row => row.IsDefault) ?? _rows[0];
        InstanceList.SelectedItem = selected;
        InstanceList.ScrollIntoView(selected);
    }

    /// <summary>优先用应用内模态层；没有主窗口时退回旧的独立窗口。</summary>
    public static Instance? Pick(Store store, Instance? defaultInstance)
    {
        var host = InAppDialog.ResolveModalHost();
        if (host is not null)
        {
            var view = new InstancePickerView(store, defaultInstance);
            if (InAppDialog.TryShowBlocking(host, view, "选择安装到哪个版本", out var result))
                return result as Instance;
        }
        return InstancePickerWindow.Pick(store, defaultInstance);
    }

    private void InstanceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => InstallButton.IsEnabled = InstanceList.SelectedItem is InstancePickRow;

    private void InstanceList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(InstanceList, source) is not ListBoxItem)
        {
            return;
        }
        Confirm();
    }

    private void Install_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Abort();

    private void Confirm()
    {
        if (_finished || InstanceList.SelectedItem is not InstancePickRow row) return;
        _finished = true;
        MainWindow.Current?.CloseModal(row.Instance);
    }

    private void Abort()
    {
        if (_finished) return;
        _finished = true;
        MainWindow.Current?.CloseModal(null);
    }
}
