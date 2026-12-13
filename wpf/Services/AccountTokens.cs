using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

/// <summary>
/// 账户令牌存储（auth.json，仅本机使用）。
/// 文件用 Windows DPAPI（当前用户）加密保存，避免明文长期令牌被其它程序直接读走；
/// 读取时兼容旧版明文文件，并会自动重新加密。
/// </summary>
public static class AccountTokens
{
    private sealed class TokenRecord
    {
        public string AccessToken { get; set; } = "";
        public string? RefreshToken { get; set; }
        public long ExpiresAt { get; set; }
        public string Type { get; set; } = "";
    }

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static Dictionary<string, TokenRecord>? _cache;

    private static Dictionary<string, TokenRecord> Load()
    {
        lock (Gate)
        {
            if (_cache is not null) return _cache;
            try
            {
                Paths.EnsureCreated();
                if (File.Exists(Paths.AuthFile))
                {
                    var raw = File.ReadAllBytes(Paths.AuthFile);
                    var text = TryUnprotect(raw) ?? Encoding.UTF8.GetString(raw);
                    _cache = JsonSerializer.Deserialize<Dictionary<string, TokenRecord>>(text,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                }
                else
                {
                    _cache = new();
                }
            }
            catch (Exception ex)
            {
                AppServices.Log("读取账户令牌失败：" + ex.Message);
                // 读取失败时必须先备份原文件：否则后续任何 Set / Remove 触发的 Save 都会用空缓存
                // 覆盖 auth.json，把其它账户仍然有效的令牌一起清掉。
                TryBackupCorruptFile();
                _cache = new();
            }
            return _cache;
        }
    }

    /// <summary>读取失败时把原 auth.json 复制成带时间戳的备份，返回备份路径；失败返回 null（只记日志）。</summary>
    private static string? TryBackupCorruptFile()
    {
        try
        {
            if (!File.Exists(Paths.AuthFile)) return null;
            var backup = $"{Paths.AuthFile}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(Paths.AuthFile, backup, overwrite: true);
            AppServices.Log("账户令牌文件读取失败，已备份到：" + backup);
            return backup;
        }
        catch (Exception ex)
        {
            AppServices.Log("备份账户令牌文件失败：" + ex.Message);
            return null;
        }
    }

    private static void Save()
    {
        lock (Gate)
        {
            try
            {
                Paths.EnsureCreated();
                var json = JsonSerializer.Serialize(Load(), JsonOptions);
                var plain = Encoding.UTF8.GetBytes(json);
                var payload = Protect(plain) ?? plain; // DPAPI 不可用时退回明文（仍可正常登录，仅降低本机安全性）
                var tmp = $"{Paths.AuthFile}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllBytes(tmp, payload);
                    File.Move(tmp, Paths.AuthFile, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                }
            }
            catch (Exception ex)
            {
                AppServices.Log("保存账户令牌失败：" + ex.Message);
            }
        }
    }

    public static string? Get(string accountId)
    {
        lock (Gate) return Load().TryGetValue(accountId, out var rec) ? rec.AccessToken : null;
    }

    public static string? GetRefresh(string accountId)
    {
        lock (Gate) return Load().TryGetValue(accountId, out var rec) ? rec.RefreshToken : null;
    }

    /// <summary>令牌是否已过期（提前 60 秒视为过期，避免启动瞬间失效）。离线 / 第三方账户不依赖微软令牌。</summary>
    public static bool IsExpired(Account account)
    {
        if (account is null) return true;
        if (!string.Equals(account.Type, "microsoft", StringComparison.OrdinalIgnoreCase)) return false;
        lock (Gate)
        {
            if (!Load().TryGetValue(account.Id, out var rec)) return true;
            if (rec.ExpiresAt <= 0) return false;
            var expiresAt = rec.ExpiresAt;
            if (account.ExpiresAt is > 0) expiresAt = account.ExpiresAt.Value;
            return DateTimeOffset.Now.ToUnixTimeMilliseconds() >= expiresAt - 60_000;
        }
    }

    public static void Set(string accountId, string accessToken, string? refreshToken, long expiresAt, string type)
    {
        lock (Gate)
        {
            Load()[accountId] = new TokenRecord
            {
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                ExpiresAt = expiresAt,
                Type = type,
            };
            Save();
        }
    }

    public static void Remove(string accountId)
    {
        lock (Gate)
        {
            Load().Remove(accountId);
            Save();
        }
    }

    /* ---------------- DPAPI（crypt32） ---------------- */

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    private const int CryptProtectUiForbidden = 0x1;

    private static byte[]? Protect(byte[] data)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        try
        {
            input.Size = data.Length;
            input.Data = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, input.Data, data.Length);
            // 不做 UI 提示：启动器可能在无人值守的启动流程里写令牌
            if (!CryptProtectData(ref input, "LivelyCraft auth", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
            {
                return null;
            }
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (input.Data != IntPtr.Zero) Marshal.FreeHGlobal(input.Data);
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }

    private static string? TryUnprotect(byte[] data)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        try
        {
            input.Size = data.Length;
            input.Data = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, input.Data, data.Length);
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output))
            {
                return null;
            }
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return Encoding.UTF8.GetString(result);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (input.Data != IntPtr.Zero) Marshal.FreeHGlobal(input.Data);
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }
}
