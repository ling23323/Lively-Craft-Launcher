using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.Views;

namespace LivelyCraft.ViewModels;

/// <summary>设置页里的 Java 选项。</summary>
public sealed class JavaChoice
{
    public string Label { get; init; } = "";
    public string Path { get; init; } = "";
}

/// <summary>
/// 外观卡片里的自定义预设卡片数据（由 Settings.CustomAppearancePresets 投影而来）。
/// IsActive 需要随「当前外观」变化单独通知，因此实现 INotifyPropertyChanged。
/// </summary>
public sealed class AppearancePresetTile : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>卡片上显示的名字：预设卡宽度固定，过长的名字截断显示（完整名字在 ToolTip 里）。</summary>
    public string DisplayName { get; init; } = "";
    public Brush PreviewBrush { get; init; } = Brushes.Transparent;
    public string ToolTipText { get; init; } = "";

    private bool _isActive;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }
}

/// <summary>帮助页卡片里的一个链接：外链，或启动器内部的某个操作。</summary>
public sealed class HelpLinkItem
{
    public string Text { get; init; } = "";
    /// <summary>外链地址；为空时按 <see cref="Action"/> 执行启动器内部操作。</summary>
    public string Url { get; init; } = "";
    /// <summary>内部操作 id：logs-folder / view-logs / data-dir / game-dir。</summary>
    public string Action { get; init; } = "";
    /// <summary>次要链接（原 GhostButton 观感：透明底、无边框）。</summary>
    public bool IsGhost { get; init; }

    /// <summary>外链按钮（交给 OpenUrl_Click 打开）。</summary>
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);

    /// <summary>启动器内部操作按钮（交给 HelpLink_Click 执行）。</summary>
    public bool HasAction => !HasUrl && !string.IsNullOrWhiteSpace(Action);
}

/// <summary>
/// 帮助页的一张主题卡片：图标 + 标题 + 正文段落 + 相关链接。
/// <see cref="SearchIndex"/> 把标题 / 正文 / 链接文字 / 隐藏关键词拼在一起，供搜索框过滤。
/// </summary>
public sealed class HelpSection
{
    public string Icon { get; init; } = "";
    public string Title { get; init; } = "";
    public IReadOnlyList<string> Paragraphs { get; init; } = Array.Empty<string>();
    public IReadOnlyList<HelpLinkItem> Links { get; init; } = Array.Empty<HelpLinkItem>();
    /// <summary>额外的搜索关键词（同义词等，不显示在界面上）。</summary>
    public string Keywords { get; init; } = "";

    public string SearchIndex =>
        $"{Title}\n{string.Join("\n", Paragraphs)}\n{string.Join("\n", Links.Select(link => link.Text))}\n{Keywords}";
}

/// <summary>设置页（按 sub 分组）。</summary>
public sealed class SettingsViewModel : PageVmBase
{
    private readonly Store _store;
    private string _sub;

    private string _selectedJavaPath = "";
    private string _statusText = "";
    /// <summary>下载 Java 的进度 / 结果文案（独立于 StatusText，避免覆盖「设置已保存」等提示）。</summary>
    private string _javaDownloadStatus = "";
    /// <summary>是否正在下载 Java：连点 / 多入口同时触发时直接忽略。</summary>
    private bool _javaDownloadBusy;
    private bool _isDirty;
    private DateTime? _startupSavedAt;
    private StartupSnapshot _startupSnapshot = StartupSnapshot.Empty;
    private IReadOnlyList<HelpSection>? _helpSections;
    private string _helpSearchText = "";

    public SettingsViewModel(Store store, string sub)
    {
        _store = store;
        _sub = string.IsNullOrWhiteSpace(sub) ? "launch" : sub;
        _selectedJavaPath = store.Settings.JavaPath ?? "";

        // 旧配置里可能缺少新字段 / 被手改过 JSON：先把下载、社区、网络相关取值收敛到合法项，
        // 避免分段按钮三个都不选中。归一化结果要落盘，否则下次启动又变回去。
        var settingsDirty = false;

        var canonicalSource = NormalizeDownloadSource(store.Settings.DownloadSource);
        if (!string.Equals(store.Settings.DownloadSource, canonicalSource, StringComparison.Ordinal))
        {
            store.Settings.DownloadSource = canonicalSource;
            settingsDirty = true;
        }

        // 旧配置里可能没有文件下载源文案：按实际生效的 DownloadSource 补齐，
        // 避免配置里写着「优先官方」而实际走的是镜像。
        var sourceLabel = SourceToLabel(canonicalSource);
        if (!string.Equals(store.Settings.FileDownloadSource, sourceLabel, StringComparison.Ordinal))
        {
            store.Settings.FileDownloadSource = sourceLabel;
            settingsDirty = true;
        }

        if (!VersionListSourceItems.Contains(store.Settings.VersionListSource ?? ""))
        {
            store.Settings.VersionListSource = "优先官方，慢时换镜像";
            settingsDirty = true;
        }
        // 旧版本的自动检查模组更新默认是开启的：未明确开启过的配置迁移为关闭。
        if (store.Settings.AutoCheckModUpdates && !store.Settings.AutoCheckModUpdatesConfigured)
        {
            store.Settings.AutoCheckModUpdates = false;
            store.Save();
        }

        if (!ResourcePlatformItems.Contains(store.Settings.ResourcePlatform ?? ""))
        {
            store.Settings.ResourcePlatform = "全部";
            settingsDirty = true;
        }
        if (!ModUpdateChannelItems.Contains(store.Settings.ModUpdateChannel ?? ""))
        {
            store.Settings.ModUpdateChannel = "仅正式版";
            settingsDirty = true;
        }
        if (!ProxyModeItems.Contains(store.Settings.ProxyMode ?? ""))
        {
            store.Settings.ProxyMode = AppServices.ProxyModeSystem;
            settingsDirty = true;
        }
        // 滑块范围有限（并发 1-64、限速 0-102400），旧配置里的越界值先收敛，避免滑块与真实值不一致。
        var concurrent = Math.Clamp(store.Settings.MaxConcurrent, 1, 64);
        if (store.Settings.MaxConcurrent != concurrent)
        {
            store.Settings.MaxConcurrent = concurrent;
            settingsDirty = true;
        }
        var speedLimit = Math.Clamp(store.Settings.SpeedLimitKb, 0, 102400);
        if (store.Settings.SpeedLimitKb != speedLimit)
        {
            store.Settings.SpeedLimitKb = speedLimit;
            settingsDirty = true;
        }
        // 「启动」页的下拉框 / 滑块也收敛到合法取值：手改 JSON / 旧配置不会让下拉框空白；
        // 延迟保存的脏标记也不会因为「界面显示回退值、配置里仍是非法值」而误报。
        var versionIsolation = Pick(store.Settings.VersionIsolation, VersionIsolationItems, "全部隔离");
        if (!string.Equals(store.Settings.VersionIsolation, versionIsolation, StringComparison.Ordinal))
        {
            store.Settings.VersionIsolation = versionIsolation;
            settingsDirty = true;
        }
        var launcherVisibility = Pick(store.Settings.LauncherVisibility, LauncherVisibilityItems, "启动后保持不变");
        if (!string.Equals(store.Settings.LauncherVisibility, launcherVisibility, StringComparison.Ordinal))
        {
            store.Settings.LauncherVisibility = launcherVisibility;
            settingsDirty = true;
        }
        var processPriority = Pick(store.Settings.ProcessPriority, ProcessPriorityItems, "中（平衡）");
        if (!string.Equals(store.Settings.ProcessPriority, processPriority, StringComparison.Ordinal))
        {
            store.Settings.ProcessPriority = processPriority;
            settingsDirty = true;
        }
        var gameWindowSize = Pick(store.Settings.GameWindowSize, GameWindowSizeItems, "默认");
        if (!string.Equals(store.Settings.GameWindowSize, gameWindowSize, StringComparison.Ordinal))
        {
            store.Settings.GameWindowSize = gameWindowSize;
            settingsDirty = true;
        }
        var jvmPreset = Pick(store.Settings.JvmPreset, JvmPresetItems, "默认");
        if (!string.Equals(store.Settings.JvmPreset, jvmPreset, StringComparison.Ordinal))
        {
            store.Settings.JvmPreset = jvmPreset;
            settingsDirty = true;
        }
        var memoryMb = Math.Clamp(store.Settings.MemoryMb, 1024, 16384);
        if (store.Settings.MemoryMb != memoryMb)
        {
            store.Settings.MemoryMb = memoryMb;
            settingsDirty = true;
        }
        // 旧版主页把 Hero 拆成「当前版本」「启动游戏」两个开关：首次读取时合并为单一的「Hero 启动区」开关。
        if (store.Settings.MigrateHomeHeroSwitch())
        {
            settingsDirty = true;
        }
        // 最近存档 / 最近服务器条数只接受 3 / 4 / 6 / 8：旧配置或手改 JSON 的越界值收敛到默认 4。
        var homeSavesLimit = PickHomeRecentLimit(store.Settings.HomeRecentSavesLimit);
        if (store.Settings.HomeRecentSavesLimit != homeSavesLimit)
        {
            store.Settings.HomeRecentSavesLimit = homeSavesLimit;
            settingsDirty = true;
        }
        var homeServersLimit = PickHomeRecentLimit(store.Settings.HomeRecentServersLimit);
        if (store.Settings.HomeRecentServersLimit != homeServersLimit)
        {
            store.Settings.HomeRecentServersLimit = homeServersLimit;
            settingsDirty = true;
        }
        if (settingsDirty) store.Save();

        // 背景设置同样归一化：非法模式回退跟随主题、非法颜色清空预览，
        // 避免手改 JSON / 旧配置让外观页与主窗口读到不一致的值。
        var backgroundDirty = false;
        if (!BackgroundModeItems.Contains(store.Settings.BackgroundMode ?? ""))
        {
            store.Settings.BackgroundMode = "theme";
            backgroundDirty = true;
        }
        var hasBackground = !string.IsNullOrWhiteSpace(store.Settings.BackgroundImagePath);
        if (string.Equals(store.Settings.BackgroundMode, "theme", StringComparison.Ordinal) && hasBackground)
        {
            // 旧版本只有背景图、没有背景类型字段：迁移为「图片」，保持原来的显示效果。
            store.Settings.BackgroundMode = "image";
            backgroundDirty = true;
        }
        else if (string.Equals(store.Settings.BackgroundMode, "image", StringComparison.Ordinal) && !hasBackground)
        {
            store.Settings.BackgroundMode = "theme";
            backgroundDirty = true;
        }
        if (!string.IsNullOrWhiteSpace(store.Settings.BackgroundColor)
            && !TryParseHexColor(store.Settings.BackgroundColor, out _))
        {
            store.Settings.BackgroundColor = "";
            backgroundDirty = true;
        }

        // 外观（风格 / 预设 / 面板色调 / 滑块数值）同样收敛：手改 JSON 或旧配置不会让界面出现
        // 未选中的分段按钮或越界滑块。预设先归一，再按预设约束风格：
        // 旧配置「内置预设 + 简约」归一为玻璃（让默认外观=默认预设），自定义外观（none）保留用户的简约选择。
        var appearancePreset = ThemeService.NormalizePreset(store.Settings.AppearancePreset);
        if (!string.Equals(store.Settings.AppearancePreset, appearancePreset, StringComparison.Ordinal))
        {
            store.Settings.AppearancePreset = appearancePreset;
            backgroundDirty = true;
        }
        var uiStyle = ThemeService.NormalizeStyleForPreset(appearancePreset, store.Settings.UiStyle);
        if (!string.Equals(store.Settings.UiStyle, uiStyle, StringComparison.Ordinal))
        {
            store.Settings.UiStyle = uiStyle;
            backgroundDirty = true;
        }
        var panelColor = (store.Settings.PanelColor ?? "").Trim().ToLowerInvariant();
        if (!ThemeService.IsPanelColorKey(panelColor) || !string.Equals(store.Settings.PanelColor, panelColor, StringComparison.Ordinal))
        {
            store.Settings.PanelColor = ThemeService.IsPanelColorKey(panelColor) ? panelColor : "";
            backgroundDirty = true;
        }
        var panelOpacity = ThemeService.ClampPanelOpacity(store.Settings.PanelOpacity);
        if (Math.Abs(store.Settings.PanelOpacity - panelOpacity) > 0.0001)
        {
            store.Settings.PanelOpacity = panelOpacity;
            backgroundDirty = true;
        }
        var backgroundBlur = ThemeService.NormalizeBackgroundBlur(store.Settings.BackgroundBlur);
        if (Math.Abs(store.Settings.BackgroundBlur - backgroundBlur) > 0.0001)
        {
            store.Settings.BackgroundBlur = backgroundBlur;
            backgroundDirty = true;
        }
        var backgroundDim = ThemeService.NormalizeBackgroundDim(store.Settings.BackgroundDim);
        if (Math.Abs(store.Settings.BackgroundDim - backgroundDim) > 0.0001)
        {
            store.Settings.BackgroundDim = backgroundDim;
            backgroundDirty = true;
        }

        // 自定义外观预设：补齐 Id、丢弃空名称，并把越界的面板 / 背景数值收敛到滑块范围内。
        var customPresets = store.Settings.CustomAppearancePresets ??= new List<AppearancePresetData>();
        var seenPresetIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = customPresets.Count - 1; i >= 0; i--)
        {
            var preset = customPresets[i];
            if (preset is null)
            {
                customPresets.RemoveAt(i);
                backgroundDirty = true;
                continue;
            }
            preset.Name = (preset.Name ?? "").Trim();
            preset.Id = (preset.Id ?? "").Trim();
            if (preset.Name.Length == 0)
            {
                customPresets.RemoveAt(i);
                backgroundDirty = true;
                continue;
            }
            if (preset.Id.Length == 0 || !seenPresetIds.Add(preset.Id))
            {
                preset.Id = Guid.NewGuid().ToString("N");
                seenPresetIds.Add(preset.Id);
                backgroundDirty = true;
            }
            preset.Theme = ThemeService.ResolveEffective(preset.Theme);
            preset.AccentColor = ThemeService.NormalizeAccentKey(preset.AccentColor);
            if (!BackgroundModeItems.Contains(preset.BackgroundMode ?? ""))
            {
                preset.BackgroundMode = "theme";
                backgroundDirty = true;
            }
            if (!string.IsNullOrWhiteSpace(preset.BackgroundColor)
                && !TryParseHexColor(preset.BackgroundColor, out _))
            {
                preset.BackgroundColor = "";
                backgroundDirty = true;
            }
            var presetOpacity = ThemeService.ClampPanelOpacity(preset.PanelOpacity);
            if (Math.Abs(preset.PanelOpacity - presetOpacity) > 0.0001)
            {
                preset.PanelOpacity = presetOpacity;
                backgroundDirty = true;
            }
            var presetBlur = ThemeService.NormalizeBackgroundBlur(preset.BackgroundBlur);
            if (Math.Abs(preset.BackgroundBlur - presetBlur) > 0.0001)
            {
                preset.BackgroundBlur = presetBlur;
                backgroundDirty = true;
            }
            var presetDim = ThemeService.NormalizeBackgroundDim(preset.BackgroundDim);
            if (Math.Abs(preset.BackgroundDim - presetDim) > 0.0001)
            {
                preset.BackgroundDim = presetDim;
                backgroundDirty = true;
            }
        }
        // 当前生效的自定义外观：Id 不存在、或主题 / 强调色已被手改时，取消高亮（回到「自定义」）。
        var activeCustomId = (store.Settings.ActiveCustomPresetId ?? "").Trim();
        if (!string.Equals(store.Settings.ActiveCustomPresetId, activeCustomId, StringComparison.Ordinal))
        {
            store.Settings.ActiveCustomPresetId = activeCustomId;
            backgroundDirty = true;
        }
        if (activeCustomId.Length > 0)
        {
            var activeCustom = customPresets.FirstOrDefault(p => string.Equals(p.Id, activeCustomId, StringComparison.Ordinal));
            var customMatches = activeCustom is not null
                && string.Equals(ThemeService.ResolveEffective(store.Settings.Theme), activeCustom.Theme, StringComparison.Ordinal)
                && string.Equals(ThemeService.NormalizeAccentKey(store.Settings.AccentColor), activeCustom.AccentColor, StringComparison.Ordinal);
            if (!customMatches)
            {
                store.Settings.ActiveCustomPresetId = "";
                backgroundDirty = true;
            }
            else if (!string.Equals(store.Settings.AppearancePreset, "none", StringComparison.Ordinal))
            {
                store.Settings.AppearancePreset = "none";
                backgroundDirty = true;
            }
        }

