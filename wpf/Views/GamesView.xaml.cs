using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class GamesView : UserControl
{
    private readonly Store _store;
    /// <summary>当前子页：只保留 saves / join / servers；其它值（如旧的 multi / screenshots）在构造函数里回退到 saves。</summary>
    private readonly string _sub;
    private readonly ObservableCollection<SaveItem> _saves = new();
    /// <summary>存档列表的默认视图：挂一条「所属版本」分组描述，界面按版本分组显示（组标题见 GroupStyle.HeaderTemplate）。</summary>
    private readonly ICollectionView _savesView;
    private readonly ObservableCollection<BackupItem> _backups = new();
    private Action<string>? _tunnelHandler;
    private CancellationTokenSource? _terracottaWatchCts;
    /// <summary>最近一次在界面显示、且已经由陶瓦确认（host-ok / guest-*）的房间码；用于避免重复覆盖，以及判断界面上的房间码是否仍来自陶瓦。</summary>
    private string? _lastTerracottaRoom;
    /// <summary>最近一次读到的陶瓦状态名（waiting / host-ok / guest-ok 等）；用于判断复制邀请时房间是否已经开好。</summary>
    private string? _lastTerracottaState;
    /// <summary>陶瓦模式下「生成房间码」生成、但陶瓦尚未完成开房（host-ok）的目标码；开好前不显示也不允许复制，陶瓦就绪（waiting）时自动用它开房。</summary>
    private string? _pendingTerracottaRoom;
    /// <summary>当前「加入地址」是否由启动器自动填入；清理房间 / 自动地址失效时只恢复自动填入的值，不覆盖用户手动输入。</summary>
    private string? _autoJoinAddress;
    /// <summary>是否已把待开房目标码提交给陶瓦（/state/scanning 成功）；用于区分「等待陶瓦就绪」与「开房请求已提交」。</summary>
    private bool _terracottaHostSubmitted;
    /// <summary>最近一次成功提交开房请求的 UTC 时间；陶瓦仍停在 waiting 时用于延迟重试，避免每轮轮询都重复请求。</summary>
    private DateTime _terracottaHostSubmittedAt;
    /// <summary>生成 / 关闭 / 自动开房请求进行中；期间轮询暂不回写界面，避免旧状态冲掉刚生成的房间码。</summary>
    private bool _terracottaRoomOpInFlight;
    /// <summary>「复制邀请 / 复制房间信息」等待真实房间码或复制进行中；用于阻止重复点击并发复制。</summary>
    private bool _roomCopyInFlight;
    /// <summary>复制邀请 / 房间信息时等待陶瓦完成开房（host-ok）并显示房间码的最长时间。</summary>
    private static readonly TimeSpan TerracottaRoomReadyTimeout = TimeSpan.FromSeconds(12);
    private bool _launching;
    /// <summary>当前存档大小统计任务；重新扫描 / 离开页面时取消旧任务。</summary>
    private CancellationTokenSource? _saveSizesCts;
    /// <summary>扫描存档目录时的首个错误（单个目录失败不影响其它版本）。</summary>
    private string? _savesScanError;
    /// <summary>当前存档扫描统计：有效存档总数 / 其中已隐藏数 / 通过「显示已隐藏」过滤后的数量（「仅看收藏」之前）。</summary>
    private int _savesTotal;
    private int _savesHidden;
    private int _savesAvailable;
    /// <summary>当前搜索词：按存档名 / 所属版本 / 路径过滤；重新扫描、切回页面时保留。</summary>
    private string _saveSearchQuery = "";
    /// <summary>重命名允许的最大存档名长度（太长容易触到路径长度上限，也不便阅读）。</summary>
    internal const int MaxSaveNameLength = 80;
    /// <summary>没有房间码时显示的占位符（与 XAML 初始文本保持一致）。</summary>
    private const string RoomCodePlaceholder = "——————";
    /// <summary>「加入朋友的房间」输入框的默认值；自动填入的陶瓦地址失效后恢复到这里。</summary>
    private const string DefaultJoinAddress = "127.0.0.1:25565";
    /// <summary>是否已经显示过一次，用于区分首次加载（构造函数已扫描）与缓存页面再次显示。</summary>
    private bool _shownOnce;

    public GamesView(Store store, string sub)
    {
        InitializeComponent();
        _store = store;
        // 游戏页只保留 单人存档 / 联机 / 服务器列表；旧的 multi / screenshots 等子页 key 一律回退到存档页。
        _sub = sub is "join" or "servers" ? sub : "saves";
        LoadTunnelSettings();

        SavesSection.Visibility = _sub == "saves" ? Visibility.Visible : Visibility.Collapsed;
        JoinSection.Visibility = _sub == "join" ? Visibility.Visible : Visibility.Collapsed;
        ServerHost.Visibility = _sub == "servers" ? Visibility.Visible : Visibility.Collapsed;
        // 服务器列表复用 ServersView，它自带页头与操作按钮；隐藏本页标题，避免出现两个「服务器列表」。
        if (_sub == "servers") HeaderPanel.Visibility = Visibility.Collapsed;

        TitleText.Text = _sub switch
        {
            "join" => "联机",
            "servers" => "服务器列表",
            _ => "单人存档",
        };
        SubText.Text = _sub switch
        {
            "join" => "创建房间、局域网直连，或用陶瓦房间码和 PCL2 / HMCL 的朋友联机。",
            "servers" => "服务器列表与一键进入。",
            _ => "所有版本的存档都在这里；点「进入」会用存档所属版本启动，模组与皮肤补丁按该版本加载。",
        };

        if (_sub == "join")
        {
            // 检测本机是否已下载陶瓦模块：已安装且程序路径为空时填入路径，并按是否就绪刷新下载按钮文案；
            // 这里只做「有没有模块」的检测，不会改动用户已选的联机方式。
            var terracottaExe = TerracottaService.FindInstalledExe();
            if (string.IsNullOrWhiteSpace(TunnelExe.Text) && terracottaExe is not null)
            {
                TunnelExe.Text = terracottaExe; // 触发 TextChanged → 保存配置并刷新组件状态
            }
            UpdateTerracottaModuleUi();
            if (string.IsNullOrWhiteSpace(TunnelExe.Text))
            {
                TunnelStatus.Text = "首次跨网络联机需先点「下载陶瓦模块」，启动器会自动下载并配置。";
            }
            else if (!AppServices.Tunnel.IsRunning && terracottaExe is not null
                     && (SelectedTunnelKey() == "terracotta"
                         || string.Equals(TunnelExe.Text.Trim(), terracottaExe, StringComparison.OrdinalIgnoreCase)))
            {
                // 已就绪且隧道没在跑时给一句明确提示；隧道运行中保留日志状态，不覆盖。
                TunnelStatus.Text = "陶瓦模块已就绪：" + terracottaExe;
            }
        }
        if (_sub == "join")
        {
            // 隧道日志同样随页面显示 / 隐藏订阅，避免重复点「启动隧道」时叠加 handler。
              _tunnelHandler = line => Dispatcher.BeginInvoke(new Action(() => ShowTunnelLine(line)));
              Loaded += (_, _) => AppServices.Tunnel.LogReceived += _tunnelHandler;
              Unloaded += (_, _) => AppServices.Tunnel.LogReceived -= _tunnelHandler;
              // 监听本机陶瓦 HTTP API：陶瓦建房 / 加入后自动把房间码填进「开房 / 加入」。
              Loaded += (_, _) => StartTerracottaWatch();
              Unloaded += (_, _) => StopTerracottaWatch();

            // 默认进入「房间」子页；页面被 Shell 缓存后再次显示时同步一次组件 / 日志状态。
            SelectJoinPanel("room");
            // 开发辅助：LCL_JOIN_PANEL=diag|help 直接打开对应联机子页
            var startPanel = Environment.GetEnvironmentVariable("LCL_JOIN_PANEL");
            if (!string.IsNullOrWhiteSpace(startPanel))
            {
                Loaded += (_, _) => SelectJoinPanel(startPanel!);
            }
            UpdateTunnelComponentUi();
            RenderTunnelLog();
            Loaded += (_, _) =>
            {
                UpdateTerracottaModuleUi();
                UpdateTunnelComponentUi();
                RenderTunnelLog();
                if (JoinDiagPanel.Visibility == Visibility.Visible) RefreshDiagnostics();
            };
        }

        if (_sub == "servers")
        {
            ServerHost.Content = new ServersView(store, "servers", embedded: true);
        }

        // 存档按「所属版本」分组：视图只建一次，重新扫描（_saves 清空重填）后会自动重新分组
        _savesView = CollectionViewSource.GetDefaultView(_saves);
        _savesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SaveItem.Group)));
        // 搜索过滤挂在视图上：与「显示已隐藏」「仅看收藏」叠加；CollectionView 只为命中项生成分组，
        // 过滤后为空的版本分组不会显示空标题。
        _savesView.Filter = item => item is SaveItem save && MatchesSaveQuery(save, _saveSearchQuery);
        SavesList.ItemsSource = _savesView;
        BackupsList.ItemsSource = _backups;
        LoadSaves();
        if (_sub == "saves")
        {
            SavesStatus.Text = "备份会保存到存档所属版本的 backups/saves 下；导入支持根目录含 level.dat 的 .zip 存档。";
        }
        // 离开页面时取消仍在后台统计的存档大小任务
        Unloaded += (_, _) => _saveSizesCts?.Cancel();
        // 页面被 Shell 缓存复用：首次由构造函数扫描，之后每次重新显示时刷新，保证新版本 / 新存档能出现
        Loaded += (_, _) =>
        {
            if (!_shownOnce)
            {
                _shownOnce = true;
                return;
            }
            LoadSaves();
        };
    }

    /* ---------------- 存档 ---------------- */

    private string InstanceDir() => PageUi.InstanceDir(_store, _store.ActiveInstance);

    private void ToggleSaveFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem item }) return;
        var paths = _store.Data.FavoriteSavePaths ??= new();
        item.IsFavorite = !item.IsFavorite;
        if (item.IsFavorite)
        {
            if (!paths.Contains(item.Path)) paths.Add(item.Path);
        }
        else
        {
            paths.Remove(item.Path);
        }
        _store.Save();
        // 「仅看收藏」下取消收藏后该行应立即消失，并让汇总 / 空态同步（否则空态要等下次扫描才正确）。
        if (OnlyFavoriteSavesBox?.IsChecked == true) LoadSaves();
    }

    /// <summary>
    /// 扫描所有版本（以及游戏根目录）的 saves 文件夹：有效存档 = 含 level.dat 的目录，
    /// 同一完整路径只显示一次（同一存档目录同时属于多个版本时只出现在第一个分组里）；
    /// 每个存档带所属版本的分组键，界面按「版本」分组显示；勾选「显示已隐藏」时才会加入被隐藏的存档。
    /// </summary>
    private void LoadSaves()
    {
        _saves.Clear();
        _savesScanError = null;
        var showHidden = ShowHiddenSavesBox.IsChecked == true;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootDir = PageUi.GameRoot(_store);
        var total = 0;
        var hidden = 0;
        var available = 0;

        // 未开启版本隔离的版本会把存档写进游戏根目录，先扫这里（单独一个「游戏根目录」分组）
        ScanSavesDir(Path.Combine(rootDir, "saves"), new SaveGroup("", "游戏根目录"), null, showHidden, seen, ref total, ref hidden, ref available);

        // 当前版本排在最前：多个版本都有同名存档（例如「新的世界」）时，优先显示你正在玩的版本，避免点错世界。
        var activeId = _store.ActiveInstance?.Id ?? "";
        var orderedInstances = _store.Instances
            .OrderByDescending(instance => string.Equals(instance.Id, activeId, StringComparison.Ordinal))
            .ToList();
        foreach (var instance in orderedInstances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            if (SameDirectory(instanceDir, rootDir)) continue;
            var label = PageUi.InstanceDisplayName(instance);
            var isActive = string.Equals(instance.Id, activeId, StringComparison.Ordinal);
            // 每个版本（saves 目录）一个分组键，分组标题就是版本名
            ScanSavesDir(Path.Combine(instanceDir, "saves"), new SaveGroup(instance.Id, label, isActive), instance, showHidden, seen, ref total, ref hidden, ref available);
        }

        _savesTotal = total;
        _savesHidden = hidden;
        _savesAvailable = available;
        // 空态改由 SavesEmptyState 卡片承担；SavesEmpty 只作为启动进度 / 错误的状态行（见 SetStatus）。
        SavesEmpty.Text = "";
        SavesEmpty.Visibility = Visibility.Collapsed;
        UpdateSavesViewState();
        _ = UpdateSaveSizesAsync();
        // 进入存档页时同步备份列表（此前只在点「备份」后才刷新，已备份过的存档看不到）
        if (_sub == "saves") LoadBackups();
    }

    /// <summary>扫描单个 saves 目录并把存档加入列表；读不了时记录错误后继续扫描其它版本。</summary>
    private void ScanSavesDir(string savesDir, SaveGroup group, Instance? instance, bool showHidden,
        HashSet<string> seen, ref int total, ref int hidden, ref int available)
    {
        try
        {
            if (!Directory.Exists(savesDir)) return;
            foreach (var worldDir in Directory.EnumerateDirectories(savesDir))
            {
                var levelFile = Path.Combine(worldDir, "level.dat");
                if (!File.Exists(levelFile)) continue;
                var fullPath = SafeFullPath(worldDir);
                if (!seen.Add(fullPath)) continue;
                total++;

                var isHidden = _store.IsSaveHidden(fullPath);
                if (isHidden) hidden++;
                if (isHidden && !showHidden) continue;
                available++;

                var name = Path.GetFileName(fullPath);
                var info = new FileInfo(levelFile);
                var isFavorite = (_store.Data.FavoriteSavePaths ??= new()).Contains(fullPath);
                if (OnlyFavoriteSavesBox?.IsChecked == true && !isFavorite) continue;
                _saves.Add(new SaveItem
                {
                    Name = name,
                    Path = fullPath,
                    Instance = instance,
                    Group = group,
                    InstanceName = group.Title,
                    IsHidden = isHidden,
                    IsFavorite = isFavorite,
                    Time = info.LastWriteTime,
                    TimeText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    Initial = name.Length > 0 ? name[..1].ToUpperInvariant() : "?",
                });
            }
        }
        catch (Exception ex)
        {
            _savesScanError ??= ex.Message;
            AppServices.Log($"读取存档目录失败：{savesDir}（{ex.Message}）");
        }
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

    private static bool SameDirectory(string a, string b)
        => string.Equals(SafeFullPath(a), SafeFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 搜索匹配：存档名 / 所属版本（分组标题）/ 完整路径任一包含关键词即命中，忽略大小写；
    /// 关键词为空（或只有空白）时匹配全部。
    /// </summary>
    internal static bool MatchesSaveQuery(string? name, string? instanceName, string? path, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var keyword = query.Trim();
        return (name?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
            || (instanceName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
            || (path?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static bool MatchesSaveQuery(SaveItem save, string? query)
        => MatchesSaveQuery(save.Name, save.InstanceName, save.Path, query);

    /// <summary>
    /// 按「扫描统计 + 当前搜索词 + 显示已隐藏 / 仅看收藏」统一刷新汇总、空态与列表可见性。
    /// 规则：
    /// · _saves 里是已通过「显示已隐藏 / 仅看收藏」的存档，搜索过滤在 _savesView 上再叠一层；
    /// · 底层没有可显示的存档 → 基础空态（还没有存档 / 存档都被隐藏了 / 没有收藏的存档）；
    /// · 底层有存档但搜索命中 0 个 → 搜索无匹配空态（「没有匹配的存档」+ 清除搜索）；
    /// · 列表在命中 0 个时隐藏，过滤后为空的版本分组不会出现空标题。
    /// </summary>
    private void UpdateSavesViewState()
    {
        var query = _saveSearchQuery;
        var hasQuery = query.Length > 0;
        var onlyFavorite = OnlyFavoriteSavesBox.IsChecked == true;
        var showHidden = ShowHiddenSavesBox.IsChecked == true;
        var matched = _saves.Count(save => MatchesSaveQuery(save, query));

        // 汇总：总数 / 隐藏数沿用旧格式；有搜索或「仅看收藏」时追加当前命中数。
        var summary = _savesScanError is not null
            ? "读取存档失败：" + _savesScanError
            : $"共 {_savesTotal} 个存档";
        if (_savesScanError is null)
        {
            if (_savesHidden > 0) summary += $"（{_savesHidden} 个已隐藏）";
            if (hasQuery || onlyFavorite) summary += $" · 匹配 {matched} 个";
        }
        SavesSummary.Text = summary;
        SavesSummary.ToolTip = summary;

        var baseEmpty = _saves.Count == 0;
        var noMatch = !baseEmpty && matched == 0;
        SavesEmptyState.Visibility = baseEmpty ? Visibility.Visible : Visibility.Collapsed;
        SavesNoMatchState.Visibility = noMatch ? Visibility.Visible : Visibility.Collapsed;
        SavesList.Visibility = matched > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (noMatch)
        {
            SavesNoMatchDesc.Text = $"没有存档名称、所属版本或路径包含「{query}」的存档；换个关键词，或清除搜索查看全部存档。";
            return;
        }
        if (!baseEmpty) return;

        // 基础空态按原因区分：无存档 / 全被隐藏 / 仅看收藏没有命中 / 其它筛选组合。
        string title;
        string desc;
        string? resetText = null;
        if (_savesTotal == 0)
        {
            title = "还没有存档";
            desc = "进入游戏创建世界后，这里会自动出现；也可以直接导入 .zip 存档，或打开存档文件夹确认路径。";
        }
        else if (_savesAvailable == 0 && _savesHidden > 0 && !showHidden)
        {
            title = "存档都被隐藏了";
            desc = "没有可显示的存档；勾选右上角「显示已隐藏」（或点下方按钮）查看被隐藏的存档。";
            resetText = "显示已隐藏";
        }
        else if (onlyFavorite && _savesAvailable > 0)
        {
            title = "没有收藏的存档";
            desc = "点存档行尾的 ☆ 收藏后，这里会显示；也可以关闭「仅看收藏」查看全部存档。";
            resetText = "取消仅看收藏";
        }
        else
        {
            title = "还没有可显示的存档";
            desc = "当前筛选条件下没有可显示的存档；调整右上角的筛选条件后再试。";
            resetText = "重置筛选";
        }
        SavesEmptyTitle.Text = title;
        SavesEmptyDesc.Text = desc;
        SavesEmptyResetButton.Content = resetText ?? "";
        SavesEmptyResetButton.Visibility = resetText is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>搜索框内容变化：更新过滤词并刷新列表 / 汇总 / 空态；搜索词在重新扫描后保留。</summary>
    private void SaveSearch_Changed(object sender, TextChangedEventArgs e)
    {
        var raw = SaveSearchBox.Text ?? "";
        _saveSearchQuery = raw.Trim();
        if (!IsLoaded || _savesView is null) return;
        SaveSearchPlaceholder.Visibility = raw.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSaveSearchButton.Visibility = raw.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _savesView.Refresh();
        UpdateSavesViewState();
    }

    /// <summary>搜索框里按 Esc 清空搜索词。</summary>
    private void SaveSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SaveSearchBox.Text.Length == 0) return;
        e.Handled = true;
        ClearSaveSearch();
    }

    private void ClearSaveSearch_Click(object sender, RoutedEventArgs e) => ClearSaveSearch();

    /// <summary>清空搜索词并回到搜索框；TextChanged 会重新过滤并恢复空态 / 汇总。</summary>
    private void ClearSaveSearch()
    {
        if (SaveSearchBox.Text.Length > 0)
        {
            SaveSearchBox.Text = "";
        }
        SaveSearchBox.Focus();
    }

    /// <summary>基础空态里的恢复按钮：按当前空态原因取消「仅看收藏」或勾选「显示已隐藏」。</summary>
    private void ResetSaveFilter_Click(object sender, RoutedEventArgs e)
    {
        if (OnlyFavoriteSavesBox.IsChecked == true && _savesAvailable > 0)
        {
            OnlyFavoriteSavesBox.IsChecked = false;
            return;
        }
        if (ShowHiddenSavesBox.IsChecked != true && _savesHidden > 0)
        {
            ShowHiddenSavesBox.IsChecked = true;
            return;
        }
        OnlyFavoriteSavesBox.IsChecked = false;
        ShowHiddenSavesBox.IsChecked = true;
    }

    /// <summary>
    /// 右键菜单打开时把菜单的 DataContext 对齐到当前存档行：DataTemplate 里的 ContextMenu
    /// 不一定能继承到最新行，沿用版本列表的做法显式修正，保证菜单项的 Tag / Header 绑定拿到当前存档。
    /// </summary>
    private void SavesList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement source) return;
        var row = source.DataContext as SaveItem;
        var node = e.OriginalSource as DependencyObject;
        while (node is Visual current)
        {
            if (current is FrameworkElement { ContextMenu: { } menu })
            {
                menu.DataContext = row;
                return;
            }
            node = VisualTreeHelper.GetParent(current);
        }
    }

    /// <summary>存档大小在后台统计，避免大世界扫描阻塞 UI；重新扫描或离开页面时取消旧任务。</summary>
    private async Task UpdateSaveSizesAsync()
    {
        if (_sub != "saves") return;
        _saveSizesCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveSizesCts = cts;
        var token = cts.Token;
        var snapshot = _saves.ToList();
        foreach (var save in snapshot)
        {
            if (token.IsCancellationRequested) return;
            var path = save.Path;
            try
            {
                var (size, count) = await Task.Run(() =>
                {
                    long total = 0;
                    var files = 0;
                    foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            total += new FileInfo(file).Length;
                            files++;
                        }
                        catch
                        {
                            /* 跳过被占用的文件 */
                        }
                    }
                    return (total, files);
                }, token);
                save.SizeText = $"{(size > 1024L * 1024 * 1024 ? $"{size / 1024.0 / 1024.0 / 1024.0:0.00} GB" : size > 1024 * 1024 ? $"{size / 1024.0 / 1024.0:0.0} MB" : $"{size / 1024.0:0} KB")} · {count} 个文件";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                save.SizeText = "大小未知";
            }
        }
    }

    private void ShowHiddenSaves_Changed(object sender, RoutedEventArgs e)
    {
        // 勾选状态变化后重新扫描；构造期间由 XAML 赋默认值时不触发
        if (!IsLoaded) return;
        LoadSaves();
    }

    private void ToggleHiddenSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        try
        {
            var hidden = _store.ToggleHiddenSave(save.Path);
            SavesStatus.Text = hidden
                ? $"已隐藏存档「{save.Name}」，勾选「显示已隐藏」可以重新显示。"
                : $"已取消隐藏存档「{save.Name}」。";
            LoadSaves();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "修改隐藏状态失败：" + ex.Message;
        }
    }

    private void OpenSaves_Click(object sender, RoutedEventArgs e)
    {
        var instance = _store.ActiveInstance;
        if (instance is null)
        {
            SavesStatus.Text = "请先在「版本」页选择一个版本。";
            return;
        }
        PageUi.OpenFolder(Path.Combine(PageUi.InstanceDir(_store, instance), "saves"));
    }

    private void OpenSaveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        try
        {
            PageUi.OpenFolder(save.Path);
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "打开目录失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 右键「数据包…」：打开应用内模态 WorldDatapacksView，管理这个存档的 datapacks
    /// （导入本地数据包 / 版本数据包池导入 / 检查更新）；存档目录不存在时提示并刷新列表。
    /// </summary>
    private void ManageWorldDatapacks_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        if (string.IsNullOrWhiteSpace(save.Path) || !Directory.Exists(save.Path))
        {
            SavesStatus.Text = "打开数据包管理失败：存档目录不存在，可能已被移动或删除。";
            MainWindow.ShowToast("存档目录不存在，无法管理数据包。", warning: true);
            LoadSaves();
            return;
        }

        var main = MainWindow.Current ?? Window.GetWindow(this) as MainWindow;
        if (main is null || !main.ShowModal(new WorldDatapacksView(_store, save), "世界数据包"))
        {
            SavesStatus.Text = "打开数据包管理失败：无法显示窗口。";
            MainWindow.ShowToast("无法打开数据包管理窗口。", warning: true);
        }
    }

    /* ---------------- 存档备份 / 导入 / 删除 ---------------- */

    private async void BackupSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        SavesStatus.Text = $"正在备份「{save.Name}」…";
        try
        {
            var target = await Task.Run(() => BackupSave(save));
            SavesStatus.Text = "备份完成：" + target;
            LoadBackups();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "备份失败：" + ex.Message;
        }
    }

    private string BackupSave(SaveItem save)
    {
        // 存档可能来自其它版本：备份到它自己的版本目录，避免跨版本混放
        var instanceDir = save.Instance is { } owner ? PageUi.InstanceDir(_store, owner) : InstanceDir();
        var backupDir = Path.Combine(instanceDir, "backups", "saves");
        Directory.CreateDirectory(backupDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(backupDir, $"{SanitizeName(save.Name)}-{stamp}.zip");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(save.Path, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(save.Path, file);
            try
            {
                zip.CreateEntryFromFile(file, relative, CompressionLevel.Fastest);
            }
            catch
            {
                /* 单个文件被占用时跳过 */
            }
        }
        return zipPath;
    }

    private void DeleteSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除存档", $"确定删除存档「{save.Name}」吗？\n删除后无法恢复，建议先点「备份」。", "删除", "取消")) return;

        try
        {
            Directory.Delete(save.Path, recursive: true);
            // 顺手清掉隐藏记录，避免 launcher.json 里留下失效路径
            if (_store.IsSaveHidden(save.Path)) _store.ToggleHiddenSave(save.Path);
            SavesStatus.Text = $"已删除存档「{save.Name}」。";
            LoadSaves();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "删除失败：" + ex.Message;
        }
    }

    private async void ImportSave_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入存档",
            Filter = "存档压缩包 (*.zip)|*.zip",
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true) return;

        var zipPath = dialog.FileName;
        SavesStatus.Text = "正在导入存档…";
        try
        {
            var target = await Task.Run(() => ImportSaveZip(zipPath));
            SavesStatus.Text = target is null ? "压缩包里没有找到 level.dat，可能不是有效的存档。" : "存档已导入：" + target;
            LoadSaves();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "导入失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 支持两种常见结构：压缩包根目录直接是 level.dat，或包含一层世界文件夹。
    /// 解压结果放在 saves/&lt;名称&gt;/ 下，并拒绝越界路径。
    /// </summary>
    private string? ImportSaveZip(string zipPath)
    {
        var instance = _store.ActiveInstance;
        if (instance is null) return null;
        var savesDir = Path.Combine(PageUi.InstanceDir(_store, instance), "saves");
        Directory.CreateDirectory(savesDir);

        using var zip = ZipFile.OpenRead(zipPath);
        var entries = zip.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)).ToList();
        if (entries.Count == 0) return null;

        var hasNestedWorld = entries.Any(entry =>
            entry.FullName.Replace('\\', '/').EndsWith("/level.dat", StringComparison.OrdinalIgnoreCase));
        var hasRootWorld = entries.Any(entry =>
            string.Equals(entry.FullName.Replace('\\', '/'), "level.dat", StringComparison.OrdinalIgnoreCase));
        if (!hasNestedWorld && !hasRootWorld) return null;

        var baseName = Path.GetFileNameWithoutExtension(zipPath);
        var targetDir = Path.Combine(savesDir, SanitizeName(string.IsNullOrWhiteSpace(baseName) ? "导入的世界" : baseName));
        var fullTarget = Path.GetFullPath(targetDir);
        if (Directory.Exists(fullTarget) && Directory.EnumerateFileSystemEntries(fullTarget).Any())
        {
            targetDir = Path.Combine(savesDir, SanitizeName(baseName) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            fullTarget = Path.GetFullPath(targetDir);
        }
        Directory.CreateDirectory(fullTarget);

        foreach (var entry in entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            // 含一层世界目录时整体解压；根目录结构则统一收进目标文件夹
            var relative = hasNestedWorld ? name : Path.Combine(Path.GetFileName(fullTarget), name).Replace('\\', '/');
            // 用带分隔符的越界检查，避免 ../saves2 这类同前缀目录逃出存档目录
            var destination = Paths.CombineInside(savesDir, relative);
            if (destination is null) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }

        return targetDir;
    }

    private static string SanitizeName(string name)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        return string.IsNullOrWhiteSpace(name) ? "world" : name.Trim();
    }

    /* ---------------- 存档重命名 / 复制 / 导出 ---------------- */

    /// <summary>
    /// 右键「重命名…」：用内置模态输入卡片取新名称（取消 / Esc 不操作），
    /// 校验通过后移动存档目录，并把收藏 / 隐藏里记录的旧完整路径同步成新路径。
    /// </summary>
    private async void RenameSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        var oldPath = SafeFullPath(save.Path);
        if (!Directory.Exists(oldPath))
        {
            SavesStatus.Text = "重命名失败：存档目录不存在，可能已被移动或删除。";
            MainWindow.ShowToast("重命名失败：存档目录不存在。", warning: true);
            LoadSaves();
            return;
        }

        string? input;
        var main = MainWindow.Current ?? Window.GetWindow(this) as MainWindow;
        if (main is not null)
        {
            // 确定 → 去掉首尾空白的名称；取消 / Esc / 点遮罩 → null。
            input = await main.ShowModalAsync(new TextPromptView("存档名称", save.Name), "重命名存档") as string;
        }
        else
        {
            // 极端情况下没有主窗口：退回独立输入对话框（仍可输入 / 取消）。
            input = TextPromptWindow.Prompt(Window.GetWindow(this), "重命名存档", "存档名称", save.Name);
        }
        if (input is null) return; // 用户取消，不操作

        var oldName = Path.GetFileName(oldPath);
        if (string.Equals(input.Trim(), oldName, StringComparison.Ordinal))
        {
            // 同名同大小写：直接不操作，也不弹错误。
            SavesStatus.Text = "名称未变化，未做修改。";
            return;
        }
        var error = ValidateSaveName(input, oldPath, out var targetPath, out var caseOnlyChange);
        if (error is not null)
        {
            SavesStatus.Text = "重命名失败：" + error;
            MainWindow.ShowToast("重命名失败：" + error, warning: true);
            return;
        }
        var newName = Path.GetFileName(targetPath);

        try
        {
            MoveSaveDirectory(oldPath, targetPath, caseOnlyChange);
        }
        catch (Exception ex)
        {
            // 移动失败时原目录仍在原处，不做任何记录改动。
            SavesStatus.Text = "重命名失败：" + ex.Message;
            MainWindow.ShowToast("重命名失败：" + ex.Message, warning: true);
            AppServices.Log($"重命名存档失败：{oldPath} → {targetPath}（{ex.Message}）");
            return;
        }

        try
        {
            // 收藏 / 隐藏都按完整路径记录：旧路径 → 新路径，再落盘。
            ReplacePathInList(_store.Data.FavoriteSavePaths ??= new(), oldPath, targetPath);
            ReplacePathInList(_store.HiddenSaves, oldPath, targetPath);
            _store.Save();
        }
        catch (Exception ex)
        {
            // 目录已经改名成功；这里只报告记录同步失败，避免误报「重命名失败」。
            SavesStatus.Text = $"已重命名为「{newName}」，但保存收藏 / 隐藏记录失败：{ex.Message}";
            MainWindow.ShowToast("存档已重命名，但保存记录失败：" + ex.Message, warning: true);
            AppServices.Log($"重命名后同步收藏 / 隐藏记录失败：{oldPath} → {targetPath}（{ex.Message}）");
            LoadSaves();
            return;
        }

        SavesStatus.Text = $"已重命名存档「{oldName}」为「{newName}」。";
        MainWindow.ShowToast($"已重命名存档为「{newName}」");
        LoadSaves();
    }

    /// <summary>Windows 保留设备名：即使带扩展名（如 CON.txt）也不能作为目录名。</summary>
    private static readonly HashSet<string> ReservedSaveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>判断名称是否为 Windows 保留设备名（比较第一个点之前的部分，忽略大小写与尾部空格）。</summary>
    internal static bool IsReservedSaveName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var stem = name.Split('.')[0].TrimEnd(' ');
        return ReservedSaveNames.Contains(stem);
    }

    /// <summary>
    /// 校验重命名输入并算出目标完整路径，返回 null 表示通过，否则返回可直接展示的原因。
    /// 覆盖：非空、长度上限、非法文件名字符、保留设备名、. / ..、以点或空格结尾、
    /// 同名同大小写（返回「名称未变化」）、目标已存在（仅大小写变化时放行，由 <see cref="MoveSaveDirectory"/> 规避 Windows 限制）。
    /// </summary>
    internal static string? ValidateSaveName(string? input, string oldPath, out string targetPath, out bool caseOnlyChange)
    {
        targetPath = "";
        caseOnlyChange = false;
        var raw = input ?? "";
        if (string.IsNullOrWhiteSpace(raw)) return "存档名称不能为空。";
        var name = raw.Trim();
        if (name is "." or "..") return "存档名称不能是 . 或 ..。";
        // 输入框会去掉首尾空白，但直接调用这里时也可能带尾部空格 / 点；Windows 会静默去掉尾部点与空格，必须拒绝。
        if (raw.EndsWith('.') || raw.EndsWith(' ')) return "存档名称不能以点或空格结尾。";
        if (name.Length > MaxSaveNameLength) return $"存档名称不能超过 {MaxSaveNameLength} 个字符。";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "存档名称不能包含 \\ / : * ? \" < > | 等非法字符。";
        if (IsReservedSaveName(name)) return $"「{name}」是 Windows 保留名称，不能用作存档文件夹名。";

        var oldFull = SafeFullPath(oldPath);
        var oldName = Path.GetFileName(oldFull);
        var parentDir = Path.GetDirectoryName(oldFull);
        if (string.IsNullOrEmpty(parentDir) || oldName.Length == 0) return "无法确定存档所在目录。";
        if (string.Equals(name, oldName, StringComparison.Ordinal)) return "名称未变化。";

        var candidate = Path.GetFullPath(Path.Combine(parentDir, name));
        // 双保险：即使名称里夹带路径分隔符，也不允许把目标带到存档目录之外。
        if (!string.Equals(Path.GetDirectoryName(candidate), parentDir, StringComparison.OrdinalIgnoreCase))
            return "存档名称不能包含路径分隔符。";
        targetPath = candidate;
        caseOnlyChange = string.Equals(oldFull, candidate, StringComparison.OrdinalIgnoreCase);
        if (!caseOnlyChange && (Directory.Exists(candidate) || File.Exists(candidate)))
            return $"已存在同名文件夹或文件：{candidate}";
        return null;
    }

    /// <summary>
    /// 移动存档目录。仅大小写变化时，Windows 下直接 Move 可能被当成「目标已存在」，
    /// 所以先改到同目录的临时名再改到目标名；第二步失败会尽量改回原名，保证原文件不丢。
    /// </summary>
    internal static void MoveSaveDirectory(string oldPath, string newPath, bool caseOnlyChange)
    {
        if (!caseOnlyChange)
        {
            Directory.Move(oldPath, newPath);
            return;
        }
        var parentDir = Path.GetDirectoryName(SafeFullPath(oldPath))
            ?? throw new IOException("无法确定存档所在目录。");
        var tempPath = Path.Combine(parentDir, $".lcl-rename-{Guid.NewGuid():N}");
        Directory.Move(oldPath, tempPath);
        try
        {
            Directory.Move(tempPath, newPath);
        }
        catch
        {
            // 第二步失败时改回原名，避免存档停留在临时目录里。
            try { Directory.Move(tempPath, oldPath); } catch { /* 回滚失败不掩盖原始错误 */ }
            throw;
        }
    }

    /// <summary>
    /// 把路径列表里指向旧存档目录的项替换为新路径（按完整路径忽略大小写比较），返回替换的项数；
    /// 替换后若出现重复的新路径（历史脏数据）只保留第一条。
    /// </summary>
    internal static int ReplacePathInList(List<string> paths, string oldPath, string newPath)
    {
        var oldFull = SafeFullPath(oldPath);
        var newFull = SafeFullPath(newPath);
        var replaced = 0;
        for (var i = 0; i < paths.Count; i++)
        {
            if (!SavePathEquals(paths[i], oldFull)) continue;
            paths[i] = newFull;
            replaced++;
        }
        if (replaced > 0)
        {
            var first = paths.FindIndex(path => SavePathEquals(path, newFull));
            if (first >= 0)
            {
                for (var i = paths.Count - 1; i > first; i--)
                {
                    if (SavePathEquals(paths[i], newFull)) paths.RemoveAt(i);
                }
            }
        }
        return replaced;
    }

    private static bool SavePathEquals(string? a, string? b)
        => string.Equals(SafeFullPath(a ?? ""), SafeFullPath(b ?? ""), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 右键「复制一份」：在同 saves 目录创建「原名 - 副本」（冲突时追加 (2)、(3)…），
    /// 后台递归复制；单文件被占用 / 无权限时跳过并记日志。副本不写入收藏 / 隐藏记录。
    /// </summary>
    private async void DuplicateSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        if (!Directory.Exists(save.Path))
        {
            SavesStatus.Text = "复制失败：源存档目录不存在，可能已被移动或删除。";
            MainWindow.ShowToast("复制失败：源存档目录不存在。", warning: true);
            LoadSaves();
            return;
        }
        var parentDir = Path.GetDirectoryName(SafeFullPath(save.Path));
        if (string.IsNullOrEmpty(parentDir))
        {
            SavesStatus.Text = "复制失败：无法确定存档所在目录。";
            MainWindow.ShowToast("复制失败：无法确定存档所在目录。", warning: true);
            return;
        }

        SavesStatus.Text = $"正在复制存档「{save.Name}」…";
        try
        {
            var targetDir = ResolveDuplicateTargetDir(parentDir, save.Name);
            var skipped = await Task.Run(() => CopySaveDirectory(save.Path, targetDir));
            var targetName = Path.GetFileName(targetDir);
            var hasLevel = File.Exists(Path.Combine(targetDir, "level.dat"));
            var message = skipped > 0
                ? $"已复制为「{targetName}」（跳过 {skipped} 个被占用或无法读取的文件）。"
                : $"已复制为「{targetName}」。";
            if (!hasLevel) message += " 注意：副本里没有 level.dat，可能无法在列表中显示，请检查被跳过的文件。";
            SavesStatus.Text = message;
            MainWindow.ShowToast(hasLevel
                    ? (skipped > 0 ? $"已复制存档「{targetName}」，跳过 {skipped} 个文件" : $"已复制存档「{targetName}」")
                    : "副本已创建，但缺少 level.dat，请检查",
                warning: !hasLevel || skipped > 0);
            LoadSaves();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "复制失败：" + ex.Message;
            MainWindow.ShowToast("复制失败：" + ex.Message, warning: true);
            AppServices.Log($"复制存档失败：{save.Path}（{ex.Message}）");
        }
    }

    /// <summary>副本目录名：index 1 →「原名 - 副本」，index 2 →「原名 - 副本 (2)」，以此类推。</summary>
    internal static string DuplicateSaveName(string originalName, int index)
    {
        var baseName = string.IsNullOrWhiteSpace(originalName) ? "存档" : originalName.Trim();
        return index <= 1 ? $"{baseName} - 副本" : $"{baseName} - 副本 ({index})";
    }

    /// <summary>在 parentDir 下为 originalName 找一个不冲突的副本目录（跳过已存在的目录 / 文件）。</summary>
    internal static string ResolveDuplicateTargetDir(string parentDir, string originalName)
    {
        for (var index = 1; index <= 9999; index++)
        {
            var candidate = Path.Combine(parentDir, SanitizeName(DuplicateSaveName(originalName, index)));
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
        throw new IOException("无法生成副本名称：同名副本过多。");
    }

    /// <summary>
    /// 递归复制世界目录到 targetDir：单文件被占用 / 无权限时跳过并记录，返回跳过的文件数；
    /// 复制中途出现致命错误时尽量删掉半成品目标目录，避免在 saves 下留下不完整的世界。
    /// </summary>
    internal static int CopySaveDirectory(string sourceDir, string targetDir)
    {
        if (!Directory.Exists(sourceDir)) throw new DirectoryNotFoundException("源存档目录不存在。");
        var sourceFull = SafeFullPath(sourceDir);
        var targetFull = SafeFullPath(targetDir);
        if (string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase))
            throw new IOException("副本目录不能与源存档目录相同。");
        if (targetFull.StartsWith(sourceFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("副本目录不能放在源存档目录内部。");
        var targetExisted = Directory.Exists(targetFull);
        if (targetExisted && Directory.EnumerateFileSystemEntries(targetFull).Any())
            throw new IOException("目标目录已存在且非空：" + targetFull);
        var skipped = 0;
        try
        {
            Directory.CreateDirectory(targetFull);
            foreach (var dir in Directory.EnumerateDirectories(sourceFull, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceFull, dir);
                var destDir = Paths.CombineInside(targetFull, relative);
                if (destDir is null) { skipped++; continue; }
                Directory.CreateDirectory(destDir);
            }
            foreach (var file in Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceFull, file);
                var destination = Paths.CombineInside(targetFull, relative);
                if (destination is null)
                {
                    skipped++;
                    AppServices.Log($"复制存档跳过越界路径：{file}");
                    continue;
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(file, destination, overwrite: false);
                }
                catch (Exception ex)
                {
                    skipped++;
                    AppServices.Log($"复制存档跳过文件：{file}（{ex.Message}）");
                }
            }
            return skipped;
        }
        catch
        {
            // 只清理本次新建的目标目录；调用前就存在的空目录不替用户删除。
            try { if (!targetExisted && Directory.Exists(targetFull)) Directory.Delete(targetFull, recursive: true); } catch { /* 清理失败不掩盖原错误 */ }
            throw;
        }
    }

    /// <summary>
    /// 右键「导出为 zip…」：选择保存位置（默认 存档名.zip），后台把世界目录打包到 zip 根目录
    /// （level.dat 在根，与「备份」一致，可直接用「导入存档」再导入）；只读源存档，不改动原文件。
    /// </summary>
    private async void ExportSaveZip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出存档为 zip",
            Filter = "存档压缩包 (*.zip)|*.zip",
            FileName = SanitizeName(save.Name) + ".zip",
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true)
        {
            SavesStatus.Text = "已取消导出。";
            return;
        }
        var zipPath = dialog.FileName;
        if (!Directory.Exists(save.Path))
        {
            SavesStatus.Text = "导出失败：存档目录不存在，可能已被移动或删除。";
            MainWindow.ShowToast("导出失败：存档目录不存在。", warning: true);
            LoadSaves();
            return;
        }

        SavesStatus.Text = $"正在导出存档「{save.Name}」…";
        try
        {
            var (files, skipped) = await Task.Run(() => ExportSaveToZip(save.Path, zipPath));
            var message = skipped > 0
                ? $"已导出存档「{save.Name}」到 {zipPath}（{files} 个文件，跳过 {skipped} 个被占用或无法读取的文件）。"
                : $"已导出存档「{save.Name}」到 {zipPath}（{files} 个文件）。";
            SavesStatus.Text = message;
            MainWindow.ShowToast(skipped > 0 ? $"已导出「{save.Name}」，跳过 {skipped} 个文件" : $"已导出存档「{save.Name}」",
                warning: skipped > 0);
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "导出失败：" + ex.Message;
            MainWindow.ShowToast("导出失败：" + ex.Message, warning: true);
            AppServices.Log($"导出存档失败：{save.Path} → {zipPath}（{ex.Message}）");
        }
    }

    /// <summary>
    /// 以世界目录为根导出 zip：level.dat 等文件直接在压缩包根目录（与「备份」一致），
    /// 可直接用「导入存档」再导入。先写同目录临时文件，成功后再替换目标，失败不会留下半截 zip；
    /// 导出位置不能在存档目录内部，避免把生成的 zip 打进自己。单文件被占用时跳过并记录。
    /// </summary>
    internal static (int Files, int Skipped) ExportSaveToZip(string sourceDir, string zipPath)
    {
        if (!Directory.Exists(sourceDir)) throw new DirectoryNotFoundException("存档目录不存在。");
        var sourceFull = SafeFullPath(sourceDir);
        var targetFull = Path.GetFullPath(zipPath);
        if (targetFull.StartsWith(sourceFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("导出位置不能放在存档目录内部，请选择其他文件夹。");
        var parentDir = Path.GetDirectoryName(targetFull);
        if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);
        var tempZip = targetFull + ".tmp-" + Guid.NewGuid().ToString("N");
        var files = 0;
        var skipped = 0;
        try
        {
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(sourceFull, file).Replace('\\', '/');
                    try
                    {
                        zip.CreateEntryFromFile(file, relative, CompressionLevel.Fastest);
                        files++;
                    }
                    catch (Exception ex)
                    {
                        skipped++;
                        AppServices.Log($"导出存档跳过文件：{file}（{ex.Message}）");
                    }
                }
            }
            if (files == 0) throw new IOException("存档目录里没有可导出的文件（可能全部被占用）。");
            File.Move(tempZip, targetFull, overwrite: true);
            return (files, skipped);
        }
        catch
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { /* 清理失败不掩盖原错误 */ }
            throw;
        }
    }

    private async void EnterSave_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem save }) return;
        if (_launching) return;
        var owner = save.Instance;
        if (owner is null)
        {
            SetStatus("这个存档属于游戏根目录，请先选择一个版本后再进入。");
            return;
        }
        // 存档可能来自其它版本：先把当前版本切到它的归属版本，再按该版本启动
        if (_store.Data.ActiveInstanceId != owner.Id)
        {
            _store.Data.ActiveInstanceId = owner.Id;
            _store.Save();
        }
        await LaunchAsync(owner, save.Name, null);
    }

    /* ---------------- 联机 ---------------- */

    private async void CreateRoom_Click(object sender, RoutedEventArgs e)
    {
        // 陶瓦模式：生成合法陶瓦房间码并自动启动陶瓦（重置 → /state/scanning 开房）；房间码要等 host-ok 才显示。
        if (IsTerracottaMode())
        {
            await GenerateTerracottaRoomAsync();
            return;
        }

        // 非陶瓦方式保持原有 6 位本地房间码逻辑，并在隧道未运行时自动启动隧道。
        var code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var address = $"{LocalAddress()}:25565";
        RoomCode.Text = $"{code[..3]}-{code[3..]}";
        RoomAddress.Text = address;
        SetAutoJoinAddress(address);
        var tunnelWasRunning = AppServices.Tunnel.IsRunning;
        var tunnelError = "";
        if (!tunnelWasRunning) AutoStartTunnelForRoom(out tunnelError);
        if (tunnelError.Length > 0)
        {
            JoinStatus.Text = "已生成房间码；自动启动隧道失败：" + tunnelError;
        }
        else if (!tunnelWasRunning)
        {
            TunnelStatus.Text = "隧道已自动启动。";
            JoinStatus.Text = "已生成房间码并自动启动隧道，发给朋友即可。";
        }
        else
        {
            JoinStatus.Text = "已生成房间码；隧道已在运行。";
        }
    }

    private async void RefreshLan_Click(object sender, RoutedEventArgs e)
    {
        LanStatus.Text = "正在扫描局域网世界…";
        try
        {
            var worlds = await AppServices.Lan.DiscoverAsync(TimeSpan.FromSeconds(3));
            LanList.ItemsSource = worlds;
            LanStatus.Text = AppServices.Lan.Status is { Length: > 0 } lanProblem
                ? lanProblem
                : worlds.Count == 0
                    ? "没有发现局域网世界（需要在游戏里对局域网开放）。"
                    : $"发现 {worlds.Count} 个局域网世界。";
        }
        catch (Exception ex)
        {
            LanStatus.Text = "扫描失败：" + ex.Message;
            AppServices.Log("扫描局域网世界失败：" + ex);
        }
    }

    private async void JoinLan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: LanWorld world }) return;
        JoinAddress.Text = world.Address;
        await LaunchAsync(null, world.Address);
    }

    private async void CopyRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_roomCopyInFlight)
        {
            JoinStatus.Text = "正在准备房间信息，请稍候…";
            return;
        }
        _roomCopyInFlight = true;
        try
        {
            // 陶瓦模式：邀请里带合法房间码、版本 / 加载器与加入说明；没有房间码时自动开房并等 host-ok。
            if (IsTerracottaMode())
            {
                await CopyTerracottaInviteAsync();
                return;
            }

            // 非陶瓦方式：保持本地 6 位房间码，并在隧道未运行时自动启动隧道。
            var code = EnsureLocalRoomCode();
            var address = RoomAddress.Text.Trim();
            if (address.Length == 0 || address.Contains('点')) address = JoinAddress.Text.Trim();
            if (address.Length == 0) address = $"{LocalAddress()}:{PortForTunnel()}";
            var text = $"房间码：{code}{Environment.NewLine}加入地址：{address}";
            var tunnelWasRunning = AppServices.Tunnel.IsRunning;
            var tunnelError = "";
            if (!tunnelWasRunning) AutoStartTunnelForRoom(out tunnelError);
            try
            {
                Clipboard.SetText(text);
                JoinStatus.Text = tunnelError.Length > 0
                    ? "邀请已复制（局域网可用）；自动启动隧道失败：" + tunnelError
                    : tunnelWasRunning
                        ? "邀请已复制，发给朋友即可。"
                        : "邀请已复制，隧道已自动启动，发给朋友即可。";
            }
            catch (Exception ex)
            {
                JoinStatus.Text = "复制失败：" + ex.Message;
            }
        }
        finally
        {
            _roomCopyInFlight = false;
        }
    }

    /// <summary>
    /// 「关闭房间」：陶瓦模式调用 /state/ide 回到待机并清空本地房间码 / 地址 / 待开房目标码，
    /// 陶瓦进程保持运行（方便再次开房）；非陶瓦方式停止由启动器启动的隧道并清空房间状态。
    /// </summary>
    private async void CloseRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_terracottaRoomOpInFlight)
        {
            JoinStatus.Text = "正在与陶瓦同步房间状态，请稍候再试。";
            return;
        }
        _terracottaRoomOpInFlight = true;
        try
        {
            if (IsTerracottaMode())
            {
                var hadRoom = _pendingTerracottaRoom is not null || HasRoomCode() || _lastTerracottaRoom is not null;
                var wasGuest = _lastTerracottaState?.StartsWith("guest", StringComparison.Ordinal) == true;
                var port = TerracottaBridge.ReadPort();
                if (port is { } terracottaPort)
                {
                    var resetOk = await TerracottaBridge.ResetToWaitingAsync(terracottaPort);
                    if (!resetOk)
                    {
                        // 重置失败时仍清空本地展示；下一轮轮询若发现陶瓦仍在房间中，会如实同步回来。
                        ClearRoomState();
                        TunnelStatus.Text = "关闭陶瓦房间失败：/state/ide 无响应；请查看陶瓦日志后重试。";
                        JoinStatus.Text = "未能确认陶瓦已关房；已清空本地房间码，若陶瓦仍在房间中可再点一次「关闭房间」。";
                        return;
                    }
                }

                ClearRoomState();
                UpdateTunnelComponentUi();
                if (port is null)
                {
                    var tunnelStarting = AppServices.Tunnel.IsRunning;
                    JoinStatus.Text = hadRoom
                        ? (tunnelStarting ? "已清空房间码（陶瓦正在启动，暂未提供本地接口）。" : "已清空房间码（陶瓦当前未运行）。")
                        : "当前没有房间可关闭。";
                    TunnelStatus.Text = tunnelStarting
                        ? "陶瓦尚未就绪，未能调用 /state/ide；房间码已清空，陶瓦就绪后会停在待机。"
                        : "陶瓦未运行，无需重置；房间码已清空。";
                }
                else if (hadRoom)
                {
                    JoinStatus.Text = wasGuest ? "已退出陶瓦房间，房间码已清空。" : "已关闭陶瓦房间，房间码已清空。";
                    TunnelStatus.Text = "已通过陶瓦接口返回待机；陶瓦进程保持运行，可再次生成房间码。";
                }
                else
                {
                    JoinStatus.Text = "陶瓦已处于待机，没有房间需要关闭。";
                    TunnelStatus.Text = "已确认陶瓦处于待机；房间码已清空。";
                }
                InteropStatus.Text = wasGuest
                    ? "已退出陶瓦房间；陶瓦仍在运行，可重新生成房间码或加入朋友的房间。"
                    : "房间已关闭；陶瓦仍在运行，重新点「生成房间码」即可再次开房。";
                return;
            }

            // 非陶瓦方式：停止由启动器启动的隧道并清空本地房间码。
            var wasRunning = AppServices.Tunnel.IsRunning;
            if (wasRunning) AppServices.Tunnel.Stop();
            ClearRoomState();
            UpdateTunnelComponentUi();
            JoinStatus.Text = wasRunning ? "已关闭房间并停止隧道。" : "已清空房间码（隧道未运行）。";
            TunnelStatus.Text = wasRunning ? "隧道已停止。" : "当前没有运行中的隧道。";
        }
        finally
        {
            _terracottaRoomOpInFlight = false;
        }
    }

    /* ---------------- 跨启动器联机 ---------------- */

    /// <summary>「使用陶瓦房间码」：把「联机方式」切到陶瓦预设；参数模板为空时补上带 {code} 的模板。
    /// 只改本地配置，不连接任何联机大厅服务。</summary>
    private void UseTerracotta_Click(object sender, RoutedEventArgs e)
    {
        var item = TunnelMethod.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == "terracotta");
        if (item is null)
        {
            JoinStatus.Text = "没有找到「陶瓦」预设，请手动在「联机方式」里选择。";
            return;
        }
        // 切换时会由 TunnelMethod_Changed 写入预设模板；已经选中陶瓦时不会触发事件，所以再兜底补一次空模板。
        if (!ReferenceEquals(TunnelMethod.SelectedItem, item)) TunnelMethod.SelectedItem = item;
        var template = TunnelService.Presets.FirstOrDefault(p => p.Key == "terracotta").Template;
        if (string.IsNullOrWhiteSpace(TunnelArgs.Text) && !string.IsNullOrWhiteSpace(template))
        {
            TunnelArgs.Text = template;
        }
        UpdateTunnelComponentUi();
        InteropStatus.Text = "已切换到「陶瓦」联机方式：双方填同一组房间码、各自启动陶瓦即可互通；如果朋友已有房间码，填对方的就行。";
        JoinStatus.Text = "联机方式已切到「陶瓦」：把房间码和版本一起发给朋友。";
    }

    /// <summary>「复制房间信息」：把房间码、本机地址、端口和当前版本的版本 / 加载器拼成一段文本，
    /// 方便发给用 PCL2 / HMCL 的朋友对照填写；陶瓦模式必须等陶瓦返回的真实房间码（host-ok / guest-*）显示后才复制，
    /// 非陶瓦模式保持本地 6 位房间码并自动启动隧道。</summary>
    private async void CopyRoomInfo_Click(object sender, RoutedEventArgs e)
    {
        if (_roomCopyInFlight)
        {
            JoinStatus.Text = "正在准备房间信息，请稍候…";
            return;
        }
        _roomCopyInFlight = true;
        try
        {
            var terracotta = IsTerracottaMode();
            string? code;
            var tunnelWasRunning = AppServices.Tunnel.IsRunning;
            var tunnelError = "";
            if (terracotta)
            {
                var (ensured, error) = await EnsureTerracottaInviteCodeAsync();
                if (ensured is null)
                {
                    // Ensure 在等待超时 / 缺程序时会给出具体提示；被关房 / 异常中止时保留当前状态文本。
                    if (error is not null) JoinStatus.Text = error;
                    else if (JoinStatus.Text.StartsWith("正在启动陶瓦", StringComparison.Ordinal))
                    {
                        JoinStatus.Text = "房间尚未开好，请稍候；陶瓦完成开房后再点一次即可复制。";
                    }
                    return;
                }
                code = ensured;
            }
            else
            {
                code = EnsureLocalRoomCode();
                if (!tunnelWasRunning) AutoStartTunnelForRoom(out tunnelError);
            }

            var hasCode = code is not null && code.Length > 0 && !code.Contains('—');
            var address = terracotta ? $"{LocalAddress()}:{PortForTunnel()}" : RoomAddress.Text.Trim();
            if (!terracotta && (address.Length == 0 || address.Contains('点'))) address = JoinAddress.Text.Trim();
            if (address.Length == 0) address = $"{LocalAddress()}:{PortForTunnel()}";

            var version = CurrentVersionLoaderText();
            var method = SelectedTunnelName() + (terracotta ? "（房间码）" : "");
            var lines = new List<string>
            {
                "【联机房间信息】",
                hasCode ? $"房间码：{code}" : "房间码：未生成（可在「房间」里点「生成房间码」）",
                $"本机地址：{address}",
                $"端口：{PortForTunnel()}",
                $"版本/加载器：{version}",
                $"联机方式：{method}",
            };
            if (terracotta)
            {
                if (!IsCurrentTerracottaRoomJoinable())
                {
                    lines.Add("房间状态：等待房主启动陶瓦开房，请稍等片刻再加入。");
                }
                lines.Add("陶瓦联机：PCL2 / HMCL 的「陶瓦联机」填上面的房间码；Lively Craft 选陶瓦后把房间码粘贴到「加入朋友的房间」点「加入」。");
                lines.Add("局域网：对方在「多人游戏 → 直接连接」里填本机地址即可加入（任何启动器都可）。");
            }
            else
            {
                lines.Add("局域网：对方在「多人游戏 → 直接连接」里填本机地址即可加入（任何启动器都可）。");
                lines.Add("公网：跨网络时双方用相同的陶瓦房间码各启动一次陶瓦，可与 PCL2 / HMCL 的联机大厅互通。");
            }
            lines.Add("注意：本启动器不提供联机大厅服务器，能否连上取决于双方网络以及版本 / 模组是否一致。");

            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, lines));
                JoinStatus.Text = terracotta
                    ? "房间信息已复制，发给朋友即可。"
                    : tunnelError.Length > 0
                        ? "房间信息已复制（局域网可用）；自动启动隧道失败：" + tunnelError
                        : tunnelWasRunning
                            ? "房间信息已复制，发给朋友即可。"
                            : "房间信息已复制，隧道已自动启动，发给朋友即可。";
                InteropStatus.Text = "已复制房间信息（房间码 / 本机地址 / 端口 / 版本与加载器）。";
            }
            catch (Exception ex)
            {
                JoinStatus.Text = "复制失败：" + ex.Message;
            }
        }
        finally
        {
            _roomCopyInFlight = false;
        }
    }

    /* ---------------- 联机子页：房间 / 网络诊断 / 联机帮助 ---------------- */

    /// <summary>切换联机页内部的三个子面板；切到网络诊断时顺便刷新一次检测结果。</summary>
    private void SelectJoinPanel(string key)
    {
        if (JoinRoomPanel is null || JoinDiagPanel is null || JoinHelpPanel is null) return;
        JoinRoomPanel.Visibility = key == "room" ? Visibility.Visible : Visibility.Collapsed;
        JoinDiagPanel.Visibility = key == "diag" ? Visibility.Visible : Visibility.Collapsed;
        JoinHelpPanel.Visibility = key == "help" ? Visibility.Visible : Visibility.Collapsed;
        if (key == "diag") RefreshDiagnostics();

        // 房间 / 网络诊断 / 联机帮助三个子面板切换：给新面板一个轻量入场动画。
        // 构造期首次调用（页面还没显示）不播放，首次出现的动画由 MainWindow 的页面级动画负责。
        if (IsLoaded)
        {
            var host = key == "diag" ? JoinDiagPanel : key == "help" ? JoinHelpPanel : JoinRoomPanel;
            PageTransitions.PlayEnterContent(host);
        }
    }

    private void JoinNav_Checked(object sender, RoutedEventArgs e)
    {
        // InitializeComponent 期间 RadioButton.IsChecked 就会触发 Checked，此时子面板尚未创建；
        // 默认的「房间」面板由构造函数里的 SelectJoinPanel("room") 负责。
        if (!IsLoaded) return;
        if (sender is RadioButton { Tag: string key }) SelectJoinPanel(key);
    }

    /// <summary>当前「联机方式」下拉框选中的组件键（frp / voxlink / terracotta）。</summary>
    private string SelectedTunnelKey()
        => TunnelMethod.SelectedItem is ComboBoxItem { Tag: string key } ? key : "frp";

    private string SelectedTunnelName()
    {
        var key = SelectedTunnelKey();
        foreach (var preset in TunnelService.Presets)
        {
            if (preset.Key == key) return preset.Name;
        }
        return key;
    }

    /// <summary>按 TunnelExe.Text 指向的文件是否存在，刷新「已配置 / 未配置」与诊断页的组件相关行。</summary>
    /// <summary>加载已保存/已下载的隧道程序，避免每次进入联机页都提示下载。</summary>
    private void LoadTunnelSettings()
    {
        var exe = _store.Settings.TunnelExe;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            var dir = System.IO.Path.Combine(Paths.Root, "terracotta");
            exe = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.exe", SearchOption.AllDirectories).FirstOrDefault() ?? ""
                : "";
        }
        if (!string.IsNullOrWhiteSpace(exe))
        {
            TunnelExe.Text = exe;
            _store.Settings.TunnelExe = exe;
        }
        if (!string.IsNullOrWhiteSpace(_store.Settings.TunnelArgs)) TunnelArgs.Text = _store.Settings.TunnelArgs;
        var method = TunnelMethod.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => (i.Tag as string) == _store.Settings.TunnelMethod);
        if (method is not null) TunnelMethod.SelectedItem = method;
    }

        private void UpdateTunnelComponentUi()
    {
        if (TunnelToggleButton is not null)
        {
            TunnelToggleButton.Content = AppServices.Tunnel.IsRunning ? "停止隧道" : "启动隧道";
        }

        if (ComponentOkBadge is null || ComponentMissingBadge is null || ComponentSummary is null || TunnelExe is null) return;
        var exe = TunnelExe.Text.Trim();
        var configured = exe.Length > 0 && File.Exists(exe);
        ComponentOkBadge.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        ComponentMissingBadge.Visibility = configured ? Visibility.Collapsed : Visibility.Visible;
        ComponentSummary.Text = configured
            ? $"已选择 {Path.GetFileName(exe)}，可以点「启动隧道」。"
            : "还没有选择联机组件程序；可以点「选择程序…」定位，或点「打开下载页」获取。";

        if (DiagComponent is null) return;
        DiagComponent.Text = configured ? "已配置" : "未配置";
        DiagComponent.SetResourceReference(TextBlock.ForegroundProperty, configured ? "GreenBrush" : "RedBrush");
        DiagNode.Text = configured
            ? $"{SelectedTunnelName()} 程序已配置 · 隧道{(AppServices.Tunnel.IsRunning ? "运行中" : "未运行")}"
            : "未配置联机组件（需要自备 FRP / VoxLink / 陶瓦）";
        DiagNode.SetResourceReference(TextBlock.ForegroundProperty, configured ? "TextBrush" : "MutedBrush");
        DiagTunnel.Text = AppServices.Tunnel.IsRunning ? "运行中" : "未运行";
        DiagTunnel.SetResourceReference(TextBlock.ForegroundProperty, AppServices.Tunnel.IsRunning ? "GreenBrush" : "MutedBrush");
    }

    private void TunnelExe_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateTunnelComponentUi();
        _store.Settings.TunnelExe = TunnelExe.Text.Trim();
        _store.Settings.TunnelArgs = TunnelArgs.Text;
        _store.Save();
    }

    private void OpenTunnelDownload_Click(object sender, RoutedEventArgs e)
    {
        // 只打开项目 Releases 页面，启动器不会下载或捆绑任何第三方联机程序。
        var url = SelectedTunnelKey() switch
        {
            "voxlink" => "https://github.com/voxlink-labs/voxlink/releases",
            "terracotta" => "https://github.com/Terraria-Online/Terracotta/releases",
            _ => "https://github.com/fatedier/frp/releases",
        };
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            JoinStatus.Text = "已在浏览器打开下载页；启动器不会自动下载第三方组件。";
        }
        catch (Exception ex)
        {
            JoinStatus.Text = "打开下载页失败，可手动访问：" + url;
            AppServices.Log("打开联机组件下载页失败：" + ex);
        }
    }

    /* ---------------- 网络诊断 ---------------- */

    private void RefreshDiag_Click(object sender, RoutedEventArgs e) => RefreshDiagnostics();

    private void RefreshDiagnostics()
    {
        if (DiagLocalAddress is null) return;
        DiagLocalAddress.Text = $"{LocalAddress()}:25565";
        var busy = IsPortListening(25565);
        DiagPort.Text = busy
            ? "25565 正在监听（已对局域网开放）"
            : "25565 未监听（还没有开房）";
        DiagPort.SetResourceReference(TextBlock.ForegroundProperty, busy ? "BlueBrush" : "MutedBrush");
        if (DiagInterop is not null)
        {
            var lan = $"{LocalAddress()}:{PortForTunnel()}";
            var terracotta = SelectedTunnelKey() == "terracotta";
            // 不夸大能力：启动器既没有联机大厅，也不会自动打通公网；这里只说明「怎么被别的启动器加入」。
            DiagInterop.Text = terracotta
                ? $"局域网可被任意启动器加入（{lan}）；公网已选「陶瓦」，双方用同一房间码可与 PCL2 / HMCL 互通。"
                : $"局域网可被任意启动器加入（{lan}）；公网需选「陶瓦」并用房间码（与 PCL2 / HMCL 互通）。";
            DiagInterop.SetResourceReference(TextBlock.ForegroundProperty, terracotta ? "GreenBrush" : "TextSecondaryBrush");
        }
        UpdateTunnelComponentUi();
        RenderTunnelLog();
        DiagStatus.Text = $"检测完成 · {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
    }

    /// <summary>只读检查本机是否已有进程监听指定端口，不发起任何网络请求。</summary>
    private static bool IsPortListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port == port);
        }
        catch
        {
            return false;
        }
    }

    private const string TunnelLogEmptyHint = "还没有隧道日志。启动联机组件后，输出会显示在这里。";

    private void RenderTunnelLog()
    {
        if (DiagTunnelLog is null) return;
        var lines = AppServices.Tunnel.Lines;
        DiagTunnelLog.Text = lines.Count == 0 ? TunnelLogEmptyHint : string.Join(Environment.NewLine, lines);
        DiagTunnelLog.ScrollToEnd();
    }

    /// <summary>隧道日志随 TunnelService.LogReceived 实时写入房间页状态与诊断页日志（只保留尾部内容）。</summary>
    private void ShowTunnelLine(string line)
    {
        TunnelStatus.Text = line;
        if (DiagTunnelLog is not null)
        {
            if (DiagTunnelLog.Text == TunnelLogEmptyHint) DiagTunnelLog.Clear();
            DiagTunnelLog.AppendText(line + Environment.NewLine);
            if (DiagTunnelLog.Text.Length > 8000) DiagTunnelLog.Text = DiagTunnelLog.Text[^6000..];
            DiagTunnelLog.ScrollToEnd();
        }
        if (DiagTunnel is not null)
        {
            DiagTunnel.Text = AppServices.Tunnel.IsRunning ? "运行中" : "未运行";
            DiagTunnel.SetResourceReference(TextBlock.ForegroundProperty, AppServices.Tunnel.IsRunning ? "GreenBrush" : "MutedBrush");
        }
    }

    private void CopyDiag_Click(object sender, RoutedEventArgs e)
    {
        var lines = new List<string>
        {
            "【联机诊断】",
            $"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"本机地址：{DiagLocalAddress.Text}",
            $"端口占用：{DiagPort.Text}",
            $"联机节点：{DiagNode.Text}",
            $"联机组件：{DiagComponent.Text}",
            $"隧道进程：{DiagTunnel.Text}",
        };
        if (DiagInterop is not null) lines.Add($"跨启动器：{DiagInterop.Text}");
        lines.Add("NAT 类型：需要路由器或公网服务端支持，启动器未实现 NAT 检测。");
        var text = string.Join(Environment.NewLine, lines);
        try
        {
            Clipboard.SetText(text);
            DiagStatus.Text = "诊断信息已复制到剪贴板。";
        }
        catch (Exception ex)
        {
            DiagStatus.Text = "复制失败：" + ex.Message;
        }
    }

    private void OpenJoinLog_Click(object sender, RoutedEventArgs e)
    {
        string path;
        try
        {
            Directory.CreateDirectory(Paths.LogsDir);
            path = Path.Combine(Paths.LogsDir, "join.log");
            var lines = AppServices.Tunnel.Lines;
            var body = lines.Count == 0 ? "（还没有隧道日志）" : string.Join(Environment.NewLine, lines);
            File.WriteAllText(path,
                $"联机日志 · 写入时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
                $"联机方式：{SelectedTunnelName()}{Environment.NewLine}" +
                $"组件状态：{DiagComponent.Text} · 隧道{DiagTunnel.Text}{Environment.NewLine}" +
                $"程序路径：{TunnelExe.Text.Trim()}{Environment.NewLine}{Environment.NewLine}{body}");
            DiagStatus.Text = "联机日志已写入 " + path;
        }
        catch (Exception ex)
        {
            DiagStatus.Text = "写入联机日志失败：" + ex.Message;
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch
        {
            // 系统没有 .log 关联时退回到打开 logs 目录，保证用户能找到文件。
            try
            {
                PageUi.OpenFolder(Paths.LogsDir);
            }
            catch (Exception ex)
            {
                DiagStatus.Text = "打开联机日志失败：" + ex.Message;
            }
        }
    }

    private void TunnelMethod_Changed(object sender, SelectionChangedEventArgs e)
    {
        // ComboBox 的 IsSelected 会在 InitializeComponent 期间触发，此时 TunnelArgs 尚未赋值
        if (TunnelArgs is null) return;
        if (TunnelMethod.SelectedItem is ComboBoxItem { Tag: string key })
        {
            var preset = TunnelService.Presets.FirstOrDefault(p => p.Key == key);
            if (preset.Name is not null) TunnelArgs.Text = preset.Template;
        }
        // 诊断页的「联机节点」会显示当前选中的组件名称，切换方式后同步一次。
        UpdateTunnelComponentUi();
        if (TunnelMethod.SelectedItem is ComboBoxItem { Tag: string savedKey })
        {
            _store.Settings.TunnelMethod = savedKey;
            _store.Settings.TunnelArgs = TunnelArgs.Text;
            _store.Save();
        }

        // 从陶瓦切到其它方式时，丢弃尚未生效的待开房目标码并清掉等待中的占位状态，避免陶瓦在后台被自动开房。
        if (SelectedTunnelKey() != "terracotta" && _pendingTerracottaRoom is not null)
        {
            ClearRoomState();
            JoinStatus.Text = $"已切换到「{SelectedTunnelName()}」：待用的陶瓦房间码已丢弃，请重新生成。";
        }
    }

    private void PickTunnel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "可执行文件 (*.exe)|*.exe" };
        if (dialog.ShowDialog() == true) TunnelExe.Text = dialog.FileName;
        UpdateTunnelComponentUi();
    }

    /// <summary>按本机是否已安装陶瓦模块刷新「下载陶瓦模块」按钮文案：已就绪显示「重新下载」，否则显示「下载陶瓦模块」。
    /// 已安装但程序路径为空时顺手填入（不改用户已选的联机方式）。</summary>
    private void UpdateTerracottaModuleUi()
    {
        var exe = TerracottaService.FindInstalledExe();
        if (TerracottaDownloadButton is not null)
        {
            TerracottaDownloadButton.Content = exe is null ? "下载陶瓦模块" : "重新下载";
        }
        if (exe is not null && string.IsNullOrWhiteSpace(TunnelExe.Text))
        {
            TunnelExe.Text = exe;
        }
    }

    /// <summary>「下载陶瓦模块」：下载、镜像回退、校验与解压都在 <see cref="TerracottaService"/> 里完成，
    /// 这里只负责状态文本与联机配置。已安装时按钮显示「重新下载」，会强制重下一次；
    /// 失败只更新状态文本，不抛出到 UI。</summary>
    private async void DownloadTerracotta_Click(object sender, RoutedEventArgs e)
    {
        if (TerracottaDownloadButton is not null) TerracottaDownloadButton.IsEnabled = false;
        try
        {
            // Progress 在 UI 线程创建，回调会自动回到 UI 线程再更新文本框。
            var progress = new Progress<string>(text => TunnelStatus.Text = text);
            var redownload = TerracottaService.FindInstalledExe() is not null;
            TunnelStatus.Text = redownload ? "正在准备重新下载陶瓦模块…" : "正在准备下载陶瓦模块…";
            var result = redownload
                ? await TerracottaService.RedownloadAsync(progress)
                : await TerracottaService.EnsureAsync(progress);

            if (!result.Ok)
            {
                TunnelStatus.Text = "陶瓦模块自动下载失败：" + result.Error;
                return;
            }

            // 成功：填入程序路径、选中「陶瓦」预设；参数模板为空时补上预设模板（已有内容不覆盖）。
            TunnelExe.Text = result.ExePath;
            var item = TunnelMethod.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == "terracotta");
            if (item is not null) TunnelMethod.SelectedItem = item;
            var template = TunnelService.Presets.FirstOrDefault(p => p.Key == "terracotta").Template;
            if (string.IsNullOrWhiteSpace(TunnelArgs.Text) && !string.IsNullOrWhiteSpace(template)) TunnelArgs.Text = template;
            UpdateTerracottaModuleUi();
            UpdateTunnelComponentUi();
            TunnelStatus.Text = string.IsNullOrWhiteSpace(result.Version)
                ? "陶瓦模块已就绪：" + result.ExePath
                : $"陶瓦模块已就绪（{result.Version}）：{result.ExePath}";
        }
        catch (Exception ex)
        {
            // 正常情况下 TerracottaService 已统一兜底；这里防止意外异常让 async void 直接崩掉整个应用。
            TunnelStatus.Text = "陶瓦模块自动下载失败：" + ex.Message + "（可在 GitHub Releases / Gitee 手动下载）";
            AppServices.Log("下载陶瓦模块异常：" + ex);
        }
        finally
        {
            if (TerracottaDownloadButton is not null) TerracottaDownloadButton.IsEnabled = true;
        }
    }

    private void ToggleTunnel_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Tunnel.IsRunning)
        {
            AppServices.Tunnel.Stop();
            // 隧道进程已停止，房间随之失效：清空房间码、地址与待用码，避免界面残留旧码。
            ClearRoomState();
            TunnelStatus.Text = "隧道已停止，房间码已清空。";
            JoinStatus.Text = "隧道已停止，房间码已清空。";
            UpdateTunnelComponentUi();
            return;
        }
        StartTunnel_Click(sender, e);
        UpdateTunnelComponentUi();
    }

    private void StartTunnel_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var args = TunnelArgs.Text
                .Replace("{port}", PortForTunnel())
                .Replace("{address}", JoinAddress.Text.Trim())
                .Replace("{code}", RoomCode.Text.Replace("-", ""));
            // 订阅已在构造函数（join 页）里随 Loaded / Unloaded 管理，这里不再重复挂 handler。
            AppServices.Tunnel.Start(TunnelExe.Text.Trim(), args);
            if (IsTerracottaMode() && _pendingTerracottaRoom is not null)
            {
                // 待开房目标码等陶瓦 HTTP 接口就绪（waiting）后由轮询自动 /state/scanning 开房；开好前不显示房间码。
                TunnelStatus.Text = "正在启动陶瓦/等待开房…";
                JoinStatus.Text = "正在启动陶瓦/等待开房…就绪后会自动开房，完成后才显示房间码。";
            }
            else
            {
                TunnelStatus.Text = "隧道已启动。";
            }
        }
        catch (Exception ex)
        {
            TunnelStatus.Text = ex.Message;
        }
        UpdateTunnelComponentUi();
    }

    private static string PortForTunnel() => "25565";

    /* ---------------- 陶瓦房间码自动读取 ---------------- */

    /// <summary>开始轮询陶瓦本地 API（ReadPort 找到端口 / 设置了 LCL_TERRACOTTA_PORT 时才会真正请求 /state）。</summary>
    private void StartTerracottaWatch()
    {
        StopTerracottaWatch();
        _terracottaWatchCts = new CancellationTokenSource();
        _ = WatchTerracottaAsync(_terracottaWatchCts.Token);
    }

    private void StopTerracottaWatch()
    {
        try { _terracottaWatchCts?.Cancel(); } catch { /* ignore */ }
        _terracottaWatchCts?.Dispose();
        _terracottaWatchCts = null;
    }

    private async Task WatchTerracottaAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (TerracottaBridge.ReadPort() is int port)
                {
                    var state = await TerracottaBridge.GetStateAsync(port, ct).ConfigureAwait(false);
                    if (state is not null && !ct.IsCancellationRequested)
                    {
                        _ = Dispatcher.BeginInvoke(new Action(() => ApplyTerracottaState(state)));
                    }
                }
                else if (!ct.IsCancellationRequested)
                {
                    // 陶瓦未运行 / 锁文件消失：若界面还残留陶瓦房间码（且没有待用码），清空它；待用码保留等待陶瓦启动。
                    _ = Dispatcher.BeginInvoke(new Action(HandleTerracottaUnavailable));
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                /* 陶瓦未运行 / 接口暂不可用时静默重试 */
            }

            try
            {
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }
            catch
            {
                return;
            }
        }
    }

    /// <summary>
    /// 把陶瓦状态里的房间码 / 加入地址同步到界面，并处理待开房目标码的自动开房与关房后的清空。
    /// 陶瓦模式下只有 host-ok（开房完成）或 guest-*（加入方）才把 state.Room 显示到 RoomCode；
    /// host-starting / host-scanning / waiting 期间保持隐藏并显示「正在启动陶瓦/等待开房…」。
    /// </summary>
    private void ApplyTerracottaState(TerracottaRoomState state)
    {
        if (!IsLoaded) return;
        // 生成 / 关闭 / 自动开房请求进行中：暂不回写界面，避免旧状态把刚生成的房间码冲掉。
        if (_terracottaRoomOpInFlight) return;

        var previousState = _lastTerracottaState;
        _lastTerracottaState = state.State;
        var stateRoom = string.IsNullOrWhiteSpace(state.Room) ? null : state.Room.Trim();
        var isGuestState = state.State.StartsWith("guest", StringComparison.Ordinal);
        var isHostOk = state.State == "host-ok";

        // exception：清空房间码 / 目标码（非陶瓦模式只清理仍属于陶瓦的房间码，保留本地 6 位码）。
        if (state.State == "exception")
        {
            var wasPending = _pendingTerracottaRoom is not null;
            var hadDisplayedRoom = _lastTerracottaRoom is not null || HasRoomCode();
            var clear = ShouldClearRoomForTerracottaState();
            if (clear)
            {
                ClearRoomState();
                _lastTerracottaState = state.State;
            }
            TunnelStatus.Text = "陶瓦连接异常（房间已关闭 / 网络中断），请查看陶瓦日志。";
            if (clear && (wasPending || hadDisplayedRoom))
            {
                JoinStatus.Text = wasPending
                    ? "陶瓦开房失败，房间码已清空；请查看陶瓦日志后重试。"
                    : "陶瓦房间已关闭，房间码已清空。";
            }
            return;
        }

        var pending = _pendingTerracottaRoom;
        var pendingMismatch = false;

        if (pending is not null)
        {
            if (stateRoom is not null)
            {
                var sameAsPending = string.Equals(stateRoom, pending, StringComparison.OrdinalIgnoreCase);
                if (isHostOk)
                {
                    // 开房完成：目标码转正；若陶瓦返回的房间码与生成的不同，以 state.Room 为准。
                    _pendingTerracottaRoom = null;
                    _terracottaHostSubmitted = false;
                    pendingMismatch = !sameAsPending;
                }
                else if (isGuestState)
                {
                    // 陶瓦被外部切到加入方：丢弃目标码，按实际 guest 状态同步。
                    _pendingTerracottaRoom = null;
                    _terracottaHostSubmitted = false;
                    JoinStatus.Text = "陶瓦当前为加入房间状态，已按陶瓦实际状态同步。";
                }
                else
                {
                    // host-starting / host-scanning / waiting 等过渡：房间码仍隐藏；若已回到 waiting 则重试开房。
                    ShowTerracottaOpeningState(state.State);
                    if (state.State == "waiting") TryAutoHostPendingTerracotta(pending);
                    return;
                }
            }
            else
            {
                switch (state.State)
                {
                    case "waiting":
                        // 陶瓦在待机且还有目标码：说明房间还没建起来；保持隐藏并自动开房。
                        // 刚提交过请求时先等几秒让陶瓦进入 host-scanning，避免每轮轮询重复请求。
                        ShowTerracottaOpeningState(state.State);
                        TryAutoHostPendingTerracotta(pending);
                        return;
                    case "host-scanning":
                    case "host-starting":
                        // 等待房主进入存档并对局域网开放；保持隐藏，下一次轮询会进入 host-ok。
                        ShowTerracottaOpeningState(state.State);
                        return;
                    default:
                        // guest-* 等尚无 room 的过渡状态：保留目标码并保持隐藏，等下一次轮询。
                        ShowTerracottaOpeningState(state.State);
                        return;
                }
            }
        }

        // 只有 host-ok（开房完成）或 guest-*（加入方）才显示 state.Room；
        // host-starting / host-scanning 等开房过渡状态即使带了 room 也保持隐藏，等 host-ok 再显示。
        var canShowRoom = stateRoom is not null && (isHostOk || isGuestState);
        if (!canShowRoom)
        {
            if (state.State is "host-scanning" or "host-starting")
            {
                // 外部 / 没有目标码时陶瓦开始开房：同样隐藏并显示进度，等 host-ok 再显示。
                ShowTerracottaOpeningState(state.State);
                return;
            }
            // waiting / 无 room / 其它不显示 room 的状态：清空房间码 / 地址，保证关闭房间后界面不残留旧码。
            // （waiting 偶尔仍带旧 room，同样按待机处理，不显示也不当作正在开房。）
            if (ShouldClearRoomForTerracottaState())
            {
                var hadTerracottaRoom = _lastTerracottaRoom is not null;
                var hadRoom = hadTerracottaRoom || HasRoomCode();
                ClearRoomState();
                _lastTerracottaState = state.State;
                if (hadRoom && state.State == "waiting")
                {
                    JoinStatus.Text = "陶瓦已回到待机，房间码已清空。";
                    if (hadTerracottaRoom) TunnelStatus.Text = "陶瓦已回到待机，房间已关闭。";
                }
            }
            return;
        }

        // 到这里 stateRoom 一定非空，且是 host-ok 或 guest-*。
        if (!string.Equals(_lastTerracottaRoom, stateRoom, StringComparison.OrdinalIgnoreCase))
        {
            _lastTerracottaRoom = stateRoom;
            RoomCode.Text = stateRoom;
            if (state.State.StartsWith("host", StringComparison.Ordinal))
            {
                RoomAddress.Text = $"{LocalAddress()}:{PortForTunnel()}";
            }
            else if (isGuestState)
            {
                // 作为加入方时本机不是房主，不保留上一间房的本机地址。
                RoomAddress.Text = "";
            }
            JoinStatus.Text = state.State switch
            {
                "host-ok" => pendingMismatch
                    ? "陶瓦实际开出的房间码与生成的不同，已按陶瓦返回的房间码显示。"
                    : "已从陶瓦读取房间码，发给朋友即可。",
                "guest-ok" => "已加入陶瓦房间。",
                _ => "已从陶瓦读取房间码：" + stateRoom,
            };
            InteropStatus.Text = "已自动读取陶瓦房间码：" + stateRoom;
        }
        else if (state.State.StartsWith("host", StringComparison.Ordinal)
                 && RoomAddress.Text.Length == 0)
        {
            // 重复轮询到同一个 host 房间时补回本机地址（例如本机地址被清空过）。
            RoomAddress.Text = $"{LocalAddress()}:{PortForTunnel()}";
        }

        if (state.State == "guest-ok" && !string.IsNullOrWhiteSpace(state.Url))
        {
            var url = state.Url.Contains(':') ? state.Url : state.Url + ":25565";
            if (!string.Equals(JoinAddress.Text, url, StringComparison.Ordinal)) SetAutoJoinAddress(url);
            JoinStatus.Text = "陶瓦已连接，可直接点「加入」：" + url;
        }
        else if (isHostOk
                 && previousState != "host-ok"
                 && stateRoom is not null)
        {
            // 房间刚就绪：更新提示（重复轮询到 host-ok 时不再覆盖用户看到的复制结果）。
            TunnelStatus.Text = "陶瓦房间已就绪，朋友用同一房间码即可加入。";
            JoinStatus.Text = pendingMismatch
                ? "陶瓦实际开出的房间码与生成的不同，已按陶瓦返回的房间码显示；点「复制邀请」发给朋友即可。"
                : "陶瓦房间已就绪，点「复制邀请」发给朋友即可。";
        }
    }

    /// <summary>
    /// 陶瓦开房过渡态（host-starting / host-scanning / waiting 等）：隐藏旧房间码、保持占位，
    /// 并在房间码下方与状态文本里明确提示「正在启动陶瓦/等待开房…」；不触碰待开房目标码。
    /// </summary>
    private void ShowTerracottaOpeningState(string stateName)
    {
        // 非陶瓦方式下不展示陶瓦开房进度，避免覆盖 / 清空界面上的本地 6 位房间码。
        if (!IsTerracottaMode()) return;
        RoomCode.Text = RoomCodePlaceholder;
        RoomAddress.Text = "正在启动陶瓦/等待开房…";
        _lastTerracottaRoom = null;
        ResetAutoJoinAddress();
        var scanning = stateName == "host-scanning";
        JoinStatus.Text = scanning
            ? "正在启动陶瓦/等待开房…请进入存档并对局域网开放世界；开好房后会自动显示房间码。"
            : "正在启动陶瓦/等待开房…房间开好后会自动显示房间码。";
        TunnelStatus.Text = scanning
            ? "正在启动陶瓦/等待开房…陶瓦正在扫描本机 Minecraft 端口；进入存档并对局域网开放后会自动建房。"
            : "正在启动陶瓦/等待开房…";
    }

    /// <summary>陶瓦处于 waiting 且还有未完成的目标码时自动开房；刚提交过请求时先等 5 秒，避免每轮轮询重复提交。</summary>
    private void TryAutoHostPendingTerracotta(string pending)
    {
        if (!IsPendingTerracottaCode(pending)) return;
        if (_terracottaHostSubmitted && (DateTime.UtcNow - _terracottaHostSubmittedAt).TotalSeconds < 5) return;
        _ = AutoHostPendingTerracottaAsync(pending);
    }

    /// <summary>
    /// 轮询读不到陶瓦端口（陶瓦未运行 / 已退出）时：保留待用房间码等待陶瓦启动；
    /// 没有待用码但界面还残留陶瓦房间码时清空它，避免进程退出后仍显示一个不存在的房间。
    /// </summary>
    private void HandleTerracottaUnavailable()
    {
        if (!IsLoaded || _terracottaRoomOpInFlight) return;
        if (_pendingTerracottaRoom is not null) return;
        if (!ShouldClearRoomForTerracottaState()) return;
        var hadRoom = _lastTerracottaRoom is not null || HasRoomCode();
        if (!hadRoom)
        {
            // 即使界面没有显示房间码（例如外部开房过渡中陶瓦退出），也清掉残留状态，避免复制邀请误以为还在开房。
            _lastTerracottaState = null;
            return;
        }
        ClearRoomState();
        JoinStatus.Text = "陶瓦未运行，旧房间码已清空；启动陶瓦后可重新生成。";
    }

    private bool IsTerracottaMode() => SelectedTunnelKey() == "terracotta";

    /// <summary>陶瓦开房时使用的玩家显示名：优先当前账户名；没有账户时留空（陶瓦会显示匿名房主）。</summary>
    private string TerracottaPlayerName()
        => _store.ActiveAccount?.Name?.Trim() ?? "";

    /// <summary>当前启动版本的「版本 · 加载器（· 模组数）」展示文本。</summary>
    private string CurrentVersionLoaderText()
    {
        var instance = _store.ActiveInstance;
        if (instance is null) return "未选择版本";
        return string.IsNullOrWhiteSpace(instance.Version)
            ? PageUi.LoaderLabel(instance.Loader)
            : $"{instance.Version} · {PageUi.LoaderLabel(instance.Loader)}"
              + (instance.ModCount > 0 ? $" · {instance.ModCount} 个模组" : "");
    }

    /// <summary>
    /// 生成陶瓦邀请文案（纯文本拼装，便于自检）：包含合法房间码、版本 / 加载器与 PCL2 / HMCL / Lively Craft 的加入步骤；
    /// 房间尚未就绪时额外提示等房主开好房再加入，并可选附带同一局域网备用地址。
    /// </summary>
    internal static string BuildTerracottaInviteText(string roomCode, string version, string? localAddress, bool roomReady)
    {
        var lines = new List<string>
        {
            "【陶瓦联机邀请 · Lively Craft】",
            $"房间码：{roomCode}",
            $"版本/加载器：{version}",
            "加入方式：",
            "1. PCL2 / HMCL：在「陶瓦联机」里填入同一房间码并启动陶瓦；",
            "2. Lively Craft：把「联机方式」选为「陶瓦」，将房间码粘贴到「加入朋友的房间」后点「加入」；",
            "3. 选择与房主相同的版本 / 加载器（模组尽量一致）后进入游戏；",
            "4. 陶瓦连接成功后，在「多人游戏」里进入房间；Lively Craft 会在连接成功后填入直连地址，再点一次「加入」即可启动。",
            roomReady
                ? "房间状态：房主已开好房，可以直接加入。"
                : "房间状态：等待房主开好房，请稍等片刻再加入。",
        };
        if (!string.IsNullOrWhiteSpace(localAddress)) lines.Add($"同一局域网备用地址：{localAddress}");
        lines.Add("提示：房主需要先在游戏里对局域网开放世界，并保持陶瓦运行。");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// 复制邀请 / 房间信息前确保有「已经由陶瓦返回并显示」的真实房间码（host-ok / guest-*）：
    /// 已显示就复用；否则自动触发生成 / 自动启动陶瓦并等待约 12 秒。绝不返回生成码或待开房目标码。
    /// 返回的 Message 是给用户的具体原因（缺程序 / 等待超时提示「房间尚未开好，请稍候」等）。
    /// </summary>
    private async Task<(string? Code, string? Message)> EnsureTerracottaInviteCodeAsync()
    {
        if (GetDisplayedTerracottaRoomCode() is { } displayed) return (displayed, null);

        if (_pendingTerracottaRoom is null)
        {
            // 陶瓦已在外部 / 自己发起开房或加入（host-starting / host-scanning / guest-*）：不要重新生成去重置它，
            // 直接等待当前流程到 host-ok / guest-* 并显示真实房间码。
            var reachable = TerracottaBridge.ReadPort() is not null || AppServices.Tunnel.IsRunning;
            var externalOpening = reachable
                                  && (_lastTerracottaState is "host-starting" or "host-scanning"
                                      || _lastTerracottaState?.StartsWith("guest", StringComparison.Ordinal) == true);
            if (!externalOpening)
            {
                var (started, error) = await GenerateTerracottaRoomAsync();
                if (!started)
                {
                    // 缺程序 / 自动启动失败 / 正在同步：目标码即使保留也不复制，直接给出明确提示。
                    return (null, error ?? "还没有可用的陶瓦房间码：请先点「生成房间码」，或检查陶瓦是否正常运行。");
                }
            }
        }
        else if (!AppServices.Tunnel.IsRunning && TerracottaBridge.ReadPort() is null)
        {
            // 已有目标码但陶瓦没在跑（例如上次自动启动失败后用户补了程序）：再尝试自动启动一次。
            if (!AutoStartTunnelForRoom(out var autoStartError))
            {
                return (null, autoStartError);
            }
        }

        var (code, aborted) = await WaitForTerracottaRoomReadyAsync();
        if (code is not null) return (code, null);
        // 被关闭房间 / 异常 / 切换方式中止时不覆盖已有状态；只有纯等待超时才提示「房间尚未开好」。
        return aborted
            ? (null, null)
            : (null, "房间尚未开好，请稍候；陶瓦完成开房后会自动显示房间码，再点一次即可复制。");
    }

    /// <summary>
    /// 等待陶瓦真正开好房并显示真实房间码（host-ok / guest-*），最多等 12 秒；
    /// 期间轮询会持续更新界面，复制操作绝不读取生成码 / 待开房目标码。
    /// </summary>
    private async Task<(string? Code, bool Aborted)> WaitForTerracottaRoomReadyAsync()
    {
        var deadline = DateTime.UtcNow + TerracottaRoomReadyTimeout;
        JoinStatus.Text = "正在启动陶瓦/等待开房…房间开好后会自动复制。";
        while (DateTime.UtcNow < deadline)
        {
            if (GetDisplayedTerracottaRoomCode() is { } ready) return (ready, false);
            // 目标码已被清空（关房 / 异常 / 切换到其它方式）且没有显示合法码：不必继续空等。
            // 但陶瓦外部正在开房 / 加入（没有目标码、房间码尚未显示）时继续等到 host-ok / guest-* 或超时。
            var externalOpening = _pendingTerracottaRoom is null && !HasRoomCode()
                                  && (_lastTerracottaState is "host-starting" or "host-scanning"
                                      || _lastTerracottaState?.StartsWith("guest", StringComparison.Ordinal) == true);
            if (_pendingTerracottaRoom is null && !HasRoomCode() && !externalOpening) return (null, true);
            await Task.Delay(250);
        }
        return (GetDisplayedTerracottaRoomCode(), false);
    }

    /// <summary>
    /// 界面当前显示的、由陶瓦返回的真实房间码（host-ok 或 guest-* 状态）；生成码 / 待开房目标码不算，
    /// host-starting / host-scanning 期间也保持隐藏。复制邀请 / 房间信息只允许使用这里的房间码。
    /// </summary>
    private string? GetDisplayedTerracottaRoomCode()
    {
        if (_pendingTerracottaRoom is not null) return null;
        var code = RoomCode.Text.Trim();
        if (!TerracottaRoomCode.IsValid(code)) return null;
        if (_lastTerracottaRoom is null
            || !string.Equals(_lastTerracottaRoom, code, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var isRealState = _lastTerracottaState == "host-ok"
                          || _lastTerracottaState?.StartsWith("guest", StringComparison.Ordinal) == true;
        return isRealState ? code : null;
    }

    /// <summary>「复制邀请」的陶瓦分支：必须等陶瓦返回的真实房间码（host-ok / guest-*）显示后才复制；未就绪时提示「房间尚未开好，请稍候」。</summary>
    private async Task CopyTerracottaInviteAsync()
    {
        var (code, error) = await EnsureTerracottaInviteCodeAsync();
        if (code is null)
        {
            if (error is not null) JoinStatus.Text = error;
            else if (JoinStatus.Text.StartsWith("正在启动陶瓦", StringComparison.Ordinal))
            {
                JoinStatus.Text = "房间尚未开好，请稍候；陶瓦完成开房后再点一次即可复制。";
            }
            return;
        }

        var hostReady = IsCurrentTerracottaRoomReady();
        var ready = hostReady || IsCurrentTerracottaRoomJoinable();
        var text = BuildTerracottaInviteText(
            code,
            CurrentVersionLoaderText(),
            hostReady ? $"{LocalAddress()}:{PortForTunnel()}" : null,
            ready);
        try
        {
            Clipboard.SetText(text);
            JoinStatus.Text = ready
                ? "陶瓦联机邀请已复制（含房间码、版本 / 加载器与加入说明），发给朋友即可。"
                : "邀请已复制（房间码来自陶瓦当前状态）；等陶瓦完全就绪后再让朋友加入。";
            InteropStatus.Text = "已复制陶瓦联机邀请：PCL2 / HMCL / Lively Craft 填同一房间码即可加入。";
        }
        catch (Exception ex)
        {
            JoinStatus.Text = "复制失败：" + ex.Message;
        }
    }

    /// <summary>待开房目标码是否仍是当前这个（用户可能在请求期间关闭房间 / 停止隧道）。</summary>
    private bool IsPendingTerracottaCode(string code)
        => string.Equals(_pendingTerracottaRoom, code, StringComparison.Ordinal);

    /// <summary>
    /// 非陶瓦模式的本地 6 位房间码：已有合法本地码就复用，否则生成一个并同步本机地址 / 自动填入加入地址。
    /// 用于复制邀请 / 复制房间信息时的兜底；陶瓦房间码不会被当作本地码复用。
    /// </summary>
    private string EnsureLocalRoomCode()
    {
        var current = RoomCode.Text.Trim();
        if (IsLocalRoomCode(current)) return current;
        var code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var formatted = $"{code[..3]}-{code[3..]}";
        RoomCode.Text = formatted;
        var address = $"{LocalAddress()}:{PortForTunnel()}";
        RoomAddress.Text = address;
        SetAutoJoinAddress(address);
        return formatted;
    }

    /// <summary>是否为本地 6 位房间码格式（XXX-XXX，十六进制大写，例如 A1B-2C3）；陶瓦房间码与占位符都不算。</summary>
    private static bool IsLocalRoomCode(string? code)
    {
        if (code is null || code.Length != 7 || code[3] != '-') return false;
        for (var i = 0; i < code.Length; i++)
        {
            if (i == 3) continue;
            var c = code[i];
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))) return false;
        }
        return true;
    }

    /// <summary>
    /// 生成房间码 / 复制邀请 / 复制房间信息时自动启动隧道：
    /// - 已在运行（陶瓦模式还包括已有本地 HTTP 端口 / QA mock）时不重复启动；
    /// - 陶瓦模式优先已配置的 TunnelExe（为空则 TerracottaService.FindInstalledExe），仍没有可执行文件时明确提示下载 / 配置；
    /// - 非陶瓦模式缺程序路径、文件不存在，或程序路径仍是陶瓦模块时明确提示选择程序 / 打开下载页。
    /// </summary>
    private bool AutoStartTunnelForRoom(out string failureMessage)
    {
        failureMessage = "";
        if (AppServices.Tunnel.IsRunning) return true;
        var terracotta = IsTerracottaMode();
        // 陶瓦已有本地 HTTP 端口（外部启动 / QA mock）：视为已在运行，不再启动第二个进程。
        if (terracotta && TerracottaBridge.ReadPort() is not null) return true;

        var exe = TunnelExe.Text.Trim();
        if (terracotta && string.IsNullOrWhiteSpace(exe))
        {
            exe = TerracottaService.FindInstalledExe() ?? "";
            if (exe.Length > 0) TunnelExe.Text = exe; // 写入配置并刷新组件状态
        }

        if (string.IsNullOrWhiteSpace(exe))
        {
            failureMessage = terracotta
                ? "还没有陶瓦模块：请先点「下载陶瓦模块」，或在「程序路径」里选择陶瓦程序后再试。"
                : $"还没有配置{SelectedTunnelName()}程序：请先在「程序路径」里选择可执行文件，或点「打开下载页」获取后再试。";
            TunnelStatus.Text = failureMessage;
            return false;
        }

        if (terracotta
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(TerracottaBridge.PortOverrideVariable)))
        {
            // QA / 自检安全阀：设置了 LCL_TERRACOTTA_PORT（例如 off 模拟未运行）时不启动本机真实陶瓦，
            // 避免测试误碰正在运行的真实陶瓦；QA 要验证自动启动时请把程序路径指向测试用 exe。
            var realModule = TerracottaService.FindInstalledExe();
            if (realModule is not null
                && string.Equals(exe, realModule, StringComparison.OrdinalIgnoreCase))
            {
                failureMessage = $"当前设置了 {TerracottaBridge.PortOverrideVariable}（QA 模拟陶瓦未运行）：已跳过自动启动本机真实陶瓦；请把「程序路径」指向测试用程序，或把 mock 端口设为可用地址后再试。";
                TunnelStatus.Text = failureMessage;
                return false;
            }
        }

        if (!terracotta)
        {
            // 联机页会在程序路径为空时自动填入陶瓦模块路径；非陶瓦方式不能把这个路径当作 FRP / VoxLink 启动。
            var installedTerracotta = TerracottaService.FindInstalledExe();
            if (installedTerracotta is not null
                && string.Equals(exe, installedTerracotta, StringComparison.OrdinalIgnoreCase))
            {
                failureMessage = $"当前「{SelectedTunnelName()}」的程序路径仍是陶瓦模块（{Path.GetFileName(exe)}）；请先在「程序路径」里选择{SelectedTunnelName()}程序，或点「打开下载页」获取后再试。";
                TunnelStatus.Text = failureMessage;
                return false;
            }
        }

        if (!File.Exists(exe))
        {
            failureMessage = terracotta
                ? $"找不到陶瓦程序：{exe}；请重新选择程序路径，或点「下载陶瓦模块」。"
                : $"找不到{SelectedTunnelName()}程序：{exe}；请重新选择程序路径，或点「打开下载页」获取。";
            TunnelStatus.Text = failureMessage;
            return false;
        }

        var codeForArgs = terracotta
            ? (_pendingTerracottaRoom ?? "").Replace("-", "")
            : RoomCode.Text.Replace("-", "");
        var args = TunnelArgs.Text
            .Replace("{port}", PortForTunnel())
            .Replace("{address}", JoinAddress.Text.Trim())
            .Replace("{code}", codeForArgs);
        try
        {
            if (!AppServices.Tunnel.Start(exe, args)) return true; // 已被其它路径启动：不重复启动
        }
        catch (Exception ex)
        {
            failureMessage = "自动启动隧道失败：" + ex.Message;
            TunnelStatus.Text = failureMessage;
            return false;
        }
        UpdateTunnelComponentUi();
        return true;
    }

    /// <summary>
    /// 陶瓦模式「生成房间码」：
    /// 1) 本地生成合法陶瓦房间码作为「待开房目标码」，但先不显示（清空旧码 / 占位）；只有 host-ok 才显示 state.Room；
    /// 2) 陶瓦未运行（无端口且隧道未运行）时自动启动：优先已配置的 TunnelExe，为空则 TerracottaService.FindInstalledExe；
    /// 3) 陶瓦在运行（ReadPort 找到端口）时读取 /state：不在 waiting 就先 /state/ide 重置，再 /state/scanning?room=... 开房；
    /// 4) 陶瓦未运行 / 暂时连不上时保留目标码，轮询看到 waiting 后由 <see cref="AutoHostPendingTerracottaAsync"/> 自动开房。
    /// 返回 false 表示未进入等待（并发中 / 自动启动失败）；此时仍可能保留目标码等待用户手动启动陶瓦。
    /// </summary>
    private async Task<(bool Started, string? Error)> GenerateTerracottaRoomAsync()
    {
        if (_terracottaRoomOpInFlight)
        {
            const string busy = "正在与陶瓦同步房间状态，请稍候再试。";
            JoinStatus.Text = busy;
            return (false, busy);
        }

        _terracottaRoomOpInFlight = true;
        try
        {
            var code = TerracottaRoomCode.Generate();
            _pendingTerracottaRoom = code;
            _terracottaHostSubmitted = false;
            _terracottaHostSubmittedAt = default;
            _lastTerracottaRoom = null;
            _lastTerracottaState = null;
            ResetAutoJoinAddress();
            // 先隐藏旧码 / 不显示生成码：房间码要等陶瓦 host-ok 完成开房后才显示。
            RoomCode.Text = RoomCodePlaceholder;
            RoomAddress.Text = "正在启动陶瓦/等待开房…";
            JoinStatus.Text = "正在启动陶瓦/等待开房…房间开好后会自动显示房间码。";
            InteropStatus.Text = "正在启动陶瓦并等待开房；房间码会在陶瓦完成开房后显示。";
            TunnelStatus.Text = "正在启动陶瓦/等待开房…";

            // 默认自动启动隧道：陶瓦已有本地端口（含 QA mock / 外部启动）或隧道进程已运行时不再重复启动。
            if (TerracottaBridge.ReadPort() is null && !AppServices.Tunnel.IsRunning)
            {
                if (!AutoStartTunnelForRoom(out var startError))
                {
                    // 目标码保留（不显示）：用户补好程序 / 下载模块后手动启动陶瓦，轮询仍会自动开房。
                    JoinStatus.Text = startError;
                    return (false, startError);
                }
            }

            if (TerracottaBridge.ReadPort() is not int port)
            {
                // 陶瓦未运行 / 刚启动尚未写端口：保留目标码，轮询读不到端口时不会清它；就绪后自动开房。
                JoinStatus.Text = AppServices.Tunnel.IsRunning
                    ? "正在启动陶瓦/等待开房…陶瓦就绪后会自动开房，完成后才显示房间码；若当前运行的是其它联机组件，请先停止隧道再试。"
                    : "正在启动陶瓦/等待开房…";
                return (true, null);
            }

            var state = await TerracottaBridge.GetStateAsync(port);
            if (!IsPendingTerracottaCode(code)) return (true, null); // 请求期间用户已关闭房间 / 停止隧道
            if (state is null)
            {
                // 端口存在但接口暂时不可用（陶瓦可能还在启动）：保留目标码，轮询会继续尝试。
                JoinStatus.Text = "正在启动陶瓦/等待开房…暂时连不上陶瓦本地接口，就绪后会自动开房。";
                return (true, null);
            }

            if (!string.Equals(state.State, "waiting", StringComparison.Ordinal))
            {
                // 陶瓦正在别的房间 / 异常 / 加入状态：先重置为 waiting，才能用指定房间码重新开房。
                var resetOk = await TerracottaBridge.ResetToWaitingAsync(port);
                if (!IsPendingTerracottaCode(code)) return (true, null);
                if (!resetOk)
                {
                    JoinStatus.Text = "重置陶瓦房间失败（/state/ide 无响应）；将自动重试，也可在陶瓦里返回主页后再点「生成房间码」。";
                    return (true, null);
                }
            }

            if (!IsPendingTerracottaCode(code)) return (true, null);
            var hosted = await TerracottaBridge.StartHostingAsync(port, code, TerracottaPlayerName());
            if (!IsPendingTerracottaCode(code)) return (true, null);
            if (!hosted)
            {
                JoinStatus.Text = "陶瓦开房请求失败；陶瓦回到待机后会自动重试，开好房后才会显示房间码。";
                return (true, null);
            }

            _terracottaHostSubmitted = true;
            _terracottaHostSubmittedAt = DateTime.UtcNow;
            JoinStatus.Text = "正在启动陶瓦/等待开房…进入存档并对局域网开放世界后会自动开房。";
            InteropStatus.Text = "已请求陶瓦开房；房间码会在陶瓦完成开房后自动显示。";
            TunnelStatus.Text = "正在启动陶瓦/等待开房…进入存档并对局域网开放后会自动建房。";
            return (true, null);
        }
        finally
        {
            _terracottaRoomOpInFlight = false;
        }
    }

    /// <summary>轮询发现陶瓦处于 waiting 且有（尚未提交的）待开房目标码时，自动调用 /state/scanning 用它开房。</summary>
    private async Task AutoHostPendingTerracottaAsync(string code)
    {
        if (_terracottaRoomOpInFlight) return;
        if (!IsPendingTerracottaCode(code)) return;
        _terracottaRoomOpInFlight = true;
        try
        {
            if (TerracottaBridge.ReadPort() is not int port) return;
            var state = await TerracottaBridge.GetStateAsync(port);
            if (state is null || !IsPendingTerracottaCode(code)) return;
            if (!string.Equals(state.State, "waiting", StringComparison.Ordinal)) return;

            var hosted = await TerracottaBridge.StartHostingAsync(port, code, TerracottaPlayerName());
            if (!hosted || !IsPendingTerracottaCode(code)) return;

            _terracottaHostSubmitted = true;
            _terracottaHostSubmittedAt = DateTime.UtcNow;
            // 房间码仍隐藏：等 host-ok 再由 ApplyTerracottaState 显示 state.Room。
            TunnelStatus.Text = "正在启动陶瓦/等待开房…进入存档并对局域网开放后会自动建房。";
            JoinStatus.Text = "正在启动陶瓦/等待开房…进入存档并对局域网开放世界即可。";
        }
        catch (Exception ex)
        {
            AppServices.Log("陶瓦自动开房失败：" + ex.Message);
        }
        finally
        {
            _terracottaRoomOpInFlight = false;
        }
    }

    /// <summary>界面上的陶瓦房间码是否已经由陶瓦确认开好（host-ok 且与当前显示的码一致）。</summary>
    private bool IsCurrentTerracottaRoomReady()
    {
        if (_pendingTerracottaRoom is not null) return false;
        var code = RoomCode.Text.Trim();
        if (!TerracottaRoomCode.IsValid(code)) return false;
        return _lastTerracottaRoom is not null
               && string.Equals(_lastTerracottaRoom, code, StringComparison.OrdinalIgnoreCase)
               && string.Equals(_lastTerracottaState, "host-ok", StringComparison.Ordinal);
    }

    /// <summary>
    /// 界面上的陶瓦房间码是否已经可以直接加入：自己是房主且 host-ok，或作为加入方已 guest-ok（房主的房间已开好）。
    /// 用于复制邀请 / 房间信息时判断是否还需要提示「等房主开好房」。
    /// </summary>
    private bool IsCurrentTerracottaRoomJoinable()
    {
        if (IsCurrentTerracottaRoomReady()) return true;
        if (_pendingTerracottaRoom is not null) return false;
        var code = RoomCode.Text.Trim();
        return _lastTerracottaRoom is not null
               && string.Equals(_lastTerracottaRoom, code, StringComparison.OrdinalIgnoreCase)
               && string.Equals(_lastTerracottaState, "guest-ok", StringComparison.Ordinal);
    }

    /// <summary>界面上是否显示着非占位的房间码。</summary>
    private bool HasRoomCode()
    {
        var code = RoomCode.Text.Trim();
        return code.Length > 0 && code != RoomCodePlaceholder && !code.Contains('—');
    }

    /// <summary>
    /// 陶瓦状态回到 waiting / exception 或没有 room 时是否应清空当前房间码：
    /// 陶瓦方式下总是清空；非陶瓦方式下只清理仍属于陶瓦的房间码，避免误清本地 6 位房间码。
    /// </summary>
    private bool ShouldClearRoomForTerracottaState()
    {
        if (IsTerracottaMode()) return true;
        var code = RoomCode.Text.Trim();
        if (!HasRoomCode()) return true;
        if (_lastTerracottaRoom is not null
            && string.Equals(code, _lastTerracottaRoom, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return TerracottaRoomCode.IsValid(code);
    }

    /// <summary>清空房间码、本机地址、待用码与自动填入的加入地址；不动联机方式 / 组件配置。</summary>
    private void ClearRoomState()
    {
        RoomCode.Text = RoomCodePlaceholder;
        RoomAddress.Text = "";
        _pendingTerracottaRoom = null;
        _terracottaHostSubmitted = false;
        _terracottaHostSubmittedAt = default;
        _lastTerracottaRoom = null;
        _lastTerracottaState = null;
        ResetAutoJoinAddress();
    }

    /// <summary>自动填入「加入地址」并记住它；只有仍是该自动值时清理才会恢复默认，不覆盖用户手动输入。</summary>
    private void SetAutoJoinAddress(string address)
    {
        JoinAddress.Text = address;
        _autoJoinAddress = address;
    }

    private void ResetAutoJoinAddress()
    {
        var auto = _autoJoinAddress;
        _autoJoinAddress = null;
        if (auto is not null && string.Equals(JoinAddress.Text.Trim(), auto, StringComparison.OrdinalIgnoreCase))
        {
            JoinAddress.Text = DefaultJoinAddress;
        }
    }

    private async void JoinRoom_Click(object sender, RoutedEventArgs e)
    {
        var address = JoinAddress.Text.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            JoinStatus.Text = "请输入房间地址或陶瓦房间码。";
            return;
        }

        // 陶瓦房间码（U/XXXX-XXXX-XXXX-XXXX）：走陶瓦 /state/guesting 加入，而不是当作 Minecraft 服务器地址启动。
        // 只认带 U/ 前缀的规范格式，避免把纯字母主机名误判成房间码。
        if (TerracottaRoomCode.IsValid(address) && TerracottaRoomCode.Normalize(address) is { } terracottaRoom)
        {
            if (!IsTerracottaMode())
            {
                JoinStatus.Text = "这是陶瓦房间码：请先把「联机方式」切到「陶瓦」（或点「使用陶瓦房间码」），再点「加入」。";
                return;
            }
            await JoinTerracottaRoomAsync(terracottaRoom);
            return;
        }

        await LaunchAsync(null, address);
    }

    /// <summary>
    /// 用陶瓦房间码加入朋友的房间：陶瓦需在运行且处于 waiting；不在 waiting 时先 /state/ide 重置，
    /// 再调 /state/guesting?room=...。加入成功后由轮询在 guest-ok 时自动填入直连地址，再点「加入」启动游戏。
    /// </summary>
    private async Task JoinTerracottaRoomAsync(string roomCode)
    {
        if (_terracottaRoomOpInFlight)
        {
            JoinStatus.Text = "正在与陶瓦同步房间状态，请稍候再试。";
            return;
        }
        if (TerracottaBridge.ReadPort() is not int port)
        {
            JoinStatus.Text = "还没有运行中的陶瓦：请先启动陶瓦（可在右侧点「启动隧道」），再点「加入」。";
            return;
        }

        _terracottaRoomOpInFlight = true;
        string? launchAddress = null;
        try
        {
            // 加入朋友的房间会离开当前房间：先丢弃待用码 / 旧房间显示，避免加入失败后又被自动开房（也不动输入框里的房间码）。
            ClearRoomState();

            var state = await TerracottaBridge.GetStateAsync(port);
            if (state is null)
            {
                JoinStatus.Text = "暂时连不上陶瓦本地接口，请稍候再试。";
                return;
            }

            if (state.State.StartsWith("guest", StringComparison.Ordinal)
                && string.Equals(state.Room, roomCode, StringComparison.OrdinalIgnoreCase))
            {
                if (state.State == "guest-ok" && !string.IsNullOrWhiteSpace(state.Url))
                {
                    // 已经连上（例如连接期间又点了一次「加入」）：直接填入直连地址并启动游戏。
                    launchAddress = state.Url.Contains(':') ? state.Url : state.Url + ":25565";
                    SetAutoJoinAddress(launchAddress);
                    return;
                }
                JoinStatus.Text = $"陶瓦正在连接房间 {roomCode}，请稍候；连接成功后会自动填入直连地址。";
                return;
            }

            if (!string.Equals(state.State, "waiting", StringComparison.Ordinal))
            {
                // 正在房主 / 其它房间 / 异常状态：先重置为待机，才能以加入方身份加入新房间。
                var resetOk = await TerracottaBridge.ResetToWaitingAsync(port);
                if (!resetOk)
                {
                    JoinStatus.Text = "重置陶瓦房间失败（/state/ide 无响应）；请稍候重试，或在陶瓦里返回主页后再加入。";
                    return;
                }
            }

            var joined = await TerracottaBridge.JoinRoomAsync(port, roomCode, TerracottaPlayerName());
            if (!joined)
            {
                JoinStatus.Text = "陶瓦加入请求失败：请确认房间码正确且陶瓦处于待机后重试。";
                return;
            }
            JoinStatus.Text = $"已请求陶瓦加入房间 {roomCode}；连接成功后会自动填入直连地址，再点「加入」启动游戏。";
            InteropStatus.Text = "正在通过陶瓦加入房间；连接成功后会在「加入地址」填入直连地址。";
        }
        catch (Exception ex)
        {
            AppServices.Log("陶瓦加入房间失败：" + ex.Message);
            JoinStatus.Text = "陶瓦加入房间失败：" + ex.Message;
        }
        finally
        {
            _terracottaRoomOpInFlight = false;
        }

        if (launchAddress is not null)
        {
            JoinStatus.Text = "已通过陶瓦加入房间，正在启动游戏…";
            await LaunchAsync(null, launchAddress);
        }
    }

    private static string LocalAddress()
    {
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            var ip = host.AddressList.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
            return ip?.ToString() ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

/* ---------------- 启动 ---------------- */

    /// <summary>用当前版本启动；存档列表之外的入口（联机等）保持原有行为。</summary>
    private Task LaunchAsync(string? saveName, string? serverAddress)
        => LaunchAsync(null, saveName, serverAddress);

    private async Task LaunchAsync(Instance? target, string? saveName, string? serverAddress)
    {
        if (_launching) return;
        var instance = target ?? _store.ActiveInstance;
        var account = _store.ActiveAccount;
        if (instance is null)
        {
            SetStatus("还没有版本，请先在「版本」里创建一个。");
            return;
        }
        if (account is null)
        {
            // 没有账户时弹出「添加账户」，添加成功后继续启动
            account = await AccountPrompt.EnsureAccountAsync(_store, Window.GetWindow(this));
            if (account is null)
            {
                SetStatus("已取消启动：未添加账户。");
                return;
            }
        }

        _launching = true;
        try
        {
            SetStatus(saveName is null ? "正在启动游戏…" : $"正在启动存档「{saveName}」…");
            var progress = new Progress<LaunchProgress>(p => SetStatus($"{p.Detail} {(p.Percent > 0 ? $"{p.Percent:0}%" : "")}"));
            // saveName 是存档目录名：1.20+ 通过 --quickPlaySingleplayer 直接进入该世界
            var result = await AppServices.Launcher.LaunchAsync(instance, account, serverAddress, progress, saveName);
            if (result.Ok)
            {
                SetStatus("游戏已启动");
            }
            else if (result.NeedsLogin)
            {
                SetStatus("登录已过期，请在「账户」页重新登录。");
            }
            else if (result.NeedsJava)
            {
                SetStatus(result.Error ?? "需要安装或切换 Java。");
                // Java 不满足要求改用主窗口内的模态卡片；等待用户选择后再决定是否跳到设置页。
                if (await JavaMissingView.AskAsync(result.RequiredJava, result.FoundJava, instance?.Name ?? "当前版本"))
                {
                    (Window.GetWindow(this) as MainWindow)?.NavigateTo("settings");
                }
            }
            else
            {
                SetStatus(result.Error ?? "启动失败");
                // 启动失败时给出可操作的错误报告（可能原因 / 建议 / 日志末尾），而不是只看一行状态文本。
                LaunchErrorView.Show(
                    AppServices.Crash.AnalyzeLaunchFailure(instance, result, AppServices.Launcher.RecentLogLines));
            }
        }
        catch (Exception ex)
        {
            SetStatus("启动失败：" + ex.Message);
            AppServices.Log("游戏页启动失败：" + ex);
            var failure = new LaunchResult { Ok = false, Error = "启动失败：" + ex.Message };
            LaunchErrorView.Show(
                AppServices.Crash.AnalyzeLaunchFailure(instance, failure, AppServices.Launcher.RecentLogLines));
        }
        finally
        {
            _launching = false;
        }
    }

    private void SetStatus(string text)
    {
        switch (_sub)
        {
            case "join":
                JoinStatus.Text = text;
                break;
            default:
                SavesEmpty.Visibility = Visibility.Visible;
                SavesEmpty.Text = text;
                break;
        }
    }

    private void LoadBackups()
    {
        _backups.Clear();
        try
        {
            foreach (var instance in _store.Instances)
            {
                var dir = Path.Combine(PageUi.InstanceDir(_store, instance), "backups", "saves");
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.zip"))
                {
                    var info = new FileInfo(file);
                    _backups.Add(new BackupItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Path = file,
                        Detail = $"{instance.Name} · {info.LastWriteTime:yyyy-MM-dd HH:mm} · {info.Length / 1024.0 / 1024.0:0.0} MB",
                        Time = info.LastWriteTime,
                    });
                }
            }
            var ordered = _backups.OrderByDescending(b => b.Time).Take(20).ToList();
            _backups.Clear();
            foreach (var backup in ordered) _backups.Add(backup);
        }
        catch (Exception ex)
        {
            AppServices.Log("读取存档备份失败：" + ex.Message);
        }
        // 有备份时显示标题与列表；没有备份时只显示空态卡片，避免「标题在、内容空」的断裂感。
        var hasBackups = _backups.Count > 0;
        BackupsHeader.Visibility = hasBackups ? Visibility.Visible : Visibility.Collapsed;
        BackupsTitle.Visibility = BackupsHeader.Visibility;
        BackupsEmpty.Visibility = hasBackups ? Visibility.Collapsed : Visibility.Visible;
        BackupsEmptyCard.Visibility = BackupsEmpty.Visibility;
    }

    private void OpenBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BackupItem backup } || !File.Exists(backup.Path)) return;
        try
        {
            // 「打开目录」：在资源管理器里定位备份文件（修改时间 / 体积都能直接看到）
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{backup.Path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开备份失败：" + ex.Message);
        }
    }

    /// <summary>「还原存档」：把备份 zip 解压回它所属版本的 saves 目录，同名文件会被覆盖。</summary>
    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BackupItem backup }) return;
        if (!File.Exists(backup.Path))
        {
            SavesStatus.Text = "备份文件已不存在，已刷新备份列表。";
            LoadBackups();
            return;
        }

        // 备份文件名 = 「世界名-yyyyMMdd-HHmmss」；zip 里是相对世界目录的内容，所以还原目标仍是同名世界目录。
        var targetDir = Path.Combine(BackupOwnerSavesDir(backup.Path), BackupWorldName(backup.Path));
        if (!MessageDialog.Confirm(Window.GetWindow(this), "还原存档",
                $"还原备份「{backup.Name}」会覆盖当前存档目录的同名文件，继续？\n\n目标目录：{targetDir}", "还原", "取消"))
        {
            return;
        }

        SavesStatus.Text = $"正在还原「{backup.Name}」…";
        try
        {
            await Task.Run(() => RestoreBackupZip(backup.Path, targetDir));
            SavesStatus.Text = "已还原存档：" + targetDir;
            LoadSaves();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "还原失败：" + ex.Message;
            AppServices.Log($"还原存档备份失败：{backup.Path}（{ex.Message}）");
        }
    }

    /// <summary>「删除」：确认后删除备份文件并刷新备份列表。</summary>
    private void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BackupItem backup }) return;
        if (!File.Exists(backup.Path))
        {
            LoadBackups();
            return;
        }
        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除备份",
                $"确定删除备份「{backup.Name}」吗？\n删除后无法恢复。", "删除", "取消"))
        {
            return;
        }

        try
        {
            File.Delete(backup.Path);
            SavesStatus.Text = $"已删除备份「{backup.Name}」。";
            LoadBackups();
        }
        catch (Exception ex)
        {
            SavesStatus.Text = "删除失败：" + ex.Message;
        }
    }

    /// <summary>备份文件名的还原用正则：结尾的「-yyyyMMdd-HHmmss」时间戳。</summary>
    private static readonly Regex BackupStampPattern = new(@"-\d{8}-\d{6}$", RegexOptions.Compiled);

    /// <summary>备份 zip 所在版本的 saves 目录（备份固定放在 &lt;版本&gt;\backups\saves 下）。</summary>
    private static string BackupOwnerSavesDir(string backupPath)
    {
        var zipDir = Path.GetDirectoryName(Path.GetFullPath(backupPath)) ?? "";
        var backupsDir = Path.GetDirectoryName(zipDir); // <版本>\backups
        var instanceDir = string.IsNullOrEmpty(backupsDir) ? "" : Path.GetDirectoryName(backupsDir); // <版本>
        return string.IsNullOrEmpty(instanceDir) ? Path.Combine(zipDir, "saves") : Path.Combine(instanceDir, "saves");
    }

    /// <summary>从备份文件名还原出世界目录名（去掉结尾的时间戳）。</summary>
    private static string BackupWorldName(string backupPath)
    {
        var name = Path.GetFileNameWithoutExtension(backupPath) ?? "";
        var stripped = BackupStampPattern.Replace(name, "");
        return SanitizeName(string.IsNullOrWhiteSpace(stripped) ? name : stripped);
    }

    /// <summary>
    /// 把备份解压到目标世界目录：<see cref="BackupSave"/> 以世界目录为根打包（zip 内是 level.dat / region/…），
    /// 这里兼容外层又套了一层世界目录的压缩包；所有条目都经过 <see cref="Paths.CombineInside"/> 越界检查，
    /// 防止恶意 zip 用 ../ 写到存档目录之外。同名文件直接覆盖（调用前已确认）。
    /// </summary>
    private static void RestoreBackupZip(string backupPath, string targetWorldDir)
    {
        using var zip = ZipFile.OpenRead(backupPath);
        var entries = zip.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)).ToList();
        if (entries.Count == 0) throw new InvalidDataException("备份压缩包是空的。");

        var names = entries.Select(entry => entry.FullName.Replace('\\', '/')).ToList();
        // 正常备份根目录就是世界目录；如果压缩包外层多套了一层同名世界目录，就把这一层去掉再解压。
        var stripPrefix = "";
        if (!names.Contains("level.dat", StringComparer.OrdinalIgnoreCase))
        {
            var slash = names[0].IndexOf('/');
            if (slash > 0)
            {
                var prefix = names[0][..(slash + 1)];
                if (names.All(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) stripPrefix = prefix;
            }
        }

        Directory.CreateDirectory(targetWorldDir);
        for (var i = 0; i < entries.Count; i++)
        {
            var relative = stripPrefix.Length > 0 ? names[i][stripPrefix.Length..] : names[i];
            var destination = Paths.CombineInside(targetWorldDir, relative);
            if (destination is null) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entries[i].ExtractToFile(destination, overwrite: true);
        }
    }

    
    public sealed class BackupItem
    {
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public string Detail { get; init; } = "";
        public DateTime Time { get; init; }
    }

    /// <summary>
    /// 存档分组键：按「存档所属版本（实例）」分组，同一个版本的 saves 目录共用一个键对象，
    /// 分组标题就是 <see cref="Title"/>（版本名，例如「26.3-Fabric · 0.20.1 · Fabric」）。
    /// </summary>
    public sealed class SaveGroup
    {
        public SaveGroup(string instanceId, string title, bool isActive = false)
        {
            InstanceId = instanceId;
            Title = title;
            IsActive = isActive;
        }

        /// <summary>所属版本的 Id；游戏根目录为空字符串。</summary>
        public string InstanceId { get; }

        /// <summary>分组标题（版本名）。</summary>
        public string Title { get; }

        /// <summary>是否是当前启动版本（用于在分组标题上显示「当前版本」标记）。</summary>
        public bool IsActive { get; }
    }

    public sealed class SaveItem : INotifyPropertyChanged
    {
        private string _sizeText = "";

        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public DateTime Time { get; init; }
        public string TimeText { get; init; } = "";
        public string Initial { get; init; } = "";

        /// <summary>归属版本的显示名，例如「生存 · 1.20.1 · Fabric」；游戏根目录存档为「游戏根目录」。</summary>
        public string InstanceName { get; init; } = "";

        /// <summary>「进入」按钮的提示：明确会用哪个版本启动，避免同名存档点错版本。</summary>
        public string EnterHint => string.IsNullOrWhiteSpace(InstanceName)
            ? "使用存档所属版本启动并进入这个世界"
            : $"使用「{InstanceName}」启动并进入这个世界（模组与皮肤补丁按该版本加载）";

        /// <summary>归属版本；游戏根目录存档为 null。</summary>
        public Instance? Instance { get; init; }

        /// <summary>分组键：同一版本 saves 目录下的存档共用同一个键对象，界面按它分组。</summary>
        public SaveGroup Group { get; init; } = new("", "游戏根目录");

        /// <summary>是否已被隐藏。切换后整表重载，因此用只读计算属性提供按钮文案即可。</summary>
        private bool _isFavorite;
        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                if (_isFavorite == value) return;
                _isFavorite = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteGlyph)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteActionText)));
            }
        }

        public string FavoriteGlyph => IsFavorite ? "★" : "☆";
        public string FavoriteLabel => IsFavorite ? "取消收藏" : "收藏存档";
        /// <summary>右键菜单文案（与版本列表的菜单风格一致）：收藏 / 取消收藏。</summary>
        public string FavoriteActionText => IsFavorite ? "取消收藏" : "收藏";

        public bool IsHidden { get; init; }

        public string HideActionText => IsHidden ? "取消隐藏" : "隐藏";

        public string SizeText
        {
            get => _sizeText;
            set
            {
                if (_sizeText == value) return;
                _sizeText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
