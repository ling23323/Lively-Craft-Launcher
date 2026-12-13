using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>整合包导出结果。</summary>
public sealed class ModpackExportResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public string Path { get; init; } = "";
    public int IndexedFiles { get; init; }
    public int OverrideFiles { get; init; }
    public List<string> ManualFiles { get; init; } = new();
}

/// <summary>
/// 把版本导出为 Modrinth 整合包（.mrpack）：
/// mods / resourcepacks / shaderpacks 中能在 Modrinth 找到的文件写入 modrinth.index.json，
/// 找不到的连同 config、options.txt 一起放进 overrides/，保证导入后仍可用。
/// </summary>
public static class ModpackExporter
{
    private static string UserAgent => Downloader.UserAgent;

    private static readonly HttpClient Http = CreateClient();

    private static readonly (string Folder, string Pattern, string TargetPrefix)[] ContentFolders =
    {
        ("mods", "*.jar", "mods"),
        ("resourcepacks", "*.zip", "resourcepacks"),
        ("shaderpacks", "*.zip", "shaderpacks"),
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    private sealed class ModrinthFile
    {
        public string Url { get; init; } = "";
        public string FileName { get; init; } = "";
        public long? Size { get; init; }
        public string Sha1 { get; init; } = "";
    }

    public static async Task<ModpackExportResult> ExportAsync(
        Store store,
        Instance instance,
        string outputPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var instanceDir = BackupService.InstanceDir(store, instance);
            if (!Directory.Exists(instanceDir))
            {
                return new ModpackExportResult { Ok = false, Error = "版本目录不存在：" + instanceDir };
            }
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return new ModpackExportResult { Ok = false, Error = "导出路径为空。" };
            }

            progress?.Report("扫描版本内容…");
            var contentFiles = new List<(string Relative, string FullPath)>();
            foreach (var (folder, pattern, prefix) in ContentFolders)
            {
                var directory = Path.Combine(instanceDir, folder);
                if (!Directory.Exists(directory)) continue;
                foreach (var file in Directory.EnumerateFiles(directory, pattern))
                {
                    var name = Path.GetFileName(file);
                    if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) continue;
                    contentFiles.Add(($"{prefix}/{name}", file));
                }
            }

