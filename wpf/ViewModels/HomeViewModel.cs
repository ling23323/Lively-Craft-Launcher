using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.ViewModels;

public sealed class RecentInstanceVm
{
    public string Name { get; init; } = "";
    public string Meta { get; init; } = "";
    public string Initial { get; init; } = "";
}

/// <summary>主页「最近打开的单人游戏」中的一行（一次扫描 saves 得到，点击按存档目录名 quickPlay）。</summary>
public sealed class RecentSaveRow
{
    public string DisplayName { get; init; } = "";
    public string InstanceName { get; init; } = "";
    public string TimeText { get; init; } = "";
    public string SaveFolder { get; init; } = "";
    public Instance? Instance { get; init; }
    public DateTime Time { get; init; }
    public string ToolTip => string.IsNullOrEmpty(InstanceName)
        ? $"点击启动「{DisplayName}」"
        : $"点击启动「{DisplayName}」\n{InstanceName}";
}

/// <summary>主页「最近服务器」中的一行。</summary>
public sealed class RecentServerRow
{
    public ServerEntry Entry { get; init; } = null!;
    public string Name { get; init; } = "";
    public string AddressText { get; init; } = "";
    public string Initial { get; init; } = "?";
    public string ToolTip => $"点击用当前版本连接「{Name}」（{AddressText}）";
}

public sealed class HomeViewModel : INotifyPropertyChanged
{
    private const int RecentSaveLimit = 4;
    private const int RecentServerLimit = 4;

    private readonly Store _store;
    /// <summary>本次运行期间点开过的服务器 → 时间戳（ServerEntry 没有 LastUsed 字段，只用内存记录顺序）。</summary>
    private readonly Dictionary<string, long> _serverLaunchTimes = new(StringComparer.Ordinal);
    private string? _recentSavesError;
    private string _status = "准备就绪";
    private bool _isLaunching;
    private Instance? _selectedLaunchInstance;

