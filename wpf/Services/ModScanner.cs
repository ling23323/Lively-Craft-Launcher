using System.IO;
using System.IO.Compression;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>模组检测出的一个问题。</summary>
public sealed class ModIssue
{
    /// <summary>error = 会导致模组加载失败；warn = 建议处理。</summary>
    public string Severity { get; init; } = "warn";

    public string Title { get; init; } = "";

    public string Detail { get; init; } = "";

    /// <summary>徽标文案。</summary>
    public string SeverityLabel => Severity == "error" ? "错误" : "警告";
}

/// <summary>
/// 模组冲突与前置检测：读取版本 mods/ 里启用中 .jar 的 fabric.mod.json、quilt.mod.json，
/// 或 Forge / NeoForge 的 META-INF/mods.toml，找出重复模组、缺失前置与打不开的损坏文件。
/// 没有模组元数据的普通 jar 直接跳过。
/// </summary>
public static class ModScanner
{
    /// <summary>由加载器 / 平台自身提供的依赖，不算「缺失前置」。</summary>
    private static readonly HashSet<string> PlatformDependencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "fabricloader", "java", "fabric", "quilt_loader", "quiltloader",
        // Forge / NeoForge 与它们的语言加载器由加载器自身提供。
        "forge", "neoforge", "fml", "javafml", "lowcodefml",
    };

    private sealed class ModMeta
    {
        public string FilePath { get; init; } = "";
        public string FileName => Path.GetFileName(FilePath);
        public string Id { get; init; } = "";

        /// <summary>展示名称（Forge / NeoForge 的 displayName；其他元数据没有时为空）。</summary>
        public string Name { get; init; } = "";

        public string Version { get; init; } = "";
        public List<string> Depends { get; init; } = new();

        /// <summary>别的模组可以用这些 id 来依赖本模组（fabric.mod.json 的 provides）。</summary>
        public List<string> Provides { get; init; } = new();
    }

    /// <summary>扫描某个版本的 mods 目录。</summary>
    public static List<ModIssue> Scan(Store store, Instance instance)
        => Scan(BackupService.InstanceDir(store, instance));

    /// <summary>扫描指定版本目录下的 mods/（只看启用中的 .jar，忽略 .jar.disabled）。</summary>
    public static List<ModIssue> Scan(string instanceDir)
    {
        var issues = new List<ModIssue>();
        if (string.IsNullOrWhiteSpace(instanceDir)) return issues;

        var modsDir = Path.Combine(instanceDir, "mods");
        if (!Directory.Exists(modsDir)) return issues;

        List<string> jars;
        try
        {
            jars = Directory.EnumerateFiles(modsDir)
                .Where(file => file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppServices.Log("读取模组目录失败：" + ex.Message);
            return issues;
        }

        var mods = new List<ModMeta>();
        foreach (var jar in jars)
        {
            var (meta, error) = ReadMod(jar);
            if (error is not null)
            {
                issues.Add(new ModIssue
                {
                    Severity = "warn",
                    Title = "文件损坏",
                    Detail = $"{Path.GetFileName(jar)} 无法作为压缩包打开（{error}），加载器会跳过它，建议删除或重新下载。",
                });
                continue;
            }
            if (meta is not null) mods.Add(meta);
        }

        // 1. 重复模组：同一个 mod id 装了多个文件，加载器会因重复模组直接报错。
        foreach (var group in mods.GroupBy(mod => mod.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var files = string.Join("、", group.Select(mod => mod.FileName));
            issues.Add(new ModIssue
            {
                Severity = "error",
                Title = $"重复模组：{group.Key}",
                Detail = $"同一个模组装了 {group.Count()} 个文件（{files}），请只保留一个版本，否则加载器会报告重复模组。",
            });
        }

        // 2. 缺失前置：depends 里声明了、但 mods 目录里没有对应 id 的模组。
        //    provides 声明的 id 也算“已安装”，避免把 API 别名误报成缺失。
        var installed = mods
            .SelectMany(mod => mod.Provides.Prepend(mod.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = new Dictionary<string, List<ModMeta>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            foreach (var dep in mod.Depends)
            {
                if (string.IsNullOrWhiteSpace(dep)) continue;
                if (PlatformDependencies.Contains(dep) || installed.Contains(dep)) continue;
                if (!missing.TryGetValue(dep, out var list)) missing[dep] = list = new List<ModMeta>();
                list.Add(mod);
            }
        }

        foreach (var (dep, requiredBy) in missing.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var names = string.Join("、", requiredBy
                .Select(mod => string.IsNullOrWhiteSpace(mod.Name) ? mod.Id : mod.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase));
            issues.Add(new ModIssue
            {
                Severity = "error",
                Title = $"缺少前置：{dep}",
                Detail = $"{names} 需要前置模组 {dep}，但 mods 目录里没有安装，启动时可能直接崩溃。",
            });
        }

        return issues;
    }

    /// <summary>读取单个 jar 的模组元数据；打不开压缩包时返回错误，读不到元数据时返回 (null, null)。</summary>
    private static (ModMeta? Meta, string? Error) ReadMod(string jarPath)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(jarPath);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }

        using (archive)
        {
            try
            {
                var fabric = ReadEntryText(archive, "fabric.mod.json");
                if (fabric is not null)
                {
                    var meta = ParseFabric(jarPath, fabric);
                    return (meta, null);
                }

                var quilt = ReadEntryText(archive, "quilt.mod.json");
                if (quilt is not null)
                {
                    var meta = ParseQuilt(jarPath, quilt);
                    return (meta, null);
                }

                // Forge / NeoForge：元数据在 META-INF/*.mods.toml 里，行级解析就够用。
                var forge = ReadEntryText(archive, "META-INF/mods.toml");
                if (forge is not null) return (ParseForgeToml(jarPath, forge), null);

                var neoforge = ReadEntryText(archive, "META-INF/neoforge.mods.toml");
                if (neoforge is not null) return (ParseForgeToml(jarPath, neoforge), null);

                // 没有模组元数据：当作普通 jar 跳过。
                return (null, null);
            }
            catch (Exception ex)
            {
                // 元数据读取或解析失败：按普通 jar 处理，不当作损坏；每个文件只记一条日志。
                AppServices.Log($"模组元数据解析失败（已跳过）：{Path.GetFileName(jarPath)} - {ex.Message}");
                return (null, null);
            }
        }
    }

    private static ModMeta? ParseFabric(string jarPath, string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

        var id = GetString(doc.RootElement, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;

        var depends = new List<string>();
        if (doc.RootElement.TryGetProperty("depends", out var deps) && deps.ValueKind == JsonValueKind.Object)
        {
            foreach (var dep in deps.EnumerateObject())
            {
                if (!string.IsNullOrWhiteSpace(dep.Name)) depends.Add(dep.Name);
            }
        }

        return new ModMeta
        {
            FilePath = jarPath,
            Id = id.Trim(),
            Version = GetString(doc.RootElement, "version"),
            Depends = depends,
            Provides = ReadStringList(doc.RootElement, "provides"),
        };
    }

    /// <summary>
    /// quilt.mod.json 的结构不同：id / version / depends 都在 quilt_loader 对象里，
    /// depends 是 [{ "id": "...", "versions": "..." }] 形式的数组。
    /// </summary>
    private static ModMeta? ParseQuilt(string jarPath, string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        if (!doc.RootElement.TryGetProperty("quilt_loader", out var loader) || loader.ValueKind != JsonValueKind.Object) return null;

        var id = GetString(loader, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;

        var depends = new List<string>();
        if (loader.TryGetProperty("depends", out var deps))
        {
            switch (deps.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var dep in deps.EnumerateArray())
                    {
                        if (dep.ValueKind == JsonValueKind.Object)
                        {
                            var depId = GetString(dep, "id");
                            if (!string.IsNullOrWhiteSpace(depId)) depends.Add(depId);
                        }
                        else if (dep.ValueKind == JsonValueKind.String)
                        {
                            var depId = dep.GetString();
                            if (!string.IsNullOrWhiteSpace(depId)) depends.Add(depId);
                        }
                    }
                    break;

                case JsonValueKind.Object:
                    foreach (var dep in deps.EnumerateObject())
                    {
                        if (!string.IsNullOrWhiteSpace(dep.Name)) depends.Add(dep.Name);
                    }
                    break;
            }
        }

        return new ModMeta
        {
            FilePath = jarPath,
            Id = id.Trim(),
            Version = GetString(loader, "version"),
            Depends = depends,
            Provides = ReadStringList(loader, "provides"),
        };
    }

    /// <summary>
    /// 读取 Forge / NeoForge 的 META-INF/mods.toml（neoforge.mods.toml 结构相同）：
    /// 行级解析 [[mods]] 的 modId / displayName / version，以及
    /// [[dependencies.xxx]] 里 mandatory=true 或 type="required" 的 modId。
    /// </summary>
    private static ModMeta? ParseForgeToml(string jarPath, string toml)
    {
        var id = "";
        var name = "";
        var version = "";
        var depends = new List<string>();
        var section = "";
        var depId = "";
        var depRequired = false;
        var inMultiline = false;
        var multilineEnd = "";

        void FlushDependency()
        {
            if (section == "dependencies"
                && !string.IsNullOrWhiteSpace(depId)
                && depRequired
                && !depends.Contains(depId, StringComparer.OrdinalIgnoreCase))
            {
                depends.Add(depId);
            }
            depId = "";
            depRequired = false;
        }

        foreach (var rawLine in toml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (inMultiline)
            {
                if (line.Contains(multilineEnd, StringComparison.Ordinal)) inMultiline = false;
                continue;
            }
            if (line.Length == 0 || line[0] == '#') continue;

            // 三引号多行字符串（description 等）：跳过内容，避免把里面的行误当成配置。
            var triple = line.Contains("'''", StringComparison.Ordinal) ? "'''"
                : line.Contains("\"\"\"", StringComparison.Ordinal) ? "\"\"\""
                : null;
            if (triple is not null)
            {
                if (line.IndexOf(triple, StringComparison.Ordinal) == line.LastIndexOf(triple, StringComparison.Ordinal))
                {
                    inMultiline = true;
                    multilineEnd = triple;
                }
                continue;
            }

            if (line.StartsWith("[[", StringComparison.Ordinal))
            {
                FlushDependency();
                var end = line.IndexOf("]]", 2, StringComparison.Ordinal);
                section = "";
                if (end < 0) continue;
                var header = line[2..end].Trim();
                if (string.Equals(header, "mods", StringComparison.OrdinalIgnoreCase))
                {
                    section = "mods";
                }
                else if (header.StartsWith("dependencies.", StringComparison.OrdinalIgnoreCase))
                {
                    // 只收主 mod 自己的依赖段，忽略同一个 jar 里附加 mod 的依赖段。
                    var owner = header["dependencies.".Length..].Trim();
                    if (id.Length == 0 || string.Equals(owner, id, StringComparison.OrdinalIgnoreCase)) section = "dependencies";
                }
                continue;
            }

            // 普通 TOML 表（[xxx]）不属于 mods / dependencies，忽略其内容。
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                FlushDependency();
                section = "";
                continue;
            }

            var pair = ParseTomlLine(line);
            if (pair is null) continue;
            var (key, value) = pair.Value;
            if (section == "mods")
            {
                if (id.Length == 0 && key == "modId") id = value;
                else if (name.Length == 0 && key == "displayName") name = value;
                else if (version.Length == 0 && key == "version") version = value;
            }
            else if (section == "dependencies")
            {
                if (key == "modId") depId = value;
                else if (key == "mandatory") depRequired |= string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                else if (key == "type") depRequired |= string.Equals(value, "required", StringComparison.OrdinalIgnoreCase);
            }
        }

        FlushDependency();
        if (string.IsNullOrWhiteSpace(id)) return null;
        return new ModMeta
        {
            FilePath = jarPath,
            Id = id.Trim(),
            Name = name.Trim(),
            Version = version.Trim(),
            Depends = depends,
        };
    }

    /// <summary>解析 TOML 的 key = value 行，去掉值的引号与行尾注释；不是键值行时返回 null。</summary>
    private static (string Key, string Value)? ParseTomlLine(string line)
    {
        var equals = line.IndexOf('=');
        if (equals <= 0) return null;
        var key = line[..equals].Trim();
        if (key.Length == 0) return null;
        var value = line[(equals + 1)..].Trim();
        if (value.Length >= 2 && (value[0] == '"' || value[0] == '\''))
        {
            var quote = value[0];
            var end = value.IndexOf(quote, 1);
            return (key, end > 0 ? value[1..end] : value.Trim(quote));
        }
        var comment = value.IndexOf('#');
        if (comment >= 0) value = value[..comment].Trim();
        return (key, value);
    }

    /// <summary>读取 ["id", ...] 形式的字符串数组（也兼容 [{ "id": ... }]）。</summary>
    private static List<string> ReadStringList(JsonElement parent, string property)
    {
        var result = new List<string>();
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(property, out var value)) return result;
        if (value.ValueKind != JsonValueKind.Array) return result;

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text)) result.Add(text);
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                var id = GetString(item, "id");
                if (!string.IsNullOrWhiteSpace(id)) result.Add(id);
            }
        }
        return result;
    }

    private static string? ReadEntryText(ZipArchive archive, string name)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), name, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string GetString(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}

