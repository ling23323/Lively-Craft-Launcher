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

    /// <summary>主页入口打开的「游戏」页面组：不在侧栏导航里，但保留侧栏子菜单。</summary>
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
            new SubItem { Key = "multi", Label = "多开" },
            new SubItem { Key = "screenshots", Label = "游戏截图" },
        },
    };

    public ObservableCollection<NavEntry> NavItems { get; } = new();
    public ObservableCollection<SubItem> SubItems { get; } = new();

    public ShellViewModel(Store store)
    {
        _store = store;
        AccountSkins.Updated += OnAccountSkinsUpdated;
        var settings = store.Settings;
        NavItems.Add(new NavEntry
        {
            Key = "home", Label = "主页", Glyph = "\uE80F",
        });
        if (!settings.HideNavInstances)
        {
            NavItems.Add(new NavEntry
            {
                Key = "instances", Label = "游戏", Glyph = "\uE7FC",
                Subs =
                {
                    new SubItem { Key = "all", Label = "全部版本" },
                    new SubItem { Key = "saves", Label = "单人存档", PageOverride = "games" },
                    new SubItem { Key = "servers", Label = "服务器列表", PageOverride = "games" },
                    new SubItem { Key = "multi", Label = "多开", PageOverride = "games" },
                    new SubItem { Key = "screenshots", Label = "游戏截图", PageOverride = "games" },
                },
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

        Navigate(NavItems.FirstOrDefault(entry => entry.Key == "home") ?? NavItems.First());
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

    /// <summary>从主页打开游戏相关页面（单人存档 / 服务器列表 / 联机 / 多开）。</summary>
    public void OpenGamePage(string sub)
    {
        var target = _gameEntry.Subs.FirstOrDefault(item => item.Key == sub) ?? _gameEntry.Subs[0];
        Navigate(_gameEntry, target);
    }

    /// <summary>打开独立的「下载任务」页面（不在侧栏导航里；LCL_START_PAGE=download-tasks 打开）。</summary>
    public void OpenDownloadTasks() => Navigate(_downloadTasksEntry);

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
        if (entry is not null) Navigate(entry);
    }

    /// <summary>该游戏页面是否在设置里被隐藏（主页入口与侧栏子菜单都据此过滤）。</summary>
    public bool IsGamePageVisible(string sub) => sub switch
    {
        "saves" => _store.Settings.ShowHomeSaves,
        "servers" => _store.Settings.ShowHomeServers,
        "join" => _store.Settings.ShowHomeJoin,
        _ => true,
    };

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

    public void Navigate(NavEntry entry, SubItem? sub = null)
    {
        var visibleSubs = entry.Subs.Where(item => !ReferenceEquals(entry, _gameEntry) || IsGamePageVisible(item.Key)).ToList();
        // 游戏组的页面全部被隐藏时回到主页，避免进入空白分组。
        if (ReferenceEquals(entry, _gameEntry) && visibleSubs.Count == 0)
        {
            entry = NavItems[0];
            sub = null;
            visibleSubs = entry.Subs.ToList();
        }

        var target = sub is not null && visibleSubs.Contains(sub) ? sub : visibleSubs.FirstOrDefault();
        var pageKey = target?.PageOverride ?? entry.Key;
        var pageIdentity = pageKey + "|" + (target?.Key ?? "");
        // 重复点击同一个导航项不做任何事：避免安装/启动中误点导致页面重建、进度消失或重复操作。
        if (string.Equals(pageIdentity, _currentPageKey, StringComparison.Ordinal)) return;

        Current = entry;
        foreach (var item in NavItems) item.IsSelected = ReferenceEquals(item, entry);
        SubItems.Clear();
        // 隐藏的子页（账户 / 联机 / 游戏日志 / 清理）不进入侧栏子菜单，但仍可被选为导航目标。
        foreach (var item in visibleSubs.Where(item => !item.HiddenInNav)) SubItems.Add(item);
        foreach (var item in visibleSubs) item.IsSelected = ReferenceEquals(item, target);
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