        // 预设与当前主题 / 强调色不一致（例如用标题栏按钮快速切过主题）时回到「自定义」，
        // 避免预设卡片高亮着、实际配色却是另一套。
        var presetKey = ThemeService.NormalizePreset(store.Settings.AppearancePreset);
        if (!string.Equals(presetKey, "none", StringComparison.Ordinal))
        {
            var (presetTheme, presetAccent) = ThemeService.PresetThemeAccent(presetKey);
            var accentMatches = string.Equals((store.Settings.AccentColor ?? "").Trim(), presetAccent, StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(ThemeService.ResolveEffective(store.Settings.Theme), presetTheme, StringComparison.Ordinal)
                || !accentMatches)
            {
                store.Settings.AppearancePreset = "none";
                backgroundDirty = true;
            }
        }
        if (backgroundDirty)
        {
            store.Save();
            // 归一化可能改了风格 / 预设 / 面板色调：重新应用一次，避免窗口外观与保存值不一致。
            ThemeService.Apply(store.Settings.Theme, store.Settings.AccentColor);
        }

        // 自定义外观卡片：只在启动 / 新增 / 删除时重建，套用预设时只改 IsActive。
        RebuildCustomPresets();

        // 「启动」页的改动延迟落盘：记录一份已保存值快照，用于脏标记 / 放弃修改时还原。
        _startupSnapshot = StartupSnapshot.Capture(store.Settings);

        // 帮助页的卡片内容（搜索过滤基于这份数据）。
        if (IsHelp) RebuildHelpResults();

