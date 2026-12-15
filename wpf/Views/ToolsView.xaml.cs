using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 「工具」页面：参考 LCML 的工具区，左侧自有菜单（日志分析 / 日志分享 / 存储与清理），
/// 右侧是对应分区。所有功能只读本地文件、全部在本机完成：
/// 日志分析复用 <see cref="CrashAnalyzer"/> 的规则；日志分享默认只写本地 txt，可在用户确认后可选上传到第三方 mclo.gs；
/// 清理只删启动器缓存 / 日志 / 下载残片，绝不碰存档与模组。
/// 「截图」与「投影」已移到「版本设置」页（InstanceSettingsView），这里不再保留对应分区。
/// </summary>
public partial class ToolsView : UserControl
{
    /// <summary>默认分区：日志分析。</summary>
    public const string DefaultSection = "analyze";

    private const string SectionAnalyze = "analyze";
    private const string SectionShare = "share";
    private const string SectionCleanup = "cleanup";

    /// <summary>清理时永不进入的目录名：存档 / 模组 / 资源包 / 光影 / 备份。</summary>
    private static readonly string[] ProtectedDirectoryNames = { "saves", "mods", "resourcepacks", "shaderpacks", "backups" };

    /// <summary>关键词兜底规则：CrashAnalyzer 只覆盖游戏崩溃，这里补上启动器日志 / 网络 / 校验 / 登录等常见问题。</summary>
    private static readonly KeywordRule[] KeywordRules =
    {
        new()
        {
            Label = "文件权限不足",
            Summary = "日志显示文件读写被拒绝，常见原因是权限不足、文件被占用或被安全软件拦截。",
            Pattern = new Regex(
                @"UnauthorizedAccessException|Access to the path .* is denied|拒绝访问|Permission denied|Could not open file|The process cannot access the file",
                RegexOptions.IgnoreCase),
            Detail = "游戏或启动器无法创建 / 写入目标文件，常见于受保护目录（例如 C:\\Program Files）或被其它程序占用的文件。",
            Suggestions = new[]
            {
                "把游戏目录移到普通文件夹，不要放在 C:\\Program Files 下。",
                "关闭占用游戏目录的程序（另一个启动器 / 游戏版本），并把启动器加入安全软件白名单。",
            },
        },
        new()
        {
            Label = "网络连接失败",
            Summary = "日志显示网络请求失败或超时，下载与登录都会因此中断。",
            Pattern = new Regex(
                @"UnknownHostException|SocketTimeoutException|Connection timed out|Connection reset|SSLHandshakeException|ConnectException|网络连接失败|连接超时|网络不可用",
                RegexOptions.IgnoreCase),
            Detail = "启动器或游戏没有成功连上服务器，可能是断网、DNS 解析失败、代理设置错误或镜像站不可用。",
            Suggestions = new[]
            {
                "确认当前网络可用，然后到「设置 → 下载 → 网络」检查代理模式与地址。",
                "官方源下载慢时可以换成 BMCLAPI 镜像后重试。",
            },
        },
        new()
        {
            Label = "文件校验失败",
            Summary = "下载的文件校验失败或大小不正确，通常是下载中断、磁盘写满或被安全软件改写。",
            Pattern = new Regex(
                @"SHA1 校验失败|校验失败|文件大小不符|InvalidDataException|CRC32|Unexpected end of file|下载不完整",
                RegexOptions.IgnoreCase),
            Detail = "启动器在完整性校验时发现文件与官方清单不一致，会重新下载；反复失败一般与网络或磁盘有关。",
            Suggestions = new[]
            {
                "重试下载；如果一直失败，换一个下载源并确认磁盘剩余空间充足。",
                "检查安全软件是否在写入过程中拦截或删除了游戏文件，必要时把游戏目录加入白名单。",
            },
        },
        new()
        {
            Label = "账户登录失效",
            Summary = "日志显示登录状态无效或验证失败，需要重新登录账户。",
            Pattern = new Regex(
                @"Invalid session|Failed to verify username|AuthenticationException|登录已过期|请重新登录|401 Unauthorized",
                RegexOptions.IgnoreCase),
            Detail = "微软账户的登录令牌会定期过期，离线 / 第三方账户也可能因为服务端验证失败而无法进入服务器。",
            Suggestions = new[]
            {
                "到「账户」页重新登录当前账户，再重新启动游戏。",
                "联机时确认服务器允许当前账户的登录方式（正版 / 离线）。",
            },
        },
        new()
        {
            Label = "Java / 依赖缺失",
            Summary = "日志显示缺少类或 Java 版本不匹配，通常是 Java 版本选错、模组缺少前置或启动参数不完整。",
            Pattern = new Regex(
                @"ClassNotFoundException|NoClassDefFoundError|Could not find or load main class|UnsupportedClassVersionError|Unsupported class file major version",
                RegexOptions.IgnoreCase),
            Detail = "Java 无法加载日志里提到的类：可能是 Java 大版本不对（1.20.5+ 需要 Java 21，1.17+ 需要 Java 17，1.12.2 需要 Java 8），也可能是模组缺少前置。",
            Suggestions = new[]
            {
                "到「设置 → 启动 → Java 路径」确认 Java 版本与游戏版本匹配，或让启动器重新检测。",
                "到版本页点「检查并修复」补全游戏文件；装模组时补齐对应的前置模组。",
            },
        },
        new()
        {
            Label = "模组注入冲突",
            Summary = "日志显示 Mixin 注入失败，通常是模组之间功能冲突或版本不兼容。",
            Pattern = new Regex(@"Mixin apply failed|MixinTransformerError|Mixin.*?(?:failed|error)", RegexOptions.IgnoreCase),
            Detail = "多个模组试图修改同一段游戏代码，或 OptiFine 与 Sodium / Iris / Embeddium 等同装。",
            Suggestions = new[]
            {
                "禁用最近安装的模组，逐个排除冲突来源。",
                "OptiFine 不能和 Sodium / Iris / Embeddium 同时安装，只保留一种渲染方案。",
            },
        },
        new()
        {
            Label = "模组文件异常",
            Summary = "加载器无法读取某个模组文件，可能是下载不完整或版本不匹配。",
            Pattern = new Regex(@"Failed to load mod|Invalid mod file|Mod file .* is not a valid|failed to load mod",
                RegexOptions.IgnoreCase),
            Detail = "模组 jar 损坏、0 KB、下载不完整，或模组与当前游戏 / 加载器版本不匹配。",
            Suggestions = new[]
            {
                "删除日志里提到的模组文件后重新下载。",
                "确认模组支持当前游戏版本与加载器版本（Fabric / Forge / NeoForge）。",
            },
        },
        new()
        {
            Label = "磁盘空间不足",
            Summary = "日志显示磁盘空间不足，安装与下载可能因此中断。",
            Pattern = new Regex(@"not enough space on the disk|磁盘空间不足|No space left on device", RegexOptions.IgnoreCase),
            Detail = "目标磁盘的剩余空间不足以写入下载文件或游戏文件。",
            Suggestions = new[]
            {
                "清理磁盘空间后重试；也可以先用本页「存储与清理」清掉缓存与旧日志。",
                "确认游戏目录所在的磁盘还有充足空间（大型整合包建议预留 10 GB 以上）。",
            },
        },
        new()
        {
            Label = "世界 / 存档可能损坏",
            Summary = "日志里出现了世界数据或区块读取失败的信息。",
            Pattern = new Regex(@"LevelFormatException|Chunk.*corrupt|Invalid level data|世界.*损坏|存档.*损坏|world.*corrupt",
                RegexOptions.IgnoreCase),
            Detail = "存档文件可能损坏或被中断的写入破坏；处理前请先备份，不要直接删除世界。",
            Suggestions = new[]
            {
                "先备份整个 saves 目录，再从存档页的历史备份里恢复。",
                "确认磁盘健康与剩余空间，避免游戏运行中强制结束进程。",
            },
        },
        new()
        {
            Label = "崩溃报告 / 致命错误",
            Summary = "日志里出现了崩溃报告或 JVM 致命错误，游戏没有正常退出。",
            Pattern = new Regex(
                @"---- Minecraft Crash Report ----|A fatal error has been detected by the Java Runtime|EXCEPTION_ACCESS_VIOLATION|java\.lang\.OutOfMemoryError",
                RegexOptions.IgnoreCase),
            Detail = "日志包含崩溃报告标记，具体原因通常在报告开头；内存不足时会同时出现 OutOfMemoryError。",
            Suggestions = new[]
            {
                "查看崩溃报告最前面的描述与 Caused by 行，那里通常写明根因。",
                "临时禁用最近安装的模组；大型整合包可以到版本设置里适当提高内存。",
            },
        },
    };

