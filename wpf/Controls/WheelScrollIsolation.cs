using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace LivelyCraft.Controls;

/// <summary>
/// 弹出层滚轮隔离，分两层：
///
/// 1. 指针在弹层内：保留原有 <see cref="ScrollViewer"/> 的 PreviewMouseWheel 类处理器。
///    来源或事件路由上的 ScrollViewer 位于弹出层时，只滚弹层里的目标列表并标记 Handled；
///    到顶 / 到底、甚至弹层里根本没有可滚动内容也吞掉，避免带动外层页面。
///
/// 2. 指针在弹层外（页面空白、卡片、侧栏、下拉框本身）：新增 <see cref="Window"/> 的 PreviewMouseWheel
///    类处理器。通过 PresentationSource.CurrentSources 里的 PopupRoot 发现当前打开中的列表 / 选择弹层
///    （ComboBox 下拉、资源页版本筛选、账户切换浮层等）；只要存在，无论指针在弹层内还是弹层外，都滚动
///    最上层弹层的列表并标记 Handled；短列表 / 到边界 / 无滚动目标也吞掉，不带动外层页面。
///    菜单与提示弹层（ContextMenu / ToolTip）不参与；没有打开列表弹层时完全放行，页面自身滚动、
///    模态卡片内滚动、普通嵌套列表行为都保持不变。
///
/// 根因：Popup 内容虽然宿主在独立的 HwndSource（PopupRoot）里，但 Popup.GetUIParentCore / 逻辑父链
/// 会把路由接到 PlacementTarget（或逻辑父级）上，所以弹层里的 PreviewMouseWheel 会先从主窗口隧道下来；
/// 页面上的 SmoothScroll 只在弹层列表还能同向滚动时让路，列表到边界（或列表很短不需要滚动）时
/// 页面就会接管并滚动；原生 ScrollViewer 在边界处也可能把事件继续向上冒泡。
///
/// 去重：Window 类处理器在隧道最外层先执行，处理完立刻把事件标记为 Handled；ScrollViewer 类处理器
/// 注册时 handledEventsToo=false，同一事件不会再次滚动弹层。若某些弹层事件路由没有经过 Window
/// （或 Window 处理器判定弹层不属于当前窗口），原有 ScrollViewer 处理器仍会兜底指针在弹层内的场景。
/// 另外，弹层打开时鼠标停在弹层外的滚轮事件根本不会经过弹层内的 ScrollViewer，只能由 Window 层接管。
/// </summary>
public static class WheelScrollIsolation
{
    /// <summary>每个滚轮「行」折算的像素高度（弹层列表项通常在 40–60px）。</summary>
    public const double DefaultLineHeight = 48.0;

    /// <summary>取不到系统设置，或系统设为「一次滚一屏」（-1）时的回退行数。</summary>
    public const int DefaultWheelScrollLines = 3;

    /// <summary>单次滚轮最多折算的行数，避免系统把行数设得很大时一滚到底。</summary>
    public const int MaxWheelScrollLines = 10;

    private const int MaxAncestorDepth = 256;
    private const int MaxDescendantNodes = 4096;

    private static readonly object SyncRoot = new();
    private static bool _registered;

    /// <summary>类处理器是否已注册（只读，便于自检 / 测试）。</summary>
    public static bool IsRegistered
    {
        get
        {
            lock (SyncRoot) return _registered;
        }
    }

    /// <summary>
    /// 注册弹出层滚轮隔离类处理器；幂等，重复调用不会重复注册。
    /// 返回 true 表示本次调用完成了注册，false 表示此前已经注册过。
    /// </summary>
    public static bool Register()
    {
        lock (SyncRoot)
        {
            if (_registered) return false;
            // 不监听 handledEventsToo：事件一旦被别的处理器标记已处理，就不再重复滚动弹层。
            EventManager.RegisterClassHandler(
                typeof(ScrollViewer),
                Mouse.PreviewMouseWheelEvent,
                new MouseWheelEventHandler(OnPreviewMouseWheel),
                handledEventsToo: false);
            // 窗口级类处理器：弹层打开时，鼠标在弹层外（页面空白 / 卡片 / 侧栏 / 下拉框本身）的滚轮
            // 也要滚当前打开的列表，且不带动页面。与上面的处理器一样幂等，只注册一次。
            EventManager.RegisterClassHandler(
                typeof(Window),
                Mouse.PreviewMouseWheelEvent,
                new MouseWheelEventHandler(OnWindowPreviewMouseWheel),
                handledEventsToo: false);
            _registered = true;
            return true;
        }
    }

