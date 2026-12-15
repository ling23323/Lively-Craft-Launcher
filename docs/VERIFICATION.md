# 功能验证记录

## 1.0.0 交互打磨：默认外观、账户 / 下载任务与联机（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 / 自检 / 冒烟 | 0 警告 0 错误；303/303 断言通过；28/28 页面通过 |
| 删除底部状态栏 | UIA 文本确认主页 / 应用内已无「Java 27 · 共检测到…」「当前版本 · 账户」「v1.0.0」底栏；首页 / 版本页 / 联机页截图确认内容区占满窗口、无 30px 空白；Toast / 运行卡片仍贴底 12px；命令面板 / 模态 / 拖拽层等 RowSpan 调整后截图正常 |
| 默认外观 / 迁移 | 新数据启动后保存 `uiStyle=glass`、`appearancePreset=fresh`，外观页显示「当前外观：默认」「当前风格：玻璃」；把测试数据改为旧配置 `fresh + flat` 后启动，`launcher.json` 自动迁移为 `uiStyle=glass`；自检覆盖默认值、内置预设强制玻璃、自定义保留 flat、简约使内置预设变 none、迁移幂等 |
| 账户页 | UIA：无「导入本地皮肤」按钮；单击「Steve」行后 `activeAccountId` 由 `third001` 立即变为 `off001`，Hero 显示 Steve / 离线账户、提示「已把「Steve」设为当前账户」；离线账户「皮肤与披风」弹层仍显示「更换皮肤 / 更换披风」；第三方账户此前已验证隐藏本地覆盖；行内按钮不触发切换由代码/事件处理保证 |
| 版本卡片 hover 选框 | 屏幕截图核对：初始无悬停时第一张「当前版本」卡片无粉色描边（仅保留「当前版本」徽标）；鼠标移到第二张卡片后只有第二张显示粉色强调描边与抬升，第三张无框；移出后无框 |
| 弹层打开时滚轮 | 主页 10 个版本下拉：展开后鼠标移到页面空白处，滚轮 5 格 → 下拉列表从「测试版本 01…」滚到「03…10」可见、主页 `VerticalScrollPercent` 保持 0；再滚 15 格到底仍为 0；收起下拉后页面滚轮正常滚到 100%；菜单 / 提示不接管；自检覆盖 `ShouldConsumeOpenPopupWheel` / `ClassifyListOverlayPopup` |
| 陶瓦生成房间码（延迟 mock） | `LCL_TERRACOTTA_PORT=18890` 本地 mock：`/state/scanning` 返回 `host-starting`（room=官方示例 `U/YNZE-U61D-2206-HXRG`，与生成码 `U/JH2M-HMWV-EU3L-P138` 不同），3 次 `/state` 轮询后转 `host-ok`。时间线：点击后至约 1.8s `RoomCode` 保持占位且状态含「正在启动陶瓦 / 等待开房」；约 2.1s 起显示 `U/YNZE-U61D-2206-HXRG`（以陶瓦返回为准）。复制邀请剪贴板含该房间码、`26.4 · Fabric · 1 个模组` 与加入说明（365 字符）；关闭房间 → `/state/ide`、显示 `——————`、状态「已关闭陶瓦房间，房间码已清空」。真实 `%TEMP%\terracotta` 未触碰 |
| 下载任务返回上级 | UIA：从主页侧栏「下载任务」→ 点「← 返回上级」回主页（面包屑「主页」/问候语）；从下载页 → 下载任务 → 返回上级回下载页（原版 / 模组 / 整合包等）；从版本页 → 下载任务 → 返回上级回「全部版本」；页头与空态按钮均为「返回上级」 |
| 修复任务 | 测试数据含 `修复测试`（版本号 `bad/version`、状态 error）：版本页点「修复」约 5s 后进入下载任务页，列表出现 `修复「修复测试」 · bad/version`、kind 徽标「修复」、状态「失败」、详情「修复没有完成：版本的游戏版本号不合法。」、可「重试 / 打开日志」；返回上级回到版本页；成功路径与跨页并发由既有安装/校验逻辑与任务收尾代码覆盖，未做真实联网修复 |
| 截图与文档 | 26 张截图全部按无状态栏 / 新默认外观重新生成（含登录、账户选择、添加服务器、协议、日志、资源详情、备份、数据包、光影、日志分享等）；README / CHANGELOG / FEATURE-GAP / ARCHITECTURE / VERIFICATION 同步 |
| 已知限制 | 陶瓦「点击生成自动启动真实进程」未实际拉起真实陶瓦（本机真实陶瓦在运行，QA 用 mock + 安全阀跳过自动启动）；`host-starting` 期间复制邀请会等待最多 12s，超时提示后后台开房继续；非陶瓦模式下联机页仍会把已安装陶瓦路径填入程序框，自动启动会识别并提示改用 FRP/VoxLink；修复任务无取消入口（安装器未接入取消令牌），并发跨页修复会因安装互斥快速失败并留一行失败任务；旧配置「内置预设 + 自定义改过主题/强调色 + flat」会先迁成 glass 再被设置页归为自定义；空态「去下载」已改为「返回上级」 |
## 1.0.0 交互细节修复与联机 / 账户体验（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 / 自检 / 冒烟 | 0 警告 0 错误；289/289 断言通过；28/28 页面通过（多开 / 游戏截图两页已移除） |
| 删除多开 / 游戏截图 | 侧栏「游戏」子菜单只剩 单人存档 / 服务器列表 / 联机（截图确认）；GamesView 对应 XAML / 代码 / 字段 / 样式删除；旧路由 `games/multi`、`games/screenshots` 回退存档；版本设置「截图」分区与 InstanceSettings 截图扫描保留 |
| 强调色快速选色 | 外观截图与 UIA 文本确认「快速选色」与 6 个色块消失，仅保留强调色下拉；`AccentSwatch_Click` / `SetAccentByKey` 无残留引用 |
| 运行卡片右下角 | `GlobalProgressCard` 改为 `Right`、右边距 16，Toast 改为 `Left`；XAML / 代码注释与点击、`RunningGames_Click`、进度节点名核对通过。**未启动真实游戏**，运行中卡片与进度条的动态位置仅做静态与现有页面截图核对 |
| 隐藏入口即时生效 | UIA 实测：展开「侧栏 / 游戏页入口」，关闭「隐藏下载入口」→ 侧栏「下载」立即消失（无需重启）、设置落盘 `hideNavDownload=true`，恢复后立即回来；`showHomeSaves=false` 启动时子菜单只剩 服务器列表 / 联机 且当前页回退服务器列表；`RefreshNav` 与 `ShowHome*` 共享同一过滤 / 通知路径 |
| 陶瓦房间码（本地 mock） | 用 `LCL_TERRACOTTA_PORT` 指向本地 HTTP mock，未触碰真实 `%TEMP%\terracotta`：首次「生成房间码」→ `GET /state/scanning?room=U/FZNL-0MJP-YTA2-XQYH&player=ling23323`，界面显示该合法码；再次生成 → 先 `/state/ide` 再 `/state/scanning?room=U/FDPN-3FE3-DRK1-PJXP`，界面同步新码；「复制邀请」剪贴板含合法房间码、`1.21.4 · Fabric · 1 个模组` 与 PCL2 / HMCL / Lively Craft 加入步骤；「关闭房间」→ `/state/ide`，房间码消失回占位、状态「已关闭陶瓦房间，房间码已清空」 |
| 陶瓦房间码逻辑 | 单测：官方示例 `U/YNZE-U61D-2206-HXRG` 合法且校验和 0；随机生成 300 个全部合法、格式 21 字符、无重复；拒绝非法前缀 / I/O 字符 / 错误校验位 / 错误长度；宽松规范化；邀请文案含房间码 / 版本 / PCL2 / HMCL / Lively Craft / 就绪状态 / 局域网备用地址；QA 端口覆盖与非法值；非法房间码不发请求 |
| 第三方皮肤 / 披风 | 测试数据（LittleSkin 公开 profile + 真实缓存文件）：账户页显示「皮肤：第三方账户（已缓存）」「披风：第三方账户（已缓存）」「第三方披风缓存：…」；头像为第三方皮肤头颅；「导入本地皮肤」按钮隐藏；弹层隐藏「更换皮肤 / 更换披风」，显示「重新获取第三方皮肤与披风」；点击后真实请求 LittleSkin 公共会话接口并重写缓存（日志记录成功，皮肤 / 披风缓存哈希与返回 URL 一致）；离线账户仍保留本地按钮（单测 `CanImportLocalSkin`） |
| 第三方皮肤逻辑 | 单测：第三方缓存路径 → ThirdPartyCached；未缓存远程 URL → ThirdPartyPending；旧本地覆盖 → ThirdPartyLocal 且文案不含「本地」；披风地址文案不含「本地文件」；头像同源远程 URL / 旧远程头像跟随缓存；无关远程地址不同步；第三方禁止导入本地皮肤、离线 / 微软允许 |
| 弹层滚轮隔离 | UIA + 真实滚轮实测主页版本下拉：弹层打开后 12 次向下、再 12 次向下（到底）、8 次向上，主页 `VerticalScrollPercent` 始终 0；收起弹层后页面滚轮 4 次，主页正常滚到 100%；`ComputeTargetOffset` / `ShouldIsolate` / `NormalizeWheelLines` 单测覆盖；资源页版本筛选、账户切换、其它 ComboBox / Popup 由同一类处理器覆盖（主页为端到端实测） |
| 截图与文档 | 更新 `wpf-games.png`、`wpf-join.png`、`wpf-accounts.png`、`wpf-settings-appearance.png`；移除 `wpf-multi.png`、`wpf-screenshots.png`（26 张、README 引用 26）；README / CHANGELOG / FEATURE-GAP / VERIFICATION / ARCHITECTURE 同步 |
| 已知限制 | 运行卡片动态位置未用真实游戏验证；陶瓦关闭房间只 `/state/ide`，保留陶瓦进程（停止隧道才结束）；真实陶瓦锁文件未触碰，陶瓦联机只用本地 mock 验证，未连接公共节点 / 未实际启动游戏加入；第三方「重新获取」依赖认证服务器公开 profile（失败保留旧皮肤）；旧版本给第三方账户设置的本地 PNG 归为「旧皮肤」，需手动重新获取；弹层滚轮改为离散步进（约 144px/格）；`LCL_TERRACOTTA_PORT` 仅为 QA / 自检覆盖，正常使用不设置 |
## 1.0.0 可选在线日志分享（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 / 自检 / 冒烟 | 0 警告 0 错误；246/246 断言通过；30/30 页面通过 |
| 上传响应解析 | 单测：成功返回 mclo.gs HTTPS 链接；拒绝非 mclo.gs 域名；拒绝 http；保留服务端 error；非法 JSON 给出可读错误；超过 1 MB 内容不发起网络请求 |
| 日志分享生成 | 测试数据 `logs/latest.log`（合成日志）：UIA 点「生成分享报告」→ 写出 `logs/share-*.txt`；状态「已在本机生成报告：…（尚未上传；需要时可点上传）」；预览已脱敏 |
| 上传流程 | UIA 点「上传到 mclo.gs…」→ 确认框（按钮「上传 / 取消」，文案说明公开链接与隐私）→ 真实上传成功；状态「已上传到 mclo.gs：链接是公开的，请谨慎分享…」；显示链接框与「复制链接 / 打开链接」；上传中按钮禁用防重入 |
| 隐私与文案 | 隐私说明、报告页脚、按钮 ToolTip、README/FEATURE-GAP 同步为「默认只写本机；仅手动确认后可选上传第三方 mclo.gs；不自动上传、不运营上传服务」；重新生成报告会清空旧链接 |
| 截图与文档 | 新增 `wpf-log-share.png`（28 张）；README「尚在完善」清理过期项并列出真实待办；CHANGELOG、VERIFICATION、FEATURE-GAP、ARCHITECTURE 同步 |
| 已知限制 | 报告仍可能包含玩家名 / 服务器地址 / 模组列表；链接公开，删除需到 mclo.gs 网站处理；超过 1 MB 的日志需自行截取相关片段；仅 ToolsView 日志分享支持上传（崩溃弹窗 / 日志查看器未加上传按钮）；第三方服务在部分网络环境可能不可达，失败只提示原因，不影响本地报告下载 |
## 1.0.0 世界数据包管理（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 / 自检 / 冒烟 | 0 警告 0 错误；240/240 断言通过；30/30 页面通过 |
| 入口 | UIA 实测存档右键菜单出现「数据包…」；点击后打开「世界数据包」模态（世界名、存档路径、所属版本、说明、世界列表、版本数据包池） |
| 版本数据包池 | UIA 实测池中 `PoolTest.zip` 未在世界时列出；点「全部导入」→ 确认框 → 复制到世界 `datapacks`；池文件保留、池列表过滤已导入项；重复导入跳过由单测覆盖 |
| 数据包更新 | 真实 Modrinth 文件：`Geophilic v3.6.dp.zip` 检查更新列出 `→ 3.7` / 新文件名 `Geophilic v3.7.dp.zip`；全部更新后旧文件删除、新文件 1,114,215 字节落地，状态「已更新 1 个数据包。请重新进入世界。」；`options.txt` 未写入 |
| 更新加载器修复 | 首次实测未传 `loaders` 时，`/version_files/update` 返回了同项目更新的模组版本（下载 `.mod.jar` 内容）；为数据包查询补上 `loader: "datapack"` 后返回 `dp.zip` 并正确替换。资源包 / 光影查询保持不传 loaders（既有实测通过） |
| 安全与边界 | 单测覆盖：`SafeTargetPath`（`../` / 子目录 / 保留名 / `.` / `..` 拒绝）、`UniqueTargetName`、`ImportPoolItems`（顶层限制 / 同名跳过 / 不删池 / 文件夹递归）、`ImportLocalZips`（同内容跳过 / 同名不同内容加序号 / 非 zip 失败）、`DeleteDatapack`（仅顶层、拒绝目录外）、`ResolveUpdateTarget`（同名替换 / 异名新目标 / 冲突拒绝 / 越界拒绝 / 旧文件不在世界拒绝）、`SafeUpdateFileName` |
| 截图与文档 | 新增 `wpf-datapacks.png`（世界数据包弹层，27 张）；README、CHANGELOG、FEATURE-GAP、VERIFICATION、ARCHITECTURE 同步；下载页数据包文案改为「先下载到版本数据包池，再到存档右键导入世界」 |
| 已知限制 | 更新仅支持 Modrinth 上架且按 SHA1 可识别的 `.zip`，文件夹不参与；不修改数据包的启用 / 禁用列表，放入或更新后需重新进入世界，未生效时在游戏内数据包界面启用；无实例（游戏根目录存档）或版本目录缺失时禁用池与更新；本地导入 / 删除的原生文件对话框未做 UIA 自动化，核心逻辑由单测覆盖；同名 zip 与文件夹不按 base name 合并（可共存） |
## 1.0.0 世界管理与光影前置（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 / 自检 / 冒烟 | 0 警告 0 错误；213/213 断言通过；30/30 页面通过 |
| 存档搜索 | 测试实例 5 个存档（含 Forge 分组）；UIA 在搜索框输入「生存」→ 汇总「共 4 个存档 · 匹配 1 个」，仅显示「生存世界」；清空后恢复全部；空态 / 组合筛选规则由代码与单测覆盖 |
| 存档右键菜单 | UIA 实测右键存档弹出菜单（重命名…、复制一份、导出为 zip… 等）；条目绑定与 InstancesView 同一套 ContextMenu 方案 |
| 存档重命名 | UIA 实测「生存世界」→「新生存世界」：目录改名成功、刷新后显示新名称；名称校验 / 保留名 / 尾部点 / 目标已存在 / 仅大小写变化 / 收藏与隐藏路径同步（含去重）由单测覆盖 |
| 存档复制 | UIA 实测右键「复制一份」→ 生成「新生存世界 - 副本」，内容完整；副本命名 / 目标冲突 / 复制跳过计数由单测覆盖 |
| 存档导出 zip | 单测验证 `ExportSaveToZip`：zip 根目录含 `level.dat`、region 文件完整、拒绝导出到存档目录内部；`SaveFileDialog` 交互未完成 UIA 自动点选（原生文件对话框自动化不稳定），从菜单触发与取消路径由代码审查确认 |
| 光影前置检测 | 单测覆盖：`.jar.disabled` 不计入、Iris / Sodium（sodium 前缀）/ Fabric API / OptiFine 命名、Fabric 缺三项 / 缺 Fabric API / 齐全、Forge / NeoForge / 原版 / OptiFine 策略、Quilt 回退顺序、release 优先 / 无 release 回退 / 空 URL 过滤 / 无日期保持顺序 |
| 光影前置安装 | Fabric 1.21.4 测试版本：UIA 点「一键安装光影前置」→ 安装 `iris-fabric-1.8.8+mc1.21.4.jar`、`sodium-fabric-0.6.13+mc1.21.4.jar`、`fabric-api-0.119.4+1.21.4.jar`；状态变为「前置齐全 / 已安装」，提示重启并在游戏内选择光影；截图确认卡片视觉 |
| 截图与文档 | 更新 `wpf-games.png`（存档搜索 / 重命名副本）与 `wpf-shaders.png`（光影前置齐全）；README、CHANGELOG、FEATURE-GAP、VERIFICATION 同步；截图总数保持 26 张 |
| 已知限制 | 复制 / 导出遇到被占用文件会跳过并计数，游戏运行中可能缺少 region 文件；旧备份文件名仍带旧世界名，恢复旧备份会创建旧名称目录；导出文件对话框未做 UIA 自动化；Quilt / Forge / NeoForge 的前置安装未联网实测（走手动引导或回退逻辑）；Fabric API 为「建议」项但一键安装会一并装齐（IsReady 要求三项齐全） |
## 1.0.0 备份恢复与资源包/光影更新（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 / 自检 / 冒烟 | 0 警告 0 错误；159/159 断言通过；30/30 页面通过 |
| 备份与恢复入口 | 版本右键「备份与恢复…」、版本设置 → 导出 → 「管理备份…」（UIA 实测可打开弹层）、命令面板「备份与恢复」 |
| 备份弹层 | 截图确认版本信息、备份总数 / 手动 / 安全 / 合计大小、备份行（自动 / 恢复前安全备份徽标、时间、大小）与恢复 / 打开位置 / 删除按钮、立即备份 / 打开备份目录 / 刷新 |
| 备份恢复实测 | 测试实例有旧备份；UIA 点「恢复」→ 确认框 → 恢复：生成 `before-restore-优化测试 Fabric-20261215-010902.zip`（安全备份）；旧资源包 / 光影 / options.txt 恢复为备份内容；备份之后新增的较新文件保留；状态显示「已恢复备份…写入 / 覆盖 4 个文件」；列表变为「手动 1 · 安全 1」 |
| 备份安全断言 | 134→159 项：恢复前安全备份识别（`IsSafety`、非自动）、不参与自动清理、`IsInsideBackupDirectory`、删除越界拒绝、恢复安全备份回到恢复前内容、`RenameEnabled` 顺序 / 去重 / 非法名、更新模型 |
| 资源包更新检测 | 真实 Modrinth 文件（测试实例 1.21.4）：`LowOnFire 1.21.4.zip` 检查更新列出 `→ 26.2` 与新文件名 `LowOnFire v26.2§8.zip`；`全部更新` 确认后下载替换成功，旧 zip 删除，`options.txt` 由 `file/LowOnFire 1.21.4.zip` 同步为 `file/LowOnFire v26.2§8.zip`，状态「已更新 1 个资源包」 |
| 光影更新 | 真实 Modrinth 文件：`BSL_v10.1.8.zip` 检查更新列出 `→ 10.1.9` / 新文件名 `BSL_v10.1.9.zip`；全部更新后替换成功，`options.txt` 保持不变，状态提示需在游戏内用 Iris / OptiFine 重新选择 |
| 光影管理 | 截图确认光影分区（8 项导航正常、无滚动条溢出）、`.zip` 与文件夹均列出、名称 / 大小 / 修改时间、打开位置 / 删除、打开目录 / 刷新 / 导入本地光影… / 检查更新；空态与删除分支由代码审查确认，导入 / 删除未在真实文件上逐个点测 |
| 截图与文档 | 新增 `wpf-backup.png`、`wpf-shaders.png`，更新 `wpf-instance-settings.png`（8 项导航）；README、CHANGELOG、FEATURE-GAP、VERIFICATION 同步 |
| 已知限制 | 更新检测仅支持 Modrinth 上架且为 `.zip` 的文件，解压后的资源包 / 光影文件夹不参与；光影需游戏内 Iris / OptiFine 选择启用；备份恢复只覆盖同名文件、不删除较新文件；「恢复前安全备份」不参与自动清理，多次恢复会累积，可在列表删除 |
## 1.0.0 界面美化与代码整理（2026-12-15）

