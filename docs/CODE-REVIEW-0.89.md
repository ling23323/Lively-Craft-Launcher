# 0.89.0 全项目检查报告

> 范围：`wpf/`（147 个 `.cs` / `.xaml`，约 43,000 行）以及 `scripts/`、`docs/`、`README.md`。
> 方法：Release 构建基线检查 → 分层静态审查（Services / ViewModels+Views / XAML+构建脚本）→ 逐条核实 → 修复 → 重新构建 → 32 页冒烟 + 截图回归。

## 一、结论摘要

- 构建：`dotnet build wpf/LivelyCraft.csproj -c Release` → **0 警告 0 错误**。
- 冒烟：`scripts/verify-pages.ps1` → **32/32 页面窗口正常、stderr 无输出**。
- 本轮修复 **1 个数据损坏级缺陷（P0）**、**11 个重要缺陷（P1）**、**一批交互与工程问题**，其余结构性问题记录在第四节供后续排期。

## 二、已修复：严重 / 重要

| # | 问题 | 位置 | 影响 | 处理 |
| --- | --- | --- | --- | --- |
| 1 | NBT `IntArray` / `LongArray` 写入缺少数组长度前缀 | `Services/NbtFile.cs` | 「存档属性」改游戏规则即把 level.dat 写错位（含 `Player.UUID` 等 IntArray），存档可能无法加载，且不可逆 | 补回 `length` 前缀；读取端增加长度上限与截断检查 |
| 2 | 设置页缺少「社区」导航项 | `ViewModels/ShellViewModel.cs` | CurseForge API Key 分区永远打不开，CurseForge 实际无法配置；README 指向不存在的路径 | 补齐 `community` 子项，冒烟用例 `settings/community` 真实可达 |
| 3 | F5 刷新被「重复导航」守卫拦截 | `ViewModels/ShellViewModel.cs` | 文档化的刷新快捷键完全无效 | 抽出 `RefreshCachedView`，F5 与切页复用共用 |
| 4 | Java 检测在 UI 线程执行（属性 getter + 页面构造） | `Services/JavaService.cs`、`HomeViewModel`、`InstancesViewModel`、`SettingsViewModel` | 首帧 / 打开页面可能被 `java -version` 卡住数秒 | 增加缓存快照 + `DetectAsync`，UI 只读缓存，后台完成后通知刷新 |
| 5 | 主页头像每次求值重新解码（正版账户为远程 URL） | `ViewModels/HomeViewModel.cs` | 每次刷新触发一轮图片解码 / 网络加载 | 按「路径 + 最后写入时间」缓存 + `DecodePixelWidth=96` + `Freeze` |
| 6 | 主页卡片 Alt 拖拽处理器每次 `Loaded` 重复挂载 | `Views/HomeView.xaml.cs` | 每切回主页累积 4×N 个闭包，事件分发越来越慢 | 构造时挂一次，`Loaded` 只做布局还原 |
| 7 | 已有模态卡片时崩溃报告被静默丢弃 | `Views/CrashView.xaml.cs` | 登录 / 添加账户等弹窗期间崩溃，用户永远看不到报告 | 回退独立窗口，仍失败则 Toast + 日志兜底 |
| 8 | 服务器 ping 按远端声明的 VarInt 长度直接分配 | `Services/ServerPingService.cs` | 恶意 / 异常服务端一个包可让启动器申请 ~2 GB | 包长度硬上限 2 MB |
| 9 | `servers.dat` 直接覆盖写 | `Services/ServerDatIO.cs` | 写一半失败会留下半截文件，服务器列表全丢 | 临时文件 + `File.Move(overwrite)` |
| 10 | 账户令牌读取失败后仍会整体覆盖 `auth.json` | `Services/AccountTokens.cs` | 一次读取异常就可能在保存时丢掉其它账户的 refresh token | 失败先复制 `.corrupt-<时间>.bak` 再清缓存 |
| 11 | 自我更新允许无 `sha256` 的清单 | `Services/UpdateService.cs` | 链路上任何人都能替换启动器 exe 并持久化执行 | 清单必须含 `sha256`，空文件 / 校验失败即拒绝安装 |
| 12 | authlib-injector 无任何完整性校验即作为 `-javaagent` 加载 | `Services/AuthlibInjector.cs` | 镜像投毒 / 明文重定向即可执行任意 Java 代码 | 仅接受 https 地址 + ZIP 头校验 + 100 KB–32 MB 长度校验 |

