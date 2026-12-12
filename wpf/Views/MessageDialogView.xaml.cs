using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Controls;

namespace LivelyCraft.Views;

/// <summary>
/// 统一主题的消息 / 确认卡片（内置模态层的 UserControl 版本，内容与 <see cref="MessageDialog"/> 一致）：
/// 标题显示在模态卡片的卡片头，正文与「确定 / 取消」按钮在内容区。
/// 只负责展示与收集结果：点「确定」→ CloseModal(true)，点「取消」/ Esc → CloseModal(false / null)。
/// </summary>
public partial class MessageDialogView : UserControl
{
    public MessageDialogView(string message, string okText, string? noText)
    {
        InitializeComponent();
        MessageText.Text = message ?? "";
        OkButton.Content = string.IsNullOrWhiteSpace(okText) ? "确定" : okText;

        if (noText is not null)
        {
            NoButton.Content = string.IsNullOrWhiteSpace(noText) ? "取消" : noText;
            NoButton.Visibility = Visibility.Visible;
        }

        // 卡片没有默认按钮（IsDefault 只在 Window 里生效）：主动聚焦「确定」，让回车键能落到本视图。
        Loaded += (_, _) => OkButton.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => ModalHost.CloseWithResult(true);

    private void No_Click(object sender, RoutedEventArgs e) => ModalHost.CloseWithResult(false);

    /// <summary>回车 = 确定（与旧对话框的 IsDefault 行为一致）；Esc 由主窗口统一关闭并返回 null。</summary>
    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ModalHost.CloseWithResult(true);
    }
}
