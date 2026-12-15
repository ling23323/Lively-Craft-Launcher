using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel _vm;

    /// <summary>挂载「关闭主窗口」「切页前拦截」钩子的宿主窗口（页面被 Shell 缓存复用时重新挂载）。</summary>
    private Window? _hostWindow;
    private bool _windowHooked;
    /// <summary>主窗口正在关闭：不再把「页面卸载」当成切页处理，避免重复询问。</summary>
    private bool _windowClosing;
    private ToolsView? _dataTools;

    public SettingsView(Store store, string sub)
    {
        InitializeComponent();
        _vm = new SettingsViewModel(store, sub);
        DataContext = _vm;

        // Loaded / Unloaded 始终订阅：是否生效由当前子页决定（只有「启动」页需要未保存拦截）。
        Loaded += SettingsView_Loaded;
        Unloaded += SettingsView_Unloaded;
    }

    /// <summary>当前设置子页 key（Shell 复用一个实例，切子页时调用 <see cref="SwitchSub"/>）。</summary>
    public string Sub => _vm.Sub;

    /// <summary>
    /// 切换到另一个设置子页：复用同一个 SettingsView，避免每个子页都新建一份包含 9 个分区的可视树。
    /// 离开「启动」页且还有未保存改动时，先询问保存。
    /// </summary>
    public void SwitchSub(string sub)
    {
        if (string.Equals(_vm.Sub, sub, StringComparison.Ordinal)) return;

        var leavingLaunch = _vm.IsLaunch;
        if (leavingLaunch && _vm.IsDirty)
        {
            PromptSaveStartupChanges(persistOnDiscard: false);
        }

        _vm.SwitchSub(sub);
        // 切换分区后回到顶部：否则会停在上一页的滚动位置，看起来像「页面没内容」。
        SectionScroll.ScrollToTop();
        // 折叠区默认收起，避免下次进入子页时直接停在展开状态。
        CollapseAdvancedSections();
        if (_vm.IsLaunch)
        {
            AttachLaunchHooks();
        }
        else if (leavingLaunch)
        {
            // 离开「启动」页：撤掉关闭 / 点击拦截，避免在别的子页继续弹保存询问。
            DetachWindowHooks();
        }

        // 分区切换动画：只对滚动内容做淡入 + 轻微下滑，不改变布局与绑定；页面未显示时不播放
        // （那种情况由 MainWindow 的页面级动画负责，避免两层动画叠加）。
        if (IsLoaded) PageTransitions.PlayEnterContent(SectionScroll);
    }

    /* ---------------- 「启动」页：保存按钮 / 未保存退出提示 ---------------- */

    private void SettingsView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_vm.IsLaunch) AttachLaunchHooks();
    }

    /// <summary>挂载「启动」页需要的窗口钩子（页面被缓存复用、或从别的子页切回时调用）。</summary>
    private void AttachLaunchHooks()
    {
        // 页面可能被 Shell 缓存复用：重新显示时把「已保存值」对齐到配置
        // （例如后台的 Java 下载窗口改过 Java 路径），没有未保存改动时才同步。
        _vm.SyncStartupSnapshotIfClean();

        var window = Window.GetWindow(this);
        if (window is null) return;
        _hostWindow = window;
        _windowClosing = false;
        if (_windowHooked) return;
        window.Closing += Window_Closing;
        window.PreviewMouseLeftButtonDown += Window_PreviewMouseLeftButtonDown;
        window.Closed += Window_Closed;
        _windowHooked = true;
    }

    private void SettingsView_Unloaded(object sender, RoutedEventArgs e)
    {
        DetachWindowHooks();
        if (!_vm.IsLaunch) return;

        // 键盘快捷键（Ctrl+1..8）/ 程序化跳转无法在切页前拦截：切页后再询问（提示会盖在新页面之上），
        // 避免未保存的改动被静默丢弃。延后到 Background 优先级，避免在可视树移除过程中打开模态卡片。
        if (_windowClosing || !_vm.IsDirty || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_windowClosing || !_vm.IsDirty || Dispatcher.HasShutdownStarted) return;
            PromptSaveStartupChanges(persistOnDiscard: false);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>点击导航栏（顶部栏目 / 设置子菜单）时，如果「启动」页有未保存改动，先询问再切页。</summary>
    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.IsDirty) return;
        if (FindNavigationTarget(e.OriginalSource as DependencyObject) is not { } target) return;
        // 点击当前所在的「启动」子菜单不会切页，不需要打扰。
        if (target.NoOp) return;

        PromptSaveStartupChanges(persistOnDiscard: false);
        // 在按钮的 Click 之前导航：按钮的 MouseDown / MouseUp 已经被这次询问打断，
        // 不再依赖原来的点击事件，避免询问结束后导航不生效。
        e.Handled = true;
        NavigateTo(target);
    }

    /// <summary>关闭主窗口：有未保存改动时询问是否保存。</summary>
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _windowClosing = true;
        try
        {
            if (!_vm.IsDirty) return;
            // 系统关机 / 强制退出时来不及询问：先把改动写入配置，避免丢失。
            if (Dispatcher.HasShutdownStarted)
            {
                _vm.SaveStartupSettings(notify: false);
                return;
            }
            PromptSaveStartupChanges(persistOnDiscard: true);
        }
        finally
        {
            DetachWindowHooks();
        }
    }

    private void Window_Closed(object? sender, EventArgs e) => DetachWindowHooks();

    /// <summary>
    /// 询问是否保存「启动」页的改动。选「保存」写入配置；选「不保存」放弃改动。
    /// <paramref name="persistOnDiscard"/> 为 true（关闭主窗口场景）时，会把还原后的值再写回文件，
    /// 因为 MainWindow.OnClosing 在此之前已经保存过一次配置（会把未保存的改动一起写进去）。
    /// </summary>
    private void PromptSaveStartupChanges(bool persistOnDiscard)
    {
        if (!_vm.IsDirty) return;
        var owner = _hostWindow is { IsLoaded: true } ? _hostWindow : Window.GetWindow(this);
        if (MessageDialog.Confirm(owner, "未保存的修改", "启动设置还有未保存的修改，是否保存？", "保存", "不保存"))
        {
            _vm.SaveStartupSettings();
        }
        else
        {
            _vm.DiscardStartupChanges(persistOnDiscard);
        }
    }

    private void DetachWindowHooks()
    {
        if (!_windowHooked || _hostWindow is null) return;
        _hostWindow.Closing -= Window_Closing;
        _hostWindow.PreviewMouseLeftButtonDown -= Window_PreviewMouseLeftButtonDown;
        _hostWindow.Closed -= Window_Closed;
        _windowHooked = false;
    }

    /// <summary>从点击位置向上找导航按钮（Tag 是 NavEntry / SubItem，DataContext 会被内容继承）。</summary>
    private static (NavEntry? Entry, SubItem? Sub, bool NoOp)? FindNavigationTarget(DependencyObject? source)
    {
        while (source is not null)
        {
            switch (source)
            {
                case FrameworkElement { Tag: NavEntry entry }:
                    // 点的就是「设置」栏目本身：当前已经在设置页，不会切页。
                    return (entry, null, string.Equals(entry.Key, "settings", StringComparison.Ordinal));
                case FrameworkElement { Tag: SubItem sub }:
                    return (null, sub, string.Equals(sub.Key, "launch", StringComparison.Ordinal));
            }
            source = ParentOf(source);
        }
        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject node) => node switch
    {
        Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(node),
        FrameworkContentElement content => content.Parent,
        _ => null,
    };

    /// <summary>按询问结果继续用户原本的切页操作（复刻 MainWindow 的 TopNav_Click / SubNav_Click 目标）。</summary>
    private void NavigateTo((NavEntry? Entry, SubItem? Sub, bool NoOp) target)
    {
        if (_hostWindow?.DataContext is not ShellViewModel shell) return;
        var entry = target.Entry ?? shell.Current;
        if (entry is null) return;
        shell.Navigate(entry, target.Sub);
    }

    /* ---------------- 设置卡片：进阶选项折叠 ---------------- */

    /// <summary>
    /// 卡片右上角的「展开 / 收起」按钮：Tag 是要切换的折叠面板 x:Name，
    /// 点击后切换面板可见性并同步按钮文案（展开 / 收起）。
    /// </summary>
    private void ToggleMoreSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string panelName } button) return;
        if (FindName(panelName) is not FrameworkElement panel) return;

        var expanded = panel.Visibility != Visibility.Visible;
        panel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        button.Content = expanded ? "收起" : "展开";
        button.ToolTip = expanded ? "收起进阶选项" : "展开进阶选项";
    }

    /// <summary>切换设置子页时收起全部「更多设置」折叠区，保证每个子页都从首屏常用项开始。</summary>
    private void CollapseAdvancedSections()
    {
        // 面板 x:Name ↔ 对应按钮 x:Name：只针对折叠区，不影响其它 x:Name。
        foreach (var (panelName, buttonName) in new[]
        {
            ("LaunchAdvancedPanel", "LaunchAdvancedToggle"),
            ("DownloadAdvancedPanel", "DownloadAdvancedToggle"),
            ("AppearanceAdvancedPanel", "AppearanceAdvancedToggle"),
            ("GameEntryAdvancedPanel", "GameEntryAdvancedToggle"),
        })
        {
            if (FindName(panelName) is FrameworkElement panel) panel.Visibility = Visibility.Collapsed;
            if (FindName(buttonName) is Button button)
            {
                button.Content = "展开";
                button.ToolTip = "展开进阶选项";
            }
        }
    }

    /* ---------------- 帮助页：搜索 / 快捷入口 / 链接 ---------------- */

    private void HelpLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HelpLinkItem link }) return;
        if (!string.IsNullOrWhiteSpace(link.Url))
        {
            OpenExternalUrl(link.Url);
            return;
        }
        switch (link.Action)
        {
            case "logs-folder": OpenLogsFolder(); break;
            case "view-logs": LogView.Show(); break;
            case "data-dir": _vm.OpenDataDir(); break;
            case "game-dir": _vm.OpenGameDir(); break;
        }
    }

    private void HelpQuick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string keyword }) _vm.SetHelpSearch(keyword);
    }

    private void ClearHelpSearch_Click(object sender, RoutedEventArgs e) => _vm.ClearHelpSearch();

    /* ---------------- 数据页内嵌日志分析 / 清理（原独立「工具」页已删除） ---------------- */

    private void OpenJoinPage_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main) main.NavigateTo("join");
    }

    private void OpenGameLogsSection_Click(object sender, RoutedEventArgs e) => ShowDataTools("analyze");

    private void OpenCleanupSection_Click(object sender, RoutedEventArgs e) => ShowDataTools("cleanup");

    /// <summary>
    /// 在数据页内展开日志分析 / 存储清理（ToolsView 的嵌入模式，隐藏原页头与左侧栏）。
    /// 兼容旧路由：settings/tools、settings/cleanup 现在都落到数据页。
    /// </summary>
    public void ShowDataTools(string? section)
    {
        var key = (section ?? "").Trim().ToLowerInvariant();
        var target = key is "cleanup" or "storage" or "存储与清理"
            ? "cleanup"
            : key is "share" or "logshare" or "日志分享"
                ? "share"
                : "analyze";

        // 清理缓存：和「添加账户」一样用主窗口模态卡片弹出，默认全选可清理项。
        if (target == "cleanup")
        {
            var main = MainWindow.Current ?? Window.GetWindow(this) as MainWindow;
            if (main is not null)
            {
                main.ShowModal(new ToolsView(AppServices.Store, "cleanup", embedded: true), "清理缓存");
                return;
            }
        }

        if (!string.Equals(_vm.Sub, "data", StringComparison.Ordinal)) SwitchSub("data");
        if (_dataTools is null)
        {
            _dataTools = new ToolsView(AppServices.Store, target, embedded: true);
            DataToolsHost.Content = _dataTools;
        }
        else
        {
            _dataTools.ApplySection(target);
        }
        DataToolsHost.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() => DataToolsHost.BringIntoView()));
    }

    private void RedetectJava_Click(object sender, RoutedEventArgs e) => _vm.ReloadJava(force: true);

    /// <summary>设置 → 启动 →「下载 Java」：Tag 是主版本号（8 / 17 / 21 / 25），进度显示在按钮下方的状态行。</summary>
    private async void DownloadJava_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out var major))
        {
            _vm.JavaDownloadStatus = "没有识别到要下载的 Java 版本，请点击 Java 8 / 17 / 21 / 25。";
            return;
        }
        await _vm.DownloadJavaAsync(major);
    }

    /// <summary>设置 → 启动 →「打开 Java 目录」：打开启动器下载的 Java 存放位置。</summary>
    private void OpenJavaDir_Click(object sender, RoutedEventArgs e) => _vm.OpenJavaDir();

    private void OpenAccounts_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main) main.NavigateTo("accounts");
    }

    private void ImportJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 Java 可执行文件",
            Filter = "Java 可执行文件 (java.exe)|java.exe|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true) _vm.ImportJavaPath(dialog.FileName);
    }

    private void BrowseBackground_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择背景图片",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true) _vm.SetBackgroundImage(dialog.FileName);
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs e) => _vm.ClearBackgroundImage();

    /// <summary>外观页的强调色色块：Tag 是强调色 key（pink / blue / green / purple / orange / red）。</summary>
    private void AccentSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) _vm.SetAccentByKey(key);
    }

    /// <summary>外观卡片里的「+ 自定义」：把当前主题 / 强调色 / 面板 / 背景存成自定义预设；同名时询问覆盖。</summary>
    private void AddCustomPreset_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var name = TextPromptWindow.Prompt(owner, "新建外观预设",
            "给当前外观起个名字（会保存主题、强调色、面板与背景设置）", _vm.SuggestCustomPresetName());
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name.Length > 12)
        {
            // 预设卡片宽度固定，名字太长会溢出卡片，这里直接提示而不是悄悄截断。
            MessageDialog.Show(owner, "新建外观预设", "名称太长：最多 12 个字符，才能在预设卡片上完整显示。");
            return;
        }

        var existing = _vm.FindCustomPresetByName(name);
        if (existing is not null
            && !MessageDialog.Confirm(owner, "覆盖自定义外观",
                $"已经有同名的自定义外观「{name}」，要用当前外观设置覆盖它吗？", "覆盖", "取消"))
        {
            return;
        }
        _vm.SaveCustomPreset(name);
    }

    /// <summary>点击自定义外观卡片：套用这套外观（卡片右上角的 ✕ 单独删除）。</summary>
    private void ApplyCustomPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppearancePresetTile tile }) _vm.ApplyCustomPreset(tile.Id);
    }

    /// <summary>自定义外观卡片右上角的 ✕：确认后删除这套预设（不会改动当前主题与背景）。</summary>
    private void DeleteCustomPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AppearancePresetTile tile }) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "删除自定义外观",
                $"确定删除自定义外观「{tile.Name}」吗？只会移除这套预设，不会改动当前主题与背景。", "删除", "取消"))
        {
            return;
        }
        _vm.DeleteCustomPreset(tile.Id);
    }

    /// <summary>下载设置里「测试代理」：真实发一次请求验证代理是否连通。</summary>
    private async void TestProxy_Click(object sender, RoutedEventArgs e) => await _vm.TestProxyAsync();

    /// <summary>关于页「检查更新」：读取更新清单、确认后下载更新包，下次启动自动替换。</summary>
    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        var url = AppServices.Store.Settings.UpdateManifestUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            MessageDialog.Show(Window.GetWindow(this), "检查更新",
                "还没有配置更新清单地址。请在上方输入 JSON 清单地址（version / url / sha256 / notes）后再检查。");
            return;
        }

        try
        {
            var info = await Services.UpdateService.CheckAsync(url);
            if (info is null) return;
            if (!Services.UpdateService.IsNewer(info.Version))
            {
                MessageDialog.Show(Window.GetWindow(this), "检查更新",
                    $"当前已是最新版本（{Services.UpdateService.CurrentVersion}）。");
                return;
            }
            var notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : $"\n\n更新说明：{info.Notes}";
            if (!MessageDialog.Confirm(Window.GetWindow(this), "发现新版本",
                    $"发现新版本 {info.Version}（当前 {Services.UpdateService.CurrentVersion}）。是否下载并在下次启动时安装？{notes}",
                    "下载", "取消")) return;

            var id = GlobalProgress.Begin("下载更新 " + info.Version);
            try
            {
                await Services.UpdateService.DownloadAsync(info,
                    new Progress<double>(p => GlobalProgress.Report(id, p, $"{p:0}%")), CancellationToken.None);
                GlobalProgress.End(id, "更新已下载");
            }
            catch
            {
                GlobalProgress.End(id, "更新下载失败");
                throw;
            }
            MessageDialog.Show(Window.GetWindow(this), "更新已下载",
                "新版本已下载完成，重启启动器后会自动替换并应用。");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "检查更新失败", ex.Message);
        }
    }

    /// <summary>帮助页 / 关于页的外链按钮：URL 放在 Button.Tag 上，统一用系统浏览器打开。</summary>
    private void OpenUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url } || string.IsNullOrWhiteSpace(url)) return;
        OpenExternalUrl(url);
    }

    /// <summary>用系统浏览器打开外链（帮助页链接与关于页链接共用）。</summary>
    private void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppServices.Log("打开帮助链接失败：" + ex.Message);
            MessageDialog.Show(Window.GetWindow(this), "打开链接失败", "无法打开浏览器，请手动访问：\n" + url);
        }
    }

    private void BrowseGameDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择游戏目录",
            Multiselect = false,
        };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _vm.GameDir = dialog.FolderName;
        }
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e) => _vm.OpenGameDir();

    private void OpenDataDir_Click(object sender, RoutedEventArgs e) => _vm.OpenDataDir();

    private void ExportData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出启动器数据",
            Filter = "Lively Craft 备份 (*.zip)|*.zip",
            FileName = $"LivelyCraft-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var path = DataBackupService.Export(dialog.FileName);
            MessageDialog.Show(Window.GetWindow(this), "导出完成",
                "数据已导出到：\n" + path + "\n\nauth.json 中的令牌由 Windows DPAPI 加密，仅同一 Windows 用户可用。");
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "导出失败", ex.Message);
        }
    }

    private void ImportData_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择启动器数据备份",
            Filter = "Lively Craft 备份 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;
        var error = DataBackupService.Validate(dialog.FileName);
        if (!string.IsNullOrEmpty(error))
        {
            MessageDialog.Show(Window.GetWindow(this), "无法导入", error);
            return;
        }
        if (!MessageDialog.Confirm(Window.GetWindow(this), "导入数据",
                "导入会覆盖当前启动器配置并立即重启。\n建议先点「导出数据…」备份当前配置。\n\n继续导入吗？",
                "导入并重启", "取消"))
        {
            return;
        }
        try
        {
            DataBackupService.StageImport(dialog.FileName);
            if (MainWindow.Current is { } host) host.AllowExit = true;
            if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true });
            }
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Window.GetWindow(this), "导入失败", ex.Message);
        }
    }

    private void ResetGameDir_Click(object sender, RoutedEventArgs e) => _vm.ResetGameDir();

    /// <summary>外观页「主页与动效」：问候语 / 模块开关 / 最近内容显示条数一次性恢复默认。</summary>
    private void ResetHomeLayout_Click(object sender, RoutedEventArgs e) => _vm.ResetHomeLayout();

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        // 日志查看器改为主窗口内的模态卡片，不再新开窗口。
        LogView.Show();
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e) => OpenLogsFolder();

    /// <summary>打开日志目录（帮助页 / 关于页共用）。</summary>
    private void OpenLogsFolder()
    {
        try
        {
            Paths.EnsureCreated();
            LivelyCraft.ViewModels.PageUi.OpenFolder(Paths.LogsDir);
        }
        catch
        {
            /* 打不开目录时忽略 */
        }
    }
}
