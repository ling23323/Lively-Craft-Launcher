// 生成界面所需的本地素材：封面、新闻横幅、首页背景、皮肤贴图
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const pub = path.join(root, 'public');
for (const d of ['covers', 'news', 'skins']) fs.mkdirSync(path.join(pub, d), { recursive: true });

/* ---------------- 封面 ---------------- */
const covers = [
  ['bettermc', ['#5b9cff', '#1c3f86'], '#0a1730', 'BMC'],
  ['atm10', ['#ffb020', '#a34f00'], '#2a1200', 'ATM'],
  ['fabulously', ['#3ee0a6', '#0c6b4d'], '#03241b', 'FO'],
  ['vanilla', ['#a9b2c0', '#3d454f'], '#151a20', 'VNL'],
  ['diamond', ['#63a6ff', '#1a3f7d'], '#08182f', 'DC'],
  ['rlcraft', ['#ee6a52', '#7d1c10'], '#240604', 'RLC'],
  ['mod-sodium', ['#9fe870', '#2f6b1f'], '#0c1f08', 'Na'],
  ['mod-iris', ['#8fb8ff', '#2b4a8f'], '#0a1428', 'Ir'],
  ['mod-lithium', ['#c8d4ff', '#3a4a7a'], '#0c1020', 'Li'],
  ['mod-jei', ['#ffd166', '#a86a00'], '#241700', 'JEI'],
  ['mod-fabric', ['#d9c48f', '#6b5527'], '#1a1408', 'FA'],
  ['mod-zoom', ['#ff9ecb', '#8a2f5c'], '#240a18', 'Zm'],
  ['rp-fresh', ['#7fe0c8', '#146b59'], '#04211c', 'FA'],
  ['rp-staytrue', ['#a8e6a3', '#2c6b2a'], '#081f08', 'ST'],
  ['sh-complementary', ['#ffb27a', '#8a3b12'], '#26100a', 'CR'],
  ['sh-bsl', ['#a9c8ff', '#2c4f8f'], '#081222', 'BSL'],
  ['sh-photon', ['#ffd88a', '#8a5a12'], '#241804', 'Ph'],
  ['world-sakura', ['#ffc2de', '#a63b6f'], '#2a0a1a', '桜'],
  ['world-skyblock', ['#bfe3ff', '#3a6f96'], '#0a1a26', '空'],
];

const cube = (x, y, s, fill, op = 0.18) => `
  <g transform="translate(${x} ${y})" opacity="${op}">
    <path d="M0 ${s * 0.5} L${s} 0 L${s * 2} ${s * 0.5} L${s} ${s} Z" fill="${fill}"/>
    <path d="M0 ${s * 0.5} L${s} ${s} L${s} ${s * 2} L0 ${s * 1.5} Z" fill="${fill}" opacity="0.75"/>
    <path d="M${s * 2} ${s * 0.5} L${s} ${s} L${s} ${s * 2} L${s * 2} ${s * 1.5} Z" fill="${fill}" opacity="0.5"/>
  </g>`;

for (const [name, [c1, c2], bg, mono] of covers) {
  const big = mono.length > 2 ? 62 : mono.length === 2 ? 84 : 104;
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <defs>
    <linearGradient id="g" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="${c1}"/><stop offset="1" stop-color="${c2}"/>
    </linearGradient>
    <radialGradient id="halo" cx="0.2" cy="0.1" r="0.9">
      <stop offset="0" stop-color="#ffffff" stop-opacity="0.45"/>
      <stop offset="1" stop-color="#ffffff" stop-opacity="0"/>
    </radialGradient>
    <pattern id="grid" width="32" height="32" patternUnits="userSpaceOnUse">
      <path d="M32 0H0V32" fill="none" stroke="#ffffff" stroke-opacity="0.07"/>
    </pattern>
  </defs>
  <rect width="256" height="256" fill="${bg}"/>
  <rect width="256" height="256" fill="url(#g)"/>
  <rect width="256" height="256" fill="url(#grid)"/>
  <rect width="256" height="256" fill="url(#halo)"/>
  ${cube(150, 128, 34, '#ffffff', 0.22)}
  ${cube(24, 176, 20, '#ffffff', 0.1)}
  <text x="28" y="150" font-family="Segoe UI, Microsoft YaHei UI, sans-serif" font-size="${big}"
        font-weight="800" letter-spacing="-2" fill="#ffffff" fill-opacity="0.92">${mono}</text>
  <text x="30" y="196" font-family="Segoe UI, sans-serif" font-size="13" letter-spacing="3"
        fill="#ffffff" fill-opacity="0.55">LIVELY CRAFT</text>
</svg>`;
  fs.writeFileSync(path.join(pub, 'covers', `${name}.svg`), svg.trim());
}

/* ---------------- 新闻横幅 ---------------- */
const banners = [
  ['banner-1', ['#ff8a3d', '#b8321a'], '26.2'],
  ['banner-2', ['#5b9dff', '#2a3f8f'], 'MODS'],
  ['banner-3', ['#3ddc97', '#0f5c46'], 'CRASH'],
  ['banner-4', ['#b48cff', '#4a2a8f'], 'JOIN'],
];
for (const [name, [c1, c2], label] of banners) {
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="640" height="400" viewBox="0 0 640 400">
  <defs>
    <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="${c2}"/><stop offset="1" stop-color="${c1}"/>
    </linearGradient>
    <radialGradient id="sun" cx="0.78" cy="0.22" r="0.55">
      <stop offset="0" stop-color="#fff2c9" stop-opacity="0.9"/>
      <stop offset="1" stop-color="#fff2c9" stop-opacity="0"/>
    </radialGradient>
  </defs>
  <rect width="640" height="400" fill="url(#bg)"/>
  <rect width="640" height="400" fill="url(#sun)"/>
  ${[0, 1, 2, 3].map((i) => cube(60 + i * 120, 210 + (i % 2) * 40, 26 + i * 6, '#ffffff', 0.16)).join('')}
  <path d="M0 330 Q160 280 320 320 T640 300 V400 H0 Z" fill="#000" opacity="0.22"/>
  <text x="42" y="92" font-family="Segoe UI, Microsoft YaHei UI, sans-serif" font-size="46" font-weight="800"
        fill="#fff" fill-opacity="0.95">${label}</text>
  <text x="44" y="124" font-family="Segoe UI, sans-serif" font-size="13" letter-spacing="4"
        fill="#fff" fill-opacity="0.6">LIVELY CRAFT LAUNCHER</text>
</svg>`;
  fs.writeFileSync(path.join(pub, 'news', `${name}.svg`), svg.trim());
}

