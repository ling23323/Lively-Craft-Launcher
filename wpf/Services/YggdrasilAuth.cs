using System.Net.Http;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>第三方外置登录（Yggdrasil / authlib-injector）。</summary>
public static class YggdrasilAuth
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// 解析 textures 角色属性的值（Base64 编码的 JSON）：取 <c>textures.SKIN.url</c> / <c>textures.CAPE.url</c>。
    /// 兼容不同皮肤站的实现差异：Base64 缺 padding / URL-safe 字符 / 夹带空白换行、属性名大小写不一致、
    /// SKIN / CAPE 直接写在根上而不是 <c>textures</c> 下；URL 只接受 http(s) 绝对地址。
    /// 解析失败返回 false 且不抛异常（调用方静默回退成默认头颅）。
    /// </summary>
    internal static bool TryParseTextureValue(string? value, out string? skinUrl, out string? capeUrl)
    {
        skinUrl = null;
        capeUrl = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            var json = Encoding.UTF8.GetString(DecodeBase64(value)).TrimStart('\uFEFF');
            if (json.Length == 0) return false;
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                // 皮肤站自己拼的 JSON 偶尔带尾随逗号 / 注释；这里只用来取 URL，放宽解析没有安全风险。
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            // 标准格式是 root.textures.SKIN / root.textures.CAPE；少数实现直接放在根上，两种都尝试。
            var textures = TryFindProperty(root, "textures", out var texturesElement)
                           && texturesElement.ValueKind == JsonValueKind.Object
                ? texturesElement
                : root;
            skinUrl = ReadTextureUrl(textures, "SKIN");
            capeUrl = ReadTextureUrl(textures, "CAPE");
            return skinUrl is not null || capeUrl is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 容错 Base64 解码：去掉正文里的空白 / 换行，把 URL-safe 的 '-' / '_' 还原成 '+' / '/'，
    /// 再补齐被省略的 '=' padding（不同皮肤站对 padding 的处理不一致）。
    /// </summary>
    private static byte[] DecodeBase64(string value)
    {
        var normalized = new string(value
            .Where(ch => !char.IsWhiteSpace(ch))
            .Select(ch => ch switch { '-' => '+', '_' => '/', _ => ch })
            .ToArray());
        var padding = (4 - normalized.Length % 4) % 4;
        if (padding > 0) normalized = normalized.PadRight(normalized.Length + padding, '=');
        return Convert.FromBase64String(normalized);
    }

    /// <summary>按名字查找 JSON 属性并忽略大小写（各皮肤站对 textures / SKIN / CAPE 的大小写写法不一致）。</summary>
    private static bool TryFindProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>读取单个材质（SKIN / CAPE）的 url：标准写法是对象里的 url 字段，也兼容直接给字符串。</summary>
    private static string? ReadTextureUrl(JsonElement textures, string name)
    {
        if (!TryFindProperty(textures, name, out var texture)) return null;
        string? url = null;
        if (texture.ValueKind == JsonValueKind.Object)
        {
            if (TryFindProperty(texture, "url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String)
            {
                url = urlElement.GetString();
            }
        }
        else if (texture.ValueKind == JsonValueKind.String)
        {
            url = texture.GetString();
        }
        if (string.IsNullOrWhiteSpace(url)) return null;
        // 只接受 http(s) 绝对地址：file:// / data: 之类的地址既不能下载，也可能是恶意服务器塞进来的本地路径。
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? url.Trim()
            : null;
    }

    /// <summary>
    /// 把材质地址写入账户：皮肤同时写 <see cref="Account.SkinPath"/> 与 <see cref="Account.AvatarPath"/>
    /// （与微软登录一致，由 <see cref="AccountSkins"/> 后台缓存后裁剪成头颅），披风写 <see cref="Account.CapePath"/>。
    /// 返回是否写入至少一个字段。
    /// </summary>
    private static bool ApplyTextureUrls(Account account, string? skinUrl, string? capeUrl)
    {
        var changed = false;
        if (skinUrl is not null)
        {
            account.SkinPath = skinUrl;
            account.AvatarPath = skinUrl;
            changed = true;
        }
        if (capeUrl is not null)
        {
            account.CapePath = capeUrl;
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// 从角色对象（authenticate / refresh 响应里的 selectedProfile、availableProfiles[i]）读取 textures 属性。
    /// 很多 authlib-injector 服务器会直接在登录响应里带 textures，能省掉一次会话服务器请求。
    /// </summary>
    private static bool TryApplyProfileTextures(JsonElement profile, Account account)
        => TryReadProfileTextures(profile, out var skinUrl, out var capeUrl)
           && ApplyTextureUrls(account, skinUrl, capeUrl);

    /// <summary>
    /// 纯解析：从角色对象里读取 textures 属性中的 SKIN / CAPE 远程地址（不修改账户、不联网）。
    /// 解析失败返回 false；成功时至少一个地址非 null。登录、补取与强制刷新共用。
    /// </summary>
    internal static bool TryReadProfileTextures(JsonElement profile, out string? skinUrl, out string? capeUrl)
    {
        skinUrl = null;
        capeUrl = null;
        try
        {
            if (profile.ValueKind != JsonValueKind.Object
                || !TryFindProperty(profile, "properties", out var properties)
                || properties.ValueKind != JsonValueKind.Array)
            {
                return false;
            }
            foreach (var property in properties.EnumerateArray())
            {
                if (property.ValueKind != JsonValueKind.Object) continue;
                if (!TryFindProperty(property, "name", out var name) || name.ValueKind != JsonValueKind.String
                    || !string.Equals(name.GetString(), "textures", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!TryFindProperty(property, "value", out var value) || value.ValueKind != JsonValueKind.String) continue;
                if (!TryParseTextureValue(value.GetString(), out var skin, out var cape)) continue;
                skinUrl = skin;
                capeUrl = cape;
                return true;
            }
        }
        catch
        {
            // 登录响应结构异常时静默放弃皮肤，不影响登录本身。
        }
        return false;
    }

    /// <summary>
    /// 强制刷新时写回账户：以认证服务器返回的 textures 为准，服务器未提供的项清空
    /// （与 <see cref="ApplyTextureUrls"/> 的「只写非空字段」不同，避免旧皮肤 / 旧披风残留）。
    /// 只由 <see cref="ForceRefreshTexturesAsync"/> 在确认解析成功后调用；失败路径不会走到这里。
    /// </summary>
    internal static void ApplyRefreshedTextures(Account account, string? skinUrl, string? capeUrl)
    {
        account.SkinPath = skinUrl;
        account.AvatarPath = skinUrl;
        account.CapePath = capeUrl;
    }

    /// <summary>
    /// 请求 <c>{api}/sessionserver/session/minecraft/profile/{uuid}?unsigned=false</c>，返回响应正文或给用户看的错误原因。
    /// 单独限 8 秒：补取 / 刷新皮肤只是锦上添花，认证服务器响应慢时不应让界面长时间等待。
    /// </summary>
    private static async Task<(string? Body, string? Error)> GetSessionProfileAsync(string baseUrl, string uuid, CancellationToken ct)
    {
        try
        {
            var root = baseUrl.TrimEnd('/');
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var res = await Http.GetAsync(
                $"{root}/sessionserver/session/minecraft/profile/{Uri.EscapeDataString(uuid)}?unsigned=false",
                timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return (null, $"第三方会话服务器返回错误（{(int)res.StatusCode}）。");
            var text = await res.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return (text, null);
        }
        catch (OperationCanceledException)
        {
            // 超时 / 用户取消：静默放弃，登录本身已经成功。
            return (null, "请求第三方会话服务器超时或已取消。");
        }
        catch (Exception ex)
        {
            AppServices.Log("获取第三方皮肤失败：" + ex.Message);
            return (null, "无法连接第三方会话服务器：" + ex.Message);
        }
    }

    /// <summary>
    /// 访问会话服务器补取角色属性。
    /// 只在登录响应里没有 textures 时调用；任何失败（网络 / HTTP 错误 / JSON 非法 / 没有 textures）都返回 false，不抛异常。
    /// </summary>
    private static async Task<bool> TryFillTexturesFromSessionServerAsync(string baseUrl, Account account, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(account.Uuid)) return false;
            var (body, _) = await GetSessionProfileAsync(baseUrl, account.Uuid, ct).ConfigureAwait(false);
            if (body is null) return false;
            using var doc = JsonDocument.Parse(body);
            return TryApplyProfileTextures(doc.RootElement, account);
        }
        catch (Exception ex)
        {
            // JSON 解析等异常：静默放弃，登录本身已经成功。
            AppServices.Log("获取第三方皮肤失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 补取第三方账户缺失的皮肤 / 披风地址（登录时没取到 textures，例如认证服务器临时故障时使用）。
    /// 账户已经有任何皮肤地址（包括皮肤库里手动设置的头像）时直接返回 false，不会覆盖用户选择。
    /// 成功时改写账户字段并返回 true；失败返回 false，不抛异常、也不保存配置（由调用方统一保存）。
    /// </summary>
    public static async Task<bool> TryFillMissingTexturesAsync(Account? account, CancellationToken ct = default)
    {
        if (account is null) return false;
        if (!string.IsNullOrWhiteSpace(account.SkinPath) || !string.IsNullOrWhiteSpace(account.AvatarPath)) return false;
        if (string.IsNullOrWhiteSpace(account.Uuid)) return false;
        var baseUrl = account.AuthlibUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)) return false;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var apiUri)
            || (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }
        return await TryFillTexturesFromSessionServerAsync(baseUrl, account, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 强制向第三方会话服务器重新获取 textures（忽略账户当前是否已有皮肤 / 披风字段），
    /// 只返回远程地址、不改动账户，供「重新获取第三方皮肤与披风」先下载缓存成功后再一次性提交，
    /// 避免下载失败时丢掉旧皮肤。任何失败都返回 Ok=false 与给用户看的原因，不抛异常。
    /// </summary>
    public static async Task<YggdrasilTextureFetchResult> FetchFreshTexturesAsync(Account? account, CancellationToken ct = default)
    {
        if (account is null) return new YggdrasilTextureFetchResult(false, null, null, "账户不可用。");
        if (!string.Equals(account.Type?.Trim(), "thirdparty", StringComparison.OrdinalIgnoreCase))
            return new YggdrasilTextureFetchResult(false, null, null, "只有第三方账户可以重新获取认证服务器纹理。");
        if (string.IsNullOrWhiteSpace(account.Uuid))
            return new YggdrasilTextureFetchResult(false, null, null, "账户缺少角色 UUID，无法重新获取皮肤与披风。");
        var baseUrl = account.AuthlibUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var apiUri)
            || (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps))
        {
            return new YggdrasilTextureFetchResult(false, null, null, "账户缺少有效的第三方认证服务器地址。");
        }

        var (body, error) = await GetSessionProfileAsync(baseUrl, account.Uuid, ct).ConfigureAwait(false);
        if (body is null)
            return new YggdrasilTextureFetchResult(false, null, null, error ?? "无法连接第三方会话服务器。");
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!TryReadProfileTextures(doc.RootElement, out var skinUrl, out var capeUrl)
                || (skinUrl is null && capeUrl is null))
            {
                return new YggdrasilTextureFetchResult(false, null, null, "第三方认证服务器没有返回皮肤或披风数据。");
            }
            return new YggdrasilTextureFetchResult(true, skinUrl, capeUrl);
        }
        catch (Exception ex)
        {
            AppServices.Log("解析第三方纹理失败：" + ex.Message);
            return new YggdrasilTextureFetchResult(false, null, null, "第三方会话服务器返回的数据无法解析。");
        }
    }

    /// <summary>
    /// 强制刷新账户的第三方 textures 并写回账户字段（忽略账户已有皮肤 / 披风；服务器未提供的项清空）。
    /// 成功返回 true；失败返回 false 且不改动账户，不抛异常。
    /// 注意：这里只写入远程地址；下载缓存、失败保留原皮肤由 <see cref="AccountSkins.RefreshThirdPartyTexturesAsync"/> 负责。
    /// </summary>
    public static async Task<bool> ForceRefreshTexturesAsync(Account? account, CancellationToken ct = default)
    {
        if (account is null) return false;
        var fetched = await FetchFreshTexturesAsync(account, ct).ConfigureAwait(false);
        if (!fetched.Ok) return false;
        ApplyRefreshedTextures(account, fetched.SkinUrl, fetched.CapeUrl);
        return true;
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
        // 皮肤地址优先从登录响应的角色属性里取（很多 authlib-injector 服务器会直接返回 textures），
        // 响应里没有皮肤时再向会话服务器查一次；两条路都失败就保持默认头颅，绝不因为皮肤解析失败影响登录结果。
        TryApplyProfileTextures(profile, account);
        if (string.IsNullOrWhiteSpace(account.SkinPath))
        {
            await TryFillTexturesFromSessionServerAsync(baseUrl, account, ct).ConfigureAwait(false);
        }
        return account;
    }
}

/// <summary>
/// 强制刷新第三方 textures 的结果：<see cref="Ok"/> 为 false 时 <see cref="Error"/> 是给用户看的中文原因；
/// <see cref="SkinUrl"/> / <see cref="CapeUrl"/> 是认证服务器返回的远程地址（服务器未提供某项时为 null）。
/// </summary>
public sealed record YggdrasilTextureFetchResult(bool Ok, string? SkinUrl, string? CapeUrl, string? Error = null);
