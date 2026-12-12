using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/* ---------------- 版本 JSON 的数据模型（与 Mojang 官方格式对应） ---------------- */

public sealed class Rule
{
    public string Action { get; set; } = "";
    public OsRule? Os { get; set; }
    public Dictionary<string, bool>? Features { get; set; }
}

public sealed class OsRule
{
    public string? Name { get; set; }
    public string? Arch { get; set; }
    public string? Version { get; set; }
}

public sealed class DownloadArtifact
{
    /// <summary>相对 libraries / assets 根目录的路径（可选，缺失时按 name 推导）。</summary>
    public string? Path { get; set; }
    public string Url { get; set; } = "";
    public string? Sha1 { get; set; }
    public long? Size { get; set; }
}

public sealed class LibraryDownloads
{
    public DownloadArtifact? Artifact { get; set; }
    public Dictionary<string, DownloadArtifact>? Classifiers { get; set; }
}

public sealed class LibraryExtract
{
    public List<string>? Exclude { get; set; }
}

public sealed class Library
{
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public LibraryDownloads? Downloads { get; set; }
    /// <summary>例如 { "windows": "natives-windows-${arch}" }。</summary>
    public Dictionary<string, string>? Natives { get; set; }
    public List<Rule>? Rules { get; set; }
    public LibraryExtract? Extract { get; set; }
}

/// <summary>arguments.game / arguments.jvm 中的一项：字符串或带 rules 的对象。</summary>
[JsonConverter(typeof(ArgumentItemConverter))]
public sealed class ArgumentItem
{
    public List<Rule>? Rules { get; set; }
    public List<string> Values { get; set; } = new();
}

public sealed class VersionArguments
{
    public List<ArgumentItem>? Game { get; set; }
    public List<ArgumentItem>? Jvm { get; set; }
}

public sealed class AssetIndexInfo
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Sha1 { get; set; }
    public long? Size { get; set; }
}

public sealed class VersionDownloads
{
    public DownloadArtifact? Client { get; set; }
    public DownloadArtifact? Server { get; set; }
}

public sealed class JavaVersionInfo
{
    public string? Component { get; set; }
    public int? MajorVersion { get; set; }
}

public sealed class VersionJson
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string MainClass { get; set; } = "";
    public string? Assets { get; set; }
    public AssetIndexInfo? AssetIndex { get; set; }
    public VersionDownloads? Downloads { get; set; }
    public List<Library> Libraries { get; set; } = new();
    public VersionArguments? Arguments { get; set; }
    /// <summary>1.12 及更早版本的参数串（空格分隔）。</summary>
    public string? MinecraftArguments { get; set; }
    public JavaVersionInfo? JavaVersion { get; set; }
    public string? InheritsFrom { get; set; }
    public string? ReleaseTime { get; set; }
}

public sealed class AssetObject
{
    public string Hash { get; set; } = "";
    public long Size { get; set; }
}

public sealed class AssetIndexJson
{
    public Dictionary<string, AssetObject> Objects { get; set; } = new();
}

/// <summary>arguments 里的字符串/对象混排。</summary>
public sealed class ArgumentItemConverter : JsonConverter<ArgumentItem>
{
    public override ArgumentItem Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var item = new ArgumentItem();
        if (reader.TokenType == JsonTokenType.String)
        {
            item.Values.Add(reader.GetString() ?? "");
            return item;
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            {
                item.Rules = JsonSerializer.Deserialize<List<Rule>>(rules.GetRawText(), options);
            }
            if (root.TryGetProperty("value", out var value))
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    item.Values.Add(value.GetString() ?? "");
                }
                else if (value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in value.EnumerateArray())
                    {
                        if (element.ValueKind == JsonValueKind.String) item.Values.Add(element.GetString() ?? "");
                    }
                }
            }
            return item;
        }

        reader.Skip();
        return item;
    }

    public override void Write(Utf8JsonWriter writer, ArgumentItem value, JsonSerializerOptions options)
    {
        if (value.Rules is null || value.Rules.Count == 0)
        {
            if (value.Values.Count == 1) writer.WriteStringValue(value.Values[0]);
            else
            {
                writer.WriteStartArray();
                foreach (var text in value.Values) writer.WriteStringValue(text);
                writer.WriteEndArray();
            }
            return;
        }

        writer.WriteStartObject();
        writer.WritePropertyName("rules");
        JsonSerializer.Serialize(writer, value.Rules, options);
        writer.WritePropertyName("value");
        if (value.Values.Count == 1) writer.WriteStringValue(value.Values[0]);
        else
        {
            writer.WriteStartArray();
            foreach (var text in value.Values) writer.WriteStringValue(text);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }
}

