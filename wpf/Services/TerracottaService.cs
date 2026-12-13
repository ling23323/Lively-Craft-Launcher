using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LivelyCraft.Services;

/// <summary>陶瓦（Terracotta）模块的下载结果：成功时带上可执行文件路径与版本号，失败时带可读的中文错误。</summary>
public sealed record TerracottaResult(bool Ok, string ExePath, string Version, string Error);

/// <summary>
/// 陶瓦（Terracotta）联机模块的下载与安装：
/// 从 GitHub Releases 取最新 Windows x64 安装包（约 8 MB 的 tar.gz），接口或下载失败时依次尝试
/// gh-proxy / ghfast 镜像；解压时逐个条目做目录越界校验（防 tar-slip），只落盘普通文件与目录，
/// 符号链接 / 设备文件等一律跳过。启动器只负责下载与配置，不内置该第三方程序。
/// </summary>
public static class TerracottaService
{
    /// <summary>GitHub 最新 Release 接口（Windows x64 包名形如 terracotta-0.4.2-windows-x86_64-pkg.tar.gz）。</summary>
    private const string LatestReleaseApi = "https://api.github.com/repos/burningtnt/Terracotta/releases/latest";

    /// <summary>GitHub 下载镜像前缀：直接拼在原始地址前面（例如 https://gh-proxy.com/https://github.com/...）。</summary>
    private static readonly string[] MirrorPrefixes = { "https://gh-proxy.com/", "https://ghfast.top/" };

    /// <summary>手工下载提示里统一使用的最新 Release 页面。</summary>
    private const string ReleasesPage = "https://github.com/burningtnt/Terracotta/releases";

    /// <summary>压缩包下限 / 上限：太小说明拿到的是错误页，太大说明不是预期的约 8 MB 安装包。</summary>
    private const int MinArchiveBytes = 100 * 1024;
    private const int MaxArchiveBytes = 32 * 1024 * 1024;

    /// <summary>解压后总字节上限：防止异常压缩包解压出超大文件写满磁盘。</summary>
    private const long MaxExtractedBytes = 256L * 1024 * 1024;

    /// <summary>全局共享 HttpClient：避免每次点击都新建连接池；UA 与其它下载保持一致。
    /// 超时由每次请求自己的 CTS 控制（接口 20 秒 / 安装包 5 分钟），慢速网络下载 8 MB 也能完成。</summary>
    private static readonly HttpClient Http = CreateHttpClient();

    /// <summary>GitHub API 小请求的超时。</summary>
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(20);

