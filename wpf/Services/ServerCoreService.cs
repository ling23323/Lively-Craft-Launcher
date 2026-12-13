using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LivelyCraft.Services;

/// <summary>可选的客户端 / 服务端核心。（原版与插件服的下载来源与校验方式不同，统一用这个枚举表达。）</summary>
public enum ServerCoreKind
{
    /// <summary>Mojang 官方原版服务端（version JSON 的 downloads.server）。</summary>
    Vanilla,
    /// <summary>Paper（插件服，基于 Spigot，性能优化更好）。</summary>
    Paper,
    /// <summary>Purpur（插件服，在 Paper 上增加更多可调玩法）。</summary>
    Purpur,
}

/// <summary>
/// 服务端核心解析结果。原版返回空 <see cref="Url"/>（交给 ServerService 走 Mojang 版本 JSON），
/// 插件服返回可下载地址与作者提供的校验值；<see cref="Error"/> 非空时表示解析失败（中文可直接展示）。
/// </summary>
public sealed record ServerCoreDownload(string Url, string? Sha1, string? Sha256, long? Size, string Label, string? Error = null)
{
    /// <summary>
    /// Purpur 只提供 MD5（Fill v3 / Paper 提供 SHA-256）。Downloader 只支持 SHA1 校验，
    /// 所以 MD5 单独带着，由 ServerService 在下载完成后自行比对。
    /// </summary>
    public string? Md5 { get; init; }
}

/// <summary>
/// 解析 Paper / Purpur 服务端核心的下载信息：
/// Paper 走 Fill v3（api.papermc.io/v2 已于 2026 年 410 下线），Purpur 走 api.purpurmc.org/v2。
/// 所有网络异常都会被转换成中文 <see cref="ServerCoreDownload.Error"/>，调用方不需要 try/catch。
/// </summary>
public static class ServerCoreService
{
    /// <summary>Paper Fill v3 API 根地址。</summary>
    private const string PaperApiBase = "https://fill.papermc.io/v3";

    /// <summary>Purpur API 根地址。</summary>
    private const string PurpurApiBase = "https://api.purpurmc.org/v2";