            progress?.Report("计算文件指纹…");
            // 整合包的 mods / resourcepacks 动辄上百 MB：哈希必须放到线程池里算，
            // 否则会阻塞调用方（通常是 UI 线程）直到所有文件读完。
            var (sha1ByFile, sha512ByFile) = await Task.Run(() =>
            {
                var sha1Result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var sha512Result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (relative, fullPath) in contentFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    // Modrinth 索引要求同时给出 sha1 与 sha512，一次读盘算完两种哈希。
                    var hashes = HashFile(fullPath);
                    if (hashes is null) continue;
                    sha1Result[relative] = hashes.Value.Sha1;
                    sha512Result[relative] = hashes.Value.Sha512;
                }
                return (sha1Result, sha512Result);
            }, ct).ConfigureAwait(false);
            var hashByFile = new Dictionary<string, string>(sha1ByFile, StringComparer.OrdinalIgnoreCase);

            progress?.Report("查询 Modrinth 文件信息…");
            var resolved = await LookupAsync(hashByFile.Values.ToList(), ct).ConfigureAwait(false);

            var indexed = new List<object>();
            var overrideFiles = new List<(string Relative, string FullPath)>();
            var manual = new List<string>();
            foreach (var (relative, fullPath) in contentFiles)
            {
                if (!sha1ByFile.TryGetValue(relative, out var sha1)
                    || !sha512ByFile.TryGetValue(relative, out var sha512)) continue;
                var size = new FileInfo(fullPath).Length;
                if (resolved.TryGetValue(sha1, out var info)
                    && !string.IsNullOrWhiteSpace(info.Url)
                    && string.Equals(info.Sha1, sha1, StringComparison.OrdinalIgnoreCase))
                {
                    indexed.Add(new
                    {
                        path = relative,
                        hashes = new { sha1, sha512 },
                        downloads = new[] { info.Url },
                        fileSize = size,
                        env = new { client = "required", server = "required" },
                    });
                }
                else
                {
                    overrideFiles.Add((relative, fullPath));
                    manual.Add(relative);
                }
            }

            var dependencies = new Dictionary<string, string>
            {
                ["minecraft"] = instance.Version,
            };
            var loaderKey = (instance.Loader ?? "").ToLowerInvariant() switch
            {
                "fabric" => "fabric-loader",
                "quilt" => "quilt-loader",
                "forge" => "forge",
                "neoforge" => "neoforge",
                _ => null,
            };
            if (loaderKey is not null && !string.IsNullOrWhiteSpace(instance.LoaderVersion))
            {
                dependencies[loaderKey] = instance.LoaderVersion!;
            }
            else if (loaderKey is not null)
            {
                manual.Add($"加载器版本未知（{loaderKey}），导入时请手动选择");
            }

            // config / options.txt 等用户配置也放进 overrides
            AddOverrideDirectory(instanceDir, "config", overrideFiles);
            AddOverrideDirectory(instanceDir, "defaultconfigs", overrideFiles);
            var optionsPath = Path.Combine(instanceDir, "options.txt");
            if (File.Exists(optionsPath)) overrideFiles.Add(("options.txt", optionsPath));

            var index = new
            {
                formatVersion = 1,
                game = "minecraft",
                versionId = string.IsNullOrWhiteSpace(instance.LoaderVersion)
                    ? "1.0.0"
                    : $"1.0.0-{instance.LoaderVersion}",
                name = string.IsNullOrWhiteSpace(instance.Name) ? "版本整合包" : instance.Name,
                summary = $"{instance.Version} · {instance.Loader} 由 Lively Craft Launcher 导出",
                files = indexed,
                dependencies,
            };
            var indexJson = JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true });

            progress?.Report("写入整合包…");
            var directoryPath = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(directoryPath)) Directory.CreateDirectory(directoryPath);
            if (File.Exists(outputPath)) File.Delete(outputPath);

            using (var zip = ZipFile.Open(outputPath, ZipArchiveMode.Create))
            {
                var indexEntry = zip.CreateEntry("modrinth.index.json", CompressionLevel.Optimal);
                await using (var stream = indexEntry.Open())
                await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(indexJson).ConfigureAwait(false);
                }

                foreach (var (relative, fullPath) in overrideFiles)
                {
                    try
                    {
                        zip.CreateEntryFromFile(fullPath, "overrides/" + relative.Replace('\\', '/'), CompressionLevel.Fastest);
                    }
                    catch (Exception ex)
                    {
                        AppServices.Log($"整合包导出跳过文件 {relative}：{ex.Message}");
                    }
                }
            }

            AppServices.Log($"整合包导出完成：{outputPath}（Modrinth 文件 {indexed.Count}，覆盖文件 {overrideFiles.Count}）");
            return new ModpackExportResult
            {
                Ok = true,
                Path = outputPath,
                IndexedFiles = indexed.Count,
                OverrideFiles = overrideFiles.Count,
                ManualFiles = manual,
            };
        }
        catch (OperationCanceledException)
        {
            return new ModpackExportResult { Ok = false, Error = "导出已取消。" };
        }
        catch (Exception ex)
        {
            AppServices.Log("导出整合包失败：" + ex);
            return new ModpackExportResult { Ok = false, Error = ex.Message };
        }
    }

    private static void AddOverrideDirectory(string instanceDir, string folder, List<(string Relative, string FullPath)> target)
    {
        var directory = Path.Combine(instanceDir, folder);
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(instanceDir, file).Replace('\\', '/');
                if (target.Any(item => string.Equals(item.Relative, relative, StringComparison.OrdinalIgnoreCase))) continue;
                target.Add((relative, file));
            }
        }
        catch (Exception ex)
        {
            AppServices.Log($"读取 {folder} 目录失败：{ex.Message}");
        }
    }

    /// <summary>批量用 SHA1 查询 Modrinth 版本信息（POST /version_files）。</summary>
    private static async Task<Dictionary<string, ModrinthFile>> LookupAsync(
        IReadOnlyList<string> sha1s,
        CancellationToken ct)
    {
        var result = new Dictionary<string, ModrinthFile>(StringComparer.OrdinalIgnoreCase);
        if (sha1s.Count == 0) return result;

        try
        {
            var body = JsonSerializer.Serialize(new { hashes = sha1s, algorithm = "sha1" });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync($"{ModrinthClient.Api}/version_files", content, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                AppServices.Log($"查询 Modrinth 文件信息失败：HTTP {(int)response.StatusCode}");
                return result;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object) continue;
                if (!property.Value.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) continue;

                foreach (var file in files.EnumerateArray())
                {
                    var fileSha1 = ReadSha1(file);
                    if (string.IsNullOrEmpty(fileSha1)
                        || !string.Equals(fileSha1, property.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var url = GetString(file, "url");
                    var fileName = GetString(file, "filename");
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    result[property.Name] = new ModrinthFile
                    {
                        Url = url,
                        FileName = fileName,
                        Sha1 = fileSha1,
                        Size = file.TryGetProperty("size", out var size) && size.TryGetInt64(out var length) ? length : null,
                    };
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log("查询 Modrinth 文件信息失败：" + ex.Message);
        }
        return result;
    }

    /// <summary>一次读盘同时计算文件的 SHA1 与 SHA512（Modrinth 索引要求两种哈希）；读取失败返回 null。</summary>
    private static (string Sha1, string Sha512)? HashFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                sha1.AppendData(buffer, 0, read);
                sha512.AppendData(buffer, 0, read);
            }
            return (
                Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant(),
                Convert.ToHexString(sha512.GetHashAndReset()).ToLowerInvariant());
        }
        catch
        {
            return null;
        }
    }

    private static string ReadSha1(JsonElement file)
    {
        if (!file.TryGetProperty("hashes", out var hashes) || hashes.ValueKind != JsonValueKind.Object) return "";
        return hashes.TryGetProperty("sha1", out var sha1) && sha1.ValueKind == JsonValueKind.String
            ? sha1.GetString() ?? ""
            : "";
    }

    private static string GetString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}

public sealed class ModpackExportOptions
{
    public bool IncludeMods { get; set; } = true;
    public bool IncludeResourcePacks { get; set; } = true;
    public bool IncludeShaderPacks { get; set; } = true;
}