    private readonly Store _store;

    private readonly ObservableCollection<CleanupItem> _cleanupItems = new();
    private readonly List<CleanupItem> _cleanupAll = new();

    /// <summary>当前分区：切页 / 刷新后保持所在分区。</summary>
    private string _section = SectionAnalyze;

    /// <summary>当前分区是否已经加载过数据（避免 Shell 传入分区时重复扫描大目录）。</summary>
    private bool _sectionLoaded;

    /// <summary>当前分析的日志文件（内存日志为空串）与读到的行。</summary>
    private string _logPath = "";
    private List<string>? _logLines;

    /// <summary>最近一次分析结果的纯文本（复制 / 分享用）。</summary>
    private string _analysisText = "";

    /// <summary>最近一次生成的分享报告路径。</summary>
    private string _sharePath = "";

    /// <summary>最近一次生成的分享报告正文（上传前会再按需生成；不落盘也能上传）。</summary>
    private string _shareReport = "";

    /// <summary>最近一次成功上传得到的 mclo.gs 公开链接；空串表示尚未上传。</summary>
    private string _shareUrl = "";

    /// <summary>上传进行中的防重入标记。</summary>
    private bool _shareUploading;

    public ToolsView(Store store, string sub = DefaultSection, bool embedded = false)
    {
        InitializeComponent();
        _store = store;
        if (embedded)
        {
            // 嵌入设置页时隐藏工具自己的左侧栏与页头，避免和设置子菜单形成双栏。
            NavColumn.Visibility = Visibility.Collapsed;
            PageHeader.Visibility = Visibility.Collapsed;
            SectionScroll.Margin = new Thickness(0);
            if (SectionScroll.Parent is Grid host && host.ColumnDefinitions.Count > 0)
            {
                host.ColumnDefinitions[0].Width = new GridLength(0);
            }
        }

        RecentLogsList.ItemsSource = _recentLogs;
        RefreshRecentLogs();
        AnalyzeFactorList.ItemsSource = Array.Empty<FactorItem>();
        CleanupList.ItemsSource = _cleanupItems;

        ApplySection(sub, scrollToTop: false);
    }

    private readonly ObservableCollection<RecentLogItem> _recentLogs = new();

    public sealed record RecentLogItem(string Name, string TimeText, string Path);

