namespace LivelyCraft.Models;

/// <summary>
/// 用户自定义外观预设：保存创建时的整套外观（主题 / 强调色 / 面板 / 背景），
/// 点一下即可整体还原；外观卡片里的「+ 自定义」写入这个结构。
/// </summary>
public sealed class AppearancePresetData
{
    /// <summary>稳定 Id（GUID），用于定位 / 删除 / 标记当前生效的自定义外观。</summary>
    public string Id { get; set; } = "";
    /// <summary>用户起的名字（同一份配置里不区分大小写地唯一）。</summary>
    public string Name { get; set; } = "";
    /// <summary>浅色 / 深色（保存时已经解析过「跟随系统」）。</summary>
    public string Theme { get; set; } = "light";
    /// <summary>强调色 key：pink / blue / green / purple / orange / red。</summary>
    public string AccentColor { get; set; } = "pink";
    /// <summary>面板色调 key：空串跟随预设 / 主题；field / dusk / night 表示具体色调。</summary>
    public string PanelColor { get; set; } = "";
    /// <summary>背景类型：theme / color / image。</summary>
    public string BackgroundMode { get; set; } = "theme";
    /// <summary>纯色背景色（#RRGGBB）。</summary>
    public string BackgroundColor { get; set; } = "";
    /// <summary>背景图片路径（BackgroundMode=image 时使用）。</summary>
    public string BackgroundImagePath { get; set; } = "";
    public double PanelOpacity { get; set; } = 0.65;
    public double BackgroundBlur { get; set; } = 4;
    public double BackgroundDim { get; set; } = 0;
}

public sealed class Settings
{
    /// <summary>主题：light / dark / system（跟随系统）。</summary>
    public string Theme { get; set; } = "light";
    /// <summary>强调色：pink / blue / green / purple / orange / red。</summary>
    public string AccentColor { get; set; } = "pink";
    /// <summary>自定义背景图路径（留空使用纯白 / 纯黑背景）。</summary>
    public string BackgroundImagePath { get; set; } = "";
    /// <summary>背景类型：theme（跟随主题）/ color（纯色）/ image（自定义图片）。</summary>
    public string BackgroundMode { get; set; } = "theme";
    /// <summary>自定义背景色（#RRGGBB），BackgroundMode=color 时生效。</summary>
    public string BackgroundColor { get; set; } = "";

    // ---------- 外观（风格 / 预设 / 面板 / 背景效果） ----------
    /// <summary>界面风格：glass（液态玻璃，默认，与默认预设一致）/ flat（扁平，不透明卡片）。</summary>
    public string UiStyle { get; set; } = "glass";
    /// <summary>外观预设：fresh（默认）/ field（原野）/ dusk（暮色）/ night（夜幕）/ none（自定义）。</summary>
    public string AppearancePreset { get; set; } = "fresh";
    /// <summary>面板色调：空串表示跟随预设 / 主题，可选 field（青绿）/ dusk（暖杏）/ night（靛蓝）。</summary>
    public string PanelColor { get; set; } = "";
    /// <summary>面板不透明度（0.35–1.0，越大越不透明）；液态玻璃下作用于玻璃面板与背景蒙层。</summary>
    public double PanelOpacity { get; set; } = 0.65;
    /// <summary>背景图模糊半径（0–24，0 表示不模糊）。</summary>
    public double BackgroundBlur { get; set; } = 4;
    /// <summary>背景图压暗程度（0–0.8，0 表示不压暗）。</summary>
    public double BackgroundDim { get; set; } = 0;
    /// <summary>自定义外观预设列表（外观卡片里的「+ 自定义」写入，点卡片整体还原）。</summary>
    public List<AppearancePresetData> CustomAppearancePresets { get; set; } = new();
    /// <summary>当前生效的自定义外观预设 Id；空串表示没有套用自定义外观。</summary>
    public string ActiveCustomPresetId { get; set; } = "";

