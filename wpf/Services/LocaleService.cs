using System.Globalization;

namespace LivelyCraft.Services;

/// <summary>跟随系统语言的本地化助手：启动器语言 + 游戏 language 代码。</summary>
public static class LocaleService
{
    public static string SystemLanguageName => CultureInfo.CurrentUICulture.Name;

    /// <summary>启动器语言（当前只区分中文/英文，界面文案以中文为主）。</summary>
    public static string LauncherLanguage()
    {
        var name = CultureInfo.CurrentUICulture.Name;
        return name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";
    }

    /// <summary>Minecraft 的 language 代码（options.txt 里的 lang:xx_yy）。</summary>
    public static string MinecraftLanguage()
    {
        var name = CultureInfo.CurrentUICulture.Name.Replace('-', '_');
        var parts = name.Split('_');
        var lang = parts[0].ToLowerInvariant();
        var region = parts.Length > 1 ? parts[1].ToUpperInvariant() : "";

        // 有官方翻译且区域重要的语言，按区域给出；其余用语言本身（Minecraft 会回落到该语言的默认分支）
        return (lang, region) switch
        {
            ("zh", "CN") or ("zh", "SG") => "zh_cn",
            ("zh", "TW") or ("zh", "HK") or ("zh", "MO") => "zh_tw",
            ("en", _) => region is "GB" or "AU" or "NZ" or "IE" ? "en_gb" : "en_us",
            ("ja", _) => "ja_jp",
            ("ko", _) => "ko_kr",
            ("fr", _) => "fr_fr",
            ("de", _) => "de_de",
            ("es", _) => region == "MX" ? "es_mx" : "es_es",
            ("pt", _) => region == "BR" ? "pt_br" : "pt_pt",
            ("ru", _) => "ru_ru",
            ("it", _) => "it_it",
            ("pl", _) => "pl_pl",
            ("nl", _) => "nl_nl",
            ("tr", _) => "tr_tr",
            ("uk", _) => "uk_ua",
            ("cs", _) => "cs_cz",
            ("sv", _) => "sv_se",
            _ => lang == "zh" ? "zh_cn" : $"{lang}_{(region.Length > 0 ? region.ToLowerInvariant() : "us")}",
        };
    }
}