    public HomeViewModel(Store store)
    {
        _store = store;
        Recent = new ObservableCollection<RecentInstanceVm>();
        ReloadRecent();
        ReloadLaunchTargets();
        ReloadRecentSaves();
        ReloadRecentServers();
        AppServices.Launcher.Exited += _ =>
        {
            var app = Application.Current;
            if (app?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(RefreshGameState));
            }
            else
            {
                RefreshGameState();
            }
        };
    }

    public bool IsGameRunning => AppServices.Launcher.IsRunning;

    public void RefreshGameState() => OnPropertyChanged(nameof(IsGameRunning));

    public void StopGame()
    {
        AppServices.Launcher.Kill();
        RefreshGameState();
    }

    /// <summary>「启动游戏」卡片里可选的版本 / 版本列表。</summary>
    public ObservableCollection<Instance> LaunchTargets { get; } = new();

    /// <summary>启动卡片当前选中的版本（默认活动版本）。切换后左上角「当前版本」与状态栏同步更新。</summary>
    public Instance? SelectedLaunchInstance
    {
        get => _selectedLaunchInstance;
        set
        {
            if (ReferenceEquals(_selectedLaunchInstance, value)) return;
            _selectedLaunchInstance = value;
            if (value is not null && !ReferenceEquals(_store.ActiveInstance, value))
            {
                _store.Data.ActiveInstanceId = value.Id;
                _store.Save();
                // 左上角卡片 / 状态栏都读活动版本，这里统一刷新
                OnPropertyChanged(nameof(InstanceName));
                OnPropertyChanged(nameof(InstanceMeta));
                OnPropertyChanged(nameof(JavaText));
                OnPropertyChanged(nameof(GameDir));
                OnPropertyChanged(nameof(HasInstance));
                OnPropertyChanged(nameof(HasNoInstance));
                AppServices.NotifySettingsChanged();
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(LaunchSub));
            OnPropertyChanged(nameof(HasLaunchTargets));
        }
    }

    public bool HasLaunchTargets => LaunchTargets.Count > 0;

    private void ReloadLaunchTargets()
    {
        var selectedId = _selectedLaunchInstance?.Id ?? _store.ActiveInstance?.Id;
        LaunchTargets.Clear();
        foreach (var instance in _store.Instances.OrderByDescending(i => i.LastPlayed ?? 0))
        {
            LaunchTargets.Add(instance);
        }
        SelectedLaunchInstance = LaunchTargets.FirstOrDefault(i => i.Id == selectedId) ?? LaunchTargets.FirstOrDefault();
    }

    private void ReloadRecent()
    {
        Recent.Clear();
        foreach (var i in _store.Instances.OrderByDescending(x => x.LastPlayed ?? 0).Take(5))
        {
            Recent.Add(new RecentInstanceVm
            {
                Name = i.Name,
                Meta = $"{i.Version} · {i.ModCount} 个模组",
                Initial = i.Name.Length > 0 ? i.Name[..1].ToUpperInvariant() : "?",
            });
        }
    }

    /// <summary>
    /// 扫描所有版本的 saves 目录，按 level.dat 的最后写入时间取最近的几个存档。
    /// 只枚举一级目录并检查 level.dat 是否存在，避免大世界拖慢主页。
    /// </summary>
    private void ReloadRecentSaves()
    {
        RecentSaves.Clear();
        _recentSavesError = null;
        try
        {
            var rows = new List<RecentSaveRow>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var instance in _store.Instances)
            {
                var savesDir = Path.Combine(PageUi.InstanceDir(_store, instance), "saves");
                try
                {
                    if (!Directory.Exists(savesDir)) continue;
                    foreach (var worldDir in Directory.EnumerateDirectories(savesDir))
                    {
                        var levelFile = Path.Combine(worldDir, "level.dat");
                        if (!File.Exists(levelFile)) continue;

                        var full = SafeFullPath(worldDir);
                        if (!seen.Add(full)) continue;
                        // 与「单人存档」页保持一致：被用户隐藏的存档不进入最近列表
                        if (_store.IsSaveHidden(full)) continue;

                        DateTime time;
                        try
                        {
                            time = File.GetLastWriteTime(levelFile);
                        }
                        catch
                        {
                            continue;
                        }

                        var folder = Path.GetFileName(worldDir);
                        if (string.IsNullOrEmpty(folder)) continue;
                        rows.Add(new RecentSaveRow
                        {
                            DisplayName = folder,
                            SaveFolder = folder,
                            Instance = instance,
                            InstanceName = InstanceLabel(instance),
                            Time = time,
                            TimeText = PageUi.FormatPlayed(new DateTimeOffset(time).ToUnixTimeMilliseconds()),
                        });
                    }
                }
                catch (Exception ex)
                {
                    _recentSavesError ??= ex.Message;
                    AppServices.Log($"读取存档目录失败：{savesDir}（{ex.Message}）");
                }
            }

            foreach (var row in rows.OrderByDescending(r => r.Time).Take(RecentSaveLimit))
            {
                RecentSaves.Add(row);
            }
        }
        catch (Exception ex)
        {
            _recentSavesError ??= ex.Message;
            AppServices.Log("扫描最近存档失败：" + ex);
        }
    }

    /// <summary>
    /// 最近服务器：ServerEntry 目前没有「最近使用」字段，因此按存储顺序展示；
    /// 本次运行里点开过的服务器会临时排到前面（下次启动恢复存储顺序）。
    /// </summary>
    private void ReloadRecentServers()
    {
        RecentServers.Clear();
        try
        {
            var ordered = _store.Servers
                .OrderByDescending(s => _serverLaunchTimes.TryGetValue(s.Id, out var usedAt) ? usedAt : 0)
                .Take(RecentServerLimit);
            foreach (var entry in ordered)
            {
                var name = string.IsNullOrWhiteSpace(entry.Name) ? PageUi.AddressText(entry) : entry.Name;
                RecentServers.Add(new RecentServerRow
                {
                    Entry = entry,
                    Name = name,
                    AddressText = PageUi.AddressText(entry),
                    Initial = name.Length > 0 ? name[..1].ToUpperInvariant() : "?",
                });
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("读取最近服务器失败：" + ex);
        }
    }

    private static string InstanceLabel(Instance instance)
    {
        var name = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
        var version = string.IsNullOrWhiteSpace(instance.Version) ? "" : " · " + instance.Version;
        var loader = string.IsNullOrWhiteSpace(instance.Loader) ? "" : " · " + PageUi.LoaderLabel(instance.Loader);
        return name + version + loader;
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path;
        }
    }

    /// <summary>页面被复用时刷新数据（导航缓存后不会重建版本）。</summary>
    public void Refresh()
    {
        ReloadRecent();
        ReloadLaunchTargets();
        ReloadRecentSaves();
        ReloadRecentServers();
        OnPropertyChanged(nameof(Recent));
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(InstanceName));
        OnPropertyChanged(nameof(InstanceMeta));
        OnPropertyChanged(nameof(LaunchSub));
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(AccountAvatar));
        OnPropertyChanged(nameof(AccountInitial));
        OnPropertyChanged(nameof(AccountType));
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(HasNoAccount));
        OnPropertyChanged(nameof(ShowAccountType));
        OnPropertyChanged(nameof(AccountToolTip));
        OnPropertyChanged(nameof(JavaText));
        OnPropertyChanged(nameof(GameDir));
        OnPropertyChanged(nameof(HasInstance));
        OnPropertyChanged(nameof(HasNoInstance));
        OnPropertyChanged(nameof(HasLaunchTargets));
        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(HasRecentSaves));
        OnPropertyChanged(nameof(HasNoRecentSaves));
        OnPropertyChanged(nameof(RecentSavesEmpty));
        OnPropertyChanged(nameof(HasRecentServers));
        OnPropertyChanged(nameof(HasNoRecentServers));
        OnPropertyChanged(nameof(RecentServersEmpty));
        OnPropertyChanged(nameof(ShowSavesEntry));
        OnPropertyChanged(nameof(ShowServersEntry));
        OnPropertyChanged(nameof(ShowJoinEntry));
        OnPropertyChanged(nameof(ShowServerEntry));
        OnPropertyChanged(nameof(HasAnyGameEntry));
        NotifyHomeLayout();
    }

    /// <summary>主页布局 / 模块开关 / 问候语一次性通知：Refresh 时统一刷新，切页回来即可看到新布局。</summary>
    private void NotifyHomeLayout()
    {
        OnPropertyChanged(nameof(IsCompactLayout));
        OnPropertyChanged(nameof(HomeContentMaxWidth));
        OnPropertyChanged(nameof(HomeContentAlignment));
        OnPropertyChanged(nameof(GreetingText));
        OnPropertyChanged(nameof(HasGreeting));
        OnPropertyChanged(nameof(HasNoGreeting));
        OnPropertyChanged(nameof(ShowCurrentInstance));
        OnPropertyChanged(nameof(ShowGameEntries));
        OnPropertyChanged(nameof(ShowRecentSaves));
        OnPropertyChanged(nameof(ShowRecentServers));
        OnPropertyChanged(nameof(ShowLaunchCard));
        OnPropertyChanged(nameof(ShowRecentInstances));
        OnPropertyChanged(nameof(ShowGameEntryPanel));
        OnPropertyChanged(nameof(ShowRecentRow));
        OnPropertyChanged(nameof(ShowRightPanel));
        OnPropertyChanged(nameof(ShowRightLaunchCard));
        OnPropertyChanged(nameof(ShowInlineLaunchCard));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<RecentInstanceVm> Recent { get; }

    /// <summary>最近打开的单人游戏（最多 4 条，按 level.dat 修改时间排序）。</summary>
    public ObservableCollection<RecentSaveRow> RecentSaves { get; } = new();

    /// <summary>最近服务器（最多 4 条）。</summary>
    public ObservableCollection<RecentServerRow> RecentServers { get; } = new();

    public string InstanceName => _store.ActiveInstance?.Name ?? "还没有版本";
    public string InstanceMeta => _store.ActiveInstance is { } i
        ? $"{i.Version} · {LoaderLabel(i.Loader)} · {i.ModCount} 个模组"
        : "新建一个版本，或从整合包开始";
    public string LaunchSub => SelectedLaunchInstance is { } target
        ? $"{target.Name} · {target.Version} · {LoaderLabel(target.Loader)}"
        : "未选择版本";
    public string AccountName => _store.ActiveAccount?.Name ?? "未添加账户";
    public System.Windows.Media.ImageSource? AccountAvatar
    {
        get
        {
            var path = _store.ActiveAccount?.AvatarPath;
            if (string.IsNullOrWhiteSpace(path)) path = _store.ActiveAccount?.SkinPath;
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                if (!path.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !System.IO.File.Exists(path)) return null;
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.RelativeOrAbsolute);
                bmp.EndInit();
                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }

    public string AccountInitial => string.IsNullOrEmpty(_store.ActiveAccount?.Name)
        ? "?"
        : _store.ActiveAccount!.Name[..1].ToUpperInvariant();
    public string AccountType => _store.ActiveAccount?.Type switch
    {
        null => "",
        "microsoft" => "微软账户",
        "thirdparty" => "第三方账户",
        _ => "离线账户",
    };

    /// <summary>是否已有账户（右上角账户卡片据此决定点击行为）。</summary>
    public bool HasAccount => _store.ActiveAccount is not null;
    /// <summary>没有账户时右上角账户卡片显示「+」角标（悬停出现）。</summary>
    public bool HasNoAccount => !HasAccount;
    /// <summary>没有账户时不显示账户类型副标题（不再提醒「启动时会提示添加」）。</summary>
    public bool ShowAccountType => HasAccount;
    /// <summary>右上角账户卡片悬停提示：有账户 → 打开账户页；没有 → 添加账户。</summary>
    public string AccountToolTip => HasAccount ? "打开账户页面" : "添加账户";
    public string JavaText
    {
        get
        {
            var java = AppServices.Java.Detect();
            return java.Count > 0 ? $"Java {java[0].Major}" : "未检测到 Java";
        }
    }
    public string GameDir => Paths.GameDir(_store.Settings.GameDir);

    public string Status
    {
        get => _status;
        private set { _status = value; OnPropertyChanged(); }
    }

    public bool HasInstance => _store.ActiveInstance is not null;
    public bool HasRecent => Recent.Count > 0;

    // ---------- 最近单人游戏 / 最近服务器 ----------
    public bool HasRecentSaves => RecentSaves.Count > 0;
    public bool HasNoRecentSaves => !HasRecentSaves;
    public bool HasRecentServers => RecentServers.Count > 0;
    public bool HasNoRecentServers => !HasRecentServers;
    public string RecentSavesEmpty => _recentSavesError is null
        ? "还没有单人存档。进入游戏创建世界后会出现在这里。"
        : "读取存档目录失败：" + _recentSavesError;
    public string RecentServersEmpty => "还没有服务器。在「服务器列表」添加后会出现在这里。";

    // ---------- 主页游戏入口（可在 设置 → 外观 → 主页入口 隐藏） ----------
    public bool ShowSavesEntry => _store.Settings.ShowHomeSaves;
    public bool ShowServersEntry => _store.Settings.ShowHomeServers;
    public bool ShowJoinEntry => _store.Settings.ShowHomeJoin;
    public bool ShowServerEntry => _store.Settings.ShowHomeServer;
    public bool HasAnyGameEntry => ShowSavesEntry || ShowServersEntry || ShowJoinEntry || ShowServerEntry;

    // ---------- 主页布局（设置 → 外观 → 主页布局） ----------
    /// <summary>紧凑单栏布局：隐藏右侧「最近版本 / 启动游戏」，左栏加宽，启动卡片移到左栏底部。</summary>
    public bool IsCompactLayout => string.Equals(_store.Settings.HomeLayout, "compact", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> HomeModuleOrder => _store.Settings.HomeModuleOrder;

    public void SaveHomeModuleOrder(IEnumerable<string> keys)
    {
        _store.Settings.HomeModuleOrder = keys.Where(k => !string.IsNullOrWhiteSpace(k)).ToList();
        _store.Save();
    }

    

    /// <summary>左栏最大宽度：标准 640 / 紧凑 960（改布局后由 Refresh 通知）。</summary>
    public double HomeContentMaxWidth => IsCompactLayout ? 960 : 640;

    /// <summary>紧凑布局下拉伸左栏以利用宽度；标准布局保持原来的左对齐窄栏。</summary>
    public HorizontalAlignment HomeContentAlignment => IsCompactLayout ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;

    /// <summary>主页问候语：「问候语，账户名」；留空表示不显示问候（标题回退为「主页」）。</summary>
    public string GreetingText
    {
        get
        {
            var greeting = (_store.Settings.HomeGreeting ?? "").Trim();
            if (greeting.Length == 0) return "";
            var account = _store.ActiveAccount?.Name;
            return string.IsNullOrWhiteSpace(account) ? greeting : $"{greeting}，{account}";
        }
    }

    public bool HasGreeting => !string.IsNullOrEmpty(GreetingText);
    public bool HasNoGreeting => !HasGreeting;

    // ---------- 主页模块开关（设置 → 外观 → 主页布局） ----------
    public bool ShowCurrentInstance => _store.Settings.HomeShowCurrentInstance;
    public bool ShowGameEntries => _store.Settings.HomeShowGameEntries;
    public bool ShowRecentSaves => _store.Settings.HomeShowRecentSaves;
    public bool ShowRecentServers => _store.Settings.HomeShowRecentServers;
    public bool ShowLaunchCard => _store.Settings.HomeShowLaunchCard;
    public bool ShowRecentInstances => _store.Settings.HomeShowRecentInstances;

    /// <summary>当前版本卡片里的游戏快捷入口：模块开关 + 至少一个「主页入口」开着才显示。</summary>
    public bool ShowGameEntryPanel => ShowCurrentInstance && ShowGameEntries && HasAnyGameEntry;

    /// <summary>「最近存档 / 最近服务器」整行：至少显示一张卡片。</summary>
    public bool ShowRecentRow => ShowRecentSaves || ShowRecentServers;

    /// <summary>右下角面板（最近版本 + 启动卡片）：标准布局且至少一张卡片显示。</summary>
    public bool ShowRightPanel => !IsCompactLayout && (ShowRecentInstances || ShowLaunchCard);
    public bool ShowRightLaunchCard => ShowLaunchCard && !IsCompactLayout;
    /// <summary>紧凑布局的启动卡片：从右下角移到左栏底部，保证紧凑布局下仍能启动游戏。</summary>
    public bool ShowInlineLaunchCard => ShowLaunchCard && IsCompactLayout;

    /// <summary>所有主页模块都被隐藏时显示一张提示卡片（账户卡片与问候语不受影响）。</summary>
    public bool ShowEmptyState => !ShowCurrentInstance && !ShowRecentSaves && !ShowRecentServers && !ShowLaunchCard && !ShowRecentInstances;

    /// <summary>是否正在启动（防止双击重复拉起两个游戏进程）。</summary>
    public bool IsLaunching
    {
        get => _isLaunching;
        private set
        {
            if (_isLaunching == value) return;
            _isLaunching = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanLaunch));
        }
    }

    public bool CanLaunch => !_isLaunching && HasLaunchTargets;

    public bool HasNoInstance => _store.ActiveInstance is null;

    public async Task LaunchAsync()
    {
        if (IsLaunching) return;
        // 启动卡片里可以切换版本：优先用选中的版本，未选择时回退到活动版本
        var instance = SelectedLaunchInstance ?? _store.ActiveInstance;
        if (instance is null)
        {
            Views.MessageDialog.Show(null, "Lively Craft Launcher", "请先创建一个游戏版本。");
            return;
        }
        // 零账户：弹出「添加账户」选择器，添加成功后继续启动；取消则中止。
        var account = await EnsureAccountAsync();
        if (account is null) return;
        if (!ReferenceEquals(instance, _store.ActiveInstance))
        {
            _store.Data.ActiveInstanceId = instance.Id;
            _store.Save();
        }

        IsLaunching = true;
        try
        {
            Status = "正在启动…";
            var progress = new Progress<LaunchProgress>(p => Status = string.IsNullOrEmpty(p.Detail) ? p.Stage : $"{p.Detail} {(p.Percent > 0 ? $"{p.Percent:0}%" : "")}");
            var result = await AppServices.Launcher.LaunchAsync(instance, account, null, progress);
            if (!result.Ok)
            {
                await ReportLaunchFailureAsync(instance, result);
                return;
            }
            Status = "游戏已启动";
            Refresh();
            if (result.ShouldCloseLauncher) Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            HandleLaunchException(instance, ex);
        }
        finally
        {
            IsLaunching = false;
        }
    }

    /// <summary>直接启动指定版本（主页最近版本点击）。</summary>
    public async Task LaunchInstanceAsync(Instance target)
    {
        if (target is null) return;
        SelectedLaunchInstance = target;
        await LaunchAsync();
    }

    /// <summary>点击「最近打开的单人游戏」：启动所属版本并用 quickPlay 直接进入该世界。</summary>
    public async Task LaunchRecentSave(RecentSaveRow? row)
    {
        if (row?.Instance is not { } instance) return;
        if (IsLaunching) return;

        var savesDir = Path.Combine(PageUi.InstanceDir(_store, instance), "saves");
        var worldDir = Path.Combine(savesDir, row.SaveFolder);
        if (string.IsNullOrWhiteSpace(row.SaveFolder) || !Directory.Exists(worldDir) || !File.Exists(Path.Combine(worldDir, "level.dat")))
        {
            // 存档可能在切页期间被删除 / 移动：刷新最近列表并给出提示，不拉起游戏。
            Status = "存档已不存在，已刷新最近列表";
            Refresh();
            return;
        }

        var account = await EnsureAccountAsync();
        if (account is null) return;

        // 让「启动游戏」卡片与状态栏一起切到存档所属版本（同时写入 ActiveInstanceId）。
        SelectedLaunchInstance = instance;

        IsLaunching = true;
        try
        {
            Status = $"正在启动存档「{row.DisplayName}」…";
            var progress = new Progress<LaunchProgress>(p => Status = string.IsNullOrEmpty(p.Detail) ? p.Stage : $"{p.Detail} {(p.Percent > 0 ? $"{p.Percent:0}%" : "")}");
            // SaveFolder 是存档目录名：1.20+ 通过 --quickPlaySingleplayer 直接进入该世界。
            var result = await AppServices.Launcher.LaunchAsync(instance, account, null, progress, row.SaveFolder);
            if (!result.Ok)
            {
                await ReportLaunchFailureAsync(instance, result);
                return;
            }
            Status = "游戏已启动";
            Refresh();
            if (result.ShouldCloseLauncher) Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            HandleLaunchException(instance, ex);
        }
        finally
        {
            IsLaunching = false;
        }
    }

    /// <summary>点击「最近服务器」：用当前版本连接服务器地址。</summary>
    public async Task LaunchRecentServer(ServerEntry? entry)
    {
        if (entry is null || IsLaunching) return;
        var instance = _store.ActiveInstance;
        if (instance is null)
        {
            Status = "还没有游戏版本：先在「版本」里创建并安装一个版本，再连接服务器";
            return;
        }
        if (string.IsNullOrWhiteSpace(entry.Address))
        {
            Status = "这个服务器还没有填写地址";
            return;
        }

        var account = await EnsureAccountAsync();
        if (account is null) return;

        var address = PageUi.AddressText(entry);
        var serverName = string.IsNullOrWhiteSpace(entry.Name) ? address : entry.Name;
        IsLaunching = true;
        try
        {
            Status = $"正在连接「{serverName}」…";
            var progress = new Progress<LaunchProgress>(p => Status = string.IsNullOrEmpty(p.Detail) ? p.Stage : $"{p.Detail} {(p.Percent > 0 ? $"{p.Percent:0}%" : "")}");
            var result = await AppServices.Launcher.LaunchAsync(instance, account, address, progress);
            if (!result.Ok)
            {
                await ReportLaunchFailureAsync(instance, result);
                return;
            }
            var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            instance.LastPlayed = now;
            _store.Save();
            // 本次运行中最近点开的服务器排到「最近服务器」最前面（ServerEntry 没有 LastUsed 字段，不落盘）。
            _serverLaunchTimes[entry.Id] = now;
            Status = $"正在用「{instance.Name}」连接 {address}";
            Refresh();
            if (result.ShouldCloseLauncher) Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            HandleLaunchException(instance, ex);
        }
        finally
        {
            IsLaunching = false;
        }
    }

    /// <summary>没有账户时弹出「添加账户」选择器；添加成功后立即刷新右上角账户卡片。</summary>
    private async Task<Account?> EnsureAccountAsync()
    {
        var account = _store.ActiveAccount;
        if (account is not null) return account;
        // 弹窗期间用 IsLaunching 防止重复点击再弹一个选择器。
        IsLaunching = true;
        try
        {
            account = await Views.AccountPrompt.EnsureAccountAsync(_store, Application.Current?.MainWindow);
        }
        finally
        {
            IsLaunching = false;
        }
        if (account is null)
        {
            Status = "已取消启动：未添加账户";
            return null;
        }
        // 账户是刚添加的：主页账户卡片立即刷新（不必等切页）。
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(AccountAvatar));
        OnPropertyChanged(nameof(AccountInitial));
        OnPropertyChanged(nameof(AccountType));
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(HasNoAccount));
        OnPropertyChanged(nameof(ShowAccountType));
        OnPropertyChanged(nameof(AccountToolTip));
        // 问候语拼接了账户名：刚添加账户后一起刷新。
        OnPropertyChanged(nameof(GreetingText));
        OnPropertyChanged(nameof(HasGreeting));
        OnPropertyChanged(nameof(HasNoGreeting));
        return account;
    }

    /// <summary>启动失败：与「启动游戏」卡片一致的 Java / 登录 / 失败报告三条分支。</summary>
    private async Task ReportLaunchFailureAsync(Instance instance, LaunchResult result)
    {
        Status = result.Error ?? "启动失败";
        if (result.NeedsJava)
        {
            // Java 不满足要求改用主窗口内的模态卡片；等待用户选择后再决定是否跳到设置页。
            if (await Views.JavaMissingView.AskAsync(result.RequiredJava, result.FoundJava, instance.Name))
            {
                NavigateTo("settings");
            }
            return;
        }
        if (result.NeedsLogin)
        {
            NavigateTo("accounts");
            Views.MessageDialog.Show(null, "需要重新登录", result.Error ?? "登录已过期，请重新登录。");
            return;
        }
        // 不是 Java / 登录问题：先自动尝试检查并修复版本文件，修复无果再报告。
        try
        {
            Status = "检测到启动异常，正在自动检查并修复版本文件…";
            var repaired = await AppServices.Launcher.InstallVersionAsync(instance, null, CancellationToken.None);
            if (repaired)
            {
                Status = "已修复版本文件，请重新启动游戏。";
                Views.MessageDialog.Show(null, "已尝试修复", "启动异常后已自动校验并修复版本文件，请重新点击启动。若再次失败，请查看日志或导出报告。");
                return;
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("启动异常自动修复失败：" + ex.Message);
        }
        Status = result.Error ?? "启动失败";
        // 修复无果：弹出 PCL2 风格的启动失败报告（可能原因 + 建议 + 日志末尾），不再只弹一行错误。
        Views.LaunchErrorView.Show(
            AppServices.Crash.AnalyzeLaunchFailure(instance, result, AppServices.Launcher.RecentLogLines));
    }

    private void HandleLaunchException(Instance instance, Exception ex)
    {
        AppServices.Log("主页启动失败：" + ex);
        Status = "启动失败：" + ex.Message;
        var failure = new LaunchResult { Ok = false, Error = "启动失败：" + ex.Message };
        Views.LaunchErrorView.Show(
            AppServices.Crash.AnalyzeLaunchFailure(instance, failure, AppServices.Launcher.RecentLogLines));
    }

    private static void NavigateTo(string page)
        => (Application.Current?.MainWindow as MainWindow)?.NavigateTo(page);

    public static string LoaderLabel(string loader) => loader switch
    {
        "vanilla" => "原版",
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        _ => loader,
    };

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
