using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class AccountsView : UserControl
{
    private readonly Store _store;
    private readonly AccountsViewModel _vm;

    /// <summary>「切换账户」浮层上次关闭的时间：避免点按钮收起后同一次点击又立刻把它打开。</summary>
    private DateTime _switchPopupClosedAt;

    /// <summary>本次已播放过入场动画的分段：一次切换会通知两个分段属性，避免重复播放。</summary>
    private string _animatedSection = "accounts";

    public AccountsView(Store store, string sub)
    {
        InitializeComponent();
        _store = store;
        _vm = new AccountsViewModel(store, sub);
        DataContext = _vm;
        SwitchPopup.Closed += (_, _) => _switchPopupClosedAt = DateTime.UtcNow;
        // 页内「账户 / 皮肤」分段切换：切到另一段时给新显示的内容做入场动画。
        _vm.PropertyChanged += AccountsView_PropertyChanged;
        // Shell 会缓存页面版本：每次重新显示时刷新账户列表，
        // 避免在别的页面通过启动提示添加 / 删除账户后这里仍显示旧的（空）状态。
        // 只刷新账户，不重扫皮肤目录，保留用户当前选中的皮肤。
        Loaded += (_, _) => _vm.ReloadAccounts();
    }

    /// <summary>账户 / 皮肤分段切换后，对新显示分段的内容做入场动画（页面级动画只在换页时触发）。</summary>
    private void AccountsView_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AccountsViewModel.IsAccountsSection) or nameof(AccountsViewModel.IsSkinsSection))) return;
        // 页面未显示时不播放（Shell 缓存复用后由 MainWindow 的页面级动画负责）。
        if (!IsLoaded) return;
        var section = _vm.IsSkinsSection ? "skins" : "accounts";
        if (string.Equals(_animatedSection, section, StringComparison.Ordinal)) return;
        _animatedSection = section;
        PageTransitions.PlayEnterContent(_vm.IsSkinsSection ? SkinsScroll : AccountsScroll);
    }

    /* ---------------- 账户 ---------------- */


    private void DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AccountRow row }) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除账户", $"确定删除账户「{row.Account.Name}」吗？\n只会移除启动器里的账户记录与保存的令牌，不影响游戏文件。", "删除", "取消")) return;
        _vm.DeleteAccount(row);
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AccountRow row }) return;
        var name = TextPromptWindow.Prompt(Window.GetWindow(this), "重命名账户",
            "离线账户名：2–16 位字母、数字或下划线；修改后会重新生成离线 UUID。", row.Account.Name);
        if (name is not null) _vm.RenameAccount(row, name);
    }

    /// <summary>「＋ 添加账户」：在主窗口内置模态层里打开账户类型选择器，成功后统一由 ViewModel 写入配置。</summary>
    private void OpenSkinPage_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow main) return;
        InAppDialog.TryShowBlocking(main, new SkinQuickView(_store), "\u76AE\u80A4\u4E0E\u62AB\u98CE", out _);
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        var main = Window.GetWindow(this) as MainWindow;
        if (main is null)
        {
            // 没有主窗口（理论上不会发生）：退回旧的独立窗口选择器，保证按钮仍然可用。
            var fallback = new AddAccountWindow(_store);
            if (fallback.ShowDialog() != true || fallback.AddedAccount is not { } fallbackAccount) return;
            _vm.AddAccount(fallbackAccount);
            return;
        }

        var chooser = new AccountChooserView(_store);
        // 选择器只负责认证 / 收集账户；关闭模态卡片时把结果交给 ShowModalAsync 的等待方。
        chooser.Completed += account => main.CloseModal(account);
        var result = await main.ShowModalAsync(chooser, "添加账户");
        if (result is not Account account) return;
        // 选择器与 LoginView 只负责认证 / 收集账户，写配置与设为当前账户只在这里做一次。
        _vm.AddAccount(account);
    }

    /// <summary>
    /// 摘要卡「重新登录」：微软登录过期时直接打开微软登录页重新认证；
    /// 成功后沿用 <see cref="AccountsViewModel.AddAccount"/>（按账户身份替换旧记录与旧令牌）。
    /// </summary>
    private async void Relogin_Click(object sender, RoutedEventArgs e)
    {
        SwitchPopup.IsOpen = false;
        var main = Window.GetWindow(this) as MainWindow;
        if (main is null)
        {
            // 没有主窗口时退回通用添加流程（同样能重新登录）。
            AddAccount_Click(sender, e);
            return;
        }

        var login = new LoginView(_store, 0);
        login.Completed += account => main.CloseModal(account);
        var result = await main.ShowModalAsync(login, "重新登录");
        if (result is not Account account) return;
        _vm.AddAccount(account);
    }

    /// <summary>摘要卡「切换账户」：展开 / 收起账户切换浮层。</summary>
    private void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (SwitchPopup.IsOpen)
        {
            SwitchPopup.IsOpen = false;
            return;
        }
        // StaysOpen=False 时点按钮会先因「点在浮层外」把浮层关掉；同一次点击不要再立刻打开。
        if ((DateTime.UtcNow - _switchPopupClosedAt).TotalMilliseconds < 250) return;
        // 浮层比按钮组宽：右对齐到按钮组右边缘，避免在窗口右侧被裁掉。
        if (SwitchPopup.Child is FrameworkElement content)
        {
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SwitchPopup.HorizontalOffset = Math.Min(0, SummaryActionBar.ActualWidth - content.DesiredSize.Width);
        }
        SwitchPopup.IsOpen = true;
    }

    /// <summary>点浮层里的一行：设为当前账户并收起浮层。</summary>
    private void SwitchToAccount_Click(object sender, RoutedEventArgs e)
    {
        SwitchPopup.IsOpen = false;
        if (sender is FrameworkElement { DataContext: AccountRow row } && !row.IsActive) _vm.SetActive(row);
    }

    /// <summary>浮层底部的「＋ 添加账户」：先收起浮层，再走通用的添加流程。</summary>

    /// <summary>双击账户行也可以直接设为当前账户（行尾按钮上的双击不触发）。</summary>
    private void AccountList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (sender is ListBox { SelectedItem: AccountRow row } && !row.IsActive) _vm.SetActive(row);
    }

    private static bool IsInsideButton(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is Button) return true;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /* ---------------- 皮肤 ---------------- */


    /// <summary>切到皮肤分段时重新读一次皮肤目录（保留已选皮肤），避免别处新增的皮肤不显示。</summary>
    private void SkinsTab_Checked(object sender, RoutedEventArgs e) => _vm.ReloadSkins();


    private void OpenSkinFolder_Click(object sender, RoutedEventArgs e) => _vm.OpenSkinFolder();

    private void Rescan_Click(object sender, RoutedEventArgs e) => _vm.ReloadSkins();

    /// <summary>
    /// 「导入本地皮肤」：选择一张 PNG 后交给 ViewModel 校验（必须是 PNG，尺寸 64×64 或 64×32），
    /// 校验通过会复制到当前账户皮肤目录并写回账户，头像 / 皮肤预览 / 披风信息一起刷新。
    /// </summary>
    private void ImportSkin_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入本地皮肤",
            Filter = "皮肤图片 (*.png)|*.png",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        _vm.ImportLocalSkin(dialog.FileName);
    }

    /// <summary>「＋ 添加皮肤」：选择一个或多个 PNG 复制进本地皮肤目录，再重新扫描。</summary>
    private void AddSkin_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "添加皮肤",
            Filter = "皮肤图片 (*.png)|*.png",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            Directory.CreateDirectory(_vm.SkinsDirectory);
        }
        catch (Exception ex)
        {
            ShowSkinStatus("创建皮肤目录失败：" + ex.Message, warning: true);
            return;
        }

        var added = 0;
        var firstError = "";
        var library = Path.GetFullPath(_vm.SkinsDirectory).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var file in dialog.FileNames)
        {
            try
            {
                var source = Path.GetFullPath(file);
                var sourceDir = (Path.GetDirectoryName(source) ?? "").TrimEnd(Path.DirectorySeparatorChar);
                // 已经在皮肤库里的文件不重复复制（只刷新列表）。
                if (string.Equals(sourceDir, library, StringComparison.OrdinalIgnoreCase))
                {
                    added++;
                    continue;
                }

                var baseName = Paths.SafeFolderName(Path.GetFileNameWithoutExtension(source), "skin");
                var target = Path.Combine(_vm.SkinsDirectory, baseName + ".png");
                var index = 2;
                while (File.Exists(target))
                {
                    target = Path.Combine(_vm.SkinsDirectory, $"{baseName} ({index}).png");
                    index++;
                }
                File.Copy(source, target, overwrite: false);
                added++;
            }
            catch (Exception ex)
            {
                AppServices.Log($"添加皮肤失败：{Path.GetFileName(file)} - {ex.Message}");
                if (firstError.Length == 0) firstError = $"{Path.GetFileName(file)}：{ex.Message}";
            }
        }

        _vm.ReloadSkins();
        if (added > 0)
        {
            ShowSkinStatus($"已把 {added} 张皮肤加入本地皮肤库。");
        }
        else if (firstError.Length > 0)
        {
            ShowSkinStatus("添加皮肤失败：" + firstError, warning: true);
        }
    }

    private void ShowSkinStatus(string message, bool warning = false)
    {
        SkinImportStatus.Text = message;
        var brush = (warning ? TryFindResource("RedBrush") : TryFindResource("MutedBrush")) as Brush;
        if (brush is not null) SkinImportStatus.Foreground = brush;
        SkinImportStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }
}
