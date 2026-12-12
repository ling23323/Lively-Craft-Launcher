// 用 Electron 自身渲染页面并截图（比浏览器截图更接近真实窗口）
const { app, BrowserWindow } = require('electron');
const fs = require('node:fs');
const path = require('node:path');

const base = process.env.CAPTURE_BASE || 'http://localhost:5199';
const outDir = process.env.CAPTURE_OUT || path.join(__dirname, '..', 'shots');
const routes = process.argv.slice(2).length
  ? process.argv.slice(2)
  : ['home', 'instances', 'resources', 'servers', 'servers/join', 'accounts', 'settings', 'config'];
const theme = process.env.CAPTURE_THEME || '';
const width = Number(process.env.CAPTURE_W || 1560);
const height = Number(process.env.CAPTURE_H || 980);

app.disableHardwareAcceleration();
app.commandLine.appendSwitch('force-device-scale-factor', '1');
app.commandLine.appendSwitch('disable-lcd-text');

const wait = (ms) => new Promise((r) => setTimeout(r, ms));

app.whenReady().then(async () => {
  fs.mkdirSync(outDir, { recursive: true });
  const win = new BrowserWindow({
    width,
    height,
    show: false,
    frame: false,
    backgroundColor: '#08090c',
    webPreferences: { offscreen: false, contextIsolation: true },
  });
  win.showInactive();

  for (const route of routes) {
    const url = `${base}/?${theme ? `theme=${theme}&` : ''}#/${route}`;
    await win.loadURL(url);
    await wait(1400);
    const img = await win.webContents.capturePage();
    const name = route.replace(/[/?=&]/g, '_') + (theme ? `-${theme}` : '');
    const file = path.join(outDir, `${name}.png`);
    fs.writeFileSync(file, img.toPNG());
    const size = img.getSize();
    console.log('captured', name, size.width + 'x' + size.height);
  }
  app.quit();
});
