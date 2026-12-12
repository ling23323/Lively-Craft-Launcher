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
    public string SizeText => Size > 1024 * 1024 ? $"{Size / 1024.0 / 1024.0:0.0} MB" : $"{Size / 1024.0:0} KB";
}

/// <summary>版本备份：把 mods / config / saves / options.txt 打包成 zip，可恢复。</summary>
public sealed class BackupService
{
    private static readonly string[] SkippedDirs = { "logs", "natives", "crash-reports", "screenshots", "backups", "libraries", "assets", "versions" };

    public static string InstanceDir(Store store, Instance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Path)) return instance.Path;
        return Path.Combine(Paths.GameDir(store.Settings.GameDir), "versions", Paths.SafeFolderName(instance.Name));
    }

    public BackupInfo Create(Store store, Instance instance)
    {
        var source = InstanceDir(store, instance);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("版本目录不存在：" + source);

        var dir = Path.Combine(Paths.Root, "backups");
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var baseName = $"{Sanitize(instance.Name)}-{stamp}";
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

    public List<BackupInfo> List(Instance instance)
    {
        var dir = Path.Combine(Paths.Root, "backups");
        if (!Directory.Exists(dir)) return new List<BackupInfo>();
        return Directory.EnumerateFiles(dir, $"{Sanitize(instance.Name)}-*.zip")
            .Select(path =>
            {
                var info = new FileInfo(path);
                return new BackupInfo { Path = path, Name = info.Name, CreatedAt = info.LastWriteTime, Size = info.Length };
            })
            .OrderByDescending(b => b.CreatedAt)
            .ToList();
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