/* ---------------- 客户端 ---------------- */

/// <summary>
/// Mojang 版本元数据客户端：版本清单（30 分钟缓存）、版本 JSON（本地优先 + 元数据缓存 + 下载）、
/// 以及 inheritsFrom 递归合并、rules/参数/classpath 等纯函数工具。
/// </summary>
public sealed class MojangClient
{
    public const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly TimeSpan ManifestTtl = TimeSpan.FromMinutes(30);

    private readonly string _source;
    private readonly string _metaDir;
    private readonly string? _gameDir;

    public MojangClient(string? downloadSource, string metaDir, string? gameDir = null)
    {
        _source = string.IsNullOrWhiteSpace(downloadSource) ? "official" : downloadSource.Trim();
        _metaDir = metaDir;
        _gameDir = gameDir;
    }

    private sealed class ManifestFile
    {
        public List<VersionSummary> Versions { get; set; } = new();
    }

    /// <summary>获取版本清单（默认复用 30 分钟内的磁盘缓存）。</summary>
    public async Task<List<VersionSummary>> GetManifestAsync(bool force = false, CancellationToken ct = default)
    {
        var cacheFile = Path.Combine(_metaDir, "version_manifest_v2.json");
        if (!force)
        {
            var cached = TryReadManifestCache(cacheFile);
            if (cached is not null) return cached;
        }

        var downloader = new Downloader(_source, 1);
        try
        {
            var bytes = await downloader.FetchBytesAsync(ManifestUrl, ct).ConfigureAwait(false);
            var manifest = Deserialize<ManifestFile>(bytes) ?? new ManifestFile();
            if (manifest.Versions.Count == 0) throw new InvalidDataException("版本清单内容为空。");
            WriteFile(cacheFile, bytes);
            return manifest.Versions;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 网络失败时退回过期缓存，保证启动器离线也能显示上次的版本列表
            var stale = TryReadManifestCache(cacheFile, ignoreTtl: true);
            if (stale is not null)
            {
                AppServices.Log($"版本清单下载失败，使用本地缓存：{ex.Message}");
                return stale;
            }
            throw;
        }
    }

