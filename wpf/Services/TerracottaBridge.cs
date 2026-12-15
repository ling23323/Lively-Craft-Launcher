using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace LivelyCraft.Services;

/// <summary>陶瓦（Terracotta）当前房间状态快照。</summary>
public sealed record TerracottaRoomState(string State, string? Room, string? Url, int Index);

/// <summary>
/// 陶瓦（Terracotta）HTTP API 的本地桥接：陶瓦启动后会在本机回环地址提供 /state 等接口，
/// 启动器据此自动读取房间码，并在「生成房间码 / 关闭房间」时把控制请求真正发给陶瓦。
/// 接口文档：https://burningtnt.github.io/Terracotta/http-api/
/// 所有请求都只访问 127.0.0.1:&lt;port&gt;；端口由 <see cref="ReadPort"/> 读取或由测试直接传入，不依赖真实陶瓦进程。
/// </summary>
public static class TerracottaBridge
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    /// <summary>QA / 截图用端口覆盖环境变量：设置合法端口时 <see cref="ReadPort"/> 直接返回它，不读取真实锁文件。</summary>
    public const string PortOverrideVariable = "LCL_TERRACOTTA_PORT";

    /// <summary>陶瓦锁文件（2 字节大端端口号）；Windows 位于 %TEMP%\terracotta\terracotta.lock。</summary>
    public static string LockFilePath => Path.Combine(Path.GetTempPath(), "terracotta", "terracotta.lock");

    /// <summary>
    /// 从锁文件读取陶瓦 HTTP 端口；没有运行中的陶瓦时返回 null。
    /// 若设置了环境变量 <see cref="PortOverrideVariable"/> 则优先使用它：合法端口直接返回；
    /// 非空但不是合法端口（例如 <c>off</c> / <c>0</c>）时返回 null，便于在真实陶瓦正在运行的机器上安全测试「未运行」分支。
    /// 未设置该环境变量时行为与原来完全一致（只读锁文件）。
    /// </summary>
    public static int? ReadPort()
    {
        var overrideText = Environment.GetEnvironmentVariable(PortOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overrideText))
        {
            return TryParsePort(overrideText, out var overridePort) ? overridePort : null;
        }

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

    /// <summary>
    /// GET /state/ide：重置为 waiting（待机）。用于「关闭房间」以及开房前把旧房间 / guest / exception 状态清掉。
    /// 返回请求是否成功（2xx）。接口失败 / 超时返回 false，不抛出到 UI。
    /// </summary>
    public static Task<bool> ResetToWaitingAsync(int port, CancellationToken ct = default)
        => GetOkAsync(port, "/state/ide", ct);

    /// <summary>
    /// GET /state/scanning?room=...&amp;player=...：以房主身份按指定房间码开房。
    /// 陶瓦仅在当前处于 waiting 时真正生效，因此调用前通常需要先 <see cref="ResetToWaitingAsync"/>。
    /// <paramref name="room"/> 必须能通过 <see cref="TerracottaRoomCode"/> 校验（会先规范化）；
    /// 传 null 时省略 room 参数，让陶瓦自行生成（与官方 API 一致；启动器正常流程始终传入自己生成的合法房间码）。
    /// 返回请求是否成功（2xx）。注意：陶瓦在非 waiting 状态下对 /state/scanning 也会返回 200 并静默忽略，
    /// 所以调用方仍需结合 /state 轮询确认房间码是否生效。
    /// </summary>
    public static Task<bool> StartHostingAsync(int port, string? room, string? player = null, CancellationToken ct = default)
    {
        string? normalized = null;
        if (room is not null)
        {
            normalized = TerracottaRoomCode.Normalize(room);
            if (normalized is null) return Task.FromResult(false);
        }

        var query = new List<string>();
        if (normalized is not null) query.Add("room=" + normalized);
        if (!string.IsNullOrWhiteSpace(player)) query.Add("player=" + Uri.EscapeDataString(player.Trim()));
        var path = "/state/scanning" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
        return GetOkAsync(port, path, ct);
    }

    /// <summary>
    /// GET /state/guesting?room=...&amp;player=...：以加入方身份加入指定房间码（需处于 waiting）。
    /// <paramref name="room"/> 必须能通过 <see cref="TerracottaRoomCode"/> 校验（会先规范化）。
    /// 返回请求是否成功（2xx）；房间码格式错误或当前不在 waiting 时陶瓦会返回 400，这里返回 false。
    /// </summary>
    public static Task<bool> JoinRoomAsync(int port, string? room, string? player = null, CancellationToken ct = default)
    {
        if (TerracottaRoomCode.Normalize(room) is not { } normalized) return Task.FromResult(false);
        var query = "room=" + normalized;
        if (!string.IsNullOrWhiteSpace(player)) query += "&player=" + Uri.EscapeDataString(player.Trim());
        return GetOkAsync(port, "/state/guesting?" + query, ct);
    }

    private static bool TryParsePort(string? text, out int port)
    {
        port = 0;
        return !string.IsNullOrWhiteSpace(text)
               && int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port)
               && port is > 0 and <= 65535;
    }

    private static async Task<bool> GetOkAsync(int port, string pathAndQuery, CancellationToken ct)
    {
        try
        {
            using var response = await Client.GetAsync($"http://127.0.0.1:{port}{pathAndQuery}", ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 接口不通 / 超时 / 连接被拒绝：与 GetStateAsync 一样静默返回 false，由调用方给出中文状态提示。
            return false;
        }
    }
}
