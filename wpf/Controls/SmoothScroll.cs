using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using LivelyCraft.Services;

namespace LivelyCraft.Controls;

/// <summary>
/// 滚轮平滑滚动：给 ScrollViewer 挂上后，滚轮按缓出曲线滚动，而不是一帧跳过去。
/// 只接管纵向、按像素滚动的区域；到顶 / 到底时把事件放行，嵌套滚动区域和外层页面仍然正常。
/// 动画由 <see cref="CompositionTarget.Rendering"/> 驱动（和渲染帧同步），每帧最多写一次滚动偏移；
/// 相比 DispatcherTimer 没有定时器抖动，也不会出现多个动画互相叠加。
/// </summary>
public static class SmoothScroll
{
    /// <summary>是否启用平滑滚动（默认关闭，由 Themes/Styles.xaml 的隐式样式统一打开）。</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroll),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>每个 ScrollViewer 一份滚动状态（弱表：控件回收后状态跟着回收，多个滚动区互不干扰）。</summary>
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> States = new();

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;
        if (e.NewValue is not true)
        {
            viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            viewer.Unloaded -= OnUnloaded;
            Stop(viewer);
            return;
        }
        viewer.PreviewMouseWheel += OnPreviewMouseWheel;
        viewer.Unloaded += OnUnloaded;
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer viewer) Stop(viewer);
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || e.Delta == 0) return;
        // 设置里关掉「界面动画」时保持原生瞬时滚动，事件完全不拦截（顺手停掉还没跑完的缓动）。
        if (AppServices.Store?.Settings is not { AnimationsEnabled: true })
        {
            Stop(viewer);
            return;
        }
        // 逻辑滚动（ListBox / ListView 等按「项」滚动）交给 WPF 原生处理：
        // 它的 VerticalOffset 单位是项，滚轮增量 120 换成项会直接跳到末尾；
        // 而且 VirtualizingStackPanel 会按整数项吸附，硬做缓动只会变成逐项卡顿。
        if (viewer.CanContentScroll) return;
        // 隧道事件先到外层：指针下还有能继续滚的嵌套滚动区时主动让路。
        if (HasInnerScrollable(viewer, e.OriginalSource as DependencyObject, e.Delta)) return;

        var from = Math.Clamp(viewer.VerticalOffset, 0, Math.Max(0, viewer.ScrollableHeight));
        // 已经到顶 / 到底：不拦截，让外层滚动区或页面继续处理。
        if (e.Delta > 0 ? from <= 0.5 : from >= viewer.ScrollableHeight - 0.5)
        {
            Stop(viewer);
            return;
        }

        var to = Math.Clamp(from - e.Delta, 0, viewer.ScrollableHeight);
        e.Handled = true;
        // 连续滚轮时从当前偏移重新开始缓动（目标按新的滚轮增量重算），不会跳回上一次动画的起点。
        Animate(viewer, from, to, AnimationDuration());
    }

    /// <summary>指针与当前 ScrollViewer 之间是否还有能按同一方向滚动的嵌套 ScrollViewer。</summary>
    private static bool HasInnerScrollable(ScrollViewer viewer, DependencyObject? node, int delta)
    {
        while (node is not null && !ReferenceEquals(node, viewer))
        {
            if (node is ScrollViewer inner) return CanScroll(inner, delta);
            node = node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private static bool CanScroll(ScrollViewer viewer, int delta)
        => delta > 0
            ? viewer.VerticalOffset > 0.5
            : viewer.VerticalOffset < viewer.ScrollableHeight - 0.5;

    private static void Animate(ScrollViewer viewer, double from, double to, TimeSpan duration)
        => States.GetValue(viewer, static key => new ScrollState(key)).Start(from, to, duration);

    private static void Stop(ScrollViewer viewer)
    {
        if (!States.TryGetValue(viewer, out var state)) return;
        state.Stop();
        States.Remove(viewer);
    }

    /// <summary>动画时长：跟随 设置 → 外观 的速度选项（快 120 / 正常 200 / 慢 320 毫秒）。</summary>
    private static TimeSpan AnimationDuration()
    {
        var milliseconds = AppServices.Store?.Settings.AnimationSpeed switch
        {
            "快" => 120,
            "慢" => 320,
            _ => 200,
        };
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    /// <summary>
    /// 单个 ScrollViewer 的滚动状态：挂在渲染帧上推进，缓出曲线 1-(1-t)^3，
    /// 每帧最多一次 ScrollToVerticalOffset，且单帧位移有上限（滚轮增量异常大时不会一帧跨屏）。
    /// </summary>
    private sealed class ScrollState
    {
        /// <summary>单帧最大位移（像素）：超大滚轮增量或掉帧时也不会突然跳过去。</summary>
        private const double MaxStepPerFrame = 240;

        private readonly ScrollViewer _viewer;
        private readonly Stopwatch _clock = new();
        private readonly EventHandler _onRendering;
        private bool _running;
        private double _from;
        private double _to;
        private double _position;
        private double _durationMs;
        private TimeSpan _lastRenderingTime = TimeSpan.MinValue;

        public ScrollState(ScrollViewer viewer)
        {
            _viewer = viewer;
            // 只分配这一次委托：每帧推进时不产生新对象。
            _onRendering = OnRendering;
        }

        public void Start(double from, double to, TimeSpan duration)
        {
            _from = from;
            _to = to;
            _position = from;
            _durationMs = duration.TotalMilliseconds > 0 ? duration.TotalMilliseconds : 0;
            _lastRenderingTime = TimeSpan.MinValue;
            _clock.Restart();
            if (_running) return;
            _running = true;
            // 只在动画期间挂到渲染帧上：空闲时不占用合成器回调。
            CompositionTarget.Rendering += _onRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_running) return;

            // 同一渲染帧里 Rendering 可能被触发多次：按渲染时间戳去重，保证每帧只滚动一次。
            if (e is RenderingEventArgs args)
            {
                if (args.RenderingTime == _lastRenderingTime) return;
                _lastRenderingTime = args.RenderingTime;
            }

            if (!_viewer.IsLoaded)
            {
                Stop();
                return;
            }

            var limit = _viewer.ScrollableHeight;
            if (limit <= 0)
            {
                Stop();
                return;
            }

            // 内容在动画期间变短时目标可能越界，逐帧再夹一次。
            var target = Math.Clamp(_to, 0, limit);
            var progress = _durationMs <= 0 ? 1 : _clock.Elapsed.TotalMilliseconds / _durationMs;
            if (progress > 1) progress = 1;
            var remaining = 1 - progress;
            var eased = 1 - remaining * remaining * remaining;
            var scheduled = _from + (target - _from) * eased;

            // 单帧限速：滚轮增量异常大或掉帧（这一帧的时间跨度很大）时不会一步跨屏。
            var step = scheduled - _position;
            if (step > MaxStepPerFrame) step = MaxStepPerFrame;
            else if (step < -MaxStepPerFrame) step = -MaxStepPerFrame;
            var next = Math.Clamp(_position + step, 0, limit);
            if (Math.Abs(next - _position) > 0.01)
            {
                _position = next;
                _viewer.ScrollToVerticalOffset(next); // 每帧最多一次
            }

            // 限速后可能还没到目标：继续按帧推进到真正到达，结束时不会突然补跳。
            if (progress >= 1 && Math.Abs(target - _position) <= 0.5) Stop();
        }

        public void Stop()
        {
            _running = false;
            // 所有结束 / 取消路径都走这里：停止后立刻摘掉渲染帧回调，避免空转。
            CompositionTarget.Rendering -= _onRendering;
            _clock.Reset();
        }
    }
}
