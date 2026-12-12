import { BrowserWindow, dialog, ipcMain, shell } from 'electron';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import AdmZip from 'adm-zip';
import type { AppBootstrap, Instance, LaunchStage, ResourceItem, Settings, SkinRecord, TaskProgress } from '../src/shared/types';
import { bootstrapFixture } from '../src/shared/fixtures';
import { dirs, ensureDir, fileSize, gameDir } from './core/paths';
import { patchSettings, save, saveNow, store } from './core/store';
import { detectJava, inspectJava } from './core/java';
import { killGame, launchGame } from './core/launch';
import { pingServer, stripMotd } from './core/servers';
import { browseAssets, createBackup, duplicateInstance, importFiles, listBackups, removeMod, restoreBackup, scanMods, toggleMod } from './core/instances';
import { analyzeLog, makeReport, shouldMakeReport } from './core/crash';
import { MojangClient, installVersion } from './core/mojang';
import { prepareLoader } from './core/loaders';
import { readProfile as readProfileFile, syncProfile, writeProfile as writeProfileFile } from './core/config';
import * as modrinth from './core/modrinth';
import * as accounts from './core/accounts';
import { DEFAULT_CLIENT_ID } from './core/accounts';

type Win = () => BrowserWindow | null;

let getWin: Win = () => null;
const tasks = new Map<string, TaskProgress>();
let lastLogs: string[] = [];
let lastInstanceId = '';

function emit(channel: string, ...args: unknown[]) {
  getWin()?.webContents.send(channel, ...args);
}

function emitTask(task: TaskProgress) {
  tasks.set(task.id, task);
  emit('task:update', task);
}

function ensureInstanceDirs(instance: Instance): string {
  const dir = instance.path || path.join(gameDir(store().settings.gameDir), 'versions', instance.name);
  ensureDir(dir);
  for (const sub of ['mods', 'resourcepacks', 'shaderpacks', 'saves', 'screenshots', 'config', 'logs', 'backups']) ensureDir(path.join(dir, sub));
  return dir;
}

function rootDir(): string {
  return gameDir(store().settings.gameDir);
}

function metaDir(): string {
  return dirs.meta();
}

function clientForSource() {
  return new MojangClient(store().settings.downloadSource, metaDir());
}

function bootstrap(): AppBootstrap {
  const s = store();
  // 首次启动：自动创建一个离线账户，用户无需配置即可进游戏
  if (s.accounts.length === 0) {
    const raw = os.userInfo().username.replace(/[^\w\u4e00-\u9fa5]/g, '').slice(0, 16) || 'Player';
    const acc = accounts.createOfflineAccount(raw);
    save((d) => {
      d.accounts.push(acc);
      d.activeAccountId = acc.id;
    });
  }
  const fixture = bootstrapFixture;
  return {
    version: '0.1.0',
    platform: process.platform,
    dataDir: dirs.root(),
    instances: s.instances,
    accounts: s.accounts.map(({ accessToken: _t, ...rest }) => rest),
    activeInstanceId: s.activeInstanceId,
    activeAccountId: s.activeAccountId,
    servers: s.servers,
    skins: s.skins,
    settings: s.settings,
    news: fixture.news,
    stats: s.stats,
    javaRuntimes: detectJava(),
    permissions: { notify: true },
  };
}

function instanceById(id: string): Instance | undefined {
  return store().instances.find((i) => i.id === id);
}

function instanceDirOf(instance: Instance): string {
  return instance.path || path.join(rootDir(), 'versions', instance.name);
}

