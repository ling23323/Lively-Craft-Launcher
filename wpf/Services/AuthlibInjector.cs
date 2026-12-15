using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    /// <summary>最近一次准备失败的原因（供启动流程展示给用户）。</summary>
    public static string LastError { get; private set; } = "";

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
        LastError = "";
        try
        {
            var jar = JarPath;
            if (IsUsableJar(jar)) return true;
            if (File.Exists(jar))
            {
                AppServices.Log($"authlib-injector 现有文件无效，重新下载：{jar}");
                try { File.Delete(jar); } catch { /* 文件被占用时让后续写入报错并记录 */ }
            }
            Directory.CreateDirectory(Paths.Root);

            var url = await ResolveDownloadUrlAsync(ct).ConfigureAwait(false);
            progress?.Report("下载 authlib-injector…");
            var bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            // 下载结果必须是真 ZIP：镜像返回 HTML 错误页 / 半截文件时直接丢弃，避免写出坏 jar。
            if (!LooksLikeValidJar(bytes))
            {
                LastError = "下载内容不是有效的 authlib-injector jar";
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
            LastError = ex.Message;
            AppServices.Log("下载 authlib-injector 失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>检查已有 jar 是否可用：大小合理且开头是 ZIP（PK\x03\x04），避免信任半截 / 错误页文件。</summary>
    private static bool IsUsableJar(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 100_000 or > 32 * 1024 * 1024) return false;
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            return stream.Read(header) == 4
                   && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04;
        }
        catch
        {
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

    /// <summary>
    /// 第三方账户 + CustomSkinLoader：把与认证服务器同域的皮肤站加载器排到 Mojang 前面。
    /// CustomSkinLoader 默认顺序是 Mojang 优先；当第三方账户的用户名恰好和某个正版账户重名时，
    /// 它会先加载那个正版账户的皮肤，导致游戏里看到的不是第三方账户皮肤。
    /// 只在实例里确实存在 CustomSkinLoader 配置、且能匹配到同域皮肤站时调整，不改其它项目。
    /// </summary>
    public static bool PrioritizeCustomSkinLoader(string instanceDir, string? authlibUrl)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instanceDir) || string.IsNullOrWhiteSpace(authlibUrl)) return false;
            var configPath = Path.Combine(instanceDir, "CustomSkinLoader", "CustomSkinLoader.json");
            if (!File.Exists(configPath)) return false;
            if (!Uri.TryCreate(authlibUrl.Trim(), UriKind.Absolute, out var authUri)) return false;

            var root = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            if (root?["loadlist"] is not JsonArray loadlist) return false;

            var items = loadlist.ToList();
            var authHost = authUri.Host;
            bool Matches(JsonNode? node)
            {
                if (node is not JsonObject obj) return false;
                var type = obj["type"]?.GetValue<string>() ?? "";
                if (type is not ("CustomSkinAPI" or "CustomSkinAPIPlus" or "UniSkinAPI")) return false;
                var raw = obj["root"]?.GetValue<string>() ?? "";
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var siteUri)) return false;
                var host = siteUri.Host;
                return string.Equals(host, authHost, StringComparison.OrdinalIgnoreCase)
                       || host.EndsWith("." + authHost, StringComparison.OrdinalIgnoreCase)
                       || authHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase);
            }
            bool IsGameProfile(JsonNode? node)
                => node is JsonObject obj
                   && string.Equals(obj["type"]?.GetValue<string>(), "GameProfile", StringComparison.OrdinalIgnoreCase);

            var matched = items.Where(Matches).ToList();
            if (matched.Count == 0) return false;

            // 目标顺序：GameProfile（若存在）→ 匹配的第三方皮肤站 → 其它保持原顺序。
            var desired = new List<JsonNode?>();
            desired.AddRange(items.Where(IsGameProfile));
            desired.AddRange(matched);
            foreach (var item in items)
            {
                if (!desired.Contains(item)) desired.Add(item);
            }
            if (items.SequenceEqual(desired)) return false;

            root["loadlist"] = new JsonArray(desired.Select(node => node?.DeepClone()).ToArray());
            File.WriteAllText(configPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            AppServices.Log($"已调整 CustomSkinLoader 加载顺序：优先 {string.Join(" / ", matched.Select(m => m?["name"]?.GetValue<string>() ?? "第三方皮肤站"))}（匹配 {authHost}），避免同名 Mojang 账户覆盖皮肤。");
            return true;
        }
        catch (Exception ex)
        {
            AppServices.Log("调整 CustomSkinLoader 加载顺序失败：" + ex.Message);
            return false;
        }
    }
}
