/* ============================================================
   Lively Craft Launcher · 共享类型定义
   渲染进程与主进程共用；IPC 通道的参数/返回值均以此为契约。
   ============================================================ */

export type LoaderType = 'vanilla' | 'fabric' | 'forge' | 'neoforge' | 'quilt' | 'optifine';

export type InstanceStatus = 'ready' | 'installing' | 'broken';

export interface Instance {
  id: string;
  name: string;
  /** Minecraft 版本，例如 1.21.4 / 26.2 */
  version: string;
  loader: LoaderType;
  loaderVersion?: string;
  /** public 下的图片路径，或 data URL */
  icon?: string;
  accent?: string;
  description?: string;
  /** 毫秒时间戳 */
  lastPlayed?: number;
  /** 累计游玩分钟数 */
  playTime: number;
  modCount: number;
  createdAt: number;
  javaPath?: string;
  memoryMb?: number;
  favorite?: boolean;
  status: InstanceStatus;
  /** 实例目录（绝对路径，主进程填充；预览环境为虚拟路径） */
  path: string;
  /** 最近一次启动是否崩溃 */
  lastCrash?: { at: number; reason: string; reportId: string };
}

export type AccountType = 'offline' | 'microsoft' | 'thirdparty';

export interface Account {
  id: string;
  type: AccountType;
  name: string;
  uuid: string;
  /** 皮肤贴图地址（本地文件或 data URL） */
  skinUrl?: string;
  /** 头像缓存地址 */
  avatarUrl?: string;
  /** 披风 */
  capeUrl?: string;
  skinModel?: 'classic' | 'slim';
  thirdParty?: {
    apiBase: string;
    authlibUrl?: string;
    serverName?: string;
  };
  /** 令牌过期时间（毫秒） */
  expiresAt?: number;
  /** 访问令牌：仅主进程使用，渲染进程不读取 */
  accessToken?: string;
  favorite?: boolean;
  lastUsed?: number;
  /** 是否需要重新登录 */
  needsLogin?: boolean;
}

export type SkinSource = 'local' | 'imported' | 'official' | 'market';

export interface SkinRecord {
  id: string;
  name: string;
  source: SkinSource;
  model: 'classic' | 'slim';
  /** 64x32 / 64x64 皮肤贴图的 data URL 或本地路径 */
  texture: string;
  /** 3 帧头像预览（data URL） */
  head?: string;
  cape?: string;
  accountId?: string;
  addedAt: number;
  width?: number;
  height?: number;
  favorite?: boolean;
}

export interface ServerEntry {
  id: string;
  name: string;
  address: string;
  port?: number;
  icon?: string;
  motd?: string;
  motdHtml?: string;
  version?: string;
  playersOnline?: number;
  playersMax?: number;
  ping?: number;
  status: 'online' | 'offline' | 'unknown' | 'checking';
  favorite?: boolean;
  /** 需要 authlib-injector 的服务器 */
  authlibUrl?: string;
  /** 一键进入时使用的实例 */
  instanceId?: string;
  addedAt: number;
  lastJoined?: number;
}

export type ResourceKind = 'mod' | 'resourcepack' | 'shader' | 'world' | 'modpack';

export interface ResourceItem {
  id: string;
  kind: ResourceKind;
  name: string;
  slug: string;
  description: string;
  /** 来源：modrinth / curseforge / 本地 */
  source: 'modrinth' | 'curseforge' | 'local';
  icon?: string;
  downloads?: number;
  follows?: number;
  categories?: string[];
  loaders?: string[];
  gameVersions?: string[];
  author?: string;
  updatedAt?: number;
  /** 本地已安装时的大小 / 文件名 */
  fileName?: string;
  /** 目标版本号（依赖安装时显示） */
  version?: string;
  enabled?: boolean;
  size?: number;
  /** 前置依赖 */
  dependencies?: { id: string; name: string; version?: string; installed?: boolean }[];
}

export interface SaveWorld {
  id: string;
  name: string;
  version: string;
  icon?: string;
  lastPlayed?: number;
  size: number;
  gameMode?: string;
  hardcore?: boolean;
}

export interface BackupItem {
  id: string;
  name: string;
  createdAt: number;
  size: number;
  note?: string;
  /** 备份文件绝对路径（主进程使用） */
  file?: string;
}

export interface NewsItem {
  id: string;
  title: string;
  category: string;
  summary: string;
  date: string;
  image?: string;
  url?: string;
  pinned?: boolean;
}

export type DownloadSource = 'official' | 'bmclapi' | 'mirror';

