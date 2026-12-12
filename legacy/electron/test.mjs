// 运行核心逻辑测试 / 安装链路测试（先用 esbuild 打包，再交给 node 执行）
import { build } from 'esbuild';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const which = process.argv[2] ?? 'core';
const entry = which === 'install' ? 'scripts/install-test.ts' : which === 'launch' ? 'scripts/launch-test.ts' : 'scripts/core-test.ts';
const outfile = path.join(root, '.tmp', `${which}-test.cjs`);

fs.mkdirSync(path.join(root, '.tmp'), { recursive: true });

await build({
  entryPoints: [path.join(root, entry)],
  bundle: true,
  platform: 'node',
  format: 'cjs',
  target: 'node20',
  outfile,
  external: ['electron'],
  logLevel: 'error',
});

const res = spawnSync(process.execPath, [outfile], { stdio: 'inherit', cwd: root });
process.exit(res.status ?? 1);
