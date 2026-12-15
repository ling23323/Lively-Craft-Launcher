# Lively Craft Launcher

一个轻快的 Windows Minecraft 启动器，使用 **.NET 10 + WPF** 构建，纯白 / 纯黑背景 + 液态玻璃卡片。

## 为什么是 WPF

- **体积小**：框架依赖发布单文件约 2.2 MB（依赖 .NET 10 桌面运行时）。
- **内存低**：运行时工作集约 100–130 MB（含 .NET 运行时）。
- **技术栈**：.NET 10 / WPF，与 PCL2 同类。

## 目录结构

```
wpf/
  LivelyCraft.csproj      net10.0-windows，UseWPF，版本号在 <Version> 中维护
  App.xaml(.cs)           应用入口、主题初始化、首次启动协议、无界面自检（LCL_SELFTEST）
  MainWindow.xaml(.cs)    无边框窗口、左侧导航、页面子菜单、命令面板、拖拽导入
                          （MainWindow.CommandPalette / DragDrop / Modal / Notifications 四个 partial）
  Themes/                 Light / Dark 调色板 + Styles.xaml（卡片、按钮、输入框、下拉框）
  Controls/               ModalHost（应用内模态）、SkinPreview（2D 皮肤预览）、
                          SmoothScroll（平滑滚动）、WheelScrollIsolation（弹层滚轮隔离）
  Models/                 Settings / Instance / Account / ServerEntry / CrashReport / VersionSummary …
  Services/               核心与账户：Store / Paths / AppServices / AccountTokens / AccountSkins / SkinCache /
                          MojangClient / MicrosoftAuth / YggdrasilAuth / AuthlibInjector / AuthlibServerParser
                          下载与启动：Downloader / GameInstaller / LauncherService / JavaService / JavaInstaller /
                          LoaderVersionService / GlobalProgress / UpdateService / TrayService
                          资源与整合包：ModrinthClient / CurseForgeClient / ModScanner / ModPackInstaller /
                          ModpackExporter / ModpackUpdateService / ResourcePackOptionsService /
                          ModLanguagePackService / ShaderPrerequisiteService / WorldDatapackService
                          服务器与联机：ServerPingService / ServerDatIO / LanDiscoveryService / TunnelService /
                          TerracottaService / TerracottaBridge / TerracottaRoomCode
                          维护与诊断：BackupService / DataBackupService / InstanceDeletionService / ExternalInstanceImportService /
                          CrashAnalyzer / LogShareService / LocaleService
  ViewModels/             Shell（导航树）与各页面 VM（主页 / 版本 / 下载 / 资源 / 服务器 / 账户 / 配置 / 设置）
  Views/                  上述页面 + 日志 / 崩溃 / 依赖 / 冲突 / 登录 / Java / 实例选择 / 文本输入 /
                          世界数据包 / 备份与恢复 / 运行列表 / 皮肤与披风 等窗口与弹层
scripts/
  wpf-shot.ps1            运行应用并截图（支持子页面 / 对话框 / 指定窗口标题）
  verify-pages.ps1        逐页启动冒烟（28 项页面），检查窗口与 stderr
  run-checks.ps1          运行无第三方依赖自检（NBT / 路径安全 / 下载源映射 / servers.dat / 数据包 /
                          版本删除安全 / 外观与预设 / 弹层滚轮 / 陶瓦房间码 / 账户皮肤 / 备份与存档 /
                          光影前置 / 日志上传 等，当前 357 项断言）
tests/
  LivelyCraft.Checks/     控制台自检程序（引用构建产物，无第三方包，失败返回非 0 退出码）
docs/
  ARCHITECTURE.md         进程模型、数据流、启动链路与当前模块
  VERIFICATION.md         构建 / 冒烟 / 网络 / 功能 / 安全验证记录（含 1.0.0）
  CODE-REVIEW-0.89.md     0.89.0 全项目检查报告（已归档，仅作历史参考）
  FEATURE-GAP-2026-12.md  与主流启动器的功能对照、缺口与后续优先级
  ROADMAP.md              历史功能规划（0.8.0 时期，已归档；当前状态以 README / CHANGELOG 为准）
  WPF-CORE-CONTRACT.md    WPF 迁移期的接口契约（已归档，仅作历史参考）
shots/                    README 界面截图（27 张）
CHANGELOG.md              版本与后续更新记录
LICENSE                   GPL-3.0 许可证全文
THIRD-PARTY-NOTICES.md    第三方服务、参考项目、EULA/账户授权与商标声明
dist-wpf/                发布产物（框架依赖单文件，被 .gitignore 忽略）
1/                       本地参考实现（Axolotl / BlockHelm / LCML，不参与构建，已 gitignore）
```

