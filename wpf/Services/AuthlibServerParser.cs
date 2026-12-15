using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LivelyCraft.Services;

/// <summary>
/// 解析「拖拽登录」用的 authlib-injector 认证服务器地址。
/// 支持拖入 authlib-injector 的 JSON（apiRoot / api_root / api / server / authlibUrl 任一字段）、
/// 只写了一行地址的 txt，或直接拖拽/粘贴 http(s) 文本；解析失败返回 null。
/// 独立成服务便于单元测试（界面层只负责取 IDataObject 里的文件与文本）。
/// </summary>
public static class AuthlibServerParser
{
    private static readonly string[] Keys = { "apiRoot", "api_root", "api", "server", "authlibUrl" };

    /// <summary>从一组拖入的文件与可选文本中提取认证服务器地址（http/https 绝对地址）。</summary>
    public static string? Extract(IEnumerable<string>? files, string? text)
    {
        try
        {
            if (files is not null)
            {
                foreach (var file in files)
                {
                    if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
                    var extension = Path.GetExtension(file);
                    if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryReadJson(file) is { } fromJson) return fromJson;
                    }
                    else if (string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        var line = File.ReadAllLines(file)
                            .Select(candidate => candidate.Trim())
                            .FirstOrDefault(candidate => candidate.Length > 0);
                        if (NormalizeUrl(line) is { } fromText) return fromText;
                    }
                    else if (string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase))
                    {
                        // Windows 互联网快捷方式：URL=https://...
                        var line = File.ReadAllLines(file)
                            .Select(candidate => candidate.Trim())
                            .FirstOrDefault(candidate => candidate.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
                        if (line is not null && NormalizeAddress(line["URL=".Length..]) is { } fromUrl) return fromUrl;
                    }
                }
            }

            // 文本也走 NormalizeAddress：允许直接粘贴 / 拖入整段 authlib-injector JSON。
            return NormalizeAddress(text);
        }
        catch
        {
            // 拖入内容不是可识别的认证服务器时静默忽略（由界面提示「不支持的文件」）。
            return null;
        }
    }

    /// <summary>
    /// 公开的地址规范化入口：把用户粘贴 / 输入的文本变成可用的认证服务器地址。
    /// 支持 authlib-injector 的 JSON 文本（整段粘贴配置而非文件）、单行地址，
    /// 以及皮肤站根地址自动补全（littleskin.cn → /api/yggdrasil）；无法识别时返回 null。
    /// </summary>
    public static string? NormalizeAddress(string? text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return null;
        // 整段 JSON 配置粘贴进来时按字段解析，避免只把它当成「不是地址」的普通文本。
        if (raw[0] == '{' && TryReadJsonText(raw) is { } fromJson) return fromJson;
        if (NormalizeUrl(raw) is { } direct) return direct;
        // 浏览器拖拽时常把链接标题和地址一起塞进 UnicodeText / HTML：从文本里提取第一个 http(s) 地址再规范化。
        var match = Regex.Match(raw, @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            return NormalizeUrl(match.Value.TrimEnd(')', ']', '}', ',', ';', '，', '。'));
        }
        return null;
    }

    private static string? TryReadJson(string file)
    {
        try
        {
            return TryReadJsonText(File.ReadAllText(file));
        }
        catch
        {
            // 文件读不出来（权限 / 被占用）：忽略这个文件，继续看其它文件 / 文本。
        }
        return null;
    }

    /// <summary>从 authlib-injector 的 JSON 文本里按常见字段取值；不是合法 JSON 时返回 null。</summary>
    private static string? TryReadJsonText(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var key in Keys)
            {
                if (document.RootElement.TryGetProperty(key, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && NormalizeUrl(value.GetString()) is { } url)
                {
                    return url;
                }
            }
        }
        catch
        {
            // 不是合法 JSON：忽略，继续看其它文件 / 文本。
        }
        return null;
    }

    /// <summary>只接受 http / https 的绝对地址（带主机名）；其余返回 null。</summary>
    private static string? NormalizeUrl(string? text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return null;
        // 允许直接输入域名（如 littleskin.cn）：没有 scheme 时按 https 补全。
        if (!raw.Contains("://", StringComparison.Ordinal))
        {
            var authority = raw.Split('/', 2)[0];
            var host = authority.Split(':', 2)[0];
            if (host.Length > 0
                && host.All(ch => ch < 128)
                && (host.Contains('.') || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                && Uri.CheckHostName(host) is not UriHostNameType.Unknown)
            {
                raw = "https://" + raw;
            }
        }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrWhiteSpace(uri.Host)) return null;

        // 常见皮肤站（LittleSkin 等）：用户往往直接拖站点首页/域名，需要补上默认外置登录端点。
        // 只对根路径做补全，避免把普通网页链接误当成认证地址。
        var path = uri.AbsolutePath;
        if (path is "" or "/" && uri.Host.EndsWith("littleskin.cn", StringComparison.OrdinalIgnoreCase))
        {
            return $"{uri.Scheme}://{uri.Host}/api/yggdrasil";
        }
        return uri.ToString().TrimEnd('/');
    }
}
