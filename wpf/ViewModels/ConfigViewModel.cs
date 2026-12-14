using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using LivelyCraft.Models;
using LivelyCraft.Services;

namespace LivelyCraft.ViewModels;

/// <summary>默认配置页可选的 options.txt 目标：游戏根目录或某个版本。</summary>
public sealed class ConfigTarget
{
    /// <summary>目标版本；null 表示游戏根目录（全局默认）。</summary>
    public Instance? Instance { get; init; }

    /// <summary>下拉框里显示的名字。</summary>
    public string Display { get; init; } = "";

    /// <summary>options.txt 所在目录（游戏根目录或版本目录）。</summary>
    public string Directory { get; init; } = "";
}

/// <summary>默认配置页的按键绑定行，对应 options.txt 里的 key_key.* 项。</summary>
public sealed class KeyBindingRow : INotifyPropertyChanged
{
    private readonly ConfigViewModel _owner;

    internal KeyBindingRow(ConfigViewModel owner, string keyId, string label, string defaultValue)
    {
        _owner = owner;
        KeyId = keyId;
        Label = label;
        DefaultValue = defaultValue;
    }

    /// <summary>按键标识，例如 forward、hotbar.1。</summary>
    public string KeyId { get; }

    /// <summary>界面上的中文名。</summary>
    public string Label { get; }

    /// <summary>游戏默认绑定，例如 key.keyboard.w。</summary>
    public string DefaultValue { get; }

    /// <summary>options.txt 里的选项名，例如 key_key.forward。</summary>
    public string OptionsKey => "key_key." + KeyId;

    /// <summary>当前绑定值：读取 options.txt 的原始按键标识（例如 key.keyboard.w），没有该项时用默认值。</summary>
    public string Value
    {
        get => _owner.ReadKeyValue(OptionsKey, DefaultValue);
        set
        {
            var text = (value ?? "").Trim();
            if (string.Equals(text, Value, StringComparison.Ordinal)) return;
            _owner.WriteKeyValue(OptionsKey, text);
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(DisplayValue));
        }
    }

    /// <summary>
    /// 界面输入框显示的友好按键名：key.keyboard.w → W、key.keyboard.left.shift → Shift、
    /// key.mouse.left → 鼠标左键。输入框绑定这个属性，写回时再映射成 options.txt 的原始按键标识
    /// （也兼容直接输入 key.keyboard.* 这类原名）。
    /// </summary>
    public string DisplayValue
    {
        get => KeyBindingNames.ToDisplay(Value);
        set
        {
            var raw = KeyBindingNames.ToRaw(value);
            if (string.Equals(raw, Value, StringComparison.Ordinal))
            {
                // 值没变（例如只是大小写不同）：仍然刷新一次显示，避免输入框停在中间态。
                OnPropertyChanged(nameof(DisplayValue));
                return;
            }
            Value = raw;
        }
    }

    /// <summary>重新读取 options.txt 后刷新界面显示。</summary>
    internal void RefreshValue()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(DisplayValue));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// options.txt 按键标识（key.keyboard.* / key.mouse.*）与界面友好按键名之间的互转。
/// 显示规则：字母显示大写（w → W）、鼠标键显示中文（key.mouse.left → 鼠标左键）、
/// 功能键 / 小键盘 / 方向键用常见键名（F5、小键盘1、↑），未收录的标识保留原名后缀而不是空白。
/// </summary>
internal static class KeyBindingNames
{
    /// <summary>key.keyboard. 之后的部分 → 界面显示名。</summary>
    private static readonly Dictionary<string, string> DisplayNames = new(StringComparer.Ordinal)
    {
        ["space"] = "空格",
        ["enter"] = "回车",
        ["tab"] = "Tab",
        ["backspace"] = "退格",
        ["delete"] = "Delete",
        ["insert"] = "Insert",
        ["home"] = "Home",
        ["end"] = "End",
        ["page.up"] = "Page Up",
        ["page.down"] = "Page Down",
        ["up"] = "↑",
        ["down"] = "↓",
        ["left"] = "←",
        ["right"] = "→",
        ["caps.lock"] = "Caps Lock",
        ["num.lock"] = "Num Lock",
        ["scroll.lock"] = "Scroll Lock",
        ["print.screen"] = "Print Screen",
        ["pause"] = "Pause",
        ["menu"] = "菜单键",
        ["minus"] = "-",
        ["equal"] = "=",
        ["comma"] = ",",
        ["period"] = ".",
        ["semicolon"] = ";",
        ["apostrophe"] = "'",
        ["slash"] = "/",
        ["left.bracket"] = "[",
        ["right.bracket"] = "]",
        ["backslash"] = "\\",
        ["grave.accent"] = "`",
        ["left.shift"] = "Shift",
        ["right.shift"] = "右 Shift",
        ["left.control"] = "Ctrl",
        ["right.control"] = "右 Ctrl",
        ["left.alt"] = "Alt",
        ["right.alt"] = "右 Alt",
        ["left.win"] = "Win",
        ["right.win"] = "右 Win",
        ["keypad.add"] = "小键盘 +",
        ["keypad.subtract"] = "小键盘 -",
        ["keypad.multiply"] = "小键盘 *",
        ["keypad.divide"] = "小键盘 /",
        ["keypad.decimal"] = "小键盘 .",
        ["keypad.enter"] = "小键盘回车",
        ["unknown"] = "未绑定",
    };

