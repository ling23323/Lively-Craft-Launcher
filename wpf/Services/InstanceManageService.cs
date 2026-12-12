using System.IO;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 版本维护操作：重命名（含版本目录迁移与回滚）。
/// 只处理版本自身的目录；自定义目录（不在 &lt;gameDir&gt;/versions 下）只改显示名，不动用户目录。
/// </summary>
public static class InstanceManageService
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>校验新的版本名；返回空串表示可用。</summary>
    public static string ValidateName(Store store, Instance instance, string? newName)
    {
        var text = (newName ?? "").Trim();
        if (text.Length == 0) return "请输入版本名称。";
        if (text.Length > 64) return "版本名称过长（最多 64 个字符）。";
        if (text.IndexOfAny(InvalidNameChars) >= 0) return "版本名称包含非法字符（\\ / : * ? \" < > |）。";
        if (text is "." or "..") return "版本名称不能是 . 或 ..。";
        if (text.EndsWith('.') || text.EndsWith(' ')) return "版本名称不能以点或空格结尾。";
        if (store.Instances.Any(other =>
                other.Id != instance.Id
                && string.Equals(other.Name, text, StringComparison.OrdinalIgnoreCase)))
        {
            return "已存在同名版本，请换一个名称。";
        }
        return "";
    }

    /// <summary>重命名版本；受管目录会被移动，失败时不做任何修改。</summary>
    public static (bool Ok, string Message) Rename(Store store, Instance instance, string? newName)
    {
        var error = ValidateName(store, instance, newName);
        if (error.Length > 0) return (false, error);

        var newText = (newName ?? "").Trim();
        if (string.Equals(instance.Name, newText, StringComparison.Ordinal))
        {
            return (true, "版本名称没有变化。");
        }

        var gameDir = Paths.GameDir(store.Settings.GameDir);
        var versionsRoot = Path.GetFullPath(Path.Combine(gameDir, "versions"));
        var oldFolderName = Paths.SafeFolderName(instance.Name);
        var managed = string.IsNullOrWhiteSpace(instance.Path)
                      || IsManagedPath(instance.Path, versionsRoot, oldFolderName, out _);
        var oldDir = string.IsNullOrWhiteSpace(instance.Path)
            ? Path.Combine(versionsRoot, oldFolderName)
            : Path.GetFullPath(instance.Path);
        var targetDir = Path.Combine(versionsRoot, Paths.SafeFolderName(newText));

        if (managed && !string.Equals(Path.GetFullPath(oldDir), Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(targetDir)) return (false, "目标名称对应的版本目录已经存在，请换一个名称或先删除旧目录。");
                if (Directory.Exists(oldDir))
                {
                    Directory.Move(oldDir, targetDir);
                }
                instance.Path = targetDir;
            }
            catch (Exception ex)
            {
                return (false, "移动版本目录失败：" + ex.Message);
            }
        }

        var previousName = instance.Name;
        var previousPath = instance.Path;
        instance.Name = newText;
        var saveError = store.SaveWithError();
        if (saveError.Length > 0)
        {
            // 保存失败时恢复目录与名称，保持配置与磁盘一致。
            // 注意 Store.Save 自身不抛异常，必须用 SaveWithError 才能拿到失败原因。
            instance.Name = previousName;
            instance.Path = previousPath;
            if (managed && Directory.Exists(targetDir) && !Directory.Exists(oldDir))
            {
                try
                {
                    Directory.Move(targetDir, oldDir);
                }
                catch
                {
                    /* 目录回滚失败时保留现状，日志由 Store 记录 */
                }
            }
            return (false, "保存配置失败：" + saveError);
        }

        AppServices.Log($"版本已重命名：「{previousName}」→「{newText}」{(managed ? $"（目录已迁移到 {targetDir}）" : "（自定义目录保持不变）")}");
        return (true, managed
            ? $"版本已重命名为「{newText}」，版本目录已同步迁移。"
            : $"版本已重命名为「{newText}」（自定义目录保持不变）。");
    }

    private static bool IsManagedPath(string path, string versionsRoot, string expectedFolderName, out string fullPath)
    {
        fullPath = "";
        try
        {
            fullPath = Path.GetFullPath(path);
            var prefix = versionsRoot.EndsWith(Path.DirectorySeparatorChar)
                ? versionsRoot
                : versionsRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            return string.Equals(Path.GetFileName(fullPath), expectedFolderName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
