using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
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
    private readonly ObservableCollection<BackupItem> _backups = new();
    private readonly ObservableCollection<AccountItem> _accountItems = new();
    private readonly ObservableCollection<ScreenshotItem> _screenshots = new();
    /// <summary>扫描截图目录时的首个错误（单个目录失败不影响其它版本）。</summary>
    private string? _screenshotsScanError;
    /// <summary>大图预览当前显示的截图下标；-1 表示预览未打开。</summary>
    private int _previewIndex = -1;
    private Action<string>? _logHandler;
    private Action<string>? _tunnelHandler;
    private bool _launching;
    /// <summary>当前存档大小统计任务；重新扫描 / 离开页面时取消旧任务。</summary>
    private CancellationTokenSource? _saveSizesCts;
    /// <summary>扫描存档目录时的首个错误（单个目录失败不影响其它版本）。</summary>
    private string? _savesScanError;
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
        ServerSection.Visibility = sub == "server" ? Visibility.Visible : Visibility.Collapsed;
        ServerHost.Visibility = sub == "servers" ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotsSection.Visibility = sub == "screenshots" ? Visibility.Visible : Visibility.Collapsed;

        TitleText.Text = sub switch
        {
            "saves" => "单人存档",
            "join" => "联机",
            "multi" => "多开",
            "server" => "开服",
            "servers" => "服务器列表",
            "screenshots" => "游戏截图",
            _ => "游戏",
        };
        SubText.Text = sub switch
        {
            "saves" => "所有版本的存档都在这里，点一下就能再次进入。",
            "join" => "创建房间、局域网直连，或用陶瓦房间码和 PCL2 / HMCL 的朋友联机。",
            "multi" => "用多个账户同时启动游戏。",
            "server" => "把当前版本部署成一个服务端并启动。",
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
        if (sub == "server")
        {
            // 先补历史日志；订阅放在 Loaded / Unloaded 里，页面被 Shell 缓存复用后回来仍能继续刷新。
            foreach (var line in AppServices.Server.Lines) AppendServerLog(line);
            _logHandler = line => Dispatcher.BeginInvoke(new Action(() =>
            {
                AppendServerLog(line);
                if (line.StartsWith("[自动重启]")) ServerStatus.Text = "服务端异常退出，3 秒后自动重启…";
                else if (line.StartsWith("[自动备份]")) WorldStatus.Text = line;
            }));
            Loaded += (_, _) => AppServices.Server.LogReceived += _logHandler;
            Unloaded += (_, _) => AppServices.Server.LogReceived -= _logHandler;

            AutoRestartBox.IsChecked = AppServices.Server.AutoRestart;
            AutoBackupBox.IsChecked = AppServices.Server.AutoBackup;
            ServerStatus.Text = AppServices.Server.IsRunning ? "服务端正在运行。" : "尚未启动服务端。";
            WorldStatus.Text = AppServices.Server.AutoBackup ? "自动备份已开启：每 30 分钟备份一次世界。" : "";

            // 服务端核心（原版 / Paper / Purpur）来自设置，默认原版。
            SelectServerCore(_store.Settings.ServerCore);

            LoadServerSummary();
            // 页面被 Shell 缓存复用后回来：版本 / 部署目录可能已变化，重新同步摘要。
            Loaded += (_, _) => LoadServerSummary();
        }

        if (sub == "join")
        {
            // 隧道日志同样随页面显示 / 隐藏订阅，避免重复点「启动隧道」时叠加 handler。
            _tunnelHandler = line => Dispatcher.BeginInvoke(new Action(() => ShowTunnelLine(line)));
            Loaded += (_, _) => AppServices.Tunnel.LogReceived += _tunnelHandler;
            Unloaded += (_, _) => AppServices.Tunnel.LogReceived -= _tunnelHandler;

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
            ServerHost.Content = new ServersView(store, "servers");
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

        SavesList.ItemsSource = _saves;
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

    /// <summary>
    /// 扫描所有版本（以及游戏根目录）的 saves 文件夹：有效存档 = 含 level.dat 的目录，
    /// 同一完整路径只显示一次；勾选「显示已隐藏」时才会加入被隐藏的存档。
    /// </summary>
    private void SaveProperties_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SaveItem item }) return;
        if (Window.GetWindow(this) is not MainWindow main) return;
        InAppDialog.TryShowBlocking(main, new SavePropertiesView(item.Path), "存档属性", out _);
    }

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
    }

    private void LoadSaves()
    {
        _saves.Clear();
        _savesScanError = null;
        var showHidden = ShowHiddenSavesBox.IsChecked == true;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootDir = PageUi.GameRoot(_store);
        var total = 0;
        var hidden = 0;

        // 未开启版本隔离的版本会把存档写进游戏根目录，先扫这里
        ScanSavesDir(Path.Combine(rootDir, "saves"), "游戏根目录", null, showHidden, seen, ref total, ref hidden);

        foreach (var instance in _store.Instances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            if (SameDirectory(instanceDir, rootDir)) continue;
            var name = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
            var version = string.IsNullOrWhiteSpace(instance.Version) ? "" : $" · {instance.Version}";
            var label = $"{name}{version} · {PageUi.LoaderLabel(instance.Loader)}";
            ScanSavesDir(Path.Combine(instanceDir, "saves"), label, instance, showHidden, seen, ref total, ref hidden);
        }

        SavesSummary.Text = _savesScanError is not null
            ? "读取存档失败：" + _savesScanError
            : hidden > 0
                ? $"共 {total} 个存档（{hidden} 个已隐藏）"
                : $"共 {total} 个存档";
        SavesEmpty.Visibility = _saves.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SavesEmpty.Text = _saves.Count > 0
            ? ""
            : hidden > 0
                ? "没有可显示的存档；勾选「显示已隐藏」查看被隐藏的存档。"
                : "还没有存档。进入游戏创建世界后，这里会自动出现。";
        _ = UpdateSaveSizesAsync();
    }

    /// <summary>扫描单个 saves 目录并把存档加入列表；读不了时记录错误后继续扫描其它版本。</summary>
    private void ScanSavesDir(string savesDir, string label, Instance? instance, bool showHidden,
        HashSet<string> seen, ref int total, ref int hidden)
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

                var name = Path.GetFileName(fullPath);
                var info = new FileInfo(levelFile);
                var isFavorite = (_store.Data.FavoriteSavePaths ??= new()).Contains(fullPath);
                if (OnlyFavoriteSavesBox?.IsChecked == true && !isFavorite) continue;
                _saves.Add(new SaveItem
                {
                    Name = name,
                    Path = fullPath,
                    Instance = instance,
                    InstanceName = label,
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
            ? "25565 正在监听（已对局域网开放或服务端已启动）"
            : "25565 未监听（还没有开房 / 开服）";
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

    private void StopTunnel_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Tunnel.Stop();
        TunnelStatus.Text = "隧道已停止。";
        UpdateTunnelComponentUi();
    }

    private static string PortForTunnel() => "25565";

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

    /* ---------------- 开服 ---------------- */

    /// <summary>服务端控制台文本上限（字符）。超过后只保留最后 80%，避免开服几小时后每次追加都重排整段文本。</summary>
    private const int ServerLogMaxChars = 200_000;

    /// <summary>追加一行服务端日志并滚动到底部；超长时截断最老的内容。</summary>
    private void AppendServerLog(string line)
    {
        ServerLog.AppendText(line + Environment.NewLine);
        if (ServerLog.Text.Length > ServerLogMaxChars)
        {
            ServerLog.Text = ServerLog.Text[^(ServerLogMaxChars * 4 / 5)..];
            ServerLog.CaretIndex = ServerLog.Text.Length;
        }
        ServerLog.ScrollToEnd();
    }

    /// <summary>同步「开服」页的版本 / 部署目录摘要（视觉改版新增，只读展示）。</summary>
    private void LoadServerSummary()
    {
        var instance = _store.ActiveInstance;
        if (instance is null)
        {
            ServerInstanceText.Text = "未选择版本，请先在「版本」页创建并安装一个版本。";
        }
        else if (string.IsNullOrWhiteSpace(instance.Version))
        {
            ServerInstanceText.Text = instance.Name + " · 版本未知";
        }
        else if (instance.Name.Contains(instance.Version, StringComparison.OrdinalIgnoreCase))
        {
            // 版本名里已经带版本号时不再重复（「26.4 Fabric · 26.4」读起来冗余）。
            ServerInstanceText.Text = instance.Name;
        }
        else
        {
            ServerInstanceText.Text = $"{instance.Name} · {instance.Version}";
        }
        UpdateServerDirectory();
    }

    private void UpdateServerDirectory()
    {
        var dir = AppServices.Server.CurrentDir;
        ServerDirText.Text = string.IsNullOrWhiteSpace(dir) ? "尚未部署，部署后显示服务端目录" : dir;
    }

    private void OpenServerDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = AppServices.Server.CurrentDir;
        if (string.IsNullOrWhiteSpace(dir))
        {
            ServerStatus.Text = "还没有部署服务端，先点「部署并启动」。";
            return;
        }
        PageUi.OpenFolder(dir);
    }

    /// <summary>当前下拉选中的服务端核心 key（vanilla / paper / purpur）。</summary>
    private string SelectedServerCore()
        => ServerCoreBox.SelectedItem is ComboBoxItem { Tag: string key }
            ? ServerCoreService.Normalize(key)
            : "vanilla";

    /// <summary>按配置选中服务端核心下拉项（非法 / 缺失时按原版处理）。</summary>
    private void SelectServerCore(string? core)
    {
        var normalized = ServerCoreService.Normalize(core);
        var item = ServerCoreBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, normalized, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            // 下拉项缺失时至少保证说明文字正确，部署时仍按原版处理。
            UpdateServerCoreHint(normalized);
            return;
        }
        ServerCoreBox.SelectedItem = item;
    }

    /// <summary>切换服务端核心：保存到设置并刷新差异说明。</summary>
    private void ServerCore_Changed(object sender, SelectionChangedEventArgs e)
    {
        // 理论上 InitializeComponent 不会选中默认项；这里兜底防止事件早于 _store 赋值。
        if (_store is null) return;
        var core = SelectedServerCore();
        if (!string.Equals(_store.Settings.ServerCore, core, StringComparison.OrdinalIgnoreCase))
        {
            _store.Settings.ServerCore = core;
            _store.Save();
        }
        UpdateServerCoreHint(core);
    }

    /// <summary>服务端核心的差异说明（插件服支持插件，首次启动生成配置并下载依赖，需要 Java 21+）。</summary>
    private void UpdateServerCoreHint(string core)
    {
        ServerCoreHint.Text = ServerCoreService.Normalize(core) switch
        {
            "paper" => "Paper：支持 Bukkit / Spigot 插件，性能优化更好；首次启动会生成配置并下载依赖，需要 Java 21+。",
            "purpur" => "Purpur：基于 Paper，功能更多但更重；同样支持插件，首次启动会生成配置并下载依赖，需要 Java 21+。",
            _ => "原版：不含插件加载能力，行为与官方服务端一致；适合纯净生存。",
        };
    }

    private async void DeployServer_Click(object sender, RoutedEventArgs e)
    {
        var instance = _store.ActiveInstance;
        if (instance is null)
        {
            ServerStatus.Text = "请先选择一个版本。";
            return;
        }
        var port = int.TryParse(PortBox.Text.Trim(), out var p) ? p : 25565;
        var memory = int.TryParse(ServerMemoryBox.Text.Trim(), out var m) ? Math.Clamp(m, 512, 16384) : 2048;
        var core = SelectedServerCore();
        // 写 eula.txt 视为代表用户接受 Minecraft EULA，必须先让用户勾选同意（合规要求）
        if (EulaAcceptBox.IsChecked != true)
        {
            ServerStatus.Text = "请先勾选并同意 Minecraft 最终用户许可协议（EULA）：https://aka.ms/MinecraftEULA";
            return;
        }
        ServerStatus.Text = "正在部署服务端…";
        var progress = new Progress<string>(text => ServerStatus.Text = text);
        var deployed = await AppServices.Server.DeployAsync(
            instance, port, _store.Settings.DownloadSource, progress, acceptEula: true, core: core);
        if (!deployed.Ok)
        {
            ServerStatus.Text = deployed.Message;
            return;
        }
        try
        {
            ServerStatus.Text = "正在启动服务端…";
            var started = AppServices.Server.Start(memory);
            if (started)
            {
                // 插件服的部署返回消息里带核心与构建号（「服务端部署完成：Paper …」）；原版返回的是目录。
                ServerStatus.Text = core == "vanilla"
                    ? "服务端已启动。"
                    : deployed.Message + "，服务端已启动。";
            }
            else
            {
                ServerStatus.Text = "启动失败：服务端可能已经在运行。";
            }
            if (ServerMainButton is not null) ServerMainButton.Content = started ? "取消" : "部署并启动";
            UpdateServerDirectory();
        }
        catch (Exception ex)
        {
            ServerStatus.Text = "启动失败：" + ex.Message;
        }
    }

    private async void ToggleServer_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Server.IsRunning)
        {
            // 服端保存区块可能要几秒：await 异步停止，避免主窗口在这段时间无响应。
            ServerStatus.Text = "正在停止服务端（保存世界）…";
            ServerMainButton.IsEnabled = false;
            try
            {
                await AppServices.Server.StopAsync();
                ServerStatus.Text = "已发送停止指令。";
                ServerMainButton.Content = "部署并启动";
            }
            catch (Exception ex)
            {
                ServerStatus.Text = "停止失败：" + ex.Message;
            }
            finally
            {
                ServerMainButton.IsEnabled = true;
            }
            return;
        }
        DeployServer_Click(sender, e);
    }


    private void AutoRestart_Click(object sender, RoutedEventArgs e)
    {
        var enabled = AutoRestartBox.IsChecked == true;
        AppServices.Server.AutoRestart = enabled;
        ServerStatus.Text = enabled
            ? "自动重启已开启：异常退出后 3 秒自动重开。"
            : "自动重启已关闭。";
    }

    private void AutoBackup_Click(object sender, RoutedEventArgs e)
    {
        var enabled = AutoBackupBox.IsChecked == true;
        AppServices.Server.AutoBackup = enabled;
        WorldStatus.Text = enabled
            ? "自动备份已开启：每 30 分钟备份一次世界。"
            : "自动备份已关闭。";
    }

    private async void BackupWorlds_Click(object sender, RoutedEventArgs e)
    {
        WorldStatus.Text = "正在备份世界…";
        try
        {
            var path = await Task.Run(() => AppServices.Server.BackupWorlds());
            WorldStatus.Text = path is null
                ? "没有找到世界文件夹（world / world_nether / world_the_end），请先启动一次服务端。"
                : $"备份完成：{path}";
        }
        catch (Exception ex)
        {
            WorldStatus.Text = "备份失败：" + ex.Message;
        }
    }

    private void SendCommand_Click(object sender, RoutedEventArgs e) => SendConsoleCommand();

    private void CommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SendConsoleCommand();
    }

    private void SendConsoleCommand()
    {
        var command = CommandBox.Text.Trim();
        if (command.Length == 0) return;
        if (!AppServices.Server.SendCommand(command))
        {
            ServerStatus.Text = "服务端未运行，无法发送指令。";
            return;
        }
        CommandBox.Clear();
        ServerStatus.Text = "已发送指令：" + command;
        CommandBox.Focus();
    }

    private void WhitelistAdd_Click(object sender, RoutedEventArgs e) => ApplyWhitelist(true);

    private void WhitelistRemove_Click(object sender, RoutedEventArgs e) => ApplyWhitelist(false);

    private void ApplyWhitelist(bool enabled)
    {
        var name = WhitelistNameBox.Text.Trim();
        if (name.Length == 0)
        {
            PlayerStatus.Text = "请先输入白名单玩家名。";
            return;
        }
        if (AppServices.Server.CurrentDir is null)
        {
            PlayerStatus.Text = "请先部署服务端，再管理玩家权限。";
            return;
        }
        if (!AppServices.Server.SetWhitelist(name, enabled))
        {
            PlayerStatus.Text = "写入 whitelist.json 失败，请查看控制台日志。";
            return;
        }
        PlayerStatus.Text = enabled
            ? $"已把「{name}」加入白名单，重启服务端后生效。"
            : $"已把「{name}」移出白名单，重启服务端后生效。";
    }

    private void AddOp_Click(object sender, RoutedEventArgs e)
    {
        var name = OpNameBox.Text.Trim();
        if (name.Length == 0)
        {
            PlayerStatus.Text = "请先输入 OP 玩家名。";
            return;
        }
        if (AppServices.Server.CurrentDir is null)
        {
            PlayerStatus.Text = "请先部署服务端，再管理玩家权限。";
            return;
        }
        if (!AppServices.Server.AddOp(name))
        {
            PlayerStatus.Text = "写入 ops.json 失败，请查看控制台日志。";
            return;
        }
        PlayerStatus.Text = $"已把「{name}」设为管理员（level 4），重启服务端后生效。";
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
/// <summary>多开方案的一行：账户下拉 + 版本下拉 + 删除。</summary>
private readonly List<(ComboBox Account, ComboBox Instance, Grid Row)> _multiRows = new();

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

private void AddMultiRow(Account? account, Instance? instance)
{
    if (_accountItems.Count == 0 || _store.Instances.Count == 0)
    {
        UpdateMultiSelection();
        return;
    }

    var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

    var accountLabel = new TextBlock { Text = "账户", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
    var accountBox = new ComboBox
    {
        Style = (Style)FindResource("GlassComboBox"),
        ItemsSource = _accountItems,
        DisplayMemberPath = nameof(AccountItem.DisplayName),
        Height = 32,
        Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    var accountMatch = _accountItems.FirstOrDefault(item => account is not null && item.Account.Id == account.Id);
    accountBox.SelectedItem = accountMatch ?? _accountItems[0];

    var launchLabel = new TextBlock { Text = "启动", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
    var instanceBox = new ComboBox
    {
        Style = (Style)FindResource("GlassComboBox"),
        ItemsSource = _store.Instances,
        DisplayMemberPath = nameof(Instance.Name),
        Height = 32,
        Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    instanceBox.SelectedItem = instance is not null && _store.Instances.Contains(instance)
        ? instance
        : (_store.ActiveInstance is { } active && _store.Instances.Contains(active) ? active : _store.Instances[0]);

    var remove = new Button
    {
        Content = "✕",
        Style = (Style)FindResource("GhostButton"),
        Width = 32,
        Height = 30,
        HorizontalAlignment = HorizontalAlignment.Left,
        ToolTip = "移除这一行",
    };

    Grid.SetColumn(accountLabel, 0);
    Grid.SetColumn(accountBox, 1);
    Grid.SetColumn(launchLabel, 2);
    Grid.SetColumn(instanceBox, 3);
    Grid.SetColumn(remove, 4);
    row.Children.Add(accountLabel);
    row.Children.Add(accountBox);
    row.Children.Add(launchLabel);
    row.Children.Add(instanceBox);
    row.Children.Add(remove);

    var entry = (accountBox, instanceBox, row);
    _multiRows.Add(entry);
    MultiRowsPanel.Children.Add(row);

    remove.Click += (_, _) =>
    {
        _multiRows.Remove(entry);
        MultiRowsPanel.Children.Remove(row);
        UpdateMultiSelection();
    };
    accountBox.SelectionChanged += (_, _) => UpdateMultiSelection();
    instanceBox.SelectionChanged += (_, _) => UpdateMultiSelection();
    UpdateMultiSelection();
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
    var hint = new TextBlock
    {
        Text = _accountItems.Count == 0
            ? "先在「账户」页添加账户，再回来配置多开方案。"
            : "先在「版本」页创建并安装版本，再回来配置多开方案。",
        Margin = new Thickness(0, 8, 0, 8),
        Opacity = 0.75,
        TextWrapping = TextWrapping.Wrap,
    };
    MultiRowsPanel.Children.Add(hint);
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
        BackupsTitle.Visibility = _backups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BackupsEmpty.Visibility = _backups.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path } || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开备份失败：" + ex.Message);
        }
    }

    
    public sealed class BackupItem
    {
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public string Detail { get; init; } = "";
        public DateTime Time { get; init; }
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

        /// <summary>归属版本；游戏根目录存档为 null。</summary>
        public Instance? Instance { get; init; }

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
            }
        }

        public string FavoriteGlyph => IsFavorite ? "★" : "☆";
        public string FavoriteLabel => IsFavorite ? "取消收藏" : "收藏存档";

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

        /// <summary>账户头像：本地皮肤 / 已缓存的远程皮肤裁剪头颅，没有时回退内置默认头颅。</summary>
        public ImageSource? Avatar
            => PageImages.LoadHead(AccountSkins.ResolveLocalHeadSource(Account)) ?? PageImages.DefaultHead();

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
