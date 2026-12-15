using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LivelyCraft.Models;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Services;

/// <summary>安装 CFPA 汉化资源包的结果：Message 是可以直接显示给用户的中文说明。</summary>
public sealed record LanguagePackResult(bool Ok, string Message, string? InstalledFile);

/// <summary>
/// CFPA 模组汉化资源包（CFPAOrg/Minecraft-Mod-Language-Package）一键安装。
/// 做法与 PCL2 / HMCL 一致：读取 GitHub 最新发布的资产列表 → 按当前 MC 版本与加载器选出资源包
/// （Fabric / Quilt 优先 -Fabric 变体）→ 下载并按 .md5 校验 → 放进 resourcepacks 目录
/// → 把 "file/文件名" 合并进 options.txt 的 resourcePacks 列表，实现「装完即启用」。
/// </summary>
public static class ModLanguagePackService
{
    /// <summary>发布页资产名的固定前缀 / 后缀。</summary>
    private const string AssetPrefix = "Minecraft-Mod-Language-Modpack";
    private const string AssetSuffix = ".zip";
    private const string FabricSuffix = "-Fabric";
    private const string ReleaseApi = "https://api.github.com/repos/CFPAOrg/Minecraft-Mod-Language-Package/releases/latest";

    /// <summary>不经过 GitHub API 的直链前缀：GitHub 匿名 API 有速率限制时用它兜底。</summary>
    private const string ReleaseDownloadBase =
        "https://github.com/CFPAOrg/Minecraft-Mod-Language-Package/releases/latest/download/";

    /// <summary>已知的 CFPA 版本 token（从新到旧）；API 受限时按它逐个探测直链。</summary>
    private static readonly string[] KnownTokens = { "26-1", "1-21", "1-20", "1-19", "1-18", "1-16", "1-12-2", "1-10-2", "1-6" };

    /// <summary>发布信息缓存：10 分钟内重复安装不再请求 API（GitHub 匿名调用只有 60 次/小时/IP）。</summary>
    private static (DateTime FetchedAtUtc, List<ReleaseAsset> Assets)? _assetCache;

    /// <summary>
    /// API 与资源包下载共用的 HttpClient：GitHub API 另有 30 秒的短超时（见 <see cref="FetchLatestAssetsAsync"/>），
    /// 下载大文件则用这里的较长超时。静态实例保证复用连接池；网络代理在 AppServices.Initialize 里先于本实例写入。
    /// </summary>
    private static readonly HttpClient Http = CreateHttpClient();

