import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import type { Account } from '../../src/shared/types';
import { ensureDir } from './paths';
import { authTokenFile, store } from './store';

const MSA_DEVICE = 'https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode';
const MSA_TOKEN = 'https://login.microsoftonline.com/consumers/oauth2/v2.0/token';
const XBL_AUTH = 'https://user.auth.xboxlive.com/user/authenticate';
const XSTS_AUTH = 'https://xsts.auth.xboxlive.com/xsts/authorize';
const MC_LOGIN = 'https://api.minecraftservices.com/authentication/login_with_xbox';
const MC_PROFILE = 'https://api.minecraftservices.com/minecraft/profile';
const AUTHLIB_LATEST = 'https://authlib-injector.yushi.moe/artifact/latest.json';
/** 缓存 jar 的最小合法体积（100KB）；小于该值视为下载不完整 */
const AUTHLIB_MIN_BYTES = 100 * 1024;

export const DEFAULT_CLIENT_ID = '00000000402b5328';

function uuidFromName(name: string): string {
  const hash = crypto.createHash('md5').update(`OfflinePlayer:${name}`).digest();
  hash[6] = (hash[6] & 0x0f) | 0x30;
  hash[8] = (hash[8] & 0x3f) | 0x80;
  const hex = hash.toString('hex');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

interface TokenFile {
  [accountId: string]: { accessToken: string; refreshToken?: string; expiresAt: number; type: Account['type'] };
}

function readTokens(): TokenFile {
  try {
    return JSON.parse(fs.readFileSync(authTokenFile(), 'utf8')) as TokenFile;
  } catch {
    return {};
  }
}

export function saveToken(accountId: string, token: TokenFile[string]) {
  const all = readTokens();
  all[accountId] = token;
  fs.writeFileSync(authTokenFile(), JSON.stringify(all, null, 2), 'utf8');
}

export function tokenFor(accountId: string): TokenFile[string] | undefined {
  return readTokens()[accountId];
}

export function createOfflineAccount(name: string): Account {
  const account: Account = {
    id: `offline-${crypto.randomUUID()}`,
    type: 'offline',
    name,
    uuid: uuidFromName(name),
    lastUsed: Date.now(),
  };
  return account;
}

/* ---------------- Microsoft ---------------- */
interface DeviceCodeResponse {
  device_code: string;
  user_code: string;
  verification_uri: string;
  expires_in: number;
  interval: number;
  message?: string;
}

export async function beginMicrosoft(clientId = DEFAULT_CLIENT_ID): Promise<DeviceCodeResponse> {
  const body = new URLSearchParams({ client_id: clientId, scope: 'XboxLive.signin offline_access' });
  const res = await fetch(MSA_DEVICE, { method: 'POST', body, headers: { 'content-type': 'application/x-www-form-urlencoded' } });
  if (!res.ok) throw new Error(`微软设备码申请失败：${res.status} ${await res.text()}`);
  return (await res.json()) as DeviceCodeResponse;
}

async function pollMsaToken(deviceCode: string, clientId: string): Promise<{ access_token: string; refresh_token: string; expires_in: number }> {
  for (let i = 0; i < 240; i++) {
    const body = new URLSearchParams({
      grant_type: 'urn:ietf:params:oauth:grant-type:device_code',
      client_id: clientId,
      device_code: deviceCode,
    });
    const res = await fetch(MSA_TOKEN, { method: 'POST', body, headers: { 'content-type': 'application/x-www-form-urlencoded' } });
    const json = (await res.json()) as { access_token?: string; refresh_token?: string; expires_in?: number; error?: string };
    if (res.ok && json.access_token && json.refresh_token) {
      return { access_token: json.access_token, refresh_token: json.refresh_token, expires_in: json.expires_in ?? 3600 };
    }
    if (json.error && !['authorization_pending', 'slow_down'].includes(json.error)) {
      throw new Error(`微软登录失败：${json.error}`);
    }
    await new Promise((r) => setTimeout(r, 2500));
  }
  throw new Error('微软登录超时，请重试');
}

async function msaToProfile(msAccessToken: string): Promise<{ name: string; uuid: string; accessToken: string; expiresAt: number; skinUrl?: string }> {
  const xbl = await fetch(XBL_AUTH, {
    method: 'POST',
    headers: { 'content-type': 'application/json', accept: 'application/json' },
    body: JSON.stringify({
      Properties: { AuthMethod: 'RPS', SiteName: 'user.auth.xboxlive.com', RpsTicket: `d=${msAccessToken}` },
      RelyingParty: 'http://auth.xboxlive.com',
      TokenType: 'JWT',
    }),
  });
  if (!xbl.ok) throw new Error(`Xbox Live 认证失败：${xbl.status}`);
  const xblJson = (await xbl.json()) as { Token: string; DisplayClaims: { xui: { uhs: string }[] } };
  const uhs = xblJson.DisplayClaims.xui[0].uhs;

  const xsts = await fetch(XSTS_AUTH, {
    method: 'POST',
    headers: { 'content-type': 'application/json', accept: 'application/json' },
    body: JSON.stringify({
      Properties: { SandboxId: 'RETAIL', UserTokens: [xblJson.Token] },
      RelyingParty: 'rp://api.minecraftservices.com/',
      TokenType: 'JWT',
    }),
  });
  if (!xsts.ok) {
    const err = (await xsts.json().catch(() => ({}))) as { XErr?: number };
    throw new Error(err.XErr === 2148916233 ? '该微软账户没有 Xbox 档案，请先创建' : `XSTS 认证失败：${xsts.status}`);
  }
  const xstsJson = (await xsts.json()) as { Token: string };

  const login = await fetch(MC_LOGIN, {
    method: 'POST',
    headers: { 'content-type': 'application/json', accept: 'application/json' },
    body: JSON.stringify({ identityToken: `XBL3.0 x=${uhs};${xstsJson.Token}` }),
  });
  if (!login.ok) throw new Error(`Minecraft 登录失败：${login.status}`);
  const loginJson = (await login.json()) as { access_token: string; expires_in: number };

  const profileRes = await fetch(MC_PROFILE, { headers: { authorization: `Bearer ${loginJson.access_token}` } });
  if (!profileRes.ok) throw new Error(profileRes.status === 404 ? '该账户没有购买 Minecraft' : `获取档案失败：${profileRes.status}`);
  const profile = (await profileRes.json()) as { id: string; name: string; skins?: { url: string; state: string }[] };
  const skin = profile.skins?.find((s) => s.state === 'ACTIVE')?.url;
  return {
    name: profile.name,
    uuid: profile.id,
    accessToken: loginJson.access_token,
    expiresAt: Date.now() + (loginJson.expires_in ?? 86_400) * 1000,
    skinUrl: skin,
  };
}

export async function completeMicrosoft(deviceCode: string, clientId = DEFAULT_CLIENT_ID): Promise<Account> {
  const token = await pollMsaToken(deviceCode, clientId);
  const profile = await msaToProfile(token.access_token);
  const account: Account = {
    id: `msa-${profile.uuid}`,
    type: 'microsoft',
    name: profile.name,
    uuid: profile.uuid,
    skinUrl: profile.skinUrl,
    expiresAt: profile.expiresAt,
    lastUsed: Date.now(),
  };
  saveToken(account.id, { accessToken: profile.accessToken, refreshToken: token.refresh_token, expiresAt: profile.expiresAt, type: 'microsoft' });
  return account;
}

export async function refreshMicrosoft(refreshToken: string, clientId = DEFAULT_CLIENT_ID): Promise<{ accessToken: string; expiresAt: number; refreshToken: string }> {
  const body = new URLSearchParams({ grant_type: 'refresh_token', client_id: clientId, refresh_token: refreshToken, scope: 'XboxLive.signin offline_access' });
  const res = await fetch(MSA_TOKEN, { method: 'POST', body, headers: { 'content-type': 'application/x-www-form-urlencoded' } });
  if (!res.ok) throw new Error('令牌刷新失败，需要重新登录');
  const json = (await res.json()) as { access_token: string; refresh_token: string; expires_in: number };
  const profile = await msaToProfile(json.access_token);
  return { accessToken: profile.accessToken, expiresAt: profile.expiresAt, refreshToken: json.refresh_token };
}

/* ---------------- 第三方（Yggdrasil / authlib-injector） ---------------- */
export async function authenticateThirdParty(input: { apiBase: string; username: string; password: string }): Promise<Account> {
  const clientToken = crypto.randomUUID().replace(/-/g, '');
  const base = input.apiBase.replace(/\/+$/, '');
  const res = await fetch(`${base}/authserver/authenticate`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ username: input.username, password: input.password, clientToken, agent: { name: 'Minecraft', version: 1 }, requestUser: true }),
  });
  if (!res.ok) {
    const text = await res.text();
    throw new Error(res.status === 403 ? '用户名或密码错误' : `外置登录失败：${res.status} ${text.slice(0, 120)}`);
  }
  const json = (await res.json()) as {
    accessToken: string;
    clientToken: string;
    selectedProfile?: { id: string; name: string };
    availableProfiles?: { id: string; name: string }[];
  };
  const profile = json.selectedProfile ?? json.availableProfiles?.[0];
  if (!profile) throw new Error('该账户没有可用的角色');
  const account: Account = {
    id: `ygg-${profile.id}`,
    type: 'thirdparty',
    name: profile.name,
    uuid: profile.id,
    thirdParty: { apiBase: base, authlibUrl: base, serverName: new URL(base).host },
    lastUsed: Date.now(),
  };
  saveToken(account.id, { accessToken: json.accessToken, expiresAt: Date.now() + 86_400_000, type: 'thirdparty' });
  return account;
}

