using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 「添加账户」选择器（内置模态层的 UserControl 版本）：离线 / 微软正版 / 第三方。
/// 与旧的 <see cref="AddAccountWindow"/> 逻辑一致，但不再新开窗口：作为主窗口模态卡片显示。
/// 只负责收集（或通过 <see cref="LoginView"/> 登录得到）账户，不写启动器配置；
/// 写配置统一由 <see cref="AccountsViewModel.AddAccount"/>（或静态的
/// <see cref="AccountsViewModel.AddAccountToStore"/>）完成，保证账户只添加一次。
/// </summary>
public partial class AccountChooserView : UserControl
{
    private readonly Store _store;
    private LoginView? _login;

    public AccountChooserView(Store store)
    {
        InitializeComponent();
        _store = store;
    }

    /// <summary>账户收集完成：参数为新账户；用户取消时为 null。调用方据此关闭模态卡片。</summary>
    public event Action<Account?>? Completed;

    private void Offline_Click(object sender, RoutedEventArgs e)
    {
        ShowError("");
        OfflineError.Text = "";
        OfflineNameBox.Text = "";
        ChooserPanel.Visibility = Visibility.Collapsed;
        OfflinePanel.Visibility = Visibility.Visible;
        OfflineNameBox.Focus();
    }

    private void OfflineBack_Click(object sender, RoutedEventArgs e)
    {
        OfflinePanel.Visibility = Visibility.Collapsed;
        ChooserPanel.Visibility = Visibility.Visible;
    }

    private void OfflineNameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        OfflineConfirm_Click(sender, e);
    }

    private void OfflineConfirm_Click(object sender, RoutedEventArgs e)
    {
        var name = (OfflineNameBox.Text ?? "").Trim();
        var error = AccountsViewModel.OfflineNameError(_store.Accounts, name);
        if (error.Length > 0)
        {
            OfflineError.Text = error;
            return;
        }

        Complete(new Account
        {
            Type = "offline",
            Name = name,
            Uuid = Store.OfflineUuid(name),
        });
    }

    private void Microsoft_Click(object sender, RoutedEventArgs e) => OpenLogin(0);

    private void ThirdParty_Click(object sender, RoutedEventArgs e) => OpenLogin(1);

    /// <summary>在同一个模态卡片里切换到登录页；登录成功带回账户，取消则回到账户类型选择。</summary>
    private void OpenLogin(int startTab)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        _login = new LoginView(_store, startTab);
        _login.Completed += OnLoginCompleted;
        LoginHost.Content = _login;

        ChooserPanel.Visibility = Visibility.Collapsed;
        LoginPanel.Visibility = Visibility.Visible;
    }

    private void OnLoginCompleted(Account? account)
    {
        if (account is null)
        {
            // 用户在登录页点了「取消登录」：回到账户类型选择，而不是退出整个添加流程。
            BackToChooser();
            return;
        }
        Complete(account);
    }

    /// <summary>返回账户类型选择：取消进行中的登录（设备码轮询 / 网络请求）。</summary>
    private void BackToChooser()
    {
        if (_login is { } login)
        {
            login.Completed -= OnLoginCompleted;
            login.Cancel();
            _login = null;
        }
        LoginHost.Content = null;
        LoginPanel.Visibility = Visibility.Collapsed;
        ChooserPanel.Visibility = Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackToChooser();

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Complete(Account account) => Completed?.Invoke(account);

    private void Cancel_Click(object sender, RoutedEventArgs e) => Completed?.Invoke(null);
}
