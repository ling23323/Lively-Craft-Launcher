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

    /// <summary>
    /// 强制重新下载远程纹理到缓存：即使缓存文件已存在也重新下载（用于「重新获取第三方皮肤与披风」）。
    /// 下载或 PNG 校验失败时返回 null，已有缓存文件保持原样（先写临时文件，成功后才整体替换）。
    /// </summary>
    public static async Task<string?> EnsureFreshAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return File.Exists(url) ? url : null;
        try
        {
            var file = CachedFile(url);
            System.IO.Directory.CreateDirectory(DirectoryPath);
            var bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50) return null;
            var tmp = file + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            // 先写临时文件再整体替换：下载 / 校验失败不会破坏已有缓存文件。
            File.Move(tmp, file, overwrite: true);
            return file;
        }
        catch (Exception ex)
        {
            AppServices.Log("重新下载远程皮肤失败：" + ex.Message);
            return null;
        }
    }
}