    /// <summary>安装包下载超时：约 8 MB，国内慢速链路可能要几分钟。</summary>
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    /// <summary>模块安装目录：&lt;数据目录&gt;/terracotta。</summary>
    public static string ModuleDirectory => Path.Combine(Paths.Root, "terracotta");

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
        return client;
    }

    /// <summary>
    /// 递归查找已安装的陶瓦可执行文件：优先文件名含 terracotta（忽略大小写）的 .exe，
    /// 找不到时退回模块目录下的任意 .exe（兼容包内改名 / 子目录存放的情况）；都没有则返回 null。
    /// </summary>
    public static string? FindInstalledExe()
    {
        try
        {
            if (!Directory.Exists(ModuleDirectory)) return null;
            var exes = Directory.EnumerateFiles(ModuleDirectory, "*.exe", SearchOption.AllDirectories)
                .OrderBy(path => (Path.GetFileName(path) ?? "").Contains("terracotta", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return exes.FirstOrDefault();
        }
        catch (Exception ex)
        {
            AppServices.Log("查找已安装的陶瓦模块失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>确保陶瓦模块可用：已安装时直接返回；否则下载、校验、解压并定位可执行文件。
    /// 全程通过 <paramref name="progress"/> 回报中文状态，任何异常都会转成 Error，不会抛到 UI。</summary>
    public static Task<TerracottaResult> EnsureAsync(IProgress<string>? progress = null, CancellationToken ct = default)
        => EnsureCoreAsync(false, progress, ct);

    /// <summary>「重新下载」入口：忽略本机已有模块，强制重新下载并覆盖安装。
    /// 流程与 <see cref="EnsureAsync"/> 完全一致；下载失败时已有模块保持原样。</summary>
    public static Task<TerracottaResult> RedownloadAsync(IProgress<string>? progress = null, CancellationToken ct = default)
        => EnsureCoreAsync(true, progress, ct);

    private static async Task<TerracottaResult> EnsureCoreAsync(bool force, IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            if (!force)
            {
                var installed = FindInstalledExe();
                if (installed is not null)
                {
                    progress?.Report("已检测到陶瓦模块，无需重复下载。");
                    return new TerracottaResult(true, installed, VersionFromPath(installed), "");
                }
            }

            progress?.Report("正在获取陶瓦模块下载信息…");
            var release = await ResolveReleaseAsync(ct).ConfigureAwait(false);
            if (release is null)
            {
                return new TerracottaResult(false, "", "",
                    ManualHint("无法获取陶瓦模块的最新版本信息（网络无法访问 GitHub API）"));
            }

            progress?.Report($"正在下载陶瓦模块 {release.Version}（约 8 MB）…");
            var archive = await DownloadArchiveAsync(release.DownloadUrl, progress, ct).ConfigureAwait(false);

            progress?.Report("正在解压陶瓦模块…");
            var root = ModuleDirectory;
            Directory.CreateDirectory(root);
            ExtractArchive(archive, root, progress, ct);

            var exe = FindInstalledExe();
            if (exe is null)
            {
                return new TerracottaResult(false, "", release.Version,
                    "压缩包中没有找到陶瓦可执行文件。" + ManualHint(""));
            }

            progress?.Report("陶瓦模块已就绪。");
            AppServices.Log($"陶瓦模块已安装：{exe}（{release.Version}）");
            return new TerracottaResult(true, exe, release.Version, "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new TerracottaResult(false, "", "", "下载陶瓦模块已取消。");
        }
        catch (Exception ex)
        {
            // 统一兜底：网络、HTTP、解压（损坏的 tar.gz）等异常都转成可展示的中文错误。
            AppServices.Log("下载陶瓦模块失败：" + ex);
            return new TerracottaResult(false, "", "", ManualHint(ex.Message));
        }
    }

    /// <summary>最新 Release 的最小信息：版本号（tag_name）与 Windows x64 安装包的下载地址。</summary>
    private sealed record ReleaseInfo(string Version, string DownloadUrl);

    /// <summary>请求 GitHub Release 接口解析安装包地址；接口本身失败时同样按镜像前缀重试。</summary>
    private static async Task<ReleaseInfo?> ResolveReleaseAsync(CancellationToken ct)
    {
        Exception? last = null;
        foreach (var candidate in Candidates(LatestReleaseApi))
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                // 接口只是小 JSON：共享 HttpClient 的 60 秒是给安装包用的，这里单独限 20 秒。
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(ApiTimeout);
                var json = await Http.GetStringAsync(candidate, timeout.Token).ConfigureAwait(false);
                var release = ParseRelease(json);
                if (release is not null) return release;
                AppServices.Log($"陶瓦 Release 信息中没有适用的 Windows x64 安装包：{candidate}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                AppServices.Log($"获取陶瓦下载信息失败（{candidate}）：{ex.Message}");
            }
        }
        if (last is not null) AppServices.Log("获取陶瓦下载信息全部失败：" + last.Message);
        return null;
    }

    /// <summary>从 Release JSON 里找 name 含 windows-x86_64 且以 .tar.gz 结尾的资产，返回其下载地址。</summary>
    private static ReleaseInfo? ParseRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var version = root.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String
                ? (tag.GetString() ?? "").Trim()
                : "";
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                var name = asset.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString() ?? ""
                    : "";
                if (!name.Contains("windows-x86_64", StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var url = asset.TryGetProperty("browser_download_url", out var urlElement)
                          && urlElement.ValueKind == JsonValueKind.String
                    ? (urlElement.GetString() ?? "").Trim()
                    : "";
                // 只接受 https 绝对地址：镜像 / 接口被篡改成 http 或相对路径时直接忽略。
                if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps)
                {
                    return new ReleaseInfo(string.IsNullOrWhiteSpace(version) ? "最新版" : version, url);
                }
            }
            return null;
        }
        catch (JsonException ex)
        {
            AppServices.Log("解析陶瓦 Release 信息失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>候选地址：官方地址优先，之后依次是 gh-proxy、ghfast 两个前缀镜像（最多 2 次回退）。</summary>
    private static IEnumerable<string> Candidates(string url)
    {
        yield return url;
        foreach (var prefix in MirrorPrefixes)
        {
            yield return prefix + url;
        }
    }

    /// <summary>下载安装包到内存（约 8 MB）：逐个候选地址尝试，流式读取并回报百分比，校验大小与 gzip 头。</summary>
    private static async Task<byte[]> DownloadArchiveAsync(string url, IProgress<string>? progress, CancellationToken ct)
    {
        Exception? last = null;
        var attempt = 0;
        foreach (var candidate in Candidates(url))
        {
            ct.ThrowIfCancellationRequested();
            attempt++;
            try
            {
                if (attempt > 1) progress?.Report($"官方地址下载失败，正在通过镜像重试（{attempt - 1}/{MirrorPrefixes.Length}）…");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(DownloadTimeout);
                using var response = await Http
                    .GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new IOException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                }

                var total = response.Content.Headers.ContentLength ?? 0;
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                var lastPercent = 0;
                while (true)
                {
                    var read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxArchiveBytes)
                    {
                        throw new InvalidDataException($"下载内容过大（超过 {MaxArchiveBytes / 1024 / 1024} MB），已中止。");
                    }
                    if (total > 0)
                    {
                        var percent = (int)(buffer.Length * 100 / total);
                        if (percent >= lastPercent + 20 && percent < 100)
                        {
                            lastPercent = percent / 20 * 20;
                            progress?.Report($"正在下载陶瓦模块 {lastPercent}%…");
                        }
                    }
                }

                var bytes = buffer.ToArray();
                if (bytes.Length is < MinArchiveBytes or > MaxArchiveBytes)
                {
                    throw new InvalidDataException($"下载内容大小异常（{bytes.Length} 字节），可能不是陶瓦安装包。");
                }
                // gzip 魔数：镜像返回 HTML 错误页 / 半截文件时直接丢弃，避免解压出坏程序。
                if (bytes[0] != 0x1F || bytes[1] != 0x8B)
                {
                    throw new InvalidDataException("下载内容不是 gzip 压缩包（可能拿到的是镜像的错误页面）。");
                }
                return bytes;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // 不是调用方取消：按超时处理，继续尝试下一个镜像。
                last = new TimeoutException("下载超时（网络较慢或该地址被拦截）");
                AppServices.Log($"下载陶瓦模块超时（{candidate}）");
            }
            catch (Exception ex)
            {
                last = ex;
                AppServices.Log($"下载陶瓦模块失败（{candidate}）：{ex.Message}");
            }
        }
        throw new IOException(last?.Message ?? "下载陶瓦模块失败。", last);
    }

    /// <summary>
    /// 解压 tar.gz：每个条目先经 <see cref="Paths.CombineInside"/> 把名字解析到模块目录内，
    /// 绝对路径 / 含 .. / 解析后越界的条目跳过并写日志；只创建目录与普通文件，其余类型一律跳过。
    /// </summary>
    private static void ExtractArchive(byte[] archive, string root, IProgress<string>? progress, CancellationToken ct)
    {
        using var gzip = new GZipStream(new MemoryStream(archive, writable: false), CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        var files = 0;
        var extractedBytes = 0L;
        TarEntry? entry;
        while ((entry = reader.GetNextEntry()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            // 逐条目校验落盘路径：这是 tar-slip 防护的核心，绝不直接 Path.Combine。
            var target = Paths.CombineInside(root, entry.Name);
            if (target is null)
            {
                AppServices.Log($"陶瓦压缩包包含越界条目，已跳过：{entry.Name}");
                continue;
            }

            if (entry.EntryType is TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                // 符号链接 / 硬链接 / 设备文件等一律不落盘：启动器只需要普通 .exe 及其依赖。
                AppServices.Log($"陶瓦压缩包包含不支持的条目类型（{entry.EntryType}），已跳过：{entry.Name}");
                continue;
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            using var input = entry.DataStream;
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            int read;
            while (input is not null && (read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                extractedBytes += read;
                if (extractedBytes > MaxExtractedBytes)
                {
                    throw new InvalidDataException("压缩包解压后体积异常，已中止解压。");
                }
                output.Write(buffer, 0, read);
            }
            files++;
        }
        progress?.Report($"已解压 {files} 个文件。");
    }

    /// <summary>从已安装路径里猜版本号（文件名通常带 0.4.2）；猜不到时返回空串，调用方据此省略版本展示。</summary>
    private static string VersionFromPath(string exePath)
    {
        try
        {
            var match = Regex.Match(Path.GetFileName(exePath) ?? "", @"\d+\.\d+(?:\.\d+)?");
            return match.Success ? match.Value : "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>拼统一的手工下载提示：自动下载失败时告诉用户去哪里下载、解压到哪、怎么指定程序。</summary>
    private static string ManualHint(string reason)
    {
        var prefix = string.IsNullOrWhiteSpace(reason) ? "" : reason.Trim().TrimEnd('。') + "。";
        return prefix
               + $"可手动从 GitHub Releases（{ReleasesPage}）或 Gitee 镜像下载 Windows x64 版，"
               + $"解压到 {ModuleDirectory} 后点「选择…」指定程序。";
    }
}
