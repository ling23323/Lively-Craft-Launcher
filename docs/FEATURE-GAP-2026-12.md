# 启动器功能对照与缺口分析（2026-12）

> 目标：对照主流 Windows Minecraft 启动器，判断本项目缺什么、哪些值得补、哪些不值得做。
> 参考对象：PCL2 / PCL CE、HMCL、Prism Launcher、MultiMC、ATLauncher、GDLauncher、Modrinth App、CurseForge App、BakaXL、XMCL。
> 结论基于 2026-12 的公开文档 / 官方仓库与发布说明；本项目状态以当前代码为准（1.0.0）。

## 一、总体判断

下载安装、加载器、账户、Mod 管理、资源包 / 光影 / 数据包、备份恢复、崩溃分析这些「基础设施」本项目与主流产品差距不大。
0.91.0–1.0.0 已补齐持续更新（整合包 / 模组 / 资源包 / 光影 / 数据包）、本地资产管理（自动备份、CFPA 汉化包、世界管理与数据包）
与大部分长尾体验（Java 管理、游玩统计、日志分享、光影前置等）。
当前真实缺口集中在：**多语言界面、微软皮肤上传 / 披风、跨启动器整实例迁移、启动器正式更新渠道、房间码托管服务、Mica 背景**（见第四节）。
开服链路已于 0.93 按用户要求移除，不再作为缺口。

## 二、功能对照（节选）

| 功能 | 本项目 1.0.0 | PCL2 / PCL CE | HMCL | Prism | 其它 | 缺口 |
| --- | --- | --- | --- | --- | --- | --- |
| 原版 / Fabric / Quilt / Forge / NeoForge / OptiFine 安装 | ✓ | 无 Quilt | ✓ | ✓ | ATL/GDL/XMCL ✓ | 无 |
| **给已有实例追加 / 更换加载器** | ✓ 版本设置 | 待确认 | ✓ | ✓ | ATL ✓ | 已补齐 |
| **服务端核心安装（Paper/Purpur）** | ✗（0.93 按用户要求移除开服功能） | ✗ | ✗ | ✗ | GDL/ATL/XMCL 仅原版或加载器服 | 已移除 |
| 一键开服 + 控制台 + 白名单/OP + 定时备份 + 自动重启 | ✗（0.93 移除） | ✗ | ✗ | ✗ | GDL/ATL ✓ | 已移除 |
| 整合包安装（mrpack / CF zip） | ✓ | ✓ | ✓ | ✓ | 全员 ✓ | 无 |
| **已装整合包更新检测 + 一键更新** | ✓（0.92 新增） | 待确认 | ✓ | ✓ | MR/CF/GDL/ATL ✓ | 已补齐 |
| Mod 搜索安装 + 依赖提示 + 更新检查 | ✓ | ✓ | ✓ | ✓ | 全员 ✓ | 无 |
| Mod 批量启停 / 搜索 / 拖拽安装 | ✓（0.92 新增批量与搜索；拖拽已有） | ✓ | ✓ | ✓ | 全员 ✓ | 已补齐 |
| **CFPA 汉化包一键安装** | ✓（0.91 新增） | ✗ | ✗ | ✗ | 全员 ✗ | 已领先 |
| 资源包 / 光影 / 数据包本地管理 + 更新 | ✓ 本地管理 + 启用/禁用；资源包 / 光影按 Modrinth 哈希检查更新并替换；数据包按存档管理、版本池导入与 Modrinth 更新（1.0.0） | ✓ | ✓ | ✓ | 部分 | 已补齐 |
| 账户：离线 / 微软 / 第三方 Yggdrasil | ✓ | ✓ | ✓ | ✓ | 全员 ✓ | 无 |
| **微软皮肤上传 / 披风** | ✗ | ✓ | ◐ | ◐ | Baka ◐ | ⚠ 需 MS 授权 |
| **自动备份（存档 / 整实例）+ 恢复** | ✓ 自动 / 手动备份 + 恢复管理弹层（1.0.0，恢复前自动安全备份） | ✗ | ◐ 手动 | ✗ | ATL ◐ | 行业空白，已领先 |
| 世界管理 / 截图 | ✓ 世界管理（搜索 / 重命名 / 复制 / 导出 / 备份）+ 版本设置截图 / 投影分区；游戏页只保留 单人存档 / 服务器列表 / 联机 | ◐ | ✓ | ✓ | MR/XMCL ✓ | 已补齐（游戏页精简） |
| 联机：局域网扫描 / 服务器列表 / 公网隧道 | ✓ 含陶瓦模块下载、合法房间码生成 / 开房改码 / 关房 / 邀请、粘贴房间码加入 | ✓ | ✓ | ✗ | Baka/XMCL ◐ | 无（无自建大厅） |
| 崩溃分析 + 日志查看 | ✓ | ✓ | ✓ | ✓ | 部分 | 无 |
| **在线日志分享 / 上传** | ✓ 手动确认后可选上传 mclo.gs（脱敏报告，默认只生成本地 txt，1.0.0） | ✓ 匿名上报 | ◐ | ✓ Pastebin | MR ✓ | 已补齐（可选） |
| **Java 自动下载 + 管理** | ✓（0.91 新增下载入口） | ✓ | ✓ 多发行版 | ✓ | 部分 | 无 |
| **JVM 预设（Aikar / G1 / ZGC）** | ✓（0.91 新增 Aikar） | ✓ GC 三选 | ◐ 手填 | ◐ 手填 | 部分 | 无（Aikar 行业少见） |
| **游玩统计（时长 / 次数）** | ✓（0.91 新增 + 周清零修复） | ◐ PCL CE 启动次数 | ✗ | ✓ | MR ✓ | 无 |
| 主题 / 强调色 / 背景 / 布局隐藏 | ✓ | ✓ | ✓ | ✓ | 全员 ✓ | 无 |
| **多语言界面（i18n）** | ✗ 仅中文 | ✗ / CE 有 | ✓ | ✓ | 多数 ✓ | ⚠ 大工程 |
| 启动器自更新 / 便携模式 / 代理 / 下载源 | ◐ 便携 / 代理 / 下载源可用；设置 → 关于 可配置更新清单并手动「检查更新」，无正式发布渠道 | ✓ | ✓ | ✓ | 全员 ✓ | ◐ 需正式渠道 |
| 导入其它启动器实例 | ✓ 选择 `.minecraft` / `versions` 按版本导入（PCL2 / HMCL 等）；Prism / MultiMC 实例共享 `.minecraft`；Modrinth App profile / `profiles` 目录共享 profile（本地已有版本文件时直接就绪，否则首次使用需修复补全；不复制文件） | ◐ | ✓ | ✓ | MR/GDL ✓ | ◐ 多实例合并 / 导入后自动安装未做 |
| 插件 / 扩展系统 | ✗ | ✗ | ✗ | ✗ | Baka 待确认 | 不建议做 |

