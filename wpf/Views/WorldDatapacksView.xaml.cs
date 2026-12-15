using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;
using ModUpdate = LivelyCraft.Services.ModrinthClient.ModUpdate;

namespace LivelyCraft.Views;

/// <summary>
/// 「世界数据包」弹层（应用内模态卡片）：按存档管理原版数据包。
/// · 管理 &lt;存档&gt;/datapacks 里的 .zip 与文件夹：导入本地 zip、打开位置、删除；
/// · 版本数据包池：列出所属版本 datapacks 里尚未在世界的项，可单独 / 全部导入（只复制，不删池文件）；
/// · 检查更新：复用 <see cref="ModrinthClient.CheckLocalPackUpdatesAsync"/> 按 SHA1 查询 Modrinth，
///   更新前用 <see cref="WorldDatapackService.ResolveUpdateTarget"/> 校验旧文件与目标名冲突，
///   有 SHA1 的常规更新复用 <see cref="ModrinthClient.ApplyUpdateAsync"/> 下载替换（失败保留旧文件）；
///   无 SHA1 的更新走 Downloader 临时文件方案（避免 Downloader「已存在且无法校验」跳过同名替换）；
/// · 不写 options.txt：文件名变化后游戏通常在重新进入世界时重新识别；如未生效提示到游戏内数据包界面启用。
/// 游戏根目录存档（SaveItem.Instance 为 null）或所属版本目录不存在时，本地管理仍可用，
/// 但版本数据包池与更新检测禁用并在界面明示。
/// 扫描 / 导入 / 删除 / 更新都在后台线程执行，期间禁用会改动文件的操作并显示忙碌进度条。
/// </summary>
public partial class WorldDatapacksView : UserControl
{
    private readonly Store _store;
    private readonly Instance? _instance;
    private readonly string _worldName;
    private readonly string _worldDir;
    private readonly string _datapacksDir;
    private readonly string _instanceDir;
    private readonly ObservableCollection<WorldDatapackItem> _worldItems = new();
    private readonly ObservableCollection<WorldDatapackItem> _poolItems = new();
    private readonly CancellationTokenSource _cts = new();
    private List<ModUpdate> _updates = new();
    private bool _busy;
    private bool _closed;
    private bool _loadedOnce;
    private bool _hasScanned;
    private string _listError = "";
    private string _poolError = "";

    public WorldDatapacksView(Store store, GamesView.SaveItem save)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(save);

        _store = store;
        _worldDir = SafeFullPath(save.Path);
        _datapacksDir = WorldDatapackService.DatapacksDir(_worldDir);
        _worldName = string.IsNullOrWhiteSpace(save.Name)
            ? (_worldDir.Length > 0 && Path.GetFileName(_worldDir).Length > 0 ? Path.GetFileName(_worldDir) : "未命名世界")
            : save.Name.Trim();
        _instance = save.Instance;
        _instanceDir = _instance is null ? "" : SafeFullPath(PageUi.InstanceDir(store, _instance));

        InitializeComponent();
        WorldList.ItemsSource = _worldItems;
        PoolList.ItemsSource = _poolItems;

        ApplyStaticState();
        ApplyListState();
        ApplyPoolState();
        UpdateActions();
        SetStatus("正在读取数据包…");