## 构建与运行

需要 **.NET 10 SDK**（开发）与 **.NET 10 Desktop Runtime**（运行）。

```powershell
# 构建
dotnet build wpf\LivelyCraft.csproj -c Release
wpf\bin\Release\net10.0-windows\Lively Craft Launcher.exe

# 发布单文件（框架依赖）
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf

# 页面冒烟 / 截图 / 逻辑自检
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
powershell -ExecutionPolicy Bypass -File scripts\wpf-shot.ps1 -Out wpf-home.png -Page home
powershell -ExecutionPolicy Bypass -File scripts\run-checks.ps1
```

数据目录默认为**便携模式**：`<exe 所在目录>\LCL`（旧版 `data` 会自动迁移）；目录不可写时回退 `%APPDATA%\LivelyCraftLauncher`，
也可用环境变量 `LCL_DATA_DIR` 覆盖。首次以便携模式启动会自动迁移旧的 `launcher.json`。
游戏目录默认 `<exe 所在目录>\.minecraft`（与 `LCL` 同级），可在设置或实例页修改（支持多游戏目录）。
启动器**不自动创建默认账户**：首次启动显示用户协议；没有账户时启动游戏 / 联机等操作会弹出添加账户提示。

## 已实现

### 下载与安装
- 版本清单（正式版 / 快照 / 愚人节 / 远古版 / 全部）、搜索、类型图标。
- 版本安装：客户端 jar、依赖库、资源对象、natives（x64 / arm64 精确选择），并发下载、镜像回退、SHA1 校验、断点续传式跳过。
- 加载器：原版 / Fabric / Quilt / Forge / NeoForge（后两者通过官方安装器，需要 Java）/ OptiFine（检测与引导）。
- 下载源三档（仅官方 / 仅镜像 / 优先官方），**版本列表源与文件下载源独立生效**；并发数、限速、完整性校验均可配置。
- 实例：新建 / 导入已有文件夹 / 多游戏目录扫描 / **重命名（同步迁移目录）** / 删除 / 收藏 / 检查并修复 / 导出 / 克隆 / 独立目录（版本隔离）；「导入版本…」支持 `.minecraft` / `versions`（PCL2 / HMCL 等）、Prism / MultiMC 实例（共享 `.minecraft`）与 Modrinth App profile / `profiles` 目录（共享 profile；当前游戏目录已有版本文件时直接就绪，否则首次使用需修复补全版本文件）。
- 每实例独立设置：内存、Java、JVM 参数、游戏参数、**启动前 / 退出后命令**（cmd /c，输出写日志）。

### 外观
- 深色 / 浅色 / **跟随系统**主题，6 种强调色（粉 / 蓝 / 绿 / 紫 / 橙 / 红），**自定义背景图**，全部运行时生效。
- 默认外观为「默认」预设（玻璃风格 + 浅色 + 粉色）；四个内置预设统一使用玻璃风格，手动选「简约」会把当前外观改为「自定义」，旧配置「默认 + 简约」会自动迁回玻璃；自定义信息进入窗口标题。
- 侧栏与游戏页入口可在 设置 → 外观 即时隐藏 / 显示，无需重启；当前页被隐藏时自动回退主页。

### 启动
- 真实启动链路：准备文件 → 选择 Java（不足时提示并给出所需版本）→ 组装参数 → 启动进程 → 逐行转发日志。
- 兼容新旧参数格式（`arguments` / `minecraftArguments`）、`${...}` 占位符、`rules` 的 OS/arch 判断。
- 服务器直连：1.20+ 使用 `--quickPlayMultiplayer`，旧版本回退 `--server/--port`。
- 设置生效：游戏窗口大小（默认 854×480 / 1280×720 / 1920×1080 / 全屏）、进程优先级、启动器行为（保持不变 / 隐藏 / 退出）、
  自定义信息（窗口标题）、`--width/--height` 与 `${resolution_width}` 占位符。
