import fs from 'node:fs';
import path from 'node:path';
import AdmZip from 'adm-zip';
import type { DownloadSource, LaunchStage } from '../../src/shared/types';
import { Downloader, mirror } from './downloader';
import { ensureDir, readJson, writeJson } from './paths';

export interface Rule {
  action: 'allow' | 'disallow';
  os?: { name?: string; arch?: string; version?: string };
  features?: Record<string, boolean>;
}

export interface DownloadArtifact {
  path?: string;
  url: string;
  sha1?: string;
  size?: number;
}

export interface Library {
  name: string;
  url?: string;
  downloads?: { artifact?: DownloadArtifact; classifiers?: Record<string, DownloadArtifact> };
  natives?: Record<string, string>;
  rules?: Rule[];
  extract?: { exclude?: string[] };
  checksums?: string[];
}

export type Arg = string | { rules?: Rule[]; value: string | string[] };

export interface VersionJson {
  id: string;
  type: string;
  mainClass: string;
  assets?: string;
  assetIndex?: { id: string; url: string; sha1?: string; size?: number };
  downloads?: { client?: DownloadArtifact; server?: DownloadArtifact };
  libraries: Library[];
  arguments?: { game?: Arg[]; jvm?: Arg[] };
  minecraftArguments?: string;
  javaVersion?: { component?: string; majorVersion?: number };
  inheritsFrom?: string;
  releaseTime?: string;
}

export interface VersionSummary {
  id: string;
  type: string;
  url: string;
  releaseTime: string;
  sha1?: string;
}

export interface Progress {
  stage: LaunchStage['stage'];
  detail: string;
  percent?: number;
  speed?: number;
  current?: number;
  total?: number;
}

export type ProgressFn = (p: Progress) => void;

const MC_RES = 'https://resources.download.minecraft.net';

export function currentOs(): 'windows' | 'osx' | 'linux' {
  if (process.platform === 'win32') return 'windows';
  if (process.platform === 'darwin') return 'osx';
  return 'linux';
}

export function ruleAllows(rules: Rule[] | undefined, features?: Record<string, boolean>): boolean {
  if (!rules || rules.length === 0) return true;
  let allowed = false;
  for (const rule of rules) {
    let matches = true;
    if (rule.os) {
      if (rule.os.name && rule.os.name !== currentOs()) matches = false;
      if (rule.os.arch && !rule.os.arch.includes(process.arch === 'arm64' ? 'arm64' : '64')) matches = false;
    }
    if (rule.features) {
      for (const [k, v] of Object.entries(rule.features)) {
        if ((features?.[k] ?? false) !== v) matches = false;
      }
    }
    if (matches) allowed = rule.action === 'allow';
  }
  return allowed;
}

function libraryPathFromName(name: string): string {
  const [group, artifact, version, classifier] = name.split(':');
  const groupPath = group.replace(/\./g, '/');
  const file = `${artifact}-${version}${classifier ? `-${classifier}` : ''}.jar`;
  return `${groupPath}/${artifact}/${version}/${file}`;
}

export class MojangClient {
  constructor(
    private source: DownloadSource,
    private metaDir: string,
    private localDir?: string
  ) {}

  private manifestCache(file: string): VersionSummary[] | null {
    const cached = readJson<{ at: number; data: VersionSummary[] } | null>(file, null);
    if (cached && Date.now() - cached.at < 30 * 60_000) return cached.data;
    return null;
  }

  async manifest(force = false): Promise<VersionSummary[]> {
    const file = path.join(this.metaDir, 'version_manifest_v2.json');
    if (!force) {
      const cached = this.manifestCache(file + '.cache');
      if (cached) return cached;
    }
    const dl = new Downloader(this.source, 1);
    const raw = await dl.fetchBuffer('https://piston-meta.mojang.com/mc/game/version_manifest_v2.json');
    const json = JSON.parse(raw.toString('utf8')) as { versions: VersionSummary[] };
    writeJson(file, json);
    writeJson(file + '.cache', { at: Date.now(), data: json.versions });
    return json.versions;
  }

  async versionSummary(id: string): Promise<VersionSummary | null> {
    const list = await this.manifest();
    return list.find((v) => v.id === id) ?? null;
  }

  async versionJson(id: string, seen = new Set<string>()): Promise<VersionJson> {
    if (seen.has(id)) throw new Error(`版本继承出现循环: ${id}`);
    seen.add(id);
    // 1. 本地 versions 目录（加载器安装器写入的版本）
    let json: VersionJson | null = null;
    if (this.localDir) {
      const localPath = path.join(this.localDir, 'versions', id, `${id}.json`);
      if (fs.existsSync(localPath)) json = readJson<VersionJson | null>(localPath, null);
    }
    // 2. 元数据缓存
    const cacheFile = path.join(this.metaDir, `version-${id}.json`);
    if (!json) json = readJson<VersionJson | null>(cacheFile, null);
    if (!json) {
      const summary = await this.versionSummary(id);
      const url = summary?.url ?? `https://piston-meta.mojang.com/v1/packages/unknown/${id}.json`;
      const dl = new Downloader(this.source, 1);
      const raw = await dl.fetchBuffer(url);
      json = JSON.parse(raw.toString('utf8')) as VersionJson;
      writeJson(cacheFile, json);
    }
    if (json.inheritsFrom) {
      const parent = await this.versionJson(json.inheritsFrom, seen);
      json = mergeVersions(parent, json);
    }
    return json;
  }
}

