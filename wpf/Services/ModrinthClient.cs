using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>Modrinth 搜索结果条目。</summary>
public sealed class ModrinthDependency
{
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string VersionNumber { get; set; } = "";
    /// <summary>依赖来源：modrinth / curseforge。</summary>
    public string Source { get; set; } = "modrinth";
    /// <summary>该前置是否已在版本 mods 目录中（按文件名粗略匹配）。</summary>
    public bool IsInstalled { get; set; }
    public string StatusText => IsInstalled ? "已安装" : "缺失";
    public override string ToString() => Name;
}

public sealed class ModrinthProject
{
    public string Id { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string? IconUrl { get; set; }
    public long Downloads { get; set; }
    public List<string> GameVersions { get; set; } = new();
    public List<string> Loaders { get; set; } = new();
    /// <summary>完整分类列表（含优化 / 科技 / 光影特性 / 光影加载器等标签）。</summary>
    public List<string> Categories { get; set; } = new();
    public string ProjectType { get; set; } = "";
    /// <summary>最近更新时间（ISO 8601 字符串，来自搜索结果 date_modified）。</summary>
    public string UpdatedAt { get; set; } = "";
    /// <summary>内容来源：modrinth / curseforge。</summary>
    public string Source { get; set; } = "modrinth";

    public override string ToString() => Title;
}

/// <summary>
/// Modrinth 客户端：资源搜索与安装。所有请求带可识别的 User-Agent（含启动器版本）。
/// </summary>
public sealed class ModrinthClient
{
    public const string Api = "https://api.modrinth.com/v2";
    private static string UserAgent => Downloader.UserAgent;

    private static readonly HttpClient Http = CreateClient();

    private static readonly Dictionary<string, string> TypeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mod"] = "mod",
        ["modpack"] = "modpack",
        ["resourcepack"] = "resourcepack",
        ["shader"] = "shader",
        ["datapack"] = "datapack",
        ["world"] = "datapack",
    };