    public int MemoryMb { get; set; } = 4096;
    public bool AutoMemory { get; set; } = true;
    public string JavaPath { get; set; } = "";
    /// <summary>联机隧道程序路径（陶瓦等），保存后下次不再提示下载。</summary>
    public string TunnelExe { get; set; } = "";
    public string TunnelArgs { get; set; } = "";
    public string TunnelMethod { get; set; } = "terracotta";
    /// <summary>JVM 参数预设：默认 / G1（低延迟）/ ZGC（大内存）/ 兼容旧版。</summary>
    public string JvmPreset { get; set; } = "默认";
    public string JvmArgs { get; set; } = "-XX:+UseG1GC -XX:+UnlockExperimentalVMOptions -XX:G1NewSizePercent=20";
    public string GameArgs { get; set; } = "";
    // 下载源：official / bmclapi / auto（优先官方，失败后自动换镜像）
    public string DownloadSource { get; set; } = "auto";
    public int MaxConcurrent { get; set; } = 32;
    public bool VerifyFiles { get; set; } = true;

    /// <summary>退出游戏后自动备份该版本（存档 + 配置 + 模组）一次。</summary>
    public bool AutoBackupOnExit { get; set; }

    /// <summary>自动备份保留份数（超出后删除最旧的自动备份，手动备份不受影响）。</summary>
    public int AutoBackupKeep { get; set; } = 3;

    // ---------- 启动选项 ----------
    /// <summary>新建版本时的默认版本隔离：全部隔离 / 不隔离 / 按需隔离。</summary>
    public string VersionIsolation { get; set; } = "全部隔离";
    /// <summary>自定义信息（显示在启动器标题栏 / 日志里的个性化文字）。</summary>
    public string CustomInfo { get; set; } = "";
    /// <summary>关闭主窗口时最小化到系统托盘（而不是退出启动器）。</summary>
    public bool CloseToTray { get; set; }

    /// <summary>启动器行为：启动后保持不变 / 启动后隐藏 / 启动后退出。</summary>
    public string LauncherVisibility { get; set; } = "启动后保持不变";
    /// <summary>游戏进程优先级：低 / 中（平衡）/ 高。</summary>
    public string ProcessPriority { get; set; } = "中（平衡）";
    /// <summary>游戏窗口大小：默认 / 1280x720 / 1920x1080 / 全屏。</summary>
    public string GameWindowSize { get; set; } = "默认";

    // ---------- 下载 ----------
    /// <summary>文件下载源：优先官方，慢时换镜像 / 仅官方 / 仅镜像。</summary>
    public string FileDownloadSource { get; set; } = "优先官方，慢时换镜像";
    /// <summary>版本列表源：同文件下载源的三种选择。</summary>
    public string VersionListSource { get; set; } = "优先官方，慢时换镜像";
    /// <summary>下载限速（KB/s），0 表示不限速。</summary>
    public int SpeedLimitKb { get; set; }

    // ---------- 社区资源 ----------
    /// <summary>CurseForge API Key（官方 v1 API 需要，保存后资源页可选择 CurseForge 来源）。</summary>
    public string CurseForgeApiKey { get; set; } = "";
    /// <summary>资源页默认平台：全部 / Modrinth / CurseForge。</summary>
    public string ResourcePlatform { get; set; } = "全部";
    /// <summary>打开版本时自动检查模组更新（每天最多一次）；默认关闭，开启前会提示潜在模组冲突风险。</summary>
    public bool AutoCheckModUpdates { get; set; }
    /// <summary>用户是否明确开启过自动检查模组更新（用于把旧默认值迁移为关闭）。</summary>
    public bool AutoCheckModUpdatesConfigured { get; set; }
    /// <summary>模组更新通道：仅正式版 / 含测试版 / 全部。</summary>
    public string ModUpdateChannel { get; set; } = "仅正式版";
    /// <summary>上次自动检查模组更新的 Unix 毫秒时间戳（0 表示从未检查）。</summary>
    public long LastModUpdateCheck { get; set; }