/** 子版本覆盖父版本：libraries 追加、参数拼接、其余字段子优先 */
export function mergeVersions(parent: VersionJson, child: VersionJson): VersionJson {
  const merged: VersionJson = {
    ...parent,
    ...child,
    libraries: [...(parent.libraries ?? []), ...(child.libraries ?? [])],
    arguments: {
      game: [...(parent.arguments?.game ?? []), ...(child.arguments?.game ?? [])],
      jvm: [...(parent.arguments?.jvm ?? []), ...(child.arguments?.jvm ?? [])],
    },
    assetIndex: child.assetIndex ?? parent.assetIndex,
    assets: child.assets ?? parent.assets,
    downloads: { ...(parent.downloads ?? {}), ...(child.downloads ?? {}) },
    javaVersion: child.javaVersion ?? parent.javaVersion,
    inheritsFrom: undefined,
    id: child.id,
  };
  if (!merged.arguments?.game?.length) merged.arguments = undefined;
  return merged;
}

export interface InstallResult {
  versionJson: VersionJson;
  versionDir: string;
  clientJar: string;
  nativesDir: string;
  assetsDir: string;
  librariesDir: string;
}

function withArch(nativeKey: string): string {
  return nativeKey.replace('${arch}', process.arch === 'arm64' ? 'arm64' : '64');
}