图例：✓ 支持；◐ 部分支持；✗ 不支持。

## 三、已补齐（0.91.0 – 1.0.0）

| 缺口 | 实现 | 数据来源 |
| --- | --- | --- |
| 模组汉化 | 一键下载 CFPA 汉化包、按版本/加载器选包、MD5 校验、写 `options.txt` 自动启用；API 限流走直链回退 | CFPA GitHub Release |
| Java 管理 | 设置页一键下载 Temurin 8/17/21/25、打开 Java 目录 | Eclipse Adoptium |
| 自动备份 | 退出游戏后自动打包版本目录，保留 N 份，只清自动备份 | 本地 |
| 游玩统计 | 关于页展示总时长 / 本周 / 启动次数；修复跨周不清零 | 本地 `Store.Stats` |
| JVM 预设 | 新增 Aikar 性能优化参数（与 G1 / ZGC 并列） | Aikar 公开参数 |
| 整合包更新 | 记录安装来源，检查新版本并一键更新（自动备份） | Modrinth 开放 API / CurseForge API |
| 版本右键菜单 / 克隆版本 | 右键启动 / 版本设置 / 收藏 / 设为当前 / 打开版本目录 / 复制版本目录 / 打开 Mod 目录 / 检查并修复 / 备份 / 备份与恢复 / 克隆 / 导出整合包 / 导出启动脚本 / 删除；克隆仅限版本隔离实例 | 参考 PCL2 / HMCL / Prism |
| 模组更新检查 | SHA1 匹配 Modrinth，列出可更新模组并支持单个 / 全部更新 | Modrinth version_files API |
| Mod 批量管理 | 搜索、全选、批量启用 / 禁用 / 删除 | 本地文件操作 |
| 版本备份与恢复管理 | 版本右键 / 版本设置入口；列表区分手动 / 自动 / 恢复前安全备份；立即备份、恢复、删除、打开位置；恢复前自动安全备份 | 本地 `backups/*.zip` |
| 资源包 / 光影更新 | 按本地 `.zip` SHA1 查询 Modrinth 最新版本；单个 / 全部更新；资源包同步 options.txt 启用项，光影不写 options；光影本地管理 / 导入 / 删除 | Modrinth `/version_files/update` |
| 世界管理增强 | 存档搜索（名称 / 版本 / 路径）、右键重命名（同步收藏 / 隐藏路径）、复制一份、导出 zip（level.dat 在根，可再导入）；保留进入 / 备份 / 导入 / 隐藏 / 删除 | 本地 `saves` 目录 |
| 光影前置引导 | 检测 Iris / Sodium / Fabric API / OptiFine；Fabric / Quilt 一键安装缺失前置（release 优先、Quilt 回退 Fabric）；其它加载器手动引导 | Modrinth 项目 `iris` / `sodium` / `fabric-api` |
| 世界数据包管理 | 存档右键「数据包…」：管理世界 `datapacks`（导入本地 zip / 打开位置 / 删除 / 检查更新 / 单个或全部更新）；版本数据包池导入世界；不写 options.txt | 本地存档目录 + Modrinth `/version_files/update`（loaders=["datapack"]） |
| 在线日志分享（可选） | 本地生成脱敏报告；手动确认后上传到第三方公开粘贴站 mclo.gs，返回公开链接（复制 / 打开）；启动器不运营上传服务、不自动上传 | mclo.gs API |
| 陶瓦房间码控制 | 合法 `U/XXXX-XXXX-XXXX-XXXX` 生成；`/state/scanning` 开房 / 改码、`/state/ide` 关房并清空、`/state/guesting` 加入；复制邀请含版本与加入说明 | Terracotta HTTP API（官方文档 / 本机回环） |
| 第三方账户皮肤 / 披风 | 以认证服务器 textures 为准；缓存显示为「第三方账户（已缓存）」；隐藏本地 PNG 覆盖；「重新获取」强制刷新并缓存 | authlib session server + 本机缓存 |
| Modrinth App 配置导入 | 读取 profile.json（新版 / 旧版 metadata；loader_version 字符串 / 对象；BOM 容错）；支持单 profile / profiles / 数据根；共享 profile 目录、不切换游戏目录；当前游戏目录已有版本文件时直接就绪，否则首次使用修复补全；同路径 / 同名去重；共享 profile 受删除保护 | ExternalInstanceImportService + 导入版本流程 |
| 加载器版本文件定位与修复 | Fabric / Quilt / Forge / NeoForge / OptiFine 按加载器目录定位版本 JSON；启动前检查与修复校验一致；不再要求基础版本 JSON；修复目录按当前游戏目录回退（Modrinth profile 的 Fabric / Quilt 也通过） | LauncherService.FindInstanceVersionJson + VerifyInstanceFiles |
| Prism / MultiMC 实例导入 | 识别 instance.cfg / mmc-pack.json 与实例名；共享实例 .minecraft（不复制、mods / 配置 / 存档沿用）；普通 .minecraft / versions 仍隔离导入；同路径 / 同名去重 | ExternalInstanceImportService + 导入版本流程 |
| 版本删除（可选删文件） | 删除确认勾选「删除游戏文件」后递归删除该版本目录；安全预检拒绝运行中 / 游戏根 / 共享目录 / 系统目录 / 链接；批量全可删才启用，失败保留记录 | InstanceDeletionService + MessageDialog.ConfirmWithOption |
| 下载任务 / 修复 | 「返回上级」按来源页面回退；修复版本生成「修复」任务并显示进度 / 失败原因 / 重试；主窗口无底部状态栏，运行卡片在右下角 | DownloadTaskRegistry + Shell 来源记录 |
| 外观 / 导航 / 弹层体验 | 默认外观=默认预设（玻璃）；隐藏入口立即生效；运行卡片右下角；弹层打开时滚轮始终滚列表（鼠标在弹层外也生效）；版本卡片选框只跟随 hover；账户单击切换 | 本机设置与 WPF 弹层 |
| 界面文案与清理 | 帮助页 7 张说明卡 + 搜索 / 常用问题 + 当前账户与联机方式；设置与命令面板文案刷新，命令面板补全「设置 · 下载」「版本设置」「日志分析 / 清理」「日志分享」；版本右键新增「复制版本目录」；清理未使用服务方法 / 模型属性 / XAML 样式（`AccountSkins` 旧本地导入 API、`WheelScrollIsolation` 未用方法、`WorldDatapackService.IsInsideDatapacks / KindText`、`PageTransitions.PlayExit`、`Store.SaveWithError`、`MojangClient.Component`、`LogShareService.SiteUrl`、`DownloadTaskRegistry.Tasks`、`InstanceDeletionService.CanDelete`、`Instance.LastCrash`、`RowActionPrimary` / `TaskMetaDot` / `MonospaceTextBox`） | 当前代码 + 自检 |

