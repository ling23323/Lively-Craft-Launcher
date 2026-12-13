using System.Net.Http;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 微软正版登录（设备码 → Xbox Live → XSTS → Minecraft Services）。
/// 端点使用 Microsoft Entra ID 的 consumers 租户（XboxLive.signin 作用域只支持该租户）。
/// 客户端 ID 使用启动器内置的 Azure 应用（<see cref="BuiltInClientId"/>），用户不需要（也看不到）自己配置；
/// 该应用必须先通过 Mojang 审核（https://aka.ms/mce-reviewappid）才能换取 Minecraft 令牌，
/// 未通过审核时 Minecraft 登录接口返回 403 Invalid app registration，见 <see cref="DescribeMinecraftLoginError"/>。
/// </summary>
public static class MicrosoftAuth
{
    private const string DeviceCodeUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode";
    private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private const string XblUrl = "https://user.auth.xboxlive.com/user/authenticate";
    private const string XstsUrl = "https://xsts.auth.xboxlive.com/xsts/authorize";
    private const string McLoginUrl = "https://api.minecraftservices.com/authentication/login_with_xbox";
    private const string McProfileUrl = "https://api.minecraftservices.com/minecraft/profile";
    private const string Scope = "XboxLive.signin offline_access";

    /// <summary>
    /// 内置 Azure 应用（客户端）ID：启动器自带，用户无需在设置里填写，也不在界面上显示。
    /// 应用本身仍需在 https://aka.ms/mce-reviewappid 通过 Mojang 审核才能换取 Minecraft 令牌。
    /// </summary>
    public const string BuiltInClientId = "b605d958-24c8-439b-aad7-88b0cefcf3c4";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public sealed record DeviceCode(
        string Code,
        string UserCode,
        string VerificationUri,
        string? VerificationUriComplete,
        int ExpiresIn,
        int Interval);

    /// <summary>
    /// 解析实际使用的客户端 ID：配置为空或不是合法 GUID（旧配置 / 旧版 Live SDK 的 client id）时
    /// 统一回落到内置应用 ID，保证用户不需要配置也能登录；合法 GUID 保留以兼容旧账户的令牌续期。
    /// </summary>
    public static string RequireClientId(string? clientId)
    {
        var text = (clientId ?? "").Trim();
        if (Guid.TryParse(text, out _)) return text;
        if (text.Length > 0)
        {
            // 界面上已经不再提供客户端 ID 编辑，这里只记日志说明为什么改用内置 ID。
            AppServices.Log("微软应用 ID 配置无效，已改用内置应用 ID：" + text);
        }
        return BuiltInClientId;
    }