    // ---------- 网络 ----------
    /// <summary>网络代理：跟随系统 / 不使用 / HTTP 代理。</summary>
    public string ProxyMode { get; set; } = "跟随系统";
    /// <summary>HTTP 代理地址（如 http://127.0.0.1:7890），ProxyMode=HTTP 代理 时生效。</summary>
    public string ProxyUrl { get; set; } = "";
    public string MsClientId { get; set; } = "b605d958-24c8-439b-aad7-88b0cefcf3c4";
    public bool CloseAfterLaunch { get; set; }
    public bool ShowSnapshots { get; set; } = true;
    /// <summary>游戏异常退出时自动弹出崩溃分析窗口（可在 设置 → 启动 关闭）。</summary>
    public bool CrashAnalysis { get; set; } = true;
    /// <summary>
    /// 主游戏目录（.minecraft）。保留这个字段以兼容旧配置与其它页面（下载安装 / 主页 / 版本等），
    /// 同时它就是版本页「游戏目录」下拉里当前选中的那一项。
    /// </summary>
    public string GameDir { get; set; } = "";

    /// <summary>
    /// 已添加的全部游戏目录（可以有多个 .minecraft）。首次读取时若为空会自动补上主目录，
    /// 所以旧配置不需要迁移；主目录始终也在列表里。
    /// </summary>
    public List<string> GameDirs { get; set; } = new();

    public int WindowWidth { get; set; } = 1440;
    public int WindowHeight { get; set; } = 900;

    // ---------- 版本自动检测 ----------
    /// <summary>
    /// 是否已经自动检测并处理过官方 Minecraft 路径（%APPDATA%\.minecraft）。
    /// 检测到可用版本并自动添加版本（或该路径已有版本）时置为 true；
    /// 之后即使用户删除了该版本也不会再自动添加。
    /// </summary>
    public bool AutoDetectedMinecraft { get; set; }

    /// <summary>版本列表里是否需要显示「修复」按钮（只对状态为需要修复的版本显示）。</summary>
    public bool ShowInstanceRepair { get; set; } = true;

    // ---------- 侧栏 / 游戏页入口 ----------
    /// <summary>
    /// 「游戏」分组里单人存档 / 服务器列表 / 联机的页面入口开关。
    /// 字段名沿用旧名（ShowHome*），实际控制的是游戏页入口，不再代表主页模块；
    /// 主页内容由下方 HomeShow* 字段单独控制。
    /// </summary>
    public bool ShowHomeSaves { get; set; } = true;
    public bool ShowHomeServers { get; set; } = true;
    public bool ShowHomeJoin { get; set; } = true;

    // ---------- 主页（设置 → 外观 → 主页与动效） ----------
    /// <summary>主页问候语；显示为「问候语，账户名」。留空表示主页不显示问候语。</summary>
    public string HomeGreeting { get; set; } = "你好";
    /// <summary>主页 Hero 启动区（当前版本信息 + 启动按钮）开关；由旧版「当前版本」「启动游戏」两个开关合并而来。</summary>
    public bool HomeShowHero { get; set; } = true;
    /// <summary>旧版主页「当前版本」「启动游戏」两个开关是否已经合并迁移到 <see cref="HomeShowHero"/>。</summary>
    public bool HomeHeroMigrated { get; set; }
    /// <summary>主页是否显示统计条（总游玩时长 / 本周游玩 / 启动次数 / 已安装版本）。</summary>
    public bool HomeShowStats { get; set; } = true;
    /// <summary>主页是否显示「最近打开的单人游戏」卡片。</summary>
    public bool HomeShowRecentSaves { get; set; } = true;
    /// <summary>主页是否显示「最近服务器」卡片。</summary>
    public bool HomeShowRecentServers { get; set; } = true;
    /// <summary>主页是否显示「最近版本」卡片。</summary>
    public bool HomeShowRecentInstances { get; set; } = true;
    /// <summary>最近存档最多显示条数（只接受 3 / 4 / 6 / 8，默认 4）。</summary>
    public int HomeRecentSavesLimit { get; set; } = 4;
    /// <summary>最近服务器最多显示条数（只接受 3 / 4 / 6 / 8，默认 4）。</summary>
    public int HomeRecentServersLimit { get; set; } = 4;
    /// <summary>旧版主页「当前版本」开关；已并入 <see cref="HomeShowHero"/>，仅保留用于旧配置迁移。</summary>
    public bool HomeShowCurrentInstance { get; set; } = true;
    /// <summary>旧版主页「启动游戏」开关；已并入 <see cref="HomeShowHero"/>，仅保留用于旧配置迁移。</summary>
    public bool HomeShowLaunchCard { get; set; } = true;

