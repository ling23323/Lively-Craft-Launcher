using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace LivelyCraft.Views;

/// <summary><see cref="MessageDialog.ConfirmWithOption"/> 与 <see cref="MessageDialogView"/> 的返回结果。</summary>
public sealed record MessageDialogResult(bool Confirmed, bool OptionChecked);

/// <summary>
/// 统一主题的消息 / 确认对话框：替代系统 MessageBox，跟随浅色 / 深色主题与强调色。
/// 带可选勾选项的确认（例如删除版本时勾选「删除游戏文件」）优先使用内置模态卡片，旧窗口回退同样支持。
/// </summary>
public partial class MessageDialog : Window
{
    private readonly bool _withOption;

    /// <summary>回退到独立窗口时，用户是否勾选了可选项（仅在点「确定」且勾选框可用时为 true）。</summary>
    public bool OptionChecked { get; private set; }

    private MessageDialog(string title, string message, string okText, string? noText,
        string? optionText = null, bool optionDefault = false, bool optionEnabled = true, string? optionHint = null)
    {
        InitializeComponent();
        Title = string.IsNullOrWhiteSpace(title) ? "提示" : title;
        TitleText.Text = Title;
        MessageText.Text = message ?? "";
        OkButton.Content = string.IsNullOrWhiteSpace(okText) ? "确定" : okText;

        if (noText is not null)
        {
            NoButton.Content = string.IsNullOrWhiteSpace(noText) ? "取消" : noText;
            NoButton.Visibility = Visibility.Visible;
        }

        _withOption = !string.IsNullOrWhiteSpace(optionText);
        if (_withOption)
        {
            OptionPanel.Visibility = Visibility.Visible;
            OptionTextBlock.Text = optionText!.Trim();
            // 勾选框内容是可换行的 TextBlock，显式补上无障碍名称，UIA 读屏 / 自动化测试可按文案找到它。
            AutomationProperties.SetName(OptionCheckBox, OptionTextBlock.Text);
            OptionCheckBox.IsEnabled = optionEnabled;
            // 不可用勾选时强制不勾选；默认值只在可用且调用方要求时生效。
            OptionCheckBox.IsChecked = optionEnabled && optionDefault;

            var hint = (optionHint ?? "").Trim();
            if (!optionEnabled && hint.Length == 0) hint = "当前无法删除游戏文件，本次只会移除版本记录。";
            if (hint.Length > 0)
            {
                OptionHintText.Text = hint;
                OptionHintText.Visibility = Visibility.Visible;
            }
        }

        // 默认焦点在「确定」：Enter 直接确认，Tab 可切到勾选框 / 取消。
        Loaded += (_, _) => OkButton.Focus();
    }

    /// <summary>普通提示：只显示一个「确定」按钮。</summary>
    public static void Show(Window? owner, string title, string message, string okText = "确定")
    {
        // 优先用主窗口的内置模态卡片；没有主窗口 / 已经开着别的模态时退回旧的独立窗口。
        // 旧 Show 会阻塞到用户点「确定」，这里用嵌套消息循环保持同样的调用顺序语义。
        var host = InAppDialog.ResolveModalHost();
        if (host is not null
            && InAppDialog.TryShowBlocking(host, new MessageDialogView(message, okText, null), NormalizeTitle(title), out _))
        {
            return;
        }
        _ = new MessageDialog(title, message, okText, null).ShowModal(owner);
    }

    /// <summary>确认提示：显示「确定 / 取消」，用户点「确定」时返回 true。</summary>
    public static bool Confirm(Window? owner, string title, string message,
        string yesText = "确定", string noText = "取消")
    {
        // 模态卡片需要等待用户选择：用嵌套消息循环保持旧的同步签名，所有调用点无需改动。
        var host = InAppDialog.ResolveModalHost();
        if (host is not null
            && InAppDialog.TryShowBlocking(host, new MessageDialogView(message, yesText, noText), NormalizeTitle(title), out var result))
        {
            // Esc / 关闭按钮 / 点遮罩 → null，按「取消」处理。
            return result is true;
        }
        return new MessageDialog(title, message, yesText, noText).ShowModal(owner) == true;
    }

