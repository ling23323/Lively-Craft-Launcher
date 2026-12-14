# 架构说明（.NET / WPF）

## 分层

```
App / MainWindow                无边框窗口、导航、动态状态栏、主题切换、拖拽导入
Views (Home/Games/Instances/…)  XAML + 轻量 code-behind，构造时注入 Store 与子页 key
ViewModels                      ShellViewModel（导航树）、各页面 VM
Services                        Store / Paths / Java / JavaInstaller / Mojang / Downloader / GameInstaller /
                                Launcher / Ping / ServerDatIO / Modrinth / CurseForge /
                                ModScanner / ModpackInstaller / ModpackExporter /
                                Backup / LanDiscovery / Tunnel / Crash / Auth / Locale
Models                          设置、实例、账户、服务器、崩溃报告、版本清单等
Themes                          Light.xaml / Dark.xaml 调色板 + Styles.xaml（卡片/按钮/输入框/下拉框）
```

页面之间不直接互相引用；需要跨页跳转时通过 `MainWindow.NavigateTo(key)` 或 ShellViewModel 导航。
主窗口采用「左侧竖向导航 + 页面内容区」布局；导航树由 `ShellViewModel` 生成，页面内跳转统一走
`MainWindow.NavigateTo(key)` / `ShellViewModel.Navigate`。命令面板（Ctrl+K）复用同一套导航入口。

## 数据

数据目录默认**便携模式**：`<exe 目录>\data`；不可写时回退 `%APPDATA%\LivelyCraftLauncher`；`LCL_DATA_DIR` 优先级最高。
首次以便携模式启动会把旧 `launcher.json` 迁移过来。

```
<数据目录>\
├── launcher.json        设置 / 实例 / 账户 / 服务器 / 统计（首次启动自动补一个离线账户）
├── auth.json            登录令牌（AccountTokens）
├── cache/meta\          版本清单与版本 JSON 缓存
├── logs\                launcher.log、latest.log、crash-*.log、selftest.log
├── backups\             实例备份 / 服务器世界备份
├── skins\               本地皮肤库 PNG
└── .minecraft\          默认游戏目录（可在设置中修改，支持多游戏目录）
    ├── assets\          资源对象与索引
    ├── libraries\       依赖库
    └── versions\<实例>\  实例目录：mods / saves / options.txt / natives / screenshots
```

## 启动链路

1. `LauncherService.LaunchAsync` 校验实例与账户，准备实例目录（含 `options.txt` / `lang`）。
2. `GameInstaller.PrepareLoaderAsync` 解析加载器版本（原版直接用版本号；Fabric/Quilt 写 profile JSON；Forge/NeoForge 调官方安装器）。
3. `MojangClient` 拉取版本清单 / 版本 JSON（`inheritsFrom` 合并），`Downloader` 并发下载并做 SHA1 校验（可选校验已存在文件）。
4. `GameInstaller.InstallAsync` 安装客户端 jar、依赖库、资源对象，解压 natives（x64 / arm64 精确选择）。
5. 选择 Java（`JavaService.Prefer`，优先设置路径；不足时返回 `NeedsJava`），组装 JVM 与游戏参数
   （兼容新旧格式、替换 `${...}`、窗口大小、服务器直连），应用进程优先级。
6. `Process.Start` 启动，stdout/stderr 逐行转发；退出时写 `logs/latest.log`、更新游玩统计、触发崩溃分析，
   并按「启动器行为」恢复显示已隐藏的启动器窗口。

## 下载源与镜像

- 设置里三档：`official` / `bmclapi` / `auto`（先官方，失败后自动换镜像）。
- `Downloader.Mirror` 把官方域名替换为 `bmclapi2.bangbang93.com`（piston-meta / libraries / assets / piston-data）。
- 版本清单使用独立的「版本列表源」设置；文件下载使用「文件下载源」。
- 下载限速为全局 1 秒滑动窗口，多个并发下载器共享同一预算。

## 资源来源

- Modrinth：`ModrinthClient`（搜索 / 安装 / 依赖 / 模组更新检查 / 项目详情与版本列表 / 指定版本安装 / 整合包安装）。
- CurseForge：`CurseForgeClient`，官方 v1 API，需要 `Settings.CurseForgeApiKey`；搜索、文件列表、依赖、
  详情与版本列表、单文件安装与整合包安装（manifest.json + `/mods/files` 批量查询 + overrides）。
  无 Key 时抛出可读引导，资源页只显示 Modrinth 并给出提示。
- 资源详情窗口 `Views/ResourceDetailWindow`：统一展示两个来源的项目信息 / 可用版本 / 必需前置 / 指定版本安装。
- `ModpackExporter`：把实例导出为 Modrinth `.mrpack`（Modrinth 索引文件 + overrides 回退）。

## 主题与外观

`ThemeService` 负责在运行时替换调色板资源字典（Light/Dark）并覆盖强调色（6 种）；
`Settings.Theme` 支持 `light` / `dark` / `system`，`system` 读取 Windows 应用主题并在窗口激活时刷新。
`Settings.BackgroundImagePath` 由主窗口背景 Image 渲染，设置变化通过 `AppServices.SettingsChanged` 即时生效。

## 安全

- 所有用户输入路径在写入前校验：实例名经 `Paths.SafeFolderName` 清洗，版本号经 `Paths.IsSafeVersionId` 白名单校验。
- 依赖库、资源对象、整合包 / 存档解压路径统一通过 `Paths.CombineInside` 校验，拒绝 `..` 与绝对路径；
  资源对象名必须是 40 位 SHA1。
- 下载内容做 SHA1 校验（可开关），社区文件来源与许可证由用户自行确认（见 `THIRD-PARTY-NOTICES.md`）。
- 账户令牌与 CurseForge API Key 仅保存在本机，不上传。
- QA 可设置 `LCL_TRACE_BINDINGS=1` 输出 WPF 绑定警告到 `logs/bindings.log`。

## 线程与 UI

下载/安装/启动都是 `async`，进度通过 `IProgress<InstallProgress>` / `IProgress<LaunchProgress>` 回到 UI 线程；
`Downloader` 内部用并发 worker + 200 ms 节流进度，空闲读超时 30 s。日志事件在后台线程触发，
订阅方需要使用 `Dispatcher`（MainWindow / 各页面均已处理）。

## 体积

框架依赖发布（`--self-contained false`）单文件约 0.9 MB；运行时使用系统 .NET 10 Desktop Runtime，
这与 PCL2 使用 .NET 的思路一致。
