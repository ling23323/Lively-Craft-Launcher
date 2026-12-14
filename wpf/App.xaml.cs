using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.Views;

namespace LivelyCraft;

public partial class App : Application
{
    private static TextWriterTraceListener? _bindingTraceListener;
    private static Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_START_PAGE"))
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_SELFTEST")))
        {
            _singleInstanceMutex = new Mutex(true, "Lively Craft Launcher.SingleInstance", out var createdNew);
            if (!createdNew)
            {
                ActivateExistingWindow();
                Shutdown();
                return;
            }
        }
        DispatcherUnhandledException += (_, e) =>
        {
            try
            {
                AppServices.Log("UI 未处理异常：" + e.Exception);
                LivelyCraft.Views.MessageDialog.Show(MainWindow, "启动器遇到问题",
                    "操作没有完成，错误已写入日志。\n\n" + e.Exception.Message);
            }
            catch
            {
                // 异常处理本身失败时不再递归。
            }
            // 不可恢复的异常（内存耗尽 / 堆栈溢出）不再标记为已处理：继续运行只会让状态更混乱，
            // 交给进程结束流程，完整堆栈已经写进日志。
            e.Handled = e.Exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { AppServices.Log("未处理异常：" + e.ExceptionObject); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { AppServices.Log("后台任务异常：" + e.Exception); } catch { }
            e.SetObserved();
        };

        // 上次选择「导入数据」后写在数据目录的备份，在 Store 加载前应用，避免退出保存覆盖导入结果。
        DataBackupService.TryApplyPendingImport();
        AppServices.Initialize();
        try
        {
            // 远程皮肤（微软 / 第三方账户）非阻塞预热：后台下载缓存，失败只记日志，绝不阻塞启动。
            _ = Services.AccountSkins.WarmAllAsync(AppServices.Store);
        }
        catch (Exception ex)
        {
            AppServices.Log("预热远程皮肤失败：" + ex.Message);
        }
        try
        {
            // 首次运行自动创建默认 .minecraft（与 LCL 同级）及 versions 目录。
            var defaultGameDir = LivelyCraft.Services.Paths.GameDir(AppServices.Store.Settings.GameDir);
            Directory.CreateDirectory(defaultGameDir);
            Directory.CreateDirectory(Path.Combine(defaultGameDir, "versions"));
        }
        catch (Exception ex)
        {
            AppServices.Log("创建默认游戏目录失败：" + ex.Message);
        }
        // 有已下载的更新：拉起替换脚本后退出本进程。
        if (UpdateService.TryApplyPendingUpdate())
        {
            Shutdown();
            return;
        }
        ThemeService.Apply(AppServices.Store.Settings.Theme, AppServices.Store.Settings.AccentColor);
        EnableBindingTraceIfRequested();
        AppServices.Log($"导航: page={Environment.GetEnvironmentVariable("LCL_START_PAGE") ?? "-"} "
                        + $"sub={Environment.GetEnvironmentVariable("LCL_START_SUB") ?? "-"} "
                        + $"dialog={Environment.GetEnvironmentVariable("LCL_START_DIALOG") ?? "-"}");

        // 先显示主窗口，首次启动的协议以应用内模态层弹出（主界面保持可见）。
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (!ShowAgreementIfNeeded(window))
        {
            Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_SELFTEST")))
        {
            _ = SelfTestAsync(Environment.GetEnvironmentVariable("LCL_SELFTEST")!);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void ActivateExistingWindow()
    {
        try
        {
        var processName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "Lively Craft Launcher");
        var existing = Process.GetProcessesByName(processName)
                .FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (existing is null) return;
            ShowWindow(existing.MainWindowHandle, 9);
            SetForegroundWindow(existing.MainWindowHandle);
        }
        catch
        {
            // 已存在实例时安全退出。
        }
    }

    /// <summary>
    /// 首次启动显示用户协议；已同意 / 自动化（截图、冒烟、自检）时直接通过。
    /// </summary>
    private static bool ShowAgreementIfNeeded(MainWindow window)
    {
        var settings = AppServices.Store.Settings;
        if (settings.AgreementAccepted) return true;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_SKIP_AGREEMENT"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_SELFTEST"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_START_PAGE"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_START_SUB"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_START_DIALOG"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_TRACE_BINDINGS")))
        {
            settings.AgreementAccepted = true;
            AppServices.Store.Save();
            return true;
        }

