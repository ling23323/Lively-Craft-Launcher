using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.ViewModels;

/// <summary>账户列表中的一行。</summary>
public sealed class AccountRow
{
    public Account Account { get; init; } = new();
    /// <summary>账户所属配置：离线账户回退微软账户头像时需要遍历 Store.Accounts（为空时只解析自己）。</summary>
    public Store Store { get; init; } = null!;
    public bool IsActive { get; init; }

    public string Name => Account.Name;
    public string Initial => string.IsNullOrWhiteSpace(Account.Name) ? "?" : Account.Name[..1].ToUpperInvariant();
    public string Uuid => Account.Uuid;
    /// <summary>
    /// 账户头像：账户自己的皮肤 → 离线账户借用微软账户头像（AccountSkins.ResolveHeadSource）→
    /// 按账户名回退默认头颅（含 alex → Alex，否则 Steve）。
    /// </summary>
    public ImageSource? Avatar => PageImages.LoadHead(AccountSkins.ResolveHeadSource(Store, Account)) ?? PageImages.DefaultHeadFor(Account);

    public string TypeLabel => Account.Type switch
    {
        "microsoft" => "微软账户",
        "thirdparty" => "第三方登录",
        _ => "离线账户",
    };

    /// <summary>只有离线账户可以在本地重命名（正版 / 第三方账户名由认证服务器管理）。</summary>
    public bool CanRename => string.Equals(Account.Type, "offline", StringComparison.OrdinalIgnoreCase);

    public string LastUsedText => PageUi.FormatPlayed(Account.LastUsed, "尚未使用");
}

/// <summary>皮肤库中的一张皮肤。</summary>
public sealed class SkinRow
{
    public string FilePath { get; init; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public string DisplayName => Path.GetFileNameWithoutExtension(FilePath);
    public ImageSource? Image => PageImages.Load(FilePath);
}

/// <summary>账户页：账户列表与本地皮肤库合并展示。</summary>
public sealed class AccountsViewModel : PageVmBase
{
    private readonly Store _store;

    private AccountRow? _selectedAccount;
    private SkinRow? _selectedSkin;
    private string _addError = "";
    private string _statusText = "";
    /// <summary>页内分段：accounts（账户概览 + 列表）或 skins（皮肤库）。</summary>
    private string _section = "accounts";

    /// <param name="sub">
    /// 旧版子页参数（"accounts" / "skins"）。合并为一页后不再影响内容，
    /// 保留签名只为兼容旧入口（例如截图用的 LCL_START_SUB=skins）。
    /// </param>
    public AccountsViewModel(Store store, string sub)
    {
        _store = store;
        SkinsDirectory = Path.Combine(Paths.Root, "skins");
        try
        {
            Directory.CreateDirectory(SkinsDirectory);
        }
        catch (Exception ex)
        {
            AppServices.Log("创建皮肤目录失败：" + ex.Message);
        }
        // 微软 / 第三方账户的皮肤与披风是远程地址：缓存完成后回 UI 线程刷新列表（Updated 可能在后台线程）。
        AccountSkins.Updated += OnAccountSkinsUpdated;
        ReloadAccounts();
        // 账户页不展示皮肤库：仅皮肤页（sub=skins）才扫描皮肤目录。
        if (string.Equals(sub, "skins", StringComparison.OrdinalIgnoreCase)) ReloadSkins();
    }

    public string SkinsDirectory { get; }

    public ObservableCollection<AccountRow> Accounts { get; } = new();
    public ObservableCollection<SkinRow> Skins { get; } = new();

    public string Title => "账户";

    public string Subtitle => "管理离线 / 微软 / 第三方账户。";

