using System.IO;
using System.IO.Compression;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

public sealed class BackupInfo
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public long Size { get; init; }
    public string SizeText => BackupService.FormatSize(Size);

    /// <summary>是否为「退出游戏后自动备份」生成的文件（列表里会加标记，清理时只动自动备份）。</summary>
    public bool IsAuto => Name.StartsWith(BackupService.AutoPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>是否为「恢复前自动创建的安全备份」生成的文件（文件名带 before-restore- 前缀）。</summary>
    public bool IsSafety => Name.StartsWith(BackupService.BeforeRestorePrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>列表里显示的名称：去掉类型前缀与 .zip 后缀，完整文件名 / 路径在工具提示里。</summary>
    public string DisplayName
    {
        get
        {
            var name = Name;
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.StartsWith(BackupService.AutoPrefix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[BackupService.AutoPrefix.Length..];
            }
            else if (name.StartsWith(BackupService.BeforeRestorePrefix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[BackupService.BeforeRestorePrefix.Length..];
            }
            return name;
        }
    }
}

/// <summary>版本备份：把 mods / config / saves / options.txt 打包成 zip，可恢复。</summary>
public sealed class BackupService
{
    private static readonly string[] SkippedDirs = { "logs", "natives", "crash-reports", "screenshots", "backups", "libraries", "assets", "versions" };

    /// <summary>自动备份文件名前缀：与手动备份区分，清理时只删自动备份。</summary>
    public const string AutoPrefix = "auto-";

    /// <summary>恢复前安全备份的文件名前缀：不参与自动备份清理，列表里单独标记。</summary>
    public const string BeforeRestorePrefix = "before-restore-";

    /// <summary>备份根目录：所有版本的备份 zip 都存放在这里。</summary>
    public static string BackupDirectory => Path.Combine(Paths.Root, "backups");

    /// <summary>把字节数格式化成列表里显示的大小（与旧的 SizeText 输出保持一致）。</summary>
    public static string FormatSize(long bytes)
        => bytes > 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{bytes / 1024.0:0} KB";

    /// <summary>路径是否位于备份根目录内（防止对目录外的文件执行删除等操作）。</summary>
    public static bool IsInsideBackupDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var root = Path.GetFullPath(BackupDirectory);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string InstanceDir(Store store, Instance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Path)) return instance.Path;
        return Path.Combine(Paths.GameDir(store.Settings.GameDir), "versions", Paths.SafeFolderName(instance.Name));
    }

    /// <summary>创建一份备份；<paramref name="prefix"/> 用于生成自动备份（auto-）等带前缀的文件名。</summary>
    public BackupInfo Create(Store store, Instance instance, string prefix = "")
    {
        var source = InstanceDir(store, instance);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("版本目录不存在：" + source);

        var dir = BackupDirectory;
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var baseName = $"{prefix}{Sanitize(instance.Name)}-{stamp}";
        var file = Path.Combine(dir, baseName + ".zip");
        // 同一秒内连续备份时不再删除已有文件（旧实现会丢掉刚生成的那份），改为自动加序号。
        for (var index = 2; File.Exists(file); index++)
        {
            file = Path.Combine(dir, $"{baseName}-{index}.zip");
        }

        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, path);
                var top = relative.Split(Path.DirectorySeparatorChar)[0];
                if (SkippedDirs.Contains(top, StringComparer.OrdinalIgnoreCase)) continue;
                try
                {
                    zip.CreateEntryFromFile(path, relative, CompressionLevel.Fastest);
                }
                catch
                {
                    /* 单个文件被占用时跳过 */
                }
            }
        }

        var info = new FileInfo(file);
        return new BackupInfo { Path = file, Name = Path.GetFileName(file), CreatedAt = info.LastWriteTime, Size = info.Length };
    }

    /// <summary>
    /// 创建「恢复前安全备份」：在真正恢复前先给当前版本目录留一份带 before-restore- 前缀的备份。
    /// 创建失败会抛出异常，调用方应中止恢复（避免没有回退点就覆盖文件）。
    /// </summary>
    public BackupInfo CreateBeforeRestore(Store store, Instance instance)
        => Create(store, instance, BeforeRestorePrefix);

    /// <summary>
    /// 退出游戏后自动备份：打包版本目录，只保留最近 <paramref name="keep"/> 份自动备份。
    /// 任何失败都只写日志，不影响游戏退出流程。
    /// </summary>
    public BackupInfo? CreateAuto(Store store, Instance instance, int keep)
    {
        try
        {
            var info = Create(store, instance, AutoPrefix);
            PruneAuto(instance.Name, keep);
            return info;
        }
        catch (Exception ex)
        {
            AppServices.Log($"自动备份失败（{instance.Name}）：{ex.Message}");
            return null;
        }
    }

    /// <summary>只清理自动备份，手动创建的备份永不自动删除。</summary>
    private static void PruneAuto(string instanceName, int keep)
    {
        try
        {
            if (keep < 1) keep = 1;
            var dir = BackupDirectory;
            if (!Directory.Exists(dir)) return;
            var stale = Directory.EnumerateFiles(dir, $"{AutoPrefix}{Sanitize(instanceName)}-*.zip")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(keep)
                .ToList();
            foreach (var path in stale)
            {
                try
                {
                    File.Delete(path);
                    AppServices.Log("已清理旧的自动备份：" + Path.GetFileName(path));
                }
                catch (Exception ex)
                {
                    AppServices.Log($"清理自动备份失败（{Path.GetFileName(path)}）：{ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("清理自动备份失败：" + ex.Message);
        }
    }

    public List<BackupInfo> List(Instance instance)
    {
        var dir = BackupDirectory;
        if (!Directory.Exists(dir)) return new List<BackupInfo>();
        var name = Sanitize(instance.Name);
        return Directory.EnumerateFiles(dir, "*.zip")
            .Where(path => IsBackupOf(Path.GetFileName(path), name))
            .Select(path =>
            {
                var info = new FileInfo(path);
                return new BackupInfo { Path = path, Name = info.Name, CreatedAt = info.LastWriteTime, Size = info.Length };
            })
            .OrderByDescending(b => b.CreatedAt)
            .ToList();
    }

    /// <summary>文件名是否属于该版本的备份（手动 `名-时间.zip`、自动 `auto-名-时间.zip` 或恢复前安全 `before-restore-名-时间.zip`）。</summary>
    private static bool IsBackupOf(string fileName, string sanitizedName)
        => fileName.StartsWith($"{sanitizedName}-", StringComparison.OrdinalIgnoreCase)
           || fileName.StartsWith($"{AutoPrefix}{sanitizedName}-", StringComparison.OrdinalIgnoreCase)
           || fileName.StartsWith($"{BeforeRestorePrefix}{sanitizedName}-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 删除一份备份：只允许删除备份根目录内的 .zip 文件，避免误删版本目录或其它位置的资料。
    /// 文件不存在时抛出 <see cref="FileNotFoundException"/>，由调用方决定如何提示。
    /// </summary>
    public void Delete(BackupInfo backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var path = backup.Path;
        if (!IsInsideBackupDirectory(path)
            || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("只能删除备份目录内的 .zip 备份文件：" + path);
        }
        if (!File.Exists(path)) throw new FileNotFoundException("备份文件不存在：" + path, path);
        File.Delete(path);
    }

    public int Restore(Store store, Instance instance, string zipPath)
    {
        var target = InstanceDir(store, instance);
        Directory.CreateDirectory(target);
        var count = 0;
        var skipped = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            // 用 CombineInside 做包含校验：旧写法缺少结尾分隔符，形如 target2/... 的路径也能通过，存在 zip-slip 风险。
            var dest = Paths.CombineInside(target, entry.FullName);
            if (dest is null)
            {
                // 条目含 .. 或解析到版本目录之外：跳过并记录下来。
                skipped++;
                AppServices.Log($"[恢复备份] 跳过不安全条目：{entry.FullName}");
                continue;
            }
            var parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(dest, overwrite: true);
            count++;
        }
        // 所有文件条目都无法安全解析时说明备份内容异常，明确报错而不是静默恢复 0 个文件。
        if (count == 0 && skipped > 0)
        {
            throw new InvalidDataException("备份内容无效：zip 内所有文件路径都无法安全恢复到版本目录。");
        }
        return count;
    }

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "instance" : name;
    }
}
