using System.Diagnostics;
using System.IO;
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
    private readonly Store _store;
    private CancellationTokenSource? _cts;
    private string _verificationUri = "https://microsoft.com/link";
    private bool _loggingIn;
    private bool _canceled;

    public LoginView(Store store, int startTab = 0)
    {
        InitializeComponent();
        _store = store;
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
        var server = (apiRoot ?? "").Trim();
        YggTab.IsChecked = true;
        SwitchPanel(thirdParty: true);
        HeaderSubtitle.Text = "已从拖入内容识别认证服务器，输入用户名和密码即可登录。";
        if (server.Length > 0) ApiBox.Text = server;
        YggStatus.Text = "已从拖入内容填入认证服务器地址。";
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
            // 客户端 ID 必须是用户自己的 Azure 应用；缺失 / 格式错误时在申请前就给出可读提示。
            var clientId = MicrosoftAuth.RequireClientId(_store.Settings.MsClientId);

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
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void ApiBox_Drop(object sender, DragEventArgs e)
    {
        try
        {
            string? api = null;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                var file = files[0];
                if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                    foreach (var key in new[] { "apiRoot", "api_root", "api", "server", "authlibUrl" })
                    {
                        if (doc.RootElement.TryGetProperty(key, out var value)
                            && value.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            api = value.GetString();
                            break;
                        }
                    }
                }
                else if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    api = File.ReadAllLines(file).FirstOrDefault()?.Trim();
                }
            }
            else if (e.Data.GetData(DataFormats.Text) is string text)
            {
                api = text.Trim();
            }

            if (string.IsNullOrWhiteSpace(api)) return;
            ApiBox.Text = api;
            YggStatus.Text = "已从拖入内容填入认证服务器地址。";
            e.Handled = true;
        }
        catch (Exception ex)
        {
            YggStatus.Text = "拖入内容无法识别：" + ex.Message;
        }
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