        Loaded += async (_, _) =>
        {
            if (_loadedOnce || _closed) return;
            _loadedOnce = true;
            await RefreshAllAsync(initial: true);
        };
        // 关闭弹层 / 被新模态替换时取消仍在进行的检查与下载，避免后台任务继续跑。
        Unloaded += (_, _) =>
        {
            _closed = true;
            try { _cts.Cancel(); } catch { /* 取消失败不影响关闭 */ }
        };
    }

    /* ---------------- 运行状态 ---------------- */

    /// <summary>存档目录是否存在；不存在时本地导入 / 删除 / 打开目录都禁用。</summary>
    private bool WorldExistsNow => _worldDir.Length > 0 && _datapacksDir.Length > 0 && Directory.Exists(_worldDir);

    /// <summary>是否有关联的版本且版本目录仍在：版本数据包池与更新检测都依赖它。</summary>
    private bool InstanceReadyNow => _instance is not null && _instanceDir.Length > 0 && Directory.Exists(_instanceDir);

    private bool UpdatesAvailableNow => WorldExistsNow && InstanceReadyNow;

    private bool PoolAvailableNow => WorldExistsNow && InstanceReadyNow;

    /// <summary>版本数据包池目录（&lt;instanceDir&gt;/datapacks）；版本不可用时返回空串。</summary>
    private string PoolDirNow => InstanceReadyNow ? WorldDatapackService.DatapacksDir(_instanceDir) : "";

    private string BuildUpdatesDisabledReason()
    {
        if (!WorldExistsNow) return "存档目录不存在。";
        if (_instance is null) return "此存档未关联版本（游戏根目录存档），无法确定游戏版本。";
        if (!InstanceReadyNow) return "所属版本目录不存在。";
        return "当前状态不可用。";
    }

    private string BuildPoolDisabledReason()
    {
        if (!WorldExistsNow) return "存档目录不存在。";
        if (_instance is null) return "此存档未关联版本（游戏根目录存档），没有版本数据包池。";
        if (!InstanceReadyNow) return "所属版本目录不存在。";
        return "当前状态不可用。";
    }

    private string BuildInstanceLine()
    {
        if (_instance is null) return "所属版本：未关联（游戏根目录存档）· 版本数据包池与更新已禁用";
        var label = PageUi.InstanceDisplayName(_instance);
        return InstanceReadyNow
            ? $"所属版本：{label} · 版本数据包池与更新可用"
            : $"所属版本：{label} · 版本目录不存在，数据包池与更新已禁用";
    }

    /* ---------------- 状态刷新 ---------------- */

    /// <summary>顶部信息、受限提示、空态与更新不可用说明；不改变列表内容。</summary>
    private void ApplyStaticState()
    {
        WorldNameText.Text = _worldName;
        WorldNameText.ToolTip = _worldDir.Length > 0 ? _worldDir : null;
        WorldPathText.Text = "存档目录：" + ShortPath(_worldDir, 66);
        WorldPathText.ToolTip = _worldDir;
        InstanceText.Text = BuildInstanceLine();
        InstanceText.ToolTip = InstanceText.Text;

        var worldExists = WorldExistsNow;
        var instanceReady = InstanceReadyNow;
        if (!worldExists)
        {
            var notice = $"存档目录不存在：{(_worldDir.Length > 0 ? _worldDir : "（路径无效）")}。请确认存档是否被移动或删除；本地管理与导入已禁用。";
            if (_instance is not null && !instanceReady) notice += $" 所属版本目录也不存在：{_instanceDir}。";
            SetNotice(notice, error: true);
        }
        else if (_instance is null)
        {
            SetNotice("此存档在游戏根目录中，没有关联版本：仍可管理 / 导入 / 删除本地数据包，但版本数据包池与更新检测已禁用。", error: false);
        }
        else if (!instanceReady)
        {
            SetNotice($"所属版本目录不存在：{_instanceDir}。仍可管理本地数据包，但版本数据包池与更新检测已禁用。", error: false);
        }
        else
        {
            NoticeCard.Visibility = Visibility.Collapsed;
            NoticeText.Text = "";
        }

        // 空态文案（是否显示由 ApplyListState 根据「已扫描 + 列表为空」决定）
        if (_listError.Length > 0)
        {
            WorldEmptyTitle.Text = "读取数据包失败";
            WorldEmptyDesc.Text = "读取世界数据包目录失败：" + _listError;
        }
        else if (!worldExists)
        {
            WorldEmptyTitle.Text = "存档目录不存在";
            WorldEmptyDesc.Text = "找不到存档目录，无法读取或导入数据包。请确认存档是否被移动或删除，然后点右上角「刷新」重试。";
        }
        else
        {
            WorldEmptyTitle.Text = "还没有数据包";
            WorldEmptyDesc.Text = "把 .zip 数据包或解压后的文件夹放进这个世界的 datapacks 目录，或点下方按钮导入；也可以从版本数据包池导入。";
        }

        // 更新不可用说明（无实例 / 版本目录不存在 / 存档目录不存在）
        string? updatesHint = null;
        if (!worldExists)
        {
            updatesHint = "更新检测已禁用：存档目录不存在，请确认存档是否被移动或删除。";
        }
        else if (_instance is null)
        {
            updatesHint = "更新检测已禁用：此存档未关联版本（游戏根目录存档），无法按游戏版本向 Modrinth 查询；仍可手动导入 / 删除数据包。";
        }
        else if (!instanceReady)
        {
            updatesHint = "更新检测已禁用：所属版本目录不存在，请先确认版本文件是否还在；仍可手动导入 / 删除数据包。";
        }
        UpdatesUnavailableHint.Text = updatesHint ?? "";
        UpdatesUnavailableHint.Visibility = updatesHint is null ? Visibility.Collapsed : Visibility.Visible;

        // 更新不可用（例如版本目录被删）时收起旧更新结果，避免点「更新」才发现不可用。
        if (!UpdatesAvailableNow && _updates.Count > 0)
        {
            _updates.Clear();
            BindUpdates();
        }
    }

    private void SetNotice(string text, bool error)
    {
        NoticeText.Text = text;
        NoticeCard.Visibility = Visibility.Visible;
        if (TryFindResource(error ? "RedSoftBrush" : "AccentSoftBrush") is Brush background) NoticeCard.Background = background;
        if (TryFindResource(error ? "RedBrush" : "AccentBrush") is Brush border) NoticeCard.BorderBrush = border;
        if (TryFindResource(error ? "RedBrush" : "AccentTextBrush") is Brush foreground)
        {
            NoticeIcon.Foreground = foreground;
            NoticeText.Foreground = foreground;
        }
    }

    /// <summary>世界数据包列表 / 空态 / 工具条汇总。</summary>
    private void ApplyListState()
    {
        var empty = _worldItems.Count == 0;
        WorldList.Visibility = _hasScanned && !empty ? Visibility.Visible : Visibility.Collapsed;
        WorldEmptyState.Visibility = _hasScanned && empty ? Visibility.Visible : Visibility.Collapsed;
        var summary = BuildSummaryText();
        SummaryText.Text = summary;
        SummaryText.ToolTip = summary;
    }

    private string BuildSummaryText()
    {
        if (!_hasScanned) return "正在读取…";
        if (_listError.Length > 0) return "读取数据包失败";
        if (!WorldExistsNow) return "存档目录不存在";
        if (_worldItems.Count == 0) return "还没有数据包";

        var zips = 0;
        var folders = 0;
        long total = 0;
        foreach (var item in _worldItems)
        {
            if (item.IsDirectory) folders++;
            else zips++;
            total += Math.Max(0, item.Bytes);
        }
        var parts = new List<string> { $"共 {_worldItems.Count} 项" };
        if (zips > 0 && folders > 0) parts.Add($"zip {zips} / 文件夹 {folders}");
        else if (zips > 0) parts.Add($"zip {zips}");
        else if (folders > 0) parts.Add($"文件夹 {folders}");
        parts.Add("合计 " + WorldDatapackService.FormatSize(total));
        return string.Join(" · ", parts);
    }

    /// <summary>版本数据包池区域：列表 / 提示 / 汇总。</summary>
    private void ApplyPoolState()
    {
        var instanceReady = InstanceReadyNow;
        var worldExists = WorldExistsNow;
        var poolAvailable = instanceReady && worldExists;
        string? hint = null;

        if (!worldExists)
        {
            hint = "版本数据包池不可用：存档目录不存在。";
        }
        else if (_instance is null)
        {
            hint = "版本数据包池不可用：此存档在游戏根目录中，没有关联版本；仍可管理本地数据包。";
        }
        else if (!instanceReady)
        {
            hint = $"版本数据包池不可用：所属版本目录不存在（{_instanceDir}）。";
        }
        else if (_poolError.Length > 0)
        {
            hint = "读取版本数据包池失败：" + _poolError;
        }
        else
        {
            var poolDir = PoolDirNow;
            if (poolDir.Length == 0)
            {
                hint = "版本数据包池不可用：无法确定版本目录。";
            }
            else if (!Directory.Exists(poolDir))
            {
                hint = $"版本数据包池目录不存在：{poolDir}。在下载页把数据包装到这个版本后，这里会列出可导入项。";
            }
            else if (_poolItems.Count == 0)
            {
                hint = _hasScanned
                    ? "池中没有可导入的数据包（池为空，或池中的项都已在这个世界里）。"
                    : "正在读取版本数据包池…";
            }
        }

        PoolHint.Text = hint ?? "";
        PoolHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
        PoolList.Visibility = poolAvailable && _poolItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PoolSummary.Text = poolAvailable && _poolItems.Count > 0 ? $"可导入 {_poolItems.Count} 项" : "";
        var currentPoolDir = PoolDirNow;
        PoolSummary.ToolTip = poolAvailable && currentPoolDir.Length > 0 && Directory.Exists(currentPoolDir)
            ? "来源：" + currentPoolDir
            : null;
    }

    /// <summary>根据忙碌状态、目录是否可用、是否有可更新 / 可导入项统一启用 / 禁用按钮与列表。</summary>
    private void UpdateActions()
    {
        var busy = _busy;
        var worldReady = WorldExistsNow;
        var updatesAvailable = UpdatesAvailableNow;
        var poolAvailable = PoolAvailableNow;

        CheckUpdatesButton.IsEnabled = !busy && updatesAvailable;
        CheckUpdatesButton.ToolTip = updatesAvailable
            ? "按设置里的更新通道向 Modrinth 查询世界里的 .zip 数据包（解压后的文件夹不参与）"
            : "更新检测不可用：" + BuildUpdatesDisabledReason();

        ImportLocalButton.IsEnabled = !busy && worldReady;
        ImportLocalButton.ToolTip = worldReady
            ? "选择一个或多个 .zip 数据包复制到这个世界的 datapacks 目录（重名自动加序号）"
            : "存档目录不存在，无法导入数据包。";
        EmptyImportButton.IsEnabled = !busy && worldReady;

        OpenDirButton.IsEnabled = !busy && worldReady;
        OpenDirButton.ToolTip = worldReady
            ? "在资源管理器中打开这个世界的 datapacks 目录（不存在时会创建）"
            : "存档目录不存在，无法打开数据包目录。";
        EmptyOpenButton.IsEnabled = !busy && worldReady;

        RefreshButton.IsEnabled = !busy;
        WorldList.IsEnabled = !busy;
        UpdatesList.IsEnabled = !busy;
        ApplyAllUpdatesButton.IsEnabled = !busy && updatesAvailable && _updates.Count > 0;
        CloseUpdatesButton.IsEnabled = !busy;
        PoolList.IsEnabled = !busy && poolAvailable;
        ImportAllPoolButton.IsEnabled = !busy && poolAvailable && _poolItems.Count > 0;
        ImportAllPoolButton.ToolTip = poolAvailable
            ? "把版本数据包池中尚未在世界的项全部复制到这个世界（不删除池文件）"
            : "版本数据包池不可用：" + BuildPoolDisabledReason();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
        UpdateStatusPanel();
    }

    private void SetStatus(string? message, bool warning = false)
    {
        StatusText.Text = (message ?? "").Trim();
        if (TryFindResource(warning ? "RedBrush" : "MutedBrush") is Brush brush) StatusText.Foreground = brush;
        UpdateStatusPanel();
    }

    private void UpdateStatusPanel()
    {
        StatusPanel.Visibility = _busy || StatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /* ---------------- 扫描 / 刷新 ---------------- */

    /// <summary>后台扫描世界 datapacks 与版本数据包池，回到 UI 线程后更新集合与界面状态（不管理 _busy）。</summary>
    private async Task ScanAndBindAsync()
    {
        var datapacksDir = _datapacksDir;
        var worldDir = _worldDir;
        var instanceDir = _instanceDir;
        var poolDir = PoolDirNow;
        var worldExists = worldDir.Length > 0 && datapacksDir.Length > 0 && Directory.Exists(worldDir);
        var instanceReady = _instance is not null && instanceDir.Length > 0 && Directory.Exists(instanceDir);
        var scanPool = instanceReady && worldExists && poolDir.Length > 0;

        var result = await Task.Run(() =>
        {
            var world = WorldDatapackService.ScanDatapacks(datapacksDir);
            var poolItems = new List<WorldDatapackItem>();
            var poolError = "";
            if (scanPool)
            {
                var pool = WorldDatapackService.ScanPoolDatapacks(datapacksDir, poolDir);
                poolItems = pool.Items;
                poolError = pool.Error;
            }
            return (World: world, PoolItems: poolItems, PoolError: poolError);
        });
        if (_closed) return;

        _listError = result.World.Error ?? "";
        _poolError = result.PoolError ?? "";
        _worldItems.Clear();
        foreach (var item in result.World.Items) _worldItems.Add(item);
        _poolItems.Clear();
        foreach (var item in result.PoolItems) _poolItems.Add(item);
        _hasScanned = true;

        ApplyStaticState();
        ApplyListState();
        ApplyPoolState();
        PruneUpdates();
        UpdateActions();
    }

    private async Task RefreshAllAsync(bool initial)
    {
        if (_busy || _closed) return;
        SetBusy(true);
        try
        {
            SetStatus(initial ? "正在读取数据包…" : "正在刷新数据包…");
            await ScanAndBindAsync();
            if (_closed) return;

            if (_listError.Length > 0)
            {
                SetStatus("读取世界数据包失败：" + _listError, warning: true);
            }
            else if (!WorldExistsNow)
            {
                SetStatus("存档目录不存在，无法读取或导入数据包。请确认存档是否被移动或删除。", warning: true);
            }
            else if (!InstanceReadyNow)
            {
                SetStatus(_instance is null
                    ? "数据包列表已就绪；此存档未关联版本，版本数据包池与更新检测已禁用。"
                    : "数据包列表已就绪；所属版本目录不存在，版本数据包池与更新检测已禁用。");
            }
            else
            {
                SetStatus(initial ? "数据包列表已就绪。" : "已刷新数据包列表。");
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("刷新世界数据包失败：" + ex);
            if (_closed) return;
            SetStatus("刷新数据包失败：" + ex.Message, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        await RefreshAllAsync(initial: false);
    }

    /* ---------------- 更新面板 ---------------- */

    private void BindUpdates()
    {
        UpdatesList.ItemsSource = null;
        UpdatesList.ItemsSource = _updates;
        UpdatesSummary.Text = $"{_updates.Count} 个";
        UpdatesCard.Visibility = _updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
    }

    /// <summary>旧文件已经不存在（被手动删除 / 改名）的更新条目从面板移除，避免点「更新」才报错。</summary>
    private void PruneUpdates()
    {
        if (_updates.Count == 0) return;
        if (_updates.RemoveAll(update => !IsUpdateStillValid(update)) > 0) BindUpdates();
    }

    private bool IsUpdateStillValid(ModUpdate update)
    {
        var oldPath = SafeFullPath(update.FilePath);
        if (oldPath.Length == 0 || _datapacksDir.Length == 0) return false;
        if (!WorldDatapackService.IsTopLevelDatapackEntry(_datapacksDir, oldPath)) return false;
        if (!oldPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        return File.Exists(oldPath) && !Directory.Exists(oldPath);
    }

    /// <summary>
    /// 把更新条目的目标文件名归一化为实际会使用的名字（非法 / 非 .zip / 仅大小写不同时回退旧名），
    /// 保证「新文件名：…」提示与实际落盘一致。
    /// </summary>
    private static ModUpdate NormalizeUpdate(ModUpdate update)
    {
        var oldName = Path.GetFileName(update.FilePath);
        if (oldName.Length == 0) return update;
        var effective = WorldDatapackService.SafeUpdateFileName(update.DownloadFileName, oldName);
        if (string.Equals(effective, oldName, StringComparison.OrdinalIgnoreCase)) effective = oldName;
        if (string.Equals(effective, update.DownloadFileName, StringComparison.Ordinal)) return update;
        return new ModUpdate
        {
            FilePath = update.FilePath,
            Version = update.Version,
            VersionType = update.VersionType,
            DownloadUrl = update.DownloadUrl,
            DownloadFileName = effective,
            Sha1 = update.Sha1,
        };
    }

    /// <summary>把更新条目收敛成可执行的一次更新（安全目标名 + 冲突校验）；失败时给出可直接展示的原因。</summary>
    private bool TryPrepareUpdate(
        ModUpdate update,
        out ModUpdate applyUpdate,
        out string targetPath,
        out string targetName,
        out string oldPath,
        out string oldName,
        out string error)
    {
        applyUpdate = update;
        targetPath = "";
        targetName = "";
        oldPath = SafeFullPath(update.FilePath);
        oldName = oldPath.Length > 0 ? Path.GetFileName(oldPath) : update.FileName;
        error = "";

        if (!UpdatesAvailableNow)
        {
            error = BuildUpdatesDisabledReason();
            return false;
        }
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            error = "缺少下载地址。";
            return false;
        }
        if (oldPath.Length == 0 || oldName.Length == 0)
        {
            error = "旧数据包路径无效。";
            return false;
        }

        // 下载文件名不安全 / 不是 .zip 时回退到旧文件名；再用 ResolveUpdateTarget 做严格的旧文件与冲突校验。
        var requested = WorldDatapackService.SafeUpdateFileName(update.DownloadFileName, oldName);
        var target = WorldDatapackService.ResolveUpdateTarget(_datapacksDir, oldPath, requested, update.Sha1);
        if (!target.Ok)
        {
            error = target.Error;
            return false;
        }

        targetPath = target.TargetPath;
        targetName = target.TargetName;
        applyUpdate = new ModUpdate
        {
            FilePath = oldPath,
            Version = update.Version,
            VersionType = update.VersionType,
            DownloadUrl = update.DownloadUrl,
            DownloadFileName = targetName,
            Sha1 = update.Sha1,
        };
        return true;
    }

    /// <summary>
    /// 执行一次已经校验过的更新：
    /// · 有 SHA1 时复用 ApplyUpdateAsync（下载到目标文件，文件名不同时删除旧文件，失败保留旧文件）；
    /// · 无 SHA1 时走 <see cref="ApplyUpdateWithoutSha1Async"/>（先下到临时文件再替换，避免 Downloader
    ///   把已存在的同名旧文件当成「已下载」而跳过）。
    /// 返回 Ok / 旧文件是否未能删除（被占用）/ 旧文件是否已不存在 / 失败原因；不负责 UI 状态。
    /// </summary>
    private async Task<(bool Ok, bool OldKept, bool OldMissing, string Error)> ApplyPreparedUpdateAsync(
        ModUpdate applyUpdate, string targetPath, string oldPath, string oldName, string targetName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(applyUpdate.Sha1))
            {
                return await ApplyUpdateWithoutSha1Async(applyUpdate, targetPath, oldPath, oldName, targetName);
            }

            var ok = await AppServices.Modrinth.ApplyUpdateAsync(applyUpdate, _cts.Token);
            if (_closed) return (false, false, false, "");
            if (!ok)
            {
                // ApplyUpdateAsync 内部已把详细错误写入启动器日志；旧文件在失败时保留。
                return (false, false, !File.Exists(oldPath), "下载或校验未通过，旧文件已保留；详情见启动器日志。");
            }

            var renamed = !string.Equals(targetName, oldName, StringComparison.OrdinalIgnoreCase);
            var oldKept = renamed && File.Exists(oldPath);
            if (!File.Exists(targetPath))
            {
                return (false, oldKept, !File.Exists(oldPath), "下载完成但未找到新文件，旧文件已保留。");
            }
            return (true, oldKept, false, "");
        }
        catch (Exception ex)
        {
            AppServices.Log($"更新世界数据包失败（{oldName}）：{ex}");
            return (false, false, !File.Exists(oldPath), ex.Message);
        }
    }

    /// <summary>
    /// 无 SHA1 的更新：先下载到 datapacks 下的 .lcl-update-*.tmp 临时文件，确认非空后再替换 / 移动到目标；
    /// 同名替换使用覆盖移动，新文件名不同时使用不覆盖移动并在成功后删除旧文件；任一步失败都保留旧文件。
    /// 临时文件与 .part 在 finally 里清理（取消也不留下半截目标）。
    /// </summary>
    private async Task<(bool Ok, bool OldKept, bool OldMissing, string Error)> ApplyUpdateWithoutSha1Async(
        ModUpdate applyUpdate, string targetPath, string oldPath, string oldName, string targetName)
    {
        var temp = Path.Combine(_datapacksDir, ".lcl-update-" + Guid.NewGuid().ToString("N") + ".tmp");
        var sameTarget = string.Equals(targetPath, oldPath, StringComparison.OrdinalIgnoreCase);
        if (!WorldDatapackService.IsTopLevelDatapackEntry(_datapacksDir, targetPath))
        {
            return (false, false, !File.Exists(oldPath), "新文件目标不在世界数据包目录中，已取消更新。");
        }
        try
        {
            await new Downloader("official", 1).RunAsync(new[]
            {
                new DownloadTask { Url = applyUpdate.DownloadUrl, Dest = temp },
            }, $"更新数据包 {targetName}", _cts.Token);
            if (_closed) return (false, false, false, "");
            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
            {
                return (false, false, !File.Exists(oldPath), "下载完成但没有找到有效的新文件，旧文件已保留。");
            }

            File.Move(temp, targetPath, overwrite: sameTarget);
            if (!sameTarget)
            {
                try
                {
                    File.Delete(oldPath);
                }
                catch (Exception ex)
                {
                    // 新文件已经就绪，旧文件删不掉不影响新包生效；由调用方提示手动清理。
                    AppServices.Log($"删除旧数据包失败（{oldName}）：{ex.Message}");
                    return (true, true, false, "");
                }
            }
            return (true, false, false, "");
        }
        catch (OperationCanceledException)
        {
            return (false, false, !File.Exists(oldPath), "更新已取消，旧文件已保留。");
        }
        catch (Exception ex)
        {
            AppServices.Log($"更新世界数据包失败（{oldName}）：{ex}");
            return (false, false, !File.Exists(oldPath), ex.Message);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理失败不掩盖原错误 */ }
            try { if (File.Exists(temp + ".part")) File.Delete(temp + ".part"); } catch { /* 清理失败不掩盖原错误 */ }
        }
    }

    private async Task HandleUpdatePreparationFailureAsync(ModUpdate update, string error)
    {
        var oldPath = SafeFullPath(update.FilePath);
        if (oldPath.Length == 0 || !File.Exists(oldPath))
        {
            _updates.Remove(update);
            BindUpdates();
            await ScanAndBindAsync();
            if (_closed) return;
            var stale = "更新失败：旧数据包已经不存在，已刷新列表。";
            SetStatus(stale, warning: true);
            MainWindow.ShowToast(stale, warning: true);
            return;
        }

        var message = "无法更新数据包：" + error;
        SetStatus(message, warning: true);
        MainWindow.ShowToast(message, warning: true);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (!UpdatesAvailableNow)
        {
            var reason = "更新检测不可用：" + BuildUpdatesDisabledReason();
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }

        // 只查世界 datapacks 顶层的 .zip；解压后的文件夹没有稳定的 SHA1，不参与检查。
        var zipPaths = _worldItems
            .Where(item => item.IsZip)
            .Select(item => item.Path)
            .Where(File.Exists)
            .ToList();
        if (zipPaths.Count == 0)
        {
            _updates.Clear();
            BindUpdates();
            SetStatus("世界里没有 .zip 数据包，无法按 SHA1 检查更新（解压后的文件夹不参与检查）。", warning: true);
            return;
        }

        var instance = _instance!;
        SetBusy(true);
        SetStatus("正在检查数据包更新…");
        try
        {
            var updates = await Task.Run(() => AppServices.Modrinth.CheckLocalPackUpdatesAsync(
                zipPaths, instance.Version, _store.Settings.ModUpdateChannel, "datapack", _cts.Token));
            if (_closed) return;

            // 等待期间文件可能被外部删除 / 改名：只保留仍然有效的更新条目。
            // 下载文件名不安全 / 非 .zip 时实际会回退旧名，这里先把条目归一化，让面板上的「新文件名」与实际一致。
            _updates = updates.Where(IsUpdateStillValid).Select(NormalizeUpdate).ToList();
            BindUpdates();
            if (_updates.Count == 0)
            {
                SetStatus("没有发现可更新的数据包（仅支持 Modrinth 上架且按 SHA1 识别的 .zip；文件夹不参与检查）。");
            }
            else
            {
                SetStatus($"发现 {_updates.Count} 个可更新的数据包，可在下方逐个更新或全部更新。");
                MainWindow.ShowToast($"发现 {_updates.Count} 个可更新的数据包");
                UpdatesCard.BringIntoView();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed) SetStatus("已取消检查更新。");
        }
        catch (Exception ex)
        {
            AppServices.Log("检查世界数据包更新失败：" + ex);
            if (_closed) return;
            _updates = new List<ModUpdate>();
            BindUpdates();
            var error = "检查数据包更新失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ApplyUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (sender is not FrameworkElement { Tag: ModUpdate update }) return;

        if (!UpdatesAvailableNow)
        {
            var reason = "更新检测不可用：" + BuildUpdatesDisabledReason();
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }
        if (!TryPrepareUpdate(update, out var applyUpdate, out var targetPath, out var targetName, out var oldPath, out var oldName, out var error))
        {
            await HandleUpdatePreparationFailureAsync(update, error);
            return;
        }

        var renamed = !string.Equals(targetName, oldName, StringComparison.OrdinalIgnoreCase);
        var confirm =
            $"更新数据包「{oldName}」到 {update.Version}？\n\n"
            + "会下载新版本并替换旧文件；下载或校验失败时保留旧文件。\n"
            + (renamed ? $"新文件名：「{targetName}」；更新成功后会删除旧文件「{oldName}」，旧文件删不掉时会提示手动清理。\n" : "")
            + "不会修改 options.txt；更新后请重新进入世界，如未生效请在游戏内「数据包」界面启用。";
        if (!MessageDialog.Confirm(Window.GetWindow(this), "更新数据包", confirm, "更新", "取消")) return;

        SetBusy(true);
        SetStatus($"正在更新数据包 {oldName}…");
        try
        {
            var (ok, oldKept, oldMissing, applyError) = await ApplyPreparedUpdateAsync(
                applyUpdate, targetPath, oldPath, oldName, targetName);
            if (_closed) return;

            if (!ok)
            {
                if (oldMissing)
                {
                    _updates.Remove(update);
                    BindUpdates();
                    await ScanAndBindAsync();
                    if (_closed) return;
                    var stale = $"更新数据包「{oldName}」失败：旧文件已不存在，已刷新列表。";
                    SetStatus(stale, warning: true);
                    MainWindow.ShowToast("更新失败：旧数据包已不存在，已刷新列表。", warning: true);
                }
                else
                {
                    SetStatus($"更新数据包「{oldName}」失败：{applyError}", warning: true);
                    MainWindow.ShowToast($"更新数据包「{oldName}」失败，旧文件已保留。", warning: true);
                }
                return;
            }

            _updates.Remove(update);
            BindUpdates();
            await ScanAndBindAsync();
            if (_closed) return;

            if (oldKept)
            {
                var message = $"新数据包「{targetName}」已就绪，但旧文件「{oldName}」未能删除（可能被游戏占用），请关闭游戏后手动清理。";
                AppServices.Log(message);
                SetStatus(message, warning: true);
                MainWindow.ShowToast($"已更新，但旧文件「{oldName}」未删除，请手动清理。", warning: true);
            }
            else
            {
                var message = renamed
                    ? $"已更新数据包「{oldName}」→「{targetName}」（{update.Version}）。请重新进入世界。"
                    : $"已更新数据包「{oldName}」（{update.Version}）。请重新进入世界。";
                SetStatus(message);
                MainWindow.ShowToast($"已更新数据包「{oldName}」");
            }
        }
        catch (Exception ex)
        {
            AppServices.Log($"更新数据包失败（{oldName}）：{ex}");
            if (_closed) return;
            SetStatus("更新数据包失败：" + ex.Message, warning: true);
            MainWindow.ShowToast("更新数据包失败：" + ex.Message, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ApplyAllUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (!UpdatesAvailableNow)
        {
            var reason = "更新检测不可用：" + BuildUpdatesDisabledReason();
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }
        var pending = _updates.ToList();
        if (pending.Count == 0) return;

        if (!MessageDialog.Confirm(Window.GetWindow(this), "更新全部数据包",
                $"依次更新 {pending.Count} 个数据包？\n\n会逐个下载并替换旧文件（不写 options.txt，新文件名不同时会删除旧文件）；单个失败不会中断后面的更新，失败时保留旧文件。期间不要关闭启动器；更新后请重新进入世界。",
                "全部更新", "取消"))
        {
            return;
        }

        SetBusy(true);
        var succeeded = 0;
        var failed = 0;
        var oldKeptNames = new List<string>();
        var lastError = "";
        try
        {
            for (var index = 0; index < pending.Count; index++)
            {
                if (_closed) return;
                var update = pending[index];
                if (!TryPrepareUpdate(update, out var applyUpdate, out var targetPath, out var targetName, out var oldPath, out var oldName, out var prepareError))
                {
                    failed++;
                    lastError = prepareError;
                    if (oldPath.Length == 0 || !File.Exists(oldPath))
                    {
                        _updates.Remove(update);
                        BindUpdates();
                    }
                    continue;
                }

                SetStatus($"正在更新数据包 {oldName}（{index + 1}/{pending.Count}）…");
                var (ok, oldKept, oldMissing, applyError) = await ApplyPreparedUpdateAsync(
                    applyUpdate, targetPath, oldPath, oldName, targetName);
                if (_closed) return;

                if (ok)
                {
                    succeeded++;
                    _updates.Remove(update);
                    if (oldKept) oldKeptNames.Add(oldName);
                }
                else
                {
                    failed++;
                    lastError = applyError;
                    if (oldMissing) _updates.Remove(update);
                }
                BindUpdates();
            }

            await ScanAndBindAsync();
            if (_closed) return;

            var message = $"已更新 {succeeded} 个数据包";
            if (failed > 0) message += $"，失败 {failed} 个" + (lastError.Length > 0 ? $"（{lastError}）" : "");
            if (oldKeptNames.Count > 0)
                message += $"；旧文件未能删除：{string.Join("、", oldKeptNames.Take(3))}（请关闭游戏后手动清理）";
            message += "。请重新进入世界。";
            var warning = failed > 0 || oldKeptNames.Count > 0;
            SetStatus(message, warning: warning);
            if (succeeded == 0 && failed == 0)
            {
                MainWindow.ShowToast("没有可更新的数据包。");
            }
            else
            {
                MainWindow.ShowToast(warning
                        ? $"已更新 {succeeded} 个，失败 {failed} 个（见状态）"
                        : $"已更新 {succeeded} 个数据包",
                    warning: warning);
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("批量更新世界数据包失败：" + ex);
            if (_closed) return;
            SetStatus("批量更新数据包失败：" + ex.Message, warning: true);
            MainWindow.ShowToast("批量更新数据包失败：" + ex.Message, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CloseUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (_updates.Count == 0) return;
        _updates.Clear();
        BindUpdates();
        SetStatus("已收起更新列表；需要时可以重新点「检查更新」。");
    }

    /* ---------------- 本地导入 / 打开 / 删除 ---------------- */

    private async void ImportLocal_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (!WorldExistsNow)
        {
            ApplyStaticState();
            UpdateActions();
            var reason = "存档目录不存在，无法导入数据包。";
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入本地数据包",
            Filter = "数据包 (*.zip)|*.zip",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;

        var files = dialog.FileNames
            .Where(path => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
        {
            SetStatus("只能导入 .zip 数据包。", warning: true);
            return;
        }

        SetBusy(true);
        SetStatus(files.Count == 1 ? "正在导入数据包…" : $"正在导入 {files.Count} 个数据包…");
        try
        {
            var result = await Task.Run(() => WorldDatapackService.ImportLocalZips(_datapacksDir, files, _cts.Token));
            if (_closed) return;
            await ScanAndBindAsync();
            if (_closed) return;
            ReportImportResult(result);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) SetStatus("已取消导入。");
        }
        catch (Exception ex)
        {
            AppServices.Log("导入本地数据包失败：" + ex);
            if (_closed) return;
            var error = "导入数据包失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (!WorldExistsNow)
        {
            ApplyStaticState();
            UpdateActions();
            var reason = "存档目录不存在，无法打开数据包目录。";
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }
        try
        {
            Directory.CreateDirectory(_datapacksDir);
            Process.Start(new ProcessStartInfo { FileName = _datapacksDir, UseShellExecute = true });
            SetStatus("已打开数据包目录：" + _datapacksDir);
        }
        catch (Exception ex)
        {
            AppServices.Log("打开数据包目录失败：" + ex);
            var error = "打开数据包目录失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
    }

    private async void OpenItemLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (sender is not FrameworkElement { Tag: WorldDatapackItem item }) return;
        try
        {
            if (item.IsDirectory && Directory.Exists(item.Path))
            {
                Process.Start(new ProcessStartInfo { FileName = item.Path, UseShellExecute = true });
                SetStatus("已打开数据包文件夹：" + item.Path);
                return;
            }
            if (!item.IsDirectory && File.Exists(item.Path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\"") { UseShellExecute = true });
                SetStatus("已在资源管理器中显示：" + item.Path);
                return;
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("打开数据包位置失败：" + ex);
            var error = "打开数据包位置失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
            return;
        }

        // 文件 / 文件夹已不存在：刷新列表，避免留下失效行。
        await RefreshAllAsync(initial: false);
        if (_closed) return;
        SetStatus("这个数据包已经不存在，列表已刷新。", warning: true);
    }

    private async void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (sender is not FrameworkElement { Tag: WorldDatapackItem item }) return;
        if (!WorldExistsNow)
        {
            var reason = "存档目录不存在，无法删除数据包。";
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }
        if (!WorldDatapackService.IsTopLevelDatapackEntry(_datapacksDir, item.Path))
        {
            var reason = "只能删除世界数据包目录里的项，已拒绝操作。";
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }

        var exists = item.IsDirectory ? Directory.Exists(item.Path) : File.Exists(item.Path);
        if (!exists)
        {
            await RefreshAllAsync(initial: false);
            if (_closed) return;
            SetStatus("这个数据包已经不存在，列表已刷新。", warning: true);
            return;
        }

        var kind = item.IsDirectory ? "文件夹" : "数据包";
        var confirm = item.IsDirectory
            ? $"确定删除世界数据包文件夹「{item.Name}」吗？\n\n文件夹里的所有文件都会被删除，且无法恢复（不会进入回收站）。\n只影响这个存档，不会删除版本数据包池里的文件。"
            : $"确定删除世界数据包「{item.Name}」吗？\n\n删除后无法恢复（不会进入回收站）。\n只影响这个存档，不会删除版本数据包池里的文件。";
        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除数据包", confirm, "删除", "取消")) return;

        SetBusy(true);
        SetStatus($"正在删除{kind}「{item.Name}」…");
        try
        {
            var result = await Task.Run(() =>
            {
                var deleted = WorldDatapackService.DeleteDatapack(_datapacksDir, item.Path, out var deleteError);
                return (Deleted: deleted, Error: deleteError);
            });
            if (_closed) return;
            await ScanAndBindAsync();
            if (_closed) return;

            if (!result.Deleted)
            {
                var failure = $"删除{kind}「{item.Name}」失败：{result.Error}";
                AppServices.Log(failure);
                SetStatus(failure, warning: true);
                MainWindow.ShowToast(failure, warning: true);
                return;
            }

            var done = $"已删除{kind}「{item.Name}」。";
            SetStatus(done);
            MainWindow.ShowToast(done);
        }
        catch (Exception ex)
        {
            AppServices.Log($"删除世界数据包失败（{item.Name}）：{ex}");
            if (_closed) return;
            var error = "删除数据包失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /* ---------------- 版本数据包池 ---------------- */

    private async void ImportPoolItem_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (sender is not FrameworkElement { Tag: WorldDatapackItem item }) return;
        if (!PoolAvailableNow)
        {
            ApplyStaticState();
            ApplyPoolState();
            UpdateActions();
            var reason = "版本数据包池不可用：" + BuildPoolDisabledReason();
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }

        var poolDir = PoolDirNow;
        if (poolDir.Length == 0 || !WorldDatapackService.IsTopLevelDatapackEntry(poolDir, item.Path))
        {
            await RefreshAllAsync(initial: false);
            if (_closed) return;
            SetStatus("这个条目不在版本数据包池目录里，已刷新列表。", warning: true);
            MainWindow.ShowToast("导入失败：条目不在版本数据包池目录中，已刷新。", warning: true);
            return;
        }

        SetBusy(true);
        SetStatus($"正在导入「{item.Name}」到世界…");
        try
        {
            var result = await Task.Run(() => WorldDatapackService.ImportPoolItems(
                _datapacksDir, poolDir, new[] { item }, _cts.Token));
            if (_closed) return;
            await ScanAndBindAsync();
            if (_closed) return;
            ReportImportResult(result);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) SetStatus("已取消导入。");
        }
        catch (Exception ex)
        {
            AppServices.Log("从版本数据包池导入失败：" + ex);
            if (_closed) return;
            var error = "导入数据包失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ImportAllPool_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (!PoolAvailableNow)
        {
            ApplyStaticState();
            ApplyPoolState();
            UpdateActions();
            var reason = "版本数据包池不可用：" + BuildPoolDisabledReason();
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }

        var pending = _poolItems.ToList();
        if (pending.Count == 0)
        {
            SetStatus("版本数据包池里没有可导入的数据包。", warning: true);
            return;
        }
        var poolDir = PoolDirNow;
        if (poolDir.Length == 0)
        {
            SetStatus("版本数据包池不可用：" + BuildPoolDisabledReason(), warning: true);
            return;
        }

        var confirm =
            $"把版本数据包池里的 {pending.Count} 项全部导入到世界「{_worldName}」？\n\n"
            + "只复制到存档的 datapacks 目录，不会删除池里的文件；世界已有同名项会跳过。\n"
            + "导入后需要重新进入世界才会生效。";
        if (!MessageDialog.Confirm(Window.GetWindow(this), "导入全部数据包", confirm, "全部导入", "取消")) return;

        if (!PoolAvailableNow)
        {
            var reason = "版本数据包池不可用：" + BuildPoolDisabledReason();
            SetStatus(reason, warning: true);
            MainWindow.ShowToast(reason, warning: true);
            return;
        }

        SetBusy(true);
        SetStatus($"正在导入 {pending.Count} 个数据包到世界…");
        try
        {
            var result = await Task.Run(() => WorldDatapackService.ImportPoolItems(
                _datapacksDir, poolDir, pending, _cts.Token));
            if (_closed) return;
            await ScanAndBindAsync();
            if (_closed) return;
            ReportImportResult(result);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) SetStatus("已取消导入。");
        }
        catch (Exception ex)
        {
            AppServices.Log("批量导入版本数据包池失败：" + ex);
            if (_closed) return;
            var error = "批量导入数据包失败：" + ex.Message;
            SetStatus(error, warning: true);
            MainWindow.ShowToast(error, warning: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /* ---------------- 导入结果 / 小工具 ---------------- */

    private void ReportImportResult(DatapackImportResult result)
    {
        var message = DescribeImportResult(result);
        var warning = result.Failed > 0 || result.SkippedFiles > 0;
        SetStatus(message, warning: warning);
        if (result.Imported > 0)
        {
            var toast = result.HasProblems
                ? $"已导入 {result.Imported} 个数据包，部分被跳过或失败（见状态）"
                : $"已导入 {result.Imported} 个数据包";
            MainWindow.ShowToast(toast, warning: warning);
        }
        else
        {
            MainWindow.ShowToast(message, warning: warning);
        }
    }

    private static string DescribeImportResult(DatapackImportResult result)
    {
        var parts = new List<string>();
        if (result.Imported > 0) parts.Add($"已导入 {result.Imported} 个数据包");
        if (result.Skipped > 0) parts.Add($"跳过 {result.Skipped} 个已存在 / 相同项");
        if (result.SkippedFiles > 0) parts.Add($"跳过 {result.SkippedFiles} 个占用 / 无法读取的文件");
        if (result.Failed > 0) parts.Add($"失败 {result.Failed} 个");
        if (parts.Count == 0)
        {
            return result.Errors.Count > 0 ? result.Errors[0] : "没有导入任何数据包。";
        }
        var message = string.Join("，", parts);
        if (result.Errors.Count > 0) message += "（" + string.Join("；", result.Errors.Take(2)) + "）";
        return message + "。";
    }

    private static string SafeFullPath(string? path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path);
        }
        catch
        {
            return "";
        }
    }

    private static string ShortPath(string? path, int max = 64)
    {
        if (string.IsNullOrWhiteSpace(path)) return "（路径无效）";
        return path.Length <= max ? path : path[..(max / 2)] + "…" + path[^(max / 2)..];
    }
}
