import { app, BrowserWindow, ipcMain, Menu, net, Notification, protocol, shell } from 'electron';
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { dirs, ensureDirs } from './core/paths';
import { patchSettings, store } from './core/store';
import { registerIpc } from './ipc';

const isDev = !!process.env.VITE_DEV_SERVER_URL;
let win: BrowserWindow | null = null;

app.setAppUserModelId('com.livelycraft.launcher');
Menu.setApplicationMenu(null);

// 兜底记录主进程异常，便于用户反馈
function logFatal(kind: string, error: unknown) {
  try {
    ensureDirs();
    const file = path.join(dirs.logs(), 'launcher-errors.log');
    const line = `[${new Date().toISOString()}] ${kind}: ${error instanceof Error ? `${error.message}\n${error.stack}` : String(error)}\n`;
    fs.appendFileSync(file, line, 'utf8');
  } catch {
    /* ignore */
  }
}
process.on('uncaughtException', (error) => logFatal('uncaughtException', error));
process.on('unhandledRejection', (reason) => logFatal('unhandledRejection', reason));

// 允许渲染层用 lcl-file:///C:/... 读取本地图片（截图、皮肤缩略图）
protocol.registerSchemesAsPrivileged([
  { scheme: 'lcl-file', privileges: { standard: true, secure: true, supportFetchAPI: true, bypassCSP: true } },
]);

function windowIcon(): string | undefined {
  const candidates = [
    path.join(process.resourcesPath ?? '', 'icon.png'),
    path.join(__dirname, '../build/icon.png'),
    path.join(__dirname, '../public/icon.png'),
  ];
  for (const c of candidates) {
    if (c && require('node:fs').existsSync(c)) return c;
  }
  return undefined;
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
}

function createWindow() {
  const settings = store().settings;
  win = new BrowserWindow({
    width: Math.max(1200, settings.windowWidth || 1440),
    height: Math.max(760, settings.windowHeight || 920),
    minWidth: 1120,
    minHeight: 700,
    frame: false,
    show: false,
    backgroundColor: settings.theme === 'dark' ? '#17131a' : '#fbf6f8',
    titleBarStyle: 'hidden',
    icon: windowIcon(),
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: false,
      spellcheck: false,
    },
  });

  win.once('ready-to-show', () => win?.show());
  win.on('maximize', () => win?.webContents.send('window:maximize', true));
  win.on('unmaximize', () => win?.webContents.send('window:maximize', false));
  win.on('closed', () => {
    win = null;
  });
  // 记住窗口尺寸（最大化/全屏时不覆盖）
  win.on('close', () => {
    if (!win || win.isMaximized() || win.isFullScreen()) return;
    const [width, height] = win.getSize();
    patchSettings({ windowWidth: width, windowHeight: height });
  });

  if (isDev) {
    void win.loadURL(process.env.VITE_DEV_SERVER_URL!);
    win.webContents.openDevTools({ mode: 'detach' });
  } else {
    void win.loadFile(path.join(__dirname, '../dist/index.html'));
  }

  win.webContents.setWindowOpenHandler(({ url }) => {
    void shell.openExternal(url);
    return { action: 'deny' };
  });
}

app.whenReady().then(() => {
  ensureDirs();
  protocol.handle('lcl-file', (request) => {
    try {
      const url = new URL(request.url);
      let filePath = decodeURIComponent(url.pathname);
      if (/^\/[A-Za-z]:/.test(filePath)) filePath = filePath.slice(1);
      if (!filePath) return new Response('not found', { status: 404 });
      return net.fetch(pathToFileURL(filePath).toString());
    } catch {
      return new Response('bad request', { status: 400 });
    }
  });

  registerIpc(() => win);
  ipcMain.handle('app:checkUpdate', () => null);
  ipcMain.handle('app:stats', () => store().stats);
  ipcMain.handle('app:notify', (_e, title: string, body: string) => {
    if (Notification.isSupported()) new Notification({ title, body }).show();
  });
  createWindow();
  app.on('activate', () => {
    if (BrowserWindow.getAllWindows().length === 0) createWindow();
  });
});

app.on('second-instance', () => {
  if (win) {
    if (win.isMinimized()) win.restore();
    win.focus();
  }
});

app.on('window-all-closed', () => {
  if (process.platform !== 'darwin') app.quit();
});
