using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 启动失败报告（不持久化）：PCL2 风格的可能原因 + 建议 + 模组问题 + 日志末尾。
/// 与 <see cref="CrashReport"/> 的区别：这个报告针对「游戏没能正常启动 / 启动后立刻退出」，
/// 在启动流程里同步生成并直接展示；游戏运行一段时间后崩溃仍然走 CrashWindow。
/// </summary>
public sealed class LaunchFailureReport
{
    /// <summary>窗口大标题：「启动失败」或「游戏异常退出」。</summary>
    public string Title { get; init; } = "启动失败";

    /// <summary>命中的主要规则标识（missing-dependency / mod-conflict / java-version 等）。</summary>
    public string Kind { get; init; } = "unknown";

    public string Summary { get; init; } = "";

    public string InstanceName { get; init; } = "";

    /// <summary>版本信息短文本，例如「1.20.1 · Fabric」。</summary>
    public string InstanceMeta { get; init; } = "";

    /// <summary>可能原因：每条是「小标题 + 说明」，按可能性从高到低排列。</summary>
    public List<LaunchFailureFactor> KeyFactors { get; init; } = new();

    /// <summary>可执行的建议，按优先级排列。</summary>
    public List<string> Suggestions { get; init; } = new();

    /// <summary>mods 目录扫描 / 日志里发现的模组问题（重复、缺少前置、损坏文件等）。</summary>
    public List<string> ModIssues { get; init; } = new();

    /// <summary>日志末尾（约 30 行），用等宽字体展示。</summary>
    public string LogTail { get; init; } = "";

    public int? ExitCode { get; init; }

    /// <summary>是否有可以打开的日志（没有日志时窗口禁用「打开日志」）。</summary>
    public bool CanOpenLog { get; init; } = true;

    /// <summary>导出 / 复制用的纯文本报告。</summary>
    public string ToText()
    {
        var builder = new StringBuilder();
        builder.AppendLine(Title);
        if (!string.IsNullOrWhiteSpace(InstanceName))
        {
            builder.Append("版本：").Append(InstanceName);
            if (!string.IsNullOrWhiteSpace(InstanceMeta)) builder.Append("（").Append(InstanceMeta).Append('）');
            builder.AppendLine();
        }
        builder.Append("退出码：").AppendLine(ExitCode?.ToString() ?? "未知");
        builder.AppendLine();
        builder.AppendLine(Summary);

        if (KeyFactors.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("== 可能原因 ==");
            foreach (var factor in KeyFactors)
            {
                builder.Append('[').Append(factor.Label).Append("] ").AppendLine(factor.Text);
            }
        }
        if (Suggestions.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("== 建议 ==");
            for (var i = 0; i < Suggestions.Count; i++)
            {
                builder.Append(i + 1).Append(". ").AppendLine(Suggestions[i]);
            }
        }
        if (ModIssues.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("== 模组问题 ==");
            foreach (var issue in ModIssues) builder.Append("· ").AppendLine(issue);
        }
        if (!string.IsNullOrWhiteSpace(LogTail))
        {
            builder.AppendLine();
            builder.AppendLine("== 日志末尾 ==");
            builder.AppendLine(LogTail);
        }
        return builder.ToString().TrimEnd() + Environment.NewLine;
    }
}

/// <summary>启动失败报告里的一条「可能原因」。</summary>
public sealed class LaunchFailureFactor
{
    public string Label { get; init; } = "";
    public string Text { get; init; } = "";
}

public sealed class CrashAnalyzer
{
    private static readonly Regex MissingDep = new(
        @"Mod '([^']+)'[^,;]*?requires (?:version )?(any version|[\w.+\-]+)(?: or (?:later|newer))? of ([a-z0-9_\-]+), which is missing!",
        RegexOptions.IgnoreCase);

    public bool ShouldMakeReport(IEnumerable<string> lines, int? exitCode)
    {
        var text = string.Join('\n', lines);
        return (exitCode.HasValue && exitCode.Value != 0)
               || text.Contains("---- Minecraft Crash Report ----", StringComparison.Ordinal)
               || text.Contains("A fatal error has been detected by the Java Runtime", StringComparison.Ordinal);
    }

