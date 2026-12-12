import { spawn, type ChildProcess } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import type { Account, Instance, LaunchStage } from '../../src/shared/types';
import { classpathOf, installVersion, resolveArgs, substitute, type VersionJson } from './mojang';
import { detectJava, pickJava, requiredJava } from './java';
import { ensureDir } from './paths';

export interface LaunchRequest {
  instance: Instance;
  account: Account;
  rootDir: string;
  metaDir: string;
  source: 'official' | 'bmclapi' | 'mirror';
  concurrency: number;
  memoryMb: number;
  jvmArgs: string;
  gameArgs: string;
  windowWidth: number;
  windowHeight: number;
  fullscreen: boolean;
  serverAddress?: string;
  /** 手动指定的 Java 可执行文件路径（设置中配置），为空时自动选择 */
  javaPath?: string;
  /** 启动成功后是否关闭启动器窗口（仅透传给 ipc 层执行） */
  closeAfterLaunch?: boolean;
  /** 实际可启动的版本 ID（含加载器版本），默认使用 instance.version */
  versionId?: string;
  onProgress?: (p: { stage: LaunchStage['stage']; detail: string; percent?: number; speed?: number; current?: number; total?: number }) => void;
  onLog?: (line: string, stream: 'stdout' | 'stderr') => void;
  onExit?: (code: number | null) => void;
}

export interface LaunchOutcome {
  ok: boolean;
  pid?: number;
  error?: string;
  needsJava?: { required: number; found: number; javaPath?: string };
  command?: string[];
  /** 启动成功时透传请求里的 closeAfterLaunch，由 ipc 层决定是否关闭窗口 */
  shouldCloseLauncher?: boolean;
}

export interface RunningGame {
  process: ChildProcess;
  log: string[];
  startedAt: number;
}

let running: RunningGame | null = null;

export function currentGame(): RunningGame | null {
  return running;
}

export function killGame(): void {
  if (!running) return;
  try {
    running.process.kill();
  } catch {
    /* ignore */
  }
  running = null;
}

