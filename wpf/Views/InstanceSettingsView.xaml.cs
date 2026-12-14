using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;
using ModUpdate = LivelyCraft.Services.ModrinthClient.ModUpdate;

namespace LivelyCraft.Views;

/// <summary>
/// 「版本设置」页面：替代原来的版本设置弹窗，改成页面内的
/// 左侧菜单（概览 / 设置 / 修改 / Mod 管理 / 资源包 / 截图 / 投影 / 导出）+ 右侧内容，参考 HMCL 的版本设置布局。
/// 数据上下文复用版本页的 <see cref="InstancesViewModel"/>：内存 / Java / 参数 / 版本隔离、
/// 模组列表、检查修复直接调它的方法，页面只负责布局、图标与基础信息（名称 / 描述 / 收藏）的保存。
/// 「资源包」「截图」「投影」三个分区只看本地目录，不依赖 ViewModel。
/// </summary>
public partial class InstanceSettingsView : UserControl
{
    private const string SectionOverview = "overview";
    private const string SectionSettings = "settings";
    private const string SectionModify = "modify";
    private const string SectionMods = "mods";
    private const string SectionResourcePacks = "resourcepacks";
    private const string SectionScreenshots = "screenshots";
    private const string SectionSchematics = "schematics";
    private const string SectionExport = "export";

    /// <summary>投影文件扩展名（从工具页移过来的扫描规则）。</summary>
    private static readonly string[] SchematicExtensions = { ".schem", ".litematic", ".schematic" };

    private readonly Store _store;
    private readonly InstancesViewModel _vm;

    private readonly ObservableCollection<ScreenshotEntry> _screenshotRecent = new();
    private readonly List<ScreenshotEntry> _screenshotAll = new();

    private readonly ObservableCollection<SchematicItem> _schematics = new();
    private readonly List<SchematicItem> _schematicsAll = new();

    /// <summary>「资源包」分区列表：本页自己扫描版本目录，不经过 ViewModel。</summary>
    private readonly ObservableCollection<ResourcePackItem> _resourcePacks = new();

    /// <summary>资源包扫描批次号：切换版本 / 连续刷新时丢弃迟到的扫描结果。</summary>
    private int _resourcePackScanVersion;

    /// <summary>「设置」分区的加载器 chips：与「下载 → 原版」同一套六项，选中态由本页维护。</summary>
    private readonly List<InstanceLoaderChip> _instanceLoaderOptions = new()
    {
        new InstanceLoaderChip { Key = "vanilla", Label = "原版" },
        new InstanceLoaderChip { Key = "fabric", Label = "Fabric" },
        new InstanceLoaderChip { Key = "forge", Label = "Forge" },
        new InstanceLoaderChip { Key = "neoforge", Label = "NeoForge" },
        new InstanceLoaderChip { Key = "quilt", Label = "Quilt" },
        new InstanceLoaderChip { Key = "optifine", Label = "OptiFine" },
    };

    /// <summary>当前加载器可下载的版本列表（新 → 旧）；留空表示使用最新稳定版。</summary>
    private readonly ObservableCollection<string> _instanceLoaderVersions = new();

    /// <summary>拉取加载器版本列表的取消源：切换加载器 / 版本时取消上一次请求。</summary>
    private CancellationTokenSource? _instanceLoaderVersionsCts;

    /// <summary>加载器版本下拉里代表「自动使用最新稳定版」的条目（选中它时写回的加载器版本是空串）。</summary>
    private const string AutoLoaderVersionLabel = "（最新稳定版）";

    /// <summary>代码重建下拉选项 / 重新选中时抑制 SelectionChanged，避免误写 ViewModel。</summary>
    private bool _syncingLoaderVersion;

    /// <summary>加载器补全进行中：期间自动保存不要用界面上的旧加载器版本覆盖安装器写入的值。</summary>
    private bool _loaderRepairing;

    /// <summary>页面当前展示的版本（= 配置里的活动版本），删除 / 刷新后可能变化。</summary>
    private Instance? _instance;

    /// <summary>当前分区：切页 / 刷新后保持不回到「概览」。</summary>
    private string _section = SectionOverview;

    /// <summary>页面已加载：只有加载后才自动保存，避免构造 / 绑定阶段写盘。</summary>
    private bool _pageLoaded;

    /// <summary>挂载「主窗口关闭」钩子的宿主窗口（页面被 Shell 缓存复用时重新挂载）。</summary>
    private Window? _hostWindow;

    public InstanceSettingsView(Store store)
    {
        InitializeComponent();
        _store = store;
        _vm = new InstancesViewModel(store, "all");
        DataContext = _vm;

        // 截图 / 投影分区的数据与 InstancesViewModel 无关：先绑定集合，切到对应分区时再扫描磁盘。
        ScreenshotRecentList.ItemsSource = _screenshotRecent;
        SchematicList.ItemsSource = _schematics;

        // 「设置」分区的加载器 chips / 版本下拉与「资源包」列表同样由本页直接维护，不放进 ViewModel。
        InstanceLoaderChips.ItemsSource = _instanceLoaderOptions;
        InstanceLoaderVersionCombo.ItemsSource = _instanceLoaderVersions;
        ResourcePackList.ItemsSource = _resourcePacks;

        // 这个页面只关心 mods 目录（内容目录固定为模组）。
        _vm.SetContentFolder("mods");
        _vm.ShowStatus("");

        // QA / 截图辅助：LCL_INSTANCE_SECTION=content 可直接打开「内容」等分区（默认停在概览）。
        var startSection = Environment.GetEnvironmentVariable("LCL_INSTANCE_SECTION");
        if (!string.IsNullOrWhiteSpace(startSection)) _section = startSection.Trim();

        BindActiveInstance();
        ApplySection(_section, scrollToTop: false);

        // 自动保存：离开分区 / 页面卸载 / 主窗口关闭时，把当前分区没保存的改动写回配置（不再有「保存」按钮）。
        Loaded += InstanceSettingsView_Loaded;
        Unloaded += InstanceSettingsView_Unloaded;
    }

    /// <summary>Shell 复用缓存的页面时重新读取活动版本与它最新的设置（版本可能已被删除 / 改名）。</summary>
    public void RefreshData()
    {
        try
        {
            // F5 / 重新进入缓存页面前，先把正在编辑的改动写回，避免被下面的重新绑定覆盖。
            AutoSaveCurrentSection();
            _vm.RefreshFromStore();
            BindActiveInstance();
            ApplySection(_section, scrollToTop: false);
        }
        catch (Exception ex)
        {
            // 版本可能刚在别的页面被删除：记日志并保持当前画面，不把异常抛到页面切换动画里。
            AppServices.Log("版本设置页刷新失败：" + ex.Message);
        }
    }

    private Window? Owner => Window.GetWindow(this);

    /* ==================== 绑定 ==================== */

    /// <summary>重新把活动版本绑定到页头、概览、修改表单与模组列表。</summary>
    private void BindActiveInstance()
    {
        _instance = _store.ActiveInstance;

        // 切换 / 刷新版本后，上一次检查到的更新属于旧版本：清空并隐藏更新区域，避免误更新别的版本。
        ResetModUpdates();
        // 资源包列表同理：先清空，避免切换版本时短暂显示上一个版本的文件。
        ClearResourcePacks();

        var hasInstance = _instance is not null;
        BodyRoot.Visibility = hasInstance ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateRoot.Visibility = hasInstance ? Visibility.Collapsed : Visibility.Visible;

        if (!hasInstance)
        {
            HeaderNameText.Text = "还没有版本";
            HeaderMetaText.Text = "先去「版本」页创建或导入一个版本。";
            ApplyStatusBadge(null);
            ApplyIconVisual(HeaderIconShell, HeaderIconCubeGroup, HeaderIconCube, HeaderIconImage,
                HeaderIconVersion, null, null);
            return;
        }

        var instance = _instance!;

        // 版本列表可能在别处被重建（新建 / 导入 / 删除），找不到对应行时先同步一次。
        var row = _vm.Instances.FirstOrDefault(item => item.Id == instance.Id);
        if (row is null)
        {
            _vm.RefreshFromStore();
            row = _vm.Instances.FirstOrDefault(item => item.Id == instance.Id);
        }
        if (row is not null && !ReferenceEquals(_vm.Selected, row)) _vm.Selected = row;

        HeaderNameText.Text = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
        HeaderMetaText.Text = HeaderMetaTextOf(instance);
        ApplyStatusBadge(instance);

        RefreshIconVisuals();
        SyncLoaderOptions(instance.Loader);
        BindOverview(instance);
        BindModpackUpdate(instance);
        BindBasicInfo(instance);
        UpdateModsState();
    }

    /* ==================== 整合包更新 ==================== */

    /// <summary>最近一次「检查更新」的结果；null 表示还没查过（按钮保持禁用）。</summary>
    private ModpackUpdateInfo? _modpackUpdate;

    /// <summary>整合包卡片：只有从 Modrinth / CurseForge 安装的整合包才显示，切换版本 / 刷新后重置状态。</summary>
    private void BindModpackUpdate(Instance instance)
    {
        if (!instance.HasModpackSource)
        {
            ModpackCard.Visibility = Visibility.Collapsed;
            _modpackUpdate = null;
            return;
        }

        ModpackCard.Visibility = Visibility.Visible;
        _modpackUpdate = null;
        ModpackUpdateButton.IsEnabled = false;
        ModpackSourceText.Text = string.Equals(instance.ModpackSource, "curseforge", StringComparison.OrdinalIgnoreCase)
            ? "CurseForge"
            : "Modrinth";
        ModpackCurrentText.Text = string.IsNullOrWhiteSpace(instance.ModpackVersionName)
            ? (string.IsNullOrWhiteSpace(instance.ModpackVersionId) ? "未知" : instance.ModpackVersionId)
            : instance.ModpackVersionName;
        ModpackLatestText.Text = "点击「检查更新」";
        ModpackStatus.Text = string.Empty;
    }

    private async void CheckModpackUpdate_Click(object sender, RoutedEventArgs e)
    {
        var instance = _instance;
        if (instance is null || !instance.HasModpackSource) return;

        ModpackUpdateButton.IsEnabled = false;
        ModpackStatus.Text = "正在检查整合包更新…";
        try
        {
            var info = await ModpackUpdateService.CheckAsync(instance);
            _modpackUpdate = info;
            ModpackLatestText.Text = info.CanCheck && info.Available
                ? (string.IsNullOrWhiteSpace(info.LatestVersionName) ? info.LatestVersionId : info.LatestVersionName)
                : (info.CanCheck ? "已是最新版本" : "—");
            ModpackUpdateButton.IsEnabled = info.Available;
            ModpackStatus.Text = info.Message;
        }
        catch (Exception ex)
        {
            AppServices.Log("检查整合包更新失败：" + ex);
            ModpackStatus.Text = "检查更新失败：" + ex.Message;
        }
    }

