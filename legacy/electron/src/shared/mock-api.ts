import type {
  Account,
  AppBootstrap,
  BackupItem,
  CrashReport,
  Instance,
  LclApi,
  LaunchStage,
  ModpackResult,
  ResourceItem,
  SaveWorld,
  ServerEntry,
  Settings,
  SkinRecord,
  TaskProgress,
} from './types';
import {
  backupsFixture,
  bootstrapFixture,
  crashFixture,
  modsFixture,
  modpacksFixture,
  savesFixture,
  searchResultsFixture,
} from './fixtures';

/**
 * 浏览器预览 / 演示模式下的接口实现：
 * 与主进程 LclApi 保持完全一致的形状，所有数据保存在内存中。
 */

const sleep = (ms: number) => new Promise<void>((r) => setTimeout(r, ms));
const clone = <T,>(v: T): T => JSON.parse(JSON.stringify(v)) as T;
const uid = (p: string) => `${p}-${Math.random().toString(36).slice(2, 8)}`;

const state: AppBootstrap = clone(bootstrapFixture);

const listeners = {
  stage: new Set<(s: LaunchStage) => void>(),
  log: new Set<(line: string, stream: 'stdout' | 'stderr') => void>(),
  exit: new Set<(code: number | null) => void>(),
  task: new Set<(t: TaskProgress) => void>(),
  serverLog: new Set<(line: string) => void>(),
};

let running = false;
let launchTimer: ReturnType<typeof setTimeout>[] = [];

const tasks: TaskProgress[] = [];

function emitTask(t: TaskProgress) {
  const i = tasks.findIndex((x) => x.id === t.id);
  if (i >= 0) tasks[i] = t;
  else tasks.push(t);
  listeners.task.forEach((cb) => cb(t));
}

const versionsFixture = [
  { id: '26.3-pre2', type: 'snapshot', releaseTime: '2026-12-05T10:00:00+00:00' },
  { id: '26.2', type: 'release', releaseTime: '2026-11-18T10:00:00+00:00' },
  { id: '26.2.1', type: 'release', releaseTime: '2026-11-25T10:00:00+00:00' },
  { id: '26.1.2', type: 'release', releaseTime: '2026-09-30T10:00:00+00:00' },
  { id: '1.21.4', type: 'release', releaseTime: '2025-01-08T10:00:00+00:00' },
  { id: '1.21.1', type: 'release', releaseTime: '2024-08-08T10:00:00+00:00' },
  { id: '1.20.1', type: 'release', releaseTime: '2023-06-12T10:00:00+00:00' },
  { id: '1.19.2', type: 'release', releaseTime: '2022-08-05T10:00:00+00:00' },
  { id: '1.18.2', type: 'release', releaseTime: '2022-02-28T10:00:00+00:00' },
  { id: '1.16.5', type: 'release', releaseTime: '2021-01-14T10:00:00+00:00' },
  { id: '1.12.2', type: 'release', releaseTime: '2017-09-18T10:00:00+00:00' },
];

