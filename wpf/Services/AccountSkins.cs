using System.IO;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 账户皮肤头像来源：把微软 / 第三方账户的远程皮肤（<see cref="Account.SkinPath"/> / <see cref="Account.CapePath"/>）
/// 在后台下载到本地缓存（<see cref="SkinCache"/>），缓存完成后改写为本地路径并保存配置，
/// 同时发布 <see cref="Updated"/> 让主页 / 账户页刷新头像。任何失败都只写日志，不影响启动与页面展示。
/// 第三方账户登录时没能取到皮肤地址的话，预热时会向认证服务器补取一次（登录后自动修好，无需重新登录）。
/// 离线账户自己没有可用皮肤时，头像解析会借用本机微软账户的头像（见 <see cref="ResolveHeadSource"/>）。
/// 本地皮肤导入的校验 / 复制服务保留在 <see cref="ImportLocalSkin"/>（账户页的「导入本地皮肤」入口已移除，
/// 离线 / 微软账户改在「皮肤与披风」弹层中更换本地 PNG）。
/// </summary>
public static class AccountSkins
{
    /// <summary>
    /// 账户皮肤 / 披风数据变化时触发：远程皮肤缓存完成（路径被改写为本地文件）或账户页导入了本地皮肤。
    /// 可能在后台线程触发：订阅者必须自行切回 UI 线程再改绑定属性。
    /// </summary>
    public static event Action? Updated;

    /// <summary>串行化后台预热：启动、主页、账户页可能同时请求，只真正跑一轮，避免同一 URL 重复下载。</summary>
    private static readonly SemaphoreSlim WarmGate = new(1, 1);

    /// <summary>第三方账户补取缺失皮肤地址的节流记录：账户 Id → 上次尝试时间（毫秒）。只在 WarmGate 内访问，无需加锁。</summary>
    private static readonly Dictionary<string, long> ThirdPartyTextureAttempts = new(StringComparer.Ordinal);

    /// <summary>补取失败后的重试间隔：认证服务器离线时，反复刷新页面不会每次刷新都发一次可能超时的请求。</summary>
    private const long ThirdPartyTextureRetryMs = 5 * 60 * 1000;

    private static bool IsRemote(string? path)
        => !string.IsNullOrWhiteSpace(path) && path.StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否是 http(s) 远程地址（登录令牌里的皮肤 / 披风地址在缓存完成前都是远程地址）。</summary>
    public static bool IsRemotePath(string? path) => IsRemote(path);

    /// <summary>是否是一个真实存在的本地文件（远程地址一律返回 false）。</summary>
    public static bool IsLocalFile(string? path)
        => !string.IsNullOrWhiteSpace(path) && !IsRemote(path) && File.Exists(path);

