using System.IO;
using System.Text;

namespace LivelyCraft.Services;

/// <summary>
/// 世界数据包 / 版本数据包池里的一个顶层项：一个 .zip 文件，或一个解压后的文件夹。
/// 字段均为只读快照，由 <see cref="WorldDatapackService"/> 扫描得到。
/// </summary>
public sealed class WorldDatapackItem
{
    /// <summary>文件或文件夹名（.zip 项含后缀）。</summary>
    public string Name { get; init; } = "";

    /// <summary>完整路径。</summary>
    public string Path { get; init; } = "";

    public bool IsDirectory { get; init; }

    /// <summary>大小（字节）；文件夹为递归统计的文件总大小。</summary>
    public long Bytes { get; init; }

    /// <summary><see cref="Bytes"/> 的别名，便于按「大小」语义读取。</summary>
    public long Size => Bytes;

    public DateTime Modified { get; init; }

    public string SizeText => WorldDatapackService.FormatSize(Bytes);

    public string ModifiedText => Modified == default ? "" : Modified.ToString("yyyy-MM-dd HH:mm");

    /// <summary>类型文案：zip / 文件夹。</summary>
    public string KindText => IsDirectory ? "文件夹" : "zip";

    /// <summary>列表图标字符：zip 用 ▣，文件夹用 ▤。</summary>
    public string Glyph => IsDirectory ? "▤" : "▣";

    /// <summary>是否是 .zip 文件（只有 .zip 才能按 SHA1 检查更新）。</summary>
    public bool IsZip => !IsDirectory && Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 一次导入（本地 zip 或版本数据包池）的结果汇总；计数按「数据包项」统计，
/// 文件夹内部被占用 / 无法读取的文件另计入 <see cref="SkippedFiles"/>。
/// </summary>
public sealed class DatapackImportResult
{
    /// <summary>成功导入的数据包项数量。</summary>
    public int Imported { get; init; }

    /// <summary>因已存在 / 内容相同 / 已在目标目录而跳过的数据包项数量。</summary>
    public int Skipped { get; init; }

    /// <summary>导入失败的数据包项数量。</summary>
    public int Failed { get; init; }

    /// <summary>复制文件夹时内部被占用 / 无法读取而跳过的文件或子文件夹数量。</summary>
    public int SkippedFiles { get; init; }

    public List<string> ImportedNames { get; init; } = new();

    public List<string> SkippedNames { get; init; } = new();

    /// <summary>失败原因、或文件夹导入时跳过文件的摘要（最多保留少量条目）。</summary>
    public List<string> Errors { get; init; } = new();

    public bool HasProblems => Skipped > 0 || Failed > 0 || SkippedFiles > 0;
}

/// <summary>
/// 按存档管理 Minecraft 数据包（&lt;存档&gt;/datapacks）的纯逻辑服务：
/// 扫描世界 / 版本数据包池、安全路径与唯一名称、从池或本地 zip 导入、删除、更新目标校验。
/// 不依赖 <see cref="AppServices"/> 初始化，便于在自检程序里用临时目录直接测试；
/// 所有写操作只落在传入的 datapack 目录内，不写 options.txt，不删除版本数据包池里的文件。
/// </summary>
public static class WorldDatapackService
{
    private const int MaxUniqueAttempts = 9999;
    private const int MaxDetailErrors = 10;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "CONIN$", "CONOUT$",
    };

    /* ---------------- 路径 / 格式化 ---------------- */

