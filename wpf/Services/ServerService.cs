using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>整合包 / 版本一键开服：下载服务端、写 EULA 与配置、启动并转发控制台日志。</summary>
public sealed class ServerService
{
    /// <summary>在线模式下无法离线计算玩家 UUID 时写入的合法占位值。</summary>
    private const string PlaceholderUuid = "00000000-0000-0000-0000-000000000000";

    /// <summary>需要打包备份的世界文件夹（相对于服务器目录）。</summary>
    private static readonly string[] WorldDirs = { "world", "world_nether", "world_the_end" };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>自动备份间隔：30 分钟。</summary>
    private static readonly TimeSpan AutoBackupInterval = TimeSpan.FromMinutes(30);

    private Process? _process;
    private readonly List<string> _lines = new();
    private readonly object _lock = new();
    private readonly object _backupLock = new();

    /// <summary>1 表示本次退出是用户主动停止（Stop 或控制台 stop），不再自动重启。</summary>
    private int _stopRequested;
    /// <summary>递增版本号，用于取消还在 3 秒等待中的自动重启。</summary>
    private int _restartVersion;
    /// <summary>最近一次启动使用的内存，自动重启时沿用。</summary>
    private int _lastMemoryMb = 2048;

    /// <summary>本次部署的版本要求的 Java 主版本（部署时计算，启动时据此挑选 Java）。</summary>
    private int _requiredJavaMajor = 21;

    private readonly Timer _backupTimer;
    private int _autoBackup;
    private int _autoBackupBusy;