    private static readonly Dictionary<string, string> DirMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mod"] = "mods",
        ["modpack"] = "modpacks",
        ["resourcepack"] = "resourcepacks",
        ["shader"] = "shaderpacks",
        ["datapack"] = "datapacks",
        ["world"] = "datapacks",
    };

    private static readonly HashSet<string> LoaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "fabric", "forge", "neoforge", "quilt",
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /* ---------------- 搜索 ---------------- */

    public Task<List<ModrinthProject>> SearchAsync(
        string kind,
        string query,
        int limit = 20,
        CancellationToken ct = default)
        => SearchAsync(kind, query, limit, null, null, ct);

    /// <summary>
    /// 带筛选条件的搜索：<paramref name="gameVersion"/> 使用 versions facet，
    /// <paramref name="categories"/> 使用 categories facet（同一数组内为 OR 关系）。
    /// 分类 slug 拿不到时传 null，由页面在前端过滤。
    /// </summary>
    public async Task<List<ModrinthProject>> SearchAsync(
        string kind,
        string query,
        int limit,
        string? gameVersion,
        IReadOnlyList<string>? categories,
        CancellationToken ct = default)
    {
        var result = new List<ModrinthProject>();
        try
        {
            var type = NormalizeKind(kind);
            var facets = BuildFacets(type, gameVersion, categories);
            var index = string.IsNullOrWhiteSpace(query) ? "downloads" : "relevance";
            var url = $"{Api}/search?query={Uri.EscapeDataString(query ?? "")}"
                      + $"&limit={Math.Clamp(limit, 1, 100)}"
                      + $"&index={index}"
                      + $"&facets={Uri.EscapeDataString(facets)}";

            using var doc = JsonDocument.Parse(await GetBytesAsync(url, ct).ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("hits", out var hits) && hits.ValueKind == JsonValueKind.Array)
            {
                foreach (var hit in hits.EnumerateArray()) result.Add(ParseHit(hit, type));
            }
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // HttpClient 超时也会抛 TaskCanceledException：这不是用户取消，按网络失败返回空结果。
            AppServices.Log($"Modrinth 搜索超时（{kind}/{query}）");
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"Modrinth 搜索失败（{kind}/{query}）：{ex.Message}");
            return result;
        }
    }

    /// <summary>
    /// 组装 Modrinth facets：外层数组为 AND，内层数组为 OR。
    /// 例：[[project_type:mod],[versions:1.21.1],[categories:optimization]]。
    /// </summary>
    private static string BuildFacets(string type, string? gameVersion, IReadOnlyList<string>? categories)
    {
        var groups = new List<List<string>> { new() { $"project_type:{type}" } };
        if (!string.IsNullOrWhiteSpace(gameVersion))
        {
            groups.Add(new List<string> { $"versions:{gameVersion.Trim()}" });
        }
        if (categories is { Count: > 0 })
        {
            var slugs = categories
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(c => $"categories:{c}")
                .ToList();
            if (slugs.Count > 0) groups.Add(slugs);
        }
        return JsonSerializer.Serialize(groups);
    }

    private static ModrinthProject ParseHit(JsonElement hit, string type)
    {
        var project = new ModrinthProject
        {
            Source = "modrinth",
            ProjectType = type,
            Id = GetString(hit, "project_id"),
            Slug = GetString(hit, "slug"),
            Title = GetString(hit, "title"),
            Description = GetString(hit, "description"),
        };

        var icon = GetString(hit, "icon_url");
        project.IconUrl = string.IsNullOrWhiteSpace(icon) ? null : icon;

        if (hit.TryGetProperty("downloads", out var downloads) && downloads.TryGetInt64(out var count))
        {
            project.Downloads = count;
        }
        if (hit.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
        {
            foreach (var version in versions.EnumerateArray())
            {
                if (version.GetString() is { Length: > 0 } value) project.GameVersions.Add(value);
            }
        }
        if (hit.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array)
        {
            foreach (var category in categories.EnumerateArray())
            {
                var name = category.GetString();
                if (string.IsNullOrEmpty(name)) continue;
                project.Categories.Add(name);
                if (LoaderNames.Contains(name)) project.Loaders.Add(name);
            }
        }

        var modified = GetString(hit, "date_modified");
        project.UpdatedAt = string.IsNullOrWhiteSpace(modified) ? GetString(hit, "date_created") : modified;

        return project;
    }

    /* ---------------- 安装 ---------------- */

    public async Task<bool> InstallAsync(
        string projectId,
        string kind,
        string instanceDir,
        string gameVersion,
        string? loader,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(instanceDir))
            {
                AppServices.Log("Modrinth 安装失败：项目 ID 或版本目录为空。");
                return false;
            }

            var type = NormalizeKind(kind);
            var versionsUrl = $"{Api}/project/{Uri.EscapeDataString(projectId)}/version";
            // 数据包是 Modrinth 的 datapack 加载器产物：未指定加载器时按 datapack 过滤，
            // 避免同时发布模组版本的项目被选中 .jar。
            var fileLoader = string.IsNullOrWhiteSpace(loader) && type == "datapack" ? "datapack" : loader;
            var parameters = new List<string>();
            if (!string.IsNullOrWhiteSpace(gameVersion))
            {
                parameters.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion })));
            }
            if (!string.IsNullOrWhiteSpace(fileLoader))
            {
                parameters.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { fileLoader })));
            }
            if (parameters.Count > 0) versionsUrl += "?" + string.Join('&', parameters);

            using var doc = JsonDocument.Parse(await GetBytesAsync(versionsUrl, ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                AppServices.Log("Modrinth 安装失败：版本列表格式异常。");
                return false;
            }

            var selected = SelectFile(doc.RootElement, type);
            if (selected is null)
            {
                AppServices.Log($"Modrinth 安装失败：{projectId} 没有与 {gameVersion}/{fileLoader} 兼容的文件。");
                return false;
            }

            var (fileUrl, fileName, sha1, size) = selected.Value;
            var targetDir = Path.Combine(instanceDir, DirMap.TryGetValue(type, out var dir) ? dir : "mods");
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, SanitizeFileName(fileName));
            if (!Path.GetFullPath(target).StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
            {
                AppServices.Log("Modrinth 安装失败：文件名非法。");
                return false;
            }

            // 交给 Downloader 做临时文件 + 大小/SHA1 校验 + 原子改名，避免写坏已有文件。
            await new Downloader("official", 1).RunAsync(new[]
            {
                new DownloadTask
                {
                    Url = fileUrl,
                    Dest = target,
                    Sha1 = sha1,
                    Size = size,
                },
            }, $"下载 {fileName}", ct).ConfigureAwait(false);
            AppServices.Log($"Modrinth 安装完成：{fileName} → {targetDir}");
            return File.Exists(target);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"Modrinth 安装失败（{projectId}）：{ex.Message}");
            return false;
        }
    }

    /* ---------------- 本地文件更新检查（模组 / 资源包 / 光影） ---------------- */

    /// <summary>一个可更新的本地文件（模组 / 资源包 / 光影），由 CheckUpdatesAsync / CheckLocalPackUpdatesAsync 返回。</summary>
    public sealed class ModUpdate
    {
        public string FilePath { get; init; } = "";
        public string FileName => Path.GetFileName(FilePath);
        public string Version { get; init; } = "";
        /// <summary>新版本的发布通道：release / beta / alpha。</summary>
        public string VersionType { get; init; } = "release";
        public string DownloadUrl { get; init; } = "";
        public string DownloadFileName { get; init; } = "";
        public string? Sha1 { get; init; }
        /// <summary>更新后的目标文件名：优先用 Modrinth 返回的下载文件名，缺失时沿用原文件名。</summary>
        public string TargetFileName => string.IsNullOrWhiteSpace(DownloadFileName) ? FileName : DownloadFileName;
        /// <summary>新旧文件名不同（按原样比较，含大小写）时给界面显示的提示；相同时为空串。</summary>
        public string RenameHint => string.Equals(TargetFileName, FileName, StringComparison.Ordinal)
            ? ""
            : "新文件名：" + TargetFileName;
    }

    /// <summary>更新通道「仅正式版」允许的版本类型。</summary>
    private static readonly HashSet<string> ChannelRelease = new(StringComparer.OrdinalIgnoreCase) { "release" };

    /// <summary>更新通道「含测试版」允许的版本类型。</summary>
    private static readonly HashSet<string> ChannelBeta = new(StringComparer.OrdinalIgnoreCase) { "release", "beta" };

    /// <summary>更新通道「全部」允许的版本类型。</summary>
    private static readonly HashSet<string> ChannelAll = new(StringComparer.OrdinalIgnoreCase) { "release", "beta", "alpha" };

    /// <summary>设置里的「更新通道」→ 允许的 version_type 集合。</summary>
    private static HashSet<string> AllowedVersionTypes(string? channel) => (channel ?? "").Trim() switch
    {
        "含测试版" => ChannelBeta,
        "全部" => ChannelAll,
        _ => ChannelRelease,
    };

    private static string NormalizeVersionType(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "beta" => "beta",
        "alpha" => "alpha",
        _ => "release",
    };

    /// <summary>未显式传入通道时读取「设置 → 下载 → 更新」里的值；配置尚未就绪时按仅正式版处理。</summary>
    private static string ConfiguredUpdateChannel()
    {
        try
        {
            return AppServices.Store.Settings.ModUpdateChannel ?? "";
        }
        catch
        {
            return "仅正式版";
        }
    }

    /// <summary>
    /// 用本地 jar 的 SHA1 批量向 Modrinth 查询最新版本，返回确实有更新的模组。
    /// 只对在 Modrinth 上架的模组有效；其他来源的 jar 会被服务端忽略。
    /// <paramref name="channel"/> 是设置里的「更新通道」（仅正式版 / 含测试版 / 全部），
    /// 不属于该通道的版本会被过滤掉（不会提示更新）。
    /// </summary>
    public async Task<List<ModUpdate>> CheckUpdatesAsync(
        string modsDir,
        string? gameVersion,
        string? loader,
        string? channel = null,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) return new List<ModUpdate>();

            var pathByHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var jar in Directory.EnumerateFiles(modsDir, "*.jar"))
            {
                var hash = Downloader.Sha1OfFile(jar);
                if (!string.IsNullOrEmpty(hash) && !pathByHash.ContainsKey(hash)) pathByHash[hash] = jar;
            }
            if (pathByHash.Count == 0) return new List<ModUpdate>();

            return await QueryUpdatesAsync(pathByHash, gameVersion, loader, channel, "模组", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log("检查模组更新失败：" + ex.Message);
            return new List<ModUpdate>();
        }
    }

    /// <summary>
    /// 本地包（资源包 / 光影）的通用更新检查：对给定的本地 zip 文件算 SHA1 后批量请求
    /// <c>POST /version_files/update</c>，返回确实有更新的条目。资源包与光影不传 loaders，
    /// 只按游戏版本与更新通道匹配；解压后的文件夹没有 SHA1，调用方只传 .zip 文件路径即可。
    /// 返回值沿用 <see cref="ModUpdate"/>（FilePath / Version / DownloadUrl / DownloadFileName / Sha1），
    /// 下载替换流程由调用方按资源包 / 光影的差异自行处理（资源包需要同步 options.txt，光影不需要）。
    /// 数据包等同时发布「模组」与「数据包」版本的条目需要传 <paramref name="loader"/>（如 "datapack"），
    /// 否则服务端可能把更新的模组版本当成数据包更新返回；资源包 / 光影保持 null。
    /// 网络 / 服务端异常只记启动器日志并返回空列表，不抛给 UI；<paramref name="ct"/> 取消时照常抛出。
    /// </summary>
    public async Task<List<ModUpdate>> CheckLocalPackUpdatesAsync(
        IEnumerable<string> filePaths,
        string? gameVersion,
        string? channel = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        try
        {
            var pathByHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (filePaths is not null)
            {
                foreach (var path in filePaths)
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    string full;
                    try
                    {
                        full = Path.GetFullPath(path.Trim());
                    }
                    catch
                    {
                        continue; // 非法路径直接跳过，不影响其它文件
                    }
                    if (!File.Exists(full)) continue;
                    var hash = Downloader.Sha1OfFile(full);
                    if (!string.IsNullOrEmpty(hash) && !pathByHash.ContainsKey(hash)) pathByHash[hash] = full;
                }
            }
            if (pathByHash.Count == 0) return new List<ModUpdate>();

            // 资源包 / 光影不传 loaders，数据包传 "datapack"；通道过滤、primary file 选择、版本号 / 下载 URL / 文件名 / SHA1、
            // “已是新版本则跳过”与模组共用下面的 QueryUpdatesAsync，避免两套解析逻辑分叉。
            return await QueryUpdatesAsync(pathByHash, gameVersion, loader, channel, "本地包", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log("检查本地包更新失败：" + ex.Message);
            return new List<ModUpdate>();
        }
    }

    /// <summary>
    /// 按 SHA1 批量查询更新的共用实现：请求 POST /version_files/update，按更新通道过滤，
    /// 为每个有更新的文件选择主文件（primary 优先，其次第一个）。请求或解析失败只记日志
    /// （<paramref name="logLabel"/> 用于区分模组 / 本地包）并返回已解析到的结果；取消照常抛出。
    /// </summary>
    private static async Task<List<ModUpdate>> QueryUpdatesAsync(
        IReadOnlyDictionary<string, string> pathByHash,
        string? gameVersion,
        string? loader,
        string? channel,
        string logLabel,
        CancellationToken ct)
    {
        var updates = new List<ModUpdate>();
        try
        {
            if (pathByHash.Count == 0) return updates;

            var allowedTypes = AllowedVersionTypes(string.IsNullOrWhiteSpace(channel) ? ConfiguredUpdateChannel() : channel);
            var body = new Dictionary<string, object>
            {
                ["hashes"] = pathByHash.Keys.ToArray(),
                ["algorithm"] = "sha1",
            };
            if (!string.IsNullOrWhiteSpace(gameVersion)) body["game_versions"] = new[] { gameVersion };
            if (!string.IsNullOrWhiteSpace(loader)) body["loaders"] = new[] { loader };

            using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await Http
                .PostAsync($"{Api}/version_files/update", content, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object) continue;
                if (!pathByHash.TryGetValue(property.Name, out var localPath)) continue;

                // 更新通道过滤：/version_files/update 只返回“最新版本”，通道不接受时直接跳过。
                var versionType = NormalizeVersionType(GetString(property.Value, "version_type"));
                if (!allowedTypes.Contains(versionType)) continue;

                if (!property.Value.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) continue;

                JsonElement? primary = null;
                JsonElement? first = null;
                foreach (var file in files.EnumerateArray())
                {
                    first ??= file;
                    if (file.TryGetProperty("primary", out var isPrimary) && isPrimary.ValueKind == JsonValueKind.True)
                    {
                        primary = file;
                        break;
                    }
                }

                var chosen = primary ?? first;
                if (chosen is null) continue;

                var url = GetString(chosen.Value, "url");
                var fileName = GetString(chosen.Value, "filename");
                var newHash = GetSha1(chosen.Value);
                if (string.IsNullOrEmpty(url)) continue;
                if (!string.IsNullOrEmpty(newHash)
                    && string.Equals(newHash, property.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue; // 已是最新
                }

                updates.Add(new ModUpdate
                {
                    FilePath = localPath,
                    Version = GetString(property.Value, "version_number"),
                    VersionType = versionType,
                    DownloadUrl = url,
                    DownloadFileName = fileName,
                    Sha1 = string.IsNullOrEmpty(newHash) ? null : newHash,
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"检查{logLabel}更新失败：" + ex.Message);
        }
        return updates;
    }

    /// <summary>下载并替换一个模组更新，成功后删除旧文件（文件名被占用时保留旧文件）。</summary>
    public async Task<bool> ApplyUpdateAsync(ModUpdate update, CancellationToken ct = default)
    {
        try
        {
            var targetDir = Path.GetDirectoryName(update.FilePath);
            if (string.IsNullOrEmpty(targetDir) || string.IsNullOrEmpty(update.DownloadUrl)) return false;

            var name = string.IsNullOrWhiteSpace(update.DownloadFileName) ? update.FileName : update.DownloadFileName;
            var target = Path.Combine(targetDir, SanitizeFileName(name));

            // 用 Downloader 流式落盘：更新文件可能上百 MB，先读进 byte[] 在低内存机器上会 OOM，
            // 也拿不到断点续传与大小 / SHA1 校验。
            await new Downloader("official", 1).RunAsync(new[]
            {
                new DownloadTask
                {
                    Url = update.DownloadUrl,
                    Dest = target,
                    Sha1 = string.IsNullOrEmpty(update.Sha1) ? null : update.Sha1,
                },
            }, $"更新 {name}", ct).ConfigureAwait(false);
            if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(update.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(update.FilePath);
                }
                catch
                {
                    /* 旧文件删不掉时不影响新文件生效 */
                }
            }
            AppServices.Log($"模组已更新：{Path.GetFileName(update.FilePath)} → {Path.GetFileName(target)}");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"模组更新失败（{update.FileName}）：{ex.Message}");
            return false;
        }
    }

    /* ---------------- 项目详情 / 版本列表 ---------------- */

    /// <summary>获取项目详情（用于资源详情窗口）。</summary>
    public async Task<ModrinthProject?> GetProjectAsync(string projectId, CancellationToken ct = default)
    {
        try
        {
            var url = $"{Api}/project/{Uri.EscapeDataString(projectId)}";
            using var doc = JsonDocument.Parse(await GetBytesAsync(url, ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var element = doc.RootElement;
            var project = new ModrinthProject
            {
                Source = "modrinth",
                Id = GetString(element, "id"),
                Slug = GetString(element, "slug"),
                Title = GetString(element, "title"),
                Description = GetString(element, "description"),
                ProjectType = GetString(element, "project_type"),
                UpdatedAt = GetString(element, "updated"),
            };
            var icon = GetString(element, "icon_url");
            project.IconUrl = string.IsNullOrWhiteSpace(icon) ? null : icon;
            if (element.TryGetProperty("downloads", out var downloads) && downloads.TryGetInt64(out var count))
            {
                project.Downloads = count;
            }
            if (element.TryGetProperty("game_versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
            {
                foreach (var version in versions.EnumerateArray())
                {
                    if (version.GetString() is { Length: > 0 } value) project.GameVersions.Add(value);
                }
            }
            if (element.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array)
            {
                foreach (var category in categories.EnumerateArray())
                {
                    var name = category.GetString();
                    if (string.IsNullOrEmpty(name)) continue;
                    project.Categories.Add(name);
                    if (LoaderNames.Contains(name)) project.Loaders.Add(name);
                }
            }
            if (element.TryGetProperty("loaders", out var loaders) && loaders.ValueKind == JsonValueKind.Array)
            {
                foreach (var loader in loaders.EnumerateArray())
                {
                    var name = loader.GetString();
                    if (string.IsNullOrEmpty(name) || project.Loaders.Contains(name)) continue;
                    project.Loaders.Add(name);
                }
            }
            return project;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"获取 Modrinth 项目详情失败（{projectId}）：{ex.Message}");
            return null;
        }
    }

    /// <summary>获取项目可用版本（可按游戏版本 / 加载器筛选），用于详情窗口的版本选择。</summary>
    public async Task<List<ResourceVersion>> GetVersionsAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        CancellationToken ct = default)
    {
        var result = new List<ResourceVersion>();
        try
        {
            var parameters = new List<string>();
            if (!string.IsNullOrWhiteSpace(gameVersion))
            {
                parameters.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion })));
            }
            if (!string.IsNullOrWhiteSpace(loader))
            {
                parameters.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { loader })));
            }
            var url = $"{Api}/project/{Uri.EscapeDataString(projectId)}/version";
            if (parameters.Count > 0) url += "?" + string.Join('&', parameters);

            using var doc = JsonDocument.Parse(await GetBytesAsync(url, ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var version = ParseVersion(item);
                if (version is not null) result.Add(version);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"获取 Modrinth 版本列表失败（{projectId}）：{ex.Message}");
        }
        return result;
    }

    private static ResourceVersion? ParseVersion(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var id = GetString(element, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;

        var version = new ResourceVersion
        {
            Source = "modrinth",
            VersionId = id,
            Name = GetString(element, "name"),
            VersionNumber = GetString(element, "version_number"),
            VersionType = string.IsNullOrWhiteSpace(GetString(element, "version_type")) ? "release" : GetString(element, "version_type"),
            DatePublished = GetString(element, "date_published"),
            Changelog = GetString(element, "changelog"),
        };
        if (element.TryGetProperty("downloads", out var downloads) && downloads.TryGetInt64(out var count))
        {
            version.Downloads = count;
        }
        if (element.TryGetProperty("game_versions", out var gameVersions) && gameVersions.ValueKind == JsonValueKind.Array)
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
            JsonElement? chosen = null;
            JsonElement? primary = null;
            foreach (var entry in files.EnumerateArray())
            {
                chosen ??= entry;
                if (entry.TryGetProperty("primary", out var isPrimary) && isPrimary.ValueKind == JsonValueKind.True) primary = entry;
            }
            var file = primary ?? chosen;
            if (file is not null)
            {
                version.DownloadUrl = GetString(file.Value, "url");
                version.FileName = GetString(file.Value, "filename");
                if (file.Value.TryGetProperty("size", out var size) && size.TryGetInt64(out var length)) version.FileSize = length;
                version.Sha1 = GetSha1(file.Value);
            }
        }

        if (element.TryGetProperty("dependencies", out var dependencies) && dependencies.ValueKind == JsonValueKind.Array)
        {
            foreach (var dependency in dependencies.EnumerateArray())
            {
                var type = GetString(dependency, "dependency_type");
                if (!string.Equals(type, "required", StringComparison.OrdinalIgnoreCase)) continue;
                var projectId = GetString(dependency, "project_id");
                if (string.IsNullOrWhiteSpace(projectId)) continue;
                version.Dependencies.Add(new ResourceDependency
                {
                    Source = "modrinth",
                    ProjectId = projectId,
                    VersionId = GetString(dependency, "version_id"),
                    Required = true,
                });
            }
        }
        return version;
    }

    /// <summary>安装详情窗口里选中的指定版本（写入版本对应目录）。</summary>
    public async Task<bool> InstallVersionAsync(
        string projectId,
        string kind,
        string instanceDir,
        ResourceVersion version,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(version.DownloadUrl) || string.IsNullOrWhiteSpace(instanceDir))
            {
                AppServices.Log($"Modrinth 版本 {version.VersionNumber} 没有可用下载地址。");
                return false;
            }
            var type = NormalizeKind(kind);
            var targetDir = Path.Combine(instanceDir, DirMap.TryGetValue(type, out var dir) ? dir : "mods");
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, SanitizeFileName(version.FileName));
            await new Downloader("official", 1).RunAsync(new[]
            {
                new DownloadTask
                {
                    Url = version.DownloadUrl,
                    Dest = target,
                    Sha1 = version.Sha1,
                    Size = version.FileSize,
                },
            }, $"下载 {version.FileName}", ct).ConfigureAwait(false);
            AppServices.Log($"Modrinth 指定版本安装完成：{version.FileName}（{projectId} / {version.VersionId}）→ {targetDir}");
            return File.Exists(target);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"Modrinth 指定版本安装失败（{projectId}）：{ex.Message}");
            return false;
        }
    }

    /// <summary>批量解析项目标题（详情窗口显示依赖名称用）。</summary>
    public async Task<Dictionary<string, string>> ResolveProjectTitlesAsync(
        IReadOnlyList<string> projectIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in projectIds.Distinct(StringComparer.OrdinalIgnoreCase).Take(20))
        {
            var project = await GetProjectAsync(id, ct).ConfigureAwait(false);
            if (project is not null) result[id] = project.Title;
        }
        return result;
    }

    /// <summary>下载选定的 .mrpack 并按 Modrinth 整合包格式安装到版本。</summary>
    public async Task<bool> InstallModpackAsync(
        Store store,
        Instance instance,
        string projectId,
        ResourceVersion version,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(version.DownloadUrl))
            {
                AppServices.Log($"Modrinth 整合包 {projectId} 的版本 {version.VersionNumber} 没有下载地址。");
                return false;
            }
            var cacheDir = Path.Combine(Paths.CacheDir, "modpacks");
            Directory.CreateDirectory(cacheDir);
            var packPath = Path.Combine(cacheDir, SanitizeFileName(
                string.IsNullOrWhiteSpace(version.FileName) ? projectId + ".mrpack" : version.FileName));

            progress?.Invoke($"下载整合包 {Path.GetFileName(packPath)}…");
            await new Downloader("official", 1).RunAsync(new[]
            {
                new DownloadTask
                {
                    Url = version.DownloadUrl,
                    Dest = packPath,
                    Sha1 = version.Sha1,
                    Size = version.FileSize,
                },
            }, "下载整合包", ct).ConfigureAwait(false);

            progress?.Invoke("安装整合包内容…");
            var result = await ModPackInstaller.InstallAsync(store, instance, packPath, ct).ConfigureAwait(false);
            if (!result.Ok)
            {
                AppServices.Log($"Modrinth 整合包安装未完全成功：{result.Error}");
                return false;
            }

            // 记录整合包来源（供「检查更新 / 一键更新」使用）：只有完整安装成功才写入，
            // 失败 / 取消路径不写，避免把不完整的安装标成「已是最新版本」。
            instance.ModpackSource = "modrinth";
            instance.ModpackProjectId = projectId;
            instance.ModpackVersionId = version.VersionId;
            instance.ModpackVersionName = string.IsNullOrWhiteSpace(version.VersionNumber)
                ? version.Name
                : version.VersionNumber;
            store.Save();
            AppServices.Log($"已记录 Modrinth 整合包来源：{projectId} / {version.VersionId}"
                            + $"（{instance.ModpackVersionName}）→「{instance.Name}」");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"Modrinth 整合包安装失败（{projectId}）：{ex.Message}");
            return false;
        }
    }

    /// <summary>安装项目最新兼容的整合包版本（资源页一键安装用）。</summary>
    public async Task<bool> InstallLatestModpackAsync(
        Store store,
        Instance instance,
        string projectId,
        string? gameVersion,
        string? loader,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var versions = await GetVersionsAsync(projectId, gameVersion, loader, ct).ConfigureAwait(false);
        var version = versions.FirstOrDefault(item =>
                          string.Equals(item.VersionType, "release", StringComparison.OrdinalIgnoreCase)
                          && !string.IsNullOrWhiteSpace(item.DownloadUrl))
                      ?? versions.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.DownloadUrl));
        if (version is null)
        {
            AppServices.Log($"Modrinth 整合包 {projectId} 没有与 {gameVersion}/{loader} 兼容的版本。");
            return false;
        }
        return await InstallModpackAsync(store, instance, projectId, version, progress, ct).ConfigureAwait(false);
    }

    private static string GetSha1(JsonElement file)
    {
        if (!file.TryGetProperty("hashes", out var hashes) || hashes.ValueKind != JsonValueKind.Object) return "";
        return hashes.TryGetProperty("sha1", out var sha1) && sha1.ValueKind == JsonValueKind.String
            ? sha1.GetString() ?? ""
            : "";
    }

    /// <summary>从版本列表里选出最佳版本的下载文件（优先 release，优先 primary / .mrpack），同时带出 SHA1 与大小。</summary>
    private static (string Url, string FileName, string? Sha1, long? Size)? SelectFile(JsonElement versions, string type)
    {
        (string Url, string FileName, string? Sha1, long? Size)? fallback = null;
        foreach (var version in versions.EnumerateArray())
        {
            if (!version.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) continue;

            JsonElement? chosen = null;
            JsonElement? primary = null;
            foreach (var entry in files.EnumerateArray())
            {
                if (chosen is null) chosen = entry;
                if (entry.TryGetProperty("primary", out var isPrimary) && isPrimary.ValueKind == JsonValueKind.True)
                {
                    primary = entry;
                }
                if (type == "modpack"
                    && GetString(entry, "filename").EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
                {
                    primary = entry;
                    break;
                }
            }

            var file = primary ?? chosen;
            if (file is null) continue;

            var url = GetString(file.Value, "url");
            var name = GetString(file.Value, "filename");
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(name)) continue;

            var sha1 = GetSha1(file.Value);
            var candidate = (
                Url: url,
                FileName: name,
                Sha1: string.IsNullOrWhiteSpace(sha1) ? null : sha1,
                Size: file.Value.TryGetProperty("size", out var size) && size.TryGetInt64(out var length) && length > 0
                    ? length
                    : (long?)null);
            var isRelease = string.Equals(GetString(version, "version_type"), "release", StringComparison.OrdinalIgnoreCase);
            if (isRelease) return candidate;
            fallback ??= candidate;
        }
        return fallback;
    }

    private static async Task<byte[]> GetBytesAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static string NormalizeKind(string? kind)
        => kind is not null && TypeMap.TryGetValue(kind, out var type) ? type : "mod";

    private static string GetString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name)) return "download.bin";
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }
        return name;
    }

    /// <summary>取某个项目在指定版本/加载器下缺失的必需依赖（用于「缺少前置模组」弹窗）。</summary>
    public async Task<List<ModrinthDependency>> GetRequiredDependenciesAsync(
        string projectId, string gameVersion, string? loader, CancellationToken ct = default)
    {
        var query = new List<string> { $"game_versions=[%22{gameVersion}%22]" };
        if (!string.IsNullOrWhiteSpace(loader)) query.Add($"loaders=[%22{loader}%22]");
        var versionsUrl = $"{Api}/project/{projectId}/version?{string.Join("&", query)}";
        var result = new List<ModrinthDependency>();
        using var doc = JsonDocument.Parse(await GetBytesAsync(versionsUrl, ct).ConfigureAwait(false));
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return result;
        var first = doc.RootElement[0];
        if (!first.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Array) return result;

        foreach (var dep in deps.EnumerateArray())
        {
            if (!dep.TryGetProperty("dependency_type", out var type) || type.GetString() != "required") continue;
            var depProjectId = dep.TryGetProperty("project_id", out var pid) ? pid.GetString() : null;
            if (string.IsNullOrWhiteSpace(depProjectId)) continue;
            if (result.Any(d => d.ProjectId == depProjectId)) continue;
            try
            {
                using var projectDoc = JsonDocument.Parse(await GetBytesAsync($"{Api}/project/{depProjectId}", ct).ConfigureAwait(false));
                var root = projectDoc.RootElement;
                result.Add(new ModrinthDependency
                {
                    ProjectId = depProjectId,
                    Name = root.TryGetProperty("title", out var title) ? title.GetString() ?? depProjectId : depProjectId,
                    VersionNumber = dep.TryGetProperty("version_id", out var vid) && vid.ValueKind == JsonValueKind.String
                        ? vid.GetString() ?? "" : "",
                });
            }
            catch
            {
                /* 单个依赖解析失败不影响其他 */
            }
        }
        return result;
    }

    /// <summary>
    /// 把「依赖项目」解析成版本可用的最佳文件：优先父版本指定的精确版本，其次正式版，
    /// 再其次测试版 / 预览版；没有兼容文件时返回不兼容 / 缺失原因（供汇总提示）。
    /// </summary>
    public async Task<DependencyResolution> ResolveDependencyFileAsync(
        string projectId,
        string? gameVersion,
        string? loader,
        string? pinnedVersionId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return new DependencyResolution(null, DependencyResolutionStatus.Missing, "依赖项目 ID 为空");

        try
        {
            // 先用服务端过滤（game_versions + loaders）直接拿兼容版本，通常一次请求就够；
            // 过滤后为空时再取全部版本，区分「项目没有文件」和「有文件但版本 / 加载器不兼容」。
            var targetLoader = ModDependencyInstaller.NormalizeLoader(loader);
            var filtered = await GetVersionsAsync(projectId, gameVersion, targetLoader, ct).ConfigureAwait(false);
            if (filtered.Count > 0)
            {
                return ModDependencyInstaller.PickCompatibleVersion(
                    filtered, gameVersion, targetLoader, pinnedVersionId);
            }

            var all = await GetVersionsAsync(projectId, null, null, ct).ConfigureAwait(false);
            if (all.Count == 0)
            {
                return new DependencyResolution(
                    null,
                    DependencyResolutionStatus.Missing,
                    "没有取到可用版本（项目可能已下架，或网络暂时异常）");
            }
            return ModDependencyInstaller.PickCompatibleVersion(all, gameVersion, targetLoader, pinnedVersionId);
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
                "查询 Modrinth 版本失败：" + ex.Message);
        }
    }
}

