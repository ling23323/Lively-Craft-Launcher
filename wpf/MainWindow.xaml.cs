using System.IO;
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
        AppServices.Launcher.LogReceived += OnLauncherLogReceived;
        AppServices.Launcher.Exited += OnLauncherExitedForCrash;
        AppServices.Launcher.Launched += OnLauncherLaunchedApplyBehavior;
        AppServices.Launcher.Exited += OnLauncherExitedRefreshGameState;
        AppServices.Launcher.Launched += OnLauncherLaunchedUpdateLaunchIndicator;
        AppServices.Launcher.Exited += OnLauncherExitedUpdateLaunchIndicator;
        ApplyStatusBar();
        ApplyBackdrop();
        AppServices.SettingsChanged += OnAppSettingsChanged;
        // 全局进度（安装 / 修复 / 启动）→ 左下角任务卡片；静态事件不能持有窗口，关闭时解除订阅。
        GlobalProgress.Changed += OnGlobalProgressChanged;
        ApplyGlobalProgress(GlobalProgress.Current);
        UpdateLaunchIndicator();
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
            AppServices.Launcher.Launched -= OnLauncherLaunchedUpdateLaunchIndicator;
            AppServices.Launcher.Exited -= OnLauncherExitedUpdateLaunchIndicator;
            StopLaunchSpinnerAnimation();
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
            // 工具页的分区（日志分析 / 分享 / 清理 / 截图 / 投影）也不在顶部导航里：
            // LCL_START_PAGE=tools + LCL_START_SUB=analyze 直接进入对应分区。
            if (IsToolsPageKey(startPage))
            {
                _vm.OpenTools(startSub);
            }
            // 游戏相关页面不在顶部导航里，需要用主页入口同一套方法打开（截图 / 冒烟脚本也走这里）
            else if (IsGamePageKey(startPage))
            {
                // 旧的 games/server 子页已移除：旧脚本传入时回退到存档页，避免空白页。
                _vm.OpenGamePage(NormalizeGameSubKey(startSub));
            }
            else if (IsToolsSubKey(startSub) && !IsGameSubKey(startSub))
            {
                // 只设置 LCL_START_SUB 时也能进工具页（screenshots 有歧义，保留给游戏截图页）。
                _vm.OpenTools(startSub);
            }
            else
            {
                var entry = _vm.NavItems.FirstOrDefault(n => n.Subs.Any(sub => sub.Key == startSub));
                if (entry is not null) _vm.Navigate(entry, entry.Subs.FirstOrDefault(sub => sub.Key == startSub));
            }
        }
        // 调试/截图用：窗口显示后直接打开某个对话框（logs / games）
        var startDialog = Environment.GetEnvironmentVariable("LCL_START_DIALOG");
        if (string.Equals(startDialog, "logs", StringComparison.OrdinalIgnoreCase))
        {
            Loaded += (_, _) => new LogWindow { Owner = this }.Show();
        }
        else if (string.Equals(startDialog, "games", StringComparison.OrdinalIgnoreCase))
        {
            Loaded += (_, _) => new GamesWindow(AppServices.Store, Environment.GetEnvironmentVariable("LCL_START_SUB") ?? "saves")
            {
                Owner = this,
            }.Show();
        }
        else if (string.Equals(startDialog, "resource", StringComparison.OrdinalIgnoreCase))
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
        else if (string.Equals(startDialog, "account", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置模态层里的「添加账户」选择器
            Loaded += (_, _) => ShowModal(new AccountChooserView(AppServices.Store), "添加账户");
        }
        else if (string.Equals(startDialog, "login", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置模态层里的登录页（默认微软页签）
            Loaded += (_, _) => ShowModal(new LoginView(AppServices.Store), "微软正版登录");
        }
        else if (string.Equals(startDialog, "launch-error", StringComparison.OrdinalIgnoreCase))
        {
            // 开发/截图辅助：预览内置模态层里的启动失败报告
            Loaded += (_, _) => LaunchErrorView.Show(AppServices.Crash.AnalyzeLaunchFailure(
                AppServices.Store.ActiveInstance,
                new LaunchResult { Ok = false, Error = "游戏进程提前退出（退出码 1），请查看日志末尾。" },
                AppServices.Launcher.RecentLogLines));
        }
        StateChanged += (_, _) =>
        {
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

    /// <summary>启动成功：进程确认没有秒退后，左下角圆圈变成「停止游戏」电源按钮。</summary>
    private void OnLauncherLaunchedUpdateLaunchIndicator(LaunchResult _)
        => Dispatcher.BeginInvoke(new Action(UpdateLaunchIndicator));

    /// <summary>游戏进程退出：收起左下角电源按钮（事件可能在后台线程触发）。</summary>
    private void OnLauncherExitedUpdateLaunchIndicator(int? _)
        => Dispatcher.BeginInvoke(new Action(UpdateLaunchIndicator));

    private void OnAppSettingsChanged()
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyStatusBar();
            ApplyBackdrop();
            // 设置里关掉「界面动画」后，正在旋转的启动虚线环要立即停下来。
            UpdateLaunchIndicator();
        }));

    private static bool IsGamePageKey(string? key) => key is "games" or "saves" or "servers" or "join" or "multi";

    /// <summary>「工具」页本身（不在顶部导航里，页面内部有自己的左侧菜单）。</summary>
    private static bool IsToolsPageKey(string? key) => string.Equals(key, "tools", StringComparison.Ordinal);

    /// <summary>工具页的分区 key：日志分析 / 日志分享 / 存储与清理 / 截图 / 投影。</summary>
    private static bool IsToolsSubKey(string? key)
        => key is "analyze" or "share" or "cleanup" or "screenshots" or "schematics";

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
            return;
        }
        _runningGamesVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyRunningGamesState(shown: false);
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
        if (MainWindow.Current is not { } host) return;
        InAppDialog.TryShowBlocking(host, new RunningGamesView(), "运行中的版本", out _);
    }

        private void DownloadTasksNav_Click(object sender, RoutedEventArgs e) => NavigateTo("download-tasks");

        private void GlobalProgressCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => NavigateTo("download-tasks");

        public void NavigateTo(string key)
    {
        // 皮肤页不在顶部导航里（合成页面）：LCL_START_PAGE=skin 与外部路由都走 OpenSkin。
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
        // 下载任务页不在顶部导航里（合成页面），外部路由 LCL_START_PAGE=download-tasks 打开。
        if (string.Equals(key, "download-tasks", StringComparison.OrdinalIgnoreCase))
        {
            _vm.OpenDownloadTasks();
            return;
        }
        // 工具页：既支持 "tools"（默认日志分析），也支持直接给分区 key（analyze / share / cleanup / schematics）。
        // "screenshots" 保留给游戏截图页（版本设置里的「游戏截图」按钮依赖它）。
        if (IsToolsPageKey(key) || (IsToolsSubKey(key) && !IsGameSubKey(key)))
        {
            _vm.OpenTools(IsToolsPageKey(key) ? null : key);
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
        return AuthlibServerParser.Extract(files, GetDroppedText(data));
    }

    /// <summary>
    /// 取拖拽数据里的纯文本。浏览器 / 网页里拖出的链接格式并不统一：
    /// 依次尝试 UnicodeText、Text、StringFormat、text/uri-list、HTML（href / 裸链接）与 UniformResourceLocator；
    /// 以前只读 <see cref="DataFormats.Text"/> 导致「拖链接登录」完全识别不到，这是拖拽登录失效的原因之一。
    /// </summary>
    private static string? GetDroppedText(IDataObject data)
    {
        foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Text, DataFormats.StringFormat })
        {
            if (ReadDroppedText(data, format) is { } plain && !string.IsNullOrWhiteSpace(plain)) return plain;
        }

        // text/uri-list：每行一个地址，# 开头是注释；取第一条有效地址。
        if (ReadDroppedText(data, DataFormats.GetDataFormat("text/uri-list").Name) is { } uriList)
        {
            var first = uriList.Split('\n')
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.Length > 0 && !line.StartsWith('#'));
            if (!string.IsNullOrWhiteSpace(first)) return first;
        }

        // 部分浏览器拖链接只提供 HTML：优先 href / src 属性，其次取 HTML 里第一个裸 http(s) 链接。
        if (ReadDroppedText(data, DataFormats.Html) is { } html && ExtractUrlFromHtml(html) is { } fromHtml)
        {
            return fromHtml;
        }

        // 旧式拖拽源的 URL 格式（CFSTR_INETURL，IE / 部分浏览器会写）。
        if (ReadDroppedText(data, DataFormats.GetDataFormat("UniformResourceLocator").Name) is { } locator
            && !string.IsNullOrWhiteSpace(locator))
        {
            return locator;
        }
        return null;
    }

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

    /* ---------------- 拖拽导入：.jar → 版本 mods/，.mrpack → 整合包安装 ---------------- */

    private static string[] GetDroppedFiles(DragEventArgs e)
        => e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files
            : Array.Empty<string>();

    private static bool HasExtension(string path, string extension)
        => string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>可导入的文件扩展名：模组、Modrinth 整合包、CurseForge 整合包 zip。</summary>
    private static readonly string[] ImportableExtensions = { ".jar", ".mrpack", ".zip" };

    /// <summary>拖拽中缓存的第三方认证服务器地址（DragOver 每次移动都会触发，避免反复读文件）。</summary>
    private string? _dragThirdPartyServer;
    private string? _dragThirdPartyKey;

    /// <summary>本次拖拽是否已经记过「可用格式」诊断日志（DragOver 连续触发，只记一次避免刷屏）。</summary>
    private bool _dragFormatsLogged;

    /// <summary>最近一次 DragOver 的时间：间隔超过阈值视为新的一次拖拽，重新记录「可用格式」。</summary>
    private DateTime? _dragLastOverAt;

    /// <summary>当前进程是否以管理员身份运行（结果缓存：只用于拖拽诊断，查询失败按非管理员处理）。</summary>
    private static bool? _runningAsAdministrator;

    /// <summary>当前进程是否以管理员身份运行；管理员窗口收不到普通权限浏览器拖来的数据（UIPI 拦截）。</summary>
    private static bool IsRunningAsAdministrator()
    {
        if (_runningAsAdministrator is { } cached) return cached;
        var elevated = false;
        try
        {
            // Environment.IsPrivilegedProcess（.NET 8+）直接判断当前进程是否有提升权限，无需额外程序集。
            elevated = Environment.IsPrivilegedProcess;
        }
        catch
        {
            // 查询失败不影响拖拽本身，按非管理员处理。
        }
        _runningAsAdministrator = elevated;
        return elevated;
    }

    /// <summary>
    /// 拖拽诊断：记录拖入数据对象里可用的剪贴板格式（以及管理员权限提示），
    /// 排查「浏览器拖了没反应」时能直接看出浏览器到底给了什么格式、还是根本没给数据。
    /// DragOver 在拖动过程中会反复触发，每次拖拽只记一次。
    /// </summary>
    private void LogDragEnterDiagnostics(IDataObject data)
    {
        if (_dragFormatsLogged) return;
        _dragFormatsLogged = true;
        try
        {
            var formats = data.GetFormats(false) ?? Array.Empty<string>();
            AppServices.Log("拖拽进入：可用格式 = " + (formats.Length > 0 ? string.Join("、", formats) : "（无）"));
        }
        catch (Exception ex)
        {
            AppServices.Log("拖拽进入：读取可用格式失败 - " + ex.Message);
        }
        // 管理员进程收不到普通权限进程（浏览器）的拖拽数据：日志里明确写出来，避免误判成启动器 bug。
        if (IsRunningAsAdministrator())
        {
            AppServices.Log("拖拽进入：当前以管理员身份运行，浏览器拖拽可能被 UIPI 阻止（可改用登录页的「选择 authlib 配置…」或「从剪贴板填入」）。");
        }
    }

    private static bool IsImportableFile(string path)
        => ImportableExtensions.Any(extension => HasExtension(path, extension));

    /// <summary>
    /// 判断这次拖拽是不是「第三方账户登录」（authlib-injector 的 JSON / txt / URL 文本）。
    /// 用数据对象指纹缓存结果：DragOver 连续触发时不重复读文件。
    /// </summary>
    private string? DragThirdPartyServer(IDataObject data)
    {
        var files = data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] list
            ? list
            : Array.Empty<string>();
        var text = GetDroppedText(data) ?? "";
        var key = string.Join('|', files) + "::" + text;
        if (string.Equals(key, _dragThirdPartyKey, StringComparison.Ordinal)) return _dragThirdPartyServer;
        _dragThirdPartyKey = key;
        _dragThirdPartyServer = ExtractThirdPartyServer(data);
        if (_dragThirdPartyServer is not null)
        {
            // DragOver 连续触发，只在拖拽内容变化（缓存未命中）时记一次日志，便于排查拖拽登录。
            AppServices.Log("拖拽登录：检测到 authlib 认证服务器 " + _dragThirdPartyServer);
        }
        else if (LooksLikeLoginPayload(text) || files.Any(file => HasExtension(file, ".json")))
        {
            // 拖入的确实是链接 / authlib 配置，但解析不出可用地址：也记一条日志，排查「拖了没反应」时能看到原因。
            var detail = text.Length > 0
                ? ShortenForLog(text)
                : string.Join("、", files.Select(Path.GetFileName));
            AppServices.Log("拖拽登录：未能从拖入内容解析出认证服务器（" + detail + "）");
        }
        return _dragThirdPartyServer;
    }

    /// <summary>拖入文本看起来像登录信息（链接 / authlib 配置字段）时返回 true；用于失败日志，避免普通文本刷屏。</summary>
    private static bool LooksLikeLoginPayload(string text)
        => text.Contains("http://", StringComparison.OrdinalIgnoreCase)
           || text.Contains("https://", StringComparison.OrdinalIgnoreCase)
           || text.Contains("apiRoot", StringComparison.OrdinalIgnoreCase)
           || text.Contains("api_root", StringComparison.OrdinalIgnoreCase)
           || text.Contains("authlib", StringComparison.OrdinalIgnoreCase);

    /// <summary>日志里只保留一行、最多 120 个字符的拖入内容摘要。</summary>
    private static string ShortenForLog(string text)
    {
        var oneLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= 120 ? oneLine : oneLine[..120] + "…";
    }

    /* ---------------- 拖拽登录：窗口级隧道事件 ---------------- */

    /// <summary>
    /// 拖拽进入 / 在窗口内移动（隧道阶段，先于子控件）：识别出 authlib 认证服务器数据时就接管。
    /// 以前只在窗口的冒泡 DragOver / Drop 里处理，指针移到首页模块卡片、工具页日志拖放区等带 AllowDrop 的子控件上时，
    /// 子控件会先处理拖拽事件并标记 Handled，窗口根本收不到事件 —— 这是「LittleSkin 外置拖拽登录没用」的根因。
    /// 登录弹窗打开时也走这里：登录框自己的拖放只认 Text，浏览器拖链接时只有 UnicodeText，会接不住。
    /// </summary>
    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        // 诊断日志：每次拖拽进入只在第一次 DragOver 记一行「可用格式」，排查浏览器到不了启动器的情况。
        // 两次 DragOver 间隔超过 1.5 秒视为新的一次拖拽（覆盖 Esc 取消拖拽、松开在窗口外等没有 DragLeave 的情况）。
        var now = DateTime.UtcNow;
        if (_dragLastOverAt is { } last && now - last > TimeSpan.FromSeconds(1.5))
        {
            _dragFormatsLogged = false;
        }
        _dragLastOverAt = now;
        LogDragEnterDiagnostics(e.Data);
        var files = GetDroppedFiles(e);
        // 可导入的文件（.jar / .mrpack / 整合包 zip）仍走原来的「松开导入」逻辑，不在这里抢。
        if (files.Any(IsImportableFile)) return;
        if (DragThirdPartyServer(e.Data) is not { } server) return;
        // 纯文本拖到输入框上时让输入框保持原生的「拖入文本」行为；登录框打开时例外（拖进去就是要填认证服务器）。
        if (files.Length == 0 && IsOverTextInput(e) && !IsLoginModalOpen()) return;

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        ShowDropOverlay(files, server);
    }

    /// <summary>同上（隧道阶段 Drop）：识别出 authlib 登录数据时在这里直接拉起第三方登录，其它拖放一律放行。</summary>
    private async void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        // 放下时再补一次诊断：个别拖拽源在 Drop 时才把数据填进 data object，进入阶段可能读不到格式。
        LogDragEnterDiagnostics(e.Data);
        _dragFormatsLogged = false; // 本次拖拽结束：下一次拖拽重新记录可用格式
        var files = GetDroppedFiles(e).Where(File.Exists).ToArray();
        if (files.Any(IsImportableFile)) return;
        if (DragThirdPartyServer(e.Data) is not { } loginServer) return;
        if (files.Length == 0 && IsOverTextInput(e) && !IsLoginModalOpen()) return;

        e.Handled = true;
        // 立即收起提示层并清掉拖拽缓存，避免下一次拖拽误用上一次的解析结果。
        ApplyDropOverlayState(shown: false);
        _dropOverlayVisible = false;
        _dragThirdPartyKey = null;
        _dragThirdPartyServer = null;
        AppServices.Log("拖拽登录：第三方认证服务器 " + loginServer);
        await OpenThirdPartyLoginAsync(loginServer);
    }

    /// <summary>
    /// 拖拽登录入口：登录框已经打开时直接把地址填进当前登录框（避免重复 ShowModal 清空已输入的用户名 / 密码），
    /// 没有打开时再拉起新的第三方登录模态层。
    /// </summary>
    private async Task OpenThirdPartyLoginAsync(string server)
    {
        if (_modalOpen && ModalContentHost.Content is LoginView login)
        {
            AppServices.Log("拖拽登录：登录框已打开，直接填入认证服务器 " + server);
            login.ApplyServer(server);
            return;
        }
        await BeginThirdPartyLoginAsync(server);
    }

    /// <summary>当前打开的模态是否是登录卡片。</summary>
    private bool IsLoginModalOpen() => _modalOpen && ModalContentHost.Content is LoginView;

    /// <summary>拖拽指针是否落在文本输入控件上（TextBox / PasswordBox 及其内部元素）。</summary>
    private bool IsOverTextInput(DragEventArgs e)
    {
        var current = e.OriginalSource as DependencyObject;
        for (var depth = 0; current is not null && depth < 64; depth++)
        {
            if (current is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox) return true;
            if (ReferenceEquals(current, this)) return false;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var files = GetDroppedFiles(e);
        // 登录优先：authlib-injector 的 JSON / 文本即使和可导入文件一起拖入也按「松开登录」处理，
        // 与 Window_Drop 的分支顺序保持一致，避免提示层显示「松开导入」、放下却去登录。
        var loginServer = DragThirdPartyServer(e.Data);
        // 模态层打开时不接受导入（导入结果没人看得到），但登录数据仍要能放下：登录框打开时拖入即填入。
        if (_modalOpen && loginServer is null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        // 有文件就允许放下：不支持的格式也要在 Drop 里用弹窗提示。
        var canDrop = files.Length > 0 || loginServer is not null;
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        if (!canDrop)
        {
            HideDropOverlay();
            return;
        }
        ShowDropOverlay(files, loginServer);
    }

    /// <summary>拖拽离开窗口：淡出提示层。</summary>
    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        _dragThirdPartyKey = null;
        _dragThirdPartyServer = null;
        // DragLeave 在子控件之间移动时也会冒泡到窗口：只有指针真的离开窗口范围才重置去重标记，
        // 否则「拖拽进入」诊断日志会随鼠标划过卡片而反复打印。
        var position = e.GetPosition(this);
        if (position.X < 0 || position.Y < 0 || position.X >= ActualWidth || position.Y >= ActualHeight)
        {
            _dragFormatsLogged = false;
        }
        HideDropOverlay();
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragFormatsLogged = false; // 本次拖拽结束：下一次拖拽重新记录可用格式
        var files = GetDroppedFiles(e).Where(File.Exists).ToArray();
        // 立即收起提示层：放下文件后 toast 才是主角，避免提示层再闪一下。
        ApplyDropOverlayState(shown: false);
        _dropOverlayVisible = false;
        _dragThirdPartyKey = null;
        _dragThirdPartyServer = null;
        // 纯文本拖到输入框上时保持输入框自身行为（PreviewDrop 已放行，这里也不接管）。
        if (files.Length == 0 && IsOverTextInput(e) && !IsLoginModalOpen()) return;

        // 登录优先：拖入 authlib-injector 的 .json / .txt / 链接时先按「第三方账户登录」处理，不能被当成整合包导入。
        // （.json 不是可导入扩展名，但这里显式先判断，保证以后扩展可导入类型时也不会误判。）
        var loginServer = ExtractThirdPartyServer(e.Data);
        if (loginServer is not null)
        {
            AppServices.Log("拖拽登录：第三方认证服务器 " + loginServer);
            await OpenThirdPartyLoginAsync(loginServer);
            return;
        }
        if (_modalOpen) return;
        if (files.Length == 0) return;

        var instance = ResolveDropInstance();
        if (instance is null)
        {
            ShowToast("还没有可用的版本。请先在「版本」页新建或选择一个版本，再拖入 .jar / .mrpack / 整合包 zip。", warning: true);
            return;
        }

        var jars = files.Where(file => HasExtension(file, ".jar")).ToList();
        var packs = files.Where(file => HasExtension(file, ".mrpack")).ToList();
        // .zip 先按内容识别：CurseForge 整合包 / 改名成 zip 的 Modrinth 整合包 / 未知压缩包。
        var zips = files.Where(file => HasExtension(file, ".zip")).ToList();
        var unsupported = files
            .Where(file => !HasExtension(file, ".jar") && !HasExtension(file, ".mrpack") && !HasExtension(file, ".zip"))
            .ToList();

        var store = AppServices.Store;
        var instanceDir = PageUi.InstanceDir(store, instance);
        var summary = new StringBuilder();
        var problems = new List<string>();

        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (jars.Count > 0) ImportJars(store, instance, instanceDir, jars, summary, problems);

            foreach (var pack in packs)
            {
                await ImportModpackFileAsync(store, instance, pack, summary, problems);
            }

            foreach (var zip in zips)
            {
                switch (ModPackInstaller.DetectKind(zip))
                {
                    case PackKind.CurseForgeZip:
                        await ImportCurseForgeZipAsync(store, instance, zip, summary, problems);
                        break;
                    case PackKind.ModrinthMrpack:
                        // 扩展名被改成了 .zip 的 Modrinth 整合包，按内容正确处理。
                        await ImportModpackFileAsync(store, instance, zip, summary, problems);
                        break;
                    default:
                        unsupported.Add(zip);
                        break;
                }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (unsupported.Count > 0)
        {
            var names = string.Join("、", unsupported.Take(4).Select(Path.GetFileName));
            summary.AppendLine(unsupported.Count > 4
                ? $"支持 .jar、.mrpack 与整合包 .zip，其余 {unsupported.Count} 个文件未处理（如 {names} 等）。"
                : $"支持 .jar、.mrpack 与整合包 .zip，未处理：{names}（无法识别的压缩包请解压后手动放置）。");
        }

        if (problems.Count > 0)
        {
            summary.AppendLine();
            summary.AppendLine("问题：");
            foreach (var problem in problems.Take(8)) summary.AppendLine("· " + problem);
            if (problems.Count > 8) summary.AppendLine($"· 另有 {problems.Count - 8} 条问题");
        }

        if (summary.Length == 0) return;

        RefreshAfterDrop();
        // 完整结果写进启动器日志；界面只弹一条非阻塞 toast 摘要（文本过长时换行 / 省略）。
        var full = summary.ToString().TrimEnd();
        var hasProblems = problems.Count > 0 || unsupported.Count > 0;
        AppServices.Log("拖拽导入：" + (hasProblems ? "有问题" : "完成") + Environment.NewLine + full);
        ShowToast(BuildDropToast(full, hasProblems), hasProblems);
    }

    /// <summary>安装一个 Modrinth 整合包（.mrpack / 内容其实是 mrpack 的 .zip），结果写进 summary / problems。</summary>
    private static async Task ImportModpackFileAsync(
        Store store,
        Instance instance,
        string pack,
        StringBuilder summary,
        List<string> problems)
    {
        var name = Path.GetFileName(pack);
        // 整合包安装耗时较长：左下角全局进度显示不确定进度，完成后短暂显示结果。
        var packProgress = GlobalProgress.Begin("安装整合包 " + name);
        try
        {
            var result = await ModPackInstaller.InstallAsync(store, instance, pack);
            summary.AppendLine($"整合包「{name}」：成功 {result.Success} 个文件，失败 {result.Failed} 个文件。");
            if (!string.IsNullOrWhiteSpace(result.Error)) problems.Add($"「{name}」{result.Error}");
            GlobalProgress.End(packProgress, result.Failed > 0 ? "整合包安装完成（部分失败）" : "整合包安装完成");
        }
        catch (Exception ex)
        {
            problems.Add($"整合包「{name}」导入失败：{ex.Message}");
            AppServices.Log($"整合包拖拽导入失败：{name} - {ex}");
            GlobalProgress.End(packProgress, "整合包安装失败");
        }
    }

    /// <summary>安装 CurseForge 整合包 zip（下载其 manifest 里的文件，需要用户自己的 API Key）。</summary>
    private static async Task ImportCurseForgeZipAsync(
        Store store,
        Instance instance,
        string zip,
        StringBuilder summary,
        List<string> problems)
    {
        var name = Path.GetFileName(zip);
        var packProgress = GlobalProgress.Begin("安装 CurseForge 整合包 " + name);
        try
        {
            var result = await AppServices.CurseForge.InstallFromZipAsync(store, instance, zip);
            if (result.Success > 0 || result.Failed > 0)
            {
                summary.AppendLine($"CurseForge 整合包「{name}」：成功 {result.Success} 个文件，失败 {result.Failed} 个文件。");
            }
            if (!string.IsNullOrWhiteSpace(result.Error)) problems.Add($"「{name}」{result.Error}");
            GlobalProgress.End(packProgress, result.Ok ? "整合包安装完成" : "整合包安装未完成");
        }
        catch (Exception ex)
        {
            problems.Add($"CurseForge 整合包「{name}」导入失败：{ex.Message}");
            AppServices.Log($"CurseForge 整合包拖拽导入失败：{name} - {ex}");
            GlobalProgress.End(packProgress, "整合包安装失败");
        }
    }

    /// <summary>把多行导入结果压成适合 toast 的短文案（最多 3-4 行，其余提示查看日志）。</summary>
    private static string BuildDropToast(string summary, bool hasProblems)
    {
        var lines = summary
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !string.Equals(line, "问题：", StringComparison.Ordinal))
            .ToList();
        if (lines.Count == 0)
        {
            return hasProblems ? "拖拽导入完成，但存在问题，详见启动器日志。" : "拖拽导入完成。";
        }

        var keep = hasProblems ? 3 : 4;
        var text = string.Join(Environment.NewLine, lines.Take(keep));
        if (lines.Count > keep) text += Environment.NewLine + "…（完整结果见启动器日志）";
        return text;
    }

    /// <summary>当前版本：优先用版本页选中的版本，没在版本页时回退到「活动版本」。</summary>
    private Instance? ResolveDropInstance()
    {
        if (_vm.CurrentView is InstancesView view && view.SelectedInstance is { } selected) return selected;
        return AppServices.Store.ActiveInstance;
    }

    /// <summary>把拖入的 .jar 复制到版本的 mods/ 目录，并同步模组数量。</summary>
    private static void ImportJars(
        Store store,
        Instance instance,
        string instanceDir,
        IReadOnlyList<string> jars,
        StringBuilder summary,
        List<string> problems)
    {
        var modsDir = Path.Combine(instanceDir, "mods");
        try
        {
            Directory.CreateDirectory(modsDir);
        }
        catch (Exception ex)
        {
            problems.Add("创建 mods 目录失败：" + ex.Message);
            return;
        }

        var imported = 0;
        foreach (var jar in jars)
        {
            var target = Path.Combine(modsDir, Path.GetFileName(jar));
            try
            {
                if (string.Equals(Path.GetFullPath(jar), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    imported++; // 拖进来的文件已经在目标目录里
                    continue;
                }
                File.Copy(jar, target, overwrite: true);
                imported++;
            }
            catch (Exception ex)
            {
                problems.Add($"{Path.GetFileName(jar)} 复制失败：{ex.Message}");
            }
        }

        if (imported == 0) return;

        instance.ModCount = CountJars(modsDir);
        store.Save();
        summary.AppendLine($"已复制 {imported} 个模组到「{instance.Name}」的 mods 目录。");
    }

    private static int CountJars(string modsDir)
    {
        try
        {
            return Directory.EnumerateFiles(modsDir).Count(file => file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>导入后刷新版本页（模组列表 / 数量）与活动版本信息。</summary>
    private void RefreshAfterDrop()
    {
        if (_vm.CurrentView is InstancesView view) view.RefreshData();
        _vm.RefreshActive();
    }

    /* ---------------- 拖拽提示层：拖入文件时淡入的“松开导入”卡片 ---------------- */

    /// <summary>提示层蒙层的目标不透明度（与 XAML 里的 Opacity 保持一致）。</summary>
    private const double DropOverlayDimOpacity = 0.72;

    private bool _dropOverlayVisible;
    private string _dropOverlayHint = "";
    private string _dropOverlayTitle = "";

    /// <summary>
    /// 拖入内容时显示提示层：只在「显示 / 隐藏」切换时播动画，
    /// 连续的 DragOver（拖拽过程中每移动一下都会触发）只更新文字，不重放动画。
    /// <paramref name="loginServer"/> 非空表示这次拖拽是第三方账户登录（而不是导入文件）。
    /// </summary>
    private void ShowDropOverlay(string[] files, string? loginServer)
    {
        // 拖入的 .json / .txt 里解析出认证服务器时也是登录（调用方只在没有可导入文件时才传 loginServer），
        // 之前还要求 files.Length == 0，导致拖 LittleSkin 的 JSON 文件时提示层错误显示成「松开导入」。
        var isLogin = loginServer is not null;
        var hint = isLogin ? BuildLoginHint(loginServer!) : BuildDropHint(ResolveDropInstance(), files);
        var title = isLogin ? "松开登录" : "松开导入";
        if (!string.Equals(hint, _dropOverlayHint, StringComparison.Ordinal))
        {
            _dropOverlayHint = hint;
            DropOverlayText.Text = hint;
        }
        if (!string.Equals(title, _dropOverlayTitle, StringComparison.Ordinal))
        {
            _dropOverlayTitle = title;
            DropOverlayTitle.Text = title;
        }
        DropOverlayTypes.Text = isLogin
            ? "支持 authlib-injector 的 JSON / 文本 / 链接"
            : "支持 .jar 模组、.mrpack / .zip 整合包";
        if (_dropOverlayVisible) return;

        _dropOverlayVisible = true;
        DropOverlay.Visibility = Visibility.Visible;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyDropOverlayState(shown: true);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        DropOverlay.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, DropOverlayDimOpacity, duration) { EasingFunction = ease });
        DropOverlayCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease });
        // 箭头持续轻微上下浮动：明确提示「把文件拖到这里松手」，拖拽停留时不会显得像卡住。
        var bounce = new DoubleAnimation(0, -7, TimeSpan.FromMilliseconds(620))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        DropOverlayIconShift.BeginAnimation(TranslateTransform.YProperty, bounce);
    }

    /// <summary>拖拽离开窗口时淡出提示层；重复调用安全。</summary>
    private void HideDropOverlay()
    {
        if (!_dropOverlayVisible) return;
        _dropOverlayVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyDropOverlayState(shown: false);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(DropOverlay.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // 淡出途中又拖入文件时不要真的收起（那时动画已被重新接管）。
            if (_dropOverlayVisible) return;
            ApplyDropOverlayState(shown: false);
        };
        DropOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
        DropOverlayCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(DropOverlayCard.Opacity, 0, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(DropOverlayScale.ScaleX, 0.96, duration) { EasingFunction = ease });
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(DropOverlayScale.ScaleY, 0.96, duration) { EasingFunction = ease });
    }

    /// <summary>把提示层直接切到显示 / 隐藏的最终状态（关闭动画、放下文件时用）。</summary>
    private void ApplyDropOverlayState(bool shown)
    {
        // 先清掉动画，否则直接赋值会被动画的保持值盖住。
        DropOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        DropOverlayCard.BeginAnimation(UIElement.OpacityProperty, null);
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        DropOverlayIconShift.BeginAnimation(TranslateTransform.YProperty, null);
        DropOverlayIconShift.Y = 0;
        DropOverlay.Opacity = shown ? DropOverlayDimOpacity : 0;
        DropOverlayCard.Opacity = shown ? 1 : 0;
        DropOverlayScale.ScaleX = shown ? 1 : 0.96;
        DropOverlayScale.ScaleY = shown ? 1 : 0.96;
        DropOverlay.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>提示层副标题：拖入的是第三方登录信息时说明「松开后会打开第三方登录」。</summary>
    private static string BuildLoginHint(string server)
    {
        var host = Uri.TryCreate(server, UriKind.Absolute, out var uri) ? uri.Host : server;
        return $"用 {host} 登录第三方账户，松开后自动填入认证服务器";
    }

    /// <summary>提示层副标题：按拖入的文件类型和目标版本说明「松开后会发生什么」。</summary>
    private static string BuildDropHint(Instance? instance, IReadOnlyList<string> files)
    {
        if (instance is null) return "还没有可用版本，松开后会提示";

        var jars = files.Count(file => HasExtension(file, ".jar"));
        var packs = files.Count(file => HasExtension(file, ".mrpack") || HasExtension(file, ".zip"));
        var target = $"「{instance.Name}」";
        if (jars > 0 && packs > 0) return $"导入 {jars} 个模组、安装 {packs} 个整合包到{target}";
        if (packs > 0) return $"安装整合包到{target}";
        if (jars > 0) return $"导入 {jars} 个模组到{target}的 mods 目录";
        return "仅支持 .jar 模组与 .mrpack 整合包";
    }

    /// <summary>提示层淡入淡出时长：跟随 设置 → 外观 的动画速度（快 120 / 正常 200 / 慢 320 毫秒）。</summary>
    private static TimeSpan AnimationDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 120,
            "慢" => 320,
            _ => 200,
        });

    /// <summary>页面切换动画时长：160–220 毫秒，跟随 设置 → 外观 的动画速度。</summary>
    private static TimeSpan PageAnimationDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 160,
            "慢" => 220,
            _ => 180,
        });

    /// <summary>模态层打开 / 关闭动画时长：120–200 毫秒，跟随 设置 → 外观 的动画速度。</summary>
    private static TimeSpan ModalAnimationDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 120,
            "慢" => 200,
            _ => 160,
        });

    /// <summary>窗口打开动画时长：180–320 毫秒（正常 260），跟随 设置 → 外观 的动画速度。</summary>
    private static TimeSpan WindowOpenDuration() => TimeSpan.FromMilliseconds(
        AppServices.Store.Settings.AnimationSpeed switch
        {
            "快" => 180,
            "慢" => 320,
            _ => 260,
        });

    /* ---------------- 全局进度卡片：左下角的启动 / 安装 / 修复进度 ---------------- */

    private bool _globalProgressVisible;
    private long _appliedProgressVersion;

    /// <summary>进度卡片收起时的下移距离（px）：与 MainWindow.xaml 里 GlobalProgressSlide 的初值保持一致。</summary>
    private const double GlobalProgressHiddenOffset = 16;

    /// <summary>全局进度事件可能在后台线程触发，这里统一切回 UI 线程再渲染。</summary>
    private void OnGlobalProgressChanged(GlobalProgressState state)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyGlobalProgress(state);
            // 左下角启动圆圈跟随全局进度：启动任务进行中显示圆环，结束后由进程状态决定是否变成电源按钮。
            UpdateLaunchIndicator();
            // 启动流程的 finally 可能晚于进度收尾事件执行（IsLaunching 稍后才变 false）：
            // 结束时再在空闲优先级补一次判断，避免启动失败收尾后残留一个不动的圆环。
            if (!state.Active) Dispatcher.BeginInvoke(new Action(UpdateLaunchIndicator), DispatcherPriority.ApplicationIdle);
        }));
    }

    /// <summary>把最新快照应用到左下角卡片：空闲时淡出收起，有任务或结束文案时淡入。</summary>
    private void ApplyGlobalProgress(GlobalProgressState state)
    {
        // 并发的全局任务可能让事件乱序到达：丢弃比已应用快照更旧的快照。
        if (state.Version < _appliedProgressVersion) return;
        _appliedProgressVersion = state.Version;

        if (state.IsIdle || string.IsNullOrWhiteSpace(state.Title))
        {
            HideGlobalProgressCard();
            return;
        }

        GlobalProgressTitle.Text = state.Title;
        var detail = (state.Detail ?? "").Trim();
        GlobalProgressDetail.Text = detail;
        GlobalProgressDetail.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        var percent = Math.Clamp(state.Percent, 0, 100);
        // 进行中且百分比未知时用不确定进度条；结束状态由 Detail 文案说明，不再显示百分比。
        GlobalProgressBar.IsIndeterminate = state.Active && state.Percent <= 0;
        GlobalProgressBar.Value = percent;
        GlobalProgressPercent.Text = state.Percent <= 0 ? "进行中" : $"{percent:0}%";
        GlobalProgressPercent.Visibility = state.Active ? Visibility.Visible : Visibility.Collapsed;

        ShowGlobalProgressCard();
    }

    /// <summary>显示卡片；开启界面动画时淡入 + 轻微上移，否则直接显示。</summary>
    private void ShowGlobalProgressCard()
    {
        if (_globalProgressVisible) return;
        _globalProgressVisible = true;
        GlobalProgressCard.Visibility = Visibility.Visible;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyGlobalProgressCardState(shown: true);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        // 从当前值开始（淡出途中又来了新任务）：直接跳到 0 会闪一下；旧动画由 BeginAnimation 覆盖。
        GlobalProgressCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(GlobalProgressCard.Opacity, 1, duration) { EasingFunction = ease });
        GlobalProgressSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(GlobalProgressSlide.Y, 0, duration) { EasingFunction = ease });
    }

    /// <summary>收起卡片（任务结束且没有别的任务时）。重复调用安全。</summary>
    private void HideGlobalProgressCard()
    {
        if (!_globalProgressVisible) return;
        _globalProgressVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyGlobalProgressCardState(shown: false);
            return;
        }

        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(GlobalProgressCard.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            // 淡出途中又开始了新任务：不要真的收起。
            if (_globalProgressVisible) return;
            ApplyGlobalProgressCardState(shown: false);
        };
        GlobalProgressCard.BeginAnimation(UIElement.OpacityProperty, fade);
        GlobalProgressSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(GlobalProgressSlide.Y, GlobalProgressHiddenOffset, duration) { EasingFunction = ease });
    }

    /// <summary>把卡片直接切到显示 / 隐藏的最终状态：先清动画再赋值，避免被动画保持值盖住。</summary>
    private void ApplyGlobalProgressCardState(bool shown)
    {
        GlobalProgressCard.BeginAnimation(UIElement.OpacityProperty, null);
        GlobalProgressSlide.BeginAnimation(TranslateTransform.YProperty, null);
        GlobalProgressCard.Opacity = shown ? 1 : 0;
        GlobalProgressSlide.Y = shown ? 0 : GlobalProgressHiddenOffset;
        GlobalProgressCard.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /* ---------------- 左下角启动圆圈：启动中显示圆环进度，启动完成后变成停止按钮 ---------------- */

    /// <summary>左下角启动指示器的三种状态。</summary>
    private enum LaunchIndicatorMode
    {
        /// <summary>隐藏：没有启动任务，也没有运行中的游戏。</summary>
        Hidden,

        /// <summary>圆环进度：启动准备 / 下载文件阶段。</summary>
        Progress,

        /// <summary>电源按钮：游戏进程已在运行，点击可停止。</summary>
        Power,
    }

    private LaunchIndicatorMode _launchIndicatorMode = LaunchIndicatorMode.Hidden;
    private bool _launchIndicatorVisible;

    /// <summary>进度圆弧的图形对象：只创建一次，随百分比更新终点（避免每次进度事件都重建几何）。</summary>
    private PathFigure? _launchArcFigure;
    private ArcSegment? _launchArcSegment;

    /// <summary>
    /// 根据全局进度与游戏进程状态刷新左下角指示器：
    /// 启动任务进行中 → 圆环进度；进程已运行 → 电源按钮；否则隐藏。重复调用安全。
    /// </summary>
    private void UpdateLaunchIndicator()
    {
        if (LaunchStatusHost is null) return;
        var state = GlobalProgress.Current;
        if (IsLaunchProgress(state))
        {
            _launchIndicatorMode = LaunchIndicatorMode.Progress;
            ShowLaunchIndicator();
            ApplyLaunchProgress(state.Percent, state.Detail);
            return;
        }
        if (AppServices.Launcher.IsRunning)
        {
            _launchIndicatorMode = LaunchIndicatorMode.Power;
            ShowLaunchIndicator();
            ApplyLaunchPowerButton();
            return;
        }
        _launchIndicatorMode = LaunchIndicatorMode.Hidden;
        HideLaunchIndicator();
    }

    /// <summary>
    /// 是否处于「启动游戏」状态：LauncherService.IsLaunching 覆盖整个启动流程（含全局进度尚未开始的瞬间），
    /// 标题以「启动」开头的活动任务兜底；安装 / 修复等其它全局进度不会误触发。
    /// </summary>
    private static bool IsLaunchProgress(GlobalProgressState state)
        => AppServices.Launcher.IsLaunching
           || (state.Active && state.Title.StartsWith("启动", StringComparison.Ordinal));

    /// <summary>渲染启动进度：有百分比时画空心轨道 + 圆弧 + 百分比文字，没有百分比时用旋转的虚线空心环。</summary>
    private void ApplyLaunchProgress(double percent, string? detail)
    {
        var value = Math.Clamp(double.IsFinite(percent) ? percent : 0, 0, 100);
        var known = value > 0;
        LaunchStatusTrack.Visibility = Visibility.Visible;
        LaunchStatusArc.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        LaunchStatusSpinner.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
        LaunchStatusPercent.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        LaunchStatusPowerIcon.Visibility = Visibility.Collapsed;
        // 进行中只显示、不拦截点击：圆环压在侧栏 / 页面边缘时也不会挡住下面的按钮。
        LaunchStatusHost.IsHitTestVisible = false;
        if (known)
        {
            // 拿到百分比后切换成圆弧，旋转动画停掉（动画仍然遵循「界面动画」开关）。
            StopLaunchSpinnerAnimation();
            UpdateLaunchArc(value);
            LaunchStatusPercent.Text = $"{Math.Max(1, Math.Round(value)):0}%";
        }
        else
        {
            StartLaunchSpinnerAnimation();
        }
        var text = string.IsNullOrWhiteSpace(detail) ? "正在启动游戏…" : detail!.Trim();
        LaunchStatusHost.ToolTip = known ? $"{text}（{Math.Max(1, Math.Round(value)):0}%）" : text;
        LaunchStatusHost.Cursor = Cursors.Arrow;
    }

    /// <summary>渲染「电源按钮」：启动完成且进程仍在运行时出现的停止入口。</summary>
    private void ApplyLaunchPowerButton()
    {
        StopLaunchSpinnerAnimation();
        LaunchStatusTrack.Visibility = Visibility.Collapsed;
        LaunchStatusArc.Visibility = Visibility.Collapsed;
        LaunchStatusSpinner.Visibility = Visibility.Collapsed;
        LaunchStatusPercent.Visibility = Visibility.Collapsed;
        LaunchStatusPowerIcon.Visibility = Visibility.Visible;
        // 只有电源按钮需要接收点击（确认停止游戏）。
        LaunchStatusHost.IsHitTestVisible = true;
        LaunchStatusHost.ToolTip = "停止当前运行的游戏";
        LaunchStatusHost.Cursor = Cursors.Hand;
    }

    /// <summary>把 0-100 画成从 12 点方向顺时针的圆弧；100% 收敛到 99.9% 避免起终点重合画不出来。</summary>
    private void UpdateLaunchArc(double percent)
    {
        EnsureLaunchArcGeometry();
        var segment = _launchArcSegment!;
        var figure = _launchArcFigure!;
        var ratio = Math.Min(Math.Clamp(percent, 0, 100), 99.9) / 100.0;
        var angle = ratio * 2 * Math.PI;
        const double center = 28.0;
        const double radius = 22.0;
        segment.Point = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
        segment.IsLargeArc = ratio > 0.5;
        figure.StartPoint = new Point(center, center - radius);
    }

    /// <summary>创建进度圆弧几何（圆心 28,28、半径 22，与 XAML 里 56px 圆环的虚线环 / 轨道对齐）。</summary>
    private void EnsureLaunchArcGeometry()
    {
        if (_launchArcSegment is not null) return;
        var segment = new ArcSegment
        {
            Size = new Size(22, 22),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false,
            Point = new Point(28, 6),
        };
        var figure = new PathFigure { StartPoint = new Point(28, 6), IsClosed = false };
        figure.Segments.Add(segment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        LaunchStatusArc.Data = geometry;
        _launchArcFigure = figure;
        _launchArcSegment = segment;
    }

    /// <summary>不确定进度的旋转动画；关闭「界面动画」时保持静止。</summary>
    private void StartLaunchSpinnerAnimation()
    {
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            StopLaunchSpinnerAnimation();
            return;
        }
        if (LaunchStatusSpinnerRotate.HasAnimatedProperties) return;
        LaunchStatusSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1100)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    /// <summary>停掉旋转动画并复位角度；窗口关闭时也要调用，避免动画继续持有引用。</summary>
    private void StopLaunchSpinnerAnimation()
    {
        if (LaunchStatusSpinnerRotate is null) return;
        LaunchStatusSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        LaunchStatusSpinnerRotate.Angle = 0;
    }

    /// <summary>显示指示器；开启界面动画时淡入 + 轻微上移，否则直接显示。</summary>
    private void ShowLaunchIndicator()
    {
        LaunchStatusHost.Visibility = Visibility.Visible;
        if (_launchIndicatorVisible) return;
        _launchIndicatorVisible = true;
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyLaunchIndicatorState(shown: true);
            return;
        }
        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        LaunchStatusHost.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        LaunchStatusSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, duration) { EasingFunction = ease });
    }

    /// <summary>收起指示器；重复调用安全（进度 → 电源按钮之间不会先收起再显示，避免闪烁）。</summary>
    private void HideLaunchIndicator()
    {
        if (!_launchIndicatorVisible)
        {
            LaunchStatusHost.Visibility = Visibility.Collapsed;
            return;
        }
        _launchIndicatorVisible = false;
        StopLaunchSpinnerAnimation();
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyLaunchIndicatorState(shown: false);
            return;
        }
        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(LaunchStatusHost.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_launchIndicatorVisible) return;
            ApplyLaunchIndicatorState(shown: false);
        };
        LaunchStatusHost.BeginAnimation(UIElement.OpacityProperty, fade);
        LaunchStatusSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(LaunchStatusSlide.Y, 8, duration) { EasingFunction = ease });
    }

    /// <summary>把指示器直接切到显示 / 隐藏的最终状态：先清动画再赋值，避免被动画保持值盖住。</summary>
    private void ApplyLaunchIndicatorState(bool shown)
    {
        LaunchStatusHost.BeginAnimation(UIElement.OpacityProperty, null);
        LaunchStatusSlide.BeginAnimation(TranslateTransform.YProperty, null);
        LaunchStatusHost.Opacity = shown ? 1 : 0;
        LaunchStatusSlide.Y = shown ? 0 : 8;
        LaunchStatusHost.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>点击电源按钮：确认后停止当前运行的游戏，指示器随进程退出隐藏。</summary>
    private void LaunchStatusHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_launchIndicatorMode != LaunchIndicatorMode.Power) return;
        e.Handled = true;
        var confirmed = MessageDialog.Confirm(this, "停止游戏",
            "确定要停止当前运行的游戏吗？未保存的游戏进度会丢失。", "停止游戏", "取消");
        if (!confirmed) return;
        AppServices.Log("用户从启动器左下角停止游戏");
        AppServices.Launcher.Kill();
        UpdateLaunchIndicator();
    }

    /* ---------------- Toast：非阻塞结果提示，几秒后自动消失 ---------------- */

    /// <summary>Toast 停留时长（毫秒）。</summary>
    private const int ToastDurationMilliseconds = 3200;

    private DispatcherTimer? _toastTimer;
    private bool _toastVisible;
    private int _toastGeneration;

    /// <summary>
    /// 在右下角弹出一条自动消失的 toast；没有主窗口时静默忽略。
    /// 可从任意线程调用（内部会切回 UI 线程）。
    /// </summary>
    public static void ShowToast(string message) => ShowToast(message, warning: false);

    /// <summary>同上；warning=true 时图标用警示色，用于「完成但有问题」的结果。</summary>
    public static void ShowToast(string message, bool warning)
    {
        if (Application.Current?.MainWindow is MainWindow window) window.ShowToastInternal(message, warning);
    }

    private void ShowToastInternal(string message, bool warning)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ShowToastInternal(message, warning)));
            return;
        }

        ToastText.Text = message.Trim();
        ToastIcon.Text = warning ? "⚠" : "✔";
        ToastIcon.SetResourceReference(TextBlock.ForegroundProperty, warning ? "RedBrush" : "GreenBrush");

        var wasVisible = _toastVisible;
        _toastVisible = true;
        _toastGeneration++;
        ToastCard.Visibility = Visibility.Visible;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyToastState(shown: true);
        }
        else if (!wasVisible)
        {
            var duration = AnimationDuration();
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            // 从当前值开始：上一条 toast 的淡出动画还没播完时直接跳到 0 会闪一下；
            // 连续 toast（wasVisible 分支）只替换文字并重新计时，不重放动画，因此不会叠加残留。
            ToastCard.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(ToastCard.Opacity, 1, duration) { EasingFunction = ease });
            ToastSlide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(ToastSlide.Y, 0, duration) { EasingFunction = ease });
        }

        // 多条 toast 时直接替换文字并重新计时，不排队。
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ToastDurationMilliseconds) };
            _toastTimer.Tick += (_, _) => HideToast();
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>淡出并收起 toast；期间来了新 toast 会取消收起（generation 校验）。</summary>
    private void HideToast()
    {
        _toastTimer?.Stop();
        if (!_toastVisible) return;
        _toastVisible = false;

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyToastState(shown: false);
            return;
        }

        var generation = ++_toastGeneration;
        var duration = AnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(ToastCard.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_toastVisible || generation != _toastGeneration) return;
            ApplyToastState(shown: false);
        };
        ToastCard.BeginAnimation(UIElement.OpacityProperty, fade);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(ToastSlide.Y, 6, duration) { EasingFunction = ease });
    }

    /// <summary>把 toast 直接切到显示 / 隐藏的最终状态（关闭动画或动画结束时用）。</summary>
    private void ApplyToastState(bool shown)
    {
        ToastCard.BeginAnimation(UIElement.OpacityProperty, null);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);
        ToastCard.Opacity = shown ? 1 : 0;
        ToastSlide.Y = shown ? 0 : 10;
        ToastCard.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /* ---------------- 应用内模态层（LCML 风格）：账户选择 / 登录 / 启动失败报告 ---------------- */

    /// <summary>卡片收起时的缩放值（打开时从该值放大到 1）。</summary>
    private const double ModalCardHiddenScale = 0.97;

    /// <summary>模态内容层收起时的缩放值（打开时从该值放大到 1）。</summary>
    private const double ModalContentHiddenScale = 0.97;

    private bool _modalOpen;
    private bool _modalBackdropClosable = true;
    private int _modalGeneration;

    /// <summary>模态层关闭时触发（Esc / 点遮罩 / 关闭按钮 / 内容主动关闭都会触发）。</summary>
    public event EventHandler? ModalClosed;

    /// <summary>最近一次关闭模态层时携带的结果；<see cref="ShowModalAsync"/> 以它作为返回值。</summary>
    public object? ModalResult { get; private set; }

    public bool IsModalOpen => _modalOpen;

    /// <summary>点击遮罩空白处是否关闭模态层（默认 true）；需要强制用户选择的场景可设 false。</summary>
    public bool ModalBackdropClosable
    {
        get => _modalBackdropClosable;
        set => _modalBackdropClosable = value;
    }

    /// <summary>
    /// 在主窗口内显示一个 UserControl 模态卡片（不新开窗口）。
    /// 返回 false 表示无法显示（内容为空 / 窗口未初始化）；已有模态时先收起旧的再显示新的。
    /// </summary>
    public bool ShowModal(UserControl content, string? title = null)
    {
        if (content is null) return false;
        if (!Dispatcher.CheckAccess())
        {
            var shown = false;
            Dispatcher.Invoke(new Action(() => shown = ShowModal(content, title)));
            return shown;
        }
        if (ModalOverlay is null) return false;

        // 同一时间只有一个模态：替换内容前先立即收起旧的（旧内容会收到 Unloaded，自行取消后台任务），
        // 并通知旧模态的等待方，避免它们的 await 永远不结束。
        // 记住「是否已经打开」：已打开时只让新内容淡入，不要再让整层 dim / 卡片从 0 重播（会闪白一下）。
        var replacing = _modalOpen;
        if (replacing)
        {
            _modalOpen = false;
            ModalResult = null;
            ContentHost.ClearValue(UIElement.EffectProperty);
            FinishModalClose(++_modalGeneration);
        }

        _modalOpen = true;
        ModalResult = null;
        ++_modalGeneration; // 让仍在淡出的旧关闭动画失效
        UpdateModalCardMaxHeight();

        ModalTitle.Text = title ?? "";
        ModalTitle.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;
        ModalContentHost.Content = content;
        ModalOverlay.Visibility = Visibility.Visible;
        // 清掉页面里原来的键盘焦点：否则按空格 / 回车会误触遮罩下面的按钮（例如再次启动）。
        Keyboard.ClearFocus();

        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            ApplyModalOpenState();
            return true;
        }

        // 背景虚化：只模糊页面内容区（标题栏 / 导航保持清晰），关闭时清除。
        ContentHost.Effect = new BlurEffect { Radius = 12, KernelType = KernelType.Gaussian };
        var duration = ModalAnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        if (replacing)
        {
            // 已打开时替换内容：遮罩 / 卡片保持当前状态（不重播从 0 开始），只让新内容淡入。
            ModalOverlay.BeginAnimation(UIElement.OpacityProperty, null);
            ModalOverlay.Opacity = 1;
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            ModalCardScale.ScaleX = 1;
            ModalCardScale.ScaleY = 1;
        }
        else
        {
            // 从当前值开始（快速开关时遮罩可能还在淡出途中），避免亮度闪一下。
            var overlayFrom = ModalOverlay.Visibility == Visibility.Visible ? Math.Clamp(ModalOverlay.Opacity, 0, 1) : 0;
            ModalOverlay.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(overlayFrom, 1, duration) { EasingFunction = ease });
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(ModalCardScale.ScaleX, 1, duration) { EasingFunction = ease });
            ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(ModalCardScale.ScaleY, 1, duration) { EasingFunction = ease });
        }
        AnimateModalContentIn(duration, ease);
        return true;
    }

    /// <summary>模态内容层的入场动画：opacity 0→1、scale 0.97→1。</summary>
    private void AnimateModalContentIn(TimeSpan duration, IEasingFunction ease)
    {
        // 先清掉可能还在跑的关闭动画，再从 0 / 0.97 重新淡入，内容替换时不会闪白。
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(ModalContentHiddenScale, 1, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(ModalContentHiddenScale, 1, duration) { EasingFunction = ease });
    }

    /// <summary>把模态层直接切到打开状态（关闭动画 / 重新打开时用）：先清动画再赋值，避免被动画保持值盖住。</summary>
    private void ApplyModalOpenState()
    {
        ContentHost.ClearValue(UIElement.EffectProperty);
        ModalOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalOverlay.Opacity = 1;
        ModalCardScale.ScaleX = 1;
        ModalCardScale.ScaleY = 1;
        ModalContentHost.Opacity = 1;
        ModalContentScale.ScaleX = 1;
        ModalContentScale.ScaleY = 1;
        ModalOverlay.Visibility = Visibility.Visible;
    }

    /// <summary>模态卡片最大高度跟随窗口：小窗口下留边距，内容由卡片内的 ScrollViewer 滚动。</summary>
    private void UpdateModalCardMaxHeight()
    {
        if (ModalCard is null) return;
        var height = ActualHeight > 0 ? ActualHeight : SystemParameters.WorkArea.Height;
        ModalCard.MaxHeight = Math.Max(320, height - 90);
    }

    public void CloseModal() => CloseModal(null);

    /// <summary>关闭模态层并把结果交给 <see cref="ShowModalAsync"/> 的等待方（不传结果时用 <see cref="CloseModal()"/>）。</summary>
    public void CloseModal(object? result)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => CloseModal(result)));
            return;
        }
        if (!_modalOpen) return;
        _modalOpen = false;
        ModalResult = result;
        // 卡片淡出期间立即恢复内容清晰，避免窗口看起来「一直模糊」。
        ContentHost.ClearValue(UIElement.EffectProperty);

        var generation = ++_modalGeneration;
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            FinishModalClose(generation);
            return;
        }
        var duration = ModalAnimationDuration();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        // 以遮罩淡出作为收尾时钟；卡片与内容层同时反向（缩放回 0.97 / 淡出），结束后再整体隐藏。
        var fade = new DoubleAnimation(ModalOverlay.Opacity, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) => FinishModalClose(generation);
        ModalOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(ModalCardScale.ScaleX, ModalCardHiddenScale, duration) { EasingFunction = ease });
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(ModalCardScale.ScaleY, ModalCardHiddenScale, duration) { EasingFunction = ease });
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(ModalContentHost.Opacity, 0, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(ModalContentScale.ScaleX, ModalContentHiddenScale, duration) { EasingFunction = ease });
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(ModalContentScale.ScaleY, ModalContentHiddenScale, duration) { EasingFunction = ease });
    }

    /// <summary>把模态层切回收起状态并通知等待方；期间又打开了新模态（generation 变化）时放弃。</summary>
    private void FinishModalClose(int generation)
    {
        if (generation != _modalGeneration) return;
        ModalOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ModalContentScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ModalOverlay.Opacity = 0;
        ModalOverlay.Visibility = Visibility.Collapsed;
        ModalCardScale.ScaleX = ModalCardHiddenScale;
        ModalCardScale.ScaleY = ModalCardHiddenScale;
        ModalContentHost.Opacity = 0;
        ModalContentScale.ScaleX = ModalContentHiddenScale;
        ModalContentScale.ScaleY = ModalContentHiddenScale;
        ModalContentHost.Content = null;
        ModalTitle.Text = "";
        ModalTitle.Visibility = Visibility.Collapsed;
        ModalClosed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>主窗口关闭时同步收掉模态层：等待模态结果的调用方必须拿到结果，否则会一直挂起。</summary>
    private void ForceCloseModalOnWindowClosed()
    {
        if (!_modalOpen) return;
        _modalOpen = false;
        ModalResult = null;
        ContentHost.ClearValue(UIElement.EffectProperty);
        FinishModalClose(++_modalGeneration);
    }

    /// <summary>点击遮罩空白处关闭；点在卡片内部（事件冒泡到这里）不关闭。Esc 由窗口级 PreviewKeyDown 处理。</summary>
    private void ModalOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_modalOpen) return;
        if (!ReferenceEquals(e.OriginalSource, ModalOverlay)) return;
        if (!_modalBackdropClosable) return;
        e.Handled = true;
        CloseModal();
    }

    private void ModalClose_Click(object sender, RoutedEventArgs e) => CloseModal();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_modalOpen && e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseModal();
            return;
        }

        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            _vm.RefreshCurrentPage();
            return;
        }

        // Ctrl+1..8 快速切换顶部导航（与 PCL2 / HMCL 的习惯一致）。
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            var index = e.Key switch
            {
                >= Key.D1 and <= Key.D8 => (int)e.Key - (int)Key.D1,
                >= Key.NumPad1 and <= Key.NumPad8 => (int)e.Key - (int)Key.NumPad1,
                _ => -1,
            };
            if (index >= 0 && index < _vm.NavItems.Count)
            {
                e.Handled = true;
                _vm.Navigate(_vm.NavItems[index]);
            }
        }
    }

    /// <summary>
    /// 显示模态层并等待关闭：结果由 <see cref="CloseModal(object?)"/> 传入；
    /// 用户按 Esc / 点遮罩 / 点关闭时结果为 null。
    /// </summary>
    public Task<object?> ShowModalAsync(UserControl content, string? title = null)
    {
        // 先显示、再订阅：ShowModal 在替换旧模态时会触发一次 ModalClosed，不能让它把新模态当成已关闭。
        if (!ShowModal(content, title)) return Task.FromResult<object?>(null);

        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, EventArgs e)
        {
            ModalClosed -= Handler;
            completion.TrySetResult(ModalResult);
        }
        ModalClosed += Handler;
        return completion.Task;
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

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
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
