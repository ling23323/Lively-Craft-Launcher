import path from 'node:path';
import type { Account, Instance, PlayStats, ServerEntry, Settings, SkinRecord } from '../../src/shared/types';
import { dirs, ensureDirs, readJson, writeJson } from './paths';

export interface StoreData {
  settings: Settings;
  instances: Instance[];
  accounts: Account[];
  servers: ServerEntry[];
  skins: SkinRecord[];
  activeInstanceId?: string;
  activeAccountId?: string;
  stats: PlayStats;
}

export const defaultSettings: Settings = {
  theme: 'light',
  language: 'zh-CN',
  memoryMb: 4096,
  autoMemory: true,
  javaPath: '',
  jvmArgs: '-XX:+UseG1GC -XX:G1NewSizePercent=20 -XX:+UnlockExperimentalVMOptions -XX:MaxGCPauseMillis=50',
  gameArgs: '',
  windowWidth: 1280,
  windowHeight: 720,
  fullscreen: false,
  downloadSource: 'bmclapi',
  maxConcurrent: 16,
  verifyFiles: true,
  msClientId: '',
  closeAfterLaunch: false,
  autoUpdate: true,
  showSnapshots: true,
  crashAnalysis: true,
  gameDir: '',
};

function emptyStats(): PlayStats {
  return { totalMinutes: 0, weekMinutes: 0, launches: 0, daily: [0, 0, 0, 0, 0, 0, 0] };
}

const storeFile = () => path.join(dirs.root(), 'launcher.json');

let data: StoreData | null = null;
let saveTimer: ReturnType<typeof setTimeout> | null = null;

export function store(): StoreData {
  if (data) return data;
  ensureDirs();
  const loaded = readJson<Partial<StoreData>>(storeFile(), {});
  data = {
    settings: { ...defaultSettings, ...(loaded.settings ?? {}) },
    instances: (loaded.instances ?? []).map((i) => ({ ...i, modCount: i.modCount ?? 0 })),
    accounts: loaded.accounts ?? [],
    servers: loaded.servers ?? [],
    skins: loaded.skins ?? [],
    activeInstanceId: loaded.activeInstanceId,
    activeAccountId: loaded.activeAccountId,
    stats: { ...emptyStats(), ...(loaded.stats ?? {}) },
  };
  return data;
}

export function save(fn?: (d: StoreData) => void) {
  const d = store();
  fn?.(d);
  if (saveTimer) clearTimeout(saveTimer);
  saveTimer = setTimeout(() => {
    writeJson(storeFile(), store());
  }, 120);
}

export function saveNow() {
  writeJson(storeFile(), store());
}

try {
  const electron = require('electron') as typeof import('electron');
  electron.app?.on?.('before-quit', () => {
    if (saveTimer) clearTimeout(saveTimer);
    saveNow();
  });
} catch {
  /* 纯 Node 环境（测试） */
}

export function patchSettings(patch: Partial<Settings>): Settings {
  save((d) => {
    d.settings = { ...d.settings, ...patch };
  });
  return store().settings;
}

export function authTokenFile(): string {
  return path.join(dirs.root(), 'auth.json');
}
