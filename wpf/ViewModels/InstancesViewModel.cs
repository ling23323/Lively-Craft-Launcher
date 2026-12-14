using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.Views;

namespace LivelyCraft.ViewModels;

/// <summary>新建版本面板里「Minecraft 版本」下拉框的一项。</summary>
public sealed class InstanceVersionOption
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "release";

    /// <summary>类型的中文标注。</summary>
    public string TypeLabel => VersionTypeLabel(Type);

    /// <summary>下拉框里显示的文案：版本号 · 类型。</summary>
    public string Display => $"{Id} · {TypeLabel}";

    public override string ToString() => Display;

    /// <summary>Mojang 版本清单里的 type 字段 → 中文标注。</summary>
    public static string VersionTypeLabel(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "release" or "" => "正式版",
        "snapshot" => "快照",
        "old_beta" => "远古 Beta",
        "old_alpha" => "远古 Alpha",
        "april_fools" => "愚人节版",
        _ => type ?? "正式版",
    };
}

/// <summary>版本页「游戏目录」列表里的一项。</summary>
public sealed class GameDirOption : PageVmBase
{
    public GameDirOption(string path) => Path = path;

    /// <summary>游戏目录（.minecraft）的绝对路径。</summary>
    public string Path { get; }

    private bool _isCurrent;

    /// <summary>是否为当前使用的游戏目录（视图里高亮这一行）。</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set => Set(ref _isCurrent, value);
    }

    private bool _canRemove = true;

    /// <summary>
    /// 是否允许从列表移除这一条记录（至少保留一个目录）。
    /// 视图里下拉框每一行的 ✕ 直接绑定它：ComboBox 的弹出层是独立的视觉树，
    /// RelativeSource AncestorType=UserControl 在弹出层里不一定找得到外层的 DataContext，
    /// 所以把「能否移除」放在条目自身上，下拉项里的 ✕ 才能正确显示禁用状态。
    /// </summary>
    public bool CanRemove
    {
        get => _canRemove;
        set => Set(ref _canRemove, value);
    }

    /// <summary>下拉框显示用：过长的路径从中间省略，完整路径放在 ToolTip。</summary>
    public string Display => Path.Length <= 40 ? Path : Path[..16] + "…" + Path[^20..];

    public override string ToString() => Display;
}

/// <summary>版本列表中的一行。</summary>
public sealed class InstanceRow : PageVmBase
{
    public InstanceRow(Instance instance, string gameDir, bool showRepairAction = true)
    {
        Instance = instance;
        GameDir = string.IsNullOrWhiteSpace(gameDir) ? "" : gameDir;
        _showRepairAction = showRepairAction;
    }

    private readonly bool _showRepairAction;

    public Instance Instance { get; }

    /// <summary>版本所属的游戏目录（由版本路径反推），版本列表按它分组。</summary>
    public string GameDir { get; }

    public string Id => Instance.Id;
    public string Name => Instance.Name;
    public string Initial => string.IsNullOrWhiteSpace(Instance.Name) ? "?" : Instance.Name[..1].ToUpperInvariant();

    public string VersionText => string.IsNullOrWhiteSpace(Instance.Version)
        ? $"{LoaderText(Instance.Loader)} · 未指定版本"
        : $"{Instance.Version} · {LoaderText(Instance.Loader)}{(string.IsNullOrWhiteSpace(Instance.LoaderVersion) ? "" : " " + Instance.LoaderVersion)}";

    public string MetaText => $"{LoaderText(Instance.Loader)}{(string.IsNullOrWhiteSpace(Instance.LoaderVersion) ? "" : " " + Instance.LoaderVersion)} · {Instance.ModCount} 个模组";
    public string PathText => string.IsNullOrWhiteSpace(Instance.Path) ? "使用默认目录" : Instance.Path;
    public string LastPlayedText => PageUi.FormatPlayed(Instance.LastPlayed);
    public string MemoryText => Instance.MemoryMb is { } mb ? PageUi.MemoryText(mb) : "跟随全局设置";

    /// <summary>版本使用的 Java：指定了路径就显示该路径，否则显示自动选择。</summary>
    public string JavaText => string.IsNullOrWhiteSpace(Instance.JavaPath)
        ? "自动选择"
        : PageUi.ShortPath(Instance.JavaPath, 36);
    public string CreatedText => PageUi.FormatPlayed(Instance.CreatedAt, "未知");
    public bool Favorite => Instance.Favorite;
    public string FavoriteGlyph => Instance.Favorite ? "★" : "☆";
    public string FavoriteActionText => Instance.Favorite ? "取消收藏" : "收藏";

    /// <summary>只有开启版本隔离的版本才有独立目录可克隆（右键菜单据此禁用「克隆版本」）。</summary>
    public bool CanClone => Instance.VersionIsolation;

    /// <summary>右键菜单「克隆版本」的提示：共享目录的版本说明为什么不能克隆。</summary>
    public string CloneHint => CanClone
        ? "复制这个版本的全部文件，生成一个独立副本"
        : "该版本与游戏根目录共享，不能安全克隆；请先开启版本隔离";

    /// <summary>是否是 OptiFine 版本（版本设置里会显示手动安装提示）。</summary>
    public bool IsOptiFine => IsOptiFineLoader(Instance.Loader);

    public string StatusLabel => Instance.Status switch
    {
        "installing" => "安装中",
        "error" or "broken" => "需要修复",
        "ready" or "" or null => "",
        _ => Instance.Status,
    };

    public bool ShowStatus => StatusLabel.Length > 0;

    /// <summary>版本是否处于需要修复 / 安装不完整状态。</summary>
    public bool NeedsRepair => Instance.Status is "error" or "broken";

    /* ---------------- 分类分组（PCL2 风格：可安装 Mod / 常规版本 / 错误的版本） ---------------- */

    /// <summary>分类分组的三个分组名（显示顺序由 ClassGroupOrder 固定）。</summary>
    public const string ClassGroupMod = "可安装 Mod";
    public const string ClassGroupNormal = "常规版本";
    public const string ClassGroupError = "错误的版本";

    /// <summary>
    /// 分类分组名：装了可安装 Mod 的加载器（fabric / forge / neoforge / quilt 等）→ 可安装 Mod；
    /// 安装出错或文件缺失 → 错误的版本；其余（原版 / 未指定 / OptiFine）→ 常规版本。
    /// 注意：已安装但状态为 "installing" 的版本不算错误，按加载器归到前两组。
    /// </summary>
    public string ClassGroup => NeedsRepair
        ? ClassGroupError
        : HasModLoader(Instance.Loader) ? ClassGroupMod : ClassGroupNormal;

    /// <summary>分类分组的排序键：可安装 Mod(0) → 常规版本(1) → 错误的版本(2)。</summary>
    public int ClassGroupOrder => NeedsRepair ? 2 : HasModLoader(Instance.Loader) ? 0 : 1;

