using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace LivelyCraft.Services;

/// <summary>单个下载任务。Sha1/Size 用于跳过已存在的完整文件与校验下载结果。</summary>
public sealed class DownloadTask
{
    public string Url { get; init; } = "";
    public string Dest { get; init; } = "";
    public string? Sha1 { get; init; }
    public long? Size { get; init; }
    /// <summary>可选文件：失败时只记录日志，不中断整体下载。</summary>
    public bool Optional { get; init; }
}

/// <summary>下载进度快照（由 <see cref="Downloader"/> 节流后回调）。</summary>
public sealed class DownloadProgress
{
    public int Current { get; init; }
    public int Total { get; init; }
    public long Bytes { get; init; }
    /// <summary>字节/秒。</summary>
    public double Speed { get; init; }
    public string Detail { get; init; } = "";
    public double Percent { get; init; }
    /// <summary>当前文件已接收字节；只有单文件阶段（例如客户端 jar）会填充，多文件阶段为 0。</summary>
    public long FileBytes { get; init; }
    /// <summary>当前文件总字节（响应头 / 清单里的期望大小）；未知时为 0。用于显示「x/y MB」。</summary>
    public long FileSize { get; init; }
}

/// <summary>
/// 带镜像回退、重试、SHA1 校验与进度节流的文件下载器。
/// 镜像规则：bmclapi 把官方域名替换为 bmclapi2.bangbang93.com，失败后自动回退官方地址；
/// 加载器元数据里 BMCLAPI 只代理 Fabric（meta.fabricmc.net → /fabric-meta），见 <see cref="MirrorLoaderMeta"/>。
/// </summary>
public sealed class Downloader
{
    /// <summary>统一 User-Agent：带真实版本号与联系地址（Mojang / Modrinth 要求可识别调用方）。</summary>
    public static string UserAgent => $"LivelyCraftLauncher/{AppServices.Version} (https://github.com/lively-craft)";

    private static readonly HttpClient Client = CreateClient();

    /// <summary>响应体读取的空闲超时（超过该时间没有收到数据即判定为僵死连接）。</summary>
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 无进展看门狗：下载大文件（如客户端 jar）时，如果连续这么久没有收到任何新字节，
    /// 说明镜像只发心跳 / 连接已僵死，主动中止本次尝试并换源重试，避免安装进度长时间卡在同一格。
    /// </summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(45);

    /// <summary>BMCLAPI 镜像根地址（官方域名 → bmclapi2.bangbang93.com）。</summary>
    private const string BmclapiBase = "https://bmclapi2.bangbang93.com";

    /// <summary>
    /// BMCLAPI 的 Fabric 元数据镜像根：官方 <c>https://meta.fabricmc.net/v2/...</c> 对应
    /// <c>https://bmclapi2.bangbang93.com/fabric-meta/v2/...</c>
    /// （versions/game、versions/loader、versions/installer 等所有 /v2 接口都按前缀映射）。
    /// </summary>
    public const string FabricMetaMirrorBase = BmclapiBase + "/fabric-meta";

    /// <summary>Fabric 官方元数据根地址（不带结尾斜杠，便于前缀判断）。</summary>
    private const string FabricMetaOfficialBase = "https://meta.fabricmc.net";

    private readonly string _source;
    private readonly int _concurrency;
    private readonly object _reportLock = new();

    private long _bytes;
    private long _startedTicks;
    private long _lastReportTicks;

    // 单文件阶段的文件内进度：让「下载客户端 jar」在 2-6% 区间内平滑走完，而不是整个文件一动不动。
    private long _fileBytes;
    private long _fileTotal;
    private bool _singleFileBatch;

    // 限速状态：所有 Downloader 版本共用同一个 1 秒窗口，并发下载时总带宽也不会超过设置值。
    private static readonly object ThrottleLock = new();
    private static long _throttleWindowStart;
    private static long _throttleWindowBytes;

