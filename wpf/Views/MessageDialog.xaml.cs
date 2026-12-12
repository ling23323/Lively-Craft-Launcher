using System.Windows;
using System.Windows.Input;

namespace LivelyCraft.Views;

/// <summary>
/// 统一主题的消息 / 确认对话框：替代系统 MessageBox，跟随浅色 / 深色主题与强调色。
/// </summary>
public partial class MessageDialog : Window
{
    private MessageDialog(string title, string message, string okText, string? noText)
    {
        InitializeComponent();
        Title = string.IsNullOrWhiteSpace(title) ? "提示" : title;
        TitleText.Text = Title;
        MessageText.Text = message ?? "";
        OkButton.Content = string.IsNullOrWhiteSpace(okText) ? "确定" : okText;

        if (noText is null) return;
        NoButton.Content = string.IsNullOrWhiteSpace(noText) ? "取消" : noText;
        NoButton.Visibility = Visibility.Visible;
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // 单按钮提示里「取消」按钮是隐藏的，这里兜底 Esc 关闭。
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
