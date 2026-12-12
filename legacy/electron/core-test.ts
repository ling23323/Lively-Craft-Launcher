/**
 * 核心逻辑自测（不依赖 Electron 渲染层）
 * 运行方式见 package.json 的 test:core 脚本（esbuild 打包后由 node 执行）
 */
import net from 'node:net';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { analyzeLog } from '../electron/core/crash';
import { detectJava, requiredJava } from '../electron/core/java';
import { mergeVersions, MojangClient, classpathOf } from '../electron/core/mojang';
import { pingServer } from '../electron/core/servers';
import { mirror } from '../electron/core/downloader';
import { dataRoot, dirs } from '../electron/core/paths';
import { readProfile, syncProfile, writeProfile } from '../electron/core/config';
import { removeMod, scanMods, toggleMod } from '../electron/core/instances';
import AdmZip from 'adm-zip';

let passed = 0;
let failed = 0;

function check(name: string, ok: boolean, extra?: unknown) {
  if (ok) {
    passed++;
    console.log(`  ✓ ${name}`);
  } else {
    failed++;
    console.log(`  ✗ ${name}`, extra ?? '');
  }
}

async function main() {
  console.log('\n[1] 路径与数据目录');
  process.env.LCL_DATA_DIR = path.join(os.tmpdir(), 'lcl-core-test');
  check('dataRoot 使用 LCL_DATA_DIR', dataRoot() === process.env.LCL_DATA_DIR, dataRoot());
  check('meta 目录位于缓存下', dirs.meta().includes('cache'), dirs.meta());

  console.log('\n[2] Java 检测');
  const javas = detectJava();
  check('至少检测到一个 Java', javas.length > 0, javas.length);
  if (javas.length) {
    const first = javas[0];
    console.log(`    → ${first.vendor} ${first.version} (major ${first.major}) ${first.path}`);
    check('Java 大版本解析正确', first.major >= 8 && first.major < 100, first.major);
    check('存在可用的 Java 路径', fs.existsSync(first.path), first.path);
  }
  check('1.12.2 需要 Java 8', requiredJava('1.12.2') === 8, requiredJava('1.12.2'));
  check('1.20.1 需要 Java 17+', requiredJava('1.20.1') >= 17, requiredJava('1.20.1'));
  check('1.20.6 需要 Java 21', requiredJava('1.20.6') === 21, requiredJava('1.20.6'));

  console.log('\n[3] 版本合并');
  const parent = {
    id: '1.20.1',
    type: 'release',
    mainClass: 'net.minecraft.client.main.Main',
    libraries: [{ name: 'a:b:1' }, { name: 'c:d:2' }],
    arguments: { jvm: ['-cp', '${classpath}'], game: ['--version', '${version_name}'] },
    assetIndex: { id: '5', url: 'https://x' },
    downloads: { client: { url: 'https://client' } },
  };
  const child = {
    id: 'fabric-loader-0.15-1.20.1',
    mainClass: 'net.fabricmc.loader.impl.launch.knot.KnotClient',
    inheritsFrom: '1.20.1',
    libraries: [{ name: 'fabric:loader:0.15' }],
  };
  const merged = mergeVersions(parent as never, child as never);
  check('子版本 mainClass 覆盖父版本', merged.mainClass.includes('KnotClient'), merged.mainClass);
  check('libraries 追加', merged.libraries.length === 3, merged.libraries.length);
  check('assetIndex 继承', merged.assetIndex?.id === '5', merged.assetIndex?.id);
  check('client 下载信息继承', merged.downloads?.client?.url === 'https://client');
  check('合并后不再有 inheritsFrom', merged.inheritsFrom === undefined);

  console.log('\n[4] 镜像地址替换');
  check(
    'libraries 走 BMCLAPI',
    mirror('https://libraries.minecraft.net/net/example/lib.jar', 'bmclapi') === 'https://bmclapi2.bangbang93.com/maven/net/example/lib.jar',
    mirror('https://libraries.minecraft.net/net/example/lib.jar', 'bmclapi')
  );
  check(
    '官方源不改写',
    mirror('https://libraries.minecraft.net/net/example/lib.jar', 'official') === 'https://libraries.minecraft.net/net/example/lib.jar'
  );

  console.log('\n[5] Mojang 版本元数据（真实网络）');
  const client = new MojangClient('bmclapi', dirs.meta());
  try {
    const manifest = await client.manifest();
    check('版本清单可下载', manifest.length > 100, manifest.length);
    check('清单包含 1.20.1', manifest.some((v) => v.id === '1.20.1'));
    const json = await client.versionJson('1.20.1');
    check('版本 JSON 有 mainClass', json.mainClass === 'net.minecraft.client.main.Main', json.mainClass);
    check('版本 JSON 有依赖库', (json.libraries ?? []).length > 30, (json.libraries ?? []).length);
    check('版本 JSON 有资源索引', !!json.assetIndex?.id, json.assetIndex?.id);
    check('版本 JSON 有客户端下载地址', !!json.downloads?.client?.url);
    const cp = classpathOf(json, path.join(dirs.root(), 'libraries'), path.join(dirs.root(), 'versions/1.20.1/1.20.1.jar'));
    check('classpath 去重后数量合理', cp.classpath.length > 20, cp.classpath.length);
  } catch (e) {
    check('Mojang 元数据下载', false, (e as Error).message);
  }

  console.log('\n[6] 服务器列表 ping（本地模拟 SLP 服务）');
  const server = net.createServer((socket) => {
    socket.once('data', () => {
      const json = JSON.stringify({
        version: { name: '1.20.1', protocol: 763 },
        players: { online: 12, max: 100 },
        description: { text: 'Lively Test Server' },
      });
      const payload = Buffer.from(json, 'utf8');
      const body = Buffer.concat([Buffer.from([0x00]), varint(payload.length), payload]);
      socket.write(Buffer.concat([varint(body.length), body]));
    });
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const port = (server.address() as net.AddressInfo).port;
  const ping = await pingServer('127.0.0.1', port, 3000);
  server.close();
  check('ping 成功', ping.online === true, ping);
  check('解析 MOTD', (ping.motd ?? '').includes('Lively Test Server'), ping.motd);
  check('解析在线人数', ping.playersOnline === 12 && ping.playersMax === 100, `${ping.playersOnline}/${ping.playersMax}`);
  const offline = await pingServer('127.0.0.1', 1, 1200);
  check('离线服务器返回 offline', offline.online === false);

  console.log('\n[7] 崩溃日志分析');
  const dep = analyzeLog(
    [
      '[main/ERROR]: Mod \'OptiGUI (optigui)\' 2.3.0-beta.10+26.2 requires version 1.13.12+kotlin.2.4.0 or later of fabric-language-kotlin, which is missing!',
      'net.fabricmc.loader.impl.FormattedException: Mod resolution encountered an incompatible mod set!',
    ],
    -1
  );
  check('识别缺失前置', dep.kind === 'missing-dependency', dep.kind);
  const java = analyzeLog(['java.lang.UnsupportedClassVersionError: compiled by a more recent version of the Java Runtime (class file version 65.0)'], 1);
  check('识别 Java 版本问题', java.kind === 'java-version', java.kind);
  const oom = analyzeLog(['java.lang.OutOfMemoryError: Java heap space'], 1);
  check('识别内存不足', oom.kind === 'memory', oom.kind);
  const unknown = analyzeLog(['some other failure'], 1);
  check('未知错误有兜底报告', unknown.sections.length > 0 && unknown.suggestions.length > 0);

  console.log('\n[8] options.txt 配置读写');
  const cfgDir = path.join(process.env.LCL_DATA_DIR!, 'cfg-test');
  const cfgDir2 = path.join(process.env.LCL_DATA_DIR!, 'cfg-copy');
  fs.mkdirSync(cfgDir, { recursive: true });
  writeProfile(cfgDir, {
    fov: 100,
    sensitivity: 72,
    renderDistance: 16,
    viewBobbing: false,
    keybinds: { forward: 'W', jump: '空格' },
    resourcePacks: ['Fresh Animations', 'Stay True'],
  });
  const profile = readProfile(cfgDir, 'inst-1');
  check('写入并读回视场角', profile.fov === 100, profile.fov);
  check('灵敏度百分比往返', profile.sensitivity === 72, profile.sensitivity);
  check('布尔值往返', profile.viewBobbing === false, profile.viewBobbing);
  check('按键往返', profile.keybinds.forward === 'W' && profile.keybinds.jump === '空格', profile.keybinds);
  check('资源包顺序往返', profile.resourcePacks[0] === 'Fresh Animations', profile.resourcePacks);
  const synced = syncProfile(cfgDir, [cfgDir2]);
  check('配置同步到单个实例', synced === 1 && fs.existsSync(path.join(cfgDir2, 'options.txt')));

  console.log('\n[9] 模组扫描与启用/禁用');
  const modInst = path.join(process.env.LCL_DATA_DIR!, 'mod-test');
  fs.mkdirSync(path.join(modInst, 'mods'), { recursive: true });
  const zipA = new AdmZip();
  zipA.addFile('fabric.mod.json', Buffer.from(JSON.stringify({ name: 'Lively Test Mod', version: '1.2.3', authors: ['Tester'] })));
  zipA.writeZip(path.join(modInst, 'mods', 'lively-test.jar'));
  const zipB = new AdmZip();
  zipB.addFile('META-INF/MANIFEST.MF', Buffer.from('Manifest-Version: 1.0\r\nImplementation-Title: Forge Test\r\nImplementation-Version: 2.0\r\n\r\n'));
  zipB.writeZip(path.join(modInst, 'mods', 'forge-test.jar'));
  const scanned = scanMods(modInst);
  check('扫描到两个模组', scanned.length === 2, scanned.length);
  check('解析 Fabric 元数据', scanned.some((m) => m.name === 'Lively Test Mod'), scanned.map((m) => m.name));
  check('解析 Forge MANIFEST', scanned.some((m) => m.name === 'Forge Test'), scanned.map((m) => m.name));
  const renamed = toggleMod(modInst, 'lively-test.jar', false);
  check('禁用后改名为 .disabled', renamed.endsWith('.jar.disabled') && fs.existsSync(path.join(modInst, 'mods', renamed)), renamed);
  const enabledAgain = toggleMod(modInst, renamed, true);
  check('重新启用恢复 .jar', enabledAgain === 'lively-test.jar', enabledAgain);
  removeMod(modInst, 'forge-test.jar');
  check('删除模组文件', !fs.existsSync(path.join(modInst, 'mods', 'forge-test.jar')));

  console.log(`\n结果：${passed} 通过 / ${failed} 失败`);
  if (failed > 0) process.exitCode = 1;
}

function varint(value: number): Buffer {
  const bytes: number[] = [];
  let v = value;
  do {
    let temp = v & 0x7f;
    v >>>= 7;
    if (v !== 0) temp |= 0x80;
    bytes.push(temp);
  } while (v !== 0);
  return Buffer.from(bytes);
}

main().catch((e) => {
  console.error('测试异常：', e);
  process.exitCode = 1;
});
