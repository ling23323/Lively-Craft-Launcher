using System.Diagnostics;
using System.Windows;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>首次启动的用户协议 / 免责声明窗口；同意后才进入主界面。</summary>
public partial class AgreementWindow : Window
{
    public AgreementWindow()
    {
        InitializeComponent();
    }

    private void Agree_Click(object sender, RoutedEventArgs e)
    {
        if (AcceptBox.IsChecked != true) return;
        DialogResult = true;
        Close();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OpenEula_Click(object sender, RoutedEventArgs e) => OpenUrl("https://aka.ms/MinecraftEULA");

    private void OpenLicense_Click(object sender, RoutedEventArgs e)
    {
        // 优先打开仓库根目录的 LICENSE，找不到时回到 GPL 官方页面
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