    private void RefreshRecentLogs()
    {
        _recentLogs.Clear();
        var dirs = new List<string> { Paths.LogsDir };
        try
        {
            if (_store.Instances is { Count: > 0 })
            {
                foreach (var instance in _store.Instances)
                {
                    var baseDir = PageUi.InstanceDir(_store, instance);
                    dirs.Add(Path.Combine(baseDir, "logs"));
                    dirs.Add(Path.Combine(baseDir, "crash-reports"));
                }
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("扫描日志目录失败：" + ex.Message);
        }

        var files = new List<FileInfo>();
        foreach (var dir in dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                files.AddRange(Directory.GetFiles(dir)
                    .Where(path => path.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                    .Select(path => new FileInfo(path)));
            }
            catch
            {
                // 单个目录不可读时忽略。
            }
        }

        foreach (var file in files.OrderByDescending(file => file.LastWriteTime).Take(12))
        {
            _recentLogs.Add(new RecentLogItem(
                file.Name,
                $"{file.Directory?.Name ?? "logs"} · {file.LastWriteTime:MM-dd HH:mm} · {FormatSize(file.Length)}",
                file.FullName));
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B",
    };

    private void AnalyzeRecentLog_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path } && File.Exists(path))
        {
            AnalyzeLogFile(path);
        }
    }
    private Window? Owner => Window.GetWindow(this);

    /* ==================== 分区切换 ==================== */

    /// <summary>切换到工具页的某个分区；Shell 打开 / 复用缓存的页面时也会调用。</summary>
    public void ApplySection(string? key, bool scrollToTop = true)
    {
        var target = NormalizeSection(key);
        var reload = !_sectionLoaded || !string.Equals(target, _section, StringComparison.Ordinal);
        _section = target;

        ApplySectionVisuals(target);
        if (reload) LoadSectionData(target);
        if (scrollToTop) SectionScroll.ScrollToTop();
    }

    /// <summary>Shell 复用缓存的页面时刷新一次数据（目录可能已在别处变化）。</summary>
    public void RefreshData()
    {
        try
        {
            ApplySectionVisuals(_section);
            // 强制重新统计：缓存 / 日志可能已经被其它页面或游戏进程改动。
            LoadSectionData(_section);
        }
        catch (Exception ex)
        {
            AppServices.Log("工具页刷新失败：" + ex.Message);
        }
    }

    private void ApplySectionVisuals(string target)
    {
        AnalyzePanel.Visibility = target == SectionAnalyze ? Visibility.Visible : Visibility.Collapsed;
        SharePanel.Visibility = target == SectionShare ? Visibility.Visible : Visibility.Collapsed;
        CleanupPanel.Visibility = target == SectionCleanup ? Visibility.Visible : Visibility.Collapsed;

        NavAnalyze.IsChecked = target == SectionAnalyze;
        NavCleanup.IsChecked = target == SectionCleanup;
    }

    /// <summary>按分区扫磁盘 / 刷新列表；扫描失败只记日志，保持页面可用。</summary>
    private void LoadSectionData(string target)
    {
        try
        {
            switch (target)
            {
                case SectionCleanup:
                    RebuildCleanup();
                    break;
            }
            _sectionLoaded = true;
        }
        catch (Exception ex)
        {
            // 分区依赖的目录可能刚好被其它程序占用 / 删除：记录日志，保持页面可用。
            // 标记为未加载，下次切回 / 刷新时再重试。
            _sectionLoaded = false;
            AppServices.Log($"工具页加载分区失败（{target}）：{ex.Message}");
        }
    }

    /// <summary>
    /// 分区归一化：截图 / 投影已移到「版本设置」页，旧的 screenshots / schematics 键（含 Shell 缓存与
    /// LCL_START_SUB 调试入口）统一回落到日志分析，不会落到已删除的分区。
    /// </summary>
    private static string NormalizeSection(string? key) => (key ?? "").Trim().ToLowerInvariant() switch
    {
        "share" or "logshare" or "日志分享" => SectionShare,
        "cleanup" or "storage" or "存储与清理" => SectionCleanup,
        _ => SectionAnalyze,
    };

    private void Section_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) ApplySection(key, scrollToTop: true);
    }

    /* ==================== 1. 日志分析 ==================== */

    private void PickLog_Click(object sender, RoutedEventArgs e) => PickLogFile();

    private void LogDropZone_Click(object sender, MouseButtonEventArgs e) => PickLogFile();

    private void PickLogFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要分析的日志",
            Filter = "日志文件 (*.log;*.txt;*.log.gz;*.gz)|*.log;*.txt;*.log.gz;*.gz|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;
        AnalyzeLogFile(dialog.FileName);
    }

    private void LogDropZone_DragOver(object sender, DragEventArgs e)
    {
        var files = GetDroppedFiles(e);
        e.Effects = files.Any(IsSupportedLogFile) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void LogDropZone_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var target = GetDroppedFiles(e).FirstOrDefault(IsSupportedLogFile);
        if (target is null)
        {
            SetAnalyzeStatus("只支持 .log / .txt / .log.gz 日志文件。", isError: true);
            return;
        }
        AnalyzeLogFile(target);
    }

    private static string[] GetDroppedFiles(DragEventArgs e)
        => e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files
            : Array.Empty<string>();

    private static bool IsSupportedLogFile(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".log" or ".txt" or ".gz";
    }

    /// <summary>分析最新游戏日志：优先 latest.log 与最近的崩溃报告里最新的一个，其次用内存里的本次运行日志。</summary>
    private bool AnalyzeLatestLog(bool showMissingHint)
    {
        var candidates = new List<string>();
        try
        {
            var latest = Path.Combine(Paths.LogsDir, "latest.log");
            if (File.Exists(latest)) candidates.Add(latest);
            if (Directory.Exists(Paths.LogsDir))
            {
                var crash = Directory.EnumerateFiles(Paths.LogsDir, "crash-*.log")
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(info => info.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (crash is not null) candidates.Add(crash.FullName);
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("查找最新日志失败：" + ex.Message);
        }

        var newest = candidates
            .Select(path => new FileInfo(path))
            .Where(info => info.Exists)
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .FirstOrDefault();
        if (newest is not null)
        {
            AnalyzeLogFile(newest.FullName);
            return true;
        }

        // 还没有 latest.log 时回退到启动器内存里保留的最近一次启动日志。
        var recent = AppServices.Launcher.RecentLogLines;
        if (recent.Count > 0)
        {
            AnalyzeLines(recent.ToList(), "本次运行（内存中的日志）", null);
            return true;
        }

        if (showMissingHint)
        {
            SetAnalyzeStatus("还没有可分析的日志：先启动一次游戏，或手动选择一个日志文件。", isError: true);
        }
        return false;
    }

    private void AnalyzeLogFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                SetAnalyzeStatus("日志文件不存在：" + path, isError: true);
                return;
            }

            var lines = ReadLogLines(path);
            if (lines.Count == 0)
            {
                SetAnalyzeStatus("日志文件是空的，没有可分析的内容。", isError: true);
                return;
            }

            var label = $"{info.Name} · {FormatSize(info.Length)} · 最后修改 {info.LastWriteTime:yyyy-MM-dd HH:mm}";
            AnalyzeLines(lines, label, info.FullName);
        }
        catch (Exception ex)
        {
            AppServices.Log("读取日志失败：" + ex.Message);
            SetAnalyzeStatus("读取日志失败：" + ex.Message, isError: true);
        }
    }

    /// <summary>读取日志末尾（最多 5000 行）；支持 .log.gz，读取时允许共享写入（游戏可能正在写 latest.log）。</summary>
    private static List<string> ReadLogLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Stream content = stream;
        var gzip = string.Equals(Path.GetExtension(path), ".gz", StringComparison.OrdinalIgnoreCase);
        if (gzip) content = new GZipStream(stream, CompressionMode.Decompress);

        try
        {
            using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var tail = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                tail.Enqueue(line);
                while (tail.Count > 5000) tail.Dequeue();
            }
            return tail.ToList();
        }
        finally
        {
            if (gzip) content.Dispose();
        }
    }

    private void AnalyzeLines(List<string> lines, string sourceLabel, string? fullPath)
    {
        var result = BuildAnalysis(lines);
        _logLines = lines;
        _logPath = fullPath ?? "";
        _analysisText = BuildAnalysisText(result, sourceLabel, fullPath);

        AnalyzeResultCard.Visibility = Visibility.Visible;
        AnalyzeSummary.Text = result.Summary;
        AnalyzeFactorList.ItemsSource = result.Factors;
        AnalyzeSuggestionText.Text = result.Suggestions.Count == 0
            ? "（暂无建议）"
            : string.Join(Environment.NewLine, result.Suggestions.Select((text, index) => $"{index + 1}. {text}"));
        AnalyzeTailBox.Text = result.Tail.Count == 0
            ? "（日志为空）"
            : string.Join(Environment.NewLine, result.Tail);
        AnalyzeFileText.Text = sourceLabel;
        AnalyzeFileText.ToolTip = fullPath ?? sourceLabel;

        SetAnalyzeStatus(
            result.Detected
                ? "分析完成。结果只在本机生成，可以点「复制结果」发给别人。"
                : "分析完成：没有发现明显的崩溃特征。游戏能正常运行的话，日志里的少量警告通常是正常的。",
            isError: false);
    }

    /// <summary>
    /// 先用 CrashAnalyzer 的崩溃规则（只在日志确实有崩溃迹象时启用，避免把普通日志里的 OptiFine 字样误判成冲突），
    /// 没命中时再用本页的关键词规则兜底（覆盖启动器日志与网络 / 校验 / 登录等问题）。
    /// </summary>
    private static LogAnalysis BuildAnalysis(List<string> lines)
    {
        var tail = lines.TakeLast(80).ToList();
        var factors = new List<FactorItem>();
        var suggestions = new List<string>();
        string summary;
        var detected = false;

        CrashReport? report = null;
        if (HasCrashEvidence(lines))
        {
            try
            {
                report = AppServices.Crash.Build(lines, null);
            }
            catch (Exception ex)
            {
                AppServices.Log("崩溃规则分析失败：" + ex.Message);
            }
        }

        if (report is not null && !string.Equals(report.Kind, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            detected = true;
            summary = report.Summary;
            foreach (var section in report.Sections)
            {
                if (string.IsNullOrWhiteSpace(section.Label) && string.IsNullOrWhiteSpace(section.Text)) continue;
                factors.Add(new FactorItem
                {
                    Label = string.IsNullOrWhiteSpace(section.Label) ? "可能原因" : section.Label,
                    Text = section.Text,
                });
            }
            foreach (var suggestion in report.Suggestions)
            {
                if (!suggestions.Contains(suggestion, StringComparer.Ordinal)) suggestions.Add(suggestion);
            }
        }
        else
        {
            var keyword = DetectByKeywords(lines);
            detected = keyword.Matched;
            summary = detected
                ? keyword.Summary
                : "没有命中常见的崩溃 / 错误特征。游戏能正常运行的话，日志里的少量警告通常是正常的。";
            factors.AddRange(keyword.Factors);
            suggestions.AddRange(keyword.Suggestions);
        }

        if (suggestions.Count == 0)
        {
            suggestions.Add("问题仍然存在时，把这份日志和崩溃报告一起发给别人帮忙定位。");
        }

        return new LogAnalysis
        {
            Summary = summary,
            Factors = factors,
            Suggestions = suggestions,
            Tail = tail,
            Detected = detected,
        };
    }

    /// <summary>日志里是否有崩溃 / 依赖解析失败的明确迹象（决定是否启用 CrashAnalyzer 的规则）。</summary>
    private static bool HasCrashEvidence(List<string> lines)
    {
        try
        {
            if (AppServices.Crash.ShouldMakeReport(lines, null)) return true;
        }
        catch
        {
            /* 判定失败时继续用下面的关键字兜底 */
        }

        foreach (var line in lines)
        {
            if (line.Contains("---- Minecraft Crash Report ----", StringComparison.Ordinal)
                || line.Contains("A fatal error has been detected by the Java Runtime", StringComparison.Ordinal)
                || line.Contains("Missing or unsupported mandatory dependencies", StringComparison.Ordinal)
                || line.Contains("Incompatible mod set", StringComparison.Ordinal)
                || line.Contains("ModResolutionException", StringComparison.Ordinal)
                || line.Contains("which is missing", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static (string Summary, List<FactorItem> Factors, List<string> Suggestions, bool Matched) DetectByKeywords(
        List<string> lines)
    {
        var factors = new List<FactorItem>();
        var suggestions = new List<string>();
        var summary = "";
        var matched = false;
        var text = string.Join('\n', lines);

        foreach (var rule in KeywordRules)
        {
            try
            {
                if (!rule.Pattern.IsMatch(text)) continue;
            }
            catch
            {
                continue;
            }

            matched = true;
            var line = FindLine(lines, rule.Pattern);
            factors.Add(new FactorItem
            {
                Label = rule.Label,
                Text = line.Length > 0 ? line : rule.Detail,
            });
            if (summary.Length == 0) summary = rule.Summary;
            foreach (var suggestion in rule.Suggestions)
            {
                if (!suggestions.Contains(suggestion, StringComparer.Ordinal)) suggestions.Add(suggestion);
            }
            if (factors.Count >= 5) break;
        }

        // 一条规则都没命中、但日志里有异常行时，给出参考信息（不算「检测到问题」）。
        if (!matched)
        {
            var generic = FindLine(lines, new Regex(@"Exception|Caused by:|\bERROR\b|\bSEVERE\b|错误", RegexOptions.IgnoreCase));
            if (generic.Length > 0)
            {
                factors.Add(new FactorItem { Label = "疑似异常（仅供参考）", Text = generic });
                suggestions.Add("游戏能正常运行的话可以先忽略；有问题时从第一条 Exception / Caused by 开始看。");
            }
        }

        return (summary, factors, suggestions, matched);
    }

    /// <summary>从日志末尾往前找第一条命中规则的行（崩溃日志的关键信息通常在最后）。</summary>
    private static string FindLine(List<string> lines, Regex pattern)
    {
        var start = Math.Max(0, lines.Count - 400);
        for (var index = lines.Count - 1; index >= start; index--)
        {
            var line = (lines[index] ?? "").Trim();
            if (line.Length == 0) continue;
            try
            {
                if (pattern.IsMatch(line)) return Cut(line, 240);
            }
            catch
            {
                return "";
            }
        }
        return "";
    }

    private static string BuildAnalysisText(LogAnalysis result, string sourceLabel, string? fullPath)
    {
        var builder = new StringBuilder();
        builder.AppendLine("== 日志分析结果 ==");
        if (!string.IsNullOrWhiteSpace(fullPath)) builder.AppendLine("文件：" + fullPath);
        else builder.AppendLine("来源：" + sourceLabel);
        builder.AppendLine("结论：" + result.Summary);

        if (result.Factors.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("== 可能原因 ==");
            foreach (var factor in result.Factors) builder.AppendLine($"[{factor.Label}] {factor.Text}");
        }
        if (result.Suggestions.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("== 建议 ==");
            for (var index = 0; index < result.Suggestions.Count; index++)
            {
                builder.AppendLine($"{index + 1}. {result.Suggestions[index]}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("== 日志末尾（最近 80 行） ==");
        foreach (var line in result.Tail) builder.AppendLine(line);
        return builder.ToString();
    }

    private void CopyAnalysis_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_analysisText))
        {
            SetAnalyzeStatus("还没有分析结果，先分析一份日志。", isError: true);
            return;
        }
        try
        {
            Clipboard.SetText(_analysisText);
            SetAnalyzeStatus("分析结果已复制到剪贴板。", isError: false);
        }
        catch (Exception ex)
        {
            SetAnalyzeStatus("复制失败：" + ex.Message, isError: true);
        }
    }

    private void OpenLogsDir_Click(object sender, RoutedEventArgs e)
    {
        PageUi.OpenFolder(Paths.LogsDir);
        SetAnalyzeStatus("已打开日志目录：" + Paths.LogsDir, isError: false);
    }

    private void OpenLogLocation_Click(object sender, RoutedEventArgs e)
    {
        // 内存里的日志没有文件：退回到启动器日志目录。
        var dir = _logPath.Length > 0 ? Path.GetDirectoryName(_logPath) : Paths.LogsDir;
        PageUi.OpenFolder(string.IsNullOrWhiteSpace(dir) ? Paths.LogsDir : dir);
    }

    private void SetAnalyzeStatus(string message, bool isError)
    {
        AnalyzeStatus.Text = message ?? "";
        AnalyzeStatus.SetResourceReference(TextBlock.ForegroundProperty, isError ? "RedBrush" : "MutedBrush");
    }

    /* ==================== 2. 日志分享 ==================== */

    private void GenerateShare_Click(object sender, RoutedEventArgs e)
    {
        if (_shareUploading)
        {
            SetShareStatus("正在上传，请等待当前上传结束。", isError: true);
            return;
        }
        try
        {
            var report = BuildShareReportText();
            if (string.IsNullOrWhiteSpace(report))
            {
                SetShareStatus("还没有可分享的日志：先启动一次游戏，或在「日志分析」里选择一个日志文件。", isError: true);
                return;
            }

            Paths.EnsureCreated();
            var path = Path.Combine(Paths.LogsDir, $"share-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, report, new UTF8Encoding(false));
            _sharePath = path;
            _shareReport = report;
            _shareUrl = "";
            ShareUrlPanel.Visibility = Visibility.Collapsed;
            ShareUrlBox.Text = "";
            SharePathBox.Text = path;
            SharePreviewBox.Text = report.Length > 12000
                ? report[..12000] + Environment.NewLine + "…（预览已截断，完整内容见文件）"
                : report;
            SetShareStatus($"已在本机生成报告：{path}（尚未上传；需要时可点「上传到 mclo.gs…」）", isError: false);
        }
        catch (Exception ex)
        {
            AppServices.Log("生成分享报告失败：" + ex.Message);
            SetShareStatus("生成分享报告失败：" + ex.Message, isError: true);
        }
    }

    private string BuildShareReportText()
    {
        if (_logLines is null || _logLines.Count == 0)
        {
            if (!AnalyzeLatestLog(showMissingHint: false)) return "";
        }
        var lines = _logLines;
        if (lines is null || lines.Count == 0) return "";

        var result = BuildAnalysis(lines);
        var source = _logPath.Length > 0 ? "已选择的日志文件（不包含绝对路径）" : "最近一次游戏日志（内存）";

        var builder = new StringBuilder();
        builder.AppendLine("Lively Craft Launcher · 日志分享报告");
        builder.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        builder.AppendLine("来源：" + source);
        builder.AppendLine();
        // 分享报告不写入日志的绝对路径（用户名等信息由 SanitizeForShare 统一隐藏）。
        builder.Append(BuildAnalysisText(result, source, null));
        builder.AppendLine();
        builder.AppendLine("== 隐私说明 ==");
        builder.AppendLine("本报告由启动器在本机生成；只有手动点击「上传到 mclo.gs」并确认后，才会发送到第三方公开粘贴站 mclo.gs。");
        builder.AppendLine("本启动器不运营上传服务，也不会自动上传任何内容；上传后的链接是公开的，任何拿到链接的人都能查看。");
        builder.AppendLine("已自动隐藏 IPv4 / IPv6 地址、访问令牌、C:\\Users 下的电脑用户名与启动器数据目录路径；");
        builder.AppendLine("报告仍可能包含玩家名、服务器地址与模组列表，分享前请自己再确认一遍。");
        return SanitizeForShare(builder.ToString());
    }

    /// <summary>分享前隐藏隐私信息：令牌、IP、电脑用户名与启动器数据目录。</summary>
    private static string SanitizeForShare(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        try
        {
            var result = text;
            // 访问令牌 / 登录凭证（accessToken=xxx、Bearer xxx 等）
            result = Regex.Replace(result,
                @"(?i)(accessToken|refreshToken|clientToken|authorization|sessionid|session)\s*[:=]\s*[""']?[A-Za-z0-9._\-+/=]{6,}",
                "$1: <已隐藏>");
            result = Regex.Replace(result, @"(?i)\bBearer\s+[A-Za-z0-9._\-+/=]{6,}", "Bearer <已隐藏>");
            // IPv4
            result = Regex.Replace(result, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "<IP已隐藏>");
            // IPv6：按冒号分组判断，避免把日志里的 HH:mm:ss 时间戳一起隐藏。
            result = Regex.Replace(result, @"\b[0-9a-fA-F:]{6,}\b", match =>
            {
                var token = match.Value;
                if (!token.Contains("::", StringComparison.Ordinal) && token.Count(ch => ch == ':') < 4) return token;
                return "<IPv6已隐藏>";
            });
            // C:\Users\<用户名>
            result = Regex.Replace(result, @"(?i)([A-Z]:\\Users\\)[^\\\r\n""']+", "$1<用户名>");
            // 启动器数据目录
            var root = Paths.Root;
            if (!string.IsNullOrWhiteSpace(root))
            {
                result = Regex.Replace(result, Regex.Escape(root), "<启动器数据目录>", RegexOptions.IgnoreCase);
            }
            return result;
        }
        catch (Exception ex)
        {
            // 隐藏失败时返回原文，但界面上仍会提醒用户自行检查。
            AppServices.Log("生成分享报告时隐藏隐私信息失败：" + ex.Message);
            return text;
        }
    }

    private void OpenShareFolder_Click(object sender, RoutedEventArgs e)
    {
        PageUi.OpenFolder(Paths.LogsDir);
        SetShareStatus("已打开报告所在文件夹：" + Paths.LogsDir, isError: false);
    }

    private void CopySharePath_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_sharePath))
        {
            SetShareStatus("还没有生成报告，先生成一份再复制路径。", isError: true);
            return;
        }
        try
        {
            Clipboard.SetText(_sharePath);
            SetShareStatus("报告路径已复制到剪贴板。", isError: false);
        }
        catch (Exception ex)
        {
            SetShareStatus("复制失败：" + ex.Message, isError: true);
        }
    }

    /// <summary>
    /// 可选的在线分享：把脱敏后的报告上传到第三方公开粘贴站 mclo.gs。
    /// 上传前必须由用户确认（公开链接、仍可能包含玩家名 / 服务器地址 / 模组列表）；启动器不运营该服务。
    /// </summary>
    private async void UploadShare_Click(object sender, RoutedEventArgs e)
    {
        if (_shareUploading) return;
        var report = _shareReport;
        if (string.IsNullOrWhiteSpace(report))
        {
            report = BuildShareReportText();
            if (string.IsNullOrWhiteSpace(report))
            {
                SetShareStatus("还没有可分享的日志：先启动一次游戏，或在「日志分析」里选择一个日志文件。", isError: true);
                return;
            }
            _shareReport = report;
        }

        var confirm =
            "将把已脱敏的日志分享报告上传到第三方公开粘贴站 mclo.gs：\n"
            + "· 上传后会生成一个公开链接，任何拿到链接的人都能查看；\n"
            + "· 报告仍可能包含玩家名、服务器地址、模组列表与日志内容；\n"
            + "· 启动器不运营 mclo.gs，上传后可在该网站申请删除；\n"
            + "· 只有你确认后才会本次上传，不会自动上传或后台重试。\n\n"
            + "确定上传吗？";
        if (!MessageDialog.Confirm(Window.GetWindow(this), "上传日志到 mclo.gs", confirm, "上传", "取消"))
        {
            SetShareStatus("已取消上传（报告仍只在本机）。", isError: false);
            return;
        }

        _shareUploading = true;
        UploadShareButton.IsEnabled = false;
        SetShareStatus("正在上传到 mclo.gs…", isError: false);
        try
        {
            var result = await LogShareService.UploadAsync(report);
            if (!result.Ok)
            {
                SetShareStatus(result.Error, isError: true);
                return;
            }
            _shareUrl = result.Url;
            ShareUrlBox.Text = result.Url;
            ShareUrlPanel.Visibility = Visibility.Visible;
            SetShareStatus("已上传到 mclo.gs：链接是公开的，请谨慎分享；可复制链接或直接打开。", isError: false);
            AppServices.Log("日志分享报告已上传到 mclo.gs（仅记录上传动作与长度，不记录链接）。");
        }
        catch (Exception ex)
        {
            AppServices.Log("上传日志到 mclo.gs 失败：" + ex.Message);
            SetShareStatus("上传失败：" + ex.Message, isError: true);
        }
        finally
        {
            _shareUploading = false;
            UploadShareButton.IsEnabled = true;
        }
    }

    private void CopyShareUrl_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_shareUrl))
        {
            SetShareStatus("还没有上传链接，先上传到 mclo.gs。", isError: true);
            return;
        }
        try
        {
            Clipboard.SetText(_shareUrl);
            SetShareStatus("公开分享链接已复制到剪贴板（拿到链接的人都能查看）。", isError: false);
        }
        catch (Exception ex)
        {
            SetShareStatus("复制失败：" + ex.Message, isError: true);
        }
    }

    private void OpenShareUrl_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_shareUrl))
        {
            SetShareStatus("还没有上传链接，先上传到 mclo.gs。", isError: true);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(_shareUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetShareStatus("打开链接失败：" + ex.Message, isError: true);
        }
    }

    private void SetShareStatus(string message, bool isError)
    {
        ShareStatus.Text = message ?? "";
        ShareStatus.SetResourceReference(TextBlock.ForegroundProperty, isError ? "RedBrush" : "MutedBrush");
    }

    /* ==================== 3. 存储与清理 ==================== */

    private void RescanCleanup_Click(object sender, RoutedEventArgs e)
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            RebuildCleanup();
            SetCleanupStatus("已重新统计存储占用。", isError: false);
        }
        catch (Exception ex)
        {
            SetCleanupStatus("统计失败：" + ex.Message, isError: true);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private void RebuildCleanup()
    {
        var previousSelection = _cleanupItems.ToDictionary(item => item.Key, item => item.Selected, StringComparer.Ordinal);

        _cleanupAll.Clear();
        _cleanupAll.Add(ScanLauncherLogs());
        _cleanupAll.Add(ScanLauncherCache());
        _cleanupAll.Add(ScanMetaCache());
        _cleanupAll.Add(ScanInstanceLogs());
        _cleanupAll.Add(ScanDownloadTemp());

        _cleanupItems.Clear();
        foreach (var item in _cleanupAll)
        {
            // 首次打开 / 首次扫描默认全选所有可清理项（用户仍可手动取消）；
            // 刷新时保留用户上次的勾选状态，避免把刚取消的项又勾回来。
            if (previousSelection.TryGetValue(item.Key, out var selected)) item.Selected = selected;
            else item.Selected = item.Files.Count > 0;
            _cleanupItems.Add(item);
        }
        if (CleanupSelectAll is not null)
        {
            var selectable = _cleanupItems.Where(item => item.Files.Count > 0).ToList();
            CleanupSelectAll.IsChecked = selectable.Count > 0 && selectable.All(item => item.Selected);
        }
        UpdateCleanupSummary();
    }

    private CleanupItem ScanLauncherLogs()
    {
        var item = new CleanupItem
        {
            Key = "launcher-logs",
            Title = "启动器日志",
            Detail = "launcher.log、崩溃报告、自检与联机日志；删除后不影响游戏。",
            DisplayPath = Paths.LogsDir,
        };
        foreach (var file in EnumerateFilesSafe(Paths.LogsDir))
        {
            var name = Path.GetFileName(file);
            // 用户自己生成的分享报告不自动清理，避免误删要发给别人的东西。
            if (name.StartsWith("share-", StringComparison.OrdinalIgnoreCase)) continue;
            item.Files.Add(file);
        }
        item.Update();
        return item;
    }

    private CleanupItem ScanLauncherCache()
    {
        var item = new CleanupItem
        {
            Key = "launcher-cache",
            Title = "启动器缓存",
            Detail = "版本列表与图标缓存（不含版本元数据），需要时会自动重新下载。",
            DisplayPath = Paths.CacheDir,
        };
        foreach (var file in EnumerateFilesSafe(Paths.CacheDir))
        {
            if (IsUnder(file, Paths.MetaDir)) continue; // 元数据单独统计，避免重复计数
            item.Files.Add(file);
        }
        item.Update();
        return item;
    }

    private CleanupItem ScanMetaCache()
    {
        var item = new CleanupItem
        {
            Key = "meta-cache",
            Title = "版本元数据缓存",
            Detail = "Mojang / 加载器的版本 JSON 与资源索引，删除后下次启动会重新获取。",
            DisplayPath = Paths.MetaDir,
        };
        item.Files.AddRange(EnumerateFilesSafe(Paths.MetaDir));
        item.Update();
        return item;
    }

    private CleanupItem ScanInstanceLogs()
    {
        var dirs = new List<string>();
        var gameRoot = PageUi.GameRoot(_store);
        AddUniqueDirectory(dirs, Path.Combine(gameRoot, "logs"));
        AddUniqueDirectory(dirs, Path.Combine(gameRoot, "crash-reports"));
        foreach (var instance in _store.Instances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            AddUniqueDirectory(dirs, Path.Combine(instanceDir, "logs"));
            AddUniqueDirectory(dirs, Path.Combine(instanceDir, "crash-reports"));
        }

        var item = new CleanupItem
        {
            Key = "instance-logs",
            Title = "版本游戏日志",
            Detail = "各版本 logs 与 crash-reports 目录里的旧日志，删除后下次启动会重新生成。",
            DisplayPath = "各版本的 logs / crash-reports",
        };
        foreach (var dir in dirs) item.Files.AddRange(EnumerateFilesSafe(dir));
        item.Update();
        return item;
    }

    private CleanupItem ScanDownloadTemp()
    {
        var item = new CleanupItem
        {
            Key = "download-temp",
            Title = "下载残片",
            Detail = "中断的下载留下的 .part / .part-* 半截文件，删除后重新下载即可。",
            DisplayPath = "游戏目录与版本目录下的临时下载文件",
        };
        foreach (var file in FindPartFiles()) item.Files.Add(file);
        item.Update();
        return item;
    }

    private void CleanupSelectAll_Click(object sender, RoutedEventArgs e)
    {
        var selected = CleanupSelectAll.IsChecked == true;
        foreach (var item in _cleanupItems) item.Selected = selected;
        UpdateCleanupSummary();
    }

    private void CleanupSelection_Changed(object sender, RoutedEventArgs e)
    {
        // 列表在 InitializeComponent 之后才绑定，这里兜底防止事件过早触发。
        if (CleanupSummary is null) return;
        if (CleanupSelectAll is not null)
        {
            var selectable = _cleanupItems.Where(item => item.Files.Count > 0).ToList();
            CleanupSelectAll.IsChecked = selectable.Count > 0 && selectable.All(item => item.Selected);
        }
        UpdateCleanupSummary();
    }

    private void UpdateCleanupSummary()
    {
        var selected = _cleanupAll.Where(item => item.Selected).ToList();
        var bytes = selected.Sum(item => item.Bytes);
        var files = selected.Sum(item => item.FileCount);
        CleanupSummary.Text = selected.Count == 0
            ? $"未选择要清理的项目（全部项目共约 {FormatSize(_cleanupAll.Sum(item => item.Bytes))}）。"
            : $"已选 {selected.Count} 项 · {files} 个文件 · 约 {FormatSize(bytes)}";
    }

    private void CleanupSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _cleanupItems.Where(item => item.Selected && item.Files.Count > 0).ToList();
        if (selected.Count == 0)
        {
            SetCleanupStatus("请先勾选要清理的项目。", isError: true);
            return;
        }

        var totalFiles = selected.Sum(item => item.FileCount);
        var totalBytes = selected.Sum(item => item.Bytes);
        if (!MessageDialog.Confirm(Owner, "清理所选",
                $"将永久删除 {totalFiles} 个文件（约 {FormatSize(totalBytes)}）。\n\n"
                + "只清理启动器缓存、日志与下载残片，不会删除存档、模组、资源包、光影和备份；清理不进回收站。\n\n"
                + "确定继续？", "清理", "取消"))
        {
            SetCleanupStatus("已取消清理。", isError: false);
            return;
        }

        long freed = 0;
        var deleted = 0;
        var failed = 0;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            foreach (var item in selected)
            {
                foreach (var file in item.Files)
                {
                    if (!IsSafeCleanupTarget(file))
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        var length = new FileInfo(file).Length;
                        File.Delete(file);
                        freed += length;
                        deleted++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        AppServices.Log($"清理文件失败：{file} - {ex.Message}");
                    }
                }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        RebuildCleanup();
        var message = $"已清理 {deleted} 个文件，释放 {FormatSize(freed)}。";
        if (failed > 0) message += $" {failed} 个文件删除失败（可能正被占用或没有权限），可关闭游戏 / 下载后重试。";
        SetCleanupStatus(message, isError: false);
    }

    /// <summary>
    /// 删除前的最后一道保险：只允许删除启动器日志 / 缓存 / 元数据、版本 logs 与 crash-reports、
    /// 以及 .part 下载残片；文件名或路径里出现存档 / 模组 / 资源包 / 光影 / 备份目录时一律拒绝。
    /// </summary>
    private bool IsSafeCleanupTarget(string path)
    {
        var full = SafeFullPath(path);
        if (full.Length == 0) return false;
        if (InProtectedDirectory(full)) return false;

        var name = Path.GetFileName(full);
        // 分享报告是用户自己生成的内容，不自动清理。
        if (name.StartsWith("share-", StringComparison.OrdinalIgnoreCase)) return false;

        var allowed = new List<string> { Paths.LogsDir, Paths.CacheDir, Paths.MetaDir };
        var gameRoot = PageUi.GameRoot(_store);
        allowed.Add(Path.Combine(gameRoot, "logs"));
        allowed.Add(Path.Combine(gameRoot, "crash-reports"));
        foreach (var instance in _store.Instances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            allowed.Add(Path.Combine(instanceDir, "logs"));
            allowed.Add(Path.Combine(instanceDir, "crash-reports"));
        }
        if (allowed.Any(root => IsUnder(full, root))) return true;

        // 下载残片：只允许删除 .part / .part-*，且必须位于启动器数据目录 / 游戏目录 / 版本目录下。
        if (!IsPartTempFile(full)) return false;
        if (IsUnder(full, Paths.Root) || IsUnder(full, gameRoot)) return true;
        return _store.Instances.Any(instance => IsUnder(full, PageUi.InstanceDir(_store, instance)));
    }

    private void SetCleanupStatus(string message, bool isError)
    {
        CleanupStatus.Text = message ?? "";
        CleanupStatus.SetResourceReference(TextBlock.ForegroundProperty, isError ? "RedBrush" : "MutedBrush");
    }

    /* ==================== 公共小工具 ==================== */

    private static string Cut(string? text, int max)
    {
        var value = (text ?? "").Trim();
        return value.Length <= max ? value : value[..max] + "…";
    }

    private static string SafeFullPath(string? path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path);
        }
        catch
        {
            return "";
        }
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var fullRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullRoot.Length == 0) return false;
            return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
                   || fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void AddUniqueDirectory(List<string> dirs, string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        if (dirs.Any(existing => string.Equals(existing, dir, StringComparison.OrdinalIgnoreCase))) return;
        dirs.Add(dir);
    }

    /// <summary>清理保险：路径里出现存档 / 模组 / 资源包 / 光影 / 备份目录时一律不删。</summary>
    private static bool InProtectedDirectory(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(dir)) return false;
            var segments = dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            return segments.Any(segment => ProtectedDirectoryNames.Contains(segment, StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return true; // 解析失败时保守拒绝
        }
    }

    private static bool IsPartTempFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
               || name.Contains(".part-", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>递归枚举目录里的文件（跳过符号链接 / 联接点，异常只记录不抛出）。</summary>
    private static List<string> EnumerateFilesSafe(string root)
    {
        var files = new List<string>();
        try
        {
            if (!Directory.Exists(root)) return files;
            var pending = new Queue<string>();
            pending.Enqueue(root);
            var guard = 0;
            while (pending.Count > 0 && guard++ < 20000)
            {
                var dir = pending.Dequeue();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch
                        {
                            continue;
                        }
                        files.Add(file);
                    }
                    foreach (var child in Directory.EnumerateDirectories(dir))
                    {
                        try
                        {
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch
                        {
                            continue;
                        }
                        pending.Enqueue(child);
                    }
                }
                catch (Exception ex)
                {
                    AppServices.Log($"统计目录失败：{dir} - {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            AppServices.Log($"统计目录失败：{root} - {ex.Message}");
        }
        return files;
    }

    /// <summary>
    /// 在启动器数据目录 / 游戏目录 / 版本目录里查找中断下载留下的 .part / .part-* 文件。
    /// 最多下探 4 层、限制目录数量，避免大整合包目录扫描过慢；跳过存档 / 模组等受保护目录。
    /// </summary>
    private List<string> FindPartFiles()
    {
        var roots = new List<string>();
        AddUniqueDirectory(roots, Paths.Root);
        AddUniqueDirectory(roots, PageUi.GameRoot(_store));
        foreach (var instance in _store.Instances) AddUniqueDirectory(roots, PageUi.InstanceDir(_store, instance));

        var files = new List<string>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<(string Dir, int Depth)>();
        foreach (var root in roots)
        {
            try
            {
                if (Directory.Exists(root)) pending.Enqueue((root, 0));
            }
            catch
            {
                /* 目录不可访问时跳过 */
            }
        }

        var guard = 0;
        while (pending.Count > 0 && guard++ < 30000)
        {
            var (dir, depth) = pending.Dequeue();
            if (!visitedDirs.Add(dir)) continue;

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateFiles(dir);
            }
            catch
            {
                children = Array.Empty<string>();
            }
            foreach (var file in children)
            {
                if (!IsPartTempFile(file)) continue;
                if (InProtectedDirectory(file)) continue;
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch
                {
                    continue;
                }
                if (seenFiles.Add(file)) files.Add(file);
            }

            if (depth >= 4) continue;
            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(dir);
            }
            catch
            {
                subdirs = Array.Empty<string>();
            }
            foreach (var subdir in subdirs)
            {
                try
                {
                    if ((File.GetAttributes(subdir) & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch
                {
                    continue;
                }
                pending.Enqueue((subdir, depth + 1));
            }
        }
        return files;
    }

    /* ==================== 列表项 / 规则模型 ==================== */

    /// <summary>分析结果里的一条「可能原因」。</summary>
    public sealed class FactorItem
    {
        public string Label { get; init; } = "";
        public string Text { get; init; } = "";
    }

    /// <summary>一次日志分析的完整结果（页面展示 + 复制 / 分享用）。</summary>
    private sealed class LogAnalysis
    {
        public string Summary { get; init; } = "";
        public List<FactorItem> Factors { get; init; } = new();
        public List<string> Suggestions { get; init; } = new();
        public List<string> Tail { get; init; } = new();
        public bool Detected { get; init; }
    }

    /// <summary>关键词兜底规则。</summary>
    private sealed class KeywordRule
    {
        public string Label { get; init; } = "";
        public string Summary { get; init; } = "";
        public string Detail { get; init; } = "";
        public Regex Pattern { get; init; } = new("");
        public string[] Suggestions { get; init; } = Array.Empty<string>();
    }

    /// <summary>存储与清理列表里的一项：扫描出的文件列表 + 勾选状态（首次打开默认全选，用户可取消）。</summary>
    public sealed class CleanupItem : INotifyPropertyChanged
    {
        private bool _selected;
        private long _bytes;
        private int _fileCount;

        public string Key { get; init; } = "";
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public string DisplayPath { get; init; } = "";

        /// <summary>扫描到的文件（删除时逐个处理，避免误删扫描后新增的文件）。</summary>
        public List<string> Files { get; } = new();

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public long Bytes
        {
            get => _bytes;
            private set
            {
                if (_bytes == value) return;
                _bytes = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Bytes)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
            }
        }

        public int FileCount
        {
            get => _fileCount;
            private set
            {
                if (_fileCount == value) return;
                _fileCount = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileCount)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountText)));
            }
        }

        public string SizeText => FormatSize(_bytes);
        public string CountText => $"{_fileCount} 个文件";

        /// <summary>重新计算文件数与总大小（文件可能刚被删除 / 占用）。</summary>
        public void Update()
        {
            long total = 0;
            foreach (var file in Files)
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    /* 读取不到大小的文件按 0 处理 */
                }
            }
            Bytes = total;
            FileCount = Files.Count;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
