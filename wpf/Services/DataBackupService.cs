using System.IO;
using System.IO.Compression;
using System.Text;

namespace LivelyCraft.Services;

/// <summary>
/// 启动器数据备份 / 还原：导出 launcher.json 与 auth.json 为 zip；导入时先把 zip 放到数据目录，
/// 下次启动在 AppServices.Initialize 之前应用，避免运行中的 Store 在退出时把导入结果覆盖。
/// </summary>
public static class DataBackupService
{
    public static string PendingZipPath => Path.Combine(Paths.Root, "import-pending.zip");

    /// <summary>导出当前数据；返回导出文件路径。</summary>
    public static string Export(string targetZip)
    {
        var dir = Path.GetDirectoryName(targetZip);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        using var archive = ZipFile.Open(targetZip, ZipArchiveMode.Create);
        AddFile(archive, Paths.DataFile, "launcher.json");
        AddFile(archive, Paths.AuthFile, "auth.json");
        var readme = archive.CreateEntry("README.txt");
        using (var writer = new StreamWriter(readme.Open(), new UTF8Encoding(false)))
        {
            writer.WriteLine("Lively Craft Launcher 数据备份");
            writer.WriteLine($"导出时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            writer.WriteLine("包含 launcher.json（设置 / 实例 / 服务器 / 账户记录）与 auth.json（本机加密的账户令牌）。");
            writer.WriteLine("auth.json 的令牌由 Windows DPAPI 加密，仅同一 Windows 用户可用。");
        }
        return targetZip;
    }

    /// <summary>校验备份文件是否至少包含 launcher.json；返回错误文本，空表示可用。</summary>
    public static string? Validate(string zipPath)
    {
        try
        {
            if (!File.Exists(zipPath)) return "备份文件不存在。";
            using var archive = ZipFile.OpenRead(zipPath);
            return archive.GetEntry("launcher.json") is null ? "备份中没有 launcher.json，无法导入。" : null;
        }
        catch (Exception ex)
        {
            return "备份文件无法读取：" + ex.Message;
        }
    }

    /// <summary>把备份复制为待导入文件；重启后应用。</summary>
    public static string StageImport(string zipPath)
    {
        Directory.CreateDirectory(Paths.Root);
        File.Copy(zipPath, PendingZipPath, overwrite: true);
        return PendingZipPath;
    }

    /// <summary>启动时应用待导入备份；成功返回 true。原数据会先备份到 data/backups/import-时间戳/。</summary>
    public static bool TryApplyPendingImport()
    {
        var pending = PendingZipPath;
        if (!File.Exists(pending)) return false;
        var failedPath = pending + ".failed";
        try
        {
            Directory.CreateDirectory(Paths.Root);
            var backupDir = Path.Combine(Paths.Root, "backups",
                "import-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            using var archive = ZipFile.OpenRead(pending);
            var launcherEntry = archive.GetEntry("launcher.json")
                                ?? throw new InvalidDataException("备份中没有 launcher.json。");

            Directory.CreateDirectory(backupDir);
            if (File.Exists(Paths.DataFile))
            {
                File.Copy(Paths.DataFile, Path.Combine(backupDir, "launcher.json"), overwrite: true);
            }
            var temp = Path.Combine(Paths.Root, "launcher.json.import-tmp");
            try
            {
                launcherEntry.ExtractToFile(temp, overwrite: true);
                File.Move(temp, Paths.DataFile, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* ignore */ }
            }

            var authEntry = archive.GetEntry("auth.json");
            if (authEntry is not null)
            {
                if (File.Exists(Paths.AuthFile))
                {
                    File.Copy(Paths.AuthFile, Path.Combine(backupDir, "auth.json"), overwrite: true);
                }
                var authTemp = Path.Combine(Paths.Root, "auth.json.import-tmp");
                try
                {
                    authEntry.ExtractToFile(authTemp, overwrite: true);
                    File.Move(authTemp, Paths.AuthFile, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(authTemp)) File.Delete(authTemp); } catch { /* ignore */ }
                }
            }

            File.Delete(pending);
            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(pending)) File.Move(pending, failedPath, overwrite: true); } catch { /* ignore */ }
            AppendStartupLog("导入数据失败：" + ex.Message);
            return false;
        }
    }

    private static void AppendStartupLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Paths.LogsDir);
            File.AppendAllText(Path.Combine(Paths.LogsDir, "launcher.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            /* ignore */
        }
    }

    private static void AddFile(ZipArchive archive, string path, string entryName)
    {
        if (!File.Exists(path)) return;
        try
        {
            archive.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
        }
        catch
        {
            /* 单个文件读取失败不影响其余备份 */
        }
    }
}
