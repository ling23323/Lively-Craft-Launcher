using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.Views;

namespace LivelyCraft.ViewModels;

/// <summary>版本列表中的一行。</summary>
public sealed class VersionRow : PageVmBase
{
    private bool _installed;

    public string Id { get; init; } = "";
    public string Type { get; init; } = "release";
    /// <summary>页面分类：release / snapshot / aprilfools / old_beta / old_alpha。</summary>
    public string Kind { get; init; } = "release";
    public string ReleaseTime { get; init; } = "";
    /// <summary>是否为版本清单里最新的正式版（列表右侧显示「最新」标签）。</summary>
    public bool IsLatest { get; init; }

    public bool Installed
    {
        get => _installed;
        set => Set(ref _installed, value);
    }

    public string TypeLabel => Kind switch
    {
        "release" => "正式版",
        "snapshot" => "快照",
        "aprilfools" => "愚人节",
        "old_beta" => "远古 Beta",
        "old_alpha" => "远古 Alpha",
        _ => "版本",
    };

    /// <summary>行首彩色圆角图标里的字母：R / S / A / β / α。</summary>
    public string IconLetter => Kind switch
    {
        "release" => "R",
        "snapshot" => "S",
        "aprilfools" => "A",
        "old_beta" => "β",
        "old_alpha" => "α",
        _ => "V",
    };

    /// <summary>与 <see cref="Kind"/> 相同的取值，供 XAML 的 DataTrigger 切换图标 / 徽标配色。</summary>
    public string IconKind => Kind;

    public string DateText => PageUi.FormatDate(ReleaseTime);
}

/// <summary>安装面板的加载器选项，Key 直接写入 Instance.Loader。</summary>
public sealed class LoaderOption : PageVmBase
{
    public string Key { get; init; } = "vanilla";
    public string Label { get; init; } = "原版";
    public string Status => Key == "optifine" ? "手动安装" : "可以添加";

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public override string ToString() => Label;
}

/// <summary>下载 / 原版页：先选版本，再选加载器并安装。</summary>
public sealed class DownloadViewModel : PageVmBase
{
    private readonly Store _store;
    private readonly List<VersionRow> _all = new();

    private string _filter = "release";
    private bool _isLoading = true;
    private bool _loadInFlight;
    private bool _isInstalling;
    private string _statusText = "";
    private string _errorText = "";
    private string _listErrorText = "";
    private string _searchText = "";
    /// <summary>常用版本快捷筛选选中的版本号（非空时列表只精确显示该版本，避免 1.21.1 同时匹配 1.21.10 / 1.21.11）。</summary>
    private string _commonVersion = "";
    private VersionRow? _selectedVersion;
    private LoaderOption _selectedLoader;
    private string? _selectedLoaderVersion;
    private CancellationTokenSource? _loaderVersionsCts;
    private bool _isLoadingLoaderVersions;
    private string _instanceName = "";
    private bool _nameAuto = true;
    private double _progressPercent;
    private string _progressStage = "";
    private string _progressDetail = "";
    private string _progressSpeed = "";
    private string _lastFailure = "";

    /// <summary>当前安装的取消源；为 null 表示没有安装（或刚结束）。只在 UI 线程读写。</summary>
    private CancellationTokenSource? _installCts;

    /// <summary>安装批次号：取消 / 结束后丢弃迟到的进度回调，避免覆盖收尾文案。</summary>
    private int _installRun;

    public DownloadViewModel(Store store, string sub)
    {
        _store = store;
        _filter = NormalizeFilter(sub);
        LoaderOptions = new List<LoaderOption>
        {
            new() { Key = "vanilla", Label = "原版" },
            new() { Key = "fabric", Label = "Fabric" },
            new() { Key = "forge", Label = "Forge" },
            new() { Key = "neoforge", Label = "NeoForge" },
            new() { Key = "quilt", Label = "Quilt" },
            new() { Key = "optifine", Label = "OptiFine" },
        };
        _selectedLoader = LoaderOptions[0];
        _selectedLoader.IsSelected = true;
    }

    public ObservableCollection<VersionRow> Versions { get; } = new();

    /// <summary>安装面板可选的加载器（默认第一项「原版」）。</summary>
    public IReadOnlyList<LoaderOption> LoaderOptions { get; }

    /// <summary>当前加载器对所选游戏版本可用的版本列表（新 → 旧）。</summary>
    public ObservableCollection<string> LoaderVersions { get; } = new();

    /// <summary>
    /// 常用版本快捷入口（PCL2 风格）：点一下在列表里筛出该版本，再点一次取消搜索。
    /// 这些版本覆盖大多数整合包 / 模组作者标注的常用游戏版本。
    /// </summary>
    public IReadOnlyList<string> CommonVersions { get; } = new[] { "1.20.1", "1.21.1", "1.21.4", "1.21.11" };

