using System.Globalization;
using System.IO;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>光影前置项（Iris / Sodium / Fabric API / OptiFine）的检测结果，供「版本设置 → 光影」展示。</summary>
public sealed class ShaderPrerequisiteItem
{
    /// <summary>稳定键：iris / sodium / fabric-api / optifine。</summary>
    public string Key { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>Modrinth 项目 id；空串表示不自动安装（OptiFine）。</summary>
    public string ProjectId { get; init; } = "";

    /// <summary>角色说明：必需 / 建议 / 推荐 / 兼容版替代 / 需要 / 需先装加载器 / 不适用 / 已启用。</summary>
    public string RequirementLabel { get; init; } = "";

    public bool Installed { get; init; }

    /// <summary>缺失时是否用红色徽标强调（Fabric / Quilt 的自动安装项；其它加载器走手动引导，用中性徽标）。</summary>
    public bool Required { get; init; }

    /// <summary>是否属于「一键安装光影前置」会安装的项。</summary>
    public bool IsAutoInstall { get; init; }

    /// <summary>缺失且需要红色徽标强调（当前只有 Fabric / Quilt 的自动安装项为 true）。</summary>
    public bool MissingRequired => Required && !Installed;

    /// <summary>已检测到哪个文件，或缺失时说明需要什么。</summary>
    public string DetailText { get; init; } = "";

    public string StatusText => Installed ? "已安装" : "未安装";
}

/// <summary>某个版本的光影前置检测报告（纯数据，可单测）。</summary>
public sealed class ShaderPrerequisiteReport
{
    public string LoaderKey { get; init; } = "vanilla";
    public string LoaderLabel { get; init; } = "原版";
    public string GameVersion { get; init; } = "";

    /// <summary>当前加载器下需要展示的前置项（Fabric / Quilt：Iris、Sodium、Fabric API；其它加载器：OptiFine、Iris、Sodium）。</summary>
    public IReadOnlyList<ShaderPrerequisiteItem> Items { get; init; } = Array.Empty<ShaderPrerequisiteItem>();

    /// <summary>「一键安装光影前置」仍需安装的项，顺序固定为 Iris → Sodium → Fabric API；非 Fabric / Quilt 时为空。</summary>
    public IReadOnlyList<ShaderPrerequisiteItem> MissingAutoInstall { get; init; } = Array.Empty<ShaderPrerequisiteItem>();

    /// <summary>当前加载器是否支持一键安装（Fabric / Quilt）。</summary>
    public bool AutoInstallSupported { get; init; }

    /// <summary>按当前加载器的口径，光影前置是否已经可用。</summary>
    public bool IsReady { get; init; }

    /// <summary>状态徽标文案：前置齐全 / 缺少 N 项 / 需要 OptiFine 或 Iris + Sodium 等。</summary>
    public string StateText { get; init; } = "";

    public string GuideText { get; init; } = "";

    public string MetaText => $"{LoaderLabel} · {(string.IsNullOrWhiteSpace(GameVersion) ? "版本未指定" : GameVersion.Trim())}";
}

/// <summary>
/// 光影前置引导的纯逻辑：按 mods 目录里的 jar 文件名检测 Iris / Sodium / Fabric API / OptiFine，
/// 决定当前加载器需要展示的项与引导文案，并挑选要安装的 release 版本。
/// 不发起网络请求、不写盘（jar 计数只读目录），便于测试；实际下载安装在「版本设置」页完成。
/// </summary>
public static class ShaderPrerequisiteService
{
    public const string IrisProjectId = "iris";
    public const string SodiumProjectId = "sodium";
    public const string FabricApiProjectId = "fabric-api";

    /// <summary>加载器归一化：空值 / null 当原版，其余转小写；未知加载器同样按原版处理。</summary>
    public static string NormalizeLoader(string? loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "fabric" => "fabric",
        "quilt" => "quilt",
        "forge" => "forge",
        "neoforge" => "neoforge",
        "optifine" => "optifine",
        _ => "vanilla",
    };

    public static string LoaderLabel(string? loader) => NormalizeLoader(loader) switch
    {
        "fabric" => "Fabric",
        "quilt" => "Quilt",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "optifine" => "OptiFine",
        _ => "原版",
    };