    /// <summary>
    /// 是否是 <see cref="SkinCache"/> 下载的远程纹理缓存文件。
    /// 缓存统一命名为 <c>remote-&lt;hash&gt;.png</c>（位于数据根的 <c>skins</c> 目录下）；这里按文件名判断，
    /// 同时兼容数据根迁移后账户里记录的旧绝对路径与相对路径（例如 <c>LCL\skins\remote-66ae....png</c>）。
    /// </summary>
    public static bool IsRemoteCachePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || IsRemote(path)) return false;
        var name = Path.GetFileName(path);
        return name.StartsWith("remote-", StringComparison.OrdinalIgnoreCase)
               && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="path"/> 是否位于该账户的本地皮肤导入目录（<c>skins/accounts/&lt;账户 Id&gt;</c>）内。
    /// 只做路径判断，不要求文件存在；远程地址一律返回 false。
    /// </summary>
    public static bool IsImportedSkinPath(Account? account, string? path)
    {
        if (account is null || string.IsNullOrWhiteSpace(path) || IsRemote(path)) return false;
        try
        {
            var directory = Path.GetFullPath(AccountSkinDirectory(account))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(path);
            return full.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 账户皮肤 / 披风纹理的来源分类（账户页文案与测试共用；只读账户字段与本地文件状态，不联网、不下载）。
    /// </summary>
    public enum AccountTextureKind
    {
        /// <summary>未设置（或本地路径指向的文件已不存在）。</summary>
        Unset,
        /// <summary>离线 / 微软账户：本地导入到账户目录的皮肤（skins/accounts/&lt;Id&gt;）。</summary>
        LocalImported,
        /// <summary>离线 / 微软账户：皮肤库等其它本地皮肤。</summary>
        LocalSkin,
        /// <summary>离线账户：远程地址，尚未缓存。</summary>
        RemotePending,
        /// <summary>离线账户：远程地址，已缓存。</summary>
        RemoteCached,
        /// <summary>微软账户：远程皮肤 / 披风，已缓存。</summary>
        MicrosoftCached,
        /// <summary>微软账户：远程皮肤 / 披风，待下载。</summary>
        MicrosoftPending,
        /// <summary>第三方账户：认证服务器纹理，已缓存（skins/remote-*.png）。</summary>
        ThirdPartyCached,
        /// <summary>第三方账户：认证服务器纹理，远程地址尚未缓存。</summary>
        ThirdPartyPending,
        /// <summary>第三方账户：仍在使用旧版本留下的非缓存本地皮肤（不再允许新增），可重新获取恢复。</summary>
        ThirdPartyLocal,
    }

    /// <summary>
    /// 当前账户皮肤（<paramref name="isCape"/> 为 false）或披风（true）的来源分类。
    /// 皮肤槽位优先 <see cref="Account.SkinPath"/>，为空时回退 <see cref="Account.AvatarPath"/>
    /// （旧数据 / 登录响应可能只写了头像字段）；披风槽位只看 <see cref="Account.CapePath"/>。
    /// </summary>
    public static AccountTextureKind ClassifyTextureSource(Account? account, bool isCape)
        => account is null
            ? AccountTextureKind.Unset
            : ClassifyTextureSource(account, isCape, isCape ? account.CapePath : PrimarySkinPath(account));

    /// <summary>按账户类型与给定路径分类纹理来源（纯函数，供分类逻辑与测试复用）。</summary>
    public static AccountTextureKind ClassifyTextureSource(Account? account, bool isCape, string? path)
    {
        if (account is null || string.IsNullOrWhiteSpace(path)) return AccountTextureKind.Unset;
        var type = (account.Type ?? "").Trim().ToLowerInvariant();
        if (type == "thirdparty")
        {
            if (IsRemote(path))
            {
                // AvatarPath / 旧地址仍为远程 URL：缓存文件已存在时算「已缓存」，否则「待下载」。
                return SkinCache.LocalPath(path) is not null
                    ? AccountTextureKind.ThirdPartyCached
                    : AccountTextureKind.ThirdPartyPending;
            }
            // 缓存统一落在 skins/remote-*.png：按路径命名判定为已缓存（不依赖此刻文件是否还在，避免把缓存误判成旧皮肤）。
            if (IsRemoteCachePath(path)) return AccountTextureKind.ThirdPartyCached;
            // 旧版本用本地 PNG 覆盖过的第三方账户：不再算本地皮肤，提示重新获取恢复为认证服务器纹理。
            return AccountTextureKind.ThirdPartyLocal;
        }

        if (type == "microsoft")
        {
            if (IsRemote(path))
            {
                return SkinCache.LocalPath(path) is not null
                    ? AccountTextureKind.MicrosoftCached
                    : AccountTextureKind.MicrosoftPending;
            }
            if (!File.Exists(path)) return AccountTextureKind.Unset;
            return IsImportedSkinPath(account, path) ? AccountTextureKind.LocalImported : AccountTextureKind.LocalSkin;
        }

        // 离线账户（含旧配置里没有 Type 的账户）。
        if (IsRemote(path))
        {
            return SkinCache.LocalPath(path) is not null
                ? AccountTextureKind.RemoteCached
                : AccountTextureKind.RemotePending;
        }
        if (!File.Exists(path)) return AccountTextureKind.Unset;
        return IsImportedSkinPath(account, path) ? AccountTextureKind.LocalImported : AccountTextureKind.LocalSkin;
    }

    private static string? PrimarySkinPath(Account account)
        => string.IsNullOrWhiteSpace(account.SkinPath) ? account.AvatarPath : account.SkinPath;

    public static AccountTextureKind ClassifySkinSource(Account? account) => ClassifyTextureSource(account, isCape: false);
    public static AccountTextureKind ClassifyCapeSource(Account? account) => ClassifyTextureSource(account, isCape: true);

    /// <summary>来源分类对应的中文标签（不含「皮肤：」/「披风：」前缀）。</summary>
    public static string TextureSourceLabel(AccountTextureKind kind) => kind switch
    {
        AccountTextureKind.LocalImported => "本地导入",
        AccountTextureKind.LocalSkin => "本地皮肤",
        AccountTextureKind.RemotePending => "远程待下载",
        AccountTextureKind.RemoteCached => "远程（已缓存）",
        AccountTextureKind.MicrosoftCached => "微软账户（已缓存）",
        AccountTextureKind.MicrosoftPending => "微软账户（待下载）",
        AccountTextureKind.ThirdPartyCached => "第三方账户（已缓存）",
        AccountTextureKind.ThirdPartyPending => "第三方账户（待下载）",
        AccountTextureKind.ThirdPartyLocal => "第三方账户（旧皮肤）",
        _ => "未设置",
    };

    /// <summary>账户页皮肤徽标文案，例如「皮肤：第三方账户（已缓存）」。只读，不联网。</summary>
    public static string DescribeSkinSource(Account? account)
        => "皮肤：" + TextureSourceLabel(ClassifySkinSource(account));

    /// <summary>账户页披风徽标文案，例如「披风：第三方账户（已缓存）」。只读，不联网。</summary>
    public static string DescribeCapeSource(Account? account)
        => "披风：" + TextureSourceLabel(ClassifyCapeSource(account));

    /// <summary>账户页皮肤徽标的说明气泡；第三方账户不出现「本地皮肤 / 本地文件」等误导文案。</summary>
    public static string DescribeSkinToolTip(Account? account)
    {
        if (account is null) return "还没有账户。";
        var kind = ClassifySkinSource(account);
        if (IsThirdPartyAccount(account))
        {
            return kind switch
            {
                AccountTextureKind.ThirdPartyCached =>
                    "皮肤来自第三方认证服务器，已缓存；不会使用 PNG 覆盖第三方皮肤，可在「皮肤与披风」里重新获取第三方皮肤与披风。",
                AccountTextureKind.ThirdPartyPending =>
                    "第三方账户的皮肤尚未缓存或缓存缺失；可在「皮肤与披风」里点「重新获取第三方皮肤与披风」重新下载。",
                AccountTextureKind.ThirdPartyLocal =>
                    "该第三方账户仍在使用旧皮肤；建议在「皮肤与披风」里重新获取第三方皮肤与披风，恢复为认证服务器纹理。",
                _ => "当前第三方账户还没有皮肤数据；可在「皮肤与披风」里重新获取第三方皮肤与披风。",
            };
        }

        return kind switch
        {
            AccountTextureKind.MicrosoftCached => "皮肤来自微软账户，已缓存；可在「皮肤与披风」里更换。",
            AccountTextureKind.MicrosoftPending => "微软账户的皮肤尚未下载；联网后会自动缓存，也可在「皮肤与披风」里更换。",
            AccountTextureKind.RemoteCached or AccountTextureKind.RemotePending =>
                "皮肤地址来自账户登录数据；缓存完成后显示头像，可在「皮肤与披风」里更换。",
            AccountTextureKind.LocalImported or AccountTextureKind.LocalSkin => "当前使用本地皮肤；可在「皮肤与披风」里更换。",
            _ => "当前还没有设置皮肤；可在「皮肤与披风」里更换本地皮肤。",
        };
    }

    /// <summary>账户页披风徽标的说明气泡；第三方账户不出现「本地皮肤 / 本地文件」等误导文案。</summary>
    public static string DescribeCapeToolTip(Account? account)
    {
        if (account is null) return "还没有账户。";
        var kind = ClassifyCapeSource(account);
        if (IsThirdPartyAccount(account))
        {
            return kind switch
            {
                AccountTextureKind.ThirdPartyCached =>
                    "披风来自第三方认证服务器，已缓存；可在「皮肤与披风」里重新获取第三方皮肤与披风。",
                AccountTextureKind.ThirdPartyPending =>
                    "第三方账户的披风尚未缓存或缓存缺失；可在「皮肤与披风」里点「重新获取第三方皮肤与披风」重新下载。",
                AccountTextureKind.ThirdPartyLocal =>
                    "该第三方账户仍在使用旧披风；可在「皮肤与披风」里重新获取第三方皮肤与披风，恢复为认证服务器纹理。",
                _ => "第三方账户的登录数据里没有披风纹理；可在「皮肤与披风」里重新获取第三方皮肤与披风。",
            };
        }

        return kind switch
        {
            AccountTextureKind.LocalImported or AccountTextureKind.LocalSkin => "当前使用本地披风；可在「皮肤与披风」里更换。",
            AccountTextureKind.MicrosoftCached or AccountTextureKind.RemoteCached =>
                "披风来自账户登录数据，已缓存；可在「皮肤与披风」里更换。",
            AccountTextureKind.MicrosoftPending or AccountTextureKind.RemotePending =>
                "披风地址尚未下载；联网后会自动缓存，也可在「皮肤与披风」里更换。",
            _ => "当前账户的登录数据里没有披风地址（微软登录不返回披风数据），可在「皮肤与披风」里手动指定披风 PNG。",
        };
    }

    /// <summary>
    /// 账户页披风地址行：第三方账户显示「第三方披风缓存 / 地址（待下载）/ 旧披风」，不称「本地文件」；
    /// 微软 / 离线账户显示缓存路径或本地文件路径；没有披风数据时返回空串。
    /// </summary>
    public static string DescribeCapeAddress(Account? account)
    {
        if (account is null) return "";
        var cape = account.CapePath;
        if (string.IsNullOrWhiteSpace(cape)) return "";
        if (IsThirdPartyAccount(account))
        {
            return ClassifyCapeSource(account) switch
            {
                AccountTextureKind.ThirdPartyCached =>
                    "第三方披风缓存：" + (IsRemote(cape) ? SkinCache.LocalPath(cape) ?? cape : cape),
                AccountTextureKind.ThirdPartyPending when IsRemote(cape) =>
                    "第三方披风地址（待下载）：" + cape,
                AccountTextureKind.ThirdPartyPending =>
                    "第三方披风缓存缺失：" + cape + "（可重新获取）",
                AccountTextureKind.ThirdPartyLocal =>
                    "第三方账户旧披风：" + cape + "（可重新获取）",
                _ => "",
            };
        }

        if (IsRemote(cape))
        {
            var cached = SkinCache.LocalPath(cape);
            return cached is not null ? "披风缓存：" + cached : "披风地址：" + cape;
        }
        return IsLocalFile(cape) ? "披风文件：" + cape : "披风文件：" + cape + "（文件不存在）";
    }

    /// <summary>头像尚未缓存的远程皮肤地址；本地皮肤或已缓存时返回 null（不需要后台预热）。</summary>
    public static string? RemoteSkinUrl(Account? account)
        => account is not null && IsRemote(account.SkinPath) && SkinCache.LocalPath(account.SkinPath) is null
            ? account.SkinPath
            : null;

    /// <summary>
    /// 解析头像可用的本地图片路径：优先「本地已存在的 AvatarPath」，否则回退 SkinPath；
    /// 远程地址只返回 SkinCache 里已下载的缓存文件（getter 里绝不发起同步网络请求）。
    /// 都没有时返回 null，由调用方显示首字块或默认头像。
    /// </summary>
    public static string? ResolveLocalHeadSource(Account? account)
    {
        if (account is null) return null;
        var avatar = account.AvatarPath;
        if (!string.IsNullOrWhiteSpace(avatar))
        {
            if (IsRemote(avatar))
            {
                // AvatarPath 也可能是远程地址（微软登录时与 SkinPath 同源），命中缓存才使用。
                var cachedAvatar = SkinCache.LocalPath(avatar);
                if (cachedAvatar is not null) return cachedAvatar;
            }
            else if (File.Exists(avatar))
            {
                return avatar;
            }
        }

        var skin = account.SkinPath;
        if (string.IsNullOrWhiteSpace(skin)) return null;
        if (IsRemote(skin)) return SkinCache.LocalPath(skin);
        // 本地路径即使暂时不存在也原样返回：PageImages 会自行判空，路径可能稍后才被写入。
        return skin;
    }

    /// <summary>
    /// 解析头像来源（带跨账户回退）：优先账户自己的头像（本地皮肤 / 已缓存的远程皮肤）；
    /// 离线账户自己没有可用皮肤时，借用本机第一个能解析出头像的微软账户的头像
    /// （用户要求「离线账户优先读取微软账户的头像，读取不出来才会使用 Steve 或 Alex」）。
    /// 仍没有时返回 null，由调用方按账户名回退到默认 Steve / Alex 头颅。
    /// <paramref name="store"/> 为 null 时等价于只解析账户自己（保留旧行为）。
    /// </summary>
    public static string? ResolveHeadSource(Store? store, Account? account)
    {
        if (account is null) return null;
        var own = UsableHead(ResolveLocalHeadSource(account));
        if (own is not null) return own;

        // 只有离线账户才借用微软账户头像：微软 / 第三方账户自己的皮肤就是权威来源，
        // 它们在没皮肤时应当显示默认头颅，而不是被另一个账户的头像顶替。
        if (store is null || !IsOfflineAccount(account)) return null;

        // 快照账户列表：后台预热可能同时在改写账户皮肤字段，遍历时避免「集合已修改」。
        foreach (var candidate in store.Accounts.ToList())
        {
            if (candidate is null || !IsMicrosoftAccount(candidate)) continue;
            // 跳过没有皮肤（或皮肤还没缓存）的微软账户，继续找下一个；
            // 不是「只认列表里第一个微软账户」，否则第一个账户没皮肤时回退会失效。
            var inherited = UsableHead(ResolveLocalHeadSource(candidate));
            if (inherited is not null) return inherited;
        }
        return null;
    }

    /// <summary>
    /// 把解析结果收紧成「PageImages 一定能打开的本地文件」：
    /// 本地路径必须真实存在（ResolveLocalHeadSource 对本地 SkinPath 会原样返回不存在的路径），
    /// 远程地址在 ResolveLocalHeadSource 内只有命中缓存才会返回，因此这里统一判存在性即可。
    /// </summary>
    private static string? UsableHead(string? source)
        => source is not null && File.Exists(source) ? source : null;

    /// <summary>是否离线账户（旧配置可能没有 Type 字段，按离线处理）。</summary>
    private static bool IsOfflineAccount(Account account)
        => string.IsNullOrWhiteSpace(account.Type)
           || string.Equals(account.Type.Trim(), "offline", StringComparison.OrdinalIgnoreCase);

    private static bool IsMicrosoftAccount(Account account)
        => string.Equals(account.Type?.Trim(), "microsoft", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否第三方（外置 Yggdrasil / authlib-injector）账户。</summary>
    public static bool IsThirdPartyAccount(Account? account)
        => account is not null
           && string.Equals(account.Type?.Trim(), "thirdparty", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 是否允许用本地 PNG 导入 / 覆盖皮肤：第三方账户的皮肤与披风以认证服务器纹理为准，禁止本地覆盖；
    /// 离线 / 微软账户保持现有本地皮肤功能（也没有账户时返回 false）。
    /// </summary>
    public static bool CanImportLocalSkin(Account? account)
        => account is not null && !IsThirdPartyAccount(account);

    /// <summary>
    /// 通知订阅者重新读取账户皮肤 / 头像（例如皮肤弹层里保存了本地皮肤后）。
    /// 与 <see cref="Updated"/> 相同：可能在任意线程触发，订阅者需自行切回 UI 线程。
    /// </summary>
    public static void NotifyUpdated() => Updated?.Invoke();

    /// <summary>
    /// 皮肤缓存完成后，AvatarPath 应同步成的本地路径；不需要同步时返回 null。
    /// 只处理仍为远程地址的 AvatarPath（本地路径已经是最终结果）：
    /// 1. AvatarPath 自己的远程地址已有缓存 → 使用它的缓存（若正好等于刚缓存的皮肤缓存则用皮肤缓存）；
    /// 2. AvatarPath 与缓存前 SkinPath 是同一个远程地址（头像与皮肤同源）→ 跟随缓存后的皮肤；
    /// 3. 旧数据里皮肤已是本机远程缓存、头像还留在远程旧地址 → 头像跟随皮肤缓存，避免长期「待下载」/旧地址。
    /// </summary>
    public static string? SyncedAvatarPath(Account? account, string? previousSkinPath, string? cachedSkinPath)
    {
        if (account is null) return null;
        var avatar = account.AvatarPath;
        if (string.IsNullOrWhiteSpace(avatar) || !IsRemote(avatar)) return null;

        var avatarCache = SkinCache.LocalPath(avatar);
        if (avatarCache is not null)
        {
            return cachedSkinPath is not null
                   && string.Equals(avatarCache, cachedSkinPath, StringComparison.OrdinalIgnoreCase)
                ? cachedSkinPath
                : avatarCache;
        }

        // 头像与皮肤来自同一个远程地址（登录响应 / 补取 textures 时同时写入）：皮肤缓存好后头像跟着走。
        if (cachedSkinPath is not null
            && string.Equals(avatar, previousSkinPath, StringComparison.OrdinalIgnoreCase))
        {
            return cachedSkinPath;
        }

        // 旧数据修复：缓存前 SkinPath 就已经是 skins/remote-*.png 缓存，AvatarPath 却还停在远程旧地址。
        // 不要求缓存文件此刻存在：路径已指向缓存就应让头像跟随，缓存缺失时下次重新获取即可恢复。
        if (previousSkinPath is not null && IsRemoteCachePath(previousSkinPath)) return previousSkinPath;
        return null;
    }

    /// <summary>
    /// 确保账户的皮肤 / 披风已缓存到本地；成功后把远程 URL 改写为本地路径并保存一次配置。
    /// 缓存远程皮肤时，头像（AvatarPath）若仍指向同一远程皮肤或该地址已有缓存，也同步改写成本地路径
    /// （见 <see cref="SyncedAvatarPath"/>），避免头像长期停在「待下载」/旧地址。
    /// 返回是否改写了账户字段（没有远程地址 / 下载失败都返回 false，不抛异常）。
    /// </summary>
    public static async Task<bool> EnsureAsync(Account account, Store store, CancellationToken ct = default)
    {
        if (account is null || store is null) return false;
        var changed = false;
        try
        {
            // 第三方账户可能登录时没取到皮肤（响应不带 textures / 会话服务器临时失败）：预热时补取一次。
            if (await TryFillThirdPartyTexturesAsync(account, ct).ConfigureAwait(false)) changed = true;

            var previousSkin = account.SkinPath;
            var skin = await EnsureOneAsync(previousSkin, ct).ConfigureAwait(false);
            if (skin is not null && !string.Equals(skin, account.SkinPath, StringComparison.OrdinalIgnoreCase))
            {
                account.SkinPath = skin;
                changed = true;
            }

            // 头像与皮肤同源：AvatarPath 仍是远程地址时，尽量同步成本地缓存路径。
            var syncedAvatar = SyncedAvatarPath(account, previousSkin, skin);
            if (syncedAvatar is not null
                && !string.Equals(syncedAvatar, account.AvatarPath, StringComparison.OrdinalIgnoreCase))
            {
                account.AvatarPath = syncedAvatar;
                changed = true;
            }

            var cape = await EnsureOneAsync(account.CapePath, ct).ConfigureAwait(false);
            if (cape is not null && !string.Equals(cape, account.CapePath, StringComparison.OrdinalIgnoreCase))
            {
                account.CapePath = cape;
                changed = true;
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("缓存账户皮肤失败：" + ex.Message);
            return false;
        }

        if (!changed) return false;
        store.Save();
        AppServices.Log($"账户「{account.Name}」的皮肤信息已更新。");
        return true;
    }

    /// <summary>对单个地址做缓存：只有远程 URL 才可能返回新的本地路径，本地路径不做任何事。</summary>
    private static async Task<string?> EnsureOneAsync(string? path, CancellationToken ct)
    {
        if (!IsRemote(path)) return null;
        return await SkinCache.EnsureAsync(path, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 第三方账户没有任何皮肤地址时，向认证服务器补取一次 textures（登录时服务器抖动 / 响应不带 textures 会走到这里）。
    /// 成功返回 true（账户字段已被改写，由 <see cref="EnsureAsync"/> 统一保存）；
    /// 失败静默返回 false，下次预热再试（带 5 分钟节流，避免反复请求离线的认证服务器）。
    /// </summary>
    private static async Task<bool> TryFillThirdPartyTexturesAsync(Account account, CancellationToken ct)
    {
        if (!string.Equals(account.Type, "thirdparty", StringComparison.OrdinalIgnoreCase)) return false;
        // 已经有皮肤地址（包括皮肤库里手动设置的头像）时保留用户选择，不再请求认证服务器。
        if (!string.IsNullOrWhiteSpace(account.SkinPath) || !string.IsNullOrWhiteSpace(account.AvatarPath)) return false;
        if (string.IsNullOrWhiteSpace(account.AuthlibUrl) || string.IsNullOrWhiteSpace(account.Uuid)) return false;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (ThirdPartyTextureAttempts.TryGetValue(account.Id, out var last) && now - last < ThirdPartyTextureRetryMs) return false;
        ThirdPartyTextureAttempts[account.Id] = now;

        return await YggdrasilAuth.TryFillMissingTexturesAsync(account, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 后台预热所有账户的远程皮肤；并发调用用 <see cref="WarmGate"/> 串行化（排队后多跑的一轮没有网络请求）。
    /// 有任何账户被改写后发布 <see cref="Updated"/>：发布者只做事件通知，不碰 UI。
    /// </summary>
    public static async Task WarmAllAsync(Store store, CancellationToken ct = default)
    {
        if (store is null) return;
        try
        {
            await WarmGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var changed = false;
                // 快照账户列表：预热期间 UI 线程可能新增 / 删除账户，直接遍历会抛「集合已修改」。
                foreach (var account in store.Accounts.ToList())
                {
                    if (ct.IsCancellationRequested) break;
                    if (await EnsureAsync(account, store, ct).ConfigureAwait(false)) changed = true;
                }
                if (changed) Updated?.Invoke();
            }
            finally
            {
                WarmGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // 取消不算失败，静默结束。
        }
        catch (Exception ex)
        {
            AppServices.Log("后台预热账户皮肤失败：" + ex.Message);
        }
    }

    /* ---------------- 第三方皮肤 / 披风强制重新获取 ---------------- */

    /// <summary>
    /// 「重新获取第三方皮肤与披风」：向第三方会话服务器强制重新请求 textures（即使账户已有缓存 / 旧皮肤），
    /// 下载并缓存新纹理成功后才更新账户的 SkinPath / AvatarPath / CapePath 并保存；
    /// 任何一步失败都保留原皮肤（不改动账户字段）并返回给用户看的中文原因。
    /// 成功后发布 <see cref="Updated"/>，账户页 / 主页 / 皮肤弹层据此立即刷新头像与状态。
    /// 与后台预热共用 <see cref="WarmGate"/>，避免与 <see cref="WarmAllAsync"/> 互相覆盖账户字段。
    /// </summary>
    public static async Task<ThirdPartyTextureRefreshResult> RefreshThirdPartyTexturesAsync(
        Account? account, Store? store, CancellationToken ct = default)
    {
        if (account is null || store is null)
            return new ThirdPartyTextureRefreshResult(false, "账户或配置不可用，已保留原皮肤。");
        if (!IsThirdPartyAccount(account))
            return new ThirdPartyTextureRefreshResult(false, "只有第三方账户可以重新获取认证服务器纹理；当前账户的皮肤未被修改。");

        try
        {
            await WarmGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new ThirdPartyTextureRefreshResult(false, "重新获取已取消，已保留原皮肤。");
        }

        ThirdPartyTextureRefreshResult result;
        try
        {
            result = await RefreshThirdPartyTexturesCoreAsync(account, store, ct).ConfigureAwait(false);
        }
        finally
        {
            WarmGate.Release();
        }

        if (result.Ok) Updated?.Invoke();
        return result;
    }

    private static async Task<ThirdPartyTextureRefreshResult> RefreshThirdPartyTexturesCoreAsync(
        Account account, Store store, CancellationToken ct)
    {
        try
        {
            // 1) 强制向会话服务器取最新 textures（忽略账户现有缓存 / 旧皮肤）。
            var fetched = await YggdrasilAuth.FetchFreshTexturesAsync(account, ct).ConfigureAwait(false);
            if (!fetched.Ok)
            {
                return new ThirdPartyTextureRefreshResult(false,
                    "重新获取第三方皮肤与披风失败，已保留原皮肤：" + (fetched.Error ?? "无法连接认证服务器。"));
            }

            // 2) 先下载并缓存新纹理（强制重新下载，不复用旧缓存）；失败不改账户字段、不碰旧缓存文件。
            string? newSkin = null;
            string? newCape = null;
            if (fetched.SkinUrl is not null)
            {
                newSkin = await SkinCache.EnsureFreshAsync(fetched.SkinUrl, ct).ConfigureAwait(false);
                if (newSkin is null)
                {
                    return new ThirdPartyTextureRefreshResult(false,
                        "下载第三方皮肤失败，已保留原皮肤；请检查网络后重试。");
                }
            }
            if (fetched.CapeUrl is not null)
            {
                newCape = await SkinCache.EnsureFreshAsync(fetched.CapeUrl, ct).ConfigureAwait(false);
                if (newCape is null)
                {
                    return new ThirdPartyTextureRefreshResult(false,
                        "下载第三方披风失败，已保留原皮肤与披风；请检查网络后重试。");
                }
            }

            // 3) 全部成功后才一次性提交：服务器未提供的项清空，与认证服务器保持一致。
            var hadSkin = !string.IsNullOrWhiteSpace(account.SkinPath) || !string.IsNullOrWhiteSpace(account.AvatarPath);
            var hadCape = !string.IsNullOrWhiteSpace(account.CapePath);
            account.SkinPath = newSkin;
            account.AvatarPath = newSkin;
            account.CapePath = newCape;
            store.Save();
            AppServices.Log($"账户「{account.Name}」已重新获取第三方皮肤与披风（皮肤：{newSkin ?? "无"}，披风：{newCape ?? "无"}）。");

            string message;
            if (newSkin is not null && newCape is not null)
                message = "已重新获取第三方皮肤与披风，头像已更新。";
            else if (newSkin is not null)
                message = hadCape
                    ? "已重新获取第三方皮肤；认证服务器当前没有披风，已清除旧披风记录。"
                    : "已重新获取第三方皮肤（认证服务器当前没有披风）。";
            else if (newCape is not null)
                message = hadSkin
                    ? "已重新获取第三方披风；认证服务器当前没有皮肤，已清除旧皮肤记录。"
                    : "已重新获取第三方披风（认证服务器当前没有皮肤）。";
            else
                message = "已从认证服务器同步第三方皮肤与披风。";
            return new ThirdPartyTextureRefreshResult(true, message);
        }
        catch (OperationCanceledException)
        {
            return new ThirdPartyTextureRefreshResult(false, "重新获取已取消，已保留原皮肤。");
        }
        catch (Exception ex)
        {
            AppServices.Log("重新获取第三方皮肤与披风失败：" + ex.Message);
            return new ThirdPartyTextureRefreshResult(false, "重新获取失败，已保留原皮肤：" + ex.Message);
        }
    }

    /* ---------------- 本地皮肤导入（服务层保留；账户页入口已移除） ---------------- */

    /// <summary>皮肤 PNG 的大小上限：64×64 皮肤一般只有几 KB，8 MB 足够挡住误选的大图 / 其它文件。</summary>
    private const int MaxSkinFileBytes = 8 * 1024 * 1024;

    /// <summary>PNG 文件头（89 50 4E 47 0D 0A 1A 0A）。</summary>
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>
    /// 账户皮肤目录：&lt;数据根&gt;/skins/accounts/&lt;账户 Id&gt;。
    /// 每个账户一个独立目录：导入新皮肤不会覆盖别的账户，也不会混进皮肤库（皮肤库只扫描 skins 顶层的 PNG）。
    /// </summary>
    public static string AccountSkinDirectory(Account account)
    {
        var raw = string.IsNullOrWhiteSpace(account.Id) ? account.Name : account.Id;
        var key = Paths.SafeFolderName(raw, "account");
        return Path.Combine(Path.Combine(SkinCache.DirectoryPath, "accounts"), key);
    }

    /// <summary>
    /// 校验一张本地 PNG 能不能当皮肤：必须是真 PNG（文件签名 + IHDR 块），尺寸 64×64（现代皮肤）或 64×32（旧版皮肤）。
    /// 返回空串表示通过，否则返回给用户看的中文原因；不抛异常、不发网络请求。
    /// </summary>
    public static string SkinValidationError(string? pngPath)
    {
        if (string.IsNullOrWhiteSpace(pngPath)) return "没有选择皮肤文件。";
        string full;
        try
        {
            full = Path.GetFullPath(pngPath!);
        }
        catch (Exception ex)
        {
            return "皮肤路径无效：" + ex.Message;
        }
        if (!File.Exists(full)) return "文件不存在：" + full;

        long length;
        try
        {
            length = new FileInfo(full).Length;
        }
        catch (Exception ex)
        {
            return "无法读取皮肤文件：" + ex.Message;
        }
        if (length < 24) return "不是有效的 PNG 图片（文件太小）。";
        if (length > MaxSkinFileBytes) return "PNG 文件太大（最大 8 MB）。";

        var header = new byte[24];
        try
        {
            using var stream = File.OpenRead(full);
            var read = 0;
            while (read < header.Length)
            {
                var n = stream.Read(header, read, header.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < header.Length) return "不是有效的 PNG 图片（文件不完整）。";
        }
        catch (Exception ex)
        {
            return "读取皮肤文件失败：" + ex.Message;
        }

        if (!header.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
        {
            return "不是有效的 PNG 图片（文件头不正确）。";
        }
        // PNG 的第一个块必须是 IHDR：偏移 12 起是块类型，偏移 16 / 20 起分别是宽高（大端 32 位）。
        if (header[12] != (byte)'I' || header[13] != (byte)'H' || header[14] != (byte)'D' || header[15] != (byte)'R')
        {
            return "不是有效的 PNG 图片（缺少 IHDR 块）。";
        }
        var width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
        var height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
        return width == 64 && height is 64 or 32
            ? ""
            : $"皮肤尺寸必须是 64×64 或 64×32，当前文件是 {width}×{height}。";
    }

    /// <summary>
    /// 导入本地皮肤：校验 → 复制到当前账户皮肤目录（skin.png）→ 写回 SkinPath / AvatarPath 并保存配置。
    /// 成功后账户头像与皮肤预览立即使用这张皮肤（离线账户同样生效）；不涉及登录流程与账户令牌。
    /// </summary>
    public static SkinImportResult ImportLocalSkin(Account account, Store store, string? pngPath)
    {
        if (account is null || store is null) return new SkinImportResult(false, "账户或配置不可用。");
        // 第三方账户的皮肤 / 披风来自认证服务器，不允许用本地 PNG 覆盖；离线 / 微软保持现有功能。
        if (IsThirdPartyAccount(account))
        {
            return new SkinImportResult(false,
                "第三方账户的皮肤与披风由认证服务器提供，不能导入本地皮肤；请打开「皮肤与披风」重新获取第三方皮肤与披风。");
        }
        var error = SkinValidationError(pngPath);
        if (error.Length > 0) return new SkinImportResult(false, error);

        var source = Path.GetFullPath(pngPath!);
        var directory = AccountSkinDirectory(account);
        var target = Path.Combine(directory, "skin.png");
        try
        {
            Directory.CreateDirectory(directory);
            if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            {
                // 先写临时文件再整体替换：复制 / 写入中途失败不会留下半截皮肤。
                var tmp = target + ".tmp";
                File.Copy(source, tmp, overwrite: true);
                File.Move(tmp, target, overwrite: true);
                // File.Copy 会沿用源文件的写入时间；头像 / 预览缓存按「路径 + 写入时间」判定，
                // 源文件时间恰好与上次相同时会命中旧图，这里统一刷新成当前时间。
                File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("导入本地皮肤失败：" + ex.Message);
            return new SkinImportResult(false, "写入账户皮肤目录失败：" + ex.Message);
        }

        account.SkinPath = target;
        // 头像与皮肤同源：AvatarPath 也指向新皮肤，否则旧头像会在头像解析里继续优先命中。
        account.AvatarPath = target;
        store.Save();
        AppServices.Log($"账户「{account.Name}」已导入本地皮肤：{target}");
        // 主页 / 账户页都订阅了 Updated：导入本地皮肤走同一条刷新链路，主页头像也会立刻更新。
        Updated?.Invoke();
        return new SkinImportResult(true, $"已导入本地皮肤「{Path.GetFileName(source)}」，保存到：{target}", target);
    }
}

/// <summary>本地皮肤导入结果：<see cref="Ok"/> 为 false 时 <see cref="Message"/> 是给用户看的中文原因。</summary>
public sealed record SkinImportResult(bool Ok, string Message, string? TargetPath = null);

/// <summary>第三方皮肤 / 披风强制重新获取的结果：<see cref="Ok"/> 为 false 时 <see cref="Message"/> 是给用户看的中文原因（账户字段保持原样）。</summary>
public sealed record ThirdPartyTextureRefreshResult(bool Ok, string Message);
