using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LivelyCraft.Services;

/// <summary>
/// 启动器数据目录。默认使用便携模式：启动器 exe 所在目录下的 data 文件夹；
/// 环境变量 LCL_DATA_DIR 优先级最高；便携目录不可写（例如装在
/// C:\Program Files 又没提权）时回退到 %APPDATA%\LivelyCraftLauncher。
/// </summary>
public static class Paths
{
    private const string LegacyFolderName = "LivelyCraftLauncher";
    private const string DataFileName = "launcher.json";

    private static string? _root;

    /// <summary>数据根目录（首次访问时按上述规则解析，之后固定）。</summary>
    public static string Root => _root ??= ResolveRoot();

    /// <summary>便携目录：exe 同级的 LCL 文件夹。</summary>
    public static string PortableRoot => Path.Combine(AppContext.BaseDirectory, "LCL");

    /// <summary>旧版的 data 文件夹（首次启动时自动改名为 LCL）。</summary>
    public static string LegacyPortableRoot => Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>旧版本使用的 %APPDATA%\LivelyCraftLauncher。</summary>
    public static string LegacyRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyFolderName);

    /// <summary>当前是否运行在便携数据目录下。</summary>
    public static bool IsPortable => string.Equals(Root, PortableRoot, StringComparison.OrdinalIgnoreCase);

    public static string DataFile => Path.Combine(Root, DataFileName);
    public static string AuthFile => Path.Combine(Root, "auth.json");
    public static string CacheDir => Path.Combine(Root, "cache");
    public static string MetaDir => Path.Combine(CacheDir, "meta");
    public static string LogsDir => Path.Combine(Root, "logs");
    public static string AssetDir => Path.Combine(Root, "assets");

    public static string GameDir(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configured);
            // 旧版默认目录是 LCL\.minecraft；便携模式改为与 LCL 同级，自动迁移旧默认值。
            if (IsPortable && string.Equals(Path.GetFullPath(expanded), Path.GetFullPath(Path.Combine(Root, ".minecraft")), StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(AppContext.BaseDirectory, ".minecraft");
            }
            return expanded;
        }
        // 便携模式下默认 .minecraft 与 LCL 同级（exe 所在目录），便于用户直接替换现有客户端。
        return IsPortable ? Path.Combine(AppContext.BaseDirectory, ".minecraft") : Path.Combine(Root, ".minecraft");
    }

    /// <summary>默认游戏目录：数据目录下的 .minecraft。</summary>
    public static string DefaultGameDir() => GameDir("");

    /// <summary>主目录的规范化绝对路径（展开环境变量 + 补全绝对路径）；路径非法时原样返回。</summary>
    public static string NormalizeGameDir(string? configured)
    {
        var raw = GameDir(configured ?? "");
        try
        {
            return Path.GetFullPath(raw);
        }
        catch
        {
            return raw;
        }
    }

    /// <summary>
    /// 规范化多游戏目录列表：展开环境变量、补全绝对路径、去空、去重（忽略大小写），
    /// 并保证主目录 <paramref name="mainDir"/> 在最前面且列表至少有一项。
    /// 无法解析的路径会被忽略。
    /// </summary>
    public static List<string> NormalizeGameDirs(string? mainDir, IEnumerable<string>? dirs)
    {
        var result = new List<string>();

        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string full;
            try
            {
                full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(raw.Trim()));
            }
            catch
            {
                return; // 非法路径直接跳过
            }
            if (result.Contains(full, StringComparer.OrdinalIgnoreCase)) return;
            result.Add(full);
        }

        Add(string.IsNullOrWhiteSpace(mainDir) ? DefaultGameDir() : mainDir);
        if (dirs is not null)
        {
            foreach (var dir in dirs) Add(dir);
        }

        if (result.Count == 0) result.Add(DefaultGameDir());
        return result;
    }

    /// <summary>
    /// 由版本目录反推它所属的游戏目录：
    /// &lt;游戏目录&gt;/versions/&lt;版本&gt; → &lt;游戏目录&gt;；
    /// 直接使用游戏根目录的版本（不隔离的已有 .minecraft）→ 版本目录本身。
    /// 路径为空或无法解析时回退到主目录。
    /// </summary>
    public static string OwnerGameDir(string? instancePath, string? mainDir)
    {
        var main = NormalizeGameDir(mainDir);
        if (string.IsNullOrWhiteSpace(instancePath)) return main;

        string full;
        try
        {
            full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(instancePath.Trim()));
        }
        catch
        {
            return main;
        }

        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(trimmed);
        if (!string.IsNullOrEmpty(parent)
            && string.Equals(Path.GetFileName(parent), "versions", StringComparison.OrdinalIgnoreCase))
        {
            var root = Path.GetDirectoryName(parent);
            if (!string.IsNullOrWhiteSpace(root)) return root;
        }

        return trimmed;
    }

    /// <summary>
    /// 把不可信的相对路径安全地解析到 <paramref name="root"/> 下：
    /// 拒绝绝对路径、包含 `..` 的路径、以及解析后越界的路径；非法时返回 null。
    /// </summary>
    public static string? CombineInside(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        try
        {
            var rootFull = Path.GetFullPath(root);
            var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            var normalized = relative.Replace('\\', '/').TrimStart('/');
            if (normalized.Length == 0) return null;
            if (normalized.Contains('\0')) return null;
            if (normalized.Split('/').Any(part => part is "..")) return null;
            var target = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
            // 允许目标正好等于 root（例如相对路径为空已在上方排除）
            return target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? target : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 把用户输入的版本名转换为可安全用作目录名的片段：
    /// 替换非法字符、去掉结尾的点与空格，"." 与 ".." 回退到 fallback。
    /// </summary>
    public static string SafeFolderName(string? name, string fallback = "instance")
    {
        var text = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        foreach (var invalid in Path.GetInvalidFileNameChars()) text = text.Replace(invalid, '_');
        // 目录名里不允许出现连续的 "."（".." 在 Windows 中表示上级目录）
        while (text.Contains("..", StringComparison.Ordinal))
        {
            text = text.Replace("..", "_", StringComparison.Ordinal);
        }
        text = text.Trim().Trim('.', ' ');
        if (text.Length == 0) return fallback;
        if (text.Length > 64) text = text[..64].Trim('.', ' ');
        return text.Length == 0 ? fallback : text;
    }

    /// <summary>判断字符串能否作为版本目录名使用（字母、数字、._+- 与空格，长度 1-64，且不含 ..）。</summary>
    public static bool IsSafeVersionId(string? id)
    {
        var text = (id ?? "").Trim();
        if (text.Length == 0 || text.Length > 64) return false;
        // "." 会解析成 versions 目录本身，必须拒绝；".." 已在下一条拒绝。
        if (text is "." or "..") return false;
        if (text.Contains("..", StringComparison.Ordinal)) return false;
        // Windows 会忽略目录名结尾的点与空格，两者混用容易指向意料之外的目录。
        if (text.EndsWith('.') || text.EndsWith(' ')) return false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '_' or '-' or '+' or ' ') continue;
            return false;
        }
        return true;
    }

    /// <summary>
    /// 规范化版本号 / 版本标识：去掉首尾空白后再做安全校验。
    /// 返回空串表示不可用，调用方应据此拒绝继续拼路径。
    /// </summary>
    public static string NormalizeSafeVersionId(string? id)
    {
        var text = (id ?? "").Trim();
        return IsSafeVersionId(text) ? text : "";
    }

    public static void EnsureCreated()
    {
        foreach (var dir in new[] { Root, CacheDir, MetaDir, LogsDir, AssetDir })
        {
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch
            {
                /* 目录被占用或权限不足时忽略，后续写入会给出可读错误 */
            }
        }
    }

    private static string ResolveRoot()
    {
        // 1. 环境变量优先（相对路径按当前工作目录展开）
        var custom = Environment.GetEnvironmentVariable("LCL_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            try
            {
                return Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom.Trim()));
            }
            catch
            {
                /* 变量内容不是合法路径时继续走默认逻辑 */
            }
        }

        // 2. 便携目录：exe 同级 LCL（旧版 data 自动迁移）
        var portable = PortableRoot;
        if (!Directory.Exists(portable) && Directory.Exists(LegacyPortableRoot))
        {
            try { Directory.Move(LegacyPortableRoot, portable); } catch { /* 占用时保留旧目录，下面回退 APPDATA */ }
        }
        if (IsWritable(portable))
        {
            MigrateLegacyConfig(portable);
            return portable;
        }

        // 3. 便携目录不可写 → 回退到 APPDATA
        return LegacyRoot;
    }

    /// <summary>探测目录是否可写：能创建目录并写入再删除一个临时文件。</summary>
    private static bool IsWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 首次以便携模式启动时，把旧目录的 launcher.json 复制过来（只搬配置文件，
    /// 缓存、资源等大文件继续留在旧目录，避免首次启动长时间拷贝）。
    /// 复制后如果旧配置没自定义过游戏目录，就把 gameDir 指向旧 .minecraft，
    /// 这样已有的版本 / 存档 / 版本仍然可见，不会被误认为丢失。
    /// </summary>
    private static void MigrateLegacyConfig(string root)
    {
        try
        {
            var target = Path.Combine(root, DataFileName);
            var legacy = Path.Combine(LegacyRoot, DataFileName);
            Directory.CreateDirectory(root);
            if (!File.Exists(target) && File.Exists(legacy))
            {
                File.Copy(legacy, target, overwrite: false);
                PatchLegacyGameDir(target);
            }

            // 账户令牌也要一起迁移，否则微软账户会变成“已登录但没有令牌”，启动时报 Invalid session。
            var legacyAuth = Path.Combine(LegacyRoot, "auth.json");
            var targetAuth = Path.Combine(root, "auth.json");
            if (!File.Exists(targetAuth) && File.Exists(legacyAuth))
            {
                File.Copy(legacyAuth, targetAuth, overwrite: false);
            }
        }
        catch
        {
            // 迁移失败不影响启动：Store.Load 会退回默认配置
        }
    }

    /// <summary>迁移后把旧的游戏目录写进配置（仅在用户原本使用默认目录时）。</summary>
    private static void PatchLegacyGameDir(string configFile)
    {
        try
        {
            var legacyGameDir = Path.Combine(LegacyRoot, ".minecraft");
            if (!Directory.Exists(legacyGameDir)) return;

            var json = File.ReadAllText(configFile);
            if (JsonNode.Parse(json) is not JsonObject root) return;
            if (root["settings"] is not JsonObject settings) return;
            if (settings["gameDir"] is JsonValue value
                && value.TryGetValue<string>(out var configured)
                && !string.IsNullOrWhiteSpace(configured))
            {
                return; // 用户自定义过游戏目录，保持原样
            }

            settings["gameDir"] = legacyGameDir;
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(configFile, root.ToJsonString(options));
        }
        catch
        {
            // 配置格式异常时保持原文件，不影响启动
        }
    }
}