    public CrashReport Build(IEnumerable<string> lines, int? exitCode)
    {
        var list = lines.ToList();
        var text = string.Join('\n', list);
        var tail = string.Join('\n', list.TakeLast(120));
        var reportId = DateTimeOffset.Now.ToUnixTimeMilliseconds().ToString("x");

        var dep = MissingDep.Match(tail);
        if (dep.Success)
        {
            var rawName = dep.Groups[1].Value;
            var modName = Regex.Replace(rawName, @"\s*\([^)]*\)\s*$", "");
            var modId = Regex.Match(rawName, @"\(([^)]+)\)").Groups[1].Value;
            if (string.IsNullOrEmpty(modId)) modId = modName;
            var requiredVersion = dep.Groups[2].Value;
            var depId = dep.Groups[3].Value;
            return new CrashReport
            {
                Id = reportId,
                Kind = "missing-dependency",
                Summary = $"“{modName}” 需要依赖 {depId}，但当前版本中没有找到它。",
                Sections =
                {
                    new CrashSection { Label = "缺少必要模组或依赖", Tone = "warn", Text = $"{modName} ({modId}) 需要依赖 {depId} {requiredVersion}，但当前版本未安装该依赖。" },
                    new CrashSection { Label = "原始原因", Text = dep.Value },
                    new CrashSection { Label = "Loader 建议", Tone = "muted", Text = $"Install {depId}, version {requiredVersion} or later." },
                },
                Suggestions =
                {
                    $"自动下载并安装 {depId}",
                    $"禁用 {modName} 后重试启动",
                    "查看完整崩溃报告以确认其他冲突",
                },
                ExitCode = exitCode,
            };
        }

        if (Regex.IsMatch(text, "UnsupportedClassVersionError|compiled by a more recent version", RegexOptions.IgnoreCase))
        {
            return Report(reportId, "java-version", "游戏使用的 Java 版本过低。", exitCode, list,
                ("Java 版本不匹配", "模组或游戏本体由更高版本的 Java 编译，当前 Java 无法加载这些类文件。", "warn"),
                ("建议", "在设置中选择对应的 Java（1.20.5+ 需要 Java 21，1.17+ 需要 Java 17，1.12.2 需要 Java 8）。", "muted"));
        }

        if (text.Contains("OutOfMemoryError", StringComparison.Ordinal))
        {
            return Report(reportId, "memory", "游戏因内存不足而崩溃。", exitCode, list,
                ("内存不足", "Java 堆内存耗尽，常见于大型整合包或渲染距离过高。", "warn"));
        }

        if (Regex.IsMatch(text, "OptiFine", RegexOptions.IgnoreCase) && Regex.IsMatch(text, "conflict|mixin|crash", RegexOptions.IgnoreCase))
        {
            return Report(reportId, "optifine", "OptiFine 与其他渲染优化模组冲突。", exitCode, list,
                ("模组冲突", "OptiFine 与 Sodium / Iris / Embeddium 等不能同时安装。", "warn"));
        }

        if (Regex.IsMatch(text, "ModResolutionException|Duplicate mods|Missing or unsupported mandatory dependencies", RegexOptions.IgnoreCase))
        {
            return Report(reportId, "mod-conflict", "加载器解析模组依赖失败，存在冲突或缺失。", exitCode, list,
                ("模组解析失败", "加载器在启动前校验模组依赖时失败，常见于版本不匹配或重复安装。", "warn"));
        }

        if (Regex.IsMatch(text, "GLFW|OpenGL|Failed to create window", RegexOptions.IgnoreCase))
        {
            return Report(reportId, "graphics-driver", "图形驱动或 OpenGL 初始化失败。", exitCode, list,
                ("图形设备异常", "游戏无法创建渲染窗口，通常是显卡驱动或远程桌面环境导致。", "warn"));
        }

        return new CrashReport
        {
            Id = reportId,
            Kind = "unknown",
            Summary = exitCode is > 0 ? $"游戏异常退出（退出码 {exitCode}）。" : "游戏异常退出，未能自动定位原因。",
            Sections =
            {
                new CrashSection { Label = "退出信息", Tone = "muted", Text = $"退出码：{exitCode?.ToString() ?? "未知"}" },
                new CrashSection { Label = "日志末尾", Text = string.Join('\n', list.TakeLast(25)) },
            },
            Suggestions = { "查看完整日志以定位错误", "尝试禁用最近安装的模组", "关闭光影或提高分配内存后重试" },
            ExitCode = exitCode,
        };
    }

