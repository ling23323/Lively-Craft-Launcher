using System.Windows.Controls;

namespace LivelyCraft.Controls;

/// <summary>
/// 内置模态层（LCML 风格：整窗压暗 + 居中玻璃卡片）的复用入口。
/// 真正的宿主是主窗口（<see cref="LivelyCraft.MainWindow"/> 里的 ModalOverlay / ModalCard），
/// 这里只是给页面 / 服务一层薄门面：调用方不直接碰窗口细节，以后挪动宿主实现也不用改所有调用点。
/// </summary>
public static class ModalHost
{
    /// <summary>当前是否有模态卡片打开。</summary>
    public static bool IsOpen => LivelyCraft.MainWindow.Current?.IsModalOpen ?? false;

    /// <summary>打开模态卡片；返回 false 表示当前没有可用的宿主（例如主窗口尚未创建）。</summary>
    public static bool Show(UserControl content, string? title = null)
        => LivelyCraft.MainWindow.Current?.ShowModal(content, title) ?? false;

    /// <summary>关闭模态卡片（等价于用户按 Esc）；等待方会拿到 null 结果。</summary>
    public static void Close() => LivelyCraft.MainWindow.Current?.CloseModal();

    /// <summary>关闭模态卡片并把结果交给 <see cref="ShowAsync"/> 的等待方。</summary>
    public static void CloseWithResult(object? result) => LivelyCraft.MainWindow.Current?.CloseModal(result);

    /// <summary>打开模态卡片并等待关闭；关闭时返回 <see cref="CloseWithResult"/> 传入的结果，否则返回 null。</summary>
    public static Task<object?> ShowAsync(UserControl content, string? title = null)
        => LivelyCraft.MainWindow.Current?.ShowModalAsync(content, title) ?? Task.FromResult<object?>(null);
}
