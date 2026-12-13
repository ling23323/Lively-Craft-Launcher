using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>下载任意 URL 的自定义文件，支持 .part 断点续传。</summary>
public partial class CustomDownloadView : UserControl
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private CancellationTokenSource? _cts;

    /// <summary>最近一次成功下载保存到的目录；没有下载过时为空，供「打开文件夹」优先使用。</summary>
    private string _lastSaveDir = "";

    public CustomDownloadView()
    {
        InitializeComponent();
        DirBox.Text = Path.Combine(Paths.Root, "MyDownload");
        // 卡片被关掉（Esc / 点遮罩 / 切页）后必须取消下载：否则后台会继续写盘到结束，
        // 用户既看不到进度也没有取消入口。
        Unloaded += (_, _) =>
        {
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { /* 已完成 */ }
        };
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择保存文件夹" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) DirBox.Text = dialog.FolderName;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;
        var url = UrlBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            StatusText.Text = "请输入有效的 http/https 下载地址。";
            return;
        }

        var dir = DirBox.Text.Trim();
        if (dir.Length == 0) { StatusText.Text = "请选择保存目录。"; return; }
        try { Directory.CreateDirectory(dir); }
        catch (Exception ex) { StatusText.Text = "无法创建目录：" + ex.Message; return; }

        var name = NameBox.Text.Trim();
        if (name.Length == 0) name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        if (name.Length == 0) name = "download.bin";
        var target = Path.Combine(dir, name);
        var part = target + ".part";

        _cts = new CancellationTokenSource();
        StartButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        Progress.Value = 0;
        try
        {
            long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _cts.Token);
            var resumed = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (existing > 0 && !resumed) existing = 0;
            response.EnsureSuccessStatusCode();
            var total = (response.Content.Headers.ContentLength ?? 0) + (resumed ? existing : 0);
            StatusText.Text = resumed ? $"从 {existing / 1024.0 / 1024.0:0.0} MB 继续下载…" : "开始下载…";

            await using (var input = await response.Content.ReadAsStreamAsync(_cts.Token))
            await using (var output = new FileStream(part, resumed ? FileMode.Append : FileMode.Create,
                             FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long done = existing;
                var lastReport = DateTime.UtcNow;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, _cts.Token);
                    if (read <= 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), _cts.Token);
                    done += read;
                    if (total > 0) Progress.Value = Math.Clamp(done * 100.0 / total, 0, 100);
                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 200)
                    {
                        lastReport = DateTime.UtcNow;
                        StatusText.Text = total > 0
                            ? $"{done / 1024.0 / 1024.0:0.0} / {total / 1024.0 / 1024.0:0.0} MB"
                            : $"{done / 1024.0 / 1024.0:0.0} MB";
                    }
                }
            }

            File.Move(part, target, overwrite: true);
            // 记录实际保存目录：文件名里带子目录时也以真实目录为准，供「打开文件夹」使用。
            _lastSaveDir = Path.GetDirectoryName(target) ?? dir;
            Progress.Value = 100;
            StatusText.Text = "下载完成：" + target;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "已取消；下次继续会从断点续传。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "下载失败：" + ex.Message + "（已保留 .part 文件，可重试续传）";
            AppServices.Log("自定义文件下载失败：" + ex);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            StartButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        // 默认打开「最近一次下载保存到的文件夹」；还没下载过时回退到输入框里的保存目录。
        var last = _lastSaveDir.Trim();
        var dir = last.Length > 0 ? last : DirBox.Text.Trim();
        if (dir.Length == 0)
        {
            StatusText.Text = "还没有下载过文件，也没有填写保存目录。";
            return;
        }
        if (!Directory.Exists(dir))
        {
            // 目录被手动删除 / 移动 / 磁盘未就绪时明确提示，避免点了「打开文件夹」却没有任何反应。
            StatusText.Text = last.Length > 0
                ? "上次下载的文件夹已被删除或移动：" + dir
                : "保存目录不存在：" + dir;
            return;
        }
        PageUi.OpenFolder(dir);
        StatusText.Text = "已打开：" + dir;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.CloseModal(null);
}