        ReloadJava();
    }

    // ---------- 分组 ----------
    /// <summary>当前设置子页 key（launch / download / appearance / data / help / about）。</summary>
    public string Sub => _sub;

    /// <summary>
    /// 切换设置子页（Shell 复用一个 SettingsView 实例，不再为每个子页各建一份可视树）。
    /// 用空属性名让 WPF 重新求值全部绑定：各分区的可见性与读配置的计算属性都会立即刷新。
    /// </summary>
    public void SwitchSub(string sub)
    {
        var normalized = string.IsNullOrWhiteSpace(sub) ? "launch" : sub;
        // 旧的 "community" 子页已合并进「下载」：未知/过期 key 一律回落到「启动」。
        if (normalized is not ("launch" or "download" or "appearance" or "data" or "help" or "about")) normalized = "launch";
        if (string.Equals(_sub, normalized, StringComparison.Ordinal)) return;
        _sub = normalized;
        OnPropertyChanged(string.Empty);
        // 帮助页卡片是懒构建的：从其它设置分区切进来时必须重建，否则会显示「0 个帮助主题」。
        if (IsHelp) RebuildHelpResults();
        // 回到「启动」页：把「已保存值」对齐到当前配置，避免把期间别处的改动误判成未保存修改。
        if (IsLaunch) SyncStartupSnapshotIfClean();
    }

    public bool IsLaunch => _sub == "launch";
    public bool IsDownload => _sub == "download";
    public bool IsAppearance => _sub == "appearance";
    public bool IsData => _sub == "data";
    public bool IsHelp => _sub == "help";
    public bool IsAbout => _sub == "about";

    public string Title => _sub switch
    {
        "launch" => "启动设置",
        "download" => "下载设置",
        "appearance" => "外观",
        "data" => "数据",
        "help" => "帮助",
        "about" => "关于",
        _ => "设置",
    };

    public string Subtitle => _sub switch
    {
        "launch" => "内存、Java、启动行为与参数，离开本页时会询问是否保存。",
        "download" => "下载源、速度、网络、资源平台与模组更新。",
        "appearance" => "外观预设、背景与面板、风格与主题、主页与动效、侧栏与游戏页入口。",
        "data" => "游戏目录、启动器数据，以及日志分析与清理。",
        "help" => "常见问题与使用指南。",
        "about" => "版本、运行环境、游玩统计与许可信息。",
        _ => "调整启动器行为。",
    };

    public string StatusText
    {
        get => _statusText;
        private set { if (Set(ref _statusText, value)) Notify(nameof(HasStatus)); }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    private void Save(string? message = null)
    {
        _store.Save();
        if (message is not null) StatusText = message;
        AppServices.NotifySettingsChanged();
    }

    // ---------- 「启动」页：未保存状态 / 离开时询问 ----------

    /// <summary>「启动」页是否有未保存的修改（离开确认与退出确认都据此显示）。</summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (!Set(ref _isDirty, value)) return;
            Notify(nameof(StartupStatusText));
        }
    }

    /// <summary>「启动」页底栏右侧的状态文案：未保存提示 / 最近一次保存时间。</summary>
    public string StartupStatusText => _isDirty
        ? "有未保存的修改"
        : _startupSavedAt is { } saved ? $"已保存 {saved:HH:mm:ss}" : "当前设置已保存";

    /// <summary>
    /// 「启动」页的属性改动只改内存，不写配置文件：只有离开页面 / 退出时选「保存」才落盘。
    /// 其它页面的属性仍然保持「改动立即保存」的旧行为。
    /// </summary>
    private void RefreshStartupDirty()
    {
        if (!IsLaunch) return;
        IsDirty = !_startupSnapshot.Matches(_store.Settings);
    }

    /// <summary>「启动」页的「保存」按钮：把手里的改动写入配置文件。</summary>
    public void SaveStartupSettings(bool notify = true)
    {
        _store.Save();
        _startupSavedAt = DateTime.Now;
        _startupSnapshot = StartupSnapshot.Capture(_store.Settings);
        IsDirty = false;
        Notify(nameof(StartupStatusText));
        StatusText = $"已保存 {_startupSavedAt:HH:mm:ss}";
        if (notify) AppServices.NotifySettingsChanged();
    }

    /// <summary>
    /// 放弃「启动」页未保存的修改：还原成上次保存时的值。
    /// <paramref name="persist"/> 用于「关闭主窗口」路径：MainWindow.OnClosing 会先存一次配置，
    /// 这时必须把还原后的值再写回文件，否则未保存的改动会随那次保存被意外提交。
    /// </summary>
    public void DiscardStartupChanges(bool persist = false)
    {
        if (!IsDirty) return;
        _startupSnapshot.ApplyTo(_store.Settings);
        _selectedJavaPath = _store.Settings.JavaPath ?? "";
        EnsureJavaOption(_selectedJavaPath);
        IsDirty = false;
        NotifyStartupProperties();
        if (persist) _store.Save();
    }

    /// <summary>
    /// 页面重新显示时把「已保存值」快照对齐到配置：例如 Java 下载窗口在后台改过 Java 路径。
    /// 只在没有未保存修改时同步，避免覆盖用户正在编辑的内容。
    /// </summary>
    public void SyncStartupSnapshotIfClean()
    {
        if (IsDirty) return;
        _startupSnapshot = StartupSnapshot.Capture(_store.Settings);
        var javaPath = _store.Settings.JavaPath ?? "";
        if (string.Equals(_selectedJavaPath, javaPath, StringComparison.Ordinal)) return;
        _selectedJavaPath = javaPath;
        EnsureJavaOption(javaPath);
        Notify(nameof(SelectedJavaPath));
    }

    /// <summary>下拉框里缺少这个 Java 路径时补一个「自定义」选项，避免还原后选中项显示空白。</summary>
    private void EnsureJavaOption(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (JavaOptions.Any(option => string.Equals(option.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        JavaOptions.Add(new JavaChoice { Label = $"自定义 · {PageUi.ShortPath(path, 30)}", Path = path });
    }

    /// <summary>「启动」页全部可绑定属性的统一刷新（放弃修改 / 还原后调用）。</summary>
    private void NotifyStartupProperties() => Notify(
        nameof(AutoMemory), nameof(MemoryEnabled), nameof(MemoryMb), nameof(MemoryText),
        nameof(SelectedJavaPath), nameof(JvmArgs), nameof(GameArgs),
        nameof(ShowInstanceRepair), nameof(CrashAnalysis),
        nameof(VersionIsolation), nameof(JvmPreset), nameof(CustomInfo),
        nameof(LauncherVisibility), nameof(CloseAfterLaunch), nameof(CloseToTray),
        nameof(ProcessPriority), nameof(GameWindowSize));

    /// <summary>「启动」页设置的已保存值快照：用于脏标记与「不保存」时还原。</summary>
    private sealed class StartupSnapshot
    {
        public static readonly StartupSnapshot Empty = new();

        public bool AutoMemory { get; init; }
        public int MemoryMb { get; init; }
        public string JavaPath { get; init; } = "";
        public string JvmArgs { get; init; } = "";
        public string GameArgs { get; init; } = "";
        public bool ShowInstanceRepair { get; init; }
        public bool CrashAnalysis { get; init; }
        public bool CloseAfterLaunch { get; init; }
        public string VersionIsolation { get; init; } = "";
        public string JvmPreset { get; init; } = "";
        public string CustomInfo { get; init; } = "";
        public string LauncherVisibility { get; init; } = "";
        public bool CloseToTray { get; init; }
        public string ProcessPriority { get; init; } = "";
        public string GameWindowSize { get; init; } = "";

        public static StartupSnapshot Capture(Settings settings) => new()
        {
            AutoMemory = settings.AutoMemory,
            MemoryMb = settings.MemoryMb,
            JavaPath = settings.JavaPath ?? "",
            JvmArgs = settings.JvmArgs ?? "",
            GameArgs = settings.GameArgs ?? "",
            ShowInstanceRepair = settings.ShowInstanceRepair,
            CrashAnalysis = settings.CrashAnalysis,
            CloseAfterLaunch = settings.CloseAfterLaunch,
            VersionIsolation = settings.VersionIsolation ?? "",
            JvmPreset = settings.JvmPreset ?? "",
            CustomInfo = settings.CustomInfo ?? "",
            LauncherVisibility = settings.LauncherVisibility ?? "",
            CloseToTray = settings.CloseToTray,
            ProcessPriority = settings.ProcessPriority ?? "",
            GameWindowSize = settings.GameWindowSize ?? "",
        };

        public bool Matches(Settings settings)
            => AutoMemory == settings.AutoMemory
               && MemoryMb == settings.MemoryMb
               && string.Equals(JavaPath, settings.JavaPath ?? "", StringComparison.Ordinal)
               && string.Equals(JvmArgs, settings.JvmArgs ?? "", StringComparison.Ordinal)
               && string.Equals(GameArgs, settings.GameArgs ?? "", StringComparison.Ordinal)
               && ShowInstanceRepair == settings.ShowInstanceRepair
               && CrashAnalysis == settings.CrashAnalysis
               && CloseAfterLaunch == settings.CloseAfterLaunch
               && string.Equals(VersionIsolation, settings.VersionIsolation ?? "", StringComparison.Ordinal)
               && string.Equals(JvmPreset, settings.JvmPreset ?? "", StringComparison.Ordinal)
               && string.Equals(CustomInfo, settings.CustomInfo ?? "", StringComparison.Ordinal)
               && string.Equals(LauncherVisibility, settings.LauncherVisibility ?? "", StringComparison.Ordinal)
               && CloseToTray == settings.CloseToTray
               && string.Equals(ProcessPriority, settings.ProcessPriority ?? "", StringComparison.Ordinal)
               && string.Equals(GameWindowSize, settings.GameWindowSize ?? "", StringComparison.Ordinal);

        public void ApplyTo(Settings settings)
        {
            settings.AutoMemory = AutoMemory;
            settings.MemoryMb = MemoryMb;
            settings.JavaPath = JavaPath;
            settings.JvmArgs = JvmArgs;
            settings.GameArgs = GameArgs;
            settings.ShowInstanceRepair = ShowInstanceRepair;
            settings.CrashAnalysis = CrashAnalysis;
            settings.CloseAfterLaunch = CloseAfterLaunch;
            settings.VersionIsolation = VersionIsolation;
            settings.JvmPreset = JvmPreset;
            settings.CustomInfo = CustomInfo;
            settings.LauncherVisibility = LauncherVisibility;
            settings.CloseToTray = CloseToTray;
            settings.ProcessPriority = ProcessPriority;
            settings.GameWindowSize = GameWindowSize;
        }
    }

    // ---------- 启动 ----------
    public double MemoryMb
    {
        get => _store.Settings.MemoryMb;
        set
        {
            var memory = (int)Math.Round(value);
            if (_store.Settings.MemoryMb == memory) return;
            _store.Settings.MemoryMb = memory;
            Notify(nameof(MemoryMb), nameof(MemoryText));
            RefreshStartupDirty();
        }
    }

    public string MemoryText => _store.Settings.AutoMemory
        ? $"自动 · {PageUi.MemoryText(PageUi.AutoMemoryMb())}"
        : PageUi.MemoryText(_store.Settings.MemoryMb);

    public bool AutoMemory
    {
        get => _store.Settings.AutoMemory;
        set
        {
            if (_store.Settings.AutoMemory == value) return;
            _store.Settings.AutoMemory = value;
            Notify(nameof(AutoMemory), nameof(MemoryEnabled), nameof(MemoryText));
            RefreshStartupDirty();
        }
    }

    public bool MemoryEnabled => !_store.Settings.AutoMemory;

    public ObservableCollection<JavaChoice> JavaOptions { get; } = new();

    public string SelectedJavaPath
    {
        get => _selectedJavaPath;
        set
        {
            if (value is null) return;
            if (!Set(ref _selectedJavaPath, value)) return;
            _store.Settings.JavaPath = value;
            RefreshStartupDirty();
        }
    }

    public string JvmArgs
    {
        get => _store.Settings.JvmArgs;
        set
        {
            if (_store.Settings.JvmArgs == value) return;
            _store.Settings.JvmArgs = value ?? "";
            Notify(nameof(JvmArgs));
            RefreshStartupDirty();
        }
    }

    public string GameArgs
    {
        get => _store.Settings.GameArgs;
        set
        {
            if (_store.Settings.GameArgs == value) return;
            _store.Settings.GameArgs = value ?? "";
            Notify(nameof(GameArgs));
            RefreshStartupDirty();
        }
    }

    public bool CloseAfterLaunch
    {
        get => _store.Settings.CloseAfterLaunch;
        set
        {
            if (_store.Settings.CloseAfterLaunch == value) return;
            _store.Settings.CloseAfterLaunch = value;
            // 与「启动器行为」保持一致，避免两个入口显示矛盾
            if (value)
            {
                _store.Settings.LauncherVisibility = "启动后退出";
                Notify(nameof(LauncherVisibility));
            }
            else if (string.Equals(_store.Settings.LauncherVisibility, "启动后退出", StringComparison.Ordinal))
            {
                _store.Settings.LauncherVisibility = "启动后保持不变";
                Notify(nameof(LauncherVisibility));
            }
            Notify(nameof(CloseAfterLaunch));
            RefreshStartupDirty();
        }
    }

    // ---------- 启动选项 ----------
    private static readonly string[] VersionIsolationItems = { "全部隔离", "不隔离", "按需隔离" };
    private static readonly string[] LauncherVisibilityItems = { "启动后保持不变", "启动后隐藏", "启动后退出" };
    private static readonly string[] ProcessPriorityItems = { "低", "中（平衡）", "高" };
    private static readonly string[] GameWindowSizeItems = { "默认", "1280x720", "1920x1080", "全屏" };
    private static readonly string[] JvmPresetItems = { "默认", "Aikar（性能优化）", "G1（低延迟）", "ZGC（大内存）", "兼容旧版" };
    private static readonly string[] AnimationSpeedItems = { "快", "正常", "慢" };
    /// <summary>主页「最近存档 / 最近服务器」可选的显示条数。</summary>
    private static readonly int[] HomeRecentLimitItems = { 3, 4, 6, 8 };

    public IReadOnlyList<string> VersionIsolationOptions => VersionIsolationItems;
    public IReadOnlyList<string> LauncherVisibilityOptions => LauncherVisibilityItems;
    public IReadOnlyList<string> ProcessPriorityOptions => ProcessPriorityItems;
    public IReadOnlyList<string> GameWindowSizeOptions => GameWindowSizeItems;
    public IReadOnlyList<string> JvmPresetOptions => JvmPresetItems;
    public IReadOnlyList<string> AnimationSpeedOptions => AnimationSpeedItems;
    public IReadOnlyList<int> HomeRecentLimitOptions => HomeRecentLimitItems;

    /// <summary>把配置值收敛到下拉框选项内，避免旧配置 / 手改 JSON 让下拉框显示空白。</summary>
    private static string Pick(string? value, IReadOnlyList<string> options, string fallback)
        => !string.IsNullOrWhiteSpace(value) && options.Contains(value) ? value : fallback;

    /// <summary>把主页最近内容条数收敛到 3 / 4 / 6 / 8，避免旧配置 / 手改 JSON 让下拉框空白或越界。</summary>
    private static int PickHomeRecentLimit(int value) => HomeRecentLimitItems.Contains(value) ? value : 4;

    /// <summary>版本隔离：每个版本使用独立的 .minecraft 目录（全部隔离）或共用。</summary>
    public string VersionIsolation
    {
        get => Pick(_store.Settings.VersionIsolation, VersionIsolationItems, "全部隔离");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_store.Settings.VersionIsolation == value) return;
            _store.Settings.VersionIsolation = value;
            Notify(nameof(VersionIsolation));
            RefreshStartupDirty();
        }
    }

    public string CustomInfo
    {
        get => _store.Settings.CustomInfo ?? "";
        set
        {
            var text = value ?? "";
            if (_store.Settings.CustomInfo == text) return;
            _store.Settings.CustomInfo = text;
            Notify(nameof(CustomInfo));
            RefreshStartupDirty();
        }
    }

    /// <summary>关闭主窗口时最小化到系统托盘。</summary>
    public bool CloseToTray
    {
        get => _store.Settings.CloseToTray;
        set
        {
            if (_store.Settings.CloseToTray == value) return;
            _store.Settings.CloseToTray = value;
            Notify(nameof(CloseToTray));
            RefreshStartupDirty();
        }
    }
    public string LauncherVisibility
    {
        get => Pick(_store.Settings.LauncherVisibility, LauncherVisibilityItems, "启动后保持不变");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_store.Settings.LauncherVisibility == value) return;
            _store.Settings.LauncherVisibility = value;
            var closes = string.Equals(value, "启动后退出", StringComparison.Ordinal);
            if (_store.Settings.CloseAfterLaunch != closes)
            {
                _store.Settings.CloseAfterLaunch = closes;
                Notify(nameof(CloseAfterLaunch));
            }
            Notify(nameof(LauncherVisibility));
            RefreshStartupDirty();
        }
    }

    public string ProcessPriority
    {
        get => Pick(_store.Settings.ProcessPriority, ProcessPriorityItems, "中（平衡）");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_store.Settings.ProcessPriority == value) return;
            _store.Settings.ProcessPriority = value;
            Notify(nameof(ProcessPriority));
            RefreshStartupDirty();
        }
    }

    public string GameWindowSize
    {
        get => Pick(_store.Settings.GameWindowSize, GameWindowSizeItems, "默认");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_store.Settings.GameWindowSize == value) return;
            _store.Settings.GameWindowSize = value;
            Notify(nameof(GameWindowSize));
            RefreshStartupDirty();
        }
    }

    /// <summary>JVM 参数预设（启动核心据此追加 GC 参数）。</summary>
    public string JvmPreset
    {
        get => Pick(_store.Settings.JvmPreset, JvmPresetItems, "默认");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_store.Settings.JvmPreset == value) return;
            _store.Settings.JvmPreset = value;
            Notify(nameof(JvmPreset));
            RefreshStartupDirty();
        }
    }

    /// <summary>异常退出时是否自动弹出崩溃分析窗口。</summary>
    public bool CrashAnalysis
    {
        get => _store.Settings.CrashAnalysis;
        set
        {
            if (_store.Settings.CrashAnalysis == value) return;
            _store.Settings.CrashAnalysis = value;
            Notify(nameof(CrashAnalysis));
            RefreshStartupDirty();
        }
    }

    public void ReloadJava(bool force = false)
    {
        var cached = AppServices.Java.Cached;
        if (cached is not null && !force)
        {
            ApplyJavaOptions(cached, force: false);
            return;
        }

        // 没有缓存 / 强制重测：先按已知结果填充，再把真正的检测放到后台，
        // 避免打开设置页时同步扫目录 + 启动 java.exe 把界面卡住数秒。
        ApplyJavaOptions(cached ?? Array.Empty<JavaRuntime>(), force: false);
        _ = LoadJavaAsync(force);
    }

    private async Task LoadJavaAsync(bool force)
    {
        try
        {
            var javas = await AppServices.Java.DetectAsync(force).ConfigureAwait(true);
            ApplyJavaOptions(javas, force);
        }
        catch (Exception ex)
        {
            AppServices.Log("检测 Java 失败：" + ex.Message);
        }
    }

    private void ApplyJavaOptions(IReadOnlyList<JavaRuntime> javas, bool force)
    {
        var previous = string.IsNullOrWhiteSpace(_selectedJavaPath) ? "" : _selectedJavaPath;
        JavaOptions.Clear();
        JavaOptions.Add(new JavaChoice { Label = "自动选择（推荐）", Path = "" });
        foreach (var java in javas)
        {
            JavaOptions.Add(new JavaChoice
            {
                Label = $"Java {java.Major} · {java.Vendor} · {java.Version}",
                Path = java.Path,
            });
        }
        if (previous.Length > 0 && JavaOptions.All(j => j.Path != previous))
        {
            JavaOptions.Add(new JavaChoice { Label = $"自定义 · {PageUi.ShortPath(previous, 30)}", Path = previous });
        }
        _selectedJavaPath = previous;
        Notify(nameof(SelectedJavaPath), nameof(JavaSummary));
        if (force) StatusText = JavaOptions.Count > 1 ? $"已检测到 {JavaOptions.Count - 1} 个 Java。" : "没有检测到 Java，请安装 JDK 8/17/21。";
    }

    public string JavaSummary
    {
        get
        {
            if (AppServices.Java.Cached is not { } cached) return "正在检测 Java…";
            return cached.Count == 0 ? "未检测到 Java" : $"检测到 {cached.Count} 个 Java";
        }
    }

    /// <summary>手动导入本地 Java（选择 java.exe 后验证并写入内存；启动页离开时选「保存」才落盘）。</summary>
    public void ImportJavaPath(string path)
    {
        var runtime = AppServices.Java.InspectExe(path);
        if (runtime is null)
        {
            StatusText = "无法识别该 java.exe，请选择 JDK/JRE 的 bin\\java.exe。";
            return;
        }

        _store.Settings.JavaPath = runtime.Path;
        _selectedJavaPath = runtime.Path;
        ReloadJava();
        if (JavaOptions.All(option => option.Path != runtime.Path))
        {
            JavaOptions.Add(new JavaChoice
            {
                Label = $"Java {runtime.Major} · {runtime.Vendor}（已导入）",
                Path = runtime.Path,
            });
        }
        _selectedJavaPath = runtime.Path;
        StatusText = $"已导入 Java {runtime.Major}（{runtime.Vendor}），点击「保存」后写入配置。";
        Notify(nameof(SelectedJavaPath), nameof(JavaSummary));
        RefreshStartupDirty();
    }

    /// <summary>Java 下载进度 / 结果文案（显示在「下载 Java」按钮下方）。</summary>
    public string JavaDownloadStatus
    {
        get => _javaDownloadStatus;
        set
        {
            if (!Set(ref _javaDownloadStatus, value ?? "")) return;
            Notify(nameof(HasJavaDownloadStatus));
        }
    }

    /// <summary>是否有一条 Java 下载状态需要显示（空串时隐藏状态行）。</summary>
    public bool HasJavaDownloadStatus => !string.IsNullOrWhiteSpace(_javaDownloadStatus);

    /// <summary>
    /// 从 Eclipse Adoptium 下载指定主版本的 Temurin JDK，解压到启动器数据目录下的 java 文件夹。
    /// 下载成功后刷新「使用的 Java」下拉列表并通知主窗口刷新 Java 显示；
    /// 下载失败只写日志 + 状态文案，不弹窗（用户可能连点多个版本，弹窗会叠在一起）。
    /// </summary>
    public async Task DownloadJavaAsync(int major)
    {
        if (_javaDownloadBusy) return;
        _javaDownloadBusy = true;
        JavaDownloadStatus = $"正在下载 Java {major}…";
        try
        {
            // Progress 在 UI 线程创建：安装器在后台线程报告进度时会自动切回 UI 线程更新绑定。
            var progress = new Progress<string>(text => JavaDownloadStatus = text);
            var runtime = await AppServices.JavaInstaller.InstallAsync(major, progress, CancellationToken.None);
            JavaDownloadStatus = $"Java {runtime.Major} 已安装：{runtime.Path}";
            ReloadJava(force: true);
            AppServices.NotifySettingsChanged();
        }
        catch (Exception ex)
        {
            JavaDownloadStatus = "下载 Java 失败：" + ex.Message;
            AppServices.Log("下载 Java 失败：" + ex);
        }
        finally
        {
            _javaDownloadBusy = false;
        }
    }

    /// <summary>打开启动器下载的 Java 存放目录（不存在时 PageUi.OpenFolder 会先创建）。</summary>
    public void OpenJavaDir() => PageUi.OpenFolder(JavaInstaller.JavaDir);

    /// <summary>启动器自更新清单地址（JSON），留空表示不检查更新。</summary>
    public string UpdateManifestUrl
    {
        get => _store.Settings.UpdateManifestUrl ?? "";
        set
        {
            var normalized = (value ?? "").Trim();
            if (string.Equals(_store.Settings.UpdateManifestUrl, normalized, StringComparison.Ordinal)) return;
            _store.Settings.UpdateManifestUrl = normalized;
            Save(string.IsNullOrWhiteSpace(normalized) ? "已清空更新清单地址。" : "已保存更新清单地址。");
            Notify(nameof(UpdateManifestUrl));
        }
    }

    // ---------- 下载 ----------
    private static readonly string[] DownloadSourceLabels = { "仅官方", "仅镜像", "优先官方，慢时换镜像" };
    private static readonly string[] VersionListSourceItems = { "仅官方", "仅镜像", "优先官方，慢时换镜像" };
    private static readonly string[] ResourcePlatformItems = { "全部", "Modrinth", "CurseForge" };
    private static readonly string[] ModUpdateChannelItems = { "仅正式版", "含测试版", "全部" };
    private static readonly string[] ProxyModeItems = { AppServices.ProxyModeSystem, AppServices.ProxyModeNone, AppServices.ProxyModeHttp };

    /// <summary>把 DownloadSource 收敛成 official / bmclapi / auto 三者之一（同时兼容误存文案的旧配置）。</summary>
    private static string NormalizeDownloadSource(string? source)
    {
        var text = (source ?? "").Trim();
        if (text.Equals("bmclapi", StringComparison.OrdinalIgnoreCase) || text is "仅镜像" or "BMCLAPI 镜像")
        {
            return "bmclapi";
        }
        if (text.Equals("official", StringComparison.OrdinalIgnoreCase) || text is "仅官方" or "官方源")
        {
            return "official";
        }
        return "auto";
    }

    private string DownloadSourceCode => NormalizeDownloadSource(_store.Settings.DownloadSource);

    /// <summary>下载源代码 ↔ 旧文案（FileDownloadSource 仅用于兼容旧配置与其它页面）。</summary>
    private static string SourceToLabel(string? source) => NormalizeDownloadSource(source) switch
    {
        "bmclapi" => "仅镜像",
        "official" => "仅官方",
        _ => "优先官方，慢时换镜像",
    };

    private static string LabelToSource(string? label) => label switch
    {
        "仅镜像" => "bmclapi",
        "仅官方" => "official",
        _ => "auto",
    };

    /// <summary>下载源代码 → 分段按钮上的中文名。</summary>
    private static string SourceName(string code) => NormalizeDownloadSource(code) switch
    {
        "bmclapi" => "BMCLAPI 镜像",
        "official" => "官方源",
        _ => "优先官方",
    };

    private void SetDownloadSource(string code, bool selected)
    {
        if (!selected) return;
        if (string.Equals(DownloadSourceCode, code, StringComparison.Ordinal)) return;
        _store.Settings.DownloadSource = code;
        _store.Settings.FileDownloadSource = SourceToLabel(code); // 旧字段保持同步
        Save($"下载源已设为「{SourceName(code)}」。");
        Notify(nameof(DownloadSourceOfficial), nameof(DownloadSourceMirror), nameof(DownloadSourceAuto),
            nameof(DownloadSourceText), nameof(FileDownloadSource));
    }

    /// <summary>文件下载源：官方源（直连）。</summary>
    public bool DownloadSourceOfficial
    {
        get => DownloadSourceCode == "official";
        set => SetDownloadSource("official", value);
    }

    /// <summary>文件下载源：BMCLAPI 镜像。</summary>
    public bool DownloadSourceMirror
    {
        get => DownloadSourceCode == "bmclapi";
        set => SetDownloadSource("bmclapi", value);
    }

    /// <summary>文件下载源：优先官方，失败后自动换镜像。</summary>
    public bool DownloadSourceAuto
    {
        get => DownloadSourceCode == "auto";
        set => SetDownloadSource("auto", value);
    }

    /// <summary>当前下载源文案（状态 / 说明用）。</summary>
    public string DownloadSourceText => SourceName(DownloadSourceCode);

    /// <summary>文件下载源：存入 FileDownloadSource，并同步真正生效的 DownloadSource。</summary>
    public string FileDownloadSource
    {
        get => SourceToLabel(_store.Settings.DownloadSource);
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !DownloadSourceLabels.Contains(value)) return;
            var source = LabelToSource(value);
            if (_store.Settings.FileDownloadSource == value && _store.Settings.DownloadSource == source) return;
            _store.Settings.FileDownloadSource = value;
            _store.Settings.DownloadSource = source;
            Save($"文件下载源已设为「{value}」。");
            Notify(nameof(FileDownloadSource), nameof(DownloadSourceOfficial), nameof(DownloadSourceMirror),
                nameof(DownloadSourceAuto), nameof(DownloadSourceText));
        }
    }

    /// <summary>版本列表源（版本清单与版本 JSON 的线路），独立于文件下载源。</summary>
    public string VersionListSource
    {
        get => Pick(_store.Settings.VersionListSource, VersionListSourceItems, "优先官方，慢时换镜像");
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !VersionListSourceItems.Contains(value)) return;
            if (_store.Settings.VersionListSource == value) return;
            _store.Settings.VersionListSource = value;
            Save($"版本列表源已设为「{value}」。");
            Notify(nameof(VersionListSource), nameof(VersionListSourceOfficial), nameof(VersionListSourceMirror),
                nameof(VersionListSourceAuto));
        }
    }

    public bool VersionListSourceOfficial
    {
        get => VersionListSource == "仅官方";
        set { if (value) VersionListSource = "仅官方"; }
    }

    public bool VersionListSourceMirror
    {
        get => VersionListSource == "仅镜像";
        set { if (value) VersionListSource = "仅镜像"; }
    }

    public bool VersionListSourceAuto
    {
        get => VersionListSource == "优先官方，慢时换镜像";
        set { if (value) VersionListSource = "优先官方，慢时换镜像"; }
    }

    // ---------- 资源平台 ----------
    /// <summary>资源页默认平台：全部 / Modrinth / CurseForge（资源页打开时读取，页面内切换不写回）。</summary>
    public string ResourcePlatform
    {
        get => Pick(_store.Settings.ResourcePlatform, ResourcePlatformItems, "全部");
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !ResourcePlatformItems.Contains(value)) return;
            if (string.Equals(_store.Settings.ResourcePlatform, value, StringComparison.Ordinal)) return;
            _store.Settings.ResourcePlatform = value;
            Save($"资源平台已设为「{value}」。");
            Notify(nameof(ResourcePlatform), nameof(ResourcePlatformAll), nameof(ResourcePlatformModrinth),
                nameof(ResourcePlatformCurseForge));
        }
    }

    public bool ResourcePlatformAll
    {
        get => ResourcePlatform == "全部";
        set { if (value) ResourcePlatform = "全部"; }
    }

    public bool ResourcePlatformModrinth
    {
        get => ResourcePlatform == "Modrinth";
        set { if (value) ResourcePlatform = "Modrinth"; }
    }

    public bool ResourcePlatformCurseForge
    {
        get => ResourcePlatform == "CurseForge";
        set { if (value) ResourcePlatform = "CurseForge"; }
    }

    // ---------- 模组更新 ----------
    /// <summary>打开版本时自动检查模组更新（每天最多一次）。默认关闭，开启前提示模组冲突风险。</summary>
    public bool AutoCheckModUpdates
    {
        get => _store.Settings.AutoCheckModUpdates;
        set
        {
            if (_store.Settings.AutoCheckModUpdates == value) return;

            // 开启前提示风险：自动更新 / 升级模组可能覆盖旧文件、引发冲突，用户取消时保持关闭。
            if (value && !MessageDialog.Confirm(Application.Current?.MainWindow,
                    "开启自动检查模组更新",
                    "开启后启动器会在打开版本时每天检查一次 Modrinth 更新。" +
                    "自动更新/升级模组可能带来模组冲突、前置不匹配或存档不兼容风险，建议开启前先备份版本。是否开启？",
                    "开启", "取消"))
            {
                // 绑定是 TwoWay：通知一次让开关回到关闭状态（不写配置）。
                OnPropertyChanged(nameof(AutoCheckModUpdates));
                StatusText = "已取消开启自动检查模组更新。";
                return;
            }

            _store.Settings.AutoCheckModUpdates = value;
            if (value) _store.Settings.AutoCheckModUpdatesConfigured = true;
            Save(value ? "已开启自动检查模组更新（每天一次）。" : "已关闭自动检查模组更新。");
            Notify(nameof(AutoCheckModUpdates));
        }
    }

    /// <summary>模组更新通道：仅正式版 / 含测试版 / 全部。</summary>
    public string ModUpdateChannel
    {
        get => Pick(_store.Settings.ModUpdateChannel, ModUpdateChannelItems, "仅正式版");
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !ModUpdateChannelItems.Contains(value)) return;
            if (string.Equals(_store.Settings.ModUpdateChannel, value, StringComparison.Ordinal)) return;
            _store.Settings.ModUpdateChannel = value;
            Save($"模组更新通道已设为「{value}」。");
            Notify(nameof(ModUpdateChannel), nameof(ModUpdateChannelRelease), nameof(ModUpdateChannelBeta),
                nameof(ModUpdateChannelAll));
        }
    }

    public bool ModUpdateChannelRelease
    {
        get => ModUpdateChannel == "仅正式版";
        set { if (value) ModUpdateChannel = "仅正式版"; }
    }

    public bool ModUpdateChannelBeta
    {
        get => ModUpdateChannel == "含测试版";
        set { if (value) ModUpdateChannel = "含测试版"; }
    }

    public bool ModUpdateChannelAll
    {
        get => ModUpdateChannel == "全部";
        set { if (value) ModUpdateChannel = "全部"; }
    }

    /// <summary>上次自动检查模组更新的时间（来自版本页的后台检查）。</summary>
    public string LastModUpdateCheckText
    {
        get
        {
            var stamp = _store.Settings.LastModUpdateCheck;
            if (stamp <= 0) return "尚未自动检查过模组更新。";
            try
            {
                var local = DateTimeOffset.FromUnixTimeMilliseconds(stamp).ToLocalTime();
                return $"上次自动检查：{local:yyyy-MM-dd HH:mm}";
            }
            catch
            {
                return "尚未自动检查过模组更新。";
            }
        }
    }

    // ---------- 速度 ----------
    /// <summary>下载限速（KB/s），0 表示不限速；滑块拖动结束后写设置并立即生效。</summary>
    public double SpeedLimitKb
    {
        get => _store.Settings.SpeedLimitKb;
        set
        {
            var limit = Math.Clamp((int)Math.Round(value), 0, 102400);
            if (_store.Settings.SpeedLimitKb == limit) return;
            _store.Settings.SpeedLimitKb = limit;
            Save(limit <= 0 ? "已取消下载限速。" : $"下载限速已设为 {limit} KB/s。");
            Notify(nameof(SpeedLimitKb), nameof(SpeedLimitText));
        }
    }

    /// <summary>限速文案：0 显示「不限」。</summary>
    public string SpeedLimitText =>
        _store.Settings.SpeedLimitKb <= 0 ? "不限" : $"{_store.Settings.SpeedLimitKb} KB/s";

    /// <summary>同时下载的文件数（1 - 64）。</summary>
    public double MaxConcurrent
    {
        get => _store.Settings.MaxConcurrent;
        set
        {
            var concurrent = Math.Clamp((int)Math.Round(value), 1, 64);
            if (_store.Settings.MaxConcurrent == concurrent) return;
            _store.Settings.MaxConcurrent = concurrent;
            Save($"同时连接数已设为 {concurrent}。");
            Notify(nameof(MaxConcurrent), nameof(MaxConcurrentText));
        }
    }

    public string MaxConcurrentText => $"{Math.Clamp(_store.Settings.MaxConcurrent, 1, 64)} 个";

    // ---------- 网络 ----------
    /// <summary>网络代理：跟随系统 / 不使用 / HTTP 代理；保存后立即应用（新连接生效）。</summary>
    public string ProxyMode
    {
        get => Pick(_store.Settings.ProxyMode, ProxyModeItems, AppServices.ProxyModeSystem);
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !ProxyModeItems.Contains(value)) return;
            if (string.Equals(_store.Settings.ProxyMode, value, StringComparison.Ordinal)) return;
            _store.Settings.ProxyMode = value;
            Save(value switch
            {
                AppServices.ProxyModeNone => "已改为直连（不使用代理），重启启动器后对全部请求生效。",
                AppServices.ProxyModeHttp => "已改为 HTTP 代理，可在下方填写代理地址；重启启动器后对全部请求生效。",
                _ => "已改为跟随系统代理，重启启动器后对全部请求生效。",
            });
            Notify(nameof(ProxyMode), nameof(ProxyModeSystem), nameof(ProxyModeNone), nameof(ProxyModeHttp),
                nameof(ProxyUrlEnabled), nameof(ProxyStatusText), nameof(CanTestProxy));
        }
    }

    public bool ProxyModeSystem
    {
        get => ProxyMode == AppServices.ProxyModeSystem;
        set { if (value) ProxyMode = AppServices.ProxyModeSystem; }
    }

    public bool ProxyModeNone
    {
        get => ProxyMode == AppServices.ProxyModeNone;
        set { if (value) ProxyMode = AppServices.ProxyModeNone; }
    }

    public bool ProxyModeHttp
    {
        get => ProxyMode == AppServices.ProxyModeHttp;
        set { if (value) ProxyMode = AppServices.ProxyModeHttp; }
    }

    /// <summary>只有「HTTP 代理」时才显示代理地址输入框。</summary>
    public bool ProxyUrlEnabled => ProxyMode == AppServices.ProxyModeHttp;

    /// <summary>HTTP 代理地址（例如 http://127.0.0.1:7890）；保存前校验，非法值回退显示已保存的值。</summary>
    public string ProxyUrl
    {
        get => _store.Settings.ProxyUrl ?? "";
        set
        {
            var text = (value ?? "").Trim();
            if (text.Length > 0 && !AppServices.TryParseProxyUrl(text, out _))
            {
                StatusText = "代理地址格式应为 http://主机:端口，例如 http://127.0.0.1:7890。";
                OnPropertyChanged(nameof(ProxyUrl)); // 还原成已保存的值
                return;
            }
            if (string.Equals(_store.Settings.ProxyUrl, text, StringComparison.Ordinal)) return;
            _store.Settings.ProxyUrl = text;
            Save(text.Length == 0 ? "已清除代理地址。" : $"代理地址已设为 {text}，重启启动器后对全部请求生效。");
            Notify(nameof(ProxyUrl), nameof(ProxyStatusText), nameof(CanTestProxy));
        }
    }

    /// <summary>当前真实生效的代理说明（跟随系统时会显示系统代理地址）。</summary>
    public string ProxyStatusText => "当前：" + AppServices.DescribeProxy(_store.Settings.ProxyMode, _store.Settings.ProxyUrl);

    private bool _isTestingProxy;

    public bool IsTestingProxy
    {
        get => _isTestingProxy;
        private set
        {
            if (!Set(ref _isTestingProxy, value)) return;
            Notify(nameof(ProxyTestButtonText), nameof(CanTestProxy));
        }
    }

    public string ProxyTestButtonText => IsTestingProxy ? "测试中…" : "测试代理";

    public bool CanTestProxy => ProxyUrlEnabled && !IsTestingProxy;

    /// <summary>用当前填写的地址做一次真实请求，验证代理是否连通（结果写在页面右上角的提示胶囊）。</summary>
    public async Task TestProxyAsync()
    {
        if (!ProxyUrlEnabled)
        {
            StatusText = "只有「HTTP 代理」模式才需要测试代理。";
            return;
        }
        if (IsTestingProxy) return;
        IsTestingProxy = true;
        StatusText = "正在通过代理访问 Modrinth…";
        try
        {
            var (ok, message) = await AppServices.TestProxyAsync(_store.Settings.ProxyUrl);
            StatusText = message;
            AppServices.Log((ok ? "代理测试通过：" : "代理测试失败：") + message);
        }
        catch (Exception ex)
        {
            StatusText = "代理测试失败：" + ex.Message;
            AppServices.Log(StatusText);
        }
        finally
        {
            IsTestingProxy = false;
        }
    }

    public bool VerifyFiles
    {
        get => _store.Settings.VerifyFiles;
        set
        {
            if (_store.Settings.VerifyFiles == value) return;
            _store.Settings.VerifyFiles = value;
            Save(value ? "下载后校验文件 SHA1。" : "已关闭文件校验。");
            OnPropertyChanged();
        }
    }

    public bool ShowSnapshots
    {
        get => _store.Settings.ShowSnapshots;
        set
        {
            if (_store.Settings.ShowSnapshots == value) return;
            _store.Settings.ShowSnapshots = value;
            Save(value ? "下载页会显示快照版本。" : "下载页只显示正式版。");
            OnPropertyChanged();
        }
    }

    /// <summary>版本列表里是否显示「修复」按钮（只对需要修复的版本生效）。</summary>
    public bool ShowInstanceRepair
    {
        get => _store.Settings.ShowInstanceRepair;
        set
        {
            if (_store.Settings.ShowInstanceRepair == value) return;
            _store.Settings.ShowInstanceRepair = value;
            Notify(nameof(ShowInstanceRepair));
            RefreshStartupDirty();
        }
    }

    // ---------- 侧栏 / 游戏页入口（不再属于主页设置） ----------
    /// <summary>
    /// 「游戏」分组里单人存档 / 服务器列表 / 联机入口的显示开关。
    /// 字段名沿用旧名 ShowHome*（历史原因），实际控制的是游戏页入口，与主页模块无关。
    /// </summary>
    public bool ShowHomeSaves
    {
        get => _store.Settings.ShowHomeSaves;
        set => SetGamePageEntry(value, v => _store.Settings.ShowHomeSaves = v, "单人存档", nameof(ShowHomeSaves));
    }

    public bool ShowHomeServers
    {
        get => _store.Settings.ShowHomeServers;
        set => SetGamePageEntry(value, v => _store.Settings.ShowHomeServers = v, "服务器列表", nameof(ShowHomeServers));
    }

    public bool ShowHomeJoin
    {
        get => _store.Settings.ShowHomeJoin;
        set => SetGamePageEntry(value, v => _store.Settings.ShowHomeJoin = v, "联机", nameof(ShowHomeJoin));
    }

    private void SetGamePageEntry(bool value, Action<bool> setter, string label, string propertyName)
    {
        setter(value);
        _store.Save();
        StatusText = value ? $"侧栏游戏页已显示「{label}」入口，立即生效。" : $"侧栏游戏页已隐藏「{label}」入口，立即生效。";
        // 通知主窗口刷新侧栏 / 子菜单：游戏页入口开关立即生效，不需要重启启动器。
        AppServices.NotifySettingsChanged();
        OnPropertyChanged(propertyName);
    }

    // ---------- 主页布局（外观页「主页与动效」卡片） ----------

    /// <summary>主页问候语：显示为「问候语，账户名」；留空则主页不显示问候语（标题回退为「主页」）。</summary>
    public string HomeGreeting
    {
        get => _store.Settings.HomeGreeting ?? "";
        set
        {
            var text = (value ?? "").Trim();
            if (string.Equals(_store.Settings.HomeGreeting, text, StringComparison.Ordinal)) return;
            _store.Settings.HomeGreeting = text;
            Save(string.IsNullOrEmpty(text) ? "已清空主页问候语，主页标题显示「主页」。" : $"主页问候语已设为「{text}」。");
            Notify(nameof(HomeGreeting), nameof(HomeGreetingPreview));
        }
    }

    /// <summary>问候语在实际主页上的预览（拼接当前账户名）。</summary>
    public string HomeGreetingPreview
    {
        get
        {
            var greeting = (_store.Settings.HomeGreeting ?? "").Trim();
            if (greeting.Length == 0) return "问候语已清空：主页标题显示「主页」。";
            var account = _store.ActiveAccount?.Name;
            return string.IsNullOrWhiteSpace(account) ? $"主页预览：{greeting}" : $"主页预览：{greeting}，{account}";
        }
    }

    /// <summary>Hero 启动区（当前版本信息 + 启动按钮）；关掉后整个 Hero 卡片不渲染。</summary>
    public bool HomeShowHero
    {
        get => _store.Settings.HomeShowHero;
        set
        {
            if (_store.Settings.HomeShowHero == value) return;
            _store.Settings.HomeShowHero = value;
            // 旧版「当前版本」「启动游戏」两个开关同步跟随，保证旧配置 / 降级读取时不会出现两边不一致。
            _store.Settings.HomeShowCurrentInstance = value;
            _store.Settings.HomeShowLaunchCard = value;
            Save(value ? "主页已显示「Hero 启动区」模块。" : "主页已隐藏「Hero 启动区」模块。");
            Notify(nameof(HomeShowHero), nameof(HomeGreetingPreview));
        }
    }

    /// <summary>统计条：总游玩时长 / 本周游玩 / 启动次数 / 已安装版本。</summary>
    public bool HomeShowStats
    {
        get => _store.Settings.HomeShowStats;
        set => SetHomeModule(_store.Settings.HomeShowStats, value,
            v => _store.Settings.HomeShowStats = v, "统计条", nameof(HomeShowStats));
    }

    public bool HomeShowRecentSaves
    {
        get => _store.Settings.HomeShowRecentSaves;
        set => SetHomeModule(_store.Settings.HomeShowRecentSaves, value,
            v => _store.Settings.HomeShowRecentSaves = v, "最近存档", nameof(HomeShowRecentSaves));
    }

    public bool HomeShowRecentServers
    {
        get => _store.Settings.HomeShowRecentServers;
        set => SetHomeModule(_store.Settings.HomeShowRecentServers, value,
            v => _store.Settings.HomeShowRecentServers = v, "最近服务器", nameof(HomeShowRecentServers));
    }

    public bool HomeShowRecentInstances
    {
        get => _store.Settings.HomeShowRecentInstances;
        set => SetHomeModule(_store.Settings.HomeShowRecentInstances, value,
            v => _store.Settings.HomeShowRecentInstances = v, "最近版本", nameof(HomeShowRecentInstances));
    }

    private void SetHomeModule(bool current, bool value, Action<bool> setter, string label, string propertyName)
    {
        if (current == value) return;
        setter(value);
        Save(value ? $"主页已显示「{label}」模块。" : $"主页已隐藏「{label}」模块。");
        Notify(propertyName, nameof(HomeGreetingPreview));
    }

    /// <summary>「最近打开的单人游戏」卡片最多显示条数（3 / 4 / 6 / 8）。</summary>
    public int HomeRecentSavesLimit
    {
        get => PickHomeRecentLimit(_store.Settings.HomeRecentSavesLimit);
        set
        {
            // 下拉框初始化等时刻可能推来不在选项内的值：直接忽略，避免把已保存条数重置成默认值。
            if (!HomeRecentLimitItems.Contains(value)) return;
            if (_store.Settings.HomeRecentSavesLimit == value) return;
            _store.Settings.HomeRecentSavesLimit = value;
            Save($"最近存档最多显示 {value} 条。");
            Notify(nameof(HomeRecentSavesLimit));
        }
    }

    /// <summary>「最近服务器」卡片最多显示条数（3 / 4 / 6 / 8）。</summary>
    public int HomeRecentServersLimit
    {
        get => PickHomeRecentLimit(_store.Settings.HomeRecentServersLimit);
        set
        {
            // 下拉框初始化等时刻可能推来不在选项内的值：直接忽略，避免把已保存条数重置成默认值。
            if (!HomeRecentLimitItems.Contains(value)) return;
            if (_store.Settings.HomeRecentServersLimit == value) return;
            _store.Settings.HomeRecentServersLimit = value;
            Save($"最近服务器最多显示 {value} 条。");
            Notify(nameof(HomeRecentServersLimit));
        }
    }

    /// <summary>「恢复默认主页」：问候语、Hero 启动区、全部模块开关与最近内容条数回到默认值。</summary>
    public void ResetHomeLayout()
    {
        var settings = _store.Settings;
        settings.HomeGreeting = "你好";
        settings.HomeShowHero = true;
        settings.HomeShowStats = true;
        settings.HomeShowRecentSaves = true;
        settings.HomeShowRecentServers = true;
        settings.HomeShowRecentInstances = true;
        settings.HomeRecentSavesLimit = 4;
        settings.HomeRecentServersLimit = 4;
        // 旧版 Hero 开关一并恢复默认，保证旧配置 / 降级场景不会残留关闭状态。
        settings.HomeShowCurrentInstance = true;
        settings.HomeShowLaunchCard = true;
        settings.HomeHeroMigrated = true;
        Save("主页布局已恢复默认。");
        Notify(
            nameof(HomeGreeting), nameof(HomeGreetingPreview), nameof(HomeShowHero), nameof(HomeShowStats),
            nameof(HomeShowRecentSaves), nameof(HomeShowRecentServers), nameof(HomeShowRecentInstances),
            nameof(HomeRecentSavesLimit), nameof(HomeRecentServersLimit));
    }

    // ---------- 功能隐藏 ----------
    /// <summary>
    /// 隐藏侧栏导航里的「游戏」入口（字段名沿用旧名 HideNavInstances）。
    /// 保存后通知主窗口调用 ShellViewModel.RefreshNav()，立即反映到侧栏导航（无需重启）。
    /// </summary>
    public bool HideNavInstances
    {
        get => _store.Settings.HideNavInstances;
        set => SetNavHidden(value, () => _store.Settings.HideNavInstances,
            v => _store.Settings.HideNavInstances = v, "游戏", nameof(HideNavInstances));
    }

    /// <summary>隐藏侧栏导航里的「下载」入口。</summary>
    public bool HideNavDownload
    {
        get => _store.Settings.HideNavDownload;
        set => SetNavHidden(value, () => _store.Settings.HideNavDownload,
            v => _store.Settings.HideNavDownload = v, "下载", nameof(HideNavDownload));
    }

    /// <summary>隐藏侧栏导航里的「账户」入口。</summary>
    public bool HideNavAccounts
    {
        get => _store.Settings.HideNavAccounts;
        set => SetNavHidden(value, () => _store.Settings.HideNavAccounts,
            v => _store.Settings.HideNavAccounts = v, "账户", nameof(HideNavAccounts));
    }

    private void SetNavHidden(bool value, Func<bool> getter, Action<bool> setter, string label, string propertyName)
    {
        if (getter() == value) return;
        setter(value);
        _store.Save();
        StatusText = value
            ? $"已隐藏侧栏「{label}」入口，立即生效。"
            : $"已显示侧栏「{label}」入口，立即生效。";
        // 通知主窗口调用 ShellViewModel.RefreshNav()：隐藏 / 显示入口立即生效，不需要重启启动器。
        AppServices.NotifySettingsChanged();
        OnPropertyChanged(propertyName);
    }

    // ---------- 界面动画 ----------
    /// <summary>是否启用页面切换 / 入场动画。</summary>
    public bool AnimationsEnabled
    {
        get => _store.Settings.AnimationsEnabled;
        set
        {
            if (_store.Settings.AnimationsEnabled == value) return;
            _store.Settings.AnimationsEnabled = value;
            Save(value ? "已开启界面动画。" : "已关闭界面动画。");
            Notify(nameof(AnimationsEnabled), nameof(AnimationSpeedEnabled));
        }
    }

    public bool AnimationSpeedEnabled => _store.Settings.AnimationsEnabled;

    public string AnimationSpeed
    {
        get => Pick(_store.Settings.AnimationSpeed, AnimationSpeedItems, "正常");
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_store.Settings.AnimationSpeed == value) return;
            _store.Settings.AnimationSpeed = value;
            Save($"动画速度已设为「{value}」。");
            OnPropertyChanged();
        }
    }


    /// <summary>CurseForge 官方 API Key；留空时资源页的 CurseForge 来源不可用。</summary>
    public string CurseForgeApiKey
    {
        get => _store.Settings.CurseForgeApiKey ?? "";
        set
        {
            var key = (value ?? "").Trim();
            if (_store.Settings.CurseForgeApiKey == key) return;
            _store.Settings.CurseForgeApiKey = key;
            Save(string.IsNullOrEmpty(key)
                ? "已清除 CurseForge API Key。"
                : "CurseForge API Key 已保存。");
            OnPropertyChanged();
            Notify(nameof(CurseForgeKeyState));
        }
    }

    public string CurseForgeKeyState => string.IsNullOrWhiteSpace(_store.Settings.CurseForgeApiKey)
        ? "未配置：资源页只能使用 Modrinth"
        : "已配置：资源页可选择 CurseForge 来源";

    // ---------- 外观 ----------
    public bool ThemeLight
    {
        get => _store.Settings.Theme == "light";
        set { if (value) SetTheme("light", "已切换到浅色主题。"); }
    }

    public bool ThemeDark
    {
        get => _store.Settings.Theme == "dark";
        set { if (value) SetTheme("dark", "已切换到深色主题。"); }
    }

    public bool ThemeSystem
    {
        get => _store.Settings.Theme == "system";
        set { if (value) SetTheme("system", "已切换到跟随系统主题。"); }
    }

    private void SetTheme(string theme, string message)
    {
        if (_store.Settings.Theme == theme) return;
        _store.Settings.Theme = theme;
        // 手动切换主题表示不再完整套用预设，预设卡片回到「自定义」。
        ClearPreset();
        ThemeService.Apply(theme, _store.Settings.AccentColor);
        Save(message);
        NotifyAppearance();
    }

    public string ThemeLabel
    {
        get
        {
            if (_store.Settings.Theme == "dark") return "深色";
            if (_store.Settings.Theme == "system")
            {
                var effective = ThemeService.Current == "dark" ? "深色" : "浅色";
                return $"跟随系统（当前{effective}）";
            }
            return "浅色";
        }
    }

    public IReadOnlyList<string> AccentOptions => ThemeService.AccentOptions.Select(option => option.Label).ToList();

    public string AccentColor
    {
        get => ThemeService.AccentLabelOf(_store.Settings.AccentColor);
        set
        {
            var key = ThemeService.AccentKeyOf(value);
            if (string.Equals(_store.Settings.AccentColor, key, StringComparison.OrdinalIgnoreCase)) return;
            _store.Settings.AccentColor = key;
            ClearPreset();
            ThemeService.Apply(_store.Settings.Theme, key);
            Save($"强调色已设为「{value}」。");
            NotifyAppearance();
        }
    }

    // ---------- 界面风格 ----------
    private string UiStyleKey => ThemeService.NormalizeStyle(_store.Settings.UiStyle);

    public bool StyleGlass
    {
        get => UiStyleKey == "glass";
        set { if (value) SetUiStyle("glass", "已切换为液态玻璃风格。"); }
    }

    public bool StyleFlat
    {
        get => UiStyleKey == "flat";
        set { if (value) SetUiStyle("flat", "已切换为扁平风格。"); }
    }

    public string UiStyleLabel => ThemeService.StyleLabelOf(_store.Settings.UiStyle);

    /// <summary>当前是否为玻璃风格（与 <see cref="StyleGlass"/> 同义，供状态 / 自检读取）。</summary>
    public bool IsGlassStyle => UiStyleKey == "glass";

    /// <summary>扁平风格下面板是不透明卡片，不透视背景图，因此面板不透明度 / 背景效果不生效。</summary>
    public bool IsFlatStyle => UiStyleKey == "flat";

    public bool PanelStyleEnabled => !IsFlatStyle;

    private void SetUiStyle(string style, string message)
    {
        var normalizedStyle = ThemeService.NormalizeStyle(style);
        if (string.Equals(UiStyleKey, normalizedStyle, StringComparison.Ordinal)) return;
        _store.Settings.UiStyle = normalizedStyle;
        // 简约风格与内置预设不共存：从「默认 / 原野 / 暮色 / 夜幕」切到简约时，外观同步改为「自定义」，
        // 避免出现「当前外观：默认」却使用简约风格；切回玻璃时保持自定义（不会自动恢复内置预设）。
        var presetAfter = ThemeService.NormalizePresetForStyle(normalizedStyle, _store.Settings.AppearancePreset);
        var presetChanged = false;
        if (!string.Equals(_store.Settings.AppearancePreset, presetAfter, StringComparison.Ordinal))
        {
            _store.Settings.AppearancePreset = presetAfter;
            presetChanged = true;
        }
        ThemeService.Apply(_store.Settings.Theme, _store.Settings.AccentColor);
        Save(presetChanged ? "已切换为简约风格；当前外观已同步改为「自定义」。" : message);
        NotifyAppearance();
    }

    // ---------- 外观预设（原野 / 暮色 / 夜幕） ----------
    private string PresetKey => ThemeService.NormalizePreset(_store.Settings.AppearancePreset);


    public bool PresetField
    {
        get => PresetKey == "field";
        set { if (value) ApplyPreset("field"); }
    }

    public bool PresetFresh
    {
        get => PresetKey == "fresh";
        set { if (value) ApplyPreset("fresh"); }
    }

    public bool PresetDusk
    {
        get => PresetKey == "dusk";
        set { if (value) ApplyPreset("dusk"); }
    }

    public bool PresetNight
    {
        get => PresetKey == "night";
        set { if (value) ApplyPreset("night"); }
    }

    public string PresetLabel
    {
        get
        {
            var custom = ActiveCustomPreset;
            return custom is not null && !string.IsNullOrWhiteSpace(custom.Name)
                ? custom.Name
                : ThemeService.PresetLabelOf(_store.Settings.AppearancePreset);
        }
    }

    /// <summary>当前生效的自定义外观预设（没有套用自定义外观时返回 null）。</summary>
    private AppearancePresetData? ActiveCustomPreset
    {
        get
        {
            var id = ActiveCustomPresetId;
            if (id.Length == 0) return null;
            return (_store.Settings.CustomAppearancePresets ?? new List<AppearancePresetData>())
                .FirstOrDefault(preset => string.Equals((preset?.Id ?? "").Trim(), id, StringComparison.Ordinal));
        }
    }

    private string ActiveCustomPresetId => (_store.Settings.ActiveCustomPresetId ?? "").Trim();

    /// <summary>
    /// 预设同时切换主题、强调色、面板色调与玻璃风格；之后手动改主题 / 强调色 / 面板色会回到「自定义」，
    /// 手动选简约风格也会把当前外观改为「自定义」。
    /// </summary>
    private void ApplyPreset(string preset)
    {
        var normalizedPreset = ThemeService.NormalizePreset(preset);
        if (normalizedPreset == "none") return;
        var presetChanged = !string.Equals(PresetKey, normalizedPreset, StringComparison.Ordinal);
        var styleChanged = !string.Equals(UiStyleKey, "glass", StringComparison.Ordinal);
        // 只差风格（旧配置「默认 + 简约」等）时也要继续：内置预设始终搭配玻璃风格。
        if (!presetChanged && !styleChanged) return;
        var (theme, accent) = ThemeService.PresetThemeAccent(normalizedPreset);
        _store.Settings.AppearancePreset = normalizedPreset;
        _store.Settings.UiStyle = "glass";
        _store.Settings.ActiveCustomPresetId = "";
        _store.Settings.Theme = theme;
        _store.Settings.AccentColor = accent;
        // 预设自带面板色调：清掉手动色，让面板颜色回到「跟随预设」。
        _store.Settings.PanelColor = "";
        ThemeService.Apply(theme, accent);
        Save(presetChanged
            ? $"已应用「{ThemeService.PresetLabelOf(normalizedPreset)}」预设。"
            : "已恢复玻璃风格。");
        NotifyAppearance();
    }

    /// <summary>手动改主题 / 强调色 / 面板色后，预设不再是「原样应用」，回到自定义。</summary>
    private void ClearPreset()
    {
        var changed = false;
        if (!string.Equals(_store.Settings.AppearancePreset, "none", StringComparison.Ordinal))
        {
            _store.Settings.AppearancePreset = "none";
            changed = true;
        }
        // 自定义外观同样代表一整套设置：任何手动改动都取消它的高亮。
        if (ActiveCustomPresetId.Length > 0)
        {
            _store.Settings.ActiveCustomPresetId = "";
            changed = true;
        }
        if (changed) RefreshCustomPresetActive();
    }

    /// <summary>
    /// 背景设置被手动改动：自定义外观包含背景，取消它的高亮；
    /// 内置预设只含主题 / 强调色 / 面板色，不受背景影响，保持选中。
    /// </summary>
    private void ClearCustomPreset()
    {
        if (ActiveCustomPresetId.Length == 0) return;
        _store.Settings.ActiveCustomPresetId = "";
        RefreshCustomPresetActive();
    }

    // ---------- 自定义外观预设 ----------
    /// <summary>外观卡片里的自定义预设卡片（按配置重建，套用时只更新 IsActive）。</summary>
    public ObservableCollection<AppearancePresetTile> CustomPresets { get; } = new();

    /// <summary>「+ 自定义」的默认名称：自定义 1 / 2 / 3…</summary>
    public string SuggestCustomPresetName()
    {
        var used = new HashSet<string>(CustomPresets.Select(tile => tile.Name), StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = $"自定义 {i}";
            if (!used.Contains(candidate)) return candidate;
        }
        return "自定义外观";
    }

    /// <summary>按名称查找已有自定义外观（用于「是否覆盖」提示）。</summary>
    public AppearancePresetData? FindCustomPresetByName(string? name)
    {
        var key = (name ?? "").Trim();
        if (key.Length == 0) return null;
        return (_store.Settings.CustomAppearancePresets ?? new List<AppearancePresetData>())
            .FirstOrDefault(preset => string.Equals((preset?.Name ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase));
    }

    private AppearancePresetData? FindCustomPreset(string? id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return null;
        return (_store.Settings.CustomAppearancePresets ?? new List<AppearancePresetData>())
            .FirstOrDefault(preset => string.Equals((preset?.Id ?? "").Trim(), key, StringComparison.Ordinal));
    }

    /// <summary>
    /// 把当前外观（主题 / 强调色 / 面板 / 背景）存成自定义预设；同名时覆盖。
    /// 保存后面板与背景的当前取值就是这套预设的内容，因此把它标记为当前生效的自定义外观。
    /// </summary>
    public void SaveCustomPreset(string name)
    {
        var presetName = (name ?? "").Trim();
        if (presetName.Length == 0) return;

        var settings = _store.Settings;
        var presets = settings.CustomAppearancePresets ??= new List<AppearancePresetData>();

        // 内置预设的面板色调是「跟随预设」：存成具体色调，套用自定义外观时青绿 / 暖杏 / 靛蓝才不会丢。
        var panelColor = (settings.PanelColor ?? "").Trim().ToLowerInvariant();
        if (panelColor.Length == 0)
        {
            var builtin = ThemeService.NormalizePreset(settings.AppearancePreset);
            if (builtin is "field" or "dusk" or "night") panelColor = builtin;
        }
        if (!ThemeService.IsPanelColorKey(panelColor)) panelColor = "";

        var backgroundMode = Pick(settings.BackgroundMode, BackgroundModeItems, "theme");
        if (backgroundMode == "image" && string.IsNullOrWhiteSpace(settings.BackgroundImagePath)) backgroundMode = "theme";

        var existing = FindCustomPresetByName(presetName);
        var preset = existing ?? new AppearancePresetData { Id = Guid.NewGuid().ToString("N") };
        preset.Name = presetName;
        preset.Theme = ThemeService.ResolveEffective(settings.Theme);
        preset.AccentColor = ThemeService.NormalizeAccentKey(settings.AccentColor);
        preset.PanelColor = panelColor;
        preset.BackgroundMode = backgroundMode;
        preset.BackgroundColor = TryParseHexColor(settings.BackgroundColor, out var backgroundColor)
            ? $"#{backgroundColor.R:X2}{backgroundColor.G:X2}{backgroundColor.B:X2}"
            : "";
        preset.BackgroundImagePath = backgroundMode == "image" ? (settings.BackgroundImagePath ?? "").Trim() : "";
        preset.PanelOpacity = ThemeService.ClampPanelOpacity(settings.PanelOpacity);
        preset.BackgroundBlur = Math.Round(ThemeService.NormalizeBackgroundBlur(settings.BackgroundBlur));
        preset.BackgroundDim = Math.Round(ThemeService.NormalizeBackgroundDim(settings.BackgroundDim) * 100) / 100;
        if (existing is null) presets.Add(preset);

        // 当前界面恰好就是这套预设：直接标记为生效，卡片同步高亮。
        settings.ActiveCustomPresetId = preset.Id;
        settings.AppearancePreset = "none";

        RebuildCustomPresets();
        Save(existing is null ? $"已保存自定义外观「{presetName}」。" : $"已用当前外观覆盖「{presetName}」。");
        NotifyAppearance();
    }

    /// <summary>套用自定义外观：主题、强调色、面板与背景一次性写回并立即生效。</summary>
    public void ApplyCustomPreset(string id)
    {
        var preset = FindCustomPreset(id);
        if (preset is null) return;

        var settings = _store.Settings;
        settings.ActiveCustomPresetId = preset.Id;
        settings.AppearancePreset = "none";

        settings.Theme = string.Equals(ThemeService.ResolveEffective(preset.Theme), "dark", StringComparison.Ordinal)
            ? "dark"
            : "light";
        settings.AccentColor = ThemeService.NormalizeAccentKey(preset.AccentColor);
        settings.PanelColor = ThemeService.IsPanelColorKey(preset.PanelColor)
            ? (preset.PanelColor ?? "").Trim().ToLowerInvariant()
            : "";
        settings.PanelOpacity = ThemeService.ClampPanelOpacity(preset.PanelOpacity);

        var backgroundMode = Pick(preset.BackgroundMode, BackgroundModeItems, "theme");
        var imagePath = (preset.BackgroundImagePath ?? "").Trim();
        // 预设里的图片可能已经被移动 / 删除：找不到文件时退回跟随主题，避免主窗口留着失效路径。
        if (backgroundMode == "image" && (imagePath.Length == 0 || !File.Exists(imagePath))) backgroundMode = "theme";
        settings.BackgroundMode = backgroundMode;
        settings.BackgroundColor = TryParseHexColor(preset.BackgroundColor, out var backgroundColor)
            ? $"#{backgroundColor.R:X2}{backgroundColor.G:X2}{backgroundColor.B:X2}"
            : "";
        settings.BackgroundImagePath = backgroundMode == "image" ? imagePath : "";
        settings.BackgroundBlur = Math.Round(ThemeService.NormalizeBackgroundBlur(preset.BackgroundBlur));
        settings.BackgroundDim = Math.Round(ThemeService.NormalizeBackgroundDim(preset.BackgroundDim) * 100) / 100;

        ThemeService.Apply(settings.Theme, settings.AccentColor);
        Save($"已应用自定义外观「{preset.Name}」。");
        NotifyAppearance();
        NotifyBackgroundMode();
        Notify(nameof(BackgroundColor), nameof(BackgroundColorPreview));
    }

    /// <summary>删除自定义外观；删掉的正好是当前生效的一套时取消高亮，但当前界面设置保持不变。</summary>
    public void DeleteCustomPreset(string id)
    {
        var presets = _store.Settings.CustomAppearancePresets;
        if (presets is null) return;
        var preset = FindCustomPreset(id);
        if (preset is null) return;

        presets.Remove(preset);
        if (string.Equals(ActiveCustomPresetId, preset.Id, StringComparison.Ordinal))
        {
            _store.Settings.ActiveCustomPresetId = "";
        }
        RebuildCustomPresets();
        Save($"已删除自定义外观「{preset.Name}」。");
        NotifyAppearance();
    }

    /// <summary>按配置重建自定义外观卡片列表（新增 / 删除 / 启动时调用）。</summary>
    private void RebuildCustomPresets()
    {
        CustomPresets.Clear();
        var presets = _store.Settings.CustomAppearancePresets;
        if (presets is null) return;
        var activeId = ActiveCustomPresetId;
        foreach (var preset in presets)
        {
            if (preset is null) continue;
            var id = (preset.Id ?? "").Trim();
            var name = (preset.Name ?? "").Trim();
            if (id.Length == 0 || name.Length == 0) continue;
            CustomPresets.Add(new AppearancePresetTile
            {
                Id = id,
                Name = name,
                DisplayName = name.Length > 12 ? name[..12] + "…" : name,
                PreviewBrush = BuildCustomPresetPreview(preset),
                ToolTipText = $"{name}：{PresetThemeLabel(preset.Theme)}主题 · {ThemeService.AccentLabelOf(preset.AccentColor)}强调 · {PresetBackgroundLabel(preset.BackgroundMode)}背景",
                IsActive = string.Equals(id, activeId, StringComparison.Ordinal),
            });
        }
    }

    /// <summary>套用预设后只刷新卡片的选中状态，不重建列表（避免在卡片点击事件里替换控件）。</summary>
    private void RefreshCustomPresetActive()
    {
        var activeId = ActiveCustomPresetId;
        foreach (var tile in CustomPresets)
        {
            tile.IsActive = string.Equals(tile.Id, activeId, StringComparison.Ordinal);
        }
    }

    /// <summary>自定义外观的预览渐变：主题底色 → 面板色调 → 强调色。</summary>
    private static Brush BuildCustomPresetPreview(AppearancePresetData preset)
    {
        var baseColor = string.Equals(ThemeService.ResolveEffective(preset.Theme), "dark", StringComparison.Ordinal)
            ? Color.FromRgb(0x1B, 0x22, 0x33)
            : Color.FromRgb(0xF1, 0xF5, 0xFA);
        var accent = ThemeService.AccentColorOf(preset.AccentColor);
        var tint = ThemeService.PanelTintOf(preset.PanelColor) ?? accent;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        brush.GradientStops.Add(new GradientStop(baseColor, 0));
        brush.GradientStops.Add(new GradientStop(tint, 0.58));
        brush.GradientStops.Add(new GradientStop(accent, 1));
        brush.Freeze();
        return brush;
    }

    private static string PresetThemeLabel(string? theme)
        => string.Equals(ThemeService.ResolveEffective(theme), "dark", StringComparison.Ordinal) ? "深色" : "浅色";

    private static string PresetBackgroundLabel(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "color" => "纯色",
        "image" => "图片",
        _ => "跟随主题",
    };

    // ---------- 面板颜色 ----------
    public string PanelColorLabel =>
        ThemeService.PanelColorLabelOf(_store.Settings.PanelColor, _store.Settings.AppearancePreset);

    public bool PanelColorAuto
    {
        get => string.IsNullOrWhiteSpace(_store.Settings.PanelColor);
        set { if (value) SetPanelColor(""); }
    }

    public bool PanelColorGreen
    {
        get => IsPanelColor("field");
        set { if (value) SetPanelColor("field"); }
    }

    public bool PanelColorAmber
    {
        get => IsPanelColor("dusk");
        set { if (value) SetPanelColor("dusk"); }
    }

    public bool PanelColorIndigo
    {
        get => IsPanelColor("night");
        set { if (value) SetPanelColor("night"); }
    }

    private bool IsPanelColor(string key)
        => string.Equals((_store.Settings.PanelColor ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase);

    private void SetPanelColor(string key)
    {
        if (string.Equals((_store.Settings.PanelColor ?? "").Trim(), key, StringComparison.Ordinal)) return;
        _store.Settings.PanelColor = key;
        ClearPreset();
        // 面板颜色可能改变预设色调 / 窗口底色提示色：走完整应用而不是只重建面板画刷。
        ThemeService.Apply(_store.Settings.Theme, _store.Settings.AccentColor);
        Save($"面板颜色已设为「{PanelColorLabel}」。");
        NotifyAppearance();
    }

    // ---------- 面板不透明度 / 背景模糊 / 背景变暗 ----------
    public double PanelOpacity
    {
        get => ThemeService.ClampPanelOpacity(_store.Settings.PanelOpacity);
        set
        {
            var opacity = ThemeService.ClampPanelOpacity(value);
            if (Math.Abs(_store.Settings.PanelOpacity - opacity) < 0.0001) return;
            _store.Settings.PanelOpacity = opacity;
            // 只重建面板画刷 + 让主窗口刷新蒙层，不重新加载主题字典。
            ThemeService.RefreshAppearance();
            Save();
            Notify(nameof(PanelOpacity), nameof(PanelOpacityText));
        }
    }

    public string PanelOpacityText => $"{PanelOpacity * 100:0}%";

    public double BackgroundBlur
    {
        get => ThemeService.NormalizeBackgroundBlur(_store.Settings.BackgroundBlur);
        set
        {
            var blur = Math.Round(ThemeService.NormalizeBackgroundBlur(value));
            if (Math.Abs(_store.Settings.BackgroundBlur - blur) < 0.05) return;
            _store.Settings.BackgroundBlur = blur;
            Save();
            Notify(nameof(BackgroundBlur), nameof(BackgroundBlurText));
        }
    }

    public string BackgroundBlurText => BackgroundBlur <= 0 ? "关闭" : $"{BackgroundBlur:0} px";

    public double BackgroundDim
    {
        get => ThemeService.NormalizeBackgroundDim(_store.Settings.BackgroundDim);
        set
        {
            var dim = Math.Round(ThemeService.NormalizeBackgroundDim(value) * 100) / 100;
            if (Math.Abs(_store.Settings.BackgroundDim - dim) < 0.0001) return;
            _store.Settings.BackgroundDim = dim;
            Save();
            Notify(nameof(BackgroundDim), nameof(BackgroundDimText));
        }
    }

    public string BackgroundDimText => $"{BackgroundDim * 100:0}%";

    /// <summary>背景模糊 / 变暗只对「图片背景 + 液态玻璃」有意义：扁平风格面板不透明，不透视背景图。</summary>
    public bool BackgroundEffectsEnabled => !IsFlatStyle && HasBackgroundImage;

    private void NotifyAppearance()
    {
        // 自定义外观卡片按 ActiveCustomPresetId 更新高亮（不重建列表）。
        RefreshCustomPresetActive();
        Notify(
            nameof(ThemeLight), nameof(ThemeDark), nameof(ThemeSystem), nameof(ThemeLabel),
            nameof(AccentColor), nameof(UiStyleLabel), nameof(StyleGlass), nameof(StyleFlat),
            nameof(IsGlassStyle), nameof(IsFlatStyle), nameof(PanelStyleEnabled),
        nameof(PresetField), nameof(PresetFresh), nameof(PresetDusk), nameof(PresetNight), nameof(PresetLabel),
            nameof(PanelColorAuto), nameof(PanelColorGreen), nameof(PanelColorAmber), nameof(PanelColorIndigo),
            nameof(PanelColorLabel), nameof(PanelOpacity), nameof(PanelOpacityText),
            nameof(BackgroundBlur), nameof(BackgroundBlurText), nameof(BackgroundDim), nameof(BackgroundDimText),
            nameof(BackgroundEffectsEnabled));
    }

    // ---------- 自定义背景 ----------
    private static readonly string[] BackgroundModeItems = { "theme", "color", "image" };

    /// <summary>背景类型：theme（跟随主题）/ color（纯色）/ image（自定义图片）。</summary>
    public string BackgroundMode
    {
        get => Pick(_store.Settings.BackgroundMode, BackgroundModeItems, "theme");
        set
        {
            if (string.IsNullOrWhiteSpace(value) || !BackgroundModeItems.Contains(value)) return;
            if (string.Equals(_store.Settings.BackgroundMode, value, StringComparison.Ordinal)) return;
            _store.Settings.BackgroundMode = value;
            Save(BackgroundModeMessage(value));
            NotifyBackgroundMode();
        }
    }

    /// <summary>三个单选项分别绑定这三个布尔属性，内部统一写入 BackgroundMode。</summary>
    public bool BackgroundModeTheme
    {
        get => BackgroundMode == "theme";
        set { if (value) SetBackgroundMode("theme"); }
    }

    public bool BackgroundModeColor
    {
        get => BackgroundMode == "color";
        set { if (value) SetBackgroundMode("color"); }
    }

    public bool BackgroundModeImage
    {
        get => BackgroundMode == "image";
        set { if (value) SetBackgroundMode("image"); }
    }

    public string BackgroundModeText => BackgroundMode switch
    {
        "color" => "纯色背景",
        "image" => "自定义图片",
        _ => "跟随主题",
    };

    private void SetBackgroundMode(string mode)
    {
        if (string.Equals(BackgroundMode, mode, StringComparison.Ordinal)) return;
        _store.Settings.BackgroundMode = mode;
        // 「跟随主题」表示不自定义背景：清掉旧图片路径，否则主窗口会按兼容规则继续显示图片。
        if (mode == "theme" && !string.IsNullOrWhiteSpace(_store.Settings.BackgroundImagePath))
        {
            _store.Settings.BackgroundImagePath = "";
        }
        ClearCustomPreset();
        Save(BackgroundModeMessage(mode));
        NotifyBackgroundMode();
    }

    private static string BackgroundModeMessage(string mode) => mode switch
    {
        "color" => "背景已设为纯色。",
        "image" => "背景已设为自定义图片。",
        _ => "背景已改为跟随主题。",
    };

    private void NotifyBackgroundMode() => Notify(
        nameof(BackgroundMode), nameof(BackgroundModeTheme), nameof(BackgroundModeColor),
        nameof(BackgroundModeImage), nameof(BackgroundModeText),
        nameof(BackgroundImageName), nameof(BackgroundImagePath), nameof(BackgroundImageSource),
        nameof(HasBackgroundImage), nameof(BackgroundEffectsEnabled));

    /// <summary>纯色背景色（#RRGGBB）；保存前做格式校验，非法值回退显示已保存的颜色。</summary>
    public string BackgroundColor
    {
        get => _store.Settings.BackgroundColor ?? "";
        set
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0)
            {
                if (string.IsNullOrEmpty(_store.Settings.BackgroundColor)) return;
                _store.Settings.BackgroundColor = "";
                Save("已清除自定义背景色。");
                Notify(nameof(BackgroundColor), nameof(BackgroundColorPreview));
                return;
            }

            if (!TryParseHexColor(text, out var color))
            {
                StatusText = "背景色格式应为 #RRGGBB（例如 #1F2933）。";
                OnPropertyChanged(nameof(BackgroundColor)); // 还原成已保存的值
                return;
            }

            var normalized = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            if (string.Equals(_store.Settings.BackgroundColor, normalized, StringComparison.OrdinalIgnoreCase)) return;
            _store.Settings.BackgroundColor = normalized;
            ClearCustomPreset();
            Save($"背景颜色已设为 {normalized}。");
            Notify(nameof(BackgroundColor), nameof(BackgroundColorPreview));
        }
    }

    /// <summary>颜色预览；没有合法颜色时返回 null（XAML 里 Background 为空即透明）。</summary>
    public Brush? BackgroundColorPreview =>
        TryParseHexColor(_store.Settings.BackgroundColor, out var color) ? new SolidColorBrush(color) : null;

    private static bool TryParseHexColor(string? text, out Color color)
    {
        color = default;
        var raw = (text ?? "").Trim();
        if (raw.StartsWith('#')) raw = raw[1..];
        if (raw.Length != 6) return false;
        if (!int.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return false;
        color = Color.FromRgb((byte)((value >> 16) & 0xFF), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF));
        return true;
    }

    public bool HasBackgroundImage => !string.IsNullOrWhiteSpace(_store.Settings.BackgroundImagePath);

    /// <summary>背景图原始路径（供预览 / 提示使用）。</summary>
    public string BackgroundImagePath => _store.Settings.BackgroundImagePath ?? "";

    public string BackgroundImageName => string.IsNullOrWhiteSpace(_store.Settings.BackgroundImagePath)
        ? "未选择图片（使用主题或纯色背景）"
        : PageUi.ShortPath(_store.Settings.BackgroundImagePath, 60);

    /// <summary>
    /// 背景图预览：按需加载成冻结的 BitmapImage（OnLoad 不占用文件句柄，换图 / 删图都不会锁文件）。
    /// 路径无效或读取失败时返回 null，界面上的预览框对应隐藏。
    /// </summary>
    public ImageSource? BackgroundImageSource
    {
        get
        {
            var path = _store.Settings.BackgroundImagePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(path, UriKind.RelativeOrAbsolute);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>设置自定义背景图，并把背景类型切到「图片」后让主窗口立即刷新。</summary>
    public void SetBackgroundImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusText = "找不到背景图文件。";
            return;
        }
        _store.Settings.BackgroundImagePath = path;
        _store.Settings.BackgroundMode = "image";
        ClearCustomPreset();
        Save("背景图已更新，已切换到图片背景。");
        Notify(nameof(BackgroundImageName), nameof(BackgroundImagePath), nameof(BackgroundImageSource),
            nameof(HasBackgroundImage));
        NotifyBackgroundMode();
    }

    public void ClearBackgroundImage()
    {
        if (string.IsNullOrWhiteSpace(_store.Settings.BackgroundImagePath)) return;
        _store.Settings.BackgroundImagePath = "";
        if (string.Equals(_store.Settings.BackgroundMode, "image", StringComparison.Ordinal))
        {
            _store.Settings.BackgroundMode = "theme";
        }
        ClearCustomPreset();
        Save("已清除背景图片，背景恢复为跟随主题。");
        Notify(nameof(BackgroundImageName), nameof(BackgroundImagePath), nameof(BackgroundImageSource),
            nameof(HasBackgroundImage));
        NotifyBackgroundMode();
    }

    // ---------- 账户 ----------
    public string ActiveAccountText => _store.ActiveAccount is { } account
        ? $"{account.Name} · {AccountTypeLabel(account.Type)}"
        : "未登录";

    private static string AccountTypeLabel(string type) => type switch
    {
        "microsoft" => "微软账户",
        "thirdparty" => "第三方登录",
        _ => "离线账户",
    };

    // ---------- 数据 ----------
    public string GameDir
    {
        get => string.IsNullOrWhiteSpace(_store.Settings.GameDir) ? Paths.GameDir("") : _store.Settings.GameDir;
        set
        {
            var text = (value ?? "").Trim();
            // 规范化绝对路径并同步多游戏目录列表（旧实现只改 GameDir，版本页下拉/分组会不一致）
            var normalized = text.Length == 0 ? "" : Paths.NormalizeGameDir(text);
            if (_store.Settings.GameDir == normalized) return;
            _store.Settings.GameDir = normalized;
            _store.Settings.GameDirs = Paths.NormalizeGameDirs(normalized, _store.Settings.GameDirs);
            Save("游戏目录已更新。");
            Notify(nameof(GameDir), nameof(GameDirText));
        }
    }

    public string GameDirText => PageUi.ShortPath(GameDir, 52);

    public string DataDir => Paths.Root;

    /// <summary>数据目录所处模式说明（便携目录 / AppData 回退）。</summary>
    public string DataDirMode
    {
        get
        {
            if (Paths.IsPortable)
            {
                return "便携模式：配置与日志保存在启动器目录下的 data 文件夹，可直接连同启动器一起拷贝。";
            }
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LCL_DATA_DIR")))
            {
                return "数据目录由环境变量 LCL_DATA_DIR 指定。";
            }
            return "启动器目录不可写，已回退到用户 AppData 目录。";
        }
    }

    public void OpenGameDir() => PageUi.OpenFolder(GameDir);

    public void OpenDataDir() => PageUi.OpenFolder(Paths.Root);

    public void ResetGameDir()
    {
        _store.Settings.GameDir = "";
        _store.Settings.GameDirs = Paths.NormalizeGameDirs("", _store.Settings.GameDirs);
        Save("已恢复默认游戏目录。");
        Notify(nameof(GameDir), nameof(GameDirText));
    }

    // ---------- 帮助 ----------
    /// <summary>帮助页的搜索关键词（按标题 / 正文 / 链接文字过滤卡片）。</summary>
    public string HelpSearchText
    {
        get => _helpSearchText;
        set
        {
            if (!Set(ref _helpSearchText, value ?? "")) return;
            RebuildHelpResults();
            Notify(nameof(HasHelpSearch));
        }
    }

    public bool HasHelpSearch => !string.IsNullOrWhiteSpace(_helpSearchText);

    /// <summary>当前显示的帮助卡片（按搜索词过滤后的结果）。</summary>
    public ObservableCollection<HelpSection> VisibleHelpSections { get; } = new();

    public bool HasHelpResults => VisibleHelpSections.Count > 0;

    /// <summary>搜索框下方的结果统计。</summary>
    public string HelpResultText => string.IsNullOrWhiteSpace(_helpSearchText)
        ? $"共 {VisibleHelpSections.Count} 个帮助主题"
        : HasHelpResults ? $"找到 {VisibleHelpSections.Count} 个相关主题" : "没有匹配的帮助内容";

    /// <summary>空状态里的提示文案。</summary>
    public string HelpEmptyHint => string.IsNullOrWhiteSpace(_helpSearchText)
        ? "暂时没有可显示的内容，请稍后重试。"
        : $"没有找到包含「{_helpSearchText.Trim()}」的帮助内容，试试「Java」「模组」「登录」「崩溃」「联机」「备份」「资源」「日志」。";

    /// <summary>「常用问题」快捷入口：把搜索框换成对应关键词。</summary>
    public void SetHelpSearch(string keyword) => HelpSearchText = keyword ?? "";

    public void ClearHelpSearch() => HelpSearchText = "";

    private IReadOnlyList<HelpSection> AllHelpSections => _helpSections ??= BuildHelpSections();

    /// <summary>按关键词重建可见卡片：空格分隔多个关键词时要求全部命中（AND）。</summary>
    private void RebuildHelpResults()
    {
        var keyword = (_helpSearchText ?? "").Trim();
        var tokens = keyword.Split(new[] { ' ', '\u3000', '，', ',', '、' }, StringSplitOptions.RemoveEmptyEntries);
        VisibleHelpSections.Clear();
        foreach (var section in AllHelpSections)
        {
            if (tokens.Length == 0
                || tokens.All(token => section.SearchIndex.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                VisibleHelpSections.Add(section);
            }
        }
        Notify(nameof(HasHelpResults), nameof(HelpResultText), nameof(HelpEmptyHint));
    }

    /// <summary>
    /// 帮助页的全部主题卡片（共 7 张）：启动、安装、账户、崩溃、联机、数据、资源与日志。
    /// 正文与链接需与当前功能保持一致；内部操作只使用 HelpLink_Click 已支持的 Action。
    /// </summary>
    private static IReadOnlyList<HelpSection> BuildHelpSections() => new List<HelpSection>
    {
        new()
        {
            Icon = "☕",
            Title = "启动与 Java",
            Paragraphs = new[]
            {
                "启动游戏前，启动器会检查该版本需要的 Java 主版本（例如较新的版本通常需要 Java 21）。缺少可用的 Java 时，启动提示里可以直接下载推荐的 Temurin JDK；也可以到「设置 → 启动 → Java 运行时」点「导入本地 Java…」选择 java.exe，或点「下载 Java」把 Java 8 / 17 / 21 / 25 装到启动器数据目录。",
                "内存分配、启动行为与 JVM 参数也在「设置 → 启动」里调整；该页的改动在离开时会询问是否保存。模组越多，建议分配的内存越大。",
            },
            Links = new[]
            {
                new HelpLinkItem { Text = "下载 Temurin JDK", Url = "https://adoptium.net/temurin/releases/" },
                new HelpLinkItem
                {
                    Text = "Minecraft 购买页", IsGhost = true,
                    Url = "https://www.minecraft.net/store/minecraft-java-bedrock-edition-pc",
                },
            },
            Keywords = "java jdk jre temurin 启动 启动失败 启动不了 内存 下载 导入 运行时 参数 21 17 8 25",
        },
        new()
        {
            Icon = "📦",
            Title = "安装版本与整合包",
            Paragraphs = new[]
            {
                "在「下载」页可以安装原版版本与整合包；整合包建议从 Modrinth 获取 .mrpack 文件，启动器会解析其中的模组、资源包与加载器。",
                "「导入版本…」可选择已有的 .minecraft / versions 目录（PCL2、HMCL 等），也可以直接选择 Prism / MultiMC 实例文件夹：启动器会识别实例名，并共享实例的 .minecraft（mods / 配置 / 存档沿用实例目录，不复制文件）；导入后以共享目录方式运行（不启用版本隔离），删除版本默认只删除记录、不会自动删除共享目录。",
                "也可以选择 Modrinth App 的 profile 文件夹或 profiles 目录：启动器读取 profile.json 并共享 profile 目录（mods / 配置 / 存档沿用，不复制文件，不切换当前游戏目录）；若当前游戏目录已有版本文件会直接就绪，否则首次使用请对导入的版本点「检查并修复」补全版本文件。",
                "安装、下载与修复都会在「下载任务」页留下任务：可以查看实时进度、速度与结果，进行中的任务可以取消，失败的任务可以重试或打开日志。点「返回上级」会按来源回到打开下载任务前的页面（没有来源时回退下载页）。",
                "版本卡片的「修复」或右键「检查并修复」会补齐缺失的版本文件，并在下载任务页生成一条「修复」任务；从 Modrinth / CurseForge 安装的整合包，可以在版本设置的「修改版本」分区检查并一键更新，更新前会自动备份当前版本。",
                "整合包 / 模组常见问题：先确认前置模组已经安装；再检查加载器（Fabric / Forge / NeoForge）与游戏版本是否匹配；如果进入游戏后崩溃，尝试逐个删除最近添加的模组，排查冲突。",
            },
            Links = new[]
            {
                new HelpLinkItem { Text = "Modrinth", Url = "https://modrinth.com" },
                new HelpLinkItem { Text = "CurseForge Console", Url = "https://console.curseforge.com", IsGhost = true },
            },
            Keywords = "安装 版本 整合包 模组 mod modpack fabric forge neoforge 资源包 加载器 前置 下载任务 任务 取消 重试 修复 更新 备份 返回上级 导入 prism multimc modrinth profile 实例 迁移",
        },
        new()
        {
            Icon = "👤",
            Title = "账户与登录",
            Paragraphs = new[]
            {
                "正版账户使用微软账户登录，启动器会打开设备码页面让你确认授权；登录令牌只保存在本机，并经过 Windows DPAPI 加密。也支持离线账户，以及 LittleSkin 等第三方登录（外置 Yggdrasil / authlib-injector）：第三方账户的皮肤与披风以认证服务器为准。",
                "在账户页单击任意账户行即可切换当前账户（行尾的重命名 / 删除按钮不会触发切换），切换后侧栏、启动与联机都会使用新账户。",
                "更换皮肤请点账户页上方的「皮肤与披风」：离线 / 微软账户可以选择本地 PNG 皮肤；第三方账户在这里查看并「重新获取」认证服务器纹理；「皮肤库」只用于本地预览，不会改变游戏内皮肤。",
                "离线账户只能进入离线服务器；购买正版后请先在官方页面获取。",
            },
            Links = new[]
            {
                new HelpLinkItem
                {
                    Text = "Minecraft Wiki · 微软账户",
                    Url = "https://minecraft.wiki/w/Microsoft_authentication",
                },
                new HelpLinkItem
                {
                    Text = "Minecraft 购买页", IsGhost = true,
                    Url = "https://www.minecraft.net/store/minecraft-java-bedrock-edition-pc",
                },
            },
            Keywords = "账户 登录 微软 正版 离线 令牌 授权 皮肤 披风 第三方 littleskin 外置 yggdrasil authlib 切换 单击 重新获取 本地 png 认证服务器 皮肤库",
        },
        new()
        {
            Icon = "🧾",
            Title = "崩溃与日志",
            Paragraphs = new[]
            {
                "游戏异常退出时，如果开启了「崩溃自动分析」，启动器会保存一份崩溃报告并给出可能的原因；完整日志与崩溃报告都在启动器数据目录的 logs 文件夹。",
                "在「设置 → 数据」点「游戏日志」可分析崩溃报告、游戏日志与 Java 崩溃日志；点「日志分享」会生成脱敏报告，默认只写入数据目录，只有你手动确认后才会上传到第三方公开粘贴站 mclo.gs（拿到链接的人都能查看）。",
                "反馈问题前，建议先打开日志目录或查看日志，把最新的 launcher.log 与游戏日志一起提供，便于定位；清理缓存不会删除存档、模组、资源包、光影和备份。",
            },
            Links = new[]
            {
                new HelpLinkItem { Text = "打开日志目录", Action = "logs-folder" },
                new HelpLinkItem { Text = "查看日志", Action = "view-logs", IsGhost = true },
            },
            Keywords = "崩溃 日志 crash log 报错 异常 退出 分析 分享 mclo.gs mclo 脱敏 上传 清理 缓存 launcher.log 崩溃报告",
        },
        new()
        {
            Icon = "🌐",
            Title = "联机",
            Paragraphs = new[]
            {
                "联机页支持 FRP / VoxLink / 陶瓦 等隧道程序：选择可执行文件、填写参数模板后由启动器启动并转发日志；也可以下载陶瓦模块并点「使用陶瓦房间码」。启动器不负责搭建服务端；需要开服请使用独立的服务端程序。",
                "房主在游戏里对局域网开放世界后点「生成房间码」，启动器会自动启动隧道；陶瓦模式要等真实房间码就绪（host-ok）后才显示房间码，再点「复制邀请」或「复制房间信息」发给朋友。玩完点「关闭房间」会停止隧道并清空房间码。",
                "加入时可直接粘贴陶瓦房间码或 host:port，也可以扫描局域网世界后点加入；请确保双方游戏版本一致。",
            },
            Links = new[]
            {
                new HelpLinkItem { Text = "Minecraft Wiki · 服务器", Url = "https://minecraft.wiki/w/Server" },
            },
            Keywords = "联机 服务器 frp voxlink 陶瓦 terracotta 隧道 端口 直连 房间码 host-ok 邀请 关闭 加入 局域网 扫描 开服 服务端",
        },
        new()
        {
            Icon = "💾",
            Title = "数据与备份",
            Paragraphs = new[]
            {
                "配置、日志、下载的 Java 与缓存都保存在启动器数据目录；游戏本体、模组与存档在游戏目录里。更换电脑或重装启动器前，建议先备份这两个目录；「设置 → 数据」的「导出数据 / 导入数据」可备份整个启动器配置与账户记录（含本机加密令牌，仅同一 Windows 用户可用）。",
                "版本备份：版本右键「备份当前版本」或「备份与恢复…」可立即打包 mods、config、saves、options.txt 等（跳过 logs、截图等）；备份列表支持恢复、删除与定位文件，每次恢复前都会自动创建一份「恢复前安全备份」。",
                "删除版本：「删除版本…」或版本卡片「删除」会先确认；只有勾选「删除游戏文件」才会永久删除该版本自己的目录，否则只移除版本记录。运行中的版本、游戏根目录、受保护目录、与其它版本共享或重叠的目录、链接、Modrinth App 共享 profile 等情况会被安全预检拦下，此时只能移除记录，已下载的文件保留。",
                "世界存档：在「游戏 → 单人存档」可右键重命名、复制一份、导出 zip 或备份；存档右键「数据包…」可管理该世界的数据包（导入本地数据包、从版本数据包池导入、检查更新），数据包只对该存档生效，不会修改 options.txt。版本设置里也可以把版本导出为整合包，方便迁移或分享给朋友。",
            },
            Links = new[]
            {
                new HelpLinkItem { Text = "打开数据目录", Action = "data-dir" },
                new HelpLinkItem { Text = "打开游戏目录", Action = "game-dir", IsGhost = true },
            },
            Keywords = "数据 备份 目录 导出 导入 迁移 存档 世界 重装 配置 恢复 安全备份 删除版本 游戏文件 数据包 datapack 版本数据包池 重命名 复制 链接",
        },
        new()
        {
            Icon = "🧩",
            Title = "资源与日志",
            Paragraphs = new[]
            {
                "资源下载：在「下载」页可安装模组、整合包、资源包、数据包与光影；模组、资源包、光影与数据包在对应页面都支持「检查更新」，只列出能查到新版本的项，更新会下载新文件并替换旧文件。",
                "版本设置：版本右键「打开版本设置」后，在「资源包」里管理 .zip / 文件夹并启用或禁用（写入 options.txt 的 resourcePacks 列表）；在「光影」里管理 shaderpacks 文件与更新，不写入 options.txt，启用需在游戏内用 Iris / OptiFine 选择；缺少前置时，Fabric / Quilt 可用「一键安装光影前置」补齐 Iris + Sodium + Fabric API，其它加载器会给出 OptiFine / 手动安装指引。",
                "数据包：数据包放在存档的 datapacks 目录才对该世界生效，请到「游戏 → 单人存档」右键「数据包…」管理；下载到版本的数据包也可以从「版本数据包池」导入到某个存档。",
                "日志与清理：「设置 → 数据」的「游戏日志」可分析日志、打开日志目录，「日志分享」可生成脱敏报告并按需上传 mclo.gs；「清理缓存」只清理缓存、旧日志与下载残片，不删除存档、模组、资源包、光影和备份。",
            },
            Links = new[]
            {
                new HelpLinkItem { Text = "打开日志目录", Action = "logs-folder" },
                new HelpLinkItem { Text = "查看日志", Action = "view-logs", IsGhost = true },
                new HelpLinkItem { Text = "打开数据目录", Action = "data-dir", IsGhost = true },
                new HelpLinkItem { Text = "打开游戏目录", Action = "game-dir", IsGhost = true },
            },
            Keywords = "资源 资源包 光影 数据包 模组 整合包 shader shaderpack resourcepack datapack iris sodium optifine fabric api 前置 options.txt 更新 检查更新 日志 分析 分享 脱敏 mclo.gs mclo 清理 缓存 数据目录 游戏目录",
        },
    };

    // ---------- 关于 ----------
    public string AppName => "Lively Craft Launcher";

    /// <summary>品牌标语：显示在关于页品牌 Hero 的名称下方。</summary>
    public string AppVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version is null ? "0.1.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public string RuntimeText => $".NET {Environment.Version} · WPF";

    public string OsText => Environment.OSVersion.VersionString;

    public string AboutSummary => "一个轻快的 Minecraft 启动器。";

    // ---------- 关于：游玩统计 ----------
    // 数据来自 Store.Stats（LauncherService 在游戏退出时累计）；切换设置分区时
    // SwitchSub 会用空属性名通知全部绑定重新求值，因此这里保持只读计算属性即可。

    /// <summary>总游玩时长文案。</summary>
    public string TotalPlayText => FormatPlayMinutes(_store.Stats.TotalMinutes);

    /// <summary>本周游玩时长文案。</summary>
    public string WeekPlayText => FormatPlayMinutes(_store.Stats.WeekMinutes);

    /// <summary>累计启动次数文案。</summary>
    public string LaunchCountText => _store.Stats.Launches > 0 ? $"{_store.Stats.Launches} 次" : "还没有记录";

    /// <summary>分钟数 → 中文时长文案：0 显示「还没有记录」，不足 1 小时按分钟显示，否则按小时 + 分钟显示。</summary>
    private static string FormatPlayMinutes(int minutes)
    {
        if (minutes <= 0) return "还没有记录";
        if (minutes < 60) return $"{minutes} 分钟";
        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest == 0 ? $"{hours} 小时" : $"{hours} 小时 {rest} 分钟";
    }
}