- 日志：stdout/stderr 实时转发；退出时写 `logs/latest.log`；**日志查看器**可查看启动器日志 / 最新游戏日志 / 自检 / 最近崩溃。
- 崩溃分析：退出码、崩溃报告、模组缺失、Java 版本、内存、OpenGL 等规则识别，崩溃窗口可导出报告。
### 游戏与联机
- 主布局：左侧竖向导航（主页 / 游戏 / 下载 / 账户 / 联机 / 设置）+ 内容区；当前页面的子菜单在侧栏内展开。
- 游戏分组子菜单：全部版本 / 单人存档 / 服务器列表 / 联机；截图与投影在版本设置中管理。
- 窗口与导航：品牌图标 + 面包屑 + Ctrl+K 搜索 + 最小化 / 最大化（双击标题栏）/ 关闭；底部无状态栏，内容区占满窗口。
- 视觉体系：强调色图标块、统一样式卡片与标题区、空态 / 骨架 / 筛选 / 悬停与键盘焦点反馈、深浅主题与四套外观预设；主页统计卡、版本卡、下载任务、设置与关于页均已完成视觉统一。
- 主页：Hero 卡片显示当前版本、Java / 游戏目录、启动与版本设置；下方统计条（总时长 / 本周 / 启动次数 / 版本数）和最近存档 / 服务器 / 版本三列卡片。主页模块、Hero、统计条与最近内容条数可在 设置 → 外观 → 主页与动效 调整。
- 设置：侧栏保留 启动 / 游戏配置 / 下载 / 外观 / 数据 / 帮助 / 关于；帮助页提供搜索、常用问题与 7 张说明卡（启动与 Java / 安装版本与整合包 / 账户与登录 / 崩溃与日志 / 联机 / 数据与备份 / 资源与日志），并显示当前账户 / 联机方式；数据页内嵌游戏日志分析、日志分享与存储清理入口（也可从命令面板 `Ctrl+K` 打开）。
- 版本页：按「可安装 Mod / 常规版本 / 错误的版本」分组的卡片网格，支持启动、版本设置、收藏、修复、删除、右键菜单与批量多选；当前版本仅用「当前版本」徽标标识，强调选框只跟随鼠标悬停的卡片（移出即无框），左键点击不显示选中框；右键菜单提供启动游戏 / 版本设置 / 收藏 / 设为当前 / 打开版本目录 / 复制版本目录 / 打开 Mod 目录 / 检查并修复 / 备份 / 备份与恢复 / 克隆 / 导出整合包 / 导出启动脚本 / 删除等操作。
- 版本删除：确认框默认只删除版本记录（保留游戏文件），可勾选「删除游戏文件（不可恢复，含 mods / 存档 / 配置）」递归删除该版本自己的目录；检测到运行中、游戏根目录 / 共享目录 / 其它版本目录重叠、链接 / 联接点、系统或启动器目录、Modrinth App 共享 profile 时禁用勾选并说明原因；批量删除需全部目标可删除才启用，文件删除失败会保留对应版本记录并提示。
- 加载器版本文件：Fabric / Quilt / Forge / NeoForge / OptiFine 实例的版本 JSON 按加载器版本目录定位（`fabric-loader-…`、`…-forge-…`、`neoforge-…` 等），修复校验与启动前检查不再要求 `versions/<基础版本>/<基础版本>.json`；基础版本客户端 jar 缺失时给出明确提示，修复与启动判断保持一致；修复校验目录按实例所属目录 / 当前游戏目录回退（Modrinth profile 修复后使用当前游戏目录，Fabric / Quilt 等加载器版本同样通过）。
- 版本备份与恢复：版本右键「备份与恢复…」或版本设置 → 导出 → 管理备份，可查看当前版本的手动 / 自动 / 恢复前安全备份，支持立即备份、恢复、删除与打开位置；恢复前会自动创建安全备份，不删除备份里没有的较新文件，并明确提示覆盖范围。
- 命令面板与快捷键：`Ctrl+K`（或标题栏「搜索 Ctrl K」）快速跳转页面、版本设置、备份与恢复、下载任务、设置分区（启动 / 游戏配置 / 下载 / 外观 / 数据 / 帮助 / 关于）、日志分析 / 清理、日志分享或刷新当前页；`↑ ↓` 选择、`Enter` 打开、`Esc` 关闭；`Ctrl+1…8` 切换侧栏页面，`F5` 刷新当前页，`Esc` 关闭弹层。
- 运行与进度：右下角任务卡片显示运行中的版本与全局进度（点击打开运行列表），左下角 Toast 提示拖拽导入等结果；弹层 / 下拉列表打开时，无论鼠标停在列表内还是页面 / 侧栏上，滚轮都只滚动该列表，不带动主页等外层页面；关闭弹层后页面恢复滚动。
- Mod 管理：批量「启用 / 禁用」合并（混合选中优先启用）、全选 / 全不选切换、冲突检测支持嵌套 jar 与加载器内嵌模块，减少误报。
- 左下角账户卡使用玩家皮肤头颅；冲突检测窗口支持打开 Mod 文件夹与复制报告。
- 资源包与光影：版本设置里管理本地资源包（启用 / 禁用写入 options.txt、保留其它选项、已启用徽标）、光影包（打开目录 / 导入本地 .zip / 删除 / 刷新）；两者都支持按 Modrinth 哈希检查更新、单个或全部更新——资源包更新后自动同步 options.txt 启用项，光影更新不写 options.txt 并提示在游戏内重新选择；只对 Modrinth 上架且为 `.zip` 的包生效。
- 光影前置引导：版本设置 → 光影顶部检测 Iris / Sodium / Fabric API（及 OptiFine）是否已安装；Fabric / Quilt 支持「一键安装光影前置」从 Modrinth 安装缺失项（release 优先、按游戏版本 / 加载器匹配，Quilt 自动回退 Fabric 版本），Forge / NeoForge / 原版给出对应手动引导，并可跳到 Mod 管理或模组目录。
- 世界数据包：原版数据包按存档生效。存档右键「数据包…」打开管理弹层，可管理该世界 `datapacks`（导入本地 .zip、打开位置、删除、检查更新 / 单个或全部更新）；「版本数据包池」列出所属版本 `datapacks` 里尚未在世界的项，可单个 / 全部导入（只复制、不删池文件）；无实例的游戏根目录存档仍可本地管理但不启用更新与池。下载页的「数据包」会先下载到版本 `datapacks` 池，再到这里导入具体世界。
- 日志分享：默认在本地生成脱敏 txt 报告（隐藏 IP、令牌、用户名与数据目录）；可在确认后可选上传到第三方公开粘贴站 mclo.gs，上传成功后显示公开链接并支持复制 / 打开；启动器不运营上传服务，也不会自动上传。
- 自检覆盖冲突扫描、资源包启用 / 更新重命名、备份创建 / 安全备份 / 恢复 / 删除、存档搜索 / 重命名 / 复制 / 导出、世界数据包扫描 / 池导入 / 本地导入 / 更新目标校验 / 删除、光影前置检测与版本选择、日志上传响应校验、陶瓦房间码 / 邀请 / 端口覆盖、第三方皮肤来源分类与头像同步、弹层滚轮偏移 / 打开弹层消费、默认外观迁移与预设联动、版本删除安全预检与文件清理（含 Modrinth profile 保护）、Prism / MultiMC 实例识别与导入命名、Modrinth App profile 识别 / 命名 / 就绪检测、加载器版本 JSON 定位与修复校验、修复目录回退、展示名去重、拖拽登录解析、主页设置迁移等回归场景（357 项断言）。
- 单人存档：**扫描所有版本 / 实例的存档**（含游戏根目录），按版本分组显示，支持搜索（名称 / 版本 / 路径，可与显示隐藏、仅看收藏叠加）、收藏、进入 / 隐藏 / 取消隐藏 /
  **备份 zip / 导入 zip / 删除 / 打开目录 / 大小统计**，右键可重命名、复制一份、导出为 zip（根目录含 level.dat，可再导入）；空态区分「还没有存档 / 都被隐藏 / 没有收藏 / 没有匹配」。
