using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.ViewModels;

/// <summary>资源搜索页「类型」下拉中的一项；IsGroupHeader 为 true 时是分组标题（只展示、不可选）。</summary>
public sealed class SearchCategoryOption
{
    public string Label { get; init; } = "全部";

    /// <summary>分组标题项：下拉里的小字标题，点击无效、不参与搜索。</summary>
    public bool IsGroupHeader { get; init; }

    /// <summary>服务端 categories: facet 使用的 slug（同一数组内为 OR 关系）；为空时退化为前端过滤。</summary>
    public IReadOnlyList<string> FacetSlugs { get; init; } = Array.Empty<string>();

    /// <summary>前端过滤时匹配的 slug（分类列表不包含时用关键词兜底）。</summary>
    public IReadOnlyList<string> MatchSlugs { get; init; } = Array.Empty<string>();

    /// <summary>前端兜底关键词（标题 / 描述包含即命中，主要用于 Modrinth 没有对应分类的选项）。</summary>
    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();

    /// <summary>CurseForge 分类 id（来自官方 categories 接口）；为空表示不是 CurseForge 分类项。</summary>
    public int? CurseForgeCategoryId { get; init; }

    public bool HasClientFilter => MatchSlugs.Count > 0 || Keywords.Count > 0;

    /// <summary>是否已映射到 Modrinth 分类（映射到的交给 facets，映射不到的在前端过滤）。</summary>
    public bool IsMapped => FacetSlugs.Count > 0;

    public override string ToString() => Label;
}

/// <summary>
/// 资源页「版本筛选」下拉中的一项：分组标题 / 全部版本 / 具体游戏版本 / 按输入值筛选。
/// 版本列表按 PCL2 风格组织：已安装 → 常用 → 全部版本，并带 已安装 / 常用 / 最新 / 当前 / 目标 标签。
/// </summary>
public sealed class VersionFilterOption : PageVmBase
{
    /// <summary>筛选值：空串表示「全部版本」，其余为游戏版本号。</summary>
    public string Value { get; init; } = "";

    public string Label { get; init; } = "";

    /// <summary>分组标题项：只用于展示，不可选中、不参与搜索。</summary>
    public bool IsGroupHeader { get; init; }

    /// <summary>按输入值筛选的兜底项（不在版本清单里也可以筛选）。</summary>
    public bool IsCustom { get; init; }

    /// <summary>主标签文字与配色（green / blue / accent / purple / red）。</summary>
    public string Tag { get; init; } = "";
    public string TagKind { get; init; } = "";

    /// <summary>次标签（当前 / 目标 / 最新 等）与配色。</summary>
    public string ExtraTag { get; init; } = "";
    public string ExtraTagKind { get; init; } = "";

    /// <summary>第二行说明：已安装到哪些版本、正式版 / 快照与发布日期等。</summary>
    public string Description { get; init; } = "";

    public bool HasTag => Tag.Length > 0;
    public bool HasExtraTag => ExtraTag.Length > 0;
    public bool HasAnyTag => HasTag || HasExtraTag;
    public bool HasDescription => Description.Length > 0;

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public override string ToString() => Label;
}

