# 架构说明（.NET / WPF）

## 分层

```
App / MainWindow                无边框窗口、导航、标题栏、主题切换；按职责拆为
                                MainWindow.xaml.cs（生命周期 / 导航 / 外观）+ CommandPalette /
                                DragDrop / Modal / Notifications 四个 partial 文件
Views (Home/Games/Instances/…)  XAML + 轻量 code-behind，构造时注入 Store 与子页 key；
                                帮助页在 SettingsView / SettingsViewModel，版本右键菜单在 InstancesView
ViewModels                      ShellViewModel（导航树）、各页面 VM（Home / Instances / Download /
                                Resources / Servers / Accounts / Config / Settings）
Controls                        ModalHost（应用内模态宿主）、SkinPreview（2D 皮肤预览）、
                                SmoothScroll（平滑滚动）、WheelScrollIsolation（弹层滚轮隔离）
Services                        Store / Paths / AppServices / AccountTokens / AccountSkins / SkinCache /
                                MojangClient / MicrosoftAuth / YggdrasilAuth / AuthlibInjector /
                                AuthlibServerParser / Downloader / GameInstaller / LauncherService /
                                JavaService / JavaInstaller / LoaderVersionService / GlobalProgress /
                                UpdateService / TrayService / ModrinthClient / CurseForgeClient /
                                ModScanner / ModPackInstaller / ModpackExporter / ModpackUpdateService /
                                ResourcePackOptionsService / ModLanguagePackService / ShaderPrerequisiteService /
                                WorldDatapackService / ServerPingService / ServerDatIO / LanDiscoveryService /
                                TunnelService / TerracottaService / TerracottaBridge / TerracottaRoomCode /
                                BackupService / DataBackupService / InstanceDeletionService / ExternalInstanceImportService / CrashAnalyzer /
                                LogShareService / LocaleService（完整清单见 README 目录结构）
Models                          设置、实例、账户、服务器、崩溃报告、版本清单等
Themes                          Light.xaml / Dark.xaml 调色板 + Styles.xaml（卡片/按钮/输入框/下拉框/焦点环）
```

页面之间不直接互相引用；需要跨页跳转时通过 `MainWindow.NavigateTo(key)` 或 ShellViewModel 导航。
主窗口采用「左侧竖向导航 + 页面内容区」布局；导航树由 `ShellViewModel` 生成，页面内跳转统一走
`MainWindow.NavigateTo(key)` / `ShellViewModel.Navigate`。命令面板（Ctrl+K，见 `MainWindow.CommandPalette.cs`）
复用同一套导航入口：页面跳转、当前活动版本的「版本设置」「备份与恢复」、设置分区（启动 / 游戏配置 / 下载 /
外观 / 数据 / 帮助 / 关于）、「日志分析 / 清理」「日志分享」与刷新当前页。
标题栏负责品牌 / 面包屑 / 搜索 / 窗口控制；底部无状态栏，内容区占满窗口；运行卡片在内容区右下角、
Toast 在左下角；模态卡片（登录、账户选择、资源详情、日志、协议、清理、备份与恢复、世界数据包等）
统一由 `MainWindow.Modal.cs` 承载，不新开独立窗口（冲突检测等需要并排查看的辅助窗口除外）。

## 数据

数据目录默认**便携模式**：`<exe 目录>\LCL`（旧版 `data` 会自动迁移）；不可写时回退 `%APPDATA%\LivelyCraftLauncher`；
`LCL_DATA_DIR` 优先级最高。首次以便携模式启动会把旧 `launcher.json` 迁移过来。
启动器**不自动创建默认账户**（升级时会清理旧版按 Windows 用户名自动生成的离线账户）；首次启动显示用户协议，
没有账户时启动游戏 / 联机等操作会弹出添加账户提示。

