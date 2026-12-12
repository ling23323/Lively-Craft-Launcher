using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;

namespace LivelyCraft.Services;

/// <summary>系统托盘：关闭到托盘后可从托盘恢复窗口或退出。</summary>
public static class TrayService
{
    private static NotifyIcon? _icon;

    public static void Show(MainWindow window)
    {
        if (_icon is null)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, (_, _) => Restore(window));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (_, _) => Exit(window));

            _icon = new NotifyIcon
            {
                Text = "Lively Craft Launcher",
                Icon = LoadIcon(),
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.DoubleClick += (_, _) => Restore(window);
        }
        _icon.Visible = true;
    }

    public static void DisposeIcon()
    {
        if (_icon is null) return;
        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }

    private static void Restore(MainWindow window)
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        if (_icon is not null) _icon.Visible = false;
    }

    private static void Exit(MainWindow window)
    {
        DisposeIcon();
        window.AllowExit = true;
        window.Close();
        System.Windows.Application.Current?.Shutdown();
    }

    private static Icon LoadIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon is not null) return icon;
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("读取托盘图标失败：" + ex.Message);
        }
        return SystemIcons.Application;
    }
}
