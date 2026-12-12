namespace LivelyCraft.Models;

/// <summary>社区资源的一个可用版本（Modrinth / CurseForge 统一模型）。</summary>
public sealed class ResourceVersion
{
    /// <summary>版本 ID（Modrinth version id / CurseForge file id）。</summary>
    public string VersionId { get; set; } = "";
    public string Name { get; set; } = "";
    public string VersionNumber { get; set; } = "";
    /// <summary>release / beta / alpha。</summary>
    public string VersionType { get; set; } = "release";
    public string FileName { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public long? FileSize { get; set; }
    public string? Sha1 { get; set; }
    public List<string> GameVersions { get; set; } = new();
    public List<string> Loaders { get; set; } = new();
    public List<ResourceDependency> Dependencies { get; set; } = new();
    /// <summary>ISO 时间或 Unix 毫秒字符串（按来源不同）。</summary>
    public string DatePublished { get; set; } = "";
    public long Downloads { get; set; }
    public string Source { get; set; } = "modrinth";
    public string? Changelog { get; set; }

    public string TypeLabel => VersionType switch
    {
        "beta" => "测试版",
        "alpha" => "预览版",
        _ => "正式版",
    };

    public string GameVersionsText => GameVersions.Count == 0
        ? "版本未知"
        : string.Join("、", GameVersions.Take(5)) + (GameVersions.Count > 5 ? "…" : "");

    public string LoadersText => Loaders.Count == 0 ? "通用" : string.Join(" / ", Loaders);

    public string DateText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(DatePublished)) return "";
            if (DateTimeOffset.TryParse(DatePublished, out var date)) return date.LocalDateTime.ToString("yyyy-MM-dd");
            return DatePublished.Length > 10 ? DatePublished[..10] : DatePublished;
        }
    }

    public string SizeText => FileSize is not > 0
        ? ""
        : FileSize.Value > 1024 * 1024
            ? $"{FileSize.Value / 1024.0 / 1024.0:0.0} MB"
            : $"{FileSize.Value / 1024.0:0} KB";

    public string DependencyText => Dependencies.Count == 0
        ? "无必需前置"
        : string.Join("、", Dependencies.Select(dependency => dependency.DisplayName));

    public override string ToString() => string.IsNullOrWhiteSpace(VersionNumber) ? Name : VersionNumber;
}

/// <summary>版本依赖项。</summary>
public sealed class ResourceDependency
{
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string VersionId { get; set; } = "";
    public string Source { get; set; } = "modrinth";
    public bool Required { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"项目 {ProjectId}" : Name;
    public override string ToString() => DisplayName;
}
