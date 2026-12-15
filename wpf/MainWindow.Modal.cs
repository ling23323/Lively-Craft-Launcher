using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using LivelyCraft.Services;

namespace LivelyCraft;

/// <summary>应用内模态层（LCML 风格）：账户选择 / 登录 / 启动失败报告 / 清理缓存等卡片。</summary>
public partial class MainWindow
{
    /* ---------------- 应用内模态层（LCML 风格）：账户选择 / 登录 / 启动失败报告 ---------------- */

    /// <summary>卡片收起时的缩放值（打开时从该值放大到 1）。</summary>
    private const double ModalCardHiddenScale = 0.97;

    /// <summary>模态内容层收起时的缩放值（打开时从该值放大到 1）。</summary>
    private const double ModalContentHiddenScale = 0.97;

    private bool _modalOpen;
    private int _modalGeneration;

    /// <summary>模态层关闭时触发（Esc / 点遮罩 / 关闭按钮 / 内容主动关闭都会触发）。</summary>
    public event EventHandler? ModalClosed;

    /// <summary>最近一次关闭模态层时携带的结果；<see cref="ShowModalAsync"/> 以它作为返回值。</summary>
    public object? ModalResult { get; private set; }

    public bool IsModalOpen => _modalOpen;

    /// <summary>
    /// 在主窗口内显示一个 UserControl 模态卡片（不新开窗口）。
    /// 返回 false 表示无法显示（内容为空 / 窗口未初始化）；已有模态时先收起旧的再显示新的。
    /// </summary>
    public bool ShowModal(UserControl content, string? title = null)
    {
        if (content is null) return false;
        if (!Dispatcher.CheckAccess())
        {
            var shown = false;
            Dispatcher.Invoke(new Action(() => shown = ShowModal(content, title)));
            return shown;
        }
        if (ModalOverlay is null) return false;

        // 同一时间只有一个模态：替换内容前先立即收起旧的（旧内容会收到 Unloaded，自行取消后台任务），
        // 并通知旧模态的等待方，避免它们的 await 永远不结束。
        // 记住「是否已经打开」：已打开时只让新内容淡入，不要再让整层 dim / 卡片从 0 重播（会闪白一下）。
        var replacing = _modalOpen;
        if (replacing)
        {
            _modalOpen = false;
            ModalResult = null;
            ContentHost.ClearValue(UIElement.EffectProperty);
            FinishModalClose(++_modalGeneration);
        }

        _modalOpen = true;
        ModalResult = null;
        ++_modalGeneration; // 让仍在淡出的旧关闭动画失效
        UpdateModalCardMaxHeight();

        ModalTitle.Text = title ?? "";
        ModalTitle.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;
        ModalContentHost.Content = content;
        ModalOverlay.Visibility = Visibility.Visible;
        // 清掉页面里原来的键盘焦点：否则按空格 / 回车会误触遮罩下面的按钮（例如再次启动）。
        Keyboard.ClearFocus();

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyModalOpenState();
            return true;
        }

