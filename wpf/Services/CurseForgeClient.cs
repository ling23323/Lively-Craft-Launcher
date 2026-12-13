using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>CurseForge 的一个文件（版本）。</summary>
public sealed class CurseForgeFile
{
    public long Id { get; init; }
    public string DisplayName { get; init; } = "";
    public string FileName { get; init; } = "";
    public string DownloadUrl { get; init; } = "";
    public string? Sha1 { get; init; }
    public long FileLength { get; init; }
    /// <summary>发布时间（Unix 毫秒）。</summary>
    public long FileDate { get; init; }
    public string ReleaseType { get; init; } = "release";
    public List<string> GameVersions { get; init; } = new();
    public List<long> RequiredProjectIds { get; init; } = new();

    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? FileName : DisplayName;
}

/// <summary>CurseForge 的一个分类（资源页「类型」下拉按来源切换时使用）。</summary>
/// <param name="Id">官方 categories 接口里的分类 id，搜索时作为 categoryId 过滤。</param>
/// <param name="Name">分类名称（官方返回的英文名，例如 Technology / Magic）。</param>
/// <param name="ClassId">所属 class（6 = 模组、12 = 资源包、6552 = 光影、6945 = 数据包…）。</param>
public sealed record CurseForgeCategory(int Id, string Name, int ClassId);

/// <summary>
/// CurseForge 官方 v1 API 客户端：搜索、文件列表、依赖查询、单文件安装与整合包安装。
/// 需要用户在设置里配置 API Key（https://console.curseforge.com/ 申请）。
/// </summary>
public sealed class CurseForgeClient
{
    public const string Api = "https://api.curseforge.com/v1";
    private const int MinecraftGameId = 432;
    private static string UserAgent => Downloader.UserAgent;

    /// <summary>文件列表每页条数与单次查询的条数上限（只翻到前 500 个文件，避免一次拉太多）。</summary>
    private const int FilePageSize = 50;
    private const int MaxFiles = 500;

    /// <summary>分类接口结果缓存：按资源类型（kind）缓存在进程内，切换来源 / 重开资源页无需重复请求。</summary>
    private static readonly Dictionary<string, IReadOnlyList<CurseForgeCategory>> CategoryCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CategoryCacheLock = new();

    /// <summary>429 / 503 重试的最长等待时间。</summary>
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private static readonly HttpClient Http = CreateClient();

