using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

public sealed class ServerPingService
{
    public async Task<PingResult> PingAsync(string host, int port = 25565, int timeoutMs = 5000, CancellationToken ct = default)
    {
        var target = await ResolveSrvAsync(host, port, ct);
        var started = DateTime.UtcNow;
        // 整个交换（连接 + 写 + 读）共用一个超时令牌：只给连接设超时时，
        // 对端接受 TCP 后一直不回包会让异步读取永远挂住，刷新服务器状态就卡死。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(target.host, target.port, timeout.Token).ConfigureAwait(false);

            using var stream = client.GetStream();
            // 握手仍使用用户填写的原始域名/端口，只有 TCP 连接走 SRV 解析出的目标（与官方客户端一致）。
            var handshake = BuildHandshake(host, port);
            await stream.WriteAsync(handshake, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(BuildStatusRequest(), timeout.Token).ConfigureAwait(false);

            var packet = await ReadPacketAsync(stream, timeout.Token).ConfigureAwait(false);
            if (packet is null) return new PingResult { Online = false };
            var json = packet.Value.Payload;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? version = null, motd = null, favicon = null;
            if (root.TryGetProperty("version", out var v) && v.TryGetProperty("name", out var vn)) version = vn.GetString();
            if (root.TryGetProperty("description", out var desc)) motd = MotdText(desc);
            if (root.TryGetProperty("favicon", out var icon) && icon.ValueKind == JsonValueKind.String) favicon = icon.GetString();
            int? online = null, max = null;
            if (root.TryGetProperty("players", out var players))
            {
                if (players.TryGetProperty("online", out var o) && o.TryGetInt32(out var oc)) online = oc;
                if (players.TryGetProperty("max", out var m) && m.TryGetInt32(out var mc)) max = mc;
            }
            return new PingResult
            {
                Online = true,
                Version = version,
                Motd = motd,
                Favicon = favicon,
                PlayersOnline = online,
                PlayersMax = max,
                Ping = (int)(DateTime.UtcNow - started).TotalMilliseconds,
            };
        }
        catch
        {
            return new PingResult { Online = false };
        }
    }

    private static async Task<(string host, int port)> ResolveSrvAsync(string host, int port, CancellationToken ct)
    {
        // 只对默认端口且非 IP 的地址查询 _minecraft._tcp SRV 记录（大量代理/自建服依赖它）。
        if (port != 25565 || IPAddress.TryParse(host, out _)) return (host, port);
        try
        {
            var srv = await Task.Run(() => QuerySrv("_minecraft._tcp." + host), ct).ConfigureAwait(false);
            if (srv is { } value && !string.IsNullOrWhiteSpace(value.target) && value.port > 0)
                return (value.target, value.port);
        }
        catch
        {
            /* SRV 查询失败就按原地址连接 */
        }
        return (host, port);
    }

    private static (string target, int port)? QuerySrv(string name)
    {
        IntPtr results = IntPtr.Zero;
        try
        {
            var rc = DnsQuery(name, 33 /* DNS_TYPE_SRV */, 0, IntPtr.Zero, out results, IntPtr.Zero);
            if (rc != 0 || results == IntPtr.Zero) return null;
            (string target, int port)? best = null;
            var current = results;
            while (current != IntPtr.Zero)
            {
                var record = Marshal.PtrToStructure<DnsRecord>(current);
                if (record.Type == 33 && record.Data != IntPtr.Zero)
                {
                    var data = Marshal.PtrToStructure<DnsSrvData>(record.Data);
                    if (data.Port > 0 && data.NameTarget != IntPtr.Zero)
                    {
                        var target = Marshal.PtrToStringUni(data.NameTarget)?.TrimEnd('.');
                        if (!string.IsNullOrWhiteSpace(target))
                        {
                            best = (target!, data.Port);
                            break;
                        }
                    }
                }
                current = record.Next;
            }
            return best;
        }
        finally
        {
            if (results != IntPtr.Zero) DnsRecordListFree(results, 0);
        }
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsQuery_W", CharSet = CharSet.Unicode)]
    private static extern int DnsQuery(string name, ushort type, uint options, IntPtr servers, out IntPtr results, IntPtr reserved);

    [DllImport("dnsapi.dll")]
    private static extern void DnsRecordListFree(IntPtr recordList, int freeType);

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsRecord
    {
        public IntPtr Next;
        public IntPtr Name;
        public ushort Type;
        public ushort DataLength;
        public uint Flags;
        public uint Ttl;
        public uint Reserved;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsSrvData
    {
        public IntPtr NameTarget;
        public ushort Priority;
        public ushort Weight;
        public ushort Port;
        public ushort Pad;
    }

    private static byte[] BuildHandshake(string host, int port)
    {
        using var ms = new MemoryStream();
        WriteVarInt(ms, 0x00);
        WriteVarInt(ms, -1);
        WriteString(ms, host);
        ms.WriteByte((byte)(port >> 8));
        ms.WriteByte((byte)(port & 0xFF));
        WriteVarInt(ms, 1);
        return Prefix(ms.ToArray());
    }

    private static byte[] BuildStatusRequest() => Prefix(new byte[] { 0x00 });

    private static byte[] Prefix(byte[] payload)
    {
        using var ms = new MemoryStream();
        WriteVarInt(ms, payload.Length);
        ms.Write(payload);
        return ms.ToArray();
    }

    private static async Task<(int id, string Payload)?> ReadPacketAsync(Stream stream, CancellationToken ct)
    {
        var length = await ReadVarIntAsync(stream, ct);
        // 硬上限：对端可以在长度字段里谎报任意大的值，直接按它分配会瞬间吃掉内存，甚至触发 OOM。
        if (length is <= 0 or > 2 * 1024 * 1024) return null;
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, length - read), ct);
            if (n <= 0) return null;
            read += n;
        }
        var mem = new MemoryStream(buffer);
        var id = ReadVarInt(mem);
        var textLength = ReadVarInt(mem);
        if (textLength <= 0 || textLength > mem.Length - mem.Position) return (id, "");
        var text = new byte[textLength];
        mem.ReadExactly(text, 0, textLength);
        return (id, Encoding.UTF8.GetString(text));
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        var v = (uint)value;
        while (v >= 0x80)
        {
            stream.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }
        stream.WriteByte((byte)v);
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteVarInt(stream, bytes.Length);
        stream.Write(bytes);
    }

    private static int ReadVarInt(Stream stream)
    {
        var value = 0;
        var size = 0;
        while (true)
        {
            var b = stream.ReadByte();
            if (b < 0) return 0;
            value |= (b & 0x7F) << (7 * size);
            size++;
            if ((b & 0x80) == 0 || size > 5) return value;
        }
    }

    private static async Task<int> ReadVarIntAsync(Stream stream, CancellationToken ct)
    {
        var value = 0;
        var size = 0;
        var buffer = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(buffer, ct);
            if (n <= 0) return 0;
            var b = buffer[0];
            value |= (b & 0x7F) << (7 * size);
            size++;
            if ((b & 0x80) == 0 || size > 5) return value;
        }
    }

    public static string MotdText(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) return element.GetString() ?? "";
        if (element.ValueKind == JsonValueKind.Array)
        {
            return string.Concat(element.EnumerateArray().Select(MotdText));
        }
        var text = element.TryGetProperty("text", out var t) ? t.GetString() : "";
        if (element.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array)
        {
            text += string.Concat(extra.EnumerateArray().Select(MotdText));
        }
        return text ?? "";
    }
}
