using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>首次启动的用户协议（应用内模态版，显示在主窗口之上）。</summary>
public partial class AgreementView : UserControl
{
    public AgreementView()
    {
        InitializeComponent();
    }

    private void Agree_Click(object sender, RoutedEventArgs e)
    {
        if (AcceptBox.IsChecked != true) return;
        MainWindow.Current?.CloseModal(true);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);

    private void OpenEula_Click(object sender, RoutedEventArgs e) => OpenUrl("https://aka.ms/MinecraftEULA");

    private void OpenLicense_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var repoRoot = AppContext.BaseDirectory;
            for (var i = 0; i < 4 && repoRoot is not null; i++)
            {
                var candidate = System.IO.Path.Combine(repoRoot, "LICENSE");
                if (System.IO.File.Exists(candidate))
                {
                    Process.Start(new ProcessStartInfo { FileName = candidate, UseShellExecute = true });
                    return;
                }
                repoRoot = System.IO.Path.GetDirectoryName(repoRoot.TrimEnd(System.IO.Path.DirectorySeparatorChar));
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("打开 LICENSE 失败：" + ex.Message);
        }
        OpenUrl("https://www.gnu.org/licenses/gpl-3.0.html");
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开链接失败：" + ex.Message);
        }
    }
}
