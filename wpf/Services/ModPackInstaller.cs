using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>整合包导入结果：成功 / 失败的下载文件数，以及需要展示给用户的错误摘要。</summary>
public sealed class ModPackInstallResult
{
    /// <summary>下载并写入成功（含原本就完整存在）的文件数。</summary>
    public int Success { get; init; }

    /// <summary>下载或校验失败的文件数。</summary>
    public int Failed { get; init; }

    /// <summary>需要展示的错误摘要；没有问题时为空。</summary>
    public string Error { get; init; } = "";

    public bool Ok => Failed == 0 && string.IsNullOrWhiteSpace(Error);
}

/// <summary>拖拽导入时识别出的整合包类型：无法识别 / Modrinth 的 .mrpack / CurseForge 的整合包 zip。</summary>
public enum PackKind
{
    /// <summary>无法识别（不是 zip、压缩包损坏，或不含已知整合包的标志文件）。</summary>
    Unknown,

    /// <summary>Modrinth 整合包：包内含 modrinth.index.json（扩展名通常是 .mrpack）。</summary>
    ModrinthMrpack,

    /// <summary>CurseForge 整合包：包内含带 minecraft / files 字段的 manifest.json（扩展名通常是 .zip）。</summary>
    CurseForgeZip,
}

/// <summary>
/// Modrinth 整合包（.mrpack）安装器。
/// 读取包内的 modrinth.index.json，按 files[] 的 path / downloads[]（按顺序尝试镜像）/ hashes.sha1
/// 下载并做 SHA1 校验后写到版本目录；client 端标记为 unsupported 的文件（仅服务端）跳过。
/// 再把 overrides/ 与 client-overrides/ 解压到版本目录，完成后同步 instance.ModCount 并保存配置。
/// </summary>
public static class ModPackInstaller
{
    private const int MaxConcurrent = 4;
    private static string UserAgent => Downloader.UserAgent;

    /// <summary>单次读取的空闲超时：超过该时间没有收到数据视为僵死连接。</summary>
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(30);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    private sealed class PackFile
    {
        public string Path { get; init; } = "";

        /// <summary>按顺序尝试的下载地址（downloads[] 里的全部镜像）。</summary>
        public List<string> Urls { get; init; } = new();

        public string Sha1 { get; init; } = "";
    }