    private async void ApplyModpackUpdate_Click(object sender, RoutedEventArgs e)
    {
        var instance = _instance;
        if (instance is null || _modpackUpdate is not { Available: true } update) return;
        if (!MessageDialog.Confirm(Window.GetWindow(this), "更新整合包",
                $"把「{instance.Name}」更新到「{update.LatestVersionName}」？\n"
                + "更新前会自动备份当前版本；更新后旧版本多出来的模组不会自动删除。",
                "更新", "取消"))
        {
            return;
        }

        ModpackUpdateButton.IsEnabled = false;
        var progress = GlobalProgress.Begin("更新整合包：" + instance.Name);
        try
        {
            var reporter = new Progress<string>(text => ModpackStatus.Text = text);
            var result = await ModpackUpdateService.ApplyAsync(_store, instance, update, reporter);
            if (result.Ok)
            {
                GlobalProgress.End(progress, "整合包更新完成");
                MainWindow.ShowToast($"「{instance.Name}」已更新到 {update.LatestVersionName}");
                RefreshData();
                ModpackStatus.Text = result.Failed > 0
                    ? $"更新完成，但有 {result.Failed} 个文件失败，详见启动器日志。"
                    : "整合包已更新到最新版本。";
                // 更新后立刻再查一次，确认元数据已写回并刷新按钮状态。
                var after = await ModpackUpdateService.CheckAsync(instance);
                _modpackUpdate = after;
                ModpackLatestText.Text = after.CanCheck && after.Available
                    ? (string.IsNullOrWhiteSpace(after.LatestVersionName) ? after.LatestVersionId : after.LatestVersionName)
                    : "已是最新版本";
                ModpackUpdateButton.IsEnabled = after.Available;
                if (!string.IsNullOrWhiteSpace(after.Message)) ModpackStatus.Text = after.Message;
            }
            else
            {
                GlobalProgress.End(progress, "整合包更新未完成");
                ModpackStatus.Text = "更新未完成：" + (string.IsNullOrWhiteSpace(result.Error) ? "详见启动器日志" : result.Error);
                ModpackUpdateButton.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            GlobalProgress.End(progress, "整合包更新失败");
            AppServices.Log("更新整合包失败：" + ex);
            ModpackStatus.Text = "更新失败：" + ex.Message;
            ModpackUpdateButton.IsEnabled = true;
        }
    }

    private void BindOverview(Instance instance)
    {
        var dir = PageUi.InstanceDir(_store, instance);
        OverviewDirText.Text = dir;
        OverviewVersionText.Text = string.IsNullOrWhiteSpace(instance.Version) ? "未指定" : instance.Version.Trim();
        OverviewLoaderText.Text = InstanceRow.LoaderText(instance.Loader)
            + (string.IsNullOrWhiteSpace(instance.LoaderVersion) ? "" : " " + instance.LoaderVersion.Trim());
        OverviewCreatedText.Text = PageUi.FormatPlayed(instance.CreatedAt, "未知");
        OverviewLastPlayedText.Text = PageUi.FormatPlayed(instance.LastPlayed);
        OverviewModCountText.Text = $"{_vm.Mods.Count} 个";
        OverviewSizeText.Text = "计算中…";
        _ = UpdateInstanceSizeAsync(instance, dir);
        OverviewFavoriteText.Text = instance.Favorite ? "已收藏" : "未收藏";
        OverviewDescriptionText.Text = string.IsNullOrWhiteSpace(instance.Description)
            ? "还没有填写描述。可以在「修改」里补充这个版本的用途、整合包来源等信息。"
            : instance.Description.Trim();
    }

    private async Task UpdateInstanceSizeAsync(Instance instance, string dir)
    {
        try
        {
            var size = await Task.Run(() =>
            {
                long total = 0;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { /* 文件被占用/无权限时跳过 */ }
                }
                return total;
            });
            if (!ReferenceEquals(_store.ActiveInstance, instance)) return;
            OverviewSizeText.Text = FormatSize(size);
        }
        catch
        {
            OverviewSizeText.Text = "未知";
        }
    }

    private void BindBasicInfo(Instance instance)
    {
        EditNameBox.Text = instance.Name;
        EditDescriptionBox.Text = instance.Description ?? "";
        FavoriteSwitch.IsChecked = instance.Favorite;
    }

    /// <summary>只刷新两处图标与提示，避免覆盖「修改」里还没保存的名称 / 描述输入。</summary>
    private void RefreshIconVisuals()
    {
        // 与「版本」页完全同一套内置图标（按错误状态 / 加载器选择），两处预览共用一份。
        var builtIn = BuiltInVersionIcon(_instance);
        ApplyIconVisual(HeaderIconShell, HeaderIconCubeGroup, HeaderIconCube, HeaderIconImage,
            HeaderIconVersion, _instance, builtIn);
        ApplyIconVisual(ModifyIconShell, ModifyIconCubeGroup, ModifyIconCube, ModifyIconImage,
            ModifyIconVersion, _instance, builtIn);
        IconPathHint.Text = string.IsNullOrWhiteSpace(_instance?.IconPath)
            ? "当前使用自动图标（与「版本」页相同的加载器 / 错误状态图标）。"
            : "当前自定义图标：" + PageUi.ShortPath(_instance!.IconPath, 64);
    }

    /// <summary>
    /// 页面图标：优先自定义图标文件（<see cref="Instance.IconPath"/>），否则显示与「版本」页同一套的
    /// Assets/version-icons 图标（错误状态 → 红石块，其余按加载器）；两者都拿不到时才退回绘制的方块图标。
    /// 自定义图片用 OnLoad + IgnoreImageCache 读取：选择新图标会覆盖版本目录里的 icon.png，
    /// 默认的 URI 缓存会继续显示旧图，这里每次重新解码保证预览即时更新。
    /// </summary>
    private static void ApplyIconVisual(
        Border shell,
        Grid cubeGroup,
        System.Windows.Shapes.Shape cube,
        Image customImage,
        Image versionImage,
        Instance? instance,
        ImageSource? builtIn)
    {
        var (soft, strong) = LoaderBrushes(instance?.Loader);
        shell.SetResourceReference(Border.BackgroundProperty, soft);
        cube.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, strong);

        var custom = TryLoadIcon(instance?.IconPath);
        customImage.Source = custom;
        customImage.Visibility = custom is null ? Visibility.Collapsed : Visibility.Visible;

        // 有自定义图标就整块盖住；否则用版本页同款的内置图标。
        var showBuiltIn = custom is null && builtIn is not null;
        versionImage.Source = showBuiltIn ? builtIn : null;
        versionImage.Visibility = showBuiltIn ? Visibility.Visible : Visibility.Collapsed;

        // 两种图标都没有（资源缺失 / 解码失败）时露出绘制的方块图标，避免出现空白。
        cubeGroup.Visibility = custom is not null || showBuiltIn ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 与「版本」页完全同一套的内置图标：直接复用 <see cref="InstanceRow.Icon"/> 的状态 / 加载器映射与
    /// 静态缓存，两处不会各写一份映射而显示不同的图标。取不到行时用一个临时行同样能拿到内置图标。
    /// </summary>
    private ImageSource? BuiltInVersionIcon(Instance? instance)
    {
        if (instance is null) return null;
        try
        {
            var row = _vm.Instances.FirstOrDefault(item => item.Id == instance.Id);
            return (row ?? new InstanceRow(instance, "")).Icon;
        }
        catch
        {
            // 资源缺失 / 解码失败：调用方会退回绘制方块图标。
            return null;
        }
    }

    private static (string Soft, string Strong) LoaderBrushes(string? loader) => (loader ?? "").Trim().ToLowerInvariant() switch
    {
        "vanilla" => ("GreenSoftBrush", "GreenBrush"),
        "fabric" => ("BlueSoftBrush", "BlueBrush"),
        "forge" => ("RedSoftBrush", "RedBrush"),
        "neoforge" => ("PurpleSoftBrush", "PurpleBrush"),
        "quilt" => ("AccentSoftBrush", "AccentBrush"),
        "optifine" => ("BlueSoftBrush", "BlueBrush"),
        _ => ("AccentSoftBrush", "AccentBrush"),
    };

