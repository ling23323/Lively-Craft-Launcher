using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace LivelyCraft.Services;

public sealed class LanWorld
{
    public string Motd { get; init; } = "";
    public string Address { get; init; } = "";
    public int Port { get; init; }
    public string Version { get; init; } = "";
}

/// <summary>监听 Minecraft 局域网世界的广播（UDP 4445 / 组播 224.0.2.60），列出可加入的世界。</summary>
public sealed class LanDiscoveryService
{
    private static readonly Regex MotdRegex = new(@"\[MOTD\](.*?)\[/MOTD\]", RegexOptions.Compiled);
    private static readonly Regex AdRegex = new(@"\[AD\](.*?)\[/AD\]", RegexOptions.Compiled);

    /// <summary>最近一次发现失败的可读原因（成功或正常结束时为 null），供界面显示。</summary>
    public string? Status { get; private set; }

    public async Task<List<LanWorld>> DiscoverAsync(TimeSpan window, CancellationToken ct = default)
    {
        Status = null;
        var found = new Dictionary<string, LanWorld>(StringComparer.Ordinal);
        using var udp = new UdpClient();
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        try
        {
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 4445));
            udp.JoinMulticastGroup(IPAddress.Parse("224.0.2.60"));
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException)
        {
            // 端口被占用或组播不可用时仍尝试单播监听，但要让用户知道发现能力受限。
            Status = $"局域网发现初始化失败（{ex.Message}），可能无法发现局域网世界。";
            AppServices.Log("[局域网] " + Status);
        }

        var deadline = DateTime.UtcNow + window;
        var failureLogged = false;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                var result = await udp.ReceiveAsync(timeout.Token);
                var text = Encoding.UTF8.GetString(result.Buffer);
                var motd = MotdRegex.Match(text).Groups[1].Value;
                var ad = AdRegex.Match(text).Groups[1].Value;
                if (!int.TryParse(ad, out var port) || port <= 0 || port > 65535) continue;
                var host = result.RemoteEndPoint.Address.ToString();
                var key = $"{host}:{port}";
                found[key] = new LanWorld
                {
                    Motd = string.IsNullOrWhiteSpace(motd) ? "局域网世界" : motd,
                    Address = $"{host}:{port}",
                    Port = port,
                };
            }
            catch (OperationCanceledException)
            {
                /* 本轮没有广播，继续等 */
            }
            catch (Exception ex) when (ex is SocketException or InvalidOperationException)
            {
                // 套接字进入不可用状态（例如端口占用后反复失败）：只记录一次并结束本轮接收，
                // 不能把异常抛给 async void 的界面调用方（会直接崩应用）。
                if (!failureLogged)
                {
                    failureLogged = true;
                    Status = $"局域网发现已停止：网络监听不可用（{ex.Message}）。";
                    AppServices.Log("[局域网] " + Status);
                }
                break;
            }
        }

        return found.Values.OrderBy(w => w.Motd).ToList();
    }
}
