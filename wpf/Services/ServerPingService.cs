using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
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

    /// <summary>SRV 查询结果缓存：服务器状态刷新 / 重连会重复查询，10 分钟内复用；无结果缓存 1 分钟。</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime ExpiresUtc, string? Target, int Port)> SrvCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>DoH(JSON) 端点：阿里 DNS 国内可用，其余作为兜底。</summary>
    private static readonly string[] DohEndpoints =
    {
        "https://dns.alidns.com/resolve",
        "https://dns.google/resolve",
        "https://cloudflare-dns.com/dns-query",
    };

    private static readonly HttpClient Doh = CreateDohClient();

    private static HttpClient CreateDohClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/dns-json");
        return client;
    }

    /// <summary>
    /// 用 DNS-over-HTTPS(JSON) 查询 <c>_minecraft._tcp</c> 的 SRV 记录。
    /// 旧实现 P/Invoke DnsQuery 并直接 Marshal 解析 DNS_RECORD：遇到真正带 SRV 记录的域名
    /// （例如 mcawa.xin / hypixel.net）会读到无效指针抛 AccessViolationException，直接把进程打崩
    /// （对应「添加服务器后闪退」）。纯托管 JSON 解析没有这个风险，查不到就按原地址直连。
    /// </summary>
    private static async Task<(string host, int port)> ResolveSrvAsync(string host, int port, CancellationToken ct)
    {
        // 只对默认端口且非 IP 的地址查询 SRV（大量代理 / 自建服依赖它）。
        if (port != 25565 || string.IsNullOrWhiteSpace(host) || IPAddress.TryParse(host, out _)) return (host, port);

        var key = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (SrvCache.TryGetValue(key, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
        {
            return cached.Target is null ? (host, port) : (cached.Target, cached.Port);
        }

        var resolved = await QuerySrvDohAsync(key, ct).ConfigureAwait(false);
        SrvCache[key] = (
            DateTime.UtcNow.Add(resolved is null ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(10)),
            resolved?.Target,
            resolved?.Port ?? 0);
        return resolved is null ? (host, port) : (resolved.Value.Target, resolved.Value.Port);
    }

    private static async Task<(string Target, int Port)?> QuerySrvDohAsync(string host, CancellationToken ct)
    {
        var name = Uri.EscapeDataString("_minecraft._tcp." + host);
        foreach (var endpoint in DohEndpoints)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                var json = await Doh.GetStringAsync($"{endpoint}?name={name}&type=SRV", timeout.Token).ConfigureAwait(false);
                if (ParseSrvJson(json) is { } value) return value;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                /* 端点不可用 / 格式异常：换下一个 */
            }
        }
        return null;
    }

    /// <summary>
    /// 解析 DoH JSON 里第一条 SRV 答案：<c>Answer[].type == 33</c>，<c>data</c> 形如
    /// <c>"优先级 权重 端口 目标"</c>。没有 SRV / JSON 非法时返回 null（纯函数，便于自检）。
    /// </summary>
    internal static (string Target, int Port)? ParseSrvJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            foreach (var answer in answers.EnumerateArray())
            {
                if (!answer.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Number || type.GetInt32() != 33)
                {
                    continue;
                }
                if (!answer.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String) continue;
                var parts = (data.GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4) continue;
                if (!int.TryParse(parts[2], out var srvPort) || srvPort is < 1 or > 65535) continue;
                var target = parts[3].Trim().TrimEnd('.');
                if (target.Length == 0) continue;
                return (target, srvPort);
            }
        }
        catch
        {
            // 非法 JSON 当作「没有 SRV 记录」，回退直连。
        }
        return null;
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