export async function launchGame(req: LaunchRequest): Promise<LaunchOutcome> {
  if (running) return { ok: false, error: '游戏已经在运行中' };
  const { instance, account } = req;

  const versionId = req.versionId ?? instance.version;
  req.onProgress?.({ stage: 'checking', detail: '检查游戏文件…', percent: 1 });

  let installed;
  try {
    installed = await installVersion({
      id: versionId,
      gameDir: req.rootDir,
      metaDir: req.metaDir,
      source: req.source,
      concurrency: req.concurrency,
      onProgress: (p) => req.onProgress?.(p),
    });
  } catch (e) {
    return { ok: false, error: `文件准备失败：${(e as Error).message}` };
  }

  const versionJson = installed.versionJson;
  const required = requiredJava(versionId, versionJson.javaVersion);
  // 优先使用设置中手动指定的 Java，未配置时自动探测
  const java = pickJava(required, req.javaPath);
  if (!java) {
    return { ok: false, error: `未找到可用的 Java ${required}，请在设置中选择 Java 路径` };
  }
  if (java.major < required) {
    return {
      ok: false,
      error: `需要 Java ${required}，当前为 Java ${java.major}`,
      needsJava: { required, found: java.major, javaPath: java.path },
    };
  }

  req.onProgress?.({ stage: 'verifying', detail: '构建启动参数', percent: 94 });
  const { classpath } = classpathOf(versionJson, installed.librariesDir, installed.clientJar);
  const instanceDir = ensureDir(instance.path || path.join(req.rootDir, 'versions', instance.name));

  const classpathSep = process.platform === 'win32' ? ';' : ':';
  const replacements: Record<string, string> = {
    auth_player_name: account.name,
    version_name: instance.name,
    game_directory: instanceDir,
    assets_root: installed.assetsDir,
    game_assets: installed.assetsDir,
    assets_index_name: versionJson.assetIndex?.id ?? versionJson.assets ?? 'legacy',
    auth_uuid: account.uuid.replace(/-/g, ''),
    auth_access_token: account.accessToken ?? '0',
    auth_session: account.accessToken ? `token:${account.accessToken}` : '0',
    user_type: account.type === 'microsoft' ? 'msa' : 'legacy',
    version_type: versionJson.type ?? 'release',
    natives_directory: installed.nativesDir,
    launcher_name: 'LivelyCraftLauncher',
    launcher_version: '0.1.0',
    classpath: classpath.join(classpathSep),
    classpath_separator: classpathSep,
    library_directory: installed.librariesDir,
    user_properties: '{}',
    clientid: '',
    auth_xuid: '',
    resolution_width: String(req.windowWidth),
    resolution_height: String(req.windowHeight),
  };

  const memory = Math.max(1024, req.memoryMb);
  const jvm: string[] = [`-Xmx${memory}M`, `-Xms${Math.min(memory, 1024)}M`];
  if (process.platform === 'win32' && /[^\x00-\x7F]/.test(instanceDir)) {
    jvm.push('-Dfile.encoding=UTF-8', '-Dsun.stdout.encoding=UTF-8', '-Dsun.stderr.encoding=UTF-8');
  }
  const jvmResolved = resolveArgs(versionJson.arguments?.jvm, replacements, {}, );
  if (jvmResolved.length) {
    jvm.push(...jvmResolved);
  } else {
    jvm.push(`-Djava.library.path=${installed.nativesDir}`);
    jvm.push('-cp', classpath.join(classpathSep));
  }
  if (req.jvmArgs.trim()) jvm.push(...req.jvmArgs.trim().split(/\s+/));

  let game: string[] = [];
  if (versionJson.minecraftArguments) {
    game = versionJson.minecraftArguments.split(/\s+/).map((a) => substitute(a, replacements));
  } else {
    game = resolveArgs(versionJson.arguments?.game, replacements);
  }

  if (req.serverAddress) {
    const [host, port] = req.serverAddress.split(':');
    if (versionJson.arguments?.game?.some((a) => typeof a === 'object' && JSON.stringify(a).includes('quickPlayMultiplayer'))) {
      game.push('--quickPlayMultiplayer', port ? `${host}:${port}` : host);
    } else {
      game.push('--server', host);
      if (port) game.push('--port', port);
    }
  }
  if (req.gameArgs.trim()) game.push(...req.gameArgs.trim().split(/\s+/));

  const command = [java.path, ...jvm, versionJson.mainClass, ...game];
  req.onProgress?.({ stage: 'launching', detail: '启动 Java 进程', percent: 97 });

  try {
    const child = spawn(command[0], command.slice(1), {
      cwd: instanceDir,
      windowsHide: false,
      stdio: ['ignore', 'pipe', 'pipe'],
      env: { ...process.env, JAVA_TOOL_OPTIONS: '' },
    });
    const log: string[] = [];
    const pushLog = (line: string, stream: 'stdout' | 'stderr') => {
      const text = line.replace(/\r$/, '');
      log.push(text);
      if (log.length > 800) log.shift();
      req.onLog?.(text, stream);
    };
    const splitter = (stream: 'stdout' | 'stderr') => {
      let buf = '';
      return (chunk: Buffer) => {
        buf += chunk.toString('utf8');
        const lines = buf.split('\n');
        buf = lines.pop() ?? '';
        for (const line of lines) pushLog(line, stream);
      };
    };
    child.stdout.on('data', splitter('stdout'));
    child.stderr.on('data', splitter('stderr'));
    child.on('error', (err) => {
      pushLog(`无法启动进程：${err.message}`, 'stderr');
    });
    child.on('exit', (code) => {
      running = null;
      req.onExit?.(code);
    });

    running = { process: child, log, startedAt: Date.now() };
    req.onProgress?.({ stage: 'running', detail: '游戏已启动', percent: 100 });

    // 游戏窗口出现后，按需关闭启动器：只把请求字段透传给 ipc 层，窗口操作不在这里做
    return { ok: true, pid: child.pid, command, shouldCloseLauncher: req.closeAfterLaunch === true };
  } catch (e) {
    return { ok: false, error: `启动失败：${(e as Error).message}` };
  }
}

/** 已安装的版本目录扫描（用于导入外部版本） */
export function scanVersions(rootDir: string): { id: string; type: string; path: string }[] {
  const versionsDir = path.join(rootDir, 'versions');
  const out: { id: string; type: string; path: string }[] = [];
  let entries: string[] = [];
  try {
    entries = fs.readdirSync(versionsDir);
  } catch {
    return out;
  }
  for (const entry of entries) {
    const json = path.join(versionsDir, entry, `${entry}.json`);
    if (!fs.existsSync(json)) continue;
    try {
      const data = JSON.parse(fs.readFileSync(json, 'utf8')) as VersionJson;
      out.push({ id: data.id ?? entry, type: data.type ?? 'release', path: path.join(versionsDir, entry) });
    } catch {
      /* ignore */
    }
  }
  return out;
}

export { detectJava };
