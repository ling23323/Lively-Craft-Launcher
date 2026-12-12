using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Controls;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// Java 版本不满足要求卡片（内置模态层的 UserControl 版本，与旧版 Java 窗口逻辑一致）：
/// 可以打开设置更换 Java，也可以直接下载推荐版本的 Eclipse Adoptium Temurin JDK，
/// 安装成功后提示重新启动游戏。调用方用 <see cref="AskAsync"/> 等待用户选择。
/// </summary>
public partial class JavaMissingView : UserControl
{
    private readonly int _required;
    private bool _busy;
    private bool _closed;
    private CancellationTokenSource? _cts;

    public JavaMissingView(int required, int found, string instanceName)
    {
        InitializeComponent();
        _required = required;
        var foundText = found > 0 ? $"当前选择的是 Java {found}" : "当前没有找到可用的 Java";
        MessageText.Text =
            $"“{instanceName}” 至少需要 Java {required}，但{foundText}。\n" +
            $"可以直接下载推荐的 Java {required}，也可以到设置中更换或手动导入已有的 Java。";
        DownloadJavaButton.Content = $"下载 Java {required}";

        // 关闭卡片（Esc / 关闭按钮 / 点遮罩）时取消进行中的下载，避免后台继续解压没人看的安装包。
        Unloaded += (_, _) =>
        {
            _closed = true;
            if (_busy) _cts?.Cancel();
        };
    }

    /// <summary>
    /// 在主窗口的内置模态层里询问用户；返回 true 表示用户选择「打开设置」，安装成功 / 取消返回 false。
    /// 没有主窗口或已有别的模态卡片时退回旧的 <see cref="JavaWindow.Ask"/>（同步窗口），保证启动流程不中断。
    /// </summary>
    public static async Task<bool> AskAsync(int required, int found, string instanceName)
    {
        var app = Application.Current;
        if (app is null) return false;

        if (!app.Dispatcher.CheckAccess())
        {
            // 后台线程：切回 UI 线程再显示模态卡片。
            var inner = await app.Dispatcher.InvokeAsync(() => AskAsync(required, found, instanceName));
            return await inner;
        }

        var main = MainWindow.Current ?? app.MainWindow as MainWindow;
        if (main is null || main.IsModalOpen)
        {
            // 没有主窗口 / 已有模态卡片：退回旧的独立窗口（同步）。
            AppServices.Log("无法打开 Java 提示：主窗口不可用。");
            return false;
        }

        // 结果约定：true = 用户点了「打开设置」；false = 取消 / 安装完成后让用户自行重启游戏。
        var pending = InAppDialog.TryShowModalAsync(
            main, new JavaMissingView(required, found, instanceName), "Java 版本不满足要求");
        if (pending is null)
        {
            // 模态层还没准备好（窗口未初始化）：退回旧的独立窗口，避免启动流程丢提示。
            AppServices.Log("无法打开 Java 提示：主窗口不可用。");
            return false;
        }
        var result = await pending;
        return result is true;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        _closed = true;
        ModalHost.CloseWithResult(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _closed = true;
        ModalHost.CloseWithResult(false);
    }

    private async void DownloadJava_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var installer = AppServices.JavaInstaller;
        if (installer is null)
        {
            SetStatus("Java 安装组件不可用，请到「设置 → 启动」里手动导入本地 Java。", isError: true);
            return;
        }
        if (_required <= 0)
        {
            SetStatus("没有获取到该版本需要的 Java 版本号，请到「设置 → 启动」里手动选择 Java。", isError: true);
            return;
        }

        _busy = true;
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetButtonsEnabled(false);
        DownloadJavaButton.Content = "正在下载…";
        SetStatus($"正在准备下载 Java {_required}…", isError: false);

        try
        {
            var progress = new Progress<string>(text => SetStatus(text, isError: false));
            var runtime = await installer.InstallAsync(_required, progress, cts.Token);
            if (_closed) return; // 安装期间用户已经关闭了卡片：不再弹提示 / 写设置

            // 把新装的 Java 设为当前使用的 Java，并刷新检测缓存，下次启动即可直接命中。
            try
            {
                AppServices.Store.Settings.JavaPath = runtime.Path;
                AppServices.Store.Save();
                AppServices.Java.Detect(force: true);
                AppServices.NotifySettingsChanged();
            }
            catch (Exception storeEx)
            {
                AppServices.Log("启动前安装 Java 后保存设置失败：" + storeEx.Message);
            }

            SetStatus($"Java {runtime.Major} 已安装，请重新启动游戏。", isError: false);
            var owner = Window.GetWindow(this);
            var message =
                $"Java {runtime.Major} 已安装，请重新启动游戏。\n\n" +
                "如果仍然提示 Java 版本不符，请在版本设置的「Java 路径」里单独指定刚安装的 Java。";
            if (owner is not null) MessageDialog.Show(owner, "Java 已安装", message);
            else MessageDialog.Show(null, "Java 已安装", message);

            // 与旧窗口一致：安装成功不导航到设置页，直接收起卡片让用户重新启动。
            ModalHost.CloseWithResult(false);
        }
        catch (OperationCanceledException)
        {
            SetStatus("下载已取消。", isError: true);
        }
        catch (Exception ex)
        {
            AppServices.Log("启动前下载 Java 失败：" + ex);
            SetStatus(ReadableError(ex), isError: true);
        }
        finally
        {
            _busy = false;
            cts.Dispose();
            if (ReferenceEquals(_cts, cts)) _cts = null;
            SetButtonsEnabled(true);
            DownloadJavaButton.Content = $"下载 Java {_required}";
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        CancelButton.IsEnabled = enabled;
        DownloadJavaButton.IsEnabled = enabled;
        OpenSettingsButton.IsEnabled = enabled;
    }

    private void SetStatus(string text, bool isError)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Foreground = isError
            ? (Brush)(TryFindResource("RedBrush") ?? Brushes.Firebrick)
            : (Brush)(TryFindResource("TextSecondaryBrush") ?? Brushes.DimGray);
    }

    /// <summary>把安装异常转成可读中文：安装器本身带中文说明时直接展示，否则补上处理建议。</summary>
    private static string ReadableError(Exception ex)
    {
        var message = (ex.Message ?? "").Trim();
        if (message.Length == 0)
        {
            return "下载 Java 失败，请检查网络后重试，或在「设置 → 启动」里手动导入本地 Java。";
        }
        var hasChinese = message.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
        return hasChinese
            ? message
            : $"下载 Java 失败：{message}。请检查网络后重试，或在「设置 → 启动」里手动导入本地 Java。";
    }
}
