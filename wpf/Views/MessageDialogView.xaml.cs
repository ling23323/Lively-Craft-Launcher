using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Controls;

namespace LivelyCraft.Views;

/// <summary>
/// 统一主题的消息 / 确认卡片（内置模态层的 UserControl 版本，内容与 <see cref="MessageDialog"/> 一致）：
/// 标题显示在模态卡片的卡片头，正文、可选的勾选项与「确定 / 取消」按钮在内容区。
/// 只负责展示与收集结果：点「确定」→ CloseModal(true / MessageDialogResult)，点「取消」/ Esc → CloseModal(false / null)。
/// </summary>
public partial class MessageDialogView : UserControl
{
    private readonly bool _withOption;

    private bool OptionChecked => OptionCheckBox.IsEnabled && OptionCheckBox.IsChecked == true;

    public MessageDialogView(string message, string okText, string? noText,
        string? optionText = null, bool optionDefault = false, bool optionEnabled = true, string? optionHint = null)
    {
        InitializeComponent();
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

        // 卡片没有默认按钮（IsDefault 只在 Window 里生效）：主动聚焦「确定」，让回车键能落到本视图。
        Loaded += (_, _) => OkButton.Focus();
    }

    /// <summary>点「确定」时返回给等待方的结果：带选项的确认返回 (Confirmed, OptionChecked) record，旧调用仍返回 bool。</summary>
    private object ConfirmResult() => _withOption ? new MessageDialogResult(true, OptionChecked) : true;

    private object CancelResult() => _withOption ? new MessageDialogResult(false, false) : false;

    private void Ok_Click(object sender, RoutedEventArgs e) => ModalHost.CloseWithResult(ConfirmResult());

    private void No_Click(object sender, RoutedEventArgs e) => ModalHost.CloseWithResult(CancelResult());

    /// <summary>回车 = 确定（与旧对话框的 IsDefault 行为一致）；Esc 由主窗口统一关闭并返回 null。</summary>
    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ModalHost.CloseWithResult(ConfirmResult());
    }
}
