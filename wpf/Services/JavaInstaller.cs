using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>从 Adoptium API 解析出的一条 Windows x64 JDK 安装包信息。</summary>
internal sealed record JavaAsset(string ReleaseName, string Semver, string Link, long Size, string? Sha256);

/// <summary>
/// 从 Eclipse Adoptium（Temurin）下载 Windows x64 JDK，并解压到启动器数据目录下的 java 文件夹。
/// 只下载 zip 安装包并用 <see cref="ZipFile"/> 解压，不依赖外部解压工具，也不引入第三方包。
/// </summary>
public sealed class JavaInstaller
{
    private static string UserAgent => Downloader.UserAgent;

    /// <summary>HttpClient 整体超时（需求约定 10 分钟）。</summary>
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromMinutes(10);

    /// <summary>下载安装是串行操作，避免多个设置页同时解压同一个目录。</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly HttpClient Client = CreateClient();

    /// <summary>Java 安装根目录：&lt;数据根&gt;/java，与 JavaService.Candidates 的扫描根一致。</summary>
    public static string JavaDir => Path.Combine(Paths.Root, "java");

    /// <summary>
    /// 下载并安装指定主版本的 Adoptium JDK。进度文字通过 <paramref name="progress"/> 回报，
    /// 失败时抛出带中文说明的异常（取消时抛 <see cref="OperationCanceledException"/>）。
    /// </summary>
    public async Task<JavaRuntime> InstallAsync(int major, IProgress<string>? progress, CancellationToken ct)
    {
        if (major < 8 || major > 99)
        {
            throw new ArgumentOutOfRangeException(nameof(major), "Java 主版本号应在 8 到 99 之间。");
        }

        if (!await Gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            Report(progress, "已有一个 Java 安装任务在进行，等待它完成…");
            await Gate.WaitAsync(ct).ConfigureAwait(false);
        }

        string? zipPath = null;
        try
        {
            Directory.CreateDirectory(JavaDir);
            AppServices.Log($"开始下载 Java {major}（Eclipse Adoptium Temurin）");
            Report(progress, $"正在获取 Java {major} 的下载信息…");

            var asset = await FetchAssetAsync(major, ct).ConfigureAwait(false);
            var releaseDir = Path.Combine(JavaDir, SafeName(asset.ReleaseName));
            var installedExe = Path.Combine(releaseDir, "bin", "java.exe");
            if (File.Exists(installedExe))
            {
                Report(progress, $"Java {major} 已安装，直接使用现有文件。");
                return Describe(installedExe, asset, major);
            }

            zipPath = Path.Combine(
                JavaDir,
                $".{SafeName(asset.ReleaseName)}-{Guid.NewGuid().ToString("N")[..8]}.zip");

            Report(progress, $"开始下载 {asset.ReleaseName}…");
            var sha256 = await DownloadAsync(asset, zipPath, progress, ct).ConfigureAwait(false);
            VerifyChecksum(asset, sha256);

            ct.ThrowIfCancellationRequested();
            Report(progress, "解压中…");
            var javaExe = Extract(zipPath, releaseDir, ct);

            var runtime = Describe(javaExe, asset, major);
            Report(progress, $"Java {runtime.Major} 安装完成。");
            AppServices.Log($"Java 安装完成：{runtime.Path}");
            return runtime;
        }
        catch (OperationCanceledException)
        {
            AppServices.Log($"Java {major} 安装已取消。");
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"Java {major} 安装失败：{ex.Message}");
            if (ex is IOException) throw;
            throw new IOException($"安装 Java {major} 失败：{ex.Message}", ex);
        }
        finally
        {
            Gate.Release();
            if (!string.IsNullOrEmpty(zipPath)) TryDeleteFile(zipPath);
        }
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = 4,
        };
        var client = new HttpClient(handler) { Timeout = HttpTimeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    // ---------- Adoptium API ----------

    /// <summary>
    /// 依次尝试 latest 与 feature_releases/ga 两个端点，取第一个可用的 Windows x64 JDK zip。
    /// 任一端点失败（网络、HTTP 状态、JSON 结构）都会继续尝试下一个。
    /// </summary>
    private static async Task<JavaAsset> FetchAssetAsync(int major, CancellationToken ct)
    {
        var endpoints = new[]
        {
            $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?os=windows&arch=x64&image_type=jdk",
            $"https://api.adoptium.net/v3/assets/feature_releases/{major}/ga?os=windows&arch=x64&image_type=jdk&page_size=1",
        };

        var failures = new List<string>();
        foreach (var endpoint in endpoints)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var response = await Client
                    .GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    failures.Add($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                    continue;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                var asset = ParseAsset(document.RootElement);
                if (asset is not null) return await PreferMirrorAsync(asset, major, ct).ConfigureAwait(false);
                failures.Add("返回内容中没有可用的 Windows x64 JDK 压缩包");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException)
            {
                failures.Add(ex.Message);
            }
        }

        throw new IOException(
            $"获取 Java {major} 下载信息失败：{string.Join("；", failures)}。请检查网络/代理后重试，或在「设置 → 启动」里导入本地 JDK（也可手动安装后选择 java.exe）。");
    }

    /// <summary>优先使用国内 Adoptium 镜像（TUNA / 华为云），HEAD 探测可用才替换，失败保留 GitHub 原链接。</summary>
    private static async Task<JavaAsset> PreferMirrorAsync(JavaAsset asset, int major, CancellationToken ct)
    {
        string file;
        try
        {
            file = Path.GetFileName(new Uri(asset.Link).AbsolutePath);
        }
        catch
        {
            return asset;
        }
        if (string.IsNullOrWhiteSpace(file)) return asset;
        var candidates = new[]
        {
            $"https://mirrors.tuna.tsinghua.edu.cn/Adoptium/{major}/jdk/x64/windows/{file}",
            $"https://mirrors.huaweicloud.com/adoptium/{major}/jdk/x64/windows/{file}",
        };
        foreach (var link in candidates)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                using var request = new HttpRequestMessage(HttpMethod.Head, link);
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) continue;
                var length = response.Content.Headers.ContentLength ?? 0;
                if (length is > 1_000_000 or 0)
                {
                    AppServices.Log($"Java 下载使用镜像：{link}");
                    return new JavaAsset(asset.ReleaseName, asset.Semver, link, length > 0 ? length : asset.Size, asset.Sha256);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                /* 镜像不可用就继续下一个 */
            }
        }
        return asset;
    }
    /// <summary>解析 v3 assets 返回值（数组），取第一个带 zip 安装包的条目。</summary>
    private static JavaAsset? ParseAsset(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) return null;

        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("binary", out var binary) || binary.ValueKind != JsonValueKind.Object) continue;
            if (!binary.TryGetProperty("package", out var package) || package.ValueKind != JsonValueKind.Object) continue;
            if (!package.TryGetProperty("link", out var linkElement)) continue;

            var link = linkElement.GetString();
            if (string.IsNullOrWhiteSpace(link)) continue;
            if (!link.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

            var releaseName = item.TryGetProperty("release_name", out var releaseElement)
                ? releaseElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(releaseName))
            {
                releaseName = package.TryGetProperty("name", out var nameElement)
                    ? Path.GetFileNameWithoutExtension(nameElement.GetString() ?? "")
                    : null;
            }
            if (string.IsNullOrWhiteSpace(releaseName)) releaseName = "jdk";

            var semver = "";
            if (item.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Object)
            {
                semver = version.TryGetProperty("semver", out var semverElement)
                    ? semverElement.GetString() ?? ""
                    : "";
            }

            long size = 0;
            if (package.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsedSize))
            {
                size = parsedSize;
            }

            var sha256 = package.TryGetProperty("checksum", out var checksumElement)
                ? checksumElement.GetString()
                : null;

            return new JavaAsset(releaseName!, semver, link, size, sha256);
        }

        return null;
    }

    // ---------- 下载 ----------

    private static async Task<string> DownloadAsync(
        JavaAsset asset,
        string destination,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        // HttpClient.Timeout 只覆盖到响应头；响应体读取用独立超时兜住「下载中途僵死」。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HttpTimeout);
        var token = timeout.Token;

        try
        {
            using var response = await Client
                .GetAsync(asset.Link, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new IOException($"下载安装包失败：HTTP {(int)response.StatusCode} {response.ReasonPhrase}。");
            }

            var total = response.Content.Headers.ContentLength ?? asset.Size;
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var file = new FileStream(
                destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long received = 0;
            var lastTicks = Environment.TickCount64;
            var lastPercent = -1;

            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                if (read <= 0) break;
                await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                received += read;

                var now = Environment.TickCount64;
                if (total > 0)
                {
                    var percent = (int)Math.Min(100, received * 100 / total);
                    if (percent != lastPercent && (percent >= 100 || now - lastTicks >= 200))
                    {
                        lastPercent = percent;
                        lastTicks = now;
                        Report(progress, $"下载中 {percent}%（{Megabytes(received)} / {Megabytes(total)} MB）");
                    }
                }
                else if (now - lastTicks >= 500)
                {
                    lastTicks = now;
                    Report(progress, $"下载中… 已下载 {Megabytes(received)} MB");
                }
            }

            await file.FlushAsync(token).ConfigureAwait(false);
            Report(progress, $"下载完成（{Megabytes(received)} MB），正在校验…");
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new IOException("下载安装包超时（10 分钟），请检查网络后重试。", ex);
        }
    }

    private static void VerifyChecksum(JavaAsset asset, string actualSha256)
    {
        var expected = asset.Sha256?.Trim();
        // Adoptium 的 checksum 是 SHA-256（64 位十六进制）；格式不符时跳过校验，不阻塞安装。
        if (string.IsNullOrEmpty(expected) || expected.Length != 64) return;
        if (!string.Equals(expected, actualSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"安装包校验失败（期望 SHA-256 {expected}，实际 {actualSha256}），文件可能损坏，请重试。");
        }
    }

    // ---------- 解压 ----------

    /// <summary>把 zip 解压到临时目录，再把带 bin\java.exe 的 JDK 根目录整体改名为 &lt;java&gt;/&lt;release_name&gt;。</summary>
    private static string Extract(string zipPath, string releaseDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tempDir = Path.Combine(JavaDir, $".extract-{Guid.NewGuid().ToString("N")[..8]}");
        try
        {
            Directory.CreateDirectory(tempDir);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, tempDir, overwriteFiles: true);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"解压 Java 安装包失败：压缩包可能已损坏（{ex.Message}）。", ex);
            }

            ct.ThrowIfCancellationRequested();
            var javaExe = Directory
                .EnumerateFiles(tempDir, "java.exe", SearchOption.AllDirectories)
                .FirstOrDefault(path => string.Equals(
                    Path.GetFileName(Path.GetDirectoryName(path)), "bin", StringComparison.OrdinalIgnoreCase));
            if (javaExe is null)
            {
                throw new InvalidDataException("解压后的安装包中没有找到 bin\\java.exe，安装包可能不完整。");
            }

            var home = Path.GetDirectoryName(Path.GetDirectoryName(javaExe));
            if (string.IsNullOrEmpty(home))
            {
                throw new InvalidDataException("无法确定 Java 安装目录。");
            }

            try
            {
                if (Directory.Exists(releaseDir)) Directory.Delete(releaseDir, recursive: true);

                // Adoptium 的 zip 通常自带一层顶层目录；没有的话临时目录本身就是 JDK 根目录。
                var isTempRoot = string.Equals(
                    home.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    tempDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
                if (isTempRoot)
                {
                    Directory.Move(tempDir, releaseDir);
                    tempDir = ""; // 已整体改名，无需再清理
                }
                else
                {
                    Directory.Move(home, releaseDir);
                }
            }
            catch (IOException ex)
            {
                throw new IOException(
                    $"写入 Java 安装目录失败：{ex.Message}。请关闭正在运行的 Java 或游戏进程后重试。", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException($"没有权限写入 Java 安装目录 {releaseDir}：{ex.Message}", ex);
            }

            var installedExe = Path.Combine(releaseDir, "bin", "java.exe");
            if (!File.Exists(installedExe))
            {
                throw new IOException($"安装完成后没有找到 {installedExe}，请重试。");
            }
            return installedExe;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempDir)) TryDeleteDirectory(tempDir);
        }
    }

    // ---------- 辅助 ----------

    /// <summary>复用 JavaService 的版本/厂商解析，保证与「重新检测」得到的条目一致。</summary>
    private static JavaRuntime Describe(string javaExe, JavaAsset asset, int major)
    {
        var detected = JavaService.Inspect(javaExe);
        if (detected is not null && detected.Major > 0) return detected;

        return new JavaRuntime
        {
            Path = javaExe,
            Version = string.IsNullOrWhiteSpace(asset.Semver) ? asset.ReleaseName : asset.Semver,
            Major = major,
            Vendor = "Eclipse Adoptium",
            Supported = major >= 8,
        };
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            builder.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }
        var text = builder.ToString().Trim().TrimEnd('.');
        return text.Length == 0 ? "jdk" : text;
    }

    private static string Megabytes(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0.0");

    private static void Report(IProgress<string>? progress, string message)
    {
        try
        {
            progress?.Report(message);
        }
        catch
        {
            /* 进度回调失败不影响安装 */
        }
    }

    private static void TryDeleteFile(string path)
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

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            /* ignore */
        }
    }
}