    public static async Task<DeviceCode> BeginAsync(string clientId, CancellationToken ct = default)
    {
        clientId = RequireClientId(clientId);
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scope"] = Scope,
        });
        using var res = await Http.PostAsync(DeviceCodeUrl, content, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"申请设备码失败：{DescribeError(res, text)}");
        }
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        return new DeviceCode(
            root.TryGetProperty("device_code", out var dc) ? dc.GetString() ?? "" : "",
            root.TryGetProperty("user_code", out var uc) ? uc.GetString() ?? "" : "",
            root.TryGetProperty("verification_uri", out var vu) ? vu.GetString() ?? "https://microsoft.com/link" : "https://microsoft.com/link",
            root.TryGetProperty("verification_uri_complete", out var vuc) ? vuc.GetString() : null,
            root.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 900,
            root.TryGetProperty("interval", out var i) ? Math.Max(1, i.GetInt32()) : 5);
    }

    public static async Task<Account> CompleteAsync(string clientId, DeviceCode code, CancellationToken ct = default)
    {
        clientId = RequireClientId(clientId);
        var token = await PollAsync(clientId, code, ct).ConfigureAwait(false);
        var profile = await XboxToMinecraftAsync(token.AccessToken, ct).ConfigureAwait(false);
        var account = new Account
        {
            Type = "microsoft",
            Name = profile.Name,
            Uuid = profile.Uuid,
            SkinPath = profile.SkinUrl,
            AvatarPath = profile.SkinUrl,
            LastUsed = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            ExpiresAt = profile.ExpiresAt,
            NeedsLogin = false,
        };
        AccountTokens.Set(account.Id, profile.AccessToken, token.RefreshToken, profile.ExpiresAt, "microsoft");
        return account;
    }

    /// <summary>用已保存的 refresh token 静默续期；失败返回 false（调用方提示重新登录）。</summary>
    public static async Task<bool> TryRefreshAsync(Account account, string? clientId, CancellationToken ct = default)
    {
        try
        {
            var refreshToken = AccountTokens.GetRefresh(account.Id);
            if (string.IsNullOrWhiteSpace(refreshToken)) return false;
            // 续期令牌与登录时的客户端 ID 绑定：先按配置里的 ID 续期（兼容用户以前用自己的应用登录的账户），
            // 失败且配置里是另一个应用 ID 时再用内置 ID 重试（新登录一律走内置应用）。
            var preferred = RequireClientId(clientId);
            var candidates = new List<string> { preferred };
            if (!string.Equals(preferred, BuiltInClientId, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(BuiltInClientId);
            }

            string? text = null;
            foreach (var candidate in candidates)
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = candidate,
                    ["refresh_token"] = refreshToken,
                    ["scope"] = Scope,
                });
                using var res = await Http.PostAsync(TokenUrl, content, ct).ConfigureAwait(false);
                var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (res.IsSuccessStatusCode)
                {
                    text = body;
                    break;
                }
                AppServices.Log($"微软令牌续期失败（客户端 {candidate}）：{DescribeError(res, body)}");
            }
            if (text is null)
            {
                account.NeedsLogin = true;
                return false;
            }

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var accessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() ?? "" : "";
            var newRefresh = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : refreshToken;
            if (string.IsNullOrWhiteSpace(accessToken)) return false;

            var profile = await XboxToMinecraftAsync(accessToken, ct).ConfigureAwait(false);
            account.Name = profile.Name;
            account.Uuid = profile.Uuid;
            account.ExpiresAt = profile.ExpiresAt;
            account.NeedsLogin = false;
            AccountTokens.Set(account.Id, profile.AccessToken, newRefresh, profile.ExpiresAt, "microsoft");
            AppServices.Store.Save();
            AppServices.Log($"微软登录已自动续期：{account.Name}");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log("微软登录续期失败：" + ex.Message);
            account.NeedsLogin = true;
            return false;
        }
    }

    private static async Task<(string AccessToken, string RefreshToken)> PollAsync(string clientId, DeviceCode code, CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, code.Interval));
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(30, code.ExpiresIn));
        while (DateTime.UtcNow < deadline)
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = clientId,
                ["device_code"] = code.Code,
            });
            using var res = await Http.PostAsync(TokenUrl, content, ct).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(text);
                return (doc.RootElement.GetProperty("access_token").GetString() ?? "",
                        doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "");
            }

            var error = TryReadError(text);
            switch (error)
            {
                case "authorization_pending":
                    break;
                case "slow_down":
                    // 服务端要求放慢轮询：把间隔增加 5 秒（RFC 8628）
                    interval += TimeSpan.FromSeconds(5);
                    break;
                case "expired_token":
                    throw new InvalidOperationException("设备码已过期，请重新获取。");
                case "authorization_declined":
                    throw new InvalidOperationException("登录请求已被拒绝。");
                case "bad_verification_code":
                    throw new InvalidOperationException("设备码无效，请重新获取。");
                default:
                    throw new InvalidOperationException($"微软登录失败：{DescribeError(res, text)}");
            }

            await Task.Delay(interval, ct).ConfigureAwait(false);
        }
        throw new TimeoutException("微软登录超时，请重试。");
    }

    private static async Task<(string Name, string Uuid, string AccessToken, long ExpiresAt, string? SkinUrl)> XboxToMinecraftAsync(
        string msaToken, CancellationToken ct)
    {
        using var xblRes = await Http.PostAsync(XblUrl, Json(new
        {
            Properties = new { AuthMethod = "RPS", SiteName = "user.auth.xboxlive.com", RpsTicket = $"d={msaToken}" },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT",
        }), ct).ConfigureAwait(false);
        var xblText = await xblRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!xblRes.IsSuccessStatusCode) throw new InvalidOperationException($"Xbox Live 认证失败：{DescribeError(xblRes, xblText)}");
        using var xblDoc = JsonDocument.Parse(xblText);
        var xblToken = xblDoc.RootElement.GetProperty("Token").GetString() ?? "";
        var uhs = xblDoc.RootElement.GetProperty("DisplayClaims").GetProperty("xui")[0].GetProperty("uhs").GetString() ?? "";

        using var xstsRes = await Http.PostAsync(XstsUrl, Json(new
        {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xblToken } },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT",
        }), ct).ConfigureAwait(false);
        var xstsText = await xstsRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!xstsRes.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(DescribeXstsError(xstsText));
        }
        using var xstsDoc = JsonDocument.Parse(xstsText);
        var xstsToken = xstsDoc.RootElement.GetProperty("Token").GetString() ?? "";

        using var mcRes = await Http.PostAsync(McLoginUrl, Json(new { identityToken = $"XBL3.0 x={uhs};{xstsToken}" }), ct).ConfigureAwait(false);
        var mcText = await mcRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!mcRes.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(DescribeMinecraftLoginError(mcRes, mcText));
        }
        using var mcDoc = JsonDocument.Parse(mcText);
        var accessToken = mcDoc.RootElement.GetProperty("access_token").GetString() ?? "";
        var expiresIn = mcDoc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt32() : 86400;

        using var profileReq = new HttpRequestMessage(HttpMethod.Get, McProfileUrl);
        profileReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var profileRes = await Http.SendAsync(profileReq, ct).ConfigureAwait(false);
        var profileText = await profileRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!profileRes.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(profileRes.StatusCode == System.Net.HttpStatusCode.NotFound
                ? "该微软账户没有购买 Minecraft。"
                : $"读取 Minecraft 档案失败：{(int)profileRes.StatusCode}");
        }
        using var profileDoc = JsonDocument.Parse(profileText);
        var name = profileDoc.RootElement.GetProperty("name").GetString() ?? "Player";
        var uuid = profileDoc.RootElement.GetProperty("id").GetString() ?? "";
        string? skin = null;
        if (profileDoc.RootElement.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in skins.EnumerateArray())
            {
                if (s.TryGetProperty("state", out var st) && st.GetString() == "ACTIVE")
                {
                    skin = s.TryGetProperty("url", out var u) ? u.GetString() : null;
                    break;
                }
            }
        }
        return (name, uuid, accessToken, DateTimeOffset.Now.AddSeconds(expiresIn).ToUnixTimeMilliseconds(), skin);
    }

    private static string? TryReadError(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
        }
        catch
        {
            return null; // 非 JSON（网关错误页等）
        }
    }

    /// <summary>
    /// Minecraft 登录接口（login_with_xbox）失败时的可读原因。
    /// 403 绝大多数是「内置 Azure 应用未通过 Mojang 审核」（响应体里的 Invalid app registration），
    /// 其次是该微软账户没有 Minecraft: Java Edition 授权；其它状态附带服务端 errorMessage（截断）。
    /// 响应体会先写日志，便于排查时核对服务端原始报错。
    /// </summary>
    private static string DescribeMinecraftLoginError(HttpResponseMessage res, string body)
    {
        var status = (int)res.StatusCode;
        var bodyForLog = ShortenForLog(body, 500);
        AppServices.Log($"Minecraft 登录接口返回 HTTP {status}：{bodyForLog}");
        if (status == 403)
        {
            // Mojang 对新注册应用返回的拒绝原因：应用必须先在 https://aka.ms/mce-reviewappid 通过审核。
            if (body.Contains("Invalid app registration", StringComparison.OrdinalIgnoreCase))
            {
                return "Minecraft 登录被拒绝（403 Invalid app registration）：内置应用 ID 尚未通过 Mojang 审核，暂时无法微软登录，"
                       + "可先用离线/第三方账户；应用审核见 https://aka.ms/mce-reviewappid";
            }
            return "Minecraft 登录被拒绝（403）：该微软账户可能没有 Minecraft: Java Edition 授权，或网络被限制。";
        }
        // 其它状态：优先展示服务端返回的 errorMessage（Minecraft API 的报错格式），没有再退回状态码。
        var message = ReadServerErrorMessage(body);
        return string.IsNullOrWhiteSpace(message)
            ? $"Minecraft 登录失败：HTTP {status}"
            : $"Minecraft 登录失败：HTTP {status}：{ShortenForLog(message, 200)}";
    }

    /// <summary>读取 Minecraft API 报错体里的 errorMessage / message 字段（非 JSON 时返回空串）。</summary>
    private static string ReadServerErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            foreach (var key in new[] { "errorMessage", "error_description", "message" })
            {
                if (doc.RootElement.TryGetProperty(key, out var value)
                    && value.ValueKind == JsonValueKind.String)
                {
                    var text = value.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
        }
        catch
        {
            // 非 JSON 响应（网关错误页等）：没有可提取的 errorMessage。
        }
        return "";
    }

    /// <summary>日志 / 提示里只保留一行、最多 <paramref name="max"/> 个字符，避免把整页响应塞进界面。</summary>
    private static string ShortenForLog(string? text, int max)
    {
        var oneLine = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= max ? oneLine : oneLine[..max] + "…";
    }

    private static string DescribeError(HttpResponseMessage res, string text)
    {
        var code = TryReadError(text);
        var description = "";
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error_description", out var d)) description = d.GetString() ?? "";
        }
        catch
        {
            /* 非 JSON 响应，只带状态码 */
        }
        var status = (int)res.StatusCode;
        // 微软侧的限流 / 临时故障（AADSTS70012 等）对用户没有意义，直接给可操作提示
        if (status is 429 or >= 500 || description.Contains("AADSTS70012", StringComparison.OrdinalIgnoreCase))
        {
            return $"Microsoft 登录服务暂时不可用（HTTP {status}），请稍后重试。";
        }
        var detail = string.IsNullOrWhiteSpace(description) ? code ?? "" : description;
        // 直接展示 AADSTS 长串对用户没意义，按常见错误码给出可操作的中文提示。
        if (detail.Contains("AADSTS700016", StringComparison.OrdinalIgnoreCase))
        {
            // 启动器已改为内置应用 ID：这里不再让用户去设置里填客户端 ID，只提示应用侧异常。
            return "内置应用 ID 未被 Microsoft 认可（AADSTS700016）：该应用可能已被删除 / 禁用，或登录请求被代理改写。"
                   + "请稍后重试；如果持续出现，请联系启动器作者。";
        }
        if (detail.Contains("AADSTS65001", StringComparison.OrdinalIgnoreCase))
        {
            return "应用没有 Xbox Live 权限或用户未同意（AADSTS65001）。请在 Azure 应用里添加 XboxLive.signin 权限并让用户重新同意；"
                   + "新注册的多租户应用若未验证发布者，用户同意可能被拒绝，可换用已验证发布者的应用 ID。";
        }
        if (detail.Contains("AADSTS50020", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("AADSTS90072", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("AADSTS50059", StringComparison.OrdinalIgnoreCase))
        {
            return "该微软账户不在应用支持的租户内（AADSTS50020/90072）。请把 Azure 应用「支持的账户类型」改为「所有 Microsoft 账户」，"
                   + "并使用个人微软账户登录。";
        }
        if (detail.Contains("AADSTS7000218", StringComparison.OrdinalIgnoreCase))
        {
            return "Azure 应用被配置成机密客户端（AADSTS7000218）。请到 应用注册 → 身份验证 勾选「允许公共客户端流（设备代码流）」，不要使用客户端密码。";
        }
        if (detail.Contains("AADSTS50105", StringComparison.OrdinalIgnoreCase))
        {
            return "该账户没有被分配到应用（AADSTS50105）。个人微软账户请把应用账户类型改成「所有 Microsoft 账户」，或由管理员分配用户。";
        }
        if (detail.Contains("AADSTS53003", StringComparison.OrdinalIgnoreCase))
        {
            return "该账户被组织条件访问策略拦截（AADSTS53003），需要使用个人微软账户或在组织内申请访问。";
        }
        if (detail.Contains("AADSTS7000112", StringComparison.OrdinalIgnoreCase))
        {
            return "Azure 应用已被禁用（AADSTS7000112），请在 Azure 门户把应用状态改为「已启用」。";
        }
        // 兜底：不把 AADSTS 内部错误串直接抛给用户
        if (detail.Contains("AADSTS", StringComparison.OrdinalIgnoreCase))
        {
            return $"Microsoft 登录失败（HTTP {status}），请稍后重试；如果持续失败，请检查 Azure 应用 ID 与权限配置。";
        }
        return string.IsNullOrWhiteSpace(detail) ? $"HTTP {status}" : $"HTTP {status}：{detail}";
    }

    private static string DescribeXstsError(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var xerr = doc.RootElement.TryGetProperty("XErr", out var x) ? x.GetRawText() : "";
            return xerr switch
            {
                "2148916233" => "该微软账户没有 Xbox 档案，请先到 Xbox 官网创建角色。",
                "2148916235" => "该账户所在国家/地区不支持 Xbox Live。",
                "2148916236" or "2148916237" => "该账户需要先在 Xbox 页面完成成人验证。",
                "2148916238" => "该账户是未成年账户，需要先由成人添加到 Microsoft Family。",
                "2148916227" => "该账户已被 Xbox 封禁。",
                _ => $"XSTS 认证失败（XErr {xerr}）：该微软账户可能没有 Xbox 档案或受地区限制。",
            };
        }
        catch
        {
            return "XSTS 认证失败：该微软账户可能没有 Xbox 档案（请先在 Xbox 官网创建角色）。";
        }
    }

    private static StringContent Json(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
}
