using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 「下载任务」列表中的一行（下载 / 安装任务）：标题、类型、进度、速度、状态与操作入口。
/// 行对象由 <see cref="DownloadTaskRegistry"/> 创建并更新，页面只负责展示与转发按钮点击。
/// </summary>
public sealed class DownloadTaskRow : PageVmBase
{
    public const string StatusRunning = "running";
    public const string StatusDone = "done";
    public const string StatusFailed = "failed";
    public const string StatusCancelled = "cancelled";

    private string _status = StatusRunning;
    private double _percent;
    private string _stage = "";
    private string _detail = "";
    private string _speedText = "";
    private bool _cancelRequested;

    /// <summary>任务唯一标识（一次安装 = 一个任务行；重试会产生新的任务行，旧行保留结果）。</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>任务标题，例如「安装 1.20.1 · Fabric」。</summary>
    public string Title { get; init; } = "";

    /// <summary>任务类型徽标，例如「安装」「下载」「整合包」。</summary>
    public string Kind { get; init; } = "安装";

    /// <summary>开始时间（列表里显示为「开始于 今天 19:20」）。</summary>
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>取消回调：点「取消」时执行；为 null 表示该任务没有取消入口（按钮置灰并说明原因）。</summary>
    public Action? CancelAction { get; init; }

    /// <summary>
    /// 重试回调：点「重试」时执行。返回 null 表示已发起重试；
    /// 返回非空字符串表示没有发起（页面用 toast 展示原因）。
    /// </summary>
    public Func<string?>? RetryAction { get; init; }

    /// <summary>running / done / failed / cancelled，XAML 的 DataTrigger 按它切换配色。</summary>
    public string Status => _status;

    public bool IsRunning => _status == StatusRunning;
    public bool IsFinished => !IsRunning;
    public bool IsFailed => _status == StatusFailed;

    public string StatusLabel => _status switch
    {
        StatusDone => "已完成",
        StatusFailed => "失败",
        StatusCancelled => "已取消",
        _ => "进行中",
    };

    public string StatusGlyph => _status switch
    {
        StatusDone => "✔",
        StatusFailed => "!",
        StatusCancelled => "—",
        _ => "↓",
    };

