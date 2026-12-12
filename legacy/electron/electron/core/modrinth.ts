import fs from 'node:fs';
import path from 'node:path';
import AdmZip from 'adm-zip';
import type { ModpackResult, ResourceItem, ResourceKind } from '../../src/shared/types';
import { ensureDir } from './paths';

const API = 'https://api.modrinth.com/v2';
const UA = 'LivelyCraftLauncher/0.1 (github.com/lively-craft/lcl)';

const TYPE_MAP: Record<ResourceKind, string> = {
  mod: 'mod',
  resourcepack: 'resourcepack',
  shader: 'shader',
  world: 'datapack',
  modpack: 'modpack',
};

const DIR_MAP: Record<ResourceKind, string> = {
  mod: 'mods',
  resourcepack: 'resourcepacks',
  shader: 'shaderpacks',
  world: 'datapacks',
  modpack: 'modpacks',
};

async function get<T>(url: string): Promise<T> {
  const res = await fetch(url, { headers: { 'user-agent': UA } });
  if (!res.ok) throw new Error(`Modrinth ${res.status}: ${url}`);
  return (await res.json()) as T;
}

interface Hit {
  project_id: string;
  slug: string;
  title: string;
  description: string;
  icon_url?: string;
  downloads: number;
  follows: number;
  categories: string[];
  versions: string[];
  project_type: string;
  author?: string;
  date_modified?: string;
}

interface MVersion {
  id: string;
  project_id: string;
  name: string;
  version_number: string;
  game_versions: string[];
  loaders: string[];
  version_type: string;
  date_published: string;
  files: { url: string; filename: string; size: number; primary: boolean; hashes: { sha1: string } }[];
  dependencies: { version_id?: string; project_id?: string; dependency_type: 'required' | 'optional' | 'incompatible' | 'embedded' }[];
}

export function mapHit(hit: Hit, kind: ResourceKind): ResourceItem {
  return {
    id: hit.project_id,
    kind,
    name: hit.title,
    slug: hit.slug,
    description: hit.description,
    source: 'modrinth',
    icon: hit.icon_url,
    downloads: hit.downloads,
    follows: hit.follows,
    categories: hit.categories?.slice(0, 4),
    loaders: hit.categories?.filter((c) => ['fabric', 'forge', 'neoforge', 'quilt'].includes(c)),
    gameVersions: hit.versions?.slice(0, 6),
    author: hit.author,
  };
}

export async function search(query: {
  kind: ResourceKind;
  q: string;
  gameVersion?: string;
  loader?: string;
  offset?: number;
  limit?: number;
}): Promise<{ items: ResourceItem[]; total: number }> {
  const facets: string[][] = [[`project_type:${TYPE_MAP[query.kind] ?? 'mod'}`]];
  if (query.gameVersion) facets.push([`versions:${query.gameVersion}`]);
  if (query.loader) facets.push([`categories:${query.loader}`]);
  const params = new URLSearchParams({
    query: query.q ?? '',
    facets: JSON.stringify(facets),
    limit: String(query.limit ?? 20),
    offset: String(query.offset ?? 0),
    index: query.q ? 'relevance' : 'downloads',
  });
  const data = await get<{ hits: Hit[]; total_hits: number }>(`${API}/search?${params.toString()}`);
  return { items: data.hits.map((h) => mapHit(h, query.kind)), total: data.total_hits };
}

export async function projectVersions(projectId: string, opts: { gameVersion?: string; loader?: string } = {}): Promise<MVersion[]> {
  const params = new URLSearchParams();
  if (opts.gameVersion) params.set('game_versions', JSON.stringify([opts.gameVersion]));
  if (opts.loader) params.set('loaders', JSON.stringify([opts.loader]));
  const list = await get<MVersion[]>(`${API}/project/${projectId}/version?${params.toString()}`);
  return list.sort((a, b) => Number(b.version_type === 'release') - Number(a.version_type === 'release'));
}

export interface InstallOutcome {
  installed: string[];
  missingDeps: ResourceItem[];
}

async function downloadFile(url: string, dest: string): Promise<number> {
  const res = await fetch(url, { headers: { 'user-agent': UA } });
  if (!res.ok) throw new Error(`下载失败 ${res.status}`);
  const buf = Buffer.from(await res.arrayBuffer());
  ensureDir(path.dirname(dest));
  fs.writeFileSync(dest, buf);
  return buf.length;
}