    /// <summary>
    /// 旧版主页把 Hero 拆成「当前版本」「启动游戏」两个开关，新版合并为单一的「Hero 启动区」。
    /// 首次迁移时只要旧开关任一被关闭过，就把合并后的 Hero 也保持关闭（避免升级后已隐藏的 Hero 又冒出来）；
    /// 返回 true 表示本次发生了迁移，调用方需要保存配置。
    /// </summary>
    public bool MigrateHomeHeroSwitch()
    {
        if (HomeHeroMigrated) return false;
        if (!HomeShowCurrentInstance || !HomeShowLaunchCard) HomeShowHero = false;
        // 旧开关与新开关对齐，避免旧配置 / 降级读取时两边状态不一致。
        HomeShowCurrentInstance = HomeShowHero;
        HomeShowLaunchCard = HomeShowHero;
        HomeHeroMigrated = true;
        return true;
    }

    // ---------- 界面动画 ----------
    /// <summary>是否启用界面切换 / 页面入场动画。</summary>
    public bool AnimationsEnabled { get; set; } = true;
    /// <summary>动画速度：快 / 正常 / 慢。</summary>
    public string AnimationSpeed { get; set; } = "正常";
    /// <summary>启动器自更新清单地址（JSON：version / url / sha256 / notes）；留空则不自检更新。</summary>
    public string UpdateManifestUrl { get; set; } = "";

    /// <summary>游戏配置保存时是否自动同步系统语言（默认开启）。</summary>
    public bool SyncGameLanguage { get; set; } = true;

    /// <summary>是否已阅读并同意首次启动的用户协议与免责声明。</summary>
    public bool AgreementAccepted { get; set; }

    // ---------- 功能隐藏 ----------
    /// <summary>隐藏侧栏导航中的某些入口（「主页」与「设置」始终显示）。</summary>
    public bool HideNavInstances { get; set; }
    public bool HideNavDownload { get; set; }
    public bool HideNavAccounts { get; set; }
}

