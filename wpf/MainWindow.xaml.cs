using System.IO;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;
using LivelyCraft.Views;

namespace LivelyCraft;

/// <summary>命令面板中的一条跳转 / 操作。</summary>
public sealed class CommandPaletteItem
{
    public required string Label { get; init; }
    public string Hint { get; init; } = "";
    public required Action Invoke { get; init; }
}

public partial class MainWindow : Window
{
    /// <summary>窗口圆角半径：与 MainWindow.xaml 里 WindowChrome / WindowSurface 的 CornerRadius 保持一致。</summary>
    private const double WindowCornerRadius = 12.0;

    /// <summary>DWMWA_WINDOW_CORNER_PREFERENCE：Windows 11 的窗口圆角偏好。</summary>
    private const int DwmWindowCornerPreference = 33;

    /// <summary>DWMCP_ROUND：强制窗口使用圆角。</summary>
    private const int DwmWindowCornerRound = 2;

    private readonly ShellViewModel _vm;
    private readonly List<string> _logs = new();
    private readonly List<CommandPaletteItem> _paletteItems = new();
    private readonly ObservableCollection<CommandPaletteItem> _paletteResults = new();
    private bool _paletteOpen;
    private string _backdropPath = "";

    /// <summary>背景图压暗层（运行时创建，见 <see cref="EnsureBackdropDimLayer"/>）。</summary>
    private System.Windows.Shapes.Rectangle? _backdropDimLayer;

