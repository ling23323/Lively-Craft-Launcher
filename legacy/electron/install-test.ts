/**
 * 真实下载链路自测：把某个版本完整安装到临时目录，验证 jar / 依赖库 / 资源文件 / natives。
 * 用法：node scripts/install-test.ts 之前的 esbuild 打包版本，或用 test:install 脚本。
 */
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { installVersion } from '../electron/core/mojang';

const target = process.env.LCL_INSTALL_ROOT ?? path.join(os.tmpdir(), 'lcl-install-test');
const version = process.env.LCL_INSTALL_VERSION ?? '1.20.1';
const metaDir = path.join(target, 'cache', 'meta');

async function main() {
  console.log(`安装 ${version} → ${target}`);
  const started = Date.now();
  let lastLog = 0;
  const res = await installVersion({
    id: version,
    gameDir: target,
    metaDir,
    source: 'bmclapi',
    concurrency: 16,
    onProgress: (p) => {
      const now = Date.now();
      if (now - lastLog < 1500 && (p.percent ?? 0) < 100) return;
      lastLog = now;
      console.log(`  [${p.stage}] ${p.percent ?? 0}% ${p.detail}${p.speed ? ` (${(p.speed / 1024 / 1024).toFixed(1)} MB/s)` : ''}`);
    },
  });

  const clientSize = fs.statSync(res.clientJar).size;
  const libs = fs.readdirSync(res.librariesDir, { recursive: true }).filter((f) => String(f).endsWith('.jar'));
  const assets = fs.readdirSync(path.join(res.assetsDir, 'objects'), { recursive: true }).filter((f) => !String(f).includes('.'));
  const natives = fs.readdirSync(res.nativesDir);
  const indexFile = path.join(res.assetsDir, 'indexes', `${res.versionJson.assetIndex?.id}.json`);

  console.log('\n结果：');
  console.log(`  客户端 jar：${(clientSize / 1024 / 1024).toFixed(1)} MB`);
  console.log(`  依赖库：${libs.length} 个`);
  console.log(`  资源文件：${assets.length} 个`);
  console.log(`  资源索引：${fs.existsSync(indexFile) ? '已写入' : '缺失'}`);
  console.log(`  natives：${natives.length} 个文件 ${natives.slice(0, 4).join(', ')}`);
  console.log(`  耗时：${((Date.now() - started) / 1000).toFixed(1)} 秒`);

  const ok = clientSize > 10 * 1024 * 1024 && libs.length > 20 && assets.length > 100 && fs.existsSync(indexFile);
  console.log(ok ? '\n安装链路验证通过 ✓' : '\n安装链路验证失败 ✗');
  if (!ok) process.exitCode = 1;
}

main().catch((e) => {
  console.error('安装失败：', e);
  process.exitCode = 1;
});