- 局域网世界扫描（SLP 广播）并一键加入；联机地址直连。
- 公网隧道接入层：选择 FRP / VoxLink / 陶瓦 可执行文件与参数模板，由启动器启动并转发日志（FRP / VoxLink 自备）。
- 陶瓦联机房间码：联机方式选陶瓦时，「生成房间码」默认自动启动陶瓦并以其接口开房 / 修改房间码；陶瓦真正完成开房（host-ok）前不显示房间码，开好后显示陶瓦返回的真实房间码；「复制邀请」会等房间就绪后复制房间码、版本 / 加载器与 PCL2 / HMCL / Lively Craft 加入说明；「关闭房间」调用 `/state/ide` 清空房间码（陶瓦继续运行）；外部关房（waiting / exception）也会清空；粘贴合法房间码到「加入朋友的房间」可让陶瓦直接加入。
- 陶瓦（Terracotta）模块一键下载：联机页「下载陶瓦模块」自动从 GitHub 下载 / 解压 Windows 版并填好程序路径（支持镜像回退与手动下载提示），已安装时显示「重新下载」。
- 第三方账户全局拖拽登录：任意页面拖入 authlib-injector 的 JSON / txt / `.url` / 浏览器链接（HTML、URI-list、标题夹带地址）即可拉起第三方登录并预填认证服务器。
- 拖拽整合包支持 CurseForge `.zip`（需在「设置 → 社区」填 API Key），与 `.mrpack` 一起按内容自动识别。
- 下载任务：修复版本也会生成「修复」任务并显示进度 / 失败原因 / 重试；返回按钮为「返回上级」，按进入下载任务前的来源页面回退（主页、版本页、游戏页、下载页、设置分区等；来源被隐藏时回退下载页）。

