using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using LivelyCraft.Controls;
using LivelyCraft.Models;
using LivelyCraft.Services;
using LivelyCraft.ViewModels;

namespace LivelyCraft.Views;

/// <summary>
/// 社区资源详情卡片（内置模态层的 UserControl）：
/// 项目信息、可用版本（按目标版本 / 加载器筛选）、必需前置与指定版本安装，支持 Modrinth 与 CurseForge。
/// 关闭按钮通过 <see cref="ModalHost.Close"/> 收起卡片；没有主窗口时不打开（只记日志）。
/// </summary>
public partial class ResourceDetailView : UserControl
{
    private readonly string _kind;
    private readonly Instance? _instance;
    private readonly Store _store;
    private readonly ObservableCollection<ResourceVersion> _versions = new();
    private ModrinthProject _project;
    private bool _installing;
    private bool _loaded;

    public ResourceDetailView(ModrinthProject project, string kind, Instance? instance)
    {
        InitializeComponent();
        _project = project;
        _kind = string.IsNullOrWhiteSpace(kind) ? "mod" : kind.Trim().ToLowerInvariant();
        _instance = instance;
        _store = AppServices.Store;

        VersionList.ItemsSource = _versions;
        VersionCountText.Text = "";
        ApplyProjectHeader();
        TargetText.Text = instance is null
            ? "未选择目标版本（仅可浏览）"
            : $"目标版本：{instance.Name} · {instance.Version}";
        // 首次显示时加载版本列表；UserControl 被移出 / 重新加入可视树时 Loaded 会再次触发，这里只加载一次。
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await LoadAsync();
        };
    }

    /// <summary>
    /// 在主窗口的内置模态层里打开资源详情；没有主窗口或已有别的模态卡片时放弃打开并记日志，
    /// 避免把正在看的内容顶掉。可从任意线程调用。
    /// </summary>
    public static void Show(ModrinthProject project, string kind, Instance? instance)
    {
        if (project is null) return;
        var app = Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => Show(project, kind, instance)));
            return;
        }

        var main = MainWindow.Current ?? app.MainWindow as MainWindow;
        if (main is not null && !main.IsModalOpen
            && main.ShowModal(new ResourceDetailView(project, kind, instance), "资源详情"))
        {
            return;
        }

        // 没有主窗口 / 已有模态卡片：记录日志，不顶掉当前内容。
        AppServices.Log("无法打开资源详情：主窗口不可用。");
    }

    private bool IsCurseForge => string.Equals(_project.Source, "curseforge", StringComparison.OrdinalIgnoreCase);

    private string? LoaderFilter
    {
        get
        {
            if (_instance is null) return null;
            if (_kind is not ("mod" or "modpack")) return null;
            var loader = (_instance.Loader ?? "").Trim().ToLowerInvariant();
            return loader is "" or "vanilla" ? null : loader;
        }
    }

    private ResourceVersion? SelectedVersion => VersionList.SelectedItem as ResourceVersion;

    private void ApplyProjectHeader()
    {
        ProjectTitle.Text = string.IsNullOrWhiteSpace(_project.Title) ? _project.Slug : _project.Title;
        ProjectSource.Text = IsCurseForge ? "CurseForge" : "Modrinth";
        ProjectStats.Text = $"下载 {PageUi.FormatDownloads(_project.Downloads)}";
        var meta = new List<string>();
        if (_project.GameVersions.Count > 0)
        {
            meta.Add(_project.GameVersions.Count > 4
                ? $"{_project.GameVersions[^1]} 等 {_project.GameVersions.Count} 个版本"
                : string.Join("、", _project.GameVersions));
        }
        if (_project.Loaders.Count > 0) meta.Add(string.Join(" / ", _project.Loaders));
        ProjectTypes.Text = string.Join(" · ", meta);
        ProjectTypesBadge.Visibility = meta.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ProjectDescription.Text = string.IsNullOrWhiteSpace(_project.Description) ? "暂无描述" : _project.Description;
        ProjectDescription.ToolTip = ProjectDescription.Text;

        var icon = PageImages.LoadRemote(_project.IconUrl);
        if (icon is not null)
        {
            IconImage.Source = icon;
            IconInitial.Visibility = Visibility.Collapsed;
        }
        else
        {
            IconInitial.Text = ProjectTitle.Text.Length > 0 ? ProjectTitle.Text[..1].ToUpperInvariant() : "?";
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            LoadingText.Visibility = Visibility.Visible;
            LoadingText.Text = "正在加载项目详情与版本列表…";

            ModrinthProject? detail;
            List<ResourceVersion> versions;
            if (IsCurseForge)
            {
                detail = await AppServices.CurseForge.GetProjectAsync(_project.Id, _kind);
                versions = await AppServices.CurseForge.GetVersionsAsync(_project.Id, _instance?.Version, LoaderFilter);
            }
            else
            {
                detail = await AppServices.Modrinth.GetProjectAsync(_project.Id);
                versions = await AppServices.Modrinth.GetVersionsAsync(_project.Id, _instance?.Version, LoaderFilter);
            }

            if (detail is not null)
            {
                // 保留搜索结果里的来源与图标，详情接口可能缺少部分字段
                detail.Source = _project.Source;
                detail.IconUrl ??= _project.IconUrl;
                if (string.IsNullOrWhiteSpace(detail.Title)) detail.Title = _project.Title;
                if (string.IsNullOrWhiteSpace(detail.Description)) detail.Description = _project.Description;
                _project = detail;
                ApplyProjectHeader();
            }

            _versions.Clear();
            foreach (var version in versions) _versions.Add(version);
            VersionCountText.Text = $"{_versions.Count} 个版本";
            LoadingText.Visibility = _versions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_versions.Count == 0)
            {
                LoadingText.Text = _instance is null
                    ? "没有找到可用版本。"
                    : $"没有找到与「{_instance.Version} / {_instance.Loader}」兼容的版本，可换一个版本或到网页端确认。";
            }
            else
            {
                VersionList.SelectedIndex = 0;
                StatusText.Text = "";
            }
        }
        catch (Exception ex)
        {
            LoadingText.Text = "加载失败：" + ex.Message;
            StatusText.Text = "加载失败：" + ex.Message;
            AppServices.Log("加载资源详情失败：" + ex.Message);
        }
    }

    private async void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var version = SelectedVersion;
        if (version is null)
        {
            DetailPanel.Visibility = Visibility.Collapsed;
            NoSelectionText.Visibility = Visibility.Visible;
            return;
        }

        NoSelectionText.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;
        DetailTitle.Text = string.IsNullOrWhiteSpace(version.Name) ? version.VersionNumber : version.Name;
        DetailMeta.Text = string.Join(" · ", new[]
        {
            version.TypeLabel,
            version.GameVersionsText,
            version.LoadersText,
            string.IsNullOrWhiteSpace(version.DateText) ? null : version.DateText,
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        DetailFile.Text = string.IsNullOrWhiteSpace(version.FileName)
            ? ""
            : $"文件：{version.FileName}{(string.IsNullOrWhiteSpace(version.SizeText) ? "" : $"（{version.SizeText}）")}";
        DetailFileCard.Visibility = string.IsNullOrWhiteSpace(DetailFile.Text) ? Visibility.Collapsed : Visibility.Visible;
        DependencyText.Text = version.DependencyText;
        ChangelogText.Text = string.IsNullOrWhiteSpace(version.Changelog)
            ? ""
            : version.Changelog.Length > 900
                ? version.Changelog[..900] + "…"
                : version.Changelog;
        // 没有更新日志时连标题一起隐藏，避免出现空分区。
        ChangelogTitle.Visibility = string.IsNullOrWhiteSpace(ChangelogText.Text) ? Visibility.Collapsed : Visibility.Visible;

        await ResolveDependencyNamesAsync(version);
    }

    private async Task ResolveDependencyNamesAsync(ResourceVersion version)
    {
        var pending = version.Dependencies
            .Where(dependency => string.IsNullOrWhiteSpace(dependency.Name) && !string.IsNullOrWhiteSpace(dependency.ProjectId))
            .ToList();
        if (pending.Count == 0) return;

        try
        {
            if (string.Equals(version.Source, "curseforge", StringComparison.OrdinalIgnoreCase))
            {
                var ids = pending
                    .Select(dependency => long.TryParse(dependency.ProjectId, out var id) ? id : 0)
                    .Where(id => id > 0)
                    .ToList();
                var names = await AppServices.CurseForge.ResolveProjectNamesAsync(ids);
                foreach (var dependency in pending)
                {
                    if (long.TryParse(dependency.ProjectId, out var id) && names.TryGetValue(id, out var name))
                    {
                        dependency.Name = name;
                    }
                }
            }
            else
            {
                var titles = await AppServices.Modrinth.ResolveProjectTitlesAsync(
                    pending.Select(dependency => dependency.ProjectId).ToList());
                foreach (var dependency in pending)
                {
                    if (titles.TryGetValue(dependency.ProjectId, out var title)) dependency.Name = title;
                }
            }
            if (ReferenceEquals(SelectedVersion, version)) DependencyText.Text = version.DependencyText;
        }
        catch (Exception ex)
        {
            AppServices.Log("解析资源前置名称失败：" + ex.Message);
        }
    }

    private List<ModrinthDependency> BuildDependencies(ResourceVersion version)
        => version.Dependencies
            .Where(dependency => dependency.Required && !string.IsNullOrWhiteSpace(dependency.ProjectId))
            .Select(dependency => new ModrinthDependency
            {
                ProjectId = dependency.ProjectId,
                Name = dependency.DisplayName,
                Source = dependency.Source,
            })
            .ToList();

    private async Task InstallVersionAsync(ResourceVersion version)
    {
        if (_instance is null)
        {
            StatusText.Text = "请先在资源页选择目标版本。";
            return;
        }

        var instanceDir = PageUi.InstanceDir(_store, _instance);
        var loader = LoaderFilter;
        StatusText.Text = $"正在安装 {version.VersionNumber}…";

        bool ok;
        if (string.Equals(_kind, "modpack", StringComparison.OrdinalIgnoreCase))
        {
            // 进度回调来自后台线程：用 BeginInvoke 而不是 Invoke，避免下载线程同步等待 UI 线程
            // （UI 忙时会把下载卡住，Dispatcher 关闭时还会抛异常）。
            ok = IsCurseForge
                ? await AppServices.CurseForge.InstallAsync(
                    _project.Id, "modpack", instanceDir, _instance.Version, null,
                    version.VersionId, text => { Dispatcher.BeginInvoke(new Action(() => StatusText.Text = text)); })
                : await AppServices.Modrinth.InstallModpackAsync(
                    _store, _instance, _project.Id, version,
                    text => { Dispatcher.BeginInvoke(new Action(() => StatusText.Text = text)); });
        }
        else
        {
            ok = IsCurseForge
                ? await AppServices.CurseForge.InstallVersionAsync(
                    _project.Id, _kind, instanceDir, version, _instance.Version, loader)
                : await AppServices.Modrinth.InstallVersionAsync(_project.Id, _kind, instanceDir, version);
        }

        if (ok)
        {
            if (string.Equals(_kind, "mod", StringComparison.OrdinalIgnoreCase))
            {
                var modsDir = System.IO.Path.Combine(PageUi.InstanceDir(AppServices.Store, _instance), "mods");
                _instance.ModCount = System.IO.Directory.Exists(modsDir)
                    ? System.IO.Directory.GetFiles(modsDir, "*.jar").Length
                      + System.IO.Directory.GetFiles(modsDir, "*.jar.disabled").Length
                    : 0;
            }
            _store.Save();
            StatusText.Text = $"已安装「{version.VersionNumber}」到「{_instance.Name}」。";
        }
        else
        {
            StatusText.Text = "安装没有完成，请检查网络、API Key 或文件分发限制。";
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        var version = SelectedVersion;
        if (version is null)
        {
            StatusText.Text = "请先选择一个版本。";
            return;
        }

        // 整合包内容由整合包安装器自己解析，不在详情窗口里逐个装「前置」。
        var dependencies = string.Equals(_kind, "modpack", StringComparison.OrdinalIgnoreCase)
            ? new List<ModrinthDependency>()
            : BuildDependencies(version);
        var installDependencies = false;
        if (dependencies.Count > 0)
        {
            var choice = DependencyWindow.Ask(dependencies, _instance);
            if (choice == DependencyResult.Cancel)
            {
                StatusText.Text = "已取消安装。";
                return;
            }
            installDependencies = choice == DependencyResult.Install;
        }

        _installing = true;
        SetInstallButtonsEnabled(false);
        ModDependencyInstallReport? report = null;
        try
        {
            if (installDependencies) report = await InstallDependenciesAsync(version);
            await InstallVersionAsync(version);
            if (report is not null)
            {
                // 本体安装的成功 / 失败文案已经写在状态提示，这里补上前置的汇总计数。
                StatusText.Text += $" 前置：{report.CountSummary}。";
                if (report.HasProblems) ShowDependencySummary(version, report);
            }
        }
        finally
        {
            _installing = false;
            SetInstallButtonsEnabled(true);
        }
    }

    private async void InstallDependencies_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        var version = SelectedVersion;
        if (version is null)
        {
            StatusText.Text = "请先选择一个版本。";
            return;
        }
        if (string.Equals(_kind, "modpack", StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "整合包内容由整合包安装器自行解析，无需单独安装前置。";
            return;
        }
        _installing = true;
        SetInstallButtonsEnabled(false);
        try
        {
            var report = await InstallDependenciesAsync(version);
            // 「安装前置」是显式操作：只要处理过前置就展示汇总，方便确认装了哪些。
            if (report is not null && report.HasAny) ShowDependencySummary(version, report);
        }
        finally
        {
            _installing = false;
            SetInstallButtonsEnabled(true);
        }
    }

    private void SetInstallButtonsEnabled(bool enabled)
    {
        InstallButton.IsEnabled = enabled;
        InstallDepsButton.IsEnabled = enabled;
    }

    /// <summary>
    /// 递归安装选中版本的完整必需前置树（前置的前置也会安装），返回汇总结果。
    /// 单个依赖不兼容 / 查询失败只记入汇总，不中断其它依赖。
    /// </summary>
    private async Task<ModDependencyInstallReport?> InstallDependenciesAsync(ResourceVersion version)
    {
        if (_instance is null)
        {
            StatusText.Text = "请先在资源页选择目标版本。";
            return null;
        }

        var instanceDir = PageUi.InstanceDir(_store, _instance);
        var source = string.IsNullOrWhiteSpace(version.Source)
            ? (IsCurseForge ? "curseforge" : "modrinth")
            : version.Source;
        StatusText.Text = "正在解析并递归安装前置依赖…";

        ModDependencyInstallReport report;
        try
        {
            report = await ModDependencyInstaller.InstallForVersionAsync(
                source,
                _project.Id,
                version,
                _kind,
                instanceDir,
                _instance.Version,
                LoaderFilter,
                SetStatusText);
        }
        catch (Exception ex)
        {
            AppServices.Log("递归安装前置失败：" + ex.Message);
            StatusText.Text = "前置安装失败：" + ex.Message;
            try
            {
                // 本体安装会覆盖状态提示，这里先弹窗保证异常不会被悄悄吞掉。
                MessageDialog.Show(Window.GetWindow(this), "前置依赖安装失败", "前置安装过程中出错：" + ex.Message);
            }
            catch (Exception dialogError)
            {
                AppServices.Log("显示前置失败提示失败：" + dialogError.Message);
            }
            return null;
        }

        StatusText.Text = report.HasAny
            ? report.BuildStatusLine()
            : "当前版本没有需要安装的必需前置。";
        return report;
    }

    /// <summary>前置安装进度回调可能来自后台线程：统一回到 UI 线程更新状态提示。</summary>
    private void SetStatusText(string text)
    {
        if (Dispatcher.CheckAccess())
        {
            StatusText.Text = text;
            return;
        }
        Dispatcher.BeginInvoke(new Action(() => StatusText.Text = text));
    }

    /// <summary>用现有消息对话框展示前置明细（已安装 / 已存在 / 不兼容 / 失败 / 提示）。</summary>
    private void ShowDependencySummary(ResourceVersion version, ModDependencyInstallReport report)
    {
        try
        {
            MessageDialog.Show(
                Window.GetWindow(this),
                "前置依赖安装结果",
                report.BuildSummaryText($"「{version.VersionNumber}」的前置依赖处理结果："));
        }
        catch (Exception ex)
        {
            AppServices.Log("显示前置依赖结果失败：" + ex.Message);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => ModalHost.Close();
}
