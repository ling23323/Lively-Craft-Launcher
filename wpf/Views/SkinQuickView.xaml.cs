using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>「皮肤与披风」应用内弹层：只显示账户头像，不浏览皮肤库。</summary>
public partial class SkinQuickView : UserControl
{
    private readonly Store _store;
    private readonly Account? _account;

    public SkinQuickView(Store store)
    {
        InitializeComponent();
        _store = store;
        _account = store.ActiveAccount;
        RefreshUi();
        if (_account is null) ShowStatus("还没有账户，请先添加账户。", warning: true);
        else if (AccountSkins.IsThirdPartyAccount(_account))
            ShowStatus("第三方账户的皮肤与披风以认证服务器为准；点「重新获取」可刷新。");
        else
            ShowStatus("选择文件后会自动保存到数据目录；之后可随时在这里重新选择。");
    }

    private void RefreshUi()
    {
        var account = _account;
        var thirdParty = AccountSkins.IsThirdPartyAccount(account);
        AccountNameText.Text = account?.Name ?? "未登录";
        // 与账户行同一套头像解析：优先本地 / 已缓存头像；离线账户可借用微软账户头像（不破坏现有逻辑）。
        AvatarImage.Source = account is null
            ? null
            : PageImages.LoadHead(AccountSkins.ResolveHeadSource(_store, account)) ?? PageImages.DefaultHeadFor(account);
        SkinInfoText.Text = account is null
            ? ""
            : AccountSkins.DescribeSkinSource(account) + " · " + AccountSkins.DescribeCapeSource(account);

        // 第三方账户隐藏本地 PNG 覆盖入口，只显示「重新获取第三方皮肤与披风」；离线 / 微软保持本地皮肤功能。
        LocalActionsGrid.Visibility = account is not null && !thirdParty ? Visibility.Visible : Visibility.Collapsed;
        ThirdPartyActionsPanel.Visibility = thirdParty ? Visibility.Visible : Visibility.Collapsed;
        IntroText.Text = thirdParty
            ? "第三方账户的皮肤与披风以认证服务器纹理为准；可重新获取最新纹理，不能使用 PNG 覆盖。"
            : "更换当前账户的皮肤与披风；保存后账户头像使用皮肤头部。";
        PreviewNoteText.Text = thirdParty
            ? "头像 / 皮肤预览会立即更新；重新获取成功后立即刷新，不会影响游戏内已有皮肤。"
            : "头像 / 皮肤预览会立即更新，不会影响游戏内已有皮肤。";
        FooterNoteText.Text = thirdParty
            ? "重新获取成功后立即写入当前账户并刷新头像；关闭弹层即可返回。"
            : "更换后立即写入当前账户；关闭弹层即可返回。";
    }

    private void PickSkin_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) { ShowStatus("请先添加账户。", warning: true); return; }
        if (AccountSkins.IsThirdPartyAccount(_account))
        {
            ShowStatus("第三方账户的皮肤由认证服务器提供，不能使用 PNG 覆盖；请点「重新获取第三方皮肤与披风」。", warning: true);
            return;
        }
        var path = PickPng("选择皮肤 PNG");
        if (path is null) return;
        var saved = CopyToSkins(path);
        if (saved is null) { ShowStatus("保存皮肤文件失败，请检查数据目录权限后重试。", warning: true); return; }
        _account.SkinPath = saved;
        _account.AvatarPath = saved;
        _store.Save();
        // 账户页 / 主页订阅了 AccountSkins.Updated：立即刷新头像与来源文案。
        AccountSkins.NotifyUpdated();
        RefreshUi();
        ShowStatus("皮肤已保存。");
    }

    private void PickCape_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) { ShowStatus("请先添加账户。", warning: true); return; }
        if (AccountSkins.IsThirdPartyAccount(_account))
        {
            ShowStatus("第三方账户的披风由认证服务器提供，不能使用 PNG 覆盖；请点「重新获取第三方皮肤与披风」。", warning: true);
            return;
        }
        var path = PickPng("选择披风 PNG");
        if (path is null) return;
        var saved = CopyToSkins(path);
        if (saved is null) { ShowStatus("保存披风文件失败，请检查数据目录权限后重试。", warning: true); return; }
        _account.CapePath = saved;
        _store.Save();
        AccountSkins.NotifyUpdated();
        RefreshUi();
        ShowStatus("披风已保存。");
    }

    /// <summary>
    /// 第三方账户专用：向认证服务器强制重新获取 textures 并缓存；成功后更新账户并立即刷新头像 / 状态，
    /// 失败保留原皮肤并提示。按钮在请求期间禁用，避免重复点击。
    /// </summary>
    private async void RefreshThirdParty_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) { ShowStatus("请先添加账户。", warning: true); return; }
        if (!AccountSkins.IsThirdPartyAccount(_account))
        {
            ShowStatus("当前账户不是第三方账户，无需重新获取认证服务器纹理。", warning: true);
            return;
        }
        if (!RefreshThirdPartyButton.IsEnabled) return;

        RefreshThirdPartyButton.IsEnabled = false;
        var previousContent = RefreshThirdPartyButton.Content;
        RefreshThirdPartyButton.Content = "正在重新获取…";
        ShowStatus("正在向第三方认证服务器获取最新皮肤与披风…");
        try
        {
            var result = await AccountSkins.RefreshThirdPartyTexturesAsync(_account, _store);
            RefreshUi();
            ShowStatus(result.Message, warning: !result.Ok);
        }
        catch (Exception ex)
        {
            AppServices.Log("重新获取第三方皮肤与披风失败：" + ex.Message);
            RefreshUi();
            ShowStatus("重新获取失败，已保留原皮肤：" + ex.Message, warning: true);
        }
        finally
        {
            RefreshThirdPartyButton.IsEnabled = true;
            RefreshThirdPartyButton.Content = previousContent;
        }
    }

    /// <summary>底部状态提示：失败用红色，成功 / 进行中用次要文字色。</summary>
    private void ShowStatus(string message, bool warning = false)
    {
        StatusText.Text = message;
        var brush = (warning ? TryFindResource("RedBrush") : TryFindResource("MutedBrush")) as Brush;
        if (brush is not null) StatusText.Foreground = brush;
    }

    private static string? PickPng(string title)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            Filter = "PNG 图片 (*.png)|*.png",
            CheckFileExists = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string? CopyToSkins(string source)
    {
        try
        {
            var dir = Path.Combine(Paths.Root, "skins");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".png");
            File.Copy(source, dest, overwrite: true);
            return dest;
        }
        catch (Exception ex)
        {
            AppServices.Log("保存皮肤/披风文件失败：" + ex.Message);
            return null;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}