    /// <summary>
    /// 常用版本快捷筛选：搜索框切到该版本；当前分类看不到它（快照 / 愚人节 / 远古版）时先切回「正式版」；
    /// 再次点击同一个版本则清空搜索（恢复完整列表）。
    /// </summary>
    public void ToggleCommonVersion(string? version)
    {
        var text = (version ?? "").Trim();
        if (text.Length == 0) return;
        if (string.Equals(_commonVersion, text, StringComparison.OrdinalIgnoreCase))
        {
            _commonVersion = "";
            SearchText = "";
            return;
        }
        // 常用版本都是正式版：当前若在快照 / 愚人节 / 远古版分类，先切到「正式版」，否则筛出来会是空列表。
        if (_filter is not ("release" or "all")) SetFilter("release");
        _commonVersion = text;
        SearchText = text;
        // 搜索框原本就是该版本时 SearchText 不会变化（setter 提前返回），这里补一次过滤以切到精确匹配。
        ApplyFilter();
    }

    // ---------- 过滤 / 搜索 ----------
    public bool FilterRelease
    {
        get => _filter == "release";
        set { if (value) SetFilter("release"); }
    }

    public bool FilterSnapshot
    {
        get => _filter == "snapshot";
        set { if (value) SetFilter("snapshot"); }
    }

    public bool FilterAprilFools
    {
        get => _filter == "aprilfools";
        set { if (value) SetFilter("aprilfools"); }
    }

    public bool FilterOld
    {
        get => _filter == "old";
        set { if (value) SetFilter("old"); }
    }

