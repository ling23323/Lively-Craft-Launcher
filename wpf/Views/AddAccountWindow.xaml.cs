using System.Windows;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 「添加账户」选择器：离线 / 微软正版 / 第三方。
/// 只负责收集（或通过 <see cref="LoginWindow"/> 登录得到）账户，不写启动器配置；
/// 写配置统一由 <see cref="AccountsViewModel.AddAccount"/>（或静态的
/// <see cref="AccountsViewModel.AddAccountToStore"/>）完成，保证账户只添加一次。
/// </summary>
public partial class AddAccountWindow : Window
{
    private readonly Store _store;

    public AddAccountWindow(Store store)
    {
        InitializeComponent();
        _store = store;
    }

    /// <summary>用户成功添加的账户；取消或直接关闭时为 null。</summary>
    public Account? AddedAccount { get; private set; }

    private void Offline_Click(object sender, RoutedEventArgs e)
    {
        var name = TextPromptWindow.Prompt(this, "添加离线账户",
            "输入离线账户名：2–16 位字母、数字或下划线；离线账户无需密码。", "");
        if (name is null) return;

        name = name.Trim();
        var error = AccountsViewModel.OfflineNameError(_store.Accounts, name);
        if (error.Length > 0)
        {
            ShowError(error);
            return;
        }

        AddedAccount = new Account
        {
            Type = "offline",
            Name = name,
            Uuid = Store.OfflineUuid(name),
        };
        DialogResult = true;
        Close();
    }

    private void Microsoft_Click(object sender, RoutedEventArgs e) => OpenLogin(0);

    private void ThirdParty_Click(object sender, RoutedEventArgs e) => OpenLogin(1);

    /// <summary>打开登录窗口；登录成功后带回账户并关闭选择器，取消则留在选择器里。</summary>
    private void OpenLogin(int startTab)
    {
        var login = new LoginWindow(_store, startTab) { Owner = this };
        if (login.ShowDialog() != true || login.AddedAccount is not { } account) return;
        AddedAccount = account;
        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
