namespace LivelyCraft.Models;

public sealed class LaunchProgress
{
    public string Stage { get; init; } = "checking";
    public string Detail { get; init; } = "";
    public double Percent { get; init; }
    public double? Speed { get; init; }
}

public sealed class LaunchResult
{
    public bool Ok { get; init; }
    public int? Pid { get; init; }
    public string? Error { get; init; }
    public bool NeedsJava { get; init; }
    /// <summary>登录已过期 / 缺失，需要用户重新登录。</summary>
    public bool NeedsLogin { get; init; }
    public int RequiredJava { get; init; }
    public int FoundJava { get; init; }
    public string? JavaPath { get; init; }
    public bool ShouldCloseLauncher { get; init; }
    /// <summary>启动成功后是否隐藏启动器窗口（游戏退出后自动恢复显示）。</summary>
    public bool ShouldHideLauncher { get; init; }
    public string? Command { get; init; }
}

public sealed class CrashReport
{
    public string Id { get; init; } = DateTimeOffset.Now.ToUnixTimeMilliseconds().ToString("x");
    public string Title { get; init; } = "游戏异常退出";
    public string Kind { get; init; } = "unknown";
    public string Summary { get; init; } = "";
    public List<CrashSection> Sections { get; init; } = new();
    public List<string> Suggestions { get; init; } = new();
    public string? RawLogPath { get; init; }
    public int? ExitCode { get; init; }
}

public sealed class CrashSection
{
    public string Label { get; init; } = "";
    public string Text { get; init; } = "";
    public string Tone { get; init; } = "default";
}

public sealed class PingResult
{
    public bool Online { get; init; }
    public string? Version { get; init; }
    public string? Motd { get; init; }
    public int? PlayersOnline { get; init; }
    public int? PlayersMax { get; init; }
    public string? Favicon { get; init; }
    public int? Ping { get; init; }
    public string? Icon { get; init; }
}

public sealed class TaskProgress
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..6];
    public string Title { get; init; } = "";
    public string? Subtitle { get; init; }
    public double Percent { get; init; }
    public string Status { get; init; } = "running";
}
