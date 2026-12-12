import fs from 'node:fs';
import path from 'node:path';
import AdmZip from 'adm-zip';
import type { BackupItem, ResourceItem, SaveWorld } from '../../src/shared/types';
import { ensureDir } from './paths';

const IMAGE_EXTS = ['.png', '.jpg', '.jpeg'];

/** 复制实例时跳过的缓存/临时目录（日志、崩溃报告、natives、截图） */
const DUPLICATE_SKIP_DIRS = new Set(['logs', 'crash-reports', 'natives', 'screenshots']);

interface FabricMeta {
  id?: string;
  name?: string;
  version?: string;
  description?: string;
  authors?: (string | { name?: string })[];
  icon?: string | Record<string, string>;
}

function zipText(zip: AdmZip, entry: string): string | null {
  try {
    const e = zip.getEntry(entry);
    return e ? e.getData().toString('utf8') : null;
  } catch {
    return null;
  }
}

function parseFabric(zip: AdmZip, fileName: string): Partial<ResourceItem> {
  const raw = zipText(zip, 'fabric.mod.json');
  if (!raw) return {};
  try {
    const meta = JSON.parse(raw) as FabricMeta;
    const authors = (meta.authors ?? [])
      .map((a) => (typeof a === 'string' ? a : a.name))
      .filter(Boolean)
      .slice(0, 3)
      .join(', ');
    return {
      name: meta.name ?? fileName.replace(/\.jar(\.disabled)?$/, ''),
      description: (meta.description ?? '').trim(),
      author: authors,
    };
  } catch {
    return {};
  }
}

function parseForgeManifest(zip: AdmZip): Partial<ResourceItem> {
  const manifest = zipText(zip, 'META-INF/MANIFEST.MF');
  if (!manifest) return {};
  const title = manifest.match(/Implementation-Title:\s*(.+)/)?.[1]?.trim();
  const version = manifest.match(/Implementation-Version:\s*(.+)/)?.[1]?.trim();
  return { name: title, description: version ? `版本 ${version}` : '' };
}

export function scanMods(instanceDir: string): ResourceItem[] {
  const modsDir = path.join(instanceDir, 'mods');
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(modsDir);
  } catch {
    return [];
  }
  return entries
    .filter((f) => f.endsWith('.jar') || f.endsWith('.jar.disabled'))
    .sort()
    .map((file) => {
      const disabled = file.endsWith('.disabled');
      const full = path.join(modsDir, file);
      let size = 0;
      try {
        size = fs.statSync(full).size;
      } catch {
        /* ignore */
      }
      let parsed: Partial<ResourceItem> = {};
      try {
        const zip = new AdmZip(full);
        parsed = { ...parseForgeManifest(zip), ...parseFabric(zip, file) };
      } catch {
        /* 损坏的 jar 仍然列出 */
      }
      const baseName = file.replace(/\.jar(\.disabled)?$/, '');
      return {
        id: `mod:${file}`,
        kind: 'mod' as const,
        slug: baseName.toLowerCase().replace(/[^a-z0-9]+/g, '-'),
        name: parsed.name || baseName,
        description: parsed.description || '',
        author: parsed.author,
        source: 'local' as const,
        fileName: file,
        enabled: !disabled,
        size,
      };
    });
}

export function toggleMod(instanceDir: string, fileName: string, enabled: boolean): string {
  const modsDir = path.join(instanceDir, 'mods');
  const from = path.join(modsDir, fileName);
  const to = path.join(modsDir, enabled ? fileName.replace(/\.disabled$/, '') : `${fileName.replace(/\.disabled$/, '')}.disabled`);
  if (fs.existsSync(from) && from !== to) fs.renameSync(from, to);
  return path.basename(to);
}

export function removeMod(instanceDir: string, fileName: string): void {
  const target = path.join(instanceDir, 'mods', fileName);
  if (fs.existsSync(target)) fs.rmSync(target, { force: true });
}

export function importFiles(instanceDir: string, sub: string, files: string[]): string[] {
  const dir = ensureDir(path.join(instanceDir, sub));
  const copied: string[] = [];
  for (const file of files) {
    try {
      const dest = path.join(dir, path.basename(file));
      fs.copyFileSync(file, dest);
      copied.push(path.basename(file));
    } catch {
      /* ignore */
    }
  }
  return copied;
}

/**
 * 复制实例目录（递归）：跳过 logs、crash-reports、natives、screenshots，
 * 单个文件复制失败只跳过该文件，不中断整体复制。
 */
export function duplicateInstance(srcDir: string, dstDir: string): void {
  if (!fs.existsSync(srcDir)) throw new Error(`源实例目录不存在：${srcDir}`);
  const src = path.resolve(srcDir);
  const dst = path.resolve(dstDir);
  if (src === dst) return;
  // 目标目录位于源目录内部时会导致无限递归，直接拒绝
  const inside = path.relative(src, dst);
  if (inside && !inside.startsWith('..') && !path.isAbsolute(inside)) {
    throw new Error('目标实例目录不能位于源实例目录内部');
  }

  const copyDir = (fromDir: string, toDir: string): void => {
    ensureDir(toDir);
    let entries: fs.Dirent[] = [];
    try {
      entries = fs.readdirSync(fromDir, { withFileTypes: true });
    } catch {
      return;
    }
    for (const entry of entries) {
      const from = path.join(fromDir, entry.name);
      const to = path.join(toDir, entry.name);
      try {
        if (entry.isDirectory()) {
          if (DUPLICATE_SKIP_DIRS.has(entry.name)) continue;
          copyDir(from, to);
        } else if (entry.isFile()) {
          ensureDir(path.dirname(to));
          fs.copyFileSync(from, to);
        }
      } catch {
        /* 单个文件/目录复制失败时继续处理其余条目 */
      }
    }
  };

  copyDir(src, dst);
}

