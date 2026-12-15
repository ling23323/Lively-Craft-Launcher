using System.IO;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// Prism / MultiMC 实例的识别结果（纯数据，便于自检直接构造，不依赖 WPF / 真实用户数据）。
/// 这类实例的 mods / config / saves / options.txt / resourcepacks / shaderpacks 位于实例的
/// .minecraft 根目录，而不是 versions/&lt;id&gt; 下；导入时必须按「共享根」登记。
/// </summary>
public sealed record PrismInstanceInfo
{
    /// <summary>实例名：优先取 instance.cfg 的 name=；读不到时退回实例根目录名。</summary>
    public string Name { get; init; } = "";

    /// <summary>实例根目录：包含 instance.cfg / mmc-pack.json 的目录（游戏根目录的父目录，或游戏根目录自身）。</summary>
    public string InstanceRoot { get; init; } = "";

    /// <summary>实例根目录的别名（调用方用「根」称呼时可直接取它）。</summary>
    public string Root => InstanceRoot;

    /// <summary>
    /// 共享的游戏根目录（.minecraft）：mods / config / saves / options.txt 等所在目录。
    /// gameRoot 传入 .minecraft 时就是它本身；直接传入实例根目录时自动取实例下的 .minecraft（旧布局 minecraft）。
    /// </summary>
    public string GameRoot { get; init; } = "";

    /// <summary>启动器标识；Prism / MultiMC 实例统一为 "Prism / MultiMC"。</summary>
    public string Launcher { get; init; } = ExternalInstanceImportService.LauncherLabel;

    /// <summary>
    /// 是否为共享根：导入后 Path = GameRoot、VersionIsolation = false，
    /// mods / 配置 / 存档沿用实例目录，不复制文件。
    /// </summary>
    public bool SharedRoot { get; init; } = true;
}

/// <summary>
/// Modrinth App（Theseus）的 profile 识别结果（纯数据，便于自检直接构造，不依赖 WPF / 真实用户数据）。
/// 这类 profile 的 mods / config / saves / options.txt / resourcepacks / shaderpacks 位于 profile 根目录，
/// 没有 versions 目录；导入后 Path = ProfileRoot、VersionIsolation = false，
/// 版本文件由「检查并修复」安装到当前游戏目录，启动时 game_directory 用 profile 根目录。
/// </summary>
public sealed record ModrinthProfileInfo
{
    /// <summary>配置名：优先取 profile.json 的 name；缺失 / 空白时回退到 profile 目录名。</summary>
    public string Name { get; init; } = "";

    /// <summary>profile 根目录：包含 profile.json 的目录（mods / config / saves / options.txt 所在目录）。</summary>
    public string ProfileRoot { get; init; } = "";

    /// <summary>基础 Minecraft 版本（profile.json 的 game_version，缺失时不会识别为 Modrinth profile）。</summary>
    public string GameVersion { get; init; } = "";

    /// <summary>归一化后的加载器：vanilla / fabric / forge / neoforge / quilt / optifine（未知按 vanilla）。</summary>
    public string Loader { get; init; } = "vanilla";

    /// <summary>加载器版本：loader_version 为字符串或 {id: "..."} 对象时取其值；没有则为空串。</summary>
    public string LoaderVersion { get; init; } = "";

    /// <summary>启动器标识；Modrinth App profile 统一为 "Modrinth App"。</summary>
    public string Launcher { get; init; } = ExternalInstanceImportService.ModrinthLauncherLabel;
}

/// <summary>
/// 识别 Prism / MultiMC 实例并生成导入名称（纯逻辑，便于 tests/LivelyCraft.Checks 直接自检）。
/// 判定规则：gameRoot 的父目录或 gameRoot 自身存在 instance.cfg / mmc-pack.json 即视为实例；
/// 普通 .minecraft（官方 / PCL2 / HMCL 等）两者都不存在，返回 null，保持原来的隔离导入逻辑。
/// </summary>
public static class ExternalInstanceImportService
{
    /// <summary>Prism / MultiMC 实例的启动器标识（界面 / 摘要 / Description 统一使用）。</summary>
    public const string LauncherLabel = "Prism / MultiMC";

    /// <summary>Modrinth App 配置的启动器标识（界面 / 摘要 / Description 统一使用）。</summary>
    public const string ModrinthLauncherLabel = "Modrinth App";

