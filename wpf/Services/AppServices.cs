using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using LivelyCraft.Models;
using Microsoft.Win32;

namespace LivelyCraft.Services;

public static class AppServices
{
    /// <summary>启动器名称（窗口标题、日志与启动参数中的 launcher_name）。</summary>
    public const string LauncherName = "Lively Craft Launcher";

    /// <summary>启动器版本（取程序集版本，随 csproj 的 &lt;Version&gt; 更新）。</summary>
    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        try
        {
            var version = typeof(AppServices).Assembly.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
        catch
        {
            return "0.0.0";
        }
    }

    public static Store Store { get; private set; } = null!;
    public static JavaService Java { get; private set; } = null!;
    public static JavaInstaller JavaInstaller { get; private set; } = null!;
    public static LauncherService Launcher { get; private set; } = null!;
    public static ModrinthClient Modrinth { get; private set; } = null!;
    public static CurseForgeClient CurseForge { get; private set; } = null!;
    public static ServerPingService Ping { get; private set; } = null!;
    public static CrashAnalyzer Crash { get; private set; } = null!;
    public static BackupService Backups { get; private set; } = null!;
    public static LanDiscoveryService Lan { get; private set; } = null!;
    public static TunnelService Tunnel { get; private set; } = null!;

    public static void Initialize()
    {
        Paths.EnsureCreated();
        Store = StoreLoader();
        ReconcileInterruptedInstalls();
        // 网络代理必须在任何静态 HttpClient 的 Handler 创建之前写入：
        // Handler 会捕获创建时的默认代理，之后再改只影响新连接 / 新 Handler。
        // 另外要先捕获系统代理快照，避免 WebRequest.DefaultWebProxy 被改写后缓存成「直连」。
        CaptureSystemProxy();
        ApplyProxy();
        Java = new JavaService();
        JavaInstaller = new JavaInstaller();
        Ping = new ServerPingService();
        Crash = new CrashAnalyzer();
        Backups = new BackupService();
        Lan = new LanDiscoveryService();
        Tunnel = new TunnelService();
        Launcher = new LauncherService(Store, Java);
        Modrinth = new ModrinthClient();
        CurseForge = new CurseForgeClient();
        Log("启动器已初始化");
    }

    private static Store StoreLoader()
    {
        return Store.Load();
    }

    /// <summary>上次运行中途退出留下的「安装中」版本标记为需要修复，避免永久显示安装中。</summary>
    private static void ReconcileInterruptedInstalls()
    {
        try
        {
            var stuck = Store.Instances.Where(instance =>
                string.Equals(instance.Status, "installing", StringComparison.OrdinalIgnoreCase)).ToList();
            if (stuck.Count == 0) return;
            foreach (var instance in stuck)
            {
                instance.Status = "error";
                Log($"版本「{instance.Name}」上次安装未完成，已标记为需要修复。");
            }
            Store.Save();
        }
        catch (Exception ex)
        {
            Log("检查未完成安装失败：" + ex.Message);
        }
    }

    private static readonly object LogLock = new();