    /// <summary>只有 Fabric / Quilt 提供一键安装 Iris + Sodium + Fabric API；其它加载器只展示手动引导。</summary>
    public static bool IsAutoInstallLoader(string? loader) => NormalizeLoader(loader) is "fabric" or "quilt";

    /* ---------------- 文件名检测规则 ---------------- */

    /// <summary>
    /// 启用中的模组 jar：必须以 .jar 结尾（大小写不敏感），且不能是 .jar.disabled / .disabled 之类的禁用文件。
    /// 「iris.jar.disabled」因此不会参与检测。
    /// </summary>
    public static bool IsActiveJarName(string? fileName)
    {
        var name = NameOf(fileName);
        if (name.Length == 0) return false;
        if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) return false;
        return name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Iris：启用的 jar 文件名包含 iris（大小写不敏感）。</summary>
    public static bool IsIrisJar(string? fileName)
        => IsActiveJarName(fileName) && NameOf(fileName).Contains("iris", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sodium：启用的 jar 文件名以 sodium 开头（大小写不敏感，对应 sodium*.jar）。</summary>
    public static bool IsSodiumJar(string? fileName)
        => IsActiveJarName(fileName) && NameOf(fileName).StartsWith("sodium", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fabric API：启用的 jar 文件名包含 fabric-api（兼容 fabric_api 命名与带前缀的相关构建）。</summary>
    public static bool IsFabricApiJar(string? fileName)
    {
        if (!IsActiveJarName(fileName)) return false;
        var name = NameOf(fileName);
        return name.Contains("fabric-api", StringComparison.OrdinalIgnoreCase)
               || name.Contains("fabric_api", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>OptiFine：启用的 jar 文件名包含 optifine（大小写不敏感，如 OptiFine_1.20.1_HD_U_I6.jar）。</summary>
    public static bool IsOptiFineJar(string? fileName)
        => IsActiveJarName(fileName) && NameOf(fileName).Contains("optifine", StringComparison.OrdinalIgnoreCase);

    private static string NameOf(string? fileName)
    {
        var text = (fileName ?? "").Trim();
        if (text.Length == 0) return "";
        try
        {
            return Path.GetFileName(text);
        }
        catch
        {
            // 极端非法路径字符不该让检测抛异常：退化为按传入文本匹配。
            return text;
        }
    }

    /// <summary>读取 &lt;instanceDir&gt;/mods 下启用中的 jar 文件名（排除 .disabled），按名称排序；目录不存在 / 无权限时返回空列表。</summary>
    public static IReadOnlyList<string> ReadActiveJarNames(string instanceDir)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(instanceDir)) return names;
        try
        {
            var modsDir = Path.Combine(instanceDir, "mods");
            if (!Directory.Exists(modsDir)) return names;
            foreach (var file in Directory.EnumerateFiles(modsDir))
            {
                var name = Path.GetFileName(file);
                if (IsActiveJarName(name)) names.Add(name);
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("读取模组目录失败（光影前置检测）：" + ex.Message);
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    /// <summary>
    /// 统计 &lt;instanceDir&gt;/mods 下 .jar 文件数量（不含 .jar.disabled），与 LauncherService 的 ModCount 口径一致。
    /// 安装完光影前置后用它回写 Instance.ModCount。
    /// </summary>
    public static int CountModJars(string instanceDir)
    {
        if (string.IsNullOrWhiteSpace(instanceDir)) return 0;
        try
        {
            var modsDir = Path.Combine(instanceDir, "mods");
            if (!Directory.Exists(modsDir)) return 0;
            return Directory.EnumerateFiles(modsDir)
                .Count(file => file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return 0;
        }
    }

    /* ---------------- 检测与引导 ---------------- */

    /// <summary>
    /// 检测指定版本目录的 mods，并按加载器生成展示项、状态与引导：
    /// Fabric / Quilt → Iris + Sodium + Fabric API（可一键安装）；
    /// Forge → OptiFine 推荐、Iris / Sodium 兼容版替代；
    /// NeoForge → Iris + Sodium（手动安装），OptiFine 标为不适用；
    /// 原版 → 需要先安装 Fabric / Forge 或改用 OptiFine；
    /// OptiFine 加载器 → 视为已满足光影前置，Iris / Sodium 标为不适用。
    /// </summary>
    public static ShaderPrerequisiteReport Detect(string instanceDir, string? loader, string? gameVersion = null)
    {
        var loaderKey = NormalizeLoader(loader);
        var loaderLabel = LoaderLabel(loaderKey);
        var jars = ReadActiveJarNames(instanceDir);
        var irisFile = jars.FirstOrDefault(IsIrisJar) ?? "";
        var sodiumFile = jars.FirstOrDefault(IsSodiumJar) ?? "";
        var fabricApiFile = jars.FirstOrDefault(IsFabricApiJar) ?? "";
        var optiFineFile = jars.FirstOrDefault(IsOptiFineJar) ?? "";
        var optiFineByLoader = loaderKey == "optifine";
        var optiFineInstalled = optiFineByLoader || optiFineFile.Length > 0;

        var items = new List<ShaderPrerequisiteItem>();
        bool isReady;
        string stateText;
        string guideText;

        if (loaderKey is "fabric" or "quilt")
        {
            var isQuilt = loaderKey == "quilt";
            items.Add(Item(IrisProjectId, "Iris", "必需", irisFile,
                "未检测到 iris*.jar：Iris 是光影加载器，负责在游戏内加载光影包", autoInstall: true, required: true));
            items.Add(Item(SodiumProjectId, "Sodium", "必需", sodiumFile,
                "未检测到 sodium*.jar：Iris 需要 Sodium 提供渲染优化", autoInstall: true, required: true));
            items.Add(Item(FabricApiProjectId, "Fabric API", "建议", fabricApiFile,
                "未检测到 fabric-api*.jar：Fabric API 是许多模组与光影依赖的基础前置", autoInstall: true, required: true));

            isReady = items.All(item => item.Installed);
            var missing = items.Count(item => !item.Installed);
            stateText = isReady ? "前置齐全" : $"缺少 {missing} 项";
            guideText = isReady
                ? (isQuilt
                    ? "当前使用 Quilt：Iris / Sodium / Fabric API 已齐全；重启游戏后，在「选项 → 视频设置 → 光影」中选择光影包即可。"
                    : "当前使用 Fabric：Iris / Sodium / Fabric API 已齐全；重启游戏后，在「选项 → 视频设置 → 光影」中选择光影包即可。")
                : (isQuilt
                    ? "当前使用 Quilt：光影需要 Iris + Sodium（Fabric API 通常也能在 Quilt 上使用，建议一并安装）。"
                      + "缺失项可点「一键安装光影前置」从 Modrinth 自动安装：Iris / Sodium 优先取 Quilt 版本，没有时回退 Fabric 版本；"
                      + "装好后重启游戏，在「选项 → 视频设置 → 光影」中选择光影包。"
                    : "当前使用 Fabric：光影需要 Iris + Sodium（再装 Fabric API 更稳妥）。"
                      + "缺失项可点「一键安装光影前置」从 Modrinth 自动安装；装好后重启游戏，在「选项 → 视频设置 → 光影」中选择光影包。");
        }
        else if (loaderKey == "forge")
        {
            items.Add(Item("optifine", "OptiFine", "推荐", optiFineFile,
                "未检测到 OptiFine*.jar：Forge 下推荐安装与 Forge 版本匹配的 OptiFine", autoInstall: false, required: false));
            items.Add(Item(IrisProjectId, "Iris", "兼容版替代", irisFile,
                "未检测到 iris*.jar：可选用 Iris + Sodium 的 Forge 兼容版本", autoInstall: false, required: false));
            items.Add(Item(SodiumProjectId, "Sodium", "兼容版替代", sodiumFile,
                "未检测到 sodium*.jar：需与 Iris 一起使用 Forge 兼容版本", autoInstall: false, required: false));

            isReady = optiFineInstalled || (irisFile.Length > 0 && sodiumFile.Length > 0);
            stateText = isReady ? "前置可用" : "需要 OptiFine 或 Iris + Sodium";
            guideText = "当前使用 Forge：光影前置不会自动安装。推荐安装与 Forge 版本匹配的 OptiFine；或使用 Iris + Sodium 的 Forge 兼容版本。"
                        + "可点「打开 Mod 管理」或「打开模组目录」手动放入 jar，装好后重启游戏并在游戏内「选项 → 视频设置 → 光影」中选择光影包。";
        }
        else if (loaderKey == "neoforge")
        {
            items.Add(Item(IrisProjectId, "Iris", "需要", irisFile,
                "未检测到 iris*.jar：请手动安装与游戏版本、NeoForge 版本匹配的 Iris", autoInstall: false, required: false));
            items.Add(Item(SodiumProjectId, "Sodium", "需要", sodiumFile,
                "未检测到 sodium*.jar：请手动安装与 NeoForge 版本匹配的 Sodium", autoInstall: false, required: false));
            items.Add(Item("optifine", "OptiFine", "不适用", optiFineFile,
                "OptiFine 不支持 NeoForge，仅作检测；可改用 Forge 或 Iris + Sodium", autoInstall: false, required: false));

            isReady = irisFile.Length > 0 && sodiumFile.Length > 0;
            stateText = isReady ? "前置可用" : "需要 Iris + Sodium";
            guideText = "当前使用 NeoForge：光影前置不会自动安装。请安装与游戏版本、NeoForge 版本匹配的 Iris + Sodium（部分版本还需其它前置）。"
                        + "可点「打开 Mod 管理」或「打开模组目录」手动安装，装好后重启游戏并在游戏内「选项 → 视频设置 → 光影」中选择光影包。";
        }
        else if (optiFineByLoader)
        {
            items.Add(Item("optifine", "OptiFine", "已启用", optiFineFile,
                "当前版本使用 OptiFine 加载器，已自带光影支持", autoInstall: false, required: false,
                installedByLoader: true));
            items.Add(Item(IrisProjectId, "Iris", "不适用", irisFile,
                "使用 OptiFine 时无需安装 Iris", autoInstall: false, required: false));
            items.Add(Item(SodiumProjectId, "Sodium", "不适用", sodiumFile,
                "使用 OptiFine 时无需安装 Sodium", autoInstall: false, required: false));

            isReady = true;
            stateText = "OptiFine 已就绪";
            guideText = "当前版本使用 OptiFine 加载器：已自带光影支持，无需再安装 Iris / Sodium（OptiFine 与 Iris 通常不兼容）。"
                        + "把光影包导入上方 shaderpacks 后，在游戏内「选项 → 视频设置 → 光影」选择即可。";
        }
        else
        {
            items.Add(Item("optifine", "OptiFine", "推荐", optiFineFile,
                "未检测到 OptiFine：可改用 OptiFine 加载器，或先安装 Forge 再装 OptiFine", autoInstall: false, required: false));
            items.Add(Item(IrisProjectId, "Iris", "需先装加载器", irisFile,
                "未检测到 iris*.jar：原版需先安装 Fabric 或 Forge", autoInstall: false, required: false));
            items.Add(Item(SodiumProjectId, "Sodium", "需先装加载器", sodiumFile,
                "未检测到 sodium*.jar：原版需先安装 Fabric 或 Forge", autoInstall: false, required: false));

            // 原版不能加载 mods 里的 jar：即使目录里有相关文件，也需要先换加载器或改用 OptiFine 加载器。
            isReady = false;
            stateText = "需要先安装加载器";
            guideText = "当前是原版：原版无法直接加载 Iris / Sodium。请先到「修改版本」安装 Fabric 或 Forge（再装 Iris + Sodium），或改用 OptiFine 加载器；"
                        + "也可点「打开 Mod 管理」查看已放入的 jar。装好后重启游戏并在游戏内「选项 → 视频设置 → 光影」中选择光影包。";
        }

        var missingAutoInstall = items.Where(item => item.IsAutoInstall && !item.Installed).ToList();
        return new ShaderPrerequisiteReport
        {
            LoaderKey = loaderKey,
            LoaderLabel = loaderLabel,
            GameVersion = (gameVersion ?? "").Trim(),
            Items = items,
            MissingAutoInstall = missingAutoInstall,
            AutoInstallSupported = IsAutoInstallLoader(loaderKey),
            IsReady = isReady,
            StateText = stateText,
            GuideText = guideText,
        };
    }

    /// <summary>
    /// 生成一个展示项：已安装时详情写「已检测到文件」；缺失时写缺失说明。
    /// <paramref name="installedByLoader"/> 用于 OptiFine 加载器（没有对应 jar 也算已安装）。
    /// </summary>
    private static ShaderPrerequisiteItem Item(
        string key,
        string name,
        string requirementLabel,
        string matchedFile,
        string missingDetail,
        bool autoInstall,
        bool required,
        bool installedByLoader = false)
    {
        var installed = installedByLoader || matchedFile.Length > 0;
        var detail = installed
            ? (matchedFile.Length > 0
                ? (installedByLoader ? $"当前版本使用 OptiFine 加载器；mods 中检测到 {matchedFile}" : $"已检测到 {matchedFile}")
                : (installedByLoader ? "当前版本使用 OptiFine 加载器，已自带光影支持" : missingDetail))
            : missingDetail;
        return new ShaderPrerequisiteItem
        {
            Key = key,
            Name = name,
            ProjectId = key == "optifine" ? "" : key,
            RequirementLabel = requirementLabel,
            Installed = installed,
            Required = required,
            IsAutoInstall = autoInstall,
            DetailText = detail,
        };
    }

    /* ---------------- 自动安装：加载器回退与版本选择 ---------------- */

    /// <summary>
    /// 查询 Modrinth 版本时按顺序尝试的加载器：
    /// Fabric → fabric；Quilt 下 Iris / Sodium 先 quilt 再回退 fabric；Fabric API 始终以 fabric 优先（Quilt 也兼容 Fabric API）。
    /// </summary>
    public static IReadOnlyList<string> CandidateLoaders(string? loader, string projectId)
    {
        var loaderKey = NormalizeLoader(loader);
        if (loaderKey is not ("fabric" or "quilt")) return Array.Empty<string>();

        if (string.Equals(projectId, FabricApiProjectId, StringComparison.OrdinalIgnoreCase))
        {
            return loaderKey == "quilt" ? new[] { "fabric", "quilt" } : new[] { "fabric" };
        }

        return loaderKey == "quilt" ? new[] { "quilt", "fabric" } : new[] { "fabric" };
    }

    /// <summary>
    /// 从 Modrinth 版本列表里挑选要安装的版本：
    /// 只看 DownloadUrl 非空的项；优先 VersionType == "release"，没有 release 时回退到任意可下载版本；
    /// 在候选里按 PublishedAt 取最新（无日期时保持列表顺序，Modrinth 默认从新到旧）。
    /// </summary>
    public static ResourceVersion? SelectLatestInstallableVersion(IReadOnlyList<ResourceVersion>? versions)
    {
        if (versions is null || versions.Count == 0) return null;
        var downloadable = versions
            .Where(version => version is not null && !string.IsNullOrWhiteSpace(version.DownloadUrl))
            .ToList();
        if (downloadable.Count == 0) return null;

        var releases = downloadable
            .Where(version => string.Equals(version.VersionType?.Trim(), "release", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var candidates = releases.Count > 0 ? releases : downloadable;

        ResourceVersion? best = null;
        var bestHasDate = false;
        var bestDate = DateTimeOffset.MinValue;
        foreach (var candidate in candidates)
        {
            var hasDate = TryParsePublishedAt(candidate.DatePublished, out var published);
            if (best is null)
            {
                best = candidate;
                bestHasDate = hasDate;
                bestDate = hasDate ? published : DateTimeOffset.MinValue;
                continue;
            }
            // 有可解析的发布时间且比当前最新更晚才替换；两边都没时间时保留列表里靠前的（Modrinth 默认最新在前）。
            if (hasDate && (!bestHasDate || published > bestDate))
            {
                best = candidate;
                bestHasDate = true;
                bestDate = published;
            }
        }
        return best;
    }

    private static bool TryParsePublishedAt(string? value, out DateTimeOffset published)
    {
        published = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out published))
        {
            return true;
        }
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds))
        {
            try
            {
                published = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }
        return false;
    }
}