        // 背景虚化：只模糊页面内容区（标题栏 / 导航保持清晰），关闭时清除。
        ContentHost.Effect = new BlurEffect { Radius = 12, KernelType = KernelType.Gaussian };
        var duration = ModalAnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        if (replacing)
        {
            // 已打开时替换内容：遮罩 / 卡片保持当前状态（不重播从 0 开始），只让新内容淡入。
            ModalOverlay.BeginAnimation(UIElement.OpacityProperty, null);
            ModalOverlay.Opacity = 1;
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            ModalCardScale.ScaleX = 1;
            ModalCardScale.ScaleY = 1;
        }
        else
        {
            // 从当前值开始（快速开关时遮罩可能还在淡出途中），避免亮度闪一下。
            var overlayFrom = ModalOverlay.Visibility == Visibility.Visible ? Math.Clamp(ModalOverlay.Opacity, 0, 1) : 0;
            ModalOverlay.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(overlayFrom, 1, duration) { EasingFunction = ease });
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(ModalCardScale.ScaleX, 1, duration) { EasingFunction = ease });
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(ModalCardScale.ScaleY, 1, duration) { EasingFunction = ease });
        }
        AnimateModalContentIn(duration, ease);
        return true;
    }

    /// <summary>模态内容层的入场动画：opacity 0→1、scale 0.97→1。</summary>
    private void AnimateModalContentIn(TimeSpan duration, IEasingFunction ease)
    {
        // 先清掉可能还在跑的关闭动画，再从 0 / 0.97 重新淡入，内容替换时不会闪白。
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(ModalContentHiddenScale, 1, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(ModalContentHiddenScale, 1, duration) { EasingFunction = ease });
    }

    /// <summary>把模态层直接切到打开状态（关闭动画 / 重新打开时用）：先清动画再赋值，避免被动画保持值盖住。</summary>
    private void ApplyModalOpenState()
    {
        ContentHost.ClearValue(UIElement.EffectProperty);
        ModalOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalOverlay.Opacity = 1;
        ModalCardScale.ScaleX = 1;
        ModalCardScale.ScaleY = 1;
        ModalContentHost.Opacity = 1;
        ModalContentScale.ScaleX = 1;
        ModalContentScale.ScaleY = 1;
        ModalOverlay.Visibility = Visibility.Visible;
    }

    /// <summary>模态卡片最大高度跟随窗口：小窗口下留边距，内容由卡片内的 ScrollViewer 滚动。</summary>
    private void UpdateModalCardMaxHeight()
    {
        if (ModalCard is null) return;
        var height = ActualHeight > 0 ? ActualHeight : SystemParameters.WorkArea.Height;
        ModalCard.MaxHeight = Math.Max(320, height - 90);
    }

    public void CloseModal() => CloseModal(null);

    /// <summary>关闭模态层并把结果交给 <see cref="ShowModalAsync"/> 的等待方（不传结果时用 <see cref="CloseModal()"/>）。</summary>
    public void CloseModal(object? result)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => CloseModal(result)));
            return;
        }
        if (!_modalOpen) return;
        _modalOpen = false;
        ModalResult = result;
        // 卡片淡出期间立即恢复内容清晰，避免窗口看起来「一直模糊」。
        ContentHost.ClearValue(UIElement.EffectProperty);

        var generation = ++_modalGeneration;
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            FinishModalClose(generation);
            return;
        }
        var duration = ModalAnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        // 以遮罩淡出作为收尾时钟；卡片与内容层同时反向（缩放回 0.97 / 淡出），结束后再整体隐藏。
        var fade = new DoubleAnimation(ModalOverlay.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) => FinishModalClose(generation);
        ModalOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(ModalCardScale.ScaleX, ModalCardHiddenScale, duration) { EasingFunction = ease });
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(ModalCardScale.ScaleY, ModalCardHiddenScale, duration) { EasingFunction = ease });
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(ModalContentHost.Opacity, 0, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(ModalContentScale.ScaleX, ModalContentHiddenScale, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(ModalContentScale.ScaleY, ModalContentHiddenScale, duration) { EasingFunction = ease });
    }

    /// <summary>把模态层切回收起状态并通知等待方；期间又打开了新模态（generation 变化）时放弃。</summary>
    private void FinishModalClose(int generation)
    {
        if (generation != _modalGeneration) return;
        ModalOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalOverlay.Opacity = 0;
        ModalOverlay.Visibility = Visibility.Collapsed;
        ModalCardScale.ScaleX = ModalCardHiddenScale;
        ModalCardScale.ScaleY = ModalCardHiddenScale;
        ModalContentHost.Opacity = 0;
        ModalContentScale.ScaleX = ModalContentHiddenScale;
        ModalContentScale.ScaleY = ModalContentHiddenScale;
        ModalContentHost.Content = null;
        ModalTitle.Text = "";
        ModalTitle.Visibility = Visibility.Collapsed;
        ModalClosed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>主窗口关闭时同步收掉模态层：等待模态结果的调用方必须拿到结果，否则会一直挂起。</summary>
    private void ForceCloseModalOnWindowClosed()
    {
        if (!_modalOpen) return;
        _modalOpen = false;
        ModalResult = null;
        ContentHost.ClearValue(UIElement.EffectProperty);
        FinishModalClose(++_modalGeneration);
    }

    /// <summary>点击遮罩空白处关闭；点在卡片内部（事件冒泡到这里）不关闭。Esc 由窗口级 PreviewKeyDown 处理。</summary>
    private void ModalOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_modalOpen) return;
        if (!ReferenceEquals(e.OriginalSource, ModalOverlay)) return;
        e.Handled = true;
        CloseModal();
    }

    private void ModalClose_Click(object sender, RoutedEventArgs e) => CloseModal();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_paletteOpen)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseCommandPalette();
                return;
            }
            if (e.Key is Key.Down or Key.Up)
            {
                var delta = e.Key == Key.Down ? 1 : -1;
                var count = CommandPaletteList.Items.Count;
                if (count > 0)
                {
                    CommandPaletteList.SelectedIndex = (CommandPaletteList.SelectedIndex + delta + count) % count;
                    CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                RunCommandPaletteSelection();
                return;
            }
        }

        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (_paletteOpen) CloseCommandPalette();
            else if (!_modalOpen) OpenCommandPalette();
            return;
        }

        if (_modalOpen && e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseModal();
            return;
        }

        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            _vm.RefreshCurrentPage();
            return;
        }

        // Ctrl+1..8 快速切换侧栏导航（与 PCL2 / HMCL 的习惯一致）。
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            var index = e.Key switch
            {
                >= Key.D1 and <= Key.D8 => (int)e.Key - (int)Key.D1,
                >= Key.NumPad1 and <= Key.NumPad8 => (int)e.Key - (int)Key.NumPad1,
                _ => -1,
            };
            if (index >= 0 && index < _vm.NavItems.Count)
            {
                e.Handled = true;
                _vm.Navigate(_vm.NavItems[index]);
            }
        }
    }

    /// <summary>
    /// 显示模态层并等待关闭：结果由 <see cref="CloseModal(object?)"/> 传入；
    /// 用户按 Esc / 点遮罩 / 点关闭时结果为 null。
    /// </summary>
    public Task<object?> ShowModalAsync(UserControl content, string? title = null)
    {
        // 先显示、再订阅：ShowModal 在替换旧模态时会触发一次 ModalClosed，不能让它把新模态当成已关闭。
        if (!ShowModal(content, title)) return Task.FromResult<object?>(null);

        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, EventArgs e)
        {
            ModalClosed -= Handler;
            completion.TrySetResult(ModalResult);
        }
        ModalClosed += Handler;
        return completion.Task;
    }

}