/* ---------- 注册 ---------- */
export function registerIpc(win: Win) {
  getWin = win;

  ipcMain.on('window:minimize', () => getWin()?.minimize());
  ipcMain.on('window:toggleMaximize', () => {
    const w = getWin();
    if (!w) return;
    if (w.isMaximized()) w.unmaximize();
    else w.maximize();
  });
  ipcMain.on('window:close', () => getWin()?.close());
  ipcMain.handle('window:isMaximized', () => getWin()?.isMaximized() ?? false);

  ipcMain.handle('shell:openExternal', (_e, url: string) => shell.openExternal(url));
  ipcMain.handle('shell:openPath', (_e, p: string) => shell.openPath(p));
  ipcMain.handle('shell:showItemInFolder', (_e, p: string) => shell.showItemInFolder(p));
  ipcMain.handle('shell:pickFolder', async () => {
    const res = await dialog.showOpenDialog(getWin()!, { properties: ['openDirectory'] });
    return res.canceled ? null : res.filePaths[0];
  });
  ipcMain.handle('shell:pickFiles', async (_e, filters?: { name: string; extensions: string[] }[]) => {
    const res = await dialog.showOpenDialog(getWin()!, { properties: ['openFile', 'multiSelections'], filters });
    return res.canceled ? null : res.filePaths;
  });
  ipcMain.handle('app:version', () => '0.1.0');

  ipcMain.handle('bootstrap', () => bootstrap());

  /* 实例 */
  ipcMain.handle('instances:create', (_e, input: { name: string; version: string; loader: Instance['loader']; loaderVersion?: string; icon?: string }) => {
    const s = store();
    const id = `${input.name.toLowerCase().replace(/[^a-z0-9\u4e00-\u9fa5]+/g, '-')}-${Date.now().toString(36)}`;
    const dir = path.join(rootDir(), 'versions', input.name);
    const instance: Instance = {
      id,
      name: input.name,
      version: input.version,
      loader: input.loader,
      loaderVersion: input.loaderVersion,
      icon: input.icon,
      description: `${input.version} · ${input.loader}`,
      playTime: 0,
      modCount: 0,
      createdAt: Date.now(),
      status: 'installing',
      path: dir,
      memoryMb: s.settings.memoryMb,
    };
    ensureInstanceDirs(instance);
    save((d) => {
      d.instances.unshift(instance);
      d.activeInstanceId = id;
    });
    void (async () => {
      try {
        await installInstanceFiles(instance);
        save((d) => {
          const target = d.instances.find((i) => i.id === id);
          if (target) target.status = 'ready';
        });
      } catch {
        save((d) => {
          const target = d.instances.find((i) => i.id === id);
          if (target) target.status = 'broken';
        });
      }
    })();
    return instance;
  });

  ipcMain.handle('instances:remove', (_e, id: string) => {
    saveNow();
    const inst = instanceById(id);
    if (inst) {
      try {
        fs.rmSync(instanceDirOf(inst), { recursive: true, force: true });
      } catch {
        /* ignore */
      }
    }
    save((d) => {
      d.instances = d.instances.filter((i) => i.id !== id);
      if (d.activeInstanceId === id) d.activeInstanceId = d.instances[0]?.id;
    });
    saveNow();
  });

  ipcMain.handle('instances:update', (_e, id: string, patch: Partial<Instance>) => {
    save((d) => {
      const inst = d.instances.find((i) => i.id === id);
      if (inst) Object.assign(inst, patch);
    });
    return instanceById(id);
  });

  ipcMain.handle('instances:duplicate', (_e, id: string) => {
    const src = instanceById(id);
    if (!src) throw new Error('实例不存在');
    const copy: Instance = { ...src, id: `${src.id}-copy-${Date.now().toString(36)}`, name: `${src.name} 副本`, createdAt: Date.now(), playTime: 0 };
    copy.path = path.join(rootDir(), 'versions', copy.name);
    duplicateInstance(instanceDirOf(src), copy.path);
    ensureInstanceDirs(copy);
    const mods = scanMods(copy.path);
    copy.modCount = mods.length;
    save((d) => {
      d.instances.unshift(copy);
    });
    return copy;
  });

  ipcMain.handle('instances:scanMods', (_e, id: string) => {
    const inst = instanceById(id);
    if (!inst) return [];
    const list = scanMods(instanceDirOf(inst));
    save((d) => {
      const target = d.instances.find((i) => i.id === id);
      if (target) target.modCount = list.length;
    });
    return list;
  });

  ipcMain.handle('instances:toggleMod', (_e, id: string, fileName: string, enabled: boolean) => {
    const inst = instanceById(id);
    if (inst) toggleMod(instanceDirOf(inst), fileName, enabled);
  });

  ipcMain.handle('instances:removeMod', (_e, id: string, fileName: string) => {
    const inst = instanceById(id);
    if (inst) removeMod(instanceDirOf(inst), fileName);
  });

  ipcMain.handle('instances:importMods', async (_e, id: string) => {
    const inst = instanceById(id);
    if (!inst) return 0;
    const files = await dialog.showOpenDialog(getWin()!, { properties: ['openFile', 'multiSelections'], filters: [{ name: '模组', extensions: ['jar'] }] });
    if (files.canceled) return 0;
    return importFiles(instanceDirOf(inst), 'mods', files.filePaths).length;
  });

  ipcMain.handle('instances:browse', (_e, id: string, kind: 'resourcepack' | 'shader' | 'saves' | 'screenshots') => {
    const inst = instanceById(id);
    if (!inst) return [];
    const mapped = kind === 'resourcepack' ? 'resourcepacks' : kind === 'shader' ? 'shaders' : kind;
    return browseAssets(instanceDirOf(inst), mapped as 'resourcepacks' | 'shaders' | 'saves' | 'screenshots');
  });

  ipcMain.handle('instances:backup', (_e, id: string, note?: string) => {
    const inst = instanceById(id);
    if (!inst) throw new Error('实例不存在');
    const item = createBackup(instanceDirOf(inst), dirs.backups(), id, note);
    return item;
  });

  ipcMain.handle('instances:backups', (_e, id: string) => listBackups(dirs.backups(), id));

  ipcMain.handle('instances:restoreBackup', (_e, id: string, backupId: string) => {
    const inst = instanceById(id);
    if (!inst) return;
    const file = path.join(dirs.backups(), `${backupId}.zip`);
    if (fs.existsSync(file)) restoreBackup(instanceDirOf(inst), file);
  });

  ipcMain.handle('instances:openFolder', (_e, id: string, sub?: string) => {
    const inst = instanceById(id);
    const dir = inst ? instanceDirOf(inst) : rootDir();
    shell.openPath(sub ? path.join(dir, sub) : dir);
  });

  /* 版本与下载 */
  ipcMain.handle('versions:list', async (_e, type: 'release' | 'snapshot' | 'all') => {
    const list = await clientForSource().manifest();
    const filtered = type === 'all' ? list : list.filter((v) => (type === 'release' ? v.type === 'release' : v.type !== 'release'));
    return filtered.map((v) => ({ id: v.id, type: v.type, releaseTime: v.releaseTime }));
  });

  ipcMain.handle('versions:loaders', async (_e, version: string) => {
    const result: { type: string; versions: string[] }[] = [];
    try {
      const res = await fetch(`https://meta.fabricmc.net/v2/versions/loader/${encodeURIComponent(version)}`);
      if (res.ok) {
        const json = (await res.json()) as { loader: { version: string; stable: boolean } }[];
        result.push({ type: 'fabric', versions: json.filter((j) => j.loader.stable).slice(0, 12).map((j) => j.loader.version) });
      }
    } catch {
      /* ignore */
    }
    try {
      const meta = await (await fetch('https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge')).json() as { versions: string[] };
      result.push({ type: 'neoforge', versions: meta.versions.slice(-8).reverse() });
    } catch {
      /* ignore */
    }
    try {
      const meta = await (await fetch(`https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json`)).json() as { promos: Record<string, string> };
      const versions = Object.keys(meta.promos)
        .filter((k) => k.startsWith(`${version}-`))
        .map((k) => meta.promos[k]);
      result.push({ type: 'forge', versions: [...new Set(versions)] });
    } catch {
      /* ignore */
    }
    try {
      const res = await fetch(`https://meta.quiltmc.org/v3/versions/loader/${encodeURIComponent(version)}`);
      if (res.ok) {
        const json = (await res.json()) as { loader: { version: string } }[];
        result.push({ type: 'quilt', versions: json.slice(0, 8).map((j) => j.loader.version) });
      }
    } catch {
      /* ignore */
    }
    return result;
  });

  /* 启动 */
  ipcMain.handle('launcher:launch', async (_e, opts: { instanceId: string; accountId: string; serverAddress?: string }) => {
    const s = store();
    const instance = s.instances.find((i) => i.id === opts.instanceId);
    const account = s.accounts.find((a) => a.id === opts.accountId);
    if (!instance) return { ok: false, error: '实例不存在' };
    if (!account) return { ok: false, error: '账户不存在' };
    lastInstanceId = instance.id;
    lastLogs = [];
    const token = accounts.activeAccountToken(account.id);
    const accountWithToken = { ...account, accessToken: token };
    const javaForInstall = detectJava()[0]?.path;
    let versionId = instance.version;
    try {
      const prepared = await prepareLoader(instance, rootDir(), javaForInstall, (text) =>
        emit('launcher:stage', { stage: 'downloading', detail: text, percent: 3 } satisfies LaunchStage)
      );
      versionId = prepared.versionId;
      save((d) => {
        const target = d.instances.find((i) => i.id === instance.id);
        if (target && !target.loaderVersion && prepared.versionId !== instance.version) {
          const m = prepared.versionId.match(/-([\d.]+)-/);
          if (m) target.loaderVersion = m[1];
        }
      });
    } catch (e) {
      return { ok: false, error: (e as Error).message };
    }

    // 外置登录：为使用 authlib-injector 的账户注入 javaagent
    const authlibUrl = account.thirdParty?.authlibUrl ?? s.servers.find((srv) => `${srv.address}:${srv.port ?? 25565}` === opts.serverAddress)?.authlibUrl;
    let jvmArgs = s.settings.jvmArgs;
    if (authlibUrl) {
      try {
        const jar = await accounts.ensureAuthlibInjector(dirs.root());
        jvmArgs += ` -javaagent:"${jar}=${authlibUrl}"`;
      } catch {
        /* 注入失败不阻断启动，仅记录 */
      }
    }

    const result = await launchGame({
      instance,
      versionId,
      account: accountWithToken,
      rootDir: rootDir(),
      metaDir: metaDir(),
      source: s.settings.downloadSource,
      concurrency: s.settings.maxConcurrent,
      memoryMb: instance.memoryMb ?? s.settings.memoryMb,
      jvmArgs,
      gameArgs: s.settings.gameArgs,
      windowWidth: s.settings.windowWidth,
      windowHeight: s.settings.windowHeight,
      fullscreen: s.settings.fullscreen,
      serverAddress: opts.serverAddress,
      javaPath: s.settings.javaPath,
      closeAfterLaunch: s.settings.closeAfterLaunch,
      onProgress: (p) => emit('launcher:stage', p as LaunchStage),
      onLog: (line, stream) => {
        lastLogs.push(line);
        if (lastLogs.length > 1200) lastLogs.shift();
        emit('launcher:log', line, stream);
      },
      onExit: (code) => {
        emit('launcher:exit', code);
        const s2 = store();
        const target = s2.instances.find((i) => i.id === instance.id);
        if (target) {
          const minutes = Math.max(1, Math.round((Date.now() - (lastLaunchAt.get(instance.id) ?? Date.now())) / 60000));
          target.playTime += minutes;
          target.lastPlayed = Date.now();
          if (shouldMakeReport(lastLogs, code)) {
            const report = makeReport({ instanceId: instance.id, exitCode: code, lines: lastLogs, logsDir: dirs.logs() });
            target.lastCrash = { at: Date.now(), reason: report.summary, reportId: report.id };
            lastReport = report;
            emit('crash:report', report);
          }
          s2.stats.totalMinutes += minutes;
          s2.stats.weekMinutes += minutes;
          s2.stats.daily[6] = (s2.stats.daily[6] ?? 0) + minutes;
          save();
        }
      },
    });
    if (result.ok) {
      lastLaunchAt.set(instance.id, Date.now());
      save((d) => {
        d.stats.launches += 1;
        d.stats.lastLaunch = Date.now();
      });
      if (result.shouldCloseLauncher) {
        setTimeout(() => getWin()?.close(), 1200);
      }
    }
    return result;
  });

  ipcMain.handle('launcher:kill', () => killGame());

  /* 账户 */
  ipcMain.handle('accounts:addOffline', (_e, name: string) => {
    const account = accounts.createOfflineAccount(name);
    save((d) => {
      d.accounts.push(account);
    });
    return account;
  });

  ipcMain.handle('accounts:beginMicrosoft', async (_e, clientId?: string) => {
    const res = await accounts.beginMicrosoft(clientId || store().settings.msClientId || DEFAULT_CLIENT_ID);
    return { userCode: res.user_code, verificationUri: res.verification_uri, expiresIn: res.expires_in, deviceCode: res.device_code };
  });

  ipcMain.handle('accounts:completeMicrosoft', async (_e, deviceCode: string) => {
    const account = await accounts.completeMicrosoft(deviceCode, store().settings.msClientId || DEFAULT_CLIENT_ID);
    save((d) => {
      d.accounts = [...d.accounts.filter((a) => a.id !== account.id), account];
    });
    return account;
  });

  ipcMain.handle('accounts:addThirdParty', async (_e, input: { apiBase: string; username: string; password: string }) => {
    const account = await accounts.authenticateThirdParty(input);
    save((d) => {
      d.accounts = [...d.accounts.filter((a) => a.id !== account.id), account];
    });
    return account;
  });

  ipcMain.handle('accounts:refresh', async (_e, id: string) => {
    const account = store().accounts.find((a) => a.id === id);
    if (!account) throw new Error('账户不存在');
    const token = accounts.tokenFor(id);
    if (account.type === 'microsoft' && token?.refreshToken) {
      const res = await accounts.refreshMicrosoft(token.refreshToken, store().settings.msClientId || DEFAULT_CLIENT_ID);
      accounts.saveToken(id, { accessToken: res.accessToken, refreshToken: res.refreshToken, expiresAt: res.expiresAt, type: 'microsoft' });
      account.expiresAt = res.expiresAt;
      account.needsLogin = false;
    }
    save();
    return account;
  });

  ipcMain.handle('accounts:remove', (_e, id: string) => {
    save((d) => {
      d.accounts = d.accounts.filter((a) => a.id !== id);
      if (d.activeAccountId === id) d.activeAccountId = d.accounts[0]?.id;
    });
  });

  ipcMain.handle('accounts:setActive', (_e, id: string) => {
    save((d) => {
      d.activeAccountId = id;
    });
  });

  ipcMain.handle('accounts:uploadSkin', async (_e, id: string, file: string) => {
    const account = store().accounts.find((a) => a.id === id);
    if (!account) throw new Error('账户不存在');
    const token = accounts.activeAccountToken(id);
    if (account.type === 'microsoft' && token) {
      const buf = fs.readFileSync(file);
      const form = new FormData();
      form.append('variant', account.skinModel ?? 'classic');
      form.append('file', new Blob([new Uint8Array(buf)], { type: 'image/png' }), 'skin.png');
      await fetch('https://api.minecraftservices.com/minecraft/profile/skins', {
        method: 'POST',
        headers: { authorization: `Bearer ${token}` },
        body: form,
      });
    }
    return account;
  });

  ipcMain.handle('accounts:listSkins', () => store().skins);

  ipcMain.handle('accounts:importSkin', async () => {
    const picked = await dialog.showOpenDialog(getWin()!, { properties: ['openFile'], filters: [{ name: '皮肤', extensions: ['png'] }] });
    if (picked.canceled) return null;
    const src = picked.filePaths[0];
    const name = path.basename(src, '.png');
    const dest = path.join(dirs.skins(), `${Date.now()}-${path.basename(src)}`);
    ensureDir(dirs.skins());
    fs.copyFileSync(src, dest);
    const skin: SkinRecord = {
      id: `skin-${Date.now().toString(36)}`,
      name,
      source: 'imported',
      model: 'classic',
      texture: `file://${dest.replace(/\\/g, '/')}`,
      addedAt: Date.now(),
    };
    save((d) => {
      d.skins.unshift(skin);
    });
    return skin;
  });

  ipcMain.handle('accounts:applySkin', (_e, accountId: string, skinId: string) => {
    const account = store().accounts.find((a) => a.id === accountId);
    const skin = store().skins.find((s) => s.id === skinId);
    if (account && skin) {
      account.skinUrl = skin.texture;
      account.skinModel = skin.model;
    }
    save();
    return account;
  });

  ipcMain.handle('accounts:removeSkin', (_e, skinId: string) => {
    save((d) => {
      d.skins = d.skins.filter((s) => s.id !== skinId);
    });
  });

  /* 服务器 */
  ipcMain.handle('servers:list', () => store().servers);

  ipcMain.handle('servers:add', (_e, input: { name: string; address: string; instanceId?: string }) => {
    const [host, port] = input.address.split(':');
    const entry = {
      id: `srv-${Date.now().toString(36)}`,
      name: input.name || host,
      address: host,
      port: port ? Number(port) : undefined,
      status: 'unknown' as const,
      addedAt: Date.now(),
      instanceId: input.instanceId,
    };
    save((d) => {
      d.servers.unshift(entry);
    });
    return entry;
  });

  ipcMain.handle('servers:remove', (_e, id: string) => {
    save((d) => {
      d.servers = d.servers.filter((s) => s.id !== id);
    });
  });

  ipcMain.handle('servers:update', (_e, id: string, patch: Record<string, unknown>) => {
    save((d) => {
      const s = d.servers.find((x) => x.id === id);
      if (s) Object.assign(s, patch);
    });
    return store().servers.find((s) => s.id === id);
  });

  ipcMain.handle('servers:ping', async (_e, id: string) => {
    const s = store().servers.find((x) => x.id === id);
    if (!s) throw new Error('服务器不存在');
    const res = await pingServer(s.address, s.port ?? 25565);
    Object.assign(s, {
      status: res.online ? 'online' : 'offline',
      ping: res.ping,
      playersOnline: res.playersOnline,
      playersMax: res.playersMax ?? s.playersMax,
      version: res.version ?? s.version,
      motd: res.motd ?? s.motd,
      icon: res.icon ?? s.icon,
    });
    save();
    return s;
  });

  ipcMain.handle('servers:pingAll', async () => {
    const list = store().servers;
    await Promise.all(
      list.map(async (s) => {
        try {
          const res = await pingServer(s.address, s.port ?? 25565, 4000);
          Object.assign(s, { status: res.online ? 'online' : 'offline', ping: res.ping, playersOnline: res.playersOnline, playersMax: res.playersMax ?? s.playersMax, motd: res.motd ?? s.motd, version: res.version ?? s.version });
        } catch {
          s.status = 'offline';
        }
      })
    );
    save();
    return list;
  });

  ipcMain.handle('servers:join', async (_e, id: string) => {
    const s = store().servers.find((x) => x.id === id);
    if (!s) return { ok: false, error: '服务器不存在' };
    const inst = store().instances.find((i) => i.id === (s.instanceId ?? store().activeInstanceId));
    if (!inst) return { ok: false, error: '没有可用的实例' };
    return { ok: false, error: `请在实例页使用「一键进入」启动 ${s.name}` };
  });

  /* 资源 */
  ipcMain.handle('resources:search', async (_e, q: { kind: ResourceItem['kind']; q: string; gameVersion?: string; loader?: string; offset?: number }) => {
    try {
      const res = await modrinth.search({ kind: q.kind, q: q.q, gameVersion: q.gameVersion, loader: q.loader, offset: q.offset });
      return res;
    } catch {
      return { items: [], total: 0 };
    }
  });

  ipcMain.handle('resources:checkDependencies', async (_e, input: { id: string; kind: ResourceItem['kind']; instanceId: string }) => {
    const inst = instanceById(input.instanceId);
    if (!inst) return { item: null, missing: [] };
    const missing = await modrinth.checkDependencies({
      projectId: input.id,
      gameVersion: inst.version,
      loader: inst.loader === 'vanilla' ? undefined : inst.loader,
      instanceDir: instanceDirOf(inst),
    });
    const item: ResourceItem = { id: input.id, kind: input.kind, name: '', slug: input.id, description: '', source: 'modrinth' };
    return { item, missing };
  });

  ipcMain.handle('resources:install', async (_e, input: { id: string; kind: ResourceItem['kind']; instanceId: string }) => {
    const inst = instanceById(input.instanceId);
    if (!inst) return { ok: false, installed: [] };
    const installed: string[] = [];
    try {
      const res = await modrinth.installResource({
        projectId: input.id,
        kind: input.kind,
        instanceDir: instanceDirOf(inst),
        gameVersion: inst.version,
        loader: inst.loader === 'vanilla' ? undefined : inst.loader,
      });
      installed.push(res.fileName);
      const mods = scanMods(instanceDirOf(inst));
      save((d) => {
        const target = d.instances.find((i) => i.id === inst.id);
        if (target) target.modCount = mods.length;
      });
    } catch (e) {
      return { ok: false, installed, error: (e as Error).message };
    }
    return { ok: true, installed };
  });

  /* 整合包 */
  ipcMain.handle('modpacks:search', async (_e, q: string, source: 'modrinth' | 'curseforge' = 'modrinth') => {
    try {
      return await modrinth.searchModpacks(q, source);
    } catch {
      return [];
    }
  });

  ipcMain.handle('modpacks:install', async (_e, input: { id: string; source: 'modrinth' | 'curseforge'; name: string; mode: 'instance' | 'server' | 'save' }) => {
    const taskId = `modpack-${Date.now().toString(36)}`;
    emitTask({ id: taskId, title: `安装整合包 ${input.name}`, percent: 1, status: 'running' });
    try {
      const { info, buffer } = await modrinth.fetchModpack(input.id);
      const mode = input.mode === 'server' ? 'server' : 'instance';
      const targetDir = mode === 'server' ? path.join(rootDir(), 'servers', info.name) : path.join(rootDir(), 'versions', input.name);
      ensureDir(targetDir);
      const res = await modrinth.downloadModpackFiles(info, targetDir, mode, (done, total) =>
        emitTask({ id: taskId, title: `安装整合包 ${input.name}`, percent: Math.round((done / Math.max(1, total)) * 85) + 5, status: 'running' })
      );
      // 覆盖文件最后解压，保证 overrides 优先于下载内容
      const overrides = await modrinth.extractOverrides(buffer, targetDir, mode);
      emitTask({ id: taskId, title: `安装整合包 ${input.name}`, percent: 100, status: res.failed > 0 ? 'failed' : 'done' });
      if (mode === 'server') return { ok: true, serverPath: targetDir, downloaded: res.downloaded, failed: res.failed, overrides };

      const instance: Instance = {
        id: `mp-${Date.now().toString(36)}`,
        name: input.name,
        version: info.loader === 'vanilla' ? info.versionId : info.versionId,
        loader: (info.loader as Instance['loader']) ?? 'fabric',
        loaderVersion: info.loaderVersion,
        icon: '/covers/atm10.svg',
        description: '整合包 · 已安装',
        playTime: 0,
        modCount: info.files.length,
        createdAt: Date.now(),
        status: 'ready',
        path: targetDir,
      };
      ensureInstanceDirs(instance);
      save((d) => {
        d.instances.unshift(instance);
        d.activeInstanceId = instance.id;
      });
      return { ok: true, instanceId: instance.id };
    } catch (e) {
      emitTask({ id: taskId, title: `安装整合包 ${input.name}`, percent: 100, status: 'failed' });
      return { ok: false, error: (e as Error).message };
    }
  });

  ipcMain.handle('modpacks:deployServer', async (_e, input: { instanceId: string; port: number; eula: boolean }) => {
    const inst = instanceById(input.instanceId);
    if (!inst) return { ok: false, path: '' };
    const serverDir = ensureDir(path.join(rootDir(), 'servers', inst.name));
    if (input.eula) fs.writeFileSync(path.join(serverDir, 'eula.txt'), 'eula=true\n', 'utf8');
    return { ok: true, path: serverDir };
  });

  ipcMain.handle('modpacks:serverStatus', (_e, input: { instanceId: string }) => ({ running: false, log: [] }));
  ipcMain.handle('modpacks:serverAction', () => undefined);

  /* Java */
  ipcMain.handle('java:detect', () => detectJava(true));
  ipcMain.handle('java:add', async (_e, javaPath: string) => inspectJava(javaPath));

  /* 崩溃 */
  ipcMain.handle('crash:report', (_e, input: { instanceId: string; exitCode: number | null }) => {
    emit('launcher:stage', { stage: 'exited', detail: '游戏异常退出', percent: 100 } satisfies LaunchStage);
    const report = makeReport({ instanceId: input.instanceId, exitCode: input.exitCode, lines: lastLogs, logsDir: dirs.logs() });
    lastReport = report;
    return report;
  });

  ipcMain.handle('crash:list', () => (lastReport ? [lastReport] : []));
  ipcMain.handle('crash:export', async (_e, id: string) => {
    if (lastReport?.rawLogPath) {
      shell.showItemInFolder(lastReport.rawLogPath);
      return lastReport.rawLogPath;
    }
    return '';
  });
  ipcMain.handle('crash:analyze', (_e, lines: string[], exitCode: number | null) => analyzeLog(lines, exitCode));

  /* 配置 */
  ipcMain.handle('config:getProfile', (_e, instanceId: string) => {
    const inst = instanceById(instanceId) ?? store().instances[0];
    if (!inst) return {};
    return readProfileFile(instanceDirOf(inst), inst.id);
  });
  ipcMain.handle('config:saveProfile', (_e, instanceId: string, patch: Record<string, unknown>) => {
    const inst = instanceById(instanceId) ?? store().instances[0];
    if (inst) writeProfileFile(ensureInstanceDirs(inst), patch);
  });
  ipcMain.handle('config:syncTo', (_e, ids: string[]) => {
    const srcId = store().activeInstanceId ?? store().instances[0]?.id;
    const src = srcId ? instanceById(srcId) : undefined;
    if (!src) return 0;
    const targets = ids.filter((id) => id !== src.id).map(instanceById).filter(Boolean) as Instance[];
    return syncProfile(instanceDirOf(src), targets.map((i) => ensureInstanceDirs(i)));
  });

  /* 设置 */
  ipcMain.handle('settings:get', () => store().settings);
  ipcMain.handle('settings:save', (_e, patch: Partial<Settings>) => patchSettings(patch));

  ipcMain.handle('tasks:list', () => [...tasks.values()]);
}