/* ================= 递归前置安装（Modrinth / CurseForge 共用） ================= */

/// <summary>依赖项目解析状态。</summary>
public enum DependencyResolutionStatus
{
    /// <summary>找到了版本可用的文件。</summary>
    Ok,

    /// <summary>项目存在，但没有与本版本游戏版本 / 加载器兼容的文件。</summary>
    Incompatible,

    /// <summary>项目没有可用版本 / 文件（下架、无文件、作者禁止第三方分发等）。</summary>
    Missing,

    /// <summary>查询过程中出错（网络、API Key、解析失败等），可以重试。</summary>
    Error,
}

/// <summary>一次前置依赖解析的结果：可用文件 + 不兼容 / 缺失原因。</summary>
public readonly record struct DependencyResolution(
    ResourceVersion? Version,
    DependencyResolutionStatus Status,
    string Reason)
{
    public bool Ok => Status == DependencyResolutionStatus.Ok && Version is not null;
}

/// <summary>递归安装结果里的一条前置依赖记录。</summary>
public sealed class DependencyInstallItem
{
    public string Source { get; init; } = "modrinth";

    public string ProjectId { get; init; } = "";

    /// <summary>项目名称（解析失败时为空，展示用项目 ID 兜底）。</summary>
    public string Name { get; set; } = "";