    private static BitmapImage? TryLoadIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            // 文件损坏 / 格式不支持：当作没有自定义图标，露出方块图标。
            return null;
        }
    }

    private void ApplyStatusBadge(Instance? instance)
    {
        var label = instance?.Status switch
        {
            "installing" => "安装中",
            "error" => "需要修复",
            "broken" => "需要修复",
            _ => "",
        };
        HeaderStatusText.Text = label;
        HeaderStatusBadge.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        HeaderStatusBadge.SetResourceReference(Border.BackgroundProperty,
            string.Equals(instance?.Status, "installing", StringComparison.OrdinalIgnoreCase) ? "BlueSoftBrush" : "RedSoftBrush");
        HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty,
            string.Equals(instance?.Status, "installing", StringComparison.OrdinalIgnoreCase) ? "BlueBrush" : "RedBrush");
    }

    private static string HeaderMetaTextOf(Instance instance)
    {
        var version = string.IsNullOrWhiteSpace(instance.Version) ? "未指定版本" : instance.Version.Trim();
        var loader = InstanceRow.LoaderText(instance.Loader);
        var loaderVersion = string.IsNullOrWhiteSpace(instance.LoaderVersion) ? "" : " " + instance.LoaderVersion.Trim();
        return $"{version} · {loader}{loaderVersion}";
    }

    private void UpdateModsState()
    {
        var count = _vm.Mods.Count;
        ModsCountText.Text = count == 0 ? "暂无模组" : $"{count} 个文件";
        ModsEmptyHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_instance is not null) OverviewModCountText.Text = $"{count} 个";
    }

    /* ==================== 分区切换 ==================== */

    private void ApplySection(string key, bool scrollToTop)
    {
        var target = key switch
        {
            SectionSettings => SectionSettings,
            SectionModify => SectionModify,
            SectionMods => SectionMods,
            SectionResourcePacks => SectionResourcePacks,
            SectionScreenshots => SectionScreenshots,
            SectionSchematics => SectionSchematics,
            SectionExport => SectionExport,
            _ => SectionOverview,
        };
        _section = target;

        OverviewPanel.Visibility = target == SectionOverview ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = target == SectionSettings ? Visibility.Visible : Visibility.Collapsed;
        ModifyPanel.Visibility = target == SectionModify ? Visibility.Visible : Visibility.Collapsed;
        ModsPanel.Visibility = target == SectionMods ? Visibility.Visible : Visibility.Collapsed;
        ResourcePacksPanel.Visibility = target == SectionResourcePacks ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotsPanel.Visibility = target == SectionScreenshots ? Visibility.Visible : Visibility.Collapsed;
        SchematicsPanel.Visibility = target == SectionSchematics ? Visibility.Visible : Visibility.Collapsed;
        ExportPanel.Visibility = target == SectionExport ? Visibility.Visible : Visibility.Collapsed;

        NavOverview.IsChecked = target == SectionOverview;
        NavSettings.IsChecked = target == SectionSettings;
        NavModify.IsChecked = target == SectionModify;
        NavMods.IsChecked = target == SectionMods;
        NavResourcePacks.IsChecked = target == SectionResourcePacks;
        NavScreenshots.IsChecked = target == SectionScreenshots;
        NavSchematics.IsChecked = target == SectionSchematics;
        NavExport.IsChecked = target == SectionExport;

        if (_instance is not null)
        {
            if (target == SectionOverview) BindOverview(_instance);
            if (target == SectionModify) BindBasicInfo(_instance);
            // 进入「设置」：对齐加载器 chips，并按当前游戏版本拉取可下载的加载器版本。
            if (target == SectionSettings) SyncLoaderUi(_instance);
        }
        if (target == SectionMods)
        {
            _vm.LoadMods();
            UpdateModsState();
        }
        // 资源包只读本地目录：扫描放后台线程，不阻塞切页动画。
        if (target == SectionResourcePacks) _ = RefreshResourcePacksAsync();
        // 截图 / 投影都扫磁盘，失败只提示并记日志，不让切页抛异常。
        if (target == SectionScreenshots) RefreshScreenshots();
        if (target == SectionSchematics) RefreshSchematics();

        if (scrollToTop) SectionScroll.ScrollToTop();

        // 分区切换动画：只对滚动内容做淡入 + 轻微下滑，不改变布局与绑定；
        // 页面未加载（构造 / 首次绑定）时跳过，那种情况由 MainWindow 的页面级动画负责。
        if (IsLoaded) PageTransitions.PlayEnterContent(SectionScroll);
    }

    private void Section_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key }) return;
        // 自动保存：离开当前分区前先把「设置 / 修改」里没保存的改动写回（替代原来的保存按钮）。
        AutoSaveCurrentSection();
        ApplySection(key, scrollToTop: true);
    }

    /* ==================== 自动保存 ==================== */

    /// <summary>页面显示后才允许自动保存；同时挂上主窗口关闭钩子（页面被 Shell 缓存复用时重新挂载）。</summary>
    private void InstanceSettingsView_Loaded(object sender, RoutedEventArgs e)
    {
        _pageLoaded = true;
        var window = Window.GetWindow(this);
        if (window is null || ReferenceEquals(window, _hostWindow)) return;
        DetachWindowHook();
        _hostWindow = window;
        window.Closing += Window_Closing;
    }

    /// <summary>页面卸载（切页 / 返回 / 关窗）：先把当前分区没来得及保存的改动写回，再解除窗口钩子。</summary>
    private void InstanceSettingsView_Unloaded(object sender, RoutedEventArgs e)
    {
        AutoSaveCurrentSection();
        _pageLoaded = false;
        DetachWindowHook();
    }

    private void DetachWindowHook()
    {
        if (_hostWindow is not null) _hostWindow.Closing -= Window_Closing;
        _hostWindow = null;
    }

    /// <summary>主窗口关闭：页面不一定会收到 Unloaded，这里再兜底保存一次（没有改动时不会写盘）。</summary>
    private void Window_Closing(object? sender, CancelEventArgs e) => AutoSaveCurrentSection();

    /// <summary>
    /// 自动保存当前分区：只有「设置」「修改」两个分区有可编辑字段。
    /// 切分区 / 页面卸载 / 窗口关闭 / F5 刷新都走这里，保证离开时不会丢改动；
    /// 页面未加载（构造 / 绑定阶段）时直接返回，绝不写盘。
    /// </summary>
    private void AutoSaveCurrentSection()
    {
        if (!_pageLoaded || _instance is null) return;
        if (_section == SectionSettings) AutoSaveInstanceSettings();
        else if (_section == SectionModify) AutoSaveBasicInfo();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this) as MainWindow)?.NavigateTo("back");

    /* ==================== 概览 / 快捷方式 ==================== */

    private void OpenInstanceFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        PageUi.OpenFolder(PageUi.InstanceDir(_store, _instance));
    }

    /// <summary>Tag 为子目录名（空串表示版本目录本身）；目录不存在时 PageUi.OpenFolder 会先创建。</summary>
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        if (sender is not FrameworkElement { Tag: string folder }) return;
        var dir = PageUi.InstanceDir(_store, _instance);
        if (!string.IsNullOrWhiteSpace(folder)) dir = Path.Combine(dir, folder);
        PageUi.OpenFolder(dir);
    }

    /* ==================== 设置 ==================== */

    private void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 Java",
            Filter = "Java 可执行文件 (java.exe;javaw.exe)|java.exe;javaw.exe|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        _vm.InstanceJavaPath = dialog.FileName;
    }

    /* ---------------- 加载器：chips + 可下载的加载器版本 ---------------- */

    /// <summary>加载器取值归一化：空值 / null 统一当成原版，其余转小写。</summary>
    private static string NormalizeLoader(string? loader)
    {
        var text = (loader ?? "").Trim().ToLowerInvariant();
        return text.Length == 0 ? "vanilla" : text;
    }

    /// <summary>原版与 OptiFine 没有需要选择的加载器版本（与下载页「原版」的规则一致）。</summary>
    private static bool RequiresLoaderVersionPicker(string loader) => loader is not ("vanilla" or "optifine");

    /// <summary>按实例当前加载器同步 chips 的选中态。</summary>
    private void SyncLoaderOptions(string? loader)
    {
        var key = NormalizeLoader(loader);
        foreach (var option in _instanceLoaderOptions)
        {
            option.IsSelected = string.Equals(option.Key, key, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 进入「设置」分区 / 切换版本时对齐加载器界面：chips 选中态、加载器版本下拉的显示与候选列表。
    /// 加载器版本按实例的游戏版本向官方元数据查询（复用 <see cref="LoaderVersionService"/>）。
    /// </summary>
    private void SyncLoaderUi(Instance? instance)
    {
        var loader = NormalizeLoader(instance?.Loader);
        SyncLoaderOptions(loader);
        ApplyLoaderChangeButton.IsEnabled = instance is not null;
        UpdateLoaderVersionUi(instance, loader);
    }

    /// <summary>加载器版本下拉的显隐与候选：原版 / OptiFine 隐藏，其余按当前游戏版本重新拉取。</summary>
    private void UpdateLoaderVersionUi(Instance? instance, string loader)
    {
        var needsVersion = instance is not null && RequiresLoaderVersionPicker(loader);
        InstanceLoaderVersionPanel.Visibility = needsVersion ? Visibility.Visible : Visibility.Collapsed;
        if (needsVersion)
        {
            // ViewModel 还没同步到实例时（例如刚切换版本）用实例上已保存的加载器版本兜底。
            RebuildLoaderVersionOptions(string.IsNullOrWhiteSpace(_vm.InstanceLoaderVersion)
                ? instance!.LoaderVersion
                : _vm.InstanceLoaderVersion);
            _ = RefreshInstanceLoaderVersionsAsync(instance, loader);
            return;
        }

        RebuildLoaderVersionOptions("");
        InstanceLoaderVersionHint.Text = loader == "optifine"
            ? "OptiFine 需要手动运行官方安装器，不需要选择加载器版本。"
            : "原版不需要加载器版本。";
    }

    /// <summary>
    /// 重建加载器版本下拉：第一项固定是「（最新稳定版）」（对应空串），随后是已保存 / 已选中的版本；
    /// 代码重建期间抑制 SelectionChanged，避免把界面上的临时空选中写回 ViewModel。
    /// </summary>
    private void RebuildLoaderVersionOptions(string? current)
    {
        var value = (current ?? "").Trim();
        if (string.Equals(value, AutoLoaderVersionLabel, StringComparison.Ordinal)) value = "";
        _syncingLoaderVersion = true;
        try
        {
            _instanceLoaderVersions.Clear();
            _instanceLoaderVersions.Add(AutoLoaderVersionLabel);
            if (value.Length > 0) _instanceLoaderVersions.Add(value);
            InstanceLoaderVersionCombo.SelectedItem = value.Length == 0 ? AutoLoaderVersionLabel : value;
        }
        finally
        {
            _syncingLoaderVersion = false;
        }
    }

    /// <summary>加载器版本下拉：选中「（最新稳定版）」写回空串（安装时自动选择最新稳定版），其余写回具体版本。</summary>
    private void InstanceLoaderVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLoaderVersion) return;
        var selected = InstanceLoaderVersionCombo.SelectedItem as string ?? "";
        _vm.InstanceLoaderVersion = string.Equals(selected, AutoLoaderVersionLabel, StringComparison.Ordinal)
            ? ""
            : selected.Trim();
    }

    /// <summary>点击加载器 chip：只改选择（离开分区时自动保存），并清掉旧加载器的版本号、重新拉取候选版本。</summary>
    private void SelectInstanceLoader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstanceLoaderChip option }) return;
        var key = NormalizeLoader(option.Key);
        if (string.Equals(NormalizeLoader(_vm.InstanceLoader), key, StringComparison.Ordinal)) return;

        _vm.InstanceLoader = key;
        // 换加载器后旧版本号（例如 Fabric 0.15.x / Forge 47.x）必然不兼容：清空并默认使用新加载器的最新稳定版。
        _vm.InstanceLoaderVersion = "";
        SyncLoaderOptions(key);
        UpdateLoaderVersionUi(_instance, key);

        _vm.ShowStatus($"已选择 {InstanceRow.LoaderText(key)}：离开本分区或点「应用并补全版本文件」后会写入设置并补全版本文件。");
    }

    /// <summary>
    /// 拉取「指定游戏版本 + 加载器」可下载的加载器版本（旧版本）；网络失败只更新提示，
    /// 保存时仍会自动选择最新稳定版。切换加载器 / 版本时通过取消源丢弃旧请求的结果。
    /// </summary>
    private async Task RefreshInstanceLoaderVersionsAsync(Instance? instance, string loader)
    {
        _instanceLoaderVersionsCts?.Cancel();
        _instanceLoaderVersionsCts?.Dispose();
        _instanceLoaderVersionsCts = null;

        if (instance is null || !RequiresLoaderVersionPicker(loader))
        {
            InstanceLoaderVersionHint.Text = "";
            return;
        }

        var gameVersion = (instance.Version ?? "").Trim();
        if (gameVersion.Length == 0)
        {
            InstanceLoaderVersionHint.Text = "这个版本还没有指定 Minecraft 版本，无法列出可下载的加载器版本。";
            return;
        }

        var cts = new CancellationTokenSource();
        _instanceLoaderVersionsCts = cts;
        InstanceLoaderVersionHint.Text = "正在获取可下载的加载器版本…";
        try
        {
            var versions = await LoaderVersionService.GetVersionsAsync(loader, gameVersion, cts.Token);
            if (cts.IsCancellationRequested) return;
            // 保留第一项「（最新稳定版）」与已保存的当前版本，其余按官方顺序（新 → 旧）追加。
            foreach (var version in versions)
            {
                if (!_instanceLoaderVersions.Contains(version)) _instanceLoaderVersions.Add(version);
            }
            var count = _instanceLoaderVersions.Count - 1;
            InstanceLoaderVersionHint.Text = count <= 0
                ? "没有获取到加载器版本列表（可能网络不可用）；保存时会自动使用最新稳定版。"
                : $"共 {count} 个可选版本（新 → 旧）；默认使用最新稳定版，需要兼容旧整合包时可以选择旧版本。";
        }
        catch (OperationCanceledException)
        {
            /* 切换加载器 / 版本时取消旧请求 */
        }
        catch (Exception ex)
        {
            AppServices.Log($"获取加载器版本列表失败（{loader} {gameVersion}）：{ex.Message}");
            InstanceLoaderVersionHint.Text = "获取加载器版本列表失败：" + ex.Message + "（保存时仍会自动使用最新稳定版）";
        }
    }

    /// <summary>
    /// 手动应用加载器设置：先按自动保存逻辑写回配置；加载器 / 加载器版本有变化时由
    /// <see cref="RepairAfterLoaderChangeAsync"/> 复用「检查并修复」的安装流程补全版本文件。
    /// </summary>
    private void ApplyLoaderChange_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        EnsureVmSelection();
        if (!HasPendingInstanceSettings())
        {
            _vm.ShowStatus("加载器设置没有改动。");
            return;
        }
        AutoSaveInstanceSettings();
    }

    /// <summary>
    /// 加载器 / 加载器版本变化后的补全：只改字段不会让实例可用，复用「检查并修复」的安装流程
    /// 按新的加载器重新准备版本文件；失败时把具体原因写进页面顶部状态，并（页面可见时）弹一次提示。
    /// </summary>
    private async Task RepairAfterLoaderChangeAsync(Instance instance, string previousLoader)
    {
        if (_loaderRepairing) return;
        var name = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
        var loader = NormalizeLoader(instance.Loader);
        var loaderLabel = InstanceRow.LoaderText(loader);
        if (!string.Equals(NormalizeLoader(previousLoader), loader, StringComparison.Ordinal))
        {
            AppServices.Log($"版本「{name}」切换加载器：{NormalizeLoader(previousLoader)} → {loader}");
        }

        if (loader == "vanilla")
        {
            _vm.ShowStatus($"「{name}」已切换为原版：不会加载任何加载器，mods 目录里的模组将不再生效。");
            RefreshHeaderAfterLoaderChange();
            return;
        }
        if (loader == "optifine")
        {
            _vm.ShowStatus($"「{name}」已切换为 OptiFine：OptiFine 需要手动运行官方安装器，安装后可在「导出」分区点「检查并修复」重新检测。");
            RefreshHeaderAfterLoaderChange();
            return;
        }
        if (string.IsNullOrWhiteSpace(instance.Version))
        {
            _vm.ShowStatus($"「{name}」已改为 {loaderLabel}，但这个版本没有指定 Minecraft 版本，无法补全版本文件。");
            return;
        }
        if (_vm.IsBusy)
        {
            // 与版本页共用安装互斥：已有安装 / 启动任务时不要打断它，改为提示稍后手动修复。
            _vm.ShowStatus($"「{name}」的加载器设置已保存，但当前有其它安装 / 启动任务在进行：请稍后在「导出」分区点「检查并修复」补全版本文件。");
            return;
        }

        _vm.ShowStatus($"正在按 {loaderLabel} 补全「{name}」的版本文件…");
        _loaderRepairing = true;
        try
        {
            // 补全必须作用在刚保存的版本上：按 Id 选中对应的行，避免期间切过版本而修到别的实例。
            var row = _vm.Instances.FirstOrDefault(item => item.Id == instance.Id);
            if (row is not null) _vm.Selected = row;
            await _vm.CheckAndRepairAsync();
        }
        catch (Exception ex)
        {
            AppServices.Log($"切换加载器后补全失败（{name}）：{ex}");
            ShowLoaderRepairFailure(name, "补全版本文件时出错：" + ex.Message);
            return;
        }
        finally
        {
            _loaderRepairing = false;
        }

        // 安装器会自动写入实际使用的加载器版本：同步回界面，避免下一次自动保存又检测到「未保存」。
        if (_instance is not null && string.Equals(_instance.Id, instance.Id, StringComparison.Ordinal))
        {
            _vm.InstanceLoader = NormalizeLoader(instance.Loader);
            _vm.InstanceLoaderVersion = instance.LoaderVersion ?? "";
            SyncLoaderOptions(instance.Loader);
        }

        var error = (_vm.ErrorText ?? "").Trim();
        if (string.Equals(instance.Status, "ready", StringComparison.OrdinalIgnoreCase))
        {
            _vm.ShowStatus($"「{name}」已切换到 {loaderLabel}，版本文件已补齐，可以启动。");
            RefreshHeaderAfterLoaderChange();
            return;
        }

        ShowLoaderRepairFailure(name, error.Length > 0 ? error : "安装流程没有返回具体原因，详见启动器日志。");
    }

    /// <summary>加载器补全失败：页面顶部写具体原因，页面可见时再弹一次提示（关窗过程中不弹）。</summary>
    private void ShowLoaderRepairFailure(string name, string reason)
    {
        _vm.ShowStatus($"「{name}」的加载器设置已保存，但补全版本文件失败：{reason}");
        var window = Owner;
        if (!IsLoaded || window is not { IsVisible: true })
        {
            // 页面已经不在前台（切页 / 关窗）：用主窗口 Toast 兜底，保证失败原因不会只剩日志。
            var brief = reason.Length > 120 ? reason[..120] + "…" : reason;
            try { MainWindow.ShowToast($"「{name}」补全版本文件失败：{brief}", warning: true); }
            catch { /* 主窗口已关闭：日志里已经记录了原因 */ }
            return;
        }
        MessageDialog.Show(window, "补全版本文件失败",
            $"「{name}」的加载器设置已经保存，但补全版本文件没有完成：\n\n{reason}\n\n"
            + "可以检查网络 / 下载源后，在本页「导出」分区点「检查并修复」重试。");
    }

    /// <summary>加载器切换 / 补全后刷新页头与概览（状态徽标、图标、加载器文案可能都变了）。</summary>
    private void RefreshHeaderAfterLoaderChange()
    {
        _instance = _store.ActiveInstance;
        if (_instance is null) return;
        HeaderMetaText.Text = HeaderMetaTextOf(_instance);
        ApplyStatusBadge(_instance);
        RefreshIconVisuals();
        BindOverview(_instance);
        // 「设置」分区正显示时，同步下拉里安装器自动写入的加载器版本（不清空已拉取的候选列表）。
        if (_section == SectionSettings && RequiresLoaderVersionPicker(NormalizeLoader(_instance.Loader)))
        {
            SyncLoaderVersionSelection();
        }
    }

    /// <summary>只同步下拉的选中项到 ViewModel 当前值，保留已拉取的候选版本列表。</summary>
    private void SyncLoaderVersionSelection()
    {
        var value = (_vm.InstanceLoaderVersion ?? "").Trim();
        _syncingLoaderVersion = true;
        try
        {
            if (value.Length > 0 && !_instanceLoaderVersions.Contains(value))
            {
                _instanceLoaderVersions.Insert(Math.Min(1, _instanceLoaderVersions.Count), value);
            }
            InstanceLoaderVersionCombo.SelectedItem = value.Length == 0 ? AutoLoaderVersionLabel : value;
        }
        finally
        {
            _syncingLoaderVersion = false;
        }
    }

    /// <summary>
    /// 自动保存「设置」分区（内存 / Java / 加载器 / JVM 与游戏参数）。
    /// 没有实际改动时直接返回，避免切分区 / 关窗口时反复写盘、刷状态提示。
    /// 加载器 / 加载器版本有变化时，保存后按新加载器补全版本文件（只改字段会让实例无法启动）。
    /// </summary>
    private void AutoSaveInstanceSettings()
    {
        if (_instance is null) return;
        if (!HasPendingInstanceSettings()) return;
        try
        {
            // 「0」与留空等价：都表示跟随全局内存设置（界面提示里是这么写的）。
            if (string.Equals((_vm.InstanceMemoryText ?? "").Trim(), "0", StringComparison.Ordinal))
            {
                _vm.InstanceMemoryText = "";
            }

            // 补全进行中：安装器会自己写入实际使用的加载器版本，不要用界面上的旧值覆盖它。
            if (_loaderRepairing) _vm.InstanceLoaderVersion = _instance.LoaderVersion ?? "";

            var previousLoader = NormalizeLoader(_instance.Loader);
            var previousLoaderVersion = (_instance.LoaderVersion ?? "").Trim();

            _vm.SaveInstanceSettings();
            if (!string.IsNullOrWhiteSpace(_vm.ErrorText)) return;

            _vm.Selected?.Refresh();
            _instance = _store.ActiveInstance;
            if (_instance is not null)
            {
                HeaderNameText.Text = string.IsNullOrWhiteSpace(_instance.Name) ? "未命名版本" : _instance.Name;
                HeaderMetaText.Text = HeaderMetaTextOf(_instance);
                BindOverview(_instance);
            }
            AppServices.NotifySettingsChanged();

            var currentLoader = NormalizeLoader(_instance?.Loader);
            SyncLoaderOptions(currentLoader);

            // 加载器或加载器版本变了：按新加载器补全版本文件，失败会把具体原因显示出来。
            var loaderChanged = !string.Equals(previousLoader, currentLoader, StringComparison.Ordinal)
                || (!string.Equals(currentLoader, "vanilla", StringComparison.Ordinal)
                    && !string.Equals(previousLoaderVersion, (_instance?.LoaderVersion ?? "").Trim(), StringComparison.Ordinal));
            if (loaderChanged && _instance is not null) _ = RepairAfterLoaderChangeAsync(_instance, previousLoader);
        }
        catch (Exception ex)
        {
            // 自动保存发生在切页 / 关窗过程中：失败只记日志，不要把异常抛进页面切换。
            AppServices.Log("自动保存版本设置失败：" + ex);
        }
    }

    /// <summary>「设置」分区是否有未保存的改动（只看界面上可编辑的字段）。</summary>
    private bool HasPendingInstanceSettings()
    {
        var instance = _instance;
        if (instance is null) return false;

        // 内存：「0」与留空都表示跟随全局，比较时统一当成空串。
        var memory = (instance.MemoryMb?.ToString() ?? "").Trim();
        var vmMemory = (_vm.InstanceMemoryText ?? "").Trim();
        if (vmMemory == "0") vmMemory = "";
        if (!string.Equals(memory, vmMemory, StringComparison.Ordinal)) return true;

        if (!string.Equals((instance.JavaPath ?? "").Trim(), (_vm.InstanceJavaPath ?? "").Trim(),
                StringComparison.Ordinal)) return true;
        if (!string.Equals((instance.JvmArgs ?? "").Trim(), (_vm.InstanceJvmArgs ?? "").Trim(),
                StringComparison.Ordinal)) return true;
        if (!string.Equals((instance.GameArgs ?? "").Trim(), (_vm.InstanceGameArgs ?? "").Trim(),
                StringComparison.Ordinal)) return true;

        var instanceLoader = string.IsNullOrWhiteSpace(instance.Loader) ? "vanilla" : instance.Loader.Trim().ToLowerInvariant();
        var vmLoader = string.IsNullOrWhiteSpace(_vm.InstanceLoader) ? "vanilla" : _vm.InstanceLoader.Trim().ToLowerInvariant();
        if (!string.Equals(instanceLoader, vmLoader, StringComparison.Ordinal)) return true;

        // 原版忽略加载器版本（保存时会清空），只有非原版才比较。
        return !string.Equals(instanceLoader, "vanilla", StringComparison.Ordinal)
               && !string.Equals((instance.LoaderVersion ?? "").Trim(), (_vm.InstanceLoaderVersion ?? "").Trim(),
                   StringComparison.Ordinal);
    }

    private void ResetInstanceSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        _vm.ResetInstanceSettings();
        _vm.Selected?.Refresh();
        if (_instance is not null) BindOverview(_instance);
        AppServices.NotifySettingsChanged();
    }

    /* ==================== 修改（名称 / 描述 / 图标 / 收藏） ==================== */

    /// <summary>
    /// 选择图片作为版本图标：复制到版本目录下的 icon.png，再把 Instance.IconPath 指向副本，
    /// 这样原图移动 / 删除都不会影响图标（PCL2 / HMCL 的做法）。
    /// </summary>
    private void PickIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择版本图标",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var dir = PageUi.InstanceDir(_store, _instance);
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "icon.png");
            var source = Path.GetFullPath(dialog.FileName);
            if (!string.Equals(source, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, target, overwrite: true);
            }

            _instance.IconPath = target;
            _store.Save();
            _vm.Selected?.Refresh();
            RefreshIconVisuals();
            SetEditStatus("图标已更新：" + target, isError: false);
            AppServices.NotifySettingsChanged();
        }
        catch (Exception ex)
        {
            SetEditStatus("设置图标失败：" + ex.Message, isError: true);
        }
    }

    private void UseAutoIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        _instance.IconPath = null;
        _store.Save();
        _vm.Selected?.Refresh();
        RefreshIconVisuals();
        SetEditStatus("已恢复为自动图标（与「版本」页相同的加载器 / 错误状态图标）。", isError: false);
        AppServices.NotifySettingsChanged();
    }

    /// <summary>
    /// 自动保存「修改」分区（名称 / 描述 / 收藏）：切换分区或离开本页时调用。
    /// 名称不合法（为空 / 含非法字符 / 重名）时只在分区里显示错误，不写盘；重命名只改显示名，不移动版本目录。
    /// </summary>
    private void AutoSaveBasicInfo()
    {
        if (_instance is null) return;
        if (!HasPendingBasicInfo()) return;
        try
        {
            var name = (EditNameBox.Text ?? "").Trim();
            var nameError = PageUi.InstanceNameError(name);
            if (nameError.Length > 0)
            {
                SetEditStatus(nameError, isError: true);
                return;
            }

            // 重名会让版本列表 / 收藏页难以区分，这里直接拒绝（大小写不敏感）。
            var duplicate = _store.Instances.FirstOrDefault(item =>
                !ReferenceEquals(item, _instance)
                && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (duplicate is not null)
            {
                SetEditStatus("已经有一个同名版本了，请换一个名称。", isError: true);
                return;
            }

            _instance.Name = name;
            _instance.Description = (EditDescriptionBox.Text ?? "").Trim();
            _instance.Favorite = FavoriteSwitch.IsChecked == true;
            _store.Save();

            // 版本名同时出现在页头、标题栏与侧边栏：Reload 刷新列表，NotifySettingsChanged 刷新 Shell。
            _vm.Selected?.Refresh();
            _vm.Reload();
            BindActiveInstance();
            SetEditStatus("版本信息已保存。", isError: false);
            AppServices.NotifySettingsChanged();
        }
        catch (Exception ex)
        {
            // 自动保存发生在切页 / 关窗过程中：失败只记日志，不要把异常抛进页面切换。
            AppServices.Log("自动保存版本信息失败：" + ex);
        }
    }

    /// <summary>「修改」分区是否有未保存的改动（名称 / 描述 / 收藏）。</summary>
    private bool HasPendingBasicInfo()
    {
        var instance = _instance;
        if (instance is null) return false;
        var name = (EditNameBox.Text ?? "").Trim();
        var description = (EditDescriptionBox.Text ?? "").Trim();
        var favorite = FavoriteSwitch.IsChecked == true;
        return !string.Equals((instance.Name ?? "").Trim(), name, StringComparison.Ordinal)
               || !string.Equals((instance.Description ?? "").Trim(), description, StringComparison.Ordinal)
               || instance.Favorite != favorite;
    }

    private void SetEditStatus(string message, bool isError)
    {
        EditStatusText.Text = message;
        EditStatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "RedBrush" : "MutedBrush");
    }

    /* ==================== Mod 管理 ==================== */

    private void ToggleMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ModRow row }) return;
        _vm.ToggleMod(row);
        UpdateModsState();
    }

    private void DeleteMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ModRow row }) return;
        if (!MessageDialog.Confirm(Owner, "删除模组", $"删除模组文件 {row.FileName}？", "删除", "取消")) return;
        _vm.DeleteMod(row);
        UpdateModsState();
    }

    private void OpenModsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        PageUi.OpenFolder(Path.Combine(PageUi.InstanceDir(_store, _instance), "mods"));
    }

    /// <summary>
    /// 模组行图标：从 jar 内的 icon.png / pack.png / assets/&lt;modid&gt;/icon.png 读取。
    /// 读取与解码都放到后台线程，XAML 里先画好通用占位图，读到图标后再盖上去（失败保留占位图）。
    /// </summary>
    private async void ModIcon_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image image || image.Tag is not string path || path.Length == 0) return;
        try
        {
            var bytes = await Task.Run(() => ModIconLoader.LoadIconBytes(path));
            if (bytes is null || bytes.Length == 0) return;
            // 等待期间列表可能被刷新 / 行被复用：确认这一行还是同一个文件再贴图。
            if (!string.Equals(image.Tag as string, path, StringComparison.Ordinal)) return;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
        }
        catch (Exception ex)
        {
            AppServices.Log($"读取模组图标失败：{path}（{ex.Message}）");
        }
    }

    /// <summary>
    /// 「下载模组」：不在本页新写下载界面，直接跳转到「下载 → 模组」，并把该页的目标版本与版本筛选
    /// 对齐到当前实例（复用 ResourcesView 已有的「目标版本 / 版本筛选 / 搜索安装」逻辑）。
    /// </summary>
    private void OpenModDownload_Click(object sender, RoutedEventArgs e)
    {
        var instance = _instance ?? _store.ActiveInstance;
        if (instance is null)
        {
            _vm.ShowStatus("当前没有选中版本，无法跳转到模组下载。");
            return;
        }
        if (Window.GetWindow(this) is not MainWindow main || main.DataContext is not ShellViewModel shell)
        {
            _vm.ShowStatus("无法打开下载页，请从左侧「下载 → 模组」进入。");
            return;
        }

        var entry = shell.NavItems.FirstOrDefault(item => item.Key == "download");
        var sub = entry?.Subs.FirstOrDefault(item => item.Key == "mod");
        if (entry is null || sub is null)
        {
            _vm.ShowStatus("下载页已经在设置里隐藏，打开下载入口后再试。");
            return;
        }

        // 跳转前先把本分区未保存的改动写回（含加载器变更后的补全），避免离开时丢设置。
        AutoSaveCurrentSection();
        shell.Navigate(entry, sub);

        // 导航后页面可能新建也可能复用缓存：统一按当前实例设置目标版本与版本筛选，再按筛选搜一次。
        if (shell.CurrentView is ResourcesView resources && resources.DataContext is ResourcesViewModel resourceVm)
        {
            var target = resourceVm.InstanceOptions.FirstOrDefault(item => item.Id == instance.Id);
            if (target is not null) resourceVm.SelectedInstance = target;
            if (!string.IsNullOrWhiteSpace(instance.Version)) resourceVm.VersionFilter = instance.Version.Trim();
            _ = SearchModDownloadAsync(resourceVm);
        }
    }

    /// <summary>
    /// 在模组下载页按当前实例的游戏版本搜一次。页面首次加载时可能已经发起了一次搜索（不带筛选），
    /// 这里等它结束后再搜一次，保证结果确实按实例版本筛选过（最多等 3 秒，之后照常搜索）。
    /// </summary>
    private static async Task SearchModDownloadAsync(ResourcesViewModel resourceVm)
    {
        try
        {
            for (var i = 0; i < 60 && resourceVm.IsLoading; i++) await Task.Delay(50);
            await resourceVm.SearchAsync();
        }
        catch (Exception ex)
        {
            // 搜索失败由下载页自己显示；这里只兜底记录，避免 async 任务把异常抛到 UI 线程外。
            AppServices.Log("跳转模组下载页后按版本筛选搜索失败：" + ex.Message);
        }
    }

    private void CheckConflicts_Click(object sender, RoutedEventArgs e)
    {
        var instance = _store.ActiveInstance;
        if (instance is null) return;
        var issues = ModScanner.Scan(_store, instance);
        if (issues.Count == 0)
        {
            MessageDialog.Show(Window.GetWindow(this), "检测冲突", "没有发现明显的模组冲突或缺失前置。");
            return;
        }
        new ConflictWindow(instance.Name, issues) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void RefreshMods_Click(object sender, RoutedEventArgs e)
    {
        _vm.LoadMods();
        UpdateModsState();
    }

    /// <summary>搜索框：只更新过滤词（隐藏不匹配的行），不重新读磁盘，输入时保持流畅。</summary>
    private void ModFilter_Changed(object sender, TextChangedEventArgs e)
    {
        // 构造期间 XAML 赋默认值时不触发；此时 _vm 也还没赋值
        if (!IsLoaded) return;
        _vm.ModFilterText = ModFilterBox.Text;
    }

    /// <summary>「全选」：按钮 Tag=true，只勾选当前过滤结果里可见的模组。</summary>
    private void SelectAllMods_Click(object sender, RoutedEventArgs e) => SelectVisibleMods(sender);

    /// <summary>「全不选」：按钮 Tag=false，只取消勾选当前过滤结果里可见的模组。</summary>
    private void SelectNoneMods_Click(object sender, RoutedEventArgs e) => SelectVisibleMods(sender);

    /// <summary>从按钮 Tag（true / false）决定勾选还是取消勾选，避免两个处理器写重复逻辑。</summary>
    private void SelectVisibleMods(object sender)
    {
        if (sender is not FrameworkElement element) return;
        // Tag 在 XAML 里写的是字符串 "true" / "false"；若被解析成 bool 也能正确识别
        var selected = element.Tag switch
        {
            bool flag => flag,
            string text => bool.TryParse(text, out var parsed) && parsed,
            _ => false,
        };
        _vm.SelectAllMods(selected);
    }

    /// <summary>批量操作前检查有没有勾选；没有就写状态提示，避免点下去毫无反馈。</summary>
    private bool EnsureModsSelected()
    {
        if (_vm.Mods.Any(row => row.IsSelected)) return true;
        _vm.ShowStatus("请先勾选要操作的模组。");
        return false;
    }

    private void BatchEnableMods_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureModsSelected()) return;
        _vm.EnableSelectedMods();
        UpdateModsState();
    }

    private void BatchDisableMods_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureModsSelected()) return;
        _vm.DisableSelectedMods();
        UpdateModsState();
    }

    private void BatchDeleteMods_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureModsSelected()) return;
        var count = _vm.Mods.Count(row => row.IsSelected);
        if (!MessageDialog.Confirm(Window.GetWindow(this), "批量删除模组",
                $"确定删除选中的 {count} 个模组文件吗？此操作不可恢复。", "删除", "取消")) return;
        _vm.DeleteSelectedMods();
        UpdateModsState();
    }

    /// <summary>
    /// 模组汉化（CFPA）：下载与当前版本匹配的汉化资源包并自动启用。
    /// 下载 / 校验都在后台线程完成（服务内部 ConfigureAwait(false)），这里只负责按钮状态与状态文案。
    /// </summary>
    private async void InstallLanguagePack_Click(object sender, RoutedEventArgs e)
    {
        var instance = _instance;
        if (instance is null)
        {
            LanguagePackStatus.Text = "当前没有选中版本，无法安装汉化包。";
            return;
        }

        InstallLanguagePackButton.IsEnabled = false;
        LanguagePackStatus.Text = "正在准备安装汉化包…";
        try
        {
            var progress = new Progress<string>(text => LanguagePackStatus.Text = text);
            var result = await ModLanguagePackService.InstallAsync(_store, instance, progress);
            LanguagePackStatus.Text = result.Message;
        }
        catch (Exception ex)
        {
            // 服务内部已统一捕获异常；这里只是兜底，避免 async void 把异常抛给 UI 线程。
            LanguagePackStatus.Text = "安装汉化包失败：" + ex.Message;
            AppServices.Log("安装 CFPA 汉化包失败：" + ex.Message);
        }
        finally
        {
            InstallLanguagePackButton.IsEnabled = true;
        }
    }

    /* ==================== 模组更新（Modrinth） ==================== */

    /// <summary>最近一次「检查更新」得到的可更新模组；null 表示还没查过。</summary>
    private List<ModUpdate>? _modUpdates;

    /// <summary>检查 / 更新进行中的防重入标记：串行替换文件，避免同时写同一个 mods 目录。</summary>
    private bool _modUpdateBusy;

    /// <summary>在 Modrinth 上按 SHA1 查一遍 mods 目录里的模组，结果显示到「可更新的模组」区域。</summary>
    private async void CheckModUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_modUpdateBusy) return;
        var instance = _instance;
        if (instance is null)
        {
            _vm.ShowStatus("当前没有选中版本，无法检查模组更新。");
            return;
        }

        var modsDir = Path.Combine(PageUi.InstanceDir(_store, instance), "mods");
        if (!Directory.Exists(modsDir))
        {
            // 没有 mods 目录就不发请求：提示先装模组，结果区保持隐藏。
            ResetModUpdates();
            _vm.ShowStatus("这个版本还没有 mods 文件夹，先把模组放进 mods 目录再检查更新。");
            return;
        }

        // 原版 / 未指定加载器时不按加载器过滤（原版没有模组生态），交给 Modrinth 按游戏版本匹配。
        var loader = string.IsNullOrWhiteSpace(instance.Loader)
                     || string.Equals(instance.Loader, "vanilla", StringComparison.OrdinalIgnoreCase)
            ? null
            : instance.Loader;

        SetModUpdateBusy(true);
        _vm.ShowStatus("正在检查模组更新…");
        try
        {
            // CheckUpdatesAsync 会对每个 jar 算 SHA1（同步 IO），放到后台线程避免检查时界面卡顿。
            var updates = await Task.Run(() => AppServices.Modrinth.CheckUpdatesAsync(
                modsDir, instance.Version, loader, _store.Settings.ModUpdateChannel));

            // 等待期间切换了版本：这一批结果已经过时，直接丢弃，不覆盖新版本的界面。
            if (!ReferenceEquals(_instance, instance)) return;

            _modUpdates = updates;
            BindModUpdates();
            _vm.ShowStatus(updates.Count == 0
                ? "所有模组已是最新版本"
                : $"发现 {updates.Count} 个可更新的模组");
        }
        catch (Exception ex)
        {
            // CheckUpdatesAsync 内部已吞掉网络异常；这里兜底，避免 async void 把异常抛给 UI 线程。
            AppServices.Log("检查模组更新失败：" + ex);
            _modUpdates = null;
            BindModUpdates();
            _vm.ShowStatus("检查模组更新失败：" + ex.Message);
        }
        finally
        {
            SetModUpdateBusy(false);
        }
    }

    /// <summary>单个模组更新：确认后下载并替换旧文件，成功则从结果列表里移除。</summary>
    private async void ApplyModUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_modUpdateBusy) return;
        if (sender is not FrameworkElement { Tag: ModUpdate update }) return;
        if (!MessageDialog.Confirm(Owner, "更新模组",
                $"更新「{update.FileName}」到 {update.Version}？\n会下载新版本并替换旧文件；旧文件被占用时保留。",
                "更新", "取消"))
        {
            return;
        }

        SetModUpdateBusy(true);
        _vm.ShowStatus($"正在更新 {update.FileName}…");
        try
        {
            var ok = await AppServices.Modrinth.ApplyUpdateAsync(update);
            if (!ok)
            {
                _vm.ShowStatus($"更新 {update.FileName} 失败，详见启动器日志");
                return;
            }

            _modUpdates?.Remove(update);
            BindModUpdates();
            _vm.LoadMods();
            UpdateModsState();
            _vm.ShowStatus($"已更新 {update.FileName}");
        }
        catch (Exception ex)
        {
            // ApplyUpdateAsync 内部已捕获下载 / 校验异常；这里只兜底 UI 线程。
            AppServices.Log($"更新模组失败（{update.FileName}）：{ex}");
            _vm.ShowStatus("更新模组失败：" + ex.Message);
        }
        finally
        {
            SetModUpdateBusy(false);
        }
    }

    /// <summary>全部更新：串行逐个替换，单个失败不中断后面的模组，最后汇报成功 / 失败数量。</summary>
    private async void ApplyAllModUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_modUpdateBusy) return;
        var pending = _modUpdates?.ToList();
        if (pending is null || pending.Count == 0) return;
        if (!MessageDialog.Confirm(Owner, "更新全部模组",
                $"依次更新 {pending.Count} 个模组？\n会逐个下载并替换旧文件，期间不要关闭启动器。",
                "全部更新", "取消"))
        {
            return;
        }

        SetModUpdateBusy(true);
        var succeeded = 0;
        var failed = 0;
        try
        {
            foreach (var update in pending)
            {
                _vm.ShowStatus($"正在更新 {update.FileName}（{succeeded + failed + 1}/{pending.Count}）…");
                bool ok;
                try
                {
                    ok = await AppServices.Modrinth.ApplyUpdateAsync(update);
                }
                catch (Exception ex)
                {
                    // 单个模组出错不影响后面的：记日志后按失败计数。
                    AppServices.Log($"更新模组失败（{update.FileName}）：{ex}");
                    ok = false;
                }

                if (ok)
                {
                    succeeded++;
                    _modUpdates?.Remove(update);
                }
                else
                {
                    failed++;
                }
                // 每处理完一个就重绑一次，失败的行留在列表里方便重试。
                BindModUpdates();
            }

            _vm.LoadMods();
            UpdateModsState();
            _vm.ShowStatus($"已更新 {succeeded} 个，失败 {failed} 个");
        }
        catch (Exception ex)
        {
            AppServices.Log("批量更新模组失败：" + ex);
            _vm.ShowStatus("批量更新模组失败：" + ex.Message);
        }
        finally
        {
            SetModUpdateBusy(false);
        }
    }

    /// <summary>「关闭」按钮：只隐藏更新结果区域，不删除任何文件。</summary>
    private void CloseModUpdates_Click(object sender, RoutedEventArgs e)
    {
        ModUpdatesCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>重新绑定更新结果列表：List 不是可观察集合，先清空 ItemsSource 再赋回同一实例。</summary>
    private void BindModUpdates()
    {
        var updates = _modUpdates ?? new List<ModUpdate>();
        ModUpdatesList.ItemsSource = null;
        ModUpdatesList.ItemsSource = updates;
        ModUpdatesSummary.Text = $"{updates.Count} 个";
        // 没有结果（或已全部更新完）时整块收起，界面回到「只有 Mod 列表」的干净状态。
        ModUpdatesCard.Visibility = updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>清空更新结果并收起区域；切换版本 / 没有 mods 目录时调用。</summary>
    private void ResetModUpdates()
    {
        _modUpdates = null;
        ModUpdatesList.ItemsSource = null;
        ModUpdatesSummary.Text = string.Empty;
        ModUpdatesCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>检查 / 更新期间禁用相关按钮，防止并发请求或重复点击造成文件互相覆盖。</summary>
    private void SetModUpdateBusy(bool busy)
    {
        _modUpdateBusy = busy;
        CheckModUpdatesButton.IsEnabled = !busy;
        ApplyAllModUpdatesButton.IsEnabled = !busy;
        ModUpdatesList.IsEnabled = !busy;
    }

    /* ==================== 资源包（只看本地目录，不改 options.txt 的启用列表） ==================== */

    /// <summary>当前版本的 resourcepacks 目录。</summary>
    private string ResourcePacksDir(Instance instance)
        => Path.Combine(PageUi.InstanceDir(_store, instance), "resourcepacks");

    /// <summary>切换版本 / 重新绑定后清空资源包列表，避免短暂显示上一个版本的文件。</summary>
    private void ClearResourcePacks()
    {
        // 批次号 +1：让还在后台跑的扫描结果作废，不会写进新版本的列表。
        _resourcePackScanVersion++;
        _resourcePacks.Clear();
        ResourcePackEmpty.Visibility = Visibility.Collapsed;
        ResourcePackStatus.Text = string.Empty;
    }

    /// <summary>
    /// 扫描当前版本的 resourcepacks：列出 .zip 资源包与解压后的文件夹（名称 / 大小 / 修改时间）。
    /// 目录读取与文件夹大小统计放在后台线程；连续刷新时只采用最后一次的结果。
    /// </summary>
    private async Task RefreshResourcePacksAsync(bool manual = false)
    {
        var instance = _instance;
        if (instance is null)
        {
            _resourcePacks.Clear();
            ResourcePackEmpty.Visibility = Visibility.Collapsed;
            ResourcePackStatus.Text = "当前没有选中版本，无法读取资源包。";
            return;
        }

        var dir = ResourcePacksDir(instance);
        var scanVersion = ++_resourcePackScanVersion;
        ResourcePackStatus.Text = "正在读取资源包目录…";
        var (items, dirExists, error) = await Task.Run(() => ScanResourcePacks(dir));

        // 等待期间切换了版本 / 又刷新了一次：这一批结果已经过时，直接丢弃。
        if (scanVersion != _resourcePackScanVersion) return;
        if (_instance is null || !string.Equals(_instance.Id, instance.Id, StringComparison.Ordinal)) return;

        _resourcePacks.Clear();
        foreach (var item in items) _resourcePacks.Add(item);

        var files = items.Count(item => !item.IsFolder);
        var folders = items.Count - files;
        var totalBytes = items.Sum(item => item.Bytes);
        if (!string.IsNullOrWhiteSpace(error))
        {
            ResourcePackStatus.Text = "读取资源包目录失败：" + error;
        }
        else if (!dirExists)
        {
            ResourcePackStatus.Text = "这个版本还没有 resourcepacks 文件夹：点「打开目录」会自动创建，放入资源包后再点「刷新」。";
        }
        else if (items.Count == 0)
        {
            ResourcePackStatus.Text = "resourcepacks 目录里还没有资源包：支持 .zip 与解压后的文件夹。";
        }
        else
        {
            ResourcePackStatus.Text = $"共 {items.Count} 项（{files} 个 .zip / {folders} 个文件夹）· 合计 {FormatSize(totalBytes)}"
                + (manual ? " · 已刷新" : "");
        }
        ResourcePackEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>后台线程扫描 resourcepacks：只收 .zip 文件与文件夹，文件夹大小递归统计（无权限的项跳过）。</summary>
    private static (List<ResourcePackItem> Items, bool DirExists, string Error) ScanResourcePacks(string dir)
    {
        var items = new List<ResourcePackItem>();
        try
        {
            if (!Directory.Exists(dir)) return (items, false, "");

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (!file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                FileInfo info;
                try { info = new FileInfo(file); } catch { continue; }
                if (!info.Exists) continue;
                items.Add(new ResourcePackItem
                {
                    FullPath = info.FullName,
                    FileName = info.Name,
                    IsFolder = false,
                    Bytes = info.Length,
                    SizeText = FormatSize(info.Length),
                    TimeText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                });
            }

            foreach (var folder in Directory.EnumerateDirectories(dir))
            {
                DirectoryInfo info;
                try { info = new DirectoryInfo(folder); } catch { continue; }
                if (!info.Exists) continue;
                var bytes = FolderBytes(info);
                items.Add(new ResourcePackItem
                {
                    FullPath = info.FullName,
                    FileName = info.Name,
                    IsFolder = true,
                    Bytes = bytes,
                    SizeText = FormatSize(bytes),
                    TimeText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                });
            }
        }
        catch (Exception ex)
        {
            return (items, true, ex.Message);
        }

        items.Sort((left, right) => string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase));
        return (items, true, "");
    }

    /// <summary>递归统计文件夹大小：被占用 / 无权限的文件跳过，不让一个坏文件打断整个扫描。</summary>
    private static long FolderBytes(DirectoryInfo info)
    {
        long total = 0;
        try
        {
            foreach (var file in info.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try { total += file.Length; } catch { /* 文件被占用 / 无权限：跳过 */ }
            }
        }
        catch
        {
            /* 目录不可读：返回已经统计到的部分 */
        }
        return total;
    }

    private void OpenResourcePacksFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        var dir = ResourcePacksDir(_instance);
        PageUi.OpenFolder(dir);
        ResourcePackStatus.Text = "已打开资源包目录：" + dir;
    }

    private void RefreshResourcePacks_Click(object sender, RoutedEventArgs e) => _ = RefreshResourcePacksAsync(manual: true);

    /// <summary>列表里「打开文件夹」：文件打开所在目录，文件夹直接打开自身。</summary>
    private void OpenResourcePackFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ResourcePackItem item }) return;
        var dir = item.IsFolder ? item.FullPath : Path.GetDirectoryName(item.FullPath);
        PageUi.OpenFolder(dir);
        ResourcePackStatus.Text = "已打开：" + (string.IsNullOrWhiteSpace(dir) ? item.FullPath : dir);
    }

    /// <summary>删除资源包：先确认，再删文件 / 整个文件夹（不可恢复，不进入回收站）。</summary>
    private async void DeleteResourcePack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ResourcePackItem item }) return;
        if (_instance is null || !IsSafeResourcePackTarget(item.FullPath))
        {
            ResourcePackStatus.Text = "这个条目不在当前版本的 resourcepacks 目录里，已拒绝删除。";
            return;
        }

        var exists = item.IsFolder ? Directory.Exists(item.FullPath) : File.Exists(item.FullPath);
        if (!exists)
        {
            ResourcePackStatus.Text = "这个条目已经不存在，列表已刷新。";
            await RefreshResourcePacksAsync();
            return;
        }

        var message = item.IsFolder
            ? $"删除资源包文件夹「{item.FileName}」？\n\n文件夹里的所有文件都会被删除，且无法恢复（不会进入回收站）。"
            : $"删除资源包「{item.FileName}」？\n\n删除后无法恢复（不会进入回收站）。";
        if (!MessageDialog.Confirm(Owner, "删除资源包", message, "删除", "取消")) return;

        try
        {
            if (item.IsFolder) Directory.Delete(item.FullPath, recursive: true);
            else File.Delete(item.FullPath);
        }
        catch (Exception ex)
        {
            ResourcePackStatus.Text = "删除失败：" + ex.Message;
            return;
        }

        await RefreshResourcePacksAsync();
        ResourcePackStatus.Text = $"已删除资源包「{item.FileName}」。";
    }

    /// <summary>删除保险：目标必须严格位于当前版本的 resourcepacks 目录内，且不是目录本身。</summary>
    private bool IsSafeResourcePackTarget(string path)
    {
        if (_instance is null) return false;
        var full = SafeFullPath(path);
        if (full.Length == 0) return false;
        var dir = SafeFullPath(ResourcePacksDir(_instance));
        if (dir.Length == 0 || !IsUnder(full, dir)) return false;
        return !IsSameDirectory(full, dir);
    }

    /* ==================== 截图（从工具页移过来，只看本地目录） ==================== */

    /// <summary>切到截图分区时扫描一次；目录不可读只提示并记日志，不把异常抛到切页动画里。</summary>
    private void RefreshScreenshots()
    {
        try
        {
            RebuildScreenshots();
        }
        catch (Exception ex)
        {
            ScreenshotStatus.Text = "扫描截图失败：" + ex.Message;
            AppServices.Log("版本设置页扫描截图失败：" + ex.Message);
        }
    }

    private void RescanScreenshots_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RebuildScreenshots();
        }
        catch (Exception ex)
        {
            ScreenshotStatus.Text = "扫描截图失败：" + ex.Message;
            return;
        }

        ScreenshotStatus.Text = _screenshotAll.Count == 0
            ? "还没有截图：进入游戏后按 F2 截图，截图会出现在这里。"
            : $"已重新扫描：共 {_screenshotAll.Count} 张截图。";
    }

    /// <summary>汇总游戏根目录与所有版本 screenshots 里的截图（数量 / 占用 / 最近 8 张）。</summary>
    private void RebuildScreenshots()
    {
        _screenshotAll.Clear();
        _screenshotRecent.Clear();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var root = PageUi.GameRoot(_store);

        ScanScreenshotDir(Path.Combine(root, "screenshots"), "游戏根目录", seen, errors);
        foreach (var instance in _store.Instances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            if (IsSameDirectory(instanceDir, root)) continue;
            var name = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
            var version = string.IsNullOrWhiteSpace(instance.Version) ? "" : " · " + instance.Version;
            ScanScreenshotDir(Path.Combine(instanceDir, "screenshots"),
                $"{name}{version} · {PageUi.LoaderLabel(instance.Loader)}", seen, errors);
        }

        _screenshotAll.Sort((left, right) => right.Time.CompareTo(left.Time));
        ScreenshotCountText.Text = _screenshotAll.Count.ToString();
        ScreenshotSizeText.Text = FormatSize(_screenshotAll.Sum(item => item.Bytes));
        ScreenshotLatestText.Text = _screenshotAll.Count == 0 ? "暂无" : _screenshotAll[0].TimeText;
        foreach (var item in _screenshotAll.Take(8)) _screenshotRecent.Add(item);

        ScreenshotStatus.Text = errors.Count == 0
            ? (_screenshotAll.Count == 0
                ? "还没有截图：进入游戏后按 F2 截图，截图会出现在这里。"
                : "统计完成；到「游戏 → 游戏截图」页可以放大浏览与删除截图。")
            : "部分截图目录读取失败：" + string.Join("；", errors);
    }

    private void ScanScreenshotDir(string dir, string label, HashSet<string> seen, List<string> errors)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                var extension = Path.GetExtension(path);
                if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fullPath = SafeFullPath(path);
                if (fullPath.Length == 0 || !seen.Add(fullPath)) continue;
                FileInfo info;
                try
                {
                    info = new FileInfo(fullPath);
                }
                catch
                {
                    continue;
                }
                if (!info.Exists) continue;

                _screenshotAll.Add(new ScreenshotEntry
                {
                    FullPath = fullPath,
                    FileName = Path.GetFileName(fullPath),
                    InstanceLabel = label,
                    Time = info.LastWriteTime,
                    TimeText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    Bytes = info.Length,
                    SizeText = FormatSize(info.Length),
                });
            }
        }
        catch (Exception ex)
        {
            errors.Add($"{dir}（{ex.Message}）");
            AppServices.Log($"读取截图目录失败：{dir}（{ex.Message}）");
        }
    }

    /// <summary>打开当前版本的 screenshots 目录；没有版本时打开游戏根目录的。</summary>
    private void OpenScreenshotsFolder_Click(object sender, RoutedEventArgs e)
    {
        var instance = _instance ?? _store.ActiveInstance;
        var dir = instance is null
            ? Path.Combine(PageUi.GameRoot(_store), "screenshots")
            : Path.Combine(PageUi.InstanceDir(_store, instance), "screenshots");
        PageUi.OpenFolder(dir);
        ScreenshotStatus.Text = instance is null
            ? "已打开游戏根目录的 screenshots 文件夹。"
            : $"已打开「{instance.Name}」的 screenshots 文件夹。";
    }

    /* ==================== 投影（从工具页移过来，扫描所有版本的 schematics） ==================== */

    /// <summary>切到投影分区时扫描一次；失败只提示并记日志。</summary>
    private void RefreshSchematics()
    {
        try
        {
            RebuildSchematics();
        }
        catch (Exception ex)
        {
            SchematicStatus.Text = "扫描投影文件失败：" + ex.Message;
            AppServices.Log("版本设置页扫描投影失败：" + ex.Message);
        }
    }

    private void RescanSchematics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RebuildSchematics();
        }
        catch (Exception ex)
        {
            SchematicStatus.Text = "扫描投影文件失败：" + ex.Message;
        }
    }

    private void SchematicSearch_Changed(object sender, TextChangedEventArgs e)
    {
        // TextBox 可能先于列表区域创建，初始化期间忽略。
        if (SchematicStatus is null || SchematicEmpty is null) return;
        ApplySchematicFilter();
    }

    private void RebuildSchematics()
    {
        _schematicsAll.Clear();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = PageUi.GameRoot(_store);
        ScanSchematicDir(Path.Combine(root, "schematics"), "游戏根目录", seen);
        foreach (var instance in _store.Instances)
        {
            var instanceDir = PageUi.InstanceDir(_store, instance);
            if (IsSameDirectory(instanceDir, root)) continue;
            var name = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
            var version = string.IsNullOrWhiteSpace(instance.Version) ? "" : " · " + instance.Version;
            ScanSchematicDir(Path.Combine(instanceDir, "schematics"),
                $"{name}{version} · {PageUi.LoaderLabel(instance.Loader)}", seen);
        }

        _schematicsAll.Sort((left, right) => string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase));
        ApplySchematicFilter();
    }

    private void ScanSchematicDir(string dir, string label, HashSet<string> seen)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                var extension = Path.GetExtension(path);
                if (!SchematicExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) continue;

                var fullPath = SafeFullPath(path);
                if (fullPath.Length == 0 || !seen.Add(fullPath)) continue;
                FileInfo info;
                try
                {
                    info = new FileInfo(fullPath);
                }
                catch
                {
                    continue;
                }
                if (!info.Exists) continue;

                _schematicsAll.Add(new SchematicItem
                {
                    FullPath = fullPath,
                    FileName = Path.GetFileName(fullPath),
                    InstanceLabel = label,
                    Bytes = info.Length,
                    SizeText = FormatSize(info.Length),
                    TimeText = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                });
            }
        }
        catch (Exception ex)
        {
            AppServices.Log($"读取投影目录失败：{dir}（{ex.Message}）");
        }
    }

    private void ApplySchematicFilter()
    {
        var query = (SchematicSearchBox.Text ?? "").Trim();
        _schematics.Clear();
        foreach (var item in _schematicsAll)
        {
            if (query.Length > 0
                && item.FileName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                && item.InstanceLabel.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }
            _schematics.Add(item);
        }

        var totalBytes = _schematicsAll.Sum(item => item.Bytes);
        SchematicStatus.Text = _schematicsAll.Count == 0
            ? ""
            : query.Length > 0
                ? $"匹配 {_schematics.Count} / {_schematicsAll.Count} 个投影文件 · 共 {FormatSize(totalBytes)}"
                : $"共 {_schematicsAll.Count} 个投影文件 · {FormatSize(totalBytes)}";
        SchematicEmpty.Visibility = _schematics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SchematicEmpty.Text = _schematicsAll.Count == 0
            ? "还没有找到投影文件。把 .schem / .litematic / .schematic 放进版本的 schematics 文件夹后再刷新。"
            : "没有匹配的投影文件，换个搜索词试试。";
    }

    private void OpenSchematicFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SchematicItem item }) return;
        var dir = Path.GetDirectoryName(item.FullPath);
        PageUi.OpenFolder(dir);
        SchematicStatus.Text = "已打开：" + (string.IsNullOrWhiteSpace(dir) ? item.FullPath : dir);
    }

    private void DeleteSchematic_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SchematicItem item }) return;
        if (!IsSafeSchematicTarget(item.FullPath))
        {
            SchematicStatus.Text = "这个文件不是版本 schematics 目录里的投影文件，已拒绝删除。";
            return;
        }
        if (!File.Exists(item.FullPath))
        {
            SchematicStatus.Text = "文件已经不存在，列表已刷新。";
            RebuildSchematics();
            return;
        }
        if (!MessageDialog.Confirm(Owner, "删除投影",
                $"确定删除投影文件「{item.FileName}」吗？\n\n删除后无法恢复（不会进入回收站）。", "删除", "取消"))
        {
            return;
        }

        try
        {
            File.Delete(item.FullPath);
        }
        catch (Exception ex)
        {
            SchematicStatus.Text = "删除失败：" + ex.Message;
            return;
        }

        RebuildSchematics();
        SchematicStatus.Text = $"已删除投影文件「{item.FileName}」。";
    }

    /// <summary>投影删除保险：必须是 schematics 目录里的 .schem / .litematic / .schematic。</summary>
    private bool IsSafeSchematicTarget(string path)
    {
        var full = SafeFullPath(path);
        if (full.Length == 0) return false;
        if (!SchematicExtensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase)) return false;
        var parent = Path.GetFileName(Path.GetDirectoryName(full));
        if (!string.Equals(parent, "schematics", StringComparison.OrdinalIgnoreCase)) return false;

        var root = PageUi.GameRoot(_store);
        if (IsUnder(full, Path.Combine(root, "schematics"))) return true;
        return _store.Instances.Any(instance => IsUnder(full, Path.Combine(PageUi.InstanceDir(_store, instance), "schematics")));
    }

    /* ==================== 截图 / 投影的公共小工具 ==================== */

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024.0 / 1024.0:0.00} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    private static string SafeFullPath(string? path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path);
        }
        catch
        {
            return "";
        }
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var fullRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullRoot.Length == 0) return false;
            return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
                   || fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameDirectory(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /* ==================== 导出 / 高级管理 ==================== */

    /// <summary>导出启动脚本：与真实启动共用同一套准备流程，脚本里带账户令牌，导出前后都要提醒。</summary>
    private async void ExportLaunchScript_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        var account = _store.ActiveAccount;
        if (account is null)
        {
            MessageDialog.Show(Owner, "导出启动脚本", "请先在账户页添加账户，再导出启动脚本。");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出启动脚本",
            Filter = "批处理脚本 (*.bat;*.cmd)|*.bat;*.cmd|所有文件 (*.*)|*.*",
            FileName = Paths.SafeFolderName(_instance.Name) + ".bat",
            DefaultExt = ".bat",
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true) return;
        if (!MessageDialog.Confirm(Owner, "导出启动脚本",
                "脚本包含当前账户的登录令牌，请勿分享给他人。继续？", "导出", "取消"))
        {
            return;
        }

        try
        {
            var instance = _instance!;
            var progress = new Progress<LaunchProgress>(p => _vm.ShowStatus("准备启动脚本：" + p.Detail));
            var result = await AppServices.Launcher.ExportLaunchScriptAsync(
                instance, account, dialog.FileName, progress);
            if (result.Ok)
            {
                _vm.ShowStatus("已导出启动脚本：" + result.Path);
                MessageDialog.Show(Owner, "导出启动脚本",
                    $"已导出启动脚本：\n{result.Path}\n\n脚本包含账户令牌，请勿分享给他人。");
            }
            else
            {
                _vm.ShowStatus("");
                MessageDialog.Show(Owner, "导出启动脚本", result.Error ?? "导出启动脚本失败。");
            }
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Owner, "导出启动脚本", "导出启动脚本失败：" + ex.Message);
        }
    }

    private async void ExportModpack_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出整合包",
            Filter = "Modrinth 整合包 (*.mrpack)|*.mrpack",
            FileName = $"{Paths.SafeFolderName(_instance.Name)}-{Paths.SafeFolderName(_instance.Version, "version")}.mrpack",
            DefaultExt = ".mrpack",
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var instance = _instance!;
            var progress = new Progress<string>(text => _vm.ShowStatus("导出整合包：" + text));
            var result = await ModpackExporter.ExportAsync(_store, instance, dialog.FileName, progress);
            if (result.Ok)
            {
                var extra = result.ManualFiles.Count > 0
                    ? $"\n\n{result.ManualFiles.Count} 个文件无法在 Modrinth 找到，已放进 overrides 一起打包。"
                    : "";
                _vm.ShowStatus("已导出整合包：" + result.Path);
                MessageDialog.Show(Owner, "导出整合包",
                    $"已导出整合包：\n{result.Path}\n\nModrinth 索引文件：{result.IndexedFiles} 个，覆盖文件：{result.OverrideFiles} 个。{extra}");
            }
            else
            {
                MessageDialog.Show(Owner, "导出整合包", result.Error ?? "导出整合包失败。");
            }
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Owner, "导出整合包", "导出整合包失败：" + ex.Message);
        }
    }

    /// <summary>检查并修复：复用版本页的安装流程（重新补齐缺失的版本文件），进度显示在本页「导出」分区。</summary>
    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        EnsureVmSelection();
        if (string.IsNullOrWhiteSpace(_instance.Version))
        {
            MessageDialog.Show(Owner, "检查并修复", "这个版本还没有指定 Minecraft 版本，无法检查修复。");
            return;
        }

        try
        {
            await _vm.CheckAndRepairAsync();
        }
        catch (Exception ex)
        {
            MessageDialog.Show(Owner, "检查并修复", "检查修复失败：" + ex.Message);
        }

        _instance = _store.ActiveInstance;
        if (_instance is null) { BindActiveInstance(); return; }
        HeaderMetaText.Text = HeaderMetaTextOf(_instance);
        ApplyStatusBadge(_instance);
        BindOverview(_instance);
    }

    /// <summary>删除版本：只删除启动器里的版本记录（不删游戏文件），然后回到版本页。</summary>
    private void DeleteInstance_Click(object sender, RoutedEventArgs e)
    {
        if (_instance is null) return;
        var instance = _instance;
        if (!MessageDialog.Confirm(Owner, "删除版本",
                $"确定删除版本「{instance.Name}」吗？\n只删除启动器里的版本记录，不会删除已下载的游戏文件。",
                "删除", "取消"))
        {
            return;
        }

        _store.Instances.Remove(instance);
        if (string.Equals(_store.Data.ActiveInstanceId, instance.Id, StringComparison.Ordinal))
        {
            _store.Data.ActiveInstanceId = _store.Instances.FirstOrDefault()?.Id;
        }
        _store.Save();
        AppServices.NotifySettingsChanged();

        (Window.GetWindow(this) as MainWindow)?.NavigateTo("instances");

        // 导航不可用（例如「版本」入口被隐藏）时也要让页面立刻切到下一个版本 / 空态。
        _vm.RefreshFromStore();
        BindActiveInstance();
        ApplySection(SectionOverview, scrollToTop: true);
    }

    /// <summary>保证 ViewModel 的 Selected 就是当前版本，避免导出 / 修复操作作用到别的版本上。</summary>
    private void EnsureVmSelection()
    {
        if (_instance is null) return;
        var row = _vm.Instances.FirstOrDefault(item => item.Id == _instance.Id);
        if (row is not null && !ReferenceEquals(_vm.Selected, row)) _vm.Selected = row;
    }

    /* ==================== 列表项模型 ==================== */

    /// <summary>「设置」分区的加载器 chip：Key 直接写入 Instance.Loader，IsSelected 控制高亮。</summary>
    public sealed class InstanceLoaderChip : PageVmBase
    {
        public string Key { get; init; } = "vanilla";
        public string Label { get; init; } = "原版";

        private bool _isSelected;

        /// <summary>是否是当前选中的加载器（按钮高亮绑定它）。</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }
    }

    /// <summary>资源包列表里的一项：.zip 资源包或解压后的文件夹。</summary>
    public sealed class ResourcePackItem
    {
        public string FullPath { get; init; } = "";
        public string FileName { get; init; } = "";
        public bool IsFolder { get; init; }
        public long Bytes { get; init; }
        public string SizeText { get; init; } = "";
        public string TimeText { get; init; } = "";

        /// <summary>左侧小图标用的字符：文件夹与压缩包区分开。</summary>
        public string Glyph => IsFolder ? "▤" : "▣";

        /// <summary>列表里显示的一行元信息。</summary>
        public string MetaText => $"{(IsFolder ? "文件夹" : "资源包")} · {SizeText} · {TimeText}";
    }

    /// <summary>截图统计 / 最近截图列表里的一项。</summary>
    public sealed class ScreenshotEntry
    {
        public string FullPath { get; init; } = "";
        public string FileName { get; init; } = "";
        public string InstanceLabel { get; init; } = "";
        public DateTime Time { get; init; }
        public string TimeText { get; init; } = "";
        public long Bytes { get; init; }
        public string SizeText { get; init; } = "";
    }

    /// <summary>投影列表里的一项：文件名 / 所属版本 / 大小 / 完整路径。</summary>
    public sealed class SchematicItem
    {
        public string FullPath { get; init; } = "";
        public string FileName { get; init; } = "";
        public string InstanceLabel { get; init; } = "";
        public long Bytes { get; init; }
        public string SizeText { get; init; } = "";
        public string TimeText { get; init; } = "";

        /// <summary>列表里显示的一行元信息。</summary>
        public string MetaText => $"{InstanceLabel} · {SizeText} · {TimeText}";
    }
}
