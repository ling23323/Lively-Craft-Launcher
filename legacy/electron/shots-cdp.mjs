// 用 Edge 的无头模式 + DevTools 协议截图：支持点击后再截（用于弹窗、标签页）
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const base = process.env.SHOT_BASE ?? 'http://localhost:5199';
const outDir = path.join(root, 'shots');
const port = Number(process.env.CDP_PORT ?? 9444);
const width = Number(process.env.SHOT_W ?? 1560);
const height = Number(process.env.SHOT_H ?? 980);
const edge = 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe';
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'lcl-cdp-'));

/** 每个截图任务：路径 hash、可选点击选择器（文案或 CSS）、主题 */
const jobs = JSON.parse(
  process.env.SHOT_JOBS ??
    JSON.stringify([
      { name: 'home', hash: 'home' },
      { name: 'instances', hash: 'instances' },
      { name: 'instances-mods', hash: 'instances', click: '.tabs button:nth-child(2)' },
      { name: 'resources', hash: 'resources' },
      { name: 'resources-modpack', hash: 'resources?tab=modpack' },
      { name: 'servers', hash: 'servers' },
      { name: 'servers-join', hash: 'servers?tab=join' },
      { name: 'accounts', hash: 'accounts' },
      { name: 'download', hash: 'download' },
      { name: 'settings', hash: 'settings' },
      { name: 'settings-download', hash: 'settings?tab=download' },
      { name: 'config', hash: 'config' },
    ])
);

const wait = (ms) => new Promise((r) => setTimeout(r, ms));

const child = spawn(edge, [
  '--headless=new',
  '--disable-gpu',
  '--no-sandbox',
  '--hide-scrollbars',
  '--no-first-run',
  '--disable-extensions',
  '--force-device-scale-factor=1',
  `--remote-debugging-port=${port}`,
  `--user-data-dir=${profile}`,
  `--window-size=${width},${height}`,
  'about:blank',
], { stdio: 'ignore' });

class Cdp {
  constructor(ws) {
    this.ws = ws;
    this.id = 0;
    this.pending = new Map();
    this.events = [];
    ws.addEventListener('message', (ev) => {
      const msg = JSON.parse(ev.data);
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        msg.error ? reject(new Error(JSON.stringify(msg.error))) : resolve(msg.result);
      } else if (msg.method) {
        this.events.push(msg);
      }
    });
  }
  send(method, params = {}) {
    const id = ++this.id;
    this.ws.send(JSON.stringify({ id, method, params }));
    return new Promise((resolve, reject) => this.pending.set(id, { resolve, reject }));
  }
}

async function connect() {
  for (let i = 0; i < 60; i++) {
    try {
      const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
      const page = list.find((t) => t.type === 'page');
      if (page) {
        const ws = new WebSocket(page.webSocketDebuggerUrl);
        await new Promise((res, rej) => {
          ws.addEventListener('open', res);
          ws.addEventListener('error', rej);
        });
        return new Cdp(ws);
      }
    } catch {
      /* 等待浏览器 */
    }
    await wait(400);
  }
  throw new Error('无法连接无头浏览器');
}

async function main() {
  fs.mkdirSync(outDir, { recursive: true });
  const cdp = await connect();
  await cdp.send('Page.enable');
  await cdp.send('Runtime.enable');

  const evaluate = async (expression) => {
    const res = await cdp.send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (res.exceptionDetails) throw new Error(res.exceptionDetails.text);
    return res.result.value;
  };

  let lastUrl = null;
  let seq = 0;
  for (const job of jobs) {
    const bust = `r=${++seq}`;
    const url = `${base}/?${job.theme ? `theme=${job.theme}&` : ''}${bust}#/${job.hash}`;
    if (lastUrl !== url) {
      await cdp.send('Page.navigate', { url });
      await wait(2300);
      lastUrl = url;
    }
    if (job.click) {
      const expr = job.click.startsWith('text=')
        ? `[...document.querySelectorAll('button')].find((b) => b.textContent && b.textContent.trim().includes(${JSON.stringify(job.click.slice(5))}))`
        : `document.querySelector(${JSON.stringify(job.click)})`;
      await evaluate(`(() => {
        const el = ${expr};
        if (el) { el.click(); return true; }
        return false;
      })()`);
      await wait(1000);
    }
    const shot = await cdp.send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
    const file = path.join(outDir, `${job.name}.png`);
    fs.writeFileSync(file, Buffer.from(shot.data, 'base64'));
    console.log('✓', job.name);
  }

  cdp.ws.close();
  child.kill();
}

main()
  .then(() => process.exit(0))
  .catch((e) => {
    console.error('截图失败：', e.message);
    child.kill();
    process.exit(1);
  });
