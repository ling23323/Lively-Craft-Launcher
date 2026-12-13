using System.IO;
using System.Windows;
using System.Windows.Controls;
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
        if (_account is null) StatusText.Text = "还没有账户，请先添加账户。";
    }

    private void RefreshUi()
    {
        AccountNameText.Text = _account?.Name ?? "未登录";
        AvatarImage.Source = _account is null
            ? null
            : PageImages.LoadHead(_account.SkinPath ?? _account.AvatarPath);
        var haveSkin = !string.IsNullOrWhiteSpace(_account?.SkinPath);
        var haveCape = !string.IsNullOrWhiteSpace(_account?.CapePath);
        SkinInfoText.Text = _account is null
            ? ""
            : (haveSkin ? "已保存皮肤" : "未设置皮肤") + " · " + (haveCape ? "已保存披风" : "未设置披风");
    }

    private void PickSkin_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) { StatusText.Text = "请先添加账户。"; return; }
        var path = PickPng("选择皮肤 PNG");
        if (path is null) return;
        var saved = CopyToSkins(path);
        if (saved is null) return;
        _account.SkinPath = saved;
        _account.AvatarPath = saved;
        _store.Save();
        RefreshUi();
        StatusText.Text = "皮肤已保存。";
    }

    private void PickCape_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) { StatusText.Text = "请先添加账户。"; return; }
        var path = PickPng("选择披风 PNG");
        if (path is null) return;
        var saved = CopyToSkins(path);
        if (saved is null) return;
        _account.CapePath = saved;
        _store.Save();
        RefreshUi();
        StatusText.Text = "披风已保存。";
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
