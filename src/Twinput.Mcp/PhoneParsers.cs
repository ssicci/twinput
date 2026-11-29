using System.Globalization;
using System.Text.RegularExpressions;

namespace Twinput.Mcp;

internal sealed record AppEntry(string Label, string Package, bool System);

internal sealed record BatteryInfo(int Level, string Status, string Power);

/// <summary>Parsers for adb / dumpsys / scrcpy-server text output (pure, unit-tested).</summary>
internal static partial class PhoneParsers
{
    /// <summary>`adb devices` → serials whose state is "device" (authorized and online), plus every other state seen.</summary>
    public static (List<string> Ready, List<string> OtherStates) ParseDevices(string output)
    {
        var ready = new List<string>();
        var other = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*')) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (parts[1] == "device") ready.Add(parts[0]);
            else other.Add(parts[1]);
        }
        return (ready, other);
    }

    /// <summary>
    /// `dumpsys window` → package of the focused window. The first non-null mCurrentFocus wins (foldables print one
    /// block per display and the inactive one says null); mFocusedApp is the fallback.
    /// </summary>
    public static string? ParseForegroundPackage(string dumpsysWindow)
    {
        foreach (Match m in CurrentFocusRegex().Matches(dumpsysWindow))
            return m.Groups[1].Value;
        var app = FocusedAppRegex().Match(dumpsysWindow);
        return app.Success ? app.Groups[1].Value : null;
    }

    /// <summary>`dumpsys battery` (header block only; the event log below it is ignored).</summary>
    public static BatteryInfo? ParseBattery(string dumpsysBattery)
    {
        var level = Regex.Match(dumpsysBattery, @"(?m)^\s+level: (\d+)\s*$");
        if (!level.Success) return null;
        var status = Regex.Match(dumpsysBattery, @"(?m)^\s+status: (\d+)\s*$");
        string statusText = status.Success ? status.Groups[1].Value switch
        {
            "2" => "charging",
            "3" => "discharging",
            "4" => "not charging",
            "5" => "full",
            _ => "unknown",
        } : "unknown";
        var power = new List<string>();
        foreach (var kind in new[] { "AC", "USB", "Wireless", "Dock" })
            if (Regex.IsMatch(dumpsysBattery, $@"(?m)^\s+{kind} powered: true\s*$")) power.Add(kind);
        return new BatteryInfo(int.Parse(level.Groups[1].Value, CultureInfo.InvariantCulture), statusText,
            power.Count == 0 ? "unplugged" : string.Join("+", power));
    }

    /// <summary>scrcpy-server `list_apps=true` output: " * Label   package" (system) or " - Label   package" (user).</summary>
    public static List<AppEntry> ParseApps(string output)
    {
        var apps = new List<AppEntry>();
        foreach (var raw in output.Split('\n'))
        {
            var m = AppLineRegex().Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            apps.Add(new AppEntry(m.Groups[2].Value.Trim(), m.Groups[3].Value, m.Groups[1].Value == "*"));
        }
        return apps;
    }

    /// <summary>
    /// Finds an app by package name or label: exact package, exact label (case-insensitive), then a unique label
    /// containing the query. Returns the match or the candidates when ambiguous.
    /// </summary>
    public static (AppEntry? Match, List<AppEntry> Candidates) FindApp(IReadOnlyList<AppEntry> apps, string query)
    {
        query = query.Trim();
        var byPackage = apps.FirstOrDefault(a => a.Package.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (byPackage != null) return (byPackage, []);
        var exact = apps.Where(a => a.Label.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count >= 1) return (exact.FirstOrDefault(a => !a.System) ?? exact[0], []);
        string q = Normalize(query);
        var partial = apps.Where(a => Normalize(a.Label).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        return partial.Count == 1 ? (partial[0], []) : (null, partial);
    }

    private static string Normalize(string s) => s.Replace(" ", "", StringComparison.Ordinal);

    /// <summary>`dumpsys display` → current rotation in quarter turns (0..3), or null.</summary>
    public static int? ParseRotation(string dumpsysDisplay)
    {
        var m = Regex.Match(dumpsysDisplay, @"mCurrentOrientation=(\d)");
        return m.Success ? m.Groups[1].Value[0] - '0' : null;
    }

    /// <summary>`dumpsys power` → true when the screen is on (mWakefulness=Awake).</summary>
    public static bool? ParseAwake(string dumpsysPower)
    {
        var m = Regex.Match(dumpsysPower, @"mWakefulness=(\w+)");
        return m.Success ? m.Groups[1].Value == "Awake" : null;
    }

    /// <summary>
    /// `dumpsys input` → physical display id of the active internal screen (for `screencap -d`). Foldables have two
    /// internal displays; without -d, screencap prints a warning in front of the PNG and may capture the inactive one.
    /// Prefers logical display 0 when active, then any active internal display.
    /// </summary>
    public static string? ParseActiveDisplayId(string dumpsysInput)
    {
        string? any = null;
        foreach (Match m in ViewportRegex().Matches(dumpsysInput))
        {
            if (m.Groups[3].Value != "1") continue;
            if (m.Groups[1].Value == "0") return m.Groups[2].Value;
            any ??= m.Groups[2].Value;
        }
        return any;
    }

    /// <summary>Strips anything before the PNG signature (screencap warnings on some builds).</summary>
    public static byte[] TrimToPng(byte[] data)
    {
        ReadOnlySpan<byte> sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        int i = data.AsSpan().IndexOf(sig);
        if (i < 0) throw new PhoneException("screencap did not return a PNG: " + System.Text.Encoding.UTF8.GetString(data, 0, Math.Min(200, data.Length)));
        return i == 0 ? data : data[i..];
    }

    [GeneratedRegex(@"Viewport INTERNAL: displayId=(\d+), uniqueId='?local:(\d+)'?.*?isActive=\[?(?:(1)|0|true|false)")]
    private static partial Regex ViewportRegex();

    [GeneratedRegex(@"mCurrentFocus=Window\{\S+ u\d+ ([A-Za-z0-9_.]+)(?:/|\})")]
    private static partial Regex CurrentFocusRegex();

    [GeneratedRegex(@"mFocusedApp=ActivityRecord\{\S+ u\d+ ([A-Za-z0-9_.]+)/")]
    private static partial Regex FocusedAppRegex();

    [GeneratedRegex(@"^\s([*-])\s(.+?)\s+([A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+)\s*$")]
    private static partial Regex AppLineRegex();
}
