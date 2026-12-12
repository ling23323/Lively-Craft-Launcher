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

    private async void UploadSkin_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) return;
        if (string.IsNullOrWhiteSpace(_account.SkinPath) || !File.Exists(_account.SkinPath))
        {
            StatusText.Text = "先更换并保存皮肤，再上传。";
            return;
        }
        await UploadAsync(_account.SkinPath, isCape: false);
    }

    private async void UploadCape_Click(object sender, RoutedEventArgs e)
    {
        if (_account is null) return;
        if (string.IsNullOrWhiteSpace(_account.CapePath) || !File.Exists(_account.CapePath))
        {
            StatusText.Text = "先更换并保存披风，再上传。";
            return;
        }
        await UploadAsync(_account.CapePath, isCape: true);
    }

    private async Task UploadAsync(string path, bool isCape)
    {
        if (_account is null) return;
        var token = AccountTokens.Get(_account.Id);
        if (string.IsNullOrWhiteSpace(token))
        {
            StatusText.Text = "登录已过期，请到账户页重新登录后再上传。";
            return;
        }
        var baseUrl = (_account.AuthlibUrl ?? "").Trim().TrimEnd('/');
        if (baseUrl.Length == 0)
        {
            StatusText.Text = "该账户没有记录认证服务器地址，无法上传。";
            return;
        }
        StatusText.Text = isCape ? "正在上传披风…" : "正在上传皮肤…";
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var form = new System.Net.Http.MultipartFormDataContent();
            var bytes = await File.ReadAllBytesAsync(path);
            var file = new System.Net.Http.ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            form.Add(file, "file", Path.GetFileName(path));
            if (!isCape) form.Add(new System.Net.Http.StringContent("classic"), "model");
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post,
                baseUrl + (isCape ? "/api/cape" : "/api/skin")) { Content = form };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                StatusText.Text = isCape ? "披风已上传到皮肤站。" : "皮肤已上传到皮肤站。";
                return;
            }
            var body = await response.Content.ReadAsStringAsync();
            StatusText.Text = $"上传失败（{(int)response.StatusCode}）：{(body.Length > 200 ? body[..200] : body)}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "上传失败：" + ex.Message;
        }
    }

        /// <summary>校验 PNG 是否可解码且尺寸符合皮肤 / 披风要求。</summary>
    private static bool ValidateSkin(string path, bool isCape, out string error)
    {
        error = "";
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                stream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var w = frame.PixelWidth;
            var h = frame.PixelHeight;
            if (isCape)
            {
                if (w != 64 || h != 32)
                {
                    error = $"披风尺寸应为 64×32，当前是 {w}×{h}。";
                    return false;
                }
                return true;
            }
            if (!((w == 64 && (h == 64 || h == 32)) || (w == 128 && h == 128)))
            {
                error = $"皮肤尺寸应为 64×64、64×32 或 128×128，当前是 {w}×{h}。";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "无法读取图片：" + ex.Message;
            return false;
        }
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
