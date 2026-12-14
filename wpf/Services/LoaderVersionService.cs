using System.Text.Json;
using System.Net.Http;

namespace LivelyCraft.Services;

/// <summary>
/// 加载器版本列表：Fabric / Quilt / Forge / NeoForge 的官方元数据都能给出「指定游戏版本可用的加载器版本」，
/// 用于下载页选择旧版本加载器。网络失败时返回空列表，安装流程仍会自动选择最新稳定版。
/// </summary>
public static class LoaderVersionService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(25) };

    public static async Task<List<string>> GetVersionsAsync(string loader, string gameVersion, CancellationToken ct = default)
    {
        var kind = (loader ?? "").Trim().ToLowerInvariant();
        var version = (gameVersion ?? "").Trim();
        if (version.Length == 0) return new List<string>();
        try
        {
            return kind switch
            {
                "fabric" => await GetFabricLikeAsync("https://meta.fabricmc.net/v2", version, ct).ConfigureAwait(false),
                "quilt" => await GetFabricLikeAsync("https://meta.quiltmc.org/v3", version, ct).ConfigureAwait(false),
                "forge" => await GetForgeAsync(version, ct).ConfigureAwait(false),
                "neoforge" => await GetNeoForgeAsync(version, ct).ConfigureAwait(false),
                _ => new List<string>(),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            AppServices.Log($"获取 {kind} 版本列表超时（网络）");
            return new List<string>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppServices.Log($"获取 {kind} 版本列表失败：{ex.Message}");
            return new List<string>();
        }
    }

    private static async Task<List<string>> GetFabricLikeAsync(string apiBase, string gameVersion, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await Client.GetByteArrayAsync(
            $"{apiBase}/versions/loader/{Uri.EscapeDataString(gameVersion)}", ct).ConfigureAwait(false));
        var result = new List<string>();
        if (document.RootElement.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("loader", out var loader)
                || !loader.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.String)
            {
                continue;
            }
            var text = version.GetString();
            if (!string.IsNullOrWhiteSpace(text) && !result.Contains(text)) result.Add(text);
        }
        return result;
    }

    private static async Task<List<string>> GetForgeAsync(string gameVersion, CancellationToken ct)
    {
        var result = new List<string>();
        // 官方 promotions 只给 recommend / latest；完整马文元数据用于列旧版本。
        try
        {
            using var promotions = JsonDocument.Parse(await Client.GetByteArrayAsync(
                "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json", ct).ConfigureAwait(false));
            if (promotions.RootElement.TryGetProperty("promos", out var promos) && promos.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { gameVersion + "-recommended", gameVersion + "-latest" })
                {
                    if (promos.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                    {
                        var text = value.GetString();
                        if (!string.IsNullOrWhiteSpace(text) && !result.Contains(text)) result.Add(text!);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            /* HttpClient 超时也表现为取消：按网络失败处理，继续尝试其它源。 */
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { /* promotions 不可用时继续尝试完整列表 */ }

        try
        {
            using var metadata = JsonDocument.Parse(await Client.GetByteArrayAsync(
                "https://files.minecraftforge.net/net/minecraftforge/forge/maven-metadata.json", ct).ConfigureAwait(false));
            var versions = new List<string>();
            if (metadata.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (metadata.RootElement.TryGetProperty("versions", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    versions.AddRange(list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(v => v.StartsWith(gameVersion + "-", StringComparison.OrdinalIgnoreCase)));
                }
                else
                {
                    foreach (var property in metadata.RootElement.EnumerateObject())
                    {
                        if (property.Name == gameVersion && property.Value.ValueKind == JsonValueKind.Array)
                        {
                            versions.AddRange(property.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!));
                        }
                    }
                }
            }
            foreach (var version in versions)
            {
                var text = version.StartsWith(gameVersion + "-", StringComparison.OrdinalIgnoreCase)
                    ? version[(gameVersion.Length + 1)..]
                    : version;
                if (text.Length > 0 && !result.Contains(text)) result.Add(text);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            /* HttpClient 超时也表现为取消：按网络失败处理，继续尝试其它源。 */
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { /* 拿不到完整列表时只保留 recommended / latest */ }

        return result.Take(200).ToList();
    }

    private static async Task<List<string>> GetNeoForgeAsync(string gameVersion, CancellationToken ct)
    {
        var result = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(await Client.GetByteArrayAsync(
                "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge", ct).ConfigureAwait(false));
            if (document.RootElement.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
            {
                var prefix = NeoForgePrefix(gameVersion);
                foreach (var item in versions.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    var text = item.GetString()!;
                    if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!result.Contains(text)) result.Add(text);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            /* HttpClient 超时也表现为取消：按网络失败处理，继续尝试其它源。 */
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            /* 官方 maven 不可达时用 BMCLAPI 列表兜底（国内网络常见）。 */
        }

        if (result.Count == 0)
        {
            try
            {
                using var fallback = JsonDocument.Parse(await Client.GetByteArrayAsync(
                    $"https://bmclapi2.bangbang93.com/neoforge/list/{Uri.EscapeDataString(gameVersion)}", ct).ConfigureAwait(false));
                if (fallback.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in fallback.RootElement.EnumerateArray())
                    {
                        var text = item.ValueKind == JsonValueKind.String
                            ? item.GetString()
                            : item.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.String
                                ? versionElement.GetString()
                                : null;
                        if (!string.IsNullOrWhiteSpace(text) && !result.Contains(text)) result.Add(text!);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            /* HttpClient 超时也表现为取消：按网络失败处理，继续尝试其它源。 */
        }
        catch (OperationCanceledException)
        {
            throw;
        }
            catch { /* 两个源都不可用时返回空，安装时仍会自动选最新版 */ }
        }

        return SortDescending(result).Take(200).ToList();
    }

    /// <summary>自然排序（21.1.20 排在 21.1.9 前面），用于展示最新版本在顶部。</summary>
    private static List<string> SortDescending(IEnumerable<string> versions)
    {
        return versions
            .Select(v => (Text: v, Parts: v.Split('.', '-').Select(p => int.TryParse(p, out var n) ? n : -1).ToArray()))
            .OrderByDescending(x => x.Parts, Comparer<int[]>.Create(CompareParts))
            .Select(x => x.Text)
            .ToList();
    }

    private static int CompareParts(int[] left, int[] right)
    {
        var count = Math.Max(left.Length, right.Length);
        for (var i = 0; i < count; i++)
        {
            var a = i < left.Length ? left[i] : 0;
            var b = i < right.Length ? right[i] : 0;
            if (a != b) return a.CompareTo(b);
        }
        return 0;
    }

    /// <summary>NeoForge 版本号与 Minecraft 版本的对应前缀（1.21.1 → 21.1；1.20.1 → 47）。</summary>
    private static string NeoForgePrefix(string gameVersion)
    {
        if (gameVersion.StartsWith("1.20.1", StringComparison.OrdinalIgnoreCase)) return "47.";
        var text = gameVersion.StartsWith("1.", StringComparison.OrdinalIgnoreCase) ? gameVersion[2..] : gameVersion;
        return text + ".";
    }
}