    public AccountRow? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (!Set(ref _selectedAccount, value)) return;
            Notify(nameof(HasSelectedAccount));
        }
    }

    public bool HasSelectedAccount => SelectedAccount is not null;

    /* ---------- 顶部摘要卡 / 页内分段（只读展示状态，不改动账户逻辑） ---------- */

    /// <summary>当前账户对应的列表行；摘要卡绑定它显示头像 / 名称 / 类型。</summary>
    public AccountRow? ActiveAccount => Accounts.FirstOrDefault(row => row.IsActive);

    /// <summary>微软账户登录是否需要重新登录（令牌过期或上次登录未完成）。</summary>
    public bool ActiveAccountNeedsLogin
    {
        get
        {
            var account = _store.ActiveAccount;
            return account is not null
                   && string.Equals(account.Type, "microsoft", StringComparison.OrdinalIgnoreCase)
                   && (account.NeedsLogin || AccountTokens.IsExpired(account));
        }
    }

    /// <summary>微软账户登录仍然有效：摘要卡状态徽标显示绿色。</summary>
    public bool ActiveAccountLoginValid
    {
        get
        {
            var account = _store.ActiveAccount;
            return account is not null
                   && string.Equals(account.Type, "microsoft", StringComparison.OrdinalIgnoreCase)
                   && !account.NeedsLogin
                   && !AccountTokens.IsExpired(account);
        }
    }

    /// <summary>摘要卡的登录状态文案：登录有效 / 登录已过期 / 已保存登录 / 无需登录。</summary>
    public string ActiveAccountStatusText
    {
        get
        {
            var account = _store.ActiveAccount;
            if (account is null) return "未登录";
            if (ActiveAccountNeedsLogin) return "登录已过期";
            return (account.Type ?? "").Trim().ToLowerInvariant() switch
            {
                "microsoft" => "登录有效",
                "thirdparty" => "已保存登录",
                _ => "无需登录",
            };
        }
    }

    /// <summary>「切换账户」是否可用：至少两个账户才有切换的意义。</summary>
    public bool HasMultipleAccounts => Accounts.Count > 1;

    /* ---------- 当前账户的皮肤 / 披风信息（只读展示，不发起任何联网请求） ---------- */

    /// <summary>
    /// 当前账户皮肤来源：本地导入 / 本地皮肤（皮肤库或已缓存的远程皮肤）/ 远程待下载 / 未设置。
    /// 只读账户上已有的字段求值，不会为了刷新显示去下载皮肤。
    /// </summary>
    public string ActiveAccountSkinText
    {
        get
        {
            var path = ActiveSkinLocalPath;
            if (path is not null)
            {
                // 账户皮肤目录（skins/accounts/<Id>）里的是「导入」的本地皮肤，其余（皮肤库 / 远程缓存）笼统算本地皮肤。
                var importedRoot = Path.Combine(SkinsDirectory, "accounts");
                return path.StartsWith(importedRoot, StringComparison.OrdinalIgnoreCase)
                    ? "皮肤：本地导入"
                    : "皮肤：本地皮肤";
            }
            var account = _store.ActiveAccount;
            return AccountSkins.IsRemotePath(account?.SkinPath) || AccountSkins.IsRemotePath(account?.AvatarPath)
                ? "皮肤：远程待下载"
                : "皮肤：未设置";
        }
    }

    /// <summary>当前账户可用的本地皮肤文件（本地导入 / 皮肤库 / 已缓存的远程皮肤）；没有时返回 null。</summary>
    private string? ActiveSkinLocalPath
    {
        get
        {
            var account = _store.ActiveAccount;
            if (account is null) return null;
            if (AccountSkins.IsLocalFile(account.SkinPath)) return account.SkinPath;
            return AccountSkins.IsLocalFile(account.AvatarPath) ? account.AvatarPath : null;
        }
    }

    /// <summary>
    /// 当前账户披风状态：登录令牌 / 第三方认证服务器已经给了披风地址时显示「披风：有」，否则「披风：未获取」。
    /// 微软登录本身不返回披风数据，所以微软账户通常显示「未获取」。
    /// </summary>
    public string ActiveAccountCapeText
        => string.IsNullOrWhiteSpace(_store.ActiveAccount?.CapePath) ? "披风：未获取" : "披风：有";

    /// <summary>
    /// 当前账户披风地址：还是远程 URL 时原样显示，已缓存 / 本地指定的显示本地文件路径；没有披风数据时为空串。
    /// </summary>
    public string ActiveAccountCapeAddress
    {
        get
        {
            var cape = _store.ActiveAccount?.CapePath;
            if (string.IsNullOrWhiteSpace(cape)) return "";
            if (AccountSkins.IsRemotePath(cape)) return "披风地址：" + cape;
            return AccountSkins.IsLocalFile(cape) ? "披风文件：" + cape : "披风文件：" + cape + "（文件不存在）";
        }
    }

    /// <summary>有披风地址时才显示地址行（没有数据只显示「披风：未获取」）。</summary>
    public bool HasActiveAccountCapeAddress => ActiveAccountCapeAddress.Length > 0;

    /// <summary>披风状态的说明气泡：解释「未获取」不代表启动器没联网，并说明可以手动指定披风。</summary>
    public string ActiveAccountCapeToolTip => HasActiveAccountCapeAddress
        ? "披风信息来自账户登录令牌 / 第三方认证服务器的 textures；启动器不会为了查询披风额外联网。"
        : "当前账户的登录数据里没有披风地址（微软登录不返回披风数据），可在「皮肤与披风」里手动指定披风 PNG。";

    /// <summary>账户列表小节标题右侧的数量。</summary>
    public string AccountsCountText => $"共 {Accounts.Count} 个账户";

    /// <summary>页内分段「账户」上的数量。</summary>
    public string AccountsTabText => $"账户 · {Accounts.Count}";

    /// <summary>页内分段「皮肤」上的数量。</summary>
    public string SkinsTabText => $"皮肤 · {Skins.Count}";

    /// <summary>页头右侧的整体数量提示。</summary>
    public string SummaryCountText => $"共 {Accounts.Count} 个账户";

    /// <summary>当前是否显示「账户」分段（与分段单选框双向绑定）。</summary>
    public bool IsAccountsSection
    {
        get => _section != "skins";
        set
        {
            // 分段单选框成组互斥：只处理「被选中」设为 true 的一次，取消选中时的 false 直接忽略。
            if (!value || _section == "accounts") return;
            _section = "accounts";
            Notify(nameof(IsAccountsSection), nameof(IsSkinsSection));
        }
    }

    /// <summary>当前是否显示「皮肤」分段（与分段单选框双向绑定）。</summary>
    public bool IsSkinsSection
    {
        get => _section == "skins";
        set
        {
            if (!value || _section == "skins") return;
            _section = "skins";
            Notify(nameof(IsAccountsSection), nameof(IsSkinsSection));
        }
    }

    public SkinRow? SelectedSkin
    {
        get => _selectedSkin;
        set
        {
            if (!Set(ref _selectedSkin, value)) return;
            Notify(nameof(HasSelectedSkin), nameof(ApplyHint), nameof(SelectedSkinName), nameof(CanApplySkin));
        }
    }

    public bool HasSelectedSkin => SelectedSkin is not null;

    /// <summary>预览面板下方的皮肤名；未选中时给占位文案。</summary>
    public string SelectedSkinName => SelectedSkin?.DisplayName ?? "未选择皮肤";

    /// <summary>皮肤预览下方的提示；没有账户时明确提示先添加账户（皮肤只能应用给已有账户）。</summary>
    public string ApplyHint
    {
        get
        {
            var account = _store.ActiveAccount;
            if (account is null)
            {
                return SelectedSkin is null
                    ? "还没有账户：先添加账户，才能把皮肤设为启动器头像"
                    : $"还没有账户：先添加账户，才能把「{SelectedSkin.DisplayName}」设为启动器头像";
            }
            return SelectedSkin is null
                ? "选择一张皮肤后设为当前账户的启动器头像"
                : $"将「{SelectedSkin.DisplayName}」应用到 {account.Name}";
        }
    }

    public string ActiveAccountName => _store.ActiveAccount?.Name ?? "未添加账户";

    /// <summary>是否已有账户；零账户是合法状态，账户页显示添加引导。</summary>
    public bool HasAccounts => Accounts.Count > 0;

    /// <summary>账户列表为空时显示「还没有账户」空态卡片。</summary>
    public bool ShowAccountEmpty => !HasAccounts;

    /// <summary>当前是否有可用于应用皮肤的账户。</summary>
    public bool HasActiveAccount => _store.ActiveAccount is not null;

    /// <summary>「设为启动器头像」是否可用：选中了皮肤且已有账户。</summary>
    public bool CanApplySkin => HasSelectedSkin && HasActiveAccount;

    public string AddError
    {
        get => _addError;
        private set { if (Set(ref _addError, value)) Notify(nameof(HasAddError)); }
    }

    public bool HasAddError => !string.IsNullOrWhiteSpace(AddError);

    public string StatusText
    {
        get => _statusText;
        private set { if (Set(ref _statusText, value)) Notify(nameof(HasStatus)); }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public bool ShowSkinEmpty => Skins.Count == 0;

    public string SkinCountText => Skins.Count == 0 ? "暂无皮肤" : $"{Skins.Count} 张皮肤";

    // ---------- 账户 ----------

    /// <summary>远程皮肤缓存完成：Updated 可能来自后台线程，回 UI 线程重建账户行以刷新头像。</summary>
    private void OnAccountSkinsUpdated()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        _ = dispatcher.BeginInvoke(new Action(ReloadAccounts));
    }

    /// <summary>
    /// 重建账户行并后台预热远程皮肤：微软账户的 SkinUrl、第三方账户登录时没取到的皮肤地址，
    /// 都由 <see cref="AccountSkins.WarmAllAsync"/> 在后台解析 / 下载，完成后经 Updated 事件回 UI 线程
    /// 再次调用本方法刷新头像（第三方账户与微软账户走同一条链路）。
    /// </summary>
    public void ReloadAccounts()
    {
        var activeId = _store.ActiveAccount?.Id;
        var rows = _store.Accounts
            .Select(a => new AccountRow { Account = a, IsActive = a.Id == activeId, Store = _store })
            .OrderByDescending(r => r.IsActive)
            .ThenBy(r => r.Name)
            .ToList();

        Accounts.Clear();
        foreach (var row in rows) Accounts.Add(row);
        SelectedAccount = rows.FirstOrDefault(r => r.IsActive) ?? rows.FirstOrDefault();
        Notify(nameof(ActiveAccountName), nameof(ApplyHint), nameof(HasAccounts), nameof(ShowAccountEmpty),
            nameof(HasActiveAccount), nameof(CanApplySkin),
            nameof(ActiveAccount), nameof(ActiveAccountNeedsLogin), nameof(ActiveAccountLoginValid),
            nameof(ActiveAccountStatusText), nameof(HasMultipleAccounts), nameof(AccountsCountText),
            nameof(AccountsTabText), nameof(SummaryCountText),
            nameof(ActiveAccountSkinText), nameof(ActiveAccountCapeText),
            nameof(ActiveAccountCapeAddress), nameof(HasActiveAccountCapeAddress), nameof(ActiveAccountCapeToolTip));
        // 账户行展示后顺带后台预热远程皮肤（内部串行化，重复调用不会重复下载）。
        _ = AccountSkins.WarmAllAsync(_store);
    }

    public void SetActive(AccountRow row)
    {
        _store.Data.ActiveAccountId = row.Account.Id;
        row.Account.LastUsed = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        _store.Save();
        StatusText = $"已把「{row.Account.Name}」设为当前账户。";
        ReloadAccounts();
    }

    /// <summary>
    /// 删除账户记录；删掉当前账户时自动切换到剩余的第一个账户。
    /// 允许删到零账户（删除后账户页显示添加引导，启动游戏时会弹出「添加账户」选择器）。
    /// </summary>
    public void DeleteAccount(AccountRow row)
    {
        if (row?.Account is null) return;

        var account = row.Account;
        _store.Accounts.Remove(account);
        try { AccountTokens.Remove(account.Id); } catch { /* 令牌清理失败不影响账户删除 */ }
        if (_store.Accounts.All(a => !string.Equals(a.Id, _store.Data.ActiveAccountId, StringComparison.Ordinal)))
        {
            _store.Data.ActiveAccountId = _store.Accounts.FirstOrDefault()?.Id;
        }
        _store.Save();
        StatusText = _store.Accounts.Count == 0
            ? $"已删除账户「{account.Name}」；当前没有账户，启动游戏时会提示添加。"
            : $"已删除账户「{account.Name}」。";
        ReloadAccounts();
    }

    /// <summary>重命名账户：离线账户按新名字重新生成离线 UUID；正版 / 第三方账户不允许本地改名。</summary>
    public bool RenameAccount(AccountRow row, string newName)
    {
        var name = (newName ?? "").Trim();
        if (!string.Equals(row.Account.Type, "offline", StringComparison.OrdinalIgnoreCase))
        {
            AddError = "只能重命名离线账户；微软 / 第三方账户的用户名由认证服务器管理。";
            return false;
        }
        var error = OfflineNameError(_store.Accounts, name, row.Account.Id);
        if (error.Length > 0)
        {
            AddError = error;
            return false;
        }

        row.Account.Name = name;
        row.Account.Uuid = Store.OfflineUuid(name);
        _store.Save();
        AddError = "";
        StatusText = $"账户已重命名为「{name}」。";
        ReloadAccounts();
        return true;
    }

    /// <summary>
    /// 校验离线账户名（格式 + 是否重名）；返回空串表示可以使用。
    /// 账户选择器与重命名共用这套规则；<paramref name="exceptId"/> 用于重命名时排除自己。
    /// </summary>
    public static string OfflineNameError(IReadOnlyCollection<Account> accounts, string? name, string? exceptId = null)
    {
        var error = PageUi.OfflineNameError(name);
        if (error.Length > 0) return error;
        var text = (name ?? "").Trim();
        return accounts.Any(account =>
            !string.Equals(account.Id, exceptId, StringComparison.Ordinal)
            && string.Equals(account.Name, text, StringComparison.OrdinalIgnoreCase))
            ? "已存在同名账户。"
            : "";
    }

    /// <summary>
    /// 把「添加账户」选择器 / 外部登录得到的账户写入配置并设为当前账户。
    /// 这是唯一的账户新增入口：同一账户重新登录时替换旧记录（含旧令牌），不会在列表里留下重复行。
    /// </summary>
    public void AddAccount(Account account)
    {
        var message = AddAccountToStore(_store, account);
        if (message.Length == 0) return;
        AddError = "";
        StatusText = message;
        ReloadAccounts();
    }

    /// <summary>
    /// 不依赖页面版本的账户写入逻辑（启动时的「添加账户」提示等场景共用）。
    /// 写入成功后新账户自动成为当前账户，并立即后台预热皮肤（远程皮肤缓存 / 第三方皮肤补取）；
    /// 返回给用户看的提示，参数无效时返回空串。
    /// </summary>
    public static string AddAccountToStore(Store store, Account account)
    {
        if (store is null || account is null) return "";

        // 微软 / 第三方账户按「类型 + UUID」识别；离线账户按名字识别（同名视为同一账户重登）。
        var replaced = store.Accounts.FirstOrDefault(a =>
            !string.Equals(a.Id, account.Id, StringComparison.Ordinal)
            && (SameIdentity(a, account)
                || (Offline(account) && Offline(a)
                    && string.Equals(a.Name, account.Name, StringComparison.OrdinalIgnoreCase))));
        if (replaced is not null)
        {
            store.Accounts.Remove(replaced);
            try { AccountTokens.Remove(replaced.Id); } catch { /* 旧令牌清理失败不影响账户替换 */ }
        }

        // 正常流程 Id 由 Account 自动生成；这里防御手写 / 旧配置里的重复 Id。
        if (string.IsNullOrWhiteSpace(account.Id)
            || store.Accounts.Any(a => string.Equals(a.Id, account.Id, StringComparison.Ordinal)))
        {
            account.Id = Guid.NewGuid().ToString("N")[..8];
        }
        store.Accounts.RemoveAll(a => string.Equals(a.Id, account.Id, StringComparison.Ordinal));
        account.LastUsed = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        store.Accounts.Add(account);
        store.Data.ActiveAccountId = account.Id;
        store.Save();

        // 新账户的皮肤可能还是远程地址（微软 SkinUrl）或登录时没取到的第三方皮肤：
        // 立即后台预热一次，不依赖账户页是否正好打开；第三方账户缺失的地址会在这里补取。
        _ = AccountSkins.WarmAllAsync(store);

        return $"已添加{AccountTypeLabel(account.Type)}「{account.Name}」。";
    }

    private static bool SameIdentity(Account left, Account right) =>
        !string.IsNullOrWhiteSpace(left.Uuid)
        && !string.IsNullOrWhiteSpace(right.Uuid)
        && string.Equals(left.Type, right.Type, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Uuid, right.Uuid, StringComparison.OrdinalIgnoreCase);

    private static bool Offline(Account account) =>
        string.Equals(account.Type, "offline", StringComparison.OrdinalIgnoreCase);

    private static string AccountTypeLabel(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "microsoft" => "微软账户",
        "thirdparty" => "第三方账户",
        _ => "离线账户",
    };

    // ---------- 皮肤 ----------
    public void ReloadSkins()
    {
        var previous = _selectedSkin?.FilePath;
        var files = new List<string>();
        try
        {
            if (Directory.Exists(SkinsDirectory))
            {
                files.AddRange(Directory.EnumerateFiles(SkinsDirectory, "*.png", SearchOption.TopDirectoryOnly));
            }
        }
        catch (Exception ex)
        {
            AppServices.Log("读取皮肤目录失败：" + ex.Message);
        }

        var rows = files.OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .Select(f => new SkinRow { FilePath = f })
            .ToList();

        Skins.Clear();
        foreach (var row in rows) Skins.Add(row);
        SelectedSkin = rows.FirstOrDefault(r => r.FilePath == previous) ?? rows.FirstOrDefault();
        Notify(nameof(ShowSkinEmpty), nameof(SkinCountText), nameof(SkinsTabText), nameof(SummaryCountText));
    }

    public void OpenSkinFolder() => PageUi.OpenFolder(SkinsDirectory);

    /// <summary>
    /// 「导入本地皮肤」：校验 PNG（64×64 或 64×32）→ 复制到当前账户皮肤目录 → 重建账户行刷新头像 / 预览。
    /// 失败原因写 <see cref="AddError"/>（页脚红色提示），成功写 <see cref="StatusText"/>（页脚普通提示）。
    /// </summary>
    public void ImportLocalSkin(string pngPath)
    {
        var account = _store.ActiveAccount;
        if (account is null)
        {
            AddError = "导入皮肤失败：还没有账户，请先添加账户。";
            return;
        }
        var result = AccountSkins.ImportLocalSkin(account, _store, pngPath);
        if (!result.Ok)
        {
            AddError = "导入皮肤失败：" + result.Message;
            return;
        }
        AddError = "";
        StatusText = result.Message;
        // 重建账户行：头像（皮肤头颅）、皮肤 / 披风信息一起刷新。
        ReloadAccounts();
    }

    public void Refresh()
    {
        ReloadAccounts();
        ReloadSkins();
        _ = AccountSkins.WarmAllAsync(_store);
    }
}