    /// <summary>导入一个 .mrpack 到指定版本，返回成功 / 失败文件数。</summary>
    public static async Task<ModPackInstallResult> InstallAsync(
        Store store,
        Instance instance,
        string mrpackPath,
        CancellationToken ct = default)
    {
        var errors = new List<string>();
        var success = 0;
        var failed = 0;
        try
        {
            if (string.IsNullOrWhiteSpace(mrpackPath) || !File.Exists(mrpackPath))
            {
                return new ModPackInstallResult { Error = "找不到整合包文件。" };
            }

            ZipArchive archive;
            try
            {
                archive = ZipFile.OpenRead(mrpackPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return new ModPackInstallResult { Error = "无法打开整合包，不是有效的 .mrpack 文件：" + ex.Message };
            }

            using (archive)
            {
                var index = FindIndex(archive);
                if (index is null)
                {
                    return new ModPackInstallResult { Error = "不是有效的 Modrinth 整合包：缺少 modrinth.index.json。" };
                }

                var (indexEntry, rootPrefix) = index.Value;
                var instanceDir = BackupService.InstanceDir(store, instance);
                Directory.CreateDirectory(instanceDir);

                List<PackFile> files;
                try
                {
                    files = ReadIndex(indexEntry);
                }
                catch (JsonException ex)
                {
                    return new ModPackInstallResult { Error = "modrinth.index.json 解析失败：" + ex.Message };
                }

                if (files.Count == 0) errors.Add("整合包没有客户端可下载的文件。");

                using (var limiter = new SemaphoreSlim(MaxConcurrent))
                {
                    var tasks = files.Select(async file =>
                    {
                        await limiter.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            await DownloadAsync(instanceDir, file, ct).ConfigureAwait(false);
                            Interlocked.Increment(ref success);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref failed);
                            lock (errors) errors.Add($"{file.Path}：{ex.Message}");
                            AppServices.Log($"整合包文件导入失败（{file.Path}）：{ex.Message}");
                        }
                        finally
                        {
                            limiter.Release();
                        }
                    }).ToArray();
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }

                // overrides 先解压、client-overrides 后解压，后者可以覆盖前者。
                var overrides = ExtractOverrides(archive, instanceDir, rootPrefix, errors);

                instance.ModCount = CountMods(instanceDir);
                store.Save();

                AppServices.Log($"整合包导入完成：{Path.GetFileName(mrpackPath)} → {instanceDir}"
                                + $"（成功 {success}，失败 {failed}，覆盖文件 {overrides}）");

                var error = errors.Count == 0
                    ? ""
                    : errors.Count <= 4
                        ? string.Join("；", errors)
                        : string.Join("；", errors.Take(4)) + $"；等 {errors.Count} 条问题";
                return new ModPackInstallResult { Success = success, Failed = failed, Error = error };
            }
        }
        catch (OperationCanceledException)
        {
            return new ModPackInstallResult { Success = success, Failed = failed, Error = "导入已取消。" };
        }
        catch (Exception ex)
        {
            AppServices.Log($"整合包导入失败（{mrpackPath}）：{ex.Message}");
            return new ModPackInstallResult { Success = success, Failed = failed, Error = "导入失败：" + ex.Message };
        }
    }

    /// <summary>
    /// 按压缩包内容判断整合包类型：含 modrinth.index.json（任意层级）视为 Modrinth 整合包；
    /// 含带 minecraft / files 字段的 manifest.json 视为 CurseForge 整合包；
    /// 打不开（不是 zip / 文件被占用 / 内容损坏）或两者都不满足时返回 Unknown，不向调用方抛异常。
    /// </summary>
    public static PackKind DetectKind(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return PackKind.Unknown;
            using var archive = ZipFile.OpenRead(path);

            // Modrinth 整合包的标志文件可能在根目录，也可能在某一层子目录里。
            if (FindIndex(archive) is not null) return PackKind.ModrinthMrpack;

            // CurseForge 整合包的 manifest.json 一定含 minecraft 或 files 字段；
            // 普通资源包 / 光影包的 zip 不带这个文件，据此避免把普通压缩包误判成整合包。
            foreach (var entry in archive.Entries)
            {
                var name = Normalize(entry.FullName);
                if (!IsNamed(name, "manifest.json")) continue;
                try
                {
                    using var stream = entry.Open();
                    using var doc = JsonDocument.Parse(stream);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                    if (doc.RootElement.TryGetProperty("minecraft", out _)
                        || doc.RootElement.TryGetProperty("files", out _))
                    {
                        return PackKind.CurseForgeZip;
                    }
                }
                catch (JsonException)
                {
                    // 同名条目不是合法 JSON：继续检查其它同名条目。
                }
            }
            return PackKind.Unknown;
        }
        catch (Exception)
        {
            // 识别只用于给拖拽导入选路线，失败不应打断 UI 流程：一律按「无法识别」处理。
            return PackKind.Unknown;
        }
    }

    /// <summary>压缩包内路径（已归一化为 /）是否正好指向指定文件名（允许位于任意子目录）。</summary>
    private static bool IsNamed(string normalizedPath, string fileName)
        => string.Equals(normalizedPath, fileName, StringComparison.OrdinalIgnoreCase)
           || normalizedPath.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>在 zip 里找 modrinth.index.json，返回条目与它所在的根目录前缀（标准整合包为空）。</summary>
    private static (ZipArchiveEntry Entry, string RootPrefix)? FindIndex(ZipArchive archive)
    {
        const string indexName = "modrinth.index.json";
        foreach (var entry in archive.Entries)
        {
            var name = Normalize(entry.FullName);
            var index = name.LastIndexOf(indexName, StringComparison.OrdinalIgnoreCase);
            if (index < 0 || index + indexName.Length != name.Length) continue;
            return (entry, name[..index].TrimEnd('/'));
        }
        return null;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    /// <summary>
    /// 解析 modrinth.index.json 的 files[]：收集 downloads[] 里的全部镜像地址，
    /// 跳过 env.client 为 unsupported（仅服务端）的文件。
    /// </summary>
    private static List<PackFile> ReadIndex(ZipArchiveEntry indexEntry)
    {
        var result = new List<PackFile>();
        using var stream = indexEntry.Open();
        using var doc = JsonDocument.Parse(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
        if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return result;

        var serverOnly = 0;
        foreach (var item in files.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var path = GetString(item, "path");
            if (string.IsNullOrWhiteSpace(path)) continue;

            // env.client=unsupported 表示该文件只用于服务端，装进客户端反而会报错。
            if (item.TryGetProperty("env", out var env)
                && env.ValueKind == JsonValueKind.Object
                && string.Equals(GetString(env, "client"), "unsupported", StringComparison.OrdinalIgnoreCase))
            {
                serverOnly++;
                continue;
            }

            var urls = new List<string>();
            if (item.TryGetProperty("downloads", out var downloads) && downloads.ValueKind == JsonValueKind.Array)
            {
                foreach (var candidate in downloads.EnumerateArray())
                {
                    if (candidate.ValueKind == JsonValueKind.String
                        && candidate.GetString() is { Length: > 0 } value
                        && !urls.Contains(value, StringComparer.OrdinalIgnoreCase))
                    {
                        urls.Add(value);
                    }
                }
            }

            var sha1 = "";
            if (item.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Object)
            {
                sha1 = GetString(hashes, "sha1");
            }

            result.Add(new PackFile { Path = path, Urls = urls, Sha1 = sha1 });
        }

        if (serverOnly > 0) AppServices.Log($"整合包有 {serverOnly} 个仅服务端文件（env.client=unsupported），客户端已跳过。");
        return result;
    }

    /// <summary>下载单个文件；已存在且 SHA1 一致时直接跳过。多个镜像按顺序尝试。</summary>
    private static async Task DownloadAsync(string instanceDir, PackFile file, CancellationToken ct)
    {
        var target = ResolveSafePath(instanceDir, file.Path)
                     ?? throw new InvalidDataException("文件路径非法（指向版本目录之外）。");

        if (!string.IsNullOrWhiteSpace(file.Sha1)
            && File.Exists(target)
            && string.Equals(Downloader.Sha1OfFile(target), file.Sha1, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (file.Urls.Count == 0) throw new InvalidDataException("整合包没有给出下载地址。");

        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await DownloadToFileAsync(file.Urls, target, file.Sha1, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 依次尝试 downloads[] 里的镜像：流式下载到临时文件，边下边算 SHA1，校验通过后再改名到目标路径；
    /// 每个地址带少量重试。
    /// </summary>
    private static async Task DownloadToFileAsync(IReadOnlyList<string> urls, string target, string? sha1, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var url in urls)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var tmp = target + $".part-{Guid.NewGuid().ToString("N")[..8]}";
                try
                {
                    var actual = await FetchToFileAsync(url, tmp, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(sha1)
                        && !string.Equals(actual, sha1, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"SHA1 校验失败（期望 {sha1}，实际 {actual}）");
                    }
                    File.Move(tmp, target, overwrite: true);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    TryDelete(tmp);
                    await Task.Delay(400 * (attempt + 1), ct).ConfigureAwait(false);
                }
            }
        }
        throw new IOException($"下载失败：{string.Join("、", urls)}（{last?.Message ?? "网络错误"}）", last);
    }

    private static async Task<string> FetchToFileAsync(string url, string dest, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buffer = new byte[81920];
        while (true)
        {
            var read = await ReadWithIdleTimeoutAsync(source, buffer, ct).ConfigureAwait(false);
            if (read <= 0) break;
            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
        }
        await file.FlushAsync(ct).ConfigureAwait(false);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// 读取时带空闲超时：ResponseHeadersRead 下 HttpClient.Timeout 不覆盖响应体读取，
    /// 需要自己检测「连接建立后长时间没有数据」的僵死连接。
    /// </summary>
    private static async Task<int> ReadWithIdleTimeoutAsync(Stream source, byte[] buffer, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(IdleReadTimeout);
        try
        {
            return await source.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"下载数据超时（{(int)IdleReadTimeout.TotalSeconds} 秒没有收到数据）。");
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
            /* ignore */
        }
    }

    /// <summary>解压 overrides/ 与 client-overrides/，返回解压的文件数。</summary>
    private static int ExtractOverrides(ZipArchive archive, string instanceDir, string rootPrefix, List<string> errors)
    {
        var count = 0;
        var basePrefix = rootPrefix.Length == 0 ? "" : rootPrefix + "/";
        foreach (var folder in new[] { "overrides/", "client-overrides/" })
        {
            var prefix = basePrefix + folder;
            foreach (var entry in archive.Entries)
            {
                var name = Normalize(entry.FullName);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                var relative = name[prefix.Length..];
                if (relative.Length == 0 || relative.EndsWith('/')) continue;

                var target = ResolveSafePath(instanceDir, relative);
                if (target is null) continue;

                try
                {
                    var dir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    entry.ExtractToFile(target, overwrite: true);
                    count++;
                }
                catch (Exception ex)
                {
                    errors.Add($"覆盖文件 {relative} 解压失败：{ex.Message}");
                }
            }
        }
        return count;
    }

    /// <summary>把压缩包内的相对路径安全地解析到版本目录下，越界时返回 null。</summary>
    private static string? ResolveSafePath(string instanceDir, string relative)
    {
        var normalized = Normalize(relative);
        if (normalized.Length == 0) return null;
        var root = Path.GetFullPath(instanceDir);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        return target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? target : null;
    }

    /// <summary>mods 目录里启用中的 .jar 数量。</summary>
    private static int CountMods(string instanceDir)
    {
        try
        {
            var dir = Path.Combine(instanceDir, "mods");
            if (!Directory.Exists(dir)) return 0;
            return Directory.EnumerateFiles(dir).Count(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return 0;
        }
    }

    private static string GetString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
