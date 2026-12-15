using System.IO;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>单个版本「删除游戏文件」的安全性预检结果。</summary>
public sealed record InstanceDeleteCheck(
    Instance Instance,
    string Directory,
    bool CanDeleteFiles,
    string Reason,
    int SaveCount)
{
    /// <summary>版本显示名（空名兜底）。</summary>
    public string Name => string.IsNullOrWhiteSpace(Instance?.Name) ? "未命名版本" : Instance!.Name.Trim();
}

/// <summary>批量删除时所有目标的预检结果汇总。</summary>
public sealed record InstanceDeletePlan(IReadOnlyList<InstanceDeleteCheck> Items)
{
    /// <summary>只有全部目标都能安全删除游戏文件时才为 true（批量勾选框据此启用）。</summary>
    public bool AllCanDeleteFiles => Items.Count > 0 && Items.All(item => item.CanDeleteFiles);

    /// <summary>不能删除游戏文件的目标（本次只能移除这些版本的记录）。</summary>
    public IReadOnlyList<InstanceDeleteCheck> Blocked => Items.Where(item => !item.CanDeleteFiles).ToList();

    /// <summary>可以安全删除游戏文件的目标。</summary>
    public IReadOnlyList<InstanceDeleteCheck> Allowed => Items.Where(item => item.CanDeleteFiles).ToList();

    /// <summary>不能删除游戏文件的版本名（按选中顺序）。</summary>
    public IReadOnlyList<string> BlockedNames => Blocked.Select(item => item.Name).ToList();

    /// <summary>全部可删目标的存档数量合计（不可删目标不计入）。</summary>
    public int SaveCount => Allowed.Sum(item => item.SaveCount);
}

/// <summary>
/// 删除预检所需的上下文（纯数据，便于自检直接构造，不依赖 WPF / 真实用户数据）。
/// 生产代码用 <see cref="FromStore"/> 从 Store 构造。
/// </summary>
public sealed record InstanceDeletionContext
{
    /// <summary>主游戏根目录（已解析，通常 = Paths.GameDir(Settings.GameDir)）；空 Path 的版本按它解析默认目录。</summary>
    public string MainGameDir { get; init; } = "";

    /// <summary>全部游戏根目录（含主目录；Settings.GameDir + Settings.GameDirs 规范化后的结果）。</summary>
    public IReadOnlyList<string> GameDirs { get; init; } = Array.Empty<string>();

    /// <summary>当前配置里的全部版本记录（用于检测目录重叠 / 共享）。</summary>
    public IReadOnlyList<Instance> AllInstances { get; init; } = Array.Empty<Instance>();

    /// <summary>正在运行的版本 Id（AppServices.Launcher.RunningInstanceIds）。</summary>
    public IReadOnlyList<string> RunningInstanceIds { get; init; } = Array.Empty<string>();

    /// <summary>启动器数据根目录（Paths.Root）；目标等于它或它的上级目录时拒绝。</summary>
    public string DataRoot { get; init; } = Paths.Root;

    /// <summary>启动器程序目录（AppContext.BaseDirectory）；目标等于它或它的上级目录时拒绝。</summary>
    public string LauncherDir { get; init; } = AppContext.BaseDirectory;

    /// <summary>从 Store 构造上下文：快照版本列表、运行中的版本与游戏根目录。</summary>
    public static InstanceDeletionContext FromStore(Store store, IReadOnlyCollection<string>? runningInstanceIds = null)
    {
        if (store is null) throw new ArgumentNullException(nameof(store));
        var settings = store.Settings;
        return new InstanceDeletionContext
        {
            // 与 PageUi.GameRoot / PageUi.InstanceDir 保持同一口径。
            MainGameDir = Paths.GameDir(settings.GameDir),
            GameDirs = Paths.NormalizeGameDirs(settings.GameDir, settings.GameDirs),
            AllInstances = store.Instances.ToList(),
            RunningInstanceIds = runningInstanceIds?.ToList() ?? InstanceDeletionService.CurrentRunningInstanceIds().ToList(),
            DataRoot = Paths.Root,
            LauncherDir = AppContext.BaseDirectory,
        };
    }
}

