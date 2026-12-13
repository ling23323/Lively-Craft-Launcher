using System.IO;
using System.Net.Http;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 第三方（authlib-injector）支持：准备 authlib-injector.jar，并生成启动所需的 JVM 参数。
/// 没有它时第三方账号只能在离线服使用，正版校验服会返回 Invalid session。
/// </summary>
public static class AuthlibInjector
{
    private const string BmclapiLatest = "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/latest.json";
    private const string GithubLatest = "https://github.com/yushijinhun/authlib-injector/releases/latest/download/authlib-injector.jar";

    public static string JarPath => Path.Combine(Paths.Root, "authlib-injector.jar");

    /// <summary>全局共享 HttpClient：避免每次下载都新建连接池（长时间运行会耗尽 Socket）；下载上限 90 秒。</summary>
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LivelyCraftLauncher");
        return client;
    }

    /// <summary>确保 jar 存在；优先 BMCLAPI 镜像，失败再回退 GitHub。返回是否可用。</summary>
    public static async Task<bool> EnsureAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        try
        {
            var jar = JarPath;
            if (File.Exists(jar) && new FileInfo(jar).Length > 100_000) return true;
            Directory.CreateDirectory(Paths.Root);

            var url = await ResolveDownloadUrlAsync(ct).ConfigureAwait(false);
            progress?.Report("下载 authlib-injector…");
            var bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            // 下载结果必须是真 ZIP：镜像返回 HTML 错误页 / 半截文件时直接丢弃，避免写出坏 jar。
            if (!LooksLikeValidJar(bytes))
            {
                AppServices.Log($"authlib-injector 下载内容无效（{bytes.Length} 字节，来源 {url}），已丢弃。");
                return false;
            }
            var part = jar + ".part";
            await File.WriteAllBytesAsync(part, bytes, ct).ConfigureAwait(false);
            File.Move(part, jar, true);
            AppServices.Log($"authlib-injector 已下载：{jar}（{bytes.Length} 字节）");
            return true;
        }
        catch (Exception ex)
        {
            AppServices.Log("下载 authlib-injector 失败：" + ex.Message);
            return false;
        }
    }

    private static async Task<string> ResolveDownloadUrlAsync(CancellationToken ct)
    {
        try
        {
            // 共享 HttpClient 的 Timeout 是给下载 jar 用的 90 秒；解析镜像地址只是个小请求，单独限 20 秒。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var json = await Http.GetStringAsync(BmclapiLatest, timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            // 只接受 https 绝对地址：http 明文地址可被中间人替换成任意 jar，相对地址也无从解析。
            if (doc.RootElement.TryGetProperty("download_url", out var url)
                && url.GetString() is { Length: > 0 } link
                && Uri.TryCreate(link.Trim(), UriKind.Absolute, out var parsed)
                && parsed.Scheme == Uri.UriSchemeHttps)
            {
                return parsed.ToString();
            }
            AppServices.Log("authlib-injector 镜像返回的 download_url 不是 https 绝对地址，已回退 GitHub。");
        }
        catch (Exception ex)
        {
            AppServices.Log("获取 authlib-injector 镜像地址失败，回退 GitHub：" + ex.Message);
        }
        return GithubLatest;
    }

    /// <summary>
    /// 校验下载到的 jar：必须是 ZIP（前 4 字节 <c>PK\x03\x04</c>）且大小在 100 KB–32 MB 之间，
    /// 避免把错误页 / 半截文件当成 authlib-injector 写进数据目录（启动时只会看到 Invalid agent）。
    /// </summary>
    private static bool LooksLikeValidJar(byte[] bytes)
    {
        if (bytes.Length is < 100_000 or > 32 * 1024 * 1024) return false;
        return bytes.Length >= 4
               && bytes[0] == 0x50 && bytes[1] == 0x4B && bytes[2] == 0x03 && bytes[3] == 0x04;
    }

    /// <summary>把 authlib-injector 与 API 主机参数加入 JVM 参数（仅第三方账户且已准备 jar）。</summary>
    public static void AppendJvmArguments(List<string> jvm, Account? account)
    {
        if (account is not { Type: "thirdparty" } || string.IsNullOrWhiteSpace(account.AuthlibUrl)) return;
        var api = account.AuthlibUrl.Trim().TrimEnd('/');
        if (File.Exists(JarPath))
        {
            jvm.Add($"-javaagent:{JarPath}={api}");
        }
        jvm.Add($"-Dminecraft.api.auth.host={api}");
        jvm.Add($"-Dminecraft.api.account.host={api}");
        jvm.Add($"-Dminecraft.api.session.host={api}");
        jvm.Add($"-Dminecraft.api.services.host={api}");
    }
}
