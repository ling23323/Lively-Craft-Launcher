import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import type { Instance, LoaderType } from '../../src/shared/types';
import { Downloader } from './downloader';
import { ensureDir, writeJson } from './paths';

export interface LoaderResult {
  versionId: string;
  installed: boolean;
  detail?: string;
}

/** 生成加载器版本 ID（与官方 / 社区启动器保持一致的可读形式） */
export function loaderVersionId(loader: LoaderType, mcVersion: string, loaderVersion?: string): string {
  switch (loader) {
    case 'fabric':
      return `fabric-loader-${loaderVersion ?? 'latest'}-${mcVersion}`;
    case 'quilt':
      return `quilt-loader-${loaderVersion ?? 'latest'}-${mcVersion}`;
    case 'forge':
      return `${mcVersion}-forge-${loaderVersion ?? 'latest'}`;
    case 'neoforge':
      return `neoforge-${loaderVersion ?? 'latest'}`;
    case 'optifine':
      return `${mcVersion}-OptiFine_${loaderVersion ?? 'latest'}`;
    default:
      return mcVersion;
  }
}

function versionJsonPath(rootDir: string, id: string): string {
  return path.join(rootDir, 'versions', id, `${id}.json`);
}

async function fetchJson<T>(url: string): Promise<T> {
  const res = await fetch(url, { headers: { 'user-agent': 'LivelyCraftLauncher/0.1' } });
  if (!res.ok) throw new Error(`${res.status} ${url}`);
  return (await res.json()) as T;
}

async function installFabricLike(kind: 'fabric' | 'quilt', mcVersion: string, loaderVersion: string | undefined, rootDir: string): Promise<LoaderResult> {
  let loader = loaderVersion;
  if (!loader) {
    const meta =
      kind === 'fabric'
        ? await fetchJson<{ loader: { version: string; stable: boolean } }[]>(`https://meta.fabricmc.net/v2/versions/loader/${encodeURIComponent(mcVersion)}`)
        : await fetchJson<{ loader: { version: string } }[]>(`https://meta.quiltmc.org/v3/versions/loader/${encodeURIComponent(mcVersion)}`);
    const first = meta.map((m) => m.loader).find((l) => ('stable' in l ? l.stable : true)) ?? meta[0]?.loader;
    if (!first) throw new Error(`${kind} 没有适配 ${mcVersion} 的加载器`);
    loader = first.version;
  }
  const id = loaderVersionId(kind, mcVersion, loader);
  const target = versionJsonPath(rootDir, id);
  if (fs.existsSync(target)) return { versionId: id, installed: true };

  const url =
    kind === 'fabric'
      ? `https://meta.fabricmc.net/v2/versions/loader/${encodeURIComponent(mcVersion)}/${encodeURIComponent(loader)}/profile/json`
      : `https://meta.quiltmc.org/v3/versions/loader/${encodeURIComponent(mcVersion)}/${encodeURIComponent(loader)}/profile/json`;
  const profile = await fetchJson<Record<string, unknown>>(url);
  writeJson(target, { ...profile, id });
  return { versionId: id, installed: true };
}

async function installForgeLike(
  kind: 'forge' | 'neoforge',
  mcVersion: string,
  loaderVersion: string | undefined,
  rootDir: string,
  javaExe: string | undefined,
  onDetail?: (text: string) => void
): Promise<LoaderResult> {
  let loader = loaderVersion;
  if (!loader) {
    if (kind === 'forge') {
      const promos = await fetchJson<{ promos: Record<string, string> }>('https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json');
      loader = promos.promos[`${mcVersion}-recommended`] ?? promos.promos[`${mcVersion}-latest`];
      if (!loader) throw new Error(`Forge 没有适配 ${mcVersion} 的版本`);
    } else {
      const meta = await fetchJson<{ versions: string[] }>('https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge');
      const prefix = mcVersion.startsWith('1.') ? mcVersion.replace('1.', '') : mcVersion;
      loader = meta.versions.filter((v) => v.startsWith(`${prefix}.`)).slice(-1)[0] ?? meta.versions.slice(-1)[0];
    }
  }
  const id = loaderVersionId(kind, mcVersion, loader);
  if (fs.existsSync(versionJsonPath(rootDir, id))) return { versionId: id, installed: true };
  if (!javaExe) throw new Error(`安装 ${kind} 需要可用的 Java，请先在设置中选择`);

  const installerUrl =
    kind === 'forge'
      ? `https://maven.minecraftforge.net/net/minecraftforge/forge/${mcVersion}-${loader}/forge-${mcVersion}-${loader}-installer.jar`
      : `https://maven.neoforged.net/releases/net/neoforged/neoforge/${loader}/neoforge-${loader}-installer.jar`;
  const workDir = ensureDir(path.join(rootDir, 'installers'));
  const installerPath = path.join(workDir, path.basename(installerUrl));
  onDetail?.(`下载 ${kind} 安装器`);
  const dl = new Downloader('bmclapi', 1);
  const buf = await dl.fetchBuffer(installerUrl);
  fs.writeFileSync(installerPath, buf);

  onDetail?.(`运行 ${kind} 安装器（可能需要几分钟）`);
  const proc = spawnSync(javaExe, ['-jar', installerPath, '--installClient', rootDir], {
    encoding: 'utf8',
    windowsHide: true,
    timeout: 10 * 60_000,
  });
  void proc;

  const found = findInstalledVersion(rootDir, kind, mcVersion, loader);
  if (!found) throw new Error(`${kind} 安装器没有生成版本文件`);
  return { versionId: found, installed: true };
}

function findInstalledVersion(rootDir: string, kind: 'forge' | 'neoforge', mcVersion: string, loader: string): string | null {
  const dir = path.join(rootDir, 'versions');
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(dir);
  } catch {
    return null;
  }
  const candidates = entries.filter((e) => {
    if (!fs.existsSync(path.join(dir, e, `${e}.json`))) return false;
    if (kind === 'forge') return e.startsWith(`${mcVersion}-forge`) || e.startsWith(`forge-${mcVersion}`);
    return /^neoforge-/i.test(e);
  });
  if (!candidates.length) return null;
  if (kind === 'neoforge') {
    const exact = candidates.find((c) => c.includes(loader));
    return exact ?? candidates[candidates.length - 1];
  }
  return candidates.find((c) => c.includes(loader)) ?? candidates[candidates.length - 1];
}

/** 准备实例对应的可启动版本（写入 versions/<id>/<id>.json），返回版本 ID */
export async function prepareLoader(
  instance: Instance,
  rootDir: string,
  javaExe?: string,
  onDetail?: (text: string) => void
): Promise<LoaderResult> {
  switch (instance.loader) {
    case 'fabric':
    case 'quilt':
      return installFabricLike(instance.loader, instance.version, instance.loaderVersion, rootDir);
    case 'forge':
    case 'neoforge':
      return installForgeLike(instance.loader, instance.version, instance.loaderVersion, rootDir, javaExe, onDetail);
    default:
      return { versionId: instance.version, installed: true };
  }
}