/// <summary>
/// 删除版本时的目录安全判定与文件删除（纯逻辑，不依赖 UI）。
/// 设计原则：默认最小权限——只允许删除「版本自己的目录」，且默认由调用方只删记录；
/// 只有预检通过、用户明确勾选「删除游戏文件」并确认后，才递归删除该目录。
/// </summary>
public static class InstanceDeletionService
{
    /// <summary>删除确认里勾选项的默认文案（含不可恢复与删除范围提示）。</summary>
    public const string OptionText = "删除游戏文件（不可恢复，含 mods / 存档 / 配置）";

    /// <summary>系统特殊目录：这些目录本身及其上级目录一律不允许作为删除目标。</summary>
    private static readonly Environment.SpecialFolder[] SpecialFolders =
    {
        Environment.SpecialFolder.Desktop,
        Environment.SpecialFolder.DesktopDirectory,
        Environment.SpecialFolder.CommonDesktopDirectory,
        Environment.SpecialFolder.MyDocuments,
        Environment.SpecialFolder.Personal,
        Environment.SpecialFolder.CommonDocuments,
        Environment.SpecialFolder.MyMusic,
        Environment.SpecialFolder.MyPictures,
        Environment.SpecialFolder.MyVideos,
        Environment.SpecialFolder.CommonMusic,
        Environment.SpecialFolder.CommonPictures,
        Environment.SpecialFolder.CommonVideos,
        Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolder.CommonApplicationData,
        Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.CommonProgramFiles,
        Environment.SpecialFolder.CommonProgramFilesX86,
        Environment.SpecialFolder.Windows,
        Environment.SpecialFolder.System,
        Environment.SpecialFolder.SystemX86,
        Environment.SpecialFolder.Favorites,
        Environment.SpecialFolder.Recent,
        Environment.SpecialFolder.SendTo,
        Environment.SpecialFolder.StartMenu,
        Environment.SpecialFolder.CommonStartMenu,
        Environment.SpecialFolder.Startup,
        Environment.SpecialFolder.CommonStartup,
        Environment.SpecialFolder.Programs,
        Environment.SpecialFolder.CommonPrograms,
        Environment.SpecialFolder.Templates,
        Environment.SpecialFolder.CommonTemplates,
        Environment.SpecialFolder.InternetCache,
        Environment.SpecialFolder.Cookies,
        Environment.SpecialFolder.History,
        Environment.SpecialFolder.Fonts,
        Environment.SpecialFolder.Resources,
    };

    /// <summary>用户目录下常见的特殊子目录（桌面 / 文档 / 下载等）。</summary>
    private static readonly string[] UserSpecialSubFolders =
    {
        "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos",
    };

