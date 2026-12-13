# WPF 迁移 · 实现契约（core + pages）

> **归档说明（2026-12-11，0.3.0）**：本文件是 Electron → WPF 迁移期间的接口契约，迁移已经完成，
> 实现以 `wpf/` 下的代码为准（接口在迁移后也有扩展）。本文仅作历史参考，不再维护；
> 旧 Electron 源码存档已从仓库移除，当前实现只保留 `wpf/`。

项目：`wpf/LivelyCraft.csproj`（net10.0-windows，UseWPF，SDK 在 `D:\dotnet-sdk`，命令 `D:\dotnet-sdk\dotnet.exe build wpf\LivelyCraft.csproj -c Release`）。

现有代码（不要破坏）：
- `Models/`：`Settings`、`Instance`、`Account`、`ServerEntry`、`JavaRuntime`、`LaunchProgress`、`LaunchResult`、`CrashReport`、`PingResult`
- `Services/`：`Store`（JSON 持久化 + 自动离线账户）、`JavaService`（检测/选择）、`ServerPingService`（SLP）、`CrashAnalyzer`、`Paths`（数据目录）、`AppServices`（静态入口）、`ThemeService`
- `ViewModels/ShellViewModel.cs`（导航：主页/实例/下载/服务器/账户/设置；下载子菜单：原版/模组/整合包/资源包/光影/世界；构造 View 时调用 `new XxxView(store, sub)`）
- `Views/HomeView` 已完成；其余 View 目前是占位（`TitleText` + 说明）

样式资源键（`Themes/Styles.xaml`，全部用 `{StaticResource ...}` / `{DynamicResource ...}`）：
`H1Text`、`H2Text`、`BodyText`、`MutedText`、`CaptionText`、`EyebrowText`、`Card`、`CardTight`、`PrimaryButton`、`SecondaryButton`、`GhostButton`、`TopNavButton`、`SubNavButton`、`Badge`、`AccentBadge`、`GreenBadge`、`BlueBadge`、`GlassTextBox`、`ThinScrollBar`、`BoolToVisibility`（转换器）。
颜色刷：`TextBrush`、`TextSecondaryBrush`、`MutedBrush`、`FaintBrush`、`AccentBrush`、`AccentTextBrush`、`AccentSoftBrush`、`GreenBrush`、`BlueBrush`、`RedBrush`、`LineBrush`、`HoverBrush`、`GlassBrush`、`AccentGradientBrush` 等。

---

## A. 核心服务（负责人：core 代理）

新增/重写以下文件，**不要改 Views / ViewModels / MainWindow / ShellViewModel / HomeView**。

### `Models/VersionModels.cs`（新增）
```csharp
public sealed class VersionSummary { public string Id; public string Type; public string Url; public string ReleaseTime; }
public sealed class InstallProgress { public string Stage; public string Detail; public double Percent; public double? Speed; }
```