### 账户与资源
- 离线账户、微软正版登录（设备码流程：Xbox Live → XSTS → Minecraft Services）、第三方 Yggdrasil（LittleSkin 等）。
- 账户页单击任意账户行即可切换当前账户（行尾重命名 / 删除按钮不触发切换）；账户操作只保留「皮肤与披风」：离线 / 微软账户可在弹层中选择本地皮肤 PNG，第三方账户以认证服务器为准。
- 第三方账户皮肤 / 披风：以认证服务器 textures 为准，账户页显示「第三方账户（已缓存 / 待下载）」；第三方账户不能用本地 PNG 覆盖，只提供「重新获取第三方皮肤与披风」；离线 / 微软账户保留本地皮肤选择与预览。
- **离线账户重命名**（自动重建离线 UUID）、删除账户；账户页合并皮肤库：扫描 `skins/*.png`、2D 预览、设为启动器头像（本地皮肤不影响游戏内皮肤）。
- Modrinth：模组 / 整合包 / 资源包 / 光影 / 数据包搜索与安装，前置依赖检测与一键补齐，
  **模组 / 资源包 / 光影更新检查**（按本地文件 SHA1 查询最新版本并替换；光影由游戏内 Iris / OptiFine 启用）。
- 下载列表：模组 / 整合包 / 资源包 / 数据包 / 光影的版本筛选改为 PCL2 风格弹层——搜索版本、已安装 / 常用 / 全部版本分组、最新标记、点选自动重搜；结果行显示支持版本、加载器与目标兼容提示；原版页提供常用版本快捷筛选。
- **资源详情窗口**：项目信息、按实例版本 / 加载器筛选的版本列表、版本详情与必需前置、指定版本安装
  （Modrinth 与 CurseForge 共用）。
- **CurseForge**（0.4.0 接入官方 v1 API）：搜索、文件列表、required 依赖、单文件安装与整合包安装。
  需要用户在「设置 → 社区」填写自己的 API Key；未配置时给出明确引导，不影响 Modrinth。
- 整合包：拖入 `.mrpack` / CurseForge `.zip` 或从资源页安装；**在线 Modrinth 整合包会真正安装到实例**
  （此前只下载文件），并支持**把实例导出为 `.mrpack`**。
- 服务器列表：ping / MOTD / 人数 / 版本、收藏、一键进入、**导入 / 导出 `servers.dat`**。

### 配置与维护
- 设置 → 游戏配置可选择**游戏根目录或任意实例/版本**的 `options.txt`，调整视场角、灵敏度、渲染距离、帧率、图形、
  界面缩放、视角摇晃，并支持 **24 个常用按键的自定义绑定**（含快捷栏 1–9；恢复默认、未知键保留）。
- 版本卡片在需要修复时直接提供「修复」按钮（设置 → 启动 可关闭）；修复过程会生成下载任务并做安装后本地校验（缺文件不再假成功）。
- 启动行为：版本隔离、JVM 预设（默认 / Aikar / G1 / ZGC / 兼容旧版）、窗口大小、进程优先级、启动器行为（保持 / 隐藏 / 退出）、
  自定义信息（仅窗口标题）与启动失败错误报告（可能原因 / 建议 / 模组冲突 / 日志末尾）。