    /// <summary>序列化 resourcePacks 数组时保留中文资源包名（默认编码器会把中文转成 \uXXXX）。</summary>
    private static readonly JsonSerializerOptions PackListJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
        return client;
    }

    /// <summary>发布资产：名字、下载地址与发布页给的大小（0 表示未知）。</summary>
    private sealed record ReleaseAsset(string Name, string Url, long Size);

    /// <summary>某个版本 token 下的普通 / Fabric 变体资产名（保存发布页上的真实文件名）。</summary>
    private sealed class AssetSet
    {
        public string? Normal { get; set; }
        public string? Fabric { get; set; }
    }

    /* ==================== 安装流程 ==================== */

    /// <summary>安装 / 更新汉化资源包；所有异常都转成 Ok=false 的中文提示，不抛给 UI。</summary>
    public static async Task<LanguagePackResult> InstallAsync(
        Store store,
        Instance instance,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            if (store is null || instance is null) return Fail("没有可安装汉化包的版本。");
            var mcVersion = (instance.Version ?? "").Trim();
            if (mcVersion.Length == 0) return Fail("这个版本还没有指定 Minecraft 版本，无法匹配汉化包。");

            progress?.Report("正在获取 CFPA 汉化包发布信息…");
            var fabric = IsFabricLike(instance.Loader);
            List<ReleaseAsset> assets;
            try
            {
                assets = await FetchLatestAssetsAsync(ct).ConfigureAwait(false);
            }
            catch (Exception apiError) when (!(apiError is OperationCanceledException && ct.IsCancellationRequested))
            {
                // GitHub 匿名 API 只有 60 次/小时/IP，共享出口（校园网 / 公司网 / 代理）很容易被限流：
                // 这时不依赖 API，直接按已知版本逐个探测 releases/latest/download 直链。
                AppServices.Log("获取 CFPA 发布信息失败，改用直链回退：" + apiError.Message);
                progress?.Report("GitHub API 暂时不可用，正在改用 CFPA 直链下载…");
                var fallback = await ProbeFallbackAssetsAsync(mcVersion, fabric, ct).ConfigureAwait(false);
                if (fallback is null)
                {
                    return Fail("访问 CFPA 服务器失败，请检查网络或代理后重试：" + apiError.Message);
                }
                assets = fallback;
            }

            var byName = new Dictionary<string, ReleaseAsset>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in assets) byName[asset.Name] = asset;

            var assetNames = assets.Select(asset => asset.Name).ToList();
            var picked = PickAsset(assetNames, mcVersion, fabric);
            if (picked is null || !byName.TryGetValue(picked, out var zipAsset))
            {
                return Fail("没有在 CFPA 的最新发布里找到可用的汉化资源包。");
            }

            TryParseAsset(picked, out var pickedToken, out var pickedFabric);
            var isGeneric = pickedToken.Length == 0;
            var targetToken = NormalizeVersionToken(mcVersion);

            // 发布页上 zip 与 .md5 的命名并不完全同形：zip 是 dash 版本（1-20），
            // 校验文件是点分版本（1.20.md5 / 1.20-fabric.md5），所以按两种写法都找一遍。
            string? expectedMd5 = null;
            var md5Asset = FindMd5Asset(byName, picked, pickedToken, isGeneric, pickedFabric);
            if (md5Asset is not null)
            {
                progress?.Report("正在获取汉化包校验信息…");
                var md5Text = await DownloadStringAsync(md5Asset.Url, ct).ConfigureAwait(false);
                expectedMd5 = NormalizeMd5(md5Text);
                if (expectedMd5 is null) return Fail("CFPA 汉化包的 MD5 校验文件格式异常，已中止安装。");
            }

            var resourcePacksDir = Path.Combine(PageUi.InstanceDir(store, instance), "resourcepacks");
            Directory.CreateDirectory(resourcePacksDir);
            var targetPath = Path.Combine(resourcePacksDir, picked);

            // 已经装过同一版本（且 MD5 一致）时不重复下载，直接走「确保启用」流程。
            var needsDownload = true;
            if (expectedMd5 is not null && File.Exists(targetPath))
            {
                var existingMd5 = await Md5OfFileAsync(targetPath, ct).ConfigureAwait(false);
                needsDownload = !string.Equals(existingMd5, expectedMd5, StringComparison.OrdinalIgnoreCase);
            }

            if (needsDownload)
            {
                progress?.Report("正在下载汉化包：" + picked);
                await DownloadToFileAsync(zipAsset.Url, targetPath, zipAsset.Size, progress, ct).ConfigureAwait(false);
                if (expectedMd5 is not null)
                {
                    progress?.Report("正在校验汉化包完整性…");
                    var actualMd5 = await Md5OfFileAsync(targetPath, ct).ConfigureAwait(false);
                    if (!string.Equals(actualMd5, expectedMd5, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDelete(targetPath);
                        return Fail("汉化包 MD5 校验失败，已删除下载文件（可能没有下载完整，请重试）。");
                    }
                }
            }
            else
            {
                progress?.Report("本地已有同一版本的汉化包，跳过下载。");
            }

            var size = new FileInfo(targetPath).Length;
            if (size <= 0)
            {
                TryDelete(targetPath);
                return Fail("汉化包下载失败：文件是空的。");
            }

            progress?.Report("正在把汉化包加入资源包列表…");
            var optionsPath = ResolveOptionsFile(store, instance);
            var entry = "file/" + picked;
            var enabled = TryEnableResourcePack(optionsPath, entry, out var enableError);
            if (!enabled)
            {
                AppServices.Log($"CFPA 汉化包已下载，但自动启用失败（{optionsPath}）：{enableError}");
            }

            var packageText = isGeneric ? "通用包" : "汉化包 " + TokenToVersionText(pickedToken);
            var message = new StringBuilder();
            message.Append($"已安装 CFPA {packageText}（{picked}，{FormatBytes(size)}）");
            message.Append(enabled ? "，已加入资源包列表并启用。" : "；自动启用失败，请到游戏内「选项 → 资源包」手动启用。");
            if (isGeneric)
            {
                message.Append(" 未找到与你版本精确匹配的包，已安装最新通用包。");
            }
            else if (targetToken is not null && !string.Equals(pickedToken, targetToken, StringComparison.OrdinalIgnoreCase))
            {
                message.Append($" 未找到与你版本精确匹配的包，已改用最接近的 {TokenToVersionText(pickedToken)}。");
            }
            message.Append('\n').Append("保存位置：").Append(targetPath);
            message.Append('\n').Append("若游戏内提示不兼容，请在「选项 → 资源包」里允许使用。");

            AppServices.Log($"CFPA 汉化包安装完成：{picked} → {targetPath}（自动启用：{(enabled ? "是" : "否")}）");
            return new LanguagePackResult(true, message.ToString(), targetPath);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Fail("已取消安装汉化包。");
        }
        catch (Exception ex)
        {
            AppServices.Log("安装 CFPA 汉化包异常：" + ex);
            // HttpClient 对 30 秒 API 超时抛的是 TaskCanceledException（用户并没有取消）：
            // 给出可操作的中文提示，而不是 “A task was canceled”。
            if (ex is TaskCanceledException)
            {
                return Fail("连接 CFPA 服务器超时，请检查网络后重试。");
            }
            if (ex is HttpRequestException)
            {
                return Fail("访问 CFPA 服务器失败，请检查网络或代理后重试：" + ex.Message);
            }
            return Fail("安装汉化包失败：" + ex.Message);
        }
    }

    /// <summary>读取 GitHub 最新发布的 assets 列表（30 秒短超时，失败抛出带原因的异常，由调用方统一转成中文）。</summary>
    private static async Task<List<ReleaseAsset>> FetchLatestAssetsAsync(CancellationToken ct)
    {
        // 同一进程内 10 分钟内重复安装直接复用缓存，避免触发 GitHub 匿名 API 速率限制。
        if (_assetCache is { } cached && DateTime.UtcNow - cached.FetchedAtUtc < TimeSpan.FromMinutes(10))
        {
            return cached.Assets;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var json = await Http.GetStringAsync(ReleaseApi, timeout.Token).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("assets", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("CFPA 发布信息里没有 assets 字段。");
        }

        var assets = new List<ReleaseAsset>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var url = item.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
            var size = item.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsedSize)
                ? parsedSize
                : 0;
            assets.Add(new ReleaseAsset(name.Trim(), url.Trim(), size));
        }

        if (assets.Count == 0) throw new InvalidOperationException("CFPA 的最新发布里没有任何可下载文件。");
        _assetCache = (DateTime.UtcNow, assets);
        return assets;
    }

    /// <summary>
    /// GitHub API 不可用时的直链回退：不查 API，按「精确版本 → 同大版本 → 更低版本 → 通用包」的顺序，
    /// 逐个 HEAD 探测 releases/latest/download 下是否存在对应资源包；命中后顺带探测 .md5 以保留校验能力。
    /// 返回 null 表示所有候选都不存在（网络问题或发布结构变化）。
    /// </summary>
    private static async Task<List<ReleaseAsset>?> ProbeFallbackAssetsAsync(string mcVersion, bool fabric, CancellationToken ct)
    {
        var targetToken = NormalizeVersionToken(mcVersion);
        foreach (var token in CandidateTokens(targetToken))
        {
            var variants = fabric ? new[] { true, false } : new[] { false };
            foreach (var isFabric in variants)
            {
                var name = token.Length == 0
                    ? AssetPrefix + AssetSuffix
                    : $"{AssetPrefix}-{token}{(isFabric ? FabricSuffix : "")}{AssetSuffix}";
                var url = ReleaseDownloadBase + name;
                var size = await ProbeSizeAsync(url, ct).ConfigureAwait(false);
                if (size is null) continue;

                var assets = new List<ReleaseAsset> { new(name, url, size.Value) };
                if (token.Length > 0)
                {
                    var dotVersion = TokenToVersionText(token);
                    var suffix = isFabric ? FabricSuffix : "";
                    foreach (var md5Name in new[] { dotVersion + suffix.ToLowerInvariant() + ".md5", token + suffix + ".md5" })
                    {
                        var md5Size = await ProbeSizeAsync(ReleaseDownloadBase + md5Name, ct).ConfigureAwait(false);
                        if (md5Size is null) continue;
                        assets.Add(new ReleaseAsset(md5Name, ReleaseDownloadBase + md5Name, md5Size.Value));
                        break;
                    }
                }
                return assets;
            }
        }
        return null;
    }

    /// <summary>回退探测的候选 token 顺序：精确版本 → 同大版本 → 不高于目标的已知版本 → 通用包。</summary>
    private static IEnumerable<string> CandidateTokens(string? targetToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (targetToken is not null && seen.Add(targetToken)) yield return targetToken;

        if (targetToken is not null)
        {
            var majorPrefix = targetToken.Split('-')[0] + "-";
            foreach (var token in KnownTokens)
            {
                if (token.StartsWith(majorPrefix, StringComparison.OrdinalIgnoreCase) && seen.Add(token)) yield return token;
            }
            foreach (var token in KnownTokens)
            {
                if (CompareVersionTokens(token, targetToken) <= 0 && seen.Add(token)) yield return token;
            }
        }

        foreach (var token in KnownTokens)
        {
            if (seen.Add(token)) yield return token;
        }
        yield return "";
    }

    /// <summary>HEAD 探测直链是否存在；成功返回 Content-Length（未知时 0），不存在 / 超时返回 null。</summary>
    private static async Task<long?> ProbeSizeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return response.Content.Headers.ContentLength ?? 0;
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

    /* ==================== 资产选择（纯函数，自检直接调用） ==================== */

    /// <summary>
    /// 纯映射：从发布资产名里选出要安装的资源包（不联网，便于自检）。规则：
    /// 1. 目标版本截到 major.minor 再转 token（1.20.1 → "1-20"，26.4 → "26-4"）；
    /// 2. 先找精确 token；Fabric / Quilt 优先 *-Fabric 变体，没有则用普通包；
    /// 3. 再找同一 major.minor 行的补丁包（目标 1.10 → 1-10-2），取数字最大的；
    /// 4. 再找全量最新版本包 —— 仅当它不高于当前游戏版本（旧游戏不能装新版本的语言文件）；
    /// 5. 最后回退通用包 Minecraft-Mod-Language-Modpack.zip；都没有时返回 null。
    /// 以 .md5 结尾的校验文件永远不参与选择。
    /// </summary>
    public static string? PickAsset(IReadOnlyList<string>? assetNames, string mcVersion, bool fabric)
    {
        if (assetNames is null || assetNames.Count == 0) return null;

        var sets = new Dictionary<string, AssetSet>(StringComparer.OrdinalIgnoreCase);
        string? generic = null;
        foreach (var raw in assetNames)
        {
            if (raw is null) continue;
            var name = raw.Trim();
            if (name.Length == 0 || !TryParseAsset(name, out var token, out var isFabric)) continue;

            if (token.Length == 0)
            {
                // 通用包（不带版本号）：只在没有可匹配的版本包时使用。
                generic ??= name;
                continue;
            }

            if (!sets.TryGetValue(token, out var set))
            {
                set = new AssetSet();
                sets[token] = set;
            }
            if (isFabric) set.Fabric ??= name;
            else set.Normal ??= name;
        }

        var targetToken = NormalizeVersionToken(mcVersion);
        if (targetToken is null) return generic;

        // 1) 精确版本（含 Fabric 变体优先）。
        if (sets.TryGetValue(targetToken, out var exact) && ResolveVariant(exact, fabric) is { } exactName)
        {
            return exactName;
        }

        // 2) 同一 major.minor 行的补丁版本（例如目标 1.10 → 1-10-2；目标 26-4 → 26-4-x）。
        var linePrefix = targetToken + "-";
        var sameLine = sets
            .Where(pair => pair.Key.StartsWith(linePrefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(pair => pair.Key, VersionTokenComparer.Instance)
            .Select(pair => ResolveVariant(pair.Value, fabric))
            .FirstOrDefault(name => name is not null);
        if (sameLine is not null) return sameLine;

        // 3) 全量最新版本包：只有不高于当前游戏版本时才用，避免给旧版本装上新版本的语言文件。
        var latest = sets
            .OrderByDescending(pair => pair.Key, VersionTokenComparer.Instance)
            .Select(pair => (Token: pair.Key, Name: ResolveVariant(pair.Value, fabric)))
            .FirstOrDefault(item => item.Name is not null);
        if (latest.Name is not null
            && latest.Token is not null
            && CompareVersionTokens(latest.Token, targetToken) <= 0)
        {
            return latest.Name;
        }

        // 4) 通用包。
        return generic;
    }

    /// <summary>
    /// 解析发布资产名：返回版本 token（"1-20" / "26-1"，通用包为空串）与是否 -Fabric 变体。
    /// 只认 Minecraft-Mod-Language-Modpack*.zip，所以 .md5 校验文件自然被忽略。
    /// </summary>
    private static bool TryParseAsset(string name, out string token, out bool fabric)
    {
        token = "";
        fabric = false;
        if (!name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase)) return false;

        var stem = name[..^AssetSuffix.Length];
        if (!stem.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var rest = stem[AssetPrefix.Length..];
        if (rest.Length == 0) return true; // 通用包 Minecraft-Mod-Language-Modpack.zip
        if (rest[0] != '-') return false;
        rest = rest[1..];

        if (rest.EndsWith(FabricSuffix, StringComparison.OrdinalIgnoreCase))
        {
            fabric = true;
            rest = rest[..^FabricSuffix.Length];
        }
        if (rest.Length == 0) return false;

        // token 只允许「数字-数字-…」，避免把别的 zip 误当成版本包。
        foreach (var part in rest.Split('-'))
        {
            if (part.Length == 0) return false;
            foreach (var ch in part)
            {
                if (ch is < '0' or > '9') return false;
            }
        }
        token = rest;
        return true;
    }

    /// <summary>Fabric / Quilt 优先 -Fabric 变体，没有时退回普通包；原版 / Forge 只用普通包。</summary>
    private static string? ResolveVariant(AssetSet set, bool fabric)
        => fabric && set.Fabric is not null ? set.Fabric : set.Normal;

    /// <summary>MC 版本 → 资产 token：截到 major.minor，再把 '.' 换成 '-'（1.20.1 → "1-20"，26.4 → "26-4"）。</summary>
    private static string? NormalizeVersionToken(string? mcVersion)
    {
        var text = (mcVersion ?? "").Trim();
        if (text.Length == 0) return null;

        // 只取开头的「数字 . 数字 …」，忽略 "1.20.1-pre1" 之类的后缀。
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.')) end++;
        var core = text[..end].TrimEnd('.');
        if (core.Length == 0) return null;

        var parts = core.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var take = Math.Min(parts.Length, 2);
        return string.Join('-', parts.Take(take));
    }

    /// <summary>按 token 的数字段比较版本（"1-10" &gt; "1-6"，"26-1" &gt; "1-21"）；字典序只用于完全相同时的稳定排序。</summary>
    private static int CompareVersionTokens(string left, string right)
    {
        var leftParts = left.Split('-');
        var rightParts = right.Split('-');
        var count = Math.Max(leftParts.Length, rightParts.Length);
        for (var index = 0; index < count; index++)
        {
            var leftValue = 0;
            if (index < leftParts.Length) int.TryParse(leftParts[index], out leftValue);
            var rightValue = 0;
            if (index < rightParts.Length) int.TryParse(rightParts[index], out rightValue);
            if (leftValue != rightValue) return leftValue.CompareTo(rightValue);
        }
        return 0;
    }

    /// <summary>版本 token 的数字比较器（供 OrderByDescending 使用）。</summary>
    private sealed class VersionTokenComparer : IComparer<string>
    {
        public static readonly VersionTokenComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            var left = x ?? "";
            var right = y ?? "";
            var result = CompareVersionTokens(left, right);
            return result != 0 ? result : string.Compare(left, right, StringComparison.Ordinal);
        }
    }

    /* ==================== 下载 / 校验 ==================== */

    /// <summary>
    /// 找出所选资源包对应的 .md5 资产。实际发布里校验文件用「点分版本名 + 可选 -fabric」
    /// （zip 是 Minecraft-Mod-Language-Modpack-1-20-Fabric.zip，对应 1.20-fabric.md5），
    /// 这里同时兼容「与 zip 同形的 dash 版本」写法；字典大小写不敏感，Fabric / fabric 都能命中。
    /// 找不到时返回 null（该版本没有校验文件，直接跳过校验）。
    /// </summary>
    private static ReleaseAsset? FindMd5Asset(
        IReadOnlyDictionary<string, ReleaseAsset> byName,
        string pickedName,
        string token,
        bool isGeneric,
        bool isFabricVariant)
    {
        if (isGeneric)
        {
            var genericMd5 = pickedName[..^AssetSuffix.Length] + ".md5";
            return byName.TryGetValue(genericMd5, out var genericAsset) ? genericAsset : null;
        }

        var dotVersion = TokenToVersionText(token);
        var suffix = isFabricVariant ? FabricSuffix : "";
        foreach (var candidate in new[]
                 {
                     dotVersion + suffix + ".md5",
                     token + suffix + ".md5",
                 })
        {
            if (byName.TryGetValue(candidate, out var asset)) return asset;
        }
        return null;
    }

    /// <summary>下载小文本（.md5）；30 秒超时，避免发布页卡住整个安装。</summary>
    private static async Task<string> DownloadStringAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return await Http.GetStringAsync(url, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>流式下载到 .part 临时文件，全部读到后再改名到目标路径；失败时不留半截文件。</summary>
    private static async Task DownloadToFileAsync(
        string url,
        string target,
        long expectedSize,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var temp = target + ".part";
        TryDelete(temp);
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"下载汉化包失败：HTTP {(int)response.StatusCode}");
            }

            var total = response.Content.Headers.ContentLength ?? expectedSize;
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

            var buffer = new byte[81920];
            long received = 0;
            var lastPercent = -10;
            // 必须先把 FileStream 关掉再 File.Move：Windows 上文件仍被本进程打开时移动 / 覆盖会报
            // “The process cannot access the file because it is being used by another process”。
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (total > 0)
                    {
                        var percent = (int)(received * 100 / total);
                        if (percent >= lastPercent + 10 && percent < 100)
                        {
                            lastPercent = percent;
                            progress?.Report($"正在下载汉化包 {percent}%…");
                        }
                    }
                }
                await file.FlushAsync(ct).ConfigureAwait(false);
            }

            if (received <= 0) throw new InvalidDataException("下载到的汉化包是空文件。");
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>计算文件 MD5（小写 hex）。</summary>
    private static async Task<string> Md5OfFileAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await MD5.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>从 .md5 文件内容里取出 32 位十六进制摘要；格式不对返回 null（有些文件会带文件名或换行）。</summary>
    private static string? NormalizeMd5(string? text)
    {
        var raw = (text ?? "").Trim();
        foreach (var part in raw.Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length == 32 && part.All(Uri.IsHexDigit)) return part.ToLowerInvariant();
        }
        return null;
    }

    /* ==================== options.txt 自动启用 ==================== */

    /// <summary>
    /// 决定把 resourcePacks 写进哪个 options.txt：优先版本目录里的；版本隔离关闭（或版本目录就是游戏根目录）时
    /// 游戏实际读的是游戏根目录的 options.txt，此时更新根目录那份，避免写进版本目录后游戏读不到。
    /// </summary>
    private static string ResolveOptionsFile(Store store, Instance instance)
    {
        var instanceDir = PageUi.InstanceDir(store, instance);
        var instanceOptions = Path.Combine(instanceDir, "options.txt");
        if (File.Exists(instanceOptions)) return instanceOptions;

        // 版本所属的游戏根目录：多游戏目录下不能直接用设置里的主目录。
        var gameRoot = Paths.OwnerGameDir(instance.Path, store.Settings.GameDir);
        var gameOptions = Path.Combine(gameRoot, "options.txt");
        var sharesGameRoot = !instance.VersionIsolation || IsSameDirectory(instanceDir, gameRoot);
        // 未隔离版本读写游戏根目录 options.txt：文件不存在时也应写根目录，不能写进版本目录。
        if (sharesGameRoot) return gameOptions;

        // 没有现成文件时在版本目录新建：游戏启动时会补齐其余选项。
        return instanceOptions;
    }

    /// <summary>
    /// 把 "file/文件名" 合并进 options.txt 的 resourcePacks 行（JSON 数组，保留原有项并去重）。
    /// 写入用临时文件 + 替换，写到一半崩溃不会截断 options.txt（与默认配置页一致）。
    /// </summary>
    private static bool TryEnableResourcePack(string optionsPath, string entry, out string error)
    {
        error = "";
        try
        {
            var lines = File.Exists(optionsPath) ? File.ReadAllLines(optionsPath).ToList() : new List<string>();
            var index = lines.FindIndex(line => line.StartsWith("resourcePacks:", StringComparison.OrdinalIgnoreCase));

            List<string> packs;
            if (index >= 0)
            {
                var raw = lines[index]["resourcePacks:".Length..].Trim();
                var parsed = ParsePackList(raw);
                if (parsed is null)
                {
                    error = "options.txt 里的 resourcePacks 不是 JSON 数组，已保持原样。";
                    return false;
                }
                packs = parsed;
            }
            else
            {
                packs = new List<string>();
            }

            if (!packs.Contains(entry, StringComparer.OrdinalIgnoreCase)) packs.Add(entry);
            var newLine = "resourcePacks:" + JsonSerializer.Serialize(packs, PackListJsonOptions);
            if (index >= 0) lines[index] = newLine;
            else lines.Add(newLine);

            var directory = Path.GetDirectoryName(optionsPath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

            var temp = optionsPath + ".tmp";
            try
            {
                File.WriteAllLines(temp, lines, new UTF8Encoding(false));
                File.Move(temp, optionsPath, overwrite: true);
            }
            finally
            {
                TryDelete(temp);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>解析 resourcePacks 的 JSON 数组；空串视为空列表，格式不对返回 null（调用方保持原文件不动）。</summary>
    private static List<string>? ParsePackList(string raw)
    {
        if (raw.Length == 0) return new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var result = new List<string>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) result.Add(item.GetString() ?? "");
            }
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /* ==================== 小工具 ==================== */

    private static bool IsFabricLike(string? loader)
    {
        var text = (loader ?? "").Trim();
        return string.Equals(text, "fabric", StringComparison.OrdinalIgnoreCase)
               || string.Equals(text, "quilt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>资产 token → 展示用版本号（"1-20" → "1.20"，"26-1" → "26.1"）。</summary>
    private static string TokenToVersionText(string token) => token.Replace('-', '.');

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024.0 / 1024.0:0.00} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    private static bool IsSameDirectory(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            /* 清理失败不影响安装结果 */
        }
    }

    private static LanguagePackResult Fail(string message) => new(false, message, null);
}
