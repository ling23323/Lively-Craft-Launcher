using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>版本安装结果（供启动参数组装使用）。</summary>
public sealed class InstallResult
{
    public VersionJson VersionJson { get; init; } = new();
    public string VersionDir { get; init; } = "";
    public string ClientJar { get; init; } = "";
    public string NativesDir { get; init; } = "";
    public string AssetsDir { get; init; } = "";
    public string LibrariesDir { get; init; } = "";
}

/// <summary>
/// 游戏文件安装器：客户端 jar、依赖库、资源索引/资源文件、natives 解压，以及加载器版本准备。
/// </summary>
public sealed class GameInstaller
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly Store _store;
    private readonly JavaService _java;

    public GameInstaller(Store store, JavaService java)
    {
        _store = store;
        _java = java;
    }

    /// <summary>
    /// 下载器进度 → 安装面板文案。单文件阶段（客户端 jar）带上文件内百分比与「已下载/总大小」，
    /// 例如「下载客户端 jar 45%（6.2/23.1 MB）」，避免进度长时间停在 4% 看起来像卡死。
    /// </summary>
    private static string DescribeDownload(DownloadProgress p)
    {
        if (p.FileSize <= 0) return p.Detail;
        var percent = (int)Math.Clamp(Math.Round(p.FileBytes * 100.0 / p.FileSize), 0, 100);
        var done = p.FileBytes / 1024.0 / 1024.0;
        var total = p.FileSize / 1024.0 / 1024.0;
        return $"{p.Detail} {percent}%（{done:0.0}/{total:0.0} MB）";
    }

    /// <summary>
    /// 安装指定版本的完整游戏文件。失败抛出异常（调用方负责转成可读错误）。
    /// <paramref name="baseVersionHint"/> 是调用方已知的原始游戏版本（如版本的 Minecraft 版本），
    /// 用于修复 0.5.0 及更早版本把「合并后 JSON」覆盖写进加载器版本目录、导致继承链丢失的旧安装。
    /// </summary>
    public async Task<InstallResult> InstallAsync(
        string versionId,
        string gameDir,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default,
        string? baseVersionHint = null)
    {
        if (string.IsNullOrWhiteSpace(versionId)) throw new ArgumentException("版本 ID 为空。", nameof(versionId));
        if (!Paths.IsSafeVersionId(versionId))
        {
            throw new InvalidOperationException($"版本号「{versionId}」包含非法字符，无法安装。");
        }

        var settings = _store.Settings;
        var source = settings.DownloadSource;
        var concurrency = settings.MaxConcurrent <= 0 ? 8 : settings.MaxConcurrent;
        var metaDir = Paths.MetaDir;

        progress?.Report(new InstallProgress { Stage = "checking", Detail = $"读取版本 {versionId} 元数据", Percent = 1 });

        var mojang = new MojangClient(source, metaDir, gameDir);
        var json = await mojang.GetVersionJsonAsync(versionId, ct).ConfigureAwait(false);
        var baseVersionId = await mojang.GetBaseVersionIdAsync(versionId, ct).ConfigureAwait(false);
        // 旧版本的加载器目录里可能只留下合并后的 JSON（继承链已丢），此时用调用方给的原始版本作为基础版本，
        // 让客户端 jar / 资源仍然落在原版版本目录，避免重复下载约 25 MB。
        if (string.Equals(baseVersionId, versionId, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(baseVersionHint)
            && Paths.IsSafeVersionId(baseVersionHint)
            && !string.Equals(baseVersionHint, versionId, StringComparison.OrdinalIgnoreCase))
        {
            baseVersionId = baseVersionHint.Trim();
        }
        if (!Paths.IsSafeVersionId(baseVersionId))
        {
            throw new InvalidOperationException($"版本继承链中的版本号「{baseVersionId}」包含非法字符，无法安装。");
        }

        var versionDir = Path.Combine(gameDir, "versions", versionId);
        var librariesDir = Path.Combine(gameDir, "libraries");
        var assetsDir = Path.Combine(gameDir, "assets");
        var nativesDir = Path.Combine(versionDir, "natives");
        Directory.CreateDirectory(versionDir);
        Directory.CreateDirectory(librariesDir);
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(nativesDir);

        string LibraryDest(string relative)
            => Paths.CombineInside(librariesDir, relative)
               ?? throw new InvalidDataException($"依赖库路径非法（指向游戏目录之外）：{relative}");

        // 合并后的版本 JSON 便于离线复用：原版直接写到 versions/<id>/<id>.json；
        // 加载器版本另写成 <id>-merged.json，避免覆盖其自身带 inheritsFrom 的 JSON
        // （否则下次安装会丢失基础版本号，重复下载客户端 jar）。
        var isVanilla = string.Equals(baseVersionId, versionId, StringComparison.OrdinalIgnoreCase);
        var mergedFile = isVanilla ? versionId + ".json" : versionId + "-merged.json";
        var mergedPath = Path.Combine(versionDir, mergedFile);
        // 原版版本目录里的 <id>.json 是官方清单（离线复用、客户端 jar 定位都依赖它）：
        // 已存在时绝不覆盖，只在缺失时补写；同样先写临时文件再原子改名，避免写一半留下坏 JSON。
        if (!isVanilla || !File.Exists(mergedPath))
        {
            var tmpJson = mergedPath + ".tmp";
            try
            {
                MojangClient.WriteJson(tmpJson, json);
                if (File.Exists(tmpJson)) File.Move(tmpJson, mergedPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpJson)) File.Delete(tmpJson); } catch { /* ignore */ }
            }
        }

        var downloader = new Downloader(source, concurrency)
        {
            OnProgress = p => progress?.Report(new InstallProgress
            {
                Stage = "downloading",
                Detail = DescribeDownload(p),
                Percent = p.Percent,
                Speed = p.Speed > 0 ? p.Speed : null,
            }),
        };

        /* 1. 客户端 jar（百分比 2-6） */
        var clientArtifact = json.Downloads?.Client;
        var clientJar = Path.Combine(gameDir, "versions", baseVersionId, baseVersionId + ".jar");
        if (string.IsNullOrEmpty(clientArtifact?.Url))
        {
            // 版本 JSON 没有给出客户端地址：不能伪造兜底 URL（旧实现拼的地址一定是 404）。
            // 文件已存在时直接复用，否则给出可读错误。
            if (!File.Exists(clientJar))
            {
                throw new InvalidOperationException(
                    $"版本 {baseVersionId} 的客户端文件地址缺失，无法下载。请更换下载源后重试，或重新选择该版本。");
            }
        }
        else
        {
            progress?.Report(new InstallProgress { Stage = "downloading", Detail = "下载客户端 jar", Percent = 2 });
            downloader.PercentRange = (2, 6);
            try
            {
                await downloader.RunAsync(new[]
                {
                    new DownloadTask
                    {
                        Url = clientArtifact!.Url,
                        Dest = clientJar,
                        Sha1 = clientArtifact.Sha1,
                        Size = clientArtifact.Size,
                    },
                }, "下载客户端 jar", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 用户取消：原样抛出，由调用方按「已取消」收尾，不能被下面的通用错误包装吞掉。
                throw;
            }
            catch (Exception ex)
            {
                // 客户端 jar 是安装里最先下载的大文件，卡在这里最常见：明确告诉用户可以取消 / 换源重试。
                throw new IOException(
                    $"下载客户端 jar 失败：{ex.Message}{Environment.NewLine}" +
                    "可以点击安装面板的「取消」结束本次安装，再切换下载源（设置 → 下载）或稍后重试；已完成的文件不会重复下载。",
                    ex);
            }
        }
        progress?.Report(new InstallProgress { Stage = "downloading", Detail = "客户端 jar 就绪", Percent = 6 });

        /* 2. 依赖库 + natives 清单（百分比 6-16） */
        progress?.Report(new InstallProgress { Stage = "downloading", Detail = "解析依赖库", Percent = 6 });
        var libraryTasks = new List<DownloadTask>();
        var nativePackages = new List<(Library Library, string ZipPath)>();
        var wantedNative = MojangClient.WantedNativeClassifier;

        foreach (var library in json.Libraries)
        {
            if (!MojangClient.RuleAllows(library.Rules)) continue;
            var artifact = library.Downloads?.Artifact;

            if (!string.IsNullOrEmpty(artifact?.Url))
            {
                var relative = artifact.Path ?? MojangClient.LibraryPathFromName(library.Name);
                libraryTasks.Add(new DownloadTask
                {
                    Url = artifact.Url,
                    Dest = LibraryDest(relative),
                    Sha1 = artifact.Sha1,
                    Size = artifact.Size,
                });
            }
            else if (library.Downloads is null && !string.IsNullOrEmpty(library.Url) && !string.IsNullOrEmpty(library.Name))
            {
                // 极少数旧版本库只有 base url
                var relative = MojangClient.LibraryPathFromName(library.Name);
                libraryTasks.Add(new DownloadTask
                {
                    Url = library.Url!.TrimEnd('/') + "/" + relative,
                    Dest = LibraryDest(relative),
                });
            }

            // 旧版 natives：libraries[].natives + downloads.classifiers
            var nativeKey = MojangClient.NativeKeyForWindows(library);
            if (!string.IsNullOrEmpty(nativeKey)
                && library.Downloads?.Classifiers is { } classifiers
                && classifiers.TryGetValue(nativeKey!, out var nativeArtifact)
                && !string.IsNullOrEmpty(nativeArtifact.Url))
            {
                var relative = nativeArtifact.Path
                               ?? MojangClient.LibraryPathFromName(library.Name).Replace(".jar", $"-{nativeKey}.jar");
                var dest = LibraryDest(relative);
                libraryTasks.Add(new DownloadTask
                {
                    Url = nativeArtifact.Url,
                    Dest = dest,
                    Sha1 = nativeArtifact.Sha1,
                    Size = nativeArtifact.Size,
                    Optional = true,
                });
                nativePackages.Add((library, dest));
            }

            // 1.19+ natives 作为独立库：按架构只选 natives-windows / natives-windows-arm64
            var parts = library.Name.Split(':');
            var classifier = parts.Length > 3 ? parts[3] : null;
            if (string.Equals(classifier, wantedNative, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(artifact?.Url))
            {
                var dest = LibraryDest(artifact.Path ?? MojangClient.LibraryPathFromName(library.Name));
                nativePackages.Add((library, dest));
            }
        }

        if (libraryTasks.Count > 0)
        {
            downloader.PercentRange = (6, 16);
            await downloader.RunAsync(libraryTasks, $"下载依赖库（{libraryTasks.Count}）", ct).ConfigureAwait(false);
        }
        progress?.Report(new InstallProgress { Stage = "downloading", Detail = "依赖库就绪", Percent = 16 });

        /* 3. 资源索引与资源文件（索引 16-18，资源 18-88） */
        var assetIndex = json.AssetIndex;
        if (assetIndex is { Url.Length: > 0, Id.Length: > 0 })
        {
            var indexId = Paths.SafeFolderName(assetIndex.Id, "legacy");
            var indexPath = Paths.CombineInside(Path.Combine(assetsDir, "indexes"), indexId + ".json")
                            ?? throw new InvalidDataException("资源索引路径非法。");
            AssetIndexJson? index = null;

            if (File.Exists(indexPath)
                && (string.IsNullOrEmpty(assetIndex.Sha1)
                    || string.Equals(Downloader.Sha1OfFile(indexPath), assetIndex.Sha1, StringComparison.OrdinalIgnoreCase)))
            {
                index = ReadAssetIndex(indexPath);
            }

            if (index is null)
            {
                progress?.Report(new InstallProgress { Stage = "downloading", Detail = "下载资源索引", Percent = 16 });
                var bytes = await downloader.FetchBytesAsync(assetIndex.Url, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(assetIndex.Sha1)
                    && !string.Equals(Downloader.Sha1OfBytes(bytes), assetIndex.Sha1.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"资源索引「{assetIndex.Id}」校验失败（SHA1 不符），文件可能已损坏，请更换下载源后重试。");
                }
                // 用原子写入，避免中途退出留下半个索引文件
                MojangClient.WriteFile(indexPath, bytes);
                index = ReadAssetIndex(indexPath)
                        ?? throw new InvalidOperationException($"资源索引「{assetIndex.Id}」无法解析，安装已中止。");
            }

            if (index is not null && index.Objects.Count > 0)
            {
                progress?.Report(new InstallProgress
                {
                    Stage = "downloading",
                    Detail = $"下载资源文件（{index.Objects.Count}）",
                    Percent = 18,
                });

                var objectsRoot = Path.Combine(assetsDir, "objects");
                var assetTasks = new List<DownloadTask>(index.Objects.Count);
                foreach (var obj in index.Objects.Values)
                {
                    // 资源对象文件名必须是 40 位 SHA1，防止被篡改的索引把文件写到目录之外
                    if (!IsSha1Hex(obj.Hash)) continue;
                    var prefix = obj.Hash[..2];
                    var dest = Paths.CombineInside(objectsRoot, $"{prefix}/{obj.Hash}");
                    if (dest is null) continue;
                    assetTasks.Add(new DownloadTask
                    {
                        Url = $"https://resources.download.minecraft.net/{prefix}/{obj.Hash}",
                        Dest = dest,
                        Sha1 = obj.Hash,
                        Size = obj.Size,
                    });
                }

                if (assetTasks.Count > 0)
                {
                    downloader.PercentRange = (18, 88);
                    await downloader.RunAsync(assetTasks, "下载资源文件", ct).ConfigureAwait(false);
                }
            }

            // 旧版本（1.6 及更早）的虚拟资源目录
            if (index is not null && json.Assets is "virtual" or "map_to_resources")
            {
                progress?.Report(new InstallProgress { Stage = "extracting", Detail = "复制旧版资源", Percent = 89 });
                var targetRoot = json.Assets == "virtual"
                    ? Path.Combine(assetsDir, "virtual", indexId)
                    : Path.Combine(gameDir, "resources");
                CopyLegacyAssets(index, assetsDir, targetRoot);
            }
        }

        /* 4. 解压 natives（百分比 92） */
        progress?.Report(new InstallProgress { Stage = "extracting", Detail = "解压 Natives", Percent = 92 });
        ExtractNatives(nativePackages, nativesDir);

        progress?.Report(new InstallProgress { Stage = "done", Detail = "版本文件就绪", Percent = 100 });

        return new InstallResult
        {
            VersionJson = json,
            VersionDir = versionDir,
            ClientJar = clientJar,
            NativesDir = nativesDir,
            AssetsDir = assetsDir,
            LibrariesDir = librariesDir,
        };
    }

    /// <summary>准备加载器版本（写入 versions/&lt;id&gt;/&lt;id&gt;.json），返回可安装/启动的版本 ID。</summary>
    /// <summary>实例目录名可能带加载器后缀（如 26.4-Fabric 0.20.1），加载器元数据必须用基础游戏版本查询。</summary>
    private static string BaseGameVersion(string? version)
    {
        var text = (version ?? "").Trim();
        if (text.Length == 0) return text;
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d+(?:\.\d+)+$")) return text;
        var match = System.Text.RegularExpressions.Regex.Match(text, @"\d+(?:\.\d+)+");
        return match.Success ? match.Value : text;
    }
    public async Task<string> PrepareLoaderAsync(
        Instance instance,
        string gameDir,
        Action<string>? detail = null,
        CancellationToken ct = default)
    {
        var loader = (instance.Loader ?? "vanilla").Trim().ToLowerInvariant();
        var gameVersion = BaseGameVersion(instance.Version);
        if (string.IsNullOrEmpty(gameVersion)) throw new InvalidOperationException("版本没有指定游戏版本。");

        switch (loader)
        {
            case "fabric":
            case "quilt":
                return await PrepareFabricLikeAsync(loader, instance, gameDir, detail, ct)
                    .ConfigureAwait(false);
            case "forge":
            case "neoforge":
                return await PrepareForgeLikeAsync(loader, instance, gameDir, detail, ct)
                    .ConfigureAwait(false);
            case "optifine":
                // OptiFine 没有稳定可用的自动安装渠道（官方下载页需要人工点击确认），
                // 这里只负责检测本机已安装的 OptiFine 版本配置；找不到时退回原版安装，
                // 由界面提示用户手动运行 OptiFine 安装器，不抛异常。
                return PrepareOptiFine(instance, gameDir, detail);
            default:
                return gameVersion;
        }
    }

    /// <summary>
    /// 准备 OptiFine：OptiFine 安装器会在 &lt;游戏目录&gt;/versions 下生成形如
    /// &lt;mc&gt;-OptiFine_HD_U_xx 的版本配置。找到匹配当前游戏版本的配置就直接使用；
    /// 找不到时返回原版版本号（先按原版安装），不抛异常。
    /// </summary>
    private static string PrepareOptiFine(Instance instance, string gameDir, Action<string>? detail)
    {
        var gameVersion = BaseGameVersion(instance.Version);
        var found = FindOptiFineVersion(gameDir, gameVersion);
        if (found is not null)
        {
            instance.LoaderVersion = found;
            detail?.Invoke($"使用已安装的 OptiFine：{found}");
            return found;
        }

        instance.LoaderVersion = null;
        detail?.Invoke("未检测到已安装的 OptiFine，先按原版安装");
        return gameVersion;
    }

    /// <summary>
    /// 在 versions 目录里查找与指定游戏版本匹配的 OptiFine 版本配置（由 OptiFine 安装器生成）。
    /// 返回版本 ID，找不到返回 null。仅供 OptiFine 使用，供版本页显示提示。
    /// </summary>
    public static string? FindOptiFineVersion(string gameDir, string gameVersion)
    {
        var version = (gameVersion ?? "").Trim();
        if (version.Length == 0) return null;

        var versionsDir = Path.Combine(gameDir, "versions");
        if (!Directory.Exists(versionsDir)) return null;

        try
        {
            var candidates = new List<(string Id, DateTime Time)>();
            foreach (var dir in Directory.EnumerateDirectories(versionsDir))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (id.IndexOf("optifine", StringComparison.OrdinalIgnoreCase) < 0) continue;

                var jsonPath = Path.Combine(dir, id + ".json");
                if (!File.Exists(jsonPath)) continue;

                // 常见命名：1.20.1-OptiFine_HD_U_I6 / OptiFine_1.20.1_HD_U_I6，
                // 也有自定义命名，此时通过版本 JSON 的 inheritsFrom 判断。
                var matches = IdMatchesVersion(id, version) || InheritsFrom(jsonPath, version);
                if (!matches) continue;

                candidates.Add((id, Directory.GetLastWriteTimeUtc(dir)));
            }

            return candidates
                .OrderByDescending(candidate => candidate.Time)
                .Select(candidate => candidate.Id)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static bool InheritsFrom(string jsonPath, string gameVersion)
    {
        var json = MojangClient.ReadJson<VersionJson>(jsonPath);
        return json is not null
               && string.Equals(json.InheritsFrom, gameVersion, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>版本目录名里是否包含完整的游戏版本号（避免 1.8 误匹配 1.8.9）。</summary>
    private static bool IdMatchesVersion(string id, string version)
    {
        var index = id.IndexOf(version, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var beforeOk = index == 0 || (!char.IsDigit(id[index - 1]) && id[index - 1] != '.');
            var end = index + version.Length;
            var afterOk = end >= id.Length || (!char.IsDigit(id[end]) && id[end] != '.');
            if (beforeOk && afterOk) return true;
            index = id.IndexOf(version, index + 1, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private async Task<string> PrepareFabricLikeAsync(
        string kind,
        Instance instance,
        string gameDir,
        Action<string>? detail,
        CancellationToken ct)
    {
        var gameVersion = BaseGameVersion(instance.Version);
        var loaderVersion = instance.LoaderVersion;
        // 这里只拼官方元数据地址：下载时由 Downloader 按「设置 → 下载」的下载源选择候选地址，
        // Fabric 元数据在 BMCLAPI 源下会映射到 bmclapi2.bangbang93.com/fabric-meta
        //（见 Downloader.MirrorLoaderMeta），官方地址不可达时也能查询 / 安装 / 启动。
        var metaBase = kind == "fabric" ? "https://meta.fabricmc.net/v2" : "https://meta.quiltmc.org/v3";
        // 元数据查询也走用户设置的下载源，与安装其他文件保持一致
        var downloader = new Downloader(_store.Settings.DownloadSource, 1);

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            detail?.Invoke($"查询 {kind} 加载器版本");
            var bytes = await downloader
                .FetchLoaderMetaAsync($"{metaBase}/versions/loader/{Uri.EscapeDataString(gameVersion)}", ct)
                .ConfigureAwait(false);
            using var doc = JsonDocument.Parse(bytes);
            string? firstAny = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("loader", out var loaderElement)) continue;
                var version = loaderElement.TryGetProperty("version", out var v) ? v.GetString() : null;
                if (string.IsNullOrEmpty(version)) continue;
                firstAny ??= version;
                var stable = !loaderElement.TryGetProperty("stable", out var stableElement)
                             || stableElement.ValueKind != JsonValueKind.False;
                if (stable)
                {
                    loaderVersion = version;
                    break;
                }
            }
            loaderVersion ??= firstAny;
        }

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            throw new InvalidOperationException($"{kind} 没有适配 {gameVersion} 的加载器版本。");
        }

        // 远端返回的版本号要拼进目录/版本 ID，先规范化并校验，避免被写入任意路径
        loaderVersion = (loaderVersion ?? "").Trim();
        if (!Paths.IsSafeVersionId(loaderVersion))
        {
            throw new InvalidOperationException($"{kind} 返回的加载器版本号「{loaderVersion}」不合法，无法安装。");
        }

        var id = kind == "fabric"
            ? $"fabric-loader-{loaderVersion}-{gameVersion}"
            : $"quilt-loader-{loaderVersion}-{gameVersion}";
        if (!Paths.IsSafeVersionId(id))
        {
            throw new InvalidOperationException($"{kind} 版本 ID「{id}」不合法（可能过长），无法安装。");
        }
        var versionDir = Path.Combine(gameDir, "versions", id);
        var jsonPath = Path.Combine(versionDir, id + ".json");

        if (!File.Exists(jsonPath))
        {
            detail?.Invoke($"下载 {kind} 版本配置");
            var url = $"{metaBase}/versions/loader/{Uri.EscapeDataString(gameVersion)}/{Uri.EscapeDataString(loaderVersion!)}/profile/json";
            // 走加载器元数据入口：下载源为 bmclapi 时自动换成 BMCLAPI 的 Fabric 镜像并回退官方
            var bytes = await downloader.FetchLoaderMetaAsync(url, ct).ConfigureAwait(false);
            var node = JsonNode.Parse(bytes) as JsonObject ?? new JsonObject();
            node["id"] = id;
            Directory.CreateDirectory(versionDir);
            File.WriteAllText(jsonPath, node.ToJsonString(JsonOptions));
        }

        instance.LoaderVersion = loaderVersion;
        return id;
    }

    private async Task<string> PrepareForgeLikeAsync(
        string kind,
        Instance instance,
        string gameDir,
        Action<string>? detail,
        CancellationToken ct)
    {
        var gameVersion = BaseGameVersion(instance.Version);
        var loaderVersion = instance.LoaderVersion;
        // 元数据/安装器下载也走用户设置的下载源，与安装其他文件保持一致
        var downloader = new Downloader(_store.Settings.DownloadSource, 1);

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            detail?.Invoke($"查询 {kind} 版本");
            if (kind == "forge")
            {
                var bytes = await downloader
                    .FetchLoaderMetaAsync("https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", ct)
                    .ConfigureAwait(false);
                using var doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.TryGetProperty("promos", out var promos))
                {
                    foreach (var suffix in new[] { "-recommended", "-latest" })
                    {
                        if (promos.TryGetProperty(gameVersion + suffix, out var value)
                            && value.GetString() is { Length: > 0 } version)
                        {
                            loaderVersion = version;
                            break;
                        }
                    }
                }
            }
            else
            {
                void ApplyVersions(IEnumerable<string> versions)
                {
                    var prefix = gameVersion.StartsWith("1.", StringComparison.Ordinal)
                        ? gameVersion[2..]
                        : gameVersion;
                    string? last = null;
                    string? lastAny = null;
                    foreach (var version in versions)
                    {
                        if (string.IsNullOrEmpty(version)) continue;
                        lastAny = version;
                        if (version.StartsWith(prefix + ".", StringComparison.Ordinal)) last = version;
                    }
                    loaderVersion = last ?? lastAny;
                }

                try
                {
                    var bytes = await downloader
                        .FetchLoaderMetaAsync("https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge", ct)
                        .ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(bytes);
                    if (doc.RootElement.TryGetProperty("versions", out var versionsElement)
                        && versionsElement.ValueKind == JsonValueKind.Array)
                    {
                        ApplyVersions(versionsElement.EnumerateArray()
                            .Select(element => element.GetString())
                            .Where(version => !string.IsNullOrEmpty(version))
                            .Select(version => version!));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    detail?.Invoke("官方 NeoForge 版本接口不可用，改用 BMCLAPI 镜像");
                    var bytes = await downloader
                        .FetchBytesAsync("https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/maven-metadata.xml", ct)
                        .ConfigureAwait(false);
                    var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(bytes));
                    ApplyVersions(xml.Descendants("version").Select(node => node.Value));
                }
            }
        }

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            throw new InvalidOperationException($"{kind} 没有适配 {gameVersion} 的版本。");
        }

        // 远端返回的版本号要拼进目录/版本 ID，先规范化并校验，避免被写入任意路径
        loaderVersion = (loaderVersion ?? "").Trim();
        if (!Paths.IsSafeVersionId(loaderVersion))
        {
            throw new InvalidOperationException($"{kind} 返回的版本号「{loaderVersion}」不合法，无法安装。");
        }
        instance.LoaderVersion = loaderVersion;

        var versionId = kind == "forge"
            ? $"{gameVersion}-forge-{loaderVersion}"
            : $"neoforge-{loaderVersion}";
        if (!Paths.IsSafeVersionId(versionId))
        {
            throw new InvalidOperationException($"{kind} 版本 ID「{versionId}」不合法（可能过长），无法安装。");
        }
        var existing = FindInstalledLoaderVersion(gameDir, kind, gameVersion, loaderVersion!);
        if (existing is not null) return existing;
        if (File.Exists(Path.Combine(gameDir, "versions", versionId, versionId + ".json"))) return versionId;

        var java = _java.Prefer(JavaService.RequiredMajor(gameVersion),
            string.IsNullOrWhiteSpace(_store.Settings.JavaPath) ? null : _store.Settings.JavaPath);
        if (java is null)
        {
            throw new InvalidOperationException($"安装 {kind} 需要可用的 Java，但当前没有检测到 Java，请在设置中指定。");
        }

        var installerUrl = kind == "forge"
            ? $"https://maven.minecraftforge.net/net/minecraftforge/forge/{gameVersion}-{loaderVersion}/forge-{gameVersion}-{loaderVersion}-installer.jar"
            : $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{loaderVersion}/neoforge-{loaderVersion}-installer.jar";
        var installerDir = Path.Combine(gameDir, "installers");
        Directory.CreateDirectory(installerDir);
        var installerPath = Path.Combine(installerDir, Path.GetFileName(new Uri(installerUrl).AbsolutePath));

        detail?.Invoke($"下载 {kind} 安装器");
        byte[] installerBytes;
        try
        {
            installerBytes = await downloader.FetchBytesAsync(installerUrl, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && kind == "neoforge")
        {
            detail?.Invoke("官方 NeoForge 安装器下载失败，改用 BMCLAPI 镜像");
            var mirrorUrl = installerUrl.Replace("https://maven.neoforged.net/releases/",
                "https://bmclapi2.bangbang93.com/maven/", StringComparison.Ordinal);
            installerBytes = await downloader.FetchBytesAsync(mirrorUrl, ct).ConfigureAwait(false);
        }
        await File.WriteAllBytesAsync(installerPath, installerBytes, ct).ConfigureAwait(false);

        detail?.Invoke($"运行 {kind} 安装器（可能需要几分钟）");
        EnsureLauncherProfiles(gameDir);
        try
        {
            RunInstaller(java.Path, installerPath, gameDir, detail, ct);
        }
        catch (Exception ex) when (kind == "neoforge" && ex is not OperationCanceledException)
        {
            detail?.Invoke("官方 NeoForge 源安装失败，改用 BMCLAPI 镜像重试");
            RunInstaller(java.Path, installerPath, gameDir, detail, ct, "https://bmclapi2.bangbang93.com/maven");
        }

        var found = FindInstalledLoaderVersion(gameDir, kind, gameVersion, loaderVersion!)
                    ?? throw new InvalidOperationException($"{kind} 安装器没有生成版本文件，请查看日志或改用原版/Fabric。");
        return found;
    }

    /// <summary>
    /// Forge / NeoForge 安装器要求目标游戏目录里有 launcher_profiles.json，
    /// 否则会直接报 “you need to run the launcher first”。这里写入一个最小可用的启动器档案文件；
    /// 已存在时绝不覆盖用户现有内容。
    /// </summary>
    private static void EnsureLauncherProfiles(string gameDir)
    {
        try
        {
            Directory.CreateDirectory(gameDir);
            var path = Path.Combine(gameDir, "launcher_profiles.json");
            if (File.Exists(path)) return;
            const string json = """
            {
              "profiles": {},
              "settings": {
                "enableSnapshots": false,
                "keepLauncherOpen": false,
                "showGameLog": false,
                "showMenu": false,
                "soundOn": false
              },
              "version": 3
            }
            """;
            File.WriteAllText(path, json);
            AppServices.Log("已创建 launcher_profiles.json（Forge/NeoForge 安装器需要）。");
        }
        catch (Exception ex)
        {
            AppServices.Log("创建 launcher_profiles.json 失败：" + ex.Message);
        }
    }

    private static void RunInstaller(string javaPath, string installerPath, string gameDir, Action<string>? detail, CancellationToken ct, string? mirror = null)
    {
        var startInfo = new ProcessStartInfo(javaPath)
        {
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-jar");
        startInfo.ArgumentList.Add(installerPath);
        startInfo.ArgumentList.Add("--installClient");
        startInfo.ArgumentList.Add(gameDir);
        if (!string.IsNullOrWhiteSpace(mirror))
        {
            startInfo.ArgumentList.Add("--mirror");
            startInfo.ArgumentList.Add(mirror);
        }
        // 安装器会在 java.io.tmpdir 下创建临时目录；重定向到可写目录，避免系统 TEMP 权限/沙箱限制
        var tempDir = Path.Combine(gameDir, "installers", "tmp");
        Directory.CreateDirectory(tempDir);
        startInfo.ArgumentList.Insert(0, $"-Djava.io.tmpdir={tempDir}");
        startInfo.Environment["TEMP"] = tempDir;
        startInfo.Environment["TMP"] = tempDir;
        startInfo.Environment["JAVA_TOOL_OPTIONS"] = "";

        var exitCode = int.MinValue;
        try
        {
            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) detail?.Invoke(e.Data.Trim());
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) detail?.Invoke(e.Data.Trim());
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // 轮询等待而不是一次性阻塞 10 分钟：取消请求能及时结束安装器进程
            var deadline = Environment.TickCount64 + 10 * 60 * 1000;
            while (!process.WaitForExit(250))
            {
                if (ct.IsCancellationRequested)
                {
                    KillQuietly(process);
                    ct.ThrowIfCancellationRequested();
                }
                if (Environment.TickCount64 > deadline)
                {
                    KillQuietly(process);
                    throw new TimeoutException("加载器安装器执行超时（10 分钟），请检查网络或改用手动安装。");
                }
            }
            // 参数为空的 WaitForExit 会等异步输出回调处理完，避免日志丢行
            process.WaitForExit();
            exitCode = process.ExitCode;
            if (exitCode != 0)
            {
                throw new InvalidOperationException(
                    $"加载器安装器执行失败（退出码 {exitCode}），请查看日志，或改用原版/Fabric。");
            }
        }
        finally
        {
            // 安装成功后清理安装器 jar 与临时目录，避免占用磁盘（失败时保留安装器便于排查）
            if (exitCode == 0)
            {
                try
                {
                    File.Delete(installerPath);
                }
                catch
                {
                    /* ignore */
                }
            }
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    /// <summary>尽力结束安装器进程树（进程已退出或权限不足时忽略）。</summary>
    private static void KillQuietly(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            /* ignore */
        }
    }

    private static string? FindInstalledLoaderVersion(string gameDir, string kind, string gameVersion, string loaderVersion)
    {
        var versionsDir = Path.Combine(gameDir, "versions");
        if (!Directory.Exists(versionsDir)) return null;

        string[] entries;
        try
        {
            entries = Directory.GetDirectories(versionsDir)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Cast<string>()
                .ToArray();
        }
        catch
        {
            return null;
        }

        var candidates = entries
            .Where(name => File.Exists(Path.Combine(versionsDir, name, name + ".json")))
            .Where(name => kind == "forge"
                ? name.StartsWith(gameVersion + "-forge", StringComparison.OrdinalIgnoreCase)
                  || name.StartsWith("forge-" + gameVersion, StringComparison.OrdinalIgnoreCase)
                // NeoForge 的目录名不带游戏版本号，必须同时匹配加载器版本，
                // 否则会把另一个 MC 版本的 NeoForge 当成已安装
                : name.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase)
                  && name.Contains(loaderVersion, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (candidates.Length == 0) return null;
        return candidates.FirstOrDefault(name => name.Contains(loaderVersion, StringComparison.OrdinalIgnoreCase))
               ?? (kind == "forge" ? candidates[^1] : null);
    }

    private static AssetIndexJson? ReadAssetIndex(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<AssetIndexJson>(stream, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void CopyLegacyAssets(AssetIndexJson index, string assetsDir, string targetRoot)
    {
        foreach (var (name, obj) in index.Objects)
        {
            try
            {
                if (!IsSha1Hex(obj.Hash)) continue;
                var target = Paths.CombineInside(targetRoot, name);
                if (target is null || File.Exists(target)) continue;
                var source = Path.Combine(assetsDir, "objects", obj.Hash[..2], obj.Hash);
                if (!File.Exists(source)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);
            }
            catch
            {
                /* 单个资源失败不阻断 */
            }
        }
    }

    /// <summary>是否为 40 位十六进制 SHA1（用于校验资源对象名）。</summary>
    private static bool IsSha1Hex(string? value)
        => value is { Length: 40 } && value.All(Uri.IsHexDigit);

    private static void ExtractNatives(List<(Library Library, string ZipPath)> packages, string nativesDir)
    {
        Directory.CreateDirectory(nativesDir);
        foreach (var (library, zipPath) in packages)
        {
            if (!File.Exists(zipPath)) continue;
            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // 目录
                    var name = entry.FullName.Replace('\\', '/');
                    if (name.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (library.Extract?.Exclude is { } excludes
                        && excludes.Any(ex => !string.IsNullOrEmpty(ex)
                                              && name.StartsWith(ex, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    var target = Path.Combine(nativesDir, entry.Name);
                    try
                    {
                        entry.ExtractToFile(target, overwrite: true);
                    }
                    catch (Exception ex)
                    {
                        // 单个文件（例如被占用的 dll）失败不阻断，但必须留痕：否则启动时只会看到
                        // 难以定位的 UnsatisfiedLinkError。
                        AppServices.Log(
                            $"解压 natives 文件失败（{Path.GetFileName(zipPath)} → {entry.FullName}）：{ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                // 单个 natives 包解压失败不阻断，同样记录包名与异常便于排查缺 DLL 的启动崩溃。
                AppServices.Log($"解压 natives 包失败（{Path.GetFileName(zipPath)}）：{ex.Message}");
            }
        }

        // 新版版本 JSON 使用 -Djava.library.path=${natives_directory}/java，需要把 DLL 汇总到 java 子目录。
        try
        {
            var javaDir = Path.Combine(nativesDir, "java");
            Directory.CreateDirectory(javaDir);
            foreach (var dll in Directory.EnumerateFiles(nativesDir, "*.dll", SearchOption.AllDirectories))
            {
                var target = Path.Combine(javaDir, Path.GetFileName(dll));
                if (!File.Exists(target)) File.Copy(dll, target, overwrite: true);
            }
        }
        catch
        {
            /* 汇总失败不阻断，游戏可能仍可通过其它路径加载 */
        }
    }
}
