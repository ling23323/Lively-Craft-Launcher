using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using LivelyCraft.Models;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Services;

/// <summary>已装整合包的更新检测结果（可直接绑定到「检查更新」按钮与提示文本）。</summary>
/// <param name="CanCheck">当前环境能否检查更新（不是平台整合包 / 缺 API Key / 网络失败时为 false）。</param>
/// <param name="Available">是否有比已安装版本更新的版本。</param>
/// <param name="SourceLabel">来源显示名：Modrinth / CurseForge。</param>
/// <param name="CurrentVersionName">当前已安装的整合包版本名（没有记录时为空串）。</param>
/// <param name="LatestVersionId">最新版本 ID（Modrinth version id / CurseForge file id）。</param>
/// <param name="LatestVersionName">最新版本名（Modrinth 版本号 / CurseForge 文件名）。</param>
/// <param name="DownloadUrl">最新整合包的下载地址；拿不到时为 null。</param>
/// <param name="Sha1">最新整合包的 SHA1（平台没给时为 null）。</param>
/// <param name="Size">最新整合包大小（字节；未知时为 null）。</param>
/// <param name="Message">可以直接展示给用户的中文说明。</param>
public sealed record ModpackUpdateInfo(
    bool CanCheck,
    bool Available,
    string SourceLabel,
    string CurrentVersionName,
    string LatestVersionId,
    string LatestVersionName,
    string? DownloadUrl,
    string? Sha1,
    long? Size,
    string Message);

/// <summary>
/// 已装整合包的更新检测与一键更新。
/// 安装整合包时 <see cref="ModrinthClient"/> / <see cref="CurseForgeClient"/> 会把来源写进
/// <see cref="Instance"/>（ModpackSource / ModpackProjectId / ModpackVersionId / ModpackVersionName），
/// 这里按来源查询平台上更新的版本，再用现有整合包安装器覆盖安装。
/// 注意：覆盖安装不会删除旧版本多出来的模组 / 配置文件，更新完成后需要用户到「Mod 管理」里清理。
/// </summary>
public static class ModpackUpdateService
{
    /// <summary>更新完成后固定附加的提示：覆盖安装不会自动删除旧版本多出来的模组。</summary>
    private const string LeftoverModsNote =
        "更新完成：旧版本多出来的模组 / 配置文件不会自动删除，需要到「Mod 管理」里手动清理。";

    private const string ModrinthApi = ModrinthClient.Api;

