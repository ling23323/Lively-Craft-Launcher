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
/// 为避免误报：Fabric API 这类模组把功能拆成几十个嵌套 jar（META-INF/jars/*.jar），
/// 加载器本身也带嵌套模块（如 MixinExtras），这些模块提供的 id 都算「已安装」。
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

    /// <summary>嵌套 jar 最多递归几层；只读到第 3 层，防止异常压缩包拖慢扫描。</summary>
    private const int MaxNestedDepth = 3;

    /// <summary>一次扫描最多处理多少个嵌套 jar（Fabric API 约 50 个，留足余量）。</summary>
    private const int MaxNestedJars = 512;

    /// <summary>嵌套 jar 的体积上限；超大的内嵌文件按资源跳过，不整段读进内存。</summary>
    private const long MaxNestedJarBytes = 64L * 1024 * 1024;

    /// <summary>最多读取几个加载器 jar（同一台机器通常只装了一两个版本）。</summary>
    private const int MaxLoaderJars = 8;

    /// <summary>Fabric / Quilt 加载器 jar 在 &lt;游戏目录&gt;/libraries 下的 Maven 布局目录。</summary>
    private static readonly string[] LoaderLibraryDirs =
    {
        Path.Combine("libraries", "net", "fabricmc", "fabric-loader"),
        Path.Combine("libraries", "org", "quiltmc", "quilt-loader"),
    };

    private sealed class ModMeta
    {
        public string FilePath { get; init; } = "";
        public string FileName => Path.GetFileName(FilePath);
        public string Id { get; init; } = "";

        /// <summary>展示名称（Fabric 的 name / Forge 的 displayName；其它元数据没有时为空）。</summary>
        public string Name { get; init; } = "";

        public string Version { get; init; } = "";
        public List<string> Depends { get; init; } = new();

        /// <summary>别的模组可以用这些 id 来依赖本模组（fabric.mod.json 的 provides；
        /// 同一个 Forge jar 里除主模组外的其它 [[mods]] id 也记在这里）。</summary>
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

        // 已安装的模块 id：模组本体、provides，以及同一个 jar 里嵌套的模块。
        // Fabric API 这类模组把功能拆成几十个 jar 中 jar，只读外层元数据会把依赖子模块的模组误报成「缺少前置」。
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods = new List<ModMeta>();
        foreach (var jar in jars)
        {
            var (meta, aliases, error) = ReadMod(jar);
            if (error is not null)
            {
                // 只有「确实不是有效的 zip」才算文件损坏；文件被占用 / 权限不足 / 恰好被删除等临时问题只记日志。
                if (error is InvalidDataException)
                {
                    issues.Add(new ModIssue
                    {
                        Severity = "warn",
                        Title = "文件损坏",
                        Detail = $"{Path.GetFileName(jar)} 无法作为压缩包打开（{error.Message}），加载器会跳过它，建议删除或重新下载。",
                    });
                }
                else
                {
                    AppServices.Log($"模组文件暂时无法读取（已跳过）：{Path.GetFileName(jar)} - {error.Message}");
                }
                continue;
            }

            foreach (var alias in aliases) installed.Add(alias);
            if (meta is not null) mods.Add(meta);
        }

        // 加载器 jar 自身也有嵌套模块（例如 Fabric Loader 内置的 MixinExtras），依赖它们的模组同样不算缺失前置。
        foreach (var loaderJar in FindLoaderJars(instanceDir))
        {
            var (_, loaderAliases, _) = ReadMod(loaderJar);
            foreach (var alias in loaderAliases) installed.Add(alias);
        }

        // 1. 重复模组：同一个 mod id 装了多个文件，加载器会因重复模组直接报错。
        //    嵌套 jar 只登记模块 id、不参与重复检测，避免 Fabric API 的子模块被误报重复。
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
        //    只统计必需依赖（Fabric / Quilt 的 depends、Forge 的 required 与默认 mandatory）；
        //    provides 声明的 id 和嵌套模块的 id 都算「已安装」，避免把 API 别名 / jar 中 jar 误报成缺失。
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

    /// <summary>
    /// 读取单个 jar 的模组元数据，以及这个 jar「提供」的全部模块 id（本体 + provides + 嵌套 jar 里的模块）。
    /// 打不开压缩包时返回错误；能打开但没有模组元数据时 Meta 为 null（普通资源 jar 不算损坏）。
    /// </summary>
    private static (ModMeta? Meta, List<string> Aliases, Exception? Error) ReadMod(string jarPath)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(jarPath);
        }
        catch (Exception ex)
        {
            return (null, new List<string>(), ex);
        }

        using (archive)
        {
            ModMeta? meta;
            try
            {
                meta = ReadModMeta(jarPath, archive);
            }
            catch (Exception ex)
            {
                // 元数据读取或解析失败：按普通 jar 处理，不当作损坏；每个文件只记一条日志。
                AppServices.Log($"模组元数据解析失败（已跳过）：{Path.GetFileName(jarPath)} - {ex.Message}");
                return (null, new List<string>(), null);
            }

            // 没有模组元数据：普通 jar（资源包、库文件等），跳过。
            if (meta is null) return (null, new List<string>(), null);

            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { meta.Id };
            foreach (var id in meta.Provides) aliases.Add(id);

            var remaining = MaxNestedJars;
            CollectNestedAliases(jarPath, archive, aliases, 0, ref remaining);
            return (meta, aliases.ToList(), null);
        }
    }

    /// <summary>从一个已打开的 jar 里读取 mod 元数据：fabric / quilt 的 json，或 Forge / NeoForge 的 toml。</summary>
    private static ModMeta? ReadModMeta(string jarPath, ZipArchive archive)
    {
        var fabric = ReadEntryText(archive, "fabric.mod.json");
        if (fabric is not null) return ParseFabric(jarPath, fabric);

        var quilt = ReadEntryText(archive, "quilt.mod.json");
        if (quilt is not null) return ParseQuilt(jarPath, quilt);

        // Forge / NeoForge：元数据在 META-INF/*.mods.toml 里，行级解析就够用。
        var forge = ReadEntryText(archive, "META-INF/mods.toml");
        if (forge is not null) return ParseForgeToml(jarPath, forge);

        var neoforge = ReadEntryText(archive, "META-INF/neoforge.mods.toml");
        if (neoforge is not null) return ParseForgeToml(jarPath, neoforge);

        return null;
    }

    /// <summary>
    /// 递归登记嵌套 jar（jar 中 jar）里声明的模块 id：Fabric / Quilt 放在 META-INF/jars/，
    /// Forge / NeoForge 放在 META-INF/jarjar/。只登记 id 与 provides，不把嵌套模块当独立模组，
    /// 也不检查它们自己的依赖，避免重复模组 / 缺失前置的误报；单个嵌套 jar 解析失败只跳过它本身。
    /// </summary>
    private static void CollectNestedAliases(string outerPath, ZipArchive archive, HashSet<string> aliases, int depth, ref int remaining)
    {
        if (depth >= MaxNestedDepth) return;

        foreach (var entry in archive.Entries)
        {
            if (remaining <= 0) return;

            var name = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (!IsNestedJarEntry(name)) continue;
            // 空条目 / 超大的内嵌文件按资源跳过，避免整段读进内存。
            if (entry.Length <= 0 || entry.Length > MaxNestedJarBytes) continue;

            remaining--;
            try
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                buffer.Position = 0;

                using var nested = new ZipArchive(buffer, ZipArchiveMode.Read);
                var nestedMeta = ReadModMeta(name, nested);
                if (nestedMeta is not null)
                {
                    aliases.Add(nestedMeta.Id);
                    foreach (var id in nestedMeta.Provides) aliases.Add(id);
                }

                CollectNestedAliases(name, nested, aliases, depth + 1, ref remaining);
            }
            catch (Exception ex)
            {
                // 嵌套 jar 损坏 / 压缩方式不支持：只跳过这一个，外层 jar 仍然按正常模组处理。
                AppServices.Log($"嵌套模组解析失败（已跳过）：{Path.GetFileName(outerPath)} → {Path.GetFileName(name)} - {ex.Message}");
            }
        }
    }

    /// <summary>嵌套 jar 的条目：Fabric / Quilt 的 META-INF/jars/ 与 Forge / NeoForge 的 META-INF/jarjar/。</summary>
    private static bool IsNestedJarEntry(string name)
        => name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
           && (name.StartsWith("META-INF/jars/", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("META-INF/jarjar/", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 找出这个版本使用的 Fabric / Quilt 加载器 jar：加载器自身也带 jar 中 jar（如 MixinExtras），
    /// 这些模块能被模组直接依赖，所以它们的 id 也要算作「已安装」。
    /// 按 &lt;游戏目录&gt;/libraries 的 Maven 布局查找；找不到（自定义安装）就跳过，不影响其它检测。
    /// </summary>
    private static List<string> FindLoaderJars(string instanceDir)
    {
        var result = new List<string>();
        string gameDir;
        try
        {
            gameDir = Paths.OwnerGameDir(instanceDir, null);
        }
        catch
        {
            return result;
        }

        foreach (var relative in LoaderLibraryDirs)
        {
            var dir = Path.Combine(gameDir, relative);
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var jar in Directory.EnumerateFiles(dir, "*.jar", SearchOption.AllDirectories))
                {
                    var fileName = Path.GetFileName(jar);
                    // 只收加载器本体，忽略 sources / javadoc 之类的附属 jar。
                    if (!fileName.StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase)
                        && !fileName.StartsWith("quilt-loader-", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (fileName.Contains("-sources", StringComparison.OrdinalIgnoreCase)
                        || fileName.Contains("-javadoc", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    result.Add(jar);
                    if (result.Count >= MaxLoaderJars) return result;
                }
            }
            catch (Exception ex)
            {
                AppServices.Log("读取加载器目录失败：" + ex.Message);
            }
        }

        return result;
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
            Name = GetString(doc.RootElement, "name"),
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
    /// 行级解析 [[mods]] 的 modId / displayName / version，以及 [[dependencies.&lt;modId&gt;]] 里的必需依赖。
    /// 规范：mandatory 默认 true、type 默认 required；只有显式 optional / incompatible / discouraged
    /// 或 mandatory=false 才不算「缺失前置」。
    /// side="SERVER" 的依赖只在服务端需要，客户端实例不报缺失（BOTH / CLIENT / 未声明都算必需）。
    /// 同一个 jar 可以有多个 [[mods]]：第一个是主模组，其余 id 记进 provides，避免别的模组依赖它们时误报。
    /// </summary>
    private static ModMeta? ParseForgeToml(string jarPath, string toml)
    {
        var modIds = new List<string>();
        var name = "";
        var version = "";
        var depends = new List<string>();
        var section = "";
        var depId = "";
        var depMandatory = true; // Forge 的 mandatory 默认 true（TOML 规范）
        var depType = "";        // NeoForge 的 type：required（默认）/ optional / incompatible / discouraged
        var depSide = "";        // Forge 的 side：BOTH（默认）/ CLIENT / SERVER
        var inMultiline = false;
        var multilineEnd = "";

        void FlushDependency()
        {
            if (section == "dependencies" && !string.IsNullOrWhiteSpace(depId))
            {
                // type 显式给出时以它为准；否则看 mandatory，缺省按必需处理。
                var required = depType.Length > 0
                    ? string.Equals(depType, "required", StringComparison.OrdinalIgnoreCase)
                    : depMandatory;
                // 只要求服务端的依赖在客户端不影响启动，不报缺失。
                var clientSide = !string.Equals(depSide, "SERVER", StringComparison.OrdinalIgnoreCase);
                if (required && clientSide && !depends.Contains(depId, StringComparer.OrdinalIgnoreCase))
                {
                    depends.Add(depId);
                }
            }
            depId = "";
            depMandatory = true;
            depType = "";
            depSide = "";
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
                    // 只收主模组自己的依赖段；同一个 jar 里附加 mod 的依赖段不展开，避免误报。
                    var owner = header["dependencies.".Length..].Trim();
                    if (modIds.Count == 0 || modIds.Contains(owner, StringComparer.OrdinalIgnoreCase))
                    {
                        section = "dependencies";
                    }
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
                if (key == "modId")
                {
                    if (!string.IsNullOrWhiteSpace(value) && !modIds.Contains(value, StringComparer.OrdinalIgnoreCase))
                    {
                        modIds.Add(value.Trim());
                    }
                }
                else if (name.Length == 0 && key == "displayName")
                {
                    name = value;
                }
                else if (version.Length == 0 && key == "version")
                {
                    version = value;
                }
            }
            else if (section == "dependencies")
            {
                if (key == "modId") depId = value;
                else if (key == "mandatory") depMandatory = !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
                else if (key == "type") depType = value;
                else if (key == "side") depSide = value;
            }
        }

        FlushDependency();
        if (modIds.Count == 0) return null;
        return new ModMeta
        {
            FilePath = jarPath,
            Id = modIds[0],
            Name = name.Trim(),
            Version = version.Trim(),
            Depends = depends,
            // 同一 jar 的附加 mod id：别的模组依赖它们时不该报缺失前置。
            Provides = modIds.Skip(1).ToList(),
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
