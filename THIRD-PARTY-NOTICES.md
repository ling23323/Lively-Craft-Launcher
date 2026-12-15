# 第三方声明、来源与许可证

## 本项目许可证

Lively Craft Launcher 以 **GNU General Public License v3.0（GPL-3.0-only）** 发布，
完整许可证文本见根目录 [LICENSE](LICENSE)。发布产物的文件属性中带有
`GPL-3.0-only` 与非官方声明（见 `wpf/LivelyCraft.csproj` 的 `PackageLicenseExpression` / `Copyright`）。

本项目是**独立实现的第三方启动器**：除下文明确的"参考项目"外，仓库内源码均为本项目作者编写。
参考实现只用于功能对照与协议行为核对，**不参与构建、不进入发布产物、不随本项目分发**。

## 参考实现（不参与构建与分发）

工作区根目录下的 `1/` 文件夹保存了本地参考用的其它启动器源码 / 程序。它已加入 `.gitignore`，
不会被提交，也不会被打包进发布产物。使用这些参考实现时是本项目自己按公开协议与功能对照重写的代码。

| 项目 | 来源 | 许可证 | 本项目使用方式 |
| --- | --- | --- | --- |
| **BlockHelm Launcher** | <https://github.com/zqq-699/BlockHelm-Launcher> | GPL-3.0 | 仅功能与交互对照（自 0.4.0 起的路线图对标）。其源码结构与代码未复制到本项目。许可证同为 GPL-3.0，兼容。 |
| **Axolotl Launcher** | <https://github.com/Axolotl-Launcher/Axolotl> | GPL-3.0-only（桌面端） | 仅用于核对 Minecraft / Modrinth / 微软登录等**公开协议行为**（如设备码端点、`--quickPlaySingleplayer` 参数、资源索引格式）。其代码、UI、图标、翻译与品牌资源均未复制。 |
| **LCML** | <https://github.com/LRCZCM/LCML-release> | **无开源许可证**（发布仓库仅含程序与使用条款，条款禁止未经许可的修改后分发与冒名分发） | **只做黑盒功能对照，绝不复制其代码、资源、文案或程序**。其 `lang/*.properties`、`licenses/` 等文件均未被本项目使用。 |

> 说明：如果将来确实移植 / 改写了某个 GPL-3.0 参考项目的代码，会在对应源文件头部与本文件、
> `CHANGELOG.md` 中注明来源与原作者，并继续以 GPL-3.0 发布；对无许可证的 LCML 不会发生这种情况。

### Axolotl 仓库中的受限内容（明确不使用）

Axolotl 的 `COPYING.md` 说明其包含以下非 GPL 内容，本项目**没有**引用其中任何一项：

- Plain Craft Launcher 的 `WikiEntries.txt` 快照（**PCL Limited Distribution License**，非 GPL 兼容）；
- Modrinth 的商标、Logo、封面图等受限品牌资源；
- `LogShare-Web-UI`（MIT）与 LogShare LogAgent（需授权）相关代码。

## Minecraft 与商标声明

- 本项目是**独立开发的第三方启动器**，不是 Minecraft 官方产品，
  与 Mojang Studios、Microsoft 或其关联公司**没有隶属、赞助、认可或背书关系**。
- Minecraft、Mojang、Microsoft 及相关名称 / 图标是其各自所有者的商标或注册商标。
- 使用本启动器需要用户自行拥有合法的 Minecraft: Java Edition 副本；请支持正版。
- 本项目不包含任何 Minecraft 游戏本体、资源或付费内容；客户端文件由 Mojang 官方服务器下载。
- 游戏进程使用的账户令牌来自用户自己的微软 / 第三方账户登录，启动器只在本机使用，不做上传。

## 账户、EULA 与用户授权

- **Minecraft EULA**：一键开服会写 `eula.txt`，这代表用户接受 Minecraft 最终用户许可协议
  （<https://aka.ms/MinecraftEULA>）。启动器**默认不写 EULA**，必须由用户在「游戏 → 开服」中
  勾选「我已阅读并同意 EULA」后才会写入；未勾选时返回可读提示，不会代表用户同意。
