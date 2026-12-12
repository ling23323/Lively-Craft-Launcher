/**
 * 真实启动验证：用已下载的 1.20.1 组装并启动 Java 进程，观察日志与进程状态。
 * 用法：node scripts/launch-test.ts（先执行 pnpm test:install 准备好文件）
 */
import path from 'node:path';
import os from 'node:os';
import fs from 'node:fs';
import { launchGame, currentGame } from '../electron/core/launch';
import type { Account, Instance } from '../src/shared/types';

const root = process.env.LCL_INSTALL_ROOT ?? path.join(os.tmpdir(), 'lcl-install-test');
const instanceDir = path.join(root, 'versions', 'lcl-test-1.20.1');

const instance: Instance = {
  id: 'test',
  name: 'LCL Test 1.20.1',
  version: '1.20.1',
  loader: 'vanilla',
  playTime: 0,
  modCount: 0,
  createdAt: Date.now(),
  status: 'ready',
  path: instanceDir,
};
const account: Account = {
  id: 'offline-test',
  type: 'offline',
  name: 'LivelyTester',
  uuid: '00000000000000000000000000000001',
  lastUsed: Date.now(),
};

async function main() {
  fs.mkdirSync(instanceDir, { recursive: true });
  const logs: string[] = [];
  console.log('启动 1.20.1 …');
  const res = await launchGame({
    instance,
    account,
    rootDir: root,
    metaDir: path.join(root, 'cache', 'meta'),
    source: 'bmclapi',
    concurrency: 16,
    memoryMb: 2048,
    jvmArgs: '',
    gameArgs: '',
    windowWidth: 854,
    windowHeight: 480,
    fullscreen: false,
    onProgress: (p) => {
      if (p.percent && p.percent >= 92) console.log(`  [${p.stage}] ${p.detail} ${Math.round(p.percent)}%`);
    },
    onLog: (line) => {
      logs.push(line);
      if (/Setting user|Backend library|LWJGL|OpenGL|Started|Stopping/.test(line)) console.log('  >', line.slice(0, 140));
    },
  });
  console.log('launch result:', JSON.stringify({ ok: res.ok, pid: res.pid, error: res.error }).slice(0, 400));
  if (!res.ok) {
    process.exitCode = 1;
    return;
  }

  // 观察 25 秒
  const alive = await new Promise<boolean>((resolve) => {
    const started = Date.now();
    const timer = setInterval(() => {
      const game = currentGame();
      if (!game) {
        clearInterval(timer);
        resolve(false);
      } else if (Date.now() - started > 25_000) {
        clearInterval(timer);
        resolve(true);
      }
    }, 500);
  });

  const launched = logs.some((l) => /Setting user: LivelyTester/.test(l));
  const gl = logs.some((l) => /Backend library: LWJGL|OpenGL/.test(l));
  console.log(`\n进程存活 25s：${alive ? '是' : '否'}`);
  console.log(`渲染后端日志：${gl ? '已初始化' : '未出现'}`);
  console.log(`账号注入：${launched ? '成功' : '未确认'}`);

  if (alive) {
    console.log('游戏已进入运行状态，结束进程');
    try {
      currentGame()?.process.kill();
    } catch {
      /* ignore */
    }
  }
  if (!launched && !alive) process.exitCode = 1;
}

main().catch((e) => {
  console.error('启动异常：', e);
  process.exitCode = 1;
});