| 项目 | 结果 |
| --- | --- |
| Release 构建 | 干净重建（`-t:Rebuild`）0 警告 0 错误；确认 39 个 XAML 的 BAML 与源码一致（无增量漏编） |
| 自检 | `LivelyCraft.Checks` 134/134 通过 |
| 页面冒烟 | `verify-pages.ps1` 30 页全部 OK，0 失败 |
| 标题栏 | UIA 实测最大化 / 还原按钮：Normal → Maximized → Normal；关闭按钮悬停红色样式；双击标题栏切换最大化 |
| 状态栏 | 截图确认底部显示 Java 27 / 当前版本 / 账户 / v1.0.0；设置页子菜单全部展开时侧栏不再出现滚动条（导航行高与间距调整后复查） |
| 主页 | 截图确认统计卡图标块、Hero 强调条与 chips、最近内容图标标题 / 空态 / 元信息；功能自检未受影响 |
| 版本 / 版本设置 | 截图确认当前版本描边与徽标、悬停卡片、工具栏分组、左侧导航分组与信息行；版本启动 / 多选 / 右键逻辑未改 |
| 下载 / 资源 | 截图确认下载分类、常用版本胶囊、安装面板；资源页加载骨架与结果列表（网络恢复后 40 条结果）；断网时观察到空态 / 0 版本提示，网络恢复后资源详情加载 1 个兼容版本并显示文件 / 前置 / 更新日志 |
| 下载任务 | UIA 实测空态文案与「去下载」按钮存在；筛选栏仅在存在任务时显示，本次未发起真实下载，筛选切换走查以代码 + 空态验证为准 |
| 设置 / 帮助 / 关于 / 配置 | 截图与资源审计确认图标标题卡、数据页三卡拆分、关于页 Hero 与统计小卡；关于页正文保持「一个轻快的 Minecraft 启动器。」；配置页底部操作栏与全局 Switch / Slider 样式正常 |
| 账户 / 服务器 / 联机 / 存档 / 弹层 | 截图确认账户 Hero 两行操作与皮肤计数、服务器编辑入口 / 进服按钮可见、存档当前版本徽标与空态、登录 / 添加账户 / 协议 / 皮肤 / 消息 / 添加服务器弹层；服务器编辑流程（展开 / 取消 / 保存）由代码审查确认，未在真实服务器上执行 |
| 多开 / 游戏截图 | 修复入口后截图确认：游戏子菜单出现「多开」「游戏截图」，两页可直接打开；多开默认行显示「Steve · 离线账户 / 26.4 Fabric」而非对象类型名；游戏截图空态卡片与打开目录按钮正常 |
| 错误版本图标 | `Assets/version-icons/error.png` 替换为红石块立方体（64×64 RGBA、透明底）；构造 `status=error` 实例截图确认「错误的版本」卡片显示红石块图标，发布后的安装目录 exe 复核通过 |
| 截图与文档 | `shots/` 重新生成 24 张截图并移除过期图；README 界面区、CHANGELOG、ARCHITECTURE、本文件同步 |
| 清理 | 静态扫描确认无未引用类型 / 私有方法 / 未用资源键；本轮删除 12+ 项死成员 / 无用控件，`MainWindow` 拆分为 5 个 partial 文件；未改游戏、模组、按键与真实用户数据 |
## 1.0.0 旧页面清理（2026-12-14）