export async function checkDependencies(input: {
  projectId: string;
  gameVersion?: string;
  loader?: string;
  instanceDir: string;
}): Promise<ResourceItem[]> {
  const versions = await projectVersions(input.projectId, { gameVersion: input.gameVersion, loader: input.loader });
  const version = versions[0];
  if (!version) return [];
  const modsDir = path.join(input.instanceDir, 'mods');
  const installed = new Set<string>();
  try {
    for (const f of fs.readdirSync(modsDir)) installed.add(f.toLowerCase());
  } catch {
    /* 目录不存在 */
  }
  const missing: ResourceItem[] = [];
  for (const dep of version.dependencies ?? []) {
    if (dep.dependency_type !== 'required') continue;
    if (dep.version_id) {
      try {
        const v = await get<MVersion>(`${API}/version/${dep.version_id}`);
        const file = v.files.find((f) => f.primary) ?? v.files[0];
        if (file && !installed.has(file.filename.toLowerCase())) {
          missing.push({
            id: v.project_id,
            kind: 'mod',
            name: v.name.split(' ')[0],
            slug: v.project_id,
            description: `前置依赖：${v.name}`,
            source: 'modrinth',
            fileName: file.filename,
            size: file.size,
            version: v.version_number,
          });
        }
      } catch {
        /* ignore */
      }
    } else if (dep.project_id) {
      try {
        const project = await get<{ title: string; slug: string; description: string; icon_url?: string }>(`${API}/project/${dep.project_id}`);
        const versions = await projectVersions(dep.project_id, { gameVersion: input.gameVersion, loader: input.loader });
        const file = versions[0]?.files.find((f) => f.primary);
        missing.push({
          id: dep.project_id,
          kind: 'mod',
          name: project.title,
          slug: project.slug,
          description: project.description,
          source: 'modrinth',
          icon: project.icon_url,
          fileName: file?.filename,
          version: versions[0]?.version_number,
        });
      } catch {
        /* ignore */
      }
    }
  }
  return missing;
}

export async function installResource(input: {
  projectId: string;
  kind: ResourceKind;
  instanceDir: string;
  gameVersion?: string;
  loader?: string;
}): Promise<{ fileName: string; version: string }> {
  const versions = await projectVersions(input.projectId, { gameVersion: input.gameVersion, loader: input.loader });
  const version = versions[0];
  if (!version) throw new Error('没有找到与当前版本兼容的文件');
  const file = version.files.find((f) => f.primary) ?? version.files[0];
  if (!file) throw new Error('该版本没有可下载文件');
  const dir = ensureDir(path.join(input.instanceDir, DIR_MAP[input.kind] ?? 'mods'));
  await downloadFile(file.url, path.join(dir, file.filename));
  return { fileName: file.filename, version: version.version_number };
}

export interface MrpackInfo {
  name: string;
  versionId: string;
  loader: string;
  loaderVersion?: string;
  files: { path: string; url: string; size: number; client: boolean; server: boolean }[];
  overrides: string[];
}

/** 下载整合包并解析 modrinth.index.json，同时返回原始 mrpack（zip）Buffer 供解压 overrides */
export async function fetchModpack(projectId: string, gameVersion?: string): Promise<{ info: MrpackInfo; buffer: Buffer }> {
  const versions = await projectVersions(projectId, { gameVersion });
  const version = versions.find((v) => v.files.some((f) => f.filename.endsWith('.mrpack'))) ?? versions[0];
  if (!version) throw new Error('没有找到整合包文件');
  const file = version.files.find((f) => f.filename.endsWith('.mrpack')) ?? version.files[0];
  const res = await fetch(file.url, { headers: { 'user-agent': UA } });
  if (!res.ok) throw new Error(`整合包下载失败 ${res.status}`);
  const buf = Buffer.from(await res.arrayBuffer());
  const zip = new AdmZip(buf);
  const indexEntry = zip.getEntry('modrinth.index.json');
  if (!indexEntry) throw new Error('不是有效的 mrpack 文件');
  const index = JSON.parse(indexEntry.getData().toString('utf8')) as {
    name: string;
    versionId: string;
    dependencies: Record<string, string>;
    files: { path: string; downloads: string[]; fileSize: number; env?: { client?: string; server?: string } }[];
  };
  const loaderKey = Object.keys(index.dependencies).find((k) => k !== 'minecraft');
  // overrides 记录压缩包内的覆盖文件路径（overrides/、client-overrides/、server-overrides/）
  const overridePrefixes = ['overrides/', 'client-overrides/', 'server-overrides/'];
  const overrides = zip
    .getEntries()
    .filter((e) => !e.isDirectory && overridePrefixes.some((p) => normalizeEntry(e.entryName).startsWith(p)))
    .map((e) => normalizeEntry(e.entryName));
  return {
    buffer: buf,
    info: {
      name: index.name,
      versionId: index.versionId,
      loader: loaderKey?.replace('-loader', '') ?? 'vanilla',
      loaderVersion: loaderKey ? index.dependencies[loaderKey] : undefined,
      files: index.files.map((f) => ({
        path: f.path,
        url: f.downloads[0],
        size: f.fileSize,
        client: f.env?.client !== 'unsupported',
        server: f.env?.server !== 'unsupported',
      })),
      overrides,
    },
  };
}