/// <summary>图片加载（头像 / 皮肤缩略图 / 远程图标）。</summary>
internal static class PageImages
{
    // 头像/皮肤缩略图缓存：账户列表反复刷新时避免重复解码同一文件。
    private static readonly Dictionary<string, (DateTime Stamp, ImageSource Image)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>从皮肤 PNG 合成头部（底层 + 帽子层）并放大，作为账户头像。</summary>
    public static ImageSource? LoadHead(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var stamp = File.GetLastWriteTimeUtc(path);
            var key = "head:" + path;
            if (Cache.TryGetValue(key, out var cached) && cached.Stamp == stamp) return cached.Image;
            var full = Load(path) as BitmapSource;
            if (full is not null && full.Format != PixelFormats.Bgra32)
            {
                // 统一转 Bgra32 再按 8×8 取像素：PNG 常被解码成 Pbgra32，直接当 Bgra32 用会让半透明的
                // 帽子层颜色偏暗。
                full = new FormatConvertedBitmap(full, PixelFormats.Bgra32, null, 0);
            }
            if (full is not null && full.PixelWidth >= 64 && full.PixelHeight >= 16)
            {
                // 校验这是正常的 64×64 / 64×32 皮肤：头部和身体区域都必须有可见像素。
                // 有些旧版/测试皮肤只在画布左上角放了一小块头，裁 8,8 会得到半张错位的脸；
                // 这种情况返回 null，让调用方回退内置默认 Steve/Alex 头颅。
                if (!HasOpaquePixels(full, new Int32Rect(8, 8, 8, 8))
                    || (full.PixelHeight >= 32 && !HasOpaquePixels(full, new Int32Rect(20, 20, 8, 12))))
                {
                    return null;
                }
                var basePixels = new byte[8 * 8 * 4];
                var hatPixels = new byte[8 * 8 * 4];
                full.CopyPixels(new Int32Rect(8, 8, 8, 8), basePixels, 8 * 4, 0);
                if (full.PixelHeight >= 16 && full.PixelWidth >= 48)
                {
                    full.CopyPixels(new Int32Rect(40, 8, 8, 8), hatPixels, 8 * 4, 0);
                    for (var i = 0; i < basePixels.Length; i += 4)
                    {
                        var a = hatPixels[i + 3] / 255.0;
                        basePixels[i] = (byte)(hatPixels[i] * a + basePixels[i] * (1 - a));
                        basePixels[i + 1] = (byte)(hatPixels[i + 1] * a + basePixels[i + 1] * (1 - a));
                        basePixels[i + 2] = (byte)(hatPixels[i + 2] * a + basePixels[i + 2] * (1 - a));
                        basePixels[i + 3] = (byte)Math.Max(basePixels[i + 3], hatPixels[i + 3]);
                    }
                }
                var head = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgra32, null, basePixels, 8 * 4);
                var scaled = ScaleUpNearest(head, 8);
                if (Cache.Count > 256) Cache.Clear();
                Cache[key] = (stamp, scaled);
                return scaled;
            }
        }
        catch
        {
            // 损坏/尺寸异常的皮肤文件回退为整图。
        }
        return Load(path);
    }

    private static bool HasOpaquePixels(BitmapSource source, Int32Rect region)
    {
        try
        {
            var stride = region.Width * 4;
            var pixels = new byte[stride * region.Height];
            source.CopyPixels(region, pixels, stride, 0);
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 8) return true;
            }
        }
        catch
        {
            /* 裁剪区域异常按空皮肤处理 */
        }
        return false;
    }

    /// <summary>
    /// 像素级放大（最近邻）：马赛克皮肤放大后必须保持硬边像素，
    /// 用 TransformedBitmap 会被双线性插值糊成一片，头像看起来像糊了。
    /// </summary>
    private static BitmapSource ScaleUpNearest(BitmapSource source, int scale)
    {
        if (source.Format != PixelFormats.Bgra32)
        {
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        }
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = width * 4;
        var sourcePixels = new byte[stride * height];
        source.CopyPixels(sourcePixels, stride, 0);

        var targetWidth = width * scale;
        var targetStride = targetWidth * 4;
        var targetPixels = new byte[targetStride * height * scale];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sourceIndex = y * stride + x * 4;
                for (var dy = 0; dy < scale; dy++)
                {
                    var rowStart = (y * scale + dy) * targetStride + x * scale * 4;
                    for (var dx = 0; dx < scale; dx++)
                    {
                        var targetIndex = rowStart + dx * 4;
                        targetPixels[targetIndex] = sourcePixels[sourceIndex];
                        targetPixels[targetIndex + 1] = sourcePixels[sourceIndex + 1];
                        targetPixels[targetIndex + 2] = sourcePixels[sourceIndex + 2];
                        targetPixels[targetIndex + 3] = sourcePixels[sourceIndex + 3];
                    }
                }
            }
        }

        var bitmap = BitmapSource.Create(targetWidth, height * scale, 96, 96, PixelFormats.Bgra32, null,
            targetPixels, targetStride);
        bitmap.Freeze();
        return bitmap;
    }

    private static ImageSource? _defaultHead;
    private static ImageSource? _defaultAlexHead;

    /// <summary>
    /// 未设置皮肤时使用的默认头像（内置 Steve / Alex 风格头部）。
    /// 账户没有本地皮肤、远程皮肤也还没下载完时用它占位，比只显示名字首字更符合「头像」的预期。
    /// <paramref name="alex"/> 为 true 时读 Assets/default-alex.png（官方 Alex 皮肤），否则读 default-head.png（Steve）。
    /// </summary>
    public static ImageSource? DefaultHead(bool alex = false)
    {
        var cached = alex ? _defaultAlexHead : _defaultHead;
        if (cached is not null) return cached;
        var built = BuildDefaultHead(alex);
        if (alex) _defaultAlexHead = built;
        else _defaultHead = built;
        return built;
    }

    /// <summary>
    /// 按账户名选择默认头像：账户名包含「alex」（不区分大小写）用 Alex 皮肤，否则用 Steve。
    /// 只在账户没有可用皮肤时作为最后回退，不影响皮肤库 / 微软账户的真实头颅。
    /// </summary>
    public static ImageSource? DefaultHeadFor(Account? account)
        => DefaultHead(account is not null
            && (account.Name ?? "").Contains("alex", StringComparison.OrdinalIgnoreCase));

    /// <summary>加载内置默认皮肤纹理并裁出 8,8,8,8 头部，最近邻放大（与皮肤头颅一致，保持像素硬边）。</summary>
    private static ImageSource? BuildDefaultHead(bool alex)
    {
        try
        {
            var uri = alex
                ? "pack://application:,,,/Assets/default-alex.png"
                : "pack://application:,,,/Assets/default-head.png";
            var image = new BitmapImage(new Uri(uri));
            image.Freeze();
            var crop = new CroppedBitmap(image, new Int32Rect(8, 8, 8, 8));
            return ScaleUpNearest(crop, 8);
        }
        catch
        {
            // 资源缺失 / 尺寸异常：返回 null，界面退化为首字块（不抛异常影响列表渲染）。
            return null;
        }
    }

    public static ImageSource? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var stamp = File.GetLastWriteTimeUtc(path);
            if (Cache.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Image;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            if (Cache.Count > 256) Cache.Clear();
            Cache[path] = (stamp, bitmap);
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? LoadRemote(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        lock (RemoteCache)
        {
            if (RemoteCache.TryGetValue(url, out var cached)) return cached;
        }
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.DecodePixelWidth = 96;
            bitmap.UriSource = uri;
            bitmap.EndInit();
            // 不 Freeze / 不 OnLoad：远程图由 WPF 异步下载，避免在 UI 线程同步拉取网络图片；
            // 缓存同一个版本即可避免列表求值时重复下载。
            lock (RemoteCache)
            {
                // 简单上限：避免长时间浏览后无界增长
                if (RemoteCache.Count > 200) RemoteCache.Clear();
                RemoteCache[url] = bitmap;
            }
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>远程图标缓存（按 URL）。列表虚拟化反复求值时不再重复下载同一张图。</summary>
    private static readonly Dictionary<string, ImageSource> RemoteCache = new(StringComparer.OrdinalIgnoreCase);
}