    /// <summary>界面显示名 → key.keyboard.* 原始标识（显示规则的反向表）。</summary>
    private static readonly Dictionary<string, string> KeyboardRaw = DisplayNames.ToDictionary(
        pair => pair.Value, pair => "key.keyboard." + pair.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>鼠标键的显示名（左 / 右 / 中 / 侧键）。</summary>
    private static readonly Dictionary<string, string> MouseNames = new(StringComparer.Ordinal)
    {
        ["left"] = "鼠标左键",
        ["right"] = "鼠标右键",
        ["middle"] = "鼠标中键",
        ["4"] = "鼠标侧键 4",
        ["5"] = "鼠标侧键 5",
    };

    /// <summary>鼠标键显示名 → key.mouse.* 原始标识。</summary>
    private static readonly Dictionary<string, string> MouseRaw = MouseNames.ToDictionary(
        pair => pair.Value, pair => "key.mouse." + pair.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>未绑定按键在 options.txt 里的规范写法。</summary>
    private const string UnboundRaw = "key.keyboard.unknown";

    /// <summary>原始按键标识 → 界面显示名。</summary>
    public static string ToDisplay(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return "未绑定";

        const string mousePrefix = "key.mouse.";
        const string keyboardPrefix = "key.keyboard.";

        if (text.StartsWith(mousePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var code = text[mousePrefix.Length..].Trim().ToLowerInvariant();
            return MouseNames.TryGetValue(code, out var mouseName) ? mouseName : "鼠标 " + code;
        }
        if (!text.StartsWith(keyboardPrefix, StringComparison.OrdinalIgnoreCase)) return text;

        var name = text[keyboardPrefix.Length..].Trim().ToLowerInvariant();
        if (DisplayNames.TryGetValue(name, out var friendly)) return friendly;
        if (name.Length == 1)
        {
            var ch = name[0];
            if (ch is >= 'a' and <= 'z') return char.ToUpperInvariant(ch).ToString();
            if (ch is >= '0' and <= '9') return ch.ToString();
        }
        // 小键盘数字：key.keyboard.keypad.1 → 小键盘1
        if (name.StartsWith("keypad.", StringComparison.Ordinal)
            && name.Length == "keypad.".Length + 1
            && name[^1] is >= '0' and <= '9')
        {
            return "小键盘" + name[^1];
        }
        // 功能键：key.keyboard.f5 → F5
        if (name.Length is >= 2 and <= 3
            && name[0] == 'f'
            && int.TryParse(name[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var function)
            && function is >= 1 and <= 25)
        {
            return "F" + function;
        }
        // 未收录的标识（例如模组自定义按键）：保留原名后缀，不显示成空白框。
        return name;
    }

    /// <summary>界面显示名（或直接输入的原始标识）→ options.txt 的原始按键标识。</summary>
    public static string ToRaw(string? display)
    {
        var text = (display ?? "").Trim();
        if (text.Length == 0 || string.Equals(text, "未绑定", StringComparison.OrdinalIgnoreCase)) return UnboundRaw;
        // 直接输入原始标识：原样接受，方便手工指定模组 / 特殊按键。
        if (text.StartsWith("key.", StringComparison.OrdinalIgnoreCase)) return text;

        if (KeyboardRaw.TryGetValue(text, out var keyboardRaw)) return keyboardRaw;
        if (MouseRaw.TryGetValue(text, out var mouseRaw)) return mouseRaw;

        // 单个字母 / 数字：与显示规则一一对应（W → key.keyboard.w）。
        if (text.Length == 1)
        {
            var ch = char.ToLowerInvariant(text[0]);
            if (ch is >= 'a' and <= 'z') return "key.keyboard." + ch;
            if (ch is >= '0' and <= '9') return "key.keyboard." + ch;
        }
        // 功能键：F5 → key.keyboard.f5
        if (text.Length <= 3
            && (text[0] is 'f' or 'F')
            && int.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var function)
            && function is >= 1 and <= 25)
        {
            return "key.keyboard.f" + function;
        }
        // 小键盘数字：小键盘1 → key.keyboard.keypad.1
        var keypad = text.Replace("小键盘", "", StringComparison.Ordinal).Trim();
        if (keypad.Length == 1 && keypad[0] is >= '0' and <= '9') return "key.keyboard.keypad." + keypad;

        // 认不出来的输入：原样写回（与原来允许手工输入的行为一致，游戏会忽略不认识的按键名）。
        return text;
    }
}

/// <summary>游戏内设置（options.txt）页。</summary>
public sealed class ConfigViewModel : PageVmBase
{
    private readonly Store _store;
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _lines = new();

    private string _optionsFile = "";
    private string _targetSignature = "";
    private ConfigTarget? _selectedTarget;
    private bool _rebuildingTargets;
    private bool _isLoading;
    private bool _hasInstance;
    private bool _hasFile;
    private bool _isDirty;
    private string _statusText = "";
    private string _errorText = "";

    private double _fov = 70;
    private double _sensitivity = 50;
    private double _renderDistance = 12;
    private double _maxFps = 120;
    private double _guiScale;
    private bool _bobView = true;
    private string _graphicsMode = "fancy";
    private string _language = "zh_cn";

    public ConfigViewModel(Store store, string sub)
    {
        _store = store;
        _ = sub;
        _targetSignature = BuildTargetSignature();
        BuildTargets();
        BuildKeyBindings();
    }

    // ---------- 配置目标 ----------
    /// <summary>可编辑的 options.txt 目标：第一个是游戏根目录，其余按版本列表顺序排列。</summary>
    public ObservableCollection<ConfigTarget> Targets { get; } = new();

    public ConfigTarget? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            // 重建列表时 ComboBox 会短暂把选中项置空，这里的中间态直接忽略。
            if (value is null || _rebuildingTargets) return;
            if (!Set(ref _selectedTarget, value)) return;
            ApplyTarget();
            Load();
            HasFile = File.Exists(_optionsFile);
            OnPropertyChanged(nameof(IsGlobalTarget));
            OnPropertyChanged(nameof(CanSyncToGlobal));
        }
    }

    /// <summary>是否已有游戏版本；没有版本时页面只显示游戏根目录的全局配置。</summary>
    public bool HasInstance
    {
        get => _hasInstance;
        private set => Set(ref _hasInstance, value);
    }

    /// <summary>当前编辑目标的展示名：版本名或「游戏根目录」。</summary>
    public string InstanceName => _selectedTarget?.Instance?.Name ?? "游戏根目录";

    public string TargetHint => _selectedTarget?.Instance is { } instance
        ? $"正在编辑「{instance.Name}」的 options.txt（保存只影响该版本；可点「同步到全局默认」写回游戏根目录）。"
        : "正在编辑游戏根目录（全局默认）的 options.txt（对所有未单独配置的版本生效）。";

    public bool IsGlobalTarget => _selectedTarget?.Instance is null;

    /// <summary>当前编辑的是某个具体版本（只有版本目标才需要「同步到全局默认」）。</summary>
    public bool CanSyncToGlobal => _selectedTarget?.Instance is not null;

    public string OptionsPath => _optionsFile;

    public string OptionsPathDisplay => PageUi.ShortPath(_optionsFile, 58);

    /// <summary>配置目标显示名：名称已包含版本 / 加载器时不重复拼接。</summary>
    private static string InstanceDisplay(Instance instance)
    {
        var label = string.IsNullOrWhiteSpace(instance.Name) ? "未命名版本" : instance.Name;
        if (!string.IsNullOrWhiteSpace(instance.Version)
            && !label.Contains(instance.Version, StringComparison.OrdinalIgnoreCase))
        {
            label += " · " + instance.Version;
        }
        var loader = string.IsNullOrWhiteSpace(instance.Loader) ? "" : PageUi.LoaderLabel(instance.Loader);
        if (loader.Length > 0 && !label.Contains(loader, StringComparison.OrdinalIgnoreCase))
        {
            label += " · " + loader;
        }
        return label;
    }

    private void BuildTargets()
    {
        var previous = _selectedTarget;
        _rebuildingTargets = true;
        try
        {
            Targets.Clear();
            Targets.Add(new ConfigTarget
            {
                Instance = null,
                Display = "游戏根目录（全局默认）",
                Directory = PageUi.GameRoot(_store),
            });
            foreach (var instance in _store.Instances)
            {
                Targets.Add(new ConfigTarget
                {
                    Instance = instance,
                Display = InstanceDisplay(instance),
                    Directory = PageUi.InstanceDir(_store, instance),
                });
            }
        }
        finally
        {
            _rebuildingTargets = false;
        }

        _hasInstance = Targets.Count > 1;
        // 默认选中当前版本；保留用户已选的目标。都没有时退回游戏根目录。
        var selection = previous is null
            ? ActiveTarget()
            : Targets.FirstOrDefault(t => SameTarget(t, previous)) ?? ActiveTarget();
        selection ??= Targets[0];
        if (!ReferenceEquals(_selectedTarget, selection))
        {
            _selectedTarget = selection;
            OnPropertyChanged(nameof(SelectedTarget));
        }
        ApplyTarget();
    }

    private ConfigTarget? ActiveTarget()
    {
        var active = _store.ActiveInstance;
        return active is null
            ? null
            : Targets.FirstOrDefault(t => t.Instance is not null
                                           && string.Equals(t.Instance.Id, active.Id, StringComparison.Ordinal));
    }

    private static bool SameTarget(ConfigTarget left, ConfigTarget right)
        => left.Instance is null
            ? right.Instance is null
            : right.Instance is not null && string.Equals(left.Instance.Id, right.Instance.Id, StringComparison.Ordinal);

    private void ApplyTarget()
    {
        var directory = _selectedTarget?.Directory ?? "";
        if (directory.Length == 0) directory = PageUi.GameRoot(_store);
        _optionsFile = Path.Combine(directory, "options.txt");
        Notify(nameof(SelectedTarget), nameof(InstanceName), nameof(TargetHint),
            nameof(OptionsPath), nameof(OptionsPathDisplay), nameof(IsGlobalTarget), nameof(CanSyncToGlobal));
    }

    /// <summary>版本列表或当前版本变化时重建目标下拉框（例如点「重新读取」）。</summary>
    private void RefreshTargetsIfNeeded()
    {
        var signature = BuildTargetSignature();
        if (string.Equals(signature, _targetSignature, StringComparison.Ordinal)) return;
        _targetSignature = signature;
        BuildTargets();
    }

    private string BuildTargetSignature()
        => string.Join("|", _store.Instances.Select(i => $"{i.Id}:{i.Name}:{i.Version}:{i.Loader}:{i.Path}"))
           + "#" + (_store.ActiveInstance?.Id ?? "");

    // ---------- 文件状态 ----------
    public bool HasFile
    {
        get => _hasFile;
        private set
        {
            if (!Set(ref _hasFile, value)) return;
            Notify(nameof(FileHint));
        }
    }

    public string FileHint => HasFile
        ? "已读取 options.txt，修改后记得保存。"
        : "还没有 options.txt；保存后会按当前设置创建。";

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (!Set(ref _isDirty, value)) return;
            Notify(nameof(SaveButtonText));
        }
    }

    public string SaveButtonText => IsDirty ? "保存修改" : "保存";

    public string StatusText
    {
        get => _statusText;
        private set { if (Set(ref _statusText, value)) Notify(nameof(HasStatus)); }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public string ErrorText
    {
        get => _errorText;
        private set { if (Set(ref _errorText, value)) Notify(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    // ---------- 视场 / 灵敏度 / 距离 ----------
    public double Fov
    {
        get => _fov;
        set
        {
            if (!Set(ref _fov, Math.Round(value))) return;
            Notify(nameof(FovText));
            Touch();
        }
    }

    public string FovText => $"{_fov:0}";

    public double Sensitivity
    {
        get => _sensitivity;
        set
        {
            if (!Set(ref _sensitivity, Math.Round(value))) return;
            Notify(nameof(SensitivityText));
            Touch();
        }
    }

    public string SensitivityText => $"{_sensitivity:0}%";

    public double RenderDistance
    {
        get => _renderDistance;
        set
        {
            if (!Set(ref _renderDistance, Math.Round(value))) return;
            Notify(nameof(RenderDistanceText));
            Touch();
        }
    }

    public string RenderDistanceText => $"{_renderDistance:0} 区块";

    public double MaxFps
    {
        get => _maxFps;
        set
        {
            if (!Set(ref _maxFps, Math.Round(value))) return;
            Notify(nameof(MaxFpsText));
            Touch();
        }
    }

    public string MaxFpsText => MaxFps >= 260 ? "不限制" : $"{MaxFps:0} FPS";

    // ---------- 图形 / 界面 ----------
    public bool GraphicsFast
    {
        get => _graphicsMode == "fast";
        set { if (value) SetGraphics("fast", "流畅"); }
    }

    public bool GraphicsFancy
    {
        get => _graphicsMode == "fancy";
        set { if (value) SetGraphics("fancy", "高品质"); }
    }

    public bool GraphicsFabulous
    {
        get => _graphicsMode == "fabulous";
        set { if (value) SetGraphics("fabulous", "极佳！"); }
    }

    private void SetGraphics(string mode, string label)
    {
        if (_graphicsMode == mode) return;
        _graphicsMode = mode;
        GraphicsLabel = label;
        Notify(nameof(GraphicsFast), nameof(GraphicsFancy), nameof(GraphicsFabulous), nameof(GraphicsLabel));
        Touch();
    }

    public string GraphicsLabel { get; private set; } = "高品质";

    public bool GuiScaleAuto
    {
        get => (int)_guiScale == 0;
        set { if (value) SetGuiScale(0); }
    }

    public bool GuiScaleSmall
    {
        get => (int)_guiScale == 1;
        set { if (value) SetGuiScale(1); }
    }

    public bool GuiScaleNormal
    {
        get => (int)_guiScale == 2;
        set { if (value) SetGuiScale(2); }
    }

    public bool GuiScaleLarge
    {
        get => (int)_guiScale == 3;
        set { if (value) SetGuiScale(3); }
    }

    public bool GuiScaleHuge
    {
        get => (int)_guiScale == 4;
        set { if (value) SetGuiScale(4); }
    }

    private void SetGuiScale(int scale)
    {
        if ((int)_guiScale == scale) return;
        _guiScale = scale;
        Notify(nameof(GuiScaleAuto), nameof(GuiScaleSmall), nameof(GuiScaleNormal),
            nameof(GuiScaleLarge), nameof(GuiScaleHuge));
        Touch();
    }

    /// <summary>游戏语言（options.txt 的 lang）。</summary>
    public string Language
    {
        get => _language;
        set
        {
            if (!Set(ref _language, string.IsNullOrWhiteSpace(value) ? "zh_cn" : value)) return;
            Notify(nameof(LanguageDisplay));
            Touch();
        }
    }

    /// <summary>是否跟随系统语言（默认开启）；开启后加载/保存都会使用系统语言。</summary>
    public bool SyncGameLanguage
    {
        get => _store.Settings.SyncGameLanguage;
        set
        {
            if (_store.Settings.SyncGameLanguage == value) return;
            _store.Settings.SyncGameLanguage = value;
            _store.Save();
            OnPropertyChanged(nameof(SyncGameLanguage));
            if (value) SyncSystemLanguage();
        }
    }
    public string LanguageDisplay => _language switch
    {
        "zh_cn" => "简体中文 (zh_cn)",
        "zh_tw" => "繁體中文 (zh_tw)",
        "en_us" => "English (en_us)",
        "ja_jp" => "日本語 (ja_jp)",
        _ => _language,
    };

    /// <summary>把 Minecraft 语言同步为当前系统 UI 语言。</summary>
    private static string SystemLanguageCode()
    {
        var culture = CultureInfo.CurrentUICulture;
        var two = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        return two switch
        {
            "zh" => culture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || culture.Name.Contains("TW", StringComparison.OrdinalIgnoreCase)
                || culture.Name.Contains("HK", StringComparison.OrdinalIgnoreCase)
                ? "zh_tw"
                : "zh_cn",
            "en" => "en_us",
            "ja" => "ja_jp",
            _ => $"{two}_{(culture.Name.Contains('-') ? culture.Name.Split('-')[^1].ToLowerInvariant() : "us")}",
        };
    }

        public void SyncSystemLanguage()
    {
        var culture = CultureInfo.CurrentUICulture;
        var two = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        var code = two switch
        {
            "zh" => culture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || culture.Name.Contains("TW", StringComparison.OrdinalIgnoreCase)
                || culture.Name.Contains("HK", StringComparison.OrdinalIgnoreCase)
                ? "zh_tw"
                : "zh_cn",
            "en" => "en_us",
            "ja" => "ja_jp",
            _ => $"{two}_{(culture.Name.Contains('-') ? culture.Name.Split('-')[^1].ToLowerInvariant() : "us")}",
        };
        Language = code;
        StatusText = $"已同步系统语言为 {LanguageDisplay}，点击保存后写入 options.txt。";
    }
    public bool BobView
    {
        get => _bobView;
        set
        {
            if (!Set(ref _bobView, value)) return;
            Touch();
        }
    }

    private void Touch()
    {
        IsDirty = true;
        StatusText = "";
        HasFile = File.Exists(_optionsFile);
    }

    // ---------- 按键绑定 ----------
    /// <summary>按键绑定行（key_key.*），按游戏默认顺序排列。</summary>
    public ObservableCollection<KeyBindingRow> KeyBindings { get; } = new();

    private void BuildKeyBindings()
    {
        AddKeyBinding("forward", "前进", "key.keyboard.w");
        AddKeyBinding("back", "后退", "key.keyboard.s");
        AddKeyBinding("left", "左移", "key.keyboard.a");
        AddKeyBinding("right", "右移", "key.keyboard.d");
        AddKeyBinding("jump", "跳跃", "key.keyboard.space");
        AddKeyBinding("sneak", "潜行", "key.keyboard.left.shift");
        AddKeyBinding("sprint", "疾跑", "key.keyboard.left.control");
        AddKeyBinding("attack", "攻击", "key.mouse.left");
        AddKeyBinding("use", "使用", "key.mouse.right");
        AddKeyBinding("drop", "丢弃", "key.keyboard.q");
        AddKeyBinding("inventory", "物品栏", "key.keyboard.e");
        AddKeyBinding("chat", "聊天", "key.keyboard.t");
        AddKeyBinding("playerlist", "玩家列表", "key.keyboard.tab");
        // 「拾取方块」（key.pickItem，默认鼠标中键）不再提供配置行：
        // 列表里不生成这一项，选项文件里已有的 key_key.pickItem 会按原样保留（保存时不动它）。
        AddKeyBinding("togglePerspective", "切换视角", "key.keyboard.f5");
        AddKeyBinding("screenshot", "截图", "key.keyboard.f2");
        for (var slot = 1; slot <= 9; slot++)
        {
            AddKeyBinding($"hotbar.{slot}", $"快捷栏 {slot}", $"key.keyboard.{slot}");
        }
    }

    private void AddKeyBinding(string keyId, string label, string defaultValue)
        => KeyBindings.Add(new KeyBindingRow(this, keyId, label, defaultValue));

    internal string ReadKeyValue(string optionsKey, string fallback)
        => _values.TryGetValue(optionsKey, out var text) ? text : fallback;

    internal void WriteKeyValue(string optionsKey, string value)
    {
        _values[optionsKey] = value;
        Touch();
    }

    private void RefreshKeyBindings()
    {
        foreach (var row in KeyBindings) row.RefreshValue();
    }

    /// <summary>恢复全部按键为游戏默认值，点击保存后写入文件。</summary>
    public void ResetKeyBindingsToDefaults()
    {
        foreach (var row in KeyBindings) row.Value = row.DefaultValue;
        IsDirty = true;
        StatusText = "已恢复默认按键，点击保存后写入文件。";
        HasFile = File.Exists(_optionsFile);
    }

    // ---------- 读取 ----------
    public void Load()
    {
        RefreshTargetsIfNeeded();
        Notify(nameof(HasInstance), nameof(SelectedTarget), nameof(InstanceName), nameof(TargetHint),
            nameof(OptionsPath), nameof(OptionsPathDisplay), nameof(FileHint), nameof(Language), nameof(LanguageDisplay),
            nameof(IsGlobalTarget), nameof(CanSyncToGlobal));
        _values.Clear();
        _lines.Clear();
        ErrorText = "";
        StatusText = "";
        IsDirty = false;

        IsLoading = true;
        try
        {
            HasFile = File.Exists(_optionsFile);
            if (HasFile)
            {
                foreach (var line in File.ReadAllLines(_optionsFile))
                {
                    _lines.Add(line);
                    var index = line.IndexOf(':');
                    if (index <= 0) continue;
                    var key = line[..index].Trim();
                    var value = line[(index + 1)..].Trim();
                    _values[key] = value;
                }
            }

            var rawFov = ReadDouble("fov", 70);
            _fov = rawFov < 30 ? 70 : Clamp(rawFov, 30, 110);
            _sensitivity = Clamp(ReadDouble("mouseSensitivity", 0.5) * 100, 0, 100);
            _renderDistance = Clamp(ReadDouble("renderDistance", 12), 2, 32);
            _maxFps = Clamp(ReadDouble("maxFps", 120), 30, 260);
            _guiScale = Clamp(ReadDouble("guiScale", 0), 0, 4);
            _bobView = !string.Equals(ReadString("bobView", "true"), "false", StringComparison.OrdinalIgnoreCase);
            _graphicsMode = NormalizeGraphics(ReadString("graphicsMode", "fancy"));
            _language = _store.Settings.SyncGameLanguage ? SystemLanguageCode() : ReadString("lang", "zh_cn");
            GraphicsLabel = _graphicsMode switch
            {
                "fast" => "流畅",
                "fabulous" => "极佳！",
                _ => "高品质",
            };

            Notify(nameof(Fov), nameof(FovText), nameof(Sensitivity), nameof(SensitivityText),
                nameof(RenderDistance), nameof(RenderDistanceText), nameof(MaxFps), nameof(MaxFpsText),
                nameof(GraphicsFast), nameof(GraphicsFancy), nameof(GraphicsFabulous), nameof(GraphicsLabel),
                nameof(GuiScaleAuto), nameof(GuiScaleSmall), nameof(GuiScaleNormal), nameof(GuiScaleLarge),
                nameof(GuiScaleHuge), nameof(BobView), nameof(FileHint));
        }
        catch (Exception ex)
        {
            ErrorText = "读取 options.txt 失败：" + ex.Message;
            AppServices.Log(ErrorText);
        }
        finally
        {
            RefreshKeyBindings();
            IsLoading = false;
        }
    }

    private static double Clamp(double value, double min, double max)
        => value < min ? min : value > max ? max : value;

    private double ReadDouble(string key, double fallback)
    {
        if (!_values.TryGetValue(key, out var text)) return fallback;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    private string ReadString(string key, string fallback)
        => _values.TryGetValue(key, out var text) && text.Length > 0 ? text : fallback;

    private static string NormalizeGraphics(string mode) => mode switch
    {
        "fast" => "fast",
        "fabulous" => "fabulous",
        _ => "fancy",
    };

    // ---------- 保存 ----------
    /// <summary>
    /// 把界面上编辑的值收成 options.txt 的键值表（「保存」与「同步到全局默认」共用同一份取值逻辑）。
    /// 键名与注释里的说明一致：fov / mouseSensitivity / renderDistance / maxFps / graphicsMode /
    /// guiScale / bobView / lang，以及每个按键绑定行对应的 key_key.*。
    /// </summary>
    private Dictionary<string, string> BuildUpdates()
    {
        var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["fov"] = _fov.ToString("0.0", CultureInfo.InvariantCulture),
            ["mouseSensitivity"] = (_sensitivity / 100).ToString("0.###", CultureInfo.InvariantCulture),
            ["renderDistance"] = ((int)_renderDistance).ToString(CultureInfo.InvariantCulture),
            ["maxFps"] = ((int)_maxFps).ToString(CultureInfo.InvariantCulture),
            ["graphicsMode"] = _graphicsMode,
            ["guiScale"] = ((int)_guiScale).ToString(CultureInfo.InvariantCulture),
            ["bobView"] = _bobView ? "true" : "false",
            ["lang"] = _language,
        };

        foreach (var row in KeyBindings)
        {
            var value = row.Value;
            if (string.Equals(value, row.DefaultValue, StringComparison.Ordinal))
            {
                // 文件里原本有这一行时写回默认值，保证「恢复默认按键」真正生效。
                if (HasOptionLine(row.OptionsKey)) updates[row.OptionsKey] = value;
            }
            else
            {
                updates[row.OptionsKey] = value;
            }
        }
        return updates;
    }

    public void Save()
    {
        if (_selectedTarget is null)
        {
            ErrorText = "请先选择要保存的配置目标。";
            return;
        }
        ErrorText = "";
        try
        {
            var updates = BuildUpdates();

            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var output = new List<string>(_lines.Count + updates.Count);
            foreach (var line in _lines)
            {
                var index = line.IndexOf(':');
                if (index <= 0)
                {
                    output.Add(line);
                    continue;
                }
                var key = line[..index].Trim();
                if (updates.TryGetValue(key, out var value))
                {
                    output.Add($"{key}:{value}");
                    written.Add(key);
                }
                else
                {
                    output.Add(line);
                }
            }
            foreach (var pair in updates)
            {
                if (!written.Contains(pair.Key)) output.Add($"{pair.Key}:{pair.Value}");
            }

            var directory = Path.GetDirectoryName(_optionsFile);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            // 临时文件 + 替换：写到一半崩溃不会把 options.txt 截断
            var tmp = _optionsFile + ".tmp";
            try
            {
                File.WriteAllLines(tmp, output);
                File.Move(tmp, _optionsFile, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            }

            _lines.Clear();
            _lines.AddRange(output);
            _values.Clear();
            foreach (var line in output)
            {
                var index = line.IndexOf(':');
                if (index <= 0) continue;
                _values[line[..index].Trim()] = line[(index + 1)..].Trim();
            }

            HasFile = true;
            IsDirty = false;
            StatusText = $"已保存到「{InstanceName}」的 options.txt，重启游戏后生效。";
        }
        catch (Exception ex)
        {
            ErrorText = "保存失败：" + ex.Message;
            AppServices.Log(ErrorText);
        }
    }

    /// <summary>
    /// 把当前版本正在编辑的值写回游戏根目录的全局默认 options.txt。
    /// 只写全局默认（合并写入，保留全局里其它键），不写当前版本自己的文件，也不影响当前版本的未保存状态；
    /// 需要在版本页面上手动点按钮触发，替代原来全局页那个「同步到所有版本」开关。
    /// </summary>
    public void SyncToGlobal()
    {
        if (_selectedTarget?.Instance is null)
        {
            ErrorText = "当前编辑的就是游戏根目录（全局默认），不需要同步。";
            return;
        }
        ErrorText = "";
        try
        {
            var gameRoot = PageUi.GameRoot(_store);
            if (string.IsNullOrWhiteSpace(gameRoot))
            {
                ErrorText = "还没有设置游戏目录，无法写入全局默认配置。";
                return;
            }
            Directory.CreateDirectory(gameRoot);
            var globalFile = Path.Combine(gameRoot, "options.txt");
            MergeOptions(globalFile, BuildUpdates());
            StatusText = $"已把「{InstanceName}」当前编辑的值同步到全局默认 options.txt；该版本自己的 options.txt 未改动。";
        }
        catch (Exception ex)
        {
            ErrorText = "同步到全局默认失败：" + ex.Message;
            AppServices.Log(ErrorText);
        }
    }

    /// <summary>把全局配置的键值合并进指定版本的 options.txt，保留该版本其它设置。</summary>
    private static void MergeOptions(string file, IReadOnlyDictionary<string, string> updates)
    {
        var lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Count; i++)
        {
            var index = lines[i].IndexOf(':');
            if (index <= 0) continue;
            var key = lines[i][..index].Trim();
            if (!updates.TryGetValue(key, out var value)) continue;
            lines[i] = $"{key}:{value}";
            written.Add(key);
        }
        foreach (var pair in updates)
        {
            if (!written.Contains(pair.Key)) lines.Add($"{pair.Key}:{pair.Value}");
        }
        var directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        File.WriteAllLines(file, lines);
    }

        /// <summary>options.txt 里是否已经有该选项行（用于判断是否需要写回默认值）。</summary>
    private bool HasOptionLine(string key)
    {
        foreach (var line in _lines)
        {
            var index = line.IndexOf(':');
            if (index <= 0) continue;
            if (string.Equals(line[..index].Trim(), key, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public void ResetDefaults()
    {
        _fov = 70;
        _sensitivity = 50;
        _renderDistance = 12;
        _maxFps = 120;
        _graphicsMode = "fancy";
        GraphicsLabel = "高品质";
        _guiScale = 0; // 自动（旧实现写成 2=普通，与「恢复默认」语义不符）
        _bobView = true;
        IsDirty = true;
        Notify(nameof(Fov), nameof(FovText), nameof(Sensitivity), nameof(SensitivityText),
            nameof(RenderDistance), nameof(RenderDistanceText), nameof(MaxFps), nameof(MaxFpsText),
            nameof(GraphicsFast), nameof(GraphicsFancy), nameof(GraphicsFabulous), nameof(GraphicsLabel),
            nameof(GuiScaleAuto), nameof(GuiScaleSmall), nameof(GuiScaleNormal), nameof(GuiScaleLarge),
            nameof(GuiScaleHuge), nameof(BobView));
        StatusText = "已恢复默认值，点击保存后写入文件。";
    }

    public void OpenFolder()
    {
        var directory = Path.GetDirectoryName(_optionsFile);
        PageUi.OpenFolder(string.IsNullOrWhiteSpace(directory) ? PageUi.GameRoot(_store) : directory);
    }
}