- **微软登录**：使用 Microsoft Entra ID 的 OAuth 2.0 设备码流程（`consumers` 租户、`XboxLive.signin` 作用域）。
  - 启动器**不内置**任何第三方 Azure 应用 ID；用户需在 Microsoft Entra 注册自己的应用（公共客户端、无需密钥），
    并在「设置 → 账户 → 微软应用 ID」填写该 GUID。2023 年 5 月后创建的应用还需按 Microsoft 要求
    通过 <https://aka.ms/mce-reviewappid> 申请 Minecraft API 访问权限。
  - 登录令牌保存于本机数据目录的 `auth.json`，使用 Windows DPAPI（当前用户）加密；
    刷新令牌仅用于本机自动续期，不会发送给本项目或任何第三方。
- **第三方 Yggdrasil**：认证服务器地址由用户自行填写；启动器要求 `https://`
  （仅 localhost / 127.0.0.1 允许明文 HTTP 并给出警告），密码只发往该服务器。
- **CurseForge**：使用官方 v1 API，需要用户自己申请并填写 API Key（保存在本机 `launcher.json`）。
  作者禁止第三方分发的文件会被跳过并提示用户到网页手动下载，启动器不会伪造下载链接绕过限制。
- **Modrinth**：遵循 Modrinth API 规范，请求带有标识启动器名称与版本的 `User-Agent`。

## 第三方服务与内容源

使用本启动器即表示同意以下第三方服务各自的服务条款与隐私政策：

| 服务 | 用途 | 说明 |
| --- | --- | --- |
| Mojang / Piston Meta / Piston Data | 版本清单、版本 JSON、客户端与资源文件 | 官方地址，可回退 BMCLAPI 镜像；请求带 `User-Agent` |
| BMCLAPI（bmclapi2.bangbang93.com） | 国内镜像加速 | 由社区维护，非本项目所有 |
| Modrinth API | 模组 / 整合包 / 资源包 / 光影 / 数据包搜索与下载 | 遵循 Modrinth API 使用规范 |
| CurseForge API | 同上的 CurseForge 来源 | 需要用户自行申请 API Key，本项目不内置任何 Key |
| Eclipse Adoptium | 下载 Java 运行时 | 用于「下载 Java」功能 |
| Fabric / Quilt meta | 加载器版本配置 | 官方元数据接口 |
| MinecraftForge / NeoForged Maven | Forge / NeoForge 安装器 | 官方安装器，需本机 Java |
| Microsoft 账户服务 | 正版登录（设备码流程） | 令牌仅保存在本机，DPAPI 加密 |
| LittleSkin 等 Yggdrasil 服务 | 第三方认证 | 由用户自行填写认证服务器 |

- 所有账户令牌、API Key 均保存在**本机数据目录**，不会上传到本项目。
- 社区资源（模组、整合包、皮肤等）的版权归其作者所有，下载与使用请遵守对应项目的许可与分发规则。

## 第三方代码与资源

- 运行时仅依赖 **.NET 10 / WPF（BCL）**，**没有引入任何 NuGet 第三方包**；保持单文件约 1 MB 的轻量化体积。
- 图标、UI 截图与生成资源均为本项目自制。

## 图像资源

- 内置默认头像皮肤（Steve / Alex）为 Minecraft 官方默认皮肤纹理，版权归 Mojang Studios；仅用于离线账户的默认头像显示。
- `wpf/Assets/version-icons/` 下的加载器图标（grass / fabric / legacyfabric / forge / neoforge / quilt / optifine）取自 HMCL（GPL-3.0，https://github.com/HMCL-dev/HMCL），本项目同样以 GPL-3.0 发布，符合其许可证；错误版本红石块图标由用户提供素材并经过去黑底、透明化处理，仅用于标识损坏版本；Minecraft 相关素材版权归 Mojang Studios。
## 数据与隐私

- 启动器数据默认写在便携目录 `data/`（不可写时回退 `%APPDATA%\LivelyCraftLauncher`），
  包含 `launcher.json`（设置 / 实例 / 账户信息）、`auth.json`（DPAPI 加密令牌）、`logs/` 与缓存。
- 本项目**不收集任何遥测、统计或用户数据**，不包含广告、推广或后台常驻服务。

## 免责声明

本程序按 GPL-3.0 第 15、16 条**不提供任何担保**。使用本程序造成的账号、数据、游戏文件或第三方服务问题，
由使用者自行承担；请定期备份重要存档与配置。
