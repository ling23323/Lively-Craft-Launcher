namespace LivelyCraft.Models;

/// <summary>版本清单（version_manifest_v2.json）中的一条版本记录。</summary>
public sealed class VersionSummary
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Url { get; set; } = "";
    public string ReleaseTime { get; set; } = "";

    public override string ToString() => Id;
}

/// <summary>下载/安装进度。Percent 为 0-100，Speed 为字节/秒（未知时为 null）。</summary>
public sealed class InstallProgress
{
    public string Stage { get; set; } = "downloading";
    public string Detail { get; set; } = "";
    public double Percent { get; set; }
    public double? Speed { get; set; }

    public override string ToString() => $"{Stage} {Percent:0.#}% {Detail}";
}