```
<exe 目录>\
├── LCL\                 数据目录（可用 LCL_DATA_DIR 覆盖；不可写回退 %APPDATA%\LivelyCraftLauncher）
│   ├── launcher.json    设置 / 实例 / 账户 / 服务器 / 统计（无默认账户）
│   ├── auth.json        登录令牌（AccountTokens）
│   ├── cache/meta\      版本清单与版本 JSON 缓存
│   ├── logs\            launcher.log、latest.log、crash-*.log、selftest.log、share-*.txt
│   ├── backups\         版本备份（手动 / auto- 自动 / before-restore- 恢复前安全备份）
│   ├── skins\           本地皮肤库与远程皮肤缓存 PNG
│   ├── java\            自动下载的 Temurin JDK（JavaInstaller）
│   └── terracotta\      下载的陶瓦（Terracotta）模块
└── .minecraft\          默认游戏目录（便携模式与 LCL 同级；可在设置中修改，支持多游戏目录）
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
- 本地资源包 / 光影更新：`ModrinthClient.CheckLocalPackUpdatesAsync` 按本地 `.zip` 的 SHA1 调
  `/version_files/update`（带游戏版本与更新通道过滤）；资源包更新成功后用
  `ResourcePackOptionsService.RenameEnabled` 同步 `options.txt` 启用项，光影不写 `options.txt`。
- 世界数据包：`WorldDatapackService` 管理 `<存档>/datapacks`（扫描 / 安全目标 / 唯一名 / 本地 zip 导入 / 删除 / 更新目标校验），
  并列出所属版本 `<实例目录>/datapacks` 池中尚未在世界的项供导入；`WorldDatapacksView` 从存档右键「数据包…」打开。
  数据包更新查询传 `loader: "datapack"`，避免同时发布模组版的项目返回 `.mod.jar`；不写 `options.txt`。
- 光影前置：`ShaderPrerequisiteService` 只按 `mods` 下启用的 jar 文件名检测 Iris / Sodium / Fabric API / OptiFine，
  按加载器生成展示项与安装顺序；Fabric / Quilt 通过 `ModrinthClient.GetVersionsAsync` + `InstallVersionAsync` 安装缺失项
  （release 优先，Quilt 回退 Fabric），其它加载器只给手动引导，不写 `options.txt`。
- CurseForge：`CurseForgeClient`，官方 v1 API，需要 `Settings.CurseForgeApiKey`；搜索、文件列表、依赖、
  详情与版本列表、单文件安装与整合包安装（manifest.json + `/mods/files` 批量查询 + overrides）。
  无 Key 时抛出可读引导，资源页只显示 Modrinth 并给出提示。
- 资源详情弹层 `Views/ResourceDetailView`：统一展示两个来源的项目信息 / 可用版本 / 必需前置 / 指定版本安装。
- `ModpackExporter`：把实例导出为 Modrinth `.mrpack`（Modrinth 索引文件 + overrides 回退）。

## 外部启动器实例导入

- `ExternalInstanceImportService` 识别 Prism / MultiMC 实例：当 `.minecraft` 的父目录（或自身）存在
  `instance.cfg` / `mmc-pack.json` 时读取 `instance.cfg` 的实例名，并返回实例根 / 共享 `.minecraft` 信息；普通 `.minecraft` 返回 null。
- `InstancesViewModel.ImportVersions`：普通 `.minecraft` / `versions`（PCL2 / HMCL 等）仍按版本隔离导入
  （`Path=versions/<id>`、`VersionIsolation=true`）；识别为 Prism / MultiMC 时改为共享根导入
  （`Path=.minecraft`、`VersionIsolation=false`、`ModCount` 统计根 `mods`、只登记首个有效版本、`Description` 标注来源），
  并沿用 `ApplyGameDir` 切换主游戏目录。`LCL_IMPORT_DIR` 仅供 QA / 截图自动触发一次导入。
- Modrinth App：`DetectModrinthProfile` 读取 `profile.json`（兼容新版扁平与旧版 `metadata` 嵌套、`loader_version` 字符串 / `{id}`），
  返回名称 / 游戏版本 / 加载器 / profile 根；`DetectModrinthProfiles` 支持单 profile、`profiles` 目录与数据根，坏 JSON 计入 `unreadable`。
  `ImportVersions` 优先识别 Modrinth：`Path=profile`、`VersionIsolation=false`、`Status=error`（源目录无 versions）、
  `ModCount` 统计 profile 根 `mods`、不切换游戏目录；首次使用需「检查并修复」把版本文件装入当前游戏目录，
  `OwnerDirFor` 会在 profile 根没有 versions 而当前游戏目录已有版本文件时回退到当前游戏目录。
  共享 profile 目录在删除预检中受保护（不能勾选删除文件）。

## 版本备份与恢复

- `BackupService`：把版本目录中的 `mods / config / saves / options.txt` 等打包到 `<数据目录>/backups`（跳过 logs、截图、natives 等），
  支持手动 `Create`、退出自动 `CreateAuto`（仅清理 `auto-` 旧备份）、恢复前安全备份 `CreateBeforeRestore`（`before-restore-`，不自动清理）、
  `List` / `Restore`（zip-slip 防护）/ `Delete`（限制在备份目录内）。
- `BackupManagerView`：版本右键「备份与恢复…」或版本设置 → 导出 → 「管理备份…」打开的应用内模态卡片，负责列表、备份、恢复、删除与状态提示；
  恢复前强制创建安全备份，失败时保留提示。`BackupService.Restore` 只覆盖同名文件，不删除备份之后新增的较新文件。

## 下载任务与修复

- `DownloadTaskRegistry` 是进程内任务表，下载 / 安装 / 修复任务都通过 `Begin / Update / Complete / Fail / Cancel` 写入，
  `DownloadTasksView` 订阅变化展示；修复入口统一走 `InstancesViewModel.CheckAndRepairAsync` → `InstallAsync`，
  在其中注册 kind 为「修复」的任务（成功 / 失败 / 异常只收尾一次，支持重试）。
- `LauncherService.FindInstanceVersionJson` 统一查找实例实际使用的版本 JSON：先 `versions/<Version>/<Version>.json`，
  再按 Fabric / Quilt / Forge / NeoForge / OptiFine 命名与 `versions` 目录扫描定位加载器版本 JSON，
  最后回退实例目录顶层 JSON（排除 Modrinth App 的 `profile.json`）。启动前校验与 `VerifyInstanceFiles` 共用它，
  因此加载器实例（`Version` 为基础游戏版本）不再要求基础版本 JSON；修复校验按同一份 JSON 的 `inheritsFrom` 检查基础版本客户端 jar。
- `ShellViewModel` 在进入 `download-tasks` 前记录来源入口 / 子页 key（再次进入覆盖、已在页内不覆盖），
  `ReturnFromDownloadTasks` 按 key 解析回退；来源隐藏 / 合成页 / 启动直达回退下载页。`DownloadTasksView` 按钮为「返回上级」。

## 版本删除与文件清理

- `InstanceDeletionService` 负责删除版本时的目录安全预检：解析版本目录（`instance.Path` 或 `<gameDir>/versions/<名称>`），
  拒绝运行中、磁盘根 / 数据目录 / 启动器目录 / 系统特殊目录及祖先、游戏根目录本身与祖先、游戏根内非 `versions` 目录、
  与其它版本目录相同 / 相互包含、缺失目录、链接 / 联接点、Modrinth App 共享 profile 目录；指向游戏根的共享根记录不计入版本目录重叠。
  可删时统计 `<dir>/saves` 下存档数；`DeleteFiles` 在删除前再次预检并递归删除（先清只读属性），失败返回可读原因。
- 删除入口统一到 `InstancesViewModel.DeleteRows`：`MessageDialog.ConfirmWithOption` 显示「删除游戏文件（不可恢复…）」
  勾选项（默认不勾），批量只在全部目标可删时启用；不勾选只移除记录，勾选后成功移除记录并删除目录，
  失败保留记录并汇总提示；`backups` 中旧备份不随版本删除。

## 帮助页、命令面板与版本操作

- 帮助页：`SettingsView` 的「帮助」分区 + `SettingsViewModel.BuildHelpSections`，支持关键词过滤与常用问题快捷入口，
  共 7 张说明卡（启动与 Java / 安装版本与整合包 / 账户与登录 / 崩溃与日志 / 联机 / 数据与备份 / 资源与日志）；
  页面同时显示当前账户与联机方式。卡片链接分外部文档（`OpenUrl`）与内部操作（打开数据 / 游戏 / 日志目录、查看日志）；
  搜索无结果时给出空态与清除搜索入口。原独立的「账户 / 联机 / 日志 / 清理」设置子页已改为帮助页与数据页内的入口
  （数据页的「游戏日志 / 日志分享 / 清理缓存」三个按钮分别展开对应内容，也可从命令面板打开）。
- 命令面板：`MainWindow.CommandPalette.cs` 维护入口清单（页面、版本设置、备份与恢复、下载任务、设置分区、日志分析 / 清理、
  日志分享、刷新当前页），`↑ ↓` 选择、`Enter` 执行、`Esc` 关闭；`MainWindow.Modal.cs` 的窗口级 `PreviewKeyDown` 处理
  `Ctrl+K`、`Ctrl+1…8`、`F5` 与弹层 `Esc`。入口共 21 项；空查询默认只显示前 12 条，输入关键词可检索其余项（如「下载」「日志」「清理」「版本设置」）。
- 版本右键菜单（`InstancesView`）：启动游戏 / 打开版本设置 / 收藏 / 设为当前版本 / 打开版本目录 / 复制版本目录 /
  打开 Mod 目录 / 检查并修复 / 备份当前版本 / 备份与恢复… / 克隆版本 / 导出整合包 / 导出启动脚本… / 删除版本…。
  「复制版本目录」复制 `PageUi.InstanceDir(store, instance)`（实例自身路径或 `<gameDir>/versions/<名称>`），失败时以 Toast 提示。

## 联机与陶瓦房间码

- `TerracottaBridge` 通过本机回环 HTTP API 控制陶瓦：`/state` 轮询、`/state/scanning?room=&player=` 开房 / 改码、
  `/state/guesting?room=` 加入、`/state/ide` 回到待机、`/panic?peaceful=true` 退出；端口来自 `%TEMP%\terracotta\terracotta.lock`。
  QA 可用 `LCL_TERRACOTTA_PORT` 指向本地 mock（不触碰真实锁文件；`off` 模拟未运行）。
- `TerracottaRoomCode` 生成 / 校验合法 `U/NNNN-NNNN-SSSS-SSSS`（字母表 `0-9A-HJ-NP-Z`，小端 34 进制可被 7 整除）。
  GamesView 的「生成房间码」默认自动启动隧道：陶瓦模式调用开房接口，且只有 `host-ok` 后才显示 `state.Room`
  （`host-starting` / `host-scanning` / `waiting` 保持占位）；「关闭房间」/停止隧道 / 轮询到 waiting / exception 时清空房间码；
  「复制邀请」等待真实房间码就绪后复制房间码、版本 / 加载器与加入说明；粘贴合法房间码后「加入」走 `/state/guesting`。
- 游戏页子菜单只保留 单人存档 / 服务器列表 / 联机；截图与投影在版本设置（`InstanceSettingsView` 扫描 `screenshots`）中管理。

## 账户皮肤与披风

- `AccountSkins` 负责来源分类（`AccountTextureKind`）：第三方账户的远程缓存（`skins/remote-*.png`）标注为
  「第三方账户（已缓存 / 待下载 / 旧皮肤）」，离线 / 微软账户区分旧版本地导入、本地皮肤、远程待下载 / 已缓存。
- `EnsureAsync` 缓存远程皮肤时同步 `AvatarPath`（同源 URL / 旧远程头像跟随缓存）；`RefreshThirdPartyTexturesAsync`
  通过 authlib 会话服务器强制刷新 textures（`SkinCache.EnsureFreshAsync` 先写 `.tmp` 再替换），失败保留旧缓存。
- 第三方账户不提供本地 PNG 覆盖入口（账户页只保留「皮肤与披风」、`SkinQuickView` 只显示「重新获取第三方皮肤与披风」）；
  离线 / 微软账户保留在皮肤与披风弹层中选择本地 PNG 与预览。
- 账户页单击账户行即切换当前账户（行内按钮不触发）；账户页只保留「皮肤与披风」入口；离线 / 微软在 `SkinQuickView` 中选择本地 PNG。

## 主题与外观

`ThemeService` 负责在运行时替换调色板资源字典（Light/Dark）并覆盖强调色（6 种）；
`Settings.Theme` 支持 `light` / `dark` / `system`，`system` 读取 Windows 应用主题并在窗口激活时刷新。
`Settings.BackgroundImagePath` 由主窗口背景 Image 渲染，设置变化通过 `AppServices.SettingsChanged` 即时生效。
默认外观为 `fresh`（默认预设）+ `glass`（玻璃）；内置预设统一使用玻璃风格，手动选「简约」会把
`AppearancePreset` 置为 `none`（自定义）。旧配置的内置预设 + `flat` 由 `ThemeService.MigrateLegacyUiStyle`
在启动应用外观时迁回 `glass` 并保存。侧栏 / 游戏页入口隐藏通过 `ShellViewModel.RefreshNav` 即时重建导航。

## 安全

- 所有用户输入路径在写入前校验：实例名经 `Paths.SafeFolderName` 清洗，版本号经 `Paths.IsSafeVersionId` 白名单校验。
- 依赖库、资源对象、整合包 / 存档解压路径统一通过 `Paths.CombineInside` 校验，拒绝 `..` 与绝对路径；
  资源对象名必须是 40 位 SHA1。
- 下载内容做 SHA1 校验（可开关），社区文件来源与许可证由用户自行确认（见 `THIRD-PARTY-NOTICES.md`）。
- 账户令牌与 CurseForge API Key 仅保存在本机，不上传。
- 日志分享默认只在本机生成脱敏报告；可选上传由 `LogShareService` 在用户确认后发送到第三方公开粘贴站 mclo.gs，
  启动器不运营上传服务、不自动上传；报告脱敏（IP / 令牌 / 用户名 / 数据目录）在生成阶段完成。
- QA 可设置 `LCL_TRACE_BINDINGS=1` 输出 WPF 绑定警告到 `logs/bindings.log`。

## 线程与 UI

下载/安装/启动都是 `async`，进度通过 `IProgress<InstallProgress>` / `IProgress<LaunchProgress>` 回到 UI 线程；
`Downloader` 内部用并发 worker + 200 ms 节流进度，空闲读超时 30 s。日志事件在后台线程触发，
订阅方需要使用 `Dispatcher`（MainWindow / 各页面均已处理）。

弹层滚轮：`Controls/WheelScrollIsolation` 在 App 启动时注册 `ScrollViewer` 与 `Window` 的 `PreviewMouseWheel`
类处理器；只要列表型 Popup（ComboBox 下拉、版本筛选、账户切换等）打开，无论指针在弹层内还是页面 / 侧栏上，
都滚动该弹层列表并始终 `Handled`（菜单 / 提示弹层不接管）；关闭后页面滚动恢复，页面自身滚动仍走 `SmoothScroll`。
运行卡片在内容区右下角、Toast 在左下角。

## 体积

框架依赖发布（`--self-contained false`）单文件约 2.2 MB；运行时使用系统 .NET 10 Desktop Runtime，
这与 PCL2 使用 .NET 的思路一致。