| 项目 | 结果 |
| --- | --- |
| 账户 / 联机 | 原设置子页删除，内容并入帮助页；旧路由跳到顶部账户 / 联机页 |
| 日志 / 清理 | 原工具页与设置子页删除，内容嵌入数据页；`settings/tools`、`settings/cleanup`、`tools` 旧路由落到数据页并展开对应内容（UIA 实测） |
| 旧独立窗口 | GamesWindow / LogWindow / AddAccountWindow / LoginWindow / AgreementWindow 已删除，主流程统一使用内置模态卡片 |
| 帮助页 / 数据页 | 截图确认账户/联机卡片、嵌入日志分析布局正常 |
| 清理缓存默认勾选 | 数据页点「清理缓存」/「存储与清理」实测默认勾选 3 个有文件项目（已选 3 项 · 20 个文件 · 约 366.2 KB） |
| 构建 / 自检 / 冒烟 | 0 警告 0 错误 / 134 断言 / 30 页通过 |

## 1.0.0 交互细节与下载列表优化（2026-12-14）

| 项目 | 结果 |
| --- | --- |
| 侧栏未登录 / 空主页 | 未登录账户卡仅保留「未添加账户」；空数据 Hero 不再显示「还」字 |
| 版本设置结构 | 导航为 概览 / 修改版本 / Mod 管理 / 资源包 / 截图 / 投影 / 导出；概览含原「修改」个性化卡；按钮为「应用」 |
| 拖拽登录 | 新增 .url、标题夹带 URL、HTML 片段 3 项解析断言；共 134 项自检通过 |
| 主页设置 | Hero / 统计条 / 最近条数 逻辑自检通过；外观页「主页与动效」「侧栏 / 游戏页入口」分离 |
| 下载版本列表 | UIA 实测打开版本弹层显示「已安装 / 常用版本 / 全部版本」分组；模组跳转后筛选 26.4 正常 |
| 动画 / 清理 | 侧栏、卡片、最近行、命令面板动画；删除旧新建面板 / 详情 / 账户死代码，静态扫描干净 |
| 构建 / 冒烟 | 0 警告 0 错误 / 30 页通过 |

## 1.0.0 项目优化与回归（2026-12-14）

| 项目 | 结果 |
| --- | --- |
| 资源包启用 / 禁用 | 真实 zip 实测：启用后 options.txt 写入 `file/QA启用测试.zip`，禁用后移除，其它 options 行保留 |
| 冲突扫描回归 | 嵌套 jar 模块、Forge mandatory/optional、损坏 jar、无元数据 jar 共 7 项断言通过 |
| 资源包 options 回归 | 启用/禁用/保留其它项/损坏 JSON 保持原样 7 项断言通过 |
| 自检总数 | 128/128 断言通过 |
| 版本页操作 | 「版本设置」按钮 UIA 实测进入设置页；批量启用/禁用实测可切换并恢复 |
| 死代码清理 | 移除版本页旧详情面板、新建面板状态 / 下拉模型 / 命令约 300 行；静态扫描无未引用类型与方法 |
| 构建 / 冒烟 / 启动 | 0 警告 0 错误 / 30 页通过 / 真实启动 Minecraft 26.4 成功 |
| 截图脚本 | 修复资源管理器同名标题误截；重新生成的版本页等截图均为 1860×1200 |

## 1.0.0 冲突检测与版本管理修复（2026-12-14）

| 项目 | 结果 |
| --- | --- |
| 版本卡片操作 | 「目录」改为「版本设置」，UIA 实测可进入版本设置页 |
| Mod 批量操作 | 全选/全不选合并、启用/禁用合并（混合选中优先启用）；实测禁用后再次启用成功 |
| 冲突误报 | 真实 48 模组可启动整合包：旧 12 条误报，新扫描 0 条 |
| 冲突窗口 | 700×600 新布局，打开 Mod 文件夹 / 复制报告 / 关闭 |
| 侧栏头像 | 离线账户显示默认 Steve 头颅（截图），远程皮肤缓存后自动刷新 |
| 构建 / 自检 / 冒烟 | 0 警告 0 错误 / 112 断言 / 30 页通过 |

## 1.0.0 整体布局重设计（2026-12-14）

| 项目 | 结果 |
| --- | --- |
| 新主布局 | 左侧竖向导航 + 内容区；标题栏品牌 / 页面面包屑 / 搜索 / 窗口按钮；截图确认 |
| 主页 | Hero 当前版本 + 启动按钮 + 统计条 + 最近存档 / 服务器 / 版本三列；26.4 Fabric 启动真实游戏成功 |
| 版本页 | 卡片网格，分组、收藏、右键菜单、多选保留；旧右侧详情面板已移除，通过「版本设置」进入设置页 |
| 命令面板 | Ctrl+K / 标题栏搜索打开，输入「设置 · 外观」回车跳转外观页（UIA 实测） |
| 侧栏账户卡 | 显示当前账户名 / 类型，点击进入账户页 |
| 清理 | 移除 HomeLayout / HomeModuleOrder / 旧顶部导航文案 / 主页 Alt 拖拽排序代码 |
| 构建 / 自检 / 冒烟 | 0 警告 0 错误 / 112 断言 / 30 页通过 |

## 1.0.0 页面与设置完善（2026-12-14，版本号保持不变）

| 项目 | 结果 |
| --- | --- |
| Mod 图标 | fabric-api 的 assets/fabric/icon.png 成功读取；后台读取字节 + UI 线程解码，日志无 Freeze 异常 |
| 帮助页 | 从其它分区切换进入时正常显示 6 张帮助卡片；账户/联机入口可进入原分区（UIA 实测） |
| 版本设置图标 | 与版本页同一套 Fabric/Forge/原版图标，截图确认 |
| 加载器更改 | 横向 chips + 加载器版本列表（Fabric 26.4 255 个），保存并补全版本文件 |
| Mod 管理 | jar 图标加载/通用回退；「下载模组」跳转下载 → 模组并自动筛选 26.4 |
| 资源包管理 | 版本设置新增分区，扫描 resourcepacks 并支持打开/删除/刷新 |
| 主页 | 当前版本卡快捷入口已删除；最近版本显示加载器图标 |
| 单人存档 | 按版本分组（26.4 原版等），截图确认 |
| 设置导航 | 侧栏仅启动/游戏配置/下载/外观/数据/帮助/关于；账户/联机经帮助入口打开（UIA 实测），日志/清理经数据入口 |
| 游戏配置 | 删除「同步到所有版本」；版本页「同步到全局默认」按钮；按键显示 W/Shift/鼠标左键，无拾取方块 |
| 新主题 | 外观预设新增「默认」浅色粉色，作为新配置默认外观 |
| 退出清理 | OnExit 停止隧道并释放托盘/单实例；便携 LCL 正常关闭后可删除 |
| 构建 / 自检 / 冒烟 | 0 警告 0 错误 / 112 断言 / 30 页通过 |

## 1.0.0 完整测试与持续完善（2026-12-14）

