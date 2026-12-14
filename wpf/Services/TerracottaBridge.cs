using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace LivelyCraft.Services;

/// <summary>陶瓦（Terracotta）当前房间状态快照。</summary>
public sealed record TerracottaRoomState(string State, string? Room, string? Url, int Index);

/// <summary>
/// 陶瓦 HTTP API 的只读桥接：陶瓦启动后会在本机回环地址提供 /state 接口，
/// 启动器据此自动读取房间码，避免用户手动复制。接口文档：
/// https://burningtnt.github.io/Terracotta/http-api/
/// </summary>
public static class TerracottaBridge
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    /// <summary>陶瓦锁文件（2 字节大端端口号）；Windows 位于 %TEMP%\terracotta\terracotta.lock。</summary>
    public static string LockFilePath => Path.Combine(Path.GetTempPath(), "terracotta", "terracotta.lock");

    /// <summary>从锁文件读取陶瓦 HTTP 端口；没有运行中的陶瓦时返回 null。</summary>
    public static int? ReadPort()
    {
        try
        {
            var path = LockFilePath;
            if (!File.Exists(path)) return null;
            // 陶瓦运行时会把锁文件以独占方式打开：必须用 ReadWrite 共享模式读，否则这里会一直拿不到端口。
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[2];
                stream.ReadExactly(bytes);
            }
            var port = (bytes[0] << 8) | bytes[1];
            return port is > 0 and <= 65535 ? port : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取 /state；陶瓦未运行、接口不通或返回异常时静默返回 null。</summary>
    public static async Task<TerracottaRoomState?> GetStateAsync(int port, CancellationToken ct = default)
    {
        try
        {
            using var response = await Client.GetAsync($"http://127.0.0.1:{port}/state", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var state = root.TryGetProperty("state", out var stateElement) && stateElement.ValueKind == JsonValueKind.String
                ? stateElement.GetString() ?? ""
                : "";
            var room = root.TryGetProperty("room", out var roomElement) && roomElement.ValueKind == JsonValueKind.String
                ? roomElement.GetString()
                : null;
            var url = root.TryGetProperty("url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String
                ? urlElement.GetString()
                : null;
            var index = root.TryGetProperty("index", out var indexElement) && indexElement.TryGetInt32(out var value) ? value : 0;
            return new TerracottaRoomState(state, room, url, index);
        }
        catch
        {
            return null;
        }
    }
}
