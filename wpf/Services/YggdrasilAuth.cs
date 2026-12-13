using System.Net.Http;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>第三方外置登录（Yggdrasil / authlib-injector）。</summary>
public static class YggdrasilAuth
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>读取第三方认证服务器的皮肤 / 披风地址（textures 属性，Base64 JSON）。</summary>
    private static async Task TryFillTexturesAsync(string baseUrl, Account account, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(account.Uuid)) return;
            var root = baseUrl.TrimEnd('/');
            using var res = await Http.GetAsync($"{root}/sessionserver/session/minecraft/profile/{account.Uuid}", ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return;
            var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Array) return;
            foreach (var prop in props.EnumerateArray())
            {
                if (!string.Equals(prop.GetProperty("name").GetString(), "textures", StringComparison.OrdinalIgnoreCase)) continue;
                var value = prop.GetProperty("value").GetString();
                if (string.IsNullOrWhiteSpace(value)) return;
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(value));
                using var tex = JsonDocument.Parse(json);
                if (!tex.RootElement.TryGetProperty("textures", out var textures)) return;
                if (textures.TryGetProperty("SKIN", out var skin) && skin.TryGetProperty("url", out var skinUrl))
                    account.SkinPath = skinUrl.GetString();
                if (textures.TryGetProperty("CAPE", out var cape) && cape.TryGetProperty("url", out var capeUrl))
                    account.CapePath = capeUrl.GetString();
                return;
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("获取第三方皮肤失败：" + ex.Message);
        }
    }

        public static async Task<Account> LoginAsync(string apiBase, string username, string password, string? serverName = null, CancellationToken ct = default)
    {
        var baseUrl = apiBase.Trim().TrimEnd('/');
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var apiUri)
            || (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("认证服务器地址无效，需要是以 http:// 或 https:// 开头的完整地址。");
        }
        if (apiUri.Scheme == Uri.UriSchemeHttp && !apiUri.IsLoopback)
        {
            // 明文 http 会把密码暴露在网络上，只允许本机调试使用。
            throw new InvalidOperationException("出于安全考虑，认证服务器地址必须使用 https://（只有本机 localhost / 127.0.0.1 允许 http://）。");
        }
        if (apiUri.Scheme == Uri.UriSchemeHttp)
        {
            AppServices.Log($"[外置登录] 正在使用不加密的 http 本机地址 {baseUrl}，密码可能以明文传输。");
        }
        var clientToken = Guid.NewGuid().ToString("N");
        var payload = JsonSerializer.Serialize(new
        {
            username,
            password,
            clientToken,
            agent = new { name = "Minecraft", version = 1 },
        });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var res = await Http.PostAsync($"{baseUrl}/authserver/authenticate", content, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(res.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "用户名或密码错误。"
                : $"外置登录失败：{(int)res.StatusCode} {text[..Math.Min(text.Length, 160)]}");
        }

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("accessToken").GetString() ?? "";
        JsonElement profile;
        if (root.TryGetProperty("selectedProfile", out var selected) && selected.ValueKind == JsonValueKind.Object)
        {
            profile = selected;
        }
        else if (root.TryGetProperty("availableProfiles", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
        {
            profile = list[0];
        }
        else
        {
            throw new InvalidOperationException("该账户没有可用的游戏角色。");
        }

        var account = new Account
        {
            Type = "thirdparty",
            Name = profile.GetProperty("name").GetString() ?? username,
            Uuid = profile.GetProperty("id").GetString() ?? "",
            AuthlibUrl = baseUrl,
            ServerName = serverName ?? new Uri(baseUrl).Host,
            LastUsed = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        };
        AccountTokens.Set(account.Id, accessToken, null, DateTimeOffset.Now.AddDays(1).ToUnixTimeMilliseconds(), "thirdparty");
        await TryFillTexturesAsync(baseUrl, account, ct).ConfigureAwait(false);
        return account;
    }
}