    public static void Log(string message)
    {
        try
        {
            Paths.EnsureCreated();
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
            var file = Path.Combine(Paths.LogsDir, "launcher.log");
            lock (LogLock)
            {
                // 日志超过 2 MB 时轮转一次，避免长期使用无限增长；并发写也在这里串行化。
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 2 * 1024 * 1024)
                {
                    var backup = Path.Combine(Paths.LogsDir, "launcher.1.log");
                    try
                    {
                        File.Move(file, backup, overwrite: true);
                    }
                    catch
                    {
                        /* 轮转失败不影响本次写入 */
                    }
                }
                File.AppendAllText(file, line);
            }
        }
        catch
        {
            /* ignore */
        }
    }

    /// <summary>设置变化（主窗口据此刷新标题、背景图等即时生效的外观项）。</summary>
    public static event Action? SettingsChanged;

    public static void NotifySettingsChanged()
    {
        // 代理模式 / 地址改完立即生效（只影响之后新建的 HTTP 连接）。
        ApplyProxy();
        try
        {
            SettingsChanged?.Invoke();
        }
        catch
        {
            /* 单个订阅者异常不影响保存 */
        }
    }

    /* ---------------- 网络代理 ---------------- */

    /// <summary>代理模式：跟随系统。</summary>
    public const string ProxyModeSystem = "跟随系统";

    /// <summary>代理模式：不使用代理（直连）。</summary>
    public const string ProxyModeNone = "不使用";

    /// <summary>代理模式：使用指定的 HTTP 代理。</summary>
    public const string ProxyModeHttp = "HTTP 代理";

    /// <summary>最近一次真正应用到 <see cref="HttpClient.DefaultProxy"/> 的代理签名（避免重复写日志）。</summary>
    private static string _proxySignature = "";

    /// <summary>把非法 / 空的代理模式收敛到「跟随系统」。</summary>
    public static string NormalizeProxyMode(string? mode) => (mode ?? "").Trim() switch
    {
        ProxyModeNone => ProxyModeNone,
        ProxyModeHttp => ProxyModeHttp,
        _ => ProxyModeSystem,
    };

    /// <summary>校验代理地址：必须是带主机名的 http / https 绝对地址。</summary>
    public static bool TryParseProxyUrl(string? text, out Uri uri)
    {
        uri = null!;
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return false;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrWhiteSpace(parsed.Host)) return false;
        uri = parsed;
        return true;
    }

    /// <summary>
    /// 把「设置 → 下载 → 网络」里的代理应用到 <see cref="HttpClient.DefaultProxy"/>。
    /// 注意：.NET 在 Handler 首次发请求时才解析默认代理，因此这里只对「还没发过请求的 Handler」
    /// 和之后新建的 Handler 生效；已经用过的静态 HttpClient 可能继续沿用旧代理，重启启动器后才会全部切换。
    /// </summary>
    public static void ApplyProxy()
    {
        try
        {
            var settings = Store.Settings;
            var mode = NormalizeProxyMode(settings.ProxyMode);
            var url = (settings.ProxyUrl ?? "").Trim();
            IWebProxy proxy;
            switch (mode)
            {
                case ProxyModeNone:
                    // 不指定地址的 WebProxy 表示直连（明确绕过系统代理）。
                    proxy = new WebProxy();
                    break;
                case ProxyModeHttp:
                    if (TryParseProxyUrl(url, out var uri))
                    {
                        proxy = new WebProxy(uri);
                    }
                    else
                    {
                        // 地址非法时按直连处理（而不是悄悄回落到系统代理），界面上会给出提示。
                        proxy = new WebProxy();
                        Log("网络代理地址无效，已按直连处理：" + (url.Length == 0 ? "(空)" : url));
                    }
                    break;
                default:
                    proxy = ResolveSystemProxy();
                    break;
            }

            HttpClient.DefaultProxy = proxy;

            var signature = mode + "|" + url;
            if (string.Equals(signature, _proxySignature, StringComparison.Ordinal)) return;
            _proxySignature = signature;
            Log("网络代理已应用：" + DescribeProxy(mode, url));
        }
        catch (Exception ex)
        {
            Log("应用网络代理失败：" + ex.Message);
        }
    }

    private static IWebProxy ResolveSystemProxy()
    {
        // 启动时 CaptureSystemProxy 已经取过快照；这里兜底再取一次。
        if (_systemProxy is null) CaptureSystemProxy();
        return _systemProxy ?? new WebProxy();
    }

    /// <summary>进程启动时的系统代理快照（.NET 默认代理），「跟随系统」始终复用这个对象。</summary>
    private static IWebProxy? _systemProxy;

    /// <summary>
    /// 在 <see cref="ApplyProxy"/> 之前捕获系统代理。
    /// .NET 上 <c>WebRequest.DefaultWebProxy</c> 默认返回 <c>HttpClient.DefaultProxy</c> 并在首次读取后缓存，
    /// 因此必须在我们改写默认代理之前读一次，否则「跟随系统」会错误地沿用上一次的直连 / 自定义代理。
    /// </summary>
    private static void CaptureSystemProxy()
    {
        if (_systemProxy is not null) return;
        try
        {
            _systemProxy = WebRequest.DefaultWebProxy;
        }
        catch
        {
            _systemProxy = null;
        }
    }

    /// <summary>界面 / 日志里的代理说明：真实反映最终生效的代理。</summary>
    public static string DescribeProxy(string? mode, string? url)
    {
        switch (NormalizeProxyMode(mode))
        {
            case ProxyModeNone:
                return "直连（不使用代理）";
            case ProxyModeHttp:
                return TryParseProxyUrl(url, out var uri)
                    ? $"HTTP 代理 {uri}"
                    : "HTTP 代理（地址无效，当前按直连处理）";
            default:
                return DescribeSystemProxy();
        }
    }

    /// <summary>「跟随系统」时尽量显示出系统代理地址，便于用户确认是否真的走了代理。</summary>
    private static string DescribeSystemProxy()
    {
        try
        {
            var system = ResolveSystemProxy();
            var target = new Uri("https://api.modrinth.com/");
            if (system.IsBypassed(target)) return "跟随系统（未配置系统代理，直连）";
            var address = system.GetProxy(target);
            return address is null ? "跟随系统（未配置系统代理，直连）" : $"跟随系统（{address}）";
        }
        catch
        {
            return "跟随系统";
        }
    }

    /// <summary>
    /// 用指定代理地址做一次真实 HTTP 请求，验证代理是否可用。
    /// 能拿到任意小于 500 的 HTTP 响应即视为代理连通（说明请求确实经代理到达了目标站点）。
    /// </summary>
    public static async Task<(bool Ok, string Message)> TestProxyAsync(string? proxyUrl, CancellationToken ct = default)
    {
        if (!TryParseProxyUrl(proxyUrl, out var uri))
        {
            return (false, "代理地址格式应为 http://主机:端口，例如 http://127.0.0.1:7890。");
        }

        try
        {
            using var handler = new HttpClientHandler
            {
                Proxy = new WebProxy(uri),
                UseProxy = true,
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Downloader.UserAgent);
            using var response = await client
                .GetAsync("https://api.modrinth.com/v2/tag/loader", HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            var code = (int)response.StatusCode;
            return code < 500
                ? (true, $"代理可用（HTTP {code}）。")
                : (false, $"代理已连接，但目标站点返回 HTTP {code}，请检查代理设置。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "代理测试超时，请检查地址、端口与代理软件是否在运行。");
        }
        catch (Exception ex)
        {
            return (false, "代理测试失败：" + ex.Message);
        }
    }
}

public static class ThemeService
{
    /// <summary>默认界面风格：液态玻璃（与默认外观预设「默认」一致）。</summary>
    public const string DefaultUiStyle = "glass";

    /// <summary>默认外观预设：默认（浅色 + 粉色 + 清透粉白面板 + 玻璃风格）。</summary>
    public const string DefaultAppearancePreset = "fresh";

    /// <summary>面板不透明度的默认值（与 Settings.PanelOpacity 默认值保持一致）。</summary>
    public const double DefaultPanelOpacity = 0.65;

    /// <summary>背景模糊半径上限（像素）。</summary>
    public const double MaxBackgroundBlur = 24;

    /// <summary>背景压暗上限。</summary>
    public const double MaxBackgroundDim = 0.8;

    public static string Current { get; private set; } = "light";

    /// <summary>当前强调色 key：pink / blue / green / purple / orange / red。</summary>
    public static string CurrentAccent { get; private set; } = "blue";

    /// <summary>当前界面风格 key：glass（液态玻璃）/ flat（扁平）。</summary>
    public static string CurrentStyle { get; private set; } = "glass";

    /// <summary>界面风格选项。</summary>
    public static readonly (string Key, string Label)[] StyleOptions =
    {
        ("flat", "简约"),
        ("glass", "玻璃"),
    };

    /// <summary>外观预设选项：none 表示自定义（不覆盖主题 / 强调色）。</summary>
    public static readonly (string Key, string Label)[] PresetOptions =
    {
        ("none", "自定义"),
        ("field", "原野"),
        ("dusk", "暮色"),
        ("night", "夜幕"),
    };

    /// <summary>面板色调选项：空串表示跟随预设 / 主题。</summary>
    public static readonly (string Key, string Label)[] PanelColorOptions =
    {
        ("", "跟随预设"),
        ("field", "青绿"),
        ("dusk", "暖杏"),
        ("night", "靛蓝"),
    };

    public static readonly (string Key, string Label)[] AccentOptions =
    {
        ("pink", "粉色"),
        ("blue", "蓝色"),
        ("green", "绿色"),
        ("purple", "紫色"),
        ("orange", "橙色"),
        ("red", "红色"),
    };

    private static readonly Dictionary<string, (Color Accent, Color Strong, Color Soft, Color Text)> Accents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pink"] = (Color.FromArgb(0xFF, 0xEF, 0x5F, 0x86), Color.FromArgb(0xFF, 0xDD, 0x3F, 0x6C), Color.FromArgb(0x14, 0xEF, 0x5F, 0x86), Color.FromArgb(0xFF, 0xCF, 0x3D, 0x68)),
        ["blue"] = (Color.FromArgb(0xFF, 0x5B, 0x8D, 0xF6), Color.FromArgb(0xFF, 0x3D, 0x6F, 0xD8), Color.FromArgb(0x14, 0x5B, 0x8D, 0xF6), Color.FromArgb(0xFF, 0x3D, 0x6F, 0xD8)),
        ["green"] = (Color.FromArgb(0xFF, 0x2F, 0x9E, 0x7A), Color.FromArgb(0xFF, 0x1F, 0x86, 0x66), Color.FromArgb(0x14, 0x2F, 0x9E, 0x7A), Color.FromArgb(0xFF, 0x1F, 0x86, 0x66)),
        ["purple"] = (Color.FromArgb(0xFF, 0x9A, 0x7B, 0xF0), Color.FromArgb(0xFF, 0x7F, 0x5F, 0xE0), Color.FromArgb(0x16, 0x9A, 0x7B, 0xF0), Color.FromArgb(0xFF, 0x7F, 0x5F, 0xE0)),
        ["orange"] = (Color.FromArgb(0xFF, 0xF0, 0x8A, 0x3C), Color.FromArgb(0xFF, 0xD9, 0x6F, 0x22), Color.FromArgb(0x14, 0xF0, 0x8A, 0x3C), Color.FromArgb(0xFF, 0xD9, 0x6F, 0x22)),
        ["red"] = (Color.FromArgb(0xFF, 0xDC, 0x4F, 0x63), Color.FromArgb(0xFF, 0xC4, 0x3A, 0x4E), Color.FromArgb(0x14, 0xDC, 0x4F, 0x63), Color.FromArgb(0xFF, 0xC4, 0x3A, 0x4E)),
    };

    /// <summary>外观预设：主题 / 强调色 / 面板色调（原野青绿、暮色暖杏、夜幕靛蓝）。</summary>
    private static readonly Dictionary<string, (string Theme, string Accent, Color Tint)> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fresh"] = ("light", "pink", Color.FromRgb(0xF2, 0x9A, 0xB4)),
        ["field"] = ("light", "green", Color.FromRgb(0x2F, 0x9E, 0x7A)),
        ["dusk"] = ("light", "orange", Color.FromRgb(0xF0, 0x8A, 0x3C)),
        ["night"] = ("dark", "blue", Color.FromRgb(0x5B, 0x8D, 0xF6)),
    };

    /// <summary>面板色调：与预设共用 key，手动指定时覆盖预设立场。</summary>
    private static readonly Dictionary<string, Color> PanelTints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fresh"] = Color.FromRgb(0xF2, 0x9A, 0xB4),
        ["field"] = Color.FromRgb(0x2F, 0x9E, 0x7A),
        ["dusk"] = Color.FromRgb(0xF0, 0x8A, 0x3C),
        ["night"] = Color.FromRgb(0x5B, 0x8D, 0xF6),
    };

    /// <summary>最近一次加载的主题字典：面板 / 玻璃画刷按它的配色重建。</summary>
    private static ResourceDictionary? _themeDictionary;

    /// <summary>配置里的外观设置；启动早期 Store 还没就绪时返回 null。</summary>
    private static Settings? CurrentSettings
    {
        get
        {
            try
            {
                return AppServices.Store?.Settings;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>兼容旧调用：只传主题时使用配置里的强调色。</summary>
    public static void Apply(string theme) => Apply(theme, CurrentAccent);

    /// <summary>
    /// 应用主题、强调色与外观（风格 / 预设色调 / 面板不透明度）；
    /// theme 支持 light / dark / system（读取 Windows 应用主题）。
    /// </summary>
    public static void Apply(string theme, string? accent)
        => Apply(theme, accent, CurrentSettings);

    private static void Apply(string theme, string? accent, Settings? settings)
    {
        // 旧配置迁移：上一个大版本默认「内置预设 + 简约」；默认外观应是「默认预设 + 玻璃」。
        // 启动应用主题时就地归一（并落盘），这样即使不打开设置页，首屏也已经是默认外观。
        // 自定义外观（none）不迁移，保留用户主动选择的简约风格。
        var migratedStyle = MigrateLegacyUiStyle(settings);
        Current = ResolveEffective(theme);
        CurrentAccent = NormalizeAccent(accent);
        CurrentStyle = NormalizeStyle(settings?.UiStyle);
        if (migratedStyle && settings is not null && ReferenceEquals(settings, CurrentSettings))
        {
            AppServices.Store.Save();
            AppServices.Log($"外观迁移：内置预设「{PresetLabelOf(settings.AppearancePreset)}」配合的旧默认简约风格已归一为玻璃风格。");
        }
        var app = Application.Current;
        if (app is null) return;

        var dict = new ResourceDictionary
        {
            Source = new Uri($"Themes/{(Current == "dark" ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };
        _themeDictionary = dict;
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict;
        else merged.Add(dict);

        ApplyAccent(app.Resources, CurrentAccent);
        ApplyAppearance(app.Resources, settings);
    }

    /// <summary>
    /// 只重建面板 / 玻璃 / 窗口底色画刷：拖动「面板不透明度」等高频操作走这里，
    /// 不重新加载主题字典、也不重建窗口底色，避免整窗重绘造成卡顿。
    /// </summary>
    public static void RefreshAppearance()
    {
        var app = Application.Current;
        if (app is null || _themeDictionary is null) return;
        ApplyAppearance(app.Resources, CurrentSettings, includeWindowBackground: false);
    }

    /// <summary>
    /// 按「风格 + 面板不透明度 + 面板色调」重建主表面画刷。
    /// 液态玻璃：把主题里的 Panel* 底色按不透明度缩放、混入面板色调；
    /// 扁平：把 Glass* 直接映射成不透明的卡片 / 描边画刷。
    /// 生成的画刷写到 Application 根资源里，覆盖主题字典（DynamicResource 会立即刷新）。
    /// </summary>
    private static void ApplyAppearance(ResourceDictionary root, Settings? settings, bool includeWindowBackground = true)
    {
        var style = NormalizeStyle(settings?.UiStyle);
        CurrentStyle = style;
        var opacity = ClampPanelOpacity(settings?.PanelOpacity ?? DefaultPanelOpacity);
        var tint = ResolvePanelTint(settings);
        var presetTint = ResolvePresetTint(settings);

        if (style == "flat")
        {
            // 扁平：不透明卡片色 + 主题描边；面板色调以较低比例混入，保持纯色块的平整观感。
            var panel = BuildPanelBrush(ThemeColor("PanelFlatColor", Colors.White), 1.0, tint, 0.12);
            var strong = BuildPanelBrush(ThemeColor("PanelFlatStrongColor", Colors.White), 1.0, tint, 0.10);
            root["PanelBrush"] = panel;
            root["PanelOpacityBrush"] = panel;
            root["PanelStrongBrush"] = strong;
            root["PanelOpacityStrongBrush"] = strong;
            root["PanelBorderBrush"] = ThemeBrush("PanelFlatBorderBrush",
                ThemeColor("PanelFlatBorderColor", Color.FromArgb(0x29, 0x11, 0x14, 0x16)));
            root["GlassBrush"] = panel;
            root["GlassStrongBrush"] = strong;
            root["GlassBorderBrush"] = ThemeBrush("LineBrush", ThemeColor("LineColor", Color.FromArgb(0x29, 0x11, 0x14, 0x16)));
            // 扁平风格也保留一点预设背景色，避免预设切到扁平后整个窗口完全没有色调。
            if (includeWindowBackground)
            {
                root["WindowBgBrush"] = BuildPanelBrush(
                    ThemeColor("WindowBgFlatColor", Colors.White), 1.0, presetTint, 0.04);
            }
            return;
        }

        // 液态玻璃：透明度围绕默认值缩放（默认 0.65 时与主题原有玻璃色一致），alpha 保持层次。
        var scale = Math.Clamp(opacity / DefaultPanelOpacity, 0.35, 1.45);
        var glass = BuildPanelBrush(ThemeColor("PanelColor", Colors.White), scale, tint, 0.16);
        var glassStrong = BuildPanelBrush(ThemeColor("PanelStrongColor", Colors.White), scale, tint, 0.14);
        root["PanelBrush"] = glass;
        root["PanelOpacityBrush"] = glass;
        root["PanelStrongBrush"] = glassStrong;
        root["PanelOpacityStrongBrush"] = glassStrong;
        root["PanelBorderBrush"] = ThemeBrush("PanelBorderBrush", ThemeColor("PanelBorderColor", Colors.White));
        root["GlassBrush"] = glass;
        root["GlassStrongBrush"] = glassStrong;
        root["GlassBorderBrush"] = ThemeBrush("GlassBorderBrush", ThemeColor("GlassBorderColor", Colors.White));
        // 预设的「背景提示色」：在窗口底色里混入一点预设色调（原野偏青、暮色偏暖、夜幕偏蓝）。
        if (includeWindowBackground)
        {
            var baseColor = ThemeColor("WindowBgColor", Colors.White);
            var accentTint = presetTint ?? ThemeColor("AccentColor", Color.FromRgb(0xF2, 0x8F, 0xB5));
            root["WindowBgBrush"] = BuildGlassBackdrop(baseColor, accentTint, IsDarkTheme());
        }
    }

    /// <summary>从最近加载的主题字典读取资源（不读根资源，避免读到上一次的覆盖值）。</summary>
    private static object? ThemeResource(string key)
        => _themeDictionary is not null && _themeDictionary.Contains(key) ? _themeDictionary[key] : null;

    private static Color ThemeColor(string key, Color fallback)
        => ThemeResource(key) is Color color ? color : fallback;

    private static Brush ThemeBrush(string key, Color fallback)
        => ThemeResource(key) is Brush brush ? brush : new SolidColorBrush(fallback);

    /// <summary>按底色 + 不透明度缩放 + 面板色调生成并冻结画刷。</summary>
    private static SolidColorBrush BuildPanelBrush(Color baseColor, double alphaScale, Color? tint, double tintRatio)
    {
        var alpha = (byte)Math.Clamp(baseColor.A * alphaScale, 0, 255);
        var red = baseColor.R;
        var green = baseColor.G;
        var blue = baseColor.B;
        if (tint is { } tintColor && tintRatio > 0)
        {
            red = BlendChannel(red, tintColor.R, tintRatio);
            green = BlendChannel(green, tintColor.G, tintRatio);
            blue = BlendChannel(blue, tintColor.B, tintRatio);
        }
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Brush BuildGlassBackdrop(Color baseColor, Color tint, bool dark)
    {
        var start = BlendColor(baseColor, tint, dark ? 0.22 : 0.10);
        var end = BlendColor(baseColor, tint, dark ? 0.34 : 0.22);
        var brush = new LinearGradientBrush(start, end, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static Color BlendColor(Color from, Color to, double ratio) => Color.FromArgb(
        from.A,
        BlendChannel(from.R, to.R, ratio),
        BlendChannel(from.G, to.G, ratio),
        BlendChannel(from.B, to.B, ratio));

    private static bool IsDarkTheme()
        => Application.Current?.Resources["WindowBgColor"] is Color color && color.R < 128;
    private static byte BlendChannel(byte from, byte to, double ratio)
        => (byte)Math.Clamp(from + (to - from) * ratio, 0, 255);

    /// <summary>面板色调：手动选择优先；否则跟随预设；都没有时保持主题原色。</summary>
    private static Color? ResolvePanelTint(Settings? settings)
    {
        var key = (settings?.PanelColor ?? "").Trim().ToLowerInvariant();
        if (key.Length > 0 && PanelTints.TryGetValue(key, out var tint)) return tint;
        return ResolvePresetTint(settings);
    }

    /// <summary>预设色调（只用于窗口底色的「背景提示色」，手动面板颜色不会改窗口底色）。</summary>
    private static Color? ResolvePresetTint(Settings? settings)
    {
        var preset = NormalizePreset(settings?.AppearancePreset);
        return Presets.TryGetValue(preset, out var definition) ? definition.Tint : null;
    }

    /// <summary>风格 / 预设 / 面板色调的取值收敛：非法值回退到默认项。</summary>
    public static string NormalizeStyle(string? style) => (style ?? "").Trim().ToLowerInvariant() switch
    {
        "flat" => "flat",
        _ => DefaultUiStyle,
    };

    public static string NormalizePreset(string? preset) => (preset ?? "").Trim().ToLowerInvariant() switch
    {
        "fresh" => "fresh",
        "field" => "field",
        "dusk" => "dusk",
        "night" => "night",
        _ => "none",
    };

    /// <summary>是否为内置外观预设（默认 / 原野 / 暮色 / 夜幕）；none 表示自定义外观。</summary>
    public static bool IsBuiltinPreset(string? preset) => NormalizePreset(preset) != "none";

    /// <summary>
    /// 风格与预设联动（正向）：内置预设只搭配玻璃风格，旧配置里的「默认 + 简约」归一为玻璃；
    /// 自定义外观（none）保留用户选择的简约。
    /// </summary>
    public static string NormalizeStyleForPreset(string? preset, string? style)
    {
        var normalizedStyle = NormalizeStyle(style);
        return IsBuiltinPreset(preset) && normalizedStyle == "flat" ? DefaultUiStyle : normalizedStyle;
    }

    /// <summary>
    /// 风格与预设联动（反向）：手动选择简约风格时内置预设不再成立，归一为自定义（none）；
    /// 选择玻璃时保持当前预设（none 仍为自定义，不会自动恢复内置预设）。
    /// </summary>
    public static string NormalizePresetForStyle(string? style, string? preset)
        => NormalizeStyle(style) == "flat" && IsBuiltinPreset(preset) ? "none" : NormalizePreset(preset);

    /// <summary>
    /// 旧配置迁移：内置预设 + 简约（旧默认风格）→ 玻璃，返回是否改写了配置；
    /// 自定义外观（none）与已经是玻璃风格的配置保持不变。启动应用主题与设置页归一化共用。
    /// </summary>
    public static bool MigrateLegacyUiStyle(Settings? settings)
    {
        if (settings is null) return false;
        if (!IsBuiltinPreset(settings.AppearancePreset)) return false;
        if (NormalizeStyle(settings.UiStyle) != "flat") return false;
        settings.UiStyle = DefaultUiStyle;
        return true;
    }

    public static bool IsPanelColorKey(string? key)
    {
        var normalized = (key ?? "").Trim().ToLowerInvariant();
        return normalized.Length == 0 || PanelTints.ContainsKey(normalized);
    }

    /// <summary>强调色 key 的取值收敛（非法值回退 pink）；自定义外观预设读写 / 预览时使用。</summary>
    public static string NormalizeAccentKey(string? accent) => NormalizeAccent(accent);

    /// <summary>强调色 key 对应的主色（非法值回退粉色），用于自定义外观预设的预览渐变。</summary>
    public static Color AccentColorOf(string? accent)
        => Accents.TryGetValue(NormalizeAccent(accent), out var colors) ? colors.Accent : Accents["pink"].Accent;

    /// <summary>面板色调 key 对应的颜色；空串 / 非法值返回 null（表示跟随预设 / 主题）。</summary>
    public static Color? PanelTintOf(string? key)
        => PanelTints.TryGetValue((key ?? "").Trim().ToLowerInvariant(), out var tint) ? tint : null;

    public static string StyleLabelOf(string? style) => NormalizeStyle(style) == "flat" ? "简约" : "玻璃";

    public static string PresetLabelOf(string? preset) => NormalizePreset(preset) switch
    {
        "fresh" => "默认",
        "field" => "原野",
        "dusk" => "暮色",
        "night" => "夜幕",
        _ => "自定义",
    };

    /// <summary>预设对应的主题 / 强调色（none 时返回浅色 + 粉色，仅作兜底）。</summary>
    public static (string Theme, string Accent) PresetThemeAccent(string? preset) => NormalizePreset(preset) switch
    {
        "fresh" => ("light", "pink"),
        "field" => ("light", "green"),
        "dusk" => ("light", "orange"),
        "night" => ("dark", "blue"),
        _ => ("light", "pink"),
    };

    /// <summary>面板颜色文案：手动指定时显示色调名；跟随预设时说明来源。</summary>
    public static string PanelColorLabelOf(string? key, string? preset)
    {
        var normalized = (key ?? "").Trim().ToLowerInvariant();
        if (normalized.Length > 0)
        {
            var match = PanelColorOptions.FirstOrDefault(option =>
                string.Equals(option.Key, normalized, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(match.Label)) return match.Label;
        }
        return NormalizePreset(preset) switch
        {
            "field" => "青绿（跟随原野）",
            "dusk" => "暖杏（跟随暮色）",
            "night" => "靛蓝（跟随夜幕）",
            _ => "跟随主题",
        };
    }

    /// <summary>面板不透明度收敛到 0.35–1.0；NaN / 越界值回退默认。</summary>
    public static double ClampPanelOpacity(double value)
        => Math.Clamp(double.IsNaN(value) ? DefaultPanelOpacity : value, 0.35, 1.0);

    /// <summary>背景模糊半径收敛到 0–24。</summary>
    public static double NormalizeBackgroundBlur(double value)
        => Math.Clamp(double.IsNaN(value) ? 0 : value, 0, MaxBackgroundBlur);

    /// <summary>背景压暗收敛到 0–0.8。</summary>
    public static double NormalizeBackgroundDim(double value)
        => Math.Clamp(double.IsNaN(value) ? 0 : value, 0, MaxBackgroundDim);

    /// <summary>
    /// 背景蒙层不透明度：面板越不透明，蒙层越重，透过玻璃看到的背景图越少。
    /// 映射到 25%–85%，默认 0.65 约等于原来的 55%。
    /// </summary>
    public static double BackdropVeilOpacity(double panelOpacity)
        => 0.25 + 0.6 * (ClampPanelOpacity(panelOpacity) - 0.35) / 0.65;


    /// <summary>把 light / dark / system 解析成实际使用的浅色或深色。</summary>
    public static string ResolveEffective(string? theme) => (theme ?? "").Trim().ToLowerInvariant() switch
    {
        "dark" => "dark",
        "system" => SystemPrefersDark() ? "dark" : "light",
        _ => "light",
    };

    /// <summary>
    /// 强调色中文名 → key。按 <see cref="AccentOptions"/> 反查，避免新增配色时忘记扩展 switch
    /// （曾出现旧强调色没有对应分支、选中后被存成 pink 的问题）。
    /// </summary>
    public static string AccentKeyOf(string? label)
    {
        var text = (label ?? "").Trim();
        if (text.Length == 0) return "pink";
        if (Accents.ContainsKey(text)) return text.ToLowerInvariant();
        foreach (var option in AccentOptions)
        {
            if (string.Equals(option.Label, text, StringComparison.Ordinal)) return option.Key;
        }
        return "pink";
    }

    public static string AccentLabelOf(string? key) => AccentOptions
        .FirstOrDefault(option => string.Equals(option.Key, NormalizeAccent(key), StringComparison.OrdinalIgnoreCase))
        .Label ?? "粉色";

    private static string NormalizeAccent(string? accent)
        => !string.IsNullOrWhiteSpace(accent) && Accents.ContainsKey(accent.Trim())
            ? accent.Trim().ToLowerInvariant()
            : "pink";

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyAccent(ResourceDictionary resources, string accentKey)
    {
        var (accent, strong, soft, text) = Accents[accentKey];
        resources["AccentColor"] = accent;
        resources["AccentStrongColor"] = strong;
        resources["AccentSoftColor"] = soft;
        resources["AccentTextColor"] = text;
        resources["AccentBrush"] = new SolidColorBrush(accent);
        resources["AccentStrongBrush"] = new SolidColorBrush(strong);
        resources["AccentSoftBrush"] = new SolidColorBrush(soft);
        resources["AccentTextBrush"] = new SolidColorBrush(text);
        resources["AccentGradientBrush"] = new LinearGradientBrush(accent, strong, new Point(0, 0), new Point(1, 1));
    }
}
