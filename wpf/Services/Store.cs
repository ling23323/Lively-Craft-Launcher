using System.IO;
using System.Text.Json;
using LivelyCraft.Models;

namespace LivelyCraft.Services;

public sealed class Store
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>串行化保存，避免后台线程与 UI 线程同时写 launcher.json 时互相覆盖。</summary>
    private static readonly SemaphoreSlim SaveGate = new(1, 1);

    public StoreData Data { get; private set; }

    public Settings Settings => Data.Settings;
    public List<Instance> Instances => Data.Instances;
    public List<Account> Accounts => Data.Accounts;
    public List<ServerEntry> Servers => Data.Servers;
    public PlayStats Stats => Data.Stats;

    /// <summary>被隐藏的单人存档目录（完整路径）。</summary>
    public List<string> HiddenSaves => Data.HiddenSaves;

    /// <summary>切换某个存档目录的隐藏状态并保存；返回切换后是否隐藏。</summary>
    public bool ToggleHiddenSave(string path)
    {
        var full = SafeFullPath(path);
        var existing = HiddenSaves.FirstOrDefault(p => string.Equals(SafeFullPath(p), full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            HiddenSaves.Remove(existing);
            Save();
            return false;
        }
        HiddenSaves.Add(full);
        Save();
        return true;
    }

    public bool IsSaveHidden(string path)
    {
        var full = SafeFullPath(path);
        return HiddenSaves.Any(p => string.Equals(SafeFullPath(p), full, StringComparison.OrdinalIgnoreCase));
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch
        {
            return (path ?? "").Trim();
        }
    }

    /// <summary>
    /// 读取配置时如果文件损坏，这里会给出可读提示（原文件已改名备份）。
    /// 主窗口启动后据此提醒用户，避免“配置悄悄变成默认值”被误认为数据丢失。
    /// </summary>
    public string? LoadWarning { get; private set; }

    public Instance? ActiveInstance =>
        Data.Instances.FirstOrDefault(i => i.Id == Data.ActiveInstanceId) ?? Data.Instances.FirstOrDefault();

    /// <summary>当前账户；没有任何账户时返回 null（零账户是合法状态，由界面引导用户自己添加）。</summary>
    public Account? ActiveAccount =>
        Data.Accounts.FirstOrDefault(a => a.Id == Data.ActiveAccountId) ?? Data.Accounts.FirstOrDefault();

    private Store(StoreData data) => Data = data;

    public static Store Load()
    {
        Paths.EnsureCreated();
        var data = new StoreData();
        var dirty = false;
        string? loadWarning = null;

        if (File.Exists(Paths.DataFile))
        {
            try
            {
                var json = File.ReadAllText(Paths.DataFile);
                data = JsonSerializer.Deserialize<StoreData>(json, Options) ?? new StoreData();
            }
            catch (Exception ex)
            {
                // 关键：任何读取 / 解析失败都先把原文件备份，绝不静默覆盖用户配置。
                var backup = TryQuarantine(Paths.DataFile);
                loadWarning = backup.Length > 0
                    ? $"启动器配置读取失败，原文件已备份为：{backup}\n本次使用默认配置：{ex.Message}"
                    : $"启动器配置读取失败，且无法备份原文件：{ex.Message}";
                AppServices.Log(loadWarning.Replace('\n', ' '));
                data = new StoreData();
                dirty = true;
            }
        }
        else
        {
            dirty = true;
        }

        var store = new Store(data) { LoadWarning = loadWarning };

        // 账户是可选配置：没有账户时保持空列表（不再自动创建以 Windows 用户名命名的离线账户），
        // 等用户自己通过「添加账户」添加第一个账户。已有账户时只修正失效的 ActiveAccountId，
        // 不清空任何合法账户。
        // 旧版本会自动创建一个「Windows 用户名」离线账户；升级时把这种自动账户清理掉（用户明确要求移除）。
        if (store.Accounts.Count == 1
            && store.Accounts[0] is { Type: "offline" } legacyAuto
            && !string.IsNullOrWhiteSpace(legacyAuto.Name)
            && string.Equals(legacyAuto.Name, Environment.UserName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(legacyAuto.Uuid, OfflineUuid(legacyAuto.Name), StringComparison.OrdinalIgnoreCase))
        {
            store.Accounts.Clear();
            store.Data.ActiveAccountId = null;
            dirty = true;
        }

        if (store.Accounts.Count == 0)
        {
            if (store.Data.ActiveAccountId is not null)
            {
                store.Data.ActiveAccountId = null;
                dirty = true;
            }
        }
        else if (store.Data.ActiveAccountId is null
                 || store.Accounts.All(a => !string.Equals(a.Id, store.Data.ActiveAccountId, StringComparison.Ordinal)))
        {
            store.Data.ActiveAccountId = store.Accounts[0].Id;
            dirty = true;
        }
        if (store.Data.ActiveInstanceId is null && store.Instances.FirstOrDefault() is { } first)
        {
            store.Data.ActiveInstanceId = first.Id;
            dirty = true;
        }

        // 只有确实发生了迁移 / 补默认值时才写盘，避免“读失败 → 立刻覆盖原文件”的数据丢失。
        if (dirty) store.Save();
        return store;
    }

    /// <summary>保存配置；失败时写日志并返回 false（兼容既有的 void 调用点）。</summary>
    public bool Save()
    {
        try
        {
            SaveCore();
            return true;
        }
        catch (Exception ex)
        {
            AppServices.Log("保存配置失败：" + ex);
            return false;
        }
    }

    /// <summary>保存配置并返回错误信息（空串表示成功），供需要回滚的调用方判断。</summary>
    public string SaveWithError()
    {
        try
        {
            SaveCore();
            return "";
        }
        catch (Exception ex)
        {
            AppServices.Log("保存配置失败：" + ex);
            return ex.Message;
        }
    }

    /// <summary>
    /// 串行 + 原子写入：先写唯一临时文件，再整体替换；临时文件在 finally 清理。
    /// 这样并发保存不会互相踩临时文件，写到一半失败也不会留下半截 launcher.json。
    /// </summary>
    private void SaveCore()
    {
        SaveGate.Wait();
        try
        {
            Paths.EnsureCreated();
            var json = SerializeWithRetry();
            var tmp = $"{Paths.DataFile}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmp, json);
                File.Move(tmp, Paths.DataFile, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch
                {
                    /* 临时文件清理失败不影响保存结果 */
                }
            }
        }
        finally
        {
            SaveGate.Release();
        }
    }

    private readonly object _dataLock = new();

    /// <summary>
    /// 后台线程可能同时在改版本统计 / 账户令牌，序列化时 List 被修改会抛
    /// “Collection was modified”。加锁并短暂重试，避免偶发保存失败或写出半一致快照。
    /// </summary>
    private string SerializeWithRetry()
    {
        lock (_dataLock)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return JsonSerializer.Serialize(Data, Options);
                }
                catch (InvalidOperationException) when (attempt < 5)
                {
                    Thread.Sleep(20);
                }
            }
        }
    }
    /// <summary>把损坏的配置文件改名备份，返回备份路径（失败时返回空串）。</summary>
    private static string TryQuarantine(string path)
    {
        try
        {
            var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Move(path, backup, overwrite: true);
            return backup;
        }
        catch
        {
            try
            {
                var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-copy.bak";
                File.Copy(path, backup, overwrite: true);
                return backup;
            }
            catch
            {
                return "";
            }
        }
    }

    public static string OfflineUuid(string name)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        var hash = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0f) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }
}
