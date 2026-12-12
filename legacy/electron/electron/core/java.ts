import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

export interface JavaRuntime {
  path: string;
  version: string;
  major: number;
  vendor: string;
  arch: 'x64' | 'x86' | 'arm64';
  source: 'auto' | 'manual' | 'bundled';
  supported: boolean;
}

function majorOf(version: string): number {
  const v = version.replace(/^1\./, '1.').trim();
  if (v.startsWith('1.8')) return 8;
  const first = v.split(/[._-]/)[0];
  const n = Number.parseInt(first, 10);
  return Number.isFinite(n) ? n : 0;
}

function archOf(javaPath: string): JavaRuntime['arch'] {
  try {
    const release = fs.readFileSync(path.join(path.dirname(path.dirname(javaPath)), 'release'), 'utf8');
    if (/aarch64|arm64/i.test(release)) return 'arm64';
  } catch {
    /* ignore */
  }
  return process.arch === 'arm64' ? 'arm64' : 'x64';
}

function vendorOf(javaPath: string, release?: string): string {
  const text = release ?? '';
  if (/Adoptium|Temurin/i.test(text) || /Temurin/i.test(javaPath)) return 'Eclipse Adoptium';
  if (/Microsoft/i.test(text) || /Microsoft/i.test(javaPath)) return 'Microsoft';
  if (/Zulu/i.test(text) || /Zulu/i.test(javaPath)) return 'Azul Zulu';
  if (/Corretto/i.test(text) || /Corretto/i.test(javaPath)) return 'Amazon Corretto';
  if (/Semeru|IBM/i.test(text)) return 'IBM Semeru';
  if (/BellSoft|Liberica/i.test(text)) return 'BellSoft Liberica';
  if (/GraalVM/i.test(text)) return 'GraalVM';
  if (/Oracle/i.test(javaPath) || /Java\\jdk/i.test(javaPath)) return 'Oracle';
  return 'OpenJDK';
}

function fromReleaseFile(javaExe: string): JavaRuntime | null {
  const home = path.dirname(path.dirname(javaExe));
  const releaseFile = path.join(home, 'release');
  if (!fs.existsSync(releaseFile)) return null;
  const text = fs.readFileSync(releaseFile, 'utf8');
  const m = text.match(/JAVA_VERSION="?([\d._]+)"?/);
  if (!m) return null;
  const version = m[1];
  const major = majorOf(version);
  return {
    path: javaExe,
    version,
    major,
    vendor: vendorOf(javaExe, text),
    arch: archOf(javaExe),
    source: 'auto',
    supported: major >= 8,
  };
}

function fromCommand(javaExe: string): JavaRuntime | null {
  try {
    const out = execFileSync(javaExe, ['-version'], { encoding: 'utf8', windowsHide: true, timeout: 8000, stdio: ['ignore', 'pipe', 'pipe'] });
    const m = out.match(/version "([^"]+)"/) ?? out.match(/(\d+\.\d+[^ ]*)/);
    if (!m) return null;
    const version = m[1];
    const major = majorOf(version);
    return { path: javaExe, version, major, vendor: vendorOf(javaExe), arch: archOf(javaExe), source: 'auto', supported: major >= 8 };
  } catch {
    return null;
  }
}

function inspect(javaExe: string): JavaRuntime | null {
  if (!fs.existsSync(javaExe)) return null;
  return fromReleaseFile(javaExe) ?? fromCommand(javaExe);
}

