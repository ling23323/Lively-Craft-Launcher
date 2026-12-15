using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using LivelyCraft.Services;
using LivelyCraft.Views;

namespace LivelyCraft.ViewModels;

public sealed class NavEntry : INotifyPropertyChanged
{
    private bool _isSelected;
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    /// <summary>侧栏导航图标（Segoe MDL2 Assets 字形）。</summary>
    public string Glyph { get; init; } = "\uE8B7";
    public List<SubItem> Subs { get; init; } = new();

    /// <summary>侧栏导航的选中态（让当前所在栏目高亮，程序化跳转后也正确）。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class SubItem : INotifyPropertyChanged
{
    private bool _isSelected;
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public string? PageOverride { get; init; }

    /// <summary>
    /// 不显示在侧栏子菜单里，但仍保留在父栏目的 Subs 中：
    /// 账户 / 联机 / 游戏日志 / 清理不再占据设置侧栏顶层，改为由「帮助」「数据」页的入口打开，
    /// 同时保证 LCL_START_PAGE=settings&amp;SUB=account 这类旧路由仍然可用。
    /// </summary>
    public bool HiddenInNav { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class ShellViewModel : INotifyPropertyChanged
{
    private readonly Store _store;
    private readonly Dictionary<string, object> _viewCache = new(StringComparer.Ordinal);
    private object? _currentView;
    private NavEntry? _current;
    private SubItem? _currentSub;
    private string _currentPageKey = "";
    private NavEntry? _returnEntry;
    private SubItem? _returnSub;
    /// <summary>
    /// 进入「下载任务」前的来源：来源入口 key + 子页 key（只记 key，不持有入口对象；
    /// RefreshNav 重建 NavItems 后仍能在返回时重新解析）。空 key 表示没有来源（如启动直达）。
    /// </summary>
    private string _downloadTasksReturnKey = "";
    private string _downloadTasksReturnSubKey = "";

    /// <summary>主页 / 版本页打开的「版本设置」页面：不在侧栏导航里，页面内部有自己的左侧菜单。</summary>
    public void OpenInstanceSettings(string? instanceId = null)
    {
        var target = _store.Instances.FirstOrDefault(item => item.Id == instanceId)
                     ?? _store.ActiveInstance
                     ?? _store.Instances.FirstOrDefault();
        if (target is null)
        {
            Navigate(NavItems.FirstOrDefault(entry => entry.Key == "instances") ?? NavItems.First());
            return;
        }

        if (!string.Equals(_store.Data.ActiveInstanceId, target.Id, StringComparison.Ordinal))
        {
            _store.Data.ActiveInstanceId = target.Id;
            _store.Save();
        }

        if (!string.Equals(Current?.Key, "instance-settings", StringComparison.Ordinal))
        {
            _returnEntry = Current;
            _returnSub = CurrentSub;
        }
        var entry = new NavEntry { Key = "instance-settings", Label = "版本设置" };
        Navigate(entry);
    }

    /// <summary>从版本设置返回打开它之前的页面（主页 / 游戏 / 下载等）。</summary>
    public void ReturnFromInstanceSettings()
    {
        if (_returnEntry is not null)
        {
            var entry = _returnEntry;
            var sub = _returnSub;
            _returnEntry = null;
            _returnSub = null;
            Navigate(entry, sub);
            return;
        }
        Navigate(NavItems.FirstOrDefault(n => n.Key == "instances") ?? NavItems.First());
    }

    /// <summary>
    /// 独立的「下载任务」页面：不在侧栏导航里（与工具 / 皮肤 / 版本设置一样是合成页面），
    /// 由外部路由 LCL_START_PAGE=download-tasks 打开，列出进行中与已结束的下载 / 安装任务。
    /// </summary>
    private readonly NavEntry _downloadTasksEntry = new()
    {
        Key = "download-tasks",
        Label = "下载任务",
        Glyph = "\uE896",
    };

    /// <summary>
    /// 主页入口打开的「游戏」页面组：不在侧栏导航里，但保留侧栏子菜单。
    /// 「多开」「游戏截图」入口已移除，只保留单人存档 / 服务器列表 / 联机；
    /// 三个子页的可见性由「侧栏 / 游戏页入口」开关（ShowHome*）控制，导航时按当前设置过滤。
    /// </summary>
    private readonly NavEntry _gameEntry = new()
    {
        Key = "games",
        Label = "游戏",
        Glyph = "\uE7FC",
        Subs =
        {
            new SubItem { Key = "saves", Label = "单人存档" },
            new SubItem { Key = "servers", Label = "服务器列表" },
            new SubItem { Key = "join", Label = "联机" },
        },
    };

    public ObservableCollection<NavEntry> NavItems { get; } = new();
    public ObservableCollection<SubItem> SubItems { get; } = new();

    /// <summary>上一次构建侧栏导航时的可见性签名：只有隐藏入口 / 游戏页入口开关变化才重建导航。</summary>
    private string _navSignature = "";

    public ShellViewModel(Store store)
    {
        _store = store;
        AccountSkins.Updated += OnAccountSkinsUpdated;
        BuildNavItems();
        Navigate(NavItems.FirstOrDefault(entry => entry.Key == "home") ?? NavItems.First());
    }

    /// <summary>
    /// 导航可见性签名：侧栏入口隐藏（HideNav*）与游戏页入口开关（ShowHome*）。
    /// 主题 / 强调色 / 动画等其它设置变化时签名不变，RefreshNav 直接返回，不重建导航、不闪动。
    /// </summary>
    private string NavVisibilitySignature()
    {
        var settings = _store.Settings;
        return string.Concat(
            settings.HideNavInstances ? "1" : "0",
            settings.HideNavDownload ? "1" : "0",
            settings.HideNavAccounts ? "1" : "0",
            settings.ShowHomeSaves ? "1" : "0",
            settings.ShowHomeServers ? "1" : "0",
            settings.ShowHomeJoin ? "1" : "0");
    }

    /// <summary>按当前设置构建侧栏导航（构造与 RefreshNav 共用）。</summary>
    private void BuildNavItems()
    {
        _navSignature = NavVisibilitySignature();
        var settings = _store.Settings;
        NavItems.Clear();
        NavItems.Add(new NavEntry
        {
            Key = "home", Label = "主页", Glyph = "\uE80F",
        });
        if (!settings.HideNavInstances)
        {
            // 游戏子页入口同样受 ShowHome* 控制：关闭后立即从侧栏「游戏」子菜单消失。
            var subs = new List<SubItem> { new() { Key = "all", Label = "全部版本" } };
            if (settings.ShowHomeSaves) subs.Add(new SubItem { Key = "saves", Label = "单人存档", PageOverride = "games" });
            if (settings.ShowHomeServers) subs.Add(new SubItem { Key = "servers", Label = "服务器列表", PageOverride = "games" });
            if (settings.ShowHomeJoin) subs.Add(new SubItem { Key = "join", Label = "联机", PageOverride = "games" });
            NavItems.Add(new NavEntry
            {
                Key = "instances", Label = "游戏", Glyph = "\uE7FC",
                Subs = subs,
            });
        }
        if (!settings.HideNavDownload)
        {
            NavItems.Add(new NavEntry
            {
                Key = "download", Label = "下载", Glyph = "\uE896",
                Subs =
                {
                    new SubItem { Key = "vanilla", Label = "原版" },
                    new SubItem { Key = "mod", Label = "模组" },
                    new SubItem { Key = "modpack", Label = "整合包" },
                    new SubItem { Key = "resourcepack", Label = "资源包" },
                    new SubItem { Key = "datapack", Label = "数据包" },
                    new SubItem { Key = "shader", Label = "光影" },
                },
            });
        }
        if (!settings.HideNavAccounts)
        {
            NavItems.Add(new NavEntry
            {
                Key = "accounts", Label = "账户", Glyph = "\uE77B",
            });
        }
        NavItems.Add(new NavEntry
        {
            Key = "join", Label = "联机", Glyph = "\uE774",
        });
        NavItems.Add(new NavEntry
        {
            Key = "settings", Label = "设置", Glyph = "\uE713",
            Subs =
            {
                new SubItem { Key = "launch", Label = "启动" },
                new SubItem { Key = "config", Label = "游戏配置", PageOverride = "config" },
                new SubItem { Key = "download", Label = "下载" },
                    // 之前漏了入口，导致该分区永远无法打开、CurseForge 也就无法配置。
                    new SubItem { Key = "appearance", Label = "外观" },
                new SubItem { Key = "data", Label = "数据" },
                new SubItem { Key = "help", Label = "帮助" },
                new SubItem { Key = "about", Label = "关于" },
            },
        });
    }

    private void OnAccountSkinsUpdated()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            OnPropertyChanged(nameof(AccountAvatar));
            OnPropertyChanged(nameof(HasAccountAvatar));
        }));
    }

    /// <summary>
    /// 从主页 / 外部路由打开游戏相关页面（单人存档 / 服务器列表 / 联机）。
    /// 「多开」「游戏截图」入口已移除，旧脚本里的 multi / screenshots 等 key 回退到第一个可见子页；
    /// 若三个入口都被隐藏则回退主页，避免打开空白分组。
    /// </summary>
    public void OpenGamePage(string sub)
    {
        var visible = VisibleSubs(_gameEntry);
        if (visible.Count == 0)
        {
            Navigate(NavItems.FirstOrDefault(entry => entry.Key == "home") ?? NavItems[0]);
            return;
        }
        var target = visible.FirstOrDefault(item => string.Equals(item.Key, sub, StringComparison.Ordinal)) ?? visible[0];
        Navigate(_gameEntry, target);
    }

    /// <summary>
    /// 打开独立的「下载任务」页面（不在侧栏导航里；LCL_START_PAGE=download-tasks 打开）。
    /// 默认记录当前页面作为「返回上级」的来源；启动直达等没有来源的场景传 false（返回时回退下载页）。
    /// </summary>
    public void OpenDownloadTasks(bool rememberReturnSource = true)
        => Navigate(_downloadTasksEntry, null, rememberReturnSource);

    /// <summary>打开设置分区（数据 / 帮助等）；日志与清理现在内嵌在数据页。</summary>
    public void OpenSettingsSection(string key)
    {
        var settings = NavItems.FirstOrDefault(entry => entry.Key == "settings");
        if (settings is null) return;
        var sub = settings.Subs.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.Ordinal));
        if (sub is null) return;
        Navigate(settings, sub);
    }

    /// <summary>侧栏账户卡：打开账户页。</summary>
    public void OpenAccounts()
    {
        var entry = NavItems.FirstOrDefault(item => item.Key == "accounts");
        if (entry is not null)
        {
            Navigate(entry);
            return;
        }
        // 侧栏「账户」入口被隐藏时，账户卡仍可临时打开账户页（与 MainWindow.NavigateTo 的兜底一致，不静默失败）。
        Navigate(new NavEntry { Key = "accounts", Label = "账户", Glyph = "\uE77B" });
    }

    /// <summary>该游戏页面是否在设置里被隐藏（主页入口与侧栏子菜单都据此过滤）。</summary>
    public bool IsGamePageVisible(string sub) => sub switch
    {
        "saves" => _store.Settings.ShowHomeSaves,
        "servers" => _store.Settings.ShowHomeServers,
        "join" => _store.Settings.ShowHomeJoin,
        _ => true,
    };

    /// <summary>「游戏」分组（侧栏游戏入口与主页游戏页入口）的子页受 ShowHome* 控制，其余栏目的子页始终可见。</summary>
    private bool IsGameGroup(NavEntry entry)
        => ReferenceEquals(entry, _gameEntry) || string.Equals(entry.Key, "instances", StringComparison.Ordinal);

    /// <summary>按当前设置取出一个导航入口可见的子页列表（隐藏的 saves / servers / join 不参与导航与子菜单）。</summary>
    private List<SubItem> VisibleSubs(NavEntry entry)
        => IsGameGroup(entry)
            ? entry.Subs.Where(item => IsGamePageVisible(item.Key)).ToList()
            : entry.Subs.ToList();

    /// <summary>重建侧栏子菜单（SubItems）并同步子项选中态；HiddenInNav 的子页仍保留 IsSelected 但不显示。</summary>
    private void RebuildSubItems(NavEntry entry, SubItem? selected)
    {
        SubItems.Clear();
        foreach (var item in VisibleSubs(entry))
        {
            item.IsSelected = ReferenceEquals(item, selected);
            // 隐藏的子页（账户 / 联机 / 游戏日志 / 清理）不进入侧栏子菜单，但仍可被选为导航目标。
            if (!item.HiddenInNav) SubItems.Add(item);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public object? CurrentView
    {
        get => _currentView;
        private set { _currentView = value; OnPropertyChanged(); }
    }

    public NavEntry? Current
    {
        get => _current;
        private set
        {
            _current = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IsDownloadPage));
            OnPropertyChanged(nameof(HasSubNav));
        }
    }

    public SubItem? CurrentSub
    {
        get => _currentSub;
        private set
        {
            _currentSub = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Crumb));
            OnPropertyChanged(nameof(CrumbSuffix));
            OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IsDownloadPage));
        }
    }

    public bool HasSubNav => SubItems.Count > 0;

    public string PageTitle => Current?.Label ?? "主页";

    /// <summary>当前是否在下载页（用于左侧菜单底部常驻的下载任务入口）。</summary>
    public bool IsDownloadPage => string.Equals(Current?.Key, "download", StringComparison.OrdinalIgnoreCase);

    public string Crumb => CurrentSub?.Label ?? "";
    public string CrumbSuffix => string.IsNullOrWhiteSpace(Crumb) ? "" : " / " + Crumb;

    public string InstanceName => _store.ActiveInstance?.Name ?? "未选择版本";
    public string InstanceMeta => _store.ActiveInstance is { } inst ? $"{inst.Version} · {inst.Loader}" : "去创建一个版本";
    public string AccountName => _store.ActiveAccount?.Name ?? "未添加账户";
    /// <summary>侧栏账户头像：优先本地皮肤头颅，远程皮肤缓存后用缓存头像，否则用默认皮肤头颅。</summary>
    public System.Windows.Media.ImageSource? AccountAvatar
    {
        get
        {
            var account = _store.ActiveAccount;
            if (account is null) return null;
            var local = AccountSkins.ResolveHeadSource(_store, account);
            return local is not null
                ? PageImages.LoadHead(local) ?? PageImages.DefaultHeadFor(account)
                : PageImages.DefaultHeadFor(account);
        }
    }
    public bool HasAccountAvatar => AccountAvatar is not null;
    /// <summary>侧栏账户卡的头像占位字母。</summary>
    public string AccountInitial
    {
        get
        {
            var name = (_store.ActiveAccount?.Name ?? "").Trim();
            return name.Length > 0 ? name[..1].ToUpperInvariant() : "?";
        }
    }
    /// <summary>是否已添加账户；未登录时不显示账户类型副标题。</summary>
    public bool HasAccount => _store.ActiveAccount is not null;
    public bool ShowAccountType => HasAccount;
    public string AccountType => _store.ActiveAccount?.Type switch
    {
        "microsoft" => "微软账户",
        "thirdparty" => "第三方",
        "offline" => "离线",
        _ => "",
    };

    public void Navigate(NavEntry entry, SubItem? sub = null, bool rememberDownloadTasksSource = true)
    {
        var visibleSubs = VisibleSubs(entry);
        // 游戏组的页面全部被隐藏时回到主页，避免进入空白分组。
        if (ReferenceEquals(entry, _gameEntry) && visibleSubs.Count == 0)
        {
            entry = NavItems[0];
            sub = null;
            visibleSubs = VisibleSubs(entry);
        }

        var target = sub is not null && visibleSubs.Contains(sub) ? sub : visibleSubs.FirstOrDefault();
        var pageKey = target?.PageOverride ?? entry.Key;
        var pageIdentity = pageKey + "|" + (target?.Key ?? "");
        // 重复点击同一个导航项不做任何事：避免安装/启动中误点导致页面重建、进度消失或重复操作。
        if (string.Equals(pageIdentity, _currentPageKey, StringComparison.Ordinal)) return;

        // 进入「下载任务」前记录来源（当前入口 key + 子页 key）；已在下载任务页时上面的重复守卫已直接返回，
        // 不会覆盖来源。再次从其它页面进入时会覆盖为新的来源。
        if (string.Equals(pageKey, "download-tasks", StringComparison.Ordinal))
        {
            if (rememberDownloadTasksSource)
            {
                _downloadTasksReturnKey = Current?.Key ?? "";
                _downloadTasksReturnSubKey = CurrentSub?.Key ?? "";
            }
            else
            {
                _downloadTasksReturnKey = "";
                _downloadTasksReturnSubKey = "";
            }
        }

        Current = entry;
        foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, entry);
        RebuildSubItems(entry, target);
        CurrentSub = target;
        _currentPageKey = pageIdentity;

        // 设置页的所有子页共用同一个 SettingsView 实例：否则逛一圈设置会常驻 9 份
        // 「9 个分区」的可视树。切换子页只切换可见分区（SettingsView.SwitchSub）。
        var cacheKey = string.Equals(pageKey, "settings", StringComparison.Ordinal) ? "settings" : pageIdentity;

        if (!_viewCache.TryGetValue(cacheKey, out var view))
        {
            view = pageKey switch
            {
                "home" => new HomeView(_store),
                "instances" => new InstancesView(_store, target?.Key ?? "all"),
                "download" => target?.Key is "mod" or "modpack" or "resourcepack" or "datapack" or "shader"
                    ? new ResourcesView(_store, target!.Key)
                    : new DownloadView(_store, "vanilla"),
                "games" => new GamesView(_store, target?.Key ?? "saves"),
                "join" => new GamesView(_store, "join"),
                "accounts" => new AccountsView(_store, target?.Key ?? "accounts"),
                
                "download-tasks" => new DownloadTasksView(),
                "settings" => new SettingsView(_store, target?.Key ?? "launch"),
                "config" => new ConfigView(_store, "config"),
                "instance-settings" => new InstanceSettingsView(_store),
                _ => new HomeView(_store),
            };
            _viewCache[cacheKey] = view;
        }
        else if (view is SettingsView settingsView)
        {
            // 复用的设置页：只切换子页（含「启动」页未保存改动的询问）。
            settingsView.SwitchSub(target?.Key ?? "launch");
        }
        else
        {
            // 复用页面时刷新一次数据（安装/启动进度因此不会因为切页而丢失）
            RefreshCachedView(view);
        }

        CurrentView = view;
        OnPropertyChanged(nameof(HasSubNav));
        RefreshActive();
    }

    /// <summary>
    /// 下载任务页「返回上级」：按进入时记录的来源 key 重新解析当前入口（不持有旧对象，
    /// RefreshNav 重建 NavItems 后仍能定位），回到打开下载任务之前的页面。
    /// 来源入口 / 子页已被隐藏或不存在、来源是合成页（版本设置等）或启动直达无来源时，
    /// 回退下载页；下载页也不可用时回退主页。
    /// </summary>
    public void ReturnFromDownloadTasks()
    {
        var entryKey = _downloadTasksReturnKey;
        var subKey = _downloadTasksReturnSubKey;

        // 来源是主页入口打开的游戏页（不在侧栏 NavItems 里）：按 _gameEntry 与 ShowHome* 可见性解析。
        if (string.Equals(entryKey, "games", StringComparison.Ordinal))
        {
            var gameSub = subKey.Length == 0
                ? null
                : _gameEntry.Subs.FirstOrDefault(item =>
                    string.Equals(item.Key, subKey, StringComparison.Ordinal) && IsGamePageVisible(item.Key));
            if (gameSub is not null && VisibleSubs(_gameEntry).Count > 0)
            {
                Navigate(_gameEntry, gameSub);
                return;
            }
            FallbackFromDownloadTasks();
            return;
        }

        // 侧栏入口：按 key 找 RefreshNav 重建后的新入口，再按子页 key 找仍可见的子页。
        var sourceEntry = entryKey.Length == 0
            ? null
            : NavItems.FirstOrDefault(item => string.Equals(item.Key, entryKey, StringComparison.Ordinal));
        if (sourceEntry is not null)
        {
            if (sourceEntry.Subs.Count == 0)
            {
                Navigate(sourceEntry);
                return;
            }
            var visibleSubs = VisibleSubs(sourceEntry);
            var sourceSub = subKey.Length == 0
                ? visibleSubs.FirstOrDefault()
                : visibleSubs.FirstOrDefault(item => string.Equals(item.Key, subKey, StringComparison.Ordinal));
            if (sourceSub is not null)
            {
                Navigate(sourceEntry, sourceSub);
                return;
            }
        }

        // 覆盖：无来源（启动直达）、来源是合成页（版本设置等）、来源入口 / 子页已被隐藏或删除。
        FallbackFromDownloadTasks();
    }

    /// <summary>下载任务页「返回上级」的兜底：先回下载页（入口可见时），连下载页入口也不可用时回主页。</summary>
    private void FallbackFromDownloadTasks()
    {
        var download = NavItems.FirstOrDefault(item => string.Equals(item.Key, "download", StringComparison.Ordinal));
        if (download is not null)
        {
            Navigate(download);
            return;
        }
        Navigate(NavItems.FirstOrDefault(item => string.Equals(item.Key, "home", StringComparison.Ordinal)) ?? NavItems[0]);
    }

    /// <summary>
    /// 设置变化后刷新侧栏导航（MainWindow.OnAppSettingsChanged 调用）。
    /// 只有隐藏入口 / 游戏页入口开关变化时才重建 NavItems 与子菜单；主题、强调色等其它设置直接返回，避免闪动。
    /// 重建后保持当前页面（CurrentView 与视图缓存不动）；若当前页被隐藏则回退主页。
    /// </summary>
    public void RefreshNav()
    {
        if (string.Equals(NavVisibilitySignature(), _navSignature, StringComparison.Ordinal)) return;

        // NavItems 重建后入口对象都是新的：先记下当前页由哪个入口承载、停在哪个子页，重建后按 key 重新定位。
        var oldCurrent = Current;
        var oldEntryKey = oldCurrent?.Key ?? "";
        var oldSubKey = CurrentSub?.Key ?? "";
        var wasGameEntry = ReferenceEquals(oldCurrent, _gameEntry);
        var wasNavEntry = oldCurrent is not null && NavItems.Contains(oldCurrent);

        BuildNavItems();

        // 版本设置 / 下载任务 / 被隐藏入口临时打开等合成页面不在侧栏里：页面与视图保持原样。
        if (!wasGameEntry && !wasNavEntry)
        {
            // 被隐藏入口临时打开的页面（如从账户卡进入账户页）：入口重新显示时换回侧栏里的正式入口，恢复选中态。
            var revealed = oldSubKey.Length == 0
                ? NavItems.FirstOrDefault(item =>
                    string.Equals(item.Key, oldEntryKey, StringComparison.Ordinal) && item.Subs.Count == 0)
                : null;
            if (revealed is not null)
            {
                Current = revealed;
                foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, revealed);
                RebuildSubItems(revealed, null);
                OnPropertyChanged(nameof(HasSubNav));
            }
            else
            {
                foreach (var item in NavItems) item.IsSelected = false;
                OnPropertyChanged(nameof(HasSubNav));
            }
            RemapReturnTarget();
            return;
        }

        NavEntry? targetEntry;
        SubItem? targetSub;
        var hidden = false;

        if (wasGameEntry)
        {
            // 主页「游戏」入口：当前子页被 ShowHome* 隐藏时回退主页。
            targetSub = _gameEntry.Subs.FirstOrDefault(item =>
                string.Equals(item.Key, oldSubKey, StringComparison.Ordinal) && IsGamePageVisible(item.Key));
            targetEntry = targetSub is null ? null : _gameEntry;
            hidden = targetSub is null;
        }
        else
        {
            targetEntry = NavItems.FirstOrDefault(item => string.Equals(item.Key, oldEntryKey, StringComparison.Ordinal));
            if (targetEntry is null)
            {
                // 当前入口被 HideNav* 隐藏：回退主页。
                hidden = true;
                targetSub = null;
            }
            else if (targetEntry.Subs.Count == 0)
            {
                targetSub = null;
            }
            else
            {
                var visible = VisibleSubs(targetEntry);
                targetSub = oldSubKey.Length == 0
                    ? visible.FirstOrDefault()
                    : visible.FirstOrDefault(item => string.Equals(item.Key, oldSubKey, StringComparison.Ordinal));
                // 当前子页被 ShowHome* 隐藏（或已不存在）：回退主页。
                if (targetSub is null) hidden = true;
            }
        }

        if (hidden || targetEntry is null)
        {
            RemapReturnTarget();
            Navigate(NavItems.FirstOrDefault(item => item.Key == "home") ?? NavItems[0]);
            return;
        }

        // 当前页仍可见：只换用重建后的入口 / 子页对象，不触碰 CurrentView、视图缓存与 _currentPageKey。
        if (!ReferenceEquals(Current, targetEntry)) Current = targetEntry;
        if (!ReferenceEquals(CurrentSub, targetSub)) CurrentSub = targetSub;
        foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, targetEntry);
        RebuildSubItems(targetEntry, targetSub);
        OnPropertyChanged(nameof(HasSubNav));
        RemapReturnTarget();
    }

    /// <summary>
    /// 导航重建后把「版本设置」记录的返回目标换成新入口对象（旧对象已不在 NavItems 中）；
    /// 返回目标入口被隐藏时清掉记录，返回时由 ReturnFromInstanceSettings 回退到可见入口。
    /// </summary>
    private void RemapReturnTarget()
    {
        var returnTarget = _returnEntry;
        if (returnTarget is null || ReferenceEquals(returnTarget, _gameEntry)) return;
        var returnKey = returnTarget.Key;
        var replacement = NavItems.FirstOrDefault(item => string.Equals(item.Key, returnKey, StringComparison.Ordinal));
        if (replacement is null)
        {
            _returnEntry = null;
            _returnSub = null;
            return;
        }
        var subKey = _returnSub?.Key;
        _returnEntry = replacement;
        _returnSub = subKey is null
            ? null
            : VisibleSubs(replacement).FirstOrDefault(item => string.Equals(item.Key, subKey, StringComparison.Ordinal));
    }

    /// <summary>
    /// 刷新一个已缓存页面的数据。F5 与「切回已访问页面」共用同一份逻辑，
    /// 避免 F5 走 Navigate 时被「重复点击同一导航项直接返回」的守卫拦掉（表现为按 F5 无反应）。
    /// </summary>
    private void RefreshCachedView(object? view)
    {
        switch (view)
        {
            case InstancesView instances: instances.RefreshData(); break;
            case HomeView home: home.Refresh(); break;
            case ConfigView config: config.RefreshData(); break;
            case DownloadView download: download.RefreshData(); break;
            case ResourcesView resources: resources.RefreshData(); break;
            case ServersView servers: servers.RefreshData(); break;
            case InstanceSettingsView instanceSettings: instanceSettings.RefreshData(); break;
            case DownloadTasksView downloadTasks: downloadTasks.RefreshData(); break;
            case ToolsView tools: tools.RefreshData(); break;
        }
        RefreshActive();
    }

    /// <summary>F5：刷新当前页面（复用缓存视图，不重建，安装/启动进度与状态保留）。</summary>
    public void RefreshCurrentPage() => RefreshCachedView(_currentView);

    public void RefreshActive()
    {
        OnPropertyChanged(nameof(InstanceName));
        OnPropertyChanged(nameof(InstanceMeta));
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(AccountAvatar));
        OnPropertyChanged(nameof(HasAccountAvatar));
        OnPropertyChanged(nameof(AccountInitial));
        OnPropertyChanged(nameof(AccountType));
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(ShowAccountType));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