/* ---------------- 首页背景 ---------------- */
const hero = `<svg xmlns="http://www.w3.org/2000/svg" width="1600" height="900" viewBox="0 0 1600 900">
  <defs>
    <linearGradient id="sky" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#1b2233"/>
      <stop offset="0.42" stop-color="#6b4a63"/>
      <stop offset="0.66" stop-color="#e08a56"/>
      <stop offset="1" stop-color="#f7c98b"/>
    </linearGradient>
    <radialGradient id="sun" cx="0.72" cy="0.62" r="0.34">
      <stop offset="0" stop-color="#fff3ce" stop-opacity="0.95"/>
      <stop offset="0.5" stop-color="#ffcf87" stop-opacity="0.5"/>
      <stop offset="1" stop-color="#ffb46a" stop-opacity="0"/>
    </radialGradient>
    <linearGradient id="water" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#8a5a5a"/><stop offset="1" stop-color="#2b1c28"/>
    </linearGradient>
  </defs>
  <rect width="1600" height="900" fill="url(#sky)"/>
  <rect width="1600" height="900" fill="url(#sun)"/>
  <g opacity="0.5" fill="#ffe6b8">
    <rect x="180" y="160" width="220" height="26" rx="13"/>
    <rect x="240" y="204" width="140" height="20" rx="10"/>
    <rect x="1180" y="120" width="260" height="24" rx="12"/>
  </g>
  <path d="M0 640 L220 560 L420 610 L640 540 L880 600 L1120 520 L1360 590 L1600 545 V900 H0 Z" fill="#3a2a3d" opacity="0.85"/>
  <path d="M0 700 L260 640 L520 700 L780 630 L1040 690 L1300 620 L1600 680 V900 H0 Z" fill="#241a2b"/>
  <g fill="#170f1c">
    <path d="M300 640 l60 -120 l60 120 z"/>
    <path d="M340 640 l20 -50 l20 50 z"/>
    <path d="M980 660 l48 -96 l48 96 z"/>
    <path d="M1420 650 l56 -110 l56 110 z"/>
  </g>
  <rect y="760" width="1600" height="140" fill="url(#water)"/>
  <g opacity="0.25" fill="#ffd9a0">
    <rect x="700" y="780" width="200" height="6" rx="3"/>
    <rect x="760" y="800" width="120" height="6" rx="3"/>
    <rect x="660" y="820" width="260" height="5" rx="3"/>
    <rect x="820" y="840" width="90" height="5" rx="3"/>
  </g>
  <g opacity="0.18" fill="#ffffff">
    <rect x="40" y="60" width="2" height="2"/><rect x="140" y="120" width="2" height="2"/>
    <rect x="320" y="80" width="2" height="2"/><rect x="460" y="40" width="2" height="2"/>
    <rect x="600" y="100" width="2" height="2"/><rect x="900" y="60" width="2" height="2"/>
    <rect x="1320" y="90" width="2" height="2"/><rect x="1500" y="40" width="2" height="2"/>
  </g>
</svg>`;
fs.writeFileSync(path.join(pub, 'hero.svg'), hero.trim());

/* ---------------- 皮肤贴图 ---------------- */
const players = [
  ['miu_xi', 'MHF_Allay'],
  ['zhoo', 'jeb_'],
  ['steve', 'Steve'],
  ['pi4yer', 'Dinnerbone'],
  ['blockhelm', 'Grumm'],
];
const heads = ['miu_xi', 'zhoo', 'steve', 'pi4yer', 'blockhelm'];

async function download(url, dest) {
  const res = await fetch(url, { headers: { 'user-agent': 'LivelyCraftLauncher/0.1' } });
  if (!res.ok) throw new Error(`${res.status} ${url}`);
  const buf = Buffer.from(await res.arrayBuffer());
  fs.writeFileSync(dest, buf);
  return buf.length;
}

for (const [file, name] of players) {
  try {
    const n = await download(`https://mc-heads.net/skin/${name}`, path.join(pub, 'skins', `${file}.png`));
    console.log('skin', file, name, n);
  } catch (e) {
    console.warn('skin failed', name, e.message);
  }
}
for (const file of heads) {
  try {
    const n = await download(`https://mc-heads.net/avatar/${file === 'pi4yer' ? 'Dinnerbone' : file === 'miu_xi' ? 'MHF_Allay' : file === 'zhoo' ? 'jeb_' : file === 'blockhelm' ? 'Grumm' : 'Steve'}/96`, path.join(pub, 'skins', `${file}_head.png`));
    console.log('head', file, n);
  } catch (e) {
    console.warn('head failed', file, e.message);
  }
}
try {
  const n = await download('https://mc-heads.net/cape/Grumm', path.join(pub, 'skins', 'cape_mojang.png'));
  console.log('cape', n);
} catch (e) {
  console.warn('cape failed', e.message);
}
console.log('assets done');
