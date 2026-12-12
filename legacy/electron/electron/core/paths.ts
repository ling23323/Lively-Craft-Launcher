import fs from 'node:fs';
import path from 'node:path';

/** 尽量在 Electron 主进程与纯 Node 环境下都能解析数据目录（便于单元测试） */
function appDataRoot(): string {
  try {
    // 在 Electron 主进程中优先使用 app.getPath，避免打包后路径差异
    const electron = require('electron') as typeof import('electron');
    if (electron?.app?.getPath) return electron.app.getPath('appData');
  } catch {
    /* 纯 Node 环境 */
  }
  return process.env.APPDATA ?? process.env.HOME ?? process.cwd();
}

/** 应用数据目录结构 */
export function dataRoot(): string {
  return process.env.LCL_DATA_DIR || path.join(appDataRoot(), 'LivelyCraftLauncher');
}

export const dirs = {
  root: () => dataRoot(),
  cache: () => path.join(dataRoot(), 'cache'),
  meta: () => path.join(dataRoot(), 'cache', 'meta'),
  java: () => path.join(dataRoot(), 'java'),
  logs: () => path.join(dataRoot(), 'logs'),
  skins: () => path.join(dataRoot(), 'skins'),
  backups: () => path.join(dataRoot(), 'backups'),
  temp: () => path.join(dataRoot(), 'cache', 'tmp'),
};

export function gameDir(settingsGameDir?: string): string {
  const fallback = path.join(dataRoot(), '.minecraft');
  if (!settingsGameDir) return fallback;
  return settingsGameDir.replace(/%([^%]+)%/g, (_, name: string) => process.env[name] ?? '').replace(/\//g, path.sep) || fallback;
}

export function ensureDirs(...extra: string[]) {
  for (const d of [dirs.root(), dirs.cache(), dirs.meta(), dirs.logs(), dirs.skins(), dirs.backups(), dirs.temp(), ...extra]) {
    fs.mkdirSync(d, { recursive: true });
  }
}

export function ensureDir(p: string) {
  fs.mkdirSync(p, { recursive: true });
  return p;
}

export function readJson<T>(file: string, fallback: T): T {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8')) as T;
  } catch {
    return fallback;
  }
}

export function writeJson(file: string, value: unknown) {
  ensureDir(path.dirname(file));
  const tmp = `${file}.tmp-${process.pid}`;
  fs.writeFileSync(tmp, JSON.stringify(value, null, 2), 'utf8');
  fs.renameSync(tmp, file);
}

export function exists(p: string): boolean {
  try {
    fs.accessSync(p);
    return true;
  } catch {
    return false;
  }
}

export function fileSize(p: string): number {
  try {
    return fs.statSync(p).size;
  } catch {
    return 0;
  }
}
