using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft;

/// <summary>通知与进度：右下角全局进度卡片、左下角短暂 Toast 提示。</summary>
public partial class MainWindow
{
    /* ---------------- 全局进度卡片：右下角的启动 / 安装 / 修复进度 ---------------- */

    private bool _globalProgressVisible;
    private bool _bottomLeftCardVisible;
    private long _appliedProgressVersion;

    /// <summary>进度卡片收起时的下移距离（px）：与 MainWindow.xaml 里 GlobalProgressSlide 的初值保持一致。</summary>
    private const double GlobalProgressHiddenOffset = 16;

    /// <summary>全局进度事件可能在后台线程触发，这里统一切回 UI 线程再渲染。</summary>
    private void OnGlobalProgressChanged(GlobalProgressState state)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyGlobalProgress(state);
            }));
    }

    /// <summary>把最新快照应用到右下角卡片：空闲时淡出收起，有任务或结束文案时淡入。</summary>
    private void ApplyGlobalProgress(GlobalProgressState state)
    {
        // 并发的全局任务可能让事件乱序到达：丢弃比已应用快照更旧的快照。
        if (state.Version < _appliedProgressVersion) return;
        _appliedProgressVersion = state.Version;

        if (state.IsIdle || string.IsNullOrWhiteSpace(state.Title))
        {
            HideGlobalProgressCard();
            return;
        }

        GlobalProgressTitle.Text = state.Title;
        var detail = (state.Detail ?? "").Trim();
        GlobalProgressDetail.Text = detail;
        GlobalProgressDetail.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        var percent = Math.Clamp(state.Percent, 0, 100);
        // 进行中且百分比未知时用不确定进度条；结束状态由 Detail 文案说明，不再显示百分比。
        GlobalProgressBar.IsIndeterminate = state.Active && state.Percent <= 0;
        GlobalProgressBar.Value = percent;
        GlobalProgressPercent.Text = state.Percent <= 0 ? "进行中" : $"{percent:0}%";
        GlobalProgressPercent.Visibility = state.Active ? Visibility.Visible : Visibility.Collapsed;

        ShowGlobalProgressCard();
    }

    /// <summary>显示卡片；开启界面动画时淡入 + 轻微上移，否则直接显示。</summary>
    private void ShowGlobalProgressCard()
    {
        _globalProgressVisible = true;
        GlobalProgressContent.Visibility = Visibility.Visible;
        UpdateBottomLeftDivider();
        ShowBottomLeftCard();
    }

    /// <summary>显示右下角合并卡片（运行中版本 + 进度共用）；开启界面动画时淡入 + 轻微上移。</summary>
    private void ShowBottomLeftCard()
    {
        if (_bottomLeftCardVisible) return;
        _bottomLeftCardVisible = true;
        GlobalProgressCard.Visibility = Visibility.Visible;
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyBottomLeftCardState(shown: true);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        // 从当前值开始（淡出途中又来了新任务）：直接跳到 0 会闪一下；旧动画由 BeginAnimation 覆盖。
        GlobalProgressCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(GlobalProgressCard.Opacity, 1, duration) { EasingFunction = ease });
        GlobalProgressSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(GlobalProgressSlide.Y, 0, duration) { EasingFunction = ease });
    }

    /// <summary>收起卡片（任务结束且没有别的任务时）。重复调用安全。</summary>
    private void HideGlobalProgressCard()
    {
        _globalProgressVisible = false;
        GlobalProgressContent.Visibility = Visibility.Collapsed;
        UpdateBottomLeftDivider();
        if (!_runningGamesVisible) HideBottomLeftCard();
    }

    /// <summary>收起右下角合并卡片（进度和运行中版本都不再需要时）。</summary>
    private void HideBottomLeftCard()
    {
        if (!_bottomLeftCardVisible) return;
        _bottomLeftCardVisible = false;
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyBottomLeftCardState(shown: false);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(GlobalProgressCard.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // 淡出途中又开始了新任务 / 出现运行中版本：不要真的收起。
            if (_bottomLeftCardVisible || _globalProgressVisible || _runningGamesVisible) return;
            ApplyBottomLeftCardState(shown: false);
        };
        GlobalProgressCard.BeginAnimation(UIElement.OpacityProperty, fade);
        GlobalProgressSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(GlobalProgressSlide.Y, GlobalProgressHiddenOffset, duration) { EasingFunction = ease });
    }

    /// <summary>把合并卡片直接切到显示 / 隐藏的最终状态：先清动画再赋值，避免被动画保持值盖住。</summary>
    private void ApplyBottomLeftCardState(bool shown)
    {
        GlobalProgressCard.BeginAnimation(UIElement.OpacityProperty, null);
        GlobalProgressSlide.BeginAnimation(TranslateTransform.YProperty, null);
        GlobalProgressCard.Opacity = shown ? 1 : 0;
        GlobalProgressSlide.Y = shown ? 0 : GlobalProgressHiddenOffset;
        GlobalProgressCard.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>同时有运行中版本和进度时显示分隔线，把两种信息排在同一张卡里。</summary>
    private void UpdateBottomLeftDivider()
    {
        if (RunningGamesDivider is null) return;
        RunningGamesDivider.Visibility = _globalProgressVisible && _runningGamesVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /* ---------------- Toast：非阻塞结果提示，几秒后自动消失 ---------------- */

    /// <summary>Toast 停留时长（毫秒）。</summary>
    private const int ToastDurationMilliseconds = 3200;

    private DispatcherTimer? _toastTimer;
    private bool _toastVisible;
    private int _toastGeneration;

    /// <summary>
    /// 在左下角弹出一条自动消失的 toast；没有主窗口时静默忽略。
    /// 可从任意线程调用（内部会切回 UI 线程）。
    /// </summary>
    public static void ShowToast(string message) => ShowToast(message, warning: false);

    /// <summary>同上；warning=true 时图标用警示色，用于「完成但有问题」的结果。</summary>
    public static void ShowToast(string message, bool warning)
    {
        if (Application.Current?.MainWindow is MainWindow window) window.ShowToastInternal(message, warning);
    }

    private void ShowToastInternal(string message, bool warning)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ShowToastInternal(message, warning)));
            return;
        }

        ToastText.Text = message.Trim();
        ToastIcon.Text = warning ? "⚠" : "✔";
        ToastIcon.SetResourceReference(TextBlock.ForegroundProperty, warning ? "RedBrush" : "GreenBrush");

        var wasVisible = _toastVisible;
        _toastVisible = true;
        _toastGeneration++;
        ToastCard.Visibility = Visibility.Visible;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyToastState(shown: true);
        }
        else if (!wasVisible)
        {
            var duration = AnimationDuration();
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            // 从当前值开始：上一条 toast 的淡出动画还没播完时直接跳到 0 会闪一下；
            // 连续 toast（wasVisible 分支）只替换文字并重新计时，不重放动画，因此不会叠加残留。
            ToastCard.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(ToastCard.Opacity, 1, duration) { EasingFunction = ease });
            ToastSlide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(ToastSlide.Y, 0, duration) { EasingFunction = ease });
        }

        // 多条 toast 时直接替换文字并重新计时，不排队。
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ToastDurationMilliseconds) };
            _toastTimer.Tick += (_, _) => HideToast();
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>淡出并收起 toast；期间来了新 toast 会取消收起（generation 校验）。</summary>
    private void HideToast()
    {
        _toastTimer?.Stop();
        if (!_toastVisible) return;
        _toastVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyToastState(shown: false);
            return;
        }

        var generation = ++_toastGeneration;
        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(ToastCard.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_toastVisible || generation != _toastGeneration) return;
            ApplyToastState(shown: false);
        };
        ToastCard.BeginAnimation(UIElement.OpacityProperty, fade);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(ToastSlide.Y, 6, duration) { EasingFunction = ease });
    }

    /// <summary>把 toast 直接切到显示 / 隐藏的最终状态（关闭动画或动画结束时用）。</summary>
    private void ApplyToastState(bool shown)
    {
        ToastCard.BeginAnimation(UIElement.OpacityProperty, null);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);
        ToastCard.Opacity = shown ? 1 : 0;
        ToastSlide.Y = shown ? 0 : 10;
        ToastCard.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

}
