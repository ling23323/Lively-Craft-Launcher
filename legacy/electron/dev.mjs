import { spawn } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';
import { createServer } from 'vite';
import { buildElectron } from './build-electron.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const require = createRequire(import.meta.url);
const electronBinary = require('electron');

await buildElectron();

const server = await createServer({ configFile: path.join(root, 'vite.config.ts'), root, server: { port: 5199 } });
await server.listen();
const url = `http://127.0.0.1:${server.config.server.port}`;
console.log(`[dev] renderer at ${url}`);

let child = null;
function startElectron() {
  const env = { ...process.env, VITE_DEV_SERVER_URL: url };
  delete env.ELECTRON_RUN_AS_NODE;
  child = spawn(electronBinary, [root], { env, stdio: 'inherit' });
  child.on('close', (code) => {
    console.log('[dev] electron closed', code);
    void server.close().then(() => process.exit(code ?? 0));
  });
}
startElectron();

process.on('SIGINT', () => {
  child?.kill();
  void server.close().then(() => process.exit(0));
});