| 项目 | 结果 |
| --- | --- |
| 构建 | 0 警告 0 错误 |
| 自检 | 112/112 断言通过 |
| 页面冒烟 | 30/30 |
| 真实启动游戏 | 26.4 Fabric 启动成功（客户端 / 依赖 / 5404 资源下载、Java 25、Minecraft* 26.4 窗口），语言 zh_cn |
| 修复按钮 | 删除客户端 jar 后重新下载 42,626,456 字节并通过校验 |
| 启动等待窗口 | 进度 1→99→100，等待真实窗口出现 |
| 数据备份 | 导出 / 导入 launcher.json + auth.json，启动前应用并自动备份原数据 |
| 加载器版本 | Fabric 26.4 255 个、Forge 5 个、NeoForge 1.21.1 经 BMCLAPI 回退 200 个、Quilt 26.4 官方无构建 |
| 版本导入 / 资源导入 / 皮肤导入 | 临时目录导入、zip 导入、64×64/64×32 皮肤校验均通过 |
| 左下角合并卡片 | 运行中版本 + 全局进度同卡显示，进度收尾后收缩为一行 |
| 服务器版本下拉 | 删除「跟随当前版本」，默认显示活动版本，选择可写盘 |
| 账户皮肤预览 | 已删除摘要卡 2D 预览 |
| 默认 Steve 头像 | 损坏本地皮肤（只有左上角头块）回退官方 Steve；测试数据已替换为经典 Steve |
| 程序更名 | 程序集 / exe / 窗口 / 文件描述 / 单实例统一为 Lively Craft Launcher；单实例测试通过 |
| 发布 | dist-wpf/Lively Craft Launcher.exe，1.0.0 |

## 0.93.0 验证（2026-12-13，删繁 / 修复 / 重构轮）

| 项目 | 结果 |
| --- | --- |
| 构建 `-c Release` | 0 警告 0 错误 |
| 自检 `scripts/run-checks.ps1` | 128/128 断言通过（新增 DoH SRV 解析、Yggdrasil textures 解析） |
| 冒烟 `scripts/verify-pages.ps1` | 31/31 页面通过（开服页已移除，脚本同步删掉该用例） |
| 添加服务器闪退 | 真实网络实测：`mcawa.xin` → Velocity 1.7.2-26.3、87/300、361 ms；`hypixel.net` → 27368/200000、1840 ms；均未崩溃（旧实现两个域名都会因 SRV AccessViolation 直接崩进程） |
| 开服功能移除 | 左侧游戏子菜单、主页入口、服务端部署/控制台/权限 UI 全部删除；设置与帮助里相关入口/文案同步移除 |
| 联机板块重构 | 三卡合并为「开房 / 加入」+「联机组件」；开房、复制邀请、加入、局域网扫描、陶瓦下载/房间码/启动隧道均保留，截图确认 |
| 设置页重构 | 启动/下载/外观首屏 2-3 卡 + 「更多设置」折叠；账户/数据/关于合并；截图确认（Java 下载、游玩统计、微软登录配置均在） |
| 版本设置精简 | 截图文件夹快捷方式、版本隔离开关、打开游戏截图页按钮已删除；设置/修改分区改为离开时自动保存；加载器选择改为横向按钮 + 独立版本输入行（截图确认） |
| 存档备份 | 备份列表显示「还原存档 / 打开目录 / 删除」，进入存档页自动加载备份（截图确认 4 份备份） |
| 下载版本列表 | 骨架加载、虚拟化回收、类型徽标、发布日期、已安装徽标、搜索别名、数量/排序（截图确认） |
| 主页停止游戏 | 启动/退出事件统一刷新 `IsGameRunning`，按钮按状态显示（代码修复，未实际启动游戏验证） |
| 语言同步 | 改为定位实际生效的 options.txt（隔离=版本目录，非隔离=游戏根目录）；`LocaleService` 语言表断言通过 |
| 第三方账户皮肤 | Yggdrasil textures（Base64→JSON→SKIN/CAPE）解析断言通过（6 条），登录/后台预热链路由静态检查确认 |
| 左下角启动指示器 | 圆环进度 → 完成后电源按钮 → 点击确认停止；构建与 XAML 解析通过，未实际启动游戏截图 |`r`n| 启动性能 | 主窗口出现 544 / 602 / 604 ms（中位数 602 ms），2.5 s 后工作集约 125 MB |
| 未覆盖 | 真实启动游戏（左下角圆圈/电源按钮与停止游戏）、真实第三方账户登录、拖拽登录的鼠标操作（自动化无法模拟拖拽）、存档还原的实际解压回写 |

## 0.92.0 验证（2026-12-13，整合包更新 / Mod 批量 / 微软登录配置）

| 项目 | 结果 |
| --- | --- |
| 构建 `-c Release` | 0 警告 0 错误 |
| 自检 `scripts/run-checks.ps1` | 113/113 断言通过（新增整合包来源元数据、无网络更新分支） |
| 冒烟 `scripts/verify-pages.ps1` | 32/32 页面窗口正常、stderr 为空 |
| 整合包更新检测（真实 API） | Fabulously Optimized（1.20.1 / Fabric）→ 识别最新 5.4.1（versionId 2ZbcYfCj），拿到 `.mrpack` 下载地址 / SHA1 / 58,960 B；把当前版本改成最新版本后正确返回「已是最新版本」 |
| 更新分支边界 | 非平台安装的整合包 →「不是从 Modrinth / CurseForge 安装的整合包」；CurseForge 未配置 Key →「需要 CurseForge API Key：设置 → 社区」 |
| 微软登录配置 | 内置客户端 `b605d958-…` 实测可申请设备码（`user_code`，900 秒有效期，5 秒轮询）；设置页显示「已配置」与 Azure 注册要求、未验证发布者提示 |
| 截图回归 | 版本设置 → 概览（整合包检查更新卡片）、版本设置 → Mod 管理（搜索 + 批量操作栏 + 勾选框）、设置 → 账户（客户端 ID 状态与 Azure 说明） |
| 启动性能 | 主窗口出现 548 / 562 / 683 ms（中位数 562 ms），2.5 s 后工作集约 125 MB |
| 未覆盖 | 真实整合包「一键更新」的完整下载与覆盖安装（需实际客户文件量）、CurseForge 携带真实 Key 的更新、真实微软账户登录同意流程 |

## 0.91.0 验证（2026-12-13，功能缺口补齐轮）

| 项目 | 结果 |
| --- | --- |
| 构建 `-c Release` | 0 警告 0 错误 |
| 自检 `scripts/run-checks.ps1` | 107/107 断言通过（服务端核心解析、CFPA 选包、JVM 预设、自动备份保留策略） |
| 冒烟 `scripts/verify-pages.ps1` | 32/32 页面窗口正常、stderr 为空 |
| 服务端核心 | 真实 API 实测：Paper 26.4 → build 65（ALPHA，55.7 MB，SHA-256）；Purpur 26.4 → build 2665（experimental，58.6 MB，MD5） |
| CFPA 汉化包 | 真实下载实测（当次 GitHub API 被限流，自动走 `releases/latest/download` 直链回退）：选中 26.1 Fabric 包 → MD5 校验通过 → 写入 `resourcepacks/` 并把 `resourcePacks` 写进 `options.txt` |
| 自动备份 | 自检覆盖：手动备份保留、自动备份按 keep 清理、列表标记正确 |
| 游玩统计 | 新增关于页展示；修复跨周不清零（`PlayStats.WeekStartUnix` + 周一 00:00 重置） |
| Java 下载 | 设置 → 启动新增 Java 8/17/21/25 下载入口与「打开 Java 目录」（Adoptium 源码路径沿用既有 `JavaInstaller`） |
| 截图回归 | 开服页（服务端核心下拉）、设置 → 启动（Java 下载行）、设置 → 关于（游玩统计卡）、版本设置 → Mod 管理（CFPA 卡片） |
| 启动性能 | 主窗口出现 600 / 600 / 625 ms（中位数 600 ms），2.5 s 后工作集约 122.7 MB |
| 未覆盖 | 真实 Paper/Purpur 服务端启动与联机、真实微软账户的 CFPA 包兼容性、Java 实际下载（网络已验证 API 可达） |

## 0.90.0 验证（2026-12-13，功能补齐与界面优化轮）

| 项目 | 结果 |
| --- | --- |
| 构建 `-c Release` | 0 警告 0 错误 |
| 自检 `scripts/run-checks.ps1` | 68/68 断言通过（新增 authlib 登录解析、整合包类型识别） |
| 冒烟 `scripts/verify-pages.ps1` | 32/32 页面窗口正常、stderr 为空 |
| 账户头像 | 本地皮肤正确裁剪 8×8 头颅并叠加帽子层（离线账户实测）；微软 / 第三方远程皮肤由 `AccountSkins` 后台下载缓存后回写本地路径 |
| 陶瓦模块下载 | 实测 GitHub API 解析 v0.4.2 → 流式下载 8.1 MB（20% 进度）→ 解压 2 个文件 → 定位 `terracotta-0.4.2-windows-x86_64.exe`（9.4 MB）成功 |
| 拖拽登录 | authlib JSON / txt / URL 文本解析断言通过（`AuthlibServerParser`）；提示层「松开登录」截图确认 |
| 拖拽导入 | `.mrpack` / CurseForge `.zip` / 普通 zip / 损坏文件识别断言通过；提示层「松开导入」截图确认 |
| 界面回归 | 主页（头像、最近版本缩写、启动副标题）、版本列表（横向操作行）、联机页（下载陶瓦模块按钮）、开服页（运行选项紧凑 + 可滚动）截图确认 |
| 启动性能 | 主窗口出现 583 / 615 / 630 ms（中位数 615 ms），2.5 s 后工作集约 125 MB |
| 未覆盖 | 真实微软账号登录、真实 CurseForge API Key 安装、真实跨网络联机（需外部账号 / 网络环境） |

## 0.89.0 验证（2026-12-13，全项目检查轮）

| 项目 | 结果 |
| --- | --- |
| 构建 `-c Release` | 0 警告 0 错误（修复前后均为 0，未引入新警告） |
| 冒烟 `scripts/verify-pages.ps1` | 32/32 页面窗口正常、stderr 为空 |
| 自检 `scripts/run-checks.ps1` | 50/50 断言通过（NBT / 路径 / 镜像 / servers.dat / 外观映射） |
| 截图回归 | 主页 / 版本页 / 设置各子页渲染正常（社区分区此前不可达；设置页已改为单实例切换分区） |
| 存档 NBT | `IntArray` / `LongArray` 读写对称，读取增加长度上限 |
| 数据写入 | `servers.dat`、版本 JSON、账户令牌改为备份 / 原子写 |
| 更新与注入 | 自更新要求 `sha256`；authlib-injector 仅 https + ZIP 头校验 |
| Java 检测 | 后台执行 + 缓存快照，UI 线程不再启动 `java.exe` |
| 发布 | 待补充实测字节数 / 0.89.0 |
| 微软登录 | 未配置时回退内置公共客户端 ID（设备码接口已验证可返回 user_code） |
| 拖拽登录 | 主窗口全局接收 authlib JSON/URL |
| 未覆盖 | 真实下载 + 启动游戏链路（需客户端与 Java，沿用 0.88.0 记录） |