/// <summary>
/// 模组 / 资源包图标读取：从 .jar / .zip 内找 icon.png、logo.png、pack.png 或 assets/&lt;modid&gt;/icon.png，
/// 解码成列表里 32×32 显示用的位图并缓存（以「路径 + 修改时间 + 大小」为键，文件更新后自动重新读取）。
/// 找不到图标或读取失败时返回 null，由界面显示通用的占位图，不影响其它行。
/// </summary>
public static class ModIconLoader
{
    /// <summary>根目录下的图标候选（按优先级）：模组常见 icon.png / logo.png，资源包常见 pack.png。</summary>
    private static readonly string[] RootCandidates = { "icon.png", "logo.png", "pack.png" };

    /// <summary>缓存：路径 → 文件签名与已冻结的图标（null 表示这个文件确实没有可用图标）。</summary>
    private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheLock = new();

    /// <summary>缓存上限：超出后整体清空，避免长期运行时持有几百张位图。</summary>
    private const int CacheLimit = 512;

    private sealed record CacheEntry(long Ticks, long Length, byte[]? Bytes);

    /// <summary>读取指定 jar / zip 的图标原始字节；没有可识别图标或读取失败时返回 null。
    /// 不在这里解码 WPF 位图：调用方在 UI 线程用 BitmapImage 解码，避免后台线程 Freeze 失败。</summary>
    public static byte[]? LoadIconBytes(string? archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath)) return null;

        string fullPath;
        long ticks;
        long length;
        try
        {
            fullPath = Path.GetFullPath(archivePath);
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length == 0) return null;
            ticks = info.LastWriteTimeUtc.Ticks;
            length = info.Length;
        }
        catch
        {
            return null;
        }

        lock (CacheLock)
        {
            if (Cache.TryGetValue(fullPath, out var cached) && cached.Ticks == ticks && cached.Length == length)
            {
                return cached.Bytes;
            }
        }

        byte[]? icon = null;
        try
        {
            icon = ReadIconBytes(fullPath);
        }
        catch (Exception ex)
        {
            // 文件损坏 / 编码不支持：记一条日志后按「没有图标」处理，不打扰模组列表。
            AppServices.Log($"读取模组图标失败：{Path.GetFileName(fullPath)}（{ex.GetType().Name}: {ex.Message}）");
        }

        lock (CacheLock)
        {
            if (Cache.Count >= CacheLimit) Cache.Clear();
            Cache[fullPath] = new CacheEntry(ticks, length, icon);
        }
        return icon;
    }

    /// <summary>打开压缩包选出图标条目并读出原始 PNG 字节。</summary>
    private static byte[]? ReadIconBytes(string archivePath)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entry = FindIconEntry(archive);
        if (entry is null) return null;

        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// 图标条目优先级：根目录 icon.png / logo.png / pack.png，其次 assets/&lt;modid&gt;/icon.png
    /// （Fabric / Forge 模组的常见位置）。其它更深层的贴图不当图标用。
    /// </summary>
    private static ZipArchiveEntry? FindIconEntry(ZipArchive archive)
    {
        var entries = archive.Entries;
        foreach (var name in RootCandidates)
        {
            var root = entries.FirstOrDefault(entry =>
                IsUsable(entry) && string.Equals(NormalizeEntryName(entry), name, StringComparison.OrdinalIgnoreCase));
            if (root is not null) return root;
        }

        foreach (var entry in entries)
        {
            if (!IsUsable(entry)) continue;
            var name = NormalizeEntryName(entry);
            if (!name.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.EndsWith("/icon.png", StringComparison.OrdinalIgnoreCase)) continue;
            // 只接受 assets/<modid>/icon.png（两层斜杠）：更深的目录多半是贴图集，不当图标用。
            if (name.Count(ch => ch == '/') != 2) continue;
            return entry;
        }
        return null;
    }

    /// <summary>可用的图标条目：非空、不是超大文件（避免把整合包里的巨图整张解码）。</summary>
    private static bool IsUsable(ZipArchiveEntry entry)
        => entry.Length is > 0 and <= 4 * 1024 * 1024;

    private static string NormalizeEntryName(ZipArchiveEntry entry)
        => entry.FullName.Replace('\\', '/').TrimStart('/');
}