    /// <summary>0-100；进行中且为 0 表示总进度未知（进度条走不确定动画）。</summary>
    public double Percent
    {
        get => _percent;
        private set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
            if (!Set(ref _percent, clamped)) return;
            Notify(nameof(PercentText), nameof(IsIndeterminate));
        }
    }

    /// <summary>进度百分比文案；0（未知 / 未开始）时不显示，避免和状态徽标重复。</summary>
    public string PercentText => PageUi.FormatPercent(Percent);

    public bool IsIndeterminate => IsRunning && Percent <= 0;

    public string Stage { get => _stage; private set { if (Set(ref _stage, value)) Notify(nameof(StageText), nameof(HasStage)); } }

    /// <summary>阶段中文名（下载文件 / 解压资源 / 校验文件 …）；任务结束后清空。</summary>
    public string StageText => string.IsNullOrWhiteSpace(Stage) ? "" : PageUi.StageLabel(Stage);

    /// <summary>是否有阶段文案；XAML 用它控制「阶段」是否占位。</summary>
    public bool HasStage => !string.IsNullOrWhiteSpace(StageText);

    public string DetailText
    {
        get => _detail;
        private set
        {
            if (!Set(ref _detail, value)) return;
            Notify(nameof(HasDetail));
        }
    }

    public bool HasDetail => !string.IsNullOrWhiteSpace(DetailText);

    public string SpeedText { get => _speedText; private set => Set(ref _speedText, value); }

    public string StartedText
    {
        get
        {
            var time = StartedAt.ToLocalTime();
            var days = (DateTimeOffset.Now.Date - time.Date).Days;
            var text = days switch
            {
                0 => $"今天 {time:HH:mm}",
                1 => $"昨天 {time:HH:mm}",
                < 7 => $"{days} 天前",
                _ => time.ToString("MM-dd HH:mm"),
            };
            return "开始于 " + text;
        }
    }

    /// <summary>进行中、且任务确实提供了取消入口时才可取消；点过一次后置灰，避免重复取消。</summary>
    public bool CanCancel => IsRunning && CancelAction is not null && !_cancelRequested;

    public string CancelButtonText => _cancelRequested ? "取消中…" : "取消";

    public string CancelToolTip => CancelAction is null
        ? "该任务没有提供取消入口。"
        : _cancelRequested
            ? "已请求取消，正在等待任务收尾。"
            : "取消这次任务；已完成的文件会保留。";

    /// <summary>只有已结束、且任务提供了重试入口时才可重试。</summary>
    public bool CanRetry => IsFinished && RetryAction is not null;

    public string RetryToolTip => RetryAction is null
        ? "该任务没有提供重试入口，请到「下载」页重新安装。"
        : IsRunning
            ? "任务仍在进行，结束后才能重试。"
            : "重新执行这次安装；已下载的文件会被复用。";

    /// <summary>请求取消：先置灰按钮防重复点击，再调用任务提供的取消回调。</summary>
    public void RequestCancel()
    {
        if (!CanCancel) return;
        _cancelRequested = true;
        Notify(nameof(CanCancel), nameof(CancelButtonText), nameof(CancelToolTip));
        try
        {
            CancelAction?.Invoke();
        }
        catch (Exception ex)
        {
            _cancelRequested = false;
            Notify(nameof(CanCancel), nameof(CancelButtonText), nameof(CancelToolTip));
            AppServices.Log("取消下载任务失败：" + ex.Message);
        }
    }

    /// <summary>请求重试；返回 null 表示已发起，非空字符串是未发起的原因（由页面提示）。</summary>
    public string? RequestRetry()
    {
        if (RetryAction is null) return "这条任务没有提供重试入口。";
        if (IsRunning) return "任务仍在进行，结束后才能重试。";
        try
        {
            return RetryAction();
        }
        catch (Exception ex)
        {
            AppServices.Log("重试下载任务失败：" + ex.Message);
            return "重试失败：" + ex.Message;
        }
    }

    /// <summary>注册表调用：开始一条任务。</summary>
    internal void ApplyRunning(string? detail)
    {
        SetStatus(StatusRunning);
        Percent = 0;
        Stage = "";
        SpeedText = "";
        if (!string.IsNullOrWhiteSpace(detail)) DetailText = detail.Trim();
    }

    /// <summary>注册表调用：刷新进度 / 细节 / 速度；已结束的任务忽略迟到的进度回调。</summary>
    internal void ApplyProgress(double percent, string? detail, string? stage, double? speedBytesPerSecond)
    {
        if (IsFinished) return;
        Percent = percent;
        if (!string.IsNullOrWhiteSpace(detail)) DetailText = detail.Trim();
        if (!string.IsNullOrWhiteSpace(stage)) Stage = stage.Trim();
        SpeedText = PageUi.FormatSpeed(speedBytesPerSecond);
    }

    /// <summary>注册表调用：任务收尾（成功 / 失败 / 取消）。重复收尾会被忽略。</summary>
    internal void ApplyFinished(string status, string? detail)
    {
        if (IsFinished) return;
        SetStatus(status);
        Stage = "";
        SpeedText = "";
        if (!string.IsNullOrWhiteSpace(detail)) DetailText = detail.Trim();
    }

    private void SetStatus(string status)
    {
        if (!Set(ref _status, status, nameof(Status))) return;
        Notify(nameof(IsRunning), nameof(IsFinished), nameof(IsFailed), nameof(StatusLabel), nameof(StatusGlyph),
            nameof(PercentText), nameof(IsIndeterminate),
            nameof(CanCancel), nameof(CancelButtonText), nameof(CancelToolTip),
            nameof(CanRetry), nameof(RetryToolTip));
    }
}

/// <summary>
/// 下载 / 安装任务的进程内注册表（类似 <see cref="GlobalProgress"/> 的逐条任务版本）：
/// 任务的开始 / 进度 / 结束都写到这里，「下载任务」页订阅 <see cref="Added"/> / <see cref="Changed"/> / <see cref="Removed"/>
/// 渲染任务列表。任务发起方（下载页的安装、将来的整合包 / 资源安装）在开始与收尾时调用
/// <see cref="Begin"/> / <see cref="Update"/> / <see cref="Complete"/> / <see cref="Fail"/> / <see cref="Cancel"/>
/// 即可出现在任务页，不需要页面在场。
/// 成员线程安全，可在后台线程调用；事件在调用线程触发，UI 订阅者需自行切回 Dispatcher。
/// </summary>
public static class DownloadTaskRegistry
{
    private static readonly object Gate = new();
    private static readonly List<DownloadTaskRow> Rows = new();