    public ServerService()
    {
        // 默认不触发；AutoBackup 打开后再按 30 分钟周期运行。
        _backupTimer = new Timer(_ => AutoBackupTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsRunning => _process is { HasExited: false };
    public string? CurrentDir { get; private set; }
    public IReadOnlyList<string> Lines
    {
        get { lock (_lock) return _lines.ToList(); }
    }

    /// <summary>进程异常退出后是否自动重新启动（默认关闭）。</summary>
    public bool AutoRestart { get; set; }

    /// <summary>是否每 30 分钟自动备份一次世界（默认关闭）。</summary>
    public bool AutoBackup
    {
        get => Volatile.Read(ref _autoBackup) != 0;
        set
        {
            var next = value ? 1 : 0;
            if (Interlocked.Exchange(ref _autoBackup, next) == next) return;
            _backupTimer.Change(
                next != 0 ? AutoBackupInterval : Timeout.InfiniteTimeSpan,
                next != 0 ? AutoBackupInterval : Timeout.InfiniteTimeSpan);
        }
    }

    public event Action<string>? LogReceived;

    /// <summary>
    /// 部署服务端到 <c>servers/&lt;版本名&gt;</c>。只有 <paramref name="acceptEula"/> 为 true
    /// （界面上已明确同意 EULA）时才会写 eula.txt；已有 eula=true 的旧目录照常可用。
    /// <paramref name="core"/> 是服务端核心：vanilla（原版）/ paper / purpur（插件服）。
    /// 原版仍走 Mojang 版本 JSON 的 downloads.server；插件服从 PaperMC / Purpur 的公开 API 解析最新构建。
    /// </summary>
    public async Task<(bool Ok, string Message)> DeployAsync(
        Instance instance, int port, string downloadSource, IProgress<string>? progress = null,
        bool acceptEula = false, CancellationToken ct = default, string core = "vanilla")
    {
        try
        {
            var normalizedCore = ServerCoreService.Normalize(core);
            var pluginCore = normalizedCore != "vanilla";
            var label = ServerCoreService.LabelOf(normalizedCore);

            // 服务端 jar 的来源与校验值：原版来自 Mojang 版本 JSON，插件服来自 Paper / Purpur 的公开 API。
            string url;
            string? sha1 = null;
            long? size = null;
            VersionJson? json = null;
            ServerCoreDownload? coreInfo = null;

            if (pluginCore)
            {
                progress?.Report($"解析 {ServerCoreService.KindOf(normalizedCore)} 服务端构建…");
                coreInfo = await ServerCoreService.ResolveAsync(normalizedCore, instance.Version, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(coreInfo.Error)) return (false, coreInfo.Error!);
                url = coreInfo.Url;
                label = coreInfo.Label;
            }
            else
            {
                progress?.Report("读取版本信息…");
                var mojang = new MojangClient(downloadSource, Paths.MetaDir);
                json = await mojang.GetVersionJsonAsync(instance.Version, ct).ConfigureAwait(false);
                var server = json.Downloads?.Server;
                if (server is null || string.IsNullOrWhiteSpace(server.Url))
                {
                    return (false, $"版本 {instance.Version} 没有服务端文件（可能只提供客户端）。");
                }
                url = server.Url;
                sha1 = server.Sha1;
                size = server.Size;
            }

            var dir = Path.Combine(Paths.Root, "servers", SafeName(instance.Name));
            Directory.CreateDirectory(dir);

            var eula = Path.Combine(dir, "eula.txt");
            if (!acceptEula && !IsEulaAccepted(eula))
            {
                return (false, "部署前需要同意 Minecraft 最终用户许可协议（EULA）：https://aka.ms/MinecraftEULA （在界面上勾选同意后重新部署）。");
            }
            if (acceptEula) File.WriteAllText(eula, "eula=true\n");

            // 记下该版本要求的 Java 主版本，启动时据此挑选 Java。
            // 插件服没有 Mojang 版本 JSON（json 为 null），按 MC 版本号推断（Paper / Purpur 要求 Java 21+）。
            _requiredJavaMajor = JavaService.RequiredMajor(instance.Version, json?.JavaVersion?.MajorVersion);

            progress?.Report("检查服务端 jar…");
            var jar = Path.Combine(dir, "server.jar");
            if (pluginCore)
            {
                // 标记文件记录上次部署的核心 / 构建 / 校验值：构建没变且 jar 校验通过时跳过重复下载。
                var marker = Path.Combine(dir, "server-core.json");
                var error = await EnsurePluginJarAsync(
                    jar, marker, normalizedCore, instance.Version, label, coreInfo!,
                    downloadSource, progress, ct).ConfigureAwait(false);
                if (error is not null) return (false, error);
            }
            else if (!IsServerJarValid(jar, sha1))
            {
                // 已存在的 jar 可能不完整或 SHA1 不符：先删掉，避免下载器按大小跳过。
                try
                {
                    if (File.Exists(jar)) File.Delete(jar);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    /* 被占用或只读时交给下载器校验 */
                }
                progress?.Report("下载服务端 jar…");
                var downloader = new Downloader(downloadSource)
                {
                    OnProgress = p => progress?.Report($"下载服务端 jar… {p.Percent:0}%"),
                };
                await downloader.RunAsync(
                    new[] { new DownloadTask { Url = url, Dest = jar, Sha1 = sha1, Size = size } },
                    "下载服务端 jar…",
                    ct).ConfigureAwait(false);
            }

            var props = Path.Combine(dir, "server.properties");
            if (!File.Exists(props))
            {
                File.WriteAllText(props,
                    $"server-port={port}\nmotd=Lively Craft Server\nonline-mode=false\nmax-players=20\nview-distance=10\n");
            }
            else
            {
                // 重新部署时端口可能已改：只更新 server-port 一行，保留用户的其它设置。
                SetProperty(props, "server-port", port.ToString());
            }
            CurrentDir = dir;
            progress?.Report("部署完成");
            if (pluginCore)
            {
                // 返回消息里带核心 / 构建号，界面部署完成后可以直接展示给用户。
                var message = $"服务端部署完成：{label}";
                AppServices.Log($"{message}（{dir}）");
                return (true, message);
            }
            return (true, dir);
        }
        catch (Exception ex)
        {
            return (false, "部署失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 确保插件服 server.jar 已就绪：标记与校验都匹配时跳过；否则先下到临时文件、校验 SHA-256
    /// （Purpur 只有 MD5）后再覆盖 server.jar，并写入 server-core.json。
    /// 返回 null 表示成功，否则是可直接展示的中文错误。
    /// </summary>
    private async Task<string?> EnsurePluginJarAsync(
        string jar, string markerPath, string core, string mcVersion, string label,
        ServerCoreDownload info, string downloadSource, IProgress<string>? progress, CancellationToken ct)
    {
        if (IsPluginJarCurrent(jar, markerPath, core, mcVersion, info))
        {
            progress?.Report($"服务端 jar 已是最新（{label}），跳过下载");
            return null;
        }

        // 先下到同目录的临时文件：校验通过才覆盖，失败不会留下半截 server.jar。
        var temp = jar + ".download";
        TryDeleteFile(temp);
        progress?.Report($"下载 {label} 服务端 jar…");
        var downloader = new Downloader(downloadSource)
        {
            OnProgress = p => progress?.Report($"下载 {label} 服务端 jar… {p.Percent:0}%"),
        };
        await downloader.RunAsync(
            new[] { new DownloadTask { Url = info.Url, Dest = temp, Sha1 = info.Sha1, Size = info.Size } },
            $"下载 {label} 服务端 jar…",
            ct).ConfigureAwait(false);

        var error = VerifyPluginJar(temp, info);
        if (error is not null)
        {
            TryDeleteFile(temp);
            return error;
        }

        try
        {
            File.Move(temp, jar, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(temp);
            return "服务端 jar 写入失败（可能被正在运行的服务端占用）：" + ex.Message;
        }

        WritePluginMarker(markerPath, core, mcVersion, info);
        return null;
    }

    /// <summary>
    /// 已部署的插件服 jar 是否仍匹配本次请求：标记文件记录的核心 / 版本 / 构建标签一致，
    /// 且 jar 大于 1 MB、SHA-256（没有时用 MD5）比对通过时视为最新，可跳过下载。
    /// </summary>
    private static bool IsPluginJarCurrent(
        string jar, string markerPath, string core, string mcVersion, ServerCoreDownload info)
    {
        try
        {
            if (!File.Exists(jar) || new FileInfo(jar).Length <= 1024 * 1024) return false;
            var marker = ReadPluginMarker(markerPath);
            if (marker is null) return false;
            if (!string.Equals((string?)marker["core"], core, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals((string?)marker["mcVersion"], mcVersion, StringComparison.OrdinalIgnoreCase)) return false;
            // 构建号 / 渠道写在 label 里：作者发布新构建时标签变化，自动重新下载。
            if (!string.Equals((string?)marker["label"], info.Label, StringComparison.Ordinal)) return false;
            if (!string.IsNullOrWhiteSpace(info.Sha256))
            {
                return string.Equals((string?)marker["sha256"], info.Sha256, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Sha256OfFile(jar), info.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            if (!string.IsNullOrWhiteSpace(info.Md5))
            {
                return string.Equals((string?)marker["md5"], info.Md5, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Md5OfFile(jar), info.Md5, StringComparison.OrdinalIgnoreCase);
            }
            return info.Size is > 0 && new FileInfo(jar).Length == info.Size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>校验下载完成的插件服 jar：优先 SHA-256，其次 Purpur 的 MD5；返回 null 表示通过。</summary>
    private static string? VerifyPluginJar(string path, ServerCoreDownload info)
    {
        if (!string.IsNullOrWhiteSpace(info.Sha256))
        {
            var actual = Sha256OfFile(path);
            if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return $"服务端 jar 的 SHA-256 校验失败（期望 {info.Sha256}，实际 {actual ?? "读取失败"}），已删除临时文件，请重新部署。";
            }
            return null;
        }
        if (!string.IsNullOrWhiteSpace(info.Md5))
        {
            var actual = Md5OfFile(path);
            if (!string.Equals(actual, info.Md5, StringComparison.OrdinalIgnoreCase))
            {
                return $"服务端 jar 的 MD5 校验失败（期望 {info.Md5}，实际 {actual ?? "读取失败"}），已删除临时文件，请重新部署。";
            }
            return null;
        }
        // Paper / Purpur 都会提供校验值；万一没有，只能信任下载器（下载时已按 Size 校验过大小）。
        return null;
    }

    /// <summary>读取 server-core.json 标记；文件缺失 / 内容损坏时返回 null（按「未标记」处理，重新下载）。</summary>
    private static JsonObject? ReadPluginMarker(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>写入本次部署的核心标记（失败只影响下次能否跳过下载，不影响本次部署结果）。</summary>
    private static void WritePluginMarker(string path, string core, string mcVersion, ServerCoreDownload info)
    {
        try
        {
            var marker = new JsonObject
            {
                ["core"] = core,
                ["mcVersion"] = mcVersion,
                ["label"] = info.Label,
                ["sha256"] = info.Sha256,
                ["md5"] = info.Md5,
            };
            File.WriteAllText(path, marker.ToJsonString(JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            /* 标记只用于跳过重复下载，写不进去下次重下即可 */
        }
    }

    /// <summary>计算文件的 SHA-256（小写十六进制）；读取失败时返回 null。</summary>
    private static string? Sha256OfFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>计算文件的 MD5（Purpur 只提供 MD5）；读取失败时返回 null。</summary>
    private static string? Md5OfFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(MD5.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>删除文件并忽略「不存在 / 被占用」等异常（临时文件清理用）。</summary>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            /* 删不掉时下次部署会重新覆盖 */
        }
    }

    /// <summary>eula.txt 中已有 eula=true 时视为用户此前已同意。</summary>
    private static bool IsEulaAccepted(string path)
    {
        try
        {
            return File.Exists(path)
                && File.ReadAllText(path).Contains("eula=true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 已存在的 server.jar 是否可用：过小判为不完整；版本信息给了 SHA1 时再比对一次，
    /// 不一致会由调用方重新下载。
    /// </summary>
    private static bool IsServerJarValid(string path, string? sha1)
    {
        if (!File.Exists(path)) return false;
        if (new FileInfo(path).Length < 1024) return false;
        return string.IsNullOrEmpty(sha1)
            || string.Equals(Downloader.Sha1OfFile(path), sha1, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>读取 server.properties 中某个键的值；文件或键不存在时返回 null。</summary>
    private static string? GetProperty(string path, string key)
    {
        if (!File.Exists(path)) return null;
        foreach (var line in File.ReadLines(path))
        {
            var text = line.Trim();
            if (!text.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) continue;
            return text[(key.Length + 1)..].Trim();
        }
        return null;
    }

    /// <summary>把 server.properties 中的某个键改为新值：存在则替换该行，不存在则追加，其它行保持不变。</summary>
    private static void SetProperty(string path, string key, string value)
    {
        var lines = File.ReadAllLines(path).ToList();
        var index = lines.FindIndex(line => line.TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
        if (index >= 0) lines[index] = $"{key}={value}";
        else lines.Add($"{key}={value}");
        File.WriteAllLines(path, lines);
    }

    /// <summary>server.properties 里 online-mode=false 时视为离线模式（缺省按官方的在线模式处理）。</summary>
    private static bool IsOfflineMode(string dir)
    {
        var value = GetProperty(Path.Combine(dir, "server.properties"), "online-mode");
        return value is not null && value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>该版本对应的服务端目录。</summary>
    public string ServerDirFor(Instance instance) =>
        Path.Combine(Paths.Root, "servers", SafeName(instance.Name));

    /// <summary>是否已经部署过（存在非空 server.jar）。</summary>
    public bool HasDeployed(Instance instance)
    {
        try
        {
            var jar = Path.Combine(ServerDirFor(instance), "server.jar");
            return File.Exists(jar) && new FileInfo(jar).Length > 1024;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>跳过部署，直接用已存在的服务端启动。</summary>
    public bool StartExisting(Instance instance, int memoryMb)
    {
        if (!HasDeployed(instance)) return false;
        CurrentDir = ServerDirFor(instance);
        _requiredJavaMajor = JavaService.RequiredMajor(instance.Version, null);
        return Start(memoryMb);
    }

        public bool Start(int memoryMb)
    {
        if (IsRunning || CurrentDir is null) return false;
        var required = _requiredJavaMajor;
        var java = AppServices.Java.Prefer(required);
        if (java is null)
        {
            throw new InvalidOperationException($"没有找到可用的 Java，无法启动服务端（该版本需要 Java {required} 或更高版本）。");
        }
        if (java.Major < required)
        {
            throw new InvalidOperationException(
                $"该服务端需要 Java {required} 或更高版本，但只找到 Java {java.Major}（{java.Path}）。请安装 Java {required} 后重试。");
        }

        _lastMemoryMb = memoryMb;
        Interlocked.Exchange(ref _stopRequested, 0);
        // 让还在等待中的旧自动重启失效（本次为新的启动）。
        Interlocked.Increment(ref _restartVersion);

        var psi = new ProcessStartInfo(java.Path)
        {
            WorkingDirectory = CurrentDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            Arguments = $"-Xmx{memoryMb}M -Xms{Math.Min(memoryMb, 1024)}M -jar server.jar nogui",
            // 不带 BOM：避免首条指令被 UTF-8 前导字节污染。
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
        };
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Exited += (_, _) =>
        {
            if (!ReferenceEquals(_process, process)) return;
            Append("[服务端已退出]");
            // 用户主动停止，或没开自动重启：不重开。
            if (Volatile.Read(ref _stopRequested) != 0) return;
            if (!AutoRestart) return;
            ScheduleAutoRestart();
        };
        if (!process.Start()) return false;
        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return true;
    }

    /// <summary>向服务端标准输入写入一条指令（相当于在服务端控制台输入）。</summary>
    public bool SendCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        var process = _process;
        if (process is null) return false;
        try
        {
            if (process.HasExited) return false;
            // 控制台手动 stop 视为主动停止，不再自动重启。
            if (command.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Exchange(ref _stopRequested, 1);
            }
            process.StandardInput.WriteLine(command.Trim());
            process.StandardInput.Flush();
            Append("> " + command.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 异步停止服务端：先通过控制台 stop 让服务端自己保存世界并退出，5 秒还没退出再强杀整个进程树。
    /// UI 线程必须 await 本方法，不要用同步版 <see cref="Stop"/>。
    /// </summary>
    public async Task StopAsync()
    {
        Interlocked.Exchange(ref _stopRequested, 1);
        // 取消还在等待中的自动重启。
        Interlocked.Increment(ref _restartVersion);
        try
        {
            var process = _process;
            if (process is { HasExited: false })
            {
                try
                {
                    await process.StandardInput.WriteLineAsync("stop").ConfigureAwait(false);
                    await process.StandardInput.FlushAsync().ConfigureAwait(false);
                }
                catch
                {
                    /* 没有 stdin 时直接结束 */
                }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
            }
        }
        catch
        {
            /* ignore */
        }
    }

    /// <summary>
    /// 同步停止（保留旧签名给现有调用点）：内部复用 <see cref="StopAsync"/>。
    /// 只允许在非 UI 线程调用——在 UI 线程上 <c>GetAwaiter().GetResult()</c> 会死等最长 5 秒以上，
    /// UI 调用方应改为 await <see cref="StopAsync"/>。
    /// </summary>
    public void Stop() => StopAsync().GetAwaiter().GetResult();

    /// <summary>
    /// 把服务器目录下的 world / world_nether / world_the_end 打包到
    /// <c>backups/world-&lt;时间&gt;.zip</c>，返回备份文件路径；没有世界文件夹时返回 null。
    /// </summary>
    public string? BackupWorlds()
    {
        var dir = CurrentDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
        var worlds = WorldDirs.Where(w => Directory.Exists(Path.Combine(dir, w))).ToList();
        if (worlds.Count == 0) return null;

        lock (_backupLock)
        {
            var backupDir = Path.Combine(dir, "backups");
            Directory.CreateDirectory(backupDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var file = Path.Combine(backupDir, $"world-{stamp}.zip");
            for (var i = 1; File.Exists(file); i++)
            {
                file = Path.Combine(backupDir, $"world-{stamp}-{i}.zip");
            }

            try
            {
                using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
                foreach (var world in worlds)
                {
                    var source = Path.Combine(dir, world);
                    foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        var relative = world + "/" + Path.GetRelativePath(source, path).Replace('\\', '/');
                        try
                        {
                            zip.CreateEntryFromFile(path, relative, CompressionLevel.Fastest);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // 服务端运行时 world 里的文件可能被占用；跳过并继续。
                            Append("[备份] 跳过无法读取的文件：" + relative);
                        }
                    }
                }
                return file;
            }
            catch
            {
                try
                {
                    if (File.Exists(file)) File.Delete(file);
                }
                catch
                {
                    /* ignore */
                }
                throw;
            }
        }
    }

    /// <summary>
    /// 维护服务器目录下的 whitelist.json（JSON 数组，元素含 uuid / name）。
    /// enabled 为 false 时把玩家移出白名单；服务端需要重启或 reload 后生效。
    /// </summary>
    public bool SetWhitelist(string playerName, bool enabled)
    {
        var name = playerName?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        var dir = CurrentDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        // 离线模式用 OfflinePlayer:<名字> 的 MD5 计算 UUID；在线模式算不出来，只能写占位值并提示。
        var offline = IsOfflineMode(dir);
        if (!offline && enabled)
        {
            Append($"[玩家权限] 服务器是在线模式，无法离线计算 {name} 的 UUID，已写入占位 UUID；请在服务端执行 whitelist add {name} 使其生效。");
        }
        return UpsertJsonArray(
            Path.Combine(dir, "whitelist.json"),
            name,
            enabled,
            () => new JsonObject
            {
                ["uuid"] = offline ? Store.OfflineUuid(name) : PlaceholderUuid,
                ["name"] = name,
            });
    }

    /// <summary>把玩家写入服务器目录下的 ops.json（level 4，不绕过人数上限），重启服务端后生效。</summary>
    public bool AddOp(string playerName)
    {
        var name = playerName?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        var dir = CurrentDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        var offline = IsOfflineMode(dir);
        if (!offline)
        {
            Append($"[玩家权限] 服务器是在线模式，无法离线计算 {name} 的 UUID，已写入占位 UUID；请在服务端执行 op {name} 使其生效。");
        }
        return UpsertJsonArray(
            Path.Combine(dir, "ops.json"),
            name,
            true,
            () => new JsonObject
            {
                ["uuid"] = offline ? Store.OfflineUuid(name) : PlaceholderUuid,
                ["name"] = name,
                ["level"] = 4,
                ["bypassesPlayerLimit"] = false,
            });
    }

    /// <summary>读取（或新建）JSON 数组文件：先按玩家名去重，再按需追加一条记录。</summary>
    private bool UpsertJsonArray(string path, string playerName, bool add, Func<JsonObject> entry)
    {
        try
        {
            // 文件本来就不存在且只是移出，不生成空文件。
            if (!add && !File.Exists(path)) return true;

            JsonArray array;
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path);
                array = string.IsNullOrWhiteSpace(text)
                    ? new JsonArray()
                    : JsonNode.Parse(text) as JsonArray ?? new JsonArray();
            }
            else
            {
                array = new JsonArray();
            }

            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array[i] is JsonObject item &&
                    string.Equals((string?)item["name"], playerName, StringComparison.OrdinalIgnoreCase))
                {
                    array.RemoveAt(i);
                }
            }
            if (add) array.Add(entry());
            File.WriteAllText(path, array.ToJsonString(JsonOptions));
            return true;
        }
        catch (Exception ex)
        {
            Append($"[玩家权限] 写入 {Path.GetFileName(path)} 失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>自动重启：非主动退出且 AutoRestart 打开时，延迟 3 秒重新启动。</summary>
    private void ScheduleAutoRestart()
    {
        var version = Interlocked.Increment(ref _restartVersion);
        var memory = _lastMemoryMb;
        Append("[自动重启] 服务端异常退出，3 秒后重新启动…");
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                // 期间被 Stop、手动重启或关闭开关时放弃本次自动重启。
                if (Volatile.Read(ref _restartVersion) != version) return;
                if (Volatile.Read(ref _stopRequested) != 0) return;
                if (!AutoRestart) return;
                if (IsRunning || CurrentDir is null) return;
                if (!Start(memory)) Append("[自动重启] 服务端未能启动。");
            }
            catch (Exception ex)
            {
                Append("[自动重启失败] " + ex.Message);
            }
        });
    }

    /// <summary>定时器回调（线程池线程）：自动备份一次世界。</summary>
    private void AutoBackupTick()
    {
        if (!AutoBackup || CurrentDir is null) return;
        if (Interlocked.Exchange(ref _autoBackupBusy, 1) == 1) return;
        try
        {
            var path = BackupWorlds();
            Append(path is null ? "[自动备份] 没有找到世界文件夹，已跳过。" : $"[自动备份] 世界已备份到 {path}");
        }
        catch (Exception ex)
        {
            Append("[自动备份失败] " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _autoBackupBusy, 0);
        }
    }

    private void Append(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_lock)
        {
            _lines.Add(line);
            if (_lines.Count > 500) _lines.RemoveAt(0);
        }
        LogReceived?.Invoke(line);
    }

    private static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "server" : name;
    }
}