## 三、已修复：交互、性能与工程

- **CurseForge 整合包虚假成功**：内容文件全部下载失败时仍提示「安装完成」；现改为统计成功 / 失败，全失败直接返回失败，部分失败在进度文案中说明（`Services/CurseForgeClient.cs`）。
- **停止服务端阻塞 UI 5 秒**：新增 `ServerService.StopAsync()`，`GamesView` 改为 `await`，按钮期间禁用（`Services/ServerService.cs`、`Views/GamesView.xaml.cs`）。
- **整合包导出在 UI 线程算哈希**：SHA1/SHA512 循环移入 `Task.Run` 并响应取消（`Services/ModpackExporter.cs`）。
- **模组更新整包读进 `byte[]`**：改为 `Downloader` 流式下载 + SHA1 校验（`Services/ModrinthClient.cs`）。
- **隧道进程参数拼接与句柄泄漏**：改用 `ArgumentList` 逐项传参，失败 / 替换 / 停止时 `Dispose`（`Services/TunnelService.cs`）。
- **natives 解压失败被完全吞掉**：两处静默 `catch` 补日志，缺 DLL 时日志可定位（`Services/GameInstaller.cs`）。
- **原版安装覆盖官方 `<版本>.json`**：仅在缺失时补写，并改为临时文件 + 原子改名（`Services/GameInstaller.cs`）。
- **下载器 `.part` 策略与注释不一致**：网络类失败保留（真正支持断点续传），校验失败 / 4xx 删除；`.part` 已不小于期望大小时先清理（`Services/Downloader.cs`）。
- **`FetchBytesAsync` 无响应体上限**：加 32 MB 硬上限并直接失败（不重试）。
- **服务端控制台日志无上限**：超过 20 万字符保留后 80%，避免长时间开服后逐行重排卡顿（`Views/GamesView.xaml.cs`）。
- **自定义下载关闭卡片后仍继续写盘**：`Unloaded` 时取消（`Views/CustomDownloadView.xaml.cs`）。
- **进度回调使用阻塞式 `Dispatcher.Invoke`**：改为 `BeginInvoke`（`Views/ResourceDetailView.xaml.cs`）。
- **服务器列表版本下拉在初始化阶段写盘**：值未变化时不再保存、不再弹出「已设置…」（`ViewModels/ServersViewModel.cs`）。
- **主页每次进入扫描两遍磁盘**：`Refresh()` 增加 300 ms 去抖。
- **强调色「浅粉」被保存成「粉色」**：改为按 `AccentOptions` 反查 label → key（`Services/AppServices.cs`）。
- **版本列表启用分组后虚拟化失效**：补 `IsVirtualizingWhenGrouping` + `Recycling`（`Views/InstancesView.xaml`）。
- **主按钮阴影固定粉色**：改为中性 `#33000000`（`Themes/Styles.xaml`）。
- **Debug 构建无 PDB**：`DebugType` 仅在 Release 关闭（`wpf/LivelyCraft.csproj`）。
- **全局 UI 异常一律 `Handled=true`**：不可恢复异常（OOM / SO / AV）不再吞掉（`App.xaml.cs`）。
- **死代码**：删除 `App.EnsureAgreementAccepted`（与 `ShowAgreementIfNeeded` 重复且无调用点）、主页重复的 `WarmRemoteSkinsAsync`（改为账户页真正调用一次）。
- **脚本**：冒烟 / 截图脚本只结束自己启动的 PID，stderr 按 UTF-8 读取；README 构建命令去掉本机 `D:\dotnet-sdk\dotnet.exe`；补齐 `shots/` 下 22 张 README 引用截图；删除根目录 0 字节 `Program.cs`。

