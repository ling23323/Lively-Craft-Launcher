# Lively Craft Launcher

一个轻快的 Windows Minecraft 启动器，使用 **.NET 10 + WPF** 构建，纯白 / 纯黑背景 + 液态玻璃卡片。

> 目录里还保留了 `legacy/electron/`：这是早期用 Electron + React 实现的版本，功能最完整但体积大（约 150 MB），
> 现已停止维护，仅作参考。当前产品是 `wpf/` 下的 .NET 版本。

## 为什么是 WPF

| | WPF 版（当前） | Electron 版（legacy） |
| --- | --- | --- |
| 单文件体积 | **约 1.0 MB**（依赖 .NET 10 桌面运行时） | 约 150 MB |
| 内存占用 | 几十 MB | 200 MB+ |
| 技术栈 | .NET 10 / WPF，与 PCL2 同类 | Chromium + Node |

## 目录结构

```
wpf/
  LivelyCraft.csproj      net10.0-windows，UseWPF，版本号在 <Version> 中维护
  App.xaml(.cs)           应用入口、主题初始化、无界面自检（LCL_SELFTEST）
  MainWindow.xaml(.cs)    无边框窗口、顶部导航、子菜单、动态状态栏、拖拽导入
  Themes/                 Light / Dark 调色板 + Styles.xaml（卡片、按钮、输入框、下拉框）
  Controls/               SkinPreview（2D 皮肤预览）
  Models/                 Settings / Instance / Account / ServerEntry / CrashReport / VersionSummary …
  Services/               Store / Paths / Java / JavaInstaller / Mojang / Downloader / GameInstaller /
                          Launcher / ServerPing / ServerService / ServerDatIO / Modrinth / CurseForge /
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
  VERIFICATION.md         构建 / 冒烟 / 网络 / 功能 / 安全验证记录（含 0.92.0）
  CODE-REVIEW-0.89.md     0.89.0 全项目检查报告（已修复项、验证与后续建议）
  FEATURE-GAP-2026-12.md  与主流启动器的功能对照、缺口与后续优先级
  ROADMAP.md              与成熟启动器的功能对标与后续优先级
  WPF-CORE-CONTRACT.md    WPF 迁移期的接口契约（已归档，仅作历史参考）
LICENSE                   GPL-3.0 许可证全文
THIRD-PARTY-NOTICES.md    第三方服务、参考项目、EULA/账户授权与商标声明
legacy/electron/         已停用的 Electron 版本（仅存档，不参与构建）
dist-wpf/                发布产物（框架依赖单文件，被 .gitignore 忽略）
build/icon.png           图标设计源文件
1/                       本地参考实现（Axolotl / BlockHelm / LCML，不参与构建，已 gitignore）
```

## 构建与运行

需要 **.NET 10 SDK**（开发）与 **.NET 10 Desktop Runtime**（运行）。