## 0.88.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1689883 字节 / 0.88.0 |
| 重复下载 | 已安装版本改名后可安装新副本 |
| 第三方登录 | 支持拖入 JSON / URL 文本填入认证服务器 |
| 前置模组 | 缺少前置改为应用内模态，列出缺失/已安装 |
| 崩溃报告 | 打开日志 / 复制报告 / 导出报告 |
| 日志查看器 | 默认读取游戏 .minecraft/logs/latest.log |
| 下载任务 | 版本安装与资源安装均登记，失败可重试 |
| 皮肤/披风 | 隐藏皮肤库，支持选择并保存皮肤/披风到账户 |
| 游戏目录 | 版本页改为单行紧凑工具栏，路径截断 |
| 联机入口 | 顶部导航「联机」+ 版本子导航游戏分区 |
| 下载安装面板 | 恢复加载器列表，去掉虚线框 |
| 关于页 | 新增 GitHub 项目主页链接 |
| 设置保存 | 恢复即改即存，移除底栏保存按钮 |
| 启动器体积 | 框架依赖单文件约 1.7 MB，不支持单文件压缩 |

版本号调整为 0.88.0；0.89–1.8 的功能与验证并入 0.87.0 变更记录。


## 1.8.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1689369 字节 / 1.8.0 |
| 游戏配置 | 同步系统语言为默认开启开关 |


## 1.7.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1687833 字节 / 1.7.0 |

整合包页隐藏实例选择器。


## 1.6.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1687833 字节 / 1.6.0 |

Fabric 安装后自动询问安装 Fabric API，可跳过。


## 1.5.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1686297 字节 / 1.5.0 |
| 游戏配置 | 新增游戏语言卡片与「同步系统语言」 |


## 1.4.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1684761 字节 / 1.4.0 |

下载页版本列表/安装面板改为互斥整页；截图更新。


## 1.3.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1684761 字节 / 1.3.0 |
| 资源来源弹层 | 构造测试通过（此前缺 SegmentGroup 样式） |


## 1.2.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1684249 字节 / 1.2.0 |
| 真实启动 | dist-wpf/data 的 26.4-fabric：LAUNCH OK，进程 6 秒后仍在运行 |


## 1.1.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1684249 字节 / 1.1.0 |
| 启动复测 | 仍失败（已取消启动），继续排查 |


## 1.0.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1683225 字节 / 1.0.0 |

版本详情入口（头部按钮 / 行内箭头 / 双击）；版本页截图更新。


## 0.99.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1682715 字节 / 0.99.0 |

版本列表行内新增详情入口；版本页截图更新。


## 0.98.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,682,715 字节 / 0.98.0 |

版本图标改为 PCL2 风格（草方块/纸片/铁砧等），截图目检生效。


## 0.97.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,680,667 字节 / 0.97.0 |

版本列表不再内嵌右侧详情；行内按钮/双击跳转版本设置页。


## 0.96.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1680155 字节 / 0.96.0 |

下载安装改为点击后弹出加载器选择；冒烟通过。


## 0.95.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1678107 字节 / 0.95.0 |
| 首次启动 | 主窗口正常显示（协议以应用内模态叠加） |


## 0.94.0 验证（2026-12-12）

### 崩溃分析实测（2026-12-12）

- 传入 Java VM 启动错误 + 日志尾部，AnalyzeLaunchFailure 返回摘要（Could not create the Java Virtual Machine.）、1 条可能原因、4 条建议，分析规则生效。

### 未完成的测试（需要外部条件）

- NeoForge 完整安装：当前网络访问 maven.neoforged.net 超时，BMCLAPI 版本接口回退成功，但安装器镜像下载超过 10 分钟未完成；保留手动安装兜底。
- 微软/第三方登录、皮肤上传/披风：需要真实账号授权与皮肤站 token。
- 联机：需要另一台设备/局域网房主。


| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1672987 字节 / 0.94.0 |
| NeoForge | 官方 maven 不可达；已加 BMCLAPI 版本/安装器回退，完整安装未完成（镜像下载较慢） |


## 0.93.0 验证（2026-12-12）

### 下载安装与设置保存实测（2026-12-12）

- 下载页完整安装（临时游戏目录）：选择 26.4 原版 → CanInstall=True → 安装完成并自动设为当前版本，实例数 +1，无错误。
- 启动设置保存：修改内存 → IsDirty=True → 保存 → IsDirty=False、落盘 8192；再次修改后「不保存」还原为 8192，Store.Load 复核一致。
- 启动：26.4 / 26.4-forge / 26.4-forge-67.0.2 / 26.4-Fabric 0.20.1 均 OK（前轮）。


### 备份恢复与配置持久化实测（2026-12-12）

- 备份创建：临时版本目录创建备份 228 字节；删除 mods/config 文件后恢复返回 2 个文件，`a.jar`、`b.txt` 均恢复。
- 配置持久化：设置内存 4096 / 强调色 blush / 关闭到托盘 / 隐藏最近存档，`Store.Load()` 重新读取后全部保持。


| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1670939 字节 / 0.93.0 |

下载选中版本后的加载器列表页支持「返回版本列表」；版本设置加载器同样为列表。


## 0.92.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1670427 字节 / 0.92.0 |
| 真实启动 | 26.4 原版、26.4-forge、26.4-forge-67.0.2：OK |
| 真实备份 | D:\Code\1 创建/列表/删除成功，689,627 字节 |


## 0.91.0 验证（2026-12-12）

### 真实启动复测（2026-12-12）

在 D:\Code\1 上以实例 `26.4-Fabric 0.20.1`（目录名带加载器后缀）+ 离线账户调用 LauncherService：安装/补全资源后返回 **LAUNCH OK**，游戏进程成功启动（测试后结束进程）。此前「无法访问 meta.fabricmc.net」的启动失败已修复。

---


| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,670,427 字节 / 0.91.0 |
| 真实安装测试 | D:\Code\1：PrepareLoader 成功返回 fabric-loader-0.20.1-26.4 |

加载器选择改为列表；导入版本名带加载器后缀时的加载器元数据查询已修复。


## 0.90.0 验证（2026-12-12）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（33 页） | 33/33 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,669,915 字节 / 0.90.0 |

皮肤页 3D 预览、第三方皮肤站上传皮肤/披风；下载任务固定在下载页左下角；资源来源整合进下载页；游戏日志逐条分析。

---


## 0.30.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（34 页） | 34/34 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,508,635 字节 / 0.30.0 |

---

## 0.29.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（34 页） | 34/34 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,508,635 字节 / 0.29.0 |

---

## 0.28.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（34 页） | 34/34 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,508,635 字节 / 0.28.0 |

账户/存档删除确认改为应用内弹层。

---

## 0.27.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（34 页） | 34/34 通过 |
| 绑定诊断 | 0 条警告 |
| 发布 | 1,508,635 字节 / 0.27.0 |

Java 上限兼容、备份同秒覆盖修复已通过构建与冒烟。

---

## 0.25.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（34 页） | 34/34 通过 |
| 绑定诊断 | 0 条警告 |

---

## 0.24.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 冒烟（34 页） | 34/34 通过 |
| 绑定诊断 | 0 条警告 |

修复：隐藏导航后的程序化跳转兜底。

---

## 0.23.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| 构建 -warnaserror | 0 警告 0 错误 |
| 页面冒烟（34 页） | 34/34 通过 |
| WPF 绑定诊断 | 0 条绑定警告 |

审计修复：自动更新配置持久化、远古版本 Java 8 判定。

---

## 0.21.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| dotnet build -c Release -warnaserror | **0 警告 0 错误** |
| 页面冒烟（33 页，新增皮肤页） | **33/33 通过** |
| WPF 绑定诊断 | **0 条绑定警告** |
| 发布单文件 | **1,487,131 字节** / 0.21.0 |

皮肤页已纳入冒烟并截图（wpf-skin.png）；拖拽 PNG/设为头像依赖真实鼠标与账户，未做 UI 自动化。

---

## 0.20.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| dotnet build -c Release -warnaserror | **0 警告 0 错误** |
| 页面冒烟（32 页） | **32/32 通过** |
| WPF 绑定诊断 | **0 条绑定警告** |
| 发布单文件 | **1,472,795 字节** / 0.20.0 |

0.18–0.20 变更均已通过上述构建/冒烟/绑定验证：自动更新默认关闭迁移、资源标签移到标题行、状态栏文字删除、窗口尺寸收紧。

---

## 0.17.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| dotnet build -c Release -warnaserror | **0 警告 0 错误** |
| 页面冒烟（32 页） | **32/32 通过** |
| WPF 绑定诊断 | **0 条绑定警告** |
| 发布单文件 | **1,472,283 字节** / 0.17.0 |

工具页加入顶部导航；日志分析卡片头部改为两列布局，已截图目检不再重叠。

---

## 0.16.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| dotnet build -c Release -warnaserror | **0 警告 0 错误** |
| 页面冒烟（32 页，新增 5 个工具子页） | **32/32 通过** |
| WPF 绑定诊断 | **0 条绑定警告** |
| 发布单文件 | **1,472,283 字节** / 0.16.0 |

工具页：日志分析 / 分享 / 存储清理 / 截图 / 投影；清理仅缓存/日志/残片并做白名单校验；投影删除有扩展名+目录校验。
应用内弹层：资源详情、崩溃、Java 缺失、日志、消息/文本输入（静态签名保持，回退旧窗口）。
已知待改进：工具页日志分析卡片头部按钮与说明重叠（下一轮修）；主页/标题栏暂无工具入口；皮肤页与资源分类未做。

---

## 0.15.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| dotnet build -c Release -warnaserror | **0 警告 0 错误** |
| dotnet publish 单文件 | **1,334,043 字节**，Version 0.15.0 |
| 页面冒烟（27 页） | **27/27 通过** |
| WPF 绑定诊断 | **0 条绑定警告** |
| 运行日志异常 | 0 条 |

截图：wpf-modal-account.png（添加账户弹层）、wpf-modal-login.png（微软设备码）、wpf-modal-launch-error.png（启动失败报告）、wpf-settings-appearance.png（风格/预设/滑杆）。

---

## 0.14.0 验证（2026-12-11）

本轮修复首次协议、下载卡 4% 与取消、主页最近游戏/服务器、游戏目录下拉与窗口尺寸。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,276,699 字节（约 1.22 MB）**，Version 0.14.0 |
| 页面冒烟（27 页） | **27/27 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

### 覆盖内容