    /// <summary>当前运行中的版本 Id（未初始化启动器 / 异常时返回空列表）。</summary>
    public static IReadOnlyList<string> CurrentRunningInstanceIds()
    {
        try
        {
            return AppServices.Launcher?.RunningInstanceIds ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// 解析版本目录，规则与 <c>PageUi.InstanceDir</c> 一致：
    /// Path 非空用 Path；否则 &lt;主游戏根&gt;/versions/&lt;SafeFolderName(Name)&gt;；都为空回退到主游戏根。
    /// 这里返回未规范化的原始路径（与 PageUi 相同）；<see cref="InstanceDeleteCheck.Directory"/> 是规范化后的绝对路径。
    /// </summary>
    public static string ResolveDirectory(Instance instance, InstanceDeletionContext context)
    {
        if (instance is null) return "";
        var mainRoot = context?.MainGameDir ?? "";
        if (!string.IsNullOrWhiteSpace(instance.Path)) return instance.Path;
        if (!string.IsNullOrWhiteSpace(instance.Name))
            return Path.Combine(mainRoot, "versions", Paths.SafeFolderName(instance.Name));
        return mainRoot;
    }

    /// <summary>单个版本的安全预检（从 Store 构造上下文；runningInstanceIds 为 null 时自动读取运行中的版本）。</summary>
    public static InstanceDeleteCheck Check(Store store, Instance instance, IReadOnlyCollection<string>? runningInstanceIds = null)
        => Check(instance, InstanceDeletionContext.FromStore(store, runningInstanceIds));

    /// <summary>单个版本的安全预检。只读取磁盘属性与 saves 目录，不做任何删除。</summary>
    public static InstanceDeleteCheck Check(Instance instance, InstanceDeletionContext context)
    {
        if (instance is null) throw new ArgumentNullException(nameof(instance));
        if (context is null) throw new ArgumentNullException(nameof(context));
        var scope = BuildScope(context);
        return CheckCore(instance, context, scope.Roots, scope.ProtectedDirs);
    }

    /// <summary>批量预检（从 Store 构造上下文）。</summary>
    public static InstanceDeletePlan CheckMany(Store store, IEnumerable<Instance> instances, IReadOnlyCollection<string>? runningInstanceIds = null)
        => CheckMany(instances, InstanceDeletionContext.FromStore(store, runningInstanceIds));

    /// <summary>批量预检：逐个版本检查；任意一个不可删都会让整批勾选项禁用。</summary>
    public static InstanceDeletePlan CheckMany(IEnumerable<Instance> instances, InstanceDeletionContext context)
    {
        if (instances is null) throw new ArgumentNullException(nameof(instances));
        if (context is null) throw new ArgumentNullException(nameof(context));
        var scope = BuildScope(context);
        var items = new List<InstanceDeleteCheck>();
        foreach (var instance in instances)
        {
            if (instance is null) continue;
            items.Add(CheckCore(instance, context, scope.Roots, scope.ProtectedDirs));
        }
        return new InstanceDeletePlan(items);
    }

    /// <summary>
    /// 删除某个版本自己的目录（仅当预检通过时才执行；否则返回预检原因，不触碰磁盘）。
    /// 递归删除前会尽量清理只读属性；目标目录是链接 / 联接点、不是目录或不存在时拒绝。
    /// </summary>
    public static (bool Ok, string Error) DeleteFiles(Store store, Instance instance, IReadOnlyCollection<string>? runningInstanceIds = null)
        => DeleteFiles(instance, InstanceDeletionContext.FromStore(store, runningInstanceIds));

    /// <summary>删除某个版本自己的目录（先重新做安全预检，再删除）。</summary>
    public static (bool Ok, string Error) DeleteFiles(Instance instance, InstanceDeletionContext context)
    {
        if (instance is null) throw new ArgumentNullException(nameof(instance));
        if (context is null) throw new ArgumentNullException(nameof(context));
        var check = Check(instance, context);
        if (!check.CanDeleteFiles)
            return (false, string.IsNullOrWhiteSpace(check.Reason) ? "该版本目录不能安全删除" : check.Reason);
        return DeleteDirectoryCore(check.Directory);
    }

    /* ---------------- 安全判定 ---------------- */

    private static InstanceDeleteCheck CheckCore(
        Instance instance,
        InstanceDeletionContext context,
        IReadOnlyList<string> gameRoots,
        IReadOnlyList<string> protectedDirs)
    {
        var rawDir = ResolveDirectory(instance, context);
        var fullDir = TryNormalizePath(rawDir);
        var displayDir = fullDir ?? (rawDir ?? "").Trim();

        InstanceDeleteCheck Block(string reason)
            => new(instance, displayDir, false, reason, 0);

        // 运行中优先提示：用户最需要知道的是「先关游戏」。
        if (IsRunning(instance, context))
            return Block("版本正在运行，请先关闭游戏后再删除游戏文件");

        if (fullDir is null)
            return Block("版本目录为空或路径无效，无法删除");

        if (IsRootPath(fullDir))
            return Block("版本目录是磁盘根目录，不能删除");

        // 启动器数据 / 程序目录、系统特殊目录及其祖先：绝不允许删除。
        foreach (var protectedDir in protectedDirs)
        {
            if (IsSameOrAncestor(fullDir, protectedDir))
                return Block("版本目录是受保护的系统 / 启动器目录或其上级目录，不能删除");
        }

        // 游戏根目录：根本身及其上级目录拒绝；根内只允许 <root>/versions/<...> 下的版本目录。
        foreach (var root in gameRoots)
        {
            if (IsSameOrAncestor(fullDir, root))
                return Block("版本目录是游戏根目录或其上级目录，不能删除");
            if (!IsSameOrAncestor(root, fullDir)) continue;

            var versionsDir = Path.Combine(root, "versions");
            if (string.Equals(fullDir, versionsDir, StringComparison.OrdinalIgnoreCase))
                return Block("版本目录是 versions 文件夹本身，不能删除");
            if (!IsSameOrAncestor(versionsDir, fullDir))
                return Block("版本目录位于游戏根目录内但不在 versions 下，不能删除");
        }

        // 额外兜底：自动检测到的官方 .minecraft 等「未登记为游戏目录的根」本身包含 versions / assets，
        // 即使不在 Settings.GameDir + GameDirs 里也不允许把整个根当版本目录删掉。
        if (LooksLikeGameRoot(fullDir))
            return Block("版本目录包含 versions 等游戏根目录内容，不能删除");

        // 外部启动器共享目录：Modrinth App profile 的 mods / 存档 / profile.json 属于该启动器的配置，
        // 不能由本启动器自动删除（Prism / MultiMC 的共享根是 .minecraft，已由上面的游戏根规则拒绝）。
        if (ExternalInstanceImportService.DetectModrinthProfile(fullDir) is not null)
            return Block("版本目录是 Modrinth App 的共享配置（profile）目录，不能由启动器自动删除；可只删除版本记录，或到 Modrinth App 中管理该配置");

        // 与其它版本目录重叠：相同、包含其它版本目录、或位于其它版本目录内都拒绝（避免共享目录被误删）。
        foreach (var other in context.AllInstances)
        {
            if (other is null || ReferenceEquals(other, instance)) continue;
            if (string.Equals(other.Id, instance.Id, StringComparison.OrdinalIgnoreCase)) continue;
            var otherFull = TryNormalizePath(ResolveDirectory(other, context));
            if (otherFull is null) continue;
            // 指向游戏根目录（或其上级）的「共享根 / 不隔离」版本记录不是版本目录：
            // 它本身永远不能删除文件，也不应该让 <root>/versions/<版本> 被误判为「位于其它版本目录内」。
            // 目标等于游戏根或其上级的情况已在上面的游戏根规则里拒绝。
            if (gameRoots.Any(root => string.Equals(otherFull, root, StringComparison.OrdinalIgnoreCase)
                                      || IsSameOrAncestor(otherFull, root)))
            {
                continue;
            }

            if (string.Equals(otherFull, fullDir, StringComparison.OrdinalIgnoreCase))
                return Block($"与其它版本「{DisplayName(other)}」使用同一个目录，不能删除");
            if (IsSameOrAncestor(fullDir, otherFull))
                return Block($"该目录包含其它版本「{DisplayName(other)}」的目录，不能删除");
            if (IsSameOrAncestor(otherFull, fullDir))
                return Block($"该目录位于其它版本「{DisplayName(other)}」的目录内，不能删除");
        }

        // 目标必须真实存在且是普通文件夹；链接 / 联接点不删（避免顺着链接删到外部数据）。
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(fullDir);
        }
        catch (FileNotFoundException)
        {
            return Block("版本目录不存在，无需删除游戏文件");
        }
        catch (DirectoryNotFoundException)
        {
            return Block("版本目录不存在，无需删除游戏文件");
        }
        catch (Exception ex)
        {
            return Block("无法读取版本目录信息：" + ex.Message);
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return Block("版本目录是链接 / 联接点，不能安全删除");
        if ((attributes & FileAttributes.Directory) == 0)
            return Block("版本目录不存在或不是文件夹，无法删除");

        return new InstanceDeleteCheck(instance, fullDir, true, "", CountSaves(fullDir));
    }

    private static bool IsRunning(Instance instance, InstanceDeletionContext context)
    {
        if (string.IsNullOrWhiteSpace(instance.Id)) return false;
        foreach (var runningId in context.RunningInstanceIds)
        {
            if (string.Equals(runningId, instance.Id, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 构造预检范围：规范化游戏根目录 + 受保护目录（启动器数据 / 程序目录、系统特殊目录等）。
    /// </summary>
    private static (IReadOnlyList<string> Roots, IReadOnlyList<string> ProtectedDirs) BuildScope(InstanceDeletionContext context)
    {
        var roots = new List<string>();
        void AddRoot(string? raw)
        {
            var full = TryNormalizePath(raw);
            if (full is null || roots.Contains(full, StringComparer.OrdinalIgnoreCase)) return;
            roots.Add(full);
        }
        AddRoot(context.MainGameDir);
        if (context.GameDirs is not null)
        {
            foreach (var dir in context.GameDirs) AddRoot(dir);
        }

        var protectedDirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddProtected(string? raw)
        {
            var full = TryNormalizePath(raw);
            if (full is null || !seen.Add(full)) return;
            protectedDirs.Add(full);
        }

        // 启动器自身：数据目录、便携 / 旧数据目录、程序目录、可执行文件所在目录。
        AddProtected(context.DataRoot);
        AddProtected(Paths.PortableRoot);
        AddProtected(Paths.LegacyRoot);
        AddProtected(context.LauncherDir);
        AddProtected(AppContext.BaseDirectory);
        try { AddProtected(Path.GetDirectoryName(Environment.ProcessPath)); } catch { /* 个别环境取不到进程路径 */ }

        // 系统特殊目录：桌面 / 文档 / 下载 / 用户目录 / AppData / Program Files / Windows 等。
        foreach (var folder in SpecialFolders)
        {
            try { AddProtected(Environment.GetFolderPath(folder)); } catch { /* 个别特殊目录不可用 */ }
        }
        var profile = TryNormalizePath(Environment.GetEnvironmentVariable("USERPROFILE"));
        AddProtected(profile);
        if (profile is not null)
        {
            foreach (var name in UserSpecialSubFolders) AddProtected(Path.Combine(profile, name));
        }
        AddProtected(Environment.GetEnvironmentVariable("APPDATA"));
        AddProtected(Environment.GetEnvironmentVariable("LOCALAPPDATA"));
        AddProtected(Environment.GetEnvironmentVariable("ProgramData"));
        AddProtected(Environment.GetEnvironmentVariable("ProgramFiles"));
        AddProtected(Environment.GetEnvironmentVariable("ProgramFiles(x86)"));
        AddProtected(Environment.GetEnvironmentVariable("SystemRoot"));
        AddProtected(Environment.GetEnvironmentVariable("windir"));
        AddProtected(Environment.GetEnvironmentVariable("PUBLIC"));

        return (roots, protectedDirs);
    }

    /// <summary>目录里包含 versions（或同时含 libraries 与 assets）时，视为游戏根目录而非单个版本目录。</summary>
    private static bool LooksLikeGameRoot(string directory)
    {
        try
        {
            if (Directory.Exists(Path.Combine(directory, "versions"))) return true;
            if (Directory.Exists(Path.Combine(directory, "libraries"))
                && Directory.Exists(Path.Combine(directory, "assets")))
            {
                return true;
            }
        }
        catch
        {
            /* 属性读取失败时按「不像根目录」处理，后续还有存在性检查兜底 */
        }
        return false;
    }

    /// <summary>统计 &lt;dir&gt;/saves 下的存档目录数量（存档是 saves 下的文件夹；不存在 / 读取失败按 0）。</summary>
    private static int CountSaves(string directory)
    {
        try
        {
            var savesDir = Path.Combine(directory, "saves");
            if (!Directory.Exists(savesDir)) return 0;
            return Directory.EnumerateDirectories(savesDir).Count();
        }
        catch
        {
            return 0;
        }
    }

    /* ---------------- 路径工具 ---------------- */

    /// <summary>展开环境变量、补全绝对路径、去掉结尾分隔符；空 / 非法路径返回 null。</summary>
    private static string? TryNormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (expanded.Length == 0) return null;
            var full = Path.GetFullPath(expanded);
            return Path.TrimEndingDirectorySeparator(full);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>是否为磁盘根目录 / UNC 根（如 C:\ 或 \\server\share）。</summary>
    private static bool IsRootPath(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root)) return true;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(fullPath),
            Path.TrimEndingDirectorySeparator(root),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>ancestor 是否等于 path 或为 path 的上级目录（按目录边界比较，避免 versions 与 versions2 误判）。</summary>
    private static bool IsSameOrAncestor(string ancestor, string path)
    {
        if (string.Equals(ancestor, path, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = ancestor.EndsWith(Path.DirectorySeparatorChar)
            ? ancestor
            : ancestor + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string DisplayName(Instance instance)
        => string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name.Trim();

    /* ---------------- 实际删除 ---------------- */

    /// <summary>递归删除目标目录：先清只读属性，失败后重试一次；不会删除目标以外的任何目录。</summary>
    private static (bool Ok, string Error) DeleteDirectoryCore(string directory)
    {
        try
        {
            var attributes = File.GetAttributes(directory);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return (false, "版本目录是链接 / 联接点，不能安全删除");
            if ((attributes & FileAttributes.Directory) == 0)
                return (false, "版本目录不是文件夹，无法删除");

            ClearReadOnlyAttributes(directory);
            Directory.Delete(directory, recursive: true);
            return (true, "");
        }
        catch
        {
            // 有些只读 / 被短暂占用的文件在第一次遍历后才暴露，重试一次（仍失败则保留记录并给出原因）。
            try
            {
                if (!Directory.Exists(directory)) return (true, "");
                // 重试前再确认一次不是链接 / 联接点，避免两次尝试之间被替换成链接后顺着删除。
                var retryAttributes = File.GetAttributes(directory);
                if ((retryAttributes & FileAttributes.ReparsePoint) != 0)
                    return (false, "版本目录是链接 / 联接点，不能安全删除");
                if ((retryAttributes & FileAttributes.Directory) == 0)
                    return (false, "版本目录不是文件夹，无法删除");
                ClearReadOnlyAttributes(directory);
                Directory.Delete(directory, recursive: true);
                return (true, "");
            }
            catch (Exception retry)
            {
                if (!Directory.Exists(directory)) return (true, "");
                return (false, "删除目录失败：" + retry.Message);
            }
        }
    }

    /// <summary>
    /// 尽量清理目标目录内文件 / 文件夹的只读属性，让递归删除成功。
    /// 不进入链接 / 联接点（reparse point），避免顺链改到目标以外的目录。
    /// </summary>
    private static void ClearReadOnlyAttributes(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                var dirAttributes = File.GetAttributes(dir);
                if ((dirAttributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((dirAttributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(dir, dirAttributes & ~FileAttributes.ReadOnly);

                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        var fileAttributes = File.GetAttributes(file);
                        if ((fileAttributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((fileAttributes & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(file, fileAttributes & ~FileAttributes.ReadOnly);
                    }
                    catch
                    {
                        /* 单个文件失败不阻断整体清理；后面 Directory.Delete 会给出最终错误 */
                    }
                }

                foreach (var subDir in Directory.EnumerateDirectories(dir))
                {
                    try
                    {
                        var subAttributes = File.GetAttributes(subDir);
                        if ((subAttributes & FileAttributes.ReparsePoint) != 0) continue;
                        pending.Push(subDir);
                    }
                    catch
                    {
                        /* 单个子目录失败不阻断整体清理 */
                    }
                }
            }
            catch
            {
                /* 单个目录失败不阻断整体清理 */
            }
        }
    }
}