    /// <summary>最多保留的任务行数：超出时丢弃最早的已结束任务，避免长时间使用后无限增长。</summary>
    private const int MaxRows = 120;

    /// <summary>新任务开始（调用线程触发；UI 订阅者需切回 Dispatcher）。</summary>
    public static event Action<DownloadTaskRow>? Added;

    /// <summary>任务状态收尾（成功 / 失败 / 取消；调用线程触发）。</summary>
    public static event Action<DownloadTaskRow>? Changed;

    /// <summary>任务行被移除（清除已结束 / 超出上限；调用线程触发）。</summary>
    public static event Action<DownloadTaskRow>? Removed;

    /// <summary>当前所有任务行（快照；页面重新打开时用它恢复列表）。</summary>
    public static IReadOnlyList<DownloadTaskRow> Snapshot
    {
        get
        {
            lock (Gate) return Rows.ToArray();
        }
    }

    /// <summary>
    /// 开始一条任务并返回任务行。title 是标题（例如「安装 1.20.1 · Fabric」），
    /// kind 是类型徽标（安装 / 下载 / 整合包 …）；cancel / retry 为可选的取消与重试入口。
    /// </summary>
    public static DownloadTaskRow Begin(
        string title,
        string kind = "安装",
        string? detail = null,
        Action? cancel = null,
        Func<string?>? retry = null)
    {
        var row = new DownloadTaskRow
        {
            Title = string.IsNullOrWhiteSpace(title) ? "下载任务" : title.Trim(),
            Kind = string.IsNullOrWhiteSpace(kind) ? "任务" : kind.Trim(),
            CancelAction = cancel,
            RetryAction = retry,
        };
        row.ApplyRunning(detail);

        List<DownloadTaskRow>? trimmed = null;
        lock (Gate)
        {
            Rows.Add(row);
            var overflow = Rows.Count - MaxRows;
            if (overflow > 0)
            {
                trimmed = Rows.Where(item => !item.IsRunning).Take(overflow).ToList();
                foreach (var item in trimmed) Rows.Remove(item);
            }
        }

        Raise(Added, row);
        if (trimmed is not null)
        {
            foreach (var item in trimmed) Raise(Removed, item);
        }
        return row;
    }

    /// <summary>更新进度定稿；detail 为空时保留上一次的说明，已结束的任务忽略迟到回调。</summary>
    public static void Update(
        DownloadTaskRow? row,
        double percent,
        string? detail = null,
        string? stage = null,
        double? speedBytesPerSecond = null)
    {
        if (row is null) return;
        row.ApplyProgress(percent, detail, stage, speedBytesPerSecond);
    }

    /// <summary>任务成功结束。</summary>
    public static void Complete(DownloadTaskRow? row, string? detail = null)
        => Finish(row, DownloadTaskRow.StatusDone, detail ?? "任务完成");

    /// <summary>任务失败结束；detail 通常是失败原因，页面会显示在任务行里。</summary>
    public static void Fail(DownloadTaskRow? row, string? detail = null)
        => Finish(row, DownloadTaskRow.StatusFailed, detail ?? "任务失败，请打开日志查看原因。");

    /// <summary>任务被取消（已下载的文件通常保留）。</summary>
    public static void Cancel(DownloadTaskRow? row, string? detail = null)
        => Finish(row, DownloadTaskRow.StatusCancelled, detail ?? "任务已取消。");

    /// <summary>清除所有已结束的任务行（进行中的不受影响），逐条触发 <see cref="Removed"/>。</summary>
    public static void ClearFinished()
    {
        List<DownloadTaskRow> removed;
        lock (Gate)
        {
            removed = Rows.Where(item => !item.IsRunning).ToList();
            foreach (var item in removed) Rows.Remove(item);
        }
        foreach (var item in removed) Raise(Removed, item);
    }

    private static void Finish(DownloadTaskRow? row, string status, string? detail)
    {
        if (row is null || row.IsFinished) return;
        row.ApplyFinished(status, detail);
        Raise(Changed, row);
    }

    private static void Raise(Action<DownloadTaskRow>? handler, DownloadTaskRow row)
    {
        try
        {
            handler?.Invoke(row);
        }
        catch (Exception ex)
        {
            AppServices.Log("下载任务列表事件处理失败：" + ex.Message);
        }
    }
}