- 首次协议：显示协议期间使用 `OnExplicitShutdown`，同意后创建主窗口（避免「同意后需重开」）；自动化路径仍可跳过。
- 下载取消：DownloadView 取消按钮 → CTS → LauncherService → GameInstaller/Downloader 全链路取消；下载器按字节上报进度并带 45 秒无进度看门狗。
- 主页：移除游戏入口按钮，新增最近单人游戏（扫描各实例 saves/level.dat 按修改时间）与最近服务器（Store.Servers + 会话内排序）；
  点击启动复用 `LaunchAsync(..., quickPlaySave)` / 服务器地址；冒烟确认页面与绑定正常。
- 游戏目录：ComboBox 下拉项右侧 ✕ 删除该目录；`CanRemove` 防止删空。
- 版本设置：概览快捷方式新增「游戏截图」入口（导航到 screenshot 页）。
- 窗口：尺寸按工作区留边并限制最小值。

### 未做自动化实测

真实「同意协议 → 主窗口」点击、下载取消、无进度看门狗重试、最近存档/服务器启动依赖真实文件与网络，未做 UI 自动化；
构建、冒烟、绑定诊断已覆盖渲染与绑定层。

### 截图

25 张截图更新为 0.14.0。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.13.0 验证（2026-12-11）

本轮为实例设置独立页、主页入口合并、账户卡片交互、目录逐行删除、顶部提示、外观主题/背景、跨启动器联机说明。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,260,827 字节（约 1.22 MB）**，Version 0.13.0 |
| 页面冒烟（`scripts/verify-pages.ps1`，**27** 页） | **27/27 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

新增「版本设置」独立页（页面数 26 → 27），实例详情与主页的「实例设置」均跳转到该页。

### 覆盖内容

- 版本设置页五个分区（概览/设置/修改/Mod 管理/导出）在冒烟中完成 XAML 解析、资源查找与绑定实例化，无绑定警告。
- 主页合并后的当前实例卡片、账户卡片悬停/点击、实例列表逐行目录删除、顶部提示条、外观主题/背景、联机跨启动器卡片均参与冒烟。
- 自动模组更新确认弹窗、目录行 ✕ 删除、自定义图标选择、跨启动器复制房间信息等交互依赖真实鼠标/剪贴板，未做 UI 自动化；代码路径与绑定已静态校验。

### 截图

25 张截图更新为 0.13.0：新增 `wpf-instance-settings.png`（版本设置页）、主页（入口合并 + 账户卡片）、实例页（逐行目录 ✕）、外观（主题/背景）。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.12.0 验证（2026-12-11）

本轮为零账户、首次协议、全局进度/Toast、Fabric 镜像修复、截图页、加载器图标与按键捕获。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,239,323 字节（约 1.18 MB）**，Version 0.12.0 |
| 页面冒烟（`scripts/verify-pages.ps1`，**26** 页） | **26/26 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

新增「游戏 → 游戏截图」页（页面数 25 → 26）。

### 专项功能验证（20 项全部通过）

临时工程通过 `ProjectReference` 引用工程，临时数据目录执行，验证后删除：

- **零账户**：全新数据目录不再自动创建 ling；`ActiveAccount` 为 null；主页/状态栏显示「未添加账户」；账户页空态；添加后自动设为当前；可再删除到零。
- **首次协议**：`AgreementAccepted` 默认 false、可持久化；自动化环境通过 `LCL_START_*`/`LCL_SKIP_AGREEMENT` 跳过。
- **Fabric 镜像**：`meta.fabricmc.net/v2/...` → `bmclapi2.bangbang93.com/fabric-meta/v2/...`；auto 候选同时含官方与镜像；official 不改写；`maven.fabricmc.net` → BMCLAPI `/maven/`。
- **全局进度**：`Begin/Report/End` 状态与事件、完成文案正确。
- **刷新**：`DownloadViewModel.LoadAsync(bool force)` 存在。
- **安装中断对账**：状态 `installing` 的实例在下次启动被改为 `error`。

### 截图

24 张截图更新为 0.12.0：新增 `wpf-agreement.png`（首次协议）、`wpf-accounts-empty.png`（零账户空态）、`wpf-screenshots.png`（游戏截图页，含示例截图）。

### 未做自动化实测

- Fabric/Quilt 真实联网下载（依赖网络）、拖拽导入 Toast 与全局进度卡的实际动画、按键捕获（真实键盘/鼠标）、截图放大/删除交互：均依赖真实输入或网络，未做 UI 自动化；相关代码路径已通过页面冒烟与静态检查。
- 旧数据目录中此前版本自动创建的 `ling` 账户会在启动时清理（冒烟后 `.verifydata` 账户数由 1 变为 0）；用户自行添加的其他账户不受影响。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.11.0 验证（2026-12-11）

本轮重做「设置 → 下载」与「联机」页面（参考成熟启动器结构），新增选项均接入真实行为。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,197,851 字节（约 1.14 MB）**，Version 0.11.0 |
| 页面冒烟（25 页） | **25/25 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

### 专项功能验证（14 项全部通过）

临时工程通过 `ProjectReference` 引用工程，临时数据目录执行，验证后删除：

- **下载源分段**：默认 auto；切换镜像后代码为 bmclapi，旧文案字段同步。
- **资源平台**：设置为 Modrinth 后资源页默认来源为 Modrinth。
- **更新设置**：`AutoCheckModUpdates`、`ModUpdateChannel`（全部）持久化；缓存时间戳逻辑在关闭时不被写入。
- **速度**：并发上限 64、限速 2048 KB/s 持久化；速度文本正确。
- **网络代理**：HTTP 代理模式与地址持久化；`ApplyProxy()` 可应用（DefaultProxy 非空），切换为「不使用」不抛异常。
- **代理状态**：`ProxyStatusText` 正常生成。

### 截图

21 张截图更新为 0.11.0：新增 `wpf-settings-download.png`、`wpf-join.png`、`wpf-join-diag.png`、`wpf-join-help.png`。

### 未做自动化实测

真实代理连通性（「测试代理」按钮需要可用代理）、联机组件下载/隧道实际连通、自动模组更新命中数量未实测；
设置持久化、页面绑定、代理应用逻辑与冒烟已覆盖。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.10.0 验证（2026-12-11）

本轮为帮助/隐藏/背景、实例设置弹窗、账户添加、启动失败报告、圆角与滚动优化。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,157,915 字节（约 1.10 MB）**，Version 0.10.0 |
| 页面冒烟（`scripts/verify-pages.ps1`，**25** 页） | **25/25 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

新增「设置 → 帮助」页（页面数 24 → 25）。

### 专项功能验证（19 项全部通过）

临时工程通过 `ProjectReference` 引用工程，临时数据目录执行，验证后删除：

- **游戏目录去重**：`gameDirs` 含「同一路径 + 结尾斜杠 + 大写 + 第二个目录」时，下拉只保留 2 项且当前目录在首位；`CanRemoveGameDir` 正确。
- **导航隐藏 / 帮助**：`HideNavDownload=true` 时顶部无下载、账户保留；设置子项含 help；帮助页 `IsHelp` 且其它分组不同时显示。
- **背景与隐藏设置**：背景模式 color、颜色 #112233、`HideNavAccounts` 均持久化；颜色预览非空。
- **账户添加去重**：新增离线账户成功；同名离线账户再次添加不重复计数。
- **启动失败报告规则**：缺失前置（Missing or unsupported mandatory dependencies）、模组冲突（Duplicate/Mixin）、Java 版本（UnsupportedClassVersionError）、内存（OutOfMemoryError）均能给出对应建议。
- **平滑滚动**：`SmoothScroll` 附加属性可用。

### 截图

17 张截图更新为 0.10.0（新增 `wpf-settings-help.png` 帮助页）；圆角窗口/背景颜色在主页与外观截图中可见。

### 未做自动化实测

真实缺 Java 启动 → 下载 Java 的完整链路（需要网络下载 JDK）、启动失败报告窗口的实际弹出、拖拽提示与滚轮缓动依赖真实鼠标/进程事件，均未做 UI 自动化；
规则匹配、设置持久化、页面绑定与冒烟已覆盖。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.9.0 验证（2026-12-11）

本轮为交互打磨：统一主题对话框、实例多选批量操作、平滑滚动、拖拽提示动画、主页实例联动、实例详情二级菜单。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,098,521 字节（约 1.05 MB）**，Version 0.9.0 |
| 页面冒烟（`scripts/verify-pages.ps1`，24 页） | **24/24 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

### 专项功能验证（17 项全部通过）

临时工程通过 `ProjectReference` 引用工程，临时数据目录执行，验证后删除：

- **主页版本选择联动**：默认选中活动实例；切换后左上角实例名 / 启动副标题更新，活动实例写入 `launcher.json`。
- **实例详情二级菜单**：默认概览；切换 设置/内容/管理 时对应可见性正确；未知分区回概览。
- **实例多选**：2 行同步后计数与文案正确；批量收藏 / 取消收藏生效且标签切换；清空多选复位。
- **平滑滚动**：`SmoothScroll` 附加属性可设置/读取（全局样式已启用）。

### 截图

15 张界面截图更新为 0.9.0，新增 `wpf-message-dialog.png`（统一主题的「添加游戏目录」提示框，替代原系统 MessageBox）。

### 未做自动化实测

拖拽提示层与滚轮缓动依赖真实鼠标事件，未做 UI 自动化；已通过代码审查 + 页面冒烟确认 XAML/绑定无异常，
动画开关关闭时会退回原生滚动/直接显示。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.8.0 验证（2026-12-11）

本轮为导航重构 + 账户合并 + 动画/常用功能 + 全项目检查清理，仍然无 NuGet 依赖。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,078,041 字节（约 1.03 MB）**，Version 0.8.0 |
| 页面冒烟（`scripts/verify-pages.ps1`，**24** 页） | **24/24 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

页面从 23 增加到 24：新增「设置 → 游戏配置」与「设置 → 联机」；账户页不再有子页（合并）。
游戏五页通过 `LCL_START_PAGE=games` + `LCL_START_SUB` 走新的主页入口导航，仍被全覆盖。

### 专项功能验证（20 项全部通过）

临时工程通过 `ProjectReference` 引用 `wpf/LivelyCraft.csproj`，临时数据目录执行，验证后删除：

- **导航结构**：顶部导航不再有 games，顺序为 home/instances/download/accounts/settings；账户无子页；设置含游戏配置与联机。
- **主页入口**：可从主页打开联机页（Current=games、子项=join、子菜单 5 项）；设置里隐藏「联机」后主页立即不显示；
  全部隐藏时 `HasAnyGameEntry=false`；全部隐藏后打开游戏页会回落到主页。
- **新增设置**：界面动画开关 / 速度、JVM 预设、崩溃自动分析均写入 `launcher.json` 并可重新加载；
  `UiScale` / `AutoUpdate` 等废弃字段已从模型删除。
