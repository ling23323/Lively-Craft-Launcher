using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using LivelyCraft.Services;

namespace LivelyCraft.Services;

/// <summary>远程皮肤 / 披风缓存：把 URL 下载到本地 skins 目录，供头像与皮肤页使用。</summary>
public static class SkinCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static string DirectoryPath => Path.Combine(Paths.Root, "skins");

    /// <summary>把远程 URL 映射为本地缓存路径；非 URL 原样返回。</summary>
    public static string? LocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return path;
        var file = CachedFile(path);
        return File.Exists(file) ? file : null;
    }

    private static string CachedFile(string url)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant()[..16];
        return Path.Combine(DirectoryPath, "remote-" + hash + ".png");
    }

    /// <summary>下载并缓存远程皮肤 / 披风，返回本地路径；失败返回 null。</summary>
    public static async Task<string?> EnsureAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return File.Exists(url) ? url : null;
        try
        {
            var file = CachedFile(url);
            if (File.Exists(file) && new FileInfo(file).Length > 0) return file;
            System.IO.Directory.CreateDirectory(DirectoryPath);
            var bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50) return null;
            var tmp = file + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            File.Move(tmp, file, overwrite: true);
            return file;
        }
        catch (Exception ex)
        {
            AppServices.Log("下载远程皮肤失败：" + ex.Message);
            return null;
        }
    }
}
