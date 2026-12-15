using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace LivelyCraft.Services;

/// <summary>日志上传结果：成功时 Url 为第三方公开链接，失败时 Error 为可展示原因。</summary>
public sealed record LogShareResult(bool Ok, string Url, string Error);

/// <summary>
/// 可选的日志上传：把用户确认后的分享报告发送到第三方公开粘贴站 mclo.gs。
/// 启动器本身不运营上传服务；调用方必须先向用户明确说明「公开链接」与隐私风险并取得确认。
/// 上传内容由调用方完成脱敏（见 ToolsView.BuildShareReportText / SanitizeForShare），本服务只负责传输与结果校验。
/// </summary>
public static class LogShareService
{
    public const string SiteName = "mclo.gs";
    public const string SiteUrl = "https://mclo.gs/";
    public const string UploadUrl = "https://api.mclo.gs/1/log";

    /// <summary>单次上传上限（UTF-8 字节）：超过时要求用户先截取相关片段，避免把整份超大日志发出去。</summary>
    public const int MaxContentBytes = 1_000_000;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(35) };
        try
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
        }
        catch
        {
            /* UA 添加失败不影响上传 */
        }
        return client;
    }

    /// <summary>
    /// 上传分享报告到 mclo.gs。所有异常都转成 <see cref="LogShareResult"/>，不抛给 UI；
    /// 只有 <paramref name="ct"/> 主动取消时返回「上传已取消」。
    /// </summary>
    public static async Task<LogShareResult> UploadAsync(string? content, CancellationToken ct = default)
    {
        var text = content ?? "";
        if (string.IsNullOrWhiteSpace(text)) return new LogShareResult(false, "", "没有可上传的日志内容。");
        var bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes > MaxContentBytes)
        {
            return new LogShareResult(false, "",
                $"日志内容过大（约 {bytes / 1024.0 / 1024.0:0.0} MB，上限 {MaxContentBytes / 1024.0 / 1024.0:0} MB），请先只保留相关片段再上传。");
        }

        try
        {
            using var body = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("content", text),
            });
            using var response = await Http.PostAsync(UploadUrl, body, ct).ConfigureAwait(false);
            var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var parsed = ParseUploadResponse(raw);
                var detail = parsed.Ok ? $"HTTP {(int)response.StatusCode}" : parsed.Error;
                return new LogShareResult(false, "", "上传失败：" + detail);
            }
            return ParseUploadResponse(raw);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new LogShareResult(false, "", "上传已取消。");
        }
        catch (Exception ex)
        {
            AppServices.Log("上传日志到 mclo.gs 失败：" + ex.Message);
            return new LogShareResult(false, "", "上传失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 解析 mclo.gs 的 JSON 响应：成功时必须有 success=true 且 url 是 mclo.gs 的 https 链接；
    /// 失败时读取 error 字段（缺省时给出通用错误）。便于测试与防止把其它站点的链接当成上传结果。
    /// </summary>
    public static LogShareResult ParseUploadResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new LogShareResult(false, "", "上传失败：服务返回空响应。");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new LogShareResult(false, "", "上传失败：服务返回格式异常。");
            }
            var ok = doc.RootElement.TryGetProperty("success", out var success)
                     && success.ValueKind == JsonValueKind.True;
            if (ok)
            {
                var url = doc.RootElement.TryGetProperty("url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String
                    ? (urlElement.GetString() ?? "").Trim()
                    : "";
                if (!IsAllowedShareUrl(url))
                {
                    return new LogShareResult(false, "", "上传失败：服务返回的链接不是 mclo.gs 地址。");
                }
                return new LogShareResult(true, url, "");
            }
            var error = doc.RootElement.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String
                ? (errorElement.GetString() ?? "").Trim()
                : "";
            return new LogShareResult(false, "", "上传失败：" + (error.Length > 0 ? error : "服务未返回成功状态。"));
        }
        catch (JsonException)
        {
            return new LogShareResult(false, "", "上传失败：服务返回的不是有效 JSON。");
        }
        catch (Exception ex)
        {
            return new LogShareResult(false, "", "上传失败：" + ex.Message);
        }
    }

    /// <summary>只接受 https 的 mclo.gs 链接（含子域），避免把恶意/错误地址展示成可点击的分享链接。</summary>
    private static bool IsAllowedShareUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host;
        return string.Equals(host, "mclo.gs", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".mclo.gs", StringComparison.OrdinalIgnoreCase);
    }
}
