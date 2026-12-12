// 通过 DevTools 协议连接真实运行的启动器：截图 + 调用 IPC 做端到端验证
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const port = Number(process.env.CDP_PORT ?? 9333);
const outDir = path.join(root, 'shots');

const wait = (ms) => new Promise((r) => setTimeout(r, ms));

async function targets() {
  const res = await fetch(`http://127.0.0.1:${port}/json/list`);
  return res.json();
}

class Cdp {
  constructor(ws) {
    this.ws = ws;
    this.id = 0;
    this.pending = new Map();
    ws.addEventListener('message', (ev) => {
      const msg = JSON.parse(ev.data);
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        msg.error ? reject(new Error(JSON.stringify(msg.error))) : resolve(msg.result);
      }
    });
  }
  send(method, params = {}) {
    const id = ++this.id;
    this.ws.send(JSON.stringify({ id, method, params }));
    return new Promise((resolve, reject) => this.pending.set(id, { resolve, reject }));
  }
}

async function main() {
  let page = null;
  for (let i = 0; i < 40 && !page; i++) {
    try {
      const list = await targets();
      page = list.find((t) => t.type === 'page' && t.url.includes('index.html')) ?? list.find((t) => t.type === 'page');
    } catch {
      /* 等待启动 */
    }
    if (!page) await wait(500);
  }
  if (!page) throw new Error('未找到页面目标（应用是否已启动？）');
  console.log('page:', page.url);

  const ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    ws.addEventListener('open', resolve);
    ws.addEventListener('error', reject);
  });
  const cdp = new Cdp(ws);
  await cdp.send('Page.enable');
  await cdp.send('Runtime.enable');

  const evalJs = async (expression) => {
    const res = await cdp.send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (res.exceptionDetails) throw new Error(res.exceptionDetails.text + ' ' + JSON.stringify(res.result));
    return res.result.value;
  };

  const apiProbe = await evalJs(`(async () => {
    if (!window.lcl) return { api: false };
    const version = await window.lcl.app.version();
    const settings = await window.lcl.settings.get();
    const boot = await window.lcl.bootstrap();
    return { api: true, version, theme: settings.theme, instances: boot.instances.length, accounts: boot.accounts.length, java: boot.javaRuntimes.map(j => j.version) };
  })()`);
  console.log('IPC probe:', JSON.stringify(apiProbe));

  const routes = (process.env.CDP_ROUTES ?? 'home,instances,download,resources,servers,accounts,settings').split(',');
  fs.mkdirSync(outDir, { recursive: true });
  for (const route of routes) {
    await evalJs(`location.hash = '#/${route}'; true`);
    await wait(1200);
    const shot = await cdp.send('Page.captureScreenshot', { format: 'png' });
    const file = path.join(outDir, `app-${route.replace(/[/?=&]/g, '_')}.png`);
    fs.writeFileSync(file, Buffer.from(shot.data, 'base64'));
    console.log('saved', path.basename(file));
  }

  ws.close();
}

main().catch((e) => {
  console.error('E2E 失败：', e.message);
  process.exitCode = 1;
});