export function activeAccountToken(accountId: string): string | undefined {
  return tokenFor(accountId)?.accessToken;
}

/**
 * 确保 authlib-injector.jar 已缓存到 <dataDir>/java/：
 * 已存在且大于 100KB 直接复用，否则从官方 latest.json 的 download_url 下载；
 * 网络或写入失败抛出错误。
 */
export async function ensureAuthlibInjector(dataDir: string): Promise<string> {
  const jarPath = path.join(dataDir, 'java', 'authlib-injector.jar');
  try {
    const stat = fs.statSync(jarPath);
    if (stat.isFile() && stat.size > AUTHLIB_MIN_BYTES) return jarPath;
  } catch {
    /* 尚未缓存，继续下载 */
  }

  let downloadUrl: string;
  try {
    const res = await fetch(AUTHLIB_LATEST);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const json = (await res.json()) as { download_url?: unknown };
    if (typeof json.download_url !== 'string' || !json.download_url) throw new Error('响应缺少 download_url 字段');
    downloadUrl = json.download_url;
  } catch (e) {
    throw new Error(`获取 authlib-injector 下载地址失败：${(e as Error).message}`);
  }

  let buf: Buffer;
  try {
    const res = await fetch(downloadUrl);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    buf = Buffer.from(await res.arrayBuffer());
  } catch (e) {
    throw new Error(`下载 authlib-injector 失败：${(e as Error).message}`);
  }
  if (buf.length <= AUTHLIB_MIN_BYTES) throw new Error('authlib-injector 下载内容异常（文件过小）');

  ensureDir(path.dirname(jarPath));
  const tmp = `${jarPath}.tmp-${process.pid}`;
  try {
    fs.writeFileSync(tmp, buf);
    fs.renameSync(tmp, jarPath);
  } catch (e) {
    try {
      fs.rmSync(tmp, { force: true });
    } catch {
      /* ignore */
    }
    throw new Error(`写入 authlib-injector 失败：${(e as Error).message}`);
  }
  return jarPath;
}

/** 第三方（Yggdrasil / authlib-injector）账户的访问令牌；非第三方账户返回 undefined */
export function thirdPartyToken(accountId: string): string | undefined {
  const account = store().accounts.find((a) => a.id === accountId);
  if (!account || account.type !== 'thirdparty') return undefined;
  return tokenFor(accountId)?.accessToken;
}

export function accountList(): Account[] {
  return store().accounts;
}