    /// <summary>
    /// 更新检测用的 HttpClient：Modrinth 要求带可识别 User-Agent（查询公开版本列表不需要 Key）；
    /// 静态共享以复用连接池，30 秒超时避免网络异常时界面长时间等待。
    /// </summary>
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
        return client;
    }

    /* ==================== 检查更新 ==================== */

    /// <summary>
    /// 检查已装整合包是否有更新。所有失败（不是平台整合包 / 缺 API Key / 网络异常 / 解析失败）
    /// 都转换成 CanCheck=false 或 Available=false 的中文提示，不向调用方抛异常。
    /// </summary>
    public static async Task<ModpackUpdateInfo> CheckAsync(Instance instance, CancellationToken ct = default)
    {
        // 防御性判空：调用方传错时给出提示，而不是让异常冒到 UI 线程。
        if (instance is null)
        {
            return new ModpackUpdateInfo(
                false, false, "", "", "", "", null, null, null, "没有可检查更新的版本。");
        }

        try
        {
            if (!instance.HasModpackSource)
            {
                return Info(instance, false, false,
                    "这个版本不是从 Modrinth / CurseForge 安装的整合包，无法自动检查更新。");
            }

            return string.Equals(instance.ModpackSource, "modrinth", StringComparison.OrdinalIgnoreCase)
                ? await CheckModrinthAsync(instance, ct).ConfigureAwait(false)
                : await CheckCurseForgeAsync(instance, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Info(instance, false, false, "检查更新已取消。");
        }
        catch (OperationCanceledException)
        {
            // HttpClient 超时也会抛 TaskCanceledException（内部带 TimeoutException），与用户取消区分开。
            return Info(instance, false, false, "检查更新超时（30 秒），请检查网络或代理后重试。");
        }
        catch (HttpRequestException ex)
        {
            AppServices.Log($"检查整合包更新失败（网络，{instance.Name}）：{ex.Message}");
            return Info(instance, false, false, "检查更新失败：无法连接更新服务器，请检查网络或代理后重试。");
        }
        catch (Exception ex)
        {
            AppServices.Log($"检查整合包更新失败（{instance.Name}）：{ex.Message}");
            return Info(instance, false, false, "检查更新失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Modrinth：GET /project/{projectId}/version 拿全部版本（公开接口，无需 Key），
    /// 按「游戏版本 + 加载器」本地过滤后按 date_published 取最新，与实例记录的版本 ID 比较。
    /// </summary>
    private static async Task<ModpackUpdateInfo> CheckModrinthAsync(Instance instance, CancellationToken ct)
    {
        var projectId = instance.ModpackProjectId.Trim();
        var url = $"{ModrinthApi}/project/{Uri.EscapeDataString(projectId)}/version";

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            var detail = status switch
            {
                429 => "Modrinth 请求过于频繁（HTTP 429），请稍后重试。",
                404 => "Modrinth 上找不到这个整合包（HTTP 404），项目可能已下架或转为私有。",
                _ => $"Modrinth 更新服务器返回 HTTP {status}，请稍后重试。",
            };
            AppServices.Log($"检查 Modrinth 整合包更新失败（项目 {projectId}）：{detail}");
            return Info(instance, false, false, detail);
        }

        using var doc = JsonDocument.Parse(
            await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            AppServices.Log($"Modrinth 整合包更新信息格式异常（项目 {projectId}）：根节点不是版本数组。");
            return Info(instance, false, false, "更新信息格式异常：Modrinth 没有返回版本列表。");
        }

        var candidates = new List<ResourceVersion>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var version = ParseModrinthVersion(item);
            if (version is null) continue;
            if (!MatchesGameVersion(version, instance.Version)) continue;
            if (!MatchesLoader(version, instance.Loader)) continue;
            // 没有可下载的 .mrpack（例如只在别的加载器分支发布）时不算候选。
            if (string.IsNullOrWhiteSpace(version.DownloadUrl)) continue;
            candidates.Add(version);
        }

        if (candidates.Count == 0)
        {
            return Info(instance, true, false,
                "没有找到与当前游戏版本 / 加载器兼容的可下载整合包版本。");
        }

        var latest = candidates
            .OrderByDescending(version => ParseDate(version.DatePublished) ?? DateTimeOffset.MinValue)
            .First();

        if (SameVersion(latest.VersionId, instance.ModpackVersionId))
        {
            return Info(instance, true, false, "已是最新版本",
                latest.VersionId, DisplayVersionName(latest), latest.DownloadUrl, Sha1OrNull(latest), latest.FileSize);
        }

        var name = DisplayVersionName(latest);
        var current = string.IsNullOrWhiteSpace(instance.ModpackVersionName) ? "未知" : instance.ModpackVersionName;
        AppServices.Log($"发现 Modrinth 整合包更新：{projectId} {current} → {name}（{latest.VersionId}）。");
        return Info(instance, true, true, $"发现新版本：{name}（当前版本：{current}）。",
            latest.VersionId, name, latest.DownloadUrl, Sha1OrNull(latest), latest.FileSize);
    }

    /// <summary>
    /// CurseForge：需要 API Key；按游戏版本 / 加载器查文件列表，按 fileDate 取最新，与实例记录的
    /// 版本 ID（CurseForge file id）比较。
    /// </summary>
    private static async Task<ModpackUpdateInfo> CheckCurseForgeAsync(Instance instance, CancellationToken ct)
    {
        if (!AppServices.CurseForge.HasApiKey)
        {
            return Info(instance, false, false, "需要 CurseForge API Key：设置 → 社区");
        }

        var projectId = instance.ModpackProjectId.Trim();
        var files = await AppServices.CurseForge
            .GetFilesAsync(projectId, "modpack", instance.Version, instance.Loader, ct)
            .ConfigureAwait(false);

        // 个别整合包在 CurseForge 上只标了游戏版本、没标加载器：按加载器过滤后为空时，
        // 退一步只按游戏版本再查一次，避免把「加载器标签缺失」误判成「没有更新」。
        if (files.Count == 0
            && !string.IsNullOrWhiteSpace(instance.Loader)
            && !string.Equals(instance.Loader.Trim(), "vanilla", StringComparison.OrdinalIgnoreCase))
        {
            files = await AppServices.CurseForge
                .GetFilesAsync(projectId, "modpack", instance.Version, null, ct)
                .ConfigureAwait(false);
        }

        if (files.Count == 0)
        {
            return Info(instance, true, false, "没有找到与当前游戏版本兼容的整合包文件。");
        }

        // 文件列表一般已按发布时间从新到旧排列；接口分页时顺序不保证，这里本地再排一次。
        var latest = files
            .OrderByDescending(file => file.FileDate)
            .First();
        var latestId = latest.Id.ToString(CultureInfo.InvariantCulture);
        var latestName = latest.FileName;

        if (SameVersion(latestId, instance.ModpackVersionId))
        {
            return Info(instance, true, false, "已是最新版本",
                latestId, latestName, latest.DownloadUrl, latest.Sha1, SizeOrNull(latest.FileLength));
        }

        var current = string.IsNullOrWhiteSpace(instance.ModpackVersionName) ? "未知" : instance.ModpackVersionName;
        var display = string.IsNullOrWhiteSpace(latest.DisplayName) ? latestName : latest.DisplayName;
        AppServices.Log($"发现 CurseForge 整合包更新：{projectId} {current} → {display}（{latestId}）。");

        // 作者禁止第三方分发时拿不到 downloadUrl：仍然提示有新版本，但引导用户去网页手动更新。
        var message = string.IsNullOrWhiteSpace(latest.DownloadUrl)
            ? $"发现新版本：{display}，但作者禁止第三方下载，请到 CurseForge 网页手动更新。"
            : $"发现新版本：{display}（当前版本：{current}）。";
        return Info(instance, true, true, message,
            latestId, latestName, latest.DownloadUrl, latest.Sha1, SizeOrNull(latest.FileLength));
    }

    /* ==================== 一键更新 ==================== */

    /// <summary>
    /// 一键更新：先自动备份当前版本（失败不阻断），再按来源重新下载并覆盖安装最新整合包，
    /// 成功后把新的版本记录写回实例。失败 / 取消都返回中文 Error，不向调用方抛异常。
    /// </summary>
    public static async Task<ModPackInstallResult> ApplyAsync(
        Store store,
        Instance instance,
        ModpackUpdateInfo update,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (store is null || instance is null) return Failure("没有可更新的版本。");
        if (update is null || !update.Available) return Failure("当前没有可安装的整合包更新。");
        if (!instance.HasModpackSource) return Failure("这个版本不是从 Modrinth / CurseForge 安装的整合包，无法一键更新。");

        try
        {
            progress?.Report("正在备份当前版本…");
            var backup = AppServices.Backups.CreateAuto(store, instance, keep: 3);
            progress?.Report(backup is null
                ? "备份失败（已跳过，仅在日志里记录），继续更新…"
                : "已备份当前版本。");

            return string.Equals(instance.ModpackSource, "modrinth", StringComparison.OrdinalIgnoreCase)
                ? await ApplyModrinthAsync(store, instance, update, progress, ct).ConfigureAwait(false)
                : await ApplyCurseForgeAsync(store, instance, update, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Failure("整合包更新已取消（更新前的自动备份已保留）。");
        }
        catch (Exception ex)
        {
            AppServices.Log($"整合包更新失败（{instance.Name}）：{ex.Message}");
            return Failure("整合包更新失败：" + ex.Message);
        }
    }

    /// <summary>Modrinth：下载最新 .mrpack 到缓存目录，交给现有整合包安装器覆盖安装。</summary>
    private static async Task<ModPackInstallResult> ApplyModrinthAsync(
        Store store,
        Instance instance,
        ModpackUpdateInfo update,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.LatestVersionId))
        {
            return Failure("这个更新没有可用的下载地址，请到 Modrinth 网页手动下载整合包。");
        }

        var cacheDir = Path.Combine(Paths.CacheDir, "modpacks");
        Directory.CreateDirectory(cacheDir);
        // 版本 ID 只含字母数字，直接用「版本 ID + .mrpack」作缓存文件名，避免复用旧版本包。
        var packPath = Path.Combine(cacheDir, update.LatestVersionId + ".mrpack");

        progress?.Report($"下载整合包 {Path.GetFileName(packPath)}…");
        await new Downloader("official", 1).RunAsync(new[]
        {
            new DownloadTask
            {
                Url = update.DownloadUrl,
                Dest = packPath,
                Sha1 = update.Sha1,
                Size = update.Size,
            },
        }, "下载整合包更新", ct).ConfigureAwait(false);

        progress?.Report("安装整合包内容…");
        var result = await ModPackInstaller.InstallAsync(store, instance, packPath, ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            AppServices.Log($"Modrinth 整合包更新未完全成功（{instance.Name}）：{result.Error}");
            var error = string.IsNullOrWhiteSpace(result.Error)
                ? "整合包更新没有完成。"
                : "整合包更新没有完成：" + result.Error;
            return new ModPackInstallResult { Success = result.Success, Failed = result.Failed, Error = error };
        }

        // 安装成功后才写回新的版本记录：失败 / 取消时保持旧记录，下次还能继续提示更新。
        instance.ModpackVersionId = update.LatestVersionId;
        instance.ModpackVersionName = update.LatestVersionName;
        store.Save();
        AppServices.Log($"Modrinth 整合包已更新：{instance.ModpackProjectId} / {update.LatestVersionId}"
                        + $"（{update.LatestVersionName}）→「{instance.Name}」");
        progress?.Report(LeftoverModsNote);
        return new ModPackInstallResult { Success = result.Success, Failed = result.Failed };
    }

    /// <summary>CurseForge：按最新文件 ID 走现有安装器的公开入口重新安装整合包。</summary>
    private static async Task<ModPackInstallResult> ApplyCurseForgeAsync(
        Store store,
        Instance instance,
        ModpackUpdateInfo update,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(update.LatestVersionId))
        {
            return Failure("这个更新没有可用的文件 ID，请到 CurseForge 网页手动更新。");
        }
        // 作者禁止第三方分发时检测结果里没有下载地址：直接给出「去网页手动更新」的提示。
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            return Failure(string.IsNullOrWhiteSpace(update.Message)
                ? "这个更新没有可用的下载地址，请到 CurseForge 网页手动更新。"
                : update.Message);
        }

        progress?.Report("正在重新下载 CurseForge 整合包…");
        var ok = await AppServices.CurseForge.InstallAsync(
            instance.ModpackProjectId,
            "modpack",
            PageUi.InstanceDir(store, instance),
            instance.Version,
            instance.Loader,
            update.LatestVersionId,
            text => { progress?.Report(text); },
            ct).ConfigureAwait(false);

        if (!ok)
        {
            return Failure("CurseForge 整合包更新失败：请检查网络、API Key，或作者是否禁止第三方下载。");
        }

        // 安装器内部已经写过一次来源（项目 ID / 文件 ID / 文件名）；这里按检测结果补齐，保持一致。
        instance.ModpackVersionId = update.LatestVersionId;
        instance.ModpackVersionName = update.LatestVersionName;
        store.Save();
        AppServices.Log($"CurseForge 整合包已更新：{instance.ModpackProjectId} / {update.LatestVersionId}"
                        + $"（{update.LatestVersionName}）→「{instance.Name}」");
        progress?.Report(LeftoverModsNote);
        // CurseForge 安装器只返回 bool，拿不到成功 / 失败文件数，成功时按 1 个整合包计。
        return new ModPackInstallResult { Success = 1 };
    }

    /* ==================== 解析与判定辅助 ==================== */

    /// <summary>
    /// 把一个 Modrinth version JSON 解析成 <see cref="ResourceVersion"/>（字段名与线上 JSON 一致，
    /// 见 https://docs.modrinth.com/api/operations/getprojectversions/）。
    /// files[] 里只认 .mrpack：优先 primary==true，没有时退回第一个 .mrpack。
    /// </summary>
    private static ResourceVersion? ParseModrinthVersion(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var id = GetString(element, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;

        var versionType = GetString(element, "version_type");
        var version = new ResourceVersion
        {
            Source = "modrinth",
            VersionId = id,
            Name = GetString(element, "name"),
            VersionNumber = GetString(element, "version_number"),
            VersionType = string.IsNullOrWhiteSpace(versionType) ? "release" : versionType,
            DatePublished = GetString(element, "date_published"),
        };

        if (element.TryGetProperty("game_versions", out var gameVersions)
            && gameVersions.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in gameVersions.EnumerateArray())
            {
                if (item.GetString() is { Length: > 0 } value) version.GameVersions.Add(value);
            }
        }
        if (element.TryGetProperty("loaders", out var loaders) && loaders.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in loaders.EnumerateArray())
            {
                if (item.GetString() is { Length: > 0 } value) version.Loaders.Add(value);
            }
        }

        if (element.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            JsonElement? fallback = null;
            JsonElement? primary = null;
            foreach (var file in files.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object) continue;
                if (!GetString(file, "filename").EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)) continue;
                if (fallback is null) fallback = file;
                if (primary is null
                    && file.TryGetProperty("primary", out var isPrimary)
                    && isPrimary.ValueKind == JsonValueKind.True)
                {
                    primary = file;
                }
            }

            if ((primary ?? fallback) is { } chosen)
            {
                version.DownloadUrl = GetString(chosen, "url");
                version.FileName = GetString(chosen, "filename");
                if (chosen.TryGetProperty("size", out var size) && size.TryGetInt64(out var length))
                {
                    version.FileSize = length;
                }
                if (chosen.TryGetProperty("hashes", out var hashes)
                    && hashes.ValueKind == JsonValueKind.Object
                    && hashes.TryGetProperty("sha1", out var sha1)
                    && sha1.ValueKind == JsonValueKind.String)
                {
                    version.Sha1 = sha1.GetString();
                }
            }
        }

        return version;
    }

    /// <summary>游戏版本匹配：版本没有写 game_versions（元数据缺失）时按放行处理。</summary>
    private static bool MatchesGameVersion(ResourceVersion version, string? gameVersion)
    {
        var target = (gameVersion ?? "").Trim();
        if (target.Length == 0 || version.GameVersions.Count == 0) return true;
        return version.GameVersions.Any(value =>
            string.Equals(value.Trim(), target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 加载器兼容：fabric→fabric；quilt→quilt 或 fabric；forge→forge；neoforge→neoforge；
    /// 原版 / OptiFine / integrated / 未知加载器不过滤（只看游戏版本）。
    /// </summary>
    private static bool MatchesLoader(ResourceVersion version, string? loader)
    {
        var wanted = CompatibleLoaders(loader);
        if (wanted.Length == 0 || version.Loaders.Count == 0) return true;
        return version.Loaders.Any(value => wanted.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase));
    }

    private static string[] CompatibleLoaders(string? loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "fabric" => new[] { "fabric" },
        "quilt" => new[] { "quilt", "fabric" },
        "forge" => new[] { "forge" },
        "neoforge" => new[] { "neoforge" },
        _ => Array.Empty<string>(),
    };

    /// <summary>ISO 8601 时间（Modrinth date_published）转成本地可比较的时间；解析失败返回 null。</summary>
    private static DateTimeOffset? ParseDate(string? text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <summary>版本 ID 比较：任一为空都视为「不同 / 无法判断」，交给后续逻辑按「有更新」提示。</summary>
    private static bool SameVersion(string? left, string? right)
        => !string.IsNullOrWhiteSpace(left)
           && !string.IsNullOrWhiteSpace(right)
           && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>版本显示名：优先版本号，其次名称，最后文件名。</summary>
    private static string DisplayVersionName(ResourceVersion version)
        => !string.IsNullOrWhiteSpace(version.VersionNumber) ? version.VersionNumber
            : !string.IsNullOrWhiteSpace(version.Name) ? version.Name
            : version.FileName;

    private static string? Sha1OrNull(ResourceVersion version)
        => string.IsNullOrWhiteSpace(version.Sha1) ? null : version.Sha1;

    /// <summary>文件大小 0 表示未知，转换成 null 交给下载器跳过大小校验。</summary>
    private static long? SizeOrNull(long size) => size > 0 ? size : null;

    /// <summary>来源显示名；空 / 未知来源返回空串。</summary>
    private static string SourceLabelOf(Instance instance) => (instance.ModpackSource ?? "").Trim().ToLowerInvariant() switch
    {
        "modrinth" => "Modrinth",
        "curseforge" => "CurseForge",
        _ => "",
    };

    /// <summary>构造检测结果；Latest* 默认为空，表示没有可用的新版本信息。</summary>
    private static ModpackUpdateInfo Info(
        Instance instance,
        bool canCheck,
        bool available,
        string message,
        string latestVersionId = "",
        string latestVersionName = "",
        string? downloadUrl = null,
        string? sha1 = null,
        long? size = null)
        => new(
            CanCheck: canCheck,
            Available: available,
            SourceLabel: SourceLabelOf(instance),
            CurrentVersionName: instance.ModpackVersionName,
            LatestVersionId: latestVersionId,
            LatestVersionName: latestVersionName,
            DownloadUrl: downloadUrl,
            Sha1: sha1,
            Size: size,
            Message: message);

    private static ModPackInstallResult Failure(string message)
        => new() { Failed = 1, Error = message };

    private static string GetString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