- 下载设置分为 下载来源（下载源 / 版本列表源 / 快照 / 默认资源平台 / CurseForge Key）、下载速度（并发 / 限速 / 校验）与
  更多下载设置（模组更新检查、HTTP 代理与网络校验）；联机页分为 房间 / 网络诊断 / 联机帮助 三个子页。
- 数据与清理：数据目录、Java 自动下载（8 / 17 / 21 / 25）与**手动导入本地 Java**、数据导出 / 导入、存储清理、日志分析与日志分享。
- 其他交互：统一主题对话框、平滑滚动、窗口圆角、拖入 mod / 整合包时的动画提示层；加载器配色实例图标与 HMCL（GPL-3.0）版本图标；按键捕获绑定；自动模组更新默认关闭并在开启时提示冲突风险；联机页补充跨启动器（局域网 / 陶瓦房间码）说明。

### 其他能力与整理
- 实例与版本：Ctrl / Shift 多选 + 批量启动 / 收藏 / 删除；版本导入（扫描 `.minecraft` / `versions`）；导出启动脚本、克隆、导出 `.mrpack`；版本设置含 概览 / 修改版本 / Mod 管理 / 资源包 / 光影 / 截图 / 投影 / 导出。
- 资源与模组：拖拽 `.jar` 到当前实例 mods，拖入 `.mrpack` / CurseForge `.zip` 安装整合包；模组搜索、启用 / 禁用 / 删除、冲突检测（嵌套 jar、缺失前置、损坏文件）、更新检查；CFPA 模组汉化包一键安装；退出游戏自动备份（按设置保留份数）；关于页游玩统计（总时长 / 本周 / 启动次数）。
- 账户：内置 Steve / Alex 默认头像；微软设备码自动复制与 403 原因提示；第三方拖拽登录（含 LittleSkin）；账户皮肤头颅与披风缓存。
- 启动与下载：启动后等待游戏窗口真正出现才算启动成功；下载页可选加载器旧版本；下载卡住 45 秒自动重试。
- 近期整理：清理未使用的服务方法、模型属性与 XAML 样式（`AccountSkins` 旧本地导入 API、`WheelScrollIsolation` 未用方法、`WorldDatapackService.IsInsideDatapacks / KindText`、`PageTransitions.PlayExit`、`Store.SaveWithError`、`MojangClient.Component`、`LogShareService.SiteUrl`、`DownloadTaskRegistry.Tasks`、`InstanceDeletionService.CanDelete`、`Instance.LastCrash`，以及 `RowActionPrimary` / `TaskMetaDot` / `MonospaceTextBox` 样式）；帮助页、设置与命令面板文案按当前功能刷新，版本右键新增「复制版本目录」。完整版本历史见 [CHANGELOG](CHANGELOG.md)。

## 尚在完善（详见 [功能对照与缺口分析](docs/FEATURE-GAP-2026-12.md)；历史规划见 [ROADMAP](docs/ROADMAP.md)）

- **多语言界面**：UI 文案目前为中文；游戏内 `lang` 已跟随系统写入。
- **导入其它启动器实例**：支持选择已有 `.minecraft` / `versions` 目录按版本导入（PCL2 / HMCL 等）、直接选择 Prism / MultiMC 实例文件夹（识别实例名、共享实例 `.minecraft`，同一实例只登记一个版本），以及 Modrinth App 的 profile 文件夹 / `profiles` 目录（读取 `profile.json`、共享 profile 目录、不切换游戏目录；当前游戏目录已有版本文件时直接就绪，否则首次使用需点「检查并修复」补全版本文件，暂不自动安装）；多个不同实例合并到同一目录的整实例迁移尚未实现。
- **微软皮肤上传 / 披风**：需要 Microsoft 授权范围与皮肤 API；当前支持离线 / 微软账户在「皮肤与披风」中选择本地 PNG、皮肤库、第三方账户皮肤 / 披风同步与头颅预览，微软正版皮肤上传与披风管理尚未实现。
- **启动器自动更新**：设置 → 关于可填写更新清单（version / url / sha256 / notes）并手动「检查更新」，检测到新版本会下载到数据目录、下次启动时替换；默认不联网检查，正式发布地址与签名渠道尚未提供。
- **房间码联机**：需要托管中转服务；当前为「第三方隧道程序 + 参数模板」接入层（陶瓦模块可一键下载，房间本身仍由陶瓦 / 公共节点中转）。
- **亚克力 / Mica 背景**：需要 DWM 原生 API。
- **在线日志分享的隐私边界**：上传为手动确认后的第三方 mclo.gs 公开链接，报告仍可能包含玩家名 / 服务器地址 / 模组列表；删除需到 mclo.gs 网站处理，启动器不保存或代理上传。
- 游戏窗口标题：Minecraft 本体不提供自定义窗口标题参数，设置项已标注不生效。

