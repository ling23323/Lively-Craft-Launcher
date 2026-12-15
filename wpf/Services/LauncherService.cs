using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 游戏启动服务：版本清单、版本安装、真实启动（准备文件 → 选 Java → 组装参数 → 启动进程 → 转发日志）。
/// </summary>
public sealed class LauncherService
{
    private static readonly string LauncherVersion = AppServices.Version;
    private static readonly string LauncherName = AppServices.LauncherName;

    private static readonly Regex Placeholder = new(@"\$\{([^}]+)\}", RegexOptions.Compiled);

    private readonly Store _store;
    private readonly JavaService _java;
    private readonly GameInstaller _installer;
    private readonly List<string> _logLines = new();
    private readonly object _logLock = new();

    private readonly List<Process> _processes = new();
    private readonly Dictionary<int, string> _runningInstances = new();

    /// <summary>安装任务互斥标记：同一时刻只允许一个安装，避免切换页面后再点一次导致并发写同一版本。</summary>
    private int _installGate;

    /// <summary>保护「当前安装的取消源」字段。取消回调（Cancel）在锁外执行，避免与安装线程互相等待。</summary>
    private readonly object _installCancelLock = new();

    /// <summary>当前安装的取消源（与调用方传入的 ct 链接），供 <see cref="CancelInstall"/> 打断下载。</summary>
    private CancellationTokenSource? _activeInstallCts;

    public LauncherService(Store store, JavaService java)
    {
        _store = store;
        _java = java;
        _installer = new GameInstaller(store, java);
    }

    /// <summary>是否正在安装（版本页 / 下载页可据此禁用按钮）。</summary>
    public bool IsInstalling => Volatile.Read(ref _installGate) != 0;