export interface Settings {
  theme: 'dark' | 'light' | 'system';
  language: 'zh-CN' | 'en-US';
  /* 启动 */
  memoryMb: number;
  autoMemory: boolean;
  javaPath: string;
  jvmArgs: string;
  gameArgs: string;
  windowWidth: number;
  windowHeight: number;
  fullscreen: boolean;
  /* 下载 */
  downloadSource: DownloadSource;
  maxConcurrent: number;
  verifyFiles: boolean;
  /* 账户 */
  msClientId: string;
  /* 行为 */
  closeAfterLaunch: boolean;
  autoUpdate: boolean;
  showSnapshots: boolean;
  crashAnalysis: boolean;
  /* 路径 */
  gameDir: string;
}

export interface InstanceProfile {
  instanceId: string;
  fov: number;
  sensitivity: number;
  renderDistance: number;
  simulationDistance: number;
  maxFramerate: number;
  graphics: string;
  guiScale: string;
  viewBobbing: boolean;
  autoJump: boolean;
  gamma: number;
  fullscreen: boolean;
  keybinds: Record<string, string>;
  resourcePacks: string[];
  /** 原始 options.txt 键值 */
  raw: Record<string, string>;
}

export interface JavaRuntime {
  path: string;
  version: string;
  major: number;
  vendor: string;
  arch: 'x64' | 'x86' | 'arm64';
  source: 'auto' | 'manual' | 'bundled';
  supported: boolean;
}

export interface LaunchStage {
  stage:
    | 'idle'
    | 'checking'
    | 'downloading'
    | 'verifying'
    | 'extracting'
    | 'launching'
    | 'running'
    | 'exited'
    | 'failed';
  detail: string;
  percent?: number;
  /** 字节/秒 */
  speed?: number;
  /** 当前任务文件数 */
  current?: number;
  total?: number;
}

export interface LaunchOptions {
  instanceId: string;
  accountId: string;
  serverAddress?: string;
  quickPlayWorld?: string;
}

export interface LaunchResult {
  ok: boolean;
  pid?: number;
  error?: string;
  needsJava?: { required: number; found: number; javaPath?: string };
  crashReportId?: string;
}

export type CrashKind =
  | 'missing-dependency'
  | 'java-version'
  | 'memory'
  | 'mod-conflict'
  | 'optifine'
  | 'graphics-driver'
  | 'unknown';

export interface CrashSection {
  label: string;
  text: string;
  tone?: 'danger' | 'warn' | 'muted';
}

export interface CrashReport {
  id: string;
  instanceId: string;
  createdAt: number;
  title: string;
  kind: CrashKind;
  summary: string;
  sections: CrashSection[];
  suggestions: string[];
  rawLogPath?: string;
  exitCode?: number;
}

export interface TaskProgress {
  id: string;
  title: string;
  subtitle?: string;
  percent: number;
  speed?: number;
  status: 'queued' | 'running' | 'done' | 'failed' | 'paused';
  downloaded?: number;
  total?: number;
}

export interface ModpackResult {
  id: string;
  name: string;
  source: 'modrinth' | 'curseforge';
  icon?: string;
  description: string;
  downloads?: number;
  gameVersions: string[];
  loaders: string[];
  version?: string;
}

export interface NewsFeed {
  items: NewsItem[];
  updatedAt: number;
}

export interface PlayStats {
  totalMinutes: number;
  weekMinutes: number;
  launches: number;
  lastLaunch?: number;
  /** 7 天每天的分钟数，从周一开始 */
  daily: number[];
}

export interface AppBootstrap {
  version: string;
  platform: string;
  dataDir: string;
  instances: Instance[];
  accounts: Account[];
  activeInstanceId?: string;
  activeAccountId?: string;
  servers: ServerEntry[];
  skins: SkinRecord[];
  settings: Settings;
  news: NewsItem[];
  stats: PlayStats;
  javaRuntimes: JavaRuntime[];
  permissions: { notify: boolean };
}

