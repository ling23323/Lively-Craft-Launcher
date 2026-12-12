// 使用 Edge / Chrome 无头模式截取界面预览图
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const outDir = path.join(root, 'shots');
const base = process.env.SHOT_BASE ?? 'http://127.0.0.1:5199';
const width = Number(process.env.SHOT_W ?? 1600);
const height = Number(process.env.SHOT_H ?? 1000);

const routes = process.argv.slice(2).length
  ? process.argv.slice(2).map((r) => ({ name: r.replace(/[/?=&]/g, '_'), hash: r }))
  : [
      { name: 'home', hash: 'home' },
      { name: 'instances', hash: 'instances' },
      { name: 'resources', hash: 'resources' },
      { name: 'servers', hash: 'servers' },
      { name: 'accounts', hash: 'accounts' },
      { name: 'settings', hash: 'settings' },
    ];

const candidates = [
  path.join(process.env['ProgramFiles(x86)'] ?? 'C:\\Program Files (x86)', 'Microsoft\\Edge\\Application\\msedge.exe'),
  path.join(process.env.ProgramFiles ?? 'C:\\Program Files', 'Microsoft\\Edge\\Application\\msedge.exe'),
  path.join(process.env.ProgramFiles ?? 'C:\\Program Files', 'Google\\Chrome\\Application\\chrome.exe'),
  path.join(process.env['ProgramFiles(x86)'] ?? 'C:\\Program Files (x86)', 'Google\\Chrome\\Application\\chrome.exe'),
];
const browser = candidates.find((p) => fs.existsSync(p));
if (!browser) {
  console.error('未找到 Edge/Chrome');
  process.exit(1);
}

fs.mkdirSync(outDir, { recursive: true });
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'lcl-shot-'));

function shoot(route) {
  return new Promise((resolve) => {
    const file = path.join(outDir, `${route.name}.png`);
    const args = [
      '--headless=new',
      '--disable-gpu',
      '--hide-scrollbars',
      '--no-first-run',
      '--no-default-browser-check',
      '--disable-extensions',
      '--force-device-scale-factor=1',
      `--user-data-dir=${profile}`,
      `--window-size=${width},${height}`,
      '--virtual-time-budget=6000',
      `--screenshot=${file}`,
      `${base}/#/${route.hash}`,
    ];
    const child = spawn(browser, args, { stdio: 'ignore' });
    const timer = setTimeout(() => {
      child.kill();
      resolve({ file, ok: fs.existsSync(file) });
    }, 45_000);
    child.on('exit', () => {
      clearTimeout(timer);
      resolve({ file, ok: fs.existsSync(file) });
    });
  });
}

for (const route of routes) {
  const res = await shoot(route);
  console.log(res.ok ? '✓' : '✗', route.name, res.file);
}
console.log('shots →', outDir);