    public string FileName { get; set; } = "";

    /// <summary>附加说明：不兼容原因 / 失败原因 / 跳过原因。</summary>
    public string Note { get; set; } = "";

    public bool IsCurseForge => string.Equals(Source, "curseforge", StringComparison.OrdinalIgnoreCase);

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"项目 {ProjectId}" : Name;

    public string Describe(bool withFileName = true)
    {
        var text = DisplayName;
        if (withFileName && !string.IsNullOrWhiteSpace(FileName)) text += $"（{FileName}）";
        return string.IsNullOrWhiteSpace(Note) ? text : $"{text}：{Note}";
    }

    public override string ToString() => Describe();
}

/// <summary>
/// 递归安装前置依赖的结果汇总：已安装 / 已存在 / 不兼容 / 失败 + 提示。
/// 由 <see cref="ModDependencyInstaller"/> 生成，资源页与资源详情窗口共用。
/// </summary>
public sealed class ModDependencyInstallReport
{
    public List<DependencyInstallItem> Installed { get; } = new();

    public List<DependencyInstallItem> AlreadyInstalled { get; } = new();

    public List<DependencyInstallItem> Incompatible { get; } = new();

    public List<DependencyInstallItem> Failed { get; } = new();

    /// <summary>不影响计数、但用户需要知道的提示（查询失败可重试、指定版本被替换、层级超限等）。</summary>
    public List<string> Warnings { get; } = new();