/// <summary>把实例加载器标识（fabric / forge / neoforge …）转成界面文案（Fabric / Forge / NeoForge …）。</summary>
public sealed class LoaderLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => PageUi.LoaderLabel(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>资源搜索结果中的一项。</summary>
public sealed class ProjectRow : PageVmBase
{
    private bool _isInstalling;
    private string _statusText = "";
    /// <summary>版本号 → 清单顺序（越小越新）；用于把项目支持的游戏版本按从新到旧展示。</summary>
    private IReadOnlyDictionary<string, int>? _versionRank;
    /// <summary>当前「安装到」目标版本的信息：用于兼容标签与安装提示。</summary>
    private string _targetName = "";
    private string _targetVersion = "";
    private string _targetLoader = "";

    public ProjectRow(ModrinthProject project, string pageKind, IReadOnlyDictionary<string, int>? versionRank = null)
    {
        Project = project;
        Kind = string.IsNullOrWhiteSpace(project.ProjectType) ? pageKind : project.ProjectType;
        _versionRank = versionRank;
    }

    public ModrinthProject Project { get; }

    /// <summary>该项目实际的 Modrinth 类型（mod / modpack / resourcepack / shader / datapack）。</summary>
    public string Kind { get; }

    public string Title => string.IsNullOrWhiteSpace(Project.Title) ? Project.Slug : Project.Title;

    public string Description => string.IsNullOrWhiteSpace(Project.Description) ? "暂无描述" : Project.Description;

    public string DownloadsText => PageUi.FormatDownloads(Project.Downloads);

    public ImageSource? Icon => PageImages.LoadRemote(Project.IconUrl);

    public string Initial => Title.Length > 0 ? Title[..1].ToUpperInvariant() : "?";

    public string TypeText => Kind switch
    {
        "mod" => "模组",
        "modpack" => "整合包",
        "resourcepack" => "资源包",
        "shader" => "光影",
        "datapack" => "数据包",
        _ => "资源",
    };

    /// <summary>第二行标签：版本。</summary>
    public string VersionText
    {
        get
        {
            var versions = Project.GameVersions;
            if (versions is null || versions.Count == 0) return "版本未知";
            var latest = versions[^1];
            return versions.Count == 1 ? latest : $"{latest} 等 {versions.Count} 个版本";
        }
    }

    /// <summary>第二行标签：项目支持哪些游戏版本（从新到旧，最多展示前两个 + 总数；完整列表在 ToolTip 里）。</summary>
    public string SupportedVersionsText
    {
        get
        {
            var versions = OrderedGameVersions();
            if (versions.Count == 0) return "支持版本未知";
            if (versions.Count == 1) return $"支持 {versions[0]}";
            if (versions.Count == 2) return $"支持 {versions[0]}、{versions[1]}";
            return $"支持 {versions[0]}、{versions[1]} 等 {versions.Count} 个版本";
        }
    }

    public string SupportedVersionsToolTip
    {
        get
        {
            var versions = OrderedGameVersions();
            return versions.Count == 0
                ? "项目没有返回支持的游戏版本信息。"
                : $"项目支持的游戏版本（{versions.Count} 个，从新到旧）：\n" + CompactList(versions, 36);
        }
    }

    /// <summary>第二行标签：项目支持哪些加载器（资源包 / 光影 / 数据包与加载器无关，显示固定说明）。</summary>
    public string LoaderText
    {
        get
        {
            var labels = Project.Loaders
                .Where(loader => !string.IsNullOrWhiteSpace(loader))
                .Select(PageUi.LoaderLabel)
                .Where(label => !string.IsNullOrWhiteSpace(label))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (labels.Count > 0) return string.Join(" / ", labels);
            return Kind switch
            {
                "resourcepack" => "通用（任意加载器）",
                "shader" => "Iris / OptiFine",
                "datapack" => "数据包（任意加载器）",
                "modpack" => "整合包自带加载器",
                _ => "加载器未知",
            };
        }
    }

    public string LoaderToolTip => Kind switch
    {
        "resourcepack" => "资源包与加载器无关，任意加载器（含原版）都可以使用。",
        "shader" => "光影需要 Iris 或 OptiFine 加载；实际可用性以项目提供的版本文件为准。",
        "datapack" => "数据包与加载器无关；原版数据包按存档生效，下载后可在「游戏 → 单人存档 → 右键 → 数据包…」导入到世界。",
        "modpack" => "项目支持的加载器；整合包会安装到所选版本目录，请让「安装到」的版本与其匹配。",
        _ => "项目支持的加载器；安装时会按目标版本的加载器筛选文件。",
    };

    /// <summary>安装按钮提示：明确安装前会弹窗确认目标版本，并显示当前默认目标。</summary>
    public string InstallButtonToolTip => _targetName.Length > 0
        ? $"安装前会弹窗确认目标版本（默认选中「{_targetName}」）"
        : "安装前会弹窗选择要安装到的版本";

    /// <summary>是否显示与「安装到」目标版本的兼容标签（未选目标时隐藏）。</summary>
    public bool HasCompat => CompatText.Length > 0;

    /// <summary>兼容结论配色：ok（绿）/ warn（红）/ 空（信息不足或未选目标）。</summary>
    public string CompatKind => _targetName.Length == 0 ? "" : EvaluateCompatibility().Kind;

    /// <summary>兼容结论文字：兼容目标 / 目标版本可能不兼容 / 目标加载器不匹配 / 目标版本/加载器不匹配。</summary>
    public string CompatText => _targetName.Length == 0 ? "" : EvaluateCompatibility().Text;

    public string CompatToolTip
    {
        get
        {
            if (_targetName.Length == 0) return "";
            var (_, _, verdict) = EvaluateCompatibility();
            var targetMeta = string.Join(" · ", new[] { _targetVersion, PageUi.LoaderLabel(_targetLoader) }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            var versions = OrderedGameVersions();
            var versionSummary = versions.Count == 0 ? "未知" : CompactList(versions, 12);
            var lines = new List<string>
            {
                $"当前目标：「{_targetName}」{(targetMeta.Length > 0 ? $"（{targetMeta}）" : "")}",
                verdict,
                $"项目支持版本：{versionSummary}",
                $"项目支持加载器：{LoaderText}",
            };
            return string.Join("\n", lines.Where(line => !string.IsNullOrWhiteSpace(line)));
        }
    }

    /// <summary>设置「安装到」目标版本：更新兼容标签与安装提示。</summary>
    public void SetTarget(Instance? instance)
    {
        var version = (instance?.Version ?? "").Trim();
        var loader = (instance?.Loader ?? "").Trim();
        var name = instance is null ? "" : PageUi.InstanceDisplayName(instance, includeLoader: true);
        if (string.Equals(version, _targetVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(loader, _targetLoader, StringComparison.OrdinalIgnoreCase)
            && string.Equals(name, _targetName, StringComparison.Ordinal))
        {
            return;
        }
        _targetVersion = version;
        _targetLoader = loader;
        _targetName = name;
        Notify(nameof(CompatKind), nameof(CompatText), nameof(HasCompat), nameof(CompatToolTip),
            nameof(InstallButtonToolTip));
    }

    /// <summary>版本清单加载完成后更新版本排序（「支持版本」按清单新到旧展示，兼容判断不依赖顺序）。</summary>
    public void ApplyVersionRank(IReadOnlyDictionary<string, int>? versionRank)
    {
        _versionRank = versionRank;
        Notify(nameof(SupportedVersionsText), nameof(SupportedVersionsToolTip),
            nameof(CompatKind), nameof(CompatText), nameof(HasCompat), nameof(CompatToolTip));
    }

    /// <summary>项目支持的游戏版本：优先按版本清单顺序（新→旧），清单未加载时退回接口顺序的倒序。</summary>
    private List<string> OrderedGameVersions()
    {
        var versions = (Project.GameVersions ?? new List<string>())
            .Where(version => !string.IsNullOrWhiteSpace(version))
            .Select(version => version.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (versions.Count <= 1) return versions;
        if (_versionRank is { Count: > 0 })
        {
            return versions
                .OrderBy(version => _versionRank.TryGetValue(version, out var rank) ? rank : int.MaxValue)
                .ToList();
        }
        // 旧逻辑假设搜索接口按从旧到新返回，最后一个视为最新。
        versions.Reverse();
        return versions;
    }

    /// <summary>
    /// 判断项目与「安装到」目标版本是否兼容：
    /// 游戏版本按项目返回的 GameVersions 判断；模组 / 整合包额外按 Loaders 判断加载器；
    /// 资源包、光影、数据包与加载器无关，只判断游戏版本。信息缺失时不下「不兼容」结论。
    /// </summary>
    private (string Kind, string Text, string Verdict) EvaluateCompatibility()
    {
        if (_targetName.Length == 0) return ("", "", "");
        var versions = OrderedGameVersions();
        var versionKnown = versions.Count > 0 && _targetVersion.Length > 0;
        var versionOk = !versionKnown
                        || versions.Any(version => string.Equals(version, _targetVersion, StringComparison.OrdinalIgnoreCase));

        var loaderRelevant = Kind is "mod" or "modpack";
        var loaders = (Project.Loaders ?? new List<string>())
            .Where(loader => !string.IsNullOrWhiteSpace(loader))
            .Select(loader => loader.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var loaderKnown = loaderRelevant && loaders.Count > 0 && _targetLoader.Length > 0;
        var loaderOk = !loaderKnown
                       || loaders.Any(loader => string.Equals(loader, _targetLoader, StringComparison.OrdinalIgnoreCase));

        var versionMismatch = versionKnown && !versionOk;
        var loaderMismatch = loaderKnown && !loaderOk;
        if (!versionMismatch && !loaderMismatch)
        {
            if (!versionKnown && !loaderKnown) return ("", "", "");
            var verdict = versionKnown && loaderKnown
                ? "项目支持所选目标版本与加载器。"
                : versionKnown
                    ? "项目支持所选目标版本。"
                    : "项目支持所选目标加载器。";
            return ("ok", "兼容目标", verdict);
        }
        if (versionMismatch && loaderMismatch)
        {
            return ("warn", "目标版本/加载器不匹配",
                $"项目返回的版本列表里没有 {_targetVersion}，加载器列表里也没有 {PageUi.LoaderLabel(_targetLoader)}；"
                + "安装时可能找不到适配文件。");
        }
        if (versionMismatch)
        {
            return ("warn", "目标版本可能不兼容",
                $"项目返回的版本列表里没有 {_targetVersion}；安装时可能找不到适配文件。");
        }
        return ("warn", "目标加载器不匹配",
            $"项目返回的加载器列表里没有 {PageUi.LoaderLabel(_targetLoader)}；安装时可能找不到适配文件。");
    }

    /// <summary>把版本列表压缩成一行（超出数量用「等 N 个」省略），用于兼容提示。</summary>
    private static string CompactList(IReadOnlyList<string> values, int take)
        => values.Count <= take
            ? string.Join("、", values)
            : string.Join("、", values.Take(take)) + $" 等 {values.Count} 个";

    /// <summary>第二行标签：更新时间（date_modified）。</summary>
    public string UpdatedText => FormatUpdated(Project.UpdatedAt);

    /// <summary>第二行标签：来源图标文字。</summary>
    public string SourceText => IsCurseForge ? "CurseForge" : "Modrinth";

    /// <summary>第二行标签：来源图标字母。</summary>
    public string SourceLetter => IsCurseForge ? "C" : "M";

    public bool IsCurseForge => string.Equals(Project.Source, "curseforge", StringComparison.OrdinalIgnoreCase);

    /// <summary>图标左上角叠加的风格标签（原版风 / 幻想风 / 写实 …；识别不到时退回类型名）。</summary>
    public string StyleTag => ResolveStyleTag().Label;

    /// <summary>风格标签配色：accent / blue / green / purple。</summary>
    public string StyleTagKind => ResolveStyleTag().Kind;

    public bool HasStyleTag => StyleTag.Length > 0;

    private (string Label, string Kind) ResolveStyleTag()
    {
        foreach (var category in Project.Categories)
        {
            if (StyleTags.TryGetValue(category, out var style)) return style;
        }
        return Kind switch
        {
            "mod" => ("模组", "accent"),
            "modpack" => ("整合包", "purple"),
            "resourcepack" => ("资源包", "green"),
            "shader" => ("光影", "blue"),
            "datapack" => ("数据包", "accent"),
            _ => ("资源", "accent"),
        };
    }

    /// <summary>Modrinth 分类 → 左上角风格标签 / 配色。</summary>
    private static readonly Dictionary<string, (string Label, string Kind)> StyleTags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vanilla-like"] = ("原版风", "blue"),
        ["fantasy"] = ("幻想风", "purple"),
        ["realistic"] = ("写实风", "green"),
        ["semi-realistic"] = ("半写实", "green"),
        ["cartoon"] = ("卡通风", "accent"),
        ["simplistic"] = ("简约", "blue"),
        ["themed"] = ("主题风", "purple"),
        ["cursed"] = ("诅咒", "purple"),
        ["combat"] = ("战斗", "accent"),
        ["decoration"] = ("装饰", "green"),
        ["modded"] = ("模组向", "blue"),
        ["tweaks"] = ("微调", "blue"),
        ["utility"] = ("实用", "green"),
        ["optimization"] = ("优化", "green"),
        ["technology"] = ("科技", "blue"),
        ["magic"] = ("魔法", "purple"),
        ["adventure"] = ("冒险", "accent"),
        ["colored-lighting"] = ("彩色光照", "purple"),
        ["pbr"] = ("PBR", "green"),
        ["reflections"] = ("反射", "blue"),
        ["path-tracing"] = ("路径追踪", "purple"),
        ["atmosphere"] = ("氛围", "blue"),
    };

    private static string FormatUpdated(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "更新时间未知";
        if (!DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return "更新时间未知";
        var days = (DateTimeOffset.Now.Date - time.ToLocalTime().Date).Days;
        return days switch
        {
            <= 0 => "今天更新",
            1 => "昨天更新",
            < 30 => $"{days} 天前更新",
            < 365 => $"{Math.Max(1, days / 30)} 个月前更新",
            _ => time.ToLocalTime().ToString("yyyy-MM-dd"),
        };
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        set
        {
            if (!Set(ref _isInstalling, value)) return;
            Notify(nameof(InstallButtonText), nameof(CanInstall));
        }
    }

    public bool CanInstall => !IsInstalling;

    public string InstallButtonText => IsInstalling ? "安装中…" : "安装";

    public string StatusText
    {
        get => _statusText;
        set { if (Set(ref _statusText, value)) Notify(nameof(HasStatus)); }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);
}

/// <summary>本地资源包 / 光影导入结果：HasProblems 决定 Toast 用警告还是成功样式。</summary>
public sealed record LocalPackImportResult(bool HasProblems, string ToastText);

/// <summary>资源页（Modrinth / CurseForge 搜索与安装）；来源在各下载页之间同步，类型分类按来源切换。</summary>
public sealed class ResourcesViewModel : PageVmBase
{
    public const string VersionAllLabel = "全部版本";
    public const string SourceAll = "全部";
    public const string SourceCurseForge = "CurseForge";
    public const string SourceModrinth = "Modrinth";

    /// <summary>常用版本：版本列表里优先展示（PCL2 风格）；即使版本清单没加载到也仍然可选。</summary>
    private static readonly string[] CommonVersions =
    {
        "1.20.1", "1.21.1", "1.21.4", "1.21.11", "1.20.4", "1.19.2", "1.18.2", "1.16.5", "1.12.2", "1.7.10",
    };

    /// <summary>版本清单（按清单顺序，新版本在前）：用于「全部版本」分组、「最新」标签与支持版本排序。</summary>
    private readonly List<VersionSummary> _manifestVersions = new();

    /// <summary>版本号 → 清单顺序（越小越新）；搜索结果里的项目支持版本据此从新到旧展示。</summary>
    private Dictionary<string, int> _versionRank = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>版本清单里最新正式版 / 最新快照的版本号（版本下拉的「最新」「最新快照」标签用）。</summary>
    private string _latestReleaseId = "";
    private string _latestSnapshotId = "";

    /// <summary>是否正在拉取版本清单，避免重复请求。</summary>
    private bool _manifestLoading;

    /// <summary>版本清单加载失败 / 为空时的提示（显示在版本下拉里，不阻塞页面）。</summary>
    private string _versionManifestHint = "";

    /// <summary>
    /// 全局来源变化：任一下载页切换来源（全部 / CurseForge / Modrinth）后广播，其它已缓存的资源页据此同步。
    /// 订阅生命周期：ResourcesViewModel 由 Shell 的页面缓存持有、应用生命周期内常驻（最多 5 个资源页），
    /// 所以这里不主动退订；接收方只同步 UI、重建分类并在需要时重搜，不再写回设置或二次广播，避免递归。
    /// </summary>
    public static event Action<string>? SourceChanged;

    /// <summary>
    /// 拉取完整版本清单并重建版本下拉：已安装 / 常用 / 全部版本分组，支持搜索与「最新」标签。
    /// 拉取失败不阻塞页面：仍显示已安装 / 常用版本，也可以直接输入版本号筛选。
    /// </summary>
    private async Task LoadManifestVersionsAsync()
    {
        if (_manifestLoading) return;
        _manifestLoading = true;
        try
        {
            var versions = await AppServices.Launcher.GetVersionsAsync("all").ConfigureAwait(true);
            _manifestVersions.Clear();
            foreach (var version in versions)
            {
                if (!string.IsNullOrWhiteSpace(version.Id)) _manifestVersions.Add(version);
            }
            RebuildVersionRank();
            // 已有搜索结果时，版本清单通常比搜索慢一步回来：把「支持版本」按新清单顺序重排。
            foreach (var row in Projects) row.ApplyVersionRank(_versionRank);
            if (_manifestVersions.Count == 0) _versionManifestHint = "没有取到版本清单，可直接输入版本号筛选。";
            else _versionManifestHint = "";
        }
        catch (Exception ex)
        {
            _versionManifestHint = "版本清单加载失败：仍可选择已安装 / 常用版本，或直接在搜索框输入版本号筛选。";
            AppServices.Log("加载资源页版本列表失败：" + ex.Message);
        }
        finally
        {
            _manifestLoading = false;
            RebuildVersionOptions();
        }
    }

    /// <summary>根据版本清单重建「版本号 → 顺序」索引（清单顺序为新→旧）。</summary>
    private void RebuildVersionRank()
    {
        _versionRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < _manifestVersions.Count; index++)
        {
            var id = (_manifestVersions[index].Id ?? "").Trim();
            if (id.Length > 0 && !_versionRank.ContainsKey(id)) _versionRank[id] = index;
        }
        _latestReleaseId = (_manifestVersions
            .FirstOrDefault(item => string.Equals(item.Type, "release", StringComparison.OrdinalIgnoreCase))?.Id ?? "").Trim();
        _latestSnapshotId = (_manifestVersions
            .FirstOrDefault(item => string.Equals(item.Type, "snapshot", StringComparison.OrdinalIgnoreCase))?.Id ?? "").Trim();
    }

    private readonly Store _store;
    /// <summary>安装互斥：同一时间只允许一个资源安装，避免并发写同一版本。</summary>
    private int _installGate;
    private readonly string _sub;

    private string _query = "";
    private string _versionFilter = VersionAllLabel;
    private string _versionSearchText = "";
    private VersionFilterOption? _selectedVersionOption;
    /// <summary>版本筛选在搜索加载期间被修改过：等本次搜索结束后按新条件补搜一次。</summary>
    private bool _versionSearchPending;
    private string _selectedSource = SourceAll;
    private SearchCategoryOption? _selectedCategory;
    private bool _isLoading;
    private bool _hasSearched;
    /// <summary>来源变化计数：搜索期间来源又变了的话，这一次的结果已过时，结束后要按新来源再搜一次。</summary>
    private int _searchVersion;
    private bool _isImportingModPack;
    private string _errorText = "";
    private string _statusText = "";
    private string _categoryHintText = "";
    /// <summary>分类列表加载失败时的提示（与搜索产生的提示一起显示在结果区）。</summary>
    private string _categoryLoadHint = "";
    private Instance? _selectedInstance;
    private ProjectRow? _selectedProject;

    public ResourcesViewModel(Store store, string sub)
    {
        _store = store;
        _sub = string.IsNullOrWhiteSpace(sub) ? "mod" : sub;
        _ = LoadManifestVersionsAsync();
        Kind = _sub switch
        {
            "modpack" => "modpack",
            "resourcepack" => "resourcepack",
            "shader" => "shader",
            "datapack" => "datapack",
            "world" => "",
            _ => "mod",
        };
        // 新页面仍以「设置 → 下载 → 资源平台」为初始来源；页面里切换来源会写回设置并广播给其它下载页。
        _selectedSource = NormalizeSource(store.Settings.ResourcePlatform);
        // 其它下载页切换来源时同步本页（订阅生命周期见 SourceChanged 的注释）。
        SourceChanged += OnGlobalSourceChanged;
        // 分类选项按来源生成：CurseForge 分类要请求官方接口，这里异步加载（先给「全部」）。
        _ = RebuildCategoryOptionsAsync();
        ReloadInstances();
        RebuildVersionOptions();
    }

    public ObservableCollection<ProjectRow> Projects { get; } = new();

    /// <summary>兼容旧接口的版本筛选字符串列表（界面已改用 <see cref="VersionFilterOptions"/>）。</summary>
    public ObservableCollection<string> VersionOptions { get; } = new();

    /// <summary>
    /// 版本筛选下拉的数据源：分组标题（已安装 / 常用版本 / 全部版本）+ 全部版本 / 具体版本 / 按输入值筛选。
    /// 列表由 <see cref="RebuildVersionOptions"/> 重建，虚拟化列表可承载数百个版本。
    /// </summary>
    public ObservableCollection<VersionFilterOption> VersionFilterOptions { get; } = new();

    /// <summary>类型下拉：按当前资源类型生成不同选项；带分组标题（标题项不可选）。</summary>
    public ObservableCollection<SearchCategoryOption> CategoryOptions { get; } = new();

    /// <summary>Modrinth 的资源类型；world 暂不支持。</summary>
    public string Kind { get; }

    public bool IsSupported => Kind.Length > 0;

    /// <summary>整合包页在搜索按钮旁额外显示「安装已有整合包」。</summary>
    public bool ShowImportModPack => Kind == "modpack";

    public string Title => _sub switch
    {
        "mod" => "模组",
        "modpack" => "整合包",
        "resourcepack" => "资源包",
        "shader" => "光影",
        "datapack" => "数据包",
        "world" => "世界",
        _ => "资源",
    };

    public string Subtitle => _sub switch
    {
        "mod" => "从 Modrinth / CurseForge 搜索模组，安装到选中版本的 mods 目录。",
        "modpack" => "从 Modrinth / CurseForge 搜索整合包，安装到选中版本；也可以安装本地已有的 .mrpack / .zip。",
        "resourcepack" => "从 Modrinth / CurseForge 搜索资源包，安装到选中版本的 resourcepacks 目录。",
        "shader" => "从 Modrinth / CurseForge 搜索光影，安装到选中版本的 shaderpacks 目录。",
            "datapack" => "从 Modrinth / CurseForge 搜索数据包，先下载到选中版本的 datapacks 数据包池；在「单人存档 → 右键 → 数据包…」中可导入到具体世界并检查更新。",
        "world" => "世界下载暂未接入，可通过整合包或手动导入存档。",
        _ => "从 Modrinth / CurseForge 搜索并安装资源。",
    };

    public string EmptyTitle => !IsSupported
        ? "暂不支持该类型"
        : _hasSearched
            ? "没有找到结果"
            : "开始搜索";

    public string EmptyHint => !IsSupported
        ? "Modrinth 没有「世界」分类，可以改用整合包或手动导入存档。"
        : _hasSearched
            ? "换一个关键词，或放宽版本 / 类型筛选后重试。"
            : "输入名称搜索，留空可以查看热门内容。";

    public string SearchPlaceholder => _sub switch
    {
        "mod" => "搜索模组，例如 sodium",
        "modpack" => "搜索整合包，例如 fabulously optimized",
        "resourcepack" => "搜索资源包，例如 faithful",
        "shader" => "搜索光影，例如 complementary",
        "datapack" => "搜索数据包，例如 terralith",
        _ => "搜索",
    };

    // ---------- 筛选条件 ----------
    public string Query
    {
        get => _query;
        set
        {
            if (!Set(ref _query, value)) return;
            OnPropertyChanged(nameof(HasQuery));
        }
    }

    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);

    public string VersionFilter
    {
        get => _versionFilter;
        set
        {
            var text = NormalizeVersionFilter(value);
            if (!Set(ref _versionFilter, text)) return;
            Notify(nameof(VersionFilterLabel), nameof(HasVersionFilter));
            // 程序设置筛选（重置条件 / 版本设置页跳转）时重建下拉并同步选中项；不下发搜索，搜索由调用方决定。
            RebuildVersionOptions();
        }
    }

    /// <summary>当前版本筛选的展示文案：未指定版本时显示「全部版本」。</summary>
    public string VersionFilterLabel => EffectiveVersion ?? VersionAllLabel;

    /// <summary>是否指定了具体游戏版本（默认项 / 空串视为全部）。</summary>
    public bool HasVersionFilter => !string.IsNullOrWhiteSpace(EffectiveVersion);

    /// <summary>
    /// 版本下拉里搜索框的文字：按版本号（或「快照」「正式版」「远古」等类型词）实时过滤版本列表。
    /// </summary>
    public string VersionSearchText
    {
        get => _versionSearchText;
        set
        {
            if (!Set(ref _versionSearchText, value ?? "")) return;
            Notify(nameof(HasVersionSearch));
            RebuildVersionOptions();
        }
    }

    public bool HasVersionSearch => !string.IsNullOrWhiteSpace(VersionSearchText);

    /// <summary>
    /// 版本下拉当前选中的项（列表双向绑定）：用户点选后立即应用筛选，并像 PCL2 一样自动按新版本重搜。
    /// 分组标题只用于展示，不允许被选中。
    /// </summary>
    public VersionFilterOption? SelectedVersionOption
    {
        get => _selectedVersionOption;
        set
        {
            // 列表清空 / 重建时 ListBox 会回写 null：忽略即可，选中项由 SyncVersionSelectionFromFilter 统一恢复。
            if (value is null || value is { IsGroupHeader: true }) return;
            if (ReferenceEquals(_selectedVersionOption, value)) return;
            _selectedVersionOption = value;
            OnPropertyChanged();

            var text = NormalizeVersionFilter(value.Value);
            if (string.Equals(_versionFilter, text, StringComparison.Ordinal)) return;
            _versionFilter = text;
            Notify(nameof(VersionFilter), nameof(VersionFilterLabel), nameof(HasVersionFilter));
            foreach (var option in VersionFilterOptions) option.IsSelected = ReferenceEquals(option, value);
            // 搜索加载中先记下：等本次搜索结束后按新版本补搜一次，避免这次结果沿用过旧筛选。
            if (IsLoading) _versionSearchPending = true;
            else _ = SearchAsync();
        }
    }

    /// <summary>版本下拉顶部的摘要文案：已安装 / 清单数量、匹配数量，或清单加载失败提示。</summary>
    public string VersionListSummary
    {
        get
        {
            var search = (VersionSearchText ?? "").Trim();
            if (search.Length > 0)
            {
                var matches = VersionFilterOptions.Count(option => !option.IsGroupHeader && !option.IsCustom);
                if (matches > 0) return $"找到 {matches} 个匹配的版本";
                return _versionManifestHint.Length > 0 ? _versionManifestHint : "没有匹配的版本，可直接按输入值筛选";
            }
            var installed = _store.Instances
                .Where(instance => !string.IsNullOrWhiteSpace(instance.Version))
                .Select(instance => instance.Version.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            if (_manifestVersions.Count > 0) return $"已安装 {installed} 个版本 · 版本清单 {_manifestVersions.Count} 个";
            return _versionManifestHint.Length > 0 ? _versionManifestHint : "正在加载版本清单…";
        }
    }

    /// <summary>打开版本下拉前调用：清空上次的搜索词，让列表回到完整分组并高亮当前筛选。</summary>
    public void PrepareVersionPicker()
    {
        if (_versionSearchText.Length > 0)
        {
            _versionSearchText = "";
            Notify(nameof(VersionSearchText), nameof(HasVersionSearch));
            RebuildVersionOptions();
            return;
        }
        SyncVersionSelectionFromFilter();
    }

    /// <summary>版本搜索框按回车：优先精确匹配，其次第一个匹配项，最后按输入值筛选。</summary>
    public void CommitVersionSearch()
    {
        var query = (VersionSearchText ?? "").Trim();
        if (query.Length == 0) return;
        var exact = VersionFilterOptions.FirstOrDefault(option => !option.IsGroupHeader && !option.IsCustom
            && string.Equals(option.Value, query, StringComparison.OrdinalIgnoreCase));
        var target = exact
                     ?? VersionFilterOptions.FirstOrDefault(option => !option.IsGroupHeader && !option.IsCustom)
                     ?? VersionFilterOptions.FirstOrDefault(option => !option.IsGroupHeader);
        if (target is not null) SelectedVersionOption = target;
    }

    /// <summary>把用户输入 / 外部传入的筛选值归一化：空串或「全部…」统一成「全部版本」。</summary>
    private static string NormalizeVersionFilter(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0 || text.StartsWith("全部", StringComparison.Ordinal)) return VersionAllLabel;
        return text;
    }

    /// <summary>来源：全部 / CurseForge / Modrinth；用户切换后写回设置并广播到其它下载页。</summary>
    public string SelectedSource
    {
        get => _selectedSource;
        set => SetSource(value);
    }

    /// <summary>分段按钮「全部」的选中状态。</summary>
    public bool IsSourceAll
    {
        get => string.Equals(_selectedSource, SourceAll, StringComparison.Ordinal);
        set { if (value) SetSource(SourceAll); }
    }

    /// <summary>分段按钮「CurseForge」的选中状态。</summary>
    public bool IsSourceCurseForge
    {
        get => string.Equals(_selectedSource, SourceCurseForge, StringComparison.Ordinal);
        set { if (value) SetSource(SourceCurseForge); }
    }

    /// <summary>分段按钮「Modrinth」的选中状态。</summary>
    public bool IsSourceModrinth
    {
        get => string.Equals(_selectedSource, SourceModrinth, StringComparison.Ordinal);
        set { if (value) SetSource(SourceModrinth); }
    }

    /// <summary>
    /// 设置里的资源平台（全部 / Modrinth / CurseForge）→ 来源取值。
    /// 兼容「资源来源」设置页保存的小写值（all / modrinth / curseforge）。
    /// </summary>
    private static string NormalizeSource(string? platform)
    {
        var text = (platform ?? "").Trim();
        if (string.Equals(text, SourceModrinth, StringComparison.OrdinalIgnoreCase)) return SourceModrinth;
        if (string.Equals(text, SourceCurseForge, StringComparison.OrdinalIgnoreCase)) return SourceCurseForge;
        return SourceAll;
    }

    /// <summary>切换来源：更新分段按钮 / 提示，写回设置，广播其它下载页，并重建分类、必要时重搜。</summary>
    private void SetSource(string? source)
    {
        var normalized = NormalizeSource(source);
        if (string.Equals(_selectedSource, normalized, StringComparison.Ordinal)) return;
        _selectedSource = normalized;
        _searchVersion++;
        NotifySource();
        _ = ApplySourceChangeAsync(persist: true);
    }

    /// <summary>来源相关属性统一通知（来源、三个分段按钮、来源提示、搜索可用性）。</summary>
    private void NotifySource()
    {
        Notify(nameof(SelectedSource), nameof(IsSourceAll), nameof(IsSourceCurseForge), nameof(IsSourceModrinth),
            nameof(HasSourceHint), nameof(SourceHintText), nameof(CanSearch));
    }

    /// <summary>
    /// 来源变化后的统一处理：persist 为 true 时写回设置并广播给其它下载页；
    /// 接收广播 / 页面重新可见的同步路径传 false，避免再次写回与递归广播。
    /// </summary>
    private async Task ApplySourceChangeAsync(bool persist)
    {
        if (persist)
        {
            try
            {
                // 保留「设置 → 下载 → 资源平台」作为默认来源的语义：页面里切换即更新默认平台。
                _store.Settings.ResourcePlatform = _selectedSource;
                _store.Save();
            }
            catch (Exception ex)
            {
                AppServices.Log("保存资源来源失败：" + ex.Message);
            }

            try
            {
                SourceChanged?.Invoke(_selectedSource);
            }
            catch (Exception ex)
            {
                // 单个订阅者异常不影响本页来源切换。
                AppServices.Log("广播资源来源失败：" + ex.Message);
            }
        }

        // 来源变了分类列表要跟着换：默认回到「全部」；已经搜索过的话按新来源自动重搜一次。
        await RebuildCategoryOptionsAsync();
        if (HasSearched) await SearchAsync();
    }

    /// <summary>其它下载页切换来源后同步本页：只更新 UI / 分类 / 结果，不再写回设置或广播。</summary>
    private void OnGlobalSourceChanged(string source)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => SyncSource(source)));
            return;
        }
        SyncSource(source);
    }

    /// <summary>
    /// 页面重新可见 / 重新加载时调用：对齐「设置 → 下载 → 资源平台」里的来源
    /// （其它下载页切换来源后已写回设置），并顺手刷新来源提示（API Key 可能刚在设置页改过）。
    /// </summary>
    public void SyncSourceFromSettings()
    {
        NotifySource();
        // 其它页面可能切换过活动版本：顺带刷新「导入本地资源包 / 光影」的目标目录提示。
        OnPropertyChanged(nameof(ImportLocalPackToolTip));
        SyncSource(NormalizeSource(_store.Settings.ResourcePlatform));
    }

    /// <summary>静默对齐来源：不写回设置、不广播（广播接收方与页面重新可见时使用）。</summary>
    private void SyncSource(string source)
    {
        var normalized = NormalizeSource(source);
        if (string.Equals(_selectedSource, normalized, StringComparison.Ordinal)) return;
        _selectedSource = normalized;
        _searchVersion++;
        NotifySource();
        _ = ApplySourceChangeAsync(persist: false);
    }

    public SearchCategoryOption? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            // 分组标题只用于展示，不允许被选中。
            if (value is { IsGroupHeader: true }) return;
            if (!Set(ref _selectedCategory, value)) return;
        }
    }

    /// <summary>来源提示：选 CurseForge 但没配置 API Key 时给出引导。</summary>
    public bool HasSourceHint => string.Equals(SelectedSource, SourceCurseForge, StringComparison.OrdinalIgnoreCase)
                                 && !AppServices.CurseForge.HasApiKey;

    public string SourceHintText => AppServices.CurseForge.HasApiKey
        ? ""
        : "CurseForge 需要 API Key：请到「设置 → 下载 → CurseForge API Key」填写后重试。";

    /// <summary>类型未映射到 Modrinth 分类时的结果区提示。</summary>
    public string CategoryHintText
    {
        get => _categoryHintText;
        private set { if (Set(ref _categoryHintText, value)) Notify(nameof(HasCategoryHint)); }
    }

    public bool HasCategoryHint => !string.IsNullOrWhiteSpace(CategoryHintText);

    /// <summary>「安装已有整合包」按钮文字。</summary>
    public string ImportModPackButtonText => IsImportingModPack ? "安装中…" : "安装已有整合包";

    public bool IsImportingModPack
    {
        get => _isImportingModPack;
        private set
        {
            if (!Set(ref _isImportingModPack, value)) return;
            Notify(nameof(CanImportModPack), nameof(ImportModPackButtonText));
        }
    }

    public bool CanImportModPack => ShowImportModPack && CanInstall && !IsImportingModPack;

    private string? EffectiveVersion
    {
        get
        {
            var text = (VersionFilter ?? "").Trim();
            if (text.Length == 0) return null;
            if (text.StartsWith("全部", StringComparison.Ordinal)) return null;
            return text;
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (!Set(ref _isLoading, value)) return;
            Notify(nameof(ShowEmpty), nameof(ShowResults), nameof(CanSearch));
        }
    }

    public bool CanSearch => IsSupported && !IsLoading;

    public bool HasSearched
    {
        get => _hasSearched;
        private set { if (!Set(ref _hasSearched, value)) return; Notify(nameof(ShowEmpty), nameof(EmptyTitle), nameof(EmptyHint)); }
    }

    public bool ShowEmpty => !IsLoading && !HasError && Projects.Count == 0;

    /// <summary>结果列表只在「非加载中且已有结果」时显示：加载期间用骨架占位，旧结果不会和骨架叠在一起。</summary>
    public bool ShowResults => !IsLoading && Projects.Count > 0;

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!Set(ref _errorText, value)) return;
            Notify(nameof(HasError), nameof(ShowEmpty));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public string StatusText
    {
        get => _statusText;
        private set { if (Set(ref _statusText, value)) Notify(nameof(HasStatus)); }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public ProjectRow? SelectedProject
    {
        get => _selectedProject;
        set => Set(ref _selectedProject, value);
    }

    // ---------- 目标版本 ----------
    public ObservableCollection<Instance> InstanceOptions { get; } = new();

    /// <summary>
    /// 「安装到」下拉的选中项：只作为安装弹窗的默认值 / 查看用，
    /// 真正装到哪个版本以每次安装前弹窗的选择为准。
    /// </summary>
    public Instance? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (!Set(ref _selectedInstance, value)) return;
            Notify(nameof(TargetText), nameof(CanInstall), nameof(CanImportModPack));
            RefreshProjectTargets(); // 目标版本变了：刷新每行的「兼容目标」标签
            RebuildVersionOptions();
        }
    }

    /// <summary>
    /// 是否显示「安装到」下拉：所有资源类型都需要选择目标版本（整合包同样安装到所选版本目录），
    /// 这里仅作为安装弹窗的默认值；保留属性便于以后按类型调整。
    /// </summary>
    public bool ShowInstanceSelector => true;

    public bool CanInstall => SelectedInstance is not null;

    /// <summary>「目标版本」说明文案：下拉值只是安装弹窗的默认选中项。</summary>
    public string TargetText
    {
        get
        {
            if (SelectedInstance is not { } instance) return "还没有选择默认版本，安装时会弹出窗口选择";
            var meta = string.Join(" · ", new[] { instance.Version, PageUi.LoaderLabel(instance.Loader) }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            var dir = PageUi.InstanceDir(_store, instance);
            return meta.Length > 0
                ? $"安装时默认选择「{instance.Name}」（{meta}；{dir}）"
                : $"安装时默认选择「{instance.Name}」（{dir}）";
        }
    }

    public void ReloadInstances()
    {
        var previousId = _selectedInstance?.Id ?? _store.ActiveInstance?.Id;
        InstanceOptions.Clear();
        foreach (var instance in _store.Instances.OrderByDescending(i => i.LastPlayed ?? 0))
        {
            InstanceOptions.Add(instance);
        }
        _selectedInstance = InstanceOptions.FirstOrDefault(i => i.Id == previousId) ?? InstanceOptions.FirstOrDefault();
        Notify(nameof(SelectedInstance), nameof(TargetText), nameof(CanInstall), nameof(CanImportModPack),
            nameof(ImportLocalPackToolTip));
        RefreshProjectTargets();
        RebuildVersionOptions(); // 切换目标版本后版本筛选里要能看到新版本的版本
    }

    /// <summary>F5 / 切回页面时刷新目标版本；上次版本清单没加载到的话顺带重试一次。</summary>
    public void Refresh()
    {
        ReloadInstances();
        if (_manifestVersions.Count == 0 && !_manifestLoading) _ = LoadManifestVersionsAsync();
    }

    /// <summary>把当前「安装到」目标版本同步到每个结果行：用于显示兼容标签与安装提示。</summary>
    private void RefreshProjectTargets()
    {
        var target = SelectedInstance;
        foreach (var row in Projects) row.SetTarget(target);
    }

    /// <summary>版本下拉里的一条候选：版本号 + 清单信息 + 已安装实例 + 是否常用。</summary>
    private sealed record VersionEntry(string Version, VersionSummary? Info, bool IsCommon, IReadOnlyList<Instance> Instances);

    /// <summary>
    /// 重建版本下拉（PCL2 风格）：完整列表按「全部 / 当前筛选 / 已安装 / 常用版本 / 全部版本」分组；
    /// 输入搜索词时改为平铺匹配项，并在末尾保留「按输入值筛选」兜底（兼容不在版本清单里的版本号）。
    /// 同时刷新旧接口 VersionOptions、选中项高亮与顶部摘要。
    /// </summary>
    private void RebuildVersionOptions()
    {
        var entries = BuildVersionEntries();
        var search = (VersionSearchText ?? "").Trim();
        var current = EffectiveVersion;
        var options = new List<VersionFilterOption>();

        if (search.Length > 0)
        {
            // 搜索模式：已安装 → 常用 → 清单顺序平铺匹配项；不再显示分组标题，避免结果被标题打断。
            var matches = entries.Where(entry => MatchesVersionSearch(entry, search)).ToList();
            options.AddRange(matches.Select(entry => CreateVersionOption(entry)));
            // 没有精确匹配时提供「按输入值筛选」：保留旧版可自行输入任意版本号的能力（输入类型词时不加）。
            var hasExact = matches.Any(entry => string.Equals(entry.Version, search, StringComparison.OrdinalIgnoreCase));
            if (!hasExact && !IsVersionTypeQuery(search))
            {
                options.Add(new VersionFilterOption
                {
                    Value = search,
                    Label = search,
                    IsCustom = true,
                    Tag = "输入",
                    TagKind = "purple",
                    Description = matches.Count == 0 ? "没有匹配的版本，按输入值筛选" : "按输入值筛选（不在版本清单中也可以）",
                });
            }
        }
        else
        {
            options.Add(new VersionFilterOption { Label = "全部", IsGroupHeader = true });
            options.Add(new VersionFilterOption
            {
                Value = "",
                Label = VersionAllLabel,
                Description = "不限制游戏版本，查看所有版本的结果",
            });

            // 当前筛选值不在清单 / 已安装 / 常用里（例如版本设置页跳转带来的自定义版本号）：单独成组，保证能高亮。
            if (current is not null && entries.All(entry => !string.Equals(entry.Version, current, StringComparison.OrdinalIgnoreCase)))
            {
                options.Add(new VersionFilterOption { Label = "当前筛选", IsGroupHeader = true });
                options.Add(new VersionFilterOption
                {
                    Value = current,
                    Label = current,
                    IsCustom = true,
                    Tag = "自定义",
                    TagKind = "purple",
                    Description = "当前按输入值筛选；选择下面的版本可切换",
                });
            }

            var installed = entries.Where(entry => entry.Instances.Count > 0).ToList();
            if (installed.Count > 0)
            {
                options.Add(new VersionFilterOption { Label = $"已安装（{installed.Count}）", IsGroupHeader = true });
                options.AddRange(installed.Select(CreateVersionOption));
            }

            var common = entries.Where(entry => entry.Instances.Count == 0 && entry.IsCommon).ToList();
            if (common.Count > 0)
            {
                options.Add(new VersionFilterOption { Label = "常用版本", IsGroupHeader = true });
                options.AddRange(common.Select(CreateVersionOption));
            }

            var rest = entries.Where(entry => entry.Instances.Count == 0 && !entry.IsCommon).ToList();
            if (rest.Count > 0)
            {
                options.Add(new VersionFilterOption { Label = $"全部版本（{rest.Count}）", IsGroupHeader = true });
                options.AddRange(rest.Select(CreateVersionOption));
            }
        }

        // 兼容旧接口：保持 VersionOptions（全部 + 已安装 / 常用 / 清单顺序的版本号）。
        VersionOptions.Clear();
        VersionOptions.Add(VersionAllLabel);
        var legacySeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { VersionAllLabel };
        foreach (var entry in entries)
        {
            if (legacySeen.Add(entry.Version)) VersionOptions.Add(entry.Version);
        }

        ReplaceVersionFilterOptions(options);
    }

    /// <summary>替换版本下拉数据源，并同步选中项（不触发自动搜索）与摘要文案。</summary>
    private void ReplaceVersionFilterOptions(IReadOnlyList<VersionFilterOption> options)
    {
        VersionFilterOptions.Clear();
        foreach (var option in options) VersionFilterOptions.Add(option);
        SyncVersionSelectionFromFilter();
        OnPropertyChanged(nameof(VersionListSummary));
    }

    /// <summary>按当前筛选值（EffectiveVersion）高亮并选中对应下拉项；找不到时清空选中。</summary>
    private void SyncVersionSelectionFromFilter()
    {
        var current = EffectiveVersion;
        VersionFilterOption? match = null;
        foreach (var option in VersionFilterOptions)
        {
            if (option.IsGroupHeader)
            {
                option.IsSelected = false;
                continue;
            }
            var isMatch = current is null
                ? option.Value.Length == 0
                : string.Equals(option.Value, current, StringComparison.OrdinalIgnoreCase);
            option.IsSelected = isMatch;
            if (isMatch) match = option;
        }
        // 选中项有变化、或当前存在应选中的项时都通知一次：确保 ListBox 在列表重建后重新高亮当前筛选。
        if (!ReferenceEquals(_selectedVersionOption, match) || match is not null)
        {
            _selectedVersionOption = match;
            OnPropertyChanged(nameof(SelectedVersionOption));
        }
    }

    /// <summary>收集候选版本：已安装（当前启动版本优先、其次最近游玩）→ 常用 → 版本清单，版本号去重。</summary>
    private List<VersionEntry> BuildVersionEntries()
    {
        var infoById = new Dictionary<string, VersionSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var version in _manifestVersions)
        {
            var id = (version.Id ?? "").Trim();
            if (id.Length > 0 && !infoById.ContainsKey(id)) infoById[id] = version;
        }

        var activeId = _store.ActiveInstance?.Id ?? "";
        var installedGroups = new Dictionary<string, List<Instance>>(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in _store.Instances)
        {
            var version = (instance.Version ?? "").Trim();
            if (version.Length == 0) continue;
            if (!installedGroups.TryGetValue(version, out var list))
            {
                list = new List<Instance>();
                installedGroups[version] = list;
            }
            list.Add(instance);
        }

        var entries = new List<VersionEntry>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string version, bool isCommon)
        {
            version = (version ?? "").Trim();
            if (version.Length == 0 || !added.Add(version)) return;
            infoById.TryGetValue(version, out var info);
            installedGroups.TryGetValue(version, out var instances);
            entries.Add(new VersionEntry(
                version,
                info,
                isCommon,
                instances ?? (IReadOnlyList<Instance>)Array.Empty<Instance>()));
        }

        // 1) 已安装版本：当前启动版本优先，其次按最近游玩时间从新到旧。
        foreach (var group in installedGroups
                     .OrderByDescending(pair => pair.Value.Any(instance => instance.Id == activeId))
                     .ThenByDescending(pair => pair.Value.Max(instance => instance.LastPlayed ?? 0)))
        {
            Add(group.Key, CommonVersions.Contains(group.Key, StringComparer.OrdinalIgnoreCase));
        }

        // 2) 常用版本（未安装的）。
        foreach (var version in CommonVersions) Add(version, true);

        // 3) 版本清单里的全部版本（按清单顺序，新版本在前）。
        foreach (var version in _manifestVersions) Add(version.Id, CommonVersions.Contains(version.Id, StringComparer.OrdinalIgnoreCase));

        // 4) 目标版本若不在以上来源中（异常数据），也放进候选；当前自定义筛选值不放进候选，
        //    由 RebuildVersionOptions 单独放进「当前筛选」分组，避免混进「全部版本」里没有标签。
        if (_selectedInstance is { Version: { } targetVersion }) Add(targetVersion, false);

        return entries;
    }

    /// <summary>把候选版本转成下拉项：带 已安装 / 常用 / 最新 / 当前 / 目标 标签与说明。</summary>
    private VersionFilterOption CreateVersionOption(VersionEntry entry)
    {
        var version = entry.Version;
        var activeVersion = (_store.ActiveInstance?.Version ?? "").Trim();
        var targetVersion = (_selectedInstance?.Version ?? "").Trim();
        var isLatestRelease = _latestReleaseId.Length > 0
                              && string.Equals(version, _latestReleaseId, StringComparison.OrdinalIgnoreCase);
        var isLatestSnapshot = _latestSnapshotId.Length > 0
                               && string.Equals(version, _latestSnapshotId, StringComparison.OrdinalIgnoreCase);

        var isInstalled = entry.Instances.Count > 0;
        string tag, tagKind;
        if (isInstalled)
        {
            tag = "已安装";
            tagKind = "green";
        }
        else if (entry.IsCommon)
        {
            tag = "常用";
            tagKind = "blue";
        }
        else if (isLatestRelease)
        {
            tag = "最新";
            tagKind = "accent";
        }
        else if (isLatestSnapshot)
        {
            tag = "最新快照";
            tagKind = "blue";
        }
        else
        {
            tag = "";
            tagKind = "";
        }

        string extraTag, extraTagKind;
        if (activeVersion.Length > 0 && string.Equals(version, activeVersion, StringComparison.OrdinalIgnoreCase))
        {
            extraTag = "当前";
            extraTagKind = "accent";
        }
        else if (targetVersion.Length > 0 && string.Equals(version, targetVersion, StringComparison.OrdinalIgnoreCase))
        {
            extraTag = "目标";
            extraTagKind = "purple";
        }
        else if (isLatestRelease && tag != "最新")
        {
            extraTag = "最新";
            extraTagKind = "accent";
        }
        else if (isLatestSnapshot && tag != "最新快照")
        {
            extraTag = "最新快照";
            extraTagKind = "blue";
        }
        else
        {
            extraTag = "";
            extraTagKind = "";
        }

        var descriptionParts = new List<string>();
        if (isInstalled)
        {
            var names = entry.Instances
                .OrderByDescending(instance => instance.Id == _store.ActiveInstance?.Id)
                .ThenByDescending(instance => instance.LastPlayed ?? 0)
                .Select(instance => string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name.Trim())
                .ToList();
            var namesText = names.Count <= 2
                ? string.Join("、", names)
                : string.Join("、", names.Take(2)) + $" 等 {names.Count} 个";
            descriptionParts.Add("已安装于 " + namesText);
        }
        var manifestText = DescribeManifestVersion(entry.Info, isLatestRelease, isLatestSnapshot);
        if (manifestText.Length > 0) descriptionParts.Add(manifestText);
        if (descriptionParts.Count == 0 && entry.IsCommon) descriptionParts.Add("常用版本");

        return new VersionFilterOption
        {
            Value = version,
            Label = version,
            Tag = tag,
            TagKind = tagKind,
            ExtraTag = extraTag,
            ExtraTagKind = extraTagKind,
            Description = string.Join(" · ", descriptionParts),
        };
    }

    /// <summary>版本清单条目的类型 + 发布日期说明，例如「正式版 · 2026-12-08」「最新快照 · 2026-12-08」。</summary>
    private static string DescribeManifestVersion(VersionSummary? info, bool isLatestRelease, bool isLatestSnapshot)
    {
        if (info is null) return "";
        var type = (info.Type ?? "").Trim().ToLowerInvariant() switch
        {
            "release" => "正式版",
            "snapshot" => "快照",
            "old_beta" => "远古 Beta",
            "old_alpha" => "远古 Alpha",
            _ => "版本",
        };
        var label = isLatestRelease ? "最新正式版" : isLatestSnapshot ? "最新快照" : type;
        var date = PageUi.FormatDate(info.ReleaseTime);
        return date.Length > 0 ? $"{label} · {date}" : label;
    }

    /// <summary>是否是把「快照 / 正式版 / 远古」当类型关键词搜索（这种输入不应再生成「按输入值筛选」项）。</summary>
    private static bool IsVersionTypeQuery(string query)
    {
        var q = (query ?? "").Trim().ToLowerInvariant();
        return q is "快照" or "snapshot" or "snap" or "正式" or "正式版" or "release" or "稳定" or "stable"
            or "远古" or "old" or "beta" or "alpha" or "全部" or "all";
    }

    /// <summary>版本搜索匹配：版本号包含输入，或按「快照 / 正式版 / 远古」等类型词匹配清单类型。</summary>
    private static bool MatchesVersionSearch(VersionEntry entry, string query)
    {
        if (entry.Version.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        var type = (entry.Info?.Type ?? "").Trim().ToLowerInvariant();
        var q = query.Trim().ToLowerInvariant();
        return q switch
        {
            "全部" or "all" => true,
            "快照" or "snapshot" or "snap" => type is "snapshot" or "old_beta" or "old_alpha",
            "正式" or "正式版" or "release" or "稳定" or "stable" => type == "release",
            "远古" or "old" or "beta" or "alpha" => type is "old_beta" or "old_alpha",
            _ => false,
        };
    }

    // ---------- 类型下拉选项 ----------
    /// <summary>分组标题：只在下拉里显示为灰色小字，不可选、不参与搜索。</summary>
    private static SearchCategoryOption GroupTitle(string label)
        => new() { Label = label, IsGroupHeader = true };

    /// <summary>能映射到 Modrinth categories facet 的选项（同一数组内为 OR 关系）。</summary>
    private static SearchCategoryOption Mapped(string label, params string[] slugs)
        => new() { Label = label, FacetSlugs = slugs, MatchSlugs = slugs };

    /// <summary>Modrinth 没有对应分类的选项：抓回结果后在前端按标题 / 描述关键词过滤。</summary>
    private static SearchCategoryOption ByKeyword(string label, params string[] keywords)
        => new() { Label = label, Keywords = keywords };

    private static IEnumerable<SearchCategoryOption> BuildCategoryOptions(string kind)
    {
        yield return new SearchCategoryOption { Label = "全部" };

        switch (kind)
        {
            case "mod":
            case "datapack":
                yield return Mapped("游戏机制", "game-mechanics");
                yield return Mapped("运输", "transportation");
                yield return Mapped("仓储", "storage");
                yield return Mapped("魔法", "magic");
                yield return Mapped("冒险", "adventure");
                yield return Mapped("装饰", "decoration");
                yield return Mapped("生物", "mobs");
                yield return Mapped("实用", "utility");
                yield return Mapped("装备与工具", "equipment");
                yield return ByKeyword("创造模式", "creative", "创造");
                yield return Mapped("性能优化", "optimization");
                yield return ByKeyword("信息显示", "hud", "waila", "tooltip", "overlay", "info display", "信息");
                yield return ByKeyword("服务器", "server", "multiplayer", "服务器");
                yield return Mapped("支持库", "library");
                if (kind == "datapack")
                {
                    yield return Mapped("世界元素", "worldgen");
                    yield return ByKeyword("Mod 相关", "modded", "mod support", "mod compatibility", "兼容 mod");
                }
                break;

            case "modpack":
                yield return Mapped("任务", "quests");
                yield return Mapped("科技", "technology");
                yield return Mapped("魔法", "magic");
                yield return Mapped("冒险", "adventure");
                yield return Mapped("水槽包", "kitchen-sink");
                yield return ByKeyword("探索", "exploration", "explore", "open world", "探索");
                yield return ByKeyword("小游戏", "minigame", "mini-game", "minigames", "party", "小游戏");
                yield return ByKeyword("科幻", "sci-fi", "sci fi", "science fiction", "space", "科幻");
                yield return ByKeyword("空岛", "skyblock", "sky block", "空岛");
                yield return ByKeyword("原版改良", "vanilla-like", "vanilla plus", "vanilla+", "vanilla enhanced", "原版");
                yield return ByKeyword("FTB", "ftb", "feed the beast");
                yield return ByKeyword("基于地图", "map-based", "map based", "adventure map", "地图");
                yield return Mapped("轻量整合", "lightweight");
                yield return ByKeyword("大型整合", "extra-large", "extra large", "large pack", "大型");
                yield return Mapped("多人", "multiplayer");
                yield return Mapped("硬核", "challenging");
                yield return Mapped("战斗", "combat");
                break;

            case "resourcepack":
                yield return GroupTitle("风格");
                yield return Mapped("原版风", "vanilla-like");
                yield return Mapped("写实风", "realistic");
                yield return ByKeyword("现代风", "modern", "现代");
                yield return ByKeyword("中世纪", "medieval", "middle ages", "knight", "中世纪");
                yield return ByKeyword("蒸汽朋克", "steampunk", "steam punk", "蒸汽朋克");
                yield return Mapped("主题化", "themed");
                yield return Mapped("简洁", "simplistic");
                yield return Mapped("装饰", "decoration");
                yield return Mapped("战斗", "combat");
                yield return Mapped("实用", "utility");
                yield return Mapped("改良", "tweaks");
                yield return Mapped("鬼畜", "cursed");
                yield return GroupTitle("特性");
                yield return Mapped("含语言", "locale");
                yield return Mapped("含 UI", "gui");
                yield return Mapped("核心着色器", "core-shaders");
                yield return ByKeyword("动态效果", "animated", "animation", "dynamic", "动态");
                yield return Mapped("兼容 Mod", "modded");
                yield return GroupTitle("分辨率");
                yield return Mapped("8x 或更低", "8x-");
                yield return Mapped("16x", "16x");
                yield return Mapped("32x", "32x");
                yield return Mapped("48x", "48x");
                yield return Mapped("64x", "64x");
                yield return Mapped("128x", "128x");
                yield return Mapped("256x", "256x");
                yield return Mapped("512x 或更高", "512x+");
                break;

            case "shader":
                yield return GroupTitle("风格");
                yield return Mapped("原版风", "vanilla-like");
                yield return Mapped("幻想风", "fantasy");
                yield return Mapped("写实风", "realistic");
                yield return Mapped("半写实风", "semi-realistic");
                yield return Mapped("卡通风", "cartoon");
                yield return GroupTitle("特性");
                yield return Mapped("彩色光照", "colored-lighting");
                yield return Mapped("路径追踪", "path-tracing");
                yield return Mapped("PBR", "pbr");
                yield return Mapped("反射", "reflections");
                yield return GroupTitle("性能负荷");
                yield return Mapped("极低", "potato");
                yield return Mapped("低", "low");
                yield return Mapped("中", "medium");
                yield return Mapped("高", "high");
                yield return GroupTitle("加载器");
                yield return Mapped("原版可用", "vanilla");
                yield return Mapped("Iris", "iris");
                yield return Mapped("OptiFine", "optifine");
                break;
        }
    }

    /// <summary>
    /// 按当前来源重建「类型」下拉并默认回到「全部」：
    /// 全部 / Modrinth → 本地 Modrinth 分类表；CurseForge → 官方分类接口（异步，进程内缓存）。
    /// </summary>
    private async Task RebuildCategoryOptionsAsync()
    {
        var source = SelectedSource;
        _categoryLoadHint = "";
        var options = new List<SearchCategoryOption> { new SearchCategoryOption { Label = "全部" } };

        if (!string.Equals(source, SourceCurseForge, StringComparison.Ordinal))
        {
            options.AddRange(BuildCategoryOptions(Kind));
            ReplaceCategoryOptions(options);
            return;
        }

        // CurseForge 分类还没加载回来之前先只给「全部」，避免把 Modrinth 分类误显示成 CurseForge 分类。
        ReplaceCategoryOptions(options);
        if (!IsSupported) return;

        IReadOnlyList<CurseForgeCategory> categories;
        try
        {
            categories = await AppServices.CurseForge.GetCategoriesAsync(Kind);
        }
        catch (Exception ex)
        {
            // GetCategoriesAsync 内部已吞掉异常并记日志；这里只是兜底，保证错误不会抛到 UI。
            AppServices.Log("加载 CurseForge 分类失败：" + ex.Message);
            categories = Array.Empty<CurseForgeCategory>();
        }

        // 请求期间用户可能又切换了来源：丢弃这次结果，避免把 CurseForge 分类填进 Modrinth 来源的下拉。
        if (!string.Equals(source, SelectedSource, StringComparison.Ordinal)) return;

        foreach (var category in categories)
        {
            options.Add(new SearchCategoryOption
            {
                Label = category.Name,
                CurseForgeCategoryId = category.Id,
            });
        }
        ReplaceCategoryOptions(options);
        if (categories.Count == 0 && AppServices.CurseForge.HasApiKey)
        {
            _categoryLoadHint = "CurseForge 分类加载失败，本次可按关键词搜索；稍后切换来源可重新加载。";
        }
    }

    /// <summary>替换类型下拉内容，并默认选中第一个非分组项（「全部」）。</summary>
    private void ReplaceCategoryOptions(IReadOnlyList<SearchCategoryOption> options)
    {
        CategoryOptions.Clear();
        foreach (var option in options) CategoryOptions.Add(option);
        SelectedCategory = CategoryOptions.FirstOrDefault(option => !option.IsGroupHeader);
    }

    // ---------- 搜索 ----------
    public async Task SearchAsync()
    {
        if (!IsSupported || IsLoading) return;
        var searchVersion = _searchVersion;
        IsLoading = true;
        ErrorText = "";
        StatusText = "";
        CategoryHintText = "";
        try
        {
            var category = SelectedCategory is { IsGroupHeader: false } selected ? selected : null;
            // 是否选了具体的 Modrinth 分类（「全部」项没有 facet / 关键词，不算具体分类）。
            var hasModrinthCategory = category is not null && (category.IsMapped || category.HasClientFilter);
            var version = EffectiveVersion;
            // 来源 = Modrinth 时不请求 CurseForge；来源 = CurseForge 时只请求 CurseForge。
            var wantModrinth = !string.Equals(SelectedSource, SourceCurseForge, StringComparison.OrdinalIgnoreCase);
            var wantCurseForge = !string.Equals(SelectedSource, SourceModrinth, StringComparison.OrdinalIgnoreCase);
            var cfConfigured = AppServices.CurseForge.HasApiKey;
            var notes = new List<string>();
            if (_categoryLoadHint.Length > 0) notes.Add(_categoryLoadHint);
            var list = new List<ModrinthProject>();

            if (wantModrinth)
            {
                // 映射到 Modrinth 分类的用 facets；映射不到的抓回结果后按标题 / 描述关键词在前端过滤。
                var clientFilter = category is { IsMapped: false, HasClientFilter: true };
                var results = await AppServices.Modrinth.SearchAsync(
                    Kind, Query ?? "", clientFilter ? 60 : 40, version, category?.FacetSlugs);
                var modrinth = results ?? new List<ModrinthProject>();
                if (clientFilter && category is not null)
                {
                    modrinth = modrinth.Where(project => MatchesCategory(project, category)).ToList();
                    notes.Add($"「{category.Label}」未映射到 Modrinth 分类，已按标题 / 描述关键词在前端过滤，结果可能不完整。");
                }
                list.AddRange(modrinth);
            }

            if (wantCurseForge)
            {
                if (!cfConfigured)
                {
                    if (!wantModrinth)
                    {
                        throw new InvalidOperationException(
                            "CurseForge 需要 API Key：请到「设置 → 下载 → CurseForge API Key」填写后重试。");
                    }
                    notes.Add("未配置 CurseForge API Key，本次只显示 Modrinth 结果。");
                }
                else
                {
                    try
                    {
                        var loader = Kind is "resourcepack" or "shader" or "datapack" ? null : EffectiveLoader();
                        // 来源 = CurseForge 时用所选 CurseForge 分类过滤；来源 = 全部时分类只能是 Modrinth 分类，
                        // 不传给 CurseForge（CurseForge 结果不参与 Modrinth 分类筛选）。
                        var cfCategoryId = string.Equals(SelectedSource, SourceCurseForge, StringComparison.OrdinalIgnoreCase)
                            ? category?.CurseForgeCategoryId
                            : null;
                        var curseForge = await AppServices.CurseForge.SearchAsync(Kind, Query ?? "", 40, version, loader, cfCategoryId);
                        list.AddRange(curseForge);
                        if (wantModrinth && hasModrinthCategory)
                        {
                            notes.Add("CurseForge 结果不参与 Modrinth 分类筛选；需要按 CurseForge 分类筛选时，请切换到「CurseForge」来源。");
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (!wantModrinth) throw;
                        notes.Add("CurseForge 搜索失败：" + ex.Message);
                    }
                }
            }

            // 两个来源同时展示时按下载量排序，便于比较热度
            if (wantModrinth && wantCurseForge)
            {
                list = list.OrderByDescending(project => project.Downloads).ToList();
            }

            Projects.Clear();
            foreach (var project in list)
            {
                Projects.Add(new ProjectRow(project, Kind, _versionRank));
            }
            SelectedProject = null;
            RefreshProjectTargets(); // 把当前「安装到」目标同步给每行，显示兼容标签与安装提示
            HasSearched = true;
            CategoryHintText = string.Join(" ", notes);
            StatusText = Projects.Count == 0 ? "" : $"找到 {Projects.Count} 个结果";
        }
        catch (Exception ex)
        {
            ErrorText = "搜索失败：" + ex.Message;
            AppServices.Log(ErrorText);
        }
        finally
        {
            IsLoading = false;
            Notify(nameof(ShowEmpty), nameof(ShowResults), nameof(EmptyTitle), nameof(EmptyHint));
            // 搜索期间来源又切换过 / 版本筛选被改过：本次结果已过时，按最新条件自动再搜一次（IsLoading 已复位，可以重入）。
            if (searchVersion != _searchVersion || _versionSearchPending)
            {
                _versionSearchPending = false;
                _ = SearchAsync();
            }
        }
    }

    /// <summary>当前用于筛选文件的加载器：优先页面选择的版本，其次启动器当前版本。</summary>
    private string? EffectiveLoader()
    {
        var instance = SelectedInstance ?? _store.ActiveInstance;
        return instance is null ? null : instance.Loader;
    }

    /// <summary>重置全部筛选条件并重新搜索。</summary>
    public async Task ResetAsync()
    {
        var wasLoading = IsLoading;
        Query = "";
        VersionSearchText = "";
        _versionSearchPending = false;
        VersionFilter = VersionAllLabel;
        SelectedSource = SourceAll;
        SelectedCategory = CategoryOptions.FirstOrDefault(option => !option.IsGroupHeader);
        // 已有搜索在途时记下补搜：否则这次重置会被 SearchAsync 的 IsLoading 防重入直接吞掉。
        if (wasLoading) _versionSearchPending = true;
        await SearchAsync();
    }

    /// <summary>前端过滤：分类 slug 命中，或标题 / 描述包含兜底关键词。</summary>
    private static bool MatchesCategory(ModrinthProject project, SearchCategoryOption option)
    {
        if (option.MatchSlugs.Count > 0
            && project.Categories.Any(category => option.MatchSlugs.Any(slug =>
                string.Equals(slug, category, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }
        if (option.Keywords.Count > 0)
        {
            var text = $"{project.Title} {project.Description}".ToLowerInvariant();
            return option.Keywords.Any(keyword =>
                text.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal));
        }
        return false;
    }

    // ---------- 安装 ----------

    /// <summary>
    /// 弹出「选择安装到哪个版本」窗口：默认选中页面顶部的目标版本。
    /// 返回用户选中的版本；取消 / 没有版本时返回 null。
    /// </summary>
    private Instance? PickInstallInstance()
        => LivelyCraft.Views.InstancePickerView.Pick(_store, SelectedInstance);

    /// <summary>
    /// 记录本次安装目标：同步页面顶部「目标版本」下拉并写入 store。
    /// 只影响本次安装，不改变启动器当前版本（<c>ActiveInstanceId</c> 保持不变）。
    /// </summary>
    private void ApplyInstallTarget(Instance instance)
    {
        // 页面打开后可能新建过版本：弹窗选中的版本不在下拉里时先按 store 重建下拉。
        if (!InstanceOptions.Any(option => ReferenceEquals(option, instance))) ReloadInstances();
        SelectedInstance = InstanceOptions.FirstOrDefault(option => option.Id == instance.Id) ?? instance;
        _store.Save();
    }

    /// <summary>用户在弹窗里取消安装：没有版本时给出创建引导，否则提示已取消。</summary>
    private void SetInstallCancelledStatus()
    {
        ErrorText = "";
        StatusText = _store.Instances.Count == 0
            ? "还没有版本，请先在「版本」页创建版本后再安装。"
            : "已取消安装。";
    }

    /// <summary>安装资源；每次安装都先弹窗让用户确认目标版本。</summary>
    public async Task InstallAsync(ProjectRow row, Instance? preferredInstance = null)
    {
        if (row.IsInstalling) return;

        // 安装动作以弹窗选择为准，页面顶部下拉只作为默认值 / 查看用。
        var instance = preferredInstance ?? PickInstallInstance();
        if (instance is null)
        {
            SetInstallCancelledStatus();
            return;
        }
        ApplyInstallTarget(instance);

        var installKind = string.IsNullOrWhiteSpace(row.Kind) ? Kind : row.Kind;
        var directory = PageUi.InstanceDir(_store, instance);
        // 数据包在 Modrinth 里是 datapack 加载器下的文件：显式按 datapack 过滤版本，
        // 避免同时发布模组版本的项目被选中 .jar。
        var loader = installKind switch
        {
            "resourcepack" or "shader" => null,
            "datapack" => "datapack",
            // 整合包自带加载器（fabric/forge/neoforge/quilt），不能用目标版本的 loader 过滤：
            // 目标是原版版本时带 vanilla 过滤会一个版本都查不到，看起来像“网络失败”。
            "modpack" => null,
            _ => instance.Loader,
        };
        // 页面级互斥：两行同时点安装会并发写同一版本的 mods / ModCount。
        if (Interlocked.CompareExchange(ref _installGate, 1, 0) != 0)
        {
            StatusText = "已有安装任务正在进行，请等待它完成。";
            return;
        }
        var installer = row.IsCurseForge;
        row.IsInstalling = true;
        var retryInstance = instance;
        var task = LivelyCraft.Views.DownloadTaskRegistry.Begin(
            $"安装 {row.Title}", "资源", detail: row.Title,
            retry: () =>
            {
                _ = InstallAsync(row, retryInstance);
                return null;
            });
        row.StatusText = "";
        StatusText = "";
        ErrorText = "";
        // 递归前置安装结果：安装本体前后都据此汇总「已安装 / 已存在 / 不兼容 / 失败」。
        ModDependencyInstallReport? dependencyReport = null;
        // 前置解析 / 安装本身抛错时的提示：本体安装会覆盖状态提示，这里单独保留并汇总回去。
        string? dependencyWarning = null;
        try
        {
            if (installKind == "mod")
            {
                try
                {
                    // 先用一级依赖做确认弹窗（用户能看懂的前置），确认后再递归解析整棵依赖树。
                    var deps = installer
                        ? await AppServices.CurseForge.GetRequiredDependenciesAsync(row.Project.Id, instance.Version, loader)
                        : await AppServices.Modrinth.GetRequiredDependenciesAsync(row.Project.Id, instance.Version, loader);
                    if (deps.Count > 0)
                    {
                        var choice = LivelyCraft.Views.DependencyWindow.Ask(deps, instance);
                        if (choice == LivelyCraft.Views.DependencyResult.Cancel)
                        {
                            row.IsInstalling = false;
                            StatusText = "已取消安装。";
                            return;
                        }
                        if (choice == LivelyCraft.Views.DependencyResult.Install)
                        {
                            StatusText = $"正在解析「{row.Title}」的全部前置依赖…";
                            dependencyReport = await ModDependencyInstaller.InstallForProjectAsync(
                                row.Project.Source,
                                row.Project.Id,
                                installKind,
                                directory,
                                instance.Version,
                                loader,
                                progress: SetStatusFromAnyThread);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 前置查询 / 安装出错不阻断本体安装，但要明确告诉用户。
                    AppServices.Log("解析前置依赖失败：" + ex.Message);
                    dependencyWarning = "前置解析失败，已继续安装本体：" + ex.Message;
                    StatusText = dependencyWarning;
                }
            }

            var ok = installer
                ? await AppServices.CurseForge.InstallAsync(
                    row.Project.Id, installKind, directory, instance.Version, loader,
                    progress: SetStatusFromAnyThread)
                : installKind == "modpack"
                    ? await AppServices.Modrinth.InstallLatestModpackAsync(
                        _store, instance, row.Project.Id, instance.Version, loader,
                        SetStatusFromAnyThread)
                    : await AppServices.Modrinth.InstallAsync(
                        row.Project.Id, installKind, directory, instance.Version, loader);
            var dependencySummary = "";
            if (dependencyReport is not null && dependencyReport.HasAny)
            {
                dependencySummary = $" 前置：{dependencyReport.CountSummary}。";
            }
            if (dependencyWarning is not null)
            {
                dependencySummary += " " + dependencyWarning;
            }
            if (ok)
            {
                row.StatusText = "已安装";
                LivelyCraft.Views.DownloadTaskRegistry.Complete(task, $"{row.Title} 安装完成");
                if (installKind == "mod")
            {
                // 按 mods 目录实际数量重算，避免安装/替换/删除后计数漂移。
                var modsDir = System.IO.Path.Combine(PageUi.InstanceDir(_store, instance), "mods");
                instance.ModCount = System.IO.Directory.Exists(modsDir)
                    ? System.IO.Directory.GetFiles(modsDir, "*.jar").Length
                      + System.IO.Directory.GetFiles(modsDir, "*.jar.disabled").Length
                    : 0;
            }
                instance.Status = instance.Status == "ready" ? "ready" : instance.Status;
                _store.Save();
                StatusText = $"「{row.Title}」已安装到「{instance.Name}」。{dependencySummary}";
                if (dependencyReport is not null && dependencyReport.HasProblems)
                {
                    ShowDependencySummary(row.Title, dependencyReport);
                }
            }
            else
            {
                row.StatusText = "安装失败";
                LivelyCraft.Views.DownloadTaskRegistry.Fail(task, $"{row.Title} 安装失败");
                ErrorText = (installer
                    ? "CurseForge 安装没有完成，请检查 API Key、网络或该文件是否禁止第三方下载。"
                    : "安装没有完成，请检查网络后重试。") + dependencySummary;
                if (dependencyReport is not null && dependencyReport.HasProblems)
                {
                    ShowDependencySummary(row.Title, dependencyReport);
                }
            }
        }
        catch (Exception ex)
        {
            row.StatusText = "安装失败";
            ErrorText = "安装失败：" + ex.Message;
            if (dependencyReport is not null && dependencyReport.HasProblems)
            {
                ErrorText += $" 前置：{dependencyReport.CountSummary}。";
                ShowDependencySummary(row.Title, dependencyReport);
            }
            AppServices.Log(ErrorText);
        }
        finally
        {
            row.IsInstalling = false;
            Interlocked.Exchange(ref _installGate, 0);
            if (task.IsRunning)
            {
                LivelyCraft.Views.DownloadTaskRegistry.Cancel(task, $"{row.Title} 已取消或未完成");
            }
        }
    }

    /// <summary>
    /// 用现有消息对话框展示递归前置安装明细（已安装 / 已存在 / 不兼容 / 失败 / 提示）。
    /// 只要有不兼容、失败或可重试提示就弹一次，避免「悄悄漏装前置」。
    /// </summary>
    private static void ShowDependencySummary(string title, ModDependencyInstallReport report)
    {
        try
        {
            LivelyCraft.Views.MessageDialog.Show(
                null,
                "前置依赖安装结果",
                report.BuildSummaryText($"「{title}」的前置依赖处理结果："));
        }
        catch (Exception ex)
        {
            // 对话框打不开也不能让安装流程失败：完整明细已经写进状态提示 / 日志。
            AppServices.Log("显示前置依赖结果失败：" + ex.Message);
        }
    }

    /// <summary>递归安装的进度回调可能来自后台线程：统一回到 UI 线程再更新状态提示。</summary>
    private void SetStatusFromAnyThread(string text)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => StatusText = text));
            return;
        }
        StatusText = text;
    }

    /// <summary>
    /// 安装本地已有的整合包（.mrpack 或含 modrinth.index.json 的 .zip）到用户选中的版本。
    /// 仅整合包页可用；安装前同样弹窗确认目标版本，成功 / 失败都用页面状态文案提示。
    /// </summary>
    public async Task ImportExistingModPackAsync(string? packPath)
    {
        if (!ShowImportModPack || IsImportingModPack) return;

        if (string.IsNullOrWhiteSpace(packPath) || !File.Exists(packPath))
        {
            StatusText = "";
            ErrorText = "找不到整合包文件，请重新选择 .mrpack / .zip。";
            return;
        }

        // 整合包最终落到某个版本上，和在线安装一样先让用户确认目标版本。
        var instance = PickInstallInstance();
        if (instance is null)
        {
            SetInstallCancelledStatus();
            return;
        }
        ApplyInstallTarget(instance);

        var fileName = Path.GetFileName(packPath);
        IsImportingModPack = true;
        ErrorText = "";
        StatusText = $"正在安装整合包「{fileName}」…";
        try
        {
            var result = await ModPackInstaller.InstallAsync(_store, instance, packPath);
            _store.Save();
            if (result.Ok)
            {
                StatusText = $"整合包「{fileName}」已安装到「{instance.Name}」：成功 {result.Success} 个文件，失败 {result.Failed} 个。";
            }
            else
            {
                ErrorText = $"整合包「{fileName}」安装未完全成功：成功 {result.Success} 个，失败 {result.Failed} 个。{result.Error}";
                StatusText = "";
            }
        }
        catch (Exception ex)
        {
            ErrorText = "整合包安装失败：" + ex.Message;
            StatusText = "";
            AppServices.Log(ErrorText);
        }
        finally
        {
            IsImportingModPack = false;
        }
    }

    // ---------- 本地资源包 / 光影导入 ----------

    /// <summary>资源包 / 光影子页显示「导入本地资源包 / 导入本地光影」按钮。</summary>
    public bool ShowImportLocalPack => Kind is "resourcepack" or "shader";

    /// <summary>本页对应的本地目录名：资源包 resourcepacks / 光影 shaderpacks。</summary>
    private string LocalPackFolderName => Kind == "shader" ? "shaderpacks" : "resourcepacks";

    /// <summary>本地导入按钮文字：资源包页 / 光影页分别显示对应文案，导入中显示进度文案。</summary>
    public string ImportLocalPackButtonText => IsImportingLocalPack
        ? "导入中…"
        : Kind == "shader" ? "导入本地光影" : "导入本地资源包";

    /// <summary>本地导入按钮提示：说明目标版本与目录规则（目标固定为启动器当前活动版本）。</summary>
    public string ImportLocalPackToolTip
    {
        get
        {
            var instance = _store.ActiveInstance;
            return instance is null
                ? "还没有可用版本：请先在「版本」页创建版本后再导入。"
                : $"复制到启动器当前活动版本「{instance.Name}」的 {LocalPackFolderName} 目录；重名会自动加序号，不覆盖已有文件。";
        }
    }

    private bool _isImportingLocalPack;

    public bool IsImportingLocalPack
    {
        get => _isImportingLocalPack;
        private set
        {
            if (!Set(ref _isImportingLocalPack, value)) return;
            Notify(nameof(CanImportLocalPack), nameof(ImportLocalPackButtonText));
        }
    }

    public bool CanImportLocalPack => ShowImportLocalPack && !IsImportingLocalPack;

    /// <summary>
    /// 导入本地资源包 / 光影：把选中的 .zip 复制到启动器当前活动版本的 resourcepacks / shaderpacks 目录。
    /// 路径规则与游戏实际读取位置一致：版本隔离的版本用独立版本目录（PageUi.InstanceDir）；
    /// 共用游戏根目录的版本写到它所属的游戏根目录（Paths.OwnerGameDir，多游戏目录时不会串目录）。
    /// 目标目录里已有同名文件时自动加序号，绝不覆盖玩家已有的资源包 / 光影。
    /// 返回 null 表示当前子页不支持本地导入或已有导入任务在跑（此时按钮已禁用），调用方不必提示。
    /// </summary>
    public async Task<LocalPackImportResult?> ImportLocalPacksAsync(IReadOnlyList<string>? files)
    {
        if (!ShowImportLocalPack || IsImportingLocalPack) return null;

        var label = Kind == "shader" ? "光影" : "资源包";
        var picked = (files ?? Array.Empty<string>())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (picked.Count == 0)
        {
            StatusText = "";
            ErrorText = $"没有选择要导入的{label}文件。";
            return new LocalPackImportResult(true, ErrorText);
        }

        // 目标版本固定为启动器当前活动版本：页面顶部的「目标版本」只作为在线安装弹窗的默认值。
        var instance = _store.ActiveInstance;
        if (instance is null)
        {
            const string noInstance = "还没有可用版本：请先在「版本」页创建版本后再导入。";
            StatusText = "";
            ErrorText = noInstance;
            return new LocalPackImportResult(true, noInstance);
        }

        var contentRoot = instance.VersionIsolation
            ? PageUi.InstanceDir(_store, instance)
            : Paths.OwnerGameDir(instance.Path, _store.Settings.GameDir);
        var targetDir = Path.Combine(contentRoot, LocalPackFolderName);

        IsImportingLocalPack = true;
        ErrorText = "";
        StatusText = $"正在导入 {picked.Count} 个{label}文件…";
        try
        {
            // 资源包动辄几十上百 MB：复制放到后台线程，避免导入时界面卡住。
            var (imported, skipped, problems) = await Task.Run(() => CopyLocalPacks(picked, targetDir));
            var skippedText = skipped > 0 ? $"，{skipped} 个已在目录中" : "";
            StatusText = imported > 0
                ? $"已导入到「{instance.Name}」：{imported} 个{label}（{targetDir}）{skippedText}。"
                : "";

            if (problems.Count > 0)
            {
                ErrorText = $"{problems.Count} 个{label}未导入：" + string.Join("；", problems.Take(4))
                            + (problems.Count > 4 ? $"；另有 {problems.Count - 4} 条问题，详见启动器日志。" : "");
                AppServices.Log($"本地{label}导入到 {targetDir} 未完成：{string.Join("；", problems)}");
                return new LocalPackImportResult(true, imported > 0
                    ? $"已导入 {imported} 个{label}到「{instance.Name}」，另有 {problems.Count} 个失败。"
                    : $"{label}导入失败：{problems[0]}");
            }

            if (imported == 0)
            {
                return new LocalPackImportResult(false, skipped > 0
                    ? $"选中的{label}已经在「{instance.Name}」的目录中，无需重复导入。"
                    : $"没有可导入的{label}文件。");
            }

            return new LocalPackImportResult(false,
                $"已导入 {imported} 个{label}到「{instance.Name}」{skippedText}。");
        }
        catch (Exception ex)
        {
            // 兜底：单文件复制异常已在 CopyLocalPacks 内收集，这里只处理建目录之外的意外情况。
            StatusText = "";
            ErrorText = $"{label}导入失败：" + ex.Message;
            AppServices.Log($"本地{label}导入异常：{ex}");
            return new LocalPackImportResult(true, $"{label}导入失败：" + ex.Message);
        }
        finally
        {
            IsImportingLocalPack = false;
        }
    }

    /// <summary>
    /// 后台线程：把文件复制到目标目录，返回（导入数, 已在目录数, 问题清单）。
    /// 只接受 .zip（资源包 / 光影在游戏里都是压缩包）；同名时依次尝试「名称 (1).zip」…，不会覆盖已有文件。
    /// </summary>
    private static (int Imported, int Skipped, List<string> Problems) CopyLocalPacks(
        IReadOnlyList<string> files,
        string targetDir)
    {
        var imported = 0;
        var skipped = 0;
        var problems = new List<string>();
        try
        {
            Directory.CreateDirectory(targetDir);
        }
        catch (Exception ex)
        {
            problems.Add($"创建目录「{targetDir}」失败：{ex.Message}");
            return (0, 0, problems);
        }

        foreach (var source in files)
        {
            var fileName = Path.GetFileName(source);
            try
            {
                if (!File.Exists(source))
                {
                    problems.Add($"「{fileName}」不存在或已被移动。");
                    continue;
                }
                // 只认 .zip：其它格式复制过去也不会被游戏识别。
                if (!string.Equals(Path.GetExtension(source), ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"「{fileName}」不是 .zip 文件，已跳过。");
                    continue;
                }

                var samePath = Path.Combine(targetDir, fileName);
                if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(samePath),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // 选中的文件本来就在目标目录里：不重复复制，也不占用序号。
                    skipped++;
                    continue;
                }

                File.Copy(source, UniqueTargetPath(targetDir, fileName), overwrite: false);
                imported++;
            }
            catch (Exception ex)
            {
                problems.Add($"「{fileName}」复制失败：{ex.Message}");
            }
        }
        return (imported, skipped, problems);
    }

    /// <summary>
    /// 目标目录内不重复的文件名：重名时依次尝试「名称 (1).zip」「名称 (2).zip」…
    /// 只判断磁盘上是否已存在，保证导入不会覆盖玩家已有的资源包 / 光影。
    /// </summary>
    private static string UniqueTargetPath(string targetDir, string fileName)
    {
        var candidate = Path.Combine(targetDir, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(stem)) stem = "resource";
        var extension = Path.GetExtension(fileName);
        for (var index = 1; index <= 9999; index++)
        {
            candidate = Path.Combine(targetDir, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        // 极端情况（同名文件过万）退回带时间戳的名字，仍然保证不覆盖。
        return Path.Combine(targetDir, $"{stem} ({DateTime.Now:yyyyMMddHHmmssfff}){extension}");
    }

    public void OpenInstanceFolder()
    {
        if (SelectedInstance is { } instance) PageUi.OpenFolder(PageUi.InstanceDir(_store, instance));
    }
}
