using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;
using LivelyCraft.Views;

namespace LivelyCraft;

/// <summary>命令面板（Ctrl+K）：快速跳转页面 / 设置分区 / 打开当前版本设置与日志工具，以及刷新当前页。</summary>
public partial class MainWindow
{
    // ---------- 命令面板（Ctrl+K） ----------
    private void InitializeCommandPalette()
    {
        CommandPaletteList.ItemsSource = _paletteResults;
        AddPaletteItem("主页", "Home", () => NavigateTo("home"));
        AddPaletteItem("游戏版本", "已安装版本 / 右键管理", () => NavigateTo("instances"));
        AddPaletteItem("下载", "版本 / 模组 / 整合包 / 资源", () => NavigateTo("download"));
        AddPaletteItem("账户", "账户与皮肤", () => NavigateTo("accounts"));
        AddPaletteItem("联机", "房间码 / 隧道 / 局域网", () => NavigateTo("join"));
        AddPaletteItem("单人存档", "游戏 → 单人存档", () => NavigateTo("saves"));
        AddPaletteItem("服务器列表", "游戏 → 服务器", () => NavigateTo("servers"));
        AddPaletteItem("下载任务", "进行中 / 已结束", () => NavigateTo("download-tasks"));
        AddPaletteItem("版本设置", "当前活动版本的内容 / 导出 / 修复", OpenInstanceSettingsFromPalette);
        AddPaletteItem("备份与恢复", "当前版本 / 恢复备份", OpenBackupManagerFromPalette);
        AddPaletteItem("设置 · 启动", "内存 / Java / 启动行为", () => _vm.OpenSettingsSection("launch"));
        AddPaletteItem("设置 · 游戏配置", "options.txt / 按键", () => _vm.OpenSettingsSection("config"));
        AddPaletteItem("设置 · 下载", "下载源 / 限速 / 代理 / 资源平台", () => _vm.OpenSettingsSection("download"));
        AddPaletteItem("设置 · 外观", "主题 / 背景 / 动效", () => _vm.OpenSettingsSection("appearance"));
        AddPaletteItem("设置 · 数据", "游戏目录 / 备份 / 日志", () => _vm.OpenSettingsSection("data"));
        AddPaletteItem("日志分析 / 清理", "游戏日志分析 / 清理缓存", () => OpenDataTools("analyze"));
        AddPaletteItem("日志分享", "脱敏报告 / 可选上传 mclo.gs", () => OpenDataTools("share"));
        AddPaletteItem("设置 · 帮助", "使用指南 / 搜索 / 常用问题", () => _vm.OpenSettingsSection("help"));
        AddPaletteItem("设置 · 关于", "版本与统计", () => _vm.OpenSettingsSection("about"));
        AddPaletteItem("刷新当前页面", "F5", () => _vm.RefreshCurrentPage());
        AddPaletteItem("新建 / 导入版本", "打开版本页 · 新建 / 导入", () => NavigateTo("instances"));
        RefreshCommandPalette("");
    }

    /// <summary>命令面板入口：为当前活动版本打开「版本设置」；还没有任何版本时给出提示。</summary>
    private void OpenInstanceSettingsFromPalette()
    {
        if (AppServices.Store.ActiveInstance is null)
        {
            ShowToast("还没有可管理的版本，请先在版本页创建或导入一个版本。", warning: true);
            return;
        }
        _vm.OpenInstanceSettings();
    }

    /// <summary>命令面板入口：为当前活动版本打开备份与恢复弹层。</summary>
    private void OpenBackupManagerFromPalette()
    {
        var store = AppServices.Store;
        var instance = store.ActiveInstance;
        if (instance is null)
        {
            ShowToast("还没有可管理的版本，请先创建一个版本。", warning: true);
            return;
        }
        if (!Directory.Exists(BackupService.InstanceDir(store, instance)))
        {
            ShowToast($"版本目录不存在：{BackupService.InstanceDir(store, instance)}", warning: true);
            return;
        }
        ShowModal(new BackupManagerView(store, instance), "备份与恢复");
    }

    private void AddPaletteItem(string label, string hint, Action action)
        => _paletteItems.Add(new CommandPaletteItem { Label = label, Hint = hint, Invoke = action });

    private void RefreshCommandPalette(string query)
    {
        var keyword = (query ?? "").Trim();
        _paletteResults.Clear();
        foreach (var item in _paletteItems)
        {
            if (keyword.Length == 0
                || item.Label.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || item.Hint.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                _paletteResults.Add(item);
                if (_paletteResults.Count >= 12) break;
            }
        }
        if (CommandPaletteList.SelectedIndex < 0 && _paletteResults.Count > 0)
        {
            CommandPaletteList.SelectedIndex = 0;
        }
        if (CommandPalettePlaceholder is not null)
        {
            CommandPalettePlaceholder.Visibility = keyword.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OpenCommandPalette()
    {
        _paletteOpen = true;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        if (AppServices.Store.Settings.AnimationsEnabled)
        {
            CommandPaletteOverlay.Opacity = 0;
            CommandPaletteSlide.Y = -12;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            CommandPaletteOverlay.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            CommandPaletteSlide.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
        else
        {
            CommandPaletteOverlay.Opacity = 1;
            CommandPaletteSlide.Y = 0;
        }
        CommandPaletteSearch.Text = "";
        RefreshCommandPalette("");
        CommandPaletteSearch.Focus();
        Keyboard.Focus(CommandPaletteSearch);
    }

    private async void CloseCommandPalette()
    {
        if (!_paletteOpen)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        _paletteOpen = false;
        CommandPaletteSearch.Text = "";
        if (!AppServices.Store.Settings.AnimationsEnabled)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        CommandPaletteOverlay.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(CommandPaletteOverlay.Opacity, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        CommandPaletteSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(CommandPaletteSlide.Y, -8, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        await Task.Delay(130);
        if (!_paletteOpen)
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            CommandPaletteOverlay.Opacity = 1;
            CommandPaletteSlide.Y = 0;
        }
    }

    private void RunCommandPaletteSelection()
    {
        if (CommandPaletteList.SelectedItem is not CommandPaletteItem item) return;
        CloseCommandPalette();
        try { item.Invoke(); }
        catch (Exception ex) { AppServices.Log("命令面板操作失败：" + ex); }
    }

    private void CommandPalette_Click(object sender, RoutedEventArgs e)
    {
        if (_paletteOpen) CloseCommandPalette();
        else OpenCommandPalette();
    }

    private void CommandPaletteSearch_TextChanged(object sender, TextChangedEventArgs e)
        => RefreshCommandPalette(CommandPaletteSearch.Text);

    private void CommandPaletteOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => CloseCommandPalette();

    private void CommandPaletteCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => e.Handled = true;

    private void CommandPaletteList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        => RunCommandPaletteSelection();

}
