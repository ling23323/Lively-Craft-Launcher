using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LivelyCraft.Models;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Services;

/// <summary>
/// 本地资源包启用状态：读写 options.txt 的 resourcePacks JSON 数组（保留其它选项行与已有顺序）。
/// 只处理本版本 resourcepacks 目录里的 "file/名称" 条目，不碰 vanilla 等内置项。
/// </summary>
public static class ResourcePackOptionsService
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 与语言包安装使用同一套规则：优先版本目录里的 options.txt；版本隔离关闭且版本目录就是游戏根目录时，
    /// 游戏实际读取的是游戏根目录的那份，避免写进版本目录后游戏读不到。
    /// </summary>
    public static string ResolveOptionsFile(Store store, Instance instance)
    {
        var instanceDir = PageUi.InstanceDir(store, instance);
        var instanceOptions = Path.Combine(instanceDir, "options.txt");
        if (File.Exists(instanceOptions)) return instanceOptions;

        var gameRoot = Paths.OwnerGameDir(instance.Path, store.Settings.GameDir);
        var gameOptions = Path.Combine(gameRoot, "options.txt");
        var sharesGameRoot = !instance.VersionIsolation || IsSameDirectory(instanceDir, gameRoot);
        // 未开启版本隔离时游戏实际读写游戏根目录 options.txt；即使根目录文件还不存在，
        // 也应该写入 / 创建那一份，而不是写进版本目录导致游戏读不到。
        if (sharesGameRoot) return gameOptions;

        return instanceOptions;
    }

    /// <summary>读取当前启用的本地资源包名称（不带 "file/" 前缀）；options.txt 缺失时返回空集合。</summary>
    public static (HashSet<string> Enabled, string Error) ReadEnabled(string optionsPath)
    {
        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(optionsPath) || !File.Exists(optionsPath)) return (enabled, "");
        try
        {
            var line = File.ReadLines(optionsPath)
                .FirstOrDefault(text => text.StartsWith("resourcePacks:", StringComparison.OrdinalIgnoreCase));
            if (line is null) return (enabled, "");
            var packs = ParsePackList(line["resourcePacks:".Length..].Trim());
            if (packs is null)
            {
                return (enabled, "options.txt 里的 resourcePacks 不是 JSON 数组，已保持原样。");
            }
            foreach (var pack in packs)
            {
                if (pack.StartsWith("file/", StringComparison.OrdinalIgnoreCase))
                {
                    var name = pack["file/".Length..].Trim();
                    if (name.Length > 0) enabled.Add(name);
                }
            }
            return (enabled, "");
        }
        catch (Exception ex)
        {
            return (enabled, ex.Message);
        }
    }

    /// <summary>启用 / 禁用指定资源包；写入用临时文件 + 替换，避免写到一半截断 options.txt。</summary>
    public static (bool Ok, string Error) SetEnabled(string optionsPath, string packName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(optionsPath) || string.IsNullOrWhiteSpace(packName))
        {
            return (false, "资源包路径无效。");
        }
        try
        {
            var lines = File.Exists(optionsPath) ? File.ReadAllLines(optionsPath).ToList() : new List<string>();
            var index = lines.FindIndex(line => line.StartsWith("resourcePacks:", StringComparison.OrdinalIgnoreCase));
            List<string> packs;
            if (index >= 0)
            {
                var parsed = ParsePackList(lines[index]["resourcePacks:".Length..].Trim());
                if (parsed is null)
                {
                    return (false, "options.txt 里的 resourcePacks 不是 JSON 数组，已保持原样。");
                }
                packs = parsed;
            }
            else
            {
                packs = new List<string>();
            }

            var entry = "file/" + packName;
            if (enabled)
            {
                if (!packs.Contains(entry, StringComparer.OrdinalIgnoreCase)) packs.Add(entry);
            }
            else
            {
                packs.RemoveAll(pack => string.Equals(pack, entry, StringComparison.OrdinalIgnoreCase));
            }

            var newLine = "resourcePacks:" + JsonSerializer.Serialize(packs, WriteOptions);
            if (index >= 0) lines[index] = newLine;
            else lines.Add(newLine);

            WriteOptionsAtomically(optionsPath, lines);
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// 资源包更新后同步启用项：仅当 resourcePacks 列表里存在 "file/oldName" 时，按原位置替换成 "file/newName"；
    /// 保留其它条目的顺序与其它选项行。旧包未启用（或 options.txt / resourcePacks 行缺失）时是 no-op 成功，不写盘。
    /// 与 <see cref="SetEnabled"/> 一样用临时文件 + 替换的原子写；旧的 "file/" 前缀与名称大小写不敏感匹配。
    /// </summary>
    public static (bool Ok, string Error) RenameEnabled(string optionsPath, string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(optionsPath)) return (false, "options.txt 路径无效。");
        // 不 Trim 名称：目录里确实可能有以空格开头的资源包；只拒绝空白名称（与 SetEnabled 一样按原样拼接 "file/"）。
        // 允许调用方误传带 "file/" 前缀的名称（options.txt 里的条目格式），这里统一去掉前缀后按裸名称匹配。
        var oldPack = NormalizePackName(oldName);
        var newPack = NormalizePackName(newName);
        if (string.IsNullOrWhiteSpace(oldPack)) return (false, "旧资源包名称无效。");
        if (string.IsNullOrWhiteSpace(newPack)) return (false, "新资源包名称无效。");
        // 名称必须是单一文件名 / 文件夹名：拒绝路径分隔符、非法字符与 "." ".."，避免把 "file/../x" 写进 options.txt。
        if (IsInvalidPackName(oldPack)) return (false, "旧资源包名称无效（不能包含路径分隔符或非法字符）。");
        if (IsInvalidNewPackName(newPack)) return (false, "新资源包名称无效（不能包含路径分隔符或非法字符）。");
        // 没有 options.txt / 没有 resourcePacks 行 / 旧包未启用：都没有需要改的条目，按 no-op 成功处理，不创建文件。
        if (!File.Exists(optionsPath)) return (true, "");

        try
        {
            var lines = File.ReadAllLines(optionsPath).ToList();
            var index = lines.FindIndex(line => line.StartsWith("resourcePacks:", StringComparison.OrdinalIgnoreCase));
            if (index < 0) return (true, "");

            var packs = ParsePackList(lines[index]["resourcePacks:".Length..].Trim());
            if (packs is null)
            {
                return (false, "options.txt 里的 resourcePacks 不是 JSON 数组，已保持原样。");
            }

            var oldEntry = "file/" + oldPack;
            var newEntry = "file/" + newPack;
            if (!packs.Any(pack => string.Equals(pack, oldEntry, StringComparison.OrdinalIgnoreCase)))
            {
                return (true, ""); // 旧包没有启用：no-op
            }
            if (string.Equals(oldEntry, newEntry, StringComparison.Ordinal))
            {
                return (true, ""); // 名称完全一致：没有变化
            }

            // 目标名称已经以另一条 "file/新名" 存在时，只移除旧条目，避免写出重复启用项；
            // 否则在原位置替换，保留它前后的条目顺序。旧名重复出现时只保留第一条。
            var hasNewEntry = packs.Any(pack =>
                !string.Equals(pack, oldEntry, StringComparison.OrdinalIgnoreCase)
                && string.Equals(pack, newEntry, StringComparison.OrdinalIgnoreCase));
            var replaced = false;
            var updated = new List<string>(packs.Count);
            foreach (var pack in packs)
            {
                if (string.Equals(pack, oldEntry, StringComparison.OrdinalIgnoreCase))
                {
                    if (!hasNewEntry && !replaced)
                    {
                        updated.Add(newEntry);
                        replaced = true;
                    }
                    continue;
                }
                updated.Add(pack);
            }

            lines[index] = "resourcePacks:" + JsonSerializer.Serialize(updated, WriteOptions);
            WriteOptionsAtomically(optionsPath, lines);
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>临时文件 + 替换写回 options.txt：避免写到一半截断，失败时清理临时文件。</summary>
    private static void WriteOptionsAtomically(string optionsPath, List<string> lines)
    {
        var directory = Path.GetDirectoryName(optionsPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temp = optionsPath + ".tmp";
        try
        {
            File.WriteAllLines(temp, lines, new UTF8Encoding(false));
            File.Move(temp, optionsPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略临时文件清理失败 */ }
        }
    }

    /// <summary>旧名称校验：拒绝路径分隔符 / 非法字符 / "." ".."（允许以空格开头等已存在于磁盘上的名称）。</summary>
    private static bool IsInvalidPackName(string name)
        => name is "." or ".."
           || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
           || name.Contains('/') || name.Contains('\\');

    /// <summary>新名称校验：额外拒绝 Windows 会静默去掉的结尾点 / 空格，避免写进去的名字和磁盘上的不一致。</summary>
    private static bool IsInvalidNewPackName(string name)
        => IsInvalidPackName(name) || name.EndsWith('.') || name.EndsWith(' ');

    /// <summary>去掉可能误传的 "file/" 前缀（大小写不敏感）；资源的真实名称本身不含路径分隔符。</summary>
    private static string NormalizePackName(string? name)
    {
        var text = name ?? "";
        return text.StartsWith("file/", StringComparison.OrdinalIgnoreCase) ? text["file/".Length..] : text;
    }

    private static List<string>? ParsePackList(string raw)
    {
        if (raw.Length == 0) return new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var result = new List<string>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) result.Add(item.GetString() ?? "");
            }
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsSameDirectory(string left, string right)
    {
        try
        {
            var a = Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var b = Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