    /// <summary>
    /// 取消当前安装（线程安全、可重复调用）。取消源先加锁取出、再在锁外 Cancel，
    /// 这样取消回调不会持锁运行，安装线程也不会为了结束而等待锁 —— 避免取消时互相卡死。
    /// 若此刻没有安装、或安装刚好结束（取消源已释放），调用是空操作。
    /// </summary>
    public void CancelInstall()
    {
        CancellationTokenSource? cts;
        lock (_installCancelLock) cts = _activeInstallCts;
        if (cts is null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 安装已经在同一瞬间结束并释放了取消源：忽略。
        }
        catch (Exception ex)
        {
            // 取消回调里抛出的异常不应该传到调用方（可能是 UI 线程）：只记录日志。
            AppServices.Log("取消安装请求失败：" + ex.Message);
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_processes)
            {
                return _processes.Any(p => { try { return !p.HasExited; } catch { return false; } });
            }
        }
    }

    /// <summary>正在进行的启动流程数量（准备文件 / 启动 Java 进程阶段，进程真正起来或失败后减回 0）。</summary>
    private int _launchingCount;

    /// <summary>
    /// 是否正在启动游戏（含准备文件与启动进程）：主窗口右下角的启动圆圈据此显示，
    /// 与「标题以启动开头的全局进度」配合，避免把安装 / 修复进度误判成启动。
    /// 并发启动时按计数判断，线程安全。
    /// </summary>
    public bool IsLaunching => Volatile.Read(ref _launchingCount) > 0;

    /// <summary>
    /// 最近一次启动的日志快照（线程安全）。返回副本，调用方不能修改内部缓冲；
    /// 启动失败分析用它定位缺少前置 / 模组冲突 / Java 版本等原因。
    /// </summary>
    public IReadOnlyList<string> RecentLogLines
    {
        get
        {
            lock (_logLock) return _logLines.ToArray();
        }
    }

    private volatile bool _lastLaunchExitedEarly;
    private volatile bool _userRequestedStop;

    /// <summary>最近一次退出是否由用户在启动器里主动停止（主动停止不生成崩溃报告）。</summary>
    public bool LastExitWasUserStop => _userRequestedStop;

    /// <summary>
    /// 最近一次启动是否属于「启动后 1.5 秒内退出」的启动失败。
    /// 这种情况已有专门的启动失败报告窗口，主窗口不再重复弹崩溃分析窗。
    /// </summary>
    public bool LastLaunchExitedEarly => _lastLaunchExitedEarly;

    /// <summary>游戏进程的每一行输出。(line, stream)，stream 为 "stdout"/"stderr"。可能在后台线程触发。</summary>
    public event Action<string, string>? LogReceived;

    /// <summary>游戏进程退出（退出码可能为 null）。契约外补充事件，便于 UI 刷新状态。</summary>
    public event Action<int?>? Exited;

    /// <summary>启动成功后触发（可能在后台线程触发，UI 订阅者需自行切回主线程）。</summary>
    public event Action<LaunchResult>? Launched;

    /* ---------------- 版本清单 ---------------- */

    public Task<List<VersionSummary>> GetVersionsAsync(string type, bool forceRefresh = false, CancellationToken ct = default)
        => GetVersionsCoreAsync(type, forceRefresh, ct);

    private async Task<List<VersionSummary>> GetVersionsCoreAsync(string type, bool forceRefresh, CancellationToken ct)
    {
        var settings = _store.Settings;
        var gameDir = Paths.GameDir(settings.GameDir);
        // 版本清单使用独立的「版本列表源」设置，与文件下载源互不影响
        var client = new MojangClient(ResolveVersionListSource(settings.VersionListSource), Paths.MetaDir, gameDir);
        var all = await client.GetManifestAsync(forceRefresh, ct).ConfigureAwait(false);

        var kind = (type ?? "all").Trim().ToLowerInvariant();
        return kind switch
        {
            "release" or "releases" or "vanilla" =>
                all.Where(v => string.Equals(v.Type, "release", StringComparison.OrdinalIgnoreCase)).ToList(),
            "snapshot" or "snapshots" =>
                all.Where(v => !string.Equals(v.Type, "release", StringComparison.OrdinalIgnoreCase)).ToList(),
            _ => all,
        };
    }

    /// <summary>设置里的三档文案 → Downloader 的源标识（official / bmclapi / auto）。</summary>
    private static string ResolveVersionListSource(string? label) => label switch
    {
        "仅官方" => "official",
        "仅镜像" => "bmclapi",
        _ => "auto",
    };

    /* ---------------- 安装 ---------------- */

    public async Task<bool> InstallVersionAsync(
        Instance instance,
        IProgress<InstallProgress>? progress,
        CancellationToken ct = default)
    {
        if (instance is null) return false;
        if (Interlocked.CompareExchange(ref _installGate, 1, 0) != 0)
        {
            progress?.Report(new InstallProgress { Stage = "failed", Detail = "已有安装任务正在进行，请等待它完成。", Percent = 0 });
            return false;
        }

        var gameDir = Paths.GameDir(_store.Settings.GameDir);
        var instanceDir = ResolveInstanceDir(instance, gameDir);
        if (!Paths.IsSafeVersionId(instance.Version))
        {
            Interlocked.Exchange(ref _installGate, 0);
            progress?.Report(new InstallProgress { Stage = "failed", Detail = "版本的游戏版本号不合法。", Percent = 0 });
            return false;
        }

        // 把调用方的取消令牌与服务内置取消源链接：下载页 / 版本页的「取消」以及 CancelInstall()
        // 都会打断下面的下载与加载器安装器。取消源只在 finally 里摘除，避免自己取消自己的死锁。
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_installCancelLock) _activeInstallCts = linkedCts;
        var token = linkedCts.Token;

        // 全局进度：主窗口右下角同时显示安装 / 修复进度，页面内进度条照常保留。
        var globalId = GlobalProgress.Begin("安装 " + InstanceLabel(instance));
        // 包装页面进度：安装器每报告一步，同时写页面进度与全局进度，两边文案保持一致。
        var bridged = new InlineProgress<InstallProgress>(p =>
        {
            progress?.Report(p);
            GlobalProgress.Report(globalId, p.Percent, p.Detail);
        });

        try
        {
            // 如果用户在进入安装前就点了「取消」，直接按取消收尾（finally 负责释放互斥标记）。
            token.ThrowIfCancellationRequested();
            bridged.Report(new InstallProgress { Stage = "checking", Detail = "准备版本目录", Percent = 1 });
            PrepareInstanceDir(instanceDir);
            EnsureLanguage(instance, gameDir, instanceDir, _store.Settings.SyncGameLanguage);
            bridged.Report(new InstallProgress { Stage = "checking", Detail = "解析版本与加载器", Percent = 2 });

            var versionId = await _installer.PrepareLoaderAsync(
                instance,
                gameDir,
                text => bridged.Report(new InstallProgress { Stage = "downloading", Detail = text, Percent = 4 }),
                token).ConfigureAwait(false);

            await _installer.InstallAsync(versionId, gameDir, bridged, token, LoaderBaseVersionHint(instance.Version)).ConfigureAwait(false);

            WriteOptionsIfMissing(instance, gameDir, instanceDir);
            instance.Status = "ready";
            instance.ModCount = CountMods(instanceDir);
            _store.Save();

            bridged.Report(new InstallProgress { Stage = "done", Detail = "安装完成", Percent = 100 });
            AppServices.Log($"版本安装完成：{instance.Name}（{versionId}）");
            GlobalProgress.End(globalId, "安装完成");
            return true;
        }
        catch (OperationCanceledException)
        {
            // 用户主动取消：全局进度立刻收尾为「已取消」，页面进度用 cancelled 阶段文案。
            AppServices.Log($"版本安装已取消：{instance.Name}（{instance.Version}）");
            bridged.Report(new InstallProgress { Stage = "cancelled", Detail = "已取消安装", Percent = 0 });
            GlobalProgress.End(globalId, "已取消安装");
            return false;
        }
        catch (Exception ex)
        {
            AppServices.Log($"版本安装失败：{instance.Name} - {ex}");
            bridged.Report(new InstallProgress { Stage = "failed", Detail = "安装失败：" + ex.Message, Percent = 0 });
            GlobalProgress.End(globalId, "安装失败：" + ShortMessage(ex.Message));
            return false;
        }
        finally
        {
            // 先摘除取消源（之后到来的取消请求变成空操作），再释放安装互斥标记。
            lock (_installCancelLock)
            {
                if (ReferenceEquals(_activeInstallCts, linkedCts)) _activeInstallCts = null;
            }
            Interlocked.Exchange(ref _installGate, 0);
        }
    }

    /* ---------------- 启动 ---------------- */

    public async Task<LaunchResult> LaunchAsync(
        Instance instance,
        Account account,
        string? serverAddress,
        IProgress<LaunchProgress>? progress = null,
        string? quickPlaySave = null,
        CancellationToken ct = default,
        bool allowMultiple = false)
    {
        if (instance is null) return Fail("版本不存在。");
        // 允许同一版本重复启动：同一账户或不同账户都可以同时运行。

        if (account is null) return Fail("账户不存在。");
        if (string.IsNullOrWhiteSpace(instance.Version)) return Fail("版本没有指定游戏版本，请先在版本设置里选择版本。");
        if (!Paths.IsSafeVersionId(instance.Version)) return Fail("版本的版本号不合法，请重新选择版本。");

        // 启动前校验：版本 JSON 完全缺失时直接给出可操作提示，交由版本页「检查并修复」补全。
        try
        {
            var gameDir = Paths.GameDir(_store.Settings.GameDir);
            // 版本 JSON 可能不在 versions/<instance.Version>/ 下：Fabric / Forge 等加载器实例的 Version 是
            // 基础游戏版本，实际版本 JSON 位于加载器版本目录；共享根 / 外部导入实例的 JSON 也可能在实例目录。
            var hasVersionJson = FindInstanceVersionJson(instance, gameDir) is not null;
            if (!hasVersionJson)
            {
                progress?.Report(new LaunchProgress { Stage = "failed", Detail = "缺少版本文件，请在版本页点「检查并修复」。" });
                return Fail("版本文件缺失（找不到版本 JSON），请在版本页点「检查并修复」补全。");
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("启动前文件校验失败：" + ex.Message);
        }

        // 安装/修复与启动准备都会写同一批版本文件：安装进行中时先拒绝启动，避免并发写坏文件。
        if (IsInstalling)
        {
            return Fail("启动器正在安装或修复版本，请等待完成后再启动。");
        }

        var settings = _store.Settings;
        var startedAt = DateTime.Now;
        _lastLaunchExitedEarly = false;
        _userRequestedStop = false;

        // 全局进度：准备文件 + 启动进程在右下角显示；进程真正起来（并确认没有秒退）后收起。
        var globalId = GlobalProgress.Begin("启动 " + InstanceLabel(instance));
        var ended = false;
        var launchProgress = new InlineProgress<LaunchProgress>(p =>
        {
            progress?.Report(p);
            GlobalProgress.Report(globalId, p.Percent, p.Detail);
        });

        // 启动流程标记：与 finally 成对维护，主窗口据此在 GlobalProgress 尚未开始 / 已收尾时也能正确显示启动圆圈。
        Interlocked.Increment(ref _launchingCount);
        try
        {
            // 准备文件、选 Java、组装命令：与「导出启动脚本」共用同一份逻辑，避免两边参数不一致。
            var preparation = await PrepareLaunchAsync(instance, account, serverAddress, quickPlaySave, launchProgress, ct)
                .ConfigureAwait(false);
            if (!preparation.Ok)
            {
                ended = true;
                GlobalProgress.End(globalId, "启动失败");
                return preparation.Failure ?? Fail("启动准备失败。");
            }

            var command = preparation.Command!;
            var commandText = preparation.CommandText;

            launchProgress.Report(new LaunchProgress { Stage = "launching", Detail = "启动 Java 进程", Percent = 97 });

            // 启动前命令：返回非 0 时取消启动，避免在错误状态下打开游戏
            if (!string.IsNullOrWhiteSpace(instance.PreLaunchCommand))
            {
                launchProgress.Report(new LaunchProgress { Stage = "checking", Detail = "执行启动前命令…", Percent = 95 });
                var preOk = await RunShellCommandAsync(instance.PreLaunchCommand!, preparation.InstanceDir, "启动前命令", ct)
                    .ConfigureAwait(false);
                if (!preOk)
                {
                    ended = true;
                    GlobalProgress.End(globalId, "启动失败");
                    return Fail("启动前命令执行失败，已取消启动。请检查版本设置里的「启动前命令」。");
                }
            }

            var startInfo = new ProcessStartInfo(command[0])
            {
                WorkingDirectory = preparation.InstanceDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in command.Skip(1)) startInfo.ArgumentList.Add(argument);
            startInfo.Environment["JAVA_TOOL_OPTIONS"] = "";

            ClearLog();
            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => HandleLine(e.Data, "stdout");
            process.ErrorDataReceived += (_, e) => HandleLine(e.Data, "stderr");

            try
            {
                if (!process.Start())
                {
                    ended = true;
                    GlobalProgress.End(globalId, "启动失败");
                    return Fail("无法启动 Java 进程。");
                }
            }
            catch (Exception ex)
            {
                ended = true;
                GlobalProgress.End(globalId, "启动失败");
                return Fail($"启动 Java 进程失败：{ex.Message}");
            }

            lock (_processes) _processes.Add(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            ApplyProcessPriority(process, settings.ProcessPriority);
            StartExitMonitor(process, instance, startedAt);

            var pid = TryGetPid(process);
            if (pid is > 0)
            {
                lock (_runningInstances) _runningInstances[pid.Value] = instance.Id;
            }
            // 等待游戏窗口真正出现后再结束启动流程：只等进程创建成功会让「启动完成」早于游戏画面，
            // 右下角启动圆圈/进度卡会在窗口出现前就收尾，用户会以为启动已结束。
            var windowState = await WaitForGameWindowAsync(process, launchProgress).ConfigureAwait(false);
            if (windowState == GameWindowState.Exited)
            {
                ended = true;
                GlobalProgress.End(globalId, "启动失败");
                _lastLaunchExitedEarly = true;
                try
                {
                    process.WaitForExit();
                }
                catch
                {
                    /* ignore */
                }
                var exitCode = TryGetExitCode(process);
                return new LaunchResult
                {
                    Ok = false,
                    Pid = pid,
                    Error = BuildEarlyExitError(exitCode),
                    RequiredJava = preparation.RequiredJava,
                    FoundJava = preparation.FoundJava,
                    JavaPath = preparation.JavaPath,
                    Command = commandText,
                };
            }

            if (windowState == GameWindowState.TimedOut)
            {
                AppServices.Log("启动：等待游戏窗口出现超时，进程仍在运行，按启动成功处理。");
            }
            else
            {
                AppServices.Log($"启动：游戏窗口已出现（PID {pid}）。");
            }

            launchProgress.Report(new LaunchProgress { Stage = "running", Detail = "游戏已启动", Percent = 100 });
            ended = true;
            GlobalProgress.End(globalId, "游戏已启动");

            _store.Stats.Launches += 1;
            _store.Stats.LastLaunch = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            _store.Save();
            AppServices.Log($"启动版本：{instance.Name}（{preparation.VersionId}），Java {preparation.FoundJava}，PID {pid}");

            var result = new LaunchResult
            {
                Ok = true,
                Pid = pid,
                RequiredJava = preparation.RequiredJava,
                FoundJava = preparation.FoundJava,
                JavaPath = preparation.JavaPath,
                ShouldCloseLauncher = settings.CloseAfterLaunch
                                     || string.Equals(settings.LauncherVisibility, "启动后退出", StringComparison.Ordinal),
                ShouldHideLauncher = string.Equals(settings.LauncherVisibility, "启动后隐藏", StringComparison.Ordinal),
                Command = commandText,
            };
            try
            {
                Launched?.Invoke(result);
            }
            catch (Exception ex)
            {
                AppServices.Log("启动成功回调处理失败：" + ex.Message);
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            launchProgress.Report(new LaunchProgress { Stage = "exited", Detail = "已取消启动", Percent = 0 });
            ended = true;
            GlobalProgress.End(globalId, "已取消启动");
            return Fail("已取消启动。");
        }
        catch (Exception ex)
        {
            AppServices.Log($"启动失败：{instance.Name} - {ex}");
            launchProgress.Report(new LaunchProgress { Stage = "exited", Detail = "启动失败", Percent = 0 });
            ended = true;
            GlobalProgress.End(globalId, "启动失败：" + ShortMessage(ex.Message));
            return Fail($"启动失败：{ex.Message}");
        }
        finally
        {
            Interlocked.Decrement(ref _launchingCount);
            // 任何未显式收尾的提前返回都按失败收起全局进度，避免右下角一直挂着任务。
            if (!ended) GlobalProgress.End(globalId, "启动失败");
        }
    }

    /* ---------------- 启动准备（真实启动 / 导出脚本共用） ---------------- */

    /// <summary>
    /// 启动前的公共准备：检查并补齐版本文件 → 选择 Java → 处理微软令牌续期 → 组装启动命令。
    /// 不启动进程；真实启动与「导出启动脚本」共用这段逻辑，保证两边参数完全一致。
    /// 失败时通过 Failure 返回需要原样展示给用户的结果。
    /// </summary>
    private async Task<LaunchPreparation> PrepareLaunchAsync(
        Instance instance,
        Account account,
        string? serverAddress,
        string? quickPlaySave,
        IProgress<LaunchProgress>? progress,
        CancellationToken ct)
    {
        var settings = _store.Settings;
        var gameDir = Paths.GameDir(settings.GameDir);
        var instanceDir = ResolveInstanceDir(instance, gameDir);

        progress?.Report(new LaunchProgress { Stage = "checking", Detail = "检查游戏文件…", Percent = 1 });
        PrepareInstanceDir(instanceDir);
        // 每次启动都同步游戏语言：只在安装时同步会让已安装版本始终沿用旧的 lang（例如英文）。
        WriteOptionsIfMissing(instance, gameDir, instanceDir);
        EnsureLanguage(instance, gameDir, instanceDir, settings.SyncGameLanguage);

        var versionId = await _installer.PrepareLoaderAsync(
            instance,
            gameDir,
            text => progress?.Report(new LaunchProgress { Stage = "downloading", Detail = text, Percent = 3 }),
            ct).ConfigureAwait(false);

        var installProgress = new InlineProgress<InstallProgress>(p => progress?.Report(new LaunchProgress
        {
            Stage = p.Stage,
            Detail = p.Detail,
            Percent = Math.Clamp(1 + p.Percent * 0.9, 0, 92),
            Speed = p.Speed,
        }));

        InstallResult installed;
        try
        {
            installed = await _installer
                .InstallAsync(versionId, gameDir, installProgress, ct, LoaderBaseVersionHint(instance.Version))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = ex.Message;
            if (message.Contains("fabricmc", StringComparison.OrdinalIgnoreCase)
                || message.Contains("加载器", StringComparison.Ordinal)
                || message.Contains("清单中找不到版本", StringComparison.Ordinal))
            {
                message += $"\n请确认游戏版本「{instance.Version}」真实存在，且所用加载器（Fabric/Forge/NeoForge）支持该版本；可先用原版启动排查。";
            }
            return new LaunchPreparation
            {
                Failure = new LaunchResult { Ok = false, Error = message },
            };
        }
        var json = installed.VersionJson;

        // 选择 Java：版本设置优先于全局设置（此前版本 Java 只在版本页启动时被临时写进全局设置）
        var required = JavaService.RequiredMajor(instance.Version, json.JavaVersion?.MajorVersion);
        var preferredJava = FirstNonEmpty(instance.JavaPath, settings.JavaPath);
        var java = _java.Prefer(required, string.IsNullOrWhiteSpace(preferredJava) ? null : preferredJava);
        // 没有 Java 或版本不匹配时自动下载对应 Adoptium JDK，避免要求用户手动安装。
        if (java is null || java.Major < required || (required <= 11 && java.Major >= 17))
        {
            try
            {
                progress?.Report(new LaunchProgress
                {
                    Stage = "downloading",
                    Detail = $"未找到合适的 Java {required}，正在自动下载…",
                    Percent = 5,
                });
                var installedJava = await AppServices.JavaInstaller
                    .InstallAsync(required, new InlineProgress<string>(text => progress?.Report(new LaunchProgress
                    {
                        Stage = "downloading",
                        Detail = text,
                        Percent = 8,
                    })), ct)
                    .ConfigureAwait(false);
                java = _java.Prefer(required, installedJava.Path) ?? installedJava;
                AppServices.Log($"启动前自动安装 Java {required}：{installedJava.Path}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppServices.Log("自动安装 Java 失败：" + ex.Message);
                return new LaunchPreparation
                {
                    Failure = new LaunchResult
                    {
                        Ok = false,
                        Error = $"自动下载 Java {required} 失败：{ex.Message}\n可在「设置 → 启动」手动安装，或检查网络后重试。",
                        NeedsJava = true,
                        RequiredJava = required,
                    },
                };
            }
        }
        if (java is null)
        {
            return new LaunchPreparation
            {
                Failure = new LaunchResult
                {
                    Ok = false,
                    Error = $"未找到可用的 Java {required}。请先在设置中安装或选择 Java {required} 的路径。",
                    NeedsJava = true,
                    RequiredJava = required,
                },
            };
        }

        // 旧版本（1.16 及更早）跑在新 Java 17+ 上通常会直接崩溃：提前给出明确提示，而不是等游戏崩溃。
        if (required <= 11 && java.Major >= 17)
        {
            return new LaunchPreparation
            {
                Failure = new LaunchResult
                {
                    Ok = false,
                    Error = $"该版本需要 Java {required} 或更旧的大版本，当前选择的是 Java {java.Major}（{java.Path}），启动后很可能崩溃。请安装 Java 8/11 后在设置中切换。",
                    NeedsJava = true,
                    RequiredJava = required,
                    FoundJava = java.Major,
                },
            };
        }
        if (java.Major < required)
        {
            return new LaunchPreparation
            {
                Failure = new LaunchResult
                {
                    Ok = false,
                    Error = $"该版本需要 Java {required}，当前选择的是 Java {java.Major}（{java.Path}），请在设置中更换。",
                    NeedsJava = true,
                    RequiredJava = required,
                    FoundJava = java.Major,
                    JavaPath = java.Path,
                },
            };
        }

        // 微软账户：令牌过期则先静默续期，续期失败时明确提示重新登录，避免把过期令牌传给游戏。
        if (string.Equals(account.Type, "microsoft", StringComparison.OrdinalIgnoreCase)
            && AccountTokens.IsExpired(account))
        {
            progress?.Report(new LaunchProgress { Stage = "checking", Detail = "微软登录已过期，正在续期…", Percent = 92 });
            if (!await MicrosoftAuth.TryRefreshAsync(account, settings.MsClientId, ct).ConfigureAwait(false))
            {
                return new LaunchPreparation
                {
                    Failure = new LaunchResult
                    {
                        Ok = false,
                        NeedsLogin = true,
                        Error = "微软登录已过期，请在「账户」页重新登录后再启动。",
                    },
                };
            }
        }

        // 第三方账户：启动前必须准备好 authlib-injector，否则游戏不会带上账户令牌与皮肤，
        // 只会以离线默认皮肤进入游戏（即使登录与启动器内皮肤预览都正常）。
        if (string.Equals(account.Type, "thirdparty", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(account.AuthlibUrl))
        {
            progress?.Report(new LaunchProgress
            {
                Stage = "downloading",
                Detail = "准备第三方登录组件（authlib-injector）…",
                Percent = 92,
            });
            var injectorReady = await AuthlibInjector
                .EnsureAsync(new InlineProgress<string>(text => progress?.Report(new LaunchProgress
                {
                    Stage = "downloading",
                    Detail = text,
                    Percent = 93,
                })), ct)
                .ConfigureAwait(false);
            if (!injectorReady)
            {
                var detail = AuthlibInjector.LastError;
                AppServices.Log("第三方登录组件 authlib-injector 准备失败：" + detail);
                return new LaunchPreparation
                {
                    Failure = new LaunchResult
                    {
                        Ok = false,
                        Error = "无法准备第三方登录组件 authlib-injector，游戏将无法应用账户登录状态与皮肤。"
                                + (string.IsNullOrWhiteSpace(detail) ? "" : "\n原因：" + detail)
                                + "\n请检查网络后在「设置 → 下载」切换下载源再重试。",
                    },
                };
            }
            AppServices.Log("第三方登录组件已就绪：authlib-injector（" + Path.GetFileName(AuthlibInjector.JarPath) + "）");
            // 若实例装有 CustomSkinLoader，让第三方皮肤站排在 Mojang 前面，避免同名正版账户的皮肤覆盖。
            AuthlibInjector.PrioritizeCustomSkinLoader(instanceDir, account.AuthlibUrl);
        }

        progress?.Report(new LaunchProgress
        {
            Stage = "verifying",
            Detail = $"使用 {java.Vendor} Java {java.Major}",
            Percent = 93,
        });

        var memory = ResolveMemory(instance, settings);
        var command = BuildCommand(json, installed, java.Path, instanceDir, instance, account, settings, memory, serverAddress,
            FirstNonEmpty(instance.JvmArgs, settings.JvmArgs),
            FirstNonEmpty(instance.GameArgs, settings.GameArgs),
            quickPlaySave);

        return new LaunchPreparation
        {
            Command = command,
            CommandText = QuoteCommand(command),
            RequiredJava = required,
            FoundJava = java.Major,
            JavaPath = java.Path,
            VersionId = versionId,
            InstanceDir = instanceDir,
        };
    }

    /// <summary>启动准备结果：失败时 Failure 为可直接返回给 UI 的错误；成功时 Command 为组装好的启动命令。</summary>
    private sealed class LaunchPreparation
    {
        public LaunchResult? Failure { get; init; }
        public List<string>? Command { get; init; }
        public string CommandText { get; init; } = "";
        public int RequiredJava { get; init; }
        public int FoundJava { get; init; }
        public string JavaPath { get; init; } = "";
        public string VersionId { get; init; } = "";
        public string InstanceDir { get; init; } = "";

        public bool Ok => Failure is null && Command is { Count: > 0 };
    }

    /* ---------------- 导出启动脚本 ---------------- */

    /// <summary>
    /// 导出启动脚本（.bat）：与真实启动共用同一套文件检查 / Java 选择 / 参数组装，只是不启动进程。
    /// 注意：脚本里包含账户访问令牌，界面需要在导出前后提示用户不要分享。
    /// </summary>
    public async Task<(bool Ok, string? Path, string? Error)> ExportLaunchScriptAsync(
        Instance instance,
        Account account,
        string outputPath,
        IProgress<LaunchProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (instance is null) return (false, null, "版本不存在。");
        if (account is null) return (false, null, "请先在账户页添加账户，再导出启动脚本。");
        if (string.IsNullOrWhiteSpace(instance.Version)) return (false, null, "版本没有指定游戏版本，请先在版本设置里选择版本。");
        if (!Paths.IsSafeVersionId(instance.Version)) return (false, null, "版本的版本号不合法，请重新选择版本。");
        if (string.IsNullOrWhiteSpace(outputPath)) return (false, null, "没有选择保存位置。");

        try
        {
            var preparation = await PrepareLaunchAsync(instance, account, null, null, progress, ct).ConfigureAwait(false);
            if (!preparation.Ok)
            {
                return (false, null, preparation.Failure?.Error ?? "启动准备失败，无法导出脚本。");
            }

            var fullPath = System.IO.Path.GetFullPath(outputPath);
            var directory = System.IO.Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

            // 脚本里有中文注释，用不带 BOM 的 UTF-8 + chcp 65001，避免 cmd 把 BOM 当成第一行命令。
            var script = BuildLaunchScript(instance, preparation.InstanceDir, preparation.Command!);
            await File.WriteAllTextAsync(fullPath, script, new UTF8Encoding(false), ct).ConfigureAwait(false);

            AppServices.Log($"已导出启动脚本：{instance.Name} → {fullPath}");
            return (true, fullPath, null);
        }
        catch (OperationCanceledException)
        {
            return (false, null, "已取消导出启动脚本。");
        }
        catch (Exception ex)
        {
            AppServices.Log($"导出启动脚本失败：{instance.Name} - {ex}");
            return (false, null, "导出启动脚本失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 生成 Windows 批处理启动脚本：切到版本目录后执行与真实启动相同的 java 命令，
    /// 末尾 pause 让窗口保留，方便查看报错。
    /// </summary>
    private static string BuildLaunchScript(Instance instance, string instanceDir, IReadOnlyList<string> command)
    {
        var title = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name.Trim();
        var builder = new StringBuilder();
        builder.AppendLine("@echo off");
        builder.AppendLine("chcp 65001 >nul");
        builder.AppendLine("title " + EscapeCommandText($"Lively Craft Launcher - {title}"));
        builder.AppendLine(":: 此文件包含账户令牌，请勿分享");
        builder.AppendLine("set \"JAVA_TOOL_OPTIONS=\""); // 与真实启动一致：不继承外部 JVM 参数
        builder.AppendLine("cd /d " + QuoteBatchText(instanceDir));
        builder.AppendLine(QuoteBatchArgument(command[0]) + " "
                           + string.Join(' ', command.Skip(1).Select(QuoteBatchArgument)));
        builder.AppendLine("pause");
        return builder.ToString();
    }

    /// <summary>批处理里的路径 / 普通文本：整体用双引号包住，% 写成 %% 避免被当成变量展开。</summary>
    private static string QuoteBatchText(string text) => "\"" + text.Replace("%", "%%") + "\"";

    /// <summary>批处理里的单个启动参数：用双引号包住，内部引号转义成 \"（与 QuoteCommand 的规则一致）。</summary>
    private static string QuoteBatchArgument(string argument)
        => "\"" + argument.Replace("%", "%%").Replace("\"", "\\\"") + "\"";

    /// <summary>批处理普通文本（title 等）里的 cmd 元字符转义。</summary>
    private static string EscapeCommandText(string text)
        => text.Replace("^", "^^")
            .Replace("%", "%%")
            .Replace("&", "^&")
            .Replace("|", "^|")
            .Replace("<", "^<")
            .Replace(">", "^>")
            .Replace("(", "^(")
            .Replace(")", "^)");

    public void Kill()
    {
        _userRequestedStop = true;
        try
        {
            lock (_processes)
            {
                foreach (var p in _processes)
                {
                    try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
                }
                _processes.Clear();
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("结束游戏进程失败：" + ex.Message);
        }
    }

    /* ---------------- 参数组装 ---------------- */

    private static List<string> BuildCommand(
        VersionJson json,
        InstallResult installed,
        string javaPath,
        string instanceDir,
        Instance instance,
        Account account,
        Settings settings,
        int memory,
        string? serverAddress,
        string? jvmArgs,
        string? gameArgs,
        string? quickPlaySave)
    {
        const string classpathSeparator = ";";
        var classpath = ClasspathOf(json, installed.LibrariesDir, installed.ClientJar);
        var replacements = BuildReplacements(json, installed, instanceDir, instance, account, settings, classpath);

        var jvm = new List<string>
        {
            $"-Xmx{memory}M",
            $"-Xms{Math.Min(memory, 1024)}M",
        };
        if (!IsAscii(instanceDir))
        {
            jvm.Add("-Dfile.encoding=UTF-8");
            jvm.Add("-Dsun.stdout.encoding=UTF-8");
            jvm.Add("-Dsun.stderr.encoding=UTF-8");
        }

        var resolvedJvm = ResolveArguments(json.Arguments?.Jvm, replacements);
        if (resolvedJvm.Count > 0)
        {
            jvm.AddRange(resolvedJvm);
        }
        else
        {
            // 旧版本没有 arguments.jvm，手动补上 natives 与 classpath
            jvm.Add($"-Djava.library.path={installed.NativesDir}");
            jvm.Add("-cp");
            jvm.Add(string.Join(classpathSeparator, classpath));
        }

        // 设置里的 JVM 参数预设排在用户参数前面；用户自己写了同名参数时跳过预设里的那一项。
        var userJvm = SplitArgs(jvmArgs);
        jvm.AddRange(ResolvePresetArguments(settings.JvmPreset, userJvm));
        // 第三方账户追加 authlib-injector（-javaagent）与 API 主机参数。
        AuthlibInjector.AppendJvmArguments(jvm, account);
        jvm.AddRange(userJvm);
        NormalizeJvmOptionOrder(jvm);

        List<string> game;
        if (!string.IsNullOrWhiteSpace(json.MinecraftArguments))
        {
            game = SplitArgs(json.MinecraftArguments).Select(arg => Substitute(arg, replacements)).ToList();
        }
        else
        {
            game = ResolveArguments(json.Arguments?.Game, replacements);
        }

        if (!string.IsNullOrWhiteSpace(serverAddress))
        {
            var (host, port) = SplitAddress(serverAddress!);
            var target = port is null ? host : $"{host}:{port}";
            // 1.20+ 支持快速加入参数；旧版本回退到 --server / --port
            var supportsQuickPlay = json.Arguments?.Game?.Any(item =>
                item.Values.Contains("--quickPlayMultiplayer", StringComparer.Ordinal)) == true;
            if (supportsQuickPlay && !game.Contains("--quickPlayMultiplayer", StringComparer.Ordinal))
            {
                game.Add("--quickPlayMultiplayer");
                game.Add(target);
            }
            else if (!supportsQuickPlay)
            {
                game.Add("--server");
                game.Add(host);
                if (port is not null)
                {
                    game.Add("--port");
                    game.Add(port);
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(quickPlaySave))
        {
            // 「进入存档」：1.20+ 用 --quickPlaySingleplayer（参数是世界目录名），旧版本没有该参数，只能进主菜单。
            var supportsQuickPlay = json.Arguments?.Game?.Any(item =>
                item.Values.Contains("--quickPlayMultiplayer", StringComparer.Ordinal)) == true;
            if (supportsQuickPlay && !game.Contains("--quickPlaySingleplayer", StringComparer.Ordinal))
            {
                game.Add("--quickPlaySingleplayer");
                game.Add(quickPlaySave!.Trim());
            }
        }
        game.AddRange(SplitArgs(gameArgs));
        ApplyGameWindowSize(game, settings);

        var command = new List<string>(1 + jvm.Count + 1 + game.Count) { javaPath };
        command.AddRange(jvm);
        command.Add(json.MainClass);
        command.AddRange(game);
        return command;
    }

    /// <summary>设置里的 JVM 参数预设 → 一组 Aikar 风格参数（默认 / 兼容旧版为空）。</summary>
    internal static string[] JvmPresetArguments(string? preset) => (preset ?? "").Trim() switch
    {
        "Aikar（性能优化）" => new[]
        {
            // Aikar 的 G1 推荐参数（见 https://mcflags.emc.gs）：大内存客户端 / 服务器都能明显减少 GC 停顿。
            "-XX:+UseG1GC",
            "-XX:+ParallelRefProcEnabled",
            "-XX:MaxGCPauseMillis=200",
            "-XX:+UnlockExperimentalVMOptions",
            "-XX:+DisableExplicitGC",
            "-XX:+AlwaysPreTouch",
            "-XX:G1NewSizePercent=30",
            "-XX:G1MaxNewSizePercent=40",
            "-XX:G1HeapRegionSize=8M",
            "-XX:G1ReservePercent=20",
            "-XX:G1HeapWastePercent=5",
            "-XX:G1MixedGCCountTarget=4",
            "-XX:InitiatingHeapOccupancyPercent=15",
            "-XX:G1MixedGCLiveThresholdPercent=90",
            "-XX:G1RSetUpdatingPauseTimePercent=5",
            "-XX:SurvivorRatio=32",
            "-XX:+PerfDisableSharedMem",
            "-XX:MaxTenuringThreshold=1",
            "-Daikars.new.flags=true",
            "-Dusing.aikars.flags=https://mcflags.emc.gs",
        },
        "G1（低延迟）" => new[]
        {
            "-XX:+UseG1GC",
            "-XX:+ParallelRefProcEnabled",
            "-XX:MaxGCPauseMillis=50",
            "-XX:+UnlockExperimentalVMOptions",
            "-XX:G1NewSizePercent=20",
            "-XX:G1MaxNewSizePercent=40",
            "-XX:G1HeapRegionSize=16M",
            "-XX:G1ReservePercent=20",
            "-XX:G1HeapWastePercent=5",
            "-XX:G1MixedGCCountTarget=4",
            "-XX:InitiatingHeapOccupancyPercent=15",
            "-XX:G1MixedGCLiveThresholdPercent=90",
            "-XX:G1RSetUpdatingPauseTimePercent=5",
            "-XX:SurvivorRatio=32",
            "-XX:+PerfDisableSharedMem",
            "-XX:MaxTenuringThreshold=1",
        },
        "ZGC（大内存）" => new[] { "-XX:+UseZGC" },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// 计算要排在用户参数前面的预设参数：用户自己已经写了同一项（例如 -XX:+UseG1GC、
    /// -XX:MaxGCPauseMillis=50）时跳过预设里的那一项，避免 JVM 收到重复或互相冲突的参数。
    /// </summary>
    private static List<string> ResolvePresetArguments(string? preset, IReadOnlyList<string> userArguments)
    {
        var result = new List<string>();
        var userKeys = new HashSet<string>(userArguments.Select(FlagKey), StringComparer.Ordinal);
        foreach (var argument in JvmPresetArguments(preset))
        {
            if (!userKeys.Add(FlagKey(argument))) continue; // 用户已手动指定同名参数
            result.Add(argument);
        }
        return result;
    }

    /// <summary>取 JVM 参数名（忽略 +/- 开关与 =值），用于判断用户参数是否已经覆盖同一项。</summary>
    private static string FlagKey(string? argument)
    {
        var text = (argument ?? "").Trim();
        var equals = text.IndexOf('=');
        if (equals >= 0) text = text[..equals];
        if (text.StartsWith("-XX:+", StringComparison.Ordinal) || text.StartsWith("-XX:-", StringComparison.Ordinal))
        {
            return "-XX:" + text[5..];
        }
        return text;
    }

    private static Dictionary<string, string> BuildReplacements(
        VersionJson json,
        InstallResult installed,
        string instanceDir,
        Instance instance,
        Account account,
        Settings settings,
        List<string> classpath)
    {
        const string separator = ";";
        var uuid = (account.Uuid ?? "").Replace("-", "");
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["auth_player_name"] = account.Name,
            ["version_name"] = string.IsNullOrWhiteSpace(instance.Name) ? json.Id : instance.Name,
            ["game_directory"] = instanceDir,
            ["assets_root"] = installed.AssetsDir,
            ["game_assets"] = installed.AssetsDir,
            ["assets_index_name"] = json.AssetIndex?.Id ?? json.Assets ?? "legacy",
            ["auth_uuid"] = uuid,
            ["auth_access_token"] = AccountTokens.Get(account.Id) ?? "0",
            ["auth_session"] = AccountTokens.Get(account.Id) ?? "0",
            ["user_type"] = string.Equals(account.Type, "microsoft", StringComparison.OrdinalIgnoreCase) ? "msa" : "legacy",
            ["version_type"] = string.IsNullOrEmpty(json.Type) ? "release" : json.Type,
            ["natives_directory"] = installed.NativesDir,
            ["launcher_name"] = LauncherName,
            ["launcher_version"] = LauncherVersion,
            ["classpath"] = string.Join(separator, classpath),
            ["classpath_separator"] = separator,
            ["library_directory"] = installed.LibrariesDir,
            ["user_properties"] = "{}",
            ["clientid"] = "",
            ["auth_xuid"] = "",
            ["resolution_width"] = GameWindowWidth(settings).ToString(),
            ["resolution_height"] = GameWindowHeight(settings).ToString(),
        };
    }

    /// <summary>
    /// 设置里的「游戏窗口大小」→ 启动参数：全屏用 --fullscreen；
    /// 固定分辨率优先通过 ${resolution_width}/${resolution_height} 占位符替换（1.20+ 版本 JSON 自带 --width/--height），
    /// 旧版本没有这两个参数时才追加 --width/--height。
    /// </summary>
    private static void ApplyGameWindowSize(List<string> game, Settings settings)
    {
        if (string.Equals(settings.GameWindowSize, "全屏", StringComparison.Ordinal))
        {
            if (!game.Contains("--fullscreen", StringComparer.Ordinal)) game.Add("--fullscreen");
            return;
        }

        var (width, height) = GameWindowDimensions(settings);
        if (width <= 0 || height <= 0) return;
        if (game.Contains("--width", StringComparer.Ordinal)) return;
        game.Add("--width");
        game.Add(width.ToString());
        game.Add("--height");
        game.Add(height.ToString());
    }

    private static (int Width, int Height) GameWindowDimensions(Settings settings) => settings.GameWindowSize switch
    {
        "1280x720" => (1280, 720),
        "1920x1080" => (1920, 1080),
        // 游戏默认窗口尺寸（1.20+ 的 --width/--height 占位符会用到）
        _ => (854, 480),
    };

    private static int GameWindowWidth(Settings settings) => GameWindowDimensions(settings).Width;

    private static int GameWindowHeight(Settings settings) => GameWindowDimensions(settings).Height;

    /// <summary>classpath：按 group:artifact 去重（后出现的覆盖），排除 natives 分类器库，末尾追加 client jar。</summary>
    private static List<string> ClasspathOf(VersionJson json, string librariesDir, string clientJar)
    {
        var order = new List<string>();
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var library in json.Libraries)
        {
            if (!MojangClient.RuleAllows(library.Rules)) continue;
            var artifact = library.Downloads?.Artifact;
            var hasArtifact = !string.IsNullOrEmpty(artifact?.Url);
            // Fabric/Quilt 等加载器的库只有 maven base url + name（downloads 为 null），也要进 classpath
            var hasBaseUrl = library.Downloads is null && !string.IsNullOrEmpty(library.Url) && !string.IsNullOrEmpty(library.Name);
            if (!hasArtifact && !hasBaseUrl) continue;

            var parts = library.Name.Split(':');
            var classifier = parts.Length > 3 ? parts[3] : null;
            if (!string.IsNullOrEmpty(classifier)
                && classifier.StartsWith("natives", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var key = parts.Length > 1 ? parts[0] + ":" + parts[1] : library.Name;
            var relative = (artifact?.Path ?? MojangClient.LibraryPathFromName(library.Name))
                .Replace('/', Path.DirectorySeparatorChar);
            if (!byKey.ContainsKey(key)) order.Add(key);
            byKey[key] = Path.Combine(librariesDir, relative);
        }

        var classpath = order.Select(key => byKey[key]).ToList();
        if (File.Exists(clientJar)) classpath.Add(clientJar);
        return classpath;
    }

    private static List<string> ResolveArguments(
        IReadOnlyList<ArgumentItem>? arguments,
        Dictionary<string, string> replacements)
    {
        var result = new List<string>();
        if (arguments is null) return result;
        foreach (var item in arguments)
        {
            if (item.Rules is { Count: > 0 } && !MojangClient.RuleAllows(item.Rules)) continue;
            foreach (var value in item.Values) result.Add(Substitute(value, replacements));
        }
        return result;
    }

    private static string Substitute(string input, Dictionary<string, string> replacements)
        => Placeholder.Replace(input, match =>
            replacements.TryGetValue(match.Groups[1].Value, out var value) ? value : match.Value);

    /// <summary>按空白拆分参数（支持双引号包裹的含空格参数）。</summary>
    internal static List<string> SplitArgs(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var builder = new StringBuilder();
        var quoted = false;
        foreach (var ch in text)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (!quoted && char.IsWhiteSpace(ch))
            {
                if (builder.Length > 0)
                {
                    result.Add(builder.ToString());
                    builder.Clear();
                }
                continue;
            }
            builder.Append(ch);
        }
        if (builder.Length > 0) result.Add(builder.ToString());
        return result;
    }

    private static (string Host, string? Port) SplitAddress(string address)
    {
        var text = address.Trim();
        var index = text.LastIndexOf(':');
        if (index <= 0 || text.IndexOf(':') != index) return (text, null); // 没有端口，或 IPv6
        var host = text[..index];
        var port = text[(index + 1)..];
        return int.TryParse(port, out _) && port.Length > 0 ? (host, port) : (text, null);
    }

    /* ---------------- 日志与进程生命周期 ---------------- */

    private void HandleLine(string? line, string stream)
    {
        if (line is null) return;
        var text = line.TrimEnd('\r');
        lock (_logLock)
        {
            _logLines.Add(text);
            if (_logLines.Count > 4000) _logLines.RemoveRange(0, 1000);
        }
        try
        {
            LogReceived?.Invoke(text, stream);
        }
        catch (Exception ex)
        {
            AppServices.Log("日志事件处理失败：" + ex.Message);
        }
    }

    private void ClearLog()
    {
        lock (_logLock) _logLines.Clear();
    }

    private void StartExitMonitor(Process process, Instance instance, DateTime startedAt)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
                // 第二次同步等待用于确保异步输出读取器把剩余行全部交付
                process.WaitForExit();
            }
            catch
            {
                /* 进程可能已被强杀 */
            }

            await Task.Delay(80).ConfigureAwait(false);
            var exitCode = TryGetExitCode(process);
            var duration = DateTime.Now - startedAt;
            WriteLatestLog(instance, exitCode, duration);
            UpdateStats(instance, duration);
            // 退出游戏后自动备份（设置里开启才执行；在后台线程打包，不阻塞退出事件）。
            AutoBackupAfterExit(instance);

            // 退出后命令：不阻塞退出事件，失败只记日志
            if (!string.IsNullOrWhiteSpace(instance.PostExitCommand))
            {
                var instanceDir = ResolveInstanceDir(instance, Paths.GameDir(_store.Settings.GameDir));
                _ = RunShellCommandAsync(instance.PostExitCommand!, instanceDir, "退出后命令", CancellationToken.None);
            }

            try
            {
                Exited?.Invoke(exitCode);
            }
            catch (Exception ex)
            {
                AppServices.Log("退出事件处理失败：" + ex.Message);
            }
            AppServices.Log($"游戏退出：{instance.Name}，退出码 {exitCode?.ToString() ?? "未知"}，用时 {duration:hh\\:mm\\:ss}");

            // 释放进程句柄：旧实现把 Process 永久留在列表里，反复启动会累积句柄。
            try { lock (_runningInstances) _runningInstances.Remove(process.Id); } catch { /* 进程可能已释放 */ }
            lock (_processes) _processes.Remove(process);
            try
            {
                process.Dispose();
            }
            catch
            {
                /* 进程对象可能已被 Kill() 释放 */
            }
        });
    }

    /// <summary>当前所有仍在运行的版本 ID（支持多版本并行，同一版本可重复启动）。</summary>
    public IReadOnlyList<string> RunningInstanceIds
    {
        get
        {
            lock (_runningInstances)
            {
                var ids = new List<string>();
                foreach (var pair in _runningInstances.ToList())
                {
                    try
                    {
                        var process = System.Diagnostics.Process.GetProcessById(pair.Key);
                        if (process.HasExited) { _runningInstances.Remove(pair.Key); continue; }
                        ids.Add(pair.Value);
                    }
                    catch
                    {
                        _runningInstances.Remove(pair.Key);
                    }
                }
                return ids;
            }
        }
    }

    /// <summary>关闭某个版本的所有游戏进程。</summary>
    public void KillInstance(string instanceId)
    {
        _userRequestedStop = true;
        var pids = new List<int>();
        lock (_runningInstances)
        {
            foreach (var pair in _runningInstances.Where(pair => pair.Value == instanceId)) pids.Add(pair.Key);
        }
        foreach (var pid in pids)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程已退出。
            }
        }
    }

    /// <summary>
    /// 导入的版本目录名可能带加载器后缀（如「26.4-Fabric 0.20.1」）。加载器元数据查询需要纯游戏版本号，
    /// 这里提取第一个像版本号的部分（1.21.1 / 26.4 等）；没有则原样返回。
    /// </summary>
    private static string LoaderBaseVersionHint(string version)
    {
        var text = (version ?? "").Trim();
        if (text.Length == 0) return "";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d+(?:\.\d+)+$")) return text;
        var match = System.Text.RegularExpressions.Regex.Match(text, @"\d+(?:\.\d+)+");
        return match.Success ? match.Value : text;
    }
    private void WriteLatestLog(Instance instance, int? exitCode, TimeSpan duration)
    {
        try
        {
            Paths.EnsureCreated();
            var builder = new StringBuilder();
            builder.AppendLine("# Lively Craft Launcher 游戏日志");
            builder.AppendLine($"# 版本：{instance.Name} / 版本：{instance.Version} / 加载器：{instance.Loader}");
            builder.AppendLine($"# 开始：{DateTime.Now - duration:yyyy-MM-dd HH:mm:ss}  结束：{DateTime.Now:yyyy-MM-dd HH:mm:ss}  用时：{duration:hh\\:mm\\:ss}  退出码：{exitCode?.ToString() ?? "未知"}");
            builder.AppendLine();
            lock (_logLock)
            {
                foreach (var line in _logLines) builder.AppendLine(line);
            }
            File.WriteAllText(Path.Combine(Paths.LogsDir, "latest.log"), builder.ToString(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            AppServices.Log("写入最新日志失败：" + ex.Message);
        }
    }

    private void UpdateStats(Instance instance, TimeSpan duration)
    {
        try
        {
            var minutes = Math.Max(1, (int)Math.Round(duration.TotalMinutes));
            instance.PlayTime += minutes;
            instance.LastPlayed = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            // 「本周时长」需要跨周清零：旧实现只累加，实际显示的是累计值。
            EnsureWeekBucket(DateTimeOffset.Now);
            _store.Stats.TotalMinutes += minutes;
            _store.Stats.WeekMinutes += minutes;
            _store.Save();
        }
        catch (Exception ex)
        {
            AppServices.Log("更新游玩统计失败：" + ex.Message);
        }
    }

    /// <summary>跨周时把「本周时长」清零，并记录本周起点（周一 00:00）。</summary>
    private void EnsureWeekBucket(DateTimeOffset now)
    {
        var monday = StartOfWeek(now).ToUnixTimeMilliseconds();
        if (_store.Stats.WeekStartUnix == monday) return;
        _store.Stats.WeekStartUnix = monday;
        _store.Stats.WeekMinutes = 0;
    }

    /// <summary>本周一的本地 0 点（.NET 的 DayOfWeek 周日为 0，这里统一按周一起算）。</summary>
    private static DateTimeOffset StartOfWeek(DateTimeOffset now)
    {
        var daysSinceMonday = ((int)now.DayOfWeek + 6) % 7;
        var local = now.Date.AddDays(-daysSinceMonday);
        return new DateTimeOffset(local, now.Offset);
    }

    /// <summary>
    /// 退出游戏后按设置自动备份该版本（存档 + 配置 + 模组），并按保留份数清理旧自动备份。
    /// 失败只写日志：备份不应该影响游戏退出 / 启动器关闭。
    /// </summary>
    private void AutoBackupAfterExit(Instance instance)
    {
        try
        {
            var settings = _store.Settings;
            if (!settings.AutoBackupOnExit) return;
            var info = AppServices.Backups.CreateAuto(_store, instance, settings.AutoBackupKeep);
            if (info is not null)
            {
                AppServices.Log($"退出自动备份完成：{info.Name}（{info.SizeText}）");
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("退出自动备份失败：" + ex.Message);
        }
    }

    private string BuildEarlyExitError(int? exitCode)
    {
        string[] tail;
        lock (_logLock)
        {
            tail = _logLines.TakeLast(12).ToArray();
        }
        var text = string.Join(Environment.NewLine, tail);
        var reason = exitCode is null or 0
            ? "游戏进程已退出。"
            : $"游戏进程启动后立即退出（退出码 {exitCode}）。";
        if (string.IsNullOrWhiteSpace(text)) return reason;
        return reason + Environment.NewLine + "日志末尾：" + Environment.NewLine + text;
    }

    /// <summary>等待游戏窗口出现的结果。</summary>
    private enum GameWindowState
    {
        Shown,
        Exited,
        TimedOut,
    }

    /// <summary>
    /// 等待游戏窗口出现：轮询进程的 MainWindowHandle（Minecraft 创建并显示窗口后才有值）。
    /// 进程提前退出返回 <see cref="GameWindowState.Exited"/>；
    /// 超过 180 秒仍未出现返回 <see cref="GameWindowState.TimedOut"/>（调用方按启动成功处理并记日志）。
    /// 启动流程一旦拉起进程就不再响应页面级取消，避免把已开始启动的游戏丢在半路。
    /// </summary>
    private static async Task<GameWindowState> WaitForGameWindowAsync(Process process, IProgress<LaunchProgress>? progress)
    {
        const int timeoutMs = 180_000;
        var started = Stopwatch.StartNew();
        var reported = false;
        while (started.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (process.HasExited) return GameWindowState.Exited;
                process.Refresh();
                if (process.MainWindowHandle != IntPtr.Zero) return GameWindowState.Shown;
                // 个别 Java / 启动器组合下 Process.MainWindowHandle 可能保持 0（如窗口由子线程创建），
                // 退回到按 PID 枚举顶层可见窗口，避免一直等到超时。
                if (TryFindVisibleWindow(process.Id)) return GameWindowState.Shown;
            }
            catch
            {
                return GameWindowState.Exited;
            }

            if (!reported)
            {
                reported = true;
                // 不要低于「启动 Java 进程」的进度（97%），否则界面进度条会倒退。
                progress?.Report(new LaunchProgress { Stage = "running", Detail = "等待游戏窗口出现…", Percent = 99 });
            }

            try
            {
                await Task.Delay(150).ConfigureAwait(false);
            }
            catch
            {
                return process.HasExited ? GameWindowState.Exited : GameWindowState.TimedOut;
            }
        }

        return process.HasExited ? GameWindowState.Exited : GameWindowState.TimedOut;
    }

    /// <summary>按进程 ID 枚举顶层可见且带标题的窗口（Process.MainWindowHandle 的兜底）。</summary>
    private static bool TryFindVisibleWindow(int processId)
    {
        var found = false;
        try
        {
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd) || GetWindowTextLength(hWnd) <= 0) return true;
                GetWindowThreadProcessId(hWnd, out var ownerPid);
                if (ownerPid != processId) return true;
                found = true;
                return false;
            }, IntPtr.Zero);
        }
        catch
        {
            /* 枚举失败时继续用 MainWindowHandle 判断 */
        }
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

    /// <summary>按设置调整游戏进程优先级（失败不影响启动，例如权限不足）。</summary>
    private static void ApplyProcessPriority(Process process, string? label)
    {
        try
        {
            process.PriorityClass = label switch
            {
                "低" => ProcessPriorityClass.BelowNormal,
                "高" => ProcessPriorityClass.High,
                _ => ProcessPriorityClass.Normal,
            };
        }
        catch (Exception ex)
        {
            AppServices.Log("设置游戏进程优先级失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 用 cmd /c 执行版本的前置 / 后置命令，输出写入启动器日志；返回是否成功（退出码 0）。
    /// </summary>
    private static async Task<bool> RunShellCommandAsync(
        string command,
        string workingDir,
        string label,
        CancellationToken ct)
    {
        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                WorkingDirectory = Directory.Exists(workingDir) ? workingDir : Paths.Root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(command);

            using var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) AppServices.Log($"[{label}] {e.Data}");
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) AppServices.Log($"[{label}] {e.Data}");
            };

            if (!process.Start())
            {
                AppServices.Log($"[{label}] 无法启动 cmd.exe。");
                return false;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    /* ignore */
                }
                AppServices.Log($"[{label}] 执行超时或被取消：{command}");
                return false;
            }

            process.WaitForExit();
            AppServices.Log($"[{label}] {command} → 退出码 {process.ExitCode}");
            return process.ExitCode == 0;
        }
        catch (Exception ex)
        {
            AppServices.Log($"[{label}] 执行失败：{ex.Message}");
            return false;
        }
    }

    private static int? TryGetPid(Process process)
    {
        try
        {
            return process.Id;
        }
        catch
        {
            return null;
        }
    }

    private static int? TryGetExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch
        {
            return null;
        }
    }

    private static string QuoteCommand(IReadOnlyList<string> command)
        => string.Join(' ', command.Select(argument => argument.Contains(' ') || argument.Contains('"')
            ? "\"" + argument.Replace("\"", "\\\"") + "\""
            : argument));

    private static bool IsAscii(string text)
    {
        foreach (var ch in text)
        {
            if (ch > 0x7F) return false;
        }
        return true;
    }

    private static LaunchResult Fail(string error) => new() { Ok = false, Error = error };

    /// <summary>全局进度标题里用的版本名（名称为空时退回版本号 / 占位文案）。</summary>
    private static string InstanceLabel(Instance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Name)) return instance.Name.Trim();
        return string.IsNullOrWhiteSpace(instance.Version) ? "版本" : instance.Version.Trim();
    }

    /// <summary>把异常信息压成一句短文案，供右下角全局进度的收尾提示使用。</summary>
    private static string ShortMessage(string? text, int maxLength = 60)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var oneLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= maxLength ? oneLine : oneLine[..maxLength] + "…";
    }

    /// <summary>取第一个非空白的值（版本设置优先，回退全局设置）。</summary>
    private static void NormalizeJvmOptionOrder(List<string> jvm)
    {
        const string unlock = "-XX:+UnlockExperimentalVMOptions";
        var experimental = new[] { "-XX:G1NewSizePercent", "-XX:G1MaxNewSizePercent", "-XX:G1HeapRegionSize" };
        var unlockIndex = jvm.FindIndex(arg => string.Equals(arg, unlock, StringComparison.Ordinal));
        var earliest = -1;
        for (var i = 0; i < jvm.Count; i++)
        {
            if (experimental.Any(prefix => jvm[i].StartsWith(prefix, StringComparison.Ordinal)))
            {
                earliest = i;
                break;
            }
        }
        if (earliest < 0) return;
        if (unlockIndex < 0) jvm.Insert(earliest, unlock);
        else if (unlockIndex > earliest)
        {
            jvm.RemoveAt(unlockIndex);
            jvm.Insert(earliest, unlock);
        }
    }

    private static string FirstNonEmpty(string? first, string? second)
        => !string.IsNullOrWhiteSpace(first) ? first.Trim() : (second ?? "").Trim();

    /// <summary>
    /// 计算 -Xmx：版本显式内存优先；否则按「自动分配内存」设置取物理内存的 1/4（1–8 GB），
    /// 否则用全局设置值。下限 512 MB（旧实现强制抬到 1024，会无视用户在小内存机器上的选择）。
    /// </summary>
    private static int ResolveMemory(Instance instance, Settings settings)
    {
        if (instance.MemoryMb is > 0) return Math.Clamp(instance.MemoryMb.Value, 512, 65536);
        if (settings.AutoMemory) return ViewModels.PageUi.AutoMemoryMb();
        return Math.Clamp(settings.MemoryMb > 0 ? settings.MemoryMb : 4096, 512, 65536);
    }

    /* ---------------- 版本目录 ---------------- */

    /// <summary>版本目录：Instance.Path 优先；为空时回退到 &lt;gameDir&gt;/versions/&lt;Name&gt;。</summary>
    private static string ResolveInstanceDir(Instance instance, string gameDir)
    {
        if (!string.IsNullOrWhiteSpace(instance.Path))
        {
            return Environment.ExpandEnvironmentVariables(instance.Path.Trim());
        }
        var name = string.IsNullOrWhiteSpace(instance.Name)
            ? (string.IsNullOrWhiteSpace(instance.Version) ? "instance" : instance.Version)
            : instance.Name;
        return Path.Combine(gameDir, "versions", Paths.SafeFolderName(name));
    }

    private static void PrepareInstanceDir(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var sub in new[] { "mods", "resourcepacks", "shaderpacks", "saves", "screenshots", "config", "logs", "backups" })
        {
            Directory.CreateDirectory(Path.Combine(dir, sub));
        }
    }

    /// <summary>
    /// 把 options.txt 的 lang 同步成系统语言。
    /// 关键：非版本隔离的实例，游戏实际读取的是游戏根目录的 options.txt，而不是版本目录；
    /// 旧实现只看版本目录，导致「启动游戏后语言没有同步」。
    /// </summary>
    private void EnsureLanguage(Instance instance, string gameDir, string instanceDir, bool syncSystemLanguage)
    {
        try
        {
            var target = ResolveOptionsFile(instance, gameDir, instanceDir, mustExist: true);
            if (target is null) return;
            var lines = File.ReadAllLines(target).ToList();
            var desired = "lang:" + LocaleService.MinecraftLanguage();
            var index = lines.FindIndex(l => l.StartsWith("lang:", StringComparison.OrdinalIgnoreCase));
            if (!syncSystemLanguage)
            {
                // 关闭同步时只在完全没有 lang 行时补一个默认值，不覆盖玩家自己的选择。
                if (index < 0) File.AppendAllText(target, Environment.NewLine + desired + Environment.NewLine);
                return;
            }
            if (index >= 0)
            {
                if (string.Equals(lines[index], desired, StringComparison.OrdinalIgnoreCase)) return;
                lines[index] = desired;
            }
            else
            {
                lines.Add(desired);
            }
            File.WriteAllLines(target, lines);
            AppServices.Log($"已同步游戏语言：{target} → {desired}");
        }
        catch
        {
            /* 同步失败不影响启动 */
        }
    }

    /// <summary>
    /// 找到该实例实际生效的 options.txt：版本目录优先；版本不隔离时回退游戏根目录。
    /// <paramref name="mustExist"/> 为 true 时只返回已存在的文件（用于读取 / 原地修改）。
    /// </summary>
    private string? ResolveOptionsFile(Instance instance, string gameDir, string instanceDir, bool mustExist)
    {
        var candidates = new List<string> { Path.Combine(instanceDir, "options.txt") };
        if (!instance.VersionIsolation)
        {
            try
            {
                candidates.Add(Path.Combine(gameDir, "options.txt"));
            }
            catch
            {
                /* 游戏目录非法时只用版本目录 */
            }
        }
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return mustExist ? null : candidates[0];
    }

    private void WriteOptionsIfMissing(Instance instance, string gameDir, string instanceDir)
    {
        try
        {
            var target = ResolveOptionsFile(instance, gameDir, instanceDir, mustExist: false);
            if (target is null || File.Exists(target)) return;
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(target,
                $"version:{instance.Version}{Environment.NewLine}lang:{LocaleService.MinecraftLanguage()}{Environment.NewLine}fov:85{Environment.NewLine}mouseSensitivity:0.54{Environment.NewLine}renderDistance:12{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch
        {
            /* 写配置失败不影响安装 */
        }
    }

    /// <summary>
    /// 决定修复校验 / OptiFine 检测应使用的游戏目录：
    /// 普通隔离版本、Prism / MultiMC 共享根、已有 .minecraft 共用版本使用所属游戏目录（带 versions）；
    /// Modrinth App 等共享 profile 根没有 versions 目录，修复时版本文件会装进当前游戏目录，
    /// 因此当前游戏目录已有该版本 JSON（基础版本或加载器版本）时回退到当前游戏目录。
    /// </summary>
    internal static string ResolveVerificationGameDir(Instance instance, string ownerGameDir, string currentGameDir)
    {
        var owner = (ownerGameDir ?? "").Trim();
        var current = (currentGameDir ?? "").Trim();
        if (owner.Length == 0) return current;
        if (current.Length == 0) return owner;
        try
        {
            var ownerFull = Path.GetFullPath(owner).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var currentFull = Path.GetFullPath(current).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(ownerFull, currentFull, StringComparison.OrdinalIgnoreCase)) return owner;
            // 所属目录是游戏根（带 versions）：普通隔离版本 / Prism 共享根 / 已有 .minecraft 共用，保持原语义。
            if (Directory.Exists(Path.Combine(owner, "versions"))) return owner;
            // 共享 profile 根：当前游戏目录确实已有该实例的版本 JSON（基础或加载器）时才回退。
            if (FindInstanceVersionJson(instance, current) is not null) return current;
        }
        catch
        {
            /* 路径异常时退回所属游戏目录 */
        }
        return owner;
    }

    /// <summary>
    /// 找到实例实际使用的本地版本 JSON。
    /// 先按实例 Version 找 versions/&lt;Version&gt;/&lt;Version&gt;.json；再按加载器命名（Fabric / Quilt / Forge /
    /// NeoForge / OptiFine）与 versions 目录扫描找加载器版本 JSON；最后回退实例目录顶层 JSON
    /// （排除 Modrinth App 的 profile.json，它不是 Minecraft 版本 JSON）。
    /// </summary>
    internal static string? FindInstanceVersionJson(Instance instance, string gameDir)
    {
        var version = (instance.Version ?? "").Trim();
        if (version.Length == 0 || !Paths.IsSafeVersionId(version)) return null;
        var versionsDir = Path.Combine(gameDir, "versions");

        // 1. 原版 / 已合并 / 旧导入：versions/<Version>/<Version>.json
        var direct = Path.Combine(versionsDir, version, version + ".json");
        if (File.Exists(direct)) return direct;

        var loader = (instance.Loader ?? "vanilla").Trim().ToLowerInvariant();
        var loaderVersion = (instance.LoaderVersion ?? "").Trim();
        var match = Regex.Match(version, @"\d+(?:\.\d+)+");
        var baseVersion = match.Success ? match.Value : version;

        // 2. 按加载器常见目录名直接定位
        var candidates = new List<string>();
        if (loader is "fabric" or "quilt" && loaderVersion.Length > 0)
        {
            candidates.Add($"{loader}-loader-{loaderVersion}-{baseVersion}");
            if (!string.Equals(baseVersion, version, StringComparison.OrdinalIgnoreCase))
                candidates.Add($"{loader}-loader-{loaderVersion}-{version}");
        }
        if (loader is "forge" or "neoforge" && loaderVersion.Length > 0)
        {
            candidates.Add($"{baseVersion}-forge-{loaderVersion}");
            candidates.Add($"{version}-forge-{loaderVersion}");
            candidates.Add($"forge-{baseVersion}-{loaderVersion}");
            candidates.Add($"neoforge-{loaderVersion}");
        }
        if (loader == "optifine" && loaderVersion.Length > 0) candidates.Add(loaderVersion);
        foreach (var id in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Paths.IsSafeVersionId(id)) continue;
            var path = Path.Combine(versionsDir, id, id + ".json");
            if (File.Exists(path)) return path;
        }

        // 3. 扫描 versions 下加载器版本目录（兼容自定义 / 导入 / 安装器生成的命名）
        try
        {
            if (Directory.Exists(versionsDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(versionsDir))
                {
                    var id = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(id)) continue;
                    var path = Path.Combine(dir, id + ".json");
                    if (!File.Exists(path)) continue;
                    if (LoaderDirMatches(id, loader, loaderVersion, version, baseVersion)) return path;
                }
            }
        }
        catch
        {
            /* 目录不可读时继续走实例目录兜底 */
        }

        // 4. 共享根 / 外部实例：目录顶层 JSON（Modrinth App 的 profile.json 不是版本 JSON，必须排除）
        try
        {
            var instanceDir = ResolveInstanceDir(instance, gameDir);
            if (Directory.Exists(instanceDir))
            {
                foreach (var file in Directory.EnumerateFiles(instanceDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    if (string.Equals(Path.GetFileName(file), "profile.json", StringComparison.OrdinalIgnoreCase)) continue;
                    return file;
                }
            }
        }
        catch
        {
            /* 目录不可读时按找不到版本 JSON 处理 */
        }
        return null;
    }

    private static bool LoaderDirMatches(string id, string loader, string loaderVersion, string version, string baseVersion)
    {
        if (loader is "fabric" or "quilt")
        {
            return id.StartsWith(loader + "-loader-", StringComparison.OrdinalIgnoreCase)
                   && (loaderVersion.Length == 0 || id.Contains("-" + loaderVersion + "-", StringComparison.OrdinalIgnoreCase))
                   && (id.Contains(baseVersion, StringComparison.OrdinalIgnoreCase)
                       || id.Contains(version, StringComparison.OrdinalIgnoreCase));
        }
        if (loader == "forge")
        {
            return (id.StartsWith(baseVersion + "-forge", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("forge-" + baseVersion, StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith(version + "-forge", StringComparison.OrdinalIgnoreCase))
                   && (loaderVersion.Length == 0 || id.Contains(loaderVersion, StringComparison.OrdinalIgnoreCase));
        }
        if (loader == "neoforge")
        {
            return id.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase)
                   && (loaderVersion.Length == 0 || id.Contains(loaderVersion, StringComparison.OrdinalIgnoreCase));
        }
        if (loader == "optifine")
        {
            return id.Contains("optifine", StringComparison.OrdinalIgnoreCase)
                   && (loaderVersion.Length == 0
                       || id.Equals(loaderVersion, StringComparison.OrdinalIgnoreCase)
                       || id.Contains(loaderVersion, StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    /// <summary>
    /// 检查版本安装后真正需要的文件是否齐全（修复按钮 / 安装完成后调用）。
    /// 只做本地检查，不联网：版本 JSON、原版客户端 jar，以及加载器版本通过 inheritsFrom 指向的基础版本 jar。
    /// 返回缺失项的中文清单；为空表示基础文件齐全。
    /// </summary>
    public static IReadOnlyList<string> VerifyInstanceFiles(Instance instance, string gameDir)
    {
        var missing = new List<string>();
        var version = (instance.Version ?? "").Trim();
        if (!Paths.IsSafeVersionId(version))
        {
            missing.Add("Minecraft 版本号无效");
            return missing;
        }

        var jsonPath = FindInstanceVersionJson(instance, gameDir);
        if (jsonPath is null)
        {
            missing.Add("版本 JSON");
            return missing;
        }
        var versionDir = Path.GetDirectoryName(jsonPath) ?? Path.Combine(gameDir, "versions", version);
        var effectiveId = Path.GetFileNameWithoutExtension(jsonPath);

        string? baseVersion = null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            if (doc.RootElement.TryGetProperty("inheritsFrom", out var parent)
                && parent.ValueKind == JsonValueKind.String
                && Paths.IsSafeVersionId(parent.GetString()))
            {
                baseVersion = parent.GetString()!.Trim();
            }
        }
        catch
        {
            // JSON 损坏时 InstallAsync 会重新写入；这里只把 JSON 缺失列为问题。
        }

        var vanilla = string.IsNullOrWhiteSpace(instance.Loader)
                      || string.Equals(instance.Loader, "vanilla", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(instance.Loader, "optifine", StringComparison.OrdinalIgnoreCase);
        var clientJar = Path.Combine(versionDir, effectiveId + ".jar");
        var baseJar = baseVersion is not null
            ? Path.Combine(gameDir, "versions", baseVersion, baseVersion + ".jar")
            : Path.Combine(gameDir, "versions", version, version + ".jar");
        if (vanilla)
        {
            // 原版：客户端 jar 在版本 JSON 同目录；OptiFine 等继承版本的基础 jar 也可接受。
            if (!File.Exists(clientJar) && !File.Exists(baseJar))
            {
                missing.Add("客户端 jar");
            }
        }
        else if (baseVersion is not null)
        {
            // 加载器版本本身通常没有 jar，客户端文件来自 inheritsFrom 的基础版本。
            if (!File.Exists(baseJar) && !File.Exists(clientJar))
            {
                missing.Add($"基础版本 {baseVersion} 的客户端 jar");
            }
        }

        return missing;
    }

    private static int CountMods(string instanceDir)
    {
        try
        {
            var modsDir = Path.Combine(instanceDir, "mods");
            return Directory.Exists(modsDir) ? Directory.GetFiles(modsDir, "*.jar").Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>同步执行进度回调（避免 Progress&lt;T&gt; 依赖 SynchronizationContext）。</summary>
    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public InlineProgress(Action<T> handler) => _handler = handler;

        public void Report(T value) => _handler(value);
    }
}