    private static List<VersionSummary>? TryReadManifestCache(string file, bool ignoreTtl = false)
    {
        try
        {
            if (!File.Exists(file)) return null;
            if (!ignoreTtl && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > ManifestTtl) return null;
            var bytes = File.ReadAllBytes(file);
            return Deserialize<ManifestFile>(bytes)?.Versions is { Count: > 0 } versions ? versions : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>获取合并后的版本 JSON（处理 inheritsFrom 继承链）。</summary>
    public async Task<VersionJson> GetVersionJsonAsync(string id, CancellationToken ct = default)
    {
        var safeId = RequireSafeVersionId(id);
        var json = await GetVersionJsonCoreAsync(safeId, new HashSet<string>(StringComparer.OrdinalIgnoreCase), ct)
            .ConfigureAwait(false);
        if (string.IsNullOrEmpty(json.Id)) json.Id = safeId;
        return json;
    }

    private async Task<VersionJson> GetVersionJsonCoreAsync(string id, HashSet<string> seen, CancellationToken ct)
    {
        var safeId = RequireSafeVersionId(id);
        if (!seen.Add(safeId)) throw new InvalidOperationException($"版本继承出现循环：{safeId}");

        var json = await LoadRawVersionJsonAsync(safeId, ct).ConfigureAwait(false);
        // 继承来的父版本号也要先规范化+校验，之后才会用于拼本地路径
        var parentId = (json.InheritsFrom ?? "").Trim();
        if (parentId.Length > 0)
        {
            json.InheritsFrom = parentId;
            var parent = await GetVersionJsonCoreAsync(parentId, seen, ct).ConfigureAwait(false);
            json = Merge(parent, json);
        }
        return json;
    }

    /// <summary>读取未合并的版本 JSON：本地 versions 目录优先，其次元数据缓存，最后从网络下载。</summary>
    private async Task<VersionJson> LoadRawVersionJsonAsync(string id, CancellationToken ct)
    {
        var safeId = RequireSafeVersionId(id);
        if (!string.IsNullOrWhiteSpace(_gameDir))
        {
            var localPath = Path.Combine(_gameDir!, "versions", safeId, safeId + ".json");
            var local = ReadJson<VersionJson>(localPath);
            if (local is not null) return local;
        }

        var cacheFile = Path.Combine(_metaDir, $"version-{safeId}.json");
        var cached = ReadJson<VersionJson>(cacheFile);
        if (cached is not null) return cached;

        var manifest = await GetManifestAsync(false, ct).ConfigureAwait(false);
        var summary = manifest.FirstOrDefault(v => string.Equals(v.Id, safeId, StringComparison.OrdinalIgnoreCase));
        if (summary is null)
        {
            throw new FileNotFoundException(
                $"在版本清单中找不到版本 {safeId}。如果这是加载器版本，请先安装对应的加载器。");
        }

        var downloader = new Downloader(_source, 1);
        var bytes = await downloader.FetchBytesAsync(summary.Url, ct).ConfigureAwait(false);
        var json = Deserialize<VersionJson>(bytes)
                   ?? throw new InvalidDataException($"版本 {safeId} 的 JSON 无法解析。");
        if (string.IsNullOrEmpty(json.Id)) json.Id = safeId;
        WriteFile(cacheFile, bytes);
        return json;
    }

    /// <summary>沿 inheritsFrom 链找到最底层的原始版本 id（客户端 jar 存放在该版本目录下）。</summary>
    public async Task<string> GetBaseVersionIdAsync(string id, CancellationToken ct = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = RequireSafeVersionId(id);
        while (true)
        {
            if (!seen.Add(current)) throw new InvalidOperationException($"版本继承出现循环：{id}");
            var json = await LoadRawVersionJsonAsync(current, ct).ConfigureAwait(false);
            var parentId = (json.InheritsFrom ?? "").Trim();
            if (parentId.Length == 0) return current;
            current = RequireSafeVersionId(parentId);
        }
    }

    /// <summary>
    /// 校验版本号可以安全用作目录/文件名；不合法时抛出可读错误，避免被拼进任意路径。
    /// </summary>
    private static string RequireSafeVersionId(string? id)
    {
        var text = (id ?? "").Trim();
        if (!Paths.IsSafeVersionId(text))
        {
            throw new InvalidDataException($"版本号「{text}」包含非法字符，已停止读取该版本的配置文件。");
        }
        return text;
    }

    /// <summary>子版本覆盖父版本：libraries 追加、arguments 拼接、其余字段子优先。</summary>
    public static VersionJson Merge(VersionJson parent, VersionJson child)
    {
        var merged = new VersionJson
        {
            Id = string.IsNullOrEmpty(child.Id) ? parent.Id : child.Id,
            Type = Pick(child.Type, parent.Type),
            MainClass = Pick(child.MainClass, parent.MainClass),
            Assets = child.Assets ?? parent.Assets,
            AssetIndex = child.AssetIndex ?? parent.AssetIndex,
            Downloads = MergeDownloads(parent.Downloads, child.Downloads),
            Libraries = new List<Library>(parent.Libraries.Concat(child.Libraries)),
            Arguments = MergeArguments(parent.Arguments, child.Arguments),
            MinecraftArguments = child.MinecraftArguments ?? parent.MinecraftArguments,
            JavaVersion = child.JavaVersion ?? parent.JavaVersion,
            ReleaseTime = child.ReleaseTime ?? parent.ReleaseTime,
            InheritsFrom = null,
        };

        // 合并后 arguments 若为空则清空，避免调用方误判
        if (merged.Arguments is { Game: null or { Count: 0 }, Jvm: null or { Count: 0 } })
        {
            merged.Arguments = null;
        }
        return merged;
    }

    private static string Pick(string? preferred, string? fallback)
        => string.IsNullOrEmpty(preferred) ? fallback ?? "" : preferred;

    private static VersionDownloads? MergeDownloads(VersionDownloads? parent, VersionDownloads? child)
    {
        if (parent is null) return child;
        if (child is null) return parent;
        return new VersionDownloads
        {
            Client = child.Client ?? parent.Client,
            Server = child.Server ?? parent.Server,
        };
    }

    private static VersionArguments? MergeArguments(VersionArguments? parent, VersionArguments? child)
    {
        if (parent is null && child is null) return null;
        var game = new List<ArgumentItem>();
        var jvm = new List<ArgumentItem>();
        if (parent?.Game is not null) game.AddRange(parent.Game);
        if (child?.Game is not null) game.AddRange(child.Game);
        if (parent?.Jvm is not null) jvm.AddRange(parent.Jvm);
        if (child?.Jvm is not null) jvm.AddRange(child.Jvm);
        return new VersionArguments
        {
            Game = game.Count > 0 ? game : null,
            Jvm = jvm.Count > 0 ? jvm : null,
        };
    }

    /* ---------------- 平台与规则 ---------------- */

    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    public static bool IsArm64 => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    public static string CurrentOs()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "windows";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "osx";
        return "linux";
    }

    /// <summary>当前处理器架构标识，与官方版本 JSON 规则里的 os.arch 对应（x86 / x86_64 / arm64）。</summary>
    private static string CurrentArch() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X64 => "x86_64",
        Architecture.X86 => "x86",
        var other => other.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// 规则里的 os.arch 与当前架构是否匹配：官方用 x86 / x86_64 / arm64，部分版本用 amd64 表示 x86_64。
    /// 必须整体匹配 token，不能做子串匹配（否则 "arm64".Contains("64") 会让 x64 误匹配上 arm64 规则）。
    /// </summary>
    private static bool ArchAllows(string ruleArch)
    {
        var current = CurrentArch();
        foreach (var raw in ruleArch.Split(new[] { ' ', ',', '|' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim();
            if (token.Equals("amd64", StringComparison.OrdinalIgnoreCase)) token = "x86_64";
            if (token.Equals(current, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>规则匹配：与官方启动器一致，后匹配的规则覆盖前面的结果。</summary>
    public static bool RuleAllows(IReadOnlyList<Rule>? rules, IReadOnlyDictionary<string, bool>? features = null)
    {
        if (rules is null || rules.Count == 0) return true;
        var allowed = false;
        foreach (var rule in rules)
        {
            var matches = true;
            if (rule.Os is not null)
            {
                if (!string.IsNullOrEmpty(rule.Os.Name)
                    && !string.Equals(rule.Os.Name, CurrentOs(), StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                }
                if (!string.IsNullOrEmpty(rule.Os.Arch) && !ArchAllows(rule.Os.Arch!))
                {
                    matches = false;
                }
            }
            if (rule.Features is not null)
            {
                foreach (var (key, value) in rule.Features)
                {
                    var actual = features is not null && features.TryGetValue(key, out var flag) && flag;
                    if (actual != value) matches = false;
                }
            }
            if (matches) allowed = string.Equals(rule.Action, "allow", StringComparison.OrdinalIgnoreCase);
        }
        return allowed;
    }

    /// <summary>group:artifact:version[:classifier] → libraries 下的相对路径。</summary>
    public static string LibraryPathFromName(string name)
    {
        var parts = name.Split(':');
        var group = parts.Length > 0 ? parts[0] : "";
        var artifact = parts.Length > 1 ? parts[1] : "";
        var version = parts.Length > 2 ? parts[2] : "";
        var classifier = parts.Length > 3 ? parts[3] : "";
        var file = $"{artifact}-{version}{(string.IsNullOrEmpty(classifier) ? "" : "-" + classifier)}.jar";
        return $"{group.Replace('.', '/')}/{artifact}/{version}/{file}";
    }

    /// <summary>取旧版 libraries[].natives 中 windows 对应的 classifier（替换 ${arch}）。</summary>
    public static string? NativeKeyForWindows(Library library)
    {
        if (library.Natives is null) return null;
        if (!library.Natives.TryGetValue("windows", out var key) || string.IsNullOrEmpty(key)) return null;
        return key.Replace("${arch}", IsArm64 ? "arm64" : "64", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>1.19+ 独立 natives 库应匹配的 classifier（按架构只选一个）。</summary>
    public static string WantedNativeClassifier => IsArm64 ? "natives-windows-arm64" : "natives-windows";

    /* ---------------- JSON 工具 ---------------- */

    public static T? Deserialize<T>(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    public static T? ReadJson<T>(string file) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void WriteFile(string file, byte[] bytes)
    {
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = $"{file}.tmp-{Guid.NewGuid().ToString("N")[..8]}";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex)
        {
            AppServices.Log($"写入文件失败 {file}：{ex.Message}");
        }
    }

    public static void WriteJson<T>(string file, T value)
    {
        try
        {
            WriteFile(file, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
        }
        catch (Exception ex)
        {
            AppServices.Log($"写入 JSON 失败 {file}：{ex.Message}");
        }
    }
}