export const mockApi: LclApi = {
  async bootstrap() {
    await sleep(60);
    return clone(state);
  },

  window: {
    minimize() {},
    toggleMaximize() {},
    close() {},
    async isMaximized() {
      return false;
    },
    onMaximizeChange() {
      return () => {};
    },
  },

  shell: {
    async openExternal(url) {
      window.open(url, '_blank', 'noopener');
    },
    async openPath() {},
    async showItemInFolder() {},
    async pickFolder() {
      return 'D:\\Games\\LCL\\.minecraft';
    },
    async pickFiles() {
      return null;
    },
  },

  instances: {
    async create(input) {
      const inst: Instance = {
        id: uid('inst'),
        name: input.name,
        version: input.version,
        loader: input.loader,
        loaderVersion: input.loaderVersion,
        icon: input.icon ?? '/covers/vanilla.svg',
        accent: '#5b9dff',
        description: `${input.version} · ${input.loader}`,
        playTime: 0,
        modCount: 0,
        createdAt: Date.now(),
        status: 'installing',
        path: `D:\\Games\\LCL\\.minecraft\\versions\\${input.name}`,
      };
      state.instances.unshift(inst);
      emitTask({ id: inst.id, title: `安装 ${input.name}`, percent: 4, status: 'running' });
      setTimeout(() => {
        const target = state.instances.find((i) => i.id === inst.id);
        if (target) target.status = 'ready';
        emitTask({ id: inst.id, title: `安装 ${input.name}`, percent: 100, status: 'done' });
      }, 3800);
      return clone(inst);
    },
    async remove(id) {
      state.instances = state.instances.filter((i) => i.id !== id);
    },
    async update(id, patch) {
      const inst = state.instances.find((i) => i.id === id);
      if (!inst) throw new Error('实例不存在');
      Object.assign(inst, patch);
      return clone(inst);
    },
    async duplicate(id) {
      const src = state.instances.find((i) => i.id === id)!;
      const copy: Instance = { ...clone(src), id: uid('inst'), name: `${src.name} 副本`, playTime: 0, createdAt: Date.now() };
      state.instances.unshift(copy);
      return clone(copy);
    },
    async scanMods(id) {
      await sleep(120);
      return clone(modsFixture);
    },
    async toggleMod(id, fileName, enabled) {
      const item = modsFixture.find((m) => m.fileName === fileName);
      if (item) item.enabled = enabled;
    },
    async removeMod() {},
    async importMods() {
      await sleep(700);
      return 3;
    },
    async browse(_id, kind) {
      await sleep(120);
      return kind === 'saves' ? clone(savesFixture) : clone(searchResultsFixture.filter((r) => r.kind === kind));
    },
    async backup(_id, note) {
      const b: BackupItem = {
        id: uid('bk'),
        name: note ? `手动备份 · ${note}` : '手动备份',
        createdAt: Date.now(),
        size: 312_000_000,
        note,
      };
      backupsFixture.unshift(b);
      return clone(b);
    },
    async backups() {
      await sleep(100);
      return clone(backupsFixture);
    },
    async restoreBackup() {
      await sleep(900);
    },
    async openFolder() {},
  },

  versions: {
    async list(type) {
      await sleep(80);
      return clone(type === 'release' ? versionsFixture.filter((v) => v.type === 'release') : versionsFixture);
    },
    async loaders(version) {
      await sleep(80);
      return [
        { type: 'fabric' as const, versions: ['0.19.5', '0.19.3', '0.16.10', '0.15.11'] },
        { type: 'forge' as const, versions: version.startsWith('1.20') ? ['47.4.20', '47.2.0'] : ['54.1.0', '53.0.0'] },
        { type: 'neoforge' as const, versions: ['21.1.72', '21.1.80'] },
        { type: 'quilt' as const, versions: ['0.27.0'] },
        { type: 'optifine' as const, versions: ['HD U J1', 'HD U I6'] },
      ];
    },
  },

  launcher: {
    async launch(opts) {
      if (running) return { ok: false, error: '已有游戏正在运行' };
      running = true;
      launchTimer.forEach(clearTimeout);
      launchTimer = [];
      const emit = (s: LaunchStage) => listeners.stage.forEach((cb) => cb(s));
      const timeline: [number, LaunchStage][] = [
        [0, { stage: 'checking', detail: '正在检查实例文件…', percent: 2 }],
        [420, { stage: 'downloading', detail: '正在校验资源索引 assets', percent: 12, speed: 4_200_000 }],
        [1100, { stage: 'downloading', detail: '下载 libraries（17/64）', percent: 38, speed: 6_800_000, current: 17, total: 64 }],
        [1900, { stage: 'verifying', detail: '校验客户端 jar', percent: 62 }],
        [2500, { stage: 'extracting', detail: '解压 natives', percent: 78 }],
        [3000, { stage: 'launching', detail: '启动 Java 进程', percent: 92 }],
        [3500, { stage: 'running', detail: '游戏已启动', percent: 100 }],
      ];
      for (const [delay, s] of timeline) {
        launchTimer.push(setTimeout(() => emit(s), delay));
      }
      launchTimer.push(
        setTimeout(() => {
          listeners.log.forEach((cb) => {
            cb('[Render thread/INFO]: Setting user: ' + (state.accounts.find((a) => a.id === opts.accountId)?.name ?? 'Player'), 'stdout');
            cb('[Render thread/INFO]: Backend library: LWJGL version 3.3.6', 'stdout');
            cb('[Render thread/INFO]: Narrator library for x64 successfully loaded', 'stdout');
          });
          emit({ stage: 'exited', detail: '游戏已退出 · 退出码 0', percent: 100 });
          listeners.exit.forEach((cb) => cb(0));
          running = false;
        }, 12_000)
      );
      return { ok: true, pid: 21_072 };
    },
    async kill() {
      launchTimer.forEach(clearTimeout);
      launchTimer = [];
      running = false;
      listeners.exit.forEach((cb) => cb(1));
    },
    onStage(cb) {
      listeners.stage.add(cb);
      return () => listeners.stage.delete(cb);
    },
    onLog(cb) {
      listeners.log.add(cb);
      return () => listeners.log.delete(cb);
    },
    onExit(cb) {
      listeners.exit.add(cb);
      return () => listeners.exit.delete(cb);
    },
  },

  accounts: {
    async addOffline(name) {
      const acc: Account = {
        id: uid('acc'),
        type: 'offline',
        name,
        uuid: Array.from({ length: 32 }, () => '0123456789abcdef'[Math.floor(Math.random() * 16)]).join(''),
        lastUsed: Date.now(),
      };
      state.accounts.push(acc);
      return clone(acc);
    },
    async beginMicrosoft() {
      await sleep(320);
      return {
        userCode: 'K7Q2-P4MV',
        verificationUri: 'https://microsoft.com/link',
        expiresIn: 900,
        deviceCode: 'mock-device-code',
      };
    },
    async completeMicrosoft() {
      await sleep(1400);
      const acc: Account = {
        id: uid('acc'),
        type: 'microsoft',
        name: 'NewPlayer',
        uuid: Array.from({ length: 32 }, () => '0123456789abcdef'[Math.floor(Math.random() * 16)]).join(''),
        skinUrl: '/skins/steve.png',
        avatarUrl: '/skins/steve_head.png',
        lastUsed: Date.now(),
        expiresAt: Date.now() + 86_400_000,
      };
      state.accounts.push(acc);
      return clone(acc);
    },
    async addThirdParty(input) {
      await sleep(600);
      const acc: Account = {
        id: uid('acc'),
        type: 'thirdparty',
        name: input.username,
        uuid: Array.from({ length: 32 }, () => '0123456789abcdef'[Math.floor(Math.random() * 16)]).join(''),
        thirdParty: { apiBase: input.apiBase, authlibUrl: input.apiBase },
        lastUsed: Date.now(),
      };
      state.accounts.push(acc);
      return clone(acc);
    },
    async refresh(id) {
      const acc = state.accounts.find((a) => a.id === id);
      if (!acc) throw new Error('账户不存在');
      acc.needsLogin = false;
      return clone(acc);
    },
    async remove(id) {
      state.accounts = state.accounts.filter((a) => a.id !== id);
    },
    async setActive(id) {
      state.activeAccountId = id;
    },
    async uploadSkin(id) {
      const acc = state.accounts.find((a) => a.id === id)!;
      acc.skinUrl = '/skins/blockhelm.png';
      acc.avatarUrl = '/skins/blockhelm_head.png';
      return clone(acc);
    },
    async listSkins() {
      await sleep(60);
      return clone(state.skins);
    },
    async importSkin() {
      await sleep(500);
      const skin: SkinRecord = {
        id: uid('skin'),
        name: `导入的皮肤 ${state.skins.length + 1}`,
        source: 'imported',
        model: 'classic',
        texture: '/skins/pi4yer.png',
        head: '/skins/pi4yer_head.png',
        addedAt: Date.now(),
        width: 64,
        height: 64,
      };
      state.skins.unshift(skin);
      return clone(skin);
    },
    async applySkin(accountId, skinId) {
      const acc = state.accounts.find((a) => a.id === accountId);
      const skin = state.skins.find((s) => s.id === skinId);
      if (acc && skin) {
        acc.skinUrl = skin.texture;
        acc.avatarUrl = skin.head;
        acc.skinModel = skin.model;
      }
      return clone(acc!);
    },
    async removeSkin(skinId) {
      state.skins = state.skins.filter((s) => s.id !== skinId);
    },
  },

  servers: {
    async list() {
      await sleep(60);
      return clone(state.servers);
    },
    async add(input) {
      const [host, portStr] = input.address.split(':');
      const srv: ServerEntry = {
        id: uid('srv'),
        name: input.name || host,
        address: host,
        port: portStr ? Number(portStr) : undefined,
        status: 'checking',
        addedAt: Date.now(),
        instanceId: input.instanceId,
      };
      state.servers.unshift(srv);
      return clone(srv);
    },
    async remove(id) {
      state.servers = state.servers.filter((s) => s.id !== id);
    },
    async update(id, patch) {
      const s = state.servers.find((x) => x.id === id)!;
      Object.assign(s, patch);
      return clone(s);
    },
    async ping(id) {
      await sleep(500 + Math.random() * 600);
      const s = state.servers.find((x) => x.id === id)!;
      s.status = Math.random() > 0.15 ? 'online' : 'offline';
      s.ping = Math.round(18 + Math.random() * 120);
      s.playersOnline = s.playersOnline ?? Math.round(Math.random() * (s.playersMax ?? 100));
      return clone(s);
    },
    async pingAll() {
      await sleep(900);
      state.servers.forEach((s) => {
        if (s.status !== 'offline') {
          s.status = 'online';
          s.ping = Math.round((s.ping ?? 60) + (Math.random() * 16 - 8));
        }
      });
      return clone(state.servers);
    },
    async join(id) {
      await sleep(200);
      return { ok: true, pid: 21_080 };
    },
  },

  resources: {
    async search(q) {
      await sleep(260);
      const term = q.q.trim().toLowerCase();
      const pool = [...searchResultsFixture, ...modsFixture];
      let items = pool.filter((r) => r.kind === q.kind);
      if (term) {
        items = items.filter(
          (r) => r.name.toLowerCase().includes(term) || r.description.toLowerCase().includes(term) || r.slug.includes(term)
        );
      }
      if (q.loader) items = items.filter((r) => !r.loaders?.length || r.loaders.includes(q.loader!));
      return { items: clone(items), total: items.length };
    },
    async checkDependencies(input) {
      await sleep(400);
      const pool = [...searchResultsFixture, ...modsFixture];
      const item = pool.find((r) => r.id === input.id)!;
      const missing = (item.dependencies ?? []).filter((d) => !d.installed);
      const missingItems = missing.map((d) => {
        const dep = pool.find((p) => p.id === d.id)!;
        return dep ? { ...dep, version: d.version } : ({ ...item, id: d.id, name: d.name } as ResourceItem);
      });
      return { item: clone(item), missing: clone(missingItems) };
    },
    async install(input) {
      await sleep(1600);
      const item = [...searchResultsFixture, ...modsFixture].find((r) => r.id === input.id);
      return { ok: true, installed: item ? [item.name] : [] };
    },
  },

  modpacks: {
    async search(q) {
      await sleep(300);
      const term = q.trim().toLowerCase();
      return clone(term ? modpacksFixture.filter((m) => m.name.toLowerCase().includes(term)) : modpacksFixture) as ModpackResult[];
    },
    async install(input) {
      const taskId = uid('task');
      emitTask({ id: taskId, title: `安装整合包 ${input.name}`, percent: 3, status: 'running' });
      for (let p = 8; p <= 100; p += 9) {
        await sleep(260);
        emitTask({ id: taskId, title: `安装整合包 ${input.name}`, percent: p, status: p >= 100 ? 'done' : 'running' });
      }
      const inst: Instance = {
        id: uid('inst'),
        name: input.name,
        version: '1.21',
        loader: 'neoforge',
        icon: '/covers/atm10.svg',
        accent: '#ffb020',
        description: '整合包 · 已安装完成',
        playTime: 0,
        modCount: 498,
        createdAt: Date.now(),
        status: 'ready',
        path: `D:\\Games\\LCL\\.minecraft\\versions\\${input.name}`,
      };
      state.instances.unshift(inst);
      return { ok: true, instanceId: inst.id, serverPath: input.mode === 'server' ? 'D:\\Games\\LCL\\servers\\ATM10' : undefined };
    },
    async deployServer() {
      await sleep(1400);
      return { ok: true, path: 'D:\\Games\\LCL\\servers\\ATM10' };
    },
    async serverStatus() {
      await sleep(200);
      return { running: false, log: ['[00:00:00] [Server thread/INFO]: Starting minecraft server version 1.21.1'] };
    },
    async serverAction() {},
    onServerLog() {
      return () => {};
    },
  },

  java: {
    async detect() {
      await sleep(400);
      return clone(state.javaRuntimes);
    },
    async add(path) {
      const j = {
        path,
        version: '21.0.5',
        major: 21,
        vendor: 'Eclipse Adoptium',
        arch: 'x64' as const,
        source: 'manual' as const,
        supported: true,
      };
      state.javaRuntimes.push(j);
      return j;
    },
  },

  crash: {
    async report() {
      await sleep(900);
      return clone(crashFixture);
    },
    async list() {
      await sleep(100);
      return [clone(crashFixture)];
    },
    async export() {
      await sleep(300);
      return 'D:\\Games\\LCL\\logs\\crash-0001.txt';
    },
  },

  config: {
    async getProfile(instanceId) {
      await sleep(80);
      return {
        instanceId,
        fov: 85,
        sensitivity: 54,
        renderDistance: 12,
        simulationDistance: 10,
        maxFramerate: 144,
        graphics: 'fancy',
        guiScale: 'auto',
        viewBobbing: true,
        autoJump: false,
        gamma: 1,
        keybinds: {
          forward: 'W',
          back: 'S',
          left: 'A',
          right: 'D',
          jump: '空格',
          sneak: 'Shift 左',
          sprint: 'Ctrl 左',
          inventory: 'E',
          zoom: 'C',
        },
        resourcePacks: ['Fresh Animations', 'Stay True', 'Vanilla Tweaks'],
        syncedTo: [instancesId()],
      };
    },
    async saveProfile() {
      await sleep(160);
    },
    async syncTo(ids) {
      await sleep(700);
      return ids.length;
    },
  },

  settings: {
    async get() {
      await sleep(40);
      return clone(state.settings);
    },
    async save(patch) {
      Object.assign(state.settings, patch);
      return clone(state.settings);
    },
  },

  app: {
    async version() {
      return state.version;
    },
    async checkUpdate() {
      await sleep(500);
      return null;
    },
    async stats() {
      await sleep(60);
      return clone(state.stats);
    },
    async notify(title, body) {
      console.info('notify', title, body);
    },
  },

  tasks: {
    async list() {
      return clone(tasks);
    },
    onUpdate(cb) {
      listeners.task.add(cb);
      return () => listeners.task.delete(cb);
    },
  },
};

function instancesId() {
  return state.instances[0]?.id ?? '';
}

export type MockApi = typeof mockApi;
export type { Settings, TaskProgress };
