using System.Windows;

namespace LivelyCraft.Views;

/// <summary>轻量文本输入对话框（重命名账户 / 输入路径等简单场景）。</summary>
public partial class TextPromptWindow : Window
{
    public TextPromptWindow(string title, string label, string initial)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        InputBox.Text = initial ?? "";
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    public string Value => InputBox.Text.Trim();

    /// <summary>弹出输入框；用户取消时返回 null。</summary>
    public static string? Prompt(Window? owner, string title, string label, string initial = "")
    {
        // 优先用主窗口的内置模态卡片；没有主窗口 / 已经开着别的模态时退回旧的独立窗口。
        // 模态卡片需要等待用户输入：用嵌套消息循环保持旧的同步签名，所有调用点无需改动。
        var host = InAppDialog.ResolveModalHost();
        if (host is not null
            && InAppDialog.TryShowBlocking(host, new TextPromptView(label, initial),
                string.IsNullOrWhiteSpace(title) ? "输入" : title, out var result))
        {
            // Esc / 关闭按钮 / 点遮罩 → null；点「确定」→ 去掉首尾空白的文本。
            return result as string;
        }

        var window = new TextPromptWindow(title, label, initial);
        if (owner is not null && owner.IsLoaded) window.Owner = owner;
        return window.ShowDialog() == true ? window.Value : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