/// <summary>
/// 「下载任务」页面（参考 PCL2 / HMCL 的下载任务列表）：列出进行中与已结束的下载 / 安装任务，
/// 显示进度、速度、结果与开始时间；进行中的任务可以取消，失败的可以重试或打开日志。
/// 数据全部来自 <see cref="DownloadTaskRegistry"/>：页面本身不发起下载，任务结束后记录保留，
/// 重试 / 取消入口由任务注册方提供，没有入口时按钮置灰并在 ToolTip 里说明原因。
/// </summary>
public partial class DownloadTasksView : UserControl, INotifyPropertyChanged
{
    private const string FilterAll = "all";
    private const string FilterRunning = "running";
    private const string FilterFinished = "finished";
    private const string FilterFailed = "failed";

    private readonly ObservableCollection<DownloadTaskRow> _tasks = new();
    /// <summary>按当前筛选过滤后的任务行（列表绑定它，任务注册表里的 _tasks 始终保存全部）。</summary>
    private readonly ObservableCollection<DownloadTaskRow> _visibleTasks = new();
    private string _filter = FilterAll;
    private bool _subscribed;

    public DownloadTasksView()
    {
        InitializeComponent();
        DataContext = this;
        Loaded += (_, _) =>
        {
            Subscribe();
            SyncFromRegistry();
        };
        Unloaded += (_, _) => Unsubscribe();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>全部任务行（新任务追加到末尾，顺序与开始时间一致）。</summary>
    public ObservableCollection<DownloadTaskRow> Tasks => _tasks;

    /// <summary>筛选后要显示的任务行；页面列表绑定它。</summary>
    public ObservableCollection<DownloadTaskRow> VisibleTasks => _visibleTasks;

    /// <summary>是否有任意任务（决定筛选栏 / 空态文案）。</summary>
    public bool HasTasks => _tasks.Count > 0;

    /// <summary>筛选后是否有可显示的任务（决定列表 / 空态）。</summary>
    public bool HasVisibleTasks => _visibleTasks.Count > 0;

    /// <summary>完全没有任务：空态显示「返回上级」引导。</summary>
    public bool HasNoTasks => _tasks.Count == 0;

    /// <summary>有任务但当前筛选下没有：空态显示「查看全部任务」。</summary>
    public bool IsFilterEmpty => _tasks.Count > 0 && _visibleTasks.Count == 0;

    public bool IsFilterAll
    {
        get => _filter == FilterAll;
        set { if (value) SetFilter(FilterAll); }
    }

    public bool IsFilterRunning
    {
        get => _filter == FilterRunning;
        set { if (value) SetFilter(FilterRunning); }
    }

    public bool IsFilterFinished
    {
        get => _filter == FilterFinished;
        set { if (value) SetFilter(FilterFinished); }
    }

    public bool IsFilterFailed
    {
        get => _filter == FilterFailed;
        set { if (value) SetFilter(FilterFailed); }
    }

    public string EmptyTitle => _tasks.Count == 0 ? "还没有下载任务" : "当前筛选下没有任务";

    public string EmptyHint => _tasks.Count == 0
        ? "在「下载」页开始安装游戏版本后，进度、速度与结果会显示在这里。任务结束后记录会保留，失败的任务可以重试或打开日志。"
        : "切换到「全部」查看其它任务，或清除已结束的记录后再看看。";

    /// <summary>是否已有结束的任务（决定「清除已结束」按钮可用性）。</summary>
    public bool HasFinished => _tasks.Any(row => row.IsFinished);

    /// <summary>页头摘要：共 N 个任务 · 进行中 N · 已完成 N · 失败 N · 已取消 N。</summary>
    public string SummaryText
    {
        get
        {
            if (_tasks.Count == 0) return "";
            var parts = new List<string> { $"共 {_tasks.Count} 个任务" };
            var running = _tasks.Count(row => row.IsRunning);
            if (running > 0) parts.Add($"进行中 {running}");
            var done = _tasks.Count(row => row.Status == DownloadTaskRow.StatusDone);
            if (done > 0) parts.Add($"已完成 {done}");
            var failed = _tasks.Count(row => row.Status == DownloadTaskRow.StatusFailed);
            if (failed > 0) parts.Add($"失败 {failed}");
            var cancelled = _tasks.Count(row => row.Status == DownloadTaskRow.StatusCancelled);
            if (cancelled > 0) parts.Add($"已取消 {cancelled}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Shell 复用页面时刷新一次（正常情况下 Loaded 已经同步过，这里做兜底）。</summary>
    public void RefreshData() => SyncFromRegistry();

    /// <summary>返回上级（页头「返回上级」与空态「返回上级」共用）：回到打开下载任务之前的页面。</summary>
    private void BackToDownload_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.NavigateTo("back-download-tasks");

    /// <summary>空态里的「查看全部任务」：把筛选切回「全部」。</summary>
    private void ShowAllTasks_Click(object sender, RoutedEventArgs e) => SetFilter(FilterAll);

    private void CustomDownload_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow host) return;
        InAppDialog.TryShowBlocking(host, new CustomDownloadView(), "自定义下载", out _);
    }

    /// <summary>用注册表快照重建列表（页面切换回来 / 首次加载 / 刷新兜底时调用）。</summary>
    private void SyncFromRegistry()
    {
        _tasks.Clear();
        foreach (var row in DownloadTaskRegistry.Snapshot) _tasks.Add(row);
        RefreshState();
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        DownloadTaskRegistry.Added += OnTaskAdded;
        DownloadTaskRegistry.Changed += OnTaskChanged;
        DownloadTaskRegistry.Removed += OnTaskRemoved;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        DownloadTaskRegistry.Added -= OnTaskAdded;
        DownloadTaskRegistry.Changed -= OnTaskChanged;
        DownloadTaskRegistry.Removed -= OnTaskRemoved;
    }

    private void OnTaskAdded(DownloadTaskRow row) => RunOnUi(() =>
    {
        if (!_tasks.Contains(row)) _tasks.Add(row);
        RefreshState();
    });

    private void OnTaskChanged(DownloadTaskRow row) => RunOnUi(RefreshState);

    private void OnTaskRemoved(DownloadTaskRow row) => RunOnUi(() =>
    {
        _tasks.Remove(row);
        RefreshState();
    });

    /// <summary>注册表事件可能来自后台线程（安装进度回调），改集合前统一切回 UI 线程。</summary>
    private void RunOnUi(Action action)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => action()));
            return;
        }
        action();
    }

    private void RefreshState()
    {
        RebuildVisible();
        OnPropertyChanged(nameof(HasTasks));
        OnPropertyChanged(nameof(HasVisibleTasks));
        OnPropertyChanged(nameof(HasNoTasks));
        OnPropertyChanged(nameof(IsFilterEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(HasFinished));
        OnPropertyChanged(nameof(SummaryText));
    }

    /// <summary>切换状态筛选：更新单选按钮并重建可见列表。</summary>
    private void SetFilter(string filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterRunning));
        OnPropertyChanged(nameof(IsFilterFinished));
        OnPropertyChanged(nameof(IsFilterFailed));
        RefreshState();
    }

    /// <summary>按当前筛选重建可见任务列表（只影响显示，不改任务注册表与任务逻辑）。</summary>
    private void RebuildVisible()
    {
        _visibleTasks.Clear();
        foreach (var row in _tasks)
        {
            if (MatchesFilter(row)) _visibleTasks.Add(row);
        }
    }

    private bool MatchesFilter(DownloadTaskRow row) => _filter switch
    {
        FilterRunning => row.IsRunning,
        FilterFinished => row.IsFinished,
        FilterFailed => row.IsFailed,
        _ => true,
    };

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /* ---------------- 行内操作 ---------------- */

    /// <summary>取消进行中的任务（任务没提供取消入口时按钮是置灰的）。</summary>
    private void CancelTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadTaskRow row }) row.RequestCancel();
    }

    /// <summary>重试已结束的任务：回调由任务注册方提供；没发起时用 toast 说明原因。</summary>
    private void RetryTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadTaskRow row }) return;
        var reason = row.RequestRetry();
        if (!string.IsNullOrWhiteSpace(reason)) MainWindow.ShowToast(reason, warning: true);
    }

    /// <summary>失败任务的「打开日志」：打开内置日志查看器的启动器日志（安装过程都记在这里）。</summary>
    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            LogView.Show();
            AppServices.Log("从下载任务页打开日志查看器。");
        }
        catch (Exception ex)
        {
            AppServices.Log("打开日志失败：" + ex.Message);
            MainWindow.ShowToast("打开日志失败：" + ex.Message, warning: true);
        }
    }

    /// <summary>清除已完成 / 失败 / 已取消的任务记录（进行中的不受影响）。</summary>
    private void ClearFinished_Click(object sender, RoutedEventArgs e) => DownloadTaskRegistry.ClearFinished();
}