    /// <summary>
    /// 下载限速（KB/s，0 表示不限速）。每次读数据时实时读取设置，
    /// 因此在下载过程中调整限速也会立即生效。
    /// </summary>
    public static int SpeedLimitKb
    {
        get
        {
            try
            {
                return Math.Max(0, AppServices.Store.Settings.SpeedLimitKb);
            }
            catch
            {
                // 设置尚未初始化时按不限速处理
                return 0;
            }
        }
    }

    /// <summary>
    /// 是否对已存在的文件做 SHA1 完整性校验（设置里的「校验文件完整性」）。关闭时只按大小跳过。
    /// </summary>
    public static bool VerifyExistingFiles
    {
        get
        {
            try
            {
                return AppServices.Store.Settings.VerifyFiles;
            }
            catch
            {
                return false;
            }
        }
    }

    public Downloader(string? source, int concurrency = 8)
    {
        _source = string.IsNullOrWhiteSpace(source) ? "official" : source.Trim();
        _concurrency = Math.Clamp(concurrency, 1, 64);
    }

    /// <summary>本下载器在整体进度中占用的百分比区间（例如资源文件占 18-88）。</summary>
    public (double From, double To) PercentRange { get; set; } = (0, 100);
    public Action<DownloadProgress>? OnProgress { get; set; }