## 界面

![主页](shots/wpf-home.png)

![游戏 / 存档](shots/wpf-games.png)

![世界数据包](shots/wpf-datapacks.png)

![联机 / 房间](shots/wpf-join.png)

![版本设置](shots/wpf-instance-settings.png)

![备份与恢复](shots/wpf-backup.png)

![光影管理](shots/wpf-shaders.png)

![实例](shots/wpf-instances.png)

![删除版本（可选删除游戏文件）](shots/wpf-delete-version.png)

![默认配置（配置目标）](shots/wpf-config.png)

![下载](shots/wpf-download.png)

![资源](shots/wpf-resources.png)

![资源详情与版本选择](shots/wpf-resource-detail.png)

![下载任务](shots/wpf-download-tasks.png)

![服务器](shots/wpf-servers.png)

![账户与皮肤库](shots/wpf-accounts.png)

![帮助页](shots/wpf-settings-help.png)

![登录页](shots/wpf-login.png)

![添加账户](shots/wpf-account-chooser.png)

![添加服务器](shots/wpf-addserver.png)

![首次启动协议](shots/wpf-agreement.png)

![下载设置](shots/wpf-settings-download.png)

![设置](shots/wpf-settings.png)

![许可与免责声明](shots/wpf-settings-about.png)

![主题与强调色](shots/wpf-settings-appearance.png)

![日志分享（可选上传）](shots/wpf-log-share.png)

![日志查看器](shots/wpf-logs.png)

## 文档

- [架构说明](docs/ARCHITECTURE.md)
- [验证记录](docs/VERIFICATION.md)
- [功能对照与缺口分析](docs/FEATURE-GAP-2026-12.md)
- [功能路线图（0.8.0 时期，已归档）](docs/ROADMAP.md)
- [0.89.0 全项目检查报告（已归档）](docs/CODE-REVIEW-0.89.md)
- [WPF 迁移期接口契约（已归档）](docs/WPF-CORE-CONTRACT.md)
- [变更记录](CHANGELOG.md)
- [第三方声明与许可证](THIRD-PARTY-NOTICES.md)

## 许可证与声明

- 本项目以 **GPL-3.0-only** 发布，完整文本见 [LICENSE](LICENSE)；第三方服务、参考项目与商标声明见
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- **轻量化**是硬性设计约束：运行时只依赖 .NET 10 / WPF（BCL），**没有 NuGet 第三方包**；
  框架依赖发布单文件约 2.2 MB，运行时工作集约 100–130 MB（含 .NET 运行时）。
- 功能规划参考了同样以 GPL-3.0 发布的 BlockHelm Launcher，并对照 Axolotl Launcher（GPL-3.0-only）
  核对公开协议行为；`1/` 下的参考源码 / 程序**仅作本地对照，已被 `.gitignore` 排除，不参与构建与分发**。
  LCML 没有开源许可证，因此**只做黑盒功能对照，不复制其任何代码或资源**。
- 微软登录使用启动器**内置**的 Azure 公共客户端 ID（界面不显示、用户无需配置；旧配置里的自定义 `MsClientId` 仅用于兼容旧账户续期）。
  该内置应用需通过 Mojang 审核；若返回 403 Invalid app registration 或账户没有 Minecraft: Java Edition 授权，登录页会给出原因提示。
- 本仓库不包含服务端托管 / 开服代码，仅保留服务器列表、联机与服务器状态查询。
- 本启动器是独立第三方程序，**非 Minecraft 官方产品**，与 Mojang / Microsoft 无隶属或背书关系；
  请使用合法的 Minecraft: Java Edition 副本。
