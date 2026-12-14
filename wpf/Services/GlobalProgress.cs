namespace LivelyCraft.Services;

/// <summary>
/// 全局进度快照（不可变）。主窗口左下角的任务卡片据此渲染：
/// Active=true 表示任务仍在进行；Active=false 表示刚结束、Detail 为收尾文案，稍后自动回到 <see cref="Idle"/>。
/// </summary>
public sealed class GlobalProgressState
{
    /// <summary>没有任何任务时的空闲快照。</summary>
    public static readonly GlobalProgressState Idle = new() { Title = "", Percent = 0, Active = false };

    /// <summary>任务标题，例如「安装 1.20.1-Fabric」「启动 生存服」。</summary>
    public string Title { get; init; } = "";

    /// <summary>当前步骤说明（下载文件 / 校验资源等）或结束文案。</summary>
    public string? Detail { get; init; }

    /// <summary>0-100；&lt;= 0 表示进度未知（界面显示为不确定进度条）。</summary>
    public double Percent { get; init; }

    /// <summary>任务是否仍在进行。</summary>
    public bool Active { get; init; }

    /// <summary>快照序号：UI 据此丢弃迟到的旧快照（多线程下事件可能乱序到达）。</summary>
    public long Version { get; init; }

    /// <summary>是否为空闲状态（没有任务、也没有待展示的结束文案）。</summary>
    public bool IsIdle => Title.Length == 0;
}

/// <summary>
/// 跨页面 / 跨窗口的全局进度服务：安装、修复、整合包安装、启动准备等耗时任务调用
/// <see cref="Begin"/> / <see cref="Report"/> / <see cref="End"/>，主窗口订阅 <see cref="Changed"/>
/// 在左下角显示「最靠后的活动任务」，任务结束后短暂展示收尾文案再自动收起。
/// 所有成员线程安全，可在后台线程调用；事件在调用线程触发，UI 订阅者需自行切回 Dispatcher。
/// </summary>
public static class GlobalProgress
{
    private sealed class Operation
    {
        public string Title = "";
        public string? Detail;
        public double Percent;
        public long Sequence;
    }

    /// <summary>操作结束后收尾文案的停留时间。</summary>
    private static readonly TimeSpan CompletionHold = TimeSpan.FromMilliseconds(2600);

    private static readonly object Gate = new();

    /// <summary>只保存「进行中」的任务；End 时移除，因此计数即活动任务数。</summary>
    private static readonly Dictionary<Guid, Operation> Operations = new();

    private static readonly System.Threading.Timer HideTimer;

    /// <summary>每次开始 / 结束都会自增，用于让过期的自动收起计时器失效。</summary>
    private static long _sequence;
    private static int _generation;
    private static int _hideGeneration = -1;

    /// <summary>快照序号：UI 据此丢弃迟到的旧快照。</summary>
    private static long _version;

    private static GlobalProgressState _current = GlobalProgressState.Idle;