    /// <summary>是否装了可安装 Mod 的加载器（原版、OptiFine 与空值不算；大小写不敏感）。</summary>
    public static bool HasModLoader(string? loader)
    {
        var text = (loader ?? "").Trim();
        return text.Length > 0
               && !string.Equals(text, "vanilla", StringComparison.OrdinalIgnoreCase)
               && !string.Equals(text, "optifine", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>是否在版本行尾显示「修复」按钮（可在 设置 → 启动 中关闭）。</summary>
    public bool ShowRepairAction => NeedsRepair && _showRepairAction;

    /// <summary>加载器下标（模板据此切换图标底色；与 Instance.Loader 保持一致）。</summary>
    public string Loader => Instance.Loader;

    /// <summary>版本自定义图标路径；为空时模板只显示内置加载器图标。</summary>
    public string? IconPath => Instance.IconPath;

    /// <summary>
    /// 版本行 / 详情的图标（PCL2 风格 32×32 PNG）：安装出错 → error.png（红石块）；
    /// 其余按加载器取 fabric / forge / neoforge / quilt / optifine，原版与未知加载器 → vanilla.png（草方块）。
    /// 静态字典缓存已冻结的 BitmapImage，列表虚拟化反复求值不会重复解码。
    /// </summary>
    public ImageSource? Icon => LoadVersionIcon(Instance);

    /// <summary>内置版本图标缓存（文件名 → 已冻结图片；null 表示加载失败，避免反复重试）。</summary>
    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>按状态 / 加载器选择内置图标并加载；资源缺失或解码失败时返回 null（界面只留圆角底色）。</summary>
    private static ImageSource? LoadVersionIcon(Instance instance)
    {
        var name = instance.Status is "error" or "broken"
            ? "error"
            : (instance.Loader ?? "").Trim().ToLowerInvariant() switch
            {
                "fabric" => "fabric",
                "legacyfabric" => "legacyfabric",
                "forge" => "forge",
                "neoforge" => "neoforge",
                "quilt" => "quilt",
                "optifine" => "optifine",
                _ => "vanilla",
            };
        lock (IconCache)
        {
            if (IconCache.TryGetValue(name, out var cached)) return cached;
        }
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri($"pack://application:,,,/Assets/version-icons/{name}.png", UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            lock (IconCache) { IconCache[name] = image; }
            return image;
        }
        catch
        {
            lock (IconCache) { IconCache[name] = null; }
            return null;
        }
    }

    public void Refresh() => OnPropertyChanged(string.Empty);


    /// <summary>加载器下标 → 中文名（含 OptiFine）。</summary>
    public static string LoaderText(string? loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "vanilla" or "" => "原版",
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        "optifine" => "OptiFine",
        _ => loader ?? "原版",
    };

    public static bool IsOptiFineLoader(string? loader)
        => string.Equals((loader ?? "").Trim(), "optifine", StringComparison.OrdinalIgnoreCase);
}

/// <summary>版本页。</summary>
public sealed class InstancesViewModel : PageVmBase
{
    private readonly Store _store;
    private readonly string _sub;
    private string _javaText = "";
    private string _javaDetectedText = "";

    private InstanceRow? _selected;

    // 多选状态（由视图层从 ListBox.SelectedItems 同步；批量操作以它为准）。
    private readonly List<InstanceRow> _multiSelected = new();
    private bool _isCreating;
    private bool _isBusy;
    /// <summary>「添加账户」选择器打开期间为 true，防止弹窗时重复点击再开一个对话框。</summary>
    private bool _accountPrompting;
    private string _newName = "";
    private string _newVersion = "1.20.1";
    private string _newLoader = "vanilla";
    private string _newPath = "";
    private string _newError = "";
    private double _progressPercent;
    private string _progressStage = "";
    private string _progressDetail = "";
    private string _statusText = "";
    private string _errorText = "";

    // ---------- 版本下拉 ----------
    private readonly List<InstanceVersionOption> _allVersionOptions = new();
    private bool _isLoadingVersions;
    private bool _versionsLoaded;
    private string _versionListError = "";
    private string _versionSearch = "";
    private InstanceVersionOption? _selectedVersionOption;
    private bool _showManualVersionInput;

    // ---------- 多游戏目录 ----------
    private GameDirOption? _selectedGameDir;
    private GameDirOption? _selectedNewGameDir;

    // ---------- 版本设置 ----------
    private string _instanceMemoryText = "";
    private string _instanceJavaPath = "";
    private string _instanceJvmArgs = "";
    private string _instanceGameArgs = "";
    private bool _instanceVersionIsolation = true;
    private string _instancePreLaunchCommand = "";
    private string _instancePostExitCommand = "";

    public InstancesViewModel(Store store, string sub)
    {
        _store = store;
        _sub = string.IsNullOrWhiteSpace(sub) ? "all" : sub;

        // Java 检测放后台：首次检测要扫目录并启动 java.exe，同步执行会卡住版本页首帧。
        // 有缓存时直接用（纯内存读取），否则先给空列表，检测完成后再刷新下拉框。
        ApplyJavaOptions(AppServices.Java.Cached);
        if (AppServices.Java.Cached is null) _ = LoadJavaAsync();

        SyncGameDirs();
        AutoDetectOfficialMinecraft();
        Reload();

        // 版本列表在后台异步拉取，失败时允许手动输入。
        _ = EnsureVersionsLoadedAsync();
    }

    public ObservableCollection<InstanceRow> Instances { get; } = new();

    private string _searchText = "";
    /// <summary>版本列表搜索（名称 / 版本 / 加载器 / 目录）。</summary>
    public string SearchText
    {
        get => _searchText;
        set { if (_searchText == value) return; _searchText = value ?? ""; Notify(nameof(SearchText)); }
    }

    public IReadOnlyList<string> SortModes { get; } = new[] { "默认", "名称", "最近游玩", "创建时间" };

    private string _sortMode = "默认";
    public string SortMode
    {
        get => _sortMode;
        set { if (_sortMode == value) return; _sortMode = string.IsNullOrWhiteSpace(value) ? "默认" : value; Notify(nameof(SortMode)); }
    }

    // ---------- 分组方式（PCL2 默认按「版本分类」分组；可切换为按「游戏目录」分组） ----------
    private const string GroupByDir = "游戏目录";
    private const string GroupByClass = "版本分类";

    /// <summary>版本列表的分组方式选项；第一项是默认值，PCL2 风格默认按「版本分类」分组。</summary>
    public IReadOnlyList<string> GroupModes { get; } = new[] { GroupByClass, GroupByDir };

    private string _groupMode = GroupByClass;

    /// <summary>当前分组方式；变化后视图会重建分组描述（GroupDescriptions）。</summary>
    public string GroupMode
    {
        get => _groupMode;
        set
        {
            // 只认「版本分类 / 游戏目录」两种值：绑定偶发 null / 未知值（下拉框重建）时保持当前模式，
            // 避免默认的「版本分类」被归一化成「游戏目录」。
            if (!string.Equals(value, GroupByClass, StringComparison.Ordinal)
                && !string.Equals(value, GroupByDir, StringComparison.Ordinal)) return;
            if (!Set(ref _groupMode, value)) return;
            Notify(nameof(IsGroupByClass), nameof(ListGroupTitle));
        }
    }

    /// <summary>当前是否为「按版本分类」分组（视图据此选择分组字段与排序键）。</summary>
    public bool IsGroupByClass => string.Equals(_groupMode, GroupByClass, StringComparison.Ordinal);

    /// <summary>列表标题文案随分组方式变化。</summary>
    public string ListGroupTitle => IsGroupByClass ? "全部版本 · 按版本分类" : "全部版本 · 按游戏目录分组";

    // ---------- 页头 ----------
    public string Title => _sub switch
    {
        "favorite" => "收藏",
        _ => "版本",
    };

    public string Subtitle => _sub switch
    {
        "favorite" => "把常玩的版本收藏起来，随时启动。",
        _ => "管理你的游戏版本：启动、查看目录、创建新的版本。",
    };

    public IReadOnlyList<JavaChoice> JavaOptions { get; private set; } = Array.Empty<JavaChoice>();

    public JavaChoice SelectedJavaChoice
    {
        get => JavaOptions.FirstOrDefault(option => string.Equals(option.Path, _store.Settings.JavaPath, StringComparison.OrdinalIgnoreCase))
               ?? JavaOptions.FirstOrDefault() ?? new JavaChoice { Label = "自动选择", Path = "" };
        set
        {
            if (value is null) return;
            _store.Settings.JavaPath = value.Path;
            _store.Save();
            OnPropertyChanged(nameof(SelectedJavaChoice));
            OnPropertyChanged(nameof(JavaText));
        }
    }

    /// <summary>Java 下拉框用索引绑定：选项列表异步刷新后也能稳定选中（SelectedItem/SelectedValue 在空字符串项上不可靠）。</summary>
    public int SelectedJavaIndex
    {
        get
        {
            var list = JavaOptions;
            var path = _store.Settings.JavaPath ?? "";
            for (var i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Path, path, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return list.Count > 0 ? 0 : -1;
        }
        set
        {
            // ItemsSource 刚填充时 ComboBox 会先把 SelectedIndex 推成 -1：这里忽略并让绑定重新读取当前索引。
            if (value < 0)
            {
                OnPropertyChanged();
                return;
            }
            if (value >= JavaOptions.Count) return;
            var path = JavaOptions[value].Path ?? "";
            if (string.Equals(_store.Settings.JavaPath, path, StringComparison.OrdinalIgnoreCase)) return;
            _store.Settings.JavaPath = path;
            _store.Save();
            OnPropertyChanged(nameof(SelectedJavaChoice));
            OnPropertyChanged(nameof(JavaText));
            OnPropertyChanged();
        }
    }

        public string JavaText => string.IsNullOrWhiteSpace(_store.Settings.JavaPath)
        ? _javaText
        : "手动 · " + PageUi.ShortPath(_store.Settings.JavaPath, 32);

    /// <summary>把 Java 检测结果写进下拉框 / 提示文案（缓存与后台检测完成时共用）。</summary>
    private void ApplyJavaOptions(IReadOnlyList<JavaRuntime>? javas)
    {
        var list = javas ?? Array.Empty<JavaRuntime>();
        _javaText = list.Count == 0 ? "未检测到 Java" : $"Java {list[0].Major} · {list[0].Vendor}";
        var options = new List<JavaChoice> { new JavaChoice { Label = "自动选择", Path = "" } };
        options.AddRange(list.Select(j => new JavaChoice { Label = $"Java {j.Major} · {j.Vendor}", Path = j.Path }));
        JavaOptions = options;
        _javaDetectedText = list.Count == 0
            ? (javas is null ? "正在检测 Java…" : "未检测到 Java；可留空自动选择，或先到设置页安装 Java。")
            : "已检测到：" + string.Join("；", list.Take(3).Select(j => $"Java {j.Major}（{j.Path}）"));
        OnPropertyChanged(nameof(JavaOptions));
        OnPropertyChanged(nameof(SelectedJavaChoice));
        OnPropertyChanged(nameof(SelectedJavaIndex));
        OnPropertyChanged(nameof(JavaText));
        OnPropertyChanged(nameof(DetectedJavaHint));
    }

    /// <summary>后台检测 Java，完成后回 UI 线程刷新下拉框。</summary>
    private async Task LoadJavaAsync()
    {
        try
        {
            var javas = await AppServices.Java.DetectAsync().ConfigureAwait(true);
            ApplyJavaOptions(javas);
        }
        catch (Exception ex)
        {
            AppServices.Log("检测 Java 失败：" + ex.Message);
        }
    }

    // ---------- 游戏目录（页头工具条） ----------
    /// <summary>已添加的游戏目录（多选一，当前选中的就是主目录）。</summary>
    public ObservableCollection<GameDirOption> GameDirOptions { get; } = new();

    /// <summary>当前游戏目录（.minecraft）的绝对路径（= 列表里高亮的目录）。</summary>
    public string GameDirPath => CanonicalGameDir(_store.Settings.GameDir);

    /// <summary>当前选中的游戏目录；切换后主页 / 下载安装等页面继续使用主目录。</summary>
    public GameDirOption? SelectedGameDir
    {
        get => _selectedGameDir;
        set
        {
            if (!Set(ref _selectedGameDir, value)) return;
            if (value is null) return;

            var current = CanonicalGameDir(_store.Settings.GameDir);
            if (string.Equals(current, value.Path, StringComparison.OrdinalIgnoreCase)) return;

            // 保存前统一去重并规范化：历史配置里可能有大小写 / 分隔符 / 结尾斜杠不同的同一条目录。
            var normalized = NormalizeGameDirEntries(value.Path, _store.Settings.GameDirs);
            _store.Settings.GameDir = normalized[0];
            _store.Settings.GameDirs = normalized;
            _store.Save();

            // 把当前目录排到列表最前（与分组顺序一致）；只移动、不重建列表，避免打断视图。
            var index = GameDirOptions.IndexOf(value);
            if (index > 0) GameDirOptions.Move(index, 0);
            foreach (var option in GameDirOptions)
            {
                option.IsCurrent = string.Equals(option.Path, value.Path, StringComparison.OrdinalIgnoreCase);
            }

            // 新建版本面板的目录下拉默认跟随当前目录（与之前「点整行切换」的行为保持一致）；
            // 用户之后仍可以在新建面板里单独改成别的目录。
            if (!ReferenceEquals(_selectedNewGameDir, value)) SelectedNewGameDir = value;

            Notify(nameof(GameDirPath), nameof(OptiFineHint), nameof(NewDefaultPathText));
            Reload(); // 分组顺序以当前目录优先，重新计算
        }
    }

    /// <summary>「新建版本」面板里选择的游戏目录（默认跟随当前选中的目录）。</summary>
    public GameDirOption? SelectedNewGameDir
    {
        get => _selectedNewGameDir;
        set
        {
            if (!Set(ref _selectedNewGameDir, value)) return;
            Notify(nameof(NewDefaultPathText));
        }
    }

    /// <summary>至少保留一个游戏目录，只剩一个时不能移除。</summary>
    public bool CanRemoveGameDir => GameDirOptions.Count > 1;

    /// <summary>新建版本时使用的默认路径（当前所选目录 + versions + 版本名）。</summary>
    public string NewDefaultPathText
    {
        get
        {
            var dir = SelectedNewGameDir?.Path;
            if (string.IsNullOrWhiteSpace(dir)) dir = Paths.NormalizeGameDir(_store.Settings.GameDir);
            var name = string.IsNullOrWhiteSpace(NewName) ? "版本名" : NewName.Trim();
            return System.IO.Path.Combine(dir, "versions", name);
        }
    }

    /// <summary>
    /// 「游戏目录」列表与主目录对齐：保证主目录在列表里、至少一项、无重复。
    /// 历史配置里同一目录可能会以不同大小写 / 分隔符 / 结尾斜杠出现多次，这里统一去重后写回。
    /// </summary>
    private void SyncGameDirs()
    {
        var settings = _store.Settings;
        var normalized = NormalizeGameDirEntries(settings.GameDir, settings.GameDirs);
        var mainPath = normalized[0];

        // 同时规范主目录（空值 → 默认目录），保证「当前目录」在列表里只出现一次且排第一。
        if (!SameDirs(settings.GameDirs, normalized)
            || !string.Equals(CanonicalGameDir(settings.GameDir), mainPath, StringComparison.OrdinalIgnoreCase))
        {
            settings.GameDir = mainPath;
            settings.GameDirs = normalized;
            _store.Save();
        }

        GameDirOptions.Clear();
        var canRemove = normalized.Count > 1;
        foreach (var path in normalized)
        {
            GameDirOptions.Add(new GameDirOption(path)
            {
                // 列表第一项就是当前目录（normalized 已把主目录排到最前）。
                IsCurrent = string.Equals(path, mainPath, StringComparison.OrdinalIgnoreCase),
                // 至少保留一个目录：只剩一条时行尾 ✕ 置灰。
                CanRemove = canRemove,
            });
        }

        var current = GameDirOptions.FirstOrDefault(option =>
                          string.Equals(option.Path, mainPath, StringComparison.OrdinalIgnoreCase))
                      ?? GameDirOptions.FirstOrDefault();

        _selectedGameDir = null;
        SelectedGameDir = current;
        _selectedNewGameDir = null;
        SelectedNewGameDir = current;

        Notify(nameof(GameDirOptions), nameof(SelectedGameDir), nameof(SelectedNewGameDir),
            nameof(CanRemoveGameDir), nameof(GameDirPath), nameof(OptiFineHint), nameof(NewDefaultPathText));
    }

    /// <summary>目录的规范形式：展开环境变量、补全绝对路径、去掉结尾分隔符（盘符根目录保留原样）。</summary>
    private static string CanonicalGameDir(string? path)
        => Path.TrimEndingDirectorySeparator(Paths.NormalizeGameDir(path));

    /// <summary>
    /// 规范化游戏目录列表：展开环境变量、补全绝对路径、去掉结尾分隔符，
    /// 再忽略大小写去重；主目录（或默认目录）永远是第一项，且列表至少有一项。
    /// 这样同一个目录不会因为末尾多一个 \ 或大小写不同在下拉框里出现两次。
    /// </summary>
    private static List<string> NormalizeGameDirEntries(string? mainDir, IEnumerable<string>? dirs)
    {
        var result = new List<string>();

        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var full = CanonicalGameDir(raw);
            if (full.Length == 0) return;
            if (result.Contains(full, StringComparer.OrdinalIgnoreCase)) return;
            result.Add(full);
        }

        Add(string.IsNullOrWhiteSpace(mainDir) ? Paths.DefaultGameDir() : mainDir);
        if (dirs is not null)
        {
            foreach (var dir in dirs) Add(dir);
        }

        if (result.Count == 0) result.Add(CanonicalGameDir(Paths.DefaultGameDir()));
        return result;
    }

    private static bool SameDirs(IReadOnlyList<string>? left, IReadOnlyList<string> right)
    {
        if (left is null || left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>把目录写进配置并设为当前主目录（同时加入游戏目录列表，必要时保存）。</summary>
    private void ApplyGameDir(string full)
    {
        var settings = _store.Settings;
        var normalized = NormalizeGameDirEntries(full, settings.GameDirs);
        settings.GameDir = normalized[0];
        settings.GameDirs = normalized;
        _store.Save();
        SyncGameDirs();
    }

    // ---------- 状态提示 ----------
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (!Set(ref _statusText, value)) return;
            Notify(nameof(HasStatus), nameof(ShowToolbarStatus), nameof(ShowToolbarError));
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!Set(ref _errorText, value)) return;
            Notify(nameof(HasError), nameof(ShowToolbarStatus), nameof(ShowToolbarError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    /// <summary>没有选中版本时，页头工具条下方显示操作结果 / 错误（右侧详情面板此时不显示）。</summary>
    public bool ShowToolbarError => ShowEmptyDetail && HasError;

    public bool ShowToolbarStatus => ShowEmptyDetail && !HasError && HasStatus;

    /// <summary>供视图层提示用（例如复制路径后的反馈）。</summary>
    public void ShowStatus(string message) => StatusText = message;

    // ---------- 页面顶部内联提示（添加目录等操作的结果） ----------
    private string _noticeText = "";
    private bool _noticeWarning;

    /// <summary>页面顶部提示条上的文字；为空时提示条隐藏。</summary>
    public string NoticeText
    {
        get => _noticeText;
        private set
        {
            if (!Set(ref _noticeText, value)) return;
            Notify(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(NoticeText);

    /// <summary>提示条是否使用警示配色（例如目录里没有扫描到版本）。</summary>
    public bool NoticeWarning => _noticeWarning;

    public string NoticeIcon => _noticeWarning ? "⚠" : "✔";

    /// <summary>在页面顶部显示一条内联提示；视图层会在几秒后自动收起。</summary>
    public void ShowNotice(string message, bool warning = false)
    {
        _noticeWarning = warning;
        // 先清空再赋值，保证重复点击「添加游戏目录…」时视图层也会重新计时。
        NoticeText = "";
        NoticeText = (message ?? "").Trim();
        Notify(nameof(NoticeWarning), nameof(NoticeIcon));
    }

    /// <summary>收起页面顶部的内联提示（5 秒计时器到点后由视图层调用）。</summary>
    public void ClearNotice() => NoticeText = "";

    // ---------- 列表 ----------
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            Notify(nameof(ShowProgress), nameof(CanBatchLaunch));
        }
    }

    public bool ShowProgress => IsBusy;

    public double ProgressPercent
    {
        get => _progressPercent;
        private set { if (Set(ref _progressPercent, Math.Clamp(value, 0, 100))) Notify(nameof(ProgressPercentText)); }
    }

    public string ProgressPercentText => PageUi.FormatPercent(ProgressPercent);

    public string ProgressStage
    {
        get => _progressStage;
        private set => Set(ref _progressStage, value);
    }

    public string ProgressDetail
    {
        get => _progressDetail;
        private set => Set(ref _progressDetail, value);
    }

    public ObservableCollection<ModRow> Mods { get; } = new();
    private string _contentFolder = "mods";

    /// <summary>模组只认 .jar；资源包 / 光影可能是 .zip 或 .jar（与 LoadMods 的识别规则一致）。</summary>
    private static readonly string[] ModFileExtensions = { ".jar" };
    private static readonly string[] PackFileExtensions = { ".jar", ".zip" };

    public void SetContentFolder(string folder)
    {
        _contentFolder = folder;
        LoadMods();
    }

    public string ModsCountText => Mods.Count == 0 ? "暂无模组" : $"{Mods.Count} 个文件";

    /// <summary>当前内容类型允许的扩展名。</summary>
    private string[] ContentExtensions => _contentFolder == "mods" ? ModFileExtensions : PackFileExtensions;

    public void LoadMods()
    {
        Mods.Clear();
        var instance = Selected?.Instance;
        if (instance is null) { Notify(nameof(ModsCountText)); return; }
        try
        {
            var dir = System.IO.Path.Combine(PageUi.InstanceDir(_store, instance), _contentFolder);
            if (System.IO.Directory.Exists(dir))
            {
                // 模组是 .jar；资源包 / 光影既可能是 .zip 也可能是 .jar（旧实现只认 .zip，会漏掉一半文件）
                var extensions = ContentExtensions;
                foreach (var file in System.IO.Directory.EnumerateFiles(dir))
                {
                    var name = System.IO.Path.GetFileName(file);
                    var enabled = true;
                    var stem = name;
                    if (stem.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        enabled = false;
                        stem = stem[..^".disabled".Length];
                    }
                    if (!extensions.Any(ext => stem.EndsWith(ext, StringComparison.OrdinalIgnoreCase))) continue;
                    var info = new System.IO.FileInfo(file);
                    Mods.Add(new ModRow
                    {
                        FullPath = file,
                        FileName = name,
                        Enabled = enabled,
                        SizeText = info.Length > 1024 * 1024 ? $"{info.Length / 1024.0 / 1024.0:0.0} MB" : $"{info.Length / 1024.0:0} KB",
                    });
                }
            }
        }
        catch (Exception ex)
        {
            ErrorText = "读取内容目录失败：" + ex.Message;
        }
        Notify(nameof(ModsCountText));
        ApplyModFilter();
    }

    public void ToggleMod(ModRow row)
    {
        try
        {
            var target = row.Enabled ? row.FullPath + ".disabled" : row.FullPath[..^".disabled".Length];
            System.IO.File.Move(row.FullPath, target, overwrite: true);
            LoadMods();
        }
        catch (Exception ex)
        {
            StatusText = "切换模组失败：" + ex.Message;
        }
    }

    public void DeleteMod(ModRow row)
    {
        try
        {
            System.IO.File.Delete(row.FullPath);
            LoadMods();
        }
        catch (Exception ex)
        {
            StatusText = "删除模组失败：" + ex.Message;
        }
    }

    /* ---------------- Mod 批量启停 / 搜索过滤 ---------------- */

    private string _modFilterText = "";

    /// <summary>Mod 列表的搜索词：按文件名包含匹配（不区分大小写），空串显示全部。</summary>
    public string ModFilterText
    {
        get => _modFilterText;
        set
        {
            if (!Set(ref _modFilterText, value ?? "")) return;
            ApplyModFilter();
        }
    }

    /// <summary>把当前搜索词应用到每一行：空词全部可见，比较时忽略首尾空格与大小写。</summary>
    private void ApplyModFilter()
    {
        var keyword = (_modFilterText ?? "").Trim();
        foreach (var row in Mods)
        {
            row.Visible = keyword.Length == 0
                          || row.FileName.Contains(keyword, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>勾选 / 取消勾选当前搜索过滤后可见的行；隐藏行保持原状态，避免误操作到看不见的模组。</summary>
    public void SelectAllMods(bool selected)
    {
        foreach (var row in Mods)
        {
            if (row.Visible) row.IsSelected = selected;
        }
    }

    /// <summary>批量启用：只处理「已勾选且当前被禁用」的模组（去掉 .disabled 后缀，文件内容不变）。</summary>
    public (int Changed, int Failed) EnableSelectedMods()
    {
        var changed = 0;
        var failed = 0;
        // 先复制一份要处理的行：循环里会改文件系统，Mods 集合本身不动，避免边遍历边失效
        foreach (var row in Mods.Where(item => item.IsSelected && !item.Enabled).ToList())
        {
            try
            {
                // 禁用状态的文件名必然以 .disabled 结尾（见 LoadMods 的识别规则）
                System.IO.File.Move(row.FullPath, row.FullPath[..^".disabled".Length], overwrite: true);
                changed++;
            }
            catch (Exception ex)
            {
                failed++;
                AppServices.Log($"启用模组失败：{row.FileName} - {ex.Message}");
            }
        }
        ApplySelectedModResult("启用", changed, failed);
        return (changed, failed);
    }

    /// <summary>批量禁用：只处理「已勾选且当前已启用」的模组（改名成 *.disabled，不删除文件）。</summary>
    public (int Changed, int Failed) DisableSelectedMods()
    {
        var changed = 0;
        var failed = 0;
        foreach (var row in Mods.Where(item => item.IsSelected && item.Enabled).ToList())
        {
            try
            {
                System.IO.File.Move(row.FullPath, row.FullPath + ".disabled", overwrite: true);
                changed++;
            }
            catch (Exception ex)
            {
                failed++;
                AppServices.Log($"禁用模组失败：{row.FileName} - {ex.Message}");
            }
        }
        ApplySelectedModResult("禁用", changed, failed);
        return (changed, failed);
    }

    /// <summary>批量删除：永久删除已勾选的模组文件（会先由视图层确认，这里不再弹窗）。</summary>
    public (int Deleted, int Failed) DeleteSelectedMods()
    {
        var deleted = 0;
        var failed = 0;
        foreach (var row in Mods.Where(item => item.IsSelected).ToList())
        {
            try
            {
                System.IO.File.Delete(row.FullPath);
                deleted++;
            }
            catch (Exception ex)
            {
                failed++;
                AppServices.Log($"删除模组失败：{row.FileName} - {ex.Message}");
            }
        }
        ApplySelectedModResult("删除", deleted, failed);
        return (deleted, failed);
    }

    /// <summary>批量操作结束后刷新列表（保留当前搜索词）并把结果写进状态栏。</summary>
    private void ApplySelectedModResult(string action, int changed, int failed)
    {
        LoadMods();
        ApplyModFilter();
        if (changed == 0 && failed == 0)
        {
            StatusText = $"没有需要{action}的模组。";
            return;
        }
        StatusText = failed == 0
            ? $"已{action} {changed} 个模组。"
            : $"已{action} {changed} 个模组，失败 {failed} 个（可能被游戏占用）。";
    }

    public InstanceRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            LoadMods();
            SyncInstanceSettings();
            Notify(nameof(HasSelection), nameof(SelectedBestLabel), nameof(ShowEmptyDetail), nameof(ShowDetail),
                nameof(ShowToolbarStatus), nameof(ShowToolbarError), nameof(HasInstanceSettings));
        }
    }

    public bool HasSelection => Selected is not null;

    public bool ShowDetail => Selected is not null && !IsCreating;

    public bool ShowEmptyDetail => Selected is null && !IsCreating;

    public bool IsCreating
    {
        get => _isCreating;
        private set
        {
            if (!Set(ref _isCreating, value)) return;
            Notify(nameof(HasSelection), nameof(ShowEmptyDetail), nameof(ShowDetail), nameof(ShowCreateButton),
                nameof(ShowToolbarStatus), nameof(ShowToolbarError));
        }
    }

    public bool ShowEmpty => Instances.Count == 0;

    public string EmptyTitle => _sub switch
    {
        "favorite" => "还没有收藏的版本",
        _ => "还没有游戏版本",
    };

    public string EmptyHint => _sub switch
    {
        "favorite" => "在版本详情里点「收藏」，就会出现在这里。",
        _ => "点右上角「新建版本」下载第一个版本；已有 .minecraft 的话用「导入版本…」或「添加游戏目录…」扫描。",
    };

    public bool ShowCreateButton => !IsCreating;

    // ---------- 新建面板：版本下拉 ----------
    public ObservableCollection<InstanceVersionOption> VersionOptions { get; } = new();

    public bool HasVersionOptions => VersionOptions.Count > 0;

    /// <summary>显示下拉框（有版本列表且未切到手动输入）。</summary>
    public bool ShowVersionCombo => HasVersionOptions && !ShowManualVersionInput;

    /// <summary>显示手动输入框（列表加载失败 / 空列表 / 用户主动切到手动输入）。</summary>
    public bool ShowVersionTextInput => ShowManualVersionInput || !HasVersionOptions;

    /// <summary>显示版本搜索框（只在列表模式下有意义）。</summary>
    public bool ShowVersionSearch => HasVersionOptions && !ShowManualVersionInput;

    /// <summary>显示「手动输入 / 从列表选择」切换按钮。</summary>
    public bool ShowVersionToggle => HasVersionOptions;

    public string VersionInputToggleText => ShowManualVersionInput ? "从列表选择" : "手动输入";

    public bool IsLoadingVersions
    {
        get => _isLoadingVersions;
        private set
        {
            if (!Set(ref _isLoadingVersions, value)) return;
            Notify(nameof(ShowVersionLoading), nameof(ShowVersionCombo), nameof(ShowVersionTextInput), nameof(ShowVersionSearch));
        }
    }

    public bool ShowVersionLoading => IsLoadingVersions && !HasVersionOptions;

    public string VersionListError
    {
        get => _versionListError;
        private set { if (Set(ref _versionListError, value)) Notify(nameof(HasVersionListError)); }
    }

    public bool HasVersionListError => !string.IsNullOrWhiteSpace(VersionListError);

    public string VersionSearch
    {
        get => _versionSearch;
        set
        {
            if (!Set(ref _versionSearch, value ?? "")) return;
            ApplyVersionFilter();
        }
    }

    public InstanceVersionOption? SelectedVersionOption
    {
        get => _selectedVersionOption;
        set
        {
            if (!Set(ref _selectedVersionOption, value)) return;
            if (value is null) return;
            if (!string.Equals(_newVersion, value.Id, StringComparison.Ordinal))
            {
                _newVersion = value.Id;
                OnPropertyChanged(nameof(NewVersion));
                OnPropertyChanged(nameof(SelectedVersionLabel));
            }
        }
    }

    public string SelectedVersionLabel => string.IsNullOrWhiteSpace(NewVersion)
        ? "尚未选择版本"
        : $"已选版本：{NewVersion.Trim()}";

    private bool ShowManualVersionInput
    {
        get => _showManualVersionInput;
        set
        {
            if (!Set(ref _showManualVersionInput, value)) return;
            Notify(nameof(ShowVersionCombo), nameof(ShowVersionTextInput), nameof(ShowVersionSearch),
                nameof(VersionInputToggleText));
        }
    }

    /// <summary>切换「列表选择 / 手动输入」。</summary>
    public void ToggleManualVersionInput() => ShowManualVersionInput = !ShowManualVersionInput;

    /// <summary>重新拉取版本清单（下拉框的「刷新」）。</summary>
    public async Task RefreshVersionsAsync()
    {
        _versionsLoaded = false;
        await EnsureVersionsLoadedAsync().ConfigureAwait(true);
    }

    private async Task EnsureVersionsLoadedAsync()
    {
        if (IsLoadingVersions || _versionsLoaded) return;
        IsLoadingVersions = true;
        VersionListError = "";
        try
        {
            var list = await AppServices.Launcher.GetVersionsAsync("all");
            _allVersionOptions.Clear();
            foreach (var version in list)
            {
                if (string.IsNullOrWhiteSpace(version.Id)) continue;
                _allVersionOptions.Add(new InstanceVersionOption
                {
                    Id = version.Id.Trim(),
                    Type = string.IsNullOrWhiteSpace(version.Type) ? "release" : version.Type.Trim(),
                });
            }

            _versionsLoaded = _allVersionOptions.Count > 0;
            ApplyVersionFilter();

            // 当前输入值能在列表里找到时同步选中（手动输入的版本号保持原样）。
            var current = (NewVersion ?? "").Trim();
            var match = _allVersionOptions.FirstOrDefault(option => string.Equals(option.Id, current, StringComparison.OrdinalIgnoreCase));
            if (match is not null) SelectedVersionOption = match;

            if (_allVersionOptions.Count == 0)
            {
                VersionListError = "版本列表为空，可直接手动输入版本号。";
            }
        }
        catch (Exception ex)
        {
            VersionListError = "获取版本列表失败：" + ex.Message + "。可直接手动输入版本号。";
            AppServices.Log(VersionListError);
            ShowManualVersionInput = true;
        }
        finally
        {
            IsLoadingVersions = false;
            Notify(nameof(HasVersionOptions), nameof(ShowVersionCombo), nameof(ShowVersionTextInput),
                nameof(ShowVersionSearch), nameof(ShowVersionToggle), nameof(ShowVersionLoading));
        }
    }

    private void ApplyVersionFilter()
    {
        var query = (VersionSearch ?? "").Trim();
        var keep = _selectedVersionOption;

        VersionOptions.Clear();
        foreach (var option in _allVersionOptions)
        {
            if (query.Length > 0
                && option.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && !ReferenceEquals(option, keep))
            {
                continue;
            }
            VersionOptions.Add(option);
        }

        // 过滤掉当前选中项时把它留在列表里，避免下拉框选中状态被清空。
        if (keep is not null && !VersionOptions.Contains(keep)) VersionOptions.Insert(0, keep);

        if (keep is not null && VersionOptions.Contains(keep) && !ReferenceEquals(_selectedVersionOption, keep))
        {
            _selectedVersionOption = null;
            SelectedVersionOption = keep;
        }

        Notify(nameof(HasVersionOptions), nameof(ShowVersionCombo), nameof(ShowVersionTextInput),
            nameof(ShowVersionSearch), nameof(ShowVersionToggle), nameof(ShowVersionLoading));
    }

    // ---------- 新建面板 ----------
    public string NewPath
    {
        get => _newPath;
        set => Set(ref _newPath, value);
    }

    public string NewName
    {
        get => _newName;
        set
        {
            if (Set(ref _newName, value)) OnPropertyChanged(nameof(NewDefaultPathText));
        }
    }

    public string NewVersion
    {
        get => _newVersion;
        set
        {
            var text = value ?? "";
            if (!Set(ref _newVersion, text)) return;

            var trimmed = text.Trim();
            if (_selectedVersionOption is not null
                && !string.Equals(_selectedVersionOption.Id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                _selectedVersionOption = null;
                OnPropertyChanged(nameof(SelectedVersionOption));
            }
            OnPropertyChanged(nameof(SelectedVersionLabel));
        }
    }

    public string NewError
    {
        get => _newError;
        private set { if (Set(ref _newError, value)) Notify(nameof(HasNewError)); }
    }

    public bool HasNewError => !string.IsNullOrWhiteSpace(NewError);

    public bool LoaderVanilla
    {
        get => _newLoader == "vanilla";
        set { if (value) SetLoader("vanilla"); }
    }

    public bool LoaderFabric
    {
        get => _newLoader == "fabric";
        set { if (value) SetLoader("fabric"); }
    }

    public bool LoaderForge
    {
        get => _newLoader == "forge";
        set { if (value) SetLoader("forge"); }
    }

    public bool LoaderNeoForge
    {
        get => _newLoader == "neoforge";
        set { if (value) SetLoader("neoforge"); }
    }

    public bool LoaderOptiFine
    {
        get => _newLoader == "optifine";
        set { if (value) SetLoader("optifine"); }
    }

    public string NewLoaderHint => _newLoader switch
    {
        "optifine" => "OptiFine 需要手动安装：创建后会先按原版安装，随后请在版本设置里运行 OptiFine 安装器。",
        "vanilla" => "只安装原版客户端，不附加加载器。",
        _ => $"将安装 {InstanceRow.LoaderText(_newLoader)} 加载器；需要联网解析加载器版本。",
    };

    private void SetLoader(string loader)
    {
        if (_newLoader == loader) return;
        _newLoader = loader;
        Notify(nameof(LoaderVanilla), nameof(LoaderFabric), nameof(LoaderForge), nameof(LoaderNeoForge),
            nameof(LoaderOptiFine), nameof(NewLoaderHint));
    }

    public string SelectedBestLabel => Selected?.Favorite == true ? "取消收藏" : "收藏";

    // ---------- 版本设置 ----------
    public bool HasInstanceSettings => Selected is not null;

    /// <summary>版本内存（MB）文本，留空表示跟随全局设置。</summary>
    public string InstanceMemoryText
    {
        get => _instanceMemoryText;
        set => Set(ref _instanceMemoryText, value ?? "");
    }

    public string MemorySettingHint => Selected?.Instance.MemoryMb is null
        ? $"留空跟随全局（{PageUi.MemoryText(_store.Settings.MemoryMb)}）"
        : "已单独指定";

    /// <summary>版本 Java 路径，留空表示自动选择。</summary>
    public string InstanceJavaPath
    {
        get => _instanceJavaPath;
        set => Set(ref _instanceJavaPath, value ?? "");
    }

    public string DetectedJavaHint => _javaDetectedText;

    // ---------- 加载器 ----------
    private string _instanceLoader = "vanilla";
    private string _instanceLoaderVersion = "";

    public sealed record LoaderOption(string Key, string Label);

    public IReadOnlyList<LoaderOption> InstanceLoaderOptions { get; } = new[]
    {
        new LoaderOption("vanilla", "原版"),
        new LoaderOption("fabric", "Fabric"),
        new LoaderOption("forge", "Forge"),
        new LoaderOption("neoforge", "NeoForge"),
        new LoaderOption("quilt", "Quilt"),
        new LoaderOption("optifine", "OptiFine"),
    };

    public string InstanceLoader
    {
        get => _instanceLoader;
        set
        {
            if (Set(ref _instanceLoader, string.IsNullOrWhiteSpace(value) ? "vanilla" : value))
                Notify(nameof(HasLoaderVersion));
        }
    }

    public string InstanceLoaderVersion
    {
        get => _instanceLoaderVersion;
        set => Set(ref _instanceLoaderVersion, value ?? "");
    }

    public bool HasLoaderVersion => !string.Equals(_instanceLoader, "vanilla", StringComparison.OrdinalIgnoreCase);
    public string InstanceJvmArgs
    {
        get => _instanceJvmArgs;
        set => Set(ref _instanceJvmArgs, value ?? "");
    }

    public string InstanceGameArgs
    {
        get => _instanceGameArgs;
        set => Set(ref _instanceGameArgs, value ?? "");
    }

    /// <summary>启动前执行的命令（cmd /c，工作目录为版本目录）。</summary>
    public string InstancePreLaunchCommand
    {
        get => _instancePreLaunchCommand;
        set => Set(ref _instancePreLaunchCommand, value ?? "");
    }

    /// <summary>游戏退出后执行的命令（cmd /c，工作目录为版本目录）。</summary>
    public string InstancePostExitCommand
    {
        get => _instancePostExitCommand;
        set => Set(ref _instancePostExitCommand, value ?? "");
    }

    public bool InstanceVersionIsolation
    {
        get => _instanceVersionIsolation;
        set
        {
            if (!Set(ref _instanceVersionIsolation, value)) return;
            Notify(nameof(VersionIsolationHint));
        }
    }

    public string VersionIsolationHint => InstanceVersionIsolation
        ? "开启：使用独立目录（默认），mods / 存档与其它版本隔离。"
        : "关闭：与游戏根目录共用 mods 与存档。";

    /// <summary>当前版本实际使用的目录。</summary>
    public string InstanceDirText => Selected is null ? "" : PageUi.InstanceDir(_store, Selected.Instance);

    public bool SelectedIsOptiFine => Selected?.IsOptiFine == true;

    /// <summary>当前选中版本所属的游戏目录（多游戏目录时用于 OptiFine 等提示）。</summary>
    private string OwnerDirFor(Instance? instance) => instance is null
        ? GameDirPath
        : Paths.OwnerGameDir(instance.Path, _store.Settings.GameDir);

    public string OptiFineHint => $"OptiFine 需要手动安装。安装时请把目标目录选为：{OwnerDirFor(Selected?.Instance)}";

    private void SyncInstanceSettings()
    {
        var instance = Selected?.Instance;
        _instanceMemoryText = instance?.MemoryMb is { } mb ? mb.ToString() : "";
        _instanceJavaPath = instance?.JavaPath ?? "";
        _instanceJvmArgs = instance?.JvmArgs ?? "";
        _instanceGameArgs = instance?.GameArgs ?? "";
        _instanceVersionIsolation = instance?.VersionIsolation ?? true;
        _instancePreLaunchCommand = instance?.PreLaunchCommand ?? "";
        _instanceLoader = string.IsNullOrWhiteSpace(instance?.Loader) ? "vanilla" : instance!.Loader.Trim().ToLowerInvariant();
        _instanceLoaderVersion = instance?.LoaderVersion ?? "";
        _instancePostExitCommand = instance?.PostExitCommand ?? "";

        Notify(nameof(InstanceMemoryText), nameof(InstanceJavaPath), nameof(InstanceJvmArgs),
            nameof(InstanceGameArgs), nameof(InstancePreLaunchCommand), nameof(InstancePostExitCommand),
            nameof(InstanceVersionIsolation), nameof(InstanceDirText), nameof(InstanceLoader), nameof(InstanceLoaderVersion), nameof(HasLoaderVersion),
            nameof(MemorySettingHint), nameof(VersionIsolationHint), nameof(SelectedIsOptiFine),
            nameof(OptiFineHint), nameof(HasInstanceSettings));
    }

    /// <summary>保存当前版本的独立设置（内存 / Java / 参数 / 版本隔离）。</summary>
    public void SaveInstanceSettings()
    {
        var row = Selected;
        var instance = row?.Instance;
        if (instance is null)
        {
            ErrorText = "请先选择一个版本。";
            return;
        }

        var memoryText = (InstanceMemoryText ?? "").Trim();
        int? memory = null;
        if (memoryText.Length > 0)
        {
            if (!int.TryParse(memoryText, out var memoryMb) || memoryMb < 512 || memoryMb > 262144)
            {
                ErrorText = "内存需要是 512–262144 之间的整数（单位 MB），留空表示跟随全局设置。";
                return;
            }
            memory = memoryMb;
        }

        var javaPath = (InstanceJavaPath ?? "").Trim();
        var isolate = InstanceVersionIsolation;
        var wasIsolated = instance.VersionIsolation;

        instance.MemoryMb = memory;
        instance.JavaPath = javaPath;
        instance.JvmArgs = (InstanceJvmArgs ?? "").Trim();
        instance.GameArgs = (InstanceGameArgs ?? "").Trim();
        instance.PreLaunchCommand = (InstancePreLaunchCommand ?? "").Trim();
        instance.PostExitCommand = (InstancePostExitCommand ?? "").Trim();
        instance.VersionIsolation = isolate;
        instance.Loader = string.IsNullOrWhiteSpace(InstanceLoader) ? "vanilla" : InstanceLoader.Trim().ToLowerInvariant();
        instance.LoaderVersion = string.Equals(instance.Loader, "vanilla", StringComparison.OrdinalIgnoreCase)
            ? ""
            : (InstanceLoaderVersion ?? "").Trim();

        if (isolate)
        {
            instance.Path = ResolveIsolatedPath(instance);
        }
        else if (wasIsolated || string.IsNullOrWhiteSpace(instance.Path))
        {
            // 从「独立目录」切到「共用」时才改用游戏根目录（多游戏目录时用版本自己所属的目录）；
            // 本来就是共用的已有文件夹（例如自动检测到的官方 .minecraft）保留原路径。
            instance.Path = Paths.OwnerGameDir(instance.Path, _store.Settings.GameDir);
        }

        _store.Save();
        ErrorText = "";
        StatusText = javaPath.Length > 0 && !File.Exists(javaPath)
            ? $"「{instance.Name}」的设置已保存；但 Java 路径当前不存在，启动前请确认：{javaPath}"
            : $"「{instance.Name}」的版本设置已保存。";

        SyncInstanceSettings();
        row?.Refresh();
        Reload();
    }

        public void ResetInstanceSettings()
    {
        var row = Selected;
        var instance = row?.Instance;
        if (instance is null)
        {
            ErrorText = "请先选择一个版本。";
            return;
        }

        instance.MemoryMb = null;
        instance.JavaPath = "";
        instance.JvmArgs = "";
        instance.GameArgs = "";
        instance.PreLaunchCommand = "";
        instance.PostExitCommand = "";
        _store.Save();

        ErrorText = "";
        StatusText = $"「{instance.Name}」的内存 / Java / 参数已恢复为跟随全局设置。";
        SyncInstanceSettings();
        row?.Refresh();
    }

    /// <summary>
    /// 版本隔离开启时的版本目录：已有的独立目录保留；共用游戏根目录 / 空路径则换成
    /// 该版本所属游戏目录下的 versions/&lt;版本名&gt;（多游戏目录时不再固定用主目录）。
    /// </summary>
    private string ResolveIsolatedPath(Instance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Path))
        {
            try
            {
                var full = Path.GetFullPath(instance.Path.Trim());
                var mainRoot = Path.GetFullPath(PageUi.GameRoot(_store));
                var ownerRoot = Path.GetFullPath(Paths.OwnerGameDir(full, _store.Settings.GameDir));
                var trimmedFull = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                // 既不是主目录、也不是它所属的游戏根目录 → 已经是独立版本目录，保持不动。
                if (!string.Equals(trimmedFull,
                        mainRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(trimmedFull,
                        ownerRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return full;
                }

                var name = string.IsNullOrWhiteSpace(instance.Name) ? "instance" : instance.Name.Trim();
                return Path.Combine(ownerRoot, "versions", name);
            }
            catch
            {
                /* 路径非法时回退到默认目录 */
            }
        }
        return PageUi.DefaultInstancePath(_store, instance.Name);
    }

    // ---------- 列表 / 选择 ----------
    /// <summary>Shell 复用页面时重新同步游戏目录列表并刷新版本（设置页改过目录也能生效）。</summary>
    public void RefreshFromStore()
    {
        SyncGameDirs();
        Reload();
    }

    public void Reload()
    {
        // 列表整体重建后旧行引用会失效，多选先清空（ListBox 的选中状态随后由绑定重新同步）。
        SyncSelection(Array.Empty<InstanceRow>());
        var previousId = _selected?.Id;
        var mainDir = CanonicalGameDir(_store.Settings.GameDir);
        // 分组顺序 = 游戏目录列表顺序（当前目录优先），未登记目录排在最后。
        var ranks = GameDirOptions
            .Select((option, index) => (Path: option.Path, Rank: index))
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Rank, StringComparer.OrdinalIgnoreCase);

        var rows = _store.Instances
            .Where(Filter)
            .Select(instance => new InstanceRow(instance, Paths.OwnerGameDir(instance.Path, mainDir), _store.Settings.ShowInstanceRepair))
            .OrderBy(row => ranks.TryGetValue(row.GameDir, out var rank) ? rank : int.MaxValue)
            .ThenBy(row => row.GameDir, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(row => row.Instance.LastPlayed ?? 0)
            .ThenBy(row => row.Instance.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Instances.Clear();
        foreach (var row in rows) Instances.Add(row);

        var keep = previousId is null ? null : rows.FirstOrDefault(r => r.Id == previousId);
        Selected = keep ?? rows.FirstOrDefault();
        Notify(nameof(ShowEmpty), nameof(EmptyTitle), nameof(EmptyHint));

        // 「设置 → 下载 → 更新」里的自动检查：每天最多一次，后台执行，不打断用户操作。
        MaybeStartDailyModUpdateCheck();
    }

    private bool Filter(Instance instance) => _sub switch
    {
        "favorite" => instance.Favorite,
        _ => true,
    };

    // ---------- 自动检查模组更新（每天一次） ----------
    private const long AutoModUpdateIntervalMs = 24L * 60 * 60 * 1000;

    /// <summary>后台检查中的互斥标记，避免同一时间发起多次请求。</summary>
    private int _autoModUpdateGate;

    /// <summary>
    /// 打开版本页时（<see cref="Reload"/> 之后）按设置决定是否在后台检查一次模组更新。
    /// 每天最多一次，结果只写状态提示、不弹窗；没有 mods 目录时不消耗当天的检查额度。
    /// </summary>
    private void MaybeStartDailyModUpdateCheck()
    {
        if (!_store.Settings.AutoCheckModUpdates) return;
        if (IsBusy) return;

        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var last = _store.Settings.LastModUpdateCheck;
        if (last > 0 && now - last < AutoModUpdateIntervalMs) return;

        var instance = Selected?.Instance ?? _store.ActiveInstance;
        if (instance is null) return;

        // 先粗筛 mods 目录：没有模组的版本不需要发网络请求，也不占用当天的检查额度。
        var modsDir = System.IO.Path.Combine(PageUi.InstanceDir(_store, instance), "mods");
        if (!System.IO.Directory.Exists(modsDir)) return;

        if (Interlocked.CompareExchange(ref _autoModUpdateGate, 1, 0) != 0) return;
        _ = CheckModUpdatesSilentlyAsync(instance, modsDir, now);
    }

    /// <summary>
    /// 静默检查模组更新：成功后把可更新数量写进状态提示；无论成功失败都记录检查时间，
    /// 避免网络异常时每次打开版本都重复请求。所有异常都记录日志，不抛到 UI 线程。
    /// </summary>
    private async Task CheckModUpdatesSilentlyAsync(Instance instance, string modsDir, long startedAt)
    {
        try
        {
            var loader = string.IsNullOrWhiteSpace(instance.Loader)
                         || string.Equals(instance.Loader, "vanilla", StringComparison.OrdinalIgnoreCase)
                ? null
                : instance.Loader;
            var updates = await Task.Run(() => AppServices.Modrinth.CheckUpdatesAsync(
                modsDir, instance.Version, loader, _store.Settings.ModUpdateChannel));

            if (updates.Count > 0)
            {
                AppServices.Log($"自动检查模组更新：版本「{instance.Name}」发现 {updates.Count} 个可更新模组。");
                if (!IsBusy)
                {
                    StatusText = $"发现 {updates.Count} 个可更新的模组（打开「内容」可检查更新）";
                }
            }
            else
            {
                AppServices.Log($"自动检查模组更新：版本「{instance.Name}」没有发现更新。");
            }
        }
        catch (Exception ex)
        {
            // CheckUpdatesAsync 内部已经吞掉大部分异常，这里兜底保证后台任务不会崩溃。
            AppServices.Log("自动检查模组更新失败：" + ex.Message);
        }
        finally
        {
            _store.Settings.LastModUpdateCheck = startedAt;
            _store.Save();
            Interlocked.Exchange(ref _autoModUpdateGate, 0);
        }
    }

    // ---------- 命令 ----------
    public void CancelCreate()
    {
        IsCreating = false;
        NewError = "";
    }

    public async Task CreateAsync()
    {
        if (IsBusy) return;
        var name = (NewName ?? "").Trim();
        var version = (NewVersion ?? "").Trim();
        if (name.Length == 0)
        {
            NewError = "请输入版本名称。";
            return;
        }
        var nameError = PageUi.InstanceNameError(name);
        if (nameError.Length > 0)
        {
            NewError = nameError;
            return;
        }
        if (version.Length == 0)
        {
            NewError = "请输入或选择 Minecraft 版本，例如 1.20.1。";
            return;
        }

        var unique = UniqueInstanceName(name);

        // 新建版本放在「新建面板」选中的游戏目录下：<目录>/versions/<版本名>。
        var targetDir = SelectedNewGameDir?.Path;
        if (string.IsNullOrWhiteSpace(targetDir)) targetDir = Paths.NormalizeGameDir(_store.Settings.GameDir);

        var instance = new Instance
        {
            Name = unique,
            Version = version,
            Loader = _newLoader,
            Path = string.IsNullOrWhiteSpace(_newPath)
                ? Path.Combine(targetDir, "versions", unique)
                : _newPath.Trim(),
            MemoryMb = null, // 默认跟随全局设置
            // 新建版本沿用 设置 → 启动 → 版本隔离 的默认值（旧实现固定为 true，那个设置等于摆设）
            VersionIsolation = !string.Equals(_store.Settings.VersionIsolation, "不隔离", StringComparison.Ordinal),
            Status = "installing",
            CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        };
        _store.Instances.Add(instance);
        _store.Data.ActiveInstanceId = instance.Id;
        _store.Save();

        NewError = "";
        IsCreating = false;
        Reload();
        Selected = Instances.FirstOrDefault(r => r.Id == instance.Id) ?? Selected;

        await InstallAsync(instance);

        // 安装完成后用页面顶部的内联提示反馈，不弹阻塞对话框。
        ShowNotice(instance.Status == "ready"
                ? $"已创建版本「{instance.Name}」（{instance.Version} · {InstanceRow.LoaderText(instance.Loader)}）"
                : $"版本「{instance.Name}」已创建，但安装未完成，可稍后点「修复」重试。",
            warning: instance.Status != "ready");
    }

    public async Task InstallAsync(Instance instance)
    {
        IsBusy = true;
        ErrorText = "";
        StatusText = "";
        ProgressPercent = 0;
        ProgressStage = "准备安装";
        ProgressDetail = instance.Version;

        var lastDetail = "";
        var progress = new Progress<InstallProgress>(p =>
        {
            ProgressPercent = Math.Max(ProgressPercent, p.Percent);
            ProgressStage = PageUi.StageLabel(p.Stage);
            ProgressDetail = p.Detail ?? "";
            if (!string.IsNullOrWhiteSpace(p.Detail)) lastDetail = p.Detail.Trim();
        });

        try
        {
            var ok = await AppServices.Launcher.InstallVersionAsync(instance, progress);
            if (ok)
            {
                // 安装器返回成功后仍做一次本地文件校验：只改状态而不校验会出现「提示已修复、启动仍然缺文件」的假修复。
                var missing = LauncherService.VerifyInstanceFiles(instance, OwnerDirFor(instance));
                if (missing.Count > 0)
                {
                    instance.Status = "error";
                    ProgressStage = "需要修复";
                    ErrorText = $"修复未完成：仍缺少{string.Join("、", missing)}。"
                                + (lastDetail.Length > 0 ? "（" + lastDetail + "）" : "请检查网络 / 下载源后重试。");
                }
                else
                {
                    instance.Status = "ready";
                    ProgressPercent = 100;
                    ProgressStage = "安装完成";

                    if (InstanceRow.IsOptiFineLoader(instance.Loader))
                    {
                        // OptiFine 走「先按原版安装 + 手动安装 OptiFine」的方案，这里给出明确提示。
                        var detected = GameInstaller.FindOptiFineVersion(
                            OwnerDirFor(instance), instance.Version);
                        StatusText = string.IsNullOrEmpty(detected)
                            ? $"「{instance.Name}」已按原版安装 {instance.Version}。OptiFine 需要手动安装：在详情右上角「⚙ 设置」弹窗里点「选择 OptiFine 安装器…」，安装完成后点「检查并修复」重新检测。"
                            : $"「{instance.Name}」已就绪，将使用 OptiFine：{detected}。";
                    }
                    else
                    {
                        StatusText = $"「{instance.Name}」已就绪，可以启动。";
                    }
                }
            }
            else
            {
                instance.Status = "error";
                ErrorText = lastDetail.Length > 0
                    ? $"修复没有完成：{lastDetail}"
                    : "修复没有完成，可稍后点「检查并修复」重试。";
            }
        }
        catch (Exception ex)
        {
            instance.Status = "error";
            ErrorText = "安装失败：" + ex.Message;
            AppServices.Log(ErrorText);
        }
        finally
        {
            _store.Save();
            IsBusy = false;
            Selected?.Refresh();
            Reload();
        }
    }

    /// <summary>检查并修复版本：重新安装缺失的版本文件（等同重新执行一次安装）。</summary>
    public async Task CheckAndRepairAsync()
    {
        if (IsBusy) return;
        var row = Selected;
        var instance = row?.Instance;
        if (instance is null)
        {
            ErrorText = "请先选择一个版本。";
            return;
        }
        if (string.IsNullOrWhiteSpace(instance.Version))
        {
            ErrorText = "该版本还没有指定 Minecraft 版本，无法检查修复。请新建版本后重新安装。";
            return;
        }

        await InstallAsync(instance);
        if (string.Equals(instance.Status, "ready", StringComparison.OrdinalIgnoreCase))
        {
            StatusText = $"已检查「{instance.Name}」：版本文件已补齐（或本来就完整），可以启动。";
            row?.Refresh();
        }
    }

    /// <summary>启动选中的版本；返回是否成功启动（批量启动复用同一段逻辑）。</summary>
    public async Task<bool> LaunchAsync()
    {
        if (IsBusy || _accountPrompting) return false;
        var instance = Selected?.Instance;
        if (instance is null)
        {
            ErrorText = "请先选择一个版本。";
            return false;
        }

        var account = _store.ActiveAccount;
        if (account is null)
        {
            // 零账户：先弹出「添加账户」选择器；添加成功后继续启动，取消则中止。
            _accountPrompting = true;
            try
            {
                account = await AccountPrompt.EnsureAccountAsync(_store, Application.Current?.MainWindow);
            }
            finally
            {
                _accountPrompting = false;
            }
            if (account is null)
            {
                ErrorText = "已取消启动：未添加账户。";
                return false;
            }
        }

        ErrorText = "";
        StatusText = "";
        IsBusy = true;
        ProgressPercent = 0;
        ProgressStage = "准备启动";
        ProgressDetail = instance.Name;

        var progress = new Progress<LaunchProgress>(p =>
        {
            ProgressPercent = Math.Max(ProgressPercent, p.Percent);
            ProgressStage = PageUi.StageLabel(p.Stage);
            ProgressDetail = p.Detail ?? "";
        });

        var ok = false;
        try
        {
            // 版本级 Java / JVM 参数 / 游戏参数由 LauncherService 直接读取 Instance 字段，
            // 这里不再临时改写全局设置（旧写法会污染 launcher.json，且切换页面时可能被后台保存写回）。
            var result = await AppServices.Launcher.LaunchAsync(instance, account, null, progress);
            if (result.Ok)
            {
                ok = true;
                var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                instance.LastPlayed = now;
                _store.Data.ActiveInstanceId = instance.Id;
                // 启动次数 / 最近启动时间由 LauncherService 统一累加，这里不要再加一次（会导致每次启动 +2）。
                _store.Save();
                ProgressPercent = 100;
                ProgressStage = "已启动";
                StatusText = $"「{instance.Name}」正在启动（PID {result.Pid}）。";
                if (InstanceRow.IsOptiFineLoader(instance.Loader))
                {
                    var optifine = GameInstaller.FindOptiFineVersion(
                        OwnerDirFor(instance), instance.Version);
                    StatusText = string.IsNullOrEmpty(optifine)
                        ? $"「{instance.Name}」正在以原版启动（未检测到 OptiFine）。可在详情右上角「⚙ 设置」弹窗里手动安装 OptiFine。"
                        : $"「{instance.Name}」正在启动，使用 OptiFine：{optifine}。";
                }
                Selected?.Refresh();
                if (result.ShouldCloseLauncher)
                {
                    Application.Current.Shutdown();
                }
            }
            else if (result.NeedsJava)
            {
                ErrorText = $"该版本需要 Java {result.RequiredJava}，当前检测到 Java {result.FoundJava}。可到设置页选择 Java，或在版本设置里指定 Java 路径。";
                // Java 不满足要求改用主窗口内的模态卡片；等待用户选择后再决定是否跳到设置页。
                if (await JavaMissingView.AskAsync(result.RequiredJava, result.FoundJava, instance.Name))
                {
                    (Application.Current?.MainWindow as MainWindow)?.NavigateTo("settings");
                }
            }
            else if (result.NeedsLogin)
            {
                ErrorText = result.Error ?? "登录已过期，请在账户页重新登录。";
            }
            else
            {
                ErrorText = result.Error ?? "启动失败。";
                LaunchErrorView.Show(
                    AppServices.Crash.AnalyzeLaunchFailure(instance, result, AppServices.Launcher.RecentLogLines));
            }
        }
        catch (Exception ex)
        {
            ErrorText = "启动失败：" + ex.Message;
            AppServices.Log(ErrorText);
            LaunchErrorView.Show(AppServices.Crash.AnalyzeLaunchFailure(
                instance, new Models.LaunchResult { Ok = false, Error = ErrorText }, AppServices.Launcher.RecentLogLines));
        }
        finally
        {
            IsBusy = false;
        }
        return ok;
    }

    public void Delete()
    {
        var instance = Selected?.Instance;
        if (instance is null) return;
        if (!MessageDialog.Confirm(Application.Current?.MainWindow, "删除版本",
                $"确定删除版本「{instance.Name}」吗？\n只删除版本记录，不会删除已下载的游戏文件。", "删除", "取消"))
        {
            return;
        }

        _store.Instances.Remove(instance);
        if (_store.Data.ActiveInstanceId == instance.Id)
        {
            _store.Data.ActiveInstanceId = _store.Instances.FirstOrDefault()?.Id;
        }
        _store.Save();
        StatusText = $"已删除「{instance.Name}」。";
        Reload();
    }

    /// <summary>
    /// 删除单个版本记录（不删除游戏文件）。
    /// 行内「删除」按钮与右键菜单共用：只处理这一行，避免多选状态下误删其它已选版本。
    /// </summary>
    public void DeleteInstance(InstanceRow? row)
    {
        if (row is null) return;
        if (IsBusy)
        {
            ErrorText = "正在执行其他任务，请稍后再删除版本。";
            return;
        }
        if (!MessageDialog.Confirm(Application.Current?.MainWindow, "删除版本",
                $"确定删除版本「{row.Name}」吗？\n只删除版本记录，不会删除已下载的游戏文件。", "删除", "取消"))
        {
            return;
        }

        // 多选里残留的这一行一并移除，避免批量操作条继续引用已删除的版本。
        SyncSelection(_multiSelected.Where(item => !ReferenceEquals(item, row)).ToList());
        _store.Instances.Remove(row.Instance);
        if (_store.Data.ActiveInstanceId == row.Instance.Id)
        {
            _store.Data.ActiveInstanceId = _store.Instances.FirstOrDefault()?.Id;
        }
        _store.Save();
        ErrorText = "";
        StatusText = $"已删除「{row.Name}」。";
        Reload();
    }

    public void OpenFolder()
    {
        var instance = Selected?.Instance;
        if (instance is null) return;
        PageUi.OpenFolder(PageUi.InstanceDir(_store, instance));
    }

    /// <summary>把指定版本设为当前版本（右键菜单用）：写入配置并刷新列表。</summary>
    public void SetActiveInstance(InstanceRow? row)
    {
        if (row is null) return;
        var instance = row.Instance;
        Selected = row;
        var changed = !string.Equals(_store.Data.ActiveInstanceId, instance.Id, StringComparison.Ordinal);
        _store.Data.ActiveInstanceId = instance.Id;
        _store.Save();
        ErrorText = "";
        StatusText = changed ? $"已将「{instance.Name}」设为当前版本。" : $"「{instance.Name}」已经是当前版本。";
        Reload();
    }

    /// <summary>打开当前版本的 mods 目录（不存在时由 PageUi.OpenFolder 创建）。</summary>
    public void OpenModsFolder()
    {
        var instance = Selected?.Instance;
        if (instance is null) return;
        PageUi.OpenFolder(Path.Combine(PageUi.InstanceDir(_store, instance), "mods"));
    }

    public void ToggleFavorite()
    {
        var row = Selected;
        if (row is null) return;
        row.Instance.Favorite = !row.Instance.Favorite;
        _store.Save();
        row.Refresh();
        Notify(nameof(SelectedBestLabel));
        if (_sub == "favorite") Reload();
    }

    // ---------- 克隆版本 ----------

    /// <summary>递归复制版本目录时跳过的子目录：备份与日志体积大，且不影响克隆后的可用性。</summary>
    private static readonly string[] CloneSkippedDirs = { "backups", "logs" };

    /// <summary>
    /// 克隆版本：把原版本目录递归复制成新版本的独立目录，并生成一条新版本记录。
    /// 只有开启「版本隔离」的版本才允许克隆 —— 共享游戏根目录的版本没有可复制的独立目录，
    /// 强行复制会把整个 .minecraft 都拷一份，因此直接提示用户先开启版本隔离。
    /// </summary>
    public async Task CloneInstanceAsync(InstanceRow? row)
    {
        if (IsBusy) return;
        var instance = row?.Instance;
        if (instance is null) return;

        if (!instance.VersionIsolation)
        {
            ErrorText = "该版本与游戏根目录共享，不能安全克隆；请先在版本设置里开启「版本隔离」。";
            ShowNotice(ErrorText, warning: true);
            return;
        }

        string sourceDir;
        try
        {
            sourceDir = Path.GetFullPath(PageUi.InstanceDir(_store, instance));
        }
        catch (Exception ex)
        {
            ErrorText = "版本目录路径无效，无法克隆：" + ex.Message;
            return;
        }
        if (!Directory.Exists(sourceDir))
        {
            ErrorText = "版本目录不存在，无法克隆：" + sourceDir;
            return;
        }

        // 目标目录：优先放在原版本目录的同级 versions 下（多游戏目录时不会跑回主目录）；
        // 自定义存放位置（父目录不是 versions）的版本退回主游戏目录的 versions。
        var sourceTrimmed = sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // 脏数据兜底：Path 指向游戏根目录却标着「已隔离」时，复制会连 assets / libraries 一起拷，
        // 这里按共享目录处理，提示用户先开启版本隔离。
        var registeredGameDirs = NormalizeGameDirEntries(_store.Settings.GameDir, _store.Settings.GameDirs);
        if (registeredGameDirs.Any(dir => string.Equals(dir, sourceTrimmed, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorText = "该版本目录就是游戏根目录，不能安全克隆；请先在版本设置里开启「版本隔离」。";
            ShowNotice(ErrorText, warning: true);
            return;
        }

        var parentDir = Path.GetDirectoryName(sourceTrimmed);
        var versionsParent = !string.IsNullOrWhiteSpace(parentDir)
                             && string.Equals(Path.GetFileName(parentDir), "versions", StringComparison.OrdinalIgnoreCase)
            ? parentDir
            : Path.Combine(PageUi.GameRoot(_store), "versions");

        string TargetDirFor(string name) => Path.Combine(versionsParent, Paths.SafeFolderName(name));

        // 名称取「原名 + 副本」，重名（或同名目录已存在）时追加序号，保证名称与目录都唯一。
        var baseName = string.IsNullOrWhiteSpace(instance.Name) ? "版本" : instance.Name.Trim();
        const string cloneSuffix = " 副本";
        // 版本名上限 64 个字符（与 PageUi.InstanceNameError 一致），先截断原名给后缀留位置。
        if (baseName.Length > 64 - cloneSuffix.Length) baseName = baseName[..(64 - cloneSuffix.Length)];
        var cloneName = baseName + cloneSuffix;
        var index = 2;
        while (_store.Instances.Any(item => string.Equals(item.Name, cloneName, StringComparison.OrdinalIgnoreCase))
               || Directory.Exists(TargetDirFor(cloneName)))
        {
            cloneName = $"{baseName}{cloneSuffix}{index++}";
        }

        var clone = new Instance
        {
            Name = cloneName,
            Version = instance.Version,
            Loader = instance.Loader,
            LoaderVersion = instance.LoaderVersion,
            Path = TargetDirFor(cloneName),
            // 副本始终开启版本隔离：独立目录里的 mods / 存档改动不会影响原版本。
            VersionIsolation = true,
            Status = "ready",
            CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            LastPlayed = null,
            Favorite = false,
            MemoryMb = instance.MemoryMb,
            JavaPath = instance.JavaPath,
            JvmArgs = instance.JvmArgs,
            GameArgs = instance.GameArgs,
            PreLaunchCommand = instance.PreLaunchCommand,
            PostExitCommand = instance.PostExitCommand,
            Description = string.IsNullOrWhiteSpace(instance.Description)
                ? $"克隆自「{instance.Name}」"
                : instance.Description + Environment.NewLine + $"（克隆自「{instance.Name}」）",
        };
        // 目标目录以 PageUi.InstanceDir 为准（Path 非空时它直接返回 Path），便于与其它页面共用目录规则。
        var targetDir = PageUi.InstanceDir(_store, clone);
        clone.IconPath = RemapCloneIconPath(instance.IconPath, sourceDir, targetDir);

        // 克隆期间置 IsBusy，避免重复触发再克隆一份（同时禁用批量启动等操作）。
        Selected = row;
        ErrorText = "";
        StatusText = "";
        IsBusy = true;
        ProgressPercent = 0;
        ProgressStage = "克隆版本";
        ProgressDetail = cloneName;

        var added = false;
        try
        {
            await Task.Run(() => CopyInstanceDirectory(sourceDir, targetDir));

            // 复制完成后按目标目录重算模组数量，再写入版本记录。
            clone.ModCount = CountModFiles(targetDir);
            _store.Instances.Add(clone);
            added = true;
            _store.Save();

            ProgressPercent = 100;
            ProgressStage = "克隆完成";
            StatusText = $"已克隆「{instance.Name}」→「{cloneName}」（{PageUi.ShortPath(targetDir, 60)}）。";
            ShowNotice(StatusText);
            Reload();
            Selected = Instances.FirstOrDefault(item => item.Id == clone.Id) ?? Selected;
        }
        catch (Exception ex)
        {
            // 失败时撤回记录并清理复制了一半的目录，避免留下缺文件的版本目录。
            if (added) _store.Instances.Remove(clone);
            TryDeleteDirectory(targetDir);
            ErrorText = "克隆版本失败：" + ex.Message;
            AppServices.Log($"克隆版本失败（{instance.Name} → {cloneName}）：{ex}");
        }
        finally
        {
            IsBusy = false;
            Selected?.Refresh();
        }
    }

    /// <summary>递归复制版本目录，保留模组 / 配置 / 版本 json；跳过备份与日志等大目录。</summary>
    private static void CopyInstanceDirectory(string sourceDir, string targetDir)
    {
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((sourceDir, targetDir));
        while (pending.Count > 0)
        {
            var (source, target) = pending.Pop();
            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
            foreach (var dir in Directory.EnumerateDirectories(source))
            {
                var name = Path.GetFileName(dir);
                if (CloneSkippedDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                pending.Push((dir, Path.Combine(target, name)));
            }
        }
    }

    /// <summary>删除克隆失败留下的半成品目录（尽力而为，失败只记日志）。</summary>
    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            AppServices.Log($"清理克隆半成品目录失败（{path}）：{ex.Message}");
        }
    }

    /// <summary>按版本目录的 mods 目录重算模组数量（与 LauncherService 口径一致，只数 *.jar）。</summary>
    private static int CountModFiles(string instanceDir)
    {
        try
        {
            var modsDir = Path.Combine(instanceDir, "mods");
            return Directory.Exists(modsDir) ? Directory.GetFiles(modsDir, "*.jar").Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>把位于原版本目录内的自定义图标路径改到克隆目录；目录外的图标保持原路径。</summary>
    private static string? RemapCloneIconPath(string? iconPath, string sourceDir, string targetDir)
    {
        if (string.IsNullOrWhiteSpace(iconPath)) return null;
        try
        {
            var fullIcon = Path.GetFullPath(iconPath);
            var sourcePrefix = Path.GetFullPath(sourceDir)
                                   .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                               + Path.DirectorySeparatorChar;
            if (fullIcon.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(targetDir, fullIcon[sourcePrefix.Length..]);
            }
        }
        catch
        {
            /* 路径非法时保持原样，不影响克隆 */
        }
        return iconPath;
    }

    // ---------- 多选 / 批量操作 ----------

    /// <summary>当前多选的版本行（与 ListBox.SelectedItems 同步；Reload 后清空，避免残留旧引用）。</summary>
    public IReadOnlyList<InstanceRow> MultiSelectedRows => _multiSelected;

    public int MultiSelectedCount => _multiSelected.Count;

    /// <summary>列表里至少选中一行时显示批量操作条。</summary>
    public bool HasMultiSelection => _multiSelected.Count > 0;

    /// <summary>同时选中两个及以上版本。</summary>
    public bool HasMultipleSelection => _multiSelected.Count > 1;

    public string MultiSelectionText => $"已选 {_multiSelected.Count} 个版本";

    /// <summary>批量收藏按钮文案：全部已收藏时显示「取消收藏」，否则「收藏」。</summary>
    public string BatchFavoriteLabel => _multiSelected.Count > 0 && _multiSelected.All(row => row.Instance.Favorite)
        ? "取消收藏"
        : "收藏";

    public bool CanBatchLaunch => HasMultiSelection && !IsBusy;

    /// <summary>视图层把 ListBox.SelectedItems 同步过来（Extended 模式下可能同时选中多行）。</summary>
    public void SyncSelection(IEnumerable<InstanceRow> rows)
    {
        var next = new List<InstanceRow>();
        foreach (var row in rows)
        {
            if (row is null || next.Contains(row)) continue;
            // 只接受当前列表里的行，忽略 Reload 之前的旧引用。
            if (!Instances.Contains(row)) continue;
            next.Add(row);
        }

        if (next.Count == _multiSelected.Count && next.SequenceEqual(_multiSelected)) return;
        _multiSelected.Clear();
        _multiSelected.AddRange(next);
        Notify(nameof(MultiSelectedRows), nameof(MultiSelectedCount), nameof(HasMultiSelection),
            nameof(HasMultipleSelection), nameof(MultiSelectionText), nameof(BatchFavoriteLabel),
            nameof(CanBatchLaunch));
    }

    /// <summary>「清空选择」：清除多选并收回详情面板。</summary>
    public void ClearSelection()
    {
        SyncSelection(Array.Empty<InstanceRow>());
        Selected = null;
    }

    /// <summary>批量启动：依次用当前账户启动选中的版本，结束后汇总成功 / 失败数量。</summary>
    public async Task LaunchSelectedAsync()
    {
        if (IsBusy || _accountPrompting)
        {
            ErrorText = "正在执行其他任务，请稍后再试。";
            return;
        }

        var targets = _multiSelected.ToList();
        if (targets.Count == 0)
        {
            ErrorText = "请先选择要启动的版本。";
            return;
        }

        // 零账户时只提示一次；用户取消则整批中止，避免逐个版本重复弹窗。
        if (_store.ActiveAccount is null)
        {
            _accountPrompting = true;
            try
            {
                if (await AccountPrompt.EnsureAccountAsync(_store, Application.Current?.MainWindow) is null)
                {
                    ErrorText = "已取消批量启动：未添加账户。";
                    return;
                }
            }
            finally
            {
                _accountPrompting = false;
            }
        }

        var succeeded = 0;
        var failed = new List<string>();
        var lastError = "";
        foreach (var target in targets)
        {
            if (IsBusy) break;

            // Reload / 删除之后旧行可能失效，按 Id 在最新列表里找回。
            var row = Instances.FirstOrDefault(item => item.Id == target.Id);
            if (row is null) { failed.Add(target.Name); continue; }

            Selected = row;
            if (await LaunchAsync()) succeeded++;
            else
            {
                failed.Add(row.Name);
                if (lastError.Length == 0) lastError = ErrorText;
            }
        }

        ErrorText = lastError;
        StatusText = failed.Count == 0
            ? $"批量启动完成：成功 {succeeded} 个。"
            : $"批量启动完成：成功 {succeeded} 个，失败 {failed.Count} 个（{NameListText(failed)}）。";
    }

    /// <summary>批量删除：确认后删除所有选中的版本记录（不删除磁盘文件）。</summary>
    public void DeleteSelected()
    {
        if (IsBusy)
        {
            ErrorText = "正在执行其他任务，请稍后再删除版本。";
            return;
        }

        var rows = _multiSelected.ToList();
        if (rows.Count == 0)
        {
            ErrorText = "请先选择要删除的版本。";
            return;
        }

        var message = rows.Count == 1
            ? $"确定删除版本「{rows[0].Name}」吗？\n只删除版本记录，不会删除已下载的游戏文件。"
            : $"确定删除选中的 {rows.Count} 个版本吗？\n{NameListText(rows.Select(row => row.Name))}\n\n只删除版本记录，不会删除已下载的游戏文件。";
        if (!MessageDialog.Confirm(Application.Current?.MainWindow, "删除版本", message, "删除", "取消"))
        {
            StatusText = "已取消批量删除。";
            return;
        }

        var ids = rows.Select(row => row.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = _store.Instances.RemoveAll(instance => ids.Contains(instance.Id));
        if (removed == 0)
        {
            // 选中的版本可能已在其它页面被删除：刷新列表，避免继续显示旧行。
            SyncSelection(Array.Empty<InstanceRow>());
            ErrorText = "选中的版本已不存在，列表已刷新。";
            Reload();
            return;
        }

        if (_store.Data.ActiveInstanceId is null
            || !_store.Instances.Any(instance => instance.Id == _store.Data.ActiveInstanceId))
        {
            _store.Data.ActiveInstanceId = _store.Instances.FirstOrDefault()?.Id;
        }
        _store.Save();
        SyncSelection(Array.Empty<InstanceRow>());
        ErrorText = "";
        StatusText = $"已删除 {removed} 个版本。";
        Reload();
    }

    /// <summary>批量收藏 / 取消收藏：全部已收藏时统一取消，否则统一收藏。</summary>
    public void ToggleFavoriteSelected()
    {
        var rows = _multiSelected.ToList();
        if (rows.Count == 0)
        {
            ErrorText = "请先选择要收藏的版本。";
            return;
        }

        var favorite = !rows.All(row => row.Instance.Favorite);
        foreach (var row in rows)
        {
            row.Instance.Favorite = favorite;
            row.Refresh();
        }
        _store.Save();
        ErrorText = "";
        StatusText = favorite ? $"已收藏 {rows.Count} 个版本。" : $"已取消收藏 {rows.Count} 个版本。";
        if (_sub == "favorite") Reload();
        else Notify(nameof(SelectedBestLabel), nameof(BatchFavoriteLabel));
    }

    /// <summary>把版本名拼成对话框里的短列表（最多列出 3 个）。</summary>
    private static string NameListText(IEnumerable<string> names)
    {
        var list = names.ToList();
        var text = string.Join("、", list.Take(3));
        return list.Count > 3 ? $"{text} 等 {list.Count} 个" : text;
    }

    // ---------- 游戏目录 / 导入入口 ----------

    /// <summary>打开当前游戏目录（不存在时先创建）。</summary>
    public void OpenGameDir() => PageUi.OpenFolder(GameDirPath);

    /// <summary>
    /// 「添加游戏目录…」：把选中的文件夹加入游戏目录列表（必要时递归到 .minecraft），
    /// 扫描其 versions 下的每个版本 JSON 并创建 / 复用版本，结果用页面顶部的内联提示展示。
    /// </summary>
    public void AddGameDirAndScan(string folder)
    {
        ErrorText = "";
        StatusText = "";
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                ErrorText = "请选择一个已存在的文件夹。";
                ShowNotice(ErrorText, warning: true);
                return;
            }

            var root = ResolveGameRoot(folder);
            var profiles = HasLauncherProfiles(folder)
                           || (root is not null && HasLauncherProfiles(root));

            if (root is null)
            {
                // 允许任意已存在文件夹作为游戏目录；缺 versions 时自动补全，创建版本时写入这里。
                root = Path.GetFullPath(folder);
                Directory.CreateDirectory(Path.Combine(root, "versions"));
            }

                        var full = Path.GetFullPath(root);
            ApplyGameDir(full); // 加入游戏目录列表并设为当前目录
            IsCreating = false;

            ScanVersions(full, out var found, out var addedNames, out var existing, out var snapshots);
            if (string.IsNullOrWhiteSpace(_store.Data.ActiveInstanceId))
            {
                _store.Data.ActiveInstanceId = _store.Instances.FirstOrDefault()?.Id;
            }
            _store.Save();
            Reload();

            var added = addedNames.Count;
            var message = added > 0
                ? $"已添加 {added} 个版本：{NoticeNameList(addedNames)}"
                : found > 0
                    ? $"目录已在列表中，已刷新（发现 {found} 个版本，已有 {existing} 个版本）"
                    : "已加入游戏目录列表，但没有在 versions 里找到可用版本。";
            if (added > 0 && snapshots > 0) message += $"（其中 {snapshots} 个为快照 / 旧版）";
            if (profiles) message += " 检测到 profiles.json：仅按 versions 目录识别版本。";

            ErrorText = "";
            StatusText = message;
            ShowNotice(message, warning: added == 0);
            AppServices.Log($"添加游戏目录：{full}，发现 {found} 个版本，新增 {added} 个，已有 {existing} 个。");
        }
        catch (Exception ex)
        {
            ErrorText = "添加游戏目录失败：" + ex.Message;
            ShowNotice(ErrorText, warning: true);
            AppServices.Log(ErrorText);
        }
    }

    /// <summary>顶部内联提示里最多列 4 个名称，其余折叠成「等 N 个」。</summary>
    private static string NoticeNameList(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return "";
        var text = string.Join("、", names.Take(4));
        return names.Count > 4 ? $"{text} 等 {names.Count} 个" : text;
    }

    /// <summary>移除指定的游戏目录（不一定是当前目录）：只删记录不删文件，至少保留一个。</summary>
    public void RemoveGameDir(GameDirOption? option)
    {
        if (option is null) return;
        var optionPath = CanonicalGameDir(option.Path);
        var remaining = NormalizeGameDirEntries(_store.Settings.GameDir, _store.Settings.GameDirs)
            .Where(path => !string.Equals(path, optionPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (remaining.Count == 0)
        {
            ErrorText = "至少需要保留一个游戏目录。";
            ShowNotice(ErrorText, warning: true);
            return;
        }

        if (!MessageDialog.Confirm(Application.Current?.MainWindow, "移除游戏目录",
                $"从启动器移除这个游戏目录的记录吗？\n{optionPath}\n\n" +
                "只删除记录，不会删除磁盘上的任何文件；该目录下已添加的版本也会保留。", "移除", "取消"))
        {
            StatusText = "已取消移除游戏目录。";
            return;
        }

        _store.Settings.GameDir = remaining[0];
        _store.Settings.GameDirs = remaining;
        _store.Save();
        SyncGameDirs();
        ErrorText = "";
        StatusText = $"已移除游戏目录记录：{optionPath}（文件未删除）";
        ShowNotice($"已移除游戏目录：{PageUi.ShortPath(optionPath, 60)}（文件未删除）");
        Reload();
    }

    /* ---------------- 导入已有版本（.minecraft / versions 目录） ---------------- */

    /// <summary>导入来源：versions 目录 + 它所属的游戏根目录（.minecraft）。</summary>
    private readonly record struct ImportSource(string VersionsDir, string GameRoot);

    /// <summary>
    /// 「导入版本…」：选择已有的 .minecraft 目录（或其中的 versions 目录），
    /// 把里面每个带 &lt;目录名&gt;.json 的版本目录登记成一个版本（不复制文件）。
    /// 成功 / 部分失败都用页面顶部内联提示反馈，不弹阻塞对话框。
    /// </summary>
    public void ImportVersions(string folder)
    {
        ErrorText = "";
        StatusText = "";
        try
        {
            var resolved = ResolveImportSource(folder);
            if (resolved is null)
            {
                ErrorText = "所选文件夹里没有找到 versions 目录，请选择 .minecraft 目录或其中的 versions 目录。";
                ShowNotice(ErrorText, warning: true);
                return;
            }

            var source = resolved.Value;
            var versionsDir = source.VersionsDir;
            var gameRoot = source.GameRoot;
            // 导入期间收起新建面板，避免右侧同时开着两个面板。
            IsCreating = false;
            var addedInstances = new List<Instance>();
            var addedNames = new List<string>();
            var skippedNames = new List<string>();
            var failedDetails = new List<string>();
            var unrecognized = 0;
            var needsRepair = 0;

            foreach (var dir in Directory.EnumerateDirectories(versionsDir)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var dirName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(dirName)) continue;

                // 只认「版本目录/版本目录.json」：版本 ID 与目录名一致，启动器才能按 versions/<id> 找到文件。
                var jsonPath = Path.Combine(dir, dirName + ".json");
                if (!File.Exists(jsonPath))
                {
                    unrecognized++;
                    continue;
                }

                try
                {
                    if (!Paths.IsSafeVersionId(dirName))
                    {
                        failedDetails.Add($"{dirName}（版本 ID 含不支持字符）");
                        continue;
                    }

                    var json = MojangClient.ReadJson<VersionJson>(jsonPath);
                    if (json is null)
                    {
                        failedDetails.Add($"{dirName}（版本 JSON 解析失败）");
                        continue;
                    }

                    var raw = File.ReadAllText(jsonPath);
                    var jsonId = (json.Id ?? "").Trim();
                    var inheritsFrom = (json.InheritsFrom ?? "").Trim();
                    var loader = DetectImportLoader(raw, dirName, inheritsFrom);
                    var displayName = jsonId.Length > 0 ? jsonId : dirName;

                    // 排除已存在的同路径 / 同名版本（同路径用实例目录比较，兼容 Path 为空的老记录）。
                    var target = SafeFullPath(dir);
                    var samePath = _store.Instances.FirstOrDefault(existing =>
                        string.Equals(SafeFullPath(PageUi.InstanceDir(_store, existing)), target,
                            StringComparison.OrdinalIgnoreCase));
                    var sameName = _store.Instances.FirstOrDefault(existing =>
                        string.Equals((existing.Name ?? "").Trim(), displayName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals((existing.Name ?? "").Trim(), dirName, StringComparison.OrdinalIgnoreCase));
                    if (samePath is not null || sameName is not null)
                    {
                        skippedNames.Add(displayName);
                        continue;
                    }

                    // 加载器版本的 Version 必须是基础 MC 版本（启动准备会拿它查加载器元数据），
                    // 加载器自身版本存进 LoaderVersion，这样导入后可以离线直接启动。
                    var (gameVersion, loaderVersion) =
                        ParseImportedVersionInfo(dirName, jsonId, inheritsFrom, loader);
                    var ready = IsVersionReady(
                        new ScannedVersion(dirName, "", loader, dir, inheritsFrom), versionsDir);
                    var instance = new Instance
                    {
                        Name = displayName,
                        Version = gameVersion,
                        Loader = loader,
                        LoaderVersion = loaderVersion,
                        Path = Path.Combine(versionsDir, dirName),
                        VersionIsolation = true,
                        Status = ready ? "ready" : "error",
                        ModCount = CountModFiles(dir),
                        CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                    };
                    if (!ready)
                    {
                        needsRepair++;
                        instance.Description = "导入时未找到客户端 jar，可点「修复」补全版本文件。";
                    }

                    _store.Instances.Add(instance);
                    addedInstances.Add(instance);
                    addedNames.Add(displayName);
                }
                catch (Exception ex)
                {
                    AppServices.Log($"导入版本失败 {dir}：{ex.Message}");
                    failedDetails.Add($"{dirName}（{ex.Message}）");
                }
            }

            if (addedInstances.Count == 0)
            {
                var reasons = new List<string>();
                if (skippedNames.Count > 0)
                {
                    reasons.Add($"{skippedNames.Count} 个版本已经在列表中（同名或同路径）");
                }
                if (failedDetails.Count > 0)
                {
                    reasons.Add($"{failedDetails.Count} 个版本目录无法导入（{NoticeNameList(failedDetails)}）");
                }
                if (reasons.Count == 0 && unrecognized > 0)
                {
                    reasons.Add($"{unrecognized} 个文件夹里没有「目录名/目录名.json」形式的版本配置");
                }
                var message = reasons.Count > 0
                    ? "没有导入新版本：" + string.Join("；", reasons) + "。"
                    : "所选 versions 目录里没有版本。";
                ErrorText = skippedNames.Count == 0 && failedDetails.Count > 0 ? message : "";
                StatusText = message;
                ShowNotice(message, warning: true);
                AppServices.Log("导入版本：" + message);
                return;
            }

            // 导入的版本属于所选 .minecraft：把它加入游戏目录列表并设为当前，
            // 启动时 versions / assets / libraries 都从同一目录读取，导入的版本才能真正直接启动。
            var root = CanonicalGameDir(gameRoot);
            var switched = !string.Equals(CanonicalGameDir(_store.Settings.GameDir), root,
                StringComparison.OrdinalIgnoreCase);
            if (switched) ApplyGameDir(root);
            if (string.IsNullOrWhiteSpace(_store.Data.ActiveInstanceId))
            {
                _store.Data.ActiveInstanceId = addedInstances[0].Id;
            }
            _store.Save();
            Reload();
            Selected = Instances.FirstOrDefault(row => row.Id == addedInstances[0].Id) ?? Selected;

            var summary = $"已导入 {addedInstances.Count} 个版本：{NoticeNameList(addedNames)}";
            if (skippedNames.Count > 0) summary += $"；{skippedNames.Count} 个已有版本已跳过";
            if (failedDetails.Count > 0) summary += $"；{failedDetails.Count} 个版本目录无法导入（{NoticeNameList(failedDetails)}）";
            if (needsRepair > 0) summary += $"；其中 {needsRepair} 个缺少客户端 jar，已标记为需要修复";
            if (switched) summary += $"。已把游戏目录切换为：{PageUi.ShortPath(root, 60)}，导入的版本可以直接启动";
            summary += "。";

            ErrorText = "";
            StatusText = summary;
            ShowNotice(summary, warning: failedDetails.Count > 0);
            AppServices.Log($"导入版本：{summary}");
        }
        catch (Exception ex)
        {
            ErrorText = "导入版本失败：" + ex.Message;
            ShowNotice(ErrorText, warning: true);
            AppServices.Log(ErrorText);
        }
    }

    /// <summary>
    /// 把用户选择的目录解析成「versions 目录 + 游戏根目录」：
    /// 支持 .minecraft 目录、其中的 versions 目录，以及直接装着版本目录的文件夹。
    /// </summary>
    private static ImportSource? ResolveImportSource(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

        // 1. 直接选了 versions 目录（用户进到 .minecraft/versions 里再选的情况）。
        if (!Directory.Exists(Path.Combine(full, "versions"))
            && string.Equals(Path.GetFileName(full), "versions", StringComparison.OrdinalIgnoreCase)
            && Directory.EnumerateDirectories(full).Any())
        {
            var parent = Path.GetDirectoryName(full);
            return string.IsNullOrWhiteSpace(parent) ? null : new ImportSource(full, parent);
        }

        // 2. 选了 .minecraft：最多向下钻 4 层找它（兼容启动器把 .minecraft 放在子目录里）。
        var current = full;
        for (var depth = 0; depth < 4; depth++)
        {
            var candidate = Path.Combine(current, "versions");
            if (Directory.Exists(candidate)) return new ImportSource(candidate, current);

            var nested = Path.Combine(current, ".minecraft");
            if (!Directory.Exists(nested)) break;
            current = nested;
        }

        // 3. 选了一个「直接装着版本目录」的文件夹（没有 versions 这一层）。
        try
        {
            var hasVersionFolder = Directory.EnumerateDirectories(full).Any(dir =>
            {
                var name = Path.GetFileName(dir) ?? "";
                return name.Length > 0 && File.Exists(Path.Combine(dir, name + ".json"));
            });
            if (hasVersionFolder)
            {
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(parent)) return new ImportSource(full, parent);
            }
        }
        catch
        {
            /* 目录无权访问时按没找到处理 */
        }
        return null;
    }

    /// <summary>
    /// 按版本 ID / inheritsFrom / 版本 JSON 内容识别加载器。
    /// 先看 ID 与 inheritsFrom（如 fabric-loader-… / 1.20.1-forge-…），
    /// 再退回整份 JSON 里的库坐标与主类（兼容目录名或 ID 被改过的版本）。
    /// </summary>
    private static string DetectImportLoader(string? jsonText, string versionId, string? inheritsFrom)
    {
        var probe = $"{versionId} {inheritsFrom}".ToLowerInvariant();
        if (probe.Contains("fabric")) return "fabric";
        if (probe.Contains("neoforge")) return "neoforge"; // 必须在 forge 之前判断
        if (probe.Contains("quilt")) return "quilt";
        if (probe.Contains("forge")) return "forge";
        if (probe.Contains("optifine")) return "optifine";

        var text = (jsonText ?? "").ToLowerInvariant();
        if (text.Contains("fabric-loader") || text.Contains("net.fabricmc")) return "fabric";
        if (text.Contains("neoforge") || text.Contains("net.neoforged")) return "neoforge";
        if (text.Contains("quilt")) return "quilt";
        if (text.Contains("forge")) return "forge";
        if (text.Contains("optifine")) return "optifine";
        return "vanilla";
    }

    /// <summary>
    /// 推导导入版本的（基础游戏版本, 加载器版本）：
    /// Instance.Version 必须是基础 MC 版本，加载器自身版本单独存 LoaderVersion。
    /// </summary>
    private static (string GameVersion, string? LoaderVersion) ParseImportedVersionInfo(
        string folderId, string? jsonId, string? inheritsFrom, string loader)
    {
        var folder = (folderId ?? "").Trim();
        var json = (jsonId ?? "").Trim();
        var parent = (inheritsFrom ?? "").Trim();
        var ids = new[] { folder, json }
            .Where(text => text.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // inheritsFrom 是最可靠的基础版本来源（Fabric / Forge / NeoForge / OptiFine 配置都会写）。
        var gameVersion = IsBaseGameVersion(parent) ? parent : "";
        if (gameVersion.Length == 0 && ids.FirstOrDefault(IsBaseGameVersion) is { } fromId)
        {
            gameVersion = fromId;
        }
        if (gameVersion.Length == 0)
        {
            // 加载器版本的 ID 常以「基础版本-加载器…」开头（如 1.20.1-forge-47.2.0），先取开头一段。
            foreach (var id in ids)
            {
                var index = id.IndexOf('-');
                if (index <= 0) continue;
                var head = id[..index];
                if (LooksLikeNumberedVersion(head))
                {
                    gameVersion = head;
                    break;
                }
            }
        }
        if (gameVersion.Length == 0)
        {
            // 再退回 ID 末尾一段（如 fabric-loader-0.15.11-1.20.1）。
            foreach (var id in ids)
            {
                var index = id.LastIndexOf('-');
                if (index <= 0) continue;
                var tail = id[(index + 1)..];
                if (LooksLikeNumberedVersion(tail))
                {
                    gameVersion = tail;
                    break;
                }
            }
        }
        // 实在识别不出来时退回目录名：至少保证版本能显示，启动前的文件检查会给出提示。
        if (gameVersion.Length == 0) gameVersion = folder;

        return (gameVersion, ExtractImportedLoaderVersion(ids, loader, gameVersion));
    }

    /// <summary>文本是否像基础游戏版本（安全目录名、不含加载器字样，且以数字开头）。</summary>
    private static bool IsBaseGameVersion(string? text)
    {
        var value = (text ?? "").Trim();
        return value.Length > 0
               && char.IsDigit(value[0])
               && Paths.IsSafeVersionId(value)
               && !LooksLikeLoaderProfile(value);
    }

    /// <summary>纯「数字.数字(.数字)」形式的版本号（例如 1.20.1 / 26.4）。</summary>
    private static bool LooksLikeNumberedVersion(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0) return false;
        var dots = 0;
        foreach (var ch in value)
        {
            if (ch == '.')
            {
                dots++;
                continue;
            }
            if (!char.IsDigit(ch)) return false;
        }
        return dots > 0;
    }

    /// <summary>从版本 ID 里取出加载器自身版本号（去掉加载器前缀与基础游戏版本）。</summary>
    private static string? ExtractImportedLoaderVersion(
        IReadOnlyList<string> ids, string loader, string gameVersion)
    {
        foreach (var id in ids)
        {
            var lower = id.ToLowerInvariant();
            switch (loader)
            {
                case "fabric":
                case "quilt":
                {
                    // 标准 ID：<加载器>-loader-<加载器版本>-<游戏版本>
                    var prefix = loader + "-loader-";
                    if (!lower.StartsWith(prefix, StringComparison.Ordinal)) break;
                    var rest = id[prefix.Length..].Trim();
                    if (rest.EndsWith("-" + gameVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        rest = rest[..^(gameVersion.Length + 1)];
                    }
                    if (IsLoaderVersionText(rest)) return rest;
                    break;
                }
                case "forge":
                {
                    // 标准 ID：<游戏版本>-forge-<加载器版本>
                    var marker = lower.IndexOf("-forge", StringComparison.Ordinal);
                    if (marker <= 0) break;
                    if (!string.Equals(id[..marker].Trim(), gameVersion, StringComparison.OrdinalIgnoreCase)) break;
                    var rest = id[(marker + "-forge".Length)..].Trim().TrimStart('-', '_', ' ');
                    // 兼容 1.7.10-Forge10.13.4.1614-1.7.10 这类把游戏版本又拼在末尾的旧 ID。
                    if (rest.EndsWith("-" + gameVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        rest = rest[..^(gameVersion.Length + 1)];
                    }
                    // 兼容 1.12.2-forge1.12.2-14.23.5.2847 这类把游戏版本拼在加载器版本前面的旧 ID。
                    if (rest.StartsWith(gameVersion + "-", StringComparison.OrdinalIgnoreCase))
                    {
                        rest = rest[(gameVersion.Length + 1)..];
                    }
                    if (IsLoaderVersionText(rest)) return rest;
                    break;
                }
                case "neoforge":
                {
                    // 标准 ID：neoforge-<加载器版本>（个别启动器会加游戏版本前缀）
                    var marker = lower.IndexOf("neoforge", StringComparison.Ordinal);
                    if (marker < 0) break;
                    var before = id[..marker].Trim().TrimEnd('-', '_', ' ');
                    if (before.Length > 0 && !string.Equals(before, gameVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    var rest = id[(marker + "neoforge".Length)..].Trim().TrimStart('-', '_', ' ');
                    if (IsLoaderVersionText(rest)) return rest;
                    break;
                }
            }
        }
        return null;
    }

    /// <summary>加载器版本号必须能安全用作目录名片段。</summary>
    private static bool IsLoaderVersionText(string? text)
    {
        var value = (text ?? "").Trim();
        return value.Length > 0 && Paths.IsSafeVersionId(value);
    }

    /* ---------------- 扫描游戏目录里的版本 ---------------- */

    /// <summary>扫描出来的一个版本：配置里的 id / type 与判定出的加载器。</summary>
    private readonly record struct ScannedVersion(
        string Id, string Type, string Loader, string Folder, string InheritsFrom);

    /// <summary>
    /// 遍历 &lt;root&gt;/versions 下的每个子目录，解析版本 JSON 的 id / type，
    /// 按 JSON 内容判断加载器，然后为每个版本创建或复用版本。
    /// </summary>
    private void ScanVersions(string root, out int found, out List<string> addedNames, out int existing, out int snapshots)
    {
        found = existing = snapshots = 0;
        addedNames = new List<string>();
        var versionsDir = Path.Combine(root, "versions");
        if (!Directory.Exists(versionsDir)) return;

        var scanned = new List<ScannedVersion>();
        // 版本 JSON 缺失 / 解析失败的目录也收进列表（参考 PCL2 的「错误的版本」分类），
        // 否则这些目录在版本页完全不可见，用户无法知道哪里坏了。
        var broken = new List<(string Folder, string Reason)>();
        foreach (var folder in Directory.EnumerateDirectories(versionsDir))
        {
            try
            {
                var jsonPath = FindVersionJson(folder);
                if (jsonPath is null)
                {
                    broken.Add((folder, "找不到版本 JSON"));
                    continue;
                }

                var raw = File.ReadAllText(jsonPath);
                var json = MojangClient.ReadJson<VersionJson>(jsonPath);

                var id = (json?.Id ?? "").Trim();
                if (id.Length == 0) id = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (id.Length == 0) continue;

                scanned.Add(new ScannedVersion(
                    id,
                    (json?.Type ?? "").Trim(),
                    DetectLoaderFromJson(raw),
                    folder,
                    (json?.InheritsFrom ?? "").Trim()));
            }
            catch (Exception ex)
            {
                AppServices.Log($"扫描版本失败 {folder}：{ex.Message}");
                broken.Add((folder, ex.Message));
            }
        }

        // 正式版在前；同一版本目录只导入一次。
        scanned = scanned
            .GroupBy(version => version.Folder, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(version => IsStableVersionType(version.Type) ? 0 : 1)
            .ThenBy(version => version.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var version in scanned)
        {
            found++;
            if (!IsStableVersionType(version.Type)) snapshots++;

            // 版本的 Path 指向 <游戏目录>/versions/<id>；个别配置的 id 与目录名不一致时退回实际目录。
            var instancePath = Path.Combine(versionsDir, version.Id);
            if (!Directory.Exists(instancePath)) instancePath = version.Folder;

            var target = SafeFullPath(instancePath);
            var reused = _store.Instances.FirstOrDefault(instance =>
                string.Equals(SafeFullPath(PageUi.InstanceDir(_store, instance)), target, StringComparison.OrdinalIgnoreCase));
            if (reused is not null)
            {
                existing++;
                // 只补齐缺失字段，不覆盖用户改过的名称 / 加载器 / 设置。
                if (string.IsNullOrWhiteSpace(reused.Version)) reused.Version = version.Id;
                if (string.IsNullOrWhiteSpace(reused.Loader)) reused.Loader = version.Loader;
                continue;
            }

            var instanceName = UniqueScanName(version.Id, root);
            _store.Instances.Add(new Instance
            {
                Name = instanceName,
                Version = version.Id,
                Loader = version.Loader,
                Path = instancePath,
                VersionIsolation = false, // 已有游戏目录里的版本直接使用原目录
                Status = IsVersionReady(version, versionsDir) ? "ready" : "broken",
                CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            });
            addedNames.Add(instanceName);
        }

        // 损坏的版本：仍然保留一条记录，让版本页的「错误的版本」分组可以列出原因并允许删除 / 修复。
        foreach (var (folder, reason) in broken)
        {
            found++;
            var folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName)) continue;

            var target = SafeFullPath(folder);
            var reused = _store.Instances.FirstOrDefault(instance =>
                string.Equals(SafeFullPath(PageUi.InstanceDir(_store, instance)), target, StringComparison.OrdinalIgnoreCase));
            if (reused is not null)
            {
                if (!string.Equals(reused.Status, "error", StringComparison.OrdinalIgnoreCase))
                {
                    reused.Status = "error";
                }
                if (string.IsNullOrWhiteSpace(reused.Description))
                {
                    reused.Description = "无法识别：初始化版本 JSON 时失败（" + reason + "）";
                }
                existing++;
                continue;
            }

            var instanceName = UniqueScanName(folderName, root);
            _store.Instances.Add(new Instance
            {
                Name = instanceName,
                Version = folderName,
                Loader = "vanilla",
                Path = folder,
                VersionIsolation = false,
                Status = "error",
                Description = "无法识别：初始化版本 JSON 时失败（" + reason + "）",
                CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            });
            addedNames.Add(instanceName);
        }
    }

    /// <summary>版本目录里的配置文件：优先 &lt;目录名&gt;.json，其次任意 .json。</summary>
    private static string? FindVersionJson(string versionFolder)
    {
        try
        {
            var folderName = Path.GetFileName(versionFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var named = Path.Combine(versionFolder, folderName + ".json");
            if (File.Exists(named)) return named;

            return Directory
                .EnumerateFiles(versionFolder, "*.json", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按版本 JSON 的内容判断加载器：fabric-loader / neoforge / quilt / forge / optifine。</summary>
    private static string DetectLoaderFromJson(string? jsonText)
    {
        var text = (jsonText ?? "").ToLowerInvariant();
        if (text.Contains("fabric-loader")) return "fabric";
        if (text.Contains("neoforge")) return "neoforge"; // 必须在 forge 之前判断
        if (text.Contains("quilt")) return "quilt";
        if (text.Contains("forge")) return "forge";
        if (text.Contains("optifine")) return "optifine";
        return "vanilla";
    }

    /// <summary>清单里的 type 是否算正式版（release 或未标注）。</summary>
    private static bool IsStableVersionType(string? type)
    {
        var text = (type ?? "").Trim();
        return text.Length == 0 || string.Equals(text, "release", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>扫描到的版本是否可以启动：有客户端 jar，或加载器版本能从 inheritsFrom 找到父版本。</summary>
    private static bool IsVersionReady(ScannedVersion version, string versionsDir)
    {
        try
        {
            if (File.Exists(Path.Combine(version.Folder, version.Id + ".jar"))) return true;
            if (Directory.EnumerateFiles(version.Folder, "*.jar", SearchOption.TopDirectoryOnly).Any()) return true;

            if (!string.IsNullOrWhiteSpace(version.InheritsFrom))
            {
                var parent = version.InheritsFrom;
                return Directory.Exists(Path.Combine(versionsDir, parent))
                       && File.Exists(Path.Combine(versionsDir, parent, parent + ".json"));
            }
        }
        catch
        {
            /* 目录被占用等情况按未就绪处理 */
        }
        return false;
    }

    /// <summary>扫描导入的版本名优先用版本 id；与已有版本重名时补上目录名区分。</summary>
    private string UniqueScanName(string versionId, string root)
    {
        var name = string.IsNullOrWhiteSpace(versionId) ? "未命名版本" : versionId.Trim();
        if (!_store.Instances.Any(instance => string.Equals(instance.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return name;
        }

        var folderName = DefaultFolderInstanceName(root);
        var candidate = $"{name}（{folderName}）";
        var index = 2;
        while (_store.Instances.Any(instance => string.Equals(instance.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{name}（{folderName}-{index++}）";
        }
        return candidate;
    }

    /// <summary>游戏目录里是否有官方启动器 / 第三方启动器留下的配置文件（只用于提示）。</summary>
    private static bool HasLauncherProfiles(string folder)
    {
        try
        {
            return File.Exists(Path.Combine(folder, "profiles.json"))
                   || File.Exists(Path.Combine(folder, "launcher_profiles.json"));
        }
        catch
        {
            return false;
        }
    }


    // ---------- 自动检测官方 Minecraft 路径 ----------
    /// <summary>
    /// 检测 %APPDATA%\.minecraft：存在 versions/ 或 assets/ 且有可用版本时，自动添加一个版本
    /// （只添加一次，记录在 Settings.AutoDetectedMinecraft）。用户删除后不再自动添加。
    /// 检测过程不弹出任何窗口。
    /// </summary>
    private void AutoDetectOfficialMinecraft()
    {
        try
        {
            var settings = _store.Settings;
            if (settings.AutoDetectedMinecraft) return;

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData)) return;

            var candidate = Path.Combine(appData, ".minecraft");
            if (!Directory.Exists(candidate)) return;
            if (!Directory.Exists(Path.Combine(candidate, "versions"))
                && !Directory.Exists(Path.Combine(candidate, "assets")))
            {
                return;
            }

            var full = Path.GetFullPath(candidate);
            var version = DetectInstalledVersion(full, allowLoaderFallback: true);

            // 已经有版本使用这个目录、或该目录已作为游戏目录添加过时，只记录检测标记，不再重复添加。
            var exists = _store.Instances.Any(instance =>
                    string.Equals(SafeFullPath(PageUi.InstanceDir(_store, instance)), full, StringComparison.OrdinalIgnoreCase))
                || _store.Instances.Any(instance =>
                    string.Equals(
                        SafeFullPath(Paths.OwnerGameDir(instance.Path, settings.GameDir)),
                        full, StringComparison.OrdinalIgnoreCase))
                || GameDirOptions.Any(option => string.Equals(option.Path, full, StringComparison.OrdinalIgnoreCase));

            if (exists)
            {
                settings.AutoDetectedMinecraft = true;
                _store.Save();
                return;
            }

            // 没有可识别的版本配置时不添加版本，也不记录标记（用户之后装好官方启动器版本还能再检测）。
            if (version is null) return;

            var instance = new Instance
            {
                Name = UniqueInstanceName("官方 Minecraft"),
                Version = version,
                Loader = "vanilla",
                Path = full,
                VersionIsolation = false,
                Status = StatusForDetected(full, version),
                CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            };
            _store.Instances.Add(instance);
            if (string.IsNullOrWhiteSpace(_store.Data.ActiveInstanceId))
            {
                _store.Data.ActiveInstanceId = instance.Id;
            }
            settings.AutoDetectedMinecraft = true;
            _store.Save();
            AppServices.Log($"自动检测到官方 Minecraft 路径，已添加版本「{instance.Name}」（{full}，版本 {version}）");
        }
        catch (Exception ex)
        {
            AppServices.Log("自动检测官方 Minecraft 路径失败：" + ex.Message);
        }
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path ?? ""));
        }
        catch
        {
            return path ?? "";
        }
    }

    /// <summary>
    /// 把用户选择的文件夹解析成游戏根目录：本身就是游戏目录（有 versions / assets）时直接用它，
    /// 否则递归进入 .minecraft 子目录（最多 4 层）。
    /// </summary>
    private static string? ResolveGameRoot(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;

        var current = Path.GetFullPath(folder);
        var descended = false;
        for (var depth = 0; depth < 4; depth++)
        {
            if (LooksLikeGameRoot(current)) return current;

            var nested = Path.Combine(current, ".minecraft");
            if (!Directory.Exists(nested)) break;
            current = nested;
            descended = true;
        }

        return descended ? current : null;
    }

    private static bool LooksLikeGameRoot(string path)
        => Directory.Exists(Path.Combine(path, "versions")) || Directory.Exists(Path.Combine(path, "assets"));

    /// <summary>找一个可用的版本 ID：优先带版本 JSON 的原版版本，其次任意带 JSON 的版本。</summary>
    private static string? DetectInstalledVersion(string root, bool allowLoaderFallback)
    {
        try
        {
            var versionsDir = Path.Combine(root, "versions");
            if (!Directory.Exists(versionsDir)) return null;

            string? plainId = null;
            DateTime plainTime = DateTime.MinValue;
            string? anyId = null;
            DateTime anyTime = DateTime.MinValue;

            foreach (var dir in Directory.EnumerateDirectories(versionsDir))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(id)) continue;

                var jsonPath = Path.Combine(dir, id + ".json");
                if (!File.Exists(jsonPath)) continue;

                // 优先按版本 JSON 的发布时间排序，取不到时退回目录修改时间。
                var time = Directory.GetLastWriteTimeUtc(dir);
                var json = MojangClient.ReadJson<VersionJson>(jsonPath);
                if (!string.IsNullOrWhiteSpace(json?.ReleaseTime)
                    && DateTimeOffset.TryParse(json.ReleaseTime, out var released))
                {
                    time = released.UtcDateTime;
                }

                if (time > anyTime)
                {
                    anyTime = time;
                    anyId = id;
                }

                if (LooksLikeLoaderProfile(id)) continue;
                if (time > plainTime)
                {
                    plainTime = time;
                    plainId = id;
                }
            }

            return plainId ?? (allowLoaderFallback ? anyId : null);
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeLoaderProfile(string id)
        => id.Contains("forge", StringComparison.OrdinalIgnoreCase)
           || id.Contains("fabric", StringComparison.OrdinalIgnoreCase)
           || id.Contains("quilt", StringComparison.OrdinalIgnoreCase)
           || id.Contains("optifine", StringComparison.OrdinalIgnoreCase)
           || id.Contains("loader", StringComparison.OrdinalIgnoreCase);

    private string UniqueInstanceName(string baseName)
    {
        var name = string.IsNullOrWhiteSpace(baseName) ? "新版本" : baseName.Trim();
        var unique = name;
        var index = 2;
        while (_store.Instances.Any(instance => string.Equals(instance.Name, unique, StringComparison.OrdinalIgnoreCase)))
        {
            unique = $"{name}-{index++}";
        }
        return unique;
    }

    private static string DefaultFolderInstanceName(string root)
    {
        try
        {
            var trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(name)) return "已有版本";
            if (string.Equals(name, ".minecraft", StringComparison.OrdinalIgnoreCase)) return "Minecraft";
            return name;
        }
        catch
        {
            return "已有版本";
        }
    }

    /// <summary>检测到的已有目录：版本 jar 存在才算就绪，否则标记为需要修复。</summary>
    private static string StatusForDetected(string root, string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return "broken";
        try
        {
            var jar = Path.Combine(root, "versions", version, version + ".jar");
            return File.Exists(jar) ? "ready" : "broken";
        }
        catch
        {
            return "ready";
        }
    }

}

public sealed class ModRow : PageVmBase
{
    public string FullPath { get; init; } = "";
    public string FileName { get; init; } = "";
    public bool Enabled { get; init; }
    public string SizeText { get; init; } = "";
    public string ToggleLabel => Enabled ? "禁用" : "启用";

    private bool _isSelected;

    /// <summary>是否被勾选：批量启用 / 禁用 / 删除只处理勾选的行。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    private bool _visible = true;

    /// <summary>是否命中当前搜索过滤（视图用它控制整行显示 / 隐藏）。</summary>
    public bool Visible
    {
        get => _visible;
        set => Set(ref _visible, value);
    }
}