const lastLaunchAt = new Map<string, number>();
let lastReport: ReturnType<typeof makeReport> | null = null;

/** 安装实例本体文件（客户端 + 依赖库 + 资源） */
async function installInstanceFiles(instance: Instance) {
  const client = clientForSource();
  const s = store();
  const taskId = `install-${instance.id}`;
  emitTask({ id: taskId, title: `安装 ${instance.name}`, percent: 2, status: 'running' });
  try {
    await client.versionJson(instance.version);
    const javaPath = detectJava()[0]?.path;
    const prepared = await prepareLoader(instance, rootDir(), javaPath, (text) =>
      emitTask({ id: taskId, title: `安装 ${instance.name}`, subtitle: text, percent: 4, status: 'running' })
    );
    const res = await installVersion({
      id: prepared.versionId,
      gameDir: rootDir(),
      metaDir: metaDir(),
      source: s.settings.downloadSource,
      concurrency: s.settings.maxConcurrent,
      onProgress: (p) => emitTask({ id: taskId, title: `安装 ${instance.name}`, subtitle: p.detail, percent: p.percent ?? 0, speed: p.speed, status: 'running' }),
    });
    void res;
    // 写入 options.txt 基础配置
    const optionsFile = path.join(instanceDirOf(instance), 'options.txt');
    if (!fs.existsSync(optionsFile)) {
      fs.writeFileSync(optionsFile, `version:${instance.version}\nfov:85\nmouseSensitivity:0.54\nrenderDistance:12\n`, 'utf8');
    }
    const mods = scanMods(instanceDirOf(instance));
    save((d) => {
      const target = d.instances.find((i) => i.id === instance.id);
      if (target) {
        target.modCount = mods.length;
        target.status = 'ready';
      }
    });
    emitTask({ id: taskId, title: `安装 ${instance.name}`, percent: 100, status: 'done' });
  } catch (e) {
    emitTask({ id: taskId, title: `安装 ${instance.name}`, subtitle: (e as Error).message, percent: 100, status: 'failed' });
    throw e;
  }
}

export { ensureInstanceDirs, instanceDirOf, rootDir, dirs, fileSize, stripMotd, AdmZip };