    static GlobalProgress()
    {
        HideTimer = new System.Threading.Timer(_ => OnHideTimerElapsed(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>状态变化事件（可能在后台线程触发，订阅者需切回 UI 线程）。</summary>
    public static event Action<GlobalProgressState>? Changed;

    /// <summary>当前展示的快照；<see cref="GlobalProgressState.IsIdle"/> 为 true 时表示没有任务。</summary>
    public static GlobalProgressState Current
    {
        get
        {
            lock (Gate) return _current;
        }
    }

    /// <summary>是否还有进行中的任务（安装 / 修复 / 启动准备等）。</summary>
    public static bool IsBusy
    {
        get
        {
            lock (Gate) return Operations.Count > 0;
        }
    }

    /// <summary>
    /// 开始一个全局任务并返回令牌；同一时刻可以有多个任务，界面显示最后开始的那个。
    /// 令牌必须原样传给 <see cref="Report"/> / <see cref="End"/>。
    /// </summary>
    public static Guid Begin(string title)
    {
        var id = Guid.NewGuid();
        GlobalProgressState snapshot;
        lock (Gate)
        {
            // 新任务立即顶掉可能还在展示的「完成」文案，并让旧的收起计时器失效。
            _generation++;
            _hideGeneration = -1;
            var operation = new Operation
            {
                Title = string.IsNullOrWhiteSpace(title) ? "正在处理" : title.Trim(),
                Percent = 0,
                Sequence = ++_sequence,
            };
            Operations[id] = operation;
            snapshot = SnapshotOf(operation);
            _current = snapshot;
        }
        RaiseChanged(snapshot);
        return id;
    }

    /// <summary>更新任务进度；detail 为空时保留上一次的步骤说明。任务结束后再调用会被忽略。</summary>
    public static void Report(Guid id, double percent, string? detail = null)
    {
        GlobalProgressState? snapshot = null;
        lock (Gate)
        {
            if (!Operations.TryGetValue(id, out var operation)) return;
            // 进度条只前进不后退：并行下载 / 解压阶段上报的百分比可能短暂变小，统一取历史最大值。
            var next = double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : 0;
            operation.Percent = Math.Max(operation.Percent, next);
            if (!string.IsNullOrWhiteSpace(detail)) operation.Detail = detail.Trim();
            // 只刷新当前展示的任务，避免后台旧任务的进度把新任务盖掉。
            if (!ReferenceEquals(NewestActive(), operation)) return;
            snapshot = SnapshotOf(operation);
            _current = snapshot;
        }
        if (snapshot is not null) RaiseChanged(snapshot);
    }

    /// <summary>
    /// 结束任务。还有其它任务时切回下一个（最后开始的）活动任务；
    /// 没有其它任务时：有 completionText 就短暂展示收尾文案后自动收起，否则立即回到空闲。
    /// </summary>
    public static void End(Guid id, string? completionText = null)
    {
        GlobalProgressState snapshot;
        var scheduleHide = false;
        lock (Gate)
        {
            if (!Operations.Remove(id, out var operation)) return;
            _generation++;
            var next = NewestActive();
            if (next is not null)
            {
                snapshot = SnapshotOf(next);
                _hideGeneration = -1;
            }
            else if (!string.IsNullOrWhiteSpace(completionText))
            {
                snapshot = new GlobalProgressState
                {
                    Title = operation.Title,
                    Detail = completionText.Trim(),
                    Percent = Math.Clamp(operation.Percent, 0, 100),
                    Active = false,
                    Version = ++_version,
                };
                _hideGeneration = _generation;
                scheduleHide = true;
            }
            else
            {
                snapshot = new GlobalProgressState { Version = ++_version };
                _hideGeneration = -1;
            }
            _current = snapshot;
        }

        if (scheduleHide) HideTimer.Change(CompletionHold, Timeout.InfiniteTimeSpan);
        RaiseChanged(snapshot);
    }

    /// <summary>计时器到点：没有新任务（generation 未变）时把界面收回到空闲。</summary>
    private static void OnHideTimerElapsed()
    {
        GlobalProgressState? snapshot = null;
        lock (Gate)
        {
            if (_hideGeneration < 0 || _hideGeneration != _generation) return;
            _hideGeneration = -1;
            if (Operations.Count > 0) return;
            _current = new GlobalProgressState { Version = ++_version };
            snapshot = _current;
        }
        if (snapshot is not null) RaiseChanged(snapshot);
    }

    /// <summary>取最后开始的活动任务（调用方必须已持有 <see cref="Gate"/>）。</summary>
    private static Operation? NewestActive()
    {
        Operation? newest = null;
        foreach (var operation in Operations.Values)
        {
            if (newest is null || operation.Sequence > newest.Sequence) newest = operation;
        }
        return newest;
    }

    private static GlobalProgressState SnapshotOf(Operation operation) => new()
    {
        Title = operation.Title,
        Detail = operation.Detail,
        Percent = operation.Percent,
        Active = true,
        Version = ++_version,
    };

    private static void RaiseChanged(GlobalProgressState snapshot)
    {
        try
        {
            Changed?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            AppServices.Log("全局进度事件处理失败：" + ex.Message);
        }
    }
}
