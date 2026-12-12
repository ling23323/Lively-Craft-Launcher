import net from 'node:net';
import dns from 'node:dns';

/** 解析 _minecraft._tcp SRV 记录（仅在未显式指定端口时使用） */
async function resolveSrv(host: string, port: number): Promise<{ host: string; port: number }> {
  if (port !== 25565 || net.isIP(host)) return { host, port };
  try {
    const records = await dns.promises.resolveSrv(`_minecraft._tcp.${host}`);
    if (records.length) {
      const best = [...records].sort((a, b) => a.priority - b.priority || b.weight - a.weight)[0];
      return { host: best.name.replace(/\.$/, ''), port: best.port };
    }
  } catch {
    /* 没有 SRV 记录时回退到原地址 */
  }
  return { host, port };
}

export interface PingResult {
  online: boolean;
  version?: string;
  motd?: string;
  playersOnline?: number;
  playersMax?: number;
  ping?: number;
  icon?: string;
}

function writeVarInt(value: number): Buffer {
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

function readVarInt(buf: Buffer, offset: number): { value: number; size: number } {
  let value = 0;
  let size = 0;
  let byte = 0;
  do {
    byte = buf[offset + size];
    value |= (byte & 0x7f) << (7 * size);
    size++;
  } while (byte & 0x80 && size < 5);
  return { value, size };
}

function stringPacket(value: string): Buffer {
  const data = Buffer.from(value, 'utf8');
  return Buffer.concat([writeVarInt(data.length), data]);
}

export async function pingServer(host: string, port = 25565, timeout = 5000): Promise<PingResult> {
  const target = await resolveSrv(host, port);
  return new Promise((resolve) => {
    const started = Date.now();
    let settled = false;
    const socket = new net.Socket();
    let buffer = Buffer.alloc(0);

    const done = (result: PingResult) => {
      if (settled) return;
      settled = true;
      socket.destroy();
      resolve(result);
    };

    const timer = setTimeout(() => done({ online: false }), timeout);

    socket.setTimeout(timeout);
    socket.on('timeout', () => done({ online: false }));
    socket.on('error', () => done({ online: false }));

    socket.on('data', (chunk) => {
      buffer = Buffer.concat([buffer, chunk]);
      while (buffer.length > 0) {
        let length: number;
        let size: number;
        try {
          const r = readVarInt(buffer, 0);
          length = r.value;
          size = r.size;
        } catch {
          return;
        }
        if (buffer.length < size + length) return;
        const packet = buffer.subarray(size, size + length);
        buffer = buffer.subarray(size + length);
        const id = readVarInt(packet, 0);
        const payload = packet.subarray(id.size);
        const strLen = readVarInt(payload, 0);
        const json = payload.subarray(strLen.size, strLen.size + strLen.value).toString('utf8');
        try {
          const data = JSON.parse(json) as {
            version?: { name?: string };
            players?: { online?: number; max?: number };
            description?: unknown;
            favicon?: string;
          };
          clearTimeout(timer);
          done({
            online: true,
            version: data.version?.name,
            motd: typeof data.description === 'string' ? data.description : motdToText(data.description),
            playersOnline: data.players?.online,
            playersMax: data.players?.max,
            ping: Date.now() - started,
            icon: data.favicon,
          });
        } catch {
          done({ online: false });
        }
      }
    });

    socket.on('connect', () => {
      try {
        const hostBuf = stringPacket(target.host);
        const portBuf = Buffer.alloc(2);
        portBuf.writeUInt16BE(target.port);
        const handshake = Buffer.concat([writeVarInt(0x00), writeVarInt(-1), hostBuf, portBuf, writeVarInt(1)]);
        const request = Buffer.concat([writeVarInt(0x00)]);
        // 握手与状态请求合并为一次写入（两个独立的数据包）
        socket.write(
          Buffer.concat([
            writeVarInt(handshake.length),
            handshake,
            writeVarInt(request.length),
            request,
          ])
        );
      } catch {
        done({ online: false });
      }
    });

    socket.connect(target.port, target.host);
  });
}

function motdToText(desc: unknown, depth = 0): string {
  if (!desc || depth > 6) return '';
  if (typeof desc === 'string') return desc;
  if (Array.isArray(desc)) return desc.map((d) => motdToText(d, depth + 1)).join('');
  if (typeof desc === 'object') {
    const d = desc as { text?: string; extra?: unknown[] };
    return `${d.text ?? ''}${(d.extra ?? []).map((e) => motdToText(e, depth + 1)).join('')}`;
  }
  return '';
}

/** 去掉 § 颜色代码 */
export function stripMotd(motd?: string): string {
  return (motd ?? '').replace(/§[0-9a-fk-or]/gi, '');
}