export function createBackup(instanceDir: string, backupsDir: string, instanceId: string, note?: string): BackupItem {
  ensureDir(backupsDir);
  const now = Date.now();
  const name = `${instanceId}-${new Date(now).toISOString().replace(/[:.]/g, '-')}.zip`;
  const target = path.join(backupsDir, name);
  const zip = new AdmZip();
  const include = ['mods', 'config', 'saves', 'options.txt', 'servers.dat', 'resourcepacks', 'shaderpacks'];
  let size = 0;
  for (const entry of include) {
    const p = path.join(instanceDir, entry);
    if (!fs.existsSync(p)) continue;
    try {
      const stat = fs.statSync(p);
      if (stat.isDirectory()) {
        zip.addLocalFolder(p, entry);
      } else {
        zip.addLocalFile(p);
      }
      size += stat.size;
    } catch {
      /* ignore */
    }
  }
  zip.writeZip(target);
  const actual = fs.statSync(target).size;
  const item: BackupItem = {
    id: path.basename(name, '.zip'),
    name: note ? `手动备份 · ${note}` : '手动备份',
    createdAt: now,
    size: actual,
    note,
    file: target,
  };
  return item;
}

export function listBackups(backupsDir: string, instanceId: string): BackupItem[] {
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(backupsDir).filter((f) => f.startsWith(`${instanceId}-`) && f.endsWith('.zip'));
  } catch {
    return [];
  }
  return entries
    .map((f) => {
      const full = path.join(backupsDir, f);
      const stat = fs.statSync(full);
      return {
        id: path.basename(f, '.zip'),
        name: '实例备份',
        createdAt: stat.mtimeMs,
        size: stat.size,
        file: full,
      } satisfies BackupItem;
    })
    .sort((a, b) => b.createdAt - a.createdAt);
}

export function restoreBackup(instanceDir: string, backupFile: string): void {
  const zip = new AdmZip(backupFile);
  for (const entry of zip.getEntries()) {
    if (entry.isDirectory) continue;
    const target = path.join(instanceDir, entry.entryName);
    if (!target.startsWith(instanceDir)) continue;
    ensureDir(path.dirname(target));
    fs.writeFileSync(target, entry.getData());
  }
}

/** 资源浏览支持的种类 */
export type AssetKind = 'resourcepacks' | 'shaders' | 'saves' | 'screenshots';

/** 截图条目：path 为绝对路径，供渲染层直接预览 */
export interface ScreenshotItem {
  id: string;
  name: string;
  path: string;
  size: number;
}

/** 按种类推导 browseAssets 的精确返回类型 */
export type AssetList<K extends AssetKind> = K extends 'saves'
  ? SaveWorld[]
  : K extends 'screenshots'
    ? ScreenshotItem[]
    : ResourceItem[];

const ASSET_DIRS: Record<AssetKind, string> = {
  resourcepacks: 'resourcepacks',
  shaders: 'shaderpacks',
  saves: 'saves',
  screenshots: 'screenshots',
};

/** 读取文件大小，失败返回 0 */
function sizeOf(p: string): number {
  try {
    return fs.statSync(p).size;
  } catch {
    return 0;
  }
}

/** 列出资源包 / 光影包（本地已安装） */
function listResourceItems(dir: string, kind: 'resourcepacks' | 'shaders'): ResourceItem[] {
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(dir);
  } catch {
    return [];
  }
  return entries.map((name) => {
    const full = path.join(dir, name);
    return {
      id: `${kind}:${name}`,
      kind: kind === 'resourcepacks' ? 'resourcepack' : 'shader',
      name: name.replace(/\.(zip|jar)$/i, ''),
      slug: name,
      description: '',
      source: 'local',
      fileName: name,
      enabled: true,
      size: sizeOf(full),
      icon: IMAGE_EXTS.includes(path.extname(name).toLowerCase()) ? full : undefined,
      categories: [name.split('.').pop()?.toUpperCase() ?? ''],
    } satisfies ResourceItem;
  });
}

/** 列出存档（saves 下的世界目录） */
function listWorlds(dir: string): SaveWorld[] {
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(dir);
  } catch {
    return [];
  }
  const worlds: SaveWorld[] = [];
  for (const name of entries) {
    const full = path.join(dir, name);
    try {
      if (!fs.statSync(full).isDirectory()) continue;
    } catch {
      continue;
    }
    worlds.push({ id: name, name, version: '', size: sizeOf(full), gameMode: undefined });
  }
  return worlds;
}

/** 列出截图（仅图片文件），每项带绝对路径 */
function listScreenshots(dir: string): ScreenshotItem[] {
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(dir);
  } catch {
    return [];
  }
  return entries
    .filter((name) => IMAGE_EXTS.includes(path.extname(name).toLowerCase()))
    .map((name) => {
      const full = path.join(dir, name);
      return { id: name, name, path: full, size: sizeOf(full) };
    });
}

/** 浏览实例内的资源 / 存档 / 截图，返回类型由 kind 精确推导 */
export function browseAssets<K extends AssetKind>(instanceDir: string, kind: K): AssetList<K> {
  const dir = path.join(instanceDir, ASSET_DIRS[kind]);
  const result: ResourceItem[] | SaveWorld[] | ScreenshotItem[] =
    kind === 'saves'
      ? listWorlds(dir)
      : kind === 'screenshots'
        ? listScreenshots(dir)
        : listResourceItems(dir, kind === 'shaders' ? 'shaders' : 'resourcepacks');
  return result as unknown as AssetList<K>;
}

