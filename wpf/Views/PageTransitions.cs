using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LivelyCraft.Services;

namespace LivelyCraft.Views;

/// <summary>
/// 页面内「分区切换」的轻量过渡动画（设置、版本设置、游戏、账户四个页面共用）。
/// 只改 Opacity 与 RenderTransform，不参与布局测量，因此不会改变页面尺寸与绑定；
/// 是否播放 / 时长跟随「设置 → 外观 → 动效」。
/// </summary>
internal static class PageTransitions
{
    /// <summary>入场起始纵向偏移（像素）：从下方滑入。</summary>
    private const double EnterOffset = 10;

    /// <summary>每个元素最近一次动画的标识：旧动画的完成回调不会清掉新动画刚设置的状态。</summary>
    private static readonly ConditionalWeakTable<UIElement, object> Tokens = new();

    /// <summary>动效开关：关闭时直接显示最终状态（不播放动画）。</summary>
    public static bool Enabled => AppServices.Store.Settings.AnimationsEnabled;

    /// <summary>动画时长：跟随「设置 → 外观 → 动画速度」（快 120 / 正常 180 / 慢 260 毫秒）。</summary>
    public static TimeSpan Duration => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 120,
            "慢" => 260,
            _ => 180,
        });

    /// <summary>
    /// 分区入场：透明度 0→1，同时从下方 10px 滑入。
    /// 连续切换时直接覆盖旧动画（BeginAnimation 会替换旧时钟），不会叠加。
    /// </summary>
    public static void PlayEnter(UIElement element)
    {
        var token = NextToken(element);
        // 先复位到最终状态：动画关闭时停在这里；开启动画时再设成起始值。
        ResetState(element);
        if (!Enabled) return;

        var duration = Duration;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

        if (EnsureTranslate(element) is { } translate)
        {
            translate.Y = EnterOffset;
            translate.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(EnterOffset, 0, duration) { EasingFunction = ease });
        }

        element.Opacity = 0;
        var fade = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // 动画途中又被新的切换接管：交给新动画继续，这里不要复位。
            if (!IsCurrentToken(element, token)) return;
            ForgetToken(element);
            // 结束后清掉 HeldEnd 的动画值，否则之后直接赋值会被动画保持值挡住。
            ResetState(element);
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>对滚动容器里的内容执行入场动画（容器没有内容时退回容器本身）。</summary>
    public static void PlayEnterContent(ScrollViewer? scrollViewer)
    {
        if (scrollViewer is null) return;
        PlayEnter(scrollViewer.Content as UIElement ?? scrollViewer);
    }

    /// <summary>把元素复位到「完全显示、无位移」的最终状态，并清掉残留动画。</summary>
    private static void ResetState(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        if (element.RenderTransform is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.Y = 0;
        }
    }

    /// <summary>
    /// 取元素用于纵向位移的 TranslateTransform：已有就复用，没有变换才新建。
    /// 元素已有别的变换（例如缩放）时返回 null，本次只做淡入，避免覆盖原变换。
    /// </summary>
    private static TranslateTransform? EnsureTranslate(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform translate) return translate;
        if (element.RenderTransform is not null && !element.RenderTransform.Value.IsIdentity) return null;
        var created = new TranslateTransform();
        element.RenderTransform = created;
        return created;
    }

    private static object NextToken(UIElement element)
    {
        var token = new object();
        Tokens.AddOrUpdate(element, token);
        return token;
    }

    private static bool IsCurrentToken(UIElement element, object token)
        => Tokens.TryGetValue(element, out var current) && ReferenceEquals(current, token);

    private static void ForgetToken(UIElement element) => Tokens.Remove(element);
}
