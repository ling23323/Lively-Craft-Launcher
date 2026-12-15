namespace LivelyCraft.Services;

/// <summary>
/// 陶瓦（Terracotta）房间邀请码的生成与校验。
/// 格式固定为 <c>U/XXXX-XXXX-XXXX-XXXX</c>：字母表为 0-9、A-H、J-N、P-Z（共 34 个字符，不含 I / O），
/// 16 位正文按小端序（首位是最低位）解释为 34 进制整数，且该整数必须能被 7 整除。
/// 规则与陶瓦 v0.4.2 的 <c>Room::parse</c> / <c>from_value</c> 保持一致；示例：U/YNZE-U61D-2206-HXRG。
/// </summary>
public static class TerracottaRoomCode
{
    /// <summary>房间码字母表（顺序必须与陶瓦源码一致：0-9、A-H、J-N、P-Z；I / O 不在其中）。</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>房间码的 16 位正文字符数（不含 <c>U/</c> 前缀与 3 个连字符）。</summary>
    public const int BodyLength = 16;

    /// <summary>陶瓦校验用的除数：小端 34 进制值必须能被它整除。</summary>
    public const int Divisor = 7;

    private const int Radix = 34;
    private const string Prefix = "U/";
    private const int CodeLength = 21; // "U/" + 16 位正文 + 3 个 '-'
    private const int GroupLength = 4;

    /// <summary>生成一个符合陶瓦格式与校验约束的新房间码（使用线程安全的共享随机源）。</summary>
    public static string Generate() => Generate(Random.Shared);

    /// <summary>
    /// 用指定的随机源生成房间码：前 15 位随机，第 16 位补成能让小端 34 进制值被 7 整除的数字。
    /// 因为 34 ≡ -1 (mod 7)，第 16 位（权重 34^15 ≡ -1）需满足 d15 ≡ 前 15 位的小端值 (mod 7)；
    /// 满足条件的候选值有 4～5 个，随机取一个，避免末位永远固定。
    /// </summary>
    public static string Generate(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);

        var digits = new int[BodyLength];
        for (var i = 0; i < BodyLength - 1; i++) digits[i] = random.Next(Alphabet.Length);

        // 小端序：从下标 14 向 0 做 Horner，得到前 15 位组成的小端 34 进制值 mod 7。
        var remainder = 0;
        for (var i = BodyLength - 2; i >= 0; i--)
        {
            remainder = (remainder * Radix + digits[i]) % Divisor;
        }

        // 需要 d15 ≡ remainder (mod 7)；在 [0, 33] 范围内等概率取一个满足条件的数字。
        var options = (Alphabet.Length - 1 - remainder) / Divisor + 1;
        digits[BodyLength - 1] = remainder + Divisor * random.Next(options);

        var chars = new char[BodyLength];
        for (var i = 0; i < BodyLength; i++) chars[i] = Alphabet[digits[i]];
        var text = new string(chars);
        return Format(text);
    }

    /// <summary>
    /// 校验房间码是否为陶瓦可接受的规范格式（大小写不敏感）：必须带 <c>U/</c> 前缀、4-4-4-4 分组，
    /// 字符全部在字母表内，且小端 34 进制值能被 7 整除。用于避免把无效房间码提交给陶瓦。
    /// </summary>
    public static bool IsValid(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var text = code.Trim().ToUpperInvariant();
        if (text.Length != CodeLength) return false;
        if (text[0] != 'U' || text[1] != '/') return false;

        var digits = new int[BodyLength];
        var index = 0;
        for (var i = 2; i < text.Length; i++)
        {
            if (i == 6 || i == 11 || i == 16)
            {
                if (text[i] != '-') return false;
                continue;
            }

            var value = Alphabet.IndexOf(text[i]);
            if (value < 0 || index >= BodyLength) return false;
            digits[index++] = value;
        }

        if (index != BodyLength) return false;

        var remainder = 0;
        for (var i = BodyLength - 1; i >= 0; i--)
        {
            remainder = (remainder * Radix + digits[i]) % Divisor;
        }
        return remainder == 0;
    }

    /// <summary>
    /// 把用户 / 接口里的房间码整理成规范形式：忽略首尾空白、空格与连字符，补上 <c>U/</c> 前缀并统一大写；
    /// 字符不在字母表内、长度不对或校验失败时返回 null。陶瓦自身对前缀位置与大小写较宽容，
    /// 这里统一成规范形式，便于展示与提交。
    /// </summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;

        var compact = code.Trim().ToUpperInvariant();
        if (compact.StartsWith(Prefix, StringComparison.Ordinal)) compact = compact[Prefix.Length..];

        var body = new char[BodyLength];
        var count = 0;
        foreach (var c in compact)
        {
            if (c is '-' or ' ' or '\t' or '\r' or '\n') continue;
            if (count >= BodyLength || Alphabet.IndexOf(c) < 0) return null;
            body[count++] = c;
        }
        if (count != BodyLength) return null;

        var normalized = Format(new string(body));
        return IsValid(normalized) ? normalized : null;
    }

    private static string Format(string body)
        => $"{Prefix}{body[..GroupLength]}-{body[GroupLength..(GroupLength * 2)]}-{body[(GroupLength * 2)..(GroupLength * 3)]}-{body[(GroupLength * 3)..]}";
}