## 四、仍未处理（建议下一轮）

1. ~~**设置页内存占用**~~：已于第二轮修复 —— `settings` 的所有子页共用同一个 `SettingsView` 实例，通过 `SettingsViewModel.SwitchSub` 切换分区（含离开「启动」页时的未保存询问与滚动归顶），缓存键收敛为 `settings` 一条。
2. **`GamesView` 体积**：约 2000 行 code-behind 内联了存档 zip 备份 / 导入、`ops.json` / `whitelist.json` 读写、陶瓦下载等业务逻辑，与 `Services/` 形成两套并行实现。建议拆到 `SaveArchiveService` / `ServerAdminService` / `TerracottaService`。
3. **日志查看器重复**：`LogView` 与 `LogWindow` 约 95% 重复（含各自的 `LogSource` 与 1 MB 截断逻辑），建议合并。
4. **设置迁移时机**：`SettingsViewModel` 构造函数 287 行负责旧配置归一化并多次写盘，导致「是否迁移」取决于用户是否打开过设置页。建议下沉到 `Store.Load()` 或启动时一次性迁移。
5. **长列表虚拟化**：模组列表（`InstanceSettingsView`）、下载任务、截图页仍是 `ScrollViewer > ItemsControl`，300+ 项时首帧开销大。
6. **更新通道安全**：清单地址目前仍允许 `http`（靠 `sha256` 兜底）。如要更强保证，建议强制 https + 内置公钥验签。
7. ~~**历史文档**~~：已清理 CHANGELOG 的重复 `0.17.0`、空 `0.19.0` 段落与混入的 Tab；`docs/VERIFICATION.md` 中 22 处本机 SDK 路径已统一为 `dotnet`。
8. ~~**静态事件订阅**~~：`MainWindow` 的 6 个 `Launcher` 事件与 `AppServices.SettingsChanged` 已改为具名处理器，并在 `Closed` 中逐个退订。

## 四之二、第二轮追加改动

- **设置页单实例**：`ShellViewModel` 用固定键 `settings` 缓存一个 `SettingsView`，切子页调用 `SettingsView.SwitchSub`（离开「启动」页先询问未保存改动、切换后滚动归顶、`OnPropertyChanged("")` 让全部分区绑定重新求值）。效果：逛完全部设置子页只保留 1 份可视树，而非原先最多 9 份。
- **自检工程**：新增 `tests/LivelyCraft.Checks`（无第三方包，引用构建产物）与 `scripts/run-checks.ps1`，覆盖 NBT 往返（含 `IntArray`/`LongArray` 回归点）、路径穿越防护、镜像地址映射、`servers.dat` 往返、强调色/代理映射、离线 UUID，共 **50 项断言**。
- **静态事件退订**：`MainWindow` 对 `Launcher` / `SettingsChanged` 的订阅改为具名方法并在关闭时解除，避免静态事件长期钉住窗口。
- **文档**：README 补充 `tests/` 目录与自检命令；`.gitignore` 忽略 `tests/bin`、`tests/obj`；CHANGELOG / VERIFICATION 同步。

## 五、验证记录

- 构建：`dotnet build wpf/LivelyCraft.csproj -c Release` → 0 警告 0 错误（修复前基线同样为 0，本轮未引入新警告）。
- 页面冒烟：`scripts/verify-pages.ps1` → `pages: 32, failed: 0`（每页检查主窗口存在 + stderr 为空）。
- 截图回归：主页、版本页、设置 → 社区 实际渲染正常（社区分区首次可达）；第二轮追加检查「设置 → 外观 / 关于 / 数据」，确认复用同一 SettingsView 切换分区后标题、分区内容与路径类计算属性都会刷新。
- 关闭流程：以 LCL_START_PAGE=home 启动后发送窗口关闭消息，进程正常退出且 stderr 为空（验证静态事件退订路径不抛异常）。
- 说明：本次未运行真实游戏启动链路（需要下载客户端与 Java），该链路沿用 `docs/VERIFICATION.md` 既有记录。