    public int Total => Installed.Count + AlreadyInstalled.Count + Incompatible.Count + Failed.Count;

    public bool HasAny => Total > 0;

    /// <summary>有需要用户处理的情况：不兼容、失败或提示。</summary>
    public bool HasProblems => Incompatible.Count > 0 || Failed.Count > 0 || Warnings.Count > 0;

    public string CountSummary =>
        $"已安装前置 {Installed.Count} 个 / 已存在 {AlreadyInstalled.Count} 个 / 不兼容 {Incompatible.Count} 个 / 失败 {Failed.Count} 个";

    /// <summary>状态提示一行文案。</summary>
    public string BuildStatusLine() => "前置依赖：" + CountSummary;

    public IEnumerable<DependencyInstallItem> AllItems()
        => Installed.Concat(AlreadyInstalled).Concat(Incompatible).Concat(Failed);

    /// <summary>完整的多行汇总（消息框用）。</summary>
    public string BuildSummaryText(string? title = null)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(title)) builder.AppendLine(title);
        builder.AppendLine(CountSummary);
        AppendGroup(builder, "已安装前置", Installed);
        AppendGroup(builder, "已存在（跳过下载）", AlreadyInstalled);
        AppendGroup(builder, "不兼容（未安装）", Incompatible);
        AppendGroup(builder, "安装失败", Failed);
        if (Warnings.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("其它提示：");
            foreach (var warning in Warnings) builder.AppendLine("· " + warning);
        }
        return builder.ToString().TrimEnd();
    }

    private static void AppendGroup(StringBuilder builder, string label, List<DependencyInstallItem> items)
    {
        if (items.Count == 0) return;
        builder.AppendLine();
        builder.AppendLine(label + "：");
        foreach (var item in items) builder.AppendLine("· " + item.Describe());
    }
}