        var view = new Views.AgreementView();
        if (InAppDialog.TryShowBlocking(window, view, "用户协议", out var result))
        {
            if (result is true)
            {
                settings.AgreementAccepted = true;
                AppServices.Store.Save();
                return true;
            }
            return false;
        }

        // 模态层不可用（极端情况）：退回旧独立窗口。
        var dialog = new Views.AgreementWindow();
        var previousMode = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var accepted = dialog.ShowDialog() == true;
        Application.Current.ShutdownMode = previousMode;
        if (accepted)
        {
            settings.AgreementAccepted = true;
            AppServices.Store.Save();
            return true;
        }
        return false;
    }

    /// <summary>
    /// QA 用：设置 LCL_TRACE_BINDINGS=1 时把 WPF 数据绑定警告写入 logs/bindings.log，
    /// 用于发现 XAML 绑定名拼写错误。默认关闭。
    /// </summary>
    private static void EnableBindingTraceIfRequested()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("LCL_TRACE_BINDINGS"), "1", StringComparison.Ordinal)) return;
        try
        {
            Paths.EnsureCreated();
            PresentationTraceSources.Refresh();
            _bindingTraceListener = new TextWriterTraceListener(Path.Combine(Paths.LogsDir, "bindings.log"))
            {
                TraceOutputOptions = TraceOptions.None,
            };
            PresentationTraceSources.DataBindingSource.Listeners.Add(_bindingTraceListener);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            Trace.AutoFlush = true;
            AppServices.Log("WPF 数据绑定诊断已开启（输出到 logs/bindings.log）。");
        }
        catch
        {
            /* 诊断功能失败不影响启动 */
        }
    }

    /// <summary>无界面自检：安装并（可选）启动指定版本，用于验证真实闭环。</summary>
    private async Task SelfTestAsync(string mode)
    {
        var logPath = Path.Combine(Paths.LogsDir, "selftest.log");
        var buffer = new StringBuilder();
        void Write(string line)
        {
            buffer.AppendLine(line);
            File.AppendAllText(logPath, line + Environment.NewLine);
        }

        try
        {
            var store = AppServices.Store;
            var version = Environment.GetEnvironmentVariable("LCL_SELFTEST_VERSION") ?? "1.20.1";
            var name = Environment.GetEnvironmentVariable("LCL_SELFTEST_NAME") ?? $"selftest-{version}";
            var instance = store.Instances.FirstOrDefault(i => i.Name == name);
            if (instance is null)
            {
                instance = new Instance { Name = name, Version = version, Loader = "vanilla" };
                store.Instances.Add(instance);
                store.Data.ActiveInstanceId = instance.Id;
                store.Save();
            }

            var progress = new Progress<InstallProgress>(p => Write($"[install {p.Percent:0}%] {p.Stage} {p.Detail}"));
            Write($"== selftest {mode} {version} ==");
            var installed = await AppServices.Launcher.InstallVersionAsync(instance, progress);
            Write($"install result: {installed}");

            if (mode == "launch")
            {
                var account = store.ActiveAccount ?? new Account { Name = "SelfTest", Type = "offline" };
                var launch = await AppServices.Launcher.LaunchAsync(instance, account, null,
                    new Progress<LaunchProgress>(p => Write($"[launch {p.Percent:0}%] {p.Detail}")));
                Write($"launch result: ok={launch.Ok} pid={launch.Pid} error={launch.Error}");
                await Task.Delay(TimeSpan.FromSeconds(25));
                Write($"launcher IsRunning: {AppServices.Launcher.IsRunning}");
                AppServices.Launcher.Kill();
            }

            Write("== done ==");
        }
        catch (Exception ex)
        {
            Write("EXCEPTION: " + ex);
        }
        finally
        {
            Shutdown();
        }
    }

    /// <summary>
    /// 退出时释放会占用 LCL 数据目录的后台资源（隧道进程 / 托盘图标），
    /// 避免用户关闭启动器后删除 LCL 文件夹时提示文件被占用。
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        try { AppServices.Tunnel.Stop(); } catch { /* 隧道可能未初始化 */ }
        try { TrayService.DisposeIcon(); } catch { /* ignore */ }
        try { _singleInstanceMutex?.Dispose(); } catch { /* ignore */ }
        base.OnExit(e);
    }
}
