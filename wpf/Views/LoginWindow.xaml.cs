using System.Diagnostics;
using System.Windows;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 登录窗口（PCL2 风格设备码流程）：微软正版会打开浏览器并显示设备码，之后自动轮询完成登录；
/// 第三方账户使用 Yggdrasil / authlib-injector 外置认证。
/// 这里只负责认证，成功后通过 <see cref="AddedAccount"/> 返回账户；写配置由调用方统一完成。
/// </summary>
public partial class LoginWindow : Window
{
    private readonly Store _store;
    private CancellationTokenSource? _cts;
    private string _verificationUri = "https://microsoft.com/link";
    private bool _loggingIn;
    private bool _closed;

    public LoginWindow(Store store, int startTab = 0)
    {
        InitializeComponent();
        _store = store;
        // 账户选择器直接打开对应页签（旧实现总是停在微软页签，深色主题下几乎看不出有两个页签）
        if (startTab > 0 && startTab < LoginTabs.Items.Count)
        {
            LoginTabs.SelectedIndex = startTab;
            Title = "第三方账户登录";
            HeaderTitle.Text = "第三方账户登录";
            HeaderSubtitle.Text = "使用 LittleSkin 等 Yggdrasil 服务登录，需要该服务器的账号。";
        }
        else
        {
            Title = "微软正版登录";
            HeaderTitle.Text = "微软正版登录";
            HeaderSubtitle.Text = "点击「获取设备码」后会打开浏览器，在网页里输入设备码即可完成登录。";
        }
    }

    /// <summary>登录成功后得到的账户；取消或直接关闭时为 null。调用方负责写入配置并设为当前账户。</summary>
    public Account? AddedAccount { get; private set; }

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
            if (_closed) return; // 申请设备码期间用户关闭了窗口

            DeviceCodeText.Text = code.UserCode;
            _verificationUri = code.VerificationUriComplete ?? code.VerificationUri;
            MsCopyButton.IsEnabled = !string.IsNullOrWhiteSpace(code.UserCode);
            MsOpenButton.IsEnabled = true;
            MsHint.Text = $"已在浏览器打开登录页；输入下方设备码并完成登录（{Math.Max(1, code.ExpiresIn / 60)} 分钟内有效）。";
            MsStatus.Text = "正在等待浏览器中的登录完成…完成后会自动继续；点击下方「取消」可中止。";
            OpenVerificationPage();

            // 复用同一个令牌：窗口关闭会立即取消；设备码到期时自动取消轮询。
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

    /// <summary>认证成功：只带回账户并关闭窗口，不在登录窗口里写配置（避免账户被重复添加）。</summary>
    private void Finish(Account account)
    {
        if (_closed) return; // 窗口已关闭（用户取消）：丢弃迟到的登录结果
        AddedAccount = account;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        // 只发取消信号，不 Dispose：轮询任务可能仍在用这个令牌，取消后它会自行结束，令牌随对象一起回收。
        _cts?.Cancel();
        base.OnClosed(e);
    }
}