### `Services/LauncherService.cs`（重写，保留类名与构造签名 `LauncherService(Store, JavaService)`）
```csharp
public sealed class LauncherService
{
    public LauncherService(Store store, JavaService java);

    // 版本清单（official / bmclapi 由 store.Settings.DownloadSource 决定）
    public Task<List<VersionSummary>> GetVersionsAsync(string type, CancellationToken ct = default);

    // 安装实例对应的版本（客户端 jar + 依赖库 + 资源 + natives），进度回报
    public Task<bool> InstallVersionAsync(Instance instance, IProgress<InstallProgress>? progress, CancellationToken ct = default);

    // 真实启动：准备文件 → 选 Java → 组装参数 → 启动进程 → 转发日志/退出
    public Task<LaunchResult> LaunchAsync(Instance instance, Account account, string? serverAddress,
        IProgress<LaunchProgress>? progress = null, CancellationToken ct = default);

    public bool IsRunning { get; }
    public void Kill();
    public event Action<string, string>? LogReceived;   // (line, stream)
}
```
实现要点：
- 版本清单：`https://piston-meta.mojang.com/mc/game/version_manifest_v2.json`；bmclapi 镜像 `https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json`；缓存到 `Paths.MetaDir/version_manifest_v2.json`（30 分钟内复用）。
- 版本 JSON：支持 `inheritsFrom` 递归合并（libraries 追加、mainClass 子覆盖、assetIndex 继承）；本地 `versions/<id>/<id>.json` 优先。
- 下载：并发 `Settings.MaxConcurrent`，SHA1 校验，已存在且大小一致跳过；镜像失败回退官方源；进度按阶段回报（客户端 2–6%、依赖库 6–16%、资源 18–88%、解压 92%）。
- natives：1.19+ 使用独立库 `*-natives-windows`（arm64 用 `natives-windows-arm64`），按架构只选一个；解压 dll 到 `<versionDir>/natives`。
- classpath：按 `group:artifact` 去重，排除 natives 分类器库，末尾加 client jar。
- 参数：兼容 `arguments.jvm/game`（支持 rules 的 os 判断）与旧版 `minecraftArguments`；替换 `${...}` 占位符；服务器直连追加 `--quickPlayMultiplayer host:port`（不支持时 `--server/--port`）。
- 启动：`ProcessStartInfo` + `RedirectStandardOutput/Error`，逐行触发 `LogReceived`；退出时回调 `LaunchResult` 已完成的前提下触发内部事件（由 UI 轮询/事件接收）。
- Java：`JavaService.Prefer(required, settings.JavaPath)`；版本不足返回 `NeedsJava=true`。
- 支持 `Settings.CloseAfterLaunch`（`LaunchResult.ShouldCloseLauncher`）。

### `Services/ModrinthClient.cs`（新增）
```csharp
public sealed class ModrinthClient
{
    public Task<List<ModrinthProject>> SearchAsync(string kind /* mod|modpack|resourcepack|shader|datapack */, string query, int limit = 20, CancellationToken ct = default);
    public Task<bool> InstallAsync(string projectId, string kind, string instanceDir, string gameVersion, string? loader, CancellationToken ct = default);
}
public sealed class ModrinthProject { public string Id; public string Slug; public string Title; public string Description; public string? IconUrl; public long Downloads; public List<string> GameVersions; public List<string> Loaders; public string ProjectType; }
```
POST/GET 走 `https://api.modrinth.com/v2`，带 `User-Agent: LivelyCraftLauncher/0.1`；安装取该版本第一个主文件下载到 `mods/resourcepacks/shaderpacks`。

### `Services/GameFiles.cs`（可选辅助，可合并进 LauncherService）
下载、SHA1、镜像、natives 解压等工具方法。

### `AppServices.cs`
增加 `public static ModrinthClient Modrinth { get; }`，并在 `Initialize()` 中创建；其余保持不变（允许小幅改动）。

**验收标准（必须自己验证）**
- `D:\dotnet-sdk\dotnet.exe build wpf\LivelyCraft.csproj -c Release` 0 错误（不能有 CS 警告视为错误，但避免明显警告）。
- 写一个临时控制台入口或临时测试方法验证：manifest 能拉取、1.20.1 版本 JSON 能合并、能下载至少 10 个资源文件、SHA1 校验生效。测试代码不要留在最终提交里（或用 `#if DEBUG` 包裹后删除）。

---

## B. 页面（负责人：pages 代理）

只修改 `wpf/Views/` 与 `wpf/ViewModels/`；**不要动 Services / Models / MainWindow / App / Themes / ShellViewModel / HomeView**。
按 `ShellViewModel` 现有构造：`new DownloadView(store, "vanilla")`、`new InstancesView(store, "all")`、`new ServersView(store, "servers")`、`new AccountsView(store, "accounts")`、`new SettingsView(store, "launch")`、`new ResourcesView(store, "mod")`、`new ConfigView(store, "config")`。

页面要求：