    public string SaveReport(CrashReport report, IEnumerable<string> lines)
    {
        Paths.EnsureCreated();
        var path = Path.Combine(Paths.LogsDir, $"crash-{report.Id}.log");
        File.WriteAllLines(path, lines);
        return path;
    }

    /* ---------------- 启动失败分析（PCL2 风格错误报告） ---------------- */

    /// <summary>
    /// 根据启动结果 + 最近游戏日志生成启动失败报告。
    /// 规则按「缺依赖 → 模组冲突 → Java → 内存 → 图形 → 文件损坏 → 加载器版本」的顺序收集可能原因；
    /// 只有命中模组类问题时才扫描版本 mods 目录（只读、异常不影响报告生成）。
    /// </summary>
    public LaunchFailureReport AnalyzeLaunchFailure(
        Instance? instance,
        LaunchResult result,
        IReadOnlyList<string>? logLines,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        result ??= new LaunchResult();

        var lines = logLines is null
            ? Array.Empty<string>()
            : logLines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        // 只在日志末尾一段里匹配，避免超长日志拖慢分析
        var searchLines = lines.Length > 400 ? lines.TakeLast(400).ToArray() : lines;
        var errorText = result.Error ?? "";
        // 启动准备阶段的错误没有游戏日志，错误文本本身也要参与规则匹配。
        var text = errorText + '\n' + string.Join('\n', searchLines);

        var factors = new List<LaunchFailureFactor>();
        var suggestions = new List<string>();
        var modIssues = new List<string>();
        var kind = "";

        void AddFactor(string label, string detail)
        {
            if (factors.Count >= 8) return;
            var value = Cut(detail, 320);
            if (value.Length == 0) return;
            if (factors.Any(item => string.Equals(item.Label, label, StringComparison.Ordinal))) return;
            factors.Add(new LaunchFailureFactor { Label = label, Text = value });
        }

        void AddSuggestion(string suggestion)
        {
            if (suggestions.Count >= 6) return;
            var value = (suggestion ?? "").Trim();
            if (value.Length == 0 || suggestions.Contains(value, StringComparer.Ordinal)) return;
            suggestions.Add(value);
        }

        void SetKind(string value)
        {
            if (kind.Length == 0) kind = value;
        }

        var modRelated = false;

        // 1) 启动准备阶段的明确错误：这些信息不需要日志就能给出结论。
        if (errorText.Contains("启动前命令执行失败", StringComparison.Ordinal))
        {
            SetKind("pre-launch-command");
            AddFactor("启动前命令失败", "版本设置里的「启动前命令」没有返回退出码 0，启动器因此取消了这次启动。");
            AddSuggestion("打开「版本设置 → 启动前命令」，先在命令行里单独运行它，确认退出码为 0。");
            AddSuggestion("不确定用途时可以先清空「启动前命令」，再重新启动游戏。");
        }

        if (Regex.IsMatch(errorText, "启动 Java 进程失败|无法启动 Java 进程", RegexOptions.IgnoreCase))
        {
            SetKind("java-process");
            AddFactor("Java 进程无法启动", "Java 可执行文件不存在、被移动或删除，或者没有执行权限，启动命令没有真正运行起来。");
            AddSuggestion("到「设置 → 启动 → Java 路径」重新选择有效的 java.exe，或点「重新检测」。");
            AddSuggestion("检查安全软件是否拦截了启动器或 Java，必要时把游戏目录和 Java 加入白名单。");
        }

        if (errorText.Contains("版本不存在", StringComparison.Ordinal)
            || errorText.Contains("账户不存在", StringComparison.Ordinal)
            || errorText.Contains("没有指定游戏版本", StringComparison.Ordinal)
            || errorText.Contains("版本号不合法", StringComparison.Ordinal))
        {
            SetKind("instance-config");
            AddFactor("版本配置不完整", FirstLine(errorText));
            AddSuggestion("打开版本设置，确认已选择游戏版本，账户也已在「账户」页登录后再启动。");
        }

        if (Regex.IsMatch(errorText, "UnauthorizedAccessException|Access to the path|拒绝访问|权限不足", RegexOptions.IgnoreCase))
        {
            SetKind("permission");
            AddFactor("游戏目录没有写权限", "启动器无法创建或写入版本目录，通常是目录被其它程序占用、被安全软件拦截，或装在了受保护目录。");
            AddSuggestion("关闭正在占用游戏目录的程序后重试，并把游戏目录移到普通文件夹（不要放在 C:\\Program Files）。");
            AddSuggestion("把启动器和游戏目录加入安全软件白名单，避免文件读写被拦截。");
        }

        if (errorText.Contains("已取消启动", StringComparison.Ordinal))
        {
            SetKind("cancelled");
            AddFactor("启动已取消", "启动过程在游戏进程真正运行前被取消，因此没有产生可分析的启动日志。");
            AddSuggestion("重新点击「启动游戏」；如果反复被取消，请查看日志末尾是否有其它错误。");
        }

        // 2) 缺少前置模组 / 依赖不满足。
        var missingDep = MissingDep.Match(text);
        var forgeMissingDeps = Regex.Matches(
            text,
            @"Mod ID:\s*'([^']+)'\s*,\s*Requested by:\s*'([^']+)'",
            RegexOptions.IgnoreCase);
        var missingDepHit = missingDep.Success
                            || forgeMissingDeps.Count > 0
                            || Regex.IsMatch(text,
                                "Missing or unsupported mandatory dependencies|Incompatible mod set|ModResolutionException|missing mod|Mod file .*? requires .*? which is missing",
                                RegexOptions.IgnoreCase)
                            || (Regex.IsMatch(text, "NoClassDefFoundError|ClassNotFoundException", RegexOptions.IgnoreCase)
                                && Regex.IsMatch(text, @"mixins?|fabric|forge|neoforge|mod", RegexOptions.IgnoreCase));
        if (missingDepHit)
        {
            SetKind("missing-dependency");
            modRelated = true;
            var modName = "";
            var missingId = "";

            if (missingDep.Success)
            {
                modName = CleanModName(missingDep.Groups[1].Value);
                missingId = missingDep.Groups[3].Value.Trim();
                AddFactor("缺少前置模组",
                    $"「{modName}」需要前置 {missingId}（版本 {missingDep.Groups[2].Value}），但当前版本里没有安装它。");
            }

            if (forgeMissingDeps.Count > 0)
            {
                var parts = new List<string>();
                foreach (Match match in forgeMissingDeps)
                {
                    var requestedBy = CleanModName(match.Groups[2].Value);
                    var requiredId = match.Groups[1].Value.Trim();
                    parts.Add($"「{requestedBy}」需要 {requiredId}");
                    if (missingId.Length == 0) missingId = requiredId;
                }
                AddFactor("依赖版本不满足",
                    "加载器报告：" + string.Join("；", parts.Take(4)) + "，但版本里缺少对应模组或版本区间不匹配。");
            }

            if (modName.Length == 0 && missingId.Length == 0)
            {
                AddFactor("模组依赖缺失", "加载器在启动前校验模组依赖时失败，常见原因是缺少前置模组，或前置模组的版本区间与要求不一致。");
            }

            var raw = FindLine(text,
                "Missing or unsupported mandatory dependencies",
                "ModResolutionException",
                "Incompatible mod set",
                "NoClassDefFoundError",
                "which is missing");
            if (raw is not null) AddFactor("加载器原始报错", raw);

            AddSuggestion("到「资源」页搜索并安装缺失的前置模组，或重新下载整合包补全依赖。");
            AddSuggestion("确认 Fabric / Forge / NeoForge 加载器版本与整合包要求一致（版本过旧也会报缺少依赖）。");
            if (modName.Length > 0) AddSuggestion($"暂时禁用「{modName}」，先让游戏启动，再补齐依赖。");
            if (missingId.Length > 0) AddSuggestion($"如果已经安装了 {missingId}，请检查它的版本是否落在要求的区间内。");
        }

        // 3) 模组冲突 / 重复安装。
        var conflictHit = Regex.IsMatch(text,
            @"Duplicate mods|Conflicting mods|Found conflicting mods|failed to load mod|Mixin apply failed|MixinTransformerError|mixin.*?(?:failed|error|conflict)",
            RegexOptions.IgnoreCase);
        var optifineHit = Regex.IsMatch(text, "OptiFine", RegexOptions.IgnoreCase)
                          && Regex.IsMatch(text, @"Sodium|Iris|Embeddium|Rubidium|Oculus|conflict|crash", RegexOptions.IgnoreCase);
        if (conflictHit || optifineHit)
        {
            SetKind("mod-conflict");
            modRelated = true;
            var names = ExtractModNames(text);
            AddFactor("模组冲突 / 重复安装",
                names.Count > 0
                    ? $"日志里涉及的模组：{string.Join('、', names.Take(6))}。同类功能的模组只能保留一个版本。"
                    : "加载器在加载某个模组时失败，常见原因是同类模组重复安装，或模组版本之间互相冲突。");
            if (optifineHit)
            {
                AddFactor("OptiFine 冲突", "OptiFine 与 Sodium / Iris / Embeddium 等渲染优化模组不能同时安装。");
            }

            var raw = FindLine(text,
                "Duplicate mods",
                "Conflicting mods",
                "failed to load mod",
                "Mixin apply failed",
                "MixinTransformerError");
            if (raw is not null) AddFactor("加载器原始报错", raw);

            AddSuggestion("删除重复或冲突的模组，只保留一个与当前游戏版本、加载器版本匹配的版本。");
            AddSuggestion("打开「版本 → 内容 → 检测冲突」，按提示移除重复或缺失的模组。");
            if (optifineHit) AddSuggestion("如果使用 OptiFine，请移除 Sodium / Iris / Embeddium 等替代模组后再启动。");
        }

        // 4) Java 版本不匹配。
        var javaHit = Regex.IsMatch(text,
            @"UnsupportedClassVersionError|compiled by a more recent version|Unsupported class file major version|requires (?:at least )?Java\s*\d+|requires JDK",
            RegexOptions.IgnoreCase);
        if (javaHit)
        {
            SetKind("java-version");
            var requiredJava = InferJavaVersion(text, instance);
            var current = result.FoundJava > 0 ? $"Java {result.FoundJava}" : "当前选择的 Java";
            AddFactor("Java 版本不匹配",
                $"游戏或模组需要 Java {requiredJava}，当前版本使用的是 {current}，低版本 Java 无法加载更高版本编译的类文件。");
            var raw = FindLine(text,
                "UnsupportedClassVersionError",
                "compiled by a more recent version",
                "Unsupported class file major version");
            if (raw is not null) AddFactor("Java 原始报错", raw);
            AddSuggestion($"在「设置 → 启动 → Java 路径」选择 Java {requiredJava}，或让启动器下载 Java {requiredJava} 后重新检测。");
            AddSuggestion($"也可以在版本设置里只给这个版本指定 Java {requiredJava}。");
            AddSuggestion("更换 Java 后重新启动；不要用 Java 8 启动 1.17 及以上版本。");
        }

        // 5) 内存不足。
        if (Regex.IsMatch(text, @"OutOfMemoryError|Java heap space|GC overhead limit exceeded|Unable to allocate memory", RegexOptions.IgnoreCase))
        {
            SetKind("memory");
            var allocated = AllocatedMemory(instance);
            AddFactor("内存不足", allocated > 0
                ? $"分配给游戏的 {allocated} MB 内存已经耗尽，大型整合包 / 高渲染距离 / 光影时很常见。"
                : "Java 堆内存已经耗尽，大型整合包 / 高渲染距离 / 光影时很常见。");
            AddSuggestion("在「版本设置 → 内存」里把内存提高到 4096–8192 MB（不要超过物理内存的一半）。");
            AddSuggestion("关闭光影、降低渲染距离，或先关掉其它占用内存的程序和多余的游戏版本。");
        }

        // 6) 图形 / OpenGL 初始化失败。
        var graphicsHit = Regex.IsMatch(text,
                              @"GLFW error|Failed to create window|Failed to create display|No OpenGL context|Pixel format not accelerated|OpenGL.*(?:not supported|unsupported)|WGL.*failed|无法创建窗口",
                              RegexOptions.IgnoreCase)
                          || (Regex.IsMatch(text, "OpenGL", RegexOptions.IgnoreCase)
                              && Regex.IsMatch(text, @"error|fail|crash|unsupported", RegexOptions.IgnoreCase));
        if (graphicsHit)
        {
            SetKind("graphics");
            AddFactor("图形 / OpenGL 初始化失败", "游戏无法创建渲染窗口，常见原因是显卡驱动过旧、远程桌面 / 虚拟机环境，或光影模组不兼容。");
            var raw = FindLine(text, "Pixel format", "GLFW error", "OpenGL context", "Failed to create window");
            if (raw is not null) AddFactor("图形原始报错", raw);
            AddSuggestion("到显卡官网更新驱动（NVIDIA / AMD / Intel），然后重新启动游戏。");
            AddSuggestion("暂时移走 shaderpacks 里的光影，确认是否由光影导致。");
            AddSuggestion("不要通过远程桌面 / 虚拟机启动游戏，这些环境可能没有可用的 OpenGL。");
            AddSuggestion("在「设置 → 启动 → 游戏窗口大小」改用窗口模式，或在 JVM 参数里加 -Dfml.readTimeout=120。");
        }

        // 7) 游戏文件缺失 / 损坏。
        if (Regex.IsMatch(text,
                @"NoSuchFileException|FileNotFoundException|zip END header|corrupt|Invalid or corrupt jarfile|Error opening zip file|not a valid zip|Unexpected end of ZLIB",
                RegexOptions.IgnoreCase))
        {
            SetKind("corrupted-files");
            AddFactor("游戏文件缺失或损坏", "日志里出现了找不到文件或压缩包损坏的错误，通常是文件下载不完整、安装被中断或磁盘写满。");
            var raw = FindLine(text,
                "NoSuchFileException",
                "FileNotFoundException",
                "zip END header",
                "corrupt",
                "Error opening zip file");
            if (raw is not null) AddFactor("文件原始报错", raw);
            AddSuggestion("到版本页点「检查并修复」，让启动器重新校验并补全游戏文件。");
            AddSuggestion("检查 mods 里是否有 0 KB 或下载不完整的模组，删除后重新下载。");
            AddSuggestion("确认磁盘剩余空间充足，然后再次启动。");
        }

        // 8) Forge / NeoForge / Fabric 加载器版本不匹配。
        if (kind != "missing-dependency"
            && Regex.IsMatch(text,
                @"This mod requires|forge version|fabric-loader|neoforge(?:d)? version|requires (?:Forge|NeoForge|Fabric)|loader version|Mod file .*? requires",
                RegexOptions.IgnoreCase))
        {
            SetKind("loader-mismatch");
            modRelated = true;
            AddFactor("加载器版本不匹配", "日志显示模组要求特定版本的加载器（Forge / NeoForge / Fabric），当前版本的加载器版本过旧或过新。");
            var raw = FindLine(text, "This mod requires", "forge version", "fabric-loader", "neoforge", "loader version");
            if (raw is not null) AddFactor("加载器原始报错", raw);
            AddSuggestion("打开版本设置，重新选择与整合包 / 模组匹配的加载器版本（通常以整合包指定的版本为准）。");
            AddSuggestion("不要手动升级加载器版本：模组作者适配的版本区间通常写在模组页的说明里。");
        }

        // 9) 日志里直接提到的模组文件：即使不扫描 mods 目录也能给用户明确线索。
        if (modRelated)
        {
            var mentionedJars = ExtractJarNames(text);
            if (mentionedJars.Count > 0)
            {
                modIssues.Add("日志中提到的模组文件：" + string.Join('、', mentionedJars));
            }
        }

        // 10) 扫描版本 mods 目录：重复 / 缺少前置 / 损坏文件（只在模组类失败时扫描，控制耗时）。
        if (modRelated && instance is not null)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var instanceDir = ResolveInstanceDir(instance);
                if (!string.IsNullOrWhiteSpace(instanceDir) && Directory.Exists(Path.Combine(instanceDir, "mods")))
                {
                    var issues = ModScanner.Scan(instanceDir)
                        .OrderByDescending(issue => string.Equals(issue.Severity, "error", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    foreach (var issue in issues.Take(6))
                    {
                        var line = issue.Title + "：" + Cut(issue.Detail, 120);
                        if (!modIssues.Contains(line, StringComparer.Ordinal)) modIssues.Add(line);
                    }
                    if (issues.Count > 6)
                    {
                        modIssues.Add($"另有 {issues.Count - 6} 个模组问题，可打开「版本 → 内容 → 检测冲突」查看。");
                    }
                }
            }
            catch (Exception ex)
            {
                AppServices.Log("启动失败分析：扫描模组目录失败 - " + ex.Message);
            }
        }

        // 11) 没有命中任何规则时的兜底建议。
        if (factors.Count == 0)
        {
            kind = "unknown";
            AddFactor("未能自动定位原因", "日志里没有命中常见的错误特征。请查看下方日志末尾的原始报错；反馈问题时请附上导出的报告。");
            AddSuggestion("确认 Java 版本与游戏版本匹配：1.20.5+ 需要 Java 21，1.17+ 需要 Java 17，1.12.2 需要 Java 8。");
            AddSuggestion("在「版本设置 → 内存」里适当提高内存，并关闭光影 / 降低渲染距离后重试。");
            AddSuggestion("到版本页使用「检查并修复」补全游戏文件，并确认磁盘空间充足。");
            AddSuggestion("临时禁用最近安装的模组，排除模组导致的问题。");
        }
        else if (suggestions.Count < 2)
        {
            AddSuggestion("问题仍然存在时，可导出报告并附上日志末尾到社区求助。");
        }

        var reason = FirstLine(errorText);
        if (reason.Length == 0)
        {
            reason = result.Pid is > 0 ? "游戏进程启动后立即退出。" : "启动没有完成。";
        }
        var primary = kind == "unknown" ? null : factors.FirstOrDefault();
        string summary;
        if (kind == "cancelled")
        {
            summary = "启动已取消，游戏没有运行。";
        }
        else if (primary is null || reason.Contains(primary.Label, StringComparison.Ordinal))
        {
            // 错误文本本身已经能说明原因时，不再重复追加提示。
            summary = reason;
        }
        else
        {
            summary = reason.TrimEnd('。', '.', ' ') + $"，可能的原因是{primary.Label}。";
        }

        return new LaunchFailureReport
        {
            Title = result.Pid is > 0 ? "游戏异常退出" : "启动失败",
            Kind = kind.Length == 0 ? "unknown" : kind,
            Summary = summary,
            InstanceName = instance?.Name ?? "",
            InstanceMeta = instance is null ? "" : $"{instance.Version} · {LoaderText(instance.Loader)}",
            KeyFactors = factors,
            Suggestions = suggestions,
            ModIssues = modIssues,
            LogTail = string.Join('\n', lines.TakeLast(30)),
            ExitCode = result.Pid is > 0 ? ReadExitCode(errorText) : null,
            CanOpenLog = lines.Length > 0 || SafeLogFileExists(),
        };
    }

