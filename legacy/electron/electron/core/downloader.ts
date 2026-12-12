import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import type { DownloadSource } from '../../src/shared/types';
import { ensureDir } from './paths';

const HOSTS = {
  manifest: 'https://piston-meta.mojang.com/mc/game/version_manifest_v2.json',
  libraries: 'https://libraries.minecraft.net/',
  assets: 'https://resources.download.minecraft.net/',
  piston: 'https://piston-data.mojang.com/',
  meta: 'https://launchermeta.mojang.com/',
  fabric: 'https://meta.fabricmc.net/',
  quilt: 'https://meta.quiltmc.org/',
  mavenForge: 'https://maven.minecraftforge.net/',
  mavenNeo: 'https://maven.neoforged.net/releases/',
};

export function mirror(url: string, source: DownloadSource): string {
  if (source === 'official') return url;
  if (source === 'mirror') return url;
  return url
    .replace('https://piston-meta.mojang.com/mc/game/version_manifest_v2.json', 'https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json')
    .replace('https://piston-meta.mojang.com/mc/game/version_manifest.json', 'https://bmclapi2.bangbang93.com/mc/game/version_manifest.json')
    .replace('https://libraries.minecraft.net/', 'https://bmclapi2.bangbang93.com/maven/')
    .replace('https://resources.download.minecraft.net/', 'https://bmclapi2.bangbang93.com/assets/')
    .replace('https://piston-data.mojang.com/', 'https://bmclapi2.bangbang93.com/')
    .replace('https://launchermeta.mojang.com/', 'https://bmclapi2.bangbang93.com/');
}

export function sha1Of(buf: Buffer): string {
  return crypto.createHash('sha1').update(buf).digest('hex');
}

export function sha1File(file: string): string | null {
  try {
    return crypto.createHash('sha1').update(fs.readFileSync(file)).digest('hex');
  } catch {
    return null;
  }
}

export interface DownloadProgress {
  current: number;
  total: number;
  bytes: number;
  speed: number;
  detail: string;
  percent: number;
}

export interface DownloadTask {
  url: string;
  dest: string;
  sha1?: string;
  size?: number;
  optional?: boolean;
  extract?: boolean;
}

export class Downloader {
  private downloaded = 0;
  private lastReport = 0;
  private startAt = Date.now();
  onProgress?: (p: DownloadProgress) => void;
  cancelled = false;
  /** 该下载器在整体安装进度中占用的百分比区间 */
  percentRange: [number, number] = [0, 100];

  constructor(
    private source: DownloadSource,
    private concurrency = 16
  ) {}

  cancel() {
    this.cancelled = true;
  }

  private report(current: number, total: number, detail: string) {
    const now = Date.now();
    if (now - this.lastReport < 220 && current !== total) return;
    this.lastReport = now;
    const elapsed = Math.max(1, now - this.startAt) / 1000;
    const ratio = total > 0 ? current / total : 0;
    const [from, to] = this.percentRange;
    this.onProgress?.({
      current,
      total,
      bytes: this.downloaded,
      speed: this.downloaded / elapsed,
      detail,
      percent: from + (to - from) * ratio,
    });
  }

  async fetchBuffer(url: string, attempts = 3): Promise<Buffer> {
    // 镜像失败时回退到官方地址，避免单点故障
    const urls = [mirror(url, this.source)];
    if (this.source !== 'official') urls.push(url);
    let lastErr: unknown = null;
    for (const candidate of urls) {
      for (let i = 0; i < attempts; i++) {
        try {
          const res = await fetch(candidate, {
            headers: { 'user-agent': 'LivelyCraftLauncher/0.1 (https://github.com/lively-craft)' },
            signal: AbortSignal.timeout(60_000),
          });
          if (!res.ok) throw new Error(`HTTP ${res.status}`);
          return Buffer.from(await res.arrayBuffer());
        } catch (e) {
          lastErr = e;
          await new Promise((r) => setTimeout(r, 300 * (i + 1)));
        }
      }
    }
    throw new Error(`下载失败 ${url}: ${(lastErr as Error)?.message ?? ''}`);
  }

  private async downloadOne(task: DownloadTask): Promise<void> {
    if (this.cancelled) throw new Error('已取消');
    if (!task.sha1 && !task.size && fs.existsSync(task.dest)) return;
    if (fs.existsSync(task.dest)) {
      const size = fs.statSync(task.dest).size;
      if (task.size && size === task.size) {
        this.downloaded += size;
        return;
      }
      if (!task.size && task.sha1 && sha1File(task.dest) === task.sha1) return;
    }
    ensureDir(path.dirname(task.dest));
    const buf = await this.fetchBuffer(task.url);
    if (task.sha1 && sha1Of(buf) !== task.sha1) {
      throw new Error(`文件校验失败: ${path.basename(task.dest)}`);
    }
    const tmp = `${task.dest}.part-${process.pid}`;
    fs.writeFileSync(tmp, buf);
    fs.renameSync(tmp, task.dest);
    this.downloaded += buf.length;
  }

  async run(tasks: DownloadTask[], detail: string): Promise<void> {
    const queue = [...tasks];
    let done = 0;
    const total = queue.length;
    this.startAt = Date.now();
    this.downloaded = 0;
    this.report(0, total, detail);
    const workers = Array.from({ length: Math.min(this.concurrency, Math.max(1, total)) }, async () => {
      for (;;) {
        const task = queue.shift();
        if (!task || this.cancelled) return;
        try {
          await this.downloadOne(task);
        } catch (e) {
          if (!task.optional) throw e;
        }
        done++;
        this.report(done, total, detail);
      }
    });
    await Promise.all(workers);
    this.report(total, total, detail);
  }
}