/** preload 暴露给渲染进程的接口 */
export interface LclApi {
  bootstrap(): Promise<AppBootstrap>;
  window: {
    minimize(): void;
    toggleMaximize(): void;
    close(): void;
    isMaximized(): Promise<boolean>;
    onMaximizeChange(cb: (max: boolean) => void): () => void;
  };
  shell: {
    openExternal(url: string): Promise<void>;
    openPath(path: string): Promise<void>;
    showItemInFolder(path: string): Promise<void>;
    pickFolder(): Promise<string | null>;
    pickFiles(filters?: { name: string; extensions: string[] }[]): Promise<string[] | null>;
  };
  instances: {
    create(input: { name: string; version: string; loader: LoaderType; loaderVersion?: string; icon?: string }): Promise<Instance>;
    remove(id: string): Promise<void>;
    update(id: string, patch: Partial<Instance>): Promise<Instance>;
    duplicate(id: string): Promise<Instance>;
    scanMods(id: string): Promise<ResourceItem[]>;
    toggleMod(id: string, fileName: string, enabled: boolean): Promise<void>;
    removeMod(id: string, fileName: string): Promise<void>;
    importMods(id: string): Promise<number>;
    browse(id: string, kind: 'resourcepack' | 'shader' | 'saves' | 'screenshots'): Promise<ResourceItem[] | SaveWorld[]>;
    backup(id: string, note?: string): Promise<BackupItem>;
    backups(id: string): Promise<BackupItem[]>;
    restoreBackup(id: string, backupId: string): Promise<void>;
    openFolder(id: string, sub?: string): Promise<void>;
  };
  versions: {
    list(type: 'release' | 'snapshot' | 'all'): Promise<{ id: string; type: string; releaseTime: string }[]>;
    loaders(version: string): Promise<{ type: LoaderType; versions: string[] }[]>;
  };
  launcher: {
    launch(opts: LaunchOptions): Promise<LaunchResult>;
    kill(): Promise<void>;
    onStage(cb: (stage: LaunchStage) => void): () => void;
    onLog(cb: (line: string, stream: 'stdout' | 'stderr') => void): () => void;
    onExit(cb: (code: number | null) => void): () => void;
  };
  accounts: {
    addOffline(name: string): Promise<Account>;
    beginMicrosoft(clientId?: string): Promise<{ userCode: string; verificationUri: string; expiresIn: number; deviceCode: string }>;
    completeMicrosoft(deviceCode: string): Promise<Account>;
    addThirdParty(input: { apiBase: string; username: string; password: string }): Promise<Account>;
    refresh(id: string): Promise<Account>;
    remove(id: string): Promise<void>;
    setActive(id: string): Promise<void>;
    uploadSkin(id: string, file: string, model: 'classic' | 'slim'): Promise<Account>;
    listSkins(): Promise<SkinRecord[]>;
    importSkin(file: string): Promise<SkinRecord>;
    applySkin(accountId: string, skinId: string): Promise<Account>;
    removeSkin(skinId: string): Promise<void>;
  };
  servers: {
    list(): Promise<ServerEntry[]>;
    add(input: { name: string; address: string; instanceId?: string }): Promise<ServerEntry>;
    remove(id: string): Promise<void>;
    update(id: string, patch: Partial<ServerEntry>): Promise<ServerEntry>;
    ping(id: string): Promise<ServerEntry>;
    pingAll(): Promise<ServerEntry[]>;
    join(id: string): Promise<LaunchResult>;
  };
  resources: {
    search(query: { kind: ResourceKind; q: string; gameVersion?: string; loader?: string; offset?: number }): Promise<{ items: ResourceItem[]; total: number }>;
    install(item: { id: string; kind: ResourceKind; instanceId: string; source?: string }): Promise<{ ok: boolean; installed: string[]; missingDeps?: ResourceItem[] }>;
    checkDependencies(item: { id: string; kind: ResourceKind; instanceId: string; source?: string }): Promise<{ item: ResourceItem; missing: ResourceItem[] }>;
  };
  modpacks: {
    search(q: string, source?: 'modrinth' | 'curseforge'): Promise<ModpackResult[]>;
    install(input: { id: string; source: 'modrinth' | 'curseforge'; name: string; mode: 'instance' | 'server' | 'save' }): Promise<{ ok: boolean; instanceId?: string; serverPath?: string }>;
    deployServer(input: { instanceId: string; port: number; eula: boolean }): Promise<{ ok: boolean; path: string }>;
    serverStatus(input: { instanceId: string }): Promise<{ running: boolean; pid?: number; log: string[] }>;
    serverAction(input: { instanceId: string; action: 'start' | 'stop' | 'kill' }): Promise<void>;
    onServerLog(cb: (line: string) => void): () => void;
  };
  java: {
    detect(): Promise<JavaRuntime[]>;
    add(path: string): Promise<JavaRuntime>;
  };
  crash: {
    report(input: { instanceId: string; exitCode: number | null; logTail?: string[]; kind?: string }): Promise<CrashReport | null>;
    list(instanceId?: string): Promise<CrashReport[]>;
    export(reportId: string): Promise<string>;
  };
  config: {
    getProfile(instanceId: string): Promise<Record<string, unknown>>;
    saveProfile(instanceId: string, patch: Record<string, unknown>): Promise<void>;
    syncTo(instanceIds: string[]): Promise<number>;
  };
  settings: {
    get(): Promise<Settings>;
    save(patch: Partial<Settings>): Promise<Settings>;
  };
  app: {
    version(): Promise<string>;
    checkUpdate(): Promise<{ latest: string; url: string } | null>;
    stats(): Promise<PlayStats>;
    notify(title: string, body: string): Promise<void>;
  };
  tasks: {
    list(): Promise<TaskProgress[]>;
    onUpdate(cb: (t: TaskProgress) => void): () => void;
  };
}
