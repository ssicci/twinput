using System.Text.Json;

namespace Twinput.Mcp;

/// <summary>Settings file (twinput-mcp.json next to the exe, or the path in TWINPUT_MCP_CONFIG).</summary>
public sealed class McpConfig
{
    /// <summary>Exact package names. When one of them is in the foreground, taps, swipes, keys and typing are refused.</summary>
    public List<string> BlockedPackages { get; set; } = [];

    /// <summary>Package name prefixes treated the same way (e.g. "com.example.bank").</summary>
    public List<string> BlockedPackagePrefixes { get; set; } = [];

    /// <summary>Restore the phone clipboard after phone_type pastes text (default true).</summary>
    public bool RestoreClipboard { get; set; } = true;

    /// <summary>Longer side of the screenshot sent to the model, in pixels.</summary>
    public int ScreenshotMaxSide { get; set; } = 1000;

    /// <summary>JPEG quality of the screenshot (1-100).</summary>
    public int ScreenshotQuality { get; set; } = 70;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static McpConfig Parse(string json) => JsonSerializer.Deserialize<McpConfig>(json, Json) ?? new McpConfig();

    /// <summary>Loads the file; a missing or broken file gives the built-in defaults (the error is reported, not thrown).</summary>
    public static (McpConfig Config, string Source) Load()
    {
        string path = Environment.GetEnvironmentVariable("TWINPUT_MCP_CONFIG") is { Length: > 0 } p
            ? p : Path.Combine(AppContext.BaseDirectory, "twinput-mcp.json");
        try
        {
            if (File.Exists(path)) return (Parse(File.ReadAllText(path)), path);
            return (Defaults(), "built-in defaults (no " + Path.GetFileName(path) + ")");
        }
        catch (Exception e)
        {
            return (Defaults(), $"built-in defaults ({Path.GetFileName(path)} unreadable: {e.Message})");
        }
    }

    /// <summary>Same list as the shipped twinput-mcp.json, used when the file is missing.</summary>
    public static McpConfig Defaults() => new() { BlockedPackages = [.. Blocklist.DefaultPackages] };
}

internal static class Blocklist
{
    /// <summary>
    /// Korean banking, brokerage, card and payment apps (best effort; verify with phone_list_apps and edit
    /// twinput-mcp.json). Many of these also refuse to run while USB debugging is on.
    /// </summary>
    public static readonly string[] DefaultPackages =
    [
        // banks
        "com.kbstar.kbbank", "com.shinhan.sbanking", "com.wooribank.smart.npib", "com.kebhana.hanapush",
        "nh.smart.banking", "com.ibk.android.ionebank", "com.kakaobank.channel", "viva.republica.toss",
        "com.kbankwith.smartbank", "kr.co.citibank.citimobile", "com.scbank.ma30",
        // brokerages
        "com.kiwoom.heromts", "com.kiwoom.smartopen", "com.miraeasset.trade", "com.truefriend.neosmarta",
        "com.samsungpop.android.mpop", "com.nhqv.mmts", "com.shinhaninvest.nsmts", "com.kbsec.mts.iplustar",
        // cards
        "com.shcard.smartpay", "com.kbcard.cxh.appcard", "kr.co.samsungcard.mpocket", "com.hyundaicard.appcard",
        "com.lcacApp", "com.hanaskcard.paycla", "com.wooricard.smartapp",
        // payments
        "com.samsung.android.spay", "com.kakaopay.app", "com.naverfin.payapp", "com.nhnent.payapp",
    ];

    /// <summary>The matching rule (exact package or prefix), or null when the package is allowed.</summary>
    public static string? Match(McpConfig config, string? package)
    {
        if (string.IsNullOrEmpty(package)) return null;
        foreach (var p in config.BlockedPackages)
            if (package.Equals(p, StringComparison.OrdinalIgnoreCase)) return p;
        foreach (var p in config.BlockedPackagePrefixes)
            if (p.Length > 0 && package.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return p + "*";
        return null;
    }
}