验证：构建 0 警告 0 错误；自检 357 项断言通过；页面冒烟 28/28；版本删除可选删文件（含 Modrinth 共享 profile 保护）、下载任务返回上级、修复任务、弹层滚轮隔离、默认外观迁移与账户单击切换均经 UIA 实测；Prism / MultiMC 与 Modrinth App profile 导入（含本地版本文件就绪检测）经真实 UIA 实测；CFPA 资源包与 Fabulously Optimized 5.4.1 更新检测为真实 API 实测；资源包 (`LowOnFire`) / 光影 (`BSL`) / 数据包 (`Geophilic 3.6 → 3.7`) 更新、备份恢复、世界重命名 / 复制、Fabric 1.21.4 一键安装 Iris 1.8.8 + Sodium 0.6.13 + Fabric API 0.119.4、日志报告中转 mclo.gs、陶瓦房间码（本地 mock 状态机）、第三方皮肤重新获取（LittleSkin 公开 profile）均为真实文件 / UI 实测。

## 四、下一轮优先级（建议）

| 优先级 | 缺口 | 说明 | 成本 |
| --- | --- | --- | --- |
| P2 | 多语言界面 | 先把 `LocaleService` 扩展成可切换 UI 语言，再逐页抽文案 | 高 |
| P2 | 微软皮肤上传 / 披风 | 需要 Microsoft 授权范围与 Mojang 皮肤 API | 中 |
| P2 | 跨启动器整实例迁移 | 已支持 PCL2 / HMCL 版本目录、Prism / MultiMC 单实例共享、Modrinth App profile / profiles 共享导入（首次使用需修复）；多个实例合并整理（mods / 配置）与导入后自动安装版本文件尚未实现 | 中 |
| P2 | 启动器正式更新渠道 | 设置 → 关于 已有可配置更新清单（version / url / sha256 / notes）与手动「检查更新」；需要正式发布地址、签名与自动检查策略 | 中 |
| P3 | 房间码托管服务 | 当前由陶瓦模块 / 公共节点中转；自建托管需要长期带宽与运维 | 高 |
| P3 | 亚克力 / Mica 背景 | 需要 DWM 原生 API 与兼容性验证 | 低 |

## 五、不建议做

- **自研公网联机 / 中继服务器**：陶瓦（EasyTier）已开源并被主流启动器采用，自建中继是长期带宽与 NAT 运维成本。
- **完整服务端运维面板（插件市场 / 权限组 / 多实例编排）**：MCSManager 等面板已占位，且本项目已移除开服功能，不再考虑。
- **Discord Rich Presence**：国内渗透低、需要引入额外 SDK 与隐私披露。
- **语义级 Mod 冲突自动检测 / 自动修复**：误报率高、规则维护成本无底洞；维持「重复文件 / 缺失前置 / 加载器不匹配 / 已知不兼容」的规则库即可。

## 六、备注

- PCL2 主线不提供「已有实例换加载器 / 整合包更新」的官方说明，表中相关项标注为「待确认」，未做推断。
- CurseForge 相关能力受官方 API 条款约束（需要用户自己的 API Key），本项目的做法是：未配置 Key 时给出明确引导，不影响 Modrinth 链路。