    public bool FilterAll
    {
        get => _filter == "all";
        set { if (value) SetFilter("all"); }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value ?? "")) return;
            // 手动改动搜索框后退出「常用版本精确筛选」，回到普通包含匹配。
            if (_commonVersion.Length > 0
                && !string.Equals(_searchText.Trim(), _commonVersion, StringComparison.OrdinalIgnoreCase))
            {
                _commonVersion = "";
            }
            OnPropertyChanged(nameof(HasSearch));
            OnPropertyChanged(nameof(EmptyHint));
            ApplyFilter();
        }
    }

    public bool HasSearch => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>
    /// 列表顶部摘要：加载中由骨架区显示进度、失败时由错误卡片说明，这里只在列表可用时显示
    /// 筛选后的数量与排序说明，避免同一句文案重复出现。
    /// </summary>
    public string ListSummary => IsLoading || HasListError || Versions.Count == 0
        ? ""
        : $"共 {Versions.Count} 个版本 · 按发布日期从新到旧";

    private static string NormalizeFilter(string? sub) => (sub ?? "").Trim().ToLowerInvariant() switch
    {
        "snapshot" or "snapshots" => "snapshot",
        "aprilfools" or "april" => "aprilfools",
        "old" or "old_version" or "old_alpha" or "old_beta" => "old",
        "all" => "all",
        _ => "release",
    };

    private void SetFilter(string filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        Notify(nameof(FilterRelease), nameof(FilterSnapshot), nameof(FilterAprilFools),
            nameof(FilterOld), nameof(FilterAll), nameof(EmptyTitle), nameof(EmptyHint));
        // 版本清单只在启动 / 刷新时加载一次，切换分类纯本地过滤，不再发网络请求。
        ApplyFilter();
    }

    // ---------- 状态 ----------
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (!Set(ref _isLoading, value)) return;
            Notify(nameof(ShowEmpty), nameof(ShowList), nameof(CanRetry), nameof(ListSummary));
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (!Set(ref _isInstalling, value)) return;
            Notify(nameof(ShowProgress), nameof(CanEdit), nameof(CanInstall), nameof(CanRetry), nameof(CanCancel));
        }
    }

    public bool ShowProgress => IsInstalling;

    public bool CanEdit => !IsInstalling;

    /// <summary>列表加载失败时的重试按钮可用性。</summary>
    public bool CanRetry => !IsLoading && !IsInstalling;

    /// <summary>安装进行中且尚未请求取消时，「取消」按钮可用（点过一次后置灰，避免重复取消）。</summary>
    public bool CanCancel => IsInstalling && _installCts is { IsCancellationRequested: false };

    /// <summary>
    /// 请求取消正在进行的安装 / 下载。取消是协作式的：下载器在下一个检查点抛出
    /// <see cref="OperationCanceledException"/> 退出，界面收尾（文案、进度条、版本状态）由
    /// <see cref="InstallAsync"/> 的 finally 统一完成。可以安全地重复调用。
    /// </summary>
    public void CancelInstall()
    {
        var cts = _installCts;
        if (cts is null || cts.IsCancellationRequested) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 安装恰好在同一瞬间结束、取消源已被释放：忽略即可。
            return;
        }
        catch (Exception ex)
        {
            // 取消回调里的异常不该让 UI 崩溃：记日志，安装随后仍会按超时 / 取消收尾。
            AppServices.Log("取消安装失败：" + ex.Message);
            return;
        }
        StatusText = "正在取消安装…";
        AppServices.Log("下载页安装已请求取消。");
        OnPropertyChanged(nameof(CanCancel));
    }

    /// <summary>
    /// 「下载任务」页的「重试」入口：只有下载页当前仍选中同一个版本 + 加载器时才重新安装，
    /// 避免用户切到别的版本后，点旧任务的「重试」却装成另一个版本。
    /// 返回 null 表示已发起，非空字符串是未发起的原因（任务页用 toast 展示）。
    /// </summary>
    private string? RetryInstall(string versionId, string loader)
    {
        if (IsInstalling) return "当前有安装正在进行，请等它结束后再重试。";
        if (SelectedVersion is null
            || !string.Equals(SelectedVersion.Id, versionId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(LoaderKey, loader, StringComparison.OrdinalIgnoreCase))
        {
            return $"要重试 {versionId} · {PageUi.LoaderLabel(loader)}，请先在「下载」页选中相同的版本与加载器。";
        }
        if (IsInstalled) return "这个版本已经安装完成，无需重试。";
        if (HasNameConflict) return $"版本名称「{InstanceName.Trim()}」已被占用，请到「下载」页换一个名称后再重试。";

        // 失败 / 取消过的安装会复用同一版本与已下载的文件，这里只是再走一遍安装流程。
        _ = InstallAsync();
        return null;
    }

    public string StatusText
    {
        get => _statusText;
        private set { if (Set(ref _statusText, value)) Notify(nameof(HasStatus)); }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public string ErrorText
    {
        get => _errorText;
        private set { if (Set(ref _errorText, value)) Notify(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    /// <summary>版本列表本身的加载失败文案（与安装错误分开显示）。</summary>
    public string ListErrorText
    {
        get => _listErrorText;
        private set
        {
            if (!Set(ref _listErrorText, value)) return;
            Notify(nameof(HasListError), nameof(ShowEmpty), nameof(ShowList), nameof(ListSummary));
        }
    }

    public bool HasListError => !string.IsNullOrWhiteSpace(ListErrorText);

    /// <summary>加载中 / 加载失败 / 空 三态互斥，列表只在有结果时显示。</summary>
    public bool ShowList => !IsLoading && !HasListError && Versions.Count > 0;

    public bool ShowEmpty => !IsLoading && !HasListError && Versions.Count == 0;

    public string EmptyTitle => _filter switch
    {
        "release" => "没有找到正式版",
        "snapshot" => "没有找到快照",
        "aprilfools" => "没有匹配的愚人节版本",
        "old" => "没有找到远古版本",
        _ => "没有找到版本",
    };

    public string EmptyHint => HasSearch
        ? "换个关键词，或清空搜索 / 切换分类后再试。"
        : _filter == "aprilfools"
            ? "换正式版 / 全部试试，或点击「刷新」重新获取版本清单。"
            : "点击「刷新」重新获取版本清单，或切换分类。";

    // ---------- 选中项 ----------
    public VersionRow? SelectedVersion
    {
        get => _selectedVersion;
        set
        {
            if (!Set(ref _selectedVersion, value)) return;
            if (value is not null) RefreshAutoName();
            Notify(nameof(HasSelection), nameof(IsInstalled), nameof(InstallButtonText), nameof(SelectedTitle),
                nameof(SelectedMeta), nameof(InstallHint),
                nameof(HasNameConflict), nameof(NameHint), nameof(CanInstall));
            _ = RefreshLoaderVersionsAsync();
        }
    }

    public bool HasSelection => SelectedVersion is not null;

    public string SelectedTitle => SelectedVersion?.Id ?? "尚未选择版本";

    public string SelectedMeta => SelectedVersion is null
        ? "先从左侧选择一个版本"
        : $"{SelectedVersion.TypeLabel} · {SelectedVersion.DateText}";

    // ---------- 加载器 ----------
    public LoaderOption SelectedLoader
    {
        get => _selectedLoader;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedLoader)) return;
            if (!Set(ref _selectedLoader, value)) return;
            // 加载器按钮的选中态由 ViewModel 统一维护，避免只通过点击设置时高亮与实际选择不一致。
            foreach (var option in LoaderOptions) option.IsSelected = ReferenceEquals(option, value);
            RefreshAutoName();
            Notify(nameof(LoaderKey), nameof(LoaderLabel), nameof(LoaderHint), nameof(IsInstalled),
                nameof(InstallButtonText), nameof(InstallHint),
                nameof(HasNameConflict), nameof(NameHint), nameof(CanInstall),
                nameof(HasLoaderVersionPicker), nameof(LoaderVersionHint));
            _ = RefreshLoaderVersionsAsync();
        }
    }

    /// <summary>写入 Instance.Loader 的取值：vanilla / fabric / forge / neoforge / quilt。</summary>
    public string LoaderKey => SelectedLoader.Key;

    public string LoaderLabel => SelectedLoader.Label;

    public string LoaderHint => LoaderKey == "vanilla"
        ? "只安装原版客户端，不附加加载器。"
        : $"将安装 {LoaderLabel} 加载器；可在下方选择具体版本，默认使用最新稳定版。";

    /// <summary>Fabric / Quilt / Forge / NeoForge 才显示加载器版本选择；原版与 OptiFine 不需要。</summary>
    public bool HasLoaderVersionPicker => LoaderKey is not ("vanilla" or "optifine");

    /// <summary>加载器版本是否正在获取。</summary>
    public bool IsLoadingLoaderVersions
    {
        get => _isLoadingLoaderVersions;
        private set
        {
            if (!Set(ref _isLoadingLoaderVersions, value)) return;
            OnPropertyChanged(nameof(LoaderVersionHint));
        }
    }

    /// <summary>选中的加载器版本；null 表示使用最新稳定版。</summary>
    public string? SelectedLoaderVersion
    {
        get => _selectedLoaderVersion;
        set
        {
            if (!Set(ref _selectedLoaderVersion, value)) return;
            OnPropertyChanged(nameof(LoaderVersionHint));
        }
    }

    public string LoaderVersionHint => !HasLoaderVersionPicker
        ? ""
        : IsLoadingLoaderVersions
            ? "正在获取加载器版本…"
            : LoaderVersions.Count == 0
                ? "无法获取版本列表；安装时将自动使用最新稳定版。"
                : $"共 {LoaderVersions.Count} 个版本，默认最新；需要兼容旧整合包时可选择旧版本。";

    /// <summary>按当前游戏版本 + 加载器拉取可选版本；切换版本 / 加载器时自动重新拉取。</summary>
    private async Task RefreshLoaderVersionsAsync()
    {
        _loaderVersionsCts?.Cancel();
        _loaderVersionsCts?.Dispose();
        _loaderVersionsCts = null;
        LoaderVersions.Clear();
        SelectedLoaderVersion = null;
        if (!HasLoaderVersionPicker || SelectedVersion is null)
        {
            IsLoadingLoaderVersions = false;
            OnPropertyChanged(nameof(LoaderVersionHint));
            return;
        }

        var cts = new CancellationTokenSource();
        _loaderVersionsCts = cts;
        var loader = LoaderKey;
        var gameVersion = SelectedVersion.Id;
        IsLoadingLoaderVersions = true;
        try
        {
            var versions = await LoaderVersionService.GetVersionsAsync(loader, gameVersion, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var version in versions) LoaderVersions.Add(version);
            SelectedLoaderVersion = LoaderVersions.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            /* 切换版本 / 加载器时取消旧请求 */
        }
        catch (Exception ex)
        {
            AppServices.Log($"加载器版本列表加载失败：{ex.Message}");
        }
        finally
        {
            if (!cts.IsCancellationRequested) IsLoadingLoaderVersions = false;
            OnPropertyChanged(nameof(LoaderVersionHint));
        }
    }

    private bool IsLoaderInstalled => SelectedVersion is not null
        && FindLoaderInstance(SelectedVersion.Id, LoaderKey) is { } instance
        && IsReadyStatus(instance.Status);

    public bool IsInstalled => IsLoaderInstalled;

    private Instance? InstalledInstance => SelectedVersion is null
        ? null
        : FindLoaderInstance(SelectedVersion.Id, LoaderKey);

    /// <summary>输入的名称是否就是已安装实例的名称；是则按钮为「设为当前版本」，否则可安装新副本。</summary>
    private bool NameMatchesInstalled => InstalledInstance is { } installed
        && string.Equals((installed.Name ?? "").Trim(), (_instanceName ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    public string InstallButtonText => IsInstalled
        ? (NameMatchesInstalled ? "设为当前版本" : "安装新副本")
        : "开始安装";

    public string InstallHint => IsInstalled
        ? (NameMatchesInstalled
            ? $"该版本（{LoaderLabel}）已有版本，可直接设为当前版本。"
            : $"该版本（{LoaderLabel}）已安装；当前名称不同，点击会再安装一个独立副本。")
        : "安装会下载客户端、依赖库与资源文件，耗时取决于网络。";

    // ---------- 安装面板 ----------
    public string InstanceName
    {
        get => _instanceName;
        set
        {
            if (!Set(ref _instanceName, value)) return;
            // 用户手动改过名称后，切版本 / 换加载器都不再覆盖它。
            _nameAuto = false;
            Notify(nameof(HasNameConflict), nameof(NameHint), nameof(CanInstall), nameof(InstallButtonText), nameof(InstallHint));
        }
    }

    public bool HasNameConflict
    {
        get
        {
            var name = (_instanceName ?? "").Trim();
            if (name.Length == 0) return false;
            var versionId = SelectedVersion?.Id ?? "";
            var loader = LoaderKey;
            return _store.Instances.Any(i =>
                string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)
                && !(string.Equals(i.Version, versionId, StringComparison.OrdinalIgnoreCase)
                     && string.Equals(i.Loader ?? "vanilla", loader, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public string NameHint => HasNameConflict ? "已存在同名版本，请换一个版本名称。" : "";

    /// <summary>安装按钮可用性：有选中版本、未在安装中、且没有同名冲突。</summary>
    public bool CanInstall => HasSelection && !IsInstalling
        && ((IsInstalled && NameMatchesInstalled) || !HasNameConflict);

    public double ProgressPercent
    {
        get => _progressPercent;
        private set
        {
            if (!Set(ref _progressPercent, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(ProgressPercentText));
        }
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

    public string ProgressSpeed
    {
        get => _progressSpeed;
        private set => Set(ref _progressSpeed, value);
    }

    // ---------- 加载 ----------
    /// <summary>加载完整版本清单（按分类在本地过滤），并刷新已安装标记。</summary>
    public async Task LoadAsync(bool forceRefresh = false)
    {
        if (_loadInFlight || IsInstalling) return;
        _loadInFlight = true;
        IsLoading = true;
        ErrorText = "";
        ListErrorText = "";
        StatusText = "";
        try
        {
            var list = await AppServices.Launcher.GetVersionsAsync("all", forceRefresh);
            _all.Clear();
            // 只有安装完成（ready）的实例才算「已安装」：失败 / 中断的实例仍允许从列表直接重装。
            var installedVersions = new HashSet<string>(
                _store.Instances.Where(i => IsReadyStatus(i.Status)).Select(i => i.Version),
                StringComparer.OrdinalIgnoreCase);
            // 「最新」标签只给版本清单里发布日期最新的正式版（manifest 一般已是最新在前，这里按时间兜底）。
            var latestReleaseId = list
                .Where(v => string.Equals((v.Type ?? "").Trim(), "release", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(v => v.ReleaseTime ?? "", StringComparer.Ordinal)
                .Select(v => v.Id)
                .FirstOrDefault() ?? "";
            foreach (var version in list)
            {
                if (string.IsNullOrWhiteSpace(version.Id)) continue;
                var kind = Classify(version.Type, version.Id);
                _all.Add(new VersionRow
                {
                    Id = version.Id,
                    Type = string.IsNullOrWhiteSpace(version.Type) ? kind : version.Type,
                    Kind = kind,
                    ReleaseTime = version.ReleaseTime ?? "",
                    Installed = installedVersions.Contains(version.Id),
                    IsLatest = latestReleaseId.Length > 0
                               && string.Equals(version.Id, latestReleaseId, StringComparison.OrdinalIgnoreCase),
                });
            }
            // 兜底按发布日期倒序：manifest 一般已是最新在前，这里保证排序与列表标题「新的在上」一致。
            _all.Sort((a, b) => string.CompareOrdinal(b.ReleaseTime, a.ReleaseTime));
            ApplyFilter();
            if (_all.Count == 0) StatusText = "版本清单为空，请点击「刷新」重试。";
        }
        catch (Exception ex)
        {
            ListErrorText = "获取版本列表失败：" + ex.Message;
            AppServices.Log(ListErrorText);
        }
        finally
        {
            _loadInFlight = false;
            IsLoading = false;
            Notify(nameof(ShowEmpty), nameof(ShowList), nameof(CanRetry));
        }
    }

    /// <summary>Shell 复用页面时刷新「已安装」标记与版本名冲突（不重新拉版本清单）。</summary>
    public void RefreshInstalledState()
    {
        ApplyFilter();
        RefreshAutoName();
    }

    private void ApplyFilter()
    {
        var query = (SearchText ?? "").Trim();
        // 常用版本快捷筛选命中的是具体版本号：只精确匹配该版本，避免 1.21.1 把 1.21.10 / 1.21.11 也带出来。
        var exactOnly = _commonVersion.Length > 0
                        && string.Equals(query, _commonVersion, StringComparison.OrdinalIgnoreCase);
        // 重建列表时 TwoWay 的 SelectedItem 绑定会先把选中项写成 null，所以要先记下再恢复，
        // 否则搜索框每敲一个字，右侧安装面板就整个被清空。
        var keep = _selectedVersion;
        Versions.Clear();
        foreach (var row in _all)
        {
            if (!MatchFilter(row.Kind)) continue;
            if (exactOnly)
            {
                if (!string.Equals(row.Id, query, StringComparison.OrdinalIgnoreCase)) continue;
            }
            else if (query.Length > 0 && !MatchesSearch(row, query))
            {
                continue;
            }
            Versions.Add(row);
        }
        if (keep is not null && Versions.Contains(keep))
        {
            SelectedVersion = keep;
        }
        else if (_selectedVersion is not null && !Versions.Contains(_selectedVersion))
        {
            SelectedVersion = null;
        }
        Notify(nameof(ShowEmpty), nameof(ShowList), nameof(ListSummary));
    }

    private bool MatchFilter(string kind)
    {
        // 「设置 → 启动 → 显示快照」关闭时，快照分类与「全部」里都不再出现快照（含愚人节版）
        var showSnapshots = _store.Settings.ShowSnapshots;
        return _filter switch
        {
            "release" => kind == "release",
            "snapshot" => showSnapshots && kind == "snapshot",
            "aprilfools" => showSnapshots && kind == "aprilfools",
            // 远古版同时包含 Alpha 与 Beta。
            "old" => kind is "old_alpha" or "old_beta",
            _ => showSnapshots || kind is "release" or "old_alpha" or "old_beta",
        };
    }

    // ---------- 搜索匹配 ----------

    /// <summary>正式版的搜索别名（英文 + 中文）；中文类型名本身也会被 <see cref="VersionRow.TypeLabel"/> 命中。</summary>
    private static readonly string[] ReleaseAliases = { "release", "stable", "正式" };

    private static readonly string[] SnapshotAliases = { "snapshot", "snap", "快照" };

    private static readonly string[] AprilFoolsAliases = { "april", "aprilfools", "愚人节" };

    private static readonly string[] OldAliases = { "old", "beta", "alpha", "远古" };

    /// <summary>
    /// 搜索匹配：版本号包含关键词，或关键词命中该类型的别名（如「快照」「old」「愚人节」）。
    /// 类型别名只对 2 个字符以上的关键词生效，避免输入单个字母时把所有版本都匹配出来。
    /// </summary>
    private static bool MatchesSearch(VersionRow row, string query)
    {
        if (row.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (row.TypeLabel.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (query.Length < 2) return false;
        var aliases = row.Kind switch
        {
            "release" => ReleaseAliases,
            "snapshot" => SnapshotAliases,
            "aprilfools" => AprilFoolsAliases,
            _ => OldAliases,
        };
        foreach (var alias in aliases)
        {
            if (alias.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    // ---------- 版本分类规则 ----------

    /// <summary>
    /// manifest 只有 release / snapshot / old_beta / old_alpha 四种类型，
    /// 因此先把远古版单独归入「远古版」，再在快照里识别愚人节版本，剩下的才是普通快照。
    /// </summary>
    private static string Classify(string? type, string? id)
    {
        var value = (type ?? "").Trim().ToLowerInvariant();
        if (value is "old_alpha" or "old_beta") return value;
        if (value == "release") return "release";
        return IsAprilFoolsVersion(id) ? "aprilfools" : "snapshot";
    }

    /// <summary>
    /// 愚人节版本名单：Mojang 的 manifest 里没有专门类型，只能按历史版本号识别。
    /// 已收录：15w14a、1.RV-Pre1、3D Shareware v1.34、20w14infinite、
    /// 22w13oneblockatatime、23w13a_or_b、24w14potato、25w14craftmine、26w14a。
    /// 另外用正则兜住「年份 + w13/w14 + 特殊后缀」的命名，便于新愚人节版本自动识别。
    /// </summary>
    private static readonly HashSet<string> AprilFoolsIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "15w14a",
        "1.RV-Pre1",
        "3D Shareware v1.34",
        "20w14infinite",
        "22w13oneblockatatime",
        "23w13a_or_b",
        "24w14potato",
        "25w14craftmine",
        "26w14a",
    };

    /// <summary>例：20w14infinite / 22w13oneblockatatime / 23w13a_or_b / 24w14potato / 25w14craftmine。</summary>
    private static readonly Regex AprilFoolsPattern = new(
        @"^\d{2}w1[34][a-z](?:_.+|[A-Za-z]{2,})$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>是否为愚人节版本。普通快照（含 pre / rc 版本）不在此列。</summary>
    public static bool IsAprilFoolsVersion(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var text = id.Trim();
        if (AprilFoolsIds.Contains(text)) return true;
        return AprilFoolsPattern.IsMatch(text);
    }

    // ---------- 安装 / 设为当前 ----------

    /// <summary>
    /// 版本行的「安装 / 打开」：未安装的版本直接按当前加载器开始安装；
    /// 已安装的版本把对应实例设为当前版本并返回 true（页面据此跳到「版本」页）。
    /// </summary>
    public Task<bool> OpenOrInstallAsync(VersionRow? row)
    {
        if (row is null || IsLoading || IsInstalling) return Task.FromResult(false);
        SelectedVersion = row;
        if (row.Installed)
        {
            // 只有安装完成（ready）的实例才直接切过去；失败 / 安装中的实例重新走安装流程复用文件。
            var instance = _store.Instances.FirstOrDefault(i =>
                string.Equals(i.Version, row.Id, StringComparison.OrdinalIgnoreCase)
                && IsReadyStatus(i.Status));
            if (instance is not null)
            {
                _store.Data.ActiveInstanceId = instance.Id;
                _store.Save();
                StatusText = $"已把「{instance.Name}」设为当前版本。";
                return Task.FromResult(true);
            }
        }
        // 未安装：只选中版本并展开安装面板，让用户确认加载器、版本名与安装选项后再开始安装，
        // 避免行内按钮用默认加载器（原版）一键装错。
        StatusText = $"已选择 {row.Id}，请在右侧确认加载器与设置后点击「开始安装」。";
        return Task.FromResult(false);
    }

    public async Task InstallAsync()
    {
        if (IsInstalling) return;
        var version = SelectedVersion;
        if (version is null)
        {
            ErrorText = "请先在左侧选择一个版本。";
            return;
        }

        ErrorText = "";
        StatusText = "";

        if (IsLoaderInstalled && NameMatchesInstalled)
        {
            SetActive(version);
            return;
        }

        var name = (_instanceName ?? "").Trim();
        if (name.Length == 0)
        {
            _nameAuto = true;
            _instanceName = DefaultInstanceName(version);
            OnPropertyChanged(nameof(InstanceName));
            Notify(nameof(HasNameConflict), nameof(NameHint), nameof(CanInstall));
            name = _instanceName;
        }
        if (HasNameConflict)
        {
            ErrorText = $"已存在名为「{name}」的版本，请先换一个版本名称。";
            return;
        }
        var nameError = PageUi.InstanceNameError(name);
        if (nameError.Length > 0)
        {
            ErrorText = nameError;
            return;
        }

        var instance = PrepareInstance(version, name);

        _lastFailure = "";
        var cts = new CancellationTokenSource();
        var run = ++_installRun;
        _installCts = cts;
        IsInstalling = true;
        ProgressPercent = 0;
        ProgressStage = "准备安装";
        ProgressDetail = $"{version.Id} · {LoaderLabel}";
        ProgressSpeed = "";

        // 「下载任务」页的任务行：进度回调与收尾阶段同步写入注册表；
        // 取消复用 CancelInstall，重试在下载页仍选中同一版本 + 加载器时重新执行一次安装。
        var loaderKey = LoaderKey;
        var task = DownloadTaskRegistry.Begin(
            $"安装 {version.Id} · {LoaderLabel}",
            "版本",
            detail: $"{version.Id} · {LoaderLabel} · 版本「{instance.Name}」",
            cancel: CancelInstall,
            retry: () => RetryInstall(version.Id, loaderKey));

        var progress = new Progress<InstallProgress>(p =>
        {
            // 本批安装已结束 / 已被取消时，丢弃迟到的进度回调，避免覆盖「已取消安装」等收尾文案。
            if (run != _installRun || _installCts is null) return;
            ProgressPercent = Math.Max(ProgressPercent, p.Percent);
            ProgressStage = StageLabel(p.Stage);
            ProgressDetail = p.Detail ?? "";
            ProgressSpeed = PageUi.FormatSpeed(p.Speed);
            DownloadTaskRegistry.Update(task, p.Percent, p.Detail, p.Stage, p.Speed);
            if (string.Equals(p.Stage, "failed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Detail))
            {
                _lastFailure = p.Detail;
            }
            else if (string.Equals(p.Stage, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                _lastFailure = "安装已取消。";
            }
        });

        var ok = false;
        var cancelled = false;
        try
        {
            // InstallVersionAsync 会按 Instance.Loader 解析加载器版本并下载安装；
            // 传入取消令牌后，「取消」按钮可以立即打断下载 / 加载器安装器。
            ok = await AppServices.Launcher.InstallVersionAsync(instance, progress, cts.Token);
            if (ok)
            {
                instance.Status = "ready";
                _store.Data.ActiveInstanceId = instance.Id;
                ProgressPercent = 100;
                ProgressStage = "安装完成";
                ProgressDetail = PageUi.InstanceDisplayName(instance);
                StatusText = $"「{instance.Name}」安装完成，已设为当前版本。";
                if (string.Equals(LoaderKey, "fabric", StringComparison.OrdinalIgnoreCase))
                {
                    await TryInstallFabricApiAsync(instance);
                }
            }
            else if (cts.IsCancellationRequested)
            {
                // LauncherService 内部把取消转换成「cancelled」进度并返回 false，这里按取消收尾。
                cancelled = true;
            }
            else
            {
                instance.Status = "error";
                ProgressStage = "安装失败";
                ErrorText = ResolveFailureText();
                AppServices.Log($"下载页安装失败：{instance.Name} - {ErrorText}");
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested)
            {
                // 取消时底层可能抛出被包装过的取消异常（例如下载器里的超时重试），统一按取消处理。
                cancelled = true;
            }
            else
            {
                instance.Status = "error";
                ProgressStage = "安装失败";
                ErrorText = "安装失败：" + ex.Message;
                AppServices.Log(ErrorText);
            }
        }
        finally
        {
            if (cancelled)
            {
                // 取消后版本标记为 error（而不是 ready），保留已下载 / 已解压的部分文件；
                // 下次安装会复用同一版本，并跳过已完成与已下载的文件。
                instance.Status = "error";
                ProgressPercent = 0;
                ProgressStage = "已取消";
                ProgressDetail = "已取消安装，已下载的文件会保留";
                ProgressSpeed = "";
                StatusText = "已取消安装。再次点击「开始安装」会复用已下载的文件。";
                AppServices.Log($"下载页安装已取消：{instance.Name}");
            }

            // 取消源必须重置并释放：否则下一次安装会被上一次的取消请求立即打断。
            _installCts = null;
            cts.Dispose();
            _store.Save();
            IsInstalling = false;
            RefreshInstalledFlags();
            OnPropertyChanged(nameof(CanCancel));

            // 任务页收尾：成功 / 取消 / 失败都在这里落定，任务行状态与详情文字保持一致。
            if (ok)
            {
                DownloadTaskRegistry.Complete(task, $"「{instance.Name}」安装完成，已设为当前版本");
            }
            else if (cancelled)
            {
                DownloadTaskRegistry.Cancel(task, "已取消安装，已下载的文件会保留");
            }
            else
            {
                DownloadTaskRegistry.Fail(task,
                    string.IsNullOrWhiteSpace(ErrorText) ? "安装未完成，请打开日志查看原因。" : ErrorText);
            }
        }
    }

    /// <summary>新建版本；若同一版本 + 加载器已有失败/中断的版本，则复用它重装，避免重复条目。</summary>
    /// <summary>Fabric 版本安装完成后询问是否顺手安装 Fabric API（可跳过）。</summary>
    private async Task TryInstallFabricApiAsync(Instance instance)
    {
        try
        {
            var install = LivelyCraft.Views.MessageDialog.Confirm(
                System.Windows.Application.Current?.MainWindow,
                "安装 Fabric API",
                "检测到你安装的是 Fabric 版本。Fabric API 是大多数 Fabric 模组的前置，是否现在一并安装？",
                "安装", "跳过");
            if (!install) return;

            ProgressStage = "安装 Fabric API";
            ProgressDetail = "正在下载 Fabric API…";
            var directory = PageUi.InstanceDir(_store, instance);
            var ok = await AppServices.Modrinth.InstallAsync("P7dR8mSH", "mod", directory, instance.Version, "fabric");
            StatusText += ok ? " 已一并安装 Fabric API。" : " Fabric API 安装失败，可在下载页手动安装。";
        }
        catch (Exception ex)
        {
            AppServices.Log("自动安装 Fabric API 失败：" + ex.Message);
            StatusText += " Fabric API 自动安装失败，可到下载页手动安装。";
        }
    }

        private Instance PrepareInstance(VersionRow version, string name)
    {
        var existing = FindLoaderInstance(version.Id, LoaderKey);
        if (existing is not null && !IsReadyStatus(existing.Status))
        {
            existing.Name = name;
            existing.Path = PageUi.DefaultInstancePath(_store, name);
            existing.MemoryMb = null; // 内存跟随设置 / 版本页，下载页不再单独配置。
              existing.Status = "installing";
              existing.Loader = LoaderKey;
              existing.LoaderVersion = HasLoaderVersionPicker ? SelectedLoaderVersion : null;
              _store.Save();
              return existing;
        }

        var instance = new Instance
        {
            Name = name,
              Version = version.Id,
              Loader = LoaderKey,
              LoaderVersion = HasLoaderVersionPicker ? SelectedLoaderVersion : null,
              Path = PageUi.DefaultInstancePath(_store, name),
            MemoryMb = null,
            Status = "installing",
            CreatedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        };
        _store.Instances.Add(instance);
        _store.Save();
        return instance;
    }

    private string ResolveFailureText()
    {
        if (!string.IsNullOrWhiteSpace(_lastFailure)) return _lastFailure;
        var detail = ProgressDetail ?? "";
        if (detail.StartsWith("安装失败", StringComparison.Ordinal)) return detail;
        return "安装没有完成，可能是网络问题或加载器版本解析失败，请稍后重试或查看日志。";
    }

    private void SetActive(VersionRow version)
    {
        var instance = FindLoaderInstance(version.Id, LoaderKey);
        if (instance is null)
        {
            ErrorText = "未找到对应版本，请重新安装。";
            return;
        }
        _store.Data.ActiveInstanceId = instance.Id;
        instance.LastPlayed ??= DateTimeOffset.Now.ToUnixTimeMilliseconds();
        _store.Save();
        StatusText = $"已把「{instance.Name}」（{PageUi.LoaderLabel(instance.Loader)}）设为当前版本。";
    }

    // ---------- 小工具 ----------
    private Instance? FindLoaderInstance(string versionId, string loader)
        => _store.Instances.FirstOrDefault(i =>
            string.Equals(i.Version, versionId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(i.Loader ?? "vanilla", loader, StringComparison.OrdinalIgnoreCase));

    private static bool IsReadyStatus(string? status)
        => (status ?? "").Trim().ToLowerInvariant() is not ("error" or "broken" or "installing");

    /// <summary>自动生成的默认版本名：原版用版本号，其它加载器加后缀，避免同名冲突。</summary>
    private string DefaultInstanceName(VersionRow version)
        => UniqueName(LoaderKey == "vanilla" ? version.Id : $"{version.Id}-{LoaderKey}");

    /// <summary>名称仍是自动生成的时候，跟随版本 / 加载器一起更新。</summary>
    private void RefreshAutoName()
    {
        if (!_nameAuto) return;
        if (_selectedVersion is null)
        {
            _nameAuto = true;
            return;
        }
        _instanceName = DefaultInstanceName(_selectedVersion);
        _nameAuto = true;
        OnPropertyChanged(nameof(InstanceName));
        Notify(nameof(HasNameConflict), nameof(NameHint), nameof(CanInstall));
    }

    private string UniqueName(string name)
    {
        var candidate = name;
        var index = 2;
        while (_store.Instances.Any(i => string.Equals(i.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{name}-{index++}";
        }
        return candidate;
    }

    private void RefreshInstalledFlags()
    {
        var installed = new HashSet<string>(
            _store.Instances.Where(i => IsReadyStatus(i.Status)).Select(i => i.Version),
            StringComparer.OrdinalIgnoreCase);
        foreach (var row in _all)
        {
            row.Installed = installed.Contains(row.Id);
        }
        Notify(nameof(IsInstalled), nameof(InstallButtonText), nameof(InstallHint),
            nameof(HasNameConflict), nameof(NameHint), nameof(CanInstall));
    }

    private static string StageLabel(string? stage) => PageUi.StageLabel(stage);
}
