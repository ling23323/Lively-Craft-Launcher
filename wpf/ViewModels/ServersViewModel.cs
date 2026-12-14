using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.ViewModels;

/// <summary>服务器行内的版本选项：Id 为 null 表示跟随启动器当前版本。</summary>
public sealed class ServerVersionOption
{
    public string? Id { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>服务器列表中的一行。</summary>
public sealed class ServerRow : PageVmBase
{
    public ServerRow(ServerEntry entry, IReadOnlyList<Instance>? instances = null, string? currentInstanceId = null)
    {
        Entry = entry;
        InstanceOptions = BuildOptions(instances);
        _selectedInstanceOption = InstanceOptions.FirstOrDefault(o => string.Equals(o.Id, entry.InstanceId, StringComparison.Ordinal))
                                  ?? InstanceOptions.FirstOrDefault(o => string.Equals(o.Id, currentInstanceId, StringComparison.Ordinal))
                                  ?? InstanceOptions.FirstOrDefault();
        // 记录已保存的版本绑定：视图的 SelectionChanged 在列表填充 / 选项刷新时也会触发，
        // 用它与当前值比较，只有用户真的改了才写盘。
        SyncedInstanceId = entry.InstanceId;
    }

    /// <summary>上一次已落盘的 InstanceId（用于过滤绑定初始化引起的 SelectionChanged）。</summary>
    public string? SyncedInstanceId { get; set; }

    public ServerEntry Entry { get; }

    public ImageSource? Icon => DecodeIcon(Entry.Favicon);

    private static ImageSource? DecodeIcon(string? data)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(data)) return null;
            var comma = data.IndexOf(',');
            var base64 = comma >= 0 ? data[(comma + 1)..] : data;
            var bytes = Convert.FromBase64String(base64);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<ServerVersionOption> InstanceOptions { get; }

    private static IReadOnlyList<ServerVersionOption> BuildOptions(IReadOnlyList<Instance>? instances)
    {
        var options = new List<ServerVersionOption>();
        if (instances is not null)
        {
            foreach (var instance in instances) options.Add(new ServerVersionOption { Id = instance.Id, Name = instance.Name });
        }
        return options;
    }

    private ServerVersionOption? _selectedInstanceOption;

    /// <summary>下拉框当前显示的版本选项；提交写盘由 <see cref="CommitOption"/> 完成。</summary>
    public ServerVersionOption? SelectedInstanceOption
    {
        get => _selectedInstanceOption;
        set
        {
            if (ReferenceEquals(_selectedInstanceOption, value)) return;
            _selectedInstanceOption = value;
            OnPropertyChanged();
        }
    }

    /// <summary>用户在选择框里选定版本后调用：写入 Entry.InstanceId（null 表示跟随启动器当前版本）。</summary>
    public void CommitOption(ServerVersionOption? option)
    {
        if (option is null) return;
        Entry.InstanceId = option?.Id;
        SelectedInstanceOption = option;
    }

    public string Name => string.IsNullOrWhiteSpace(Entry.Name) ? PageUi.AddressText(Entry) : Entry.Name;

    public string AddressText => PageUi.AddressText(Entry);

    public string Motd => string.IsNullOrWhiteSpace(Entry.Motd) ? "暂无服务器描述" : Entry.Motd!;

    public string Status => Entry.Status;

    public bool Online => Entry.Status == "online";

    public string StatusLabel => Entry.Status switch
    {
        "online" => "在线",
        "offline" => "离线",
        "checking" => "检测中",
        _ => "未检测",
    };

    public string VersionText => string.IsNullOrWhiteSpace(Entry.Version) ? "版本未知" : Entry.Version!;

    public string PlayersText => Entry.PlayersOnline is { } online && Entry.PlayersMax is { } max
        ? $"{online} / {max}"
        : "— / —";

    public string PingText => Entry.Ping is { } ping ? $"{ping} ms" : "未检测";

    // ---------- 列表卡片用的展示属性 ----------

    /// <summary>卡片左侧的头像字符（服务器名首字）。</summary>
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name[..1].ToUpperInvariant();

    public bool IsFavorite => Entry.Favorite;

    public string FavoriteGlyph => Entry.Favorite ? "★" : "☆";

    public string FavoriteLabel => Entry.Favorite ? "取消收藏" : "收藏";

    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>服务器 / 联机页。</summary>
public sealed class ServersViewModel : PageVmBase
{
    private readonly Store _store;
    private readonly string _sub;

    private bool _isRefreshing;
    private bool _isBusy;
    /// <summary>「添加账户」选择器打开期间为 true，防止弹窗时重复点击再开一个对话框。</summary>
    private string _newName = "";
    private string _newAddress = "";
    private string _addError = "";
    private string _statusText = "";
    private string _errorText = "";
    private double _progressPercent;
    private string _progressStage = "";
    private string _progressDetail = "";

    // ---------- 列表筛选 / 行内编辑（新增，原 Servers 列表保持不变） ----------
    private string _searchText = "";
    private bool _onlyFavorites;
    private bool _isEditing;
    private ServerRow? _editingRow;

    public ServersViewModel(Store store, string sub)
    {
        _store = store;
        _sub = string.IsNullOrWhiteSpace(sub) ? "servers" : sub;
        Reload();
    }

    public ObservableCollection<ServerRow> Servers { get; } = new();

    /// <summary>按搜索框 / 「仅看收藏」筛选后的服务器（与 Servers 共用同一批 ServerRow 对象）。</summary>
    public ObservableCollection<ServerRow> VisibleServers { get; } = new();

    public bool IsJoinPage => _sub == "join";

    public bool IsServerPage => !IsJoinPage;

    public string Title => "服务器列表";

    public string Subtitle => IsJoinPage
        ? "没有公网 IP 也能和朋友一起玩：选择一种联机方式。"
        : "收藏服务器，一键 Ping 检测状态，直接进入游戏。";

    public string JoinTargetText
    {
        get
        {
            var instance = _store.ActiveInstance;
            return instance is null ? "还没有版本，请先创建版本" : $"将使用当前版本「{instance.Name}」启动";
        }
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set { if (Set(ref _isRefreshing, value)) Notify(nameof(CanRefresh)); }
    }

    public bool CanRefresh => !IsRefreshing;

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (Set(ref _isBusy, value)) Notify(nameof(ShowProgress)); }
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

    public string NewName
    {
        get => _newName;
        set { if (Set(ref _newName, value)) AddError = ""; }
    }

    public string NewAddress
    {
        get => _newAddress;
        set { if (Set(ref _newAddress, value)) AddError = ""; }
    }

    public string AddError
    {
        get => _addError;
        private set { if (Set(ref _addError, value)) Notify(nameof(HasAddError)); }
    }

    public bool HasAddError => !string.IsNullOrWhiteSpace(AddError);

    public bool ShowEmpty => Servers.Count == 0;

    // ---------- 搜索 / 仅看收藏 / 行内编辑（视觉改版新增，均不影响原有 Servers 列表） ----------

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value ?? "")) return;
            ApplyFilter();
        }
    }

    public bool OnlyFavorites
    {
        get => _onlyFavorites;
        set
        {
            if (!Set(ref _onlyFavorites, value)) return;
            ApplyFilter();
        }
    }

    public bool HasFilters => !string.IsNullOrWhiteSpace(SearchText) || OnlyFavorites;

    /// <summary>有服务器但都被筛选掉了（列表空态与「无结果」是两种不同状态）。</summary>
    public bool ShowNoResults => Servers.Count > 0 && VisibleServers.Count == 0;

    public bool ShowList => VisibleServers.Count > 0;

    public string CountText => Servers.Count == 0
        ? "共 0 个服务器"
        : VisibleServers.Count == Servers.Count
            ? $"共 {Servers.Count} 个服务器"
            : $"显示 {VisibleServers.Count} / {Servers.Count} 个服务器";

    public bool IsEditing => _isEditing;

    public string FormTitle => IsEditing ? "编辑服务器" : "添加服务器";

    public string FormSubtitle => IsEditing
        ? "修改名称或地址后点「保存修改」，会重新检测状态。"
        : "支持 host 或 host:port，默认端口 25565。";

    /// <summary>把搜索文本 / 收藏筛选应用到 VisibleServers（Servers 保持完整）。</summary>
    private void ApplyFilter()
    {
        var query = (SearchText ?? "").Trim();
        VisibleServers.Clear();
        foreach (var row in Servers)
        {
            if (OnlyFavorites && !row.Entry.Favorite) continue;
            if (query.Length > 0
                && !row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.AddressText.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !(row.Entry.Motd ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            VisibleServers.Add(row);
        }
        Notify(nameof(ShowEmpty), nameof(ShowNoResults), nameof(ShowList), nameof(CountText), nameof(HasFilters));
    }

    public void ClearFilters()
    {
        SearchText = "";
        OnlyFavorites = false;
    }

    /// <summary>收藏 / 取消收藏（Favorite 是 ServerEntry 已有字段）。</summary>
    public void ToggleFavorite(ServerRow row)
    {
        row.Entry.Favorite = !row.Entry.Favorite;
        _store.Save();
        row.Refresh();
        ApplyFilter();
        StatusText = row.Entry.Favorite ? $"已收藏「{row.Name}」。" : $"已取消收藏「{row.Name}」。";
    }

    /// <summary>把某一行载入右侧表单进入编辑模式（原「添加」流程不变）。</summary>
    public void BeginEdit(ServerRow row)
    {
        _editingRow = row;
        NewName = row.Entry.Name;
        NewAddress = row.AddressText;
        AddError = "";
        SetEditing(true);
    }

    public void CancelEdit()
    {
        _editingRow = null;
        NewName = "";
        NewAddress = "";
        AddError = "";
        SetEditing(false);
    }

    /// <summary>保存编辑：校验规则与 Add() 一致，改完后重新 ping 该服务器。</summary>
    public void SaveEdit()
    {
        if (!IsEditing || _editingRow is null) return;
        var address = (NewAddress ?? "").Trim();
        if (address.Length == 0)
        {
            AddError = "请填写服务器地址，例如 play.example.com:25565。";
            return;
        }
        if (address.Contains(' '))
        {
            AddError = "地址不能包含空格。";
            return;
        }
        var (host, port) = PageUi.ParseAddress(address, 25565);
        if (host.Length == 0)
        {
            AddError = "地址格式不正确，请使用 host 或 host:port。";
            return;
        }
        if (port is < 1 or > 65535)
        {
            AddError = "端口必须是 1–65535 之间的数字。";
            return;
        }
        if (address.Contains(':') && !address.Contains(host + ":"))
        {
            AddError = "端口格式不正确，请使用 host:port（例如 play.example.com:25565）。";
            return;
        }
        var entry = _editingRow.Entry;
        if (_store.Servers.Any(other =>
            {
                if (ReferenceEquals(other, entry)) return false;
                var (otherHost, otherPort) = PageUi.ParseAddress(other.Address, other.Port <= 0 ? 25565 : other.Port);
                return string.Equals(otherHost, host, StringComparison.OrdinalIgnoreCase) && otherPort == port;
            }))
        {
            AddError = "这个服务器已经在列表里了。";
            return;
        }

        var name = (NewName ?? "").Trim();
        entry.Name = name;
        entry.Address = host;
        entry.Port = port;
        _store.Save();
        var display = string.IsNullOrWhiteSpace(name) ? host : name;
        CancelEdit();
        Reload();
        StatusText = $"已更新「{display}」，正在重新检测状态。";
        RefreshAddedAsync(Servers.FirstOrDefault(r => ReferenceEquals(r.Entry, entry)));
    }

    private void SetEditing(bool value)
    {
        if (_isEditing == value) return;
        _isEditing = value;
        Notify(nameof(IsEditing), nameof(FormTitle), nameof(FormSubtitle));
    }

    public void Reload()
    {
        Servers.Clear();
        foreach (var server in _store.Servers.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            Servers.Add(new ServerRow(
                server,
                _store.Instances.Where(i => i is not null).ToList(),
                _store.ActiveInstance?.Id));
        }
        ApplyFilter();
        Notify(nameof(JoinTargetText));
    }

    // ---------- 刷新 ----------
    public async Task RefreshAllAsync()
    {
        if (IsRefreshing) return;
        if (Servers.Count == 0)
        {
            StatusText = "还没有服务器，先添加一个。";
            return;
        }

        IsRefreshing = true;
        StatusText = "";
        ErrorText = "";
        try
        {
            await Task.WhenAll(Servers.Select(RefreshRowAsync).ToList());
            _store.Save();
            // MOTD / 状态变化后重新套用筛选（搜索会匹配 MOTD）。
            ApplyFilter();
            var online = Servers.Count(r => r.Online);
            StatusText = $"已刷新 {Servers.Count} 个服务器，{online} 个在线。";
        }
        catch (Exception ex)
        {
            ErrorText = "刷新失败：" + ex.Message;
            AppServices.Log(ErrorText);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private async Task RefreshRowAsync(ServerRow row)
    {
        var (host, port) = PageUi.ParseAddress(row.Entry.Address, row.Entry.Port <= 0 ? 25565 : row.Entry.Port);
        if (host.Length == 0)
        {
            row.Entry.Status = "offline";
            row.Entry.Ping = null;
            row.Refresh();
            return;
        }

        row.Entry.Status = "checking";
        row.Refresh();
        var result = await AppServices.Ping.PingAsync(host, port, 4000);
        if (result.Online)
        {
            row.Entry.Status = "online";
            row.Entry.Motd = result.Motd ?? row.Entry.Motd;
            row.Entry.Version = result.Version ?? row.Entry.Version;
            row.Entry.Favicon = result.Favicon ?? row.Entry.Favicon;
            row.Refresh();
            row.Entry.PlayersOnline = result.PlayersOnline;
            row.Entry.PlayersMax = result.PlayersMax;
            row.Entry.Ping = result.Ping;
            row.Entry.Port = port;
        }
        else
        {
            row.Entry.Status = "offline";
            row.Entry.Ping = null;
        }
        row.Refresh();
    }

    // ---------- 添加 / 删除 ----------
    public void Add()
    {
        _store.Data.Servers ??= new();
        var address = (NewAddress ?? "").Trim();
        if (address.Length == 0)
        {
            AddError = "请填写服务器地址，例如 play.example.com:25565。";
            return;
        }
        if (address.Contains(' '))
        {
            AddError = "地址不能包含空格。";
            return;
        }

        var (host, port) = PageUi.ParseAddress(address, 25565);
        if (host.Length == 0)
        {
            AddError = "地址格式不正确，请使用 host 或 host:port。";
            return;
        }
        if (port is < 1 or > 65535)
        {
            AddError = "端口必须是 1–65535 之间的数字。";
            return;
        }
        if (address.Contains(':') && !address.Contains(host + ":"))
        {
            AddError = "端口格式不正确，请使用 host:port（例如 play.example.com:25565）。";
            return;
        }
        // 按解析后的 (主机, 端口) 比较：旧实现直接比文本，play.example.com:25565 与 play.example.com 会被当成两个服务器
        if (_store.Servers.Any(s =>
            {
                var (otherHost, otherPort) = PageUi.ParseAddress(s.Address, s.Port <= 0 ? 25565 : s.Port);
                return string.Equals(otherHost, host, StringComparison.OrdinalIgnoreCase) && otherPort == port;
            }))
        {
            AddError = "这个服务器已经在列表里了。";
            return;
        }

        var name = (NewName ?? "").Trim();
        if (name.Length == 0) name = host;

        var server = new ServerEntry
        {
            Name = name,
            Address = host,
            Port = port,
            Status = "unknown",
            // 添加时不再选版本：先用启动器当前版本，之后可在服务器行内切换。
            InstanceId = _store.ActiveInstance?.Id,
            AddedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        };
        try
        {
            _store.Servers.Add(server);
            _store.Save();

            NewName = "";
            NewAddress = "";
            AddError = "";
            StatusText = $"已添加「{name}」。";
            Reload();
            RefreshAddedAsync(Servers.FirstOrDefault(r => r.Entry == server));
        }
        catch (Exception ex)
        {
            AppServices.Log("添加服务器失败：" + ex.ToString());
            AddError = "添加服务器失败：" + ex.Message;
        }
    }

    /// <summary>添加后刷新状态：异步 ping 失败不再变成未观察异常。</summary>
    private async void RefreshAddedAsync(ServerRow? row)
    {
        if (row is null) return;
        try
        {
            await RefreshRowAsync(row);
            _store.Save();
        }
        catch (Exception ex)
        {
            AppServices.Log("刷新新添加的服务器失败：" + ex.Message);
        }
    }

    public void SaveServerVersion(ServerRow row)
    {
        // 没变化就不写盘：否则打开服务器页时，每行 Selector 初始化都会触发一次整份配置保存，
        // 并凭空弹出「已设置…」的状态文案。
        if (string.Equals(row.SyncedInstanceId, row.Entry.InstanceId, StringComparison.Ordinal)) return;
        row.SyncedInstanceId = row.Entry.InstanceId;
        _store.Save();
        StatusText = string.IsNullOrWhiteSpace(row.Entry.InstanceId)
            ? "已改为使用启动器当前版本。"
            : $"已设置「{row.Name}」使用的启动版本。";
    }

        public void Delete(ServerRow row)
    {
        if (!Views.MessageDialog.Confirm(null, "删除服务器", $"确定删除服务器「{row.Name}」吗？", "删除", "取消")) return;
        _store.Servers.Remove(row.Entry);
        _store.Save();
        StatusText = $"已删除「{row.Name}」。";
        Reload();
    }

    // ---------- servers.dat 导入 / 导出 ----------

    /// <summary>当前游戏目录下的 servers.dat（游戏「多人游戏」列表保存位置）。</summary>
    public string DefaultServersDatPath => Path.Combine(Paths.GameDir(_store.Settings.GameDir), "servers.dat");

    /// <summary>从 servers.dat 合并服务器（按地址去重），返回新增数量。</summary>
    public int ImportServersDat(string path)
    {
        try
        {
            var records = ServerDatIO.Read(path);
            if (records.Count == 0)
            {
                ErrorText = "servers.dat 里没有找到服务器记录。";
                return 0;
            }

            var added = 0;
            foreach (var record in records)
            {
                var (host, port) = PageUi.ParseAddress(record.Ip, 25565);
                if (string.IsNullOrWhiteSpace(host)) continue;
                var address = port == 25565 ? host : $"{host}:{port}";
                if (_store.Servers.Any(server =>
                        string.Equals(PageUi.AddressText(server), address, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                _store.Servers.Add(new ServerEntry
                {
                    Name = string.IsNullOrWhiteSpace(record.Name) ? host : record.Name,
                    Address = host,
                    Port = port,
                    Status = "unknown",
                    AddedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                });
                added++;
            }

            if (added > 0)
            {
                _store.Save();
                Reload();
            }
            ErrorText = "";
            StatusText = added == 0
                ? "servers.dat 里的服务器都已经在列表中了。"
                : $"已从 servers.dat 导入 {added} 个服务器。";
            return added;
        }
        catch (Exception ex)
        {
            ErrorText = "导入 servers.dat 失败：" + ex.Message;
            AppServices.Log(ErrorText);
            return 0;
        }
    }

    /// <summary>把当前服务器列表写成 servers.dat（可直接被游戏读取）。</summary>
    public bool ExportServersDat(string path)
    {
        try
        {
            var records = _store.Servers.Select(server =>
            {
                var (host, port) = PageUi.ParseAddress(server.Address, server.Port <= 0 ? 25565 : server.Port);
                return new ServerDatIO.ServerRecord
                {
                    Name = string.IsNullOrWhiteSpace(server.Name) ? host : server.Name,
                    Ip = port == 25565 ? host : $"{host}:{port}",
                };
            }).ToList();
            ServerDatIO.Write(path, records);
            ErrorText = "";
            StatusText = $"已导出 {records.Count} 个服务器到 {Path.GetFileName(path)}。";
            return true;
        }
        catch (Exception ex)
        {
            ErrorText = "导出 servers.dat 失败：" + ex.Message;
            AppServices.Log(ErrorText);
            return false;
        }
    }

    // ---------- 进入 ----------
    public async Task JoinAsync(ServerRow row)
    {
        if (IsBusy) return;
        var instance = _store.Instances.FirstOrDefault(i => i.Id == row.Entry.InstanceId) ?? _store.ActiveInstance;
        if (instance is null)
        {
            ErrorText = "还没有游戏版本，请先在版本页创建并安装一个版本。";
            return;
        }
        var account = _store.ActiveAccount;
        if (account is null)
        {
            // 没有账户时不弹模态（避免页面切换/模态重入导致闪退），直接引导到账户页。
            ErrorText = "还没有登录账户，请先在「账户」页添加账户后再进入服务器。";
            (System.Windows.Application.Current?.MainWindow as MainWindow)?.NavigateTo("accounts");
            return;
        }

        ErrorText = "";
        StatusText = "";
        IsBusy = true;
        ProgressPercent = 0;
        ProgressStage = "准备联机";
        ProgressDetail = row.AddressText;

        var progress = new Progress<LaunchProgress>(p =>
        {
            ProgressPercent = Math.Max(ProgressPercent, p.Percent);
            ProgressStage = string.IsNullOrWhiteSpace(p.Stage) ? "启动中" : p.Stage;
            ProgressDetail = p.Detail ?? "";
        });

        try
        {
            var result = await AppServices.Launcher.LaunchAsync(instance, account, row.AddressText, progress);
            if (result.Ok)
            {
                instance.LastPlayed = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                _store.Data.ActiveInstanceId = instance.Id;
                // 启动次数 / 最近启动由 LauncherService 统一累加，这里不再重复加（旧实现每次 +2）
                _store.Save();
                ProgressPercent = 100;
                ProgressStage = "已启动";
                StatusText = $"正在用「{instance.Name}」连接 {row.AddressText}。";
                if (result.ShouldCloseLauncher) System.Windows.Application.Current.Shutdown();
            }
            else if (result.NeedsJava)
            {
                ErrorText = $"该版本需要 Java {result.RequiredJava}，当前检测到 Java {result.FoundJava}。";
                // Java 不满足要求改用主窗口内的模态卡片；等待用户选择后再决定是否跳到设置页。
                if (await Views.JavaMissingView.AskAsync(result.RequiredJava, result.FoundJava, instance.Name))
                {
                    (System.Windows.Application.Current?.MainWindow as MainWindow)?.NavigateTo("settings");
                }
            }
            else if (result.NeedsLogin)
            {
                ErrorText = result.Error ?? "登录已过期，请在账户页重新登录。";
            }
            else
            {
                ErrorText = result.Error ?? "启动失败。";
                // 顶部仍保留一行状态文本；同时弹出可操作的启动失败报告（Java / 登录问题保持原有分支）。
                Views.LaunchErrorView.Show(
                    AppServices.Crash.AnalyzeLaunchFailure(instance, result, AppServices.Launcher.RecentLogLines));
            }
        }
        catch (Exception ex)
        {
            ErrorText = "启动失败：" + ex.Message;
            AppServices.Log(ErrorText);
            var failure = new LaunchResult { Ok = false, Error = "启动失败：" + ex.Message };
            Views.LaunchErrorView.Show(
                AppServices.Crash.AnalyzeLaunchFailure(instance, failure, AppServices.Launcher.RecentLogLines));
        }
        finally
        {
            IsBusy = false;
        }
    }
}
