using System.IO;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 账户皮肤头像来源：把微软 / 第三方账户的远程皮肤（<see cref="Account.SkinPath"/> / <see cref="Account.CapePath"/>）
/// 在后台下载到本地缓存（<see cref="SkinCache"/>），缓存完成后改写为本地路径并保存配置，
/// 同时发布 <see cref="Updated"/> 让主页 / 账户页刷新头像。任何失败都只写日志，不影响启动与页面展示。
/// 第三方账户登录时没能取到皮肤地址的话，预热时会向认证服务器补取一次（登录后自动修好，无需重新登录）。
/// 离线账户自己没有可用皮肤时，头像解析会借用本机微软账户的头像（见 <see cref="ResolveHeadSource"/>）。
/// 账户页的「导入本地皮肤」也在这里做校验并复制到账户皮肤目录（见 <see cref="ImportLocalSkin"/>）。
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

    /// <summary>
    /// 确保账户的皮肤 / 披风已缓存到本地；成功后把远程 URL 改写为本地路径并保存一次配置。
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

            var skin = await EnsureOneAsync(account.SkinPath, ct).ConfigureAwait(false);
            if (skin is not null && !string.Equals(skin, account.SkinPath, StringComparison.OrdinalIgnoreCase))
            {
                account.SkinPath = skin;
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

    /* ---------------- 本地皮肤导入（账户页「导入本地皮肤」） ---------------- */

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
