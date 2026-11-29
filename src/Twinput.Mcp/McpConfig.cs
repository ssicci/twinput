using System.Text.Json;

namespace Twinput.Mcp;

/// <summary>Settings file (twinput-mcp.json next to the exe, or the path in TWINPUT_MCP_CONFIG).</summary>
public sealed class McpConfig
{
    /// <summary>
    /// Where tools act when they are not told: "virtual" (a hidden display only the AI uses, so the user can keep using
    /// the phone) or "main" (the screen the user sees).
    /// </summary>
    public string DefaultDisplay { get; set; } = "virtual";

    /// <summary>Largest size of the AI display; the actual size also never exceeds the main screen (see VirtualDisplaySize).</summary>
    public int VirtualDisplayMaxWidth { get; set; } = 1080;

    public int VirtualDisplayMaxHeight { get; set; } = 2160;

    public int VirtualDisplayDpi { get; set; } = 420;

    /// <summary>Restore the phone clipboard after phone_type pastes non-ASCII text (default true).</summary>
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

    /// <summary>Loads the file; a missing or broken file gives the defaults (the error is reported, not thrown).</summary>
    public static (McpConfig Config, string Source) Load()
    {
        string path = Environment.GetEnvironmentVariable("TWINPUT_MCP_CONFIG") is { Length: > 0 } p
            ? p : Path.Combine(AppContext.BaseDirectory, "twinput-mcp.json");
        try
        {
            if (File.Exists(path)) return (Parse(File.ReadAllText(path)), path);
            return (new McpConfig(), "defaults (no " + Path.GetFileName(path) + ")");
        }
        catch (Exception e)
        {
            return (new McpConfig(), $"defaults ({Path.GetFileName(path)} unreadable: {e.Message})");
        }
    }
}

/// <summary>Settings screens phone_open_settings can open directly, by intent action.</summary>
internal static class SettingsPages
{
    public static readonly IReadOnlyDictionary<string, string> Actions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["main"] = "android.settings.SETTINGS",
        ["battery"] = "android.intent.action.POWER_USAGE_SUMMARY",
        ["battery_saver"] = "android.settings.BATTERY_SAVER_SETTINGS",
        ["wifi"] = "android.settings.WIFI_SETTINGS",
        ["bluetooth"] = "android.settings.BLUETOOTH_SETTINGS",
        ["hotspot"] = "android.settings.TETHER_SETTINGS",
        ["mobile_network"] = "android.settings.NETWORK_OPERATOR_SETTINGS",
        ["data_usage"] = "android.settings.DATA_USAGE_SETTINGS",
        ["connections"] = "android.settings.WIRELESS_SETTINGS",
        ["airplane"] = "android.settings.AIRPLANE_MODE_SETTINGS",
        ["nfc"] = "android.settings.NFC_SETTINGS",
        ["display"] = "android.settings.DISPLAY_SETTINGS",
        ["sound"] = "android.settings.SOUND_SETTINGS",
        ["notifications"] = "android.settings.NOTIFICATION_SETTINGS",
        ["apps"] = "android.settings.APPLICATION_SETTINGS",
        ["app_details"] = "android.settings.APPLICATION_DETAILS_SETTINGS",
        ["location"] = "android.settings.LOCATION_SOURCE_SETTINGS",
        ["security"] = "android.settings.SECURITY_SETTINGS",
        ["privacy"] = "android.settings.PRIVACY_SETTINGS",
        ["storage"] = "android.settings.INTERNAL_STORAGE_SETTINGS",
        ["accessibility"] = "android.settings.ACCESSIBILITY_SETTINGS",
        ["date_time"] = "android.settings.DATE_SETTINGS",
        ["language"] = "android.settings.LOCALE_SETTINGS",
        ["developer"] = "android.settings.APPLICATION_DEVELOPMENT_SETTINGS",
        ["about"] = "android.settings.DEVICE_INFO_SETTINGS",
    };

    /// <summary>`am start` arguments (after `am start --display N`) for a page, or null when unknown.</summary>
    public static string? AmArguments(string page, string? package, bool multipleTask)
    {
        if (!Actions.TryGetValue(page.Trim(), out string? action)) return null;
        // On the AI display NEW_TASK | MULTIPLE_TASK, so a Settings task the user has open is not pulled off their screen.
        string args = (multipleTask ? "-f 0x18000000" : "-f 0x10000000") + " -a " + action;
        if (action == "android.settings.APPLICATION_DETAILS_SETTINGS")
        {
            if (string.IsNullOrWhiteSpace(package) || !System.Text.RegularExpressions.Regex.IsMatch(package, @"^[A-Za-z0-9_.]+$"))
                throw new PhoneException("app_details needs a package name (see phone_list_apps).");
            args += " -d package:" + package;
        }
        return args;
    }
}