    /// <summary>
    /// 带可选勾选项的确认：显示「确定 / 取消」与一个 CheckBox，返回用户是否确认以及是否勾选。
    /// 默认 <paramref name="optionDefault"/> = false（不勾选，保持只删记录的安全默认）；
    /// <paramref name="optionEnabled"/> = false 时勾选框禁用，<paramref name="optionHint"/>（或内置兜底文案）显示原因。
    /// 点「取消」/ Esc / 关闭窗口 / 点遮罩都返回 (false, false)；取消时勾选状态不生效。
    /// </summary>
    public static (bool Confirmed, bool OptionChecked) ConfirmWithOption(
        Window? owner,
        string title,
        string message,
        string optionText,
        string yesText = "删除",
        string noText = "取消",
        bool optionDefault = false,
        bool optionEnabled = true,
        string? optionHint = null)
    {
        // 模态卡片：用嵌套消息循环保持同步签名；结果是一个 record，仍与旧调用点的 bool 结果区分开。
        var host = InAppDialog.ResolveModalHost();
        if (host is not null
            && InAppDialog.TryShowBlocking(host,
                new MessageDialogView(message, yesText, noText, optionText, optionDefault, optionEnabled, optionHint),
                NormalizeTitle(title), out var result))
        {
            if (result is MessageDialogResult optionResult)
            {
                return (optionResult.Confirmed, optionResult.Confirmed && optionResult.OptionChecked);
            }
            // Esc / 关闭按钮 / 点遮罩 → null；按取消处理。
            return (result is true, false);
        }

        // 回退到旧独立窗口：勾选状态从窗口读取，确认后才生效。
        var dialog = new MessageDialog(title, message, yesText, noText, optionText, optionDefault, optionEnabled, optionHint);
        var confirmed = dialog.ShowModal(owner) == true;
        return (confirmed, confirmed && dialog.OptionChecked);
    }

    /// <summary>卡片头标题：与旧对话框窗口标题的默认值保持一致。</summary>
    private static string? NormalizeTitle(string? title)
        => string.IsNullOrWhiteSpace(title) ? "提示" : title;

    private bool? ShowModal(Window? owner)
    {
        var target = ResolveOwner(owner);
        if (target is not null)
        {
            try
            {
                Owner = target;
            }
            catch
            {
                /* 所有者窗口正在关闭等情况：退回无主对话框，避免抛异常 */
            }
        }
        return ShowDialog();
    }

    /// <summary>
    /// 选择所有者：显式传入的窗口优先，否则用主窗口。
    /// 窗口未加载 / 已最小化时不给 Owner，否则对话框会被一起隐藏或定位到屏幕外。
    /// </summary>
    private static Window? ResolveOwner(Window? owner)
    {
        try
        {
            var candidate = owner ?? Application.Current?.MainWindow;
            if (candidate is null || !candidate.IsLoaded) return null;
            if (candidate.WindowState == WindowState.Minimized) return null;
            return candidate;
        }
        catch
        {
            return null;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Enter = 确定：即使用户把焦点移到勾选框上，也保持与默认按钮一致的确认语义。
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Ok_Click(this, new RoutedEventArgs());
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // 单按钮提示里「取消」按钮是隐藏的，这里兜底 Esc 关闭。
        if (e.Key == Key.Escape)
        {
            OptionChecked = false;
            DialogResult = false;
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        OptionChecked = _withOption && OptionCheckBox.IsEnabled && OptionCheckBox.IsChecked == true;
        DialogResult = true;
    }

    private void No_Click(object sender, RoutedEventArgs e)
    {
        OptionChecked = false;
        DialogResult = false;
    }
}