    /// <summary>与「资源包 / 备份」列表一致的大小文案。</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024.0 / 1024.0:0.00} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{Math.Max(0, bytes)} B",
    };

    /// <summary>世界目录或版本目录下的 datapacks 目录；路径无效时返回空串。</summary>
    public static string DatapacksDir(string? rootDir)
    {
        var root = SafeFullPath(rootDir);
        return root.Length == 0 ? "" : Path.Combine(root, "datapacks");
    }

    /// <summary>是否是 Windows 保留设备名（比较第一个点之前的部分，忽略大小写与尾部空格）。</summary>
    public static bool IsReservedName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var stem = name.Split('.')[0].TrimEnd(' ');
        return ReservedNames.Contains(stem);
    }

    /// <summary>
    /// 把一个「数据包名称」安全地解析到 datapacks 目录内，非法时返回 null。
    /// 拒绝：空名、. / ..、路径分隔符、非法文件名字符、Windows 保留设备名、以点或空格结尾、
    /// 以及任何解析后不在 datapacks 目录内（或正好等于目录本身）的路径。
    /// </summary>
    public static string? SafeTargetPath(string? datapacksDir, string? name)
    {
        var root = SafeFullPath(datapacksDir);
        if (root.Length == 0) return null;
        var raw = name ?? "";
        if (raw.Length == 0 || raw is "." or "..") return null;
        if (raw.Contains('/') || raw.Contains('\\') || raw.Contains('\0')) return null;
        if (raw.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        if (raw.EndsWith('.') || raw.EndsWith(' ')) return null;
        if (IsReservedName(raw)) return null;
        if (!string.Equals(Path.GetFileName(raw), raw, StringComparison.Ordinal)) return null;

        // CombineInside 会拒绝 ../ 越界；这里再校验一遍「必须严格位于 datapacks 内」。
        var combined = Paths.CombineInside(root, raw);
        if (combined is null || !IsStrictlyInside(combined, root)) return null;
        return combined;
    }

    /// <summary>path 是否严格位于 datapacks 目录内（不允许等于目录本身）。</summary>
    public static bool IsInsideDatapacks(string? datapacksDir, string? path)
    {
        var root = SafeFullPath(datapacksDir);
        var full = SafeFullPath(path);
        return root.Length > 0 && full.Length > 0 && IsStrictlyInside(full, root);
    }

    /// <summary>path 是否是 datapacks 目录的直接子项（顶层 .zip 或顶层文件夹）。</summary>
    public static bool IsTopLevelDatapackEntry(string? datapacksDir, string? path)
    {
        var root = SafeFullPath(datapacksDir);
        var full = SafeFullPath(path);
        if (root.Length == 0 || full.Length == 0) return false;
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return false;
        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent)) return false;
        return string.Equals(TrimSeparators(parent), TrimSeparators(root), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把不可信的来源文件名收敛成可安全用作 datapacks 子项的名称（不保证唯一，也不强制 .zip 后缀）。</summary>
    public static string SanitizeDatapackName(string? fileName, string fallback = "datapack.zip")
    {
        if (string.IsNullOrWhiteSpace(fallback)) fallback = "datapack.zip";
        var raw = Path.GetFileName((fileName ?? "").Trim());
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch < 32 || Array.IndexOf(invalid, ch) >= 0) builder.Append('_');
            else builder.Append(ch);
        }
        var name = builder.ToString().Trim().TrimEnd('.');
        if (name.Length == 0 || name is "." or "..") name = fallback;
        if (IsReservedName(name)) name = "_" + name;
        return name;
    }

    /// <summary>
    /// 计算更新后的安全文件名：优先使用下载文件名，经 <see cref="SanitizeDatapackName"/> 把非法字符替换为下划线并
    /// 要求 .zip 后缀；为空、带路径分隔符、或不是 .zip 时回退到旧文件名。
    /// 只负责生成安全名字，是否与现有文件冲突由 <see cref="ResolveUpdateTarget"/> 判断。
    /// </summary>
    public static string SafeUpdateFileName(string? requested, string? oldName)
    {
        var old = SanitizeDatapackName(oldName, "datapack.zip");
        if (!old.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) old += ".zip";

        var raw = (requested ?? "").Trim();
        if (raw.Length == 0) return old;
        if (raw.Contains('/') || raw.Contains('\\') || raw.Contains('\0')) return old;
        if (!string.Equals(Path.GetFileName(raw), raw, StringComparison.Ordinal)) return old;

        var sanitized = SanitizeDatapackName(raw, old);
        return sanitized.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? sanitized : old;
    }

    /* ---------------- 扫描 ---------------- */

    /// <summary>
    /// 扫描 datapacks 目录顶层的 .zip 文件与文件夹（名称 / 大小 / 修改时间），忽略其它文件与 .lcl-* 临时项。
    /// 目录不存在时返回空列表且 DirExists=false；读取异常不抛出，返回已读到的部分与 Error。
    /// </summary>
    public static (List<WorldDatapackItem> Items, bool DirExists, string Error) ScanDatapacks(string? datapacksDir)
    {
        var items = new List<WorldDatapackItem>();
        var root = SafeFullPath(datapacksDir);
        if (root.Length == 0) return (items, false, "");
        try
        {
            if (!Directory.Exists(root)) return (items, false, "");

            foreach (var file in Directory.EnumerateFiles(root))
            {
                if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists || info.Name.StartsWith(".lcl-", StringComparison.OrdinalIgnoreCase)) continue;
                    items.Add(new WorldDatapackItem
                    {
                        Name = info.Name,
                        Path = info.FullName,
                        IsDirectory = false,
                        Bytes = info.Length,
                        Modified = info.LastWriteTime,
                    });
                }
                catch
                {
                    /* 单个文件被占用 / 无权限：跳过，不影响其它项 */
                }
            }

            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                try
                {
                    var info = new DirectoryInfo(folder);
                    if (!info.Exists || info.Name.StartsWith(".lcl-", StringComparison.OrdinalIgnoreCase)) continue;
                    items.Add(new WorldDatapackItem
                    {
                        Name = info.Name,
                        Path = info.FullName,
                        IsDirectory = true,
                        Bytes = FolderBytes(info),
                        Modified = info.LastWriteTime,
                    });
                }
                catch
                {
                    /* 单个文件夹不可读：跳过 */
                }
            }
        }
        catch (Exception ex)
        {
            return (items, true, ex.Message);
        }

        items.Sort((left, right) =>
        {
            var byName = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.Compare(left.Name, right.Name, StringComparison.Ordinal);
        });
        return (items, true, "");
    }

    /// <summary>
    /// 扫描版本数据包池（&lt;instanceDir&gt;/datapacks）中尚未出现在世界里的项：
    /// 按名称（忽略大小写）排除世界 datapacks 里已有的 .zip / 文件夹；世界目录不存在时不排除任何项。
    /// </summary>
    public static (List<WorldDatapackItem> Items, bool DirExists, string Error) ScanPoolDatapacks(
        string? worldDatapacksDir, string? instanceDatapacksDir)
    {
        var (pool, dirExists, error) = ScanDatapacks(instanceDatapacksDir);
        if (!dirExists) return (new List<WorldDatapackItem>(), false, error);

        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var worldRoot = SafeFullPath(worldDatapacksDir);
        if (worldRoot.Length > 0)
        {
            try
            {
                if (Directory.Exists(worldRoot))
                {
                    foreach (var folder in Directory.EnumerateDirectories(worldRoot))
                    {
                        present.Add(Path.GetFileName(folder));
                    }
                    foreach (var file in Directory.EnumerateFiles(worldRoot))
                    {
                        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) present.Add(Path.GetFileName(file));
                    }
                }
            }
            catch
            {
                /* 世界目录读不了时不排除任何项；导入时遇到同名目标会跳过，不会覆盖 */
            }
        }

        var items = pool.Where(item => !present.Contains(item.Name)).ToList();
        return (items, true, error);
    }

    /* ---------------- 唯一名称 ---------------- */

    /// <summary>
    /// 在 datapacks 目录里为 desiredName 生成不冲突的名称：已存在时在扩展名前（.zip）
    /// 或名称末尾（文件夹）追加「 (2)」「 (3)」…；同时避开同名文件与同名文件夹。
    /// </summary>
    public static string UniqueTargetName(string? datapacksDir, string? desiredName)
    {
        var root = SafeFullPath(datapacksDir);
        if (root.Length == 0) throw new ArgumentException("数据包目录路径无效。", nameof(datapacksDir));
        if (SafeTargetPath(root, desiredName) is null) throw new ArgumentException("数据包名称无效。", nameof(desiredName));
        var name = desiredName!;
        if (!EntryExists(root, name)) return name;

        var extension = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? name[^4..] : "";
        var stem = extension.Length > 0 ? name[..^4] : name;
        for (var index = 2; index <= MaxUniqueAttempts; index++)
        {
            var candidate = $"{stem} ({index}){extension}";
            if (!EntryExists(root, candidate)) return candidate;
        }
        throw new IOException("无法生成唯一名称：同名数据包过多。");
    }

    /// <summary>为 desiredName 生成不冲突的完整目标路径（严格位于 datapacks 内）。</summary>
    public static string ResolveUniqueTargetPath(string? datapacksDir, string? desiredName)
    {
        var root = SafeFullPath(datapacksDir);
        var unique = UniqueTargetName(root, desiredName);
        return SafeTargetPath(root, unique) ?? throw new IOException("无法生成安全的目标路径。");
    }

    /* ---------------- 导入 ---------------- */

    /// <summary>
    /// 从版本数据包池导入若干项到世界 datapacks：复制 .zip 或递归复制文件夹；只复制、不删除池文件；
    /// 世界已有同名项时跳过（不覆盖）；文件夹内部被占用 / 无法读取的文件跳过并计入 SkippedFiles。
    /// 目标名沿用池中名称，不会偷偷改名；如确有需要请调用方先用 <see cref="UniqueTargetName"/> 处理。
    /// </summary>
    public static DatapackImportResult ImportPoolItems(
        string? worldDatapacksDir,
        string? instanceDatapacksDir,
        IEnumerable<WorldDatapackItem>? items,
        CancellationToken ct = default)
    {
        var worldRoot = SafeFullPath(worldDatapacksDir);
        var poolRoot = SafeFullPath(instanceDatapacksDir);
        var list = (items ?? Array.Empty<WorldDatapackItem>()).Where(item => item is not null).ToList();
        if (worldRoot.Length == 0) return FailedAll(list.Count, "世界数据包目录路径无效。");
        if (poolRoot.Length == 0) return FailedAll(list.Count, "版本数据包池目录路径无效。");
        if (!TryEnsureDirectory(worldRoot, out var dirError)) return FailedAll(list.Count, dirError);

        var imported = 0;
        var skipped = 0;
        var failed = 0;
        var skippedFiles = 0;
        var importedNames = new List<string>();
        var skippedNames = new List<string>();
        var errors = new List<string>();

        foreach (var item in list)
        {
            ct.ThrowIfCancellationRequested();
            var source = SafeFullPath(item.Path);
            var display = source.Length > 0 ? Path.GetFileName(source) : item.Name;
            if (display.Length == 0) display = "未命名项";

            if (source.Length == 0 || !IsTopLevelDatapackEntry(poolRoot, source))
            {
                failed++;
                errors.Add($"{display} 不在版本数据包池目录中，已跳过");
                continue;
            }

            var sourceIsDirectory = Directory.Exists(source);
            var sourceIsFile = File.Exists(source);
            if (!sourceIsDirectory && !sourceIsFile)
            {
                failed++;
                errors.Add($"{display} 已经不存在");
                continue;
            }
            if (sourceIsFile && !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                failed++;
                errors.Add($"{display} 不是 .zip 数据包");
                continue;
            }

            var name = Path.GetFileName(source);
            var target = SafeTargetPath(worldRoot, name);
            if (target is null)
            {
                failed++;
                errors.Add($"{display} 的文件名无效");
                continue;
            }
            if (EntryExists(worldRoot, name))
            {
                // 世界已有同名项：不覆盖，计入跳过（调用方通常已用 ScanPoolDatapacks 过滤）。
                skipped++;
                skippedNames.Add(name);
                continue;
            }

            if (sourceIsFile)
            {
                try
                {
                    CopyFileAtomic(source, target);
                    imported++;
                    importedNames.Add(name);
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{display}：{ex.Message}");
                }
                continue;
            }

            // 文件夹：先复制到 datapacks 下的临时目录，完整成功后再改名，避免留下半成品文件夹。
            var (ok, folderSkipped, detail) = CopyDirectoryAtomic(source, target, worldRoot, ct);
            if (!ok)
            {
                failed++;
                errors.Add($"{display}：{detail}");
                continue;
            }
            imported++;
            importedNames.Add(name);
            skippedFiles += folderSkipped;
            if (detail.Length > 0) errors.Add($"{display}：{detail}");
        }

        return new DatapackImportResult
        {
            Imported = imported,
            Skipped = skipped,
            Failed = failed,
            SkippedFiles = skippedFiles,
            ImportedNames = importedNames,
            SkippedNames = skippedNames,
            Errors = errors,
        };
    }

    /// <summary>
    /// 导入本地 .zip 数据包到世界 datapacks：
    /// · 只接受存在的 .zip 文件；文件名经 <see cref="SanitizeDatapackName"/> 清洗，目标路径经 <see cref="SafeTargetPath"/> 校验；
    /// · 源文件已在世界 datapacks 里 → 跳过；目标同名且内容完全相同（长度 + SHA1）→ 跳过（不重复导入）；
    /// · 目标同名但内容不同，或同名文件夹占位 → 用 <see cref="UniqueTargetName"/> 加「 (2)」等序号，绝不覆盖已有项；
    /// · 先写临时文件再改名，失败时不会留下半截目标；源文件只读不删。
    /// </summary>
    public static DatapackImportResult ImportLocalZips(
        string? worldDatapacksDir,
        IEnumerable<string>? zipPaths,
        CancellationToken ct = default)
    {
        var root = SafeFullPath(worldDatapacksDir);
        var sources = (zipPaths ?? Array.Empty<string>()).Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
        if (root.Length == 0) return FailedAll(sources.Count, "世界数据包目录路径无效。");
        if (!TryEnsureDirectory(root, out var dirError)) return FailedAll(sources.Count, dirError);

        var imported = 0;
        var skipped = 0;
        var failed = 0;
        var importedNames = new List<string>();
        var skippedNames = new List<string>();
        var errors = new List<string>();

        foreach (var raw in sources)
        {
            ct.ThrowIfCancellationRequested();
            var source = SafeFullPath(raw);
            var display = source.Length > 0 ? Path.GetFileName(source) : raw.Trim();
            if (display.Length == 0) display = "未命名文件";
            if (source.Length == 0 || !File.Exists(source) || !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                failed++;
                errors.Add($"{display} 不是有效的 .zip 文件");
                continue;
            }
            if (IsInsideOrEqual(source, root))
            {
                // 已经在这个世界的 datapacks 里：不重复复制一份。
                skipped++;
                skippedNames.Add(display);
                continue;
            }

            var desired = SanitizeDatapackName(Path.GetFileName(source), "datapack.zip");
            if (!desired.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) desired += ".zip";
            var firstTarget = SafeTargetPath(root, desired);
            if (firstTarget is null)
            {
                failed++;
                errors.Add($"{display} 的文件名无效");
                continue;
            }

            string target;
            if (File.Exists(firstTarget))
            {
                if (SameFileContent(source, firstTarget))
                {
                    // 同名同内容：视为已导入，跳过。
                    skipped++;
                    skippedNames.Add(Path.GetFileName(firstTarget));
                    continue;
                }
                try
                {
                    target = ResolveUniqueTargetPath(root, desired);
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{display}：{ex.Message}");
                    continue;
                }
            }
            else if (Directory.Exists(firstTarget))
            {
                try
                {
                    target = ResolveUniqueTargetPath(root, desired);
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{display}：{ex.Message}");
                    continue;
                }
            }
            else
            {
                target = firstTarget;
            }

            try
            {
                CopyFileAtomic(source, target);
                imported++;
                importedNames.Add(Path.GetFileName(target));
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{display}：{ex.Message}");
            }
        }

        return new DatapackImportResult
        {
            Imported = imported,
            Skipped = skipped,
            Failed = failed,
            ImportedNames = importedNames,
            SkippedNames = skippedNames,
            Errors = errors,
        };
    }

    /* ---------------- 删除 / 更新校验 ---------------- */

    /// <summary>
    /// 删除世界 datapacks 里的一个顶层项（.zip 或文件夹）。只允许直接位于 datapacks 目录下的项，
    /// 拒绝目录本身、目录外路径与嵌套路径；不存在或删除失败时返回 false 并给出原因。
    /// </summary>
    public static bool DeleteDatapack(string? datapacksDir, string? itemPath, out string error)
    {
        error = "";
        var root = SafeFullPath(datapacksDir);
        var full = SafeFullPath(itemPath);
        if (root.Length == 0)
        {
            error = "数据包目录路径无效。";
            return false;
        }
        if (full.Length == 0 || !IsTopLevelDatapackEntry(root, full))
        {
            error = "只能删除世界数据包目录顶层的 .zip 或文件夹，已拒绝操作。";
            return false;
        }

        try
        {
            if (Directory.Exists(full))
            {
                Directory.Delete(full, recursive: true);
                return true;
            }
            if (File.Exists(full))
            {
                File.Delete(full);
                return true;
            }
            error = "条目已经不存在，可能已被移动或删除。";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 校验一次数据包更新是否可安全落地，并返回实际目标路径 / 文件名（失败时 Ok=false 且 Error 可直接展示）：
    /// · 旧文件必须是世界 datapacks 顶层的 .zip 文件且仍然存在；
    /// · 新文件名（为空表示沿用旧名）必须安全：无路径分隔符、无非法字符、非保留名、不以点 / 空格结尾、以 .zip 结尾；
    /// · 新文件名与旧名不同时：目标不能被同名文件夹占用；若已有同名文件，只有内容与 expectedSha1 一致（上次已下载完成）
    ///   才放行，否则视为冲突，避免覆盖世界里的其它数据包。
    /// </summary>
    public static (bool Ok, string TargetPath, string TargetName, string Error) ResolveUpdateTarget(
        string? worldDatapacksDir,
        string? oldFilePath,
        string? newFileName,
        string? expectedSha1 = null)
    {
        var root = SafeFullPath(worldDatapacksDir);
        if (root.Length == 0) return FailUpdate("数据包目录路径无效。");
        var oldFull = SafeFullPath(oldFilePath);
        if (oldFull.Length == 0 || !IsTopLevelDatapackEntry(root, oldFull))
            return FailUpdate("旧数据包不在世界数据包目录中，已拒绝更新。");
        var oldName = Path.GetFileName(oldFull);
        if (!oldName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || Directory.Exists(oldFull))
            return FailUpdate("旧数据包不是 .zip 文件，无法更新。");
        if (!File.Exists(oldFull)) return FailUpdate("旧数据包已经不存在，请刷新后重试。");

        var requested = (newFileName ?? "").Trim();
        string targetName;
        if (requested.Length == 0)
        {
            targetName = oldName;
        }
        else
        {
            if (requested.Contains('/') || requested.Contains('\\') || requested.Contains('\0'))
                return FailUpdate("新文件名不能包含路径分隔符。");
            if (requested is "." or ".." || !string.Equals(Path.GetFileName(requested), requested, StringComparison.Ordinal))
                return FailUpdate("新文件名无效。");
            if (requested.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || requested.EndsWith('.') || requested.EndsWith(' '))
                return FailUpdate("新文件名包含非法字符，或以点 / 空格结尾。");
            if (IsReservedName(requested))
                return FailUpdate($"「{requested}」是 Windows 保留名称，不能用作数据包文件名。");
            if (!requested.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return FailUpdate("新文件名必须以 .zip 结尾。");
            targetName = requested;
        }

        var sameTarget = string.Equals(targetName, oldName, StringComparison.OrdinalIgnoreCase);
        string targetPath;
        if (sameTarget)
        {
            // 同名（含仅大小写不同）直接替换旧文件：沿用已校验过的旧路径，避免大小写差异带来误判。
            targetPath = oldFull;
        }
        else
        {
            targetPath = SafeTargetPath(root, targetName) ?? "";
            if (targetPath.Length == 0) return FailUpdate("新文件名无效，已取消更新。");
            if (Directory.Exists(targetPath))
                return FailUpdate($"新文件名「{targetName}」已被世界数据包目录里的同名文件夹占用，请先重命名或删除它后再更新。");
            if (File.Exists(targetPath) && !FileMatchesSha1(targetPath, expectedSha1))
                return FailUpdate($"新文件名「{targetName}」已被世界数据包目录里的其它文件占用，请先重命名或删除它后再更新。");
        }

        return (true, targetPath, targetName, "");
    }

    /// <summary>两个文件是否内容相同（先比长度，再比 SHA1）；任一读取失败都按「不相同」处理。</summary>
    public static bool SameFileContent(string? pathA, string? pathB)
    {
        var a = SafeFullPath(pathA);
        var b = SafeFullPath(pathB);
        if (a.Length == 0 || b.Length == 0) return false;
        try
        {
            if (!File.Exists(a) || !File.Exists(b)) return false;
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            var hashA = Downloader.Sha1OfFile(a);
            var hashB = Downloader.Sha1OfFile(b);
            return !string.IsNullOrEmpty(hashA) && string.Equals(hashA, hashB, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /* ---------------- 内部工具 ---------------- */

    private static (bool Ok, string TargetPath, string TargetName, string Error) FailUpdate(string error)
        => (false, "", "", error);

    private static DatapackImportResult FailedAll(int count, string error)
        => new() { Failed = count, Errors = new List<string> { error } };

    private static bool FileMatchesSha1(string path, string? sha1)
    {
        if (string.IsNullOrWhiteSpace(sha1)) return false;
        try
        {
            var actual = Downloader.Sha1OfFile(path);
            return !string.IsNullOrEmpty(actual) && string.Equals(actual, sha1.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool EntryExists(string root, string name)
    {
        var candidate = Path.Combine(root, name);
        return File.Exists(candidate) || Directory.Exists(candidate);
    }

    private static bool TryEnsureDirectory(string root, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(root);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>单文件导入：先复制到同目录下的临时文件名，成功后再改名；目标已存在时不覆盖。</summary>
    private static void CopyFileAtomic(string source, string target)
    {
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".lcltmp";
        try
        {
            File.Copy(source, temp, overwrite: false);
            File.Move(temp, target, overwrite: false);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理失败不掩盖原错误 */ }
        }
    }

    /// <summary>
    /// 复制文件夹到世界 datapacks：先复制到 datapacks 下的 .lcl-import-* 临时目录，全部完成后再改名为目标名；
    /// 单文件 / 子目录被占用或不可读时跳过并计数，源目录根本读不了或改名失败则整体失败并清理临时目录。
    /// 跳过重解析点（符号链接 / 联接），避免把目录外的内容带进来。
    /// </summary>
    private static (bool Ok, int Skipped, string Error) CopyDirectoryAtomic(
        string sourceDir, string targetDir, string worldRoot, CancellationToken ct)
    {
        var temp = Path.Combine(worldRoot, ".lcl-import-" + Guid.NewGuid().ToString("N"));
        var skipped = 0;
        var details = new List<string>();
        try
        {
            Directory.CreateDirectory(temp);
            var queue = new Queue<(string Src, string Dst)>();
            queue.Enqueue((sourceDir, temp));
            var rootLevel = true;
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (src, dst) = queue.Dequeue();
                var isRoot = rootLevel;
                rootLevel = false;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(src))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var attributes = File.GetAttributes(file);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                skipped++;
                                continue;
                            }
                            var dest = Path.Combine(dst, Path.GetFileName(file));
                            if (!IsStrictlyInside(dest, temp) || !IsStrictlyInside(dest, worldRoot))
                            {
                                skipped++;
                                continue;
                            }
                            File.Copy(file, dest, overwrite: false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            skipped++;
                            if (details.Count < MaxDetailErrors) details.Add($"{Path.GetFileName(file)}（{ex.Message}）");
                        }
                    }

                    foreach (var sub in Directory.EnumerateDirectories(src))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var attributes = File.GetAttributes(sub);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                skipped++;
                                continue;
                            }
                            var dest = Path.Combine(dst, Path.GetFileName(sub));
                            if (!IsStrictlyInside(dest, temp) || !IsStrictlyInside(dest, worldRoot))
                            {
                                skipped++;
                                continue;
                            }
                            Directory.CreateDirectory(dest);
                            queue.Enqueue((sub, dest));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            skipped++;
                            if (details.Count < MaxDetailErrors) details.Add($"{Path.GetFileName(sub)}（{ex.Message}）");
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (isRoot) throw new IOException("读取版本数据包文件夹失败：" + ex.Message, ex);
                    skipped++;
                    if (details.Count < MaxDetailErrors) details.Add($"{Path.GetFileName(src)}（{ex.Message}）");
                }
            }

            Directory.Move(temp, targetDir);
            var summary = skipped > 0
                ? $"跳过 {skipped} 个无法读取 / 被占用的文件或文件夹" + (details.Count > 0 ? $"（{details[0]}）" : "")
                : "";
            return (true, skipped, summary);
        }
        catch (OperationCanceledException)
        {
            CleanupDirectory(temp);
            throw;
        }
        catch (Exception ex)
        {
            CleanupDirectory(temp);
            return (false, skipped, ex.Message);
        }
    }

    private static void CleanupDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            /* 清理临时目录失败不掩盖原错误 */
        }
    }

    /// <summary>递归统计文件夹大小：被占用 / 无权限的文件跳过，坏文件不打断整个扫描。</summary>
    private static long FolderBytes(DirectoryInfo info)
    {
        long total = 0;
        try
        {
            foreach (var file in info.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try { total += file.Length; } catch { /* 跳过被占用 / 无权限的文件 */ }
            }
        }
        catch
        {
            /* 目录不可读：返回已经统计到的部分 */
        }
        return total;
    }

    /// <summary>规范化完整路径并去掉结尾分隔符；盘符根目录（C:\）保持原样。无效路径返回空串。</summary>
    private static string SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var full = Path.GetFullPath(path);
            var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0 || (trimmed.Length == 2 && trimmed[1] == ':')) return full;
            return trimmed;
        }
        catch
        {
            return "";
        }
    }

    private static string TrimSeparators(string path)
        => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsStrictlyInside(string full, string root)
    {
        var normalizedFull = TrimSeparators(full);
        var normalizedRoot = TrimSeparators(root);
        if (normalizedRoot.Length == 0 || normalizedFull.Length == 0) return false;
        if (string.Equals(normalizedFull, normalizedRoot, StringComparison.OrdinalIgnoreCase)) return false;
        var prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInsideOrEqual(string path, string root)
    {
        var full = SafeFullPath(path);
        var normalizedRoot = SafeFullPath(root);
        if (full.Length == 0 || normalizedRoot.Length == 0) return false;
        return string.Equals(full, normalizedRoot, StringComparison.OrdinalIgnoreCase) || IsStrictlyInside(full, normalizedRoot);
    }
}