    /// <summary>版本目录：Instance.Path 优先（展开环境变量），否则 &lt;gameDir&gt;/versions/&lt;Name&gt;。</summary>
    private static string ResolveInstanceDir(Instance instance)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(instance.Path))
            {
                return Environment.ExpandEnvironmentVariables(instance.Path.Trim());
            }
            var name = string.IsNullOrWhiteSpace(instance.Name)
                ? (string.IsNullOrWhiteSpace(instance.Version) ? "instance" : instance.Version)
                : instance.Name;
            var gameDir = Paths.GameDir(AppServices.Store.Settings.GameDir);
            return Path.Combine(gameDir, "versions", Paths.SafeFolderName(name));
        }
        catch
        {
            return "";
        }
    }

    /// <summary>日志查看器默认打开的 latest.log 是否存在（不存在时窗口禁用「打开日志」）。</summary>
    private static bool SafeLogFileExists()
    {
        try
        {
            return File.Exists(Path.Combine(Paths.LogsDir, "latest.log"));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>从启动器返回的错误文本里读退出码（启动流程不会把 Process.ExitCode 带进 LaunchResult）。</summary>
    private static int? ReadExitCode(string? errorText)
    {
        var match = Regex.Match(errorText ?? "", @"退出码\s*(-?\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var code) ? code : null;
    }

    /// <summary>当前版本实际分配的内存（版本优先，其次全局设置），未知时返回 0。</summary>
    private static int AllocatedMemory(Instance? instance)
    {
        if (instance?.MemoryMb is { } own && own > 0) return own;
        try
        {
            return AppServices.Store.Settings.MemoryMb;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>从日志推断需要的 Java 大版本：class file 版本 - 44，或显式 "requires Java N"，兜底按游戏版本推断。</summary>
    private static int InferJavaVersion(string? text, Instance? instance)
    {
        var classFile = Regex.Match(text ?? "", @"class file version (\d+)", RegexOptions.IgnoreCase);
        if (classFile.Success && int.TryParse(classFile.Groups[1].Value, out var major) && major is >= 45 and <= 110)
        {
            return major - 44;
        }
        var explicitJava = Regex.Match(text ?? "", @"requires (?:at least )?Java\s*(\d+)", RegexOptions.IgnoreCase);
        if (explicitJava.Success && int.TryParse(explicitJava.Groups[1].Value, out var java) && java is >= 8 and <= 30)
        {
            return java;
        }
        try
        {
            if (instance is not null && !string.IsNullOrWhiteSpace(instance.Version))
            {
                return JavaService.RequiredMajor(instance.Version);
            }
        }
        catch
        {
            /* 版本号解析失败时用下方兜底值 */
        }
        return 17;
    }

    /// <summary>日志里出现的 .jar 文件名（去重，最多 6 个），用于给用户指出可疑模组。</summary>
    private static List<string> ExtractJarNames(string text)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return names;
        foreach (Match match in Regex.Matches(text, @"([\w][\w.\- ]{1,80}\.jar)\b"))
        {
            var name = match.Groups[1].Value.Trim();
            if (name.Length < 5 || name.Length > 100) continue;
            if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            names.Add(name);
            if (names.Count >= 6) break;
        }
        return names;
    }

    /// <summary>从冲突 / 报错文本里提取模组名（引号里的名字、.jar 文件名、mixin 配置名）。</summary>
    private static List<string> ExtractModNames(string text)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return names;

        void Add(string? value)
        {
            var name = CleanModName(value ?? "");
            if (name.Length < 2 || name.Length > 80) return;
            if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
            if (names.Count < 8) names.Add(name);
        }

        foreach (Match match in Regex.Matches(text, @"(?:Mod file|Mod|mod)\s+['""]([^'""\r\n]{2,80})['""]"))
        {
            Add(match.Groups[1].Value);
        }
        foreach (Match match in Regex.Matches(text, @"([\w][\w.\- ]{1,80})\.jar\b"))
        {
            Add(match.Groups[1].Value + ".jar");
        }
        foreach (Match match in Regex.Matches(text, @"([\w][\w.\-]{1,60})\.mixins\.json"))
        {
            Add(match.Groups[1].Value);
        }
        return names;
    }

    /// <summary>清理模组名：去掉首尾引号与 Forge 风格的 "(modid)" 后缀。</summary>
    private static string CleanModName(string raw)
    {
        var text = (raw ?? "").Trim().Trim('\'', '"');
        text = Regex.Replace(text, @"\s*\([^)]*\)\s*$", "");
        return Cut(text, 80);
    }

    /// <summary>在日志里找第一条包含任一关键字的行，作为「原始报错」展示。</summary>
    private static string? FindLine(string text, params string[] markers)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            foreach (var marker in markers)
            {
                if (line.Contains(marker, StringComparison.OrdinalIgnoreCase)) return Cut(line, 260);
            }
        }
        return null;
    }

    /// <summary>启动流程返回的错误文本可能包含多行「日志末尾」，摘要只取第一行。</summary>
    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var line = text.Split('\n').FirstOrDefault() ?? "";
        return Cut(line, 200);
    }

    private static string Cut(string? text, int max)
    {
        var value = (text ?? "").Trim();
        if (value.Length <= max) return value;
        return value[..max] + "…";
    }

    private static string LoaderText(string loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "vanilla" => "原版",
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        _ => loader ?? "",
    };

    private static CrashReport Report(string id, string kind, string summary, int? exitCode, List<string> lines,
        params (string label, string text, string tone)[] sections)
    {
        return new CrashReport
        {
            Id = id,
            Kind = kind,
            Summary = summary,
            Sections = sections.Select(s => new CrashSection { Label = s.label, Text = s.text, Tone = s.tone }).ToList(),
            Suggestions = { "查看完整崩溃报告", "禁用最近安装的模组后重试", "在设置中调整 Java 或内存" },
            ExitCode = exitCode,
        };
    }
}
