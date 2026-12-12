// 手动下载 Electron 二进制（npmmirror 镜像），用于 pnpm 跳过 build script 的环境
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import AdmZip from 'adm-zip';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const pkg = JSON.parse(fs.readFileSync(path.join(root, 'node_modules/electron/package.json'), 'utf8'));
const version = pkg.version;
const arch = process.arch === 'arm64' ? 'arm64' : 'x64';
const url = `https://npmmirror.com/mirrors/electron/${version}/electron-v${version}-win32-${arch}.zip`;
const distDir = path.join(root, 'node_modules/electron/dist');

if (fs.existsSync(path.join(distDir, 'electron.exe'))) {
  console.log('Electron already present:', distDir);
  process.exit(0);
}

console.log('Downloading', url);
const res = await fetch(url);
if (!res.ok) throw new Error(`HTTP ${res.status} ${url}`);
const buf = Buffer.from(await res.arrayBuffer());
console.log('Downloaded', (buf.length / 1024 / 1024).toFixed(1), 'MB');
const zip = new AdmZip(buf);
fs.rmSync(distDir, { recursive: true, force: true });
zip.extractAllTo(distDir, true);
fs.writeFileSync(path.join(root, 'node_modules/electron/path.txt'), `electron.exe`);
console.log('Extracted to', distDir);