- **账户合并与删除**：合并页渲染 2 个账户；删除当前账户后只剩 1 个，活动账户自动切换到剩余账户。
- **页面缓存**：从主页打开单人存档 → 设置 → 游戏配置 → 回主页 → 再进单人存档，导航状态与缓存页面均正确。

### 截图

15 张截图更新为 0.8.0：主页（无「游戏」导航 + 五入口 + 状态栏当前实例/账户）、合并后的账户页、
设置 → 外观（界面动画 + 主页入口开关）、设置 → 游戏配置等。

### 未做端到端实测

真实启动游戏、导出启动脚本后脱离启动器运行、批量启用/禁用/清理对真实模组目录的影响未实测；
命令组装、文件写入与导航状态由上述验证与页面冒烟覆盖。`GamesWindow` 仅保留给 `LCL_START_DIALOG` 开发辅助。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.7.0 验证（2026-12-11）

本轮按用户需求调整导航 / 主页 / 实例 / 默认配置 / 单人存档，保持轻量化（无 NuGet 依赖）。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,056,537 字节（约 1.01 MB）**，Version 0.7.0 |
| 页面冒烟（`scripts/verify-pages.ps1`，25 → **23** 页） | **23/23 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| `launcher.log` 异常 / 崩溃 | 0 条 |

> 页面数从 25 变为 23：按需求移除「下载 → 世界」与「实例 → 需要修复」两个入口（后者改为实例行尾的「修复」按钮）。

### 新增功能验证（27 项全部通过）

临时工程通过 `ProjectReference` 引用 `wpf/LivelyCraft.csproj`，在临时数据目录执行，验证后删除：

- **导航**：顶部第一位「游戏」、第二位「主页」、启动页仍是主页；下载子项不含 world；实例子项不含 broken；保留「默认配置」。
- **主页启动目标**：启动卡片列出全部实例；默认选中活动实例；副标题含版本与加载器；切换目标后副标题同步。
- **实例修复按钮**：需要修复实例显示、正常实例不显示；设置关闭后不显示；开关持久化到 `launcher.json`。
- **默认配置**：目标下拉 = 游戏根目录 + 2 个实例；默认选中活动实例；25 个按键行；读取现有 `key_key.*`；
  按键写入实例 `options.txt`；切换到游戏根目录目标后保存会创建并写入根目录 `options.txt`；「恢复默认按键」生效。
- **存档隐藏**：默认未隐藏 → Toggle 隐藏 → 重新加载仍隐藏 → 取消隐藏；隐藏列表持久化。
- **设置开关**：`ShowInstanceRepair` 经 SettingsViewModel 写入并持久化。

### 截图

15 张截图全部更新为 0.7.0 界面（新增 `wpf-config.png`：默认配置的目标版本选择；按键绑定编辑器位于同页下方）。
截图使用 `.shotdata3` 演示数据（2 个实例、3 个跨版本存档、1 个需修复实例），背景图截图使用 `.shotdata4` 的自制渐变图。

### 未做端到端实测