### DownloadView（原版）
- 页头「下载 / 原版」，数据来自 `AppServices.Launcher.LaunchService.GetVersionsAsync("release"|"snapshot"|"all")`（按 `sub` 决定：vanilla 默认 release）。
- 左侧版本列表（ListBox 或 ItemsControl + ScrollViewer），显示版本号、类型徽标、发布日期、已安装标记；顶部搜索框过滤。
- 右侧安装面板：选中的版本、安装方式（原版/Fabric 暂只显示原版）、实例名输入（默认 `<版本号>`）、内存 Slider（1024–16384）、「开始安装」按钮。
- 点击安装：`new Instance { Name, Version, Loader="vanilla", Path=... }` 加入 `store.Instances` + `store.Save()`，然后 `await Launcher.InstallVersionAsync(instance, progress)`，用 ProgressBar + 阶段文案展示；完成后 Toast/状态文字。
- 若已安装（`Instance` 列表里存在同版本），按钮变「设为当前实例」。

### InstancesView
- 列出 `store.Instances`：图标占位、名称、版本/加载器/模组数、上次游玩；选中项显示右侧详情（路径、Java、内存、按钮：启动 / 打开目录 / 删除）。
- 顶部「新建实例」按钮：弹出简单对话框（Window 或内联面板）填名称、版本（输入框默认 1.20.1）、加载器（ComboBox：vanilla/fabric/forge/neoforge），创建后写入 store 并调用 `InstallVersionAsync`。
- 「启动」调用 `Launcher.LaunchAsync(instance, store.ActiveAccount, null, progress)`，状态栏/文字显示进度。

### AccountsView
- 列出 `store.Accounts`（头像首字母、名称、类型徽标、当前账户标记）；「设为当前」按钮 + 「添加离线账户」输入框（2–16 位）。
- 皮肤库部分：读取 `Paths.Root/skins/*.png` 显示缩略图（`BitmapImage`），选中应用为当前账户头像（写 `Account.AvatarPath` 并保存）。

### ServersView
- 列出 `store.Servers`：名称、地址、MOTD、版本、人数、ping、状态点；「刷新」按钮对所有服务器 `AppServices.Ping.PingAsync` 并发刷新并保存；「添加服务器」输入名称/地址（支持 host:port）；「进入」调用启动并传 `host:port`。
- 联机子页（sub == "join"）可先显示三张方式卡片（FRP / VoxLink / 陶瓦）与说明文字，暂不实现真实隧道。

### SettingsView
- 分组按 sub：launch（内存 Slider、Java 下拉（`AppServices.Java.Detect()`）、JVM 参数 TextBox、启动后关闭开关）、download（下载源 ComboBox：official/bmclapi）、appearance（主题 Segmented：浅色/深色 + 立即 `ThemeService.Apply`）、data（游戏目录 + 打开目录按钮）、about（版本信息）。
- 所有修改直接写 `store.Settings` 并 `store.Save()`。

### ResourcesView
- 搜索框 + 类型（按 sub）+ 结果列表（图标、名称、作者/下载量、描述、安装按钮）。
- 数据 `AppServices.Modrinth.SearchAsync(kind, query)`；安装调用 `InstallAsync(projectId, kind, instanceDir, instance.Version, loader)`，需要先选目标实例（下拉）。
- 空态/加载态。

### ConfigView
- 读取/写入实例目录 `options.txt`（可简单键值解析：fov、mouseSensitivity、renderDistance、maxFps、graphicsMode、guiScale、bobView）。
- 控件：视场角/灵敏度/渲染距离 Slider、图形 ComboBox、开关；保存按钮写回文件。

**约定**
- 全部中文文案，视觉与 HomeView 一致（Card 卡片、留白 20–24、标题 H1Text/H2Text、次要文字 MutedText）。
- 不要引入第三方 NuGet 包。
- 不要跑 `dotnet build`（core 代理会跑）；只做语法自检（可用 `dotnet build` 只在你完成且 core 已就位时跑一次，失败就修）。
- 两代理都完成后由 lead 统一构建、运行、截图。

---

## 进程约定
- 两个代理各自完成自己的文件后可运行 `D:\dotnet-sdk\dotnet.exe build wpf\LivelyCraft.csproj -c Release` 自检；若因对方文件未就位而报错，忽略对方范围里的错误并在总结里说明。
- 不要修改 `wpf/LivelyCraft.csproj`（如需新增文件，SDK 风格会自动包含）。