    private static readonly Dictionary<string, int> ClassIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mod"] = 6,
        ["modpack"] = 4471,
        ["resourcepack"] = 12,
        ["shader"] = 6552,
        ["datapack"] = 6945,
    };

    private static readonly Dictionary<string, string> DirMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mod"] = "mods",
        ["modpack"] = "modpacks",
        ["resourcepack"] = "resourcepacks",
        ["shader"] = "shaderpacks",
        ["datapack"] = "datapacks",
    };

    private static readonly HashSet<string> LoaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "fabric", "forge", "neoforge", "quilt",
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    private static string ApiKey
    {
        get
        {
            try
            {
                return AppServices.Store.Settings.CurseForgeApiKey?.Trim() ?? "";
            }
            catch
            {
                return "";
            }
        }
    }

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>把版本的加载器名映射为 CurseForge 的 modLoaderType（拿不到时返回 0）。</summary>
    public static int LoaderType(string? loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "forge" => 1,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => 0,
    };

    private static int? ClassIdFor(string kind)
        => ClassIds.TryGetValue(kind ?? "", out var id) ? id : null;

    /* ---------------- 搜索 ---------------- */

    public async Task<List<ModrinthProject>> SearchAsync(
        string kind,
        string query,
        int limit,
        string? gameVersion,
        string? loader,
        int? categoryId = null,
        CancellationToken ct = default)
    {
        var result = new List<ModrinthProject>();
        var classId = ClassIdFor(kind)
                      ?? throw new InvalidOperationException("CurseForge 不支持该资源类型。");

        var parameters = new List<string>
        {
            $"gameId={MinecraftGameId}",
            $"classId={classId}",
            $"searchFilter={Uri.EscapeDataString(query ?? "")}",
            "sortField=2",
            "sortOrder=desc",
            $"pageSize={Math.Clamp(limit, 1, 50)}",
            "index=0",
        };
        if (!string.IsNullOrWhiteSpace(gameVersion)) parameters.Add("gameVersion=" + Uri.EscapeDataString(gameVersion.Trim()));
        var loaderType = LoaderType(loader);
        if (loaderType > 0) parameters.Add("modLoaderType=" + loaderType);
        // 可选分类过滤（来源 = CurseForge 时传所选分类 id）；为 null 时保持旧行为：只按 classId + 关键词搜索。
        if (categoryId is > 0) parameters.Add("categoryId=" + categoryId.Value);

        using var doc = await SendAsync(HttpMethod.Get, $"{Api}/mods/search?{string.Join('&', parameters)}", null, ct)
            .ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return result;

        foreach (var item in data.EnumerateArray())
        {
            var project = ParseProject(item, kind);
            if (project is not null) result.Add(project);
        }
        return result;
    }

    private static ModrinthProject? ParseProject(JsonElement element, string kind)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var id = GetLong(element, "id");
        var name = GetString(element, "name");
        if (id <= 0 || string.IsNullOrWhiteSpace(name)) return null;

        var project = new ModrinthProject
        {
            Source = "curseforge",
            ProjectType = kind,
            Id = id.ToString(),
            Slug = GetString(element, "slug"),
            Title = name,
            Description = GetString(element, "summary"),
        };

        if (element.TryGetProperty("logo", out var logo) && logo.ValueKind == JsonValueKind.Object)
        {
            var icon = GetString(logo, "thumbnailUrl");
            if (string.IsNullOrWhiteSpace(icon)) icon = GetString(logo, "url");
            project.IconUrl = string.IsNullOrWhiteSpace(icon) ? null : icon;
        }

        var downloads = GetLong(element, "downloadCount");
        if (downloads > 0) project.Downloads = downloads;

        var modified = GetLong(element, "dateModified");
        if (modified > 0)
        {
            project.UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(modified).ToString("o");
        }

        if (element.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array)
        {
            foreach (var category in categories.EnumerateArray())
            {
                var categoryName = GetString(category, "name");
                if (string.IsNullOrWhiteSpace(categoryName)) continue;
                project.Categories.Add(categoryName);
                if (LoaderNames.Contains(categoryName)) project.Loaders.Add(categoryName.ToLowerInvariant());
            }
        }

        if (element.TryGetProperty("latestFilesIndexes", out var indexes) && indexes.ValueKind == JsonValueKind.Array)
        {
            foreach (var index in indexes.EnumerateArray())
            {
                var version = GetString(index, "gameVersion");
                if (!string.IsNullOrWhiteSpace(version) && !project.GameVersions.Contains(version)) project.GameVersions.Add(version);
                var modLoader = (int)GetLong(index, "modLoader");
                var loaderName = LoaderNameOf(modLoader);
                if (loaderName is not null && !project.Loaders.Contains(loaderName)) project.Loaders.Add(loaderName);
            }
        }

        return project;
    }

    private static string? LoaderNameOf(int modLoader) => modLoader switch
    {
        1 => "forge",
        4 => "fabric",
        5 => "quilt",
        6 => "neoforge",
        _ => null,
    };

    /* ---------------- 分类 ---------------- */

    /// <summary>
    /// 获取指定资源类型对应的 CurseForge 官方分类（资源页「类型」下拉按来源切换时使用）。
    /// 复用 classId 映射与统一请求头（API Key / UA）；结果按 kind 缓存在进程内。
    /// 请求失败 / 未配置 API Key 时只记录中文日志并返回空列表，不把异常抛给 UI。
    /// </summary>
    public async Task<IReadOnlyList<CurseForgeCategory>> GetCategoriesAsync(string kind, CancellationToken ct = default)
    {
        var classId = ClassIdFor(kind);
        if (classId is null)
        {
            AppServices.Log($"获取 CurseForge 分类失败：不支持的资源类型（{kind}）。");
            return Array.Empty<CurseForgeCategory>();
        }

        var cacheKey = kind ?? "";
        lock (CategoryCacheLock)
        {
            if (CategoryCache.TryGetValue(cacheKey, out var cached)) return cached;
        }

        // 没配置 API Key 时接口必然鉴权失败：直接返回空列表，由资源页的来源提示引导用户填写 Key。
        if (!HasApiKey) return Array.Empty<CurseForgeCategory>();

        try
        {
            var url = $"{Api}/categories?gameId={MinecraftGameId}&classId={classId.Value}";
            using var doc = await SendAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);

            var result = new List<CurseForgeCategory>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var id = (int)GetLong(item, "id");
                    var name = GetString(item, "name");
                    if (id <= 0 || string.IsNullOrWhiteSpace(name)) continue;
                    // class 本身（例如「Mods」）只是分组，不作为可选分类项。
                    if (id == classId.Value) continue;
                    var itemClassId = (int)GetLong(item, "classId");
                    result.Add(new CurseForgeCategory(id, name, itemClassId > 0 ? itemClassId : classId.Value));
                }
            }

            lock (CategoryCacheLock) CategoryCache[cacheKey] = result;
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppServices.Log("获取 CurseForge 分类失败：" + ex.Message);
            return Array.Empty<CurseForgeCategory>();
        }
    }

    /* ---------------- 文件 / 版本 ---------------- */

    public async Task<List<CurseForgeFile>> GetFilesAsync(
        string projectId,
        string kind,
        string? gameVersion,
        string? loader,
        CancellationToken ct = default)
    {
        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameVersion)) filters.Add("gameVersion=" + Uri.EscapeDataString(gameVersion.Trim()));
        var loaderType = LoaderType(loader);
        if (loaderType > 0) filters.Add("modLoaderType=" + loaderType);

        // CurseForge 文件列表按 index 分页：只取第一页会看不到 50 个新版之外的旧文件。
        var result = new List<CurseForgeFile>();
        long? totalCount = null;
        for (var index = 0; index < MaxFiles; index += FilePageSize)
        {
            if (totalCount is not null && index >= totalCount.Value) break;

            var parameters = new List<string> { $"pageSize={FilePageSize}", $"index={index}" };
            parameters.AddRange(filters);
            var url = $"{Api}/mods/{Uri.EscapeDataString(projectId)}/files?{string.Join('&', parameters)}";
            using var doc = await SendAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("pagination", out var pagination)
                && pagination.ValueKind == JsonValueKind.Object)
            {
                var total = GetLong(pagination, "totalCount");
                if (total > 0) totalCount = total;
            }
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) break;

            var pageCount = 0;
            foreach (var item in data.EnumerateArray())
            {
                pageCount++;
                var file = ParseFile(item);
                if (file is not null) result.Add(file);
            }

            // 本页不足一页说明已经到末尾；达到上限也不再继续翻页。
            if (pageCount < FilePageSize || result.Count >= MaxFiles) break;
        }
        return result;
    }

    private static CurseForgeFile? ParseFile(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var id = GetLong(element, "id");
        var fileName = GetString(element, "fileName");
        if (id <= 0 || string.IsNullOrWhiteSpace(fileName)) return null;

        var file = new CurseForgeFile
        {
            Id = id,
            DisplayName = GetString(element, "displayName"),
            FileName = fileName,
            FileLength = GetLong(element, "fileLength"),
            FileDate = GetLong(element, "fileDate"),
            Sha1 = ReadSha1(element),
            ReleaseType = GetLong(element, "releaseType") switch
            {
                1 => "release",
                2 => "beta",
                _ => "alpha",
            },
        };

        // 没有 downloadUrl 表示作者已禁止第三方分发：不做任何地址猜测，
        // 留空由调用方跳过并提示用户到 CurseForge 网页手动下载（遵守作者的授权选择）。
        var downloadUrl = GetString(element, "downloadUrl");

        if (element.TryGetProperty("gameVersions", out var versions) && versions.ValueKind == JsonValueKind.Array)
        {
            foreach (var version in versions.EnumerateArray())
            {
                if (version.GetString() is { Length: > 0 } value) file.GameVersions.Add(value);
            }
        }

        if (element.TryGetProperty("dependencies", out var dependencies) && dependencies.ValueKind == JsonValueKind.Array)
        {
            foreach (var dependency in dependencies.EnumerateArray())
            {
                var relation = (int)GetLong(dependency, "relationType");
                var modId = GetLong(dependency, "modId");
                if (relation == 3 && modId > 0 && !file.RequiredProjectIds.Contains(modId)) file.RequiredProjectIds.Add(modId);
            }
        }

        return new CurseForgeFile
        {
            Id = file.Id,
            DisplayName = file.DisplayName,
            FileName = file.FileName,
            FileLength = file.FileLength,
            FileDate = file.FileDate,
            Sha1 = file.Sha1,
            ReleaseType = file.ReleaseType,
            GameVersions = file.GameVersions,
            RequiredProjectIds = file.RequiredProjectIds,
            DownloadUrl = downloadUrl,
        };
    }

    private static string? ReadSha1(JsonElement element)
    {
        if (!element.TryGetProperty("hashes", out var hashes) || hashes.ValueKind != JsonValueKind.Array) return null;
        foreach (var hash in hashes.EnumerateArray())
        {
            // CurseForge hash algo: 1 = sha1, 2 = md5
            if (GetLong(hash, "algo") == 1)
            {
                var value = GetString(hash, "value");
                if (!string.IsNullOrWhiteSpace(value)) return value.ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>挑选最合适的文件：优先正式版、可下载、并且（整合包）是 zip。</summary>
    public static CurseForgeFile? PickBestFile(IReadOnlyList<CurseForgeFile> files, string kind)
    {
        if (files.Count == 0) return null;
        IEnumerable<CurseForgeFile> candidates = files;
        if (kind == "modpack")
        {
            var zips = files.Where(file => file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
            if (zips.Count > 0) candidates = zips;
        }
        var list = candidates.ToList();
        return list.FirstOrDefault(file => file.ReleaseType == "release" && !string.IsNullOrWhiteSpace(file.DownloadUrl))
               ?? list.FirstOrDefault(file => !string.IsNullOrWhiteSpace(file.DownloadUrl))
               ?? list[0];
    }

    /* ---------------- 项目详情 / 版本列表 ---------------- */

    /// <summary>获取 CurseForge 项目详情（资源详情窗口用）。</summary>
    public async Task<ModrinthProject?> GetProjectAsync(
        string projectId,
        string kind,
        CancellationToken ct = default)
    {
        try
        {
            using var doc = await SendAsync(HttpMethod.Get, $"{Api}/mods/{Uri.EscapeDataString(projectId)}", null, ct)
                .ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            return ParseProject(data, kind);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"获取 CurseForge 项目详情失败（{projectId}）：{ex.Message}");
            return null;
        }
    }

    /// <summary>获取 CurseForge 项目的可用文件（版本），用于详情窗口的版本选择。</summary>
    public async Task<List<ResourceVersion>> GetVersionsAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        CancellationToken ct = default)
    {
        var files = await GetFilesAsync(projectId, "mod", gameVersion, loader, ct).ConfigureAwait(false);
        var result = new List<ResourceVersion>(files.Count);
        foreach (var file in files) result.Add(MapFile(file));
        return result;
    }

    /// <summary>把 CurseForge 文件映射为统一的版本模型。</summary>
    public static ResourceVersion MapFile(CurseForgeFile file)
    {
        var version = new ResourceVersion
        {
            Source = "curseforge",
            VersionId = file.Id.ToString(),
            Name = string.IsNullOrWhiteSpace(file.DisplayName) ? file.FileName : file.DisplayName,
            VersionNumber = string.IsNullOrWhiteSpace(file.DisplayName) ? file.FileName : file.DisplayName,
            FileName = file.FileName,
            DownloadUrl = file.DownloadUrl,
            FileSize = file.FileLength > 0 ? file.FileLength : null,
            Sha1 = file.Sha1,
            VersionType = file.ReleaseType,
            DatePublished = file.FileDate > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(file.FileDate).ToString("o")
                : "",
        };
        foreach (var gameVersion in file.GameVersions)
        {
            if (string.IsNullOrWhiteSpace(gameVersion)) continue;
            if (LoaderNames.Contains(gameVersion)) version.Loaders.Add(gameVersion.ToLowerInvariant());
            else if (!version.GameVersions.Contains(gameVersion)) version.GameVersions.Add(gameVersion);
        }
        foreach (var projectId in file.RequiredProjectIds)
        {
            version.Dependencies.Add(new ResourceDependency
            {
                Source = "curseforge",
                ProjectId = projectId.ToString(),
                Required = true,
            });
        }
        return version;
    }

    /// <summary>批量把 CurseForge 文件映射为统一的版本模型。</summary>
    public static List<ResourceVersion> MapFiles(IReadOnlyList<CurseForgeFile> files)
    {
        var result = new List<ResourceVersion>(files.Count);
        foreach (var file in files) result.Add(MapFile(file));
        return result;
    }

    /// <summary>批量解析 CurseForge 项目名称（详情窗口显示依赖名称用）。</summary>
    public Task<Dictionary<long, string>> ResolveProjectNamesAsync(
        IReadOnlyList<long> projectIds,
        CancellationToken ct = default)
        => GetProjectNamesAsync(projectIds, ct);

    /// <summary>安装详情窗口里选中的指定文件版本。</summary>
    public Task<bool> InstallVersionAsync(
        string projectId,
        string kind,
        string instanceDir,
        ResourceVersion version,
        string gameVersion,
        string? loader,
        CancellationToken ct = default)
        => InstallAsync(projectId, kind, instanceDir, gameVersion, loader, version.VersionId, null, ct);

    /* ---------------- 依赖 ---------------- */

    public async Task<List<ModrinthDependency>> GetRequiredDependenciesAsync(
        string projectId,
        string gameVersion,
        string? loader,
        CancellationToken ct = default)
    {
        var result = new List<ModrinthDependency>();
        try
        {
            var files = await GetFilesAsync(projectId, "mod", gameVersion, loader, ct).ConfigureAwait(false);
            var file = PickBestFile(files, "mod");
            if (file is null || file.RequiredProjectIds.Count == 0) return result;

            var names = await GetProjectNamesAsync(file.RequiredProjectIds, ct).ConfigureAwait(false);
            foreach (var id in file.RequiredProjectIds)
            {
                result.Add(new ModrinthDependency
                {
                    Source = "curseforge",
                    ProjectId = id.ToString(),
                    Name = names.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name)
                        ? name
                        : $"CurseForge 项目 {id}",
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log("查询 CurseForge 前置依赖失败：" + ex.Message);
        }
        return result;
    }

    /// <summary>
    /// 把「依赖项目」解析成版本可用的最佳文件：优先正式版，其次测试版 / 预览版；
    /// 没有兼容文件时返回不兼容 / 缺失原因（供递归安装结果汇总）。
    /// </summary>
    public async Task<DependencyResolution> ResolveDependencyFileAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return new DependencyResolution(null, DependencyResolutionStatus.Missing, "依赖项目 ID 为空");
        if (!HasApiKey)
        {
            return new DependencyResolution(
                null,
                DependencyResolutionStatus.Error,
                "未配置 CurseForge API Key，无法自动安装 CurseForge 前置");
        }

        try
        {
            // 先用服务端过滤（gameVersion + modLoaderType）直接拿兼容文件，通常一次请求就够；
            // 过滤后为空时再取全部文件，区分「项目没有文件」和「有文件但与本版本不兼容」。
            var targetLoader = ModDependencyInstaller.NormalizeLoader(loader);
            var filtered = await GetFilesAsync(projectId, "mod", gameVersion, targetLoader, ct)
                .ConfigureAwait(false);
            if (filtered.Count > 0)
            {
                return ModDependencyInstaller.PickCompatibleVersion(
                    MapFiles(filtered), gameVersion, targetLoader, null);
            }

            var all = await GetFilesAsync(projectId, "mod", null, null, ct).ConfigureAwait(false);
            if (all.Count == 0)
            {
                return new DependencyResolution(
                    null,
                    DependencyResolutionStatus.Missing,
                    "CurseForge 上没有可用文件（项目可能已下架）");
            }
            return ModDependencyInstaller.PickCompatibleVersion(MapFiles(all), gameVersion, targetLoader, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DependencyResolution(
                null,
                DependencyResolutionStatus.Error,
                "查询 CurseForge 文件失败：" + ex.Message);
        }
    }

    private async Task<Dictionary<long, string>> GetProjectNamesAsync(
        IReadOnlyList<long> projectIds,
        CancellationToken ct)
    {
        var result = new Dictionary<long, string>();
        foreach (var chunk in projectIds.Distinct().Chunk(100))
        {
            var body = JsonSerializer.Serialize(new { modIds = chunk });
            using var doc = await SendAsync(HttpMethod.Post, $"{Api}/mods", body, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in data.EnumerateArray())
            {
                var id = GetLong(item, "id");
                var name = GetString(item, "name");
                if (id > 0 && !string.IsNullOrWhiteSpace(name)) result[id] = name;
            }
        }
        return result;
    }

    /* ---------------- 安装 ---------------- */

    public async Task<bool> InstallAsync(
        string projectId,
        string kind,
        string instanceDir,
        string gameVersion,
        string? loader,
        string? versionId = null,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(instanceDir)) return false;
            if (!HasApiKey) throw new InvalidOperationException(
                "未配置 CurseForge API Key。请在「设置 → 下载 → CurseForge API Key」中填写后重试。");

            if (string.Equals(kind, "modpack", StringComparison.OrdinalIgnoreCase))
            {
                return await InstallModpackAsync(projectId, instanceDir, gameVersion, progress, ct, versionId).ConfigureAwait(false);
            }

            progress?.Invoke("获取 CurseForge 文件列表…");
            var files = await GetFilesAsync(projectId, kind, gameVersion, loader, ct).ConfigureAwait(false);
            CurseForgeFile? file;
            if (!string.IsNullOrWhiteSpace(versionId) && long.TryParse(versionId, out var wantedId))
            {
                file = files.FirstOrDefault(candidate => candidate.Id == wantedId)
                       ?? (await GetFilesByIdAsync(new[] { wantedId }, ct).ConfigureAwait(false)).GetValueOrDefault(wantedId);
            }
            else
            {
                file = PickBestFile(files, kind);
            }

            if (file is null)
            {
                AppServices.Log($"CurseForge 安装失败：{projectId} 没有与 {gameVersion}/{loader} 兼容的文件。");
                progress?.Invoke("没有找到兼容版本。");
                return false;
            }

            var targetDir = Path.Combine(instanceDir, DirMap.TryGetValue(kind, out var dir) ? dir : "mods");
            progress?.Invoke($"下载 {file.FileName}…");
            var ok = await DownloadFileAsync(file, targetDir, ct).ConfigureAwait(false);
            if (ok) AppServices.Log($"CurseForge 安装完成：{file.FileName} → {targetDir}");
            return ok;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"CurseForge 安装失败（{projectId}）：{ex.Message}");
            progress?.Invoke(ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 直接按已解析好的文件信息下载安装（递归安装前置用）：不再重新拉文件列表，
    /// 避免每个前置都要多一次 CurseForge API 请求。
    /// </summary>
    public async Task<bool> InstallVersionFileAsync(
        string kind,
        string instanceDir,
        ResourceVersion version,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instanceDir) || string.IsNullOrWhiteSpace(version.DownloadUrl))
                return false;

            var file = new CurseForgeFile
            {
                Id = long.TryParse(version.VersionId, out var id) ? id : 0,
                DisplayName = version.Name,
                FileName = version.FileName,
                DownloadUrl = version.DownloadUrl,
                Sha1 = version.Sha1,
                FileLength = version.FileSize ?? 0,
                ReleaseType = version.VersionType,
            };
            var targetDir = Path.Combine(instanceDir, DirMap.TryGetValue(kind, out var dir) ? dir : "mods");
            var ok = await DownloadFileAsync(file, targetDir, ct).ConfigureAwait(false);
            if (ok) AppServices.Log($"CurseForge 前置安装完成：{file.FileName} → {targetDir}");
            return ok;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"CurseForge 文件安装失败（{version.FileName}）：{ex.Message}");
            return false;
        }
    }

    private static async Task<bool> DownloadFileAsync(CurseForgeFile file, string targetDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(file.DownloadUrl))
        {
            AppServices.Log($"CurseForge 文件 {file.FileName} 没有下载地址（作者已禁止第三方分发），请到 CurseForge 网页手动下载后放入 {targetDir}。");
            return false;
        }

        try
        {
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, SanitizeFileName(file.FileName));
            var downloader = new Downloader("official", 1);
            await downloader.RunAsync(new[]
            {
                new DownloadTask
                {
                    Url = file.DownloadUrl,
                    Dest = target,
                    Sha1 = file.Sha1,
                    Size = file.FileLength > 0 ? file.FileLength : null,
                },
            }, $"下载 {file.FileName}", ct).ConfigureAwait(false);
            return File.Exists(target);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"CurseForge 下载失败（{file.FileName}）：{ex.Message}");
            return false;
        }
    }

    private async Task<Dictionary<long, CurseForgeFile>> GetFilesByIdAsync(
        IReadOnlyList<long> fileIds,
        CancellationToken ct)
    {
        var result = new Dictionary<long, CurseForgeFile>();
        foreach (var chunk in fileIds.Distinct().Chunk(100))
        {
            var body = JsonSerializer.Serialize(new { fileIds = chunk });
            using var doc = await SendAsync(HttpMethod.Post, $"{Api}/mods/files", body, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in data.EnumerateArray())
            {
                var file = ParseFile(item);
                if (file is not null) result[file.Id] = file;
            }
        }
        return result;
    }

    private sealed class ModpackManifest
    {
        public List<(long ProjectId, long FileId)> Files { get; } = new();
        public string OverridesFolder { get; set; } = "overrides";
    }

    private async Task<bool> InstallModpackAsync(
        string projectId,
        string instanceDir,
        string gameVersion,
        Action<string>? progress,
        CancellationToken ct,
        string? fileId = null)
    {
        progress?.Invoke("获取 CurseForge 整合包文件…");
        CurseForgeFile? pack = null;
        if (!string.IsNullOrWhiteSpace(fileId) && long.TryParse(fileId, out var wantedId))
        {
            pack = (await GetFilesByIdAsync(new[] { wantedId }, ct).ConfigureAwait(false)).GetValueOrDefault(wantedId);
        }
        if (pack is null)
        {
            var files = await GetFilesAsync(projectId, "modpack", gameVersion, null, ct).ConfigureAwait(false);
            pack = PickBestFile(files, "modpack");
        }
        if (pack is null || string.IsNullOrWhiteSpace(pack.DownloadUrl))
        {
            AppServices.Log("CurseForge 整合包没有下载地址（作者已禁止第三方分发），请到 CurseForge 网页手动下载后导入。");
            progress?.Invoke("整合包没有下载地址（作者已禁止第三方分发），请到网页手动下载。");
            return false;
        }

        var cacheDir = Path.Combine(Paths.CacheDir, "curseforge");
        Directory.CreateDirectory(cacheDir);
        var packPath = Path.Combine(cacheDir, SanitizeFileName(pack.FileName));
        // 整合包内容文件是 Optional 下载（单个失败不中断整体），这里记录总数与失败数，
        // 避免「全部下载失败却仍提示安装完成」，用户看到的版本里其实一个模组都没有。
        var contentTotal = 0;
        var contentFailed = 0;
        var skippedNoUrl = 0;
        if (!File.Exists(packPath) || (pack.FileLength > 0 && new FileInfo(packPath).Length != pack.FileLength))
        {
            progress?.Invoke($"下载整合包 {pack.FileName}…");
            await new Downloader("official", 1).RunAsync(new[]
            {
                new DownloadTask
                {
                    Url = pack.DownloadUrl,
                    Dest = packPath,
                    Sha1 = pack.Sha1,
                    Size = pack.FileLength > 0 ? pack.FileLength : null,
                },
            }, "下载 CurseForge 整合包", ct).ConfigureAwait(false);
        }

        progress?.Invoke("解析整合包 manifest.json…");
        ModpackManifest manifest;
        using (var archive = ZipFile.OpenRead(packPath))
        {
            var manifestEntry = FindEntry(archive, "manifest.json");
            if (manifestEntry is null)
            {
                AppServices.Log("CurseForge 整合包缺少 manifest.json。");
                progress?.Invoke("不是有效的 CurseForge 整合包。");
                return false;
            }
            manifest = ReadManifest(manifestEntry);
            if (manifest.Files.Count == 0) AppServices.Log("CurseForge 整合包 manifest 里没有文件记录。");

            var detailed = await GetFilesByIdAsync(manifest.Files.Select(item => item.FileId).ToList(), ct).ConfigureAwait(false);
            var modsDir = Path.Combine(instanceDir, "mods");
            Directory.CreateDirectory(modsDir);

            var tasks = new List<DownloadTask>();
            foreach (var (projectFileProjectId, manifestFileId) in manifest.Files)
            {
                if (!detailed.TryGetValue(manifestFileId, out var file) || string.IsNullOrWhiteSpace(file.DownloadUrl))
                {
                    skippedNoUrl++;
                    AppServices.Log($"CurseForge 整合包文件 {manifestFileId}（项目 {projectFileProjectId}）无法自动下载（作者已禁止第三方分发），请到 CurseForge 网页手动下载。");
                    continue;
                }
                tasks.Add(new DownloadTask
                {
                    Url = file.DownloadUrl,
                    Dest = Path.Combine(modsDir, SanitizeFileName(file.FileName)),
                    Sha1 = file.Sha1,
                    Size = file.FileLength > 0 ? file.FileLength : null,
                    Optional = true,
                });
            }

            contentTotal = tasks.Count;
            if (tasks.Count > 0)
            {
                progress?.Invoke($"下载整合包内容（{tasks.Count} 个文件）…");
                var downloader = new Downloader("official", 4) { PercentRange = (0, 100) };
                await downloader.RunAsync(tasks, "下载整合包内容", ct).ConfigureAwait(false);
                contentFailed = tasks.Count(task => !File.Exists(task.Dest));
                if (contentFailed > 0)
                {
                    AppServices.Log($"CurseForge 整合包内容有 {contentFailed}/{tasks.Count} 个文件下载失败。");
                }
            }

            progress?.Invoke("解压整合包配置…");
            ExtractOverrides(archive, instanceDir, manifest.OverridesFolder);
        }

        try
        {
            var modsDir = Path.Combine(instanceDir, "mods");
            var count = Directory.Exists(modsDir)
                ? Directory.EnumerateFiles(modsDir, "*.jar").Count()
                : 0;
            var instance = AppServices.Store.Instances.FirstOrDefault(item =>
                string.Equals(BackupService.InstanceDir(AppServices.Store, item), instanceDir, StringComparison.OrdinalIgnoreCase));
            if (instance is not null)
            {
                instance.ModCount = count;
                AppServices.Store.Save();
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("更新整合包模组数量失败：" + ex.Message);
        }

        // 内容文件一个都没下载成功：直接判失败，不要给出「安装完成」的假象。
        if (contentTotal > 0 && contentFailed == contentTotal)
        {
            progress?.Invoke("整合包内容全部下载失败：请检查网络 / 代理后重试。");
            AppServices.Log($"CurseForge 整合包安装失败：{contentTotal} 个文件全部下载失败（项目 {projectId}）。");
            return false;
        }

        if (contentFailed > 0 || skippedNoUrl > 0)
        {
            progress?.Invoke($"CurseForge 整合包安装完成（{contentFailed} 个文件下载失败、{skippedNoUrl} 个需手动下载，详见日志）。");
        }
        else
        {
            progress?.Invoke("CurseForge 整合包安装完成。");
        }
        AppServices.Log($"CurseForge 整合包安装完成：项目 {projectId} → {instanceDir}");

        // 记录整合包来源（供「检查更新 / 一键更新」使用）：只有走完安装并返回成功才写入，
        // 失败 / 取消路径不写；找不到对应实例时只记日志，不影响安装结果。
        try
        {
            var instance = AppServices.Store.Instances.FirstOrDefault(item =>
                string.Equals(BackupService.InstanceDir(AppServices.Store, item), instanceDir, StringComparison.OrdinalIgnoreCase));
            if (instance is null)
            {
                AppServices.Log($"CurseForge 整合包安装完成，但没有找到版本目录对应的实例，未记录来源：{instanceDir}");
            }
            else
            {
                instance.ModpackSource = "curseforge";
                instance.ModpackProjectId = projectId;
                instance.ModpackVersionId = pack.Id.ToString(CultureInfo.InvariantCulture);
                instance.ModpackVersionName = pack.FileName;
                AppServices.Store.Save();
                AppServices.Log($"已记录 CurseForge 整合包来源：{projectId} / {pack.Id}（{pack.FileName}）→「{instance.Name}」");
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("记录 CurseForge 整合包来源失败：" + ex.Message);
        }
        return true;
    }

    /* ---------------- 本地整合包 zip 导入 ---------------- */

    /// <summary>
    /// 从本地 CurseForge 整合包 zip 安装到指定版本：读取包内 manifest.json 的 files[]，
    /// 批量查询文件信息后并发下载到版本目录的 mods/，最后解压 overrides/。
    /// 需要用户配置 CurseForge API Key；下载失败的条目计入 Failed，不向 UI 抛异常
    ///（取消与其他异常都会转成中文 Error 文案并写日志）。
    /// </summary>
    public async Task<ModPackInstallResult> InstallFromZipAsync(
        Store store,
        Instance instance,
        string zipPath,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var success = 0;
        var failed = 0;
        try
        {
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                return new ModPackInstallResult { Error = "找不到整合包文件。" };
            }
            if (!HasApiKey)
            {
                return new ModPackInstallResult { Error = "需要 CurseForge API Key：请到「设置 → 下载」填写后重试。" };
            }

            progress?.Invoke("读取整合包 manifest.json…");
            ZipArchive archive;
            try
            {
                archive = ZipFile.OpenRead(zipPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return new ModPackInstallResult { Error = "无法打开整合包，不是有效的 zip 文件：" + ex.Message };
            }

            using (archive)
            {
                var manifestEntry = FindEntry(archive, "manifest.json");
                if (manifestEntry is null)
                {
                    return new ModPackInstallResult { Error = "不是有效的 CurseForge 整合包：缺少 manifest.json。" };
                }

                ModpackManifest manifest;
                try
                {
                    manifest = ReadManifest(manifestEntry);
                }
                catch (JsonException ex)
                {
                    AppServices.Log($"CurseForge 整合包 manifest.json 解析失败（{zipPath}）：{ex.Message}");
                    return new ModPackInstallResult { Error = "manifest.json 解析失败：" + ex.Message };
                }

                if (manifest.Files.Count == 0)
                {
                    return new ModPackInstallResult { Error = "不是有效的 CurseForge 整合包：manifest.json 里没有文件。" };
                }

                // 落盘位置与 Modrinth 整合包安装保持一致：文件都放到版本目录的 mods/。
                var instanceDir = LivelyCraft.ViewModels.PageUi.InstanceDir(store, instance);
                Directory.CreateDirectory(instanceDir);
                var modsDir = Path.Combine(instanceDir, "mods");
                Directory.CreateDirectory(modsDir);

                progress?.Invoke($"获取整合包文件信息（{manifest.Files.Count} 个文件）…");
                var detailed = await GetFilesByIdAsync(
                    manifest.Files.Select(item => item.FileId).ToList(), ct).ConfigureAwait(false);

                var tasks = new List<DownloadTask>();
                var skippedNoUrl = 0;
                foreach (var (projectId, fileId) in manifest.Files)
                {
                    if (!detailed.TryGetValue(fileId, out var file) || string.IsNullOrWhiteSpace(file.DownloadUrl))
                    {
                        skippedNoUrl++;
                        AppServices.Log($"CurseForge 整合包文件 {fileId}（项目 {projectId}）无法自动下载（作者已禁止第三方分发），请到 CurseForge 网页手动下载。");
                        continue;
                    }
                    tasks.Add(new DownloadTask
                    {
                        Url = file.DownloadUrl,
                        Dest = Path.Combine(modsDir, SanitizeFileName(file.FileName)),
                        Sha1 = file.Sha1,
                        Size = file.FileLength > 0 ? file.FileLength : null,
                        Optional = true,
                    });
                }

                // 拿不到下载地址的条目也按失败统计：它们最终不会出现在版本里，不能报「全部成功」。
                failed = skippedNoUrl;
                if (tasks.Count > 0)
                {
                    progress?.Invoke($"下载整合包内容（{tasks.Count} 个文件）…");
                    var downloader = new Downloader("official", 4) { PercentRange = (0, 100) };
                    await downloader.RunAsync(tasks, "下载整合包内容", ct).ConfigureAwait(false);

                    var missing = tasks.Count(task => !File.Exists(task.Dest));
                    success = tasks.Count - missing;
                    failed += missing;
                    if (missing > 0)
                    {
                        AppServices.Log($"CurseForge 整合包内容有 {missing}/{tasks.Count} 个文件下载失败（{zipPath}）。");
                    }
                }

                progress?.Invoke("解压整合包覆盖文件…");
                ExtractOverrides(archive, instanceDir, manifest.OverridesFolder);

                // 复用现有计数口径：mods/ 下的 .jar 数量写回实例后保存配置。
                try
                {
                    var modsDirFinal = Path.Combine(instanceDir, "mods");
                    var count = Directory.Exists(modsDirFinal)
                        ? Directory.EnumerateFiles(modsDirFinal, "*.jar").Count()
                        : 0;
                    instance.ModCount = count;
                    store.Save();
                }
                catch (Exception ex)
                {
                    AppServices.Log("更新整合包模组数量失败：" + ex.Message);
                }

                // 有文件却一个都没落盘：明确报失败，避免界面给出「安装完成」的假象。
                if (success == 0)
                {
                    AppServices.Log($"CurseForge 整合包安装失败：{manifest.Files.Count} 个文件全部下载失败（{zipPath}）。");
                    return new ModPackInstallResult
                    {
                        Success = 0,
                        Failed = failed,
                        Error = "整合包内容全部下载失败：请检查网络 / 代理后重试。",
                    };
                }

                progress?.Invoke("完成。");
                AppServices.Log($"CurseForge 整合包导入完成：{Path.GetFileName(zipPath)} → {instanceDir}"
                                + $"（成功 {success}，失败 {failed}）");

                var error = failed == 0
                    ? ""
                    : $"{failed} 个整合包文件未能下载（可能是作者禁止第三方分发或网络问题），详见日志。";
                return new ModPackInstallResult { Success = success, Failed = failed, Error = error };
            }
        }
        catch (OperationCanceledException)
        {
            return new ModPackInstallResult { Success = success, Failed = failed, Error = "已取消。" };
        }
        catch (Exception ex)
        {
            AppServices.Log($"CurseForge 整合包导入失败（{zipPath}）：{ex.Message}");
            return new ModPackInstallResult { Success = success, Failed = failed, Error = "整合包安装失败：" + ex.Message };
        }
    }

    private static ModpackManifest ReadManifest(ZipArchiveEntry entry)
    {
        var manifest = new ModpackManifest();
        using var stream = entry.Open();
        using var doc = JsonDocument.Parse(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return manifest;

        var overrides = GetString(doc.RootElement, "overrides");
        if (!string.IsNullOrWhiteSpace(overrides)) manifest.OverridesFolder = overrides.Trim('/');

        if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return manifest;
        foreach (var item in files.EnumerateArray())
        {
            var fileId = GetLong(item, "fileID");
            var projectId = GetLong(item, "projectID");
            if (fileId <= 0) continue;
            manifest.Files.Add((projectId, fileId));
        }
        return manifest;
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive archive, string fileName)
    {
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }
        return null;
    }

    private static void ExtractOverrides(ZipArchive archive, string instanceDir, string overridesFolder)
    {
        if (string.IsNullOrWhiteSpace(overridesFolder)) return;
        var prefix = overridesFolder.Trim('/') + "/";
        var root = Path.GetFullPath(instanceDir);
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var relative = name[prefix.Length..];
            if (relative.Length == 0 || relative.EndsWith('/')) continue;
            var target = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                entry.ExtractToFile(target, overwrite: true);
                count++;
            }
            catch (Exception ex)
            {
                AppServices.Log($"整合包覆盖文件 {relative} 解压失败：{ex.Message}");
            }
        }
        AppServices.Log($"CurseForge 整合包覆盖文件解压完成：{count} 个。");
    }

    /* ---------------- HTTP ---------------- */

    private static async Task<JsonDocument> SendAsync(
        HttpMethod method,
        string url,
        string? jsonBody,
        CancellationToken ct)
    {
        var key = ApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException(
                "未配置 CurseForge API Key。请在「设置 → 下载 → CurseForge API Key」中填写。");
        }

        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(method, url);
            request.Headers.TryAddWithoutValidation("x-api-key", key);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            if (jsonBody is not null)
            {
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            }

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                return JsonDocument.Parse(bytes);
            }

            // 把 API 返回的错误原因带进中文提示，避免只看到 HTTP 状态码。
            var detail = await ReadApiErrorAsync(response, ct).ConfigureAwait(false);
            var statusText = string.IsNullOrWhiteSpace(detail) ? $"HTTP {status}" : $"HTTP {status}：{detail}";

            // 429 限流、503 维护：按 Retry-After 或短退避再试 2 次。
            if ((status is 429 or 503) && attempt < 2)
            {
                var delay = RetryDelay(response, attempt);
                AppServices.Log($"CurseForge API 暂时不可用（{statusText}），{delay.TotalSeconds:0.#} 秒后重试（{attempt + 1}/2）…");
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }

            if (status is 401 or 403)
            {
                throw new InvalidOperationException(
                    $"CurseForge API Key 无效或没有权限（{statusText}），请在「设置 → 下载」中检查 Key。");
            }
            if (status == 404)
            {
                throw new InvalidOperationException($"CurseForge 没有找到该资源（{statusText}）。");
            }
            throw new HttpRequestException($"CurseForge API 请求失败（{statusText}）。");
        }
    }

    /// <summary>读取 API 错误响应体里的 error / errorMessage，读不到时返回空串。</summary>
    private static async Task<string> ReadApiErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return "";

            var detail = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var message = GetString(doc.RootElement, "errorMessage");
                    detail = string.IsNullOrWhiteSpace(message) ? GetString(doc.RootElement, "error") : message;
                }
            }
            catch (JsonException)
            {
                // 不是 JSON（例如代理返回的 HTML）：退化为原始文本
                detail = body;
            }

            detail = detail.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return detail.Length > 200 ? detail[..200] + "…" : detail;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>429 / 503 的等待时间：优先 Retry-After，缺省按次数短退避，最长 30 秒。</summary>
    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
        if (retryAfter is null && response.Headers.RetryAfter?.Date is { } date)
        {
            retryAfter = date - DateTimeOffset.UtcNow;
        }
        var delay = retryAfter ?? TimeSpan.FromMilliseconds(600 * (attempt + 1));
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        return delay > MaxRetryDelay ? MaxRetryDelay : delay;
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name)) return "download.bin";
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        return name;
    }

    private static string GetString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static long GetLong(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out number)) return number;
        return 0;
    }
}
