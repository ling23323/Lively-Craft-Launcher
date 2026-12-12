import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { build } from 'vite';
import { buildElectron } from './build-electron.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
process.env.NODE_ENV = 'production';

await build({ configFile: path.join(root, 'vite.config.ts'), root });
await buildElectron();
console.log('[build] done');