真实启动游戏（跨实例进入存档依赖 `--quickPlaySingleplayer`）、隐藏后重启游戏内表现、真实 Java 进程启动未实测；
参数与文件写入路径已由上述验证覆盖。

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1
```

---

## 0.6.0 验证（2026-12-11）

本轮为「合法性与缺陷修复」版本：对照 `1/` 下参考实现（BlockHelm GPL-3.0、Axolotl GPL-3.0-only；
LCML 无许可证，仅黑盒对照）做四路只读审计后逐项修复，并保持轻量化（无 NuGet 依赖）。

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | **1,042,201 字节（约 0.99 MB）**，Version 0.6.0 / LegalCopyright 含 GPL-3.0 与非官方声明 |
| 直接编译（Roslyn，`Models` + `Services`） | 0 诊断（3 个子任务各自验证；整项目构建 0/0） |
| 25 页面冒烟（`scripts/verify-pages.ps1`） | **25/25 通过**，stderr 为空 |
| WPF 绑定诊断（`LCL_TRACE_BINDINGS=1`） | 未生成 `bindings.log`，即 **0 条绑定警告** |
| 页面运行期间 `launcher.log` 异常 / 崩溃 | **0 条** |

> 注：`games/*` 的 5 个页面此前因为顶部「游戏」导航缺失，实际都落在主页（烟测只检查窗口存在，所以一直"通过"）。
> 0.6.0 恢复导航后，这 5 个页面才真正被覆盖；截图也同步为真实游戏页。

### 逻辑与安全验证（43 项全部通过）

临时验证工程通过 `ProjectReference` 引用 `wpf/LivelyCraft.csproj`，在临时数据目录执行，验证后删除。
覆盖点：

- **版本与 User-Agent**：`AppServices.Version == 0.6.0`；User-Agent 含真实版本且不再是 `0.1`。
- **路径安全**：拒绝 `.` / `..` / `../evil` / 结尾点；`NormalizeSafeVersionId` 去空格；
  `CombineInside` 拒绝越界、允许内部路径；实例名清洗不再返回 `..`、空名回退。
- **配置损坏**：非法 JSON → 生成 `launcher.json.corrupt-*.bak`、`LoadWarning` 含备份路径、回落默认配置；
  再次加载不再告警（正常配置不受影响）。
- **并发保存**：32 次并发 `Save()` 后 `launcher.json` 仍可解析且 20 个实例全部保留；`SaveWithError()` 成功返回空串。
- **账户令牌**：DPAPI 写入后 `auth.json` 不含明文 access / refresh token 且不是 JSON 起始字节；
  读取往返一致；过期 / 未过期 / 离线账户判定正确。
- **微软应用 ID**：空值与旧 Live SDK ID 均抛出可读中文提示；GUID 通过；真实请求设备码端点时
  未注册应用返回可读错误（不泄露 `AADSTS` 原文），503 / 限流按"稍后重试"处理。
- **servers.dat**：含 emoji 与中文的服务器名往返一致；超过 65535 字节的字符串抛 `InvalidDataException`。
- **备份恢复**：含 `../escape.txt` 的恶意 zip 不会越界写入，安全条目正常恢复。
- **平台规则**：x64 上不接受 `arch=arm64` 规则、接受 `x86_64` / `amd64`；`disallow arm64` 不影响 x64。
- **其它**：自动内存 1–8 GB 且 256 MB 对齐；安装 / 启动阶段文案中文化；FRP 模板不再重复程序名。

### 发布产物实测

| 测试 | 结果 |
| --- | --- |
| `dist-wpf/Lively Craft Launcher.exe` 启动 | 窗口正常，标题正确 |
| 损坏 `launcher.json` 启动 | 配置备份为 `.bak`，主窗口先渲染、随后弹出「启动器配置」提示；关闭提示后主窗口正常 |
| 正常配置二次启动 | `launcher.json` 哈希与修改时间均不变（不再每次启动重写配置） |
| 发布目录内容 | 仅 `Lively Craft Launcher.exe`，未包含 `1/` 参考实现或第三方组件 |

### 本轮未做端到端实测（受账号 / 网络 / 时间限制）

| 功能 | 原因 |
| --- | --- |
| 微软正版真实登录 | 需要用户自己的 Entra 应用 ID 与真实 Microsoft 账号完成设备码确认；已验证端点错误处理与协议步骤 |
| 真实启动游戏 | 需要完整下载约 500 MB 资源；启动参数、令牌续期、跨线程回调按代码路径与单元验证 |
| Forge / NeoForge 在线安装 | 需要联网拉取安装器；退出码 / 取消 / 清理逻辑已修复但未实跑 |
| CurseForge 真实 API Key 链路 | 需要用户自己的 Key；分页 / 错误体 / 分发限制路径按离线解析与代码审查验证 |
| 整合包开服端到端 | 需要下载服务端 jar 并运行；EULA 同意、端口更新、jar SHA1、Java 版本选择已验证代码路径 |

### 如何复现

```powershell
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf

$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1

# 截图（0.6.0 全部重新生成，含关于页许可声明）
powershell -ExecutionPolicy Bypass -File scripts\wpf-shot.ps1 -Out wpf-home.png -Page home
```

---

## 0.5.0 验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| `dotnet build -c Release -warnaserror` | **0 警告 0 错误** |
| `dotnet publish` 单文件 | **1,003,801 字节（约 0.96 MB）**，版本 0.5.0 / LegalCopyright 含 GPL-3.0 |
| 发布产物启动冒烟 | 窗口正常、stderr 干净 |
| 25 页面冒烟 | **25/25 通过** |
| WPF 绑定诊断（页面 + 资源详情窗口） | **0 条绑定警告** |
| 页面运行异常 | 0 条 |

### 新增功能验证（25 项全部通过，临时工程已删除）

- **Modrinth 项目详情 / 版本列表**：真实 API（Sodium）返回项目、13 个 1.20.1 + Fabric 版本；版本字段
  （下载地址、SHA1、游戏版本、加载器）完整；`InstallVersionAsync` 指定版本安装成功且 SHA1 一致。
- **实例重命名**：受管目录 `versions/<旧名>` → `<新名>` 迁移（内容保留、旧目录消失）；重名拒绝且不破坏目录；
  自定义目录只改显示名；非法名称（`../evil`）拒绝。
- **整合包导出 `.mrpack`**：含 `modrinth.index.json`（formatVersion=1、minecraft 与 fabric-loader 依赖、
  文件 path/hashes/downloads）与 `overrides/`（config、options.txt、无法在 Modrinth 找到的本地 jar）；
  索引 / 覆盖计数与 zip 结构校验通过。
- **CurseForge 版本映射**：文件 ID / 来源 / 游戏版本 / 加载器 / 仅 required 依赖 / 下载信息 / 文件大小
  映射正确。
- **资源详情窗口**：真实网络加载 Sodium（可浏览 308 个版本）、Run 绑定修复后无 XamlParseException，
  截图见 `shots/wpf-resource-detail.png`。

### 截图

新增 `wpf-resource-detail.png`；其余 12 张截图同步为 0.5.0 界面。

---

## 0.4.1 质量检查（2026-12-11）

### 构建与发布

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release -warnaserror` | **0 警告 0 错误**（警告升级为错误仍然通过） |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | 成功，单文件 **946,457 字节（约 0.90 MB）** |
| 发布产物版本 | FileVersion 0.4.1.0 / ProductVersion 0.4.1 / LegalCopyright 含 GPL-3.0 与非官方声明 |
| 发布产物启动冒烟 | 窗口正常，stderr 干净 |
| 发布目录内容 | 仅 `Lively Craft Launcher.exe`，未包含参考源码或第三方包 |

### 页面与运行时

| 检查 | 结果 |
| --- | --- |
| 25 个页面冒烟（`scripts/verify-pages.ps1`） | **25/25 通过** |
| WPF 数据绑定诊断（`LCL_TRACE_BINDINGS=1`） | 无 `bindings.log` 输出，即 **0 条绑定警告** |
| 页面运行期间 launcher.log 异常/崩溃 | **0 条** |
| 损坏 launcher.json 启动 | 正常启动（回退默认配置并补离线账户） |
| 异常设置值（非法主题 / 强调色 / 下载源 / 负内存 / 非法游戏目录 / 无效背景图） | 首页、实例、设置页均正常启动，无异常 |
| 便携模式首次运行（无 `LCL_DATA_DIR`） | 在 exe 同级生成 `LCL/launcher.json`，自动创建离线账户 |

### 安装器实测

| 测试 | 结果 |
| --- | --- |
| Forge 1.20.1 真实安装（Java 21） | **成功**：自动创建 `launcher_profiles.json`，安装器完成“Successfully installed client”，生成 `1.20.1-forge-47.4.28` 版本 JSON（含 inheritsFrom） |
| NeoForge 1.21.1 | 未完成：`maven.neoforged.net` 在本机被网络重置（SSL 连接被关闭），两次重试均失败；与 Forge 共用同一代码路径 |
| Fabric / Quilt 版本配置 | 0.2.0–0.4.0 已多次真实拉取验证（meta 接口） |

### 安全加固验证（17 项全部通过）

- 版本号拒绝 `../evil`、`..\evil`、`1.20.1/../../x`；接受 `1.20.1`、`fabric-loader-...`、带空格的旧版本号。
- 实例名 `..` / 结尾点空格被清洗；空名回退；恶意实例名的目录始终位于 `<gameDir>/versions/` 之下。
- 依赖/资源相对路径解析拒绝 `..`、Windows 绝对路径与空路径；资源对象必须为 40 位 SHA1。
- `LaunchAsync` 与 `GameInstaller` 对非法版本号返回中文可读错误，不会进入联网下载。

### 许可证与来源

- 根目录 `LICENSE`（GPL-3.0）、`THIRD-PARTY-NOTICES.md` 已就位；README / ROADMAP 包含许可证与声明。
- 代码扫描：本项目源码中**没有** BlockHelm 专有标识或复制片段；`BlockHelm-Launcher-master/` 仅本地参考并已加入 `.gitignore`。
- 敏感信息扫描：无硬编码 API Key / 密码 / 令牌。

### 如何复现

```powershell
# 严格构建 + 发布
dotnet build wpf\LivelyCraft.csproj -c Release -warnaserror
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf

# 页面冒烟 + 绑定诊断
$env:LCL_TRACE_BINDINGS="1"
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1

# 损坏配置 / 便携模式可参考本轮验证方式（临时数据目录 + 启动窗口检查）
```

---

## 0.4.0 增补验证（2026-12-11）

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | 成功，单文件 **942,361 字节（约 0.90 MB）** |
| 发布产物版本 | FileVersion 0.4.0.0 / ProductVersion 0.4.0 |
| 发布产物启动冒烟（游戏页） | 窗口正常，stderr 干净 |
| 页面冒烟 | **25/25 通过**（`scripts/verify-pages.ps1`） |

### CurseForge 专项验证（16 项全部通过，临时工程已删除）

- 未配置 API Key：`HasApiKey=false`，搜索抛出中文引导「请在设置 → 社区 → CurseForge API Key 中填写」。
- 无效 Key：真实请求官方 API 返回 403，被转换为「API Key 无效或没有权限（HTTP 403）」可读错误。
- 离线 JSON 解析：project id / 名称 / slug / 下载量 / 图标 / 分类 / 游戏版本 / 加载器；文件 SHA1 小写、
  下载直链缺失时回退 `edge.forgecdn.net`、required 依赖去重、release 类型与文件大小。
- 整合包：manifest.json 文件列表与 overrides 目录解析；overrides 解压成功且 `../` 路径越界被拒绝。
- 设置持久化：CurseForge API Key 写入 launcher.json 并可重新加载。

> 真实 API Key 的在线搜索 / 下载链路未实测（需要用户自己的 Key）；无 Key 路径、错误处理与解析逻辑已验证。

### 0.4.0 功能验证（17 项全部通过，临时工程已删除）

- Java 手动导入：`InspectExe` 识别本机 Java 27、拒绝不存在路径、`Prefer` 优先指定路径。
- 实例前后置命令（真实执行 cmd）：成功返回 true、失败返回 false、命令工作目录为实例目录、输出写入 launcher.log。
- 主题：dark/light 解析正确，system 解析为 light 或 dark（本机系统主题为深色，实测得到 dark）。
- 强调色：key ↔ 中文标签往返正确，未知值回退粉色。
- 背景图路径持久化；主题 / 强调色 / API Key / 前后置命令均通过 launcher.json 重新加载验证。

### 视觉验证

- `shots/wpf-home-bg.png`：自定义背景图 + 蓝色强调色实际生效。
- `shots/wpf-settings-appearance.png`：跟随系统主题（当前深色）+ 强调色下拉。
- `shots/wpf-settings-community.png`：CurseForge API Key 与状态提示。

---

## 0.3.0 验证记录（历史）

验证日期：2026-12-11 · 版本 0.3.0 · 环境：Windows / .NET 10 SDK 10.0.405 / 本机检测到 4 个 Java（27 / 25 / 21 等）

## 构建与发布

| 项目 | 结果 |
| --- | --- |
| `dotnet build wpf/LivelyCraft.csproj -c Release` | **0 警告 0 错误** |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | 成功，单文件 **894,233 字节（约 0.87 MB）** |
| 发布产物版本信息 | FileVersion 0.3.0.0 / ProductVersion 0.3.0 / ProductName Lively Craft Launcher |
| 便携数据目录 | 首次运行在 exe 同级生成 `LCL/launcher.json`；不可写时回退 `%APPDATA%` |

## 页面冒烟（25 个页面组合）

`powershell -ExecutionPolicy Bypass -File scripts/verify-pages.ps1`

全部页面窗口正常创建、stderr 为空：

- 主页
- 实例：全部 / 收藏 / 需要修复
- 下载：原版 / 模组 / 整合包 / 资源包 / 光影 / 数据包 / 世界
- 游戏：单人存档 / 联机 / 多开 / 开服 / 服务器列表（0.3.0 新增顶部导航）
- 账户：账户列表 / 皮肤库
- 设置：启动 / 下载 / 社区 / 外观 / 账户 / 联机 / 数据 / 关于

> 本轮冒烟发现并修复了「游戏」页 `InitializeComponent` 期间的空引用崩溃（`TunnelMethod_SelectionChanged`），
> 修复后 25/25 通过。

## 核心逻辑验证（真实网络，28 项全部通过）

临时控制台工程链接 `wpf/Models` 与 `wpf/Services` 源码后执行，验证完即删除。验证点：

### servers.dat（未压缩 NBT）
- 写出后首字节为 `0x0A`（TAG_Compound），中文名 / `host:port` / 顺序往返一致。
- `ServersViewModel.ImportServersDat` 合并入服务器列表（2 条），`ExportServersDat` 写出后重新读取条目数一致。
- 损坏文件被拒绝并给出可读错误。

### 模组更新（真实 Modrinth API）
- 下载 Sodium 1.20.1 Fabric 旧版本 jar 放入 mods，`CheckUpdatesAsync` 发现 1 个更新并指向最新文件与 SHA1。
- `ApplyUpdateAsync` 下载新 jar、SHA1 校验通过、旧 jar 被删除；再次检查返回 0 个更新。

### 完整性校验
- `VerifyFiles=true`：大小相同但内容损坏的 jar 被 SHA1 校验发现并重新下载。
- `VerifyFiles=false`：只按大小跳过（损坏文件保留），行为符合开关语义。

### 启动参数
- 窗口大小 1280×720 / 1920×1080 通过 `${resolution_width}/${resolution_height}` 生效，只出现一次 `--width`，不重复追加。
- 默认 854×480；全屏追加 `--fullscreen`。
- `launcher_version` 占位符为 `0.3.0`；服务器直连参数为 `--quickPlayMultiplayer host:port`。

### 版本清单源
- 「版本列表源 = 仅镜像」返回 104 个正式版（含 1.20.1），耗时约 1.9–2.6 s。
- 「版本列表源 = 仅官方」同样可用；`release` 过滤只返回正式版。

## 截图（0.3.0）

`shots/wpf-home.png`、`wpf-instances.png`、`wpf-download.png`、`wpf-resources.png`、`wpf-accounts.png`、
`wpf-games.png`、`wpf-servers.png`、`wpf-settings.png`、`wpf-logs.png`。

截图脚本：`scripts/wpf-shot.ps1`（支持 `-Page`、`-Sub`、`-Dialog logs|games`、`-WindowTitle`）。

## 未做端到端实测（受环境 / 账号 / 第三方依赖限制）

| 功能 | 原因 |
| --- | --- |
| 真实启动游戏（0.3.0 回归） | 需完整安装约 500 MB 资源并使用 Java 21；0.2.0 已用本机 Fabric 1.21.11 验证过启动画面 |
| 微软正版登录 | 需要真实 Microsoft 账号完成设备码确认 |
| 第三方 Yggdrasil 登录 | 需要 LittleSkin 等第三方认证服务器账号 |
| 整合包一键开服下载 | 需要下载 server jar，受带宽限制 |
| 联机公网隧道 | 需要 FRP / VoxLink / 陶瓦 第三方程序与服务端 |
| 模组更新 UI 点击流 | 服务层已真实网络验证；UI 弹窗需人工点选 |
| CurseForge 来源 | 未接入（需要用户 API Key，界面已明确提示） |
| 启动器自动更新 | 未实现（需要正式发布地址） |

## 复验方式

```powershell
# 构建 / 发布
dotnet build wpf\LivelyCraft.csproj -c Release
dotnet publish wpf\LivelyCraft.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist-wpf

# 页面冒烟（26 页）
powershell -ExecutionPolicy Bypass -File scripts\verify-pages.ps1

# 单页截图
powershell -ExecutionPolicy Bypass -File scripts\wpf-shot.ps1 -Out wpf-home.png -Page home
powershell -ExecutionPolicy Bypass -File scripts\wpf-shot.ps1 -Out wpf-logs.png -Page settings -Sub about -Dialog logs -WindowTitle 日志查看器

# 日志查看器 / 游戏窗口（开发辅助）
$env:LCL_DATA_DIR=".wpfdata"; $env:LCL_START_DIALOG="logs"; .\wpf\bin\Release\net10.0-windows\Lively Craft Launcher.exe
```
