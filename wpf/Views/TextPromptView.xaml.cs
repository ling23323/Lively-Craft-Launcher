using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Controls;

namespace LivelyCraft.Views;

/// <summary>
/// 轻量文本输入卡片（内置模态层的 UserControl 版本，逻辑与 <see cref="TextPromptWindow"/> 一致）：
/// 标题显示在模态卡片的卡片头；用户点「确定」→ CloseModal(去掉首尾空白的文本)，取消 / Esc → CloseModal(null)。
/// </summary>
public partial class TextPromptView : UserControl
{
    public TextPromptView(string label, string? initial)
    {
        InitializeComponent();
        LabelText.Text = label ?? "";
        InputBox.Text = initial ?? "";
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    /// <summary>输入框内容（去掉首尾空白），与旧的 <see cref="TextPromptWindow.Value"/> 一致。</summary>
    public string Value => InputBox.Text.Trim();

    private void Ok_Click(object sender, RoutedEventArgs e) => ModalHost.CloseWithResult(Value);

    private void Cancel_Click(object sender, RoutedEventArgs e) => ModalHost.CloseWithResult(null);

    /// <summary>回车 = 确定；Esc 由主窗口统一关闭并返回 null。</summary>
    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ModalHost.CloseWithResult(Value);
    }
}
