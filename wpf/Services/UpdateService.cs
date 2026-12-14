using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace LivelyCraft.Services;

public sealed record UpdateInfo(string Version, string Url, string? Sha256, string? Notes);

/// <summary>
/// 启动器自更新：读取可配置的 JSON 清单（version / url / sha256 / notes），下载到数据目录，
/// 下次启动时用一个临时批处理替换自身 exe 并重启。没有配置清单地址时不联网、不伪造更新源。
/// </summary>
public static class UpdateService
{
    public static string CurrentVersion
    {
        get
        {
            var version = Assembly.GetEntryAssembly()?.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    private static string UpdateDir => Path.Combine(Paths.Root, "update");
    public static string PendingPath => Path.Combine(UpdateDir, "Lively Craft Launcher.exe.new");

    /// <summary>全局共享 HttpClient：避免每次检查/下载更新都新建连接池；下载大文件最多 120 秒。</summary>
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LivelyCraftLauncher");
        return client;
    }

    public static async Task<UpdateInfo?> CheckAsync(string manifestUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(manifestUrl)) return null;
        if (!Uri.TryCreate(manifestUrl.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("更新清单地址无效，需要以 http:// 或 https:// 开头的完整地址。");
        }

        // 共享 HttpClient 的 Timeout 是给下载用的 120 秒；清单只是小请求，单独限 20 秒。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var json = await Http.GetStringAsync(uri, timeout.Token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var version = root.TryGetProperty("version", out var v) ? v.GetString() : null;
        var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException("更新清单缺少 version 或 url 字段。");
        var sha = root.TryGetProperty("sha256", out var s) ? s.GetString() : null;
        // 没有 sha256 就无法确认下载到的 exe 是发布者放出的文件：宁可拒绝更新，也不执行未校验的程序。
        if (string.IsNullOrWhiteSpace(sha))
            throw new InvalidOperationException("出于安全原因拒绝安装未校验的更新包：更新清单缺少 sha256 字段。");
        var notes = root.TryGetProperty("notes", out var n) ? n.GetString() : null;
        return new UpdateInfo(version.Trim(), url.Trim(), sha.Trim(), notes);
    }

    public static bool IsNewer(string remoteVersion)
    {
        var normalized = remoteVersion.Trim().TrimStart('v', 'V');
        return Version.TryParse(normalized, out var remote)
               && Version.TryParse(CurrentVersion, out var current)
               && remote > current;
    }

    /// <summary>下载新版本到数据目录（先 .part，校验 SHA-256 后改名为 .new）。</summary>
    public static async Task DownloadAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(UpdateDir);
        using var response = await Http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"下载更新失败：HTTP {(int)response.StatusCode}");

        var total = response.Content.Headers.ContentLength ?? 0;
        var part = PendingPath + ".part";
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
        {
            var buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                readTotal += read;
                if (total > 0) progress?.Report(Math.Min(100, readTotal * 100.0 / total));
            }
        }

        // 空文件显然不是可执行程序：不让它进入「待安装」状态，避免下次启动替换出一个打不开的 exe。
        var downloadedBytes = new FileInfo(part).Length;
        if (downloadedBytes <= 0)
        {
            try { File.Delete(part); } catch { /* ignore */ }
            throw new InvalidOperationException("更新包下载失败：文件为空。");
        }

        if (!string.IsNullOrWhiteSpace(info.Sha256))
        {
            var actual = await Sha256OfFileAsync(part, ct).ConfigureAwait(false);
            if (!string.Equals(actual, info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { /* ignore */ }
                throw new InvalidOperationException("更新包 SHA-256 校验失败，已删除下载文件。");
            }
        }

        File.Move(part, PendingPath, overwrite: true);
    }

    /// <summary>启动时检查是否有已下载的更新；有则拉起批处理等待本进程退出后替换并重启。</summary>
    public static bool TryApplyPendingUpdate()
    {
        try
        {
            if (!File.Exists(PendingPath)) return false;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                AppServices.Log("待安装更新存在，但无法定位当前 exe。");
                return false;
            }

            var script = Path.Combine(UpdateDir, "apply-update.cmd");
            var lines = new[]
            {
                "@echo off",
                "chcp 65001 >nul",
                "timeout /t 2 /nobreak >nul",
                $"move /y \"{PendingPath}\" \"{exe}\" >nul",
                $"start \"\" \"{exe}\"",
                "del \"%~f0\"",
            };
            File.WriteAllLines(script, lines);
            // 用 ArgumentList 逐项传参：脚本路径可能含空格或引号，手工拼接容易把参数拆错。
            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(script);
            Process.Start(startInfo);
            AppServices.Log($"已启动更新替换脚本，新版本：{PendingPath}");
            return true;
        }
        catch (Exception ex)
        {
            AppServices.Log("应用待安装更新失败：" + ex.Message);
            return false;
        }
    }

    private static async Task<string> Sha256OfFileAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