```powershell
# 构建
dotnet build wpf\LivelyCraft.csproj -c Release
wpf\bin\Release\net10.0-windows\LivelyCraftLauncher.exe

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
- 顶部导航：主页 / 实例 / 下载 / 账户 / 设置；主页提供 单人存档 / 服务器列表 / 联机 / 多开 / 开服 入口（可在 设置 → 外观 → 主页入口 隐藏），右下角「启动游戏」卡片可直接选择要启动的实例 / 版本，
  点击「最近实例」会直接启动对应游戏。
- 单人存档：**扫描所有版本 / 实例的存档**（含游戏根目录），显示所属实例，支持进入 / 隐藏 / 取消隐藏 /
  **备份 zip / 导入 zip / 删除 / 打开目录 / 大小统计**。
- 局域网世界扫描（SLP 广播）并一键加入；联机地址直连。
- 公网隧道接入层：选择 FRP / VoxLink / 陶瓦 可执行文件与参数模板，由启动器启动并转发日志（FRP / VoxLink 自备）。
- 陶瓦（Terracotta）模块一键下载：联机页「下载陶瓦模块」自动从 GitHub 下载 / 解压 Windows 版并填好程序路径（支持镜像回退与手动下载提示），已安装时显示「重新下载」。
- 第三方账户全局拖拽登录：任意页面拖入 authlib-injector 的 JSON / 文本 / 链接即可拉起第三方登录并预填认证服务器。
- 拖拽整合包支持 CurseForge `.zip`（需在「设置 → 社区」填 API Key），与 `.mrpack` 一起按内容自动识别。
- 开服：下载服务端、写 EULA / 端口 / 白名单 / OP、启动并展示控制台，支持指令、异常自动重启、世界定时备份。
- 多开：勾选多个账户并发启动。

### 账户与资源
- 离线账户、微软正版登录（设备码流程：Xbox Live → XSTS → Minecraft Services）、第三方 Yggdrasil（LittleSkin 等）。
- **离线账户重命名**（自动重建离线 UUID）、删除账户；账户页合并皮肤库：扫描 `skins/*.png`、2D 预览、设为启动器头像（本地皮肤不影响游戏内皮肤）。
- Modrinth：模组 / 整合包 / 资源包 / 光影 / 数据包搜索与安装，前置依赖检测与一键补齐，
  **模组更新检查**（按本地 jar SHA1 查询最新版本并替换）。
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
- 0.92.0：整合包安装记录来源并支持「检查更新 / 一键更新」（更新前自动备份）；版本设置 → Mod 管理新增搜索与批量启用 / 禁用 / 删除；设置 → 账户补充 Azure 应用注册要求与登录错误提示，并实时显示客户端 ID 状态。 **Paper / Purpur 插件服核心**（自动取最新构建、校验、按核心切换）；版本设置新增 **CFPA 模组汉化包一键安装**（MD5 校验 + 自动启用 + API 限流回退）；设置页新增 **Java 下载（8/17/21/25）与 Java 目录**、关于页 **游玩统计**（本周时长跨周自动清零）；备份页新增 **退出游戏自动备份**（保留 1/3/5/10 份）；JVM 预设新增 **Aikar 性能参数**。
- 0.90.0：账户头像改为显示皮肤头颅（远程皮肤后台缓存）；联机页新增「下载陶瓦模块」并自动配置；第三方账户支持全局拖拽登录；拖拽整合包支持 CurseForge zip；版本列表与开服运行选项布局优化。
- 0.89.0（全项目检查与修复）：NBT `IntArray` / `LongArray` 写入补回长度前缀（此前改存档游戏规则会写坏 level.dat）；`servers.dat`、账户令牌、原版版本 JSON 改为「先备份 / 原子写」；自更新与 authlib-injector 增加校验（清单必须带 sha256、jar 校验 ZIP 头与大小）；Java 检测、头像解码、整合包哈希移出 UI 线程，版本列表启用分组虚拟化；恢复「设置 → 社区」入口，F5 刷新真正生效，崩溃报告在已有弹窗时不再丢失。详见 [CHANGELOG](CHANGELOG.md)。

## 尚在完善（详见 [功能对照与缺口分析](docs/FEATURE-GAP-2026-12.md) 与 [功能路线图](docs/ROADMAP.md)）

- **多语言界面**：UI 文案目前为中文；游戏内 `lang` 已跟随系统写入。
- **整合包更新**：还没有「检测已装整合包的新版本并一键更新」（安装 / 导出 / 克隆已可用）。
- **Mod 批量管理**：单个启用 / 禁用已可用，批量选择与批量启停未做。
- **给已有实例更换加载器**：目前加载器在新建版本时选择，暂不支持给已装版本追加 / 更换。
- **导入其它启动器实例**：仅支持扫描 `.minecraft`，PCL / HMCL / Prism 的实例目录尚未解析。
- **资源包 / 光影本地管理与更新**：内容页目前只管理 Mod。
- **皮肤 / 披风上传**：需要 Microsoft 授权范围；当前支持本地皮肤与头颅预览。
- **启动器自动更新**：需要正式发布地址与签名渠道。
- **房间码联机**：需要托管中转服务；当前为「第三方隧道程序 + 参数模板」接入层（陶瓦模块可一键下载，房间本身仍由陶瓦 / 公共节点中转）。
- **亚克力 / Mica 背景**：需要 DWM 原生 API。
- 游戏窗口标题：Minecraft 本体不提供自定义窗口标题参数，设置项已标注不生效。

## 界面

![主页](shots/wpf-home.png)

![自定义背景图](shots/wpf-home-bg.png)

![游戏 / 存档](shots/wpf-games.png)

![联机 / 房间](shots/wpf-join.png)

![版本设置](shots/wpf-instance-settings.png)

![游戏截图](shots/wpf-screenshots.png)

![实例](shots/wpf-instances.png)

![默认配置（配置目标）](shots/wpf-config.png)

![下载](shots/wpf-download.png)

![资源](shots/wpf-resources.png)

![资源详情与版本选择](shots/wpf-resource-detail.png)

![服务器](shots/wpf-servers.png)

![账户与皮肤库](shots/wpf-accounts.png)

![帮助页](shots/wpf-settings-help.png)

![统一主题对话框](shots/wpf-message-dialog.png)

![首次启动协议](shots/wpf-agreement.png)

![下载设置](shots/wpf-settings-download.png)

![设置](shots/wpf-settings.png)

![许可与免责声明](shots/wpf-settings-about.png)

![主题与强调色](shots/wpf-settings-appearance.png)

![CurseForge 与社区资源](shots/wpf-settings-community.png)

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
- 一键开服**不会代替你接受 EULA**：需在「游戏 → 开服」勾选同意后才会写入 `eula.txt`。
- 本启动器是独立第三方程序，**非 Minecraft 官方产品**，与 Mojang / Microsoft 无隶属或背书关系；
  请使用合法的 Minecraft: Java Edition 副本。

