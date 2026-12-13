using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 登录视图（内置模态层的 UserControl 版本，逻辑照搬 <see cref="LoginWindow"/>）：
/// 微软正版会打开浏览器并显示设备码，之后自动轮询完成登录；第三方账户使用 Yggdrasil / authlib-injector 外置认证。
/// 这里只负责认证，成功后通过 <see cref="Completed"/> 返回账户；写配置由调用方统一完成。
/// </summary>
public partial class LoginView : UserControl
{
    private CancellationTokenSource? _cts;
    private string _verificationUri = "https://microsoft.com/link";
    private bool _loggingIn;
    private bool _canceled;

    // store 参数仅为兼容现有调用点保留：微软登录改用内置应用 ID，不再从配置读取客户端 ID。
    public LoginView(Store store, int startTab = 0)
    {
        InitializeComponent();
        // 截图 / 冒烟脚本可通过 LCL_LOGIN_TAB=thirdparty 直接打开第三方页签。
        if (Environment.GetEnvironmentVariable("LCL_LOGIN_TAB") is { Length: > 0 } tab
            && (tab.Equals("thirdparty", StringComparison.OrdinalIgnoreCase) || tab == "1"))
        {
            startTab = 1;
        }
        // 账户选择器直接打开对应页签（旧实现总是停在微软页签，深色主题下几乎看不出有两个页签）
        if (startTab > 0)
        {
            YggTab.IsChecked = true;
            SwitchPanel(thirdParty: true);
        }
        else
        {
            MsTab.IsChecked = true;
            SwitchPanel(thirdParty: false);
        }

        // 模态卡片关闭 / 返回上一步时取消进行中的设备码轮询，避免后台任务泄漏。
        Unloaded += (_, _) => Cancel();
    }

    /// <summary>登录成功后得到的账户；取消时为 null。调用方负责写入配置并设为当前账户。</summary>
    public event Action<Account?>? Completed;

    private void MsTab_Checked(object sender, RoutedEventArgs e)
    {
        if (MsPanel is null) return;
        SwitchPanel(thirdParty: false);
    }

    private void YggTab_Checked(object sender, RoutedEventArgs e)
    {
        if (YggPanel is null) return;
        SwitchPanel(thirdParty: true);
    }

    private void SwitchPanel(bool thirdParty)
    {
        MsPanel.Visibility = thirdParty ? Visibility.Collapsed : Visibility.Visible;
        YggPanel.Visibility = thirdParty ? Visibility.Visible : Visibility.Collapsed;
        HeaderTitle.Text = thirdParty ? "第三方账户登录" : "微软正版登录";
        HeaderSubtitle.Text = thirdParty
            ? "使用 LittleSkin 等 Yggdrasil 服务登录，需要该服务器的账号。"
            : "点击「获取设备码」后会打开浏览器，在网页里输入设备码即可完成登录。";
    }

    /// <summary>拖拽登录：直接切到第三方面板并预填认证服务器。</summary>
    public void SetThirdPartyServer(string server) => ApplyServer(server);

    /// <summary>
    /// 拖拽登录：把识别出的认证服务器地址直接填进当前登录框。
    /// 登录框已经打开时由主窗口调用它（而不是再 ShowModal 一次），避免清空用户已经输入的用户名 / 密码。
    /// </summary>
    public void ApplyServer(string apiRoot)
    {
        FillApiBox(apiRoot);
        HeaderSubtitle.Text = "已从拖入内容识别认证服务器，输入用户名和密码即可登录。";
        YggStatus.Text = "已从拖入内容填入认证服务器地址。";
    }

    /// <summary>切到第三方页签并把地址填进认证服务器输入框（差异只在提示文案，由调用方设置）。</summary>
    private void FillApiBox(string? apiRoot)
    {
        var server = (apiRoot ?? "").Trim();
        YggTab.IsChecked = true;
        SwitchPanel(thirdParty: true);
        if (server.Length > 0) ApiBox.Text = server;
        FocusApiBox();
    }

    /// <summary>聚焦认证服务器输入框并全选；新弹出的卡片还没进入可视树时等 Loaded 后再聚焦。</summary>
    private void FocusApiBox()
    {
        if (!IsLoaded)
        {
            void OnLoaded(object sender, RoutedEventArgs e)
            {
                Loaded -= OnLoaded;
                ApiBox.Focus();
                ApiBox.SelectAll();
            }
            Loaded += OnLoaded;
            return;
        }
        ApiBox.Focus();
        ApiBox.SelectAll();
    }

