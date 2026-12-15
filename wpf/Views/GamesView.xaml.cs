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
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class GamesView : UserControl
{
    private readonly Store _store;
    private readonly string _sub;
    private readonly ObservableCollection<SaveItem> _saves = new();
    /// <summary>存档列表的默认视图：挂一条「所属版本」分组描述，界面按版本分组显示（组标题见 GroupStyle.HeaderTemplate）。</summary>
    private readonly ICollectionView _savesView;
    private readonly ObservableCollection<BackupItem> _backups = new();
    private readonly ObservableCollection<AccountItem> _accountItems = new();
    private readonly ObservableCollection<ScreenshotItem> _screenshots = new();
    /// <summary>扫描截图目录时的首个错误（单个目录失败不影响其它版本）。</summary>
    private string? _screenshotsScanError;
    /// <summary>大图预览当前显示的截图下标；-1 表示预览未打开。</summary>
    private int _previewIndex = -1;
    private Action<string>? _tunnelHandler;
    private CancellationTokenSource? _terracottaWatchCts;
    private string? _lastTerracottaRoom;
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
    /// <summary>是否已经显示过一次，用于区分首次加载（构造函数已扫描）与缓存页面再次显示。</summary>
    private bool _shownOnce;

    public GamesView(Store store, string sub)
    {
        InitializeComponent();
        _store = store;
        _sub = sub;
        LoadTunnelSettings();

        SavesSection.Visibility = sub == "saves" ? Visibility.Visible : Visibility.Collapsed;
        JoinSection.Visibility = sub == "join" ? Visibility.Visible : Visibility.Collapsed;
        MultiSection.Visibility = sub == "multi" ? Visibility.Visible : Visibility.Collapsed;
        ServerHost.Visibility = sub == "servers" ? Visibility.Visible : Visibility.Collapsed;
        // 服务器列表复用 ServersView，它自带页头与操作按钮；隐藏本页标题，避免出现两个「服务器列表」。
        if (sub == "servers") HeaderPanel.Visibility = Visibility.Collapsed;
        ScreenshotsSection.Visibility = sub == "screenshots" ? Visibility.Visible : Visibility.Collapsed;

        TitleText.Text = sub switch
        {
            "saves" => "单人存档",
            "join" => "联机",
            "multi" => "多开",
            "servers" => "服务器列表",
            "screenshots" => "游戏截图",
            _ => "游戏",
        };
        SubText.Text = sub switch
        {
            "saves" => "所有版本的存档都在这里；点「进入」会用存档所属版本启动，模组与皮肤补丁按该版本加载。",
            "join" => "创建房间、局域网直连，或用陶瓦房间码和 PCL2 / HMCL 的朋友联机。",
            "multi" => "用多个账户同时启动游戏。",
            "servers" => "服务器列表与一键进入。",
            "screenshots" => "所有版本的截图都在这里，点击缩略图放大查看。",
            _ => "单人存档、联机与多开。",
        };

        if (sub == "join")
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
        if (sub == "join")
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
            // 开发 / 截图辅助：LCL_JOIN_PANEL=diag|help 直接打开对应联机子页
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

        if (sub == "servers")
        {
            ServerHost.Content = new ServersView(store, "servers", embedded: true);
        }

        if (sub == "multi")
        {
            // 页面被 Shell 缓存复用后回来：账户 / 版本可能已变化，重新载入并刷新步骤提示。
            Loaded += (_, _) =>
            {
                LoadAccounts();
                ResetMultiRows();
                LoadMultiInstanceSummary();
            };
        }

        // 存档按「所属版本」分组：视图只建一次，重新扫描（_saves 清空重填）后会自动重新分组
        _savesView = CollectionViewSource.GetDefaultView(_saves);
        _savesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SaveItem.Group)));
        // 搜索过滤挂在视图上：与「显示已隐藏」「仅看收藏」叠加；CollectionView 只为命中项生成分组，
        // 过滤后为空的版本分组不会显示空标题。
        _savesView.Filter = item => item is SaveItem save && MatchesSaveQuery(save, _saveSearchQuery);
        SavesList.ItemsSource = _savesView;
        BackupsList.ItemsSource = _backups;
        ScreenshotsList.ItemsSource = _screenshots;
        LoadSaves();
        LoadAccounts();
        LoadMultiInstanceSummary();
        UpdateMultiSelection();
        if (sub == "saves")
        {
            SavesStatus.Text = "备份会保存到存档所属版本的 backups/saves 下；导入支持根目录含 level.dat 的 .zip 存档。";
        }
        if (sub == "screenshots")
        {
            ScreenshotsStatus.Text = "点击缩略图可以放大预览；删除截图后无法恢复。";
            LoadScreenshots();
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
            if (_sub == "screenshots") LoadScreenshots();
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

    /* ---------------- 游戏截图 ---------------- */

    /// <summary>
    /// 扫描所有版本（以及游戏根目录）的 screenshots 文件夹：只取顶层 .png / .jpg / .jpeg，
    /// 同一完整路径只显示一次，按修改时间从新到旧排列。
    /// </summary>
    private void LoadScreenshots()
    {
        _screenshots.Clear();
        _screenshotsScanError = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var rootDir = PageUi.GameRoot(_store);

        // 未开启版本隔离的版本会把截图写进游戏根目录，先扫这里
        ScanScreenshotsDir(Path.Combine(rootDir, "screenshots"), "游戏根目录", seen, errors);

        foreach (var instance in _store.Instances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            if (SameDirectory(instanceDir, rootDir)) continue;
            var name = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
            var version = string.IsNullOrWhiteSpace(instance.Version) ? "" : $" · {instance.Version}";
            var label = $"{name}{version} · {PageUi.LoaderLabel(instance.Loader)}";
            ScanScreenshotsDir(Path.Combine(instanceDir, "screenshots"), label, seen, errors);
        }

        var ordered = _screenshots
            .OrderByDescending(item => item.Time)
            .ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _screenshots.Clear();
        foreach (var item in ordered) _screenshots.Add(item);

        if (errors.Count > 0)
        {
            _screenshotsScanError = string.Join("；", errors);
            ScreenshotsStatus.Text = "部分截图目录读取失败：" + _screenshotsScanError;
        }
        ScreenshotsSummary.Text = _screenshots.Count == 0 ? "" : $"共 {_screenshots.Count} 张截图";
        ScreenshotsEmpty.Visibility = _screenshots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotsSummaryBadge.Visibility = _screenshots.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ScreenshotsEmptyCard.Visibility = ScreenshotsEmpty.Visibility;

        // 预览打开时列表可能被刷新 / 删除：保持预览有效并跳到最近的一张
        if (_previewIndex >= 0)
        {
            if (_screenshots.Count == 0) CloseScreenshotPreview();
            else ShowScreenshotPreview(Math.Min(_previewIndex, _screenshots.Count - 1));
        }
    }

    /// <summary>扫描单个 screenshots 目录；读不了时记录错误后继续扫描其它版本。</summary>
    private void ScanScreenshotsDir(string dir, string label, HashSet<string> seen, List<string> errors)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                var extension = Path.GetExtension(path);
                if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fullPath = SafeFullPath(path);
                if (!seen.Add(fullPath)) continue;
                FileInfo? info = null;
                try
                {
                    info = new FileInfo(fullPath);
                }
                catch
                {
                    continue;
                }
                if (info is null || !info.Exists) continue;

                _screenshots.Add(new ScreenshotItem
                {
                    FullPath = fullPath,
                    FileName = Path.GetFileName(fullPath),
                    InstanceLabel = label,
                    Time = info.LastWriteTime,
                    TimeText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    SizeText = FormatScreenshotSize(info.Length),
                    Thumbnail = LoadScreenshotBitmap(fullPath, 160),
                });
            }
        }
        catch (Exception ex)
        {
            errors.Add($"{dir}（{ex.Message}）");
            AppServices.Log($"读取截图目录失败：{dir}（{ex.Message}）");
        }
    }

    private static string FormatScreenshotSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024.0 / 1024.0:0.00} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        _ => $"{Math.Max(1, bytes / 1024.0):0} KB",
    };

    /// <summary>
    /// 用 OnLoad + Freeze 解码图片：立即读完文件、不长期占用文件句柄，
    /// 这样预览 / 删除截图时不会被自己加载的位图锁住。
    /// </summary>
    private static BitmapImage? LoadScreenshotBitmap(string path, int decodePixelWidth)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            if (decodePixelWidth > 0) bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private ScreenshotItem? CurrentScreenshot
        => _previewIndex >= 0 && _previewIndex < _screenshots.Count ? _screenshots[_previewIndex] : null;

    private void Screenshot_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ScreenshotItem item }) return;
        var index = _screenshots.IndexOf(item);
        if (index >= 0) ShowScreenshotPreview(index);
    }

    private void ShowScreenshotPreview(int index)
    {
        if (index < 0 || index >= _screenshots.Count) return;
        _previewIndex = index;
        var item = _screenshots[index];
        ScreenshotPreviewName.Text = item.FileName;
        ScreenshotPreviewMeta.Text = $"{item.InstanceLabel} · {item.TimeText} · {item.SizeText}\n{item.FullPath}";
        ScreenshotPreviewCounter.Text = $"{index + 1} / {_screenshots.Count}";
        ScreenshotPreviewImage.Source = LoadScreenshotBitmap(item.FullPath, 1600) ?? item.Thumbnail;
        ScreenshotPrevButton.IsEnabled = index > 0;
        ScreenshotNextButton.IsEnabled = index < _screenshots.Count - 1;
        ScreenshotPreview.Visibility = Visibility.Visible;
        ScreenshotPreview.Focus();
    }

    private void CloseScreenshotPreview()
    {
        _previewIndex = -1;
        ScreenshotPreviewImage.Source = null;
        ScreenshotPreview.Visibility = Visibility.Collapsed;
    }

    private void CloseScreenshotPreview_Click(object sender, RoutedEventArgs e) => CloseScreenshotPreview();

    private void CloseScreenshotPreviewScrim_Click(object sender, MouseButtonEventArgs e) => CloseScreenshotPreview();

    private void PreviousScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (_previewIndex > 0) ShowScreenshotPreview(_previewIndex - 1);
    }

    private void NextScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (_previewIndex >= 0 && _previewIndex < _screenshots.Count - 1) ShowScreenshotPreview(_previewIndex + 1);
    }

    private void ScreenshotPreview_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                CloseScreenshotPreview();
                break;
            case Key.Left:
                e.Handled = true;
                if (_previewIndex > 0) ShowScreenshotPreview(_previewIndex - 1);
                break;
            case Key.Right:
                e.Handled = true;
                if (_previewIndex >= 0 && _previewIndex < _screenshots.Count - 1) ShowScreenshotPreview(_previewIndex + 1);
                break;
        }
    }

    private void RevealScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentScreenshot is not { } item) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FullPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ScreenshotsStatus.Text = "打开资源管理器失败：" + ex.Message;
        }
    }

    private void DeleteScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentScreenshot is not { } item) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除截图",
                $"确定删除截图「{item.FileName}」吗？\n删除后无法恢复。", "删除", "取消"))
        {
            return;
        }

        try
        {
            // 预览位图是 OnLoad 解码的，这里再置空一次，确保文件句柄已经释放
            ScreenshotPreviewImage.Source = null;
            File.Delete(item.FullPath);
            ScreenshotsStatus.Text = $"已删除截图「{item.FileName}」。";
            LoadScreenshots();
        }
        catch (Exception ex)
        {
            ScreenshotsStatus.Text = "删除失败：" + ex.Message;
            AppServices.Log($"删除截图失败：{item.FullPath}（{ex.Message}）");
        }
    }

    private void RefreshScreenshots_Click(object sender, RoutedEventArgs e)
    {
        LoadScreenshots();
        if (_screenshotsScanError is null)
        {
            ScreenshotsStatus.Text = _screenshots.Count == 0
                ? "没有找到截图。在游戏里按 F2 截图后会出现在这里。"
                : $"已重新扫描：共 {_screenshots.Count} 张截图。";
        }
    }

    private void OpenScreenshotsFolder_Click(object sender, RoutedEventArgs e)
    {
        var instance = _store.ActiveInstance;
        PageUi.OpenFolder(Path.Combine(PageUi.InstanceDir(_store, instance), "screenshots"));
        ScreenshotsStatus.Text = instance is null
            ? "已打开游戏根目录的 screenshots 文件夹。"
            : $"已打开「{instance.Name}」的 screenshots 文件夹。";
    }

    /* ---------------- 联机 ---------------- */

    private void CreateRoom_Click(object sender, RoutedEventArgs e)
    {
        var code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var address = $"{LocalAddress()}:25565";
        RoomCode.Text = $"{code[..3]}-{code[3..]}";
        RoomAddress.Text = address;
        JoinAddress.Text = address;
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

    private void CopyRoom_Click(object sender, RoutedEventArgs e)
    {
        var code = RoomCode.Text.Trim();
        var address = string.IsNullOrWhiteSpace(RoomAddress.Text) ? JoinAddress.Text.Trim() : RoomAddress.Text.Trim();
        // 还没生成房间码时只复制地址；生成过就把房间码和地址一起复制，方便直接发给朋友。
        var text = code.Length == 0 || code.Contains('—')
            ? address
            : $"房间码：{code}{Environment.NewLine}加入地址：{address}";
        try
        {
            Clipboard.SetText(text);
            JoinStatus.Text = "邀请已复制，发给朋友即可。";
        }
        catch (Exception ex)
        {
            JoinStatus.Text = "复制失败：" + ex.Message;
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
    /// 方便发给用 PCL2 / HMCL 的朋友对照填写。</summary>
    private void CopyRoomInfo_Click(object sender, RoutedEventArgs e)
    {
        var code = RoomCode.Text.Trim();
        var hasCode = code.Length > 0 && !code.Contains('—');
        var address = RoomAddress.Text.Trim();
        if (address.Length == 0 || address.Contains('点')) address = JoinAddress.Text.Trim();
        if (address.Length == 0) address = $"{LocalAddress()}:{PortForTunnel()}";

        var instance = _store.ActiveInstance;
        var version = instance is null
            ? "未选择版本"
            : string.IsNullOrWhiteSpace(instance.Version)
                ? PageUi.LoaderLabel(instance.Loader)
                : $"{instance.Version} · {PageUi.LoaderLabel(instance.Loader)}"
                  + (instance.ModCount > 0 ? $" · {instance.ModCount} 个模组" : "");
        var method = SelectedTunnelName() + (SelectedTunnelKey() == "terracotta" ? "（房间码）" : "");

        var text = string.Join(Environment.NewLine,
            "【联机房间信息】",
            hasCode ? $"房间码：{code}" : "房间码：未生成（可在「房间」里点「生成房间码」）",
            $"本机地址：{address}",
            $"端口：{PortForTunnel()}",
            $"版本/加载器：{version}",
            $"联机方式：{method}",
            "局域网：对方在「多人游戏 → 直接连接」里填本机地址即可加入（任何启动器都可）。",
            "公网：跨网络时双方用相同的陶瓦房间码各启动一次陶瓦，可与 PCL2 / HMCL 的联机大厅互通。",
            "注意：本启动器不提供联机大厅服务器，能否连上取决于双方网络以及版本 / 模组是否一致。");
        try
        {
            Clipboard.SetText(text);
            JoinStatus.Text = "房间信息已复制，发给朋友即可。";
            InteropStatus.Text = "已复制房间信息（房间码 / 本机地址 / 端口 / 版本与加载器）。";
        }
        catch (Exception ex)
        {
            JoinStatus.Text = "复制失败：" + ex.Message;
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
            TunnelStatus.Text = "隧道已停止。";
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
            TunnelStatus.Text = "隧道已启动。";
        }
        catch (Exception ex)
        {
            TunnelStatus.Text = ex.Message;
        }
        UpdateTunnelComponentUi();
    }

    private static string PortForTunnel() => "25565";

    /* ---------------- 陶瓦房间码自动读取 ---------------- */

    /// <summary>开始轮询陶瓦本地 API（锁文件存在时才会真正请求 /state）。</summary>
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

    /// <summary>把陶瓦状态里的房间码 / 加入地址同步到界面。</summary>
    private void ApplyTerracottaState(TerracottaRoomState state)
    {
        if (!IsLoaded) return;
        if (!string.IsNullOrWhiteSpace(state.Room)
            && !string.Equals(_lastTerracottaRoom, state.Room, StringComparison.Ordinal))
        {
            _lastTerracottaRoom = state.Room;
            RoomCode.Text = state.Room;
            if (state.State.StartsWith("host", StringComparison.Ordinal))
            {
                RoomAddress.Text = $"{LocalAddress()}:{PortForTunnel()}";
            }
            JoinStatus.Text = state.State switch
            {
                "host-ok" => "已从陶瓦读取房间码，发给朋友即可。",
                "guest-ok" => "已加入陶瓦房间。",
                _ => "已从陶瓦读取房间码：" + state.Room,
            };
            InteropStatus.Text = "已自动读取陶瓦房间码：" + state.Room;
        }

        if (state.State == "guest-ok" && !string.IsNullOrWhiteSpace(state.Url))
        {
            var url = state.Url.Contains(':') ? state.Url : state.Url + ":25565";
            if (!string.Equals(JoinAddress.Text, url, StringComparison.Ordinal)) JoinAddress.Text = url;
            JoinStatus.Text = "陶瓦已连接，可直接点「加入」：" + url;
        }
        else if (state.State == "exception")
        {
            TunnelStatus.Text = "陶瓦连接异常（房间已关闭 / 网络中断），请查看陶瓦日志。";
        }
    }

    private async void JoinRoom_Click(object sender, RoutedEventArgs e)
    {
        var address = JoinAddress.Text.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            JoinStatus.Text = "请输入房间地址。";
            return;
        }
        await LaunchAsync(null, address);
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

    /* ---------------- 多开 ---------------- */

/// <summary>多开页账户下拉的数据源。</summary>
private void LoadAccounts()
{
    _accountItems.Clear();
    foreach (var account in _store.Accounts)
    {
        var type = account.Type switch
        {
            "offline" => "离线账户",
            "microsoft" => "微软正版",
            "thirdparty" or "authlib" => "第三方账户",
            _ => "账户",
        };
        _accountItems.Add(new AccountItem
        {
            Account = account,
            Name = account.Name,
            TypeText = type,
            Initial = string.IsNullOrWhiteSpace(account.Name) ? "?" : account.Name[..1].ToUpperInvariant(),
        });
    }
}
/// <summary>多开方案的一行：序号 + 账户下拉 + 版本下拉 + 删除；整行是一张轻量卡片。</summary>
private readonly List<(ComboBox Account, ComboBox Instance, Border Card, TextBlock Index)> _multiRows = new();

/// <summary>进入多开页时准备默认方案（当前账户 / 当前版本）。</summary>
private void LoadMultiInstanceSummary()
{
    if (_multiRows.Count == 0 && _accountItems.Count > 0 && _store.Instances.Count > 0)
    {
        AddMultiRow(_store.ActiveAccount, _store.ActiveInstance);
    }
    UpdateMultiSelection();
}

/// <summary>账户/版本变化后重建方案行。</summary>
private void ResetMultiRows()
{
    _multiRows.Clear();
    MultiRowsPanel.Children.Clear();
}
private void MultiAddRow_Click(object sender, RoutedEventArgs e) => AddMultiRow(null, null);

    /// <summary>
    /// 多开下拉的自定义模板：GlassComboBox 的选中项展示不走 DisplayMemberPath，
    /// 这里显式给 ItemTemplate，保证选中框与下拉项都显示友好名称而不是对象类型名。
    /// </summary>
    private static DataTemplate ChoiceTemplate(string path)
    {
        var factory = new FrameworkElementFactory(typeof(TextBlock));
        factory.SetBinding(TextBlock.TextProperty, new Binding(path));
        factory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        factory.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = factory };
    }

private void AddMultiRow(Account? account, Instance? instance)
{
    if (_accountItems.Count == 0 || _store.Instances.Count == 0)
    {
        UpdateMultiSelection();
        return;
    }

    var card = new Border { Style = (Style)FindResource("MultiRowCard") };
    var row = new Grid();
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

    // 行首序号：删除行后由 RenumberMultiRows 重新编号
    var indexText = new TextBlock
    {
        Style = (Style)FindResource("MultiRowIndexText"),
        Text = (_multiRows.Count + 1).ToString(),
    };
    var indexBadge = new Border
    {
        Style = (Style)FindResource("MultiRowIndex"),
        Child = indexText,
        Margin = new Thickness(0, 0, 6, 0),
    };

    var accountLabel = new TextBlock
    {
        Text = "账户",
        Style = (Style)FindResource("MultiRowLabel"),
        Margin = new Thickness(2, 0, 7, 0),
    };
    var accountBox = new ComboBox
    {
        Style = (Style)FindResource("GlassComboBox"),
        ItemsSource = _accountItems,
        ItemTemplate = ChoiceTemplate(nameof(AccountItem.DisplayName)),
        Height = 32,
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    var accountMatch = _accountItems.FirstOrDefault(item => account is not null && item.Account.Id == account.Id);
    accountBox.SelectedItem = accountMatch ?? _accountItems[0];

    var launchLabel = new TextBlock
    {
        Text = "启动版本",
        Style = (Style)FindResource("MultiRowLabel"),
        Margin = new Thickness(0, 0, 7, 0),
    };
    var instanceBox = new ComboBox
    {
        Style = (Style)FindResource("GlassComboBox"),
        ItemsSource = _store.Instances,
        ItemTemplate = ChoiceTemplate(nameof(Instance.Name)),
        Height = 32,
        Margin = new Thickness(0, 0, 10, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    instanceBox.SelectedItem = instance is not null && _store.Instances.Contains(instance)
        ? instance
        : (_store.ActiveInstance is { } active && _store.Instances.Contains(active) ? active : _store.Instances[0]);

    var remove = new Button
    {
        Content = "✕",
        Style = (Style)FindResource("GhostButton"),
        Width = 30,
        Height = 30,
        Padding = new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Right,
        ToolTip = "移除这一行",
    };

    Grid.SetColumn(indexBadge, 0);
    Grid.SetColumn(accountLabel, 1);
    Grid.SetColumn(accountBox, 2);
    Grid.SetColumn(launchLabel, 3);
    Grid.SetColumn(instanceBox, 4);
    Grid.SetColumn(remove, 5);
    row.Children.Add(indexBadge);
    row.Children.Add(accountLabel);
    row.Children.Add(accountBox);
    row.Children.Add(launchLabel);
    row.Children.Add(instanceBox);
    row.Children.Add(remove);
    card.Child = row;

    var entry = (accountBox, instanceBox, card, indexText);
    _multiRows.Add(entry);
    MultiRowsPanel.Children.Add(card);

    remove.Click += (_, _) =>
    {
        _multiRows.Remove(entry);
        MultiRowsPanel.Children.Remove(card);
        RenumberMultiRows();
        UpdateMultiSelection();
    };
    accountBox.SelectionChanged += (_, _) => UpdateMultiSelection();
    instanceBox.SelectionChanged += (_, _) => UpdateMultiSelection();
    UpdateMultiSelection();
}

/// <summary>删除某一行后重排剩余行的序号。</summary>
private void RenumberMultiRows()
{
    for (var i = 0; i < _multiRows.Count; i++) _multiRows[i].Index.Text = (i + 1).ToString();
}

private void UpdateMultiSelection()
{
    var valid = _multiRows.Count(pair => pair.Account.SelectedItem is AccountItem && pair.Instance.SelectedItem is Instance);
    MultiSummary.Text = _multiRows.Count == 0
        ? "还没有多开方案，点「添加一行」选择账户与版本。"
        : $"共 {_multiRows.Count} 行方案，其中 {valid} 行可用；将按行依次启动。";
    MultiAccountsEmptyPlaceholder();

    var warning = _store.Instances.Count == 0
        ? "还没有游戏版本，请先到「版本」页创建并安装一个版本。"
        : _accountItems.Count == 0
            ? "还没有账户，请先到「账户」页添加离线或正版账户。"
            : valid == 0
                ? "请至少选择一行有效的「账户 + 版本」。"
                : "";
    MultiWarnings.Text = warning;
    MultiWarnings.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>账户/版本缺失时在列表区域显示提示，而不是留空白。</summary>
private void MultiAccountsEmptyPlaceholder()
{
    var hasData = _accountItems.Count > 0 && _store.Instances.Count > 0;
    if (hasData || MultiRowsPanel.Children.Count > 0) return;
    var hintText = new TextBlock
    {
        Text = _accountItems.Count == 0
            ? "先在「账户」页添加账户，再回来配置多开方案。"
            : "先在「版本」页创建并安装版本，再回来配置多开方案。",
        Style = (Style)FindResource("MutedText"),
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };
    MultiRowsPanel.Children.Add(new Border
    {
        Style = (Style)FindResource("EmptyStateCard"),
        Padding = new Thickness(18, 16, 18, 16),
        Margin = new Thickness(0, 4, 0, 4),
        Child = hintText,
    });
}

private void OpenInstances_Click(object sender, RoutedEventArgs e)
    => (Window.GetWindow(this) as MainWindow)?.NavigateTo("instances");

private void OpenAccounts_Click(object sender, RoutedEventArgs e)
    => (Window.GetWindow(this) as MainWindow)?.NavigateTo("accounts");

private async void MultiLaunch_Click(object sender, RoutedEventArgs e)
{
    if (_launching) return;

    var plans = _multiRows
        .Select(pair => (
            Account: (pair.Account.SelectedItem as AccountItem)?.Account,
            Instance: pair.Instance.SelectedItem as Instance))
        .Where(plan => plan.Account is not null && plan.Instance is not null)
        .Select(plan => (plan.Account!, plan.Instance!))
        .ToList();
    if (plans.Count == 0)
    {
        MultiStatus.Text = "请至少配置一行有效的「账户 + 版本」。";
        return;
    }

    _launching = true;
    try
    {
        var ok = 0;
        var errors = new List<string>();
        LaunchResult? reportFailure = null;
        Instance? reportInstance = null;
        IReadOnlyList<string> reportLogs = Array.Empty<string>();
        foreach (var (account, instance) in plans)
        {
            MultiStatus.Text = $"正在启动 {account.Name} → {instance.Name} …";
            var progress = new Progress<LaunchProgress>(p => MultiStatus.Text = $"{account.Name} → {instance.Name}：{p.Detail}");
            var result = await AppServices.Launcher.LaunchAsync(instance, account, null, progress, allowMultiple: true);
            if (result.Ok)
            {
                ok++;
            }
            else
            {
                errors.Add($"{account.Name} → {instance.Name}：{result.Error}");
                if (reportFailure is null && !result.NeedsJava && !result.NeedsLogin)
                {
                    reportFailure = result;
                    reportInstance = instance;
                    reportLogs = AppServices.Launcher.RecentLogLines;
                }
            }
        }
        MultiStatus.Text = errors.Count == 0
            ? $"已启动 {ok} 个游戏进程。"
            : $"成功 {ok} 个，失败 {errors.Count} 个\n{string.Join('\n', errors)}";

        if (reportFailure is not null && reportInstance is not null)
        {
            LaunchErrorView.Show(AppServices.Crash.AnalyzeLaunchFailure(reportInstance, reportFailure, reportLogs));
        }
    }
    catch (Exception ex)
    {
        MultiStatus.Text = "多开失败：" + ex.Message;
        AppServices.Log("多开失败：" + ex);
    }
    finally
    {
        _launching = false;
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
            case "multi":
                MultiStatus.Text = text;
                break;
            default:
                SavesEmpty.Visibility = Visibility.Visible;
                SavesEmpty.Text = text;
                break;
        }
    }

    /// <summary>游戏截图列表里的一项：缩略图由扫描时解码并冻结，预览时再按大图解码。</summary>
    public sealed class ScreenshotItem
    {
        public string FullPath { get; init; } = "";
        public string FileName { get; init; } = "";

        /// <summary>归属版本的显示名，例如「生存 · 1.20.1 · Fabric」；游戏根目录截图显示「游戏根目录」。</summary>
        public string InstanceLabel { get; init; } = "";

        public DateTime Time { get; init; }
        public string TimeText { get; init; } = "";
        public string SizeText { get; init; } = "";

        /// <summary>约 160px 宽的缩略图；解码失败时为 null，卡片显示占位图形。</summary>
        public BitmapImage? Thumbnail { get; init; }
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

    public sealed class AccountItem : INotifyPropertyChanged
    {
        private bool _selected;

        public Account Account { get; init; } = new();
        public string Name { get; init; } = "";
        public string TypeText { get; init; } = "";
        public string Initial { get; init; } = "";
        /// <summary>同名账户用「名字 · 类型」区分，避免多开时选错。</summary>
        public string DisplayName => string.IsNullOrWhiteSpace(TypeText) ? Name : $"{Name} · {TypeText}";

        /// <summary>账户头像：本地皮肤 / 已缓存的远程皮肤裁剪头颅；离线账户可借用微软账户头像，最后回退 Steve/Alex。</summary>
        public ImageSource? Avatar
            => PageImages.LoadHead(AccountSkins.ResolveHeadSource(null, Account)) ?? PageImages.DefaultHeadFor(Account);

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