/// <summary>
/// 递归安装必需前置（Modrinth 与 CurseForge 共用）：
/// 解析项目（或指定版本）的必需依赖 → 每个依赖项目解析出版本可用的最佳文件 →
/// 深度优先安装（先把叶子前置装好，再装依赖它的项目）→ 汇总已安装 / 已存在 / 不兼容 / 失败。
/// 用「来源 + 项目 ID」的访问集合去重，循环依赖只处理一次；最大递归层级 <see cref="MaxDepth"/>。
/// 单个依赖的网络 / 解析错误只记录为警告，不中断其它依赖与本体的安装。
/// </summary>
public static class ModDependencyInstaller
{
    /// <summary>最大递归层级（防御异常数据导致的无限递归）。</summary>
    public const int MaxDepth = 8;

    private sealed class Context
    {
        public Context(string instanceDir, string kind, string? gameVersion, string? loader, Action<string>? progress)
        {
            InstanceDir = instanceDir;
            Kind = string.IsNullOrWhiteSpace(kind) ? "mod" : kind.Trim().ToLowerInvariant();
            GameVersion = gameVersion;
            Loader = loader;
            Progress = progress;
        }

        public string InstanceDir { get; }
        public string Kind { get; }
        public string? GameVersion { get; }
        public string? Loader { get; }
        public Action<string>? Progress { get; }
        public ModDependencyInstallReport Report { get; } = new();
        public HashSet<string> Visited { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> InstalledFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>用户取消后停止继续遍历（已装好的前置保留）。</summary>
        public bool Stopped { get; set; }
    }

    /// <summary>
    /// 安装某个项目版本的完整必需前置树（资源页一键安装用；项目本体仍由调用方安装）。
    /// <paramref name="rootVersionId"/> 为空时按「最新兼容版本」解析，否则优先使用该版本。
    /// </summary>
    public static async Task<ModDependencyInstallReport> InstallForProjectAsync(
        string source,
        string projectId,
        string kind,
        string instanceDir,
        string? gameVersion,
        string? loader,
        string? rootVersionId = null,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var context = new Context(instanceDir, kind, gameVersion, loader, progress);
        try
        {
            if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(instanceDir))
            {
                context.Report.Warnings.Add("缺少项目 ID 或版本目录，已跳过前置安装。");
                return context.Report;
            }
            if (MissingCurseForgeKey(source))
            {
                context.Report.Warnings.Add("未配置 CurseForge API Key，无法自动安装 CurseForge 前置。");
                return context.Report;
            }

            context.Visited.Add(VisitedKey(source, projectId));
            var resolution = await ResolveVersionAsync(
                source, projectId, gameVersion, loader, rootVersionId, ct).ConfigureAwait(false);
            if (!resolution.Ok)
            {
                context.Report.Warnings.Add(
                    $"无法确定要安装的项目版本（{resolution.Reason}），已跳过前置安装。");
                return context.Report;
            }
            if (!string.IsNullOrWhiteSpace(resolution.Reason))
                context.Report.Warnings.Add($"项目版本提示：{resolution.Reason}");

            await WalkChildrenAsync(context, NormalizeSource(source), resolution.Version!, 0, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            context.Report.Warnings.Add("前置安装已取消。");
        }
        catch (Exception ex)
        {
            AppServices.Log("递归安装前置失败：" + ex.Message);
            context.Report.Warnings.Add("前置安装失败：" + ex.Message);
        }

        await ResolveNamesAsync(context, ct).ConfigureAwait(false);
        return context.Report;
    }

