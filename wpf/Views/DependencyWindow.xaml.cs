using System.Windows;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public enum DependencyResult
{
    Cancel,
    Skip,
    Install,
}

public partial class DependencyWindow : Window
{
    public DependencyWindow(IReadOnlyList<ModrinthDependency> dependencies)
    {
        InitializeComponent();
        List.ItemsSource = dependencies;
    }

    public DependencyResult Result { get; private set; } = DependencyResult.Cancel;

    public static DependencyResult Ask(IReadOnlyList<ModrinthDependency> dependencies, Instance? instance = null)
    {
        MarkInstalled(dependencies, instance);
        var host = InAppDialog.ResolveModalHost();
        if (host is not null)
        {
            var view = new DependencyView(dependencies);
            if (InAppDialog.TryShowBlocking(host, view, "缺少前置模组", out var result)
                && result is DependencyResult inAppResult)
            {
                return inAppResult;
            }
        }

        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current.MainWindow;
        var window = new DependencyWindow(dependencies) { Owner = owner };
        window.ShowDialog();
        return window.Result;
    }

    /// <summary>按版本 mods 目录文件名粗略判断前置是否已安装，用于对话框状态显示。</summary>
    private static void MarkInstalled(IReadOnlyList<ModrinthDependency> dependencies, Instance? instance)
    {
        if (instance is null || dependencies.Count == 0) return;
        try
        {
            var modsDir = System.IO.Path.Combine(PageUi.InstanceDir(AppServices.Store, instance), "mods");
            if (!System.IO.Directory.Exists(modsDir)) return;
            var files = System.IO.Directory.GetFiles(modsDir)
                .Select(System.IO.Path.GetFileNameWithoutExtension)
                .Select(name => new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant())
                .ToList();
            foreach (var dependency in dependencies)
            {
                var key = new string((dependency.Name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                dependency.IsInstalled = key.Length >= 4 && files.Any(file => file.Contains(key, StringComparison.Ordinal));
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("检测前置安装状态失败：" + ex.Message);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = DependencyResult.Cancel;
        Close();
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        Result = DependencyResult.Skip;
        Close();
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        Result = DependencyResult.Install;
        Close();
    }
}
