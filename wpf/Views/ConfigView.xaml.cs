using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class ConfigView : UserControl
{
    private readonly ConfigViewModel _vm;
    private bool _loaded;

    /// <summary>正在等待按键的输入框，用于恢复边框和高亮提示。</summary>
    private TextBox? _capturingBox;

    public ConfigView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new ConfigViewModel(store, sub);
        DataContext = _vm;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        _vm.Load();
    }

    /// <summary>Shell 复用页面时重新读取 options.txt（例如新版本 / 游戏内改过配置）。</summary>
    public void RefreshData() => _vm.Load();

    private void Save_Click(object sender, RoutedEventArgs e) => _vm.Save();

        private void Reload_Click(object sender, RoutedEventArgs e) => _vm.Load();

    private void Reset_Click(object sender, RoutedEventArgs e) => _vm.ResetDefaults();

    /// <summary>版本配置页「同步到全局默认」：把当前版本编辑的值写回游戏根目录的 options.txt。</summary>
    private void SyncToGlobal_Click(object sender, RoutedEventArgs e)
    {
        EndKeyCapture();
        _vm.SyncToGlobal();
    }

    private void ResetKeyBindings_Click(object sender, RoutedEventArgs e)
    {
        EndKeyCapture();
        _vm.ResetKeyBindingsToDefaults();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenFolder();

    /* ---------------- 按键绑定：按键捕获 ---------------- */

    /// <summary>
    /// 键盘焦点进入按键格就开始等待按键：用户不用先选中文字，按下什么键就绑定什么键。
    /// </summary>
    private void KeyBinding_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) BeginKeyCapture(box);
    }

    /// <summary>
    /// 第一次点击按键格进入捕获状态（这次点击本身不当作鼠标绑定）；
    /// 捕获状态下再点左 / 右 / 中键，就把鼠标按键写成绑定。
    /// </summary>
    private void KeyBinding_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not KeyBindingRow row) return;

        if (!ReferenceEquals(_capturingBox, box))
        {
            e.Handled = true;
            BeginKeyCapture(box);
            return;
        }

        var value = e.ChangedButton switch
        {
            MouseButton.Left => "key.mouse.left",
            MouseButton.Right => "key.mouse.right",
            MouseButton.Middle => "key.mouse.middle",
            MouseButton.XButton1 => "key.mouse.4",
            MouseButton.XButton2 => "key.mouse.5",
            _ => null,
        };
        if (value is null) return;
        e.Handled = true;
        ApplyKeyCapture(row, value);
    }

    /// <summary>
    /// 捕获键盘：Esc 取消；能映射成 Minecraft 按键名的按键直接写入并结束捕获；
    /// 映射不了的键（系统键 / 多媒体键等）交回系统处理，同时保留手动输入的后路。
    /// </summary>
    private void KeyBinding_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not KeyBindingRow row) return;
        if (!ReferenceEquals(_capturingBox, box))
        {
            // 键盘导航进来（例如 Tab）时先进入捕获状态
            BeginKeyCapture(box);
            if (!ReferenceEquals(_capturingBox, box)) return;
        }

        // Alt 组合键在 WPF 里是 Key.System，真正的按键在 SystemKey 里
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            e.Handled = true;
            EndKeyCapture("已取消，按键未修改。");
            return;
        }

        var value = KeyToMinecraftKey(key);
        if (value is null) return;

        e.Handled = true;
        ApplyKeyCapture(row, value);
    }

    /// <summary>焦点离开按键格时结束捕获，避免提示一直挂在页面上。</summary>
    private void KeyBinding_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box && ReferenceEquals(_capturingBox, box)) EndKeyCapture();
    }

    private void BeginKeyCapture(TextBox box)
    {
        if (box.DataContext is not KeyBindingRow row) return;
        if (ReferenceEquals(_capturingBox, box)) return;

        // 从别的按键格切过来时，先把上一格的强调色边框还原
        if (_capturingBox is { } previous) previous.ClearValue(Control.BorderBrushProperty);
        _capturingBox = box;
        KeyCaptureHint.Text = $"请按下要绑定的按键：{row.Label}（Esc 取消）";
        KeyCaptureHint.Visibility = Visibility.Visible;
        // 用主题强调色给当前按键格描边，提示「正在等按键」
        box.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        if (!box.IsKeyboardFocused) box.Focus();
        box.SelectAll();
    }

    private void ApplyKeyCapture(KeyBindingRow row, string value)
    {
        row.Value = value;
        // 提示里用友好按键名（row.DisplayValue），与输入框里显示的一致，而不是 key.keyboard.w 这种原始标识。
        EndKeyCapture($"已把「{row.Label}」绑定到 {row.DisplayValue}，记得点「保存修改」写入 options.txt。");
    }

    /// <summary>结束捕获；传了提示文案时把它显示在分区标题下方。</summary>
    private void EndKeyCapture(string? hint = null)
    {
        var box = _capturingBox;
        _capturingBox = null;
        if (box is not null) box.ClearValue(Control.BorderBrushProperty);

        if (string.IsNullOrEmpty(hint))
        {
            KeyCaptureHint.Text = "";
            KeyCaptureHint.Visibility = Visibility.Collapsed;
        }
        else
        {
            KeyCaptureHint.Text = hint;
            KeyCaptureHint.Visibility = Visibility.Visible;
        }
    }

    /// <summary>WPF 按键 → Minecraft options.txt 的按键名（key.keyboard.* / key.mouse.*）。</summary>
    private static string? KeyToMinecraftKey(Key key)
    {
        switch (key)
        {
            case Key.LeftCtrl: return "key.keyboard.left.control";
            case Key.RightCtrl: return "key.keyboard.right.control";
            case Key.LeftShift: return "key.keyboard.left.shift";
            case Key.RightShift: return "key.keyboard.right.shift";
            case Key.LeftAlt: return "key.keyboard.left.alt";
            case Key.RightAlt: return "key.keyboard.right.alt";
            case Key.LWin: return "key.keyboard.left.win";
            case Key.RWin: return "key.keyboard.right.win";
            case Key.Space: return "key.keyboard.space";
            case Key.Enter: return "key.keyboard.enter";
            case Key.Tab: return "key.keyboard.tab";
            case Key.Back: return "key.keyboard.backspace";
            case Key.Delete: return "key.keyboard.delete";
            case Key.Insert: return "key.keyboard.insert";
            case Key.Home: return "key.keyboard.home";
            case Key.End: return "key.keyboard.end";
            case Key.PageUp: return "key.keyboard.page.up";
            case Key.PageDown: return "key.keyboard.page.down";
            case Key.Up: return "key.keyboard.up";
            case Key.Down: return "key.keyboard.down";
            case Key.Left: return "key.keyboard.left";
            case Key.Right: return "key.keyboard.right";
            case Key.CapsLock: return "key.keyboard.caps.lock";
            case Key.NumLock: return "key.keyboard.num.lock";
            case Key.Scroll: return "key.keyboard.scroll.lock";
            case Key.PrintScreen: return "key.keyboard.print.screen";
            case Key.Pause: return "key.keyboard.pause";
            case Key.Apps: return "key.keyboard.menu";
            case Key.OemMinus: return "key.keyboard.minus";
            case Key.OemPlus: return "key.keyboard.equal";
            case Key.OemComma: return "key.keyboard.comma";
            case Key.OemPeriod: return "key.keyboard.period";
            case Key.OemSemicolon: return "key.keyboard.semicolon";
            case Key.OemQuotes: return "key.keyboard.apostrophe";
            case Key.OemQuestion: return "key.keyboard.slash";
            case Key.OemOpenBrackets: return "key.keyboard.left.bracket";
            case Key.OemCloseBrackets: return "key.keyboard.right.bracket";
            case Key.OemPipe: return "key.keyboard.backslash";
            case Key.OemTilde: return "key.keyboard.grave.accent";
            case Key.Add: return "key.keyboard.keypad.add";
            case Key.Subtract: return "key.keyboard.keypad.subtract";
            case Key.Multiply: return "key.keyboard.keypad.multiply";
            case Key.Divide: return "key.keyboard.keypad.divide";
            case Key.Decimal: return "key.keyboard.keypad.decimal";
        }

        var letter = (int)key - (int)Key.A;
        if (letter is >= 0 and <= 25) return "key.keyboard." + (char)('a' + letter);
        var digit = (int)key - (int)Key.D0;
        if (digit is >= 0 and <= 9) return "key.keyboard." + (char)('0' + digit);
        var numpad = (int)key - (int)Key.NumPad0;
        if (numpad is >= 0 and <= 9) return "key.keyboard.keypad." + (char)('0' + numpad);
        var function = (int)key - (int)Key.F1;
        if (function is >= 0 and <= 11) return "key.keyboard.f" + (function + 1);

        // 其余按键（媒体键 / 输入法组合键等）不猜名字，交回系统处理，用户仍可手动输入。
        return null;
    }
}