    /// <summary>
    /// 从「资源详情窗口已选中的版本」出发，安装该版本的完整必需前置树（版本本体由调用方安装）。
    /// </summary>
    public static async Task<ModDependencyInstallReport> InstallForVersionAsync(
        string source,
        string projectId,
        ResourceVersion version,
        string kind,
        string instanceDir,
        string? gameVersion,
        string? loader,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {
        var context = new Context(instanceDir, kind, gameVersion, loader, progress);
        try
        {
            if (version is null)
            {
                context.Report.Warnings.Add("没有可安装的版本，已跳过前置安装。");
                return context.Report;
            }
            if (string.IsNullOrWhiteSpace(instanceDir))
            {
                context.Report.Warnings.Add("版本目录为空，已跳过前置安装。");
                return context.Report;
            }
            if (MissingCurseForgeKey(source))
            {
                context.Report.Warnings.Add("未配置 CurseForge API Key，无法自动安装 CurseForge 前置。");
                return context.Report;
            }

            var normalized = NormalizeSource(source);
            context.Visited.Add(VisitedKey(normalized, projectId));
            await WalkChildrenAsync(context, normalized, version, 0, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            context.Report.Warnings.Add("前置安装已取消。");
        }
        catch (Exception ex)
        {
            AppServices.Log("递归安装前置失败：" + ex.Message);
            context.Report.Warnings.Add("前置安装失败：" + ex.Message);
        }

        await ResolveNamesAsync(context, ct).ConfigureAwait(false);
        return context.Report;
    }

    /* ---------------- 递归核心 ---------------- */

    private static async Task WalkChildrenAsync(
        Context context,
        string parentSource,
        ResourceVersion parentVersion,
        int depth,
        CancellationToken ct)
    {
        if (context.Stopped) return;
        var children = parentVersion.Dependencies
            .Where(dependency => dependency.Required && !string.IsNullOrWhiteSpace(dependency.ProjectId))
            .ToList();
        if (children.Count == 0) return;

        foreach (var child in children)
        {
            if (ct.IsCancellationRequested)
            {
                context.Stopped = true;
                return;
            }
            var childSource = string.IsNullOrWhiteSpace(child.Source) ? parentSource : NormalizeSource(child.Source);
            await WalkAsync(
                context,
                childSource,
                child.ProjectId,
                child.Name,
                child.VersionId,
                depth + 1,
                ct).ConfigureAwait(false);
            if (context.Stopped) return;
        }
    }

    /// <summary>处理一个依赖节点：解析 → 递归安装它自己的前置 → 安装它自己。</summary>
    private static async Task WalkAsync(
        Context context,
        string source,
        string projectId,
        string? fallbackName,
        string? pinnedVersionId,
        int depth,
        CancellationToken ct)
    {
        if (context.Stopped) return;
        ct.ThrowIfCancellationRequested();

        var normalized = NormalizeSource(source);
        var display = Describe(fallbackName, projectId);

        if (depth > MaxDepth)
        {
            context.Report.Warnings.Add($"依赖层级超过 {MaxDepth} 层，已跳过：{display}");
            return;
        }
        // 访问集合按项目 ID 去重：同一条依赖链上的循环引用只会处理一次。
        if (!context.Visited.Add(VisitedKey(normalized, projectId))) return;

        try
        {
            ReportProgress(context, $"解析前置：{display}（第 {depth} 层）…");
            var resolution = await ResolveVersionAsync(
                normalized, projectId, context.GameVersion, context.Loader, pinnedVersionId, ct)
                .ConfigureAwait(false);

            if (!resolution.Ok)
            {
                var item = new DependencyInstallItem
                {
                    Source = normalized,
                    ProjectId = projectId,
                    Name = fallbackName ?? "",
                    Note = resolution.Reason,
                };
                if (resolution.Status == DependencyResolutionStatus.Incompatible)
                {
                    context.Report.Incompatible.Add(item);
                    ReportProgress(context, $"跳过不兼容前置：{display}（{resolution.Reason}）");
                }
                else
                {
                    context.Report.Failed.Add(item);
                    ReportProgress(context, $"前置解析失败：{display}（{resolution.Reason}）");
                    if (resolution.Status == DependencyResolutionStatus.Error)
                        context.Report.Warnings.Add($"查询前置 {display} 失败（{resolution.Reason}），可稍后重试。");
                }
                return;
            }

            if (!string.IsNullOrWhiteSpace(resolution.Reason))
                context.Report.Warnings.Add($"{display}：{resolution.Reason}");

            var version = resolution.Version!;
            // 深度优先：先把该前置自己的必需前置装好，再装它本身。
            await WalkChildrenAsync(context, normalized, version, depth, ct).ConfigureAwait(false);
            if (context.Stopped) return;
            await InstallOneAsync(context, normalized, projectId, version, fallbackName, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            context.Stopped = true;
            throw;
        }
        catch (Exception ex)
        {
            context.Report.Failed.Add(new DependencyInstallItem
            {
                Source = normalized,
                ProjectId = projectId,
                Name = fallbackName ?? "",
                Note = ex.Message,
            });
            AppServices.Log($"递归安装前置失败（{projectId}）：{ex.Message}");
        }
    }

    /// <summary>安装一个已解析好的前置文件；目标文件已存在时记为「已存在」并跳过下载。</summary>
    private static async Task InstallOneAsync(
        Context context,
        string source,
        string projectId,
        ResourceVersion version,
        string? fallbackName,
        CancellationToken ct)
    {
        var item = new DependencyInstallItem
        {
            Source = source,
            ProjectId = projectId,
            Name = fallbackName ?? "",
            FileName = version.FileName,
        };

        var fileName = SafeFileName(version.FileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            item.Note = "文件名无效";
            context.Report.Failed.Add(item);
            return;
        }
        if (string.IsNullOrWhiteSpace(version.DownloadUrl))
        {
            item.Note = "没有可下载地址（作者可能禁止第三方分发）";
            context.Report.Failed.Add(item);
            return;
        }

        var targetDir = TargetDirectory(context.InstanceDir, context.Kind);
        var target = Path.Combine(targetDir, fileName);
        if (context.InstalledFiles.Contains(fileName)
            || File.Exists(target)
            || File.Exists(target + ".disabled"))
        {
            item.Note = "文件已存在，跳过下载";
            context.Report.AlreadyInstalled.Add(item);
            ReportProgress(context, $"前置已存在：{Describe(fallbackName, projectId)}");
            return;
        }

        ReportProgress(context, $"安装前置：{Describe(fallbackName, projectId)}（{fileName}）…");
        bool ok;
        try
        {
            ok = string.Equals(source, "curseforge", StringComparison.OrdinalIgnoreCase)
                ? await AppServices.CurseForge
                    .InstallVersionFileAsync(context.Kind, context.InstanceDir, version, ct)
                    .ConfigureAwait(false)
                : await AppServices.Modrinth
                    .InstallVersionAsync(projectId, context.Kind, context.InstanceDir, version, ct)
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            context.Stopped = true;
            throw;
        }
        catch (Exception ex)
        {
            item.Note = ex.Message;
            context.Report.Failed.Add(item);
            AppServices.Log($"安装前置失败（{fileName}）：{ex.Message}");
            return;
        }

        if (ok)
        {
            context.InstalledFiles.Add(fileName);
            context.Report.Installed.Add(item);
        }
        else
        {
            item.Note = "下载或校验失败";
            context.Report.Failed.Add(item);
        }
    }

    /* ---------------- 解析与兼容性 ---------------- */

    /// <summary>按来源解析依赖项目在版本游戏版本 / 加载器下的最佳文件。</summary>
    private static async Task<DependencyResolution> ResolveVersionAsync(
        string source,
        string projectId,
        string? gameVersion,
        string? loader,
        string? pinnedVersionId,
        CancellationToken ct)
    {
        try
        {
            return string.Equals(NormalizeSource(source), "curseforge", StringComparison.OrdinalIgnoreCase)
                ? await AppServices.CurseForge
                    .ResolveDependencyFileAsync(projectId, gameVersion, loader, ct)
                    .ConfigureAwait(false)
                : await AppServices.Modrinth
                    .ResolveDependencyFileAsync(projectId, gameVersion, loader, pinnedVersionId, ct)
                    .ConfigureAwait(false);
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
                "查询依赖项目失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 从版本列表里挑出版本可用的最佳文件：优先 <paramref name="pinnedVersionId"/> 指定的精确版本，
    /// 其次正式版，再其次测试版 / 预览版。数据里带 game_versions / loaders 时严格过滤，避免在
    /// 版本里塞进不兼容的前置；缺少版本元数据（列表为空）时按「无法判断」放行。
    /// </summary>
    internal static DependencyResolution PickCompatibleVersion(
        IReadOnlyList<ResourceVersion> versions,
        string? gameVersion,
        string? loader,
        string? pinnedVersionId)
    {
        if (versions.Count == 0)
            return new DependencyResolution(null, DependencyResolutionStatus.Missing, "没有可用版本（项目可能已下架）");

        var candidates = versions
            .Where(version => !string.IsNullOrWhiteSpace(version.DownloadUrl)
                              && !string.IsNullOrWhiteSpace(version.FileName))
            .ToList();
        if (candidates.Count == 0)
        {
            return new DependencyResolution(
                null,
                DependencyResolutionStatus.Missing,
                "没有可下载的文件（作者可能禁止第三方分发）");
        }

        // 父版本里写明的精确版本：兼容时优先，不兼容时退回其它兼容版本并留下提示。
        string? pinNote = null;
        if (!string.IsNullOrWhiteSpace(pinnedVersionId))
        {
            var pinned = candidates.FirstOrDefault(version =>
                string.Equals(version.VersionId, pinnedVersionId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (pinned is not null)
            {
                var (pinnedCompatible, pinnedReason) = CheckCompatibility(pinned, gameVersion, loader);
                if (pinnedCompatible) return new DependencyResolution(pinned, DependencyResolutionStatus.Ok, "");
                pinNote = $"指定的 {pinned.VersionNumber} {pinnedReason}，已改用兼容版本";
            }
        }

        var matched = candidates
            .Where(version => CheckCompatibility(version, gameVersion, loader).Compatible)
            .OrderBy(version => VersionTypeRank(version.VersionType))
            .ToList();
        if (matched.Count > 0)
            return new DependencyResolution(matched[0], DependencyResolutionStatus.Ok, pinNote ?? "");

        var wanted = DescribeTarget(gameVersion, loader);
        if (string.IsNullOrWhiteSpace(wanted)) wanted = "当前版本";
        var supported = BuildSupportedText(candidates);
        return new DependencyResolution(
            null,
            DependencyResolutionStatus.Incompatible,
            string.IsNullOrWhiteSpace(supported)
                ? $"没有与 {wanted} 兼容的文件"
                : $"没有与 {wanted} 兼容的文件（项目支持：{supported}）");
    }

    /// <summary>检查版本是否兼容目标游戏版本 / 加载器；版本元数据缺失（列表为空）时按放行处理。</summary>
    internal static (bool Compatible, string Reason) CheckCompatibility(
        ResourceVersion version,
        string? gameVersion,
        string? loader)
    {
        var reasons = new List<string>();

        var targetGame = (gameVersion ?? "").Trim();
        if (targetGame.Length > 0
            && version.GameVersions.Count > 0
            && !version.GameVersions.Any(value =>
                string.Equals(value.Trim(), targetGame, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add($"不支持游戏版本 {targetGame}");
        }

        var targetLoader = NormalizeLoader(loader);
        if (targetLoader is not null
            && version.Loaders.Count > 0
            && !version.Loaders.Any(value =>
                string.Equals(value.Trim(), targetLoader, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add($"不支持加载器 {targetLoader}");
        }

        return (reasons.Count == 0, string.Join("，", reasons));
    }

    private static int VersionTypeRank(string? versionType) => (versionType ?? "").Trim().ToLowerInvariant() switch
    {
        "release" => 0,
        "beta" => 1,
        _ => 2,
    };

    /// <summary>版本加载器归一化：原版 / 空值表示不限制加载器。</summary>
    internal static string? NormalizeLoader(string? loader)
    {
        var text = (loader ?? "").Trim().ToLowerInvariant();
        return text is "" or "vanilla" or "none" or "原版" ? null : text;
    }

    /// <summary>把项目实际支持的游戏版本 / 加载器拼成一句提示。</summary>
    private static string BuildSupportedText(IReadOnlyList<ResourceVersion> versions)
    {
        var versionsText = versions
            .SelectMany(version => version.GameVersions)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();
        var loadersText = versions
            .SelectMany(version => version.Loaders)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var parts = new List<string>();
        if (versionsText.Count > 0) parts.Add(string.Join("、", versionsText));
        if (loadersText.Count > 0) parts.Add(string.Join(" / ", loadersText));
        return string.Join("；", parts);
    }

    private static string DescribeTarget(string? gameVersion, string? loader)
        => string.Join(" / ", new[] { gameVersion, loader }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim()));

    /* ---------------- 名称解析 / 工具 ---------------- */

    /// <summary>更新进度文案；界面回调抛异常时只记日志，不影响安装流程。</summary>
    private static void ReportProgress(Context context, string message)
    {
        try
        {
            context.Progress?.Invoke(message);
        }
        catch (Exception ex)
        {
            AppServices.Log("更新前置安装进度失败：" + ex.Message);
        }
    }

    /// <summary>汇总完成后批量补全项目名称（按来源分别批量查询），失败时保留项目 ID 展示。</summary>
    private static async Task ResolveNamesAsync(Context context, CancellationToken ct)
    {
        var pending = context.Report.AllItems().Where(item => string.IsNullOrWhiteSpace(item.Name)).ToList();
        if (pending.Count == 0) return;

        try
        {
            var modrinthIds = pending
                .Where(item => !item.IsCurseForge)
                .Select(item => item.ProjectId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToList();
            if (modrinthIds.Count > 0)
            {
                var titles = await AppServices.Modrinth.ResolveProjectTitlesAsync(modrinthIds, ct).ConfigureAwait(false);
                foreach (var item in pending)
                {
                    if (titles.TryGetValue(item.ProjectId, out var title) && !string.IsNullOrWhiteSpace(title))
                        item.Name = title;
                }
            }

            var curseForgeIds = pending
                .Where(item => item.IsCurseForge)
                .Select(item => long.TryParse(item.ProjectId, out var id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            if (curseForgeIds.Count > 0 && AppServices.CurseForge.HasApiKey)
            {
                var names = await AppServices.CurseForge
                    .ResolveProjectNamesAsync(curseForgeIds, ct)
                    .ConfigureAwait(false);
                foreach (var item in pending)
                {
                    if (!item.IsCurseForge) continue;
                    if (long.TryParse(item.ProjectId, out var id)
                        && names.TryGetValue(id, out var name)
                        && !string.IsNullOrWhiteSpace(name))
                    {
                        item.Name = name;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            /* 取消时保留项目 ID 展示 */
        }
        catch (Exception ex)
        {
            AppServices.Log("解析前置名称失败：" + ex.Message);
        }
    }

    private static bool MissingCurseForgeKey(string source)
        => string.Equals(NormalizeSource(source), "curseforge", StringComparison.OrdinalIgnoreCase)
           && !AppServices.CurseForge.HasApiKey;

    private static string NormalizeSource(string? source)
        => string.Equals((source ?? "").Trim(), "curseforge", StringComparison.OrdinalIgnoreCase)
            ? "curseforge"
            : "modrinth";

    private static string VisitedKey(string source, string projectId)
        => NormalizeSource(source) + ":" + (projectId ?? "").Trim();

    private static string Describe(string? name, string projectId)
        => string.IsNullOrWhiteSpace(name) ? $"项目 {projectId}" : name!;

    /// <summary>与客户端下载逻辑共用同一套目录约定。</summary>
    private static string TargetDirectory(string instanceDir, string kind)
        => Path.Combine(instanceDir, (kind ?? "").Trim().ToLowerInvariant() switch
        {
            "resourcepack" => "resourcepacks",
            "shader" => "shaderpacks",
            "datapack" => "datapacks",
            "modpack" => "modpacks",
            _ => "mods",
        });

    private static string SafeFileName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? "");
        if (string.IsNullOrWhiteSpace(name)) return "";
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        return name;
    }
}