    internal static HttpClient Http => Client;

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            MaxConnectionsPerServer = 32,
        };
        // HttpClient.Timeout 只约束「拿到响应头」，设置成 60 秒即可；响应体读取另有
        // IdleReadTimeout 与 StallTimeout 两道超时，慢速但仍在传输的连接不会被误杀。
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /// <summary>把官方地址映射为镜像地址（source 不是 bmclapi 时原样返回）。</summary>
    public static string Mirror(string url, string? source)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (!string.Equals(source, "bmclapi", StringComparison.OrdinalIgnoreCase)) return url;
        // NeoForge 的版本列表 API 不在 /maven 代理范围内，保持官方地址，避免先请求 404 再回退。
        if (url.Contains("maven.neoforged.net/api/", StringComparison.OrdinalIgnoreCase)) return url;
        var mirrored = url
            .Replace("https://piston-meta.mojang.com", BmclapiBase, StringComparison.OrdinalIgnoreCase)
            .Replace("https://libraries.minecraft.net/", BmclapiBase + "/maven/", StringComparison.OrdinalIgnoreCase)
            .Replace("https://resources.download.minecraft.net/", BmclapiBase + "/assets/", StringComparison.OrdinalIgnoreCase)
            .Replace("https://piston-data.mojang.com/", BmclapiBase + "/", StringComparison.OrdinalIgnoreCase)
            .Replace("https://launchermeta.mojang.com/", BmclapiBase + "/", StringComparison.OrdinalIgnoreCase)
            // Fabric 加载器库：BMCLAPI 的 /maven 同时代理 maven.fabricmc.net 的依赖（与 HMCL 的规则一致），
            // 否则 Fabric 元数据能查到、库文件仍然下不动，国内网络下依旧装不上。
            .Replace("https://maven.fabricmc.net/", BmclapiBase + "/maven/", StringComparison.OrdinalIgnoreCase)
            // Forge / NeoForge 的安装器与依赖库同样走 BMCLAPI 的 /maven 代理（与 HMCL 规则一致），
            // 否则国内网络下加载器元数据能查、安装器 jar 与库文件仍然下不动。
            .Replace("https://maven.minecraftforge.net/", BmclapiBase + "/maven/", StringComparison.OrdinalIgnoreCase)
            .Replace("https://maven.neoforged.net/releases/", BmclapiBase + "/maven/", StringComparison.OrdinalIgnoreCase)
            .Replace("https://maven.neoforged.net/", BmclapiBase + "/maven/", StringComparison.OrdinalIgnoreCase);
        // 依赖库 / 资源 / 版本 JSON 之外，加载器元数据也有各自的前缀规则
        return MirrorLoaderMeta(mirrored, "bmclapi");
    }

    /// <summary>
    /// 加载器元数据地址的镜像映射：BMCLAPI 目前只代理 Fabric 元数据
    /// （<c>meta.fabricmc.net/v2/...</c> → <c>bmclapi2.bangbang93.com/fabric-meta/v2/...</c>）；
    /// Quilt / Forge / NeoForge 的元数据没有可靠的 BMCLAPI 路径，保持官方地址。
    /// 非 bmclapi 源原样返回；方法幂等（已经是镜像地址时不再改写）。
    /// </summary>
    public static string MirrorLoaderMeta(string url, string? source)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (!string.Equals(source, "bmclapi", StringComparison.OrdinalIgnoreCase)) return url;
        var prefix = FabricMetaOfficialBase + "/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return url;
        return FabricMetaMirrorBase + "/" + url[prefix.Length..];
    }

    /// <summary>
    /// 识别加载器元数据接口并返回加载器名（Fabric / Quilt / Forge / NeoForge）；不是元数据接口时返回 null。
    /// 只覆盖小型 JSON 元数据，不包括 Forge / NeoForge 安装器 jar（下载安装器失败时仍用通用错误文案）。
    /// </summary>
    private static string? LoaderMetaName(string url)
    {
        if (url.Contains("meta.fabricmc.net", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/fabric-meta/", StringComparison.OrdinalIgnoreCase))
        {
            return "Fabric";
        }
        if (url.Contains("meta.quiltmc.org", StringComparison.OrdinalIgnoreCase)) return "Quilt";
        if (url.Contains("promotions_slim.json", StringComparison.OrdinalIgnoreCase)) return "Forge";
        if (url.Contains("maven.neoforged.net/api/", StringComparison.OrdinalIgnoreCase)) return "NeoForge";
        return null;
    }

    /// <summary>
    /// 统一的下载失败异常：加载器元数据给出可操作的中文提示（站点域名 + 检查网络 / 切换
    /// BMCLAPI 镜像 / 稍后重试 + 最后一次异常），其余地址保持原来的「下载失败：url（原因）」格式，
    /// 调用方按 <see cref="IOException"/> 捕获的方式不受影响。
    /// </summary>
    private static IOException CreateDownloadException(string url, Exception? last, bool loaderMetaHint = false)
    {
        var loader = LoaderMetaName(url);
        if (loader is null && !loaderMetaHint)
        {
            return new IOException($"下载失败：{url}（{last?.Message ?? "网络错误"}）", last);
        }

        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
        // BMCLAPI 是否真的能镜像该地址：只有 Fabric 元数据在 bmclapi 源下会被改写
        var mirrorAvailable = !string.Equals(
            MirrorLoaderMeta(url, "bmclapi"), url, StringComparison.OrdinalIgnoreCase);
        var name = string.IsNullOrEmpty(loader) ? "加载器" : loader;
        // 第一行必须能独立说明「出了什么事 + 怎么办」：启动失败报告窗口只展示错误文本的第一行，
        // 后面的细节（请求地址 / 最后一次异常）用于安装页与日志里的进一步排查。
        var firstLine = mirrorAvailable
            ? $"获取 {name} 加载器信息失败：无法访问 {host}。请检查网络连接，或在「设置 → 下载」把下载源切换为「BMCLAPI 镜像」，或稍后重试。"
            : $"获取 {name} 加载器信息失败：无法访问 {host}。请检查网络连接（必要时配置代理），或稍后重试。";
        var message =
            firstLine + Environment.NewLine +
            "这通常是网络无法访问该站点，或该服务暂时不可用。" + Environment.NewLine +
            $"请求地址：{url}" + Environment.NewLine +
            $"最后一次错误：{last?.Message ?? "网络错误"}";
        return new IOException(message, last);
    }

    /// <summary>候选地址：镜像优先，然后回退官方原地址；source 为 auto 时官方优先、失败再换镜像。</summary>
    public static IEnumerable<string> Candidates(string url, string? source)
    {
        if (string.Equals(source, "auto", StringComparison.OrdinalIgnoreCase))
        {
            yield return url;
            var fallback = Mirror(url, "bmclapi");
            if (!string.Equals(fallback, url, StringComparison.OrdinalIgnoreCase)) yield return fallback;
            yield break;
        }

        var mirrored = Mirror(url, source);
        yield return mirrored;
        if (!string.Equals(mirrored, url, StringComparison.OrdinalIgnoreCase)) yield return url;
    }

    public static string Sha1OfBytes(byte[] data) => Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant();

    public static string? Sha1OfFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA1.HashData(stream)).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>拉取小文件（JSON 等）到内存，带镜像回退与重试。</summary>
    public Task<byte[]> FetchBytesAsync(string url, CancellationToken ct = default)
        => FetchBytesCoreAsync(url, ct, loaderMeta: false);

    /// <summary>
    /// 拉取加载器元数据（Fabric / Quilt / Forge / NeoForge 的版本、安装器列表等 JSON）。
    /// 与 <see cref="FetchBytesAsync"/> 共用同一套候选地址策略：bmclapi 源下 Fabric 元数据会自动
    /// 走 <see cref="MirrorLoaderMeta"/>（BMCLAPI 的 /fabric-meta 镜像并回退官方），auto 源先官方后镜像。
    /// 失败时抛出的 <see cref="IOException"/> 带可操作的中文提示，调用方可以直接展示。
    /// 这个入口只是把「加载器元数据」的意图显式化，便于后续接入新的加载器元数据源。
    /// </summary>
    public Task<byte[]> FetchLoaderMetaAsync(string url, CancellationToken ct = default)
        => FetchBytesCoreAsync(url, ct, loaderMeta: true);

    private async Task<byte[]> FetchBytesCoreAsync(string url, CancellationToken ct, bool loaderMeta)
    {
        Exception? last = null;
        foreach (var candidate in Candidates(url, _source))
        {
            var giveUp = false;
            for (var attempt = 0; attempt < 3 && !giveUp; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var response = await Client
                        .GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, ct)
                        .ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw HttpStatusError(response);
                    }

                    // 响应体读取同样要有空闲超时，否则僵死连接会让安装/启动永久卡住
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var buffer = new MemoryStream();
                    var chunk = new byte[81920];
                    while (true)
                    {
                        var read = await ReadWithIdleTimeoutAsync(stream, chunk, ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        buffer.Write(chunk, 0, read);
                        // 32 MB 硬上限：内存缓冲只服务于小 JSON / 清单，超大响应直接中止，避免耗尽内存。
                        if (buffer.Length > 32 * 1024 * 1024)
                        {
                            throw new ResponseTooLargeException(candidate);
                        }
                    }
                    return buffer.ToArray();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (HttpDownloadException ex) when (!ex.Retryable)
                {
                    // 资源不存在/无权限：该地址不再重试，直接换下一个镜像
                    last = ex;
                    giveUp = true;
                }
                catch (ResponseTooLargeException)
                {
                    // 响应体超限不是网络抖动：重试 / 换镜像只会再次超限，直接失败。
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    var wait = (ex as HttpDownloadException)?.RetryAfter
                               ?? TimeSpan.FromMilliseconds(300 * (attempt + 1));
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }
            }
        }
        throw CreateDownloadException(url, last, loaderMeta);
    }

    /// <summary>HTTP 状态异常：不可重试的状态直接失败，可重试的状态带上 Retry-After 等待时间。</summary>
    private sealed class HttpDownloadException : Exception
    {
        public HttpDownloadException(string message, bool retryable, TimeSpan? retryAfter) : base(message)
        {
            Retryable = retryable;
            RetryAfter = retryAfter;
        }

        public bool Retryable { get; }
        public TimeSpan? RetryAfter { get; }
    }

    /// <summary>响应体超过内存上限：属于确定的拒绝（不是网络抖动），不重试、不换镜像，直接向上抛。</summary>
    private sealed class ResponseTooLargeException : IOException
    {
        public ResponseTooLargeException(string url)
            : base($"响应体超过 32 MB 上限，已中止下载：{url}")
        {
        }
    }

    /// <summary>
    /// 非成功状态码 → 下载异常：408/429 与 5xx 可以重试；其余 4xx（400/401/403/404/410 等）
    /// 说明资源不存在或无权限，重试只会浪费时间。
    /// </summary>
    private static HttpDownloadException HttpStatusError(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var retryable = (status is 408 or 429) || status >= 500;
        return new HttpDownloadException(
            $"HTTP {status} {response.ReasonPhrase}",
            retryable,
            retryable ? RetryAfterDelay(response) : null);
    }

    /// <summary>解析 Retry-After 响应头（秒数或 HTTP 日期）；最长等 30 秒，避免被异常值拖住。</summary>
    private static TimeSpan? RetryAfterDelay(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null) return null;
        TimeSpan? delay = header.Delta;
        if (delay is null && header.Date is { } date) delay = date - DateTimeOffset.UtcNow;
        if (delay is not { } value || value <= TimeSpan.Zero) return null;
        return value > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : value;
    }

    /// <summary>
    /// 并发下载一批文件。已存在且大小一致（或 SHA1 一致）的文件会被跳过；
    /// 下载完成后校验大小与 SHA1。可选文件失败只记录，必选文件失败会抛出。
    /// </summary>
    public async Task RunAsync(IReadOnlyList<DownloadTask> tasks, string detail, CancellationToken ct = default)
    {
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _fileBytes, 0);
        Interlocked.Exchange(ref _fileTotal, 0);
        // 单文件批次（客户端 jar 等）：用文件内字节比例驱动百分比，并回报 MB 数。
        _singleFileBatch = tasks.Count == 1;

        if (tasks.Count == 0)
        {
            Report(0, 0, detail, force: true);
            return;
        }

        _startedTicks = Environment.TickCount64;
        _lastReportTicks = 0;
        var completed = 0;
        var index = -1;

        Report(0, tasks.Count, detail, force: true);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var workerCount = Math.Min(_concurrency, tasks.Count);
        var workers = new Task[workerCount];
        for (var w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                while (true)
                {
                    if (linked.IsCancellationRequested) return;
                    var i = Interlocked.Increment(ref index);
                    if (i >= tasks.Count) return;
                    var task = tasks[i];
                    try
                    {
                        await DownloadOneAsync(task, detail, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (!task.Optional)
                        {
                            linked.Cancel();
                            throw;
                        }
                        AppServices.Log($"可选文件下载失败（已跳过）：{Path.GetFileName(task.Dest)} - {ex.Message}");
                    }
                    var done = Interlocked.Increment(ref completed);
                    Report(done, tasks.Count, detail);
                }
            }, linked.Token);
        }

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            Report(Interlocked.CompareExchange(ref completed, 0, 0), tasks.Count, detail, force: true);
        }

        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
    }

    private async Task DownloadOneAsync(DownloadTask task, string detail, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(task.Dest)) throw new ArgumentException("下载目标路径为空。", nameof(task));

        if (File.Exists(task.Dest))
        {
            var length = new FileInfo(task.Dest).Length;
            if (task.Size is > 0 && length == task.Size)
            {
                // 开启完整性校验时，大小一致还要比对 SHA1，损坏文件会被重新下载
                if (!VerifyExistingFiles
                    || string.IsNullOrEmpty(task.Sha1)
                    || string.Equals(Sha1OfFile(task.Dest), task.Sha1, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Add(ref _bytes, length);
                    return;
                }
            }
            if (task.Size is null && !string.IsNullOrEmpty(task.Sha1)
                && string.Equals(Sha1OfFile(task.Dest), task.Sha1, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Add(ref _bytes, length);
                return;
            }
            // 既没有 Size 也没有 SHA1 的任务（Fabric/Quilt 加载器库）：只能按「已存在且非空」跳过，避免每次启动重复下载
            if (task.Size is not > 0 && string.IsNullOrEmpty(task.Sha1) && length > 0)
            {
                AppServices.Log($"跳过已存在且无法校验的文件（调试）：{task.Dest}");
                Interlocked.Add(ref _bytes, length);
                return;
            }
        }

        var dir = Path.GetDirectoryName(task.Dest);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = task.Dest + ".part"; // 固定 .part 便于断点续传与工具页清理
        // 已存在且不小于期望大小的 .part 说明上次其实已经下完（多半卡在校验 / 改名阶段）：
        // 继续用 Range 续传只会拿到 416，下载前先删掉重来。
        if (task.Size is > 0 && File.Exists(tmp) && new FileInfo(tmp).Length >= task.Size)
        {
            TryDelete(tmp);
        }

        try
        {
            var hash = await FetchToFileAsync(task.Url, tmp, detail, task.Size, ct).ConfigureAwait(false);
            var length = new FileInfo(tmp).Length;
            if (task.Size is > 0 && length != task.Size)
            {
                throw new InvalidDataException($"文件大小不符（期望 {task.Size} 字节，实际 {length} 字节）");
            }
            if (!string.IsNullOrEmpty(task.Sha1)
                && !string.Equals(hash, task.Sha1, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"SHA1 校验失败（期望 {task.Sha1}，实际 {hash}）");
            }
            File.Move(tmp, task.Dest, overwrite: true);
            Interlocked.Add(ref _bytes, length);
        }
        catch (OperationCanceledException)
        {
            // 调用方取消也保留 .part：下次启动可以从断点续传，已下载的字节不浪费。
            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or HttpRequestException)
        {
            // 网络 / 超时类失败保留 .part，便于断点续传（与 FetchToFileAsync 内的清理策略一致）。
            // 注意：InvalidDataException 不继承 IOException，会落到下面的分支被删除。
            throw;
        }
        catch
        {
            // SHA1 / 大小校验失败说明 .part 已不可信；不可重试的 4xx 已在 FetchToFileAsync 里删过，这里兜底。
            TryDelete(tmp);
            throw;
        }
    }

    private async Task<string> FetchToFileAsync(string url, string dest, string detail, long? expectedSize, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var candidate in Candidates(url, _source))
        {
            var giveUp = false;
            for (var attempt = 0; attempt < 3 && !giveUp; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await DownloadToFileOnceAsync(candidate, dest, detail, expectedSize, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (HttpDownloadException ex) when (!ex.Retryable)
                {
                    // 资源不存在/无权限：该地址不再重试，直接换下一个镜像
                    TryDelete(dest);
                    last = ex;
                    giveUp = true;
                }
                catch (Exception ex)
                {
                    last = ex;
                    // 网络/超时类失败保留 .part，下次重试或下次启动可从断点续传。
                    var wait = (ex as HttpDownloadException)?.RetryAfter
                               ?? TimeSpan.FromMilliseconds(300 * (attempt + 1));
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }
            }
        }
        throw CreateDownloadException(url, last);
    }

    private async Task<string> DownloadToFileOnceAsync(
        string url,
        string dest,
        string detail,
        long? expectedSize,
        CancellationToken ct)
    {
        // 无进展看门狗：每读到一块数据就把计时器重置为 StallTimeout；超过该时间没有任何新字节
        // （连接僵死 / 镜像只发心跳）就取消本次尝试，外层把它当可重试错误换镜像重试。
        // 它与 ct 链接：调用方主动取消时抛 OperationCanceledException，不会被误判成超时。
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);
        var token = stall.Token;

        try
        {
            // 断点续传：目标 .part 已有数据时用 Range 只请求剩余字节；服务器忽略 Range（200）就从头来。
            var existing = 0L;
            try
            {
                if (File.Exists(dest)) existing = new FileInfo(dest).Length;
            }
            catch
            {
                existing = 0;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            }
            using var response = await Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.OK && existing > 0)
            {
                existing = 0;
            }
            if (!response.IsSuccessStatusCode)
            {
                throw HttpStatusError(response);
            }

            // 单文件阶段才回报文件内进度（多文件并发时各文件的字节数会互相覆盖，没有意义）。
            var trackFile = _singleFileBatch;
            var total = expectedSize is > 0 ? expectedSize.Value : (response.Content.Headers.ContentLength ?? 0) + existing;
            if (trackFile)
            {
                Interlocked.Exchange(ref _fileBytes, existing);
                Interlocked.Exchange(ref _fileTotal, total);
            }

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var file = new FileStream(
                dest, existing > 0 ? FileMode.Append : FileMode.Create,
                FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            // 限速时用小一点的缓冲，限速曲线更平滑（单块最大等待时间更短）
            var limited = SpeedLimitKb > 0;
            var buffer = new byte[limited ? 16 * 1024 : 81920];
            while (true)
            {
                var read = await ReadWithIdleTimeoutAsync(source, buffer, token).ConfigureAwait(false);
                if (read <= 0) break;
                stall.CancelAfter(StallTimeout); // 收到新数据：重置无进展看门狗
                await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                if (existing == 0) sha.AppendData(buffer, 0, read);
                if (trackFile)
                {
                    Interlocked.Add(ref _fileBytes, read);
                    if (total > 0) Report(0, 1, detail);
                }
                await ThrottleAsync(read, token).ConfigureAwait(false);
            }
            await file.FlushAsync(token).ConfigureAwait(false);

            if (existing > 0)
            {
                // 续传时增量哈希不包含已存在的部分：关闭文件后整文件重算 SHA1。
                await file.DisposeAsync().ConfigureAwait(false);
                return await Sha1OfFileAsync(dest, ct).ConfigureAwait(false);
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && stall.IsCancellationRequested)
        {
            // 看门狗触发（不是调用方取消）：抛可重试的 TimeoutException，让外层重试 / 换镜像。
            throw new TimeoutException(
                $"下载 {StallTimeout.TotalSeconds:0} 秒没有收到新数据（连接可能已僵死），已中止本次尝试并准备重试。");
        }
    }

    /// <summary>
    /// 按限速预算等待：把本次读到的字节数记入 1 秒滑动窗口，超前于预算就 sleep 到允许的时刻。
    /// 窗口每秒重置，等待时长有上界，不会因为某次落后而无限累积，也不会持有锁等待。
    /// </summary>
    private static async Task<string> Sha1OfFileAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await System.Security.Cryptography.SHA1.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
    private static async Task ThrottleAsync(int bytes, CancellationToken ct)
    {
        var limit = SpeedLimitKb;
        if (limit <= 0 || bytes <= 0) return;

        var bytesPerSecond = limit * 1024.0;
        double waitMs;
        lock (ThrottleLock)
        {
            var now = Environment.TickCount64;
            var elapsed = now - _throttleWindowStart;
            if (elapsed < 0 || elapsed >= 1000)
            {
                _throttleWindowStart = now;
                _throttleWindowBytes = 0;
                elapsed = 0;
            }
            _throttleWindowBytes += bytes;
            var due = _throttleWindowBytes * 1000.0 / bytesPerSecond;
            waitMs = Math.Clamp(due - elapsed, 0, 1000);
        }

        if (waitMs >= 1)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(waitMs), ct).ConfigureAwait(false);
        }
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

    private void Report(int current, int total, string detail, bool force = false)
    {
        var now = Environment.TickCount64;
        DownloadProgress? snapshot = null;

        lock (_reportLock)
        {
            if (!force && now - _lastReportTicks < 200 && current < total) return;
            _lastReportTicks = now;
            var elapsed = Math.Max(1, now - _startedTicks) / 1000.0;
            var bytes = Interlocked.Read(ref _bytes);
            var fileBytes = Interlocked.Read(ref _fileBytes);
            var fileTotal = Interlocked.Read(ref _fileTotal);
            var ratio = total > 0 ? (double)Math.Min(current, total) / total : 0;
            // 单文件阶段（客户端 jar）：用文件内字节比例驱动百分比，进度条才不会整个文件一动不动。
            if (total == 1 && current == 0 && fileTotal > 0)
            {
                ratio = Math.Clamp((double)fileBytes / fileTotal, 0, 0.999);
            }
            var (from, to) = PercentRange;
            // 单文件阶段已完成字节数还是 0，速度要把当前文件的字节也算进去，否则整个文件下载期间「速度」一直为空。
            var speedBytes = bytes + (total == 1 && current == 0 ? fileBytes : 0);
            snapshot = new DownloadProgress
            {
                Current = current,
                Total = total,
                Bytes = bytes,
                Speed = elapsed > 0 ? speedBytes / elapsed : 0,
                Detail = detail,
                Percent = Math.Clamp(from + (to - from) * ratio, 0, 100),
                FileBytes = fileBytes,
                FileSize = fileTotal,
            };
        }

        OnProgress?.Invoke(snapshot);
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
}