    /// <summary>当前主窗口：内置模态层（账户选择 / 登录 / 启动失败报告）的统一宿主。窗口关闭后清空。</summary>
    public static MainWindow? Current { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Current = this;
        // 以管理员身份运行时 Windows 会拦截普通权限进程（浏览器）发起的拖拽（UIPI）：
        // 启动时先写一条诊断日志，方便排查「拖拽完全没反应」的情况。
        if (IsRunningAsAdministrator())
        {
            AppServices.Log("拖拽诊断：当前以管理员身份运行，浏览器拖拽可能被 UIPI 阻止（可改用登录页的「选择 authlib 配置…」或「从剪贴板填入」）。");
        }
        // 内容层圆角裁剪：窗口尺寸变化时重新生成裁剪区域（最大化时取消裁剪）
        WindowSurface.SizeChanged += (_, _) => UpdateWindowSurfaceClip();
        // 窗口打开动画：等首帧布局完成（Loaded）后再开始，避免动画在窗口出现前就播完；
        // 初始状态（透明 + 0.985）写在 XAML 里，关闭界面动画时在 Loaded 里直接切到终态。
        Loaded += (_, _) => PlayWindowOpenAnimation();
                _vm = new ShellViewModel(AppServices.Store);
        // 静态事件（Launcher / AppServices）会强引用窗口：一律用具名处理器订阅，Closed 时逐个退订。
        AppServices.Launcher.Launched += OnLauncherLaunchedRefreshRunning;
        AppServices.Launcher.Exited += OnLauncherExitedRefreshRunning;
        UpdateRunningGamesButton();
        DataContext = _vm;
        InitializeCommandPalette();
        AppServices.Launcher.LogReceived += OnLauncherLogReceived;
        AppServices.Launcher.Exited += OnLauncherExitedForCrash;
        AppServices.Launcher.Launched += OnLauncherLaunchedApplyBehavior;
        AppServices.Launcher.Exited += OnLauncherExitedRefreshGameState;
        ApplyStatusBar();
        ApplyBackdrop();
        AppServices.SettingsChanged += OnAppSettingsChanged;
        // 全局进度（安装 / 修复 / 启动）→ 左下角任务卡片；静态事件不能持有窗口，关闭时解除订阅。
        GlobalProgress.Changed += OnGlobalProgressChanged;
        ApplyGlobalProgress(GlobalProgress.Current);
        Closed += (_, _) =>
        {
            // 窗口关闭时同步收掉模态层：等待模态结果的调用方（账户选择 / 启动提示）必须拿到结果，否则会一直挂起。
            ForceCloseModalOnWindowClosed();
            if (ReferenceEquals(Current, this)) Current = null;
            GlobalProgress.Changed -= OnGlobalProgressChanged;
            AppServices.SettingsChanged -= OnAppSettingsChanged;
            AppServices.Launcher.Launched -= OnLauncherLaunchedRefreshRunning;
            AppServices.Launcher.Exited -= OnLauncherExitedRefreshRunning;
            AppServices.Launcher.LogReceived -= OnLauncherLogReceived;
            AppServices.Launcher.Exited -= OnLauncherExitedForCrash;
            AppServices.Launcher.Launched -= OnLauncherLaunchedApplyBehavior;
            AppServices.Launcher.Exited -= OnLauncherExitedRefreshGameState;
            _toastTimer?.Stop();
        };
        // 页面切换动画（可在 设置 → 外观 关闭 / 调速）
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.CurrentView)) AnimateContent();
        };
        var startPage = Environment.GetEnvironmentVariable("LCL_START_PAGE");
        if (!string.IsNullOrWhiteSpace(startPage)) NavigateTo(startPage);
        // QA / 截图辅助：LCL_DROP_OVERLAY=import|login 在窗口显示后直接展示拖拽提示层
        // （拖拽状态无法用脚本模拟，这里留一个只影响显示、不影响数据的预览入口）。
        var dropOverlayDemo = Environment.GetEnvironmentVariable("LCL_DROP_OVERLAY");
        if (!string.IsNullOrWhiteSpace(dropOverlayDemo))
        {
            Loaded += (_, _) =>
            {
                if (string.Equals(dropOverlayDemo, "login", StringComparison.OrdinalIgnoreCase))
                {
                    ShowDropOverlay(Array.Empty<string>(), "https://littleskin.cn/api/yggdrasil");
                }
                else
                {
                    ShowDropOverlay(new[] { "ExampleMod.jar" }, null);
                }
            };
        }
        var startSub = Environment.GetEnvironmentVariable("LCL_START_SUB");
        if (!string.IsNullOrWhiteSpace(startSub))
        {
            // 工具页的分区（日志分析 / 分享 / 清理 / 截图 / 投影）也不在侧栏导航里：
            // LCL_START_PAGE=tools + LCL_START_SUB=analyze 直接进入对应分区。
            if (IsToolsPageKey(startPage))
            {
                OpenDataTools(startSub);
            }
            // 游戏相关页面不在侧栏导航里，需要用主页入口同一套方法打开（截图 / 冒烟脚本也走这里）
            else if (IsGamePageKey(startPage))
            {
                // 旧的 games/server 子页已移除：旧脚本传入时回退到存档页，避免空白页。
                _vm.OpenGamePage(NormalizeGameSubKey(startSub));
            }
            else if (IsToolsSubKey(startSub) && !IsGameSubKey(startSub))
            {
                // 只设置 LCL_START_SUB 时也能进工具页（screenshots 有歧义，保留给游戏截图页）。
                OpenDataTools(startSub);
            }
            else if (string.Equals(startSub, "account", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(startSub, "accounts", StringComparison.OrdinalIgnoreCase))
            {
                // 旧路由兼容：原「设置 → 账户」已并入帮助，旧链接改为打开顶部账户页。
                NavigateTo("accounts");
            }
            else if (string.Equals(startSub, "join", StringComparison.OrdinalIgnoreCase)
                     && string.Equals(startPage, "settings", StringComparison.OrdinalIgnoreCase))
            {
                // 原「设置 → 联机」已并入帮助卡片，旧链接改为打开顶部联机页。
                NavigateTo("join");
            }
            else
            {
                var entry = _vm.NavItems.FirstOrDefault(n => n.Subs.Any(sub => sub.Key == startSub));
                if (entry is not null) _vm.Navigate(entry, entry.Subs.FirstOrDefault(sub => sub.Key == startSub));
            }
        }
        // 调试/截图用：窗口显示后直接打开某个对话框
        var startDialog = Environment.GetEnvironmentVariable("LCL_START_DIALOG");
        if (string.Equals(startDialog, "resource", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：打开资源详情弹层（默认 Modrinth Sodium）
            Loaded += (_, _) => ResourceDetailView.Show(
                new ModrinthProject
                {
                    Id = Environment.GetEnvironmentVariable("LCL_DIALOG_PROJECT") ?? "sodium",
                    Slug = "sodium",
                    Title = "Sodium",
                    Source = "modrinth",
                    Description = "一个现代化的 Minecraft 渲染优化模组。",
                },
                "mod",
                AppServices.Store.ActiveInstance);
        }
        else if (string.Equals(startDialog, "message", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览统一主题对话框
            Loaded += (_, _) => MessageDialog.Show(this, "添加游戏目录",
                "游戏目录：D:\\minecraft\r\n发现 4 个版本，新增 4 个版本，已有 0 个。\r\n"
                + "检测到 profiles.json / launcher_profiles.json：仅作提示，启动器按 versions 目录识别版本，不会读取启动器的配置文件。");
        }
        else if (string.Equals(startDialog, "logs", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置日志查看器
            Loaded += (_, _) => ShowModal(new LogView(1), "日志查看器");
        }
        else if (string.Equals(startDialog, "agreement", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览首次启动协议卡片
            Loaded += (_, _) => ShowModal(new AgreementView(), "用户协议");
        }
        else if (string.Equals(startDialog, "addserver", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览「添加服务器」弹层（已移除版本选择）。
            Loaded += (_, _) => ShowModal(new AddServerView((name, address, instanceId) => ""), "添加服务器");
        }
        else if (string.Equals(startDialog, "account", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置模态层里的「添加账户」选择器
            Loaded += (_, _) => ShowModal(new AccountChooserView(AppServices.Store), "添加账户");
        }
        else if (string.Equals(startDialog, "login", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置模态层里的登录页（默认微软页签）
            var tab = Environment.GetEnvironmentVariable("LCL_LOGIN_TAB") ?? "";
            var thirdParty = tab.Equals("thirdparty", StringComparison.OrdinalIgnoreCase) || tab == "1";
            Loaded += (_, _) => ShowModal(new LoginView(AppServices.Store), thirdParty ? "第三方账户登录" : "微软正版登录");
        }
        else if (string.Equals(startDialog, "launch-error", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置模态层里的启动失败报告
            Loaded += (_, _) => LaunchErrorView.Show(AppServices.Crash.AnalyzeLaunchFailure(
                AppServices.Store.ActiveInstance,
                new LaunchResult { Ok = false, Error = "游戏进程提前退出（退出码 1），请查看日志末尾。" },
                AppServices.Launcher.RecentLogLines));
        }
        else if (string.Equals(startDialog, "backup", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：打开「备份与恢复」弹层（默认用当前版本；没有版本时给出提示）。
            // Store.ActiveInstance 已带回退到第一个版本的逻辑，这里只需要处理「一个版本都没有」的情况。
            Loaded += (_, _) =>
            {
                var instance = AppServices.Store.ActiveInstance;
                if (instance is null)
                {
                    MessageDialog.Show(this, "备份与恢复", "还没有可管理的版本，请先在版本页创建或导入一个版本。");
                    return;
                }
                ShowModal(new BackupManagerView(AppServices.Store, instance), "备份与恢复");
            };
        }
        else if (string.Equals(startDialog, "datapacks", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：打开当前版本第一个存档的「世界数据包」弹层。
            Loaded += (_, _) =>
            {
                var store = AppServices.Store;
                var instance = store.ActiveInstance;
                if (instance is null)
                {
                    MessageDialog.Show(this, "世界数据包", "还没有可管理的版本，请先在版本页创建或导入一个版本。");
                    return;
                }
                string? worldDir = null;
                try
                {
                    var savesDir = Path.Combine(PageUi.InstanceDir(store, instance), "saves");
                    if (Directory.Exists(savesDir))
                    {
                        worldDir = Directory.EnumerateDirectories(savesDir)
                            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                            .FirstOrDefault();
                    }
                }
                catch (Exception ex)
                {
                    AppServices.Log("打开世界数据包预览失败：" + ex.Message);
                }
                if (string.IsNullOrWhiteSpace(worldDir))
                {
                    MessageDialog.Show(this, "世界数据包", "当前版本还没有存档；请先进入游戏创建世界或导入存档。");
                    return;
                }
                ShowModal(new WorldDatapacksView(store, new GamesView.SaveItem
                {
                    Name = Path.GetFileName(worldDir),
                    Path = worldDir,
                    Instance = instance,
                }), "世界数据包");
            };
        }
        StateChanged += (_, _) =>
        {
            UpdateWindowChromeState();
            UpdateWindowSurfaceClip();
        };
        // 模态卡片最大高度跟随窗口尺寸：小窗口 / 最大化切换时卡片不会被裁掉（内容区自身可滚动）。
        SizeChanged += (_, _) => UpdateModalCardMaxHeight();
        // 「跟随系统」主题：窗口重新激活时检查系统主题是否变化
        Activated += (_, _) =>
        {
            if (!string.Equals(AppServices.Store.Settings.Theme, "system", StringComparison.OrdinalIgnoreCase)) return;
            var effective = ThemeService.ResolveEffective("system");
            if (!string.Equals(effective, ThemeService.Current, StringComparison.OrdinalIgnoreCase))
            {
                ThemeService.Apply("system", AppServices.Store.Settings.AccentColor);
            }
        };
        var work = SystemParameters.WorkArea;
        // 窗口默认按屏幕工作区留边（约 90%），避免小屏幕上被任务栏/边缘裁掉；
        // 记住的尺寸也限制在合理范围内，超大屏不会无限拉伸。
        var targetWidth = AppServices.Store.Settings.WindowWidth > 0 ? AppServices.Store.Settings.WindowWidth : 1200;
        var targetHeight = AppServices.Store.Settings.WindowHeight > 0 ? AppServices.Store.Settings.WindowHeight : 780;
        // 默认窗口收紧到 1200x780；记住的尺寸也限制在这个范围内，避免大屏保存后越开越大。
        var maxWidth = Math.Max(1000, Math.Min(work.Width - 40, 1240));
        var maxHeight = Math.Max(660, Math.Min(work.Height - 40, 800));
        Width = Math.Min(Math.Max(1000, targetWidth), maxWidth);
        Height = Math.Min(Math.Max(660, targetHeight), maxHeight);
        // 不再固定 MaxWidth/MaxHeight：否则在更大的副屏上无法最大化。最大化时系统会按当前屏幕工作区限制。

        // 配置损坏时提示用户：原文件已备份，不会被静默覆盖成默认配置。
        // 用 Background 优先级延后到首帧渲染之后，避免对话框先于主窗口出现。
        var loadWarning = AppServices.Store.LoadWarning;
        if (!string.IsNullOrWhiteSpace(loadWarning))
        {
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                MessageBox.Show(this, loadWarning, "启动器配置", MessageBoxButton.OK, MessageBoxImage.Warning)),
                System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    /* ---------------- 静态事件处理器（具名：便于 Closed 时退订，避免静态事件钉住窗口） ---------------- */

    private void OnLauncherLaunchedRefreshRunning(LaunchResult _)
        => Dispatcher.BeginInvoke(new Action(UpdateRunningGamesButton));

    private void OnLauncherExitedRefreshRunning(int? _)
        => Dispatcher.BeginInvoke(new Action(UpdateRunningGamesButton));

    /// <summary>保留最近 800 行游戏日志，供崩溃分析使用（事件可能来自后台线程）。</summary>
    private void OnLauncherLogReceived(string line, string _)
    {
        lock (_logs)
        {
            _logs.Add(line);
            if (_logs.Count > 800) _logs.RemoveAt(0);
        }
    }

    private void OnLauncherExitedForCrash(int? code)
    {
        // 启动后立即退出属于「启动失败」，已有专门的启动失败报告窗口，这里不再叠一个崩溃窗口。
        if (AppServices.Launcher.LastLaunchExitedEarly) return;
        if (AppServices.Launcher.LastExitWasUserStop) return;
        List<string> snapshot;
        lock (_logs) snapshot = _logs.ToList();
        if (!AppServices.Store.Settings.CrashAnalysis) return;
        if (!AppServices.Crash.ShouldMakeReport(snapshot, code)) return;
        Dispatcher.Invoke(() =>
        {
            var report = AppServices.Crash.Build(snapshot, code);
            var path = AppServices.Crash.SaveReport(report, snapshot);
            CrashView.Show(report, path);
        });
    }

    private void OnLauncherLaunchedApplyBehavior(LaunchResult result)
    {
        // 事件可能在后台线程触发（启动流程里有 ConfigureAwait(false)），必须切回 UI 线程，
        // 否则「启动后隐藏 / 启动后退出」会因为跨线程异常被静默吞掉。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // 「启动后隐藏」用最小化而不是 Hide()：项目没有托盘图标，Hide() 会让启动器从任务栏消失且无法找回。
            if (result.ShouldHideLauncher) WindowState = WindowState.Minimized;
            if (result.ShouldCloseLauncher) Close();
        }));
    }

    private void OnLauncherExitedRefreshGameState(int? _)
        => Dispatcher.BeginInvoke(new Action(OnGameExited));

    private void OnAppSettingsChanged()
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyStatusBar();
            ApplyBackdrop();
        }));

    private static bool IsGamePageKey(string? key) => key is "games" or "saves" or "servers" or "join" or "multi";

    /// <summary>「工具」页本身（不在侧栏导航里，页面内部有自己的左侧菜单）。</summary>
    private static bool IsToolsPageKey(string? key) => string.Equals(key, "tools", StringComparison.Ordinal);

    /// <summary>工具页的分区 key：日志分析 / 日志分享 / 存储与清理 / 截图 / 投影。</summary>
    private static bool IsToolsSubKey(string? key)
        => key is "tools" or "analyze" or "share" or "cleanup" or "screenshots" or "schematics";

    /// <summary>游戏页面的分区 key（"screenshots" 与工具页重名，外部导航保留给游戏截图页）。</summary>
    private static bool IsGameSubKey(string? key)
        => key is "saves" or "servers" or "join" or "multi" or "screenshots";

    /// <summary>
    /// 游戏子页 key 收敛：旧的 "server" 子页 key 回退到存档页
    /// （"servers" 仍是有效的服务器列表页），保证 LCL_START_PAGE=games&SUB=server 这类旧脚本不会打开空白页。
    /// </summary>
    private static string NormalizeGameSubKey(string? key)
    {
        var text = (key ?? "").Trim();
        return IsGameSubKey(text) ? text : "saves";
    }

    /// <summary>左下角「运行中」按钮是否处于显示状态：只在显示 / 隐藏切换时播动画，重复事件不重放。</summary>
    private bool _runningGamesVisible;

    /// <summary>显示 / 隐藏动画代际：淡出途中重新显示时让旧的收起回调失效。</summary>
    private int _runningGamesGeneration;

    private void UpdateRunningGamesButton()
    {
        if (RunningGamesButton is null) return;
        var count = AppServices.Launcher.RunningInstanceIds.Distinct().Count();
        // 先更新文字再切显示状态：淡入过程中显示的已经是新的数量。
        RunningGamesText.Text = $"▶ 运行中 {count} 个版本 · 点击查看";
        if (count > 0) ShowRunningGamesButton();
        else HideRunningGamesButton();
    }

    /// <summary>显示「运行中」按钮；开启界面动画时淡入 + 轻微上滑，否则直接显示。</summary>
    private void ShowRunningGamesButton()
    {
        if (_runningGamesVisible) return;
        _runningGamesVisible = true;
        RunningGamesButton.Visibility = Visibility.Visible;
        UpdateBottomLeftDivider();
        ShowBottomLeftCard();

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyRunningGamesState(shown: true);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        // 从当前值开始（淡出途中又出现运行中的版本）：直接跳到 0 会闪一下；旧动画由 BeginAnimation 覆盖。
        var generation = ++_runningGamesGeneration;
        var fade = new DoubleAnimation(RunningGamesButton.Opacity, 1, duration) { EasingFunction = ease };
        // 动画结束后清掉动画值，只留终态；期间又被隐藏 / 重新显示时（代际变化）交给新动画处理。
        fade.Completed += (_, _) =>
        {
            if (!_runningGamesVisible || generation != _runningGamesGeneration) return;
            ApplyRunningGamesState(shown: true);
        };
        RunningGamesButton.BeginAnimation(UIElement.OpacityProperty, fade);
        RunningGamesSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(RunningGamesSlide.Y, 0, duration) { EasingFunction = ease });
    }

    /// <summary>收起「运行中」按钮；重复调用安全，淡出结束后再真正 Collapsed。</summary>
    private void HideRunningGamesButton()
    {
        if (!_runningGamesVisible)
        {
            RunningGamesButton.Visibility = Visibility.Collapsed;
            UpdateBottomLeftDivider();
            if (!_globalProgressVisible) HideBottomLeftCard();
            return;
        }
        _runningGamesVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyRunningGamesState(shown: false);
            UpdateBottomLeftDivider();
            if (!_globalProgressVisible) HideBottomLeftCard();
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var generation = ++_runningGamesGeneration;
        var fade = new DoubleAnimation(RunningGamesButton.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // 淡出途中又出现运行中的版本：不要真的收起（那时动画已被重新接管）。
            if (_runningGamesVisible || generation != _runningGamesGeneration) return;
            ApplyRunningGamesState(shown: false);
            UpdateBottomLeftDivider();
            if (!_globalProgressVisible) HideBottomLeftCard();
        };
        RunningGamesButton.BeginAnimation(UIElement.OpacityProperty, fade);
        RunningGamesSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(RunningGamesSlide.Y, 8, duration) { EasingFunction = ease });
    }

    /// <summary>把「运行中」按钮直接切到显示 / 隐藏的最终状态：先清动画再赋值，避免被动画保持值盖住。</summary>
    private void ApplyRunningGamesState(bool shown)
    {
        RunningGamesButton.BeginAnimation(UIElement.OpacityProperty, null);
        RunningGamesSlide.BeginAnimation(TranslateTransform.YProperty, null);
        RunningGamesButton.Opacity = shown ? 1 : 0;
        RunningGamesSlide.Y = shown ? 0 : 8;
        RunningGamesButton.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RunningGames_Click(object sender, RoutedEventArgs e)
    {
        // 卡片本身点击会打开下载任务页，按钮点击必须阻止事件继续冒泡。
        e.Handled = true;
        if (MainWindow.Current is not { } host) return;
        InAppDialog.TryShowBlocking(host, new RunningGamesView(), "运行中的版本", out _);
    }

    private void DownloadTasksNav_Click(object sender, RoutedEventArgs e) => NavigateTo("download-tasks");

    private void GlobalProgressCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => NavigateTo("download-tasks");

    /// <summary>
    /// 旧「工具」页 / 日志 / 清理路由：原独立页已删除，统一落到 设置 → 数据 并展开内嵌的日志 / 清理内容。
    /// </summary>
    private void OpenDataTools(string? section)
    {
        _vm.OpenSettingsSection("data");
        if (_vm.CurrentView is SettingsView settings) settings.ShowDataTools(section);
    }

    public void NavigateTo(string key)
    {
        // 皮肤页不在侧栏导航里（合成页面）：LCL_START_PAGE=skin 与外部路由都走 OpenSkin。
        if (string.Equals(key, "back", StringComparison.OrdinalIgnoreCase))
        {
            _vm.ReturnFromInstanceSettings();
            return;
        }
        if (string.Equals(key, "instance-settings", StringComparison.Ordinal))
        {
            _vm.OpenInstanceSettings();
            return;
        }
        // 下载任务页不在侧栏导航里（合成页面），外部路由 LCL_START_PAGE=download-tasks 打开。
        if (string.Equals(key, "download-tasks", StringComparison.OrdinalIgnoreCase))
        {
            _vm.OpenDownloadTasks();
            return;
        }
        // 工具页：既支持 "tools"（默认日志分析），也支持直接给分区 key（analyze / share / cleanup / schematics）。
        // "screenshots" 保留给游戏截图页（版本设置里的「游戏截图」按钮依赖它）。
        if (IsToolsPageKey(key) || (IsToolsSubKey(key) && !IsGameSubKey(key)))
        {
            OpenDataTools(IsToolsPageKey(key) ? null : key);
            return;
        }
        // 旧的 "server" 路由重定向到存档页，外部脚本 / 旧快捷方式仍能打开有效页面。
        if (string.Equals(key.Trim(), "server", StringComparison.OrdinalIgnoreCase))
        {
            _vm.OpenGamePage("saves");
            return;
        }
        if (string.Equals(key, "games", StringComparison.Ordinal) || key is "saves" or "servers" or "join" or "multi" or "screenshots")
        {
            _vm.OpenGamePage(string.Equals(key, "games", StringComparison.Ordinal) ? "saves" : key);
            return;
        }
        var entry = _vm.NavItems.FirstOrDefault(n => n.Key == key);
        if (entry is not null)
        {
            _vm.Navigate(entry);
            return;
        }

        // 设置里隐藏了某个导航项后，程序化跳转（登录过期去账户页、更新失败去下载页等）不能静默失败：
        // 临时打开对应页面，导航栏再显示时仍然可用。
        if (key is "accounts" or "download" or "instances" or "settings" or "home")
        {
            _vm.Navigate(new NavEntry { Key = key, Label = key switch { "accounts" => "账户", "download" => "下载", "instances" => "版本", "settings" => "设置", _ => "主页" } });
        }
    }

    /// <summary>页面切换入场动画：淡入 + 轻微横向位移（X 12→0），设置里可关闭或调速。</summary>
    private void AnimateContent()
    {
        if (ContentHost is null) return;
        var settings = AppServices.Store.Settings;
        // 先无条件复位到可见状态，再按需做动画开始值；否则关闭动画后页面会停在 opacity 0 / 偏移位置。
        ContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ContentHost.Opacity = 1;
        if (ContentHost.RenderTransform is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.X = 0;
            translate.Y = 0;
        }

        if (!settings.AnimationsEnabled) return;

        var duration = PageAnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        ContentHost.Opacity = 0;
        ContentHost.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        if (ContentHost.RenderTransform is TranslateTransform slide)
        {
            slide.X = 12;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(12, 0, duration) { EasingFunction = ease });
        }
    }

    /// <summary>状态栏与窗口标题：版本号、Java 检测结果与自定义信息。</summary>
    private void ApplyStatusBar()
    {
        var settings = AppServices.Store.Settings;
        var custom = settings.CustomInfo?.Trim();
        Title = string.IsNullOrWhiteSpace(custom)
            ? "Lively Craft Launcher"
            : $"Lively Craft Launcher · {custom}";
        VersionStatus.Text = $"v{AppServices.Version}";
        _vm.RefreshActive();
        UpdateJavaStatus();
    }

    private bool _javaDetectStarted;

    /// <summary>Java 检测移到后台：首次检测会扫描目录 / 启动 java.exe，放在 UI 线程会拖慢首帧。</summary>
    private void UpdateJavaStatus()
    {
        if (_javaDetectStarted)
        {
            // 已有缓存时 Detect() 是纯内存读取，可以同步更新
            try
            {
                var cached = AppServices.Java.Detect();
                JavaStatus.Text = cached.Count == 0
                    ? "未检测到 Java"
                    : cached.Count == 1
                        ? $"Java {cached[0].Major} ({cached[0].Vendor})"
                        : $"Java {cached[0].Major} · 共检测到 {cached.Count} 个";
            }
            catch
            {
                JavaStatus.Text = "Java 检测失败";
            }
            return;
        }

        _javaDetectStarted = true;
        JavaStatus.Text = "检测 Java 中…";
        _ = Task.Run(() =>
        {
            try
            {
                var runtimes = AppServices.Java.Detect();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    JavaStatus.Text = runtimes.Count == 0
                        ? "未检测到 Java"
                        : runtimes.Count == 1
                            ? $"Java {runtimes[0].Major} ({runtimes[0].Vendor})"
                            : $"Java {runtimes[0].Major} · 共检测到 {runtimes.Count} 个";
                }));
            }
            catch
            {
                Dispatcher.BeginInvoke(new Action(() => JavaStatus.Text = "Java 检测失败"));
            }
        });
    }

    /* ---------------- 窗口圆角：Windows 11 走 DWM，旧系统 / 最大化时退回内容层裁剪 ---------------- */

    /// <summary>
    /// 无边框窗口的圆角：Windows 11 让 DWM 直接裁剪窗口（DWMWA_WINDOW_CORNER_PREFERENCE = 2），
    /// 系统不支持时忽略失败，退回 XAML 的 WindowChrome 圆角 + 内容层裁剪。
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDwmRoundedCorners();
    }

    /// <summary>请求 DWM 给窗口加圆角；旧版 Windows 上该属性无效，静默忽略即可。</summary>
    private void ApplyDwmRoundedCorners()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var preference = DwmWindowCornerRound;
            DwmSetWindowAttribute(hwnd, DwmWindowCornerPreference, ref preference, sizeof(int));
        }
        catch
        {
            // 没有 dwmapi.dll 或系统不支持该属性：保持 XAML 里的圆角与裁剪，不影响功能。
        }
    }

    /// <summary>
    /// 内容层按窗口尺寸做圆角裁剪（标题栏、页面内容、背景图、拖拽提示层一起被裁）；
    /// 最大化时铺满工作区，取消裁剪，避免四角露出底下的窗口底色。
    /// </summary>

    /// <summary>拖入 authlib-injector 配置/URL：打开第三方登录并预填服务器。</summary>
    private async Task BeginThirdPartyLoginAsync(string server)
    {
        // 拖拽可能发生在「启动后隐藏」把窗口藏起来 / 最小化的时候：先恢复窗口，否则模态卡片会开在看不见的窗口里。
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // 已有模态（例如启动失败报告）不用手动关闭：ShowModal 会先同步收起旧卡片并通知它的等待方，不会挂起。
        AppServices.Log("拖拽登录：打开第三方登录并预填认证服务器 " + server);
        var login = new LoginView(AppServices.Store, 1);
        login.SetThirdPartyServer(server);
        login.Completed += account => CloseModal(account);
        var result = await ShowModalAsync(login, "第三方账户登录");
        if (result is not Account account) return;
        var message = AccountsViewModel.AddAccountToStore(AppServices.Store, account);
        if (message.Length > 0)
        {
            MessageDialog.Show(this, "添加账户", message);
            return;
        }
        NavigateTo("accounts");
    }

    /// <summary>
    /// 从拖拽数据里取出 authlib-injector 认证服务器地址（文件 / 文本都支持）。
    /// 具体解析规则在 <see cref="AuthlibServerParser"/>，这里只负责取 IDataObject 的内容。
    /// </summary>
    private static string? ExtractThirdPartyServer(IDataObject data)
    {
        var files = data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] dropped
            ? dropped
            : Array.Empty<string>();
        // 浏览器拖拽可能同时给 title / uri-list / HTML；逐个候选尝试，不能只看第一个非空文本，
        // 否则链接标题（例如「LittleSkin」）会挡住真正的 URL。
        foreach (var text in GetDroppedTextCandidates(data))
        {
            if (AuthlibServerParser.Extract(files, text) is { } server) return server;
        }
        return files.Length > 0 ? AuthlibServerParser.Extract(files, null) : null;
    }

    /// <summary>
    /// 取拖拽数据里的全部文本候选。浏览器 / 网页里拖出的链接格式并不统一：
    /// text/uri-list、UniformResourceLocator、HTML（href / 裸链接）优先，再试 UnicodeText / Text / StringFormat；
    /// 以前只读第一个非空文本，链接标题会挡住真实地址，导致拖链接登录失效。
    /// </summary>
    private static IReadOnlyList<string> GetDroppedTextCandidates(IDataObject data)
    {
        var candidates = new List<string>();
        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) candidates.Add(value);
        }

        // text/uri-list：每行一个地址，# 开头是注释；取第一条有效地址。
        if (ReadDroppedText(data, DataFormats.GetDataFormat("text/uri-list").Name) is { } uriList)
        {
            var first = uriList.Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.Length > 0 && !line.StartsWith('#'));
            Add(first);
        }

        // 旧式拖拽源的 URL 格式（CFSTR_INETURL，IE / 部分浏览器会写）。
        Add(ReadDroppedText(data, DataFormats.GetDataFormat("UniformResourceLocator").Name));

        // 部分浏览器拖链接只提供 HTML：优先 href / src 属性，其次取 HTML 里第一个裸 http(s) 链接。
        if (ReadDroppedText(data, DataFormats.Html) is { } html)
        {
            Add(ExtractUrlFromHtml(html));
            Add(html);
        }

        foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Text, DataFormats.StringFormat })
        {
            Add(ReadDroppedText(data, format));
        }
        return candidates;
    }

    private static string GetDroppedText(IDataObject data)
        => string.Join("\n", GetDroppedTextCandidates(data));

    /// <summary>按指定格式读取拖拽文本；格式不存在、内容不是文本或读取异常时返回 null。</summary>
    private static string? ReadDroppedText(IDataObject data, string format)
    {
        try
        {
            if (!data.GetDataPresent(format)) return null;
            return ReadDroppedObject(data.GetData(format));
        }
        catch
        {
            // 某些拖拽源（浏览器 / 剪贴板）读取不支持的格式时会抛 COMException：按「没有该格式」处理。
            return null;
        }
    }

    /// <summary>把拖拽数据对象转成文本：字符串直接返回，流 / 字节数组按 UTF-8 解码。</summary>
    private static string? ReadDroppedObject(object? raw)
    {
        switch (raw)
        {
            case string text:
                return text;
            case MemoryStream stream:
            {
                try
                {
                    if (stream.CanSeek) stream.Position = 0;
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                    return reader.ReadToEnd();
                }
                catch
                {
                    return null;
                }
            }
            case byte[] bytes:
                return Encoding.UTF8.GetString(bytes).Trim('\0', '\uFEFF');
            default:
                return null;
        }
    }

    /// <summary>从 HTML 片段里提取第一个 http(s) 链接：优先 href / src 属性，其次裸链接。</summary>
    private static string? ExtractUrlFromHtml(string html)
    {
        foreach (Match match in Regex.Matches(html, "(?:href|src)\\s*=\\s*[\"'](?<url>[^\"']+)[\"']", RegexOptions.IgnoreCase))
        {
            if (TryAbsoluteHttpUrl(match.Groups["url"].Value) is { } href) return href;
        }
        foreach (Match match in Regex.Matches(html, "https?://[^\\s\"'<>]+", RegexOptions.IgnoreCase))
        {
            if (TryAbsoluteHttpUrl(match.Value) is { } url) return url;
        }
        return null;
    }

    /// <summary>只接受带主机名的 http / https 绝对地址；相对路径、mailto 等一律返回 null。</summary>
    private static string? TryAbsoluteHttpUrl(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return null;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && !string.IsNullOrWhiteSpace(uri.Host)
            ? text
            : null;
    }

    private void UpdateWindowSurfaceClip()
    {
        if (WindowSurface is null) return;
        var width = WindowSurface.ActualWidth;
        var height = WindowSurface.ActualHeight;
        if (WindowState != WindowState.Normal || width <= 0 || height <= 0)
        {
            WindowSurface.ClearValue(UIElement.ClipProperty);
            return;
        }
        var clip = new RectangleGeometry(new Rect(0, 0, width, height), WindowCornerRadius, WindowCornerRadius);
        clip.Freeze();
        WindowSurface.Clip = clip;
    }

    /// <summary>最大化 / 还原时同步窗口圆角与标题栏按钮图标。</summary>
    private void UpdateWindowChromeState()
    {
        var maximized = WindowState == WindowState.Maximized;
        if (WindowSurface is not null)
        {
            WindowSurface.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(WindowCornerRadius);
        }
        if (MaximizeButton is not null)
        {
            MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
            MaximizeButton.ToolTip = maximized ? "还原（双击标题栏）" : "最大化（双击标题栏）";
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);

    /* ---------------- 窗口打开动画：内容层淡入 + 从 0.985 轻微放大 ---------------- */

    /// <summary>内容层收起时的缩放：与 MainWindow.xaml 里 WindowSurfaceScale 的初值保持一致。</summary>
    private const double WindowSurfaceHiddenScale = 0.985;

    /// <summary>窗口打开动画只该播一次（Loaded 重复触发时不重放）。</summary>
    private bool _windowOpenAnimationPlayed;

    /// <summary>
    /// 主窗口首帧显示时播放打开动画：内容层从「透明 + 0.985」过渡到「不透明 + 1」。
    /// 不直接动 Window.Opacity：那需要 AllowsTransparency=True（会破坏 WindowChrome 的圆角 / 缩放边框），
    /// 这里改为内容层动画；窗口底色与内容层同色，视觉上就是窗口淡入。
    /// </summary>
    private void PlayWindowOpenAnimation()
    {
        if (_windowOpenAnimationPlayed) return;
        _windowOpenAnimationPlayed = true;

        // 关闭界面动画：直接设终态，避免内容层停在透明 / 缩放状态。
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyWindowOpenState();
            return;
        }

        var duration = WindowOpenDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        // 先清掉可能存在的旧动画，再用显式起止值覆盖；结束后统一清理动画值，只留终态。
        WindowSurface.BeginAnimation(UIElement.OpacityProperty, null);
        WindowSurfaceScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WindowSurfaceScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        var fade = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
        fade.Completed += (_, _) => ApplyWindowOpenState();
        WindowSurface.BeginAnimation(UIElement.OpacityProperty, fade);
        WindowSurfaceScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(WindowSurfaceHiddenScale, 1, duration) { EasingFunction = ease });
        WindowSurfaceScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(WindowSurfaceHiddenScale, 1, duration) { EasingFunction = ease });
    }

    /// <summary>把内容层直接切到打开后的终态：先清动画再赋值，避免被动画的保持值盖住。</summary>
    private void ApplyWindowOpenState()
    {
        WindowSurface.BeginAnimation(UIElement.OpacityProperty, null);
        WindowSurfaceScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WindowSurfaceScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        WindowSurface.Opacity = 1;
        WindowSurfaceScale.ScaleX = 1;
        WindowSurfaceScale.ScaleY = 1;
    }

    /* ---------------- 自定义背景：跟随主题 / 纯色 / 自定义图片 ---------------- */

    /// <summary>
    /// 应用设置里的自定义背景：
    /// theme = 跟随主题（旧配置带背景图时仍然显示图片，保持兼容）、color = 纯色、image = 自定义图片。
    /// 路径 / 颜色非法时一律退回主题背景，不弹错、不崩溃。
    /// </summary>
    private void ApplyBackdrop()
    {
        var settings = AppServices.Store.Settings;
        var mode = string.IsNullOrWhiteSpace(settings.BackgroundMode)
            ? "theme"
            : settings.BackgroundMode.Trim().ToLowerInvariant();
        var path = settings.BackgroundImagePath?.Trim() ?? "";

        // 未知取值按「跟随主题」处理；旧配置（theme + 图片路径）继续显示图片。
        var wantImage = mode switch
        {
            "image" => true,
            "color" => false,
            _ => path.Length > 0,
        };

        if (wantImage && TryLoadBackdropImage(path))
        {
            // 图片是半透明叠在主题底色上的，蒙层保证文字对比度
            RestoreThemeBackground();
            BackdropImage.Visibility = Visibility.Visible;
            BackdropVeil.Visibility = Visibility.Visible;
            // 模糊 / 压暗 / 蒙层浓淡来自 设置 → 外观 → 面板与背景效果
            ApplyBackdropEffects(true);
            return;
        }

        HideBackdropImage();

        if (mode == "color" && TryParseBackgroundColor(settings.BackgroundColor, out var color))
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            ApplyWindowBackground(brush);
            return;
        }

        // 跟随主题 / 颜色非法 / 图片路径失效：回到主题背景
        RestoreThemeBackground();
    }

    /// <summary>读取并冻结背景图；同一路径不重复解码（设置页每次保存都会触发一次刷新）。</summary>
    private bool TryLoadBackdropImage(string path)
    {
        if (path.Length == 0) return false;
        if (string.Equals(path, _backdropPath, StringComparison.OrdinalIgnoreCase) && BackdropImage.Source is not null)
        {
            return true;
        }
        if (!File.Exists(path)) return false;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            _backdropPath = path;
            BackdropImage.Source = image;
            return true;
        }
        catch
        {
            // 文件损坏 / 格式不支持：当作没有背景图
            _backdropPath = "";
            BackdropImage.Source = null;
            return false;
        }
    }

    private void HideBackdropImage()
    {
        _backdropPath = "";
        BackdropImage.Source = null;
        BackdropImage.Effect = null;
        if (_backdropDimLayer is not null) _backdropDimLayer.Visibility = Visibility.Collapsed;
        BackdropImage.Visibility = Visibility.Collapsed;
        BackdropVeil.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 背景效果：模糊作用于背景图（BlurEffect），压暗用一层黑色蒙层；
    /// 面板不透明度映射成背景蒙层的浓度——玻璃面板越不透明，透过面板看到的背景越少。
    /// </summary>
    private void ApplyBackdropEffects(bool hasImage)
    {
        var settings = AppServices.Store.Settings;
        BackdropVeil.Opacity = ThemeService.BackdropVeilOpacity(settings.PanelOpacity);
        if (!hasImage)
        {
            BackdropImage.Effect = null;
            if (_backdropDimLayer is not null) _backdropDimLayer.Visibility = Visibility.Collapsed;
            return;
        }

        var blur = ThemeService.NormalizeBackgroundBlur(settings.BackgroundBlur);
        if (blur > 0.05)
        {
            // 只有半径变化时才重建效果：拖动面板不透明度等设置时不会反复重绘背景图。
            if (BackdropImage.Effect is not System.Windows.Media.Effects.BlurEffect currentBlur
                || Math.Abs(currentBlur.Radius - blur) > 0.01)
            {
                BackdropImage.Effect = new System.Windows.Media.Effects.BlurEffect
                {
                    Radius = blur,
                    // 拖动滑块时实时重建效果：用 Performance 渲染，避免大图上 Quality 模式卡顿。
                    RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
                };
            }
        }
        else
        {
            BackdropImage.Effect = null;
        }

        var dim = ThemeService.NormalizeBackgroundDim(settings.BackgroundDim);
        var layer = EnsureBackdropDimLayer();
        if (layer is null) return;
        layer.Opacity = dim;
        layer.Visibility = dim > 0.001 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 创建压暗层并插到背景图 / 蒙层之后（标题栏之前）。背景图层的 XAML 里只有图片与蒙层，
    /// 而蒙层还要承担主题对比度，所以「背景变暗」用运行时追加的一层黑色矩形实现。
    /// </summary>
    private System.Windows.Shapes.Rectangle? EnsureBackdropDimLayer()
    {
        if (_backdropDimLayer is not null) return _backdropDimLayer;
        if (BackdropImage.Parent is not Grid host) return null;

        var brush = new SolidColorBrush(Color.FromRgb(0, 0, 0));
        brush.Freeze();
        var layer = new System.Windows.Shapes.Rectangle
        {
            Fill = brush,
            Opacity = 0,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRowSpan(layer, 4);
        var index = host.Children.IndexOf(BackdropVeil);
        host.Children.Insert(index < 0 ? host.Children.Count : index + 1, layer);
        _backdropDimLayer = layer;
        return layer;
    }

    /// <summary>窗口底色与内容层底色一起换成纯色，圆角 / 裁剪边缘不会露出主题色。</summary>
    private void ApplyWindowBackground(Brush brush)
    {
        WindowSurface.Background = brush;
        Background = brush;
    }

    /// <summary>恢复主题背景：用动态资源引用，切换浅色 / 深色主题时自动跟随。</summary>
    private void RestoreThemeBackground()
    {
        WindowSurface.SetResourceReference(Border.BackgroundProperty, "WindowBgBrush");
        SetResourceReference(Control.BackgroundProperty, "WindowBgBrush");
    }

    /// <summary>校验并解析 #RRGGBB / #AARRGGBB 颜色；非法输入返回 false，由调用方回退主题背景。</summary>
    private static bool TryParseBackgroundColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var value = text.Trim();
        if (!value.StartsWith('#')) value = "#" + value;
        try
        {
            if (ColorConverter.ConvertFromString(value) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch
        {
            // 用户手动输入的颜色可能是错的：忽略，回退主题背景
        }
        return false;
    }

    /// <summary>游戏进程退出：如果启动器在「启动后隐藏」模式下被隐藏，恢复显示并刷新状态栏。</summary>
    private void OnGameExited()
    {

        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }
        ApplyStatusBar();
    }

    private void TopNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: NavEntry entry })
        {
            // ShellViewModel.Navigate 对同一页面会直接返回；这里只更新选中态
            _vm.Navigate(entry);
            _vm.RefreshActive();
        }
    }

    private void SubNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SubItem sub } && _vm.Current is { } entry)
        {
            _vm.Navigate(entry, sub);
        }
    }

    private void SidebarAccount_Click(object sender, RoutedEventArgs e) => _vm.OpenAccounts();

    /// <summary>账户被页面内弹窗新增 / 切换后，刷新侧栏账户卡（名称、类型、头像）。</summary>
    public void RefreshShellAccount() => _vm.RefreshActive();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        // 最大化时标题栏拖动交给系统处理会丢失还原逻辑：保持不拖动，双击或按钮还原。
        if (WindowState == WindowState.Maximized) return;
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                /* ignore */
            }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();


    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        var settings = AppServices.Store.Settings;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowWidth = (int)Width;
            settings.WindowHeight = (int)Height;
        }
        AppServices.Store.Save();
        if (settings.CloseToTray && !AllowExit)
        {
            e.Cancel = true;
            Hide();
            TrayService.Show(this);
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>托盘菜单「退出」时设为 true，允许真正关闭窗口。</summary>
    public bool AllowExit { get; set; }

    protected override void OnClosed(EventArgs e)
    {
        TrayService.DisposeIcon();
        base.OnClosed(e);
    }
}
