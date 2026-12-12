import fs from 'node:fs';
import path from 'node:path';
import type { InstanceProfile } from '../../src/shared/types';
import { ensureDir } from './paths';

/** 界面动作 → options.txt 的按键配置键名 */
export const KEYBIND_MAP: Record<string, string> = {
  forward: 'key_key.forward',
  back: 'key_key.back',
  left: 'key_key.left',
  right: 'key_key.right',
  jump: 'key_key.jump',
  sneak: 'key_key.sneak',
  sprint: 'key_key.sprint',
  inventory: 'key_key.inventory',
  drop: 'key_key.drop',
  chat: 'key_key.chat',
  zoom: 'key_key.zoom',
  screenshot: 'key_key.screenshot',
  perspective: 'key_key.perspective',
};

/** options.txt 读写时用到的键映射 */
const OPTION_KEYS: Record<string, string> = {
  fov: 'fov',
  sensitivity: 'mouseSensitivity',
  renderDistance: 'renderDistance',
  simulationDistance: 'simulationDistance',
  maxFramerate: 'maxFps',
  graphics: 'graphicsMode',
  guiScale: 'guiScale',
  viewBobbing: 'bobView',
  autoJump: 'autoJump',
  gamma: 'gamma',
  fullscreen: 'fullscreen',
};

export function parseOptions(text: string): Record<string, string> {
  const out: Record<string, string> = {};
  for (const line of text.split(/\r?\n/)) {
    const idx = line.indexOf(':');
    if (idx <= 0) continue;
    out[line.slice(0, idx)] = line.slice(idx + 1);
  }
  return out;
}

export function serializeOptions(raw: Record<string, string>): string {
  return Object.entries(raw)
    .map(([k, v]) => `${k}:${v}`)
    .join('\n');
}

const CHINESE_KEYS: Record<string, string> = {
  空格: 'space',
  回车: 'enter',
  退出: 'escape',
  上档: 'shift',
  'shift 左': 'shift',
  'shift 右': 'shift',
  'ctrl 左': 'control',
  'ctrl 右': 'control',
  'alt 左': 'alt',
  'alt 右': 'alt',
  tab: 'tab',
};

const TOKEN_KEYS: Record<string, string> = {
  space: '空格',
  enter: '回车',
  escape: 'Esc',
  shift: 'Shift 左',
  control: 'Ctrl 左',
  alt: 'Alt 左',
  tab: 'Tab',
};

function prettyKeybind(value: string): string {
  if (value.startsWith('key.mouse.')) return `鼠标 ${value.slice('key.mouse.'.length)}`;
  const token = value.replace(/^key\.keyboard\./, '');
  if (TOKEN_KEYS[token]) return TOKEN_KEYS[token];
  if (token.length === 1) return token.toUpperCase();
  return token;
}

function keybindToOption(value: string): string {
  const v = value.trim();
  if (v.startsWith('鼠标')) return `key.mouse.${v.replace('鼠标', '').trim().toLowerCase()}`;
  const mapped = CHINESE_KEYS[v.toLowerCase()];
  if (mapped) return `key.keyboard.${mapped}`;
  if (v.length === 1) return `key.keyboard.${v.toLowerCase()}`;
  return `key.keyboard.${v.toLowerCase()}`;
}

/** 读取实例的 options.txt（不存在时返回默认值） */
export function readProfile(instanceDir: string, instanceId = ''): InstanceProfile {
  const file = path.join(instanceDir, 'options.txt');
  const raw = fs.existsSync(file) ? parseOptions(fs.readFileSync(file, 'utf8')) : {};
  const keybinds: Record<string, string> = {};
  for (const [action, optionKey] of Object.entries(KEYBIND_MAP)) {
    const value = raw[optionKey];
    if (value) keybinds[action] = prettyKeybind(value);
  }
  return {
    instanceId,
    fov: Number(raw.fov ?? 85),
    sensitivity: Math.round(Number(raw.mouseSensitivity ?? 0.54) * 100),
    renderDistance: Number(raw.renderDistance ?? 12),
    simulationDistance: Number(raw.simulationDistance ?? 10),
    maxFramerate: Number(raw.maxFps ?? 120),
    graphics: raw.graphicsMode ?? 'fancy',
    guiScale: raw.guiScale ?? 'auto',
    viewBobbing: raw.bobView !== 'false',
    autoJump: raw.autoJump === 'true',
    gamma: Number(raw.gamma ?? 1),
    fullscreen: raw.fullscreen === 'true',
    keybinds,
    resourcePacks: (raw.resourcePacks ?? '')
      .replace(/^\[|\]$/g, '')
      .split(',')
      .map((s) => s.replace(/^"|"$/g, '').replace(/^file\//, ''))
      .filter(Boolean),
    raw,
  };
}

/** 写入 options.txt，保留未知键 */
export function writeProfile(instanceDir: string, patch: Record<string, unknown>): void {
  ensureDir(instanceDir);
  const file = path.join(instanceDir, 'options.txt');
  const raw = fs.existsSync(file) ? parseOptions(fs.readFileSync(file, 'utf8')) : {};
  for (const [field, optionKey] of Object.entries(OPTION_KEYS)) {
    if (patch[field] === undefined) continue;
    const value = patch[field];
    if (field === 'sensitivity') {
      raw[optionKey] = (Number(value) / 100).toFixed(2);
      continue;
    }
    raw[optionKey] = typeof value === 'boolean' ? String(value) : String(value);
  }
  if (patch.keybinds && typeof patch.keybinds === 'object') {
    for (const [action, optionKey] of Object.entries(KEYBIND_MAP)) {
      const value = (patch.keybinds as Record<string, string>)[action];
      if (value) raw[optionKey] = keybindToOption(value);
    }
  }
  if (Array.isArray(patch.resourcePacks)) {
    raw.resourcePacks = `[${(patch.resourcePacks as string[]).map((r) => `"file/${r}"`).join(',')}]`;
  }
  fs.writeFileSync(file, serializeOptions(raw), 'utf8');
}

/** 把一份配置复制到其他实例（默认配置同步） */
export function syncProfile(fromDir: string, targetDirs: string[]): number {
  const sourceFile = path.join(fromDir, 'options.txt');
  if (!fs.existsSync(sourceFile)) return 0;
  const content = fs.readFileSync(sourceFile, 'utf8');
  let count = 0;
  for (const dir of targetDirs) {
    ensureDir(dir);
    fs.writeFileSync(path.join(dir, 'options.txt'), content, 'utf8');
    count++;
  }
  return count;
}