public sealed class Instance
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Loader { get; set; } = "vanilla";
    public string? LoaderVersion { get; set; }
    public string? IconPath { get; set; }
    public string? Description { get; set; }
    public int PlayTime { get; set; }
    public int ModCount { get; set; }
    public long CreatedAt { get; set; } = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    public long? LastPlayed { get; set; }
    public bool Favorite { get; set; }
    public string Status { get; set; } = "ready";
    public string Path { get; set; } = "";
    public int? MemoryMb { get; set; }
    public string? LastCrash { get; set; }

    // ---------- 版本独立设置（版本页「版本设置」中保存） ----------
    /// <summary>本版本使用的 Java 路径；留空表示自动选择。</summary>
    public string JavaPath { get; set; } = "";

    /// <summary>本版本追加的 JVM 参数；留空表示跟随全局设置。</summary>
    public string JvmArgs { get; set; } = "";

    /// <summary>本版本追加的游戏参数；留空表示跟随全局设置。</summary>
    public string GameArgs { get; set; } = "";

    /// <summary>
    /// 版本隔离：true（默认）时版本使用 &lt;游戏目录&gt;/versions/&lt;版本名&gt; 独立目录；
    /// false 时与游戏根目录共用 mods / 存档等游戏内容。
    /// </summary>
    public bool VersionIsolation { get; set; } = true;

    /// <summary>启动前执行的命令（cmd /c，工作目录为版本目录；留空不执行）。</summary>
    public string PreLaunchCommand { get; set; } = "";

    /// <summary>游戏退出后执行的命令（cmd /c，工作目录为版本目录；留空不执行）。</summary>
    public string PostExitCommand { get; set; } = "";

    // ---------- 整合包来源（用于检查更新 / 一键更新整合包，安装时写入） ----------
    /// <summary>整合包来源：modrinth / curseforge；空串表示不是从平台安装的整合包（无法自动检查更新）。</summary>
    public string ModpackSource { get; set; } = "";

    /// <summary>来源平台上的整合包项目 ID（Modrinth project id / CurseForge mod id）。</summary>
    public string ModpackProjectId { get; set; } = "";

    /// <summary>安装时使用的整合包版本 ID（Modrinth version id / CurseForge file id），用于判断是否已是最新。</summary>
    public string ModpackVersionId { get; set; } = "";

    /// <summary>安装时使用的整合包版本名（版本号 / 文件名，仅用于界面显示）。</summary>
    public string ModpackVersionName { get; set; } = "";

    /// <summary>是否记录了可用的整合包来源（能自动检查更新）。</summary>
    public bool HasModpackSource => (ModpackSource is "modrinth" or "curseforge") && ModpackProjectId.Length > 0;
}

public sealed class Account
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Type { get; set; } = "offline";
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string? SkinPath { get; set; }
    /// <summary>披风 PNG 保存路径（仅启动器记录，上传到皮肤站时使用）。</summary>
    public string? CapePath { get; set; }
    public string? AvatarPath { get; set; }
    public string? AuthlibUrl { get; set; }
    public string? ServerName { get; set; }
    public long? LastUsed { get; set; }
    public long? ExpiresAt { get; set; }
    public bool NeedsLogin { get; set; }
}

public sealed class ServerEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; } = 25565;
    public string? Motd { get; set; }
    public string? Version { get; set; }
    /// <summary>服务器图标（data:image/png;base64,...）。</summary>
    public string? Favicon { get; set; }
    public int? PlayersOnline { get; set; }
    public int? PlayersMax { get; set; }
    public int? Ping { get; set; }
    public string Status { get; set; } = "unknown";
    public bool Favorite { get; set; }
    public string? InstanceId { get; set; }
    public string? AuthlibUrl { get; set; }
    public long AddedAt { get; set; } = DateTimeOffset.Now.ToUnixTimeMilliseconds();
}

public sealed class JavaRuntime
{
    public string Path { get; set; } = "";
    public string Version { get; set; } = "";
    public int Major { get; set; }
    public string Vendor { get; set; } = "";
    public bool Supported { get; set; } = true;

    public override string ToString() => $"Java {Major} · {Vendor} · {Version}";
}

public sealed class PlayStats
{
    public int TotalMinutes { get; set; }
    public int WeekMinutes { get; set; }
    public int Launches { get; set; }
    public long? LastLaunch { get; set; }

    /// <summary>WeekMinutes 所属周的周一本地 0 点（Unix 毫秒）。跨周后首次统计会自动清零重算。</summary>
    public long WeekStartUnix { get; set; }
}

public sealed class StoreData
{
    public Settings Settings { get; set; } = new();
    public List<Instance> Instances { get; set; } = new();
    public List<Account> Accounts { get; set; } = new();
    public List<ServerEntry> Servers { get; set; } = new();
    /// <summary>收藏的存档路径。</summary>
    public List<string> FavoriteSavePaths { get; set; } = new();
    public PlayStats Stats { get; set; } = new();
    public string? ActiveInstanceId { get; set; }
    public string? ActiveAccountId { get; set; }
    /// <summary>在「游戏 → 单人存档」里被用户隐藏的存档目录（完整路径）。</summary>
    public List<string> HiddenSaves { get; set; } = new();
}
