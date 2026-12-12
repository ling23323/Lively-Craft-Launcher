using System.Windows;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 「启动游戏前必须有账户」的统一入口：没有账户时在主窗口的内置模态层里弹出
/// <see cref="AccountChooserView"/>，添加成功后写入配置并返回新账户；取消返回 null。
/// 主页、版本页、服务器页、游戏页的启动入口共用这段逻辑，避免各自弹 MessageBox，
/// 也避免同时弹出多个选择器（模态层本身就是单版本，重复调用会替换而不是叠加）。
/// </summary>
public static class AccountPrompt
{
    /// <summary>
    /// 异步版本（推荐）：在主窗口内置模态层里等待用户选好账户。
    /// 页面 / ViewModel 的启动流程必须 await 它，继续启动时用户已经完成选择。
    /// </summary>
    public static async Task<Account?> EnsureAccountAsync(Store store, Window? owner = null)
    {
        if (store is null) return null;
        if (store.ActiveAccount is { } existing) return existing;

        var main = ResolveMainWindow();
        if (main is null)
        {
            // 没有主窗口（启动早期 / 关闭中）：退回旧的窗口式选择器，保证行为不变。
            return EnsureAccountWithWindow(store, owner);
        }
        if (!main.Dispatcher.CheckAccess())
        {
            // 后台线程调用：切回 UI 线程再显示模态层。
            var inner = await main.Dispatcher.InvokeAsync(() => EnsureAccountAsync(store, owner));
            return await inner;
        }

        var chooser = new AccountChooserView(store);
        // 选择器只负责收集账户；关闭模态卡片时把新账户作为结果交给 ShowModalAsync 的等待方。
        chooser.Completed += account => main.CloseModal(account);

        var result = await main.ShowModalAsync(chooser, "添加账户");
        // Esc / 点遮罩 / 点关闭：结果为 null，按「取消」处理。
        if (result is not Account account) return null;

        // 写配置仍然复用 AccountsViewModel 的统一入口（新账户自动设为当前账户）。
        AccountsViewModel.AddAccountToStore(store, account);
        // 通知主窗口刷新状态栏「当前账户」等信息
        AppServices.NotifySettingsChanged();
        return account;
    }

    /// <summary>
    /// 同步版本（兼容旧调用点）：无法 await 的场景（同步事件处理器 / 旧插件式调用）退回旧的独立窗口选择器。
    /// 新代码请改用 <see cref="EnsureAccountAsync"/>，否则不会使用内置模态层。
    /// </summary>
    [Obsolete("启动流程请改用 EnsureAccountAsync：内置模态层需要 await 等待用户完成选择。")]
    public static Account? EnsureAccount(Store store, Window? owner)
    {
        if (store is null) return null;
        if (store.ActiveAccount is { } existing) return existing;
        return EnsureAccountWithWindow(store, owner);
    }

    /// <summary>旧的独立窗口式选择器：只在没有主窗口 / 同步调用时使用。</summary>
    private static Account? EnsureAccountWithWindow(Store store, Window? owner)
    {
        if (Application.Current is null) return null;

        // Owner 必须是已经显示过的窗口；主窗口最小化时对话框可能被一起藏起来，这时退回屏幕居中。
        var host = owner ?? Application.Current.MainWindow;
        if (host is not null && (!host.IsLoaded || host.WindowState == WindowState.Minimized))
        {
            host = null;
        }

        var chooser = new AddAccountWindow(store);
        if (host is not null)
        {
            chooser.Owner = host;
        }
        else
        {
            chooser.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (chooser.ShowDialog() != true || chooser.AddedAccount is not { } account) return null;

        AccountsViewModel.AddAccountToStore(store, account);
        AppServices.NotifySettingsChanged();
        return account;
    }

    private static MainWindow? ResolveMainWindow()
    {
        var main = MainWindow.Current;
        if (main is not null) return main;
        return Application.Current?.MainWindow as MainWindow;
    }
}
