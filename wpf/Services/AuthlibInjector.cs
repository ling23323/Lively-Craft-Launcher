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
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LivelyCraftLauncher");
            var bytes = await http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            if (bytes.Length < 100_000) return false;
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
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var json = await http.GetStringAsync(BmclapiLatest, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("download_url", out var url) && url.GetString() is { Length: > 0 } link)
                return link;
        }
        catch (Exception ex)
        {
            AppServices.Log("获取 authlib-injector 镜像地址失败，回退 GitHub：" + ex.Message);
        }
        return GithubLatest;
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