/** zip 内路径统一为正斜杠 */
function normalizeEntry(name: string): string {
  return name.replace(/\\/g, '/');
}

/**
 * 把 zip 内相对路径安全解析到 baseDir 下：
 * 拒绝绝对路径、盘符、包含 `..` 的路径，越界时返回 null。
 */
function resolveInside(baseDir: string, relative: string): string | null {
  const norm = normalizeEntry(relative);
  if (!norm || norm.startsWith('/') || /^[a-zA-Z]:/.test(norm) || norm.includes('\0')) return null;
  if (norm.split('/').includes('..')) return null;
  const target = path.resolve(baseDir, norm);
  const rel = path.relative(baseDir, target);
  if (!rel || rel.startsWith('..') || path.isAbsolute(rel)) return null;
  return target;
}

/**
 * 解压 mrpack 中的覆盖文件到目标目录：
 * instance 模式解压 overrides/ + client-overrides/，server 模式解压 overrides/ + server-overrides/。
 * 返回成功写出的文件数；不安全或单个失败的文件会被跳过。
 */
export async function extractOverrides(buffer: Buffer, targetDir: string, mode: 'instance' | 'server'): Promise<number> {
  const zip = new AdmZip(buffer);
  const prefixes = mode === 'server' ? ['overrides/', 'server-overrides/'] : ['overrides/', 'client-overrides/'];
  const base = ensureDir(targetDir);
  let extracted = 0;
  for (const entry of zip.getEntries()) {
    if (entry.isDirectory) continue;
    const name = normalizeEntry(entry.entryName);
    const prefix = prefixes.find((p) => name.startsWith(p));
    if (!prefix) continue;
    const relative = name.slice(prefix.length);
    const dest = resolveInside(base, relative);
    if (!dest) continue;
    try {
      ensureDir(path.dirname(dest));
      fs.writeFileSync(dest, entry.getData());
      extracted++;
    } catch {
      /* 单个覆盖文件失败不影响其余文件 */
    }
  }
  return extracted;
}

/** 整合包文件下载结果统计 */
export interface ModpackDownloadResult {
  /** 成功下载的文件数 */
  downloaded: number;
  /** 下载失败的文件数 */
  failed: number;
}

/** 并发下载整合包文件（默认 8 并发）；单个文件失败不中断，返回成功/失败计数 */
export async function downloadModpackFiles(
  info: MrpackInfo,
  targetDir: string,
  mode: 'instance' | 'server',
  onProgress?: (done: number, total: number) => void
): Promise<ModpackDownloadResult> {
  const files = info.files.filter((f) => (mode === 'server' ? f.server : f.client));
  let done = 0;
  let downloaded = 0;
  let failed = 0;
  const concurrency = 8;
  const queue = [...files];
  await Promise.all(
    Array.from({ length: Math.min(concurrency, queue.length) }, async () => {
      for (;;) {
        const f = queue.shift();
        if (!f) return;
        try {
          await downloadFile(f.url, path.join(targetDir, f.path));
          downloaded++;
        } catch {
          // 单个文件失败继续，最后统一计数返回
          failed++;
        }
        done++;
        onProgress?.(done, files.length);
      }
    })
  );
  return { downloaded, failed };
}

export async function searchModpacks(q: string, source: 'modrinth' | 'curseforge' = 'modrinth'): Promise<ModpackResult[]> {
  if (source === 'curseforge') return [];
  const { items } = await search({ kind: 'modpack', q, limit: 12 });
  return items.map((i) => ({
    id: i.id,
    name: i.name,
    source: 'modrinth' as const,
    icon: i.icon,
    description: i.description,
    downloads: i.downloads,
    gameVersions: i.gameVersions ?? [],
    loaders: i.loaders ?? [],
    version: i.gameVersions?.[0],
  }));
}