    /// <summary>Modrinth App 的 profile 配置文件名（位于每个 profile 根目录下，新旧版都是这个文件名）。</summary>
    public const string ProfileFileName = "profile.json";

    /// <summary>Modrinth App 数据根下的 profiles 目录名（每个子目录是一个 profile）。</summary>
    public const string ProfilesFolderName = "profiles";

    /// <summary>Prism / MultiMC 实例的配置文件（名称从其中的 name= 读取）。</summary>
    public const string InstanceConfigFileName = "instance.cfg";

    /// <summary>Prism / MultiMC 实例的组件清单（仅用于识别实例，不解析 JSON）。</summary>
    public const string PackMetadataFileName = "mmc-pack.json";

    /// <summary>导入名称冲突时，实例名与版本显示名之间的分隔符。</summary>
    public const string NameSeparator = " · ";

    /// <summary>
    /// 识别 <paramref name="gameRoot"/> 是否属于 Prism / MultiMC 实例。
    /// 返回实例名、实例根目录、共享游戏根目录、Launcher 标识与 SharedRoot；普通 .minecraft 返回 null。
    /// </summary>
    /// <param name="gameRoot">游戏根目录（.minecraft），或直接传入 Prism / MultiMC 实例根目录。</param>
    public static PrismInstanceInfo? DetectPrismInstance(string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) return null;

