using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LivelyCraft.Views;

/// <summary>
/// 旧对话框静态 API（<see cref="MessageDialog"/> / <see cref="TextPromptWindow"/>）与内置模态层之间的桥。
/// 有主窗口、且当前没有别的模态卡片时优先使用 <see cref="MainWindow.ShowModal"/>；
/// 否则（启动早期 / 没有主窗口 / 已经有一个模态卡片）退回旧的独立窗口，
/// 避免模态层单版本的特性把上层内容顶掉（例如启动失败报告里的「导出失败」提示）。
/// </summary>
internal static class InAppDialog
{
    /// <summary>找当前可用的模态宿主；不能（或不适合）用模态时返回 null。</summary>
    public static MainWindow? ResolveModalHost()
    {
        var app = Application.Current;
        if (app is null) return null;

        var main = MainWindow.Current ?? app.MainWindow as MainWindow;
        if (main is null) return null;
        // 调用方不在 UI 线程时退回旧窗口（与旧 ShowDialog 的线程约束保持一致）。
        if (!main.Dispatcher.CheckAccess()) return null;
        // 内置模态层同一时间只能显示一个卡片：已有模态时不再叠加。
        if (main.IsModalOpen) return null;
        return main;
    }

    /// <summary>
    /// 打开模态卡片并等待关闭（不阻塞）：返回 null 表示模态没能打开，调用方应退回旧窗口；
    /// 否则返回的 Task 在卡片关闭时完成，结果为 <see cref="MainWindow.CloseModal(object?)"/> 传入的值。
    /// </summary>
    public static Task<object?>? TryShowModalAsync(MainWindow host, UserControl content, string? title)
    {
        if (!host.ShowModal(content, title)) return null;

        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? sender, EventArgs e)
        {
            host.ModalClosed -= Handler;
            completion.TrySetResult(host.ModalResult);
        }
        host.ModalClosed += Handler;
        return completion.Task;
    }

    /// <summary>
    /// 打开模态卡片并同步等待关闭，结果由 <see cref="MainWindow.CloseModal(object?)"/> 传入
    /// （Esc / 关闭按钮 / 点遮罩时为 null），语义与旧的 ShowDialog 返回值一致。
    /// 返回 false 表示模态没能打开，调用方应退回旧窗口。
    /// </summary>
    public static bool TryShowBlocking(MainWindow host, UserControl content, string? title, out object? result)
    {
        result = null;
        object? captured = null;
        var frame = new DispatcherFrame();
        void Handler(object? sender, EventArgs e)
        {
            host.ModalClosed -= Handler;
            captured = host.ModalResult;
            frame.Continue = false;
        }

        // 先订阅再显示：ShowModal 替换旧模态时会触发一次 ModalClosed，这里必须只关心新模态的关闭。
        // 宿主已校验过 IsModalOpen，因此不会收到「旧模态被替换」的事件。
        host.ModalClosed += Handler;
        if (!host.ShowModal(content, title))
        {
            host.ModalClosed -= Handler;
            return false;
        }

        // 嵌套消息循环：阻塞调用方直到用户关闭卡片，同时保持界面可响应（与 ShowDialog 一致）。
        Dispatcher.PushFrame(frame);
        result = captured;
        return true;
    }
}