        /// <summary>取消进行中的登录（关闭模态卡片、返回上一步、点「取消登录」都会走这里）。</summary>
    public void Cancel()
    {
        _canceled = true;
        // 只发取消信号，不 Dispose：轮询任务可能仍在用这个令牌，取消后它会自行结束。
        _cts?.Cancel();
    }

    private async void MsBegin_Click(object sender, RoutedEventArgs e)
    {
        if (_loggingIn) return;
        _loggingIn = true;
        MsBeginButton.IsEnabled = false;
        MsCopyButton.IsEnabled = false;
        MsOpenButton.IsEnabled = false;
        MsCopyHint.Text = "";
        try
        {
            MsStatus.Text = "正在申请设备码…";
            // 使用启动器内置的 Azure 应用 ID（用户不可见、也不需要配置）。
            var clientId = MicrosoftAuth.BuiltInClientId;

            _cts?.Cancel();
            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            var code = await MicrosoftAuth.BeginAsync(clientId, cts.Token);
            if (_canceled) return; // 申请设备码期间用户关闭了模态卡片 / 返回了上一步

            DeviceCodeText.Text = code.UserCode;
            _verificationUri = code.VerificationUriComplete ?? code.VerificationUri;
            MsCopyButton.IsEnabled = !string.IsNullOrWhiteSpace(code.UserCode);
            MsOpenButton.IsEnabled = true;
            MsHint.Text = $"已在浏览器打开登录页；输入下方设备码并完成登录（{Math.Max(1, code.ExpiresIn / 60)} 分钟内有效）。";
            // 自动复制设备码：省掉用户手动选中再复制，直接去浏览器里粘贴即可；剪贴板被占用时只提示、不中断登录。
            if (!string.IsNullOrWhiteSpace(code.UserCode))
            {
                try
                {
                    Clipboard.SetText(code.UserCode);
                    MsCopyHint.Text = "设备码已复制到剪贴板";
                }
                catch (Exception ex)
                {
                    MsCopyHint.Text = "复制失败，请手动选中设备码复制";
                    AppServices.Log("自动复制设备码失败：" + ex.Message);
                }
            }
            MsStatus.Text = "正在等待浏览器中的登录完成…完成后会自动继续；点击下方「取消登录」可中止。";
            OpenVerificationPage();

            // 复用同一个令牌：关闭卡片会立即取消；设备码到期时自动取消轮询。
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, code.ExpiresIn)));
            var account = await MicrosoftAuth.CompleteAsync(clientId, code, cts.Token);
            cts.Cancel(); // 登录已完成，停掉超时计时器
            Finish(account);
        }
        catch (OperationCanceledException)
        {
            MsStatus.Text = "登录已取消或设备码已超时，请重新点击「获取设备码」。";
        }
        catch (Exception ex)
        {
            MsStatus.Text = "登录失败：" + ex.Message;
        }
        finally
        {
            _loggingIn = false;
            MsBeginButton.IsEnabled = true;
        }
    }

    private void MsCopy_Click(object sender, RoutedEventArgs e)
    {
        var code = DeviceCodeText.Text;
        if (string.IsNullOrWhiteSpace(code) || code == "——") return;
        try
        {
            Clipboard.SetText(code);
            MsCopyHint.Text = "已复制";
        }
        catch (Exception ex)
        {
            MsCopyHint.Text = "复制失败，请手动选中设备码复制";
            AppServices.Log("复制设备码失败：" + ex.Message);
        }
    }

    private void MsOpenLink_Click(object sender, RoutedEventArgs e) => OpenVerificationPage();

    private void OpenVerificationPage()
    {
        if (string.IsNullOrWhiteSpace(_verificationUri)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_verificationUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开登录页面失败：" + ex.Message);
        }
    }

    private void Root_DragOver(object sender, DragEventArgs e) => ApiBox_DragOver(sender, e);

    private void Root_Drop(object sender, DragEventArgs e) => ApiBox_Drop(sender, e);

        private void ApiBox_DragOver(object sender, DragEventArgs e)
    {
        // 浏览器拖链接通常只提供 UnicodeText（不是老的 Text 格式），两种都要接受。
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetDataPresent(DataFormats.Text)
            || e.Data.GetDataPresent(DataFormats.UnicodeText))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    /// <summary>拖拽兜底入口：用文件对话框选择 authlib-injector 配置（拖拽被系统阻止时使用）。</summary>
    private void YggPickFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 authlib-injector 配置文件",
            Filter = "authlib-injector 配置 (*.json;*.txt)|*.json;*.txt|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var server = AuthlibServerParser.Extract(new[] { dialog.FileName }, null);
        if (string.IsNullOrWhiteSpace(server))
        {
            YggStatus.Text = "该文件里没有找到认证服务器地址（需要含 apiRoot 的 JSON，或只写了一行地址的 txt）。";
            return;
        }
        FillApiBox(server);
        HeaderSubtitle.Text = "已从所选文件识别认证服务器，输入用户名和密码即可登录。";
        YggStatus.Text = "已从所选文件填入认证服务器地址。";
    }

    /// <summary>拖拽兜底入口：把剪贴板里的认证地址 / authlib JSON 文本填入认证服务器。</summary>
    private void YggPaste_Click(object sender, RoutedEventArgs e)
    {
        // Clipboard.GetText 在没有文本 / 被其它程序独占时会抛异常或返回 null：只提示，不弹错误。
        string? text;
        try
        {
            text = Clipboard.GetText();
        }
        catch (Exception ex)
        {
            YggStatus.Text = "读取剪贴板失败，请手动粘贴认证服务器地址。";
            AppServices.Log("读取剪贴板失败：" + ex.Message);
            return;
        }
        // 与拖拽登录共用同一套规范化规则：纯地址、authlib JSON 文本、LittleSkin 根地址补全都支持。
        var server = AuthlibServerParser.NormalizeAddress(text);
        if (string.IsNullOrWhiteSpace(server))
        {
            YggStatus.Text = "剪贴板里不是可用的认证服务器地址（需要 http(s) 地址或 authlib-injector 配置内容）。";
            return;
        }
        FillApiBox(server);
        HeaderSubtitle.Text = "已从剪贴板识别认证服务器，输入用户名和密码即可登录。";
        YggStatus.Text = "已从剪贴板填入认证服务器地址。";
    }

    private void ApiBox_Drop(object sender, DragEventArgs e)
    {
        try
        {
            var files = e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] dropped
                ? dropped
                : Array.Empty<string>();
            var text = ReadDroppedText(e.Data);
            // 与主窗口的拖拽登录共用同一套解析 / 规范化规则（JSON 字段、txt 首行、皮肤站根地址补全）。
            var server = AuthlibServerParser.Extract(files, text);
            if (string.IsNullOrWhiteSpace(server))
            {
                YggStatus.Text = "拖入内容里没有识别到认证服务器地址；可改用上面的按钮选择配置文件。";
                return;
            }
            ApplyServer(server);
            YggStatus.Text = "已从拖入内容填入认证服务器地址。";
            e.Handled = true;
        }
        catch (Exception ex)
        {
            YggStatus.Text = "拖入内容无法识别：" + ex.Message;
        }
    }

    /// <summary>取拖入的纯文本：浏览器通常给 UnicodeText，老拖拽源给 Text，两个都试。</summary>
    private static string? ReadDroppedText(IDataObject data)
    {
        foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Text })
        {
            if (!data.GetDataPresent(format)) continue;
            if (data.GetData(format) is string text && !string.IsNullOrWhiteSpace(text)) return text;
        }
        return null;
    }

    private async void YggLogin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            YggStatus.Text = "正在登录…";
            var account = await YggdrasilAuth.LoginAsync(ApiBox.Text.Trim(), UserBox.Text.Trim(), PassBox.Password);
            Finish(account);
        }
        catch (Exception ex)
        {
            YggStatus.Text = "登录失败：" + ex.Message;
        }
    }

    /// <summary>认证成功：只带回账户，不在登录视图里写配置（避免账户被重复添加）。</summary>
    private void Finish(Account account)
    {
        if (_canceled) return; // 已经关闭 / 返回：丢弃迟到的登录结果
        Completed?.Invoke(account);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Cancel();
        Completed?.Invoke(null);
    }
}