        string full;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(gameRoot.Trim());
            if (expanded.Length == 0) return null;
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
        }
        catch
        {
            return null;
        }

        // 常规布局：<实例根>/instance.cfg + <实例根>/.minecraft（gameRoot 的父目录带实例标记）。
        // 直接选中实例根目录（或实例根目录本身就是游戏目录）时，gameRoot 自身带实例标记。
        var parent = Path.GetDirectoryName(full);
        var parentIsInstanceRoot = !string.IsNullOrEmpty(parent) && IsPrismInstanceRoot(parent);
        var selfIsInstanceRoot = IsPrismInstanceRoot(full);
        if (!parentIsInstanceRoot && !selfIsInstanceRoot) return null;

        var instanceRoot = parentIsInstanceRoot ? parent! : full;
        var resolvedGameRoot = parentIsInstanceRoot ? full : ResolveGameRootForInstanceRoot(full);

        // instance.cfg 的 name= 优先；读不到 / 空值用实例根目录名兜底。
        var name = ReadInstanceName(Path.Combine(instanceRoot, InstanceConfigFileName));
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileName(instanceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        if (string.IsNullOrWhiteSpace(name)) name = "未命名实例";

        return new PrismInstanceInfo
        {
            Name = name.Trim(),
            InstanceRoot = instanceRoot,
            GameRoot = resolvedGameRoot,
            Launcher = LauncherLabel,
            SharedRoot = true,
        };
    }

    /// <summary>
    /// 目录是否带 Prism / MultiMC 实例标记（存在 instance.cfg 或 mmc-pack.json）。
    /// 只做文件存在性判断，不解析内容；普通 .minecraft / versions 目录返回 false。
    /// </summary>
    public static bool IsPrismInstanceRoot(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(folder.Trim());
            if (expanded.Length == 0) return false;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
            return File.Exists(Path.Combine(full, InstanceConfigFileName))
                   || File.Exists(Path.Combine(full, PackMetadataFileName));
        }
        catch
        {
            return false;
        }
    }

    /* ---------------- Modrinth App（Theseus）profile ---------------- */

    /// <summary>
    /// 识别 <paramref name="folder"/> 是否为一个 Modrinth App profile 目录：
    /// folder 内存在可解析的 profile.json 且含 game_version 时返回结果；否则 null。
    /// 兼容新版扁平 {name, game_version, loader, loader_version} 与旧版 Theseus
    /// {metadata: {name, game_version, loader, loader_version}}；loader_version 兼容字符串与 {id: "..."}；
    /// JSON 损坏 / 无 game_version / 非对象根节点一律返回 null（不抛异常）。
    /// </summary>
    public static ModrinthProfileInfo? DetectModrinthProfile(string? folder)
    {
        if (!TryNormalizeFolder(folder, out var full)) return null;
        return ParseModrinthProfileDirectory(full);
    }

    /// <summary>
    /// 识别 Modrinth App profile，支持三种选择方式：
    /// ① 直接选单个 profile 目录（内含 profile.json）；
    /// ② 选 profiles 目录（每个子目录内含 profile.json）；
    /// ③ 选 Modrinth App 数据根（内含 profiles 子目录）。
    /// 结果按 profile 目录名排序返回；JSON 损坏 / 无 game_version 的配置直接跳过。
    /// </summary>
    public static IReadOnlyList<ModrinthProfileInfo> DetectModrinthProfiles(string? folder)
        => DetectModrinthProfiles(folder, out _);

    /// <summary>
    /// <see cref="DetectModrinthProfiles(string?)"/> 的带计数重载：
    /// <paramref name="unreadable"/> 返回被跳过的 profile.json 数量（文件存在但 JSON 损坏、根节点不是对象、
    /// 或缺少 game_version）。供导入摘要里的「无法解析数」使用。
    /// </summary>
    public static IReadOnlyList<ModrinthProfileInfo> DetectModrinthProfiles(string? folder, out int unreadable)
    {
        unreadable = 0;
        var profiles = new List<ModrinthProfileInfo>();
        if (!TryNormalizeFolder(folder, out var full)) return profiles;

        // ① 直接选中单个 profile 目录：根目录下就有 profile.json，优先按单个 profile 解析。
        if (File.Exists(Path.Combine(full, ProfileFileName)))
        {
            var single = ParseModrinthProfileDirectory(full);
            if (single is not null)
            {
                profiles.Add(single);
                return profiles;
            }
            unreadable++;
        }

        // ② 选中的就是 profiles 目录；③ 选中的是数据根（含 profiles 子目录）。
        var profilesDir = string.Equals(Path.GetFileName(full), ProfilesFolderName, StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.Combine(full, ProfilesFolderName);
        if (!Directory.Exists(profilesDir)) return profiles;

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(profilesDir)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(directory, ProfileFileName))) continue;
                var info = ParseModrinthProfileDirectory(directory);
                if (info is null)
                {
                    unreadable++;
                    continue;
                }
                profiles.Add(info);
            }
        }
        catch
        {
            /* 目录无权访问时按没有可读 profile 处理 */
        }
        return profiles;
    }

    /// <summary>
    /// 把 profile.json 里的 loader 字段归一化为 vanilla / fabric / forge / neoforge / quilt / optifine。
    /// 忽略大小写与分隔符（"neo_forge"、"Neo-Forge"、"fabric-loader" 等都能识别）；未知值按 vanilla 处理。
    /// </summary>
    public static string NormalizeModrinthLoader(string? loader)
    {
        var raw = (loader ?? "").Trim().ToLowerInvariant();
        if (raw.Length == 0) return "vanilla";
        var cleaned = new string(raw.Where(char.IsLetterOrDigit).ToArray());
        if (cleaned.Length == 0) return "vanilla";
        // neoforge 必须放在 forge 之前判断。
        if (cleaned.StartsWith("neoforge", StringComparison.Ordinal)) return "neoforge";
        if (cleaned.StartsWith("fabric", StringComparison.Ordinal)) return "fabric";
        if (cleaned.StartsWith("quilt", StringComparison.Ordinal)) return "quilt";
        if (cleaned.StartsWith("optifine", StringComparison.Ordinal)) return "optifine";
        if (cleaned.StartsWith("forge", StringComparison.Ordinal)) return "forge";
        return "vanilla";
    }

    /// <summary>
    /// Modrinth App profile 的导入名称：
    /// 1) 优先用配置名；2) 与现有版本名冲突时退回「配置名 · 游戏版本」；
    /// 3) 仍冲突时追加「 (2)」「 (3)」… 直到不冲突。
    /// 与 Prism / MultiMC 的 <see cref="PickImportName(PrismInstanceInfo?, string?, IEnumerable{string}?)"/>
    /// 共用同一套唯一名规则（分隔符 <see cref="NameSeparator"/>）。
    /// </summary>
    /// <param name="existingNames">现有版本的名称集合（忽略大小写与首尾空白比较）。</param>
    public static string PickModrinthImportName(ModrinthProfileInfo info, IEnumerable<string>? existingNames)
    {
        if (info is null) return "";
        return PickSharedName(info.Name, info.GameVersion, CollectNames(existingNames));
    }

    /// <summary>
    /// 解析 instance.cfg 里的 <c>name=</c>（不依赖 JSON / INI 库）：
    /// 支持 [General] 分区、等号两侧空白、单 / 双引号包裹与空值；读不到时返回 null，由调用方兜底。
    /// 只认 [General] 分区（或文件开头未分区）里的 name；空值 / 其它分区里的 name 一律忽略，
    /// 交给调用方回退到实例根目录名，避免把无关分区的同名键误当成实例名。
    /// </summary>
    public static string? ReadInstanceName(string? instanceConfigPath)
    {
        if (string.IsNullOrWhiteSpace(instanceConfigPath) || !File.Exists(instanceConfigPath)) return null;
        try
        {
            var section = "";
            foreach (var rawLine in File.ReadLines(instanceConfigPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] is '#' or ';') continue;

                if (line[0] == '[' && line[^1] == ']')
                {
                    section = line[1..^1].Trim();
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals <= 0) continue;
                if (!string.Equals(line[..equals].Trim(), "name", StringComparison.OrdinalIgnoreCase)) continue;

                var value = Unquote(line[(equals + 1)..].Trim());
                if (value.Length == 0) continue;
                if (section.Length == 0 || string.Equals(section, "General", StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 共享根（Prism / MultiMC 实例）的导入名称：
    /// 1) 优先用实例名；2) 与现有版本名冲突时退回「实例名 · 版本显示名」；
    /// 3) 仍冲突时追加「 (2)」「 (3)」… 直到不冲突（返回可读唯一名）。
    /// 普通导入（<paramref name="info"/> 为 null 或 SharedRoot=false）原样返回版本显示名。
    /// </summary>
    /// <param name="existingNames">现有版本的名称集合（忽略大小写与首尾空白比较）。</param>
    public static string PickImportName(PrismInstanceInfo? info, string? versionDisplayName, IEnumerable<string>? existingNames)
    {
        if (info is null || !info.SharedRoot) return versionDisplayName ?? "";
        return PickSharedName(info, versionDisplayName, CollectNames(existingNames));
    }

    /// <summary>
    /// <see cref="PickImportName(PrismInstanceInfo?, string?, IEnumerable{string}?)"/> 的重载：
    /// 直接传现有 <see cref="Instance"/> 集合（例如 Store.Instances），内部只读取 Name。
    /// </summary>
    public static string PickImportName(PrismInstanceInfo? info, string? versionDisplayName, IEnumerable<Instance>? existingInstances)
    {
        if (info is null || !info.SharedRoot) return versionDisplayName ?? "";
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existingInstances is not null)
        {
            foreach (var instance in existingInstances)
            {
                var text = (instance?.Name ?? "").Trim();
                if (text.Length > 0) taken.Add(text);
            }
        }
        return PickSharedName(info, versionDisplayName, taken);
    }

    private static HashSet<string> CollectNames(IEnumerable<string>? existingNames)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existingNames is null) return taken;
        foreach (var name in existingNames)
        {
            var text = (name ?? "").Trim();
            if (text.Length > 0) taken.Add(text);
        }
        return taken;
    }

    private static string PickSharedName(PrismInstanceInfo info, string? versionDisplayName, HashSet<string> taken)
        => PickSharedName(info.Name, versionDisplayName, taken);

    private static string PickSharedName(string? name, string? versionDisplayName, HashSet<string> taken)
    {
        var instanceName = (name ?? "").Trim();
        if (instanceName.Length == 0) instanceName = "未命名实例";
        if (!taken.Contains(instanceName)) return instanceName;

        var versionName = (versionDisplayName ?? "").Trim();
        if (versionName.Length == 0) versionName = "导入版本";
        var candidate = instanceName + NameSeparator + versionName;
        if (!taken.Contains(candidate)) return candidate;

        var index = 2;
        string unique;
        do
        {
            unique = $"{candidate} ({index++})";
        } while (taken.Contains(unique));
        return unique;
    }

    /// <summary>
    /// 解析单个 profile 目录：读 profile.json，兼容新版扁平字段与旧版 metadata 嵌套字段。
    /// 字段查找顺序：先根节点（新版扁平），再 metadata（旧版 Theseus）；name 缺失回退目录名。
    /// </summary>
    private static ModrinthProfileInfo? ParseModrinthProfileDirectory(string profileRoot)
    {
        var file = Path.Combine(profileRoot, ProfileFileName);
        if (!File.Exists(file)) return null;
        try
        {
            // 带 BOM 的 UTF-8 文件：File.ReadAllText 会按 BOM 解码并去掉 BOM；这里再兜底去掉残留的 U+FEFF，
            // 避免 JsonDocument.Parse 把 BOM 当成非法 JSON 字符。
            var text = File.ReadAllText(file);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            JsonElement? metadata = null;
            if (root.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                metadata = meta;
            }

            // game_version 是识别 profile 的硬条件：缺失 / 空值一律跳过。
            var gameVersion = ReadFirstProfileText(root, metadata, "game_version");
            if (gameVersion.Length == 0) return null;

            // name 缺失时回退目录名；目录名也取不到时用占位名。
            var name = ReadFirstProfileText(root, metadata, "name");
            if (name.Length == 0)
            {
                name = Path.GetFileName(profileRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            if (name.Length == 0) name = "未命名配置";

            return new ModrinthProfileInfo
            {
                Name = name,
                ProfileRoot = profileRoot,
                GameVersion = gameVersion,
                Loader = NormalizeModrinthLoader(ReadFirstProfileText(root, metadata, "loader")),
                LoaderVersion = ReadLoaderVersion(root, metadata),
                Launcher = ModrinthLauncherLabel,
            };
        }
        catch
        {
            // JSON 损坏 / 文件被占用 / 编码非法：都按无法解析跳过，由调用方决定提示。
            return null;
        }
    }

    /// <summary>读取 profile 字段：先根节点（新版扁平），再 metadata（旧版 Theseus）。</summary>
    private static string ReadFirstProfileText(JsonElement root, JsonElement? metadata, string property)
    {
        var fromRoot = ReadProfileText(root, property);
        if (fromRoot.Length > 0) return fromRoot;
        return metadata is { } meta ? ReadProfileText(meta, property) : "";
    }

    /// <summary>读取 JSON 对象里的字符串字段（数字按原始文本兼容，便于 game_version 被写成数字的配置）。</summary>
    private static string ReadProfileText(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object) return "";
        if (!element.TryGetProperty(property, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => (value.GetString() ?? "").Trim(),
            JsonValueKind.Number => value.GetRawText().Trim(),
            _ => "",
        };
    }

    /// <summary>
    /// 读取 loader_version：兼容字符串（"0.16.5"）与对象（{"id": "0.16.5"}），也兼容旧版 metadata 嵌套；
    /// 先根节点再 metadata，缺失返回空串。
    /// </summary>
    private static string ReadLoaderVersion(JsonElement root, JsonElement? metadata)
    {
        var fromRoot = ReadLoaderVersionProperty(root);
        if (fromRoot.Length > 0) return fromRoot;
        return metadata is { } meta ? ReadLoaderVersionProperty(meta) : "";
    }

    private static string ReadLoaderVersionProperty(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return "";
        if (!element.TryGetProperty("loader_version", out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => (value.GetString() ?? "").Trim(),
            JsonValueKind.Number => value.GetRawText().Trim(),
            JsonValueKind.Object => ReadProfileText(value, "id"),
            _ => "",
        };
    }

    /// <summary>展开环境变量、补全绝对路径、去掉末尾分隔符；要求目录存在。</summary>
    private static bool TryNormalizeFolder(string? folder, out string full)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(folder)) return false;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(folder.Trim());
            if (expanded.Length == 0) return false;
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
            return Directory.Exists(full);
        }
        catch
        {
            full = "";
            return false;
        }
    }

    /// <summary>去掉成对包裹的单 / 双引号并去首尾空白（只处理首尾，不改变名称内部内容）。</summary>
    private static string Unquote(string text)
    {
        if (text.Length >= 2)
        {
            var first = text[0];
            var last = text[^1];
            if ((first == '"' && last == '"') || (first == '\'' && last == '\''))
            {
                return text[1..^1].Trim();
            }
        }
        return text.Trim();
    }

    /// <summary>
    /// gameRoot 自身就是实例根目录时的共享游戏根目录：
    /// 自带 versions 时沿用自身（实例根本身就是游戏目录）；否则取实例下的 .minecraft / minecraft。
    /// </summary>
    private static string ResolveGameRootForInstanceRoot(string instanceRoot)
    {
        if (Directory.Exists(Path.Combine(instanceRoot, "versions"))) return instanceRoot;
        foreach (var folder in new[] { ".minecraft", "minecraft" })
        {
            var candidate = Path.Combine(instanceRoot, folder);
            if (Directory.Exists(candidate)) return candidate;
        }
        return instanceRoot;
    }
}
