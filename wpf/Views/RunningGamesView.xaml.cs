using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>左下角「运行中的版本」弹层：列出所有运行中的版本并停止。</summary>
public partial class RunningGamesView : UserControl
{
    private readonly List<RunningRow> _rows = new();
    private readonly Action<int?> _exitHandler;

    public RunningGamesView()
    {
        InitializeComponent();
        _exitHandler = OnGameExited;
        AppServices.Launcher.Exited += _exitHandler;
        Unloaded += (_, _) => AppServices.Launcher.Exited -= _exitHandler;
        Reload();
    }

    /// <summary>
    /// 游戏进程退出后刷新列表；最后一个运行中的版本关闭时自动收起本弹层。
    /// 事件可能来自后台线程，统一切回 UI 线程处理。
    /// </summary>
    private void OnGameExited(int? _)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsLoaded) return;
            if (AppServices.Launcher.RunningInstanceIds.Count == 0)
            {
                MainWindow.Current?.CloseModal(null);
                return;
            }
            Reload();
        }));
    }

    private void Reload()
    {
        _rows.Clear();
        var store = AppServices.Store;
        var ids = AppServices.Launcher.RunningInstanceIds;
        foreach (var id in ids.Distinct())
        {
            var instance = store.Instances.FirstOrDefault(i => i.Id == id);
            _rows.Add(new RunningRow
            {
                Id = id,
                Name = instance?.Name ?? "未知版本",
                Detail = instance is null ? id : $"{instance.Version} · {PageUi.LoaderLabel(instance.Loader)}",
            });
        }
        List.ItemsSource = null;
        List.ItemsSource = _rows;
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        AppServices.Launcher.KillInstance(id);
        Reload();
    }

    private void StopAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.ToList()) AppServices.Launcher.KillInstance(row.Id);
        Reload();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}

public sealed class RunningRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
}