    /// <summary>
    /// 共享 HttpClient：UA 与 Downloader 保持一致（PaperMC / Purpur 都要求可识别调用方），
    /// 超时只覆盖「拿到响应」，响应体都是几十 KB 的 JSON，30 秒足够。
    /// </summary>
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
        return client;
    }

    /// <summary>
    /// 核心 key 的取值收敛：只接受 vanilla / paper / purpur（忽略大小写与首尾空白），非法值回退原版。
    /// </summary>
    public static string Normalize(string? core) => (core ?? "").Trim().ToLowerInvariant() switch
    {
        "paper" => "paper",
        "purpur" => "purpur",
        _ => "vanilla",
    };

    /// <summary>核心 key 对应的枚举值（非法值按原版处理）。</summary>
    public static ServerCoreKind KindOf(string? core) => Normalize(core) switch
    {
        "paper" => ServerCoreKind.Paper,
        "purpur" => ServerCoreKind.Purpur,
        _ => ServerCoreKind.Vanilla,
    };

    /// <summary>界面下拉 / 日志里展示的核心名称。</summary>
    public static string LabelOf(string? core) => Normalize(core) switch
    {
        "paper" => "Paper（插件服）",
        "purpur" => "Purpur（插件服，功能更多）",
        _ => "原版",
    };

    /// <summary>
    /// 解析指定核心在某个 Minecraft 版本下的最新构建。
    /// vanilla 返回空 Url（表示「交给调用方走 Mojang 逻辑」）；paper / purpur 返回下载地址、校验值与展示标签；
    /// 解析失败时返回带中文 <see cref="ServerCoreDownload.Error"/> 的结果，不抛异常。
    /// </summary>
    public static async Task<ServerCoreDownload> ResolveAsync(string core, string mcVersion, CancellationToken ct = default)
    {
        var normalized = Normalize(core);
        var version = (mcVersion ?? "").Trim();
        if (normalized == "vanilla")
        {
            // Url 为空表示交给调用方：原版服务端文件在 Mojang 版本 JSON 里。
            return new ServerCoreDownload("", null, null, null, "原版", Error: null);
        }

        if (version.Length == 0)
        {
            var label = LabelOf(normalized);
            return new ServerCoreDownload("", null, null, null, label, $"当前版本没有版本号，无法解析 {label} 服务端构建。");
        }

        try
        {
            return normalized == "paper"
                ? await ResolvePaperAsync(version, ct).ConfigureAwait(false)
                : await ResolvePurpurAsync(version, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            var label = LabelOf(normalized);
            return new ServerCoreDownload("", null, null, null, label, $"解析 {label} 服务端构建已取消。");
        }
        catch (TaskCanceledException)
        {
            // HttpClient.Timeout 触发时抛的是 TaskCanceledException（不是用户取消），单独给出超时提示。
            var name = ApiNameOf(normalized);
            return new ServerCoreDownload("", null, null, null, LabelOf(normalized), $"访问 {name} API 超时，请检查网络或稍后重试。");
        }
        catch (Exception ex)
        {
            var name = ApiNameOf(normalized);
            return new ServerCoreDownload(
                "", null, null, null, LabelOf(normalized), $"无法访问 {name} API，请检查网络或稍后重试（{ex.Message}）。");
        }
    }

    /// <summary>Paper Fill v3 的「某版本最新构建」查询地址（纯函数，便于测试与排查）。</summary>
    public static string PaperLatestBuildUrl(string mcVersion)
        => $"{PaperApiBase}/projects/paper/versions/{Uri.EscapeDataString((mcVersion ?? "").Trim())}/builds/latest";

    /// <summary>Purpur 某版本的信息地址（含 builds.latest）。</summary>
    public static string PurpurVersionUrl(string mcVersion)
        => $"{PurpurApiBase}/purpur/{Uri.EscapeDataString((mcVersion ?? "").Trim())}";

    /// <summary>Purpur 某个构建的元数据地址（含 md5）。</summary>
    public static string PurpurBuildUrl(string mcVersion, string build)
        => $"{PurpurApiBase}/purpur/{Uri.EscapeDataString((mcVersion ?? "").Trim())}/{Uri.EscapeDataString((build ?? "").Trim())}";

    /// <summary>
    /// Purpur 构建的下载地址；其它核心（原版走 Mojang、Paper 走 Fill v3 返回的 url）返回 null。
    /// 纯函数，便于离线测试。
    /// </summary>
    public static string? BuildDownloadUrl(string? core, string mcVersion, string? build)
    {
        if (Normalize(core) != "purpur" || string.IsNullOrWhiteSpace(build)) return null;
        return PurpurBuildUrl(mcVersion, build!) + "/download";
    }

    /// <summary>解析 Fill v3「最新构建」JSON（纯函数，便于离线测试）；无法识别时返回 null。</summary>
    public static ServerCoreDownload? ParsePaperLatest(string json, string mcVersion)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject root ? PaperDownloadFrom(root, mcVersion) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>解析 Purpur 版本信息 JSON 里的最新构建号（纯函数）；无法识别时返回 null。</summary>
    public static string? ParsePurpurLatestBuild(string json)
    {
        try
        {
            var latest = (JsonNode.Parse(json) as JsonObject)?["builds"] is JsonObject builds
                ? builds["latest"]?.ToString()
                : null;
            return string.IsNullOrWhiteSpace(latest) ? null : latest;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>解析 Purpur 构建元数据 JSON：返回 md5 与渠道（metadata.type 缺失时为 null）。</summary>
    public static (string? Md5, string? Type) ParsePurpurBuildMeta(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root) return (null, null);
            var md5 = root["md5"]?.ToString();
            var type = (root["metadata"] as JsonObject)?["type"]?.ToString();
            return (BlankToNull(md5), BlankToNull(type));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>Paper：请求 Fill v3 的最新构建，取 server:default（缺失时取第一个下载项）。</summary>
    private static async Task<ServerCoreDownload> ResolvePaperAsync(string mcVersion, CancellationToken ct)
    {
        var label = LabelOf("paper");
        using var response = await Client
            .GetAsync(PaperLatestBuildUrl(mcVersion), HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return response.StatusCode == HttpStatusCode.NotFound
                ? new ServerCoreDownload("", null, null, null, label, $"Paper 没有 {mcVersion} 的构建，可改用原版 / Purpur。")
                : new ServerCoreDownload(
                    "", null, null, null, label, $"无法访问 PaperMC API（HTTP {(int)response.StatusCode}），请检查网络或稍后重试。");
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParsePaperLatest(body, mcVersion)
            ?? new ServerCoreDownload("", null, null, null, label, "PaperMC API 返回了无法识别的内容，请稍后重试。");
    }

    /// <summary>Purpur：先取 builds.latest，再取构建元数据（md5 / channel），最后用 HEAD 拿文件大小。</summary>
    private static async Task<ServerCoreDownload> ResolvePurpurAsync(string mcVersion, CancellationToken ct)
    {
        var label = LabelOf("purpur");
        string? latest;
        using (var response = await Client
            .GetAsync(PurpurVersionUrl(mcVersion), HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode)
            {
                return response.StatusCode == HttpStatusCode.NotFound
                    ? new ServerCoreDownload("", null, null, null, label, $"Purpur 没有 {mcVersion} 的构建，可改用原版 / Paper。")
                    : new ServerCoreDownload(
                        "", null, null, null, label, $"无法访问 Purpur API（HTTP {(int)response.StatusCode}），请检查网络或稍后重试。");
            }
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            latest = ParsePurpurLatestBuild(body);
        }

        if (string.IsNullOrWhiteSpace(latest))
        {
            return new ServerCoreDownload("", null, null, null, label, $"Purpur 没有 {mcVersion} 的可用构建，可改用原版 / Paper。");
        }

        string? md5 = null;
        string? type = null;
        using (var response = await Client
            .GetAsync(PurpurBuildUrl(mcVersion, latest), HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false))
        {
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                (md5, type) = ParsePurpurBuildMeta(body);
            }
            // 构建元数据只用来补充校验值与渠道名，拿不到时仍然可以下载。
        }

        var url = BuildDownloadUrl("purpur", mcVersion, latest)!;
        // 下载地址本身没有大小信息（接口返回 200 + Content-Length），用 HEAD 探测一次；
        // 拿不到时 Size 为 null，Downloader 会退化成按响应头显示进度。
        var size = await TryGetSizeAsync(url, ct).ConfigureAwait(false);
        var buildLabel = $"Purpur {mcVersion} build {latest}" + (type is null ? "" : $"（{type}）");
        return new ServerCoreDownload(url, null, null, size, buildLabel) { Md5 = md5 };
    }

    /// <summary>从 Fill v3 JSON 根节点提取下载信息；缺少必要字段时返回 null。</summary>
    private static ServerCoreDownload? PaperDownloadFrom(JsonObject root, string mcVersion)
    {
        if (root["downloads"] is not JsonObject downloads) return null;
        var entry = downloads["server:default"] as JsonObject;
        if (entry is null)
        {
            // 接口以后若改掉 "server:default" 键名，退回第一个下载项，避免整个插件服不可用。
            foreach (var pair in downloads)
            {
                if (pair.Value is JsonObject candidate)
                {
                    entry = candidate;
                    break;
                }
            }
        }
        if (entry is null) return null;

        var url = entry["url"]?.ToString();
        if (string.IsNullOrWhiteSpace(url)) return null;

        var id = root["id"]?.ToString() ?? "";
        var channel = root["channel"]?.ToString() ?? "";
        var sha256 = BlankToNull((entry["checksums"] as JsonObject)?["sha256"]?.ToString());
        var size = long.TryParse(entry["size"]?.ToString(), out var parsed) ? parsed : (long?)null;
        var label = $"Paper {mcVersion} build {id}" + (string.IsNullOrWhiteSpace(channel) ? "" : $"（{channel}）");
        return new ServerCoreDownload(url, null, sha256, size, label);
    }

    /// <summary>
    /// HEAD 请求拿 Content-Length（Purpur 下载接口不提供大小）。失败返回 null：
    /// 大小只影响下载进度展示与「跳过下载」判断，拿不到不影响部署本身。
    /// </summary>
    private static async Task<long?> TryGetSizeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>API 的站点名（错误文案里使用）。</summary>
    private static string ApiNameOf(string core) => Normalize(core) == "paper" ? "PaperMC" : "Purpur";

    /// <summary>空白字符串转 null，避免把 "" 当作有效校验值 / 渠道名。</summary>
    private static string? BlankToNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