    /// <summary>类处理器入口：仅拦截来源在弹出层内的滚轮，其它滚轮完全放行。</summary>
    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;
        var origin = e.OriginalSource as DependencyObject;
        var viewer = sender as ScrollViewer;
        if (HandleWheel(origin, viewer, e.Delta))
        {
            e.Handled = true;
            return;
        }

        // 兜底：鼠标捕获 / 焦点可能让 OriginalSource 落在主窗口元素上，但指针实际停在弹层上。
        // 此时用指针当前所在元素再判断一次，仍然只滚弹层并吞掉滚轮，避免页面跟着滚动。
        if (origin is not null
            && Mouse.DirectlyOver is UIElement { IsVisible: true } over
            && !ReferenceEquals(over, origin)
            && HandleWheel(over, currentViewer: null, e.Delta))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 窗口级类处理器入口：存在打开中的列表 / 选择弹层时，无论指针在弹层内还是弹层外，都滚动当前
    /// 最上层弹层的列表并截住滚轮。没有打开列表弹层时完全放行。
    /// </summary>
    private static void OnWindowPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;
        if (HandleOpenPopupWheel(e.OriginalSource as DependencyObject, sender as Window, e.Delta))
            e.Handled = true;
    }

    // ==================== 打开弹层：指针在弹层外也滚当前列表 ====================

    /// <summary>
    /// 处理「有打开中的列表弹层」时的滚轮：滚动当前打开弹层的列表，并返回 true 表示调用方应标记 Handled。
    /// 指针在某个列表弹层内时取该弹层；指针在弹层外（页面空白 / 卡片 / 侧栏 / 下拉框本身）时取最上层弹层，
    /// 滚弹层主列表；指针在弹层内时优先滚指针下最近的可滚动列表；到边界 / 短列表 / 弹层里没有可滚动列表时
    /// 同样返回 true（不滚动页面）。
    /// 没有打开中的列表弹层、弹层所属窗口不是 <paramref name="window"/>（例如主窗口开着弹层，滚轮却发生在
    /// 独立对话框上）或 <paramref name="wheelDelta"/> 为 0 时返回 false。
    /// </summary>
    public static bool HandleOpenPopupWheel(DependencyObject? originalSource, Window? window, int wheelDelta)
    {
        if (wheelDelta == 0) return false;

        var popups = FindOpenListPopups();
        if (popups.Count == 0) return false;

        var selected = SelectOpenPopup(popups, originalSource);
        var owner = FindOwnerWindow(selected.Popup);
        if (window is not null && owner is not null && !ReferenceEquals(owner, window)) return false;

        var target = FindTargetForOpenPopup(selected, originalSource);
        if (target is not null) ScrollByWheel(target, wheelDelta);
        return ShouldConsumeOpenPopupWheel(true, wheelDelta);
    }

    /// <summary>
    /// 查找当前打开中的列表弹层应滚动的 ScrollViewer（只读，不滚动）。没有打开中的列表弹层时返回 null；
    /// 弹层打开但内部没有 ScrollViewer 时也返回 null（调用方仍应吞掉滚轮，见 <see cref="ShouldConsumeOpenPopupWheel"/>）。
    /// 指针在选中的弹层内时优先取指针下最近的可滚动列表；否则取弹层里可滚动高度最大的主列表。
    /// </summary>
    public static ScrollViewer? FindOpenPopupScrollTarget(DependencyObject? originalSource = null)
    {
        var popups = FindOpenListPopups();
        if (popups.Count == 0) return null;
        return FindTargetForOpenPopup(SelectOpenPopup(popups, originalSource), originalSource);
    }

    /// <summary>当前是否存在打开中的列表 / 选择弹层（ComboBox 下拉、版本筛选、账户切换等）。</summary>
    public static bool HasOpenListPopup() => FindOpenListPopups().Count > 0;

    /// <summary>
    /// 纯逻辑：打开中的列表弹层是否应接管本次滚轮（无论指针在弹层内还是弹层外）。
    /// 没有打开列表弹层（页面正常滚动）或滚轮增量为 0 时返回 false；其余返回 true。
    /// 到边界 / 短列表 / 弹层里没有可滚动列表时同样返回 true，确保外层页面不跟着滚。
    /// </summary>
    public static bool ShouldConsumeOpenPopupWheel(bool hasOpenListPopup, int wheelDelta)
        => hasOpenListPopup && wheelDelta != 0;

    /// <summary>
    /// 纯逻辑：弹层是否属于「列表 / 选择型」弹层，是打开弹层滚轮隔离的服务对象。
    /// ComboBox 下拉即使列表很短（没有滚动高度）也算；自定义弹层只要含列表或滚动内容就算；
    /// 右键菜单与提示（ContextMenu / MenuItem / ToolTip）不算，避免普通菜单、提示让页面滚轮失效。
    /// </summary>
    public static bool ClassifyListOverlayPopup(bool isComboBoxPopup, bool hasListContent, bool isMenuOrTooltip)
        => !isMenuOrTooltip && (isComboBoxPopup || hasListContent);

    /// <summary>
    /// 判断一个打开中的 Popup 是否属于列表 / 选择型弹层（ComboBox 下拉、自定义列表弹层等）。
    /// 菜单与提示弹层返回 false；弹层已关闭也返回 false。供自检 / 调试使用。
    /// </summary>
    public static bool IsListOverlayPopup(Popup? popup, DependencyObject? popupRoot)
    {
        if (popup is null || popupRoot is null || !popup.IsOpen) return false;

        // 模板弹层直接就是菜单 / 提示（ContextMenu 的 Child 是自身、ToolTip 的 Child 是 ToolTip）。
        if (popup.Child is ContextMenu or MenuBase or ToolTip
            || popup.TemplatedParent is ContextMenu or MenuBase or ToolTip)
            return false;

        // ComboBox 下拉一定是列表选择弹层：即使列表很短（ScrollableHeight=0）也要接管滚轮，
        // 而且长列表不需要再遍历内容，避免每次滚轮都扫描几百个 ComboBoxItem。
        if (IsComboBoxPopup(popup)) return true;

        var scan = ScanPopupContent(popupRoot);
        return ClassifyListOverlayPopup(false, scan.HasListContent, scan.IsMenuOrTooltip);
    }

    // ==================== 打开弹层发现与目标定位 ====================

    /// <summary>
    /// 枚举当前打开中的列表 / 选择弹层。通过 PresentationSource.CurrentSources 找根视觉为 PopupRoot 的
    /// 独立演示源（弹层 HwndSource），再沿逻辑父链拿到对应的 Popup 对象；已关闭但 HwndSource 尚未移除的
    /// PopupRoot（IsOpen=false）会被过滤。返回顺序与 CurrentSources 一致，最后一个即最近打开（最上层）。
    /// </summary>
    private static List<OpenPopupInfo> FindOpenListPopups()
    {
        var result = new List<OpenPopupInfo>();
        foreach (var item in PresentationSource.CurrentSources)
        {
            if (item is not PresentationSource source) continue;
            var root = source.RootVisual;
            if (root is null || !IsPopupRoot(root)) continue;

            var popup = FindOwningPopup(root);
            if (popup is null || !popup.IsOpen) continue;
            if (!IsListOverlayPopup(popup, root)) continue;
            result.Add(new OpenPopupInfo(popup, root));
        }
        return result;
    }

    private static ScrollViewer? FindTargetForOpenPopup(OpenPopupInfo selected, DependencyObject? originalSource)
    {
        if (originalSource is not null && IsWithinPopupRoot(originalSource, selected.Root))
        {
            // 指针在选中的弹层内：保持原有语义，优先滚指针下最近的可滚动列表（弹层里可能有多个可滚区域）。
            var pointerTarget = FindScrollTarget(originalSource, currentViewer: null);
            if (pointerTarget is not null) return pointerTarget;
        }
        // 指针在弹层外：滚弹层主列表（可滚动高度最大者；都不可滚时退回第一个 ScrollViewer）。
        return FindScrollableDescendant(selected.Root);
    }

    /// <summary>
    /// 选出本次滚轮要服务的打开弹层：指针在某个打开中的列表弹层内时取该弹层（保持原有「指针在哪就滚哪」的语义）；
    /// 指针在所有列表弹层之外时取 CurrentSources 里最后一个（后创建 / 后打开，即最上层）。
    /// </summary>
    private static OpenPopupInfo SelectOpenPopup(List<OpenPopupInfo> popups, DependencyObject? originalSource)
    {
        if (originalSource is not null)
        {
            for (var i = popups.Count - 1; i >= 0; i--)
            {
                if (IsWithinPopupRoot(originalSource, popups[i].Root)) return popups[i];
            }
        }
        return popups[^1];
    }

    /// <summary>沿逻辑 / 视觉父链从 PopupRoot 找到对应的 Popup（PopupRoot 的逻辑父级就是 Popup）。</summary>
    private static Popup? FindOwningPopup(DependencyObject popupRoot)
    {
        DependencyObject? node = popupRoot;
        for (var depth = 0; depth < 8 && node is not null; depth++)
        {
            if (node is Popup popup) return popup;
            if (node is Window) break;
            node = GetParent(node);
        }
        return null;
    }

    /// <summary>
    /// 判断 Popup 是否为 ComboBox 下拉：模板里的 Popup 其 TemplatedParent 就是 ComboBox；
    /// 自定义模板下 TemplatedParent 可能为空，再沿父链向上找 ComboBox 兜底。
    /// </summary>
    private static bool IsComboBoxPopup(Popup popup)
    {
        if (popup.TemplatedParent is ComboBox) return true;

        var node = GetParent(popup);
        for (var depth = 0; depth < 16 && node is not null; depth++)
        {
            if (node is ComboBox) return true;
            if (node is Window or Popup) break;
            node = GetParent(node);
        }
        return false;
    }

    /// <summary>
    /// 扫描弹层内容：是否含列表 / 滚动内容（后续视为列表弹层），是否为菜单 / 提示（不参与隔离）。
    /// 只看类型，不依赖具体业务 ViewModel / x:Name，新增 ComboBox 或自定义 Popup 列表无需改这里。
    /// </summary>
    private static (bool HasListContent, bool IsMenuOrTooltip) ScanPopupContent(DependencyObject root)
    {
        var hasListContent = false;
        var isMenuOrTooltip = false;

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        var visited = 0;
        while (queue.Count > 0 && visited < MaxDescendantNodes)
        {
            var node = queue.Dequeue();
            visited++;

            // ScrollViewer：ComboBox 下拉 / 账户切换浮层 / 版本筛选；ItemsControl：ListBox 等；
            // ListBoxItem 覆盖 ComboBoxItem / ListViewItem；TreeViewItem 单独列。
            if (node is ScrollViewer or ItemsControl or ListBoxItem or TreeViewItem)
                hasListContent = true;
            // 右键菜单（默认模板的 ContextMenu 带 ScrollViewer，但不应吞掉页面滚轮）与提示不参与隔离。
            if (node is ContextMenu or MenuBase or ToolTip or MenuItem)
                isMenuOrTooltip = true;

            if (node is not (Visual or Visual3D)) continue;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is not null) queue.Enqueue(child);
            }
        }
        return (hasListContent, isMenuOrTooltip);
    }

    /// <summary>找 Popup 所属的窗口：优先沿 Popup 的父链（模板弹层 → 页面 → Window），兜底从 PlacementTarget 向上找。</summary>
    private static Window? FindOwnerWindow(Popup popup)
    {
        var node = GetParent(popup);
        for (var depth = 0; depth < MaxAncestorDepth && node is not null; depth++)
        {
            if (node is Window window) return window;
            node = GetParent(node);
        }

        node = popup.PlacementTarget;
        for (var depth = 0; depth < MaxAncestorDepth && node is not null; depth++)
        {
            if (node is Window window) return window;
            node = GetParent(node);
        }
        return null;
    }

    /// <summary>元素是否位于指定弹层根（PopupRoot）的内容树里；遇到其它弹层根或窗口即判定为不在。</summary>
    private static bool IsWithinPopupRoot(DependencyObject? element, DependencyObject root)
    {
        var node = element;
        for (var depth = 0; depth < MaxAncestorDepth && node is not null; depth++)
        {
            if (ReferenceEquals(node, root)) return true;
            if (node is Window || IsPopupRoot(node)) return false;
            node = GetParent(node);
        }
        return false;
    }

    /// <summary>打开中的列表弹层及其 PopupRoot（内部发现结果）。</summary>
    private sealed class OpenPopupInfo
    {
        public OpenPopupInfo(Popup popup, DependencyObject root)
        {
            Popup = popup;
            Root = root;
        }

        public Popup Popup { get; }

        public DependencyObject Root { get; }
    }

    // ==================== 事件处理（可测） ====================

    /// <summary>
    /// 处理一次滚轮输入：来源（或当前正在遍历的 ScrollViewer）位于弹出层内时，滚动弹层里的目标列表，
    /// 并返回 true 表示调用方应把事件标记为 Handled；否则返回 false 表示应保持原有页面滚动行为。
    /// 即使目标已到边界、找不到目标或没有可滚动高度，也返回 true，确保外层页面不会被带着滚动。
    /// </summary>
    public static bool HandleWheel(DependencyObject? originalSource, ScrollViewer? currentViewer, int wheelDelta)
    {
        if (wheelDelta == 0) return false;
        var sourceInPopup = IsInPopup(originalSource);
        var viewerInPopup = IsInPopup(currentViewer);
        if (!ShouldIsolate(sourceInPopup, viewerInPopup)) return false;

        var target = FindScrollTarget(originalSource, currentViewer);
        if (target is not null) ScrollByWheel(target, wheelDelta);
        return true;
    }

    /// <summary>
    /// 纯逻辑：是否应隔离本次滚轮。来源在弹层内，或事件路由上的当前 ScrollViewer 本身在弹层内，都应隔离；
    /// 与是否还能滚动无关（到边界也要保持 Handled，避免外层页面滚动）。
    /// </summary>
    public static bool ShouldIsolate(bool originalSourceInPopup, bool currentViewerInPopup)
        => originalSourceInPopup || currentViewerInPopup;

    // ==================== 弹出层判断（可测） ====================

    /// <summary>
    /// 判断元素是否位于弹出层（Popup / PopupRoot / Popup 内容）内。
    /// 视觉 / 逻辑父链命中 Popup 或内部 PopupRoot，或宿主于非 Window 的独立 PresentationSource（如弹层 HwndSource）时为 true；
    /// 元素在普通窗口（主窗口、独立对话框窗口）内、或尚未挂到任何树上的普通元素为 false。
    /// </summary>
    public static bool IsInPopup(DependencyObject? element)
    {
        if (element is null) return false;

        var node = element;
        for (var depth = 0; depth < MaxAncestorDepth && node is not null; depth++)
        {
            if (node is Popup || IsPopupRoot(node)) return true;
            // 走到普通窗口根：属于页面 / 独立窗口，不当作弹出层。
            if (node is Window) return false;
            node = GetParent(node);
        }

        // 父链没能走到 Window（弹层内容挂在独立 HwndSource 上）：用 PresentationSource 的根视觉兜底判断。
        // 普通窗口的根视觉是 Window；弹出源的根视觉是 PopupRoot 等非 Window 元素。
        if (element is Visual visual)
        {
            var root = PresentationSource.FromVisual(visual)?.RootVisual;
            if (root is not null && root is not Window) return true;
        }
        return false;
    }

    // ==================== 目标列表定位（可测） ====================

    /// <summary>
    /// 找出本次滚轮应该滚动的弹出层 ScrollViewer：
    /// 优先鼠标所在位置向上最近的弹层内可纵向滚动 ScrollViewer；没有时（例如停在弹层标题、搜索框或边框上）
    /// 从弹层根向下找可滚动高度最大的列表；都没有时退回当前事件路由上的弹层 ScrollViewer。
    /// 不在弹出层内时返回 null。
    /// </summary>
    public static ScrollViewer? FindScrollTarget(DependencyObject? originalSource, ScrollViewer? currentViewer = null)
    {
        ScrollViewer? popupAncestor = null;
        var node = originalSource;
        for (var depth = 0; depth < MaxAncestorDepth && node is not null; depth++)
        {
            if (node is Window) break;
            if (node is ScrollViewer viewer && IsInPopup(viewer))
            {
                // 已经有可滚动高度的就近列表直接用（滚动中列表的 ScrollableHeight 会实时变化）。
                if (viewer.ScrollableHeight > 0.5) return viewer;
                popupAncestor ??= viewer;
            }
            // 到弹层根为止；不再沿 PlacementTarget / 逻辑父链爬到页面里的 ScrollViewer。
            if (IsPopupRoot(node) || node is Popup) break;
            node = GetParent(node);
        }

        var host = FindPopupHost(originalSource);
        if (host is not null)
        {
            var descendant = FindScrollableDescendant(host);
            if (descendant is not null) return descendant;
        }
        if (popupAncestor is not null) return popupAncestor;
        if (currentViewer is not null && IsInPopup(currentViewer)) return currentViewer;
        return null;
    }

    // ==================== 滚动量计算（纯逻辑，可测） ====================

    /// <summary>把系统滚轮行数归一化：0 / 负数（含「一次滚一屏」的 -1）回退 3 行，过大的值封顶 10 行。</summary>
    public static int NormalizeWheelLines(int configuredLines)
        => configuredLines <= 0 ? DefaultWheelScrollLines : Math.Min(configuredLines, MaxWheelScrollLines);

    /// <summary>
    /// 计算滚动后的目标偏移并 Clamp 到 [0, ScrollableHeight]，不修改任何控件状态：
    /// wheelDelta &gt; 0 向上滚（偏移减小），&lt; 0 向下滚（偏移增大）。
    /// 物理滚动按 e.Delta / 120 × 行数 × 行高（像素）计算；逻辑滚动（按项）按 e.Delta / 120 × 行数吸附到整数项。
    /// </summary>
    public static double ComputeTargetOffset(
        double currentOffset,
        double scrollableHeight,
        int wheelDelta,
        int wheelScrollLines,
        double lineHeight = DefaultLineHeight,
        bool logicalScroll = false)
    {
        var limit = double.IsFinite(scrollableHeight) ? Math.Max(0.0, scrollableHeight) : 0.0;
        var from = double.IsFinite(currentOffset) ? Math.Clamp(currentOffset, 0.0, limit) : 0.0;
        if (wheelDelta == 0 || limit <= 0.0) return from;

        var lines = NormalizeWheelLines(wheelScrollLines);
        if (logicalScroll)
        {
            var items = Math.Round(wheelDelta / 120.0 * lines, MidpointRounding.AwayFromZero);
            // 高精度滚轮增量很小时仍保证至少移动 1 项，避免完全不动。
            if (items == 0) items = wheelDelta > 0 ? 1 : -1;
            return Math.Clamp(from - items, 0.0, limit);
        }

        var unit = double.IsFinite(lineHeight) && lineHeight > 0.0 ? lineHeight : DefaultLineHeight;
        var step = wheelDelta / 120.0 * lines * unit;
        return Math.Clamp(from - step, 0.0, limit);
    }

    /// <summary>
    /// 判断 ScrollViewer 是否按「项」做逻辑滚动（VerticalOffset 单位是项）。
    /// CanContentScroll 为 true 时通常是逻辑滚动；但 <c>VirtualizingPanel.ScrollUnit=Pixel</c>
    ///（例如资源页版本筛选的虚拟化 ListBox）即使 CanContentScroll=true，偏移仍以像素计，需要按像素滚动。
    /// 另外 CanContentScroll=true 只对实现 IScrollInfo 的虚拟化面板生效；普通 StackPanel 内容仍按像素滚动。
    /// </summary>
    public static bool IsLogicalItemScroll(ScrollViewer viewer)
    {
        if (viewer is null || !viewer.CanContentScroll) return false;

        // 部分场景下 ScrollUnit 会继承到 ScrollViewer 本身；也检查模板父级（ListBox 等）。
        if (VirtualizingPanel.GetScrollUnit(viewer) == ScrollUnit.Pixel) return false;
        if (viewer.TemplatedParent is { } templated
            && VirtualizingPanel.GetScrollUnit(templated) == ScrollUnit.Pixel)
            return false;

        // 兜底：沿父链找到设置 ScrollUnit=Pixel 的 ItemsControl / 面板（不跨出弹层或窗口）。
        var node = GetParent(viewer);
        for (var depth = 0; depth < 64 && node is not null; depth++)
        {
            if (IsPopupRoot(node) || node is Popup or Window) break;
            if (VirtualizingPanel.GetScrollUnit(node) == ScrollUnit.Pixel) return false;
            node = GetParent(node);
        }
        // 内容不是虚拟化面板（不实现 IScrollInfo）时，即使 CanContentScroll=true 也仍是像素滚动。
        return HasVirtualizingPanel(viewer);
    }

    // ==================== 实际滚动 ====================

    /// <summary>使用系统滚轮行数滚动指定 ScrollViewer（按像素或按项，自动判断）。</summary>
    public static void ScrollByWheel(ScrollViewer viewer, int wheelDelta)
    {
        if (viewer is null || wheelDelta == 0) return;
        ScrollByWheel(viewer, wheelDelta, SystemParameters.WheelScrollLines);
    }

    /// <summary>使用指定滚轮行数滚动指定 ScrollViewer；到边界时只 Clamp，不产生越界偏移。</summary>
    public static void ScrollByWheel(ScrollViewer viewer, int wheelDelta, int wheelScrollLines)
    {
        if (viewer is null || wheelDelta == 0) return;
        var limit = viewer.ScrollableHeight;
        if (!double.IsFinite(limit) || limit <= 0.0) return;

        var from = Math.Clamp(viewer.VerticalOffset, 0.0, limit);
        var logicalScroll = IsLogicalItemScroll(viewer);
        var target = ComputeTargetOffset(from, limit, wheelDelta, wheelScrollLines, DefaultLineHeight, logicalScroll);
        if (Math.Abs(target - from) > 0.01)
            viewer.ScrollToVerticalOffset(target);
    }

    // ==================== 树遍历辅助 ====================

    private static bool IsPopupRoot(DependencyObject node)
    {
        var type = node.GetType();
        return type.Name == "PopupRoot"
            && type.Namespace is { } ns
            && ns.StartsWith("System.Windows.Controls", StringComparison.Ordinal);
    }

    /// <summary>取视觉父级；没有视觉父级时退回逻辑父级 / 模板父级（弹出层内容、模板子元素需要）。</summary>
    private static DependencyObject? GetParent(DependencyObject? node)
    {
        if (node is null) return null;

        if (node is Visual or Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent is not null) return visualParent;
        }
        if (node is FrameworkContentElement content)
        {
            if (content.Parent is not null) return content.Parent;
            var logical = LogicalTreeHelper.GetParent(node);
            if (logical is not null) return logical;
            return content.TemplatedParent;
        }
        if (node is FrameworkElement element)
        {
            if (element.Parent is not null) return element.Parent;
            var logical = LogicalTreeHelper.GetParent(node);
            if (logical is not null) return logical;
            return element.TemplatedParent;
        }
        return LogicalTreeHelper.GetParent(node);
    }

    /// <summary>找到弹层内容的根（优先内部 PopupRoot，退而求其次用 Popup.Child）。</summary>
    private static DependencyObject? FindPopupHost(DependencyObject? element)
    {
        Popup? popup = null;
        var node = element;
        for (var depth = 0; depth < MaxAncestorDepth && node is not null; depth++)
        {
            if (IsPopupRoot(node)) return node;
            if (node is Popup owner) popup ??= owner;
            if (node is Window) break;
            node = GetParent(node);
        }
        return popup?.Child;
    }

    /// <summary>从弹层根向下广度优先查找可纵向滚动的 ScrollViewer；优先 ScrollableHeight 最大的列表。</summary>
    private static ScrollViewer? FindScrollableDescendant(DependencyObject host)
    {
        ScrollViewer? best = null;
        ScrollViewer? fallback = null;
        var bestHeight = 0.5;

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(host);
        var visited = 0;
        while (queue.Count > 0 && visited < MaxDescendantNodes)
        {
            var node = queue.Dequeue();
            visited++;

            if (node is ScrollViewer viewer && IsInPopup(viewer))
            {
                fallback ??= viewer;
                if (viewer.ScrollableHeight > bestHeight)
                {
                    bestHeight = viewer.ScrollableHeight;
                    best = viewer;
                }
            }

            if (node is not (Visual or Visual3D)) continue;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is not null) queue.Enqueue(child);
            }
        }
        return best ?? fallback;
    }

    /// <summary>视觉子树里是否存在虚拟化面板（VirtualizingStackPanel 等实现 IScrollInfo 的项宿主）。</summary>
    private static bool HasVirtualizingPanel(ScrollViewer viewer)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(viewer);
        var visited = 0;
        while (queue.Count > 0 && visited < 512)
        {
            var node = queue.Dequeue();
            visited++;
            if (node is VirtualizingPanel) return true;
            if (node is not (Visual or Visual3D)) continue;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is not null) queue.Enqueue(child);
            }
        }
        return false;
    }
}
