# Lively Craft Launcher

一个轻快的 Windows Minecraft 启动器，使用 **.NET 10 + WPF** 构建，纯白 / 纯黑背景 + 液态玻璃卡片。

## 为什么是 WPF

- **体积小**：发布单文件约 1.0 MB（依赖 .NET 10 桌面运行时）。
- **内存低**：运行时占用几十 MB。
- **技术栈**：.NET 10 / WPF，与 PCL2 同类。

## 目录结构

```
wpf/
  LivelyCraft.csproj      net10.0-windows，UseWPF，版本号在 <Version> 中维护
  App.xaml(.cs)           应用入口、主题初始化、无界面自检（LCL_SELFTEST）
  MainWindow.xaml(.cs)    无边框窗口、左侧导航、页面子菜单、命令面板、动态状态栏、拖拽导入
  Themes/                 Light / Dark 调色板 + Styles.xaml（卡片、按钮、输入框、下拉框）
  Controls/               SkinPreview（2D 皮肤预览）
  Models/                 Settings / Instance / Account / ServerEntry / CrashReport / VersionSummary …
  Services/               Store / Paths / Java / JavaInstaller / Mojang / Downloader / GameInstaller /
                          Launcher / ServerPing / ServerDatIO / Modrinth / CurseForge /
                          ModScanner / ModPackInstaller / Backup / LanDiscovery / Tunnel / Crash / Auth / Locale …
  ViewModels/             Shell（导航树）与各页面 VM（下载 / 实例 / 游戏 / 账户 / 设置 / 资源 / 配置）
  Views/                  上述页面 + 日志 / 崩溃 / 依赖 / 冲突 / 登录 / Java / 实例选择 / 文本输入等窗口
scripts/
  wpf-shot.ps1            运行应用并截图（支持子页面 / 对话框 / 指定窗口标题）
  verify-pages.ps1        逐页启动冒烟，检查窗口与 stderr
  run-checks.ps1          运行无依赖自检（NBT / 路径安全 / 下载源映射 / servers.dat）
tests/
  LivelyCraft.Checks/     控制台自检程序（引用构建产物，无第三方包，失败返回非 0 退出码）
docs/
  ARCHITECTURE.md         进程模型、数据流、启动链路
  VERIFICATION.md         构建 / 冒烟 / 网络 / 功能 / 安全验证记录（含 1.0.0）
  CODE-REVIEW-0.89.md     0.89.0 全项目检查报告（已修复项、验证与后续建议）
  FEATURE-GAP-2026-12.md  与主流启动器的功能对照、缺口与后续优先级
  ROADMAP.md              历史功能规划（0.8.0 时期，已归档；当前状态以 README / CHANGELOG 为准）
  WPF-CORE-CONTRACT.md    WPF 迁移期的接口契约（已归档，仅作历史参考）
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

## 已实现

### 下载与安装
- 版本清单（正式版 / 快照 / 愚人节 / 远古版 / 全部）、搜索、类型图标。
- 版本安装：客户端 jar、依赖库、资源对象、natives（x64 / arm64 精确选择），并发下载、镜像回退、SHA1 校验、断点续传式跳过。
- 加载器：原版 / Fabric / Quilt / Forge / NeoForge（后两者通过官方安装器，需要 Java）/ OptiFine（检测与引导）。
- 下载源三档（仅官方 / 仅镜像 / 优先官方），**版本列表源与文件下载源独立生效**；并发数、限速、完整性校验均可配置。
- 实例：新建 / 导入已有文件夹 / 多游戏目录扫描 / **重命名（同步迁移目录）** / 删除 / 收藏 / 检查并修复 / 导出 / 克隆 / 独立目录（版本隔离）。
- 每实例独立设置：内存、Java、JVM 参数、游戏参数、版本隔离、**启动前 / 退出后命令**（cmd /c，输出写日志）。

### 外观
- 深色 / 浅色 / **跟随系统**主题，6 种强调色（粉 / 蓝 / 绿 / 紫 / 橙 / 红），**自定义背景图**，全部运行时生效。
- 状态栏动态显示检测到的 Java 与真实版本号；自定义信息进入窗口标题。

### 启动
- 真实启动链路：准备文件 → 选择 Java（不足时提示并给出所需版本）→ 组装参数 → 启动进程 → 逐行转发日志。
- 兼容新旧参数格式（`arguments` / `minecraftArguments`）、`${...}` 占位符、`rules` 的 OS/arch 判断。
- 服务器直连：1.20+ 使用 `--quickPlayMultiplayer`，旧版本回退 `--server/--port`。
- 设置生效：游戏窗口大小（默认 854×480 / 1280×720 / 1920×1080 / 全屏）、进程优先级、启动器行为（保持不变 / 隐藏 / 退出）、
  自定义信息（窗口标题与状态栏）、`--width/--height` 与 `${resolution_width}` 占位符。
- 日志：stdout/stderr 实时转发；退出时写 `logs/latest.log`；**日志查看器**可查看启动器日志 / 最新游戏日志 / 自检 / 最近崩溃。
- 崩溃分析：退出码、崩溃报告、模组缺失、Java 版本、内存、OpenGL 等规则识别，崩溃窗口可导出报告。
- 状态栏动态显示检测到的 Java 与真实版本号。

### 游戏与联机
- 主布局：左侧竖向导航（主页 / 游戏 / 下载 / 账户 / 联机 / 设置）+ 内容区；当前页面的子菜单在侧栏内展开。
- 游戏分组子菜单：全部版本 / 单人存档 / 服务器列表 / 多开 / 游戏截图；多开支持逐行选择「账户 + 启动版本」并依次启动，游戏截图支持缩略图预览与打开目录。
- 窗口与状态栏：品牌图标 + 面包屑 + Ctrl+K 搜索 + 最小化 / 最大化（双击标题栏）/ 关闭；底部状态栏显示 Java、当前版本、账户与版本号。
- 视觉体系：强调色图标块、统一样式卡片与标题区、空态 / 骨架 / 筛选 / 悬停与键盘焦点反馈、深浅主题与四套外观预设；主页统计卡、版本卡、下载任务、设置与关于页均已完成视觉统一。
- 主页：Hero 卡片显示当前版本、Java / 游戏目录、启动与版本设置；下方统计条（总时长 / 本周 / 启动次数 / 版本数）和最近存档 / 服务器 / 版本三列卡片。主页模块、Hero、统计条与最近内容条数可在 设置 → 外观 → 主页与动效 调整。
- 设置：帮助页内直接显示当前账户 / 联机方式；数据页内嵌日志分析 / 日志分享 / 存储清理（原账户、联机、日志、清理子页已删除）；侧栏仅保留 启动 / 游戏配置 / 下载 / 外观 / 数据 / 帮助 / 关于。
- 版本页：按「可安装 Mod / 常规版本 / 错误的版本」分组的卡片网格，支持启动、版本设置、收藏、修复、删除、右键菜单与批量多选；左键不显示选中框；右键菜单提供版本设置 / 收藏 / 修复 / 备份 / 备份与恢复 / 克隆 / 导出等操作。
- 版本备份与恢复：版本右键「备份与恢复…」或版本设置 → 导出 → 管理备份，可查看当前版本的手动 / 自动 / 恢复前安全备份，支持立即备份、恢复、删除与打开位置；恢复前会自动创建安全备份，不删除备份里没有的较新文件，并明确提示覆盖范围。
- 命令面板与快捷键：`Ctrl+K`（或标题栏「搜索 Ctrl K」）快速跳转页面、设置分区或刷新当前页；`↑ ↓` 选择、`Enter` 打开、`Esc` 关闭；`Ctrl+1…8` 切换侧栏页面，`F5` 刷新当前页，`Esc` 关闭弹层。
- Mod 管理：批量「启用 / 禁用」合并（混合选中优先启用）、全选 / 全不选切换、冲突检测支持嵌套 jar 与加载器内嵌模块，减少误报。
- 左下角账户卡使用玩家皮肤头颅；冲突检测窗口支持打开 Mod 文件夹与复制报告。
- 资源包与光影：版本设置里管理本地资源包（启用 / 禁用写入 options.txt、保留其它选项、已启用徽标）、光影包（打开目录 / 导入本地 .zip / 删除 / 刷新）；两者都支持按 Modrinth 哈希检查更新、单个或全部更新——资源包更新后自动同步 options.txt 启用项，光影更新不写 options.txt 并提示在游戏内重新选择；只对 Modrinth 上架且为 `.zip` 的包生效。
- 光影前置引导：版本设置 → 光影顶部检测 Iris / Sodium / Fabric API（及 OptiFine）是否已安装；Fabric / Quilt 支持「一键安装光影前置」从 Modrinth 安装缺失项（release 优先、按游戏版本 / 加载器匹配，Quilt 自动回退 Fabric 版本），Forge / NeoForge / 原版给出对应手动引导，并可跳到 Mod 管理或模组目录。
- 世界数据包：原版数据包按存档生效。存档右键「数据包…」打开管理弹层，可管理该世界 `datapacks`（导入本地 .zip、打开位置、删除、检查更新 / 单个或全部更新）；「版本数据包池」列出所属版本 `datapacks` 里尚未在世界的项，可单个 / 全部导入（只复制、不删池文件）；无实例的游戏根目录存档仍可本地管理但不启用更新与池。下载页的「数据包」会先下载到版本 `datapacks` 池，再到这里导入具体世界。
- 日志分享：默认在本地生成脱敏 txt 报告（隐藏 IP、令牌、用户名与数据目录）；可在确认后可选上传到第三方公开粘贴站 mclo.gs，上传成功后显示公开链接并支持复制 / 打开；启动器不运营上传服务，也不会自动上传。
- 自检覆盖冲突扫描、资源包启用 / 更新重命名、备份创建 / 安全备份 / 恢复 / 删除、存档搜索 / 重命名 / 复制 / 导出、世界数据包扫描 / 池导入 / 本地导入 / 更新目标校验 / 删除、光影前置检测与版本选择、日志上传响应校验、展示名去重、拖拽登录解析、主页设置迁移等回归场景（246 项断言）。
- 单人存档：**扫描所有版本 / 实例的存档**（含游戏根目录），按版本分组显示，支持搜索（名称 / 版本 / 路径，可与显示隐藏、仅看收藏叠加）、收藏、进入 / 隐藏 / 取消隐藏 /
  **备份 zip / 导入 zip / 删除 / 打开目录 / 大小统计**，右键可重命名、复制一份、导出为 zip（根目录含 level.dat，可再导入）；空态区分「还没有存档 / 都被隐藏 / 没有收藏 / 没有匹配」。
- 局域网世界扫描（SLP 广播）并一键加入；联机地址直连。
- 公网隧道接入层：选择 FRP / VoxLink / 陶瓦 可执行文件与参数模板，由启动器启动并转发日志（FRP / VoxLink 自备）。
- 陶瓦（Terracotta）模块一键下载：联机页「下载陶瓦模块」自动从 GitHub 下载 / 解压 Windows 版并填好程序路径（支持镜像回退与手动下载提示），已安装时显示「重新下载」。
- 第三方账户全局拖拽登录：任意页面拖入 authlib-injector 的 JSON / txt / `.url` / 浏览器链接（HTML、URI-list、标题夹带地址）即可拉起第三方登录并预填认证服务器。
- 拖拽整合包支持 CurseForge `.zip`（需在「设置 → 社区」填 API Key），与 `.mrpack` 一起按内容自动识别。
- 多开：勾选多个账户并发启动。

### 账户与资源
- 离线账户、微软正版登录（设备码流程：Xbox Live → XSTS → Minecraft Services）、第三方 Yggdrasil（LittleSkin 等）。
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
  界面缩放、视角摇晃，并支持 **25 个常用按键的自定义绑定**（恢复默认、未知键保留）。
- 实例列表在需要修复的实例行尾直接提供「修复」按钮（设置 → 启动 可关闭），不再单独占一个子页面。
- 新增：导出启动脚本、本地内容批量启用/禁用/清理、JVM 预设、崩溃自动分析开关、界面动画（开关 + 速度）。
- 实例列表支持 Ctrl/Shift 多选 + 批量启动/收藏/删除；实例详情分为 概览 / 实例设置 / 内容 / 管理 二级菜单。
- 统一主题对话框（替代系统 MessageBox）、平滑滚动、拖入 mod/整合包时的动画提示层；主页切换启动版本会同步左上角与状态栏。
- 实例设置改为「⚙ 设置」弹窗；账户页右上角「＋ 添加账户」支持离线 / 微软 / 第三方；启动缺少 Java 时才提示下载推荐 Java。
- 新增启动失败错误报告（可能原因 / 建议 / 模组冲突 / 日志末尾）；窗口圆角；背景支持纯色 / 图片；设置内新增帮助页与功能隐藏。
- 下载设置改为 来源/更新/速度/网络 分段页（资源平台、自动检查模组更新、更新通道、HTTP 代理）；联机页改为 房间/网络诊断/联机帮助 三个子页。
- 不再自动创建默认账户；首次启动显示用户协议；无账户启动会弹出添加账户；全局进度在左下角、拖拽导入用自动消失的 Toast。
- 新增游戏截图页（预览/删除/打开目录）、加载器配色实例图标、按键捕获绑定；Fabric 元数据改用 BMCLAPI 镜像回退。
- 实例设置改为独立「版本设置」页（概览/设置/修改/Mod 管理/导出、自定义图标）；主页游戏入口合并进当前实例卡片；游戏目录逐行 ✕ 删除与顶部提示条。
- 自动模组更新默认关闭并在开启时提示冲突风险；外观新增主题预设/强调色与自定义图片背景预览；联机页补充跨启动器（局域网 / 陶瓦房间码）说明。
- 0.14.0：修复首次协议需重开；下载本体显示实时进度并支持取消（45 秒无进度自动重试）；主页改为最近单人游戏/最近服务器；游戏目录下拉项内 ✕；版本设置新增游戏截图入口；窗口尺寸适配屏幕。
- 数据目录、主题 / 强调色 / 背景图、Java 自动下载（8 / 17 / 21 / 25）与**手动导入本地 Java**。
- 拖拽导入：`.jar` 进当前实例 mods；`.mrpack` / CurseForge 整合包走整合包安装。
- 模组管理：启用 / 禁用 / 删除 / 冲突检测（重复模组、缺失前置、损坏文件）。
- 1.0.0 功能补齐：删除左下角启动圆圈/电源按钮、运行列表自动关闭、下载页可选加载器旧版本、陶瓦房间码自动填入、版本导入/导出启动脚本、资源包与光影本地导入、本地皮肤导入与 2D 预览。
- 1.0.0 修复：左下角启动圆环 / 全局进度卡 / Toast 浮层不可见（主窗口第 3 行高度 0）；「修复」按钮改为安装后本地校验，缺文件不再假成功；程序集显示名统一为 Lively Craft Launcher。
- 1.0.0：全面 QA 与收尾——干净构建 0 警告、102 项断言、30 个页面冒烟全部通过；删除 NBT 工具 / NewsItem / TaskProgress / 无引用事件等死代码；修正设置页与关于页过时文案；文档与版本状态更新。
- 0.99.1：启动游戏后等待游戏窗口真正出现才结束启动流程（等待期间显示「等待游戏窗口出现…」），进程提前退出仍按启动失败处理。
- 0.99.0：全项目动画——按钮/导航/开关/下拉/输入框/提示的悬停与切换过渡，窗口打开、进度卡、运行中按钮、Toast 动画。
- 0.98.4：移除设置账户页的微软登录说明块。
- 0.98.3：版本图标换用 HMCL（GPL-3.0）素材，含原版草方块 / Fabric / Forge / NeoForge / Quilt / OptiFine / Legacy Fabric。
- 0.98.2：删除账户设置里的内置应用 ID 提示句。
- 0.98.1：「下载 → 原版」版本列表图标改为草方块。
- 0.98.0：下载模组/整合包/资源包/数据包/光影的来源改为 PCL2 风格分段按钮，来源跨资源页同步并写回默认平台，分类跟随来源（新增 CurseForge 官方分类与 categoryId 搜索）。
- 0.97.0：内置官方 Steve/Alex 默认头像并支持离线账户借用微软头像；版本列表默认按 PCL2 分类并换成方块图标（含错误的版本）；微软登录内置应用 ID、设备码自动复制、403 原因提示；登录页增加拖拽失效兜底入口。
- 0.96.0：修复第三方拖拽登录（含 LittleSkin）、默认头像改为正版 Steve、版本列表分类分组、页面/弹层动画、启动圆环改进、移除外观「浅粉」。
- 0.95.0：参考 PCL2 / HMCL / Prism 增加版本右键菜单、克隆版本、Mod 更新检查与一键更新。
- 0.94.0：清理废旧代码（删除开服服务层、Electron 存档、无入口的旧弹层与死方法、未使用主题资源），发布体积减少约 87 KB，启动中位 548 ms。
- 0.93.0：按反馈移除开服功能；重构联机板块与设置页信息架构；修复添加服务器（SRV 域名）闪退、全局拖拽第三方登录、游戏目录删除、存档备份还原、主页停止游戏、语言同步；版本设置改为自动保存并精简；下载版本列表优化；左下角新增启动圆圈/停止电源按钮；第三方账户显示皮肤头颅。
- 0.92.0：整合包安装记录来源并支持「检查更新 / 一键更新」（更新前自动备份）；版本设置 → Mod 管理新增搜索与批量启用 / 禁用 / 删除；设置 → 账户补充 Azure 应用注册要求与登录错误提示，并实时显示客户端 ID 状态。 **Paper / Purpur 插件服核心**（自动取最新构建、校验、按核心切换）；版本设置新增 **CFPA 模组汉化包一键安装**（MD5 校验 + 自动启用 + API 限流回退）；设置页新增 **Java 下载（8/17/21/25）与 Java 目录**、关于页 **游玩统计**（本周时长跨周自动清零）；备份页新增 **退出游戏自动备份**（保留 1/3/5/10 份）；JVM 预设新增 **Aikar 性能参数**。
- 0.90.0：账户头像改为显示皮肤头颅（远程皮肤后台缓存）；联机页新增「下载陶瓦模块」并自动配置；第三方账户支持全局拖拽登录；拖拽整合包支持 CurseForge zip；版本列表与开服运行选项布局优化。
- 0.89.0（全项目检查与修复）：NBT `IntArray` / `LongArray` 写入补回长度前缀（此前改存档游戏规则会写坏 level.dat）；`servers.dat`、账户令牌、原版版本 JSON 改为「先备份 / 原子写」；自更新与 authlib-injector 增加校验（清单必须带 sha256、jar 校验 ZIP 头与大小）；Java 检测、头像解码、整合包哈希移出 UI 线程，版本列表启用分组虚拟化；恢复「设置 → 社区」入口，F5 刷新真正生效，崩溃报告在已有弹窗时不再丢失。详见 [CHANGELOG](CHANGELOG.md)。

## 尚在完善（详见 [功能对照与缺口分析](docs/FEATURE-GAP-2026-12.md) 与 [功能路线图](docs/ROADMAP.md)）

- **多语言界面**：UI 文案目前为中文；游戏内 `lang` 已跟随系统写入。
- **导入其它启动器实例**：支持扫描 `.minecraft` / `versions` 以及 Prism / MultiMC 实例内的 `.minecraft`（按独立版本导入）；Modrinth App 等使用独立 profile 目录的启动器与整实例迁移（自动合并 mods / 配置）尚未实现。
- **微软皮肤上传 / 披风**：需要 Microsoft 授权范围与皮肤 API；当前支持本地皮肤导入、皮肤库与头颅预览，披风仅展示已有信息。
- **启动器自动更新**：已支持可配置更新清单（version / url / sha256），但需要正式发布地址与签名渠道；默认不联网检查。
- **房间码联机**：需要托管中转服务；当前为「第三方隧道程序 + 参数模板」接入层（陶瓦模块可一键下载，房间本身仍由陶瓦 / 公共节点中转）。
- **亚克力 / Mica 背景**：需要 DWM 原生 API。
- **在线日志分享的隐私边界**：上传为手动确认后的第三方 mclo.gs 公开链接，报告仍可能包含玩家名 / 服务器地址 / 模组列表；删除需到 mclo.gs 网站处理，启动器不保存或代理上传。
- 游戏窗口标题：Minecraft 本体不提供自定义窗口标题参数，设置项已标注不生效。

## 界面

![主页](shots/wpf-home.png)

![游戏 / 存档](shots/wpf-games.png)

![世界数据包](shots/wpf-datapacks.png)

![多开](shots/wpf-multi.png)

![联机 / 房间](shots/wpf-join.png)

![版本设置](shots/wpf-instance-settings.png)

![备份与恢复](shots/wpf-backup.png)

![光影管理](shots/wpf-shaders.png)

![游戏截图](shots/wpf-screenshots.png)

![实例](shots/wpf-instances.png)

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
- [功能路线图（含 BlockHelm 对标）](docs/ROADMAP.md)
- [变更记录](CHANGELOG.md)
- [第三方声明与许可证](THIRD-PARTY-NOTICES.md)

## 许可证与声明

- 本项目以 **GPL-3.0-only** 发布，完整文本见 [LICENSE](LICENSE)；第三方服务、参考项目与商标声明见
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- **轻量化**是硬性设计约束：运行时只依赖 .NET 10 / WPF（BCL），**没有 NuGet 第三方包**；
  发布单文件约 1 MB，内存占用几十 MB。
- 功能规划参考了同样以 GPL-3.0 发布的 BlockHelm Launcher，并对照 Axolotl Launcher（GPL-3.0-only）
  核对公开协议行为；`1/` 下的参考源码 / 程序**仅作本地对照，已被 `.gitignore` 排除，不参与构建与分发**。
  LCML 没有开源许可证，因此**只做黑盒功能对照，不复制其任何代码或资源**。
- 微软登录**不内置**任何第三方 Azure 应用 ID：请在「设置 → 账户 → 微软应用 ID」填写自己在 Microsoft Entra
  注册的公共客户端 GUID（2023 年 5 月后创建的应用还需申请 Minecraft API 访问权限）。
- 0.94.0 起服务端托管相关代码已从仓库彻底移除（仅保留服务器列表 / 联机 / 服务器状态查询）。
- 本启动器是独立第三方程序，**非 Minecraft 官方产品**，与 Mojang / Microsoft 无隶属或背书关系；
  请使用合法的 Minecraft: Java Edition 副本。