export async function installVersion(opts: {
  id: string;
  gameDir: string;
  metaDir: string;
  source: DownloadSource;
  concurrency: number;
  onProgress?: ProgressFn;
}): Promise<InstallResult> {
  const { id, gameDir, metaDir, source, concurrency, onProgress } = opts;
  const client = new MojangClient(source, metaDir, gameDir);
  const versionJson = await client.versionJson(id);

  const versionDir = path.join(gameDir, 'versions', id);
  const librariesDir = path.join(gameDir, 'libraries');
  const assetsDir = path.join(gameDir, 'assets');
  const nativesDir = path.join(versionDir, 'natives');
  ensureDir(versionDir);
  ensureDir(librariesDir);
  ensureDir(assetsDir);
  ensureDir(nativesDir);

  writeJson(path.join(versionDir, `${id}.json`), versionJson);

  const dl = new Downloader(source, concurrency);
  dl.onProgress = (p) => onProgress?.({ stage: 'downloading', ...p });

  // 1. 客户端 jar
  const clientJar = path.join(versionDir, `${id}.jar`);
  const clientArtifact = versionJson.downloads?.client;
  if (!fs.existsSync(clientJar)) {
    onProgress?.({ stage: 'downloading', detail: '下载客户端 jar', percent: 4 });
    dl.percentRange = [2, 6];
    const url = clientArtifact?.url ?? `https://piston-data.mojang.com/version/${id}/client`;
    await dl.run([{ url, dest: clientJar, sha1: clientArtifact?.sha1, size: clientArtifact?.size }], '客户端 jar');
  }

  // 2. 依赖库
  onProgress?.({ stage: 'downloading', detail: '解析依赖库', percent: 8 });
  const libTasks = [];
  const nativeTasks: { lib: Library; artifact: DownloadArtifact; key: string }[] = [];
  for (const lib of versionJson.libraries ?? []) {
    if (!ruleAllows(lib.rules)) continue;
    const art = lib.downloads?.artifact;
    if (art) {
      const rel = art.path ?? libraryPathFromName(lib.name);
      libTasks.push({ url: art.url, dest: path.join(librariesDir, rel), sha1: art.sha1, size: art.size, optional: true });
    } else if (!lib.downloads && lib.url && lib.name) {
      const rel = libraryPathFromName(lib.name);
      libTasks.push({ url: lib.url + rel, dest: path.join(librariesDir, rel), optional: true });
    }
    if (lib.natives?.windows) {
      const key = withArch(lib.natives.windows);
      const cls = lib.downloads?.classifiers?.[key];
      if (cls?.url) {
        const rel = cls.path ?? `${libraryPathFromName(lib.name).replace(/\.jar$/, '')}-${key}.jar`;
        nativeTasks.push({ lib, artifact: { ...cls, path: rel }, key });
        libTasks.push({ url: cls.url, dest: path.join(librariesDir, rel), sha1: cls.sha1, size: cls.size, optional: true });
      }
    }
    // 1.19+ 的 natives 作为独立库出现：org.lwjgl:lwjgl-glfw:3.3.1:natives-windows
    // 注意区分 natives-windows / natives-windows-x86 / natives-windows-arm64，避免 32 位 DLL 覆盖 64 位
    const classifier = lib.name.split(':')[3];
    const wanted = process.arch === 'arm64' ? 'natives-windows-arm64' : 'natives-windows';
    if (classifier === wanted && lib.downloads?.artifact) {
      nativeTasks.push({ lib, artifact: lib.downloads.artifact, key: classifier });
    }
  }
  dl.percentRange = [6, 16];
  await dl.run(libTasks, '下载依赖库');

  // 3. 资源索引与资源文件
  const assetIndex = versionJson.assetIndex;
  if (assetIndex?.url) {
    const indexPath = path.join(assetsDir, 'indexes', `${assetIndex.id}.json`);
    if (!fs.existsSync(indexPath)) {
      onProgress?.({ stage: 'downloading', detail: '下载资源索引', percent: 16 });
      const buf = await dl.fetchBuffer(assetIndex.url);
      writeJson(indexPath, JSON.parse(buf.toString('utf8')));
    }
    const index = readJson<{ objects: Record<string, { hash: string; size: number }> }>(indexPath, { objects: {} });
    const tasks = Object.values(index.objects ?? {}).map((o) => ({
      url: `${MC_RES}/${o.hash.slice(0, 2)}/${o.hash}`,
      dest: path.join(assetsDir, 'objects', o.hash.slice(0, 2), o.hash),
      sha1: o.hash,
      size: o.size,
    }));
    if (tasks.length) {
      onProgress?.({ stage: 'downloading', detail: `下载资源文件（${tasks.length}）`, percent: 18 });
      dl.percentRange = [18, 88];
      await dl.run(tasks, '资源文件');
    }

    const legacy = versionJson.assets;
    if (legacy === 'virtual' || legacy === 'map_to_resources') {
      const targetRoot = legacy === 'virtual' ? path.join(assetsDir, 'virtual', assetIndex.id) : path.join(gameDir, 'resources');
      for (const [name, o] of Object.entries(index.objects ?? {})) {
        const target = path.join(targetRoot, name);
        if (fs.existsSync(target)) continue;
        const src = path.join(assetsDir, 'objects', o.hash.slice(0, 2), o.hash);
        if (!fs.existsSync(src)) continue;
        ensureDir(path.dirname(target));
        fs.copyFileSync(src, target);
      }
    }
  }

  // 4. 解压 natives
  onProgress?.({ stage: 'extracting', detail: '解压 Natives', percent: 92 });
  for (const { lib, artifact } of nativeTasks) {
    const zipPath = path.join(librariesDir, artifact.path ?? '');
    if (!fs.existsSync(zipPath)) continue;
    try {
      const zip = new AdmZip(zipPath);
      for (const entry of zip.getEntries()) {
        if (entry.isDirectory) continue;
        const name = entry.entryName;
        if (name.startsWith('META-INF/')) continue;
        if (lib.extract?.exclude?.some((ex) => name.startsWith(ex))) continue;
        const target = path.join(nativesDir, path.basename(name));
        fs.writeFileSync(target, entry.getData());
      }
    } catch {
      /* 单个 natives 解压失败不阻断 */
    }
  }

  return { versionJson, versionDir, clientJar, nativesDir, assetsDir, librariesDir };
}

export function classpathOf(versionJson: VersionJson, librariesDir: string, clientJar: string, features?: Record<string, boolean>): { classpath: string[]; missing: string[] } {
  const byKey = new Map<string, string>();
  const missing: string[] = [];
  for (const lib of versionJson.libraries ?? []) {
    if (!ruleAllows(lib.rules, features)) continue;
    const art = lib.downloads?.artifact;
    if (!art) continue;
    const [group, artifact, , classifier] = lib.name.split(':');
    // 带 natives 分类器的库只解压到 natives 目录，不进 classpath，否则会覆盖同名主库
    if (classifier && /^natives/i.test(classifier)) continue;
    const key = `${group}:${artifact}`;
    const rel = art.path ?? libraryPathFromName(lib.name);
    const abs = path.join(librariesDir, rel);
    if (!fs.existsSync(abs)) missing.push(lib.name);
    byKey.set(key, abs);
  }
  const list = [...byKey.values()];
  if (fs.existsSync(clientJar)) list.push(clientJar);
  return { classpath: list, missing };
}

export function resolveArgs(args: Arg[] | undefined, values: Record<string, string>, features?: Record<string, boolean>): string[] {
  if (!args) return [];
  const out: string[] = [];
  for (const arg of args) {
    if (typeof arg === 'string') {
      out.push(substitute(arg, values));
    } else if (ruleAllows(arg.rules, features)) {
      const list = Array.isArray(arg.value) ? arg.value : [arg.value];
      for (const v of list) out.push(substitute(v, values));
    }
  }
  return out;
}

export function substitute(input: string, values: Record<string, string>): string {
  return input.replace(/\$\{([^}]+)\}/g, (m, key: string) => values[key] ?? m);
}

export { mirror, MC_RES };