function candidates(): string[] {
  const out: string[] = [];
  const programFiles = [process.env.ProgramFiles, process.env['ProgramFiles(x86)']].filter(Boolean) as string[];
  const roots = [
    ...programFiles.map((p) => path.join(p, 'Java')),
    ...programFiles.map((p) => path.join(p, 'Eclipse Adoptium')),
    ...programFiles.map((p) => path.join(p, 'Microsoft')),
    ...programFiles.map((p) => path.join(p, 'Zulu')),
    ...programFiles.map((p) => path.join(p, 'BellSoft')),
    ...programFiles.map((p) => path.join(p, 'Amazon Corretto')),
    ...programFiles.map((p) => path.join(p, 'Semeru')),
    ...programFiles.map((p) => path.join(p, 'GraalVM')),
    process.env.LOCALAPPDATA ? path.join(process.env.LOCALAPPDATA, 'Programs', 'Eclipse Adoptium') : '',
    process.env.USERPROFILE ? path.join(process.env.USERPROFILE, '.jdks') : '',
    path.join(process.env.LOCALAPPDATA ?? '', 'Programs', 'Microsoft'),
  ].filter(Boolean);

  for (const root of roots) {
    let entries: string[] = [];
    try {
      entries = fs.readdirSync(root);
    } catch {
      continue;
    }
    for (const entry of entries) {
      out.push(path.join(root, entry, 'bin', 'java.exe'));
      out.push(path.join(root, entry, 'Contents', 'Home', 'bin', 'java.exe'));
    }
  }

  // 注册表
  for (const hive of ['HKLM\\SOFTWARE\\JavaSoft', 'HKLM\\SOFTWARE\\WOW6432Node\\JavaSoft']) {
    for (const key of ['JDK', 'JRE']) {
      try {
        const base = `${hive}\\${key}`;
        const out2 = execFileSync('reg', ['query', base], { encoding: 'utf8', windowsHide: true }).split(/\r?\n/);
        for (const line of out2) {
          const name = line.trim().split(/\s{2,}/).pop();
          if (!name || !/^\d/.test(name)) continue;
          try {
            const v = execFileSync('reg', ['query', `${base}\\${name}`, '/v', 'JavaHome'], { encoding: 'utf8', windowsHide: true });
            const home = v.match(/JavaHome\s+REG_SZ\s+(.+)/)?.[1]?.trim();
            if (home) out.push(path.join(home, 'bin', 'java.exe'));
          } catch {
            /* ignore */
          }
        }
      } catch {
        /* ignore */
      }
    }
  }

  // PATH
  for (const dir of (process.env.PATH ?? '').split(path.delimiter)) {
    if (/java|jdk|jre/i.test(dir)) out.push(path.join(dir, 'java.exe'));
  }

  return [...new Set(out)];
}

let cache: { at: number; list: JavaRuntime[] } | null = null;

export function detectJava(force = false): JavaRuntime[] {
  if (!force && cache && Date.now() - cache.at < 30_000) return cache.list;
  const seen = new Set<string>();
  const list: JavaRuntime[] = [];
  for (const c of candidates()) {
    const key = c.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    const rt = inspect(c);
    if (rt) list.push(rt);
  }
  list.sort((a, b) => b.major - a.major);
  cache = { at: Date.now(), list };
  return list;
}

export function inspectJava(javaExe: string): JavaRuntime | null {
  const rt = inspect(javaExe);
  return rt ? { ...rt, source: 'manual' } : null;
}

/** 根据版本号推断所需 Java 大版本 */
export function requiredJava(versionId: string, javaVersion?: { majorVersion?: number }): number {
  if (javaVersion?.majorVersion) return javaVersion.majorVersion;
  const m = versionId.match(/^1\.(\d+)(?:\.(\d+))?/);
  if (!m) return 21; // 2026 之后的版本号（26.x 起）统一使用 Java 21
  const minor = Number(m[1]);
  const patch = Number(m[2] ?? 0);
  if (minor >= 21) return 21;
  if (minor === 20) return patch >= 5 ? 21 : 17;
  if (minor >= 18) return 17;
  if (minor === 17) return 16;
  return 8;
}

export function pickJava(required: number, preferPath?: string): JavaRuntime | null {
  const list = detectJava();
  if (preferPath) {
    const found = list.find((j) => j.path.toLowerCase() === preferPath.toLowerCase()) ?? inspectJava(preferPath);
    if (found) return found;
  }
  const exact = list.find((j) => j.major === required);
  if (exact) return exact;
  const higher = list.filter((j) => j.major >= required).sort((a, b) => a.major - b.major)[0];
  return higher ?? list[0] ?? null;
}
