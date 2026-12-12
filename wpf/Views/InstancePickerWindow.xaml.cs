using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>版本选择窗口中的一行：版本 + 展示用的版本 / 加载器 / 路径。</summary>
public sealed class InstancePickRow
{
    public InstancePickRow(Instance instance, string instancePath, bool isDefault)
    {
        Instance = instance;
        InstancePath = instancePath;
        IsDefault = isDefault;
    }

    public Instance Instance { get; }

    public string Name => string.IsNullOrWhiteSpace(Instance.Name) ? "未命名版本" : Instance.Name;

    /// <summary>「版本 · 加载器」，版本为空时只显示加载器。</summary>
    public string Summary => string.IsNullOrWhiteSpace(Instance.Version)
        ? PageUi.LoaderLabel(Instance.Loader)
        : $"{Instance.Version} · {PageUi.LoaderLabel(Instance.Loader)}";

    /// <summary>版本目录。</summary>
    public string InstancePath { get; }

    /// <summary>是否是页面当前的目标版本（弹窗默认选中项）。</summary>
    public bool IsDefault { get; }
}

/// <summary>
/// 从资源页安装资源时弹出的「选择安装到哪个版本」窗口。
/// 模态显示，返回用户选中的版本；取消 / 没有任何版本时返回 null。
/// </summary>
public partial class InstancePickerWindow : Window
{
    private readonly List<InstancePickRow> _rows = new();
    private bool _finished;

    public InstancePickerWindow(Store store, Instance? defaultInstance)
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
            // 无版本：只展示创建引导，「安装到此版本」不可用。
            InstanceList.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Visible;
            DoubleClickHint.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = false;
            return;
        }

        // 默认选中页面当前目标版本；找不到（例如刚被删除）时退回第一项。
        var selected = _rows.FirstOrDefault(row => row.IsDefault) ?? _rows[0];
        InstanceList.SelectedItem = selected;
        InstanceList.ScrollIntoView(selected);
    }

    /// <summary>用户确认选中的版本；取消或没有任何版本时为 null。</summary>
    public Instance? SelectedInstance { get; private set; }

    /// <summary>
    /// 弹出版本选择窗口（模态，Owner 为当前活动窗口）。
    /// 返回选中的版本；用户取消 / 关闭 / 没有版本时返回 null。
    /// </summary>
    public static Instance? Pick(Store store, Instance? defaultInstance)
    {
        if (Application.Current is not { } app) return null;
        var owner = app.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? app.MainWindow;
        var window = new InstancePickerWindow(store, defaultInstance);
        if (owner is not null && !ReferenceEquals(owner, window)) window.Owner = owner;
        return window.ShowDialog() == true ? window.SelectedInstance : null;
    }

    private void InstanceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => InstallButton.IsEnabled = InstanceList.SelectedItem is InstancePickRow;

    private void InstanceList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        // 只有双击在某一项上才算确认，双击空白处不误触发。
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(InstanceList, source) is not ListBoxItem)
        {
            return;
        }
        Confirm();
    }

    private void Install_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Abort();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Confirm();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Abort();
        }
    }

    private void Confirm()
    {
        if (_finished) return;
        if (InstanceList.SelectedItem is not InstancePickRow row) return;
        _finished = true;
        SelectedInstance = row.Instance;
        DialogResult = true;
    }

    private void Abort()
    {
        if (_finished) return;
        _finished = true;
        SelectedInstance = null;
        DialogResult = false;
    }
}
